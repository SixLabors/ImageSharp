// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles.Companding;
using SixLabors.ImageSharp.Common.Helpers;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.BitPacked;

/// <summary>
/// Converts unsigned floating-point RGB fields packed in one unsigned 32-bit word.
/// Declare each field in order from the least significant bit. Each field uses a 5-bit exponent and 1 to 11 mantissa bits.
/// </summary>
/// <typeparam name="TPixel">The stored pixel format.</typeparam>
public class BitPackedFloatUInt32PixelOperations<TPixel> : PixelOperations<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>, IPackedPixel<uint>
{
    // Smallest normal value for a 5-bit exponent with bias 15: 2^(1 - 15) = 2^-14.
    private const float MinNormal = 1F / 16384F;

    /// <summary>
    /// Initializes a new instance of the <see cref="BitPackedFloatUInt32PixelOperations{TPixel}"/> class.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The pixel size, alpha representation, or declared bitfields are invalid for 32-bit unsigned packed floats.
    /// </exception>
    public BitPackedFloatUInt32PixelOperations()
    {
        if (Unsafe.SizeOf<TPixel>() != sizeof(uint))
        {
            throw new InvalidOperationException("A packed 32-bit floating-point pixel must occupy one 32-bit unsigned word.");
        }

        if (PixelInfo.AlphaRepresentation != PixelAlphaRepresentation.None)
        {
            throw new InvalidOperationException("Bit-packed unsigned floating-point pixels cannot declare alpha.");
        }

        // Trigger static layout validation during operations construction so invalid metadata fails immediately.
        _ = PackedFloatFields<TPixel>.Red.Shift;
    }

    /// <inheritdoc/>
    internal sealed override ComponentEncoding Encoding => ComponentEncoding.FloatingPoint;

    /// <inheritdoc/>
    protected override Vector4 Unpack(TPixel source) => ReadPacked(source.PackedValue);

    /// <inheritdoc/>
    protected override TPixel Pack(Vector4 source) => Store(WritePacked(source));

    /// <inheritdoc/>
    protected internal override Vector4 ToVector4Core(Configuration configuration, TPixel source, PixelVectorRepresentation representation, bool compand)
    {
        // Pixels without alpha already supply opaque alpha. Keep their native RGB values.
        bool normalized = representation is PixelVectorRepresentation.UnassociatedNormalized or PixelVectorRepresentation.AssociatedNormalized;
        return ReadFloatingPoint(this.Unpack(source), normalized, associated: false, compand);
    }

    /// <inheritdoc/>
    protected internal override TPixel FromVector4Core(Configuration configuration, Vector4 source, PixelVectorRepresentation representation, bool compand)
    {
        bool associated = representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized;
        bool normalized = representation is PixelVectorRepresentation.UnassociatedNormalized or PixelVectorRepresentation.AssociatedNormalized;
        return this.Pack(WriteFloatingPoint(source, normalized, associated, compand));
    }

    /// <inheritdoc/>
    protected internal override void ToVector4Core(
        Configuration configuration,
        ReadOnlySpan<TPixel> source,
        Span<Vector4> destination,
        PixelVectorRepresentation representation,
        bool compand)
    {
        // Opaque formats never need alpha premultiplication; only clamping and extended sRGB expansion vary.
        bool normalized = representation is PixelVectorRepresentation.UnassociatedNormalized or PixelVectorRepresentation.AssociatedNormalized;

        if (normalized && compand)
        {
            Unpack<ReadOperator<ClampOperator, SRgbCompanding.PowerCurve<SRgbCompanding.Coefficients>, IdentityOperator>>(source, destination);
        }
        else if (compand)
        {
            Unpack<ReadOperator<IdentityOperator, SRgbCompanding.PowerCurve<SRgbCompanding.Coefficients>, IdentityOperator>>(source, destination);
        }
        else if (normalized)
        {
            Unpack<ClampOperator>(source, destination);
        }
        else
        {
            Unpack<IdentityOperator>(source, destination);
        }
    }

    /// <inheritdoc/>
    protected internal override void FromVector4Core(
        Configuration configuration,
        ReadOnlySpan<Vector4> source,
        Span<TPixel> destination,
        PixelVectorRepresentation representation,
        bool compand)
    {
        // Divide by the original alpha before compression, even when the destination drops alpha.
        if (representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized)
        {
            if (compand)
            {
                Pack<WriteOperator<UnassociatedAlphaOperator, SRgbCompanding.PowerCurve<SRgbCompanding.Coefficients>, IdentityOperator>>(
                    source,
                    destination);
            }
            else
            {
                Pack<UnassociatedAlphaOperator>(source, destination);
            }
        }
        else if (representation == PixelVectorRepresentation.UnassociatedNormalized)
        {
            if (compand)
            {
                Pack<WriteOperator<IdentityOperator, SRgbCompanding.PowerCurve<SRgbCompanding.Coefficients>, ClampOperator>>(source, destination);
            }
            else
            {
                Pack<ClampOperator>(source, destination);
            }
        }
        else if (compand)
        {
            Pack<WriteOperator<IdentityOperator, SRgbCompanding.PowerCurve<SRgbCompanding.Coefficients>, IdentityOperator>>(source, destination);
        }
        else
        {
            Pack<IdentityOperator>(source, destination);
        }
    }

    /// <summary>
    /// Unpacks 32-bit bit-packed unsigned floating-point pixels into RGBA vectors and applies <typeparamref name="TOperator"/>.
    /// </summary>
    /// <typeparam name="TOperator">The RGBA operation applied after interleaving.</typeparam>
    /// <param name="source">The packed source pixels.</param>
    /// <param name="destination">One output RGBA vector per source pixel.</param>
    // Separate specialization gives the JIT an independent inlining budget for each operator.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Unpack<TOperator>(ReadOnlySpan<TPixel> source, Span<Vector4> destination)
        where TOperator : struct, IRgbaOperator
    {
        ref uint input = ref Unsafe.As<TPixel, uint>(ref MemoryMarshal.GetReference(source));
        ref float output = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(destination));
        int i = 0;

        // Unaligned loads read 16, 8, or 4 packed 32-bit words into planar RGB float vectors.
        // Interleave4 restores RGBA order with opaque alpha and applies TOperator in one pass.
        if (Vector512.IsHardwareAccelerated)
        {
            // Each iteration loads 16 packed pixels (64 bytes) and writes 16 RGBA vectors (256 bytes).
            nuint groups = (source.Length - i).Vector512Count<float>();
            Vector512<float> opaque = Vector512<float>.One;
            Vector512<uint> exp31 = Vector512.Create(31U);
            Vector512<uint> exp255 = Vector512.Create(255U);
            Vector512<uint> expBias = Vector512.Create(112U);

            for (nuint group = 0; group < groups; group++, i += Vector512<float>.Count)
            {
                Vector512<uint> packed = Vector512.LoadUnsafe(ref input, (nuint)i);
                Vector512<float> r = UnpackChannel(packed, in PackedFloatFields<TPixel>.Red, exp31, exp255, expBias);
                Vector512<float> g = UnpackChannel(packed, in PackedFloatFields<TPixel>.Green, exp31, exp255, expBias);
                Vector512<float> b = UnpackChannel(packed, in PackedFloatFields<TPixel>.Blue, exp31, exp255, expBias);

                SimdUtils.Interleave4<TOperator>(r, g, b, opaque, ref Unsafe.Add(ref output, (nuint)i * 4));
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            // Drain remaining 8-pixel groups (32 bytes -> 128 bytes) with the same planar unpack and Interleave4 step.
            nuint groups = (source.Length - i).Vector256Count<float>();
            Vector256<float> opaque = Vector256<float>.One;
            Vector256<uint> exp31 = Vector256.Create(31U);
            Vector256<uint> exp255 = Vector256.Create(255U);
            Vector256<uint> expBias = Vector256.Create(112U);

            for (nuint group = 0; group < groups; group++, i += Vector256<float>.Count)
            {
                Vector256<uint> packed = Vector256.LoadUnsafe(ref input, (nuint)i);
                Vector256<float> r = UnpackChannel(packed, in PackedFloatFields<TPixel>.Red, exp31, exp255, expBias);
                Vector256<float> g = UnpackChannel(packed, in PackedFloatFields<TPixel>.Green, exp31, exp255, expBias);
                Vector256<float> b = UnpackChannel(packed, in PackedFloatFields<TPixel>.Blue, exp31, exp255, expBias);

                SimdUtils.Interleave4<TOperator>(r, g, b, opaque, ref Unsafe.Add(ref output, (nuint)i * 4));
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            // Drain remaining 4-pixel groups (16 bytes -> 64 bytes) so at most 3 pixels remain for the scalar tail.
            nuint groups = (source.Length - i).Vector128Count<float>();
            Vector128<float> opaque = Vector128<float>.One;
            Vector128<uint> exp31 = Vector128.Create(31U);
            Vector128<uint> exp255 = Vector128.Create(255U);
            Vector128<uint> expBias = Vector128.Create(112U);

            for (nuint group = 0; group < groups; group++, i += Vector128<float>.Count)
            {
                Vector128<uint> packed = Vector128.LoadUnsafe(ref input, (nuint)i);
                Vector128<float> r = UnpackChannel(packed, in PackedFloatFields<TPixel>.Red, exp31, exp255, expBias);
                Vector128<float> g = UnpackChannel(packed, in PackedFloatFields<TPixel>.Green, exp31, exp255, expBias);
                Vector128<float> b = UnpackChannel(packed, in PackedFloatFields<TPixel>.Blue, exp31, exp255, expBias);

                SimdUtils.Interleave4<TOperator>(r, g, b, opaque, ref Unsafe.Add(ref output, (nuint)i * 4));
            }
        }

        // Scalar tail handles the final 0 to 3 pixels (or full row without SIMD) with bit-identical unpack semantics.
        for (; i < source.Length; i++)
        {
            destination[i] = Apply<TOperator>(ReadPacked(Unsafe.Add(ref input, (nuint)i)));
        }
    }

    /// <summary>
    /// Applies <typeparamref name="TOperator"/> and packs RGB planes into 32-bit unsigned floating-point bitfields.
    /// </summary>
    /// <typeparam name="TOperator">The RGBA operation applied before deinterleaving.</typeparam>
    /// <param name="source">The source RGBA vectors.</param>
    /// <param name="destination">One packed 32-bit pixel per source vector.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Pack<TOperator>(ReadOnlySpan<Vector4> source, Span<TPixel> destination)
        where TOperator : struct, IRgbaOperator
    {
        ref float input = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(source));
        ref uint output = ref Unsafe.As<TPixel, uint>(ref MemoryMarshal.GetReference(destination));
        int i = 0;

        // Each SIMD width loads 4 float registers of interleaved RGBA pixels, applies TOperator,
        // deinterleaves planar R/G/B (discarding alpha), and ORs the three shifted bitfields into one word per lane.
        if (Vector512.IsHardwareAccelerated)
        {
            // Four 512-bit float registers hold 16 RGBA pixels (64 floats) and emit 16 packed uints (64 bytes).
            nuint groups = (source.Length - i).Vector512Count<float>();
            Vector512<float> posInf = Vector512.Create(float.PositiveInfinity);
            Vector512<float> minNormal = Vector512.Create(MinNormal);
            Vector512<uint> expBase = Vector512.Create(0x38000000U);

            for (nuint group = 0; group < groups; group++, i += Vector512<float>.Count)
            {
                nuint floatOffset = (nuint)i * 4;
                Vector512<float> row0 = TOperator.Apply(Vector512.LoadUnsafe(ref input, floatOffset));
                Vector512<float> row1 = TOperator.Apply(Vector512.LoadUnsafe(ref input, floatOffset + 16));
                Vector512<float> row2 = TOperator.Apply(Vector512.LoadUnsafe(ref input, floatOffset + 32));
                Vector512<float> row3 = TOperator.Apply(Vector512.LoadUnsafe(ref input, floatOffset + 48));

                SimdUtils.Deinterleave4(row0, row1, row2, row3, out Vector512<float> r, out Vector512<float> g, out Vector512<float> b, out _);

                Vector512<uint> packed = PackChannel(r, in PackedFloatFields<TPixel>.Red, posInf, minNormal, expBase) |
                    PackChannel(g, in PackedFloatFields<TPixel>.Green, posInf, minNormal, expBase) |
                    PackChannel(b, in PackedFloatFields<TPixel>.Blue, posInf, minNormal, expBase);

                packed.StoreUnsafe(ref output, (nuint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            // Drain remaining 8-pixel groups (4x256-bit float loads -> 8 packed uints).
            nuint groups = (source.Length - i).Vector256Count<float>();
            Vector256<float> posInf = Vector256.Create(float.PositiveInfinity);
            Vector256<float> minNormal = Vector256.Create(MinNormal);
            Vector256<uint> expBase = Vector256.Create(0x38000000U);

            for (nuint group = 0; group < groups; group++, i += Vector256<float>.Count)
            {
                nuint floatOffset = (nuint)i * 4;
                Vector256<float> row0 = TOperator.Apply(Vector256.LoadUnsafe(ref input, floatOffset));
                Vector256<float> row1 = TOperator.Apply(Vector256.LoadUnsafe(ref input, floatOffset + 8));
                Vector256<float> row2 = TOperator.Apply(Vector256.LoadUnsafe(ref input, floatOffset + 16));
                Vector256<float> row3 = TOperator.Apply(Vector256.LoadUnsafe(ref input, floatOffset + 24));

                SimdUtils.Deinterleave4(row0, row1, row2, row3, out Vector256<float> r, out Vector256<float> g, out Vector256<float> b, out _);

                Vector256<uint> packed = PackChannel(r, in PackedFloatFields<TPixel>.Red, posInf, minNormal, expBase) |
                    PackChannel(g, in PackedFloatFields<TPixel>.Green, posInf, minNormal, expBase) |
                    PackChannel(b, in PackedFloatFields<TPixel>.Blue, posInf, minNormal, expBase);

                packed.StoreUnsafe(ref output, (nuint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            // Drain remaining 4-pixel groups (4x128-bit float loads -> 4 packed uints).
            nuint groups = (source.Length - i).Vector128Count<float>();
            Vector128<float> posInf = Vector128.Create(float.PositiveInfinity);
            Vector128<float> minNormal = Vector128.Create(MinNormal);
            Vector128<uint> expBase = Vector128.Create(0x38000000U);

            for (nuint group = 0; group < groups; group++, i += Vector128<float>.Count)
            {
                nuint floatOffset = (nuint)i * 4;
                Vector128<float> row0 = TOperator.Apply(Vector128.LoadUnsafe(ref input, floatOffset));
                Vector128<float> row1 = TOperator.Apply(Vector128.LoadUnsafe(ref input, floatOffset + 4));
                Vector128<float> row2 = TOperator.Apply(Vector128.LoadUnsafe(ref input, floatOffset + 8));
                Vector128<float> row3 = TOperator.Apply(Vector128.LoadUnsafe(ref input, floatOffset + 12));

                SimdUtils.Deinterleave4(row0, row1, row2, row3, out Vector128<float> r, out Vector128<float> g, out Vector128<float> b, out _);

                Vector128<uint> packed = PackChannel(r, in PackedFloatFields<TPixel>.Red, posInf, minNormal, expBase) |
                    PackChannel(g, in PackedFloatFields<TPixel>.Green, posInf, minNormal, expBase) |
                    PackChannel(b, in PackedFloatFields<TPixel>.Blue, posInf, minNormal, expBase);

                packed.StoreUnsafe(ref output, (nuint)i);
            }
        }

        // Scalar tail matches the vector path bit-for-bit across subnormals, ties-to-even, Inf, and NaN.
        for (; i < source.Length; i++)
        {
            Unsafe.Add(ref output, (nuint)i) = WritePacked(Apply<TOperator>(source[i]));
        }
    }

    /// <summary>
    /// Wraps a packed 32-bit word into <typeparamref name="TPixel"/>.
    /// </summary>
    /// <param name="packed">The packed 32-bit word.</param>
    /// <returns>The pixel holding <paramref name="packed"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TPixel Store(uint packed)
    {
        TPixel pixel = default;
        pixel.PackedValue = packed;
        return pixel;
    }

    /// <summary>
    /// Unpacks one 32-bit packed pixel into an opaque RGBA vector.
    /// </summary>
    /// <param name="packed">The packed 32-bit word.</param>
    /// <returns>The straight RGBA vector with alpha set to one.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector4 ReadPacked(uint packed)
        => new(
            UnpackChannel(packed, in PackedFloatFields<TPixel>.Red),
            UnpackChannel(packed, in PackedFloatFields<TPixel>.Green),
            UnpackChannel(packed, in PackedFloatFields<TPixel>.Blue),
            1F);

    /// <summary>
    /// Packs the RGB components of one straight RGBA vector into a 32-bit word.
    /// </summary>
    /// <param name="source">The straight RGBA vector.</param>
    /// <returns>The packed 32-bit word.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint WritePacked(Vector4 source)
        => PackChannel(source.X, in PackedFloatFields<TPixel>.Red) |
            PackChannel(source.Y, in PackedFloatFields<TPixel>.Green) |
            PackChannel(source.Z, in PackedFloatFields<TPixel>.Blue);

    /// <summary>
    /// Unpacks a single unsigned mini-float field (5-bit exponent bias 15, <c>MantissaBits</c> mantissa) to binary32.
    /// </summary>
    /// <param name="packed">The packed 32-bit pixel word.</param>
    /// <param name="spec">The channel bit layout descriptor.</param>
    /// <returns>The decoded single-precision float, or zero if the channel is absent.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float UnpackChannel(uint packed, in PackedFloatChannel spec)
    {
        if (!spec.Present)
        {
            return 0F;
        }

        uint raw = (packed >>> spec.Shift) & spec.FieldMask;
        uint exp = raw >>> spec.MantissaBits;
        uint mant = raw & spec.MantissaMask;

        // Zero and subnormals (exp == 0) have exact value mant * 2^-(14 + MantissaBits).
        if (exp == 0U)
        {
            return mant * spec.SubnormalScale;
        }

        // Special values (exp == 31) map to binary32 exponent 255 (Inf when mant == 0, NaN when mant != 0).
        if (exp == 31U)
        {
            return BitConverter.UInt32BitsToSingle((0xFFU << 23) | (mant << spec.ShiftToF32));
        }

        // Normal values rebias exponent from 15 to 127 (+112) and align mantissa to the top of the 23-bit significand.
        return BitConverter.UInt32BitsToSingle(((exp + 112U) << 23) | (mant << spec.ShiftToF32));
    }

    /// <summary>
    /// Packs a single-precision float into an unsigned mini-float field with IEEE round-to-nearest-even semantics.
    /// </summary>
    /// <param name="value">The input float value.</param>
    /// <param name="spec">The channel bit layout descriptor.</param>
    /// <returns>The encoded field shifted to its bit offset, or zero if the channel is absent.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint PackChannel(float value, in PackedFloatChannel spec)
    {
        if (!spec.Present)
        {
            return 0U;
        }

        uint code;
        if (float.IsNaN(value))
        {
            code = spec.NanCode;
        }
        else if (value <= 0F)
        {
            code = 0U;
        }
        else if (float.IsPositiveInfinity(value))
        {
            code = spec.InfCode;
        }
        else if (value >= spec.MaxFinite)
        {
            // Per DXGI / OpenGL EXT_packed_float, finite overflow clamps to the largest finite value instead of Inf.
            code = spec.MaxFiniteCode;
        }
        else if (value < MinNormal)
        {
            // Subnormal rounding: multiplying by 2^(14 + MantissaBits) maps subnormals to [0, 2^MantissaBits].
            // Carrying to 2^MantissaBits produces exp=1, mant=0 (MinNormal) without special-casing.
            code = (uint)MathF.Round(value * spec.SubnormalInvScale);
        }
        else
        {
            // Normal rounding: add half-ULP minus 1 plus the LSB of the kept mantissa for ties-to-even,
            // then subtract bias difference (112 << 23 = 0x38000000) and shift down.
            uint bits = BitConverter.SingleToUInt32Bits(value);
            uint roundBias = spec.RoundBiasLow + ((bits >>> spec.ShiftToF32) & 1U);
            code = (bits + roundBias - 0x38000000U) >>> spec.ShiftToF32;
        }

        return code << spec.Shift;
    }

    /// <summary>
    /// Unpacks 16 unsigned mini-float lanes in parallel using branchless bit manipulation matching <see cref="UnpackChannel(uint, in PackedFloatChannel)"/>.
    /// </summary>
    /// <param name="packed">Sixteen packed 32-bit pixels.</param>
    /// <param name="spec">The channel bit layout descriptor.</param>
    /// <param name="exp31">Hoisted constant 31 for Inf/NaN detection.</param>
    /// <param name="exp255">Hoisted constant 255 for binary32 Inf/NaN exponent.</param>
    /// <param name="expBias">Hoisted constant 112 (127 - 15) for normal exponent rebiasing.</param>
    /// <returns>Sixteen unpacked float values in lane order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> UnpackChannel(
        Vector512<uint> packed,
        in PackedFloatChannel spec,
        Vector512<uint> exp31,
        Vector512<uint> exp255,
        Vector512<uint> expBias)
    {
        if (!spec.Present)
        {
            return Vector512<float>.Zero;
        }

        // Isolate the field's 5-bit exponent and variable-width mantissa in each 32-bit lane.
        Vector512<uint> raw = (packed >>> spec.Shift) & Vector512.Create(spec.FieldMask);
        Vector512<uint> exp = raw >>> spec.MantissaBits;
        Vector512<uint> mant = raw & Vector512.Create(spec.MantissaMask);

        Vector512<uint> isZeroOrSub = Vector512.Equals(exp, Vector512<uint>.Zero);
        Vector512<uint> isSpecial = Vector512.Equals(exp, exp31);

        // Normal lanes add 112; Inf/NaN lanes select 255; zero/subnormal lanes select mant * 2^-(14 + MantissaBits).
        Vector512<uint> f32Exp = Vector512.ConditionalSelect(isSpecial, exp255, exp + expBias);
        Vector512<float> normalOrSpecial = ((f32Exp << 23) | (mant << spec.ShiftToF32)).AsSingle();
        Vector512<float> subnormal = Vector512.ConvertToSingle(mant.AsInt32()) * Vector512.Create(spec.SubnormalScale);

        return Vector512.ConditionalSelect(isZeroOrSub.AsSingle(), subnormal, normalOrSpecial);
    }

    /// <inheritdoc cref="UnpackChannel(Vector512{uint}, in PackedFloatChannel, Vector512{uint}, Vector512{uint}, Vector512{uint})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> UnpackChannel(
        Vector256<uint> packed,
        in PackedFloatChannel spec,
        Vector256<uint> exp31,
        Vector256<uint> exp255,
        Vector256<uint> expBias)
    {
        if (!spec.Present)
        {
            return Vector256<float>.Zero;
        }

        // Isolate the 5-bit exponent and mantissa per lane, matching the 512-bit and scalar formulas.
        Vector256<uint> raw = (packed >>> spec.Shift) & Vector256.Create(spec.FieldMask);
        Vector256<uint> exp = raw >>> spec.MantissaBits;
        Vector256<uint> mant = raw & Vector256.Create(spec.MantissaMask);

        Vector256<uint> isZeroOrSub = Vector256.Equals(exp, Vector256<uint>.Zero);
        Vector256<uint> isSpecial = Vector256.Equals(exp, exp31);

        // Rebias normal exponents (+112), map exp == 31 to 255 (Inf/NaN), and scale subnormals by 2^-(14 + MantissaBits).
        Vector256<uint> f32Exp = Vector256.ConditionalSelect(isSpecial, exp255, exp + expBias);
        Vector256<float> normalOrSpecial = ((f32Exp << 23) | (mant << spec.ShiftToF32)).AsSingle();
        Vector256<float> subnormal = Vector256.ConvertToSingle(mant.AsInt32()) * Vector256.Create(spec.SubnormalScale);

        return Vector256.ConditionalSelect(isZeroOrSub.AsSingle(), subnormal, normalOrSpecial);
    }

    /// <inheritdoc cref="UnpackChannel(Vector512{uint}, in PackedFloatChannel, Vector512{uint}, Vector512{uint}, Vector512{uint})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> UnpackChannel(
        Vector128<uint> packed,
        in PackedFloatChannel spec,
        Vector128<uint> exp31,
        Vector128<uint> exp255,
        Vector128<uint> expBias)
    {
        if (!spec.Present)
        {
            return Vector128<float>.Zero;
        }

        // Isolate the 5-bit exponent and mantissa per lane, matching the wider and scalar formulas.
        Vector128<uint> raw = (packed >>> spec.Shift) & Vector128.Create(spec.FieldMask);
        Vector128<uint> exp = raw >>> spec.MantissaBits;
        Vector128<uint> mant = raw & Vector128.Create(spec.MantissaMask);

        Vector128<uint> isZeroOrSub = Vector128.Equals(exp, Vector128<uint>.Zero);
        Vector128<uint> isSpecial = Vector128.Equals(exp, exp31);

        // Rebias normal exponents (+112), map exp == 31 to 255 (Inf/NaN), and scale subnormals by 2^-(14 + MantissaBits).
        Vector128<uint> f32Exp = Vector128.ConditionalSelect(isSpecial, exp255, exp + expBias);
        Vector128<float> normalOrSpecial = ((f32Exp << 23) | (mant << spec.ShiftToF32)).AsSingle();
        Vector128<float> subnormal = Vector128.ConvertToSingle(mant.AsInt32()) * Vector128.Create(spec.SubnormalScale);

        return Vector128.ConditionalSelect(isZeroOrSub.AsSingle(), subnormal, normalOrSpecial);
    }

    /// <summary>
    /// Packs 16 single-precision floats into shifted unsigned mini-float fields matching <see cref="PackChannel(float, in PackedFloatChannel)"/> bit-for-bit.
    /// </summary>
    /// <param name="value">Sixteen float values for one color plane.</param>
    /// <param name="spec">The channel bit layout descriptor.</param>
    /// <param name="posInf">Hoisted positive infinity vector.</param>
    /// <param name="minNormal">Hoisted minimum normal vector (2^-14).</param>
    /// <param name="expBase">Hoisted bias-difference bit pattern (0x38000000).</param>
    /// <returns>Sixteen encoded fields shifted into their target bit positions.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<uint> PackChannel(
        Vector512<float> value,
        in PackedFloatChannel spec,
        Vector512<float> posInf,
        Vector512<float> minNormal,
        Vector512<uint> expBase)
    {
        if (!spec.Present)
        {
            return Vector512<uint>.Zero;
        }

        // Capture special-value masks before clamping maps NaN to 0 and +Inf to MaxFinite.
        Vector512<uint> isNan = (~Vector512.Equals(value, value)).AsUInt32();
        Vector512<uint> isPosInf = Vector512.Equals(value, posInf).AsUInt32();
        Vector512<uint> isLeZero = Vector512.LessThanOrEqual(value, Vector512<float>.Zero).AsUInt32();

        // Clamping finite inputs to [0, MaxFinite] prevents normal rounding from overflowing into Inf.
        Vector512<float> clamped = ColorNumerics.ClampToFinite(value, Vector512<float>.Zero, Vector512.Create(spec.MaxFinite));
        Vector512<uint> isSubnormal = Vector512.LessThan(clamped, minNormal).AsUInt32();

        // Subnormals scale into [0, 2^MantissaBits] and round to even; carrying to 2^MantissaBits yields MinNormal.
        Vector512<uint> subResult = Vector512_.ConvertToInt32RoundToEven(clamped * Vector512.Create(spec.SubnormalInvScale)).AsUInt32();

        // Normals add half-ULP minus 1 plus the kept LSB for ties-to-even, then rebias by -112 and shift down.
        Vector512<uint> bits = clamped.AsUInt32();
        Vector512<uint> roundBias = Vector512.Create(spec.RoundBiasLow) + ((bits >>> spec.ShiftToF32) & Vector512<uint>.One);
        Vector512<uint> normalResult = (bits + roundBias - expBase) >>> spec.ShiftToF32;

        // Combine branchlessly in precedence order: subnormal/normal -> <=0 -> +Inf -> NaN.
        Vector512<uint> result = Vector512.ConditionalSelect(isSubnormal, subResult, normalResult);
        result = Vector512.ConditionalSelect(isLeZero, Vector512<uint>.Zero, result);
        result = Vector512.ConditionalSelect(isPosInf, Vector512.Create(spec.InfCode), result);
        result = Vector512.ConditionalSelect(isNan, Vector512.Create(spec.NanCode), result);
        return result << spec.Shift;
    }

    /// <inheritdoc cref="PackChannel(Vector512{float}, in PackedFloatChannel, Vector512{float}, Vector512{float}, Vector512{uint})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<uint> PackChannel(
        Vector256<float> value,
        in PackedFloatChannel spec,
        Vector256<float> posInf,
        Vector256<float> minNormal,
        Vector256<uint> expBase)
    {
        if (!spec.Present)
        {
            return Vector256<uint>.Zero;
        }

        // Capture NaN, +Inf, and <= 0 masks before clamping finite values to [0, MaxFinite].
        Vector256<uint> isNan = (~Vector256.Equals(value, value)).AsUInt32();
        Vector256<uint> isPosInf = Vector256.Equals(value, posInf).AsUInt32();
        Vector256<uint> isLeZero = Vector256.LessThanOrEqual(value, Vector256<float>.Zero).AsUInt32();

        Vector256<float> clamped = ColorNumerics.ClampToFinite(value, Vector256<float>.Zero, Vector256.Create(spec.MaxFinite));
        Vector256<uint> isSubnormal = Vector256.LessThan(clamped, minNormal).AsUInt32();

        // Compute subnormal and normal ties-to-even encodings in parallel, then blend in scalar precedence order.
        Vector256<uint> subResult = Vector256_.ConvertToInt32RoundToEven(clamped * Vector256.Create(spec.SubnormalInvScale)).AsUInt32();

        Vector256<uint> bits = clamped.AsUInt32();
        Vector256<uint> roundBias = Vector256.Create(spec.RoundBiasLow) + ((bits >>> spec.ShiftToF32) & Vector256<uint>.One);
        Vector256<uint> normalResult = (bits + roundBias - expBase) >>> spec.ShiftToF32;

        Vector256<uint> result = Vector256.ConditionalSelect(isSubnormal, subResult, normalResult);
        result = Vector256.ConditionalSelect(isLeZero, Vector256<uint>.Zero, result);
        result = Vector256.ConditionalSelect(isPosInf, Vector256.Create(spec.InfCode), result);
        result = Vector256.ConditionalSelect(isNan, Vector256.Create(spec.NanCode), result);
        return result << spec.Shift;
    }

    /// <inheritdoc cref="PackChannel(Vector512{float}, in PackedFloatChannel, Vector512{float}, Vector512{float}, Vector512{uint})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> PackChannel(
        Vector128<float> value,
        in PackedFloatChannel spec,
        Vector128<float> posInf,
        Vector128<float> minNormal,
        Vector128<uint> expBase)
    {
        if (!spec.Present)
        {
            return Vector128<uint>.Zero;
        }

        // Capture NaN, +Inf, and <= 0 masks before clamping finite values to [0, MaxFinite].
        Vector128<uint> isNan = (~Vector128.Equals(value, value)).AsUInt32();
        Vector128<uint> isPosInf = Vector128.Equals(value, posInf).AsUInt32();
        Vector128<uint> isLeZero = Vector128.LessThanOrEqual(value, Vector128<float>.Zero).AsUInt32();

        Vector128<float> clamped = ColorNumerics.ClampToFinite(value, Vector128<float>.Zero, Vector128.Create(spec.MaxFinite));
        Vector128<uint> isSubnormal = Vector128.LessThan(clamped, minNormal).AsUInt32();

        // Compute subnormal and normal ties-to-even encodings in parallel, then blend in scalar precedence order.
        Vector128<uint> subResult = Vector128_.ConvertToInt32RoundToEven(clamped * Vector128.Create(spec.SubnormalInvScale)).AsUInt32();

        Vector128<uint> bits = clamped.AsUInt32();
        Vector128<uint> roundBias = Vector128.Create(spec.RoundBiasLow) + ((bits >>> spec.ShiftToF32) & Vector128<uint>.One);
        Vector128<uint> normalResult = (bits + roundBias - expBase) >>> spec.ShiftToF32;

        Vector128<uint> result = Vector128.ConditionalSelect(isSubnormal, subResult, normalResult);
        result = Vector128.ConditionalSelect(isLeZero, Vector128<uint>.Zero, result);
        result = Vector128.ConditionalSelect(isPosInf, Vector128.Create(spec.InfCode), result);
        result = Vector128.ConditionalSelect(isNan, Vector128.Create(spec.NanCode), result);
        return result << spec.Shift;
    }
}
