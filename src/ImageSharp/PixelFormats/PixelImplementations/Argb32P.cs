// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Packed pixel type containing alpha and associated red, green, and blue components as 8-bit unsigned normalized values.
/// Components are stored in alpha, red, green, and blue order from least to most significant byte.
/// </summary>
/// <remarks>
/// The native component, packed, and vector representations use associated alpha.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public struct Argb32P : IPixel<Argb32P>, IPackedPixel<uint>
{
    /// <summary>
    /// Gets or sets the alpha component.
    /// </summary>
    public byte A;

    /// <summary>
    /// Gets or sets the associated red component.
    /// </summary>
    public byte R;

    /// <summary>
    /// Gets or sets the associated green component.
    /// </summary>
    public byte G;

    /// <summary>
    /// Gets or sets the associated blue component.
    /// </summary>
    public byte B;

    /// <summary>
    /// Initializes a new instance of the <see cref="Argb32P"/> struct from associated components.
    /// </summary>
    /// <param name="r">The associated red component.</param>
    /// <param name="g">The associated green component.</param>
    /// <param name="b">The associated blue component.</param>
    public Argb32P(byte r, byte g, byte b)
        : this(r, g, b, byte.MaxValue)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Argb32P"/> struct from associated components.
    /// </summary>
    /// <param name="r">The associated red component.</param>
    /// <param name="g">The associated green component.</param>
    /// <param name="b">The associated blue component.</param>
    /// <param name="a">The alpha component.</param>
    public Argb32P(byte r, byte g, byte b, byte a)
    {
        this.A = a;
        this.R = r;
        this.G = g;
        this.B = b;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Argb32P"/> struct from a packed associated value.
    /// </summary>
    /// <param name="packed">The packed associated value.</param>
    public Argb32P(uint packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc />
    public uint PackedValue
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly get => Unsafe.As<Argb32P, uint>(ref Unsafe.AsRef(in this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => Unsafe.As<Argb32P, uint>(ref this) = value;
    }

    /// <summary>
    /// Compares two <see cref="Argb32P"/> values for equality.
    /// </summary>
    /// <param name="left">The left value.</param>
    /// <param name="right">The right value.</param>
    /// <returns><see langword="true"/> when the values are equal.</returns>
    public static bool operator ==(Argb32P left, Argb32P right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="Argb32P"/> values for inequality.
    /// </summary>
    /// <param name="left">The left value.</param>
    /// <param name="right">The right value.</param>
    /// <returns><see langword="true"/> when the values are not equal.</returns>
    public static bool operator !=(Argb32P left, Argb32P right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<Argb32P>(
            PixelComponentInfo.Create<Argb32P>(
                (PixelColorType.Alpha, 8),
                (PixelColorType.Red, 8),
                (PixelColorType.Green, 8),
                (PixelColorType.Blue, 8)),
            PixelColorType.Alpha | PixelColorType.RGB,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.Associated);

    /// <inheritdoc />
    public static PixelOperations<Argb32P> CreatePixelOperations()
        => new AssociatedBytePixelOperations<Argb32P>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is Argb32P other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(Argb32P other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();

    /// <inheritdoc />
    public override readonly string ToString() => $"Argb32P({this.R}, {this.G}, {this.B}, {this.A})";
}
