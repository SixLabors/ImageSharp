// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Numerics.Tensors;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Formats.Webp.BitWriter;
using SixLabors.ImageSharp.Formats.Webp.Lossless;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Webp;

/// <summary>
/// Methods for encoding the alpha data of a VP8 image.
/// </summary>
internal static class AlphaEncoder
{
    /// <summary>
    /// The largest number of alpha values for which the fast filter selection uses no filter. For a plane with few values,
    /// no filter compresses better.
    /// </summary>
    private const int MinColorsForFilterNone = 16;

    /// <summary>
    /// The largest number of alpha values for which the fast filter selection tries only the estimated filter at efforts 0 to 3.
    /// A plane with more values also tries no filter at each effort.
    /// </summary>
    private const int MaxColorsForFilterNone = 192;

    /// <summary>
    /// Encodes the alpha plane and writes the ALPH chunk to the stream.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The method uses the default alpha settings of libwebp. These are the fast filter selection, the lossless compression when
    /// <paramref name="compress"/> is set, and quality 100. Thus all alpha levels stay.
    /// </para>
    /// <para>
    /// The fast filter selection makes one or two trials. A plane with 16 values or fewer uses no filter. For a plane with more values,
    /// <see cref="EstimateBestFilter"/> selects the filter. At efforts 4 to 6, or for a plane with more than 192 values, no filter is a
    /// second trial. Each trial filters the plane and encodes it with the lossless encoder. When the compressed data is larger than the
    /// plane, the trial keeps the filtered plane uncompressed. The smallest trial wins. Of trials with equal size, the first trial wins, and no filter
    /// comes first.
    /// </para>
    /// </remarks>
    /// <param name="stream">The stream to write the ALPH chunk to.</param>
    /// <param name="alphaData">The alpha plane with the 8-bit transparency values. It has the image size.</param>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="configuration">The global configuration.</param>
    /// <param name="memoryAllocator">The memory manager.</param>
    /// <param name="skipMetadata">Whether to skip metadata encoding.</param>
    /// <param name="compress">Indicates, if the data should be compressed with the lossless webp compression.</param>
    /// <param name="effort">The effort of the lossy encoder. It sets the filter trials and the method of the lossless encoder.</param>
    public static void EncodeAlpha(
        Stream stream,
        Buffer2D<byte> alphaData,
        int width,
        int height,
        Configuration configuration,
        MemoryAllocator memoryAllocator,
        bool skipMetadata,
        bool compress,
        WebpEncodingMethod effort)
    {
        if (!compress)
        {
            // A filter does not change the size of uncompressed data, so libwebp writes the plane without a filter.
            BitWriterBase.WriteAlphaChunk(stream, alphaData, width, height, WebpAlphaFilterType.None);
            return;
        }

        // The fast filter selection of libwebp. The trial without a filter runs first, so it wins a tie.
        int colorCount = GetColorCount(alphaData, height);
        WebpAlphaFilterType estimatedFilter = colorCount <= MinColorsForFilterNone ? WebpAlphaFilterType.None : EstimateBestFilter(alphaData, width, height);
        bool tryNoFilter = estimatedFilter == WebpAlphaFilterType.None || effort > WebpEncodingMethod.Level3 || colorCount > MaxColorsForFilterNone;

        // libwebp uses the lossy effort as the lossless method. The quality is 8 times the effort, so efforts 0 to 3 stay below the quality
        // of the costly backward reference search. Effort 6 uses quality 100, so the lossless encoder tries all transforms.
        uint quality = effort == WebpEncodingMethod.BestQuality ? 100 : 8 * (uint)effort;

        // All trials use one lossless encoder. Each trial fills the whole input plane, and each encode resets the encoder state,
        // as for the frames of an animation.
        using Vp8LEncoder losslessEncoder = new(
            memoryAllocator,
            configuration,
            width,
            height,
            quality,
            skipMetadata,
            effort,
            TransparentColorMode.Preserve,
            false,
            0);

        int pixelCount = width * height;
        IMemoryOwner<byte>? bestData = null;
        Buffer2D<byte>? filtered = null;
        try
        {
            // Each trial has the same 1-byte header, so the trials compare the size of the data after the header. Uncompressed data has the
            // size of the plane. The first trial always wins against the initial size. A later trial wins only when it is smaller.
            int bestSize = int.MaxValue;
            WebpAlphaFilterType bestFilter = WebpAlphaFilterType.None;
            Buffer2D<byte> bestPlane = alphaData;
            if (tryNoFilter)
            {
                bestData = EncodeTrial(losslessEncoder, alphaData, width, height, out int size);
                bestSize = bestData is null ? pixelCount : size;
            }

            if (estimatedFilter != WebpAlphaFilterType.None)
            {
                // As in libwebp, the filtered plane is a separate buffer. An uncompressed trial writes it.
                filtered = memoryAllocator.Allocate2D<byte>(width, height);
                FilterPlane(alphaData, filtered, height, estimatedFilter);
                IMemoryOwner<byte>? data = EncodeTrial(losslessEncoder, filtered, width, height, out int size);
                int trialSize = data is null ? pixelCount : size;
                if (trialSize < bestSize)
                {
                    bestData?.Dispose();
                    bestData = data;
                    bestSize = trialSize;
                    bestFilter = estimatedFilter;
                    bestPlane = filtered;
                }
                else
                {
                    data?.Dispose();
                }
            }

            if (bestData is not null)
            {
                BitWriterBase.WriteAlphaChunk(stream, bestData.GetSpan()[..bestSize], bestFilter);
            }
            else
            {
                BitWriterBase.WriteAlphaChunk(stream, bestPlane, width, height, bestFilter);
            }
        }
        finally
        {
            bestData?.Dispose();
            filtered?.Dispose();
        }
    }

    /// <summary>
    /// Copies the alpha byte of each packed BGRA pixel into an alpha row.
    /// </summary>
    /// <param name="pixels">The source BGRA pixels.</param>
    /// <param name="alpha">The destination alpha row. It has the same length as <paramref name="pixels"/>.</param>
    /// <returns><see langword="true"/> when all alpha values are 255; otherwise, <see langword="false"/>.</returns>
    public static bool ExtractAlpha(ReadOnlySpan<Bgra32> pixels, Span<byte> alpha)
    {
        // Each BGRA pixel read as one little-endian uint has alpha in bits 24..31.
        // A logical right shift by 24 puts alpha in bits 0..7 and clears the bits above.
        ref uint source = ref Unsafe.As<Bgra32, uint>(ref MemoryMarshal.GetReference(pixels));
        ref byte destination = ref MemoryMarshal.GetReference(alpha);
        nuint length = (uint)pixels.Length;
        nuint x = 0;

        // The AND of all alpha values stays 255 only when all pixels are opaque.
        uint alphaAnd = byte.MaxValue;

        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<byte> vectorAnd = Vector512<byte>.AllBitsSet;

            // Four loads of 16 pixels give 64 alpha values. Each shifted lane holds one alpha value, so the truncating
            // narrows (uint to ushort, then ushort to byte) keep the value. Narrow keeps lane order, so byte i is pixel x + i.
            for (; x + (uint)Vector512<byte>.Count <= length; x += (uint)Vector512<byte>.Count)
            {
                Vector512<uint> pixels0 = Vector512.ShiftRightLogical(Vector512.LoadUnsafe(ref source, x), 24);
                Vector512<uint> pixels1 = Vector512.ShiftRightLogical(Vector512.LoadUnsafe(ref source, x + 16), 24);
                Vector512<uint> pixels2 = Vector512.ShiftRightLogical(Vector512.LoadUnsafe(ref source, x + 32), 24);
                Vector512<uint> pixels3 = Vector512.ShiftRightLogical(Vector512.LoadUnsafe(ref source, x + 48), 24);
                Vector512<byte> values = Vector512.Narrow(Vector512.Narrow(pixels0, pixels1), Vector512.Narrow(pixels2, pixels3));
                values.StoreUnsafe(ref destination, x);
                vectorAnd &= values;
            }

            if (vectorAnd != Vector512<byte>.AllBitsSet)
            {
                alphaAnd = 0;
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<byte> vectorAnd = Vector256<byte>.AllBitsSet;

            // Four loads of 8 pixels give 32 alpha values, with the same lane layout as the 512-bit path.
            for (; x + (uint)Vector256<byte>.Count <= length; x += (uint)Vector256<byte>.Count)
            {
                Vector256<uint> pixels0 = Vector256.ShiftRightLogical(Vector256.LoadUnsafe(ref source, x), 24);
                Vector256<uint> pixels1 = Vector256.ShiftRightLogical(Vector256.LoadUnsafe(ref source, x + 8), 24);
                Vector256<uint> pixels2 = Vector256.ShiftRightLogical(Vector256.LoadUnsafe(ref source, x + 16), 24);
                Vector256<uint> pixels3 = Vector256.ShiftRightLogical(Vector256.LoadUnsafe(ref source, x + 24), 24);
                Vector256<byte> values = Vector256.Narrow(Vector256.Narrow(pixels0, pixels1), Vector256.Narrow(pixels2, pixels3));
                values.StoreUnsafe(ref destination, x);
                vectorAnd &= values;
            }

            if (vectorAnd != Vector256<byte>.AllBitsSet)
            {
                alphaAnd = 0;
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<byte> vectorAnd = Vector128<byte>.AllBitsSet;

            // Four loads of 4 pixels give 16 alpha values, with the same lane layout as the 512-bit path.
            for (; x + (uint)Vector128<byte>.Count <= length; x += (uint)Vector128<byte>.Count)
            {
                Vector128<uint> pixels0 = Vector128.ShiftRightLogical(Vector128.LoadUnsafe(ref source, x), 24);
                Vector128<uint> pixels1 = Vector128.ShiftRightLogical(Vector128.LoadUnsafe(ref source, x + 4), 24);
                Vector128<uint> pixels2 = Vector128.ShiftRightLogical(Vector128.LoadUnsafe(ref source, x + 8), 24);
                Vector128<uint> pixels3 = Vector128.ShiftRightLogical(Vector128.LoadUnsafe(ref source, x + 12), 24);
                Vector128<byte> values = Vector128.Narrow(Vector128.Narrow(pixels0, pixels1), Vector128.Narrow(pixels2, pixels3));
                values.StoreUnsafe(ref destination, x);
                vectorAnd &= values;
            }

            if (vectorAnd != Vector128<byte>.AllBitsSet)
            {
                alphaAnd = 0;
            }
        }

        // Finish a partial vector, or the entire row when hardware acceleration is unavailable.
        for (; x < length; x++)
        {
            byte value = (byte)(Unsafe.Add(ref source, x) >> 24);
            Unsafe.Add(ref destination, x) = value;
            alphaAnd &= value;
        }

        return alphaAnd == byte.MaxValue;
    }

    /// <summary>
    /// Stores each alpha value in the green channel of a packed BGRA pixel. The other channels are zero.
    /// </summary>
    /// <param name="alpha">The source alpha values.</param>
    /// <param name="bgra">The destination packed BGRA pixels. It has at least the length of <paramref name="alpha"/>.</param>
    public static void DispatchAlphaToGreen(ReadOnlySpan<byte> alpha, Span<uint> bgra)
    {
        // A packed BGRA pixel has green in bits 8..15, so each destination value is alpha << 8.
        ref byte source = ref MemoryMarshal.GetReference(alpha);
        ref uint destination = ref MemoryMarshal.GetReference(bgra);
        nuint length = (uint)alpha.Length;
        nuint x = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            // One load gives 64 alpha values. The first widen gives two registers of 32 ushort lanes.
            // A left shift by 8 moves each value to the green byte; then the second widen gives four registers of 16 uint lanes.
            // Widen keeps lane order, so destination value i is pixel x + i.
            for (; x + (uint)Vector512<byte>.Count <= length; x += (uint)Vector512<byte>.Count)
            {
                (Vector512<ushort> lower, Vector512<ushort> upper) = Vector512.Widen(Vector512.LoadUnsafe(ref source, x));
                (Vector512<uint> pixels0, Vector512<uint> pixels1) = Vector512.Widen(Vector512.ShiftLeft(lower, 8));
                (Vector512<uint> pixels2, Vector512<uint> pixels3) = Vector512.Widen(Vector512.ShiftLeft(upper, 8));
                pixels0.StoreUnsafe(ref destination, x);
                pixels1.StoreUnsafe(ref destination, x + 16);
                pixels2.StoreUnsafe(ref destination, x + 32);
                pixels3.StoreUnsafe(ref destination, x + 48);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            // One load gives 32 alpha values, with the same lane layout as the 512-bit path.
            for (; x + (uint)Vector256<byte>.Count <= length; x += (uint)Vector256<byte>.Count)
            {
                (Vector256<ushort> lower, Vector256<ushort> upper) = Vector256.Widen(Vector256.LoadUnsafe(ref source, x));
                (Vector256<uint> pixels0, Vector256<uint> pixels1) = Vector256.Widen(Vector256.ShiftLeft(lower, 8));
                (Vector256<uint> pixels2, Vector256<uint> pixels3) = Vector256.Widen(Vector256.ShiftLeft(upper, 8));
                pixels0.StoreUnsafe(ref destination, x);
                pixels1.StoreUnsafe(ref destination, x + 8);
                pixels2.StoreUnsafe(ref destination, x + 16);
                pixels3.StoreUnsafe(ref destination, x + 24);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            // One load gives 16 alpha values, with the same lane layout as the 512-bit path.
            for (; x + (uint)Vector128<byte>.Count <= length; x += (uint)Vector128<byte>.Count)
            {
                (Vector128<ushort> lower, Vector128<ushort> upper) = Vector128.Widen(Vector128.LoadUnsafe(ref source, x));
                (Vector128<uint> pixels0, Vector128<uint> pixels1) = Vector128.Widen(Vector128.ShiftLeft(lower, 8));
                (Vector128<uint> pixels2, Vector128<uint> pixels3) = Vector128.Widen(Vector128.ShiftLeft(upper, 8));
                pixels0.StoreUnsafe(ref destination, x);
                pixels1.StoreUnsafe(ref destination, x + 4);
                pixels2.StoreUnsafe(ref destination, x + 8);
                pixels3.StoreUnsafe(ref destination, x + 12);
            }
        }

        // Finish a partial vector, or all values when hardware acceleration is unavailable.
        for (; x < length; x++)
        {
            Unsafe.Add(ref destination, x) = (uint)Unsafe.Add(ref source, x) << 8;
        }
    }

    /// <summary>
    /// Encodes one filter trial: it copies the plane to the green channel of the lossless encoder input and encodes it.
    /// </summary>
    /// <param name="encoder">The lossless encoder. Its input plane has the image size.</param>
    /// <param name="plane">The alpha plane of the trial, filtered or not.</param>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="size">Receives the size of the compressed data in bytes, or 0 when the method returns null.</param>
    /// <returns>
    /// The compressed data, or null when the compressed data is larger than the plane. The caller owns and disposes the data.
    /// </returns>
    private static IMemoryOwner<byte>? EncodeTrial(Vp8LEncoder encoder, Buffer2D<byte> plane, int width, int height, out int size)
    {
        // The alpha values go to the green channel of the ARGB pixels. Unlike the other channels, the green channel can use extra transforms
        // of the lossless format, and these transforms can improve the compression. The values go straight into the input plane of the encoder,
        // one row at a time, so no other copy is necessary.
        Buffer2D<uint> bgra = encoder.Bgra;
        for (int y = 0; y < height; y++)
        {
            DispatchAlphaToGreen(plane.DangerousGetRowSpan(y), bgra.DangerousGetRowSpan(y));
        }

        return encoder.EncodeAlphaImageData(width, height, out size);
    }

    /// <summary>
    /// Counts the different alpha values in the plane.
    /// </summary>
    /// <param name="alpha">The alpha plane. Each row has the image width.</param>
    /// <param name="height">The image height.</param>
    /// <returns>The number of different alpha values, from 1 to 256.</returns>
    private static int GetColorCount(Buffer2D<byte> alpha, int height)
    {
        // One flag for each alpha value. Each value of the plane sets its flag to 1.
        InlineArray256<byte> seen = default;
        Span<byte> flags = seen;
        ref byte flagsRef = ref MemoryMarshal.GetReference(flags);
        for (int y = 0; y < height; y++)
        {
            Span<byte> row = alpha.DangerousGetRowSpan(y);
            ref byte rowRef = ref MemoryMarshal.GetReference(row);
            nuint length = (uint)row.Length;
            for (nuint x = 0; x < length; x++)
            {
                nuint value = Unsafe.Add(ref rowRef, x);
                Unsafe.Add(ref flagsRef, value) = 1;
            }
        }

        return flags.Count((byte)1);
    }

    /// <summary>
    /// Estimates the filter that gives the best compression of the alpha plane, as the fast filter selection of libwebp does.
    /// </summary>
    /// <remarks>
    /// The estimate samples every second value of every second row, from row 2 and column 2, and skips the last row and the last column.
    /// For each filter, a sample puts the absolute difference between the value and its prediction, divided by 16, in one of 16 bins.
    /// Without a filter, the prediction is a running mean of the samples of the row. The score of a filter is the sum of the indices of its
    /// used bins. The filter with the lowest score wins. Of equal scores, the first filter wins, in the order None, Horizontal, Vertical, Gradient.
    /// </remarks>
    /// <param name="alpha">The alpha plane. Each row has the image width.</param>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <returns>The estimated best filter.</returns>
    private static WebpAlphaFilterType EstimateBestFilter(Buffer2D<byte> alpha, int width, int height)
    {
        // A score uses only the presence of a bin, so one bit for each of the 16 bins holds the bins of a filter.
        uint noneBins = 0;
        uint horizontalBins = 0;
        uint verticalBins = 0;
        uint gradientBins = 0;

        // The sampled columns stop before the last column. The image width is at least 1, so the limit is not negative.
        nuint end = (uint)(width - 1);
        for (int y = 2; y < height - 1; y += 2)
        {
            ref byte rowRef = ref MemoryMarshal.GetReference(alpha.DangerousGetRowSpan(y));
            ref byte aboveRef = ref MemoryMarshal.GetReference(alpha.DangerousGetRowSpan(y - 1));

            // Each row starts the running mean at its first value.
            int mean = rowRef;
            for (nuint x = 2; x < end; x += 2)
            {
                int value = Unsafe.Add(ref rowRef, x);
                int left = Unsafe.Add(ref rowRef, x - 1);
                int above = Unsafe.Add(ref aboveRef, x);
                int aboveLeft = Unsafe.Add(ref aboveRef, x - 1);

                // The absolute difference is at most 255, so the bin index is at most 15.
                noneBins |= 1u << (Numerics.Abs(value - mean) >> 4);
                horizontalBins |= 1u << (Numerics.Abs(value - left) >> 4);
                verticalBins |= 1u << (Numerics.Abs(value - above) >> 4);
                gradientBins |= 1u << (Numerics.Abs(value - Numerics.ClampToByte(left + above - aboveLeft)) >> 4);
                mean = ((3 * mean) + value + 2) >> 2;
            }
        }

        // A strict comparison keeps the first filter of equal scores.
        WebpAlphaFilterType bestFilter = WebpAlphaFilterType.None;
        int bestScore = GetBinScore(noneBins);
        int score = GetBinScore(horizontalBins);
        if (score < bestScore)
        {
            bestScore = score;
            bestFilter = WebpAlphaFilterType.Horizontal;
        }

        score = GetBinScore(verticalBins);
        if (score < bestScore)
        {
            bestScore = score;
            bestFilter = WebpAlphaFilterType.Vertical;
        }

        score = GetBinScore(gradientBins);
        if (score < bestScore)
        {
            bestFilter = WebpAlphaFilterType.Gradient;
        }

        return bestFilter;
    }

    /// <summary>
    /// Gets the score of the used bins of a filter: the sum of the indices of the used bins.
    /// </summary>
    /// <param name="bins">The used bins. Bit i is set when bin i is used.</param>
    /// <returns>The score.</returns>
    private static int GetBinScore(uint bins)
    {
        int score = 0;
        while (bins != 0)
        {
            // Add the index of the lowest set bit, then clear that bit.
            score += BitOperations.TrailingZeroCount(bins);
            bins &= bins - 1;
        }

        return score;
    }

    /// <summary>
    /// Applies a filter to the alpha plane.
    /// </summary>
    /// <remarks>
    /// Each filtered value is the value minus its prediction, modulo 256. The horizontal filter predicts from the left value. The vertical filter
    /// predicts from the value above. The gradient filter predicts the left value plus the value above minus the value above left, clipped to 0..255.
    /// The first value has no prediction. Each filter predicts the other values of the first row from the left value. The horizontal and the
    /// gradient filters predict the first value of the other rows from the value above. See the WebP Container Specification, the ALPH chunk,
    /// filtering method: https://developers.google.com/speed/webp/docs/riff_container. All predictions use source values, so the values of a row
    /// are independent.
    /// </remarks>
    /// <param name="alpha">The alpha plane. Each row has the image width.</param>
    /// <param name="filtered">The filtered plane. It has the size of <paramref name="alpha"/>.</param>
    /// <param name="height">The image height.</param>
    /// <param name="filter">The filter. It is not <see cref="WebpAlphaFilterType.None"/>.</param>
    private static void FilterPlane(Buffer2D<byte> alpha, Buffer2D<byte> filtered, int height, WebpAlphaFilterType filter)
    {
        // The first row of each filter: the first value stays, and the other values subtract the value to their left.
        // Byte subtraction wraps modulo 256, as the filter requires.
        Span<byte> row = alpha.DangerousGetRowSpan(0);
        Span<byte> output = filtered.DangerousGetRowSpan(0);
        output[0] = row[0];
        TensorPrimitives.Subtract(row[1..], row[..^1], output[1..]);

        // The filter of the plane is chosen once, and each case runs its own row loop.
        switch (filter)
        {
            case WebpAlphaFilterType.Horizontal:
                for (int y = 1; y < height; y++)
                {
                    row = alpha.DangerousGetRowSpan(y);
                    output = filtered.DangerousGetRowSpan(y);
                    output[0] = (byte)(row[0] - alpha.DangerousGetRowSpan(y - 1)[0]);
                    TensorPrimitives.Subtract(row[1..], row[..^1], output[1..]);
                }

                break;
            case WebpAlphaFilterType.Vertical:
                for (int y = 1; y < height; y++)
                {
                    TensorPrimitives.Subtract(alpha.DangerousGetRowSpan(y), alpha.DangerousGetRowSpan(y - 1), filtered.DangerousGetRowSpan(y));
                }

                break;
            case WebpAlphaFilterType.Gradient:
                for (int y = 1; y < height; y++)
                {
                    row = alpha.DangerousGetRowSpan(y);
                    Span<byte> above = alpha.DangerousGetRowSpan(y - 1);
                    output = filtered.DangerousGetRowSpan(y);
                    output[0] = (byte)(row[0] - above[0]);
                    GradientFilterRow(row, above, output);
                }

                break;
        }
    }

    /// <summary>
    /// Applies the gradient filter to the values of a row after the first value.
    /// </summary>
    /// <param name="row">The source row.</param>
    /// <param name="above">The source row above. It has the length of <paramref name="row"/>.</param>
    /// <param name="output">The filtered row. It has the length of <paramref name="row"/>. The method does not write the first value.</param>
    private static void GradientFilterRow(ReadOnlySpan<byte> row, ReadOnlySpan<byte> above, Span<byte> output)
    {
        // Each value x subtracts clip(left + above - aboveLeft), with left = row[x - 1], above = above[x] and aboveLeft = above[x - 1].
        // All four inputs are source values. Thus each vector loads them at x and x - 1, and it filters all its lanes at the same time.
        ref byte rowRef = ref MemoryMarshal.GetReference(row);
        ref byte aboveRef = ref MemoryMarshal.GetReference(above);
        ref byte outputRef = ref MemoryMarshal.GetReference(output);
        nuint length = (uint)row.Length;
        nuint x = 1;

        if (Vector512.IsHardwareAccelerated)
        {
            // Lane i of each vector holds the value of column x + i, or of its left neighbor for the loads at x - 1.
            for (; x + (uint)Vector512<byte>.Count <= length; x += (uint)Vector512<byte>.Count)
            {
                Vector512<byte> value = Vector512.LoadUnsafe(ref rowRef, x);
                Vector512<byte> left = Vector512.LoadUnsafe(ref rowRef, x - 1);
                Vector512<byte> top = Vector512.LoadUnsafe(ref aboveRef, x);
                Vector512<byte> topLeft = Vector512.LoadUnsafe(ref aboveRef, x - 1);
                (value - GradientPredict(left, top, topLeft)).StoreUnsafe(ref outputRef, x);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            // The same lane layout as the 512-bit path, with 32 lanes.
            for (; x + (uint)Vector256<byte>.Count <= length; x += (uint)Vector256<byte>.Count)
            {
                Vector256<byte> value = Vector256.LoadUnsafe(ref rowRef, x);
                Vector256<byte> left = Vector256.LoadUnsafe(ref rowRef, x - 1);
                Vector256<byte> top = Vector256.LoadUnsafe(ref aboveRef, x);
                Vector256<byte> topLeft = Vector256.LoadUnsafe(ref aboveRef, x - 1);
                (value - GradientPredict(left, top, topLeft)).StoreUnsafe(ref outputRef, x);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            // The same lane layout as the 512-bit path, with 16 lanes.
            for (; x + (uint)Vector128<byte>.Count <= length; x += (uint)Vector128<byte>.Count)
            {
                Vector128<byte> value = Vector128.LoadUnsafe(ref rowRef, x);
                Vector128<byte> left = Vector128.LoadUnsafe(ref rowRef, x - 1);
                Vector128<byte> top = Vector128.LoadUnsafe(ref aboveRef, x);
                Vector128<byte> topLeft = Vector128.LoadUnsafe(ref aboveRef, x - 1);
                (value - GradientPredict(left, top, topLeft)).StoreUnsafe(ref outputRef, x);
            }
        }

        // Finish a partial vector, or the entire row when hardware acceleration is unavailable.
        for (; x < length; x++)
        {
            int prediction = Numerics.ClampToByte(Unsafe.Add(ref rowRef, x - 1) + Unsafe.Add(ref aboveRef, x) - Unsafe.Add(ref aboveRef, x - 1));
            Unsafe.Add(ref outputRef, x) = (byte)(Unsafe.Add(ref rowRef, x) - prediction);
        }
    }

    /// <summary>
    /// Gets the gradient prediction clip(left + top - topLeft) of each lane, clipped to 0..255.
    /// </summary>
    /// <param name="left">The left values.</param>
    /// <param name="top">The values above.</param>
    /// <param name="topLeft">The values above left.</param>
    /// <returns>The predictions.</returns>
    [MethodImpl(InliningOptions.AlwaysInline)]
    private static Vector512<byte> GradientPredict(Vector512<byte> left, Vector512<byte> top, Vector512<byte> topLeft)
    {
        // Widen splits the 64 byte lanes into the lower and the upper 32 lanes, as 16-bit lanes. The sum is from -255 to 510. The 16-bit
        // arithmetic wraps, so the lanes read as signed values hold the exact sum. Clamp clips it to 0..255, and Narrow then keeps the value
        // and restores the lane order.
        (Vector512<ushort> leftLower, Vector512<ushort> leftUpper) = Vector512.Widen(left);
        (Vector512<ushort> topLower, Vector512<ushort> topUpper) = Vector512.Widen(top);
        (Vector512<ushort> topLeftLower, Vector512<ushort> topLeftUpper) = Vector512.Widen(topLeft);
        Vector512<short> max = Vector512.Create((short)byte.MaxValue);
        Vector512<short> lower = Vector512.Clamp((leftLower + topLower - topLeftLower).AsInt16(), Vector512<short>.Zero, max);
        Vector512<short> upper = Vector512.Clamp((leftUpper + topUpper - topLeftUpper).AsInt16(), Vector512<short>.Zero, max);
        return Vector512.Narrow(lower.AsUInt16(), upper.AsUInt16());
    }

    /// <summary>
    /// Gets the gradient prediction clip(left + top - topLeft) of each lane, clipped to 0..255.
    /// </summary>
    /// <param name="left">The left values.</param>
    /// <param name="top">The values above.</param>
    /// <param name="topLeft">The values above left.</param>
    /// <returns>The predictions.</returns>
    [MethodImpl(InliningOptions.AlwaysInline)]
    private static Vector256<byte> GradientPredict(Vector256<byte> left, Vector256<byte> top, Vector256<byte> topLeft)
    {
        // The same steps as the 512-bit overload, with 32 byte lanes.
        (Vector256<ushort> leftLower, Vector256<ushort> leftUpper) = Vector256.Widen(left);
        (Vector256<ushort> topLower, Vector256<ushort> topUpper) = Vector256.Widen(top);
        (Vector256<ushort> topLeftLower, Vector256<ushort> topLeftUpper) = Vector256.Widen(topLeft);
        Vector256<short> max = Vector256.Create((short)byte.MaxValue);
        Vector256<short> lower = Vector256.Clamp((leftLower + topLower - topLeftLower).AsInt16(), Vector256<short>.Zero, max);
        Vector256<short> upper = Vector256.Clamp((leftUpper + topUpper - topLeftUpper).AsInt16(), Vector256<short>.Zero, max);
        return Vector256.Narrow(lower.AsUInt16(), upper.AsUInt16());
    }

    /// <summary>
    /// Gets the gradient prediction clip(left + top - topLeft) of each lane, clipped to 0..255.
    /// </summary>
    /// <param name="left">The left values.</param>
    /// <param name="top">The values above.</param>
    /// <param name="topLeft">The values above left.</param>
    /// <returns>The predictions.</returns>
    [MethodImpl(InliningOptions.AlwaysInline)]
    private static Vector128<byte> GradientPredict(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft)
    {
        // The same steps as the 512-bit overload, with 16 byte lanes.
        (Vector128<ushort> leftLower, Vector128<ushort> leftUpper) = Vector128.Widen(left);
        (Vector128<ushort> topLower, Vector128<ushort> topUpper) = Vector128.Widen(top);
        (Vector128<ushort> topLeftLower, Vector128<ushort> topLeftUpper) = Vector128.Widen(topLeft);
        Vector128<short> max = Vector128.Create((short)byte.MaxValue);
        Vector128<short> lower = Vector128.Clamp((leftLower + topLower - topLeftLower).AsInt16(), Vector128<short>.Zero, max);
        Vector128<short> upper = Vector128.Clamp((leftUpper + topUpper - topLeftUpper).AsInt16(), Vector128<short>.Zero, max);
        return Vector128.Narrow(lower.AsUInt16(), upper.AsUInt16());
    }
}
