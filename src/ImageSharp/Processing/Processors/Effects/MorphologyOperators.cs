// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Processing.Processors.Effects;

// Shared morphological (channel-wise min/max) operators over contiguous Vector4 rows where each
// pixel stores 4 floats [R, G, B, A].
//
// Data layout:
// - One pixel is 4 floats. Vector128<float> holds 1 pixel, Vector256<float> holds 2 pixels, and
//   Vector512<float> holds 4 pixels.
// - Viewing a Span<Vector4> as Span<float> avoids any AoS-to-SoA transpose and guarantees
//   floatCount = width * 4 is always an exact multiple of Vector128<float>.Count (4).
// - Horizontal filtering reads from a row pre-padded by ConvolutionBorder.FillHorizontalPadding,
//   removing all border branches from the inner loops.
//
// Operators, alignment, remainders, and scalar equivalence:
// - FilterHorizontal and FilterVertical accumulate across every tap in SIMD registers
//   (4xVector512, Vector512, 4xVector256, Vector256, 4xVector128, Vector128) and store each output
//   vector once at the end.
// - Vector128 also serves non-accelerated targets via runtime emulation, so no separate scalar loop
//   is needed and the 128-bit remainder terminates with zero leftover floats.
// - All loads and stores are unaligned (LoadUnsafe/StoreUnsafe) because horizontal padding shifts
//   tap loads by arbitrary pixel counts.
// - Erode and Dilate share the same loops via IExtremumOperator (Vector*.Min / Vector*.Max),
//   which are associative and commutative across finite pixel values so every SIMD width produces
//   bit-identical results to scalar min/max.

/// <summary>
/// Shared non-generic SIMD morphological operators over <see cref="Vector4"/> rows.
/// </summary>
internal static class MorphologyOperators
{
    /// <summary>
    /// Defines SIMD forms of a channel-wise extremum operator (minimum for erosion, maximum for dilation).
    /// </summary>
    private interface IExtremumOperator
    {
        /// <summary>
        /// Combines two 1-pixel <see cref="Vector128{T}"/> values channel-wise.
        /// </summary>
        /// <param name="a">The first input vector.</param>
        /// <param name="b">The second input vector.</param>
        /// <returns>The channel-wise extremum.</returns>
        public static abstract Vector128<float> Invoke(Vector128<float> a, Vector128<float> b);

        /// <summary>
        /// Combines two 2-pixel <see cref="Vector256{T}"/> values channel-wise.
        /// </summary>
        /// <param name="a">The first input vector.</param>
        /// <param name="b">The second input vector.</param>
        /// <returns>The channel-wise extremum.</returns>
        public static abstract Vector256<float> Invoke(Vector256<float> a, Vector256<float> b);

        /// <summary>
        /// Combines two 4-pixel <see cref="Vector512{T}"/> values channel-wise.
        /// </summary>
        /// <param name="a">The first input vector.</param>
        /// <param name="b">The second input vector.</param>
        /// <returns>The channel-wise extremum.</returns>
        public static abstract Vector512<float> Invoke(Vector512<float> a, Vector512<float> b);
    }

    /// <summary>
    /// Computes the horizontal 1D morphological extremum over one pre-padded <see cref="Vector4"/> row.
    /// </summary>
    /// <param name="paddedSource">The padded source row of length at least <c>target.Length + windowSize - 1</c>.</param>
    /// <param name="target">The destination row.</param>
    /// <param name="windowSize">The odd neighborhood width (<c>2 * radius + 1</c>).</param>
    /// <param name="mode">The morphological operation to apply.</param>
    public static void FilterHorizontal(
        ReadOnlySpan<Vector4> paddedSource,
        Span<Vector4> target,
        int windowSize,
        MorphologyMode mode)
    {
        if (mode == MorphologyMode.Dilate)
        {
            FilterHorizontalCore<DilateOperator>(paddedSource, target, windowSize);
        }
        else
        {
            FilterHorizontalCore<ErodeOperator>(paddedSource, target, windowSize);
        }
    }

    /// <summary>
    /// Computes the vertical 1D morphological extremum for one output row across <paramref name="source"/>.
    /// </summary>
    /// <param name="source">The compact intermediate buffer whose rows are at least <paramref name="target"/> wide.</param>
    /// <param name="mappedRows">The mapped source row indices for each vertical tap; negative entries represent transparent zero. At least one entry must be non-negative.</param>
    /// <param name="tapOffsets">Caller-owned scratch buffer for active tap offsets, of length at least <c>mappedRows.Length</c>.</param>
    /// <param name="target">The destination row.</param>
    /// <param name="mode">The morphological operation to apply.</param>
    public static void FilterVertical(
        Buffer2D<Vector4> source,
        ReadOnlySpan<int> mappedRows,
        Span<nuint> tapOffsets,
        Span<Vector4> target,
        MorphologyMode mode)
    {
        if (mode == MorphologyMode.Dilate)
        {
            FilterVerticalCore<DilateOperator>(source, mappedRows, tapOffsets, target);
        }
        else
        {
            FilterVerticalCore<ErodeOperator>(source, mappedRows, tapOffsets, target);
        }
    }

    /// <summary>
    /// Executes horizontal 1D morphological filtering using <typeparamref name="TOperator"/>.
    /// </summary>
    /// <typeparam name="TOperator">The channel-wise extremum operator.</typeparam>
    /// <param name="paddedSource">The pre-padded source row.</param>
    /// <param name="target">The destination row.</param>
    /// <param name="windowSize">The number of horizontal taps per pixel.</param>
    private static void FilterHorizontalCore<TOperator>(
        ReadOnlySpan<Vector4> paddedSource,
        Span<Vector4> target,
        int windowSize)
        where TOperator : struct, IExtremumOperator
    {
        Span<float> dstFloats = MemoryMarshal.Cast<Vector4, float>(target);
        int floatCount = dstFloats.Length;
        ref float srcBase = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(paddedSource));
        ref float dstBase = ref MemoryMarshal.GetReference(dstFloats);
        int i = 0;

        // IsHardwareAccelerated is a JIT constant so unsupported tiers are eliminated at compile time.
        // 4-vector unrolling keeps 4 independent min/max dependency chains active across taps.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = dstFloats.Vector512Count();
            nuint unrolled = count >> 2;

            // 16 pixels (64 floats) per step.
            for (nuint block = 0; block < unrolled; block++, i += 64)
            {
                nuint offset = (uint)i;
                ref float src = ref Unsafe.Add(ref srcBase, offset);
                Vector512<float> r0 = Vector512.LoadUnsafe(ref src, 0);
                Vector512<float> r1 = Vector512.LoadUnsafe(ref src, 16);
                Vector512<float> r2 = Vector512.LoadUnsafe(ref src, 32);
                Vector512<float> r3 = Vector512.LoadUnsafe(ref src, 48);

                for (int t = 1; t < windowSize; t++)
                {
                    nuint tap = (nuint)t * 4;
                    r0 = TOperator.Invoke(r0, Vector512.LoadUnsafe(ref src, tap));
                    r1 = TOperator.Invoke(r1, Vector512.LoadUnsafe(ref src, tap + 16));
                    r2 = TOperator.Invoke(r2, Vector512.LoadUnsafe(ref src, tap + 32));
                    r3 = TOperator.Invoke(r3, Vector512.LoadUnsafe(ref src, tap + 48));
                }

                r0.StoreUnsafe(ref dstBase, offset);
                r1.StoreUnsafe(ref dstBase, offset + 16);
                r2.StoreUnsafe(ref dstBase, offset + 32);
                r3.StoreUnsafe(ref dstBase, offset + 48);
            }

            // 4 pixels (16 floats) per remainder step.
            nuint rem = count & 3;
            for (nuint block = 0; block < rem; block++, i += Vector512<float>.Count)
            {
                nuint offset = (uint)i;
                ref float src = ref Unsafe.Add(ref srcBase, offset);
                Vector512<float> r0 = Vector512.LoadUnsafe(ref src, 0);

                for (int t = 1; t < windowSize; t++)
                {
                    r0 = TOperator.Invoke(r0, Vector512.LoadUnsafe(ref src, (nuint)t * 4));
                }

                r0.StoreUnsafe(ref dstBase, offset);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (floatCount - i).Vector256Count<float>();

            // Guard the 4-vector AVX2 loop so AVX-512 builds do not compile unreachable dead code.
            if (!Vector512.IsHardwareAccelerated)
            {
                nuint unrolled = count >> 2;

                // 8 pixels (32 floats) per step on AVX2 CPUs.
                for (nuint block = 0; block < unrolled; block++, i += 32)
                {
                    nuint offset = (uint)i;
                    ref float src = ref Unsafe.Add(ref srcBase, offset);
                    Vector256<float> r0 = Vector256.LoadUnsafe(ref src, 0);
                    Vector256<float> r1 = Vector256.LoadUnsafe(ref src, 8);
                    Vector256<float> r2 = Vector256.LoadUnsafe(ref src, 16);
                    Vector256<float> r3 = Vector256.LoadUnsafe(ref src, 24);

                    for (int t = 1; t < windowSize; t++)
                    {
                        nuint tap = (nuint)t * 4;
                        r0 = TOperator.Invoke(r0, Vector256.LoadUnsafe(ref src, tap));
                        r1 = TOperator.Invoke(r1, Vector256.LoadUnsafe(ref src, tap + 8));
                        r2 = TOperator.Invoke(r2, Vector256.LoadUnsafe(ref src, tap + 16));
                        r3 = TOperator.Invoke(r3, Vector256.LoadUnsafe(ref src, tap + 24));
                    }

                    r0.StoreUnsafe(ref dstBase, offset);
                    r1.StoreUnsafe(ref dstBase, offset + 8);
                    r2.StoreUnsafe(ref dstBase, offset + 16);
                    r3.StoreUnsafe(ref dstBase, offset + 24);
                }

                count &= 3;
            }

            // 2 pixels (8 floats) per step; handles 2-pixel remainders after Vector512 or AVX2.
            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                nuint offset = (uint)i;
                ref float src = ref Unsafe.Add(ref srcBase, offset);
                Vector256<float> r0 = Vector256.LoadUnsafe(ref src, 0);

                for (int t = 1; t < windowSize; t++)
                {
                    r0 = TOperator.Invoke(r0, Vector256.LoadUnsafe(ref src, (nuint)t * 4));
                }

                r0.StoreUnsafe(ref dstBase, offset);
            }
        }

        nuint tailCount = (floatCount - i).Vector128Count<float>();

        // Guard the 4-vector 128-bit loop so AVX2/AVX-512 builds do not compile unreachable dead code.
        if (!Vector512.IsHardwareAccelerated && !Vector256.IsHardwareAccelerated)
        {
            nuint unrolled = tailCount >> 2;

            // 4 pixels (16 floats) per step on Arm64 NEON, SSE, and software-emulated paths.
            for (nuint block = 0; block < unrolled; block++, i += 16)
            {
                nuint offset = (uint)i;
                ref float src = ref Unsafe.Add(ref srcBase, offset);
                Vector128<float> r0 = Vector128.LoadUnsafe(ref src, 0);
                Vector128<float> r1 = Vector128.LoadUnsafe(ref src, 4);
                Vector128<float> r2 = Vector128.LoadUnsafe(ref src, 8);
                Vector128<float> r3 = Vector128.LoadUnsafe(ref src, 12);

                for (int t = 1; t < windowSize; t++)
                {
                    nuint tap = (nuint)t * 4;
                    r0 = TOperator.Invoke(r0, Vector128.LoadUnsafe(ref src, tap));
                    r1 = TOperator.Invoke(r1, Vector128.LoadUnsafe(ref src, tap + 4));
                    r2 = TOperator.Invoke(r2, Vector128.LoadUnsafe(ref src, tap + 8));
                    r3 = TOperator.Invoke(r3, Vector128.LoadUnsafe(ref src, tap + 12));
                }

                r0.StoreUnsafe(ref dstBase, offset);
                r1.StoreUnsafe(ref dstBase, offset + 4);
                r2.StoreUnsafe(ref dstBase, offset + 8);
                r3.StoreUnsafe(ref dstBase, offset + 12);
            }

            tailCount &= 3;
        }

        // 1 pixel (4 floats) per step; floatCount = width * 4 guarantees exact termination with no scalar tail.
        for (nuint block = 0; block < tailCount; block++, i += Vector128<float>.Count)
        {
            nuint offset = (uint)i;
            ref float src = ref Unsafe.Add(ref srcBase, offset);
            Vector128<float> r0 = Vector128.LoadUnsafe(ref src, 0);

            for (int t = 1; t < windowSize; t++)
            {
                r0 = TOperator.Invoke(r0, Vector128.LoadUnsafe(ref src, (nuint)t * 4));
            }

            r0.StoreUnsafe(ref dstBase, offset);
        }
    }

    /// <summary>
    /// Resolves vertical taps and executes vertical 1D morphological filtering using <typeparamref name="TOperator"/>.
    /// </summary>
    /// <typeparam name="TOperator">The channel-wise extremum operator.</typeparam>
    /// <param name="source">The compact intermediate buffer.</param>
    /// <param name="mappedRows">The mapped source row indices; negative entries represent transparent zero. At least one entry must be non-negative.</param>
    /// <param name="tapOffsets">Caller-owned scratch buffer for active tap offsets.</param>
    /// <param name="target">The destination row.</param>
    private static void FilterVerticalCore<TOperator>(
        Buffer2D<Vector4> source,
        ReadOnlySpan<int> mappedRows,
        Span<nuint> tapOffsets,
        Span<Vector4> target)
        where TOperator : struct, IExtremumOperator
    {
        int tapCount = 0;
        int minRow = int.MaxValue;
        int maxRow = int.MinValue;
        int prevRow = -1;
        bool hasZeroTap = false;

        for (int ky = 0; ky < mappedRows.Length; ky++)
        {
            int srcY = mappedRows[ky];
            if (srcY < 0)
            {
                // Under BorderWrappingMode.None, out-of-bounds pixels are transparent zero (0, 0, 0, 0).
                // Min/max is associative and idempotent, so any number of out-of-bounds taps reduces to one zero check.
                hasZeroTap = true;
                continue;
            }

            // Min/max is idempotent, so consecutive repeated border rows (for example Repeat on top/bottom edges) collapse to one tap.
            if (srcY == prevRow)
            {
                continue;
            }

            prevRow = srcY;

            if (srcY < minRow)
            {
                minRow = srcY;
            }

            if (srcY > maxRow)
            {
                maxRow = srcY;
            }

            tapOffsets[tapCount++] = (nuint)srcY;
        }

        int width = target.Length;
        Span<float> targetFloats = MemoryMarshal.Cast<Vector4, float>(target);
        int floatCount = targetFloats.Length;
        int requiredRows = maxRow - minRow + 1;

        // If all active rows fit in one contiguous buffer segment, run one register-accumulating SIMD pass.
        Span<Vector4> rowsSpan = source.DangerousGetRows(minRow, out int availableRows);
        if (availableRows >= requiredRows)
        {
            nuint rowFloatStride = (nuint)source.Width * 4;
            nuint minRowIndex = (nuint)minRow;

            for (int t = 0; t < tapCount; t++)
            {
                tapOffsets[t] = (tapOffsets[t] - minRowIndex) * rowFloatStride;
            }

            ref float srcBase = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(rowsSpan));
            ref float dstBase = ref MemoryMarshal.GetReference(targetFloats);
            FilterOffsets<TOperator>(ref srcBase, ref dstBase, floatCount, tapOffsets[..tapCount], hasZeroTap);

            return;
        }

        // Rare fallback when the vertical window straddles an internal memory segment boundary: combine row by row.
        source.DangerousGetRowSpan((int)tapOffsets[0])[..width].CopyTo(target);

        for (int t = 1; t < tapCount; t++)
        {
            ReadOnlySpan<float> rowFloats = MemoryMarshal.Cast<Vector4, float>(source.DangerousGetRowSpan((int)tapOffsets[t])[..width]);
            CombineRow<TOperator>(rowFloats, targetFloats);
        }

        if (hasZeroTap)
        {
            CombineZero<TOperator>(targetFloats);
        }
    }

    /// <summary>
    /// Computes the channel-wise extremum across pre-resolved float <paramref name="tapOffsets"/> in one SIMD pass.
    /// </summary>
    /// <typeparam name="TOperator">The channel-wise extremum operator.</typeparam>
    /// <param name="srcBase">Reference to the first float of the base row.</param>
    /// <param name="dstBase">Reference to the first float of the destination row.</param>
    /// <param name="floatCount">The total number of floats (<c>width * 4</c>).</param>
    /// <param name="tapOffsets">Float offsets from <paramref name="srcBase"/> for each active vertical tap.</param>
    /// <param name="hasZeroTap">Whether an out-of-bounds transparent zero tap participates in the window.</param>
    private static void FilterOffsets<TOperator>(
        ref float srcBase,
        ref float dstBase,
        int floatCount,
        ReadOnlySpan<nuint> tapOffsets,
        bool hasZeroTap)
        where TOperator : struct, IExtremumOperator
    {
        int tapCount = tapOffsets.Length;
        ref nuint offsetsBase = ref MemoryMarshal.GetReference(tapOffsets);
        nuint tap0 = offsetsBase;
        int i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = floatCount.Vector512Count<float>();
            nuint unrolled = count >> 2;

            // 16 pixels (64 floats) per step.
            for (nuint block = 0; block < unrolled; block++, i += 64)
            {
                nuint offset = (uint)i;
                nuint base0 = tap0 + offset;
                Vector512<float> r0 = Vector512.LoadUnsafe(ref srcBase, base0);
                Vector512<float> r1 = Vector512.LoadUnsafe(ref srcBase, base0 + 16);
                Vector512<float> r2 = Vector512.LoadUnsafe(ref srcBase, base0 + 32);
                Vector512<float> r3 = Vector512.LoadUnsafe(ref srcBase, base0 + 48);

                for (int t = 1; t < tapCount; t++)
                {
                    nuint tap = Unsafe.Add(ref offsetsBase, (uint)t) + offset;
                    r0 = TOperator.Invoke(r0, Vector512.LoadUnsafe(ref srcBase, tap));
                    r1 = TOperator.Invoke(r1, Vector512.LoadUnsafe(ref srcBase, tap + 16));
                    r2 = TOperator.Invoke(r2, Vector512.LoadUnsafe(ref srcBase, tap + 32));
                    r3 = TOperator.Invoke(r3, Vector512.LoadUnsafe(ref srcBase, tap + 48));
                }

                if (hasZeroTap)
                {
                    r0 = TOperator.Invoke(r0, Vector512<float>.Zero);
                    r1 = TOperator.Invoke(r1, Vector512<float>.Zero);
                    r2 = TOperator.Invoke(r2, Vector512<float>.Zero);
                    r3 = TOperator.Invoke(r3, Vector512<float>.Zero);
                }

                r0.StoreUnsafe(ref dstBase, offset);
                r1.StoreUnsafe(ref dstBase, offset + 16);
                r2.StoreUnsafe(ref dstBase, offset + 32);
                r3.StoreUnsafe(ref dstBase, offset + 48);
            }

            // 4 pixels (16 floats) per remainder step.
            nuint rem = count & 3;
            for (nuint block = 0; block < rem; block++, i += Vector512<float>.Count)
            {
                nuint offset = (uint)i;
                Vector512<float> r0 = Vector512.LoadUnsafe(ref srcBase, tap0 + offset);

                for (int t = 1; t < tapCount; t++)
                {
                    r0 = TOperator.Invoke(r0, Vector512.LoadUnsafe(ref srcBase, Unsafe.Add(ref offsetsBase, (uint)t) + offset));
                }

                if (hasZeroTap)
                {
                    r0 = TOperator.Invoke(r0, Vector512<float>.Zero);
                }

                r0.StoreUnsafe(ref dstBase, offset);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (floatCount - i).Vector256Count<float>();

            if (!Vector512.IsHardwareAccelerated)
            {
                nuint unrolled = count >> 2;

                // 8 pixels (32 floats) per step on AVX2 CPUs.
                for (nuint block = 0; block < unrolled; block++, i += 32)
                {
                    nuint offset = (uint)i;
                    nuint base0 = tap0 + offset;
                    Vector256<float> r0 = Vector256.LoadUnsafe(ref srcBase, base0);
                    Vector256<float> r1 = Vector256.LoadUnsafe(ref srcBase, base0 + 8);
                    Vector256<float> r2 = Vector256.LoadUnsafe(ref srcBase, base0 + 16);
                    Vector256<float> r3 = Vector256.LoadUnsafe(ref srcBase, base0 + 24);

                    for (int t = 1; t < tapCount; t++)
                    {
                        nuint tap = Unsafe.Add(ref offsetsBase, (uint)t) + offset;
                        r0 = TOperator.Invoke(r0, Vector256.LoadUnsafe(ref srcBase, tap));
                        r1 = TOperator.Invoke(r1, Vector256.LoadUnsafe(ref srcBase, tap + 8));
                        r2 = TOperator.Invoke(r2, Vector256.LoadUnsafe(ref srcBase, tap + 16));
                        r3 = TOperator.Invoke(r3, Vector256.LoadUnsafe(ref srcBase, tap + 24));
                    }

                    if (hasZeroTap)
                    {
                        r0 = TOperator.Invoke(r0, Vector256<float>.Zero);
                        r1 = TOperator.Invoke(r1, Vector256<float>.Zero);
                        r2 = TOperator.Invoke(r2, Vector256<float>.Zero);
                        r3 = TOperator.Invoke(r3, Vector256<float>.Zero);
                    }

                    r0.StoreUnsafe(ref dstBase, offset);
                    r1.StoreUnsafe(ref dstBase, offset + 8);
                    r2.StoreUnsafe(ref dstBase, offset + 16);
                    r3.StoreUnsafe(ref dstBase, offset + 24);
                }

                count &= 3;
            }

            // 2 pixels (8 floats) per step.
            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                nuint offset = (uint)i;
                Vector256<float> r0 = Vector256.LoadUnsafe(ref srcBase, tap0 + offset);

                for (int t = 1; t < tapCount; t++)
                {
                    r0 = TOperator.Invoke(r0, Vector256.LoadUnsafe(ref srcBase, Unsafe.Add(ref offsetsBase, (uint)t) + offset));
                }

                if (hasZeroTap)
                {
                    r0 = TOperator.Invoke(r0, Vector256<float>.Zero);
                }

                r0.StoreUnsafe(ref dstBase, offset);
            }
        }

        nuint tailCount = (floatCount - i).Vector128Count<float>();

        if (!Vector512.IsHardwareAccelerated && !Vector256.IsHardwareAccelerated)
        {
            nuint unrolled = tailCount >> 2;

            // 4 pixels (16 floats) per step on Arm64 NEON, SSE, and software-emulated paths.
            for (nuint block = 0; block < unrolled; block++, i += 16)
            {
                nuint offset = (uint)i;
                nuint base0 = tap0 + offset;
                Vector128<float> r0 = Vector128.LoadUnsafe(ref srcBase, base0);
                Vector128<float> r1 = Vector128.LoadUnsafe(ref srcBase, base0 + 4);
                Vector128<float> r2 = Vector128.LoadUnsafe(ref srcBase, base0 + 8);
                Vector128<float> r3 = Vector128.LoadUnsafe(ref srcBase, base0 + 12);

                for (int t = 1; t < tapCount; t++)
                {
                    nuint tap = Unsafe.Add(ref offsetsBase, (uint)t) + offset;
                    r0 = TOperator.Invoke(r0, Vector128.LoadUnsafe(ref srcBase, tap));
                    r1 = TOperator.Invoke(r1, Vector128.LoadUnsafe(ref srcBase, tap + 4));
                    r2 = TOperator.Invoke(r2, Vector128.LoadUnsafe(ref srcBase, tap + 8));
                    r3 = TOperator.Invoke(r3, Vector128.LoadUnsafe(ref srcBase, tap + 12));
                }

                if (hasZeroTap)
                {
                    r0 = TOperator.Invoke(r0, Vector128<float>.Zero);
                    r1 = TOperator.Invoke(r1, Vector128<float>.Zero);
                    r2 = TOperator.Invoke(r2, Vector128<float>.Zero);
                    r3 = TOperator.Invoke(r3, Vector128<float>.Zero);
                }

                r0.StoreUnsafe(ref dstBase, offset);
                r1.StoreUnsafe(ref dstBase, offset + 4);
                r2.StoreUnsafe(ref dstBase, offset + 8);
                r3.StoreUnsafe(ref dstBase, offset + 12);
            }

            tailCount &= 3;
        }

        // 1 pixel (4 floats) per step; exact termination with no scalar tail.
        for (nuint block = 0; block < tailCount; block++, i += Vector128<float>.Count)
        {
            nuint offset = (uint)i;
            Vector128<float> r0 = Vector128.LoadUnsafe(ref srcBase, tap0 + offset);

            for (int t = 1; t < tapCount; t++)
            {
                r0 = TOperator.Invoke(r0, Vector128.LoadUnsafe(ref srcBase, Unsafe.Add(ref offsetsBase, (uint)t) + offset));
            }

            if (hasZeroTap)
            {
                r0 = TOperator.Invoke(r0, Vector128<float>.Zero);
            }

            r0.StoreUnsafe(ref dstBase, offset);
        }
    }

    /// <summary>
    /// Combines <paramref name="source"/> into <paramref name="destination"/> element-wise using <typeparamref name="TOperator"/>.
    /// </summary>
    /// <typeparam name="TOperator">The channel-wise extremum operator.</typeparam>
    /// <param name="source">The source float span.</param>
    /// <param name="destination">The in-place destination float span of matching length (multiple of 4).</param>
    private static void CombineRow<TOperator>(ReadOnlySpan<float> source, Span<float> destination)
        where TOperator : struct, IExtremumOperator
    {
        int floatCount = destination.Length;
        ref float srcBase = ref MemoryMarshal.GetReference(source);
        ref float dstBase = ref MemoryMarshal.GetReference(destination);
        int i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            for (nuint count = floatCount.Vector512Count<float>(); count > 0; count--, i += Vector512<float>.Count)
            {
                nuint offset = (uint)i;
                TOperator.Invoke(Vector512.LoadUnsafe(ref dstBase, offset), Vector512.LoadUnsafe(ref srcBase, offset))
                    .StoreUnsafe(ref dstBase, offset);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            for (nuint count = (floatCount - i).Vector256Count<float>(); count > 0; count--, i += Vector256<float>.Count)
            {
                nuint offset = (uint)i;
                TOperator.Invoke(Vector256.LoadUnsafe(ref dstBase, offset), Vector256.LoadUnsafe(ref srcBase, offset))
                    .StoreUnsafe(ref dstBase, offset);
            }
        }

        for (nuint count = (floatCount - i).Vector128Count<float>(); count > 0; count--, i += Vector128<float>.Count)
        {
            nuint offset = (uint)i;
            TOperator.Invoke(Vector128.LoadUnsafe(ref dstBase, offset), Vector128.LoadUnsafe(ref srcBase, offset))
                .StoreUnsafe(ref dstBase, offset);
        }
    }

    /// <summary>
    /// Combines <paramref name="destination"/> with zero element-wise using <typeparamref name="TOperator"/>.
    /// </summary>
    /// <typeparam name="TOperator">The channel-wise extremum operator.</typeparam>
    /// <param name="destination">The in-place destination float span (multiple of 4).</param>
    private static void CombineZero<TOperator>(Span<float> destination)
        where TOperator : struct, IExtremumOperator
    {
        int floatCount = destination.Length;
        ref float dstBase = ref MemoryMarshal.GetReference(destination);
        int i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            for (nuint count = floatCount.Vector512Count<float>(); count > 0; count--, i += Vector512<float>.Count)
            {
                nuint offset = (uint)i;
                TOperator.Invoke(Vector512.LoadUnsafe(ref dstBase, offset), Vector512<float>.Zero)
                    .StoreUnsafe(ref dstBase, offset);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            for (nuint count = (floatCount - i).Vector256Count<float>(); count > 0; count--, i += Vector256<float>.Count)
            {
                nuint offset = (uint)i;
                TOperator.Invoke(Vector256.LoadUnsafe(ref dstBase, offset), Vector256<float>.Zero)
                    .StoreUnsafe(ref dstBase, offset);
            }
        }

        for (nuint count = (floatCount - i).Vector128Count<float>(); count > 0; count--, i += Vector128<float>.Count)
        {
            nuint offset = (uint)i;
            TOperator.Invoke(Vector128.LoadUnsafe(ref dstBase, offset), Vector128<float>.Zero)
                .StoreUnsafe(ref dstBase, offset);
        }
    }

    /// <summary>
    /// Dilation operator returning the channel-wise maximum.
    /// </summary>
    private readonly struct DilateOperator : IExtremumOperator
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<float> a, Vector128<float> b) => Vector128.Max(a, b);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<float> a, Vector256<float> b) => Vector256.Max(a, b);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<float> a, Vector512<float> b) => Vector512.Max(a, b);
    }

    /// <summary>
    /// Erosion operator returning the channel-wise minimum.
    /// </summary>
    private readonly struct ErodeOperator : IExtremumOperator
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<float> a, Vector128<float> b) => Vector128.Min(a, b);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<float> a, Vector256<float> b) => Vector256.Min(a, b);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<float> a, Vector512<float> b) => Vector512.Min(a, b);
    }
}
