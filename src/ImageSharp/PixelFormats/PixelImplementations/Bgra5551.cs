// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats.Operations.BitPacked;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Packed pixel type containing four unsigned normalized values.
/// Blue, green and red each use 5 bits. Alpha uses 1 bit.
/// </summary>
/// <remarks>
/// Native and normalized vector conversions return all components in
/// <c>[0, 1]</c>. The storage layout matches
/// <c>DXGI_FORMAT_B5G5R5A1_UNORM</c>.
/// </remarks>
public partial struct Bgra5551 : IPixel<Bgra5551>, IPackedPixel<ushort>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Bgra5551"/> struct from its packed representation.
    /// </summary>
    /// <remarks>
    /// Bits 0-4 store blue, bits 5-9 store green, bits 10-14 store red, and bit 15 stores alpha.
    /// This constructor copies the stored bits without numeric conversion, rounding, or clamping.
    /// </remarks>
    /// <param name="packed">The packed component bits.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Bgra5551(ushort packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc/>
    public ushort PackedValue { get; set; }

    /// <summary>
    /// Compares two <see cref="Bgra5551"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Bgra5551"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Bgra5551"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(Bgra5551 left, Bgra5551 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="Bgra5551"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Bgra5551"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Bgra5551"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(Bgra5551 left, Bgra5551 right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<Bgra5551>(
            PixelComponentInfo.Create<Bgra5551>(
                (PixelColorType.Blue, 5),
                (PixelColorType.Green, 5),
                (PixelColorType.Red, 5),
                (PixelColorType.Alpha, 1)),
            PixelColorType.BGR | PixelColorType.Alpha,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.Unassociated);

    /// <inheritdoc />
    public static PixelOperations<Bgra5551> CreatePixelOperations()
        => new BitPackedUInt16PixelOperations<Bgra5551>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is Bgra5551 other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(Bgra5551 other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly string ToString()
    {
        Vector4 vector = PixelOperations<Bgra5551>.Instance.ToVector4WithoutCompanding(
            Configuration.Default,
            this,
            PixelVectorRepresentation.Native);

        return FormattableString.Invariant($"Bgra5551({vector.Z:#0.##}, {vector.Y:#0.##}, {vector.X:#0.##}, {vector.W:#0.##})");
    }

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();
}
