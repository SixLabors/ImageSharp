// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

/// <summary>
/// Converts associated 16-bit components in storage order. A direct associated read preserves the stored colors even at zero alpha.
/// </summary>
/// <remarks>
/// Declare each component in storage order in <see cref="PixelComponentInfo"/>. Store the components consecutively without padding.
/// Specify <see cref="PixelAlphaRepresentation.Associated"/>. Each stored color includes the effect of alpha.
/// </remarks>
/// <typeparam name="TPixel">The associated pixel format.</typeparam>
public class AssociatedUInt16PixelOperations<TPixel> : UInt16PixelOperations<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <inheritdoc/>
    protected override Vector4 Unpack(TPixel source)
        => SimdUtils.UnpackUnsigned<ushort, ReadAssociatedUnormOperator<ushort>>(ReadStoredWords(source));

    /// <inheritdoc/>
    protected override TPixel Pack(Vector4 source)
        => PackUnsignedWords<TPixel>(Apply<WriteAssociatedUnormOperator<ushort>>(source));

    /// <inheritdoc/>
    protected internal override Vector4 ToVector4Core(Configuration configuration, TPixel source, PixelVectorRepresentation representation, bool compand)
        => !compand && representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized
            ? base.Unpack(source)
            : base.ToVector4Core(configuration, source, representation, compand);

    /// <inheritdoc/>
    protected internal override TPixel FromVector4Core(Configuration configuration, Vector4 source, PixelVectorRepresentation representation, bool compand)
        => !compand && representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized
            ? PackUnsignedWords<TPixel>(Apply<RescaleAssociatedUnormOperator<ushort>>(source))
            : base.FromVector4Core(configuration, source, representation, compand);

    /// <inheritdoc />
    protected internal override void ToVector4Core(
        Configuration configuration,
        ReadOnlySpan<TPixel> source,
        Span<Vector4> destination,
        PixelVectorRepresentation representation,
        bool compand)
    {
        // An associated read needs straight RGB only when the curve changes.
        if (!compand && representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized)
        {
            this.Unpack<NormalizeOperator<ushort>>(source, destination);
            return;
        }

        this.ReadRow<ReadAssociatedUnormOperator<ushort>>(source, destination, representation, compand);
    }

    /// <inheritdoc />
    protected internal override void FromVector4Core(
        Configuration configuration,
        ReadOnlySpan<Vector4> source,
        Span<TPixel> destination,
        PixelVectorRepresentation representation,
        bool compand)
    {
        if (!compand && representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized)
        {
            this.Pack<RescaleAssociatedUnormOperator<ushort>>(source, destination);
            return;
        }

        this.WriteRow<WriteAssociatedUnormOperator<ushort>>(source, destination, representation, compand);
    }
}
