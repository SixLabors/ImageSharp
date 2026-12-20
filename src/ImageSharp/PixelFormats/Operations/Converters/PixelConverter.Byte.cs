// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers.Shuffle;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Converters;

/// <content>
/// Writes groups of four bytes in the destination component order.
/// </content>
internal static partial class PixelConverter
{
    /// <summary>
    /// Writes one to four bytes per pixel in storage order.
    /// </summary>
    /// <typeparam name="TInput">The source pixel or group of four components.</typeparam>
    /// <typeparam name="TSource">The operation that reads four components per pixel.</typeparam>
    public static class ByteWriter<TInput, TSource>
        where TInput : unmanaged
        where TSource : struct, IComponentSource<TInput, byte>
    {
        /// <summary>
        /// Writes the stored components in the destination order.
        /// </summary>
        /// <typeparam name="TShuffle">The source indices in destination order.</typeparam>
        /// <typeparam name="TDestination">The destination pixel or four packed bytes.</typeparam>
        /// <param name="source">The source pixels.</param>
        /// <param name="destination">The destination row with one element per source pixel.</param>
        public static void Store<TShuffle, TDestination>(ReadOnlySpan<TInput> source, Span<TDestination> destination)
            where TShuffle : struct, IComponentShuffle<byte, uint>
            where TDestination : unmanaged
        {
            // Each register holds one pixel per 32-bit lane. The shuffle places the required bytes first.
            // The store keeps only those bytes. The offset x counts pixels, so x * stride is the byte offset.
            nuint stride = (uint)Unsafe.SizeOf<TDestination>();
            ref TInput sourceBase = ref MemoryMarshal.GetReference(source);
            ref TDestination output = ref MemoryMarshal.GetReference(destination);
            ref byte destinationBase = ref Unsafe.As<TDestination, byte>(ref output);
            nuint length = (uint)source.Length;
            nuint x = 0;

            if (Vector512.IsHardwareAccelerated)
            {
                for (; x + 64 <= length; x += 64)
                {
                    TSource.Invoke(
                        ref sourceBase,
                        x,
                        out Vector512<byte> pixels0,
                        out Vector512<byte> pixels1,
                        out Vector512<byte> pixels2,
                        out Vector512<byte> pixels3);

                    pixels0 = TShuffle.Invoke(pixels0);
                    pixels1 = TShuffle.Invoke(pixels1);
                    pixels2 = TShuffle.Invoke(pixels2);
                    pixels3 = TShuffle.Invoke(pixels3);

                    ref byte destinationRow = ref Unsafe.Add(ref destinationBase, x * stride);
                    if (stride <= 2)
                    {
                        // Keep the low two bytes in each lane. Narrow again for a single byte.
                        Vector512<ushort> first = Vector512.Narrow(pixels0.AsUInt32(), pixels1.AsUInt32());
                        Vector512<ushort> second = Vector512.Narrow(pixels2.AsUInt32(), pixels3.AsUInt32());
                        if (stride == 1)
                        {
                            Vector512.Narrow(first, second).StoreUnsafe(ref destinationRow);
                        }
                        else
                        {
                            first.AsByte().StoreUnsafe(ref destinationRow);
                            second.AsByte().StoreUnsafe(ref destinationRow, 64);
                        }
                    }
                    else if (stride == 3)
                    {
                        // Join the triplets across register boundaries without a partial store.
                        SimdUtils.Slice3(
                            pixels0,
                            pixels1,
                            pixels2,
                            pixels3,
                            ref destinationRow);
                    }
                    else
                    {
                        pixels0.StoreUnsafe(ref destinationRow);
                        pixels1.StoreUnsafe(ref destinationRow, 64);
                        pixels2.StoreUnsafe(ref destinationRow, 128);
                        pixels3.StoreUnsafe(ref destinationRow, 192);
                    }
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                for (; x + 32 <= length; x += 32)
                {
                    TSource.Invoke(
                        ref sourceBase,
                        x,
                        out Vector256<byte> pixels0,
                        out Vector256<byte> pixels1,
                        out Vector256<byte> pixels2,
                        out Vector256<byte> pixels3);

                    pixels0 = TShuffle.Invoke(pixels0);
                    pixels1 = TShuffle.Invoke(pixels1);
                    pixels2 = TShuffle.Invoke(pixels2);
                    pixels3 = TShuffle.Invoke(pixels3);

                    ref byte destinationRow = ref Unsafe.Add(ref destinationBase, x * stride);
                    if (stride <= 2)
                    {
                        // Keep the low two bytes in each lane. Narrow again for a single byte.
                        Vector256<ushort> first = Vector256.Narrow(pixels0.AsUInt32(), pixels1.AsUInt32());
                        Vector256<ushort> second = Vector256.Narrow(pixels2.AsUInt32(), pixels3.AsUInt32());
                        if (stride == 1)
                        {
                            Vector256.Narrow(first, second).StoreUnsafe(ref destinationRow);
                        }
                        else
                        {
                            first.AsByte().StoreUnsafe(ref destinationRow);
                            second.AsByte().StoreUnsafe(ref destinationRow, 32);
                        }
                    }
                    else if (stride == 3)
                    {
                        // Join the triplets across register boundaries without a partial store.
                        SimdUtils.Slice3(
                            pixels0,
                            pixels1,
                            pixels2,
                            pixels3,
                            ref destinationRow);
                    }
                    else
                    {
                        pixels0.StoreUnsafe(ref destinationRow);
                        pixels1.StoreUnsafe(ref destinationRow, 32);
                        pixels2.StoreUnsafe(ref destinationRow, 64);
                        pixels3.StoreUnsafe(ref destinationRow, 96);
                    }
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                for (; x + 16 <= length; x += 16)
                {
                    TSource.Invoke(
                        ref sourceBase,
                        x,
                        out Vector128<byte> pixels0,
                        out Vector128<byte> pixels1,
                        out Vector128<byte> pixels2,
                        out Vector128<byte> pixels3);

                    pixels0 = TShuffle.Invoke(pixels0);
                    pixels1 = TShuffle.Invoke(pixels1);
                    pixels2 = TShuffle.Invoke(pixels2);
                    pixels3 = TShuffle.Invoke(pixels3);

                    ref byte destinationRow = ref Unsafe.Add(ref destinationBase, x * stride);
                    if (stride <= 2)
                    {
                        // Keep the low two bytes in each lane. Narrow again for a single byte.
                        Vector128<ushort> first = Vector128.Narrow(pixels0.AsUInt32(), pixels1.AsUInt32());
                        Vector128<ushort> second = Vector128.Narrow(pixels2.AsUInt32(), pixels3.AsUInt32());
                        if (stride == 1)
                        {
                            Vector128.Narrow(first, second).StoreUnsafe(ref destinationRow);
                        }
                        else
                        {
                            first.AsByte().StoreUnsafe(ref destinationRow);
                            second.AsByte().StoreUnsafe(ref destinationRow, 16);
                        }
                    }
                    else if (stride == 3)
                    {
                        // Join the triplets across register boundaries without a partial store.
                        SimdUtils.Slice3(
                            pixels0,
                            pixels1,
                            pixels2,
                            pixels3,
                            ref destinationRow);
                    }
                    else
                    {
                        pixels0.StoreUnsafe(ref destinationRow);
                        pixels1.StoreUnsafe(ref destinationRow, 16);
                        pixels2.StoreUnsafe(ref destinationRow, 32);
                        pixels3.StoreUnsafe(ref destinationRow, 48);
                    }
                }
            }

            // The scalar shuffle puts the stored bytes first, just as the vector shuffle does.
            for (; x < length; x++)
            {
                uint pixel = TShuffle.Invoke((uint)TSource.Invoke(Unsafe.Add(ref sourceBase, x)));
                Unsafe.Add(ref output, x) = PixelOperations.StorePackedComponents<TDestination>(pixel);
            }
        }
    }
}
