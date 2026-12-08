// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

// ReSharper disable InconsistentNaming
namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Shared methods of the lossy (VP8) encoder and decoder: distortion measures, transforms, predictions and loop filters.
/// Unless a member states otherwise, the block rows have a stride of <see cref="WebpConstants.Bps"/>.
/// </summary>
internal static class LossyUtils
{
    /// <summary>
    /// Returns the sum of squared differences between two 16x16 blocks.
    /// </summary>
    /// <param name="a">The first sample of the first block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="b">The first sample of the second block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <returns>The sum of squared differences.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static int Vp8_Sse16x16(Span<byte> a, Span<byte> b) => Vp8_Sse16xN(ref MemoryMarshal.GetReference(a), ref MemoryMarshal.GetReference(b), 16);

    /// <summary>
    /// Returns the sum of squared differences between two 16x8 blocks.
    /// </summary>
    /// <param name="a">The first sample of the first block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="b">The first sample of the second block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <returns>The sum of squared differences.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static int Vp8_Sse16x8(Span<byte> a, Span<byte> b) => Vp8_Sse16xN(ref MemoryMarshal.GetReference(a), ref MemoryMarshal.GetReference(b), 8);

    /// <summary>
    /// Returns the sum of squared differences between two 4x4 blocks.
    /// </summary>
    /// <param name="a">The first sample of the first block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="b">The first sample of the second block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <returns>The sum of squared differences.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static int Vp8_Sse4x4(Span<byte> a, Span<byte> b)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            // The four rows of 4 samples fill one vector, row y in 32-bit lane y.
            ref byte aRef = ref MemoryMarshal.GetReference(a);
            ref byte bRef = ref MemoryMarshal.GetReference(b);
            Vector128<byte> a0 = Vector128.Create(
                Unsafe.ReadUnaligned<uint>(ref aRef),
                Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref aRef, (nuint)WebpConstants.Bps)),
                Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref aRef, (nuint)(WebpConstants.Bps * 2))),
                Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref aRef, (nuint)(WebpConstants.Bps * 3)))).AsByte();

            Vector128<byte> b0 = Vector128.Create(
                Unsafe.ReadUnaligned<uint>(ref bRef),
                Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref bRef, (nuint)WebpConstants.Bps)),
                Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref bRef, (nuint)(WebpConstants.Bps * 2))),
                Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref bRef, (nuint)(WebpConstants.Bps * 3)))).AsByte();

            return Vector128.Sum(SubtractAndAccumulate(a0, b0));
        }

        return Vp8_SseNxN(a, b, 4, 4);
    }

    /// <summary>
    /// Returns the sum of squared differences between two blocks of <paramref name="w"/> by <paramref name="h"/> samples.
    /// </summary>
    /// <param name="a">The first sample of the first block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="b">The first sample of the second block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="w">The block width.</param>
    /// <param name="h">The block height.</param>
    /// <returns>The sum of squared differences.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static int Vp8_SseNxN(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, int w, int h)
    {
        int count = 0;
        int offset = 0;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int diff = a[offset + x] - b[offset + x];
                count += diff * diff;
            }

            offset += WebpConstants.Bps;
        }

        return count;
    }

    /// <summary>
    /// Returns the sum of squared differences between two blocks of 16 samples by <paramref name="rows"/> rows.
    /// </summary>
    /// <param name="a">The first sample of the first block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="b">The first sample of the second block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="rows">The number of rows: 8 or 16.</param>
    /// <returns>The sum of squared differences.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int Vp8_Sse16xN(ref byte a, ref byte b, int rows)
    {
        // A 16-sample row is one 128-bit vector. A 256-bit vector holds two rows and a 512-bit vector holds four. The row
        // count is a multiple of four, so the widest accelerated width takes all rows.
        const nuint stride = WebpConstants.Bps;
        nuint end = (uint)rows * stride;
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<int> sum = Vector512<int>.Zero;
            for (nuint offset = 0; offset < end; offset += 4 * stride)
            {
                ref byte a0 = ref Unsafe.Add(ref a, offset);
                ref byte b0 = ref Unsafe.Add(ref b, offset);
                Vector512<byte> aRows = Vector512.Create(
                    Vector256.Create(Vector128.LoadUnsafe(ref a0), Vector128.LoadUnsafe(ref a0, stride)),
                    Vector256.Create(Vector128.LoadUnsafe(ref a0, 2 * stride), Vector128.LoadUnsafe(ref a0, 3 * stride)));

                Vector512<byte> bRows = Vector512.Create(
                    Vector256.Create(Vector128.LoadUnsafe(ref b0), Vector128.LoadUnsafe(ref b0, stride)),
                    Vector256.Create(Vector128.LoadUnsafe(ref b0, 2 * stride), Vector128.LoadUnsafe(ref b0, 3 * stride)));

                sum += SubtractAndAccumulate(aRows, bRows);
            }

            return Vector512.Sum(sum);
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<int> sum = Vector256<int>.Zero;
            for (nuint offset = 0; offset < end; offset += 2 * stride)
            {
                ref byte a0 = ref Unsafe.Add(ref a, offset);
                ref byte b0 = ref Unsafe.Add(ref b, offset);
                Vector256<byte> aRows = Vector256.Create(Vector128.LoadUnsafe(ref a0), Vector128.LoadUnsafe(ref a0, stride));
                Vector256<byte> bRows = Vector256.Create(Vector128.LoadUnsafe(ref b0), Vector128.LoadUnsafe(ref b0, stride));
                sum += SubtractAndAccumulate(aRows, bRows);
            }

            return Vector256.Sum(sum);
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<int> sum = Vector128<int>.Zero;
            for (nuint offset = 0; offset < end; offset += stride)
            {
                sum += SubtractAndAccumulate(Vector128.LoadUnsafe(ref a, offset), Vector128.LoadUnsafe(ref b, offset));
            }

            return Vector128.Sum(sum);
        }

        return Vp8_SseNxN(MemoryMarshal.CreateReadOnlySpan(ref a, (int)end), MemoryMarshal.CreateReadOnlySpan(ref b, (int)end), 16, rows);
    }

    /// <summary>
    /// Returns the squared differences of two vectors of samples, added in groups of four.
    /// </summary>
    /// <remarks>
    /// The difference of two samples is |a - b| from 0 to 255, so each square is exact in a 16-bit multiply-add, and each
    /// 32-bit lane holds the sum of four squares. The lane order does not matter, because the caller adds all lanes.
    /// </remarks>
    /// <param name="a">The first samples.</param>
    /// <param name="b">The second samples.</param>
    /// <returns>The sums of squared differences.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static Vector128<int> SubtractAndAccumulate(Vector128<byte> a, Vector128<byte> b)
    {
        // One of the two saturating differences is |a - b| and the other is 0, so their OR is |a - b|.
        Vector128<byte> difference = Vector128.SubtractSaturate(a, b) | Vector128.SubtractSaturate(b, a);
        Vector128<short> low = Vector128_.UnpackLow(difference, Vector128<byte>.Zero).AsInt16();
        Vector128<short> high = Vector128_.UnpackHigh(difference, Vector128<byte>.Zero).AsInt16();
        return Vector128_.MultiplyAddAdjacent(low, low) + Vector128_.MultiplyAddAdjacent(high, high);
    }

    /// <inheritdoc cref="SubtractAndAccumulate(Vector128{byte}, Vector128{byte})"/>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static Vector256<int> SubtractAndAccumulate(Vector256<byte> a, Vector256<byte> b)
    {
        Vector256<byte> difference = Vector256.SubtractSaturate(a, b) | Vector256.SubtractSaturate(b, a);
        Vector256<short> low = Vector256_.UnpackLow(difference, Vector256<byte>.Zero).AsInt16();
        Vector256<short> high = Vector256_.UnpackHigh(difference, Vector256<byte>.Zero).AsInt16();
        return Vector256_.MultiplyAddAdjacent(low, low) + Vector256_.MultiplyAddAdjacent(high, high);
    }

    /// <inheritdoc cref="SubtractAndAccumulate(Vector128{byte}, Vector128{byte})"/>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static Vector512<int> SubtractAndAccumulate(Vector512<byte> a, Vector512<byte> b)
    {
        Vector512<byte> difference = Vector512.SubtractSaturate(a, b) | Vector512.SubtractSaturate(b, a);
        Vector512<short> low = Vector512_.UnpackLow(difference, Vector512<byte>.Zero).AsInt16();
        Vector512<short> high = Vector512_.UnpackHigh(difference, Vector512<byte>.Zero).AsInt16();
        return Vector512_.MultiplyAddAdjacent(low, low) + Vector512_.MultiplyAddAdjacent(high, high);
    }

    /// <summary>
    /// Returns the sums of squared differences between one 4x4 source block and two horizontally adjacent 4x4 blocks.
    /// </summary>
    /// <param name="src">The first sample of the source block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="pair">
    /// The first sample of the two blocks. Each row has the 4 samples of the first block, then the 4 samples of the second block.
    /// The rows have a stride of <see cref="WebpConstants.Bps"/>.
    /// </param>
    /// <param name="sse0">The sum of squared differences against the first block.</param>
    /// <param name="sse1">The sum of squared differences against the second block.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void Vp8_Sse4x4Pair(ref byte src, ref byte pair, out int sse0, out int sse1)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            // Each row fills eight 16-bit lanes: the source row in lanes 0 to 3 and again in lanes 4 to 7, the first block row
            // in lanes 0 to 3 and the second block row in lanes 4 to 7. Each difference is -255 to 255, so each square is
            // exact, and the multiply-add gives 32-bit lane 0 and 1 the sums of the first block and lane 2 and 3 of the second.
            Vector128<int> sum = Vector128<int>.Zero;
            for (nuint y = 0; y < 4 * WebpConstants.Bps; y += WebpConstants.Bps)
            {
                Vector128<ushort> s = Vector128.WidenLower(Vp8Encoding.RepeatedSourceOperator.Load(ref Unsafe.Add(ref src, y)));
                Vector128<ushort> p = Vector128.WidenLower(Vp8Encoding.AdjacentSourceOperator.Load(ref Unsafe.Add(ref pair, y)));
                Vector128<short> d = (s - p).AsInt16();
                sum += Vector128_.MultiplyAddAdjacent(d, d);
            }

            // Add each odd lane to its even lane.
            sum += Vector128_.ShuffleNative(sum, 0b_10_11_00_01);
            sse0 = sum.ToScalar();
            sse1 = sum.GetElement(2);
            return;
        }

        int sum0 = 0;
        int sum1 = 0;
        for (nuint y = 0; y < 4 * WebpConstants.Bps; y += WebpConstants.Bps)
        {
            for (nuint x = 0; x < 4; x++)
            {
                int s = Unsafe.Add(ref src, y + x);
                int d0 = s - Unsafe.Add(ref pair, y + x);
                int d1 = s - Unsafe.Add(ref pair, y + x + 4);
                sum0 += d0 * d0;
                sum1 += d1 * d1;
            }
        }

        sse0 = sum0;
        sse1 = sum1;
    }

    /// <summary>
    /// Copies a 4x4 block.
    /// </summary>
    /// <param name="src">The first source sample. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="dst">The first destination sample, with the same layout as <paramref name="src"/>.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void Vp8Copy4X4(ref byte src, ref byte dst)
    {
        for (nuint y = 0; y < 4 * WebpConstants.Bps; y += WebpConstants.Bps)
        {
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, y), Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref src, y)));
        }
    }

    /// <summary>
    /// Copies a block of 8 rows of 16 samples.
    /// </summary>
    /// <param name="src">The first source sample. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="dst">The first destination sample, with the same layout as <paramref name="src"/>.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void Vp8Copy16X8(ref byte src, ref byte dst)
    {
        // The constant size lets the JIT copy each row with one 16-byte load and store.
        for (nuint y = 0; y < 8 * WebpConstants.Bps; y += WebpConstants.Bps)
        {
            Unsafe.CopyBlockUnaligned(ref Unsafe.Add(ref dst, y), ref Unsafe.Add(ref src, y), 16);
        }
    }

    /// <summary>
    /// Returns the spectral distortion between a 16x16 source block and a 16x16 block: the sum over the 16 4x4 blocks of
    /// the absolute difference of their weighted Hadamard sums, each divided by 32.
    /// </summary>
    /// <param name="srcSums">
    /// The first of the 16 weighted sums of the source blocks in raster order, from <see cref="TTransformSums16X16"/>.
    /// The source does not change between the modes of a macroblock, so its sums are computed once.
    /// </param>
    /// <param name="b">The first sample of the block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="w">The first of the 16 weights: a row-major symmetric 4x4 matrix.</param>
    /// <param name="scratch">The first of the 16 scratch integers of the scalar path.</param>
    /// <returns>The distortion.</returns>
    public static int Vp8Disto16X16(ref int srcSums, ref byte b, ref ushort w, ref int scratch)
    {
        // Each 4x4 term is |S(a) - S(b)| >> 5 with the weighted sums S. The sums are exact integers, so the difference of
        // the precomputed source sums and the block sums is the same as the difference in one transform of both blocks.
        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<int> d = Vector128<int>.Zero;
            for (nuint y = 0; y < 4; y++)
            {
                Vector128<int> sums = TTransformSums4(ref Unsafe.Add(ref b, y * 4 * WebpConstants.Bps), ref w);
                d += Vector128.ShiftRightArithmetic(Vector128.Abs(Vector128.LoadUnsafe(ref srcSums, y * 4) - sums), 5);
            }

            return Vector128.Sum(d);
        }

        int disto = 0;
        for (nuint y = 0; y < 4; y++)
        {
            for (nuint x = 0; x < 4; x++)
            {
                int sum = TTransform(ref Unsafe.Add(ref b, (y * 4 * WebpConstants.Bps) + (x * 4)), ref w, ref scratch);
                disto += Math.Abs(Unsafe.Add(ref srcSums, (y * 4) + x) - sum) >> 5;
            }
        }

        return disto;
    }

    /// <summary>
    /// Returns the spectral distortion between two 4x4 blocks: the absolute difference of their weighted Hadamard sums,
    /// divided by 32.
    /// </summary>
    /// <param name="a">The first block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="b">The second block, with the same layout as <paramref name="a"/>.</param>
    /// <param name="w">The 16 weights: a row-major symmetric 4x4 matrix.</param>
    /// <param name="scratch">The scratch buffer of the scalar path. It holds at least 16 integers.</param>
    /// <returns>The distortion.</returns>
    public static int Vp8Disto4X4(Span<byte> a, Span<byte> b, Span<ushort> w, Span<int> scratch)
    {
        ref byte aRef = ref MemoryMarshal.GetReference(a);
        ref byte bRef = ref MemoryMarshal.GetReference(b);
        ref ushort wRef = ref MemoryMarshal.GetReference(w);
        if (Vector128.IsHardwareAccelerated)
        {
            // Byte lanes 0 to 3 of each row hold the row of a, byte lanes 4 to 7 the row of b.
            TTransform(
                TTransformRows(ref aRef, ref bRef, 0),
                TTransformRows(ref aRef, ref bRef, WebpConstants.Bps),
                TTransformRows(ref aRef, ref bRef, WebpConstants.Bps * 2),
                TTransformRows(ref aRef, ref bRef, WebpConstants.Bps * 3),
                Vector128.LoadUnsafe(ref wRef).AsInt16(),
                Vector128.LoadUnsafe(ref wRef, 8).AsInt16(),
                out Vector128<int> sumA,
                out Vector128<int> sumB);

            return Math.Abs(Vector128.Sum(sumA - sumB)) >> 5;
        }

        ref int scratchRef = ref MemoryMarshal.GetReference(scratch);
        int sum1 = TTransform(ref aRef, ref wRef, ref scratchRef);
        int sum2 = TTransform(ref bRef, ref wRef, ref scratchRef);

        return Math.Abs(sum2 - sum1) >> 5;
    }

    /// <summary>
    /// Loads one row of two 4x4 blocks in separate buffers for the 128-bit form of <c>TTransform</c>.
    /// </summary>
    /// <param name="a">The first sample of the first block.</param>
    /// <param name="b">The first sample of the second block.</param>
    /// <param name="row">The offset of the row.</param>
    /// <returns>The row samples: 16-bit lanes 0 to 3 for the first block, 4 to 7 for the second block.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static Vector128<short> TTransformRows(ref byte a, ref byte b, nuint row)
    {
        uint rowA = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref a, row));
        uint rowB = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref b, row));
        return Vector128.WidenLower(Vector128.Create(rowA, rowB, 0, 0).AsByte()).AsInt16();
    }

    /// <summary>
    /// Predicts a 16x16 luma block with the DC mode: the rounded mean of the 16 top and the 16 left samples. See RFC 6386, section 12.2.
    /// </summary>
    /// <remarks>
    /// Each intra predictor writes the block at <paramref name="dst"/> in the work buffer, with <see cref="WebpConstants.Bps"/> bytes between rows. The top
    /// samples are the row before the block, and the left samples the column before it.
    /// </remarks>
    /// <param name="dst">The first sample of the block.</param>
    public static void DC16(ref byte dst) => Fill16(ref dst, (byte)((16 + SumTop16(ref dst) + SumLeft(ref dst, 16)) >> 5));

    /// <summary>
    /// Predicts a 16x16 luma block with the TrueMotion mode. See RFC 6386, section 12.2.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void TM16(ref byte dst) => TrueMotion(ref dst, 16);

    /// <summary>
    /// Predicts a 16x16 luma block with the vertical mode: each row is the top row.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void VE16(ref byte dst)
    {
        ref byte top = ref Unsafe.Subtract(ref dst, (nuint)WebpConstants.Bps);
        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<byte> row = Vector128.LoadUnsafe(ref top);
            for (nuint y = 0; y < 16; y++)
            {
                row.StoreUnsafe(ref dst, y * WebpConstants.Bps);
            }

            return;
        }

        for (nuint y = 0; y < 16; y++)
        {
            Unsafe.CopyBlockUnaligned(ref Unsafe.Add(ref dst, y * WebpConstants.Bps), ref top, 16);
        }
    }

    /// <summary>
    /// Predicts a 16x16 luma block with the horizontal mode: each row is its left sample.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void HE16(ref byte dst)
    {
        for (nuint y = 0; y < 16; y++)
        {
            ref byte row = ref Unsafe.Add(ref dst, y * WebpConstants.Bps);
            FillRow16(ref row, Unsafe.Subtract(ref row, (nuint)1));
        }
    }

    /// <summary>
    /// Predicts a 16x16 luma block with the DC mode when the top samples are not available.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void DC16NoTop(ref byte dst) => Fill16(ref dst, (byte)((8 + SumLeft(ref dst, 16)) >> 4));

    /// <summary>
    /// Predicts a 16x16 luma block with the DC mode when the left samples are not available.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void DC16NoLeft(ref byte dst) => Fill16(ref dst, (byte)((8 + SumTop16(ref dst)) >> 4));

    /// <summary>
    /// Predicts a 16x16 luma block with the DC mode when no samples are available: the value 128.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void DC16NoTopLeft(ref byte dst) => Fill16(ref dst, 0x80);

    /// <summary>
    /// Predicts an 8x8 chroma block with the DC mode: the rounded mean of the 8 top and the 8 left samples.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void DC8uv(ref byte dst) => Fill8(ref dst, (byte)((8 + SumTop8(ref dst) + SumLeft(ref dst, 8)) >> 4));

    /// <summary>
    /// Predicts an 8x8 chroma block with the TrueMotion mode.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void TM8uv(ref byte dst) => TrueMotion(ref dst, 8);

    /// <summary>
    /// Predicts an 8x8 chroma block with the vertical mode: each row is the top row.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void VE8uv(ref byte dst)
    {
        ulong top = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Subtract(ref dst, (nuint)WebpConstants.Bps));
        for (nuint y = 0; y < 8; y++)
        {
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, y * WebpConstants.Bps), top);
        }
    }

    /// <summary>
    /// Predicts an 8x8 chroma block with the horizontal mode: each row is its left sample.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void HE8uv(ref byte dst)
    {
        for (nuint y = 0; y < 8; y++)
        {
            ref byte row = ref Unsafe.Add(ref dst, y * WebpConstants.Bps);
            Unsafe.WriteUnaligned(ref row, 0x0101010101010101UL * Unsafe.Subtract(ref row, (nuint)1));
        }
    }

    /// <summary>
    /// Predicts an 8x8 chroma block with the DC mode when the top samples are not available.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void DC8uvNoTop(ref byte dst) => Fill8(ref dst, (byte)((4 + SumLeft(ref dst, 8)) >> 3));

    /// <summary>
    /// Predicts an 8x8 chroma block with the DC mode when the left samples are not available.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void DC8uvNoLeft(ref byte dst) => Fill8(ref dst, (byte)((4 + SumTop8(ref dst)) >> 3));

    /// <summary>
    /// Predicts an 8x8 chroma block with the DC mode when no samples are available: the value 128.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void DC8uvNoTopLeft(ref byte dst) => Fill8(ref dst, 0x80);

    /// <summary>
    /// Predicts a 4x4 luma block with the DC mode: the rounded mean of the 4 top and the 4 left samples.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void DC4(ref byte dst)
    {
        ref byte top = ref Unsafe.Subtract(ref dst, (nuint)WebpConstants.Bps);
        int dc = 4 + top + Unsafe.Add(ref top, (nuint)1) + Unsafe.Add(ref top, (nuint)2) + Unsafe.Add(ref top, (nuint)3) + SumLeft(ref dst, 4);
        Store4Rows(ref dst, 0x01010101U * (uint)(dc >> 3));
    }

    /// <summary>
    /// Predicts a 4x4 luma block with the TrueMotion mode.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void TM4(ref byte dst) => TrueMotion(ref dst, 4);

    /// <summary>
    /// Predicts a 4x4 luma block with the vertical mode: each row is the top row, smoothed with Avg3.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void VE4(ref byte dst)
    {
        ref byte top = ref Unsafe.Subtract(ref dst, (nuint)WebpConstants.Bps);
        if (Vector128.IsHardwareAccelerated)
        {
            // Lanes 0 to 7 are the samples top[-1] to top[6]. Lane k of the result is Avg3(top[k - 1], top[k], top[k + 1]).
            Vector128<byte> xabcdefg = Load8(ref Unsafe.Subtract(ref top, (nuint)1));
            Vector128<byte> abcdefg = Vector128_.ShiftRightBytesInVector(xabcdefg, 1);
            Vector128<byte> bcdefg = Vector128_.ShiftRightBytesInVector(xabcdefg, 2);
            Store4Rows(ref dst, Average3(xabcdefg, abcdefg, bcdefg).AsUInt32().ToScalar());
            return;
        }

        uint row = Avg3(Unsafe.Subtract(ref top, (nuint)1), top, Unsafe.Add(ref top, (nuint)1))
            | ((uint)Avg3(top, Unsafe.Add(ref top, (nuint)1), Unsafe.Add(ref top, (nuint)2)) << 8)
            | ((uint)Avg3(Unsafe.Add(ref top, (nuint)1), Unsafe.Add(ref top, (nuint)2), Unsafe.Add(ref top, (nuint)3)) << 16)
            | ((uint)Avg3(Unsafe.Add(ref top, (nuint)2), Unsafe.Add(ref top, (nuint)3), Unsafe.Add(ref top, (nuint)4)) << 24);
        Store4Rows(ref dst, BitConverter.IsLittleEndian ? row : BinaryPrimitives.ReverseEndianness(row));
    }

    /// <summary>
    /// Predicts a 4x4 luma block with the horizontal mode: each row is its left sample, smoothed with Avg3.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void HE4(ref byte dst)
    {
        byte a = Unsafe.Subtract(ref dst, (nuint)(WebpConstants.Bps + 1));
        byte b = Left(ref dst, 0);
        byte c = Left(ref dst, 1);
        byte d = Left(ref dst, 2);
        byte e = Left(ref dst, 3);
        Unsafe.WriteUnaligned(ref dst, 0x01010101U * Avg3(a, b, c));
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, (nuint)WebpConstants.Bps), 0x01010101U * Avg3(b, c, d));
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, (nuint)(2 * WebpConstants.Bps)), 0x01010101U * Avg3(c, d, e));
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, (nuint)(3 * WebpConstants.Bps)), 0x01010101U * Avg3(d, e, e));
    }

    /// <summary>
    /// Predicts a 4x4 luma block with the down-right mode.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void RD4(ref byte dst)
    {
        byte i = Left(ref dst, 0);
        byte j = Left(ref dst, 1);
        byte k = Left(ref dst, 2);
        byte l = Left(ref dst, 3);
        ref byte top = ref Unsafe.Subtract(ref dst, (nuint)WebpConstants.Bps);
        if (Vector128.IsHardwareAccelerated)
        {
            // Lanes 0 to 8 are the samples L, K, J, I, X, A, B, C, D: the left column from the bottom, then the top-left and the top row. Lane k of the
            // result is Avg3 of lanes k, k + 1 and k + 2. The rows from the bottom up start at lanes 0, 1, 2 and 3.
            Vector128<byte> lkji = Vector128.CreateScalar((uint)(l | (k << 8) | (j << 16) | (i << 24))).AsByte();
            Vector128<byte> lkjixabcd = lkji | Vector128_.ShiftLeftBytesInVector(Load8(ref Unsafe.Subtract(ref top, (nuint)1)), 4);
            Vector128<byte> kjixabcd = Vector128_.ShiftRightBytesInVector(lkjixabcd, 1);
            Vector128<byte> jixabcd = Vector128_.ShiftRightBytesInVector(lkjixabcd, 2);
            Vector128<byte> rows = Average3(jixabcd, kjixabcd, lkjixabcd);
            StoreRow(ref dst, 3, rows);
            StoreRow(ref dst, 2, Vector128_.ShiftRightBytesInVector(rows, 1));
            StoreRow(ref dst, 1, Vector128_.ShiftRightBytesInVector(rows, 2));
            StoreRow(ref dst, 0, Vector128_.ShiftRightBytesInVector(rows, 3));
            return;
        }

        byte x = Unsafe.Subtract(ref top, (nuint)1);
        byte a = top;
        byte b = Unsafe.Add(ref top, (nuint)1);
        byte c = Unsafe.Add(ref top, (nuint)2);
        byte d = Unsafe.Add(ref top, (nuint)3);
        Dst(ref dst, 0, 3, Avg3(j, k, l));
        byte ijk = Avg3(i, j, k);
        Dst(ref dst, 1, 3, ijk);
        Dst(ref dst, 0, 2, ijk);
        byte xij = Avg3(x, i, j);
        Dst(ref dst, 2, 3, xij);
        Dst(ref dst, 1, 2, xij);
        Dst(ref dst, 0, 1, xij);
        byte axi = Avg3(a, x, i);
        Dst(ref dst, 3, 3, axi);
        Dst(ref dst, 2, 2, axi);
        Dst(ref dst, 1, 1, axi);
        Dst(ref dst, 0, 0, axi);
        byte bax = Avg3(b, a, x);
        Dst(ref dst, 3, 2, bax);
        Dst(ref dst, 2, 1, bax);
        Dst(ref dst, 1, 0, bax);
        byte cba = Avg3(c, b, a);
        Dst(ref dst, 3, 1, cba);
        Dst(ref dst, 2, 0, cba);
        Dst(ref dst, 3, 0, Avg3(d, c, b));
    }

    /// <summary>
    /// Predicts a 4x4 luma block with the vertical-right mode.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void VR4(ref byte dst)
    {
        byte i = Left(ref dst, 0);
        byte j = Left(ref dst, 1);
        byte k = Left(ref dst, 2);
        ref byte top = ref Unsafe.Subtract(ref dst, (nuint)WebpConstants.Bps);
        byte x = Unsafe.Subtract(ref top, (nuint)1);
        if (Vector128.IsHardwareAccelerated)
        {
            // Lanes 0 to 7 are the samples X, A, B, C, D, E, F, G. Row 0 is Avg2 of the adjacent pairs, and row 1 is Avg3 of the triples that start at I.
            // Rows 2 and 3 are rows 0 and 1, one sample to the right. Their first samples come from the left column.
            Vector128<byte> xabcd = Load8(ref Unsafe.Subtract(ref top, (nuint)1));
            Vector128<byte> abcd = Vector128_.ShiftRightBytesInVector(xabcd, 1);
            Vector128<byte> ixabcd = Vector128_.ShiftLeftBytesInVector(xabcd, 1).AsUInt16().WithElement(0, (ushort)(i | (x << 8))).AsByte();
            Vector128<byte> row0 = Vector128_.Average(xabcd, abcd);
            Vector128<byte> row1 = Average3(ixabcd, xabcd, abcd);
            StoreRow(ref dst, 0, row0);
            StoreRow(ref dst, 1, row1);
            StoreRow(ref dst, 2, Vector128_.ShiftLeftBytesInVector(row0, 1));
            StoreRow(ref dst, 3, Vector128_.ShiftLeftBytesInVector(row1, 1));
            Dst(ref dst, 0, 2, Avg3(j, i, x));
            Dst(ref dst, 0, 3, Avg3(k, j, i));
            return;
        }

        byte a = top;
        byte b = Unsafe.Add(ref top, (nuint)1);
        byte c = Unsafe.Add(ref top, (nuint)2);
        byte d = Unsafe.Add(ref top, (nuint)3);
        byte xa = Avg2(x, a);
        Dst(ref dst, 0, 0, xa);
        Dst(ref dst, 1, 2, xa);
        byte ab = Avg2(a, b);
        Dst(ref dst, 1, 0, ab);
        Dst(ref dst, 2, 2, ab);
        byte bc = Avg2(b, c);
        Dst(ref dst, 2, 0, bc);
        Dst(ref dst, 3, 2, bc);
        Dst(ref dst, 3, 0, Avg2(c, d));
        Dst(ref dst, 0, 3, Avg3(k, j, i));
        Dst(ref dst, 0, 2, Avg3(j, i, x));
        byte ixa = Avg3(i, x, a);
        Dst(ref dst, 0, 1, ixa);
        Dst(ref dst, 1, 3, ixa);
        byte xab = Avg3(x, a, b);
        Dst(ref dst, 1, 1, xab);
        Dst(ref dst, 2, 3, xab);
        byte abc = Avg3(a, b, c);
        Dst(ref dst, 2, 1, abc);
        Dst(ref dst, 3, 3, abc);
        Dst(ref dst, 3, 1, Avg3(b, c, d));
    }

    /// <summary>
    /// Predicts a 4x4 luma block with the down-left mode.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void LD4(ref byte dst)
    {
        ref byte top = ref Unsafe.Subtract(ref dst, (nuint)WebpConstants.Bps);
        if (Vector128.IsHardwareAccelerated)
        {
            // Lanes 0 to 7 are the samples A to H. Lane k of the result is Avg3 of lanes k, k + 1 and k + 2, and the last triple repeats H. Row y starts
            // at lane y.
            Vector128<byte> abcdefgh = Load8(ref top);
            Vector128<byte> bcdefgh = Vector128_.ShiftRightBytesInVector(abcdefgh, 1);
            Vector128<byte> cdefghh = Vector128_.ShiftRightBytesInVector(abcdefgh, 2).AsUInt16().WithElement(3, Unsafe.Add(ref top, (nuint)7)).AsByte();
            Vector128<byte> rows = Average3(abcdefgh, bcdefgh, cdefghh);
            StoreRow(ref dst, 0, rows);
            StoreRow(ref dst, 1, Vector128_.ShiftRightBytesInVector(rows, 1));
            StoreRow(ref dst, 2, Vector128_.ShiftRightBytesInVector(rows, 2));
            StoreRow(ref dst, 3, Vector128_.ShiftRightBytesInVector(rows, 3));
            return;
        }

        byte a = top;
        byte b = Unsafe.Add(ref top, (nuint)1);
        byte c = Unsafe.Add(ref top, (nuint)2);
        byte d = Unsafe.Add(ref top, (nuint)3);
        byte e = Unsafe.Add(ref top, (nuint)4);
        byte f = Unsafe.Add(ref top, (nuint)5);
        byte g = Unsafe.Add(ref top, (nuint)6);
        byte h = Unsafe.Add(ref top, (nuint)7);
        Dst(ref dst, 0, 0, Avg3(a, b, c));
        byte bcd = Avg3(b, c, d);
        Dst(ref dst, 1, 0, bcd);
        Dst(ref dst, 0, 1, bcd);
        byte cde = Avg3(c, d, e);
        Dst(ref dst, 2, 0, cde);
        Dst(ref dst, 1, 1, cde);
        Dst(ref dst, 0, 2, cde);
        byte def = Avg3(d, e, f);
        Dst(ref dst, 3, 0, def);
        Dst(ref dst, 2, 1, def);
        Dst(ref dst, 1, 2, def);
        Dst(ref dst, 0, 3, def);
        byte efg = Avg3(e, f, g);
        Dst(ref dst, 3, 1, efg);
        Dst(ref dst, 2, 2, efg);
        Dst(ref dst, 1, 3, efg);
        byte fgh = Avg3(f, g, h);
        Dst(ref dst, 3, 2, fgh);
        Dst(ref dst, 2, 3, fgh);
        Dst(ref dst, 3, 3, Avg3(g, h, h));
    }

    /// <summary>
    /// Predicts a 4x4 luma block with the vertical-left mode.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void VL4(ref byte dst)
    {
        ref byte top = ref Unsafe.Subtract(ref dst, (nuint)WebpConstants.Bps);
        if (Vector128.IsHardwareAccelerated)
        {
            // Lanes 0 to 7 are the samples A to H. Rows 0 and 2 are Avg2 of the adjacent pairs, and rows 1 and 3 are Avg3 of the triples. Rows 2 and 3
            // start one sample later. Their last samples come from the triples that start at E and F.
            Vector128<byte> abcdefgh = Load8(ref top);
            Vector128<byte> bcdefgh = Vector128_.ShiftRightBytesInVector(abcdefgh, 1);
            Vector128<byte> cdefgh = Vector128_.ShiftRightBytesInVector(abcdefgh, 2);
            Vector128<byte> pairs = Vector128_.Average(abcdefgh, bcdefgh);
            Vector128<byte> triples = Average3(abcdefgh, bcdefgh, cdefgh);
            StoreRow(ref dst, 0, pairs);
            StoreRow(ref dst, 1, triples);
            StoreRow(ref dst, 2, Vector128_.ShiftRightBytesInVector(pairs, 1));
            StoreRow(ref dst, 3, Vector128_.ShiftRightBytesInVector(triples, 1));
            Dst(ref dst, 3, 2, triples.GetElement(4));
            Dst(ref dst, 3, 3, triples.GetElement(5));
            return;
        }

        byte a = top;
        byte b = Unsafe.Add(ref top, (nuint)1);
        byte c = Unsafe.Add(ref top, (nuint)2);
        byte d = Unsafe.Add(ref top, (nuint)3);
        byte e = Unsafe.Add(ref top, (nuint)4);
        byte f = Unsafe.Add(ref top, (nuint)5);
        byte g = Unsafe.Add(ref top, (nuint)6);
        byte h = Unsafe.Add(ref top, (nuint)7);
        Dst(ref dst, 0, 0, Avg2(a, b));
        byte bc = Avg2(b, c);
        Dst(ref dst, 1, 0, bc);
        Dst(ref dst, 0, 2, bc);
        byte cd = Avg2(c, d);
        Dst(ref dst, 2, 0, cd);
        Dst(ref dst, 1, 2, cd);
        byte de = Avg2(d, e);
        Dst(ref dst, 3, 0, de);
        Dst(ref dst, 2, 2, de);
        Dst(ref dst, 0, 1, Avg3(a, b, c));
        byte bcd = Avg3(b, c, d);
        Dst(ref dst, 1, 1, bcd);
        Dst(ref dst, 0, 3, bcd);
        byte cde = Avg3(c, d, e);
        Dst(ref dst, 2, 1, cde);
        Dst(ref dst, 1, 3, cde);
        byte def = Avg3(d, e, f);
        Dst(ref dst, 3, 1, def);
        Dst(ref dst, 2, 3, def);
        Dst(ref dst, 3, 2, Avg3(e, f, g));
        Dst(ref dst, 3, 3, Avg3(f, g, h));
    }

    /// <summary>
    /// Predicts a 4x4 luma block with the horizontal-down mode.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void HD4(ref byte dst)
    {
        ref byte top = ref Unsafe.Subtract(ref dst, (nuint)WebpConstants.Bps);
        byte i = Left(ref dst, 0);
        byte j = Left(ref dst, 1);
        byte k = Left(ref dst, 2);
        byte l = Left(ref dst, 3);
        if (Vector128.IsHardwareAccelerated)
        {
            // Lanes 0 to 7 are the samples L, K, J, I, X, A, B, C: the left column from the bottom, then the top-left and the top row. Lane k of
            // pairs is Avg2 of lanes k and k + 1, and lane k of triples is Avg3 of lanes k, k + 1 and k + 2. Avg2 and Avg3 do not change when the
            // order of their outer samples changes, so row 3 is pairs[0], triples[0], pairs[1], triples[1]. Each row above starts one pair later.
            // The interleave puts pair k in byte 2k and triple k in byte 2k + 1. Row 0 needs triples 4 and 5 in bytes 8 and 9, so the 16-bit lane 4
            // gets 16-bit lane 2 of triples.
            Vector128<byte> lkji = Vector128.CreateScalar((uint)(l | (k << 8) | (j << 16) | (i << 24))).AsByte();
            Vector128<byte> lkjixabc = lkji | Vector128_.ShiftLeftBytesInVector(Load8(ref Unsafe.Subtract(ref top, (nuint)1)), 4);
            Vector128<byte> kjixabc = Vector128_.ShiftRightBytesInVector(lkjixabc, 1);
            Vector128<byte> jixabc = Vector128_.ShiftRightBytesInVector(lkjixabc, 2);
            Vector128<byte> pairs = Vector128_.Average(lkjixabc, kjixabc);
            Vector128<byte> triples = Average3(lkjixabc, kjixabc, jixabc);
            Vector128<byte> rows = Vector128_.UnpackLow(pairs, triples).AsUInt16().WithElement(4, triples.AsUInt16().GetElement(2)).AsByte();
            StoreRow(ref dst, 3, rows);
            StoreRow(ref dst, 2, Vector128_.ShiftRightBytesInVector(rows, 2));
            StoreRow(ref dst, 1, Vector128_.ShiftRightBytesInVector(rows, 4));
            StoreRow(ref dst, 0, Vector128_.ShiftRightBytesInVector(rows, 6));
            return;
        }

        byte x = Unsafe.Subtract(ref top, (nuint)1);
        byte a = top;
        byte b = Unsafe.Add(ref top, (nuint)1);
        byte c = Unsafe.Add(ref top, (nuint)2);

        byte ix = Avg2(i, x);
        Dst(ref dst, 0, 0, ix);
        Dst(ref dst, 2, 1, ix);
        byte ji = Avg2(j, i);
        Dst(ref dst, 0, 1, ji);
        Dst(ref dst, 2, 2, ji);
        byte kj = Avg2(k, j);
        Dst(ref dst, 0, 2, kj);
        Dst(ref dst, 2, 3, kj);
        Dst(ref dst, 0, 3, Avg2(l, k));
        Dst(ref dst, 3, 0, Avg3(a, b, c));
        Dst(ref dst, 2, 0, Avg3(x, a, b));
        byte ixa = Avg3(i, x, a);
        Dst(ref dst, 1, 0, ixa);
        Dst(ref dst, 3, 1, ixa);
        byte jix = Avg3(j, i, x);
        Dst(ref dst, 1, 1, jix);
        Dst(ref dst, 3, 2, jix);
        byte kji = Avg3(k, j, i);
        Dst(ref dst, 1, 2, kji);
        Dst(ref dst, 3, 3, kji);
        Dst(ref dst, 1, 3, Avg3(l, k, j));
    }

    /// <summary>
    /// Predicts a 4x4 luma block with the horizontal-up mode.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    public static void HU4(ref byte dst)
    {
        byte i = Left(ref dst, 0);
        byte j = Left(ref dst, 1);
        byte k = Left(ref dst, 2);
        byte l = Left(ref dst, 3);
        if (Vector128.IsHardwareAccelerated)
        {
            // Lanes 0 to 7 are the samples I, J, K, L, L, L, L, L: the left column from the top, then L repeated. Lane k of pairs is Avg2 of lanes k
            // and k + 1, and lane k of triples is Avg3 of lanes k, k + 1 and k + 2. Lanes 3 and 4 of both are L. The interleave puts pair k in byte 2k
            // and triple k in byte 2k + 1, so row y is bytes 2y to 2y + 3. Row 3 is bytes 6 to 9, which are all L.
            ulong ijkl = (uint)(i | (j << 8) | (k << 16) | (l << 24)) | ((0x01010101UL * l) << 32);
            Vector128<byte> ijklllll = Vector128.CreateScalar(ijkl).AsByte();
            Vector128<byte> jklllll = Vector128_.ShiftRightBytesInVector(ijklllll, 1);
            Vector128<byte> klllll = Vector128_.ShiftRightBytesInVector(ijklllll, 2);
            Vector128<byte> pairs = Vector128_.Average(ijklllll, jklllll);
            Vector128<byte> triples = Average3(ijklllll, jklllll, klllll);
            Vector128<byte> rows = Vector128_.UnpackLow(pairs, triples);
            StoreRow(ref dst, 0, rows);
            StoreRow(ref dst, 1, Vector128_.ShiftRightBytesInVector(rows, 2));
            StoreRow(ref dst, 2, Vector128_.ShiftRightBytesInVector(rows, 4));
            StoreRow(ref dst, 3, Vector128_.ShiftRightBytesInVector(rows, 6));
            return;
        }

        Dst(ref dst, 0, 0, Avg2(i, j));
        byte jk = Avg2(j, k);
        Dst(ref dst, 2, 0, jk);
        Dst(ref dst, 0, 1, jk);
        byte kl = Avg2(k, l);
        Dst(ref dst, 2, 1, kl);
        Dst(ref dst, 0, 2, kl);
        Dst(ref dst, 1, 0, Avg3(i, j, k));
        byte jkl = Avg3(j, k, l);
        Dst(ref dst, 3, 0, jkl);
        Dst(ref dst, 1, 1, jkl);
        byte kll = Avg3(k, l, l);
        Dst(ref dst, 3, 1, kll);
        Dst(ref dst, 1, 2, kll);
        Dst(ref dst, 3, 2, l);
        Dst(ref dst, 2, 2, l);
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, (nuint)(3 * WebpConstants.Bps)), 0x01010101U * l);
    }

    /// <summary>
    /// Paragraph 14.3: Implementation of the Walsh-Hadamard transform inversion.
    /// </summary>
    /// <param name="input">The 16 Walsh-Hadamard coefficients of the luma DC values, in row-major order.</param>
    /// <param name="output">Receives the DC coefficient of each of the 16 luma blocks. Block n starts at index 16 * n.</param>
    /// <param name="scratch">The scratch buffer with at least 16 entries.</param>
    public static void TransformWht(ReadOnlySpan<short> input, Span<short> output, Span<int> scratch)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            // Lane layout: vector r holds input row r, coefficients 4r to 4r + 3, in 32-bit lanes. The first pass combines the rows lane by lane, so
            // each lane is one column, as in the scalar loop. The transpose then gives vector j with element j of each first-pass row, so the second
            // pass combines the vectors lane by lane too, with lane i for row i. The 32-bit lanes hold the same values as the scalar ints.
            ref short inputRef = ref MemoryMarshal.GetReference(input);
            Vector128<int> r0 = Vector128.WidenLower(Vector128.CreateScalarUnsafe(ReadCoefficientRow(ref inputRef, 0)).AsInt16());
            Vector128<int> r1 = Vector128.WidenLower(Vector128.CreateScalarUnsafe(ReadCoefficientRow(ref inputRef, 4)).AsInt16());
            Vector128<int> r2 = Vector128.WidenLower(Vector128.CreateScalarUnsafe(ReadCoefficientRow(ref inputRef, 8)).AsInt16());
            Vector128<int> r3 = Vector128.WidenLower(Vector128.CreateScalarUnsafe(ReadCoefficientRow(ref inputRef, 12)).AsInt16());

            Vector128<int> a0 = r0 + r3;
            Vector128<int> a1 = r1 + r2;
            Vector128<int> a2 = r1 - r2;
            Vector128<int> a3 = r0 - r3;
            Vector128<int> t0 = a0 + a1;
            Vector128<int> t1 = a3 + a2;
            Vector128<int> t2 = a0 - a1;
            Vector128<int> t3 = a3 - a2;
            SimdUtils.Transpose(ref t0, ref t1, ref t2, ref t3);

            Vector128<int> dc = t0 + Vector128.Create(3);
            a0 = dc + t3;
            a1 = t1 + t2;
            a2 = t1 - t2;
            a3 = dc - t3;
            Vector128<int> o0 = Vector128.ShiftRightArithmetic(a0 + a1, 3);
            Vector128<int> o1 = Vector128.ShiftRightArithmetic(a3 + a2, 3);
            Vector128<int> o2 = Vector128.ShiftRightArithmetic(a0 - a1, 3);
            Vector128<int> o3 = Vector128.ShiftRightArithmetic(a3 - a2, 3);

            // Lane i gives the DC values of the blocks 4i to 4i + 3. Block n starts at index 16 * n, so the stores scatter.
            for (int i = 0; i < 4; i++)
            {
                int offset = 64 * i;
                output[offset] = (short)o0.GetElement(i);
                output[offset + 16] = (short)o1.GetElement(i);
                output[offset + 32] = (short)o2.GetElement(i);
                output[offset + 48] = (short)o3.GetElement(i);
            }

            return;
        }

        // The first pass writes all 16 entries of tmp before the second pass reads them, so no clear is necessary.
        Span<int> tmp = scratch[..16];
        for (int i = 0; i < 4; i++)
        {
            int iPlus4 = 4 + i;
            int iPlus8 = 8 + i;
            int iPlus12 = 12 + i;
            int a0 = input[i] + input[iPlus12];
            int a1 = input[iPlus4] + input[iPlus8];
            int a2 = input[iPlus4] - input[iPlus8];
            int a3 = input[i] - input[iPlus12];
            tmp[i] = a0 + a1;
            tmp[iPlus8] = a0 - a1;
            tmp[iPlus4] = a3 + a2;
            tmp[iPlus12] = a3 - a2;
        }

        int outputOffset = 0;
        for (int i = 0; i < 4; i++)
        {
            int imul4 = i * 4;
            int dc = tmp[0 + imul4] + 3;
            int a0 = dc + tmp[3 + imul4];
            int a1 = tmp[1 + imul4] + tmp[2 + imul4];
            int a2 = tmp[1 + imul4] - tmp[2 + imul4];
            int a3 = dc - tmp[3 + imul4];
            output[outputOffset + 0] = (short)((a0 + a1) >> 3);
            output[outputOffset + 16] = (short)((a3 + a2) >> 3);
            output[outputOffset + 32] = (short)((a0 - a1) >> 3);
            output[outputOffset + 48] = (short)((a3 - a2) >> 3);
            outputOffset += 64;
        }
    }

    /// <summary>
    /// Returns the weighted sum of the absolute values of the Hadamard transform coefficients of one 4x4 block.
    /// </summary>
    /// <param name="input">The first sample of the block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="w">The first of the 16 weights: a row-major symmetric 4x4 matrix.</param>
    /// <param name="scratch">The first of the 16 scratch integers.</param>
    /// <returns>The weighted sum.</returns>
    public static int TTransform(ref byte input, ref ushort w, ref int scratch)
    {
        int sum = 0;

        // The horizontal pass writes all 16 entries of tmp before the vertical pass reads them, so no clear is necessary.
        ref int tmp = ref scratch;

        // horizontal pass.
        nuint inputOffset = 0;
        for (nuint i = 0; i < 4; i++)
        {
            int i0 = Unsafe.Add(ref input, inputOffset);
            int i1 = Unsafe.Add(ref input, inputOffset + 1);
            int i2 = Unsafe.Add(ref input, inputOffset + 2);
            int i3 = Unsafe.Add(ref input, inputOffset + 3);
            int a0 = i0 + i2;
            int a1 = i1 + i3;
            int a2 = i1 - i3;
            int a3 = i0 - i2;
            Unsafe.Add(ref tmp, 0 + (i * 4)) = a0 + a1;
            Unsafe.Add(ref tmp, 1 + (i * 4)) = a3 + a2;
            Unsafe.Add(ref tmp, 2 + (i * 4)) = a3 - a2;
            Unsafe.Add(ref tmp, 3 + (i * 4)) = a0 - a1;

            inputOffset += WebpConstants.Bps;
        }

        // vertical pass
        for (nuint i = 0; i < 4; i++)
        {
            int t0 = Unsafe.Add(ref tmp, i);
            int t4 = Unsafe.Add(ref tmp, 4 + i);
            int t8 = Unsafe.Add(ref tmp, 8 + i);
            int t12 = Unsafe.Add(ref tmp, 12 + i);
            int a0 = t0 + t8;
            int a1 = t4 + t12;
            int a2 = t4 - t12;
            int a3 = t0 - t8;
            int b0 = a0 + a1;
            int b1 = a3 + a2;
            int b2 = a3 - a2;
            int b3 = a0 - a1;

            sum += Unsafe.Add(ref w, i) * Math.Abs(b0);
            sum += Unsafe.Add(ref w, 4 + i) * Math.Abs(b1);
            sum += Unsafe.Add(ref w, 8 + i) * Math.Abs(b2);
            sum += Unsafe.Add(ref w, 12 + i) * Math.Abs(b3);
        }

        return sum;
    }

    /// <summary>
    /// Writes the weighted Hadamard sums of the 16 4x4 blocks of a 16x16 block, as <see cref="TTransform(ref byte, ref ushort, ref int)"/> returns them.
    /// </summary>
    /// <param name="input">The first sample of the 16x16 block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="w">The first of the 16 weights: a row-major symmetric 4x4 matrix.</param>
    /// <param name="sums">The first of the 16 sums, in raster order of the 4x4 blocks.</param>
    /// <param name="scratch">The first of the 16 scratch integers of the scalar path.</param>
    public static void TTransformSums16X16(ref byte input, ref ushort w, ref int sums, ref int scratch)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            for (nuint y = 0; y < 4; y++)
            {
                TTransformSums4(ref Unsafe.Add(ref input, y * 4 * WebpConstants.Bps), ref w).StoreUnsafe(ref sums, y * 4);
            }

            return;
        }

        for (nuint y = 0; y < 4; y++)
        {
            for (nuint x = 0; x < 4; x++)
            {
                Unsafe.Add(ref sums, (y * 4) + x) = TTransform(ref Unsafe.Add(ref input, (y * 4 * WebpConstants.Bps) + (x * 4)), ref w, ref scratch);
            }
        }
    }

    /// <summary>
    /// Returns the weighted Hadamard sums of two horizontally adjacent 4x4 blocks, as <see cref="TTransform(ref byte, ref ushort, ref int)"/> returns them.
    /// </summary>
    /// <param name="input">
    /// The first sample of the two blocks. Each row has the 4 samples of the first block, then the 4 samples of the second block.
    /// The rows have a stride of <see cref="WebpConstants.Bps"/>.
    /// </param>
    /// <param name="w">The first of the 16 weights: a row-major symmetric 4x4 matrix.</param>
    /// <param name="scratch">The first of the 16 scratch integers of the scalar path.</param>
    /// <param name="sum0">The sum of the first block.</param>
    /// <param name="sum1">The sum of the second block.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void TTransformSums2(ref byte input, ref ushort w, ref int scratch, out int sum0, out int sum1)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            // Each row fills eight 16-bit lanes: the first block in lanes 0 to 3, the second block in lanes 4 to 7.
            TTransform(
                Vector128.WidenLower(Vp8Encoding.AdjacentSourceOperator.Load(ref input)).AsInt16(),
                Vector128.WidenLower(Vp8Encoding.AdjacentSourceOperator.Load(ref Unsafe.Add(ref input, (nuint)WebpConstants.Bps))).AsInt16(),
                Vector128.WidenLower(Vp8Encoding.AdjacentSourceOperator.Load(ref Unsafe.Add(ref input, (nuint)(WebpConstants.Bps * 2)))).AsInt16(),
                Vector128.WidenLower(Vp8Encoding.AdjacentSourceOperator.Load(ref Unsafe.Add(ref input, (nuint)(WebpConstants.Bps * 3)))).AsInt16(),
                Vector128.LoadUnsafe(ref w).AsInt16(),
                Vector128.LoadUnsafe(ref w, 8).AsInt16(),
                out Vector128<int> sumA,
                out Vector128<int> sumB);

            // t = [a0 + a2, b0 + b2, a1 + a3, b1 + b3]. Adding the swapped 64-bit halves gives the two sums in lanes 0 and 1.
            Vector128<int> t = Vector128_.UnpackLow(sumA, sumB) + Vector128_.UnpackHigh(sumA, sumB);
            t += Vector128_.ShuffleNative(t, SimdUtils.Shuffle.MMShuffle1032);
            sum0 = t.ToScalar();
            sum1 = t.GetElement(1);
            return;
        }

        sum0 = TTransform(ref input, ref w, ref scratch);
        sum1 = TTransform(ref Unsafe.Add(ref input, (nuint)4), ref w, ref scratch);
    }

    /// <summary>
    /// Returns the weighted Hadamard sums of four horizontally adjacent 4x4 blocks, as <see cref="TTransform(ref byte, ref ushort, ref int)"/> returns them.
    /// The caller checks <see cref="Vector128.IsHardwareAccelerated"/>.
    /// </summary>
    /// <param name="input">The first sample of the 4 blocks: 4 rows of 16 samples with a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="w">The first of the 16 weights: a row-major symmetric 4x4 matrix.</param>
    /// <returns>The sum of block k in lane k.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static Vector128<int> TTransformSums4(ref byte input, ref ushort w)
    {
        Vector128<short> w0 = Vector128.LoadUnsafe(ref w).AsInt16();
        Vector128<short> w8 = Vector128.LoadUnsafe(ref w, 8).AsInt16();
        Vector128<long> t01;
        Vector128<long> t23;
        if (Vector256.IsHardwareAccelerated)
        {
            // Each row of 16 samples fills sixteen 16-bit lanes: the 128-bit lane 0 holds blocks 0 and 1,
            // the 128-bit lane 1 holds blocks 2 and 3.
            TTransform(
                Vector256.WidenLower(Vector128.LoadUnsafe(ref input).ToVector256Unsafe()).AsInt16(),
                Vector256.WidenLower(Vector128.LoadUnsafe(ref input, WebpConstants.Bps).ToVector256Unsafe()).AsInt16(),
                Vector256.WidenLower(Vector128.LoadUnsafe(ref input, WebpConstants.Bps * 2).ToVector256Unsafe()).AsInt16(),
                Vector256.WidenLower(Vector128.LoadUnsafe(ref input, WebpConstants.Bps * 3).ToVector256Unsafe()).AsInt16(),
                Vector256.Create(w0, w0),
                Vector256.Create(w8, w8),
                out Vector256<int> sumEven,
                out Vector256<int> sumOdd);

            // Each 128-bit lane of t is [p0 + p2, q0 + q2, p1 + p3, q1 + q3] for the partial sums p of the even block
            // and q of the odd block of that lane.
            Vector256<int> t = Vector256_.UnpackLow(sumEven, sumOdd) + Vector256_.UnpackHigh(sumEven, sumOdd);
            t01 = t.GetLower().AsInt64();
            t23 = t.GetUpper().AsInt64();
        }
        else
        {
            // Each row of 16 samples is widened to two vectors: blocks 0 and 1, then blocks 2 and 3.
            Vector128<byte> row0 = Vector128.LoadUnsafe(ref input);
            Vector128<byte> row1 = Vector128.LoadUnsafe(ref input, WebpConstants.Bps);
            Vector128<byte> row2 = Vector128.LoadUnsafe(ref input, WebpConstants.Bps * 2);
            Vector128<byte> row3 = Vector128.LoadUnsafe(ref input, WebpConstants.Bps * 3);
            TTransform(
                Vector128.WidenLower(row0).AsInt16(),
                Vector128.WidenLower(row1).AsInt16(),
                Vector128.WidenLower(row2).AsInt16(),
                Vector128.WidenLower(row3).AsInt16(),
                w0,
                w8,
                out Vector128<int> sum0,
                out Vector128<int> sum1);

            TTransform(
                Vector128.WidenUpper(row0).AsInt16(),
                Vector128.WidenUpper(row1).AsInt16(),
                Vector128.WidenUpper(row2).AsInt16(),
                Vector128.WidenUpper(row3).AsInt16(),
                w0,
                w8,
                out Vector128<int> sum2,
                out Vector128<int> sum3);

            // [p0 + p2, q0 + q2, p1 + p3, q1 + q3] for the partial sums p of the even block and q of the odd block.
            t01 = (Vector128_.UnpackLow(sum0, sum1) + Vector128_.UnpackHigh(sum0, sum1)).AsInt64();
            t23 = (Vector128_.UnpackLow(sum2, sum3) + Vector128_.UnpackHigh(sum2, sum3)).AsInt64();
        }

        // The low 64 bits of both hold the first half sums of the four blocks in order, the high 64 bits the second half sums.
        return Vector128_.UnpackLow(t01, t23).AsInt32() + Vector128_.UnpackHigh(t01, t23).AsInt32();
    }

    /// <summary>
    /// Computes the weighted Hadamard transform sums of two 4x4 blocks at once.
    /// </summary>
    /// <remarks>
    /// The vertical pass comes first, then the horizontal pass. This avoids a transpose. The order of the passes does not
    /// change the result, because the weight matrix is symmetric. All values fit 16-bit lanes: a sum of 16 samples is at
    /// most 4080.
    /// </remarks>
    /// <param name="tmp0">Row 0: 16-bit lanes 0 to 3 hold block a, lanes 4 to 7 block b.</param>
    /// <param name="tmp1">Row 1.</param>
    /// <param name="tmp2">Row 2.</param>
    /// <param name="tmp3">Row 3.</param>
    /// <param name="w0">The weights 0 to 7.</param>
    /// <param name="w8">The weights 8 to 15.</param>
    /// <param name="sumA">Four partial sums of block a. Their total is the weighted sum of block a.</param>
    /// <param name="sumB">Four partial sums of block b. Their total is the weighted sum of block b.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void TTransform(
        Vector128<short> tmp0,
        Vector128<short> tmp1,
        Vector128<short> tmp2,
        Vector128<short> tmp3,
        Vector128<short> w0,
        Vector128<short> w8,
        out Vector128<int> sumA,
        out Vector128<int> sumB)
    {
        // a00 a01 a02 a03   b00 b01 b02 b03
        // a10 a11 a12 a13   b10 b11 b12 b13
        // a20 a21 a22 a23   b20 b21 b22 b23
        // a30 a31 a32 a33   b30 b31 b32 b33
        // Vertical pass (two 4x4 at once).
        Vector128<short> a0 = tmp0 + tmp2;
        Vector128<short> a1 = tmp1 + tmp3;
        Vector128<short> a2 = tmp1 - tmp3;
        Vector128<short> a3 = tmp0 - tmp2;
        Vector128<short> b0 = a0 + a1;
        Vector128<short> b1 = a3 + a2;
        Vector128<short> b2 = a3 - a2;
        Vector128<short> b3 = a0 - a1;

        // Transpose the two 4x4.
        Vp8Transpose_2_4x4_16b(
            b0,
            b1,
            b2,
            b3,
            out Vector128<long> output0,
            out Vector128<long> output1,
            out Vector128<long> output2,
            out Vector128<long> output3);

        // a00 a10 a20 a30   b00 b10 b20 b30
        // a01 a11 a21 a31   b01 b11 b21 b31
        // a02 a12 a22 a32   b02 b12 b22 b32
        // a03 a13 a23 a33   b03 b13 b23 b33
        // Horizontal pass (two 4x4 at once).
        a0 = output0.AsInt16() + output2.AsInt16();
        a1 = output1.AsInt16() + output3.AsInt16();
        a2 = output1.AsInt16() - output3.AsInt16();
        a3 = output0.AsInt16() - output2.AsInt16();
        b0 = a0 + a1;
        b1 = a3 + a2;
        b2 = a3 - a2;
        b3 = a0 - a1;

        // Separate the transforms of a and b.
        Vector128<long> ab0 = Vector128_.UnpackLow(b0.AsInt64(), b1.AsInt64());
        Vector128<long> ab2 = Vector128_.UnpackLow(b2.AsInt64(), b3.AsInt64());
        Vector128<long> bb0 = Vector128_.UnpackHigh(b0.AsInt64(), b1.AsInt64());
        Vector128<long> bb2 = Vector128_.UnpackHigh(b2.AsInt64(), b3.AsInt64());

        // Weighted sums of the absolute values.
        sumA = Vector128_.MultiplyAddAdjacent(Vector128.Abs(ab0.AsInt16()), w0) + Vector128_.MultiplyAddAdjacent(Vector128.Abs(ab2.AsInt16()), w8);
        sumB = Vector128_.MultiplyAddAdjacent(Vector128.Abs(bb0.AsInt16()), w0) + Vector128_.MultiplyAddAdjacent(Vector128.Abs(bb2.AsInt16()), w8);
    }

    /// <summary>
    /// Computes the weighted Hadamard transform sums of four 4x4 blocks at once.
    /// </summary>
    /// <remarks>
    /// Each 128-bit lane holds two blocks in the layout of the 128-bit form of <c>TTransform</c>. Each operation keeps the values
    /// in their 128-bit lane, so each lane gives the same results as one run of the 128-bit form.
    /// </remarks>
    /// <param name="tmp0">Row 0: blocks 0 and 1 in the 128-bit lane 0, blocks 2 and 3 in lane 1.</param>
    /// <param name="tmp1">Row 1.</param>
    /// <param name="tmp2">Row 2.</param>
    /// <param name="tmp3">Row 3.</param>
    /// <param name="w0">The weights 0 to 7 in each 128-bit lane.</param>
    /// <param name="w8">The weights 8 to 15 in each 128-bit lane.</param>
    /// <param name="sumEven">The partial sums of block 0 in the 128-bit lane 0 and of block 2 in lane 1.</param>
    /// <param name="sumOdd">The partial sums of block 1 in the 128-bit lane 0 and of block 3 in lane 1.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void TTransform(
        Vector256<short> tmp0,
        Vector256<short> tmp1,
        Vector256<short> tmp2,
        Vector256<short> tmp3,
        Vector256<short> w0,
        Vector256<short> w8,
        out Vector256<int> sumEven,
        out Vector256<int> sumOdd)
    {
        // Vertical pass (four 4x4 at once).
        Vector256<short> a0 = tmp0 + tmp2;
        Vector256<short> a1 = tmp1 + tmp3;
        Vector256<short> a2 = tmp1 - tmp3;
        Vector256<short> a3 = tmp0 - tmp2;
        Vector256<short> b0 = a0 + a1;
        Vector256<short> b1 = a3 + a2;
        Vector256<short> b2 = a3 - a2;
        Vector256<short> b3 = a0 - a1;

        // Transpose the two 4x4 in each 128-bit lane, with the steps of Vp8Transpose_2_4x4_16bVector128.
        Vector256<short> transpose00 = Vector256_.UnpackLow(b0, b1);
        Vector256<short> transpose01 = Vector256_.UnpackLow(b2, b3);
        Vector256<short> transpose02 = Vector256_.UnpackHigh(b0, b1);
        Vector256<short> transpose03 = Vector256_.UnpackHigh(b2, b3);
        Vector256<int> transpose10 = Vector256_.UnpackLow(transpose00.AsInt32(), transpose01.AsInt32());
        Vector256<int> transpose11 = Vector256_.UnpackLow(transpose02.AsInt32(), transpose03.AsInt32());
        Vector256<int> transpose12 = Vector256_.UnpackHigh(transpose00.AsInt32(), transpose01.AsInt32());
        Vector256<int> transpose13 = Vector256_.UnpackHigh(transpose02.AsInt32(), transpose03.AsInt32());
        Vector256<short> output0 = Vector256_.UnpackLow(transpose10.AsInt64(), transpose11.AsInt64()).AsInt16();
        Vector256<short> output1 = Vector256_.UnpackHigh(transpose10.AsInt64(), transpose11.AsInt64()).AsInt16();
        Vector256<short> output2 = Vector256_.UnpackLow(transpose12.AsInt64(), transpose13.AsInt64()).AsInt16();
        Vector256<short> output3 = Vector256_.UnpackHigh(transpose12.AsInt64(), transpose13.AsInt64()).AsInt16();

        // Horizontal pass (four 4x4 at once).
        a0 = output0 + output2;
        a1 = output1 + output3;
        a2 = output1 - output3;
        a3 = output0 - output2;
        b0 = a0 + a1;
        b1 = a3 + a2;
        b2 = a3 - a2;
        b3 = a0 - a1;

        // Separate the even and the odd block of each 128-bit lane.
        Vector256<long> even0 = Vector256_.UnpackLow(b0.AsInt64(), b1.AsInt64());
        Vector256<long> even2 = Vector256_.UnpackLow(b2.AsInt64(), b3.AsInt64());
        Vector256<long> odd0 = Vector256_.UnpackHigh(b0.AsInt64(), b1.AsInt64());
        Vector256<long> odd2 = Vector256_.UnpackHigh(b2.AsInt64(), b3.AsInt64());

        // Weighted sums of the absolute values.
        sumEven = Vector256_.MultiplyAddAdjacent(Vector256.Abs(even0.AsInt16()), w0) + Vector256_.MultiplyAddAdjacent(Vector256.Abs(even2.AsInt16()), w8);
        sumOdd = Vector256_.MultiplyAddAdjacent(Vector256.Abs(odd0.AsInt16()), w0) + Vector256_.MultiplyAddAdjacent(Vector256.Abs(odd2.AsInt16()), w8);
    }

    /// <summary>
    /// Transposes two 4x4 matrices of 16-bit values. Lanes 0 to 3 of each vector hold the first matrix and lanes 4 to 7 the second matrix.
    /// </summary>
    /// <param name="b0">Row 0 of both matrices.</param>
    /// <param name="b1">Row 1 of both matrices.</param>
    /// <param name="b2">Row 2 of both matrices.</param>
    /// <param name="b3">Row 3 of both matrices.</param>
    /// <param name="output0">Column 0 of both matrices, in the same lane layout.</param>
    /// <param name="output1">Column 1 of both matrices, in the same lane layout.</param>
    /// <param name="output2">Column 2 of both matrices, in the same lane layout.</param>
    /// <param name="output3">Column 3 of both matrices, in the same lane layout.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void Vp8Transpose_2_4x4_16b(
        Vector128<short> b0,
        Vector128<short> b1,
        Vector128<short> b2,
        Vector128<short> b3,
        out Vector128<long> output0,
        out Vector128<long> output1,
        out Vector128<long> output2,
        out Vector128<long> output3)
    {
        // Transpose the two 4x4.
        // a00 a01 a02 a03   b00 b01 b02 b03
        // a10 a11 a12 a13   b10 b11 b12 b13
        // a20 a21 a22 a23   b20 b21 b22 b23
        // a30 a31 a32 a33   b30 b31 b32 b33
        Vector128<short> transpose00 = Vector128_.UnpackLow(b0, b1);
        Vector128<short> transpose01 = Vector128_.UnpackLow(b2, b3);
        Vector128<short> transpose02 = Vector128_.UnpackHigh(b0, b1);
        Vector128<short> transpose03 = Vector128_.UnpackHigh(b2, b3);

        // a00 a10 a01 a11   a02 a12 a03 a13
        // a20 a30 a21 a31   a22 a32 a23 a33
        // b00 b10 b01 b11   b02 b12 b03 b13
        // b20 b30 b21 b31   b22 b32 b23 b33
        Vector128<int> transpose10 = Vector128_.UnpackLow(transpose00.AsInt32(), transpose01.AsInt32());
        Vector128<int> transpose11 = Vector128_.UnpackLow(transpose02.AsInt32(), transpose03.AsInt32());
        Vector128<int> transpose12 = Vector128_.UnpackHigh(transpose00.AsInt32(), transpose01.AsInt32());
        Vector128<int> transpose13 = Vector128_.UnpackHigh(transpose02.AsInt32(), transpose03.AsInt32());

        // a00 a10 a20 a30 a01 a11 a21 a31
        // b00 b10 b20 b30 b01 b11 b21 b31
        // a02 a12 a22 a32 a03 a13 a23 a33
        // b02 b12 a22 b32 b03 b13 b23 b33
        output0 = Vector128_.UnpackLow(transpose10.AsInt64(), transpose11.AsInt64());
        output1 = Vector128_.UnpackHigh(transpose10.AsInt64(), transpose11.AsInt64());
        output2 = Vector128_.UnpackLow(transpose12.AsInt64(), transpose13.AsInt64());
        output3 = Vector128_.UnpackHigh(transpose12.AsInt64(), transpose13.AsInt64());

        // a00 a10 a20 a30   b00 b10 b20 b30
        // a01 a11 a21 a31   b01 b11 b21 b31
        // a02 a12 a22 a32   b02 b12 b22 b32
        // a03 a13 a23 a33   b03 b13 b23 b33
    }

    /// <summary>
    /// Transposes two 4x4 matrices of 16-bit values in each 128-bit lane. In each lane, 16-bit lanes 0 to 3 of each vector hold the first matrix and
    /// 16-bit lanes 4 to 7 the second matrix.
    /// </summary>
    /// <remarks>
    /// Each unpack stays inside its 128-bit lane, so each lane gets the transpose of the <see cref="Vector128{T}"/> overload. The two lanes do not mix.
    /// </remarks>
    /// <param name="b0">Row 0 of the matrices.</param>
    /// <param name="b1">Row 1 of the matrices.</param>
    /// <param name="b2">Row 2 of the matrices.</param>
    /// <param name="b3">Row 3 of the matrices.</param>
    /// <param name="output0">Column 0 of the matrices, in the same lane layout.</param>
    /// <param name="output1">Column 1 of the matrices, in the same lane layout.</param>
    /// <param name="output2">Column 2 of the matrices, in the same lane layout.</param>
    /// <param name="output3">Column 3 of the matrices, in the same lane layout.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void Vp8Transpose_2_4x4_16b(
        Vector256<short> b0,
        Vector256<short> b1,
        Vector256<short> b2,
        Vector256<short> b3,
        out Vector256<long> output0,
        out Vector256<long> output1,
        out Vector256<long> output2,
        out Vector256<long> output3)
    {
        Vector256<short> transpose00 = Vector256_.UnpackLow(b0, b1);
        Vector256<short> transpose01 = Vector256_.UnpackLow(b2, b3);
        Vector256<short> transpose02 = Vector256_.UnpackHigh(b0, b1);
        Vector256<short> transpose03 = Vector256_.UnpackHigh(b2, b3);

        Vector256<int> transpose10 = Vector256_.UnpackLow(transpose00.AsInt32(), transpose01.AsInt32());
        Vector256<int> transpose11 = Vector256_.UnpackLow(transpose02.AsInt32(), transpose03.AsInt32());
        Vector256<int> transpose12 = Vector256_.UnpackHigh(transpose00.AsInt32(), transpose01.AsInt32());
        Vector256<int> transpose13 = Vector256_.UnpackHigh(transpose02.AsInt32(), transpose03.AsInt32());

        output0 = Vector256_.UnpackLow(transpose10.AsInt64(), transpose11.AsInt64());
        output1 = Vector256_.UnpackHigh(transpose10.AsInt64(), transpose11.AsInt64());
        output2 = Vector256_.UnpackLow(transpose12.AsInt64(), transpose13.AsInt64());
        output3 = Vector256_.UnpackHigh(transpose12.AsInt64(), transpose13.AsInt64());
    }

    /// <summary>
    /// Adds the inverse transforms of two horizontally adjacent 4x4 blocks to the samples of the blocks, with the clamp to [0, 255].
    /// </summary>
    /// <remarks>
    /// See RFC 6386, section 14.4.
    /// </remarks>
    /// <param name="src">The 32 coefficients: 16 of the left block, then 16 of the right block.</param>
    /// <param name="dst">The first sample of the left block. The right block starts 4 samples after it.</param>
    /// <param name="scratch">The scratch buffer of the scalar path. It holds at least 16 integers.</param>
    public static void TransformTwo(Span<short> src, Span<byte> dst, Span<int> scratch)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            // Coefficient row r of the left block goes to lanes 0 to 3, and row r of the right block to lanes 4 to 7.
            ref short coefficients = ref MemoryMarshal.GetReference(src);
            InverseTransform(
                Vector128.Create(ReadCoefficientRow(ref coefficients, 0), ReadCoefficientRow(ref coefficients, 16)).AsInt16(),
                Vector128.Create(ReadCoefficientRow(ref coefficients, 4), ReadCoefficientRow(ref coefficients, 20)).AsInt16(),
                Vector128.Create(ReadCoefficientRow(ref coefficients, 8), ReadCoefficientRow(ref coefficients, 24)).AsInt16(),
                Vector128.Create(ReadCoefficientRow(ref coefficients, 12), ReadCoefficientRow(ref coefficients, 28)).AsInt16(),
                out Vector128<short> row0,
                out Vector128<short> row1,
                out Vector128<short> row2,
                out Vector128<short> row3);

            // Residual row r holds the 8 values of sample row r, because the two blocks are adjacent in the row.
            ref byte samples = ref MemoryMarshal.GetReference(dst);
            AddToRows8(ref samples, ref Unsafe.Add(ref samples, (nuint)WebpConstants.Bps), row0, row1);
            AddToRows8(ref Unsafe.Add(ref samples, (nuint)(2 * WebpConstants.Bps)), ref Unsafe.Add(ref samples, (nuint)(3 * WebpConstants.Bps)), row2, row3);
        }
        else
        {
            TransformOne(src, dst, scratch);
            TransformOne(src[16..], dst[4..], scratch);
        }
    }

    /// <summary>
    /// Adds the inverse transform of one 4x4 block to the samples of the block, with the clamp to [0, 255].
    /// </summary>
    /// <param name="src">The 16 coefficients of the block.</param>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="scratch">The scratch buffer of the scalar path. It holds at least 16 integers.</param>
    public static void TransformOne(Span<short> src, Span<byte> dst, Span<int> scratch)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            // Coefficient row r goes to lanes 0 to 3. Lanes 4 to 7 are not defined. The transform does not mix them into lanes 0 to 3, and the add
            // below uses only lanes 0 to 3 of each residual row.
            ref short coefficients = ref MemoryMarshal.GetReference(src);
            InverseTransform(
                Vector128.CreateScalarUnsafe(ReadCoefficientRow(ref coefficients, 0)).AsInt16(),
                Vector128.CreateScalarUnsafe(ReadCoefficientRow(ref coefficients, 4)).AsInt16(),
                Vector128.CreateScalarUnsafe(ReadCoefficientRow(ref coefficients, 8)).AsInt16(),
                Vector128.CreateScalarUnsafe(ReadCoefficientRow(ref coefficients, 12)).AsInt16(),
                out Vector128<short> row0,
                out Vector128<short> row1,
                out Vector128<short> row2,
                out Vector128<short> row3);

            // The 64-bit unpacks join lanes 0 to 3 of two residual rows, which is the layout of the two row pairs of the block add.
            AddToBlock4x4(
                ref MemoryMarshal.GetReference(dst),
                Vector128_.UnpackLow(row0.AsInt64(), row1.AsInt64()).AsInt16(),
                Vector128_.UnpackLow(row2.AsInt64(), row3.AsInt64()).AsInt16());
        }
        else
        {
            Span<int> tmp = scratch[..16];
            int tmpOffset = 0;
            for (int srcOffset = 0; srcOffset < 4; srcOffset++)
            {
                // vertical pass
                int srcOffsetPlus4 = srcOffset + 4;
                int srcOffsetPlus8 = srcOffset + 8;
                int srcOffsetPlus12 = srcOffset + 12;
                int a = src[srcOffset] + src[srcOffsetPlus8];
                int b = src[srcOffset] - src[srcOffsetPlus8];
                int c = Mul2(src[srcOffsetPlus4]) - Mul1(src[srcOffsetPlus12]);
                int d = Mul1(src[srcOffsetPlus4]) + Mul2(src[srcOffsetPlus12]);
                tmp[tmpOffset++] = a + d;
                tmp[tmpOffset++] = b + c;
                tmp[tmpOffset++] = b - c;
                tmp[tmpOffset++] = a - d;
            }

            // Each pass is expanding the dynamic range by ~3.85 (upper bound).
            // The exact value is (2. + (20091 + 35468) / 65536).
            // After the second pass, maximum interval is [-3794, 3794], assuming
            // an input in [-2048, 2047] interval. We then need to add a dst value in the [0, 255] range.
            // In the worst case scenario, the input to the clamp can be as large as [-60713, 60968].
            tmpOffset = 0;
            int dstOffset = 0;
            for (int i = 0; i < 4; i++)
            {
                // horizontal pass
                int tmpOffsetPlus4 = tmpOffset + 4;
                int tmpOffsetPlus8 = tmpOffset + 8;
                int tmpOffsetPlus12 = tmpOffset + 12;
                int dc = tmp[tmpOffset] + 4;
                int a = dc + tmp[tmpOffsetPlus8];
                int b = dc - tmp[tmpOffsetPlus8];
                int c = Mul2(tmp[tmpOffsetPlus4]) - Mul1(tmp[tmpOffsetPlus12]);
                int d = Mul1(tmp[tmpOffsetPlus4]) + Mul2(tmp[tmpOffsetPlus12]);
                Store(dst[dstOffset..], 0, 0, a + d);
                Store(dst[dstOffset..], 1, 0, b + c);
                Store(dst[dstOffset..], 2, 0, b - c);
                Store(dst[dstOffset..], 3, 0, a - d);
                tmpOffset++;

                dstOffset += WebpConstants.Bps;
            }
        }
    }

    /// <summary>
    /// Computes the inverse transforms of two 4x4 blocks. See RFC 6386, section 14.3.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each input holds one coefficient row of each block: lanes 0 to 3 for the first block and lanes 4 to 7 for the second block. Each output holds
    /// one residual row of each block in the same lanes. The residuals include the rounding term 4 and the shift right by 3, so the caller adds them
    /// to the samples. The blocks do not mix, so lanes 0 to 3 of the outputs depend only on lanes 0 to 3 of the inputs.
    /// </para>
    /// <para>
    /// The format multiplies by K1 = sqrt(2) * cos(pi / 8) and K2 = sqrt(2) * sin(pi / 8) in 16.16 fixed point: K1 = 20091 + (1 &lt;&lt; 16) and
    /// K2 = 35468. A signed 16-bit lane cannot hold K1 or K2, so the code uses k = K - (1 &lt;&lt; 16): k1 = 20091 and k2 = -30068. Then
    /// (x * K) &gt;&gt; 16 = ((x * k) &gt;&gt; 16) + x, because x * (1 &lt;&lt; 16) has no bits below bit 16. MultiplyHigh gives (x * k) &gt;&gt; 16.
    /// </para>
    /// </remarks>
    /// <param name="in0">Coefficient row 0.</param>
    /// <param name="in1">Coefficient row 1.</param>
    /// <param name="in2">Coefficient row 2.</param>
    /// <param name="in3">Coefficient row 3.</param>
    /// <param name="out0">Residual row 0.</param>
    /// <param name="out1">Residual row 1.</param>
    /// <param name="out2">Residual row 2.</param>
    /// <param name="out3">Residual row 3.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void InverseTransform(
        Vector128<short> in0,
        Vector128<short> in1,
        Vector128<short> in2,
        Vector128<short> in3,
        out Vector128<short> out0,
        out Vector128<short> out1,
        out Vector128<short> out2,
        out Vector128<short> out3)
    {
        Vector128<short> k1 = Vector128.Create((short)20091);
        Vector128<short> k2 = Vector128.Create((short)-30068);

        // Vertical pass: c = MUL(in1, K2) - MUL(in3, K1) and d = MUL(in1, K1) + MUL(in3, K2).
        Vector128<short> a = in0 + in2;
        Vector128<short> b = in0 - in2;
        Vector128<short> c = (in1 - in3) + (Vector128_.MultiplyHigh(in1, k2) - Vector128_.MultiplyHigh(in3, k1));
        Vector128<short> d = (in1 + in3) + (Vector128_.MultiplyHigh(in1, k1) + Vector128_.MultiplyHigh(in3, k2));

        // The transpose turns the columns of the vertical pass into the rows of the horizontal pass.
        Vp8Transpose_2_4x4_16b(a + d, b + c, b - c, a - d, out Vector128<long> t0, out Vector128<long> t1, out Vector128<long> t2, out Vector128<long> t3);

        // Horizontal pass. The DC term gets the rounding term 4 before the shift right by 3.
        Vector128<short> dc = t0.AsInt16() + Vector128.Create((short)4);
        a = dc + t2.AsInt16();
        b = dc - t2.AsInt16();
        c = (t1.AsInt16() - t3.AsInt16()) + (Vector128_.MultiplyHigh(t1.AsInt16(), k2) - Vector128_.MultiplyHigh(t3.AsInt16(), k1));
        d = (t1.AsInt16() + t3.AsInt16()) + (Vector128_.MultiplyHigh(t1.AsInt16(), k1) + Vector128_.MultiplyHigh(t3.AsInt16(), k2));

        // The second transpose puts the residuals back in sample row order.
        Vp8Transpose_2_4x4_16b(
            Vector128.ShiftRightArithmetic(a + d, 3),
            Vector128.ShiftRightArithmetic(b + c, 3),
            Vector128.ShiftRightArithmetic(b - c, 3),
            Vector128.ShiftRightArithmetic(a - d, 3),
            out t0,
            out t1,
            out t2,
            out t3);

        out0 = t0.AsInt16();
        out1 = t1.AsInt16();
        out2 = t2.AsInt16();
        out3 = t3.AsInt16();
    }

    /// <summary>
    /// Computes the inverse transforms of four 4x4 blocks: two blocks in each 128-bit lane. See RFC 6386, section 14.3.
    /// </summary>
    /// <remarks>
    /// Each 128-bit lane has the layout and the result of the <see cref="Vector128{T}"/> overload. The adds, subtracts, high multiplies and shifts
    /// work on each 16-bit lane, and the unpacks of the transposes stay inside each 128-bit lane, so the two lanes do not mix.
    /// </remarks>
    /// <param name="in0">Coefficient row 0.</param>
    /// <param name="in1">Coefficient row 1.</param>
    /// <param name="in2">Coefficient row 2.</param>
    /// <param name="in3">Coefficient row 3.</param>
    /// <param name="out0">Residual row 0.</param>
    /// <param name="out1">Residual row 1.</param>
    /// <param name="out2">Residual row 2.</param>
    /// <param name="out3">Residual row 3.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void InverseTransform(
        Vector256<short> in0,
        Vector256<short> in1,
        Vector256<short> in2,
        Vector256<short> in3,
        out Vector256<short> out0,
        out Vector256<short> out1,
        out Vector256<short> out2,
        out Vector256<short> out3)
    {
        Vector256<short> k1 = Vector256.Create((short)20091);
        Vector256<short> k2 = Vector256.Create((short)-30068);

        // Vertical pass: c = MUL(in1, K2) - MUL(in3, K1) and d = MUL(in1, K1) + MUL(in3, K2).
        Vector256<short> a = in0 + in2;
        Vector256<short> b = in0 - in2;
        Vector256<short> c = (in1 - in3) + (Vector256_.MultiplyHigh(in1, k2) - Vector256_.MultiplyHigh(in3, k1));
        Vector256<short> d = (in1 + in3) + (Vector256_.MultiplyHigh(in1, k1) + Vector256_.MultiplyHigh(in3, k2));

        // The transpose turns the columns of the vertical pass into the rows of the horizontal pass.
        Vp8Transpose_2_4x4_16b(a + d, b + c, b - c, a - d, out Vector256<long> t0, out Vector256<long> t1, out Vector256<long> t2, out Vector256<long> t3);

        // Horizontal pass. The DC term gets the rounding term 4 before the shift right by 3.
        Vector256<short> dc = t0.AsInt16() + Vector256.Create((short)4);
        a = dc + t2.AsInt16();
        b = dc - t2.AsInt16();
        c = (t1.AsInt16() - t3.AsInt16()) + (Vector256_.MultiplyHigh(t1.AsInt16(), k2) - Vector256_.MultiplyHigh(t3.AsInt16(), k1));
        d = (t1.AsInt16() + t3.AsInt16()) + (Vector256_.MultiplyHigh(t1.AsInt16(), k1) + Vector256_.MultiplyHigh(t3.AsInt16(), k2));

        // The second transpose puts the residuals back in sample row order.
        Vp8Transpose_2_4x4_16b(
            Vector256.ShiftRightArithmetic(a + d, 3),
            Vector256.ShiftRightArithmetic(b + c, 3),
            Vector256.ShiftRightArithmetic(b - c, 3),
            Vector256.ShiftRightArithmetic(a - d, 3),
            out t0,
            out t1,
            out t2,
            out t3);

        out0 = t0.AsInt16();
        out1 = t1.AsInt16();
        out2 = t2.AsInt16();
        out3 = t3.AsInt16();
    }

    /// <summary>
    /// Adds the inverse transform of a block with only a DC coefficient: each sample gets (dc + 4) >> 3, with the clamp to [0, 255].
    /// </summary>
    /// <param name="src">The coefficients of the block.</param>
    /// <param name="dst">The first sample of the 4x4 block, with <see cref="WebpConstants.Bps"/> bytes between rows.</param>
    public static void TransformDc(ReadOnlySpan<short> src, Span<byte> dst)
    {
        int dc = src[0] + 4;
        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<short> value = Vector128.Create((short)(dc >> 3));
            AddToBlock4x4(ref MemoryMarshal.GetReference(dst), value, value);
            return;
        }

        for (int j = 0; j < 4; j++)
        {
            for (int i = 0; i < 4; i++)
            {
                Store(dst, i, j, dc);
            }
        }
    }

    /// <summary>
    /// Adds the inverse transform of a block with only the coefficients 0, 1 and 4, with the clamp to [0, 255].
    /// </summary>
    /// <remarks>
    /// The value of row y and column x is the sum of a row term and a column term, shifted right by 3. The row terms come from coefficients 0 and 4, and the
    /// column terms from coefficient 1.
    /// </remarks>
    /// <param name="src">The coefficients of the block.</param>
    /// <param name="dst">The first sample of the 4x4 block, with <see cref="WebpConstants.Bps"/> bytes between rows.</param>
    public static void TransformAc3(ReadOnlySpan<short> src, Span<byte> dst)
    {
        int a = src[0] + 4;
        int c4 = Mul2(src[4]);
        int d4 = Mul1(src[4]);
        int c1 = Mul2(src[1]);
        int d1 = Mul1(src[1]);
        if (Vector128.IsHardwareAccelerated)
        {
            // Lanes 0 to 3 are row 0 or row 2, and lanes 4 to 7 are row 1 or row 3, as in the widened samples.
            Vector128<int> columns = Vector128.Create(d1, c1, -c1, -d1);
            Vector128<short> rows01 = Vector128.Narrow(
                Vector128.ShiftRightArithmetic(Vector128.Create(a + d4) + columns, 3),
                Vector128.ShiftRightArithmetic(Vector128.Create(a + c4) + columns, 3));

            Vector128<short> rows23 = Vector128.Narrow(
                Vector128.ShiftRightArithmetic(Vector128.Create(a - c4) + columns, 3),
                Vector128.ShiftRightArithmetic(Vector128.Create(a - d4) + columns, 3));

            AddToBlock4x4(ref MemoryMarshal.GetReference(dst), rows01, rows23);
            return;
        }

        Store2(dst, 0, a + d4, d1, c1);
        Store2(dst, 1, a + c4, d1, c1);
        Store2(dst, 2, a - c4, d1, c1);
        Store2(dst, 3, a - d4, d1, c1);
    }

    /// <summary>
    /// Adds the inverse transforms of the four 4x4 blocks of an 8x8 chroma block to its samples, with the clamp to [0, 255].
    /// </summary>
    /// <param name="src">The 64 coefficients: 16 for each block, in the order top-left, top-right, bottom-left, bottom-right.</param>
    /// <param name="dst">The first sample of the 8x8 block.</param>
    /// <param name="scratch">The scratch buffer of the scalar path. It holds at least 16 integers.</param>
    public static void TransformUv(Span<short> src, Span<byte> dst, Span<int> scratch)
    {
        if (Vector256.IsHardwareAccelerated)
        {
            // The low 128-bit lane holds the top-left block in lanes 0 to 3 and the top-right block in lanes 4 to 7, as in TransformTwo. The high
            // 128-bit lane holds the bottom-left and the bottom-right blocks in the same way. Each lane gets the result of TransformTwo.
            ref short coefficients = ref MemoryMarshal.GetReference(src);
            InverseTransform(
                Vector256.Create(
                    ReadCoefficientRow(ref coefficients, 0),
                    ReadCoefficientRow(ref coefficients, 16),
                    ReadCoefficientRow(ref coefficients, 32),
                    ReadCoefficientRow(ref coefficients, 48)).AsInt16(),
                Vector256.Create(
                    ReadCoefficientRow(ref coefficients, 4),
                    ReadCoefficientRow(ref coefficients, 20),
                    ReadCoefficientRow(ref coefficients, 36),
                    ReadCoefficientRow(ref coefficients, 52)).AsInt16(),
                Vector256.Create(
                    ReadCoefficientRow(ref coefficients, 8),
                    ReadCoefficientRow(ref coefficients, 24),
                    ReadCoefficientRow(ref coefficients, 40),
                    ReadCoefficientRow(ref coefficients, 56)).AsInt16(),
                Vector256.Create(
                    ReadCoefficientRow(ref coefficients, 12),
                    ReadCoefficientRow(ref coefficients, 28),
                    ReadCoefficientRow(ref coefficients, 44),
                    ReadCoefficientRow(ref coefficients, 60)).AsInt16(),
                out Vector256<short> row0,
                out Vector256<short> row1,
                out Vector256<short> row2,
                out Vector256<short> row3);

            // Residual row r of the low lane goes to sample row r, and residual row r of the high lane to sample row r + 4.
            ref byte top = ref MemoryMarshal.GetReference(dst);
            ref byte bottom = ref Unsafe.Add(ref top, (nuint)(4 * WebpConstants.Bps));
            AddToRows8(ref top, ref bottom, row0.GetLower(), row0.GetUpper());
            top = ref Unsafe.Add(ref top, (nuint)WebpConstants.Bps);
            bottom = ref Unsafe.Add(ref bottom, (nuint)WebpConstants.Bps);
            AddToRows8(ref top, ref bottom, row1.GetLower(), row1.GetUpper());
            top = ref Unsafe.Add(ref top, (nuint)WebpConstants.Bps);
            bottom = ref Unsafe.Add(ref bottom, (nuint)WebpConstants.Bps);
            AddToRows8(ref top, ref bottom, row2.GetLower(), row2.GetUpper());
            top = ref Unsafe.Add(ref top, (nuint)WebpConstants.Bps);
            bottom = ref Unsafe.Add(ref bottom, (nuint)WebpConstants.Bps);
            AddToRows8(ref top, ref bottom, row3.GetLower(), row3.GetUpper());
            return;
        }

        TransformTwo(src[..], dst, scratch);
        TransformTwo(src[(2 * 16)..], dst[(4 * WebpConstants.Bps)..], scratch);
    }

    /// <summary>
    /// Adds the inverse transforms of the DC coefficients of the four 4x4 blocks of an 8x8 chroma block, with the clamp to [0, 255].
    /// The method ignores the AC coefficients. A block with a zero DC coefficient does not change.
    /// </summary>
    /// <param name="src">The 64 coefficients: 16 for each block, in the order top-left, top-right, bottom-left, bottom-right.</param>
    /// <param name="dst">The first sample of the 8x8 block.</param>
    public static void TransformDcuv(Span<short> src, Span<byte> dst)
    {
        if (src[0 * 16] != 0)
        {
            TransformDc(src[..], dst);
        }

        if (src[1 * 16] != 0)
        {
            TransformDc(src[(1 * 16)..], dst[4..]);
        }

        if (src[2 * 16] != 0)
        {
            TransformDc(src[(2 * 16)..], dst[(4 * WebpConstants.Bps)..]);
        }

        if (src[3 * 16] != 0)
        {
            TransformDc(src[(3 * 16)..], dst[((4 * WebpConstants.Bps) + 4)..]);
        }
    }

    /// <summary>
    /// Applies the simple loop filter to the 16 positions of a horizontal edge. The filter changes the sample above and the sample below the edge.
    /// </summary>
    /// <remarks>
    /// See RFC 6386, section 15.2.
    /// </remarks>
    /// <param name="p">The first sample below the edge.</param>
    /// <param name="stride">The distance between two rows.</param>
    /// <param name="thresh">The edge limit. A position gets the filter when 2 * |p0 - q0| + |p1 - q1| / 2 is at most this value.</param>
    public static void SimpleVFilter16(ref byte p, nuint stride, int thresh)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            // Each vector is one row of 16 positions. The rows p1 and p0 are above the edge, q0 and q1 below it.
            ref byte p0Ref = ref Unsafe.Subtract(ref p, stride);
            Vector128<byte> p1 = Vector128.LoadUnsafe(ref Unsafe.Subtract(ref p0Ref, stride));
            Vector128<byte> p0 = Vector128.LoadUnsafe(ref p0Ref);
            Vector128<byte> q0 = Vector128.LoadUnsafe(ref p);
            Vector128<byte> q1 = Vector128.LoadUnsafe(ref p, stride);

            DoFilter2(ref p1, ref p0, ref q0, ref q1, thresh);

            p0.StoreUnsafe(ref p0Ref);
            q0.StoreUnsafe(ref p);
        }
        else
        {
            int thresh2 = (2 * thresh) + 1;
            for (nuint i = 0; i < 16; i++)
            {
                ref byte q0 = ref Unsafe.Add(ref p, i);
                if (NeedsFilter(ref q0, stride, thresh2))
                {
                    DoFilter2(ref q0, stride);
                }
            }
        }
    }

    /// <summary>
    /// Applies the simple loop filter to the 16 positions of a vertical edge. The filter changes the sample left and the sample right of the edge.
    /// </summary>
    /// <param name="p">The first sample right of the edge, in the top row.</param>
    /// <param name="stride">The distance between two rows.</param>
    /// <param name="thresh">The edge limit. A position gets the filter when 2 * |p0 - q0| + |p1 - q1| / 2 is at most this value.</param>
    public static void SimpleHFilter16(ref byte p, nuint stride, int thresh)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            // The transpose reads the 4 columns p1, p0, q0 and q1, which start 2 samples left of the edge.
            ref byte r0 = ref Unsafe.Subtract(ref p, (nuint)2);
            ref byte r8 = ref Unsafe.Add(ref r0, 8 * stride);
            Load16x4(ref r0, ref r8, stride, out Vector128<byte> p1, out Vector128<byte> p0, out Vector128<byte> q0, out Vector128<byte> q1);

            DoFilter2(ref p1, ref p0, ref q0, ref q1, thresh);
            Store16x4(p1, p0, q0, q1, ref r0, ref r8, stride);
        }
        else
        {
            int thresh2 = (2 * thresh) + 1;
            ref byte q0 = ref p;
            for (int i = 0; i < 16; i++)
            {
                if (NeedsFilter(ref q0, 1, thresh2))
                {
                    DoFilter2(ref q0, 1);
                }

                q0 = ref Unsafe.Add(ref q0, stride);
            }
        }
    }

    /// <summary>
    /// Applies the simple loop filter to the three inner horizontal edges of a 16x16 macroblock, at rows 4, 8 and 12.
    /// </summary>
    /// <param name="p">The first sample of the macroblock.</param>
    /// <param name="stride">The distance between two rows.</param>
    /// <param name="thresh">The edge limit. A position gets the filter when 2 * |p0 - q0| + |p1 - q1| / 2 is at most this value.</param>
    public static void SimpleVFilter16i(ref byte p, nuint stride, int thresh)
    {
        for (int k = 3; k > 0; k--)
        {
            p = ref Unsafe.Add(ref p, 4 * stride);
            SimpleVFilter16(ref p, stride, thresh);
        }
    }

    /// <summary>
    /// Applies the simple loop filter to the three inner vertical edges of a 16x16 macroblock, at columns 4, 8 and 12.
    /// </summary>
    /// <param name="p">The first sample of the macroblock.</param>
    /// <param name="stride">The distance between two rows.</param>
    /// <param name="thresh">The edge limit. A position gets the filter when 2 * |p0 - q0| + |p1 - q1| / 2 is at most this value.</param>
    public static void SimpleHFilter16i(ref byte p, nuint stride, int thresh)
    {
        for (int k = 3; k > 0; k--)
        {
            p = ref Unsafe.Add(ref p, (nuint)4);
            SimpleHFilter16(ref p, stride, thresh);
        }
    }

    /// <summary>
    /// Applies the normal loop filter to the 16 positions of a horizontal macroblock edge. The filter reads 4 samples and changes up to 3 samples
    /// on each side of the edge.
    /// </summary>
    /// <param name="p">The first sample below the edge.</param>
    /// <param name="stride">The distance between two rows.</param>
    /// <param name="thresh">The edge limit. A position gets the filter when 2 * |p0 - q0| + |p1 - q1| / 2 is at most this value.</param>
    /// <param name="ithresh">The interior limit. A position gets the filter when no difference between adjacent samples on one side is larger.</param>
    /// <param name="hevThresh">
    /// The high edge variance threshold. When |p1 - p0| or |q1 - q0| is larger, the filter changes only the sample on each side next to the edge.
    /// </param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void VFilter16(ref byte p, nuint stride, int thresh, int ithresh, int hevThresh)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            // Each vector is one row of 16 positions. The rows p3 to p0 start 4 rows above the edge, and the rows q0 to q3 start at the edge.
            ref byte p3Ref = ref Unsafe.Subtract(ref p, 4 * stride);
            Vector128<byte> t1 = Vector128.LoadUnsafe(ref p3Ref);
            Vector128<byte> p2 = Vector128.LoadUnsafe(ref p3Ref, stride);
            Vector128<byte> p1 = Vector128.LoadUnsafe(ref p3Ref, 2 * stride);
            Vector128<byte> p0 = Vector128.LoadUnsafe(ref p3Ref, 3 * stride);

            Vector128<byte> mask = AbsoluteDifference(p1, p0);
            mask = Vector128.Max(mask, AbsoluteDifference(t1, p2));
            mask = Vector128.Max(mask, AbsoluteDifference(p2, p1));

            Vector128<byte> q0 = Vector128.LoadUnsafe(ref p);
            Vector128<byte> q1 = Vector128.LoadUnsafe(ref p, stride);
            Vector128<byte> q2 = Vector128.LoadUnsafe(ref p, 2 * stride);
            t1 = Vector128.LoadUnsafe(ref p, 3 * stride);

            mask = Vector128.Max(mask, AbsoluteDifference(q1, q0));
            mask = Vector128.Max(mask, AbsoluteDifference(t1, q2));
            mask = Vector128.Max(mask, AbsoluteDifference(q2, q1));

            ComplexMask(p1, p0, q0, q1, thresh, ithresh, ref mask);
            DoFilter6(ref p2, ref p1, ref p0, ref q0, ref q1, ref q2, mask, hevThresh);

            // The filter does not change p3 and q3.
            p2.StoreUnsafe(ref p3Ref, stride);
            p1.StoreUnsafe(ref p3Ref, 2 * stride);
            p0.StoreUnsafe(ref p3Ref, 3 * stride);
            q0.StoreUnsafe(ref p);
            q1.StoreUnsafe(ref p, stride);
            q2.StoreUnsafe(ref p, 2 * stride);
        }
        else
        {
            FilterLoop26(ref p, stride, 1, 16, thresh, ithresh, hevThresh);
        }
    }

    /// <summary>
    /// Applies the normal loop filter to the 16 positions of a vertical macroblock edge. The filter reads 4 samples and changes up to 3 samples
    /// on each side of the edge.
    /// </summary>
    /// <param name="p">The first sample right of the edge, in the top row.</param>
    /// <param name="stride">The distance between two rows.</param>
    /// <param name="thresh">The edge limit. A position gets the filter when 2 * |p0 - q0| + |p1 - q1| / 2 is at most this value.</param>
    /// <param name="ithresh">The interior limit. A position gets the filter when no difference between adjacent samples on one side is larger.</param>
    /// <param name="hevThresh">
    /// The high edge variance threshold. When |p1 - p0| or |q1 - q0| is larger, the filter changes only the sample on each side next to the edge.
    /// </param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void HFilter16(ref byte p, nuint stride, int thresh, int ithresh, int hevThresh)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            // The transposes read the columns p3 to p0, which start 4 samples left of the edge, and the columns q0 to q3, which start at the edge.
            ref byte p3Ref = ref Unsafe.Subtract(ref p, (nuint)4);
            ref byte p3Row8 = ref Unsafe.Add(ref p3Ref, 8 * stride);
            Load16x4(ref p3Ref, ref p3Row8, stride, out Vector128<byte> p3, out Vector128<byte> p2, out Vector128<byte> p1, out Vector128<byte> p0);

            Vector128<byte> mask = AbsoluteDifference(p1, p0);
            mask = Vector128.Max(mask, AbsoluteDifference(p3, p2));
            mask = Vector128.Max(mask, AbsoluteDifference(p2, p1));

            ref byte q0Row8 = ref Unsafe.Add(ref p, 8 * stride);
            Load16x4(ref p, ref q0Row8, stride, out Vector128<byte> q0, out Vector128<byte> q1, out Vector128<byte> q2, out Vector128<byte> q3);

            mask = Vector128.Max(mask, AbsoluteDifference(q1, q0));
            mask = Vector128.Max(mask, AbsoluteDifference(q3, q2));
            mask = Vector128.Max(mask, AbsoluteDifference(q2, q1));

            ComplexMask(p1, p0, q0, q1, thresh, ithresh, ref mask);
            DoFilter6(ref p2, ref p1, ref p0, ref q0, ref q1, ref q2, mask, hevThresh);

            Store16x4(p3, p2, p1, p0, ref p3Ref, ref p3Row8, stride);
            Store16x4(q0, q1, q2, q3, ref p, ref q0Row8, stride);
        }
        else
        {
            FilterLoop26(ref p, 1, stride, 16, thresh, ithresh, hevThresh);
        }
    }

    /// <summary>
    /// Applies the normal loop filter to the three inner horizontal edges of a 16x16 macroblock, at rows 4, 8 and 12.
    /// The filter reads 4 samples and changes up to 2 samples on each side of an edge.
    /// </summary>
    /// <param name="p">The first sample of the macroblock.</param>
    /// <param name="stride">The distance between two rows.</param>
    /// <param name="thresh">The edge limit. A position gets the filter when 2 * |p0 - q0| + |p1 - q1| / 2 is at most this value.</param>
    /// <param name="ithresh">The interior limit. A position gets the filter when no difference between adjacent samples on one side is larger.</param>
    /// <param name="hevThresh">
    /// The high edge variance threshold. When |p1 - p0| or |q1 - q0| is larger, the filter changes only the sample on each side next to the edge.
    /// </param>
    public static void VFilter16i(ref byte p, nuint stride, int thresh, int ithresh, int hevThresh)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            // Rows 0 to 3 are p3 to p0 of the first inner edge.
            Vector128<byte> p3 = Vector128.LoadUnsafe(ref p);
            Vector128<byte> p2 = Vector128.LoadUnsafe(ref p, stride);
            Vector128<byte> p1 = Vector128.LoadUnsafe(ref p, 2 * stride);
            Vector128<byte> p0 = Vector128.LoadUnsafe(ref p, 3 * stride);

            for (int k = 3; k > 0; k--)
            {
                // b is the row of p1. p moves to the next edge, the row of q0.
                ref byte b = ref Unsafe.Add(ref p, 2 * stride);
                p = ref Unsafe.Add(ref p, 4 * stride);

                Vector128<byte> mask = AbsoluteDifference(p0, p1);
                mask = Vector128.Max(mask, AbsoluteDifference(p3, p2));
                mask = Vector128.Max(mask, AbsoluteDifference(p2, p1));

                p3 = Vector128.LoadUnsafe(ref p);
                p2 = Vector128.LoadUnsafe(ref p, stride);
                Vector128<byte> tmp1 = Vector128.LoadUnsafe(ref p, 2 * stride);
                Vector128<byte> tmp2 = Vector128.LoadUnsafe(ref p, 3 * stride);

                mask = Vector128.Max(mask, AbsoluteDifference(tmp1, tmp2));
                mask = Vector128.Max(mask, AbsoluteDifference(p3, p2));
                mask = Vector128.Max(mask, AbsoluteDifference(p2, tmp1));

                // p3 and p2 hold q0 and q1 of this edge. After the filter, the rows q2 and q3 become p1 and p0 of the next edge.
                ComplexMask(p1, p0, p3, p2, thresh, ithresh, ref mask);
                DoFilter4(ref p1, ref p0, ref p3, ref p2, mask, hevThresh);

                p1.StoreUnsafe(ref b);
                p0.StoreUnsafe(ref b, stride);
                p3.StoreUnsafe(ref b, 2 * stride);
                p2.StoreUnsafe(ref b, 3 * stride);

                p1 = tmp1;
                p0 = tmp2;
            }
        }
        else
        {
            for (int k = 3; k > 0; k--)
            {
                p = ref Unsafe.Add(ref p, 4 * stride);
                FilterLoop24(ref p, stride, 1, 16, thresh, ithresh, hevThresh);
            }
        }
    }

    /// <summary>
    /// Applies the normal loop filter to the three inner vertical edges of a 16x16 macroblock, at columns 4, 8 and 12.
    /// The filter reads 4 samples and changes up to 2 samples on each side of an edge.
    /// </summary>
    /// <param name="p">The first sample of the macroblock.</param>
    /// <param name="stride">The distance between two rows.</param>
    /// <param name="thresh">The edge limit. A position gets the filter when 2 * |p0 - q0| + |p1 - q1| / 2 is at most this value.</param>
    /// <param name="ithresh">The interior limit. A position gets the filter when no difference between adjacent samples on one side is larger.</param>
    /// <param name="hevThresh">
    /// The high edge variance threshold. When |p1 - p0| or |q1 - q0| is larger, the filter changes only the sample on each side next to the edge.
    /// </param>
    public static void HFilter16i(ref byte p, nuint stride, int thresh, int ithresh, int hevThresh)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            // Columns 0 to 3 are p3 to p0 of the first inner edge.
            Load16x4(
                ref p,
                ref Unsafe.Add(ref p, 8 * stride),
                stride,
                out Vector128<byte> p3,
                out Vector128<byte> p2,
                out Vector128<byte> p1,
                out Vector128<byte> p0);

            for (int k = 3; k > 0; k--)
            {
                // b is the column of p1. p moves to the next edge, the column of q0.
                ref byte b = ref Unsafe.Add(ref p, (nuint)2);
                p = ref Unsafe.Add(ref p, (nuint)4);

                Vector128<byte> mask = AbsoluteDifference(p1, p0);
                mask = Vector128.Max(mask, AbsoluteDifference(p3, p2));
                mask = Vector128.Max(mask, AbsoluteDifference(p2, p1));

                Load16x4(ref p, ref Unsafe.Add(ref p, 8 * stride), stride, out p3, out p2, out Vector128<byte> tmp1, out Vector128<byte> tmp2);

                mask = Vector128.Max(mask, AbsoluteDifference(tmp1, tmp2));
                mask = Vector128.Max(mask, AbsoluteDifference(p3, p2));
                mask = Vector128.Max(mask, AbsoluteDifference(p2, tmp1));

                // p3 and p2 hold q0 and q1 of this edge. After the filter, the columns q2 and q3 become p1 and p0 of the next edge.
                ComplexMask(p1, p0, p3, p2, thresh, ithresh, ref mask);
                DoFilter4(ref p1, ref p0, ref p3, ref p2, mask, hevThresh);

                Store16x4(p1, p0, p3, p2, ref b, ref Unsafe.Add(ref b, 8 * stride), stride);

                p1 = tmp1;
                p0 = tmp2;
            }
        }
        else
        {
            for (int k = 3; k > 0; k--)
            {
                p = ref Unsafe.Add(ref p, (nuint)4);
                FilterLoop24(ref p, 1, stride, 16, thresh, ithresh, hevThresh);
            }
        }
    }

    /// <summary>
    /// Applies the normal loop filter to the 8 positions of a horizontal macroblock edge in the U block and in the V block.
    /// The filter reads 4 samples and changes up to 3 samples on each side of the edge.
    /// </summary>
    /// <param name="u">The first U sample below the edge.</param>
    /// <param name="v">The first V sample below the edge.</param>
    /// <param name="stride">The distance between two rows, in both planes.</param>
    /// <param name="thresh">The edge limit. A position gets the filter when 2 * |p0 - q0| + |p1 - q1| / 2 is at most this value.</param>
    /// <param name="ithresh">The interior limit. A position gets the filter when no difference between adjacent samples on one side is larger.</param>
    /// <param name="hevThresh">
    /// The high edge variance threshold. When |p1 - p0| or |q1 - q0| is larger, the filter changes only the sample on each side next to the edge.
    /// </param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void VFilter8(ref byte u, ref byte v, nuint stride, int thresh, int ithresh, int hevThresh)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            // Each vector holds one U row in bytes 0 to 7 and the V row in bytes 8 to 15. The rows p3 to p0 start 4 rows above the edge.
            ref byte uTop = ref Unsafe.Subtract(ref u, 4 * stride);
            ref byte vTop = ref Unsafe.Subtract(ref v, 4 * stride);
            Vector128<byte> t1 = LoadUvEdge(ref uTop, ref vTop, 0);
            Vector128<byte> p2 = LoadUvEdge(ref uTop, ref vTop, stride);
            Vector128<byte> p1 = LoadUvEdge(ref uTop, ref vTop, 2 * stride);
            Vector128<byte> p0 = LoadUvEdge(ref uTop, ref vTop, 3 * stride);

            Vector128<byte> mask = AbsoluteDifference(p1, p0);
            mask = Vector128.Max(mask, AbsoluteDifference(t1, p2));
            mask = Vector128.Max(mask, AbsoluteDifference(p2, p1));

            Vector128<byte> q0 = LoadUvEdge(ref u, ref v, 0);
            Vector128<byte> q1 = LoadUvEdge(ref u, ref v, stride);
            Vector128<byte> q2 = LoadUvEdge(ref u, ref v, 2 * stride);
            t1 = LoadUvEdge(ref u, ref v, 3 * stride);

            mask = Vector128.Max(mask, AbsoluteDifference(q1, q0));
            mask = Vector128.Max(mask, AbsoluteDifference(t1, q2));
            mask = Vector128.Max(mask, AbsoluteDifference(q2, q1));

            ComplexMask(p1, p0, q0, q1, thresh, ithresh, ref mask);
            DoFilter6(ref p2, ref p1, ref p0, ref q0, ref q1, ref q2, mask, hevThresh);

            // The filter does not change p3 and q3.
            StoreUv(p2, ref uTop, ref vTop, stride);
            StoreUv(p1, ref uTop, ref vTop, 2 * stride);
            StoreUv(p0, ref uTop, ref vTop, 3 * stride);
            StoreUv(q0, ref u, ref v, 0);
            StoreUv(q1, ref u, ref v, stride);
            StoreUv(q2, ref u, ref v, 2 * stride);
        }
        else
        {
            FilterLoop26(ref u, stride, 1, 8, thresh, ithresh, hevThresh);
            FilterLoop26(ref v, stride, 1, 8, thresh, ithresh, hevThresh);
        }
    }

    /// <summary>
    /// Applies the normal loop filter to the 8 positions of a vertical macroblock edge in the U block and in the V block.
    /// The filter reads 4 samples and changes up to 3 samples on each side of the edge.
    /// </summary>
    /// <param name="u">The first U sample right of the edge, in the top row.</param>
    /// <param name="v">The first V sample right of the edge, in the top row.</param>
    /// <param name="stride">The distance between two rows, in both planes.</param>
    /// <param name="thresh">The edge limit. A position gets the filter when 2 * |p0 - q0| + |p1 - q1| / 2 is at most this value.</param>
    /// <param name="ithresh">The interior limit. A position gets the filter when no difference between adjacent samples on one side is larger.</param>
    /// <param name="hevThresh">
    /// The high edge variance threshold. When |p1 - p0| or |q1 - q0| is larger, the filter changes only the sample on each side next to the edge.
    /// </param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void HFilter8(ref byte u, ref byte v, nuint stride, int thresh, int ithresh, int hevThresh)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            // The transposes read the 8 U rows to byte lanes 0 to 7 and the 8 V rows to byte lanes 8 to 15. The columns p3 to p0 start 4 samples
            // left of the edge.
            ref byte uLeft = ref Unsafe.Subtract(ref u, (nuint)4);
            ref byte vLeft = ref Unsafe.Subtract(ref v, (nuint)4);
            Load16x4(ref uLeft, ref vLeft, stride, out Vector128<byte> p3, out Vector128<byte> p2, out Vector128<byte> p1, out Vector128<byte> p0);

            Vector128<byte> mask = AbsoluteDifference(p1, p0);
            mask = Vector128.Max(mask, AbsoluteDifference(p3, p2));
            mask = Vector128.Max(mask, AbsoluteDifference(p2, p1));

            Load16x4(ref u, ref v, stride, out Vector128<byte> q0, out Vector128<byte> q1, out Vector128<byte> q2, out Vector128<byte> q3);

            mask = Vector128.Max(mask, AbsoluteDifference(q1, q0));
            mask = Vector128.Max(mask, AbsoluteDifference(q3, q2));
            mask = Vector128.Max(mask, AbsoluteDifference(q2, q1));

            ComplexMask(p1, p0, q0, q1, thresh, ithresh, ref mask);
            DoFilter6(ref p2, ref p1, ref p0, ref q0, ref q1, ref q2, mask, hevThresh);

            Store16x4(p3, p2, p1, p0, ref uLeft, ref vLeft, stride);
            Store16x4(q0, q1, q2, q3, ref u, ref v, stride);
        }
        else
        {
            FilterLoop26(ref u, 1, stride, 8, thresh, ithresh, hevThresh);
            FilterLoop26(ref v, 1, stride, 8, thresh, ithresh, hevThresh);
        }
    }

    /// <summary>
    /// Applies the normal loop filter to the inner horizontal edge, at row 4, of the 8x8 U block and the 8x8 V block.
    /// The filter reads 4 samples and changes up to 2 samples on each side of the edge.
    /// </summary>
    /// <param name="u">The first U sample of the block.</param>
    /// <param name="v">The first V sample of the block.</param>
    /// <param name="stride">The distance between two rows, in both planes.</param>
    /// <param name="thresh">The edge limit. A position gets the filter when 2 * |p0 - q0| + |p1 - q1| / 2 is at most this value.</param>
    /// <param name="ithresh">The interior limit. A position gets the filter when no difference between adjacent samples on one side is larger.</param>
    /// <param name="hevThresh">
    /// The high edge variance threshold. When |p1 - p0| or |q1 - q0| is larger, the filter changes only the sample on each side next to the edge.
    /// </param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void VFilter8i(ref byte u, ref byte v, nuint stride, int thresh, int ithresh, int hevThresh)
    {
        // The inner edge is 4 rows below the first row.
        ref byte uEdge = ref Unsafe.Add(ref u, 4 * stride);
        ref byte vEdge = ref Unsafe.Add(ref v, 4 * stride);
        if (Vector128.IsHardwareAccelerated)
        {
            // Each vector holds one U row in bytes 0 to 7 and the V row in bytes 8 to 15. Rows 0 to 3 are p3 to p0.
            Vector128<byte> t2 = LoadUvEdge(ref u, ref v, 0);
            Vector128<byte> t1 = LoadUvEdge(ref u, ref v, stride);
            Vector128<byte> p1 = LoadUvEdge(ref u, ref v, 2 * stride);
            Vector128<byte> p0 = LoadUvEdge(ref u, ref v, 3 * stride);

            Vector128<byte> mask = AbsoluteDifference(p1, p0);
            mask = Vector128.Max(mask, AbsoluteDifference(t2, t1));
            mask = Vector128.Max(mask, AbsoluteDifference(t1, p1));

            Vector128<byte> q0 = LoadUvEdge(ref uEdge, ref vEdge, 0);
            Vector128<byte> q1 = LoadUvEdge(ref uEdge, ref vEdge, stride);
            t1 = LoadUvEdge(ref uEdge, ref vEdge, 2 * stride);
            t2 = LoadUvEdge(ref uEdge, ref vEdge, 3 * stride);

            mask = Vector128.Max(mask, AbsoluteDifference(q1, q0));
            mask = Vector128.Max(mask, AbsoluteDifference(t2, t1));
            mask = Vector128.Max(mask, AbsoluteDifference(t1, q1));

            ComplexMask(p1, p0, q0, q1, thresh, ithresh, ref mask);
            DoFilter4(ref p1, ref p0, ref q0, ref q1, mask, hevThresh);

            StoreUv(p1, ref u, ref v, 2 * stride);
            StoreUv(p0, ref u, ref v, 3 * stride);
            StoreUv(q0, ref uEdge, ref vEdge, 0);
            StoreUv(q1, ref uEdge, ref vEdge, stride);
        }
        else
        {
            FilterLoop24(ref uEdge, stride, 1, 8, thresh, ithresh, hevThresh);
            FilterLoop24(ref vEdge, stride, 1, 8, thresh, ithresh, hevThresh);
        }
    }

    /// <summary>
    /// Applies the normal loop filter to the inner vertical edge, at column 4, of the 8x8 U block and the 8x8 V block.
    /// The filter reads 4 samples and changes up to 2 samples on each side of the edge.
    /// </summary>
    /// <param name="u">The first U sample of the block.</param>
    /// <param name="v">The first V sample of the block.</param>
    /// <param name="stride">The distance between two rows, in both planes.</param>
    /// <param name="thresh">The edge limit. A position gets the filter when 2 * |p0 - q0| + |p1 - q1| / 2 is at most this value.</param>
    /// <param name="ithresh">The interior limit. A position gets the filter when no difference between adjacent samples on one side is larger.</param>
    /// <param name="hevThresh">
    /// The high edge variance threshold. When |p1 - p0| or |q1 - q0| is larger, the filter changes only the sample on each side next to the edge.
    /// </param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void HFilter8i(ref byte u, ref byte v, nuint stride, int thresh, int ithresh, int hevThresh)
    {
        // The inner edge is 4 columns right of the first column.
        ref byte uEdge = ref Unsafe.Add(ref u, (nuint)4);
        ref byte vEdge = ref Unsafe.Add(ref v, (nuint)4);
        if (Vector128.IsHardwareAccelerated)
        {
            // The transposes read the 8 U rows to byte lanes 0 to 7 and the 8 V rows to byte lanes 8 to 15. Columns 0 to 3 are p3 to p0.
            Load16x4(ref u, ref v, stride, out Vector128<byte> t2, out Vector128<byte> t1, out Vector128<byte> p1, out Vector128<byte> p0);

            Vector128<byte> mask = AbsoluteDifference(p1, p0);
            mask = Vector128.Max(mask, AbsoluteDifference(t2, t1));
            mask = Vector128.Max(mask, AbsoluteDifference(t1, p1));

            Load16x4(ref uEdge, ref vEdge, stride, out Vector128<byte> q0, out Vector128<byte> q1, out t1, out t2);

            mask = Vector128.Max(mask, AbsoluteDifference(q1, q0));
            mask = Vector128.Max(mask, AbsoluteDifference(t2, t1));
            mask = Vector128.Max(mask, AbsoluteDifference(t1, q1));

            ComplexMask(p1, p0, q0, q1, thresh, ithresh, ref mask);
            DoFilter4(ref p1, ref p0, ref q0, ref q1, mask, hevThresh);

            // The changed columns p1, p0, q0 and q1 start 2 columns right of the first column.
            Store16x4(p1, p0, q0, q1, ref Unsafe.Add(ref u, (nuint)2), ref Unsafe.Add(ref v, (nuint)2), stride);
        }
        else
        {
            FilterLoop24(ref uEdge, 1, stride, 8, thresh, ithresh, hevThresh);
            FilterLoop24(ref vEdge, 1, stride, 8, thresh, ithresh, hevThresh);
        }
    }

    /// <summary>
    /// Computes the sum of the 16 samples of each of the four 4x4 blocks in a 16x4 area.
    /// </summary>
    /// <param name="input">The first sample of the area.</param>
    /// <param name="dc">The four sums, from the left block to the right block.</param>
    public static void Mean16x4(Span<byte> input, Span<uint> dc)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<byte> mean16x4Mask = Vector128.Create((short)0x00ff).AsByte();

            // Each 16-byte row of the area is one load. The rows are WebpConstants.Bps bytes apart, so wider vectors cannot load more of the area.
            ref byte inputRef = ref MemoryMarshal.GetReference(input);
            Vector128<byte> a0 = Vector128.LoadUnsafe(ref inputRef);
            Vector128<byte> a1 = Vector128.LoadUnsafe(ref inputRef, (nuint)WebpConstants.Bps);
            Vector128<byte> a2 = Vector128.LoadUnsafe(ref inputRef, (nuint)(WebpConstants.Bps * 2));
            Vector128<byte> a3 = Vector128.LoadUnsafe(ref inputRef, (nuint)(WebpConstants.Bps * 3));
            Vector128<short> b0 = Vector128.ShiftRightLogical(a0.AsInt16(), 8); // hi byte
            Vector128<short> b1 = Vector128.ShiftRightLogical(a1.AsInt16(), 8);
            Vector128<short> b2 = Vector128.ShiftRightLogical(a2.AsInt16(), 8);
            Vector128<short> b3 = Vector128.ShiftRightLogical(a3.AsInt16(), 8);
            Vector128<byte> c0 = a0 & mean16x4Mask; // lo byte
            Vector128<byte> c1 = a1 & mean16x4Mask;
            Vector128<byte> c2 = a2 & mean16x4Mask;
            Vector128<byte> c3 = a3 & mean16x4Mask;
            Vector128<int> d0 = b0.AsInt32() + c0.AsInt32();
            Vector128<int> d1 = b1.AsInt32() + c1.AsInt32();
            Vector128<int> d2 = b2.AsInt32() + c2.AsInt32();
            Vector128<int> d3 = b3.AsInt32() + c3.AsInt32();
            Vector128<int> e0 = d0 + d1;
            Vector128<int> e1 = d2 + d3;
            Vector128<int> f0 = e0 + e1;
            Vector128<short> hadd = Vector128_.HorizontalAdd(f0.AsInt16(), f0.AsInt16());
            Vector128<uint> wide = Vector128_.UnpackLow(hadd, Vector128<short>.Zero).AsUInt32();

            wide.StoreUnsafe(ref MemoryMarshal.GetReference(dc));
        }
        else
        {
            for (int k = 0; k < 4; k++)
            {
                uint avg = 0;
                for (int y = 0; y < 4; y++)
                {
                    for (int x = 0; x < 4; x++)
                    {
                        avg += input[x + (y * WebpConstants.Bps)];
                    }
                }

                dc[k] = avg;
                input = input[4..]; // go to next 4x4 block.
            }
        }
    }

    /// <summary>
    /// Computes the rounded mean of two samples: (a + b + 1) / 2, rounded down.
    /// </summary>
    /// <param name="a">The first sample.</param>
    /// <param name="b">The second sample.</param>
    /// <returns>The mean.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static byte Avg2(byte a, byte b) => (byte)((a + b + 1) >> 1);

    /// <summary>
    /// Computes the smoothed value of three adjacent samples: (a + 2b + c + 2) / 4, rounded down.
    /// </summary>
    /// <param name="a">The first sample.</param>
    /// <param name="b">The center sample.</param>
    /// <param name="c">The last sample.</param>
    /// <returns>The smoothed sample.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static byte Avg3(byte a, byte b, byte c) => (byte)((a + (2 * b) + c + 2) >> 2);

    /// <summary>
    /// Writes one sample of a block.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="x">The column.</param>
    /// <param name="y">The row.</param>
    /// <param name="v">The sample.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void Dst(Span<byte> dst, int x, int y, byte v) => dst[x + (y * WebpConstants.Bps)] = v;

    /// <summary>
    /// Gets the cost of coding one bit with the boolean entropy coder.
    /// </summary>
    /// <param name="bit">The bit: 0 or not 0.</param>
    /// <param name="proba">The probability of a zero bit, in units of 1 / 256.</param>
    /// <returns>The cost in units of 1 / 256 bit.</returns>
    public static int Vp8BitCost(int bit, byte proba) => bit == 0 ? WebpLookupTables.Vp8EntropyCost[proba] : WebpLookupTables.Vp8EntropyCost[255 - proba];

    /// <summary>
    /// Writes one sample of a 4x4 block.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="x">The column.</param>
    /// <param name="y">The row.</param>
    /// <param name="v">The sample.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void Dst(ref byte dst, int x, int y, byte v) => Unsafe.Add(ref dst, (uint)(x + (y * WebpConstants.Bps))) = v;

    /// <summary>
    /// Reads the left sample of a row of a block.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="y">The row.</param>
    /// <returns>The sample before the row.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static byte Left(ref byte dst, int y) => Unsafe.Add(ref Unsafe.Subtract(ref dst, (nuint)1), (uint)(y * WebpConstants.Bps));

    /// <summary>
    /// Sums the left samples of the first <paramref name="count"/> rows of a block.
    /// </summary>
    /// <remarks>
    /// The left samples are one column with <see cref="WebpConstants.Bps"/> bytes between them. A vector load cannot read a column, so the sum
    /// stays scalar.
    /// </remarks>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="count">The number of rows.</param>
    /// <returns>The sum.</returns>
    private static int SumLeft(ref byte dst, int count)
    {
        int sum = 0;
        for (int y = 0; y < count; y++)
        {
            sum += Left(ref dst, y);
        }

        return sum;
    }

    /// <summary>
    /// Sums the 16 top samples of a block.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <returns>The sum.</returns>
    private static int SumTop16(ref byte dst)
    {
        ref byte top = ref Unsafe.Subtract(ref dst, (nuint)WebpConstants.Bps);
        if (Vector128.IsHardwareAccelerated)
        {
            // The sum of the absolute differences from zero is the sum of the samples. Only the total over the lanes is defined.
            return (int)Vector128.Sum(Vector128_.SumAbsoluteDifferences(Vector128.LoadUnsafe(ref top), Vector128<byte>.Zero, Vector128<uint>.Zero));
        }

        int sum = 0;
        for (nuint x = 0; x < 16; x++)
        {
            sum += Unsafe.Add(ref top, x);
        }

        return sum;
    }

    /// <summary>
    /// Sums the 8 top samples of a block.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <returns>The sum.</returns>
    private static int SumTop8(ref byte dst)
    {
        ref byte top = ref Unsafe.Subtract(ref dst, (nuint)WebpConstants.Bps);
        if (Vector128.IsHardwareAccelerated)
        {
            // The sum of the absolute differences of bytes 0 to 7 from zero is the sum of the 8 samples.
            return (int)Vector128_.SumAbsoluteDifferencesLow(Load8(ref top), Vector128<byte>.Zero).ToScalar();
        }

        int sum = 0;
        for (nuint x = 0; x < 8; x++)
        {
            sum += Unsafe.Add(ref top, x);
        }

        return sum;
    }

    /// <summary>
    /// Fills the 16 rows of a 16x16 block with one value.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="value">The value.</param>
    private static void Fill16(ref byte dst, byte value)
    {
        for (nuint y = 0; y < 16; y++)
        {
            FillRow16(ref Unsafe.Add(ref dst, y * WebpConstants.Bps), value);
        }
    }

    /// <summary>
    /// Fills the 8 rows of an 8x8 block with one value.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="value">The value.</param>
    private static void Fill8(ref byte dst, byte value)
    {
        ulong row = 0x0101010101010101UL * value;
        for (nuint y = 0; y < 8; y++)
        {
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, y * WebpConstants.Bps), row);
        }
    }

    /// <summary>
    /// Fills the first 16 samples of a row with one value.
    /// </summary>
    /// <param name="row">The first sample of the row.</param>
    /// <param name="value">The value.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void FillRow16(ref byte row, byte value)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            Vector128.Create(value).StoreUnsafe(ref row);
            return;
        }

        ulong values = 0x0101010101010101UL * value;
        Unsafe.WriteUnaligned(ref row, values);
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref row, (nuint)8), values);
    }

    /// <summary>
    /// Writes one 4-sample row value to each row of a 4x4 block.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="row">The 4 samples, in memory order.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void Store4Rows(ref byte dst, uint row)
    {
        Unsafe.WriteUnaligned(ref dst, row);
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, (nuint)WebpConstants.Bps), row);
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, (nuint)(2 * WebpConstants.Bps)), row);
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, (nuint)(3 * WebpConstants.Bps)), row);
    }

    /// <summary>
    /// Writes byte lanes 0 to 3 to a row of a 4x4 block.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="y">The row.</param>
    /// <param name="samples">The samples in lanes 0 to 3.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void StoreRow(ref byte dst, int y, Vector128<byte> samples)
        => Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, (uint)(y * WebpConstants.Bps)), samples.AsUInt32().ToScalar());

    /// <summary>
    /// Loads 8 samples to byte lanes 0 to 7. The other lanes are 0.
    /// </summary>
    /// <param name="source">The first sample.</param>
    /// <returns>The samples.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static Vector128<byte> Load8(ref byte source) => Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(ref source)).AsByte();

    /// <summary>
    /// Computes Avg3 in each byte lane: (a + 2b + c + 2) / 4, rounded down.
    /// </summary>
    /// <remarks>
    /// <see cref="Vector128_.Average(Vector128{byte}, Vector128{byte})"/> gives (a + c + 1) / 2. The low bit of a ^ c is 1 when a + c is odd, so the
    /// subtraction gives (a + c) / 2, rounded down. The second average gives ((a + c) / 2 + b + 1) / 2, which is (a + 2b + c + 2) / 4 for each a, b, c.
    /// </remarks>
    /// <param name="a">The first samples.</param>
    /// <param name="b">The center samples.</param>
    /// <param name="c">The last samples.</param>
    /// <returns>The smoothed samples.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static Vector128<byte> Average3(Vector128<byte> a, Vector128<byte> b, Vector128<byte> c)
    {
        Vector128<byte> ac = Vector128_.Average(a, c) - ((a ^ c) & Vector128<byte>.One);
        return Vector128_.Average(ac, b);
    }

    /// <summary>
    /// Predicts a block with the TrueMotion mode: each sample is clamp(left + top - topLeft). See RFC 6386, section 12.2.
    /// </summary>
    /// <remarks>
    /// The top row widens to 16-bit lanes. Each row adds left - topLeft to it, and the unsigned saturating pack gives the clamp to [0, 255].
    /// </remarks>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="size">The block size: 4, 8 or 16.</param>
    private static void TrueMotion(ref byte dst, int size)
    {
        ref byte top = ref Unsafe.Subtract(ref dst, (nuint)WebpConstants.Bps);
        int topLeft = Unsafe.Subtract(ref top, (nuint)1);
        if (Vector128.IsHardwareAccelerated)
        {
            if (size == 16)
            {
                (Vector128<ushort> low, Vector128<ushort> high) = Vector128.Widen(Vector128.LoadUnsafe(ref top));
                for (nuint y = 0; y < 16; y++)
                {
                    ref byte row = ref Unsafe.Add(ref dst, y * WebpConstants.Bps);
                    Vector128<short> delta = Vector128.Create((short)(Unsafe.Subtract(ref row, (nuint)1) - topLeft));
                    Vector128_.PackUnsignedSaturate(low.AsInt16() + delta, high.AsInt16() + delta).StoreUnsafe(ref row);
                }

                return;
            }

            // Sizes 4 and 8 use the low 8 lanes. The store writes the first size samples of each row.
            Vector128<short> topRow = Vector128.WidenLower(Load8(ref top)).AsInt16();
            for (nuint y = 0; y < (uint)size; y++)
            {
                ref byte row = ref Unsafe.Add(ref dst, y * WebpConstants.Bps);
                Vector128<short> delta = Vector128.Create((short)(Unsafe.Subtract(ref row, (nuint)1) - topLeft));
                Vector128<byte> samples = Vector128_.PackUnsignedSaturate(topRow + delta, topRow + delta);
                if (size == 8)
                {
                    Unsafe.WriteUnaligned(ref row, samples.AsUInt64().ToScalar());
                }
                else
                {
                    Unsafe.WriteUnaligned(ref row, samples.AsUInt32().ToScalar());
                }
            }

            return;
        }

        for (nuint y = 0; y < (uint)size; y++)
        {
            ref byte row = ref Unsafe.Add(ref dst, y * WebpConstants.Bps);
            int delta = Unsafe.Subtract(ref row, (nuint)1) - topLeft;
            for (nuint x = 0; x < (uint)size; x++)
            {
                Unsafe.Add(ref row, x) = Numerics.ClampToByte(Unsafe.Add(ref top, x) + delta);
            }
        }
    }

    /// <summary>
    /// Applies the normal loop filter of an inner edge to <paramref name="size"/> positions along the edge. This is the scalar form.
    /// A position with high edge variance gets the simple filter. Other positions get the filter that changes 2 samples on each side.
    /// </summary>
    /// <remarks>
    /// See RFC 6386, section 15.3.
    /// </remarks>
    /// <param name="p">The first sample after the edge, at the first position.</param>
    /// <param name="hStride">The distance between two samples across the edge.</param>
    /// <param name="vStride">The distance between two positions along the edge.</param>
    /// <param name="size">The number of positions.</param>
    /// <param name="thresh">The edge limit. A position gets the filter when 2 * |p0 - q0| + |p1 - q1| / 2 is at most this value.</param>
    /// <param name="ithresh">The interior limit. A position gets the filter when no difference between adjacent samples on one side is larger.</param>
    /// <param name="hevThresh">The high edge variance threshold for <see cref="Hev"/>.</param>
    private static void FilterLoop24(
        ref byte p,
        nuint hStride,
        nuint vStride,
        int size,
        int thresh,
        int ithresh,
        int hevThresh)
    {
        int thresh2 = (2 * thresh) + 1;
        while (size-- > 0)
        {
            if (NeedsFilter2(ref p, hStride, thresh2, ithresh))
            {
                if (Hev(ref p, hStride, hevThresh))
                {
                    DoFilter2(ref p, hStride);
                }
                else
                {
                    DoFilter4(ref p, hStride);
                }
            }

            p = ref Unsafe.Add(ref p, vStride);
        }
    }

    /// <summary>
    /// Applies the normal loop filter of a macroblock edge to <paramref name="size"/> positions along the edge. This is the scalar form.
    /// A position with high edge variance gets the simple filter. Other positions get the filter that changes 3 samples on each side.
    /// </summary>
    /// <param name="p">The first sample after the edge, at the first position.</param>
    /// <param name="hStride">The distance between two samples across the edge.</param>
    /// <param name="vStride">The distance between two positions along the edge.</param>
    /// <param name="size">The number of positions.</param>
    /// <param name="thresh">The edge limit. A position gets the filter when 2 * |p0 - q0| + |p1 - q1| / 2 is at most this value.</param>
    /// <param name="ithresh">The interior limit. A position gets the filter when no difference between adjacent samples on one side is larger.</param>
    /// <param name="hevThresh">The high edge variance threshold for <see cref="Hev"/>.</param>
    private static void FilterLoop26(
        ref byte p,
        nuint hStride,
        nuint vStride,
        int size,
        int thresh,
        int ithresh,
        int hevThresh)
    {
        int thresh2 = (2 * thresh) + 1;
        while (size-- > 0)
        {
            if (NeedsFilter2(ref p, hStride, thresh2, ithresh))
            {
                if (Hev(ref p, hStride, hevThresh))
                {
                    DoFilter2(ref p, hStride);
                }
                else
                {
                    DoFilter6(ref p, hStride);
                }
            }

            p = ref Unsafe.Add(ref p, vStride);
        }
    }

    /// <summary>
    /// Applies the simple filter to one position: a = 3 * (q0 - p0) + clamp(p1 - q1). p0 gets (a + 3) &gt;&gt; 3 added
    /// and q0 gets (a + 4) &gt;&gt; 3 subtracted, with the clamps of the format.
    /// </summary>
    /// <param name="p">The sample q0, the first sample after the edge.</param>
    /// <param name="step">The distance between two samples across the edge.</param>
    private static void DoFilter2(ref byte p, nuint step)
    {
        // 4 pixels in, 2 pixels out.
        ref byte p0Ref = ref Unsafe.Subtract(ref p, step);
        int p1 = Unsafe.Subtract(ref p0Ref, step);
        int p0 = p0Ref;
        int q0 = p;
        int q1 = Unsafe.Add(ref p, step);
        int a = (3 * (q0 - p0)) + WebpLookupTables.Sclip1(p1 - q1);
        int a1 = WebpLookupTables.Sclip2((a + 4) >> 3);
        int a2 = WebpLookupTables.Sclip2((a + 3) >> 3);
        p0Ref = WebpLookupTables.Clip1(p0 + a2);
        p = WebpLookupTables.Clip1(q0 - a1);
    }

    /// <summary>
    /// Applies the simple filter to the 16 positions in the byte lanes. Only the lanes that pass the edge limit change.
    /// </summary>
    /// <param name="p1">The second samples before the edge.</param>
    /// <param name="p0">The samples before the edge. On return, the filtered samples.</param>
    /// <param name="q0">The samples after the edge. On return, the filtered samples.</param>
    /// <param name="q1">The second samples after the edge.</param>
    /// <param name="thresh">The edge limit. A lane gets the filter when 2 * |p0 - q0| + |p1 - q1| / 2 is at most this value.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void DoFilter2(ref Vector128<byte> p1, ref Vector128<byte> p0, ref Vector128<byte> q0, ref Vector128<byte> q1, int thresh)
    {
        Vector128<byte> signBit = Vector128.Create((byte)0x80);

        // Convert p1/q1 to byte (for GetBaseDelta).
        Vector128<byte> p1s = p1 ^ signBit;
        Vector128<byte> q1s = q1 ^ signBit;
        Vector128<byte> mask = NeedsFilter(p1, p0, q0, q1, thresh);

        // Flip sign.
        p0 ^= signBit;
        q0 ^= signBit;

        Vector128<byte> a = GetBaseDelta(p1s.AsSByte(), p0.AsSByte(), q0.AsSByte(), q1s.AsSByte()).AsByte();

        // Mask filter values we don't care about.
        a &= mask;

        DoSimpleFilter(ref p0, ref q0, a);

        // Flip sign.
        p0 ^= signBit;
        q0 ^= signBit;
    }

    /// <summary>
    /// Applies the inner edge filter to the 16 positions in the byte lanes. Only the lanes set in <paramref name="mask"/> change.
    /// A lane with high edge variance changes p0 and q0, with the p1 - q1 term. Other lanes change p1, p0, q0 and q1, without that term.
    /// </summary>
    /// <param name="p1">The second samples before the edge. On return, the filtered samples.</param>
    /// <param name="p0">The samples before the edge. On return, the filtered samples.</param>
    /// <param name="q0">The samples after the edge. On return, the filtered samples.</param>
    /// <param name="q1">The second samples after the edge. On return, the filtered samples.</param>
    /// <param name="mask">The lanes to filter: 0xFF to filter, 0 to keep.</param>
    /// <param name="tresh">The high edge variance threshold.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void DoFilter4(
        ref Vector128<byte> p1,
        ref Vector128<byte> p0,
        ref Vector128<byte> q0,
        ref Vector128<byte> q1,
        Vector128<byte> mask,
        int tresh)
    {
        // Compute hev mask.
        Vector128<byte> notHev = GetNotHev(ref p1, ref p0, ref q0, ref q1, tresh);

        Vector128<byte> signBit = Vector128.Create((byte)0x80);

        // Convert to signed values.
        p1 ^= signBit;
        p0 ^= signBit;
        q0 ^= signBit;
        q1 ^= signBit;

        Vector128<sbyte> t1 = Vector128.SubtractSaturate(p1.AsSByte(), q1.AsSByte()); // p1 - q1
        t1 = (~notHev & t1.AsByte()).AsSByte(); // hev(p1 - q1)
        Vector128<sbyte> t2 = Vector128.SubtractSaturate(q0.AsSByte(), p0.AsSByte()); // q0 - p0
        t1 = Vector128.AddSaturate(t1, t2); // hev(p1 - q1) + 1 * (q0 - p0)
        t1 = Vector128.AddSaturate(t1, t2); // hev(p1 - q1) + 2 * (q0 - p0)
        t1 = Vector128.AddSaturate(t1, t2); // hev(p1 - q1) + 3 * (q0 - p0)
        t1 = (t1.AsByte() & mask).AsSByte(); // mask filter values we don't care about.

        t2 = Vector128.AddSaturate(t1, Vector128.Create((byte)3).AsSByte());                  // 3 * (q0 - p0) + hev(p1 - q1) + 3
        Vector128<sbyte> t3 = Vector128.AddSaturate(t1, Vector128.Create((byte)4).AsSByte()); // 3 * (q0 - p0) + hev(p1 - q1) + 4
        t2 = SignedShift8b(t2.AsByte()); // (3 * (q0 - p0) + hev(p1 - q1) + 3) >> 3
        t3 = SignedShift8b(t3.AsByte()); // (3 * (q0 - p0) + hev(p1 - q1) + 4) >> 3
        p0 = Vector128.AddSaturate(p0.AsSByte(), t2).AsByte(); // p0 += t2
        q0 = Vector128.SubtractSaturate(q0.AsSByte(), t3).AsByte(); // q0 -= t3
        p0 ^= signBit;
        q0 ^= signBit;

        // This is equivalent to signed (a + 1) >> 1 calculation.
        t2 = t3 + signBit.AsSByte();
        t3 = Vector128_.Average(t2.AsByte(), Vector128<byte>.Zero).AsSByte();
        t3 -= Vector128.Create((sbyte)64);

        t3 = (notHev & t3.AsByte()).AsSByte(); // if !hev
        q1 = Vector128.SubtractSaturate(q1.AsSByte(), t3).AsByte(); // q1 -= t3
        p1 = Vector128.AddSaturate(p1.AsSByte(), t3).AsByte(); // p1 += t3
        p1 = p1.AsByte() ^ signBit;
        q1 = q1.AsByte() ^ signBit;
    }

    /// <summary>
    /// Applies the macroblock edge filter to the 16 positions in the byte lanes. Only the lanes set in <paramref name="mask"/> change.
    /// A lane with high edge variance gets the simple filter on p0 and q0. Other lanes change p2 to q2 with the weights 27, 18 and 9.
    /// </summary>
    /// <param name="p2">The third samples before the edge. On return, the filtered samples.</param>
    /// <param name="p1">The second samples before the edge. On return, the filtered samples.</param>
    /// <param name="p0">The samples before the edge. On return, the filtered samples.</param>
    /// <param name="q0">The samples after the edge. On return, the filtered samples.</param>
    /// <param name="q1">The second samples after the edge. On return, the filtered samples.</param>
    /// <param name="q2">The third samples after the edge. On return, the filtered samples.</param>
    /// <param name="mask">The lanes to filter: 0xFF to filter, 0 to keep.</param>
    /// <param name="tresh">The high edge variance threshold.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void DoFilter6(
        ref Vector128<byte> p2,
        ref Vector128<byte> p1,
        ref Vector128<byte> p0,
        ref Vector128<byte> q0,
        ref Vector128<byte> q1,
        ref Vector128<byte> q2,
        Vector128<byte> mask,
        int tresh)
    {
        // Compute hev mask.
        Vector128<byte> notHev = GetNotHev(ref p1, ref p0, ref q0, ref q1, tresh);

        // Convert to signed values.
        Vector128<byte> signBit = Vector128.Create((byte)0x80);
        p1 ^= signBit;
        p0 ^= signBit;
        q0 ^= signBit;
        q1 ^= signBit;
        p2 ^= signBit;
        q2 ^= signBit;

        Vector128<sbyte> a = GetBaseDelta(p1.AsSByte(), p0.AsSByte(), q0.AsSByte(), q1.AsSByte());

        // Do simple filter on pixels with hev.
        Vector128<byte> m = ~notHev & mask;
        Vector128<byte> f = a.AsByte() & m;
        DoSimpleFilter(ref p0, ref q0, f);

        // Do strong filter on pixels with not hev.
        m = notHev & mask;
        f = a.AsByte() & m;
        Vector128<byte> flow = Vector128_.UnpackLow(Vector128<byte>.Zero, f);
        Vector128<byte> fhigh = Vector128_.UnpackHigh(Vector128<byte>.Zero, f);

        Vector128<short> nine = Vector128.Create((short)0x0900);
        Vector128<short> f9Low = Vector128_.MultiplyHigh(flow.AsInt16(), nine); // Filter (lo) * 9
        Vector128<short> f9High = Vector128_.MultiplyHigh(fhigh.AsInt16(), nine); // Filter (hi) * 9

        Vector128<short> sixtyThree = Vector128.Create((short)63);
        Vector128<short> a2Low = f9Low + sixtyThree; // Filter * 9 + 63
        Vector128<short> a2High = f9High + sixtyThree; // Filter * 9 + 63

        Vector128<short> a1Low = a2Low + f9Low; // Filter * 18 + 63
        Vector128<short> a1High = a2High + f9High; // // Filter * 18 + 63

        Vector128<short> a0Low = a1Low + f9Low; // Filter * 27 + 63
        Vector128<short> a0High = a1High + f9High; // Filter * 27 + 63

        Update2Pixels(ref p2, ref q2, a2Low, a2High);
        Update2Pixels(ref p1, ref q1, a1Low, a1High);
        Update2Pixels(ref p0, ref q0, a0Low, a0High);
    }

    /// <summary>
    /// Adds (fl + 3) &gt;&gt; 3 to p0 and subtracts (fl + 4) &gt;&gt; 3 from q0, in each byte lane with signed saturation.
    /// </summary>
    /// <param name="p0">The samples before the edge, as signed values (sample ^ 0x80). On return, the filtered samples.</param>
    /// <param name="q0">The samples after the edge, as signed values (sample ^ 0x80). On return, the filtered samples.</param>
    /// <param name="fl">The signed filter values. A zero lane does not change the samples.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void DoSimpleFilter(ref Vector128<byte> p0, ref Vector128<byte> q0, Vector128<byte> fl)
    {
        Vector128<sbyte> v3 = Vector128.AddSaturate(fl.AsSByte(), Vector128.Create((byte)3).AsSByte());
        Vector128<sbyte> v4 = Vector128.AddSaturate(fl.AsSByte(), Vector128.Create((byte)4).AsSByte());

        v4 = SignedShift8b(v4.AsByte()).AsSByte(); // v4 >> 3
        v3 = SignedShift8b(v3.AsByte()).AsSByte(); // v3 >> 3
        q0 = Vector128.SubtractSaturate(q0.AsSByte(), v4).AsByte(); // q0 -= v4
        p0 = Vector128.AddSaturate(p0.AsSByte(), v3).AsByte(); // p0 += v3
    }

    /// <summary>
    /// Gets the lanes without high edge variance: the lanes where |p1 - p0| and |q1 - q0| are at most <paramref name="hevThresh"/>.
    /// </summary>
    /// <param name="p1">The second samples before the edge.</param>
    /// <param name="p0">The samples before the edge.</param>
    /// <param name="q0">The samples after the edge.</param>
    /// <param name="q1">The second samples after the edge.</param>
    /// <param name="hevThresh">The high edge variance threshold.</param>
    /// <returns>A mask with 0xFF in the lanes without high edge variance and 0 in the other lanes.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static Vector128<byte> GetNotHev(
        ref Vector128<byte> p1,
        ref Vector128<byte> p0,
        ref Vector128<byte> q0,
        ref Vector128<byte> q1,
        int hevThresh)
    {
        Vector128<byte> t1 = AbsoluteDifference(p1, p0);
        Vector128<byte> t2 = AbsoluteDifference(q1, q0);

        Vector128<byte> h = Vector128.Create((byte)hevThresh);
        Vector128<byte> tMax = Vector128.Max(t1, t2);

        Vector128<byte> tMaxH = Vector128.SubtractSaturate(tMax, h);

        // not_hev <= t1 && not_hev <= t2
        return Vector128.Equals(tMaxH, Vector128<byte>.Zero);
    }

    /// <summary>
    /// Applies the inner edge filter to one position without high edge variance. The filter changes p1, p0, q0 and q1.
    /// </summary>
    /// <param name="p">The sample q0, the first sample after the edge.</param>
    /// <param name="step">The distance between two samples across the edge.</param>
    private static void DoFilter4(ref byte p, nuint step)
    {
        // 4 pixels in, 4 pixels out.
        ref byte p0Ref = ref Unsafe.Subtract(ref p, step);
        ref byte p1Ref = ref Unsafe.Subtract(ref p0Ref, step);
        ref byte q1Ref = ref Unsafe.Add(ref p, step);
        int p1 = p1Ref;
        int p0 = p0Ref;
        int q0 = p;
        int q1 = q1Ref;
        int a = 3 * (q0 - p0);
        int a1 = WebpLookupTables.Sclip2((a + 4) >> 3);
        int a2 = WebpLookupTables.Sclip2((a + 3) >> 3);
        int a3 = (a1 + 1) >> 1;
        p1Ref = WebpLookupTables.Clip1(p1 + a3);
        p0Ref = WebpLookupTables.Clip1(p0 + a2);
        p = WebpLookupTables.Clip1(q0 - a1);
        q1Ref = WebpLookupTables.Clip1(q1 - a3);
    }

    /// <summary>
    /// Applies the macroblock edge filter to one position without high edge variance. The filter changes p2, p1, p0, q0, q1 and q2.
    /// </summary>
    /// <param name="p">The sample q0, the first sample after the edge.</param>
    /// <param name="step">The distance between two samples across the edge.</param>
    private static void DoFilter6(ref byte p, nuint step)
    {
        // 6 pixels in, 6 pixels out.
        ref byte p0Ref = ref Unsafe.Subtract(ref p, step);
        ref byte p1Ref = ref Unsafe.Subtract(ref p0Ref, step);
        ref byte p2Ref = ref Unsafe.Subtract(ref p1Ref, step);
        ref byte q1Ref = ref Unsafe.Add(ref p, step);
        ref byte q2Ref = ref Unsafe.Add(ref q1Ref, step);
        int p2 = p2Ref;
        int p1 = p1Ref;
        int p0 = p0Ref;
        int q0 = p;
        int q1 = q1Ref;
        int q2 = q2Ref;
        int a = WebpLookupTables.Sclip1((3 * (q0 - p0)) + WebpLookupTables.Sclip1(p1 - q1));

        // a is in [-128,127], a1 in [-27,27], a2 in [-18,18] and a3 in [-9,9]
        int a1 = ((27 * a) + 63) >> 7;  // eq. to ((3 * a + 7) * 9) >> 7
        int a2 = ((18 * a) + 63) >> 7;  // eq. to ((2 * a + 7) * 9) >> 7
        int a3 = ((9 * a) + 63) >> 7;  // eq. to ((1 * a + 7) * 9) >> 7
        p2Ref = WebpLookupTables.Clip1(p2 + a3);
        p1Ref = WebpLookupTables.Clip1(p1 + a2);
        p0Ref = WebpLookupTables.Clip1(p0 + a1);
        p = WebpLookupTables.Clip1(q0 - a1);
        q1Ref = WebpLookupTables.Clip1(q1 - a2);
        q2Ref = WebpLookupTables.Clip1(q2 - a3);
    }

    /// <summary>
    /// Returns a value indicating whether one position passes the edge limit: 4 * |p0 - q0| + |p1 - q1| is at most <paramref name="t"/>.
    /// </summary>
    /// <param name="p">The sample q0, the first sample after the edge.</param>
    /// <param name="step">The distance between two samples across the edge.</param>
    /// <param name="t">The limit: 2 * edge limit + 1.</param>
    /// <returns><see langword="true"/> if the position gets the filter; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static bool NeedsFilter(ref byte p, nuint step, int t)
    {
        int p1 = Unsafe.Subtract(ref p, 2 * step);
        int p0 = Unsafe.Subtract(ref p, step);
        int q0 = p;
        int q1 = Unsafe.Add(ref p, step);
        return (4 * WebpLookupTables.Abs0(p0 - q0)) + WebpLookupTables.Abs0(p1 - q1) <= t;
    }

    /// <summary>
    /// Returns a value indicating whether one position passes the edge limit and the interior limit of the normal filter.
    /// </summary>
    /// <param name="p">The sample q0, the first sample after the edge.</param>
    /// <param name="step">The distance between two samples across the edge.</param>
    /// <param name="t">The limit of 4 * |p0 - q0| + |p1 - q1|: 2 * edge limit + 1.</param>
    /// <param name="it">The interior limit: the largest difference between adjacent samples among p3 to p0 and among q0 to q3.</param>
    /// <returns><see langword="true"/> if the position gets the filter; otherwise, <see langword="false"/>.</returns>
    private static bool NeedsFilter2(ref byte p, nuint step, int t, int it)
    {
        int p3 = Unsafe.Subtract(ref p, 4 * step);
        int p2 = Unsafe.Subtract(ref p, 3 * step);
        int p1 = Unsafe.Subtract(ref p, 2 * step);
        int p0 = Unsafe.Subtract(ref p, step);
        int q0 = p;
        int q1 = Unsafe.Add(ref p, step);
        int q2 = Unsafe.Add(ref p, 2 * step);
        int q3 = Unsafe.Add(ref p, 3 * step);
        if ((4 * WebpLookupTables.Abs0(p0 - q0)) + WebpLookupTables.Abs0(p1 - q1) > t)
        {
            return false;
        }

        return WebpLookupTables.Abs0(p3 - p2) <= it && WebpLookupTables.Abs0(p2 - p1) <= it &&
               WebpLookupTables.Abs0(p1 - p0) <= it && WebpLookupTables.Abs0(q3 - q2) <= it &&
               WebpLookupTables.Abs0(q2 - q1) <= it && WebpLookupTables.Abs0(q1 - q0) <= it;
    }

    /// <summary>
    /// Gets the lanes that pass the edge limit: 2 * |p0 - q0| + |p1 - q1| / 2 is at most <paramref name="thresh"/>.
    /// </summary>
    /// <remarks>
    /// The division is an integer division, and the adds saturate at 255. For a threshold below 255, the test is the same as the
    /// scalar test 4 * |p0 - q0| + |p1 - q1| &lt;= 2 * thresh + 1.
    /// </remarks>
    /// <param name="p1">The second samples before the edge.</param>
    /// <param name="p0">The samples before the edge.</param>
    /// <param name="q0">The samples after the edge.</param>
    /// <param name="q1">The second samples after the edge.</param>
    /// <param name="thresh">The edge limit.</param>
    /// <returns>A mask with 0xFF in the lanes that get the filter and 0 in the other lanes.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static Vector128<byte> NeedsFilter(Vector128<byte> p1, Vector128<byte> p0, Vector128<byte> q0, Vector128<byte> q1, int thresh)
    {
        Vector128<byte> mthresh = Vector128.Create((byte)thresh);
        Vector128<byte> t1 = AbsoluteDifference(p1, q1); // abs(p1 - q1)
        Vector128<byte> fe = Vector128.Create((byte)0xFE);
        Vector128<byte> t2 = t1 & fe; // set lsb of each byte to zero.
        Vector128<short> t3 = Vector128.ShiftRightLogical(t2.AsInt16(), 1); // abs(p1 - q1) / 2

        Vector128<byte> t4 = AbsoluteDifference(p0, q0); // abs(p0 - q0)
        Vector128<byte> t5 = Vector128.AddSaturate(t4, t4); // abs(p0 - q0) * 2
        Vector128<byte> t6 = Vector128.AddSaturate(t5.AsByte(), t3.AsByte()); // abs(p0-q0)*2 + abs(p1-q1)/2

        Vector128<byte> t7 = Vector128.SubtractSaturate(t6, mthresh.AsByte()); // mask <= m_thresh

        return Vector128.Equals(t7, Vector128<byte>.Zero);
    }

    /// <summary>
    /// Reads 4 adjacent columns of 16 rows and transposes them: each output holds one column, with row n in byte lane n.
    /// </summary>
    /// <param name="r0">The first sample of row 0.</param>
    /// <param name="r8">The first sample of row 8.</param>
    /// <param name="stride">The distance between two rows.</param>
    /// <param name="p1">Column 0.</param>
    /// <param name="p0">Column 1.</param>
    /// <param name="q0">Column 2.</param>
    /// <param name="q1">Column 3.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void Load16x4(
        ref byte r0,
        ref byte r8,
        nuint stride,
        out Vector128<byte> p1,
        out Vector128<byte> p0,
        out Vector128<byte> q0,
        out Vector128<byte> q1)
    {
        // Assume the pixels around the edge (|) are numbered as follows
        //                00 01 | 02 03
        //                10 11 | 12 13
        //                 ...  |  ...
        //                e0 e1 | e2 e3
        //                f0 f1 | f2 f3
        //
        // r0 is pointing to the 0th row (00)
        // r8 is pointing to the 8th row (80)

        // Load
        // p1 = 71 61 51 41 31 21 11 01 70 60 50 40 30 20 10 00
        // q0 = 73 63 53 43 33 23 13 03 72 62 52 42 32 22 12 02
        // p0 = f1 e1 d1 c1 b1 a1 91 81 f0 e0 d0 c0 b0 a0 90 80
        // q1 = f3 e3 d3 c3 b3 a3 93 83 f2 e2 d2 c2 b2 a2 92 82
        Load8x4(ref r0, stride, out Vector128<byte> t1, out Vector128<byte> t2);
        Load8x4(ref r8, stride, out p0, out q1);

        // p1 = f0 e0 d0 c0 b0 a0 90 80 70 60 50 40 30 20 10 00
        // p0 = f1 e1 d1 c1 b1 a1 91 81 71 61 51 41 31 21 11 01
        // q0 = f2 e2 d2 c2 b2 a2 92 82 72 62 52 42 32 22 12 02
        // q1 = f3 e3 d3 c3 b3 a3 93 83 73 63 53 43 33 23 13 03
        p1 = Vector128_.UnpackLow(t1.AsInt64(), p0.AsInt64()).AsByte();
        p0 = Vector128_.UnpackHigh(t1.AsInt64(), p0.AsInt64()).AsByte();
        q0 = Vector128_.UnpackLow(t2.AsInt64(), q1.AsInt64()).AsByte();
        q1 = Vector128_.UnpackHigh(t2.AsInt64(), q1.AsInt64()).AsByte();
    }

    /// <summary>
    /// Reads 4 adjacent columns of 8 rows and transposes them into two vectors of two columns each.
    /// </summary>
    /// <param name="bRef">The first sample of row 0.</param>
    /// <param name="stride">The distance between two rows.</param>
    /// <param name="p">Column 0 in byte lanes 0 to 7 and column 1 in byte lanes 8 to 15. Lane n of each half is row n.</param>
    /// <param name="q">Column 2 in byte lanes 0 to 7 and column 3 in byte lanes 8 to 15, in the same row order.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void Load8x4(ref byte bRef, nuint stride, out Vector128<byte> p, out Vector128<byte> q)
    {
        // A0 = 63 62 61 60 23 22 21 20 43 42 41 40 03 02 01 00
        // A1 = 73 72 71 70 33 32 31 30 53 52 51 50 13 12 11 10
        uint a00 = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref bRef, 6 * stride));
        uint a01 = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref bRef, 2 * stride));
        uint a02 = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref bRef, 4 * stride));
        uint a03 = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref bRef, 0 * stride));
        Vector128<byte> a0 = Vector128.Create(a03, a02, a01, a00).AsByte();
        uint a10 = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref bRef, 7 * stride));
        uint a11 = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref bRef, 3 * stride));
        uint a12 = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref bRef, 5 * stride));
        uint a13 = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref bRef, 1 * stride));
        Vector128<byte> a1 = Vector128.Create(a13, a12, a11, a10).AsByte();

        // B0 = 53 43 52 42 51 41 50 40 13 03 12 02 11 01 10 00
        // B1 = 73 63 72 62 71 61 70 60 33 23 32 22 31 21 30 20
        Vector128<sbyte> b0 = Vector128_.UnpackLow(a0.AsSByte(), a1.AsSByte());
        Vector128<sbyte> b1 = Vector128_.UnpackHigh(a0.AsSByte(), a1.AsSByte());

        // C0 = 33 23 13 03 32 22 12 02 31 21 11 01 30 20 10 00
        // C1 = 73 63 53 43 72 62 52 42 71 61 51 41 70 60 50 40
        Vector128<short> c0 = Vector128_.UnpackLow(b0.AsInt16(), b1.AsInt16());
        Vector128<short> c1 = Vector128_.UnpackHigh(b0.AsInt16(), b1.AsInt16());

        // *p = 71 61 51 41 31 21 11 01 70 60 50 40 30 20 10 00
        // *q = 73 63 53 43 33 23 13 03 72 62 52 42 32 22 12 02
        p = Vector128_.UnpackLow(c0.AsInt32(), c1.AsInt32()).AsByte();
        q = Vector128_.UnpackHigh(c0.AsInt32(), c1.AsInt32()).AsByte();
    }

    /// <summary>
    /// Transposes 4 columns of 16 rows and writes them back. This is the inverse of <see cref="Load16x4"/>.
    /// </summary>
    /// <param name="p1">Column 0, with row n in byte lane n.</param>
    /// <param name="p0">Column 1, with row n in byte lane n.</param>
    /// <param name="q0">Column 2, with row n in byte lane n.</param>
    /// <param name="q1">Column 3, with row n in byte lane n.</param>
    /// <param name="r0Ref">The first sample of row 0.</param>
    /// <param name="r8Ref">The first sample of row 8.</param>
    /// <param name="stride">The distance between two rows.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void Store16x4(
        Vector128<byte> p1,
        Vector128<byte> p0,
        Vector128<byte> q0,
        Vector128<byte> q1,
        ref byte r0Ref,
        ref byte r8Ref,
        nuint stride)
    {
        // p0 = 71 70 61 60 51 50 41 40 31 30 21 20 11 10 01 00
        // p1 = f1 f0 e1 e0 d1 d0 c1 c0 b1 b0 a1 a0 91 90 81 80
        Vector128<byte> p0s = Vector128_.UnpackLow(p1, p0);
        Vector128<byte> p1s = Vector128_.UnpackHigh(p1, p0);

        // q0 = 73 72 63 62 53 52 43 42 33 32 23 22 13 12 03 02
        // q1 = f3 f2 e3 e2 d3 d2 c3 c2 b3 b2 a3 a2 93 92 83 82
        Vector128<byte> q0s = Vector128_.UnpackLow(q0, q1);
        Vector128<byte> q1s = Vector128_.UnpackHigh(q0, q1);

        // p0 = 33 32 31 30 23 22 21 20 13 12 11 10 03 02 01 00
        // q0 = 73 72 71 70 63 62 61 60 53 52 51 50 43 42 41 40
        Vector128<byte> t1 = p0s;
        p0s = Vector128_.UnpackLow(t1.AsInt16(), q0s.AsInt16()).AsByte();
        q0s = Vector128_.UnpackHigh(t1.AsInt16(), q0s.AsInt16()).AsByte();

        // p1 = b3 b2 b1 b0 a3 a2 a1 a0 93 92 91 90 83 82 81 80
        // q1 = f3 f2 f1 f0 e3 e2 e1 e0 d3 d2 d1 d0 c3 c2 c1 c0
        t1 = p1s;
        p1s = Vector128_.UnpackLow(t1.AsInt16(), q1s.AsInt16()).AsByte();
        q1s = Vector128_.UnpackHigh(t1.AsInt16(), q1s.AsInt16()).AsByte();

        Store4x4(p0s, ref r0Ref, stride);
        Store4x4(q0s, ref Unsafe.Add(ref r0Ref, 4 * stride), stride);

        Store4x4(p1s, ref r8Ref, stride);
        Store4x4(q1s, ref Unsafe.Add(ref r8Ref, 4 * stride), stride);
    }

    /// <summary>
    /// Writes the four 32-bit lanes of a vector to 4 rows: lane n goes to row n.
    /// </summary>
    /// <param name="x">The 4 rows of 4 samples.</param>
    /// <param name="dstRef">The first sample of row 0.</param>
    /// <param name="stride">The distance between two rows.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void Store4x4(Vector128<byte> x, ref byte dstRef, nuint stride)
    {
        // Each 32-bit lane holds one row of 4 samples. A lane extract is one instruction on SSE4.1 and Arm64,
        // so the rows are stored without the byte shifts of a loop.
        Vector128<int> rows = x.AsInt32();
        Unsafe.WriteUnaligned(ref dstRef, rows.ToScalar());
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRef, stride), rows.GetElement(1));
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRef, stride * 2), rows.GetElement(2));
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRef, stride * 3), rows.GetElement(3));
    }

    /// <summary>
    /// Computes the base filter value p1 - q1 + 3 * (q0 - p0) in each byte lane, with signed saturation after each step.
    /// </summary>
    /// <param name="p1">The second samples before the edge, as signed values.</param>
    /// <param name="p0">The samples before the edge, as signed values.</param>
    /// <param name="q0">The samples after the edge, as signed values.</param>
    /// <param name="q1">The second samples after the edge, as signed values.</param>
    /// <returns>The base filter values.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static Vector128<sbyte> GetBaseDelta(Vector128<sbyte> p1, Vector128<sbyte> p0, Vector128<sbyte> q0, Vector128<sbyte> q1)
    {
        // Beware of addition order, for saturation!
        Vector128<sbyte> p1q1 = Vector128.SubtractSaturate(p1, q1); // p1 - q1
        Vector128<sbyte> q0p0 = Vector128.SubtractSaturate(q0, p0); // q0 - p0
        Vector128<sbyte> s1 = Vector128.AddSaturate(p1q1, q0p0); // p1 - q1 + 1 * (q0 - p0)
        Vector128<sbyte> s2 = Vector128.AddSaturate(q0p0, s1); // p1 - q1 + 2 * (q0 - p0)
        return Vector128.AddSaturate(q0p0, s2); // p1 - q1 + 3 * (q0 - p0)
    }

    /// <summary>
    /// Shifts each signed byte lane right by 3 bits, with sign extension.
    /// </summary>
    /// <param name="x">The signed values.</param>
    /// <returns>The shifted values.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static Vector128<sbyte> SignedShift8b(Vector128<byte> x)
    {
        Vector128<byte> low0 = Vector128_.UnpackLow(Vector128<byte>.Zero, x);
        Vector128<byte> high0 = Vector128_.UnpackHigh(Vector128<byte>.Zero, x);
        Vector128<short> low1 = Vector128.ShiftRightArithmetic(low0.AsInt16(), 3 + 8);
        Vector128<short> high1 = Vector128.ShiftRightArithmetic(high0.AsInt16(), 3 + 8);

        return Vector128.NarrowWithSaturation(low1, high1);
    }

    /// <summary>
    /// Gets the lanes that pass the interior limit and the edge limit of the normal filter.
    /// </summary>
    /// <param name="p1">The second samples before the edge.</param>
    /// <param name="p0">The samples before the edge.</param>
    /// <param name="q0">The samples after the edge.</param>
    /// <param name="q1">The second samples after the edge.</param>
    /// <param name="thresh">The edge limit.</param>
    /// <param name="ithresh">The interior limit.</param>
    /// <param name="mask">
    /// On input, the largest difference between adjacent samples on each side of the edge, for each lane.
    /// On return, 0xFF in the lanes that get the filter and 0 in the other lanes.
    /// </param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void ComplexMask(
        Vector128<byte> p1,
        Vector128<byte> p0,
        Vector128<byte> q0,
        Vector128<byte> q1,
        int thresh,
        int ithresh,
        ref Vector128<byte> mask)
    {
        Vector128<byte> it = Vector128.Create((byte)ithresh);
        Vector128<byte> diff = Vector128.SubtractSaturate(mask, it);
        Vector128<byte> threshMask = Vector128.Equals(diff, Vector128<byte>.Zero);
        Vector128<byte> filterMask = NeedsFilter(p1, p0, q0, q1, thresh);

        mask = threshMask & filterMask;
    }

    /// <summary>
    /// Adds a filter delta to the samples before the edge and subtracts it from the samples after the edge.
    /// The delta of each lane is its 16-bit value shifted right by 7 bits, with signed saturation.
    /// </summary>
    /// <remarks>
    /// The complex filter uses this step at a macroblock edge: q = q - delta and p = p + delta, with delta = [(a_hi &gt;&gt; 7), (a_lo &gt;&gt; 7)].
    /// The samples are signed on input and unsigned on output, so the step also flips the sign bit.
    /// </remarks>
    /// <param name="pi">The samples before the edge, as signed values. On return, the filtered samples as unsigned values.</param>
    /// <param name="qi">The samples after the edge, as signed values. On return, the filtered samples as unsigned values.</param>
    /// <param name="a0Low">The 16-bit filter values of byte lanes 0 to 7.</param>
    /// <param name="a0High">The 16-bit filter values of byte lanes 8 to 15.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void Update2Pixels(ref Vector128<byte> pi, ref Vector128<byte> qi, Vector128<short> a0Low, Vector128<short> a0High)
    {
        Vector128<byte> signBit = Vector128.Create((byte)0x80);
        Vector128<short> a1Low = Vector128.ShiftRightArithmetic(a0Low, 7);
        Vector128<short> a1High = Vector128.ShiftRightArithmetic(a0High, 7);
        Vector128<sbyte> delta = Vector128.NarrowWithSaturation(a1Low, a1High);
        pi = Vector128.AddSaturate(pi.AsSByte(), delta).AsByte();
        qi = Vector128.SubtractSaturate(qi.AsSByte(), delta).AsByte();
        pi ^= signBit.AsByte();
        qi ^= signBit.AsByte();
    }

    /// <summary>
    /// Loads 8 U samples to byte lanes 0 to 7 and 8 V samples to byte lanes 8 to 15.
    /// </summary>
    /// <param name="uRef">The base U sample.</param>
    /// <param name="vRef">The base V sample.</param>
    /// <param name="offset">The distance of the first sample to load from the base sample, in both planes.</param>
    /// <returns>The U and V samples.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static Vector128<byte> LoadUvEdge(ref byte uRef, ref byte vRef, nuint offset)
    {
        ulong u = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref uRef, offset));
        ulong v = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref vRef, offset));
        return Vector128.Create(u, v).AsByte();
    }

    /// <summary>
    /// Stores byte lanes 0 to 7 as 8 U samples and byte lanes 8 to 15 as 8 V samples. This is the inverse of <see cref="LoadUvEdge"/>.
    /// </summary>
    /// <param name="x">The U and V samples.</param>
    /// <param name="uRef">The base U sample.</param>
    /// <param name="vRef">The base V sample.</param>
    /// <param name="offset">The distance of the first sample to store from the base sample, in both planes.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void StoreUv(Vector128<byte> x, ref byte uRef, ref byte vRef, nuint offset)
    {
        Vector128<ulong> rows = x.AsUInt64();
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref uRef, offset), rows.ToScalar());
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref vRef, offset), rows.GetElement(1));
    }

    /// <summary>
    /// Computes |p - q| in each unsigned byte lane.
    /// </summary>
    /// <param name="p">The first samples.</param>
    /// <param name="q">The second samples.</param>
    /// <returns>The absolute differences.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static Vector128<byte> AbsoluteDifference(Vector128<byte> p, Vector128<byte> q)
        => Vector128.SubtractSaturate(q, p) | Vector128.SubtractSaturate(p, q);

    /// <summary>
    /// Returns a value indicating whether one position has high edge variance: |p1 - p0| or |q1 - q0| is larger than <paramref name="thresh"/>.
    /// </summary>
    /// <param name="p">The sample q0, the first sample after the edge.</param>
    /// <param name="step">The distance between two samples across the edge.</param>
    /// <param name="thresh">The high edge variance threshold.</param>
    /// <returns><see langword="true"/> if the position has high edge variance; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static bool Hev(ref byte p, nuint step, int thresh)
    {
        int p1 = Unsafe.Subtract(ref p, 2 * step);
        int p0 = Unsafe.Subtract(ref p, step);
        int q0 = p;
        int q1 = Unsafe.Add(ref p, step);
        return WebpLookupTables.Abs0(p1 - p0) > thresh || WebpLookupTables.Abs0(q1 - q0) > thresh;
    }

    /// <summary>
    /// Adds values to the samples of a 4x4 block, with the clamp to [0, 255].
    /// </summary>
    /// <remarks>
    /// The four rows load as one vector, row y in 32-bit lane y. The widen gives rows 0 and 1 in the low half and rows 2 and 3 in the high half. The
    /// unsigned saturating pack gives the clamp of <see cref="Numerics.ClampToByte"/>.
    /// </remarks>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="rows01">The values of rows 0 and 1.</param>
    /// <param name="rows23">The values of rows 2 and 3.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void AddToBlock4x4(ref byte dst, Vector128<short> rows01, Vector128<short> rows23)
    {
        ref byte row1 = ref Unsafe.Add(ref dst, (nuint)WebpConstants.Bps);
        ref byte row2 = ref Unsafe.Add(ref dst, (nuint)(2 * WebpConstants.Bps));
        ref byte row3 = ref Unsafe.Add(ref dst, (nuint)(3 * WebpConstants.Bps));
        Vector128<byte> samples = Vector128.Create(
            Unsafe.ReadUnaligned<uint>(ref dst),
            Unsafe.ReadUnaligned<uint>(ref row1),
            Unsafe.ReadUnaligned<uint>(ref row2),
            Unsafe.ReadUnaligned<uint>(ref row3)).AsByte();

        (Vector128<ushort> low, Vector128<ushort> high) = Vector128.Widen(samples);
        Vector128<uint> result = Vector128_.PackUnsignedSaturate(low.AsInt16() + rows01, high.AsInt16() + rows23).AsUInt32();
        Unsafe.WriteUnaligned(ref dst, result.GetElement(0));
        Unsafe.WriteUnaligned(ref row1, result.GetElement(1));
        Unsafe.WriteUnaligned(ref row2, result.GetElement(2));
        Unsafe.WriteUnaligned(ref row3, result.GetElement(3));
    }

    /// <summary>
    /// Adds values to 8 samples of each of two rows, with the clamp to [0, 255].
    /// </summary>
    /// <remarks>
    /// The two rows load as one vector, the first row in bytes 0 to 7 and the second row in bytes 8 to 15. The widen gives the first row in the low
    /// half and the second row in the high half. The unsigned saturating pack gives the clamp of <see cref="Numerics.ClampToByte"/>.
    /// </remarks>
    /// <param name="row0">The first sample of the first row.</param>
    /// <param name="row1">The first sample of the second row.</param>
    /// <param name="values0">The 8 values of the first row.</param>
    /// <param name="values1">The 8 values of the second row.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void AddToRows8(ref byte row0, ref byte row1, Vector128<short> values0, Vector128<short> values1)
    {
        Vector128<byte> samples = Vector128.Create(Unsafe.ReadUnaligned<ulong>(ref row0), Unsafe.ReadUnaligned<ulong>(ref row1)).AsByte();
        (Vector128<ushort> low, Vector128<ushort> high) = Vector128.Widen(samples);
        Vector128<ulong> result = Vector128_.PackUnsignedSaturate(low.AsInt16() + values0, high.AsInt16() + values1).AsUInt64();
        Unsafe.WriteUnaligned(ref row0, result.ToScalar());
        Unsafe.WriteUnaligned(ref row1, result.GetElement(1));
    }

    /// <summary>
    /// Reads one row of 4 coefficients as one 64-bit value.
    /// </summary>
    /// <param name="coefficients">The first coefficient.</param>
    /// <param name="offset">The index of the first coefficient of the row.</param>
    /// <returns>The row: coefficient k is in bits 16k to 16k + 15.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static long ReadCoefficientRow(ref short coefficients, nuint offset)
        => Unsafe.ReadUnaligned<long>(ref Unsafe.As<short, byte>(ref Unsafe.Add(ref coefficients, offset)));

    /// <summary>
    /// Adds v &gt;&gt; 3 to one sample of a block, with the clamp to [0, 255].
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="x">The column.</param>
    /// <param name="y">The row.</param>
    /// <param name="v">The inverse transform value before the descale by 8.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void Store(Span<byte> dst, int x, int y, int v)
    {
        int index = x + (y * WebpConstants.Bps);
        dst[index] = Numerics.ClampToByte(dst[index] + (v >> 3));
    }

    /// <summary>
    /// Adds the values dc + d, dc + c, dc - c and dc - d, each shifted right by 3, to the 4 samples of one row of a 4x4 block.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="y">The row.</param>
    /// <param name="dc">The row term.</param>
    /// <param name="d">The column term of columns 0 and 3.</param>
    /// <param name="c">The column term of columns 1 and 2.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void Store2(Span<byte> dst, int y, int dc, int d, int c)
    {
        Store(dst, 0, y, dc + d);
        Store(dst, 1, y, dc + c);
        Store(dst, 2, y, dc - c);
        Store(dst, 3, y, dc - d);
    }

    /// <summary>
    /// Multiplies a value by sqrt(2) * cos(pi / 8), with the 16.16 fixed-point multiplier 20091 + (1 &lt;&lt; 16).
    /// </summary>
    /// <param name="a">The value.</param>
    /// <returns>((a * 20091) &gt;&gt; 16) + a.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int Mul1(int a) => ((a * 20091) >> 16) + a;

    /// <summary>
    /// Multiplies a value by sqrt(2) * sin(pi / 8), with the 16.16 fixed-point multiplier 35468.
    /// </summary>
    /// <param name="a">The value.</param>
    /// <returns>(a * 35468) &gt;&gt; 16.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int Mul2(int a) => (a * 35468) >> 16;
}
