// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing.Processors.Convolution;

namespace SixLabors.ImageSharp.Processing;

/// <summary>
/// Defines Gaussian sharpening extensions to apply on an <see cref="Image"/>
/// using Mutate/Clone.
/// </summary>
/// <remarks>Gaussian sharpening limits each axis to a sigma of 532 pixels and a radius of 1,596 pixels.</remarks>
public static class GaussianSharpenExtensions
{
    /// <summary>
    /// Applies a Gaussian sharpening filter to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext GaussianSharpen(this IImageProcessingContext source)
        => source.ApplyProcessor(new GaussianSharpenProcessor());

    /// <summary>
    /// Applies a Gaussian sharpening filter to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="sigma">The sigma value representing the weight of the blur.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext GaussianSharpen(this IImageProcessingContext source, float sigma)
        => source.ApplyProcessor(new GaussianSharpenProcessor(sigma));

    /// <summary>
    /// Applies a Gaussian sharpening filter to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="sigma">The sigma value representing the weight of the blur.</param>
    /// <param name="amount">The sharpening strength multiplier.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext GaussianSharpen(this IImageProcessingContext source, float sigma, float amount)
        => source.ApplyProcessor(new GaussianSharpenProcessor(sigma, amount));

    /// <summary>
    /// Applies a Gaussian sharpening filter to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="sigma">The sigma value representing the weight of the blur.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext GaussianSharpen(
        this IImageProcessingContext source,
        float sigma,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(new GaussianSharpenProcessor(sigma, borderWrapModeX, borderWrapModeY));

    /// <summary>
    /// Applies a Gaussian sharpening filter to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="sigma">The sigma value representing the weight of the blur.</param>
    /// <param name="amount">The sharpening strength multiplier.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext GaussianSharpen(
        this IImageProcessingContext source,
        float sigma,
        float amount,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(new GaussianSharpenProcessor(sigma, amount, borderWrapModeX, borderWrapModeY));

    /// <summary>
    /// Applies a Gaussian sharpening filter to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <param name="sigma">The sigma value representing the weight of the blur.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext GaussianSharpen(
        this IImageProcessingContext source,
        Rectangle rectangle,
        float sigma)
        => source.ApplyProcessor(new GaussianSharpenProcessor(sigma), rectangle);

    /// <summary>
    /// Applies a Gaussian sharpening filter to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <param name="sigma">The sigma value representing the weight of the blur.</param>
    /// <param name="amount">The sharpening strength multiplier.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext GaussianSharpen(
        this IImageProcessingContext source,
        Rectangle rectangle,
        float sigma,
        float amount)
        => source.ApplyProcessor(new GaussianSharpenProcessor(sigma, amount), rectangle);

    /// <summary>
    /// Applies a Gaussian sharpening filter to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <param name="sigma">The sigma value representing the weight of the blur.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext GaussianSharpen(
        this IImageProcessingContext source,
        Rectangle rectangle,
        float sigma,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(new GaussianSharpenProcessor(sigma, borderWrapModeX, borderWrapModeY), rectangle);

    /// <summary>
    /// Applies a Gaussian sharpening filter to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <param name="sigma">The sigma value representing the weight of the blur.</param>
    /// <param name="amount">The sharpening strength multiplier.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext GaussianSharpen(
        this IImageProcessingContext source,
        Rectangle rectangle,
        float sigma,
        float amount,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(new GaussianSharpenProcessor(sigma, amount, borderWrapModeX, borderWrapModeY), rectangle);
}
