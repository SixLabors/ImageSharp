// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing.Processors.Transforms;

namespace SixLabors.ImageSharp.Processing;

/// <summary>
/// The resize options for resizing images against certain modes.
/// </summary>
public class ResizeOptions
{
    /// <summary>
    /// Gets or sets the resize mode.
    /// </summary>
    public ResizeMode Mode { get; set; } = ResizeMode.Crop;

    /// <summary>
    /// Gets or sets the anchor position.
    /// </summary>
    public AnchorPositionMode Position { get; set; } = AnchorPositionMode.Center;

    /// <summary>
    /// Gets or sets the center coordinates.
    /// </summary>
    public PointF? CenterCoordinates { get; set; }

    /// <summary>
    /// Gets or sets the target size.
    /// </summary>
    public Size Size { get; set; }

    /// <summary>
    /// Gets or sets the sampler to perform the resize operation.
    /// </summary>
    public IResampler Sampler { get; set; } = KnownResamplers.Bicubic;

    /// <summary>
    /// Gets or sets a value indicating whether to interpolate colors in linear RGB.
    /// A value of <see langword="true"/> expands sRGB before interpolation and converts the result back to sRGB.
    /// The default is <see langword="null"/>, which uses <see cref="GraphicsOptions.Compand"/> from the processing context.
    /// </summary>
    public bool? Compand { get; set; }

    /// <summary>
    /// Gets or sets the target rectangle to resize into.
    /// </summary>
    public Rectangle? TargetRectangle { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to multiply RGB by alpha before interpolation.
    /// The default is <see langword="true"/>. Fully transparent pixels then contribute no color to the result.
    /// </summary>
    public bool PremultiplyAlpha { get; set; } = true;

    /// <summary>
    /// Gets or sets the color to use as a background when padding an image.
    /// </summary>
    public Color PadColor { get; set; }
}
