// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Drawing;

/// <summary>
/// Combines two images together by blending the pixels.
/// </summary>
public class DrawImageProcessor : IImageProcessor
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DrawImageProcessor"/> class.
    /// </summary>
    /// <param name="foreground">The image to blend.</param>
    /// <param name="backgroundLocation">The location to draw the foreground image on the background.</param>
    /// <param name="colorBlendingMode">The blending mode to use when drawing the image.</param>
    /// <param name="alphaCompositionMode">The Alpha blending mode to use when drawing the image.</param>
    /// <param name="opacity">The opacity of the image to blend.</param>
    /// <param name="foregroundRepeatCount">The number of times the foreground frames are allowed to loop. 0 means infinitely.</param>
    public DrawImageProcessor(
        Image foreground,
        Point backgroundLocation,
        PixelColorBlendingMode colorBlendingMode,
        PixelAlphaCompositionMode alphaCompositionMode,
        float opacity,
        int foregroundRepeatCount)
        : this(foreground, backgroundLocation, foreground.Bounds, colorBlendingMode, alphaCompositionMode, opacity, foregroundRepeatCount)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DrawImageProcessor"/> class.
    /// </summary>
    /// <param name="foreground">The image to blend.</param>
    /// <param name="backgroundLocation">The location to draw the foreground image on the background.</param>
    /// <param name="foregroundRectangle">The rectangular portion of the foreground image to draw.</param>
    /// <param name="colorBlendingMode">The blending mode to use when drawing the image.</param>
    /// <param name="alphaCompositionMode">The Alpha blending mode to use when drawing the image.</param>
    /// <param name="opacity">The opacity of the image to blend.</param>
    /// <param name="foregroundRepeatCount">The number of times the foreground frames are allowed to loop. 0 means infinitely.</param>
    public DrawImageProcessor(
        Image foreground,
        Point backgroundLocation,
        Rectangle foregroundRectangle,
        PixelColorBlendingMode colorBlendingMode,
        PixelAlphaCompositionMode alphaCompositionMode,
        float opacity,
        int foregroundRepeatCount)
    {
        this.ForeGround = foreground;
        this.BackgroundLocation = backgroundLocation;
        this.ForegroundRectangle = foregroundRectangle;
        this.ColorBlendingMode = colorBlendingMode;
        this.AlphaCompositionMode = alphaCompositionMode;
        this.Opacity = opacity;
        this.ForegroundRepeatCount = foregroundRepeatCount;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DrawImageProcessor"/> class using arithmetic composition.
    /// </summary>
    /// <param name="foreground">The image to blend.</param>
    /// <param name="backgroundLocation">The location to draw the foreground image on the background.</param>
    /// <param name="arithmeticBlend">The arithmetic composition coefficients.</param>
    /// <param name="opacity">The opacity of the image to blend.</param>
    /// <param name="foregroundRepeatCount">The number of times the foreground frames are allowed to loop. 0 means infinitely.</param>
    /// <exception cref="ArgumentNullException"><paramref name="foreground"/> is <see langword="null"/>.</exception>
    public DrawImageProcessor(
        Image foreground,
        Point backgroundLocation,
        ArithmeticBlend arithmeticBlend,
        float opacity,
        int foregroundRepeatCount)
        : this(foreground, backgroundLocation, foreground?.Bounds ?? Rectangle.Empty, arithmeticBlend, opacity, foregroundRepeatCount)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DrawImageProcessor"/> class using arithmetic composition.
    /// </summary>
    /// <param name="foreground">The image to blend.</param>
    /// <param name="backgroundLocation">The location to draw the foreground image on the background.</param>
    /// <param name="foregroundRectangle">The rectangular portion of the foreground image to draw.</param>
    /// <param name="arithmeticBlend">The arithmetic composition coefficients.</param>
    /// <param name="opacity">The opacity of the image to blend.</param>
    /// <param name="foregroundRepeatCount">The number of times the foreground frames are allowed to loop. 0 means infinitely.</param>
    /// <exception cref="ArgumentNullException"><paramref name="foreground"/> is <see langword="null"/>.</exception>
    public DrawImageProcessor(
        Image foreground,
        Point backgroundLocation,
        Rectangle foregroundRectangle,
        ArithmeticBlend arithmeticBlend,
        float opacity,
        int foregroundRepeatCount)
    {
        Guard.NotNull(foreground, nameof(foreground));

        this.ForeGround = foreground;
        this.BackgroundLocation = backgroundLocation;
        this.ForegroundRectangle = foregroundRectangle;
        this.ArithmeticBlend = arithmeticBlend;
        this.Opacity = opacity;
        this.ForegroundRepeatCount = foregroundRepeatCount;
    }

    /// <summary>
    /// Gets the image to blend.
    /// </summary>
    public Image ForeGround { get; }

    /// <summary>
    /// Gets the location to draw the foreground image on the background.
    /// </summary>
    public Point BackgroundLocation { get; }

    /// <summary>
    /// Gets the rectangular portion of the foreground image to draw.
    /// </summary>
    public Rectangle ForegroundRectangle { get; }

    /// <summary>
    /// Gets the blending mode to use when drawing the image.
    /// </summary>
    public PixelColorBlendingMode ColorBlendingMode { get; }

    /// <summary>
    /// Gets the Alpha blending mode to use when drawing the image.
    /// </summary>
    public PixelAlphaCompositionMode AlphaCompositionMode { get; }

    /// <summary>
    /// Gets the optional arithmetic composition coefficients.
    /// When set, arithmetic composition overrides <see cref="ColorBlendingMode"/> and <see cref="AlphaCompositionMode"/>.
    /// </summary>
    public ArithmeticBlend? ArithmeticBlend { get; }

    /// <summary>
    /// Gets the opacity of the image to blend.
    /// </summary>
    public float Opacity { get; }

    /// <summary>
    /// Gets the number of times the foreground frames are allowed to loop. 0 means infinitely.
    /// </summary>
    public int ForegroundRepeatCount { get; }

    /// <summary>
    /// Gets the companding option for this draw operation. A null value selects the option from the processing context.
    /// </summary>
    internal bool? Compand { get; init; }

    /// <inheritdoc />
    public IImageProcessor<TPixelTarget> CreatePixelSpecificProcessor<TPixelTarget>(
        Configuration configuration,
        Image<TPixelTarget> source,
        Rectangle sourceRectangle)
        where TPixelTarget : unmanaged, IPixel<TPixelTarget>
    {
        ProcessorFactoryVisitor<TPixelTarget> visitor = new(configuration, this, source);
        this.ForeGround.AcceptVisitor(visitor);
        return visitor.Result ?? throw new InvalidOperationException("Failed to create draw image processor.");
    }

    private class ProcessorFactoryVisitor<TPixelTarget> : IImageVisitor
        where TPixelTarget : unmanaged, IPixel<TPixelTarget>
    {
        private readonly Configuration configuration;
        private readonly DrawImageProcessor definition;
        private readonly Image<TPixelTarget> source;

        public ProcessorFactoryVisitor(
            Configuration configuration,
            DrawImageProcessor definition,
            Image<TPixelTarget> source)
        {
            this.configuration = configuration;
            this.definition = definition;
            this.source = source;
        }

        public IImageProcessor<TPixelTarget>? Result { get; private set; }

        /// <inheritdoc />
        public void Visit<TPixelSource>(Image<TPixelSource> image)
            where TPixelSource : unmanaged, IPixel<TPixelSource>
        {
            PixelBlender<TPixelTarget> blender = this.definition.ArithmeticBlend is ArithmeticBlend arithmeticBlend
                ? PixelBlenders<TPixelTarget>.GetPixelBlender(arithmeticBlend)
                : PixelBlenders<TPixelTarget>.GetPixelBlender(
                    this.definition.ColorBlendingMode,
                    this.definition.AlphaCompositionMode);

            this.Result = new DrawImageProcessor<TPixelTarget, TPixelSource>(
                this.configuration,
                image,
                this.source,
                this.definition.BackgroundLocation,
                this.definition.ForegroundRectangle,
                blender,
                this.definition.Opacity,
                this.definition.ForegroundRepeatCount,
                this.definition.Compand ?? this.configuration.Compand);
        }
    }
}
