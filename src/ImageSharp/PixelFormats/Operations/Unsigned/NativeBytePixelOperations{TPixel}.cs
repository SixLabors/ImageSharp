// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles.Companding;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

/// <summary>
/// Converts one to four unsigned bytes in the declared component order.
/// Native values range from 0 to 255, including alpha. Normalized values range from 0 to 1.
/// </summary>
/// <typeparam name="TPixel">The byte format with optional straight alpha.</typeparam>
public class NativeBytePixelOperations<TPixel> : BytePixelOperations<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <inheritdoc/>
    protected internal override Vector4 ToVector4Core(Configuration configuration, TPixel source, PixelVectorRepresentation representation, bool compand)
    {
        if (!compand && representation == PixelVectorRepresentation.Unassociated)
        {
            return SimdUtils.UnpackUnsigned<byte, IdentityOperator>(ReadBytes(source));
        }

        Vector4 value = base.ToVector4Core(configuration, source, representation, compand);
        return representation is PixelVectorRepresentation.Unassociated or PixelVectorRepresentation.Associated
            ? Apply<ToNativeOperator<IdentityOperator>>(value)
            : value;
    }

    /// <inheritdoc/>
    protected internal override TPixel FromVector4Core(Configuration configuration, Vector4 source, PixelVectorRepresentation representation, bool compand)
    {
        if (representation is PixelVectorRepresentation.Unassociated or PixelVectorRepresentation.Associated)
        {
            if (!compand && representation == PixelVectorRepresentation.Unassociated)
            {
                return WritePacked(SimdUtils.PackByteMagnitudes(Apply<SimdUtils.ClampByteOperator>(source)));
            }

            source = Apply<ToNormalizedOperator<IdentityOperator>>(source);
        }

        return base.FromVector4Core(configuration, source, representation, compand);
    }

    /// <inheritdoc/>
    protected internal override void ToVector4Core(
        Configuration configuration,
        ReadOnlySpan<TPixel> source,
        Span<Vector4> destination,
        PixelVectorRepresentation representation,
        bool compand)
    {
        if (representation is PixelVectorRepresentation.UnassociatedNormalized or PixelVectorRepresentation.AssociatedNormalized)
        {
            base.ToVector4Core(configuration, source, destination, representation, compand);
            return;
        }

        // For straight RGB without a curve, widen the bytes directly.
        // For other native reads, apply the color and alpha operations in [0, 1] and restore byte units last.
        if (representation == PixelVectorRepresentation.Unassociated && !compand)
        {
            this.Unpack<IdentityOperator>(source, destination);
        }
        else if (!compand)
        {
            this.Unpack<ReadOperator<NormalizeOperator<byte>, CompandingUtilities.IdentityCurve, ToNativeOperator<AssociatedAlphaOperator>>>(
                source,
                destination);
        }
        else if (representation == PixelVectorRepresentation.Associated)
        {
            this.Unpack<ReadOperator<NormalizeOperator<byte>, SRgbCompanding.SdrCurve, ToNativeOperator<AssociatedAlphaOperator>>>(source, destination);
        }
        else
        {
            this.Unpack<ReadOperator<NormalizeOperator<byte>, SRgbCompanding.SdrCurve, ToNativeOperator<IdentityOperator>>>(source, destination);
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
        if (representation is PixelVectorRepresentation.UnassociatedNormalized or PixelVectorRepresentation.AssociatedNormalized)
        {
            base.FromVector4Core(configuration, source, destination, representation, compand);
            return;
        }

        if (representation == PixelVectorRepresentation.Unassociated && !compand)
        {
            this.Pack<SimdUtils.ClampByteOperator>(source, destination);
        }
        else if (!compand)
        {
            this.Pack<WriteOperator<ToNormalizedOperator<UnassociatedAlphaOperator>, CompandingUtilities.IdentityCurve, WriteUnassociatedUnormOperator<byte>>>(
                source,
                destination);
        }
        else if (representation == PixelVectorRepresentation.Associated)
        {
            this.Pack<WriteOperator<ToNormalizedOperator<UnassociatedAlphaOperator>, SRgbCompanding.SdrCurve, WriteUnassociatedUnormOperator<byte>>>(
                source,
                destination);
        }
        else
        {
            this.Pack<WriteOperator<ToNormalizedOperator<IdentityOperator>, SRgbCompanding.SdrCurve, WriteUnassociatedUnormOperator<byte>>>(
                source,
                destination);
        }
    }

    /// <summary>
    /// Applies <typeparamref name="TAlpha"/> to normalized components, then multiplies by 255 for native output.
    /// </summary>
    /// <typeparam name="TAlpha">The alpha step for each normalized pixel.</typeparam>
    private readonly struct ToNativeOperator<TAlpha> : IRgbaOperator
        where TAlpha : struct, IRgbaOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 Apply(Vector4 source)
            => TAlpha.Apply(source) * byte.MaxValue;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> source)
            => TAlpha.Apply(source) * Vector128.Create((float)byte.MaxValue);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> source)
            => TAlpha.Apply(source) * Vector256.Create((float)byte.MaxValue);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> source)
            => TAlpha.Apply(source) * Vector512.Create((float)byte.MaxValue);
    }

    /// <summary>
    /// Divides native components by 255, then applies <typeparamref name="TAlpha"/>.
    /// </summary>
    /// <typeparam name="TAlpha">The alpha step for each normalized pixel.</typeparam>
    private readonly struct ToNormalizedOperator<TAlpha> : IRgbaOperator
        where TAlpha : struct, IRgbaOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 Apply(Vector4 source)
            => TAlpha.Apply(source / byte.MaxValue);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> source)
            => TAlpha.Apply(source / Vector128.Create((float)byte.MaxValue));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> source)
            => TAlpha.Apply(source / Vector256.Create((float)byte.MaxValue));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> source)
            => TAlpha.Apply(source / Vector512.Create((float)byte.MaxValue));
    }
}
