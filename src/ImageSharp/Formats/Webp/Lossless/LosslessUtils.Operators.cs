// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <content>
/// Contains the operators that <see cref="BundleColorMap(ReadOnlySpan{byte}, int, int, Span{uint})"/> packs a row of palette indices with.
/// </content>
internal static partial class LosslessUtils
{
    /// <summary>
    /// Packs palette indices into packed pixels for the color indexing transform.
    /// </summary>
    /// <remarks>
    /// A packed pixel holds <c>1 &lt;&lt; XBits</c> indices of <c>8 &gt;&gt; XBits</c> bits each in the green byte (bits 8 to 15).
    /// The index of the first pixel is in the low bits. The alpha byte is 255, and red and blue are zero.
    /// Each form reads one vector of indices and writes <c>Count &gt;&gt; XBits</c> packed pixels.
    /// The caller makes sure that each index is less than <c>1 &lt;&lt; (8 &gt;&gt; XBits)</c>, because the palette size sets <c>XBits</c>.
    /// Thus the packed bits of two indices do not overlap, as in the scalar form.
    /// </remarks>
    private interface IBundleOperator
    {
        /// <summary>
        /// Gets the base 2 logarithm of the number of indices in one packed pixel.
        /// </summary>
        static abstract int XBits { get; }

        /// <summary>
        /// Packs 16 indices into <c>16 &gt;&gt; XBits</c> packed pixels.
        /// </summary>
        /// <param name="indices">The indices of 16 adjacent pixels, one in each byte lane.</param>
        /// <param name="destination">The first packed pixel to write.</param>
        static abstract void Bundle(Vector128<byte> indices, ref uint destination);

        /// <summary>
        /// Packs 32 indices into <c>32 &gt;&gt; XBits</c> packed pixels.
        /// </summary>
        /// <param name="indices">The indices of 32 adjacent pixels, one in each byte lane.</param>
        /// <param name="destination">The first packed pixel to write.</param>
        static abstract void Bundle(Vector256<byte> indices, ref uint destination);

        /// <summary>
        /// Packs 64 indices into <c>64 &gt;&gt; XBits</c> packed pixels.
        /// </summary>
        /// <param name="indices">The indices of 64 adjacent pixels, one in each byte lane.</param>
        /// <param name="destination">The first packed pixel to write.</param>
        static abstract void Bundle(Vector512<byte> indices, ref uint destination);
    }

    /// <summary>
    /// Stores one 8-bit index in each pixel: <c>0xff000000 | (index &lt;&lt; 8)</c>.
    /// </summary>
    /// <remarks>
    /// The first widen gives two registers of 16-bit lanes. A left shift by 8 moves each index to the high byte of its lane.
    /// The second widen gives four registers of 32-bit lanes, and an OR sets the alpha byte.
    /// Widen keeps lane order, so packed pixel <c>i</c> holds index <c>i</c>.
    /// </remarks>
    private readonly struct Bundle1Operator : IBundleOperator
    {
        /// <inheritdoc/>
        public static int XBits => 0;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Bundle(Vector128<byte> indices, ref uint destination)
        {
            Vector128<uint> alpha = Vector128.Create(0xff000000u);
            (Vector128<ushort> lower, Vector128<ushort> upper) = Vector128.Widen(indices);
            (Vector128<uint> pixels0, Vector128<uint> pixels1) = Vector128.Widen(Vector128.ShiftLeft(lower, 8));
            (Vector128<uint> pixels2, Vector128<uint> pixels3) = Vector128.Widen(Vector128.ShiftLeft(upper, 8));
            (pixels0 | alpha).StoreUnsafe(ref destination);
            (pixels1 | alpha).StoreUnsafe(ref destination, 4);
            (pixels2 | alpha).StoreUnsafe(ref destination, 8);
            (pixels3 | alpha).StoreUnsafe(ref destination, 12);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Bundle(Vector256<byte> indices, ref uint destination)
        {
            Vector256<uint> alpha = Vector256.Create(0xff000000u);
            (Vector256<ushort> lower, Vector256<ushort> upper) = Vector256.Widen(indices);
            (Vector256<uint> pixels0, Vector256<uint> pixels1) = Vector256.Widen(Vector256.ShiftLeft(lower, 8));
            (Vector256<uint> pixels2, Vector256<uint> pixels3) = Vector256.Widen(Vector256.ShiftLeft(upper, 8));
            (pixels0 | alpha).StoreUnsafe(ref destination);
            (pixels1 | alpha).StoreUnsafe(ref destination, 8);
            (pixels2 | alpha).StoreUnsafe(ref destination, 16);
            (pixels3 | alpha).StoreUnsafe(ref destination, 24);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Bundle(Vector512<byte> indices, ref uint destination)
        {
            Vector512<uint> alpha = Vector512.Create(0xff000000u);
            (Vector512<ushort> lower, Vector512<ushort> upper) = Vector512.Widen(indices);
            (Vector512<uint> pixels0, Vector512<uint> pixels1) = Vector512.Widen(Vector512.ShiftLeft(lower, 8));
            (Vector512<uint> pixels2, Vector512<uint> pixels3) = Vector512.Widen(Vector512.ShiftLeft(upper, 8));
            (pixels0 | alpha).StoreUnsafe(ref destination);
            (pixels1 | alpha).StoreUnsafe(ref destination, 16);
            (pixels2 | alpha).StoreUnsafe(ref destination, 32);
            (pixels3 | alpha).StoreUnsafe(ref destination, 48);
        }
    }

    /// <summary>
    /// Packs two 4-bit indices into each pixel.
    /// </summary>
    /// <remarks>
    /// Each 16-bit lane holds the indices <c>a</c> (low byte) and <c>b</c> (high byte) of two adjacent pixels.
    /// <c>u | (u &gt;&gt; 4)</c> puts <c>a | (b &lt;&lt; 4)</c> in the low byte, because <c>a &lt; 16</c>.
    /// The left shift by 8 moves this value to the high byte and removes the other bits from the lane.
    /// The widen to 32-bit lanes and the OR with the alpha byte give <c>0xff000000 | ((a | (b &lt;&lt; 4)) &lt;&lt; 8)</c>, as in the scalar form.
    /// </remarks>
    private readonly struct Bundle2Operator : IBundleOperator
    {
        /// <inheritdoc/>
        public static int XBits => 1;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Bundle(Vector128<byte> indices, ref uint destination)
        {
            Vector128<uint> alpha = Vector128.Create(0xff000000u);
            Vector128<ushort> pairs = indices.AsUInt16();
            Vector128<ushort> packed = Vector128.ShiftLeft(pairs | Vector128.ShiftRightLogical(pairs, 4), 8);
            (Vector128<uint> pixels0, Vector128<uint> pixels1) = Vector128.Widen(packed);
            (pixels0 | alpha).StoreUnsafe(ref destination);
            (pixels1 | alpha).StoreUnsafe(ref destination, 4);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Bundle(Vector256<byte> indices, ref uint destination)
        {
            Vector256<uint> alpha = Vector256.Create(0xff000000u);
            Vector256<ushort> pairs = indices.AsUInt16();
            Vector256<ushort> packed = Vector256.ShiftLeft(pairs | Vector256.ShiftRightLogical(pairs, 4), 8);
            (Vector256<uint> pixels0, Vector256<uint> pixels1) = Vector256.Widen(packed);
            (pixels0 | alpha).StoreUnsafe(ref destination);
            (pixels1 | alpha).StoreUnsafe(ref destination, 8);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Bundle(Vector512<byte> indices, ref uint destination)
        {
            Vector512<uint> alpha = Vector512.Create(0xff000000u);
            Vector512<ushort> pairs = indices.AsUInt16();
            Vector512<ushort> packed = Vector512.ShiftLeft(pairs | Vector512.ShiftRightLogical(pairs, 4), 8);
            (Vector512<uint> pixels0, Vector512<uint> pixels1) = Vector512.Widen(packed);
            (pixels0 | alpha).StoreUnsafe(ref destination);
            (pixels1 | alpha).StoreUnsafe(ref destination, 16);
        }
    }

    /// <summary>
    /// Packs four 2-bit indices into each pixel.
    /// </summary>
    /// <remarks>
    /// Each 32-bit lane holds the indices <c>a</c>, <c>b</c>, <c>c</c> and <c>d</c> of four adjacent pixels in bits 0, 8, 16 and 24.
    /// Each index is less than 4. <c>t = u | (u &gt;&gt; 6)</c> puts <c>b</c> in bits 2 to 3, and <c>c</c> and <c>d</c> in bits 16 to 19.
    /// <c>t | (t &gt;&gt; 12)</c> moves <c>c</c> and <c>d</c> to bits 4 to 7. Thus the low byte is <c>a | (b &lt;&lt; 2) | (c &lt;&lt; 4) | (d &lt;&lt; 6)</c>.
    /// The left shift by 8 and the mask keep only this byte in the green byte. The OR sets the alpha byte.
    /// </remarks>
    private readonly struct Bundle4Operator : IBundleOperator
    {
        /// <inheritdoc/>
        public static int XBits => 2;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Bundle(Vector128<byte> indices, ref uint destination)
        {
            Vector128<uint> quads = indices.AsUInt32();
            Vector128<uint> t = quads | Vector128.ShiftRightLogical(quads, 6);
            Vector128<uint> packed = Vector128.ShiftLeft(t | Vector128.ShiftRightLogical(t, 12), 8) & Vector128.Create(0x0000ff00u);
            (packed | Vector128.Create(0xff000000u)).StoreUnsafe(ref destination);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Bundle(Vector256<byte> indices, ref uint destination)
        {
            Vector256<uint> quads = indices.AsUInt32();
            Vector256<uint> t = quads | Vector256.ShiftRightLogical(quads, 6);
            Vector256<uint> packed = Vector256.ShiftLeft(t | Vector256.ShiftRightLogical(t, 12), 8) & Vector256.Create(0x0000ff00u);
            (packed | Vector256.Create(0xff000000u)).StoreUnsafe(ref destination);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Bundle(Vector512<byte> indices, ref uint destination)
        {
            Vector512<uint> quads = indices.AsUInt32();
            Vector512<uint> t = quads | Vector512.ShiftRightLogical(quads, 6);
            Vector512<uint> packed = Vector512.ShiftLeft(t | Vector512.ShiftRightLogical(t, 12), 8) & Vector512.Create(0x0000ff00u);
            (packed | Vector512.Create(0xff000000u)).StoreUnsafe(ref destination);
        }
    }

    /// <summary>
    /// Packs eight 1-bit indices into each pixel.
    /// </summary>
    /// <remarks>
    /// Each index is 0 or 1. A left shift by 7 moves the index to the most significant bit of its byte lane.
    /// The extract of the most significant bits gives one bit for each lane, with lane <c>i</c> in bit <c>i</c>.
    /// Thus byte <c>k</c> of the mask holds the eight indices of packed pixel <c>k</c>, the first pixel in the low bit, as in the scalar form.
    /// </remarks>
    private readonly struct Bundle8Operator : IBundleOperator
    {
        /// <inheritdoc/>
        public static int XBits => 3;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Bundle(Vector128<byte> indices, ref uint destination)
        {
            uint mask = Vector128.ExtractMostSignificantBits(Vector128.ShiftLeft(indices, 7));
            destination = 0xff000000u | ((mask & 0xff) << 8);
            Unsafe.Add(ref destination, (nuint)1) = 0xff000000u | (mask & 0xff00);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Bundle(Vector256<byte> indices, ref uint destination)
        {
            uint mask = Vector256.ExtractMostSignificantBits(Vector256.ShiftLeft(indices, 7));
            for (int i = 0; i < 4; i++)
            {
                Unsafe.Add(ref destination, (uint)i) = 0xff000000u | (((mask >> (8 * i)) & 0xff) << 8);
            }
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Bundle(Vector512<byte> indices, ref uint destination)
        {
            ulong mask = Vector512.ExtractMostSignificantBits(Vector512.ShiftLeft(indices, 7));
            for (int i = 0; i < 8; i++)
            {
                Unsafe.Add(ref destination, (uint)i) = 0xff000000u | ((uint)((mask >> (8 * i)) & 0xff) << 8);
            }
        }
    }
}
