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
/// Defines a processor that uses two 1D matrices to perform two-pass separable convolution against an image.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
internal class Convolution2PassProcessor<TPixel> : ImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Convolution2PassProcessor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="kernel">The shared 1D convolution kernel for both axes.</param>
    /// <param name="preserveAlpha">Whether the original alpha channel is preserved instead of being convolved.</param>
    /// <param name="source">The source <see cref="Image{TPixel}"/> for the current processor instance.</param>
    /// <param name="sourceRectangle">The source area to process for the current processor instance.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    public Convolution2PassProcessor(
        Configuration configuration,
        float[] kernel,
        bool preserveAlpha,
        Image<TPixel> source,
        Rectangle sourceRectangle,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        : this(
            configuration,
            kernel,
            kernel,
            kernel.Length >> 1,
            kernel.Length >> 1,
            0F,
            preserveAlpha,
            source,
            sourceRectangle,
            borderWrapModeX,
            borderWrapModeY)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Convolution2PassProcessor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="kernelX">The horizontal 1D convolution kernel.</param>
    /// <param name="kernelY">The vertical 1D convolution kernel.</param>
    /// <param name="anchorX">The zero-based horizontal kernel anchor index.</param>
    /// <param name="anchorY">The zero-based vertical kernel anchor index.</param>
    /// <param name="bias">The scalar bias added to convolved channels before packing.</param>
    /// <param name="preserveAlpha">Whether the original alpha channel is preserved instead of being convolved.</param>
    /// <param name="source">The source <see cref="Image{TPixel}"/> for the current processor instance.</param>
    /// <param name="sourceRectangle">The source area to process for the current processor instance.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    /// <param name="unsharpAmount">
    /// When non-zero, applies a 2D unsharp mask (<c>original + unsharpAmount * (original - blurred)</c>) instead of writing the convolved result directly.
    /// </param>
    public Convolution2PassProcessor(
        Configuration configuration,
        float[] kernelX,
        float[] kernelY,
        int anchorX,
        int anchorY,
        float bias,
        bool preserveAlpha,
        Image<TPixel> source,
        Rectangle sourceRectangle,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY,
        float unsharpAmount = 0F)
        : base(configuration, source, sourceRectangle)
    {
        this.KernelX = kernelX;
        this.KernelY = kernelY;
        this.AnchorX = anchorX;
        this.AnchorY = anchorY;
        this.Bias = bias;
        this.PreserveAlpha = preserveAlpha;
        this.BorderWrapModeX = borderWrapModeX;
        this.BorderWrapModeY = borderWrapModeY;
        this.UnsharpAmount = unsharpAmount;
    }

    /// <summary>
    /// Gets the horizontal 1D convolution kernel.
    /// </summary>
    public float[] KernelX { get; }

    /// <summary>
    /// Gets the vertical 1D convolution kernel.
    /// </summary>
    public float[] KernelY { get; }

    /// <summary>
    /// Gets the zero-based horizontal kernel anchor index.
    /// </summary>
    public int AnchorX { get; }

    /// <summary>
    /// Gets the zero-based vertical kernel anchor index.
    /// </summary>
    public int AnchorY { get; }

    /// <summary>
    /// Gets the scalar bias added to convolved channels before packing.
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

    /// <summary>
    /// Gets the optional unsharp-mask strength multiplier.
    /// </summary>
    public float UnsharpAmount { get; }

    /// <inheritdoc/>
    protected override void OnFrameApply(ImageFrame<TPixel> source)
    {
        Rectangle interest = Rectangle.Intersect(this.SourceRectangle, source.Bounds);
        if (interest.Width == 0 || interest.Height == 0)
        {
            return;
        }

        // A length-1 kernel with weight 1 leaves that axis unchanged (and original - blurred == 0 for unsharp mask).
        bool isIdentityX = this.KernelX.Length == 1 && this.KernelX[0] == 1F;
        bool isIdentityY = this.KernelY.Length == 1 && this.KernelY[0] == 1F;

        if (isIdentityX && isIdentityY && this.Bias == 0F)
        {
            return;
        }

        // When the vertical axis is identity, every row depends only on itself and writes straight back to source
        // without allocating an intermediate float plane.
        if (isIdentityY)
        {
            HorizontalInPlaceOperation horizontalOnly = new(
                this.Configuration,
                interest,
                source.PixelBuffer,
                this.KernelX,
                this.AnchorX,
                this.Bias,
                this.PreserveAlpha,
                this.BorderWrapModeX,
                this.UnsharpAmount,
                isIdentityX);

            ParallelRowIterator.IterateRowIntervals<HorizontalInPlaceOperation, Vector4>(
                this.Configuration,
                interest,
                in horizontalOnly);

            return;
        }

        // Keep Pass 1 output in a compact float32 plane sized to interest so Pass 2 avoids TPixel quantization,
        // clamping, and redundant per-tap pixel conversions. source stays unmodified until Pass 2 packs back into it.
        using Buffer2D<Vector4> intermediate = this.Configuration.MemoryAllocator.Allocate2D<Vector4>(interest.Size);

        if (isIdentityX)
        {
            CopyToIntermediateOperation copyOperation = new(
                this.Configuration,
                interest,
                source.PixelBuffer,
                intermediate,
                this.PreserveAlpha);

            ParallelRowIterator.IterateRowIntervals(
                this.Configuration,
                interest,
                in copyOperation);
        }
        else
        {
            HorizontalToIntermediateOperation horizontalOperation = new(
                this.Configuration,
                interest,
                source.PixelBuffer,
                intermediate,
                this.KernelX,
                this.AnchorX,
                this.PreserveAlpha,
                this.BorderWrapModeX);

            ParallelRowIterator.IterateRowIntervals<HorizontalToIntermediateOperation, Vector4>(
                this.Configuration,
                interest,
                in horizontalOperation);
        }

        VerticalToSourceOperation verticalOperation = new(
            this.Configuration,
            interest,
            intermediate,
            source.PixelBuffer,
            this.KernelY,
            this.AnchorY,
            this.Bias,
            this.PreserveAlpha,
            this.BorderWrapModeY,
            this.UnsharpAmount);

        ParallelRowIterator.IterateRowIntervals<VerticalToSourceOperation, Vector4>(
            this.Configuration,
            interest,
            in verticalOperation);
    }

    /// <summary>
    /// Converts source rows directly into the compact float32 intermediate plane when the horizontal kernel is identity, renting no scratch buffer.
    /// </summary>
    private readonly struct CopyToIntermediateOperation : IRowIntervalOperation
    {
        private readonly Configuration configuration;
        private readonly Rectangle bounds;
        private readonly Buffer2D<TPixel> sourcePixels;
        private readonly Buffer2D<Vector4> intermediate;
        private readonly bool preserveAlpha;

        /// <summary>
        /// Initializes a new instance of the <see cref="CopyToIntermediateOperation"/> struct.
        /// </summary>
        /// <param name="configuration">The pixel-conversion configuration.</param>
        /// <param name="bounds">The processing rectangle in frame coordinates.</param>
        /// <param name="sourcePixels">The read-only source pixel buffer.</param>
        /// <param name="intermediate">The compact float32 destination buffer.</param>
        /// <param name="preserveAlpha">Whether to convert to unassociated color (preserving alpha).</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public CopyToIntermediateOperation(
            Configuration configuration,
            Rectangle bounds,
            Buffer2D<TPixel> sourcePixels,
            Buffer2D<Vector4> intermediate,
            bool preserveAlpha)
        {
            this.configuration = configuration;
            this.bounds = bounds;
            this.sourcePixels = sourcePixels;
            this.intermediate = intermediate;
            this.preserveAlpha = preserveAlpha;
        }

        /// <inheritdoc/>
        public void Invoke(in RowInterval rows)
        {
            int boundsX = this.bounds.X;
            int boundsY = this.bounds.Y;
            int width = this.bounds.Width;

            for (int y = rows.Min; y < rows.Max; y++)
            {
                ReadOnlySpan<TPixel> sourceRow = this.sourcePixels.DangerousGetRowSpan(y).Slice(boundsX, width);
                Span<Vector4> dstRow = this.intermediate.DangerousGetRowSpan(y - boundsY)[..width];

                if (this.preserveAlpha)
                {
                    PixelOperations<TPixel>.Instance.ToUnassociatedScaledVector4(this.configuration, sourceRow, dstRow);
                }
                else
                {
                    PixelOperations<TPixel>.Instance.ToAssociatedScaledVector4(this.configuration, sourceRow, dstRow);
                }
            }
        }
    }

    /// <summary>
    /// Converts source rows into the compact float32 intermediate plane with horizontal 1D convolution.
    /// </summary>
    private readonly struct HorizontalToIntermediateOperation : IRowIntervalOperation<Vector4>
    {
        private readonly Configuration configuration;
        private readonly Rectangle bounds;
        private readonly Buffer2D<TPixel> sourcePixels;
        private readonly Buffer2D<Vector4> intermediate;
        private readonly float[] kernelX;
        private readonly int leftPad;
        private readonly int rightPad;
        private readonly bool preserveAlpha;
        private readonly BorderWrappingMode borderWrapModeX;

        /// <summary>
        /// Initializes a new instance of the <see cref="HorizontalToIntermediateOperation"/> struct.
        /// </summary>
        /// <param name="configuration">The pixel-conversion configuration.</param>
        /// <param name="bounds">The processing rectangle in frame coordinates.</param>
        /// <param name="sourcePixels">The read-only source pixel buffer.</param>
        /// <param name="intermediate">The compact float32 destination buffer.</param>
        /// <param name="kernelX">The horizontal 1D kernel weights.</param>
        /// <param name="anchorX">The zero-based horizontal kernel anchor.</param>
        /// <param name="preserveAlpha">Whether to convert to unassociated color (preserving alpha).</param>
        /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public HorizontalToIntermediateOperation(
            Configuration configuration,
            Rectangle bounds,
            Buffer2D<TPixel> sourcePixels,
            Buffer2D<Vector4> intermediate,
            float[] kernelX,
            int anchorX,
            bool preserveAlpha,
            BorderWrappingMode borderWrapModeX)
        {
            this.configuration = configuration;
            this.bounds = bounds;
            this.sourcePixels = sourcePixels;
            this.intermediate = intermediate;
            this.kernelX = kernelX;
            this.leftPad = anchorX;
            this.rightPad = kernelX.Length - 1 - anchorX;
            this.preserveAlpha = preserveAlpha;
            this.borderWrapModeX = borderWrapModeX;
        }

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.ShortMethod)]
        public int GetRequiredBufferLength(Rectangle bounds)
            => bounds.Width + this.leftPad + this.rightPad;

        /// <inheritdoc/>
        public void Invoke(in RowInterval rows, Span<Vector4> buffer)
        {
            int boundsX = this.bounds.X;
            int boundsY = this.bounds.Y;
            int width = this.bounds.Width;
            int leftPad = this.leftPad;
            int rightPad = this.rightPad;
            ReadOnlySpan<float> kernel = this.kernelX;

            // Worker buffer layout: [leftPad | width interior pixels | rightPad].
            Span<Vector4> paddedRow = buffer[..(width + leftPad + rightPad)];
            Span<Vector4> interior = paddedRow.Slice(leftPad, width);

            for (int y = rows.Min; y < rows.Max; y++)
            {
                ReadOnlySpan<TPixel> sourceRow = this.sourcePixels.DangerousGetRowSpan(y).Slice(boundsX, width);

                if (this.preserveAlpha)
                {
                    PixelOperations<TPixel>.Instance.ToUnassociatedScaledVector4(this.configuration, sourceRow, interior);
                }
                else
                {
                    PixelOperations<TPixel>.Instance.ToAssociatedScaledVector4(this.configuration, sourceRow, interior);
                }

                ConvolutionBorder.FillHorizontalPadding(paddedRow, width, leftPad, rightPad, this.borderWrapModeX);
                ConvolutionOperators.ConvolveHorizontal(paddedRow, this.intermediate.DangerousGetRowSpan(y - boundsY)[..width], kernel);
            }
        }
    }

    /// <summary>
    /// Applies horizontal-only 1D convolution in place when the vertical kernel is identity.
    /// </summary>
    private readonly struct HorizontalInPlaceOperation : IRowIntervalOperation<Vector4>
    {
        private readonly Configuration configuration;
        private readonly Rectangle bounds;
        private readonly Buffer2D<TPixel> pixels;
        private readonly float[] kernelX;
        private readonly int leftPad;
        private readonly int rightPad;
        private readonly float bias;
        private readonly bool preserveAlpha;
        private readonly BorderWrappingMode borderWrapModeX;
        private readonly float unsharpAmount;
        private readonly bool isIdentityX;

        /// <summary>
        /// Initializes a new instance of the <see cref="HorizontalInPlaceOperation"/> struct.
        /// </summary>
        /// <param name="configuration">The pixel-conversion configuration.</param>
        /// <param name="bounds">The processing rectangle in frame coordinates.</param>
        /// <param name="pixels">The pixel buffer modified in place.</param>
        /// <param name="kernelX">The horizontal 1D kernel weights.</param>
        /// <param name="anchorX">The zero-based horizontal kernel anchor.</param>
        /// <param name="bias">The scalar bias added before packing.</param>
        /// <param name="preserveAlpha">Whether to preserve the original alpha channel.</param>
        /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
        /// <param name="unsharpAmount">The optional unsharp-mask strength multiplier.</param>
        /// <param name="isIdentityX">Whether the horizontal kernel is identity.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public HorizontalInPlaceOperation(
            Configuration configuration,
            Rectangle bounds,
            Buffer2D<TPixel> pixels,
            float[] kernelX,
            int anchorX,
            float bias,
            bool preserveAlpha,
            BorderWrappingMode borderWrapModeX,
            float unsharpAmount,
            bool isIdentityX)
        {
            this.configuration = configuration;
            this.bounds = bounds;
            this.pixels = pixels;
            this.kernelX = kernelX;
            this.leftPad = anchorX;
            this.rightPad = kernelX.Length - 1 - anchorX;
            this.bias = bias;
            this.preserveAlpha = preserveAlpha;
            this.borderWrapModeX = borderWrapModeX;
            this.unsharpAmount = unsharpAmount;
            this.isIdentityX = isIdentityX;
        }

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.ShortMethod)]
        public int GetRequiredBufferLength(Rectangle bounds)
            => (bounds.Width * 2) + this.leftPad + this.rightPad;

        /// <inheritdoc/>
        public void Invoke(in RowInterval rows, Span<Vector4> buffer)
        {
            int boundsX = this.bounds.X;
            int width = this.bounds.Width;
            int leftPad = this.leftPad;
            int rightPad = this.rightPad;
            int paddedWidth = width + leftPad + rightPad;

            // Worker buffer layout: [paddedRow (leftPad + width + rightPad) | targetRow (width)].
            // Keeping unmodified source pixels in interior avoids a second conversion for unsharp mask and preserveAlpha.
            Span<Vector4> paddedRow = buffer[..paddedWidth];
            Span<Vector4> interior = paddedRow.Slice(leftPad, width);
            Span<Vector4> targetRow = buffer.Slice(paddedWidth, width);
            ReadOnlySpan<float> kernel = this.kernelX;

            for (int y = rows.Min; y < rows.Max; y++)
            {
                Span<TPixel> pixelRow = this.pixels.DangerousGetRowSpan(y).Slice(boundsX, width);

                if (this.preserveAlpha)
                {
                    PixelOperations<TPixel>.Instance.ToUnassociatedScaledVector4(this.configuration, pixelRow, interior);
                }
                else
                {
                    PixelOperations<TPixel>.Instance.ToAssociatedScaledVector4(this.configuration, pixelRow, interior);
                }

                if (this.isIdentityX)
                {
                    interior.CopyTo(targetRow);
                }
                else
                {
                    ConvolutionBorder.FillHorizontalPadding(paddedRow, width, leftPad, rightPad, this.borderWrapModeX);
                    ConvolutionOperators.ConvolveHorizontal(paddedRow, targetRow, kernel);
                }

                if (this.unsharpAmount != 0F)
                {
                    ConvolutionOperators.InvokeBinary<GaussianSharpenProcessor.UnsharpMaskOperator, float>(interior, targetRow, this.unsharpAmount);
                }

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

                if (this.preserveAlpha)
                {
                    ConvolutionOperators.RestoreAlpha(targetRow, interior);
                    PixelOperations<TPixel>.Instance.FromUnassociatedScaledVector4Destructive(this.configuration, targetRow, pixelRow);
                }
                else
                {
                    PixelOperations<TPixel>.Instance.FromAssociatedScaledVector4Destructive(this.configuration, targetRow, pixelRow);
                }
            }
        }
    }

    /// <summary>
    /// Applies vertical 1D convolution from the compact float32 plane and packs results back into <c>targetPixels</c>.
    /// </summary>
    private readonly struct VerticalToSourceOperation : IRowIntervalOperation<Vector4>
    {
        private readonly Configuration configuration;
        private readonly Rectangle bounds;
        private readonly Buffer2D<Vector4> intermediate;
        private readonly Buffer2D<TPixel> targetPixels;
        private readonly float[] kernelY;
        private readonly int anchorY;
        private readonly float bias;
        private readonly bool preserveAlpha;
        private readonly BorderWrappingMode borderWrapModeY;
        private readonly float unsharpAmount;
        private readonly bool useFourRows;

        /// <summary>
        /// Initializes a new instance of the <see cref="VerticalToSourceOperation"/> struct.
        /// </summary>
        /// <param name="configuration">The pixel-conversion configuration.</param>
        /// <param name="bounds">The processing rectangle in frame coordinates.</param>
        /// <param name="intermediate">The compact float32 intermediate buffer from Pass 1.</param>
        /// <param name="targetPixels">The frame pixel buffer updated in place.</param>
        /// <param name="kernelY">The vertical 1D kernel weights.</param>
        /// <param name="anchorY">The zero-based vertical kernel anchor.</param>
        /// <param name="bias">The scalar bias added before packing.</param>
        /// <param name="preserveAlpha">Whether to preserve the original alpha channel.</param>
        /// <param name="borderWrapModeY">The vertical border wrapping mode.</param>
        /// <param name="unsharpAmount">The optional unsharp-mask strength multiplier.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public VerticalToSourceOperation(
            Configuration configuration,
            Rectangle bounds,
            Buffer2D<Vector4> intermediate,
            Buffer2D<TPixel> targetPixels,
            float[] kernelY,
            int anchorY,
            float bias,
            bool preserveAlpha,
            BorderWrappingMode borderWrapModeY,
            float unsharpAmount)
        {
            this.configuration = configuration;
            this.bounds = bounds;
            this.intermediate = intermediate;
            this.targetPixels = targetPixels;
            this.kernelY = kernelY;
            this.anchorY = anchorY;
            this.bias = bias;
            this.preserveAlpha = preserveAlpha;
            this.borderWrapModeY = borderWrapModeY;
            this.unsharpAmount = unsharpAmount;

            // Check once per pass so TryConvolveVertical4 never scans the kernel per 4-row group
            // and sparse vertical kernels with zero weights take ConvolveVertical for exact HDR parity.
            this.useFourRows = kernelY.Length >= 4 && !kernelY.AsSpan().Contains(0F);
        }

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.ShortMethod)]
        public int GetRequiredBufferLength(Rectangle bounds)
        {
            int targetRows = this.useFourRows ? 4 : 1;
            int totalRows = (this.preserveAlpha || this.unsharpAmount != 0F) ? targetRows + 1 : targetRows;
            return bounds.Width * totalRows;
        }

        /// <inheritdoc/>
        public void Invoke(in RowInterval rows, Span<Vector4> buffer)
        {
            int boundsX = this.bounds.X;
            int boundsY = this.bounds.Y;
            int width = this.bounds.Width;
            int height = this.bounds.Height;
            int kernelHeight = this.kernelY.Length;
            ReadOnlySpan<float> kernel = this.kernelY;
            bool useFourRows = this.useFourRows;
            int targetRowSlots = useFourRows ? 4 : 1;

            // Worker buffer layout: [targetRow0..targetRowN (targetRowSlots * width) | optional originalRow (width)].
            Span<Vector4> targetRow0 = buffer[..width];
            bool needsOriginal = this.preserveAlpha || this.unsharpAmount != 0F;
            Span<Vector4> originalRow = needsOriginal ? buffer.Slice(targetRowSlots * width, width) : default;

            // Hoist per-worker tap scratch buffers outside the row loop so ConvolveVertical performs zero per-row
            // stack probes, zeroing loops, or allocator calls. Size index scratch to kernelHeight + 3 for 4-row batching.
            int indexStride = kernelHeight + 3;
            using IMemoryOwner<int>? rentedIndices = kernelHeight > 256
                ? this.configuration.MemoryAllocator.Allocate<int>(indexStride)
                : null;

            using IMemoryOwner<nuint>? rentedOffsets = kernelHeight > 256
                ? this.configuration.MemoryAllocator.Allocate<nuint>(indexStride)
                : null;

            using IMemoryOwner<float>? rentedWeights = kernelHeight > 256
                ? this.configuration.MemoryAllocator.Allocate<float>(kernelHeight)
                : null;

            Span<int> mappedRows4 = rentedIndices is not null
                ? rentedIndices.Memory.Span
                : stackalloc int[indexStride];

            Span<int> mappedRows = mappedRows4[..kernelHeight];

            Span<nuint> tapOffsets4 = rentedOffsets is not null
                ? rentedOffsets.Memory.Span
                : stackalloc nuint[indexStride];

            Span<nuint> tapOffsets = tapOffsets4[..kernelHeight];

            Span<float> tapWeights = rentedWeights is not null
                ? rentedWeights.Memory.Span
                : stackalloc float[kernelHeight];

            int y = rows.Min;

            while (y < rows.Max)
            {
                if (useFourRows && y + 4 <= rows.Max)
                {
                    ConvolutionBorder.ResolveVerticalIndices(
                        y - boundsY,
                        height,
                        indexStride,
                        this.anchorY,
                        this.borderWrapModeY,
                        mappedRows4);

                    Span<Vector4> targetRow1 = buffer.Slice(width, width);
                    Span<Vector4> targetRow2 = buffer.Slice(width * 2, width);
                    Span<Vector4> targetRow3 = buffer.Slice(width * 3, width);

                    if (ConvolutionOperators.TryConvolveVertical4(
                        this.intermediate,
                        mappedRows4,
                        kernel,
                        tapOffsets4,
                        targetRow0,
                        targetRow1,
                        targetRow2,
                        targetRow3,
                        false))
                    {
                        for (int r = 0; r < 4; r++)
                        {
                            this.FinalizeAndPackRow(y + r, boundsX, width, buffer.Slice(r * width, width), originalRow, needsOriginal);
                        }

                        y += 4;
                        continue;
                    }

                    // Fallback reuses mappedRows4[..kernelHeight] already resolved above for row y.
                }
                else
                {
                    ConvolutionBorder.ResolveVerticalIndices(
                        y - boundsY,
                        height,
                        kernelHeight,
                        this.anchorY,
                        this.borderWrapModeY,
                        mappedRows);
                }

                ConvolutionOperators.ConvolveVertical(
                    this.intermediate,
                    mappedRows,
                    kernel,
                    tapOffsets,
                    tapWeights,
                    targetRow0,
                    false);

                this.FinalizeAndPackRow(y, boundsX, width, targetRow0, originalRow, needsOriginal);
                y++;
            }
        }

        /// <summary>
        /// Applies optional unsharp masking, bias, and alpha restoration to one convolved float row,
        /// then packs the result destructively back into <c>targetPixels</c>.
        /// </summary>
        /// <param name="y">The frame row index.</param>
        /// <param name="boundsX">The horizontal start offset of the processing rectangle.</param>
        /// <param name="width">The processing rectangle width.</param>
        /// <param name="targetRow">The convolved float row to finalize and pack.</param>
        /// <param name="originalRow">Scratch span receiving original source pixels when <paramref name="needsOriginal"/> is set.</param>
        /// <param name="needsOriginal">Whether original pixels are required for unsharp masking or alpha preservation.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void FinalizeAndPackRow(
            int y,
            int boundsX,
            int width,
            Span<Vector4> targetRow,
            Span<Vector4> originalRow,
            bool needsOriginal)
        {
            Span<TPixel> pixelRow = this.targetPixels.DangerousGetRowSpan(y).Slice(boundsX, width);

            // targetPixels[y] still holds the unmodified input pixels until packed back at the end of this method.
            if (needsOriginal)
            {
                if (this.preserveAlpha)
                {
                    PixelOperations<TPixel>.Instance.ToUnassociatedScaledVector4(this.configuration, pixelRow, originalRow);
                }
                else
                {
                    PixelOperations<TPixel>.Instance.ToAssociatedScaledVector4(this.configuration, pixelRow, originalRow);
                }

                if (this.unsharpAmount != 0F)
                {
                    ConvolutionOperators.InvokeBinary<GaussianSharpenProcessor.UnsharpMaskOperator, float>(originalRow, targetRow, this.unsharpAmount);
                }
            }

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

            if (this.preserveAlpha)
            {
                ConvolutionOperators.RestoreAlpha(targetRow, originalRow);
                PixelOperations<TPixel>.Instance.FromUnassociatedScaledVector4Destructive(this.configuration, targetRow, pixelRow);
            }
            else
            {
                PixelOperations<TPixel>.Instance.FromAssociatedScaledVector4Destructive(this.configuration, targetRow, pixelRow);
            }
        }
    }
}
