// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Tests;

/// <summary>
/// Flags that are mapped to PackedPixel types.
/// They trigger the desired parametrization for <see cref="TestImageProvider{TPixel}"/>.
/// </summary>
[Flags]
// More than 32 pixel formats need separate flags; long also retains every existing flag value.
public enum PixelTypes : long
{
    Undefined = 0,

    A8 = 1 << 0,

    Argb32 = 1 << 1,

    Bgr565 = 1 << 2,

    Bgra4444 = 1 << 3,

    Byte4 = 1 << 4,

    HalfSingle = 1 << 5,

    HalfVector2 = 1 << 6,

    HalfVector4 = 1 << 7,

    NormalizedByte2 = 1 << 8,

    NormalizedByte4 = 1 << 9,

    NormalizedShort4 = 1 << 10,

    Rg32 = 1 << 11,

    Rgba1010102 = 1 << 12,

    Rgba32 = 1 << 13,

    Rgba64 = 1 << 14,

    RgbaVector = 1 << 15,

    Short2 = 1 << 16,

    Short4 = 1 << 17,

    Rgb24 = 1 << 18,

    Bgr24 = 1 << 19,

    Bgra32 = 1 << 20,

    Rgb48 = 1 << 21,

    Bgra5551 = 1 << 22,

    L8 = 1 << 23,

    L16 = 1 << 24,

    La16 = 1 << 25,

    La32 = 1 << 26,

    Abgr32 = 1 << 27,

    Rgba32P = 1 << 28,

    RgbaVectorP = 1 << 29,

    /// <summary>
    /// Selects associated BGRA byte pixels.
    /// </summary>
    Bgra32P = 1L << 30,

    /// <summary>
    /// Selects associated ARGB byte pixels.
    /// </summary>
    Argb32P = 1L << 31,

    /// <summary>
    /// Selects associated ABGR byte pixels.
    /// </summary>
    Abgr32P = 1L << 32,

    /// <summary>
    /// Selects associated signed-normalized byte pixels.
    /// </summary>
    NormalizedByte4P = 1L << 33,

    /// <summary>
    /// Selects associated RGBA 16-bit pixels.
    /// </summary>
    Rgba64P = 1L << 34,

    // TODO: Add multi-flag entries by rules defined in PackedPixelConverterHelper

    // "All" is handled as a separate, individual case instead of using bitwise OR
    All = 30
}
