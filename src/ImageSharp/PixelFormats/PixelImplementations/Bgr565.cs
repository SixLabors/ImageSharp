// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats.Operations.BitPacked;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Packed pixel type containing three unsigned normalized values.
/// Blue and red each use 5 bits. Green uses 6 bits.
/// </summary>
/// <remarks>
/// Native and normalized vector conversions return color components in
/// <c>[0, 1]</c> with an implicit
/// alpha of <c>1</c>. The storage layout matches <c>DXGI_FORMAT_B5G6R5_UNORM</c>.
/// </remarks>
public partial struct Bgr565 : IPixel<Bgr565>, IPackedPixel<ushort>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Bgr565"/> struct from its packed representation.
    /// </summary>
    /// <remarks>
    /// Bits 0-4 store blue, bits 5-10 store green, and bits 11-15 store red.
    /// This constructor copies the stored bits without numeric conversion, rounding, or clamping.
    /// </remarks>
    /// <param name="packed">The packed component bits.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Bgr565(ushort packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc/>
    public ushort PackedValue { get; set; }

    /// <summary>
    /// Compares two <see cref="Bgr565"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Bgr565"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Bgr565"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(Bgr565 left, Bgr565 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="Bgr565"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Bgr565"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Bgr565"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(Bgr565 left, Bgr565 right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<Bgr565>(
            PixelComponentInfo.Create<Bgr565>((PixelColorType.Blue, 5), (PixelColorType.Green, 6), (PixelColorType.Red, 5)),
            PixelColorType.BGR,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.None);

    /// <inheritdoc />
    public static PixelOperations<Bgr565> CreatePixelOperations()
        => new BitPackedUInt16PixelOperations<Bgr565>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is Bgr565 other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(Bgr565 other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly string ToString()
    {
        Vector4 vector = PixelOperations<Bgr565>.Instance.ToVector4WithoutCompanding(
            Configuration.Default,
            this,
            PixelVectorRepresentation.Native);

        return FormattableString.Invariant($"Bgr565({vector.Z:#0.##}, {vector.Y:#0.##}, {vector.X:#0.##})");
    }

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();
}
