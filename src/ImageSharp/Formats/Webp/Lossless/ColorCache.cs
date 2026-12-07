// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// Contains the operations of the color cache: a small hash-addressed array of recently used colors, so that a color can be coded as a short index.
/// </summary>
/// <remarks>
/// The callers own the entries of the cache and pass them as a span. See the WebP Lossless Bitstream Specification, section "Color Cache Coding":
/// https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
/// </remarks>
internal static class ColorCache
{
    /// <summary>
    /// The multiplier of the hash.
    /// </summary>
    private const uint HashMul = 0x1e35a7bdu;

    /// <summary>
    /// Stores a color at its key.
    /// </summary>
    /// <param name="colors">The entries of the cache: 1 &lt;&lt; (32 - <paramref name="shift"/>) values.</param>
    /// <param name="shift">The shift of the hash: 32 minus the cache bits.</param>
    /// <param name="bgra">The color to store.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void Insert(Span<uint> colors, int shift, uint bgra) => colors[HashPix(bgra, shift)] = bgra;

    /// <summary>
    /// Gets the key of a color when the cache holds the color.
    /// </summary>
    /// <param name="colors">The entries of the cache: 1 &lt;&lt; (32 - <paramref name="shift"/>) values.</param>
    /// <param name="shift">The shift of the hash: 32 minus the cache bits.</param>
    /// <param name="bgra">The color to find.</param>
    /// <returns>The key of the color, or -1 when the entry at the key holds a different color.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static int Contains(ReadOnlySpan<uint> colors, int shift, uint bgra)
    {
        int key = HashPix(bgra, shift);
        return colors[key] == bgra ? key : -1;
    }

    /// <summary>
    /// Gets the cache key of a color: the top bits of its product with the hash multiplier.
    /// </summary>
    /// <param name="argb">The color.</param>
    /// <param name="shift">The shift: 32 minus the hash bits.</param>
    /// <returns>The key.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static int HashPix(uint argb, int shift) => (int)((argb * HashMul) >> shift);
}
