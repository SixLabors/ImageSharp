// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp;

/// <content>
/// Extracts one byte of each packed 32-bit value.
/// </content>
internal static partial class SimdUtils
{
    /// <summary>
    /// Stores byte <paramref name="byteIndex"/> of each 32-bit value. Byte 0 is the least significant byte.
    /// </summary>
    /// <remarks>
    /// Each vector step loads four vectors of 32-bit values, shifts the selected byte down to bit 0, and narrows twice: 32-bit to 16-bit lanes and
    /// 16-bit to byte lanes. Each narrow keeps the low half of each lane, in lane order, so the bytes keep the order of the values. The widths run from
    /// the widest down, from the same offset, and the scalar form does the remainder.
    /// </remarks>
    /// <param name="source">The values.</param>
    /// <param name="destination">The destination. It has at least the length of <paramref name="source"/>.</param>
    /// <param name="byteIndex">The byte to extract, from 0 to 3.</param>
    public static void ExtractBytes(ReadOnlySpan<uint> source, Span<byte> destination, int byteIndex)
    {
        DebugGuard.MustBeGreaterThanOrEqualTo(destination.Length, source.Length, nameof(destination));
        DebugGuard.MustBeBetweenOrEqualTo(byteIndex, 0, 3, nameof(byteIndex));

        ref uint sourceRef = ref MemoryMarshal.GetReference(source);
        ref byte destinationRef = ref MemoryMarshal.GetReference(destination);
        nuint length = (uint)source.Length;
        int shift = 8 * byteIndex;
        nuint i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            // One step fills one byte vector, so it reads four vectors of values. Vector k holds the values from k * quarter.
            nuint step = (uint)Vector512<byte>.Count;
            nuint quarter = (uint)Vector512<uint>.Count;
            for (; i + step <= length; i += step)
            {
                // The shift moves the selected byte to bits 0 to 7 of each 32-bit lane.
                Vector512<uint> v0 = Vector512.LoadUnsafe(ref sourceRef, i) >>> shift;
                Vector512<uint> v1 = Vector512.LoadUnsafe(ref sourceRef, i + quarter) >>> shift;
                Vector512<uint> v2 = Vector512.LoadUnsafe(ref sourceRef, i + (2 * quarter)) >>> shift;
                Vector512<uint> v3 = Vector512.LoadUnsafe(ref sourceRef, i + (3 * quarter)) >>> shift;

                // A narrow keeps the low half of each lane, the lanes of its first argument first. Thus the 16-bit lanes of low hold the values
                // of v0 then v1, and those of high the values of v2 then v3. The second narrow keeps the low byte of each 16-bit lane, which is
                // the selected byte, so the bytes are in value order.
                Vector512<ushort> low = Vector512.Narrow(v0, v1);
                Vector512<ushort> high = Vector512.Narrow(v2, v3);
                Vector512.Narrow(low, high).StoreUnsafe(ref destinationRef, i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            // One step fills one byte vector, so it reads four vectors of values. Vector k holds the values from k * quarter.
            nuint step = (uint)Vector256<byte>.Count;
            nuint quarter = (uint)Vector256<uint>.Count;
            for (; i + step <= length; i += step)
            {
                // The shift moves the selected byte to bits 0 to 7 of each 32-bit lane.
                Vector256<uint> v0 = Vector256.LoadUnsafe(ref sourceRef, i) >>> shift;
                Vector256<uint> v1 = Vector256.LoadUnsafe(ref sourceRef, i + quarter) >>> shift;
                Vector256<uint> v2 = Vector256.LoadUnsafe(ref sourceRef, i + (2 * quarter)) >>> shift;
                Vector256<uint> v3 = Vector256.LoadUnsafe(ref sourceRef, i + (3 * quarter)) >>> shift;

                // A narrow keeps the low half of each lane, the lanes of its first argument first. Thus the 16-bit lanes of low hold the values
                // of v0 then v1, and those of high the values of v2 then v3. The second narrow keeps the low byte of each 16-bit lane, which is
                // the selected byte, so the bytes are in value order.
                Vector256<ushort> low = Vector256.Narrow(v0, v1);
                Vector256<ushort> high = Vector256.Narrow(v2, v3);
                Vector256.Narrow(low, high).StoreUnsafe(ref destinationRef, i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            // One step fills one byte vector, so it reads four vectors of values. Vector k holds the values from k * quarter.
            nuint step = (uint)Vector128<byte>.Count;
            nuint quarter = (uint)Vector128<uint>.Count;
            for (; i + step <= length; i += step)
            {
                // The shift moves the selected byte to bits 0 to 7 of each 32-bit lane.
                Vector128<uint> v0 = Vector128.LoadUnsafe(ref sourceRef, i) >>> shift;
                Vector128<uint> v1 = Vector128.LoadUnsafe(ref sourceRef, i + quarter) >>> shift;
                Vector128<uint> v2 = Vector128.LoadUnsafe(ref sourceRef, i + (2 * quarter)) >>> shift;
                Vector128<uint> v3 = Vector128.LoadUnsafe(ref sourceRef, i + (3 * quarter)) >>> shift;

                // A narrow keeps the low half of each lane, the lanes of its first argument first. Thus the 16-bit lanes of low hold the values
                // of v0 then v1, and those of high the values of v2 then v3. The second narrow keeps the low byte of each 16-bit lane, which is
                // the selected byte, so the bytes are in value order.
                Vector128<ushort> low = Vector128.Narrow(v0, v1);
                Vector128<ushort> high = Vector128.Narrow(v2, v3);
                Vector128.Narrow(low, high).StoreUnsafe(ref destinationRef, i);
            }
        }

        for (; i < length; i++)
        {
            Unsafe.Add(ref destinationRef, i) = (byte)(Unsafe.Add(ref sourceRef, i) >> shift);
        }
    }
}
