// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Signed;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Packed pixel type containing four 16-bit signed integer values.
/// </summary>
/// <remarks>
/// A native vector contains stored components in <c>[-32768, 32767]</c>.
/// Normalized vector conversions map the full
/// stored range to <c>[0, 1]</c>. The packed storage layout matches <c>DXGI_FORMAT_R16G16B16A16_SINT</c>.
/// </remarks>
public struct Short4 : IPixel<Short4>, IPackedPixel<ulong>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Short4"/> struct from its packed representation.
    /// </summary>
    /// <remarks>
    /// Two's-complement X, Y, Z, and W codes occupy consecutive 16-bit fields, from least to most significant.
    /// This constructor copies the stored bits without numeric conversion, rounding, or clamping.
    /// </remarks>
    /// <param name="packed">The packed component bits.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Short4(ulong packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc/>
    public ulong PackedValue { get; set; }

    /// <summary>
    /// Compares two <see cref="Short4"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Short4"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Short4"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(Short4 left, Short4 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="Short4"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Short4"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Short4"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(Short4 left, Short4 right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<Short4>(
            PixelComponentInfo.Create<Short4>(
                (PixelColorType.Red, 16),
                (PixelColorType.Green, 16),
                (PixelColorType.Blue, 16),
                (PixelColorType.Alpha, 16)),
            PixelColorType.RGB | PixelColorType.Alpha,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.Unassociated);

    /// <inheritdoc />
    public static PixelOperations<Short4> CreatePixelOperations() => new Int16PixelOperations<Short4>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is Short4 other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(Short4 other) => this.PackedValue.Equals(other.PackedValue);

    /// <summary>
    /// Gets the hash code for the current instance.
    /// </summary>
    /// <returns>Hash code for the instance.</returns>
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();

    /// <inheritdoc />
    public override readonly string ToString()
    {
        Vector4 vector = PixelOperations<Short4>.Instance.ToVector4WithoutCompanding(
            Configuration.Default,
            this,
            PixelVectorRepresentation.Native);

        return FormattableString.Invariant($"Short4({vector.X:#0.##}, {vector.Y:#0.##}, {vector.Z:#0.##}, {vector.W:#0.##})");
    }
}
