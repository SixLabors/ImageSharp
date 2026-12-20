// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Luminance;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Stores luminance as an unsigned 16-bit value.
/// </summary>
/// <remarks>
/// Vector conversions copy luminance to red, green and blue. Alpha is one.
/// </remarks>
public struct L16 : IPixel<L16>, IPackedPixel<ushort>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="L16"/> struct.
    /// </summary>
    /// <param name="luminance">The luminance component</param>
    public L16(ushort luminance) => this.PackedValue = luminance;

    /// <inheritdoc />
    public ushort PackedValue { get; set; }

    /// <summary>
    /// Compares two <see cref="L16"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="L16"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="L16"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(L16 left, L16 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="L16"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="L16"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="L16"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(L16 left, L16 right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<L16>(
            PixelComponentInfo.Create<L16>((PixelColorType.Luminance, 16)),
            PixelColorType.Luminance,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.None);

    /// <inheritdoc />
    public static PixelOperations<L16> CreatePixelOperations()
        => new LuminanceUInt16PixelOperations<L16>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is L16 other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(L16 other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly string ToString() => $"L16({this.PackedValue})";

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();
}
