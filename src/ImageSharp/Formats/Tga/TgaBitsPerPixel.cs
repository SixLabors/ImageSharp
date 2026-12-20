// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Tga;

/// <summary>
/// Specifies the pixel depth in the TGA header.
/// </summary>
public enum TgaBitsPerPixel : byte
{
    /// <summary>
    /// 8 bits per pixel. Each pixel consists of 1 byte.
    /// </summary>
    Bit8 = 8,

    /// <summary>
    /// 15 bits per pixel. Two bytes store five bits per color component. The high bit is unused.
    /// </summary>
    Bit15 = 15,

    /// <summary>
    /// 16 bits per pixel. Each pixel consists of 2 bytes.
    /// </summary>
    Bit16 = 16,

    /// <summary>
    /// 24 bits per pixel. Each pixel consists of 3 bytes.
    /// </summary>
    Bit24 = 24,

    /// <summary>
    /// 32 bits per pixel. Each pixel consists of 4 bytes.
    /// </summary>
    Bit32 = 32
}
