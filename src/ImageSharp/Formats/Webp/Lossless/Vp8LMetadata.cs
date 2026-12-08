// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.
#nullable disable

using System.Buffers;
using SixLabors.ImageSharp.Compression;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// Holds the entropy coding state of one lossless image: the color cache, the entropy image and the Huffman groups.
/// </summary>
/// <remarks>
/// As in the JPEG decoder, the tables come from the memory allocator, so a decode does not allocate them on the managed heap. The metadata owns them.
/// </remarks>
internal sealed class Vp8LMetadata : IDisposable
{
    /// <summary>
    /// Gets or sets the number of color cache entries. The value is 0 when the image has no color cache.
    /// </summary>
    public int ColorCacheSize { get; set; }

    /// <summary>
    /// Gets the color cache entries, or null when the image has no color cache. The metadata owns them.
    /// </summary>
    public IMemoryOwner<uint> ColorCacheColors { get; private set; }

    /// <summary>
    /// Gets the hash shift of the color cache: 32 minus the color cache bits.
    /// </summary>
    public int ColorCacheShift { get; private set; }

    /// <summary>
    /// Gets or sets the mask that selects the column in a tile. A column with no masked bits starts a tile.
    /// All bits are set when the image has no entropy image.
    /// </summary>
    public int HuffmanMask { get; set; }

    /// <summary>
    /// Gets or sets the log2 of the entropy image tile size. The value is 0 when the image has no entropy image.
    /// </summary>
    public int HuffmanSubSampleBits { get; set; }

    /// <summary>
    /// Gets or sets the number of entropy image tiles in a row.
    /// </summary>
    public int HuffmanXSize { get; set; }

    /// <summary>
    /// Gets or sets the entropy image. Each entry holds the Huffman group index of one tile.
    /// </summary>
    public IMemoryOwner<uint> HuffmanImage { get; set; }

    /// <summary>
    /// Gets or sets the number of Huffman groups.
    /// </summary>
    public int NumHTreeGroups { get; set; }

    /// <summary>
    /// Gets the Huffman groups.
    /// </summary>
    public IMemoryOwner<HuffmanTreeGroup> HTreeGroups { get; private set; }

    /// <summary>
    /// Gets the Huffman tables of all groups. Each group keeps the offsets of its tables.
    /// </summary>
    public IMemoryOwner<HuffmanCode> HuffmanTables { get; private set; }

    /// <summary>
    /// Gets the packed tables of the groups that use one, or null when no group uses a packed table.
    /// </summary>
    public IMemoryOwner<HuffmanCode> PackedTables { get; private set; }

    /// <summary>
    /// Sets the color cache entries. The metadata disposes the entries that it had before.
    /// </summary>
    /// <param name="colors">The entries, 1 &lt;&lt; <paramref name="bits"/> values, all zero.</param>
    /// <param name="bits">The color cache bits.</param>
    public void SetColorCache(IMemoryOwner<uint> colors, int bits)
    {
        this.ColorCacheColors?.Dispose();
        this.ColorCacheColors = colors;
        this.ColorCacheShift = 32 - bits;
    }

    /// <summary>
    /// Sets the Huffman groups. The metadata disposes the groups that it had before.
    /// </summary>
    /// <param name="hTreeGroups">The Huffman groups.</param>
    public void SetHTreeGroups(IMemoryOwner<HuffmanTreeGroup> hTreeGroups)
    {
        this.HTreeGroups?.Dispose();
        this.HTreeGroups = hTreeGroups;
    }

    /// <summary>
    /// Sets the Huffman tables. The metadata disposes the tables that it had before.
    /// </summary>
    /// <param name="huffmanTables">The Huffman tables of all groups.</param>
    public void SetHuffmanTables(IMemoryOwner<HuffmanCode> huffmanTables)
    {
        this.HuffmanTables?.Dispose();
        this.HuffmanTables = huffmanTables;
    }

    /// <summary>
    /// Sets the packed tables. The metadata disposes the packed tables that it had before.
    /// </summary>
    /// <param name="packedTables">The packed tables, or null when no group uses a packed table.</param>
    public void SetPackedTables(IMemoryOwner<HuffmanCode> packedTables)
    {
        this.PackedTables?.Dispose();
        this.PackedTables = packedTables;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        this.HuffmanImage?.Dispose();
        this.ColorCacheColors?.Dispose();
        this.HTreeGroups?.Dispose();
        this.HuffmanTables?.Dispose();
        this.PackedTables?.Dispose();
        this.HuffmanImage = null;
        this.ColorCacheColors = null;
        this.HTreeGroups = null;
        this.HuffmanTables = null;
        this.PackedTables = null;
    }
}
