// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Signed;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Packed pixel type containing four 8-bit signed normalized values.
/// </summary>
/// <remarks>
/// A native vector contains components in the signed normalized range <c>[-1, 1]</c>.
/// Normalized vector conversions return components in <c>[0, 1]</c>.
/// The packed two's-complement codes <c>-128</c> and <c>-127</c> both represent <c>-1</c>,
/// matching <c>DXGI_FORMAT_R8G8B8A8_SNORM</c>.
/// </remarks>
public struct NormalizedByte4 : IPixel<NormalizedByte4>, IPackedPixel<uint>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="NormalizedByte4"/> struct from its packed representation.
    /// </summary>
    /// <remarks>
    /// Two's-complement X, Y, Z, and W codes occupy consecutive eight-bit fields, from least to most significant.
    /// This constructor copies the stored bits without numeric conversion, rounding, or clamping.
    /// </remarks>
    /// <param name="packed">The packed component bits.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public NormalizedByte4(uint packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc/>
    public uint PackedValue { get; set; }

    /// <summary>
    /// Compares two <see cref="NormalizedByte4"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="NormalizedByte4"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="NormalizedByte4"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(NormalizedByte4 left, NormalizedByte4 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="NormalizedByte4"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="NormalizedByte4"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="NormalizedByte4"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(NormalizedByte4 left, NormalizedByte4 right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<NormalizedByte4>(
            PixelComponentInfo.Create<NormalizedByte4>(
                (PixelColorType.Red, 8),
                (PixelColorType.Green, 8),
                (PixelColorType.Blue, 8),
                (PixelColorType.Alpha, 8)),
            PixelColorType.RGB | PixelColorType.Alpha,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.Unassociated);

    /// <inheritdoc />
    public static PixelOperations<NormalizedByte4> CreatePixelOperations() => new NormalizedSBytePixelOperations<NormalizedByte4>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is NormalizedByte4 other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(NormalizedByte4 other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();

    /// <inheritdoc />
    public override readonly string ToString()
    {
        Vector4 vector = PixelOperations<NormalizedByte4>.Instance.ToVector4WithoutCompanding(
            Configuration.Default,
            this,
            PixelVectorRepresentation.Native);

        return FormattableString.Invariant($"NormalizedByte4({vector.X:#0.##}, {vector.Y:#0.##}, {vector.Z:#0.##}, {vector.W:#0.##})");
    }
}
