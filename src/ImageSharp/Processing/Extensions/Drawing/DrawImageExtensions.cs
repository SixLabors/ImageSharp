// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing.Processors.Drawing;

namespace SixLabors.ImageSharp.Processing;

/// <summary>
/// Adds extensions that allow the drawing of images to the <see cref="Image{TPixel}"/> type.
/// </summary>
public static class DrawImageExtensions
{
    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        float opacity)
        => DrawImage(source, foreground, opacity, 0);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <param name="foregroundRepeatCount">
    /// The number of times the foreground frames are allowed to loop while applying this operation across successive frames.
    /// A value of 0 means loop indefinitely.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        float opacity,
        int foregroundRepeatCount)
        => DrawImage(source, foreground, Point.Empty, opacity, foregroundRepeatCount);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="foregroundRectangle">The rectangle structure that specifies the portion of the image to draw.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Rectangle foregroundRectangle,
        float opacity)
        => DrawImage(source, foreground, foregroundRectangle, opacity, 0);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="foregroundRectangle">The rectangle structure that specifies the portion of the image to draw.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <param name="foregroundRepeatCount">
    /// The number of times the foreground frames are allowed to loop while applying this operation across successive frames.
    /// A value of 0 means loop indefinitely.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Rectangle foregroundRectangle,
        float opacity,
        int foregroundRepeatCount)
        => DrawImage(source, foreground, Point.Empty, foregroundRectangle, opacity, foregroundRepeatCount);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="colorBlending">The color blending mode.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        PixelColorBlendingMode colorBlending,
        float opacity)
        => DrawImage(source, foreground, colorBlending, opacity, 0);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="colorBlending">The color blending mode.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <param name="foregroundRepeatCount">
    /// The number of times the foreground frames are allowed to loop while applying this operation across successive frames.
    /// A value of 0 means loop indefinitely.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        PixelColorBlendingMode colorBlending,
        float opacity,
        int foregroundRepeatCount)
        => DrawImage(source, foreground, Point.Empty, colorBlending, opacity, foregroundRepeatCount);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="foregroundRectangle">The rectangle structure that specifies the portion of the image to draw.</param>
    /// <param name="colorBlending">The color blending mode.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Rectangle foregroundRectangle,
        PixelColorBlendingMode colorBlending,
        float opacity)
        => DrawImage(source, foreground, foregroundRectangle, colorBlending, opacity, 0);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="foregroundRectangle">The rectangle structure that specifies the portion of the image to draw.</param>
    /// <param name="colorBlending">The color blending mode.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <param name="foregroundRepeatCount">
    /// The number of times the foreground frames are allowed to loop while applying this operation across successive frames.
    /// A value of 0 means loop indefinitely.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Rectangle foregroundRectangle,
        PixelColorBlendingMode colorBlending,
        float opacity,
        int foregroundRepeatCount)
        => DrawImage(source, foreground, Point.Empty, foregroundRectangle, colorBlending, opacity, foregroundRepeatCount);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="colorBlending">The color blending mode.</param>
    /// <param name="alphaComposition">The alpha composition mode.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        PixelColorBlendingMode colorBlending,
        PixelAlphaCompositionMode alphaComposition,
        float opacity)
        => DrawImage(source, foreground, colorBlending, alphaComposition, opacity, 0);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="colorBlending">The color blending mode.</param>
    /// <param name="alphaComposition">The alpha composition mode.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <param name="foregroundRepeatCount">
    /// The number of times the foreground frames are allowed to loop while applying this operation across successive frames.
    /// A value of 0 means loop indefinitely.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        PixelColorBlendingMode colorBlending,
        PixelAlphaCompositionMode alphaComposition,
        float opacity,
        int foregroundRepeatCount)
        => DrawImage(source, foreground, Point.Empty, colorBlending, alphaComposition, opacity, foregroundRepeatCount);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="foregroundRectangle">The rectangle structure that specifies the portion of the image to draw.</param>
    /// <param name="colorBlending">The color blending mode.</param>
    /// <param name="alphaComposition">The alpha composition mode.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Rectangle foregroundRectangle,
        PixelColorBlendingMode colorBlending,
        PixelAlphaCompositionMode alphaComposition,
        float opacity)
        => DrawImage(source, foreground, foregroundRectangle, colorBlending, alphaComposition, opacity, 0);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="foregroundRectangle">The rectangle structure that specifies the portion of the image to draw.</param>
    /// <param name="colorBlending">The color blending mode.</param>
    /// <param name="alphaComposition">The alpha composition mode.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <param name="foregroundRepeatCount">
    /// The number of times the foreground frames are allowed to loop while applying this operation across successive frames.
    /// A value of 0 means loop indefinitely.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Rectangle foregroundRectangle,
        PixelColorBlendingMode colorBlending,
        PixelAlphaCompositionMode alphaComposition,
        float opacity,
        int foregroundRepeatCount)
        => DrawImage(source, foreground, Point.Empty, foregroundRectangle, colorBlending, alphaComposition, opacity, foregroundRepeatCount);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="options">The options, including the blending type and blending amount.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        GraphicsOptions options)
        => DrawImage(source, foreground, options, 0);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="options">The options, including the blending type and blending amount.</param>
    /// <param name="foregroundRepeatCount">
    /// The number of times the foreground frames are allowed to loop while applying this operation across successive frames.
    /// A value of 0 means loop indefinitely.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        GraphicsOptions options,
        int foregroundRepeatCount)
        => DrawImage(source, foreground, Point.Empty, options, foregroundRepeatCount);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="foregroundRectangle">The rectangle structure that specifies the portion of the image to draw.</param>
    /// <param name="options">The options, including the blending type and blending amount.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Rectangle foregroundRectangle,
        GraphicsOptions options)
        => DrawImage(source, foreground, foregroundRectangle, options, 0);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="foregroundRectangle">The rectangle structure that specifies the portion of the image to draw.</param>
    /// <param name="options">The options, including the blending type and blending amount.</param>
    /// <param name="foregroundRepeatCount">
    /// The number of times the foreground frames are allowed to loop while applying this operation across successive frames.
    /// A value of 0 means loop indefinitely.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Rectangle foregroundRectangle,
        GraphicsOptions options,
        int foregroundRepeatCount)
        => DrawImage(source, foreground, Point.Empty, foregroundRectangle, options, foregroundRepeatCount);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="backgroundLocation">The location on the currently processing image at which to draw.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Point backgroundLocation,
        float opacity)
        => DrawImage(source, foreground, backgroundLocation, opacity, 0);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="backgroundLocation">The location on the currently processing image at which to draw.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <param name="foregroundRepeatCount">
    /// The number of times the foreground frames are allowed to loop while applying this operation across successive frames.
    /// A value of 0 means loop indefinitely.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Point backgroundLocation,
        float opacity,
        int foregroundRepeatCount)
    {
        GraphicsOptions options = source.GetGraphicsOptions();

        return options.ArithmeticBlend is ArithmeticBlend blend
            ? DrawImage(source, foreground, backgroundLocation, blend, opacity, foregroundRepeatCount)
            : DrawImage(source, foreground, backgroundLocation, options.ColorBlendingMode, options.AlphaCompositionMode, opacity, foregroundRepeatCount);
    }

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="backgroundLocation">The location on the currently processing image at which to draw.</param>
    /// <param name="foregroundRectangle">The rectangle structure that specifies the portion of the image to draw.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Point backgroundLocation,
        Rectangle foregroundRectangle,
        float opacity)
        => DrawImage(source, foreground, backgroundLocation, foregroundRectangle, opacity, 0);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="backgroundLocation">The location on the currently processing image at which to draw.</param>
    /// <param name="foregroundRectangle">The rectangle structure that specifies the portion of the image to draw.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <param name="foregroundRepeatCount">
    /// The number of times the foreground frames are allowed to loop while applying this operation across successive frames.
    /// A value of 0 means loop indefinitely.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Point backgroundLocation,
        Rectangle foregroundRectangle,
        float opacity,
        int foregroundRepeatCount)
    {
        GraphicsOptions options = source.GetGraphicsOptions();

        return options.ArithmeticBlend is ArithmeticBlend blend
            ? DrawImage(source, foreground, backgroundLocation, foregroundRectangle, blend, opacity, foregroundRepeatCount)
            : DrawImage(
                source,
                foreground,
                backgroundLocation,
                foregroundRectangle,
                options.ColorBlendingMode,
                options.AlphaCompositionMode,
                opacity,
                foregroundRepeatCount);
    }

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="backgroundLocation">The location on the currently processing image at which to draw.</param>
    /// <param name="colorBlending">The color blending to apply.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Point backgroundLocation,
        PixelColorBlendingMode colorBlending,
        float opacity)
        => DrawImage(source, foreground, backgroundLocation, colorBlending, opacity, 0);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="backgroundLocation">The location on the currently processing image at which to draw.</param>
    /// <param name="colorBlending">The color blending to apply.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <param name="foregroundRepeatCount">
    /// The number of times the foreground frames are allowed to loop while applying this operation across successive frames.
    /// A value of 0 means loop indefinitely.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Point backgroundLocation,
        PixelColorBlendingMode colorBlending,
        float opacity,
        int foregroundRepeatCount)
        => DrawImage(source, foreground, backgroundLocation, colorBlending, source.GetGraphicsOptions().AlphaCompositionMode, opacity, foregroundRepeatCount);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="backgroundLocation">The location on the currently processing image at which to draw.</param>
    /// <param name="foregroundRectangle">The rectangle structure that specifies the portion of the image to draw.</param>
    /// <param name="colorBlending">The color blending to apply.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Point backgroundLocation,
        Rectangle foregroundRectangle,
        PixelColorBlendingMode colorBlending,
        float opacity)
        => DrawImage(source, foreground, backgroundLocation, foregroundRectangle, colorBlending, opacity, 0);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="backgroundLocation">The location on the currently processing image at which to draw.</param>
    /// <param name="foregroundRectangle">The rectangle structure that specifies the portion of the image to draw.</param>
    /// <param name="colorBlending">The color blending to apply.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <param name="foregroundRepeatCount">
    /// The number of times the foreground frames are allowed to loop while applying this operation across successive frames.
    /// A value of 0 means loop indefinitely.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Point backgroundLocation,
        Rectangle foregroundRectangle,
        PixelColorBlendingMode colorBlending,
        float opacity,
        int foregroundRepeatCount)
        => DrawImage(
            source,
            foreground,
            backgroundLocation,
            foregroundRectangle,
            colorBlending,
            source.GetGraphicsOptions().AlphaCompositionMode,
            opacity,
            foregroundRepeatCount);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="backgroundLocation">The location on the currently processing image at which to draw.</param>
    /// <param name="options">The options containing the blend mode and opacity.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Point backgroundLocation,
        GraphicsOptions options)
        => DrawImage(source, foreground, backgroundLocation, options, 0);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="backgroundLocation">The location on the currently processing image at which to draw.</param>
    /// <param name="options">The options containing the blend mode and opacity.</param>
    /// <param name="foregroundRepeatCount">
    /// The number of times the foreground frames are allowed to loop while applying this operation across successive frames.
    /// A value of 0 means loop indefinitely.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Point backgroundLocation,
        GraphicsOptions options,
        int foregroundRepeatCount)
    {
        Guard.NotNull(foreground, nameof(foreground));
        Guard.NotNull(options, nameof(options));

        return options.ArithmeticBlend is ArithmeticBlend blend
            ? source.ApplyProcessor(
                new DrawImageProcessor(
                    foreground,
                    backgroundLocation,
                    foreground.Bounds,
                    blend,
                    options.BlendPercentage,
                    foregroundRepeatCount)
                {
                    Compand = options.Compand
                })
            : source.ApplyProcessor(
                new DrawImageProcessor(
                    foreground,
                    backgroundLocation,
                    foreground.Bounds,
                    options.ColorBlendingMode,
                    options.AlphaCompositionMode,
                    options.BlendPercentage,
                    foregroundRepeatCount)
                {
                    Compand = options.Compand
                });
    }

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="backgroundLocation">The location on the currently processing image at which to draw.</param>
    /// <param name="foregroundRectangle">The rectangle structure that specifies the portion of the image to draw.</param>
    /// <param name="options">The options containing the blend mode and opacity.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Point backgroundLocation,
        Rectangle foregroundRectangle,
        GraphicsOptions options)
        => DrawImage(source, foreground, backgroundLocation, foregroundRectangle, options, 0);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="backgroundLocation">The location on the currently processing image at which to draw.</param>
    /// <param name="foregroundRectangle">The rectangle structure that specifies the portion of the image to draw.</param>
    /// <param name="options">The options containing the blend mode and opacity.</param>
    /// <param name="foregroundRepeatCount">
    /// The number of times the foreground frames are allowed to loop while applying this operation across successive frames.
    /// A value of 0 means loop indefinitely.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Point backgroundLocation,
        Rectangle foregroundRectangle,
        GraphicsOptions options,
        int foregroundRepeatCount)
    {
        Guard.NotNull(foreground, nameof(foreground));
        Guard.NotNull(options, nameof(options));

        return options.ArithmeticBlend is ArithmeticBlend blend
            ? source.ApplyProcessor(
                new DrawImageProcessor(
                    foreground,
                    backgroundLocation,
                    foregroundRectangle,
                    blend,
                    options.BlendPercentage,
                    foregroundRepeatCount)
                {
                    Compand = options.Compand
                })
            : source.ApplyProcessor(
                new DrawImageProcessor(
                    foreground,
                    backgroundLocation,
                    foregroundRectangle,
                    options.ColorBlendingMode,
                    options.AlphaCompositionMode,
                    options.BlendPercentage,
                    foregroundRepeatCount)
                {
                    Compand = options.Compand
                },
                foregroundRectangle);
    }

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="backgroundLocation">The location on the currently processing image at which to draw.</param>
    /// <param name="colorBlending">The color blending to apply.</param>
    /// <param name="alphaComposition">The alpha composition mode.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Point backgroundLocation,
        PixelColorBlendingMode colorBlending,
        PixelAlphaCompositionMode alphaComposition,
        float opacity)
        => DrawImage(source, foreground, backgroundLocation, colorBlending, alphaComposition, opacity, 0);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="backgroundLocation">The location on the currently processing image at which to draw.</param>
    /// <param name="colorBlending">The color blending to apply.</param>
    /// <param name="alphaComposition">The alpha composition mode.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <param name="foregroundRepeatCount">
    /// The number of times the foreground frames are allowed to loop while applying this operation across successive frames.
    /// A value of 0 means loop indefinitely.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Point backgroundLocation,
        PixelColorBlendingMode colorBlending,
        PixelAlphaCompositionMode alphaComposition,
        float opacity,
        int foregroundRepeatCount)
        => source.ApplyProcessor(
            new DrawImageProcessor(foreground, backgroundLocation, foreground.Bounds, colorBlending, alphaComposition, opacity, foregroundRepeatCount));

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="backgroundLocation">The location on the currently processing image at which to draw.</param>
    /// <param name="foregroundRectangle">The rectangle structure that specifies the portion of the image to draw.</param>
    /// <param name="colorBlending">The color blending to apply.</param>
    /// <param name="alphaComposition">The alpha composition mode.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Point backgroundLocation,
        Rectangle foregroundRectangle,
        PixelColorBlendingMode colorBlending,
        PixelAlphaCompositionMode alphaComposition,
        float opacity)
        => DrawImage(source, foreground, backgroundLocation, foregroundRectangle, colorBlending, alphaComposition, opacity, 0);

    /// <summary>
    /// Draws the given image together with the currently processing image by blending their pixels.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="backgroundLocation">The location on the currently processing image at which to draw.</param>
    /// <param name="foregroundRectangle">The rectangle structure that specifies the portion of the image to draw.</param>
    /// <param name="colorBlending">The color blending to apply.</param>
    /// <param name="alphaComposition">The alpha composition mode.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <param name="foregroundRepeatCount">
    /// The number of times the foreground frames are allowed to loop while applying this operation across successive frames.
    /// A value of 0 means loop indefinitely.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Point backgroundLocation,
        Rectangle foregroundRectangle,
        PixelColorBlendingMode colorBlending,
        PixelAlphaCompositionMode alphaComposition,
        float opacity,
        int foregroundRepeatCount) =>
        source.ApplyProcessor(
            new DrawImageProcessor(foreground, backgroundLocation, foregroundRectangle, colorBlending, alphaComposition, opacity, foregroundRepeatCount),
            foregroundRectangle);

    /// <summary>
    /// Draws the given image together with the currently processing image using arithmetic composition.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="arithmeticBlend">The arithmetic composition coefficients.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="foreground"/> is <see langword="null"/>.</exception>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        ArithmeticBlend arithmeticBlend)
        => DrawImage(source, foreground, Point.Empty, arithmeticBlend, 1F, 0);

    /// <summary>
    /// Draws the given image together with the currently processing image using arithmetic composition.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="arithmeticBlend">The arithmetic composition coefficients.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="foreground"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="opacity"/> is outside the range 0 to 1.</exception>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        ArithmeticBlend arithmeticBlend,
        float opacity)
        => DrawImage(source, foreground, Point.Empty, arithmeticBlend, opacity, 0);

    /// <summary>
    /// Draws the given image together with the currently processing image using arithmetic composition.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="foregroundRectangle">The rectangle structure that specifies the portion of the image to draw.</param>
    /// <param name="arithmeticBlend">The arithmetic composition coefficients.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="foreground"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="opacity"/> is outside the range 0 to 1.</exception>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Rectangle foregroundRectangle,
        ArithmeticBlend arithmeticBlend,
        float opacity)
        => DrawImage(source, foreground, Point.Empty, foregroundRectangle, arithmeticBlend, opacity, 0);

    /// <summary>
    /// Draws the given image together with the currently processing image using arithmetic composition.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="backgroundLocation">The location on the currently processing image at which to draw.</param>
    /// <param name="arithmeticBlend">The arithmetic composition coefficients.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="foreground"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="opacity"/> is outside the range 0 to 1.</exception>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Point backgroundLocation,
        ArithmeticBlend arithmeticBlend,
        float opacity)
        => DrawImage(source, foreground, backgroundLocation, arithmeticBlend, opacity, 0);

    /// <summary>
    /// Draws the given image together with the currently processing image using arithmetic composition.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="backgroundLocation">The location on the currently processing image at which to draw.</param>
    /// <param name="arithmeticBlend">The arithmetic composition coefficients.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <param name="foregroundRepeatCount">
    /// The number of times the foreground frames are allowed to loop while applying this operation across successive frames.
    /// A value of 0 means loop indefinitely.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="foreground"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="opacity"/> is outside the range 0 to 1, or <paramref name="foregroundRepeatCount"/> is negative.
    /// </exception>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Point backgroundLocation,
        ArithmeticBlend arithmeticBlend,
        float opacity,
        int foregroundRepeatCount)
        => source.ApplyProcessor(
            new DrawImageProcessor(foreground, backgroundLocation, arithmeticBlend, opacity, foregroundRepeatCount));

    /// <summary>
    /// Draws the given image together with the currently processing image using arithmetic composition.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="backgroundLocation">The location on the currently processing image at which to draw.</param>
    /// <param name="foregroundRectangle">The rectangle structure that specifies the portion of the image to draw.</param>
    /// <param name="arithmeticBlend">The arithmetic composition coefficients.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="foreground"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="opacity"/> is outside the range 0 to 1.</exception>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Point backgroundLocation,
        Rectangle foregroundRectangle,
        ArithmeticBlend arithmeticBlend,
        float opacity)
        => DrawImage(source, foreground, backgroundLocation, foregroundRectangle, arithmeticBlend, opacity, 0);

    /// <summary>
    /// Draws the given image together with the currently processing image using arithmetic composition.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="foreground">The image to draw on the currently processing image.</param>
    /// <param name="backgroundLocation">The location on the currently processing image at which to draw.</param>
    /// <param name="foregroundRectangle">The rectangle structure that specifies the portion of the image to draw.</param>
    /// <param name="arithmeticBlend">The arithmetic composition coefficients.</param>
    /// <param name="opacity">The opacity of the image to draw. Must be between 0 and 1.</param>
    /// <param name="foregroundRepeatCount">
    /// The number of times the foreground frames are allowed to loop while applying this operation across successive frames.
    /// A value of 0 means loop indefinitely.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="foreground"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="opacity"/> is outside the range 0 to 1, or <paramref name="foregroundRepeatCount"/> is negative.
    /// </exception>
    public static IImageProcessingContext DrawImage(
        this IImageProcessingContext source,
        Image foreground,
        Point backgroundLocation,
        Rectangle foregroundRectangle,
        ArithmeticBlend arithmeticBlend,
        float opacity,
        int foregroundRepeatCount)
        => source.ApplyProcessor(
            new DrawImageProcessor(foreground, backgroundLocation, foregroundRectangle, arithmeticBlend, opacity, foregroundRepeatCount));
}
