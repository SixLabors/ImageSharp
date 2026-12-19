// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Stores red, green and blue as unsigned 16-bit components.
/// </summary>
/// <remarks>
/// Vector conversions return red, green, blue and alpha in that order. Alpha is one.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public struct Rgb48 : IPixel<Rgb48>
{
    /// <summary>
    /// Gets or sets the red component.
    /// </summary>
    public ushort R;

    /// <summary>
    /// Gets or sets the green component.
    /// </summary>
    public ushort G;

    /// <summary>
    /// Gets or sets the blue component.
    /// </summary>
    public ushort B;

    /// <summary>
    /// Initializes a new instance of the <see cref="Rgb48"/> struct.
    /// </summary>
    /// <param name="r">The red component.</param>
    /// <param name="g">The green component.</param>
    /// <param name="b">The blue component.</param>
    public Rgb48(ushort r, ushort g, ushort b)
        : this()
    {
        this.R = r;
        this.G = g;
        this.B = b;
    }

    /// <summary>
    /// Compares two <see cref="Rgb48"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Rgb48"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Rgb48"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(Rgb48 left, Rgb48 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="Rgb48"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Rgb48"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Rgb48"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(Rgb48 left, Rgb48 right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<Rgb48>(
            PixelComponentInfo.Create<Rgb48>((PixelColorType.Red, 16), (PixelColorType.Green, 16), (PixelColorType.Blue, 16)),
            PixelColorType.RGB,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.None);

    /// <inheritdoc />
    public static PixelOperations<Rgb48> CreatePixelOperations()
        => new UInt16PixelOperations<Rgb48>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is Rgb48 rgb48 && this.Equals(rgb48);

    /// <inheritdoc />
    public readonly bool Equals(Rgb48 other) => this.R.Equals(other.R) && this.G.Equals(other.G) && this.B.Equals(other.B);

    /// <inheritdoc />
    public override readonly string ToString() => $"Rgb48({this.R}, {this.G}, {this.B})";

    /// <inheritdoc />
    public override readonly int GetHashCode() => HashCode.Combine(this.R, this.G, this.B);
}
