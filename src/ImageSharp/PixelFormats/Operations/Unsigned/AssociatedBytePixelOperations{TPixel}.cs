// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

namespace SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

/// <summary>
/// Converts associated byte components in storage order. A direct associated read preserves the stored colors even at zero alpha.
/// </summary>
/// <remarks>
/// Declare each component in storage order in <see cref="PixelComponentInfo"/>. Store the components consecutively without padding.
/// Specify <see cref="PixelAlphaRepresentation.Associated"/>. Each stored color includes the effect of alpha.
/// </remarks>
/// <typeparam name="TPixel">The associated pixel format.</typeparam>
public class AssociatedBytePixelOperations<TPixel> : BytePixelOperations<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <inheritdoc/>
    protected override Vector4 Unpack(TPixel source)
        => SimdUtils.UnpackUnsigned<byte, ReadAssociatedUnormOperator<byte>>(ReadBytes(source));

    /// <inheritdoc/>
    protected override TPixel Pack(Vector4 source)
        => WritePacked(SimdUtils.PackByteMagnitudes(Apply<WriteAssociatedUnormOperator<byte>>(source)));

    /// <inheritdoc/>
    protected internal override Vector4 ToVector4Core(Configuration configuration, TPixel source, PixelVectorRepresentation representation, bool compand)
        => !compand && representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized
            ? base.Unpack(source)
            : base.ToVector4Core(configuration, source, representation, compand);

    /// <inheritdoc/>
    protected internal override TPixel FromVector4Core(Configuration configuration, Vector4 source, PixelVectorRepresentation representation, bool compand)
        => !compand && representation is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized
            ? WritePacked(SimdUtils.PackByteMagnitudes(Apply<RescaleAssociatedUnormOperator<byte>>(source)))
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
            this.Unpack<NormalizeOperator<byte>>(source, destination);
            return;
        }

        this.ReadRow<ReadAssociatedUnormOperator<byte>>(source, destination, representation, compand);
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
            this.Pack<RescaleAssociatedUnormOperator<byte>>(source, destination);
            return;
        }

        this.WriteRow<WriteAssociatedUnormOperator<byte>>(source, destination, representation, compand);
    }
}
