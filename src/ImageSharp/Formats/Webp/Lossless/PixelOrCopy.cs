// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Diagnostics;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// One lossless backward reference token: a literal pixel, a color cache index or a copy.
/// </summary>
[DebuggerDisplay("Mode: {Mode}, Len: {Len}, BgraOrDistance: {BgraOrDistance}")]
internal readonly struct PixelOrCopy
{
    /// <summary>
    /// The kind of the token.
    /// </summary>
    public readonly PixelOrCopyMode Mode;

    /// <summary>
    /// The number of pixels that the token covers. Literals and cache indices cover one pixel.
    /// </summary>
    public readonly ushort Len;

    /// <summary>
    /// The BGRA pixel of a literal, the cache index of a cache token, or the distance of a copy.
    /// </summary>
    public readonly uint BgraOrDistance;

    /// <summary>
    /// Initializes a new instance of the <see cref="PixelOrCopy"/> struct.
    /// </summary>
    /// <param name="mode">The kind of the token.</param>
    /// <param name="len">The number of pixels that the token covers.</param>
    /// <param name="bgraOrDistance">The pixel, cache index or distance.</param>
    private PixelOrCopy(PixelOrCopyMode mode, ushort len, uint bgraOrDistance)
    {
        this.Mode = mode;
        this.Len = len;
        this.BgraOrDistance = bgraOrDistance;
    }

    /// <summary>
    /// Creates a token that refers to one pixel in the color cache.
    /// </summary>
    /// <param name="idx">The color cache index.</param>
    /// <returns>The cache index token.</returns>
    public static PixelOrCopy CreateCacheIdx(int idx) => new(PixelOrCopyMode.CacheIdx, 1, (uint)idx);

    /// <summary>
    /// Creates a token that stores one pixel.
    /// </summary>
    /// <param name="bgra">The BGRA pixel.</param>
    /// <returns>The literal token.</returns>
    public static PixelOrCopy CreateLiteral(uint bgra) => new(PixelOrCopyMode.Literal, 1, bgra);

    /// <summary>
    /// Creates a token that copies pixels from a backward distance.
    /// </summary>
    /// <param name="distance">The backward distance in pixels, or its plane code after the 2D locality conversion.</param>
    /// <param name="len">The number of pixels to copy.</param>
    /// <returns>The copy token.</returns>
    public static PixelOrCopy CreateCopy(uint distance, ushort len) => new(PixelOrCopyMode.Copy, len, distance);

    /// <summary>
    /// Gets one component of a literal pixel.
    /// </summary>
    /// <param name="component">The component index: 0 is blue, 1 is green, 2 is red and 3 is alpha.</param>
    /// <returns>The 8-bit component value.</returns>
    public int Literal(int component) => (int)(this.BgraOrDistance >> (component * 8)) & 0xFF;

    /// <summary>
    /// Gets the color cache index of a cache token.
    /// </summary>
    /// <returns>The color cache index.</returns>
    public uint CacheIdx() => this.BgraOrDistance;

    /// <summary>
    /// Gets the number of pixels that the token covers.
    /// </summary>
    /// <returns>The number of pixels.</returns>
    public ushort Length() => this.Len;

    /// <summary>
    /// Gets the distance of a copy token.
    /// </summary>
    /// <returns>The distance.</returns>
    public uint Distance() => this.BgraOrDistance;

    /// <summary>
    /// Gets a value indicating whether the token is a literal.
    /// </summary>
    /// <returns><see langword="true"/> if the token is a literal; otherwise, <see langword="false"/>.</returns>
    public bool IsLiteral() => this.Mode == PixelOrCopyMode.Literal;

    /// <summary>
    /// Gets a value indicating whether the token is a color cache index.
    /// </summary>
    /// <returns><see langword="true"/> if the token is a color cache index; otherwise, <see langword="false"/>.</returns>
    public bool IsCacheIdx() => this.Mode == PixelOrCopyMode.CacheIdx;

    /// <summary>
    /// Gets a value indicating whether the token is a copy.
    /// </summary>
    /// <returns><see langword="true"/> if the token is a copy; otherwise, <see langword="false"/>.</returns>
    public bool IsCopy() => this.Mode == PixelOrCopyMode.Copy;
}
