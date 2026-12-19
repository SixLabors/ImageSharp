// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles.Companding;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.PixelFormats.Operations.Shuffle;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Signed;

/// <summary>
/// Converts one to four signed bytes in storage order. Native values range from -1 to 1.
/// Codes -128 and -127 both represent -1. A write of -1 stores -127.
/// </summary>
/// <typeparam name="TPixel">The signed pixel format.</typeparam>
public class NormalizedSBytePixelOperations<TPixel> : SignedPixelOperations<TPixel, sbyte>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <inheritdoc/>
    internal sealed override ComponentEncoding Encoding => ComponentEncoding.SignedNormalized;

    /// <inheritdoc/>
    protected internal override TPixel WithAlpha(Configuration configuration, TPixel source, float alpha)
        => IsAssociated
            ? base.WithAlpha(configuration, source, alpha)
            : ReplaceStoredAlpha(source, (sbyte)EncodeSignedNormalized(new Vector4(alpha), SignedByteMaximum, true).W);

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private protected sealed override Vector4 Unpack<TCurve, TAlpha>(TPixel source, bool normalized)
        => Read<IdentityOperator, TCurve, TAlpha>(source, normalized);

    /// <inheritdoc/>
    private protected sealed override void Unpack<TCurve, TAlpha>(ReadOnlySpan<TPixel> source, Span<Vector4> destination, bool normalized)
        => Read<IdentityOperator, TCurve, TAlpha>(source, destination, normalized);

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private protected sealed override TPixel Pack<TAlpha, TCurve>(Vector4 source, PixelVectorRepresentation representation)
    {
        bool normalized = representation is PixelVectorRepresentation.UnassociatedNormalized or PixelVectorRepresentation.AssociatedNormalized;
        bool associated = TAlpha.IsIdentity && (representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized);
        bool mapToNormalized = !normalized && (!TAlpha.IsIdentity || !TCurve.IsIdentity);
        Vector4 value = source;
        if (mapToNormalized)
        {
            // If the pixel omits alpha, the supplied opacity is already normalized.
            value = (source + Vector4.One) * 0.5F;
            if (PixelInfo.AlphaRepresentation == PixelAlphaRepresentation.None)
            {
                value.W = source.W;
            }
        }

        Vector4 result = Compress<TCurve>(Apply<TAlpha>(value));
        if (mapToNormalized)
        {
            result = RestoreSignedUnits(source, value, result, new Vector4(2F), -Vector4.One);
        }

        Vector4 codes = EncodeSignedByte<TPixel>(result, normalized, associated);

        // Each code fits in a signed byte. The write shuffle selects the bytes to store.
        uint packed = (byte)(int)codes.X |
            ((uint)(byte)(int)codes.Y << 8) |
            ((uint)(byte)(int)codes.Z << 16) |
            ((uint)(byte)(int)codes.W << 24);

        // Place the stored bytes first. The typed write discards any remaining bytes.
        uint stored = ComponentShuffle<WriteOrder<TPixel>>.Invoke(packed);
        return StorePackedComponents<TPixel>(stored);
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected sealed override void Pack<TAlpha, TCurve>(
        ReadOnlySpan<Vector4> source,
        Span<TPixel> destination,
        PixelVectorRepresentation representation)
    {
        bool normalized = representation is PixelVectorRepresentation.UnassociatedNormalized or PixelVectorRepresentation.AssociatedNormalized;
        bool associated = TAlpha.IsIdentity && (representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized);
        ref Vector4 sourceBase = ref MemoryMarshal.GetReference(source);
        ref TPixel destinationBase = ref MemoryMarshal.GetReference(destination);
        bool mapToNormalized = !normalized && (!TAlpha.IsIdentity || !TCurve.IsIdentity);
        int i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            int pixelsPerVector = Vector512<float>.Count / Vector128<float>.Count;

            for (; i <= source.Length - pixelsPerVector; i += pixelsPerVector)
            {
                Vector512<float> native = Unsafe.As<Vector4, Vector512<float>>(ref Unsafe.Add(ref sourceBase, (uint)i));
                Vector512<float> value = native;
                if (mapToNormalized)
                {
                    // Keep the supplied opacity when only colors use signed units.
                    value = (native + Vector512<float>.One) * 0.5F;
                    if (PixelInfo.AlphaRepresentation == PixelAlphaRepresentation.None)
                    {
                        value = Numerics.WithW(value, native);
                    }
                }

                Vector512<float> result = Compress<TCurve>(TAlpha.Apply(value));
                if (mapToNormalized)
                {
                    result = RestoreSignedUnits(native, value, result, Vector512.Create(2F), -Vector512<float>.One);
                }

                Vector512<int> integers = EncodeSignedByte<TPixel>(result, normalized, associated);

                // Narrow to four RGBA groups, then move each group to storage order.
                Vector256<short> shorts = Vector256.NarrowWithSaturation(integers.GetLower(), integers.GetUpper());
                Vector128<sbyte> packed = Vector128.NarrowWithSaturation(shorts.GetLower(), shorts.GetUpper());
                Vector128<byte> stored = ComponentShuffle<WriteOrder<TPixel>>.Invoke(packed.AsByte());
                Store8BitComponents(stored, ref Unsafe.Add(ref destinationBase, (uint)i), 4);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            int pixelsPerVector = Vector256<float>.Count / Vector128<float>.Count;

            for (; i <= source.Length - pixelsPerVector; i += pixelsPerVector)
            {
                Vector256<float> native = Unsafe.As<Vector4, Vector256<float>>(ref Unsafe.Add(ref sourceBase, (uint)i));
                Vector256<float> value = native;
                if (mapToNormalized)
                {
                    value = (native + Vector256<float>.One) * 0.5F;
                    if (PixelInfo.AlphaRepresentation == PixelAlphaRepresentation.None)
                    {
                        value = Numerics.WithW(value, native);
                    }
                }

                Vector256<float> result = Compress<TCurve>(TAlpha.Apply(value));
                if (mapToNormalized)
                {
                    result = RestoreSignedUnits(native, value, result, Vector256.Create(2F), -Vector256<float>.One);
                }

                Vector256<int> integers = EncodeSignedByte<TPixel>(result, normalized, associated);

                Vector128<short> shorts = Vector128.NarrowWithSaturation(integers.GetLower(), integers.GetUpper());
                Vector128<sbyte> packed = Vector128.NarrowWithSaturation(shorts, shorts);
                Vector128<byte> stored = ComponentShuffle<WriteOrder<TPixel>>.Invoke(packed.AsByte());
                Store8BitComponents(stored, ref Unsafe.Add(ref destinationBase, (uint)i), 2);
            }
        }

        for (; i < source.Length; i++)
        {
            destination[i] = this.Pack<TAlpha, TCurve>(source[i], representation);
        }
    }

    /// <summary>
    /// Reads one signed byte pixel in the requested units.
    /// </summary>
    /// <typeparam name="TInput">The operation that removes stored association, or identity for a direct read.</typeparam>
    /// <typeparam name="TCurve">The transfer curve for straight RGB.</typeparam>
    /// <typeparam name="TAlpha">The output alpha operation.</typeparam>
    /// <param name="source">The stored pixel.</param>
    /// <param name="normalized">Whether to return normalized values.</param>
    /// <returns>The converted components in RGBA order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private protected static Vector4 Read<TInput, TCurve, TAlpha>(TPixel source, bool normalized)
        where TInput : struct, IRgbaOperator
        where TCurve : struct, CompandingUtilities.ICompandingCurve
        where TAlpha : struct, IRgbaOperator
    {
        Vector4 codes = LoadCodes(source);
        bool transform = !TInput.IsIdentity || !TCurve.IsIdentity || !TAlpha.IsIdentity;
        Vector4 value = TInput.IsIdentity
            ? DecodeSignedNormalized(codes, SignedByteMaximum, normalized || transform)
            : Apply<TInput>(codes);

        Vector4 result = Apply<TAlpha>(Expand<TCurve>(value));
        if (!normalized && transform)
        {
            // Preserve the original signed code for channels that did not change.
            Vector4 original = TInput.IsIdentity ? value : DecodeSignedNormalized(codes, SignedByteMaximum, true);
            Vector4 native = DecodeSignedNormalized(codes, SignedByteMaximum, false);
            result = RestoreSignedUnits(native, original, result, new Vector4(2F), -Vector4.One);
        }

        return RestoreImplicitComponents<TPixel>(result);
    }

    /// <summary>
    /// Loads signed byte groups for straight and associated storage.
    /// </summary>
    /// <typeparam name="TInput">The operation that removes stored association, or identity for a direct read.</typeparam>
    /// <typeparam name="TCurve">The transfer curve for straight RGB.</typeparam>
    /// <typeparam name="TAlpha">The output alpha operation.</typeparam>
    /// <param name="source">The stored pixels.</param>
    /// <param name="destination">One vector per source pixel.</param>
    /// <param name="normalized">Whether to return normalized values.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected static void Read<TInput, TCurve, TAlpha>(ReadOnlySpan<TPixel> source, Span<Vector4> destination, bool normalized)
        where TInput : struct, IRgbaOperator
        where TCurve : struct, CompandingUtilities.ICompandingCurve
        where TAlpha : struct, IRgbaOperator
    {
        ref TPixel sourceBase = ref MemoryMarshal.GetReference(source);
        ref Vector4 destinationBase = ref MemoryMarshal.GetReference(destination);
        bool transform = !TInput.IsIdentity || !TCurve.IsIdentity || !TAlpha.IsIdentity;
        bool decodeNormalized = normalized || transform;
        bool mapToNative = transform && !normalized;

        // A zero code maps to 0.5 in normalized units. Restore missing colors after the conversion.
        int i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            int pixelsPerVector = Vector512<float>.Count / Vector128<float>.Count;

            for (; i <= source.Length - pixelsPerVector; i += pixelsPerVector)
            {
                LoadCodes(ref Unsafe.Add(ref sourceBase, (uint)i), out Vector512<float> codes);

                Vector512<float> value = TInput.IsIdentity
                    ? DecodeSignedNormalized(codes, SignedByteMaximum, decodeNormalized)
                    : TInput.Apply(codes);

                Vector512<float> vector = TAlpha.Apply(Expand<TCurve>(value));

                if (mapToNative)
                {
                    Vector512<float> original = TInput.IsIdentity ? value : DecodeSignedNormalized(codes, SignedByteMaximum, true);
                    Vector512<float> native = DecodeSignedNormalized(codes, SignedByteMaximum, false);
                    vector = RestoreSignedUnits(native, original, vector, Vector512.Create(2F), -Vector512<float>.One);
                }

                Unsafe.As<Vector4, Vector512<float>>(ref Unsafe.Add(ref destinationBase, (uint)i)) = RestoreImplicitComponents<TPixel>(vector);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            int pixelsPerVector = Vector256<float>.Count / Vector128<float>.Count;

            for (; i <= source.Length - pixelsPerVector; i += pixelsPerVector)
            {
                LoadCodes(ref Unsafe.Add(ref sourceBase, (uint)i), out Vector256<float> codes);
                Vector256<float> value = TInput.IsIdentity
                    ? DecodeSignedNormalized(codes, SignedByteMaximum, decodeNormalized)
                    : TInput.Apply(codes);

                Vector256<float> vector = TAlpha.Apply(Expand<TCurve>(value));

                if (mapToNative)
                {
                    Vector256<float> original = TInput.IsIdentity ? value : DecodeSignedNormalized(codes, SignedByteMaximum, true);
                    Vector256<float> native = DecodeSignedNormalized(codes, SignedByteMaximum, false);
                    vector = RestoreSignedUnits(native, original, vector, Vector256.Create(2F), -Vector256<float>.One);
                }

                Unsafe.As<Vector4, Vector256<float>>(ref Unsafe.Add(ref destinationBase, (uint)i)) = RestoreImplicitComponents<TPixel>(vector);
            }
        }

        for (; i < source.Length; i++)
        {
            destination[i] = Read<TInput, TCurve, TAlpha>(source[i], normalized);
        }
    }

    /// <summary>
    /// Moves one pixel to RGBA order before sign extension.
    /// </summary>
    /// <param name="source">The stored pixel.</param>
    /// <returns>Four signed codes. Missing components have zero codes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector4 LoadCodes(TPixel source)
    {
        uint packed = (uint)LoadPackedComponents(source);
        uint rgba = ComponentShuffle<ReadOrder<TPixel>>.Invoke(packed);
        return new Vector4((sbyte)rgba, (sbyte)(rgba >> 8), (sbyte)(rgba >> 16), (sbyte)(rgba >> 24));
    }

    /// <summary>
    /// Loads four packed pixels and converts their signed codes to floats.
    /// </summary>
    /// <param name="source">The first pixel of the group.</param>
    /// <param name="codes">The sixteen signed codes, in RGBA order for each pixel.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void LoadCodes(ref TPixel source, out Vector512<float> codes)
    {
        Vector128<byte> stored = Load8BitComponents(ref source, 4);

        Vector128<sbyte> rgba = ComponentShuffle<ReadOrder<TPixel>>.Invoke(stored).AsSByte();
        codes = Vector512.ConvertToSingle(Vector512_.Widen(rgba));
    }

    /// <summary>
    /// Loads two packed pixels and converts their signed codes to floats.
    /// </summary>
    /// <param name="source">The first pixel of the group.</param>
    /// <param name="codes">The eight signed codes, in RGBA order for each pixel.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void LoadCodes(ref TPixel source, out Vector256<float> codes)
    {
        Vector128<byte> stored = Load8BitComponents(ref source, 2);

        Vector64<sbyte> rgba = ComponentShuffle<ReadOrder<TPixel>>.Invoke(stored).GetLower().AsSByte();
        codes = Vector256.ConvertToSingle(Vector256_.Widen(rgba));
    }
}
