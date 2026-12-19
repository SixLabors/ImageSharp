// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;
using FloatAlphaOperator = SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations.WriteOperator<
    SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations.ClampOperator,
    SixLabors.ImageSharp.ColorProfiles.Companding.CompandingUtilities.IdentityCurve,
    SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations.AssociatedAlphaOperator>;

namespace SixLabors.ImageSharp.PixelFormats.Operations.FloatingPoint;

/// <summary>
/// Converts single-precision pixels with alpha and up to three associated color components.
/// </summary>
/// <remarks>
/// Declare the components in storage order in <see cref="PixelComponentInfo"/>. Specify <see cref="PixelAlphaRepresentation.Associated"/>.
/// A native associated read without a transfer curve preserves the stored colors even at zero alpha.
/// </remarks>
/// <typeparam name="TPixel">The associated pixel format.</typeparam>
public class AssociatedFloatPixelOperations<TPixel> : FloatPixelOperations<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <inheritdoc/>
    protected override Vector4 Unpack(TPixel source) => Apply<UnassociatedAlphaOperator>(base.Unpack(source));

    /// <inheritdoc/>
    protected override TPixel Pack(Vector4 source) => base.Pack(Apply<FloatAlphaOperator>(source));

    /// <inheritdoc/>
    protected internal override Vector4 ToVector4Core(Configuration configuration, TPixel source, PixelVectorRepresentation representation, bool compand)
        => ReadAssociatedFloatingPoint(base.Unpack(source), representation, compand);

    /// <inheritdoc/>
    protected internal override TPixel FromVector4Core(Configuration configuration, Vector4 source, PixelVectorRepresentation representation, bool compand)
        => base.Pack(WriteAssociatedFloatingPoint<FloatAlphaOperator>(source, representation, compand));

    /// <inheritdoc/>
    protected internal override void ToVector4Core(
        Configuration configuration,
        ReadOnlySpan<TPixel> source,
        Span<Vector4> destination,
        PixelVectorRepresentation representation,
        bool compand)
        => this.ReadAssociated(source, destination, representation, compand);

    /// <inheritdoc/>
    protected internal override void FromVector4Core(
        Configuration configuration,
        ReadOnlySpan<Vector4> source,
        Span<TPixel> destination,
        PixelVectorRepresentation representation,
        bool compand)
        => this.WriteAssociated<FloatAlphaOperator>(source, destination, representation, compand);
}
