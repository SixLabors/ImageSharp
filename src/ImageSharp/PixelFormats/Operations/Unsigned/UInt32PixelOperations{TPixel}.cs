// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles.Companding;
using SixLabors.ImageSharp.PixelFormats.Operations.Converters;
using SixLabors.ImageSharp.PixelFormats.Operations.Shuffle;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

/// <summary>
/// Converts one to four unsigned 32-bit components in the order declared by the pixel.
/// Missing colors read as zero. Missing alpha reads as one.
/// </summary>
/// <typeparam name="TPixel">The pixel with consecutive components and optional straight alpha.</typeparam>
public class UInt32PixelOperations<TPixel> : UnsignedPixelOperations<TPixel, uint>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private const float InvMax = 1.0F / uint.MaxValue;

    // A double represents every 32-bit unsigned integer exactly. A float rounds uint.MaxValue to 2^32.
    // The scale factor must preserve the upper endpoint during conversion to an integer.
    private const double Max = uint.MaxValue;

    /// <inheritdoc/>
    internal sealed override ComponentEncoding Encoding => ComponentEncoding.Unorm32;

    /// <summary>
    /// Gets the last slot before the load. Only pixels without alpha need the opaque code.
    /// </summary>
    private static uint Padding => PixelInfo.AlphaRepresentation == PixelAlphaRepresentation.None ? uint.MaxValue : 0U;

    /// <inheritdoc/>
    internal override void CopyTo<TDestination>(ReadOnlySpan<TPixel> source, Span<TDestination> destination, UnsignedPixelOperations<TDestination> writer)
    {
        if (writer.Encoding != ComponentEncoding.Unorm32)
        {
            base.CopyTo(source, destination, writer);
            return;
        }

        // Compose the orders once. Moving the stored bits preserves all 32 bits of each code.
        Convert32BitComponents<TPixel, TDestination, ComponentShuffle<ConversionOrder<TPixel, TDestination>>>(source, destination, Padding);
    }

    /// <inheritdoc/>
    internal override InlineArray4<uint> Read(TPixel source)
    {
        Vector4 stored = Load32BitComponents(source, Padding);
        InlineArray4<uint> pixel = Unsafe.BitCast<Vector4, InlineArray4<uint>>(stored);
        ComponentShuffle<ReadOrder<TPixel>>.Invoke(ref pixel[0], ref pixel[1], ref pixel[2], ref pixel[3]);
        return pixel;
    }

    /// <inheritdoc/>
    internal override void Read(ReadOnlySpan<TPixel> source, Span<InlineArray4<uint>> destination)
        => Convert32BitComponents<TPixel, InlineArray4<uint>, ComponentShuffle<ReadOrder<TPixel>>>(source, destination, Padding);

    /// <inheritdoc/>
    internal override TPixel Write(InlineArray4<uint> source, bool associated, uint rgbDenominator)
    {
        if (associated)
        {
            source = PixelConverter.ScalePixel(source, sourceAssociated: true, destinationAssociated: false, maximum: uint.MaxValue);
        }

        ComponentShuffle<WriteOrder<TPixel>>.Invoke(ref source[0], ref source[1], ref source[2], ref source[3]);
        return Unsafe.As<InlineArray4<uint>, TPixel>(ref source);
    }

    /// <inheritdoc/>
    internal override void Write(Span<InlineArray4<uint>> source, Span<TPixel> destination, bool associated, uint rgbDenominator)
    {
        if (associated)
        {
            PixelConverter.ScalePixels(source, MemoryMarshal.Cast<InlineArray4<uint>, uint>(source), sourceAssociated: true, destinationAssociated: false);
        }

        Convert32BitComponents<InlineArray4<uint>, TPixel, ComponentShuffle<WriteOrder<TPixel>>>(source, destination, 0);
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected override Vector4 Unpack(TPixel source)
    {
        InlineArray4<uint> components = this.Read(source);
        return new Vector4(components[0], components[1], components[2], components[3]) * InvMax;
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected override TPixel Pack(Vector4 source)
    {
        // Round in double precision so that one maps to uint.MaxValue.
        Vector4 clamped = ColorNumerics.ClampToFinite(source, Vector4.Zero, Vector4.One);
        InlineArray4<uint> components = default;
        components[0] = ColorNumerics.FromScaledFloatTo32Bit(clamped.X);
        components[1] = ColorNumerics.FromScaledFloatTo32Bit(clamped.Y);
        components[2] = ColorNumerics.FromScaledFloatTo32Bit(clamped.Z);
        components[3] = ColorNumerics.FromScaledFloatTo32Bit(clamped.W);
        return this.Write(components, false, uint.MaxValue);
    }

    /// <inheritdoc/>
    protected internal override void ToVector4Core(
        Configuration configuration,
        ReadOnlySpan<TPixel> source,
        Span<Vector4> destination,
        PixelVectorRepresentation representation,
        bool compand)
    {
        if (Channels == 3 && WriteOrder<TPixel>.HasRgb)
        {
            // RGB supplies opaque alpha. Association does not change the components.
            if (compand)
            {
                this.UnpackOpaqueTriplets<SRgbCompanding.SdrCurve>(source, destination);
            }
            else
            {
                this.UnpackOpaqueTriplets<CompandingUtilities.IdentityCurve>(source, destination);
            }
        }
        else
        {
            // Conversion from uint supplies normalized values before the curve and alpha steps.
            this.ReadRow<IdentityOperator>(source, destination, representation, compand);
        }
    }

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
    protected internal override TPixel WithAlpha(Configuration configuration, TPixel source, float alpha)
        => ReplaceStoredAlpha(source, ColorNumerics.FromScaledFloatTo32Bit(alpha));

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected sealed override void Unpack<TOperator>(ReadOnlySpan<TPixel> source, Span<Vector4> destination)
    {
        ref TPixel input = ref MemoryMarshal.GetReference(source);
        ref float output = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(destination));
        int i = 0;

        // Move each 32-bit code to its RGBA lane before converting it to a float.
        // InvMax (2^-32) is exact in binary32, so ConvertToSingle(uint) * InvMax matches scalar uint * InvMax bit-for-bit.
        if (Vector512.IsHardwareAccelerated)
        {
            // One 512-bit register holds 4 complete RGBA pixels (16 uint components).
            Vector512<float> scale = Vector512.Create(InvMax);
            for (; i <= source.Length - 4; i += 4)
            {
                nuint offset = (nuint)i * 4;
                Load32BitComponents(ref Unsafe.Add(ref input, i), Padding, out Vector512<float> stored);
                Vector512<uint> packed = ComponentShuffle<ReadOrder<TPixel>>.Apply(stored).AsUInt32();
                TOperator.Apply(Vector512.ConvertToSingle(packed) * scale).StoreUnsafe(ref output, offset);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            // One 256-bit register holds 2 complete RGBA pixels (8 uint components).
            Vector256<float> scale = Vector256.Create(InvMax);
            for (; i <= source.Length - 2; i += 2)
            {
                nuint offset = (nuint)i * 4;
                Load32BitComponents(ref Unsafe.Add(ref input, i), Padding, out Vector256<float> stored);
                Vector256<uint> packed = ComponentShuffle<ReadOrder<TPixel>>.Apply(stored).AsUInt32();
                TOperator.Apply(Vector256.ConvertToSingle(packed) * scale).StoreUnsafe(ref output, offset);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            // One 128-bit register holds 1 complete RGBA pixel, consuming every remaining pixel on SIMD targets.
            Vector128<float> scale = Vector128.Create(InvMax);
            for (; i < source.Length; i++)
            {
                nuint offset = (nuint)i * 4;
                Vector128<float> stored = Load32BitComponents(Unsafe.Add(ref input, i), Padding).AsVector128();
                Vector128<uint> packed = ComponentShuffle<ReadOrder<TPixel>>.Apply(stored).AsUInt32();
                TOperator.Apply(Vector128.ConvertToSingle(packed) * scale).StoreUnsafe(ref output, offset);
            }
        }

        // Scalar fallback for targets without 128-bit hardware acceleration.
        for (; i < source.Length; i++)
        {
            destination[i] = TOperator.Apply(this.Unpack(source[i]));
        }
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected sealed override void Pack<TOperator>(ReadOnlySpan<Vector4> source, Span<TPixel> destination)
    {
        ref float input = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(source));
        ref TPixel output = ref MemoryMarshal.GetReference(destination);
        int i = 0;

        // Every rounded double value lies in [0.0, 4294967295.0], which fits cleanly in a positive signed 64-bit integer.
        // Narrow the codes to 32 bits, then move them to storage order before removing padding.
        if (Vector512.IsHardwareAccelerated)
        {
            // One 512-bit float load carries 4 RGBA pixels -> two 512-bit double registers -> one 512-bit uint register (16 uints).
            Vector512<float> zero = Vector512<float>.Zero;
            Vector512<float> one = Vector512<float>.One;
            Vector512<double> maxDouble = Vector512.Create(Max);

            for (; i <= source.Length - 4; i += 4)
            {
                Vector512<float> clamped = ColorNumerics.ClampToFinite(
                    TOperator.Apply(Vector512.LoadUnsafe(ref input, (nuint)i * 4)),
                    zero,
                    one);

                (Vector512<double> lower, Vector512<double> upper) = Vector512.Widen(clamped);
                Vector512<ulong> lowerInt = Vector512.ConvertToInt64(Vector512.Round(lower * maxDouble)).AsUInt64();
                Vector512<ulong> upperInt = Vector512.ConvertToInt64(Vector512.Round(upper * maxDouble)).AsUInt64();
                Vector512<uint> packed = ComponentShuffle<WriteOrder<TPixel>>.Apply(Vector512.Narrow(lowerInt, upperInt).AsSingle()).AsUInt32();

                Store32BitComponents(packed, ref Unsafe.Add(ref output, i));
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            // One 256-bit float load carries 2 RGBA pixels -> two 256-bit double registers -> one 256-bit uint register (8 uints).
            Vector256<float> zero = Vector256<float>.Zero;
            Vector256<float> one = Vector256<float>.One;
            Vector256<double> maxDouble = Vector256.Create(Max);

            for (; i <= source.Length - 2; i += 2)
            {
                Vector256<float> clamped = ColorNumerics.ClampToFinite(
                    TOperator.Apply(Vector256.LoadUnsafe(ref input, (nuint)i * 4)),
                    zero,
                    one);

                (Vector256<double> lower, Vector256<double> upper) = Vector256.Widen(clamped);
                Vector256<ulong> lowerInt = Vector256.ConvertToInt64(Vector256.Round(lower * maxDouble)).AsUInt64();
                Vector256<ulong> upperInt = Vector256.ConvertToInt64(Vector256.Round(upper * maxDouble)).AsUInt64();
                Vector256<uint> packed = ComponentShuffle<WriteOrder<TPixel>>.Apply(Vector256.Narrow(lowerInt, upperInt).AsSingle()).AsUInt32();

                Store32BitComponents(packed, ref Unsafe.Add(ref output, i));
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            // One 128-bit float load carries 1 RGBA pixel -> two 128-bit double registers -> one 128-bit uint register (4 uints).
            // This consumes every remaining pixel on SIMD targets.
            Vector128<float> zero = Vector128<float>.Zero;
            Vector128<float> one = Vector128<float>.One;
            Vector128<double> maxDouble = Vector128.Create(Max);

            for (; i < source.Length; i++)
            {
                Vector128<float> clamped = ColorNumerics.ClampToFinite(
                    TOperator.Apply(Vector128.LoadUnsafe(ref input, (nuint)i * 4)),
                    zero,
                    one);

                (Vector128<double> lower, Vector128<double> upper) = Vector128.Widen(clamped);
                Vector128<ulong> lowerInt = Vector128.ConvertToInt64(Vector128.Round(lower * maxDouble)).AsUInt64();
                Vector128<ulong> upperInt = Vector128.ConvertToInt64(Vector128.Round(upper * maxDouble)).AsUInt64();
                Vector128<uint> packed = ComponentShuffle<WriteOrder<TPixel>>.Apply(Vector128.Narrow(lowerInt, upperInt).AsSingle()).AsUInt32();

                Unsafe.Add(ref output, i) = Unsafe.As<Vector128<uint>, TPixel>(ref packed);
            }
        }

        // Scalar fallback for targets without 128-bit hardware acceleration.
        for (; i < source.Length; i++)
        {
            destination[i] = this.Pack(TOperator.Apply(source[i]));
        }
    }

    /// <summary>
    /// Converts unsigned RGB components to normalized vectors. The alpha channel is always opaque.
    /// </summary>
    /// <typeparam name="TCurve">The SDR transfer curve, or <see cref="CompandingUtilities.IdentityCurve"/> for no companding.</typeparam>
    /// <param name="source">The 3-component 32-bit source pixels.</param>
    /// <param name="destination">The destination vectors.</param>
    // Keep the transfer curve outside the caller so the JIT can inline each vector operation here.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void UnpackOpaqueTriplets<TCurve>(ReadOnlySpan<TPixel> source, Span<Vector4> destination)
        where TCurve : struct, CompandingUtilities.ICompandingCurve
    {
        // Every triplet has the size of Vector3. Deinterleave3 moves all 32 bits of each
        // component. Reorder the three planes before interleaving them with opaque alpha.
        ReadOnlySpan<Vector3> triples = MemoryMarshal.Cast<TPixel, Vector3>(source);
        ref float output = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(destination));
        int i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            // Deinterleave 16 RGB96 pixels (48 uints) into planar R, G, B registers, expand RGB only, and interleave with A = 1.
            nuint groups = (source.Length - i).Vector512Count<float>();
            Vector512<float> scale = Vector512.Create(InvMax);
            Vector512<float> opaque = Vector512<float>.One;

            for (nuint group = 0; group < groups; group++, i += Vector512<float>.Count)
            {
                SimdUtils.Deinterleave3(triples, i, out Vector512<float> rBits, out Vector512<float> gBits, out Vector512<float> bBits);
                Vector512<float> r = TCurve.Expand(Vector512.ConvertToSingle(rBits.AsUInt32()) * scale);
                Vector512<float> g = TCurve.Expand(Vector512.ConvertToSingle(gBits.AsUInt32()) * scale);
                Vector512<float> b = TCurve.Expand(Vector512.ConvertToSingle(bBits.AsUInt32()) * scale);
                ComponentShuffle<ReadOrder<TPixel>>.Invoke(ref r, ref g, ref b, ref opaque);
                SimdUtils.Interleave4(r, g, b, opaque, ref Unsafe.Add(ref output, (nuint)i * 4));
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            // Deinterleave 8 RGB96 pixels (24 uints) into planar R, G, B registers, expand RGB only, and interleave with A = 1.
            nuint groups = (source.Length - i).Vector256Count<float>();
            Vector256<float> scale = Vector256.Create(InvMax);
            Vector256<float> opaque = Vector256<float>.One;

            for (nuint group = 0; group < groups; group++, i += Vector256<float>.Count)
            {
                SimdUtils.Deinterleave3(triples, i, out Vector256<float> rBits, out Vector256<float> gBits, out Vector256<float> bBits);
                Vector256<float> r = TCurve.Expand(Vector256.ConvertToSingle(rBits.AsUInt32()) * scale);
                Vector256<float> g = TCurve.Expand(Vector256.ConvertToSingle(gBits.AsUInt32()) * scale);
                Vector256<float> b = TCurve.Expand(Vector256.ConvertToSingle(bBits.AsUInt32()) * scale);
                ComponentShuffle<ReadOrder<TPixel>>.Invoke(ref r, ref g, ref b, ref opaque);
                SimdUtils.Interleave4(r, g, b, opaque, ref Unsafe.Add(ref output, (nuint)i * 4));
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            // Deinterleave 4 RGB96 pixels (12 uints) into planar R, G, B registers, expand RGB only, and interleave with A = 1.
            nuint groups = (source.Length - i).Vector128Count<float>();
            Vector128<float> scale = Vector128.Create(InvMax);
            Vector128<float> opaque = Vector128<float>.One;

            for (nuint group = 0; group < groups; group++, i += Vector128<float>.Count)
            {
                SimdUtils.Deinterleave3(triples, i, out Vector128<float> rBits, out Vector128<float> gBits, out Vector128<float> bBits);
                Vector128<float> r = TCurve.Expand(Vector128.ConvertToSingle(rBits.AsUInt32()) * scale);
                Vector128<float> g = TCurve.Expand(Vector128.ConvertToSingle(gBits.AsUInt32()) * scale);
                Vector128<float> b = TCurve.Expand(Vector128.ConvertToSingle(bBits.AsUInt32()) * scale);
                ComponentShuffle<ReadOrder<TPixel>>.Invoke(ref r, ref g, ref b, ref opaque);
                SimdUtils.Interleave4(r, g, b, opaque, ref Unsafe.Add(ref output, (nuint)i * 4));
            }
        }

        // Use the same curve for each remaining pixel. It preserves opaque alpha.
        for (; i < source.Length; i++)
        {
            destination[i] = Expand<TCurve>(this.Unpack(source[i]));
        }
    }
}
