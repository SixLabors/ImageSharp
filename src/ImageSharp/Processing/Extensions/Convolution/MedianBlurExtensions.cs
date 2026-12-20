// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing.Processors.Convolution;

namespace SixLabors.ImageSharp.Processing;

/// <summary>
/// Defines extensions that allow applying median blur on an <see cref="Image"/>
/// using Mutate/Clone.
/// </summary>
/// <remarks>The median filter limits the radius to 31 pixels.</remarks>
public static class MedianBlurExtensions
{
    /// <summary>
    /// Applies a median blur on the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="radius">The radius of the area to find the median for.</param>
    /// <param name="preserveAlpha">Whether the original alpha channel is preserved instead of being filtered.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext MedianBlur(
        this IImageProcessingContext source,
        int radius,
        bool preserveAlpha)
        => source.ApplyProcessor(new MedianBlurProcessor(radius, preserveAlpha));

    /// <summary>
    /// Applies a median blur on the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="radius">The radius of the area to find the median for.</param>
    /// <param name="preserveAlpha">Whether the original alpha channel is preserved instead of being filtered.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext MedianBlur(
        this IImageProcessingContext source,
        int radius,
        bool preserveAlpha,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(new MedianBlurProcessor(radius, preserveAlpha, borderWrapModeX, borderWrapModeY));

    /// <summary>
    /// Applies a median blur on the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <param name="radius">The radius of the area to find the median for.</param>
    /// <param name="preserveAlpha">Whether the original alpha channel is preserved instead of being filtered.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext MedianBlur(
        this IImageProcessingContext source,
        Rectangle rectangle,
        int radius,
        bool preserveAlpha)
        => source.ApplyProcessor(new MedianBlurProcessor(radius, preserveAlpha), rectangle);

    /// <summary>
    /// Applies a median blur on the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <param name="radius">The radius of the area to find the median for.</param>
    /// <param name="preserveAlpha">Whether the original alpha channel is preserved instead of being filtered.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext MedianBlur(
        this IImageProcessingContext source,
        Rectangle rectangle,
        int radius,
        bool preserveAlpha,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(new MedianBlurProcessor(radius, preserveAlpha, borderWrapModeX, borderWrapModeY), rectangle);
}
