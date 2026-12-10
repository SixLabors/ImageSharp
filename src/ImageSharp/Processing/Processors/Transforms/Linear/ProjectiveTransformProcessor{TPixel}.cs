// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

/// <summary>
/// Provides the base methods to perform non-affine transforms on an image.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
internal class ProjectiveTransformProcessor<TPixel> : TransformProcessor<TPixel>, IResamplingTransformImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly Size destinationSize;
    private readonly IResampler resampler;
    private readonly Matrix4x4 transformMatrix;
    private ImageFrame<TPixel>? source;
    private ImageFrame<TPixel>? destination;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProjectiveTransformProcessor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="definition">The <see cref="ProjectiveTransformProcessor"/> defining the processor parameters.</param>
    /// <param name="source">The source <see cref="Image{TPixel}"/> for the current processor instance.</param>
    /// <param name="sourceRectangle">The source area to process for the current processor instance.</param>
    public ProjectiveTransformProcessor(Configuration configuration, ProjectiveTransformProcessor definition, Image<TPixel> source, Rectangle sourceRectangle)
        : base(configuration, source, sourceRectangle)
    {
        this.destinationSize = definition.DestinationSize;
        this.transformMatrix = definition.TransformMatrix;
        this.resampler = definition.Sampler;
    }

    /// <inheritdoc/>
    protected override Size GetDestinationSize() => this.destinationSize;

    /// <inheritdoc/>
    protected override void OnFrameApply(ImageFrame<TPixel> source, ImageFrame<TPixel> destination)
    {
        this.source = source;
        this.destination = destination;
        this.DispatchResampler(this.resampler, this);
    }

    /// <inheritdoc/>
    protected override Matrix4x4 GetTransformMatrix() => this.transformMatrix;

    /// <inheritdoc/>
    public void ApplyTransform<TResampler>(in TResampler sampler)
        where TResampler : struct, IResampler
        => this.ApplyTransformCore<TResampler, TransformSampling.ScalarWeightOperator<TResampler>>(in sampler);

    /// <inheritdoc/>
    internal override void ApplyTransformOperator<TResampler>(in TResampler sampler)
        => this.ApplyTransformCore<TResampler, TransformSampling.SimdWeightOperator<TResampler>>(in sampler);

    /// <summary>
    /// Applies the projective transform with the selected weight operator.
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
        Matrix4x4 matrix = this.transformMatrix;

        // Handle transforms that result in output identical to the original.
        // Degenerate matrices are already handled in the upstream definition.
        if (matrix.Equals(Matrix4x4.Identity))
        {
            // The clone will be blank here copy all the pixel data over
            Rectangle interest = Rectangle.Intersect(this.SourceRectangle, destination.Bounds);
            source.PixelBuffer.GetRegion(interest).CopyTo(destination.PixelBuffer.GetRegion(interest));

            return;
        }

        Rectangle bounds = Rectangle.Intersect(this.SourceRectangle, source.Bounds);
        bool isAffine = TransformUtilities.TryGetAffineTransform(matrix, out Matrix3x2 affine);
        if (sampler is NearestNeighborResampler)
        {
            if (isAffine)
            {
                AffineTransformProcessor<TPixel>.ApplyNearestNeighbor(
                    configuration,
                    source.PixelBuffer,
                    bounds,
                    destination.PixelBuffer,
                    affine);

                return;
            }

            NearestNeighborOperation<TPixel> nnOperation = new(
                source.PixelBuffer,
                bounds,
                destination.PixelBuffer,
                new TransformProjection(matrix));

            ParallelRowIterator.IterateRows(
                configuration,
                destination.Bounds,
                in nnOperation);

            return;
        }

        if (isAffine
            && TransformSampling.TrySampleResizeGrid<TPixel, TResampler, TWeights>(
                configuration,
                source.PixelBuffer,
                bounds,
                destination.PixelBuffer,
                affine,
                in sampler))
        {
            return;
        }

        TransformProjection projection = isAffine ? new TransformProjection(affine) : new TransformProjection(matrix);
        FilteredTransformOperation<TPixel, TResampler, TWeights> operation = new(
            configuration,
            source.PixelBuffer,
            bounds,
            destination.PixelBuffer,
            in sampler,
            projection,
            destination.Bounds);

        ParallelRowIterator.IterateRowIntervals<FilteredTransformOperation<TPixel, TResampler, TWeights>, Vector4>(
            configuration,
            destination.Bounds,
            in operation);
    }
}
