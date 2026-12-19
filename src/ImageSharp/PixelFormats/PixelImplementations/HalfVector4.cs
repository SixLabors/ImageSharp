// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats.Operations.FloatingPoint;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Packed pixel type containing four IEEE 754 half-precision floating-point values.
/// </summary>
/// <remarks>
/// If companding is off and the alpha representation stays the same, native vector conversions preserve the stored IEEE values.
/// Normalized vector conversions limit RGB to [-65504, 65504] and alpha to [0, 1].
/// The packed representation is binary-compatible with <c>DXGI_FORMAT_R16G16B16A16_FLOAT</c>.
/// </remarks>
public struct HalfVector4 : IPixel<HalfVector4>, IPackedPixel<ulong>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="HalfVector4"/> struct from its packed representation.
    /// </summary>
    /// <remarks>
    /// Half-precision X, Y, Z, and W bit patterns occupy consecutive 16-bit fields, from least to most significant.
    /// This constructor copies the stored bits without numeric conversion, rounding, or clamping.
    /// </remarks>
    /// <param name="packed">The packed component bits.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public HalfVector4(ulong packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc/>
    public ulong PackedValue { get; set; }

    /// <summary>
    /// Compares two <see cref="HalfVector4"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="HalfVector4"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="HalfVector4"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(HalfVector4 left, HalfVector4 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="HalfVector4"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="HalfVector4"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="HalfVector4"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(HalfVector4 left, HalfVector4 right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<HalfVector4>(
            PixelComponentInfo.Create<HalfVector4>(
                (PixelColorType.Red, 16),
                (PixelColorType.Green, 16),
                (PixelColorType.Blue, 16),
                (PixelColorType.Alpha, 16)),
            PixelColorType.RGB | PixelColorType.Alpha,
            PixelColorRange.Extended,
            PixelAlphaRepresentation.Unassociated);

    /// <inheritdoc />
    public static PixelOperations<HalfVector4> CreatePixelOperations() => new HalfPixelOperations<HalfVector4>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is HalfVector4 other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(HalfVector4 other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly string ToString()
    {
        Vector4 vector = PixelOperations<HalfVector4>.Instance.ToVector4WithoutCompanding(
            Configuration.Default,
            this,
            PixelVectorRepresentation.Native);

        return FormattableString.Invariant($"HalfVector4({vector.X:#0.##}, {vector.Y:#0.##}, {vector.Z:#0.##}, {vector.W:#0.##})");
    }

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();
}
