// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Drawing;

/// <summary>
/// Combines two images together by blending the pixels.
/// </summary>
/// <typeparam name="TPixelTarget">The pixel format of destination image.</typeparam>
/// <typeparam name="TPixelSource">The pixel format of source image.</typeparam>
internal class DrawImageProcessor<TPixelTarget, TPixelSource> : ImageProcessor<TPixelTarget>
    where TPixelTarget : unmanaged, IPixel<TPixelTarget>
    where TPixelSource : unmanaged, IPixel<TPixelSource>
{
    private readonly bool compand;

    /// <summary>
    /// Counts how many times <see cref="OnFrameApply"/> has been called for this processor instance.
    /// Used to select the current foreground frame.
    /// </summary>
    private int foregroundFrameCounter;

    /// <summary>
    /// Initializes a new instance of the <see cref="DrawImageProcessor{TPixelTarget, TPixelSource}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="foregroundImage">The foreground <see cref="Image{TPixelSource}"/> to blend with the currently processing image.</param>
    /// <param name="backgroundImage">The source <see cref="Image{TPixelTarget}"/> for the current processor instance.</param>
    /// <param name="backgroundLocation">The location to draw the blended image.</param>
    /// <param name="foregroundRectangle">The source area to process for the current processor instance.</param>
    /// <param name="blender">The pixel blender combining foreground and background pixels.</param>
    /// <param name="opacity">The opacity of the image to blend. Must be between 0 and 1.</param>
    /// <param name="foregroundRepeatCount">
    /// The number of times the foreground frames are allowed to loop while applying this processor across successive frames.
    /// A value of 0 means loop indefinitely.
    /// </param>
    /// <param name="compand">Whether to blend in linear RGB.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="opacity"/> is outside the range 0 to 1, or <paramref name="foregroundRepeatCount"/> is negative.
    /// </exception>
    public DrawImageProcessor(
        Configuration configuration,
        Image<TPixelSource> foregroundImage,
        Image<TPixelTarget> backgroundImage,
        Point backgroundLocation,
        Rectangle foregroundRectangle,
        PixelBlender<TPixelTarget> blender,
        float opacity,
        int foregroundRepeatCount,
        bool compand)
        : base(configuration, backgroundImage, backgroundImage.Bounds)
    {
        Guard.MustBeGreaterThanOrEqualTo(foregroundRepeatCount, 0, nameof(foregroundRepeatCount));
        Guard.MustBeBetweenOrEqualTo(opacity, 0, 1, nameof(opacity));

        this.ForegroundImage = foregroundImage;
        this.ForegroundRectangle = foregroundRectangle;
        this.Opacity = opacity;
        this.compand = compand;
        this.Blender = blender;
        this.BackgroundLocation = backgroundLocation;
        this.ForegroundRepeatCount = foregroundRepeatCount;
    }

    /// <summary>
    /// Gets the image to blend
    /// </summary>
    public Image<TPixelSource> ForegroundImage { get; }

    /// <summary>
    /// Gets the rectangular portion of the foreground image to draw.
    /// </summary>
    public Rectangle ForegroundRectangle { get; }

    /// <summary>
    /// Gets the opacity of the image to blend
    /// </summary>
    public float Opacity { get; }

    /// <summary>
    /// Gets the pixel blender
    /// </summary>
    public PixelBlender<TPixelTarget> Blender { get; }

    /// <summary>
    /// Gets the location to draw the blended image
    /// </summary>
    public Point BackgroundLocation { get; }

    /// <summary>
    /// Gets the number of times the foreground frames are allowed to loop while applying this processor across
    /// successive frames. A value of 0 means loop indefinitely.
    /// </summary>
    public int ForegroundRepeatCount { get; }

    /// <inheritdoc/>
    protected override void OnFrameApply(ImageFrame<TPixelTarget> source)
    {
        // Align the bounds so that both the source and targets are the same width and height for blending.
        // We ensure that negative locations are subtracted from both bounds so that foreground images can partially overlap.
        Rectangle foregroundRectangle = this.ForegroundRectangle;

        // Sanitize the location so that we don't try and sample outside the image.
        int left = this.BackgroundLocation.X;
        int top = this.BackgroundLocation.Y;

        if (this.BackgroundLocation.X < 0)
        {
            foregroundRectangle.Width += this.BackgroundLocation.X;
            foregroundRectangle.X -= this.BackgroundLocation.X;
            left = 0;
        }

        if (this.BackgroundLocation.Y < 0)
        {
            foregroundRectangle.Height += this.BackgroundLocation.Y;
            foregroundRectangle.Y -= this.BackgroundLocation.Y;
            top = 0;
        }

        // Clamp the height/width to the available space left to prevent overflowing
        foregroundRectangle.Width = Math.Min(source.Width - left, foregroundRectangle.Width);
        foregroundRectangle.Height = Math.Min(source.Height - top, foregroundRectangle.Height);
        foregroundRectangle = Rectangle.Intersect(foregroundRectangle, this.ForegroundImage.Bounds);

        int width = foregroundRectangle.Width;
        int height = foregroundRectangle.Height;
        if (width <= 0 || height <= 0)
        {
            // Nothing to do, return.
            return;
        }

        // Sanitize the dimensions so that we don't try and sample outside the image.
        Rectangle backgroundRectangle = Rectangle.Intersect(new Rectangle(left, top, width, height), this.SourceRectangle);
        Configuration configuration = this.Configuration;
        int currentFrameIndex = this.foregroundFrameCounter % this.ForegroundImage.Frames.Count;

        RowOperation operation =
            new(
                configuration,
                source.PixelBuffer,
                this.ForegroundImage.Frames[currentFrameIndex].PixelBuffer,
                backgroundRectangle,
                foregroundRectangle,
                this.Blender,
                this.Opacity,
                this.compand);

        ParallelRowIterator.IterateRows<RowOperation, Vector4>(
            configuration,
            new Rectangle(0, 0, foregroundRectangle.Width, foregroundRectangle.Height),
            in operation);

        // The repeat count only affects how the foreground frame advances across successive background frames.
        // When exhausted, the selected foreground frame stops advancing.
        if (this.ForegroundRepeatCount is 0 || this.foregroundFrameCounter / this.ForegroundImage.Frames.Count < this.ForegroundRepeatCount)
        {
            this.foregroundFrameCounter++;
        }
    }

    /// <summary>
    /// A <see langword="struct"/> implementing the draw logic for <see cref="DrawImageProcessor{TPixelTarget,TPixelSource}"/>.
    /// </summary>
    private readonly struct RowOperation : IRowOperation<Vector4>
    {
        private readonly Buffer2D<TPixelTarget> background;
        private readonly Buffer2D<TPixelSource> foreground;
        private readonly PixelBlender<TPixelTarget> blender;
        private readonly Configuration configuration;
        private readonly Rectangle foregroundRectangle;
        private readonly Rectangle backgroundRectangle;
        private readonly float opacity;
        private readonly bool compand;

        /// <summary>
        /// Initializes a new instance of the <see cref="RowOperation"/> struct.
        /// </summary>
        /// <param name="configuration">The processor configuration.</param>
        /// <param name="background">The destination pixels.</param>
        /// <param name="foreground">The source pixels.</param>
        /// <param name="backgroundRectangle">The destination area.</param>
        /// <param name="foregroundRectangle">The source area.</param>
        /// <param name="blender">The blend equation.</param>
        /// <param name="opacity">The foreground opacity.</param>
        /// <param name="compand">Whether to blend in linear RGB.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public RowOperation(
            Configuration configuration,
            Buffer2D<TPixelTarget> background,
            Buffer2D<TPixelSource> foreground,
            Rectangle backgroundRectangle,
            Rectangle foregroundRectangle,
            PixelBlender<TPixelTarget> blender,
            float opacity,
            bool compand)
        {
            this.configuration = configuration;
            this.background = background;
            this.foreground = foreground;
            this.backgroundRectangle = backgroundRectangle;
            this.foregroundRectangle = foregroundRectangle;
            this.blender = blender;
            this.opacity = opacity;
            this.compand = compand;
        }

        /// <inheritdoc/>
        public int GetRequiredBufferLength(Rectangle bounds)

            // By using a dedicated vector span we can avoid per-row pool allocations in PixelBlender.Blend
            // We need 3 Vector4 values per pixel to store the background, foreground, and result pixels for blending.
            => 3 * bounds.Width;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.ShortMethod)]
        public void Invoke(int y, Span<Vector4> span)
        {
            Span<TPixelTarget> background = this.background.DangerousGetRowSpan(y + this.backgroundRectangle.Top)
                .Slice(this.backgroundRectangle.Left, this.backgroundRectangle.Width);

            Span<TPixelSource> foreground = this.foreground.DangerousGetRowSpan(y + this.foregroundRectangle.Top)
                .Slice(this.foregroundRectangle.Left, this.foregroundRectangle.Width);

            this.blender.BlendCore(this.configuration, background, background, foreground, this.opacity, span, this.compand);
        }
    }
}
