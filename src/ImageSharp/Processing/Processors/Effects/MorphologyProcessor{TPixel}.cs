// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing.Processors.Convolution;

namespace SixLabors.ImageSharp.Processing.Processors.Effects;

/// <summary>
/// Applies separable rectangular erosion or dilation to an image in associated float32 space.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
internal sealed class MorphologyProcessor<TPixel> : ImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MorphologyProcessor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="definition">The <see cref="MorphologyProcessor"/> defining the processor parameters.</param>
    /// <param name="source">The source <see cref="Image{TPixel}"/> for the current processor instance.</param>
    /// <param name="sourceRectangle">The source area to process for the current processor instance.</param>
    public MorphologyProcessor(
        Configuration configuration,
        MorphologyProcessor definition,
        Image<TPixel> source,
        Rectangle sourceRectangle)
        : base(configuration, source, sourceRectangle)
    {
        this.Mode = definition.Mode;
        this.RadiusX = definition.RadiusX;
        this.RadiusY = definition.RadiusY;
        this.BorderWrapModeX = definition.BorderWrapModeX;
        this.BorderWrapModeY = definition.BorderWrapModeY;
    }

    /// <summary>
    /// Gets the morphological operation to apply.
    /// </summary>
    public MorphologyMode Mode { get; }

    /// <summary>
    /// Gets the horizontal neighborhood radius, in pixels.
    /// </summary>
    public int RadiusX { get; }

    /// <summary>
    /// Gets the vertical neighborhood radius, in pixels.
    /// </summary>
    public int RadiusY { get; }

    /// <summary>
    /// Gets the <see cref="BorderWrappingMode"/> used along the X axis.
    /// </summary>
    public BorderWrappingMode BorderWrapModeX { get; }

    /// <summary>
    /// Gets the <see cref="BorderWrappingMode"/> used along the Y axis.
    /// </summary>
    public BorderWrappingMode BorderWrapModeY { get; }

    /// <inheritdoc />
    protected override void OnFrameApply(ImageFrame<TPixel> source)
    {
        Rectangle interest = Rectangle.Intersect(this.SourceRectangle, source.Bounds);
        if (interest.Width == 0 || interest.Height == 0 || (this.RadiusX == 0 && this.RadiusY == 0))
        {
            return;
        }

        // Clamping radius to extent is exact for every BorderWrappingMode (including None, where radius == extent
        // covers every in-bounds pixel plus out-of-bounds zero on both sides) and prevents apron overflow on extreme radii.
        int effectiveRadiusX = Math.Min(this.RadiusX, interest.Width);
        int effectiveRadiusY = Math.Min(this.RadiusY, interest.Height);

        // When radiusY is zero, filter each row horizontally in place without allocating an intermediate 2D plane.
        if (effectiveRadiusY == 0)
        {
            HorizontalInPlaceOperation inPlace = new(
                this.Configuration,
                interest,
                source.PixelBuffer,
                effectiveRadiusX,
                this.Mode,
                this.BorderWrapModeX);

            ParallelRowIterator.IterateRowIntervals<HorizontalInPlaceOperation, Vector4>(
                this.Configuration,
                interest,
                in inPlace);

            return;
        }

        // Store Pass 1 results in a compact associated float32 plane so Pass 2 avoids intermediate TPixel quantization.
        using Buffer2D<Vector4> intermediate = this.Configuration.MemoryAllocator.Allocate2D<Vector4>(interest.Size);

        if (effectiveRadiusX == 0)
        {
            CopyToIntermediateOperation copy = new(this.Configuration, interest, source.PixelBuffer, intermediate);
            ParallelRowIterator.IterateRowIntervals(this.Configuration, interest, in copy);
        }
        else
        {
            HorizontalToIntermediateOperation horizontal = new(
                this.Configuration,
                interest,
                source.PixelBuffer,
                intermediate,
                effectiveRadiusX,
                this.Mode,
                this.BorderWrapModeX);

            ParallelRowIterator.IterateRowIntervals<HorizontalToIntermediateOperation, Vector4>(
                this.Configuration,
                interest,
                in horizontal);
        }

        VerticalToSourceOperation vertical = new(
            this.Configuration,
            interest,
            intermediate,
            source.PixelBuffer,
            effectiveRadiusY,
            this.Mode,
            this.BorderWrapModeY);

        ParallelRowIterator.IterateRowIntervals<VerticalToSourceOperation, Vector4>(
            this.Configuration,
            interest,
            in vertical);
    }

    /// <summary>
    /// Converts source rows directly into the float32 intermediate plane when horizontal filtering is skipped.
    /// </summary>
    private readonly struct CopyToIntermediateOperation : IRowIntervalOperation
    {
        private readonly Configuration configuration;
        private readonly Rectangle bounds;
        private readonly Buffer2D<TPixel> sourcePixels;
        private readonly Buffer2D<Vector4> intermediate;

        /// <summary>
        /// Initializes a new instance of the <see cref="CopyToIntermediateOperation"/> struct.
        /// </summary>
        /// <param name="configuration">The pixel-conversion configuration.</param>
        /// <param name="bounds">The processing rectangle in frame coordinates.</param>
        /// <param name="sourcePixels">The read-only source pixel buffer.</param>
        /// <param name="intermediate">The compact float32 destination buffer.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public CopyToIntermediateOperation(
            Configuration configuration,
            Rectangle bounds,
            Buffer2D<TPixel> sourcePixels,
            Buffer2D<Vector4> intermediate)
        {
            this.configuration = configuration;
            this.bounds = bounds;
            this.sourcePixels = sourcePixels;
            this.intermediate = intermediate;
        }

        /// <inheritdoc />
        public void Invoke(in RowInterval rows)
        {
            int boundsX = this.bounds.X;
            int boundsY = this.bounds.Y;
            int width = this.bounds.Width;
            PixelOperations<TPixel> ops = PixelOperations<TPixel>.Instance;

            for (int y = rows.Min; y < rows.Max; y++)
            {
                ReadOnlySpan<TPixel> sourceRow = this.sourcePixels.DangerousGetRowSpan(y).Slice(boundsX, width);
                Span<Vector4> targetRow = this.intermediate.DangerousGetRowSpan(y - boundsY);
                ops.ToAssociatedScaledVector4(this.configuration, sourceRow, targetRow);
            }
        }
    }

    /// <summary>
    /// Applies horizontal morphological filtering directly back into the source buffer when <c>RadiusY == 0</c>.
    /// </summary>
    private readonly struct HorizontalInPlaceOperation : IRowIntervalOperation<Vector4>
    {
        private readonly Configuration configuration;
        private readonly Rectangle bounds;
        private readonly Buffer2D<TPixel> buffer;
        private readonly int radiusX;
        private readonly MorphologyMode mode;
        private readonly BorderWrappingMode borderWrapModeX;

        /// <summary>
        /// Initializes a new instance of the <see cref="HorizontalInPlaceOperation"/> struct.
        /// </summary>
        /// <param name="configuration">The pixel-conversion configuration.</param>
        /// <param name="bounds">The processing rectangle in frame coordinates.</param>
        /// <param name="buffer">The frame pixel buffer updated in place.</param>
        /// <param name="radiusX">The clamped horizontal neighborhood radius.</param>
        /// <param name="mode">The morphological operation.</param>
        /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public HorizontalInPlaceOperation(
            Configuration configuration,
            Rectangle bounds,
            Buffer2D<TPixel> buffer,
            int radiusX,
            MorphologyMode mode,
            BorderWrappingMode borderWrapModeX)
        {
            this.configuration = configuration;
            this.bounds = bounds;
            this.buffer = buffer;
            this.radiusX = radiusX;
            this.mode = mode;
            this.borderWrapModeX = borderWrapModeX;
        }

        /// <inheritdoc />
        [MethodImpl(InliningOptions.ShortMethod)]
        public int GetRequiredBufferLength(Rectangle bounds) => (2 * bounds.Width) + (2 * this.radiusX);

        /// <inheritdoc />
        public void Invoke(in RowInterval rows, Span<Vector4> scratch)
        {
            int boundsX = this.bounds.X;
            int width = this.bounds.Width;
            int radius = this.radiusX;
            int paddedWidth = width + (2 * radius);
            int windowSize = (2 * radius) + 1;

            // Worker buffer layout: [paddedRow (leftPad | width | rightPad) | targetRow (width)].
            Span<Vector4> paddedRow = scratch[..paddedWidth];
            Span<Vector4> interior = paddedRow.Slice(radius, width);
            Span<Vector4> targetRow = scratch.Slice(paddedWidth, width);
            PixelOperations<TPixel> ops = PixelOperations<TPixel>.Instance;

            for (int y = rows.Min; y < rows.Max; y++)
            {
                Span<TPixel> pixelRow = this.buffer.DangerousGetRowSpan(y).Slice(boundsX, width);
                ops.ToAssociatedScaledVector4(this.configuration, pixelRow, interior);
                ConvolutionBorder.FillHorizontalPadding(paddedRow, width, radius, radius, this.borderWrapModeX);
                MorphologyOperators.FilterHorizontal(paddedRow, targetRow, windowSize, this.mode);
                ops.FromAssociatedScaledVector4Destructive(this.configuration, targetRow, pixelRow);
            }
        }
    }

    /// <summary>
    /// Applies horizontal morphological filtering from the source buffer into the compact float32 intermediate plane.
    /// </summary>
    private readonly struct HorizontalToIntermediateOperation : IRowIntervalOperation<Vector4>
    {
        private readonly Configuration configuration;
        private readonly Rectangle bounds;
        private readonly Buffer2D<TPixel> sourcePixels;
        private readonly Buffer2D<Vector4> intermediate;
        private readonly int radiusX;
        private readonly MorphologyMode mode;
        private readonly BorderWrappingMode borderWrapModeX;

        /// <summary>
        /// Initializes a new instance of the <see cref="HorizontalToIntermediateOperation"/> struct.
        /// </summary>
        /// <param name="configuration">The pixel-conversion configuration.</param>
        /// <param name="bounds">The processing rectangle in frame coordinates.</param>
        /// <param name="sourcePixels">The read-only source pixel buffer.</param>
        /// <param name="intermediate">The compact float32 destination buffer.</param>
        /// <param name="radiusX">The clamped horizontal neighborhood radius.</param>
        /// <param name="mode">The morphological operation.</param>
        /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public HorizontalToIntermediateOperation(
            Configuration configuration,
            Rectangle bounds,
            Buffer2D<TPixel> sourcePixels,
            Buffer2D<Vector4> intermediate,
            int radiusX,
            MorphologyMode mode,
            BorderWrappingMode borderWrapModeX)
        {
            this.configuration = configuration;
            this.bounds = bounds;
            this.sourcePixels = sourcePixels;
            this.intermediate = intermediate;
            this.radiusX = radiusX;
            this.mode = mode;
            this.borderWrapModeX = borderWrapModeX;
        }

        /// <inheritdoc />
        [MethodImpl(InliningOptions.ShortMethod)]
        public int GetRequiredBufferLength(Rectangle bounds) => bounds.Width + (2 * this.radiusX);

        /// <inheritdoc />
        public void Invoke(in RowInterval rows, Span<Vector4> scratch)
        {
            int boundsX = this.bounds.X;
            int boundsY = this.bounds.Y;
            int width = this.bounds.Width;
            int radius = this.radiusX;
            int paddedWidth = width + (2 * radius);
            int windowSize = (2 * radius) + 1;

            Span<Vector4> paddedRow = scratch[..paddedWidth];
            Span<Vector4> interior = paddedRow.Slice(radius, width);
            PixelOperations<TPixel> ops = PixelOperations<TPixel>.Instance;

            for (int y = rows.Min; y < rows.Max; y++)
            {
                ReadOnlySpan<TPixel> pixelRow = this.sourcePixels.DangerousGetRowSpan(y).Slice(boundsX, width);
                Span<Vector4> targetRow = this.intermediate.DangerousGetRowSpan(y - boundsY);
                ops.ToAssociatedScaledVector4(this.configuration, pixelRow, interior);
                ConvolutionBorder.FillHorizontalPadding(paddedRow, width, radius, radius, this.borderWrapModeX);
                MorphologyOperators.FilterHorizontal(paddedRow, targetRow, windowSize, this.mode);
            }
        }
    }

    /// <summary>
    /// Applies vertical morphological filtering from the float32 intermediate plane and packs results back into <c>targetPixels</c>.
    /// </summary>
    private readonly struct VerticalToSourceOperation : IRowIntervalOperation<Vector4>
    {
        private readonly Configuration configuration;
        private readonly Rectangle bounds;
        private readonly Buffer2D<Vector4> intermediate;
        private readonly Buffer2D<TPixel> targetPixels;
        private readonly int radiusY;
        private readonly MorphologyMode mode;
        private readonly BorderWrappingMode borderWrapModeY;

        /// <summary>
        /// Initializes a new instance of the <see cref="VerticalToSourceOperation"/> struct.
        /// </summary>
        /// <param name="configuration">The pixel-conversion configuration.</param>
        /// <param name="bounds">The processing rectangle in frame coordinates.</param>
        /// <param name="intermediate">The compact float32 intermediate buffer from Pass 1.</param>
        /// <param name="targetPixels">The frame pixel buffer updated in place.</param>
        /// <param name="radiusY">The clamped vertical neighborhood radius.</param>
        /// <param name="mode">The morphological operation.</param>
        /// <param name="borderWrapModeY">The vertical border wrapping mode.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public VerticalToSourceOperation(
            Configuration configuration,
            Rectangle bounds,
            Buffer2D<Vector4> intermediate,
            Buffer2D<TPixel> targetPixels,
            int radiusY,
            MorphologyMode mode,
            BorderWrappingMode borderWrapModeY)
        {
            this.configuration = configuration;
            this.bounds = bounds;
            this.intermediate = intermediate;
            this.targetPixels = targetPixels;
            this.radiusY = radiusY;
            this.mode = mode;
            this.borderWrapModeY = borderWrapModeY;
        }

        /// <inheritdoc />
        [MethodImpl(InliningOptions.ShortMethod)]
        public int GetRequiredBufferLength(Rectangle bounds) => bounds.Width;

        /// <inheritdoc />
        public void Invoke(in RowInterval rows, Span<Vector4> scratch)
        {
            int boundsX = this.bounds.X;
            int boundsY = this.bounds.Y;
            int width = this.bounds.Width;
            int height = this.bounds.Height;
            int radius = this.radiusY;
            int windowSize = (2 * radius) + 1;

            Span<Vector4> targetRow = scratch[..width];
            PixelOperations<TPixel> ops = PixelOperations<TPixel>.Instance;

            // Hoist per-worker tap scratch outside the row loop to avoid per-row allocations or stack probes.
            using IMemoryOwner<int>? rentedIndices = windowSize > 256
                ? this.configuration.MemoryAllocator.Allocate<int>(windowSize)
                : null;

            using IMemoryOwner<nuint>? rentedOffsets = windowSize > 256
                ? this.configuration.MemoryAllocator.Allocate<nuint>(windowSize)
                : null;

            Span<int> mappedRows = rentedIndices is not null
                ? rentedIndices.Memory.Span
                : stackalloc int[windowSize];

            Span<nuint> tapOffsets = rentedOffsets is not null
                ? rentedOffsets.Memory.Span
                : stackalloc nuint[windowSize];

            for (int y = rows.Min; y < rows.Max; y++)
            {
                ConvolutionBorder.ResolveVerticalIndices(
                    y - boundsY,
                    height,
                    windowSize,
                    radius,
                    this.borderWrapModeY,
                    mappedRows);

                MorphologyOperators.FilterVertical(
                    this.intermediate,
                    mappedRows,
                    tapOffsets,
                    targetRow,
                    this.mode);

                Span<TPixel> pixelRow = this.targetPixels.DangerousGetRowSpan(y).Slice(boundsX, width);
                ops.FromAssociatedScaledVector4Destructive(this.configuration, targetRow, pixelRow);
            }
        }
    }
}
