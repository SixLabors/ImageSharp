// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Convolution;

/// <summary>
/// Defines a box blur processor with horizontal and vertical radii.
/// </summary>
/// <remarks>The processor limits each radius to 1,596 pixels.</remarks>
public sealed class BoxBlurProcessor : IImageProcessor
{
    /// <summary>
    /// The default radius used by the parameterless constructor.
    /// </summary>
    public const int DefaultRadius = 7;

    /// <summary>
    /// Initializes a new instance of the <see cref="BoxBlurProcessor"/> class.
    /// </summary>
    public BoxBlurProcessor()
        : this(DefaultRadius)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="BoxBlurProcessor"/> class.
    /// </summary>
    /// <param name="radius">The radius value representing the size of the area to sample along both axes.</param>
    public BoxBlurProcessor(int radius)
        : this(radius, radius, BorderWrappingMode.Repeat, BorderWrappingMode.Repeat)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="BoxBlurProcessor"/> class.
    /// </summary>
    /// <param name="radius">The radius value representing the size of the area to sample along both axes.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    public BoxBlurProcessor(int radius, BorderWrappingMode borderWrapModeX, BorderWrappingMode borderWrapModeY)
        : this(radius, radius, borderWrapModeX, borderWrapModeY)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="BoxBlurProcessor"/> class.
    /// </summary>
    /// <param name="radiusX">The horizontal sampling radius. Zero skips horizontal blurring.</param>
    /// <param name="radiusY">The vertical sampling radius. Zero skips vertical blurring.</param>
    public BoxBlurProcessor(int radiusX, int radiusY)
        : this(radiusX, radiusY, BorderWrappingMode.Repeat, BorderWrappingMode.Repeat)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="BoxBlurProcessor"/> class.
    /// </summary>
    /// <param name="radiusX">The horizontal sampling radius. Zero skips horizontal blurring.</param>
    /// <param name="radiusY">The vertical sampling radius. Zero skips vertical blurring.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    public BoxBlurProcessor(int radiusX, int radiusY, BorderWrappingMode borderWrapModeX, BorderWrappingMode borderWrapModeY)
    {
        Guard.MustBeGreaterThanOrEqualTo(radiusX, 0, nameof(radiusX));
        Guard.MustBeGreaterThanOrEqualTo(radiusY, 0, nameof(radiusY));

        this.RadiusX = Math.Min(radiusX, ConvolutionProcessorHelpers.MaximumRadius);
        this.RadiusY = Math.Min(radiusY, ConvolutionProcessorHelpers.MaximumRadius);
        this.BorderWrapModeX = borderWrapModeX;
        this.BorderWrapModeY = borderWrapModeY;
    }

    /// <summary>
    /// Gets the horizontal blur radius.
    /// </summary>
    public int RadiusX { get; }

    /// <summary>
    /// Gets the vertical blur radius.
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
        => new BoxBlurProcessor<TPixel>(configuration, this, source, sourceRectangle);

    /// <summary>
    /// Creates a normalized 1D box convolution kernel of length <paramref name="kernelSize"/>.
    /// </summary>
    /// <param name="kernelSize">The positive kernel length.</param>
    /// <returns>The 1D box kernel.</returns>
    internal static float[] CreateBoxKernel(int kernelSize)
    {
        float[] kernel = new float[kernelSize];
        kernel.AsSpan().Fill(1F / kernelSize);

        return kernel;
    }
}
