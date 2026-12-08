// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;

/// <summary>
/// Chooses the VarDCT transform strategy of each eight-by-eight block, as libjxl does.
/// </summary>
/// <remarks>
/// <para>
/// The search runs at effort 5 and higher. Lower efforts use DCT8 for every block. The search first chooses the best eight-by-eight
/// transform of each block. Effort 5 tries DCT8, DCT4X4, DCT2X2 and IDENTITY. Effort 6 and higher also try DCT4X8, DCT8X4 and the
/// four AFV transforms. Then the search merges blocks into larger DCTs, up to 64x64, when the estimated cost decreases. Effort 5
/// tries only the merges at aligned positions. Effort 6 and higher also try 16x16 and 32x32 merges at unaligned positions.
/// </para>
/// <para>
/// The cost of a transform is an estimate of the bits of its quantized coefficients, plus a masked estimate of the
/// quantization error in the samples. The search works on tiles of 64x64 samples. No transform crosses a tile edge.
/// The search does not try DCT8X32, DCT32X8 or the transforms larger than 64x64, as libjxl does not.
/// </para>
/// </remarks>
internal sealed class JxlAcStrategySearch : IDisposable
{
    /// <summary>
    /// The spatial width and height of one block.
    /// </summary>
    private const int BlockDimension = 8;

    /// <summary>
    /// The width and height of one search tile in blocks. A tile is also one color correlation tile.
    /// </summary>
    private const int TileBlocks = 8;

    /// <summary>
    /// The width and height of one search tile in samples. It is also the row stride of the tile copies.
    /// </summary>
    private const int TileDimension = TileBlocks * BlockDimension;

    /// <summary>
    /// The number of samples in one tile plane.
    /// </summary>
    private const int TileArea = TileDimension * TileDimension;

    /// <summary>
    /// The coefficient count of the largest searched transform, DCT64X64.
    /// </summary>
    private const int MaximumCoefficientArea = TileArea;

    /// <summary>
    /// The number of quantization matrix families that the searched strategies use: from DCT8 to DCT64X32.
    /// </summary>
    private const int MatrixFamilyCount = 13;

    /// <summary>
    /// The offset of the three tile sample planes in X, Y, B order. The search copies a tile here only when an allocator segment
    /// divides the tile rows of a plane.
    /// </summary>
    private const int PixelsOffset = 0;

    /// <summary>
    /// The offset of the tile copy of the per-sample masking field, used together with the tile sample planes.
    /// </summary>
    private const int MaskOffset = PixelsOffset + (3 * TileArea);

    /// <summary>
    /// The offset of the three coefficient planes of the current candidate.
    /// </summary>
    private const int CoefficientsOffset = MaskOffset + TileArea;

    /// <summary>
    /// The offset of the dequantized quantization error of one channel.
    /// </summary>
    private const int ErrorOffset = CoefficientsOffset + (3 * MaximumCoefficientArea);

    /// <summary>
    /// The offset of the spatial quantization error of one channel.
    /// </summary>
    private const int SpatialOffset = ErrorOffset + MaximumCoefficientArea;

    /// <summary>
    /// The offset of the transform scratch storage.
    /// </summary>
    private const int ScratchOffset = SpatialOffset + MaximumCoefficientArea;

    /// <summary>
    /// The low bit of a stored strategy byte. It marks the first block of a transform; the higher bits hold the raw strategy.
    /// </summary>
    private const byte FirstBlockFlag = 1;

    /// <summary>
    /// The raw DCT8 strategy.
    /// </summary>
    private const byte Dct = 0;

    /// <summary>
    /// The raw IDENTITY strategy.
    /// </summary>
    private const byte Identity = 1;

    /// <summary>
    /// The raw DCT2X2 strategy.
    /// </summary>
    private const byte Dct2X2 = 2;

    /// <summary>
    /// The raw DCT16X16 strategy.
    /// </summary>
    private const byte Dct16X16 = 4;

    /// <summary>
    /// The raw DCT32X32 strategy.
    /// </summary>
    private const byte Dct32X32 = 5;

    /// <summary>
    /// The raw DCT16X8 strategy: sixteen rows and eight columns.
    /// </summary>
    private const byte Dct16X8 = 6;

    /// <summary>
    /// The raw DCT8X16 strategy: eight rows and sixteen columns.
    /// </summary>
    private const byte Dct8X16 = 7;

    /// <summary>
    /// The raw DCT32X16 strategy: 32 rows and sixteen columns.
    /// </summary>
    private const byte Dct32X16 = 10;

    /// <summary>
    /// The raw DCT16X32 strategy: sixteen rows and 32 columns.
    /// </summary>
    private const byte Dct16X32 = 11;

    /// <summary>
    /// The raw DCT64X64 strategy.
    /// </summary>
    private const byte Dct64X64 = 18;

    /// <summary>
    /// The raw DCT64X32 strategy: 64 rows and 32 columns.
    /// </summary>
    private const byte Dct64X32 = 19;

    /// <summary>
    /// The raw DCT32X64 strategy: 32 rows and 64 columns.
    /// </summary>
    private const byte Dct32X64 = 20;

    /// <summary>
    /// The libjxl speed tier of effort 5. This tier and the faster tiers skip the unaligned merges.
    /// </summary>
    private const int HareSpeedTier = 5;

    /// <summary>
    /// The libjxl speed tier of effort 9. This tier and the faster tiers try the unaligned 32x32 merges at even positions only.
    /// </summary>
    private const int TortoiseSpeedTier = 1;

    /// <summary>
    /// The multiplier of the DCT16X8 and DCT8X16 cost. Values above one make the merge harder and reduce ringing.
    /// </summary>
    private const float EntropyMultiplier16X8 = 1.21F;

    /// <summary>
    /// The multiplier of the DCT16X16 cost.
    /// </summary>
    private const float EntropyMultiplier16X16 = 1.34F;

    /// <summary>
    /// The multiplier of the DCT16X32 and DCT32X16 cost.
    /// </summary>
    private const float EntropyMultiplier16X32 = 1.49F;

    /// <summary>
    /// The multiplier of the DCT32X32 cost.
    /// </summary>
    private const float EntropyMultiplier32X32 = 1.48F;

    /// <summary>
    /// The multiplier of the DCT64X32 and DCT32X64 cost.
    /// </summary>
    private const float EntropyMultiplier64X32 = 2.25F;

    /// <summary>
    /// The multiplier of the DCT64X64 cost.
    /// </summary>
    private const float EntropyMultiplier64X64 = 2.25F;

    /// <summary>
    /// The pooled tile workspace.
    /// </summary>
    private readonly IMemoryOwner<float> buffer;

    /// <summary>
    /// The libjxl speed tier: ten minus the effort.
    /// </summary>
    private readonly int speedTier;

    /// <summary>
    /// The weight of the information loss against the bit estimate, scaled by the distance.
    /// </summary>
    private readonly float infoLossMultiplier;

    /// <summary>
    /// The weight of the estimated bits of the nonzero count, scaled by the distance.
    /// </summary>
    private readonly float zerosMultiplier;

    /// <summary>
    /// The weight of the sum of square roots of the quantized magnitudes, scaled by the distance.
    /// </summary>
    private readonly float costDelta;

    /// <summary>
    /// The multiplier of the best eight-by-eight cost. It favors small transforms at small distances.
    /// </summary>
    private readonly float multiplier8X8;

    /// <summary>
    /// The length of the transform scratch storage in floats.
    /// </summary>
    private readonly int scratchLength;

    /// <summary>
    /// The length of all weight planes. The dequantization planes follow at this distance.
    /// </summary>
    private readonly int matrixLength;

    /// <summary>
    /// The offset of the three weight planes of each matrix family in the matrices of <see cref="Search"/>.
    /// </summary>
    private InlineArray13<int> matrixOffsets;

    /// <summary>
    /// The cost multiplier of each eight-by-eight candidate, with the distance adjustments applied.
    /// </summary>
    private InlineArray10<float> multipliers8X8;

    /// <summary>
    /// The width of the current tile in blocks, from one through eight.
    /// </summary>
    private int tileColumns;

    /// <summary>
    /// The height of the current tile in blocks, from one through eight.
    /// </summary>
    private int tileRows;

    /// <summary>
    /// The Y-to-X, zero and Y-to-B correlation factors of the current tile.
    /// </summary>
    private InlineArray3<float> correlations;

    /// <summary>
    /// The initial quantization field of the current tile, with a row stride of eight.
    /// </summary>
    private InlineArray64<float> tileQuantField;

    /// <summary>
    /// The strategy bytes of the current tile, with a row stride of eight, in the decoder layout.
    /// </summary>
    private InlineArray64<byte> tileStrategies;

    /// <summary>
    /// The current cost of each block of the tile. A transform stores its cost at its first block and zero at its other blocks.
    /// </summary>
    private InlineArray64<float> entropyEstimates;

    /// <summary>
    /// The merge priority of each block of the tile. A merge never covers a block that a merge of equal or higher priority covers.
    /// </summary>
    private InlineArray64<byte> priorities;

    /// <summary>
    /// Initializes a new instance of the <see cref="JxlAcStrategySearch"/> class.
    /// </summary>
    /// <param name="allocator">The allocator of the workspace.</param>
    /// <param name="distance">The positive perceptual distance.</param>
    /// <param name="effort">The effort, from 5 to 10. See <see cref="UsesSearch"/>.</param>
    /// <param name="matrixOffsets">The offset of the three weight planes of each family in the matrices of <see cref="Search"/>.</param>
    /// <param name="matrixLength">The length of all weight planes. The dequantization planes follow at this offset.</param>
    public JxlAcStrategySearch(
        MemoryAllocator allocator,
        float distance,
        int effort,
        ReadOnlySpan<int> matrixOffsets,
        int matrixLength)
    {
        this.speedTier = 10 - effort;

        // The cost has two parts: an estimate of the bits of the block and the information loss of the quantization.
        // The distance scales the weights of both parts.
        const float bias = 0.13731742964354549F;
        float ratio = (distance + bias) / (1F + bias);
        this.infoLossMultiplier = 1.2F * Numerics.Pow(ratio, 0.33677806662454718F);
        this.zerosMultiplier = 9.3089059022677905F * Numerics.Pow(ratio, 0.50990926717963703F);
        this.costDelta = 10.833273317067883F * Numerics.Pow(ratio, 0.36702940662370243F);
        this.multiplier8X8 = 1F + (-0.4F / (distance + 1.4F));

        // The distance adjustments of the eight-by-eight candidates do not depend on the block. Compute them once.
        ReadOnlySpan<byte> strategies = Strategies8X8;
        ReadOnlySpan<double> multipliers = Multipliers8X8;
        Span<float> adjusted = this.multipliers8X8;
        for (int i = 0; i < strategies.Length; i++)
        {
            byte strategy = strategies[i];
            float multiplier = (float)(multipliers[i] / multipliers[0]);

            // Favor DCT2X2 and IDENTITY at high quality.
            if ((strategy == Dct2X2 || strategy == Identity) && distance < 5F)
            {
                float qualityRatio = (5F - distance) / 5F;
                float weight = qualityRatio * qualityRatio;
                multiplier -= 0.4F * weight;
            }

            // Avoid the other split transforms at low quality.
            if (strategy != Dct && strategy != Dct2X2 && strategy != Identity && distance > 4F)
            {
                float scale = 1F;
                if (distance < 12F)
                {
                    scale *= (float)((12.0 - 4.0) / (distance - 4.0));
                }

                multiplier += 0.5F * scale;
            }

            adjusted[i] = multiplier;
        }

        // The searched strategies use the matrix families 0 to 12. Each family has three component planes. The caller
        // generates the matrices once for the frame and passes them to each search.
        matrixOffsets[..MatrixFamilyCount].CopyTo(this.matrixOffsets);
        this.scratchLength = JxlDct.GetScratchLength(Dct64X64);
        this.matrixLength = matrixLength;
        this.buffer = allocator.Allocate<float>(ScratchOffset + this.scratchLength);
    }

    /// <summary>
    /// Gets the eight-by-eight candidates in the order of the search. DCT8 is first: it wins a tie.
    /// </summary>
    private static ReadOnlySpan<byte> Strategies8X8 => [Dct, 3, Dct2X2, 12, 13, Identity, 14, 15, 16, 17];

    /// <summary>
    /// Gets the slowest speed tier that tries each eight-by-eight candidate.
    /// </summary>
    private static ReadOnlySpan<byte> SpeedTierLimits8X8 => [9, 5, 5, 4, 4, 5, 4, 4, 4, 4];

    /// <summary>
    /// Gets the cost multiplier of each eight-by-eight candidate, before the division by the DCT8 multiplier.
    /// </summary>
    private static ReadOnlySpan<double> Multipliers8X8 =>
    [
        0.8, 1.08, 0.95, 0.85931637428340035, 0.85931637428340035, 1.0427542510634957,
        0.81779489591359944, 0.81779489591359944, 0.81779489591359944, 0.81779489591359944
    ];

    /// <summary>
    /// Gets the merge candidates in the order of the search: DCT16X8, DCT8X16, DCT16X32, DCT32X16, DCT64X32 and DCT32X64.
    /// </summary>
    private static ReadOnlySpan<byte> MergeStrategies => [Dct16X8, Dct8X16, Dct16X32, Dct32X16, Dct64X32, Dct32X64];

    /// <summary>
    /// Gets the priority of each merge candidate.
    /// </summary>
    private static ReadOnlySpan<byte> MergePriorities => [2, 2, 4, 4, 6, 6];

    /// <summary>
    /// Gets the cost multiplier of each merge candidate.
    /// </summary>
    private static ReadOnlySpan<float> MergeMultipliers =>
    [
        EntropyMultiplier16X8, EntropyMultiplier16X8, EntropyMultiplier16X32, EntropyMultiplier16X32, EntropyMultiplier64X32, EntropyMultiplier64X32
    ];

    /// <summary>
    /// Gets the masking offset of each channel. A larger offset gives the error of that channel more weight.
    /// </summary>
    private static ReadOnlySpan<float> MaskOffsets => [12F, 0F, 4F];

    /// <summary>
    /// Gets the loss weight of each channel: 8.2^8, 1 and 1.03^8. The loss sums eighth powers, so these are eighth powers too.
    /// </summary>
    private static ReadOnlySpan<float> ChannelMultipliers => [20441408.586549744F, 1F, 1.2667700813876164F];

    /// <summary>
    /// Gets a value indicating whether an effort runs the strategy search. Lower efforts use DCT8 for every block.
    /// </summary>
    /// <param name="effort">The effort, from 1 to 10.</param>
    /// <returns><see langword="true"/> at effort 5 and higher.</returns>
    public static bool UsesSearch(int effort) => effort >= 5;

    /// <summary>
    /// Chooses the transform strategy of every block of the frame.
    /// </summary>
    /// <param name="opsinX">The X plane, after the inverse Gaborish filter, padded with edge samples to a multiple of eight on both axes.</param>
    /// <param name="opsinY">The Y plane, with the same layout.</param>
    /// <param name="opsinB">The B plane, with the same layout.</param>
    /// <param name="quantField">The initial quantization field, with one positive value for each block.</param>
    /// <param name="masking">The per-sample masking field. It has the size of the X, Y and B planes.</param>
    /// <param name="correlationX">The Y-to-X correlation map, with one value for each 64x64 tile.</param>
    /// <param name="correlationB">The Y-to-B correlation map, with one value for each 64x64 tile.</param>
    /// <param name="baseCorrelationX">The base Y-to-X correlation of the frame.</param>
    /// <param name="baseCorrelationB">The base Y-to-B correlation of the frame.</param>
    /// <param name="colorScale">The scale of one correlation map step: one divided by the color factor.</param>
    /// <param name="matrices">
    /// The weight planes of the matrix families 0 to 12, then their dequantization planes, as
    /// <see cref="JxlQuantization.GenerateLibraryMatrices"/> writes them. The lowest-frequency weights are zero.
    /// </param>
    /// <param name="strategies">
    /// The output map, with one byte for each block. Bit zero marks the first block of a transform; the higher bits hold the raw strategy.
    /// </param>
    /// <param name="cancellationToken">The token that the method checks before each tile.</param>
    /// <remarks>
    /// The search reads each tile's quantization field and correlation values only. Thus the result does not depend on the tile order.
    /// </remarks>
    public void Search(
        Buffer2D<float> opsinX,
        Buffer2D<float> opsinY,
        Buffer2D<float> opsinB,
        Buffer2D<float> quantField,
        Buffer2D<float> masking,
        Buffer2D<sbyte> correlationX,
        Buffer2D<sbyte> correlationB,
        float baseCorrelationX,
        float baseCorrelationB,
        float colorScale,
        ReadOnlySpan<float> matrices,
        Buffer2D<byte> strategies,
        CancellationToken cancellationToken)
    {
        int blockColumns = strategies.Width;
        int blockRows = strategies.Height;
        int planeWidth = opsinX.Width;
        Span<float> buffer = this.buffer.Memory.Span;
        Span<float> pixelCopies = buffer.Slice(PixelsOffset, 3 * TileArea);
        Span<float> maskCopy = buffer.Slice(MaskOffset, TileArea);
        Span<float> quant = this.tileQuantField;
        Span<byte> tileStrategies = this.tileStrategies;
        for (int tileY = 0; tileY * TileBlocks < blockRows; tileY++)
        {
            for (int tileX = 0; tileX * TileBlocks < blockColumns; tileX++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int blockX = tileX * TileBlocks;
                int blockY = tileY * TileBlocks;
                this.tileColumns = Math.Min(TileBlocks, blockColumns - blockX);
                this.tileRows = Math.Min(TileBlocks, blockRows - blockY);

                // All transforms of the tile read the samples from one span for each plane, with one stride. When the tile rows of
                // each plane share one allocator segment, the spans are the plane rows, with the plane width as stride. Otherwise the
                // tile is copied into contiguous planes with a stride of 64. Both give each transform the same samples.
                int width = this.tileColumns * BlockDimension;
                int height = this.tileRows * BlockDimension;
                int pixelX = blockX * BlockDimension;
                int pixelY = blockY * BlockDimension;
                int padding = (height - 1) * planeWidth;
                ReadOnlySpan<float> pixelsX;
                ReadOnlySpan<float> pixelsY;
                ReadOnlySpan<float> pixelsB;
                ReadOnlySpan<float> mask;
                int stride;
                if (opsinX.DangerousTryGetPaddedRowSpan(pixelY, padding, out Span<float> rowsX)
                    && opsinY.DangerousTryGetPaddedRowSpan(pixelY, padding, out Span<float> rowsY)
                    && opsinB.DangerousTryGetPaddedRowSpan(pixelY, padding, out Span<float> rowsB)
                    && masking.DangerousTryGetPaddedRowSpan(pixelY, padding, out Span<float> rowsMask))
                {
                    pixelsX = rowsX[pixelX..];
                    pixelsY = rowsY[pixelX..];
                    pixelsB = rowsB[pixelX..];
                    mask = rowsMask[pixelX..];
                    stride = planeWidth;
                }
                else
                {
                    for (int y = 0; y < height; y++)
                    {
                        int offset = y * TileDimension;
                        opsinX.DangerousGetRowSpan(pixelY + y).Slice(pixelX, width).CopyTo(pixelCopies.Slice(offset, width));
                        opsinY.DangerousGetRowSpan(pixelY + y).Slice(pixelX, width).CopyTo(pixelCopies.Slice(TileArea + offset, width));
                        opsinB.DangerousGetRowSpan(pixelY + y).Slice(pixelX, width).CopyTo(pixelCopies.Slice((2 * TileArea) + offset, width));
                        masking.DangerousGetRowSpan(pixelY + y).Slice(pixelX, width).CopyTo(maskCopy.Slice(offset, width));
                    }

                    pixelsX = pixelCopies[..TileArea];
                    pixelsY = pixelCopies.Slice(TileArea, TileArea);
                    pixelsB = pixelCopies.Slice(2 * TileArea, TileArea);
                    mask = maskCopy;
                    stride = TileDimension;
                }

                for (int y = 0; y < this.tileRows; y++)
                {
                    quantField.DangerousGetRowSpan(blockY + y).Slice(blockX, this.tileColumns).CopyTo(quant.Slice(y * TileBlocks, this.tileColumns));
                }

                // The correlation tile is the search tile. Y has no correlation term.
                this.correlations[0] = baseCorrelationX + (correlationX.DangerousGetRowSpan(tileY)[tileX] * colorScale);
                this.correlations[1] = 0F;
                this.correlations[2] = baseCorrelationB + (correlationB.DangerousGetRowSpan(tileY)[tileX] * colorScale);

                this.ProcessTile(buffer, pixelsX, pixelsY, pixelsB, mask, stride, matrices);
                for (int y = 0; y < this.tileRows; y++)
                {
                    tileStrategies.Slice(y * TileBlocks, this.tileColumns).CopyTo(strategies.DangerousGetRowSpan(blockY + y).Slice(blockX, this.tileColumns));
                }
            }
        }
    }

    /// <inheritdoc />
    public void Dispose() => this.buffer.Dispose();

    /// <summary>
    /// Chooses the strategies of the current tile.
    /// </summary>
    /// <param name="buffer">The tile workspace.</param>
    /// <param name="pixelsX">The X samples of the tile, from the tile origin, with the row stride <paramref name="stride"/>.</param>
    /// <param name="pixelsY">The Y samples of the tile, with the layout of <paramref name="pixelsX"/>.</param>
    /// <param name="pixelsB">The B samples of the tile, with the layout of <paramref name="pixelsX"/>.</param>
    /// <param name="mask">The masking field of the tile, with the layout of <paramref name="pixelsX"/>.</param>
    /// <param name="stride">The row stride of the samples and of the masking field.</param>
    /// <param name="matrices">The weight planes, then the dequantization planes, at <see cref="matrixOffsets"/>.</param>
    /// <remarks>
    /// First the search chooses the best eight-by-eight transform of each block. Then it merges blocks into larger transforms,
    /// from the smallest merges up, when a larger transform costs less than the current transforms that it covers.
    /// DCT16X8 and DCT8X16 compete fairly in one step, as do DCT32X16 and DCT16X32, and DCT64X32 and DCT32X64.
    /// </remarks>
    private void ProcessTile(
        Span<float> buffer,
        ReadOnlySpan<float> pixelsX,
        ReadOnlySpan<float> pixelsY,
        ReadOnlySpan<float> pixelsB,
        ReadOnlySpan<float> mask,
        int stride,
        ReadOnlySpan<float> matrices)
    {
        int rows = this.tileRows;
        int columns = this.tileColumns;
        Span<float> entropies = this.entropyEstimates;
        Span<byte> priorities = this.priorities;
        entropies.Clear();
        priorities.Clear();
        for (int y = 0; y < rows; y++)
        {
            for (int x = 0; x < columns; x++)
            {
                byte best = this.FindBest8X8Transform(buffer, pixelsX, pixelsY, pixelsB, mask, stride, matrices, x, y, out float entropy);
                this.SetStrategy(x, y, best);
                entropies[(y * TileBlocks) + x] = entropy * this.multiplier8X8;
            }
        }

        ReadOnlySpan<byte> mergeStrategies = MergeStrategies;
        ReadOnlySpan<byte> mergePriorities = MergePriorities;
        ReadOnlySpan<float> mergeMultipliers = MergeMultipliers;
        for (int i = 0; i < mergeStrategies.Length; i++)
        {
            byte strategy = mergeStrategies[i];
            float multiplier = mergeMultipliers[i];
            int width = JxlCoefficientOrder.StrategyWidths[strategy];
            int height = JxlCoefficientOrder.StrategyHeights[strategy];
            for (int y = 0; y + height - 1 < rows; y += height)
            {
                for (int x = 0; x + width - 1 < columns; x += width)
                {
                    // In a complete tile, DCT32X64 stands for the fair 64x64 division step. The DCT32X16 step is part of
                    // the 32x32 division step below. The other positions fall through to the plain merge.
                    if (y + 7 < rows && x + 7 < columns)
                    {
                        if (strategy == Dct32X64)
                        {
                            if (((y | x) % 8) == 0)
                            {
                                this.FindBestFirstLevelDivision(
                                    buffer,
                                    pixelsX,
                                    pixelsY,
                                    pixelsB,
                                    mask,
                                    stride,
                                    matrices,
                                    8,
                                    x,
                                    y,
                                    multiplier,
                                    EntropyMultiplier64X64);
                            }

                            continue;
                        }

                        if (strategy == Dct32X16)
                        {
                            continue;
                        }
                    }

                    if ((strategy == Dct16X32 && y % 4 != 0) || (strategy == Dct32X16 && x % 4 != 0))
                    {
                        continue;
                    }

                    // DCT16X32 stands for the fair 32x32 division step.
                    if (y + 3 < rows && x + 3 < columns)
                    {
                        if (strategy == Dct16X32)
                        {
                            if (((y | x) % 4) == 0)
                            {
                                this.FindBestFirstLevelDivision(
                                    buffer,
                                    pixelsX,
                                    pixelsY,
                                    pixelsB,
                                    mask,
                                    stride,
                                    matrices,
                                    4,
                                    x,
                                    y,
                                    multiplier,
                                    EntropyMultiplier32X32);
                            }

                            continue;
                        }

                        if (strategy == Dct32X16)
                        {
                            continue;
                        }
                    }

                    // DCT8X16 stands for the fair 16x16 division step.
                    if (y + 1 < rows && x + 1 < columns)
                    {
                        if (strategy == Dct8X16)
                        {
                            if (((y | x) % 2) == 0)
                            {
                                this.FindBestFirstLevelDivision(
                                    buffer,
                                    pixelsX,
                                    pixelsY,
                                    pixelsB,
                                    mask,
                                    stride,
                                    matrices,
                                    2,
                                    x,
                                    y,
                                    multiplier,
                                    EntropyMultiplier16X16);
                            }

                            continue;
                        }

                        if (strategy == Dct16X8)
                        {
                            continue;
                        }
                    }

                    if ((strategy == Dct8X16 && y % 2 == 1) || (strategy == Dct16X8 && x % 2 == 1))
                    {
                        continue;
                    }

                    // A partial tile has an odd last row or column. Its rectangles come from the plain merge.
                    this.TryMerge(buffer, pixelsX, pixelsY, pixelsB, mask, stride, matrices, strategy, x, y, multiplier, mergePriorities[i]);
                }
            }
        }

        if (this.speedTier >= HareSpeedTier)
        {
            return;
        }

        // Try the 16x16 division at the positions that are not 2-aligned.
        for (int y = 0; y + 1 < rows; y++)
        {
            for (int x = 0; x + 1 < columns; x++)
            {
                if (((y | x) % 2) != 0)
                {
                    this.FindBestFirstLevelDivision(
                        buffer,
                        pixelsX,
                        pixelsY,
                        pixelsB,
                        mask,
                        stride,
                        matrices,
                        2,
                        x,
                        y,
                        EntropyMultiplier16X8,
                        EntropyMultiplier16X16);
                }
            }
        }

        // Try the 32x32 division at the positions that are not 4-aligned. The 4-aligned positions had their try above.
        int step = this.speedTier >= TortoiseSpeedTier ? 2 : 1;
        for (int y = 0; y + 3 < rows; y += step)
        {
            for (int x = 0; x + 3 < columns; x += step)
            {
                if (((y | x) % 4) != 0)
                {
                    this.FindBestFirstLevelDivision(
                        buffer,
                        pixelsX,
                        pixelsY,
                        pixelsB,
                        mask,
                        stride,
                        matrices,
                        4,
                        x,
                        y,
                        EntropyMultiplier16X32,
                        EntropyMultiplier32X32);
                }
            }
        }
    }

    /// <summary>
    /// Finds the eight-by-eight transform with the lowest cost for one block.
    /// </summary>
    /// <param name="buffer">The tile workspace.</param>
    /// <param name="pixelsX">The X samples of the tile, from the tile origin, with the row stride <paramref name="stride"/>.</param>
    /// <param name="pixelsY">The Y samples of the tile, with the layout of <paramref name="pixelsX"/>.</param>
    /// <param name="pixelsB">The B samples of the tile, with the layout of <paramref name="pixelsX"/>.</param>
    /// <param name="mask">The masking field of the tile, with the layout of <paramref name="pixelsX"/>.</param>
    /// <param name="stride">The row stride of the samples and of the masking field.</param>
    /// <param name="matrices">The weight planes, then the dequantization planes, at <see cref="matrixOffsets"/>.</param>
    /// <param name="blockX">The block column in the tile.</param>
    /// <param name="blockY">The block row in the tile.</param>
    /// <param name="entropy">The cost of the chosen transform.</param>
    /// <returns>The chosen raw strategy.</returns>
    private byte FindBest8X8Transform(
        Span<float> buffer,
        ReadOnlySpan<float> pixelsX,
        ReadOnlySpan<float> pixelsY,
        ReadOnlySpan<float> pixelsB,
        ReadOnlySpan<float> mask,
        int stride,
        ReadOnlySpan<float> matrices,
        int blockX,
        int blockY,
        out float entropy)
    {
        ReadOnlySpan<byte> strategies = Strategies8X8;
        ReadOnlySpan<byte> limits = SpeedTierLimits8X8;
        ReadOnlySpan<float> multipliers = this.multipliers8X8;
        double best = 1e30;
        byte bestStrategy = Dct;
        for (int i = 0; i < strategies.Length; i++)
        {
            if (limits[i] < this.speedTier)
            {
                continue;
            }

            float candidate = this.EstimateEntropy(buffer, pixelsX, pixelsY, pixelsB, mask, stride, matrices, strategies[i], multipliers[i], blockX, blockY);
            if (candidate < best)
            {
                bestStrategy = strategies[i];
                best = candidate;
            }
        }

        entropy = (float)best;
        return bestStrategy;
    }

    /// <summary>
    /// Replaces the transforms of one area with one larger transform when its cost is lower.
    /// </summary>
    /// <param name="buffer">The tile workspace.</param>
    /// <param name="pixelsX">The X samples of the tile, from the tile origin, with the row stride <paramref name="stride"/>.</param>
    /// <param name="pixelsY">The Y samples of the tile, with the layout of <paramref name="pixelsX"/>.</param>
    /// <param name="pixelsB">The B samples of the tile, with the layout of <paramref name="pixelsX"/>.</param>
    /// <param name="mask">The masking field of the tile, with the layout of <paramref name="pixelsX"/>.</param>
    /// <param name="stride">The row stride of the samples and of the masking field.</param>
    /// <param name="matrices">The weight planes, then the dequantization planes, at <see cref="matrixOffsets"/>.</param>
    /// <param name="strategy">The candidate raw strategy.</param>
    /// <param name="blockX">The first block column of the candidate in the tile.</param>
    /// <param name="blockY">The first block row of the candidate in the tile.</param>
    /// <param name="entropyMultiplier">The cost multiplier of the candidate.</param>
    /// <param name="priority">The priority of the candidate.</param>
    private void TryMerge(
        Span<float> buffer,
        ReadOnlySpan<float> pixelsX,
        ReadOnlySpan<float> pixelsY,
        ReadOnlySpan<float> pixelsB,
        ReadOnlySpan<float> mask,
        int stride,
        ReadOnlySpan<float> matrices,
        byte strategy,
        int blockX,
        int blockY,
        float entropyMultiplier,
        byte priority)
    {
        Span<float> entropies = this.entropyEstimates;
        Span<byte> priorities = this.priorities;
        int width = JxlCoefficientOrder.StrategyWidths[strategy];
        int height = JxlCoefficientOrder.StrategyHeights[strategy];
        float current = 0F;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                // A block that a merge of equal or higher priority covers is not available. For example, DCT64X32 and
                // DCT32X64 have the same priority, so one of them cannot cover a part of the other.
                int index = ((blockY + y) * TileBlocks) + blockX + x;
                if (priorities[index] >= priority)
                {
                    return;
                }

                current += entropies[index];
            }
        }

        float candidate = this.EstimateEntropy(buffer, pixelsX, pixelsY, pixelsB, mask, stride, matrices, strategy, entropyMultiplier, blockX, blockY);
        if (candidate >= current)
        {
            return;
        }

        for (int y = 0; y < height; y++)
        {
            priorities.Slice(((blockY + y) * TileBlocks) + blockX, width).Fill(priority);
        }

        this.SetStrategy(blockX, blockY, strategy);
        this.SetEntropy(blockX, blockY, strategy, candidate);
    }

    /// <summary>
    /// Chooses between the current transforms of a square, the square DCT, and two halves split vertically or horizontally.
    /// </summary>
    /// <param name="buffer">The tile workspace.</param>
    /// <param name="pixelsX">The X samples of the tile, from the tile origin, with the row stride <paramref name="stride"/>.</param>
    /// <param name="pixelsY">The Y samples of the tile, with the layout of <paramref name="pixelsX"/>.</param>
    /// <param name="pixelsB">The B samples of the tile, with the layout of <paramref name="pixelsX"/>.</param>
    /// <param name="mask">The masking field of the tile, with the layout of <paramref name="pixelsX"/>.</param>
    /// <param name="stride">The row stride of the samples and of the masking field.</param>
    /// <param name="matrices">The weight planes, then the dequantization planes, at <see cref="matrixOffsets"/>.</param>
    /// <param name="blocks">The square size in blocks: two, four or eight.</param>
    /// <param name="blockX">The first block column of the square in the tile.</param>
    /// <param name="blockY">The first block row of the square in the tile.</param>
    /// <param name="splitMultiplier">The cost multiplier of the half transforms.</param>
    /// <param name="squareMultiplier">The cost multiplier of the square transform.</param>
    /// <remarks>
    /// A square can have vertical halves or horizontal halves, but not both. This method compares the two splits fairly: each
    /// half takes the lower of its own cost and the cost of the transforms that it covers.
    /// </remarks>
    private void FindBestFirstLevelDivision(
        Span<float> buffer,
        ReadOnlySpan<float> pixelsX,
        ReadOnlySpan<float> pixelsY,
        ReadOnlySpan<float> pixelsB,
        ReadOnlySpan<float> mask,
        int stride,
        ReadOnlySpan<float> matrices,
        int blocks,
        int blockX,
        int blockY,
        float splitMultiplier,
        float squareMultiplier)
    {
        int half = blocks / 2;
        byte vertical = blocks == 2 ? Dct16X8 : blocks == 4 ? Dct32X16 : Dct64X32;
        byte horizontal = blocks == 2 ? Dct8X16 : blocks == 4 ? Dct16X32 : Dct32X64;
        byte square = blocks == 2 ? Dct16X16 : blocks == 4 ? Dct32X32 : Dct64X64;

        // A transform that crosses an edge of the square makes every candidate invalid.
        if (this.CrossesHorizontalBoundary(blockX, blockY, blockX + blocks)
            || this.CrossesHorizontalBoundary(blockX, blockY + blocks, blockX + blocks)
            || this.CrossesVerticalBoundary(blockX, blockY, blockY + blocks)
            || this.CrossesVerticalBoundary(blockX + blocks, blockY, blockY + blocks))
        {
            return;
        }

        // A transform that crosses the middle of the square makes that split invalid.
        bool allowVertical = !this.CrossesVerticalBoundary(blockX + half, blockY, blockY + blocks);
        bool allowHorizontal = !this.CrossesHorizontalBoundary(blockX, blockY + half, blockX + blocks);

        // The current costs, summed for each quadrant in row-major order: top-left, top-right, bottom-left, bottom-right.
        ReadOnlySpan<float> entropies = this.entropyEstimates;
        InlineArray4<float> quadrantStorage = default;
        Span<float> quadrants = quadrantStorage;
        for (int y = 0; y < blocks; y++)
        {
            for (int x = 0; x < blocks; x++)
            {
                quadrants[((y / half) * 2) + (x / half)] += entropies[((blockY + y) * TileBlocks) + blockX + x];
            }
        }

        // A half that already has the candidate transform keeps the maximum cost. Then its current cost wins the comparison.
        ReadOnlySpan<byte> strategies = this.tileStrategies;
        float left = float.MaxValue;
        float right = float.MaxValue;
        float top = float.MaxValue;
        float bottom = float.MaxValue;
        if (allowVertical)
        {
            if ((strategies[(blockY * TileBlocks) + blockX] >> 1) != vertical)
            {
                left = this.EstimateEntropy(buffer, pixelsX, pixelsY, pixelsB, mask, stride, matrices, vertical, splitMultiplier, blockX, blockY);
            }

            if ((strategies[(blockY * TileBlocks) + blockX + half] >> 1) != vertical)
            {
                right = this.EstimateEntropy(buffer, pixelsX, pixelsY, pixelsB, mask, stride, matrices, vertical, splitMultiplier, blockX + half, blockY);
            }
        }

        if (allowHorizontal)
        {
            if ((strategies[(blockY * TileBlocks) + blockX] >> 1) != horizontal)
            {
                top = this.EstimateEntropy(buffer, pixelsX, pixelsY, pixelsB, mask, stride, matrices, horizontal, splitMultiplier, blockX, blockY);
            }

            if ((strategies[((blockY + half) * TileBlocks) + blockX] >> 1) != horizontal)
            {
                bottom = this.EstimateEntropy(buffer, pixelsX, pixelsY, pixelsB, mask, stride, matrices, horizontal, splitMultiplier, blockX, blockY + half);
            }
        }

        float squareEntropy = this.EstimateEntropy(buffer, pixelsX, pixelsY, pixelsB, mask, stride, matrices, square, squareMultiplier, blockX, blockY);
        float verticalCost = MathF.Min(left, quadrants[0] + quadrants[2]) + MathF.Min(right, quadrants[1] + quadrants[3]);
        float horizontalCost = MathF.Min(top, quadrants[0] + quadrants[1]) + MathF.Min(bottom, quadrants[2] + quadrants[3]);
        if (squareEntropy < verticalCost && squareEntropy < horizontalCost)
        {
            this.SetStrategy(blockX, blockY, square);
            this.SetEntropy(blockX, blockY, square, squareEntropy);
        }
        else if (verticalCost < horizontalCost)
        {
            if (left < quadrants[0] + quadrants[2])
            {
                this.SetStrategy(blockX, blockY, vertical);
                this.SetEntropy(blockX, blockY, vertical, left);
            }

            if (right < quadrants[1] + quadrants[3])
            {
                this.SetStrategy(blockX + half, blockY, vertical);
                this.SetEntropy(blockX + half, blockY, vertical, right);
            }
        }
        else
        {
            if (top < quadrants[0] + quadrants[1])
            {
                this.SetStrategy(blockX, blockY, horizontal);
                this.SetEntropy(blockX, blockY, horizontal, top);
            }

            if (bottom < quadrants[2] + quadrants[3])
            {
                this.SetStrategy(blockX, blockY + half, horizontal);
                this.SetEntropy(blockX, blockY + half, horizontal, bottom);
            }
        }
    }

    /// <summary>
    /// Returns whether a transform crosses the horizontal line above one block row, between two block columns.
    /// </summary>
    /// <param name="startX">The first block column in the tile.</param>
    /// <param name="y">The block row below the line.</param>
    /// <param name="endX">The block column after the last one.</param>
    /// <returns><see langword="true"/> when a block in the range is not the first row of its transform.</returns>
    private bool CrossesHorizontalBoundary(int startX, int y, int endX)
    {
        // No transform crosses a tile edge, so the lines on the tile edges are always free.
        if (y == 0 || y >= this.tileRows || startX >= this.tileColumns)
        {
            return false;
        }

        ReadOnlySpan<byte> row = ((ReadOnlySpan<byte>)this.tileStrategies).Slice(y * TileBlocks, TileBlocks);
        endX = Math.Min(endX, this.tileColumns);

        // A transform can start to the left of the range. Go back to the first block of the transform at the range start.
        while (startX != 0 && (row[startX] & FirstBlockFlag) == 0)
        {
            startX--;
        }

        // Step over complete transforms. A block that is not a first block belongs to a transform that starts above the line.
        for (int x = startX; x < endX;)
        {
            byte value = row[x];
            if ((value & FirstBlockFlag) == 0)
            {
                return true;
            }

            x += JxlCoefficientOrder.StrategyWidths[value >> 1];
        }

        return false;
    }

    /// <summary>
    /// Returns whether a transform crosses the vertical line left of one block column, between two block rows.
    /// </summary>
    /// <param name="x">The block column right of the line.</param>
    /// <param name="startY">The first block row in the tile.</param>
    /// <param name="endY">The block row after the last one.</param>
    /// <returns><see langword="true"/> when a block in the range is not the first column of its transform.</returns>
    private bool CrossesVerticalBoundary(int x, int startY, int endY)
    {
        // No transform crosses a tile edge, so the lines on the tile edges are always free.
        if (x == 0 || x >= this.tileColumns || startY >= this.tileRows)
        {
            return false;
        }

        ReadOnlySpan<byte> strategies = this.tileStrategies;
        endY = Math.Min(endY, this.tileRows);

        // A transform can start above the range. Go back to the first block of the transform at the range start.
        while (startY != 0 && (strategies[(startY * TileBlocks) + x] & FirstBlockFlag) == 0)
        {
            startY--;
        }

        // Step over complete transforms. A block that is not a first block belongs to a transform that starts left of the line.
        for (int y = startY; y < endY;)
        {
            byte value = strategies[(y * TileBlocks) + x];
            if ((value & FirstBlockFlag) == 0)
            {
                return true;
            }

            y += JxlCoefficientOrder.StrategyHeights[value >> 1];
        }

        return false;
    }

    /// <summary>
    /// Writes one transform into the tile strategy map, in the layout that the decoder reads.
    /// </summary>
    /// <param name="blockX">The first block column in the tile.</param>
    /// <param name="blockY">The first block row in the tile.</param>
    /// <param name="strategy">The raw strategy.</param>
    private void SetStrategy(int blockX, int blockY, byte strategy)
    {
        Span<byte> strategies = this.tileStrategies;
        int width = JxlCoefficientOrder.StrategyWidths[strategy];
        int height = JxlCoefficientOrder.StrategyHeights[strategy];
        for (int y = 0; y < height; y++)
        {
            strategies.Slice(((blockY + y) * TileBlocks) + blockX, width).Fill((byte)(strategy << 1));
        }

        strategies[(blockY * TileBlocks) + blockX] |= FirstBlockFlag;
    }

    /// <summary>
    /// Stores the cost of one transform at its first block and zero at its other blocks.
    /// </summary>
    /// <param name="blockX">The first block column in the tile.</param>
    /// <param name="blockY">The first block row in the tile.</param>
    /// <param name="strategy">The raw strategy.</param>
    /// <param name="entropy">The cost of the transform.</param>
    private void SetEntropy(int blockX, int blockY, byte strategy, float entropy)
    {
        Span<float> entropies = this.entropyEstimates;
        int width = JxlCoefficientOrder.StrategyWidths[strategy];
        int height = JxlCoefficientOrder.StrategyHeights[strategy];
        for (int y = 0; y < height; y++)
        {
            entropies.Slice(((blockY + y) * TileBlocks) + blockX, width).Clear();
        }

        entropies[(blockY * TileBlocks) + blockX] = entropy;
    }

    /// <summary>
    /// Estimates the cost of one transform at one position of the tile.
    /// </summary>
    /// <param name="buffer">The tile workspace.</param>
    /// <param name="pixelsX">The X samples of the tile, from the tile origin, with the row stride <paramref name="stride"/>.</param>
    /// <param name="pixelsY">The Y samples of the tile, with the layout of <paramref name="pixelsX"/>.</param>
    /// <param name="pixelsB">The B samples of the tile, with the layout of <paramref name="pixelsX"/>.</param>
    /// <param name="mask">The masking field of the tile, with the layout of <paramref name="pixelsX"/>.</param>
    /// <param name="stride">The row stride of the samples and of the masking field.</param>
    /// <param name="matrices">The weight planes, then the dequantization planes, at <see cref="matrixOffsets"/>.</param>
    /// <param name="strategy">The raw strategy.</param>
    /// <param name="entropyMultiplier">The cost multiplier of the strategy.</param>
    /// <param name="blockX">The first block column in the tile.</param>
    /// <param name="blockY">The first block row in the tile.</param>
    /// <returns>The weighted sum of the bit estimate and the information loss.</returns>
    /// <remarks>
    /// The bit estimate adds the square roots of the quantized magnitudes and an estimate of the bits of the nonzero count.
    /// The information loss is the eighth-power mean of the masked spatial quantization error, divided by the quantization norm.
    /// The low frequencies have zero weights, so they add no cost. They go to the DC image.
    /// </remarks>
    private float EstimateEntropy(
        Span<float> buffer,
        ReadOnlySpan<float> pixelsX,
        ReadOnlySpan<float> pixelsY,
        ReadOnlySpan<float> pixelsB,
        ReadOnlySpan<float> mask,
        int stride,
        ReadOnlySpan<float> matrices,
        byte strategy,
        float entropyMultiplier,
        int blockX,
        int blockY)
    {
        int columns = JxlCoefficientOrder.StrategyWidths[strategy];
        int rows = JxlCoefficientOrder.StrategyHeights[strategy];
        int blockCount = columns * rows;
        int size = blockCount * BlockDimension * BlockDimension;
        int width = columns * BlockDimension;
        int pixelOffset = (blockY * BlockDimension * stride) + (blockX * BlockDimension);
        ReadOnlySpan<float> transformMask = mask[pixelOffset..];
        Span<float> coefficients = buffer.Slice(CoefficientsOffset, 3 * size);
        Span<float> error = buffer.Slice(ErrorOffset, size);
        Span<float> spatial = buffer.Slice(SpatialOffset, size);
        Span<float> scratch = buffer.Slice(ScratchOffset, this.scratchLength);
        for (int c = 0; c < 3; c++)
        {
            ReadOnlySpan<float> plane = c == 0 ? pixelsX : c == 1 ? pixelsY : pixelsB;
            JxlDct.TransformFromPixels(strategy, plane[pixelOffset..], stride, coefficients.Slice(c * size, size), scratch);
        }

        // The quantization norm of the covered blocks. One block uses its value, and two blocks use the larger value.
        // Larger transforms use the 16-norm: ringing shows up near the most finely quantized block, and masking can hide it.
        ReadOnlySpan<float> quant = this.tileQuantField;
        float quantNorm;
        if (blockCount == 1)
        {
            quantNorm = quant[(blockY * TileBlocks) + blockX];
        }
        else if (blockCount == 2)
        {
            float other = rows == 2 ? quant[((blockY + 1) * TileBlocks) + blockX] : quant[(blockY * TileBlocks) + blockX + 1];
            quantNorm = MathF.Max(quant[(blockY * TileBlocks) + blockX], other);
        }
        else
        {
            quantNorm = 0F;
            for (int y = 0; y < rows; y++)
            {
                for (int x = 0; x < columns; x++)
                {
                    float value = quant[((blockY + y) * TileBlocks) + blockX + x];
                    value *= value;
                    value *= value;
                    value *= value;
                    quantNorm += value * value;
                }
            }

            quantNorm /= blockCount;

            // The 16th root: x^(1/16) = 2^(log2(x) / 16).
            quantNorm = Numerics.Exp2(Numerics.Log2(quantNorm) * (1F / 16F));
        }

        int matrixOffset = this.matrixOffsets[JxlQuantization.QuantizationFamilies[strategy]];
        ReadOnlySpan<float> maskOffsets = MaskOffsets;
        ReadOnlySpan<float> channelMultipliers = ChannelMultipliers;
        float entropy = 0F;
        float loss = 0F;
        for (int c = 0; c < 3; c++)
        {
            ReadOnlySpan<float> weights = matrices.Slice(matrixOffset + (c * size), size);
            ReadOnlySpan<float> dequantization = matrices.Slice(this.matrixLength + matrixOffset + (c * size), size);
            QuantizeCoefficients(
                coefficients.Slice(c * size, size),
                coefficients.Slice(size, size),
                this.correlations[c],
                weights,
                dequantization,
                quantNorm,
                error,
                out float rootSum,
                out float nonZeroSum);

            JxlDct.TransformToPixels(strategy, error, spatial, width, scratch);
            loss += MaskedLoss(spatial, width, rows * BlockDimension, transformMask, stride, maskOffsets[c]) * channelMultipliers[c];
            entropy += this.costDelta * rootSum;

            // The bits of the nonzero count, plus the bits of that bit count with a bias, estimate the ANS cost of the count.
            uint nonZeroCount = (uint)nonZeroSum;
            int bits = Numerics.Log2Ceiling(nonZeroCount + 1) + 1;
            entropy += this.zerosMultiplier * (Numerics.Log2Ceiling((uint)bits + 17) + bits);

            // Large transforms often ring in X, the red-green channel. Make that cost and its loss larger.
            if (c == 0 && blockCount >= 2)
            {
                float weight = (float)(1.0 + Math.Min(3.0, blockCount / 8.0));
                entropy *= weight;
                loss *= weight;
            }
        }

        float lossScalar = Numerics.Pow(loss / size, 1F / 8F) * size / quantNorm;
        entropy *= entropyMultiplier;
        entropy += this.infoLossMultiplier * lossScalar;
        return entropy;
    }

    /// <summary>
    /// Quantizes the coefficients of one channel, stores the dequantized rounding error, and sums the bit estimate terms.
    /// </summary>
    /// <param name="coefficients">The coefficients of the channel.</param>
    /// <param name="luma">The Y coefficients, for the correlation term.</param>
    /// <param name="correlation">The Y correlation factor of the channel. It is zero for Y.</param>
    /// <param name="weights">The quantization weights. The lowest frequencies have zero weights.</param>
    /// <param name="dequantization">The reciprocal weights.</param>
    /// <param name="quant">The quantization norm of the covered blocks.</param>
    /// <param name="error">The dequantized rounding error, without the division by the quantization norm.</param>
    /// <param name="rootSum">The sum of the square roots of the quantized magnitudes.</param>
    /// <param name="nonZeroSum">The number of nonzero quantized values, as a float.</param>
    /// <remarks>
    /// Scalar equivalence for coefficient i: value = (coefficients[i] - luma[i] * correlation) * (weights[i] * quant),
    /// rounded = round(value) with ties to even, error[i] = dequantization[i] * (value - rounded), then add sqrt(|rounded|)
    /// to the root sum and one to the nonzero sum when rounded is not zero. Each lane holds one coefficient. The length is a
    /// multiple of 64, so every supported lane count divides it and no scalar tail is needed after a vector loop.
    /// </remarks>
    private static void QuantizeCoefficients(
        ReadOnlySpan<float> coefficients,
        ReadOnlySpan<float> luma,
        float correlation,
        ReadOnlySpan<float> weights,
        ReadOnlySpan<float> dequantization,
        float quant,
        Span<float> error,
        out float rootSum,
        out float nonZeroSum)
    {
        ref float coefficientBase = ref MemoryMarshal.GetReference(coefficients);
        ref float lumaBase = ref MemoryMarshal.GetReference(luma);
        ref float weightBase = ref MemoryMarshal.GetReference(weights);
        ref float dequantizationBase = ref MemoryMarshal.GetReference(dequantization);
        ref float errorBase = ref MemoryMarshal.GetReference(error);
        nuint length = (uint)coefficients.Length;
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<float> correlations = Vector512.Create(correlation);
            Vector512<float> quants = Vector512.Create(quant);
            Vector512<float> roots = Vector512<float>.Zero;
            Vector512<float> nonZeros = Vector512<float>.Zero;
            for (nuint i = 0; i < length; i += (nuint)Vector512<float>.Count)
            {
                Vector512<float> value = (Vector512.LoadUnsafe(ref coefficientBase, i) - (Vector512.LoadUnsafe(ref lumaBase, i) * correlations))
                    * (Vector512.LoadUnsafe(ref weightBase, i) * quants);

                Vector512<float> rounded = Vector512.Round(value);
                Vector512<float> magnitude = Vector512.Abs(rounded);
                (Vector512.LoadUnsafe(ref dequantizationBase, i) * (value - rounded)).StoreUnsafe(ref errorBase, i);
                roots += Vector512.Sqrt(magnitude);

                // The compare mask is all ones in a zero lane. AndNot keeps 1.0 only in the nonzero lanes.
                nonZeros += Vector512.AndNot(Vector512<float>.One, Vector512.Equals(magnitude, Vector512<float>.Zero));
            }

            rootSum = Vector512.Sum(roots);
            nonZeroSum = Vector512.Sum(nonZeros);
            return;
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<float> correlations = Vector256.Create(correlation);
            Vector256<float> quants = Vector256.Create(quant);
            Vector256<float> roots = Vector256<float>.Zero;
            Vector256<float> nonZeros = Vector256<float>.Zero;
            for (nuint i = 0; i < length; i += (nuint)Vector256<float>.Count)
            {
                Vector256<float> value = (Vector256.LoadUnsafe(ref coefficientBase, i) - (Vector256.LoadUnsafe(ref lumaBase, i) * correlations))
                    * (Vector256.LoadUnsafe(ref weightBase, i) * quants);

                Vector256<float> rounded = Vector256.Round(value);
                Vector256<float> magnitude = Vector256.Abs(rounded);
                (Vector256.LoadUnsafe(ref dequantizationBase, i) * (value - rounded)).StoreUnsafe(ref errorBase, i);
                roots += Vector256.Sqrt(magnitude);
                nonZeros += Vector256.AndNot(Vector256<float>.One, Vector256.Equals(magnitude, Vector256<float>.Zero));
            }

            rootSum = Vector256.Sum(roots);
            nonZeroSum = Vector256.Sum(nonZeros);
            return;
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<float> correlations = Vector128.Create(correlation);
            Vector128<float> quants = Vector128.Create(quant);
            Vector128<float> roots = Vector128<float>.Zero;
            Vector128<float> nonZeros = Vector128<float>.Zero;
            for (nuint i = 0; i < length; i += (nuint)Vector128<float>.Count)
            {
                Vector128<float> value = (Vector128.LoadUnsafe(ref coefficientBase, i) - (Vector128.LoadUnsafe(ref lumaBase, i) * correlations))
                    * (Vector128.LoadUnsafe(ref weightBase, i) * quants);

                Vector128<float> rounded = Vector128.Round(value);
                Vector128<float> magnitude = Vector128.Abs(rounded);
                (Vector128.LoadUnsafe(ref dequantizationBase, i) * (value - rounded)).StoreUnsafe(ref errorBase, i);
                roots += Vector128.Sqrt(magnitude);
                nonZeros += Vector128.AndNot(Vector128<float>.One, Vector128.Equals(magnitude, Vector128<float>.Zero));
            }

            rootSum = Vector128.Sum(roots);
            nonZeroSum = Vector128.Sum(nonZeros);
            return;
        }

        rootSum = 0F;
        nonZeroSum = 0F;
        for (int i = 0; i < coefficients.Length; i++)
        {
            float value = (coefficients[i] - (luma[i] * correlation)) * (weights[i] * quant);
            float rounded = MathF.Round(value);
            float magnitude = MathF.Abs(rounded);
            error[i] = dequantization[i] * (value - rounded);
            rootSum += MathF.Sqrt(magnitude);
            nonZeroSum += magnitude == 0F ? 0F : 1F;
        }
    }

    /// <summary>
    /// Sums the eighth powers of the masked spatial error of one channel.
    /// </summary>
    /// <param name="spatial">The spatial error, with a row stride of <paramref name="width"/>.</param>
    /// <param name="width">The transform width in samples, a power of two of at least eight.</param>
    /// <param name="height">The transform height in samples.</param>
    /// <param name="mask">The masking field from the transform origin, with the row stride <paramref name="maskStride"/>.</param>
    /// <param name="maskStride">The row stride of the masking field.</param>
    /// <param name="maskOffset">The channel offset that the method adds to the masking value.</param>
    /// <returns>The sum of ((mask + offset) * error)^8 over the transform.</returns>
    /// <remarks>
    /// The strategy widths are powers of two, so the widest register that fits covers every row without a remainder.
    /// Each lane accumulates the same samples in row order before horizontal reduction.
    /// </remarks>
    private static float MaskedLoss(ReadOnlySpan<float> spatial, int width, int height, ReadOnlySpan<float> mask, int maskStride, float maskOffset)
    {
        ref float spatialBase = ref MemoryMarshal.GetReference(spatial);
        ref float maskBase = ref MemoryMarshal.GetReference(mask);
        nuint count = width.Vector512Count<float>();
        if (Vector512.IsHardwareAccelerated && count != 0)
        {
            Vector512<float> offset = Vector512.Create(maskOffset);
            Vector512<float> total = Vector512<float>.Zero;
            for (int y = 0; y < height; y++)
            {
                ref float masks = ref Unsafe.Add(ref maskBase, y * maskStride);
                ref float samples = ref Unsafe.Add(ref spatialBase, y * width);
                int x = 0;
                for (nuint block = 0; block < count; block++, x += Vector512<float>.Count)
                {
                    total += MaskedLossTermOperator.Invoke(
                        Vector512.LoadUnsafe(ref masks, (nuint)x), Vector512.LoadUnsafe(ref samples, (nuint)x), offset);
                }
            }

            return Vector512.Sum(total);
        }

        if (Vector256.IsHardwareAccelerated)
        {
            count = width.Vector256Count<float>();
            Vector256<float> offset = Vector256.Create(maskOffset);
            Vector256<float> total = Vector256<float>.Zero;
            for (int y = 0; y < height; y++)
            {
                ref float masks = ref Unsafe.Add(ref maskBase, y * maskStride);
                ref float samples = ref Unsafe.Add(ref spatialBase, y * width);
                int x = 0;
                for (nuint block = 0; block < count; block++, x += Vector256<float>.Count)
                {
                    total += MaskedLossTermOperator.Invoke(
                        Vector256.LoadUnsafe(ref masks, (nuint)x), Vector256.LoadUnsafe(ref samples, (nuint)x), offset);
                }
            }

            return Vector256.Sum(total);
        }

        if (Vector128.IsHardwareAccelerated)
        {
            count = width.Vector128Count<float>();
            Vector128<float> offset = Vector128.Create(maskOffset);
            Vector128<float> total = Vector128<float>.Zero;
            for (int y = 0; y < height; y++)
            {
                ref float masks = ref Unsafe.Add(ref maskBase, y * maskStride);
                ref float samples = ref Unsafe.Add(ref spatialBase, y * width);
                int x = 0;
                for (nuint block = 0; block < count; block++, x += Vector128<float>.Count)
                {
                    total += MaskedLossTermOperator.Invoke(
                        Vector128.LoadUnsafe(ref masks, (nuint)x), Vector128.LoadUnsafe(ref samples, (nuint)x), offset);
                }
            }

            return Vector128.Sum(total);
        }

        float sum = 0F;
        for (int y = 0; y < height; y++)
        {
            ref float masks = ref Unsafe.Add(ref maskBase, y * maskStride);
            ref float samples = ref Unsafe.Add(ref spatialBase, y * width);
            for (int x = 0; x < width; x++)
            {
                sum += MaskedLossTermOperator.Invoke(Unsafe.Add(ref masks, x), Unsafe.Add(ref samples, x), maskOffset);
            }
        }

        return sum;
    }

    /// <summary>
    /// Computes the eighth power of the masked error for each spatial sample.
    /// </summary>
    /// <remarks>
    /// Each lane applies the scalar formula with three successive squarings. The caller accumulates the terms in row order.
    /// </remarks>
    private readonly struct MaskedLossTermOperator
    {
        /// <summary>
        /// Computes the masked error term for one sample.
        /// </summary>
        /// <param name="mask">The mask at the sample.</param>
        /// <param name="error">The spatial quantization error.</param>
        /// <param name="offset">The offset added to the mask.</param>
        /// <returns>The eighth power of the masked error.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Invoke(float mask, float error, float offset)
        {
            float value = (mask + offset) * error;
            value *= value;
            value *= value;
            return value * value;
        }

        /// <inheritdoc cref="Invoke(float, float, float)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<float> mask, Vector128<float> error, Vector128<float> offset)
        {
            Vector128<float> value = (mask + offset) * error;
            value *= value;
            value *= value;
            return value * value;
        }

        /// <inheritdoc cref="Invoke(float, float, float)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<float> mask, Vector256<float> error, Vector256<float> offset)
        {
            Vector256<float> value = (mask + offset) * error;
            value *= value;
            value *= value;
            return value * value;
        }

        /// <inheritdoc cref="Invoke(float, float, float)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<float> mask, Vector512<float> error, Vector512<float> offset)
        {
            Vector512<float> value = (mask + offset) * error;
            value *= value;
            value *= value;
            return value * value;
        }
    }
}
