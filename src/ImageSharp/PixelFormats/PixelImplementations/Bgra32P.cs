// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Packed pixel type containing associated blue, green, red, and alpha components as 8-bit unsigned normalized values.
/// Components are stored in blue, green, red, and alpha order from least to most significant byte.
/// </summary>
/// <remarks>
/// The native component, packed, and vector representations use associated alpha.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public struct Bgra32P : IPixel<Bgra32P>, IPackedPixel<uint>
{
    /// <summary>
    /// Gets or sets the associated blue component.
    /// </summary>
    public byte B;

    /// <summary>
    /// Gets or sets the associated green component.
    /// </summary>
    public byte G;

    /// <summary>
    /// Gets or sets the associated red component.
    /// </summary>
    public byte R;

    /// <summary>
    /// Gets or sets the alpha component.
    /// </summary>
    public byte A;

    /// <summary>
    /// Initializes a new instance of the <see cref="Bgra32P"/> struct from associated components.
    /// </summary>
    /// <param name="r">The associated red component.</param>
    /// <param name="g">The associated green component.</param>
    /// <param name="b">The associated blue component.</param>
    public Bgra32P(byte r, byte g, byte b)
        : this(r, g, b, byte.MaxValue)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Bgra32P"/> struct from associated components.
    /// </summary>
    /// <param name="r">The associated red component.</param>
    /// <param name="g">The associated green component.</param>
    /// <param name="b">The associated blue component.</param>
    /// <param name="a">The alpha component.</param>
    public Bgra32P(byte r, byte g, byte b, byte a)
    {
        this.B = b;
        this.G = g;
        this.R = r;
        this.A = a;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Bgra32P"/> struct from a packed associated value.
    /// </summary>
    /// <param name="packed">The packed associated value.</param>
    public Bgra32P(uint packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc />
    public uint PackedValue
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly get => Unsafe.As<Bgra32P, uint>(ref Unsafe.AsRef(in this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => Unsafe.As<Bgra32P, uint>(ref this) = value;
    }

    /// <summary>
    /// Compares two <see cref="Bgra32P"/> values for equality.
    /// </summary>
    /// <param name="left">The left value.</param>
    /// <param name="right">The right value.</param>
    /// <returns><see langword="true"/> when the values are equal.</returns>
    public static bool operator ==(Bgra32P left, Bgra32P right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="Bgra32P"/> values for inequality.
    /// </summary>
    /// <param name="left">The left value.</param>
    /// <param name="right">The right value.</param>
    /// <returns><see langword="true"/> when the values are not equal.</returns>
    public static bool operator !=(Bgra32P left, Bgra32P right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<Bgra32P>(
            PixelComponentInfo.Create<Bgra32P>(
                (PixelColorType.Blue, 8),
                (PixelColorType.Green, 8),
                (PixelColorType.Red, 8),
                (PixelColorType.Alpha, 8)),
            PixelColorType.BGR | PixelColorType.Alpha,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.Associated);

    /// <inheritdoc />
    public static PixelOperations<Bgra32P> CreatePixelOperations()
        => new AssociatedBytePixelOperations<Bgra32P>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is Bgra32P other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(Bgra32P other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();

    /// <inheritdoc />
    public override readonly string ToString() => $"Bgra32P({this.R}, {this.G}, {this.B}, {this.A})";
}
