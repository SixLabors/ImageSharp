// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

/// <summary>
/// Implements resizing of images using various resamplers.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
internal class ResizeProcessor<TPixel> : TransformProcessor<TPixel>, IResamplingTransformImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly ResizeOptions options;
    private readonly int destinationWidth;
    private readonly int destinationHeight;
    private readonly IResampler resampler;
    private readonly Rectangle destinationRectangle;
    private Image<TPixel>? destination;
    private readonly Matrix4x4 transformMatrix;

    public ResizeProcessor(Configuration configuration, ResizeProcessor definition, Image<TPixel> source, Rectangle sourceRectangle)
        : base(configuration, source, sourceRectangle)
    {
        this.destinationWidth = definition.DestinationWidth;
        this.destinationHeight = definition.DestinationHeight;
        this.destinationRectangle = definition.DestinationRectangle;
        this.options = definition.Options;
        this.resampler = definition.Options.Sampler;

        // Calculate the transform matrix from the resize operation to allow us
        // to update any metadata that represents pixel coordinates in the source image.
        Vector2 scale = new(
            this.destinationRectangle.Width / (float)this.SourceRectangle.Width,
            this.destinationRectangle.Height / (float)this.SourceRectangle.Height);

        this.transformMatrix = new ProjectiveTransformBuilder()
                                    .AppendScale(scale)
                                    .AppendTranslation((PointF)this.destinationRectangle.Location)
                                    .BuildMatrix(sourceRectangle);
    }

    /// <inheritdoc/>
    protected override Size GetDestinationSize() => new(this.destinationWidth, this.destinationHeight);

    /// <inheritdoc/>
    protected override void BeforeImageApply(Image<TPixel> destination)
    {
        this.destination = destination;
        this.resampler.ApplyTransform(this);

        base.BeforeImageApply(destination);
    }

    /// <inheritdoc/>
    protected override void OnFrameApply(ImageFrame<TPixel> source, ImageFrame<TPixel> destination)
    {
        // Everything happens in BeforeImageApply.
    }

    /// <inheritdoc/>
    protected override Matrix4x4 GetTransformMatrix() => this.transformMatrix;

    /// <inheritdoc/>
    public void ApplyTransform<TResampler>(in TResampler sampler)
        where TResampler : struct, IResampler
        => this.ApplyTransformCore<TResampler, TransformSampling.ScalarWeightOperator<TResampler>>(in sampler);

    /// <inheritdoc/>
    public void ApplyVectorizedTransform<TResampler>(in TResampler sampler)
        where TResampler : struct, IVectorizedResampler
        => this.ApplyTransformCore<TResampler, TransformSampling.SimdWeightOperator<TResampler>>(in sampler);

    /// <summary>
    /// Applies the resize transform using the selected weight operator.
    /// </summary>
    /// <typeparam name="TResampler">The resampler type.</typeparam>
    /// <typeparam name="TWeights">The weight operator.</typeparam>
    /// <param name="sampler">The resampler instance.</param>
    private void ApplyTransformCore<TResampler, TWeights>(in TResampler sampler)
        where TResampler : struct, IResampler
        where TWeights : struct, TransformSampling.IWeightOperator<TResampler>
    {
        Configuration configuration = this.Configuration;
        Image<TPixel> source = this.Source;
        Image<TPixel> destination = this.destination!;
        Rectangle sourceRectangle = this.SourceRectangle;
        Rectangle destinationRectangle = this.destinationRectangle;
        bool premultiplyAlpha = this.options.PremultiplyAlpha;
        bool shouldFill = (this.options.Mode == ResizeMode.BoxPad || this.options.Mode == ResizeMode.Pad)
                          && this.options.PadColor != default;
        TPixel fillColor = shouldFill ? this.options.PadColor.ToPixel<TPixel>(configuration) : default;

        // Handle resize dimensions identical to the original
        if (source.Width == destination.Width
            && source.Height == destination.Height
            && sourceRectangle == destinationRectangle)
        {
            for (int i = 0; i < source.Frames.Count; i++)
            {
                ImageFrame<TPixel> sourceFrame = source.Frames[i];
                ImageFrame<TPixel> destinationFrame = destination.Frames[i];

                // The cloned will be blank here copy all the pixel data over
                sourceFrame.PixelBuffer.CopyTo(destinationFrame.PixelBuffer);
            }

            return;
        }

        Rectangle interest = Rectangle.Intersect(destinationRectangle, destination.Bounds);

        if (sampler is NearestNeighborResampler)
        {
            for (int i = 0; i < source.Frames.Count; i++)
            {
                ImageFrame<TPixel> sourceFrame = source.Frames[i];
                ImageFrame<TPixel> destinationFrame = destination.Frames[i];

                if (shouldFill)
                {
                    destinationFrame.Clear(fillColor);
                }

                ResizeNearestNeighborOperation<TPixel> operation = new(
                    sourceRectangle,
                    destinationRectangle,
                    interest,
                    sourceFrame.PixelBuffer,
                    destinationFrame.PixelBuffer);

                ParallelRowIterator.IterateRows(
                    configuration,
                    interest,
                    in operation);
            }

            return;
        }

        // Use the explicit resize option for every frame. Otherwise inherit the processing context.
        bool compand = this.options.Compand ?? configuration.Compand;

        // Since all image frame dimensions have to be the same we can calculate
        // the kernel maps and reuse for all frames.
        // The horizontal kernels start at multiples of 4 pixels, so that the 4-pixel loads of the horizontal operators
        // start on a cache line. The vertical operators convolve MaxDiameter rows from each kernel start, so the vertical
        // kernels keep their exact starts.
        MemoryAllocator allocator = configuration.MemoryAllocator;
        using ResizeKernelMap horizontalKernelMap = ResizeKernelMap.Calculate<TResampler, TWeights>(
            in sampler,
            destinationRectangle.Width,
            sourceRectangle.Width,
            allocator,
            true);

        using ResizeKernelMap verticalKernelMap = ResizeKernelMap.Calculate<TResampler, TWeights>(
            in sampler,
            destinationRectangle.Height,
            sourceRectangle.Height,
            allocator,
            false);

        for (int i = 0; i < source.Frames.Count; i++)
        {
            ImageFrame<TPixel> sourceFrame = source.Frames[i];
            ImageFrame<TPixel> destinationFrame = destination.Frames[i];

            if (shouldFill)
            {
                destinationFrame.Clear(fillColor);
            }

            _ = ResizeWorker<TPixel>.Resample(
                configuration,
                sourceFrame.PixelBuffer.GetRegion(sourceRectangle),
                destinationFrame.PixelBuffer,
                horizontalKernelMap,
                verticalKernelMap,
                interest,
                destinationRectangle.Location,
                premultiplyAlpha,
                compand);
        }
    }
}
