// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// Identifies the kind of a lossless backward reference token.
/// </summary>
internal enum PixelOrCopyMode : byte
{
    /// <summary>
    /// The token stores one BGRA pixel.
    /// </summary>
    Literal,

    /// <summary>
    /// The token stores the index of one pixel in the color cache.
    /// </summary>
    CacheIdx,

    /// <summary>
    /// The token copies a run of pixels from a backward distance.
    /// </summary>
    Copy,

    /// <summary>
    /// The token has no kind.
    /// </summary>
    None
}
