// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.ColorProfiles.Companding;
using SixLabors.ImageSharp.PixelFormats.Operations.Converters;
using SixLabors.ImageSharp.PixelFormats.Operations.Shuffle;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

/// <summary>
/// Converts unsigned components between stored codes and normalized vectors.
/// </summary>
/// <typeparam name="TPixel">The stored pixel format.</typeparam>
/// <typeparam name="TComponent">The unsigned component in the pixel.</typeparam>
public abstract class UnsignedPixelOperations<TPixel, TComponent> : UnsignedPixelOperations<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
    where TComponent : unmanaged, IUnsignedNumber<TComponent>, IMinMaxValue<TComponent>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="UnsignedPixelOperations{TPixel, TComponent}"/> class.
    /// </summary>
    /// <exception cref="InvalidOperationException">The pixel size or alpha representation conflicts with the stored components.</exception>
    private protected UnsignedPixelOperations()
    {
        if (Unsafe.SizeOf<TPixel>() != WriteOrder<TPixel>.ComponentCount * Unsafe.SizeOf<TComponent>())
        {
            throw new InvalidOperationException("The pixel size must match the stored components.");
        }

        // A pixel without alpha needs an opaque fourth slot. If the pixel stores alpha, an unused slot represents a missing color.
        // An opaque value in that slot changes the color from zero to its maximum.
        bool storesAlpha = ReadOrder<TPixel>.AlphaIndex < Channels;
        if (storesAlpha != (PixelInfo.AlphaRepresentation != PixelAlphaRepresentation.None))
        {
            throw new InvalidOperationException("The alpha representation must match the stored components.");
        }
    }

    /// <inheritdoc/>
    internal sealed override uint RgbDenominator => uint.CreateTruncating(TComponent.MaxValue);

    /// <summary>
    /// Packs four byte or four 16-bit components before the format applies its write shuffle.
    /// </summary>
    /// <param name="source">The expanded RGBA codes.</param>
    /// <param name="associated">Whether the source colors include alpha.</param>
    /// <param name="rgbDenominator">The common denominator of the source RGB codes.</param>
    /// <returns>The packed bytes or words in RGBA order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private protected ulong PackCodes(InlineArray4<uint> source, bool associated, uint rgbDenominator)
    {
        // Packed RGB and alpha can have different widths. Scale all four codes in that case.
        // Only associated pixels of the same precision can reuse the low bits at zero alpha.
        if (!associated || this.RequiresAlphaConversion(associated, rgbDenominator))
        {
            source = PixelConverter.ScalePixel(source, associated, IsAssociated, this.RgbDenominator);
        }

        return PixelConverter.PackUnorm<TComponent>(source);
    }

    /// <inheritdoc />
    protected internal override void ToVector4Core(
        Configuration configuration,
        ReadOnlySpan<TPixel> source,
        Span<Vector4> destination,
        PixelVectorRepresentation representation,
        bool compand)
        => this.ReadRow<NormalizeOperator<TComponent>>(source, destination, representation, compand);

    /// <inheritdoc />
    protected internal override void FromVector4Core(
        Configuration configuration,
        ReadOnlySpan<Vector4> source,
        Span<TPixel> destination,
        PixelVectorRepresentation representation,
        bool compand)
        => this.WriteRow<WriteUnassociatedUnormOperator<TComponent>>(source, destination, representation, compand);

    /// <summary>
    /// Selects the curve and the requested alpha representation before the first load.
    /// </summary>
    /// <typeparam name="TInput">The conversion from component codes to straight RGB.</typeparam>
    /// <param name="source">The stored pixels.</param>
    /// <param name="destination">The working vectors.</param>
    /// <param name="representation">The requested representation.</param>
    /// <param name="compand">Whether to expand RGB.</param>
    private protected void ReadRow<TInput>(ReadOnlySpan<TPixel> source, Span<Vector4> destination, PixelVectorRepresentation representation, bool compand)
        where TInput : struct, IRgbaOperator
    {
        // Opaque pixels have the same colors in both representations.
        bool associate = PixelInfo.AlphaRepresentation != PixelAlphaRepresentation.None &&
            (representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized);

        if (compand && associate)
        {
            this.Unpack<ReadOperator<TInput, SRgbCompanding.SdrCurve, AssociatedAlphaOperator>>(source, destination);
        }
        else if (compand)
        {
            this.Unpack<ReadOperator<TInput, SRgbCompanding.SdrCurve, IdentityOperator>>(source, destination);
        }
        else if (associate)
        {
            this.Unpack<ReadOperator<TInput, CompandingUtilities.IdentityCurve, AssociatedAlphaOperator>>(source, destination);
        }
        else
        {
            this.Unpack<TInput>(source, destination);
        }
    }

    /// <summary>
    /// Selects the conversion to straight RGB before the final storage operation.
    /// </summary>
    /// <typeparam name="TOutput">The operation on straight RGB before packing.</typeparam>
    /// <param name="source">The working vectors.</param>
    /// <param name="destination">The stored pixels.</param>
    /// <param name="representation">The input representation.</param>
    /// <param name="compand">Whether to compress RGB.</param>
    private protected void WriteRow<TOutput>(ReadOnlySpan<Vector4> source, Span<TPixel> destination, PixelVectorRepresentation representation, bool compand)
        where TOutput : struct, IRgbaOperator
    {
        bool associated = representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized;
        if (associated && compand)
        {
            this.Pack<WriteOperator<UnassociatedAlphaOperator, SRgbCompanding.SdrCurve, TOutput>>(source, destination);
        }
        else if (associated)
        {
            this.Pack<WriteOperator<UnassociatedAlphaOperator, CompandingUtilities.IdentityCurve, TOutput>>(source, destination);
        }
        else if (compand)
        {
            this.Pack<WriteOperator<IdentityOperator, SRgbCompanding.SdrCurve, TOutput>>(source, destination);
        }
        else
        {
            this.Pack<TOutput>(source, destination);
        }
    }

    /// <summary>
    /// Loads complete pixels and applies the operation to the widened codes.
    /// </summary>
    /// <typeparam name="TOperator">The conversion from RGBA codes to working vectors.</typeparam>
    /// <param name="source">The stored pixels.</param>
    /// <param name="destination">The working vectors.</param>
    private protected abstract void Unpack<TOperator>(ReadOnlySpan<TPixel> source, Span<Vector4> destination)
        where TOperator : struct, IRgbaOperator;

    /// <summary>
    /// Applies the operation before storing complete pixels in component order.
    /// </summary>
    /// <typeparam name="TOperator">The conversion to the destination units.</typeparam>
    /// <param name="source">The working vectors.</param>
    /// <param name="destination">The destination pixels.</param>
    private protected abstract void Pack<TOperator>(ReadOnlySpan<Vector4> source, Span<TPixel> destination)
        where TOperator : struct, IRgbaOperator;
}
