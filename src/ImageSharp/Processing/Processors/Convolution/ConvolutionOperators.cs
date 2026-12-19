// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Numerics.Tensors;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Convolution;

// Shared convolution operators over contiguous Vector4 rows where each pixel stores 4 floats [R, G, B, A].
//
// Data layout:
// - One pixel is 4 floats. Vector128<float> holds 1 pixel, Vector256<float> holds 2 pixels, and
//   Vector512<float> holds 4 pixels.
// - Because all four channels of pixel x multiply by the same scalar tap weight w[t], viewing a
//   Span<Vector4> as Span<float> avoids any AoS-to-SoA transpose and guarantees floatCount = width * 4
//   is always a multiple of Vector128<float>.Count (4).
// - Horizontal passes read from a pre-padded row [leftPad | width | rightPad], removing all border
//   branches from inner loops.
//
// Operators and reuse:
// - ConvolveHorizontal, ConvolveVertical, and Convolve2D all accumulate across every tap in SIMD
//   registers (Vector512, Vector256, and Vector128) and store each output vector once at the end.
//   This eliminates repeated destination reloads and stores across taps.
// - Vector128 also serves the non-accelerated path because the runtime emulates Vector128 in software,
//   so no separate scalar loop is needed.
// - ConvolveVertical and Convolve2D both resolve active non-zero taps to (floatOffset, weight) pairs
//   and share the same register-accumulating ConvolveOffsets dispatcher.
// - InvokeBinary runs any fused binary row operator (RestoreAlpha, unsharp mask, dual-gradient magnitude)
//   in one load/store pass across Vector512, Vector256, and Vector128.
//
// Loads, stores, and scalar equivalence:
// - All loads and stores are unaligned (LoadUnsafe/StoreUnsafe) because horizontal padding and 2D tap
//   offsets shift loads by arbitrary pixel counts.
// - Every width accumulates taps in increasing tap order t = 0..tapCount - 1 using MultiplyAddEstimate.
//   Hardware FMA availability is constant across widths on one machine, so all widths produce identical bits.

/// <summary>
/// Shared non-generic SIMD convolution operators over <see cref="Vector4"/> rows.
/// </summary>
internal static class ConvolutionOperators
{
    /// <summary>
    /// Defines SIMD forms of a fused in-place binary row operation over interleaved <see cref="Vector4"/> pixels.
    /// </summary>
    /// <typeparam name="TState">The scalar parameter passed to the operator.</typeparam>
    public interface IBinaryOperator<TState>
        where TState : struct
    {
        /// <summary>
        /// Applies the binary operation to one <see cref="Vector128{T}"/> pixel.
        /// </summary>
        /// <param name="source">The read-only input vector.</param>
        /// <param name="destination">The in-place target vector.</param>
        /// <param name="state">The scalar operator parameter.</param>
        /// <returns>The resulting <see cref="Vector128{T}"/>.</returns>
        public static abstract Vector128<float> Invoke(Vector128<float> source, Vector128<float> destination, in TState state);

        /// <summary>
        /// Applies the binary operation to two <see cref="Vector256{T}"/> pixels.
        /// </summary>
        /// <param name="source">The read-only input vector.</param>
        /// <param name="destination">The in-place target vector.</param>
        /// <param name="state">The scalar operator parameter.</param>
        /// <returns>The resulting <see cref="Vector256{T}"/>.</returns>
        public static abstract Vector256<float> Invoke(Vector256<float> source, Vector256<float> destination, in TState state);

        /// <summary>
        /// Applies the binary operation to four <see cref="Vector512{T}"/> pixels.
        /// </summary>
        /// <param name="source">The read-only input vector.</param>
        /// <param name="destination">The in-place target vector.</param>
        /// <param name="state">The scalar operator parameter.</param>
        /// <returns>The resulting <see cref="Vector512{T}"/>.</returns>
        public static abstract Vector512<float> Invoke(Vector512<float> source, Vector512<float> destination, in TState state);
    }

    /// <summary>
    /// Convolves one horizontally padded <see cref="Vector4"/> row with a 1D <paramref name="kernel"/>.
    /// </summary>
    /// <param name="paddedSource">The padded source row of length at least <c>target.Length + kernel.Length - 1</c>.</param>
    /// <param name="target">The destination row.</param>
    /// <param name="kernel">The 1D scalar kernel weights.</param>
    public static void ConvolveHorizontal(
        ReadOnlySpan<Vector4> paddedSource,
        Span<Vector4> target,
        ReadOnlySpan<float> kernel)
    {
        Span<float> dstFloats = MemoryMarshal.Cast<Vector4, float>(target);
        int floatCount = dstFloats.Length;
        int kernelLength = kernel.Length;
        ref float srcBase = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(paddedSource));
        ref float dstBase = ref MemoryMarshal.GetReference(dstFloats);
        ref float kernelBase = ref MemoryMarshal.GetReference(kernel);
        int i = 0;

        // IsHardwareAccelerated is a JIT constant so unsupported tiers are eliminated at compile time.
        // The 4-vector overloads process 4 consecutive output vectors per tap to amortize each weight broadcast
        // 4x, keep 4 independent FMA chains active, and stream 4 sequential cache lines per tap.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = dstFloats.Vector512Count();
            nuint unrolled = count >> 2;

            // 16 pixels (64 floats) per step, then 4 pixels (16 floats) per remainder step.
            for (nuint block = 0; block < unrolled; block++, i += 64)
            {
                nuint offset = (uint)i;
                HorizontalOperator.Invoke(
                    ref Unsafe.Add(ref srcBase, offset),
                    ref kernelBase,
                    kernelLength,
                    out Vector512<float> r0,
                    out Vector512<float> r1,
                    out Vector512<float> r2,
                    out Vector512<float> r3);

                r0.StoreUnsafe(ref dstBase, offset);
                r1.StoreUnsafe(ref dstBase, offset + 16);
                r2.StoreUnsafe(ref dstBase, offset + 32);
                r3.StoreUnsafe(ref dstBase, offset + 48);
            }

            nuint rem = count & 3;
            for (nuint block = 0; block < rem; block++, i += Vector512<float>.Count)
            {
                nuint offset = (uint)i;
                HorizontalOperator.Invoke(ref Unsafe.Add(ref srcBase, offset), ref kernelBase, kernelLength, out Vector512<float> r0);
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
                    HorizontalOperator.Invoke(
                        ref Unsafe.Add(ref srcBase, offset),
                        ref kernelBase,
                        kernelLength,
                        out Vector256<float> r0,
                        out Vector256<float> r1,
                        out Vector256<float> r2,
                        out Vector256<float> r3);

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
                HorizontalOperator.Invoke(ref Unsafe.Add(ref srcBase, offset), ref kernelBase, kernelLength, out Vector256<float> r0);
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
                HorizontalOperator.Invoke(
                    ref Unsafe.Add(ref srcBase, offset),
                    ref kernelBase,
                    kernelLength,
                    out Vector128<float> r0,
                    out Vector128<float> r1,
                    out Vector128<float> r2,
                    out Vector128<float> r3);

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
            HorizontalOperator.Invoke(ref Unsafe.Add(ref srcBase, offset), ref kernelBase, kernelLength, out Vector128<float> r0);
            r0.StoreUnsafe(ref dstBase, offset);
        }
    }

    /// <summary>
    /// Convolves one output row vertically across compact rows in <paramref name="source"/> by accumulating
    /// all active taps in SIMD registers and storing <paramref name="target"/> once.
    /// </summary>
    /// <param name="source">The compact intermediate buffer whose rows are at least <paramref name="target"/> wide.</param>
    /// <param name="mappedRows">The mapped source row indices for each vertical tap; negative entries represent zero.</param>
    /// <param name="kernel">The 1D vertical kernel weights.</param>
    /// <param name="tapOffsets">Caller-owned scratch buffer for resolved tap float offsets, of length at least <c>kernel.Length</c>.</param>
    /// <param name="tapWeights">Caller-owned scratch buffer for active scalar tap weights, of length at least <c>kernel.Length</c>.</param>
    /// <param name="target">The destination row.</param>
    /// <param name="accumulate">
    /// When <see langword="true"/>, adds into <paramref name="target"/>; when <see langword="false"/>, overwrites <paramref name="target"/>.
    /// </param>
    public static void ConvolveVertical(
        Buffer2D<Vector4> source,
        ReadOnlySpan<int> mappedRows,
        ReadOnlySpan<float> kernel,
        Span<nuint> tapOffsets,
        Span<float> tapWeights,
        Span<Vector4> target,
        bool accumulate)
    {
        int kernelLength = kernel.Length;
        int tapCount = 0;
        int minRow = int.MaxValue;
        int maxRow = int.MinValue;

        for (int ky = 0; ky < kernelLength; ky++)
        {
            // BorderWrappingMode.None maps out-of-bounds rows to -1 (transparent zero); adding 0 * weight is a no-op.
            int srcY = mappedRows[ky];
            if (srcY < 0)
            {
                continue;
            }

            float weight = kernel[ky];
            if (weight == 0F)
            {
                continue;
            }

            if (srcY < minRow)
            {
                minRow = srcY;
            }

            if (srcY > maxRow)
            {
                maxRow = srcY;
            }

            tapOffsets[tapCount] = (nuint)srcY;
            tapWeights[tapCount] = weight;
            tapCount++;
        }

        if (tapCount == 0)
        {
            if (!accumulate)
            {
                target.Clear();
            }

            return;
        }

        int width = target.Length;
        Span<float> targetFloats = MemoryMarshal.Cast<Vector4, float>(target);
        int floatCount = targetFloats.Length;
        int requiredRows = maxRow - minRow + 1;

        // If all active rows fit in one contiguous segment, run one register-accumulating SIMD pass.
        // DangerousGetRows returns tightly packed rows with stride source.Width.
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
            ConvolveOffsets(ref srcBase, ref dstBase, floatCount, tapOffsets[..tapCount], tapWeights[..tapCount], accumulate);

            return;
        }

        // Rare fallback when the vertical window straddles an internal buffer boundary: accumulate row by row.
        int startTap = 0;

        if (!accumulate)
        {
            ReadOnlySpan<float> firstRowFloats = MemoryMarshal.Cast<Vector4, float>(source.DangerousGetRowSpan((int)tapOffsets[0])[..width]);
            TensorPrimitives.Multiply(firstRowFloats, tapWeights[0], targetFloats);
            startTap = 1;
        }

        for (int t = startTap; t < tapCount; t++)
        {
            ReadOnlySpan<float> rowFloats = MemoryMarshal.Cast<Vector4, float>(source.DangerousGetRowSpan((int)tapOffsets[t])[..width]);
            TensorPrimitives.MultiplyAdd(rowFloats, tapWeights[t], targetFloats, targetFloats);
        }
    }

    /// <summary>
    /// Convolves four consecutive output rows vertically in one pass when all <c>kernel.Length + 3</c> source rows
    /// are in bounds and contiguous in <paramref name="source"/>.
    /// </summary>
    /// <param name="source">The compact intermediate buffer whose rows are at least as wide as each destination row.</param>
    /// <param name="mappedRows">
    /// The mapped source row indices for unmapped rows <c>y0 - anchorY .. y0 - anchorY + kernel.Length + 2</c>;
    /// must have length at least <c>kernel.Length + 3</c>.
    /// </param>
    /// <param name="kernel">
    /// The 1D vertical kernel weights (must have length at least 4; callers must ensure no zero weights
    /// for exact parity with <see cref="ConvolveVertical"/> on non-finite HDR values).
    /// </param>
    /// <param name="tapOffsets">Caller-owned scratch buffer of length at least <c>kernel.Length + 3</c>.</param>
    /// <param name="target0">The destination span for row <c>y0</c>.</param>
    /// <param name="target1">The destination span for row <c>y0 + 1</c>.</param>
    /// <param name="target2">The destination span for row <c>y0 + 2</c>.</param>
    /// <param name="target3">The destination span for row <c>y0 + 3</c>.</param>
    /// <param name="accumulate">
    /// When <see langword="true"/>, adds into each destination row; when <see langword="false"/>, overwrites each destination row.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if all four rows were convolved in one fused pass;
    /// <see langword="false"/> if any tap is out of bounds (<c>-1</c>) or the rows are not contiguous in <paramref name="source"/>,
    /// in which case the caller falls back to <see cref="ConvolveVertical"/> per row.
    /// </returns>
    public static bool TryConvolveVertical4(
        Buffer2D<Vector4> source,
        ReadOnlySpan<int> mappedRows,
        ReadOnlySpan<float> kernel,
        Span<nuint> tapOffsets,
        Span<Vector4> target0,
        Span<Vector4> target1,
        Span<Vector4> target2,
        Span<Vector4> target3,
        bool accumulate)
    {
        // Four consecutive output rows y0..y0+3 with a K-tap kernel share K + 3 consecutive unmapped source rows:
        // row (y0 + r) tap k samples unmapped row (y0 - anchorY) + (r + k), which is identical to row y0 tap (r + k)
        // for every border wrapping mode. Loading each shared source row once cuts vertical memory traffic by ~3.5x-3.8x.
        int totalRows = kernel.Length + 3;
        int minRow = int.MaxValue;
        int maxRow = int.MinValue;

        for (int t = 0; t < totalRows; t++)
        {
            int srcY = mappedRows[t];
            if (srcY < 0)
            {
                return false;
            }

            if (srcY < minRow)
            {
                minRow = srcY;
            }

            if (srcY > maxRow)
            {
                maxRow = srcY;
            }
        }

        // Require all K + 3 source rows in one contiguous segment so the 4-row SIMD pass can index them by fixed stride.
        int requiredRows = maxRow - minRow + 1;
        Span<Vector4> blockSpan = source.DangerousGetRows(minRow, out int availableRows);
        if (availableRows < requiredRows)
        {
            return false;
        }

        // DangerousGetRows returns tightly packed rows with stride source.Width.
        nuint rowFloatStride = (nuint)source.Width * 4;

        for (int t = 0; t < totalRows; t++)
        {
            tapOffsets[t] = (nuint)(mappedRows[t] - minRow) * rowFloatStride;
        }

        Span<float> target0Floats = MemoryMarshal.Cast<Vector4, float>(target0);
        int floatCount = target0Floats.Length;
        ref float srcBase = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(blockSpan));
        ref float dst0 = ref MemoryMarshal.GetReference(target0Floats);
        ref float dst1 = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(target1));
        ref float dst2 = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(target2));
        ref float dst3 = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(target3));

        ConvolveOffsets4Rows(
            ref srcBase,
            ref dst0,
            ref dst1,
            ref dst2,
            ref dst3,
            floatCount,
            tapOffsets[..totalRows],
            kernel,
            accumulate);

        return true;
    }

    /// <summary>
    /// Convolves one output row from a padded sliding ring buffer using pre-compacted 2D <paramref name="taps"/>
    /// by accumulating all active taps in SIMD registers and storing <paramref name="target"/> once.
    /// </summary>
    /// <param name="ringBuffer">The worker's flat ring buffer containing padded rows of stride <paramref name="rowStride"/>.</param>
    /// <param name="rowStride">The number of <see cref="Vector4"/> elements per padded row in <paramref name="ringBuffer"/>.</param>
    /// <param name="slotOrder">The physical ring-buffer slot index for each kernel row, or <c>-1</c> when out of bounds.</param>
    /// <param name="taps">The non-zero 2D kernel taps.</param>
    /// <param name="tapOffsets">Caller-owned scratch buffer for resolved tap float offsets, of length at least <c>taps.Length</c>.</param>
    /// <param name="tapWeights">Caller-owned scratch buffer for active scalar tap weights, of length at least <c>taps.Length</c>.</param>
    /// <param name="target">The destination row.</param>
    public static void Convolve2D(
        ReadOnlySpan<Vector4> ringBuffer,
        int rowStride,
        ReadOnlySpan<int> slotOrder,
        ReadOnlySpan<Tap> taps,
        Span<nuint> tapOffsets,
        Span<float> tapWeights,
        Span<Vector4> target)
    {
        int tapLength = taps.Length;
        Span<float> dstFloats = MemoryMarshal.Cast<Vector4, float>(target);
        int floatCount = dstFloats.Length;
        nuint rowFloatStride = (nuint)rowStride * 4;
        int activeCount = 0;

        for (int t = 0; t < tapLength; t++)
        {
            ref readonly Tap tap = ref taps[t];
            int slot = slotOrder[tap.Row];
            if (slot < 0)
            {
                continue;
            }

            // Each ring row is horizontally padded [leftPad | width | rightPad], so every resolved tap offset
            // is guaranteed in bounds for all destination columns 0..floatCount - 1.
            tapOffsets[activeCount] = ((nuint)slot * rowFloatStride) + tap.FloatOffset;
            tapWeights[activeCount] = tap.Weight;
            activeCount++;
        }

        if (activeCount == 0)
        {
            target.Clear();
            return;
        }

        ref float srcBase = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(ringBuffer));
        ref float dstBase = ref MemoryMarshal.GetReference(dstFloats);
        ConvolveOffsets(ref srcBase, ref dstBase, floatCount, tapOffsets[..activeCount], tapWeights[..activeCount], false);
    }

    /// <summary>
    /// Copies the alpha (<c>W</c>) lane of each pixel in <paramref name="original"/> into <paramref name="target"/> in a single pass.
    /// </summary>
    /// <param name="target">The destination row whose RGB channels are preserved and whose alpha channel is overwritten.</param>
    /// <param name="original">The unmodified source row providing the original alpha values.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void RestoreAlpha(Span<Vector4> target, ReadOnlySpan<Vector4> original)
        => InvokeBinary<RestoreAlphaOperator, byte>(original, target, 0);

    /// <summary>
    /// Applies the bias and writes the final row after all convolution passes.
    /// </summary>
    /// <typeparam name="TPixel">The destination pixel format.</typeparam>
    /// <param name="configuration">The configuration for pixel conversion.</param>
    /// <param name="row">The convolved pixels in the working color space.</param>
    /// <param name="original">The source row when the filter preserves alpha.</param>
    /// <param name="destination">The destination row.</param>
    /// <param name="bias">The value to add to each convolved channel.</param>
    /// <param name="preserveAlpha">Whether the filter kept RGB separate from alpha.</param>
    /// <param name="clampOutput">Whether to limit the output to the standard color range.</param>
    public static void StoreRow<TPixel>(
        Configuration configuration,
        Span<Vector4> row,
        ReadOnlySpan<Vector4> original,
        Span<TPixel> destination,
        float bias,
        bool preserveAlpha,
        bool clampOutput)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (preserveAlpha)
        {
            // The convolution used straight RGB. Restore the source alpha after the bias
            // so the bias affects only the three color channels.
            Span<float> components = MemoryMarshal.Cast<Vector4, float>(row);
            if (bias != 0F)
            {
                TensorPrimitives.Add(components, bias, components);
            }

            if (clampOutput && PixelOperations<TPixel>.PixelInfo.ColorRange == PixelColorRange.Extended)
            {
                ColorNumerics.ClampToFinite(components, 0F, 1F);
            }

            RestoreAlpha(row, original);
            PixelOperations<TPixel>.Instance.FromVector4(configuration, row, destination, PixelVectorRepresentation.UnassociatedNormalized);
            return;
        }

        // The general filter can use the full alpha sum to recover straight RGB.
        // A bounded result must limit alpha first or the division cancels the gain on RGB.
        if (bias != 0F || clampOutput)
        {
            ApplyBiasAndLimits(row, bias, clampOutput);
        }

        PixelOperations<TPixel>.Instance.FromVector4(configuration, row, destination, PixelVectorRepresentation.AssociatedNormalized);
    }

    /// <summary>
    /// Executes a fused binary SIMD operator in a single load/store pass over equally sized <see cref="Vector4"/> rows.
    /// </summary>
    /// <typeparam name="TOperator">The binary SIMD operator.</typeparam>
    /// <typeparam name="TState">The scalar state type passed to <typeparamref name="TOperator"/>.</typeparam>
    /// <param name="source">The read-only input row.</param>
    /// <param name="destination">The in-place target row.</param>
    /// <param name="state">The operator parameter.</param>
    public static void InvokeBinary<TOperator, TState>(ReadOnlySpan<Vector4> source, Span<Vector4> destination, in TState state)
        where TOperator : struct, IBinaryOperator<TState>
        where TState : struct
    {
        // Copy state to a local so stores to destination cannot force the JIT to reload it.
        // Lane layout: interleaved [R, G, B, A] floats with unaligned LoadUnsafe/StoreUnsafe.
        // floatCount = destination.Length * 4 is divisible by 4, so Vector128 finishes both remainders and software fallback.
        TState prepared = state;
        Span<float> dstFloats = MemoryMarshal.Cast<Vector4, float>(destination);
        int floatCount = dstFloats.Length;
        ref float srcBase = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(source));
        ref float dstBase = ref MemoryMarshal.GetReference(dstFloats);
        int i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = dstFloats.Vector512Count();

            // 4 pixels (16 floats) per step.
            for (nuint block = 0; block < count; block++, i += Vector512<float>.Count)
            {
                nuint offset = (uint)i;
                Vector512<float> s = Vector512.LoadUnsafe(ref srcBase, offset);
                Vector512<float> d = Vector512.LoadUnsafe(ref dstBase, offset);
                TOperator.Invoke(s, d, in prepared).StoreUnsafe(ref dstBase, offset);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (floatCount - i).Vector256Count<float>();

            // 2 pixels (8 floats) per step; handles 2- or 3-pixel remainders after Vector512.
            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                nuint offset = (uint)i;
                Vector256<float> s = Vector256.LoadUnsafe(ref srcBase, offset);
                Vector256<float> d = Vector256.LoadUnsafe(ref dstBase, offset);
                TOperator.Invoke(s, d, in prepared).StoreUnsafe(ref dstBase, offset);
            }
        }

        // 1 pixel (4 floats) per step; finishes all remaining pixels and serves as the non-accelerated path.
        nuint tailCount = (floatCount - i).Vector128Count<float>();
        for (nuint block = 0; block < tailCount; block++, i += Vector128<float>.Count)
        {
            nuint offset = (uint)i;
            Vector128<float> s = Vector128.LoadUnsafe(ref srcBase, offset);
            Vector128<float> d = Vector128.LoadUnsafe(ref dstBase, offset);
            TOperator.Invoke(s, d, in prepared).StoreUnsafe(ref dstBase, offset);
        }
    }

    /// <summary>
    /// Adds the bias and limits alpha before the pixel conversion divides RGB by alpha.
    /// </summary>
    /// <param name="row">The final associated pixels.</param>
    /// <param name="bias">The value to add to each channel.</param>
    /// <param name="clampOutput">Whether to limit each RGB channel to the pixel's alpha.</param>
    private static void ApplyBiasAndLimits(Span<Vector4> row, float bias, bool clampOutput)
    {
        // Each 128-bit group holds RGBA. The shuffle copies the bounded alpha to all
        // four lanes. The minimum then limits RGB to alpha and keeps alpha unchanged.
        // General convolution with a bias limits only alpha to retain extended RGB.
        const byte alphaControl = 0b_11_11_11_11;
        Span<float> values = MemoryMarshal.Cast<Vector4, float>(row);
        ref float start = ref MemoryMarshal.GetReference(values);
        int i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<float> offset = Vector512.Create(bias);
            for (; i <= values.Length - Vector512<float>.Count; i += Vector512<float>.Count)
            {
                Vector512<float> result = Vector512.LoadUnsafe(ref start, (uint)i) + offset;
                Vector512<float> bounded = ColorNumerics.ClampToFinite(result, Vector512<float>.Zero, Vector512<float>.One);
                Vector512<float> output = clampOutput
                    ? Vector512.MinNative(bounded, Vector512_.ShuffleNative(bounded, alphaControl))
                    : Numerics.WithW(result, bounded);

                output.StoreUnsafe(ref start, (uint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<float> offset = Vector256.Create(bias);
            for (; i <= values.Length - Vector256<float>.Count; i += Vector256<float>.Count)
            {
                Vector256<float> result = Vector256.LoadUnsafe(ref start, (uint)i) + offset;
                Vector256<float> bounded = ColorNumerics.ClampToFinite(result, Vector256<float>.Zero, Vector256<float>.One);
                Vector256<float> output = clampOutput
                    ? Vector256.MinNative(bounded, Vector256_.ShuffleNative(bounded, alphaControl))
                    : Numerics.WithW(result, bounded);

                output.StoreUnsafe(ref start, (uint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<float> offset = Vector128.Create(bias);
            for (; i <= values.Length - Vector128<float>.Count; i += Vector128<float>.Count)
            {
                Vector128<float> result = Vector128.LoadUnsafe(ref start, (uint)i) + offset;
                Vector128<float> bounded = ColorNumerics.ClampToFinite(result, Vector128<float>.Zero, Vector128<float>.One);
                Vector128<float> output = clampOutput
                    ? Vector128.MinNative(bounded, Vector128_.ShuffleNative(bounded, alphaControl))
                    : Numerics.WithW(result, bounded);

                output.StoreUnsafe(ref start, (uint)i);
            }
        }

        // A 128-bit vector holds one complete pixel. The scalar path runs when
        // the hardware cannot process a whole pixel in one vector.
        for (int x = i / 4; x < row.Length; x++)
        {
            Vector4 result = row[x] + new Vector4(bias);
            result.W = ColorNumerics.ClampToFinite(result.W, 0F, 1F);
            row[x] = clampOutput
                ? ColorNumerics.ClampToFinite(result, Vector4.Zero, new Vector4(result.W))
                : result;
        }
    }

    /// <summary>
    /// Accumulates weighted source taps at arbitrary float offsets into <paramref name="dstBase"/>, keeping
    /// accumulators in SIMD registers across all taps and writing each output vector once.
    /// </summary>
    /// <param name="srcBase">The base float reference of the contiguous source buffer.</param>
    /// <param name="dstBase">The first float of the destination row.</param>
    /// <param name="floatCount">The destination length in floats (always a multiple of 4).</param>
    /// <param name="tapOffsets">The float offset of each active tap from <paramref name="srcBase"/>.</param>
    /// <param name="tapWeights">The scalar weight of each active tap.</param>
    /// <param name="accumulate">
    /// When <see langword="true"/>, initializes accumulators from <paramref name="dstBase"/>;
    /// when <see langword="false"/>, initializes accumulators to zero.
    /// </param>
    private static void ConvolveOffsets(
        ref float srcBase,
        ref float dstBase,
        int floatCount,
        ReadOnlySpan<nuint> tapOffsets,
        ReadOnlySpan<float> tapWeights,
        bool accumulate)
    {
        int tapCount = tapWeights.Length;
        ref nuint offsetBase = ref MemoryMarshal.GetReference(tapOffsets);
        ref float weightBase = ref MemoryMarshal.GetReference(tapWeights);
        int i = 0;

        // IsHardwareAccelerated is a JIT constant so unsupported tiers are eliminated at compile time.
        // The 4-vector overloads process 4 consecutive output vectors per tap so each weight broadcast and
        // tap-offset lookup amortizes 4x, 4 independent FMA chains hide latency, and each output writes once.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = floatCount.Vector512Count<float>();
            nuint unrolled = count >> 2;

            // 16 pixels (64 floats) per step, then 4 pixels (16 floats) per remainder step.
            for (nuint block = 0; block < unrolled; block++, i += 64)
            {
                nuint offset = (uint)i;
                Vector512<float> s0 = accumulate ? Vector512.LoadUnsafe(ref dstBase, offset) : Vector512<float>.Zero;
                Vector512<float> s1 = accumulate ? Vector512.LoadUnsafe(ref dstBase, offset + 16) : Vector512<float>.Zero;
                Vector512<float> s2 = accumulate ? Vector512.LoadUnsafe(ref dstBase, offset + 32) : Vector512<float>.Zero;
                Vector512<float> s3 = accumulate ? Vector512.LoadUnsafe(ref dstBase, offset + 48) : Vector512<float>.Zero;

                OffsetOperator.Invoke(ref Unsafe.Add(ref srcBase, offset), ref offsetBase, ref weightBase, tapCount, ref s0, ref s1, ref s2, ref s3);

                s0.StoreUnsafe(ref dstBase, offset);
                s1.StoreUnsafe(ref dstBase, offset + 16);
                s2.StoreUnsafe(ref dstBase, offset + 32);
                s3.StoreUnsafe(ref dstBase, offset + 48);
            }

            nuint rem = count & 3;
            for (nuint block = 0; block < rem; block++, i += Vector512<float>.Count)
            {
                nuint offset = (uint)i;
                Vector512<float> s0 = accumulate ? Vector512.LoadUnsafe(ref dstBase, offset) : Vector512<float>.Zero;
                OffsetOperator.Invoke(ref Unsafe.Add(ref srcBase, offset), ref offsetBase, ref weightBase, tapCount, ref s0);
                s0.StoreUnsafe(ref dstBase, offset);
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
                    Vector256<float> s0 = accumulate ? Vector256.LoadUnsafe(ref dstBase, offset) : Vector256<float>.Zero;
                    Vector256<float> s1 = accumulate ? Vector256.LoadUnsafe(ref dstBase, offset + 8) : Vector256<float>.Zero;
                    Vector256<float> s2 = accumulate ? Vector256.LoadUnsafe(ref dstBase, offset + 16) : Vector256<float>.Zero;
                    Vector256<float> s3 = accumulate ? Vector256.LoadUnsafe(ref dstBase, offset + 24) : Vector256<float>.Zero;

                    OffsetOperator.Invoke(ref Unsafe.Add(ref srcBase, offset), ref offsetBase, ref weightBase, tapCount, ref s0, ref s1, ref s2, ref s3);

                    s0.StoreUnsafe(ref dstBase, offset);
                    s1.StoreUnsafe(ref dstBase, offset + 8);
                    s2.StoreUnsafe(ref dstBase, offset + 16);
                    s3.StoreUnsafe(ref dstBase, offset + 24);
                }

                count &= 3;
            }

            // 2 pixels (8 floats) per step; handles 2-pixel remainders after Vector512 or AVX2.
            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                nuint offset = (uint)i;
                Vector256<float> s0 = accumulate ? Vector256.LoadUnsafe(ref dstBase, offset) : Vector256<float>.Zero;
                OffsetOperator.Invoke(ref Unsafe.Add(ref srcBase, offset), ref offsetBase, ref weightBase, tapCount, ref s0);
                s0.StoreUnsafe(ref dstBase, offset);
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
                Vector128<float> s0 = accumulate ? Vector128.LoadUnsafe(ref dstBase, offset) : Vector128<float>.Zero;
                Vector128<float> s1 = accumulate ? Vector128.LoadUnsafe(ref dstBase, offset + 4) : Vector128<float>.Zero;
                Vector128<float> s2 = accumulate ? Vector128.LoadUnsafe(ref dstBase, offset + 8) : Vector128<float>.Zero;
                Vector128<float> s3 = accumulate ? Vector128.LoadUnsafe(ref dstBase, offset + 12) : Vector128<float>.Zero;

                OffsetOperator.Invoke(ref Unsafe.Add(ref srcBase, offset), ref offsetBase, ref weightBase, tapCount, ref s0, ref s1, ref s2, ref s3);

                s0.StoreUnsafe(ref dstBase, offset);
                s1.StoreUnsafe(ref dstBase, offset + 4);
                s2.StoreUnsafe(ref dstBase, offset + 8);
                s3.StoreUnsafe(ref dstBase, offset + 12);
            }

            tailCount &= 3;
        }

        // 1 pixel (4 floats) per step; floatCount = width * 4 guarantees exact termination with no scalar tail.
        for (nuint block = 0; block < tailCount; block++, i += Vector128<float>.Count)
        {
            nuint offset = (uint)i;
            Vector128<float> s0 = accumulate ? Vector128.LoadUnsafe(ref dstBase, offset) : Vector128<float>.Zero;
            OffsetOperator.Invoke(ref Unsafe.Add(ref srcBase, offset), ref offsetBase, ref weightBase, tapCount, ref s0);
            s0.StoreUnsafe(ref dstBase, offset);
        }
    }

    /// <summary>
    /// Accumulates four consecutive output rows in SIMD registers from shared source-row offsets,
    /// loading each source vector once for up to four output rows and writing each destination vector once.
    /// </summary>
    /// <param name="srcBase">The base float reference of the contiguous source block.</param>
    /// <param name="dst0">The first float of output row 0.</param>
    /// <param name="dst1">The first float of output row 1.</param>
    /// <param name="dst2">The first float of output row 2.</param>
    /// <param name="dst3">The first float of output row 3.</param>
    /// <param name="floatCount">The destination length in floats (always a multiple of 4).</param>
    /// <param name="tapOffsets">The <c>kernel.Length + 3</c> resolved source-row float offsets.</param>
    /// <param name="kernel">The 1D kernel weights (length at least 4).</param>
    /// <param name="accumulate">
    /// When <see langword="true"/>, initializes accumulators from <paramref name="dst0"/>..<paramref name="dst3"/>;
    /// when <see langword="false"/>, initializes accumulators to zero.
    /// </param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ConvolveOffsets4Rows(
        ref float srcBase,
        ref float dst0,
        ref float dst1,
        ref float dst2,
        ref float dst3,
        int floatCount,
        ReadOnlySpan<nuint> tapOffsets,
        ReadOnlySpan<float> kernel,
        bool accumulate)
    {
        // Marked NoInlining so Dynamic PGO compiles this SIMD dispatcher with a full inline budget for Vertical4Operator.Invoke.
        int kernelLength = kernel.Length;
        ref nuint offsetBase = ref MemoryMarshal.GetReference(tapOffsets);
        ref float weightBase = ref MemoryMarshal.GetReference(kernel);
        int i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = floatCount.Vector512Count<float>();
            nuint pairs = count >> 1;

            // 8 pixels (32 floats = 2 ZMMs) x 4 output rows = 8 ZMM accumulators per step; 2 loads drive 8 FMAs per tap.
            for (nuint block = 0; block < pairs; block++, i += 32)
            {
                nuint offset = (uint)i;
                Vector512<float> r0a = accumulate ? Vector512.LoadUnsafe(ref dst0, offset) : Vector512<float>.Zero;
                Vector512<float> r0b = accumulate ? Vector512.LoadUnsafe(ref dst0, offset + 16) : Vector512<float>.Zero;
                Vector512<float> r1a = accumulate ? Vector512.LoadUnsafe(ref dst1, offset) : Vector512<float>.Zero;
                Vector512<float> r1b = accumulate ? Vector512.LoadUnsafe(ref dst1, offset + 16) : Vector512<float>.Zero;
                Vector512<float> r2a = accumulate ? Vector512.LoadUnsafe(ref dst2, offset) : Vector512<float>.Zero;
                Vector512<float> r2b = accumulate ? Vector512.LoadUnsafe(ref dst2, offset + 16) : Vector512<float>.Zero;
                Vector512<float> r3a = accumulate ? Vector512.LoadUnsafe(ref dst3, offset) : Vector512<float>.Zero;
                Vector512<float> r3b = accumulate ? Vector512.LoadUnsafe(ref dst3, offset + 16) : Vector512<float>.Zero;

                Vertical4Operator.Invoke(
                    ref Unsafe.Add(ref srcBase, offset),
                    ref offsetBase,
                    ref weightBase,
                    kernelLength,
                    ref r0a,
                    ref r0b,
                    ref r1a,
                    ref r1b,
                    ref r2a,
                    ref r2b,
                    ref r3a,
                    ref r3b);

                r0a.StoreUnsafe(ref dst0, offset);
                r0b.StoreUnsafe(ref dst0, offset + 16);
                r1a.StoreUnsafe(ref dst1, offset);
                r1b.StoreUnsafe(ref dst1, offset + 16);
                r2a.StoreUnsafe(ref dst2, offset);
                r2b.StoreUnsafe(ref dst2, offset + 16);
                r3a.StoreUnsafe(ref dst3, offset);
                r3b.StoreUnsafe(ref dst3, offset + 16);
            }

            // Remainder: 4 pixels (16 floats = 1 ZMM) x 4 output rows.
            if ((count & 1) != 0)
            {
                nuint offset = (uint)i;
                Vector512<float> r0 = accumulate ? Vector512.LoadUnsafe(ref dst0, offset) : Vector512<float>.Zero;
                Vector512<float> r1 = accumulate ? Vector512.LoadUnsafe(ref dst1, offset) : Vector512<float>.Zero;
                Vector512<float> r2 = accumulate ? Vector512.LoadUnsafe(ref dst2, offset) : Vector512<float>.Zero;
                Vector512<float> r3 = accumulate ? Vector512.LoadUnsafe(ref dst3, offset) : Vector512<float>.Zero;

                Vertical4Operator.Invoke(
                    ref Unsafe.Add(ref srcBase, offset),
                    ref offsetBase,
                    ref weightBase,
                    kernelLength,
                    ref r0,
                    ref r1,
                    ref r2,
                    ref r3);

                r0.StoreUnsafe(ref dst0, offset);
                r1.StoreUnsafe(ref dst1, offset);
                r2.StoreUnsafe(ref dst2, offset);
                r3.StoreUnsafe(ref dst3, offset);
                i += Vector512<float>.Count;
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (floatCount - i).Vector256Count<float>();

            // Guard the 2-vector AVX2 loop so AVX-512 builds do not compile and inline unreachable Vertical4Operator bodies.
            if (!Vector512.IsHardwareAccelerated)
            {
                nuint pairs = count >> 1;

                // 4 pixels (16 floats = 2 YMMs) x 4 output rows = 8 YMM accumulators; fits cleanly in 16 YMM registers.
                for (nuint block = 0; block < pairs; block++, i += 16)
                {
                    nuint offset = (uint)i;
                    Vector256<float> r0a = accumulate ? Vector256.LoadUnsafe(ref dst0, offset) : Vector256<float>.Zero;
                    Vector256<float> r0b = accumulate ? Vector256.LoadUnsafe(ref dst0, offset + 8) : Vector256<float>.Zero;
                    Vector256<float> r1a = accumulate ? Vector256.LoadUnsafe(ref dst1, offset) : Vector256<float>.Zero;
                    Vector256<float> r1b = accumulate ? Vector256.LoadUnsafe(ref dst1, offset + 8) : Vector256<float>.Zero;
                    Vector256<float> r2a = accumulate ? Vector256.LoadUnsafe(ref dst2, offset) : Vector256<float>.Zero;
                    Vector256<float> r2b = accumulate ? Vector256.LoadUnsafe(ref dst2, offset + 8) : Vector256<float>.Zero;
                    Vector256<float> r3a = accumulate ? Vector256.LoadUnsafe(ref dst3, offset) : Vector256<float>.Zero;
                    Vector256<float> r3b = accumulate ? Vector256.LoadUnsafe(ref dst3, offset + 8) : Vector256<float>.Zero;

                    Vertical4Operator.Invoke(
                        ref Unsafe.Add(ref srcBase, offset),
                        ref offsetBase,
                        ref weightBase,
                        kernelLength,
                        ref r0a,
                        ref r0b,
                        ref r1a,
                        ref r1b,
                        ref r2a,
                        ref r2b,
                        ref r3a,
                        ref r3b);

                    r0a.StoreUnsafe(ref dst0, offset);
                    r0b.StoreUnsafe(ref dst0, offset + 8);
                    r1a.StoreUnsafe(ref dst1, offset);
                    r1b.StoreUnsafe(ref dst1, offset + 8);
                    r2a.StoreUnsafe(ref dst2, offset);
                    r2b.StoreUnsafe(ref dst2, offset + 8);
                    r3a.StoreUnsafe(ref dst3, offset);
                    r3b.StoreUnsafe(ref dst3, offset + 8);
                }

                count &= 1;
            }

            // Remainder: 2 pixels (8 floats = 1 YMM) x 4 output rows.
            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                nuint offset = (uint)i;
                Vector256<float> r0 = accumulate ? Vector256.LoadUnsafe(ref dst0, offset) : Vector256<float>.Zero;
                Vector256<float> r1 = accumulate ? Vector256.LoadUnsafe(ref dst1, offset) : Vector256<float>.Zero;
                Vector256<float> r2 = accumulate ? Vector256.LoadUnsafe(ref dst2, offset) : Vector256<float>.Zero;
                Vector256<float> r3 = accumulate ? Vector256.LoadUnsafe(ref dst3, offset) : Vector256<float>.Zero;

                Vertical4Operator.Invoke(
                    ref Unsafe.Add(ref srcBase, offset),
                    ref offsetBase,
                    ref weightBase,
                    kernelLength,
                    ref r0,
                    ref r1,
                    ref r2,
                    ref r3);

                r0.StoreUnsafe(ref dst0, offset);
                r1.StoreUnsafe(ref dst1, offset);
                r2.StoreUnsafe(ref dst2, offset);
                r3.StoreUnsafe(ref dst3, offset);
            }
        }

        nuint tailCount = (floatCount - i).Vector128Count<float>();

        // Guard the 2-vector 128-bit loop so AVX2/AVX-512 builds do not compile unreachable Vertical4Operator bodies.
        if (!Vector512.IsHardwareAccelerated && !Vector256.IsHardwareAccelerated)
        {
            nuint pairs = tailCount >> 1;

            // 2 pixels (8 floats = 2 XMMs) x 4 output rows on Arm64 NEON, SSE, and software-emulated paths.
            for (nuint block = 0; block < pairs; block++, i += 8)
            {
                nuint offset = (uint)i;
                Vector128<float> r0a = accumulate ? Vector128.LoadUnsafe(ref dst0, offset) : Vector128<float>.Zero;
                Vector128<float> r0b = accumulate ? Vector128.LoadUnsafe(ref dst0, offset + 4) : Vector128<float>.Zero;
                Vector128<float> r1a = accumulate ? Vector128.LoadUnsafe(ref dst1, offset) : Vector128<float>.Zero;
                Vector128<float> r1b = accumulate ? Vector128.LoadUnsafe(ref dst1, offset + 4) : Vector128<float>.Zero;
                Vector128<float> r2a = accumulate ? Vector128.LoadUnsafe(ref dst2, offset) : Vector128<float>.Zero;
                Vector128<float> r2b = accumulate ? Vector128.LoadUnsafe(ref dst2, offset + 4) : Vector128<float>.Zero;
                Vector128<float> r3a = accumulate ? Vector128.LoadUnsafe(ref dst3, offset) : Vector128<float>.Zero;
                Vector128<float> r3b = accumulate ? Vector128.LoadUnsafe(ref dst3, offset + 4) : Vector128<float>.Zero;

                Vertical4Operator.Invoke(
                    ref Unsafe.Add(ref srcBase, offset),
                    ref offsetBase,
                    ref weightBase,
                    kernelLength,
                    ref r0a,
                    ref r0b,
                    ref r1a,
                    ref r1b,
                    ref r2a,
                    ref r2b,
                    ref r3a,
                    ref r3b);

                r0a.StoreUnsafe(ref dst0, offset);
                r0b.StoreUnsafe(ref dst0, offset + 4);
                r1a.StoreUnsafe(ref dst1, offset);
                r1b.StoreUnsafe(ref dst1, offset + 4);
                r2a.StoreUnsafe(ref dst2, offset);
                r2b.StoreUnsafe(ref dst2, offset + 4);
                r3a.StoreUnsafe(ref dst3, offset);
                r3b.StoreUnsafe(ref dst3, offset + 4);
            }

            tailCount &= 1;
        }

        // Final 1 pixel (4 floats = 1 XMM) x 4 output rows; floatCount = width * 4 terminates cleanly.
        for (nuint block = 0; block < tailCount; block++, i += Vector128<float>.Count)
        {
            nuint offset = (uint)i;
            Vector128<float> r0 = accumulate ? Vector128.LoadUnsafe(ref dst0, offset) : Vector128<float>.Zero;
            Vector128<float> r1 = accumulate ? Vector128.LoadUnsafe(ref dst1, offset) : Vector128<float>.Zero;
            Vector128<float> r2 = accumulate ? Vector128.LoadUnsafe(ref dst2, offset) : Vector128<float>.Zero;
            Vector128<float> r3 = accumulate ? Vector128.LoadUnsafe(ref dst3, offset) : Vector128<float>.Zero;

            Vertical4Operator.Invoke(
                ref Unsafe.Add(ref srcBase, offset),
                ref offsetBase,
                ref weightBase,
                kernelLength,
                ref r0,
                ref r1,
                ref r2,
                ref r3);

            r0.StoreUnsafe(ref dst0, offset);
            r1.StoreUnsafe(ref dst1, offset);
            r2.StoreUnsafe(ref dst2, offset);
            r3.StoreUnsafe(ref dst3, offset);
        }
    }

    /// <summary>
    /// Represents one non-zero weighted entry of a 2D convolution kernel.
    /// </summary>
    public readonly struct Tap
    {
        /// <summary>
        /// The zero-based kernel row index.
        /// </summary>
        public readonly int Row;

        /// <summary>
        /// The float offset (<c>column * 4</c>) from the start of a padded <see cref="Vector4"/> row.
        /// </summary>
        public readonly nuint FloatOffset;

        /// <summary>
        /// The non-zero scalar tap weight applied to all four channels of each pixel.
        /// </summary>
        public readonly float Weight;

        /// <summary>
        /// Initializes a new instance of the <see cref="Tap"/> struct.
        /// </summary>
        /// <param name="row">The zero-based kernel row index.</param>
        /// <param name="column">The zero-based kernel column index.</param>
        /// <param name="weight">The non-zero scalar weight.</param>
        private Tap(int row, int column, float weight)
        {
            this.Row = row;

            // Each Vector4 pixel occupies 4 floats [R, G, B, A]; pre-multiplying removes the shift from inner loops.
            this.FloatOffset = (nuint)column * 4;
            this.Weight = weight;
        }

        /// <summary>
        /// Extracts all non-zero taps from <paramref name="kernel"/> in row-major order.
        /// </summary>
        /// <param name="kernel">The 2D convolution matrix.</param>
        /// <returns>An array containing every non-zero tap.</returns>
        public static Tap[] Build(DenseMatrix<float> kernel)
        {
            int rows = kernel.Rows;
            int columns = kernel.Columns;
            int count = 0;

            // Count non-zero entries first so the tap array allocates the exact required size once.
            for (int y = 0; y < rows; y++)
            {
                for (int x = 0; x < columns; x++)
                {
                    if (kernel[y, x] != 0F)
                    {
                        count++;
                    }
                }
            }

            if (count == 0)
            {
                return [];
            }

            // Preserve row-major order so consecutive taps stream from the same ring-buffer row.
            Tap[] taps = new Tap[count];
            int index = 0;

            for (int y = 0; y < rows; y++)
            {
                for (int x = 0; x < columns; x++)
                {
                    float weight = kernel[y, x];
                    if (weight != 0F)
                    {
                        taps[index++] = new Tap(y, x, weight);
                    }
                }
            }

            return taps;
        }
    }

    /// <summary>
    /// Selects lane W (alpha, lanes 3, 7, 11, and 15) from <c>original</c> while keeping RGB lanes from <c>target</c>.
    /// </summary>
    private readonly struct RestoreAlphaOperator : IBinaryOperator<byte>
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<float> original, Vector128<float> target, in byte unused)
            => Vector128.ConditionalSelect(Vector128.Create(0, 0, 0, -1).AsSingle(), original, target);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<float> original, Vector256<float> target, in byte unused)
            => Vector256.ConditionalSelect(Vector256.Create(0, 0, 0, -1, 0, 0, 0, -1).AsSingle(), original, target);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<float> original, Vector512<float> target, in byte unused)
            => Vector512.ConditionalSelect(
                Vector512.Create(0, 0, 0, -1, 0, 0, 0, -1, 0, 0, 0, -1, 0, 0, 0, -1).AsSingle(),
                original,
                target);
    }

    /// <summary>
    /// Horizontal 1D convolution operator accumulating consecutive 4-float-strided taps across SIMD widths.
    /// </summary>
    private readonly struct HorizontalOperator
    {
        /// <summary>
        /// Convolves 16 consecutive output pixels (64 floats = 4 <see cref="Vector512{T}"/> registers) starting at <paramref name="source"/>.
        /// </summary>
        /// <param name="source">The first float of the first tap for the current output pixel group.</param>
        /// <param name="kernelBase">The first scalar kernel weight.</param>
        /// <param name="kernelLength">The number of kernel taps.</param>
        /// <param name="r0">Output pixels 0..3.</param>
        /// <param name="r1">Output pixels 4..7.</param>
        /// <param name="r2">Output pixels 8..11.</param>
        /// <param name="r3">Output pixels 12..15.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref float source,
            ref float kernelBase,
            int kernelLength,
            out Vector512<float> r0,
            out Vector512<float> r1,
            out Vector512<float> r2,
            out Vector512<float> r3)
        {
            // Four consecutive output vectors share one weight broadcast per tap, hide FMA latency across
            // 4 independent chains, and accumulate taps in exact scalar tap order.
            // Keeping accumulators in locals lets the JIT keep them in ZMM registers instead of spilling through out refs.
            Vector512<float> sum0 = Vector512<float>.Zero;
            Vector512<float> sum1 = Vector512<float>.Zero;
            Vector512<float> sum2 = Vector512<float>.Zero;
            Vector512<float> sum3 = Vector512<float>.Zero;
            int t = 0;

            if (Avx512F.IsSupported && kernelLength >= 5)
            {
                // Stepping by 1 RGBA pixel (16 bytes) per tap splits 3 of every 4 64-byte loads across two cache lines.
                // Load 4 adjacent 64-byte chunks once, then advance by 4 taps (1 chunk) per iteration using valignd
                // (AlignRight by 4, 8, and 12 floats) so 16 FMAs share a single 64-byte load.
                // Guard t + 5 <= kernelLength ensures the lookahead load p4 at (t + 16) pixels stays strictly in bounds.
                Vector512<float> p0 = Vector512.LoadUnsafe(ref source);
                Vector512<float> p1 = Vector512.LoadUnsafe(ref source, 16);
                Vector512<float> p2 = Vector512.LoadUnsafe(ref source, 32);
                Vector512<float> p3 = Vector512.LoadUnsafe(ref source, 48);

                for (; t + 5 <= kernelLength; t += 4)
                {
                    Vector512<float> p4 = Vector512.LoadUnsafe(ref source, ((nuint)t * 4) + 64);

                    // Tap t + 0: aligned directly in p0..p3.
                    Vector512<float> w0 = Vector512.Create(Unsafe.Add(ref kernelBase, (uint)t));
                    sum0 = Vector512.MultiplyAddEstimate(p0, w0, sum0);
                    sum1 = Vector512.MultiplyAddEstimate(p1, w0, sum1);
                    sum2 = Vector512.MultiplyAddEstimate(p2, w0, sum2);
                    sum3 = Vector512.MultiplyAddEstimate(p3, w0, sum3);

                    // Tap t + 1: shift right by 1 RGBA pixel (4 floats).
                    Vector512<float> w1 = Vector512.Create(Unsafe.Add(ref kernelBase, (uint)(t + 1)));
                    sum0 = Vector512.MultiplyAddEstimate(Vector512_.AlignRight(p1, p0, 4), w1, sum0);
                    sum1 = Vector512.MultiplyAddEstimate(Vector512_.AlignRight(p2, p1, 4), w1, sum1);
                    sum2 = Vector512.MultiplyAddEstimate(Vector512_.AlignRight(p3, p2, 4), w1, sum2);
                    sum3 = Vector512.MultiplyAddEstimate(Vector512_.AlignRight(p4, p3, 4), w1, sum3);

                    // Tap t + 2: shift right by 2 RGBA pixels (8 floats).
                    Vector512<float> w2 = Vector512.Create(Unsafe.Add(ref kernelBase, (uint)(t + 2)));
                    sum0 = Vector512.MultiplyAddEstimate(Vector512_.AlignRight(p1, p0, 8), w2, sum0);
                    sum1 = Vector512.MultiplyAddEstimate(Vector512_.AlignRight(p2, p1, 8), w2, sum1);
                    sum2 = Vector512.MultiplyAddEstimate(Vector512_.AlignRight(p3, p2, 8), w2, sum2);
                    sum3 = Vector512.MultiplyAddEstimate(Vector512_.AlignRight(p4, p3, 8), w2, sum3);

                    // Tap t + 3: shift right by 3 RGBA pixels (12 floats).
                    Vector512<float> w3 = Vector512.Create(Unsafe.Add(ref kernelBase, (uint)(t + 3)));
                    sum0 = Vector512.MultiplyAddEstimate(Vector512_.AlignRight(p1, p0, 12), w3, sum0);
                    sum1 = Vector512.MultiplyAddEstimate(Vector512_.AlignRight(p2, p1, 12), w3, sum1);
                    sum2 = Vector512.MultiplyAddEstimate(Vector512_.AlignRight(p3, p2, 12), w3, sum2);
                    sum3 = Vector512.MultiplyAddEstimate(Vector512_.AlignRight(p4, p3, 12), w3, sum3);

                    p0 = p1;
                    p1 = p2;
                    p2 = p3;
                    p3 = p4;
                }

                // Reuse p0..p3 directly for tap t (zero extra loads); any remaining 0..3 taps fall through below.
                Vector512<float> wt = Vector512.Create(Unsafe.Add(ref kernelBase, (uint)t));
                sum0 = Vector512.MultiplyAddEstimate(p0, wt, sum0);
                sum1 = Vector512.MultiplyAddEstimate(p1, wt, sum1);
                sum2 = Vector512.MultiplyAddEstimate(p2, wt, sum2);
                sum3 = Vector512.MultiplyAddEstimate(p3, wt, sum3);
                t++;
            }

            for (; t < kernelLength; t++)
            {
                // Tap t shifts the source window right by 1 RGBA pixel (4 floats).
                Vector512<float> vw = Vector512.Create(Unsafe.Add(ref kernelBase, (uint)t));
                nuint srcOffset = (nuint)t * 4;

                sum0 = Vector512.MultiplyAddEstimate(Vector512.LoadUnsafe(ref source, srcOffset), vw, sum0);
                sum1 = Vector512.MultiplyAddEstimate(Vector512.LoadUnsafe(ref source, srcOffset + 16), vw, sum1);
                sum2 = Vector512.MultiplyAddEstimate(Vector512.LoadUnsafe(ref source, srcOffset + 32), vw, sum2);
                sum3 = Vector512.MultiplyAddEstimate(Vector512.LoadUnsafe(ref source, srcOffset + 48), vw, sum3);
            }

            r0 = sum0;
            r1 = sum1;
            r2 = sum2;
            r3 = sum3;
        }

        /// <summary>
        /// Convolves 4 consecutive output pixels (16 floats = 1 <see cref="Vector512{T}"/>) starting at <paramref name="source"/>.
        /// </summary>
        /// <param name="source">The first float of the first tap for the current output pixel group.</param>
        /// <param name="kernelBase">The first scalar kernel weight.</param>
        /// <param name="kernelLength">The number of kernel taps.</param>
        /// <param name="result">The 4 convolved RGBA output pixels.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(ref float source, ref float kernelBase, int kernelLength, out Vector512<float> result)
        {
            // Remainder handler for 4..12 trailing pixels after the 16-pixel unrolled loop.
            Vector512<float> sum = Vector512<float>.Zero;

            for (int t = 0; t < kernelLength; t++)
            {
                Vector512<float> vw = Vector512.Create(Unsafe.Add(ref kernelBase, (uint)t));
                sum = Vector512.MultiplyAddEstimate(Vector512.LoadUnsafe(ref source, (nuint)t * 4), vw, sum);
            }

            result = sum;
        }

        /// <summary>
        /// Convolves 8 consecutive output pixels (32 floats = 4 <see cref="Vector256{T}"/> registers) starting at <paramref name="source"/>.
        /// </summary>
        /// <param name="source">The first float of the first tap for the current output pixel group.</param>
        /// <param name="kernelBase">The first scalar kernel weight.</param>
        /// <param name="kernelLength">The number of kernel taps.</param>
        /// <param name="r0">Output pixels 0..1.</param>
        /// <param name="r1">Output pixels 2..3.</param>
        /// <param name="r2">Output pixels 4..5.</param>
        /// <param name="r3">Output pixels 6..7.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref float source,
            ref float kernelBase,
            int kernelLength,
            out Vector256<float> r0,
            out Vector256<float> r1,
            out Vector256<float> r2,
            out Vector256<float> r3)
        {
            // Same 4-vector unroll and tap order as Vector512 across 8 pixels (2 pixels = 8 floats per YMM register).
            Vector256<float> sum0 = Vector256<float>.Zero;
            Vector256<float> sum1 = Vector256<float>.Zero;
            Vector256<float> sum2 = Vector256<float>.Zero;
            Vector256<float> sum3 = Vector256<float>.Zero;

            for (int t = 0; t < kernelLength; t++)
            {
                Vector256<float> vw = Vector256.Create(Unsafe.Add(ref kernelBase, (uint)t));
                nuint srcOffset = (nuint)t * 4;

                sum0 = Vector256.MultiplyAddEstimate(Vector256.LoadUnsafe(ref source, srcOffset), vw, sum0);
                sum1 = Vector256.MultiplyAddEstimate(Vector256.LoadUnsafe(ref source, srcOffset + 8), vw, sum1);
                sum2 = Vector256.MultiplyAddEstimate(Vector256.LoadUnsafe(ref source, srcOffset + 16), vw, sum2);
                sum3 = Vector256.MultiplyAddEstimate(Vector256.LoadUnsafe(ref source, srcOffset + 24), vw, sum3);
            }

            r0 = sum0;
            r1 = sum1;
            r2 = sum2;
            r3 = sum3;
        }

        /// <summary>
        /// Convolves 2 consecutive output pixels (8 floats = 1 <see cref="Vector256{T}"/>) starting at <paramref name="source"/>.
        /// </summary>
        /// <param name="source">The first float of the first tap for the current output pixel group.</param>
        /// <param name="kernelBase">The first scalar kernel weight.</param>
        /// <param name="kernelLength">The number of kernel taps.</param>
        /// <param name="result">The 2 convolved RGBA output pixels.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(ref float source, ref float kernelBase, int kernelLength, out Vector256<float> result)
        {
            // Remainder handler for 2..6 trailing pixels after Vector512 or the 8-pixel AVX2 loop.
            Vector256<float> sum = Vector256<float>.Zero;

            for (int t = 0; t < kernelLength; t++)
            {
                Vector256<float> vw = Vector256.Create(Unsafe.Add(ref kernelBase, (uint)t));
                sum = Vector256.MultiplyAddEstimate(Vector256.LoadUnsafe(ref source, (nuint)t * 4), vw, sum);
            }

            result = sum;
        }

        /// <summary>
        /// Convolves 4 consecutive output pixels (16 floats = 4 <see cref="Vector128{T}"/> registers) starting at <paramref name="source"/>.
        /// Also serves the non-accelerated path through software emulation.
        /// </summary>
        /// <param name="source">The first float of the first tap for the current output pixel group.</param>
        /// <param name="kernelBase">The first scalar kernel weight.</param>
        /// <param name="kernelLength">The number of kernel taps.</param>
        /// <param name="r0">Output pixel 0.</param>
        /// <param name="r1">Output pixel 1.</param>
        /// <param name="r2">Output pixel 2.</param>
        /// <param name="r3">Output pixel 3.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref float source,
            ref float kernelBase,
            int kernelLength,
            out Vector128<float> r0,
            out Vector128<float> r1,
            out Vector128<float> r2,
            out Vector128<float> r3)
        {
            // Same 4-vector unroll and tap order as wider operators across 4 pixels (Arm64 NEON, SSE, and software fallback).
            Vector128<float> sum0 = Vector128<float>.Zero;
            Vector128<float> sum1 = Vector128<float>.Zero;
            Vector128<float> sum2 = Vector128<float>.Zero;
            Vector128<float> sum3 = Vector128<float>.Zero;

            for (int t = 0; t < kernelLength; t++)
            {
                Vector128<float> vw = Vector128.Create(Unsafe.Add(ref kernelBase, (uint)t));
                nuint srcOffset = (nuint)t * 4;

                sum0 = Vector128.MultiplyAddEstimate(Vector128.LoadUnsafe(ref source, srcOffset), vw, sum0);
                sum1 = Vector128.MultiplyAddEstimate(Vector128.LoadUnsafe(ref source, srcOffset + 4), vw, sum1);
                sum2 = Vector128.MultiplyAddEstimate(Vector128.LoadUnsafe(ref source, srcOffset + 8), vw, sum2);
                sum3 = Vector128.MultiplyAddEstimate(Vector128.LoadUnsafe(ref source, srcOffset + 12), vw, sum3);
            }

            r0 = sum0;
            r1 = sum1;
            r2 = sum2;
            r3 = sum3;
        }

        /// <summary>
        /// Convolves 1 output pixel (4 floats = 1 <see cref="Vector128{T}"/>) starting at <paramref name="source"/>.
        /// Also serves the non-accelerated path through software emulation.
        /// </summary>
        /// <param name="source">The first float of the first tap for the current output pixel.</param>
        /// <param name="kernelBase">The first scalar kernel weight.</param>
        /// <param name="kernelLength">The number of kernel taps.</param>
        /// <param name="result">The convolved RGBA output pixel.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(ref float source, ref float kernelBase, int kernelLength, out Vector128<float> result)
        {
            // Final single-pixel tail; floatCount = width * 4 guarantees exact termination with no scalar remainder.
            Vector128<float> sum = Vector128<float>.Zero;

            for (int t = 0; t < kernelLength; t++)
            {
                Vector128<float> vw = Vector128.Create(Unsafe.Add(ref kernelBase, (uint)t));
                sum = Vector128.MultiplyAddEstimate(Vector128.LoadUnsafe(ref source, (nuint)t * 4), vw, sum);
            }

            result = sum;
        }
    }

    /// <summary>
    /// Indexed vertical and 2D convolution operator accumulating weighted taps at arbitrary float offsets across SIMD widths.
    /// </summary>
    private readonly struct OffsetOperator
    {
        /// <summary>
        /// Accumulates all active taps into 4 consecutive <see cref="Vector512{T}"/> registers (16 pixels = 64 floats).
        /// </summary>
        /// <param name="source">The base float reference shifted to the current destination column.</param>
        /// <param name="offsetBase">The first tap float offset.</param>
        /// <param name="weightBase">The first scalar tap weight.</param>
        /// <param name="tapCount">The number of active taps.</param>
        /// <param name="s0">Accumulator for output pixels 0..3.</param>
        /// <param name="s1">Accumulator for output pixels 4..7.</param>
        /// <param name="s2">Accumulator for output pixels 8..11.</param>
        /// <param name="s3">Accumulator for output pixels 12..15.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref float source,
            ref nuint offsetBase,
            ref float weightBase,
            int tapCount,
            ref Vector512<float> s0,
            ref Vector512<float> s1,
            ref Vector512<float> s2,
            ref Vector512<float> s3)
        {
            // Keep accumulators in locals so the JIT holds them in ZMM registers across all taps.
            // Sharing one offset lookup and weight broadcast across 16 contiguous pixels streams 4 sequential cache lines per tap.
            Vector512<float> sum0 = s0;
            Vector512<float> sum1 = s1;
            Vector512<float> sum2 = s2;
            Vector512<float> sum3 = s3;

            for (int t = 0; t < tapCount; t++)
            {
                Vector512<float> vw = Vector512.Create(Unsafe.Add(ref weightBase, (uint)t));
                nuint offset = Unsafe.Add(ref offsetBase, (uint)t);

                sum0 = Vector512.MultiplyAddEstimate(Vector512.LoadUnsafe(ref source, offset), vw, sum0);
                sum1 = Vector512.MultiplyAddEstimate(Vector512.LoadUnsafe(ref source, offset + 16), vw, sum1);
                sum2 = Vector512.MultiplyAddEstimate(Vector512.LoadUnsafe(ref source, offset + 32), vw, sum2);
                sum3 = Vector512.MultiplyAddEstimate(Vector512.LoadUnsafe(ref source, offset + 48), vw, sum3);
            }

            s0 = sum0;
            s1 = sum1;
            s2 = sum2;
            s3 = sum3;
        }

        /// <summary>
        /// Accumulates all active taps into 1 <see cref="Vector512{T}"/> register (4 pixels = 16 floats).
        /// </summary>
        /// <param name="source">The base float reference shifted to the current destination column.</param>
        /// <param name="offsetBase">The first tap float offset.</param>
        /// <param name="weightBase">The first scalar tap weight.</param>
        /// <param name="tapCount">The number of active taps.</param>
        /// <param name="s0">Accumulator for output pixels 0..3.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref float source,
            ref nuint offsetBase,
            ref float weightBase,
            int tapCount,
            ref Vector512<float> s0)
        {
            // Remainder handler for 4..12 trailing pixels after the 16-pixel unrolled loop.
            Vector512<float> sum = s0;

            for (int t = 0; t < tapCount; t++)
            {
                Vector512<float> vw = Vector512.Create(Unsafe.Add(ref weightBase, (uint)t));
                nuint offset = Unsafe.Add(ref offsetBase, (uint)t);
                sum = Vector512.MultiplyAddEstimate(Vector512.LoadUnsafe(ref source, offset), vw, sum);
            }

            s0 = sum;
        }

        /// <summary>
        /// Accumulates all active taps into 4 consecutive <see cref="Vector256{T}"/> registers (8 pixels = 32 floats).
        /// </summary>
        /// <param name="source">The base float reference shifted to the current destination column.</param>
        /// <param name="offsetBase">The first tap float offset.</param>
        /// <param name="weightBase">The first scalar tap weight.</param>
        /// <param name="tapCount">The number of active taps.</param>
        /// <param name="s0">Accumulator for output pixels 0..1.</param>
        /// <param name="s1">Accumulator for output pixels 2..3.</param>
        /// <param name="s2">Accumulator for output pixels 4..5.</param>
        /// <param name="s3">Accumulator for output pixels 6..7.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref float source,
            ref nuint offsetBase,
            ref float weightBase,
            int tapCount,
            ref Vector256<float> s0,
            ref Vector256<float> s1,
            ref Vector256<float> s2,
            ref Vector256<float> s3)
        {
            // Same 4-vector unroll and tap order as Vector512 across 8 pixels (2 pixels = 8 floats per YMM register).
            Vector256<float> sum0 = s0;
            Vector256<float> sum1 = s1;
            Vector256<float> sum2 = s2;
            Vector256<float> sum3 = s3;

            for (int t = 0; t < tapCount; t++)
            {
                Vector256<float> vw = Vector256.Create(Unsafe.Add(ref weightBase, (uint)t));
                nuint offset = Unsafe.Add(ref offsetBase, (uint)t);

                sum0 = Vector256.MultiplyAddEstimate(Vector256.LoadUnsafe(ref source, offset), vw, sum0);
                sum1 = Vector256.MultiplyAddEstimate(Vector256.LoadUnsafe(ref source, offset + 8), vw, sum1);
                sum2 = Vector256.MultiplyAddEstimate(Vector256.LoadUnsafe(ref source, offset + 16), vw, sum2);
                sum3 = Vector256.MultiplyAddEstimate(Vector256.LoadUnsafe(ref source, offset + 24), vw, sum3);
            }

            s0 = sum0;
            s1 = sum1;
            s2 = sum2;
            s3 = sum3;
        }

        /// <summary>
        /// Accumulates all active taps into 1 <see cref="Vector256{T}"/> register (2 pixels = 8 floats).
        /// </summary>
        /// <param name="source">The base float reference shifted to the current destination column.</param>
        /// <param name="offsetBase">The first tap float offset.</param>
        /// <param name="weightBase">The first scalar tap weight.</param>
        /// <param name="tapCount">The number of active taps.</param>
        /// <param name="s0">Accumulator for output pixels 0..1.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref float source,
            ref nuint offsetBase,
            ref float weightBase,
            int tapCount,
            ref Vector256<float> s0)
        {
            // Remainder handler for 2..6 trailing pixels after Vector512 or the 8-pixel AVX2 loop.
            Vector256<float> sum = s0;

            for (int t = 0; t < tapCount; t++)
            {
                Vector256<float> vw = Vector256.Create(Unsafe.Add(ref weightBase, (uint)t));
                nuint offset = Unsafe.Add(ref offsetBase, (uint)t);
                sum = Vector256.MultiplyAddEstimate(Vector256.LoadUnsafe(ref source, offset), vw, sum);
            }

            s0 = sum;
        }

        /// <summary>
        /// Accumulates all active taps into 4 consecutive <see cref="Vector128{T}"/> registers (4 pixels = 16 floats).
        /// Also serves the non-accelerated path through software emulation.
        /// </summary>
        /// <param name="source">The base float reference shifted to the current destination column.</param>
        /// <param name="offsetBase">The first tap float offset.</param>
        /// <param name="weightBase">The first scalar tap weight.</param>
        /// <param name="tapCount">The number of active taps.</param>
        /// <param name="s0">Accumulator for output pixel 0.</param>
        /// <param name="s1">Accumulator for output pixel 1.</param>
        /// <param name="s2">Accumulator for output pixel 2.</param>
        /// <param name="s3">Accumulator for output pixel 3.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref float source,
            ref nuint offsetBase,
            ref float weightBase,
            int tapCount,
            ref Vector128<float> s0,
            ref Vector128<float> s1,
            ref Vector128<float> s2,
            ref Vector128<float> s3)
        {
            // Same 4-vector unroll and tap order as wider operators across 4 pixels (Arm64 NEON, SSE, and software fallback).
            Vector128<float> sum0 = s0;
            Vector128<float> sum1 = s1;
            Vector128<float> sum2 = s2;
            Vector128<float> sum3 = s3;

            for (int t = 0; t < tapCount; t++)
            {
                Vector128<float> vw = Vector128.Create(Unsafe.Add(ref weightBase, (uint)t));
                nuint offset = Unsafe.Add(ref offsetBase, (uint)t);

                sum0 = Vector128.MultiplyAddEstimate(Vector128.LoadUnsafe(ref source, offset), vw, sum0);
                sum1 = Vector128.MultiplyAddEstimate(Vector128.LoadUnsafe(ref source, offset + 4), vw, sum1);
                sum2 = Vector128.MultiplyAddEstimate(Vector128.LoadUnsafe(ref source, offset + 8), vw, sum2);
                sum3 = Vector128.MultiplyAddEstimate(Vector128.LoadUnsafe(ref source, offset + 12), vw, sum3);
            }

            s0 = sum0;
            s1 = sum1;
            s2 = sum2;
            s3 = sum3;
        }

        /// <summary>
        /// Accumulates all active taps into 1 <see cref="Vector128{T}"/> register (1 pixel = 4 floats).
        /// Also serves the non-accelerated path through software emulation.
        /// </summary>
        /// <param name="source">The base float reference shifted to the current destination column.</param>
        /// <param name="offsetBase">The first tap float offset.</param>
        /// <param name="weightBase">The first scalar tap weight.</param>
        /// <param name="tapCount">The number of active taps.</param>
        /// <param name="s0">Accumulator for output pixel 0.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref float source,
            ref nuint offsetBase,
            ref float weightBase,
            int tapCount,
            ref Vector128<float> s0)
        {
            // Final single-pixel tail; floatCount = width * 4 guarantees exact termination with no scalar remainder.
            Vector128<float> sum = s0;

            for (int t = 0; t < tapCount; t++)
            {
                Vector128<float> vw = Vector128.Create(Unsafe.Add(ref weightBase, (uint)t));
                nuint offset = Unsafe.Add(ref offsetBase, (uint)t);
                sum = Vector128.MultiplyAddEstimate(Vector128.LoadUnsafe(ref source, offset), vw, sum);
            }

            s0 = sum;
        }
    }

    /// <summary>
    /// Fused four-row vertical 1D convolution operator accumulating four consecutive output rows from shared source rows
    /// across SIMD widths so each source vector loads once for up to four output rows.
    /// </summary>
    private readonly struct Vertical4Operator
    {
        /// <summary>
        /// Accumulates four consecutive output rows across 8 pixels (2 <see cref="Vector512{T}"/> registers per row)
        /// from <c>kernelLength + 3</c> shared source rows, loading each source vector once for up to four output rows.
        /// </summary>
        /// <param name="source">The base float reference shifted to the current destination column.</param>
        /// <param name="offsetBase">The first of <c>kernelLength + 3</c> source-row float offsets.</param>
        /// <param name="weightBase">The first of <c>kernelLength</c> scalar kernel weights (at least 4).</param>
        /// <param name="kernelLength">The number of kernel taps (at least 4).</param>
        /// <param name="r0a">Row 0 pixels 0..3 accumulator.</param>
        /// <param name="r0b">Row 0 pixels 4..7 accumulator.</param>
        /// <param name="r1a">Row 1 pixels 0..3 accumulator.</param>
        /// <param name="r1b">Row 1 pixels 4..7 accumulator.</param>
        /// <param name="r2a">Row 2 pixels 0..3 accumulator.</param>
        /// <param name="r2b">Row 2 pixels 4..7 accumulator.</param>
        /// <param name="r3a">Row 3 pixels 0..3 accumulator.</param>
        /// <param name="r3b">Row 3 pixels 4..7 accumulator.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref float source,
            ref nuint offsetBase,
            ref float weightBase,
            int kernelLength,
            ref Vector512<float> r0a,
            ref Vector512<float> r0b,
            ref Vector512<float> r1a,
            ref Vector512<float> r1b,
            ref Vector512<float> r2a,
            ref Vector512<float> r2b,
            ref Vector512<float> r3a,
            ref Vector512<float> r3b)
        {
            // Keep all 8 accumulators in ZMM locals so the JIT holds them in registers across the entire tap loop.
            // Prologue (t = 0..2), core (t = 3..K-1), and epilogue (t = K..K+2) apply only real taps 0..K-1 in exact
            // increasing tap order, so results are bit-identical to single-row ConvolveVertical even on HDR/NaN data.
            Vector512<float> s0a = r0a;
            Vector512<float> s0b = r0b;
            Vector512<float> s1a = r1a;
            Vector512<float> s1b = r1b;
            Vector512<float> s2a = r2a;
            Vector512<float> s2b = r2b;
            Vector512<float> s3a = r3a;
            Vector512<float> s3b = r3b;

            // Prologue t = 0: feeds row 0 (tap 0).
            nuint o0 = offsetBase;
            Vector512<float> p0 = Vector512.LoadUnsafe(ref source, o0);
            Vector512<float> p1 = Vector512.LoadUnsafe(ref source, o0 + 16);
            Vector512<float> w = Vector512.Create(weightBase);
            s0a = Vector512.MultiplyAddEstimate(p0, w, s0a);
            s0b = Vector512.MultiplyAddEstimate(p1, w, s0b);

            // Prologue t = 1: feeds row 0 (tap 1) and row 1 (tap 0).
            nuint o1 = Unsafe.Add(ref offsetBase, 1U);
            p0 = Vector512.LoadUnsafe(ref source, o1);
            p1 = Vector512.LoadUnsafe(ref source, o1 + 16);
            w = Vector512.Create(Unsafe.Add(ref weightBase, 1U));
            s0a = Vector512.MultiplyAddEstimate(p0, w, s0a);
            s0b = Vector512.MultiplyAddEstimate(p1, w, s0b);
            w = Vector512.Create(weightBase);
            s1a = Vector512.MultiplyAddEstimate(p0, w, s1a);
            s1b = Vector512.MultiplyAddEstimate(p1, w, s1b);

            // Prologue t = 2: feeds row 0 (tap 2), row 1 (tap 1), and row 2 (tap 0).
            nuint o2 = Unsafe.Add(ref offsetBase, 2U);
            p0 = Vector512.LoadUnsafe(ref source, o2);
            p1 = Vector512.LoadUnsafe(ref source, o2 + 16);
            w = Vector512.Create(Unsafe.Add(ref weightBase, 2U));
            s0a = Vector512.MultiplyAddEstimate(p0, w, s0a);
            s0b = Vector512.MultiplyAddEstimate(p1, w, s0b);
            w = Vector512.Create(Unsafe.Add(ref weightBase, 1U));
            s1a = Vector512.MultiplyAddEstimate(p0, w, s1a);
            s1b = Vector512.MultiplyAddEstimate(p1, w, s1b);
            w = Vector512.Create(weightBase);
            s2a = Vector512.MultiplyAddEstimate(p0, w, s2a);
            s2b = Vector512.MultiplyAddEstimate(p1, w, s2b);

            // Core t = 3 .. K - 1: 2 source loads feed all 4 output rows (8 FMAs per tap).
            for (int t = 3; t < kernelLength; t++)
            {
                nuint offset = Unsafe.Add(ref offsetBase, (uint)t);
                p0 = Vector512.LoadUnsafe(ref source, offset);
                p1 = Vector512.LoadUnsafe(ref source, offset + 16);

                w = Vector512.Create(Unsafe.Add(ref weightBase, (uint)t));
                s0a = Vector512.MultiplyAddEstimate(p0, w, s0a);
                s0b = Vector512.MultiplyAddEstimate(p1, w, s0b);

                w = Vector512.Create(Unsafe.Add(ref weightBase, (uint)(t - 1)));
                s1a = Vector512.MultiplyAddEstimate(p0, w, s1a);
                s1b = Vector512.MultiplyAddEstimate(p1, w, s1b);

                w = Vector512.Create(Unsafe.Add(ref weightBase, (uint)(t - 2)));
                s2a = Vector512.MultiplyAddEstimate(p0, w, s2a);
                s2b = Vector512.MultiplyAddEstimate(p1, w, s2b);

                w = Vector512.Create(Unsafe.Add(ref weightBase, (uint)(t - 3)));
                s3a = Vector512.MultiplyAddEstimate(p0, w, s3a);
                s3b = Vector512.MultiplyAddEstimate(p1, w, s3b);
            }

            // Epilogue t = K: feeds row 1 (tap K - 1), row 2 (tap K - 2), and row 3 (tap K - 3).
            nuint ok0 = Unsafe.Add(ref offsetBase, (uint)kernelLength);
            p0 = Vector512.LoadUnsafe(ref source, ok0);
            p1 = Vector512.LoadUnsafe(ref source, ok0 + 16);
            w = Vector512.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 1)));
            s1a = Vector512.MultiplyAddEstimate(p0, w, s1a);
            s1b = Vector512.MultiplyAddEstimate(p1, w, s1b);
            w = Vector512.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 2)));
            s2a = Vector512.MultiplyAddEstimate(p0, w, s2a);
            s2b = Vector512.MultiplyAddEstimate(p1, w, s2b);
            w = Vector512.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 3)));
            s3a = Vector512.MultiplyAddEstimate(p0, w, s3a);
            s3b = Vector512.MultiplyAddEstimate(p1, w, s3b);

            // Epilogue t = K + 1: feeds row 2 (tap K - 1) and row 3 (tap K - 2).
            nuint ok1 = Unsafe.Add(ref offsetBase, (uint)(kernelLength + 1));
            p0 = Vector512.LoadUnsafe(ref source, ok1);
            p1 = Vector512.LoadUnsafe(ref source, ok1 + 16);
            w = Vector512.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 1)));
            s2a = Vector512.MultiplyAddEstimate(p0, w, s2a);
            s2b = Vector512.MultiplyAddEstimate(p1, w, s2b);
            w = Vector512.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 2)));
            s3a = Vector512.MultiplyAddEstimate(p0, w, s3a);
            s3b = Vector512.MultiplyAddEstimate(p1, w, s3b);

            // Epilogue t = K + 2: feeds row 3 (tap K - 1).
            nuint ok2 = Unsafe.Add(ref offsetBase, (uint)(kernelLength + 2));
            p0 = Vector512.LoadUnsafe(ref source, ok2);
            p1 = Vector512.LoadUnsafe(ref source, ok2 + 16);
            w = Vector512.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 1)));
            s3a = Vector512.MultiplyAddEstimate(p0, w, s3a);
            s3b = Vector512.MultiplyAddEstimate(p1, w, s3b);

            r0a = s0a;
            r0b = s0b;
            r1a = s1a;
            r1b = s1b;
            r2a = s2a;
            r2b = s2b;
            r3a = s3a;
            r3b = s3b;
        }

        /// <summary>
        /// Accumulates four consecutive output rows across 4 pixels (1 <see cref="Vector512{T}"/> per row)
        /// from <c>kernelLength + 3</c> shared source rows.
        /// </summary>
        /// <param name="source">The base float reference shifted to the current destination column.</param>
        /// <param name="offsetBase">The first of <c>kernelLength + 3</c> source-row float offsets.</param>
        /// <param name="weightBase">The first of <c>kernelLength</c> scalar kernel weights (at least 4).</param>
        /// <param name="kernelLength">The number of kernel taps (at least 4).</param>
        /// <param name="r0">Row 0 pixels 0..3 accumulator.</param>
        /// <param name="r1">Row 1 pixels 0..3 accumulator.</param>
        /// <param name="r2">Row 2 pixels 0..3 accumulator.</param>
        /// <param name="r3">Row 3 pixels 0..3 accumulator.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref float source,
            ref nuint offsetBase,
            ref float weightBase,
            int kernelLength,
            ref Vector512<float> r0,
            ref Vector512<float> r1,
            ref Vector512<float> r2,
            ref Vector512<float> r3)
        {
            // Remainder width: 4 pixels (16 floats = 1 ZMM) across 4 rows using the same prologue/core/epilogue
            // and exact tap order as the 2-vector overload.
            Vector512<float> s0 = r0;
            Vector512<float> s1 = r1;
            Vector512<float> s2 = r2;
            Vector512<float> s3 = r3;

            Vector512<float> p = Vector512.LoadUnsafe(ref source, offsetBase);
            s0 = Vector512.MultiplyAddEstimate(p, Vector512.Create(weightBase), s0);

            p = Vector512.LoadUnsafe(ref source, Unsafe.Add(ref offsetBase, 1U));
            s0 = Vector512.MultiplyAddEstimate(p, Vector512.Create(Unsafe.Add(ref weightBase, 1U)), s0);
            s1 = Vector512.MultiplyAddEstimate(p, Vector512.Create(weightBase), s1);

            p = Vector512.LoadUnsafe(ref source, Unsafe.Add(ref offsetBase, 2U));
            s0 = Vector512.MultiplyAddEstimate(p, Vector512.Create(Unsafe.Add(ref weightBase, 2U)), s0);
            s1 = Vector512.MultiplyAddEstimate(p, Vector512.Create(Unsafe.Add(ref weightBase, 1U)), s1);
            s2 = Vector512.MultiplyAddEstimate(p, Vector512.Create(weightBase), s2);

            for (int t = 3; t < kernelLength; t++)
            {
                p = Vector512.LoadUnsafe(ref source, Unsafe.Add(ref offsetBase, (uint)t));
                s0 = Vector512.MultiplyAddEstimate(p, Vector512.Create(Unsafe.Add(ref weightBase, (uint)t)), s0);
                s1 = Vector512.MultiplyAddEstimate(p, Vector512.Create(Unsafe.Add(ref weightBase, (uint)(t - 1))), s1);
                s2 = Vector512.MultiplyAddEstimate(p, Vector512.Create(Unsafe.Add(ref weightBase, (uint)(t - 2))), s2);
                s3 = Vector512.MultiplyAddEstimate(p, Vector512.Create(Unsafe.Add(ref weightBase, (uint)(t - 3))), s3);
            }

            p = Vector512.LoadUnsafe(ref source, Unsafe.Add(ref offsetBase, (uint)kernelLength));
            s1 = Vector512.MultiplyAddEstimate(p, Vector512.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 1))), s1);
            s2 = Vector512.MultiplyAddEstimate(p, Vector512.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 2))), s2);
            s3 = Vector512.MultiplyAddEstimate(p, Vector512.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 3))), s3);

            p = Vector512.LoadUnsafe(ref source, Unsafe.Add(ref offsetBase, (uint)(kernelLength + 1)));
            s2 = Vector512.MultiplyAddEstimate(p, Vector512.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 1))), s2);
            s3 = Vector512.MultiplyAddEstimate(p, Vector512.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 2))), s3);

            p = Vector512.LoadUnsafe(ref source, Unsafe.Add(ref offsetBase, (uint)(kernelLength + 2)));
            s3 = Vector512.MultiplyAddEstimate(p, Vector512.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 1))), s3);

            r0 = s0;
            r1 = s1;
            r2 = s2;
            r3 = s3;
        }

        /// <summary>
        /// Accumulates four consecutive output rows across 4 pixels (2 <see cref="Vector256{T}"/> registers per row)
        /// from <c>kernelLength + 3</c> shared source rows.
        /// </summary>
        /// <param name="source">The base float reference shifted to the current destination column.</param>
        /// <param name="offsetBase">The first of <c>kernelLength + 3</c> source-row float offsets.</param>
        /// <param name="weightBase">The first of <c>kernelLength</c> scalar kernel weights (at least 4).</param>
        /// <param name="kernelLength">The number of kernel taps (at least 4).</param>
        /// <param name="r0a">Row 0 pixels 0..1 accumulator.</param>
        /// <param name="r0b">Row 0 pixels 2..3 accumulator.</param>
        /// <param name="r1a">Row 1 pixels 0..1 accumulator.</param>
        /// <param name="r1b">Row 1 pixels 2..3 accumulator.</param>
        /// <param name="r2a">Row 2 pixels 0..1 accumulator.</param>
        /// <param name="r2b">Row 2 pixels 2..3 accumulator.</param>
        /// <param name="r3a">Row 3 pixels 0..1 accumulator.</param>
        /// <param name="r3b">Row 3 pixels 2..3 accumulator.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref float source,
            ref nuint offsetBase,
            ref float weightBase,
            int kernelLength,
            ref Vector256<float> r0a,
            ref Vector256<float> r0b,
            ref Vector256<float> r1a,
            ref Vector256<float> r1b,
            ref Vector256<float> r2a,
            ref Vector256<float> r2b,
            ref Vector256<float> r3a,
            ref Vector256<float> r3b)
        {
            // Same 4-row prologue/core/epilogue and exact tap order as Vector512 across 4 pixels (11 YMM registers).
            Vector256<float> s0a = r0a;
            Vector256<float> s0b = r0b;
            Vector256<float> s1a = r1a;
            Vector256<float> s1b = r1b;
            Vector256<float> s2a = r2a;
            Vector256<float> s2b = r2b;
            Vector256<float> s3a = r3a;
            Vector256<float> s3b = r3b;

            nuint o0 = offsetBase;
            Vector256<float> p0 = Vector256.LoadUnsafe(ref source, o0);
            Vector256<float> p1 = Vector256.LoadUnsafe(ref source, o0 + 8);
            Vector256<float> w = Vector256.Create(weightBase);
            s0a = Vector256.MultiplyAddEstimate(p0, w, s0a);
            s0b = Vector256.MultiplyAddEstimate(p1, w, s0b);

            nuint o1 = Unsafe.Add(ref offsetBase, 1U);
            p0 = Vector256.LoadUnsafe(ref source, o1);
            p1 = Vector256.LoadUnsafe(ref source, o1 + 8);
            w = Vector256.Create(Unsafe.Add(ref weightBase, 1U));
            s0a = Vector256.MultiplyAddEstimate(p0, w, s0a);
            s0b = Vector256.MultiplyAddEstimate(p1, w, s0b);
            w = Vector256.Create(weightBase);
            s1a = Vector256.MultiplyAddEstimate(p0, w, s1a);
            s1b = Vector256.MultiplyAddEstimate(p1, w, s1b);

            nuint o2 = Unsafe.Add(ref offsetBase, 2U);
            p0 = Vector256.LoadUnsafe(ref source, o2);
            p1 = Vector256.LoadUnsafe(ref source, o2 + 8);
            w = Vector256.Create(Unsafe.Add(ref weightBase, 2U));
            s0a = Vector256.MultiplyAddEstimate(p0, w, s0a);
            s0b = Vector256.MultiplyAddEstimate(p1, w, s0b);
            w = Vector256.Create(Unsafe.Add(ref weightBase, 1U));
            s1a = Vector256.MultiplyAddEstimate(p0, w, s1a);
            s1b = Vector256.MultiplyAddEstimate(p1, w, s1b);
            w = Vector256.Create(weightBase);
            s2a = Vector256.MultiplyAddEstimate(p0, w, s2a);
            s2b = Vector256.MultiplyAddEstimate(p1, w, s2b);

            for (int t = 3; t < kernelLength; t++)
            {
                nuint offset = Unsafe.Add(ref offsetBase, (uint)t);
                p0 = Vector256.LoadUnsafe(ref source, offset);
                p1 = Vector256.LoadUnsafe(ref source, offset + 8);

                w = Vector256.Create(Unsafe.Add(ref weightBase, (uint)t));
                s0a = Vector256.MultiplyAddEstimate(p0, w, s0a);
                s0b = Vector256.MultiplyAddEstimate(p1, w, s0b);

                w = Vector256.Create(Unsafe.Add(ref weightBase, (uint)(t - 1)));
                s1a = Vector256.MultiplyAddEstimate(p0, w, s1a);
                s1b = Vector256.MultiplyAddEstimate(p1, w, s1b);

                w = Vector256.Create(Unsafe.Add(ref weightBase, (uint)(t - 2)));
                s2a = Vector256.MultiplyAddEstimate(p0, w, s2a);
                s2b = Vector256.MultiplyAddEstimate(p1, w, s2b);

                w = Vector256.Create(Unsafe.Add(ref weightBase, (uint)(t - 3)));
                s3a = Vector256.MultiplyAddEstimate(p0, w, s3a);
                s3b = Vector256.MultiplyAddEstimate(p1, w, s3b);
            }

            nuint ok0 = Unsafe.Add(ref offsetBase, (uint)kernelLength);
            p0 = Vector256.LoadUnsafe(ref source, ok0);
            p1 = Vector256.LoadUnsafe(ref source, ok0 + 8);
            w = Vector256.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 1)));
            s1a = Vector256.MultiplyAddEstimate(p0, w, s1a);
            s1b = Vector256.MultiplyAddEstimate(p1, w, s1b);
            w = Vector256.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 2)));
            s2a = Vector256.MultiplyAddEstimate(p0, w, s2a);
            s2b = Vector256.MultiplyAddEstimate(p1, w, s2b);
            w = Vector256.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 3)));
            s3a = Vector256.MultiplyAddEstimate(p0, w, s3a);
            s3b = Vector256.MultiplyAddEstimate(p1, w, s3b);

            nuint ok1 = Unsafe.Add(ref offsetBase, (uint)(kernelLength + 1));
            p0 = Vector256.LoadUnsafe(ref source, ok1);
            p1 = Vector256.LoadUnsafe(ref source, ok1 + 8);
            w = Vector256.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 1)));
            s2a = Vector256.MultiplyAddEstimate(p0, w, s2a);
            s2b = Vector256.MultiplyAddEstimate(p1, w, s2b);
            w = Vector256.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 2)));
            s3a = Vector256.MultiplyAddEstimate(p0, w, s3a);
            s3b = Vector256.MultiplyAddEstimate(p1, w, s3b);

            nuint ok2 = Unsafe.Add(ref offsetBase, (uint)(kernelLength + 2));
            p0 = Vector256.LoadUnsafe(ref source, ok2);
            p1 = Vector256.LoadUnsafe(ref source, ok2 + 8);
            w = Vector256.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 1)));
            s3a = Vector256.MultiplyAddEstimate(p0, w, s3a);
            s3b = Vector256.MultiplyAddEstimate(p1, w, s3b);

            r0a = s0a;
            r0b = s0b;
            r1a = s1a;
            r1b = s1b;
            r2a = s2a;
            r2b = s2b;
            r3a = s3a;
            r3b = s3b;
        }

        /// <summary>
        /// Accumulates four consecutive output rows across 2 pixels (1 <see cref="Vector256{T}"/> per row)
        /// from <c>kernelLength + 3</c> shared source rows.
        /// </summary>
        /// <param name="source">The base float reference shifted to the current destination column.</param>
        /// <param name="offsetBase">The first of <c>kernelLength + 3</c> source-row float offsets.</param>
        /// <param name="weightBase">The first of <c>kernelLength</c> scalar kernel weights (at least 4).</param>
        /// <param name="kernelLength">The number of kernel taps (at least 4).</param>
        /// <param name="r0">Row 0 pixels 0..1 accumulator.</param>
        /// <param name="r1">Row 1 pixels 0..1 accumulator.</param>
        /// <param name="r2">Row 2 pixels 0..1 accumulator.</param>
        /// <param name="r3">Row 3 pixels 0..1 accumulator.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref float source,
            ref nuint offsetBase,
            ref float weightBase,
            int kernelLength,
            ref Vector256<float> r0,
            ref Vector256<float> r1,
            ref Vector256<float> r2,
            ref Vector256<float> r3)
        {
            // Remainder width: 2 pixels (8 floats = 1 YMM) across 4 rows using the same prologue/core/epilogue
            // and exact tap order as the 2-vector overload.
            Vector256<float> s0 = r0;
            Vector256<float> s1 = r1;
            Vector256<float> s2 = r2;
            Vector256<float> s3 = r3;

            Vector256<float> p = Vector256.LoadUnsafe(ref source, offsetBase);
            s0 = Vector256.MultiplyAddEstimate(p, Vector256.Create(weightBase), s0);

            p = Vector256.LoadUnsafe(ref source, Unsafe.Add(ref offsetBase, 1U));
            s0 = Vector256.MultiplyAddEstimate(p, Vector256.Create(Unsafe.Add(ref weightBase, 1U)), s0);
            s1 = Vector256.MultiplyAddEstimate(p, Vector256.Create(weightBase), s1);

            p = Vector256.LoadUnsafe(ref source, Unsafe.Add(ref offsetBase, 2U));
            s0 = Vector256.MultiplyAddEstimate(p, Vector256.Create(Unsafe.Add(ref weightBase, 2U)), s0);
            s1 = Vector256.MultiplyAddEstimate(p, Vector256.Create(Unsafe.Add(ref weightBase, 1U)), s1);
            s2 = Vector256.MultiplyAddEstimate(p, Vector256.Create(weightBase), s2);

            for (int t = 3; t < kernelLength; t++)
            {
                p = Vector256.LoadUnsafe(ref source, Unsafe.Add(ref offsetBase, (uint)t));
                s0 = Vector256.MultiplyAddEstimate(p, Vector256.Create(Unsafe.Add(ref weightBase, (uint)t)), s0);
                s1 = Vector256.MultiplyAddEstimate(p, Vector256.Create(Unsafe.Add(ref weightBase, (uint)(t - 1))), s1);
                s2 = Vector256.MultiplyAddEstimate(p, Vector256.Create(Unsafe.Add(ref weightBase, (uint)(t - 2))), s2);
                s3 = Vector256.MultiplyAddEstimate(p, Vector256.Create(Unsafe.Add(ref weightBase, (uint)(t - 3))), s3);
            }

            p = Vector256.LoadUnsafe(ref source, Unsafe.Add(ref offsetBase, (uint)kernelLength));
            s1 = Vector256.MultiplyAddEstimate(p, Vector256.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 1))), s1);
            s2 = Vector256.MultiplyAddEstimate(p, Vector256.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 2))), s2);
            s3 = Vector256.MultiplyAddEstimate(p, Vector256.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 3))), s3);

            p = Vector256.LoadUnsafe(ref source, Unsafe.Add(ref offsetBase, (uint)(kernelLength + 1)));
            s2 = Vector256.MultiplyAddEstimate(p, Vector256.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 1))), s2);
            s3 = Vector256.MultiplyAddEstimate(p, Vector256.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 2))), s3);

            p = Vector256.LoadUnsafe(ref source, Unsafe.Add(ref offsetBase, (uint)(kernelLength + 2)));
            s3 = Vector256.MultiplyAddEstimate(p, Vector256.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 1))), s3);

            r0 = s0;
            r1 = s1;
            r2 = s2;
            r3 = s3;
        }

        /// <summary>
        /// Accumulates four consecutive output rows across 2 pixels (2 <see cref="Vector128{T}"/> registers per row)
        /// from <c>kernelLength + 3</c> shared source rows. Also serves the non-accelerated path.
        /// </summary>
        /// <param name="source">The base float reference shifted to the current destination column.</param>
        /// <param name="offsetBase">The first of <c>kernelLength + 3</c> source-row float offsets.</param>
        /// <param name="weightBase">The first of <c>kernelLength</c> scalar kernel weights (at least 4).</param>
        /// <param name="kernelLength">The number of kernel taps (at least 4).</param>
        /// <param name="r0a">Row 0 pixel 0 accumulator.</param>
        /// <param name="r0b">Row 0 pixel 1 accumulator.</param>
        /// <param name="r1a">Row 1 pixel 0 accumulator.</param>
        /// <param name="r1b">Row 1 pixel 1 accumulator.</param>
        /// <param name="r2a">Row 2 pixel 0 accumulator.</param>
        /// <param name="r2b">Row 2 pixel 1 accumulator.</param>
        /// <param name="r3a">Row 3 pixel 0 accumulator.</param>
        /// <param name="r3b">Row 3 pixel 1 accumulator.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref float source,
            ref nuint offsetBase,
            ref float weightBase,
            int kernelLength,
            ref Vector128<float> r0a,
            ref Vector128<float> r0b,
            ref Vector128<float> r1a,
            ref Vector128<float> r1b,
            ref Vector128<float> r2a,
            ref Vector128<float> r2b,
            ref Vector128<float> r3a,
            ref Vector128<float> r3b)
        {
            // Same 4-row prologue/core/epilogue and exact tap order as wider operators (Arm64 NEON, SSE, software fallback).
            Vector128<float> s0a = r0a;
            Vector128<float> s0b = r0b;
            Vector128<float> s1a = r1a;
            Vector128<float> s1b = r1b;
            Vector128<float> s2a = r2a;
            Vector128<float> s2b = r2b;
            Vector128<float> s3a = r3a;
            Vector128<float> s3b = r3b;

            nuint o0 = offsetBase;
            Vector128<float> p0 = Vector128.LoadUnsafe(ref source, o0);
            Vector128<float> p1 = Vector128.LoadUnsafe(ref source, o0 + 4);
            Vector128<float> w = Vector128.Create(weightBase);
            s0a = Vector128.MultiplyAddEstimate(p0, w, s0a);
            s0b = Vector128.MultiplyAddEstimate(p1, w, s0b);

            nuint o1 = Unsafe.Add(ref offsetBase, 1U);
            p0 = Vector128.LoadUnsafe(ref source, o1);
            p1 = Vector128.LoadUnsafe(ref source, o1 + 4);
            w = Vector128.Create(Unsafe.Add(ref weightBase, 1U));
            s0a = Vector128.MultiplyAddEstimate(p0, w, s0a);
            s0b = Vector128.MultiplyAddEstimate(p1, w, s0b);
            w = Vector128.Create(weightBase);
            s1a = Vector128.MultiplyAddEstimate(p0, w, s1a);
            s1b = Vector128.MultiplyAddEstimate(p1, w, s1b);

            nuint o2 = Unsafe.Add(ref offsetBase, 2U);
            p0 = Vector128.LoadUnsafe(ref source, o2);
            p1 = Vector128.LoadUnsafe(ref source, o2 + 4);
            w = Vector128.Create(Unsafe.Add(ref weightBase, 2U));
            s0a = Vector128.MultiplyAddEstimate(p0, w, s0a);
            s0b = Vector128.MultiplyAddEstimate(p1, w, s0b);
            w = Vector128.Create(Unsafe.Add(ref weightBase, 1U));
            s1a = Vector128.MultiplyAddEstimate(p0, w, s1a);
            s1b = Vector128.MultiplyAddEstimate(p1, w, s1b);
            w = Vector128.Create(weightBase);
            s2a = Vector128.MultiplyAddEstimate(p0, w, s2a);
            s2b = Vector128.MultiplyAddEstimate(p1, w, s2b);

            for (int t = 3; t < kernelLength; t++)
            {
                nuint offset = Unsafe.Add(ref offsetBase, (uint)t);
                p0 = Vector128.LoadUnsafe(ref source, offset);
                p1 = Vector128.LoadUnsafe(ref source, offset + 4);

                w = Vector128.Create(Unsafe.Add(ref weightBase, (uint)t));
                s0a = Vector128.MultiplyAddEstimate(p0, w, s0a);
                s0b = Vector128.MultiplyAddEstimate(p1, w, s0b);

                w = Vector128.Create(Unsafe.Add(ref weightBase, (uint)(t - 1)));
                s1a = Vector128.MultiplyAddEstimate(p0, w, s1a);
                s1b = Vector128.MultiplyAddEstimate(p1, w, s1b);

                w = Vector128.Create(Unsafe.Add(ref weightBase, (uint)(t - 2)));
                s2a = Vector128.MultiplyAddEstimate(p0, w, s2a);
                s2b = Vector128.MultiplyAddEstimate(p1, w, s2b);

                w = Vector128.Create(Unsafe.Add(ref weightBase, (uint)(t - 3)));
                s3a = Vector128.MultiplyAddEstimate(p0, w, s3a);
                s3b = Vector128.MultiplyAddEstimate(p1, w, s3b);
            }

            nuint ok0 = Unsafe.Add(ref offsetBase, (uint)kernelLength);
            p0 = Vector128.LoadUnsafe(ref source, ok0);
            p1 = Vector128.LoadUnsafe(ref source, ok0 + 4);
            w = Vector128.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 1)));
            s1a = Vector128.MultiplyAddEstimate(p0, w, s1a);
            s1b = Vector128.MultiplyAddEstimate(p1, w, s1b);
            w = Vector128.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 2)));
            s2a = Vector128.MultiplyAddEstimate(p0, w, s2a);
            s2b = Vector128.MultiplyAddEstimate(p1, w, s2b);
            w = Vector128.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 3)));
            s3a = Vector128.MultiplyAddEstimate(p0, w, s3a);
            s3b = Vector128.MultiplyAddEstimate(p1, w, s3b);

            nuint ok1 = Unsafe.Add(ref offsetBase, (uint)(kernelLength + 1));
            p0 = Vector128.LoadUnsafe(ref source, ok1);
            p1 = Vector128.LoadUnsafe(ref source, ok1 + 4);
            w = Vector128.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 1)));
            s2a = Vector128.MultiplyAddEstimate(p0, w, s2a);
            s2b = Vector128.MultiplyAddEstimate(p1, w, s2b);
            w = Vector128.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 2)));
            s3a = Vector128.MultiplyAddEstimate(p0, w, s3a);
            s3b = Vector128.MultiplyAddEstimate(p1, w, s3b);

            nuint ok2 = Unsafe.Add(ref offsetBase, (uint)(kernelLength + 2));
            p0 = Vector128.LoadUnsafe(ref source, ok2);
            p1 = Vector128.LoadUnsafe(ref source, ok2 + 4);
            w = Vector128.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 1)));
            s3a = Vector128.MultiplyAddEstimate(p0, w, s3a);
            s3b = Vector128.MultiplyAddEstimate(p1, w, s3b);

            r0a = s0a;
            r0b = s0b;
            r1a = s1a;
            r1b = s1b;
            r2a = s2a;
            r2b = s2b;
            r3a = s3a;
            r3b = s3b;
        }

        /// <summary>
        /// Accumulates four consecutive output rows across 1 pixel (1 <see cref="Vector128{T}"/> per row)
        /// from <c>kernelLength + 3</c> shared source rows. Also serves the non-accelerated path.
        /// </summary>
        /// <param name="source">The base float reference shifted to the current destination column.</param>
        /// <param name="offsetBase">The first of <c>kernelLength + 3</c> source-row float offsets.</param>
        /// <param name="weightBase">The first of <c>kernelLength</c> scalar kernel weights (at least 4).</param>
        /// <param name="kernelLength">The number of kernel taps (at least 4).</param>
        /// <param name="r0">Row 0 pixel 0 accumulator.</param>
        /// <param name="r1">Row 1 pixel 0 accumulator.</param>
        /// <param name="r2">Row 2 pixel 0 accumulator.</param>
        /// <param name="r3">Row 3 pixel 0 accumulator.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref float source,
            ref nuint offsetBase,
            ref float weightBase,
            int kernelLength,
            ref Vector128<float> r0,
            ref Vector128<float> r1,
            ref Vector128<float> r2,
            ref Vector128<float> r3)
        {
            // Remainder width: 1 pixel (4 floats = 1 XMM) across 4 rows (also serves the non-accelerated path)
            // using the same prologue/core/epilogue and exact tap order as the 2-vector overload.
            Vector128<float> s0 = r0;
            Vector128<float> s1 = r1;
            Vector128<float> s2 = r2;
            Vector128<float> s3 = r3;

            Vector128<float> p = Vector128.LoadUnsafe(ref source, offsetBase);
            s0 = Vector128.MultiplyAddEstimate(p, Vector128.Create(weightBase), s0);

            p = Vector128.LoadUnsafe(ref source, Unsafe.Add(ref offsetBase, 1U));
            s0 = Vector128.MultiplyAddEstimate(p, Vector128.Create(Unsafe.Add(ref weightBase, 1U)), s0);
            s1 = Vector128.MultiplyAddEstimate(p, Vector128.Create(weightBase), s1);

            p = Vector128.LoadUnsafe(ref source, Unsafe.Add(ref offsetBase, 2U));
            s0 = Vector128.MultiplyAddEstimate(p, Vector128.Create(Unsafe.Add(ref weightBase, 2U)), s0);
            s1 = Vector128.MultiplyAddEstimate(p, Vector128.Create(Unsafe.Add(ref weightBase, 1U)), s1);
            s2 = Vector128.MultiplyAddEstimate(p, Vector128.Create(weightBase), s2);

            for (int t = 3; t < kernelLength; t++)
            {
                p = Vector128.LoadUnsafe(ref source, Unsafe.Add(ref offsetBase, (uint)t));
                s0 = Vector128.MultiplyAddEstimate(p, Vector128.Create(Unsafe.Add(ref weightBase, (uint)t)), s0);
                s1 = Vector128.MultiplyAddEstimate(p, Vector128.Create(Unsafe.Add(ref weightBase, (uint)(t - 1))), s1);
                s2 = Vector128.MultiplyAddEstimate(p, Vector128.Create(Unsafe.Add(ref weightBase, (uint)(t - 2))), s2);
                s3 = Vector128.MultiplyAddEstimate(p, Vector128.Create(Unsafe.Add(ref weightBase, (uint)(t - 3))), s3);
            }

            p = Vector128.LoadUnsafe(ref source, Unsafe.Add(ref offsetBase, (uint)kernelLength));
            s1 = Vector128.MultiplyAddEstimate(p, Vector128.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 1))), s1);
            s2 = Vector128.MultiplyAddEstimate(p, Vector128.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 2))), s2);
            s3 = Vector128.MultiplyAddEstimate(p, Vector128.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 3))), s3);

            p = Vector128.LoadUnsafe(ref source, Unsafe.Add(ref offsetBase, (uint)(kernelLength + 1)));
            s2 = Vector128.MultiplyAddEstimate(p, Vector128.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 1))), s2);
            s3 = Vector128.MultiplyAddEstimate(p, Vector128.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 2))), s3);

            p = Vector128.LoadUnsafe(ref source, Unsafe.Add(ref offsetBase, (uint)(kernelLength + 2)));
            s3 = Vector128.MultiplyAddEstimate(p, Vector128.Create(Unsafe.Add(ref weightBase, (uint)(kernelLength - 1))), s3);

            r0 = s0;
            r1 = s1;
            r2 = s2;
            r3 = s3;
        }
    }
}
