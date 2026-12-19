// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Stores red, green and blue in consecutive bytes.
/// </summary>
/// <remarks>
/// Vector conversions return red, green, blue and alpha in that order. Alpha is one.
/// </remarks>
[StructLayout(LayoutKind.Explicit)]
public struct Rgb24 : IPixel<Rgb24>
{
    /// <summary>
    /// The red component.
    /// </summary>
    [FieldOffset(0)]
    public byte R;

    /// <summary>
    /// The green component.
    /// </summary>
    [FieldOffset(1)]
    public byte G;

    /// <summary>
    /// The blue component.
    /// </summary>
    [FieldOffset(2)]
    public byte B;

    /// <summary>
    /// Initializes a new instance of the <see cref="Rgb24"/> struct.
    /// </summary>
    /// <param name="r">The red component.</param>
    /// <param name="g">The green component.</param>
    /// <param name="b">The blue component.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Rgb24(byte r, byte g, byte b)
    {
        this.R = r;
        this.G = g;
        this.B = b;
    }

    /// <summary>
    /// Compares two <see cref="Rgb24"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Rgb24"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Rgb24"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(Rgb24 left, Rgb24 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="Rgb24"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Rgb24"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Rgb24"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(Rgb24 left, Rgb24 right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<Rgb24>(
            PixelComponentInfo.Create<Rgb24>((PixelColorType.Red, 8), (PixelColorType.Green, 8), (PixelColorType.Blue, 8)),
            PixelColorType.RGB,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.None);

    /// <inheritdoc/>
    public static PixelOperations<Rgb24> CreatePixelOperations()
        => new BytePixelOperations<Rgb24>();

    /// <inheritdoc/>
    public override readonly bool Equals(object? obj) => obj is Rgb24 other && this.Equals(other);

    /// <inheritdoc/>
    public readonly bool Equals(Rgb24 other) => this.R.Equals(other.R) && this.G.Equals(other.G) && this.B.Equals(other.B);

    /// <inheritdoc/>
    public override readonly int GetHashCode() => HashCode.Combine(this.R, this.B, this.G);

    /// <inheritdoc/>
    public override readonly string ToString() => $"Rgb24({this.R}, {this.G}, {this.B})";
}
