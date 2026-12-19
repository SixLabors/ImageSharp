// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles.Companding;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Signed;

/// <summary>
/// Converts signed bytes with associated alpha. Declare the components in storage order.
/// Specify <see cref="PixelAlphaRepresentation.Associated"/>. In native units, -1 means transparent and 1 means opaque.
/// </summary>
/// <typeparam name="TPixel">The associated pixel format.</typeparam>
public class AssociatedNormalizedSBytePixelOperations<TPixel> : NormalizedSBytePixelOperations<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <inheritdoc/>
    protected override Vector4 Unpack(TPixel source)
        => Read<ReadAssociatedOperator, CompandingUtilities.IdentityCurve, IdentityOperator>(source, true);

    /// <inheritdoc/>
    protected internal override Vector4 ToVector4Core(Configuration configuration, TPixel source, PixelVectorRepresentation representation, bool compand)
    {
        if (representation == PixelVectorRepresentation.UnassociatedNormalized)
        {
            Vector4 value = this.Unpack(source);
            return compand ? Expand<SRgbCompanding.SdrCurve>(value) : value;
        }

        if (representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized)
        {
            bool normalized = representation == PixelVectorRepresentation.AssociatedNormalized;

            // Keep the stored components on a direct read. A curve needs straight RGB.
            return compand
                ? Read<ReadAssociatedOperator, SRgbCompanding.SdrCurve, AssociatedAlphaOperator>(source, normalized)
                : this.Unpack<CompandingUtilities.IdentityCurve, IdentityOperator>(source, normalized);
        }

        return compand
            ? Read<ReadAssociatedOperator, SRgbCompanding.SdrCurve, IdentityOperator>(source, false)
            : Read<ReadAssociatedOperator, CompandingUtilities.IdentityCurve, IdentityOperator>(source, false);
    }

    /// <inheritdoc/>
    protected internal override void ToVector4Core(
        Configuration configuration,
        ReadOnlySpan<TPixel> source,
        Span<Vector4> destination,
        PixelVectorRepresentation representation,
        bool compand)
    {
        bool normalized = representation is PixelVectorRepresentation.UnassociatedNormalized or PixelVectorRepresentation.AssociatedNormalized;
        if (representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized)
        {
            if (compand)
            {
                Read<ReadAssociatedOperator, SRgbCompanding.SdrCurve, AssociatedAlphaOperator>(source, destination, normalized);
            }
            else
            {
                this.Unpack<CompandingUtilities.IdentityCurve, IdentityOperator>(source, destination, normalized);
            }
        }
        else if (compand)
        {
            Read<ReadAssociatedOperator, SRgbCompanding.SdrCurve, IdentityOperator>(source, destination, normalized);
        }
        else
        {
            Read<ReadAssociatedOperator, CompandingUtilities.IdentityCurve, IdentityOperator>(source, destination, normalized);
        }
    }

    /// <inheritdoc/>
    protected internal override TPixel FromVector4Core(Configuration configuration, Vector4 source, PixelVectorRepresentation representation, bool compand)
    {
        // A direct write adjusts RGB only for the change in alpha precision.
        if (!compand && (representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized))
        {
            return this.Pack<IdentityOperator, CompandingUtilities.IdentityCurve>(source, representation);
        }

        return base.FromVector4Core(configuration, source, representation, compand);
    }

    /// <inheritdoc/>
    protected internal override void FromVector4Core(
        Configuration configuration,
        ReadOnlySpan<Vector4> source,
        Span<TPixel> destination,
        PixelVectorRepresentation representation,
        bool compand)
    {
        if (!compand && (representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized))
        {
            this.Pack<IdentityOperator, CompandingUtilities.IdentityCurve>(source, destination, representation);
            return;
        }

        // Compression needs straight RGB, even when both input and storage include alpha.
        base.FromVector4Core(configuration, source, destination, representation, compand);
    }

    /// <summary>
    /// Unassociates the shifted signed codes before expansion. Both minimum codes represent minus one.
    /// Shift the codes to the range 0 to 254 so the division uses the original alpha precision.
    /// </summary>
    private readonly struct ReadAssociatedOperator : IRgbaOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 Apply(Vector4 source)
        {
            Vector4 maximum = new(SignedByteMaximum);
            return Numerics.UnPremultiply(Vector4.Max(source, -maximum) + maximum, SignedByteRange);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> source)
        {
            Vector128<float> maximum = Vector128.Create(SignedByteMaximum);
            return Numerics.UnPremultiply(Vector128.Max(source, -maximum) + maximum, SignedByteRange);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> source)
        {
            Vector256<float> maximum = Vector256.Create(SignedByteMaximum);
            return Numerics.UnPremultiply(Vector256.Max(source, -maximum) + maximum, SignedByteRange);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> source)
        {
            Vector512<float> maximum = Vector512.Create(SignedByteMaximum);
            return Numerics.UnPremultiply(Vector512.Max(source, -maximum) + maximum, SignedByteRange);
        }
    }
}
