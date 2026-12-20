// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Selects the component range and alpha representation of an RGBA vector.
/// </summary>
/// <remarks>
/// The vector always contains red, green, blue and alpha in that order.
/// Native units depend on the pixel format. For example, a <see cref="Byte4"/> component uses 0 to 255 in native units.
/// In normalized units, the same component uses 0 to 1. Extended RGB values can be outside this range.
/// <para>
/// Straight RGB is independent of alpha. For associated RGB, multiply straight RGB by alpha in normalized units.
/// For example, a <see cref="Byte4"/> pixel with red 255 and alpha 128 has an associated red value of 128 in native units.
/// This choice does not select the transfer curve.
/// </para>
/// </remarks>
public enum PixelVectorRepresentation
{
    /// <summary>
    /// Use the native units and alpha representation of the pixel.
    /// </summary>
    Native,

    /// <summary>
    /// Use native units and straight RGB.
    /// </summary>
    Unassociated,

    /// <summary>
    /// Use native units for the associated RGB values and alpha.
    /// </summary>
    Associated,

    /// <summary>
    /// Use normalized units and the alpha representation of the pixel.
    /// </summary>
    Normalized,

    /// <summary>
    /// Use normalized units and straight RGB.
    /// </summary>
    UnassociatedNormalized,

    /// <summary>
    /// Use normalized units and RGB multiplied by alpha.
    /// </summary>
    AssociatedNormalized
}
