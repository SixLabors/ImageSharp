// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Effects;

/// <summary>
/// The base class for all processors that accept a user defined row processing delegate.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
/// <typeparam name="TDelegate">The row processor type.</typeparam>
internal sealed class PixelRowDelegateProcessor<TPixel, TDelegate> : ImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
    where TDelegate : struct, IPixelRowDelegate
{
    private readonly TDelegate rowDelegate;

    /// <summary>
    /// The <see cref="PixelConversionModifiers"/> to apply during the pixel conversions.
    /// </summary>
    private readonly PixelConversionModifiers modifiers;

    /// <summary>
    /// Initializes a new instance of the <see cref="PixelRowDelegateProcessor{TPixel,TDelegate}"/> class.
    /// </summary>
    /// <param name="rowDelegate">The row processor to use to process each pixel row</param>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="modifiers">The <see cref="PixelConversionModifiers"/> to apply during the pixel conversions.</param>
    /// <param name="source">The source <see cref="Image{TPixel}"/> for the current processor instance.</param>
    /// <param name="sourceRectangle">The source area to process for the current processor instance.</param>
    public PixelRowDelegateProcessor(
        in TDelegate rowDelegate,
        Configuration configuration,
        PixelConversionModifiers modifiers,
        Image<TPixel> source,
        Rectangle sourceRectangle)
        : base(configuration, source, sourceRectangle)
    {
        this.rowDelegate = rowDelegate;
        this.modifiers = modifiers;
    }

    /// <inheritdoc/>
    protected override void OnFrameApply(ImageFrame<TPixel> source)
    {
        Rectangle interest = Rectangle.Intersect(this.SourceRectangle, source.Bounds);
        RowOperation operation = new(interest.X, source.PixelBuffer, this.Configuration, this.modifiers, this.rowDelegate);

        ParallelRowIterator.IterateRows<RowOperation, Vector4>(this.Configuration, interest, in operation);
    }

    /// <summary>
    /// Converts each row to vectors, invokes the user delegate and packs its output.
    /// </summary>
    private readonly struct RowOperation : IRowOperation<Vector4>
    {
        private readonly int startX;
        private readonly Buffer2D<TPixel> source;
        private readonly Configuration configuration;
        private readonly PixelVectorRepresentation representation;
        private readonly bool compand;
        private readonly TDelegate rowProcessor;

        /// <summary>
        /// Initializes a new instance of the <see cref="RowOperation"/> struct.
        /// </summary>
        /// <param name="startX">The first pixel processed in each row.</param>
        /// <param name="source">The source pixel buffer.</param>
        /// <param name="configuration">The pixel conversion configuration.</param>
        /// <param name="modifiers">The requested vector conversion behavior.</param>
        /// <param name="rowProcessor">The operation applied to each vector row.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public RowOperation(
            int startX,
            Buffer2D<TPixel> source,
            Configuration configuration,
            PixelConversionModifiers modifiers,
            in TDelegate rowProcessor)
        {
            this.startX = startX;
            this.source = source;
            this.configuration = configuration;

            // The delegate reads and writes the same vector representation. Resolve the alpha and color options once for both conversions.
            this.representation = modifiers.Resolve(configuration, PixelOperations<TPixel>.PixelInfo.AlphaRepresentation, out this.compand);
            this.rowProcessor = rowProcessor;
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

            PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
            operations.ToVector4Core(this.configuration, rowSpan, span, this.representation, this.compand);
            Unsafe.AsRef(in this.rowProcessor).Invoke(span, new Point(this.startX, y));
            operations.FromVector4Core(this.configuration, span, rowSpan, this.representation, this.compand);
        }
    }
}
