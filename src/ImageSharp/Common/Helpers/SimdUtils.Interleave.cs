// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using SixLabors.ImageSharp.Common.Helpers;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp;

internal static partial class SimdUtils
{
    /// <summary>
    /// Interleaves sixteen byte pairs without changing their stored bits.
    /// </summary>
    /// <param name="left">The first value of every pair.</param>
    /// <param name="right">The second value of every pair.</param>
    /// <param name="destination">The first of 32 destination bytes.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave2(Vector128<byte> left, Vector128<byte> right, ref byte destination)
    {
        // Each unpack covers the whole register. Low and high halves produce pairs 0..7 and 8..15.
        Vector128_.UnpackLow(left, right).StoreUnsafe(ref destination);
        Vector128_.UnpackHigh(left, right).StoreUnsafe(ref destination, 16U);
    }

    /// <summary>
    /// Interleaves 32 byte pairs without changing their stored bits.
    /// </summary>
    /// <param name="left">The first value of every pair.</param>
    /// <param name="right">The second value of every pair.</param>
    /// <param name="destination">The first of 64 destination bytes.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave2(Vector256<byte> left, Vector256<byte> right, ref byte destination)
    {
        // Unpack operates within 128-bit lanes. Reorder the eight-byte groups first so its low result
        // contains pairs 0..15 and its high result contains pairs 16..31, in complete memory order.
        left = Vector256_.Permute4x64(left.AsInt64(), 0b_11_01_10_00).AsByte();
        right = Vector256_.Permute4x64(right.AsInt64(), 0b_11_01_10_00).AsByte();
        Vector256_.UnpackLow(left, right).StoreUnsafe(ref destination);
        Vector256_.UnpackHigh(left, right).StoreUnsafe(ref destination, 32U);
    }

    /// <summary>
    /// Interleaves 64 byte pairs without changing their stored bits.
    /// </summary>
    /// <param name="left">The first value of every pair.</param>
    /// <param name="right">The second value of every pair.</param>
    /// <param name="destination">The first of 128 destination bytes.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave2(Vector512<byte> left, Vector512<byte> right, ref byte destination)
    {
        // Put consecutive eight-byte groups in the low half of each 128-bit lane before unpacking.
        // The two results then contain the first 32 pairs and the last 32 pairs without a second output shuffle.
        Vector512<long> order = Vector512.Create(0L, 4L, 1L, 5L, 2L, 6L, 3L, 7L);
        left = Vector512.ShuffleNative(left.AsInt64(), order).AsByte();
        right = Vector512.ShuffleNative(right.AsInt64(), order).AsByte();
        Vector512_.UnpackLow(left, right).StoreUnsafe(ref destination);
        Vector512_.UnpackHigh(left, right).StoreUnsafe(ref destination, 64U);
    }

    /// <summary>
    /// Interleaves sixteen values from four byte planes into consecutive quadruples.
    /// </summary>
    /// <param name="x">The first component plane.</param>
    /// <param name="y">The second component plane.</param>
    /// <param name="z">The third component plane.</param>
    /// <param name="w">The fourth component plane.</param>
    /// <param name="destination">The first of 64 destination bytes.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave4(Vector128<byte> x, Vector128<byte> y, Vector128<byte> z, Vector128<byte> w, ref byte destination)
    {
        // Join bytes into XY and ZW pairs, then join those word pairs into complete quadruples.
        // Each store writes four consecutive quadruples; no aligned input or output address is required.
        Vector128<short> xyLow = Vector128_.UnpackLow(x, y).AsInt16();
        Vector128<short> xyHigh = Vector128_.UnpackHigh(x, y).AsInt16();
        Vector128<short> zwLow = Vector128_.UnpackLow(z, w).AsInt16();
        Vector128<short> zwHigh = Vector128_.UnpackHigh(z, w).AsInt16();
        Vector128_.UnpackLow(xyLow, zwLow).AsByte().StoreUnsafe(ref destination);
        Vector128_.UnpackHigh(xyLow, zwLow).AsByte().StoreUnsafe(ref destination, 16U);
        Vector128_.UnpackLow(xyHigh, zwHigh).AsByte().StoreUnsafe(ref destination, 32U);
        Vector128_.UnpackHigh(xyHigh, zwHigh).AsByte().StoreUnsafe(ref destination, 48U);
    }

    /// <summary>
    /// Separates four consecutive integer pairs without changing their stored bits.
    /// </summary>
    /// <param name="lower">The first two pairs.</param>
    /// <param name="upper">The following two pairs.</param>
    /// <param name="even">The first value of every pair, in source order.</param>
    /// <param name="odd">The second value of every pair, in source order.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Deinterleave2(Vector128<int> lower, Vector128<int> upper, out Vector128<int> even, out Vector128<int> odd)
    {
        // Each shuffle places one component's two samples in the low 64 bits. Joining those halves restores the complete source order.
        Vector128<int> lowEven = Vector128.ShuffleNative(lower, Vector128.Create(0, 2, 0, 2));
        Vector128<int> highEven = Vector128.ShuffleNative(upper, Vector128.Create(0, 2, 0, 2));
        Vector128<int> lowOdd = Vector128.ShuffleNative(lower, Vector128.Create(1, 3, 1, 3));
        Vector128<int> highOdd = Vector128.ShuffleNative(upper, Vector128.Create(1, 3, 1, 3));
        even = Vector128.Create(lowEven.GetLower(), highEven.GetLower());
        odd = Vector128.Create(lowOdd.GetLower(), highOdd.GetLower());
    }

    /// <summary>
    /// Separates eight consecutive integer pairs without changing their stored bits.
    /// </summary>
    /// <param name="lower">The first four pairs.</param>
    /// <param name="upper">The following four pairs.</param>
    /// <param name="even">The first value of every pair, in source order.</param>
    /// <param name="odd">The second value of every pair, in source order.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Deinterleave2(Vector256<int> lower, Vector256<int> upper, out Vector256<int> even, out Vector256<int> odd)
    {
        // Indices 0..7 select lower and 8..15 select upper. Full-register selection crosses 128-bit lane boundaries in source order.
        even = Vector256_.PermuteVar8x32x2(lower, Vector256.Create(0, 2, 4, 6, 8, 10, 12, 14), upper);
        odd = Vector256_.PermuteVar8x32x2(lower, Vector256.Create(1, 3, 5, 7, 9, 11, 13, 15), upper);
    }

    /// <summary>
    /// Separates sixteen consecutive integer pairs without changing their stored bits.
    /// </summary>
    /// <param name="lower">The first eight pairs.</param>
    /// <param name="upper">The following eight pairs.</param>
    /// <param name="even">The first value of every pair, in source order.</param>
    /// <param name="odd">The second value of every pair, in source order.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Deinterleave2(Vector512<int> lower, Vector512<int> upper, out Vector512<int> even, out Vector512<int> odd)
    {
        // One native permutation selects each component from the combined 32-word input. The shared helper supplies its portable fallback.
        even = Vector512_.PermuteVar16x32x2(lower, Vector512.Create(0, 2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 22, 24, 26, 28, 30), upper);
        odd = Vector512_.PermuteVar16x32x2(lower, Vector512.Create(1, 3, 5, 7, 9, 11, 13, 15, 17, 19, 21, 23, 25, 27, 29, 31), upper);
    }

    /// <summary>
    /// Interleaves four integer pairs without changing their stored bits.
    /// </summary>
    /// <param name="left">The first value of each pair.</param>
    /// <param name="right">The second value of each pair.</param>
    /// <param name="destination">The first of eight destination integers.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave2(Vector128<int> left, Vector128<int> right, ref int destination)
    {
        Interleave2(left, right, out Vector128<int> lower, out Vector128<int> upper);
        lower.StoreUnsafe(ref destination);
        upper.StoreUnsafe(ref destination, 4U);
    }

    /// <summary>
    /// Interleaves 4 integer pairs into two registers without changing their stored bits.
    /// </summary>
    /// <param name="left">The first value of each pair.</param>
    /// <param name="right">The second value of each pair.</param>
    /// <param name="lower">The first 2 pairs.</param>
    /// <param name="upper">The last 2 pairs.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave2(Vector128<int> left, Vector128<int> right, out Vector128<int> lower, out Vector128<int> upper)
    {
        // The unpacks produce consecutive pairs 0/1 and 2/3.
        lower = Vector128_.UnpackLow(left, right);
        upper = Vector128_.UnpackHigh(left, right);
    }

    /// <summary>
    /// Interleaves eight integer pairs without changing their stored bits.
    /// </summary>
    /// <param name="left">The first value of each pair.</param>
    /// <param name="right">The second value of each pair.</param>
    /// <param name="destination">The first of sixteen destination integers.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave2(Vector256<int> left, Vector256<int> right, ref int destination)
    {
        Interleave2(left, right, out Vector256<int> lower, out Vector256<int> upper);
        lower.StoreUnsafe(ref destination);
        upper.StoreUnsafe(ref destination, 8U);
    }

    /// <summary>
    /// Interleaves 8 integer pairs into two registers without changing their stored bits.
    /// </summary>
    /// <param name="left">The first value of each pair.</param>
    /// <param name="right">The second value of each pair.</param>
    /// <param name="lower">The first 4 pairs.</param>
    /// <param name="upper">The last 4 pairs.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave2(Vector256<int> left, Vector256<int> right, out Vector256<int> lower, out Vector256<int> upper)
    {
        // Unpack works within each 128-bit lane. Join the corresponding halves to recover consecutive pairs.
        Vector256<int> low = Vector256_.UnpackLow(left, right);
        Vector256<int> high = Vector256_.UnpackHigh(left, right);
        lower = Vector256.Create(low.GetLower(), high.GetLower());
        upper = Vector256.Create(low.GetUpper(), high.GetUpper());
    }

    /// <summary>
    /// Interleaves sixteen integer pairs without changing their stored bits.
    /// </summary>
    /// <param name="left">The first value of each pair.</param>
    /// <param name="right">The second value of each pair.</param>
    /// <param name="destination">The first of thirty-two destination integers.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave2(Vector512<int> left, Vector512<int> right, ref int destination)
    {
        Interleave2(left, right, out Vector512<int> lower, out Vector512<int> upper);
        lower.StoreUnsafe(ref destination);
        upper.StoreUnsafe(ref destination, 16U);
    }

    /// <summary>
    /// Interleaves 16 integer pairs into two registers without changing their stored bits.
    /// </summary>
    /// <param name="left">The first value of each pair.</param>
    /// <param name="right">The second value of each pair.</param>
    /// <param name="lower">The first 8 pairs.</param>
    /// <param name="upper">The last 8 pairs.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave2(Vector512<int> left, Vector512<int> right, out Vector512<int> lower, out Vector512<int> upper)
    {
        // Indices 0 through 15 select left, and 16 through 31 select right.
        Vector512<int> lowerOrder = Vector512.Create(0, 16, 1, 17, 2, 18, 3, 19, 4, 20, 5, 21, 6, 22, 7, 23);
        Vector512<int> upperOrder = Vector512.Create(8, 24, 9, 25, 10, 26, 11, 27, 12, 28, 13, 29, 14, 30, 15, 31);
        lower = Vector512_.PermuteVar16x32x2(left, lowerOrder, right);
        upper = Vector512_.PermuteVar16x32x2(left, upperOrder, right);
    }

    /// <summary>
    /// Interleaves four floating-point pairs without changing their stored bits.
    /// </summary>
    /// <param name="left">The first value of each pair.</param>
    /// <param name="right">The second value of each pair.</param>
    /// <param name="destination">The first of eight destination floats.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave2(Vector128<float> left, Vector128<float> right, ref float destination)
        => Interleave2(left.AsInt32(), right.AsInt32(), ref Unsafe.As<float, int>(ref destination));

    /// <summary>
    /// Interleaves eight floating-point pairs without changing their stored bits.
    /// </summary>
    /// <param name="left">The first value of each pair.</param>
    /// <param name="right">The second value of each pair.</param>
    /// <param name="destination">The first of sixteen destination floats.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave2(Vector256<float> left, Vector256<float> right, ref float destination)
        => Interleave2(left.AsInt32(), right.AsInt32(), ref Unsafe.As<float, int>(ref destination));

    /// <summary>
    /// Interleaves sixteen floating-point pairs without changing their stored bits.
    /// </summary>
    /// <param name="left">The first value of each pair.</param>
    /// <param name="right">The second value of each pair.</param>
    /// <param name="destination">The first of thirty-two destination floats.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave2(Vector512<float> left, Vector512<float> right, ref float destination)
        => Interleave2(left.AsInt32(), right.AsInt32(), ref Unsafe.As<float, int>(ref destination));

    /// <summary>
    /// Interleaves two floating-point registers into consecutive pairs.
    /// </summary>
    /// <param name="left">The first value of each pair.</param>
    /// <param name="right">The second value of each pair.</param>
    /// <param name="destination">The first of twice <see cref="Vector{T}.Count"/> destination floats.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave2(Vector<float> left, Vector<float> right, ref float destination)
    {
        // Vector<T>'s register width is fixed by the runtime. These constant size checks leave only the matching store after compilation.
        if (Vector<float>.Count == Vector512<float>.Count)
        {
            Interleave2(left.AsVector512(), right.AsVector512(), ref destination);
        }
        else if (Vector<float>.Count == Vector256<float>.Count)
        {
            Interleave2(left.AsVector256(), right.AsVector256(), ref destination);
        }
        else
        {
            Interleave2(left.AsVector128(), right.AsVector128(), ref destination);
        }
    }

    /// <summary>
    /// Interleaves 32 values from four byte planes into consecutive quadruples.
    /// </summary>
    /// <param name="x">The x component plane.</param>
    /// <param name="y">The y component plane.</param>
    /// <param name="z">The z component plane.</param>
    /// <param name="w">The w component plane.</param>
    /// <param name="destination">The first of 128 destination bytes.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave4(Vector256<byte> x, Vector256<byte> y, Vector256<byte> z, Vector256<byte> w, ref byte destination)
    {
        // Each 32-bit word contains four byte samples. Reorder these words before the two lane-local zips.
        // Put words 0/2/4/6 in the lower 128-bit lane and 1/3/5/7 in the upper lane. Each zip then joins matching pixel groups.
        Vector256<int> order = Vector256.Create(0, 2, 4, 6, 1, 3, 5, 7);
        x = Vector256.ShuffleNative(x.AsInt32(), order).AsByte();
        y = Vector256.ShuffleNative(y.AsInt32(), order).AsByte();
        z = Vector256.ShuffleNative(z.AsInt32(), order).AsByte();
        w = Vector256.ShuffleNative(w.AsInt32(), order).AsByte();

        // The first zip forms XY and ZW pairs. The second zip joins each pair into a complete four-component pixel.
        Vector256<short> xyLow = Vector256_.UnpackLow(x, y).AsInt16();
        Vector256<short> xyHigh = Vector256_.UnpackHigh(x, y).AsInt16();
        Vector256<short> zwLow = Vector256_.UnpackLow(z, w).AsInt16();
        Vector256<short> zwHigh = Vector256_.UnpackHigh(z, w).AsInt16();

        // Four unaligned stores cover the exact output block. The caller supplies only complete groups.
        Vector256_.UnpackLow(xyLow, zwLow).AsByte().StoreUnsafe(ref destination);
        Vector256_.UnpackHigh(xyLow, zwLow).AsByte().StoreUnsafe(ref destination, 32U);
        Vector256_.UnpackLow(xyHigh, zwHigh).AsByte().StoreUnsafe(ref destination, 64U);
        Vector256_.UnpackHigh(xyHigh, zwHigh).AsByte().StoreUnsafe(ref destination, 96U);
    }

    /// <summary>
    /// Interleaves 64 values from four byte planes into consecutive quadruples.
    /// </summary>
    /// <param name="x">The x component plane.</param>
    /// <param name="y">The y component plane.</param>
    /// <param name="z">The z component plane.</param>
    /// <param name="w">The w component plane.</param>
    /// <param name="destination">The first of 256 destination bytes.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave4(Vector512<byte> x, Vector512<byte> y, Vector512<byte> z, Vector512<byte> w, ref byte destination)
    {
        // Form complete pixels within each 128-bit lane, then place those lanes in pixel order.
        // Immediate lane shuffles avoid loading a separate word-permutation mask for each component.
        Vector512<short> xyLow = Vector512_.UnpackLow(x, y).AsInt16();
        Vector512<short> xyHigh = Vector512_.UnpackHigh(x, y).AsInt16();
        Vector512<short> zwLow = Vector512_.UnpackLow(z, w).AsInt16();
        Vector512<short> zwHigh = Vector512_.UnpackHigh(z, w).AsInt16();

        Vector512<int> row0 = Vector512_.UnpackLow(xyLow, zwLow).AsInt32();
        Vector512<int> row1 = Vector512_.UnpackHigh(xyLow, zwLow).AsInt32();
        Vector512<int> row2 = Vector512_.UnpackLow(xyHigh, zwHigh).AsInt32();
        Vector512<int> row3 = Vector512_.UnpackHigh(xyHigh, zwHigh).AsInt32();

        StoreInterleaved4(row0, row1, row2, row3, ref destination);
    }

    /// <summary>
    /// Interleaves 16 values from four unsigned word planes into consecutive quadruples.
    /// </summary>
    /// <param name="x">The x component plane.</param>
    /// <param name="y">The y component plane.</param>
    /// <param name="z">The z component plane.</param>
    /// <param name="w">The w component plane.</param>
    /// <param name="destination">The first of 64 destination words.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave4(Vector256<ushort> x, Vector256<ushort> y, Vector256<ushort> z, Vector256<ushort> w, ref ushort destination)
    {
        // Each 32-bit word contains two ushort samples. Reorder these words before the two lane-local zips.
        // Put words 0/2/4/6 in the lower 128-bit lane and 1/3/5/7 in the upper lane. Each zip then joins matching pixel groups.
        Vector256<int> order = Vector256.Create(0, 2, 4, 6, 1, 3, 5, 7);
        x = Vector256.ShuffleNative(x.AsInt32(), order).AsUInt16();
        y = Vector256.ShuffleNative(y.AsInt32(), order).AsUInt16();
        z = Vector256.ShuffleNative(z.AsInt32(), order).AsUInt16();
        w = Vector256.ShuffleNative(w.AsInt32(), order).AsUInt16();

        // The first zip forms XY and ZW pairs. The second zip joins each pair into a complete four-component pixel.
        Vector256<int> xyLow = Vector256_.UnpackLow(x.AsInt16(), y.AsInt16()).AsInt32();
        Vector256<int> xyHigh = Vector256_.UnpackHigh(x.AsInt16(), y.AsInt16()).AsInt32();
        Vector256<int> zwLow = Vector256_.UnpackLow(z.AsInt16(), w.AsInt16()).AsInt32();
        Vector256<int> zwHigh = Vector256_.UnpackHigh(z.AsInt16(), w.AsInt16()).AsInt32();

        // Four unaligned stores cover the exact output block. The caller supplies only complete groups.
        Vector256_.UnpackLow(xyLow, zwLow).AsUInt16().StoreUnsafe(ref destination);
        Vector256_.UnpackHigh(xyLow, zwLow).AsUInt16().StoreUnsafe(ref destination, 16U);
        Vector256_.UnpackLow(xyHigh, zwHigh).AsUInt16().StoreUnsafe(ref destination, 32U);
        Vector256_.UnpackHigh(xyHigh, zwHigh).AsUInt16().StoreUnsafe(ref destination, 48U);
    }

    /// <summary>
    /// Interleaves 32 values from four unsigned word planes into consecutive quadruples.
    /// </summary>
    /// <param name="x">The x component plane.</param>
    /// <param name="y">The y component plane.</param>
    /// <param name="z">The z component plane.</param>
    /// <param name="w">The w component plane.</param>
    /// <param name="destination">The first of 128 destination words.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave4(Vector512<ushort> x, Vector512<ushort> y, Vector512<ushort> z, Vector512<ushort> w, ref ushort destination)
    {
        // Form complete pixels within each 128-bit lane, then place those lanes in pixel order.
        // Immediate lane shuffles avoid loading a separate word-permutation mask for each component.
        Vector512<int> xyLow = Vector512_.UnpackLow(x.AsInt16(), y.AsInt16()).AsInt32();
        Vector512<int> xyHigh = Vector512_.UnpackHigh(x.AsInt16(), y.AsInt16()).AsInt32();
        Vector512<int> zwLow = Vector512_.UnpackLow(z.AsInt16(), w.AsInt16()).AsInt32();
        Vector512<int> zwHigh = Vector512_.UnpackHigh(z.AsInt16(), w.AsInt16()).AsInt32();

        Vector512<int> row0 = Vector512_.UnpackLow(xyLow, zwLow).AsInt32();
        Vector512<int> row1 = Vector512_.UnpackHigh(xyLow, zwLow).AsInt32();
        Vector512<int> row2 = Vector512_.UnpackLow(xyHigh, zwHigh).AsInt32();
        Vector512<int> row3 = Vector512_.UnpackHigh(xyHigh, zwHigh).AsInt32();

        StoreInterleaved4(row0, row1, row2, row3, ref Unsafe.As<ushort, byte>(ref destination));
    }

    /// <summary>
    /// Interleaves 8 unsigned word triples without changing their stored bits.
    /// </summary>
    /// <param name="x">The x component plane.</param>
    /// <param name="y">The y component plane.</param>
    /// <param name="z">The z component plane.</param>
    /// <param name="destination">The first of 24 destination words.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave3(Vector128<ushort> x, Vector128<ushort> y, Vector128<ushort> z, ref ushort destination)
    {
        // Eight R, G and B lanes become 24 words: R0 G0 B0 R1 G1 B1, continuing through R7 G7 B7.
        // Each shuffle places one channel in its output slots. Index 8 must produce zero, so these word shuffles need Shuffle's range handling.
        Vector128<ushort> first = Vector128.Shuffle(x, Vector128.Create((ushort)0, 8, 8, 1, 8, 8, 2, 8)) |
            Vector128.Shuffle(y, Vector128.Create((ushort)8, 0, 8, 8, 1, 8, 8, 2)) |
            Vector128.Shuffle(z, Vector128.Create((ushort)8, 8, 0, 8, 8, 1, 8, 8));

        Vector128<ushort> second = Vector128.Shuffle(x, Vector128.Create((ushort)8, 3, 8, 8, 4, 8, 8, 5)) |
            Vector128.Shuffle(y, Vector128.Create((ushort)8, 8, 3, 8, 8, 4, 8, 8)) |
            Vector128.Shuffle(z, Vector128.Create((ushort)2, 8, 8, 3, 8, 8, 4, 8));

        Vector128<ushort> third = Vector128.Shuffle(x, Vector128.Create((ushort)8, 8, 6, 8, 8, 7, 8, 8)) |
            Vector128.Shuffle(y, Vector128.Create((ushort)5, 8, 8, 6, 8, 8, 7, 8)) |
            Vector128.Shuffle(z, Vector128.Create((ushort)8, 5, 8, 8, 6, 8, 8, 7));

        first.StoreUnsafe(ref destination);
        second.StoreUnsafe(ref destination, 8);
        third.StoreUnsafe(ref destination, 16);
    }

    /// <summary>
    /// Interleaves 16 unsigned word triples without changing their stored bits.
    /// </summary>
    /// <param name="x">The x component plane.</param>
    /// <param name="y">The y component plane.</param>
    /// <param name="z">The z component plane.</param>
    /// <param name="destination">The first of 48 destination words.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave3(Vector256<ushort> x, Vector256<ushort> y, Vector256<ushort> z, ref ushort destination)
    {
        // Pair adjacent samples in each 32-bit word. These three words encode two complete triples:
        // [X0 Y0], [Z0 X1], [Y1 Z1]. The shared word interleave writes those pairs in pixel order.
        Vector256<uint> low = Vector256.Create((uint)ushort.MaxValue);
        Vector256<uint> first = (x.AsUInt32() & low) | (y.AsUInt32() << 16);
        Vector256<uint> second = (z.AsUInt32() & low) | (x.AsUInt32() & ~low);
        Vector256<uint> third = (y.AsUInt32() >> 16) | (z.AsUInt32() & ~low);
        Interleave3(first.AsSingle(), second.AsSingle(), third.AsSingle(), ref Unsafe.As<ushort, float>(ref destination));
    }

    /// <summary>
    /// Interleaves 32 unsigned word triples without changing their stored bits.
    /// </summary>
    /// <param name="x">The x component plane.</param>
    /// <param name="y">The y component plane.</param>
    /// <param name="z">The z component plane.</param>
    /// <param name="destination">The first of 96 destination words.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave3(Vector512<ushort> x, Vector512<ushort> y, Vector512<ushort> z, ref ushort destination)
    {
        // Pair adjacent samples in each 32-bit word. These three words encode two complete triples:
        // [X0 Y0], [Z0 X1], [Y1 Z1]. The shared word interleave writes those pairs in pixel order.
        Vector512<uint> low = Vector512.Create((uint)ushort.MaxValue);
        Vector512<uint> first = (x.AsUInt32() & low) | (y.AsUInt32() << 16);
        Vector512<uint> second = (z.AsUInt32() & low) | (x.AsUInt32() & ~low);
        Vector512<uint> third = (y.AsUInt32() >> 16) | (z.AsUInt32() & ~low);
        Interleave3(first.AsSingle(), second.AsSingle(), third.AsSingle(), ref Unsafe.As<ushort, float>(ref destination));
    }

    /// <summary>
    /// Deinterleaves four packed unsigned word triples without reading beyond the group.
    /// </summary>
    /// <param name="packed">The complete source triples.</param>
    /// <param name="index">The first of four triples to read.</param>
    /// <param name="x">The first components.</param>
    /// <param name="y">The second components.</param>
    /// <param name="z">The third components.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Deinterleave3(ReadOnlySpan<ushort> packed, int index, out Vector64<ushort> x, out Vector64<ushort> y, out Vector64<ushort> z)
    {
        ref byte first = ref Unsafe.As<ushort, byte>(ref MemoryMarshal.GetReference(packed));
        nuint offset = (uint)index * 6;

        // Four word triples occupy twenty-four bytes. The second load contains only the final eight bytes.
        // Index 128 has the native byte-shuffle zeroing bit set; OR joins the disjoint contributions.
        Vector128<byte> lower = Vector128.LoadUnsafe(ref first, offset);
        Vector128<byte> upper = Vector64.LoadUnsafe(ref first, offset + 16U).ToVector128();
        x = (Vector128.ShuffleNative(lower, Vector128.Create(0, 1, 6, 7, 12, 13, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128)) |
            Vector128.ShuffleNative(
                upper,
                Vector128.Create(128, 128, 128, 128, 128, 128, 2, 3, 128, 128, 128, 128, 128, 128, 128, 128))).AsUInt16().GetLower();

        y = (Vector128.ShuffleNative(lower, Vector128.Create(2, 3, 8, 9, 14, 15, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128)) |
            Vector128.ShuffleNative(
                upper,
                Vector128.Create(128, 128, 128, 128, 128, 128, 4, 5, 128, 128, 128, 128, 128, 128, 128, 128))).AsUInt16().GetLower();

        z = (Vector128.ShuffleNative(lower, Vector128.Create(4, 5, 10, 11, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128)) |
            Vector128.ShuffleNative(
                upper,
                Vector128.Create(128, 128, 128, 128, 0, 1, 6, 7, 128, 128, 128, 128, 128, 128, 128, 128))).AsUInt16().GetLower();
    }

    /// <summary>
    /// Deinterleaves 8 packed unsigned word triples without changing their stored bits.
    /// </summary>
    /// <param name="packed">The complete source triples.</param>
    /// <param name="index">The first of 8 triples to read.</param>
    /// <param name="x">The first components.</param>
    /// <param name="y">The second components.</param>
    /// <param name="z">The third components.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Deinterleave3(ReadOnlySpan<ushort> packed, int index, out Vector128<ushort> x, out Vector128<ushort> y, out Vector128<ushort> z)
    {
        // Each pair of triples occupies three 32-bit words: [X0 Y0], [Z0 X1], [Y1 Z1].
        // Deinterleave those words first, then combine their low and high halves into consecutive component samples.
        Deinterleave3(
            MemoryMarshal.Cast<ushort, Vector3>(packed[(index * 3)..]),
            0,
            out Vector128<float> first,
            out Vector128<float> second,
            out Vector128<float> third);

        Vector128<uint> low = Vector128.Create((uint)ushort.MaxValue);
        x = ((first.AsUInt32() & low) | (second.AsUInt32() & ~low)).AsUInt16();
        y = ((first.AsUInt32() >> 16) | (third.AsUInt32() << 16)).AsUInt16();
        z = ((second.AsUInt32() & low) | (third.AsUInt32() & ~low)).AsUInt16();
    }

    /// <summary>
    /// Deinterleaves 16 packed unsigned word triples without changing their stored bits.
    /// </summary>
    /// <param name="packed">The complete source triples.</param>
    /// <param name="index">The first of 16 triples to read.</param>
    /// <param name="x">The first components.</param>
    /// <param name="y">The second components.</param>
    /// <param name="z">The third components.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Deinterleave3(ReadOnlySpan<ushort> packed, int index, out Vector256<ushort> x, out Vector256<ushort> y, out Vector256<ushort> z)
    {
        // Each pair of triples occupies three 32-bit words: [X0 Y0], [Z0 X1], [Y1 Z1].
        // Deinterleave those words first, then combine their low and high halves into consecutive component samples.
        Deinterleave3(
            MemoryMarshal.Cast<ushort, Vector3>(packed[(index * 3)..]),
            0,
            out Vector256<float> first,
            out Vector256<float> second,
            out Vector256<float> third);

        Vector256<uint> low = Vector256.Create((uint)ushort.MaxValue);
        x = ((first.AsUInt32() & low) | (second.AsUInt32() & ~low)).AsUInt16();
        y = ((first.AsUInt32() >> 16) | (third.AsUInt32() << 16)).AsUInt16();
        z = ((second.AsUInt32() & low) | (third.AsUInt32() & ~low)).AsUInt16();
    }

    /// <summary>
    /// Deinterleaves eight packed byte triples into three byte registers.
    /// </summary>
    /// <param name="packed">At least eight complete triples.</param>
    /// <param name="index">The first triple to read.</param>
    /// <param name="x">The eight first components.</param>
    /// <param name="y">The eight second components.</param>
    /// <param name="z">The eight third components.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Deinterleave3(ReadOnlySpan<byte> packed, int index, out Vector64<byte> x, out Vector64<byte> y, out Vector64<byte> z)
    {
        ref byte first = ref MemoryMarshal.GetReference(packed);
        nuint offset = (uint)index * 3;

        // Eight triples occupy twenty-four bytes. Overlapping sixteen-byte loads at offsets zero and eight
        // stay inside this group, including at the end of a row. No padded source bytes are required.
        Vector128<byte> p0 = Vector128.LoadUnsafe(ref first, offset);
        Vector128<byte> p1 = Vector128.LoadUnsafe(ref first, offset + 8U);

        // The first load supplies components for pixels 0..3; the second supplies pixels 4..7.
        // Index 255 clears the other contribution's slots. Only the eight completed low bytes are returned.
        x = (Vector128.ShuffleNative(p0, Vector128.Create(0, 3, 6, 9, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255)) |
            Vector128.ShuffleNative(p1, Vector128.Create(255, 255, 255, 255, 4, 7, 10, 13, 255, 255, 255, 255, 255, 255, 255, 255))).GetLower();

        y = (Vector128.ShuffleNative(p0, Vector128.Create(1, 4, 7, 10, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255)) |
            Vector128.ShuffleNative(p1, Vector128.Create(255, 255, 255, 255, 5, 8, 11, 14, 255, 255, 255, 255, 255, 255, 255, 255))).GetLower();

        z = (Vector128.ShuffleNative(p0, Vector128.Create(2, 5, 8, 11, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255)) |
            Vector128.ShuffleNative(p1, Vector128.Create(255, 255, 255, 255, 6, 9, 12, 15, 255, 255, 255, 255, 255, 255, 255, 255))).GetLower();
    }

    /// <summary>
    /// Deinterleaves sixteen packed byte triples into three byte registers.
    /// </summary>
    /// <param name="packed">At least sixteen complete triples.</param>
    /// <param name="index">The first triple to read.</param>
    /// <param name="x">The sixteen first components.</param>
    /// <param name="y">The sixteen second components.</param>
    /// <param name="z">The sixteen third components.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Deinterleave3(ReadOnlySpan<byte> packed, int index, out Vector128<byte> x, out Vector128<byte> y, out Vector128<byte> z)
    {
        ref byte first = ref MemoryMarshal.GetReference(packed);
        nuint offset = (uint)index * 3;

        // Three exact sixteen-byte loads cover sixteen triples, including the group at the end of a row.
        // The register boundaries fall inside triples, so each channel receives bytes from all three registers.
        Vector128<byte> p0 = Vector128.LoadUnsafe(ref first, offset);
        Vector128<byte> p1 = Vector128.LoadUnsafe(ref first, offset + 16U);
        Vector128<byte> p2 = Vector128.LoadUnsafe(ref first, offset + 32U);

        // Output lane i selects source byte 3*i for X, 3*i+1 for Y, and 3*i+2 for Z.
        // Index 255 clears slots supplied by another register. Their disjoint contributions combine with OR.
        x = Vector128.ShuffleNative(p0, Vector128.Create(0, 3, 6, 9, 12, 15, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255)) |
            Vector128.ShuffleNative(p1, Vector128.Create(255, 255, 255, 255, 255, 255, 2, 5, 8, 11, 14, 255, 255, 255, 255, 255)) |
            Vector128.ShuffleNative(p2, Vector128.Create(255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 1, 4, 7, 10, 13));

        y = Vector128.ShuffleNative(p0, Vector128.Create(1, 4, 7, 10, 13, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255)) |
            Vector128.ShuffleNative(p1, Vector128.Create(255, 255, 255, 255, 255, 0, 3, 6, 9, 12, 15, 255, 255, 255, 255, 255)) |
            Vector128.ShuffleNative(p2, Vector128.Create(255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 2, 5, 8, 11, 14));

        z = Vector128.ShuffleNative(p0, Vector128.Create(2, 5, 8, 11, 14, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255)) |
            Vector128.ShuffleNative(p1, Vector128.Create(255, 255, 255, 255, 255, 1, 4, 7, 10, 13, 255, 255, 255, 255, 255, 255)) |
            Vector128.ShuffleNative(p2, Vector128.Create(255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 0, 3, 6, 9, 12, 15));
    }

    /// <summary>
    /// Interleaves four values from each of three component registers into twelve contiguous float words.
    /// </summary>
    /// <param name="x">The four first components.</param>
    /// <param name="y">The four second components.</param>
    /// <param name="z">The four third components.</param>
    /// <param name="destination">The first of twelve destination float words.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave3(Vector128<float> x, Vector128<float> y, Vector128<float> z, ref float destination)
    {
        // Input registers are [X0..X3], [Y0..Y3], and [Z0..Z3]. Transpose needs a
        // fourth row; shifted X supplies [X1 X2 X3 0] so its columns overlap as
        // [Xn Yn Zn Xn+1]. No fourth source component is read.
        Vector128<float> shiftedX = Vector128_.ShiftRightBytesInVector(x.AsByte(), sizeof(float)).AsSingle();
        Transpose4(x, y, z, shiftedX, out Vector128<float> pixel0, out Vector128<float> pixel1, out Vector128<float> pixel2, out Vector128<float> pixel3);

        // Dropping pixel2.X lets Y2 complete [Y1 Z1 X2] from pixel1. Dropping
        // pixel3.X leaves [Y3 Z3] to complete [Z2 X3] from pixel2.
        Vector128<byte> shiftedPixel2 = Vector128_.ShiftRightBytesInVector(pixel2.AsByte(), sizeof(float));
        Vector128<float> packed1 = Vector128_.AlignRight(shiftedPixel2, pixel1.AsByte(), sizeof(float)).AsSingle();
        Vector128<byte> shiftedPixel3 = Vector128_.ShiftRightBytesInVector(pixel3.AsByte(), sizeof(float));
        Vector128<float> packed2 = Vector128_.AlignRight(shiftedPixel3, pixel2.AsByte(), sizeof(float) * 2).AsSingle();

        // Three full-register stores write exactly twelve destination words;
        // this is safe when these four pixels end the packed row.
        ref Vector128<float> first = ref Unsafe.As<float, Vector128<float>>(ref destination);
        first = pixel0;
        Unsafe.Add(ref first, 1) = packed1;
        Unsafe.Add(ref first, 2) = packed2;
    }

    /// <summary>
    /// Interleaves eight values from three component registers into consecutive triples.
    /// </summary>
    /// <param name="x">The eight first components.</param>
    /// <param name="y">The eight second components.</param>
    /// <param name="z">The eight third components.</param>
    /// <param name="destination">The first of twenty-four destination float words.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave3(Vector256<float> x, Vector256<float> y, Vector256<float> z, ref float destination)
    {
        if (Avx512F.VL.IsSupported)
        {
            // Two permutations per output register insert Z into the interleaved X/Y words.
            Vector256<int> xy0 = Vector256_.PermuteVar8x32x2(x.AsInt32(), Vector256.Create(0, 8, 0, 1, 9, 0, 2, 10), y.AsInt32());
            Vector256<int> packed0 = Vector256_.PermuteVar8x32x2(xy0, Vector256.Create(0, 1, 8, 3, 4, 9, 6, 7), z.AsInt32());
            Vector256<int> xy1 = Vector256_.PermuteVar8x32x2(x.AsInt32(), Vector256.Create(0, 3, 11, 0, 4, 12, 0, 5), y.AsInt32());
            Vector256<int> packed1 = Vector256_.PermuteVar8x32x2(xy1, Vector256.Create(10, 1, 2, 11, 4, 5, 12, 7), z.AsInt32());
            Vector256<int> xy2 = Vector256_.PermuteVar8x32x2(x.AsInt32(), Vector256.Create(13, 0, 6, 14, 0, 7, 15, 0), y.AsInt32());
            Vector256<int> packed2 = Vector256_.PermuteVar8x32x2(xy2, Vector256.Create(0, 13, 2, 3, 14, 5, 6, 15), z.AsInt32());

            packed0.AsSingle().StoreUnsafe(ref destination);
            packed1.AsSingle().StoreUnsafe(ref destination, 8U);
            packed2.AsSingle().StoreUnsafe(ref destination, 16U);
            return;
        }

        // AVX2 has no two-source, full-width permute. Pack two four-color groups without emulating that operation.
        // Each half writes twelve words, so the second half starts after the first four complete triples.
        Interleave3(x.GetLower(), y.GetLower(), z.GetLower(), ref destination);
        Interleave3(x.GetUpper(), y.GetUpper(), z.GetUpper(), ref Unsafe.Add(ref destination, 12));
    }

    /// <summary>
    /// Interleaves sixteen values from three component registers into consecutive triples.
    /// </summary>
    /// <param name="x">The sixteen first components.</param>
    /// <param name="y">The sixteen second components.</param>
    /// <param name="z">The sixteen third components.</param>
    /// <param name="destination">The first of forty-eight destination float words.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave3(Vector512<float> x, Vector512<float> y, Vector512<float> z, ref float destination)
    {
        // The output is [X0 Y0 Z0 X1 Y1 Z1 ... X15 Y15 Z15]. Each register holds sixteen words,
        // so the three output registers start at X0, Y5 and Z10. First place X and Y; zero selects X0
        // in positions replaced by Z below. Indices 0..15 select X and 16..31 select Y.
        Vector512<int> xy0 = Vector512_.PermuteVar16x32x2(x.AsInt32(), Vector512.Create(0, 16, 0, 1, 17, 0, 2, 18, 0, 3, 19, 0, 4, 20, 0, 5), y.AsInt32());
        Vector512<int> xy1 = Vector512_.PermuteVar16x32x2(x.AsInt32(), Vector512.Create(21, 0, 6, 22, 0, 7, 23, 0, 8, 24, 0, 9, 25, 0, 10, 26), y.AsInt32());
        Vector512<int> xy2 = Vector512_.PermuteVar16x32x2(x.AsInt32(), Vector512.Create(0, 11, 27, 0, 12, 28, 0, 13, 29, 0, 14, 30, 0, 15, 31, 0), y.AsInt32());

        // Keep the X/Y words by their output position and select Z from the second input at indices 16..31.
        // Three unaligned stores write exactly 48 words. No padding is required after the destination.
        Vector512<int> packed0 = Vector512_.PermuteVar16x32x2(xy0, Vector512.Create(0, 1, 16, 3, 4, 17, 6, 7, 18, 9, 10, 19, 12, 13, 20, 15), z.AsInt32());
        Vector512<int> packed1 = Vector512_.PermuteVar16x32x2(xy1, Vector512.Create(0, 21, 2, 3, 22, 5, 6, 23, 8, 9, 24, 11, 12, 25, 14, 15), z.AsInt32());
        Vector512<int> packed2 = Vector512_.PermuteVar16x32x2(xy2, Vector512.Create(26, 1, 2, 27, 4, 5, 28, 7, 8, 29, 10, 11, 30, 13, 14, 31), z.AsInt32());
        packed0.AsSingle().StoreUnsafe(ref destination);
        packed1.AsSingle().StoreUnsafe(ref destination, 16U);
        packed2.AsSingle().StoreUnsafe(ref destination, 32U);
    }

    /// <summary>
    /// Deinterleaves four packed three-component values into component registers.
    /// </summary>
    /// <param name="packed">The source triples.</param>
    /// <param name="index">The first of four source values.</param>
    /// <param name="x">The four first components.</param>
    /// <param name="y">The four second components.</param>
    /// <param name="z">The four third components.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Deinterleave3(ReadOnlySpan<Vector3> packed, int index, out Vector128<float> x, out Vector128<float> y, out Vector128<float> z)
    {
        ref float first = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector3, float>(packed));
        nuint offset = (uint)index * 3;

        // Each four-float load overlaps the following triple at its X component.
        // The last triple has only three valid floats, so it is padded in a register when it ends the span.
        Vector128<float> pixel0 = Unsafe.As<float, Vector128<float>>(ref Unsafe.Add(ref first, offset));
        Vector128<float> pixel1 = Unsafe.As<float, Vector128<float>>(ref Unsafe.Add(ref first, offset + 3));
        Vector128<float> pixel2 = Unsafe.As<float, Vector128<float>>(ref Unsafe.Add(ref first, offset + 6));
        ref float pixel3First = ref Unsafe.Add(ref first, offset + 9);

        // A fourth full load would include the next triple's first float. At the span end, read only the final three floats.
        Vector128<float> pixel3 = index + 4 < packed.Length
            ? Unsafe.As<float, Vector128<float>>(ref pixel3First)
            : Unsafe.As<float, Vector3>(ref pixel3First).AsVector128();

        Transpose4(pixel0, pixel1, pixel2, pixel3, out x, out y, out z, out _);
    }

    /// <summary>
    /// Deinterleaves eight packed three-component values into component registers.
    /// </summary>
    /// <param name="packed">The source triples.</param>
    /// <param name="index">The first of eight source values.</param>
    /// <param name="x">The eight first components.</param>
    /// <param name="y">The eight second components.</param>
    /// <param name="z">The eight third components.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Deinterleave3(ReadOnlySpan<Vector3> packed, int index, out Vector256<float> x, out Vector256<float> y, out Vector256<float> z)
    {
        if (Avx512F.VL.IsSupported)
        {
            // Three full-width loads cover the exact twenty-four words; native two-source permutations separate the channels.
            ref float first = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector3, float>(packed));
            nuint offset = (uint)index * 3;
            Vector256<float> packed0 = Vector256.LoadUnsafe(ref first, offset);
            Vector256<float> packed1 = Vector256.LoadUnsafe(ref first, offset + 8U);
            Vector256<float> packed2 = Vector256.LoadUnsafe(ref first, offset + 16U);
            Deinterleave3(packed0, packed1, packed2, out x, out y, out z);
            return;
        }

        // Both four-pixel groups are fully loaded before an aliasing caller writes output.
        Deinterleave3(packed, index, out Vector128<float> x0, out Vector128<float> y0, out Vector128<float> z0);
        Deinterleave3(packed, index + 4, out Vector128<float> x1, out Vector128<float> y1, out Vector128<float> z1);
        x = Vector256.Create(x0, x1);
        y = Vector256.Create(y0, y1);
        z = Vector256.Create(z0, z1);
    }

    /// <summary>
    /// Deinterleaves sixteen packed three-component values into component registers.
    /// </summary>
    /// <param name="packed">The source triples.</param>
    /// <param name="index">The first of sixteen source values.</param>
    /// <param name="x">The sixteen first components.</param>
    /// <param name="y">The sixteen second components.</param>
    /// <param name="z">The sixteen third components.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Deinterleave3(ReadOnlySpan<Vector3> packed, int index, out Vector512<float> x, out Vector512<float> y, out Vector512<float> z)
    {
        ref float first = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector3, float>(packed));
        nuint offset = (uint)index * 3;

        // Load all sixteen triples before any caller writes an aliased destination. The three registers
        // start at X0, Y5 and Z10 and cover exactly 48 words, including when this group ends the row.
        Vector512<int> packed0 = Vector512.LoadUnsafe(ref first, offset).AsInt32();
        Vector512<int> packed1 = Vector512.LoadUnsafe(ref first, offset + 16).AsInt32();
        Vector512<int> packed2 = Vector512.LoadUnsafe(ref first, offset + 32).AsInt32();

        Deinterleave3(packed0.AsSingle(), packed1.AsSingle(), packed2.AsSingle(), out x, out y, out z);
    }

    /// <summary>
    /// Deinterleaves 8 complete triples already loaded into three registers.
    /// </summary>
    /// <param name="packed0">The first 8 packed words.</param>
    /// <param name="packed1">The next 8 packed words.</param>
    /// <param name="packed2">The final 8 packed words.</param>
    /// <param name="x">The first components.</param>
    /// <param name="y">The second components.</param>
    /// <param name="z">The third components.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Deinterleave3(
        Vector256<float> packed0,
        Vector256<float> packed1,
        Vector256<float> packed2,
        out Vector256<float> x,
        out Vector256<float> y,
        out Vector256<float> z)
    {
        // The three registers contain eight consecutive triples. Select from the first two, then append the third.
        Vector256<int> x01 = Vector256_.PermuteVar8x32x2(packed0.AsInt32(), Vector256.Create(0, 3, 6, 9, 12, 15, 0, 0), packed1.AsInt32());
        x = Vector256_.PermuteVar8x32x2(x01, Vector256.Create(0, 1, 2, 3, 4, 5, 10, 13), packed2.AsInt32()).AsSingle();
        Vector256<int> y01 = Vector256_.PermuteVar8x32x2(packed0.AsInt32(), Vector256.Create(1, 4, 7, 10, 13, 0, 0, 0), packed1.AsInt32());
        y = Vector256_.PermuteVar8x32x2(y01, Vector256.Create(0, 1, 2, 3, 4, 8, 11, 14), packed2.AsInt32()).AsSingle();
        Vector256<int> z01 = Vector256_.PermuteVar8x32x2(packed0.AsInt32(), Vector256.Create(2, 5, 8, 11, 14, 0, 0, 0), packed1.AsInt32());
        z = Vector256_.PermuteVar8x32x2(z01, Vector256.Create(0, 1, 2, 3, 4, 9, 12, 15), packed2.AsInt32()).AsSingle();
    }

    /// <summary>
    /// Deinterleaves 16 complete triples already loaded into three registers.
    /// </summary>
    /// <param name="packed0">The first 16 packed words.</param>
    /// <param name="packed1">The next 16 packed words.</param>
    /// <param name="packed2">The final 16 packed words.</param>
    /// <param name="x">The first components.</param>
    /// <param name="y">The second components.</param>
    /// <param name="z">The third components.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Deinterleave3(
        Vector512<float> packed0,
        Vector512<float> packed1,
        Vector512<float> packed2,
        out Vector512<float> x,
        out Vector512<float> y,
        out Vector512<float> z)
    {
        // Select each channel from the first two registers. Indices 0..15 select packed0 and 16..31
        // select packed1. Zero selects packed0[0] in positions that the next permute fills from packed2.
        Vector512<int> x01 = Vector512_.PermuteVar16x32x2(
            packed0.AsInt32(),
            Vector512.Create(0, 3, 6, 9, 12, 15, 18, 21, 24, 27, 30, 0, 0, 0, 0, 0),
            packed1.AsInt32());

        Vector512<int> y01 = Vector512_.PermuteVar16x32x2(
            packed0.AsInt32(),
            Vector512.Create(1, 4, 7, 10, 13, 16, 19, 22, 25, 28, 31, 0, 0, 0, 0, 0),
            packed1.AsInt32());

        Vector512<int> z01 = Vector512_.PermuteVar16x32x2(
            packed0.AsInt32(),
            Vector512.Create(2, 5, 8, 11, 14, 17, 20, 23, 26, 29, 0, 0, 0, 0, 0, 0),
            packed1.AsInt32());

        // Retain the first eleven X/Y values and ten Z values, then append their remaining values from packed2.
        // These are only bit permutations; negative values, HDR values and NaN payloads are not changed.
        x = Vector512_.PermuteVar16x32x2(x01, Vector512.Create(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 17, 20, 23, 26, 29), packed2.AsInt32()).AsSingle();
        y = Vector512_.PermuteVar16x32x2(y01, Vector512.Create(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 18, 21, 24, 27, 30), packed2.AsInt32()).AsSingle();
        z = Vector512_.PermuteVar16x32x2(z01, Vector512.Create(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 16, 19, 22, 25, 28, 31), packed2.AsInt32()).AsSingle();
    }

    /// <summary>
    /// Deinterleaves four packed quadruples into four component registers.
    /// </summary>
    /// <param name="packed">The source quadruples.</param>
    /// <param name="index">The first of four source values.</param>
    /// <param name="x">The four first components.</param>
    /// <param name="y">The four second components.</param>
    /// <param name="z">The four third components.</param>
    /// <param name="w">The four fourth components.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Deinterleave4(
        ReadOnlySpan<Vector4> packed,
        int index,
        out Vector128<float> x,
        out Vector128<float> y,
        out Vector128<float> z,
        out Vector128<float> w)
    {
        ref float first = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector4, float>(packed));
        nuint offset = (uint)index * 4;

        // The four rows are complete [X Y Z W] colors. Transposition puts the same component from each color in one register.
        Vector128<float> row0 = Vector128.LoadUnsafe(ref first, offset);
        Vector128<float> row1 = Vector128.LoadUnsafe(ref first, offset + 4);
        Vector128<float> row2 = Vector128.LoadUnsafe(ref first, offset + 8);
        Vector128<float> row3 = Vector128.LoadUnsafe(ref first, offset + 12);
        Transpose4(row0, row1, row2, row3, out x, out y, out z, out w);
    }

    /// <summary>
    /// Deinterleaves eight packed four-component values into component registers.
    /// </summary>
    /// <param name="packed">The source quadruples.</param>
    /// <param name="index">The first of eight source values.</param>
    /// <param name="x">The eight first components.</param>
    /// <param name="y">The eight second components.</param>
    /// <param name="z">The eight third components.</param>
    /// <param name="w">The eight fourth components.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Deinterleave4(
        ReadOnlySpan<Vector4> packed,
        int index,
        out Vector256<float> x,
        out Vector256<float> y,
        out Vector256<float> z,
        out Vector256<float> w)
    {
        ref float first = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector4, float>(packed));
        nuint offset = (uint)index * 4;

        // Four full-width loads cover exactly 8 colors. Read every word before an in-place caller can write output.
        Vector256<float> row0 = Vector256.LoadUnsafe(ref first, offset);
        Vector256<float> row1 = Vector256.LoadUnsafe(ref first, offset + 8);
        Vector256<float> row2 = Vector256.LoadUnsafe(ref first, offset + 16);
        Vector256<float> row3 = Vector256.LoadUnsafe(ref first, offset + 24);
        Deinterleave4(row0, row1, row2, row3, out x, out y, out z, out w);
    }

    /// <summary>
    /// Deinterleaves sixteen packed four-component values into component registers.
    /// </summary>
    /// <param name="packed">The source quadruples.</param>
    /// <param name="index">The first of sixteen source values.</param>
    /// <param name="x">The sixteen first components.</param>
    /// <param name="y">The sixteen second components.</param>
    /// <param name="z">The sixteen third components.</param>
    /// <param name="w">The sixteen fourth components.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Deinterleave4(
        ReadOnlySpan<Vector4> packed,
        int index,
        out Vector512<float> x,
        out Vector512<float> y,
        out Vector512<float> z,
        out Vector512<float> w)
    {
        ref float first = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector4, float>(packed));
        nuint offset = (uint)index * 4;

        // Four full-width loads cover exactly 16 colors. Read every word before an in-place caller can write output.
        Vector512<float> row0 = Vector512.LoadUnsafe(ref first, offset);
        Vector512<float> row1 = Vector512.LoadUnsafe(ref first, offset + 16);
        Vector512<float> row2 = Vector512.LoadUnsafe(ref first, offset + 32);
        Vector512<float> row3 = Vector512.LoadUnsafe(ref first, offset + 48);
        Deinterleave4(row0, row1, row2, row3, out x, out y, out z, out w);
    }

    /// <summary>
    /// Separates 4 consecutive four-component pixels into four component vectors.
    /// </summary>
    /// <param name="row0">The first packed register.</param>
    /// <param name="row1">The second packed register.</param>
    /// <param name="row2">The third packed register.</param>
    /// <param name="row3">The final packed register.</param>
    /// <param name="x">The first components.</param>
    /// <param name="y">The second components.</param>
    /// <param name="z">The third components.</param>
    /// <param name="w">The fourth components.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Deinterleave4(
        Vector128<float> row0,
        Vector128<float> row1,
        Vector128<float> row2,
        Vector128<float> row3,
        out Vector128<float> x,
        out Vector128<float> y,
        out Vector128<float> z,
        out Vector128<float> w)
        => Transpose4(row0, row1, row2, row3, out x, out y, out z, out w);

    /// <summary>
    /// Separates 8 consecutive four-component pixels into four component vectors.
    /// </summary>
    /// <param name="row0">The first packed register.</param>
    /// <param name="row1">The second packed register.</param>
    /// <param name="row2">The third packed register.</param>
    /// <param name="row3">The final packed register.</param>
    /// <param name="x">The first components.</param>
    /// <param name="y">The second components.</param>
    /// <param name="z">The third components.</param>
    /// <param name="w">The fourth components.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Deinterleave4(
        Vector256<float> row0,
        Vector256<float> row1,
        Vector256<float> row2,
        Vector256<float> row3,
        out Vector256<float> x,
        out Vector256<float> y,
        out Vector256<float> z,
        out Vector256<float> w)
    {
        Transpose4(row0, row1, row2, row3, out x, out y, out z, out w);

        // The low 128-bit lane holds pixels 0, 2, 4 and 6. The high lane holds pixels 1, 3, 5 and 7.
        // The shuffle alternates between these lanes to restore pixel order in each plane.
        Vector256<int> order = Vector256.Create(0, 4, 1, 5, 2, 6, 3, 7);
        x = Vector256.ShuffleNative(x, order);
        y = Vector256.ShuffleNative(y, order);
        z = Vector256.ShuffleNative(z, order);
        w = Vector256.ShuffleNative(w, order);
    }

    /// <summary>
    /// Separates 16 consecutive four-component pixels into four component vectors.
    /// </summary>
    /// <param name="row0">The first packed register.</param>
    /// <param name="row1">The second packed register.</param>
    /// <param name="row2">The third packed register.</param>
    /// <param name="row3">The final packed register.</param>
    /// <param name="x">The first components.</param>
    /// <param name="y">The second components.</param>
    /// <param name="z">The third components.</param>
    /// <param name="w">The fourth components.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Deinterleave4(
        Vector512<float> row0,
        Vector512<float> row1,
        Vector512<float> row2,
        Vector512<float> row3,
        out Vector512<float> x,
        out Vector512<float> y,
        out Vector512<float> z,
        out Vector512<float> w)
    {
        Transpose4(row0, row1, row2, row3, out x, out y, out z, out w);

        // After the transpose, lane j holds pixels j, j + 4, j + 8 and j + 12.
        // The first four indices select positions 0, 4, 8 and 12 to restore pixels 0 to 3.
        // The next groups follow the same pattern.
        Vector512<int> order = Vector512.Create(0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15);
        x = Vector512.ShuffleNative(x, order);
        y = Vector512.ShuffleNative(y, order);
        z = Vector512.ShuffleNative(z, order);
        w = Vector512.ShuffleNative(w, order);
    }

    /// <summary>
    /// Interleaves four values from each of four component registers into consecutive quadruples.
    /// </summary>
    /// <param name="x">The four first components.</param>
    /// <param name="y">The four second components.</param>
    /// <param name="z">The four third components.</param>
    /// <param name="w">The four fourth components.</param>
    /// <param name="destination">The first of sixteen destination float words.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave4(Vector128<float> x, Vector128<float> y, Vector128<float> z, Vector128<float> w, ref float destination)
        => Interleave4<IdentityOperator>(x, y, z, w, ref destination);

    /// <summary>
    /// Combines four component planes into 4 RGBA pixels.
    /// <typeparamref name="TOperator"/> processes each pixel before the store.
    /// </summary>
    /// <typeparam name="TOperator">The operation on each RGBA pixel.</typeparam>
    /// <param name="x">The four red components.</param>
    /// <param name="y">The four green components.</param>
    /// <param name="z">The four blue components.</param>
    /// <param name="w">The four alpha components.</param>
    /// <param name="destination">The first of 16 writable floats. The address needs no vector alignment.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave4<TOperator>(Vector128<float> x, Vector128<float> y, Vector128<float> z, Vector128<float> w, ref float destination)
        where TOperator : struct, IRgbaOperator
    {
        // Each transposed column is one complete color. Four unaligned stores write exactly the four-color block.
        Transpose4(x, y, z, w, out Vector128<float> pixel0, out Vector128<float> pixel1, out Vector128<float> pixel2, out Vector128<float> pixel3);
        TOperator.Apply(pixel0).StoreUnsafe(ref destination);
        TOperator.Apply(pixel1).StoreUnsafe(ref destination, 4);
        TOperator.Apply(pixel2).StoreUnsafe(ref destination, 8);
        TOperator.Apply(pixel3).StoreUnsafe(ref destination, 12);
    }

    /// <summary>
    /// Interleaves eight values from four component registers into consecutive quadruples.
    /// </summary>
    /// <param name="x">The eight first components.</param>
    /// <param name="y">The eight second components.</param>
    /// <param name="z">The eight third components.</param>
    /// <param name="w">The eight fourth components.</param>
    /// <param name="destination">The first of thirty-two destination float words.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave4(Vector256<float> x, Vector256<float> y, Vector256<float> z, Vector256<float> w, ref float destination)
        => Interleave4<IdentityOperator>(x, y, z, w, ref destination);

    /// <summary>
    /// Combines four component planes into 8 RGBA pixels.
    /// <typeparamref name="TOperator"/> processes each pixel before the store.
    /// </summary>
    /// <typeparam name="TOperator">The operation on each RGBA pixel.</typeparam>
    /// <param name="x">The eight red components.</param>
    /// <param name="y">The eight green components.</param>
    /// <param name="z">The eight blue components.</param>
    /// <param name="w">The eight alpha components.</param>
    /// <param name="destination">The first of 32 writable floats. The address needs no vector alignment.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave4<TOperator>(Vector256<float> x, Vector256<float> y, Vector256<float> z, Vector256<float> w, ref float destination)
        where TOperator : struct, IRgbaOperator
    {
        // In each plane, the shuffle puts even pixel indices in the low 128-bit lane and odd indices in the high lane.
        // The transpose joins matching components. The first register holds pixels 0 and 1. The next holds pixels 2 and 3.
        Vector256<int> order = Vector256.Create(0, 2, 4, 6, 1, 3, 5, 7);
        x = Vector256.ShuffleNative(x, order);
        y = Vector256.ShuffleNative(y, order);
        z = Vector256.ShuffleNative(z, order);
        w = Vector256.ShuffleNative(w, order);
        Transpose4(x, y, z, w, out Vector256<float> row0, out Vector256<float> row1, out Vector256<float> row2, out Vector256<float> row3);

        // Each register holds two complete pixels. The operator can read the alpha for each group of four floats.
        // The four stores write exactly 32 floats. The final store needs no row padding.
        TOperator.Apply(row0).StoreUnsafe(ref destination);
        TOperator.Apply(row1).StoreUnsafe(ref destination, 8U);
        TOperator.Apply(row2).StoreUnsafe(ref destination, 16U);
        TOperator.Apply(row3).StoreUnsafe(ref destination, 24U);
    }

    /// <summary>
    /// Interleaves sixteen values from four component registers into consecutive quadruples.
    /// </summary>
    /// <param name="x">The sixteen first components.</param>
    /// <param name="y">The sixteen second components.</param>
    /// <param name="z">The sixteen third components.</param>
    /// <param name="w">The sixteen fourth components.</param>
    /// <param name="destination">The first of sixty-four destination float words.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave4(Vector512<float> x, Vector512<float> y, Vector512<float> z, Vector512<float> w, ref float destination)
        => Interleave4<IdentityOperator>(x, y, z, w, ref destination);

    /// <summary>
    /// Combines four component planes into 16 RGBA pixels.
    /// <typeparamref name="TOperator"/> processes each pixel before the store.
    /// </summary>
    /// <typeparam name="TOperator">The operation on each RGBA pixel.</typeparam>
    /// <param name="x">The sixteen red components.</param>
    /// <param name="y">The sixteen green components.</param>
    /// <param name="z">The sixteen blue components.</param>
    /// <param name="w">The sixteen alpha components.</param>
    /// <param name="destination">The first of 64 writable floats. The address needs no vector alignment.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave4<TOperator>(Vector512<float> x, Vector512<float> y, Vector512<float> z, Vector512<float> w, ref float destination)
        where TOperator : struct, IRgbaOperator
    {
        // Each 128-bit lane starts with pixel 0, 1, 2 or 3 and advances by four pixels.
        // The transpose combines the four components of each pixel. Each output register now contains four consecutive pixels.
        Vector512<int> order = Vector512.Create(0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15);
        x = Vector512.ShuffleNative(x, order);
        y = Vector512.ShuffleNative(y, order);
        z = Vector512.ShuffleNative(z, order);
        w = Vector512.ShuffleNative(w, order);
        Transpose4(x, y, z, w, out Vector512<float> row0, out Vector512<float> row1, out Vector512<float> row2, out Vector512<float> row3);

        // Each register holds four complete pixels. The operator can read the alpha for each group of four floats.
        // The four stores write exactly 64 floats. The final store needs no row padding.
        TOperator.Apply(row0).StoreUnsafe(ref destination);
        TOperator.Apply(row1).StoreUnsafe(ref destination, 16U);
        TOperator.Apply(row2).StoreUnsafe(ref destination, 32U);
        TOperator.Apply(row3).StoreUnsafe(ref destination, 48U);
    }

    /// <summary>
    /// Interleaves 4 values from eight component registers into consecutive eight-component groups.
    /// </summary>
    /// <param name="component0">The component at position 0 in each output group.</param>
    /// <param name="component1">The component at position 1 in each output group.</param>
    /// <param name="component2">The component at position 2 in each output group.</param>
    /// <param name="component3">The component at position 3 in each output group.</param>
    /// <param name="component4">The component at position 4 in each output group.</param>
    /// <param name="component5">The component at position 5 in each output group.</param>
    /// <param name="component6">The component at position 6 in each output group.</param>
    /// <param name="component7">The component at position 7 in each output group.</param>
    /// <param name="destination">The first of 32 destination float words.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave8(
        Vector128<float> component0,
        Vector128<float> component1,
        Vector128<float> component2,
        Vector128<float> component3,
        Vector128<float> component4,
        Vector128<float> component5,
        Vector128<float> component6,
        Vector128<float> component7,
        ref float destination)
    {
        // Two four-by-four transposes produce the first and second halves of each eight-component group.
        // Alternate their four-word stores so every group is complete before the next group begins.
        Transpose4(
            component0,
            component1,
            component2,
            component3,
            out Vector128<float> lower0,
            out Vector128<float> lower1,
            out Vector128<float> lower2,
            out Vector128<float> lower3);

        Transpose4(
            component4,
            component5,
            component6,
            component7,
            out Vector128<float> upper0,
            out Vector128<float> upper1,
            out Vector128<float> upper2,
            out Vector128<float> upper3);

        lower0.StoreUnsafe(ref destination, 0U);
        upper0.StoreUnsafe(ref destination, 4U);
        lower1.StoreUnsafe(ref destination, 8U);
        upper1.StoreUnsafe(ref destination, 12U);
        lower2.StoreUnsafe(ref destination, 16U);
        upper2.StoreUnsafe(ref destination, 20U);
        lower3.StoreUnsafe(ref destination, 24U);
        upper3.StoreUnsafe(ref destination, 28U);
    }

    /// <summary>
    /// Interleaves 8 values from eight component registers into consecutive eight-component groups.
    /// </summary>
    /// <param name="component0">The component at position 0 in each output group.</param>
    /// <param name="component1">The component at position 1 in each output group.</param>
    /// <param name="component2">The component at position 2 in each output group.</param>
    /// <param name="component3">The component at position 3 in each output group.</param>
    /// <param name="component4">The component at position 4 in each output group.</param>
    /// <param name="component5">The component at position 5 in each output group.</param>
    /// <param name="component6">The component at position 6 in each output group.</param>
    /// <param name="component7">The component at position 7 in each output group.</param>
    /// <param name="destination">The first of 64 destination float words.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave8(
        Vector256<float> component0,
        Vector256<float> component1,
        Vector256<float> component2,
        Vector256<float> component3,
        Vector256<float> component4,
        Vector256<float> component5,
        Vector256<float> component6,
        Vector256<float> component7,
        ref float destination)
    {
        // Eight component registers are an eight-by-eight word matrix. Its transpose is the required complete-group layout.
        Vector256<int> row0 = component0.AsInt32();
        Vector256<int> row1 = component1.AsInt32();
        Vector256<int> row2 = component2.AsInt32();
        Vector256<int> row3 = component3.AsInt32();
        Vector256<int> row4 = component4.AsInt32();
        Vector256<int> row5 = component5.AsInt32();
        Vector256<int> row6 = component6.AsInt32();
        Vector256<int> row7 = component7.AsInt32();

        Transpose(ref row0, ref row1, ref row2, ref row3, ref row4, ref row5, ref row6, ref row7);
        ref int output = ref Unsafe.As<float, int>(ref destination);
        row0.StoreUnsafe(ref output, 0U);
        row1.StoreUnsafe(ref output, 8U);
        row2.StoreUnsafe(ref output, 16U);
        row3.StoreUnsafe(ref output, 24U);
        row4.StoreUnsafe(ref output, 32U);
        row5.StoreUnsafe(ref output, 40U);
        row6.StoreUnsafe(ref output, 48U);
        row7.StoreUnsafe(ref output, 56U);
    }

    /// <summary>
    /// Interleaves 16 values from eight component registers into consecutive eight-component groups.
    /// </summary>
    /// <param name="component0">The component at position 0 in each output group.</param>
    /// <param name="component1">The component at position 1 in each output group.</param>
    /// <param name="component2">The component at position 2 in each output group.</param>
    /// <param name="component3">The component at position 3 in each output group.</param>
    /// <param name="component4">The component at position 4 in each output group.</param>
    /// <param name="component5">The component at position 5 in each output group.</param>
    /// <param name="component6">The component at position 6 in each output group.</param>
    /// <param name="component7">The component at position 7 in each output group.</param>
    /// <param name="destination">The first of 128 destination float words.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Interleave8(
        Vector512<float> component0,
        Vector512<float> component1,
        Vector512<float> component2,
        Vector512<float> component3,
        Vector512<float> component4,
        Vector512<float> component5,
        Vector512<float> component6,
        Vector512<float> component7,
        ref float destination)
    {
        // Each eight-lane half contains eight complete output groups. Reuse the shared full-register eight-by-eight
        // transpose for both halves; the second output starts after all sixty-four words from the lower halves.
        Interleave8(
            component0.GetLower(),
            component1.GetLower(),
            component2.GetLower(),
            component3.GetLower(),
            component4.GetLower(),
            component5.GetLower(),
            component6.GetLower(),
            component7.GetLower(),
            ref destination);

        Interleave8(
            component0.GetUpper(),
            component1.GetUpper(),
            component2.GetUpper(),
            component3.GetUpper(),
            component4.GetUpper(),
            component5.GetUpper(),
            component6.GetUpper(),
            component7.GetUpper(),
            ref Unsafe.Add(ref destination, 64));
    }

    /// <summary>
    /// Transforms four triples by an affine matrix in first, second, third, then translation order.
    /// </summary>
    /// <param name="matrix">The row-vector matrix. Its fourth row contains the translation.</param>
    /// <param name="x">The first component lanes.</param>
    /// <param name="y">The second component lanes.</param>
    /// <param name="z">The third component lanes.</param>
    /// <param name="resultX">The transformed first component lanes.</param>
    /// <param name="resultY">The transformed second component lanes.</param>
    /// <param name="resultZ">The transformed third component lanes.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Transform3(
        in Matrix4x4 matrix,
        Vector128<float> x,
        Vector128<float> y,
        Vector128<float> z,
        out Vector128<float> resultX,
        out Vector128<float> resultY,
        out Vector128<float> resultZ) =>

        // A fourth input of one adds the translation last. Its exact product preserves the affine
        // addition's rounding, signed zeros and infinities while all widths share the homogeneous core.
        Transform3(in matrix, x, y, z, Vector128.Create(1F), out resultX, out resultY, out resultZ);

    /// <summary>
    /// Transforms four homogeneous component registers to three outputs in argument order.
    /// </summary>
    /// <param name="matrix">The four coefficient rows applied to x, y, z and w in that order.</param>
    /// <param name="x">The first input lanes.</param>
    /// <param name="y">The second input lanes.</param>
    /// <param name="z">The third input lanes.</param>
    /// <param name="w">The fourth input lanes. This is a matrix coordinate, not pixel alpha.</param>
    /// <param name="resultX">The transformed first component lanes.</param>
    /// <param name="resultY">The transformed second component lanes.</param>
    /// <param name="resultZ">The transformed third component lanes.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Transform3(
        in Matrix4x4 matrix,
        Vector128<float> x,
        Vector128<float> y,
        Vector128<float> z,
        Vector128<float> w,
        out Vector128<float> resultX,
        out Vector128<float> resultY,
        out Vector128<float> resultZ)
    {
        // Each lane remains one independent sample. Accumulate coefficient rows in argument order,
        // with one initial product and three multiply-adds, exactly as the scalar output-channel vector.
        resultX = x * Vector128.Create(matrix.M11);
        resultX = Vector128.MultiplyAddEstimate(y, Vector128.Create(matrix.M21), resultX);
        resultX = Vector128.MultiplyAddEstimate(z, Vector128.Create(matrix.M31), resultX);
        resultX = Vector128.MultiplyAddEstimate(w, Vector128.Create(matrix.M41), resultX);

        resultY = x * Vector128.Create(matrix.M12);
        resultY = Vector128.MultiplyAddEstimate(y, Vector128.Create(matrix.M22), resultY);
        resultY = Vector128.MultiplyAddEstimate(z, Vector128.Create(matrix.M32), resultY);
        resultY = Vector128.MultiplyAddEstimate(w, Vector128.Create(matrix.M42), resultY);

        resultZ = x * Vector128.Create(matrix.M13);
        resultZ = Vector128.MultiplyAddEstimate(y, Vector128.Create(matrix.M23), resultZ);
        resultZ = Vector128.MultiplyAddEstimate(z, Vector128.Create(matrix.M33), resultZ);
        resultZ = Vector128.MultiplyAddEstimate(w, Vector128.Create(matrix.M43), resultZ);
    }

    /// <summary>
    /// Transforms eight triples by an affine matrix in first, second, third, then translation order.
    /// </summary>
    /// <param name="matrix">The row-vector matrix. Its fourth row contains the translation.</param>
    /// <param name="x">The first component lanes.</param>
    /// <param name="y">The second component lanes.</param>
    /// <param name="z">The third component lanes.</param>
    /// <param name="resultX">The transformed first component lanes.</param>
    /// <param name="resultY">The transformed second component lanes.</param>
    /// <param name="resultZ">The transformed third component lanes.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Transform3(
        in Matrix4x4 matrix,
        Vector256<float> x,
        Vector256<float> y,
        Vector256<float> z,
        out Vector256<float> resultX,
        out Vector256<float> resultY,
        out Vector256<float> resultZ) =>

        // A fourth input of one adds the translation last. Its exact product preserves the affine
        // addition's rounding, signed zeros and infinities while all widths share the homogeneous core.
        Transform3(in matrix, x, y, z, Vector256.Create(1F), out resultX, out resultY, out resultZ);

    /// <summary>
    /// Transforms four homogeneous component registers to three outputs in argument order.
    /// </summary>
    /// <param name="matrix">The four coefficient rows applied to x, y, z and w in that order.</param>
    /// <param name="x">The first input lanes.</param>
    /// <param name="y">The second input lanes.</param>
    /// <param name="z">The third input lanes.</param>
    /// <param name="w">The fourth input lanes. This is a matrix coordinate, not pixel alpha.</param>
    /// <param name="resultX">The transformed first component lanes.</param>
    /// <param name="resultY">The transformed second component lanes.</param>
    /// <param name="resultZ">The transformed third component lanes.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Transform3(
        in Matrix4x4 matrix,
        Vector256<float> x,
        Vector256<float> y,
        Vector256<float> z,
        Vector256<float> w,
        out Vector256<float> resultX,
        out Vector256<float> resultY,
        out Vector256<float> resultZ)
    {
        // Each lane remains one independent sample. Accumulate coefficient rows in argument order,
        // with one initial product and three multiply-adds, exactly as the scalar output-channel vector.
        resultX = x * Vector256.Create(matrix.M11);
        resultX = Vector256.MultiplyAddEstimate(y, Vector256.Create(matrix.M21), resultX);
        resultX = Vector256.MultiplyAddEstimate(z, Vector256.Create(matrix.M31), resultX);
        resultX = Vector256.MultiplyAddEstimate(w, Vector256.Create(matrix.M41), resultX);

        resultY = x * Vector256.Create(matrix.M12);
        resultY = Vector256.MultiplyAddEstimate(y, Vector256.Create(matrix.M22), resultY);
        resultY = Vector256.MultiplyAddEstimate(z, Vector256.Create(matrix.M32), resultY);
        resultY = Vector256.MultiplyAddEstimate(w, Vector256.Create(matrix.M42), resultY);

        resultZ = x * Vector256.Create(matrix.M13);
        resultZ = Vector256.MultiplyAddEstimate(y, Vector256.Create(matrix.M23), resultZ);
        resultZ = Vector256.MultiplyAddEstimate(z, Vector256.Create(matrix.M33), resultZ);
        resultZ = Vector256.MultiplyAddEstimate(w, Vector256.Create(matrix.M43), resultZ);
    }

    /// <summary>
    /// Transforms sixteen triples by an affine matrix in first, second, third, then translation order.
    /// </summary>
    /// <param name="matrix">The row-vector matrix. Its fourth row contains the translation.</param>
    /// <param name="x">The first component lanes.</param>
    /// <param name="y">The second component lanes.</param>
    /// <param name="z">The third component lanes.</param>
    /// <param name="resultX">The transformed first component lanes.</param>
    /// <param name="resultY">The transformed second component lanes.</param>
    /// <param name="resultZ">The transformed third component lanes.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Transform3(
        in Matrix4x4 matrix,
        Vector512<float> x,
        Vector512<float> y,
        Vector512<float> z,
        out Vector512<float> resultX,
        out Vector512<float> resultY,
        out Vector512<float> resultZ) =>

        // A fourth input of one adds the translation last. Its exact product preserves the affine
        // addition's rounding, signed zeros and infinities while all widths share the homogeneous core.
        Transform3(in matrix, x, y, z, Vector512.Create(1F), out resultX, out resultY, out resultZ);

    /// <summary>
    /// Transforms four homogeneous component registers to three outputs in argument order.
    /// </summary>
    /// <param name="matrix">The four coefficient rows applied to x, y, z and w in that order.</param>
    /// <param name="x">The first input lanes.</param>
    /// <param name="y">The second input lanes.</param>
    /// <param name="z">The third input lanes.</param>
    /// <param name="w">The fourth input lanes. This is a matrix coordinate, not pixel alpha.</param>
    /// <param name="resultX">The transformed first component lanes.</param>
    /// <param name="resultY">The transformed second component lanes.</param>
    /// <param name="resultZ">The transformed third component lanes.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Transform3(
        in Matrix4x4 matrix,
        Vector512<float> x,
        Vector512<float> y,
        Vector512<float> z,
        Vector512<float> w,
        out Vector512<float> resultX,
        out Vector512<float> resultY,
        out Vector512<float> resultZ)
    {
        // Each lane remains one independent sample. Accumulate coefficient rows in argument order,
        // with one initial product and three multiply-adds, exactly as the scalar output-channel vector.
        resultX = x * Vector512.Create(matrix.M11);
        resultX = Vector512.MultiplyAddEstimate(y, Vector512.Create(matrix.M21), resultX);
        resultX = Vector512.MultiplyAddEstimate(z, Vector512.Create(matrix.M31), resultX);
        resultX = Vector512.MultiplyAddEstimate(w, Vector512.Create(matrix.M41), resultX);

        resultY = x * Vector512.Create(matrix.M12);
        resultY = Vector512.MultiplyAddEstimate(y, Vector512.Create(matrix.M22), resultY);
        resultY = Vector512.MultiplyAddEstimate(z, Vector512.Create(matrix.M32), resultY);
        resultY = Vector512.MultiplyAddEstimate(w, Vector512.Create(matrix.M42), resultY);

        resultZ = x * Vector512.Create(matrix.M13);
        resultZ = Vector512.MultiplyAddEstimate(y, Vector512.Create(matrix.M23), resultZ);
        resultZ = Vector512.MultiplyAddEstimate(z, Vector512.Create(matrix.M33), resultZ);
        resultZ = Vector512.MultiplyAddEstimate(w, Vector512.Create(matrix.M43), resultZ);
    }

    /// <summary>
    /// Normalizes three planar component lanes and interleaves them into packed XYZ values.
    /// </summary>
    /// <param name="xLane">The planar X components.</param>
    /// <param name="yLane">The planar Y components.</param>
    /// <param name="zLane">The planar Z components.</param>
    /// <param name="packed">The destination ordered as consecutive XYZ triples.</param>
    /// <param name="scale">The normalization factor applied to every component.</param>
    public static void PackedNormalizeInterleave3(
        ReadOnlySpan<float> xLane,
        ReadOnlySpan<float> yLane,
        ReadOnlySpan<float> zLane,
        Span<float> packed,
        float scale)
    {
        DebugGuard.IsTrue(packed.Length % 3 == 0, "Packed length must be divisible by 3.");
        DebugGuard.IsTrue(yLane.Length == xLane.Length, nameof(yLane), "Channels must be of same size!");
        DebugGuard.IsTrue(zLane.Length == xLane.Length, nameof(zLane), "Channels must be of same size!");
        DebugGuard.MustBeLessThanOrEqualTo(packed.Length / 3, xLane.Length, nameof(packed));

        ref float xLaneRef = ref MemoryMarshal.GetReference(xLane);
        ref float yLaneRef = ref MemoryMarshal.GetReference(yLane);
        ref float zLaneRef = ref MemoryMarshal.GetReference(zLane);
        ref float packedRef = ref MemoryMarshal.GetReference(packed);
        int i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<float> scaleVector = Vector512.Create(scale);
            nuint count = xLane.Length.Vector512Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector512<float>.Count)
            {
                // Each register holds one channel across sixteen colors. Normalize before the bit-only packing step.
                nuint offset = (uint)i;
                Vector512<float> x = Vector512.LoadUnsafe(ref xLaneRef, offset) * scaleVector;
                Vector512<float> y = Vector512.LoadUnsafe(ref yLaneRef, offset) * scaleVector;
                Vector512<float> z = Vector512.LoadUnsafe(ref zLaneRef, offset) * scaleVector;
                Interleave3(x, y, z, ref Unsafe.Add(ref packedRef, offset * 3));
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<float> scaleVector = Vector256.Create(scale);
            nuint count = (xLane.Length - i).Vector256Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                // The same multiplication handles remaining groups of eight without changing rounding.
                nuint offset = (uint)i;
                Vector256<float> x = Vector256.LoadUnsafe(ref xLaneRef, offset) * scaleVector;
                Vector256<float> y = Vector256.LoadUnsafe(ref yLaneRef, offset) * scaleVector;
                Vector256<float> z = Vector256.LoadUnsafe(ref zLaneRef, offset) * scaleVector;
                Interleave3(x, y, z, ref Unsafe.Add(ref packedRef, offset * 3));
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<float> scaleVector = Vector128.Create(scale);
            nuint count = (xLane.Length - i).Vector128Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector128<float>.Count)
            {
                // Normalize each plane in register lanes before interleaving the twelve float words.
                nuint offset = (uint)i;
                Vector128<float> x = Vector128.LoadUnsafe(ref xLaneRef, offset) * scaleVector;
                Vector128<float> y = Vector128.LoadUnsafe(ref yLaneRef, offset) * scaleVector;
                Vector128<float> z = Vector128.LoadUnsafe(ref zLaneRef, offset) * scaleVector;
                Interleave3(x, y, z, ref Unsafe.Add(ref packedRef, offset * 3));
            }
        }

        // Fewer than four pixels remain after SIMD, or every pixel reaches this path
        // when the runtime cannot accelerate the cross-vector transpose.
        for (; i < xLane.Length; i++)
        {
            nuint sourceOffset = (uint)i;
            nuint packedOffset = sourceOffset * 3;
            Unsafe.Add(ref packedRef, packedOffset) = Unsafe.Add(ref xLaneRef, sourceOffset) * scale;
            Unsafe.Add(ref packedRef, packedOffset + 1) = Unsafe.Add(ref yLaneRef, sourceOffset) * scale;
            Unsafe.Add(ref packedRef, packedOffset + 2) = Unsafe.Add(ref zLaneRef, sourceOffset) * scale;
        }
    }

    /// <summary>
    /// Deinterleaves packed XYZ values into three planar component lanes.
    /// </summary>
    /// <param name="packed">The source ordered as consecutive XYZ triples.</param>
    /// <param name="xLane">The destination X components.</param>
    /// <param name="yLane">The destination Y components.</param>
    /// <param name="zLane">The destination Z components.</param>
    public static void UnpackDeinterleave3(ReadOnlySpan<Vector3> packed, Span<float> xLane, Span<float> yLane, Span<float> zLane)
    {
        DebugGuard.IsTrue(packed.Length == xLane.Length, nameof(packed), "Channels must be of same size!");
        DebugGuard.IsTrue(yLane.Length == xLane.Length, nameof(yLane), "Channels must be of same size!");
        DebugGuard.IsTrue(zLane.Length == xLane.Length, nameof(zLane), "Channels must be of same size!");

        ref float packedRef = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector3, float>(packed));
        ref float xLaneRef = ref MemoryMarshal.GetReference(xLane);
        ref float yLaneRef = ref MemoryMarshal.GetReference(yLane);
        ref float zLaneRef = ref MemoryMarshal.GetReference(zLane);
        int i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = packed.Length.Vector512Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector512<float>.Count)
            {
                // Load all sixteen triples before storing their separate component registers.
                Deinterleave3(packed, i, out Vector512<float> x, out Vector512<float> y, out Vector512<float> z);
                nuint offset = (uint)i;
                x.StoreUnsafe(ref xLaneRef, offset);
                y.StoreUnsafe(ref yLaneRef, offset);
                z.StoreUnsafe(ref zLaneRef, offset);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (packed.Length - i).Vector256Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                // Each remaining eight-color group uses the same component order as the widest path.
                Deinterleave3(packed, i, out Vector256<float> x, out Vector256<float> y, out Vector256<float> z);
                nuint offset = (uint)i;
                x.StoreUnsafe(ref xLaneRef, offset);
                y.StoreUnsafe(ref yLaneRef, offset);
                z.StoreUnsafe(ref zLaneRef, offset);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint count = (packed.Length - i).Vector128Count<float>();

            for (nuint block = 0; block < count; block++, i += Vector128<float>.Count)
            {
                Deinterleave3(packed, i, out Vector128<float> x, out Vector128<float> y, out Vector128<float> z);
                nuint offset = (uint)i;
                x.StoreUnsafe(ref xLaneRef, offset);
                y.StoreUnsafe(ref yLaneRef, offset);
                z.StoreUnsafe(ref zLaneRef, offset);
            }
        }

        // The scalar remainder preserves the original scatter behavior for zero to
        // three pixels and provides the complete fallback on unsupported hardware.
        for (; i < packed.Length; i++)
        {
            nuint packedOffset = (uint)i * 3;
            Unsafe.Add(ref xLaneRef, i) = Unsafe.Add(ref packedRef, packedOffset);
            Unsafe.Add(ref yLaneRef, i) = Unsafe.Add(ref packedRef, packedOffset + 1);
            Unsafe.Add(ref zLaneRef, i) = Unsafe.Add(ref packedRef, packedOffset + 2);
        }
    }

    /// <summary>
    /// Normalizes four planar component lanes and interleaves them into packed XYZW values.
    /// </summary>
    /// <param name="xLane">The planar X components.</param>
    /// <param name="yLane">The planar Y components.</param>
    /// <param name="zLane">The planar Z components.</param>
    /// <param name="wLane">The planar W components.</param>
    /// <param name="packed">The destination ordered as consecutive XYZW groups.</param>
    /// <param name="maxValue">The maximum component value used to normalize each component.</param>
    public static void PackedNormalizeInterleave4(
        ReadOnlySpan<float> xLane,
        ReadOnlySpan<float> yLane,
        ReadOnlySpan<float> zLane,
        ReadOnlySpan<float> wLane,
        Span<float> packed,
        float maxValue)
    {
        DebugGuard.IsTrue(packed.Length % 4 == 0, "Packed length must be divisible by 4.");
        DebugGuard.IsTrue(yLane.Length == xLane.Length, nameof(yLane), "Channels must be of same size!");
        DebugGuard.IsTrue(zLane.Length == xLane.Length, nameof(zLane), "Channels must be of same size!");
        DebugGuard.IsTrue(wLane.Length == xLane.Length, nameof(wLane), "Channels must be of same size!");
        DebugGuard.MustBeLessThanOrEqualTo(packed.Length / 4, xLane.Length, nameof(packed));

        float scale = 1F / maxValue;
        ref float xLaneRef = ref MemoryMarshal.GetReference(xLane);
        ref float yLaneRef = ref MemoryMarshal.GetReference(yLane);
        ref float zLaneRef = ref MemoryMarshal.GetReference(zLane);
        ref float wLaneRef = ref MemoryMarshal.GetReference(wLane);
        ref float packedRef = ref MemoryMarshal.GetReference(packed);
        int i = 0;

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<float> scaleVector = Vector128.Create(scale);
            int oneVectorFromEnd = xLane.Length - Vector128<float>.Count;

            for (; i <= oneVectorFromEnd; i += Vector128<float>.Count)
            {
                // Four planar vectors form the rows of a 4x4 matrix. Transposition
                // converts them into four complete [Xn Yn Zn Wn] pixel vectors, so
                // normalization and interleaving require only four loads, four
                // multiplies, the register transpose, and four contiguous stores.
                Vector128<float> x = Unsafe.As<float, Vector128<float>>(ref Unsafe.Add(ref xLaneRef, i)) * scaleVector;
                Vector128<float> y = Unsafe.As<float, Vector128<float>>(ref Unsafe.Add(ref yLaneRef, i)) * scaleVector;
                Vector128<float> z = Unsafe.As<float, Vector128<float>>(ref Unsafe.Add(ref zLaneRef, i)) * scaleVector;
                Vector128<float> w = Unsafe.As<float, Vector128<float>>(ref Unsafe.Add(ref wLaneRef, i)) * scaleVector;

                Transpose4(x, y, z, w, out Vector128<float> pixel0, out Vector128<float> pixel1, out Vector128<float> pixel2, out Vector128<float> pixel3);

                ref Vector128<float> destination = ref Unsafe.As<float, Vector128<float>>(ref Unsafe.Add(ref packedRef, (uint)i * 4));

                destination = pixel0;
                Unsafe.Add(ref destination, 1) = pixel1;
                Unsafe.Add(ref destination, 2) = pixel2;
                Unsafe.Add(ref destination, 3) = pixel3;
            }
        }

        // Process the zero-to-three trailing pixels with the same normalization
        // and component order as the vector transpose.
        for (; i < xLane.Length; i++)
        {
            nuint sourceOffset = (uint)i;
            nuint packedOffset = sourceOffset * 4;
            Unsafe.Add(ref packedRef, packedOffset) = Unsafe.Add(ref xLaneRef, sourceOffset) * scale;
            Unsafe.Add(ref packedRef, packedOffset + 1) = Unsafe.Add(ref yLaneRef, sourceOffset) * scale;
            Unsafe.Add(ref packedRef, packedOffset + 2) = Unsafe.Add(ref zLaneRef, sourceOffset) * scale;
            Unsafe.Add(ref packedRef, packedOffset + 3) = Unsafe.Add(ref wLaneRef, sourceOffset) * scale;
        }
    }

    /// <summary>
    /// Inverts and normalizes four planar component lanes before interleaving them into packed XYZW values.
    /// </summary>
    /// <param name="xLane">The inverted planar X components.</param>
    /// <param name="yLane">The inverted planar Y components.</param>
    /// <param name="zLane">The inverted planar Z components.</param>
    /// <param name="wLane">The inverted planar W components.</param>
    /// <param name="packed">The destination ordered as consecutive conventional XYZW groups.</param>
    /// <param name="maxValue">The maximum component value used for inversion and normalization.</param>
    public static void PackedInvertNormalizeInterleave4(
        ReadOnlySpan<float> xLane,
        ReadOnlySpan<float> yLane,
        ReadOnlySpan<float> zLane,
        ReadOnlySpan<float> wLane,
        Span<float> packed,
        float maxValue)
    {
        DebugGuard.IsTrue(packed.Length % 4 == 0, "Packed length must be divisible by 4.");
        DebugGuard.IsTrue(yLane.Length == xLane.Length, nameof(yLane), "Channels must be of same size!");
        DebugGuard.IsTrue(zLane.Length == xLane.Length, nameof(zLane), "Channels must be of same size!");
        DebugGuard.IsTrue(wLane.Length == xLane.Length, nameof(wLane), "Channels must be of same size!");
        DebugGuard.MustBeLessThanOrEqualTo(packed.Length / 4, xLane.Length, nameof(packed));

        float scale = 1F / maxValue;
        ref float xLaneRef = ref MemoryMarshal.GetReference(xLane);
        ref float yLaneRef = ref MemoryMarshal.GetReference(yLane);
        ref float zLaneRef = ref MemoryMarshal.GetReference(zLane);
        ref float wLaneRef = ref MemoryMarshal.GetReference(wLane);
        ref float packedRef = ref MemoryMarshal.GetReference(packed);
        int i = 0;

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<float> maximumVector = Vector128.Create(maxValue);
            Vector128<float> scaleVector = Vector128.Create(scale);
            int oneVectorFromEnd = xLane.Length - Vector128<float>.Count;

            for (; i <= oneVectorFromEnd; i += Vector128<float>.Count)
            {
                // Adobe JPEG stores all four components inverted in the sample
                // domain. Reflecting and normalizing the planar vectors before the
                // transpose keeps both arithmetic operations lane-wise and leaves
                // the transpose responsible only for the planar-to-packed layout.
                Vector128<float> x = (maximumVector - Unsafe.As<float, Vector128<float>>(ref Unsafe.Add(ref xLaneRef, i))) * scaleVector;
                Vector128<float> y = (maximumVector - Unsafe.As<float, Vector128<float>>(ref Unsafe.Add(ref yLaneRef, i))) * scaleVector;
                Vector128<float> z = (maximumVector - Unsafe.As<float, Vector128<float>>(ref Unsafe.Add(ref zLaneRef, i))) * scaleVector;
                Vector128<float> w = (maximumVector - Unsafe.As<float, Vector128<float>>(ref Unsafe.Add(ref wLaneRef, i))) * scaleVector;

                Transpose4(x, y, z, w, out Vector128<float> pixel0, out Vector128<float> pixel1, out Vector128<float> pixel2, out Vector128<float> pixel3);

                ref Vector128<float> destination = ref Unsafe.As<float, Vector128<float>>(ref Unsafe.Add(ref packedRef, (uint)i * 4));

                destination = pixel0;
                Unsafe.Add(ref destination, 1) = pixel1;
                Unsafe.Add(ref destination, 2) = pixel2;
                Unsafe.Add(ref destination, 3) = pixel3;
            }
        }

        // Preserve the original operation order for the zero-to-three trailing pixels:
        // subtract in the sample domain, then multiply by the reciprocal maximum.
        for (; i < xLane.Length; i++)
        {
            nuint sourceOffset = (uint)i;
            nuint packedOffset = sourceOffset * 4;
            Unsafe.Add(ref packedRef, packedOffset) = (maxValue - Unsafe.Add(ref xLaneRef, sourceOffset)) * scale;
            Unsafe.Add(ref packedRef, packedOffset + 1) = (maxValue - Unsafe.Add(ref yLaneRef, sourceOffset)) * scale;
            Unsafe.Add(ref packedRef, packedOffset + 2) = (maxValue - Unsafe.Add(ref zLaneRef, sourceOffset)) * scale;
            Unsafe.Add(ref packedRef, packedOffset + 3) = (maxValue - Unsafe.Add(ref wLaneRef, sourceOffset)) * scale;
        }
    }

    /// <summary>
    /// Transposes the 128-bit lanes of four interleaved registers into consecutive output blocks.
    /// </summary>
    /// <param name="row0">The first packed pixel group from each 128-bit lane.</param>
    /// <param name="row1">The second packed pixel group from each 128-bit lane.</param>
    /// <param name="row2">The third packed pixel group from each 128-bit lane.</param>
    /// <param name="row3">The fourth packed pixel group from each 128-bit lane.</param>
    /// <param name="destination">The first of 256 destination bytes.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreInterleaved4(Vector512<int> row0, Vector512<int> row1, Vector512<int> row2, Vector512<int> row3, ref byte destination)
    {
        // Zips keep 128-bit lanes separate. The first two outputs need lane 0 from all four rows, then lane 1.
        // Pair lanes 0/1 from rows 0/1 and 2/3. The second shuffle selects each complete output block.
        Vector512<int> lower01 = Vector512_.Shuffle4x128(row0, row1, Shuffle.MMShuffle1010);
        Vector512<int> lower23 = Vector512_.Shuffle4x128(row2, row3, Shuffle.MMShuffle1010);
        Vector512_.Shuffle4x128(lower01, lower23, Shuffle.MMShuffle2020).AsByte().StoreUnsafe(ref destination);
        Vector512_.Shuffle4x128(lower01, lower23, Shuffle.MMShuffle3131).AsByte().StoreUnsafe(ref destination, 64U);

        // Repeat for lanes 2/3. Four unaligned stores cover the exact 256-byte output, with no padding.
        Vector512<int> upper01 = Vector512_.Shuffle4x128(row0, row1, Shuffle.MMShuffle3232);
        Vector512<int> upper23 = Vector512_.Shuffle4x128(row2, row3, Shuffle.MMShuffle3232);
        Vector512_.Shuffle4x128(upper01, upper23, Shuffle.MMShuffle2020).AsByte().StoreUnsafe(ref destination, 128U);
        Vector512_.Shuffle4x128(upper01, upper23, Shuffle.MMShuffle3131).AsByte().StoreUnsafe(ref destination, 192U);
    }
}
