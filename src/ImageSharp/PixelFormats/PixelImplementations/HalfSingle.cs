// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats.Operations.FloatingPoint;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Packed pixel type containing a single IEEE 754 half-precision floating-point value.
/// </summary>
/// <remarks>
/// If companding is off and the alpha representation stays the same, native vector conversions preserve the stored IEEE values.
/// Normalized vector conversions limit the stored color components to [-65504, 65504].
/// The packed representation is binary-compatible with
/// <c>DXGI_FORMAT_R16_FLOAT</c>.
/// </remarks>
public struct HalfSingle : IPixel<HalfSingle>, IPackedPixel<ushort>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="HalfSingle"/> struct from its packed representation.
    /// </summary>
    /// <remarks>
    /// The half-precision component bit pattern occupies bits 0-15.
    /// This constructor copies the stored bits without numeric conversion, rounding, or clamping.
    /// </remarks>
    /// <param name="packed">The packed component bits.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public HalfSingle(ushort packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc/>
    public ushort PackedValue { get; set; }

    /// <summary>
    /// Compares two <see cref="HalfSingle"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="HalfSingle"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="HalfSingle"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(HalfSingle left, HalfSingle right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="HalfSingle"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="HalfSingle"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="HalfSingle"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(HalfSingle left, HalfSingle right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<HalfSingle>(
            PixelComponentInfo.Create<HalfSingle>((PixelColorType.Red, 16)),
            PixelColorType.Red,
            PixelColorRange.Extended,
            PixelAlphaRepresentation.None);

    /// <inheritdoc />
    public static PixelOperations<HalfSingle> CreatePixelOperations() => new HalfPixelOperations<HalfSingle>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is HalfSingle other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(HalfSingle other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly string ToString()
        => FormattableString.Invariant($"HalfSingle({HalfTypeHelper.Unpack(this.PackedValue):#0.##})");

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();
}
