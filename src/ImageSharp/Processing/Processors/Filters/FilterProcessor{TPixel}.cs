// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Filters;

/// <summary>
/// Provides methods that accept a <see cref="ColorMatrix"/> matrix to apply free-form filters to images.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
internal class FilterProcessor<TPixel> : ImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly FilterProcessor definition;

    /// <summary>
    /// Initializes a new instance of the <see cref="FilterProcessor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="definition">The matrix and its input representation.</param>
    /// <param name="source">The source <see cref="Image{TPixel}"/> for the current processor instance.</param>
    /// <param name="sourceRectangle">The source area to process for the current processor instance.</param>
    public FilterProcessor(Configuration configuration, FilterProcessor definition, Image<TPixel> source, Rectangle sourceRectangle)
        : base(configuration, source, sourceRectangle)
        => this.definition = definition;

    /// <inheritdoc/>
    protected override void OnFrameApply(ImageFrame<TPixel> source)
    {
        Rectangle interest = Rectangle.Intersect(this.SourceRectangle, source.Bounds);
        RowOperation operation = new(interest.X, source.PixelBuffer, this.definition, this.Configuration);

        ParallelRowIterator.IterateRows<RowOperation, Vector4>(
            this.Configuration,
            interest,
            in operation);
    }

    /// <summary>
    /// Applies the matrix to a row in the selected alpha representation.
    /// </summary>
    private readonly struct RowOperation : IRowOperation<Vector4>
    {
        private readonly int startX;
        private readonly Buffer2D<TPixel> source;
        private readonly FilterProcessor definition;
        private readonly Configuration configuration;
        private readonly PixelVectorRepresentation representation;

        /// <summary>
        /// Initializes a new instance of the <see cref="RowOperation"/> struct.
        /// </summary>
        /// <param name="startX">The first column to process.</param>
        /// <param name="source">The pixel buffer to update.</param>
        /// <param name="definition">The matrix and its input representation.</param>
        /// <param name="configuration">The configuration that controls RGB companding.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public RowOperation(
            int startX,
            Buffer2D<TPixel> source,
            FilterProcessor definition,
            Configuration configuration)
        {
            this.startX = startX;
            this.source = source;
            this.definition = definition;
            this.configuration = configuration;

            // Select the representation once for the frame. A matrix reads and writes the same units.
            this.representation = definition.PremultiplyAlpha
                ? PixelVectorRepresentation.AssociatedNormalized
                : PixelVectorRepresentation.UnassociatedNormalized;
        }

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.ShortMethod)]
        public int GetRequiredBufferLength(Rectangle bounds)
            => bounds.Width;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.ShortMethod)]
        public void Invoke(int y, Span<Vector4> span)
        {
            Span<TPixel> rowSpan = this.source.DangerousGetRowSpan(y).Slice(this.startX, span.Length);
            PixelOperations<TPixel> pixelOperations = PixelOperations<TPixel>.Instance;

            // Pixel operations apply the transfer curve before they associate the components.
            pixelOperations.ToVector4(this.configuration, rowSpan, span, this.representation);

            ColorNumerics.Transform(span, this.definition.Matrix);

            // Convert the result back to the alpha representation of the destination pixel.
            pixelOperations.FromVector4(this.configuration, span, rowSpan, this.representation);
        }
    }
}
