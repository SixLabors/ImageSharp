// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Common.Helpers.Shuffle;
using SixLabors.ImageSharp.PixelFormats.Operations.Converters;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Luminance;

/// <summary>
/// Converts an unsigned 16-bit luminance component and optional 16-bit alpha in either order.
/// </summary>
/// <typeparam name="TPixel">The stored pixel format.</typeparam>
public class LuminanceUInt16PixelOperations<TPixel> : LuminancePixelOperations<TPixel, ushort>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <inheritdoc/>
    internal override void Read(ReadOnlySpan<TPixel> source, Span<InlineArray4<uint>> destination)
    {
        // Store four words per pixel at the end of the destination. Expand them to 32-bit codes from the start.
        // Each group fits before the next unread input, so the conversion needs no second buffer.
        Span<uint> codes = MemoryMarshal.Cast<InlineArray4<uint>, uint>(destination);
        Span<ushort> block = MemoryMarshal.Cast<InlineArray4<uint>, ushort>(destination)[^(source.Length * 4)..];

        PixelConverter.UInt16Writer<TPixel, Reader<ushort>>.Store<XYZWShuffle4, Vector64<ushort>>(
            source,
            MemoryMarshal.Cast<ushort, Vector64<ushort>>(block));

        PixelConverter.ScaleUnorm16To32(block, codes);
    }

    /// <inheritdoc/>
    /// <remarks>Round the luminance after the weighted sum.</remarks>
    internal override TPixel Write(InlineArray4<uint> source, bool associated, uint rgbDenominator)
        => CreatePixel(
            PixelConverter.GetLuminance<ushort>(source, associated, rgbDenominator),
            ColorNumerics.From32BitTo16Bit(source[3]));

    /// <inheritdoc/>
    internal override void Write(Span<InlineArray4<uint>> source, Span<TPixel> destination, bool associated, uint rgbDenominator)
        => PixelConverter.WriteLuminance<TPixel, ushort>(source, destination, associated, rgbDenominator);

    /// <inheritdoc/>
    protected override TPixel Pack(Vector4 source)
        => PackLuminance(Apply<WriteUnassociatedUnormOperator<ushort>>(source));

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected sealed override void Unpack<TCurve>(ReadOnlySpan<TPixel> source, Span<Vector4> destination)
    {
        ref ushort sourceBase = ref Unsafe.As<TPixel, ushort>(ref MemoryMarshal.GetReference(source));
        ref Vector4 destinationBase = ref MemoryMarshal.GetReference(destination);
        int length = source.Length;
        int i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            // Widen 32 words into two 16-lane float vectors. Expand each sample
            // luminance vector once, and replicate into 32 [L, L, L, 1] pixel vectors via shared shuffles.
            int samplesPerVector = Vector512<ushort>.Count;
            int oneVectorFromEnd = length - samplesPerVector;

            for (; i <= oneVectorFromEnd; i += samplesPerVector)
            {
                Vector512<ushort> packed = Vector512.LoadUnsafe(ref sourceBase, (nuint)i);
                (Vector512<uint> lower, Vector512<uint> upper) = Vector512.Widen(packed);

                StoreLuminanceVectors(
                    TCurve.Expand(SimdUtils.UInt16ToNormalizedFloat(lower)),
                    ref Unsafe.Add(ref destinationBase, (nuint)i));

                StoreLuminanceVectors(
                    TCurve.Expand(SimdUtils.UInt16ToNormalizedFloat(upper)),
                    ref Unsafe.Add(ref destinationBase, (nuint)(i + (samplesPerVector / 2))));
            }
        }

        // Drain any remaining 16-pixel group (or all 16-pixel groups when 512-bit SIMD is unavailable).
        if (Vector256.IsHardwareAccelerated)
        {
            int samplesPerVector = Vector256<ushort>.Count;
            int oneVectorFromEnd = length - samplesPerVector;

            for (; i <= oneVectorFromEnd; i += samplesPerVector)
            {
                // Widen 16 words to two 8-lane float vectors and expand before broadcasting.
                Vector256<ushort> packed = Vector256.LoadUnsafe(ref sourceBase, (nuint)i);
                (Vector256<uint> lower, Vector256<uint> upper) = Vector256.Widen(packed);

                StoreLuminanceVectors(
                    TCurve.Expand(SimdUtils.UInt16ToNormalizedFloat(lower)),
                    ref Unsafe.Add(ref destinationBase, (nuint)i));

                StoreLuminanceVectors(
                    TCurve.Expand(SimdUtils.UInt16ToNormalizedFloat(upper)),
                    ref Unsafe.Add(ref destinationBase, (nuint)(i + (samplesPerVector / 2))));
            }
        }

        // Drain any remaining 8-pixel group (or all 8-pixel groups when 256-bit SIMD is unavailable).
        if (Vector128.IsHardwareAccelerated)
        {
            int samplesPerVector = Vector128<ushort>.Count;
            int oneVectorFromEnd = length - samplesPerVector;

            for (; i <= oneVectorFromEnd; i += samplesPerVector)
            {
                // Widen eight words to two 4-lane float vectors and expand before broadcasting.
                Vector128<ushort> packed = Vector128.LoadUnsafe(ref sourceBase, (nuint)i);
                (Vector128<uint> lower, Vector128<uint> upper) = Vector128.Widen(packed);

                StoreLuminanceVectors(
                    TCurve.Expand(SimdUtils.UInt16ToNormalizedFloat(lower)),
                    ref Unsafe.Add(ref destinationBase, (nuint)i));

                StoreLuminanceVectors(
                    TCurve.Expand(SimdUtils.UInt16ToNormalizedFloat(upper)),
                    ref Unsafe.Add(ref destinationBase, (nuint)(i + (samplesPerVector / 2))));
            }
        }

        // Use the same division and curve for the remaining pixels.
        // Without SIMD, this loop processes the entire row.
        for (; i < length; i++)
        {
            float luminance = TCurve.Expand(NormalizeOperator<ushort>.Apply(Unsafe.Add(ref sourceBase, (nuint)i)));
            Unsafe.Add(ref destinationBase, (nuint)i) = new Vector4(luminance, luminance, luminance, 1F);
        }
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected sealed override void Unpack<TCurve, TAlpha>(ReadOnlySpan<TPixel> source, Span<Vector4> destination)
    {
        // Each lane holds two consecutive words. Select luminance from the low or high word
        // before expanding it. The alpha plane needs only normalization.
        ref uint input = ref Unsafe.As<TPixel, uint>(ref MemoryMarshal.GetReference(source));
        ref float output = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(destination));
        int i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            nuint groups = (source.Length - i).Vector512Count<uint>();
            Vector512<uint> mask = Vector512.Create((uint)ushort.MaxValue);

            // One register contains 16 pixels. Masking and shifting separate the two word components.
            // Both values fit signed int, so conversion avoids the extra work needed for the full uint range.
            // The two-part reciprocal gives the same float as the single-pixel division by 65535. A single rounded
            // reciprocal can change the last bit.
            for (nuint group = 0; group < groups; group++, i += Vector512<uint>.Count)
            {
                Vector512<uint> packed = Vector512.LoadUnsafe(ref input, (uint)i);
                Vector512<float> luminance = SimdUtils.UInt16ToNormalizedFloat(packed & mask);
                Vector512<float> alpha = SimdUtils.UInt16ToNormalizedFloat(packed >>> 16);
                OrderPair(ref luminance, ref alpha);
                luminance = TCurve.Expand(luminance);

                // Replicate luminance into RGB and retain the pixel's independent alpha. Each output vector is [L, L, L, A].
                SimdUtils.Interleave4<TAlpha>(luminance, luminance, luminance, alpha, ref Unsafe.Add(ref output, (nuint)i * 4));
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint groups = (source.Length - i).Vector256Count<uint>();
            Vector256<uint> mask = Vector256.Create((uint)ushort.MaxValue);

            // One register contains 8 pixels. Masking and shifting separate the two word components.
            // Both values fit signed int, so conversion avoids the extra work needed for the full uint range.
            // The two-part reciprocal gives the same float as the single-pixel division by 65535. A single rounded
            // reciprocal can change the last bit.
            for (nuint group = 0; group < groups; group++, i += Vector256<uint>.Count)
            {
                Vector256<uint> packed = Vector256.LoadUnsafe(ref input, (uint)i);
                Vector256<float> luminance = SimdUtils.UInt16ToNormalizedFloat(packed & mask);
                Vector256<float> alpha = SimdUtils.UInt16ToNormalizedFloat(packed >>> 16);
                OrderPair(ref luminance, ref alpha);
                luminance = TCurve.Expand(luminance);

                // Replicate luminance into RGB and retain the pixel's independent alpha. Each output vector is [L, L, L, A].
                SimdUtils.Interleave4<TAlpha>(luminance, luminance, luminance, alpha, ref Unsafe.Add(ref output, (nuint)i * 4));
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint groups = (source.Length - i).Vector128Count<uint>();
            Vector128<uint> mask = Vector128.Create((uint)ushort.MaxValue);

            // One register contains 4 pixels. Masking and shifting separate the two word components.
            // Both values fit signed int, so conversion avoids the extra work needed for the full uint range.
            // The two-part reciprocal gives the same float as the single-pixel division by 65535. A single rounded
            // reciprocal can change the last bit.
            for (nuint group = 0; group < groups; group++, i += Vector128<uint>.Count)
            {
                Vector128<uint> packed = Vector128.LoadUnsafe(ref input, (uint)i);
                Vector128<float> luminance = SimdUtils.UInt16ToNormalizedFloat(packed & mask);
                Vector128<float> alpha = SimdUtils.UInt16ToNormalizedFloat(packed >>> 16);
                OrderPair(ref luminance, ref alpha);
                luminance = TCurve.Expand(luminance);

                // Replicate luminance into RGB and retain the pixel's independent alpha. Each output vector is [L, L, L, A].
                SimdUtils.Interleave4<TAlpha>(luminance, luminance, luminance, alpha, ref Unsafe.Add(ref output, (nuint)i * 4));
            }
        }

        // Each vector width processes complete groups. This loop handles any remaining
        // pixels, or the entire row if the processor has no SIMD support.
        for (; i < source.Length; i++)
        {
            uint packed = Unsafe.Add(ref input, (nuint)i);
            float luminance = NormalizeOperator<ushort>.Apply((ushort)packed);
            float alpha = NormalizeOperator<ushort>.Apply((ushort)(packed >> 16));
            OrderPair(ref luminance, ref alpha);
            luminance = TCurve.Expand(luminance);
            destination[i] = Apply<TAlpha>(new Vector4(luminance, luminance, luminance, alpha));
        }
    }

    /// <inheritdoc/>
    private protected sealed override void Pack<TOperator>(ReadOnlySpan<Vector4> source, Span<TPixel> destination)
    {
        ref float input = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(source));
        ref ushort output = ref Unsafe.As<TPixel, ushort>(ref MemoryMarshal.GetReference(destination));
        int i = 0;

        // Keep fractional RGB values in word units until the weighted sum is complete.
        // Round luminance and alpha independently before storing the words.
        if (Vector512.IsHardwareAccelerated)
        {
            // Four 512-bit registers hold 16 RGBA pixels. Write 16 luminance words or 16 pairs.
            nuint groups = (source.Length - i).Vector512Count<float>();

            for (nuint group = 0; group < groups; group++, i += Vector512<float>.Count)
            {
                nuint floatOffset = (nuint)i * 4;
                Vector512<float> row0 = TOperator.Apply(Vector512.LoadUnsafe(ref input, floatOffset));
                Vector512<float> row1 = TOperator.Apply(Vector512.LoadUnsafe(ref input, floatOffset + 16));
                Vector512<float> row2 = TOperator.Apply(Vector512.LoadUnsafe(ref input, floatOffset + 32));
                Vector512<float> row3 = TOperator.Apply(Vector512.LoadUnsafe(ref input, floatOffset + 48));

                // Deinterleave 16 scaled RGBA pixels into planar R, G, B, A registers in source pixel order [0..15].
                SimdUtils.Deinterleave4(row0, row1, row2, row3, out Vector512<float> r, out Vector512<float> g, out Vector512<float> b, out Vector512<float> a);

                // Evaluate BT.709 luminance in exact scalar multiply-add order and round to [0, 65535].
                Vector512<uint> lum = Vector512_.ConvertToInt32RoundToEven(Bt709LuminanceOperator.Invoke(r, g, b)).AsUInt32();
                if (HasAlpha)
                {
                    Vector512<uint> alpha = Vector512_.ConvertToInt32RoundToEven(a).AsUInt32();

                    // The low word of each lane holds the first stored component.
                    OrderPair(ref lum, ref alpha);
                    (lum | (alpha << 16)).StoreUnsafe(ref Unsafe.As<ushort, uint>(ref output), (nuint)i);
                }
                else
                {
                    // All 16 luminance lanes lie in [0, 65535], so Narrow packs 16 words (32 bytes) in lane order.
                    Vector256.Narrow(lum.GetLower(), lum.GetUpper()).StoreUnsafe(ref output, (nuint)i);
                }
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            // Four 256-bit registers hold 8 RGBA pixels. Write 8 luminance words or 8 pairs.
            nuint groups = (source.Length - i).Vector256Count<float>();

            for (nuint group = 0; group < groups; group++, i += Vector256<float>.Count)
            {
                nuint floatOffset = (nuint)i * 4;
                Vector256<float> row0 = TOperator.Apply(Vector256.LoadUnsafe(ref input, floatOffset));
                Vector256<float> row1 = TOperator.Apply(Vector256.LoadUnsafe(ref input, floatOffset + 8));
                Vector256<float> row2 = TOperator.Apply(Vector256.LoadUnsafe(ref input, floatOffset + 16));
                Vector256<float> row3 = TOperator.Apply(Vector256.LoadUnsafe(ref input, floatOffset + 24));

                // Deinterleave 8 scaled RGBA pixels into planar R, G, B, A registers in source pixel order [0..7].
                SimdUtils.Deinterleave4(row0, row1, row2, row3, out Vector256<float> r, out Vector256<float> g, out Vector256<float> b, out Vector256<float> a);

                Vector256<uint> lum = Vector256_.ConvertToInt32RoundToEven(Bt709LuminanceOperator.Invoke(r, g, b)).AsUInt32();
                if (HasAlpha)
                {
                    Vector256<uint> alpha = Vector256_.ConvertToInt32RoundToEven(a).AsUInt32();
                    OrderPair(ref lum, ref alpha);
                    (lum | (alpha << 16)).StoreUnsafe(ref Unsafe.As<ushort, uint>(ref output), (nuint)i);
                }
                else
                {
                    // Narrow 8 bounded uints -> 8 words and store 16 bytes in lane order.
                    Vector128.Narrow(lum.GetLower(), lum.GetUpper()).StoreUnsafe(ref output, (nuint)i);
                }
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            // Four 128-bit registers hold 4 RGBA pixels. Write 4 luminance words or 4 pairs.
            nuint groups = (source.Length - i).Vector128Count<float>();

            for (nuint group = 0; group < groups; group++, i += Vector128<float>.Count)
            {
                nuint floatOffset = (nuint)i * 4;
                Vector128<float> row0 = TOperator.Apply(Vector128.LoadUnsafe(ref input, floatOffset));
                Vector128<float> row1 = TOperator.Apply(Vector128.LoadUnsafe(ref input, floatOffset + 4));
                Vector128<float> row2 = TOperator.Apply(Vector128.LoadUnsafe(ref input, floatOffset + 8));
                Vector128<float> row3 = TOperator.Apply(Vector128.LoadUnsafe(ref input, floatOffset + 12));

                // Deinterleave 4 scaled RGBA pixels into planar R, G, B, A registers in source pixel order [0..3].
                SimdUtils.Deinterleave4(row0, row1, row2, row3, out Vector128<float> r, out Vector128<float> g, out Vector128<float> b, out Vector128<float> a);

                Vector128<uint> lum = Vector128_.ConvertToInt32RoundToEven(Bt709LuminanceOperator.Invoke(r, g, b)).AsUInt32();
                if (HasAlpha)
                {
                    Vector128<uint> alpha = Vector128_.ConvertToInt32RoundToEven(a).AsUInt32();
                    OrderPair(ref lum, ref alpha);
                    (lum | (alpha << 16)).StoreUnsafe(ref Unsafe.As<ushort, uint>(ref output), (nuint)i);
                }
                else
                {
                    // Narrow 4 bounded uints -> 4 low words and write exactly 8 bytes without overshoot.
                    Vector128<ushort> packed = Vector128.Narrow(lum, Vector128<uint>.Zero);
                    Unsafe.WriteUnaligned(ref Unsafe.As<ushort, byte>(ref Unsafe.Add(ref output, (nuint)i)), packed.AsUInt64().ToScalar());
                }
            }
        }

        // Use the same scale and BT.709 rounding for each remaining pixel.
        for (; i < source.Length; i++)
        {
            destination[i] = PackLuminance(Apply<TOperator>(source[i]));
        }
    }

    /// <summary>
    /// Packs one pixel in the same component units as the 16-bit luminance row.
    /// </summary>
    /// <param name="source">Straight RGBA components in word units.</param>
    /// <returns>The pixel in storage order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TPixel PackLuminance(Vector4 source)
    {
        ushort luminance = ColorNumerics.Get16BitBT709Luminance(source.X, source.Y, source.Z);
        return CreatePixel(luminance, (ushort)MathF.Round(source.W));
    }
}
