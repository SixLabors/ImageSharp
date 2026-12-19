// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Numerics.Tensors;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing.Processors.Filters;

namespace SixLabors.ImageSharp.Processing.Processors.Convolution;

/// <summary>
/// Defines a processor that detects edges within an image using eight directional two dimensional matrices in a single pass.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
internal class EdgeDetectorCompassProcessor<TPixel> : ImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly ConvolutionOperators.Tap[][] directionTaps;
    private readonly int kernelWidth;
    private readonly int kernelHeight;
    private readonly bool grayscale;
    private readonly BorderWrappingMode borderWrapModeX;
    private readonly BorderWrappingMode borderWrapModeY;

    /// <summary>
    /// Initializes a new instance of the <see cref="EdgeDetectorCompassProcessor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="definition">The <see cref="EdgeDetectorCompassProcessor"/> defining the processor parameters.</param>
    /// <param name="source">The source <see cref="Image{TPixel}"/> for the current processor instance.</param>
    /// <param name="sourceRectangle">The source area to process for the current processor instance.</param>
    public EdgeDetectorCompassProcessor(
        Configuration configuration,
        EdgeDetectorCompassProcessor definition,
        Image<TPixel> source,
        Rectangle sourceRectangle)
        : base(configuration, source, sourceRectangle)
    {
        DenseMatrix<float>[] kernels = definition.Kernel.Flatten();
        this.kernelWidth = kernels[0].Columns;
        this.kernelHeight = kernels[0].Rows;
        this.directionTaps = new ConvolutionOperators.Tap[kernels.Length][];

        for (int i = 0; i < kernels.Length; i++)
        {
            this.directionTaps[i] = ConvolutionOperators.Tap.Build(kernels[i]);
        }

        this.grayscale = definition.Grayscale;
        this.borderWrapModeX = definition.BorderWrapModeX;
        this.borderWrapModeY = definition.BorderWrapModeY;
    }

    /// <inheritdoc/>
    protected override void BeforeImageApply()
    {
        using (IImageProcessor<TPixel> opaque = new OpaqueProcessor<TPixel>(this.Configuration, this.Source, this.SourceRectangle))
        {
            opaque.Execute();
        }

        if (this.grayscale)
        {
            new LuminanceBt709Processor(1F).Execute(this.Configuration, this.Source, this.SourceRectangle);
        }

        base.BeforeImageApply();
    }

    /// <inheritdoc />
    protected override void OnFrameApply(ImageFrame<TPixel> source)
    {
        Rectangle interest = Rectangle.Intersect(this.SourceRectangle, source.Bounds);
        if (interest.Width == 0 || interest.Height == 0)
        {
            return;
        }

        // Evaluate all eight directional kernels in one pass over a single sliding ring buffer, eliminating
        // the eight full-frame clones and seven merge passes previously required.
        using Buffer2D<TPixel> targetPixels = this.Configuration.MemoryAllocator.Allocate2D<TPixel>(interest.Size);

        RowIntervalOperation operation = new(
            this.Configuration,
            interest,
            source.PixelBuffer,
            targetPixels,
            this.kernelWidth,
            this.kernelHeight,
            this.directionTaps,
            this.borderWrapModeX,
            this.borderWrapModeY);

        ParallelRowIterator.IterateRowIntervals<RowIntervalOperation, Vector4>(
            this.Configuration,
            interest,
            in operation);

        ConvolutionRowRingBuffer.CommitTarget(source, targetPixels, interest);
    }

    /// <summary>
    /// Evaluates all compass directions on one vertical strip and stores the per-channel maximum.
    /// </summary>
    private readonly struct RowIntervalOperation : IRowIntervalOperation<Vector4>
    {
        private readonly Configuration configuration;
        private readonly Rectangle bounds;
        private readonly Buffer2D<TPixel> sourcePixels;
        private readonly Buffer2D<TPixel> targetPixels;
        private readonly int kernelHeight;
        private readonly ConvolutionOperators.Tap[][] directionTaps;
        private readonly int leftPad;
        private readonly int rightPad;
        private readonly int anchorY;
        private readonly BorderWrappingMode borderWrapModeX;
        private readonly BorderWrappingMode borderWrapModeY;

        /// <summary>
        /// Initializes a new instance of the <see cref="RowIntervalOperation"/> struct.
        /// </summary>
        /// <param name="configuration">The pixel-conversion configuration.</param>
        /// <param name="bounds">The processing rectangle in frame coordinates.</param>
        /// <param name="sourcePixels">The read-only source pixel buffer.</param>
        /// <param name="targetPixels">The compact output buffer sized to <paramref name="bounds"/>.</param>
        /// <param name="kernelWidth">The shared kernel width.</param>
        /// <param name="kernelHeight">The shared kernel height.</param>
        /// <param name="directionTaps">The pre-compacted non-zero tap arrays for every compass direction.</param>
        /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
        /// <param name="borderWrapModeY">The vertical border wrapping mode.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public RowIntervalOperation(
            Configuration configuration,
            Rectangle bounds,
            Buffer2D<TPixel> sourcePixels,
            Buffer2D<TPixel> targetPixels,
            int kernelWidth,
            int kernelHeight,
            ConvolutionOperators.Tap[][] directionTaps,
            BorderWrappingMode borderWrapModeX,
            BorderWrappingMode borderWrapModeY)
        {
            this.configuration = configuration;
            this.bounds = bounds;
            this.sourcePixels = sourcePixels;
            this.targetPixels = targetPixels;
            this.kernelHeight = kernelHeight;
            this.directionTaps = directionTaps;
            this.leftPad = kernelWidth >> 1;
            this.rightPad = kernelWidth - 1 - this.leftPad;
            this.anchorY = kernelHeight >> 1;
            this.borderWrapModeX = borderWrapModeX;
            this.borderWrapModeY = borderWrapModeY;
        }

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.ShortMethod)]
        public int GetRequiredBufferLength(Rectangle bounds)
            => (this.kernelHeight * (bounds.Width + this.leftPad + this.rightPad)) + (bounds.Width * 2);

        /// <inheritdoc/>
        public void Invoke(in RowInterval rows, Span<Vector4> buffer)
        {
            int boundsY = this.bounds.Y;
            int width = this.bounds.Width;
            int kernelHeight = this.kernelHeight;
            int ringLength = kernelHeight * (width + this.leftPad + this.rightPad);
            Span<Vector4> targetRow = buffer.Slice(ringLength, width);
            Span<Vector4> scratchRow = buffer.Slice(ringLength + width, width);
            Span<float> targetFloats = MemoryMarshal.Cast<Vector4, float>(targetRow);
            ReadOnlySpan<float> scratchFloats = MemoryMarshal.Cast<Vector4, float>(scratchRow);

            Span<int> stackSlots = kernelHeight <= 128 ? stackalloc int[kernelHeight * 2] : default;
            using ConvolutionRowRingBuffer ring = new(
                this.configuration.MemoryAllocator,
                buffer,
                stackSlots,
                width,
                kernelHeight,
                this.leftPad,
                this.rightPad);

            // Hoist resolved-tap scratch buffers outside the row loop across all compass directions.
            int maxTaps = 0;
            for (int d = 0; d < this.directionTaps.Length; d++)
            {
                maxTaps = Math.Max(maxTaps, this.directionTaps[d].Length);
            }

            using IMemoryOwner<nuint>? rentedOffsets = maxTaps > 256 ? this.configuration.MemoryAllocator.Allocate<nuint>(maxTaps) : null;
            using IMemoryOwner<float>? rentedWeights = maxTaps > 256 ? this.configuration.MemoryAllocator.Allocate<float>(maxTaps) : null;
            Span<nuint> tapOffsets = rentedOffsets is not null ? rentedOffsets.Memory.Span : stackalloc nuint[maxTaps];
            Span<float> tapWeights = rentedWeights is not null ? rentedWeights.Memory.Span : stackalloc float[maxTaps];

            for (int y = rows.Min; y < rows.Max; y++)
            {
                int localY = y - boundsY;

                ring.PopulateRow(
                    this.configuration,
                    this.sourcePixels,
                    this.bounds,
                    localY,
                    this.anchorY,
                    true,
                    this.borderWrapModeX,
                    this.borderWrapModeY);

                // Compass responses compare logical unassociated color magnitudes across all directions.
                ConvolutionOperators.Convolve2D(
                    ring.Rows,
                    ring.RowStride,
                    ring.SlotOrder,
                    this.directionTaps[0],
                    tapOffsets,
                    tapWeights,
                    targetRow);

                for (int d = 1; d < this.directionTaps.Length; d++)
                {
                    ConvolutionOperators.Convolve2D(
                        ring.Rows,
                        ring.RowStride,
                        ring.SlotOrder,
                        this.directionTaps[d],
                        tapOffsets,
                        tapWeights,
                        scratchRow);

                    TensorPrimitives.Max(targetFloats, scratchFloats, targetFloats);
                }

                ConvolutionOperators.RestoreAlpha(targetRow, ring.GetAnchorRow(this.anchorY));

                PixelOperations<TPixel>.Instance.FromVector4(
                    this.configuration,
                    targetRow,
                    this.targetPixels.DangerousGetRowSpan(localY),
                    PixelVectorRepresentation.UnassociatedNormalized);
            }
        }
    }
}
