// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Signed;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Packed pixel type containing two 16-bit signed normalized values.
/// </summary>
/// <remarks>
/// A native vector contains components in the signed normalized range
/// <c>[-1, 1]</c>. Normalized vector conversions return components in <c>[0, 1]</c>.
/// The packed two's-complement codes <c>-32768</c> and <c>-32767</c> both represent <c>-1</c>,
/// matching <c>DXGI_FORMAT_R16G16_SNORM</c>.
/// </remarks>
public struct NormalizedShort2 : IPixel<NormalizedShort2>, IPackedPixel<uint>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="NormalizedShort2"/> struct from its packed representation.
    /// </summary>
    /// <remarks>
    /// Two's-complement X and Y codes occupy bits 0-15 and 16-31, respectively.
    /// This constructor copies the stored bits without numeric conversion, rounding, or clamping.
    /// </remarks>
    /// <param name="packed">The packed component bits.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public NormalizedShort2(uint packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc/>
    public uint PackedValue { get; set; }

    /// <summary>
    /// Compares two <see cref="NormalizedShort2"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="NormalizedShort2"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="NormalizedShort2"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(NormalizedShort2 left, NormalizedShort2 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="NormalizedShort2"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="NormalizedShort2"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="NormalizedShort2"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(NormalizedShort2 left, NormalizedShort2 right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<NormalizedShort2>(
            PixelComponentInfo.Create<NormalizedShort2>((PixelColorType.Red, 16), (PixelColorType.Green, 16)),
            PixelColorType.Red | PixelColorType.Green,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.None);

    /// <inheritdoc />
    public static PixelOperations<NormalizedShort2> CreatePixelOperations() => new NormalizedInt16PixelOperations<NormalizedShort2>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is NormalizedShort2 other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(NormalizedShort2 other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();

    /// <inheritdoc />
    public override readonly string ToString()
    {
        Vector4 vector = PixelOperations<NormalizedShort2>.Instance.ToVector4WithoutCompanding(
            Configuration.Default,
            this,
            PixelVectorRepresentation.Native);

        return FormattableString.Invariant($"NormalizedShort2({vector.X:#0.##}, {vector.Y:#0.##})");
    }
}
