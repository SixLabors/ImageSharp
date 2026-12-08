// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;

namespace SixLabors.ImageSharp.Compression;

/// <summary>
/// Maps LZ77 distances to and from the short distances that are expressed as row and column offsets.
/// </summary>
internal static class Lz77DistanceCodes
{
    /// <summary>
    /// The number of short distances. Each codec handles its remaining distance symbols separately.
    /// </summary>
    public const int Count = 120;

    /// <summary>
    /// Gets packed row and column offsets in wire order. Static byte data requires no managed table allocation.
    /// </summary>
    private static ReadOnlySpan<byte> Offsets =>
    [
        0x18, 0x07, 0x17, 0x19, 0x28, 0x06, 0x27, 0x29, 0x16, 0x1a,
        0x26, 0x2a, 0x38, 0x05, 0x37, 0x39, 0x15, 0x1b, 0x36, 0x3a,
        0x25, 0x2b, 0x48, 0x04, 0x47, 0x49, 0x14, 0x1c, 0x35, 0x3b,
        0x46, 0x4a, 0x24, 0x2c, 0x58, 0x45, 0x4b, 0x34, 0x3c, 0x03,
        0x57, 0x59, 0x13, 0x1d, 0x56, 0x5a, 0x23, 0x2d, 0x44, 0x4c,
        0x55, 0x5b, 0x33, 0x3d, 0x68, 0x02, 0x67, 0x69, 0x12, 0x1e,
        0x66, 0x6a, 0x22, 0x2e, 0x54, 0x5c, 0x43, 0x4d, 0x65, 0x6b,
        0x32, 0x3e, 0x78, 0x01, 0x77, 0x79, 0x53, 0x5d, 0x11, 0x1f,
        0x64, 0x6c, 0x42, 0x4e, 0x76, 0x7a, 0x21, 0x2f, 0x75, 0x7b,
        0x31, 0x3f, 0x63, 0x6d, 0x52, 0x5e, 0x00, 0x74, 0x7c, 0x41,
        0x4f, 0x10, 0x20, 0x62, 0x6e, 0x30, 0x73, 0x7d, 0x51, 0x5f,
        0x40, 0x72, 0x7e, 0x61, 0x6f, 0x50, 0x71, 0x7f, 0x60, 0x70
    ];

    /// <summary>
    /// Gets the short-distance index of each packed row and column offset. This is the inverse of <see cref="Offsets"/>.
    /// A packed offset that no index uses holds 255. <see cref="GetSymbol"/> never reads such an entry. Static byte data requires no
    /// managed table allocation.
    /// </summary>
    private static ReadOnlySpan<byte> Indices =>
    [
        96,   73,  55,  39,  23,  13,   5,  1,  255, 255, 255, 255, 255, 255, 255, 255,
        101,  78,  58,  42,  26,  16,   8,  2,    0,   3,  9,   17,  27,  43,  59,  79,
        102,  86,  62,  46,  32,  20,  10,  6,    4,   7,  11,  21,  33,  47,  63,  87,
        105,  90,  70,  52,  37,  28,  18,  14,  12,  15,  19,  29,  38,  53,  71,  91,
        110,  99,  82,  66,  48,  35,  30,  24,  22,  25,  31,  36,  49,  67,  83, 100,
        115, 108,  94,  76,  64,  50,  44,  40,  34,  41,  45,  51,  65,  77,  95, 109,
        118, 113, 103,  92,  80,  68,  60,  56,  54,  57,  61,  69,  81,  93, 104, 114,
        119, 116, 111, 106,  97,  88,  84,  74,  72,  75,  85,  89,  98, 107, 112, 117
    ];

    /// <summary>
    /// Decodes a zero-based short-distance index for the supplied row width or distance multiplier.
    /// </summary>
    /// <param name="index">The short-distance index, from zero through <see cref="Count"/> minus one.</param>
    /// <param name="multiplier">The number of values represented by one preceding row.</param>
    /// <returns>The backward distance in values, with a minimum of one.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetDistance(int index, int multiplier)
    {
        // The upper nibble stores the preceding-row count. The lower nibble stores 8 minus the column offset.
        // Narrow rows can produce zero or negative distances; both formats define those entries as distance one.
        int offset = Offsets[index];
        int distance = (8 - (offset & 15)) + ((offset >> 4) * multiplier);
        return distance > 1 ? distance : 1;
    }

    /// <summary>
    /// Encodes a backward distance as a zero-based distance symbol.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A short distance gets its short-distance index, from zero through <see cref="Count"/> minus one. Any other distance gets
    /// <see cref="Count"/> plus the distance minus one. A multiplier of zero has no short distances, so the symbol is the distance minus one.
    /// JPEG XL writes this symbol. The WebP plane code is this symbol plus one.
    /// </para>
    /// <para>
    /// For a multiplier of 16 or more, each short distance has exactly one index. For a smaller multiplier, several indices can give the
    /// same distance. Then the method returns the index of the split of the distance into rows (the distance divided by the multiplier)
    /// and a column. The WebP encoder output depends on this choice.
    /// </para>
    /// </remarks>
    /// <param name="distance">The backward distance in values. It is one or more.</param>
    /// <param name="multiplier">The number of values represented by one preceding row, or zero for no short distances.</param>
    /// <returns>The zero-based distance symbol.</returns>
    public static int GetSymbol(int distance, int multiplier)
    {
        if (multiplier == 0)
        {
            return distance - 1;
        }

        // Split the distance into preceding rows and a column. A column of at most 8 is a short distance to the left on the same number
        // of rows. A column less than 8 from the row end is a short distance to the right on the next row. Each case builds the packed
        // offset of Offsets: the row count times 16, plus 8 minus the column offset.
        int rows = distance / multiplier;
        int column = distance - (rows * multiplier);
        if (column <= 8 && rows < 8)
        {
            return Indices[(rows * 16) + 8 - column];
        }

        if (column > multiplier - 8 && rows < 7)
        {
            return Indices[((rows + 1) * 16) + 8 + (multiplier - column)];
        }

        return Count + distance - 1;
    }
}
