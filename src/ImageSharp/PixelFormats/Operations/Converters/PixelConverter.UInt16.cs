// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers.Shuffle;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Converters;

/// <content>
/// Reads and writes groups of four words in the destination component order.
/// </content>
internal static partial class PixelConverter
{
    /// <summary>
    /// Reads consecutive words in storage order. The destination shuffle includes the source order.
    /// </summary>
    /// <typeparam name="TPixel">The format that supplies the padding for a short pixel.</typeparam>
    /// <typeparam name="TInput">The source pixel or four words from the conversion buffer.</typeparam>
    /// <typeparam name="TOutput">The byte or word consumed by the destination shuffle.</typeparam>
    public readonly struct UInt16Reader<TPixel, TInput, TOutput> : IComponentSource<TInput, TOutput>
        where TPixel : unmanaged, IPixel<TPixel>
        where TInput : unmanaged
        where TOutput : unmanaged
    {
        /// <summary>
        /// Gets the opaque fourth word for a source without alpha. A reorder drops the padding.
        /// </summary>
        private static ulong Padding { get; } = Unsafe.SizeOf<TInput>() < sizeof(ulong) &&
            PixelOperations<TPixel>.PixelInfo.AlphaRepresentation == PixelAlphaRepresentation.None
                ? (ulong)ushort.MaxValue << 48
                : 0UL;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ulong Invoke(TInput source)
        {
            if (Unsafe.SizeOf<TOutput>() == sizeof(byte))
            {
                // Read only the declared words. The last slot supplies opaque alpha if the pixel omits it.
                // Scale the four word lanes together. Apply the same padding as the bulk reader
                // before narrowing so the destination shuffle sees four complete byte slots.
                if (Vector128.IsHardwareAccelerated && Unsafe.SizeOf<TInput>() > sizeof(uint))
                {
                    ulong packed = PixelOperations.LoadPackedComponents(source) | Padding;
                    Vector128<ushort> words = ScaleUnorm16(Vector128.CreateScalar(packed).AsUInt16());
                    return Vector128.Narrow(words, Vector128<ushort>.Zero).AsUInt32().ToScalar();
                }

                ref ushort first = ref Unsafe.As<TInput, ushort>(ref source);
                uint x = ColorNumerics.From16BitTo8Bit(first);
                uint y = Unsafe.SizeOf<TInput>() > sizeof(ushort) ? ColorNumerics.From16BitTo8Bit(Unsafe.Add(ref first, 1)) : 0U;
                uint z = Unsafe.SizeOf<TInput>() > sizeof(uint) ? ColorNumerics.From16BitTo8Bit(Unsafe.Add(ref first, 2)) : 0U;
                uint w = Unsafe.SizeOf<TInput>() == sizeof(ulong) ? ColorNumerics.From16BitTo8Bit(Unsafe.Add(ref first, 3)) : (uint)(Padding >> 56);
                return x | (y << 8) | (z << 16) | (w << 24);
            }

            return PixelOperations.LoadPackedComponents(source) | Padding;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref TInput row,
            nuint x,
            out Vector512<TOutput> pixels0,
            out Vector512<TOutput> pixels1,
            out Vector512<TOutput> pixels2,
            out Vector512<TOutput> pixels3)
        {
            ref ushort source = ref Unsafe.As<TInput, ushort>(ref row);
            nuint start = x * (uint)(Unsafe.SizeOf<TInput>() / sizeof(ushort));
            nuint step = (uint)Vector512<TOutput>.Count;
            LoadComponents(ref source, start, out Vector512<TOutput> first);
            Vector512<TOutput> second;
            if (Unsafe.SizeOf<TInput>() == sizeof(ushort))
            {
                // One register holds all the samples. Insert a zero after each sample to form pairs.
                second = Unsafe.SizeOf<TOutput>() == sizeof(byte)
                    ? Vector512.WidenUpper(first.AsByte()).As<ushort, TOutput>()
                    : Vector512.WidenUpper(first.AsUInt16()).As<uint, TOutput>();
                first = Unsafe.SizeOf<TOutput>() == sizeof(byte)
                    ? Vector512.WidenLower(first.AsByte()).As<ushort, TOutput>()
                    : Vector512.WidenLower(first.AsUInt16()).As<uint, TOutput>();
            }
            else
            {
                LoadComponents(ref source, start + step, out second);
            }

            // Only triplets and full pixels need a third register.
            Vector512<byte> padded0;
            Vector512<byte> padded1;
            Vector512<byte> padded2;
            Vector512<byte> padded3;
            if (Unsafe.SizeOf<TInput>() <= 2 * sizeof(ushort))
            {
                SimdUtils.Pad2(first, out padded0, out padded1);
                SimdUtils.Pad2(second, out padded2, out padded3);
            }
            else
            {
                LoadComponents(ref source, start + (2 * step), out Vector512<TOutput> third);
                if (Unsafe.SizeOf<TInput>() == 4 * sizeof(ushort))
                {
                    pixels0 = first;
                    pixels1 = second;
                    pixels2 = third;
                    LoadComponents(ref source, start + (3 * step), out pixels3);
                    return;
                }

                Vector512<byte> indices = Vector512.Create(SimdUtils.GetPad3Mask<TOutput>());
                SimdUtils.Pad3(first, second, third, indices, out padded0, out padded1, out padded2, out padded3);
            }

            // The fourth slot supplies opacity only when the source has no alpha.
            Vector512<byte> opaque = Unsafe.SizeOf<TOutput>() == sizeof(byte)
                ? Vector512.Create(Padding == 0 ? 0U : 0xFF000000U).AsByte()
                : Vector512.Create(Padding).AsByte();

            pixels0 = (padded0 | opaque).As<byte, TOutput>();
            pixels1 = (padded1 | opaque).As<byte, TOutput>();
            pixels2 = (padded2 | opaque).As<byte, TOutput>();
            pixels3 = (padded3 | opaque).As<byte, TOutput>();
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref TInput row,
            nuint x,
            out Vector256<TOutput> pixels0,
            out Vector256<TOutput> pixels1,
            out Vector256<TOutput> pixels2,
            out Vector256<TOutput> pixels3)
        {
            ref ushort source = ref Unsafe.As<TInput, ushort>(ref row);
            nuint start = x * (uint)(Unsafe.SizeOf<TInput>() / sizeof(ushort));
            nuint step = (uint)Vector256<TOutput>.Count;
            LoadComponents(ref source, start, out Vector256<TOutput> first);
            Vector256<TOutput> second;
            if (Unsafe.SizeOf<TInput>() == sizeof(ushort))
            {
                // One register holds all the samples. Insert a zero after each sample to form pairs.
                second = Unsafe.SizeOf<TOutput>() == sizeof(byte)
                    ? Vector256.WidenUpper(first.AsByte()).As<ushort, TOutput>()
                    : Vector256.WidenUpper(first.AsUInt16()).As<uint, TOutput>();
                first = Unsafe.SizeOf<TOutput>() == sizeof(byte)
                    ? Vector256.WidenLower(first.AsByte()).As<ushort, TOutput>()
                    : Vector256.WidenLower(first.AsUInt16()).As<uint, TOutput>();
            }
            else
            {
                LoadComponents(ref source, start + step, out second);
            }

            // Only triplets and full pixels need a third register.
            Vector256<byte> padded0;
            Vector256<byte> padded1;
            Vector256<byte> padded2;
            Vector256<byte> padded3;
            if (Unsafe.SizeOf<TInput>() <= 2 * sizeof(ushort))
            {
                SimdUtils.Pad2(first, out padded0, out padded1);
                SimdUtils.Pad2(second, out padded2, out padded3);
            }
            else
            {
                LoadComponents(ref source, start + (2 * step), out Vector256<TOutput> third);
                if (Unsafe.SizeOf<TInput>() == 4 * sizeof(ushort))
                {
                    pixels0 = first;
                    pixels1 = second;
                    pixels2 = third;
                    LoadComponents(ref source, start + (3 * step), out pixels3);
                    return;
                }

                Vector256<byte> indices = Vector256.Create(SimdUtils.GetPad3Mask<TOutput>());
                SimdUtils.Pad3(first, second, third, indices, out padded0, out padded1, out padded2, out padded3);
            }

            // The fourth slot supplies opacity only when the source has no alpha.
            Vector256<byte> opaque = Unsafe.SizeOf<TOutput>() == sizeof(byte)
                ? Vector256.Create(Padding == 0 ? 0U : 0xFF000000U).AsByte()
                : Vector256.Create(Padding).AsByte();

            pixels0 = (padded0 | opaque).As<byte, TOutput>();
            pixels1 = (padded1 | opaque).As<byte, TOutput>();
            pixels2 = (padded2 | opaque).As<byte, TOutput>();
            pixels3 = (padded3 | opaque).As<byte, TOutput>();
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref TInput row,
            nuint x,
            out Vector128<TOutput> pixels0,
            out Vector128<TOutput> pixels1,
            out Vector128<TOutput> pixels2,
            out Vector128<TOutput> pixels3)
        {
            ref ushort source = ref Unsafe.As<TInput, ushort>(ref row);
            nuint start = x * (uint)(Unsafe.SizeOf<TInput>() / sizeof(ushort));
            nuint step = (uint)Vector128<TOutput>.Count;
            LoadComponents(ref source, start, out Vector128<TOutput> first);
            Vector128<TOutput> second;
            if (Unsafe.SizeOf<TInput>() == sizeof(ushort))
            {
                // One register holds all the samples. Insert a zero after each sample to form pairs.
                second = Unsafe.SizeOf<TOutput>() == sizeof(byte)
                    ? Vector128.WidenUpper(first.AsByte()).As<ushort, TOutput>()
                    : Vector128.WidenUpper(first.AsUInt16()).As<uint, TOutput>();
                first = Unsafe.SizeOf<TOutput>() == sizeof(byte)
                    ? Vector128.WidenLower(first.AsByte()).As<ushort, TOutput>()
                    : Vector128.WidenLower(first.AsUInt16()).As<uint, TOutput>();
            }
            else
            {
                LoadComponents(ref source, start + step, out second);
            }

            // Only triplets and full pixels need a third register.
            Vector128<byte> padded0;
            Vector128<byte> padded1;
            Vector128<byte> padded2;
            Vector128<byte> padded3;
            if (Unsafe.SizeOf<TInput>() <= 2 * sizeof(ushort))
            {
                SimdUtils.Pad2(first, out padded0, out padded1);
                SimdUtils.Pad2(second, out padded2, out padded3);
            }
            else
            {
                LoadComponents(ref source, start + (2 * step), out Vector128<TOutput> third);
                if (Unsafe.SizeOf<TInput>() == 4 * sizeof(ushort))
                {
                    pixels0 = first;
                    pixels1 = second;
                    pixels2 = third;
                    LoadComponents(ref source, start + (3 * step), out pixels3);
                    return;
                }

                Vector128<byte> indices = SimdUtils.GetPad3Mask<TOutput>();
                SimdUtils.Pad3(first, second, third, indices, out padded0, out padded1, out padded2, out padded3);
            }

            // The fourth slot supplies opacity only when the source has no alpha.
            Vector128<byte> opaque = Unsafe.SizeOf<TOutput>() == sizeof(byte)
                ? Vector128.Create(Padding == 0 ? 0U : 0xFF000000U).AsByte()
                : Vector128.Create(Padding).AsByte();

            pixels0 = (padded0 | opaque).As<byte, TOutput>();
            pixels1 = (padded1 | opaque).As<byte, TOutput>();
            pixels2 = (padded2 | opaque).As<byte, TOutput>();
            pixels3 = (padded3 | opaque).As<byte, TOutput>();
        }
    }

    /// <summary>
    /// Shuffles each group of four components before it stores the destination words.
    /// </summary>
    /// <typeparam name="TInput">The source pixel or group of four components.</typeparam>
    /// <typeparam name="TSource">The operation that reads four components per pixel.</typeparam>
    public static class UInt16Writer<TInput, TSource>
        where TInput : unmanaged
        where TSource : struct, IComponentSource<TInput, ushort>
    {
        /// <summary>
        /// Writes one to four words per pixel. The shuffle selects the words to keep.
        /// </summary>
        /// <typeparam name="TOrder">The shuffle from source order to destination order.</typeparam>
        /// <typeparam name="TDestination">The destination pixel or group of four words.</typeparam>
        /// <param name="source">The source pixels.</param>
        /// <param name="destination">The destination pixels. The caller checks the length.</param>
        public static void Store<TOrder, TDestination>(ReadOnlySpan<TInput> source, Span<TDestination> destination)
            where TOrder : struct, IComponentShuffle<ushort, ulong>
            where TDestination : unmanaged
        {
            int channels = Unsafe.SizeOf<TDestination>() / sizeof(ushort);
            if (channels == 3)
            {
                // Triplets need a separate store to join four padded registers into three packed registers.
                To3Words<TOrder, TDestination>(source, destination);
                return;
            }

            ref TInput sourceBase = ref MemoryMarshal.GetReference(source);
            ref TDestination output = ref MemoryMarshal.GetReference(destination);
            ref ushort destinationBase = ref Unsafe.As<TDestination, ushort>(ref output);
            nuint length = (uint)source.Length;
            nuint x = 0;

            // Each reader supplies four registers of padded pixels. A register holds eight, four or two pixels at 512, 256 or 128 bits.
            // The shuffle places the requested words first. Each store advances by the number of pixels times the destination component count.
            if (Vector512.IsHardwareAccelerated)
            {
                for (; x + 32 <= length; x += 32)
                {
                    TSource.Invoke(
                        ref sourceBase,
                        x,
                        out Vector512<ushort> pixels0,
                        out Vector512<ushort> pixels1,
                        out Vector512<ushort> pixels2,
                        out Vector512<ushort> pixels3);

                    ref ushort destinationRow = ref Unsafe.Add(ref destinationBase, x * (uint)channels);
                    PixelOperations.Store16BitComponents(TOrder.Invoke(pixels0), ref destinationRow, 0, channels);
                    PixelOperations.Store16BitComponents(TOrder.Invoke(pixels1), ref destinationRow, 8 * (uint)channels, channels);
                    PixelOperations.Store16BitComponents(TOrder.Invoke(pixels2), ref destinationRow, 16 * (uint)channels, channels);
                    PixelOperations.Store16BitComponents(TOrder.Invoke(pixels3), ref destinationRow, 24 * (uint)channels, channels);
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                for (; x + 16 <= length; x += 16)
                {
                    TSource.Invoke(
                        ref sourceBase,
                        x,
                        out Vector256<ushort> pixels0,
                        out Vector256<ushort> pixels1,
                        out Vector256<ushort> pixels2,
                        out Vector256<ushort> pixels3);

                    ref ushort destinationRow = ref Unsafe.Add(ref destinationBase, x * (uint)channels);
                    PixelOperations.Store16BitComponents(TOrder.Invoke(pixels0), ref destinationRow, 0, channels);
                    PixelOperations.Store16BitComponents(TOrder.Invoke(pixels1), ref destinationRow, 4 * (uint)channels, channels);
                    PixelOperations.Store16BitComponents(TOrder.Invoke(pixels2), ref destinationRow, 8 * (uint)channels, channels);
                    PixelOperations.Store16BitComponents(TOrder.Invoke(pixels3), ref destinationRow, 12 * (uint)channels, channels);
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                for (; x + 8 <= length; x += 8)
                {
                    TSource.Invoke(
                        ref sourceBase,
                        x,
                        out Vector128<ushort> pixels0,
                        out Vector128<ushort> pixels1,
                        out Vector128<ushort> pixels2,
                        out Vector128<ushort> pixels3);

                    ref ushort destinationRow = ref Unsafe.Add(ref destinationBase, x * (uint)channels);
                    PixelOperations.Store16BitComponents(TOrder.Invoke(pixels0), ref destinationRow, 0, channels);
                    PixelOperations.Store16BitComponents(TOrder.Invoke(pixels1), ref destinationRow, 2 * (uint)channels, channels);
                    PixelOperations.Store16BitComponents(TOrder.Invoke(pixels2), ref destinationRow, 4 * (uint)channels, channels);
                    PixelOperations.Store16BitComponents(TOrder.Invoke(pixels3), ref destinationRow, 6 * (uint)channels, channels);
                }
            }

            for (; x < length; x++)
            {
                // Copy only the leading words that fit the destination pixel.
                ulong packed = TOrder.Invoke(TSource.Invoke(Unsafe.Add(ref sourceBase, x)));
                Unsafe.Add(ref output, x) = PixelOperations.StorePackedComponents<TDestination>(packed);
            }
        }

        /// <summary>
        /// Stores the first three words of each shuffled pixel.
        /// </summary>
        /// <remarks>
        /// Each group of four registers contains padded pixels in destination order.
        /// <c>SimdUtils.Slice3</c> omits the fourth word
        /// of each pixel. The remaining words fill three registers.
        /// </remarks>
        /// <typeparam name="TOrder">The shuffle from source order to destination order.</typeparam>
        /// <typeparam name="TDestination">The destination pixel with three words.</typeparam>
        /// <param name="source">The source pixels.</param>
        /// <param name="destination">The destination pixels, 6 bytes each. The caller checks the length.</param>
        private static void To3Words<TOrder, TDestination>(ReadOnlySpan<TInput> source, Span<TDestination> destination)
            where TOrder : struct, IComponentShuffle<ushort, ulong>
            where TDestination : unmanaged
        {
            ref TInput sourceBase = ref MemoryMarshal.GetReference(source);
            ref byte destinationBase = ref Unsafe.As<TDestination, byte>(ref MemoryMarshal.GetReference(destination));
            nuint length = (uint)source.Length;
            nuint x = 0;

            if (Vector512.IsHardwareAccelerated)
            {
                for (; x + 32 <= length; x += 32)
                {
                    TSource.Invoke(
                        ref sourceBase,
                        x,
                        out Vector512<ushort> pixels0,
                        out Vector512<ushort> pixels1,
                        out Vector512<ushort> pixels2,
                        out Vector512<ushort> pixels3);

                    SimdUtils.Slice3(
                        TOrder.Invoke(pixels0),
                        TOrder.Invoke(pixels1),
                        TOrder.Invoke(pixels2),
                        TOrder.Invoke(pixels3),
                        ref Unsafe.Add(ref destinationBase, x * 6));
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                for (; x + 16 <= length; x += 16)
                {
                    TSource.Invoke(
                        ref sourceBase,
                        x,
                        out Vector256<ushort> pixels0,
                        out Vector256<ushort> pixels1,
                        out Vector256<ushort> pixels2,
                        out Vector256<ushort> pixels3);

                    SimdUtils.Slice3(
                        TOrder.Invoke(pixels0),
                        TOrder.Invoke(pixels1),
                        TOrder.Invoke(pixels2),
                        TOrder.Invoke(pixels3),
                        ref Unsafe.Add(ref destinationBase, x * 6));
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                for (; x + 8 <= length; x += 8)
                {
                    TSource.Invoke(
                        ref sourceBase,
                        x,
                        out Vector128<ushort> pixels0,
                        out Vector128<ushort> pixels1,
                        out Vector128<ushort> pixels2,
                        out Vector128<ushort> pixels3);

                    SimdUtils.Slice3(
                        TOrder.Invoke(pixels0),
                        TOrder.Invoke(pixels1),
                        TOrder.Invoke(pixels2),
                        TOrder.Invoke(pixels3),
                        ref Unsafe.Add(ref destinationBase, x * 6));
                }
            }

            // Store the first two words together and the last word separately. The next pixel starts after six bytes.
            for (; x < length; x++)
            {
                ulong pixel = TOrder.Invoke(TSource.Invoke(Unsafe.Add(ref sourceBase, x)));
                ref byte pixelBase = ref Unsafe.Add(ref destinationBase, x * 6);
                Unsafe.WriteUnaligned(ref pixelBase, (uint)pixel);
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref pixelBase, (nuint)4), (ushort)(pixel >> 32));
            }
        }
    }
}
