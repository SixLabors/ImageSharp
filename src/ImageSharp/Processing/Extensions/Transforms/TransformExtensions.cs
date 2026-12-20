// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.Processing.Processors.Convolution;
using SixLabors.ImageSharp.Processing.Processors.Transforms;

namespace SixLabors.ImageSharp.Processing;

/// <summary>
/// Defines extensions that allow the application of composable transform operations
/// on an <see cref="IImageProcessingContext"/> using Mutate/Clone.
/// </summary>
public static class TransformExtensions
{
    /// <summary>
    /// Performs an affine transform of an image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="builder">The affine transform builder.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Transform(
        this IImageProcessingContext source,
        AffineTransformBuilder builder) =>
        Transform(source, builder, KnownResamplers.Bicubic);

    /// <summary>
    /// Performs an affine transform of an image using the specified sampling algorithm.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="builder">The affine transform builder.</param>
    /// <param name="sampler">The <see cref="IResampler"/> to perform the resampling.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Transform(
        this IImageProcessingContext source,
        AffineTransformBuilder builder,
        IResampler sampler) =>
        source.Transform(new Rectangle(Point.Empty, source.GetCurrentSize()), builder, sampler);

    /// <summary>
    /// Performs an affine transform of an image using the specified sampling algorithm and border wrapping modes.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="builder">The affine transform builder.</param>
    /// <param name="sampler">The <see cref="IResampler"/> to perform the resampling.</param>
    /// <param name="borderWrapModeX">The wrapping mode for pixels outside the horizontal source bounds.</param>
    /// <param name="borderWrapModeY">The wrapping mode for pixels outside the vertical source bounds.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Transform(
        this IImageProcessingContext source,
        AffineTransformBuilder builder,
        IResampler sampler,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY) =>
        source.Transform(
            new Rectangle(Point.Empty, source.GetCurrentSize()),
            builder,
            sampler,
            borderWrapModeX,
            borderWrapModeY);

    /// <summary>
    /// Performs an affine transform of an image using the specified sampling algorithm.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="sourceRectangle">The source rectangle.</param>
    /// <param name="builder">The affine transform builder.</param>
    /// <param name="sampler">The <see cref="IResampler"/> to perform the resampling.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Transform(
        this IImageProcessingContext source,
        Rectangle sourceRectangle,
        AffineTransformBuilder builder,
        IResampler sampler) =>
        source.Transform(sourceRectangle, builder, sampler, BorderWrappingMode.None, BorderWrappingMode.None);

    /// <summary>
    /// Performs an affine transform of an image using the specified sampling algorithm and border wrapping modes.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="sourceRectangle">The source rectangle.</param>
    /// <param name="builder">The affine transform builder.</param>
    /// <param name="sampler">The <see cref="IResampler"/> to perform the resampling.</param>
    /// <param name="borderWrapModeX">The wrapping mode for pixels outside the horizontal source bounds.</param>
    /// <param name="borderWrapModeY">The wrapping mode for pixels outside the vertical source bounds.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Transform(
        this IImageProcessingContext source,
        Rectangle sourceRectangle,
        AffineTransformBuilder builder,
        IResampler sampler,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
    {
        Matrix3x2 transform = builder.BuildMatrix(sourceRectangle);
        Size targetDimensions = TransformUtilities.GetTransformedCanvasSize(transform, sourceRectangle.Size);
        return source.Transform(sourceRectangle, transform, targetDimensions, sampler, borderWrapModeX, borderWrapModeY);
    }

    /// <summary>
    /// Performs an affine transform of an image using the specified sampling algorithm.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="sourceRectangle">The source rectangle. Fractional edges set the exact limits for wrapping.</param>
    /// <param name="transform">The transformation matrix.</param>
    /// <param name="targetDimensions">The size of the result image.</param>
    /// <param name="sampler">The <see cref="IResampler"/> to perform the resampling.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Transform(
        this IImageProcessingContext source,
        RectangleF sourceRectangle,
        Matrix3x2 transform,
        Size targetDimensions,
        IResampler sampler)
        => source.Transform(
            sourceRectangle,
            transform,
            targetDimensions,
            sampler,
            BorderWrappingMode.None,
            BorderWrappingMode.None);

    /// <summary>
    /// Performs an affine transform of an image using the specified sampling algorithm and border wrapping modes.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="sourceRectangle">The source rectangle. Fractional edges set the exact limits for wrapping.</param>
    /// <param name="transform">The transformation matrix.</param>
    /// <param name="targetDimensions">The size of the result image.</param>
    /// <param name="sampler">The <see cref="IResampler"/> to perform the resampling.</param>
    /// <param name="borderWrapModeX">The wrapping mode for pixels outside the horizontal source bounds.</param>
    /// <param name="borderWrapModeY">The wrapping mode for pixels outside the vertical source bounds.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Transform(
        this IImageProcessingContext source,
        RectangleF sourceRectangle,
        Matrix3x2 transform,
        Size targetDimensions,
        IResampler sampler,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(
            new AffineTransformProcessor(sourceRectangle, transform, sampler, targetDimensions, borderWrapModeX, borderWrapModeY));

    /// <summary>
    /// Performs a projective transform of an image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="builder">The projective transform builder.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Transform(
        this IImageProcessingContext source,
        ProjectiveTransformBuilder builder) =>
        Transform(source, builder, KnownResamplers.Bicubic);

    /// <summary>
    /// Performs a projective transform of an image using the specified sampling algorithm.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="builder">The projective transform builder.</param>
    /// <param name="sampler">The <see cref="IResampler"/> to perform the resampling.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Transform(
        this IImageProcessingContext source,
        ProjectiveTransformBuilder builder,
        IResampler sampler) =>
        source.Transform(new Rectangle(Point.Empty, source.GetCurrentSize()), builder, sampler);

    /// <summary>
    /// Performs a projective transform of an image using the specified sampling algorithm and border wrapping modes.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="builder">The projective transform builder.</param>
    /// <param name="sampler">The <see cref="IResampler"/> to perform the resampling.</param>
    /// <param name="borderWrapModeX">The wrapping mode for pixels outside the horizontal source bounds.</param>
    /// <param name="borderWrapModeY">The wrapping mode for pixels outside the vertical source bounds.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Transform(
        this IImageProcessingContext source,
        ProjectiveTransformBuilder builder,
        IResampler sampler,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY) =>
        source.Transform(
            new Rectangle(Point.Empty, source.GetCurrentSize()),
            builder,
            sampler,
            borderWrapModeX,
            borderWrapModeY);

    /// <summary>
    /// Performs a projective transform of an image using the specified sampling algorithm.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="sourceRectangle">The source rectangle.</param>
    /// <param name="builder">The projective transform builder.</param>
    /// <param name="sampler">The <see cref="IResampler"/> to perform the resampling.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Transform(
        this IImageProcessingContext source,
        Rectangle sourceRectangle,
        ProjectiveTransformBuilder builder,
        IResampler sampler) =>
        source.Transform(sourceRectangle, builder, sampler, BorderWrappingMode.None, BorderWrappingMode.None);

    /// <summary>
    /// Performs a projective transform of an image using the specified sampling algorithm and border wrapping modes.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="sourceRectangle">The source rectangle.</param>
    /// <param name="builder">The projective transform builder.</param>
    /// <param name="sampler">The <see cref="IResampler"/> to perform the resampling.</param>
    /// <param name="borderWrapModeX">The wrapping mode for pixels outside the horizontal source bounds.</param>
    /// <param name="borderWrapModeY">The wrapping mode for pixels outside the vertical source bounds.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Transform(
        this IImageProcessingContext source,
        Rectangle sourceRectangle,
        ProjectiveTransformBuilder builder,
        IResampler sampler,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
    {
        Matrix4x4 transform = builder.BuildMatrix(sourceRectangle);
        Size targetDimensions = TransformUtilities.GetTransformedCanvasSize(transform, sourceRectangle.Size);
        return source.Transform(sourceRectangle, transform, targetDimensions, sampler, borderWrapModeX, borderWrapModeY);
    }

    /// <summary>
    /// Performs a projective transform of an image using the specified sampling algorithm.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="sourceRectangle">The source rectangle. Fractional edges set the exact limits for wrapping.</param>
    /// <param name="transform">The transformation matrix.</param>
    /// <param name="targetDimensions">The size of the result image.</param>
    /// <param name="sampler">The <see cref="IResampler"/> to perform the resampling.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Transform(
        this IImageProcessingContext source,
        RectangleF sourceRectangle,
        Matrix4x4 transform,
        Size targetDimensions,
        IResampler sampler)
        => source.Transform(
            sourceRectangle,
            transform,
            targetDimensions,
            sampler,
            BorderWrappingMode.None,
            BorderWrappingMode.None);

    /// <summary>
    /// Performs a projective transform of an image using the specified sampling algorithm and border wrapping modes.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="sourceRectangle">The source rectangle. Fractional edges set the exact limits for wrapping.</param>
    /// <param name="transform">The transformation matrix.</param>
    /// <param name="targetDimensions">The size of the result image.</param>
    /// <param name="sampler">The <see cref="IResampler"/> to perform the resampling.</param>
    /// <param name="borderWrapModeX">The wrapping mode for pixels outside the horizontal source bounds.</param>
    /// <param name="borderWrapModeY">The wrapping mode for pixels outside the vertical source bounds.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Transform(
        this IImageProcessingContext source,
        RectangleF sourceRectangle,
        Matrix4x4 transform,
        Size targetDimensions,
        IResampler sampler,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(
            new ProjectiveTransformProcessor(sourceRectangle, transform, sampler, targetDimensions, borderWrapModeX, borderWrapModeY));
}
