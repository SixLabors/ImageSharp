// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Packed pixel type containing a single 8-bit normalized alpha value.
/// </summary>
/// <remarks>
/// Native and normalized vector conversions return alpha in <c>[0, 1]</c>
/// with zero color components.
/// The storage layout matches <c>DXGI_FORMAT_A8_UNORM</c>.
/// </remarks>
public struct A8 : IPixel<A8>, IPackedPixel<byte>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="A8"/> struct.
    /// </summary>
    /// <param name="alpha">The alpha component.</param>
    public A8(byte alpha) => this.PackedValue = alpha;

    /// <inheritdoc />
    public byte PackedValue { get; set; }

    /// <summary>
    /// Compares two <see cref="A8"/> objects for equality.
    /// </summary>
    /// <param name="left">
    /// The <see cref="A8"/> on the left side of the operand.
    /// </param>
    /// <param name="right">
    /// The <see cref="A8"/> on the right side of the operand.
    /// </param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(A8 left, A8 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="A8"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="A8"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="A8"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(A8 left, A8 right) => !left.Equals(right);

    /// <inheritdoc/>
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<A8>(
            PixelComponentInfo.Create<A8>((PixelColorType.Alpha, 8)),
            PixelColorType.Alpha,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.Unassociated);

    /// <inheritdoc />
    public static PixelOperations<A8> CreatePixelOperations()
        => new AlphaBytePixelOperations<A8>();

    /// <summary>
    /// Compares an object with the pixel.
    /// </summary>
    /// <param name="obj">The object to compare.</param>
    /// <returns>True if the object is equal to the pixel.</returns>
    public override readonly bool Equals(object? obj) => obj is A8 other && this.Equals(other);

    /// <summary>
    /// Compares another A8 pixel with the pixel.
    /// </summary>
    /// <param name="other">The A8 pixel to compare.</param>
    /// <returns>True if the pixels are equal.</returns>
    public readonly bool Equals(A8 other) => this.PackedValue.Equals(other.PackedValue);

    /// <summary>
    /// Gets a string representation of the pixel.
    /// </summary>
    /// <returns>A string representation of the pixel.</returns>
    public override readonly string ToString() => $"A8({this.PackedValue})";

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();
}
