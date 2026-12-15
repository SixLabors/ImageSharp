// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing.Processors.Effects;

namespace SixLabors.ImageSharp.Processing;

/// <summary>
/// Defines procedural Perlin turbulence and fractal noise extensions for an <see cref="Image"/>.
/// </summary>
/// <remarks>
/// These methods fill an image or region with organic noise textures such as clouds, smoke, marble,
/// or procedural height and displacement maps.
/// </remarks>
public static class TurbulenceExtensions
{
    /// <summary>
    /// Fills the image with Perlin turbulence. Uses a uniform base frequency, 1 octave, and seed 0.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="baseFrequency">The non-negative base frequency in cycles per pixel along both axes.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Turbulence(this IImageProcessingContext source, float baseFrequency)
        => source.ApplyProcessor(new TurbulenceProcessor(baseFrequency));

    /// <summary>
    /// Fills the target rectangle with Perlin turbulence. Uses a uniform base frequency, 1 octave, and seed 0.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="baseFrequency">The non-negative base frequency in cycles per pixel along both axes.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> that specifies the target rectangle to fill.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Turbulence(this IImageProcessingContext source, float baseFrequency, Rectangle rectangle)
        => source.ApplyProcessor(new TurbulenceProcessor(baseFrequency), rectangle);

    /// <summary>
    /// Fills the image with Perlin turbulence with a uniform base frequency and octave count.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="baseFrequency">The non-negative base frequency in cycles per pixel along both axes.</param>
    /// <param name="octaves">The non-negative number of noise octaves to accumulate.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Turbulence(this IImageProcessingContext source, float baseFrequency, int octaves)
        => source.ApplyProcessor(new TurbulenceProcessor(baseFrequency, octaves));

    /// <summary>
    /// Fills the target rectangle with Perlin turbulence with a uniform base frequency and octave count.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="baseFrequency">The non-negative base frequency in cycles per pixel along both axes.</param>
    /// <param name="octaves">The non-negative number of noise octaves to accumulate.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> that specifies the target rectangle to fill.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Turbulence(this IImageProcessingContext source, float baseFrequency, int octaves, Rectangle rectangle)
        => source.ApplyProcessor(new TurbulenceProcessor(baseFrequency, octaves), rectangle);

    /// <summary>
    /// Fills the image with Perlin turbulence or fractal noise with a uniform base frequency.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="type">The noise mode.</param>
    /// <param name="baseFrequency">The non-negative base frequency in cycles per pixel along both axes.</param>
    /// <param name="octaves">The non-negative number of noise octaves to accumulate.</param>
    /// <param name="seed">The pseudo-random seed that initializes the gradient lattice.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Turbulence(
        this IImageProcessingContext source,
        TurbulenceType type,
        float baseFrequency,
        int octaves,
        int seed)
        => source.ApplyProcessor(new TurbulenceProcessor(type, baseFrequency, octaves, seed));

    /// <summary>
    /// Fills the target rectangle with Perlin turbulence or fractal noise with a uniform base frequency.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="type">The noise mode.</param>
    /// <param name="baseFrequency">The non-negative base frequency in cycles per pixel along both axes.</param>
    /// <param name="octaves">The non-negative number of noise octaves to accumulate.</param>
    /// <param name="seed">The pseudo-random seed that initializes the gradient lattice.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> that specifies the target rectangle to fill.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Turbulence(
        this IImageProcessingContext source,
        TurbulenceType type,
        float baseFrequency,
        int octaves,
        int seed,
        Rectangle rectangle)
        => source.ApplyProcessor(new TurbulenceProcessor(type, baseFrequency, octaves, seed), rectangle);

    /// <summary>
    /// Fills the image with Perlin turbulence or fractal noise with per-axis base frequencies.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="type">The noise mode.</param>
    /// <param name="baseFrequencyX">The non-negative horizontal base frequency in cycles per pixel.</param>
    /// <param name="baseFrequencyY">The non-negative vertical base frequency in cycles per pixel.</param>
    /// <param name="octaves">The non-negative number of noise octaves to accumulate.</param>
    /// <param name="seed">The pseudo-random seed that initializes the gradient lattice.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Turbulence(
        this IImageProcessingContext source,
        TurbulenceType type,
        float baseFrequencyX,
        float baseFrequencyY,
        int octaves,
        int seed)
        => source.ApplyProcessor(new TurbulenceProcessor(type, baseFrequencyX, baseFrequencyY, octaves, seed));

    /// <summary>
    /// Fills the target rectangle with Perlin turbulence or fractal noise with per-axis base frequencies.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="type">The noise mode.</param>
    /// <param name="baseFrequencyX">The non-negative horizontal base frequency in cycles per pixel.</param>
    /// <param name="baseFrequencyY">The non-negative vertical base frequency in cycles per pixel.</param>
    /// <param name="octaves">The non-negative number of noise octaves to accumulate.</param>
    /// <param name="seed">The pseudo-random seed that initializes the gradient lattice.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> that specifies the target rectangle to fill.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Turbulence(
        this IImageProcessingContext source,
        TurbulenceType type,
        float baseFrequencyX,
        float baseFrequencyY,
        int octaves,
        int seed,
        Rectangle rectangle)
        => source.ApplyProcessor(new TurbulenceProcessor(type, baseFrequencyX, baseFrequencyY, octaves, seed), rectangle);

    /// <summary>
    /// Fills the image with Perlin turbulence or fractal noise with per-axis base frequencies and tile stitching.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="type">The noise mode.</param>
    /// <param name="baseFrequencyX">The non-negative horizontal base frequency in cycles per pixel.</param>
    /// <param name="baseFrequencyY">The non-negative vertical base frequency in cycles per pixel.</param>
    /// <param name="octaves">The non-negative number of noise octaves to accumulate.</param>
    /// <param name="seed">The pseudo-random seed that initializes the gradient lattice.</param>
    /// <param name="stitchTiles">
    /// <see langword="true"/> to adjust the frequencies and wrap the lattice across the target rectangle.
    /// Use <see langword="false"/> to leave the lattice unwrapped.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Turbulence(
        this IImageProcessingContext source,
        TurbulenceType type,
        float baseFrequencyX,
        float baseFrequencyY,
        int octaves,
        int seed,
        bool stitchTiles)
        => source.ApplyProcessor(new TurbulenceProcessor(type, baseFrequencyX, baseFrequencyY, octaves, seed, stitchTiles));

    /// <summary>
    /// Fills the target rectangle with Perlin turbulence or fractal noise with per-axis base frequencies and tile stitching.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="type">The noise mode.</param>
    /// <param name="baseFrequencyX">The non-negative horizontal base frequency in cycles per pixel.</param>
    /// <param name="baseFrequencyY">The non-negative vertical base frequency in cycles per pixel.</param>
    /// <param name="octaves">The non-negative number of noise octaves to accumulate.</param>
    /// <param name="seed">The pseudo-random seed that initializes the gradient lattice.</param>
    /// <param name="stitchTiles">
    /// <see langword="true"/> to adjust the frequencies and wrap the lattice across the target rectangle.
    /// Use <see langword="false"/> to leave the lattice unwrapped.
    /// </param>
    /// <param name="rectangle">The <see cref="Rectangle"/> that specifies the target rectangle to fill.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Turbulence(
        this IImageProcessingContext source,
        TurbulenceType type,
        float baseFrequencyX,
        float baseFrequencyY,
        int octaves,
        int seed,
        bool stitchTiles,
        Rectangle rectangle)
        => source.ApplyProcessor(new TurbulenceProcessor(type, baseFrequencyX, baseFrequencyY, octaves, seed, stitchTiles), rectangle);

    /// <summary>
    /// Fills the image with Perlin turbulence or fractal noise with an explicit pixel-space offset.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="type">The noise mode.</param>
    /// <param name="baseFrequencyX">The non-negative horizontal base frequency in cycles per pixel.</param>
    /// <param name="baseFrequencyY">The non-negative vertical base frequency in cycles per pixel.</param>
    /// <param name="octaves">The non-negative number of noise octaves to accumulate.</param>
    /// <param name="seed">The pseudo-random seed that initializes the gradient lattice.</param>
    /// <param name="stitchTiles">
    /// <see langword="true"/> to adjust the frequencies and wrap the lattice across the target rectangle.
    /// Use <see langword="false"/> to leave the lattice unwrapped.
    /// </param>
    /// <param name="offset">The pixel-space offset added to each coordinate <c>(x, y)</c> before noise evaluation.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Turbulence(
        this IImageProcessingContext source,
        TurbulenceType type,
        float baseFrequencyX,
        float baseFrequencyY,
        int octaves,
        int seed,
        bool stitchTiles,
        PointF offset)
        => source.ApplyProcessor(
            new TurbulenceProcessor(type, baseFrequencyX, baseFrequencyY, octaves, seed, stitchTiles, offset));

    /// <summary>
    /// Fills the target rectangle with Perlin turbulence or fractal noise with an explicit pixel-space offset.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="type">The noise mode.</param>
    /// <param name="baseFrequencyX">The non-negative horizontal base frequency in cycles per pixel.</param>
    /// <param name="baseFrequencyY">The non-negative vertical base frequency in cycles per pixel.</param>
    /// <param name="octaves">The non-negative number of noise octaves to accumulate.</param>
    /// <param name="seed">The pseudo-random seed that initializes the gradient lattice.</param>
    /// <param name="stitchTiles">
    /// <see langword="true"/> to adjust the frequencies and wrap the lattice across <paramref name="rectangle"/>.
    /// Use <see langword="false"/> to leave the lattice unwrapped.
    /// </param>
    /// <param name="offset">The pixel-space offset added to each coordinate <c>(x, y)</c> before noise evaluation.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> that specifies the target rectangle to fill.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Turbulence(
        this IImageProcessingContext source,
        TurbulenceType type,
        float baseFrequencyX,
        float baseFrequencyY,
        int octaves,
        int seed,
        bool stitchTiles,
        PointF offset,
        Rectangle rectangle)
        => source.ApplyProcessor(
            new TurbulenceProcessor(type, baseFrequencyX, baseFrequencyY, octaves, seed, stitchTiles, offset),
            rectangle);
}
