// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats.Operations.FloatingPoint;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Stores four half-precision values. The first three values contain RGB multiplied by alpha.
/// </summary>
/// <remarks>
/// If companding is off and the alpha representation stays the same, native vector conversions preserve the stored IEEE values.
/// Normalized vector conversions limit RGB to [-65504, 65504] and alpha to [0, 1].
/// The packed representation is binary-compatible with <c>DXGI_FORMAT_R16G16B16A16_FLOAT</c>.
/// </remarks>
public struct HalfVector4P : IPixel<HalfVector4P>, IPackedPixel<ulong>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="HalfVector4P"/> struct from its packed representation.
    /// </summary>
    /// <remarks>
    /// Half-precision X, Y, Z, and alpha bit patterns occupy consecutive 16-bit fields, from least to most significant.
    /// This constructor copies the stored bits without numeric conversion, rounding, or clamping.
    /// RGB codes are already associated with alpha. This constructor applies no alpha conversion.
    /// </remarks>
    /// <param name="packed">The packed component bits.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public HalfVector4P(ulong packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc />
    public ulong PackedValue { get; set; }

    /// <summary>
    /// Compares two <see cref="HalfVector4P"/> values for equality.
    /// </summary>
    /// <param name="left">The left value.</param>
    /// <param name="right">The right value.</param>
    /// <returns><see langword="true"/> when the values are equal.</returns>
    public static bool operator ==(HalfVector4P left, HalfVector4P right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="HalfVector4P"/> values for inequality.
    /// </summary>
    /// <param name="left">The left value.</param>
    /// <param name="right">The right value.</param>
    /// <returns><see langword="true"/> when the values are not equal.</returns>
    public static bool operator !=(HalfVector4P left, HalfVector4P right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<HalfVector4P>(
            PixelComponentInfo.Create<HalfVector4P>(
                (PixelColorType.Red, 16),
                (PixelColorType.Green, 16),
                (PixelColorType.Blue, 16),
                (PixelColorType.Alpha, 16)),
            PixelColorType.RGB | PixelColorType.Alpha,
            PixelColorRange.Extended,
            PixelAlphaRepresentation.Associated);

    /// <inheritdoc />
    public static PixelOperations<HalfVector4P> CreatePixelOperations() => new AssociatedHalfPixelOperations<HalfVector4P>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is HalfVector4P other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(HalfVector4P other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();

    /// <inheritdoc />
    public override readonly string ToString()
    {
        Vector4 vector = PixelOperations<HalfVector4P>.Instance.ToVector4WithoutCompanding(
            Configuration.Default,
            this,
            PixelVectorRepresentation.Native);

        return FormattableString.Invariant($"HalfVector4P({vector.X:#0.##}, {vector.Y:#0.##}, {vector.Z:#0.##}, {vector.W:#0.##})");
    }
}
