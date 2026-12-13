// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics.Tensors;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// Image transform methods for the lossless webp encoder.
/// </summary>
internal static class PredictorEncoder
{
    /// <summary>
    /// The number of counts of one histogram group: the alpha, red, green and blue histograms of 256 counts each, in this order.
    /// </summary>
    public const int HistogramGroupSize = 4 * 256;

    /// <summary>
    /// The number of search directions in <see cref="Offset"/>.
    /// </summary>
    private const int GreenRedToBlueNumAxis = 8;

    /// <summary>
    /// The maximum number of iterations of the green-to-blue and red-to-blue multiplier search.
    /// </summary>
    private const int GreenRedToBlueMaxIters = 7;

    /// <summary>
    /// The start value of a predictor cost search. It is larger than any real cost.
    /// </summary>
    private const float MaxDiffCost = 1e30f;

    /// <summary>
    /// The mask of the alpha channel of an ARGB pixel.
    /// </summary>
    private const uint MaskAlpha = 0xff000000;

    /// <summary>
    /// The cost bonus of a predictor that the tile to the left or above also uses. It keeps nearby tiles on the same predictor.
    /// </summary>
    private const float SpatialPredictorBias = 15.0f;

    /// <summary>
    /// The predictor mode that all tiles use at low effort: the select predictor.
    /// </summary>
    private const int PredLowEffort = 11;

    /// <summary>
    /// Gets the step size of each iteration of the green-to-blue and red-to-blue multiplier search.
    /// </summary>
    /// <remarks>
    /// The data comes from the static data of the assembly, so the property allocates no memory.
    /// </remarks>
    private static ReadOnlySpan<sbyte> DeltaLut => [16, 16, 8, 4, 2, 2, 2];

    /// <summary>
    /// Gets the search directions of the green-to-blue and red-to-blue multiplier search. Direction i is the green-to-blue step at 2 * i and the
    /// red-to-blue step at 2 * i + 1.
    /// </summary>
    /// <remarks>
    /// The data comes from the static data of the assembly, so the property allocates no memory.
    /// </remarks>
    private static ReadOnlySpan<sbyte> Offset => [0, -1, 0, 1, -1, 0, 1, 0, -1, -1, -1, 1, 1, -1, 1, 1];

    /// <summary>
    /// Finds the best predictor for each tile, and converts the image to residuals
    /// with respect to predictions. If nearLosslessQuality &lt; 100, applies
    /// near lossless processing, shaving off more bits of residuals for lower qualities.
    /// </summary>
    /// <param name="width">The image width in pixels.</param>
    /// <param name="height">The image height in pixels.</param>
    /// <param name="bits">The log2 of the tile size.</param>
    /// <param name="bgra">The pixels. On return, the prediction residuals. The plane has the image size.</param>
    /// <param name="bgraScratch">
    /// The scratch buffer: two rows of <paramref name="width"/> + 1 pixels, then 2 * <paramref name="width"/> bytes rounded up to whole
    /// pixels, then three rows of <paramref name="width"/> pixels.
    /// </param>
    /// <param name="image">Receives the predictor mode of each tile in bits 8-15 of a transform image pixel. The plane has the tile grid size.</param>
    /// <param name="histograms">
    /// The scratch histograms: 12 arrays of 256 counts. The first four arrays get the accumulated alpha, red, green and blue residual
    /// histograms and must be zero. The next four are for the current mode, and the last four for the best mode.
    /// </param>
    /// <param name="nearLossless">Whether near-lossless processing is enabled.</param>
    /// <param name="nearLosslessQuality">The near-lossless quality, from 0 to 100. A lower quality quantizes the residuals more.</param>
    /// <param name="transparentColorMode">The handling of transparent pixels. <see cref="TransparentColorMode.Preserve"/> keeps all residuals exact.</param>
    /// <param name="usedSubtractGreen">Whether the pixels use the subtract green transform.</param>
    /// <param name="lowEffort">Whether all tiles use the select predictor without a search.</param>
    public static void ResidualImage(
        int width,
        int height,
        int bits,
        Buffer2D<uint> bgra,
        Span<uint> bgraScratch,
        Buffer2D<uint> image,
        Span<int> histograms,
        bool nearLossless,
        int nearLosslessQuality,
        TransparentColorMode transparentColorMode,
        bool usedSubtractGreen,
        bool lowEffort)
    {
        int tilesPerRow = LosslessUtils.SubSampleSize(width, bits);
        int tilesPerCol = LosslessUtils.SubSampleSize(height, bits);
        int maxQuantization = 1 << LosslessUtils.NearLosslessBits(nearLosslessQuality);

        // Each group holds the alpha, red, green and blue histograms of 256 counts, one after the other.
        Span<int> histo = histograms[..HistogramGroupSize];
        Span<int> histoArgb = histograms.Slice(HistogramGroupSize, HistogramGroupSize);
        Span<int> bestHisto = histograms.Slice(2 * HistogramGroupSize, HistogramGroupSize);

        if (lowEffort)
        {
            for (int tileY = 0; tileY < tilesPerCol; tileY++)
            {
                image.DangerousGetRowSpan(tileY).Fill(WebpConstants.ArgbBlack | (PredLowEffort << 8));
            }
        }
        else
        {
            for (int tileY = 0; tileY < tilesPerCol; tileY++)
            {
                for (int tileX = 0; tileX < tilesPerRow; tileX++)
                {
                    int pred = GetBestPredictorForTile(
                        width,
                        height,
                        tileX,
                        tileY,
                        bits,
                        histo,
                        bgraScratch,
                        bgra,
                        histoArgb,
                        bestHisto,
                        maxQuantization,
                        transparentColorMode,
                        usedSubtractGreen,
                        nearLossless,
                        image);

                    image.DangerousGetRowSpan(tileY)[tileX] = (uint)(WebpConstants.ArgbBlack | (pred << 8));
                }
            }
        }

        CopyImageWithPrediction(
            width,
            height,
            bits,
            image,
            bgraScratch,
            bgra,
            maxQuantization,
            transparentColorMode,
            usedSubtractGreen,
            nearLossless,
            lowEffort);
    }

    /// <summary>
    /// Finds the best color transform multipliers for each tile, stores them in the transform image and applies the transform to the pixels in place.
    /// </summary>
    /// <param name="memoryAllocator">The memory allocator of the scratch copy of a tile that crosses the end of a plane buffer.</param>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="bits">The log2 of the tile size.</param>
    /// <param name="quality">The encoding quality, from 0 to 100. A higher quality searches more multipliers.</param>
    /// <param name="bgra">The pixels. On return, the transformed pixels. The plane has the image size.</param>
    /// <param name="image">Receives the multipliers of each tile as a transform image pixel. The plane has the tile grid size.</param>
    /// <param name="histograms">
    /// The scratch histograms: 3 arrays of 256 counts. The first two arrays get the accumulated red and blue histograms and must be zero.
    /// The last array is for the tile that is evaluated.
    /// </param>
    public static void ColorSpaceTransform(
        MemoryAllocator memoryAllocator,
        int width,
        int height,
        int bits,
        uint quality,
        Buffer2D<uint> bgra,
        Buffer2D<uint> image,
        Span<int> histograms)
    {
        int maxTileSize = 1 << bits;
        int tileXSize = LosslessUtils.SubSampleSize(width, bits);
        int tileYSize = LosslessUtils.SubSampleSize(height, bits);
        Span<int> accumulatedRedHisto = histograms[..256];
        Span<int> accumulatedBlueHisto = histograms.Slice(256, 256);
        Span<int> scratch = histograms.Slice(512, 256);
        Vp8LMultipliers prevX = default(Vp8LMultipliers);
        Vp8LMultipliers prevY = default(Vp8LMultipliers);

        // The search reads a tile as one contiguous run of rows at stride width. Lazily allocate a scratch
        // buffer only if a tile actually crosses a backing segment boundary.
        IMemoryOwner<uint>? tileCopyOwner = null;
        Span<uint> tileCopyScratch = default;
        try
        {
            for (int tileY = 0; tileY < tileYSize; tileY++)
            {
                for (int tileX = 0; tileX < tileXSize; tileX++)
                {
                    int tileXOffset = tileX * maxTileSize;
                    int tileYOffset = tileY * maxTileSize;
                    int allXMax = Math.Min(tileXOffset + maxTileSize, width);
                    int allYMax = Math.Min(tileYOffset + maxTileSize, height);
                    if (tileY != 0)
                    {
                        LosslessUtils.ColorCodeToMultipliers(image.DangerousGetRowSpan(tileY - 1)[tileX], ref prevY);
                    }

                    // The tile as one run: its rows at stride width, from (tileYOffset, tileXOffset) to (allYMax - 1, allXMax).
                    int tileRowCount = allYMax - tileYOffset;
                    int tileLength = ((tileRowCount - 1) * width) + (allXMax - tileXOffset);
                    Span<uint> tileRows = bgra.DangerousGetRows(tileYOffset, out int availableRows);
                    Span<uint> tileArgb;
                    if (availableRows >= tileRowCount)
                    {
                        tileArgb = tileRows.Slice(tileXOffset, tileLength);
                    }
                    else
                    {
                        if (tileCopyOwner is null)
                        {
                            tileCopyOwner = memoryAllocator.Allocate<uint>(((maxTileSize - 1) * width) + maxTileSize);
                            tileCopyScratch = tileCopyOwner.GetSpan();
                        }

                        tileArgb = tileCopyScratch[..tileLength];
                        bgra.CopyTo(tileYOffset, tileXOffset, tileArgb);
                    }

                    prevX = GetBestColorTransformForTile(
                        allXMax - tileXOffset,
                        tileRowCount,
                        prevX,
                        prevY,
                        quality,
                        width,
                        accumulatedRedHisto,
                        accumulatedBlueHisto,
                        tileArgb,
                        scratch);

                    image.DangerousGetRowSpan(tileY)[tileX] = MultipliersToColorCode(prevX);
                    CopyTileWithColorTransform(width, height, tileXOffset, tileYOffset, maxTileSize, prevX, bgra);

                    // Gather accumulated histogram data. Each pixel compares against its two left neighbors in flat order
                    // and against the three pixels directly above them. Columns 2 and higher stay on row y and row y - 1.
                    // Columns 0 and 1 wrap left neighbors onto the end of row y - 1 (or row y - 2 when width == 1).
                    for (int y = tileYOffset; y < allYMax; y++)
                    {
                        ReadOnlySpan<uint> row = bgra.DangerousGetRowSpan(y);
                        ReadOnlySpan<uint> aboveRow = y > 0 ? bgra.DangerousGetRowSpan(y - 1) : default;
                        ReadOnlySpan<uint> aboveRow2 = y > 1 ? bgra.DangerousGetRowSpan(y - 2) : default;
                        for (int x = tileXOffset; x < allXMax; x++)
                        {
                            uint pix = row[x];
                            uint left2;
                            uint left1;
                            bool sameAsAbove;
                            if (x >= 2)
                            {
                                left2 = row[x - 2];
                                left1 = row[x - 1];
                                sameAsAbove = y > 0 && left2 == aboveRow[x - 2] && left1 == aboveRow[x - 1] && pix == aboveRow[x];
                            }
                            else if (y == 0)
                            {
                                // Flat positions 0 and 1 have fewer than two preceding pixels.
                                accumulatedRedHisto[(int)((pix >> 16) & 0xff)]++;
                                accumulatedBlueHisto[(int)(pix & 0xff)]++;
                                continue;
                            }
                            else if (x == 1)
                            {
                                // Column 1 exists only when width >= 2, so left2 wraps to the last pixel of row y - 1.
                                left2 = aboveRow[width - 1];
                                left1 = row[0];
                                sameAsAbove = y >= 2 && left2 == aboveRow2[width - 1] && left1 == aboveRow[0] && pix == aboveRow[1];
                            }
                            else if (width == 1)
                            {
                                // For 1-pixel-wide images, flat position equals row index y, so y < 2 has fewer than two predecessors.
                                if (y < 2)
                                {
                                    accumulatedRedHisto[(int)((pix >> 16) & 0xff)]++;
                                    accumulatedBlueHisto[(int)(pix & 0xff)]++;
                                    continue;
                                }

                                left2 = aboveRow2[0];
                                left1 = aboveRow[0];
                                sameAsAbove = y >= 3
                                    && left2 == bgra.DangerousGetRowSpan(y - 3)[0]
                                    && left1 == aboveRow2[0]
                                    && pix == aboveRow[0];
                            }
                            else
                            {
                                // Column 0 with width >= 2: both left neighbors wrap to the end of row y - 1.
                                left2 = aboveRow[width - 2];
                                left1 = aboveRow[width - 1];
                                sameAsAbove = y >= 2 && left2 == aboveRow2[width - 2] && left1 == aboveRow2[width - 1] && pix == aboveRow[0];
                            }

                            // Repeated pixels are handled by backward references.
                            if ((pix == left2 && pix == left1) || sameAsAbove)
                            {
                                continue;
                            }

                            accumulatedRedHisto[(int)((pix >> 16) & 0xff)]++;
                            accumulatedBlueHisto[(int)(pix & 0xff)]++;
                        }
                    }
                }
            }
        }
        finally
        {
            tileCopyOwner?.Dispose();
        }
    }

    /// <summary>
    /// Gets the number of pixels of the scratch buffer of <see cref="ResidualImage"/>.
    /// </summary>
    /// <remarks>
    /// The buffer holds two rows of <paramref name="width"/> + 1 pixels for the prediction context, then the maximum differences of two rows,
    /// <paramref name="width"/> bytes each, rounded up to whole pixels, then three rows of <paramref name="width"/> pixels. The near-lossless
    /// step restores the rows around a row there when the pixels use the subtract green transform.
    /// </remarks>
    /// <param name="width">The image width in pixels.</param>
    /// <returns>The number of pixels.</returns>
    public static int GetScratchSize(int width) => (2 * (width + 1)) + GetMaxDiffsScratchSize(width) + (3 * width);

    /// <summary>
    /// Adds the four channels of a pixel to the alpha, red, green and blue histograms.
    /// </summary>
    /// <remarks>
    /// Each channel value is less than 256, so each reference must have at least 256 counts after it.
    /// </remarks>
    /// <param name="alpha">The first count of the alpha histogram.</param>
    /// <param name="red">The first count of the red histogram.</param>
    /// <param name="green">The first count of the green histogram.</param>
    /// <param name="blue">The first count of the blue histogram.</param>
    /// <param name="argb">The ARGB pixel.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void UpdateHisto(ref uint alpha, ref uint red, ref uint green, ref uint blue, uint argb)
    {
        Unsafe.Add(ref alpha, argb >> 24)++;
        Unsafe.Add(ref red, (argb >> 16) & 0xff)++;
        Unsafe.Add(ref green, (argb >> 8) & 0xff)++;
        Unsafe.Add(ref blue, argb & 0xff)++;
    }

    /// <summary>
    /// Returns best predictor and updates the accumulated histogram.
    /// If maxQuantization > 1, assumes that near lossless processing will be
    /// applied, quantizing residuals to multiples of quantization levels up to
    /// maxQuantization (the actual quantization level depends on smoothness near
    /// the given pixel).
    /// </summary>
    /// <param name="width">The image width in pixels.</param>
    /// <param name="height">The image height in pixels.</param>
    /// <param name="tileX">The column of the tile.</param>
    /// <param name="tileY">The row of the tile.</param>
    /// <param name="bits">The log2 of the tile size.</param>
    /// <param name="accumulated">The residual histograms of the previous tiles: four arrays of 256 counts. Receives the counts of the best predictor.</param>
    /// <param name="argbScratch">The scratch buffer with <see cref="GetScratchSize(int)"/> pixels.</param>
    /// <param name="argb">The pixels. The plane has the image size.</param>
    /// <param name="histoArgb">The scratch histograms of the current mode: four arrays of 256 counts.</param>
    /// <param name="bestHisto">The scratch histograms of the best mode: four arrays of 256 counts.</param>
    /// <param name="maxQuantization">The largest near-lossless quantization step, a power of 2. A value of 1 keeps all residuals exact.</param>
    /// <param name="transparentColorMode">The handling of transparent pixels. <see cref="TransparentColorMode.Preserve"/> keeps all residuals exact.</param>
    /// <param name="usedSubtractGreen">Whether the pixels use the subtract green transform.</param>
    /// <param name="nearLossless">Whether near-lossless processing is enabled.</param>
    /// <param name="modes">The transform image. The method reads the predictor modes of the left and above tiles.</param>
    /// <returns>Best predictor.</returns>
    private static int GetBestPredictorForTile(
        int width,
        int height,
        int tileX,
        int tileY,
        int bits,
        Span<int> accumulated,
        Span<uint> argbScratch,
        Buffer2D<uint> argb,
        Span<int> histoArgb,
        Span<int> bestHisto,
        int maxQuantization,
        TransparentColorMode transparentColorMode,
        bool usedSubtractGreen,
        bool nearLossless,
        Buffer2D<uint> modes)
    {
        const int numPredModes = 14;
        int startX = tileX << bits;
        int startY = tileY << bits;
        int tileSize = 1 << bits;
        int maxY = Math.Min(tileSize, height - startY);
        int maxX = Math.Min(tileSize, width - startX);

        // Whether there exist columns just outside the tile.
        int haveLeft = startX > 0 ? 1 : 0;

        // Position and size of the strip covering the tile and adjacent columns if they exist. The strip has the tile columns, the column to the left
        // when the tile is not in the first column, and the column to the right when the tile does not end at the right edge of the image.
        int contextStartX = startX - haveLeft;
        int contextWidth = maxX + haveLeft + (maxX < width - startX ? 1 : 0);

        // Prediction modes of the left and above neighbor tiles.
        int leftMode = (int)(tileX > 0 ? (modes.DangerousGetRowSpan(tileY)[tileX - 1] >> 8) & 0xff : 0xff);
        int aboveMode = (int)(tileY > 0 ? (modes.DangerousGetRowSpan(tileY - 1)[tileX] >> 8) & 0xff : 0xff);

        // The width of upper_row and current_row is one pixel larger than image width
        // to allow the top right pixel to point to the leftmost pixel of the next row
        // when at the right edge.
        int maxDiffsSize = GetMaxDiffsScratchSize(width);
        Span<uint> upperRow = argbScratch[..(width + 1)];
        Span<uint> currentRow = argbScratch.Slice(width + 1, width + 1);
        Span<byte> maxDiffs = MemoryMarshal.Cast<uint, byte>(argbScratch.Slice(2 * (width + 1), maxDiffsSize))[..width];
        Span<uint> restoredRows = argbScratch.Slice((2 * (width + 1)) + maxDiffsSize, 3 * width);
        float bestDiff = MaxDiffCost;
        int bestMode = 0;

        // A row of a tile has at most 1 << MaxTransformBits pixels. MaxTransformBits is 6, so the residuals fit in 64 entries.
        InlineArray64<uint> residualsStorage = default;
        Span<uint> residuals = residualsStorage;
        histoArgb.Clear();
        bestHisto.Clear();

        for (int mode = 0; mode < numPredModes; mode++)
        {
            // The histograms swap after a better mode, so the channel references are taken for each mode.
            // The counts are never negative, so the same bits as unsigned values give the same increments.
            ref uint histoBase = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<int, uint>(histoArgb));
            ref uint histoAlpha = ref histoBase;
            ref uint histoRed = ref Unsafe.Add(ref histoBase, 256u);
            ref uint histoGreen = ref Unsafe.Add(ref histoBase, 512u);
            ref uint histoBlue = ref Unsafe.Add(ref histoBase, 768u);

            if (startY > 0)
            {
                // Read the row above the tile which will become the first upper_row.
                // Include a pixel to the left if it exists; include a pixel to the right
                // in all cases (wrapping to the leftmost pixel of the next row at the right edge).
                CopyRowWithRightWrap(argb, startY - 1, contextStartX, maxX + haveLeft + 1, currentRow[contextStartX..]);
            }

            for (int relativeY = 0; relativeY < maxY; relativeY++)
            {
                int y = startY + relativeY;
                Span<uint> tmp = upperRow;
                upperRow = currentRow;
                currentRow = tmp;

                // Read currentRow. Include a pixel to the left if it exists; include a
                // pixel to the right in all cases except at the bottom right corner of
                // the image (wrapping to the leftmost pixel of the next row at the right edge).
                CopyRowWithRightWrap(argb, y, contextStartX, maxX + haveLeft + (y + 1 < height ? 1 : 0), currentRow[contextStartX..]);

                if (nearLossless)
                {
                    if (maxQuantization > 1 && y >= 1 && y + 1 < height)
                    {
                        MaxDiffsForRow(
                            argb.DangerousGetRowSpan(y - 1).Slice(contextStartX, contextWidth),
                            argb.DangerousGetRowSpan(y).Slice(contextStartX, contextWidth),
                            argb.DangerousGetRowSpan(y + 1).Slice(contextStartX, contextWidth),
                            maxDiffs[contextStartX..],
                            usedSubtractGreen,
                            restoredRows);
                    }
                }

                GetResidual(
                    width,
                    height,
                    upperRow,
                    currentRow,
                    maxDiffs,
                    mode,
                    startX,
                    startX + maxX,
                    y,
                    maxQuantization,
                    transparentColorMode,
                    usedSubtractGreen,
                    nearLossless,
                    residuals);

                for (int relativeX = 0; relativeX < maxX; ++relativeX)
                {
                    UpdateHisto(ref histoAlpha, ref histoRed, ref histoGreen, ref histoBlue, residuals[relativeX]);
                }
            }

            float curDiff = PredictionCostSpatialHistogram(accumulated, histoArgb);

            // Favor keeping the areas locally similar.
            if (mode == leftMode)
            {
                curDiff -= SpatialPredictorBias;
            }

            if (mode == aboveMode)
            {
                curDiff -= SpatialPredictorBias;
            }

            if (curDiff < bestDiff)
            {
                Span<int> tmp = bestHisto;
                bestHisto = histoArgb;
                histoArgb = tmp;
                bestDiff = curDiff;
                bestMode = mode;
            }

            histoArgb.Clear();
        }

        // The four histograms are one after the other in both groups, so one add covers all of them.
        TensorPrimitives.Add(accumulated, bestHisto, accumulated);

        return bestMode;
    }

    /// <summary>
    /// Stores the difference between each pixel and its prediction in <paramref name="output"/>.
    /// A near-lossless encode also writes each quantized pixel back to the source row, so the pixels that are
    /// predicted from it see the value that the decoder sees.
    /// </summary>
    /// <remarks>
    /// <see cref="TransparentColorMode.Preserve"/> keeps every residual exact, also in a near-lossless encode. With
    /// <see cref="TransparentColorMode.Clear"/>, the caller has already set all components of each pixel with zero alpha
    /// to zero, before the conversion to Bgra32. Near-lossless does not quantize a pixel with zero alpha, so the decoded
    /// pixel stays zero, as the clear contract requires.
    /// </remarks>
    /// <param name="width">The image width in pixels.</param>
    /// <param name="height">The image height in pixels.</param>
    /// <param name="upperRowSpan">The row above. It is one pixel wider than the image.</param>
    /// <param name="currentRowSpan">The current row. It is one pixel wider than the image.</param>
    /// <param name="maxDiffs">The maximum difference of each pixel of the current row to its neighbors.</param>
    /// <param name="mode">The predictor mode.</param>
    /// <param name="xStart">The column of the first pixel.</param>
    /// <param name="xEnd">The column after the last pixel.</param>
    /// <param name="y">The row.</param>
    /// <param name="maxQuantization">The largest near-lossless quantization step, a power of 2. A value of 1 keeps all residuals exact.</param>
    /// <param name="transparentColorMode">The handling of transparent pixels. <see cref="TransparentColorMode.Preserve"/> keeps all residuals exact.</param>
    /// <param name="usedSubtractGreen">Whether the pixels use the subtract green transform.</param>
    /// <param name="nearLossless">Whether near-lossless processing is enabled.</param>
    /// <param name="output">Receives the residuals. Index 0 holds the residual of the pixel at <paramref name="xStart"/>.</param>
    private static void GetResidual(
        int width,
        int height,
        Span<uint> upperRowSpan,
        Span<uint> currentRowSpan,
        ReadOnlySpan<byte> maxDiffs,
        int mode,
        int xStart,
        int xEnd,
        int y,
        int maxQuantization,
        TransparentColorMode transparentColorMode,
        bool usedSubtractGreen,
        bool nearLossless,
        Span<uint> output)
    {
        // Without near-lossless quantization every residual is exact, so the batch predictor gives the full row.
        if (transparentColorMode == TransparentColorMode.Preserve || !nearLossless)
        {
            PredictBatch(mode, xStart, y, xEnd - xStart, currentRowSpan, upperRowSpan, output);
        }
        else
        {
            // Both rows are one pixel wider than the image. The predictors read the left pixel at
            // offset -1 of the current row. They read the top-left, top and top-right pixels at
            // offsets -1, 0 and +1 of the upper row. The code uses these predictors only when x is not 0.
            ref uint currentRow = ref MemoryMarshal.GetReference(currentRowSpan);
            ref uint upperRow = ref MemoryMarshal.GetReference(upperRowSpan);
            for (int x = xStart; x < xEnd; x++)
            {
                ref uint current = ref Unsafe.Add(ref currentRow, (uint)x);
                ref uint upper = ref Unsafe.Add(ref upperRow, (uint)x);
                uint predict;
                uint residual;
                if (y == 0)
                {
                    predict = x == 0 ? WebpConstants.ArgbBlack : Unsafe.Subtract(ref current, (nuint)1);  // Left.
                }
                else if (x == 0)
                {
                    predict = upper;  // Top.
                }
                else
                {
                    predict = LosslessUtils.Predict(mode, Unsafe.Subtract(ref current, (nuint)1), ref upper);
                }

                // The border pixels, mode 0 and a pixel with zero alpha keep the exact residual. Near-lossless never
                // quantizes x == 0, so the top-right context copy of the leftmost pixel at upperRow[width] stays valid.
                if (maxQuantization == 1 || mode == 0 || y == 0 || y == height - 1 || x == 0 || x == width - 1 || (current & MaskAlpha) == 0)
                {
                    residual = LosslessUtils.SubPixels(current, predict);
                }
                else
                {
                    residual = NearLossless(current, predict, maxQuantization, maxDiffs[x], usedSubtractGreen);

                    // Write the decoded value back, so the pixels that are predicted from this pixel use it.
                    current = LosslessUtils.AddPixels(predict, residual);
                }

                output[x - xStart] = residual;
            }
        }
    }

    /// <summary>
    /// Quantize every component of the difference between the actual pixel value and
    /// its prediction to a multiple of a quantization (a power of 2, not larger than
    /// maxQuantization which is a power of 2, smaller than maxDiff). Take care if
    /// value and predict have undergone subtract green, which means that red and
    /// blue are represented as offsets from green.
    /// </summary>
    /// <param name="value">The actual ARGB pixel.</param>
    /// <param name="predict">The predicted ARGB pixel.</param>
    /// <param name="maxQuantization">The largest quantization step, a power of 2.</param>
    /// <param name="maxDiff">The maximum difference of the pixel to its neighbors. A value of 2 or less keeps the residual exact.</param>
    /// <param name="usedSubtractGreen">Whether the pixels use the subtract green transform.</param>
    /// <returns>The quantized ARGB residual.</returns>
    private static uint NearLossless(uint value, uint predict, int maxQuantization, int maxDiff, bool usedSubtractGreen)
    {
        byte newGreen = 0;
        byte greenDiff = 0;
        byte a;
        if (maxDiff <= 2)
        {
            return LosslessUtils.SubPixels(value, predict);
        }

        int quantization = maxQuantization;
        while (quantization >= maxDiff)
        {
            quantization >>= 1;
        }

        if (value >> 24 is 0 or 0xff)
        {
            // Preserve transparency of fully transparent or fully opaque pixels.
            a = NearLosslessDiff((byte)((value >> 24) & 0xff), (byte)((predict >> 24) & 0xff));
        }
        else
        {
            a = NearLosslessComponent((byte)(value >> 24), (byte)(predict >> 24), 0xff, quantization);
        }

        byte g = NearLosslessComponent((byte)((value >> 8) & 0xff), (byte)((predict >> 8) & 0xff), 0xff, quantization);

        if (usedSubtractGreen)
        {
            // The green offset will be added to red and blue components during decoding
            // to obtain the actual red and blue values.
            newGreen = (byte)(((predict >> 8) + g) & 0xff);

            // The amount by which green has been adjusted during quantization. It is
            // subtracted from red and blue for compensation, to avoid accumulating two
            // quantization errors in them.
            greenDiff = NearLosslessDiff(newGreen, (byte)((value >> 8) & 0xff));
        }

        byte r = NearLosslessComponent(
            NearLosslessDiff((byte)((value >> 16) & 0xff), greenDiff),
            (byte)((predict >> 16) & 0xff),
            (byte)(0xff - newGreen),
            quantization);

        byte b = NearLosslessComponent(NearLosslessDiff((byte)(value & 0xff), greenDiff), (byte)(predict & 0xff), (byte)(0xff - newGreen), quantization);

        return ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | b;
    }

    /// <summary>
    /// Quantize the difference between the actual component value and its prediction
    /// to a multiple of quantization, working modulo 256, taking care not to cross
    /// a boundary (inclusive upper limit).
    /// </summary>
    /// <param name="value">The actual component value.</param>
    /// <param name="predict">The predicted component value.</param>
    /// <param name="boundary">The inclusive upper limit of the decoded component value.</param>
    /// <param name="quantization">The quantization step, a power of 2.</param>
    /// <returns>The quantized residual, mod 256.</returns>
    private static byte NearLosslessComponent(byte value, byte predict, byte boundary, int quantization)
    {
        int residual = (value - predict) & 0xff;
        int boundaryResidual = (boundary - predict) & 0xff;
        int lower = residual & ~(quantization - 1);
        int upper = lower + quantization;

        // Resolve ties towards a value closer to the prediction (i.e. towards lower
        // if value comes after prediction and towards upper otherwise).
        int bias = ((boundary - value) & 0xff) < boundaryResidual ? 1 : 0;

        if (residual - lower < upper - residual + bias)
        {
            // lower is closer to residual than upper.
            if (residual > boundaryResidual && lower <= boundaryResidual)
            {
                // Halve quantization step to avoid crossing boundary. This midpoint is
                // on the same side of boundary as residual because midpoint >= residual
                // (since lower is closer than upper) and residual is above the boundary.
                return (byte)(lower + (quantization >> 1));
            }

            return (byte)lower;
        }

        // upper is closer to residual than lower.
        if (residual <= boundaryResidual && upper > boundaryResidual)
        {
            // Halve quantization step to avoid crossing boundary. This midpoint is
            // on the same side of boundary as residual because midpoint <= residual
            // (since upper is closer than lower) and residual is below the boundary.
            return (byte)(lower + (quantization >> 1));
        }

        return (byte)upper;
    }

    /// <summary>
    /// Converts pixels of the image to residuals with respect to predictions.
    /// If max_quantization > 1, applies near lossless processing, quantizing
    /// residuals to multiples of quantization levels up to max_quantization
    /// (the actual quantization level depends on smoothness near the given pixel).
    /// </summary>
    /// <param name="width">The image width in pixels.</param>
    /// <param name="height">The image height in pixels.</param>
    /// <param name="bits">The log2 of the tile size.</param>
    /// <param name="modes">The transform image with the predictor mode of each tile in bits 8-15.</param>
    /// <param name="argbScratch">The scratch buffer with <see cref="GetScratchSize(int)"/> pixels.</param>
    /// <param name="argb">The pixels. On return, the prediction residuals. The plane has the image size.</param>
    /// <param name="maxQuantization">The largest near-lossless quantization step, a power of 2. A value of 1 keeps all residuals exact.</param>
    /// <param name="transparentColorMode">The handling of transparent pixels. <see cref="TransparentColorMode.Preserve"/> keeps all residuals exact.</param>
    /// <param name="usedSubtractGreen">Whether the pixels use the subtract green transform.</param>
    /// <param name="nearLossless">Whether near-lossless processing is enabled.</param>
    /// <param name="lowEffort">Whether all pixels use the select predictor, without the modes of the tiles.</param>
    private static void CopyImageWithPrediction(
        int width,
        int height,
        int bits,
        Buffer2D<uint> modes,
        Span<uint> argbScratch,
        Buffer2D<uint> argb,
        int maxQuantization,
        TransparentColorMode transparentColorMode,
        bool usedSubtractGreen,
        bool nearLossless,
        bool lowEffort)
    {
        // The width of upperRow and currentRow is one pixel larger than image width
        // to allow the top right pixel to point to the leftmost pixel of the next row
        // when at the right edge. The maximum differences of two rows follow, then the restored rows of the near-lossless step.
        int maxDiffsSize = GetMaxDiffsScratchSize(width);
        Span<uint> upperRow = argbScratch[..(width + 1)];
        Span<uint> currentRow = argbScratch.Slice(width + 1, width + 1);
        Span<byte> maxDiffs = MemoryMarshal.Cast<uint, byte>(argbScratch.Slice(2 * (width + 1), maxDiffsSize));
        Span<uint> restoredRows = argbScratch.Slice((2 * (width + 1)) + maxDiffsSize, 3 * width);
        Span<byte> currentMaxDiffs = maxDiffs[..width];
        Span<byte> lowerMaxDiffs = maxDiffs.Slice(width, width);
        for (int y = 0; y < height; y++)
        {
            Span<uint> tmp32 = upperRow;
            upperRow = currentRow;
            currentRow = tmp32;

            // Copy the row and, when a next row exists, place its leftmost pixel at index width
            // so top-right predictor lookups at the right edge read currentRow[width] safely.
            Span<uint> residualRow = argb.DangerousGetRowSpan(y);
            residualRow.CopyTo(currentRow);
            if (y + 1 < height)
            {
                currentRow[width] = argb.DangerousGetRowSpan(y + 1)[0];
            }

            if (lowEffort)
            {
                PredictBatch(PredLowEffort, 0, y, width, currentRow, upperRow, residualRow);
            }
            else
            {
                if (nearLossless && maxQuantization > 1)
                {
                    // Compute maxDiffs for the lower row now, because that needs the
                    // contents of bgra for the current row, which we will overwrite with
                    // residuals before proceeding with the next row.
                    Span<byte> tmp8 = currentMaxDiffs;
                    currentMaxDiffs = lowerMaxDiffs;
                    lowerMaxDiffs = tmp8;
                    if (y + 2 < height)
                    {
                        MaxDiffsForRow(
                            argb.DangerousGetRowSpan(y),
                            argb.DangerousGetRowSpan(y + 1),
                            argb.DangerousGetRowSpan(y + 2),
                            lowerMaxDiffs,
                            usedSubtractGreen,
                            restoredRows);
                    }
                }

                ReadOnlySpan<uint> modesRow = modes.DangerousGetRowSpan(y >> bits);
                for (int x = 0; x < width;)
                {
                    int mode = (int)((modesRow[x >> bits] >> 8) & 0xff);
                    int xEnd = x + (1 << bits);
                    if (xEnd > width)
                    {
                        xEnd = width;
                    }

                    GetResidual(
                        width,
                        height,
                        upperRow,
                        currentRow,
                        currentMaxDiffs,
                        mode,
                        x,
                        xEnd,
                        y,
                        maxQuantization,
                        transparentColorMode,
                        usedSubtractGreen,
                        nearLossless,
                        residualRow[x..]);

                    x = xEnd;
                }
            }
        }
    }

    /// <summary>
    /// Computes the prediction residuals of a run of pixels in one row. The first pixel of a row and all pixels of the first row
    /// use fixed predictors, because their neighbors are not available.
    /// </summary>
    /// <param name="mode">The predictor mode.</param>
    /// <param name="xStart">The column of the first pixel.</param>
    /// <param name="y">The row.</param>
    /// <param name="numPixels">The number of pixels.</param>
    /// <param name="currentSpan">The current row.</param>
    /// <param name="upperSpan">The row above.</param>
    /// <param name="outputSpan">Receives the residuals.</param>
    private static void PredictBatch(
        int mode,
        int xStart,
        int y,
        int numPixels,
        Span<uint> currentSpan,
        Span<uint> upperSpan,
        Span<uint> outputSpan)
    {
        ref uint current = ref MemoryMarshal.GetReference(currentSpan);
        ref uint upper = ref MemoryMarshal.GetReference(upperSpan);
        ref uint output = ref MemoryMarshal.GetReference(outputSpan);
        if (xStart == 0)
        {
            // The first pixel of the image uses black (mode 0), and the first pixel of the other rows the top pixel (mode 2). Neither mode reads the left
            // pixel, which is before the start of the row.
            LosslessUtils.PredictorSub(y == 0 ? 0 : 2, ref current, ref upper, 1, ref output);
            ++xStart;
            output = ref Unsafe.Add(ref output, (nuint)1);
            --numPixels;
        }

        // The first row has no row above. It uses the left predictor, which does not read the upper row.
        ref uint currentX = ref Unsafe.Add(ref current, (uint)xStart);
        ref uint upperX = ref Unsafe.Add(ref upper, (uint)xStart);
        LosslessUtils.PredictorSub(y == 0 ? 1 : mode, ref currentX, ref upperX, numPixels, ref output);
    }

    /// <summary>
    /// Gets the number of pixels that hold the maximum differences of two rows: 2 * <paramref name="width"/> bytes, rounded up to whole pixels.
    /// </summary>
    /// <param name="width">The image width in pixels.</param>
    /// <returns>The number of pixels.</returns>
    private static int GetMaxDiffsScratchSize(int width) => ((2 * width) + 3) / 4;

    /// <summary>
    /// Computes, for each pixel of a row except the first and the last, the largest channel difference to its 4 neighbors.
    /// When the subtract green transform was applied, the pixels are restored before the comparison.
    /// </summary>
    /// <param name="upRow">The pixels of the row above.</param>
    /// <param name="currentRow">The pixels of the row. The three rows have the same length.</param>
    /// <param name="downRow">The pixels of the row below.</param>
    /// <param name="maxDiffs">Receives the largest difference of each pixel.</param>
    /// <param name="usedSubtractGreen">Whether the subtract green transform was applied to the pixels.</param>
    /// <param name="restoredRows">A scratch buffer of three rows of at least the row length for the restored pixels.</param>
    private static void MaxDiffsForRow(
        ReadOnlySpan<uint> upRow,
        ReadOnlySpan<uint> currentRow,
        ReadOnlySpan<uint> downRow,
        Span<byte> maxDiffs,
        bool usedSubtractGreen,
        Span<uint> restoredRows)
    {
        int width = currentRow.Length;
        if (width <= 2)
        {
            return;
        }

        if (usedSubtractGreen)
        {
            // The owner transform restores copies of the three rows. Thus each pixel is restored one time, and not once for each neighbor.
            Span<uint> restored = restoredRows[..(3 * width)];
            upRow.CopyTo(restored);
            currentRow.CopyTo(restored[width..]);
            downRow.CopyTo(restored[(2 * width)..]);
            LosslessUtils.AddGreenToBlueAndRed(restored);
            upRow = restored[..width];
            currentRow = restored.Slice(width, width);
            downRow = restored.Slice(2 * width, width);
        }

        ref uint up = ref MemoryMarshal.GetReference(upRow);
        ref uint current = ref MemoryMarshal.GetReference(currentRow);
        ref uint down = ref MemoryMarshal.GetReference(downRow);
        ref byte diffs = ref MemoryMarshal.GetReference(maxDiffs);

        // The outputs are the pixels 1 to width - 2. A block reads the left and right neighbors at -1 and +1, so the last block reads at
        // most the pixel width - 1. A block computes four vectors of pixels, one pixel in each 32-bit lane, and narrows them in order to
        // one vector of bytes. The same column flows through descending widths, and the scalar form computes the remainder.
        nuint end = (uint)(width - 1);
        nuint x = 1;
        if (Vector512.IsHardwareAccelerated)
        {
            nuint lanes = (uint)Vector512<uint>.Count;
            for (; x + (4 * lanes) <= end; x += 4 * lanes)
            {
                Vector512<uint> d0 = MaxDiffAroundPixel(
                    Vector512.LoadUnsafe(ref current, x),
                    Vector512.LoadUnsafe(ref up, x),
                    Vector512.LoadUnsafe(ref down, x),
                    Vector512.LoadUnsafe(ref current, x - 1),
                    Vector512.LoadUnsafe(ref current, x + 1));

                nuint x1 = x + lanes;
                Vector512<uint> d1 = MaxDiffAroundPixel(
                    Vector512.LoadUnsafe(ref current, x1),
                    Vector512.LoadUnsafe(ref up, x1),
                    Vector512.LoadUnsafe(ref down, x1),
                    Vector512.LoadUnsafe(ref current, x1 - 1),
                    Vector512.LoadUnsafe(ref current, x1 + 1));

                nuint x2 = x1 + lanes;
                Vector512<uint> d2 = MaxDiffAroundPixel(
                    Vector512.LoadUnsafe(ref current, x2),
                    Vector512.LoadUnsafe(ref up, x2),
                    Vector512.LoadUnsafe(ref down, x2),
                    Vector512.LoadUnsafe(ref current, x2 - 1),
                    Vector512.LoadUnsafe(ref current, x2 + 1));

                nuint x3 = x2 + lanes;
                Vector512<uint> d3 = MaxDiffAroundPixel(
                    Vector512.LoadUnsafe(ref current, x3),
                    Vector512.LoadUnsafe(ref up, x3),
                    Vector512.LoadUnsafe(ref down, x3),
                    Vector512.LoadUnsafe(ref current, x3 - 1),
                    Vector512.LoadUnsafe(ref current, x3 + 1));

                // Each lane holds a value from 0 to 255, so the truncating narrows keep each value.
                Vector512.Narrow(Vector512.Narrow(d0, d1), Vector512.Narrow(d2, d3)).StoreUnsafe(ref diffs, x);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint lanes = (uint)Vector256<uint>.Count;
            for (; x + (4 * lanes) <= end; x += 4 * lanes)
            {
                Vector256<uint> d0 = MaxDiffAroundPixel(
                    Vector256.LoadUnsafe(ref current, x),
                    Vector256.LoadUnsafe(ref up, x),
                    Vector256.LoadUnsafe(ref down, x),
                    Vector256.LoadUnsafe(ref current, x - 1),
                    Vector256.LoadUnsafe(ref current, x + 1));

                nuint x1 = x + lanes;
                Vector256<uint> d1 = MaxDiffAroundPixel(
                    Vector256.LoadUnsafe(ref current, x1),
                    Vector256.LoadUnsafe(ref up, x1),
                    Vector256.LoadUnsafe(ref down, x1),
                    Vector256.LoadUnsafe(ref current, x1 - 1),
                    Vector256.LoadUnsafe(ref current, x1 + 1));

                nuint x2 = x1 + lanes;
                Vector256<uint> d2 = MaxDiffAroundPixel(
                    Vector256.LoadUnsafe(ref current, x2),
                    Vector256.LoadUnsafe(ref up, x2),
                    Vector256.LoadUnsafe(ref down, x2),
                    Vector256.LoadUnsafe(ref current, x2 - 1),
                    Vector256.LoadUnsafe(ref current, x2 + 1));

                nuint x3 = x2 + lanes;
                Vector256<uint> d3 = MaxDiffAroundPixel(
                    Vector256.LoadUnsafe(ref current, x3),
                    Vector256.LoadUnsafe(ref up, x3),
                    Vector256.LoadUnsafe(ref down, x3),
                    Vector256.LoadUnsafe(ref current, x3 - 1),
                    Vector256.LoadUnsafe(ref current, x3 + 1));

                // Each lane holds a value from 0 to 255, so the truncating narrows keep each value.
                Vector256.Narrow(Vector256.Narrow(d0, d1), Vector256.Narrow(d2, d3)).StoreUnsafe(ref diffs, x);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint lanes = (uint)Vector128<uint>.Count;
            for (; x + (4 * lanes) <= end; x += 4 * lanes)
            {
                Vector128<uint> d0 = MaxDiffAroundPixel(
                    Vector128.LoadUnsafe(ref current, x),
                    Vector128.LoadUnsafe(ref up, x),
                    Vector128.LoadUnsafe(ref down, x),
                    Vector128.LoadUnsafe(ref current, x - 1),
                    Vector128.LoadUnsafe(ref current, x + 1));

                nuint x1 = x + lanes;
                Vector128<uint> d1 = MaxDiffAroundPixel(
                    Vector128.LoadUnsafe(ref current, x1),
                    Vector128.LoadUnsafe(ref up, x1),
                    Vector128.LoadUnsafe(ref down, x1),
                    Vector128.LoadUnsafe(ref current, x1 - 1),
                    Vector128.LoadUnsafe(ref current, x1 + 1));

                nuint x2 = x1 + lanes;
                Vector128<uint> d2 = MaxDiffAroundPixel(
                    Vector128.LoadUnsafe(ref current, x2),
                    Vector128.LoadUnsafe(ref up, x2),
                    Vector128.LoadUnsafe(ref down, x2),
                    Vector128.LoadUnsafe(ref current, x2 - 1),
                    Vector128.LoadUnsafe(ref current, x2 + 1));

                nuint x3 = x2 + lanes;
                Vector128<uint> d3 = MaxDiffAroundPixel(
                    Vector128.LoadUnsafe(ref current, x3),
                    Vector128.LoadUnsafe(ref up, x3),
                    Vector128.LoadUnsafe(ref down, x3),
                    Vector128.LoadUnsafe(ref current, x3 - 1),
                    Vector128.LoadUnsafe(ref current, x3 + 1));

                // Each lane holds a value from 0 to 255, so the truncating narrows keep each value.
                Vector128.Narrow(Vector128.Narrow(d0, d1), Vector128.Narrow(d2, d3)).StoreUnsafe(ref diffs, x);
            }
        }

        for (; x < end; x++)
        {
            uint left = Unsafe.Add(ref current, x - 1);
            uint right = Unsafe.Add(ref current, x + 1);
            Unsafe.Add(ref diffs, x) = (byte)MaxDiffAroundPixel(Unsafe.Add(ref current, x), Unsafe.Add(ref up, x), Unsafe.Add(ref down, x), left, right);
        }
    }

    /// <summary>
    /// Gets the largest absolute channel difference of two pixels.
    /// </summary>
    /// <param name="p1">The first pixel.</param>
    /// <param name="p2">The second pixel.</param>
    /// <returns>The largest difference.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int MaxDiffBetweenPixels(uint p1, uint p2)
    {
        int diffA = Math.Abs((int)(p1 >> 24) - (int)(p2 >> 24));
        int diffR = Math.Abs((int)((p1 >> 16) & 0xff) - (int)((p2 >> 16) & 0xff));
        int diffG = Math.Abs((int)((p1 >> 8) & 0xff) - (int)((p2 >> 8) & 0xff));
        int diffB = Math.Abs((int)(p1 & 0xff) - (int)(p2 & 0xff));
        return Math.Max(Math.Max(diffA, diffR), Math.Max(diffG, diffB));
    }

    /// <summary>
    /// Gets the largest absolute channel difference of a pixel to its 4 neighbors.
    /// </summary>
    /// <param name="current">The pixel.</param>
    /// <param name="up">The pixel above.</param>
    /// <param name="down">The pixel below.</param>
    /// <param name="left">The pixel to the left.</param>
    /// <param name="right">The pixel to the right.</param>
    /// <returns>The largest difference.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int MaxDiffAroundPixel(uint current, uint up, uint down, uint left, uint right)
    {
        int diffUp = MaxDiffBetweenPixels(current, up);
        int diffDown = MaxDiffBetweenPixels(current, down);
        int diffLeft = MaxDiffBetweenPixels(current, left);
        int diffRight = MaxDiffBetweenPixels(current, right);
        return Math.Max(Math.Max(diffUp, diffDown), Math.Max(diffLeft, diffRight));
    }

    /// <summary>
    /// Gets the largest absolute channel difference of each of four pixels to its 4 neighbors.
    /// </summary>
    /// <remarks>
    /// Each 32-bit lane holds one pixel. The byte lanes give each channel difference as max - min, which is the absolute difference of
    /// the scalar form. The maxima then fold into byte 0 of each pixel: a 32-bit shift by 16 brings bytes 2 and 3 under bytes 0 and 1,
    /// and a shift by 8 brings byte 1 under byte 0. The mask keeps byte 0, so each lane holds the scalar result, from 0 to 255.
    /// </remarks>
    /// <param name="current">The pixels.</param>
    /// <param name="up">The pixels above.</param>
    /// <param name="down">The pixels below.</param>
    /// <param name="left">The pixels to the left.</param>
    /// <param name="right">The pixels to the right.</param>
    /// <returns>The largest difference of each pixel, one in each lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> MaxDiffAroundPixel(
        Vector128<uint> current,
        Vector128<uint> up,
        Vector128<uint> down,
        Vector128<uint> left,
        Vector128<uint> right)
    {
        Vector128<byte> c = current.AsByte();
        Vector128<byte> diffUp = Vector128.Max(c, up.AsByte()) - Vector128.Min(c, up.AsByte());
        Vector128<byte> diffDown = Vector128.Max(c, down.AsByte()) - Vector128.Min(c, down.AsByte());
        Vector128<byte> diffLeft = Vector128.Max(c, left.AsByte()) - Vector128.Min(c, left.AsByte());
        Vector128<byte> diffRight = Vector128.Max(c, right.AsByte()) - Vector128.Min(c, right.AsByte());
        Vector128<byte> max = Vector128.Max(Vector128.Max(diffUp, diffDown), Vector128.Max(diffLeft, diffRight));
        max = Vector128.Max(max, (max.AsUInt32() >>> 16).AsByte());
        max = Vector128.Max(max, (max.AsUInt32() >>> 8).AsByte());
        return max.AsUInt32() & Vector128.Create(0xffu);
    }

    /// <summary>
    /// Gets the largest absolute channel difference of each of eight pixels to its 4 neighbors.
    /// </summary>
    /// <remarks>
    /// The same lane layout as the 128-bit form.
    /// </remarks>
    /// <param name="current">The pixels.</param>
    /// <param name="up">The pixels above.</param>
    /// <param name="down">The pixels below.</param>
    /// <param name="left">The pixels to the left.</param>
    /// <param name="right">The pixels to the right.</param>
    /// <returns>The largest difference of each pixel, one in each lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<uint> MaxDiffAroundPixel(
        Vector256<uint> current,
        Vector256<uint> up,
        Vector256<uint> down,
        Vector256<uint> left,
        Vector256<uint> right)
    {
        Vector256<byte> c = current.AsByte();
        Vector256<byte> diffUp = Vector256.Max(c, up.AsByte()) - Vector256.Min(c, up.AsByte());
        Vector256<byte> diffDown = Vector256.Max(c, down.AsByte()) - Vector256.Min(c, down.AsByte());
        Vector256<byte> diffLeft = Vector256.Max(c, left.AsByte()) - Vector256.Min(c, left.AsByte());
        Vector256<byte> diffRight = Vector256.Max(c, right.AsByte()) - Vector256.Min(c, right.AsByte());
        Vector256<byte> max = Vector256.Max(Vector256.Max(diffUp, diffDown), Vector256.Max(diffLeft, diffRight));
        max = Vector256.Max(max, (max.AsUInt32() >>> 16).AsByte());
        max = Vector256.Max(max, (max.AsUInt32() >>> 8).AsByte());
        return max.AsUInt32() & Vector256.Create(0xffu);
    }

    /// <summary>
    /// Gets the largest absolute channel difference of each of sixteen pixels to its 4 neighbors.
    /// </summary>
    /// <remarks>
    /// The same lane layout as the 128-bit form.
    /// </remarks>
    /// <param name="current">The pixels.</param>
    /// <param name="up">The pixels above.</param>
    /// <param name="down">The pixels below.</param>
    /// <param name="left">The pixels to the left.</param>
    /// <param name="right">The pixels to the right.</param>
    /// <returns>The largest difference of each pixel, one in each lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<uint> MaxDiffAroundPixel(
        Vector512<uint> current,
        Vector512<uint> up,
        Vector512<uint> down,
        Vector512<uint> left,
        Vector512<uint> right)
    {
        Vector512<byte> c = current.AsByte();
        Vector512<byte> diffUp = Vector512.Max(c, up.AsByte()) - Vector512.Min(c, up.AsByte());
        Vector512<byte> diffDown = Vector512.Max(c, down.AsByte()) - Vector512.Min(c, down.AsByte());
        Vector512<byte> diffLeft = Vector512.Max(c, left.AsByte()) - Vector512.Min(c, left.AsByte());
        Vector512<byte> diffRight = Vector512.Max(c, right.AsByte()) - Vector512.Min(c, right.AsByte());
        Vector512<byte> max = Vector512.Max(Vector512.Max(diffUp, diffDown), Vector512.Max(diffLeft, diffRight));
        max = Vector512.Max(max, (max.AsUInt32() >>> 16).AsByte());
        max = Vector512.Max(max, (max.AsUInt32() >>> 8).AsByte());
        return max.AsUInt32() & Vector512.Create(0xffu);
    }

    /// <summary>
    /// Applies the color transform to the pixels of one tile in place. A tile at the right or bottom edge can be smaller than the tile size.
    /// </summary>
    /// <param name="xSize">The image width.</param>
    /// <param name="ySize">The image height.</param>
    /// <param name="tileX">The column of the first pixel of the tile.</param>
    /// <param name="tileY">The row of the first pixel of the tile.</param>
    /// <param name="maxTileSize">The tile size.</param>
    /// <param name="colorTransform">The color transform multipliers.</param>
    /// <param name="argb">The image pixels. The plane has the image size.</param>
    private static void CopyTileWithColorTransform(
        int xSize,
        int ySize,
        int tileX,
        int tileY,
        int maxTileSize,
        Vp8LMultipliers colorTransform,
        Buffer2D<uint> argb)
    {
        int xScan = Math.Min(maxTileSize, xSize - tileX);
        int yEnd = Math.Min(tileY + maxTileSize, ySize);
        for (int y = tileY; y < yEnd; y++)
        {
            LosslessUtils.TransformColor(colorTransform, argb.DangerousGetRowSpan(y)[tileX..], xScan);
        }
    }

    /// <summary>
    /// Finds the color transform multipliers with the lowest estimated cost for one tile. The search first finds green-to-red, then green-to-blue
    /// and red-to-blue.
    /// </summary>
    /// <param name="tileWidth">The tile width. A tile at the right edge can be smaller than the tile size.</param>
    /// <param name="tileHeight">The tile height. A tile at the bottom edge can be smaller than the tile size.</param>
    /// <param name="prevX">The multipliers of the tile to the left.</param>
    /// <param name="prevY">The multipliers of the tile above.</param>
    /// <param name="quality">The encoding quality, from 0 to 100.</param>
    /// <param name="xSize">The image width. It is the stride of the tile rows.</param>
    /// <param name="accumulatedRedHisto">The histogram of the transformed red values of the tiles done before.</param>
    /// <param name="accumulatedBlueHisto">The histogram of the transformed blue values of the tiles done before.</param>
    /// <param name="tileArgb">The pixels of the tile, from its first pixel, with <paramref name="xSize"/> as the stride.</param>
    /// <param name="scratch">A scratch buffer with at least 256 entries.</param>
    /// <returns>The best multipliers.</returns>
    private static Vp8LMultipliers GetBestColorTransformForTile(
        int tileWidth,
        int tileHeight,
        Vp8LMultipliers prevX,
        Vp8LMultipliers prevY,
        uint quality,
        int xSize,
        ReadOnlySpan<int> accumulatedRedHisto,
        ReadOnlySpan<int> accumulatedBlueHisto,
        Span<uint> tileArgb,
        Span<int> scratch)
    {
        Vp8LMultipliers bestTx = default(Vp8LMultipliers);

        GetBestGreenToRed(tileArgb, xSize, scratch, tileWidth, tileHeight, prevX, prevY, quality, accumulatedRedHisto, ref bestTx);

        GetBestGreenRedToBlue(tileArgb, xSize, scratch, tileWidth, tileHeight, prevX, prevY, quality, accumulatedBlueHisto, ref bestTx);

        return bestTx;
    }

    /// <summary>
    /// Searches the green-to-red multiplier with the lowest estimated cost. Each iteration tries the best value plus and minus a step,
    /// and the step halves after each iteration. A higher quality runs more iterations.
    /// </summary>
    /// <param name="argb">The pixels of the tile, starting at its first pixel.</param>
    /// <param name="stride">The number of pixels between rows.</param>
    /// <param name="scratch">A scratch buffer with at least 256 entries.</param>
    /// <param name="tileWidth">The tile width.</param>
    /// <param name="tileHeight">The tile height.</param>
    /// <param name="prevX">The multipliers of the tile to the left.</param>
    /// <param name="prevY">The multipliers of the tile above.</param>
    /// <param name="quality">The encoding quality, from 0 to 100.</param>
    /// <param name="accumulatedRedHisto">The histogram of the transformed red values of the tiles done before.</param>
    /// <param name="bestTx">Receives the green-to-red multiplier.</param>
    private static void GetBestGreenToRed(
        Span<uint> argb,
        int stride,
        Span<int> scratch,
        int tileWidth,
        int tileHeight,
        Vp8LMultipliers prevX,
        Vp8LMultipliers prevY,
        uint quality,
        ReadOnlySpan<int> accumulatedRedHisto,
        ref Vp8LMultipliers bestTx)
    {
        uint maxIters = 4 + ((7 * quality) / 256);  // in range [4..6]
        int greenToRedBest = 0;
        double bestDiff = GetPredictionCostCrossColorRed(argb, stride, scratch, tileWidth, tileHeight, prevX, prevY, greenToRedBest, accumulatedRedHisto);
        for (int iter = 0; iter < (int)maxIters; iter++)
        {
            // ColorTransformDelta is a 3.5 bit fixed point, so 32 is equal to
            // one in color computation. Having initial delta here as 1 is sufficient
            // to explore the range of (-2, 2).
            int delta = 32 >> iter;

            // Try a negative and a positive delta from the best known value.
            for (int offset = -delta; offset <= delta; offset += 2 * delta)
            {
                int greenToRedCur = offset + greenToRedBest;
                double curDiff = GetPredictionCostCrossColorRed(argb, stride, scratch, tileWidth, tileHeight, prevX, prevY, greenToRedCur, accumulatedRedHisto);
                if (curDiff < bestDiff)
                {
                    bestDiff = curDiff;
                    greenToRedBest = greenToRedCur;
                }
            }
        }

        bestTx.GreenToRed = (byte)(greenToRedBest & 0xff);
    }

    /// <summary>
    /// Searches the green-to-blue and red-to-blue multipliers with the lowest estimated cost. Each iteration tries a step in each
    /// direction of <see cref="Offset"/> from the best pair, with the step sizes of <see cref="DeltaLut"/>.
    /// </summary>
    /// <param name="argb">The pixels of the tile, starting at its first pixel.</param>
    /// <param name="stride">The number of pixels between rows.</param>
    /// <param name="scratch">A scratch buffer with at least 256 entries.</param>
    /// <param name="tileWidth">The tile width.</param>
    /// <param name="tileHeight">The tile height.</param>
    /// <param name="prevX">The multipliers of the tile to the left.</param>
    /// <param name="prevY">The multipliers of the tile above.</param>
    /// <param name="quality">The encoding quality, from 0 to 100.</param>
    /// <param name="accumulatedBlueHisto">The histogram of the transformed blue values of the tiles done before.</param>
    /// <param name="bestTx">Receives the green-to-blue and red-to-blue multipliers.</param>
    private static void GetBestGreenRedToBlue(
        Span<uint> argb,
        int stride,
        Span<int> scratch,
        int tileWidth,
        int tileHeight,
        Vp8LMultipliers prevX,
        Vp8LMultipliers prevY,
        uint quality,
        ReadOnlySpan<int> accumulatedBlueHisto,
        ref Vp8LMultipliers bestTx)
    {
        int iters = (quality < 25) ? 1 : (quality > 50) ? GreenRedToBlueMaxIters : 4;
        int greenToBlueBest = 0;
        int redToBlueBest = 0;

        // Initial value at origin:
        double bestDiff = GetPredictionCostCrossColorBlue(
            argb,
            stride,
            scratch,
            tileWidth,
            tileHeight,
            prevX,
            prevY,
            greenToBlueBest,
            redToBlueBest,
            accumulatedBlueHisto);

        for (int iter = 0; iter < iters; iter++)
        {
            int delta = DeltaLut[iter];
            for (int axis = 0; axis < GreenRedToBlueNumAxis; axis++)
            {
                int greenToBlueCur = (Offset[2 * axis] * delta) + greenToBlueBest;
                int redToBlueCur = (Offset[(2 * axis) + 1] * delta) + redToBlueBest;
                double curDiff = GetPredictionCostCrossColorBlue(
                    argb,
                    stride,
                    scratch,
                    tileWidth,
                    tileHeight,
                    prevX,
                    prevY,
                    greenToBlueCur,
                    redToBlueCur,
                    accumulatedBlueHisto);

                if (curDiff < bestDiff)
                {
                    bestDiff = curDiff;
                    greenToBlueBest = greenToBlueCur;
                    redToBlueBest = redToBlueCur;
                }

                if (quality < 25 && iter == 4)
                {
                    // Only axis aligned diffs for lower quality.
                    break;  // next iter.
                }
            }

            if (delta == 2 && greenToBlueBest == 0 && redToBlueBest == 0)
            {
                // Further iterations would not help.
                break;  // out of iter-loop.
            }
        }

        bestTx.GreenToBlue = (byte)(greenToBlueBest & 0xff);
        bestTx.RedToBlue = (byte)(redToBlueBest & 0xff);
    }

    /// <summary>
    /// Estimates the cost of the transformed red values of a tile for one green-to-red multiplier. A multiplier that equals the left or the
    /// top neighbor, or that is zero, gets a cost bonus.
    /// </summary>
    /// <param name="argb">The pixels of the tile, starting at its first pixel.</param>
    /// <param name="stride">The number of pixels between rows.</param>
    /// <param name="scratch">A scratch buffer with at least 256 entries.</param>
    /// <param name="tileWidth">The tile width.</param>
    /// <param name="tileHeight">The tile height.</param>
    /// <param name="prevX">The multipliers of the tile to the left.</param>
    /// <param name="prevY">The multipliers of the tile above.</param>
    /// <param name="greenToRed">The green-to-red multiplier to test.</param>
    /// <param name="accumulatedRedHisto">The histogram of the transformed red values of the tiles done before.</param>
    /// <returns>The estimated cost. A lower value is better.</returns>
    private static double GetPredictionCostCrossColorRed(
        Span<uint> argb,
        int stride,
        Span<int> scratch,
        int tileWidth,
        int tileHeight,
        Vp8LMultipliers prevX,
        Vp8LMultipliers prevY,
        int greenToRed,
        ReadOnlySpan<int> accumulatedRedHisto)
    {
        Span<int> histo = scratch[..256];
        histo.Clear();

        ColorSpaceTransformUtils.CollectColorRedTransforms(argb, stride, tileWidth, tileHeight, greenToRed, histo);
        double curDiff = PredictionCostCrossColor(accumulatedRedHisto, histo);

        if ((byte)greenToRed == prevX.GreenToRed)
        {
            // Favor keeping the areas locally similar.
            curDiff -= 3;
        }

        if ((byte)greenToRed == prevY.GreenToRed)
        {
            // Favor keeping the areas locally similar.
            curDiff -= 3;
        }

        if (greenToRed == 0)
        {
            curDiff -= 3;
        }

        return curDiff;
    }

    /// <summary>
    /// Estimates the cost of the transformed blue values of a tile for one pair of green-to-blue and red-to-blue multipliers.
    /// A multiplier that equals the left or the top neighbor, or that is zero, gets a cost bonus.
    /// </summary>
    /// <param name="argb">The pixels of the tile, starting at its first pixel.</param>
    /// <param name="stride">The number of pixels between rows.</param>
    /// <param name="scratch">A scratch buffer with at least 256 entries.</param>
    /// <param name="tileWidth">The tile width.</param>
    /// <param name="tileHeight">The tile height.</param>
    /// <param name="prevX">The multipliers of the tile to the left.</param>
    /// <param name="prevY">The multipliers of the tile above.</param>
    /// <param name="greenToBlue">The green-to-blue multiplier to test.</param>
    /// <param name="redToBlue">The red-to-blue multiplier to test.</param>
    /// <param name="accumulatedBlueHisto">The histogram of the transformed blue values of the tiles done before.</param>
    /// <returns>The estimated cost. A lower value is better.</returns>
    private static double GetPredictionCostCrossColorBlue(
        Span<uint> argb,
        int stride,
        Span<int> scratch,
        int tileWidth,
        int tileHeight,
        Vp8LMultipliers prevX,
        Vp8LMultipliers prevY,
        int greenToBlue,
        int redToBlue,
        ReadOnlySpan<int> accumulatedBlueHisto)
    {
        Span<int> histo = scratch[..256];
        histo.Clear();

        ColorSpaceTransformUtils.CollectColorBlueTransforms(argb, stride, tileWidth, tileHeight, greenToBlue, redToBlue, histo);
        double curDiff = PredictionCostCrossColor(accumulatedBlueHisto, histo);
        if ((byte)greenToBlue == prevX.GreenToBlue)
        {
            // Favor keeping the areas locally similar.
            curDiff -= 3;
        }

        if ((byte)greenToBlue == prevY.GreenToBlue)
        {
            // Favor keeping the areas locally similar.
            curDiff -= 3;
        }

        if ((byte)redToBlue == prevX.RedToBlue)
        {
            // Favor keeping the areas locally similar.
            curDiff -= 3;
        }

        if ((byte)redToBlue == prevY.RedToBlue)
        {
            // Favor keeping the areas locally similar.
            curDiff -= 3;
        }

        if (greenToBlue == 0)
        {
            curDiff -= 3;
        }

        if (redToBlue == 0)
        {
            curDiff -= 3;
        }

        return curDiff;
    }

    /// <summary>
    /// Estimates the cost of the residual histograms of a tile. The cost favors small residuals and a low entropy of the tile and the accumulated histograms.
    /// </summary>
    /// <param name="accumulated">The alpha, red, green and blue residual histograms of the tiles done before.</param>
    /// <param name="tile">The alpha, red, green and blue residual histograms of the tile.</param>
    /// <returns>The estimated cost. A lower value is better.</returns>
    private static float PredictionCostSpatialHistogram(ReadOnlySpan<int> accumulated, ReadOnlySpan<int> tile)
    {
        double retVal = 0.0d;
        for (int i = 0; i < 4; i++)
        {
            double kExpValue = 0.94;
            ReadOnlySpan<int> tileChannel = tile.Slice(i * 256, 256);
            retVal += PredictionCostSpatial(tileChannel, 1, kExpValue);
            retVal += LosslessUtils.CombinedShannonEntropy(tileChannel, accumulated.Slice(i * 256, 256));
        }

        return (float)retVal;
    }

    /// <summary>
    /// Estimates the cost of a transformed channel histogram. The cost favors small values and a low entropy of the tile and the accumulated histograms.
    /// </summary>
    /// <param name="accumulated">The histogram of the tiles done before.</param>
    /// <param name="counts">The histogram of the tile.</param>
    /// <returns>The estimated cost. A lower value is better.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static double PredictionCostCrossColor(ReadOnlySpan<int> accumulated, ReadOnlySpan<int> counts)
    {
        // Favor low entropy, locally and globally.
        // Favor small absolute values for PredictionCostSpatial.
        const double expValue = 2.4d;
        return LosslessUtils.CombinedShannonEntropy(counts, accumulated) + PredictionCostSpatial(counts, 3, expValue);
    }

    /// <summary>
    /// Computes a negative cost bonus for values near zero. Zero adds its count with its own weight. The values from 1 to 15 and from -1 to -15
    /// add their counts with a weight that decays by 0.6 for each step away from zero.
    /// </summary>
    /// <param name="counts">The histogram of 256 values. The value 256 - i holds the count of -i.</param>
    /// <param name="weight0">The weight of the zero value.</param>
    /// <param name="expVal">The weight of the values -1 and 1.</param>
    /// <returns>The cost bonus. It is zero or negative.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static float PredictionCostSpatial(ReadOnlySpan<int> counts, int weight0, double expVal)
    {
        int significantSymbols = 256 >> 4;
        double expDecayFactor = 0.6;
        double bits = weight0 * counts[0];
        for (int i = 1; i < significantSymbols; i++)
        {
            bits += expVal * (counts[i] + counts[256 - i]);
            expVal *= expDecayFactor;
        }

        return (float)(-0.1 * bits);
    }

    /// <summary>
    /// Computes the difference of two channel values, mod 256.
    /// </summary>
    /// <param name="a">The first value.</param>
    /// <param name="b">The value to subtract.</param>
    /// <returns>The difference.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static byte NearLosslessDiff(byte a, byte b) => (byte)((a - b) & 0xff);

    /// <summary>
    /// Packs the color transform multipliers into a transform image pixel. The alpha is 255, bits 0-7 hold green-to-red, bits 8-15
    /// green-to-blue and bits 16-23 red-to-blue.
    /// </summary>
    /// <param name="m">The multipliers.</param>
    /// <returns>The transform image pixel.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static uint MultipliersToColorCode(Vp8LMultipliers m) => 0xff000000u | ((uint)m.RedToBlue << 16) | ((uint)m.GreenToBlue << 8) | m.GreenToRed;

    /// <summary>
    /// Copies <paramref name="count"/> pixels starting at column <paramref name="startX"/> of row <paramref name="y"/>.
    /// If the range extends one pixel past the right edge, this helper reads that extra pixel from column 0 of row <c>y + 1</c>.
    /// </summary>
    /// <param name="argb">The source ARGB buffer.</param>
    /// <param name="y">The row index.</param>
    /// <param name="startX">The starting column on row <paramref name="y"/>.</param>
    /// <param name="count">The number of pixels to copy.</param>
    /// <param name="destination">The destination span.</param>
    private static void CopyRowWithRightWrap(Buffer2D<uint> argb, int y, int startX, int count, Span<uint> destination)
    {
        ReadOnlySpan<uint> row = argb.DangerousGetRowSpan(y);
        int inRowCount = Math.Min(count, row.Length - startX);
        row.Slice(startX, inRowCount).CopyTo(destination);

        if (inRowCount < count)
        {
            // At the right edge, the extra lookahead pixel wraps to the leftmost pixel of the next row.
            destination[inRowCount] = argb.DangerousGetRowSpan(y + 1)[0];
        }
    }
}
