// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Converters;

/// <content>
/// Scales unsigned color components to the final alpha precision.
/// </content>
internal static partial class PixelConverter
{
    /// <summary>
    /// Scales one color code to the destination range. For an associated source, the high word contains the original 16-bit code.
    /// For an associated byte, that word contains two copies of the byte. The ratio to alpha stays the same.
    /// </summary>
    /// <param name="value">The source color code.</param>
    /// <param name="alpha">The source alpha code.</param>
    /// <param name="maximum">The largest destination code.</param>
    /// <param name="associated">Whether alpha is the divisor for the source color.</param>
    /// <returns>The rounded destination code.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ScaleChannel(uint value, uint alpha, uint maximum, bool associated)
        => associated
            ? ColorNumerics.Unassociate((ushort)(value >> 16), (ushort)(alpha >> 16), maximum)
            : ColorNumerics.ScaleUnorm(value, uint.MaxValue, maximum);

    /// <inheritdoc cref="ScaleChannel(uint, uint, uint, bool)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<uint> ScaleChannel(Vector512<uint> value, Vector512<uint> alpha, Vector512<uint> maximum, bool associated)
    {
        if (!associated)
        {
            return ScaleWide(value, maximum);
        }

        // For zero alpha, division by 65535 preserves the stored color fraction.
        // Otherwise the original alpha is the divisor. A color code greater than the divisor maps to the destination maximum.
        Vector512<uint> divisor = alpha >>> 16;
        divisor = Vector512.ConditionalSelect(Vector512.Equals(divisor, Vector512<uint>.Zero), Vector512.Create((uint)ushort.MaxValue), divisor);
        value = Vector512.Min(value >>> 16, divisor);

        // A 16-bit code times a 32-bit maximum needs up to 48 bits. A double represents this product exactly.
        // Each half of the register supplies one group of doubles. Round each quotient to the nearest integer with ties to even.
        (Vector512<ulong> low, Vector512<ulong> high) = Vector512.Widen(value);
        (Vector512<ulong> lowMax, Vector512<ulong> highMax) = Vector512.Widen(maximum);
        (Vector512<ulong> lowDivisor, Vector512<ulong> highDivisor) = Vector512.Widen(divisor);
        Vector512<double> first = Vector512.ConvertToDouble(low.AsInt64()) * Vector512.ConvertToDouble(lowMax.AsInt64());
        Vector512<double> last = Vector512.ConvertToDouble(high.AsInt64()) * Vector512.ConvertToDouble(highMax.AsInt64());
        first = Vector512.Round(first / Vector512.ConvertToDouble(lowDivisor.AsInt64()));
        last = Vector512.Round(last / Vector512.ConvertToDouble(highDivisor.AsInt64()));
        return Vector512.Narrow(Vector512.ConvertToInt64(first).AsUInt64(), Vector512.ConvertToInt64(last).AsUInt64());
    }

    /// <inheritdoc cref="ScaleChannel(uint, uint, uint, bool)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<uint> ScaleChannel(Vector256<uint> value, Vector256<uint> alpha, Vector256<uint> maximum, bool associated)
    {
        if (!associated)
        {
            return ScaleWide(value, maximum);
        }

        // For zero alpha, division by 65535 preserves the stored color fraction.
        // Otherwise the original alpha is the divisor. A color code greater than the divisor maps to the destination maximum.
        Vector256<uint> divisor = alpha >>> 16;
        divisor = Vector256.ConditionalSelect(Vector256.Equals(divisor, Vector256<uint>.Zero), Vector256.Create((uint)ushort.MaxValue), divisor);
        value = Vector256.Min(value >>> 16, divisor);

        // A 16-bit code times a 32-bit maximum needs up to 48 bits. A double represents this product exactly.
        // Each half of the register supplies one group of doubles. Round each quotient to the nearest integer with ties to even.
        (Vector256<ulong> low, Vector256<ulong> high) = Vector256.Widen(value);
        (Vector256<ulong> lowMax, Vector256<ulong> highMax) = Vector256.Widen(maximum);
        (Vector256<ulong> lowDivisor, Vector256<ulong> highDivisor) = Vector256.Widen(divisor);
        Vector256<double> first = Vector256.ConvertToDouble(low.AsInt64()) * Vector256.ConvertToDouble(lowMax.AsInt64());
        Vector256<double> last = Vector256.ConvertToDouble(high.AsInt64()) * Vector256.ConvertToDouble(highMax.AsInt64());
        first = Vector256.Round(first / Vector256.ConvertToDouble(lowDivisor.AsInt64()));
        last = Vector256.Round(last / Vector256.ConvertToDouble(highDivisor.AsInt64()));
        return Vector256.Narrow(Vector256.ConvertToInt64(first).AsUInt64(), Vector256.ConvertToInt64(last).AsUInt64());
    }

    /// <inheritdoc cref="ScaleChannel(uint, uint, uint, bool)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> ScaleChannel(Vector128<uint> value, Vector128<uint> alpha, Vector128<uint> maximum, bool associated)
    {
        if (!associated)
        {
            return ScaleWide(value, maximum);
        }

        // For zero alpha, division by 65535 preserves the stored color fraction.
        // Otherwise the original alpha is the divisor. A color code greater than the divisor maps to the destination maximum.
        Vector128<uint> divisor = alpha >>> 16;
        divisor = Vector128.ConditionalSelect(Vector128.Equals(divisor, Vector128<uint>.Zero), Vector128.Create((uint)ushort.MaxValue), divisor);
        value = Vector128.Min(value >>> 16, divisor);

        // A 16-bit code times a 32-bit maximum needs up to 48 bits. A double represents this product exactly.
        // Each half of the register supplies one group of doubles. Round each quotient to the nearest integer with ties to even.
        (Vector128<ulong> low, Vector128<ulong> high) = Vector128.Widen(value);
        (Vector128<ulong> lowMax, Vector128<ulong> highMax) = Vector128.Widen(maximum);
        (Vector128<ulong> lowDivisor, Vector128<ulong> highDivisor) = Vector128.Widen(divisor);
        Vector128<double> first = Vector128.ConvertToDouble(low.AsInt64()) * Vector128.ConvertToDouble(lowMax.AsInt64());
        Vector128<double> last = Vector128.ConvertToDouble(high.AsInt64()) * Vector128.ConvertToDouble(highMax.AsInt64());
        first = Vector128.Round(first / Vector128.ConvertToDouble(lowDivisor.AsInt64()));
        last = Vector128.Round(last / Vector128.ConvertToDouble(highDivisor.AsInt64()));
        return Vector128.Narrow(Vector128.ConvertToInt64(first).AsUInt64(), Vector128.ConvertToInt64(last).AsUInt64());
    }

    /// <summary>
    /// Converts RGBA codes to straight or associated components. For associated output, the rounded alpha code sets the upper limit for RGB.
    /// </summary>
    /// <typeparam name="TComponent">The unsigned byte, word or 32-bit destination component.</typeparam>
    /// <param name="source">The original unsigned components in RGBA order.</param>
    /// <param name="destination">Four destination components per pixel, in RGBA order.</param>
    /// <param name="sourceAssociated">Whether the source stores associated RGB.</param>
    /// <param name="destinationAssociated">Whether the destination stores associated RGB.</param>
    public static void ScalePixels<TComponent>(
        ReadOnlySpan<InlineArray4<uint>> source,
        Span<TComponent> destination,
        bool sourceAssociated,
        bool destinationAssociated)
        where TComponent : unmanaged, IUnsignedNumber<TComponent>, IMinMaxValue<TComponent>
    {
        // The destination component sets both the numeric range and the store width.
        uint maximum = uint.CreateTruncating(TComponent.MaxValue);
        ReadOnlySpan<Vector4> input = MemoryMarshal.Cast<InlineArray4<uint>, Vector4>(source);
        ref uint output = ref Unsafe.As<TComponent, uint>(ref MemoryMarshal.GetReference(destination));
        int i = 0;

        // The destination can start at the first source byte. Each load reads all four planes before the first store.
        // The output occupies at most as many bytes as the input, so the stores cannot overwrite unread pixels.
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<uint> range = Vector512.Create(maximum);
            for (; i <= source.Length - Vector512<uint>.Count; i += Vector512<uint>.Count)
            {
                LoadWide(input, i, out Vector512<uint> r, out Vector512<uint> g, out Vector512<uint> b, out Vector512<uint> a);
                Vector512<uint> alpha = maximum == uint.MaxValue ? a : ScaleWide(a, range);
                Vector512<uint> limit = destinationAssociated ? alpha : range;
                r = ScaleChannel(r, a, limit, sourceAssociated);
                g = ScaleChannel(g, a, limit, sourceAssociated);
                b = ScaleChannel(b, a, limit, sourceAssociated);

                // Pack one pixel per lane for bytes. For words, interleave the RG
                // and BA pairs. Full precision retains four lanes per pixel.
                if (maximum == byte.MaxValue)
                {
                    (r | (g << 8) | (b << 16) | (alpha << 24)).StoreUnsafe(ref output, (nuint)i);
                }
                else if (maximum == ushort.MaxValue)
                {
                    SimdUtils.Interleave2(
                        (r | (g << 16)).AsInt32(),
                        (b | (alpha << 16)).AsInt32(),
                        ref Unsafe.As<uint, int>(ref Unsafe.Add(ref output, i * 2)));
                }
                else
                {
                    SimdUtils.Interleave4(
                        r.AsSingle(),
                        g.AsSingle(),
                        b.AsSingle(),
                        alpha.AsSingle(),
                        ref Unsafe.As<uint, float>(ref Unsafe.Add(ref output, i * 4)));
                }
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<uint> range = Vector256.Create(maximum);
            for (; i <= source.Length - Vector256<uint>.Count; i += Vector256<uint>.Count)
            {
                LoadWide(input, i, out Vector256<uint> r, out Vector256<uint> g, out Vector256<uint> b, out Vector256<uint> a);
                Vector256<uint> alpha = maximum == uint.MaxValue ? a : ScaleWide(a, range);
                Vector256<uint> limit = destinationAssociated ? alpha : range;
                r = ScaleChannel(r, a, limit, sourceAssociated);
                g = ScaleChannel(g, a, limit, sourceAssociated);
                b = ScaleChannel(b, a, limit, sourceAssociated);

                // Pack one pixel per lane for bytes. For words, interleave the RG
                // and BA pairs. Full precision retains four lanes per pixel.
                if (maximum == byte.MaxValue)
                {
                    (r | (g << 8) | (b << 16) | (alpha << 24)).StoreUnsafe(ref output, (nuint)i);
                }
                else if (maximum == ushort.MaxValue)
                {
                    SimdUtils.Interleave2(
                        (r | (g << 16)).AsInt32(),
                        (b | (alpha << 16)).AsInt32(),
                        ref Unsafe.As<uint, int>(ref Unsafe.Add(ref output, i * 2)));
                }
                else
                {
                    SimdUtils.Interleave4(
                        r.AsSingle(),
                        g.AsSingle(),
                        b.AsSingle(),
                        alpha.AsSingle(),
                        ref Unsafe.As<uint, float>(ref Unsafe.Add(ref output, i * 4)));
                }
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<uint> range = Vector128.Create(maximum);
            for (; i <= source.Length - Vector128<uint>.Count; i += Vector128<uint>.Count)
            {
                LoadWide(input, i, out Vector128<uint> r, out Vector128<uint> g, out Vector128<uint> b, out Vector128<uint> a);
                Vector128<uint> alpha = maximum == uint.MaxValue ? a : ScaleWide(a, range);
                Vector128<uint> limit = destinationAssociated ? alpha : range;
                r = ScaleChannel(r, a, limit, sourceAssociated);
                g = ScaleChannel(g, a, limit, sourceAssociated);
                b = ScaleChannel(b, a, limit, sourceAssociated);

                // Pack one pixel per lane for bytes. For words, interleave the RG
                // and BA pairs. Full precision retains four lanes per pixel.
                if (maximum == byte.MaxValue)
                {
                    (r | (g << 8) | (b << 16) | (alpha << 24)).StoreUnsafe(ref output, (nuint)i);
                }
                else if (maximum == ushort.MaxValue)
                {
                    SimdUtils.Interleave2(
                        (r | (g << 16)).AsInt32(),
                        (b | (alpha << 16)).AsInt32(),
                        ref Unsafe.As<uint, int>(ref Unsafe.Add(ref output, i * 2)));
                }
                else
                {
                    SimdUtils.Interleave4(
                        r.AsSingle(),
                        g.AsSingle(),
                        b.AsSingle(),
                        alpha.AsSingle(),
                        ref Unsafe.As<uint, float>(ref Unsafe.Add(ref output, i * 4)));
                }
            }
        }

        // The last group and the scalar fallback use the same source divisor and final range.
        for (; i < source.Length; i++)
        {
            InlineArray4<uint> pixel = ScalePixel(source[i], sourceAssociated, destinationAssociated, maximum);

            if (maximum == byte.MaxValue)
            {
                Unsafe.Add(ref output, i) = pixel[0] | (pixel[1] << 8) | (pixel[2] << 16) | (pixel[3] << 24);
            }
            else if (maximum == ushort.MaxValue)
            {
                Unsafe.Add(ref output, i * 2) = pixel[0] | (pixel[1] << 16);
                Unsafe.Add(ref output, (i * 2) + 1) = pixel[2] | (pixel[3] << 16);
            }
            else
            {
                MemoryMarshal.Cast<TComponent, InlineArray4<uint>>(destination)[i] = pixel;
            }
        }
    }

    /// <summary>
    /// Scales a pixel or a row remainder to the final component precision.
    /// </summary>
    /// <param name="source">The expanded RGBA codes.</param>
    /// <param name="sourceAssociated">Whether the source stores associated RGB.</param>
    /// <param name="destinationAssociated">Whether the destination stores associated RGB.</param>
    /// <param name="maximum">The largest destination component code.</param>
    /// <returns>One code per channel in the destination range.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static InlineArray4<uint> ScalePixel(InlineArray4<uint> source, bool sourceAssociated, bool destinationAssociated, uint maximum)
    {
        if (Vector128.IsHardwareAccelerated && sourceAssociated && !destinationAssociated && maximum == byte.MaxValue)
        {
            // Keep the four components together, as in the final group of a row.
            Vector128<uint> codes = Unsafe.BitCast<InlineArray4<uint>, Vector128<uint>>(source);
            return Unsafe.BitCast<Vector128<uint>, InlineArray4<uint>>(UnassociateToByte(codes));
        }

        // Round the destination alpha first. Keep the source alpha as the divisor for all three colors.
        uint alpha = ColorNumerics.ScaleUnorm(source[3], uint.MaxValue, maximum);
        uint limit = destinationAssociated ? alpha : maximum;
        source[0] = ScaleChannel(source[0], source[3], limit, sourceAssociated);
        source[1] = ScaleChannel(source[1], source[3], limit, sourceAssociated);
        source[2] = ScaleChannel(source[2], source[3], limit, sourceAssociated);
        source[3] = alpha;
        return source;
    }

    /// <summary>
    /// Converts associated RGBA codes to straight byte magnitudes and rounds to even.
    /// </summary>
    /// <remarks>
    /// The product of a word and 255 fits in the 24 significant bits of a float.
    /// For a divisor d, the distance from a quotient to the nearest midpoint is zero or at least 1 / (2d).
    /// For d up to 65535, this lower bound exceeds half the spacing between adjacent floats below 255.
    /// Division therefore preserves the side of each midpoint. An exact midpoint rounds to the even code.
    /// </remarks>
    /// <param name="source">Expanded unsigned codes in groups of four lanes.</param>
    /// <returns>One byte code per lane in RGBA order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> UnassociateToByte(Vector128<uint> source)
    {
        // Recover each original word. Scale the numerator before division to round only once.
        // Each group uses its original alpha for RGB and the full word range for alpha.
        Vector128<float> words = Vector128.ConvertToSingle((source >>> 16).AsInt32());
        Vector128<float> alpha = Vector128_.ShuffleNative(words, 0b_11_11_11_11);
        Vector128<float> maximum = Vector128.Create((float)byte.MaxValue);
        Vector128<float> straight = Numerics.UnPremultiply(words * maximum, alpha, ushort.MaxValue);
        return Vector128_.ConvertToInt32RoundToEven(Vector128.MinNative(straight, maximum)).AsUInt32();
    }

    /// <inheritdoc cref="UnassociateToByte(Vector128{uint})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<uint> UnassociateToByte(Vector256<uint> source)
    {
        // Recover each original word. Scale the numerator before division to round only once.
        // Each group uses its original alpha for RGB and the full word range for alpha.
        Vector256<float> words = Vector256.ConvertToSingle((source >>> 16).AsInt32());
        Vector256<float> alpha = Vector256_.ShuffleNative(words, 0b_11_11_11_11);
        Vector256<float> maximum = Vector256.Create((float)byte.MaxValue);
        Vector256<float> straight = Numerics.UnPremultiply(words * maximum, alpha, ushort.MaxValue);
        return Vector256_.ConvertToInt32RoundToEven(Vector256.MinNative(straight, maximum)).AsUInt32();
    }

    /// <inheritdoc cref="UnassociateToByte(Vector128{uint})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<uint> UnassociateToByte(Vector512<uint> source)
    {
        // Recover each original word. Scale the numerator before division to round only once.
        // Each group uses its original alpha for RGB and the full word range for alpha.
        Vector512<float> words = Vector512.ConvertToSingle((source >>> 16).AsInt32());
        Vector512<float> alpha = Vector512_.ShuffleNative(words, 0b_11_11_11_11);
        Vector512<float> maximum = Vector512.Create((float)byte.MaxValue);
        Vector512<float> straight = Numerics.UnPremultiply(words * maximum, alpha, ushort.MaxValue);
        return Vector512_.ConvertToInt32RoundToEven(Vector512.MinNative(straight, maximum)).AsUInt32();
    }

    /// <summary>
    /// Expands an alpha byte to all four bytes of the alpha component. RGB stays black.
    /// </summary>
    /// <param name="source">The first alpha byte.</param>
    /// <param name="target">The first component of the destination.</param>
    /// <param name="count">The number of pixels.</param>
    public static void ExpandAlpha(ref byte source, ref float target, int count)
    {
        int i = 0;

        // Each lane carries one alpha code. Interleave moves the bits without converting them to float.
        // Load only the bytes needed for a full group. Smaller groups and the scalar loop take the rest.
        if (Vector512.IsHardwareAccelerated)
        {
            for (; i <= count - Vector512<uint>.Count; i += Vector512<uint>.Count)
            {
                // Replicate each alpha byte in all four bytes of its lane.
                // This maps 255 to uint.MaxValue without a float conversion.
                Vector512<uint> alpha = Vector512_.Widen(Vector128.LoadUnsafe(ref source, (nuint)i)).AsUInt32() * 0x01010101U;
                Vector512<float> zero = Vector512<float>.Zero;
                SimdUtils.Interleave4(zero, zero, zero, alpha.AsSingle(), ref Unsafe.Add(ref target, (nuint)i * 4));
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            for (; i <= count - Vector256<uint>.Count; i += Vector256<uint>.Count)
            {
                // The same multiplier repeats each alpha byte four times.
                Vector256<uint> alpha = Vector256_.Widen(Vector64.LoadUnsafe(ref source, (nuint)i)).AsUInt32() * 0x01010101U;
                Vector256<float> zero = Vector256<float>.Zero;
                SimdUtils.Interleave4(zero, zero, zero, alpha.AsSingle(), ref Unsafe.Add(ref target, (nuint)i * 4));
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; i <= count - Vector128<uint>.Count; i += Vector128<uint>.Count)
            {
                uint packed = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref source, i));
                Vector128<float> zero = Vector128<float>.Zero;
                SimdUtils.Interleave4(zero, zero, zero, ExpandComponents<byte>(packed).AsSingle(), ref Unsafe.Add(ref target, (nuint)i * 4));
            }
        }

        for (; i < count; i++)
        {
            // Write a black pixel with the same alpha code as the SIMD groups.
            uint alpha = ColorNumerics.From8BitTo32Bit(Unsafe.Add(ref source, i));
            Unsafe.Add(ref Unsafe.As<float, Vector4>(ref target), i) = new Vector4(0F, 0F, 0F, BitConverter.UInt32BitsToSingle(alpha));
        }
    }

    /// <summary>
    /// Extracts alpha without reducing the RGB components.
    /// </summary>
    /// <param name="source">The first RGBA pixel.</param>
    /// <param name="destination">The first alpha byte.</param>
    /// <param name="count">The number of pixels.</param>
    public static void ExtractWideAlpha(ref uint source, ref byte destination, int count)
    {
        ReadOnlySpan<Vector4> pixels = MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<uint, Vector4>(ref source), count);
        int i = 0;

        // Keep the fourth lane of each pixel as an unsigned code. Store only the low byte of each
        // rounded result. Each narrower store writes exactly one byte per remaining pixel.
        if (Vector512.IsHardwareAccelerated)
        {
            for (; i <= count - Vector512<uint>.Count; i += Vector512<uint>.Count)
            {
                SimdUtils.Deinterleave4(pixels, i, out _, out _, out _, out Vector512<float> alpha);
                Vector512_.NarrowUInt32ToByte(Scale32To8(alpha.AsUInt32())).StoreUnsafe(ref destination, (nuint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            for (; i <= count - Vector256<uint>.Count; i += Vector256<uint>.Count)
            {
                SimdUtils.Deinterleave4(pixels, i, out _, out _, out _, out Vector256<float> alpha);
                Vector256_.NarrowUInt32ToByte(Scale32To8(alpha.AsUInt32())).GetLower().StoreUnsafe(ref destination, (nuint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; i <= count - Vector128<uint>.Count; i += Vector128<uint>.Count)
            {
                SimdUtils.Deinterleave4(pixels, i, out _, out _, out _, out Vector128<float> alpha);
                uint bytes = Vector128_.NarrowUInt32ToByte(Scale32To8(alpha.AsUInt32())).AsUInt32().ToScalar();
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref destination, i), bytes);
            }
        }

        for (; i < count; i++)
        {
            Unsafe.Add(ref destination, i) = ColorNumerics.From32BitTo8Bit(Unsafe.Add(ref source, (i * 4) + 3));
        }
    }
}
