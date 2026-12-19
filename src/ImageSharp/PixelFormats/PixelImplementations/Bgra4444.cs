// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats.Operations.BitPacked;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Stores blue, green, red and alpha in four bits each.
/// </summary>
/// <remarks>
/// Native and normalized vector conversions return all components in
/// <c>[0, 1]</c>. The storage layout matches
/// <c>DXGI_FORMAT_B4G4R4A4_UNORM</c>.
/// </remarks>
public partial struct Bgra4444 : IPixel<Bgra4444>, IPackedPixel<ushort>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Bgra4444"/> struct from its packed representation.
    /// </summary>
    /// <remarks>
    /// Bits 0-3 store blue, bits 4-7 store green, bits 8-11 store red, and bits 12-15 store alpha.
    /// This constructor copies the stored bits without numeric conversion, rounding, or clamping.
    /// </remarks>
    /// <param name="packed">The packed component bits.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Bgra4444(ushort packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc/>
    public ushort PackedValue { get; set; }

    /// <summary>
    /// Compares two <see cref="Bgra4444"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Bgra4444"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Bgra4444"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(Bgra4444 left, Bgra4444 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="Bgra4444"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Bgra4444"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Bgra4444"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(Bgra4444 left, Bgra4444 right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<Bgra4444>(
            PixelComponentInfo.Create<Bgra4444>(
                (PixelColorType.Blue, 4),
                (PixelColorType.Green, 4),
                (PixelColorType.Red, 4),
                (PixelColorType.Alpha, 4)),
            PixelColorType.BGR | PixelColorType.Alpha,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.Unassociated);

    /// <inheritdoc />
    public static PixelOperations<Bgra4444> CreatePixelOperations()
        => new BitPackedUInt16PixelOperations<Bgra4444>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is Bgra4444 other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(Bgra4444 other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly string ToString()
    {
        Vector4 vector = PixelOperations<Bgra4444>.Instance.ToVector4WithoutCompanding(
            Configuration.Default,
            this,
            PixelVectorRepresentation.Native);

        return FormattableString.Invariant($"Bgra4444({vector.Z:#0.##}, {vector.Y:#0.##}, {vector.X:#0.##}, {vector.W:#0.##})");
    }

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();
}
