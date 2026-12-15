// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing.Processors.Effects;

namespace SixLabors.ImageSharp.Processing;

/// <summary>
/// Defines 3D surface lighting extensions for an <see cref="Image"/>.
/// </summary>
/// <remarks>
/// These methods read one normalized channel as a bump height map and shade the resulting 3D surface
/// with a <see cref="LightSource"/> and a <see cref="LightingModel"/>.
/// </remarks>
public static class LightingExtensions
{
    /// <summary>
    /// Shades the image as a 3D height map with surface scale 1 and <see cref="PixelComponent.Alpha"/> as the height component.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="light">The 3D light source in pixel space.</param>
    /// <param name="model">The surface shading model.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="light"/> or <paramref name="model"/> is <see langword="null"/>.
    /// </exception>
    public static IImageProcessingContext Light(
        this IImageProcessingContext source,
        LightSource light,
        LightingModel model)
        => source.ApplyProcessor(new LightingProcessor(light, model));

    /// <summary>
    /// Shades the target rectangle as a 3D height map with surface scale 1 and <see cref="PixelComponent.Alpha"/> as the height component.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="light">The 3D light source in pixel space.</param>
    /// <param name="model">The surface shading model.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> that specifies the target rectangle to shade.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="light"/> or <paramref name="model"/> is <see langword="null"/>.
    /// </exception>
    public static IImageProcessingContext Light(
        this IImageProcessingContext source,
        LightSource light,
        LightingModel model,
        Rectangle rectangle)
        => source.ApplyProcessor(new LightingProcessor(light, model), rectangle);

    /// <summary>
    /// Shades the image as a 3D height map with <see cref="PixelComponent.Alpha"/> as the height component.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="light">The 3D light source in pixel space.</param>
    /// <param name="model">The surface shading model.</param>
    /// <param name="surfaceScale">
    /// The height of the 3D surface in pixels when the height component is 1.
    /// Larger positive values increase relief depth, 0 flattens the surface, and negative values invert bumps into cavities.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="light"/> or <paramref name="model"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="surfaceScale"/> is not finite.</exception>
    public static IImageProcessingContext Light(
        this IImageProcessingContext source,
        LightSource light,
        LightingModel model,
        float surfaceScale)
        => source.ApplyProcessor(new LightingProcessor(light, model, surfaceScale));

    /// <summary>
    /// Shades the target rectangle as a 3D height map with <see cref="PixelComponent.Alpha"/> as the height component.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="light">The 3D light source in pixel space.</param>
    /// <param name="model">The surface shading model.</param>
    /// <param name="surfaceScale">
    /// The height of the 3D surface in pixels when the height component is 1.
    /// Larger positive values increase relief depth, 0 flattens the surface, and negative values invert bumps into cavities.
    /// </param>
    /// <param name="rectangle">The <see cref="Rectangle"/> that specifies the target rectangle to shade.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="light"/> or <paramref name="model"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="surfaceScale"/> is not finite.</exception>
    public static IImageProcessingContext Light(
        this IImageProcessingContext source,
        LightSource light,
        LightingModel model,
        float surfaceScale,
        Rectangle rectangle)
        => source.ApplyProcessor(new LightingProcessor(light, model, surfaceScale), rectangle);

    /// <summary>
    /// Shades the image as a 3D height map with the specified height component.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="light">The 3D light source in pixel space.</param>
    /// <param name="model">The surface shading model.</param>
    /// <param name="surfaceScale">
    /// The height of the 3D surface in pixels when the height component is 1.
    /// Larger positive values increase relief depth, 0 flattens the surface, and negative values invert bumps into cavities.
    /// </param>
    /// <param name="heightComponent">The source pixel component that supplies the height map.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="light"/> or <paramref name="model"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="surfaceScale"/> is not finite, or <paramref name="heightComponent"/> is not a defined <see cref="PixelComponent"/>.
    /// </exception>
    public static IImageProcessingContext Light(
        this IImageProcessingContext source,
        LightSource light,
        LightingModel model,
        float surfaceScale,
        PixelComponent heightComponent)
        => source.ApplyProcessor(new LightingProcessor(light, model, surfaceScale, heightComponent));

    /// <summary>
    /// Shades the target rectangle as a 3D height map with the specified height component.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="light">The 3D light source in pixel space.</param>
    /// <param name="model">The surface shading model.</param>
    /// <param name="surfaceScale">
    /// The height of the 3D surface in pixels when the height component is 1.
    /// Larger positive values increase relief depth, 0 flattens the surface, and negative values invert bumps into cavities.
    /// </param>
    /// <param name="heightComponent">The source pixel component that supplies the height map.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> that specifies the target rectangle to shade.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="light"/> or <paramref name="model"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="surfaceScale"/> is not finite, or <paramref name="heightComponent"/> is not a defined <see cref="PixelComponent"/>.
    /// </exception>
    public static IImageProcessingContext Light(
        this IImageProcessingContext source,
        LightSource light,
        LightingModel model,
        float surfaceScale,
        PixelComponent heightComponent,
        Rectangle rectangle)
        => source.ApplyProcessor(new LightingProcessor(light, model, surfaceScale, heightComponent), rectangle);
}
