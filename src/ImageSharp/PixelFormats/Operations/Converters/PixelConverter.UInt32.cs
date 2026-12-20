// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Converters;

/// <content>
/// Preserves the full range of unsigned 32-bit components during integer conversion.
/// </content>
internal static partial class PixelConverter
{
    /// <summary>
    /// Reads unsigned RGBA codes into four planes. The float views preserve the bits of each code.
    /// </summary>
    /// <param name="source">The RGBA codes viewed as groups of four 32-bit components.</param>
    /// <param name="index">The first pixel in the group.</param>
    /// <param name="red">The red codes in pixel order.</param>
    /// <param name="green">The green codes in pixel order.</param>
    /// <param name="blue">The blue codes in pixel order.</param>
    /// <param name="alpha">The alpha codes in pixel order.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void LoadWide(
        ReadOnlySpan<Vector4> source,
        int index,
        out Vector512<uint> red,
        out Vector512<uint> green,
        out Vector512<uint> blue,
        out Vector512<uint> alpha)
    {
        SimdUtils.Deinterleave4(source, index, out Vector512<float> r, out Vector512<float> g, out Vector512<float> b, out Vector512<float> a);
        red = r.AsUInt32();
        green = g.AsUInt32();
        blue = b.AsUInt32();
        alpha = a.AsUInt32();
    }

    /// <inheritdoc cref="LoadWide(ReadOnlySpan{Vector4}, int, out Vector512{uint}, out Vector512{uint}, out Vector512{uint}, out Vector512{uint})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void LoadWide(
        ReadOnlySpan<Vector4> source,
        int index,
        out Vector256<uint> red,
        out Vector256<uint> green,
        out Vector256<uint> blue,
        out Vector256<uint> alpha)
    {
        SimdUtils.Deinterleave4(source, index, out Vector256<float> r, out Vector256<float> g, out Vector256<float> b, out Vector256<float> a);
        red = r.AsUInt32();
        green = g.AsUInt32();
        blue = b.AsUInt32();
        alpha = a.AsUInt32();
    }

    /// <inheritdoc cref="LoadWide(ReadOnlySpan{Vector4}, int, out Vector512{uint}, out Vector512{uint}, out Vector512{uint}, out Vector512{uint})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void LoadWide(
        ReadOnlySpan<Vector4> source,
        int index,
        out Vector128<uint> red,
        out Vector128<uint> green,
        out Vector128<uint> blue,
        out Vector128<uint> alpha)
    {
        SimdUtils.Deinterleave4(source, index, out Vector128<float> r, out Vector128<float> g, out Vector128<float> b, out Vector128<float> a);
        red = r.AsUInt32();
        green = g.AsUInt32();
        blue = b.AsUInt32();
        alpha = a.AsUInt32();
    }

    /// <summary>
    /// Scales each 32-bit code to its lane maximum and rounds to the nearest integer. The maximum cannot exceed 65535.
    /// </summary>
    /// <param name="value">The unsigned codes.</param>
    /// <param name="maximum">The maximum code for each lane.</param>
    /// <returns>The scaled codes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<uint> ScaleWide(Vector512<uint> value, Vector512<uint> maximum)
    {
        // Each 16-bit half times the maximum fits in a uint. The low product supplies the carry into the high product.
        // Let high and low be the two 32-bit halves of the full product. For D = 2^32 - 1, the product equals high * D + low + high.
        // If low + high reaches 2^31, the quotient rounds up. Compare low with 2^31 - high to avoid overflow.
        Vector512<uint> carry = ((value & Vector512.Create((uint)ushort.MaxValue)) * maximum) >>> 16;
        Vector512<uint> high = (((value >>> 16) * maximum) + carry) >>> 16;

        // The top bit marks half the range. A true comparison gives all ones,
        // so subtracting the mask adds one to each lane that rounds up.
        return high - Vector512.GreaterThanOrEqual(value * maximum, Vector512.Create(0x80000000U) - high);
    }

    /// <inheritdoc cref="ScaleWide(Vector512{uint}, Vector512{uint})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<uint> ScaleWide(Vector256<uint> value, Vector256<uint> maximum)
    {
        Vector256<uint> carry = ((value & Vector256.Create((uint)ushort.MaxValue)) * maximum) >>> 16;
        Vector256<uint> high = (((value >>> 16) * maximum) + carry) >>> 16;

        // The top bit marks half the range. A true comparison gives all ones,
        // so subtracting the mask adds one to each lane that rounds up.
        return high - Vector256.GreaterThanOrEqual(value * maximum, Vector256.Create(0x80000000U) - high);
    }

    /// <inheritdoc cref="ScaleWide(Vector512{uint}, Vector512{uint})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> ScaleWide(Vector128<uint> value, Vector128<uint> maximum)
    {
        Vector128<uint> carry = ((value & Vector128.Create((uint)ushort.MaxValue)) * maximum) >>> 16;
        Vector128<uint> high = (((value >>> 16) * maximum) + carry) >>> 16;

        // The top bit marks half the range. A true comparison gives all ones,
        // so subtracting the mask adds one to each lane that rounds up.
        return high - Vector128.GreaterThanOrEqual(value * maximum, Vector128.Create(0x80000000U) - high);
    }

    /// <summary>
    /// Scales unsigned 32-bit components to 16 bits and rounds each result to the nearest integer.
    /// </summary>
    /// <param name="source">The 32-bit source components.</param>
    /// <param name="destination">The 16-bit destination components.</param>
    public static void ScaleUnorm32To16(ReadOnlySpan<uint> source, Span<ushort> destination)
    {
        ref uint input = ref MemoryMarshal.GetReference(source);
        ref ushort output = ref MemoryMarshal.GetReference(destination);
        int i = 0;

        // The ratio of the component maxima is 65537. Each lane holds high * 65537 + (low - high).
        // The nearest quotient is high unless the difference exceeds half the divisor in either direction.
        // A true comparison sets all bits to one (-1). Add the lower mask and subtract the upper mask.
        // Unaligned loads and stores keep the components in source order. Each smaller width handles
        // the remaining full groups before the scalar loop.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint groups = (source.Length - i).Vector512Count<uint>();

            for (nuint group = 0; group < groups; group++, i += Vector512<uint>.Count)
            {
                Vector512<uint> value = Vector512.LoadUnsafe(ref input, (uint)i);
                StorePacked(Scale32To16(value), ref output, (nuint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint groups = (source.Length - i).Vector256Count<uint>();

            for (nuint group = 0; group < groups; group++, i += Vector256<uint>.Count)
            {
                Vector256<uint> value = Vector256.LoadUnsafe(ref input, (uint)i);
                StorePacked(Scale32To16(value), ref output, (nuint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint groups = (source.Length - i).Vector128Count<uint>();

            for (nuint group = 0; group < groups; group++, i += Vector128<uint>.Count)
            {
                Vector128<uint> value = Vector128.LoadUnsafe(ref input, (uint)i);
                StorePacked(Scale32To16(value), ref output, (nuint)i);
            }
        }

        // Widen the scalar remainder before adding the rounding offset to avoid overflow.
        for (; i < source.Length; i++)
        {
            destination[i] = ColorNumerics.From32BitTo16Bit(source[i]);
        }
    }

    /// <summary>
    /// Rounds unsigned codes to 16 bits. Each result stays in its original lane.
    /// </summary>
    /// <param name="value">The source codes.</param>
    /// <returns>The rounded codes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<uint> Scale32To16(Vector512<uint> value)
    {
        Vector512<int> high = (value >>> 16).AsInt32();
        Vector512<int> delta = (value & Vector512.Create((uint)ushort.MaxValue)).AsInt32() - high;
        Vector512<int> lower = Vector512.LessThan(delta, Vector512.Create(-32768));
        Vector512<int> upper = Vector512.GreaterThan(delta, Vector512.Create(32768));
        return (high + lower - upper).AsUInt32();
    }

    /// <inheritdoc cref="Scale32To16(Vector512{uint})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<uint> Scale32To16(Vector256<uint> value)
    {
        Vector256<int> high = (value >>> 16).AsInt32();
        Vector256<int> delta = (value & Vector256.Create((uint)ushort.MaxValue)).AsInt32() - high;
        Vector256<int> lower = Vector256.LessThan(delta, Vector256.Create(-32768));
        Vector256<int> upper = Vector256.GreaterThan(delta, Vector256.Create(32768));
        return (high + lower - upper).AsUInt32();
    }

    /// <inheritdoc cref="Scale32To16(Vector512{uint})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> Scale32To16(Vector128<uint> value)
    {
        Vector128<int> high = (value >>> 16).AsInt32();
        Vector128<int> delta = (value & Vector128.Create((uint)ushort.MaxValue)).AsInt32() - high;
        Vector128<int> lower = Vector128.LessThan(delta, Vector128.Create(-32768));
        Vector128<int> upper = Vector128.GreaterThan(delta, Vector128.Create(32768));
        return (high + lower - upper).AsUInt32();
    }

    /// <summary>
    /// Scales four unsigned components to the full range of a 32-bit component.
    /// </summary>
    /// <typeparam name="TComponent">The stored byte or word.</typeparam>
    /// <param name="packed">Four consecutive components in the low bytes of the value.</param>
    /// <returns>Four codes in the same order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static InlineArray4<uint> ScaleUnormTo32<TComponent>(ulong packed)
        where TComponent : unmanaged
    {
        if (Vector128.IsHardwareAccelerated)
        {
            return Unsafe.BitCast<Vector128<uint>, InlineArray4<uint>>(ExpandComponents<TComponent>(packed));
        }

        // Use the same scalar conversions as a partial group at the end of a row.
        InlineArray4<uint> codes = default;
        if (Unsafe.SizeOf<TComponent>() == sizeof(byte))
        {
            codes[0] = ColorNumerics.From8BitTo32Bit((byte)packed);
            codes[1] = ColorNumerics.From8BitTo32Bit((byte)(packed >> 8));
            codes[2] = ColorNumerics.From8BitTo32Bit((byte)(packed >> 16));
            codes[3] = ColorNumerics.From8BitTo32Bit((byte)(packed >> 24));
        }
        else
        {
            codes[0] = ColorNumerics.From16BitTo32Bit((ushort)packed);
            codes[1] = ColorNumerics.From16BitTo32Bit((ushort)(packed >> 16));
            codes[2] = ColorNumerics.From16BitTo32Bit((ushort)(packed >> 32));
            codes[3] = ColorNumerics.From16BitTo32Bit((ushort)(packed >> 48));
        }

        return codes;
    }

    /// <summary>
    /// Packs the low byte or word of each component in RGBA order.
    /// </summary>
    /// <typeparam name="TComponent">The destination byte or word.</typeparam>
    /// <param name="source">The codes at the destination precision.</param>
    /// <returns>The packed codes with red in the low bits.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong PackUnorm<TComponent>(InlineArray4<uint> source)
        where TComponent : unmanaged, IUnsignedNumber<TComponent>, IMinMaxValue<TComponent>
    {
        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<uint> codes = Unsafe.BitCast<InlineArray4<uint>, Vector128<uint>>(source);
            return Unsafe.SizeOf<TComponent>() == sizeof(byte)
                ? Vector128_.NarrowUInt32ToByte(codes).AsUInt32().ToScalar()
                : Vector128.Narrow(codes, Vector128<uint>.Zero).AsUInt64().ToScalar();
        }

        // A lossless reorder can leave copies of the code in the upper bits.
        int bits = Unsafe.SizeOf<TComponent>() * 8;
        ulong mask = ulong.CreateTruncating(TComponent.MaxValue);
        return (source[0] & mask) |
            ((source[1] & mask) << bits) |
            ((source[2] & mask) << (2 * bits)) |
            ((source[3] & mask) << (3 * bits));
    }

    /// <summary>
    /// Expands each byte to a 32-bit code. Four copies of the byte preserve its value relative to the maximum.
    /// The source can occupy the final quarter of the destination buffer.
    /// </summary>
    /// <param name="source">The 8-bit source components.</param>
    /// <param name="destination">The 32-bit destination components.</param>
    public static void ScaleUnorm8To32(ReadOnlySpan<byte> source, Span<uint> destination)
    {
        ref byte input = ref MemoryMarshal.GetReference(source);
        ref uint output = ref MemoryMarshal.GetReference(destination);
        int i = 0;

        // For n inputs, byte k starts at 3n + k in the shared buffer. The first k outputs occupy 4k bytes.
        // Since k cannot exceed n, the next load always starts at or after the end of the last store.
        if (Vector512.IsHardwareAccelerated)
        {
            // Each input byte occupies a separate 32-bit lane. Multiplication by 0x01010101 copies the byte into all four positions.
            Vector512<uint> multiplier = Vector512.Create(0x01010101U);
            for (; i <= source.Length - Vector512<uint>.Count; i += Vector512<uint>.Count)
            {
                Vector128<byte> bytes = Vector128.LoadUnsafe(ref input, (nuint)i);
                Vector512<uint> widened = Vector512_.Widen(bytes).AsUInt32();
                (widened * multiplier).StoreUnsafe(ref output, (nuint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            // Eight input bytes fill eight 32-bit lanes. The multiplication uses the same byte pattern at each width.
            Vector256<uint> multiplier = Vector256.Create(0x01010101U);
            for (; i <= source.Length - Vector256<uint>.Count; i += Vector256<uint>.Count)
            {
                Vector64<byte> bytes = Vector64.LoadUnsafe(ref input, (nuint)i);
                Vector256<uint> widened = Vector256_.Widen(bytes).AsUInt32();
                (widened * multiplier).StoreUnsafe(ref output, (nuint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; i <= source.Length - Vector128<uint>.Count; i += Vector128<uint>.Count)
            {
                uint packed = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref input, (nuint)i));
                ExpandComponents<byte>(packed).StoreUnsafe(ref output, (nuint)i);
            }
        }

        // The scalar conversion repeats each byte four times. Without SIMD, this loop handles the entire row.
        for (; i < source.Length; i++)
        {
            Unsafe.Add(ref output, (nuint)i) = ColorNumerics.From8BitTo32Bit(Unsafe.Add(ref input, (nuint)i));
        }
    }

    /// <summary>
    /// Expands each word to a 32-bit code. Both halves contain the original word.
    /// The source can occupy the second half of the destination buffer.
    /// </summary>
    /// <param name="source">The 16-bit source components.</param>
    /// <param name="destination">The 32-bit destination components.</param>
    public static void ScaleUnorm16To32(ReadOnlySpan<ushort> source, Span<uint> destination)
    {
        ref ushort input = ref MemoryMarshal.GetReference(source);
        ref uint output = ref MemoryMarshal.GetReference(destination);
        int i = 0;

        // For n inputs, word k starts at offset n + k in words. The first k outputs occupy 2k words.
        // Each group reads its input before the wider store can replace it.
        if (Vector512.IsHardwareAccelerated)
        {
            // The indices 0, 0, 1, 1, ... 15, 15 select only the 16 words we load.
            // Repeating each word in both halves of a lane scales it by 65537 in one shuffle.
            Vector512<ushort> indices = Vector512<ushort>.Indices >> 1;
            for (; i <= source.Length - Vector512<uint>.Count; i += Vector512<uint>.Count)
            {
                Vector256<ushort> words = Vector256.LoadUnsafe(ref input, (nuint)i);
                Vector512.ShuffleNative(words.ToVector512Unsafe(), indices).AsUInt32().StoreUnsafe(ref output, (nuint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            // Eight input words fill eight 32-bit lanes. Each shift copies the low word to the high half.
            for (; i <= source.Length - Vector256<uint>.Count; i += Vector256<uint>.Count)
            {
                Vector128<ushort> words = Vector128.LoadUnsafe(ref input, (nuint)i);
                Vector256<uint> widened = Vector256.WidenLower(words.ToVector256());
                (widened | (widened << 16)).StoreUnsafe(ref output, (nuint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; i <= source.Length - Vector128<uint>.Count; i += Vector128<uint>.Count)
            {
                ulong packed = Unsafe.ReadUnaligned<ulong>(ref Unsafe.As<ushort, byte>(ref Unsafe.Add(ref input, (nuint)i)));
                ExpandComponents<ushort>(packed).StoreUnsafe(ref output, (nuint)i);
            }
        }

        // The scalar conversion repeats each word twice. Without SIMD, this loop handles the entire row.
        for (; i < source.Length; i++)
        {
            Unsafe.Add(ref output, (nuint)i) = ColorNumerics.From16BitTo32Bit(Unsafe.Add(ref input, (nuint)i));
        }
    }

    /// <summary>
    /// Reduces complete unsigned RGBA pixels to four bytes each.
    /// </summary>
    /// <param name="pixels">The expanded component codes.</param>
    /// <param name="destination">One output byte per component. It can start at the first input byte.</param>
    /// <param name="unassociate">
    /// Whether to divide the original colors by their stored alpha. For this operation, each
    /// lane must contain a byte repeated four times or a word repeated twice.
    /// </param>
    public static void ScaleUnorm32To8(ReadOnlySpan<InlineArray4<uint>> pixels, Span<byte> destination, bool unassociate)
    {
        ReadOnlySpan<uint> source = MemoryMarshal.Cast<InlineArray4<uint>, uint>(pixels);
        ref uint input = ref MemoryMarshal.GetReference(source);
        ref byte output = ref MemoryMarshal.GetReference(destination);
        int i = 0;

        // Each lane holds one component. Narrow the scaled lanes in order.
        // Only the low 16, 8 or 4 bytes of the result contain output values.
        if (Vector512.IsHardwareAccelerated)
        {
            for (; i <= source.Length - Vector512<uint>.Count; i += Vector512<uint>.Count)
            {
                Vector512<uint> codes = Vector512.LoadUnsafe(ref input, (nuint)i);
                Vector512_.NarrowUInt32ToByte(unassociate ? UnassociateToByte(codes) : Scale32To8(codes)).StoreUnsafe(ref output, (nuint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            for (; i <= source.Length - Vector256<uint>.Count; i += Vector256<uint>.Count)
            {
                Vector256<uint> codes = Vector256.LoadUnsafe(ref input, (nuint)i);
                Vector128<byte> bytes = Vector256_.NarrowUInt32ToByte(unassociate ? UnassociateToByte(codes) : Scale32To8(codes));
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref output, i), bytes.AsUInt64().ToScalar());
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; i <= source.Length - Vector128<uint>.Count; i += Vector128<uint>.Count)
            {
                Vector128<uint> codes = Vector128.LoadUnsafe(ref input, (nuint)i);
                Vector128<byte> bytes = Vector128_.NarrowUInt32ToByte(unassociate ? UnassociateToByte(codes) : Scale32To8(codes));
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref output, i), bytes.AsUInt32().ToScalar());
            }
        }

        // All vector widths consume complete pixels. The scalar path uses the same
        // rounding as a single pixel and reads each pixel before the store.
        Span<uint> packed = MemoryMarshal.Cast<byte, uint>(destination);
        for (int pixel = i / 4; pixel < pixels.Length; pixel++)
        {
            InlineArray4<uint> scaled = ScalePixel(pixels[pixel], unassociate, false, byte.MaxValue);
            packed[pixel] = (uint)PackUnorm<byte>(scaled);
        }
    }

    /// <summary>
    /// Expands four adjacent samples. The caller selects the 128-bit path.
    /// </summary>
    /// <typeparam name="TComponent">The stored byte or word.</typeparam>
    /// <param name="packed">The four samples in the low four or eight bytes.</param>
    /// <returns>One unsigned 32-bit code per lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> ExpandComponents<TComponent>(ulong packed)
        where TComponent : unmanaged
    {
        // Repeat each byte four times or each word twice. The masks select only initialized bytes.
        Vector128<byte> indices = Unsafe.SizeOf<TComponent>() == sizeof(byte)
            ? Vector128.Create((byte)0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3)
            : Vector128.Create((byte)0, 1, 0, 1, 2, 3, 2, 3, 4, 5, 4, 5, 6, 7, 6, 7);

        return Vector128.ShuffleNative(Vector128.CreateScalarUnsafe(packed).AsByte(), indices).AsUInt32();
    }

    /// <summary>
    /// Rounds 16 unsigned 32-bit codes to bytes with 32-bit arithmetic. Each result equals <c>((ulong)v + 8421504) / 16843009</c>.
    /// </summary>
    /// <remarks>
    /// The divisor 16843009 equals <c>2^24 + 0x010101</c>. Let h be the high byte of v and r its low 24 bits.
    /// The numerator equals <c>h * 16843009 + d</c>, where <c>d = r - h * 0x010101 + 8421504</c>.
    /// The range of d is [-8355711, 25198719]. Thus the estimate h differs from the quotient by at most one.
    /// If <c>d &lt; 0</c>, the result is h - 1. If <c>d &gt;= 16843009</c>, the result is h + 1.
    /// Otherwise, the result is h.
    /// </remarks>
    /// <param name="value">Sixteen unsigned 32-bit components.</param>
    /// <returns>Sixteen exact 8-bit results in the low byte of each 32-bit lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<uint> Scale32To8(Vector512<uint> value)
    {
        Vector512<int> high = (value >>> 24).AsInt32();

        // The high byte estimates the result. Use the low 24 bits to correct it.
        // A byte repeated four times has three more copies below the high byte.
        Vector512<int> remainder = (value & Vector512.Create(0x00FFFFFFU)).AsInt32();
        Vector512<int> delta = remainder - (high * Vector512.Create(0x00010101)) + Vector512.Create(8421504);

        // Arithmetic right shift by 31 yields -1 for delta < 0 and 0 otherwise.
        // GreaterThanOrEqual yields -1 for delta >= 16843009 and 0 otherwise, so subtracting it adds +1.
        return (high + (delta >> 31) - Vector512.GreaterThanOrEqual(delta, Vector512.Create(16843009))).AsUInt32();
    }

    /// <summary>
    /// Rounds eight unsigned 32-bit codes to bytes. Each result equals <c>((ulong)v + 8421504) / 16843009</c>.
    /// </summary>
    /// <param name="value">Eight unsigned 32-bit components.</param>
    /// <returns>Eight exact 8-bit results in the low byte of each 32-bit lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<uint> Scale32To8(Vector256<uint> value)
    {
        Vector256<int> high = (value >>> 24).AsInt32();

        // The high byte estimates the result. Use the low 24 bits to correct it.
        // A byte repeated four times has three more copies below the high byte.
        Vector256<int> remainder = (value & Vector256.Create(0x00FFFFFFU)).AsInt32();
        Vector256<int> delta = remainder - (high * Vector256.Create(0x00010101)) + Vector256.Create(8421504);
        return (high + (delta >> 31) - Vector256.GreaterThanOrEqual(delta, Vector256.Create(16843009))).AsUInt32();
    }

    /// <summary>
    /// Rounds four unsigned 32-bit codes to bytes. Each result equals <c>((ulong)v + 8421504) / 16843009</c>.
    /// </summary>
    /// <param name="value">Four unsigned 32-bit components.</param>
    /// <returns>Four exact 8-bit results in the low byte of each 32-bit lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> Scale32To8(Vector128<uint> value)
    {
        Vector128<int> high = (value >>> 24).AsInt32();

        // The high byte estimates the result. Use the low 24 bits to correct it.
        // A byte repeated four times has three more copies below the high byte.
        Vector128<int> remainder = (value & Vector128.Create(0x00FFFFFFU)).AsInt32();
        Vector128<int> delta = remainder - (high * Vector128.Create(0x00010101)) + Vector128.Create(8421504);
        return (high + (delta >> 31) - Vector128.GreaterThanOrEqual(delta, Vector128.Create(16843009))).AsUInt32();
    }
}
