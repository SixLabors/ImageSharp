// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Signed;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Packed pixel type containing four associated 8-bit signed normalized values ranging from -1 to 1.
/// </summary>
/// <remarks>
/// A native vector contains associated components in the native signed-normalized range <c>[-1, 1]</c>.
/// Normalized vector conversions return associated components in <c>[0, 1]</c>.
/// The packed two's-complement codes <c>-128</c> and <c>-127</c> both represent <c>-1</c>,
/// matching <c>DXGI_FORMAT_R8G8B8A8_SNORM</c>.
/// </remarks>
public struct NormalizedByte4P : IPixel<NormalizedByte4P>, IPackedPixel<uint>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="NormalizedByte4P"/> struct from its packed representation.
    /// </summary>
    /// <remarks>
    /// Two's-complement X, Y, Z, and alpha codes occupy consecutive eight-bit fields, from least to most significant.
    /// This constructor copies the stored bits without numeric conversion, rounding, or clamping.
    /// RGB codes are already associated with alpha. This constructor applies no alpha conversion.
    /// </remarks>
    /// <param name="packed">The packed component bits.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public NormalizedByte4P(uint packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc />
    public uint PackedValue { get; set; }

    /// <summary>
    /// Compares two <see cref="NormalizedByte4P"/> values for equality.
    /// </summary>
    /// <param name="left">The left value.</param>
    /// <param name="right">The right value.</param>
    /// <returns><see langword="true"/> when the values are equal.</returns>
    public static bool operator ==(NormalizedByte4P left, NormalizedByte4P right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="NormalizedByte4P"/> values for inequality.
    /// </summary>
    /// <param name="left">The left value.</param>
    /// <param name="right">The right value.</param>
    /// <returns><see langword="true"/> when the values are not equal.</returns>
    public static bool operator !=(NormalizedByte4P left, NormalizedByte4P right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<NormalizedByte4P>(
            PixelComponentInfo.Create<NormalizedByte4P>(
                (PixelColorType.Red, 8),
                (PixelColorType.Green, 8),
                (PixelColorType.Blue, 8),
                (PixelColorType.Alpha, 8)),
            PixelColorType.RGB | PixelColorType.Alpha,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.Associated);

    /// <inheritdoc />
    public static PixelOperations<NormalizedByte4P> CreatePixelOperations() => new AssociatedNormalizedSBytePixelOperations<NormalizedByte4P>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is NormalizedByte4P other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(NormalizedByte4P other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();

    /// <inheritdoc />
    public override readonly string ToString()
    {
        Vector4 vector = PixelOperations<NormalizedByte4P>.Instance.ToVector4WithoutCompanding(
            Configuration.Default,
            this,
            PixelVectorRepresentation.Native);

        return FormattableString.Invariant($"NormalizedByte4P({vector.X:#0.##}, {vector.Y:#0.##}, {vector.Z:#0.##}, {vector.W:#0.##})");
    }
}
