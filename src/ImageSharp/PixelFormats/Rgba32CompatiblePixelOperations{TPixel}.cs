// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.PixelFormats.Utils;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Shares bulk conversion for RGB and RGBA byte layouts.
/// </summary>
/// <remarks>
/// Typed byte conversions supply channel order. Associated layouts retain their stored bytes when changing order.
/// Four-byte output packs directly into the destination and shuffles in place. Three-byte output retains its existing temporary row.
/// Expansion stages packed bytes in the unwritten end of the vector destination, so it needs no separate allocation.
/// </remarks>
/// <typeparam name="TPixel">The compatible RGB or RGBA byte pixel format.</typeparam>
internal abstract class Rgba32CompatiblePixelOperations<TPixel> : PixelOperations<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <summary>
    /// Gets the minimum straight-byte pixel count for destination staging.
    /// </summary>
    private static int Vector4ConversionThreshold => CalculateVector4ConversionThreshold();

    /// <inheritdoc />
    public override void ToUnassociatedVector4(Configuration configuration, ReadOnlySpan<TPixel> source, Span<Vector4> destination)
    {
        bool associated = TPixel.GetPixelTypeInfo().AlphaRepresentation == PixelAlphaRepresentation.Associated;

        if (!associated && source.Length < Vector4ConversionThreshold)
        {
            base.ToUnassociatedVector4(configuration, source, destination);

            return;
        }

        // Associated bytes are divided by their alpha byte in one division, so exact byte results stay exact.
        this.Unpack<PixelFormats.PixelOperations.NoAlphaOperator>(configuration, source, destination, associated);
    }

    /// <inheritdoc />
    public override void ToAssociatedVector4(Configuration configuration, ReadOnlySpan<TPixel> source, Span<Vector4> destination)
    {
        PixelAlphaRepresentation alphaRepresentation = TPixel.GetPixelTypeInfo().AlphaRepresentation;

        if (alphaRepresentation == PixelAlphaRepresentation.None)
        {
            // Formats without alpha supply opaque output, so the associated vectors are the straight vectors.
            this.ToUnassociatedVector4(configuration, source, destination);

            return;
        }

        if (alphaRepresentation == PixelAlphaRepresentation.Associated)
        {
            this.Unpack<PixelFormats.PixelOperations.NoAlphaOperator>(configuration, source, destination, false);
        }
        else if (source.Length < Vector4ConversionThreshold)
        {
            base.ToAssociatedVector4(configuration, source, destination);
        }
        else
        {
            // The unpack normalizes and associates each pixel in one pass.
            this.Unpack<PixelFormats.PixelOperations.AssociateOperator>(configuration, source, destination, false);
        }
    }

    /// <inheritdoc />
    public override void ToUnassociatedScaledVector4(Configuration configuration, ReadOnlySpan<TPixel> source, Span<Vector4> destination)
        => this.ToUnassociatedVector4(configuration, source, destination);

    /// <inheritdoc />
    public override void ToAssociatedScaledVector4(Configuration configuration, ReadOnlySpan<TPixel> source, Span<Vector4> destination)
        => this.ToAssociatedVector4(configuration, source, destination);

    /// <inheritdoc />
    internal override void ToAssociatedScaledVector4<TAlpha>(Configuration configuration, ReadOnlySpan<TPixel> source, Span<Vector4> destination)
    {
        PixelAlphaRepresentation alphaRepresentation = TPixel.GetPixelTypeInfo().AlphaRepresentation;

        // Associated and opaque bytes are already associated scaled vectors after normalization. Straight bytes need association first.
        if (alphaRepresentation == PixelAlphaRepresentation.Associated
            || (alphaRepresentation == PixelAlphaRepresentation.None && source.Length >= Vector4ConversionThreshold))
        {
            this.Unpack<TAlpha>(configuration, source, destination, false);
        }
        else
        {
            base.ToAssociatedScaledVector4<TAlpha>(configuration, source, destination);
        }
    }

    /// <inheritdoc />
    public override void FromUnassociatedVector4Destructive(Configuration configuration, Span<Vector4> source, Span<TPixel> destination)
    {
        Guard.DestinationShouldNotBeTooShort(source, destination, nameof(destination));

        if (TPixel.GetPixelTypeInfo().ComponentInfo!.Value.ComponentCount == 3 && source.Length < Vector4ConversionThreshold)
        {
            base.FromUnassociatedVector4Destructive(configuration, source, destination);

            return;
        }

        if (TPixel.GetPixelTypeInfo().AlphaRepresentation == PixelAlphaRepresentation.Associated)
        {
            // Use the rounded destination alpha before packing associated RGB, matching the single-pixel byte conversion.
            this.Pack<PixelFormats.PixelOperations.AssociateToUnormOperator<byte>>(configuration, source, destination[..source.Length]);
        }
        else
        {
            this.Pack<PixelFormats.PixelOperations.NoAlphaOperator>(configuration, source, destination[..source.Length]);
        }
    }

    /// <inheritdoc />
    public override void FromAssociatedVector4Destructive(Configuration configuration, Span<Vector4> source, Span<TPixel> destination)
    {
        Guard.DestinationShouldNotBeTooShort(source, destination, nameof(destination));

        if (TPixel.GetPixelTypeInfo().ComponentInfo!.Value.ComponentCount == 3 && source.Length < Vector4ConversionThreshold)
        {
            base.FromAssociatedVector4Destructive(configuration, source, destination);

            return;
        }

        if (TPixel.GetPixelTypeInfo().AlphaRepresentation == PixelAlphaRepresentation.Associated)
        {
            this.Pack<PixelFormats.PixelOperations.ReassociateToUnormOperator<byte>>(configuration, source, destination[..source.Length]);
        }
        else
        {
            // The pack unassociates and converts each pixel in one pass.
            this.Pack<PixelFormats.PixelOperations.UnassociateOperator>(configuration, source, destination[..source.Length]);
        }
    }

    /// <inheritdoc />
    public override void FromUnassociatedScaledVector4Destructive(Configuration configuration, Span<Vector4> source, Span<TPixel> destination)
        => this.FromUnassociatedVector4Destructive(configuration, source, destination);

    /// <inheritdoc />
    public override void FromAssociatedScaledVector4Destructive(Configuration configuration, Span<Vector4> source, Span<TPixel> destination)
        => this.FromAssociatedVector4Destructive(configuration, source, destination);

    /// <summary>
    /// Expands canonical RGBA bytes staged in the output storage to scaled vectors, and applies <typeparamref name="TAlpha"/> in
    /// the same pass.
    /// </summary>
    /// <typeparam name="TAlpha">The alpha step for each scaled pixel. It is not used when <paramref name="unassociate"/> is set.</typeparam>
    /// <param name="configuration">The conversion configuration.</param>
    /// <param name="source">The packed source pixels.</param>
    /// <param name="destination">The output vectors.</param>
    /// <param name="unassociate">Whether to divide associated bytes by their alpha byte.</param>
    private void Unpack<TAlpha>(Configuration configuration, ReadOnlySpan<TPixel> source, Span<Vector4> destination, bool unassociate)
        where TAlpha : struct, PixelFormats.PixelOperations.IAlphaOperator
    {
        Guard.NotNull(configuration, nameof(configuration));
        Guard.DestinationShouldNotBeTooShort(source, destination, nameof(destination));

        destination = destination[..source.Length];

        if (source.IsEmpty)
        {
            return;
        }

        // Output has four times as many bytes as packed RGBA. The final N-1 packed slots start at 4*N-(N-1) = 3*N+1.
        // Forward expansion consumes the staged bytes before overwriting them. Convert the overlapping final pixel last.
        int last = source.Length - 1;
        Span<byte> staging = MemoryMarshal.AsBytes(destination).Slice(((3 * source.Length) + 1) * 4, last * 4);
        bool associated = TPixel.GetPixelTypeInfo().AlphaRepresentation == PixelAlphaRepresentation.Associated;

        if (associated)
        {
            this.ToRgba32P(configuration, source[..last], MemoryMarshal.Cast<byte, Rgba32P>(staging));
        }
        else
        {
            this.ToRgba32(configuration, source[..last], MemoryMarshal.Cast<byte, Rgba32>(staging));
        }

        if (unassociate)
        {
            UnassociateBytes(staging, destination[..last]);
        }
        else
        {
            SimdUtils.ByteToNormalizedFloat<TAlpha>(staging, MemoryMarshal.Cast<Vector4, float>(destination[..last]));
        }

        // The last pixel overlaps the staged bytes, so the scalar conversion of the pixel type gives it.
        destination[last] = unassociate
            ? source[last].ToUnassociatedScaledVector4()
            : TAlpha.Apply(source[last].ToScaledVector4().AsVector128()).AsVector4();
    }

    /// <summary>
    /// Applies <typeparamref name="TAlpha"/> to scaled vectors, packs canonical RGBA bytes in the same pass, and uses the existing
    /// typed conversion for channel order.
    /// </summary>
    /// <param name="configuration">The conversion configuration.</param>
    /// <param name="source">The scaled components.</param>
    /// <param name="destination">The output pixels, restricted to the input count.</param>
    /// <typeparam name="TAlpha">
    /// The alpha step for each pixel. For an associated destination, its result is in byte magnitudes.
    /// </typeparam>
    private void Pack<TAlpha>(Configuration configuration, Span<Vector4> source, Span<TPixel> destination)
        where TAlpha : struct, PixelFormats.PixelOperations.IAlphaOperator
    {
        if (TPixel.GetPixelTypeInfo().ComponentInfo!.Value.ComponentCount == 4)
        {
            Span<byte> bytes = MemoryMarshal.AsBytes(destination);

            // All four-byte typed shuffles support identical source and destination storage. No temporary pixels are needed.
            if (TPixel.GetPixelTypeInfo().AlphaRepresentation == PixelAlphaRepresentation.Associated)
            {
                SimdUtils.FloatToByteSaturate<TAlpha>(MemoryMarshal.Cast<Vector4, float>(source), bytes);
                this.FromRgba32P(configuration, MemoryMarshal.Cast<byte, Rgba32P>(bytes), destination);
            }
            else
            {
                SimdUtils.NormalizedFloatToByteSaturate<TAlpha>(MemoryMarshal.Cast<Vector4, float>(source), bytes);
                this.FromRgba32(configuration, MemoryMarshal.Cast<byte, Rgba32>(bytes), destination);
            }
        }
        else
        {
            // Three-byte output has no space for an RGBA intermediate. But the destructive source row has 16 bytes for each pixel.
            // The method puts the 4-byte RGBA values at the start of that row.
            // Each SIMD block loads its 4 source vectors before it stores 1 byte vector.
            // Each later store ends before the next source vector that the method did not read.
            // The scalar remainder reads float i before it writes byte i. Thus, the RGBA bytes never overwrite floats that the method did not read.
            Span<Rgba32> packed = MemoryMarshal.Cast<Vector4, Rgba32>(source)[..source.Length];
            SimdUtils.NormalizedFloatToByteSaturate<TAlpha>(MemoryMarshal.Cast<Vector4, float>(source), MemoryMarshal.AsBytes(packed));
            this.FromRgba32(configuration, packed, destination);
        }
    }

    /// <summary>
    /// Selects the minimum input count at which RGBA staging uses accelerated conversion.
    /// </summary>
    /// <returns>64 when 128-bit vectors are accelerated, or the scalar-only threshold.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int CalculateVector4ConversionThreshold()
    {
        // The conversions convert the row tails with vectors at each width, so the threshold does not depend on the width.
        // The threshold covers only the cost of the staging pass. The bulk path takes less time than the single-pixel path at 64 pixels and more
        // time at 16 pixels (Rgb24 ToVector4 and FromVector4 benchmarks, with 512-bit and with 256-bit vectors).
        return Vector128.IsHardwareAccelerated ? 64 : int.MaxValue;
    }

    /// <summary>
    /// Converts associated RGBA byte components to an unassociated scaled vector.
    /// </summary>
    /// <param name="red">The associated red component.</param>
    /// <param name="green">The associated green component.</param>
    /// <param name="blue">The associated blue component.</param>
    /// <param name="alpha">The alpha component.</param>
    /// <returns>The unassociated scaled vector.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 UnassociateBytes(byte red, byte green, byte blue, byte alpha)
        => Numerics.UnPremultiply(Vector128.Create(red, green, blue, (float)alpha), byte.MaxValue).AsVector4();

    /// <summary>
    /// Converts packed RGBA byte magnitudes to unassociated scaled vectors.
    /// </summary>
    /// <param name="source">The packed RGBA bytes.</param>
    /// <param name="destination">The destination vectors.</param>
    public static void UnassociateBytes(ReadOnlySpan<byte> source, Span<Vector4> destination)
    {
        ref byte sourceBase = ref MemoryMarshal.GetReference(source);
        ref Vector4 destinationBase = ref MemoryMarshal.GetReference(destination);

        // Each packed component occupies one byte, so the destination Vector4 lane count also defines the source byte stride.
        int componentsPerPixel = Vector128<float>.Count;
        int i = 0;

        // Packed bytes have [R, G, B, A] order. The shared widening helpers keep that order.
        // Four pixels fit one 512-bit float vector; two fit one 256-bit float vector.
        if (Vector512.IsHardwareAccelerated)
        {
            int pixelsPerVector = Vector512<float>.Count / componentsPerPixel;

            for (; i <= destination.Length - pixelsPerVector; i += pixelsPerVector)
            {
                Vector512<int> integers = Vector512_.Widen(Vector128.LoadUnsafe(ref sourceBase, (nuint)(i * componentsPerPixel)));
                Unsafe.As<Vector4, Vector512<float>>(ref Unsafe.Add(ref destinationBase, (uint)i)) =
                    Numerics.UnPremultiply(Vector512.ConvertToSingle(integers), byte.MaxValue);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            int pixelsPerVector = Vector256<float>.Count / componentsPerPixel;

            for (; i <= destination.Length - pixelsPerVector; i += pixelsPerVector)
            {
                // An 8-byte load reads exactly two pixels, so the last pair of a row reads no padding.
                Vector256<int> integers = Vector256_.Widen(Vector64.LoadUnsafe(ref sourceBase, (nuint)(i * componentsPerPixel)));
                Unsafe.As<Vector4, Vector256<float>>(ref Unsafe.Add(ref destinationBase, (uint)i)) =
                    Numerics.UnPremultiply(Vector256.ConvertToSingle(integers), byte.MaxValue);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            // One 16-byte load supplies four pixels. Each pair of widening steps produces one complete RGBA float vector.
            int pixelsPerVector = Vector128<byte>.Count / componentsPerPixel;

            for (; i <= destination.Length - pixelsPerVector; i += pixelsPerVector)
            {
                Vector128_.Widen(
                    Vector128.LoadUnsafe(ref sourceBase, (nuint)(i * componentsPerPixel)),
                    out Vector128<int> integers0,
                    out Vector128<int> integers1,
                    out Vector128<int> integers2,
                    out Vector128<int> integers3);

                Unsafe.Add(ref destinationBase, (uint)i) =
                    Numerics.UnPremultiply(Vector128.ConvertToSingle(integers0), byte.MaxValue).AsVector4();

                Unsafe.Add(ref destinationBase, (uint)i + 1u) =
                    Numerics.UnPremultiply(Vector128.ConvertToSingle(integers1), byte.MaxValue).AsVector4();

                Unsafe.Add(ref destinationBase, (uint)i + 2u) =
                    Numerics.UnPremultiply(Vector128.ConvertToSingle(integers2), byte.MaxValue).AsVector4();

                Unsafe.Add(ref destinationBase, (uint)i + 3u) =
                    Numerics.UnPremultiply(Vector128.ConvertToSingle(integers3), byte.MaxValue).AsVector4();
            }
        }

        // Read only the four bytes of each remaining pixel. This also handles the full input when SIMD is unavailable.
        for (; i < destination.Length; i++)
        {
            int offset = i * componentsPerPixel;

            Unsafe.Add(ref destinationBase, (uint)i) = UnassociateBytes(
                Unsafe.Add(ref sourceBase, (uint)offset),
                Unsafe.Add(ref sourceBase, (uint)offset + 1u),
                Unsafe.Add(ref sourceBase, (uint)offset + 2u),
                Unsafe.Add(ref sourceBase, (uint)offset + 3u));
        }
    }

    /// <summary>
    /// Converts an unassociated scaled vector to associated byte magnitudes.
    /// </summary>
    /// <param name="source">The unassociated scaled vector.</param>
    /// <returns>The associated byte magnitudes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 AssociateToByte(Vector4 source)
        => PixelFormats.PixelOperations.AssociateToUnormOperator<byte>.Apply(source.AsVector128()).AsVector4();

    /// <summary>
    /// Converts an associated scaled vector to associated byte magnitudes using the alpha byte the destination stores.
    /// </summary>
    /// <param name="source">The associated scaled vector.</param>
    /// <returns>The associated byte magnitudes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 ReassociateToByte(Vector4 source)
        => PixelFormats.PixelOperations.ReassociateToUnormOperator<byte>.Apply(source.AsVector128()).AsVector4();

    /// <summary>
    /// Converts a floating-point byte magnitude to a byte.
    /// </summary>
    /// <param name="value">The byte magnitude.</param>
    /// <returns>The clamped byte, rounded to the nearest integer with ties to even.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte ConvertToByte(float value) => (byte)MathF.Round(ColorNumerics.ClampToFinite(value, 0, byte.MaxValue));
}
