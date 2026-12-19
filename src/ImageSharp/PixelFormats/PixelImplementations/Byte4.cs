// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Packed pixel type containing four 8-bit unsigned integer values.
/// </summary>
/// <remarks>
/// A native vector contains components in <c>[0, 255]</c>. Normalized vector conversions map that range to
/// <c>[0, 1]</c>. The storage layout matches <c>DXGI_FORMAT_R8G8B8A8_UINT</c>.
/// </remarks>
public struct Byte4 : IPixel<Byte4>, IPackedPixel<uint>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Byte4"/> struct from its packed representation.
    /// </summary>
    /// <remarks>
    /// Unsigned X, Y, Z, and W codes occupy consecutive eight-bit fields, from least to most significant.
    /// This constructor copies the stored bits without numeric conversion, rounding, or clamping.
    /// </remarks>
    /// <param name="packed">The packed component bits.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Byte4(uint packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc/>
    public uint PackedValue { get; set; }

    /// <summary>
    /// Compares two <see cref="Byte4"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Byte4"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Byte4"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(Byte4 left, Byte4 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="Byte4"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Byte4"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Byte4"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(Byte4 left, Byte4 right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<Byte4>(
            PixelComponentInfo.Create<Byte4>(
                (PixelColorType.Red, 8),
                (PixelColorType.Green, 8),
                (PixelColorType.Blue, 8),
                (PixelColorType.Alpha, 8)),
            PixelColorType.RGB | PixelColorType.Alpha,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.Unassociated);

    /// <inheritdoc />
    public static PixelOperations<Byte4> CreatePixelOperations()
        => new NativeBytePixelOperations<Byte4>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is Byte4 byte4 && this.Equals(byte4);

    /// <inheritdoc />
    public readonly bool Equals(Byte4 other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();

    /// <inheritdoc />
    public override readonly string ToString()
    {
        Vector4 vector = PixelOperations<Byte4>.Instance.ToVector4WithoutCompanding(
            Configuration.Default,
            this,
            PixelVectorRepresentation.Native);

        return FormattableString.Invariant($"Byte4({vector.X:#0.##}, {vector.Y:#0.##}, {vector.Z:#0.##}, {vector.W:#0.##})");
    }
}
