// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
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

    public void ApplyTransform<TResampler>(in TResampler sampler)
        where TResampler : struct, IResampler
    {
        Configuration configuration = this.Configuration;
        Image<TPixel> source = this.Source;
        Image<TPixel> destination = this.destination!;
        Rectangle sourceRectangle = this.SourceRectangle;
        Rectangle destinationRectangle = this.destinationRectangle;
        bool compand = this.options.Compand;
        bool premultiplyAlpha = this.options.PremultiplyAlpha;
        TPixel fillColor = this.options.PadColor.ToPixel<TPixel>();
        bool shouldFill = (this.options.Mode == ResizeMode.BoxPad || this.options.Mode == ResizeMode.Pad)
                          && this.options.PadColor != default;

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

                NNRowOperation operation = new(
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

        // Since all image frame dimensions have to be the same we can calculate
        // the kernel maps and reuse for all frames.
        // The horizontal kernels start at multiples of 4 pixels, so that the 4-pixel loads of the horizontal operators
        // start on a cache line. The vertical operators convolve MaxDiameter rows from each kernel start, so the vertical
        // kernels keep their exact starts.
        MemoryAllocator allocator = configuration.MemoryAllocator;
        using ResizeKernelMap horizontalKernelMap = ResizeKernelMap.Calculate(
            in sampler,
            destinationRectangle.Width,
            sourceRectangle.Width,
            allocator,
            true);

        using ResizeKernelMap verticalKernelMap = ResizeKernelMap.Calculate(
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

            ApplyResizeFrameTransform(
                configuration,
                sourceFrame,
                destinationFrame,
                horizontalKernelMap,
                verticalKernelMap,
                sourceRectangle,
                destinationRectangle,
                interest,
                compand,
                premultiplyAlpha);
        }
    }

    private static void ApplyResizeFrameTransform(
        Configuration configuration,
        ImageFrame<TPixel> source,
        ImageFrame<TPixel> destination,
        ResizeKernelMap horizontalKernelMap,
        ResizeKernelMap verticalKernelMap,
        Rectangle sourceRectangle,
        Rectangle destinationRectangle,
        Rectangle interest,
        bool compand,
        bool premultiplyAlpha)
    {
        Buffer2DRegion<TPixel> sourceRegion = source.PixelBuffer.GetRegion(sourceRectangle);

        // Resampling uses normalized vectors and interpolates them in the alpha representation selected by the processor options.
        // To reintroduce parallel processing, we would launch multiple workers
        // for different row intervals of the image.
        using ResizeWorker<TPixel> worker = new(
            configuration,
            sourceRegion,
            compand,
            premultiplyAlpha,
            horizontalKernelMap,
            verticalKernelMap,
            interest,
            destinationRectangle.Location);

        worker.Initialize();

        RowInterval workingInterval = new(interest.Top, interest.Bottom);
        worker.FillDestinationPixels(workingInterval, destination.PixelBuffer);
    }

    private readonly struct NNRowOperation : IRowOperation
    {
        private readonly Rectangle sourceBounds;
        private readonly Rectangle destinationBounds;
        private readonly Rectangle interest;
        private readonly int firstSourceColumn;
        private readonly long firstColumnRemainder;
        private readonly int columnStep;
        private readonly long columnRemainderStep;
        private readonly long columnDivisor;
        private readonly Buffer2D<TPixel> source;
        private readonly Buffer2D<TPixel> destination;

        /// <summary>
        /// Initializes a new instance of the <see cref="NNRowOperation"/> struct.
        /// </summary>
        /// <param name="sourceBounds">The source rectangle.</param>
        /// <param name="destinationBounds">The destination rectangle before clipping.</param>
        /// <param name="interest">The destination rectangle after clipping.</param>
        /// <param name="source">The source pixels.</param>
        /// <param name="destination">The destination pixels.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public NNRowOperation(
            Rectangle sourceBounds,
            Rectangle destinationBounds,
            Rectangle interest,
            Buffer2D<TPixel> source,
            Buffer2D<TPixel> destination)
        {
            this.sourceBounds = sourceBounds;
            this.destinationBounds = destinationBounds;
            this.interest = interest;
            this.source = source;
            this.destination = destination;

            this.firstSourceColumn = sourceBounds.Left + TransformUtilities.GetNearestNeighborIndex(
                interest.Left - destinationBounds.Left,
                sourceBounds.Width,
                destinationBounds.Width,
                out this.firstColumnRemainder);

            // Each output column adds twice the source width to the numerator.
            // Split that step into a whole index and a remainder so the pixel loop needs no division.
            this.columnStep = Math.DivRem(sourceBounds.Width, destinationBounds.Width, out int remainder);
            this.columnRemainderStep = 2L * remainder;
            this.columnDivisor = 2L * destinationBounds.Width;
        }

        /// <inheritdoc />
        [MethodImpl(InliningOptions.ShortMethod)]
        public void Invoke(int y)
        {
            int sourceY = this.sourceBounds.Top + TransformUtilities.GetNearestNeighborIndex(
                y - this.destinationBounds.Top,
                this.sourceBounds.Height,
                this.destinationBounds.Height,
                out _);

            int sourceX = this.firstSourceColumn;
            long remainder = this.firstColumnRemainder;
            Span<TPixel> sourceRow = this.source.DangerousGetRowSpan(sourceY);
            Span<TPixel> targetRow = this.destination.DangerousGetRowSpan(y).Slice(this.interest.Left, this.interest.Width);

            for (int i = 0; i < targetRow.Length; i++)
            {
                targetRow[i] = sourceRow[sourceX];
                sourceX += this.columnStep;
                remainder += this.columnRemainderStep;

                // Carry one source column when the remainder reaches the divisor.
                if (remainder >= this.columnDivisor)
                {
                    remainder -= this.columnDivisor;
                    sourceX++;
                }
            }
        }
    }
}
