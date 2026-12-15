// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Effects;

/// <summary>
/// Shades an image as a 3D bump surface with a <see cref="LightSource"/> and a <see cref="LightingModel"/>.
/// </summary>
/// <remarks>
/// <para>
/// This processor reads one normalized pixel channel (default <see cref="PixelComponent.Alpha"/>) as a height map
/// where 0 is flat and 1 reaches <see cref="SurfaceScale"/> pixels high.
/// It estimates the 3D slope (surface normal) at each pixel with adaptive 3x3 Sobel kernels
/// and shades each pixel center <c>(x + 0.5, y + 0.5, Z)</c> from a straight-on orthographic view.
/// </para>
/// <para>
/// The output replaces pixels inside the target rectangle with the shaded lighting map.
/// To apply lighting onto a color photograph, blend the result onto the photograph with <c>DrawImage</c>
/// (for example, multiply for diffuse shadows or screen for specular highlights).
/// </para>
/// <para>
/// The surface normal calculation matches the W3C Filter Effects Module Level 1 specification:
/// <see href="https://www.w3.org/TR/filter-effects/"/>.
/// </para>
/// </remarks>
public sealed class LightingProcessor : IImageProcessor
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LightingProcessor"/> class with surface scale 1
    /// and <see cref="PixelComponent.Alpha"/> as the height component.
    /// </summary>
    /// <param name="light">The 3D light source in pixel space.</param>
    /// <param name="model">The surface shading model.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="light"/> or <paramref name="model"/> is <see langword="null"/>.
    /// </exception>
    public LightingProcessor(LightSource light, LightingModel model)
        : this(light, model, 1F, PixelComponent.Alpha)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="LightingProcessor"/> class with
    /// <see cref="PixelComponent.Alpha"/> as the height component.
    /// </summary>
    /// <param name="light">The 3D light source in pixel space.</param>
    /// <param name="model">The surface shading model.</param>
    /// <param name="surfaceScale">
    /// The height of the 3D surface in pixels when the height component is 1.
    /// Larger positive values increase relief depth, 0 flattens the surface, and negative values invert bumps into cavities.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="light"/> or <paramref name="model"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="surfaceScale"/> is not finite.</exception>
    public LightingProcessor(LightSource light, LightingModel model, float surfaceScale)
        : this(light, model, surfaceScale, PixelComponent.Alpha)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="LightingProcessor"/> class.
    /// </summary>
    /// <param name="light">The 3D light source in pixel space.</param>
    /// <param name="model">The surface shading model.</param>
    /// <param name="surfaceScale">
    /// The height of the 3D surface in pixels when the height component is 1.
    /// Larger positive values increase relief depth, 0 flattens the surface, and negative values invert bumps into cavities.
    /// </param>
    /// <param name="heightComponent">The source pixel component used as the surface height map.</param>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="light"/> or <paramref name="model"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="surfaceScale"/> is not finite, or <paramref name="heightComponent"/> is not a defined <see cref="PixelComponent"/>.
    /// </exception>
    public LightingProcessor(LightSource light, LightingModel model, float surfaceScale, PixelComponent heightComponent)
    {
        Guard.NotNull(light, nameof(light));
        Guard.NotNull(model, nameof(model));
        Guard.MustBeBetweenOrEqualTo(surfaceScale, float.MinValue, float.MaxValue, nameof(surfaceScale));
        Guard.MustBeBetweenOrEqualTo((byte)heightComponent, (byte)PixelComponent.Red, (byte)PixelComponent.Alpha, nameof(heightComponent));

        this.Light = light;
        this.Model = model;
        this.SurfaceScale = surfaceScale + 0F;
        this.HeightComponent = heightComponent;
    }

    /// <summary>
    /// Gets the 3D light source in pixel space.
    /// </summary>
    public LightSource Light { get; }

    /// <summary>
    /// Gets the surface shading model.
    /// </summary>
    public LightingModel Model { get; }

    /// <summary>
    /// Gets the height of the 3D surface in pixels when the height component is 1.
    /// Larger positive values increase relief depth, 0 flattens the surface, and negative values invert bumps into cavities.
    /// </summary>
    public float SurfaceScale { get; }

    /// <summary>
    /// Gets the source pixel component that supplies the height map.
    /// </summary>
    public PixelComponent HeightComponent { get; }

    /// <inheritdoc />
    public IImageProcessor<TPixel> CreatePixelSpecificProcessor<TPixel>(
        Configuration configuration,
        Image<TPixel> source,
        Rectangle sourceRectangle)
        where TPixel : unmanaged, IPixel<TPixel>
        => new LightingProcessor<TPixel>(configuration, this, source, sourceRectangle);
}
