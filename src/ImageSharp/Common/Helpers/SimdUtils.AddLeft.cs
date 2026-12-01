// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp;

/// <content>
/// Reconstructs runs of pixels that a left predictor coded.
/// </content>
internal static partial class SimdUtils
{
    /// <summary>
    /// Defines the prefix sum and the left pixel copies of one pixel size in a 16-byte vector.
    /// </summary>
    private interface IAddLeftOperator
    {
        /// <summary>
        /// Gets the byte count of one pixel.
        /// </summary>
        static abstract int BytesPerPixel { get; }

        /// <summary>
        /// Copies the pixel in the low bytes of <paramref name="left"/> to each pixel of a vector.
        /// </summary>
        /// <param name="left">The pixel, first byte lowest.</param>
        /// <returns>The copies.</returns>
        static abstract Vector128<byte> Broadcast(ulong left);

        /// <summary>
        /// Copies the last pixel of a vector to each pixel of the vector.
        /// </summary>
        /// <param name="value">The reconstructed bytes of a block.</param>
        /// <returns>The copies.</returns>
        static abstract Vector128<byte> BroadcastLast(Vector128<byte> value);

        /// <summary>
        /// Gets the sum of the residuals of each byte and the residuals at the same position of the pixels before it in the vector, modulo 256.
        /// </summary>
        /// <param name="value">The residuals of a block.</param>
        /// <returns>The prefix sums.</returns>
        static abstract Vector128<byte> PrefixSum(Vector128<byte> value);
    }

    /// <summary>
    /// Reconstructs a run of pixels that the left predictor coded, in place. Each byte becomes its residual plus the reconstructed byte at the same
    /// position of the pixel to its left, modulo 256.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The PNG Sub filter, the WebP alpha horizontal filter, the WebP lossless left predictor (mode 1) and the WebP color table use this rule. See PNG
    /// Third Edition, section 9.2, https://www.w3.org/TR/png-3/#9Filter-types, and the WebP Lossless Bitstream Specification, sections 4.1 and 4.4,
    /// https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </para>
    /// <para>
    /// The scalar form waits for the pixel to its left at each pixel. For 1, 2, 4 and 8 bytes per pixel, the vector form adds the residuals of 16 bytes
    /// with a prefix sum: each step adds the vector shifted by the pixel size, then by twice that size, and so on. After the steps, byte j holds the sum
    /// of the residuals at j, j - b, j - 2b and so on in the block, for pixel size b. Then one add of the left pixel, copied to each pixel of the block,
    /// gives the reconstructed bytes. Thus the dependency chain is one shuffle and one add for each 16 bytes. A wider vector would need shifts across
    /// its 128-bit lanes, and it would not shorten the chain, so the form uses 128 bits.
    /// </para>
    /// </remarks>
    /// <param name="values">The residuals. On return, the reconstructed bytes. The length is a whole number of pixels.</param>
    /// <param name="bytesPerPixel">The byte count of one pixel, from 1 to 8.</param>
    /// <param name="left">The pixel to the left of the first pixel, in the low <paramref name="bytesPerPixel"/> bytes, first byte lowest.</param>
    public static void AddLeft(Span<byte> values, int bytesPerPixel, ulong left)
    {
        DebugGuard.IsTrue(bytesPerPixel is >= 1 and <= 8, "A pixel has 1 to 8 bytes.");
        DebugGuard.IsTrue(values.Length % bytesPerPixel == 0, "The values hold whole pixels.");

        if (Vector128.IsHardwareAccelerated)
        {
            switch (bytesPerPixel)
            {
                case 1:
                    AddLeft<AddLeft8Operator>(values, left);
                    return;
                case 2:
                    AddLeft<AddLeft16Operator>(values, left);
                    return;
                case 4:
                    AddLeft<AddLeft32Operator>(values, left);
                    return;
                case 8:
                    AddLeft<AddLeft64Operator>(values, left);
                    return;
            }
        }

        AddLeftScalar(values, 0, (uint)bytesPerPixel, left);
    }

    /// <summary>
    /// Reconstructs a run of left-predicted pixels of <typeparamref name="TOperator"/> in blocks of 16 bytes, then the remainder with the scalar form.
    /// </summary>
    /// <typeparam name="TOperator">The pixel size operator.</typeparam>
    /// <param name="values">The residuals. On return, the reconstructed bytes.</param>
    /// <param name="left">The pixel to the left of the first pixel, in the low bytes.</param>
    private static void AddLeft<TOperator>(Span<byte> values, ulong left)
        where TOperator : struct, IAddLeftOperator
    {
        ref byte valuesRef = ref MemoryMarshal.GetReference(values);
        nuint length = (uint)values.Length;
        nuint i = 0;

        // Lane layout: the left pixel is copied to each pixel of the 16 byte lanes. 16 is a multiple of the pixel size, so the copies line up with the
        // pixels of the block.
        Vector128<byte> leftPixels = TOperator.Broadcast(left);
        for (; i + 16 <= length; i += 16)
        {
            Vector128<byte> sums = TOperator.PrefixSum(Vector128.LoadUnsafe(ref valuesRef, i));
            leftPixels = sums + leftPixels;
            leftPixels.StoreUnsafe(ref valuesRef, i);

            // The last pixel of the block is the left pixel of the next block.
            leftPixels = TOperator.BroadcastLast(leftPixels);
        }

        // The left pixel of the remainder is in the low bytes of the copies.
        AddLeftScalar(values, i, (uint)TOperator.BytesPerPixel, leftPixels.AsUInt64().ToScalar());
    }

    /// <summary>
    /// Reconstructs the left-predicted bytes from <paramref name="start"/> to the end, one byte at a time.
    /// </summary>
    /// <param name="values">The residuals. On return, the reconstructed bytes.</param>
    /// <param name="start">The first byte to reconstruct. It is the first byte of a pixel.</param>
    /// <param name="bytesPerPixel">The byte count of one pixel.</param>
    /// <param name="left">The pixel to the left of the pixel at <paramref name="start"/>, in the low bytes.</param>
    private static void AddLeftScalar(Span<byte> values, nuint start, nuint bytesPerPixel, ulong left)
    {
        ref byte valuesRef = ref MemoryMarshal.GetReference(values);
        nuint length = (uint)values.Length;
        nuint i = start;

        // The first pixel adds the bytes of the left pixel. Each later byte adds the reconstructed byte one pixel before it.
        for (nuint k = 0; k < bytesPerPixel && i < length; k++, i++)
        {
            ref byte value = ref Unsafe.Add(ref valuesRef, i);
            value = (byte)(value + (byte)(left >> (int)(8 * k)));
        }

        for (; i < length; i++)
        {
            ref byte value = ref Unsafe.Add(ref valuesRef, i);
            value = (byte)(value + Unsafe.Add(ref valuesRef, i - bytesPerPixel));
        }
    }

    /// <summary>
    /// The pixel size operator of 1 byte for each pixel.
    /// </summary>
    private readonly struct AddLeft8Operator : IAddLeftOperator
    {
        /// <inheritdoc/>
        public static int BytesPerPixel => 1;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> Broadcast(ulong left) => Vector128.Create((byte)left);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> BroadcastLast(Vector128<byte> value) => Vector128.Shuffle(value, Vector128.Create((byte)15));

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> PrefixSum(Vector128<byte> value)
        {
            value += Vector128_.ShiftLeftBytesInVector(value, 1);
            value += Vector128_.ShiftLeftBytesInVector(value, 2);
            value += Vector128_.ShiftLeftBytesInVector(value, 4);
            return value + Vector128_.ShiftLeftBytesInVector(value, 8);
        }
    }

    /// <summary>
    /// The pixel size operator of 2 bytes for each pixel.
    /// </summary>
    private readonly struct AddLeft16Operator : IAddLeftOperator
    {
        /// <inheritdoc/>
        public static int BytesPerPixel => 2;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> Broadcast(ulong left) => Vector128.Create((ushort)left).AsByte();

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> BroadcastLast(Vector128<byte> value) => Vector128.Shuffle(value.AsUInt16(), Vector128.Create((ushort)7)).AsByte();

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> PrefixSum(Vector128<byte> value)
        {
            value += Vector128_.ShiftLeftBytesInVector(value, 2);
            value += Vector128_.ShiftLeftBytesInVector(value, 4);
            return value + Vector128_.ShiftLeftBytesInVector(value, 8);
        }
    }

    /// <summary>
    /// The pixel size operator of 4 bytes for each pixel.
    /// </summary>
    private readonly struct AddLeft32Operator : IAddLeftOperator
    {
        /// <inheritdoc/>
        public static int BytesPerPixel => 4;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> Broadcast(ulong left) => Vector128.Create((uint)left).AsByte();

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> BroadcastLast(Vector128<byte> value) => Vector128.Shuffle(value.AsUInt32(), Vector128.Create(3u)).AsByte();

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> PrefixSum(Vector128<byte> value)
        {
            value += Vector128_.ShiftLeftBytesInVector(value, 4);
            return value + Vector128_.ShiftLeftBytesInVector(value, 8);
        }
    }

    /// <summary>
    /// The pixel size operator of 8 bytes for each pixel.
    /// </summary>
    private readonly struct AddLeft64Operator : IAddLeftOperator
    {
        /// <inheritdoc/>
        public static int BytesPerPixel => 8;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> Broadcast(ulong left) => Vector128.Create(left).AsByte();

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> BroadcastLast(Vector128<byte> value) => Vector128.Shuffle(value.AsUInt64(), Vector128.Create(1ul)).AsByte();

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> PrefixSum(Vector128<byte> value) => value + Vector128_.ShiftLeftBytesInVector(value, 8);
    }
}
