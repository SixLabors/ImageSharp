// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Converters;

/// <content>
/// Expands and packs integer fields without reducing component precision between operations.
/// </content>
internal static partial class PixelConverter
{
    /// <summary>
    /// Expands each packed field to the full 32-bit range. An intermediate byte can cause a second rounding error.
    /// </summary>
    /// <typeparam name="TWord">The unsigned storage word.</typeparam>
    /// <typeparam name="TPixel">The field positions and masks.</typeparam>
    /// <param name="packed">The first packed pixel.</param>
    /// <param name="destination">The expanded components.</param>
    public static void ReadFields<TWord, TPixel>(ref TWord packed, Span<InlineArray4<uint>> destination)
        where TWord : unmanaged, IBinaryInteger<TWord>, IUnsignedNumber<TWord>
        where TPixel : unmanaged, IPixel<TPixel>
    {
        ref float target = ref Unsafe.As<InlineArray4<uint>, float>(ref MemoryMarshal.GetReference(destination));
        int count = destination.Length;
        int i = 0;

        // Each lane starts with one packed pixel. Each field becomes a separate plane of 32-bit codes.
        // The interleave operation moves the bits through float registers without numeric conversion. Each output pixel occupies four slots.
        if (Vector512.IsHardwareAccelerated)
        {
            for (; i <= count - Vector512<uint>.Count; i += Vector512<uint>.Count)
            {
                LoadPacked(ref packed, (nuint)i, out Vector512<uint> value);
                Vector512<uint> r = ExpandField(value >>> PackedFields<TPixel>.RedShift, PackedFields<TPixel>.RedMask);
                Vector512<uint> g = ExpandField(value >>> PackedFields<TPixel>.GreenShift, PackedFields<TPixel>.GreenMask);
                Vector512<uint> b = ExpandField(value >>> PackedFields<TPixel>.BlueShift, PackedFields<TPixel>.BlueMask);
                Vector512<uint> a = PackedFields<TPixel>.HasAlpha
                    ? ExpandField(value >>> PackedFields<TPixel>.AlphaShift, PackedFields<TPixel>.AlphaMask)
                    : Vector512<uint>.AllBitsSet;

                SimdUtils.Interleave4(r.AsSingle(), g.AsSingle(), b.AsSingle(), a.AsSingle(), ref Unsafe.Add(ref target, i * 4));
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            for (; i <= count - Vector256<uint>.Count; i += Vector256<uint>.Count)
            {
                LoadPacked(ref packed, (nuint)i, out Vector256<uint> value);
                Vector256<uint> r = ExpandField(value >>> PackedFields<TPixel>.RedShift, PackedFields<TPixel>.RedMask);
                Vector256<uint> g = ExpandField(value >>> PackedFields<TPixel>.GreenShift, PackedFields<TPixel>.GreenMask);
                Vector256<uint> b = ExpandField(value >>> PackedFields<TPixel>.BlueShift, PackedFields<TPixel>.BlueMask);
                Vector256<uint> a = PackedFields<TPixel>.HasAlpha
                    ? ExpandField(value >>> PackedFields<TPixel>.AlphaShift, PackedFields<TPixel>.AlphaMask)
                    : Vector256<uint>.AllBitsSet;

                SimdUtils.Interleave4(r.AsSingle(), g.AsSingle(), b.AsSingle(), a.AsSingle(), ref Unsafe.Add(ref target, i * 4));
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; i <= count - Vector128<uint>.Count; i += Vector128<uint>.Count)
            {
                LoadPacked(ref packed, (nuint)i, out Vector128<uint> value);
                Vector128<uint> r = ExpandField(value >>> PackedFields<TPixel>.RedShift, PackedFields<TPixel>.RedMask);
                Vector128<uint> g = ExpandField(value >>> PackedFields<TPixel>.GreenShift, PackedFields<TPixel>.GreenMask);
                Vector128<uint> b = ExpandField(value >>> PackedFields<TPixel>.BlueShift, PackedFields<TPixel>.BlueMask);
                Vector128<uint> a = PackedFields<TPixel>.HasAlpha
                    ? ExpandField(value >>> PackedFields<TPixel>.AlphaShift, PackedFields<TPixel>.AlphaMask)
                    : Vector128<uint>.AllBitsSet;

                SimdUtils.Interleave4(r.AsSingle(), g.AsSingle(), b.AsSingle(), a.AsSingle(), ref Unsafe.Add(ref target, i * 4));
            }
        }

        for (; i < count; i++)
        {
            uint value = uint.CreateTruncating(Unsafe.Add(ref packed, i));
            destination[i] = ReadFields<TPixel>(value);
        }
    }

    /// <summary>
    /// Expands each field directly to 32 bits for one pixel or a row remainder.
    /// </summary>
    /// <typeparam name="TPixel">The field positions and masks.</typeparam>
    /// <param name="value">The stored bits.</param>
    /// <returns>The four unsigned component codes. Missing alpha is opaque.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static InlineArray4<uint> ReadFields<TPixel>(uint value)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Extract each code before scaling it. A missing alpha field means opaque.
        uint r = (value >> PackedFields<TPixel>.RedShift) & PackedFields<TPixel>.RedMask;
        uint g = (value >> PackedFields<TPixel>.GreenShift) & PackedFields<TPixel>.GreenMask;
        uint b = (value >> PackedFields<TPixel>.BlueShift) & PackedFields<TPixel>.BlueMask;
        uint a = (value >> PackedFields<TPixel>.AlphaShift) & PackedFields<TPixel>.AlphaMask;

        InlineArray4<uint> codes = default;
        codes[0] = ColorNumerics.ScaleUnorm(r, (uint)PackedFields<TPixel>.ChannelDivisors.X, uint.MaxValue);
        codes[1] = ColorNumerics.ScaleUnorm(g, (uint)PackedFields<TPixel>.ChannelDivisors.Y, uint.MaxValue);
        codes[2] = ColorNumerics.ScaleUnorm(b, (uint)PackedFields<TPixel>.ChannelDivisors.Z, uint.MaxValue);
        codes[3] = PackedFields<TPixel>.HasAlpha ? ColorNumerics.ScaleUnorm(a, PackedFields<TPixel>.AlphaMask, uint.MaxValue) : uint.MaxValue;
        return codes;
    }

    /// <summary>
    /// Expands a right-aligned field to the full unsigned range.
    /// </summary>
    /// <param name="value">The shifted pixels.</param>
    /// <param name="mask">The unshifted field mask.</param>
    /// <returns>One unsigned component per lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<uint> ExpandField(Vector512<uint> value, uint mask)
    {
        if (mask == 0)
        {
            return Vector512<uint>.Zero;
        }

        // For a field maximum m, write uint.MaxValue as q * m + r. The product of the code and q fits in 32 bits.
        // Only the term code * r / m needs rounding. A zero remainder makes the expansion exact.
        value &= Vector512.Create(mask);
        Vector512<uint> whole = value * (uint.MaxValue / mask);
        return uint.MaxValue % mask == 0 ? whole : whole + ScaleUnorm(value, mask, uint.MaxValue % mask);
    }

    /// <inheritdoc cref="ExpandField(Vector512{uint}, uint)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<uint> ExpandField(Vector256<uint> value, uint mask)
    {
        if (mask == 0)
        {
            return Vector256<uint>.Zero;
        }

        value &= Vector256.Create(mask);
        Vector256<uint> whole = value * (uint.MaxValue / mask);
        return uint.MaxValue % mask == 0 ? whole : whole + ScaleUnorm(value, mask, uint.MaxValue % mask);
    }

    /// <inheritdoc cref="ExpandField(Vector512{uint}, uint)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> ExpandField(Vector128<uint> value, uint mask)
    {
        if (mask == 0)
        {
            return Vector128<uint>.Zero;
        }

        value &= Vector128.Create(mask);
        Vector128<uint> whole = value * (uint.MaxValue / mask);
        return uint.MaxValue % mask == 0 ? whole : whole + ScaleUnorm(value, mask, uint.MaxValue % mask);
    }

    /// <summary>
    /// Scales wide RGB or RGBA to the target fields without an intermediate rounding step.
    /// </summary>
    /// <typeparam name="TWord">The storage word.</typeparam>
    /// <typeparam name="TPixel">The field positions and masks.</typeparam>
    /// <param name="source">The original RGBA codes.</param>
    /// <param name="fields">The first destination word.</param>
    /// <param name="associated">Whether the source RGB includes alpha.</param>
    public static void PackWideFields<TWord, TPixel>(ReadOnlySpan<InlineArray4<uint>> source, ref TWord fields, bool associated)
        where TWord : unmanaged, IBinaryInteger<TWord>, IUnsignedNumber<TWord>
        where TPixel : unmanaged, IPixel<TPixel>
    {
        ReadOnlySpan<Vector4> input = MemoryMarshal.Cast<InlineArray4<uint>, Vector4>(source);
        int count = source.Length;
        int i = 0;

        // Each plane contains one code per pixel. The field mask sets the destination maximum for that component.
        // After the shifts, each field occupies a separate set of bits in the lane. The final store keeps only the destination word.
        if (Vector512.IsHardwareAccelerated)
        {
            for (; i <= count - Vector512<uint>.Count; i += Vector512<uint>.Count)
            {
                LoadWide(input, i, out Vector512<uint> r, out Vector512<uint> g, out Vector512<uint> b, out Vector512<uint> a);
                Vector512<uint> packed = (ScaleChannel(r, a, Vector512.Create(PackedFields<TPixel>.RedMask), associated) << PackedFields<TPixel>.RedShift) |
                    (ScaleChannel(g, a, Vector512.Create(PackedFields<TPixel>.GreenMask), associated) << PackedFields<TPixel>.GreenShift) |
                    (ScaleChannel(b, a, Vector512.Create(PackedFields<TPixel>.BlueMask), associated) << PackedFields<TPixel>.BlueShift);

                if (PackedFields<TPixel>.HasAlpha)
                {
                    packed |= ScaleWide(a, Vector512.Create(PackedFields<TPixel>.AlphaMask)) << PackedFields<TPixel>.AlphaShift;
                }

                StorePacked(packed, ref fields, (nuint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            for (; i <= count - Vector256<uint>.Count; i += Vector256<uint>.Count)
            {
                LoadWide(input, i, out Vector256<uint> r, out Vector256<uint> g, out Vector256<uint> b, out Vector256<uint> a);
                Vector256<uint> packed = (ScaleChannel(r, a, Vector256.Create(PackedFields<TPixel>.RedMask), associated) << PackedFields<TPixel>.RedShift) |
                    (ScaleChannel(g, a, Vector256.Create(PackedFields<TPixel>.GreenMask), associated) << PackedFields<TPixel>.GreenShift) |
                    (ScaleChannel(b, a, Vector256.Create(PackedFields<TPixel>.BlueMask), associated) << PackedFields<TPixel>.BlueShift);

                if (PackedFields<TPixel>.HasAlpha)
                {
                    packed |= ScaleWide(a, Vector256.Create(PackedFields<TPixel>.AlphaMask)) << PackedFields<TPixel>.AlphaShift;
                }

                StorePacked(packed, ref fields, (nuint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; i <= count - Vector128<uint>.Count; i += Vector128<uint>.Count)
            {
                LoadWide(input, i, out Vector128<uint> r, out Vector128<uint> g, out Vector128<uint> b, out Vector128<uint> a);
                Vector128<uint> packed = (ScaleChannel(r, a, Vector128.Create(PackedFields<TPixel>.RedMask), associated) << PackedFields<TPixel>.RedShift) |
                    (ScaleChannel(g, a, Vector128.Create(PackedFields<TPixel>.GreenMask), associated) << PackedFields<TPixel>.GreenShift) |
                    (ScaleChannel(b, a, Vector128.Create(PackedFields<TPixel>.BlueMask), associated) << PackedFields<TPixel>.BlueShift);

                if (PackedFields<TPixel>.HasAlpha)
                {
                    packed |= ScaleWide(a, Vector128.Create(PackedFields<TPixel>.AlphaMask)) << PackedFields<TPixel>.AlphaShift;
                }

                StorePacked(packed, ref fields, (nuint)i);
            }
        }

        // A partial group has the same masks and the same alpha divisor.
        // Round the ratio to each field width before shifting it into place.
        for (; i < count; i++)
        {
            Unsafe.Add(ref fields, i) = TWord.CreateTruncating(PackWideFields<TPixel>(source[i], associated));
        }
    }

    /// <summary>
    /// Rounds one pixel to the precision of each field before combining the bits.
    /// </summary>
    /// <typeparam name="TPixel">The field positions and masks.</typeparam>
    /// <param name="pixel">The expanded RGBA codes.</param>
    /// <param name="associated">Whether RGB includes alpha.</param>
    /// <returns>The packed bits for the storage operation.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint PackWideFields<TPixel>(InlineArray4<uint> pixel, bool associated)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        uint packed = (ScaleChannel(pixel[0], pixel[3], PackedFields<TPixel>.RedMask, associated) << PackedFields<TPixel>.RedShift) |
            (ScaleChannel(pixel[1], pixel[3], PackedFields<TPixel>.GreenMask, associated) << PackedFields<TPixel>.GreenShift) |
            (ScaleChannel(pixel[2], pixel[3], PackedFields<TPixel>.BlueMask, associated) << PackedFields<TPixel>.BlueShift);

        if (PackedFields<TPixel>.HasAlpha)
        {
            packed |= ColorNumerics.ScaleUnorm(pixel[3], uint.MaxValue, PackedFields<TPixel>.AlphaMask) << PackedFields<TPixel>.AlphaShift;
        }

        return packed;
    }
}
