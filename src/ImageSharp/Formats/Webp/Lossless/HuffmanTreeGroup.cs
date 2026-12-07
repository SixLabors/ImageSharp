// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// Huffman table group.
/// Includes special handling for the following cases:
///  - IsTrivialLiteral: one common literal base for RED/BLUE/ALPHA (not GREEN)
///  - IsTrivialCode: only 1 code (no bit is read from the bitstream)
///  - UsePackedTable: few enough literal symbols, so all the bit codes can fit into a small look-up table
/// The common literal base, if applicable, is stored in 'LiteralArb'.
/// </summary>
/// <remarks>
/// The tables of all groups are in one buffer, <see cref="Vp8LMetadata.HuffmanTables"/>. The packed tables are in <see cref="Vp8LMetadata.PackedTables"/>.
/// A group keeps the offsets of its tables in these buffers. Thus the decode loop reads a table with one offset, and the group needs no allocation.
/// </remarks>
internal struct HuffmanTreeGroup
{
    /// <summary>
    /// Gets or sets the offset of the green, length prefix and color cache table.
    /// </summary>
    public int Green { get; set; }

    /// <summary>
    /// Gets or sets the offset of the red table.
    /// </summary>
    public int Red { get; set; }

    /// <summary>
    /// Gets or sets the offset of the blue table.
    /// </summary>
    public int Blue { get; set; }

    /// <summary>
    /// Gets or sets the offset of the alpha table.
    /// </summary>
    public int Alpha { get; set; }

    /// <summary>
    /// Gets or sets the offset of the distance prefix table.
    /// </summary>
    public int Dist { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether huffman trees for Red, Blue and Alpha Symbols are trivial (have a single code).
    /// </summary>
    public bool IsTrivialLiteral { get; set; }

    /// <summary>
    /// Gets or sets a the literal argb value of the pixel.
    /// If IsTrivialLiteral is true, this is the ARGB value of the pixel, with Green channel being set to zero.
    /// </summary>
    public uint LiteralArb { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the alpha code has only one symbol. Then the code reads no bits, and <see cref="TrivialAlpha"/> holds the
    /// alpha value.
    /// </summary>
    /// <remarks>
    /// Most images are opaque, so the alpha code usually has one symbol. As in libwebp, the decode loop then does not read the alpha table. This removes one
    /// table load from the serial bit read of each literal pixel.
    /// </remarks>
    public bool IsTrivialAlpha { get; set; }

    /// <summary>
    /// Gets or sets the alpha value of the one alpha symbol in bits 24 to 31, when <see cref="IsTrivialAlpha"/> is <see langword="true"/>.
    /// </summary>
    public uint TrivialAlpha { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether there is only one code.
    /// </summary>
    public bool IsTrivialCode { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to use the packed table for short literal codes.
    /// </summary>
    public bool UsePackedTable { get; set; }

    /// <summary>
    /// Gets or sets the offset of the packed table, which maps the input bits to packed values, or to the green code of a value that is not a literal.
    /// </summary>
    public int PackedTable { get; set; }
}
