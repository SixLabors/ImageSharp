// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Specifies the numeric range, alpha representation, and companding used for vector values in pixel row operations.
/// </summary>
[Flags]
public enum PixelConversionModifiers
{
    /// <summary>
    /// Keeps the native units and alpha representation. <see cref="Configuration.Compand"/> still controls the transfer curve.
    /// </summary>
    None = 0,

    /// <summary>
    /// Requests the normalized numeric range of <see cref="PixelVectorRepresentation.Normalized"/>.
    /// </summary>
    Normalize = 1 << 0,

    /// <summary>
    /// Requests associated alpha for the vector representation.
    /// When combined with <see cref="UnPremultiply"/>, associated alpha takes precedence.
    /// </summary>
    Premultiply = 1 << 1,

    /// <summary>
    /// Expands sRGB to linear RGB on reads and compresses linear RGB to sRGB on writes.
    /// <see cref="SkipCompanding"/> takes precedence.
    /// </summary>
    SRgbCompand = 1 << 2,

    /// <summary>
    /// Requests unassociated alpha for the vector representation unless <see cref="Premultiply"/> is also specified.
    /// </summary>
    UnPremultiply = 1 << 3,

    /// <summary>
    /// Preserves the RGB encoding in both directions. This takes precedence over
    /// <see cref="SRgbCompand"/> and <see cref="Configuration.Compand"/>.
    /// </summary>
    SkipCompanding = 1 << 4,
}
