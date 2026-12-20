// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Common.Helpers.Shuffle;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp;

/// <content>
/// Converts spans of normalized and scaled floating-point components to and from 8-bit and 16-bit samples.
/// </content>
internal static partial class SimdUtils
{
    /// <summary>
    /// Reads a pixel after the format has put the components in RGBA order.
    /// </summary>
    /// <typeparam name="TComponent">The unsigned byte or word in each component.</typeparam>
    /// <typeparam name="TOperator">The operation on the four unsigned codes in float lanes.</typeparam>
    /// <param name="packed">Four packed components. Red occupies the low bits.</param>
    /// <returns>The converted pixel.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 UnpackUnsigned<TComponent, TOperator>(ulong packed)
        where TComponent : unmanaged, IUnsignedNumber<TComponent>, IMinMaxValue<TComponent>
        where TOperator : struct, IRgbaOperator
    {
        // The low four bytes or words hold R, G, B and A in that order.
        // Zero extension keeps unsigned codes positive. Each code fits exactly in a float.
        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<int> codes;
            if (Unsafe.SizeOf<TComponent>() == sizeof(byte))
            {
                // Only the first four bytes hold a pixel. The other groups are unused.
                Vector128_.Widen(Vector128.CreateScalar((uint)packed).AsByte(), out codes, out _, out _, out _);
            }
            else
            {
                codes = Vector128.WidenLower(Vector128.CreateScalar(packed).AsUInt16()).AsInt32();
            }

            return TOperator.Apply(Vector128.ConvertToSingle(codes)).AsVector4();
        }

        // Each shift moves the next code into the low bits. The mask removes the other components.
        // This gives the operator the same four values as the SIMD path.
        int bits = Unsafe.SizeOf<TComponent>() * 8;
        uint mask = uint.CreateTruncating(TComponent.MaxValue);
        Vector4 value = new(
            (uint)packed & mask,
            (uint)(packed >> bits) & mask,
            (uint)(packed >> (2 * bits)) & mask,
            (uint)(packed >> (3 * bits)) & mask);

        return TOperator.Apply(value);
    }

    /// <summary>
    /// Clamps one normalized pixel to [0, 1] and scales each component to a byte. Midpoints round to even.
    /// </summary>
    /// <param name="source">The normalized components.</param>
    /// <returns>The four bytes in RGBA order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint NormalizedFloatToByteSaturate(Vector4 source)
        => PackByteMagnitudes(Apply<WriteUnassociatedUnormOperator<byte>>(source));

    /// <summary>
    /// Rounds four byte magnitudes to the nearest integers. Midpoints round to even.
    /// </summary>
    /// <param name="value">Four finite components in [0, 255].</param>
    /// <returns>The packed RGBA bytes. Red occupies the low byte.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint PackByteMagnitudes(Vector4 value)
        => Vector128.IsHardwareAccelerated
            ? HwIntrinsics.PackByteMagnitudes(value.AsVector128())
            : (uint)MathF.Round(value.X) |
                ((uint)MathF.Round(value.Y) << 8) |
                ((uint)MathF.Round(value.Z) << 16) |
                ((uint)MathF.Round(value.W) << 24);

    /// <summary>
    /// Packs normalized components as unsigned sixteen-bit words, with saturation and midpoint-to-even rounding.
    /// </summary>
    /// <param name="source">Independent normalized components. The fourth component can also represent ink.</param>
    /// <param name="destination">Storage for one word per source component.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void NormalizedFloatToUInt16Saturate(ReadOnlySpan<float> source, Span<ushort> destination)
    {
        ref float input = ref MemoryMarshal.GetReference(source);
        ref ushort output = ref MemoryMarshal.GetReference(destination);
        int i = 0;

        // Each input lane produces one code. Each smaller width consumes the previous width's remainder.
        if (Vector512.IsHardwareAccelerated)
        {
            for (; i <= source.Length - Vector512<float>.Count; i += Vector512<float>.Count)
            {
                NormalizedFloatToUInt16Saturate(Vector512.LoadUnsafe(ref input, (uint)i)).StoreUnsafe(ref output, (uint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            for (; i <= source.Length - Vector256<float>.Count; i += Vector256<float>.Count)
            {
                NormalizedFloatToUInt16Saturate(Vector256.LoadUnsafe(ref input, (uint)i)).StoreUnsafe(ref output, (uint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; i <= source.Length - Vector128<float>.Count; i += Vector128<float>.Count)
            {
                NormalizedFloatToUInt16Saturate(Vector128.LoadUnsafe(ref input, (uint)i)).StoreUnsafe(ref output, (uint)i);
            }
        }

        for (; i < source.Length; i++)
        {
            destination[i] = (ushort)MathF.Round(WriteUnassociatedUnormOperator<ushort>.Apply(source[i]));
        }
    }

    /// <summary>
    /// Rounds each component to the nearest 16-bit code. Midpoints round to even.
    /// </summary>
    /// <param name="source">The 4 finite component values in [0, 65535].</param>
    /// <returns>The 4 codes in input order. The lower half of the narrow result contains all the codes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector64<ushort> RoundToUInt16(Vector128<float> source)
    {
        Vector128<uint> codes = Vector128_.ConvertToInt32RoundToEven(source).AsUInt32();
        return Vector128.Narrow(codes, Vector128<uint>.Zero).GetLower();
    }

    /// <summary>
    /// Rounds each component to the nearest 16-bit code. Midpoints round to even.
    /// </summary>
    /// <param name="source">The 8 finite component values in [0, 65535].</param>
    /// <returns>The 8 codes in input order. The lower half of the narrow result contains all the codes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ushort> RoundToUInt16(Vector256<float> source)
    {
        Vector256<uint> codes = Vector256_.ConvertToInt32RoundToEven(source).AsUInt32();
        return Vector256.Narrow(codes, Vector256<uint>.Zero).GetLower();
    }

    /// <summary>
    /// Rounds each component to the nearest 16-bit code. Midpoints round to even.
    /// </summary>
    /// <param name="source">The 16 finite component values in [0, 65535].</param>
    /// <returns>The 16 codes in input order. The lower half of the narrow result contains all the codes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ushort> RoundToUInt16(Vector512<float> source)
    {
        Vector512<uint> codes = Vector512_.ConvertToInt32RoundToEven(source).AsUInt32();
        return Vector512.Narrow(codes, Vector512<uint>.Zero).GetLower();
    }

    /// <summary>
    /// Packs 4 normalized components into unsigned 16-bit codes with saturation and midpoint-to-even rounding.
    /// </summary>
    /// <param name="source">The independent normalized components.</param>
    /// <returns>The packed codes in source order, with one word per input lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector64<ushort> NormalizedFloatToUInt16Saturate(Vector128<float> source)
        => RoundToUInt16(WriteUnassociatedUnormOperator<ushort>.Apply(source));

    /// <summary>
    /// Packs 8 normalized components into unsigned 16-bit codes with saturation and midpoint-to-even rounding.
    /// </summary>
    /// <param name="source">The independent normalized components.</param>
    /// <returns>The packed codes in source order, with one word per input lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ushort> NormalizedFloatToUInt16Saturate(Vector256<float> source)
        => RoundToUInt16(WriteUnassociatedUnormOperator<ushort>.Apply(source));

    /// <summary>
    /// Packs 16 normalized components into unsigned 16-bit codes with saturation and midpoint-to-even rounding.
    /// </summary>
    /// <param name="source">The independent normalized components.</param>
    /// <returns>The packed codes in source order, with one word per input lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ushort> NormalizedFloatToUInt16Saturate(Vector512<float> source)
        => RoundToUInt16(WriteUnassociatedUnormOperator<ushort>.Apply(source));

    /// <summary>
    /// Normalizes 4 unsigned 16-bit codes after widening.
    /// </summary>
    /// <param name="codes">One value from 0 to 65535 in each lane.</param>
    /// <returns>The same floats as division by 65535.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> UInt16ToNormalizedFloat(Vector128<uint> codes)
        => NormalizeOperator<ushort>.Apply(Vector128.ConvertToSingle(codes.AsInt32()));

    /// <summary>
    /// Normalizes 8 unsigned 16-bit codes after widening.
    /// </summary>
    /// <param name="codes">One value from 0 to 65535 in each lane.</param>
    /// <returns>The same floats as division by 65535.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> UInt16ToNormalizedFloat(Vector256<uint> codes)
        => NormalizeOperator<ushort>.Apply(Vector256.ConvertToSingle(codes.AsInt32()));

    /// <summary>
    /// Normalizes 16 unsigned 16-bit codes after widening.
    /// </summary>
    /// <param name="codes">One value from 0 to 65535 in each lane.</param>
    /// <returns>The same floats as division by 65535.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> UInt16ToNormalizedFloat(Vector512<uint> codes)
        => NormalizeOperator<ushort>.Apply(Vector512.ConvertToSingle(codes.AsInt32()));

    /// <summary>
    /// Converts unsigned sixteen-bit samples to floats in [0, 1] with scalar-equivalent division.
    /// </summary>
    /// <param name="source">The source component codes.</param>
    /// <param name="destination">The equally sized destination components.</param>
    public static void UInt16ToNormalizedFloat(ReadOnlySpan<ushort> source, Span<float> destination)
    {
        ref ushort input = ref MemoryMarshal.GetReference(source);
        ref float output = ref MemoryMarshal.GetReference(destination);
        int i = (int)UInt16ToFloatReduce<NormalizeOperator<ushort>>(ref input, ref output, (uint)source.Length);

        // The scalar operator handles the remaining samples or the full span without SIMD.
        for (; i < source.Length; i++)
        {
            Unsafe.Add(ref output, (uint)i) = NormalizeOperator<ushort>.Apply(Unsafe.Add(ref input, (uint)i));
        }
    }

    /// <summary>
    /// Widens consecutive unsigned words and applies the selected operation to complete vectors.
    /// </summary>
    /// <typeparam name="TOperator">The operation on component codes in float lanes.</typeparam>
    /// <param name="input">The first source word.</param>
    /// <param name="output">The first output component.</param>
    /// <param name="count">The number of components in each buffer.</param>
    /// <returns>The number of components written. The caller handles the remaining samples.</returns>
    public static nuint UInt16ToFloatReduce<TOperator>(ref ushort input, ref float output, nuint count)
        where TOperator : struct, IRgbaOperator
    {
        // A half-width load supplies exactly one word per output float. WidenLower ignores the unused upper half.
        // Each smaller width starts at the first unconverted word. No load needs an aligned address.
        // For RGBA input, each group contains whole pixels. The operator can use the original alpha in each group.
        nuint i = 0;
        if (Vector512.IsHardwareAccelerated)
        {
            nuint end = count & ~(nuint)(Vector512<float>.Count - 1);
            for (; i < end; i += (uint)Vector512<float>.Count)
            {
                Vector256<ushort> codes = Vector256.LoadUnsafe(ref input, i);
                Vector512<uint> widened = Vector512.WidenLower(codes.ToVector512Unsafe());
                TOperator.Apply(Vector512.ConvertToSingle(widened.AsInt32())).StoreUnsafe(ref output, i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint end = count & ~(nuint)(Vector256<float>.Count - 1);
            for (; i < end; i += (uint)Vector256<float>.Count)
            {
                Vector128<ushort> codes = Vector128.LoadUnsafe(ref input, i);
                Vector256<uint> widened = Vector256.WidenLower(codes.ToVector256Unsafe());
                TOperator.Apply(Vector256.ConvertToSingle(widened.AsInt32())).StoreUnsafe(ref output, i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint end = count & ~(nuint)(Vector128<float>.Count - 1);
            for (; i < end; i += (uint)Vector128<float>.Count)
            {
                Vector64<ushort> codes = Vector64.LoadUnsafe(ref input, i);
                Vector128<uint> widened = Vector128.WidenLower(codes.ToVector128Unsafe());
                TOperator.Apply(Vector128.ConvertToSingle(widened.AsInt32())).StoreUnsafe(ref output, i);
            }
        }

        return i;
    }

    /// <summary>
    /// Converts each byte to a float in [0, 1]. Both spans must have the same length.
    /// </summary>
    /// <param name="source">The byte components.</param>
    /// <param name="destination">One float per input byte.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void ByteToNormalizedFloat(ReadOnlySpan<byte> source, Span<float> destination)
    {
        // SIMD consumes groups of four components. The same division applies to the last one to three bytes.
        // Without SIMD, this loop converts the full span.
        HwIntrinsics.ByteToNormalizedFloatReduce(ref source, ref destination);
        for (int i = 0; i < source.Length; i++)
        {
            destination[i] = NormalizeOperator<byte>.Apply(source[i]);
        }
    }

    /// <summary>
    /// Widens complete RGBA pixels and applies the selected operation to the original codes.
    /// </summary>
    /// <typeparam name="TOperator">The conversion from byte magnitudes to the requested vector.</typeparam>
    /// <typeparam name="TShuffle">The shuffle from storage order to RGBA before widening.</typeparam>
    /// <param name="source">Four bytes per pixel in storage order.</param>
    /// <param name="destination">One vector per pixel.</param>
    public static void ByteToFloat<TOperator, TShuffle>(ReadOnlySpan<byte> source, Span<Vector4> destination)
        where TOperator : struct, IRgbaOperator
        where TShuffle : struct, IComponentShuffle<byte, uint>
    {
        if (Vector128.IsHardwareAccelerated)
        {
            HwIntrinsics.ByteToFloat<TOperator, TShuffle>(source, MemoryMarshal.Cast<Vector4, float>(destination));
            return;
        }

        // The input can occupy the end of the output. Load all four bytes before the store.
        ReadOnlySpan<uint> packed = MemoryMarshal.Cast<byte, uint>(source);
        for (int i = 0; i < packed.Length; i++)
        {
            destination[i] = UnpackUnsigned<byte, TOperator>(TShuffle.Invoke(packed[i]));
        }
    }

    /// <summary>
    /// Clamps each normalized component to [0, 1], scales by 255 and rounds to the nearest byte with ties to even.
    /// Both spans must have the same length. The last group can contain fewer than four components.
    /// </summary>
    /// <param name="source">The normalized components.</param>
    /// <param name="destination">One byte per input component.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static void NormalizedFloatToByteSaturate(ReadOnlySpan<float> source, Span<byte> destination)
        => PackByteMagnitudes<WriteUnassociatedUnormOperator<byte>, XYZWShuffle4>(source, destination);

    /// <summary>
    /// Clamps byte magnitudes to [0, 255] and rounds to the nearest byte with ties to even.
    /// </summary>
    /// <param name="source">The byte magnitudes.</param>
    /// <param name="destination">One byte per input component.</param>
    public static void FloatToByteSaturate(ReadOnlySpan<float> source, Span<byte> destination)
        => PackByteMagnitudes<ClampByteOperator, XYZWShuffle4>(source, destination);

    /// <summary>
    /// Applies the operation to complete groups of four and rounds the resulting byte magnitudes.
    /// Only independent components with an identity shuffle can end in a partial group.
    /// </summary>
    /// <typeparam name="TOperator">The operation that produces finite values in [0, 255].</typeparam>
    /// <typeparam name="TShuffle">The shuffle from RGBA to storage order after packing.</typeparam>
    /// <param name="source">The source components.</param>
    /// <param name="destination">One byte per input component.</param>
    public static void PackByteMagnitudes<TOperator, TShuffle>(ReadOnlySpan<float> source, Span<byte> destination)
        where TOperator : struct, IRgbaOperator
        where TShuffle : struct, IComponentShuffle<byte, uint>
    {
        DebugGuard.IsTrue(source.Length == destination.Length, nameof(source), "Input spans must be of same length!");

        int count = source.Length - Numerics.ModuloP2(source.Length, 4);
        if (Vector128.IsHardwareAccelerated)
        {
            HwIntrinsics.PackByteMagnitudes<TOperator, TShuffle>(source[..count], destination[..count]);
        }
        else
        {
            ReadOnlySpan<Vector4> pixels = MemoryMarshal.Cast<float, Vector4>(source);
            Span<uint> packed = MemoryMarshal.Cast<byte, uint>(destination);
            for (int i = 0; i < pixels.Length; i++)
            {
                packed[i] = TShuffle.Invoke(PackByteMagnitudes(TOperator.Apply(pixels[i])));
            }
        }

        // The final one to three values share no alpha or channel order. Zero fills the unused lanes.
        // Each shift exposes the next result byte. The loop stops before the padding.
        if (count < source.Length)
        {
            Vector4 tail = default;
            source[count..].CopyTo(MemoryMarshal.CreateSpan(ref tail.X, 4));
            uint bytes = PackByteMagnitudes(Apply<TOperator>(tail));
            for (int i = count; i < source.Length; i++)
            {
                destination[i] = (byte)bytes;
                bytes >>= 8;
            }
        }
    }

    /// <summary>
    /// Bounds components that are already in byte units. This conversion needs no scale.
    /// </summary>
    public readonly struct ClampByteOperator : IRgbaOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 Apply(Vector4 source)
            => ColorNumerics.ClampToFinite(source, Vector4.Zero, new Vector4(byte.MaxValue));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> source)
            => ColorNumerics.ClampToFinite(source, Vector128<float>.Zero, Vector128.Create((float)byte.MaxValue));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> source)
            => ColorNumerics.ClampToFinite(source, Vector256<float>.Zero, Vector256.Create((float)byte.MaxValue));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> source)
            => ColorNumerics.ClampToFinite(source, Vector512<float>.Zero, Vector512.Create((float)byte.MaxValue));
    }
}
