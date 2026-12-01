// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// Near-lossless image preprocessing adjusts pixel values to help compressibility with a guarantee
/// of maximum deviation between original and resulting pixel values.
/// </summary>
internal static class NearLosslessEncoder
{
    /// <summary>
    /// The image size below which near lossless preprocessing is not applied. Both dimensions must be less than this value to skip it.
    /// </summary>
    private const int MinDimForNearLossless = 64;

    /// <summary>
    /// Applies near lossless preprocessing. It runs passes with a decreasing number of removed bits, from the quality limit down to 1.
    /// Small images and images with fewer than 3 rows are copied without change.
    /// </summary>
    /// <param name="memoryAllocator">The memory allocator for the row scratch buffer.</param>
    /// <param name="xSize">The image width.</param>
    /// <param name="ySize">The image height.</param>
    /// <param name="quality">The near lossless quality, from 0 to 99.</param>
    /// <param name="argbSrc">The source pixels.</param>
    /// <param name="argbDst">Receives the processed pixels. It has the image size.</param>
    public static void ApplyNearLossless(MemoryAllocator memoryAllocator, int xSize, int ySize, int quality, Buffer2D<uint> argbSrc, Buffer2D<uint> argbDst)
    {
        int limitBits = LosslessUtils.NearLosslessBits(quality);

        // For small icon images, don't attempt to apply near-lossless compression.
        if ((xSize < MinDimForNearLossless && ySize < MinDimForNearLossless) || ySize < 3)
        {
            for (int y = 0; y < ySize; y++)
            {
                argbSrc.DangerousGetRowSpan(y)[..xSize].CopyTo(argbDst.DangerousGetRowSpan(y));
            }

            return;
        }

        // Three rows: above, current and below. No clear: each pass copies a row into the buffer before it reads it.
        using IMemoryOwner<uint> copyBuffer = memoryAllocator.Allocate<uint>(xSize * 3);
        Span<uint> rows = copyBuffer.GetSpan();
        NearLossless(xSize, ySize, argbSrc, limitBits, rows, argbDst);
        for (int i = limitBits - 1; i != 0; i--)
        {
            NearLossless(xSize, ySize, argbDst, i, rows, argbDst);
        }
    }

    /// <summary>
    /// Runs one near lossless pass. A pixel that differs from one of its 4 neighbors by the limit or more in any channel is rounded
    /// to a multiple of 2^limitBits in each channel. The border pixels and smooth pixels do not change.
    /// </summary>
    /// <param name="xSize">The image width.</param>
    /// <param name="ySize">The image height. It must be at least 2.</param>
    /// <param name="argbSrc">The source pixels.</param>
    /// <param name="limitBits">The number of low bits to remove, from 1 to 5.</param>
    /// <param name="copyBuffer">A scratch buffer for three rows.</param>
    /// <param name="argbDst">Receives the processed pixels. It can be the source.</param>
    private static void NearLossless(int xSize, int ySize, Buffer2D<uint> argbSrc, int limitBits, Span<uint> copyBuffer, Buffer2D<uint> argbDst)
    {
        NearLosslessOperator operation = new(limitBits);
        Span<uint> prevRow = copyBuffer[..xSize];
        Span<uint> currRow = copyBuffer.Slice(xSize, xSize);
        Span<uint> nextRow = copyBuffer.Slice(xSize * 2, xSize);
        argbSrc.DangerousGetRowSpan(0)[..xSize].CopyTo(currRow);
        argbSrc.DangerousGetRowSpan(1)[..xSize].CopyTo(nextRow);

        for (int y = 0; y < ySize; y++)
        {
            Span<uint> srcRow = argbSrc.DangerousGetRowSpan(y)[..xSize];
            Span<uint> dstRow = argbDst.DangerousGetRowSpan(y)[..xSize];
            if (y == 0 || y == ySize - 1)
            {
                srcRow.CopyTo(dstRow);
            }
            else
            {
                // The rows are copies, so the destination can be the source row. The next source row is read before this row is written.
                argbSrc.DangerousGetRowSpan(y + 1)[..xSize].CopyTo(nextRow);
                dstRow[0] = srcRow[0];
                dstRow[xSize - 1] = srcRow[xSize - 1];
                NearLosslessRow(prevRow, currRow, nextRow, dstRow, operation);
            }

            Span<uint> temp = prevRow;
            prevRow = currRow;
            currRow = nextRow;
            nextRow = temp;
        }
    }

    /// <summary>
    /// Applies the near lossless operator to each pixel of a row except the first and the last.
    /// </summary>
    /// <remarks>
    /// The same column flows through descending vector widths, so a row that is not a multiple of the widest register keeps a
    /// vectorized tail. Each pixel depends only on the source rows, so the width that processes a pixel does not change the result.
    /// A block reads the left and right neighbors at -1 and +1, so the last block reads at most the last pixel of the row.
    /// </remarks>
    /// <param name="prevRow">The row above.</param>
    /// <param name="currRow">The row of the pixels.</param>
    /// <param name="nextRow">The row below.</param>
    /// <param name="dstRow">Receives the processed pixels. It is not one of the source rows.</param>
    /// <param name="operation">The near lossless operator for the number of removed bits.</param>
    private static void NearLosslessRow(
        ReadOnlySpan<uint> prevRow,
        ReadOnlySpan<uint> currRow,
        ReadOnlySpan<uint> nextRow,
        Span<uint> dstRow,
        NearLosslessOperator operation)
    {
        ref uint up = ref MemoryMarshal.GetReference(prevRow);
        ref uint current = ref MemoryMarshal.GetReference(currRow);
        ref uint down = ref MemoryMarshal.GetReference(nextRow);
        ref uint dst = ref MemoryMarshal.GetReference(dstRow);
        nuint end = (uint)(currRow.Length - 1);
        nuint x = 1;

        if (Vector512.IsHardwareAccelerated)
        {
            for (; x + (uint)Vector512<uint>.Count <= end; x += (uint)Vector512<uint>.Count)
            {
                operation.Apply(
                    Vector512.LoadUnsafe(ref current, x),
                    Vector512.LoadUnsafe(ref current, x - 1),
                    Vector512.LoadUnsafe(ref current, x + 1),
                    Vector512.LoadUnsafe(ref up, x),
                    Vector512.LoadUnsafe(ref down, x)).StoreUnsafe(ref dst, x);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            for (; x + (uint)Vector256<uint>.Count <= end; x += (uint)Vector256<uint>.Count)
            {
                operation.Apply(
                    Vector256.LoadUnsafe(ref current, x),
                    Vector256.LoadUnsafe(ref current, x - 1),
                    Vector256.LoadUnsafe(ref current, x + 1),
                    Vector256.LoadUnsafe(ref up, x),
                    Vector256.LoadUnsafe(ref down, x)).StoreUnsafe(ref dst, x);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; x + (uint)Vector128<uint>.Count <= end; x += (uint)Vector128<uint>.Count)
            {
                operation.Apply(
                    Vector128.LoadUnsafe(ref current, x),
                    Vector128.LoadUnsafe(ref current, x - 1),
                    Vector128.LoadUnsafe(ref current, x + 1),
                    Vector128.LoadUnsafe(ref up, x),
                    Vector128.LoadUnsafe(ref down, x)).StoreUnsafe(ref dst, x);
            }
        }

        for (; x < end; x++)
        {
            Unsafe.Add(ref dst, x) = operation.Apply(
                Unsafe.Add(ref current, x),
                Unsafe.Add(ref current, x - 1),
                Unsafe.Add(ref current, x + 1),
                Unsafe.Add(ref up, x),
                Unsafe.Add(ref down, x));
        }
    }

    /// <summary>
    /// Rounds each channel of a pixel to the closest multiple of 2^bits.
    /// </summary>
    /// <param name="a">The ARGB pixel.</param>
    /// <param name="bits">The number of low bits to remove.</param>
    /// <returns>The rounded pixel.</returns>
    private static uint ClosestDiscretizedArgb(uint a, int bits) =>
        (FindClosestDiscretized(a >> 24, bits) << 24) |
        (FindClosestDiscretized((a >> 16) & 0xff, bits) << 16) |
        (FindClosestDiscretized((a >> 8) & 0xff, bits) << 8) |
        FindClosestDiscretized(a & 0xff, bits);

    /// <summary>
    /// Rounds a channel value to the closest multiple of 2^bits. A tie rounds to the multiple with an even quotient.
    /// A result above 255 is clamped to 255.
    /// </summary>
    /// <param name="a">The channel value.</param>
    /// <param name="bits">The number of low bits to remove.</param>
    /// <returns>The rounded value.</returns>
    private static uint FindClosestDiscretized(uint a, int bits)
    {
        uint mask = (1u << bits) - 1;
        uint biased = a + (mask >> 1) + ((a >> bits) & 1);
        if (biased > 0xff)
        {
            return 0xff;
        }

        return biased & ~mask;
    }

    /// <summary>
    /// Checks that each channel of two pixels differs by less than the limit.
    /// </summary>
    /// <param name="a">The first pixel.</param>
    /// <param name="b">The second pixel.</param>
    /// <param name="limit">The exclusive limit of the channel difference.</param>
    /// <returns><see langword="true"/> if all channel differences are less than the limit; otherwise, <see langword="false"/>.</returns>
    private static bool IsNear(uint a, uint b, int limit)
    {
        for (int k = 0; k < 4; ++k)
        {
            int delta = (int)((a >> (k * 8)) & 0xff) - (int)((b >> (k * 8)) & 0xff);
            if (delta >= limit || delta <= -limit)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Keeps a pixel that is near each of its left, right, top and bottom neighbors. Rounds each channel of the other pixels to the
    /// closest multiple of 2^bits.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each 32-bit lane of the vector forms holds one ARGB pixel. A pixel is near a neighbor when each channel differs by less than
    /// 2^bits. The byte lanes give the absolute difference of each channel as max - min. The largest difference to the 4 neighbors
    /// is less than 2^bits exactly when it has no bit at or above bit <c>bits</c>, so a pixel is smooth when its four maxima, masked
    /// with the high bits of each byte, are zero.
    /// </para>
    /// <para>
    /// The rounding works in 16-bit lanes, so the biased value can exceed 255 without a carry into the next channel. The even
    /// bytes (blue and red) and the odd bytes (green and alpha) of each pixel go to the low byte of a 16-bit lane. The vector forms
    /// then do the scalar steps: add the bias, select 255 for a sum above 255, else clear the low bits. The odd bytes go back with a
    /// 32-bit shift by 8. The vector forms thus give the same pixel as the scalar form.
    /// </para>
    /// </remarks>
    private readonly struct NearLosslessOperator
    {
        /// <summary>
        /// The number of low bits to remove.
        /// </summary>
        private readonly int bits;

        /// <summary>
        /// The exclusive limit of the channel difference: 2^bits.
        /// </summary>
        private readonly int limit;

        /// <summary>
        /// The bits of each byte that are at or above bit <see cref="bits"/>, in all four bytes.
        /// </summary>
        private readonly uint highBits;

        /// <summary>
        /// The rounding bias of a channel value: (2^bits - 1) / 2.
        /// </summary>
        private readonly ushort bias;

        /// <summary>
        /// The mask that clears the low <see cref="bits"/> bits of a 16-bit lane.
        /// </summary>
        private readonly ushort roundMask;

        /// <summary>
        /// Initializes a new instance of the <see cref="NearLosslessOperator"/> struct.
        /// </summary>
        /// <param name="bits">The number of low bits to remove, from 1 to 7.</param>
        public NearLosslessOperator(int bits)
        {
            int mask = (1 << bits) - 1;
            this.bits = bits;
            this.limit = 1 << bits;
            this.highBits = 0x01010101u * (uint)(~mask & 0xff);
            this.bias = (ushort)(mask >> 1);
            this.roundMask = (ushort)~mask;
        }

        /// <summary>
        /// Processes one pixel.
        /// </summary>
        /// <param name="current">The pixel.</param>
        /// <param name="left">The pixel to the left.</param>
        /// <param name="right">The pixel to the right.</param>
        /// <param name="up">The pixel above.</param>
        /// <param name="down">The pixel below.</param>
        /// <returns>The processed pixel.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Apply(uint current, uint left, uint right, uint up, uint down)
        {
            // Check that all pixels in 4-connected neighborhood are smooth.
            bool isSmooth = IsNear(current, left, this.limit) && IsNear(current, right, this.limit) &&
                IsNear(current, up, this.limit) && IsNear(current, down, this.limit);

            return isSmooth ? current : ClosestDiscretizedArgb(current, this.bits);
        }

        /// <summary>
        /// Processes four pixels.
        /// </summary>
        /// <param name="current">The pixels.</param>
        /// <param name="left">The pixels to the left.</param>
        /// <param name="right">The pixels to the right.</param>
        /// <param name="up">The pixels above.</param>
        /// <param name="down">The pixels below.</param>
        /// <returns>The processed pixels.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector128<uint> Apply(Vector128<uint> current, Vector128<uint> left, Vector128<uint> right, Vector128<uint> up, Vector128<uint> down)
        {
            Vector128<byte> c = current.AsByte();
            Vector128<byte> diffLeft = Vector128.Max(c, left.AsByte()) - Vector128.Min(c, left.AsByte());
            Vector128<byte> diffRight = Vector128.Max(c, right.AsByte()) - Vector128.Min(c, right.AsByte());
            Vector128<byte> diffUp = Vector128.Max(c, up.AsByte()) - Vector128.Min(c, up.AsByte());
            Vector128<byte> diffDown = Vector128.Max(c, down.AsByte()) - Vector128.Min(c, down.AsByte());
            Vector128<byte> maxDiff = Vector128.Max(Vector128.Max(diffLeft, diffRight), Vector128.Max(diffUp, diffDown));
            Vector128<uint> isSmooth = Vector128.Equals(maxDiff.AsUInt32() & Vector128.Create(this.highBits), Vector128<uint>.Zero);

            Vector128<ushort> even = (current & Vector128.Create(0x00ff00ffu)).AsUInt16();
            Vector128<ushort> odd = ((current >>> 8) & Vector128.Create(0x00ff00ffu)).AsUInt16();
            Vector128<uint> rounded = this.Round(even).AsUInt32() | (this.Round(odd).AsUInt32() << 8);
            return Vector128.ConditionalSelect(isSmooth, current, rounded);
        }

        /// <summary>
        /// Processes eight pixels.
        /// </summary>
        /// <param name="current">The pixels.</param>
        /// <param name="left">The pixels to the left.</param>
        /// <param name="right">The pixels to the right.</param>
        /// <param name="up">The pixels above.</param>
        /// <param name="down">The pixels below.</param>
        /// <returns>The processed pixels.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector256<uint> Apply(Vector256<uint> current, Vector256<uint> left, Vector256<uint> right, Vector256<uint> up, Vector256<uint> down)
        {
            // The same lane layout as the 128-bit form.
            Vector256<byte> c = current.AsByte();
            Vector256<byte> diffLeft = Vector256.Max(c, left.AsByte()) - Vector256.Min(c, left.AsByte());
            Vector256<byte> diffRight = Vector256.Max(c, right.AsByte()) - Vector256.Min(c, right.AsByte());
            Vector256<byte> diffUp = Vector256.Max(c, up.AsByte()) - Vector256.Min(c, up.AsByte());
            Vector256<byte> diffDown = Vector256.Max(c, down.AsByte()) - Vector256.Min(c, down.AsByte());
            Vector256<byte> maxDiff = Vector256.Max(Vector256.Max(diffLeft, diffRight), Vector256.Max(diffUp, diffDown));
            Vector256<uint> isSmooth = Vector256.Equals(maxDiff.AsUInt32() & Vector256.Create(this.highBits), Vector256<uint>.Zero);

            Vector256<ushort> even = (current & Vector256.Create(0x00ff00ffu)).AsUInt16();
            Vector256<ushort> odd = ((current >>> 8) & Vector256.Create(0x00ff00ffu)).AsUInt16();
            Vector256<uint> rounded = this.Round(even).AsUInt32() | (this.Round(odd).AsUInt32() << 8);
            return Vector256.ConditionalSelect(isSmooth, current, rounded);
        }

        /// <summary>
        /// Processes sixteen pixels.
        /// </summary>
        /// <param name="current">The pixels.</param>
        /// <param name="left">The pixels to the left.</param>
        /// <param name="right">The pixels to the right.</param>
        /// <param name="up">The pixels above.</param>
        /// <param name="down">The pixels below.</param>
        /// <returns>The processed pixels.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector512<uint> Apply(Vector512<uint> current, Vector512<uint> left, Vector512<uint> right, Vector512<uint> up, Vector512<uint> down)
        {
            // The same lane layout as the 128-bit form.
            Vector512<byte> c = current.AsByte();
            Vector512<byte> diffLeft = Vector512.Max(c, left.AsByte()) - Vector512.Min(c, left.AsByte());
            Vector512<byte> diffRight = Vector512.Max(c, right.AsByte()) - Vector512.Min(c, right.AsByte());
            Vector512<byte> diffUp = Vector512.Max(c, up.AsByte()) - Vector512.Min(c, up.AsByte());
            Vector512<byte> diffDown = Vector512.Max(c, down.AsByte()) - Vector512.Min(c, down.AsByte());
            Vector512<byte> maxDiff = Vector512.Max(Vector512.Max(diffLeft, diffRight), Vector512.Max(diffUp, diffDown));
            Vector512<uint> isSmooth = Vector512.Equals(maxDiff.AsUInt32() & Vector512.Create(this.highBits), Vector512<uint>.Zero);

            Vector512<ushort> even = (current & Vector512.Create(0x00ff00ffu)).AsUInt16();
            Vector512<ushort> odd = ((current >>> 8) & Vector512.Create(0x00ff00ffu)).AsUInt16();
            Vector512<uint> rounded = this.Round(even).AsUInt32() | (this.Round(odd).AsUInt32() << 8);
            return Vector512.ConditionalSelect(isSmooth, current, rounded);
        }

        /// <summary>
        /// Rounds the channel value in each 16-bit lane, as <see cref="FindClosestDiscretized(uint, int)"/> does.
        /// </summary>
        /// <param name="values">The channel values, from 0 to 255.</param>
        /// <returns>The rounded values, from 0 to 255.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private Vector128<ushort> Round(Vector128<ushort> values)
        {
            Vector128<ushort> biased = values + Vector128.Create(this.bias) + ((values >>> this.bits) & Vector128<ushort>.One);
            Vector128<ushort> isAbove = Vector128.GreaterThan(biased, Vector128.Create((ushort)0xff));
            return Vector128.ConditionalSelect(isAbove, Vector128.Create((ushort)0xff), biased & Vector128.Create(this.roundMask));
        }

        /// <summary>
        /// Rounds the channel value in each 16-bit lane, as <see cref="FindClosestDiscretized(uint, int)"/> does.
        /// </summary>
        /// <param name="values">The channel values, from 0 to 255.</param>
        /// <returns>The rounded values, from 0 to 255.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private Vector256<ushort> Round(Vector256<ushort> values)
        {
            Vector256<ushort> biased = values + Vector256.Create(this.bias) + ((values >>> this.bits) & Vector256<ushort>.One);
            Vector256<ushort> isAbove = Vector256.GreaterThan(biased, Vector256.Create((ushort)0xff));
            return Vector256.ConditionalSelect(isAbove, Vector256.Create((ushort)0xff), biased & Vector256.Create(this.roundMask));
        }

        /// <summary>
        /// Rounds the channel value in each 16-bit lane, as <see cref="FindClosestDiscretized(uint, int)"/> does.
        /// </summary>
        /// <param name="values">The channel values, from 0 to 255.</param>
        /// <returns>The rounded values, from 0 to 255.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private Vector512<ushort> Round(Vector512<ushort> values)
        {
            Vector512<ushort> biased = values + Vector512.Create(this.bias) + ((values >>> this.bits) & Vector512<ushort>.One);
            Vector512<ushort> isAbove = Vector512.GreaterThan(biased, Vector512.Create((ushort)0xff));
            return Vector512.ConditionalSelect(isAbove, Vector512.Create((ushort)0xff), biased & Vector512.Create(this.roundMask));
        }
    }
}
