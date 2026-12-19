// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Overlays;

/// <summary>
/// An <see cref="IImageProcessor{TPixel}"/> that applies a radial vignette effect to an <see cref="Image{TPixel}"/>.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
internal class VignetteProcessor<TPixel> : ImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly PixelBlender<TPixel> blender;
    private readonly VignetteProcessor definition;
    private readonly TPixel color;

    /// <summary>
    /// Initializes a new instance of the <see cref="VignetteProcessor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="definition">The <see cref="VignetteProcessor"/> defining the processor parameters.</param>
    /// <param name="source">The source <see cref="Image{TPixel}"/> for the current processor instance.</param>
    /// <param name="sourceRectangle">The source area to process for the current processor instance.</param>
    public VignetteProcessor(Configuration configuration, VignetteProcessor definition, Image<TPixel> source, Rectangle sourceRectangle)
        : base(configuration, source, sourceRectangle)
    {
        this.definition = definition;
        this.color = definition.VignetteColor.ToPixel<TPixel>(this.Configuration);
        this.blender = PixelBlenders<TPixel>.GetPixelBlender(definition.GraphicsOptions);
    }

    /// <inheritdoc/>
    protected override void OnFrameApply(ImageFrame<TPixel> source)
    {
        float blendPercent = this.definition.GraphicsOptions.BlendPercentage;

        Rectangle interest = Rectangle.Intersect(this.SourceRectangle, source.Bounds);

        Vector2 center = Rectangle.Center(interest);
        float finalRadiusX = this.definition.RadiusX.Calculate(interest.Size);
        float finalRadiusY = this.definition.RadiusY.Calculate(interest.Size);

        float rX = finalRadiusX > 0
            ? MathF.Min(finalRadiusX, interest.Width * .5F)
            : interest.Width * .5F;

        float rY = finalRadiusY > 0
            ? MathF.Min(finalRadiusY, interest.Height * .5F)
            : interest.Height * .5F;

        float maxDistance = MathF.Sqrt((rX * rX) + (rY * rY));

        Configuration configuration = this.Configuration;
        RowOperation operation = new(configuration, interest, this.color, this.blender, center, maxDistance, blendPercent, source.PixelBuffer);
        ParallelRowIterator.IterateRows<RowOperation, float>(
            configuration,
            interest,
            in operation);
    }

    private readonly struct RowOperation : IRowOperation<float>
    {
        private readonly Configuration configuration;
        private readonly Rectangle bounds;
        private readonly PixelBlender<TPixel> blender;
        private readonly Vector2 center;
        private readonly float maxDistance;
        private readonly float blendPercent;
        private readonly TPixel color;
        private readonly Buffer2D<TPixel> source;

        [MethodImpl(InliningOptions.ShortMethod)]
        public RowOperation(
            Configuration configuration,
            Rectangle bounds,
            TPixel color,
            PixelBlender<TPixel> blender,
            Vector2 center,
            float maxDistance,
            float blendPercent,
            Buffer2D<TPixel> source)
        {
            this.configuration = configuration;
            this.bounds = bounds;
            this.color = color;
            this.blender = blender;
            this.center = center;
            this.maxDistance = maxDistance;
            this.blendPercent = blendPercent;
            this.source = source;
        }

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.ShortMethod)]
        public int GetRequiredBufferLength(Rectangle bounds)
            => bounds.Width;

        [MethodImpl(InliningOptions.ShortMethod)]
        public void Invoke(int y, Span<float> span)
        {
            for (int i = 0; i < this.bounds.Width; i++)
            {
                float distance = Vector2.Distance(this.center, new Vector2(i + this.bounds.X, y));
                span[i] = ColorNumerics.ClampToFinite(this.blendPercent * (.9F * (distance / this.maxDistance)), 0, 1F);
            }

            Span<TPixel> destination = this.source.DangerousGetRowSpan(y).Slice(this.bounds.X, this.bounds.Width);

            this.blender.Blend(
                this.configuration,
                destination,
                destination,
                this.color,
                span);
        }
    }
}
