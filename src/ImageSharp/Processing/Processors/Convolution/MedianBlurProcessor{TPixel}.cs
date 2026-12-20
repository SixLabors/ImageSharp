// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Convolution;

/// <summary>
/// Applies a median filter using a sliding ring buffer of padded rows and O(K^2) QuickSelect.
/// </summary>
/// <typeparam name="TPixel">The type of pixel format.</typeparam>
internal sealed class MedianBlurProcessor<TPixel> : ImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly MedianBlurProcessor definition;

    /// <summary>
    /// Initializes a new instance of the <see cref="MedianBlurProcessor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="definition">The <see cref="MedianBlurProcessor"/> defining the processor parameters.</param>
    /// <param name="source">The source <see cref="Image{TPixel}"/> for the current processor instance.</param>
    /// <param name="sourceRectangle">The source area to process for the current processor instance.</param>
    public MedianBlurProcessor(Configuration configuration, MedianBlurProcessor definition, Image<TPixel> source, Rectangle sourceRectangle)
        : base(configuration, source, sourceRectangle)
        => this.definition = definition;

    /// <inheritdoc/>
    protected override void OnFrameApply(ImageFrame<TPixel> source)
    {
        Rectangle interest = Rectangle.Intersect(this.SourceRectangle, source.Bounds);
        if (interest.Width == 0 || interest.Height == 0 || this.definition.Radius == 0)
        {
            return;
        }

        using Buffer2D<TPixel> targetPixels = this.Configuration.MemoryAllocator.Allocate2D<TPixel>(interest.Size);

        RowIntervalOperation operation = new(
            this.Configuration,
            interest,
            source.PixelBuffer,
            targetPixels,
            this.definition.Radius,
            this.definition.PreserveAlpha,
            this.definition.BorderWrapModeX,
            this.definition.BorderWrapModeY);

        ParallelRowIterator.IterateRowIntervals<RowIntervalOperation, Vector4>(
            this.Configuration,
            interest,
            in operation);

        ConvolutionRowRingBuffer.CommitTarget(source, targetPixels, interest);
    }

    /// <summary>
    /// Computes per-channel medians across one vertical strip using a shared sliding ring buffer.
    /// </summary>
    private readonly struct RowIntervalOperation : IRowIntervalOperation<Vector4>
    {
        private readonly Configuration configuration;
        private readonly Rectangle bounds;
        private readonly Buffer2D<TPixel> sourcePixels;
        private readonly Buffer2D<TPixel> targetPixels;
        private readonly int radius;
        private readonly bool preserveAlpha;
        private readonly BorderWrappingMode borderWrapModeX;
        private readonly BorderWrappingMode borderWrapModeY;

        /// <summary>
        /// Initializes a new instance of the <see cref="RowIntervalOperation"/> struct.
        /// </summary>
        /// <param name="configuration">The pixel-conversion configuration.</param>
        /// <param name="bounds">The processing rectangle in frame coordinates.</param>
        /// <param name="sourcePixels">The read-only source pixel buffer.</param>
        /// <param name="targetPixels">The compact output buffer sized to <paramref name="bounds"/>.</param>
        /// <param name="radius">The positive median filter radius.</param>
        /// <param name="preserveAlpha">Whether to preserve the original center-pixel alpha.</param>
        /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
        /// <param name="borderWrapModeY">The vertical border wrapping mode.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public RowIntervalOperation(
            Configuration configuration,
            Rectangle bounds,
            Buffer2D<TPixel> sourcePixels,
            Buffer2D<TPixel> targetPixels,
            int radius,
            bool preserveAlpha,
            BorderWrappingMode borderWrapModeX,
            BorderWrappingMode borderWrapModeY)
        {
            this.configuration = configuration;
            this.bounds = bounds;
            this.sourcePixels = sourcePixels;
            this.targetPixels = targetPixels;
            this.radius = radius;
            this.preserveAlpha = preserveAlpha;
            this.borderWrapModeX = borderWrapModeX;
            this.borderWrapModeY = borderWrapModeY;
        }

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.ShortMethod)]
        public int GetRequiredBufferLength(Rectangle bounds)
        {
            int kernelSize = (this.radius * 2) + 1;
            return (kernelSize * (bounds.Width + (this.radius * 2))) + bounds.Width;
        }

        /// <inheritdoc/>
        public void Invoke(in RowInterval rows, Span<Vector4> buffer)
        {
            int boundsY = this.bounds.Y;
            int width = this.bounds.Width;
            int radius = this.radius;
            int kernelSize = (radius * 2) + 1;
            int windowCount = kernelSize * kernelSize;
            int rowStride = width + (radius * 2);
            int ringLength = kernelSize * rowStride;
            Span<Vector4> targetRow = buffer.Slice(ringLength, width);

            // Median filtering ranks each channel independently in unassociated space.
            // Keep channel scratch buffers on the stack up to 512 floats (2 KB, radii up to 5 for 4 channels);
            // allocate via MemoryAllocator for larger windows.
            int channelCount = this.preserveAlpha ? 3 : 4;
            int scratchLength = windowCount * channelCount;
            using IMemoryOwner<float>? rentedChannels = scratchLength > 512
                ? this.configuration.MemoryAllocator.Allocate<float>(scratchLength)
                : null;

            Span<float> channelStorage = rentedChannels is not null
                ? rentedChannels.Memory.Span
                : stackalloc float[scratchLength];

            Span<float> rChannel = channelStorage[..windowCount];
            Span<float> gChannel = channelStorage.Slice(windowCount, windowCount);
            Span<float> bChannel = channelStorage.Slice(windowCount * 2, windowCount);
            Span<float> aChannel = this.preserveAlpha ? default : channelStorage.Slice(windowCount * 3, windowCount);

            // The ring uses two indices for each of at most 63 rows.
            InlineArray128<int> stackSlots = default;
            using ConvolutionRowRingBuffer ring = new(
                this.configuration.MemoryAllocator,
                buffer,
                stackSlots,
                width,
                kernelSize,
                radius,
                radius);

            for (int y = rows.Min; y < rows.Max; y++)
            {
                int localY = y - boundsY;

                ring.PopulateRow(
                    this.configuration,
                    this.sourcePixels,
                    this.bounds,
                    localY,
                    radius,
                    true,
                    this.borderWrapModeX,
                    this.borderWrapModeY);

                MedianBlurProcessor.FilterRow(
                    ring.Rows,
                    ring.RowStride,
                    ring.SlotOrder,
                    ring.GetAnchorRow(radius),
                    kernelSize,
                    this.preserveAlpha,
                    rChannel,
                    gChannel,
                    bChannel,
                    aChannel,
                    targetRow);

                PixelOperations<TPixel>.Instance.FromVector4(
                    this.configuration,
                    targetRow,
                    this.targetPixels.DangerousGetRowSpan(localY),
                    PixelVectorRepresentation.UnassociatedNormalized);
            }
        }
    }
}
