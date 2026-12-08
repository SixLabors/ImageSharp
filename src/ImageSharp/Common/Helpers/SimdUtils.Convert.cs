// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp;

/// <content>
/// Converts spans of normalized and scaled floating-point components to and from 8-bit and 16-bit samples.
/// </content>
internal static partial class SimdUtils
{
    /// <summary>
    /// Packs normalized components as unsigned sixteen-bit words, with saturation and midpoint-to-even rounding.
    /// </summary>
    /// <param name="source">The normalized components. All components use the same conversion, including a fourth ink channel.</param>
    /// <param name="destination">Storage for one word per source component.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void NormalizedFloatToUInt16Saturate(ReadOnlySpan<float> source, Span<ushort> destination)
        => FloatToUInt16Saturate<PixelFormats.PixelOperations.NoAlphaOperator>(source, destination, ushort.MaxValue);

    /// <summary>
    /// Applies <typeparamref name="TAlpha"/> to each RGBA pixel, and converts the resulting word magnitudes to unsigned
    /// sixteen-bit words in the same pass, with saturation and midpoint-to-even rounding. The spans hold whole RGBA pixels,
    /// unless <typeparamref name="TAlpha"/> is <see cref="PixelFormats.PixelOperations.NoAlphaOperator"/>.
    /// </summary>
    /// <typeparam name="TAlpha">The alpha step for each pixel. Its result is in word magnitudes, from 0 to 65535.</typeparam>
    /// <param name="source">The source components.</param>
    /// <param name="destination">Storage for one word per source component.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void FloatToUInt16Saturate<TAlpha>(ReadOnlySpan<float> source, Span<ushort> destination)
        where TAlpha : struct, PixelFormats.PixelOperations.IAlphaOperator
        => FloatToUInt16Saturate<TAlpha>(source, destination, 1F);

    /// <summary>
    /// Applies <typeparamref name="TAlpha"/> to each RGBA pixel, multiplies the result by <paramref name="scale"/>, and
    /// converts it to unsigned sixteen-bit words with saturation and midpoint-to-even rounding.
    /// </summary>
    /// <typeparam name="TAlpha">The alpha step for each pixel.</typeparam>
    /// <param name="source">The source components.</param>
    /// <param name="destination">Storage for one word per source component.</param>
    /// <param name="scale">The factor that converts the alpha step result to word magnitudes.</param>
    private static void FloatToUInt16Saturate<TAlpha>(ReadOnlySpan<float> source, Span<ushort> destination, float scale)
        where TAlpha : struct, PixelFormats.PixelOperations.IAlphaOperator
    {
        ref float input = ref MemoryMarshal.GetReference(source);
        ref ushort output = ref MemoryMarshal.GetReference(destination);
        int i = 0;

        // Each step starts at a multiple of the vector width, and each width is a multiple of 4 floats.
        // Thus each register holds whole RGBA groups for the alpha step.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint groups = (source.Length - i).Vector512Count<float>();
            Vector512<float> factor = Vector512.Create(scale);

            // Each float lane becomes one word. Only the lower half of the narrowed register contains converted samples.
            for (nuint group = 0; group < groups; group++, i += Vector512<float>.Count)
            {
                Vector512<float> magnitudes = TAlpha.Apply(Vector512.LoadUnsafe(ref input, (uint)i)) * factor;
                FloatToUInt16Saturate(magnitudes).StoreUnsafe(ref output, (uint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint groups = (source.Length - i).Vector256Count<float>();
            Vector256<float> factor = Vector256.Create(scale);

            // Each float lane becomes one word. Only the lower half of the narrowed register contains converted samples.
            for (nuint group = 0; group < groups; group++, i += Vector256<float>.Count)
            {
                Vector256<float> magnitudes = TAlpha.Apply(Vector256.LoadUnsafe(ref input, (uint)i)) * factor;
                FloatToUInt16Saturate(magnitudes).StoreUnsafe(ref output, (uint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint groups = (source.Length - i).Vector128Count<float>();
            Vector128<float> factor = Vector128.Create(scale);

            // Each float lane becomes one word. Only the lower half of the narrowed register contains converted samples.
            for (nuint group = 0; group < groups; group++, i += Vector128<float>.Count)
            {
                Vector128<float> magnitudes = TAlpha.Apply(Vector128.LoadUnsafe(ref input, (uint)i)) * factor;
                FloatToUInt16Saturate(magnitudes).StoreUnsafe(ref output, (uint)i);
            }
        }

        // The remainder is whole RGBA pixels for an alpha step other than straight. Each pixel uses the 128-bit operator.
        if (typeof(TAlpha) == typeof(PixelFormats.PixelOperations.NoAlphaOperator))
        {
            for (; i < source.Length; i++)
            {
                Unsafe.Add(ref output, (uint)i) = ConvertToUInt16(Unsafe.Add(ref input, (uint)i) * scale);
            }
        }
        else
        {
            for (; i < source.Length; i += 4)
            {
                Vector128<float> pixel = TAlpha.Apply(Vector128.LoadUnsafe(ref input, (uint)i)) * scale;
                Unsafe.Add(ref output, (uint)i) = ConvertToUInt16(pixel.GetElement(0));
                Unsafe.Add(ref output, (uint)i + 1) = ConvertToUInt16(pixel.GetElement(1));
                Unsafe.Add(ref output, (uint)i + 2) = ConvertToUInt16(pixel.GetElement(2));
                Unsafe.Add(ref output, (uint)i + 3) = ConvertToUInt16(pixel.GetElement(3));
            }
        }
    }

    /// <summary>
    /// Packs 4 word magnitudes into unsigned 16-bit codes with saturation and midpoint-to-even rounding.
    /// </summary>
    /// <param name="source">The independent word magnitudes.</param>
    /// <returns>The packed codes in source order, with one word per input lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector64<ushort> FloatToUInt16Saturate(Vector128<float> source)
    {
        // NaN becomes zero and infinities select their bounds. All rounded codes fit in ushort, so narrowing keeps their bits.
        Vector128<float> bounded = ColorNumerics.ClampToFinite(source, Vector128<float>.Zero, Vector128.Create((float)ushort.MaxValue));
        Vector128<uint> codes = Vector128_.ConvertToInt32RoundToEven(bounded).AsUInt32();
        return Vector128.Narrow(codes, Vector128<uint>.Zero).GetLower();
    }

    /// <summary>
    /// Packs 8 word magnitudes into unsigned 16-bit codes with saturation and midpoint-to-even rounding.
    /// </summary>
    /// <param name="source">The independent word magnitudes.</param>
    /// <returns>The packed codes in source order, with one word per input lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ushort> FloatToUInt16Saturate(Vector256<float> source)
    {
        // NaN becomes zero and infinities select their bounds. All rounded codes fit in ushort, so narrowing keeps their bits.
        Vector256<float> bounded = ColorNumerics.ClampToFinite(source, Vector256<float>.Zero, Vector256.Create((float)ushort.MaxValue));
        Vector256<uint> codes = Vector256_.ConvertToInt32RoundToEven(bounded).AsUInt32();
        return Vector256.Narrow(codes, Vector256<uint>.Zero).GetLower();
    }

    /// <summary>
    /// Packs 16 word magnitudes into unsigned 16-bit codes with saturation and midpoint-to-even rounding.
    /// </summary>
    /// <param name="source">The independent word magnitudes.</param>
    /// <returns>The packed codes in source order, with one word per input lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<ushort> FloatToUInt16Saturate(Vector512<float> source)
    {
        // NaN becomes zero and infinities select their bounds. All rounded codes fit in ushort, so narrowing keeps their bits.
        Vector512<float> bounded = ColorNumerics.ClampToFinite(source, Vector512<float>.Zero, Vector512.Create((float)ushort.MaxValue));
        Vector512<uint> codes = Vector512_.ConvertToInt32RoundToEven(bounded).AsUInt32();
        return Vector512.Narrow(codes, Vector512<uint>.Zero).GetLower();
    }

    /// <summary>
    /// Rounds a word magnitude to the nearest unsigned 16-bit code. A value halfway between two codes rounds to the even
    /// code. A value outside the code range clamps to 0 or 65535.
    /// </summary>
    /// <param name="value">The word magnitude.</param>
    /// <returns>The code.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ushort ConvertToUInt16(float value) => (ushort)MathF.Round(ColorNumerics.ClampToFinite(value, 0, ushort.MaxValue));

    /// <summary>
    /// Packs 4 normalized components into unsigned 16-bit codes with saturation and midpoint-to-even rounding.
    /// </summary>
    /// <param name="source">The independent normalized components.</param>
    /// <returns>The packed codes in source order, with one word per input lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector64<ushort> NormalizedFloatToUInt16Saturate(Vector128<float> source)
    {
        // Bound before multiplication, matching the scalar pixel API. NaN becomes zero and infinities select their bounds.
        Vector128<float> scaled = ColorNumerics.ClampToFinite(source, Vector128<float>.Zero, Vector128<float>.One)
            * Vector128.Create((float)ushort.MaxValue);

        // All rounded codes fit in ushort. Narrowing preserves their bits and order; only the lower half is output.
        Vector128<uint> codes = Vector128_.ConvertToInt32RoundToEven(scaled).AsUInt32();
        return Vector128.Narrow(codes, Vector128<uint>.Zero).GetLower();
    }

    /// <summary>
    /// Packs 8 normalized components into unsigned 16-bit codes with saturation and midpoint-to-even rounding.
    /// </summary>
    /// <param name="source">The independent normalized components.</param>
    /// <returns>The packed codes in source order, with one word per input lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ushort> NormalizedFloatToUInt16Saturate(Vector256<float> source)
    {
        // Bound before multiplication, matching the scalar pixel API. NaN becomes zero and infinities select their bounds.
        Vector256<float> scaled = ColorNumerics.ClampToFinite(source, Vector256<float>.Zero, Vector256<float>.One)
            * Vector256.Create((float)ushort.MaxValue);

        // All rounded codes fit in ushort. Narrowing preserves their bits and order; only the lower half is output.
        Vector256<uint> codes = Vector256_.ConvertToInt32RoundToEven(scaled).AsUInt32();
        return Vector256.Narrow(codes, Vector256<uint>.Zero).GetLower();
    }

    /// <summary>
    /// Packs 16 normalized components into unsigned 16-bit codes with saturation and midpoint-to-even rounding.
    /// </summary>
    /// <param name="source">The independent normalized components.</param>
    /// <returns>The packed codes in source order, with one word per input lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ushort> NormalizedFloatToUInt16Saturate(Vector512<float> source)
    {
        // Bound before multiplication, matching the scalar pixel API. NaN becomes zero and infinities select their bounds.
        Vector512<float> scaled = ColorNumerics.ClampToFinite(source, Vector512<float>.Zero, Vector512<float>.One)
            * Vector512.Create((float)ushort.MaxValue);

        // All rounded codes fit in ushort. Narrowing preserves their bits and order; only the lower half is output.
        Vector512<uint> codes = Vector512_.ConvertToInt32RoundToEven(scaled).AsUInt32();
        return Vector512.Narrow(codes, Vector512<uint>.Zero).GetLower();
    }

    /// <summary>
    /// Converts unsigned sixteen-bit samples to floats in [0, 1] with scalar-equivalent division.
    /// </summary>
    /// <param name="source">The source component codes.</param>
    /// <param name="destination">The equally sized destination components.</param>
    public static void UInt16ToNormalizedFloat(ReadOnlySpan<ushort> source, Span<float> destination)
        => UInt16ToNormalizedFloat<PixelFormats.PixelOperations.NoAlphaOperator>(source, destination);

    /// <summary>
    /// Converts unsigned sixteen-bit RGBA samples to floats in [0, 1] with scalar-equivalent division, and applies
    /// <typeparamref name="TAlpha"/> to each pixel in the same pass. The spans hold whole RGBA pixels, unless
    /// <typeparamref name="TAlpha"/> is <see cref="PixelFormats.PixelOperations.NoAlphaOperator"/>.
    /// </summary>
    /// <remarks>
    /// Each float vector holds whole RGBA groups, because the vector widths are multiples of 4 floats and each step starts at
    /// a multiple of the vector width.
    /// </remarks>
    /// <typeparam name="TAlpha">The alpha step for each pixel.</typeparam>
    /// <param name="source">The source component codes.</param>
    /// <param name="destination">The equally sized destination components.</param>
    public static void UInt16ToNormalizedFloat<TAlpha>(ReadOnlySpan<ushort> source, Span<float> destination)
        where TAlpha : struct, PixelFormats.PixelOperations.IAlphaOperator
    {
        ref ushort input = ref MemoryMarshal.GetReference(source);
        ref float output = ref MemoryMarshal.GetReference(destination);
        int i = 0;

        // Ushort codes fit in signed int lanes. Signed conversion avoids full-range uint emulation on older SIMD targets.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint groups = (source.Length - i).Vector512Count<float>();
            Vector512<float> high = Vector512.Create(Numerics.UInt16ReciprocalHigh);
            Vector512<float> low = Vector512.Create(Numerics.UInt16ReciprocalLow);

            // One 256-bit load supplies 16 ushort codes. The code widens them once and then scales them in 512-bit float lanes.
            for (nuint group = 0; group < groups; group++, i += Vector512<float>.Count)
            {
                Vector256<ushort> codes = Vector256.LoadUnsafe(ref input, (uint)i);
                Vector512<uint> widened = Vector512.WidenLower(codes.ToVector512());
                Vector512<float> scaled = Vector512_.DivideByReciprocalParts(Vector512.ConvertToSingle(widened.AsInt32()), high, low);
                TAlpha.Apply(scaled).StoreUnsafe(ref output, (uint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint groups = (source.Length - i).Vector256Count<float>();
            Vector256<float> high = Vector256.Create(Numerics.UInt16ReciprocalHigh);
            Vector256<float> low = Vector256.Create(Numerics.UInt16ReciprocalLow);
            Vector256<float> divisor = Vector256.Create(Numerics.UInt16Maximum);

            // One 128-bit load supplies 8 ushort codes. The code widens them once and then scales them in 256-bit float lanes.
            for (nuint group = 0; group < groups; group++, i += Vector256<float>.Count)
            {
                Vector128<ushort> codes = Vector128.LoadUnsafe(ref input, (uint)i);
                Vector256<uint> widened = Vector256.WidenLower(codes.ToVector256());
                Vector256<float> scaled = Vector256_.DivideByReciprocalParts(Vector256.ConvertToSingle(widened.AsInt32()), divisor, high, low);
                TAlpha.Apply(scaled).StoreUnsafe(ref output, (uint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint groups = (source.Length - i).Vector128Count<float>();
            Vector128<float> high = Vector128.Create(Numerics.UInt16ReciprocalHigh);
            Vector128<float> low = Vector128.Create(Numerics.UInt16ReciprocalLow);
            Vector128<float> divisor = Vector128.Create(Numerics.UInt16Maximum);

            // One 64-bit load supplies 4 ushort codes. The code widens them once and then scales them in 128-bit float lanes.
            for (nuint group = 0; group < groups; group++, i += Vector128<float>.Count)
            {
                Vector64<ushort> codes = Vector64.LoadUnsafe(ref input, (uint)i);
                Vector128<uint> widened = Vector128.WidenLower(codes.ToVector128());
                Vector128<float> scaled = Vector128_.DivideByReciprocalParts(Vector128.ConvertToSingle(widened.AsInt32()), divisor, high, low);
                TAlpha.Apply(scaled).StoreUnsafe(ref output, (uint)i);
            }
        }

        // The vector steps use the two-part reciprocal, which gives the same float as this division for each ushort code.
        // A single rounded reciprocal can change the last bit.
        int remainder = i;
        for (; i < source.Length; i++)
        {
            Unsafe.Add(ref output, (uint)i) = Unsafe.Add(ref input, (uint)i) / (float)ushort.MaxValue;
        }

        ApplyAlphaToRemainder<TAlpha>(destination[remainder..source.Length]);
    }

    /// <summary>
    /// Converts all input <see cref="byte"/>-s to <see cref="float"/>-s normalized into [0..1].
    /// <paramref name="source"/> should be the of the same size as <paramref name="destination"/>,
    /// but there are no restrictions on the span's length.
    /// </summary>
    /// <param name="source">The source span of bytes</param>
    /// <param name="destination">The destination span of floats</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void ByteToNormalizedFloat(ReadOnlySpan<byte> source, Span<float> destination)
        => ByteToNormalizedFloat<PixelFormats.PixelOperations.NoAlphaOperator>(source, destination);

    /// <summary>
    /// Converts RGBA bytes to floats normalized into [0..1], and applies <typeparamref name="TAlpha"/> to each pixel in the
    /// same pass. The spans hold whole RGBA pixels, unless <typeparamref name="TAlpha"/> is <see cref="PixelFormats.PixelOperations.NoAlphaOperator"/>.
    /// </summary>
    /// <typeparam name="TAlpha">The alpha step for each pixel.</typeparam>
    /// <param name="source">The source span of bytes.</param>
    /// <param name="destination">The destination span of floats.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void ByteToNormalizedFloat<TAlpha>(ReadOnlySpan<byte> source, Span<float> destination)
        where TAlpha : struct, PixelFormats.PixelOperations.IAlphaOperator
    {
        DebugGuard.IsTrue(source.Length == destination.Length, nameof(source), "Input spans must be of same length!");

        HwIntrinsics.ByteToNormalizedFloatReduce<TAlpha>(ref source, ref destination);

        if (source.Length > 0)
        {
            ConvertByteToNormalizedFloatRemainder(source, destination);
            ApplyAlphaToRemainder<TAlpha>(destination);
        }
    }

    /// <summary>
    /// Convert all <see cref="float"/> values normalized into [0..1] from 'source' into 'destination' buffer of <see cref="byte"/>.
    /// The values are scaled up into [0-255] and rounded, overflows are clamped.
    /// <paramref name="source"/> should be the of the same size as <paramref name="destination"/>,
    /// but there are no restrictions on the span's length.
    /// </summary>
    /// <param name="source">The source span of floats</param>
    /// <param name="destination">The destination span of bytes</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void NormalizedFloatToByteSaturate(ReadOnlySpan<float> source, Span<byte> destination)
        => NormalizedFloatToByteSaturate<PixelFormats.PixelOperations.NoAlphaOperator>(source, destination);

    /// <summary>
    /// Applies <typeparamref name="TAlpha"/> to each RGBA pixel of normalized floats, and converts the floats to bytes in the
    /// same pass. The values are scaled up into [0-255] and rounded, overflows are clamped. The spans hold whole RGBA pixels,
    /// unless <typeparamref name="TAlpha"/> is <see cref="PixelFormats.PixelOperations.NoAlphaOperator"/>.
    /// </summary>
    /// <typeparam name="TAlpha">The alpha step for each pixel.</typeparam>
    /// <param name="source">The source span of floats.</param>
    /// <param name="destination">The destination span of bytes.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void NormalizedFloatToByteSaturate<TAlpha>(ReadOnlySpan<float> source, Span<byte> destination)
        where TAlpha : struct, PixelFormats.PixelOperations.IAlphaOperator
    {
        DebugGuard.IsTrue(source.Length == destination.Length, nameof(source), "Input spans must be of same length!");

        HwIntrinsics.FloatToByteSaturateReduce<TAlpha>(ref source, ref destination, byte.MaxValue);

        if (source.Length > 0)
        {
            ConvertFloatToByteRemainder<TAlpha>(source, destination, byte.MaxValue);
        }
    }

    /// <summary>
    /// Converts byte-magnitude floating-point values to bytes using saturating round-to-nearest with midpoint values to even.
    /// </summary>
    /// <param name="source">The source byte magnitudes.</param>
    /// <param name="destination">The destination bytes.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void FloatToByteSaturate(ReadOnlySpan<float> source, Span<byte> destination)
        => FloatToByteSaturate<PixelFormats.PixelOperations.NoAlphaOperator>(source, destination);

    /// <summary>
    /// Applies <typeparamref name="TAlpha"/> to each RGBA pixel, and converts the resulting byte magnitudes to bytes in the same
    /// pass, with saturating round-to-nearest and midpoint values to even. The spans hold whole RGBA pixels, unless
    /// <typeparamref name="TAlpha"/> is <see cref="PixelFormats.PixelOperations.NoAlphaOperator"/>.
    /// </summary>
    /// <typeparam name="TAlpha">The alpha step for each pixel. Its result is in byte magnitudes.</typeparam>
    /// <param name="source">The source components.</param>
    /// <param name="destination">The destination bytes.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void FloatToByteSaturate<TAlpha>(ReadOnlySpan<float> source, Span<byte> destination)
        where TAlpha : struct, PixelFormats.PixelOperations.IAlphaOperator
    {
        DebugGuard.IsTrue(source.Length == destination.Length, nameof(source), "Input spans must be of same length!");

        HwIntrinsics.FloatToByteSaturateReduce<TAlpha>(ref source, ref destination, 1F);

        if (source.Length > 0)
        {
            ConvertFloatToByteRemainder<TAlpha>(source, destination, 1F);
        }
    }

    /// <summary>
    /// Converts the bytes that the vector paths leave to floats from 0 to 1, one byte at a time.
    /// </summary>
    /// <param name="source">The bytes.</param>
    /// <param name="destination">The floats. The length is the length of <paramref name="source"/>.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ConvertByteToNormalizedFloatRemainder(ReadOnlySpan<byte> source, Span<float> destination)
    {
        ref byte sBase = ref MemoryMarshal.GetReference(source);
        ref float dBase = ref MemoryMarshal.GetReference(destination);

        for (int i = 0; i < source.Length; i++)
        {
            // Match the SIMD conversion so one span cannot contain different float representations of the same byte value.
            Unsafe.Add(ref dBase, (uint)i) = Unsafe.Add(ref sBase, (uint)i) / (float)byte.MaxValue;
        }
    }

    /// <summary>
    /// Applies <typeparamref name="TAlpha"/> to each RGBA pixel of the remainder of a conversion to floats.
    /// </summary>
    /// <typeparam name="TAlpha">The alpha step for each pixel.</typeparam>
    /// <param name="destination">The converted floats. The length is a multiple of 4 for an alpha step other than straight.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ApplyAlphaToRemainder<TAlpha>(Span<float> destination)
        where TAlpha : struct, PixelFormats.PixelOperations.IAlphaOperator
    {
        // NoAlphaOperator leaves the values unchanged, so the JIT removes this method body for it.
        if (typeof(TAlpha) == typeof(PixelFormats.PixelOperations.NoAlphaOperator))
        {
            return;
        }

        ref float dBase = ref MemoryMarshal.GetReference(destination);
        for (nuint i = 0; i < (uint)destination.Length; i += 4)
        {
            TAlpha.Apply(Vector128.LoadUnsafe(ref dBase, i)).StoreUnsafe(ref dBase, i);
        }
    }

    /// <summary>
    /// Applies <typeparamref name="TAlpha"/> to each RGBA pixel of the remainder of a conversion to bytes, and converts it.
    /// </summary>
    /// <typeparam name="TAlpha">The alpha step for each pixel.</typeparam>
    /// <param name="source">The floats. The length is a multiple of 4 for an alpha step other than straight.</param>
    /// <param name="destination">The bytes.</param>
    /// <param name="scale">The factor applied before conversion.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ConvertFloatToByteRemainder<TAlpha>(ReadOnlySpan<float> source, Span<byte> destination, float scale)
        where TAlpha : struct, PixelFormats.PixelOperations.IAlphaOperator
    {
        if (typeof(TAlpha) == typeof(PixelFormats.PixelOperations.NoAlphaOperator))
        {
            ConvertFloatToByteRemainder(source, destination, scale);
            return;
        }

        ref float sBase = ref MemoryMarshal.GetReference(source);
        ref byte dBase = ref MemoryMarshal.GetReference(destination);
        for (nuint i = 0; i < (uint)source.Length; i += 4)
        {
            // The alpha step runs on one pixel in a register. The source span stays unchanged.
            Vector128<float> pixel = TAlpha.Apply(Vector128.LoadUnsafe(ref sBase, i));
            Unsafe.Add(ref dBase, i) = ConvertToByte(pixel.GetElement(0), scale);
            Unsafe.Add(ref dBase, i + 1) = ConvertToByte(pixel.GetElement(1), scale);
            Unsafe.Add(ref dBase, i + 2) = ConvertToByte(pixel.GetElement(2), scale);
            Unsafe.Add(ref dBase, i + 3) = ConvertToByte(pixel.GetElement(3), scale);
        }
    }

    /// <summary>
    /// Converts the floats that the vector paths leave to bytes, one float at a time.
    /// </summary>
    /// <param name="source">The floats.</param>
    /// <param name="destination">The bytes. The length is the length of <paramref name="source"/>.</param>
    /// <param name="scale">The factor that multiplies each float before the conversion.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ConvertFloatToByteRemainder(ReadOnlySpan<float> source, Span<byte> destination, float scale)
    {
        ref float sBase = ref MemoryMarshal.GetReference(source);
        ref byte dBase = ref MemoryMarshal.GetReference(destination);

        for (int i = 0; i < source.Length; i++)
        {
            Unsafe.Add(ref dBase, (uint)i) = ConvertToByte(Unsafe.Add(ref sBase, (uint)i), scale);
        }
    }

    /// <summary>
    /// Scales a float, then rounds it to the nearest byte value. A value halfway between two bytes rounds to the even byte.
    /// A value outside the byte range clamps to 0 or 255.
    /// </summary>
    /// <param name="value">The float.</param>
    /// <param name="scale">The factor that multiplies the float.</param>
    /// <returns>The byte.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte ConvertToByte(float value, float scale) => (byte)MathF.Round(ColorNumerics.ClampToFinite(value * scale, 0, byte.MaxValue));
}
