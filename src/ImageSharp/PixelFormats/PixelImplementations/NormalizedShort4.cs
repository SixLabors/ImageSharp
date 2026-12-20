// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Signed;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Packed pixel type containing four 16-bit signed normalized values.
/// </summary>
/// <remarks>
/// A native vector contains components in the signed normalized range <c>[-1, 1]</c>.
/// Normalized vector conversions return components in <c>[0, 1]</c>.
/// The packed two's-complement codes <c>-32768</c> and <c>-32767</c> both represent <c>-1</c>,
/// matching <c>DXGI_FORMAT_R16G16B16A16_SNORM</c>.
/// </remarks>
public struct NormalizedShort4 : IPixel<NormalizedShort4>, IPackedPixel<ulong>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="NormalizedShort4"/> struct from its packed representation.
    /// </summary>
    /// <remarks>
    /// Two's-complement X, Y, Z, and W codes occupy consecutive 16-bit fields, from least to most significant.
    /// This constructor copies the stored bits without numeric conversion, rounding, or clamping.
    /// </remarks>
    /// <param name="packed">The packed component bits.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public NormalizedShort4(ulong packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc/>
    public ulong PackedValue { get; set; }

    /// <summary>
    /// Compares two <see cref="NormalizedShort4"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="NormalizedShort4"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="NormalizedShort4"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(NormalizedShort4 left, NormalizedShort4 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="NormalizedShort4"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="NormalizedShort4"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="NormalizedShort4"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(NormalizedShort4 left, NormalizedShort4 right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<NormalizedShort4>(
            PixelComponentInfo.Create<NormalizedShort4>(
                (PixelColorType.Red, 16),
                (PixelColorType.Green, 16),
                (PixelColorType.Blue, 16),
                (PixelColorType.Alpha, 16)),
            PixelColorType.RGB | PixelColorType.Alpha,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.Unassociated);

    /// <inheritdoc />
    public static PixelOperations<NormalizedShort4> CreatePixelOperations() => new NormalizedInt16PixelOperations<NormalizedShort4>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is NormalizedShort4 other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(NormalizedShort4 other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();

    /// <inheritdoc />
    public override readonly string ToString()
    {
        Vector4 vector = PixelOperations<NormalizedShort4>.Instance.ToVector4WithoutCompanding(
            Configuration.Default,
            this,
            PixelVectorRepresentation.Native);

        return FormattableString.Invariant($"NormalizedShort4({vector.X:#0.##}, {vector.Y:#0.##}, {vector.Z:#0.##}, {vector.W:#0.##})");
    }
}
