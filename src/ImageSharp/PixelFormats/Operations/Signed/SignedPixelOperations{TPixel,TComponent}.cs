// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.ColorProfiles.Companding;
using SixLabors.ImageSharp.PixelFormats.Operations.Shuffle;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Signed;

/// <summary>
/// Converts signed components between native and normalized values.
/// </summary>
/// <remarks>
/// Declare the components in storage order in <see cref="PixelComponentInfo"/>. Store them consecutively without padding.
/// </remarks>
/// <typeparam name="TPixel">The stored pixel format.</typeparam>
/// <typeparam name="TComponent">The signed component in the pixel.</typeparam>
public abstract class SignedPixelOperations<TPixel, TComponent> : PixelOperations<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
    where TComponent : unmanaged, IBinaryInteger<TComponent>, ISignedNumber<TComponent>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SignedPixelOperations{TPixel, TComponent}"/> class.
    /// </summary>
    /// <exception cref="InvalidOperationException">The pixel size does not match the stored components.</exception>
    private protected SignedPixelOperations()
    {
        if (Unsafe.SizeOf<TPixel>() != WriteOrder<TPixel>.ComponentCount * Unsafe.SizeOf<TComponent>())
        {
            throw new InvalidOperationException("The pixel size must match the stored components.");
        }
    }

    /// <inheritdoc/>
    protected override Vector4 Unpack(TPixel source) => this.Unpack<CompandingUtilities.IdentityCurve, IdentityOperator>(source, true);

    /// <inheritdoc/>
    protected override TPixel Pack(Vector4 source)
        => this.Pack<IdentityOperator, CompandingUtilities.IdentityCurve>(source, PixelVectorRepresentation.UnassociatedNormalized);

    /// <inheritdoc/>
    protected internal override Vector4 ToVector4Core(Configuration configuration, TPixel source, PixelVectorRepresentation representation, bool compand)
    {
        if (representation == PixelVectorRepresentation.UnassociatedNormalized)
        {
            Vector4 value = this.Unpack(source);
            return compand ? Expand<SRgbCompanding.SdrCurve>(value) : value;
        }

        bool normalized = representation == PixelVectorRepresentation.AssociatedNormalized;
        if (PixelInfo.AlphaRepresentation != PixelAlphaRepresentation.None &&
            (representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized))
        {
            return compand
                ? this.Unpack<SRgbCompanding.SdrCurve, AssociatedAlphaOperator>(source, normalized)
                : this.Unpack<CompandingUtilities.IdentityCurve, AssociatedAlphaOperator>(source, normalized);
        }

        return compand
            ? this.Unpack<SRgbCompanding.SdrCurve, IdentityOperator>(source, normalized)
            : this.Unpack<CompandingUtilities.IdentityCurve, IdentityOperator>(source, normalized);
    }

    /// <inheritdoc/>
    protected internal override TPixel FromVector4Core(Configuration configuration, Vector4 source, PixelVectorRepresentation representation, bool compand)
    {
        if (representation == PixelVectorRepresentation.UnassociatedNormalized)
        {
            return this.Pack(compand ? Compress<SRgbCompanding.SdrCurve>(source) : source);
        }

        if (representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized)
        {
            return compand
                ? this.Pack<UnassociatedAlphaOperator, SRgbCompanding.SdrCurve>(source, representation)
                : this.Pack<UnassociatedAlphaOperator, CompandingUtilities.IdentityCurve>(source, representation);
        }

        return compand
            ? this.Pack<IdentityOperator, SRgbCompanding.SdrCurve>(source, representation)
            : this.Pack<IdentityOperator, CompandingUtilities.IdentityCurve>(source, representation);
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

        if (PixelInfo.AlphaRepresentation != PixelAlphaRepresentation.None &&
            (representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized))
        {
            if (compand)
            {
                this.Unpack<SRgbCompanding.SdrCurve, AssociatedAlphaOperator>(source, destination, normalized);
            }
            else
            {
                this.Unpack<CompandingUtilities.IdentityCurve, AssociatedAlphaOperator>(source, destination, normalized);
            }
        }
        else if (compand)
        {
            this.Unpack<SRgbCompanding.SdrCurve, IdentityOperator>(source, destination, normalized);
        }
        else
        {
            this.Unpack<CompandingUtilities.IdentityCurve, IdentityOperator>(source, destination, normalized);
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
        if (representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized)
        {
            if (compand)
            {
                this.Pack<UnassociatedAlphaOperator, SRgbCompanding.SdrCurve>(source, destination, representation);
            }
            else
            {
                this.Pack<UnassociatedAlphaOperator, CompandingUtilities.IdentityCurve>(source, destination, representation);
            }
        }
        else if (compand)
        {
            this.Pack<IdentityOperator, SRgbCompanding.SdrCurve>(source, destination, representation);
        }
        else
        {
            this.Pack<IdentityOperator, CompandingUtilities.IdentityCurve>(source, destination, representation);
        }
    }

    /// <summary>
    /// Reads the signed components of one pixel in storage order.
    /// </summary>
    /// <typeparam name="TCurve">The transfer curve for straight RGB.</typeparam>
    /// <typeparam name="TAlpha">The output alpha operation.</typeparam>
    /// <param name="source">The stored pixel.</param>
    /// <param name="normalized">Whether to return normalized components.</param>
    /// <returns>The converted vector.</returns>
    private protected abstract Vector4 Unpack<TCurve, TAlpha>(TPixel source, bool normalized)
        where TCurve : struct, CompandingUtilities.ICompandingCurve
        where TAlpha : struct, IRgbaOperator;

    /// <summary>
    /// Packs one signed pixel. Convert native units only when the curve or alpha operation needs normalized input.
    /// </summary>
    /// <typeparam name="TAlpha">The operation that supplies straight RGB.</typeparam>
    /// <typeparam name="TCurve">The transfer curve for straight RGB.</typeparam>
    /// <param name="source">The input components.</param>
    /// <param name="representation">The units and alpha representation of the input.</param>
    /// <returns>The stored pixel.</returns>
    private protected abstract TPixel Pack<TAlpha, TCurve>(Vector4 source, PixelVectorRepresentation representation)
        where TAlpha : struct, IRgbaOperator
        where TCurve : struct, CompandingUtilities.ICompandingCurve;

    /// <summary>
    /// Reads signed components and applies the transfer curve and alpha in one pass.
    /// </summary>
    /// <remarks>
    /// Both operations use normalized components. Restore native units after the conversion if requested.
    /// </remarks>
    /// <typeparam name="TCurve">The transfer curve for straight RGB.</typeparam>
    /// <typeparam name="TAlpha">The output alpha operation.</typeparam>
    /// <param name="source">The stored pixels.</param>
    /// <param name="destination">The destination vectors.</param>
    /// <param name="normalized">Whether to produce normalized vectors.</param>
    private protected abstract void Unpack<TCurve, TAlpha>(ReadOnlySpan<TPixel> source, Span<Vector4> destination, bool normalized)
        where TCurve : struct, CompandingUtilities.ICompandingCurve
        where TAlpha : struct, IRgbaOperator;

    /// <summary>
    /// Recovers straight RGB, applies the transfer curve and packs signed components in one pass.
    /// </summary>
    /// <remarks>
    /// Convert native input to normalized components before a curve or alpha change.
    /// </remarks>
    /// <typeparam name="TAlpha">The operation that supplies straight RGB.</typeparam>
    /// <typeparam name="TCurve">The transfer curve for straight RGB.</typeparam>
    /// <param name="source">The source vectors.</param>
    /// <param name="destination">The destination pixels.</param>
    /// <param name="representation">The units and alpha representation of the input.</param>
    private protected abstract void Pack<TAlpha, TCurve>(
        ReadOnlySpan<Vector4> source,
        Span<TPixel> destination,
        PixelVectorRepresentation representation)
        where TAlpha : struct, IRgbaOperator
        where TCurve : struct, CompandingUtilities.ICompandingCurve;
}
