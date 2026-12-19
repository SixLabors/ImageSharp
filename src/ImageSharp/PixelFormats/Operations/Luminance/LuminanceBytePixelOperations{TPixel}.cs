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
/// Converts one luminance byte and an optional alpha byte in either order.
/// </summary>
/// <typeparam name="TPixel">The stored pixel format.</typeparam>
public class LuminanceBytePixelOperations<TPixel> : LuminancePixelOperations<TPixel, byte>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <inheritdoc/>
    internal override bool IsLuminanceByte => !HasAlpha;

    /// <inheritdoc/>
    internal override void Read(ReadOnlySpan<TPixel> source, Span<InlineArray4<uint>> destination)
    {
        // Store four bytes per pixel at the end of the destination. Expand them to 32-bit codes from the start.
        // Each group fits before the next unread input, so the conversion needs no second buffer.
        Span<uint> codes = MemoryMarshal.Cast<InlineArray4<uint>, uint>(destination);
        Span<byte> block = MemoryMarshal.AsBytes(destination)[^(source.Length * 4)..];

        PixelConverter.ByteWriter<TPixel, Reader<byte>>.Store<XYZWShuffle4, uint>(source, MemoryMarshal.Cast<byte, uint>(block));
        PixelConverter.ScaleUnorm8To32(block, codes);
    }

    /// <inheritdoc/>
    internal override TPixel Write(InlineArray4<uint> source, bool associated, uint rgbDenominator)
    {
        // Round each straight color to a byte before the weighted sum. The 16-bit conversion rounds after the sum.
        if (associated)
        {
            source = PixelConverter.ScalePixel(source, sourceAssociated: true, destinationAssociated: false, maximum: uint.MaxValue);
        }

        byte luminance = ColorNumerics.Get8BitBT709Luminance(
            ColorNumerics.From32BitTo8Bit(source[0]),
            ColorNumerics.From32BitTo8Bit(source[1]),
            ColorNumerics.From32BitTo8Bit(source[2]));

        return CreatePixel(luminance, ColorNumerics.From32BitTo8Bit(source[3]));
    }

    /// <inheritdoc/>
    internal override void Write(Span<InlineArray4<uint>> source, Span<TPixel> destination, bool associated, uint rgbDenominator)
    {
        if (associated)
        {
            PixelConverter.ScalePixels(source, MemoryMarshal.Cast<InlineArray4<uint>, uint>(source), sourceAssociated: true, destinationAssociated: false);
        }

        PixelConverter.ReduceWideLuminance(source, destination);
    }

    /// <inheritdoc/>
    protected override TPixel Pack(Vector4 source)
        => PackLuminance(Apply<WriteUnassociatedUnormOperator<byte>>(source));

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected sealed override void Unpack<TCurve>(ReadOnlySpan<TPixel> source, Span<Vector4> destination)
    {
        ref byte sourceBase = ref Unsafe.As<TPixel, byte>(ref MemoryMarshal.GetReference(source));
        ref Vector4 destinationBase = ref MemoryMarshal.GetReference(destination);
        int i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            // Process 16 luminance bytes per step: widen to 16 floats, normalize with the bit-exact two-part reciprocal,
            // expand all 16 scalar luminance lanes once, then broadcast each lane to [L, L, L, 1] via shared shuffles.
            const int pixelsPerStep = 16;

            for (; i <= source.Length - pixelsPerStep; i += pixelsPerStep)
            {
                Vector512<int> integers = Vector512_.Widen(Vector128.LoadUnsafe(ref sourceBase, (nuint)i));
                Vector512<float> luminance = TCurve.Expand(NormalizeOperator<byte>.Apply(Vector512.ConvertToSingle(integers)));
                StoreLuminanceVectors(luminance, ref Unsafe.Add(ref destinationBase, (nuint)i));
            }
        }

        // Drain any remaining 8-pixel group (or all 8-pixel groups when 512-bit SIMD is unavailable).
        if (Vector256.IsHardwareAccelerated)
        {
            const int pixelsPerStep = 8;

            for (; i <= source.Length - pixelsPerStep; i += pixelsPerStep)
            {
                Vector256<int> integers = Vector256_.Widen(Vector64.LoadUnsafe(ref sourceBase, (nuint)i));
                Vector256<float> luminance = TCurve.Expand(NormalizeOperator<byte>.Apply(Vector256.ConvertToSingle(integers)));
                StoreLuminanceVectors(luminance, ref Unsafe.Add(ref destinationBase, (nuint)i));
            }
        }

        // Drain any remaining 4-pixel group (or all 4-pixel groups when 256-bit SIMD is unavailable).
        if (Vector128.IsHardwareAccelerated)
        {
            const int pixelsPerStep = 4;

            for (; i <= source.Length - pixelsPerStep; i += pixelsPerStep)
            {
                // Read exactly 4 bytes without reading past the group, zero-extend byte -> ushort -> int -> float,
                // expand 4 luminance lanes once, and broadcast into 4 [L, L, L, 1] stores without lane extraction.
                uint packed = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref sourceBase, (nuint)i));
                Vector128<int> integers = Vector128.WidenLower(Vector128.WidenLower(Vector128.CreateScalarUnsafe(packed).AsByte())).AsInt32();
                Vector128<float> luminance = TCurve.Expand(NormalizeOperator<byte>.Apply(Vector128.ConvertToSingle(integers)));
                StoreLuminanceVectors(luminance, ref Unsafe.Add(ref destinationBase, (nuint)i));
            }
        }

        // Use the same division and curve for the remaining pixels.
        // Without SIMD, this loop processes the entire row.
        for (; i < source.Length; i++)
        {
            float rgb = TCurve.Expand(NormalizeOperator<byte>.Apply(Unsafe.Add(ref sourceBase, (nuint)i)));
            Unsafe.Add(ref destinationBase, (nuint)i) = new Vector4(rgb, rgb, rgb, 1F);
        }
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected sealed override void Unpack<TCurve, TAlpha>(ReadOnlySpan<TPixel> source, Span<Vector4> destination)
    {
        ref ushort sourceWords = ref Unsafe.As<TPixel, ushort>(ref MemoryMarshal.GetReference(source));
        ref float output = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(destination));
        int i = 0;

        // Split each pair into two planes in storage order. Select luminance before applying the curve
        // so that alpha stays linear and the curve runs only once per pixel.
        if (Vector512.IsHardwareAccelerated)
        {
            // Widen 16 pairs to separate the low and high bytes of each pixel.
            const int pixelsPerStep = 16;
            Vector512<uint> lowByteMask = Vector512.Create(0xFFU);

            for (; i <= source.Length - pixelsPerStep; i += pixelsPerStep)
            {
                Vector512<uint> packed = Vector512.WidenLower(Vector256.LoadUnsafe(ref sourceWords, (nuint)i).ToVector512());
                Vector512<float> lum = NormalizeOperator<byte>.Apply(Vector512.ConvertToSingle((packed & lowByteMask).AsInt32()));
                Vector512<float> alpha = NormalizeOperator<byte>.Apply(Vector512.ConvertToSingle((packed >>> 8).AsInt32()));
                OrderPair(ref lum, ref alpha);
                lum = TCurve.Expand(lum);

                // Replicate expanded luminance into R, G, B and pair with alpha, applying TAlpha in registers before storing 64 floats.
                SimdUtils.Interleave4<TAlpha>(lum, lum, lum, alpha, ref Unsafe.Add(ref output, (nuint)i * 4));
            }
        }

        // Drain any remaining 8-pixel group (or all 8-pixel groups when 512-bit SIMD is unavailable).
        if (Vector256.IsHardwareAccelerated)
        {
            const int pixelsPerStep = 8;
            Vector256<uint> lowByteMask = Vector256.Create(0xFFU);

            for (; i <= source.Length - pixelsPerStep; i += pixelsPerStep)
            {
                Vector256<uint> packed = Vector256.WidenLower(Vector128.LoadUnsafe(ref sourceWords, (nuint)i).ToVector256());
                Vector256<float> lum = NormalizeOperator<byte>.Apply(Vector256.ConvertToSingle((packed & lowByteMask).AsInt32()));
                Vector256<float> alpha = NormalizeOperator<byte>.Apply(Vector256.ConvertToSingle((packed >>> 8).AsInt32()));
                OrderPair(ref lum, ref alpha);
                lum = TCurve.Expand(lum);

                // Interleave 8 [L, L, L, A] pixels, apply TAlpha in registers, and store 32 floats.
                SimdUtils.Interleave4<TAlpha>(lum, lum, lum, alpha, ref Unsafe.Add(ref output, (nuint)i * 4));
            }
        }

        // Drain any remaining 4-pixel group (or all 4-pixel groups when 256-bit SIMD is unavailable).
        if (Vector128.IsHardwareAccelerated)
        {
            const int pixelsPerStep = 4;
            Vector128<uint> lowByteMask = Vector128.Create(0xFFU);

            for (; i <= source.Length - pixelsPerStep; i += pixelsPerStep)
            {
                // Load only the eight bytes in the remaining group of four pixels.
                Vector128<uint> packed = Vector128.WidenLower(Vector64.LoadUnsafe(ref sourceWords, (nuint)i).ToVector128());
                Vector128<float> lum = NormalizeOperator<byte>.Apply(Vector128.ConvertToSingle((packed & lowByteMask).AsInt32()));
                Vector128<float> alpha = NormalizeOperator<byte>.Apply(Vector128.ConvertToSingle((packed >>> 8).AsInt32()));
                OrderPair(ref lum, ref alpha);
                lum = TCurve.Expand(lum);

                // Interleave 4 [L, L, L, A] pixels, apply TAlpha in registers, and store 16 floats.
                SimdUtils.Interleave4<TAlpha>(lum, lum, lum, alpha, ref Unsafe.Add(ref output, (nuint)i * 4));
            }
        }

        // Apply the curve before the alpha operation, as in the vector groups.
        // Without SIMD, this loop starts at the first pixel.
        for (; i < source.Length; i++)
        {
            uint packed = Unsafe.Add(ref sourceWords, (nuint)i);
            float lum = NormalizeOperator<byte>.Apply(packed & 0xFFU);
            float alpha = NormalizeOperator<byte>.Apply(packed >>> 8);
            OrderPair(ref lum, ref alpha);
            lum = TCurve.Expand(lum);
            destination[i] = Apply<TAlpha>(new Vector4(lum, lum, lum, alpha));
        }
    }

    /// <inheritdoc/>
    private protected sealed override void Pack<TOperator>(ReadOnlySpan<Vector4> source, Span<TPixel> destination)
    {
        ref float input = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(source));
        ref byte output = ref Unsafe.As<TPixel, byte>(ref MemoryMarshal.GetReference(destination));
        int i = 0;

        // The input operator clamps before scaling. Round RGB to bytes before calculating luminance.
        // Deinterleave the rounded channels so each lane holds one pixel throughout the calculation.
        if (Vector512.IsHardwareAccelerated)
        {
            // Four 512-bit registers hold 16 RGBA pixels. Write 16 luminance bytes or 16 pairs.
            nuint groups = (source.Length - i).Vector512Count<float>();

            for (nuint group = 0; group < groups; group++, i += Vector512<float>.Count)
            {
                // Quantize all four channels to integer floats in [0, 255] before deinterleaving so BT.709 receives
                // the same rounded 8-bit RGB values as ColorNumerics.Get8BitBT709Luminance(byte, byte, byte).
                nuint floatOffset = (nuint)i * 4;
                Vector512<float> row0 = Vector512.Round(TOperator.Apply(Vector512.LoadUnsafe(ref input, floatOffset)));
                Vector512<float> row1 = Vector512.Round(TOperator.Apply(Vector512.LoadUnsafe(ref input, floatOffset + 16)));
                Vector512<float> row2 = Vector512.Round(TOperator.Apply(Vector512.LoadUnsafe(ref input, floatOffset + 32)));
                Vector512<float> row3 = Vector512.Round(TOperator.Apply(Vector512.LoadUnsafe(ref input, floatOffset + 48)));

                // Deinterleave 16 RGBA pixels into planar R, G, B, A registers in source pixel order [0..15].
                SimdUtils.Deinterleave4(row0, row1, row2, row3, out Vector512<float> r, out Vector512<float> g, out Vector512<float> b, out Vector512<float> a);

                // Round luminance to even, then narrow the bounded results from 32 to 16 to 8 bits.
                Vector512<uint> lumInt = Vector512_.ConvertToInt32RoundToEven(Bt709LuminanceOperator.Invoke(r, g, b)).AsUInt32();
                Vector256<ushort> lum16 = Vector256.Narrow(lumInt.GetLower(), lumInt.GetUpper());
                Vector128<byte> lum8 = Vector128.Narrow(lum16.GetLower(), lum16.GetUpper());

                if (HasAlpha)
                {
                    Vector512<uint> alphaInt = Vector512_.ConvertToInt32RoundToEven(a).AsUInt32();
                    Vector256<ushort> alpha16 = Vector256.Narrow(alphaInt.GetLower(), alphaInt.GetUpper());
                    Vector128<byte> alpha8 = Vector128.Narrow(alpha16.GetLower(), alpha16.GetUpper());

                    // Interleave the planes in storage order across two 16-byte stores.
                    OrderPair(ref lum8, ref alpha8);
                    SimdUtils.Interleave2(lum8, alpha8, ref Unsafe.Add(ref output, (nuint)i * 2));
                }
                else
                {
                    lum8.StoreUnsafe(ref output, (nuint)i);
                }
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            // Four 256-bit registers hold 8 RGBA pixels. Write 8 luminance bytes or 8 pairs.
            nuint groups = (source.Length - i).Vector256Count<float>();

            for (nuint group = 0; group < groups; group++, i += Vector256<float>.Count)
            {
                nuint floatOffset = (nuint)i * 4;
                Vector256<float> row0 = Vector256.Round(TOperator.Apply(Vector256.LoadUnsafe(ref input, floatOffset)));
                Vector256<float> row1 = Vector256.Round(TOperator.Apply(Vector256.LoadUnsafe(ref input, floatOffset + 8)));
                Vector256<float> row2 = Vector256.Round(TOperator.Apply(Vector256.LoadUnsafe(ref input, floatOffset + 16)));
                Vector256<float> row3 = Vector256.Round(TOperator.Apply(Vector256.LoadUnsafe(ref input, floatOffset + 24)));

                // Deinterleave 8 quantized RGBA pixels into planar R, G, B, A registers in source pixel order [0..7].
                SimdUtils.Deinterleave4(row0, row1, row2, row3, out Vector256<float> r, out Vector256<float> g, out Vector256<float> b, out Vector256<float> a);

                // Narrow the eight rounded values to the low eight bytes before interleaving.
                Vector256<uint> lumInt = Vector256_.ConvertToInt32RoundToEven(Bt709LuminanceOperator.Invoke(r, g, b)).AsUInt32();
                Vector128<ushort> lum16 = Vector128.Narrow(lumInt.GetLower(), lumInt.GetUpper());
                Vector128<byte> lum8 = Vector128.Narrow(lum16, Vector128<ushort>.Zero);

                if (HasAlpha)
                {
                    Vector256<uint> alphaInt = Vector256_.ConvertToInt32RoundToEven(a).AsUInt32();
                    Vector128<ushort> alpha16 = Vector128.Narrow(alphaInt.GetLower(), alphaInt.GetUpper());
                    Vector128<byte> alpha8 = Vector128.Narrow(alpha16, Vector128<ushort>.Zero);
                    OrderPair(ref lum8, ref alpha8);
                    Vector128_.UnpackLow(lum8, alpha8).StoreUnsafe(ref output, (nuint)i * 2);
                }
                else
                {
                    Unsafe.WriteUnaligned(ref Unsafe.Add(ref output, (nuint)i), lum8.AsUInt64().ToScalar());
                }
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            // Four 128-bit registers hold 4 RGBA pixels. Write 4 luminance bytes or 4 pairs.
            nuint groups = (source.Length - i).Vector128Count<float>();

            for (nuint group = 0; group < groups; group++, i += Vector128<float>.Count)
            {
                nuint floatOffset = (nuint)i * 4;
                Vector128<float> row0 = Vector128.Round(TOperator.Apply(Vector128.LoadUnsafe(ref input, floatOffset)));
                Vector128<float> row1 = Vector128.Round(TOperator.Apply(Vector128.LoadUnsafe(ref input, floatOffset + 4)));
                Vector128<float> row2 = Vector128.Round(TOperator.Apply(Vector128.LoadUnsafe(ref input, floatOffset + 8)));
                Vector128<float> row3 = Vector128.Round(TOperator.Apply(Vector128.LoadUnsafe(ref input, floatOffset + 12)));

                // Deinterleave 4 quantized RGBA pixels into planar R, G, B, A registers in source pixel order [0..3].
                SimdUtils.Deinterleave4(row0, row1, row2, row3, out Vector128<float> r, out Vector128<float> g, out Vector128<float> b, out Vector128<float> a);

                // Narrow the four rounded values to the low four bytes before interleaving.
                Vector128<uint> lumInt = Vector128_.ConvertToInt32RoundToEven(Bt709LuminanceOperator.Invoke(r, g, b)).AsUInt32();
                Vector128<ushort> lum16 = Vector128.Narrow(lumInt, Vector128<uint>.Zero);
                Vector128<byte> lum8 = Vector128.Narrow(lum16, Vector128<ushort>.Zero);

                if (HasAlpha)
                {
                    Vector128<uint> alphaInt = Vector128_.ConvertToInt32RoundToEven(a).AsUInt32();
                    Vector128<ushort> alpha16 = Vector128.Narrow(alphaInt, Vector128<uint>.Zero);
                    Vector128<byte> alpha8 = Vector128.Narrow(alpha16, Vector128<ushort>.Zero);
                    OrderPair(ref lum8, ref alpha8);
                    Unsafe.WriteUnaligned(ref Unsafe.Add(ref output, (nuint)i * 2), Vector128_.UnpackLow(lum8, alpha8).AsUInt64().ToScalar());
                }
                else
                {
                    Unsafe.WriteUnaligned(ref Unsafe.Add(ref output, (nuint)i), lum8.AsUInt32().ToScalar());
                }
            }
        }

        // Quantize each component before the BT.709 calculation, as in the SIMD groups.
        for (; i < source.Length; i++)
        {
            destination[i] = PackLuminance(Apply<TOperator>(source[i]));
        }
    }

    /// <summary>
    /// Packs one pixel in the same component units as the 8-bit luminance row.
    /// </summary>
    /// <param name="source">Straight RGBA components in byte units.</param>
    /// <returns>The pixel in storage order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TPixel PackLuminance(Vector4 source)
    {
        uint value = SimdUtils.PackByteMagnitudes(source);
        byte luminance = ColorNumerics.Get8BitBT709Luminance((byte)value, (byte)(value >> 8), (byte)(value >> 16));
        return CreatePixel(luminance, (byte)(value >> 24));
    }
}
