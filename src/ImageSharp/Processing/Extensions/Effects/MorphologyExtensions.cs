// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing.Processors.Convolution;
using SixLabors.ImageSharp.Processing.Processors.Effects;

namespace SixLabors.ImageSharp.Processing;

/// <summary>
/// Defines morphological erosion and dilation extensions to apply on an <see cref="Image"/>
/// using Mutate/Clone.
/// </summary>
/// <remarks>Erosion and dilation limit each radius to 256 pixels.</remarks>
public static class MorphologyExtensions
{
    /// <summary>
    /// Erodes the image using a square neighborhood of the given radius.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="radius">The neighborhood radius along both axes, in pixels. Zero leaves the image unchanged.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Erode(this IImageProcessingContext source, int radius)
        => source.ApplyProcessor(new MorphologyProcessor(MorphologyMode.Erode, radius, radius));

    /// <summary>
    /// Erodes the image using a rectangular neighborhood.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="radiusX">The horizontal neighborhood radius, in pixels. Zero skips horizontal filtering.</param>
    /// <param name="radiusY">The vertical neighborhood radius, in pixels. Zero skips vertical filtering.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Erode(this IImageProcessingContext source, int radiusX, int radiusY)
        => source.ApplyProcessor(new MorphologyProcessor(MorphologyMode.Erode, radiusX, radiusY));

    /// <summary>
    /// Erodes the image using a rectangular neighborhood and explicit border wrapping modes.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="radiusX">The horizontal neighborhood radius, in pixels. Zero skips horizontal filtering.</param>
    /// <param name="radiusY">The vertical neighborhood radius, in pixels. Zero skips vertical filtering.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> used along the X axis.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> used along the Y axis.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Erode(
        this IImageProcessingContext source,
        int radiusX,
        int radiusY,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(new MorphologyProcessor(MorphologyMode.Erode, radiusX, radiusY, borderWrapModeX, borderWrapModeY));

    /// <summary>
    /// Erodes a rectangular region of the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <param name="radius">The neighborhood radius along both axes, in pixels. Zero leaves the image unchanged.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Erode(this IImageProcessingContext source, Rectangle rectangle, int radius)
        => source.ApplyProcessor(new MorphologyProcessor(MorphologyMode.Erode, radius, radius), rectangle);

    /// <summary>
    /// Erodes a rectangular region of the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <param name="radiusX">The horizontal neighborhood radius, in pixels. Zero skips horizontal filtering.</param>
    /// <param name="radiusY">The vertical neighborhood radius, in pixels. Zero skips vertical filtering.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Erode(
        this IImageProcessingContext source,
        Rectangle rectangle,
        int radiusX,
        int radiusY)
        => source.ApplyProcessor(new MorphologyProcessor(MorphologyMode.Erode, radiusX, radiusY), rectangle);

    /// <summary>
    /// Erodes a rectangular region of the image with explicit border wrapping modes.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <param name="radiusX">The horizontal neighborhood radius, in pixels. Zero skips horizontal filtering.</param>
    /// <param name="radiusY">The vertical neighborhood radius, in pixels. Zero skips vertical filtering.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> used along the X axis.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> used along the Y axis.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Erode(
        this IImageProcessingContext source,
        Rectangle rectangle,
        int radiusX,
        int radiusY,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(new MorphologyProcessor(MorphologyMode.Erode, radiusX, radiusY, borderWrapModeX, borderWrapModeY), rectangle);

    /// <summary>
    /// Dilates the image using a square neighborhood of the given radius.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="radius">The neighborhood radius along both axes, in pixels. Zero leaves the image unchanged.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Dilate(this IImageProcessingContext source, int radius)
        => source.ApplyProcessor(new MorphologyProcessor(MorphologyMode.Dilate, radius, radius));

    /// <summary>
    /// Dilates the image using a rectangular neighborhood.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="radiusX">The horizontal neighborhood radius, in pixels. Zero skips horizontal filtering.</param>
    /// <param name="radiusY">The vertical neighborhood radius, in pixels. Zero skips vertical filtering.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Dilate(this IImageProcessingContext source, int radiusX, int radiusY)
        => source.ApplyProcessor(new MorphologyProcessor(MorphologyMode.Dilate, radiusX, radiusY));

    /// <summary>
    /// Dilates the image using a rectangular neighborhood and explicit border wrapping modes.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="radiusX">The horizontal neighborhood radius, in pixels. Zero skips horizontal filtering.</param>
    /// <param name="radiusY">The vertical neighborhood radius, in pixels. Zero skips vertical filtering.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> used along the X axis.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> used along the Y axis.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Dilate(
        this IImageProcessingContext source,
        int radiusX,
        int radiusY,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(new MorphologyProcessor(MorphologyMode.Dilate, radiusX, radiusY, borderWrapModeX, borderWrapModeY));

    /// <summary>
    /// Dilates a rectangular region of the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <param name="radius">The neighborhood radius along both axes, in pixels. Zero leaves the image unchanged.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Dilate(this IImageProcessingContext source, Rectangle rectangle, int radius)
        => source.ApplyProcessor(new MorphologyProcessor(MorphologyMode.Dilate, radius, radius), rectangle);

    /// <summary>
    /// Dilates a rectangular region of the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <param name="radiusX">The horizontal neighborhood radius, in pixels. Zero skips horizontal filtering.</param>
    /// <param name="radiusY">The vertical neighborhood radius, in pixels. Zero skips vertical filtering.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Dilate(
        this IImageProcessingContext source,
        Rectangle rectangle,
        int radiusX,
        int radiusY)
        => source.ApplyProcessor(new MorphologyProcessor(MorphologyMode.Dilate, radiusX, radiusY), rectangle);

    /// <summary>
    /// Dilates a rectangular region of the image with explicit border wrapping modes.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <param name="radiusX">The horizontal neighborhood radius, in pixels. Zero skips horizontal filtering.</param>
    /// <param name="radiusY">The vertical neighborhood radius, in pixels. Zero skips vertical filtering.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> used along the X axis.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> used along the Y axis.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Dilate(
        this IImageProcessingContext source,
        Rectangle rectangle,
        int radiusX,
        int radiusY,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(new MorphologyProcessor(MorphologyMode.Dilate, radiusX, radiusY, borderWrapModeX, borderWrapModeY), rectangle);
}
