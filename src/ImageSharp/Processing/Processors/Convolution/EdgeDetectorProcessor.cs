// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Convolution;

/// <summary>
/// Defines edge detection using a single 2D gradient operator.
/// </summary>
public sealed class EdgeDetectorProcessor : IImageProcessor
{
    /// <summary>
    /// Initializes a new instance of the <see cref="EdgeDetectorProcessor"/> class.
    /// </summary>
    /// <param name="kernel">The edge detector kernel.</param>
    /// <param name="grayscale">Whether to convert the image to grayscale before performing edge detection.</param>
    public EdgeDetectorProcessor(EdgeDetectorKernel kernel, bool grayscale)
        : this(kernel, grayscale, BorderWrappingMode.Repeat, BorderWrappingMode.Repeat)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="EdgeDetectorProcessor"/> class.
    /// </summary>
    /// <param name="kernel">The edge detector kernel.</param>
    /// <param name="grayscale">Whether to convert the image to grayscale before performing edge detection.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    public EdgeDetectorProcessor(
        EdgeDetectorKernel kernel,
        bool grayscale,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
    {
        Guard.MustBeGreaterThan(kernel.KernelXY.Columns, 0, nameof(kernel));
        Guard.MustBeGreaterThan(kernel.KernelXY.Rows, 0, nameof(kernel));

        this.Kernel = kernel;
        this.Grayscale = grayscale;
        this.BorderWrapModeX = borderWrapModeX;
        this.BorderWrapModeY = borderWrapModeY;
    }

    /// <summary>
    /// Gets the edge detector kernel.
    /// </summary>
    public EdgeDetectorKernel Kernel { get; }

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
        => new EdgeDetectorProcessor<TPixel>(configuration, this, source, sourceRectangle);
}
