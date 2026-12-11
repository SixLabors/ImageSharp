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

namespace SixLabors.ImageSharp.Processing.Processors.Convolution;

/// <summary>
/// Defines a processor that uses a 2 dimensional matrix to perform convolution against an image.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
internal class ConvolutionProcessor<TPixel> : ImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly ConvolutionOperators.Tap[] taps;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConvolutionProcessor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="kernelXY">The 2D convolution kernel.</param>
    /// <param name="anchor">The zero-based kernel anchor position.</param>
    /// <param name="bias">The scalar bias added to each convolved channel.</param>
    /// <param name="preserveAlpha">Whether the original alpha channel is preserved instead of being convolved.</param>
    /// <param name="source">The source <see cref="Image{TPixel}"/> for the current processor instance.</param>
    /// <param name="sourceRectangle">The source area to process for the current processor instance.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    public ConvolutionProcessor(
        Configuration configuration,
        in DenseMatrix<float> kernelXY,
        Point anchor,
        float bias,
        bool preserveAlpha,
        Image<TPixel> source,
        Rectangle sourceRectangle,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        : base(configuration, source, sourceRectangle)
    {
        this.KernelXY = kernelXY;
        this.Anchor = anchor;
        this.Bias = bias;
        this.PreserveAlpha = preserveAlpha;
        this.BorderWrapModeX = borderWrapModeX;
        this.BorderWrapModeY = borderWrapModeY;
        this.taps = ConvolutionOperators.Tap.Build(kernelXY);
    }

    /// <summary>
    /// Gets the 2D convolution kernel.
    /// </summary>
    public DenseMatrix<float> KernelXY { get; }

    /// <summary>
    /// Gets the zero-based kernel anchor position.
    /// </summary>
    public Point Anchor { get; }

    /// <summary>
    /// Gets the scalar bias added to each convolved channel before packing.
    /// </summary>
    public float Bias { get; }

    /// <summary>
    /// Gets a value indicating whether the original alpha channel is preserved instead of being convolved.
    /// </summary>
    public bool PreserveAlpha { get; }

    /// <summary>
    /// Gets the <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.
    /// </summary>
    public BorderWrappingMode BorderWrapModeX { get; }

    /// <summary>
    /// Gets the <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.
    /// </summary>
    public BorderWrappingMode BorderWrapModeY { get; }

    /// <inheritdoc/>
    protected override void OnFrameApply(ImageFrame<TPixel> source)
    {
        Rectangle interest = Rectangle.Intersect(this.SourceRectangle, source.Bounds);
        if (interest.Width == 0 || interest.Height == 0)
        {
            return;
        }

        // Allocate output sized to interest so source remains read-only for parallel workers without an upfront full-frame copy.
        using Buffer2D<TPixel> targetPixels = this.Configuration.MemoryAllocator.Allocate2D<TPixel>(interest.Size);

        RowIntervalOperation operation = new(
            this.Configuration,
            interest,
            source.PixelBuffer,
            targetPixels,
            this.KernelXY.Columns,
            this.KernelXY.Rows,
            this.taps,
            this.Anchor.X,
            this.Anchor.Y,
            this.Bias,
            this.PreserveAlpha,
            this.BorderWrapModeX,
            this.BorderWrapModeY);

        ParallelRowIterator.IterateRowIntervals<RowIntervalOperation, Vector4>(
            this.Configuration,
            interest,
            in operation);

        ConvolutionRowRingBuffer.CommitTarget(source, targetPixels, interest);
    }

    /// <summary>
    /// Processes a vertical strip of output rows using a sliding ring buffer of padded <see cref="Vector4"/> rows.
    /// </summary>
    private readonly struct RowIntervalOperation : IRowIntervalOperation<Vector4>
    {
        private readonly Configuration configuration;
        private readonly Rectangle bounds;
        private readonly Buffer2D<TPixel> sourcePixels;
        private readonly Buffer2D<TPixel> targetPixels;
        private readonly int kernelHeight;
        private readonly ConvolutionOperators.Tap[] taps;
        private readonly int leftPad;
        private readonly int rightPad;
        private readonly int anchorY;
        private readonly float bias;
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
        /// <param name="kernelWidth">The kernel width.</param>
        /// <param name="kernelHeight">The kernel height.</param>
        /// <param name="taps">The pre-compacted non-zero 2D kernel taps.</param>
        /// <param name="anchorX">The zero-based horizontal kernel anchor.</param>
        /// <param name="anchorY">The zero-based vertical kernel anchor.</param>
        /// <param name="bias">The scalar bias added before packing.</param>
        /// <param name="preserveAlpha">Whether to preserve the original alpha channel.</param>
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
            ConvolutionOperators.Tap[] taps,
            int anchorX,
            int anchorY,
            float bias,
            bool preserveAlpha,
            BorderWrappingMode borderWrapModeX,
            BorderWrappingMode borderWrapModeY)
        {
            this.configuration = configuration;
            this.bounds = bounds;
            this.sourcePixels = sourcePixels;
            this.targetPixels = targetPixels;
            this.kernelHeight = kernelHeight;
            this.taps = taps;
            this.leftPad = anchorX;
            this.rightPad = kernelWidth - 1 - anchorX;
            this.anchorY = anchorY;
            this.bias = bias;
            this.preserveAlpha = preserveAlpha;
            this.borderWrapModeX = borderWrapModeX;
            this.borderWrapModeY = borderWrapModeY;
        }

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.ShortMethod)]
        public int GetRequiredBufferLength(Rectangle bounds)
            => (this.kernelHeight * (bounds.Width + this.leftPad + this.rightPad)) + bounds.Width;

        /// <inheritdoc/>
        public void Invoke(in RowInterval rows, Span<Vector4> buffer)
        {
            int boundsY = this.bounds.Y;
            int width = this.bounds.Width;
            int kernelHeight = this.kernelHeight;
            int ringLength = kernelHeight * (width + this.leftPad + this.rightPad);
            Span<Vector4> targetRow = buffer.Slice(ringLength, width);
            ReadOnlySpan<ConvolutionOperators.Tap> taps = this.taps;

            Span<int> stackSlots = kernelHeight <= 128 ? stackalloc int[kernelHeight * 2] : default;
            using ConvolutionRowRingBuffer ring = new(
                this.configuration.MemoryAllocator,
                buffer,
                stackSlots,
                width,
                kernelHeight,
                this.leftPad,
                this.rightPad);

            // Hoist resolved-tap scratch buffers outside the row loop so Convolve2D performs zero per-row allocations.
            int tapLength = taps.Length;
            using IMemoryOwner<nuint>? rentedOffsets = tapLength > 256 ? this.configuration.MemoryAllocator.Allocate<nuint>(tapLength) : null;
            using IMemoryOwner<float>? rentedWeights = tapLength > 256 ? this.configuration.MemoryAllocator.Allocate<float>(tapLength) : null;
            Span<nuint> tapOffsets = rentedOffsets is not null ? rentedOffsets.Memory.Span : stackalloc nuint[tapLength];
            Span<float> tapWeights = rentedWeights is not null ? rentedWeights.Memory.Span : stackalloc float[tapLength];

            for (int y = rows.Min; y < rows.Max; y++)
            {
                int localY = y - boundsY;

                ring.PopulateRow(
                    this.configuration,
                    this.sourcePixels,
                    this.bounds,
                    localY,
                    this.anchorY,
                    this.preserveAlpha,
                    this.borderWrapModeX,
                    this.borderWrapModeY);

                ConvolutionOperators.Convolve2D(
                    ring.Rows,
                    ring.RowStride,
                    ring.SlotOrder,
                    taps,
                    tapOffsets,
                    tapWeights,
                    targetRow);

                if (this.bias != 0F)
                {
                    if (this.preserveAlpha)
                    {
                        Span<float> targetFloats = MemoryMarshal.Cast<Vector4, float>(targetRow);
                        TensorPrimitives.Add(targetFloats, this.bias, targetFloats);
                    }
                    else
                    {
                        ConvolutionOperators.AddBiasAndClampAlpha(targetRow, this.bias);
                    }
                }

                Span<TPixel> pixelRow = this.targetPixels.DangerousGetRowSpan(localY);

                if (this.preserveAlpha)
                {
                    // Ring slot anchorY already holds the converted unassociated source row for localY.
                    ConvolutionOperators.RestoreAlpha(targetRow, ring.GetAnchorRow(this.anchorY));
                    PixelOperations<TPixel>.Instance.FromUnassociatedScaledVector4Destructive(this.configuration, targetRow, pixelRow);
                }
                else
                {
                    PixelOperations<TPixel>.Instance.FromAssociatedScaledVector4Destructive(this.configuration, targetRow, pixelRow);
                }
            }
        }
    }
}
