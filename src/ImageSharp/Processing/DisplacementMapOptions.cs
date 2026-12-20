// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing.Processors.Convolution;
using SixLabors.ImageSharp.Processing.Processors.Transforms;

namespace SixLabors.ImageSharp.Processing;

/// <summary>
/// Specifies how a displacement map moves pixels in an image.
/// </summary>
public sealed class DisplacementMapOptions
{
    /// <summary>
    /// Gets the horizontal displacement scale in pixels.
    /// </summary>
    public required float ScaleX { get; init; }

    /// <summary>
    /// Gets the vertical displacement scale in pixels.
    /// </summary>
    public required float ScaleY { get; init; }

    /// <summary>
    /// Gets the map channel for horizontal displacement. The default is alpha.
    /// </summary>
    public PixelComponent XComponent { get; init; } = PixelComponent.Alpha;

    /// <summary>
    /// Gets the map channel for vertical displacement. The default is alpha.
    /// </summary>
    public PixelComponent YComponent { get; init; } = PixelComponent.Alpha;

    /// <summary>
    /// Gets the location of the top left map pixel in the source image. The default is the origin.
    /// </summary>
    public Point MapLocation { get; init; }

    /// <summary>
    /// Gets the resampler for the displaced source pixels. The default is bicubic.
    /// A custom resampler must be a value type.
    /// </summary>
    public IResampler Sampler { get; init; } = KnownResamplers.Bicubic;

    /// <summary>
    /// Gets the horizontal border mode. The default is transparent outside the image.
    /// </summary>
    public BorderWrappingMode BorderWrapModeX { get; init; } = BorderWrappingMode.None;

    /// <summary>
    /// Gets the vertical border mode. The default is transparent outside the image.
    /// </summary>
    public BorderWrappingMode BorderWrapModeY { get; init; } = BorderWrappingMode.None;

    /// <summary>
    /// Gets a value indicating whether to expand sRGB map channels to linear RGB before calculating offsets.
    /// The default is to use the stored values. Alpha is unchanged.
    /// <see cref="GraphicsOptions.Compand"/> controls interpolation of the source image separately.
    /// </summary>
    public bool CompandMap { get; init; }
}
