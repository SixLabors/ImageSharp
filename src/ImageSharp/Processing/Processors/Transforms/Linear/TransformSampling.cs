// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

/// <summary>
/// Applies the resampling filter to affine and projective transforms.
/// </summary>
/// <remarks>
/// The sampling methods return one color in associated RGBA. Associated RGBA stores RGB multiplied by alpha.
/// </remarks>
internal static partial class TransformSampling
{
    /// <summary>
    /// Maximum number of <see cref="Vector4"/> pixels reserved for pre-converted strip source storage (128 KB).
    /// </summary>
    public const int MaximumRegionBufferLength = 8192;

    /// <summary>
    /// Resamples a downscale with the same sample centers and filter weights as Resize.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <typeparam name="TResampler">The resampler type.</typeparam>
    /// <typeparam name="TWeights">The weight operator.</typeparam>
    /// <param name="configuration">The processing configuration.</param>
    /// <param name="source">The source pixels.</param>
    /// <param name="bounds">The source rectangle to sample.</param>
    /// <param name="destination">The destination pixels.</param>
    /// <param name="matrix">The matrix that maps source edges to destination edges.</param>
    /// <param name="sampler">The resampler.</param>
    /// <returns>True if the sample centers match a resize grid and this method applies the transform.</returns>
    public static bool TrySampleResizeGrid<TPixel, TResampler, TWeights>(
        Configuration configuration,
        Buffer2D<TPixel> source,
        Rectangle bounds,
        Buffer2D<TPixel> destination,
        Matrix3x2 matrix,
        in TResampler sampler)
        where TPixel : unmanaged, IPixel<TPixel>
        where TResampler : struct, IResampler
        where TWeights : struct, IWeightOperator<TResampler>
    {
        // On a resize grid, all pixels in a column share one horizontal kernel.
        // All pixels in a row share one vertical kernel.
        if (!TransformUtilities.IsPositiveAxisAlignedDownscale(matrix)
            || !TransformUtilities.TryGetResizeGrid(matrix, bounds, out Rectangle target))
        {
            return false;
        }

        Rectangle interest = Rectangle.Intersect(target, destination.Bounds);
        if (interest.Width <= 0 || interest.Height <= 0)
        {
            return true;
        }

        if (interest != target || !TryApplyCachedKernels<TPixel, TResampler, TWeights>(configuration, source, bounds, destination, target, in sampler))
        {
            // Clipping limits the write area. Both clipping and a cache miss keep
            // the same sample centers and tap bounds as the full resize grid.
            FilteredTransformOperation<TPixel, TResampler, TWeights> operation = new(
                configuration,
                source,
                bounds,
                destination,
                in sampler,
                default,
                interest,
                target);

            ParallelRowIterator.IterateRowIntervals<FilteredTransformOperation<TPixel, TResampler, TWeights>, Vector4>(
                configuration,
                interest,
                in operation);
        }

        return true;
    }

    /// <summary>
    /// Uses cached resize kernels when the allocator can hold all working buffers.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <typeparam name="TResampler">The resampler type.</typeparam>
    /// <typeparam name="TWeights">The weight operator.</typeparam>
    /// <param name="configuration">The processing configuration.</param>
    /// <param name="source">The source pixels.</param>
    /// <param name="bounds">The source rectangle.</param>
    /// <param name="destination">The destination pixels.</param>
    /// <param name="target">The destination rectangle.</param>
    /// <param name="sampler">The resampler.</param>
    /// <returns>True if the worker resampled the destination.</returns>
    private static bool TryApplyCachedKernels<TPixel, TResampler, TWeights>(
        Configuration configuration,
        Buffer2D<TPixel> source,
        Rectangle bounds,
        Buffer2D<TPixel> destination,
        Rectangle target,
        in TResampler sampler)
        where TPixel : unmanaged, IPixel<TPixel>
        where TResampler : struct, IResampler
        where TWeights : struct, IWeightOperator<TResampler>
    {
        MemoryAllocator allocator = configuration.MemoryAllocator;

        // The horizontal SIMD operators load four pixels at a time. Align their
        // kernel starts. The vertical pass uses the original start of each kernel.
        using ResizeKernelMap? horizontal = ResizeKernelMap.TryCalculate<TResampler, TWeights>(in sampler, target.Width, bounds.Width, allocator, true);
        if (horizontal is null)
        {
            return false;
        }

        using ResizeKernelMap? vertical = ResizeKernelMap.TryCalculate<TResampler, TWeights>(in sampler, target.Height, bounds.Height, allocator, false);

        return vertical is not null && ResizeWorker<TPixel>.Resample(
            configuration,
            source.GetRegion(bounds),
            destination,
            horizontal,
            vertical,
            target,
            target.Location,
            false,
            true,
            true);
    }

    /// <summary>
    /// Gets the filter scale in each source axis.
    /// </summary>
    /// <param name="horizontalStep">Change in source position per destination column.</param>
    /// <param name="verticalStep">Change in source position per destination row.</param>
    /// <returns>The width of the filter on each source axis relative to its normal width.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static Vector2 GetSamplingScale(Vector2 horizontalStep, Vector2 verticalStep) =>

        // Each component is the maximum change on its source axis for a one-pixel step in the destination plane.
        // The minimum scale is one, which preserves the filter width on an axis that grows.
        Vector2.Max(
            Vector2.One,
            Vector2.SquareRoot((horizontalStep * horizontalStep) + (verticalStep * verticalStep)));

    /// <summary>
    /// Gets the number of output pixels that fit in the worker buffer with the filter weights.
    /// </summary>
    /// <param name="configuration">The processing configuration.</param>
    /// <param name="width">The number of destination pixels in a row.</param>
    /// <param name="weightBufferLength">The number of Vector4 elements reserved for weights.</param>
    /// <returns>The maximum number of pixels to process in one block.</returns>
    public static int GetOutputBlockLength(Configuration configuration, int width, int weightBufferLength)
    {
        int bufferLength = GetWorkingBufferLength(configuration);

        // A worker needs enough storage for one output pixel.
        // The allocator checks whether this minimum fits in one allocation.
        return Math.Min(width, Math.Max(1, bufferLength - weightBufferLength));
    }

    /// <summary>
    /// Gets the worker buffer size hint limited to a single allocation, in Vector4 elements.
    /// </summary>
    /// <param name="configuration">The processing configuration.</param>
    /// <returns>The worker buffer size before the operation reserves room for pixels and weights.</returns>
    public static int GetWorkingBufferLength(Configuration configuration)
    {
        MemoryAllocator allocator = configuration.MemoryAllocator;
        int capacity = Math.Min(allocator.GetBufferCapacityInBytes(), allocator.SingleBufferAllocationLimitBytes);
        return Math.Min(configuration.WorkingBufferSizeHintInBytes, capacity) / Unsafe.SizeOf<Vector4>();
    }

    /// <summary>
    /// Gets the number of vectors that can store the horizontal and vertical weights.
    /// </summary>
    /// <param name="taps">The maximum total number of taps.</param>
    /// <returns>The number of vectors to reserve.</returns>
    private static int GetWeightBufferLength(int taps) => (int)(((long)taps + 3) / 4);

    /// <summary>
    /// Samples one pixel from a pre-converted <see cref="Vector4"/> source region.
    /// </summary>
    /// <typeparam name="TResampler">The resampler type.</typeparam>
    /// <typeparam name="TWeights">The weight operator.</typeparam>
    /// <param name="region">The pre-converted associated RGBA source region.</param>
    /// <param name="regionBounds">The source rectangle covered by <paramref name="region"/>.</param>
    /// <param name="bounds">The full source rectangle.</param>
    /// <param name="sampler">The resampler.</param>
    /// <param name="edgeX">The source horizontal coordinate measured from the image edge.</param>
    /// <param name="edgeY">The source vertical coordinate measured from the image edge.</param>
    /// <param name="filter">The filter scale and radius for this position.</param>
    /// <param name="weights">Worker scratch space for weights.</param>
    /// <returns>The sampled color in associated RGBA.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 SampleRegion<TResampler, TWeights>(
        ReadOnlySpan<Vector4> region,
        Rectangle regionBounds,
        Rectangle bounds,
        in TResampler sampler,
        double edgeX,
        double edgeY,
        in SamplingFilter filter,
        Span<float> weights)
        where TResampler : struct, IResampler
        where TWeights : struct, IWeightOperator<TResampler>
        => TryGetKernels(bounds, edgeX, edgeY, in filter, out ResamplingKernel horizontal, out ResamplingKernel vertical)
            ? ConvolveRegion<TResampler, TWeights>(
                region,
                regionBounds,
                in sampler,
                horizontal,
                vertical,
                filter.Scale.X,
                filter.Scale.Y,
                filter.Downsampling,
                weights)
            : Vector4.Zero;

    /// <summary>
    /// Samples the source directly when the pre-converted strip buffer cannot hold the source region.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <typeparam name="TResampler">The resampler type.</typeparam>
    /// <typeparam name="TWeights">The weight operator.</typeparam>
    /// <param name="source">The source pixel buffer.</param>
    /// <param name="isContiguous">Whether <paramref name="sourceSpan"/> holds the full contiguous source buffer.</param>
    /// <param name="sourceSpan">The contiguous source buffer span, or empty when segmented.</param>
    /// <param name="sourceStride">The source row stride in pixels.</param>
    /// <param name="bounds">The source rectangle.</param>
    /// <param name="sampler">The resampler.</param>
    /// <param name="edgeX">The source horizontal coordinate measured from the image edge.</param>
    /// <param name="edgeY">The source vertical coordinate measured from the image edge.</param>
    /// <param name="filter">The filter scale and radius for this position.</param>
    /// <param name="weights">Worker scratch space for filter weights.</param>
    /// <returns>The sampled color in associated RGBA.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 SampleDirect<TPixel, TResampler, TWeights>(
        Buffer2D<TPixel> source,
        bool isContiguous,
        ReadOnlySpan<TPixel> sourceSpan,
        int sourceStride,
        Rectangle bounds,
        in TResampler sampler,
        double edgeX,
        double edgeY,
        in SamplingFilter filter,
        Span<float> weights)
        where TPixel : unmanaged, IPixel<TPixel>
        where TResampler : struct, IResampler
        where TWeights : struct, IWeightOperator<TResampler>
        => TryGetKernels(bounds, edgeX, edgeY, in filter, out ResamplingKernel horizontal, out ResamplingKernel vertical)
            ? ConvolveDirect<TPixel, TResampler, TWeights>(
                source,
                isContiguous,
                sourceSpan,
                sourceStride,
                Point.Empty,
                in sampler,
                horizontal,
                vertical,
                filter.Scale.X,
                filter.Scale.Y,
                filter.Downsampling,
                weights)
            : Vector4.Zero;

    /// <summary>
    /// Gets the two filter kernels clipped to the source rectangle at this point.
    /// </summary>
    /// <param name="bounds">The source rectangle.</param>
    /// <param name="edgeX">The source horizontal coordinate measured from the image edge.</param>
    /// <param name="edgeY">The source vertical coordinate measured from the image edge.</param>
    /// <param name="filter">The filter scale and radius for this position.</param>
    /// <param name="horizontalKernel">The kernel for source columns.</param>
    /// <param name="verticalKernel">The kernel for source rows.</param>
    /// <returns>True if the filter can sample the source at this point.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryGetKernels(
        Rectangle bounds,
        double edgeX,
        double edgeY,
        in SamplingFilter filter,
        out ResamplingKernel horizontalKernel,
        out ResamplingKernel verticalKernel)
    {
        horizontalKernel = default;
        verticalKernel = default;
        bool normalize = filter.Downsampling;
        if (normalize)
        {
            // If the mapped center lies outside the source rectangle, the output is transparent.
            // Test edge coordinates directly in double precision so near-boundary samples match nearest neighbor.
            if (!(edgeX >= bounds.Left && edgeX < bounds.Right
                && edgeY >= bounds.Top && edgeY < bounds.Bottom))
            {
                return false;
            }
        }

        // Convert to float pixel-center coordinates after the double boundary check.
        // Filter kernels evaluate sampler.GetValue(float) in single precision.
        float centerX = (float)(edgeX - 0.5D);
        float centerY = (float)(edgeY - 0.5D);
        int lastX = bounds.Right - 1;
        int lastY = bounds.Bottom - 1;

        // If an unscaled window touches only the endpoint of a source axis, the output is transparent.
        if (!normalize
            && (!HasMultipleSamples(centerX, filter.RoundedRadius.X, bounds.Left, lastX)
                || !HasMultipleSamples(centerY, filter.RoundedRadius.Y, bounds.Top, lastY)))
        {
            return false;
        }

        Vector2 radius = filter.Radius;
        horizontalKernel = new(centerX, radius.X, bounds.Left, lastX);
        verticalKernel = new(centerY, radius.Y, bounds.Top, lastY);
        return true;
    }

    /// <summary>
    /// Evaluates filter weights and convolves a kernel from a pre-converted <see cref="Vector4"/> region.
    /// </summary>
    /// <typeparam name="TResampler">The resampler type.</typeparam>
    /// <typeparam name="TWeights">The weight operator.</typeparam>
    /// <param name="region">The pre-converted associated RGBA source region.</param>
    /// <param name="regionBounds">The source rectangle covered by <paramref name="region"/>.</param>
    /// <param name="sampler">The resampler.</param>
    /// <param name="horizontalKernel">The horizontal kernel.</param>
    /// <param name="verticalKernel">The vertical kernel.</param>
    /// <param name="horizontalScale">The horizontal filter scale.</param>
    /// <param name="verticalScale">The vertical filter scale.</param>
    /// <param name="normalize">Whether to normalize weights.</param>
    /// <param name="weights">Worker scratch space for weights.</param>
    /// <returns>The sampled color in associated RGBA.</returns>
    private static Vector4 ConvolveRegion<TResampler, TWeights>(
        ReadOnlySpan<Vector4> region,
        Rectangle regionBounds,
        in TResampler sampler,
        ResamplingKernel horizontalKernel,
        ResamplingKernel verticalKernel,
        double horizontalScale,
        double verticalScale,
        bool normalize,
        Span<float> weights)
        where TResampler : struct, IResampler
        where TWeights : struct, IWeightOperator<TResampler>
    {
        int width = horizontalKernel.Length;
        int height = verticalKernel.Length;
        if (width == 0 || height == 0)
        {
            return Vector4.Zero;
        }

        int localX = horizontalKernel.Start - regionBounds.Left;
        int localY = verticalKernel.Start - regionBounds.Top;
        int stride = regionBounds.Width;

        Span<float> horizontalWeights = width <= weights.Length ? weights[..width] : default;
        float horizontalSum = horizontalWeights.IsEmpty
            ? horizontalKernel.GetWeightDivisor(in sampler, horizontalScale, normalize)
            : TWeights.WriteWeights(horizontalKernel, in sampler, horizontalScale, horizontalWeights, normalize);

        Span<float> remainingWeights = horizontalWeights.IsEmpty ? weights : weights[width..];
        Span<float> verticalWeights = height <= remainingWeights.Length ? remainingWeights[..height] : default;
        float verticalSum = verticalWeights.IsEmpty
            ? 0F
            : TWeights.WriteWeights(verticalKernel, in sampler, verticalScale, verticalWeights, normalize);

        Vector4 sum = AccumulateRegion(
            region,
            stride,
            localX,
            localY,
            width,
            height,
            in sampler,
            horizontalKernel,
            verticalKernel,
            horizontalScale,
            verticalScale,
            horizontalWeights,
            verticalWeights,
            1F,
            1F,
            ref verticalSum);

        if (!normalize)
        {
            return sum;
        }

        float horizontalDivisor = horizontalSum > 0F ? horizontalSum : 1F;
        float verticalDivisor = verticalSum > 0F ? verticalSum : 1F;
        float divisor = horizontalDivisor * verticalDivisor;
        Vector4 color = sum / divisor;
        if (float.IsNormal(divisor) && Vector4.LessThanOrEqualAll(Vector4.Abs(color), new Vector4(float.MaxValue)))
        {
            return color;
        }

        // Extreme custom resampler weights: normalize each axis before accumulating so products stay finite.
        if (!horizontalWeights.IsEmpty)
        {
            horizontalKernel.FillWeights(in sampler, horizontalScale, horizontalWeights, true);
        }

        if (!verticalWeights.IsEmpty && verticalDivisor != 1F)
        {
            for (int y = 0; y < verticalWeights.Length; y++)
            {
                verticalWeights[y] /= verticalDivisor;
            }
        }

        float ignoredVerticalSum = 0F;

        return AccumulateRegion(
            region,
            stride,
            localX,
            localY,
            width,
            height,
            in sampler,
            horizontalKernel,
            verticalKernel,
            horizontalScale,
            verticalScale,
            horizontalWeights,
            verticalWeights,
            horizontalDivisor,
            verticalDivisor,
            ref ignoredVerticalSum);
    }

    /// <summary>
    /// Accumulates weighted <see cref="Vector4"/> pixels from a pre-converted source region.
    /// </summary>
    /// <typeparam name="TResampler">The resampler type.</typeparam>
    /// <param name="region">The pre-converted associated RGBA source region.</param>
    /// <param name="stride">The row stride of <paramref name="region"/> in pixels.</param>
    /// <param name="localX">The leftmost tap column within <paramref name="region"/>.</param>
    /// <param name="localY">The topmost tap row within <paramref name="region"/>.</param>
    /// <param name="width">The horizontal tap count.</param>
    /// <param name="height">The vertical tap count.</param>
    /// <param name="sampler">The resampler.</param>
    /// <param name="horizontalKernel">The horizontal kernel.</param>
    /// <param name="verticalKernel">The vertical kernel.</param>
    /// <param name="horizontalScale">The horizontal filter scale.</param>
    /// <param name="verticalScale">The vertical filter scale.</param>
    /// <param name="horizontalWeights">Prepared horizontal weights, or empty when evaluated on the fly.</param>
    /// <param name="verticalWeights">Prepared vertical weights, or empty when evaluated on the fly.</param>
    /// <param name="horizontalDivisor">Divisor for on-the-fly horizontal weights.</param>
    /// <param name="verticalDivisor">Divisor for on-the-fly vertical weights.</param>
    /// <param name="verticalSum">Accumulated vertical weight sum when evaluated on the fly.</param>
    /// <returns>The accumulated associated RGBA color.</returns>
    private static Vector4 AccumulateRegion<TResampler>(
        ReadOnlySpan<Vector4> region,
        int stride,
        int localX,
        int localY,
        int width,
        int height,
        in TResampler sampler,
        ResamplingKernel horizontalKernel,
        ResamplingKernel verticalKernel,
        double horizontalScale,
        double verticalScale,
        ReadOnlySpan<float> horizontalWeights,
        ReadOnlySpan<float> verticalWeights,
        float horizontalDivisor,
        float verticalDivisor,
        ref float verticalSum)
        where TResampler : struct, IResampler
    {
        Vector128<float> sum = Vector128<float>.Zero;
        bool hasHorizontal = !horizontalWeights.IsEmpty;
        bool hasVertical = !verticalWeights.IsEmpty;

        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<Vector4> rowSlice = region.Slice(((localY + y) * stride) + localX, width);
            Vector128<float> rowSum;

            if (hasHorizontal)
            {
                rowSum = ConvolveVector4Row(rowSlice, horizontalWeights);
            }
            else
            {
                Vector4 scalarRowSum = Vector4.Zero;
                for (int x = 0; x < rowSlice.Length; x++)
                {
                    float wx = horizontalKernel.GetWeight(in sampler, horizontalScale, horizontalKernel.Start + x) / horizontalDivisor;
                    scalarRowSum = Vector4.MultiplyAddEstimate(rowSlice[x], new Vector4(wx), scalarRowSum);
                }

                rowSum = scalarRowSum.AsVector128();
            }

            float wy;
            if (hasVertical)
            {
                wy = verticalWeights[y];
            }
            else
            {
                wy = verticalKernel.GetWeight(in sampler, verticalScale, verticalKernel.Start + y);
                verticalSum += wy;
                wy /= verticalDivisor;
            }

            sum = Vector128.MultiplyAddEstimate(rowSum, Vector128.Create(wy), sum);
        }

        return sum.AsVector4();
    }

    /// <summary>
    /// Evaluates filter weights and convolves directly from source pixels when a pre-converted strip does not fit.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <typeparam name="TResampler">The resampler type.</typeparam>
    /// <typeparam name="TWeights">The weight operator.</typeparam>
    /// <param name="source">The source pixel buffer.</param>
    /// <param name="isContiguous">Whether <paramref name="sourceSpan"/> contains the full contiguous source buffer.</param>
    /// <param name="sourceSpan">The contiguous source buffer span, or empty when segmented.</param>
    /// <param name="sourceStride">The source row stride in pixels.</param>
    /// <param name="origin">The source position of kernel index zero.</param>
    /// <param name="sampler">The resampler.</param>
    /// <param name="horizontalKernel">The horizontal kernel.</param>
    /// <param name="verticalKernel">The vertical kernel.</param>
    /// <param name="horizontalScale">The horizontal filter scale.</param>
    /// <param name="verticalScale">The vertical filter scale.</param>
    /// <param name="normalize">Whether to normalize weights.</param>
    /// <param name="weights">Worker scratch space for weights.</param>
    /// <returns>The sampled color in associated RGBA.</returns>
    private static Vector4 ConvolveDirect<TPixel, TResampler, TWeights>(
        Buffer2D<TPixel> source,
        bool isContiguous,
        ReadOnlySpan<TPixel> sourceSpan,
        int sourceStride,
        Point origin,
        in TResampler sampler,
        ResamplingKernel horizontalKernel,
        ResamplingKernel verticalKernel,
        double horizontalScale,
        double verticalScale,
        bool normalize,
        Span<float> weights)
        where TPixel : unmanaged, IPixel<TPixel>
        where TResampler : struct, IResampler
        where TWeights : struct, IWeightOperator<TResampler>
    {
        int width = horizontalKernel.Length;
        int height = verticalKernel.Length;
        if (width == 0 || height == 0)
        {
            return Vector4.Zero;
        }

        int firstX = origin.X + horizontalKernel.Start;
        int firstY = origin.Y + verticalKernel.Start;

        Span<float> horizontalWeights = width <= weights.Length ? weights[..width] : default;
        float horizontalSum = horizontalWeights.IsEmpty
            ? horizontalKernel.GetWeightDivisor(in sampler, horizontalScale, normalize)
            : TWeights.WriteWeights(horizontalKernel, in sampler, horizontalScale, horizontalWeights, normalize);

        Span<float> remainingWeights = horizontalWeights.IsEmpty ? weights : weights[width..];
        Span<float> verticalWeights = height <= remainingWeights.Length ? remainingWeights[..height] : default;
        float verticalSum = verticalWeights.IsEmpty
            ? 0F
            : TWeights.WriteWeights(verticalKernel, in sampler, verticalScale, verticalWeights, normalize);

        Vector4 sum = AccumulateDirect(
            source,
            isContiguous,
            sourceSpan,
            sourceStride,
            firstX,
            firstY,
            width,
            height,
            in sampler,
            horizontalKernel,
            verticalKernel,
            horizontalScale,
            verticalScale,
            horizontalWeights,
            verticalWeights,
            1F,
            1F,
            ref verticalSum);

        if (!normalize)
        {
            return sum;
        }

        float horizontalDivisor = horizontalSum > 0F ? horizontalSum : 1F;
        float verticalDivisor = verticalSum > 0F ? verticalSum : 1F;
        float divisor = horizontalDivisor * verticalDivisor;
        Vector4 color = sum / divisor;
        if (float.IsNormal(divisor) && Vector4.LessThanOrEqualAll(Vector4.Abs(color), new Vector4(float.MaxValue)))
        {
            return color;
        }

        if (!horizontalWeights.IsEmpty)
        {
            horizontalKernel.FillWeights(in sampler, horizontalScale, horizontalWeights, true);
        }

        if (!verticalWeights.IsEmpty && verticalDivisor != 1F)
        {
            for (int y = 0; y < verticalWeights.Length; y++)
            {
                verticalWeights[y] /= verticalDivisor;
            }
        }

        float ignoredVerticalSum = 0F;

        return AccumulateDirect(
            source,
            isContiguous,
            sourceSpan,
            sourceStride,
            firstX,
            firstY,
            width,
            height,
            in sampler,
            horizontalKernel,
            verticalKernel,
            horizontalScale,
            verticalScale,
            horizontalWeights,
            verticalWeights,
            horizontalDivisor,
            verticalDivisor,
            ref ignoredVerticalSum);
    }

    /// <summary>
    /// Accumulates weighted source pixels directly across the kernel rectangle.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <typeparam name="TResampler">The resampler type.</typeparam>
    /// <param name="source">The source pixel buffer.</param>
    /// <param name="isContiguous">Whether <paramref name="sourceSpan"/> contains the full contiguous source buffer.</param>
    /// <param name="sourceSpan">The contiguous source buffer span, or empty when segmented.</param>
    /// <param name="sourceStride">The source row stride in pixels.</param>
    /// <param name="firstX">The first source column.</param>
    /// <param name="firstY">The first source row.</param>
    /// <param name="width">The horizontal tap count.</param>
    /// <param name="height">The vertical tap count.</param>
    /// <param name="sampler">The resampler.</param>
    /// <param name="horizontalKernel">The horizontal kernel.</param>
    /// <param name="verticalKernel">The vertical kernel.</param>
    /// <param name="horizontalScale">The horizontal filter scale.</param>
    /// <param name="verticalScale">The vertical filter scale.</param>
    /// <param name="horizontalWeights">Prepared horizontal weights, or empty when evaluated on the fly.</param>
    /// <param name="verticalWeights">Prepared vertical weights, or empty when evaluated on the fly.</param>
    /// <param name="horizontalDivisor">Divisor for on-the-fly horizontal weights.</param>
    /// <param name="verticalDivisor">Divisor for on-the-fly vertical weights.</param>
    /// <param name="verticalSum">Accumulated vertical weight sum when evaluated on the fly.</param>
    /// <returns>The accumulated associated RGBA color.</returns>
    private static Vector4 AccumulateDirect<TPixel, TResampler>(
        Buffer2D<TPixel> source,
        bool isContiguous,
        ReadOnlySpan<TPixel> sourceSpan,
        int sourceStride,
        int firstX,
        int firstY,
        int width,
        int height,
        in TResampler sampler,
        ResamplingKernel horizontalKernel,
        ResamplingKernel verticalKernel,
        double horizontalScale,
        double verticalScale,
        ReadOnlySpan<float> horizontalWeights,
        ReadOnlySpan<float> verticalWeights,
        float horizontalDivisor,
        float verticalDivisor,
        ref float verticalSum)
        where TPixel : unmanaged, IPixel<TPixel>
        where TResampler : struct, IResampler
    {
        Vector4 sum = Vector4.Zero;
        bool hasHorizontal = !horizontalWeights.IsEmpty;
        bool hasVertical = !verticalWeights.IsEmpty;

        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<TPixel> sourceRow = isContiguous
                ? sourceSpan.Slice(((firstY + y) * sourceStride) + firstX, width)
                : source.DangerousGetRowSpan(firstY + y).Slice(firstX, width);

            Vector4 rowSum = Vector4.Zero;

            if (hasHorizontal)
            {
                for (int x = 0; x < horizontalWeights.Length; x++)
                {
                    rowSum = Vector4.MultiplyAddEstimate(
                        sourceRow[x].ToAssociatedScaledVector4(),
                        new Vector4(horizontalWeights[x]),
                        rowSum);
                }
            }
            else
            {
                for (int x = 0; x < sourceRow.Length; x++)
                {
                    float wx = horizontalKernel.GetWeight(in sampler, horizontalScale, horizontalKernel.Start + x) / horizontalDivisor;
                    rowSum = Vector4.MultiplyAddEstimate(
                        sourceRow[x].ToAssociatedScaledVector4(),
                        new Vector4(wx),
                        rowSum);
                }
            }

            float wy;
            if (hasVertical)
            {
                wy = verticalWeights[y];
            }
            else
            {
                wy = verticalKernel.GetWeight(in sampler, verticalScale, verticalKernel.Start + y);
                verticalSum += wy;
                wy /= verticalDivisor;
            }

            sum = Vector4.MultiplyAddEstimate(rowSum, new Vector4(wy), sum);
        }

        return sum;
    }

    /// <summary>
    /// Tests whether the window rounded out to whole samples covers two or more source samples.
    /// </summary>
    /// <param name="center">The filter center in source coordinates.</param>
    /// <param name="radius">The filter radius rounded up to a whole sample.</param>
    /// <param name="first">The first available source sample.</param>
    /// <param name="last">The last available source sample.</param>
    /// <returns>True if two or more samples lie within the rounded window.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static bool HasMultipleSamples(double center, double radius, int first, int last)
        => first < last && center > first - radius && center < last + radius;

    /// <summary>
    /// Computes the weights of a resize grid when they cannot be cached.
    /// </summary>
    public readonly struct ResizeGridFilter
    {
        private readonly double horizontalRatio;
        private readonly double verticalRatio;
        private readonly double horizontalScale;
        private readonly double verticalScale;
        private readonly double horizontalRadius;
        private readonly double verticalRadius;

        /// <summary>
        /// Initializes a new instance of the <see cref="ResizeGridFilter"/> struct.
        /// </summary>
        /// <param name="source">The source rectangle size.</param>
        /// <param name="target">The destination rectangle size.</param>
        /// <param name="radius">The unscaled resampler radius.</param>
        public ResizeGridFilter(Size source, Size target, float radius)
        {
            this.horizontalRatio = (double)source.Width / target.Width;
            this.verticalRatio = (double)source.Height / target.Height;
            this.horizontalScale = Math.Max(1D, this.horizontalRatio);
            this.verticalScale = Math.Max(1D, this.verticalRatio);
            this.horizontalRadius = this.horizontalScale * radius;
            this.verticalRadius = this.verticalScale * radius;
        }

        /// <summary>
        /// Gets the scratch length for one sample on the grid.
        /// </summary>
        /// <param name="source">The source rectangle size.</param>
        /// <returns>The number of Vector4 elements reserved for weights.</returns>
        public int GetWeightBufferLength(Size source)
        {
            // The tolerant kernel bounds can round out to the next integer.
            int horizontal = (int)Math.Min(source.Width, Math.Ceiling(2D * this.horizontalRadius) + 1);
            int vertical = (int)Math.Min(source.Height, Math.Ceiling(2D * this.verticalRadius) + 1);
            return TransformSampling.GetWeightBufferLength(horizontal + vertical);
        }

        /// <summary>
        /// Samples a destination pixel on the resize grid.
        /// </summary>
        /// <typeparam name="TPixel">The source pixel format.</typeparam>
        /// <typeparam name="TResampler">The resampler type.</typeparam>
        /// <typeparam name="TWeights">The weight operator.</typeparam>
        /// <param name="source">The source pixel buffer.</param>
        /// <param name="isContiguous">Whether <paramref name="sourceSpan"/> contains the full contiguous source buffer.</param>
        /// <param name="sourceSpan">The contiguous source buffer span, or empty when segmented.</param>
        /// <param name="sourceStride">The source row stride in pixels.</param>
        /// <param name="bounds">The source rectangle.</param>
        /// <param name="sampler">The resampler.</param>
        /// <param name="x">The column relative to the destination rectangle.</param>
        /// <param name="y">The row relative to the destination rectangle.</param>
        /// <param name="weights">Worker scratch space.</param>
        /// <returns>The sampled color in associated form.</returns>
        public Vector4 Sample<TPixel, TResampler, TWeights>(
            Buffer2D<TPixel> source,
            bool isContiguous,
            ReadOnlySpan<TPixel> sourceSpan,
            int sourceStride,
            Rectangle bounds,
            in TResampler sampler,
            int x,
            int y,
            Span<float> weights)
            where TPixel : unmanaged, IPixel<TPixel>
            where TResampler : struct, IResampler
            where TWeights : struct, IWeightOperator<TResampler>
        {
            ResamplingKernel horizontal = ResamplingKernel.AtResizePosition(x, this.horizontalRatio, this.horizontalRadius, bounds.Width);
            ResamplingKernel vertical = ResamplingKernel.AtResizePosition(y, this.verticalRatio, this.verticalRadius, bounds.Height);

            return ConvolveDirect<TPixel, TResampler, TWeights>(
                source,
                isContiguous,
                sourceSpan,
                sourceStride,
                bounds.Location,
                in sampler,
                horizontal,
                vertical,
                this.horizontalScale,
                this.verticalScale,
                true,
                weights);
        }
    }

    /// <summary>
    /// Holds the filter values that can be reused for samples at the same scale.
    /// </summary>
    public readonly struct SamplingFilter
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="SamplingFilter"/> struct.
        /// </summary>
        /// <param name="scale">The filter scale in each source axis.</param>
        /// <param name="radius">The radius of the unscaled filter.</param>
        public SamplingFilter(Vector2 scale, float radius)
        {
            this.Radius = scale * radius;
            this.RoundedRadius = new(MathF.Ceiling(this.Radius.X), MathF.Ceiling(this.Radius.Y));
            this.Scale = scale;
            this.Downsampling = scale != Vector2.One;
        }

        /// <summary>
        /// Gets the filter radius in each source axis.
        /// </summary>
        public Vector2 Radius { get; }

        /// <summary>
        /// Gets the filter radius rounded up to a whole sample.
        /// </summary>
        public Vector2 RoundedRadius { get; }

        /// <summary>
        /// Gets the filter scale in each source axis.
        /// </summary>
        public Vector2 Scale { get; }

        /// <summary>
        /// Gets a value indicating whether either axis shrinks.
        /// </summary>
        public bool Downsampling { get; }

        /// <summary>
        /// Gets the number of Vector4 elements needed for the weights of this filter.
        /// </summary>
        /// <param name="source">The source rectangle.</param>
        /// <returns>The number of Vector4 elements to reserve in the worker buffer.</returns>
        public int GetWeightBufferLength(Rectangle source)
        {
            // An interval of length 2 * radius can include at most
            // floor(2 * radius) + 1 integer sample centers.
            int horizontalTaps = (int)Math.Min(source.Width, (2D * this.Radius.X) + 1);
            int verticalTaps = (int)Math.Min(source.Height, (2D * this.Radius.Y) + 1);
            return TransformSampling.GetWeightBufferLength(horizontalTaps + verticalTaps);
        }
    }
}
