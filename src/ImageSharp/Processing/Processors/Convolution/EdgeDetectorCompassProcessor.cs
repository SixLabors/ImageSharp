// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Convolution;

/// <summary>
/// Defines edge detection using eight directional gradient operators.
/// </summary>
public sealed class EdgeDetectorCompassProcessor : IImageProcessor
{
    /// <summary>
    /// Initializes a new instance of the <see cref="EdgeDetectorCompassProcessor"/> class.
    /// </summary>
    /// <param name="kernel">The edge detector kernel.</param>
    /// <param name="grayscale">Whether to convert the image to grayscale before performing edge detection.</param>
    public EdgeDetectorCompassProcessor(EdgeDetectorCompassKernel kernel, bool grayscale)
        : this(kernel, grayscale, BorderWrappingMode.Repeat, BorderWrappingMode.Repeat)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="EdgeDetectorCompassProcessor"/> class.
    /// </summary>
    /// <param name="kernel">The edge detector kernel.</param>
    /// <param name="grayscale">Whether to convert the image to grayscale before performing edge detection.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    public EdgeDetectorCompassProcessor(
        EdgeDetectorCompassKernel kernel,
        bool grayscale,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
    {
        Size expectedSize = kernel.North.Size;
        Guard.MustBeGreaterThan(expectedSize.Width, 0, nameof(kernel));
        Guard.MustBeGreaterThan(expectedSize.Height, 0, nameof(kernel));
        Guard.IsTrue(
            kernel.NorthWest.Size.Equals(expectedSize) &&
            kernel.West.Size.Equals(expectedSize) &&
            kernel.SouthWest.Size.Equals(expectedSize) &&
            kernel.South.Size.Equals(expectedSize) &&
            kernel.SouthEast.Size.Equals(expectedSize) &&
            kernel.East.Size.Equals(expectedSize) &&
            kernel.NorthEast.Size.Equals(expectedSize),
            nameof(kernel),
            "All directional kernels must have the same size.");

        this.Kernel = kernel;
        this.Grayscale = grayscale;
        this.BorderWrapModeX = borderWrapModeX;
        this.BorderWrapModeY = borderWrapModeY;
    }

    /// <summary>
    /// Gets the edge detector kernel.
    /// </summary>
    public EdgeDetectorCompassKernel Kernel { get; }

    /// <summary>
    /// Gets a value indicating whether to convert the image to grayscale before performing edge detection.
    /// </summary>
    public bool Grayscale { get; }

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
        => new EdgeDetectorCompassProcessor<TPixel>(configuration, this, source, sourceRectangle);
}
