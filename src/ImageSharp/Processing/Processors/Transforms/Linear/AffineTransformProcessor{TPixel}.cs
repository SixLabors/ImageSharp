// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing.Processors.Convolution;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

/// <summary>
/// Provides the base methods to perform affine transforms on an image.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
internal class AffineTransformProcessor<TPixel> : TransformProcessor<TPixel>, IResamplingTransformImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly TransformBounds bounds;
    private readonly Size destinationSize;
    private readonly Matrix3x2 transformMatrix;
    private readonly Matrix4x4 transformMatrix4x4;
    private readonly IResampler resampler;
    private readonly BorderWrappingMode borderWrapModeX;
    private readonly BorderWrappingMode borderWrapModeY;
    private ImageFrame<TPixel>? source;
    private ImageFrame<TPixel>? destination;

    /// <summary>
    /// Initializes a new instance of the <see cref="AffineTransformProcessor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="definition">The <see cref="AffineTransformProcessor"/> defining the processor parameters.</param>
    /// <param name="source">The source <see cref="Image{TPixel}"/> for the current processor instance.</param>
    /// <param name="sourceRectangle">The source area to process for the current processor instance.</param>
    public AffineTransformProcessor(
        Configuration configuration,
        AffineTransformProcessor definition,
        Image<TPixel> source,
        TransformBounds sourceRectangle)
        : base(configuration, source, sourceRectangle.Pixels)
    {
        this.bounds = sourceRectangle;
        this.destinationSize = definition.DestinationSize;
        this.transformMatrix = definition.TransformMatrix;
        this.transformMatrix4x4 = new Matrix4x4(this.transformMatrix);
        this.resampler = definition.Sampler;
        this.borderWrapModeX = definition.BorderWrapModeX;
        this.borderWrapModeY = definition.BorderWrapModeY;
    }

    /// <inheritdoc/>
    protected override Size GetDestinationSize() => this.destinationSize;

    /// <inheritdoc/>
    protected override void OnFrameApply(ImageFrame<TPixel> source, ImageFrame<TPixel> destination)
    {
        this.source = source;
        this.destination = destination;
        this.resampler.ApplyTransform(this);
    }

    /// <inheritdoc/>
    protected override Matrix4x4 GetTransformMatrix() => this.transformMatrix4x4;

    /// <summary>
    /// Applies a nearest-neighbor affine transform. Projective transforms with an affine image plane use this path.
    /// </summary>
    /// <param name="configuration">The processing configuration.</param>
    /// <param name="source">The source pixels.</param>
    /// <param name="bounds">The source rectangle to sample.</param>
    /// <param name="destination">The destination pixels.</param>
    /// <param name="matrix">The transform from source edges to destination edges.</param>
    /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
    /// <param name="borderWrapModeY">The vertical border wrapping mode.</param>
    public static void ApplyNearestNeighbor(
        Configuration configuration,
        Buffer2D<TPixel> source,
        in TransformBounds bounds,
        Buffer2D<TPixel> destination,
        Matrix3x2 matrix,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
    {
        Rectangle destinationBounds = destination.Bounds;
        if (bounds.IsAligned && TransformUtilities.TryGetResizeGrid(matrix, bounds.Pixels, out Rectangle target)
            && ((borderWrapModeX == BorderWrappingMode.None && borderWrapModeY == BorderWrappingMode.None)
                || target.Contains(destinationBounds)))
        {
            Rectangle interest = Rectangle.Intersect(target, destinationBounds);
            if (interest.Width > 0 && interest.Height > 0)
            {
                // Clipping limits the pixels to write. The full grid still defines their source positions.
                ResizeNearestNeighborOperation<TPixel> gridOperation = new(bounds.Pixels, target, interest, source, destination);
                ParallelRowIterator.IterateRows(configuration, interest, in gridOperation);
            }

            return;
        }

        NearestNeighborOperation<TPixel> operation = new(
            source,
            bounds,
            destination,
            new TransformProjection(matrix),
            borderWrapModeX,
            borderWrapModeY);

        ParallelRowIterator.IterateRows(configuration, destinationBounds, in operation);
    }

    /// <inheritdoc/>
    public void ApplyTransform<TResampler>(in TResampler sampler)
        where TResampler : struct, IResampler
        => this.ApplyTransformCore<TResampler, TransformSampling.ScalarWeightOperator<TResampler>>(in sampler);

    /// <inheritdoc/>
    public void ApplyVectorizedTransform<TResampler>(in TResampler sampler)
        where TResampler : struct, IVectorizedResampler
        => this.ApplyTransformCore<TResampler, TransformSampling.SimdWeightOperator<TResampler>>(in sampler);

    /// <summary>
    /// Applies the affine transform with the selected weight operator.
    /// </summary>
    /// <typeparam name="TResampler">The resampler type.</typeparam>
    /// <typeparam name="TWeights">The weight operator.</typeparam>
    /// <param name="sampler">The resampler instance.</param>
    private void ApplyTransformCore<TResampler, TWeights>(in TResampler sampler)
        where TResampler : struct, IResampler
        where TWeights : struct, TransformSampling.IWeightOperator<TResampler>
    {
        Configuration configuration = this.Configuration;
        ImageFrame<TPixel> source = this.source!;
        ImageFrame<TPixel> destination = this.destination!;
        Matrix3x2 matrix = this.transformMatrix;
        BorderWrappingMode wrapX = this.borderWrapModeX;
        BorderWrappingMode wrapY = this.borderWrapModeY;
        bool noWrap = wrapX == BorderWrappingMode.None && wrapY == BorderWrappingMode.None;

        Rectangle bounds = this.SourceRectangle;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        // Handle transforms that result in output identical to the original.
        // Degenerate matrices are already handled in the upstream definition.
        if (this.bounds.IsAligned && matrix.Equals(Matrix3x2.Identity) && (noWrap || bounds.Contains(destination.Bounds)))
        {
            // The clone will be blank here copy all the pixel data over
            Rectangle interest = Rectangle.Intersect(this.SourceRectangle, destination.Bounds);
            source.PixelBuffer.GetRegion(interest).CopyTo(destination.PixelBuffer.GetRegion(interest));

            return;
        }

        if (sampler is NearestNeighborResampler)
        {
            ApplyNearestNeighbor(
                configuration,
                source.PixelBuffer,
                this.bounds,
                destination.PixelBuffer,
                matrix,
                wrapX,
                wrapY);

            return;
        }

        if (noWrap && this.bounds.IsAligned
            && TransformSampling.TrySampleResizeGrid<TPixel, TResampler, TWeights>(
                configuration,
                source.PixelBuffer,
                bounds,
                destination.PixelBuffer,
                matrix,
                in sampler))
        {
            return;
        }

        FilteredTransformOperation<TPixel, TResampler, TWeights> operation = new(
            configuration,
            source.PixelBuffer,
            this.bounds,
            destination.PixelBuffer,
            in sampler,
            new TransformProjection(matrix),
            destination.Bounds,
            wrapX,
            wrapY,
            default);

        ParallelRowIterator.IterateRowIntervals<FilteredTransformOperation<TPixel, TResampler, TWeights>, Vector4>(
            configuration,
            destination.Bounds,
            in operation);
    }
}
