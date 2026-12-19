// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.PixelFormats.Operations.Shuffle;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Signed;

/// <summary>
/// Converts one to four signed 16-bit components in any component order.
/// Native values range from -32768 to 32767. Normalized values range from 0 to 1.
/// </summary>
/// <typeparam name="TPixel">The signed-short pixel format.</typeparam>
public class Int16PixelOperations<TPixel> : SignedPixelOperations<TPixel, short>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private const float ShortMaximum = short.MaxValue;
    private const float SignedIntegerMinimum = short.MinValue;
    private const float SignedIntegerRange = ushort.MaxValue;

    private readonly Vector4 nativeOffset;
    private readonly Vector4 nativeMagnitude;
    private readonly bool signedNormalized;

    /// <summary>
    /// Initializes a new instance of the <see cref="Int16PixelOperations{TPixel}"/> class.
    /// </summary>
    /// <exception cref="InvalidOperationException">The pixel size does not match the stored components.</exception>
    public Int16PixelOperations()
        : this(normalized: false)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Int16PixelOperations{TPixel}"/> class.
    /// </summary>
    /// <param name="normalized">Whether native components use signed-normalized units.</param>
    private protected Int16PixelOperations(bool normalized)
    {
        this.signedNormalized = normalized;

        // For integers, add 32768 and divide by 65535. For signed normalized values, add 1 and divide by 2.
        // Use offset zero and divisor one for absent components. This keeps implicit colors at zero and alpha at one.
        float offset = normalized ? 1F : -(float)short.MinValue;
        float magnitude = normalized ? 2F : ushort.MaxValue;
        Vector4 stored = WriteOrder<TPixel>.Mask;
        this.nativeOffset = Vector4.ConditionalSelect(stored, new Vector4(offset), Vector4.Zero);
        this.nativeMagnitude = Vector4.ConditionalSelect(stored, new Vector4(magnitude), Vector4.One);
    }

    /// <inheritdoc/>
    internal sealed override ComponentEncoding Encoding => this.signedNormalized ? ComponentEncoding.SignedNormalized : ComponentEncoding.SignedInteger;

    /// <inheritdoc/>
    protected internal override TPixel WithAlpha(Configuration configuration, TPixel source, float alpha)
        => ReplaceStoredAlpha(source, (short)EncodeComponents(new Vector4(alpha), this.signedNormalized, true).W);

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private protected sealed override Vector4 Unpack<TCurve, TAlpha>(TPixel source, bool normalized)
    {
        // Read only the declared fields. Restore absent components after converting the signed codes.
        ulong packed = LoadPackedComponents(source);
        packed = ComponentShuffle<ReadOrder<TPixel>>.Invoke(packed);
        Vector4 codes = new((short)packed, (short)(packed >> 16), (short)(packed >> 32), (short)(packed >> 48));
        bool convert = !TCurve.IsIdentity || !TAlpha.IsIdentity;
        Vector4 value = RestoreImplicitComponents<TPixel>(ConvertToVector4(codes, this.signedNormalized, normalized || convert));
        Vector4 result = Apply<TAlpha>(Expand<TCurve>(value));
        if (!normalized && convert)
        {
            Vector4 native = RestoreImplicitComponents<TPixel>(ConvertToVector4(codes, this.signedNormalized, false));
            result = RestoreSignedUnits(native, value, result, this.nativeMagnitude, -this.nativeOffset);
        }

        return result;
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private protected sealed override TPixel Pack<TAlpha, TCurve>(Vector4 source, PixelVectorRepresentation representation)
    {
        bool normalized = representation is PixelVectorRepresentation.UnassociatedNormalized or PixelVectorRepresentation.AssociatedNormalized;
        bool mapToNormalized = !normalized && (!TAlpha.IsIdentity || !TCurve.IsIdentity);
        Vector4 value = mapToNormalized ? (source + this.nativeOffset) / this.nativeMagnitude : source;
        Vector4 result = Compress<TCurve>(Apply<TAlpha>(value));
        if (mapToNormalized)
        {
            result = RestoreSignedUnits(source, value, result, this.nativeMagnitude, -this.nativeOffset);
        }

        // Put the stored words first. The typed write discards any remaining words.
        Vector4 codes = EncodeComponents(result, this.signedNormalized, normalized);
        ulong packed = (ushort)(int)codes.X |
            ((ulong)(ushort)(int)codes.Y << 16) |
            ((ulong)(ushort)(int)codes.Z << 32) |
            ((ulong)(ushort)(int)codes.W << 48);

        packed = ComponentShuffle<WriteOrder<TPixel>>.Invoke(packed);
        return StorePackedComponents<TPixel>(packed);
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected sealed override void Unpack<TCurve, TAlpha>(ReadOnlySpan<TPixel> source, Span<Vector4> destination, bool normalized)
    {
        ref ushort sourceBits = ref Unsafe.As<TPixel, ushort>(ref MemoryMarshal.GetReference(source));
        ref Vector4 destinationBase = ref MemoryMarshal.GetReference(destination);
        int componentCount = WriteOrder<TPixel>.ComponentCount;
        bool signedNormalized = this.signedNormalized;

        // A native read without a curve or alpha change keeps the original signed values.
        bool convert = !TCurve.IsIdentity || !TAlpha.IsIdentity;
        bool decodeNormalized = normalized || convert;
        bool mapToNative = convert && !normalized;
        Vector128<float> magnitude = this.nativeMagnitude.AsVector128();
        Vector128<float> offset = (-this.nativeOffset).AsVector128();
        int index = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            int pixelsPerVector = Vector512<float>.Count / Vector128<float>.Count;
            Vector512<float> magnitude512 = Vector512.Create(Vector256.Create(magnitude, magnitude), Vector256.Create(magnitude, magnitude));
            Vector512<float> offset512 = Vector512.Create(Vector256.Create(offset, offset), Vector256.Create(offset, offset));

            for (; index <= source.Length - pixelsPerVector; index += pixelsPerVector)
            {
                // Pad each pixel to four words. Restore missing components after the numeric conversion
                // because native zero does not map to normalized zero in a signed format.
                Load16BitComponents(ref sourceBits, (nuint)index * (uint)componentCount, componentCount, out Vector256<ushort> bits);

                // Move each group to RGBA order. Widen signed words to preserve negative values.
                Vector256<short> packed = ComponentShuffle<ReadOrder<TPixel>>.Invoke(bits).AsInt16();
                Vector512<int> integers = Vector512.Create(Vector256.WidenLower(packed), Vector256.WidenUpper(packed));
                Vector512<float> codes = Vector512.ConvertToSingle(integers);
                Vector512<float> value = RestoreImplicitComponents<TPixel>(ConvertToVector4(codes, signedNormalized, decodeNormalized));
                Vector512<float> converted = TAlpha.Apply(Expand<TCurve>(value));

                if (mapToNative)
                {
                    Vector512<float> native = RestoreImplicitComponents<TPixel>(ConvertToVector4(codes, signedNormalized, false));
                    converted = RestoreSignedUnits(native, value, converted, magnitude512, offset512);
                }

                Unsafe.As<Vector4, Vector512<float>>(ref Unsafe.Add(ref destinationBase, (uint)index)) = converted;
            }
        }

        // The index counts pixels. Read complete pairs before the last pixel. No load needs row padding.
        if (Vector256.IsHardwareAccelerated)
        {
            int pixelsPerVector = Vector256<float>.Count / Vector128<float>.Count;
            Vector256<float> magnitude256 = Vector256.Create(magnitude, magnitude);
            Vector256<float> offset256 = Vector256.Create(offset, offset);

            for (; index <= source.Length - pixelsPerVector; index += pixelsPerVector)
            {
                Load16BitComponents(ref sourceBits, (nuint)index * (uint)componentCount, componentCount, out Vector128<ushort> bits);
                Vector128<short> packed = ComponentShuffle<ReadOrder<TPixel>>.Invoke(bits).AsInt16();
                Vector256<int> integers = Vector256.Create(Vector128.WidenLower(packed), Vector128.WidenUpper(packed));
                Vector256<float> codes = Vector256.ConvertToSingle(integers);
                Vector256<float> value = RestoreImplicitComponents<TPixel>(ConvertToVector4(codes, signedNormalized, decodeNormalized));
                Vector256<float> converted = TAlpha.Apply(Expand<TCurve>(value));

                if (mapToNative)
                {
                    Vector256<float> native = RestoreImplicitComponents<TPixel>(ConvertToVector4(codes, signedNormalized, false));
                    converted = RestoreSignedUnits(native, value, converted, magnitude256, offset256);
                }

                Unsafe.As<Vector4, Vector256<float>>(ref Unsafe.Add(ref destinationBase, (uint)index)) = converted;
            }
        }

        // Read each remaining pixel with the scalar operation.
        for (; index < source.Length; index++)
        {
            destination[index] = this.Unpack<TCurve, TAlpha>(source[index], normalized);
        }
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private protected sealed override void Pack<TAlpha, TCurve>(
        ReadOnlySpan<Vector4> source,
        Span<TPixel> destination,
        PixelVectorRepresentation representation)
    {
        bool normalized = representation is PixelVectorRepresentation.UnassociatedNormalized or PixelVectorRepresentation.AssociatedNormalized;
        ref Vector4 sourceBase = ref MemoryMarshal.GetReference(source);
        ref ushort destinationBits = ref Unsafe.As<TPixel, ushort>(ref MemoryMarshal.GetReference(destination));
        int componentCount = WriteOrder<TPixel>.ComponentCount;
        bool signedNormalized = this.signedNormalized;

        // Keep the original signed values when both operations leave the input unchanged.
        bool mapToNormalized = !normalized && (!TAlpha.IsIdentity || !TCurve.IsIdentity);
        Vector128<float> magnitude = this.nativeMagnitude.AsVector128();
        Vector128<float> offset = this.nativeOffset.AsVector128();
        int index = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            int pixelsPerVector = Vector512<float>.Count / Vector128<float>.Count;
            Vector512<float> magnitude512 = Vector512.Create(Vector256.Create(magnitude, magnitude), Vector256.Create(magnitude, magnitude));
            Vector512<float> offset512 = Vector512.Create(Vector256.Create(offset, offset), Vector256.Create(offset, offset));

            for (; index <= source.Length - pixelsPerVector; index += pixelsPerVector)
            {
                Vector512<float> vectors = Unsafe.As<Vector4, Vector512<float>>(ref Unsafe.Add(ref sourceBase, (uint)index));

                Vector512<float> value = mapToNormalized ? (vectors + offset512) / magnitude512 : vectors;
                Vector512<float> result = Compress<TCurve>(TAlpha.Apply(value));
                if (mapToNormalized)
                {
                    result = RestoreSignedUnits(vectors, value, result, magnitude512, -offset512);
                }

                Vector512<int> integers = EncodeComponents(result, signedNormalized, normalized);

                // Put each group in storage order before the store removes any padding.
                Vector256<short> packed = Vector256.NarrowWithSaturation(integers.GetLower(), integers.GetUpper());
                Vector256<ushort> stored = ComponentShuffle<WriteOrder<TPixel>>.Invoke(packed.AsUInt16());
                Store16BitComponents(stored, ref destinationBits, (nuint)index * (uint)componentCount, componentCount);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            int pixelsPerVector = Vector256<float>.Count / Vector128<float>.Count;
            Vector256<float> magnitude256 = Vector256.Create(magnitude, magnitude);
            Vector256<float> offset256 = Vector256.Create(offset, offset);

            for (; index <= source.Length - pixelsPerVector; index += pixelsPerVector)
            {
                Vector256<float> vectors = Unsafe.As<Vector4, Vector256<float>>(ref Unsafe.Add(ref sourceBase, (uint)index));

                Vector256<float> value = mapToNormalized ? (vectors + offset256) / magnitude256 : vectors;
                Vector256<float> result = Compress<TCurve>(TAlpha.Apply(value));
                if (mapToNormalized)
                {
                    result = RestoreSignedUnits(vectors, value, result, magnitude256, -offset256);
                }

                Vector256<int> integers = EncodeComponents(result, signedNormalized, normalized);
                Vector128<short> packed = Vector128.NarrowWithSaturation(integers.GetLower(), integers.GetUpper());
                Vector128<ushort> stored = ComponentShuffle<WriteOrder<TPixel>>.Invoke(packed.AsUInt16());
                Store16BitComponents(stored, ref destinationBits, (nuint)index * (uint)componentCount, componentCount);
            }
        }

        for (; index < source.Length; index++)
        {
            destination[index] = this.Pack<TAlpha, TCurve>(source[index], representation);
        }
    }

    /// <summary>
    /// Converts signed integer components to native or normalized vectors while preserving the scalar conversion order.
    /// </summary>
    /// <param name="source">The signed integer components.</param>
    /// <param name="signedNormalized">Whether native components use signed-normalized values.</param>
    /// <param name="normalized">Whether to map native components to the normalized range.</param>
    /// <returns>The converted vectors.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> ConvertToVector4(Vector512<float> source, bool signedNormalized, bool normalized)
    {
        if (signedNormalized)
        {
            return DecodeSignedNormalized(source, ShortMaximum, normalized);
        }

        // Signed integers use every code, including -32768.
        if (normalized)
        {
            source -= Vector512.Create(SignedIntegerMinimum);
            source /= Vector512.Create(SignedIntegerRange);
        }

        return source;
    }

    /// <summary>
    /// Converts signed integer components to native or normalized vectors while preserving the scalar conversion order.
    /// </summary>
    /// <param name="source">The signed integer components.</param>
    /// <param name="signedNormalized">Whether native components use signed-normalized values.</param>
    /// <param name="normalized">Whether to map native components to the normalized range.</param>
    /// <returns>The converted vectors.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> ConvertToVector4(Vector256<float> source, bool signedNormalized, bool normalized)
    {
        if (signedNormalized)
        {
            return DecodeSignedNormalized(source, ShortMaximum, normalized);
        }

        // Signed integers use every code, including -32768.
        if (normalized)
        {
            source -= Vector256.Create(SignedIntegerMinimum);
            source /= Vector256.Create(SignedIntegerRange);
        }

        return source;
    }

    /// <summary>
    /// Converts signed integer components to native or normalized vectors while preserving the scalar conversion order.
    /// </summary>
    /// <param name="source">The signed integer components.</param>
    /// <param name="signedNormalized">Whether native components use signed-normalized values.</param>
    /// <param name="normalized">Whether to map native components to the normalized range.</param>
    /// <returns>The converted vectors.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector4 ConvertToVector4(Vector4 source, bool signedNormalized, bool normalized)
    {
        if (signedNormalized)
        {
            return DecodeSignedNormalized(source, ShortMaximum, normalized);
        }

        // Signed integers use every code, including -32768.
        if (normalized)
        {
            source -= new Vector4(SignedIntegerMinimum);
            source /= new Vector4(SignedIntegerRange);
        }

        return source;
    }

    /// <summary>
    /// Converts vectors to signed integer components using the format's packing contract.
    /// </summary>
    /// <param name="source">The source vectors.</param>
    /// <param name="signedNormalized">Whether native components use signed-normalized values.</param>
    /// <param name="normalized">Whether the source vectors use the normalized range.</param>
    /// <returns>The converted integer components.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<int> EncodeComponents(Vector512<float> source, bool signedNormalized, bool normalized)
    {
        if (signedNormalized)
        {
            return EncodeSignedNormalized(source, ShortMaximum, normalized);
        }

        // Bound each lane in its input range. The offset maps zero to -32768 and one to 32767.
        if (normalized)
        {
            source = ColorNumerics.ClampToFinite(source, Vector512<float>.Zero, Vector512<float>.One);
            source *= Vector512.Create(SignedIntegerRange);
            source += Vector512.Create(SignedIntegerMinimum);
        }
        else
        {
            source = ColorNumerics.ClampToFinite(source, Vector512.Create((float)short.MinValue), Vector512.Create((float)short.MaxValue));
        }

        return Vector512_.ConvertToInt32RoundToEven(source);
    }

    /// <summary>
    /// Converts vectors to signed integer components using the format's packing contract.
    /// </summary>
    /// <param name="source">The source vectors.</param>
    /// <param name="signedNormalized">Whether native components use signed-normalized values.</param>
    /// <param name="normalized">Whether the source vectors use the normalized range.</param>
    /// <returns>The converted integer components.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> EncodeComponents(Vector256<float> source, bool signedNormalized, bool normalized)
    {
        if (signedNormalized)
        {
            return EncodeSignedNormalized(source, ShortMaximum, normalized);
        }

        // Bound each lane in its input range. The offset maps zero to -32768 and one to 32767.
        if (normalized)
        {
            source = ColorNumerics.ClampToFinite(source, Vector256<float>.Zero, Vector256<float>.One);
            source *= Vector256.Create(SignedIntegerRange);
            source += Vector256.Create(SignedIntegerMinimum);
        }
        else
        {
            source = ColorNumerics.ClampToFinite(source, Vector256.Create((float)short.MinValue), Vector256.Create((float)short.MaxValue));
        }

        return Vector256_.ConvertToInt32RoundToEven(source);
    }

    /// <summary>
    /// Converts vectors to signed integer components using the format's packing contract.
    /// </summary>
    /// <param name="source">The source vectors.</param>
    /// <param name="signedNormalized">Whether native components use signed-normalized values.</param>
    /// <param name="normalized">Whether the source vectors use the normalized range.</param>
    /// <returns>The converted integer components.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector4 EncodeComponents(Vector4 source, bool signedNormalized, bool normalized)
    {
        if (signedNormalized)
        {
            return EncodeSignedNormalized(source, ShortMaximum, normalized);
        }

        // Bound each lane in its input range. The offset maps zero to -32768 and one to 32767.
        if (normalized)
        {
            source = ColorNumerics.ClampToFinite(source, Vector4.Zero, Vector4.One);
            source *= new Vector4(SignedIntegerRange);
            source += new Vector4(SignedIntegerMinimum);
        }
        else
        {
            source = ColorNumerics.ClampToFinite(source, new Vector4(short.MinValue), new Vector4(short.MaxValue));
        }

        return Vector4.Round(source);
    }
}
