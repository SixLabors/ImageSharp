// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.ColorProfiles.Companding;
using SixLabors.ImageSharp.PixelFormats.Operations.Shuffle;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.FloatingPoint;

/// <summary>
/// Shares the color and alpha rules for floating-point formats. Each family reads and writes its own components.
/// </summary>
/// <typeparam name="TPixel">The floating-point pixel format.</typeparam>
/// <typeparam name="TComponent">The floating-point component in the pixel.</typeparam>
public abstract class FloatingPointPixelOperations<TPixel, TComponent> : PixelOperations<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
    where TComponent : unmanaged, IFloatingPointIeee754<TComponent>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FloatingPointPixelOperations{TPixel, TComponent}"/> class.
    /// </summary>
    /// <exception cref="InvalidOperationException">The pixel size does not match the stored components.</exception>
    private protected FloatingPointPixelOperations()
    {
        if (Unsafe.SizeOf<TPixel>() != WriteOrder<TPixel>.ComponentCount * Unsafe.SizeOf<TComponent>())
        {
            throw new InvalidOperationException("The pixel size must match the stored components.");
        }
    }

    /// <inheritdoc/>
    internal sealed override ComponentEncoding Encoding => ComponentEncoding.FloatingPoint;

    /// <inheritdoc/>
    protected internal override Vector4 ToVector4Core(Configuration configuration, TPixel source, PixelVectorRepresentation representation, bool compand)
    {
        // Pixels without alpha already supply opaque alpha. Keep their native RGB values.
        bool associated = PixelInfo.AlphaRepresentation != PixelAlphaRepresentation.None &&
            representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized;

        bool normalized = representation is PixelVectorRepresentation.UnassociatedNormalized or PixelVectorRepresentation.AssociatedNormalized;
        return ReadFloatingPoint(this.Unpack(source), normalized, associated, compand);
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
        bool associated = PixelInfo.AlphaRepresentation != PixelAlphaRepresentation.None &&
            representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized;

        bool normalized = representation is PixelVectorRepresentation.UnassociatedNormalized or PixelVectorRepresentation.AssociatedNormalized;

        // For associated output, limit RGB to [-65504, 65504] and alpha to [0, 1] before multiplication.
        // For native straight output without a curve, preserve the stored values.
        if (associated)
        {
            if (compand)
            {
                this.Unpack<ReadOperator<ClampOperator, SRgbCompanding.PowerCurve<SRgbCompanding.Coefficients>, AssociatedAlphaOperator>>(source, destination);
            }
            else
            {
                this.Unpack<ReadOperator<ClampOperator, CompandingUtilities.IdentityCurve, AssociatedAlphaOperator>>(source, destination);
            }
        }
        else if (normalized && compand)
        {
            this.Unpack<ReadOperator<ClampOperator, SRgbCompanding.PowerCurve<SRgbCompanding.Coefficients>, IdentityOperator>>(source, destination);
        }
        else if (compand)
        {
            this.Unpack<ReadOperator<IdentityOperator, SRgbCompanding.PowerCurve<SRgbCompanding.Coefficients>, IdentityOperator>>(source, destination);
        }
        else if (normalized)
        {
            this.Unpack<ClampOperator>(source, destination);
        }
        else
        {
            this.Unpack<IdentityOperator>(source, destination);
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
                this.Pack<WriteOperator<UnassociatedAlphaOperator, SRgbCompanding.PowerCurve<SRgbCompanding.Coefficients>, IdentityOperator>>(
                    source,
                    destination);
            }
            else
            {
                this.Pack<UnassociatedAlphaOperator>(source, destination);
            }
        }
        else if (representation == PixelVectorRepresentation.UnassociatedNormalized)
        {
            if (compand)
            {
                this.Pack<WriteOperator<IdentityOperator, SRgbCompanding.PowerCurve<SRgbCompanding.Coefficients>, ClampOperator>>(source, destination);
            }
            else
            {
                this.Pack<ClampOperator>(source, destination);
            }
        }
        else if (compand)
        {
            this.Pack<WriteOperator<IdentityOperator, SRgbCompanding.PowerCurve<SRgbCompanding.Coefficients>, IdentityOperator>>(source, destination);
        }
        else
        {
            this.Pack<IdentityOperator>(source, destination);
        }
    }

    /// <summary>
    /// Loads a row and applies the selected operation to each RGBA group.
    /// </summary>
    /// <typeparam name="TOperator">The operation on the stored values.</typeparam>
    /// <param name="source">The stored pixels.</param>
    /// <param name="destination">One vector per pixel.</param>
    private protected abstract void Unpack<TOperator>(ReadOnlySpan<TPixel> source, Span<Vector4> destination)
        where TOperator : struct, IRgbaOperator;

    /// <summary>
    /// Applies the selected operation before rounding each stored component.
    /// </summary>
    /// <typeparam name="TOperator">The operation on the input vectors.</typeparam>
    /// <param name="source">The input vectors.</param>
    /// <param name="destination">One pixel per vector.</param>
    private protected abstract void Pack<TOperator>(ReadOnlySpan<Vector4> source, Span<TPixel> destination)
        where TOperator : struct, IRgbaOperator;

    /// <summary>
    /// Selects the row operation for associated input. Read stored values directly when the representation matches.
    /// </summary>
    /// <param name="source">The stored pixels.</param>
    /// <param name="destination">One vector per pixel.</param>
    /// <param name="representation">The requested representation.</param>
    /// <param name="compand">Whether to expand straight RGB.</param>
    private protected void ReadAssociated(
        ReadOnlySpan<TPixel> source,
        Span<Vector4> destination,
        PixelVectorRepresentation representation,
        bool compand)
    {
        if (representation is PixelVectorRepresentation.Unassociated or PixelVectorRepresentation.UnassociatedNormalized)
        {
            if (compand)
            {
                this.Unpack<ReadOperator<UnassociatedAlphaOperator, SRgbCompanding.PowerCurve<SRgbCompanding.Coefficients>, IdentityOperator>>(
                    source,
                    destination);
            }
            else
            {
                this.Unpack<UnassociatedAlphaOperator>(source, destination);
            }
        }
        else if (compand)
        {
            this.Unpack<ReadOperator<UnassociatedAlphaOperator, SRgbCompanding.PowerCurve<SRgbCompanding.Coefficients>, AssociatedAlphaOperator>>(
                source,
                destination);
        }
        else if (representation == PixelVectorRepresentation.AssociatedNormalized)
        {
            this.Unpack<ClampOperator>(source, destination);
        }
        else
        {
            this.Unpack<IdentityOperator>(source, destination);
        }
    }

    /// <summary>
    /// Selects the row operation for associated output. Compress straight RGB before multiplying by the stored alpha.
    /// </summary>
    /// <typeparam name="TAssociate">The operation that uses the stored alpha to multiply RGB.</typeparam>
    /// <param name="source">The input vectors.</param>
    /// <param name="destination">One pixel per vector.</param>
    /// <param name="representation">The input representation.</param>
    /// <param name="compand">Whether to compress straight RGB.</param>
    private protected void WriteAssociated<TAssociate>(
        ReadOnlySpan<Vector4> source,
        Span<TPixel> destination,
        PixelVectorRepresentation representation,
        bool compand)
        where TAssociate : struct, IRgbaOperator
    {
        if (representation is PixelVectorRepresentation.Unassociated or PixelVectorRepresentation.UnassociatedNormalized)
        {
            if (compand)
            {
                this.Pack<WriteOperator<IdentityOperator, SRgbCompanding.PowerCurve<SRgbCompanding.Coefficients>, TAssociate>>(source, destination);
            }
            else
            {
                this.Pack<TAssociate>(source, destination);
            }
        }
        else if (compand)
        {
            this.Pack<WriteOperator<UnassociatedAlphaOperator, SRgbCompanding.PowerCurve<SRgbCompanding.Coefficients>, TAssociate>>(source, destination);
        }
        else if (representation == PixelVectorRepresentation.AssociatedNormalized)
        {
            this.Pack<ClampOperator>(source, destination);
        }
        else
        {
            this.Pack<IdentityOperator>(source, destination);
        }
    }
}
