// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.PixelFormats.Operations.Luminance;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Converters;

/// <content>
/// Converts unsigned color components to luminance with optional alpha.
/// </content>
internal static partial class PixelConverter
{
    /// <summary>
    /// Writes BT.709 luminance and optional alpha at word precision.
    /// </summary>
    /// <typeparam name="TPixel">The destination format with one or two unsigned words.</typeparam>
    /// <param name="source">The RGBA components in their original alpha representation.</param>
    /// <param name="destination">The luminance words with optional interleaved alpha.</param>
    /// <param name="associated">Whether RGB includes alpha.</param>
    /// <param name="maximum">The common denominator of the original RGB codes.</param>
    public static void WriteLuminance16<TPixel>(ReadOnlySpan<InlineArray4<uint>> source, Span<TPixel> destination, bool associated, uint maximum)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // If the source denominator divides uint.MaxValue, expansion preserves each color fraction exactly.
        // The weighted sum can use the expanded codes and uint.MaxValue as the common denominator.
        if (uint.MaxValue % maximum == 0)
        {
            maximum = uint.MaxValue;
        }

        // ScaleWide multiplies two 16-bit halves by the common denominator.
        // Larger denominators need the full-width multiply in GetLuminance16.
        bool canScale = maximum is uint.MaxValue or <= ushort.MaxValue;
        bool hasAlpha = LuminancePixelOperations<TPixel, ushort>.HasAlpha;
        ReadOnlySpan<Vector4> input = MemoryMarshal.Cast<InlineArray4<uint>, Vector4>(source);
        ref ushort output = ref Unsafe.As<TPixel, ushort>(ref MemoryMarshal.GetReference(destination));
        int i = 0;

        // Each associated code repeats in both halves of its lane. The high word restores the color or alpha code.
        // If alpha is zero, division by 65535 preserves the original color fraction.
        // For packed fields, the weighted sum needs the common denominator of the original codes.
        if (canScale && Vector512.IsHardwareAccelerated)
        {
            for (; i <= source.Length - Vector512<uint>.Count; i += Vector512<uint>.Count)
            {
                LoadWide(input, i, out Vector512<uint> r, out Vector512<uint> g, out Vector512<uint> b, out Vector512<uint> a);
                Vector512<uint> range = Vector512.Create(maximum);
                if (associated)
                {
                    r >>>= 16;
                    g >>>= 16;
                    b >>>= 16;
                    range = a >>> 16;
                    range = Vector512.ConditionalSelect(Vector512.Equals(range, Vector512<uint>.Zero), Vector512.Create((uint)ushort.MaxValue), range);
                }
                else if (maximum != uint.MaxValue)
                {
                    r = ScaleWide(r, range);
                    g = ScaleWide(g, range);
                    b = ScaleWide(b, range);
                }

                // Each lane has room for a luminance word and an alpha word.
                Vector512<uint> luminance = Bt709LuminanceOperator.ToUInt16(r, g, b, range);
                if (hasAlpha)
                {
                    Vector512<uint> alpha = Scale32To16(a);
                    LuminancePixelOperations<TPixel, ushort>.OrderPair(ref luminance, ref alpha);
                    (luminance | (alpha << 16)).StoreUnsafe(ref Unsafe.As<ushort, uint>(ref output), (nuint)i);
                }
                else
                {
                    StorePacked(luminance, ref output, (nuint)i);
                }
            }
        }

        if (canScale && Vector256.IsHardwareAccelerated)
        {
            for (; i <= source.Length - Vector256<uint>.Count; i += Vector256<uint>.Count)
            {
                LoadWide(input, i, out Vector256<uint> r, out Vector256<uint> g, out Vector256<uint> b, out Vector256<uint> a);
                Vector256<uint> range = Vector256.Create(maximum);
                if (associated)
                {
                    r >>>= 16;
                    g >>>= 16;
                    b >>>= 16;
                    range = a >>> 16;
                    range = Vector256.ConditionalSelect(Vector256.Equals(range, Vector256<uint>.Zero), Vector256.Create((uint)ushort.MaxValue), range);
                }
                else if (maximum != uint.MaxValue)
                {
                    r = ScaleWide(r, range);
                    g = ScaleWide(g, range);
                    b = ScaleWide(b, range);
                }

                // Each lane has room for a luminance word and an alpha word.
                Vector256<uint> luminance = Bt709LuminanceOperator.ToUInt16(r, g, b, range);
                if (hasAlpha)
                {
                    Vector256<uint> alpha = Scale32To16(a);
                    LuminancePixelOperations<TPixel, ushort>.OrderPair(ref luminance, ref alpha);
                    (luminance | (alpha << 16)).StoreUnsafe(ref Unsafe.As<ushort, uint>(ref output), (nuint)i);
                }
                else
                {
                    StorePacked(luminance, ref output, (nuint)i);
                }
            }
        }

        if (canScale && Vector128.IsHardwareAccelerated)
        {
            for (; i <= source.Length - Vector128<uint>.Count; i += Vector128<uint>.Count)
            {
                LoadWide(input, i, out Vector128<uint> r, out Vector128<uint> g, out Vector128<uint> b, out Vector128<uint> a);
                Vector128<uint> range = Vector128.Create(maximum);
                if (associated)
                {
                    r >>>= 16;
                    g >>>= 16;
                    b >>>= 16;
                    range = a >>> 16;
                    range = Vector128.ConditionalSelect(Vector128.Equals(range, Vector128<uint>.Zero), Vector128.Create((uint)ushort.MaxValue), range);
                }
                else if (maximum != uint.MaxValue)
                {
                    r = ScaleWide(r, range);
                    g = ScaleWide(g, range);
                    b = ScaleWide(b, range);
                }

                // Each lane has room for a luminance word and an alpha word.
                Vector128<uint> luminance = Bt709LuminanceOperator.ToUInt16(r, g, b, range);
                if (hasAlpha)
                {
                    Vector128<uint> alpha = Scale32To16(a);
                    LuminancePixelOperations<TPixel, ushort>.OrderPair(ref luminance, ref alpha);
                    (luminance | (alpha << 16)).StoreUnsafe(ref Unsafe.As<ushort, uint>(ref output), (nuint)i);
                }
                else
                {
                    StorePacked(luminance, ref output, (nuint)i);
                }
            }
        }

        // One pixel or the remainder uses the same range as each SIMD lane.
        for (; i < source.Length; i++)
        {
            destination[i] = LuminancePixelOperations<TPixel, ushort>.CreatePixel(
                GetLuminance16(source[i], associated, maximum),
                ColorNumerics.From32BitTo16Bit(source[i][3]));
        }
    }

    /// <summary>
    /// Gets the luminance word for one pixel or a row remainder.
    /// </summary>
    /// <param name="pixel">The expanded RGBA codes.</param>
    /// <param name="associated">Whether RGB includes alpha.</param>
    /// <param name="maximum">The common denominator of the source RGB codes.</param>
    /// <returns>The luminance rounded once to 16 bits.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort GetLuminance16(InlineArray4<uint> pixel, bool associated, uint maximum)
    {
        // Keep the original ratio until after weighting. Associated components
        // repeat the same word twice. Alpha zero leaves the stored RGB unchanged.
        if (associated)
        {
            uint alpha = pixel[3] >> 16;
            return Bt709LuminanceOperator.ToUInt16(pixel[0] >> 16, pixel[1] >> 16, pixel[2] >> 16, alpha == 0 ? ushort.MaxValue : alpha);
        }

        if (maximum != uint.MaxValue)
        {
            // Restore the common range of packed fields before the weighted sum.
            pixel[0] = ColorNumerics.ScaleUnorm(pixel[0], uint.MaxValue, maximum);
            pixel[1] = ColorNumerics.ScaleUnorm(pixel[1], uint.MaxValue, maximum);
            pixel[2] = ColorNumerics.ScaleUnorm(pixel[2], uint.MaxValue, maximum);
        }

        return Bt709LuminanceOperator.ToUInt16(pixel[0], pixel[1], pixel[2], maximum);
    }

    /// <summary>
    /// Converts straight RGBA codes to byte luminance with optional alpha.
    /// </summary>
    /// <typeparam name="TPixel">The destination format with one or two unsigned bytes.</typeparam>
    /// <param name="source">Four unsigned 32-bit components per pixel in RGBA order.</param>
    /// <param name="destination">The luminance pixels in storage order.</param>
    public static void ReduceWideLuminance<TPixel>(ReadOnlySpan<InlineArray4<uint>> source, Span<TPixel> destination)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        bool hasAlpha = LuminancePixelOperations<TPixel, byte>.HasAlpha;
        ReadOnlySpan<Vector4> input = MemoryMarshal.Cast<InlineArray4<uint>, Vector4>(source);
        ref byte output = ref Unsafe.As<TPixel, byte>(ref MemoryMarshal.GetReference(destination));
        ref ushort pairs = ref Unsafe.As<byte, ushort>(ref output);
        int i = 0;

        // The byte path rounds each RGB component to a byte before the BT.709 sum. A float represents each byte exactly.
        // Each lane then holds one luminance code. If the format stores alpha, the two bytes share one word in storage order.
        if (Vector512.IsHardwareAccelerated)
        {
            for (; i <= source.Length - Vector512<uint>.Count; i += Vector512<uint>.Count)
            {
                LoadWide(input, i, out Vector512<uint> r, out Vector512<uint> g, out Vector512<uint> b, out Vector512<uint> a);
                Vector512<float> luminance = Bt709LuminanceOperator.Invoke(
                    Vector512.ConvertToSingle(Scale32To8(r).AsInt32()),
                    Vector512.ConvertToSingle(Scale32To8(g).AsInt32()),
                    Vector512.ConvertToSingle(Scale32To8(b).AsInt32()));

                Vector512<uint> l = Vector512_.ConvertToInt32RoundToEven(luminance).AsUInt32();
                if (hasAlpha)
                {
                    // OrderPair puts the first stored component in the low byte. Each word now holds exactly one pixel.
                    Vector512<uint> alpha = Scale32To8(a);
                    LuminancePixelOperations<TPixel, byte>.OrderPair(ref l, ref alpha);
                    StorePacked(l | (alpha << 8), ref pairs, (nuint)i);
                }
                else
                {
                    Vector512_.NarrowUInt32ToByte(l).StoreUnsafe(ref output, (nuint)i);
                }
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            for (; i <= source.Length - Vector256<uint>.Count; i += Vector256<uint>.Count)
            {
                LoadWide(input, i, out Vector256<uint> r, out Vector256<uint> g, out Vector256<uint> b, out Vector256<uint> a);
                Vector256<float> luminance = Bt709LuminanceOperator.Invoke(
                    Vector256.ConvertToSingle(Scale32To8(r).AsInt32()),
                    Vector256.ConvertToSingle(Scale32To8(g).AsInt32()),
                    Vector256.ConvertToSingle(Scale32To8(b).AsInt32()));

                Vector256<uint> l = Vector256_.ConvertToInt32RoundToEven(luminance).AsUInt32();
                if (hasAlpha)
                {
                    Vector256<uint> alpha = Scale32To8(a);
                    LuminancePixelOperations<TPixel, byte>.OrderPair(ref l, ref alpha);
                    StorePacked(l | (alpha << 8), ref pairs, (nuint)i);
                }
                else
                {
                    Vector256_.NarrowUInt32ToByte(l).GetLower().StoreUnsafe(ref output, (nuint)i);
                }
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; i <= source.Length - Vector128<uint>.Count; i += Vector128<uint>.Count)
            {
                LoadWide(input, i, out Vector128<uint> r, out Vector128<uint> g, out Vector128<uint> b, out Vector128<uint> a);
                Vector128<float> luminance = Bt709LuminanceOperator.Invoke(
                    Vector128.ConvertToSingle(Scale32To8(r).AsInt32()),
                    Vector128.ConvertToSingle(Scale32To8(g).AsInt32()),
                    Vector128.ConvertToSingle(Scale32To8(b).AsInt32()));

                Vector128<uint> l = Vector128_.ConvertToInt32RoundToEven(luminance).AsUInt32();
                if (hasAlpha)
                {
                    Vector128<uint> alpha = Scale32To8(a);
                    LuminancePixelOperations<TPixel, byte>.OrderPair(ref l, ref alpha);
                    StorePacked(l | (alpha << 8), ref pairs, (nuint)i);
                }
                else
                {
                    Unsafe.WriteUnaligned(ref Unsafe.Add(ref output, i), Vector128_.NarrowUInt32ToByte(l).AsUInt32().ToScalar());
                }
            }
        }

        // The scalar path uses the same byte precision and component order as the vector loops.
        for (; i < source.Length; i++)
        {
            byte luminance = ColorNumerics.Get8BitBT709Luminance(
                ColorNumerics.From32BitTo8Bit(source[i][0]),
                ColorNumerics.From32BitTo8Bit(source[i][1]),
                ColorNumerics.From32BitTo8Bit(source[i][2]));

            destination[i] = LuminancePixelOperations<TPixel, byte>.CreatePixel(luminance, ColorNumerics.From32BitTo8Bit(source[i][3]));
        }
    }
}
