// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Effects;

/// <summary>
/// Generates procedural Perlin turbulence or fractal noise textures across the target rectangle.
/// </summary>
/// <remarks>
/// <para>
/// Use this processor to create organic textures such as clouds, smoke, marble, wood grain, fire, and water ripples,
/// or to synthesize height and warp maps for <see cref="LightingProcessor"/> and <see cref="DisplacementMapProcessor"/>.
/// It generates four independent unassociated RGBA channels clamped to <c>[0, 1]</c>.
/// </para>
/// <para>
/// <see cref="BaseFrequencyX"/> and <see cref="BaseFrequencyY"/> control feature size in cycles per pixel.
/// Small values such as 0.01 to 0.05 produce large smooth patterns, and larger values produce fine grain.
/// Higher <see cref="Octaves"/> values layer finer detail on top of coarse shapes, and <see cref="Seed"/> picks a deterministic random pattern.
/// Each target pixel <c>(x, y)</c> samples noise space at <c>(x + Offset.X, y + Offset.Y)</c>.
/// Set <see cref="StitchTiles"/> to <see langword="true"/> to adjust the frequencies and wrap the pattern cleanly for tiled textures.
/// </para>
/// <para>
/// Based on Ken Perlin (1985), "An Image Synthesizer", SIGGRAPH '85 (<see href="https://doi.org/10.1145/325165.325247"/>),
/// Perlin noise (<see href="https://en.wikipedia.org/wiki/Perlin_noise"/>),
/// and <c>feTurbulence</c> in W3C Filter Effects Module Level 1 (<see href="https://www.w3.org/TR/filter-effects/"/>).
/// </para>
/// </remarks>
public sealed class TurbulenceProcessor : IImageProcessor
{
    /// <summary>
    /// Initializes a new instance of the <see cref="TurbulenceProcessor"/> class with a uniform base frequency.
    /// Defaults to <see cref="TurbulenceType.Turbulence"/>, 1 octave, seed 0, and no tile stitching.
    /// </summary>
    /// <param name="baseFrequency">The non-negative base frequency in cycles per pixel along both axes.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="baseFrequency"/> is negative or not finite.</exception>
    public TurbulenceProcessor(float baseFrequency)
        : this(TurbulenceType.Turbulence, baseFrequency, baseFrequency, 1, 0, false, PointF.Empty)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TurbulenceProcessor"/> class with a uniform base frequency and octave count.
    /// </summary>
    /// <param name="baseFrequency">The non-negative base frequency in cycles per pixel along both axes.</param>
    /// <param name="octaves">The non-negative number of noise octaves to accumulate.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="baseFrequency"/> is negative or not finite, or <paramref name="octaves"/> is negative.
    /// </exception>
    public TurbulenceProcessor(float baseFrequency, int octaves)
        : this(TurbulenceType.Turbulence, baseFrequency, baseFrequency, octaves, 0, false, PointF.Empty)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TurbulenceProcessor"/> class with a uniform base frequency.
    /// </summary>
    /// <param name="type">The noise mode.</param>
    /// <param name="baseFrequency">The non-negative base frequency in cycles per pixel along both axes.</param>
    /// <param name="octaves">The non-negative number of noise octaves to accumulate.</param>
    /// <param name="seed">The pseudo-random seed that initializes the gradient lattice.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="type"/> is not a defined <see cref="TurbulenceType"/>,
    /// <paramref name="baseFrequency"/> is negative or not finite, or <paramref name="octaves"/> is negative.
    /// </exception>
    public TurbulenceProcessor(TurbulenceType type, float baseFrequency, int octaves, int seed)
        : this(type, baseFrequency, baseFrequency, octaves, seed, false, PointF.Empty)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TurbulenceProcessor"/> class with per-axis base frequencies.
    /// </summary>
    /// <param name="type">The noise mode.</param>
    /// <param name="baseFrequencyX">The non-negative horizontal base frequency in cycles per pixel.</param>
    /// <param name="baseFrequencyY">The non-negative vertical base frequency in cycles per pixel.</param>
    /// <param name="octaves">The non-negative number of noise octaves to accumulate.</param>
    /// <param name="seed">The pseudo-random seed that initializes the gradient lattice.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="type"/> is not a defined <see cref="TurbulenceType"/>,
    /// <paramref name="baseFrequencyX"/> or <paramref name="baseFrequencyY"/> is negative or not finite,
    /// or <paramref name="octaves"/> is negative.
    /// </exception>
    public TurbulenceProcessor(TurbulenceType type, float baseFrequencyX, float baseFrequencyY, int octaves, int seed)
        : this(type, baseFrequencyX, baseFrequencyY, octaves, seed, false, PointF.Empty)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TurbulenceProcessor"/> class with per-axis base frequencies and tile stitching.
    /// </summary>
    /// <param name="type">The noise mode.</param>
    /// <param name="baseFrequencyX">The non-negative horizontal base frequency in cycles per pixel.</param>
    /// <param name="baseFrequencyY">The non-negative vertical base frequency in cycles per pixel.</param>
    /// <param name="octaves">The non-negative number of noise octaves to accumulate.</param>
    /// <param name="seed">The pseudo-random seed that initializes the gradient lattice.</param>
    /// <param name="stitchTiles">
    /// <see langword="true"/> to adjust the frequencies and wrap the lattice across the target rectangle.
    /// Use <see langword="false"/> to leave the lattice unwrapped.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="type"/> is not a defined <see cref="TurbulenceType"/>,
    /// <paramref name="baseFrequencyX"/> or <paramref name="baseFrequencyY"/> is negative or not finite,
    /// or <paramref name="octaves"/> is negative.
    /// </exception>
    public TurbulenceProcessor(TurbulenceType type, float baseFrequencyX, float baseFrequencyY, int octaves, int seed, bool stitchTiles)
        : this(type, baseFrequencyX, baseFrequencyY, octaves, seed, stitchTiles, PointF.Empty)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TurbulenceProcessor"/> class with an explicit pixel-space offset.
    /// </summary>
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
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="type"/> is not a defined <see cref="TurbulenceType"/>,
    /// <paramref name="baseFrequencyX"/> or <paramref name="baseFrequencyY"/> is negative or not finite,
    /// <paramref name="octaves"/> is negative, or <paramref name="offset"/> contains non-finite values.
    /// </exception>
    public TurbulenceProcessor(
        TurbulenceType type,
        float baseFrequencyX,
        float baseFrequencyY,
        int octaves,
        int seed,
        bool stitchTiles,
        PointF offset)
    {
        Guard.MustBeBetweenOrEqualTo((byte)type, (byte)TurbulenceType.Turbulence, (byte)TurbulenceType.FractalNoise, nameof(type));
        Guard.MustBeBetweenOrEqualTo(baseFrequencyX, 0F, float.MaxValue, nameof(baseFrequencyX));
        Guard.MustBeBetweenOrEqualTo(baseFrequencyY, 0F, float.MaxValue, nameof(baseFrequencyY));
        Guard.MustBeGreaterThanOrEqualTo(octaves, 0, nameof(octaves));
        Guard.MustBeBetweenOrEqualTo(offset.X, float.MinValue, float.MaxValue, nameof(offset));
        Guard.MustBeBetweenOrEqualTo(offset.Y, float.MinValue, float.MaxValue, nameof(offset));

        this.Type = type;
        this.BaseFrequencyX = baseFrequencyX;
        this.BaseFrequencyY = baseFrequencyY;
        this.Octaves = octaves;
        this.Seed = seed;
        this.StitchTiles = stitchTiles;
        this.Offset = offset;
    }

    /// <summary>
    /// Gets the noise mode.
    /// </summary>
    public TurbulenceType Type { get; }

    /// <summary>
    /// Gets the horizontal base frequency in cycles per pixel.
    /// </summary>
    public float BaseFrequencyX { get; }

    /// <summary>
    /// Gets the vertical base frequency in cycles per pixel.
    /// </summary>
    public float BaseFrequencyY { get; }

    /// <summary>
    /// Gets the number of noise octaves to accumulate.
    /// </summary>
    public int Octaves { get; }

    /// <summary>
    /// Gets the pseudo-random seed that initializes the gradient lattice.
    /// </summary>
    public int Seed { get; }

    /// <summary>
    /// Gets a value indicating whether the processor wraps tile boundaries across the target rectangle.
    /// </summary>
    public bool StitchTiles { get; }

    /// <summary>
    /// Gets the pixel-space offset added to each coordinate <c>(x, y)</c> before noise evaluation.
    /// </summary>
    public PointF Offset { get; }

    /// <inheritdoc/>
    public IImageProcessor<TPixel> CreatePixelSpecificProcessor<TPixel>(
        Configuration configuration,
        Image<TPixel> source,
        Rectangle sourceRectangle)
        where TPixel : unmanaged, IPixel<TPixel>
        => new TurbulenceProcessor<TPixel>(configuration, this, source, sourceRectangle);
}
