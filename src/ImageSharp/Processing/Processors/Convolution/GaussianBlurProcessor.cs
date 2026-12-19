// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Convolution;

/// <summary>
/// Defines Gaussian blur by horizontal and vertical (Sigma, Radius) pairs.
/// </summary>
/// <remarks>The processor limits each axis to a sigma of 532 pixels and a radius of 1,596 pixels.</remarks>
public sealed class GaussianBlurProcessor : IImageProcessor
{
    /// <summary>
    /// The default value for <see cref="SigmaX"/> and <see cref="SigmaY"/>.
    /// </summary>
    public const float DefaultSigma = 3F;

    /// <summary>
    /// Initializes a new instance of the <see cref="GaussianBlurProcessor"/> class.
    /// </summary>
    public GaussianBlurProcessor()
        : this(DefaultSigma, DefaultSigma)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GaussianBlurProcessor"/> class.
    /// </summary>
    /// <param name="sigma">The sigma value representing the weight of the blur along both axes.</param>
    public GaussianBlurProcessor(float sigma)
        : this(sigma, sigma)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GaussianBlurProcessor"/> class.
    /// </summary>
    /// <param name="sigma">The sigma value representing the weight of the blur along both axes.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    public GaussianBlurProcessor(float sigma, BorderWrappingMode borderWrapModeX, BorderWrappingMode borderWrapModeY)
        : this(sigma, sigma, borderWrapModeX, borderWrapModeY)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GaussianBlurProcessor"/> class.
    /// </summary>
    /// <param name="radius">The radius value representing the size of the area to sample along both axes.</param>
    public GaussianBlurProcessor(int radius)
        : this(radius / 3F, radius)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GaussianBlurProcessor"/> class.
    /// </summary>
    /// <param name="sigma">The sigma value representing the weight of the blur along both axes.</param>
    /// <param name="radius">The radius value representing the size of the area to sample along both axes.</param>
    public GaussianBlurProcessor(float sigma, int radius)
        : this(sigma, sigma, radius, radius, BorderWrappingMode.Repeat, BorderWrappingMode.Repeat)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GaussianBlurProcessor"/> class.
    /// </summary>
    /// <param name="sigma">The sigma value representing the weight of the blur along both axes.</param>
    /// <param name="radius">The radius value representing the size of the area to sample along both axes.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    public GaussianBlurProcessor(float sigma, int radius, BorderWrappingMode borderWrapModeX, BorderWrappingMode borderWrapModeY)
        : this(sigma, sigma, radius, radius, borderWrapModeX, borderWrapModeY)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GaussianBlurProcessor"/> class.
    /// </summary>
    /// <param name="sigmaX">The horizontal sigma value. Zero skips horizontal blurring.</param>
    /// <param name="sigmaY">The vertical sigma value. Zero skips vertical blurring.</param>
    public GaussianBlurProcessor(float sigmaX, float sigmaY)
        : this(sigmaX, sigmaY, BorderWrappingMode.Repeat, BorderWrappingMode.Repeat)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GaussianBlurProcessor"/> class.
    /// </summary>
    /// <param name="sigmaX">The horizontal sigma value. Zero skips horizontal blurring.</param>
    /// <param name="sigmaY">The vertical sigma value. Zero skips vertical blurring.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    public GaussianBlurProcessor(float sigmaX, float sigmaY, BorderWrappingMode borderWrapModeX, BorderWrappingMode borderWrapModeY)
        : this(
            sigmaX,
            sigmaY,
            ConvolutionProcessorHelpers.GetDefaultGaussianRadius(sigmaX),
            ConvolutionProcessorHelpers.GetDefaultGaussianRadius(sigmaY),
            borderWrapModeX,
            borderWrapModeY)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="GaussianBlurProcessor"/> class.
    /// </summary>
    /// <param name="sigmaX">The horizontal sigma value. Zero skips horizontal blurring.</param>
    /// <param name="sigmaY">The vertical sigma value. Zero skips vertical blurring.</param>
    /// <param name="radiusX">The horizontal sampling radius. Zero skips horizontal blurring.</param>
    /// <param name="radiusY">The vertical sampling radius. Zero skips vertical blurring.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    public GaussianBlurProcessor(
        float sigmaX,
        float sigmaY,
        int radiusX,
        int radiusY,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
    {
        Guard.IsTrue(float.IsFinite(sigmaX) && sigmaX >= 0F, nameof(sigmaX), "Sigma must be finite and non-negative.");
        Guard.IsTrue(float.IsFinite(sigmaY) && sigmaY >= 0F, nameof(sigmaY), "Sigma must be finite and non-negative.");
        Guard.MustBeGreaterThanOrEqualTo(radiusX, 0, nameof(radiusX));
        Guard.MustBeGreaterThanOrEqualTo(radiusY, 0, nameof(radiusY));

        this.SigmaX = MathF.Min(sigmaX, ConvolutionProcessorHelpers.MaximumSigma);
        this.SigmaY = MathF.Min(sigmaY, ConvolutionProcessorHelpers.MaximumSigma);
        this.RadiusX = Math.Min(radiusX, ConvolutionProcessorHelpers.MaximumRadius);
        this.RadiusY = Math.Min(radiusY, ConvolutionProcessorHelpers.MaximumRadius);
        this.BorderWrapModeX = borderWrapModeX;
        this.BorderWrapModeY = borderWrapModeY;
    }

    /// <summary>
    /// Gets the horizontal sigma value representing the weight of the blur.
    /// </summary>
    public float SigmaX { get; }

    /// <summary>
    /// Gets the vertical sigma value representing the weight of the blur.
    /// </summary>
    public float SigmaY { get; }

    /// <summary>
    /// Gets the horizontal radius defining the size of the area to sample.
    /// </summary>
    public int RadiusX { get; }

    /// <summary>
    /// Gets the vertical radius defining the size of the area to sample.
    /// </summary>
    public int RadiusY { get; }

    /// <summary>
    /// Gets the <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.
    /// </summary>
    public BorderWrappingMode BorderWrapModeX { get; }

    /// <summary>
    /// Gets the <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.
    /// </summary>
    public BorderWrappingMode BorderWrapModeY { get; }

    /// <inheritdoc />
    public IImageProcessor<TPixel> CreatePixelSpecificProcessor<TPixel>(Configuration configuration, Image<TPixel> source, Rectangle sourceRectangle)
        where TPixel : unmanaged, IPixel<TPixel>
        => new GaussianBlurProcessor<TPixel>(configuration, this, source, sourceRectangle);
}
