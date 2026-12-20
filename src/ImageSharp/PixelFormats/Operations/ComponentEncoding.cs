// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.PixelFormats.Operations;

/// <summary>
/// Identifies the numeric meaning of each stored component. Pixel metadata supplies the component order, widths and alpha representation.
/// Native vector units can differ even for the same storage. For example, a byte can read as 255 or 1 for full intensity.
/// </summary>
internal enum ComponentEncoding
{
    /// <summary>
    /// Each byte represents a normalized component.
    /// </summary>
    Unorm8,

    /// <summary>
    /// Each unsigned 16-bit integer represents a normalized component.
    /// </summary>
    Unorm16,

    /// <summary>
    /// Each unsigned 32-bit integer represents a normalized component.
    /// </summary>
    Unorm32,

    /// <summary>
    /// The signed codes represent integers.
    /// </summary>
    SignedInteger,

    /// <summary>
    /// The signed codes represent values from -1 to 1. The two lowest codes both represent -1.
    /// </summary>
    SignedNormalized,

    /// <summary>
    /// Each component stores an IEEE floating-point value.
    /// </summary>
    FloatingPoint,

    /// <summary>
    /// The storage family handles its own conversions.
    /// </summary>
    Other
}
