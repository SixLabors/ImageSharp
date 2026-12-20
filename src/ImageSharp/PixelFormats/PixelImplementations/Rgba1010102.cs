// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats.Operations.BitPacked;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Packed pixel type containing four unsigned normalized values.
/// Red, green and blue each use 10 bits. Alpha uses 2 bits.
/// </summary>
/// <remarks>
/// Native and normalized vector conversions return all components in
/// <c>[0, 1]</c>. The storage layout matches
/// <c>DXGI_FORMAT_R10G10B10A2_UNORM</c>.
/// </remarks>
public partial struct Rgba1010102 : IPixel<Rgba1010102>, IPackedPixel<uint>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Rgba1010102"/> struct from its packed representation.
    /// </summary>
    /// <remarks>
    /// Bits 0-9 store red, bits 10-19 store green, bits 20-29 store blue, and bits 30-31 store alpha.
    /// This constructor copies the stored bits without numeric conversion, rounding, or clamping.
    /// </remarks>
    /// <param name="packed">The packed component bits.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Rgba1010102(uint packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc/>
    public uint PackedValue { get; set; }

    /// <summary>
    /// Compares two <see cref="Rgba1010102"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Rgba1010102"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Rgba1010102"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(Rgba1010102 left, Rgba1010102 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="Rgba1010102"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Rgba1010102"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Rgba1010102"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(Rgba1010102 left, Rgba1010102 right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<Rgba1010102>(
            PixelComponentInfo.Create<Rgba1010102>(
                (PixelColorType.Red, 10),
                (PixelColorType.Green, 10),
                (PixelColorType.Blue, 10),
                (PixelColorType.Alpha, 2)),
            PixelColorType.RGB | PixelColorType.Alpha,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.Unassociated);

    /// <inheritdoc />
    public static PixelOperations<Rgba1010102> CreatePixelOperations()
        => new BitPackedUInt32PixelOperations<Rgba1010102>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is Rgba1010102 other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(Rgba1010102 other) => this.PackedValue == other.PackedValue;

    /// <inheritdoc />
    public override readonly string ToString()
    {
        Vector4 vector = PixelOperations<Rgba1010102>.Instance.ToVector4WithoutCompanding(
            Configuration.Default,
            this,
            PixelVectorRepresentation.Native);

        return FormattableString.Invariant($"Rgba1010102({vector.X:#0.##}, {vector.Y:#0.##}, {vector.Z:#0.##}, {vector.W:#0.##})");
    }

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();
}
