// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats.Operations.FloatingPoint;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Packed pixel type containing two IEEE 754 half-precision floating-point values.
/// </summary>
/// <remarks>
/// If companding is off and the alpha representation stays the same, native vector conversions preserve the stored IEEE values.
/// Normalized vector conversions limit the stored color components to [-65504, 65504].
/// The packed representation is
/// binary-compatible with <c>DXGI_FORMAT_R16G16_FLOAT</c>.
/// </remarks>
public struct HalfVector2 : IPixel<HalfVector2>, IPackedPixel<uint>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="HalfVector2"/> struct from its packed representation.
    /// </summary>
    /// <remarks>
    /// Half-precision X and Y bit patterns occupy bits 0-15 and 16-31, respectively.
    /// This constructor copies the stored bits without numeric conversion, rounding, or clamping.
    /// </remarks>
    /// <param name="packed">The packed component bits.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public HalfVector2(uint packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc/>
    public uint PackedValue { get; set; }

    /// <summary>
    /// Compares two <see cref="HalfVector2"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="HalfVector2"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="HalfVector2"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(HalfVector2 left, HalfVector2 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="HalfVector2"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="HalfVector2"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="HalfVector2"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(HalfVector2 left, HalfVector2 right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<HalfVector2>(
            PixelComponentInfo.Create<HalfVector2>((PixelColorType.Red, 16), (PixelColorType.Green, 16)),
            PixelColorType.Red | PixelColorType.Green,
            PixelColorRange.Extended,
            PixelAlphaRepresentation.None);

    /// <inheritdoc />
    public static PixelOperations<HalfVector2> CreatePixelOperations() => new HalfPixelOperations<HalfVector2>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is HalfVector2 other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(HalfVector2 other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly string ToString()
    {
        Vector4 vector = PixelOperations<HalfVector2>.Instance.ToVector4WithoutCompanding(
            Configuration.Default,
            this,
            PixelVectorRepresentation.Native);

        return FormattableString.Invariant($"HalfVector2({vector.X:#0.##}, {vector.Y:#0.##})");
    }

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();
}
