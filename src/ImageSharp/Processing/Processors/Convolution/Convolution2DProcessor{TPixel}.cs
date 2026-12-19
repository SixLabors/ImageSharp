// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Convolution;

/// <summary>
/// Defines a processor that uses two 2D gradient matrices to compute Euclidean edge magnitude against an image.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
internal class Convolution2DProcessor<TPixel> : ImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly ConvolutionOperators.Tap[] tapsX;
    private readonly ConvolutionOperators.Tap[] tapsY;

    /// <summary>
    /// Initializes a new instance of the <see cref="Convolution2DProcessor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="kernelX">The horizontal gradient operator.</param>
    /// <param name="kernelY">The vertical gradient operator.</param>
    /// <param name="preserveAlpha">Whether the original alpha channel is preserved instead of being convolved.</param>
    /// <param name="source">The source <see cref="Image{TPixel}"/> for the current processor instance.</param>
    /// <param name="sourceRectangle">The source area to process for the current processor instance.</param>
    public Convolution2DProcessor(
        Configuration configuration,
        in DenseMatrix<float> kernelX,
        in DenseMatrix<float> kernelY,
        bool preserveAlpha,
        Image<TPixel> source,
        Rectangle sourceRectangle)
        : this(
            configuration,
            in kernelX,
            in kernelY,
            preserveAlpha,
            source,
            sourceRectangle,
            BorderWrappingMode.Repeat,
            BorderWrappingMode.Repeat)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Convolution2DProcessor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="kernelX">The horizontal gradient operator.</param>
    /// <param name="kernelY">The vertical gradient operator.</param>
    /// <param name="preserveAlpha">Whether the original alpha channel is preserved instead of being convolved.</param>
    /// <param name="source">The source <see cref="Image{TPixel}"/> for the current processor instance.</param>
    /// <param name="sourceRectangle">The source area to process for the current processor instance.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    public Convolution2DProcessor(
        Configuration configuration,
        in DenseMatrix<float> kernelX,
        in DenseMatrix<float> kernelY,
        bool preserveAlpha,
        Image<TPixel> source,
        Rectangle sourceRectangle,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        : base(configuration, source, sourceRectangle)
    {
        Guard.IsTrue(kernelX.Size.Equals(kernelY.Size), $"{nameof(kernelX)} {nameof(kernelY)}", "Kernel sizes must be the same.");

        this.KernelX = kernelX;
        this.KernelY = kernelY;
        this.PreserveAlpha = preserveAlpha;
        this.BorderWrapModeX = borderWrapModeX;
        this.BorderWrapModeY = borderWrapModeY;
        this.tapsX = ConvolutionOperators.Tap.Build(kernelX);
        this.tapsY = ConvolutionOperators.Tap.Build(kernelY);
    }

    /// <summary>
    /// Gets the horizontal convolution kernel.
    /// </summary>
    public DenseMatrix<float> KernelX { get; }

    /// <summary>
    /// Gets the vertical convolution kernel.
    /// </summary>
    public DenseMatrix<float> KernelY { get; }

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

        using Buffer2D<TPixel> targetPixels = this.Configuration.MemoryAllocator.Allocate2D<TPixel>(interest.Size);

        // Each worker strip maintains its own sliding ring buffer, eliminating the redundant row conversions
        // and cache contention that previously forced sequential execution (#3111).
        RowIntervalOperation operation = new(
            this.Configuration,
            interest,
            source.PixelBuffer,
            targetPixels,
            this.KernelX.Columns,
            this.KernelX.Rows,
            this.tapsX,
            this.tapsY,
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
    /// Fused SIMD magnitude operator: <c>Sqrt(gx * gx + gy * gy)</c>.
    /// </summary>
    private readonly struct MagnitudeOperator : ConvolutionOperators.IBinaryOperator<byte>
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<float> gy, Vector128<float> gx, in byte unused)
            => Vector128.Sqrt(Vector128.MultiplyAddEstimate(gx, gx, gy * gy));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<float> gy, Vector256<float> gx, in byte unused)
            => Vector256.Sqrt(Vector256.MultiplyAddEstimate(gx, gx, gy * gy));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<float> gy, Vector512<float> gx, in byte unused)
            => Vector512.Sqrt(Vector512.MultiplyAddEstimate(gx, gx, gy * gy));
    }

    /// <summary>
    /// Processes a vertical strip of output rows for dual orthogonal 2D kernels.
    /// </summary>
    private readonly struct RowIntervalOperation : IRowIntervalOperation<Vector4>
    {
        private readonly Configuration configuration;
        private readonly Rectangle bounds;
        private readonly Buffer2D<TPixel> sourcePixels;
        private readonly Buffer2D<TPixel> targetPixels;
        private readonly int kernelHeight;
        private readonly ConvolutionOperators.Tap[] tapsX;
        private readonly ConvolutionOperators.Tap[] tapsY;
        private readonly int leftPad;
        private readonly int rightPad;
        private readonly int anchorY;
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
        /// <param name="kernelWidth">The shared kernel width.</param>
        /// <param name="kernelHeight">The shared kernel height.</param>
        /// <param name="tapsX">The non-zero taps for the horizontal gradient kernel.</param>
        /// <param name="tapsY">The non-zero taps for the vertical gradient kernel.</param>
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
            ConvolutionOperators.Tap[] tapsX,
            ConvolutionOperators.Tap[] tapsY,
            bool preserveAlpha,
            BorderWrappingMode borderWrapModeX,
            BorderWrappingMode borderWrapModeY)
        {
            this.configuration = configuration;
            this.bounds = bounds;
            this.sourcePixels = sourcePixels;
            this.targetPixels = targetPixels;
            this.kernelHeight = kernelHeight;
            this.tapsX = tapsX;
            this.tapsY = tapsY;
            this.leftPad = kernelWidth >> 1;
            this.rightPad = kernelWidth - 1 - this.leftPad;
            this.anchorY = kernelHeight >> 1;
            this.preserveAlpha = preserveAlpha;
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
            ReadOnlySpan<ConvolutionOperators.Tap> tapsX = this.tapsX;
            ReadOnlySpan<ConvolutionOperators.Tap> tapsY = this.tapsY;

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
            int maxTaps = Math.Max(tapsX.Length, tapsY.Length);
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
                    this.preserveAlpha,
                    this.borderWrapModeX,
                    this.borderWrapModeY);

                // Compute horizontal gradient (gx) into targetRow and vertical gradient (gy) into scratchRow,
                // then fuse Sqrt(gx * gx + gy * gy) back into targetRow in one SIMD pass.
                ConvolutionOperators.Convolve2D(
                    ring.Rows,
                    ring.RowStride,
                    ring.SlotOrder,
                    tapsX,
                    tapOffsets,
                    tapWeights,
                    targetRow);

                ConvolutionOperators.Convolve2D(
                    ring.Rows,
                    ring.RowStride,
                    ring.SlotOrder,
                    tapsY,
                    tapOffsets,
                    tapWeights,
                    scratchRow);

                ConvolutionOperators.InvokeBinary<MagnitudeOperator, byte>(scratchRow, targetRow, 0);

                Span<TPixel> pixelRow = this.targetPixels.DangerousGetRowSpan(localY);

                if (this.preserveAlpha)
                {
                    ConvolutionOperators.RestoreAlpha(targetRow, ring.GetAnchorRow(this.anchorY));
                    PixelOperations<TPixel>.Instance.FromVector4(this.configuration, targetRow, pixelRow, PixelVectorRepresentation.UnassociatedNormalized);
                }
                else
                {
                    // Independent color and alpha gradient magnitudes can produce RGB greater than alpha.
                    // Restore the associated-vector invariant before packing.
                    Numerics.ClampRgbToAlpha(targetRow);
                    PixelOperations<TPixel>.Instance.FromVector4(this.configuration, targetRow, pixelRow, PixelVectorRepresentation.AssociatedNormalized);
                }
            }
        }
    }
}
