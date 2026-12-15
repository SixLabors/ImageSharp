// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing.Processors.Filters;

namespace SixLabors.ImageSharp.Processing;

/// <summary>
/// Defines per-channel color and alpha remapping extensions for an <see cref="Image"/>.
/// </summary>
/// <remarks>
/// These methods remap red, green, blue, and alpha channels independently with <see cref="ComponentTransferFunction"/> curves
/// for brightness, contrast, gamma, inversion, posterization, or custom tone curves.
/// </remarks>
public static class ComponentTransferExtensions
{
    /// <summary>
    /// Applies a component transfer function to the red, green, and blue channels of the image while leaving alpha unchanged.
    /// </summary>
    /// <param name="source">The image this method extends.</param>
    /// <param name="rgb">The transfer function applied to the red, green, and blue channels.</param>
    /// <returns>The <see cref="IImageProcessingContext"/> to allow chaining of operations.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="rgb"/> is <see langword="null"/>.</exception>
    public static IImageProcessingContext ComponentTransfer(
        this IImageProcessingContext source,
        ComponentTransferFunction rgb)
        => source.ApplyProcessor(new ComponentTransferProcessor(rgb));

    /// <summary>
    /// Applies a component transfer function to the red, green, and blue channels within the specified rectangle
    /// while leaving alpha unchanged.
    /// </summary>
    /// <param name="source">The image this method extends.</param>
    /// <param name="rgb">The transfer function applied to the red, green, and blue channels.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image to alter.</param>
    /// <returns>The <see cref="IImageProcessingContext"/> to allow chaining of operations.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="rgb"/> is <see langword="null"/>.</exception>
    public static IImageProcessingContext ComponentTransfer(
        this IImageProcessingContext source,
        ComponentTransferFunction rgb,
        Rectangle rectangle)
        => source.ApplyProcessor(new ComponentTransferProcessor(rgb), rectangle);

    /// <summary>
    /// Applies per-channel component transfer functions to the red, green, and blue channels of the image
    /// while leaving alpha unchanged.
    /// </summary>
    /// <param name="source">The image this method extends.</param>
    /// <param name="red">The transfer function applied to the red channel, or <see langword="null"/> to leave it unchanged.</param>
    /// <param name="green">The transfer function applied to the green channel, or <see langword="null"/> to leave it unchanged.</param>
    /// <param name="blue">The transfer function applied to the blue channel, or <see langword="null"/> to leave it unchanged.</param>
    /// <returns>The <see cref="IImageProcessingContext"/> to allow chaining of operations.</returns>
    public static IImageProcessingContext ComponentTransfer(
        this IImageProcessingContext source,
        ComponentTransferFunction? red,
        ComponentTransferFunction? green,
        ComponentTransferFunction? blue)
        => source.ApplyProcessor(new ComponentTransferProcessor(red, green, blue));

    /// <summary>
    /// Applies per-channel component transfer functions to the red, green, and blue channels within the specified rectangle
    /// while leaving alpha unchanged.
    /// </summary>
    /// <param name="source">The image this method extends.</param>
    /// <param name="red">The transfer function applied to the red channel, or <see langword="null"/> to leave it unchanged.</param>
    /// <param name="green">The transfer function applied to the green channel, or <see langword="null"/> to leave it unchanged.</param>
    /// <param name="blue">The transfer function applied to the blue channel, or <see langword="null"/> to leave it unchanged.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image to alter.</param>
    /// <returns>The <see cref="IImageProcessingContext"/> to allow chaining of operations.</returns>
    public static IImageProcessingContext ComponentTransfer(
        this IImageProcessingContext source,
        ComponentTransferFunction? red,
        ComponentTransferFunction? green,
        ComponentTransferFunction? blue,
        Rectangle rectangle)
        => source.ApplyProcessor(new ComponentTransferProcessor(red, green, blue), rectangle);

    /// <summary>
    /// Applies per-channel component transfer functions to the red, green, blue, and alpha channels of the image.
    /// </summary>
    /// <param name="source">The image this method extends.</param>
    /// <param name="red">The transfer function applied to the red channel, or <see langword="null"/> to leave it unchanged.</param>
    /// <param name="green">The transfer function applied to the green channel, or <see langword="null"/> to leave it unchanged.</param>
    /// <param name="blue">The transfer function applied to the blue channel, or <see langword="null"/> to leave it unchanged.</param>
    /// <param name="alpha">The transfer function applied to the alpha channel, or <see langword="null"/> to leave it unchanged.</param>
    /// <returns>The <see cref="IImageProcessingContext"/> to allow chaining of operations.</returns>
    public static IImageProcessingContext ComponentTransfer(
        this IImageProcessingContext source,
        ComponentTransferFunction? red,
        ComponentTransferFunction? green,
        ComponentTransferFunction? blue,
        ComponentTransferFunction? alpha)
        => source.ApplyProcessor(new ComponentTransferProcessor(red, green, blue, alpha));

    /// <summary>
    /// Applies per-channel component transfer functions to the red, green, blue, and alpha channels within the specified rectangle.
    /// </summary>
    /// <param name="source">The image this method extends.</param>
    /// <param name="red">The transfer function applied to the red channel, or <see langword="null"/> to leave it unchanged.</param>
    /// <param name="green">The transfer function applied to the green channel, or <see langword="null"/> to leave it unchanged.</param>
    /// <param name="blue">The transfer function applied to the blue channel, or <see langword="null"/> to leave it unchanged.</param>
    /// <param name="alpha">The transfer function applied to the alpha channel, or <see langword="null"/> to leave it unchanged.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image to alter.</param>
    /// <returns>The <see cref="IImageProcessingContext"/> to allow chaining of operations.</returns>
    public static IImageProcessingContext ComponentTransfer(
        this IImageProcessingContext source,
        ComponentTransferFunction? red,
        ComponentTransferFunction? green,
        ComponentTransferFunction? blue,
        ComponentTransferFunction? alpha,
        Rectangle rectangle)
        => source.ApplyProcessor(new ComponentTransferProcessor(red, green, blue, alpha), rectangle);
}
