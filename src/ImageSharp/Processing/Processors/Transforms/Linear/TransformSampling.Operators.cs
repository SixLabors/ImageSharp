// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Numerics.Tensors;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Processing.Processors.Convolution;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

// Transform sampling converts each source strip to associated Vector4 pixels through PixelOperations<TPixel>,
// then convolves those Vector4 pixels with the SIMD operators in this file.
//
// Data layout:
// - Each pixel is 4 floats (RGBA). A Vector128<float> holds 1 pixel, Vector256<float> holds 2 pixels, and
//   Vector512<float> holds 4 pixels.
// - Source strips are flat row-major Vector4 buffers of width regionStride. Four consecutive horizontal taps of
//   one source row occupy 16 consecutive floats, which fits in one unaligned Vector512<float> load.
//
// Operator traversal:
// - SampleRegionRow4x4 processes interior 4x4 kernels in batches of 16 pixels (Vector512), 8 pixels (Vector256),
//   or 4 pixels (Vector128). Each batch converts edge coordinates from double to float with Vector*.Narrow,
//   computes tap bounds and offsets in SIMD, evaluates all horizontal and vertical weights through TWeights
//   entirely in SIMD registers without stack round-trips, and calls the matching 4x4 convolution operator.
// - Vector512Convolve4x4Operator reduces 4 pixels at once with Shuffle4x128 (the same 2-stage transpose-reduce
//   used by ResizeKernel.HorizontalOperator) and stores all 4 pixels in one Vector512.StoreUnsafe.
// - Border pixels, 5-tap exact-integer centers, downsampling, and non-4x4 kernels use ConvolveVector4Row, which
//   accumulates arbitrary tap counts with Vector512, Vector256, and Vector128 row loops.
// - Vector128 operators also run when hardware SIMD is unavailable because the runtime emulates Vector128.
//
// Scalar equivalence:
// - All three 4x4 convolution operators combine rows in the same pairwise order:
//     col = ((row0 * wy0) + (row1 * wy1)) + ((row2 * wy2) + (row3 * wy3))
//   and combine the four horizontal taps in the same pairwise order:
//     (p0 + p2) + (p1 + p3)
//   so Vector512, Vector256, and Vector128 produce identical bits on the same machine.
// - MultiplyAddEstimate uses hardware FMA when available and separate multiply-add otherwise, matching the
//   same choice across all widths on one machine.

/// <content>
/// Contains the SIMD weight and convolution operators for filtered transforms.
/// </content>
internal static partial class TransformSampling
{
    /// <summary>
    /// Evaluates filter weights for a resampler across scalar and SIMD lanes.
    /// </summary>
    /// <typeparam name="TResampler">The resampler type.</typeparam>
    internal interface IWeightOperator<TResampler>
        where TResampler : struct, IResampler
    {
        /// <summary>
        /// Evaluates four filter weights from four sample distances.
        /// </summary>
        /// <param name="sampler">The resampler.</param>
        /// <param name="distances">The four sample distances.</param>
        /// <returns>The four filter weights.</returns>
        static abstract Vector128<float> Evaluate(in TResampler sampler, Vector128<float> distances);

        /// <summary>
        /// Evaluates eight filter weights from eight sample distances.
        /// </summary>
        /// <param name="sampler">The resampler.</param>
        /// <param name="distances">The eight sample distances.</param>
        /// <returns>The eight filter weights.</returns>
        static abstract Vector256<float> Evaluate(in TResampler sampler, Vector256<float> distances);

        /// <summary>
        /// Evaluates sixteen filter weights from sixteen sample distances.
        /// </summary>
        /// <param name="sampler">The resampler.</param>
        /// <param name="distances">The sixteen sample distances.</param>
        /// <returns>The sixteen filter weights.</returns>
        static abstract Vector512<float> Evaluate(in TResampler sampler, Vector512<float> distances);

        /// <summary>
        /// Writes filter weights for a kernel and optionally sums them.
        /// </summary>
        /// <param name="kernel">The resampling kernel.</param>
        /// <param name="sampler">The resampler.</param>
        /// <param name="scale">The filter scale in source coordinates.</param>
        /// <param name="weights">The destination span for weights.</param>
        /// <param name="sumWeights">Whether to accumulate the weight sum.</param>
        /// <returns>The weight sum when <paramref name="sumWeights"/> is true. Otherwise, zero.</returns>
        static abstract float WriteWeights(
            ResamplingKernel kernel,
            in TResampler sampler,
            double scale,
            Span<float> weights,
            bool sumWeights);
    }

    /// <summary>
    /// Samples one destination row slice from a pre-converted <see cref="Vector4"/> source region.
    /// </summary>
    /// <typeparam name="TResampler">The resampler type.</typeparam>
    /// <typeparam name="TWeights">The weight operator.</typeparam>
    /// <param name="region">The pre-converted associated RGBA source region.</param>
    /// <param name="regionBounds">The source rectangle covered by <paramref name="region"/>.</param>
    /// <param name="bounds">The full source rectangle.</param>
    /// <param name="sampler">The resampler.</param>
    /// <param name="edgeX">Projected source X edge coordinates for the row slice.</param>
    /// <param name="edgeY">Projected source Y edge coordinates for the row slice.</param>
    /// <param name="offset">The distance from the source to the repeated tile.</param>
    /// <param name="filter">The fixed filter scale and radius for the row.</param>
    /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
    /// <param name="borderWrapModeY">The vertical border wrapping mode.</param>
    /// <param name="weights">Worker scratch space for weights.</param>
    /// <param name="output">The destination associated RGBA output slice.</param>
    public static void SampleRegionRow<TResampler, TWeights>(
        ReadOnlySpan<Vector4> region,
        Rectangle regionBounds,
        in TransformBounds bounds,
        in TResampler sampler,
        Span<double> edgeX,
        Span<double> edgeY,
        (double X, double Y) offset,
        in SamplingFilter filter,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY,
        Span<float> weights,
        Span<Vector4> output)
        where TResampler : struct, IResampler
        where TWeights : struct, IWeightOperator<TResampler>
    {
        // These coordinates belong to this row only. Move each repeated axis
        // back to the source tile in place. Every lane and the tail use the
        // same offset. The first tile needs no translation.
        if (offset.X != 0)
        {
            TensorPrimitives.Subtract(edgeX, offset.X, edgeX);
        }

        if (offset.Y != 0)
        {
            TensorPrimitives.Subtract(edgeY, offset.Y, edgeY);
        }

        // Use the batched SIMD row operators for unscaled radius-2 (4x4: Bicubic, CatmullRom, Hermite,
        // MitchellNetravali, Robidoux, RobidouxSharp, Spline, Lanczos2) and radius-1 (2x2: Triangle) filters.
        // Border pixels and exact-integer centers fall back to SampleRegion.
        if (!filter.Downsampling)
        {
            if (filter.Radius.X == 2F && filter.Radius.Y == 2F)
            {
                SampleRegionRow4x4<TResampler, TWeights>(
                    region,
                    regionBounds,
                    bounds,
                    in sampler,
                    edgeX,
                    edgeY,
                    in filter,
                    borderWrapModeX,
                    borderWrapModeY,
                    weights,
                    output);

                return;
            }

            if (filter.Radius.X == 1F && filter.Radius.Y == 1F)
            {
                SampleRegionRow2x2<TResampler, TWeights>(
                    region,
                    regionBounds,
                    bounds,
                    in sampler,
                    edgeX,
                    edgeY,
                    in filter,
                    borderWrapModeX,
                    borderWrapModeY,
                    weights,
                    output);

                return;
            }
        }

        for (int i = 0; i < output.Length; i++)
        {
            output[i] = SampleRegion<TResampler, TWeights>(
                region,
                regionBounds,
                bounds,
                in sampler,
                edgeX[i],
                edgeY[i],
                in filter,
                borderWrapModeX,
                borderWrapModeY,
                weights);
        }
    }

    /// <summary>
    /// Samples a row slice of unscaled 4x4 interior pixels using register-resident SIMD weight evaluation and 4x4 convolution operators.
    /// </summary>
    /// <typeparam name="TResampler">The resampler type.</typeparam>
    /// <typeparam name="TWeights">The weight operator.</typeparam>
    /// <param name="region">The pre-converted associated RGBA source region.</param>
    /// <param name="regionBounds">The source rectangle covered by <paramref name="region"/>.</param>
    /// <param name="bounds">The full source rectangle.</param>
    /// <param name="sampler">The resampler.</param>
    /// <param name="edgeX">Projected source X edge coordinates.</param>
    /// <param name="edgeY">Projected source Y edge coordinates.</param>
    /// <param name="filter">The fixed unscaled filter.</param>
    /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
    /// <param name="borderWrapModeY">The vertical border wrapping mode.</param>
    /// <param name="weights">Worker scratch space for non-4x4 fallback samples.</param>
    /// <param name="output">The destination associated RGBA output slice.</param>
    private static void SampleRegionRow4x4<TResampler, TWeights>(
        ReadOnlySpan<Vector4> region,
        Rectangle regionBounds,
        in TransformBounds bounds,
        in TResampler sampler,
        ReadOnlySpan<double> edgeX,
        ReadOnlySpan<double> edgeY,
        in SamplingFilter filter,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY,
        Span<float> weights,
        Span<Vector4> output)
        where TResampler : struct, IResampler
        where TWeights : struct, IWeightOperator<TResampler>
    {
        int count = output.Length;
        int i = 0;

        ref double edgeXBase = ref MemoryMarshal.GetReference(edgeX);
        ref double edgeYBase = ref MemoryMarshal.GetReference(edgeY);
        ref float regionFloats = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector4, float>(region));
        ref float outputFloats = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector4, float>(output));
        int regionOriginX = regionBounds.Left;
        int regionOriginY = regionBounds.Top;
        int regionStride = regionBounds.Width;
        nuint rowFloatStride = (nuint)(uint)regionStride * 4;
        float boundsLeft = bounds.Pixels.Left;
        float boundsTop = bounds.Pixels.Top;
        float lastX = bounds.Pixels.Right - 1;
        float lastY = bounds.Pixels.Bottom - 1;

        if (Vector512.IsHardwareAccelerated && count >= 16)
        {
            Vector512<double> vHalf = Vector512.Create(0.5D);
            Vector512<float> vTwo = Vector512.Create(2F);
            Vector512<float> vThree = Vector512.Create(3F);
            Vector512<float> vLeft = Vector512.Create(boundsLeft);
            Vector512<float> vTop = Vector512.Create(boundsTop);
            Vector512<float> vLastX = Vector512.Create(lastX);
            Vector512<float> vLastY = Vector512.Create(lastY);
            Vector512<int> vOriginX = Vector512.Create(regionOriginX);
            Vector512<int> vOriginY = Vector512.Create(regionOriginY);
            Vector512<int> vStride = Vector512.Create(regionStride);

            for (; i <= count - 16; i += 16)
            {
                // Narrow 16 double edge coordinates to 16 float pixel-center coordinates.
                // Vector512.Narrow matches scalar (float)(edge - 0.5D) bit-for-bit.
                Vector512<float> centerX = Vector512.Narrow(
                    Vector512.LoadUnsafe(ref edgeXBase, (nuint)i) - vHalf,
                    Vector512.LoadUnsafe(ref edgeXBase, (nuint)(i + 8)) - vHalf);

                Vector512<float> centerY = Vector512.Narrow(
                    Vector512.LoadUnsafe(ref edgeYBase, (nuint)i) - vHalf,
                    Vector512.LoadUnsafe(ref edgeYBase, (nuint)(i + 8)) - vHalf);

                Vector512<float> startX = Vector512.Ceiling(centerX - vTwo);
                Vector512<float> endX = Vector512.Floor(centerX + vTwo);
                Vector512<float> startY = Vector512.Ceiling(centerY - vTwo);
                Vector512<float> endY = Vector512.Floor(centerY + vTwo);

                // Every lane must be an unclipped 4x4 interior kernel (end - start == 3).
                // Compare masks as integers because float AllBitsSet is NaN and NaN == NaN is false.
                Vector512<float> valid =
                    Vector512.GreaterThanOrEqual(startX, vLeft)
                    & Vector512.LessThanOrEqual(endX, vLastX)
                    & Vector512.Equals(endX - startX, vThree)
                    & Vector512.GreaterThanOrEqual(startY, vTop)
                    & Vector512.LessThanOrEqual(endY, vLastY)
                    & Vector512.Equals(endY - startY, vThree);

                if (valid.AsInt32() == Vector512<int>.AllBitsSet)
                {
                    // Evaluate horizontal and vertical tap weights across all 16 output pixels in parallel.
                    Vector512<float> dx0 = startX - centerX;
                    Vector512<float> dy0 = startY - centerY;

                    Vector512<float> wx0 = TWeights.Evaluate(in sampler, dx0);
                    Vector512<float> wx1 = TWeights.Evaluate(in sampler, dx0 + Vector512<float>.One);
                    Vector512<float> wx2 = TWeights.Evaluate(in sampler, dx0 + vTwo);
                    Vector512<float> wx3 = TWeights.Evaluate(in sampler, dx0 + vThree);

                    Vector512<float> wy0 = TWeights.Evaluate(in sampler, dy0);
                    Vector512<float> wy1 = TWeights.Evaluate(in sampler, dy0 + Vector512<float>.One);
                    Vector512<float> wy2 = TWeights.Evaluate(in sampler, dy0 + vTwo);
                    Vector512<float> wy3 = TWeights.Evaluate(in sampler, dy0 + vThree);

                    // Convert top-left source tap indices to float offsets inside the pre-converted strip.
                    // Each RGBA Vector4 occupies 4 floats, so shifting left by 2 multiplies the pixel offset by 4.
                    Vector512<int> localX = Vector512.ConvertToInt32(startX) - vOriginX;
                    Vector512<int> localY = Vector512.ConvertToInt32(startY) - vOriginY;
                    Vector512<int> floatOffsets = ((localY * vStride) + localX) << 2;

                    // Process four groups of 4 pixels in registers.
                    // This avoids stack round-trips and store-to-load forwarding stalls before convolution.
                    Vector256<int> offLo = floatOffsets.GetLower();
                    Vector256<int> offHi = floatOffsets.GetUpper();
                    Vector256<float> wx0Lo = wx0.GetLower();
                    Vector256<float> wx0Hi = wx0.GetUpper();
                    Vector256<float> wx1Lo = wx1.GetLower();
                    Vector256<float> wx1Hi = wx1.GetUpper();
                    Vector256<float> wx2Lo = wx2.GetLower();
                    Vector256<float> wx2Hi = wx2.GetUpper();
                    Vector256<float> wx3Lo = wx3.GetLower();
                    Vector256<float> wx3Hi = wx3.GetUpper();
                    Vector256<float> wy0Lo = wy0.GetLower();
                    Vector256<float> wy0Hi = wy0.GetUpper();
                    Vector256<float> wy1Lo = wy1.GetLower();
                    Vector256<float> wy1Hi = wy1.GetUpper();
                    Vector256<float> wy2Lo = wy2.GetLower();
                    Vector256<float> wy2Hi = wy2.GetUpper();
                    Vector256<float> wy3Lo = wy3.GetLower();
                    Vector256<float> wy3Hi = wy3.GetUpper();

                    nuint outOffset = (nuint)(uint)i * 4;

                    Vector512Convolve4x4Operator.Apply4(
                        ref regionFloats,
                        rowFloatStride,
                        offLo.GetLower(),
                        wx0Lo.GetLower(),
                        wx1Lo.GetLower(),
                        wx2Lo.GetLower(),
                        wx3Lo.GetLower(),
                        wy0Lo.GetLower(),
                        wy1Lo.GetLower(),
                        wy2Lo.GetLower(),
                        wy3Lo.GetLower()).StoreUnsafe(ref outputFloats, outOffset);

                    Vector512Convolve4x4Operator.Apply4(
                        ref regionFloats,
                        rowFloatStride,
                        offLo.GetUpper(),
                        wx0Lo.GetUpper(),
                        wx1Lo.GetUpper(),
                        wx2Lo.GetUpper(),
                        wx3Lo.GetUpper(),
                        wy0Lo.GetUpper(),
                        wy1Lo.GetUpper(),
                        wy2Lo.GetUpper(),
                        wy3Lo.GetUpper()).StoreUnsafe(ref outputFloats, outOffset + 16);

                    Vector512Convolve4x4Operator.Apply4(
                        ref regionFloats,
                        rowFloatStride,
                        offHi.GetLower(),
                        wx0Hi.GetLower(),
                        wx1Hi.GetLower(),
                        wx2Hi.GetLower(),
                        wx3Hi.GetLower(),
                        wy0Hi.GetLower(),
                        wy1Hi.GetLower(),
                        wy2Hi.GetLower(),
                        wy3Hi.GetLower()).StoreUnsafe(ref outputFloats, outOffset + 32);

                    Vector512Convolve4x4Operator.Apply4(
                        ref regionFloats,
                        rowFloatStride,
                        offHi.GetUpper(),
                        wx0Hi.GetUpper(),
                        wx1Hi.GetUpper(),
                        wx2Hi.GetUpper(),
                        wx3Hi.GetUpper(),
                        wy0Hi.GetUpper(),
                        wy1Hi.GetUpper(),
                        wy2Hi.GetUpper(),
                        wy3Hi.GetUpper()).StoreUnsafe(ref outputFloats, outOffset + 48);
                }
                else
                {
                    for (int k = 0; k < 16; k++)
                    {
                        output[i + k] = SampleRegion<TResampler, TWeights>(
                            region,
                            regionBounds,
                            bounds,
                            in sampler,
                            edgeX[i + k],
                            edgeY[i + k],
                            in filter,
                            borderWrapModeX,
                            borderWrapModeY,
                            weights);
                    }
                }
            }
        }

        if (Vector256.IsHardwareAccelerated && count - i >= 8)
        {
            Vector256<double> vHalf = Vector256.Create(0.5D);
            Vector256<float> vTwo = Vector256.Create(2F);
            Vector256<float> vThree = Vector256.Create(3F);
            Vector256<float> vLeft = Vector256.Create(boundsLeft);
            Vector256<float> vTop = Vector256.Create(boundsTop);
            Vector256<float> vLastX = Vector256.Create(lastX);
            Vector256<float> vLastY = Vector256.Create(lastY);
            Vector256<int> vOriginX = Vector256.Create(regionOriginX);
            Vector256<int> vOriginY = Vector256.Create(regionOriginY);
            Vector256<int> vStride = Vector256.Create(regionStride);

            for (; i <= count - 8; i += 8)
            {
                Vector256<float> centerX = Vector256.Narrow(
                    Vector256.LoadUnsafe(ref edgeXBase, (nuint)i) - vHalf,
                    Vector256.LoadUnsafe(ref edgeXBase, (nuint)(i + 4)) - vHalf);

                Vector256<float> centerY = Vector256.Narrow(
                    Vector256.LoadUnsafe(ref edgeYBase, (nuint)i) - vHalf,
                    Vector256.LoadUnsafe(ref edgeYBase, (nuint)(i + 4)) - vHalf);

                Vector256<float> startX = Vector256.Ceiling(centerX - vTwo);
                Vector256<float> endX = Vector256.Floor(centerX + vTwo);
                Vector256<float> startY = Vector256.Ceiling(centerY - vTwo);
                Vector256<float> endY = Vector256.Floor(centerY + vTwo);

                Vector256<float> valid =
                    Vector256.GreaterThanOrEqual(startX, vLeft)
                    & Vector256.LessThanOrEqual(endX, vLastX)
                    & Vector256.Equals(endX - startX, vThree)
                    & Vector256.GreaterThanOrEqual(startY, vTop)
                    & Vector256.LessThanOrEqual(endY, vLastY)
                    & Vector256.Equals(endY - startY, vThree);

                if (valid.AsInt32() == Vector256<int>.AllBitsSet)
                {
                    Vector256<float> dx0 = startX - centerX;
                    Vector256<float> dy0 = startY - centerY;

                    Vector256<float> wx0 = TWeights.Evaluate(in sampler, dx0);
                    Vector256<float> wx1 = TWeights.Evaluate(in sampler, dx0 + Vector256<float>.One);
                    Vector256<float> wx2 = TWeights.Evaluate(in sampler, dx0 + vTwo);
                    Vector256<float> wx3 = TWeights.Evaluate(in sampler, dx0 + vThree);

                    Vector256<float> wy0 = TWeights.Evaluate(in sampler, dy0);
                    Vector256<float> wy1 = TWeights.Evaluate(in sampler, dy0 + Vector256<float>.One);
                    Vector256<float> wy2 = TWeights.Evaluate(in sampler, dy0 + vTwo);
                    Vector256<float> wy3 = TWeights.Evaluate(in sampler, dy0 + vThree);

                    Vector256<int> localX = Vector256.ConvertToInt32(startX) - vOriginX;
                    Vector256<int> localY = Vector256.ConvertToInt32(startY) - vOriginY;
                    Vector256<int> floatOffsets = ((localY * vStride) + localX) << 2;

                    nuint outOffset = (nuint)(uint)i * 4;

                    Vector256Convolve4x4Operator.Apply4(
                        ref regionFloats,
                        rowFloatStride,
                        floatOffsets.GetLower(),
                        wx0.GetLower(),
                        wx1.GetLower(),
                        wx2.GetLower(),
                        wx3.GetLower(),
                        wy0.GetLower(),
                        wy1.GetLower(),
                        wy2.GetLower(),
                        wy3.GetLower(),
                        ref outputFloats,
                        outOffset);

                    Vector256Convolve4x4Operator.Apply4(
                        ref regionFloats,
                        rowFloatStride,
                        floatOffsets.GetUpper(),
                        wx0.GetUpper(),
                        wx1.GetUpper(),
                        wx2.GetUpper(),
                        wx3.GetUpper(),
                        wy0.GetUpper(),
                        wy1.GetUpper(),
                        wy2.GetUpper(),
                        wy3.GetUpper(),
                        ref outputFloats,
                        outOffset + 16);
                }
                else
                {
                    for (int k = 0; k < 8; k++)
                    {
                        output[i + k] = SampleRegion<TResampler, TWeights>(
                            region,
                            regionBounds,
                            bounds,
                            in sampler,
                            edgeX[i + k],
                            edgeY[i + k],
                            in filter,
                            borderWrapModeX,
                            borderWrapModeY,
                            weights);
                    }
                }
            }
        }

        if (Vector128.IsHardwareAccelerated && count - i >= 4)
        {
            Vector128<double> vHalf = Vector128.Create(0.5D);
            Vector128<float> vTwo = Vector128.Create(2F);
            Vector128<float> vThree = Vector128.Create(3F);
            Vector128<float> vLeft = Vector128.Create(boundsLeft);
            Vector128<float> vTop = Vector128.Create(boundsTop);
            Vector128<float> vLastX = Vector128.Create(lastX);
            Vector128<float> vLastY = Vector128.Create(lastY);
            Vector128<int> vOriginX = Vector128.Create(regionOriginX);
            Vector128<int> vOriginY = Vector128.Create(regionOriginY);
            Vector128<int> vStride = Vector128.Create(regionStride);

            for (; i <= count - 4; i += 4)
            {
                Vector128<float> centerX = Vector128.Narrow(
                    Vector128.LoadUnsafe(ref edgeXBase, (nuint)i) - vHalf,
                    Vector128.LoadUnsafe(ref edgeXBase, (nuint)(i + 2)) - vHalf);

                Vector128<float> centerY = Vector128.Narrow(
                    Vector128.LoadUnsafe(ref edgeYBase, (nuint)i) - vHalf,
                    Vector128.LoadUnsafe(ref edgeYBase, (nuint)(i + 2)) - vHalf);

                Vector128<float> startX = Vector128.Ceiling(centerX - vTwo);
                Vector128<float> endX = Vector128.Floor(centerX + vTwo);
                Vector128<float> startY = Vector128.Ceiling(centerY - vTwo);
                Vector128<float> endY = Vector128.Floor(centerY + vTwo);

                Vector128<float> valid =
                    Vector128.GreaterThanOrEqual(startX, vLeft)
                    & Vector128.LessThanOrEqual(endX, vLastX)
                    & Vector128.Equals(endX - startX, vThree)
                    & Vector128.GreaterThanOrEqual(startY, vTop)
                    & Vector128.LessThanOrEqual(endY, vLastY)
                    & Vector128.Equals(endY - startY, vThree);

                if (valid.AsInt32() == Vector128<int>.AllBitsSet)
                {
                    Vector128<float> dx0 = startX - centerX;
                    Vector128<float> dy0 = startY - centerY;

                    Vector128<float> wx0 = TWeights.Evaluate(in sampler, dx0);
                    Vector128<float> wx1 = TWeights.Evaluate(in sampler, dx0 + Vector128<float>.One);
                    Vector128<float> wx2 = TWeights.Evaluate(in sampler, dx0 + vTwo);
                    Vector128<float> wx3 = TWeights.Evaluate(in sampler, dx0 + vThree);

                    Vector128<float> wy0 = TWeights.Evaluate(in sampler, dy0);
                    Vector128<float> wy1 = TWeights.Evaluate(in sampler, dy0 + Vector128<float>.One);
                    Vector128<float> wy2 = TWeights.Evaluate(in sampler, dy0 + vTwo);
                    Vector128<float> wy3 = TWeights.Evaluate(in sampler, dy0 + vThree);

                    Vector128<int> localX = Vector128.ConvertToInt32(startX) - vOriginX;
                    Vector128<int> localY = Vector128.ConvertToInt32(startY) - vOriginY;
                    Vector128<int> floatOffsets = ((localY * vStride) + localX) << 2;

                    Vector128Convolve4x4Operator.Apply4(
                        ref regionFloats,
                        rowFloatStride,
                        floatOffsets,
                        wx0,
                        wx1,
                        wx2,
                        wx3,
                        wy0,
                        wy1,
                        wy2,
                        wy3,
                        ref outputFloats,
                        (nuint)(uint)i * 4);
                }
                else
                {
                    for (int k = 0; k < 4; k++)
                    {
                        output[i + k] = SampleRegion<TResampler, TWeights>(
                            region,
                            regionBounds,
                            bounds,
                            in sampler,
                            edgeX[i + k],
                            edgeY[i + k],
                            in filter,
                            borderWrapModeX,
                            borderWrapModeY,
                            weights);
                    }
                }
            }
        }

        // Remaining 0 to 3 pixels (or full row when hardware SIMD is unavailable).
        for (; i < count; i++)
        {
            output[i] = SampleRegion<TResampler, TWeights>(
                region,
                regionBounds,
                bounds,
                in sampler,
                edgeX[i],
                edgeY[i],
                in filter,
                borderWrapModeX,
                borderWrapModeY,
                weights);
        }
    }

    /// <summary>
    /// Samples a row slice of unscaled 2x2 interior pixels using register-resident SIMD weight evaluation and 2x2 convolution operators.
    /// </summary>
    /// <typeparam name="TResampler">The resampler type.</typeparam>
    /// <typeparam name="TWeights">The weight operator.</typeparam>
    /// <param name="region">The pre-converted associated RGBA source region.</param>
    /// <param name="regionBounds">The source rectangle covered by <paramref name="region"/>.</param>
    /// <param name="bounds">The full source rectangle.</param>
    /// <param name="sampler">The resampler.</param>
    /// <param name="edgeX">Projected source X edge coordinates.</param>
    /// <param name="edgeY">Projected source Y edge coordinates.</param>
    /// <param name="filter">The fixed unscaled filter.</param>
    /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
    /// <param name="borderWrapModeY">The vertical border wrapping mode.</param>
    /// <param name="weights">Worker scratch space for non-2x2 fallback samples.</param>
    /// <param name="output">The destination associated RGBA output slice.</param>
    private static void SampleRegionRow2x2<TResampler, TWeights>(
        ReadOnlySpan<Vector4> region,
        Rectangle regionBounds,
        in TransformBounds bounds,
        in TResampler sampler,
        ReadOnlySpan<double> edgeX,
        ReadOnlySpan<double> edgeY,
        in SamplingFilter filter,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY,
        Span<float> weights,
        Span<Vector4> output)
        where TResampler : struct, IResampler
        where TWeights : struct, IWeightOperator<TResampler>
    {
        int count = output.Length;
        int i = 0;

        ref double edgeXBase = ref MemoryMarshal.GetReference(edgeX);
        ref double edgeYBase = ref MemoryMarshal.GetReference(edgeY);
        ref float regionFloats = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector4, float>(region));
        ref float outputFloats = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector4, float>(output));
        int regionOriginX = regionBounds.Left;
        int regionOriginY = regionBounds.Top;
        int regionStride = regionBounds.Width;
        nuint rowFloatStride = (nuint)(uint)regionStride * 4;

        // A pair of taps can fit in the image but still touch a partial edge
        // pixel. Let SampleRegion apply the wrap rule to those pairs.
        float boundsLeft = (float)bounds.Horizontal.Start;
        float boundsTop = (float)bounds.Vertical.Start;
        float lastX = (float)(bounds.Horizontal.End - 1);
        float lastY = (float)(bounds.Vertical.End - 1);

        if (Vector512.IsHardwareAccelerated && count >= 16)
        {
            Vector512<double> vHalf = Vector512.Create(0.5D);
            Vector512<float> vLeft = Vector512.Create(boundsLeft);
            Vector512<float> vTop = Vector512.Create(boundsTop);
            Vector512<float> vLastX = Vector512.Create(lastX);
            Vector512<float> vLastY = Vector512.Create(lastY);
            Vector512<int> vOriginX = Vector512.Create(regionOriginX);
            Vector512<int> vOriginY = Vector512.Create(regionOriginY);
            Vector512<int> vStride = Vector512.Create(regionStride);

            for (; i <= count - 16; i += 16)
            {
                Vector512<float> centerX = Vector512.Narrow(
                    Vector512.LoadUnsafe(ref edgeXBase, (nuint)i) - vHalf,
                    Vector512.LoadUnsafe(ref edgeXBase, (nuint)(i + 8)) - vHalf);

                Vector512<float> centerY = Vector512.Narrow(
                    Vector512.LoadUnsafe(ref edgeYBase, (nuint)i) - vHalf,
                    Vector512.LoadUnsafe(ref edgeYBase, (nuint)(i + 8)) - vHalf);

                Vector512<float> startX = Vector512.Ceiling(centerX - Vector512<float>.One);
                Vector512<float> endX = Vector512.Floor(centerX + Vector512<float>.One);
                Vector512<float> startY = Vector512.Ceiling(centerY - Vector512<float>.One);
                Vector512<float> endY = Vector512.Floor(centerY + Vector512<float>.One);

                Vector512<float> valid =
                    Vector512.GreaterThanOrEqual(startX, vLeft)
                    & Vector512.LessThanOrEqual(endX, vLastX)
                    & Vector512.Equals(endX - startX, Vector512<float>.One)
                    & Vector512.GreaterThanOrEqual(startY, vTop)
                    & Vector512.LessThanOrEqual(endY, vLastY)
                    & Vector512.Equals(endY - startY, Vector512<float>.One);

                if (valid.AsInt32() == Vector512<int>.AllBitsSet)
                {
                    Vector512<float> dx0 = startX - centerX;
                    Vector512<float> dy0 = startY - centerY;

                    Vector512<float> wx0 = TWeights.Evaluate(in sampler, dx0);
                    Vector512<float> wx1 = TWeights.Evaluate(in sampler, dx0 + Vector512<float>.One);
                    Vector512<float> wy0 = TWeights.Evaluate(in sampler, dy0);
                    Vector512<float> wy1 = TWeights.Evaluate(in sampler, dy0 + Vector512<float>.One);

                    Vector512<int> localX = Vector512.ConvertToInt32(startX) - vOriginX;
                    Vector512<int> localY = Vector512.ConvertToInt32(startY) - vOriginY;
                    Vector512<int> floatOffsets = ((localY * vStride) + localX) << 2;

                    Vector256<int> offLo = floatOffsets.GetLower();
                    Vector256<int> offHi = floatOffsets.GetUpper();
                    Vector256<float> wx0Lo = wx0.GetLower();
                    Vector256<float> wx0Hi = wx0.GetUpper();
                    Vector256<float> wx1Lo = wx1.GetLower();
                    Vector256<float> wx1Hi = wx1.GetUpper();
                    Vector256<float> wy0Lo = wy0.GetLower();
                    Vector256<float> wy0Hi = wy0.GetUpper();
                    Vector256<float> wy1Lo = wy1.GetLower();
                    Vector256<float> wy1Hi = wy1.GetUpper();

                    nuint outOffset = (nuint)(uint)i * 4;

                    Vector256Convolve2x2Operator.Apply4(
                        ref regionFloats,
                        rowFloatStride,
                        offLo.GetLower(),
                        wx0Lo.GetLower(),
                        wx1Lo.GetLower(),
                        wy0Lo.GetLower(),
                        wy1Lo.GetLower(),
                        ref outputFloats,
                        outOffset);

                    Vector256Convolve2x2Operator.Apply4(
                        ref regionFloats,
                        rowFloatStride,
                        offLo.GetUpper(),
                        wx0Lo.GetUpper(),
                        wx1Lo.GetUpper(),
                        wy0Lo.GetUpper(),
                        wy1Lo.GetUpper(),
                        ref outputFloats,
                        outOffset + 16);

                    Vector256Convolve2x2Operator.Apply4(
                        ref regionFloats,
                        rowFloatStride,
                        offHi.GetLower(),
                        wx0Hi.GetLower(),
                        wx1Hi.GetLower(),
                        wy0Hi.GetLower(),
                        wy1Hi.GetLower(),
                        ref outputFloats,
                        outOffset + 32);

                    Vector256Convolve2x2Operator.Apply4(
                        ref regionFloats,
                        rowFloatStride,
                        offHi.GetUpper(),
                        wx0Hi.GetUpper(),
                        wx1Hi.GetUpper(),
                        wy0Hi.GetUpper(),
                        wy1Hi.GetUpper(),
                        ref outputFloats,
                        outOffset + 48);
                }
                else
                {
                    for (int k = 0; k < 16; k++)
                    {
                        output[i + k] = SampleRegion<TResampler, TWeights>(
                            region,
                            regionBounds,
                            bounds,
                            in sampler,
                            edgeX[i + k],
                            edgeY[i + k],
                            in filter,
                            borderWrapModeX,
                            borderWrapModeY,
                            weights);
                    }
                }
            }
        }

        if (Vector256.IsHardwareAccelerated && count - i >= 8)
        {
            Vector256<double> vHalf = Vector256.Create(0.5D);
            Vector256<float> vLeft = Vector256.Create(boundsLeft);
            Vector256<float> vTop = Vector256.Create(boundsTop);
            Vector256<float> vLastX = Vector256.Create(lastX);
            Vector256<float> vLastY = Vector256.Create(lastY);
            Vector256<int> vOriginX = Vector256.Create(regionOriginX);
            Vector256<int> vOriginY = Vector256.Create(regionOriginY);
            Vector256<int> vStride = Vector256.Create(regionStride);

            for (; i <= count - 8; i += 8)
            {
                Vector256<float> centerX = Vector256.Narrow(
                    Vector256.LoadUnsafe(ref edgeXBase, (nuint)i) - vHalf,
                    Vector256.LoadUnsafe(ref edgeXBase, (nuint)(i + 4)) - vHalf);

                Vector256<float> centerY = Vector256.Narrow(
                    Vector256.LoadUnsafe(ref edgeYBase, (nuint)i) - vHalf,
                    Vector256.LoadUnsafe(ref edgeYBase, (nuint)(i + 4)) - vHalf);

                Vector256<float> startX = Vector256.Ceiling(centerX - Vector256<float>.One);
                Vector256<float> endX = Vector256.Floor(centerX + Vector256<float>.One);
                Vector256<float> startY = Vector256.Ceiling(centerY - Vector256<float>.One);
                Vector256<float> endY = Vector256.Floor(centerY + Vector256<float>.One);

                Vector256<float> valid =
                    Vector256.GreaterThanOrEqual(startX, vLeft)
                    & Vector256.LessThanOrEqual(endX, vLastX)
                    & Vector256.Equals(endX - startX, Vector256<float>.One)
                    & Vector256.GreaterThanOrEqual(startY, vTop)
                    & Vector256.LessThanOrEqual(endY, vLastY)
                    & Vector256.Equals(endY - startY, Vector256<float>.One);

                if (valid.AsInt32() == Vector256<int>.AllBitsSet)
                {
                    Vector256<float> dx0 = startX - centerX;
                    Vector256<float> dy0 = startY - centerY;

                    Vector256<float> wx0 = TWeights.Evaluate(in sampler, dx0);
                    Vector256<float> wx1 = TWeights.Evaluate(in sampler, dx0 + Vector256<float>.One);
                    Vector256<float> wy0 = TWeights.Evaluate(in sampler, dy0);
                    Vector256<float> wy1 = TWeights.Evaluate(in sampler, dy0 + Vector256<float>.One);

                    Vector256<int> localX = Vector256.ConvertToInt32(startX) - vOriginX;
                    Vector256<int> localY = Vector256.ConvertToInt32(startY) - vOriginY;
                    Vector256<int> floatOffsets = ((localY * vStride) + localX) << 2;

                    nuint outOffset = (nuint)(uint)i * 4;

                    Vector256Convolve2x2Operator.Apply4(
                        ref regionFloats,
                        rowFloatStride,
                        floatOffsets.GetLower(),
                        wx0.GetLower(),
                        wx1.GetLower(),
                        wy0.GetLower(),
                        wy1.GetLower(),
                        ref outputFloats,
                        outOffset);

                    Vector256Convolve2x2Operator.Apply4(
                        ref regionFloats,
                        rowFloatStride,
                        floatOffsets.GetUpper(),
                        wx0.GetUpper(),
                        wx1.GetUpper(),
                        wy0.GetUpper(),
                        wy1.GetUpper(),
                        ref outputFloats,
                        outOffset + 16);
                }
                else
                {
                    for (int k = 0; k < 8; k++)
                    {
                        output[i + k] = SampleRegion<TResampler, TWeights>(
                            region,
                            regionBounds,
                            bounds,
                            in sampler,
                            edgeX[i + k],
                            edgeY[i + k],
                            in filter,
                            borderWrapModeX,
                            borderWrapModeY,
                            weights);
                    }
                }
            }
        }

        if (Vector128.IsHardwareAccelerated && count - i >= 4)
        {
            Vector128<double> vHalf = Vector128.Create(0.5D);
            Vector128<float> vLeft = Vector128.Create(boundsLeft);
            Vector128<float> vTop = Vector128.Create(boundsTop);
            Vector128<float> vLastX = Vector128.Create(lastX);
            Vector128<float> vLastY = Vector128.Create(lastY);
            Vector128<int> vOriginX = Vector128.Create(regionOriginX);
            Vector128<int> vOriginY = Vector128.Create(regionOriginY);
            Vector128<int> vStride = Vector128.Create(regionStride);

            for (; i <= count - 4; i += 4)
            {
                Vector128<float> centerX = Vector128.Narrow(
                    Vector128.LoadUnsafe(ref edgeXBase, (nuint)i) - vHalf,
                    Vector128.LoadUnsafe(ref edgeXBase, (nuint)(i + 2)) - vHalf);

                Vector128<float> centerY = Vector128.Narrow(
                    Vector128.LoadUnsafe(ref edgeYBase, (nuint)i) - vHalf,
                    Vector128.LoadUnsafe(ref edgeYBase, (nuint)(i + 2)) - vHalf);

                Vector128<float> startX = Vector128.Ceiling(centerX - Vector128<float>.One);
                Vector128<float> endX = Vector128.Floor(centerX + Vector128<float>.One);
                Vector128<float> startY = Vector128.Ceiling(centerY - Vector128<float>.One);
                Vector128<float> endY = Vector128.Floor(centerY + Vector128<float>.One);

                Vector128<float> valid =
                    Vector128.GreaterThanOrEqual(startX, vLeft)
                    & Vector128.LessThanOrEqual(endX, vLastX)
                    & Vector128.Equals(endX - startX, Vector128<float>.One)
                    & Vector128.GreaterThanOrEqual(startY, vTop)
                    & Vector128.LessThanOrEqual(endY, vLastY)
                    & Vector128.Equals(endY - startY, Vector128<float>.One);

                if (valid.AsInt32() == Vector128<int>.AllBitsSet)
                {
                    Vector128<float> dx0 = startX - centerX;
                    Vector128<float> dy0 = startY - centerY;

                    Vector128<float> wx0 = TWeights.Evaluate(in sampler, dx0);
                    Vector128<float> wx1 = TWeights.Evaluate(in sampler, dx0 + Vector128<float>.One);
                    Vector128<float> wy0 = TWeights.Evaluate(in sampler, dy0);
                    Vector128<float> wy1 = TWeights.Evaluate(in sampler, dy0 + Vector128<float>.One);

                    Vector128<int> localX = Vector128.ConvertToInt32(startX) - vOriginX;
                    Vector128<int> localY = Vector128.ConvertToInt32(startY) - vOriginY;
                    Vector128<int> floatOffsets = ((localY * vStride) + localX) << 2;

                    Vector128Convolve2x2Operator.Apply4(
                        ref regionFloats,
                        rowFloatStride,
                        floatOffsets,
                        wx0,
                        wx1,
                        wy0,
                        wy1,
                        ref outputFloats,
                        (nuint)(uint)i * 4);
                }
                else
                {
                    for (int k = 0; k < 4; k++)
                    {
                        output[i + k] = SampleRegion<TResampler, TWeights>(
                            region,
                            regionBounds,
                            bounds,
                            in sampler,
                            edgeX[i + k],
                            edgeY[i + k],
                            in filter,
                            borderWrapModeX,
                            borderWrapModeY,
                            weights);
                    }
                }
            }
        }

        // Remaining 0 to 3 pixels (or full row when hardware SIMD is unavailable).
        for (; i < count; i++)
        {
            output[i] = SampleRegion<TResampler, TWeights>(
                region,
                regionBounds,
                bounds,
                in sampler,
                edgeX[i],
                edgeY[i],
                in filter,
                borderWrapModeX,
                borderWrapModeY,
                weights);
        }
    }

    /// <summary>
    /// Computes the weighted sum of consecutive <see cref="Vector4"/> pixels using the widest available SIMD width.
    /// </summary>
    /// <remarks>
    /// All widths accumulate four-tap blocks with the same partial-sum order <c>(p0 + p2) + (p1 + p3)</c>
    /// before adding any remaining 1 to 3 taps, matching <see cref="ResizeKernel"/> horizontal scalar equivalence.
    /// </remarks>
    /// <param name="row">The converted associated RGBA pixels.</param>
    /// <param name="weights">The horizontal weights matching <paramref name="row"/>.</param>
    /// <returns>The weighted RGBA sum.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> ConvolveVector4Row(ReadOnlySpan<Vector4> row, ReadOnlySpan<float> weights)
    {
        ref float rowFloats = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<Vector4, float>(row));
        int width = row.Length;
        int x = 0;
        Vector128<float> sum = Vector128<float>.Zero;

        // Each Vector512<float> holds 4 consecutive RGBA pixels (16 floats).
        // Partial sum l (0..3) accumulates taps with t % 4 == l, then folds (p0 + p2) + (p1 + p3).
        if (Vector512.IsHardwareAccelerated && width >= 4)
        {
            Vector512<float> acc512 = Vector512<float>.Zero;

            for (; x <= width - 4; x += 4)
            {
                Vector512<float> expanded = Vector512.Create(
                    Vector256.Create(Vector128.Create(weights[x]), Vector128.Create(weights[x + 1])),
                    Vector256.Create(Vector128.Create(weights[x + 2]), Vector128.Create(weights[x + 3])));

                acc512 = Vector512.MultiplyAddEstimate(
                    Vector512.LoadUnsafe(ref rowFloats, (nuint)(uint)x * 4),
                    expanded,
                    acc512);
            }

            Vector256<float> acc256 = acc512.GetLower() + acc512.GetUpper();
            sum = acc256.GetLower() + acc256.GetUpper();
        }
        else if (Vector256.IsHardwareAccelerated && width >= 4)
        {
            // Keep the exact same 4-way partial-sum order as Vector512:
            // accLo holds [p0 | p1] and accHi holds [p2 | p3], folding (p0 + p2) + (p1 + p3).
            Vector256<float> accLo = Vector256<float>.Zero;
            Vector256<float> accHi = Vector256<float>.Zero;

            for (; x <= width - 4; x += 4)
            {
                Vector256<float> wLo = Vector256.Create(Vector128.Create(weights[x]), Vector128.Create(weights[x + 1]));
                Vector256<float> wHi = Vector256.Create(Vector128.Create(weights[x + 2]), Vector128.Create(weights[x + 3]));

                accLo = Vector256.MultiplyAddEstimate(Vector256.LoadUnsafe(ref rowFloats, (nuint)(uint)x * 4), wLo, accLo);
                accHi = Vector256.MultiplyAddEstimate(Vector256.LoadUnsafe(ref rowFloats, (nuint)(uint)(x + 2) * 4), wHi, accHi);
            }

            Vector256<float> acc256 = accLo + accHi;
            sum = acc256.GetLower() + acc256.GetUpper();
        }
        else if (width >= 4)
        {
            // Vector128 and scalar fallback keep the exact same 4-way partial-sum order (p0 + p2) + (p1 + p3)
            // so Vector512, Vector256, Vector128, and scalar produce consistent results.
            Vector128<float> p0 = Vector128<float>.Zero;
            Vector128<float> p1 = Vector128<float>.Zero;
            Vector128<float> p2 = Vector128<float>.Zero;
            Vector128<float> p3 = Vector128<float>.Zero;

            for (; x <= width - 4; x += 4)
            {
                p0 = Vector128.MultiplyAddEstimate(Vector128.LoadUnsafe(ref rowFloats, (nuint)(uint)x * 4), Vector128.Create(weights[x]), p0);
                p1 = Vector128.MultiplyAddEstimate(Vector128.LoadUnsafe(ref rowFloats, (nuint)(uint)(x + 1) * 4), Vector128.Create(weights[x + 1]), p1);
                p2 = Vector128.MultiplyAddEstimate(Vector128.LoadUnsafe(ref rowFloats, (nuint)(uint)(x + 2) * 4), Vector128.Create(weights[x + 2]), p2);
                p3 = Vector128.MultiplyAddEstimate(Vector128.LoadUnsafe(ref rowFloats, (nuint)(uint)(x + 3) * 4), Vector128.Create(weights[x + 3]), p3);
            }

            sum = (p0 + p2) + (p1 + p3);
        }

        // Remaining 0 to 3 taps are added in increasing tap order across all SIMD widths.
        for (; x < width; x++)
        {
            sum = Vector128.MultiplyAddEstimate(
                Vector128.LoadUnsafe(ref rowFloats, (nuint)(uint)x * 4),
                Vector128.Create(weights[x]),
                sum);
        }

        return sum;
    }

    /// <summary>
    /// Evaluates filter weights through <see cref="IResampler.GetValue(float)"/> for any resampler,
    /// including custom implementations.
    /// </summary>
    /// <typeparam name="TResampler">The resampler type.</typeparam>
    internal readonly struct ScalarWeightOperator<TResampler> : IWeightOperator<TResampler>
        where TResampler : struct, IResampler
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Evaluate(in TResampler sampler, Vector128<float> distances)
            => Vector128.Create(
                sampler.GetValue(distances.GetElement(0)),
                sampler.GetValue(distances.GetElement(1)),
                sampler.GetValue(distances.GetElement(2)),
                sampler.GetValue(distances.GetElement(3)));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Evaluate(in TResampler sampler, Vector256<float> distances)
            => Vector256.Create(
                Evaluate(in sampler, distances.GetLower()),
                Evaluate(in sampler, distances.GetUpper()));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Evaluate(in TResampler sampler, Vector512<float> distances)
            => Vector512.Create(
                Evaluate(in sampler, distances.GetLower()),
                Evaluate(in sampler, distances.GetUpper()));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float WriteWeights(
            ResamplingKernel kernel,
            in TResampler sampler,
            double scale,
            Span<float> weights,
            bool sumWeights)
            => kernel.WriteWeights(in sampler, scale, weights, sumWeights);
    }

    /// <summary>
    /// Evaluates filter weights in SIMD batches through <see cref="IVectorizedResampler"/>.
    /// </summary>
    /// <typeparam name="TResampler">The vectorized resampler type.</typeparam>
    internal readonly struct SimdWeightOperator<TResampler> : IWeightOperator<TResampler>
        where TResampler : struct, IVectorizedResampler
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Evaluate(in TResampler sampler, Vector128<float> distances)
            => sampler.GetValue(distances);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Evaluate(in TResampler sampler, Vector256<float> distances)
            => sampler.GetValue(distances);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Evaluate(in TResampler sampler, Vector512<float> distances)
            => sampler.GetValue(distances);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float WriteWeights(
            ResamplingKernel kernel,
            in TResampler sampler,
            double scale,
            Span<float> weights,
            bool sumWeights)
        {
            int count = weights.Length;
            int start = kernel.Start;
            double center = kernel.Center;
            float floatScale = (float)scale;
            float sum = 0F;
            int i = 0;

            // Evaluate 16, 8, and 4 kernel taps in parallel through IVectorizedResampler, then finish any
            // scalar remainder. Compute the initial distance in double and divide by scale to match scalar WriteWeights.
            if (Vector512.IsHardwareAccelerated && count >= Vector512<float>.Count)
            {
                Vector512<float> offsets = Vector512.Create(0F, 1F, 2F, 3F, 4F, 5F, 6F, 7F, 8F, 9F, 10F, 11F, 12F, 13F, 14F, 15F);
                Vector512<float> step = Vector512.Create(16F);
                Vector512<float> baseDist = Vector512.Create((float)(start - center)) + offsets;
                Vector512<float> vScale = Vector512.Create(floatScale);
                Vector512<float> vSum = Vector512<float>.Zero;

                for (; i <= count - Vector512<float>.Count; i += Vector512<float>.Count, baseDist += step)
                {
                    Vector512<float> distances = scale == 1D ? baseDist : baseDist / vScale;
                    Vector512<float> w = sampler.GetValue(distances);
                    w.CopyTo(weights[i..]);

                    if (sumWeights)
                    {
                        vSum += w;
                    }
                }

                if (sumWeights)
                {
                    sum += Vector512.Sum(vSum);
                }
            }

            if (Vector256.IsHardwareAccelerated && count - i >= Vector256<float>.Count)
            {
                Vector256<float> offsets = Vector256.Create(0F, 1F, 2F, 3F, 4F, 5F, 6F, 7F);
                Vector256<float> step = Vector256.Create(8F);
                Vector256<float> baseDist = Vector256.Create((float)((start + i) - center)) + offsets;
                Vector256<float> vScale = Vector256.Create(floatScale);
                Vector256<float> vSum = Vector256<float>.Zero;

                for (; i <= count - Vector256<float>.Count; i += Vector256<float>.Count, baseDist += step)
                {
                    Vector256<float> distances = scale == 1D ? baseDist : baseDist / vScale;
                    Vector256<float> w = sampler.GetValue(distances);
                    w.CopyTo(weights[i..]);

                    if (sumWeights)
                    {
                        vSum += w;
                    }
                }

                if (sumWeights)
                {
                    sum += Vector256.Sum(vSum);
                }
            }

            if (Vector128.IsHardwareAccelerated && count - i >= Vector128<float>.Count)
            {
                Vector128<float> offsets = Vector128.Create(0F, 1F, 2F, 3F);
                Vector128<float> step = Vector128.Create(4F);
                Vector128<float> baseDist = Vector128.Create((float)((start + i) - center)) + offsets;
                Vector128<float> vScale = Vector128.Create(floatScale);
                Vector128<float> vSum = Vector128<float>.Zero;

                for (; i <= count - Vector128<float>.Count; i += Vector128<float>.Count, baseDist += step)
                {
                    Vector128<float> distances = scale == 1D ? baseDist : baseDist / vScale;
                    Vector128<float> w = sampler.GetValue(distances);
                    w.CopyTo(weights[i..]);

                    if (sumWeights)
                    {
                        vSum += w;
                    }
                }

                if (sumWeights)
                {
                    sum += Vector128.Sum(vSum);
                }
            }

            // Finish the remaining 0 to 3 taps with scalar evaluation.
            for (; i < count; i++)
            {
                float value = kernel.GetWeight(in sampler, scale, start + i);
                weights[i] = value;

                if (sumWeights)
                {
                    sum += value;
                }
            }

            return sum;
        }
    }

    /// <summary>
    /// Convolves four 4x4 regions of RGBA <see cref="Vector4"/> pixels in registers and returns all four
    /// destination pixels in one <see cref="Vector512{T}"/>.
    /// </summary>
    private readonly struct Vector512Convolve4x4Operator
    {
        /// <summary>
        /// Convolves four pixels from <paramref name="regionFloats"/> using register-resident offsets and weights.
        /// </summary>
        /// <param name="regionFloats">The first float of the pre-converted source region.</param>
        /// <param name="rowFloatStride">The float stride between adjacent source rows.</param>
        /// <param name="offsets">Four top-left tap float offsets for pixels 0..3.</param>
        /// <param name="wx0">Horizontal weight 0 for pixels 0..3.</param>
        /// <param name="wx1">Horizontal weight 1 for pixels 0..3.</param>
        /// <param name="wx2">Horizontal weight 2 for pixels 0..3.</param>
        /// <param name="wx3">Horizontal weight 3 for pixels 0..3.</param>
        /// <param name="wy0">Vertical weight 0 for pixels 0..3.</param>
        /// <param name="wy1">Vertical weight 1 for pixels 0..3.</param>
        /// <param name="wy2">Vertical weight 2 for pixels 0..3.</param>
        /// <param name="wy3">Vertical weight 3 for pixels 0..3.</param>
        /// <returns>Four destination RGBA pixels packed in one <see cref="Vector512{T}"/>.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply4(
            ref float regionFloats,
            nuint rowFloatStride,
            Vector128<int> offsets,
            Vector128<float> wx0,
            Vector128<float> wx1,
            Vector128<float> wx2,
            Vector128<float> wx3,
            Vector128<float> wy0,
            Vector128<float> wy1,
            Vector128<float> wy2,
            Vector128<float> wy3)
        {
            // Pack the horizontal weights for all four pixels into one Vector512<float>:
            //   [p0_w0 p1_w0 p2_w0 p3_w0 | p0_w1 p1_w1 p2_w1 p3_w1 | p0_w2 ... | p0_w3 ...]
            // Each 128-bit lane holds one tap across pixels 0..3. An in-lane ShuffleNative with
            // control 0b_kk_kk_kk_kk expands the four weights for pixel k in one 1-cycle vpermilps.
            Vector512<float> wxAll = Vector512.Create(Vector256.Create(wx0, wx1), Vector256.Create(wx2, wx3));
            Vector512<float> wyAll = Vector512.Create(Vector256.Create(wy0, wy1), Vector256.Create(wy2, wy3));

            Vector512<float> sum0 = ConvolvePixel(
                ref regionFloats,
                (nuint)(uint)offsets.GetElement(0),
                rowFloatStride,
                Vector512_.ShuffleNative(wxAll, 0b_00_00_00_00),
                Vector512.ShuffleNative(wyAll, Vector512.Create(0)),
                Vector512.ShuffleNative(wyAll, Vector512.Create(4)),
                Vector512.ShuffleNative(wyAll, Vector512.Create(8)),
                Vector512.ShuffleNative(wyAll, Vector512.Create(12)));

            Vector512<float> sum1 = ConvolvePixel(
                ref regionFloats,
                (nuint)(uint)offsets.GetElement(1),
                rowFloatStride,
                Vector512_.ShuffleNative(wxAll, 0b_01_01_01_01),
                Vector512.ShuffleNative(wyAll, Vector512.Create(1)),
                Vector512.ShuffleNative(wyAll, Vector512.Create(5)),
                Vector512.ShuffleNative(wyAll, Vector512.Create(9)),
                Vector512.ShuffleNative(wyAll, Vector512.Create(13)));

            Vector512<float> sum2 = ConvolvePixel(
                ref regionFloats,
                (nuint)(uint)offsets.GetElement(2),
                rowFloatStride,
                Vector512_.ShuffleNative(wxAll, 0b_10_10_10_10),
                Vector512.ShuffleNative(wyAll, Vector512.Create(2)),
                Vector512.ShuffleNative(wyAll, Vector512.Create(6)),
                Vector512.ShuffleNative(wyAll, Vector512.Create(10)),
                Vector512.ShuffleNative(wyAll, Vector512.Create(14)));

            Vector512<float> sum3 = ConvolvePixel(
                ref regionFloats,
                (nuint)(uint)offsets.GetElement(3),
                rowFloatStride,
                Vector512_.ShuffleNative(wxAll, 0b_11_11_11_11),
                Vector512.ShuffleNative(wyAll, Vector512.Create(3)),
                Vector512.ShuffleNative(wyAll, Vector512.Create(7)),
                Vector512.ShuffleNative(wyAll, Vector512.Create(11)),
                Vector512.ShuffleNative(wyAll, Vector512.Create(15)));

            // Reduce and transpose all four pixels together in two stages (matching ResizeKernel.Operators):
            // Stage 1 pairs lanes [0, 1] with [2, 3] to compute [p0 + p2 | p1 + p3] for pixels (0, 1) and (2, 3).
            // Stage 2 pairs the even and odd 128-bit lanes to place (p0 + p2) + (p1 + p3) for pixels 0..3 in lanes 0..3.
            Vector512<float> sum01 = Vector512_.Shuffle4x128(sum0.AsInt32(), sum1.AsInt32(), SimdUtils.Shuffle.MMShuffle1010).AsSingle()
                + Vector512_.Shuffle4x128(sum0.AsInt32(), sum1.AsInt32(), SimdUtils.Shuffle.MMShuffle3232).AsSingle();

            Vector512<float> sum23 = Vector512_.Shuffle4x128(sum2.AsInt32(), sum3.AsInt32(), SimdUtils.Shuffle.MMShuffle1010).AsSingle()
                + Vector512_.Shuffle4x128(sum2.AsInt32(), sum3.AsInt32(), SimdUtils.Shuffle.MMShuffle3232).AsSingle();

            return Vector512_.Shuffle4x128(sum01.AsInt32(), sum23.AsInt32(), SimdUtils.Shuffle.MMShuffle2020).AsSingle()
                + Vector512_.Shuffle4x128(sum01.AsInt32(), sum23.AsInt32(), SimdUtils.Shuffle.MMShuffle3131).AsSingle();
        }

        /// <summary>
        /// Computes the four horizontally weighted column products [p0 | p1 | p2 | p3] for one 4x4 pixel neighborhood.
        /// </summary>
        /// <param name="regionFloats">The first float of the pre-converted source region.</param>
        /// <param name="offset">The top-left tap float offset.</param>
        /// <param name="rowFloatStride">The float stride between adjacent source rows.</param>
        /// <param name="wx">The expanded horizontal weights [w0 w0 w0 w0 | w1 w1 w1 w1 | w2 w2 w2 w2 | w3 w3 w3 w3].</param>
        /// <param name="wy0">Broadcast vertical weight 0.</param>
        /// <param name="wy1">Broadcast vertical weight 1.</param>
        /// <param name="wy2">Broadcast vertical weight 2.</param>
        /// <param name="wy3">Broadcast vertical weight 3.</param>
        /// <returns>The four weighted RGBA column sums in 128-bit lanes 0..3.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector512<float> ConvolvePixel(
            ref float regionFloats,
            nuint offset,
            nuint rowFloatStride,
            Vector512<float> wx,
            Vector512<float> wy0,
            Vector512<float> wy1,
            Vector512<float> wy2,
            Vector512<float> wy3)
        {
            ref float row0 = ref Unsafe.Add(ref regionFloats, offset);
            ref float row1 = ref Unsafe.Add(ref row0, rowFloatStride);
            ref float row2 = ref Unsafe.Add(ref row1, rowFloatStride);
            ref float row3 = ref Unsafe.Add(ref row2, rowFloatStride);

            // Combine rows in pairwise order ((row0 * wy0 + row1 * wy1) + (row2 * wy2 + row3 * wy3))
            // across all four horizontal RGBA taps in one Vector512 register, then multiply by wx.
            Vector512<float> col01 = Vector512.MultiplyAddEstimate(
                Vector512.LoadUnsafe(ref row1),
                wy1,
                Vector512.LoadUnsafe(ref row0) * wy0);

            Vector512<float> col23 = Vector512.MultiplyAddEstimate(
                Vector512.LoadUnsafe(ref row3),
                wy3,
                Vector512.LoadUnsafe(ref row2) * wy2);

            return (col01 + col23) * wx;
        }
    }

    /// <summary>
    /// Convolves four 4x4 regions of RGBA <see cref="Vector4"/> pixels using 256-bit vectors.
    /// </summary>
    private readonly struct Vector256Convolve4x4Operator
    {
        /// <summary>
        /// Convolves four pixels and stores two <see cref="Vector256{T}"/> pairs to <paramref name="outputFloats"/>.
        /// </summary>
        /// <param name="regionFloats">The first float of the pre-converted source region.</param>
        /// <param name="rowFloatStride">The float stride between adjacent source rows.</param>
        /// <param name="offsets">Four top-left tap float offsets for pixels 0..3.</param>
        /// <param name="wx0">Horizontal weight 0 for pixels 0..3.</param>
        /// <param name="wx1">Horizontal weight 1 for pixels 0..3.</param>
        /// <param name="wx2">Horizontal weight 2 for pixels 0..3.</param>
        /// <param name="wx3">Horizontal weight 3 for pixels 0..3.</param>
        /// <param name="wy0">Vertical weight 0 for pixels 0..3.</param>
        /// <param name="wy1">Vertical weight 1 for pixels 0..3.</param>
        /// <param name="wy2">Vertical weight 2 for pixels 0..3.</param>
        /// <param name="wy3">Vertical weight 3 for pixels 0..3.</param>
        /// <param name="outputFloats">The destination output float reference.</param>
        /// <param name="outputOffset">The starting float offset in <paramref name="outputFloats"/>.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Apply4(
            ref float regionFloats,
            nuint rowFloatStride,
            Vector128<int> offsets,
            Vector128<float> wx0,
            Vector128<float> wx1,
            Vector128<float> wx2,
            Vector128<float> wx3,
            Vector128<float> wy0,
            Vector128<float> wy1,
            Vector128<float> wy2,
            Vector128<float> wy3,
            ref float outputFloats,
            nuint outputOffset)
        {
            Vector256<float> p0 = ConvolvePair(
                ref regionFloats,
                (nuint)(uint)offsets.GetElement(0),
                rowFloatStride,
                Vector256.Create(Vector128_.ShuffleNative(wx0, 0b_00_00_00_00), Vector128_.ShuffleNative(wx1, 0b_00_00_00_00)),
                Vector256.Create(Vector128_.ShuffleNative(wx2, 0b_00_00_00_00), Vector128_.ShuffleNative(wx3, 0b_00_00_00_00)),
                Vector256.Create(Vector128_.ShuffleNative(wy0, 0b_00_00_00_00), Vector128_.ShuffleNative(wy0, 0b_00_00_00_00)),
                Vector256.Create(Vector128_.ShuffleNative(wy1, 0b_00_00_00_00), Vector128_.ShuffleNative(wy1, 0b_00_00_00_00)),
                Vector256.Create(Vector128_.ShuffleNative(wy2, 0b_00_00_00_00), Vector128_.ShuffleNative(wy2, 0b_00_00_00_00)),
                Vector256.Create(Vector128_.ShuffleNative(wy3, 0b_00_00_00_00), Vector128_.ShuffleNative(wy3, 0b_00_00_00_00)));

            Vector256<float> p1 = ConvolvePair(
                ref regionFloats,
                (nuint)(uint)offsets.GetElement(1),
                rowFloatStride,
                Vector256.Create(Vector128_.ShuffleNative(wx0, 0b_01_01_01_01), Vector128_.ShuffleNative(wx1, 0b_01_01_01_01)),
                Vector256.Create(Vector128_.ShuffleNative(wx2, 0b_01_01_01_01), Vector128_.ShuffleNative(wx3, 0b_01_01_01_01)),
                Vector256.Create(Vector128_.ShuffleNative(wy0, 0b_01_01_01_01), Vector128_.ShuffleNative(wy0, 0b_01_01_01_01)),
                Vector256.Create(Vector128_.ShuffleNative(wy1, 0b_01_01_01_01), Vector128_.ShuffleNative(wy1, 0b_01_01_01_01)),
                Vector256.Create(Vector128_.ShuffleNative(wy2, 0b_01_01_01_01), Vector128_.ShuffleNative(wy2, 0b_01_01_01_01)),
                Vector256.Create(Vector128_.ShuffleNative(wy3, 0b_01_01_01_01), Vector128_.ShuffleNative(wy3, 0b_01_01_01_01)));

            Vector256<float> p2 = ConvolvePair(
                ref regionFloats,
                (nuint)(uint)offsets.GetElement(2),
                rowFloatStride,
                Vector256.Create(Vector128_.ShuffleNative(wx0, 0b_10_10_10_10), Vector128_.ShuffleNative(wx1, 0b_10_10_10_10)),
                Vector256.Create(Vector128_.ShuffleNative(wx2, 0b_10_10_10_10), Vector128_.ShuffleNative(wx3, 0b_10_10_10_10)),
                Vector256.Create(Vector128_.ShuffleNative(wy0, 0b_10_10_10_10), Vector128_.ShuffleNative(wy0, 0b_10_10_10_10)),
                Vector256.Create(Vector128_.ShuffleNative(wy1, 0b_10_10_10_10), Vector128_.ShuffleNative(wy1, 0b_10_10_10_10)),
                Vector256.Create(Vector128_.ShuffleNative(wy2, 0b_10_10_10_10), Vector128_.ShuffleNative(wy2, 0b_10_10_10_10)),
                Vector256.Create(Vector128_.ShuffleNative(wy3, 0b_10_10_10_10), Vector128_.ShuffleNative(wy3, 0b_10_10_10_10)));

            Vector256<float> p3 = ConvolvePair(
                ref regionFloats,
                (nuint)(uint)offsets.GetElement(3),
                rowFloatStride,
                Vector256.Create(Vector128_.ShuffleNative(wx0, 0b_11_11_11_11), Vector128_.ShuffleNative(wx1, 0b_11_11_11_11)),
                Vector256.Create(Vector128_.ShuffleNative(wx2, 0b_11_11_11_11), Vector128_.ShuffleNative(wx3, 0b_11_11_11_11)),
                Vector256.Create(Vector128_.ShuffleNative(wy0, 0b_11_11_11_11), Vector128_.ShuffleNative(wy0, 0b_11_11_11_11)),
                Vector256.Create(Vector128_.ShuffleNative(wy1, 0b_11_11_11_11), Vector128_.ShuffleNative(wy1, 0b_11_11_11_11)),
                Vector256.Create(Vector128_.ShuffleNative(wy2, 0b_11_11_11_11), Vector128_.ShuffleNative(wy2, 0b_11_11_11_11)),
                Vector256.Create(Vector128_.ShuffleNative(wy3, 0b_11_11_11_11), Vector128_.ShuffleNative(wy3, 0b_11_11_11_11)));

            Vector256.Create(p0.GetLower() + p0.GetUpper(), p1.GetLower() + p1.GetUpper()).StoreUnsafe(ref outputFloats, outputOffset);
            Vector256.Create(p2.GetLower() + p2.GetUpper(), p3.GetLower() + p3.GetUpper()).StoreUnsafe(ref outputFloats, outputOffset + 8);
        }

        /// <summary>
        /// Computes [p0 + p2 | p1 + p3] for one 4x4 pixel neighborhood using 256-bit vectors.
        /// </summary>
        /// <param name="regionFloats">The first float of the pre-converted source region.</param>
        /// <param name="offset">The top-left tap float offset.</param>
        /// <param name="rowFloatStride">The float stride between adjacent source rows.</param>
        /// <param name="wxLo">Broadcast horizontal weights [w0 | w1].</param>
        /// <param name="wxHi">Broadcast horizontal weights [w2 | w3].</param>
        /// <param name="wy0">Broadcast vertical weight 0.</param>
        /// <param name="wy1">Broadcast vertical weight 1.</param>
        /// <param name="wy2">Broadcast vertical weight 2.</param>
        /// <param name="wy3">Broadcast vertical weight 3.</param>
        /// <returns>The pair of partial horizontal sums [p0 + p2 | p1 + p3].</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector256<float> ConvolvePair(
            ref float regionFloats,
            nuint offset,
            nuint rowFloatStride,
            Vector256<float> wxLo,
            Vector256<float> wxHi,
            Vector256<float> wy0,
            Vector256<float> wy1,
            Vector256<float> wy2,
            Vector256<float> wy3)
        {
            ref float row0 = ref Unsafe.Add(ref regionFloats, offset);
            ref float row1 = ref Unsafe.Add(ref row0, rowFloatStride);
            ref float row2 = ref Unsafe.Add(ref row1, rowFloatStride);
            ref float row3 = ref Unsafe.Add(ref row2, rowFloatStride);

            Vector256<float> lo01 = Vector256.MultiplyAddEstimate(
                Vector256.LoadUnsafe(ref row1),
                wy1,
                Vector256.LoadUnsafe(ref row0) * wy0);

            Vector256<float> lo23 = Vector256.MultiplyAddEstimate(
                Vector256.LoadUnsafe(ref row3),
                wy3,
                Vector256.LoadUnsafe(ref row2) * wy2);

            Vector256<float> hi01 = Vector256.MultiplyAddEstimate(
                Vector256.LoadUnsafe(ref row1, 8),
                wy1,
                Vector256.LoadUnsafe(ref row0, 8) * wy0);

            Vector256<float> hi23 = Vector256.MultiplyAddEstimate(
                Vector256.LoadUnsafe(ref row3, 8),
                wy3,
                Vector256.LoadUnsafe(ref row2, 8) * wy2);

            return ((lo01 + lo23) * wxLo) + ((hi01 + hi23) * wxHi);
        }
    }

    /// <summary>
    /// Convolves four 4x4 regions of RGBA <see cref="Vector4"/> pixels using 128-bit vectors.
    /// </summary>
    private readonly struct Vector128Convolve4x4Operator
    {
        /// <summary>
        /// Convolves four pixels and stores four <see cref="Vector128{T}"/> results to <paramref name="outputFloats"/>.
        /// </summary>
        /// <param name="regionFloats">The first float of the pre-converted source region.</param>
        /// <param name="rowFloatStride">The float stride between adjacent source rows.</param>
        /// <param name="offsets">Four top-left tap float offsets for pixels 0..3.</param>
        /// <param name="wx0">Horizontal weight 0 for pixels 0..3.</param>
        /// <param name="wx1">Horizontal weight 1 for pixels 0..3.</param>
        /// <param name="wx2">Horizontal weight 2 for pixels 0..3.</param>
        /// <param name="wx3">Horizontal weight 3 for pixels 0..3.</param>
        /// <param name="wy0">Vertical weight 0 for pixels 0..3.</param>
        /// <param name="wy1">Vertical weight 1 for pixels 0..3.</param>
        /// <param name="wy2">Vertical weight 2 for pixels 0..3.</param>
        /// <param name="wy3">Vertical weight 3 for pixels 0..3.</param>
        /// <param name="outputFloats">The destination output float reference.</param>
        /// <param name="outputOffset">The starting float offset in <paramref name="outputFloats"/>.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Apply4(
            ref float regionFloats,
            nuint rowFloatStride,
            Vector128<int> offsets,
            Vector128<float> wx0,
            Vector128<float> wx1,
            Vector128<float> wx2,
            Vector128<float> wx3,
            Vector128<float> wy0,
            Vector128<float> wy1,
            Vector128<float> wy2,
            Vector128<float> wy3,
            ref float outputFloats,
            nuint outputOffset)
        {
            ConvolvePixel(
                ref regionFloats,
                (nuint)(uint)offsets.GetElement(0),
                rowFloatStride,
                Vector128_.ShuffleNative(wx0, 0b_00_00_00_00),
                Vector128_.ShuffleNative(wx1, 0b_00_00_00_00),
                Vector128_.ShuffleNative(wx2, 0b_00_00_00_00),
                Vector128_.ShuffleNative(wx3, 0b_00_00_00_00),
                Vector128_.ShuffleNative(wy0, 0b_00_00_00_00),
                Vector128_.ShuffleNative(wy1, 0b_00_00_00_00),
                Vector128_.ShuffleNative(wy2, 0b_00_00_00_00),
                Vector128_.ShuffleNative(wy3, 0b_00_00_00_00)).StoreUnsafe(ref outputFloats, outputOffset);

            ConvolvePixel(
                ref regionFloats,
                (nuint)(uint)offsets.GetElement(1),
                rowFloatStride,
                Vector128_.ShuffleNative(wx0, 0b_01_01_01_01),
                Vector128_.ShuffleNative(wx1, 0b_01_01_01_01),
                Vector128_.ShuffleNative(wx2, 0b_01_01_01_01),
                Vector128_.ShuffleNative(wx3, 0b_01_01_01_01),
                Vector128_.ShuffleNative(wy0, 0b_01_01_01_01),
                Vector128_.ShuffleNative(wy1, 0b_01_01_01_01),
                Vector128_.ShuffleNative(wy2, 0b_01_01_01_01),
                Vector128_.ShuffleNative(wy3, 0b_01_01_01_01)).StoreUnsafe(ref outputFloats, outputOffset + 4);

            ConvolvePixel(
                ref regionFloats,
                (nuint)(uint)offsets.GetElement(2),
                rowFloatStride,
                Vector128_.ShuffleNative(wx0, 0b_10_10_10_10),
                Vector128_.ShuffleNative(wx1, 0b_10_10_10_10),
                Vector128_.ShuffleNative(wx2, 0b_10_10_10_10),
                Vector128_.ShuffleNative(wx3, 0b_10_10_10_10),
                Vector128_.ShuffleNative(wy0, 0b_10_10_10_10),
                Vector128_.ShuffleNative(wy1, 0b_10_10_10_10),
                Vector128_.ShuffleNative(wy2, 0b_10_10_10_10),
                Vector128_.ShuffleNative(wy3, 0b_10_10_10_10)).StoreUnsafe(ref outputFloats, outputOffset + 8);

            ConvolvePixel(
                ref regionFloats,
                (nuint)(uint)offsets.GetElement(3),
                rowFloatStride,
                Vector128_.ShuffleNative(wx0, 0b_11_11_11_11),
                Vector128_.ShuffleNative(wx1, 0b_11_11_11_11),
                Vector128_.ShuffleNative(wx2, 0b_11_11_11_11),
                Vector128_.ShuffleNative(wx3, 0b_11_11_11_11),
                Vector128_.ShuffleNative(wy0, 0b_11_11_11_11),
                Vector128_.ShuffleNative(wy1, 0b_11_11_11_11),
                Vector128_.ShuffleNative(wy2, 0b_11_11_11_11),
                Vector128_.ShuffleNative(wy3, 0b_11_11_11_11)).StoreUnsafe(ref outputFloats, outputOffset + 12);
        }

        /// <summary>
        /// Convolves one 4x4 pixel neighborhood in the same pairwise order as the wider operators.
        /// </summary>
        /// <param name="regionFloats">The first float of the pre-converted source region.</param>
        /// <param name="offset">The top-left tap float offset.</param>
        /// <param name="rowFloatStride">The float stride between adjacent source rows.</param>
        /// <param name="wx0">Broadcast horizontal weight 0.</param>
        /// <param name="wx1">Broadcast horizontal weight 1.</param>
        /// <param name="wx2">Broadcast horizontal weight 2.</param>
        /// <param name="wx3">Broadcast horizontal weight 3.</param>
        /// <param name="wy0">Broadcast vertical weight 0.</param>
        /// <param name="wy1">Broadcast vertical weight 1.</param>
        /// <param name="wy2">Broadcast vertical weight 2.</param>
        /// <param name="wy3">Broadcast vertical weight 3.</param>
        /// <returns>The weighted associated RGBA pixel.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector128<float> ConvolvePixel(
            ref float regionFloats,
            nuint offset,
            nuint rowFloatStride,
            Vector128<float> wx0,
            Vector128<float> wx1,
            Vector128<float> wx2,
            Vector128<float> wx3,
            Vector128<float> wy0,
            Vector128<float> wy1,
            Vector128<float> wy2,
            Vector128<float> wy3)
        {
            ref float row0 = ref Unsafe.Add(ref regionFloats, offset);
            ref float row1 = ref Unsafe.Add(ref row0, rowFloatStride);
            ref float row2 = ref Unsafe.Add(ref row1, rowFloatStride);
            ref float row3 = ref Unsafe.Add(ref row2, rowFloatStride);

            Vector128<float> p0 = CombineColumn(ref row0, ref row1, ref row2, ref row3, 0, wy0, wy1, wy2, wy3) * wx0;
            Vector128<float> p1 = CombineColumn(ref row0, ref row1, ref row2, ref row3, 4, wy0, wy1, wy2, wy3) * wx1;
            Vector128<float> p2 = CombineColumn(ref row0, ref row1, ref row2, ref row3, 8, wy0, wy1, wy2, wy3) * wx2;
            Vector128<float> p3 = CombineColumn(ref row0, ref row1, ref row2, ref row3, 12, wy0, wy1, wy2, wy3) * wx3;

            return (p0 + p2) + (p1 + p3);
        }

        /// <summary>
        /// Combines one vertical column of four RGBA pixels in pairwise order.
        /// </summary>
        /// <param name="row0">Row 0 base float.</param>
        /// <param name="row1">Row 1 base float.</param>
        /// <param name="row2">Row 2 base float.</param>
        /// <param name="row3">Row 3 base float.</param>
        /// <param name="columnFloatOffset">The column offset in floats (0, 4, 8, or 12).</param>
        /// <param name="wy0">Broadcast weight for row 0.</param>
        /// <param name="wy1">Broadcast weight for row 1.</param>
        /// <param name="wy2">Broadcast weight for row 2.</param>
        /// <param name="wy3">Broadcast weight for row 3.</param>
        /// <returns>The combined RGBA pixel for this column.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector128<float> CombineColumn(
            ref float row0,
            ref float row1,
            ref float row2,
            ref float row3,
            nuint columnFloatOffset,
            Vector128<float> wy0,
            Vector128<float> wy1,
            Vector128<float> wy2,
            Vector128<float> wy3)
        {
            Vector128<float> pair01 = Vector128.MultiplyAddEstimate(
                Vector128.LoadUnsafe(ref row1, columnFloatOffset),
                wy1,
                Vector128.LoadUnsafe(ref row0, columnFloatOffset) * wy0);

            Vector128<float> pair23 = Vector128.MultiplyAddEstimate(
                Vector128.LoadUnsafe(ref row3, columnFloatOffset),
                wy3,
                Vector128.LoadUnsafe(ref row2, columnFloatOffset) * wy2);

            return pair01 + pair23;
        }
    }

    /// <summary>
    /// Convolves four 2x2 regions of RGBA <see cref="Vector4"/> pixels using 256-bit vectors.
    /// </summary>
    private readonly struct Vector256Convolve2x2Operator
    {
        /// <summary>
        /// Convolves four pixels and stores two <see cref="Vector256{T}"/> pairs to <paramref name="outputFloats"/>.
        /// </summary>
        /// <param name="regionFloats">The first float of the pre-converted source region.</param>
        /// <param name="rowFloatStride">The float stride between adjacent source rows.</param>
        /// <param name="offsets">Four top-left tap float offsets for pixels 0..3.</param>
        /// <param name="wx0">Horizontal weight 0 for pixels 0..3.</param>
        /// <param name="wx1">Horizontal weight 1 for pixels 0..3.</param>
        /// <param name="wy0">Vertical weight 0 for pixels 0..3.</param>
        /// <param name="wy1">Vertical weight 1 for pixels 0..3.</param>
        /// <param name="outputFloats">The destination output float reference.</param>
        /// <param name="outputOffset">The starting float offset in <paramref name="outputFloats"/>.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Apply4(
            ref float regionFloats,
            nuint rowFloatStride,
            Vector128<int> offsets,
            Vector128<float> wx0,
            Vector128<float> wx1,
            Vector128<float> wy0,
            Vector128<float> wy1,
            ref float outputFloats,
            nuint outputOffset)
        {
            Vector128<float> p0 = ConvolvePixel(
                ref regionFloats,
                (nuint)(uint)offsets.GetElement(0),
                rowFloatStride,
                Vector256.Create(Vector128_.ShuffleNative(wx0, 0b_00_00_00_00), Vector128_.ShuffleNative(wx1, 0b_00_00_00_00)),
                Vector256.Create(Vector128_.ShuffleNative(wy0, 0b_00_00_00_00), Vector128_.ShuffleNative(wy0, 0b_00_00_00_00)),
                Vector256.Create(Vector128_.ShuffleNative(wy1, 0b_00_00_00_00), Vector128_.ShuffleNative(wy1, 0b_00_00_00_00)));

            Vector128<float> p1 = ConvolvePixel(
                ref regionFloats,
                (nuint)(uint)offsets.GetElement(1),
                rowFloatStride,
                Vector256.Create(Vector128_.ShuffleNative(wx0, 0b_01_01_01_01), Vector128_.ShuffleNative(wx1, 0b_01_01_01_01)),
                Vector256.Create(Vector128_.ShuffleNative(wy0, 0b_01_01_01_01), Vector128_.ShuffleNative(wy0, 0b_01_01_01_01)),
                Vector256.Create(Vector128_.ShuffleNative(wy1, 0b_01_01_01_01), Vector128_.ShuffleNative(wy1, 0b_01_01_01_01)));

            Vector128<float> p2 = ConvolvePixel(
                ref regionFloats,
                (nuint)(uint)offsets.GetElement(2),
                rowFloatStride,
                Vector256.Create(Vector128_.ShuffleNative(wx0, 0b_10_10_10_10), Vector128_.ShuffleNative(wx1, 0b_10_10_10_10)),
                Vector256.Create(Vector128_.ShuffleNative(wy0, 0b_10_10_10_10), Vector128_.ShuffleNative(wy0, 0b_10_10_10_10)),
                Vector256.Create(Vector128_.ShuffleNative(wy1, 0b_10_10_10_10), Vector128_.ShuffleNative(wy1, 0b_10_10_10_10)));

            Vector128<float> p3 = ConvolvePixel(
                ref regionFloats,
                (nuint)(uint)offsets.GetElement(3),
                rowFloatStride,
                Vector256.Create(Vector128_.ShuffleNative(wx0, 0b_11_11_11_11), Vector128_.ShuffleNative(wx1, 0b_11_11_11_11)),
                Vector256.Create(Vector128_.ShuffleNative(wy0, 0b_11_11_11_11), Vector128_.ShuffleNative(wy0, 0b_11_11_11_11)),
                Vector256.Create(Vector128_.ShuffleNative(wy1, 0b_11_11_11_11), Vector128_.ShuffleNative(wy1, 0b_11_11_11_11)));

            Vector256.Create(p0, p1).StoreUnsafe(ref outputFloats, outputOffset);
            Vector256.Create(p2, p3).StoreUnsafe(ref outputFloats, outputOffset + 8);
        }

        /// <summary>
        /// Convolves one 2x2 pixel neighborhood where each row of two RGBA pixels fills one <see cref="Vector256{T}"/>.
        /// </summary>
        /// <param name="regionFloats">The first float of the pre-converted source region.</param>
        /// <param name="offset">The top-left tap float offset.</param>
        /// <param name="rowFloatStride">The float stride between adjacent source rows.</param>
        /// <param name="wx">Broadcast horizontal weights [w0 | w1].</param>
        /// <param name="wy0">Broadcast vertical weight 0.</param>
        /// <param name="wy1">Broadcast vertical weight 1.</param>
        /// <returns>The weighted associated RGBA pixel.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector128<float> ConvolvePixel(
            ref float regionFloats,
            nuint offset,
            nuint rowFloatStride,
            Vector256<float> wx,
            Vector256<float> wy0,
            Vector256<float> wy1)
        {
            ref float row0 = ref Unsafe.Add(ref regionFloats, offset);
            ref float row1 = ref Unsafe.Add(ref row0, rowFloatStride);

            Vector256<float> col = Vector256.MultiplyAddEstimate(
                Vector256.LoadUnsafe(ref row1),
                wy1,
                Vector256.LoadUnsafe(ref row0) * wy0);

            Vector256<float> weighted = col * wx;
            return weighted.GetLower() + weighted.GetUpper();
        }
    }

    /// <summary>
    /// Convolves four 2x2 regions of RGBA <see cref="Vector4"/> pixels using 128-bit vectors.
    /// </summary>
    private readonly struct Vector128Convolve2x2Operator
    {
        /// <summary>
        /// Convolves four pixels and stores four <see cref="Vector128{T}"/> results to <paramref name="outputFloats"/>.
        /// </summary>
        /// <param name="regionFloats">The first float of the pre-converted source region.</param>
        /// <param name="rowFloatStride">The float stride between adjacent source rows.</param>
        /// <param name="offsets">Four top-left tap float offsets for pixels 0..3.</param>
        /// <param name="wx0">Horizontal weight 0 for pixels 0..3.</param>
        /// <param name="wx1">Horizontal weight 1 for pixels 0..3.</param>
        /// <param name="wy0">Vertical weight 0 for pixels 0..3.</param>
        /// <param name="wy1">Vertical weight 1 for pixels 0..3.</param>
        /// <param name="outputFloats">The destination output float reference.</param>
        /// <param name="outputOffset">The starting float offset in <paramref name="outputFloats"/>.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Apply4(
            ref float regionFloats,
            nuint rowFloatStride,
            Vector128<int> offsets,
            Vector128<float> wx0,
            Vector128<float> wx1,
            Vector128<float> wy0,
            Vector128<float> wy1,
            ref float outputFloats,
            nuint outputOffset)
        {
            ConvolvePixel(
                ref regionFloats,
                (nuint)(uint)offsets.GetElement(0),
                rowFloatStride,
                Vector128_.ShuffleNative(wx0, 0b_00_00_00_00),
                Vector128_.ShuffleNative(wx1, 0b_00_00_00_00),
                Vector128_.ShuffleNative(wy0, 0b_00_00_00_00),
                Vector128_.ShuffleNative(wy1, 0b_00_00_00_00)).StoreUnsafe(ref outputFloats, outputOffset);

            ConvolvePixel(
                ref regionFloats,
                (nuint)(uint)offsets.GetElement(1),
                rowFloatStride,
                Vector128_.ShuffleNative(wx0, 0b_01_01_01_01),
                Vector128_.ShuffleNative(wx1, 0b_01_01_01_01),
                Vector128_.ShuffleNative(wy0, 0b_01_01_01_01),
                Vector128_.ShuffleNative(wy1, 0b_01_01_01_01)).StoreUnsafe(ref outputFloats, outputOffset + 4);

            ConvolvePixel(
                ref regionFloats,
                (nuint)(uint)offsets.GetElement(2),
                rowFloatStride,
                Vector128_.ShuffleNative(wx0, 0b_10_10_10_10),
                Vector128_.ShuffleNative(wx1, 0b_10_10_10_10),
                Vector128_.ShuffleNative(wy0, 0b_10_10_10_10),
                Vector128_.ShuffleNative(wy1, 0b_10_10_10_10)).StoreUnsafe(ref outputFloats, outputOffset + 8);

            ConvolvePixel(
                ref regionFloats,
                (nuint)(uint)offsets.GetElement(3),
                rowFloatStride,
                Vector128_.ShuffleNative(wx0, 0b_11_11_11_11),
                Vector128_.ShuffleNative(wx1, 0b_11_11_11_11),
                Vector128_.ShuffleNative(wy0, 0b_11_11_11_11),
                Vector128_.ShuffleNative(wy1, 0b_11_11_11_11)).StoreUnsafe(ref outputFloats, outputOffset + 12);
        }

        /// <summary>
        /// Convolves one 2x2 pixel neighborhood in the same order as <see cref="Vector256Convolve2x2Operator"/>.
        /// </summary>
        /// <param name="regionFloats">The first float of the pre-converted source region.</param>
        /// <param name="offset">The top-left tap float offset.</param>
        /// <param name="rowFloatStride">The float stride between adjacent source rows.</param>
        /// <param name="wx0">Broadcast horizontal weight 0.</param>
        /// <param name="wx1">Broadcast horizontal weight 1.</param>
        /// <param name="wy0">Broadcast vertical weight 0.</param>
        /// <param name="wy1">Broadcast vertical weight 1.</param>
        /// <returns>The weighted associated RGBA pixel.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector128<float> ConvolvePixel(
            ref float regionFloats,
            nuint offset,
            nuint rowFloatStride,
            Vector128<float> wx0,
            Vector128<float> wx1,
            Vector128<float> wy0,
            Vector128<float> wy1)
        {
            ref float row0 = ref Unsafe.Add(ref regionFloats, offset);
            ref float row1 = ref Unsafe.Add(ref row0, rowFloatStride);

            Vector128<float> p0 = Vector128.MultiplyAddEstimate(
                Vector128.LoadUnsafe(ref row1),
                wy1,
                Vector128.LoadUnsafe(ref row0) * wy0) * wx0;

            Vector128<float> p1 = Vector128.MultiplyAddEstimate(
                Vector128.LoadUnsafe(ref row1, 4),
                wy1,
                Vector128.LoadUnsafe(ref row0, 4) * wy0) * wx1;

            return p0 + p1;
        }
    }
}
