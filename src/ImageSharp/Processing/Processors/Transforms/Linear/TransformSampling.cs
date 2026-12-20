// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing.Processors.Convolution;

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
                new TransformBounds(bounds, source.Bounds),
                destination,
                in sampler,
                default,
                interest,
                BorderWrappingMode.None,
                BorderWrappingMode.None,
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
            true,
            configuration.Compand,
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
    /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
    /// <param name="borderWrapModeY">The vertical border wrapping mode.</param>
    /// <param name="weights">Worker scratch space for weights.</param>
    /// <returns>The sampled color in associated RGBA.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 SampleRegion<TResampler, TWeights>(
        ReadOnlySpan<Vector4> region,
        Rectangle regionBounds,
        in TransformBounds bounds,
        in TResampler sampler,
        double edgeX,
        double edgeY,
        in SamplingFilter filter,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY,
        Span<float> weights)
        where TResampler : struct, IResampler
        where TWeights : struct, IWeightOperator<TResampler> => TryGetKernels(
            bounds,
            edgeX,
            edgeY,
            in filter,
            borderWrapModeX,
            borderWrapModeY,
            out ResamplingKernel horizontal,
            out ResamplingKernel vertical,
            out bool normalize)
            ? ConvolveRegion<TResampler, TWeights>(
                region,
                regionBounds,
                bounds.Pixels,
                in sampler,
                horizontal,
                vertical,
                filter.Scale.X,
                filter.Scale.Y,
                borderWrapModeX,
                borderWrapModeY,
                normalize,
                weights)
            : Vector4.Zero;

    /// <summary>
    /// Samples one pixel directly from <paramref name="source"/> at the supplied edge coordinates.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <typeparam name="TResampler">The resampler type.</typeparam>
    /// <typeparam name="TWeights">The weight operator.</typeparam>
    /// <param name="source">The source pixel buffer.</param>
    /// <param name="bounds">The source rectangle.</param>
    /// <param name="sampler">The resampler.</param>
    /// <param name="edgeX">The source horizontal coordinate measured from the image edge.</param>
    /// <param name="edgeY">The source vertical coordinate measured from the image edge.</param>
    /// <param name="filter">The filter scale and radius for this position.</param>
    /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
    /// <param name="borderWrapModeY">The vertical border wrapping mode.</param>
    /// <param name="configuration">The processing configuration.</param>
    /// <param name="compand">Whether to filter the source in linear RGB.</param>
    /// <param name="buffer">The worker buffer for weights and source pixels.</param>
    /// <returns>The sampled color in associated RGBA.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 SampleDirect<TPixel, TResampler, TWeights>(
        Buffer2D<TPixel> source,
        in TransformBounds bounds,
        in TResampler sampler,
        double edgeX,
        double edgeY,
        in SamplingFilter filter,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY,
        Configuration configuration,
        bool compand,
        ref DirectBuffer buffer)
        where TPixel : unmanaged, IPixel<TPixel>
        where TResampler : struct, IResampler
        where TWeights : struct, IWeightOperator<TResampler>
        => SampleDirect<TPixel, TResampler, TWeights>(
            source,
            false,
            [],
            0,
            bounds,
            in sampler,
            edgeX,
            edgeY,
            in filter,
            borderWrapModeX,
            borderWrapModeY,
            configuration,
            compand,
            ref buffer);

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
    /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
    /// <param name="borderWrapModeY">The vertical border wrapping mode.</param>
    /// <param name="configuration">The processing configuration.</param>
    /// <param name="compand">Whether to filter the source in linear RGB.</param>
    /// <param name="buffer">The worker buffer for weights and source pixels.</param>
    /// <returns>The sampled color in associated RGBA.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 SampleDirect<TPixel, TResampler, TWeights>(
        Buffer2D<TPixel> source,
        bool isContiguous,
        ReadOnlySpan<TPixel> sourceSpan,
        int sourceStride,
        in TransformBounds bounds,
        in TResampler sampler,
        double edgeX,
        double edgeY,
        in SamplingFilter filter,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY,
        Configuration configuration,
        bool compand,
        ref DirectBuffer buffer)
        where TPixel : unmanaged, IPixel<TPixel>
        where TResampler : struct, IResampler
        where TWeights : struct, IWeightOperator<TResampler>
        => TryGetKernels(
            bounds,
            edgeX,
            edgeY,
            in filter,
            borderWrapModeX,
            borderWrapModeY,
            out ResamplingKernel horizontal,
            out ResamplingKernel vertical,
            out bool normalize)
            ? ConvolveDirect<TPixel, TResampler, TWeights>(
                source,
                isContiguous,
                sourceSpan,
                sourceStride,
                Point.Empty,
                bounds.Pixels,
                in sampler,
                horizontal,
                vertical,
                filter.Scale.X,
                filter.Scale.Y,
                borderWrapModeX,
                borderWrapModeY,
                normalize,
                configuration,
                compand,
                ref buffer)
            : Vector4.Zero;

    /// <summary>
    /// Gets the two filter kernels for this point, clipped or unclipped according to the border wrapping modes.
    /// </summary>
    /// <param name="bounds">The source rectangle.</param>
    /// <param name="edgeX">The source horizontal coordinate measured from the image edge.</param>
    /// <param name="edgeY">The source vertical coordinate measured from the image edge.</param>
    /// <param name="filter">The filter scale and radius for this position.</param>
    /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
    /// <param name="borderWrapModeY">The vertical border wrapping mode.</param>
    /// <param name="horizontalKernel">The kernel for source columns.</param>
    /// <param name="verticalKernel">The kernel for source rows.</param>
    /// <param name="normalize">True when weights must be normalized by their sum.</param>
    /// <returns>True if the filter can sample the source at this point.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryGetKernels(
        in TransformBounds bounds,
        double edgeX,
        double edgeY,
        in SamplingFilter filter,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY,
        out ResamplingKernel horizontalKernel,
        out ResamplingKernel verticalKernel,
        out bool normalize)
    {
        horizontalKernel = default;
        verticalKernel = default;

        // Normalize on downsampling, or when a non-wrapped one-pixel axis keeps only one sample.
        normalize = filter.Downsampling
            || (bounds.Pixels.Width == 1 && borderWrapModeX == BorderWrappingMode.None)
            || (bounds.Pixels.Height == 1 && borderWrapModeY == BorderWrappingMode.None);

        return TryBuildAxisKernel(
                edgeX,
                filter.Radius.X,
                filter.RoundedRadius.X,
                in bounds.Horizontal,
                borderWrapModeX,
                normalize,
                out horizontalKernel)
            && TryBuildAxisKernel(
                edgeY,
                filter.Radius.Y,
                filter.RoundedRadius.Y,
                in bounds.Vertical,
                borderWrapModeY,
                normalize,
                out verticalKernel);
    }

    /// <summary>
    /// Builds one axis kernel using the axis border wrapping mode.
    /// </summary>
    /// <param name="edge">The source edge coordinate along the axis.</param>
    /// <param name="radius">The filter radius along the axis.</param>
    /// <param name="roundedRadius">The filter radius rounded up to a whole sample.</param>
    /// <param name="axis">The source edges and pixel indices on this axis.</param>
    /// <param name="mode">The border wrapping mode along the axis.</param>
    /// <param name="normalize">Whether filter weights are normalized.</param>
    /// <param name="kernel">The resulting kernel on success.</param>
    /// <returns>True if the axis produces samples. Otherwise, false.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryBuildAxisKernel(
        double edge,
        float radius,
        float roundedRadius,
        in TransformBounds.Axis axis,
        BorderWrappingMode mode,
        bool normalize,
        out ResamplingKernel kernel)
    {
        if (mode == BorderWrappingMode.None)
        {
            if (normalize && !(edge >= axis.Start && edge < axis.End))
            {
                kernel = default;
                return false;
            }

            float center = (float)(edge - 0.5D);
            if (!normalize && !HasMultipleSamples(center, roundedRadius, axis.First, axis.Last))
            {
                kernel = default;
                return false;
            }

            kernel = new(center, radius, axis.First, axis.Last);
            return true;
        }

        if (!double.IsFinite(edge))
        {
            kernel = default;
            return false;
        }

        // Bound wrapped kernel support so extreme projective scales near the vanishing line
        // cannot overflow integer tap indices or stall on millions of taps.
        float effectiveRadius = GetEffectiveWrappedRadius(radius, axis.Last - axis.First + 1);
        double reducedEdge = ReduceEdgeCoordinate(edge, in axis, effectiveRadius, mode);
        kernel = new((float)(reducedEdge - 0.5D), effectiveRadius);
        return true;
    }

    /// <summary>
    /// Bounds the unclipped filter radius along a wrapped axis.
    /// </summary>
    /// <param name="radius">The filter radius along the axis.</param>
    /// <param name="extent">The source length along the axis.</param>
    /// <returns>The bounded filter radius.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float GetEffectiveWrappedRadius(float radius, int extent)
        => MathF.Min(radius, Math.Max(extent, 512));

    /// <summary>
    /// Reduces the magnitude of a wrapped coordinate before conversion to float.
    /// </summary>
    /// <remarks>
    /// Let the JIT decide whether to inline this method. Forcing all the border rules
    /// into the SIMD row loop increases the stack space it clears, even for interior pixels.
    /// </remarks>
    /// <param name="edge">The source edge coordinate.</param>
    /// <param name="axis">The source edges and pixel indices on this axis.</param>
    /// <param name="radius">The effective wrapped filter radius.</param>
    /// <param name="mode">The border wrapping mode.</param>
    /// <returns>The coordinate to use for the filter weights.</returns>
    private static double ReduceEdgeCoordinate(double edge, in TransformBounds.Axis axis, float radius, BorderWrappingMode mode)
    {
        if (edge >= axis.Minimum && edge <= axis.Maximum && (axis.IsAligned || mode != BorderWrappingMode.Bounce))
        {
            return edge;
        }

        double start = axis.Start;
        double length = axis.Length;
        switch (mode)
        {
            case BorderWrappingMode.Repeat:
            {
                // Keep the fractional position when all filter samples clamp to
                // the same pixel. Limit the index before converting to an integer.
                double low = axis.First - radius - 1D;
                if (edge < low)
                {
                    return Math.Floor(low - 1D) + (edge - Math.Floor(edge));
                }

                double high = axis.Last + radius + 2D;
                return edge > high ? Math.Ceiling(high + 1D) + (edge - Math.Floor(edge)) : edge;
            }

            case BorderWrappingMode.Wrap:
            {
                // Measure from the first fixed position. A single interval then
                // covers both sides of the join, including a partial edge pixel.
                double position = axis.Minimum + TransformUtilities.WrapCoordinate(edge - axis.Minimum, length);
                return position <= axis.Maximum
                    ? position
                    : axis.Maximum + ((position - axis.Maximum) * axis.RepeatScale);
            }

            case BorderWrappingMode.Mirror:
            {
                double offset = TransformUtilities.WrapCoordinate(edge - start, 2 * length);
                return offset <= length ? start + offset : axis.End - (offset - length);
            }

            case BorderWrappingMode.Bounce:
            {
                // Bounce turns at the end pixel centers. Unlike Mirror it
                // does not repeat either end pixel.
                double span = length - 1;
                if (span <= 0)
                {
                    return axis.First + 0.5D;
                }

                double first = start + 0.5D;
                if (edge >= first && edge <= first + span)
                {
                    return edge;
                }

                double offset = TransformUtilities.WrapCoordinate(edge - first, 2 * span);
                return first + Math.Min(offset, (2 * span) - offset);
            }

            default:
                return edge;
        }
    }

    /// <summary>
    /// Maps an integer tap index back into the valid source range according to <paramref name="mode"/>.
    /// </summary>
    /// <param name="index">The raw source tap index.</param>
    /// <param name="min">The first valid source index along the axis.</param>
    /// <param name="max">The last valid source index along the axis.</param>
    /// <param name="extent">The source length along the axis.</param>
    /// <param name="mode">The border wrapping mode.</param>
    /// <returns>The wrapped source index inside [<paramref name="min"/>, <paramref name="max"/>].</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int WrapIndex(int index, int min, int max, int extent, BorderWrappingMode mode)
    {
        if ((uint)(index - min) < (uint)extent)
        {
            return index;
        }

        switch (mode)
        {
            case BorderWrappingMode.Repeat:
                return index < min ? min : max;

            case BorderWrappingMode.Wrap:
                return min + Numerics.Modulo(index - min, extent);

            case BorderWrappingMode.Mirror:
            {
                int period = 2 * extent;
                int offset = Numerics.Modulo(index - min, period);
                return min + (offset < extent ? offset : period - 1 - offset);
            }

            case BorderWrappingMode.Bounce:
            {
                if (extent == 1)
                {
                    return min;
                }

                int period = (2 * extent) - 2;
                int offset = Numerics.Modulo(index - min, period);
                return min + (offset < extent ? offset : period - offset);
            }

            default:
                return index;
        }
    }

    /// <summary>
    /// Evaluates filter weights and convolves a kernel from a pre-converted <see cref="Vector4"/> region.
    /// </summary>
    /// <typeparam name="TResampler">The resampler type.</typeparam>
    /// <typeparam name="TWeights">The weight operator.</typeparam>
    /// <param name="region">The pre-converted associated RGBA source region.</param>
    /// <param name="regionBounds">The source rectangle covered by <paramref name="region"/>.</param>
    /// <param name="bounds">The full source rectangle.</param>
    /// <param name="sampler">The resampler.</param>
    /// <param name="horizontalKernel">The horizontal kernel.</param>
    /// <param name="verticalKernel">The vertical kernel.</param>
    /// <param name="horizontalScale">The horizontal filter scale.</param>
    /// <param name="verticalScale">The vertical filter scale.</param>
    /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
    /// <param name="borderWrapModeY">The vertical border wrapping mode.</param>
    /// <param name="normalize">Whether to normalize weights.</param>
    /// <param name="weights">Worker scratch space for weights.</param>
    /// <returns>The sampled color in associated RGBA.</returns>
    private static Vector4 ConvolveRegion<TResampler, TWeights>(
        ReadOnlySpan<Vector4> region,
        Rectangle regionBounds,
        Rectangle bounds,
        in TResampler sampler,
        ResamplingKernel horizontalKernel,
        ResamplingKernel verticalKernel,
        double horizontalScale,
        double verticalScale,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY,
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
            regionBounds,
            bounds,
            width,
            height,
            in sampler,
            horizontalKernel,
            verticalKernel,
            horizontalScale,
            verticalScale,
            borderWrapModeX,
            borderWrapModeY,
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
            regionBounds,
            bounds,
            width,
            height,
            in sampler,
            horizontalKernel,
            verticalKernel,
            horizontalScale,
            verticalScale,
            borderWrapModeX,
            borderWrapModeY,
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
    /// <param name="regionBounds">The source rectangle covered by <paramref name="region"/>.</param>
    /// <param name="bounds">The full source rectangle.</param>
    /// <param name="width">The horizontal tap count.</param>
    /// <param name="height">The vertical tap count.</param>
    /// <param name="sampler">The resampler.</param>
    /// <param name="horizontalKernel">The horizontal kernel.</param>
    /// <param name="verticalKernel">The vertical kernel.</param>
    /// <param name="horizontalScale">The horizontal filter scale.</param>
    /// <param name="verticalScale">The vertical filter scale.</param>
    /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
    /// <param name="borderWrapModeY">The vertical border wrapping mode.</param>
    /// <param name="horizontalWeights">Prepared horizontal weights, or empty when evaluated on the fly.</param>
    /// <param name="verticalWeights">Prepared vertical weights, or empty when evaluated on the fly.</param>
    /// <param name="horizontalDivisor">Divisor for on-the-fly horizontal weights.</param>
    /// <param name="verticalDivisor">Divisor for on-the-fly vertical weights.</param>
    /// <param name="verticalSum">Accumulated vertical weight sum when evaluated on the fly.</param>
    /// <returns>The accumulated associated RGBA color.</returns>
    private static Vector4 AccumulateRegion<TResampler>(
        ReadOnlySpan<Vector4> region,
        Rectangle regionBounds,
        Rectangle bounds,
        int width,
        int height,
        in TResampler sampler,
        ResamplingKernel horizontalKernel,
        ResamplingKernel verticalKernel,
        double horizontalScale,
        double verticalScale,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY,
        ReadOnlySpan<float> horizontalWeights,
        ReadOnlySpan<float> verticalWeights,
        float horizontalDivisor,
        float verticalDivisor,
        ref float verticalSum)
        where TResampler : struct, IResampler
    {
        int stride = regionBounds.Width;
        int regionLeft = regionBounds.Left;
        int regionTop = regionBounds.Top;
        int localStartX = horizontalKernel.Start - regionLeft;
        int localStartY = verticalKernel.Start - regionTop;
        bool horizontalInBounds = borderWrapModeX == BorderWrappingMode.None
            || (horizontalKernel.Start >= bounds.Left && horizontalKernel.Start + width <= bounds.Right);
        bool verticalInBounds = borderWrapModeY == BorderWrappingMode.None
            || (verticalKernel.Start >= bounds.Top && verticalKernel.Start + height <= bounds.Bottom);
        bool hasHorizontal = !horizontalWeights.IsEmpty;
        bool hasVertical = !verticalWeights.IsEmpty;

        // Precompute wrapped horizontal offsets once per pixel when they fit in the inline scratch array.
        InlineArray32<int> wrappedLocalXBuffer = default;
        Span<int> wrappedLocalX = !horizontalInBounds && width <= 32 ? ((Span<int>)wrappedLocalXBuffer)[..width] : default;
        if (!wrappedLocalX.IsEmpty)
        {
            int startX = horizontalKernel.Start;
            int boundsLeft = bounds.Left;
            int boundsLastX = bounds.Right - 1;
            int boundsWidth = bounds.Width;
            for (int x = 0; x < wrappedLocalX.Length; x++)
            {
                wrappedLocalX[x] = WrapIndex(startX + x, boundsLeft, boundsLastX, boundsWidth, borderWrapModeX) - regionLeft;
            }
        }

        Vector128<float> sum = Vector128<float>.Zero;

        for (int y = 0; y < height; y++)
        {
            int rowY = verticalInBounds
                ? localStartY + y
                : WrapIndex(verticalKernel.Start + y, bounds.Top, bounds.Bottom - 1, bounds.Height, borderWrapModeY) - regionTop;
            int rowStart = rowY * stride;
            Vector128<float> rowSum;

            if (horizontalInBounds)
            {
                ReadOnlySpan<Vector4> rowSlice = region.Slice(rowStart + localStartX, width);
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
            }
            else
            {
                Vector4 scalarRowSum = Vector4.Zero;
                int startX = horizontalKernel.Start;
                int boundsLeft = bounds.Left;
                int boundsLastX = bounds.Right - 1;
                int boundsWidth = bounds.Width;

                if (hasHorizontal)
                {
                    if (!wrappedLocalX.IsEmpty)
                    {
                        for (int x = 0; x < horizontalWeights.Length; x++)
                        {
                            scalarRowSum = Vector4.MultiplyAddEstimate(
                                region[rowStart + wrappedLocalX[x]],
                                new Vector4(horizontalWeights[x]),
                                scalarRowSum);
                        }
                    }
                    else
                    {
                        for (int x = 0; x < horizontalWeights.Length; x++)
                        {
                            int localX = WrapIndex(startX + x, boundsLeft, boundsLastX, boundsWidth, borderWrapModeX) - regionLeft;
                            scalarRowSum = Vector4.MultiplyAddEstimate(
                                region[rowStart + localX],
                                new Vector4(horizontalWeights[x]),
                                scalarRowSum);
                        }
                    }
                }
                else
                {
                    for (int x = 0; x < width; x++)
                    {
                        int localX = !wrappedLocalX.IsEmpty
                            ? wrappedLocalX[x]
                            : WrapIndex(startX + x, boundsLeft, boundsLastX, boundsWidth, borderWrapModeX) - regionLeft;
                        float wx = horizontalKernel.GetWeight(in sampler, horizontalScale, startX + x) / horizontalDivisor;
                        scalarRowSum = Vector4.MultiplyAddEstimate(region[rowStart + localX], new Vector4(wx), scalarRowSum);
                    }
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
    /// <param name="bounds">The full source rectangle.</param>
    /// <param name="sampler">The resampler.</param>
    /// <param name="horizontalKernel">The horizontal kernel.</param>
    /// <param name="verticalKernel">The vertical kernel.</param>
    /// <param name="horizontalScale">The horizontal filter scale.</param>
    /// <param name="verticalScale">The vertical filter scale.</param>
    /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
    /// <param name="borderWrapModeY">The vertical border wrapping mode.</param>
    /// <param name="normalize">Whether to normalize weights.</param>
    /// <param name="configuration">The processing configuration.</param>
    /// <param name="compand">Whether to filter the source in linear RGB.</param>
    /// <param name="buffer">The worker buffer for weights and source pixels.</param>
    /// <returns>The sampled color in associated RGBA.</returns>
    private static Vector4 ConvolveDirect<TPixel, TResampler, TWeights>(
        Buffer2D<TPixel> source,
        bool isContiguous,
        ReadOnlySpan<TPixel> sourceSpan,
        int sourceStride,
        Point origin,
        Rectangle bounds,
        in TResampler sampler,
        ResamplingKernel horizontalKernel,
        ResamplingKernel verticalKernel,
        double horizontalScale,
        double verticalScale,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY,
        bool normalize,
        Configuration configuration,
        bool compand,
        ref DirectBuffer buffer)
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

        Span<float> weights = buffer.Weights;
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
            bounds,
            width,
            height,
            in sampler,
            horizontalKernel,
            verticalKernel,
            horizontalScale,
            verticalScale,
            borderWrapModeX,
            borderWrapModeY,
            horizontalWeights,
            verticalWeights,
            1F,
            1F,
            configuration,
            compand,
            ref buffer,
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
            bounds,
            width,
            height,
            in sampler,
            horizontalKernel,
            verticalKernel,
            horizontalScale,
            verticalScale,
            borderWrapModeX,
            borderWrapModeY,
            horizontalWeights,
            verticalWeights,
            horizontalDivisor,
            verticalDivisor,
            configuration,
            compand,
            ref buffer,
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
    /// <param name="bounds">The full source rectangle.</param>
    /// <param name="width">The horizontal tap count.</param>
    /// <param name="height">The vertical tap count.</param>
    /// <param name="sampler">The resampler.</param>
    /// <param name="horizontalKernel">The horizontal kernel.</param>
    /// <param name="verticalKernel">The vertical kernel.</param>
    /// <param name="horizontalScale">The horizontal filter scale.</param>
    /// <param name="verticalScale">The vertical filter scale.</param>
    /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
    /// <param name="borderWrapModeY">The vertical border wrapping mode.</param>
    /// <param name="horizontalWeights">Prepared horizontal weights, or empty when evaluated on the fly.</param>
    /// <param name="verticalWeights">Prepared vertical weights, or empty when evaluated on the fly.</param>
    /// <param name="horizontalDivisor">Divisor for on-the-fly horizontal weights.</param>
    /// <param name="verticalDivisor">Divisor for on-the-fly vertical weights.</param>
    /// <param name="configuration">The processing configuration.</param>
    /// <param name="compand">Whether to filter the source in linear RGB.</param>
    /// <param name="buffer">The worker buffer for wrapped indices and source pixels.</param>
    /// <param name="verticalSum">Accumulated vertical weight sum when evaluated on the fly.</param>
    /// <returns>The accumulated associated RGBA color.</returns>
    private static Vector4 AccumulateDirect<TPixel, TResampler>(
        Buffer2D<TPixel> source,
        bool isContiguous,
        ReadOnlySpan<TPixel> sourceSpan,
        int sourceStride,
        int firstX,
        int firstY,
        Rectangle bounds,
        int width,
        int height,
        in TResampler sampler,
        ResamplingKernel horizontalKernel,
        ResamplingKernel verticalKernel,
        double horizontalScale,
        double verticalScale,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY,
        ReadOnlySpan<float> horizontalWeights,
        ReadOnlySpan<float> verticalWeights,
        float horizontalDivisor,
        float verticalDivisor,
        Configuration configuration,
        bool compand,
        ref DirectBuffer buffer,
        ref float verticalSum)
        where TPixel : unmanaged, IPixel<TPixel>
        where TResampler : struct, IResampler
    {
        bool horizontalInBounds = borderWrapModeX == BorderWrappingMode.None
            || (firstX >= bounds.Left && firstX + width <= bounds.Right);
        bool verticalInBounds = borderWrapModeY == BorderWrappingMode.None
            || (firstY >= bounds.Top && firstY + height <= bounds.Bottom);
        bool hasHorizontal = !horizontalWeights.IsEmpty;
        bool hasVertical = !verticalWeights.IsEmpty;

        // All source rows in this filter use the same columns. If the wrapped indices fit, the worker calculates them once.
        // For a wider filter, each block calculates the indices that it needs.
        Span<int> wrappedX = buffer.WrappedX;
        wrappedX = !horizontalInBounds && width <= wrappedX.Length ? wrappedX[..width] : default;
        if (!wrappedX.IsEmpty)
        {
            int boundsLeft = bounds.Left;
            int boundsLastX = bounds.Right - 1;
            int boundsWidth = bounds.Width;
            for (int x = 0; x < wrappedX.Length; x++)
            {
                wrappedX[x] = WrapIndex(firstX + x, boundsLeft, boundsLastX, boundsWidth, borderWrapModeX);
            }
        }

        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
        Span<Vector4> vectorScratch = buffer.Vectors;
        Span<TPixel> pixelScratch = MemoryMarshal.Cast<Vector4, TPixel>(buffer.Pixels[..]);

        // The scratch buffer has a fixed byte capacity. Its pixel count depends on the size of TPixel.
        // Only wrapped rows need a copy of the stored pixels. If one pixel exceeds the buffer,
        // the scalar reader writes directly to the vector block.
        int blockSize = horizontalInBounds || pixelScratch.IsEmpty
            ? vectorScratch.Length
            : Math.Min(vectorScratch.Length, pixelScratch.Length);

        // A complete row of consecutive samples must use the same addition order as the
        // converted region. A different order can change the last bit before pixel rounding.
        bool convolveRow = horizontalInBounds && hasHorizontal && width <= blockSize;
        Vector4 sum = Vector4.Zero;

        for (int y = 0; y < height; y++)
        {
            int sy = verticalInBounds
                ? firstY + y
                : WrapIndex(firstY + y, bounds.Top, bounds.Bottom - 1, bounds.Height, borderWrapModeY);

            ReadOnlySpan<TPixel> sourceRow = isContiguous
                ? sourceSpan.Slice(sy * sourceStride, sourceStride)
                : source.DangerousGetRowSpan(sy);

            // Wrapped samples and filters that span several blocks accumulate in source sample order.
            Vector4 rowSum = Vector4.Zero;
            for (int offset = 0; offset < width; offset += blockSize)
            {
                int count = Math.Min(blockSize, width - offset);
                Span<Vector4> chunk = vectorScratch[..count];
                if (horizontalInBounds)
                {
                    // Consecutive samples need no temporary copy of the stored pixels.
                    ReadOnlySpan<TPixel> pixels = sourceRow.Slice(firstX + offset, count);
                    operations.ToVector4Core(configuration, pixels, chunk, PixelVectorRepresentation.AssociatedNormalized, compand);
                }
                else
                {
                    // The same column can occur more than once. Each occurrence has its own weight.
                    // The copy keeps filter order so each converted sample retains the correct weight.
                    for (int i = 0; i < count; i++)
                    {
                        int sx = wrappedX.IsEmpty
                            ? WrapIndex(firstX + offset + i, bounds.Left, bounds.Right - 1, bounds.Width, borderWrapModeX)
                            : wrappedX[offset + i];

                        if (pixelScratch.IsEmpty)
                        {
                            chunk[i] = operations.ToVector4Core(configuration, sourceRow[sx], PixelVectorRepresentation.AssociatedNormalized, compand);
                        }
                        else
                        {
                            pixelScratch[i] = sourceRow[sx];
                        }
                    }

                    if (!pixelScratch.IsEmpty)
                    {
                        operations.ToVector4Core(configuration, pixelScratch[..count], chunk, PixelVectorRepresentation.AssociatedNormalized, compand);
                    }
                }

                if (convolveRow)
                {
                    rowSum = ConvolveVector4Row(chunk, horizontalWeights).AsVector4();
                }
                else if (hasHorizontal)
                {
                    for (int i = 0; i < count; i++)
                    {
                        rowSum = Vector4.MultiplyAddEstimate(chunk[i], new Vector4(horizontalWeights[offset + i]), rowSum);
                    }
                }
                else
                {
                    for (int i = 0; i < count; i++)
                    {
                        float wx = horizontalKernel.GetWeight(in sampler, horizontalScale, horizontalKernel.Start + offset + i) / horizontalDivisor;
                        rowSum = Vector4.MultiplyAddEstimate(chunk[i], new Vector4(wx), rowSum);
                    }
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
    /// Holds the buffers that one worker reuses across direct samples.
    /// </summary>
    public ref struct DirectBuffer
    {
        /// <summary>
        /// The wrapped column indices for filters with up to 32 horizontal samples.
        /// </summary>
        public InlineArray32<int> WrappedX;

        /// <summary>
        /// A fixed block of 1024 bytes for source pixels in filter order. The worker views the bytes as the source pixel type.
        /// </summary>
        public InlineArray64<Vector4> Pixels;

        /// <summary>
        /// Space for up to 64 converted pixels. Each vector holds associated RGB and alpha.
        /// </summary>
        public InlineArray64<Vector4> Vectors;

        /// <summary>
        /// Initializes a new instance of the <see cref="DirectBuffer"/> struct.
        /// </summary>
        /// <param name="weights">The space for filter weights in the worker buffer.</param>
        public DirectBuffer(Span<float> weights) => this.Weights = weights;

        /// <summary>
        /// Gets the space for horizontal and vertical filter weights.
        /// </summary>
        public readonly Span<float> Weights { get; }
    }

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
        /// <param name="configuration">The processing configuration.</param>
        /// <param name="compand">Whether to filter the source in linear RGB.</param>
        /// <param name="buffer">The worker buffer for weights and source pixels.</param>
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
            Configuration configuration,
            bool compand,
            ref DirectBuffer buffer)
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
                bounds,
                in sampler,
                horizontal,
                vertical,
                this.horizontalScale,
                this.verticalScale,
                BorderWrappingMode.None,
                BorderWrappingMode.None,
                true,
                configuration,
                compand,
                ref buffer);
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
        /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
        /// <param name="borderWrapModeY">The vertical border wrapping mode.</param>
        /// <returns>The number of Vector4 elements to reserve in the worker buffer.</returns>
        public int GetWeightBufferLength(Rectangle source, BorderWrappingMode borderWrapModeX, BorderWrappingMode borderWrapModeY)
        {
            // An interval of length 2 * radius can include at most
            // floor(2 * radius) + 1 integer sample centers.
            int horizontalTaps = borderWrapModeX == BorderWrappingMode.None
                ? (int)Math.Min(source.Width, (2D * this.Radius.X) + 1)
                : (int)Math.Min(int.MaxValue, (2D * GetEffectiveWrappedRadius(this.Radius.X, source.Width)) + 1);

            int verticalTaps = borderWrapModeY == BorderWrappingMode.None
                ? (int)Math.Min(source.Height, (2D * this.Radius.Y) + 1)
                : (int)Math.Min(int.MaxValue, (2D * GetEffectiveWrappedRadius(this.Radius.Y, source.Height)) + 1);

            return TransformSampling.GetWeightBufferLength(horizontalTaps + verticalTaps);
        }
    }
}
