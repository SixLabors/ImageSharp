// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Filters;

/// <summary>
/// Applies per-channel component transfer functions to straight RGBA pixel rows.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
internal sealed class ComponentTransferProcessor<TPixel> : ImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private const int BlockSize = 128;

    private readonly ComponentTransferProcessor definition;

    /// <summary>
    /// Initializes a new instance of the <see cref="ComponentTransferProcessor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="definition">The <see cref="ComponentTransferProcessor"/> defining the channel transfer functions.</param>
    /// <param name="source">The source <see cref="Image{TPixel}"/> for the current processor instance.</param>
    /// <param name="sourceRectangle">The source area to process for the current processor instance.</param>
    public ComponentTransferProcessor(
        Configuration configuration,
        ComponentTransferProcessor definition,
        Image<TPixel> source,
        Rectangle sourceRectangle)
        : base(configuration, source, sourceRectangle)
        => this.definition = definition;

    /// <inheritdoc />
    protected override void OnFrameApply(ImageFrame<TPixel> source)
    {
        ComponentTransferFunction? red = this.definition.Red;
        ComponentTransferFunction? green = this.definition.Green;
        ComponentTransferFunction? blue = this.definition.Blue;
        ComponentTransferFunction? alpha = this.definition.Alpha;

        if (red is null && green is null && blue is null && alpha is null)
        {
            return;
        }

        Rectangle interest = Rectangle.Intersect(this.SourceRectangle, source.Bounds);
        if (interest.IsEmpty)
        {
            return;
        }

        RowOperation operation = new(interest.X, interest.Width, source.PixelBuffer, red, green, blue, alpha, this.Configuration);

        ParallelRowIterator.IterateRows<RowOperation, Vector4>(
            this.Configuration,
            interest,
            in operation);
    }

    /// <summary>
    /// Converts one row to unassociated <see cref="Vector4"/> pixels, applies channel transfers in pooled L1-sized planar blocks,
    /// and packs back to <typeparamref name="TPixel"/>.
    /// </summary>
    private readonly struct RowOperation : IRowOperation<Vector4>
    {
        private readonly int startX;
        private readonly int width;
        private readonly Buffer2D<TPixel> source;
        private readonly ComponentTransferFunction? red;
        private readonly ComponentTransferFunction? green;
        private readonly ComponentTransferFunction? blue;
        private readonly ComponentTransferFunction? alpha;
        private readonly Configuration configuration;

        /// <summary>
        /// Initializes a new instance of the <see cref="RowOperation"/> struct.
        /// </summary>
        /// <param name="startX">The starting column offset within each row.</param>
        /// <param name="width">The number of pixels processed in each row.</param>
        /// <param name="source">The target pixel buffer modified in place.</param>
        /// <param name="red">The red-channel transfer function, or <see langword="null"/> if unchanged.</param>
        /// <param name="green">The green-channel transfer function, or <see langword="null"/> if unchanged.</param>
        /// <param name="blue">The blue-channel transfer function, or <see langword="null"/> if unchanged.</param>
        /// <param name="alpha">The alpha-channel transfer function, or <see langword="null"/> if unchanged.</param>
        /// <param name="configuration">The configuration used for bulk pixel conversions.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public RowOperation(
            int startX,
            int width,
            Buffer2D<TPixel> source,
            ComponentTransferFunction? red,
            ComponentTransferFunction? green,
            ComponentTransferFunction? blue,
            ComponentTransferFunction? alpha,
            Configuration configuration)
        {
            this.startX = startX;
            this.width = width;
            this.source = source;
            this.red = red;
            this.green = green;
            this.blue = blue;
            this.alpha = alpha;
            this.configuration = configuration;
        }

        /// <inheritdoc />
        [MethodImpl(InliningOptions.ShortMethod)]
        public int GetRequiredBufferLength(Rectangle bounds)
            => bounds.Width + Math.Min(BlockSize, bounds.Width);

        /// <inheritdoc />
        [MethodImpl(InliningOptions.ShortMethod)]
        public void Invoke(int y, Span<Vector4> span)
        {
            Span<TPixel> rowSpan = this.source.DangerousGetRowSpan(y).Slice(this.startX, this.width);
            Span<Vector4> pixels = span[..this.width];
            PixelOperations<TPixel> pixelOperations = PixelOperations<TPixel>.Instance;

            // Component transfer operates on straight RGBA channels, so associated storage is unassociated first.
            pixelOperations.ToVector4(this.configuration, rowSpan, pixels, PixelVectorRepresentation.UnassociatedNormalized);

            // Reuse the tail of ParallelRowIterator's pooled buffer as four contiguous planar channel spans
            // (one Vector4 holds 4 floats, so blockSize Vector4s supply 4 * blockSize channel floats with zero stackalloc).
            int blockSize = Math.Min(BlockSize, this.width);
            Span<float> scratch = MemoryMarshal.Cast<Vector4, float>(span.Slice(this.width, blockSize));
            Span<float> redBuffer = scratch[..blockSize];
            Span<float> greenBuffer = scratch.Slice(blockSize, blockSize);
            Span<float> blueBuffer = scratch.Slice(blockSize * 2, blockSize);
            Span<float> alphaBuffer = scratch.Slice(blockSize * 3, blockSize);

            for (int offset = 0; offset < pixels.Length; offset += blockSize)
            {
                int count = Math.Min(blockSize, pixels.Length - offset);
                Span<Vector4> block = pixels.Slice(offset, count);
                Span<float> r = redBuffer[..count];
                Span<float> g = greenBuffer[..count];
                Span<float> b = blueBuffer[..count];
                Span<float> a = alphaBuffer[..count];

                SimdUtils.DeinterleaveFloatPlanes(block, r, g, b, a);

                this.red?.Apply(r);
                this.green?.Apply(g);
                this.blue?.Apply(b);
                this.alpha?.Apply(a);

                SimdUtils.InterleaveFloatPlanes(r, g, b, a, block);
            }

            pixelOperations.FromVector4(this.configuration, pixels, rowSpan, PixelVectorRepresentation.UnassociatedNormalized);
        }
    }
}
