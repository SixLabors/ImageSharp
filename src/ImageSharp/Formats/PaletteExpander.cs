// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SixLabors.ImageSharp.Formats;

/// <summary>
/// Expands rows of palette indices to pixels through a palette that is already converted to the pixel type.
/// </summary>
/// <remarks>
/// <para>
/// BMP and PNG pack 1, 2, 4 or 8 bits of index for each pixel. The first pixel is in the most significant bits of
/// a byte. WebP packs the indices of the color indexing transform the other way: the first pixel is in the least
/// significant bits. See the WebP Lossless Bitstream Specification, section 4.4 "Color Indexing Transform":
/// https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification#44_color_indexing_transform.
/// Each pixel is one palette entry, so the decoder converts the palette to <c>TPixel</c> one time. Then each
/// pixel is one table load and one store, with no color conversion.
/// </para>
/// <para>
/// A table load at a per-pixel index is a gather, so the expansion is scalar. Each index operator unpacks one
/// whole source byte with constant shifts.
/// </para>
/// <para>
/// A byte palette with 1, 2 or 4 bits for each index has a faster form. A source byte has only 256 values, so a table of 256
/// entries holds the palette bytes of all indices of each value. Then each source byte is one table load and one store of 8, 4
/// or 2 bytes.
/// </para>
/// <para>
/// The palette has one entry for each value that an index can have: 2, 4, 16 or 256 entries. The decoder fills
/// the entries that the file palette does not define. Thus each index selects an entry, and the loads need no
/// bounds checks.
/// </para>
/// </remarks>
internal static class PaletteExpander
{
    /// <summary>
    /// Unpacks the indices of one source byte to pixels.
    /// </summary>
    public interface IIndexOperator
    {
        /// <summary>
        /// Gets the bit count of one index.
        /// </summary>
        static abstract int BitsPerIndex { get; }

        /// <summary>
        /// Gets the index count of one byte.
        /// </summary>
        static abstract int IndicesPerByte { get; }

        /// <summary>
        /// Gets the right shift that moves the index at a position in the byte to bit 0.
        /// </summary>
        /// <param name="position">The position of the index in the byte, from 0 to <see cref="IndicesPerByte"/> - 1.</param>
        /// <returns>The shift.</returns>
        static abstract int Shift(int position);

        /// <summary>
        /// Writes the pixels of all indices in one byte, first index first.
        /// </summary>
        /// <typeparam name="TPixel">The pixel type.</typeparam>
        /// <param name="value">The source byte.</param>
        /// <param name="palette">The first palette entry. The palette has an entry for each possible index.</param>
        /// <param name="destination">The first destination pixel. <see cref="IndicesPerByte"/> pixels are written.</param>
        static abstract void Expand<TPixel>(uint value, ref TPixel palette, ref TPixel destination)
            where TPixel : unmanaged;
    }

    /// <summary>
    /// Expands one row of palette indices.
    /// </summary>
    /// <typeparam name="TPixel">The pixel type.</typeparam>
    /// <param name="indices">The packed indices. It holds at least the bytes of <paramref name="destination"/>.</param>
    /// <param name="bitsPerIndex">The bit count of one index: 1, 2, 4 or 8.</param>
    /// <param name="palette">The palette, converted to <typeparamref name="TPixel"/>. It has an entry for each possible index.</param>
    /// <param name="destination">The destination pixels.</param>
    public static void Expand<TPixel>(ReadOnlySpan<byte> indices, int bitsPerIndex, ReadOnlySpan<TPixel> palette, Span<TPixel> destination)
        where TPixel : unmanaged
    {
        switch (bitsPerIndex)
        {
            case 1:
                Expand<TPixel, Index1Operator>(indices, palette, destination);
                break;
            case 2:
                Expand<TPixel, Index2Operator>(indices, palette, destination);
                break;
            case 4:
                Expand<TPixel, Index4Operator>(indices, palette, destination);
                break;
            default:
                Expand<TPixel, Index8Operator>(indices, palette, destination);
                break;
        }
    }

    /// <summary>
    /// Expands one row of palette indices that are packed with the first pixel in the least significant bits, as WebP packs them.
    /// </summary>
    /// <typeparam name="TPixel">The pixel type.</typeparam>
    /// <param name="indices">The packed indices. It holds at least the bytes of <paramref name="destination"/>.</param>
    /// <param name="bitsPerIndex">The bit count of one index: 1, 2, 4 or 8.</param>
    /// <param name="palette">The palette, converted to <typeparamref name="TPixel"/>. It has an entry for each possible index.</param>
    /// <param name="destination">The destination pixels.</param>
    public static void ExpandLowBitsFirst<TPixel>(ReadOnlySpan<byte> indices, int bitsPerIndex, ReadOnlySpan<TPixel> palette, Span<TPixel> destination)
        where TPixel : unmanaged
    {
        switch (bitsPerIndex)
        {
            case 1:
                Expand<TPixel, Index1LowBitsFirstOperator>(indices, palette, destination);
                break;
            case 2:
                Expand<TPixel, Index2LowBitsFirstOperator>(indices, palette, destination);
                break;
            case 4:
                Expand<TPixel, Index4LowBitsFirstOperator>(indices, palette, destination);
                break;
            default:
                Expand<TPixel, Index8Operator>(indices, palette, destination);
                break;
        }
    }

    /// <summary>
    /// Builds the table of <see cref="ExpandBytesLowBitsFirst"/> for a byte palette whose indices are packed with the first pixel in the
    /// least significant bits.
    /// </summary>
    /// <param name="bitsPerIndex">The bit count of one index: 1, 2 or 4.</param>
    /// <param name="palette">The palette. It has an entry for each possible index.</param>
    /// <param name="table">Receives the 256 entries.</param>
    public static void BuildByteTableLowBitsFirst(int bitsPerIndex, ReadOnlySpan<byte> palette, Span<ulong> table)
    {
        switch (bitsPerIndex)
        {
            case 1:
                BuildByteTable<Index1LowBitsFirstOperator>(palette, table);
                break;
            case 2:
                BuildByteTable<Index2LowBitsFirstOperator>(palette, table);
                break;
            default:
                BuildByteTable<Index4LowBitsFirstOperator>(palette, table);
                break;
        }
    }

    /// <summary>
    /// Expands one row of byte palette indices that are packed with the first pixel in the least significant bits, with a table from
    /// <see cref="BuildByteTableLowBitsFirst"/>.
    /// </summary>
    /// <param name="indices">The packed indices. It holds at least the bytes of <paramref name="destination"/>.</param>
    /// <param name="bitsPerIndex">The bit count of one index: 1, 2 or 4. It is the bit count of the table.</param>
    /// <param name="palette">The palette. It has an entry for each possible index.</param>
    /// <param name="table">The 256 entries for <paramref name="palette"/> and <paramref name="bitsPerIndex"/>.</param>
    /// <param name="destination">The destination bytes.</param>
    public static void ExpandBytesLowBitsFirst(
        ReadOnlySpan<byte> indices,
        int bitsPerIndex,
        ReadOnlySpan<byte> palette,
        ReadOnlySpan<ulong> table,
        Span<byte> destination)
    {
        switch (bitsPerIndex)
        {
            case 1:
                ExpandBytes<Index1LowBitsFirstOperator>(indices, palette, table, destination);
                break;
            case 2:
                ExpandBytes<Index2LowBitsFirstOperator>(indices, palette, table, destination);
                break;
            default:
                ExpandBytes<Index4LowBitsFirstOperator>(indices, palette, table, destination);
                break;
        }
    }

    /// <summary>
    /// Builds the table of <see cref="ExpandBytes{TOperator}"/>: for each source byte value, the palette bytes of all its indices.
    /// </summary>
    /// <remarks>
    /// Byte k of an entry in memory order is the palette byte of index k of the source byte. The store of an entry writes the bytes in
    /// memory order, so on a big-endian platform the entry is reversed.
    /// </remarks>
    /// <typeparam name="TOperator">The index operator: 1, 2 or 4 bits for each index.</typeparam>
    /// <param name="palette">The palette. It has an entry for each possible index.</param>
    /// <param name="table">Receives the 256 entries.</param>
    public static void BuildByteTable<TOperator>(ReadOnlySpan<byte> palette, Span<ulong> table)
        where TOperator : struct, IIndexOperator
    {
        DebugGuard.MustBeGreaterThanOrEqualTo(palette.Length, 1 << TOperator.BitsPerIndex, nameof(palette));
        DebugGuard.MustBeGreaterThanOrEqualTo(table.Length, 256, nameof(table));

        uint mask = (1U << TOperator.BitsPerIndex) - 1;
        for (int value = 0; value < 256; value++)
        {
            ulong entry = 0;
            for (int position = 0; position < TOperator.IndicesPerByte; position++)
            {
                entry |= (ulong)palette[(int)(((uint)value >> TOperator.Shift(position)) & mask)] << (8 * position);
            }

            // The store writes IndicesPerByte bytes, so the reversed entry is shifted down to its low bytes.
            table[value] = BitConverter.IsLittleEndian ? entry : BinaryPrimitives.ReverseEndianness(entry) >> (64 - (8 * TOperator.IndicesPerByte));
        }
    }

    /// <summary>
    /// Expands one row of byte palette indices with a table from <see cref="BuildByteTable{TOperator}"/>.
    /// </summary>
    /// <typeparam name="TOperator">The index operator: 1, 2 or 4 bits for each index.</typeparam>
    /// <param name="indices">The packed indices. It holds at least the bytes of <paramref name="destination"/>.</param>
    /// <param name="palette">The palette. It has an entry for each possible index.</param>
    /// <param name="table">The 256 entries for <paramref name="palette"/> and <typeparamref name="TOperator"/>.</param>
    /// <param name="destination">The destination bytes.</param>
    public static void ExpandBytes<TOperator>(ReadOnlySpan<byte> indices, ReadOnlySpan<byte> palette, ReadOnlySpan<ulong> table, Span<byte> destination)
        where TOperator : struct, IIndexOperator
    {
        int width = destination.Length;
        int wholeBytes = width / TOperator.IndicesPerByte;
        DebugGuard.MustBeGreaterThanOrEqualTo(
            indices.Length,
            wholeBytes + (width % TOperator.IndicesPerByte == 0 ? 0 : 1),
            nameof(indices));

        DebugGuard.MustBeGreaterThanOrEqualTo(table.Length, 256, nameof(table));

        ref byte indexBase = ref MemoryMarshal.GetReference(indices);
        ref ulong tableBase = ref MemoryMarshal.GetReference(table);
        ref byte destinationBase = ref MemoryMarshal.GetReference(destination);

        // Source byte i gives destination bytes i * IndicesPerByte to (i + 1) * IndicesPerByte - 1: one table load, then one store of
        // the low IndicesPerByte bytes of the entry. IndicesPerByte is a constant of the operator, so the JIT keeps one store width.
        for (int i = 0; i < wholeBytes; i++)
        {
            ulong entry = Unsafe.Add(ref tableBase, (uint)Unsafe.Add(ref indexBase, (uint)i));
            ref byte target = ref Unsafe.Add(ref destinationBase, (uint)(i * TOperator.IndicesPerByte));
            if (TOperator.IndicesPerByte == 8)
            {
                Unsafe.WriteUnaligned(ref target, entry);
            }
            else if (TOperator.IndicesPerByte == 4)
            {
                Unsafe.WriteUnaligned(ref target, (uint)entry);
            }
            else
            {
                Unsafe.WriteUnaligned(ref target, (ushort)entry);
            }
        }

        // The last byte can hold fewer indices than the row needs. Its indices go through the palette, as in Expand.
        int x = wholeBytes * TOperator.IndicesPerByte;
        if (x < width)
        {
            ref byte paletteBase = ref MemoryMarshal.GetReference(palette);
            uint value = Unsafe.Add(ref indexBase, (uint)wholeBytes);
            uint mask = (1U << TOperator.BitsPerIndex) - 1;
            for (int position = 0; x < width; x++, position++)
            {
                Unsafe.Add(ref destinationBase, (uint)x) = Unsafe.Add(ref paletteBase, (nuint)((value >> TOperator.Shift(position)) & mask));
            }
        }
    }

    /// <summary>
    /// Expands one row of palette indices with <typeparamref name="TOperator"/>.
    /// </summary>
    /// <typeparam name="TPixel">The pixel type.</typeparam>
    /// <typeparam name="TOperator">The index operator.</typeparam>
    /// <param name="indices">The packed indices. It holds at least the bytes of <paramref name="destination"/>.</param>
    /// <param name="palette">The palette, converted to <typeparamref name="TPixel"/>. It has an entry for each possible index.</param>
    /// <param name="destination">The destination pixels.</param>
    public static void Expand<TPixel, TOperator>(ReadOnlySpan<byte> indices, ReadOnlySpan<TPixel> palette, Span<TPixel> destination)
        where TPixel : unmanaged
        where TOperator : struct, IIndexOperator
    {
        int width = destination.Length;
        int wholeBytes = width / TOperator.IndicesPerByte;
        DebugGuard.MustBeGreaterThanOrEqualTo(
            indices.Length,
            wholeBytes + (width % TOperator.IndicesPerByte == 0 ? 0 : 1),
            nameof(indices));

        // Each index has BitsPerIndex bits, so it is less than 2^BitsPerIndex. A palette with that many entries
        // has an entry for each index, so the loads below need no bounds check.
        DebugGuard.MustBeGreaterThanOrEqualTo(palette.Length, 1 << TOperator.BitsPerIndex, nameof(palette));

        ref byte indexBase = ref MemoryMarshal.GetReference(indices);
        ref TPixel paletteBase = ref MemoryMarshal.GetReference(palette);
        ref TPixel destinationBase = ref MemoryMarshal.GetReference(destination);

        // Byte i holds the indices of pixels i * IndicesPerByte to (i + 1) * IndicesPerByte - 1. IndicesPerByte is a
        // constant of the operator, so the JIT folds the multiply to a shift, and the operator body is inlined.
        for (int i = 0; i < wholeBytes; i++)
        {
            TOperator.Expand(Unsafe.Add(ref indexBase, (uint)i), ref paletteBase, ref Unsafe.Add(ref destinationBase, (uint)(i * TOperator.IndicesPerByte)));
        }

        // The last byte can hold fewer indices than the row needs. The row ends inside this byte, and the bits after the
        // last index are padding. The operator gives the shift of each position, so this loop does the same shifts as the
        // operator, but stops at the row width. The mask has the low BitsPerIndex bits set, for example 0b11 for 2 bits.
        int x = wholeBytes * TOperator.IndicesPerByte;
        if (x < width)
        {
            uint value = Unsafe.Add(ref indexBase, (uint)wholeBytes);
            uint mask = (1U << TOperator.BitsPerIndex) - 1;
            for (int position = 0; x < width; x++, position++)
            {
                Unsafe.Add(ref destinationBase, (uint)x) = Unsafe.Add(ref paletteBase, (nuint)((value >> TOperator.Shift(position)) & mask));
            }
        }
    }

    /// <summary>
    /// Unpacks 8 indices of 1 bit from one byte.
    /// </summary>
    public readonly struct Index1Operator : IIndexOperator
    {
        /// <inheritdoc/>
        public static int BitsPerIndex => 1;

        /// <inheritdoc/>
        public static int IndicesPerByte => 8;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Shift(int position) => 7 - position;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Expand<TPixel>(uint value, ref TPixel palette, ref TPixel destination)
            where TPixel : unmanaged
        {
            // Byte layout, most significant bit first: [p0 p1 p2 p3 p4 p5 p6 p7], one bit for each pixel.
            // Pixel i is bit 7 - i: shift it down to bit 0, then AND 1 removes the bits of the pixels before it.
            // Pixel 0 needs no AND because the shift by 7 leaves only one bit of the byte.
            destination = Unsafe.Add(ref palette, (nuint)(value >> 7));
            Unsafe.Add(ref destination, 1U) = Unsafe.Add(ref palette, (nuint)((value >> 6) & 1));
            Unsafe.Add(ref destination, 2U) = Unsafe.Add(ref palette, (nuint)((value >> 5) & 1));
            Unsafe.Add(ref destination, 3U) = Unsafe.Add(ref palette, (nuint)((value >> 4) & 1));
            Unsafe.Add(ref destination, 4U) = Unsafe.Add(ref palette, (nuint)((value >> 3) & 1));
            Unsafe.Add(ref destination, 5U) = Unsafe.Add(ref palette, (nuint)((value >> 2) & 1));
            Unsafe.Add(ref destination, 6U) = Unsafe.Add(ref palette, (nuint)((value >> 1) & 1));
            Unsafe.Add(ref destination, 7U) = Unsafe.Add(ref palette, (nuint)(value & 1));
        }
    }

    /// <summary>
    /// Unpacks 4 indices of 2 bits from one byte.
    /// </summary>
    public readonly struct Index2Operator : IIndexOperator
    {
        /// <inheritdoc/>
        public static int BitsPerIndex => 2;

        /// <inheritdoc/>
        public static int IndicesPerByte => 4;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Shift(int position) => 6 - (2 * position);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Expand<TPixel>(uint value, ref TPixel palette, ref TPixel destination)
            where TPixel : unmanaged
        {
            // Byte layout, most significant bits first: [p0 p0 p1 p1 p2 p2 p3 p3], two bits for each pixel.
            // Pixel i is bits 7 - 2i and 6 - 2i: shift them down by 6 - 2i, then AND 3 (0b11) keeps two bits.
            // Pixel 0 needs no AND because the shift by 6 leaves only two bits of the byte.
            destination = Unsafe.Add(ref palette, (nuint)(value >> 6));
            Unsafe.Add(ref destination, 1U) = Unsafe.Add(ref palette, (nuint)((value >> 4) & 3));
            Unsafe.Add(ref destination, 2U) = Unsafe.Add(ref palette, (nuint)((value >> 2) & 3));
            Unsafe.Add(ref destination, 3U) = Unsafe.Add(ref palette, (nuint)(value & 3));
        }
    }

    /// <summary>
    /// Unpacks 2 indices of 4 bits from one byte.
    /// </summary>
    public readonly struct Index4Operator : IIndexOperator
    {
        /// <inheritdoc/>
        public static int BitsPerIndex => 4;

        /// <inheritdoc/>
        public static int IndicesPerByte => 2;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Shift(int position) => 4 - (4 * position);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Expand<TPixel>(uint value, ref TPixel palette, ref TPixel destination)
            where TPixel : unmanaged
        {
            // Byte layout: [p0 p0 p0 p0 p1 p1 p1 p1]. Pixel 0 is the high nibble: shift it down by 4.
            // Pixel 1 is the low nibble: AND 15 (0b1111) removes the high nibble.
            destination = Unsafe.Add(ref palette, (nuint)(value >> 4));
            Unsafe.Add(ref destination, 1U) = Unsafe.Add(ref palette, (nuint)(value & 15));
        }
    }

    /// <summary>
    /// Unpacks 8 indices of 1 bit from one byte, the first pixel in the least significant bit.
    /// </summary>
    public readonly struct Index1LowBitsFirstOperator : IIndexOperator
    {
        /// <inheritdoc/>
        public static int BitsPerIndex => 1;

        /// <inheritdoc/>
        public static int IndicesPerByte => 8;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Shift(int position) => position;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Expand<TPixel>(uint value, ref TPixel palette, ref TPixel destination)
            where TPixel : unmanaged
        {
            // Byte layout, least significant bit first: [p7 p6 p5 p4 p3 p2 p1 p0], one bit for each pixel.
            // Pixel i is bit i: shift it down to bit 0, then AND 1 removes the bits of the pixels after it.
            // Pixel 7 needs no AND because the shift by 7 leaves only one bit of the byte.
            destination = Unsafe.Add(ref palette, (nuint)(value & 1));
            Unsafe.Add(ref destination, 1U) = Unsafe.Add(ref palette, (nuint)((value >> 1) & 1));
            Unsafe.Add(ref destination, 2U) = Unsafe.Add(ref palette, (nuint)((value >> 2) & 1));
            Unsafe.Add(ref destination, 3U) = Unsafe.Add(ref palette, (nuint)((value >> 3) & 1));
            Unsafe.Add(ref destination, 4U) = Unsafe.Add(ref palette, (nuint)((value >> 4) & 1));
            Unsafe.Add(ref destination, 5U) = Unsafe.Add(ref palette, (nuint)((value >> 5) & 1));
            Unsafe.Add(ref destination, 6U) = Unsafe.Add(ref palette, (nuint)((value >> 6) & 1));
            Unsafe.Add(ref destination, 7U) = Unsafe.Add(ref palette, (nuint)(value >> 7));
        }
    }

    /// <summary>
    /// Unpacks 4 indices of 2 bits from one byte, the first pixel in the least significant bits.
    /// </summary>
    public readonly struct Index2LowBitsFirstOperator : IIndexOperator
    {
        /// <inheritdoc/>
        public static int BitsPerIndex => 2;

        /// <inheritdoc/>
        public static int IndicesPerByte => 4;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Shift(int position) => 2 * position;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Expand<TPixel>(uint value, ref TPixel palette, ref TPixel destination)
            where TPixel : unmanaged
        {
            // Byte layout, least significant bits first: [p3 p3 p2 p2 p1 p1 p0 p0], two bits for each pixel.
            // Pixel i is bits 2i and 2i + 1: shift them down by 2i, then AND 3 (0b11) keeps two bits.
            // Pixel 3 needs no AND because the shift by 6 leaves only two bits of the byte.
            destination = Unsafe.Add(ref palette, (nuint)(value & 3));
            Unsafe.Add(ref destination, 1U) = Unsafe.Add(ref palette, (nuint)((value >> 2) & 3));
            Unsafe.Add(ref destination, 2U) = Unsafe.Add(ref palette, (nuint)((value >> 4) & 3));
            Unsafe.Add(ref destination, 3U) = Unsafe.Add(ref palette, (nuint)(value >> 6));
        }
    }

    /// <summary>
    /// Unpacks 2 indices of 4 bits from one byte, the first pixel in the low nibble.
    /// </summary>
    public readonly struct Index4LowBitsFirstOperator : IIndexOperator
    {
        /// <inheritdoc/>
        public static int BitsPerIndex => 4;

        /// <inheritdoc/>
        public static int IndicesPerByte => 2;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Shift(int position) => 4 * position;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Expand<TPixel>(uint value, ref TPixel palette, ref TPixel destination)
            where TPixel : unmanaged
        {
            // Byte layout: [p1 p1 p1 p1 p0 p0 p0 p0]. Pixel 0 is the low nibble: AND 15 (0b1111) removes the high nibble.
            // Pixel 1 is the high nibble: shift it down by 4.
            destination = Unsafe.Add(ref palette, (nuint)(value & 15));
            Unsafe.Add(ref destination, 1U) = Unsafe.Add(ref palette, (nuint)(value >> 4));
        }
    }

    /// <summary>
    /// Takes one index of 8 bits from one byte.
    /// </summary>
    public readonly struct Index8Operator : IIndexOperator
    {
        /// <inheritdoc/>
        public static int BitsPerIndex => 8;

        /// <inheritdoc/>
        public static int IndicesPerByte => 1;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Shift(int position) => 0;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Expand<TPixel>(uint value, ref TPixel palette, ref TPixel destination)
            where TPixel : unmanaged
            => destination = Unsafe.Add(ref palette, (nuint)value);
    }
}
