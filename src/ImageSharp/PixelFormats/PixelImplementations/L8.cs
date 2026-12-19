// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Luminance;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Stores luminance in one byte.
/// </summary>
/// <remarks>
/// Vector conversions copy luminance to red, green and blue. Alpha is one.
/// </remarks>
public struct L8 : IPixel<L8>, IPackedPixel<byte>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="L8"/> struct.
    /// </summary>
    /// <param name="luminance">The luminance component.</param>
    public L8(byte luminance) => this.PackedValue = luminance;

    /// <inheritdoc />
    public byte PackedValue { get; set; }

    /// <summary>
    /// Compares two <see cref="L8"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="L8"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="L8"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(L8 left, L8 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="L8"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="L8"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="L8"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(L8 left, L8 right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<L8>(
            PixelComponentInfo.Create<L8>((PixelColorType.Luminance, 8)),
            PixelColorType.Luminance,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.None);

    /// <inheritdoc />
    public static PixelOperations<L8> CreatePixelOperations()
        => new LuminanceBytePixelOperations<L8>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is L8 other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(L8 other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly string ToString() => $"L8({this.PackedValue})";

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();
}
