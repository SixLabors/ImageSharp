// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Converters;

/// <summary>
/// Converts packed integer fields between pixel formats.
/// </summary>
internal static partial class PixelConverter
{
    // For a field maximum d, the scalar conversion divides x = value * destinationMax + floor(d / 2) by d.
    // The vector conversion multiplies x by ceil(2^23 / d) and shifts the product right by 23 bits.
    // This keeps the calculation in integer lanes. On x86, vector division can require a conversion to double and back.
    // For d = 31, 63 and 255, the largest numerators are 7920, 16096 and 16192, respectively.
    // The products 7920 * 270601, 16096 * 133153 and 16192 * 32897 each fit in 32 bits.
    // The reciprocal can increase the quotient by less than x / 2^23. The next integer is at least 1 / d away.
    // For these three divisors, 16192 / 2^23 is less than 1 / 255, so the integer quotients agree.
    // For expansion to 32 bits, only the remainder of uint.MaxValue / d needs this division.
    // For fields of up to nine bits, the largest remainder is 31. Thus x cannot exceed 511 * 31 + 255 = 16096.
    // For ten bits, the remainder is 3 and x cannot exceed 1023 * 3 + 511 = 3580.
    // The first error bound is less than 1 / 511. The second is less than 1 / 1023.
    // Neither error can advance the quotient to the next integer.

    /// <summary>
    /// The shift of the vector division in <see cref="ScaleUnorm(Vector512{uint}, uint, uint)"/>.
    /// </summary>
    private const int UnormShift = 23;

    /// <summary>
    /// Scales unsigned normalized values to another bit depth, as <see cref="ColorNumerics.ScaleUnorm(uint, uint, uint)"/>.
    /// Converts between byte and five or six bit codes, or scales a packed field by the remainder of its expansion.
    /// </summary>
    /// <param name="value">The values, from 0 to <paramref name="sourceMax"/>, one in each lane.</param>
    /// <param name="sourceMax">The maximum value at the source bit depth.</param>
    /// <param name="destinationMax">The maximum value at the destination bit depth.</param>
    /// <returns>The scaled values.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<uint> ScaleUnorm(Vector512<uint> value, uint sourceMax, uint destinationMax)
        => Vector512.ShiftRightLogical(
            ((value * destinationMax) + Vector512.Create(sourceMax / 2)) * (((1U << UnormShift) + sourceMax - 1) / sourceMax),
            UnormShift);

    /// <inheritdoc cref="ScaleUnorm(Vector512{uint}, uint, uint)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<uint> ScaleUnorm(Vector256<uint> value, uint sourceMax, uint destinationMax)
        => Vector256.ShiftRightLogical(
            ((value * destinationMax) + Vector256.Create(sourceMax / 2)) * (((1U << UnormShift) + sourceMax - 1) / sourceMax),
            UnormShift);

    /// <inheritdoc cref="ScaleUnorm(Vector512{uint}, uint, uint)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> ScaleUnorm(Vector128<uint> value, uint sourceMax, uint destinationMax)
        => Vector128.ShiftRightLogical(
            ((value * destinationMax) + Vector128.Create(sourceMax / 2)) * (((1U << UnormShift) + sourceMax - 1) / sourceMax),
            UnormShift);

    /// <summary>
    /// Converts packed 16-bit RGB pixels to other packed pixels or to and from RGB bytes.
    /// The packed fields use five or six bits per color and at most one bit for alpha.
    /// </summary>
    /// <typeparam name="TSource">The source format.</typeparam>
    /// <typeparam name="TDestination">The destination format.</typeparam>
    public static class Packed16Kernels<TSource, TDestination>
        where TSource : unmanaged, IPixel<TSource>
        where TDestination : unmanaged, IPixel<TDestination>
    {
        /// <summary>
        /// Packs RGB bytes with optional alpha into 16-bit words.
        /// </summary>
        /// <remarks>
        /// Each packed pixel fits in 16 bits. The narrow operation discards only unused high bits.
        /// The lower and upper groups retain their order, so one store writes the pixels from both loads.
        /// </remarks>
        /// <param name="source">The source pixels, 3 or 4 bytes each.</param>
        /// <param name="destination">The destination pixels, 2 bytes each. The caller checks the length.</param>
        public static void PackFromBytes(ReadOnlySpan<TSource> source, Span<TDestination> destination)
        {
            // RGB triplets need padding before each pixel fits in one 32-bit lane.
            if (Unsafe.SizeOf<TSource>() == 3)
            {
                PackFrom3Bytes(source, destination);
                return;
            }

            ref uint sourceBase = ref Unsafe.As<TSource, uint>(ref MemoryMarshal.GetReference(source));
            ref ushort destinationBase = ref Unsafe.As<TDestination, ushort>(ref MemoryMarshal.GetReference(destination));
            nuint length = (uint)source.Length;
            nuint x = 0;

            if (Vector512.IsHardwareAccelerated)
            {
                for (; x + (uint)Vector512<ushort>.Count <= length; x += (uint)Vector512<ushort>.Count)
                {
                    Vector512<uint> lower = ConvertFields(Vector512.LoadUnsafe(ref sourceBase, x));
                    Vector512<uint> upper = ConvertFields(Vector512.LoadUnsafe(ref sourceBase, x + (uint)Vector512<uint>.Count));
                    Vector512.Narrow(lower, upper).StoreUnsafe(ref destinationBase, x);
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                for (; x + (uint)Vector256<ushort>.Count <= length; x += (uint)Vector256<ushort>.Count)
                {
                    Vector256<uint> lower = ConvertFields(Vector256.LoadUnsafe(ref sourceBase, x));
                    Vector256<uint> upper = ConvertFields(Vector256.LoadUnsafe(ref sourceBase, x + (uint)Vector256<uint>.Count));
                    Vector256.Narrow(lower, upper).StoreUnsafe(ref destinationBase, x);
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                for (; x + (uint)Vector128<ushort>.Count <= length; x += (uint)Vector128<ushort>.Count)
                {
                    Vector128<uint> lower = ConvertFields(Vector128.LoadUnsafe(ref sourceBase, x));
                    Vector128<uint> upper = ConvertFields(Vector128.LoadUnsafe(ref sourceBase, x + (uint)Vector128<uint>.Count));
                    Vector128.Narrow(lower, upper).StoreUnsafe(ref destinationBase, x);
                }
            }

            for (; x < length; x++)
            {
                uint pixel = Unsafe.Add(ref sourceBase, x);
                Unsafe.Add(ref destinationBase, x) = (ushort)ConvertFields(pixel);
            }
        }

        /// <summary>
        /// Unpacks 16-bit words to RGB bytes with optional alpha.
        /// </summary>
        /// <remarks>
        /// Each load supplies one register of 16-bit pixels. Each half expands to one register of 32-bit pixels in source order.
        /// </remarks>
        /// <param name="source">The source pixels, 2 bytes each.</param>
        /// <param name="destination">The destination pixels, 3 or 4 bytes each. The caller checks the length.</param>
        public static void UnpackToBytes(ReadOnlySpan<TSource> source, Span<TDestination> destination)
        {
            // RGB triplets omit the fourth byte of each 32-bit lane.
            if (Unsafe.SizeOf<TDestination>() == 3)
            {
                UnpackTo3Bytes(source, destination);
                return;
            }

            ref ushort sourceBase = ref Unsafe.As<TSource, ushort>(ref MemoryMarshal.GetReference(source));
            ref uint destinationBase = ref Unsafe.As<TDestination, uint>(ref MemoryMarshal.GetReference(destination));
            nuint length = (uint)source.Length;
            nuint x = 0;

            if (Vector512.IsHardwareAccelerated)
            {
                for (; x + (uint)Vector512<ushort>.Count <= length; x += (uint)Vector512<ushort>.Count)
                {
                    Vector512<ushort> packed = Vector512.LoadUnsafe(ref sourceBase, x);
                    ConvertFields(Vector512.WidenLower(packed)).StoreUnsafe(ref destinationBase, x);
                    ConvertFields(Vector512.WidenUpper(packed))
                        .StoreUnsafe(ref destinationBase, x + (uint)Vector512<uint>.Count);
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                for (; x + (uint)Vector256<ushort>.Count <= length; x += (uint)Vector256<ushort>.Count)
                {
                    Vector256<ushort> packed = Vector256.LoadUnsafe(ref sourceBase, x);
                    ConvertFields(Vector256.WidenLower(packed)).StoreUnsafe(ref destinationBase, x);
                    ConvertFields(Vector256.WidenUpper(packed))
                        .StoreUnsafe(ref destinationBase, x + (uint)Vector256<uint>.Count);
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                for (; x + (uint)Vector128<ushort>.Count <= length; x += (uint)Vector128<ushort>.Count)
                {
                    Vector128<ushort> packed = Vector128.LoadUnsafe(ref sourceBase, x);
                    ConvertFields(Vector128.WidenLower(packed)).StoreUnsafe(ref destinationBase, x);
                    ConvertFields(Vector128.WidenUpper(packed))
                        .StoreUnsafe(ref destinationBase, x + (uint)Vector128<uint>.Count);
                }
            }

            for (; x < length; x++)
            {
                Unsafe.Add(ref destinationBase, x) = ConvertFields(Unsafe.Add(ref sourceBase, x));
            }
        }

        /// <summary>
        /// Converts each component directly between two packed words.
        /// </summary>
        /// <remarks>
        /// Widen each half of the input register to one pixel per 32-bit lane.
        /// Narrow the converted lanes in pixel order for one store.
        /// </remarks>
        /// <param name="source">The source pixels, 2 bytes each.</param>
        /// <param name="destination">The destination pixels, 2 bytes each. The caller checks the length.</param>
        public static void ConvertPacked(ReadOnlySpan<TSource> source, Span<TDestination> destination)
        {
            ref ushort sourceBase = ref Unsafe.As<TSource, ushort>(ref MemoryMarshal.GetReference(source));
            ref ushort destinationBase = ref Unsafe.As<TDestination, ushort>(ref MemoryMarshal.GetReference(destination));
            nuint length = (uint)source.Length;
            nuint x = 0;

            if (Vector512.IsHardwareAccelerated)
            {
                for (; x + (uint)Vector512<ushort>.Count <= length; x += (uint)Vector512<ushort>.Count)
                {
                    Vector512<ushort> packed = Vector512.LoadUnsafe(ref sourceBase, x);
                    Vector512<uint> lower = ConvertFields(Vector512.WidenLower(packed));
                    Vector512<uint> upper = ConvertFields(Vector512.WidenUpper(packed));
                    Vector512.Narrow(lower, upper).StoreUnsafe(ref destinationBase, x);
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                for (; x + (uint)Vector256<ushort>.Count <= length; x += (uint)Vector256<ushort>.Count)
                {
                    Vector256<ushort> packed = Vector256.LoadUnsafe(ref sourceBase, x);
                    Vector256<uint> lower = ConvertFields(Vector256.WidenLower(packed));
                    Vector256<uint> upper = ConvertFields(Vector256.WidenUpper(packed));
                    Vector256.Narrow(lower, upper).StoreUnsafe(ref destinationBase, x);
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                for (; x + (uint)Vector128<ushort>.Count <= length; x += (uint)Vector128<ushort>.Count)
                {
                    Vector128<ushort> packed = Vector128.LoadUnsafe(ref sourceBase, x);
                    Vector128<uint> lower = ConvertFields(Vector128.WidenLower(packed));
                    Vector128<uint> upper = ConvertFields(Vector128.WidenUpper(packed));
                    Vector128.Narrow(lower, upper).StoreUnsafe(ref destinationBase, x);
                }
            }

            for (; x < length; x++)
            {
                Unsafe.Add(ref destinationBase, x) = (ushort)ConvertFields(Unsafe.Add(ref sourceBase, x));
            }
        }

        /// <summary>
        /// Packs pixels with three 8-bit channels to opaque packed words.
        /// </summary>
        /// <remarks>
        /// Each iteration loads three full registers of pixels. <c>SimdUtils.Pad3</c> inserts a zero byte
        /// after each triplet so the packer can process one pixel per 32-bit lane.
        /// </remarks>
        /// <param name="source">The source pixels, 3 bytes each.</param>
        /// <param name="destination">The destination pixels, 2 bytes each. The caller checks the length.</param>
        private static void PackFrom3Bytes(ReadOnlySpan<TSource> source, Span<TDestination> destination)
        {
            ref byte sourceBase = ref Unsafe.As<TSource, byte>(ref MemoryMarshal.GetReference(source));
            ref ushort destinationBase = ref Unsafe.As<TDestination, ushort>(ref MemoryMarshal.GetReference(destination));
            nuint length = (uint)source.Length;
            nuint x = 0;

            if (Vector512.IsHardwareAccelerated)
            {
                Vector512<byte> indices = Vector512.Create(SimdUtils.GetPad3Mask<byte>());

                // Three full loads take 64 pixels. Pad3 gives four registers of 16 pixels in 32-bit lanes,
                // and each narrow joins two packed registers to one register of 32 pixels.
                for (; x + 64 <= length; x += 64)
                {
                    ref byte source0 = ref Unsafe.Add(ref sourceBase, x * 3);
                    SimdUtils.Pad3(
                        Vector512.LoadUnsafe(ref source0),
                        Vector512.LoadUnsafe(ref source0, 64),
                        Vector512.LoadUnsafe(ref source0, 128),
                        indices,
                        out Vector512<byte> pixels0,
                        out Vector512<byte> pixels1,
                        out Vector512<byte> pixels2,
                        out Vector512<byte> pixels3);

                    Vector512<uint> packed0 = ConvertFields(pixels0.AsUInt32());
                    Vector512<uint> packed1 = ConvertFields(pixels1.AsUInt32());
                    Vector512<uint> packed2 = ConvertFields(pixels2.AsUInt32());
                    Vector512<uint> packed3 = ConvertFields(pixels3.AsUInt32());
                    Vector512.Narrow(packed0, packed1).StoreUnsafe(ref destinationBase, x);
                    Vector512.Narrow(packed2, packed3).StoreUnsafe(ref destinationBase, x + 32);
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                Vector256<byte> indices = Vector256.Create(SimdUtils.GetPad3Mask<byte>());

                // Three full loads take 32 pixels. Pad3 gives four registers of 8 pixels in 32-bit lanes,
                // and each narrow joins two packed registers to one register of 16 pixels.
                for (; x + 32 <= length; x += 32)
                {
                    ref byte source0 = ref Unsafe.Add(ref sourceBase, x * 3);
                    SimdUtils.Pad3(
                        Vector256.LoadUnsafe(ref source0),
                        Vector256.LoadUnsafe(ref source0, 32),
                        Vector256.LoadUnsafe(ref source0, 64),
                        indices,
                        out Vector256<byte> pixels0,
                        out Vector256<byte> pixels1,
                        out Vector256<byte> pixels2,
                        out Vector256<byte> pixels3);

                    Vector256<uint> packed0 = ConvertFields(pixels0.AsUInt32());
                    Vector256<uint> packed1 = ConvertFields(pixels1.AsUInt32());
                    Vector256<uint> packed2 = ConvertFields(pixels2.AsUInt32());
                    Vector256<uint> packed3 = ConvertFields(pixels3.AsUInt32());
                    Vector256.Narrow(packed0, packed1).StoreUnsafe(ref destinationBase, x);
                    Vector256.Narrow(packed2, packed3).StoreUnsafe(ref destinationBase, x + 16);
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                Vector128<byte> indices = SimdUtils.GetPad3Mask<byte>();

                // Three full loads take 16 pixels. Pad3 gives four registers of 4 pixels in 32-bit lanes,
                // and each narrow joins two packed registers to one register of 8 pixels.
                for (; x + 16 <= length; x += 16)
                {
                    ref byte source0 = ref Unsafe.Add(ref sourceBase, x * 3);
                    SimdUtils.Pad3(
                        Vector128.LoadUnsafe(ref source0),
                        Vector128.LoadUnsafe(ref source0, 16),
                        Vector128.LoadUnsafe(ref source0, 32),
                        indices,
                        out Vector128<byte> pixels0,
                        out Vector128<byte> pixels1,
                        out Vector128<byte> pixels2,
                        out Vector128<byte> pixels3);

                    Vector128<uint> packed0 = ConvertFields(pixels0.AsUInt32());
                    Vector128<uint> packed1 = ConvertFields(pixels1.AsUInt32());
                    Vector128<uint> packed2 = ConvertFields(pixels2.AsUInt32());
                    Vector128<uint> packed3 = ConvertFields(pixels3.AsUInt32());
                    Vector128.Narrow(packed0, packed1).StoreUnsafe(ref destinationBase, x);
                    Vector128.Narrow(packed2, packed3).StoreUnsafe(ref destinationBase, x + 8);
                }
            }

            for (; x < length; x++)
            {
                ref byte pixelBase = ref Unsafe.Add(ref sourceBase, x * 3);
                uint pixel = pixelBase | ((uint)Unsafe.Add(ref pixelBase, 1) << 8) | ((uint)Unsafe.Add(ref pixelBase, 2) << 16);
                Unsafe.Add(ref destinationBase, x) = (ushort)ConvertFields(pixel);
            }
        }

        /// <summary>
        /// Unpacks words to pixels with three 8-bit channels.
        /// The conversion drops alpha.
        /// </summary>
        /// <remarks>
        /// Each 32-bit lane contains three output bytes and an unused high byte.
        /// <c>SimdUtils.Slice3</c> removes the unused bytes from four registers and writes three registers of triplets.
        /// </remarks>
        /// <param name="source">The source pixels, 2 bytes each.</param>
        /// <param name="destination">The destination pixels, 3 bytes each. The caller checks the length.</param>
        private static void UnpackTo3Bytes(ReadOnlySpan<TSource> source, Span<TDestination> destination)
        {
            ref ushort sourceBase = ref Unsafe.As<TSource, ushort>(ref MemoryMarshal.GetReference(source));
            ref byte destinationBase = ref Unsafe.As<TDestination, byte>(ref MemoryMarshal.GetReference(destination));
            nuint length = (uint)source.Length;
            nuint x = 0;

            if (Vector512.IsHardwareAccelerated)
            {
                // Two loads take 64 pixels. Each widens to two registers of 16 pixels in 32-bit lanes, and Slice3
                // gives three full registers of 3-byte pixels.
                for (; x + 64 <= length; x += 64)
                {
                    Vector512<ushort> packed0 = Vector512.LoadUnsafe(ref sourceBase, x);
                    Vector512<ushort> packed1 = Vector512.LoadUnsafe(ref sourceBase, x + 32);
                    SimdUtils.Slice3(
                        ConvertFields(Vector512.WidenLower(packed0)).AsByte(),
                        ConvertFields(Vector512.WidenUpper(packed0)).AsByte(),
                        ConvertFields(Vector512.WidenLower(packed1)).AsByte(),
                        ConvertFields(Vector512.WidenUpper(packed1)).AsByte(),
                        ref Unsafe.Add(ref destinationBase, x * 3));
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                // Two loads take 32 pixels. Each widens to two registers of 8 pixels in 32-bit lanes, and Slice3
                // gives three full registers of 3-byte pixels.
                for (; x + 32 <= length; x += 32)
                {
                    Vector256<ushort> packed0 = Vector256.LoadUnsafe(ref sourceBase, x);
                    Vector256<ushort> packed1 = Vector256.LoadUnsafe(ref sourceBase, x + 16);
                    SimdUtils.Slice3(
                        ConvertFields(Vector256.WidenLower(packed0)).AsByte(),
                        ConvertFields(Vector256.WidenUpper(packed0)).AsByte(),
                        ConvertFields(Vector256.WidenLower(packed1)).AsByte(),
                        ConvertFields(Vector256.WidenUpper(packed1)).AsByte(),
                        ref Unsafe.Add(ref destinationBase, x * 3));
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                // Two loads take 16 pixels. Each widens to two registers of 4 pixels in 32-bit lanes, and Slice3
                // gives three full registers of 3-byte pixels.
                for (; x + 16 <= length; x += 16)
                {
                    Vector128<ushort> packed0 = Vector128.LoadUnsafe(ref sourceBase, x);
                    Vector128<ushort> packed1 = Vector128.LoadUnsafe(ref sourceBase, x + 8);
                    SimdUtils.Slice3(
                        ConvertFields(Vector128.WidenLower(packed0)).AsByte(),
                        ConvertFields(Vector128.WidenUpper(packed0)).AsByte(),
                        ConvertFields(Vector128.WidenLower(packed1)).AsByte(),
                        ConvertFields(Vector128.WidenUpper(packed1)).AsByte(),
                        ref Unsafe.Add(ref destinationBase, x * 3));
                }
            }

            for (; x < length; x++)
            {
                uint pixel = ConvertFields(Unsafe.Add(ref sourceBase, x));

                SimdUtils.StoreLowThreeBytes(ref Unsafe.Add(ref destinationBase, x * 3), pixel);
            }
        }

        /// <summary>
        /// Converts one packed pixel per lane. Each component uses its own source and destination precision.
        /// </summary>
        /// <param name="value">The packed source pixels.</param>
        /// <returns>The packed destination pixels in the same lane order.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector512<uint> ConvertFields(Vector512<uint> value)
        {
            // Read the fields before scaling. The destination shifts put each rounded code in its final position.
            Vector512<uint> red = (value >> PackedFields<TSource>.RedShift) & Vector512.Create(PackedFields<TSource>.RedMask);
            Vector512<uint> green = (value >> PackedFields<TSource>.GreenShift) & Vector512.Create(PackedFields<TSource>.GreenMask);
            Vector512<uint> blue = (value >> PackedFields<TSource>.BlueShift) & Vector512.Create(PackedFields<TSource>.BlueMask);

            Vector512<uint> result =
                (ScaleUnorm(red, PackedFields<TSource>.RedMask, PackedFields<TDestination>.RedMask) << PackedFields<TDestination>.RedShift) |
                (ScaleUnorm(green, PackedFields<TSource>.GreenMask, PackedFields<TDestination>.GreenMask) << PackedFields<TDestination>.GreenShift) |
                (ScaleUnorm(blue, PackedFields<TSource>.BlueMask, PackedFields<TDestination>.BlueMask) << PackedFields<TDestination>.BlueShift);

            // A source without alpha is opaque. A destination without alpha needs no fourth field.
            if (PackedFields<TDestination>.HasAlpha)
            {
                Vector512<uint> alpha = Vector512.Create(PackedFields<TDestination>.AlphaMask);
                if (PackedFields<TSource>.HasAlpha)
                {
                    alpha = (value >> PackedFields<TSource>.AlphaShift) & Vector512.Create(PackedFields<TSource>.AlphaMask);
                    alpha = ScaleUnorm(alpha, PackedFields<TSource>.AlphaMask, PackedFields<TDestination>.AlphaMask);
                }

                result |= alpha << PackedFields<TDestination>.AlphaShift;
            }

            return result;
        }

        /// <inheritdoc cref="ConvertFields(Vector512{uint})"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector256<uint> ConvertFields(Vector256<uint> value)
        {
            // Read the fields before scaling. The destination shifts put each rounded code in its final position.
            Vector256<uint> red = (value >> PackedFields<TSource>.RedShift) & Vector256.Create(PackedFields<TSource>.RedMask);
            Vector256<uint> green = (value >> PackedFields<TSource>.GreenShift) & Vector256.Create(PackedFields<TSource>.GreenMask);
            Vector256<uint> blue = (value >> PackedFields<TSource>.BlueShift) & Vector256.Create(PackedFields<TSource>.BlueMask);

            Vector256<uint> result =
                (ScaleUnorm(red, PackedFields<TSource>.RedMask, PackedFields<TDestination>.RedMask) << PackedFields<TDestination>.RedShift) |
                (ScaleUnorm(green, PackedFields<TSource>.GreenMask, PackedFields<TDestination>.GreenMask) << PackedFields<TDestination>.GreenShift) |
                (ScaleUnorm(blue, PackedFields<TSource>.BlueMask, PackedFields<TDestination>.BlueMask) << PackedFields<TDestination>.BlueShift);

            // A source without alpha is opaque. A destination without alpha needs no fourth field.
            if (PackedFields<TDestination>.HasAlpha)
            {
                Vector256<uint> alpha = Vector256.Create(PackedFields<TDestination>.AlphaMask);
                if (PackedFields<TSource>.HasAlpha)
                {
                    alpha = (value >> PackedFields<TSource>.AlphaShift) & Vector256.Create(PackedFields<TSource>.AlphaMask);
                    alpha = ScaleUnorm(alpha, PackedFields<TSource>.AlphaMask, PackedFields<TDestination>.AlphaMask);
                }

                result |= alpha << PackedFields<TDestination>.AlphaShift;
            }

            return result;
        }

        /// <inheritdoc cref="ConvertFields(Vector512{uint})"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector128<uint> ConvertFields(Vector128<uint> value)
        {
            // Read the fields before scaling. The destination shifts put each rounded code in its final position.
            Vector128<uint> red = (value >> PackedFields<TSource>.RedShift) & Vector128.Create(PackedFields<TSource>.RedMask);
            Vector128<uint> green = (value >> PackedFields<TSource>.GreenShift) & Vector128.Create(PackedFields<TSource>.GreenMask);
            Vector128<uint> blue = (value >> PackedFields<TSource>.BlueShift) & Vector128.Create(PackedFields<TSource>.BlueMask);

            Vector128<uint> result =
                (ScaleUnorm(red, PackedFields<TSource>.RedMask, PackedFields<TDestination>.RedMask) << PackedFields<TDestination>.RedShift) |
                (ScaleUnorm(green, PackedFields<TSource>.GreenMask, PackedFields<TDestination>.GreenMask) << PackedFields<TDestination>.GreenShift) |
                (ScaleUnorm(blue, PackedFields<TSource>.BlueMask, PackedFields<TDestination>.BlueMask) << PackedFields<TDestination>.BlueShift);

            // A source without alpha is opaque. A destination without alpha needs no fourth field.
            if (PackedFields<TDestination>.HasAlpha)
            {
                Vector128<uint> alpha = Vector128.Create(PackedFields<TDestination>.AlphaMask);
                if (PackedFields<TSource>.HasAlpha)
                {
                    alpha = (value >> PackedFields<TSource>.AlphaShift) & Vector128.Create(PackedFields<TSource>.AlphaMask);
                    alpha = ScaleUnorm(alpha, PackedFields<TSource>.AlphaMask, PackedFields<TDestination>.AlphaMask);
                }

                result |= alpha << PackedFields<TDestination>.AlphaShift;
            }

            return result;
        }

        /// <inheritdoc cref="ConvertFields(Vector512{uint})"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint ConvertFields(uint value)
        {
            // Read the fields before scaling. The destination shifts put each rounded code in its final position.
            uint red = (value >> PackedFields<TSource>.RedShift) & PackedFields<TSource>.RedMask;
            uint green = (value >> PackedFields<TSource>.GreenShift) & PackedFields<TSource>.GreenMask;
            uint blue = (value >> PackedFields<TSource>.BlueShift) & PackedFields<TSource>.BlueMask;

            uint result = ColorNumerics.ScaleUnorm(red, PackedFields<TSource>.RedMask, PackedFields<TDestination>.RedMask) <<
                PackedFields<TDestination>.RedShift;

            result |= ColorNumerics.ScaleUnorm(green, PackedFields<TSource>.GreenMask, PackedFields<TDestination>.GreenMask) <<
                PackedFields<TDestination>.GreenShift;

            result |= ColorNumerics.ScaleUnorm(blue, PackedFields<TSource>.BlueMask, PackedFields<TDestination>.BlueMask) <<
                PackedFields<TDestination>.BlueShift;

            // A source without alpha is opaque. A destination without alpha needs no fourth field.
            if (PackedFields<TDestination>.HasAlpha)
            {
                uint alpha = PackedFields<TDestination>.AlphaMask;
                if (PackedFields<TSource>.HasAlpha)
                {
                    alpha = (value >> PackedFields<TSource>.AlphaShift) & PackedFields<TSource>.AlphaMask;
                    alpha = ColorNumerics.ScaleUnorm(alpha, PackedFields<TSource>.AlphaMask, PackedFields<TDestination>.AlphaMask);
                }

                result |= alpha << PackedFields<TDestination>.AlphaShift;
            }

            return result;
        }
    }
}
