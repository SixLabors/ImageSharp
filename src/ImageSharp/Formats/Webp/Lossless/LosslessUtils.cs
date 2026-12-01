// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// Utility functions for the lossless decoder.
/// </summary>
internal static partial class LosslessUtils
{
    /// <summary>
    /// The number of values that the prefix code lookup tables cover.
    /// </summary>
    private const int PrefixLookupIdxMax = 512;

    /// <summary>
    /// The number of values that the log2 lookup tables cover.
    /// </summary>
    private const int LogLookupIdxMax = 256;

    /// <summary>
    /// The value from which the approximate log2 adds a correction term.
    /// </summary>
    private const int ApproxLogMax = 4096;

    /// <summary>
    /// The value from which the log2 functions call <see cref="Math.Log(double)"/> in place of the table approximation.
    /// </summary>
    private const int ApproxLogWithCorrectionMax = 65536;

    /// <summary>
    /// The value of 1 / ln(2). It converts a natural logarithm to a base 2 logarithm.
    /// </summary>
    private const double Log2Reciprocal = 1.44269504088896338700465094007086;

    /// <summary>
    /// Gets the length of the match between two pixel sequences. A match that is not longer than <paramref name="bestLenMatch"/> is of no use
    /// to the caller, so the method first compares the values at <paramref name="bestLenMatch"/> and returns 0 when they differ.
    /// </summary>
    /// <param name="array1">The first pixel sequence. It covers at least <paramref name="maxLimit"/> values.</param>
    /// <param name="array2">The second pixel sequence. It covers at least <paramref name="maxLimit"/> values.</param>
    /// <param name="bestLenMatch">The length of the best match found so far.</param>
    /// <param name="maxLimit">The maximum number of values to compare.</param>
    /// <returns>
    /// The number of equal leading values, up to <paramref name="maxLimit"/>. The result is 0 when the values at <paramref name="bestLenMatch"/> differ.
    /// </returns>
    public static int FindMatchLength(ReadOnlySpan<uint> array1, ReadOnlySpan<uint> array2, int bestLenMatch, int maxLimit)
    {
        // Before 'expensive' linear match, check if the two arrays match at the
        // current best length index.
        if (array1[bestLenMatch] != array2[bestLenMatch])
        {
            return 0;
        }

        // The runtime compares the sequences with its SIMD prefix scan. Both views end at the limit, so an equal prefix cannot go past it.
        return array1[..maxLimit].CommonPrefixLength(array2[..maxLimit]);
    }

    /// <summary>
    /// Limits a copy length to the maximum length that a backward reference can store.
    /// </summary>
    /// <param name="len">The number of pixels available.</param>
    /// <returns>The smaller of the length and <see cref="BackwardReferenceEncoder.MaxLength"/>.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static int MaxFindCopyLength(int len) => len < BackwardReferenceEncoder.MaxLength ? len : BackwardReferenceEncoder.MaxLength;

    /// <summary>
    /// Gets the buffer of a plane that holds a flat position.
    /// </summary>
    /// <remarks>
    /// The LZ77 passes read a plane with flat positions: the position of a value is its row times the row width plus its column.
    /// Each buffer of the memory group holds whole rows, so the flat positions of one buffer are contiguous, and all buffers except
    /// the last have the same length. The memory group gets the span of a buffer from its memory manager. Thus the callers keep the
    /// span and its start position, and call again only when a position is outside the span.
    /// </remarks>
    /// <typeparam name="T">The value type of the plane.</typeparam>
    /// <param name="plane">The plane.</param>
    /// <param name="position">The flat position.</param>
    /// <param name="start">Receives the flat position of the first value of the buffer.</param>
    /// <returns>All values of the buffer.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Span<T> GetPlaneBuffer<T>(Buffer2D<T> plane, int position, out int start)
        where T : struct
    {
        MemoryGroup<T> group = plane.FastMemoryGroup;
        int index = position / group.BufferLength;
        start = index * group.BufferLength;
        return group[index].Span;
    }

    /// <summary>
    /// Gets a value of a plane at a flat position.
    /// </summary>
    /// <typeparam name="T">The value type of the plane.</typeparam>
    /// <param name="plane">The plane.</param>
    /// <param name="position">The flat position.</param>
    /// <param name="buffer">
    /// The buffer of the last read and its start position. The method replaces them with the buffer of <paramref name="position"/>
    /// when the position is outside the buffer. An empty span starts the first read.
    /// </param>
    /// <param name="start">The flat position of the first value of <paramref name="buffer"/>.</param>
    /// <returns>A reference to the value.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static ref T GetPlaneValue<T>(Buffer2D<T> plane, int position, ref Span<T> buffer, ref int start)
        where T : struct
    {
        // A position before the start gives a negative offset, which is a large unsigned value, so one compare tests both ends.
        if ((uint)(position - start) >= (uint)buffer.Length)
        {
            buffer = GetPlaneBuffer(plane, position, out start);
        }

        return ref buffer[position - start];
    }

    /// <summary>
    /// Copies the values of a range of flat positions of a plane. The range can cross the ends of rows and of buffers.
    /// </summary>
    /// <typeparam name="T">The value type of the plane.</typeparam>
    /// <param name="plane">The plane.</param>
    /// <param name="position">The first flat position.</param>
    /// <param name="destination">Receives the values. Its length is the number of values to copy.</param>
    public static void CopyPlaneRun<T>(Buffer2D<T> plane, int position, Span<T> destination)
        where T : struct
    {
        // Copy the part of the range in each buffer with one call.
        while (!destination.IsEmpty)
        {
            Span<T> buffer = GetPlaneBuffer(plane, position, out int start);
            int count = Math.Min(destination.Length, buffer.Length - (position - start));
            buffer.Slice(position - start, count).CopyTo(destination);
            position += count;
            destination = destination[count..];
        }
    }

    /// <summary>
    /// Gets the values of a range of flat positions of a plane as one span, when the range is in one buffer of the plane.
    /// </summary>
    /// <typeparam name="T">The value type of the plane.</typeparam>
    /// <param name="plane">The plane.</param>
    /// <param name="position">The first flat position.</param>
    /// <param name="length">The number of values.</param>
    /// <param name="run">Receives the values when the method returns <see langword="true"/>.</param>
    /// <returns>
    /// <see langword="true"/> when the range is in one buffer. Otherwise <see langword="false"/>, and the caller copies the range with
    /// <see cref="CopyPlaneRun{T}"/>.
    /// </returns>
    public static bool TryGetPlaneRun<T>(Buffer2D<T> plane, int position, int length, out Span<T> run)
        where T : struct
    {
        Span<T> buffer = GetPlaneBuffer(plane, position, out int start);
        int offset = position - start;
        if (buffer.Length - offset >= length)
        {
            run = buffer.Slice(offset, length);
            return true;
        }

        run = default;
        return false;
    }

    /// <summary>
    /// Sets a range of flat positions of a plane to one value.
    /// </summary>
    /// <typeparam name="T">The value type of the plane.</typeparam>
    /// <param name="plane">The plane.</param>
    /// <param name="position">The first flat position.</param>
    /// <param name="length">The number of values to set.</param>
    /// <param name="value">The value.</param>
    public static void FillPlane<T>(Buffer2D<T> plane, int position, int length, T value)
        where T : struct
    {
        // Fill the part of the range in each buffer with one call.
        while (length > 0)
        {
            Span<T> buffer = GetPlaneBuffer(plane, position, out int start);
            int count = Math.Min(length, buffer.Length - (position - start));
            buffer.Slice(position - start, count).Fill(value);
            position += count;
            length -= count;
        }
    }

    /// <summary>
    /// Gets the length of the match between the pixel sequences at two flat positions of a plane. A match that is not longer than
    /// <paramref name="bestLenMatch"/> is of no use to the caller, so the method first compares the values at
    /// <paramref name="bestLenMatch"/> and returns 0 when they differ.
    /// </summary>
    /// <param name="plane">The pixel plane.</param>
    /// <param name="position1">The flat position of the first sequence.</param>
    /// <param name="position2">The flat position of the second sequence.</param>
    /// <param name="bestLenMatch">The length of the best match found so far.</param>
    /// <param name="maxLimit">The maximum match length. Both sequences have at least this number of values in the plane.</param>
    /// <param name="buffer1">The buffer of the last read of the first sequence. See <see cref="GetPlaneValue{T}"/>.</param>
    /// <param name="start1">The flat position of the first value of <paramref name="buffer1"/>.</param>
    /// <param name="buffer2">The buffer of the last read of the second sequence. See <see cref="GetPlaneValue{T}"/>.</param>
    /// <param name="start2">The flat position of the first value of <paramref name="buffer2"/>.</param>
    /// <returns>
    /// The number of equal leading values, up to <paramref name="maxLimit"/>. The result is 0 when the values at <paramref name="bestLenMatch"/> differ.
    /// </returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static int FindMatchLength(
        Buffer2D<uint> plane,
        int position1,
        int position2,
        int bestLenMatch,
        int maxLimit,
        ref Span<uint> buffer1,
        ref int start1,
        ref Span<uint> buffer2,
        ref int start2)
    {
        if (GetPlaneValue(plane, position1 + bestLenMatch, ref buffer1, ref start1) != GetPlaneValue(plane, position2 + bestLenMatch, ref buffer2, ref start2))
        {
            return 0;
        }

        return CommonPrefixLength(plane, position1, position2, maxLimit, ref buffer1, ref start1, ref buffer2, ref start2);
    }

    /// <summary>
    /// Gets the number of equal leading values of the pixel sequences at two flat positions of a plane.
    /// </summary>
    /// <param name="plane">The pixel plane.</param>
    /// <param name="position1">The flat position of the first sequence.</param>
    /// <param name="position2">The flat position of the second sequence.</param>
    /// <param name="maxLimit">The maximum length. Both sequences have at least this number of values in the plane.</param>
    /// <param name="buffer1">The buffer of the last read of the first sequence. See <see cref="GetPlaneValue{T}"/>.</param>
    /// <param name="start1">The flat position of the first value of <paramref name="buffer1"/>.</param>
    /// <param name="buffer2">The buffer of the last read of the second sequence. See <see cref="GetPlaneValue{T}"/>.</param>
    /// <param name="start2">The flat position of the first value of <paramref name="buffer2"/>.</param>
    /// <returns>The number of equal leading values, up to <paramref name="maxLimit"/>.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static int CommonPrefixLength(
        Buffer2D<uint> plane,
        int position1,
        int position2,
        int maxLimit,
        ref Span<uint> buffer1,
        ref int start1,
        ref Span<uint> buffer2,
        ref int start2)
    {
        // Usually both sequences are in the buffers of the last reads. Then one runtime SIMD prefix scan compares them.
        int offset1 = position1 - start1;
        int offset2 = position2 - start2;
        if (offset1 >= 0 && buffer1.Length - offset1 >= maxLimit && offset2 >= 0 && buffer2.Length - offset2 >= maxLimit)
        {
            return buffer1.Slice(offset1, maxLimit).CommonPrefixLength(buffer2.Slice(offset2, maxLimit));
        }

        return CommonPrefixLengthAcrossBuffers(plane, position1, position2, maxLimit, ref buffer1, ref start1, ref buffer2, ref start2);
    }

    /// <summary>
    /// Gets the number of equal leading values of two pixel sequences when a sequence is not in the buffer of its last read, or
    /// continues after the end of that buffer.
    /// </summary>
    /// <param name="plane">The pixel plane.</param>
    /// <param name="position1">The flat position of the first sequence.</param>
    /// <param name="position2">The flat position of the second sequence.</param>
    /// <param name="maxLimit">The maximum length. Both sequences have at least this number of values in the plane.</param>
    /// <param name="buffer1">The buffer of the last read of the first sequence. It receives the buffer of the last compared value.</param>
    /// <param name="start1">The flat position of the first value of <paramref name="buffer1"/>.</param>
    /// <param name="buffer2">The buffer of the last read of the second sequence. It receives the buffer of the last compared value.</param>
    /// <param name="start2">The flat position of the first value of <paramref name="buffer2"/>.</param>
    /// <returns>The number of equal leading values, up to <paramref name="maxLimit"/>.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int CommonPrefixLengthAcrossBuffers(
        Buffer2D<uint> plane,
        int position1,
        int position2,
        int maxLimit,
        ref Span<uint> buffer1,
        ref int start1,
        ref Span<uint> buffer2,
        ref int start2)
    {
        // Compare one segment at a time. A segment ends at the end of a buffer of either sequence or at the limit.
        int length = 0;
        while (length < maxLimit)
        {
            GetPlaneValue(plane, position1 + length, ref buffer1, ref start1);
            GetPlaneValue(plane, position2 + length, ref buffer2, ref start2);
            int offset1 = position1 + length - start1;
            int offset2 = position2 + length - start2;
            int count = Math.Min(maxLimit - length, Math.Min(buffer1.Length - offset1, buffer2.Length - offset2));
            int equal = buffer1.Slice(offset1, count).CommonPrefixLength(buffer2.Slice(offset2, count));
            length += equal;
            if (equal < count)
            {
                break;
            }
        }

        return length;
    }

    /// <summary>
    /// Gets the prefix code of a distance or length and the number of its extra bits.
    /// </summary>
    /// <param name="distance">The distance or length.</param>
    /// <param name="extraBits">Receives the number of extra bits.</param>
    /// <returns>The prefix code.</returns>
    public static int PrefixEncodeBits(int distance, ref int extraBits)
    {
        if (distance < PrefixLookupIdxMax)
        {
            (int code, int bits) = WebpLookupTables.PrefixEncodeCode[distance];
            extraBits = bits;
            return code;
        }

        return PrefixEncodeBitsNoLut(distance, ref extraBits);
    }

    /// <summary>
    /// Gets the prefix code of a distance or length, the number of its extra bits and the value of the extra bits.
    /// </summary>
    /// <param name="distance">The distance or length.</param>
    /// <param name="extraBits">Receives the number of extra bits.</param>
    /// <param name="extraBitsValue">Receives the value of the extra bits.</param>
    /// <returns>The prefix code.</returns>
    public static int PrefixEncode(int distance, ref int extraBits, ref int extraBitsValue)
    {
        if (distance < PrefixLookupIdxMax)
        {
            (int code, int bits) = WebpLookupTables.PrefixEncodeCode[distance];
            extraBits = bits;
            extraBitsValue = WebpLookupTables.PrefixEncodeExtraBitsValue[distance];

            return code;
        }

        return PrefixEncodeNoLut(distance, ref extraBits, ref extraBitsValue);
    }

    /// <summary>
    /// Add green to blue and red channels (i.e. perform the inverse transform of 'subtract green').
    /// </summary>
    /// <param name="pixelData">The pixel data to apply the transformation.</param>
    public static void AddGreenToBlueAndRed(Span<uint> pixelData) => TransformPixels(pixelData, default(AddGreenOperator));

    /// <summary>
    /// Subtracts green from blue and red channels, the subtract green transform of the encoder.
    /// </summary>
    /// <param name="pixelData">The pixel data to apply the transformation.</param>
    public static void SubtractGreenFromBlueAndRed(Span<uint> pixelData) => TransformPixels(pixelData, default(SubtractGreenOperator));

    /// <summary>
    /// If there are not many unique pixel values, it is more efficient to create a color index array and replace the pixel values by the array's indices.
    /// This will reverse the color index transform for a batch of rows.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The green channel of each value holds the palette indices. With 16 colors or fewer, each value packs 2, 4 or 8 indices, the first pixel in the
    /// low bits. See the WebP Lossless Bitstream Specification, section 4.4 "Color Indexing Transform":
    /// https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </para>
    /// <para>
    /// For each row, <see cref="SimdUtils.ExtractBytes"/> copies the green bytes to <paramref name="indexRow"/>, and <see cref="PaletteExpander"/> expands
    /// them through the palette into the row. The rows expand in place from the last to the first. A packed row is not longer than an expanded row, so
    /// expanded row y ends before the expanded row y + 1 starts, and it starts at or after the end of packed row y - 1. Thus each write replaces only
    /// values that the transform read before.
    /// </para>
    /// </remarks>
    /// <param name="transform">The transform data contains color table size and the entries in the color table.</param>
    /// <param name="pixelData">The packed rows of the batch, one after the other. On return, the expanded rows.</param>
    /// <param name="rowCount">The number of rows in the batch.</param>
    /// <param name="indexRow">The scratch for the palette indices of one packed row.</param>
    public static void ColorIndexInverseTransform(Vp8LTransform transform, Span<uint> pixelData, int rowCount, Span<byte> indexRow)
    {
        int bitsPerIndex = 8 >> transform.Bits;
        int width = transform.XSize;
        int packedWidth = SubSampleSize(width, transform.Bits);

        // The palette has 1 << bitsPerIndex entries, one for each value of an index.
        ReadOnlySpan<uint> colorMap = transform.Data.GetSpan();
        Span<byte> indices = indexRow[..packedWidth];
        for (int y = rowCount - 1; y >= 0; y--)
        {
            SimdUtils.ExtractBytes(pixelData.Slice(y * packedWidth, packedWidth), indices, 1);
            PaletteExpander.ExpandLowBitsFirst(indices, bitsPerIndex, colorMap, pixelData.Slice(y * width, width));
        }
    }

    /// <summary>
    /// The goal of the color transform is to de-correlate the R, G and B values of each pixel.
    /// Color transform keeps the green (G) value as it is, transforms red (R) based on green and transforms blue (B) based on green and then based on red.
    /// </summary>
    /// <param name="transform">The transform data.</param>
    /// <param name="pixelData">The rows of the batch, one after the other.</param>
    /// <param name="firstRow">The image row of the first row of the batch. It selects the tile row of the transform data.</param>
    /// <param name="rowCount">The number of rows in the batch.</param>
    public static void ColorSpaceInverseTransform(Vp8LTransform transform, Span<uint> pixelData, int firstRow, int rowCount)
    {
        int width = transform.XSize;
        int yEnd = firstRow + rowCount;
        int tileWidth = 1 << transform.Bits;
        int mask = tileWidth - 1;
        int safeWidth = width & ~mask;
        int remainingWidth = width - safeWidth;
        int tilesPerRow = SubSampleSize(width, transform.Bits);
        int y = firstRow;
        int predRowIdxStart = (y >> transform.Bits) * tilesPerRow;
        Span<uint> transformData = transform.Data.GetSpan();

        int pixelPos = 0;
        while (y < yEnd)
        {
            int predRowIdx = predRowIdxStart;
            Vp8LMultipliers m = default;
            int srcSafeEnd = pixelPos + safeWidth;
            int srcEnd = pixelPos + width;
            while (pixelPos < srcSafeEnd)
            {
                uint colorCode = transformData[predRowIdx++];
                ColorCodeToMultipliers(colorCode, ref m);
                TransformColorInverse(m, pixelData.Slice(pixelPos, tileWidth));
                pixelPos += tileWidth;
            }

            if (pixelPos < srcEnd)
            {
                uint colorCode = transformData[predRowIdx];
                ColorCodeToMultipliers(colorCode, ref m);
                TransformColorInverse(m, pixelData.Slice(pixelPos, remainingWidth));
                pixelPos += remainingWidth;
            }

            y++;
            if ((y & mask) == 0)
            {
                predRowIdxStart += tilesPerRow;
            }
        }
    }

    /// <summary>
    /// Color transform keeps the green (G) value as it is, transforms red (R) based on green and transforms blue (B) based on green and then based on red.
    /// </summary>
    /// <param name="m">The Vp8LMultipliers.</param>
    /// <param name="pixelData">The pixel data to transform.</param>
    /// <param name="numPixels">The number of pixels to process.</param>
    public static void TransformColor(Vp8LMultipliers m, Span<uint> pixelData, int numPixels)
        => TransformPixels(pixelData[..numPixels], new TransformColorOperator(m));

    /// <summary>
    /// Reverses the color space transform.
    /// </summary>
    /// <param name="m">The color transform element.</param>
    /// <param name="pixelData">The pixel data to apply the inverse transform on.</param>
    public static void TransformColorInverse(Vp8LMultipliers m, Span<uint> pixelData) => TransformPixels(pixelData, new TransformColorInverseOperator(m));

    /// <summary>
    /// Reverses the predictor transform: each pixel is its residual plus the prediction from the pixels before it in scan-line order.
    /// The image is divided into square tiles, and all pixels of a tile use the prediction mode of the tile.
    /// See the WebP Lossless Bitstream Specification, section 4.1 "Predictor Transform":
    /// https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </summary>
    /// <remarks>
    /// The method works in place on a batch of rows. A prediction reads the left pixel and the top-left, top and top-right pixels. In scan-line order, these
    /// pixels are final before the pixel. The top-right pixel of the last pixel of a row is the first pixel of the current row. That pixel uses
    /// the top predictor, so it is final before the other pixels of the row. The specification gives this rule in section 4.1.
    /// The row above the batch is the first row of <paramref name="pixelData"/>, directly before the batch rows. Thus the top-right read of the last pixel of
    /// the first batch row reaches the first pixel of that row. At the end, the method copies the last batch row to that place. The next batch then predicts
    /// from the predictor output of this batch, also when later transforms change the batch rows.
    /// </remarks>
    /// <param name="transform">The transform data.</param>
    /// <param name="pixelData">
    /// One row of <see cref="Vp8LTransform.XSize"/> pixels with the predictor output of the row above the batch, then the rows of the batch.
    /// The method does not read the first row when <paramref name="firstRow"/> is 0.
    /// </param>
    /// <param name="firstRow">The image row of the first row of the batch. It selects the tile row of the transform data.</param>
    /// <param name="rowCount">The number of rows in the batch. It is at least 1.</param>
    public static void PredictorInverseTransform(Vp8LTransform transform, Span<uint> pixelData, int firstRow, int rowCount)
    {
        // The row ref walks one row at a time. The upper row is at offset -width. The predictors read the left pixel at offset -1 and the top-left pixel at
        // offset -width - 1. These reads stay inside the pixel data because the first image row and the first column use other predictors.
        int width = transform.XSize;
        ref uint pixels = ref Unsafe.Add(ref MemoryMarshal.GetReference(pixelData), (uint)width);
        Span<uint> transformData = transform.Data.GetSpan();

        int y = firstRow;
        int yEnd = firstRow + rowCount;
        if (y == 0)
        {
            // The first pixel follows the black (mode 0) mode, and the rest of the first row the L (mode 1) mode. These modes do not read the row above.
            PredictorAdd(0, ref pixels, ref pixels, 1);
            PredictorAdd(1, ref Unsafe.Add(ref pixels, (nuint)1), ref pixels, width - 1);
            pixels = ref Unsafe.Add(ref pixels, (uint)width);
            y = 1;
        }

        int tileWidth = 1 << transform.Bits;
        int mask = tileWidth - 1;
        int tilesPerRow = SubSampleSize(width, transform.Bits);
        int predictorModeIdxBase = (y >> transform.Bits) * tilesPerRow;
        while (y < yEnd)
        {
            int predictorModeIdx = predictorModeIdxBase;
            int x = 1;

            // First pixel follows the T (mode=2) mode.
            PredictorAdd(2, ref pixels, ref Unsafe.Subtract(ref pixels, (uint)width), 1);

            // .. the rest:
            while (x < width)
            {
                int predictorMode = (int)((transformData[predictorModeIdx++] >> 8) & 0xf);
                int xEnd = (x & ~mask) + tileWidth;
                if (xEnd > width)
                {
                    xEnd = width;
                }

                // There are 14 different prediction modes. The mode value has 4 bits. PredictorAdd uses mode 0 for the modes 14 and 15, as libwebp does.
                PredictorAdd(predictorMode, ref Unsafe.Add(ref pixels, (uint)x), ref Unsafe.Subtract(ref pixels, (uint)(width - x)), xEnd - x);
                x = xEnd;
            }

            pixels = ref Unsafe.Add(ref pixels, (uint)width);
            y++;

            if ((y & mask) == 0)
            {
                // Use the same mask, since tiles are squares.
                predictorModeIdxBase += tilesPerRow;
            }
        }

        // Keep the predictor output of the last row for the next batch.
        pixelData.Slice(width * rowCount, width).CopyTo(pixelData);
    }

    /// <summary>
    /// Decodes a delta-coded color table. Each component of a color is the sum, mod 256, of its coded value and the same component
    /// of the previous color.
    /// </summary>
    /// <remarks>
    /// The colors are a run of left-predicted 4-byte pixels, the same rule as the left predictor, so <see cref="SimdUtils.AddLeft"/> decodes them. See the
    /// WebP Lossless Bitstream Specification, section 4.4 "Color Indexing Transform". The caller allocates the table clean, so the entries after the
    /// last color stay zero.
    /// </remarks>
    /// <param name="numColors">The number of colors in the coded table.</param>
    /// <param name="transformData">The delta-coded colors.</param>
    /// <param name="newColorMap">Receives the decoded colors. Its entries after <paramref name="numColors"/> are zero.</param>
    public static void ExpandColorMap(int numColors, Span<uint> transformData, Span<uint> newColorMap)
    {
        transformData[..numColors].CopyTo(newColorMap);
        SimdUtils.AddLeft(MemoryMarshal.AsBytes(newColorMap[1..numColors]), 4, newColorMap[0]);
    }

    /// <summary>
    /// Difference of each component, mod 256.
    /// </summary>
    /// <param name="a">The ARGB pixel to subtract from.</param>
    /// <param name="b">The ARGB pixel to subtract.</param>
    /// <returns>The ARGB pixel that holds the difference of each component, mod 256.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static uint SubPixels(uint a, uint b)
    {
        uint alphaAndGreen = 0x00ff00ffu + (a & 0xff00ff00u) - (b & 0xff00ff00u);
        uint redAndBlue = 0xff00ff00u + (a & 0x00ff00ffu) - (b & 0x00ff00ffu);
        return (alphaAndGreen & 0xff00ff00u) | (redAndBlue & 0x00ff00ffu);
    }

    /// <summary>
    /// Bundles multiple (1, 2, 4 or 8) pixels into a single pixel.
    /// </summary>
    /// <param name="row">The palette indices of the row. It has at least <paramref name="width"/> values.</param>
    /// <param name="width">The number of pixels in the row.</param>
    /// <param name="xBits">The base 2 logarithm of the number of pixels in one packed pixel. The range is 0 to 3.</param>
    /// <param name="dst">The packed pixels. It has at least <c>SubSampleSize(width, xBits)</c> values.</param>
    public static void BundleColorMap(ReadOnlySpan<byte> row, int width, int xBits, Span<uint> dst)
    {
        switch (xBits)
        {
            case 0:
                BundleColorMap<Bundle1Operator>(row, width, dst);
                break;
            case 1:
                BundleColorMap<Bundle2Operator>(row, width, dst);
                break;
            case 2:
                BundleColorMap<Bundle4Operator>(row, width, dst);
                break;
            default:
                BundleColorMap<Bundle8Operator>(row, width, dst);
                break;
        }
    }

    /// <summary>
    /// Bundles <c>1 &lt;&lt; TOperator.XBits</c> pixels into a single pixel.
    /// </summary>
    /// <remarks>
    /// The vector loops read whole vectors of indices. A vector holds a multiple of 8 indices, so each vector writes whole packed pixels.
    /// The scalar loop then starts at the first index of a packed pixel and finishes the row, or does the full row without hardware acceleration.
    /// </remarks>
    /// <typeparam name="TOperator">The operator for the number of pixels in one packed pixel.</typeparam>
    /// <param name="row">The palette indices of the row. It has at least <paramref name="width"/> values.</param>
    /// <param name="width">The number of pixels in the row.</param>
    /// <param name="dst">The packed pixels. It has at least <c>SubSampleSize(width, TOperator.XBits)</c> values.</param>
    private static void BundleColorMap<TOperator>(ReadOnlySpan<byte> row, int width, Span<uint> dst)
        where TOperator : IBundleOperator
    {
        int xBits = TOperator.XBits;
        ref byte source = ref MemoryMarshal.GetReference(row);
        ref uint destination = ref MemoryMarshal.GetReference(dst);
        nuint length = (uint)width;
        nuint x = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            for (; x + (uint)Vector512<byte>.Count <= length; x += (uint)Vector512<byte>.Count)
            {
                TOperator.Bundle(Vector512.LoadUnsafe(ref source, x), ref Unsafe.Add(ref destination, x >> xBits));
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            for (; x + (uint)Vector256<byte>.Count <= length; x += (uint)Vector256<byte>.Count)
            {
                TOperator.Bundle(Vector256.LoadUnsafe(ref source, x), ref Unsafe.Add(ref destination, x >> xBits));
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; x + (uint)Vector128<byte>.Count <= length; x += (uint)Vector128<byte>.Count)
            {
                TOperator.Bundle(Vector128.LoadUnsafe(ref source, x), ref Unsafe.Add(ref destination, x >> xBits));
            }
        }

        if (xBits > 0)
        {
            // Each index takes bitDepth bits of the green byte. Index xSub of a packed pixel starts at bit 8 + (bitDepth * xSub).
            int bitDepth = 1 << (3 - xBits);
            nuint mask = (1u << xBits) - 1;
            uint code = 0xff000000;
            for (; x < length; x++)
            {
                int xSub = (int)(x & mask);
                if (xSub == 0)
                {
                    code = 0xff000000;
                }

                code |= (uint)Unsafe.Add(ref source, x) << (8 + (bitDepth * xSub));
                Unsafe.Add(ref destination, x >> xBits) = code;
            }
        }
        else
        {
            for (; x < length; x++)
            {
                Unsafe.Add(ref destination, x) = 0xff000000 | ((uint)Unsafe.Add(ref source, x) << 8);
            }
        }
    }

    /// <summary>
    /// Compute the combined Shanon's entropy for distribution {X} and {X+Y}.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The result is the sum of -FastSLog2 of each non-zero count of X and of X + Y, plus FastSLog2 of the two totals. The counts are not negative, so a
    /// zero X + Y means that X is zero too. Thus each index with a non-zero X + Y adds the X + Y term, then the X term when X is not zero.
    /// </para>
    /// <para>
    /// The histograms are sparse. Each vector step adds the counts to the totals and finds the non-zero X + Y lanes with one compare. Only those lanes
    /// compute logarithms, in index order. Each width and the scalar form add the terms in the same order, so the double sum, and the encoder
    /// decisions that use it, are the same on each platform.
    /// </para>
    /// </remarks>
    /// <param name="x">The population counts of distribution X. It holds 256 values.</param>
    /// <param name="y">The population counts of distribution Y. It holds 256 values.</param>
    /// <returns>Shanon entropy.</returns>
    public static float CombinedShannonEntropy(ReadOnlySpan<int> x, ReadOnlySpan<int> y)
    {
        ref int xRef = ref MemoryMarshal.GetReference(x);
        ref int yRef = ref MemoryMarshal.GetReference(y);
        double retVal = 0.0d;
        uint sumX;
        uint sumXY;

        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<int> sumX512 = Vector512<int>.Zero;
            Vector512<int> sumXY512 = Vector512<int>.Zero;
            for (nuint i = 0; i < 256; i += (uint)Vector512<int>.Count)
            {
                Vector512<int> xVec = Vector512.LoadUnsafe(ref xRef, i);
                Vector512<int> xy = xVec + Vector512.LoadUnsafe(ref yRef, i);
                sumX512 += xVec;
                sumXY512 += xy;
                retVal = AddEntropyTerms(ref xRef, ref yRef, i, (~Vector512.Equals(xy, Vector512<int>.Zero)).ExtractMostSignificantBits(), retVal);
            }

            sumX = (uint)Vector512.Sum(sumX512);
            sumXY = (uint)Vector512.Sum(sumXY512);
        }
        else if (Vector256.IsHardwareAccelerated)
        {
            Vector256<int> sumX256 = Vector256<int>.Zero;
            Vector256<int> sumXY256 = Vector256<int>.Zero;
            for (nuint i = 0; i < 256; i += (uint)Vector256<int>.Count)
            {
                Vector256<int> xVec = Vector256.LoadUnsafe(ref xRef, i);
                Vector256<int> xy = xVec + Vector256.LoadUnsafe(ref yRef, i);
                sumX256 += xVec;
                sumXY256 += xy;
                retVal = AddEntropyTerms(ref xRef, ref yRef, i, (~Vector256.Equals(xy, Vector256<int>.Zero)).ExtractMostSignificantBits(), retVal);
            }

            sumX = (uint)Vector256.Sum(sumX256);
            sumXY = (uint)Vector256.Sum(sumXY256);
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            Vector128<int> sumX128 = Vector128<int>.Zero;
            Vector128<int> sumXY128 = Vector128<int>.Zero;
            for (nuint i = 0; i < 256; i += (uint)Vector128<int>.Count)
            {
                Vector128<int> xVec = Vector128.LoadUnsafe(ref xRef, i);
                Vector128<int> xy = xVec + Vector128.LoadUnsafe(ref yRef, i);
                sumX128 += xVec;
                sumXY128 += xy;
                retVal = AddEntropyTerms(ref xRef, ref yRef, i, (~Vector128.Equals(xy, Vector128<int>.Zero)).ExtractMostSignificantBits(), retVal);
            }

            sumX = (uint)Vector128.Sum(sumX128);
            sumXY = (uint)Vector128.Sum(sumXY128);
        }
        else
        {
            sumX = 0;
            sumXY = 0;
            for (nuint i = 0; i < 256; i++)
            {
                uint xi = (uint)Unsafe.Add(ref xRef, i);
                uint xy = xi + (uint)Unsafe.Add(ref yRef, i);
                sumX += xi;
                sumXY += xy;
                if (xy != 0)
                {
                    retVal = AddEntropyTerms(ref xRef, ref yRef, i, 1, retVal);
                }
            }
        }

        retVal += FastSLog2(sumX) + FastSLog2(sumXY);
        return (float)retVal;
    }

    /// <summary>
    /// Subtracts the entropy terms of the non-zero X + Y lanes of one block from <paramref name="retVal"/>, in index order.
    /// </summary>
    /// <param name="xRef">The first count of X.</param>
    /// <param name="yRef">The first count of Y.</param>
    /// <param name="start">The index of the first lane of the block.</param>
    /// <param name="nonZero">Bit k is set when X + Y of lane k is not zero.</param>
    /// <param name="retVal">The sum before the block.</param>
    /// <returns>The sum after the block.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static double AddEntropyTerms(ref int xRef, ref int yRef, nuint start, ulong nonZero, double retVal)
    {
        while (nonZero != 0)
        {
            nuint i = start + (uint)BitOperations.TrailingZeroCount(nonZero);
            nonZero &= nonZero - 1;
            uint xi = (uint)Unsafe.Add(ref xRef, i);
            retVal -= FastSLog2(xi + (uint)Unsafe.Add(ref yRef, i));
            if (xi != 0)
            {
                retVal -= FastSLog2(xi);
            }
        }

        return retVal;
    }

    /// <summary>
    /// Applies the forward color transform to the red channel: red - delta(green).
    /// </summary>
    /// <param name="greenToRed">The green-to-red multiplier.</param>
    /// <param name="argb">The ARGB pixel.</param>
    /// <returns>The transformed red value.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static byte TransformColorRed(sbyte greenToRed, uint argb)
    {
        sbyte green = U32ToS8(argb >> 8);
        int newRed = (int)(argb >> 16);
        newRed -= ColorTransformDelta(greenToRed, green);
        return (byte)(newRed & 0xff);
    }

    /// <summary>
    /// Applies the forward color transform to the blue channel: blue - delta(green) - delta(red).
    /// </summary>
    /// <param name="greenToBlue">The green-to-blue multiplier.</param>
    /// <param name="redToBlue">The red-to-blue multiplier.</param>
    /// <param name="argb">The ARGB pixel.</param>
    /// <returns>The transformed blue value.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static byte TransformColorBlue(sbyte greenToBlue, sbyte redToBlue, uint argb)
    {
        sbyte green = U32ToS8(argb >> 8);
        sbyte red = U32ToS8(argb >> 16);
        int newBlue = (int)(argb & 0xff);
        newBlue -= ColorTransformDelta(greenToBlue, green);
        newBlue -= ColorTransformDelta(redToBlue, red);
        return (byte)(newBlue & 0xff);
    }

    /// <summary>
    /// Fast calculation of log2(v) for integer input.
    /// </summary>
    /// <param name="v">The input value.</param>
    /// <returns>The approximate base 2 logarithm of <paramref name="v"/>.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static float FastLog2(uint v) => v < LogLookupIdxMax ? WebpLookupTables.Log2Table[(int)v] : FastLog2Slow(v);

    /// <summary>
    /// Fast calculation of v * log2(v) for integer input.
    /// </summary>
    /// <param name="v">The input value.</param>
    /// <returns>The approximate value of <paramref name="v"/> * log2(<paramref name="v"/>).</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static float FastSLog2(uint v) => v < LogLookupIdxMax ? WebpLookupTables.SLog2Table[(int)v] : FastSLog2Slow(v);

    /// <summary>
    /// Unpacks the color transform multipliers from a transform image pixel. Bits 0-7 hold green-to-red, bits 8-15 green-to-blue
    /// and bits 16-23 red-to-blue.
    /// </summary>
    /// <param name="colorCode">The transform image pixel.</param>
    /// <param name="m">Receives the multipliers.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void ColorCodeToMultipliers(uint colorCode, ref Vp8LMultipliers m)
    {
        m.GreenToRed = (byte)(colorCode & 0xff);
        m.GreenToBlue = (byte)((colorCode >> 8) & 0xff);
        m.RedToBlue = (byte)((colorCode >> 16) & 0xff);
    }

    /// <summary>
    /// Converts a near lossless quality to the maximum number of low bits to remove from each component.
    /// </summary>
    /// <remarks>
    /// Quality 100 gives 0 bits, 80 to 99 give 1, 60 to 79 give 2, 40 to 59 give 3, 20 to 39 give 4, and 0 to 19 give 5.
    /// </remarks>
    /// <param name="nearLosslessQuality">The near lossless quality, from 0 to 100.</param>
    /// <returns>The number of bits, from 0 to 5.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static int NearLosslessBits(int nearLosslessQuality) => 5 - (nearLosslessQuality / 20);

    /// <summary>
    /// Computes an approximation of v * log2(v) for values that the lookup table does not cover.
    /// </summary>
    /// <param name="v">The value. It must be at least <see cref="LogLookupIdxMax"/>.</param>
    /// <returns>The approximate value of v * log2(v).</returns>
    private static float FastSLog2Slow(uint v)
    {
        DebugGuard.MustBeGreaterThanOrEqualTo<uint>(v, LogLookupIdxMax, nameof(v));

        if (v < ApproxLogWithCorrectionMax)
        {
            int logCnt = 0;
            uint y = 1;
            float vF = v;
            uint origV = v;
            do
            {
                ++logCnt;
                v >>= 1;
                y <<= 1;
            }
            while (v >= LogLookupIdxMax);

            // vf = (2^log_cnt) * Xf; where y = 2^log_cnt and Xf < 256
            // Xf = floor(Xf) * (1 + (v % y) / v)
            // log2(Xf) = log2(floor(Xf)) + log2(1 + (v % y) / v)
            // The correction factor: log(1 + d) ~ d; for very small d values, so
            // log2(1 + (v % y) / v) ~ LOG_2_RECIPROCAL * (v % y)/v
            // LOG_2_RECIPROCAL ~ 23/16
            int correction = (int)((23 * (origV & (y - 1))) >> 4);
            return (vF * (WebpLookupTables.Log2Table[(int)v] + logCnt)) + correction;
        }

        return (float)(Log2Reciprocal * v * Math.Log(v));
    }

    /// <summary>
    /// Computes an approximation of log2(v) for values that the lookup table does not cover.
    /// </summary>
    /// <param name="v">The value. It must be at least <see cref="LogLookupIdxMax"/>.</param>
    /// <returns>The approximate value of log2(v).</returns>
    private static float FastLog2Slow(uint v)
    {
        DebugGuard.MustBeGreaterThanOrEqualTo<uint>(v, LogLookupIdxMax, nameof(v));

        if (v < ApproxLogWithCorrectionMax)
        {
            int logCnt = 0;
            uint y = 1;
            uint origV = v;
            do
            {
                ++logCnt;
                v >>= 1;
                y <<= 1;
            }
            while (v >= LogLookupIdxMax);

            double log2 = WebpLookupTables.Log2Table[(int)v] + logCnt;
            if (origV >= ApproxLogMax)
            {
                // Since the division is still expensive, add this correction factor only
                // for large values of 'v'.
                int correction = (int)(23 * (origV & (y - 1))) >> 4;
                log2 += (double)correction / origV;
            }

            return (float)log2;
        }

        return (float)(Log2Reciprocal * Math.Log(v));
    }

    /// <summary>
    /// Splitting of distance and length codes into prefixes and
    /// extra bits. The prefixes are encoded with an entropy code
    /// while the extra bits are stored just as normal bits.
    /// </summary>
    /// <param name="distance">The distance or length. The value must be at least 3.</param>
    /// <param name="extraBits">Receives the number of extra bits.</param>
    /// <returns>The prefix code.</returns>
    private static int PrefixEncodeBitsNoLut(int distance, ref int extraBits)
    {
        int highestBit = BitOperations.Log2((uint)--distance);
        int secondHighestBit = (distance >> (highestBit - 1)) & 1;
        extraBits = highestBit - 1;
        int code = (2 * highestBit) + secondHighestBit;
        return code;
    }

    /// <summary>
    /// Computes the prefix code of a distance or length, the number of its extra bits and the value of the extra bits without the lookup tables.
    /// The code comes from the two highest bits of distance - 1. The extra bits are the bits below them.
    /// </summary>
    /// <param name="distance">The distance or length. The value must be at least 3.</param>
    /// <param name="extraBits">Receives the number of extra bits.</param>
    /// <param name="extraBitsValue">Receives the value of the extra bits.</param>
    /// <returns>The prefix code.</returns>
    private static int PrefixEncodeNoLut(int distance, ref int extraBits, ref int extraBitsValue)
    {
        int highestBit = BitOperations.Log2((uint)--distance);
        int secondHighestBit = (distance >> (highestBit - 1)) & 1;
        extraBits = highestBit - 1;
        extraBitsValue = distance & ((1 << extraBits) - 1);
        int code = (2 * highestBit) + secondHighestBit;
        return code;
    }

    /// <summary>
    /// Computes sampled size of 'size' when sampling using 'sampling bits'.
    /// </summary>
    /// <param name="size">The size in pixels.</param>
    /// <param name="samplingBits">The base-2 logarithm of the block size in pixels.</param>
    /// <returns>The number of blocks that cover <paramref name="size"/>, rounded up.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static int SubSampleSize(int size, int samplingBits) => (size + (1 << samplingBits) - 1) >> samplingBits;

    /// <summary>
    /// Sum of each component, mod 256.
    /// </summary>
    /// <param name="a">The first ARGB pixel.</param>
    /// <param name="b">The second ARGB pixel.</param>
    /// <returns>The ARGB pixel that holds the sum of each component, mod 256.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static uint AddPixels(uint a, uint b)
    {
        uint alphaAndGreen = (a & 0xff00ff00u) + (b & 0xff00ff00u);
        uint redAndBlue = (a & 0x00ff00ffu) + (b & 0x00ff00ffu);
        return (alphaAndGreen & 0xff00ff00u) | (redAndBlue & 0x00ff00ffu);
    }

    /// <summary>
    /// Converts a signed 8-bit color transform multiplier to a 16-bit vector constant. The result is the sign-extended multiplier times 8.
    /// </summary>
    /// <remarks>
    /// The constants are sign-extended multipliers, shifted left by 5 bits.
    /// </remarks>
    /// <param name="x">The multiplier. Only the low 8 bits are used.</param>
    /// <returns>The multiplier times 8.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static short Cst5b(int x) => (short)(((short)(x << 8)) >> 5);

    /// <summary>
    /// Computes clamp(c0 + c1 - c2) in each channel, with the clamp to [0, 255].
    /// </summary>
    /// <param name="c0">The first pixel.</param>
    /// <param name="c1">The second pixel.</param>
    /// <param name="c2">The pixel to subtract.</param>
    /// <returns>The clamped result.</returns>
    private static uint ClampedAddSubtractFull(uint c0, uint c1, uint c2)
    {
        int a = AddSubtractComponentFull((int)(c0 >> 24), (int)(c1 >> 24), (int)(c2 >> 24));
        int r = AddSubtractComponentFull((int)((c0 >> 16) & 0xff), (int)((c1 >> 16) & 0xff), (int)((c2 >> 16) & 0xff));
        int g = AddSubtractComponentFull((int)((c0 >> 8) & 0xff), (int)((c1 >> 8) & 0xff), (int)((c2 >> 8) & 0xff));
        int b = AddSubtractComponentFull((int)(c0 & 0xff), (int)(c1 & 0xff), (int)(c2 & 0xff));
        return ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
    }

    /// <summary>
    /// Computes clamp(a + (a - c2) / 2) in each channel, with a = Average2(c0, c1), the division rounded toward zero and the clamp to [0, 255].
    /// </summary>
    /// <param name="c0">The first pixel of the average.</param>
    /// <param name="c1">The second pixel of the average.</param>
    /// <param name="c2">The pixel to move away from.</param>
    /// <returns>The clamped result.</returns>
    private static uint ClampedAddSubtractHalf(uint c0, uint c1, uint c2)
    {
        uint ave = Average2(c0, c1);
        int a = AddSubtractComponentHalf((int)(ave >> 24), (int)(c2 >> 24));
        int r = AddSubtractComponentHalf((int)((ave >> 16) & 0xff), (int)((c2 >> 16) & 0xff));
        int g = AddSubtractComponentHalf((int)((ave >> 8) & 0xff), (int)((c2 >> 8) & 0xff));
        int b = AddSubtractComponentHalf((int)(ave & 0xff), (int)(c2 & 0xff));
        return ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
    }

    /// <summary>
    /// Computes clamp(a + (a - b) / 2) for one component, with the division rounded toward zero and the clamp to [0, 255].
    /// </summary>
    /// <param name="a">The average component.</param>
    /// <param name="b">The component to move away from.</param>
    /// <returns>The clamped component.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int AddSubtractComponentHalf(int a, int b) => Numerics.ClampToByte(a + ((a - b) / 2));

    /// <summary>
    /// Computes clamp(a + b - c) for one component, with the clamp to [0, 255].
    /// </summary>
    /// <param name="a">The first component.</param>
    /// <param name="b">The second component.</param>
    /// <param name="c">The component to subtract.</param>
    /// <returns>The clamped component.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int AddSubtractComponentFull(int a, int b, int c) => Numerics.ClampToByte(a + b - c);

    /// <summary>
    /// Selects the pixel <paramref name="a"/> or <paramref name="b"/>. The result is <paramref name="b"/> when the channel distances from
    /// <paramref name="c"/> to <paramref name="b"/> sum to more than the distances to <paramref name="a"/>. Otherwise it is <paramref name="a"/>.
    /// </summary>
    /// <param name="a">The top pixel.</param>
    /// <param name="b">The left pixel.</param>
    /// <param name="c">The top-left pixel.</param>
    /// <returns>The selected pixel.</returns>
    private static uint Select(uint a, uint b, uint c)
    {
        int paMinusPb =
            Sub3((int)(a >> 24), (int)(b >> 24), (int)(c >> 24)) +
            Sub3((int)((a >> 16) & 0xff), (int)((b >> 16) & 0xff), (int)((c >> 16) & 0xff)) +
            Sub3((int)((a >> 8) & 0xff), (int)((b >> 8) & 0xff), (int)((c >> 8) & 0xff)) +
            Sub3((int)(a & 0xff), (int)(b & 0xff), (int)(c & 0xff));

        return paMinusPb <= 0 ? a : b;
    }

    /// <summary>
    /// Computes |b - c| - |a - c| for one component.
    /// </summary>
    /// <param name="a">The top component.</param>
    /// <param name="b">The left component.</param>
    /// <param name="c">The top-left component.</param>
    /// <returns>The difference of the two distances.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int Sub3(int a, int b, int c)
    {
        int pb = b - c;
        int pa = a - c;
        return Math.Abs(pb) - Math.Abs(pa);
    }

    /// <summary>
    /// Computes the average of two pixels in each channel, rounded down. The shared bits plus half of the different bits give the average
    /// with no carry between channels.
    /// </summary>
    /// <param name="a0">The first pixel.</param>
    /// <param name="a1">The second pixel.</param>
    /// <returns>The average pixel.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static uint Average2(uint a0, uint a1) => (((a0 ^ a1) & 0xfefefefeu) >> 1) + (a0 & a1);

    /// <summary>
    /// Computes Average2(Average2(a0, a2), a1) in each channel.
    /// </summary>
    /// <param name="a0">The first pixel.</param>
    /// <param name="a1">The second pixel.</param>
    /// <param name="a2">The third pixel.</param>
    /// <returns>The average pixel.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static uint Average3(uint a0, uint a1, uint a2) => Average2(Average2(a0, a2), a1);

    /// <summary>
    /// Computes Average2(Average2(a0, a1), Average2(a2, a3)) in each channel.
    /// </summary>
    /// <param name="a0">The first pixel.</param>
    /// <param name="a1">The second pixel.</param>
    /// <param name="a2">The third pixel.</param>
    /// <param name="a3">The fourth pixel.</param>
    /// <returns>The average pixel.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static uint Average4(uint a0, uint a1, uint a2, uint a3) => Average2(Average2(a0, a1), Average2(a2, a3));

    /// <summary>
    /// Computes the color transform delta (multiplier * color) >> 5, with both values signed 8-bit.
    /// </summary>
    /// <param name="colorPred">The multiplier.</param>
    /// <param name="color">The color component.</param>
    /// <returns>The delta.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int ColorTransformDelta(sbyte colorPred, sbyte color) => (colorPred * color) >> 5;

    /// <summary>
    /// Reinterprets the low 8 bits of a value as a signed 8-bit value.
    /// </summary>
    /// <param name="v">The value.</param>
    /// <returns>The signed 8-bit value.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static sbyte U32ToS8(uint v) => (sbyte)(v & 0xff);
}
