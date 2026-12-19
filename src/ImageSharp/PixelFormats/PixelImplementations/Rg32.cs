// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Packed pixel type containing two 16-bit unsigned normalized values.
/// </summary>
/// <remarks>
/// Native and normalized vector conversions return x and y in <c>[0, 1]</c>, z
/// as <c>0</c>, and implicit alpha as <c>1</c>. The packed storage layout matches <c>DXGI_FORMAT_R16G16_UNORM</c>.
/// </remarks>
public struct Rg32 : IPixel<Rg32>, IPackedPixel<uint>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Rg32"/> struct from its packed representation.
    /// </summary>
    /// <remarks>
    /// Unsigned red and green codes occupy bits 0-15 and 16-31, respectively.
    /// This constructor copies the stored bits without numeric conversion, rounding, or clamping.
    /// </remarks>
    /// <param name="packed">The packed component bits.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Rg32(uint packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc/>
    public uint PackedValue { get; set; }

    /// <summary>
    /// Compares two <see cref="Rg32"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Rg32"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Rg32"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(Rg32 left, Rg32 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="Rg32"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Rg32"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Rg32"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(Rg32 left, Rg32 right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<Rg32>(
            PixelComponentInfo.Create<Rg32>((PixelColorType.Red, 16), (PixelColorType.Green, 16)),
            PixelColorType.Red | PixelColorType.Green,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.None);

    /// <inheritdoc />
    public static PixelOperations<Rg32> CreatePixelOperations()
        => new UInt16PixelOperations<Rg32>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is Rg32 other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(Rg32 other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly string ToString()
    {
        Vector4 vector = PixelOperations<Rg32>.Instance.ToVector4WithoutCompanding(
            Configuration.Default,
            this,
            PixelVectorRepresentation.Native);

        return FormattableString.Invariant($"Rg32({vector.X:#0.##}, {vector.Y:#0.##})");
    }

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();
}
