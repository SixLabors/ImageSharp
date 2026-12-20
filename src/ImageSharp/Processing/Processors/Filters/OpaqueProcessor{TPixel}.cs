// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.PixelFormats.Operations;

namespace SixLabors.ImageSharp.Processing.Processors.Filters;

/// <summary>
/// Sets alpha to one before edge detection. The straight color stays the same.
/// </summary>
/// <typeparam name="TPixel">The image pixel format.</typeparam>
internal sealed class OpaqueProcessor<TPixel> : ImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="OpaqueProcessor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The processing configuration.</param>
    /// <param name="source">The image to update.</param>
    /// <param name="sourceRectangle">The region to make opaque.</param>
    public OpaqueProcessor(
        Configuration configuration,
        Image<TPixel> source,
        Rectangle sourceRectangle)
        : base(configuration, source, sourceRectangle)
    {
    }

    /// <inheritdoc/>
    protected override void OnFrameApply(ImageFrame<TPixel> source)
    {
        PixelTypeInfo info = PixelOperations<TPixel>.PixelInfo;
        if (info.AlphaRepresentation == PixelAlphaRepresentation.None)
        {
            return;
        }

        Rectangle interest = Rectangle.Intersect(this.SourceRectangle, source.Bounds);
        OpaqueRowOperation operation = new(this.Configuration, source.PixelBuffer, interest);

        // A float has 24 bits of precision. Wider straight integer channels can lose low bits during a conversion to float.
        int precision = info.ComponentInfo?.GetMaximumComponentPrecision() ?? info.BitsPerPixel;
        bool preserveColor = info.AlphaRepresentation == PixelAlphaRepresentation.Unassociated && precision > 24;

        // For associated integers, the new color code is the stored color code times the maximum code divided by alpha.
        // The product can need twice the component precision. Early rounding can change which integer lies nearest to the result.
        bool scaleExactly = info.AlphaRepresentation == PixelAlphaRepresentation.Associated &&
            PixelOperations<TPixel>.Instance.Unsigned is not null &&
            precision * 2 > 24;

        if (preserveColor || scaleExactly)
        {
            ParallelRowIterator.IterateRows(this.Configuration, interest, in operation);
            return;
        }

        ParallelRowIterator.IterateRows<OpaqueRowOperation, Vector4>(this.Configuration, interest, in operation);
    }

    /// <summary>
    /// Replaces alpha in the selected columns of one row.
    /// </summary>
    private readonly struct OpaqueRowOperation : IRowOperation, IRowOperation<Vector4>
    {
        private readonly Configuration configuration;
        private readonly Buffer2D<TPixel> target;
        private readonly Rectangle bounds;

        /// <summary>
        /// Initializes a new instance of the <see cref="OpaqueRowOperation"/> struct.
        /// </summary>
        /// <param name="configuration">The processing configuration.</param>
        /// <param name="target">The pixels to update.</param>
        /// <param name="bounds">The part of the frame to update.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public OpaqueRowOperation(
            Configuration configuration,
            Buffer2D<TPixel> target,
            Rectangle bounds)
        {
            this.configuration = configuration;
            this.target = target;
            this.bounds = bounds;
        }

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.ShortMethod)]
        public int GetRequiredBufferLength(Rectangle bounds)
            => bounds.Width;

        /// <inheritdoc/>
        public void Invoke(int y)
        {
            Span<TPixel> row = this.target.DangerousGetRowSpan(y).Slice(this.bounds.X, this.bounds.Width);
            for (int x = 0; x < row.Length; x++)
            {
                row[x] = PixelOperations.ConvertWithAlpha<TPixel, TPixel>(this.configuration, row[x], 1F);
            }
        }

        /// <inheritdoc/>
        public void Invoke(int y, Span<Vector4> span)
        {
            Span<TPixel> row = this.target.DangerousGetRowSpan(y).Slice(this.bounds.X, this.bounds.Width);
            PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;

            // Straight RGB preserves the visible color as alpha changes. The transfer curve has no role in this operation.
            operations.ToVector4WithoutCompanding(this.configuration, row, span, PixelVectorRepresentation.UnassociatedNormalized);
            Numerics.WithW(span, 1F);
            operations.FromVector4WithoutCompanding(this.configuration, span, row, PixelVectorRepresentation.UnassociatedNormalized);
        }
    }
}
