// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles.Companding;

namespace SixLabors.ImageSharp.PixelFormats.Operations;

/// <content>
/// Reads and writes adjacent color and alpha fields in an unsigned word.
/// </content>
internal static partial class PixelOperations
{
    /// <summary>
    /// Writes one pixel using the masks and shifts of the storage layout.
    /// </summary>
    /// <typeparam name="TPixel">The component widths and positions.</typeparam>
    /// <typeparam name="TCurve">The curve for straight RGB.</typeparam>
    /// <param name="source">One RGBA vector.</param>
    /// <returns>The packed pixel.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint PackBitFields<TPixel, TCurve>(Vector4 source)
        where TPixel : unmanaged, IPixel<TPixel>
        where TCurve : CompandingUtilities.ICompandingCurve
    {
        // Bound the input before compression. The curve can round a color just above one.
        Vector4 value = ColorNumerics.ClampToFinite(source, Vector4.Zero, Vector4.One);
        Vector4 compressed = new(
            MathF.Min(TCurve.Compress(value.X), 1F),
            MathF.Min(TCurve.Compress(value.Y), 1F),
            MathF.Min(TCurve.Compress(value.Z), 1F),
            value.W);

        Vector4 channels = Vector4.Round(compressed * PackedFields<TPixel>.ChannelMaxima);
        uint packed = ((uint)channels.X << PackedFields<TPixel>.RedShift) |
            ((uint)channels.Y << PackedFields<TPixel>.GreenShift) |
            ((uint)channels.Z << PackedFields<TPixel>.BlueShift);

        if (PackedFields<TPixel>.HasAlpha)
        {
            packed |= (uint)channels.W << PackedFields<TPixel>.AlphaShift;
        }

        return packed;
    }

    /// <summary>
    /// Loads 16 packed words into 16 unsigned lanes in source order.
    /// </summary>
    /// <typeparam name="TWord">The unsigned 16-bit or 32-bit storage word.</typeparam>
    /// <param name="source">The first source word.</param>
    /// <param name="offset">The index of the first pixel in this group.</param>
    /// <param name="value">One packed pixel per lane.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void LoadPacked<TWord>(ref TWord source, nuint offset, out Vector512<uint> value)
        where TWord : unmanaged
    {
        // Read only the words in this group. Widening adds zero bits above each 16-bit word.
        if (Unsafe.SizeOf<TWord>() == sizeof(ushort))
        {
            Vector256<ushort> words = Vector256.LoadUnsafe(ref Unsafe.As<TWord, ushort>(ref source), offset);
            value = Vector512.WidenLower(words.ToVector512());
            return;
        }

        value = Vector512.LoadUnsafe(ref Unsafe.As<TWord, uint>(ref source), offset);
    }

    /// <summary>
    /// Loads 8 packed words into 8 unsigned lanes in source order.
    /// </summary>
    /// <typeparam name="TWord">The unsigned 16-bit or 32-bit storage word.</typeparam>
    /// <param name="source">The first source word.</param>
    /// <param name="offset">The index of the first pixel in this group.</param>
    /// <param name="value">One packed pixel per lane.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void LoadPacked<TWord>(ref TWord source, nuint offset, out Vector256<uint> value)
        where TWord : unmanaged
    {
        // Read only the words in this group. Widening adds zero bits above each 16-bit word.
        if (Unsafe.SizeOf<TWord>() == sizeof(ushort))
        {
            Vector128<ushort> words = Vector128.LoadUnsafe(ref Unsafe.As<TWord, ushort>(ref source), offset);
            value = Vector256.WidenLower(words.ToVector256());
            return;
        }

        value = Vector256.LoadUnsafe(ref Unsafe.As<TWord, uint>(ref source), offset);
    }

    /// <summary>
    /// Loads 4 packed words into 4 unsigned lanes in source order.
    /// </summary>
    /// <typeparam name="TWord">The unsigned 16-bit or 32-bit storage word.</typeparam>
    /// <param name="source">The first source word.</param>
    /// <param name="offset">The index of the first pixel in this group.</param>
    /// <param name="value">One packed pixel per lane.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void LoadPacked<TWord>(ref TWord source, nuint offset, out Vector128<uint> value)
        where TWord : unmanaged
    {
        // Read only the words in this group. Widening adds zero bits above each 16-bit word.
        if (Unsafe.SizeOf<TWord>() == sizeof(ushort))
        {
            Vector64<ushort> words = Vector64.LoadUnsafe(ref Unsafe.As<TWord, ushort>(ref source), offset);
            value = Vector128.WidenLower(words.ToVector128());
            return;
        }

        value = Vector128.LoadUnsafe(ref Unsafe.As<TWord, uint>(ref source), offset);
    }

    /// <summary>
    /// Stores 16 packed pixels in lane order.
    /// </summary>
    /// <typeparam name="TWord">The unsigned 16-bit or 32-bit storage word.</typeparam>
    /// <param name="packed">One packed pixel per lane.</param>
    /// <param name="destination">The first destination word.</param>
    /// <param name="offset">The index of the first pixel in this group.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StorePacked<TWord>(Vector512<uint> packed, ref TWord destination, nuint offset)
        where TWord : unmanaged
    {
        // The fields fit the storage word. Drop only the unused high bits of each lane.
        if (Unsafe.SizeOf<TWord>() == sizeof(ushort))
        {
            Vector256.Narrow(packed.GetLower(), packed.GetUpper()).StoreUnsafe(ref Unsafe.As<TWord, ushort>(ref destination), offset);
            return;
        }

        packed.StoreUnsafe(ref Unsafe.As<TWord, uint>(ref destination), offset);
    }

    /// <summary>
    /// Stores 8 packed pixels in lane order.
    /// </summary>
    /// <typeparam name="TWord">The unsigned 16-bit or 32-bit storage word.</typeparam>
    /// <param name="packed">One packed pixel per lane.</param>
    /// <param name="destination">The first destination word.</param>
    /// <param name="offset">The index of the first pixel in this group.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StorePacked<TWord>(Vector256<uint> packed, ref TWord destination, nuint offset)
        where TWord : unmanaged
    {
        // The fields fit the storage word. Drop only the unused high bits of each lane.
        if (Unsafe.SizeOf<TWord>() == sizeof(ushort))
        {
            Vector128.Narrow(packed.GetLower(), packed.GetUpper()).StoreUnsafe(ref Unsafe.As<TWord, ushort>(ref destination), offset);
            return;
        }

        packed.StoreUnsafe(ref Unsafe.As<TWord, uint>(ref destination), offset);
    }

    /// <summary>
    /// Stores 4 packed pixels in lane order.
    /// </summary>
    /// <typeparam name="TWord">The unsigned 16-bit or 32-bit storage word.</typeparam>
    /// <param name="packed">One packed pixel per lane.</param>
    /// <param name="destination">The first destination word.</param>
    /// <param name="offset">The index of the first pixel in this group.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StorePacked<TWord>(Vector128<uint> packed, ref TWord destination, nuint offset)
        where TWord : unmanaged
    {
        // The fields fit the storage word. Drop only the unused high bits of each lane.
        if (Unsafe.SizeOf<TWord>() == sizeof(ushort))
        {
            Vector128.Narrow(packed, Vector128<uint>.Zero).GetLower().StoreUnsafe(ref Unsafe.As<TWord, ushort>(ref destination), offset);
            return;
        }

        packed.StoreUnsafe(ref Unsafe.As<TWord, uint>(ref destination), offset);
    }

    /// <summary>
    /// Gets the bit positions and unsigned maxima for a packed RGB or BGR pixel.
    /// </summary>
    /// <typeparam name="TPixel">The pixel that selected the packed operations.</typeparam>
    public static class PackedFields<TPixel>
        where TPixel : unmanaged, IPixel<TPixel>
    {
        public static readonly int RedShift;
        public static readonly int GreenShift;
        public static readonly int BlueShift;
        public static readonly int AlphaShift;

        public static readonly uint RedMask;
        public static readonly uint GreenMask;
        public static readonly uint BlueMask;
        public static readonly uint AlphaMask;

        public static readonly Vector4 ChannelMaxima;
        public static readonly Vector4 ChannelDivisors;

        public static readonly bool HasAlpha;

        /// <summary>
        /// Initializes static members of the <see cref="PackedFields{TPixel}"/> class.
        /// </summary>
        static PackedFields()
        {
            // The packed kernels also accept byte pixels. Each byte then occupies one eight-bit field.
            PixelComponentInfo components = PixelOperations<TPixel>.PixelInfo.ComponentInfo!.Value;

            // The first field starts at bit zero. The widths of all preceding fields give the shift for each subsequent field.
            // The field name selects the RGBA channel, so the same code accepts different storage orders.
            int shift = 0;
            for (int i = 0; i < components.ComponentCount; i++)
            {
                // Each packed color scale supports up to ten bits. The last field must fit in the word.
                int bits = components.GetComponentPrecision(i);
                if (bits is < 1 or > 10 || shift + bits > Unsafe.SizeOf<TPixel>() * 8)
                {
                    throw new InvalidOperationException("Each field must use one to ten bits and fit in the packed pixel.");
                }

                uint mask = (1U << bits) - 1;
                switch (components.GetComponentType(i))
                {
                    case PixelColorType.Red:
                        RedShift = shift;
                        RedMask = mask;
                        break;
                    case PixelColorType.Green:
                        GreenShift = shift;
                        GreenMask = mask;
                        break;
                    case PixelColorType.Blue:
                        BlueShift = shift;
                        BlueMask = mask;
                        break;
                    case PixelColorType.Alpha:
                        AlphaShift = shift;
                        AlphaMask = mask;
                        break;
                    default:
                        throw new InvalidOperationException("A packed field must store red, green, blue or alpha.");
                }

                shift += bits;
            }

            // A missing color has a zero mask and a divisor of one. This gives zero without division by zero.
            // A missing alpha has a maximum and a divisor of one, so the reader returns full opacity.
            HasAlpha = AlphaMask != 0;
            ChannelMaxima = new Vector4(RedMask, GreenMask, BlueMask, HasAlpha ? AlphaMask : 1U);
            ChannelDivisors = Vector4.Max(ChannelMaxima, Vector4.One);
        }
    }
}
