// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing.Processors.Convolution;

namespace SixLabors.ImageSharp.Processing;

/// <summary>
/// Defines Gaussian blurring extensions to apply on an <see cref="Image"/>
/// using Mutate/Clone.
/// </summary>
/// <remarks>Gaussian blur limits each axis to a sigma of 532 pixels and a radius of 1,596 pixels.</remarks>
public static class GaussianBlurExtensions
{
    /// <summary>
    /// Applies a Gaussian blur to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext GaussianBlur(this IImageProcessingContext source)
        => source.ApplyProcessor(new GaussianBlurProcessor());

    /// <summary>
    /// Applies a Gaussian blur to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="sigma">The sigma value representing the weight of the blur along both axes.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext GaussianBlur(this IImageProcessingContext source, float sigma)
        => source.ApplyProcessor(new GaussianBlurProcessor(sigma));

    /// <summary>
    /// Applies a Gaussian blur to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="sigma">The sigma value representing the weight of the blur along both axes.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext GaussianBlur(
        this IImageProcessingContext source,
        float sigma,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(new GaussianBlurProcessor(sigma, borderWrapModeX, borderWrapModeY));

    /// <summary>
    /// Applies an anisotropic Gaussian blur to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="sigmaX">The horizontal sigma value. Zero skips horizontal blurring.</param>
    /// <param name="sigmaY">The vertical sigma value. Zero skips vertical blurring.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext GaussianBlur(this IImageProcessingContext source, float sigmaX, float sigmaY)
        => source.ApplyProcessor(new GaussianBlurProcessor(sigmaX, sigmaY));

    /// <summary>
    /// Applies an anisotropic Gaussian blur to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="sigmaX">The horizontal sigma value. Zero skips horizontal blurring.</param>
    /// <param name="sigmaY">The vertical sigma value. Zero skips vertical blurring.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext GaussianBlur(
        this IImageProcessingContext source,
        float sigmaX,
        float sigmaY,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(new GaussianBlurProcessor(sigmaX, sigmaY, borderWrapModeX, borderWrapModeY));

    /// <summary>
    /// Applies a Gaussian blur to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <param name="sigma">The sigma value representing the weight of the blur along both axes.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext GaussianBlur(
        this IImageProcessingContext source,
        Rectangle rectangle,
        float sigma)
        => source.ApplyProcessor(new GaussianBlurProcessor(sigma), rectangle);

    /// <summary>
    /// Applies a Gaussian blur to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <param name="sigma">The sigma value representing the weight of the blur along both axes.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext GaussianBlur(
        this IImageProcessingContext source,
        Rectangle rectangle,
        float sigma,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(new GaussianBlurProcessor(sigma, borderWrapModeX, borderWrapModeY), rectangle);

    /// <summary>
    /// Applies an anisotropic Gaussian blur to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <param name="sigmaX">The horizontal sigma value. Zero skips horizontal blurring.</param>
    /// <param name="sigmaY">The vertical sigma value. Zero skips vertical blurring.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext GaussianBlur(
        this IImageProcessingContext source,
        Rectangle rectangle,
        float sigmaX,
        float sigmaY)
        => source.ApplyProcessor(new GaussianBlurProcessor(sigmaX, sigmaY), rectangle);

    /// <summary>
    /// Applies an anisotropic Gaussian blur to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <param name="sigmaX">The horizontal sigma value. Zero skips horizontal blurring.</param>
    /// <param name="sigmaY">The vertical sigma value. Zero skips vertical blurring.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext GaussianBlur(
        this IImageProcessingContext source,
        Rectangle rectangle,
        float sigmaX,
        float sigmaY,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(new GaussianBlurProcessor(sigmaX, sigmaY, borderWrapModeX, borderWrapModeY), rectangle);
}
