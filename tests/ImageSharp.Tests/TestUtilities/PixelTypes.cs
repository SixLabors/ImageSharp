// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Tests;

/// <summary>
/// Flags that are mapped to PackedPixel types.
/// They trigger the desired parametrization for <see cref="TestImageProvider{TPixel}"/>.
/// </summary>
/// <remarks>
/// The enum uses <see langword="long"/> because there are more than 32 pixel formats.
/// Each pixel format keeps its existing flag value.
/// </remarks>
[Flags]
public enum PixelTypes : long
{
    /// <summary>
    /// Selects no pixel format.
    /// </summary>
    Undefined = 0,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.A8"/> pixel format.
    /// </summary>
    A8 = 1 << 0,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Argb32"/> pixel format.
    /// </summary>
    Argb32 = 1 << 1,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Bgr565"/> pixel format.
    /// </summary>
    Bgr565 = 1 << 2,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Bgra4444"/> pixel format.
    /// </summary>
    Bgra4444 = 1 << 3,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Byte4"/> pixel format.
    /// </summary>
    Byte4 = 1 << 4,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.HalfSingle"/> pixel format.
    /// </summary>
    HalfSingle = 1 << 5,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.HalfVector2"/> pixel format.
    /// </summary>
    HalfVector2 = 1 << 6,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.HalfVector4"/> pixel format.
    /// </summary>
    HalfVector4 = 1 << 7,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.NormalizedByte2"/> pixel format.
    /// </summary>
    NormalizedByte2 = 1 << 8,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.NormalizedByte4"/> pixel format.
    /// </summary>
    NormalizedByte4 = 1 << 9,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.NormalizedShort4"/> pixel format.
    /// </summary>
    NormalizedShort4 = 1 << 10,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Rg32"/> pixel format.
    /// </summary>
    Rg32 = 1 << 11,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Rgba1010102"/> pixel format.
    /// </summary>
    Rgba1010102 = 1 << 12,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Rgba32"/> pixel format.
    /// </summary>
    Rgba32 = 1 << 13,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Rgba64"/> pixel format.
    /// </summary>
    Rgba64 = 1 << 14,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.RgbaVector"/> pixel format.
    /// </summary>
    RgbaVector = 1 << 15,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Short2"/> pixel format.
    /// </summary>
    Short2 = 1 << 16,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Short4"/> pixel format.
    /// </summary>
    Short4 = 1 << 17,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Rgb24"/> pixel format.
    /// </summary>
    Rgb24 = 1 << 18,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Bgr24"/> pixel format.
    /// </summary>
    Bgr24 = 1 << 19,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Bgra32"/> pixel format.
    /// </summary>
    Bgra32 = 1 << 20,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Rgb48"/> pixel format.
    /// </summary>
    Rgb48 = 1 << 21,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Bgra5551"/> pixel format.
    /// </summary>
    Bgra5551 = 1 << 22,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.L8"/> pixel format.
    /// </summary>
    L8 = 1 << 23,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.L16"/> pixel format.
    /// </summary>
    L16 = 1 << 24,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.La16"/> pixel format.
    /// </summary>
    La16 = 1 << 25,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.La32"/> pixel format.
    /// </summary>
    La32 = 1 << 26,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Abgr32"/> pixel format.
    /// </summary>
    Abgr32 = 1 << 27,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Rgba32P"/> pixel format.
    /// </summary>
    Rgba32P = 1 << 28,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.RgbaVectorP"/> pixel format.
    /// </summary>
    RgbaVectorP = 1 << 29,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Bgra32P"/> pixel format.
    /// </summary>
    Bgra32P = 1L << 30,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Argb32P"/> pixel format.
    /// </summary>
    Argb32P = 1L << 31,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Abgr32P"/> pixel format.
    /// </summary>
    Abgr32P = 1L << 32,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.NormalizedByte4P"/> pixel format.
    /// </summary>
    NormalizedByte4P = 1L << 33,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Rgba64P"/> pixel format.
    /// </summary>
    Rgba64P = 1L << 34,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.HalfVector4P"/> pixel format.
    /// </summary>
    HalfVector4P = 1L << 35,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.NormalizedShort2"/> pixel format.
    /// </summary>
    NormalizedShort2 = 1L << 36,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Rgb96"/> pixel format.
    /// </summary>
    Rgb96 = 1L << 37,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Rgba128"/> pixel format.
    /// </summary>
    Rgba128 = 1L << 38,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.RgbaHalf"/> pixel format.
    /// </summary>
    RgbaHalf = 1L << 39,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.RgbaHalfP"/> pixel format.
    /// </summary>
    RgbaHalfP = 1L << 40,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Bgr48"/> pixel format.
    /// </summary>
    Bgr48 = 1L << 41,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Bgra64"/> pixel format.
    /// </summary>
    Bgra64 = 1L << 42,

    /// <summary>
    /// Selects the <see cref="ImageSharp.PixelFormats.Bgra64P"/> pixel format.
    /// </summary>
    Bgra64P = 1L << 43,

    /// <summary>
    /// Selects every pixel format.
    /// </summary>
    /// <remarks>
    /// All bits are set, so no combination of the other flags can have this value.
    /// <see cref="TestUtils.ExpandAllTypes(PixelTypes)"/> handles this value as a separate case.
    /// </remarks>
    All = -1
}
