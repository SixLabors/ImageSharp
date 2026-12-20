// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing.Processors.Convolution;

namespace SixLabors.ImageSharp.Processing.Processors.Effects;

/// <summary>
/// Defines a morphological erosion or dilation processor over a rectangular neighborhood.
/// </summary>
/// <remarks>The processor limits each radius to 256 pixels.</remarks>
public sealed class MorphologyProcessor : IImageProcessor
{
    /// <summary>
    /// The largest distance in pixels that erosion or dilation can sample on each axis.
    /// </summary>
    private const int MaximumRadius = 256;

    /// <summary>
    /// Initializes a new instance of the <see cref="MorphologyProcessor"/> class.
    /// </summary>
    /// <param name="mode">The morphological operation to apply.</param>
    /// <param name="radiusX">The horizontal neighborhood radius, in pixels. Zero skips horizontal filtering.</param>
    /// <param name="radiusY">The vertical neighborhood radius, in pixels. Zero skips vertical filtering.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="radiusX"/> or <paramref name="radiusY"/> is less than zero.
    /// </exception>
    public MorphologyProcessor(
        MorphologyMode mode,
        int radiusX,
        int radiusY,
        BorderWrappingMode borderWrapModeX = BorderWrappingMode.Repeat,
        BorderWrappingMode borderWrapModeY = BorderWrappingMode.Repeat)
    {
        Guard.MustBeGreaterThanOrEqualTo(radiusX, 0, nameof(radiusX));
        Guard.MustBeGreaterThanOrEqualTo(radiusY, 0, nameof(radiusY));

        this.Mode = mode;
        this.RadiusX = Math.Min(radiusX, MaximumRadius);
        this.RadiusY = Math.Min(radiusY, MaximumRadius);
        this.BorderWrapModeX = borderWrapModeX;
        this.BorderWrapModeY = borderWrapModeY;
    }

    /// <summary>
    /// Gets the morphological operation to apply.
    /// </summary>
    public MorphologyMode Mode { get; }

    /// <summary>
    /// Gets the horizontal neighborhood radius, in pixels.
    /// </summary>
    public int RadiusX { get; }

    /// <summary>
    /// Gets the vertical neighborhood radius, in pixels.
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
        => new MorphologyProcessor<TPixel>(configuration, this, source, sourceRectangle);
}
