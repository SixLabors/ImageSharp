// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Stores red, green and blue as unsigned 32-bit components.
/// </summary>
/// <remarks>
/// Vector conversions return red, green, blue and alpha in that order. Alpha is one.
/// A normalized float cannot represent every 32-bit component value. A conversion through a vector can lose precision.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public struct Rgb96 : IPixel<Rgb96>, IEquatable<Rgb96>
{
    /// <summary>
    /// Gets or sets the red component.
    /// </summary>
    public uint R;

    /// <summary>
    /// Gets or sets the green component.
    /// </summary>
    public uint G;

    /// <summary>
    /// Gets or sets the blue component.
    /// </summary>
    public uint B;

    /// <summary>
    /// Initializes a new instance of the <see cref="Rgb96"/> struct.
    /// </summary>
    /// <param name="r">The red component.</param>
    /// <param name="g">The green component.</param>
    /// <param name="b">The blue component.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Rgb96(uint r, uint g, uint b)
    {
        this.R = r;
        this.G = g;
        this.B = b;
    }

    /// <summary>
    /// Compares two <see cref="Rgb96"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Rgb96"/> on the left side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    /// <param name="right">The <see cref="Rgb96"/> on the right side of the operand.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(Rgb96 left, Rgb96 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="Rgb96"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Rgb96"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Rgb96"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(Rgb96 left, Rgb96 right) => !left.Equals(right);

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PixelOperations<Rgb96> CreatePixelOperations()
        => new UInt32PixelOperations<Rgb96>();

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static PixelTypeInfo GetPixelTypeInfo() => PixelTypeInfo.Create<Rgb96>(
            PixelComponentInfo.Create<Rgb96>((PixelColorType.Red, 32), (PixelColorType.Green, 32), (PixelColorType.Blue, 32)),
            PixelColorType.RGB,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.None);

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override readonly int GetHashCode() => HashCode.Combine(this.R, this.G, this.B);

    /// <inheritdoc />
    public override readonly string ToString() => FormattableString.Invariant($"Rgb96({this.R}, {this.G}, {this.B})");

    /// <inheritdoc/>
    public override readonly bool Equals(object? obj) => obj is Rgb96 rgb && rgb.R == this.R && rgb.G == this.G && rgb.B == this.B;

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool Equals(Rgb96 other) => this.R.Equals(other.R) && this.G.Equals(other.G) && this.B.Equals(other.B);
}
