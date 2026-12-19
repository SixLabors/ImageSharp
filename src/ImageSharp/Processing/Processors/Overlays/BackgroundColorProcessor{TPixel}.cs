// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Overlays;

/// <summary>
/// Sets the background color of the image.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
internal class BackgroundColorProcessor<TPixel> : ImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly BackgroundColorProcessor definition;
    private readonly TPixel color;

    /// <summary>
    /// Initializes a new instance of the <see cref="BackgroundColorProcessor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="definition">The <see cref="BackgroundColorProcessor"/> defining the processor parameters.</param>
    /// <param name="source">The source <see cref="Image{TPixel}"/> for the current processor instance.</param>
    /// <param name="sourceRectangle">The source area to process for the current processor instance.</param>
    public BackgroundColorProcessor(Configuration configuration, BackgroundColorProcessor definition, Image<TPixel> source, Rectangle sourceRectangle)
        : base(configuration, source, sourceRectangle)
    {
        this.definition = definition;
        this.color = definition.Color.ToPixel<TPixel>(this.Configuration);
    }

    /// <inheritdoc/>
    protected override void OnFrameApply(ImageFrame<TPixel> source)
    {
        GraphicsOptions graphicsOptions = this.definition.GraphicsOptions;

        Rectangle interest = Rectangle.Intersect(this.SourceRectangle, source.Bounds);

        Configuration configuration = this.Configuration;
        MemoryAllocator memoryAllocator = configuration.MemoryAllocator;

        using IMemoryOwner<TPixel> colors = memoryAllocator.Allocate<TPixel>(interest.Width);

        colors.GetSpan().Fill(this.color);

        PixelBlender<TPixel> blender = PixelBlenders<TPixel>.GetPixelBlender(graphicsOptions);

        RowOperation operation = new(configuration, interest, blender, graphicsOptions.BlendPercentage, colors, source.PixelBuffer);
        ParallelRowIterator.IterateRows(
            configuration,
            interest,
            in operation);
    }

    private readonly struct RowOperation : IRowOperation
    {
        private readonly Configuration configuration;
        private readonly Rectangle bounds;
        private readonly PixelBlender<TPixel> blender;
        private readonly float amount;
        private readonly IMemoryOwner<TPixel> colors;
        private readonly Buffer2D<TPixel> source;

        [MethodImpl(InliningOptions.ShortMethod)]
        public RowOperation(
            Configuration configuration,
            Rectangle bounds,
            PixelBlender<TPixel> blender,
            float amount,
            IMemoryOwner<TPixel> colors,
            Buffer2D<TPixel> source)
        {
            this.configuration = configuration;
            this.bounds = bounds;
            this.blender = blender;
            this.amount = amount;
            this.colors = colors;
            this.source = source;
        }

        [MethodImpl(InliningOptions.ShortMethod)]
        public void Invoke(int y)
        {
            Span<TPixel> destination =
                this.source.DangerousGetRowSpan(y)
                    .Slice(this.bounds.X, this.bounds.Width);

            // Switch color & destination in the 2nd and 3rd places because we are
            // applying the target color under the current one.
            this.blender.Blend(
                this.configuration,
                destination,
                this.colors.GetSpan(),
                destination,
                this.amount);
        }
    }
}
