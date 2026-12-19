// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing.Processors.Convolution;

namespace SixLabors.ImageSharp.Processing;

/// <summary>
/// Defines extension methods to apply box blurring to an <see cref="Image"/>
/// using Mutate/Clone.
/// </summary>
/// <remarks>Box blur limits each radius to 1,596 pixels.</remarks>
public static class BoxBlurExtensions
{
    /// <summary>
    /// Applies a box blur to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext BoxBlur(this IImageProcessingContext source)
        => source.ApplyProcessor(new BoxBlurProcessor());

    /// <summary>
    /// Applies a box blur to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="radius">The radius value representing the size of the area to sample along both axes.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext BoxBlur(this IImageProcessingContext source, int radius)
        => source.ApplyProcessor(new BoxBlurProcessor(radius));

    /// <summary>
    /// Applies a box blur to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="radius">The radius value representing the size of the area to sample along both axes.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext BoxBlur(
        this IImageProcessingContext source,
        int radius,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(new BoxBlurProcessor(radius, borderWrapModeX, borderWrapModeY));

    /// <summary>
    /// Applies an anisotropic box blur to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="radiusX">The horizontal sampling radius. Zero skips horizontal blurring.</param>
    /// <param name="radiusY">The vertical sampling radius. Zero skips vertical blurring.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext BoxBlur(this IImageProcessingContext source, int radiusX, int radiusY)
        => source.ApplyProcessor(new BoxBlurProcessor(radiusX, radiusY));

    /// <summary>
    /// Applies an anisotropic box blur to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="radiusX">The horizontal sampling radius. Zero skips horizontal blurring.</param>
    /// <param name="radiusY">The vertical sampling radius. Zero skips vertical blurring.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext BoxBlur(
        this IImageProcessingContext source,
        int radiusX,
        int radiusY,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(new BoxBlurProcessor(radiusX, radiusY, borderWrapModeX, borderWrapModeY));

    /// <summary>
    /// Applies a box blur to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <param name="radius">The radius value representing the size of the area to sample along both axes.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext BoxBlur(this IImageProcessingContext source, Rectangle rectangle, int radius)
        => source.ApplyProcessor(new BoxBlurProcessor(radius), rectangle);

    /// <summary>
    /// Applies a box blur to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <param name="radius">The radius value representing the size of the area to sample along both axes.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext BoxBlur(
        this IImageProcessingContext source,
        Rectangle rectangle,
        int radius,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(new BoxBlurProcessor(radius, borderWrapModeX, borderWrapModeY), rectangle);

    /// <summary>
    /// Applies an anisotropic box blur to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <param name="radiusX">The horizontal sampling radius. Zero skips horizontal blurring.</param>
    /// <param name="radiusY">The vertical sampling radius. Zero skips vertical blurring.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext BoxBlur(
        this IImageProcessingContext source,
        Rectangle rectangle,
        int radiusX,
        int radiusY)
        => source.ApplyProcessor(new BoxBlurProcessor(radiusX, radiusY), rectangle);

    /// <summary>
    /// Applies an anisotropic box blur to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <param name="radiusX">The horizontal sampling radius. Zero skips horizontal blurring.</param>
    /// <param name="radiusY">The vertical sampling radius. Zero skips vertical blurring.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext BoxBlur(
        this IImageProcessingContext source,
        Rectangle rectangle,
        int radiusX,
        int radiusY,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(new BoxBlurProcessor(radiusX, radiusY, borderWrapModeX, borderWrapModeY), rectangle);
}
