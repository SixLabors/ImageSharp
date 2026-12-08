// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Formats.Jpeg.Components;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;

/// <content>
/// Contains the separable radix-two DCT. A SIMD lane carries one independent column through the complete butterfly network.
/// </content>
internal static partial class JxlDct
{
    /// <summary>
    /// Defines lane-local arithmetic and unaligned memory access for the shared transform network.
    /// </summary>
    /// <typeparam name="TLanes">The scalar or SIMD lane storage.</typeparam>
    private interface ILaneOperator<TLanes>
        where TLanes : unmanaged
    {
        /// <summary>
        /// Loads one batch of consecutive column values.
        /// </summary>
        /// <param name="source">The first column value.</param>
        /// <returns>The loaded lanes.</returns>
        public static abstract TLanes Load(ref float source);

        /// <summary>
        /// Stores one batch of consecutive column values.
        /// </summary>
        /// <param name="value">The output lanes.</param>
        /// <param name="destination">The first output column.</param>
        public static abstract void Store(TLanes value, ref float destination);

        /// <summary>
        /// Adds corresponding lanes.
        /// </summary>
        /// <param name="left">The first addend.</param>
        /// <param name="right">The second addend.</param>
        /// <returns>The sums.</returns>
        public static abstract TLanes Add(TLanes left, TLanes right);

        /// <summary>
        /// Subtracts corresponding lanes.
        /// </summary>
        /// <param name="left">The minuend.</param>
        /// <param name="right">The subtrahend.</param>
        /// <returns>The differences.</returns>
        public static abstract TLanes Subtract(TLanes left, TLanes right);

        /// <summary>
        /// Multiplies each lane by one shared constant.
        /// </summary>
        /// <param name="value">The input lanes.</param>
        /// <param name="scale">The multiplier.</param>
        /// <returns>The products.</returns>
        public static abstract TLanes Multiply(TLanes value, float scale);

        /// <summary>
        /// Multiplies each lane by a constant and adds the corresponding addend.
        /// </summary>
        /// <param name="value">The input lanes.</param>
        /// <param name="scale">The multiplier.</param>
        /// <param name="addend">The addend lanes.</param>
        /// <returns>The multiply-add results.</returns>
        public static abstract TLanes MultiplyAdd(TLanes value, float scale, TLanes addend);
    }

    // The 8x8 transform copies the JPEG design. The two-dimensional transform is one operator pass, a transpose and a second
    // operator pass. The first pass transforms the columns, because each lane is one column. After the transpose, each lane is one
    // row of the input. Thus the second pass transforms the rows. The output is not transposed back. The general separable path
    // also has no final transpose, and it uses the same butterflies in the same order. Thus both paths give the same result.
    //
    // The register forms hold the block rows in registers, as Block8x8F.IBlockOperator describes:
    // - Vector128: two registers for each row. left holds columns 0 to 3 and right holds columns 4 to 7.
    // - Vector256: one register for each row.
    // - Vector512: two blocks. The low 256 bits of a register hold a row of the first block. The high 256 bits hold the same row of
    //   the second block. A single block uses the Vector256 form.

    /// <summary>
    /// Defines a one-dimensional transform of eight values for scalar values and for each SIMD width.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each argument holds one row of the block. The operator transforms each lane independently: lane <c>j</c> of the eight
    /// arguments is the column <c>j</c>. Thus one call transforms every column in the registers.
    /// </para>
    /// <para>
    /// All widths use the same operations in the same order. <c>MultiplyAddEstimate</c> uses a fused multiply-add when the hardware
    /// has one. Thus the widths give the same result on the same machine.
    /// </para>
    /// </remarks>
    private interface ITransformOperator
    {
        /// <summary>
        /// Transforms one column of eight values.
        /// </summary>
        /// <param name="v0">Row 0.</param>
        /// <param name="v1">Row 1.</param>
        /// <param name="v2">Row 2.</param>
        /// <param name="v3">Row 3.</param>
        /// <param name="v4">Row 4.</param>
        /// <param name="v5">Row 5.</param>
        /// <param name="v6">Row 6.</param>
        /// <param name="v7">Row 7.</param>
        public static abstract void Invoke(ref float v0, ref float v1, ref float v2, ref float v3, ref float v4, ref float v5, ref float v6, ref float v7);

        /// <summary>
        /// Transforms four columns of eight values.
        /// </summary>
        /// <param name="v0">Row 0.</param>
        /// <param name="v1">Row 1.</param>
        /// <param name="v2">Row 2.</param>
        /// <param name="v3">Row 3.</param>
        /// <param name="v4">Row 4.</param>
        /// <param name="v5">Row 5.</param>
        /// <param name="v6">Row 6.</param>
        /// <param name="v7">Row 7.</param>
        public static abstract void Invoke(
            ref Vector128<float> v0,
            ref Vector128<float> v1,
            ref Vector128<float> v2,
            ref Vector128<float> v3,
            ref Vector128<float> v4,
            ref Vector128<float> v5,
            ref Vector128<float> v6,
            ref Vector128<float> v7);

        /// <summary>
        /// Transforms eight columns of eight values.
        /// </summary>
        /// <param name="v0">Row 0.</param>
        /// <param name="v1">Row 1.</param>
        /// <param name="v2">Row 2.</param>
        /// <param name="v3">Row 3.</param>
        /// <param name="v4">Row 4.</param>
        /// <param name="v5">Row 5.</param>
        /// <param name="v6">Row 6.</param>
        /// <param name="v7">Row 7.</param>
        public static abstract void Invoke(
            ref Vector256<float> v0,
            ref Vector256<float> v1,
            ref Vector256<float> v2,
            ref Vector256<float> v3,
            ref Vector256<float> v4,
            ref Vector256<float> v5,
            ref Vector256<float> v6,
            ref Vector256<float> v7);

        /// <summary>
        /// Transforms sixteen columns of eight values.
        /// </summary>
        /// <param name="v0">Row 0.</param>
        /// <param name="v1">Row 1.</param>
        /// <param name="v2">Row 2.</param>
        /// <param name="v3">Row 3.</param>
        /// <param name="v4">Row 4.</param>
        /// <param name="v5">Row 5.</param>
        /// <param name="v6">Row 6.</param>
        /// <param name="v7">Row 7.</param>
        public static abstract void Invoke(
            ref Vector512<float> v0,
            ref Vector512<float> v1,
            ref Vector512<float> v2,
            ref Vector512<float> v3,
            ref Vector512<float> v4,
            ref Vector512<float> v5,
            ref Vector512<float> v6,
            ref Vector512<float> v7);
    }

    /// <summary>
    /// Applies a two-dimensional 8x8 transform to one block with the widest supported width.
    /// </summary>
    /// <typeparam name="TOperator">The one-dimensional transform.</typeparam>
    /// <param name="source">The first input value. The method reads 8 rows of 8 values.</param>
    /// <param name="sourceStride">The distance between two input rows, in floats.</param>
    /// <param name="destination">The first output value. The method writes 8 rows of 8 values.</param>
    /// <param name="destinationStride">The distance between two output rows, in floats.</param>
    /// <remarks>
    /// The <see cref="Vector512{T}"/> form needs two blocks. Thus one block uses the <see cref="Vector256{T}"/> form when it is
    /// available. The scalar form copies the rows to a <see cref="Block8x8F"/> and transforms the block in memory.
    /// </remarks>
    private static void TransformBlock<TOperator>(ref float source, nuint sourceStride, ref float destination, nuint destinationStride)
        where TOperator : struct, ITransformOperator
    {
        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<float> v0 = Vector256.LoadUnsafe(ref source);
            Vector256<float> v1 = Vector256.LoadUnsafe(ref source, sourceStride);
            Vector256<float> v2 = Vector256.LoadUnsafe(ref source, 2 * sourceStride);
            Vector256<float> v3 = Vector256.LoadUnsafe(ref source, 3 * sourceStride);
            Vector256<float> v4 = Vector256.LoadUnsafe(ref source, 4 * sourceStride);
            Vector256<float> v5 = Vector256.LoadUnsafe(ref source, 5 * sourceStride);
            Vector256<float> v6 = Vector256.LoadUnsafe(ref source, 6 * sourceStride);
            Vector256<float> v7 = Vector256.LoadUnsafe(ref source, 7 * sourceStride);

            Transform<TOperator>(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7);

            v0.StoreUnsafe(ref destination);
            v1.StoreUnsafe(ref destination, destinationStride);
            v2.StoreUnsafe(ref destination, 2 * destinationStride);
            v3.StoreUnsafe(ref destination, 3 * destinationStride);
            v4.StoreUnsafe(ref destination, 4 * destinationStride);
            v5.StoreUnsafe(ref destination, 5 * destinationStride);
            v6.StoreUnsafe(ref destination, 6 * destinationStride);
            v7.StoreUnsafe(ref destination, 7 * destinationStride);
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            Vector128<float> l0 = Vector128.LoadUnsafe(ref source);
            Vector128<float> r0 = Vector128.LoadUnsafe(ref source, 4);
            Vector128<float> l1 = Vector128.LoadUnsafe(ref source, sourceStride);
            Vector128<float> r1 = Vector128.LoadUnsafe(ref source, sourceStride + 4);
            Vector128<float> l2 = Vector128.LoadUnsafe(ref source, 2 * sourceStride);
            Vector128<float> r2 = Vector128.LoadUnsafe(ref source, (2 * sourceStride) + 4);
            Vector128<float> l3 = Vector128.LoadUnsafe(ref source, 3 * sourceStride);
            Vector128<float> r3 = Vector128.LoadUnsafe(ref source, (3 * sourceStride) + 4);
            Vector128<float> l4 = Vector128.LoadUnsafe(ref source, 4 * sourceStride);
            Vector128<float> r4 = Vector128.LoadUnsafe(ref source, (4 * sourceStride) + 4);
            Vector128<float> l5 = Vector128.LoadUnsafe(ref source, 5 * sourceStride);
            Vector128<float> r5 = Vector128.LoadUnsafe(ref source, (5 * sourceStride) + 4);
            Vector128<float> l6 = Vector128.LoadUnsafe(ref source, 6 * sourceStride);
            Vector128<float> r6 = Vector128.LoadUnsafe(ref source, (6 * sourceStride) + 4);
            Vector128<float> l7 = Vector128.LoadUnsafe(ref source, 7 * sourceStride);
            Vector128<float> r7 = Vector128.LoadUnsafe(ref source, (7 * sourceStride) + 4);

            Transform<TOperator>(
                ref l0,
                ref l1,
                ref l2,
                ref l3,
                ref l4,
                ref l5,
                ref l6,
                ref l7,
                ref r0,
                ref r1,
                ref r2,
                ref r3,
                ref r4,
                ref r5,
                ref r6,
                ref r7);

            l0.StoreUnsafe(ref destination);
            r0.StoreUnsafe(ref destination, 4);
            l1.StoreUnsafe(ref destination, destinationStride);
            r1.StoreUnsafe(ref destination, destinationStride + 4);
            l2.StoreUnsafe(ref destination, 2 * destinationStride);
            r2.StoreUnsafe(ref destination, (2 * destinationStride) + 4);
            l3.StoreUnsafe(ref destination, 3 * destinationStride);
            r3.StoreUnsafe(ref destination, (3 * destinationStride) + 4);
            l4.StoreUnsafe(ref destination, 4 * destinationStride);
            r4.StoreUnsafe(ref destination, (4 * destinationStride) + 4);
            l5.StoreUnsafe(ref destination, 5 * destinationStride);
            r5.StoreUnsafe(ref destination, (5 * destinationStride) + 4);
            l6.StoreUnsafe(ref destination, 6 * destinationStride);
            r6.StoreUnsafe(ref destination, (6 * destinationStride) + 4);
            l7.StoreUnsafe(ref destination, 7 * destinationStride);
            r7.StoreUnsafe(ref destination, (7 * destinationStride) + 4);
        }
        else
        {
            // The block is a 256-byte value on the stack. It gives the scalar form the contiguous rows that it transforms in place.
            Block8x8F block = default;
            ref float origin = ref Unsafe.As<Block8x8F, float>(ref block);
            for (nuint row = 0; row < 8; row++)
            {
                MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref source, row * sourceStride), 8)
                    .CopyTo(MemoryMarshal.CreateSpan(ref Unsafe.Add(ref origin, row * 8), 8));
            }

            Transform<TOperator>(ref block);

            for (nuint row = 0; row < 8; row++)
            {
                MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref origin, row * 8), 8)
                    .CopyTo(MemoryMarshal.CreateSpan(ref Unsafe.Add(ref destination, row * destinationStride), 8));
            }
        }
    }

    /// <summary>
    /// Applies a two-dimensional 8x8 transform to two blocks in <see cref="Vector512{T}"/> registers.
    /// </summary>
    /// <typeparam name="TOperator">The one-dimensional transform.</typeparam>
    /// <param name="firstSource">The first input value of the first block.</param>
    /// <param name="secondSource">The first input value of the second block.</param>
    /// <param name="sourceStride">The distance between two input rows of each block, in floats.</param>
    /// <param name="firstDestination">The first output value of the first block.</param>
    /// <param name="secondDestination">The first output value of the second block.</param>
    /// <param name="destinationStride">The distance between two output rows of each block, in floats.</param>
    /// <remarks>
    /// Call this method only when <see cref="Vector512.IsHardwareAccelerated"/> is <see langword="true"/>. When the two blocks are
    /// adjacent in one row, each 256-bit load or store reads or writes the row of one block. The JIT can fold such a load into the
    /// insert of the upper half.
    /// </remarks>
    private static void TransformBlock<TOperator>(
        ref float firstSource,
        ref float secondSource,
        nuint sourceStride,
        ref float firstDestination,
        ref float secondDestination,
        nuint destinationStride)
        where TOperator : struct, ITransformOperator
    {
        Vector512<float> v0 = Vector512.Create(Vector256.LoadUnsafe(ref firstSource), Vector256.LoadUnsafe(ref secondSource));
        Vector512<float> v1 = Vector512.Create(Vector256.LoadUnsafe(ref firstSource, sourceStride), Vector256.LoadUnsafe(ref secondSource, sourceStride));

        Vector512<float> v2 = Vector512.Create(
            Vector256.LoadUnsafe(ref firstSource, 2 * sourceStride),
            Vector256.LoadUnsafe(ref secondSource, 2 * sourceStride));

        Vector512<float> v3 = Vector512.Create(
            Vector256.LoadUnsafe(ref firstSource, 3 * sourceStride),
            Vector256.LoadUnsafe(ref secondSource, 3 * sourceStride));

        Vector512<float> v4 = Vector512.Create(
            Vector256.LoadUnsafe(ref firstSource, 4 * sourceStride),
            Vector256.LoadUnsafe(ref secondSource, 4 * sourceStride));

        Vector512<float> v5 = Vector512.Create(
            Vector256.LoadUnsafe(ref firstSource, 5 * sourceStride),
            Vector256.LoadUnsafe(ref secondSource, 5 * sourceStride));

        Vector512<float> v6 = Vector512.Create(
            Vector256.LoadUnsafe(ref firstSource, 6 * sourceStride),
            Vector256.LoadUnsafe(ref secondSource, 6 * sourceStride));

        Vector512<float> v7 = Vector512.Create(
            Vector256.LoadUnsafe(ref firstSource, 7 * sourceStride),
            Vector256.LoadUnsafe(ref secondSource, 7 * sourceStride));

        Transform<TOperator>(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7);

        // The low 256 bits hold row r of the first block. The high 256 bits hold row r of the second block.
        v0.GetLower().StoreUnsafe(ref firstDestination);
        v0.GetUpper().StoreUnsafe(ref secondDestination);
        v1.GetLower().StoreUnsafe(ref firstDestination, destinationStride);
        v1.GetUpper().StoreUnsafe(ref secondDestination, destinationStride);
        v2.GetLower().StoreUnsafe(ref firstDestination, 2 * destinationStride);
        v2.GetUpper().StoreUnsafe(ref secondDestination, 2 * destinationStride);
        v3.GetLower().StoreUnsafe(ref firstDestination, 3 * destinationStride);
        v3.GetUpper().StoreUnsafe(ref secondDestination, 3 * destinationStride);
        v4.GetLower().StoreUnsafe(ref firstDestination, 4 * destinationStride);
        v4.GetUpper().StoreUnsafe(ref secondDestination, 4 * destinationStride);
        v5.GetLower().StoreUnsafe(ref firstDestination, 5 * destinationStride);
        v5.GetUpper().StoreUnsafe(ref secondDestination, 5 * destinationStride);
        v6.GetLower().StoreUnsafe(ref firstDestination, 6 * destinationStride);
        v6.GetUpper().StoreUnsafe(ref secondDestination, 6 * destinationStride);
        v7.GetLower().StoreUnsafe(ref firstDestination, 7 * destinationStride);
        v7.GetUpper().StoreUnsafe(ref secondDestination, 7 * destinationStride);
    }

    /// <summary>
    /// Applies the two-dimensional transform to one block in memory, one column at a time.
    /// </summary>
    /// <typeparam name="TOperator">The one-dimensional transform.</typeparam>
    /// <param name="block">The block.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Transform<TOperator>(ref Block8x8F block)
        where TOperator : struct, ITransformOperator
    {
        TransformColumns<TOperator>(ref block);
        block.TransposeInPlace();
        TransformColumns<TOperator>(ref block);
    }

    /// <summary>
    /// Applies the one-dimensional transform to each column of one block in memory.
    /// </summary>
    /// <typeparam name="TOperator">The one-dimensional transform.</typeparam>
    /// <param name="block">The block.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void TransformColumns<TOperator>(ref Block8x8F block)
        where TOperator : struct, ITransformOperator
    {
        ref float origin = ref Unsafe.As<Block8x8F, float>(ref block);
        for (nuint column = 0; column < 8; column++)
        {
            ref float top = ref Unsafe.Add(ref origin, column);
            TOperator.Invoke(
                ref top,
                ref Unsafe.Add(ref top, 8),
                ref Unsafe.Add(ref top, 16),
                ref Unsafe.Add(ref top, 24),
                ref Unsafe.Add(ref top, 32),
                ref Unsafe.Add(ref top, 40),
                ref Unsafe.Add(ref top, 48),
                ref Unsafe.Add(ref top, 56));
        }
    }

    /// <summary>
    /// Applies the two-dimensional transform to one block in registers. Each row uses two registers.
    /// </summary>
    /// <typeparam name="TOperator">The one-dimensional transform.</typeparam>
    /// <param name="left0">Row 0, columns 0 to 3.</param>
    /// <param name="left1">Row 1, columns 0 to 3.</param>
    /// <param name="left2">Row 2, columns 0 to 3.</param>
    /// <param name="left3">Row 3, columns 0 to 3.</param>
    /// <param name="left4">Row 4, columns 0 to 3.</param>
    /// <param name="left5">Row 5, columns 0 to 3.</param>
    /// <param name="left6">Row 6, columns 0 to 3.</param>
    /// <param name="left7">Row 7, columns 0 to 3.</param>
    /// <param name="right0">Row 0, columns 4 to 7.</param>
    /// <param name="right1">Row 1, columns 4 to 7.</param>
    /// <param name="right2">Row 2, columns 4 to 7.</param>
    /// <param name="right3">Row 3, columns 4 to 7.</param>
    /// <param name="right4">Row 4, columns 4 to 7.</param>
    /// <param name="right5">Row 5, columns 4 to 7.</param>
    /// <param name="right6">Row 6, columns 4 to 7.</param>
    /// <param name="right7">Row 7, columns 4 to 7.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Transform<TOperator>(
        ref Vector128<float> left0,
        ref Vector128<float> left1,
        ref Vector128<float> left2,
        ref Vector128<float> left3,
        ref Vector128<float> left4,
        ref Vector128<float> left5,
        ref Vector128<float> left6,
        ref Vector128<float> left7,
        ref Vector128<float> right0,
        ref Vector128<float> right1,
        ref Vector128<float> right2,
        ref Vector128<float> right3,
        ref Vector128<float> right4,
        ref Vector128<float> right5,
        ref Vector128<float> right6,
        ref Vector128<float> right7)
        where TOperator : struct, ITransformOperator
    {
        TOperator.Invoke(ref left0, ref left1, ref left2, ref left3, ref left4, ref left5, ref left6, ref left7);
        TOperator.Invoke(ref right0, ref right1, ref right2, ref right3, ref right4, ref right5, ref right6, ref right7);

        Block8x8F.TransposeOperator.Invoke(
            ref left0,
            ref left1,
            ref left2,
            ref left3,
            ref left4,
            ref left5,
            ref left6,
            ref left7,
            ref right0,
            ref right1,
            ref right2,
            ref right3,
            ref right4,
            ref right5,
            ref right6,
            ref right7);

        TOperator.Invoke(ref left0, ref left1, ref left2, ref left3, ref left4, ref left5, ref left6, ref left7);
        TOperator.Invoke(ref right0, ref right1, ref right2, ref right3, ref right4, ref right5, ref right6, ref right7);
    }

    /// <summary>
    /// Applies the two-dimensional transform to one block in registers. Each register holds one row.
    /// </summary>
    /// <typeparam name="TOperator">The one-dimensional transform.</typeparam>
    /// <param name="v0">Row 0.</param>
    /// <param name="v1">Row 1.</param>
    /// <param name="v2">Row 2.</param>
    /// <param name="v3">Row 3.</param>
    /// <param name="v4">Row 4.</param>
    /// <param name="v5">Row 5.</param>
    /// <param name="v6">Row 6.</param>
    /// <param name="v7">Row 7.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Transform<TOperator>(
        ref Vector256<float> v0,
        ref Vector256<float> v1,
        ref Vector256<float> v2,
        ref Vector256<float> v3,
        ref Vector256<float> v4,
        ref Vector256<float> v5,
        ref Vector256<float> v6,
        ref Vector256<float> v7)
        where TOperator : struct, ITransformOperator
    {
        TOperator.Invoke(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7);
        Block8x8F.TransposeOperator.Invoke(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7);
        TOperator.Invoke(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7);
    }

    /// <summary>
    /// Applies the two-dimensional transform to two blocks in registers. Each register holds the same row of both blocks.
    /// </summary>
    /// <typeparam name="TOperator">The one-dimensional transform.</typeparam>
    /// <param name="v0">Row 0 of both blocks.</param>
    /// <param name="v1">Row 1 of both blocks.</param>
    /// <param name="v2">Row 2 of both blocks.</param>
    /// <param name="v3">Row 3 of both blocks.</param>
    /// <param name="v4">Row 4 of both blocks.</param>
    /// <param name="v5">Row 5 of both blocks.</param>
    /// <param name="v6">Row 6 of both blocks.</param>
    /// <param name="v7">Row 7 of both blocks.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Transform<TOperator>(
        ref Vector512<float> v0,
        ref Vector512<float> v1,
        ref Vector512<float> v2,
        ref Vector512<float> v3,
        ref Vector512<float> v4,
        ref Vector512<float> v5,
        ref Vector512<float> v6,
        ref Vector512<float> v7)
        where TOperator : struct, ITransformOperator
    {
        TOperator.Invoke(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7);
        Block8x8F.TransposeOperator.Invoke(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7);
        TOperator.Invoke(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7);
    }

    /// <summary>
    /// Transforms contiguous columns along one axis. Source and destination must not overlap.
    /// </summary>
    /// <param name="source">The input matrix from its logical origin.</param>
    /// <param name="sourceStride">The source row stride in floats.</param>
    /// <param name="destination">The output matrix from its logical origin.</param>
    /// <param name="destinationStride">The destination row stride in floats.</param>
    /// <param name="length">The transform axis length, a power of two from one through 256.</param>
    /// <param name="columns">The number of independent columns.</param>
    /// <param name="scratch">
    /// The caller-owned butterfly storage: three axis-length batches, each reserving Vector512&lt;float&gt;.Count floats per value.
    /// </param>
    /// <param name="inverse">Whether to reconstruct spatial values instead of normalized coefficients.</param>
    private static void TransformAxis(
        ReadOnlySpan<float> source,
        int sourceStride,
        Span<float> destination,
        int destinationStride,
        int length,
        int columns,
        Span<float> scratch,
        bool inverse)
    {
        // Register lanes never cross columns. The same butterfly order therefore applies to every supported SIMD width and the scalar tail.
        int start = 0;
        if (Vector512.IsHardwareAccelerated && columns >= Vector512<float>.Count)
        {
            int count = (int)columns.Vector512Count<float>() * Vector512<float>.Count;
            TransformColumns<Vector512<float>, Vector512Operator>(source, sourceStride, destination, destinationStride, length, start, count, scratch, inverse);
            start += count;
        }

        if (Vector256.IsHardwareAccelerated && columns - start >= Vector256<float>.Count)
        {
            int count = (int)(columns - start).Vector256Count<float>() * Vector256<float>.Count;
            TransformColumns<Vector256<float>, Vector256Operator>(source, sourceStride, destination, destinationStride, length, start, count, scratch, inverse);
            start += count;
        }

        if (Vector128.IsHardwareAccelerated && columns - start >= Vector128<float>.Count)
        {
            int count = (int)(columns - start).Vector128Count<float>() * Vector128<float>.Count;
            TransformColumns<Vector128<float>, Vector128Operator>(source, sourceStride, destination, destinationStride, length, start, count, scratch, inverse);
            start += count;
        }

        if (start < columns)
        {
            TransformColumns<float, ScalarOperator>(source, sourceStride, destination, destinationStride, length, start, columns - start, scratch, inverse);
        }
    }

    /// <summary>
    /// Loads and transforms complete batches of independent columns with one arithmetic implementation.
    /// </summary>
    /// <typeparam name="TLanes">The scalar or SIMD lane storage.</typeparam>
    /// <typeparam name="TOperator">The arithmetic for that storage.</typeparam>
    /// <param name="source">The input matrix.</param>
    /// <param name="sourceStride">The source row stride.</param>
    /// <param name="destination">The output matrix.</param>
    /// <param name="destinationStride">The output row stride.</param>
    /// <param name="length">The transform axis length.</param>
    /// <param name="start">The first column.</param>
    /// <param name="count">The number of columns, a multiple of the lane count.</param>
    /// <param name="scratch">The loaded values followed by recursive storage. Fixed eight-point axes do not use it.</param>
    /// <param name="inverse">Whether to apply the inverse transform.</param>
    private static void TransformColumns<TLanes, TOperator>(
        ReadOnlySpan<float> source,
        int sourceStride,
        Span<float> destination,
        int destinationStride,
        int length,
        int start,
        int count,
        Span<float> scratch,
        bool inverse)
        where TLanes : unmanaged
        where TOperator : struct, ILaneOperator<TLanes>
    {
        ref float input = ref MemoryMarshal.GetReference(source);
        ref float output = ref MemoryMarshal.GetReference(destination);
        int lanes = Unsafe.SizeOf<TLanes>() / sizeof(float);

        // Small inverse axes fit in local lane values. Read each column batch directly, keep the complete
        // butterfly in those values, then store once. No axis scratch is needed between these operations.
        // The same lane operator supplies scalar, 128-bit, 256-bit and 512-bit arithmetic.
        if (inverse && length == 8)
        {
            for (int column = start; column < start + count; column += lanes)
            {
                TLanes v0 = TOperator.Load(ref Unsafe.Add(ref input, column));
                TLanes v1 = TOperator.Load(ref Unsafe.Add(ref input, sourceStride + column));
                TLanes v2 = TOperator.Load(ref Unsafe.Add(ref input, (2 * sourceStride) + column));
                TLanes v3 = TOperator.Load(ref Unsafe.Add(ref input, (3 * sourceStride) + column));
                TLanes v4 = TOperator.Load(ref Unsafe.Add(ref input, (4 * sourceStride) + column));
                TLanes v5 = TOperator.Load(ref Unsafe.Add(ref input, (5 * sourceStride) + column));
                TLanes v6 = TOperator.Load(ref Unsafe.Add(ref input, (6 * sourceStride) + column));
                TLanes v7 = TOperator.Load(ref Unsafe.Add(ref input, (7 * sourceStride) + column));

                Inverse8<TLanes, TOperator>(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7);
                TOperator.Store(v0, ref Unsafe.Add(ref output, column));
                TOperator.Store(v1, ref Unsafe.Add(ref output, destinationStride + column));
                TOperator.Store(v2, ref Unsafe.Add(ref output, (2 * destinationStride) + column));
                TOperator.Store(v3, ref Unsafe.Add(ref output, (3 * destinationStride) + column));
                TOperator.Store(v4, ref Unsafe.Add(ref output, (4 * destinationStride) + column));
                TOperator.Store(v5, ref Unsafe.Add(ref output, (5 * destinationStride) + column));
                TOperator.Store(v6, ref Unsafe.Add(ref output, (6 * destinationStride) + column));
                TOperator.Store(v7, ref Unsafe.Add(ref output, (7 * destinationStride) + column));
            }

            return;
        }

        // Keep the direction decision outside the column traversal. Both directions retain their
        // eight loaded values in lanes, but only the forward transform applies per-axis normalization.
        if (!inverse && length == 8)
        {
            for (int column = start; column < start + count; column += lanes)
            {
                TLanes v0 = TOperator.Load(ref Unsafe.Add(ref input, column));
                TLanes v1 = TOperator.Load(ref Unsafe.Add(ref input, sourceStride + column));
                TLanes v2 = TOperator.Load(ref Unsafe.Add(ref input, (2 * sourceStride) + column));
                TLanes v3 = TOperator.Load(ref Unsafe.Add(ref input, (3 * sourceStride) + column));
                TLanes v4 = TOperator.Load(ref Unsafe.Add(ref input, (4 * sourceStride) + column));
                TLanes v5 = TOperator.Load(ref Unsafe.Add(ref input, (5 * sourceStride) + column));
                TLanes v6 = TOperator.Load(ref Unsafe.Add(ref input, (6 * sourceStride) + column));
                TLanes v7 = TOperator.Load(ref Unsafe.Add(ref input, (7 * sourceStride) + column));
                Forward8<TLanes, TOperator>(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7);

                // Each forward axis contributes its own 1/8 scale. Keep this multiplication
                // after the complete butterfly, as in the general normalized transform.
                TOperator.Store(TOperator.Multiply(v0, .125F), ref Unsafe.Add(ref output, column));
                TOperator.Store(TOperator.Multiply(v1, .125F), ref Unsafe.Add(ref output, destinationStride + column));
                TOperator.Store(TOperator.Multiply(v2, .125F), ref Unsafe.Add(ref output, (2 * destinationStride) + column));
                TOperator.Store(TOperator.Multiply(v3, .125F), ref Unsafe.Add(ref output, (3 * destinationStride) + column));
                TOperator.Store(TOperator.Multiply(v4, .125F), ref Unsafe.Add(ref output, (4 * destinationStride) + column));
                TOperator.Store(TOperator.Multiply(v5, .125F), ref Unsafe.Add(ref output, (5 * destinationStride) + column));
                TOperator.Store(TOperator.Multiply(v6, .125F), ref Unsafe.Add(ref output, (6 * destinationStride) + column));
                TOperator.Store(TOperator.Multiply(v7, .125F), ref Unsafe.Add(ref output, (7 * destinationStride) + column));
            }

            return;
        }

        if (inverse && length == 4)
        {
            for (int column = start; column < start + count; column += lanes)
            {
                TLanes v0 = TOperator.Load(ref Unsafe.Add(ref input, column));
                TLanes v1 = TOperator.Load(ref Unsafe.Add(ref input, sourceStride + column));
                TLanes v2 = TOperator.Load(ref Unsafe.Add(ref input, (2 * sourceStride) + column));
                TLanes v3 = TOperator.Load(ref Unsafe.Add(ref input, (3 * sourceStride) + column));

                Inverse4<TLanes, TOperator>(ref v0, ref v1, ref v2, ref v3);
                TOperator.Store(v0, ref Unsafe.Add(ref output, column));
                TOperator.Store(v1, ref Unsafe.Add(ref output, destinationStride + column));
                TOperator.Store(v2, ref Unsafe.Add(ref output, (2 * destinationStride) + column));
                TOperator.Store(v3, ref Unsafe.Add(ref output, (3 * destinationStride) + column));
            }

            return;
        }

        if (inverse && length == 2)
        {
            for (int column = start; column < start + count; column += lanes)
            {
                TLanes first = TOperator.Load(ref Unsafe.Add(ref input, column));
                TLanes second = TOperator.Load(ref Unsafe.Add(ref input, sourceStride + column));
                TOperator.Store(TOperator.Add(first, second), ref Unsafe.Add(ref output, column));
                TOperator.Store(TOperator.Subtract(first, second), ref Unsafe.Add(ref output, destinationStride + column));
            }

            return;
        }

        if (inverse && length == 32)
        {
            // Each lane carries one complete column. The fixed network loads every frequency before its first store,
            // so these columns need no values plane or recursive split copies.
            for (int column = start; column < start + count; column += lanes)
            {
                Inverse32<TLanes, TOperator>(ref Unsafe.Add(ref input, column), sourceStride, ref Unsafe.Add(ref output, column), destinationStride);
            }

            return;
        }

        if (inverse && length == 64)
        {
            // The caller reserves three longest-axis batches. This worker uses only one 64-value batch for its two
            // 32-point halves. It reads source columns directly and writes their symmetric outputs directly.
            Span<TLanes> split = MemoryMarshal.Cast<float, TLanes>(scratch)[..64];
            for (int column = start; column < start + count; column += lanes)
            {
                Inverse64<TLanes, TOperator>(ref Unsafe.Add(ref input, column), sourceStride, ref Unsafe.Add(ref output, column), destinationStride, split);
            }

            return;
        }

        Span<TLanes> storage = MemoryMarshal.Cast<float, TLanes>(scratch);
        if (!inverse && length > 8)
        {
            for (int column = start; column < start + count; column += lanes)
            {
                ForwardLarge<TLanes, TOperator>(
                    ref Unsafe.Add(ref input, column),
                    sourceStride,
                    ref Unsafe.Add(ref output, column),
                    destinationStride,
                    length,
                    storage);
            }

            return;
        }

        Span<TLanes> values = storage[..length];
        Span<TLanes> temporary = storage[length..];
        for (int column = start; column < start + count; column += lanes)
        {
            for (int i = 0; i < length; i++)
            {
                values[i] = TOperator.Load(ref Unsafe.Add(ref input, (i * sourceStride) + column));
            }

            if (inverse)
            {
                Inverse<TLanes, TOperator>(values, temporary);
            }
            else
            {
                Forward<TLanes, TOperator>(values, temporary);
            }

            // Forward JPEG XL coefficients include 1/N on each axis. The inverse uses the unscaled butterfly outputs.
            float scale = inverse ? 1F : 1F / length;
            for (int i = 0; i < length; i++)
            {
                TLanes value = inverse ? values[i] : TOperator.Multiply(values[i], scale);
                TOperator.Store(value, ref Unsafe.Add(ref output, (i * destinationStride) + column));
            }
        }
    }

    /// <summary>
    /// Applies the inverse radix-two network in place, using fixed butterflies at its small leaves.
    /// </summary>
    /// <typeparam name="TLanes">The independent column lanes.</typeparam>
    /// <typeparam name="TOperator">The arithmetic implementation.</typeparam>
    /// <param name="values">The frequency values, then spatial values.</param>
    /// <param name="temporary">At least twice the number of values. Axes of eight or fewer values do not use it.</param>
    private static void Inverse<TLanes, TOperator>(Span<TLanes> values, Span<TLanes> temporary)
        where TLanes : unmanaged
        where TOperator : struct, ILaneOperator<TLanes>
    {
        int length = values.Length;
        if (length == 1)
        {
            return;
        }

        if (length == 2)
        {
            TLanes first = values[0];
            values[0] = TOperator.Add(first, values[1]);
            values[1] = TOperator.Subtract(first, values[1]);
            return;
        }

        // Larger transforms reach these same fixed leaves. Their values already occupy axis scratch,
        // but the leaf itself needs no even/odd copy or recursive call.
        ref TLanes firstValue = ref MemoryMarshal.GetReference(values);
        if (length == 4)
        {
            Inverse4<TLanes, TOperator>(
                ref firstValue, ref Unsafe.Add(ref firstValue, 1), ref Unsafe.Add(ref firstValue, 2), ref Unsafe.Add(ref firstValue, 3));

            return;
        }

        if (length == 8)
        {
            Inverse8<TLanes, TOperator>(
                ref firstValue,
                ref Unsafe.Add(ref firstValue, 1),
                ref Unsafe.Add(ref firstValue, 2),
                ref Unsafe.Add(ref firstValue, 3),
                ref Unsafe.Add(ref firstValue, 4),
                ref Unsafe.Add(ref firstValue, 5),
                ref Unsafe.Add(ref firstValue, 6),
                ref Unsafe.Add(ref firstValue, 7));

            return;
        }

        if (length is 32 or 64)
        {
            // The same fixed workers also serve the children of 128- and 256-point axes. Their contiguous lane rows
            // already occupy the caller's workspace. Reinterpret those rows without copying or changing lane order.
            ref float firstColumn = ref Unsafe.As<TLanes, float>(ref firstValue);
            int lanes = Unsafe.SizeOf<TLanes>() / sizeof(float);
            if (length == 32)
            {
                Inverse32<TLanes, TOperator>(ref firstColumn, lanes, ref firstColumn, lanes);
            }
            else
            {
                Inverse64<TLanes, TOperator>(ref firstColumn, lanes, ref firstColumn, lanes, temporary[..64]);
            }

            return;
        }

        int half = length / 2;
        Span<TLanes> even = temporary[..half];
        Span<TLanes> odd = temporary.Slice(half, half);
        for (int i = 0; i < half; i++)
        {
            even[i] = values[2 * i];
            odd[i] = values[(2 * i) + 1];
        }

        Inverse<TLanes, TOperator>(even, temporary[length..]);

        // Reverse traversal retains the original preceding odd coefficient. This is the transpose of the forward adjacent-sum stage.
        for (int i = half - 1; i > 0; i--)
        {
            odd[i] = TOperator.Add(odd[i], odd[i - 1]);
        }

        odd[0] = TOperator.Multiply(odd[0], RootTwo);
        Inverse<TLanes, TOperator>(odd, temporary[length..]);
        ReadOnlySpan<float> multipliers = GetMultipliers(length);
        for (int i = 0; i < half; i++)
        {
            values[i] = TOperator.MultiplyAdd(odd[i], multipliers[i], even[i]);
            values[length - i - 1] = TOperator.MultiplyAdd(odd[i], -multipliers[i], even[i]);
        }
    }

    /// <summary>
    /// Reconstructs four frequency values with the fixed inverse radix-two butterfly.
    /// </summary>
    /// <typeparam name="TLanes">Independent column values, with one column in each scalar or SIMD lane.</typeparam>
    /// <typeparam name="TOperator">The existing arithmetic for those lanes.</typeparam>
    /// <param name="v0">Frequency zero, replaced by spatial position zero.</param>
    /// <param name="v1">Frequency one, replaced by spatial position one.</param>
    /// <param name="v2">Frequency two, replaced by spatial position two.</param>
    /// <param name="v3">Frequency three, replaced by spatial position three.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Inverse4<TLanes, TOperator>(ref TLanes v0, ref TLanes v1, ref TLanes v2, ref TLanes v3)
        where TLanes : unmanaged
        where TOperator : struct, ILaneOperator<TLanes>
    {
        // These are the even/odd split, the two-point leaves and the transposed butterfly stage of the four-point inverse DCT.
        // Form every input-dependent value before replacing the distinct outputs. Addition order and rounding
        // match the general network: the preceding odd coefficient is added before the first one is scaled.
        TLanes even0 = TOperator.Add(v0, v2);
        TLanes even1 = TOperator.Subtract(v0, v2);
        TLanes adjacent = TOperator.Add(v3, v1);
        TLanes scaled = TOperator.Multiply(v1, RootTwo);
        TLanes odd0 = TOperator.Add(scaled, adjacent);
        TLanes odd1 = TOperator.Subtract(scaled, adjacent);
        ReadOnlySpan<float> multipliers = Multipliers4;

        // Paired outputs use the same even value and opposite odd multipliers. The inverse has no 1/N scale.
        v0 = TOperator.MultiplyAdd(odd0, multipliers[0], even0);
        v3 = TOperator.MultiplyAdd(odd0, -multipliers[0], even0);
        v1 = TOperator.MultiplyAdd(odd1, multipliers[1], even1);
        v2 = TOperator.MultiplyAdd(odd1, -multipliers[1], even1);
    }

    /// <summary>
    /// Reconstructs eight frequency values with two fixed four-point butterflies and their final symmetric pairs.
    /// </summary>
    /// <typeparam name="TLanes">Independent column values, with one column in each scalar or SIMD lane.</typeparam>
    /// <typeparam name="TOperator">The existing arithmetic for those lanes.</typeparam>
    /// <param name="v0">Frequency zero, replaced by spatial position zero.</param>
    /// <param name="v1">Frequency one, replaced by spatial position one.</param>
    /// <param name="v2">Frequency two, replaced by spatial position two.</param>
    /// <param name="v3">Frequency three, replaced by spatial position three.</param>
    /// <param name="v4">Frequency four, replaced by spatial position four.</param>
    /// <param name="v5">Frequency five, replaced by spatial position five.</param>
    /// <param name="v6">Frequency six, replaced by spatial position six.</param>
    /// <param name="v7">Frequency seven, replaced by spatial position seven.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Inverse8<TLanes, TOperator>(
        ref TLanes v0, ref TLanes v1, ref TLanes v2, ref TLanes v3, ref TLanes v4, ref TLanes v5, ref TLanes v6, ref TLanes v7)
        where TLanes : unmanaged
        where TOperator : struct, ILaneOperator<TLanes>
    {
        TLanes even0 = v0;
        TLanes even1 = v2;
        TLanes even2 = v4;
        TLanes even3 = v6;
        Inverse4<TLanes, TOperator>(ref even0, ref even1, ref even2, ref even3);

        // The transposed butterfly stage adds each original odd coefficient to its predecessor. Separate locals retain those
        // originals without a temporary span. Each lane follows the native eight-point network independently.
        TLanes odd0 = TOperator.Multiply(v1, RootTwo);
        TLanes odd1 = TOperator.Add(v3, v1);
        TLanes odd2 = TOperator.Add(v5, v3);
        TLanes odd3 = TOperator.Add(v7, v5);
        Inverse4<TLanes, TOperator>(ref odd0, ref odd1, ref odd2, ref odd3);
        ReadOnlySpan<float> multipliers = Multipliers8;

        // The final stage joins even and odd frequencies into reversed output pairs, with no normalization.
        v0 = TOperator.MultiplyAdd(odd0, multipliers[0], even0);
        v7 = TOperator.MultiplyAdd(odd0, -multipliers[0], even0);
        v1 = TOperator.MultiplyAdd(odd1, multipliers[1], even1);
        v6 = TOperator.MultiplyAdd(odd1, -multipliers[1], even1);
        v2 = TOperator.MultiplyAdd(odd2, multipliers[2], even2);
        v5 = TOperator.MultiplyAdd(odd2, -multipliers[2], even2);
        v3 = TOperator.MultiplyAdd(odd3, multipliers[3], even3);
        v4 = TOperator.MultiplyAdd(odd3, -multipliers[3], even3);
    }

    /// <summary>
    /// Reconstructs 64-point columns through two fixed 32-point butterflies and their symmetric output pairs.
    /// </summary>
    /// <typeparam name="TLanes">Independent column values, with one column in each scalar or SIMD lane.</typeparam>
    /// <typeparam name="TOperator">The existing arithmetic for those lanes.</typeparam>
    /// <param name="source">The first input column. All input rows must contain a complete lane batch.</param>
    /// <param name="sourceStride">The distance between input rows, in floats.</param>
    /// <param name="destination">The first output column. It can be the same location as the source.</param>
    /// <param name="destinationStride">The distance between output rows, in floats.</param>
    /// <param name="split">At least 64 lane values. This storage must not overlap the input or output.</param>
    private static void Inverse64<TLanes, TOperator>(
        ref float source, int sourceStride, ref float destination, int destinationStride, Span<TLanes> split)
        where TLanes : unmanaged
        where TOperator : struct, ILaneOperator<TLanes>
    {
        const int length = 64;
        const int half = length / 2;
        int lanes = Unsafe.SizeOf<TLanes>() / sizeof(float);
        ref TLanes even = ref MemoryMarshal.GetReference(split);
        ref TLanes odd = ref Unsafe.Add(ref even, half);

        // Storage is [even frequencies: 32 lane rows | odd frequencies: 32 lane rows]. Each lane is an independent
        // column. Load both halves before any output store so the complete transform also permits in-place calls.
        for (int i = 0; i < half; i++)
        {
            Unsafe.Add(ref even, i) = TOperator.Load(ref Unsafe.Add(ref source, (2 * i) * sourceStride));
            Unsafe.Add(ref odd, i) = TOperator.Load(ref Unsafe.Add(ref source, ((2 * i) + 1) * sourceStride));
        }

        ref float evenFloats = ref Unsafe.As<TLanes, float>(ref even);
        Inverse32<TLanes, TOperator>(ref evenFloats, lanes, ref evenFloats, lanes);

        // Descending traversal retains each original preceding odd coefficient. BTranspose uses this addition
        // order, followed by a separate sqrt(2) multiplication of the first coefficient. Neither operation is fused.
        for (int i = half - 1; i > 0; i--)
        {
            ref TLanes current = ref Unsafe.Add(ref odd, i);
            current = TOperator.Add(current, Unsafe.Add(ref odd, i - 1));
        }

        odd = TOperator.Multiply(odd, RootTwo);
        ref float oddFloats = ref Unsafe.As<TLanes, float>(ref odd);
        Inverse32<TLanes, TOperator>(ref oddFloats, lanes, ref oddFloats, lanes);
        ReadOnlySpan<float> multipliers = Multipliers64;

        // Positive and negative multipliers form symmetric positions from the same even and odd values.
        // Store directly to the caller's row stride. The inverse has no 1/N scale. Scalar and all SIMD widths
        // use the same operator calls; the outer dispatcher supplies only complete batches and scalar remainders.
        for (int i = 0; i < half; i++)
        {
            TLanes evenValue = Unsafe.Add(ref even, i);
            TLanes oddValue = Unsafe.Add(ref odd, i);
            TOperator.Store(TOperator.MultiplyAdd(oddValue, multipliers[i], evenValue), ref Unsafe.Add(ref destination, i * destinationStride));
            TOperator.Store(TOperator.MultiplyAdd(oddValue, -multipliers[i], evenValue), ref Unsafe.Add(ref destination, (length - i - 1) * destinationStride));
        }
    }

    /// <summary>
    /// Converts four spatial values to frequencies with the fixed forward radix-two butterfly.
    /// </summary>
    /// <typeparam name="TLanes">Independent column values, with one column in each scalar or SIMD lane.</typeparam>
    /// <typeparam name="TOperator">The existing arithmetic for those lanes.</typeparam>
    /// <param name="v0">Spatial position zero, replaced by frequency zero.</param>
    /// <param name="v1">Spatial position one, replaced by frequency one.</param>
    /// <param name="v2">Spatial position two, replaced by frequency two.</param>
    /// <param name="v3">Spatial position three, replaced by frequency three.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Forward4<TLanes, TOperator>(ref TLanes v0, ref TLanes v1, ref TLanes v2, ref TLanes v3)
        where TLanes : unmanaged
        where TOperator : struct, ILaneOperator<TLanes>
    {
        // Split symmetric positions into sums and weighted differences. These are the same
        // two-point children and B stage as the recursive network, with no temporary span copies.
        ReadOnlySpan<float> multipliers = Multipliers4;
        TLanes even0 = TOperator.Add(v0, v3);
        TLanes even1 = TOperator.Add(v1, v2);
        TLanes odd0 = TOperator.Multiply(TOperator.Subtract(v0, v3), multipliers[0]);
        TLanes odd1 = TOperator.Multiply(TOperator.Subtract(v1, v2), multipliers[1]);
        TLanes evenSum = TOperator.Add(even0, even1);
        TLanes evenDifference = TOperator.Subtract(even0, even1);
        TLanes oddSum = TOperator.Add(odd0, odd1);
        TLanes oddDifference = TOperator.Subtract(odd0, odd1);

        // Interleave even and odd frequencies. Only the first odd term uses multiply-add.
        // The caller normalizes once after the complete eight-point parent, not at these child leaves.
        v0 = evenSum;
        v1 = TOperator.MultiplyAdd(oddSum, RootTwo, oddDifference);
        v2 = evenDifference;
        v3 = oddDifference;
    }

    /// <summary>
    /// Converts eight spatial values to frequencies through two fixed four-point butterflies.
    /// </summary>
    /// <typeparam name="TLanes">Independent column values, with one column in each scalar or SIMD lane.</typeparam>
    /// <typeparam name="TOperator">The existing arithmetic for those lanes.</typeparam>
    /// <param name="v0">Spatial position zero, replaced by frequency zero.</param>
    /// <param name="v1">Spatial position one, replaced by frequency one.</param>
    /// <param name="v2">Spatial position two, replaced by frequency two.</param>
    /// <param name="v3">Spatial position three, replaced by frequency three.</param>
    /// <param name="v4">Spatial position four, replaced by frequency four.</param>
    /// <param name="v5">Spatial position five, replaced by frequency five.</param>
    /// <param name="v6">Spatial position six, replaced by frequency six.</param>
    /// <param name="v7">Spatial position seven, replaced by frequency seven.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Forward8<TLanes, TOperator>(
        ref TLanes v0, ref TLanes v1, ref TLanes v2, ref TLanes v3, ref TLanes v4, ref TLanes v5, ref TLanes v6, ref TLanes v7)
        where TLanes : unmanaged
        where TOperator : struct, ILaneOperator<TLanes>
    {
        // Each lane follows the eight-point DCT network: symmetric sum and weighted difference,
        // two four-point children, then the adjacent-odd butterfly stage. Retain every input before replacing outputs.
        ReadOnlySpan<float> multipliers = Multipliers8;
        TLanes even0 = TOperator.Add(v0, v7);
        TLanes even1 = TOperator.Add(v1, v6);
        TLanes even2 = TOperator.Add(v2, v5);
        TLanes even3 = TOperator.Add(v3, v4);
        TLanes odd0 = TOperator.Multiply(TOperator.Subtract(v0, v7), multipliers[0]);
        TLanes odd1 = TOperator.Multiply(TOperator.Subtract(v1, v6), multipliers[1]);
        TLanes odd2 = TOperator.Multiply(TOperator.Subtract(v2, v5), multipliers[2]);
        TLanes odd3 = TOperator.Multiply(TOperator.Subtract(v3, v4), multipliers[3]);
        Forward4<TLanes, TOperator>(ref even0, ref even1, ref even2, ref even3);
        Forward4<TLanes, TOperator>(ref odd0, ref odd1, ref odd2, ref odd3);

        // Increasing odd-frequency order retains the original next term for each adjacent sum.
        // Interleave those odd terms with the even child. The outer column traversal applies 1/8 afterward.
        v0 = even0;
        v1 = TOperator.MultiplyAdd(odd0, RootTwo, odd1);
        v2 = even1;
        v3 = TOperator.Add(odd1, odd2);
        v4 = even2;
        v5 = TOperator.Add(odd2, odd3);
        v6 = even3;
        v7 = odd3;
    }

    /// <summary>
    /// Applies the forward 8-point butterfly to each lane, then the 1/8 normalization of the axis.
    /// </summary>
    /// <typeparam name="TLanes">Independent column values, with one column in each lane.</typeparam>
    /// <typeparam name="TOperator">The arithmetic for those lanes.</typeparam>
    /// <param name="v0">Position zero, replaced by frequency zero.</param>
    /// <param name="v1">Position one, replaced by frequency one.</param>
    /// <param name="v2">Position two, replaced by frequency two.</param>
    /// <param name="v3">Position three, replaced by frequency three.</param>
    /// <param name="v4">Position four, replaced by frequency four.</param>
    /// <param name="v5">Position five, replaced by frequency five.</param>
    /// <param name="v6">Position six, replaced by frequency six.</param>
    /// <param name="v7">Position seven, replaced by frequency seven.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ForwardNormalized8<TLanes, TOperator>(
        ref TLanes v0, ref TLanes v1, ref TLanes v2, ref TLanes v3, ref TLanes v4, ref TLanes v5, ref TLanes v6, ref TLanes v7)
        where TLanes : unmanaged
        where TOperator : struct, ILaneOperator<TLanes>
    {
        // The general path multiplies by 1/8 after the complete butterfly of each axis. This order keeps the same rounding.
        Forward8<TLanes, TOperator>(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7);
        v0 = TOperator.Multiply(v0, .125F);
        v1 = TOperator.Multiply(v1, .125F);
        v2 = TOperator.Multiply(v2, .125F);
        v3 = TOperator.Multiply(v3, .125F);
        v4 = TOperator.Multiply(v4, .125F);
        v5 = TOperator.Multiply(v5, .125F);
        v6 = TOperator.Multiply(v6, .125F);
        v7 = TOperator.Multiply(v7, .125F);
    }

    /// <summary>
    /// Transforms large spatial axes directly from the source rows into normalized coefficient rows.
    /// </summary>
    /// <typeparam name="TLanes">Independent column values, with one column in each lane.</typeparam>
    /// <typeparam name="TOperator">The arithmetic for those lanes.</typeparam>
    /// <param name="source">The first input column. All input rows contain a complete lane batch.</param>
    /// <param name="sourceStride">The distance between input rows, in floats.</param>
    /// <param name="destination">The first output column.</param>
    /// <param name="destinationStride">The distance between output rows, in floats.</param>
    /// <param name="length">The number of rows. It is a power of two greater than eight.</param>
    /// <param name="storage">The even and odd half-axes, followed by the recursive workspace.</param>
    private static void ForwardLarge<TLanes, TOperator>(
        ref float source, int sourceStride, ref float destination, int destinationStride, int length, Span<TLanes> storage)
        where TLanes : unmanaged
        where TOperator : struct, ILaneOperator<TLanes>
    {
        int half = length / 2;
        Span<TLanes> even = storage[..half];
        Span<TLanes> odd = storage.Slice(half, half);
        ReadOnlySpan<float> multipliers = GetMultipliers(length);

        // Pair the outermost spatial positions before moving inwards. Load each pair directly into the first butterfly stage
        // so there is no copy of the unsplit axis. All input rows are consumed before the first output store.
        for (int i = 0; i < half; i++)
        {
            TLanes first = TOperator.Load(ref Unsafe.Add(ref source, i * sourceStride));
            TLanes last = TOperator.Load(ref Unsafe.Add(ref source, (length - i - 1) * sourceStride));
            even[i] = TOperator.Add(first, last);
            odd[i] = TOperator.Multiply(TOperator.Subtract(first, last), multipliers[i]);
        }

        Span<TLanes> temporary = storage[length..];
        Forward<TLanes, TOperator>(even, temporary);
        Forward<TLanes, TOperator>(odd, temporary);
        CombineOdd<TLanes, TOperator>(odd);

        // Each forward axis is normalized after completing the butterfly. Interleave into the destination stride as we store,
        // so we also avoid a separate interleave and normalization pass over the axis.
        float scale = 1F / length;
        for (int i = 0; i < half; i++)
        {
            int row = 2 * i * destinationStride;
            TOperator.Store(TOperator.Multiply(even[i], scale), ref Unsafe.Add(ref destination, row));
            TOperator.Store(TOperator.Multiply(odd[i], scale), ref Unsafe.Add(ref destination, row + destinationStride));
        }
    }

    /// <summary>
    /// Applies the forward radix-two network without its final normalization.
    /// </summary>
    /// <typeparam name="TLanes">The independent column lanes.</typeparam>
    /// <typeparam name="TOperator">The arithmetic implementation.</typeparam>
    /// <param name="values">The spatial values, then frequency values.</param>
    /// <param name="temporary">At least twice the number of values.</param>
    private static void Forward<TLanes, TOperator>(Span<TLanes> values, Span<TLanes> temporary)
        where TLanes : unmanaged
        where TOperator : struct, ILaneOperator<TLanes>
    {
        int length = values.Length;
        if (length == 1)
        {
            return;
        }

        if (length == 2)
        {
            TLanes first = values[0];
            values[0] = TOperator.Add(first, values[1]);
            values[1] = TOperator.Subtract(first, values[1]);
            return;
        }

        // As in the inverse transform, the small axes fit in registers. The fixed butterflies preserve the same evaluation
        // order and avoid splitting and copying the same lane rows through the remaining recursion levels.
        if (length == 4)
        {
            Forward4<TLanes, TOperator>(ref values[0], ref values[1], ref values[2], ref values[3]);
            return;
        }

        if (length == 8)
        {
            Forward8<TLanes, TOperator>(ref values[0], ref values[1], ref values[2], ref values[3], ref values[4], ref values[5], ref values[6], ref values[7]);
            return;
        }

        int half = length / 2;
        Span<TLanes> even = temporary[..half];
        Span<TLanes> odd = temporary.Slice(half, half);
        ReadOnlySpan<float> multipliers = GetMultipliers(length);
        for (int i = 0; i < half; i++)
        {
            even[i] = TOperator.Add(values[i], values[length - i - 1]);
            odd[i] = TOperator.Multiply(TOperator.Subtract(values[i], values[length - i - 1]), multipliers[i]);
        }

        Forward<TLanes, TOperator>(even, temporary[length..]);
        Forward<TLanes, TOperator>(odd, temporary[length..]);
        CombineOdd<TLanes, TOperator>(odd);

        for (int i = 0; i < half; i++)
        {
            values[2 * i] = even[i];
            values[(2 * i) + 1] = odd[i];
        }
    }

    /// <summary>
    /// Finishes the odd frequencies of a forward radix-two butterfly in place.
    /// </summary>
    /// <typeparam name="TLanes">Independent column lanes.</typeparam>
    /// <typeparam name="TOperator">The arithmetic for those lanes.</typeparam>
    /// <param name="odd">The transformed odd half-axis.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CombineOdd<TLanes, TOperator>(Span<TLanes> odd)
        where TLanes : unmanaged
        where TOperator : struct, ILaneOperator<TLanes>
    {
        // Increasing traversal preserves the next coefficient until it has been used. The final odd coefficient is unchanged.
        odd[0] = TOperator.MultiplyAdd(odd[0], RootTwo, odd[1]);
        for (int i = 1; i < odd.Length - 1; i++)
        {
            odd[i] = TOperator.Add(odd[i], odd[i + 1]);
        }
    }

    /// <summary>
    /// The one-dimensional inverse transform of eight values. The general separable path uses the same butterfly.
    /// </summary>
    private readonly struct InverseTransformOperator : ITransformOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(ref float v0, ref float v1, ref float v2, ref float v3, ref float v4, ref float v5, ref float v6, ref float v7)
            => Inverse8<float, ScalarOperator>(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector128<float> v0,
            ref Vector128<float> v1,
            ref Vector128<float> v2,
            ref Vector128<float> v3,
            ref Vector128<float> v4,
            ref Vector128<float> v5,
            ref Vector128<float> v6,
            ref Vector128<float> v7)
            => Inverse8<Vector128<float>, Vector128Operator>(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector256<float> v0,
            ref Vector256<float> v1,
            ref Vector256<float> v2,
            ref Vector256<float> v3,
            ref Vector256<float> v4,
            ref Vector256<float> v5,
            ref Vector256<float> v6,
            ref Vector256<float> v7)
            => Inverse8<Vector256<float>, Vector256Operator>(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector512<float> v0,
            ref Vector512<float> v1,
            ref Vector512<float> v2,
            ref Vector512<float> v3,
            ref Vector512<float> v4,
            ref Vector512<float> v5,
            ref Vector512<float> v6,
            ref Vector512<float> v7)
            => Inverse8<Vector512<float>, Vector512Operator>(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7);
    }

    /// <summary>
    /// The one-dimensional forward transform of eight values, with the 1/8 normalization of the axis. The general separable path
    /// uses the same butterfly and multiplies by 1/8 after it.
    /// </summary>
    private readonly struct ForwardTransformOperator : ITransformOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(ref float v0, ref float v1, ref float v2, ref float v3, ref float v4, ref float v5, ref float v6, ref float v7)
            => ForwardNormalized8<float, ScalarOperator>(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector128<float> v0,
            ref Vector128<float> v1,
            ref Vector128<float> v2,
            ref Vector128<float> v3,
            ref Vector128<float> v4,
            ref Vector128<float> v5,
            ref Vector128<float> v6,
            ref Vector128<float> v7)
            => ForwardNormalized8<Vector128<float>, Vector128Operator>(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector256<float> v0,
            ref Vector256<float> v1,
            ref Vector256<float> v2,
            ref Vector256<float> v3,
            ref Vector256<float> v4,
            ref Vector256<float> v5,
            ref Vector256<float> v6,
            ref Vector256<float> v7)
            => ForwardNormalized8<Vector256<float>, Vector256Operator>(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref Vector512<float> v0,
            ref Vector512<float> v1,
            ref Vector512<float> v2,
            ref Vector512<float> v3,
            ref Vector512<float> v4,
            ref Vector512<float> v5,
            ref Vector512<float> v6,
            ref Vector512<float> v7)
            => ForwardNormalized8<Vector512<float>, Vector512Operator>(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7);
    }

    /// <summary>
    /// Supplies scalar arithmetic for independent transform columns.
    /// </summary>
    private readonly struct ScalarOperator : ILaneOperator<float>
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Load(ref float source)
            => source;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Store(float value, ref float destination)
            => destination = value;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Add(float left, float right)
            => left + right;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Subtract(float left, float right)
            => left - right;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Multiply(float value, float scale)
            => value * scale;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float MultiplyAdd(float value, float scale, float addend)
            => float.MultiplyAddEstimate(value, scale, addend);
    }

    /// <summary>
    /// Supplies 128-bit arithmetic for independent transform columns.
    /// </summary>
    private readonly struct Vector128Operator : ILaneOperator<Vector128<float>>
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Load(ref float source)
            => Vector128.LoadUnsafe(ref source);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Store(Vector128<float> value, ref float destination)
            => value.StoreUnsafe(ref destination);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Add(Vector128<float> left, Vector128<float> right)
            => left + right;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Subtract(Vector128<float> left, Vector128<float> right)
            => left - right;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Multiply(Vector128<float> value, float scale)
            => value * Vector128.Create(scale);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> MultiplyAdd(Vector128<float> value, float scale, Vector128<float> addend)
            => Vector128.MultiplyAddEstimate(value, Vector128.Create(scale), addend);
    }

    /// <summary>
    /// Supplies 256-bit arithmetic for independent transform columns.
    /// </summary>
    private readonly struct Vector256Operator : ILaneOperator<Vector256<float>>
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Load(ref float source)
            => Vector256.LoadUnsafe(ref source);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Store(Vector256<float> value, ref float destination)
            => value.StoreUnsafe(ref destination);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Add(Vector256<float> left, Vector256<float> right)
            => left + right;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Subtract(Vector256<float> left, Vector256<float> right)
            => left - right;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Multiply(Vector256<float> value, float scale)
            => value * Vector256.Create(scale);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> MultiplyAdd(Vector256<float> value, float scale, Vector256<float> addend)
            => Vector256.MultiplyAddEstimate(value, Vector256.Create(scale), addend);
    }

    /// <summary>
    /// Supplies 512-bit arithmetic for independent transform columns.
    /// </summary>
    private readonly struct Vector512Operator : ILaneOperator<Vector512<float>>
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Load(ref float source)
            => Vector512.LoadUnsafe(ref source);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Store(Vector512<float> value, ref float destination)
            => value.StoreUnsafe(ref destination);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Add(Vector512<float> left, Vector512<float> right)
            => left + right;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Subtract(Vector512<float> left, Vector512<float> right)
            => left - right;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Multiply(Vector512<float> value, float scale)
            => value * Vector512.Create(scale);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> MultiplyAdd(Vector512<float> value, float scale, Vector512<float> addend)
            => Vector512.MultiplyAddEstimate(value, Vector512.Create(scale), addend);
    }
}
