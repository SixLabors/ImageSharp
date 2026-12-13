// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing.Processors.Convolution;

namespace SixLabors.ImageSharp.Processing;

/// <summary>
/// Defines general convolution extensions to apply on an <see cref="Image"/>
/// using Mutate/Clone.
/// </summary>
public static class ConvolutionExtensions
{
    /// <summary>
    /// Applies a convolution filter to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="kernelXY">The convolution kernel to apply.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Convolve(this IImageProcessingContext source, DenseMatrix<float> kernelXY)
        => Convolve(source, kernelXY, false);

    /// <summary>
    /// Applies a convolution filter to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="kernelXY">The convolution kernel to apply.</param>
    /// <param name="preserveAlpha">Whether the original alpha channel is preserved instead of being convolved.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Convolve(this IImageProcessingContext source, DenseMatrix<float> kernelXY, bool preserveAlpha)
        => Convolve(source, kernelXY, preserveAlpha, BorderWrappingMode.Repeat, BorderWrappingMode.Repeat);

    /// <summary>
    /// Applies a convolution filter to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="kernelXY">The convolution kernel to apply.</param>
    /// <param name="preserveAlpha">Whether the original alpha channel is preserved instead of being convolved.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Convolve(
        this IImageProcessingContext source,
        DenseMatrix<float> kernelXY,
        bool preserveAlpha,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(new ConvolutionProcessor(in kernelXY, preserveAlpha, borderWrapModeX, borderWrapModeY));

    /// <summary>
    /// Applies a convolution filter with an explicit anchor and bias to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="kernelXY">The convolution kernel to apply.</param>
    /// <param name="anchor">The zero-based kernel anchor position within <paramref name="kernelXY"/>.</param>
    /// <param name="bias">The scalar bias added to each convolved channel.</param>
    /// <param name="preserveAlpha">Whether the original alpha channel is preserved instead of being convolved.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Convolve(
        this IImageProcessingContext source,
        DenseMatrix<float> kernelXY,
        Point anchor,
        float bias,
        bool preserveAlpha,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(new ConvolutionProcessor(in kernelXY, anchor, bias, preserveAlpha, borderWrapModeX, borderWrapModeY));

    /// <summary>
    /// Applies a convolution filter to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The rectangle structure that specifies the portion of the image object to alter.</param>
    /// <param name="kernelXY">The convolution kernel to apply.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Convolve(this IImageProcessingContext source, Rectangle rectangle, DenseMatrix<float> kernelXY)
        => Convolve(source, rectangle, kernelXY, false);

    /// <summary>
    /// Applies a convolution filter to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The rectangle structure that specifies the portion of the image object to alter.</param>
    /// <param name="kernelXY">The convolution kernel to apply.</param>
    /// <param name="preserveAlpha">Whether the original alpha channel is preserved instead of being convolved.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Convolve(this IImageProcessingContext source, Rectangle rectangle, DenseMatrix<float> kernelXY, bool preserveAlpha)
        => Convolve(source, rectangle, kernelXY, preserveAlpha, BorderWrappingMode.Repeat, BorderWrappingMode.Repeat);

    /// <summary>
    /// Applies a convolution filter to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The rectangle structure that specifies the portion of the image object to alter.</param>
    /// <param name="kernelXY">The convolution kernel to apply.</param>
    /// <param name="preserveAlpha">Whether the original alpha channel is preserved instead of being convolved.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Convolve(
        this IImageProcessingContext source,
        Rectangle rectangle,
        DenseMatrix<float> kernelXY,
        bool preserveAlpha,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(new ConvolutionProcessor(in kernelXY, preserveAlpha, borderWrapModeX, borderWrapModeY), rectangle);

    /// <summary>
    /// Applies a convolution filter with an explicit anchor and bias to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The rectangle structure that specifies the portion of the image object to alter.</param>
    /// <param name="kernelXY">The convolution kernel to apply.</param>
    /// <param name="anchor">The zero-based kernel anchor position within <paramref name="kernelXY"/>.</param>
    /// <param name="bias">The scalar bias added to each convolved channel.</param>
    /// <param name="preserveAlpha">Whether the original alpha channel is preserved instead of being convolved.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Convolve(
        this IImageProcessingContext source,
        Rectangle rectangle,
        DenseMatrix<float> kernelXY,
        Point anchor,
        float bias,
        bool preserveAlpha,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(new ConvolutionProcessor(in kernelXY, anchor, bias, preserveAlpha, borderWrapModeX, borderWrapModeY), rectangle);
}
