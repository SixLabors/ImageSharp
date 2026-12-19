// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Stores red, green, blue and alpha as unsigned 32-bit components.
/// </summary>
/// <remarks>
/// Vector conversions return red, green, blue and alpha in that order. Each value ranges from 0 to 1.
/// A normalized float cannot represent every 32-bit component value. A conversion through a vector can lose precision.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public struct Rgba128 : IPixel<Rgba128>, IEquatable<Rgba128>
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
    /// Gets the alpha channel.
    /// </summary>
    public uint A;

    /// <summary>
    /// Initializes a new instance of the <see cref="Rgba128"/> struct.
    /// </summary>
    /// <param name="r">The red component.</param>
    /// <param name="g">The green component.</param>
    /// <param name="b">The blue component.</param>
    /// <param name="a">The alpha component.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Rgba128(uint r, uint g, uint b, uint a)
    {
        this.R = r;
        this.G = g;
        this.B = b;
        this.A = a;
    }

    /// <summary>
    /// Compares two <see cref="Rgba128"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Rgba128"/> on the left side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    /// <param name="right">The <see cref="Rgba128"/> on the right side of the operand.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(Rgba128 left, Rgba128 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="Rgba128"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Rgba128"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Rgba128"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(Rgba128 left, Rgba128 right) => !left.Equals(right);

    /// <inheritdoc/>
    public static PixelOperations<Rgba128> CreatePixelOperations()
        => new UInt32PixelOperations<Rgba128>();

    /// <inheritdoc/>
    public static PixelTypeInfo GetPixelTypeInfo() => PixelTypeInfo.Create<Rgba128>(
            PixelComponentInfo.Create<Rgba128>(
                (PixelColorType.Red, 32),
                (PixelColorType.Green, 32),
                (PixelColorType.Blue, 32),
                (PixelColorType.Alpha, 32)),
            PixelColorType.RGB | PixelColorType.Alpha,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.Unassociated);

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override readonly int GetHashCode() => HashCode.Combine(this.R, this.G, this.B, this.A);

    /// <inheritdoc />
    public override readonly string ToString() => FormattableString.Invariant($"Rgba128({this.R}, {this.G}, {this.B}, {this.A})");

    /// <inheritdoc/>
    public override readonly bool Equals(object? obj) => obj is Rgba128 rgb && rgb.R == this.R && rgb.G == this.G && rgb.B == this.B && rgb.A == this.A;

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool Equals(Rgba128 other) => this.R.Equals(other.R) && this.G.Equals(other.G) && this.B.Equals(other.B) && this.A.Equals(other.A);
}
