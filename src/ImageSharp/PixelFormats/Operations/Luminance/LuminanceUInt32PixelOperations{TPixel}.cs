// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles.Companding;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.PixelFormats.Operations.Converters;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Luminance;

/// <summary>
/// Converts an unsigned 32-bit luminance component and optional 32-bit alpha in either order.
/// </summary>
/// <typeparam name="TPixel">The stored pixel format.</typeparam>
public class LuminanceUInt32PixelOperations<TPixel> : LuminancePixelOperations<TPixel, uint>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private const float InvMax = 1.0F / uint.MaxValue;

    // A double represents every 32-bit unsigned integer exactly. A float rounds uint.MaxValue to 2^32.
    // The scale factor must preserve the upper endpoint during conversion to an integer.
    private const double Max = uint.MaxValue;

    /// <inheritdoc/>
    internal override InlineArray4<uint> Read(TPixel source)
    {
        uint luminance;
        uint alpha;
        if (HasAlpha)
        {
            // A two-component pixel stores luminance and alpha consecutively. Reorder when alpha comes first.
            InlineArray2<uint> pair = Unsafe.BitCast<TPixel, InlineArray2<uint>>(source);
            luminance = pair[0];
            alpha = pair[1];
            OrderPair(ref luminance, ref alpha);
        }
        else
        {
            // A single-component pixel stores only luminance and supplies opaque alpha.
            luminance = Unsafe.BitCast<TPixel, uint>(source);
            alpha = uint.MaxValue;
        }

        InlineArray4<uint> result = default;
        result[0] = luminance;
        result[1] = luminance;
        result[2] = luminance;
        result[3] = alpha;
        return result;
    }

    /// <inheritdoc/>
    internal override void Read(ReadOnlySpan<TPixel> source, Span<InlineArray4<uint>> destination)
    {
        // Reinterpret 32-bit unsigned codes as float lanes so SimdUtils.Interleave4 replicates [L, L, L, A] bit-for-bit.
        // Unaligned loads and stores keep every pixel in source order. Narrower loops drain the tail before scalar fallback.
        ref float output = ref Unsafe.As<InlineArray4<uint>, float>(ref MemoryMarshal.GetReference(destination));
        int i = 0;

        if (!HasAlpha)
        {
            ref uint input = ref Unsafe.As<TPixel, uint>(ref MemoryMarshal.GetReference(source));

            if (Vector512.IsHardwareAccelerated)
            {
                // Load 16 luminance codes (64 bytes) and expand them to 16 RGBA quads (256 bytes) with opaque alpha.
                Vector512<float> opaque = Vector512.Create(uint.MaxValue).AsSingle();
                nuint groups = (source.Length - i).Vector512Count<uint>();

                for (nuint group = 0; group < groups; group++, i += Vector512<uint>.Count)
                {
                    Vector512<float> l = Vector512.LoadUnsafe(ref input, (nuint)i).AsSingle();
                    SimdUtils.Interleave4(l, l, l, opaque, ref Unsafe.Add(ref output, (nuint)i * 4));
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                // Drain remaining 8-pixel groups (32 bytes -> 128 bytes) with the same [L, L, L, uint.MaxValue] layout.
                Vector256<float> opaque = Vector256.Create(uint.MaxValue).AsSingle();
                nuint groups = (source.Length - i).Vector256Count<uint>();

                for (nuint group = 0; group < groups; group++, i += Vector256<uint>.Count)
                {
                    Vector256<float> l = Vector256.LoadUnsafe(ref input, (nuint)i).AsSingle();
                    SimdUtils.Interleave4(l, l, l, opaque, ref Unsafe.Add(ref output, (nuint)i * 4));
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                // Drain remaining 4-pixel groups (16 bytes -> 64 bytes) so at most 3 pixels remain for the scalar loop.
                Vector128<float> opaque = Vector128.Create(uint.MaxValue).AsSingle();
                nuint groups = (source.Length - i).Vector128Count<uint>();

                for (nuint group = 0; group < groups; group++, i += Vector128<uint>.Count)
                {
                    Vector128<float> l = Vector128.LoadUnsafe(ref input, (nuint)i).AsSingle();
                    SimdUtils.Interleave4(l, l, l, opaque, ref Unsafe.Add(ref output, (nuint)i * 4));
                }
            }
        }
        else
        {
            ref int input = ref Unsafe.As<TPixel, int>(ref MemoryMarshal.GetReference(source));

            if (Vector512.IsHardwareAccelerated)
            {
                // Two 512-bit loads read 16 interleaved (L, A) or (A, L) pairs (32 uints).
                // Deinterleave2 separates even and odd components into planar registers before OrderPair aligns L and A.
                nuint groups = (source.Length - i).Vector512Count<uint>();

                for (nuint group = 0; group < groups; group++, i += Vector512<uint>.Count)
                {
                    nuint offset = (nuint)i * 2;
                    SimdUtils.Deinterleave2(
                        Vector512.LoadUnsafe(ref input, offset),
                        Vector512.LoadUnsafe(ref input, offset + (uint)Vector512<int>.Count),
                        out Vector512<int> first,
                        out Vector512<int> second);

                    Vector512<float> l = first.AsSingle();
                    Vector512<float> a = second.AsSingle();
                    OrderPair(ref l, ref a);
                    SimdUtils.Interleave4(l, l, l, a, ref Unsafe.Add(ref output, (nuint)i * 4));
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                // Drain remaining 8-pixel paired groups (2x256-bit loads -> 8 planar L and A lanes -> 8 RGBA quads).
                nuint groups = (source.Length - i).Vector256Count<uint>();

                for (nuint group = 0; group < groups; group++, i += Vector256<uint>.Count)
                {
                    nuint offset = (nuint)i * 2;
                    SimdUtils.Deinterleave2(
                        Vector256.LoadUnsafe(ref input, offset),
                        Vector256.LoadUnsafe(ref input, offset + (uint)Vector256<int>.Count),
                        out Vector256<int> first,
                        out Vector256<int> second);

                    Vector256<float> l = first.AsSingle();
                    Vector256<float> a = second.AsSingle();
                    OrderPair(ref l, ref a);
                    SimdUtils.Interleave4(l, l, l, a, ref Unsafe.Add(ref output, (nuint)i * 4));
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                // Drain remaining 4-pixel paired groups (2x128-bit loads -> 4 planar L and A lanes -> 4 RGBA quads).
                nuint groups = (source.Length - i).Vector128Count<uint>();

                for (nuint group = 0; group < groups; group++, i += Vector128<uint>.Count)
                {
                    nuint offset = (nuint)i * 2;
                    SimdUtils.Deinterleave2(
                        Vector128.LoadUnsafe(ref input, offset),
                        Vector128.LoadUnsafe(ref input, offset + (uint)Vector128<int>.Count),
                        out Vector128<int> first,
                        out Vector128<int> second);

                    Vector128<float> l = first.AsSingle();
                    Vector128<float> a = second.AsSingle();
                    OrderPair(ref l, ref a);
                    SimdUtils.Interleave4(l, l, l, a, ref Unsafe.Add(ref output, (nuint)i * 4));
                }
            }
        }

        // Process the final 0 to 3 remainder pixels (or the full row without SIMD) with identical single-pixel logic.
        for (; i < source.Length; i++)
        {
            destination[i] = this.Read(source[i]);
        }
    }

    /// <inheritdoc/>
    internal override TPixel Write(InlineArray4<uint> source, bool associated, uint rgbDenominator)
        => CreatePixel(PixelConverter.GetLuminance<uint>(source, associated, rgbDenominator), source[3]);

    /// <inheritdoc/>
    internal override void Write(Span<InlineArray4<uint>> source, Span<TPixel> destination, bool associated, uint rgbDenominator)
        => PixelConverter.WriteLuminance<TPixel, uint>(source, destination, associated, rgbDenominator);

    /// <inheritdoc/>
    protected override Vector4 Unpack(TPixel source)
    {
        InlineArray4<uint> components = this.Read(source);
        return new Vector4(components[0], components[1], components[2], components[3]) * InvMax;
    }

    /// <inheritdoc/>
    protected override TPixel Pack(Vector4 source)
        => PackLuminance(source);

    /// <inheritdoc/>
    /// <remarks>Apply the curve and alpha steps before scaling in double precision.</remarks>
    protected internal override void FromVector4Core(
        Configuration configuration,
        ReadOnlySpan<Vector4> source,
        Span<TPixel> destination,
        PixelVectorRepresentation representation,
        bool compand)
        => this.WriteRow<IdentityOperator>(source, destination, representation, compand);

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected sealed override void Unpack<TCurve>(ReadOnlySpan<TPixel> source, Span<Vector4> destination)
    {
        ref uint sourceBase = ref Unsafe.As<TPixel, uint>(ref MemoryMarshal.GetReference(source));
        ref Vector4 destinationBase = ref MemoryMarshal.GetReference(destination);
        int length = source.Length;
        int i = 0;

        // InvMax (2^-32) is exact in binary32, so ConvertToSingle(uint) * InvMax matches scalar uint * InvMax bit-for-bit.
        // Expanding the scalar luminance plane once before replicating into [L, L, L, 1] avoids 3x redundant curve work.
        if (Vector512.IsHardwareAccelerated)
        {
            // Load 16 luminance codes, normalize and expand all 16 lanes, and broadcast into 16 opaque RGBA vectors.
            Vector512<float> scale = Vector512.Create(InvMax);
            int step = Vector512<uint>.Count;

            for (; i <= length - step; i += step)
            {
                Vector512<uint> packed = Vector512.LoadUnsafe(ref sourceBase, (nuint)i);
                StoreLuminanceVectors(
                    TCurve.Expand(Vector512.ConvertToSingle(packed) * scale),
                    ref Unsafe.Add(ref destinationBase, (nuint)i));
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            // Drain remaining 8-pixel groups using the same normalization and luminance broadcast.
            Vector256<float> scale = Vector256.Create(InvMax);
            int step = Vector256<uint>.Count;

            for (; i <= length - step; i += step)
            {
                Vector256<uint> packed = Vector256.LoadUnsafe(ref sourceBase, (nuint)i);
                StoreLuminanceVectors(
                    TCurve.Expand(Vector256.ConvertToSingle(packed) * scale),
                    ref Unsafe.Add(ref destinationBase, (nuint)i));
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            // Drain remaining 4-pixel groups so at most 3 pixels reach the scalar tail.
            Vector128<float> scale = Vector128.Create(InvMax);
            int step = Vector128<uint>.Count;

            for (; i <= length - step; i += step)
            {
                Vector128<uint> packed = Vector128.LoadUnsafe(ref sourceBase, (nuint)i);
                StoreLuminanceVectors(
                    TCurve.Expand(Vector128.ConvertToSingle(packed) * scale),
                    ref Unsafe.Add(ref destinationBase, (nuint)i));
            }
        }

        // Scalar tail matches the vector normalization and curve expansion bit-for-bit.
        for (; i < length; i++)
        {
            float luminance = TCurve.Expand(Unsafe.Add(ref sourceBase, (nuint)i) * InvMax);
            Unsafe.Add(ref destinationBase, (nuint)i) = new Vector4(luminance, luminance, luminance, 1F);
        }
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected sealed override void Unpack<TCurve, TAlpha>(ReadOnlySpan<TPixel> source, Span<Vector4> destination)
    {
        ref int input = ref Unsafe.As<TPixel, int>(ref MemoryMarshal.GetReference(source));
        ref float output = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(destination));
        int i = 0;

        // Deinterleave paired 32-bit components, expand luminance only (alpha stays linear), and apply TAlpha after interleaving.
        if (Vector512.IsHardwareAccelerated)
        {
            // Two 512-bit loads supply 16 paired pixels; Interleave4 writes 16 RGBA vectors (64 floats).
            Vector512<float> scale = Vector512.Create(InvMax);
            nuint groups = (source.Length - i).Vector512Count<uint>();

            for (nuint group = 0; group < groups; group++, i += Vector512<uint>.Count)
            {
                nuint offset = (nuint)i * 2;
                SimdUtils.Deinterleave2(
                    Vector512.LoadUnsafe(ref input, offset),
                    Vector512.LoadUnsafe(ref input, offset + (uint)Vector512<int>.Count),
                    out Vector512<int> first,
                    out Vector512<int> second);

                Vector512<float> luminance = Vector512.ConvertToSingle(first.AsUInt32()) * scale;
                Vector512<float> alpha = Vector512.ConvertToSingle(second.AsUInt32()) * scale;
                OrderPair(ref luminance, ref alpha);
                luminance = TCurve.Expand(luminance);

                SimdUtils.Interleave4<TAlpha>(luminance, luminance, luminance, alpha, ref Unsafe.Add(ref output, (nuint)i * 4));
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            // Drain remaining 8-pixel paired groups (2x256-bit loads -> 8 RGBA vectors).
            Vector256<float> scale = Vector256.Create(InvMax);
            nuint groups = (source.Length - i).Vector256Count<uint>();

            for (nuint group = 0; group < groups; group++, i += Vector256<uint>.Count)
            {
                nuint offset = (nuint)i * 2;
                SimdUtils.Deinterleave2(
                    Vector256.LoadUnsafe(ref input, offset),
                    Vector256.LoadUnsafe(ref input, offset + (uint)Vector256<int>.Count),
                    out Vector256<int> first,
                    out Vector256<int> second);

                Vector256<float> luminance = Vector256.ConvertToSingle(first.AsUInt32()) * scale;
                Vector256<float> alpha = Vector256.ConvertToSingle(second.AsUInt32()) * scale;
                OrderPair(ref luminance, ref alpha);
                luminance = TCurve.Expand(luminance);

                SimdUtils.Interleave4<TAlpha>(luminance, luminance, luminance, alpha, ref Unsafe.Add(ref output, (nuint)i * 4));
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            // Drain remaining 4-pixel paired groups (2x128-bit loads -> 4 RGBA vectors).
            Vector128<float> scale = Vector128.Create(InvMax);
            nuint groups = (source.Length - i).Vector128Count<uint>();

            for (nuint group = 0; group < groups; group++, i += Vector128<uint>.Count)
            {
                nuint offset = (nuint)i * 2;
                SimdUtils.Deinterleave2(
                    Vector128.LoadUnsafe(ref input, offset),
                    Vector128.LoadUnsafe(ref input, offset + (uint)Vector128<int>.Count),
                    out Vector128<int> first,
                    out Vector128<int> second);

                Vector128<float> luminance = Vector128.ConvertToSingle(first.AsUInt32()) * scale;
                Vector128<float> alpha = Vector128.ConvertToSingle(second.AsUInt32()) * scale;
                OrderPair(ref luminance, ref alpha);
                luminance = TCurve.Expand(luminance);

                SimdUtils.Interleave4<TAlpha>(luminance, luminance, luminance, alpha, ref Unsafe.Add(ref output, (nuint)i * 4));
            }
        }

        // Process remaining 0 to 3 paired pixels with the same normalization, expansion, and alpha operator.
        for (; i < source.Length; i++)
        {
            InlineArray2<uint> pair = Unsafe.BitCast<TPixel, InlineArray2<uint>>(source[i]);
            float luminance = pair[0] * InvMax;
            float alpha = pair[1] * InvMax;
            OrderPair(ref luminance, ref alpha);
            luminance = TCurve.Expand(luminance);
            destination[i] = Apply<TAlpha>(new Vector4(luminance, luminance, luminance, alpha));
        }
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected sealed override void Pack<TOperator>(ReadOnlySpan<Vector4> source, Span<TPixel> destination)
    {
        ref float input = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(source));
        ref uint output = ref Unsafe.As<TPixel, uint>(ref MemoryMarshal.GetReference(destination));
        int i = 0;

        // Clamp straight RGBA to [0, 1], compute BT.709 luminance in float, and widen to double before multiplying by uint.MaxValue.
        // Widening to double ensures 1.0F rounds to uint.MaxValue (4294967295) instead of overflowing 32 bits.
        if (Vector512.IsHardwareAccelerated)
        {
            // Four 512-bit loads hold 16 RGBA pixels (64 floats); deinterleave to planar R/G/B/A and store 16 pixels.
            nuint groups = (source.Length - i).Vector512Count<float>();
            Vector512<float> zero = Vector512<float>.Zero;
            Vector512<float> one = Vector512<float>.One;
            Vector512<double> maxDouble = Vector512.Create(Max);

            for (nuint group = 0; group < groups; group++, i += Vector512<float>.Count)
            {
                nuint floatOffset = (nuint)i * 4;
                Vector512<float> row0 = ColorNumerics.ClampToFinite(TOperator.Apply(Vector512.LoadUnsafe(ref input, floatOffset)), zero, one);
                Vector512<float> row1 = ColorNumerics.ClampToFinite(TOperator.Apply(Vector512.LoadUnsafe(ref input, floatOffset + 16)), zero, one);
                Vector512<float> row2 = ColorNumerics.ClampToFinite(TOperator.Apply(Vector512.LoadUnsafe(ref input, floatOffset + 32)), zero, one);
                Vector512<float> row3 = ColorNumerics.ClampToFinite(TOperator.Apply(Vector512.LoadUnsafe(ref input, floatOffset + 48)), zero, one);

                SimdUtils.Deinterleave4(row0, row1, row2, row3, out Vector512<float> r, out Vector512<float> g, out Vector512<float> b, out Vector512<float> a);
                Vector512<uint> lum = ScaleToUInt32(ColorNumerics.ClampToFinite(Bt709LuminanceOperator.Invoke(r, g, b), zero, one), maxDouble);

                if (HasAlpha)
                {
                    // Interleave2 writes 16 consecutive (L, A) or (A, L) 32-bit pairs (128 bytes) in lane order.
                    Vector512<uint> alpha = ScaleToUInt32(a, maxDouble);
                    OrderPair(ref lum, ref alpha);
                    SimdUtils.Interleave2(lum.AsInt32(), alpha.AsInt32(), ref Unsafe.As<uint, int>(ref Unsafe.Add(ref output, i * 2)));
                }
                else
                {
                    lum.StoreUnsafe(ref output, (nuint)i);
                }
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            // Drain remaining 8-pixel groups (4x256-bit float loads -> 8 luminance values or 8 pairs).
            nuint groups = (source.Length - i).Vector256Count<float>();
            Vector256<float> zero = Vector256<float>.Zero;
            Vector256<float> one = Vector256<float>.One;
            Vector256<double> maxDouble = Vector256.Create(Max);

            for (nuint group = 0; group < groups; group++, i += Vector256<float>.Count)
            {
                nuint floatOffset = (nuint)i * 4;
                Vector256<float> row0 = ColorNumerics.ClampToFinite(TOperator.Apply(Vector256.LoadUnsafe(ref input, floatOffset)), zero, one);
                Vector256<float> row1 = ColorNumerics.ClampToFinite(TOperator.Apply(Vector256.LoadUnsafe(ref input, floatOffset + 8)), zero, one);
                Vector256<float> row2 = ColorNumerics.ClampToFinite(TOperator.Apply(Vector256.LoadUnsafe(ref input, floatOffset + 16)), zero, one);
                Vector256<float> row3 = ColorNumerics.ClampToFinite(TOperator.Apply(Vector256.LoadUnsafe(ref input, floatOffset + 24)), zero, one);

                SimdUtils.Deinterleave4(row0, row1, row2, row3, out Vector256<float> r, out Vector256<float> g, out Vector256<float> b, out Vector256<float> a);
                Vector256<uint> lum = ScaleToUInt32(ColorNumerics.ClampToFinite(Bt709LuminanceOperator.Invoke(r, g, b), zero, one), maxDouble);

                if (HasAlpha)
                {
                    Vector256<uint> alpha = ScaleToUInt32(a, maxDouble);
                    OrderPair(ref lum, ref alpha);
                    SimdUtils.Interleave2(lum.AsInt32(), alpha.AsInt32(), ref Unsafe.As<uint, int>(ref Unsafe.Add(ref output, i * 2)));
                }
                else
                {
                    lum.StoreUnsafe(ref output, (nuint)i);
                }
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            // Drain remaining 4-pixel groups (4x128-bit float loads -> 4 luminance values or 4 pairs).
            nuint groups = (source.Length - i).Vector128Count<float>();
            Vector128<float> zero = Vector128<float>.Zero;
            Vector128<float> one = Vector128<float>.One;
            Vector128<double> maxDouble = Vector128.Create(Max);

            for (nuint group = 0; group < groups; group++, i += Vector128<float>.Count)
            {
                nuint floatOffset = (nuint)i * 4;
                Vector128<float> row0 = ColorNumerics.ClampToFinite(TOperator.Apply(Vector128.LoadUnsafe(ref input, floatOffset)), zero, one);
                Vector128<float> row1 = ColorNumerics.ClampToFinite(TOperator.Apply(Vector128.LoadUnsafe(ref input, floatOffset + 4)), zero, one);
                Vector128<float> row2 = ColorNumerics.ClampToFinite(TOperator.Apply(Vector128.LoadUnsafe(ref input, floatOffset + 8)), zero, one);
                Vector128<float> row3 = ColorNumerics.ClampToFinite(TOperator.Apply(Vector128.LoadUnsafe(ref input, floatOffset + 12)), zero, one);

                SimdUtils.Deinterleave4(row0, row1, row2, row3, out Vector128<float> r, out Vector128<float> g, out Vector128<float> b, out Vector128<float> a);
                Vector128<uint> lum = ScaleToUInt32(ColorNumerics.ClampToFinite(Bt709LuminanceOperator.Invoke(r, g, b), zero, one), maxDouble);

                if (HasAlpha)
                {
                    Vector128<uint> alpha = ScaleToUInt32(a, maxDouble);
                    OrderPair(ref lum, ref alpha);
                    SimdUtils.Interleave2(lum.AsInt32(), alpha.AsInt32(), ref Unsafe.As<uint, int>(ref Unsafe.Add(ref output, i * 2)));
                }
                else
                {
                    lum.StoreUnsafe(ref output, (nuint)i);
                }
            }
        }

        // Scalar tail applies the same operator, clamping, BT.709 weights, and double-precision rounding.
        for (; i < source.Length; i++)
        {
            destination[i] = PackLuminance(Apply<TOperator>(source[i]));
        }
    }

    /// <summary>
    /// Widens normalized floats to double precision, scales by <see cref="uint.MaxValue"/>,
    /// rounds to nearest even, and narrows back to unsigned 32-bit integers.
    /// </summary>
    /// <param name="value">Sixteen bounded normalized values in <c>[0, 1]</c>.</param>
    /// <param name="maxDouble">Hoisted <see cref="uint.MaxValue"/> constant vector.</param>
    /// <returns>Sixteen rounded 32-bit unsigned codes in lane order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<uint> ScaleToUInt32(Vector512<float> value, Vector512<double> maxDouble)
    {
        // Every rounded double lies in [0.0, 4294967295.0], which fits cleanly in a positive signed 64-bit integer.
        // Narrow restores the original 16-lane pixel order without saturation.
        (Vector512<double> lower, Vector512<double> upper) = Vector512.Widen(value);
        Vector512<ulong> lowerInt = Vector512.ConvertToInt64(Vector512.Round(lower * maxDouble)).AsUInt64();
        Vector512<ulong> upperInt = Vector512.ConvertToInt64(Vector512.Round(upper * maxDouble)).AsUInt64();
        return Vector512.Narrow(lowerInt, upperInt);
    }

    /// <inheritdoc cref="ScaleToUInt32(Vector512{float}, Vector512{double})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<uint> ScaleToUInt32(Vector256<float> value, Vector256<double> maxDouble)
    {
        // Widen lanes 0..3 and 4..7 to double, scale and round to even, then narrow back to 8 uint lanes.
        (Vector256<double> lower, Vector256<double> upper) = Vector256.Widen(value);
        Vector256<ulong> lowerInt = Vector256.ConvertToInt64(Vector256.Round(lower * maxDouble)).AsUInt64();
        Vector256<ulong> upperInt = Vector256.ConvertToInt64(Vector256.Round(upper * maxDouble)).AsUInt64();
        return Vector256.Narrow(lowerInt, upperInt);
    }

    /// <inheritdoc cref="ScaleToUInt32(Vector512{float}, Vector512{double})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> ScaleToUInt32(Vector128<float> value, Vector128<double> maxDouble)
    {
        // Widen lanes 0..1 and 2..3 to double, scale and round to even, then narrow back to 4 uint lanes.
        (Vector128<double> lower, Vector128<double> upper) = Vector128.Widen(value);
        Vector128<ulong> lowerInt = Vector128.ConvertToInt64(Vector128.Round(lower * maxDouble)).AsUInt64();
        Vector128<ulong> upperInt = Vector128.ConvertToInt64(Vector128.Round(upper * maxDouble)).AsUInt64();
        return Vector128.Narrow(lowerInt, upperInt);
    }

    /// <summary>
    /// Packs one pixel in the same component units as the 32-bit luminance row.
    /// </summary>
    /// <param name="source">Straight RGBA components in normalized units.</param>
    /// <returns>The pixel in storage order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TPixel PackLuminance(Vector4 source)
    {
        Vector4 clamped = ColorNumerics.ClampToFinite(source, Vector4.Zero, Vector4.One);
        float luminance = ColorNumerics.ClampToFinite(Bt709LuminanceOperator.Invoke(clamped.X, clamped.Y, clamped.Z), 0F, 1F);
        return CreatePixel(
            ColorNumerics.FromScaledFloatTo32Bit(luminance),
            ColorNumerics.FromScaledFloatTo32Bit(clamped.W));
    }
}
