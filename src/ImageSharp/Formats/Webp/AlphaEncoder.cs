// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Formats.Webp.Lossless;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Webp;

/// <summary>
/// Methods for encoding the alpha data of a VP8 image.
/// </summary>
internal static class AlphaEncoder
{
    /// <summary>
    /// Encodes the alpha channel data.
    /// Data is either compressed as lossless webp image or uncompressed.
    /// </summary>
    /// <param name="alphaData">The alpha plane with the 8-bit transparency values. It has the image size.</param>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="configuration">The global configuration.</param>
    /// <param name="memoryAllocator">The memory manager.</param>
    /// <param name="skipMetadata">Whether to skip metadata encoding.</param>
    /// <param name="compress">Indicates, if the data should be compressed with the lossless webp compression.</param>
    /// <param name="size">Receives the number of bytes of the compressed data, or 0 when the method returns null.</param>
    /// <returns>
    /// The compressed data, when <paramref name="compress"/> is set and the compressed data is smaller than the plane. Otherwise null, and the
    /// plane stays uncompressed. The caller owns and disposes the data.
    /// </returns>
    public static IMemoryOwner<byte>? EncodeAlpha(
        Buffer2D<byte> alphaData,
        int width,
        int height,
        Configuration configuration,
        MemoryAllocator memoryAllocator,
        bool skipMetadata,
        bool compress,
        out int size)
    {
        size = 0;
        if (compress)
        {
            const WebpEncodingMethod effort = WebpEncodingMethod.Default;
            const int quality = 8 * (int)effort;
            using Vp8LEncoder lossLessEncoder = new(
                memoryAllocator,
                configuration,
                width,
                height,
                quality,
                skipMetadata,
                effort,
                TransparentColorMode.Preserve,
                false,
                0);

            // The transparency information will be stored in the green channel of the ARGB quadruplet.
            // The green channel is allowed extra transformation steps in the specification -- unlike the other channels,
            // that can improve compression. The values go straight into the encoder's pixel plane, one row at a time, so no other copy is
            // necessary.
            for (int y = 0; y < height; y++)
            {
                DispatchAlphaToGreen(alphaData.DangerousGetRowSpan(y), lossLessEncoder.Bgra.DangerousGetRowSpan(y));
            }

            return lossLessEncoder.EncodeAlphaImageData(width, height, out size);
        }

        return null;
    }

    /// <summary>
    /// Copies the alpha byte of each packed BGRA pixel into an alpha row.
    /// </summary>
    /// <param name="pixels">The source BGRA pixels.</param>
    /// <param name="alpha">The destination alpha row. It has the same length as <paramref name="pixels"/>.</param>
    /// <returns><see langword="true"/> when all alpha values are 255; otherwise, <see langword="false"/>.</returns>
    public static bool ExtractAlpha(ReadOnlySpan<Bgra32> pixels, Span<byte> alpha)
    {
        // Each BGRA pixel read as one little-endian uint has alpha in bits 24..31.
        // A logical right shift by 24 puts alpha in bits 0..7 and clears the bits above.
        ref uint source = ref Unsafe.As<Bgra32, uint>(ref MemoryMarshal.GetReference(pixels));
        ref byte destination = ref MemoryMarshal.GetReference(alpha);
        nuint length = (uint)pixels.Length;
        nuint x = 0;

        // The AND of all alpha values stays 255 only when all pixels are opaque.
        uint alphaAnd = byte.MaxValue;

        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<byte> vectorAnd = Vector512<byte>.AllBitsSet;

            // Four loads of 16 pixels give 64 alpha values. Each shifted lane holds one alpha value, so the truncating
            // narrows (uint to ushort, then ushort to byte) keep the value. Narrow keeps lane order, so byte i is pixel x + i.
            for (; x + (uint)Vector512<byte>.Count <= length; x += (uint)Vector512<byte>.Count)
            {
                Vector512<uint> pixels0 = Vector512.ShiftRightLogical(Vector512.LoadUnsafe(ref source, x), 24);
                Vector512<uint> pixels1 = Vector512.ShiftRightLogical(Vector512.LoadUnsafe(ref source, x + 16), 24);
                Vector512<uint> pixels2 = Vector512.ShiftRightLogical(Vector512.LoadUnsafe(ref source, x + 32), 24);
                Vector512<uint> pixels3 = Vector512.ShiftRightLogical(Vector512.LoadUnsafe(ref source, x + 48), 24);
                Vector512<byte> values = Vector512.Narrow(Vector512.Narrow(pixels0, pixels1), Vector512.Narrow(pixels2, pixels3));
                values.StoreUnsafe(ref destination, x);
                vectorAnd &= values;
            }

            if (vectorAnd != Vector512<byte>.AllBitsSet)
            {
                alphaAnd = 0;
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<byte> vectorAnd = Vector256<byte>.AllBitsSet;

            // Four loads of 8 pixels give 32 alpha values, with the same lane layout as the 512-bit path.
            for (; x + (uint)Vector256<byte>.Count <= length; x += (uint)Vector256<byte>.Count)
            {
                Vector256<uint> pixels0 = Vector256.ShiftRightLogical(Vector256.LoadUnsafe(ref source, x), 24);
                Vector256<uint> pixels1 = Vector256.ShiftRightLogical(Vector256.LoadUnsafe(ref source, x + 8), 24);
                Vector256<uint> pixels2 = Vector256.ShiftRightLogical(Vector256.LoadUnsafe(ref source, x + 16), 24);
                Vector256<uint> pixels3 = Vector256.ShiftRightLogical(Vector256.LoadUnsafe(ref source, x + 24), 24);
                Vector256<byte> values = Vector256.Narrow(Vector256.Narrow(pixels0, pixels1), Vector256.Narrow(pixels2, pixels3));
                values.StoreUnsafe(ref destination, x);
                vectorAnd &= values;
            }

            if (vectorAnd != Vector256<byte>.AllBitsSet)
            {
                alphaAnd = 0;
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<byte> vectorAnd = Vector128<byte>.AllBitsSet;

            // Four loads of 4 pixels give 16 alpha values, with the same lane layout as the 512-bit path.
            for (; x + (uint)Vector128<byte>.Count <= length; x += (uint)Vector128<byte>.Count)
            {
                Vector128<uint> pixels0 = Vector128.ShiftRightLogical(Vector128.LoadUnsafe(ref source, x), 24);
                Vector128<uint> pixels1 = Vector128.ShiftRightLogical(Vector128.LoadUnsafe(ref source, x + 4), 24);
                Vector128<uint> pixels2 = Vector128.ShiftRightLogical(Vector128.LoadUnsafe(ref source, x + 8), 24);
                Vector128<uint> pixels3 = Vector128.ShiftRightLogical(Vector128.LoadUnsafe(ref source, x + 12), 24);
                Vector128<byte> values = Vector128.Narrow(Vector128.Narrow(pixels0, pixels1), Vector128.Narrow(pixels2, pixels3));
                values.StoreUnsafe(ref destination, x);
                vectorAnd &= values;
            }

            if (vectorAnd != Vector128<byte>.AllBitsSet)
            {
                alphaAnd = 0;
            }
        }

        // Finish a partial vector, or the entire row when hardware acceleration is unavailable.
        for (; x < length; x++)
        {
            byte value = (byte)(Unsafe.Add(ref source, x) >> 24);
            Unsafe.Add(ref destination, x) = value;
            alphaAnd &= value;
        }

        return alphaAnd == byte.MaxValue;
    }

    /// <summary>
    /// Stores each alpha value in the green channel of a packed BGRA pixel. The other channels are zero.
    /// </summary>
    /// <param name="alpha">The source alpha values.</param>
    /// <param name="bgra">The destination packed BGRA pixels. It has at least the length of <paramref name="alpha"/>.</param>
    public static void DispatchAlphaToGreen(ReadOnlySpan<byte> alpha, Span<uint> bgra)
    {
        // A packed BGRA pixel has green in bits 8..15, so each destination value is alpha << 8.
        ref byte source = ref MemoryMarshal.GetReference(alpha);
        ref uint destination = ref MemoryMarshal.GetReference(bgra);
        nuint length = (uint)alpha.Length;
        nuint x = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            // One load gives 64 alpha values. The first widen gives two registers of 32 ushort lanes.
            // A left shift by 8 moves each value to the green byte; then the second widen gives four registers of 16 uint lanes.
            // Widen keeps lane order, so destination value i is pixel x + i.
            for (; x + (uint)Vector512<byte>.Count <= length; x += (uint)Vector512<byte>.Count)
            {
                (Vector512<ushort> lower, Vector512<ushort> upper) = Vector512.Widen(Vector512.LoadUnsafe(ref source, x));
                (Vector512<uint> pixels0, Vector512<uint> pixels1) = Vector512.Widen(Vector512.ShiftLeft(lower, 8));
                (Vector512<uint> pixels2, Vector512<uint> pixels3) = Vector512.Widen(Vector512.ShiftLeft(upper, 8));
                pixels0.StoreUnsafe(ref destination, x);
                pixels1.StoreUnsafe(ref destination, x + 16);
                pixels2.StoreUnsafe(ref destination, x + 32);
                pixels3.StoreUnsafe(ref destination, x + 48);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            // One load gives 32 alpha values, with the same lane layout as the 512-bit path.
            for (; x + (uint)Vector256<byte>.Count <= length; x += (uint)Vector256<byte>.Count)
            {
                (Vector256<ushort> lower, Vector256<ushort> upper) = Vector256.Widen(Vector256.LoadUnsafe(ref source, x));
                (Vector256<uint> pixels0, Vector256<uint> pixels1) = Vector256.Widen(Vector256.ShiftLeft(lower, 8));
                (Vector256<uint> pixels2, Vector256<uint> pixels3) = Vector256.Widen(Vector256.ShiftLeft(upper, 8));
                pixels0.StoreUnsafe(ref destination, x);
                pixels1.StoreUnsafe(ref destination, x + 8);
                pixels2.StoreUnsafe(ref destination, x + 16);
                pixels3.StoreUnsafe(ref destination, x + 24);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            // One load gives 16 alpha values, with the same lane layout as the 512-bit path.
            for (; x + (uint)Vector128<byte>.Count <= length; x += (uint)Vector128<byte>.Count)
            {
                (Vector128<ushort> lower, Vector128<ushort> upper) = Vector128.Widen(Vector128.LoadUnsafe(ref source, x));
                (Vector128<uint> pixels0, Vector128<uint> pixels1) = Vector128.Widen(Vector128.ShiftLeft(lower, 8));
                (Vector128<uint> pixels2, Vector128<uint> pixels3) = Vector128.Widen(Vector128.ShiftLeft(upper, 8));
                pixels0.StoreUnsafe(ref destination, x);
                pixels1.StoreUnsafe(ref destination, x + 4);
                pixels2.StoreUnsafe(ref destination, x + 8);
                pixels3.StoreUnsafe(ref destination, x + 12);
            }
        }

        // Finish a partial vector, or all values when hardware acceleration is unavailable.
        for (; x < length; x++)
        {
            Unsafe.Add(ref destination, x) = (uint)Unsafe.Add(ref source, x) << 8;
        }
    }
}
