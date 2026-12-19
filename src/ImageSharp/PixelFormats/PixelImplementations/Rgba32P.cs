// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Packed pixel type containing associated red, green, blue, and alpha components as 8-bit unsigned normalized values.
/// Components are stored in red, green, blue, and alpha order from least to most significant byte.
/// </summary>
/// <remarks>
/// The native component, packed, and vector representations use associated alpha.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public struct Rgba32P : IPixel<Rgba32P>, IPackedPixel<uint>
{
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
    /// Gets or sets the alpha component.
    /// </summary>
    public byte A;

    /// <summary>
    /// Initializes a new instance of the <see cref="Rgba32P"/> struct from associated components.
    /// </summary>
    /// <param name="r">The associated red component.</param>
    /// <param name="g">The associated green component.</param>
    /// <param name="b">The associated blue component.</param>
    public Rgba32P(byte r, byte g, byte b)
        : this(r, g, b, byte.MaxValue)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Rgba32P"/> struct from associated components.
    /// </summary>
    /// <param name="r">The associated red component.</param>
    /// <param name="g">The associated green component.</param>
    /// <param name="b">The associated blue component.</param>
    /// <param name="a">The alpha component.</param>
    public Rgba32P(byte r, byte g, byte b, byte a)
    {
        this.R = r;
        this.G = g;
        this.B = b;
        this.A = a;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Rgba32P"/> struct from a packed associated value.
    /// </summary>
    /// <param name="packed">The packed associated value.</param>
    public Rgba32P(uint packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc />
    public uint PackedValue
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly get => Unsafe.As<Rgba32P, uint>(ref Unsafe.AsRef(in this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => Unsafe.As<Rgba32P, uint>(ref this) = value;
    }

    /// <summary>
    /// Compares two <see cref="Rgba32P"/> values for equality.
    /// </summary>
    /// <param name="left">The left value.</param>
    /// <param name="right">The right value.</param>
    /// <returns><see langword="true"/> when the values are equal.</returns>
    public static bool operator ==(Rgba32P left, Rgba32P right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="Rgba32P"/> values for inequality.
    /// </summary>
    /// <param name="left">The left value.</param>
    /// <param name="right">The right value.</param>
    /// <returns><see langword="true"/> when the values are not equal.</returns>
    public static bool operator !=(Rgba32P left, Rgba32P right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<Rgba32P>(
            PixelComponentInfo.Create<Rgba32P>(
                (PixelColorType.Red, 8),
                (PixelColorType.Green, 8),
                (PixelColorType.Blue, 8),
                (PixelColorType.Alpha, 8)),
            PixelColorType.RGB | PixelColorType.Alpha,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.Associated);

    /// <inheritdoc />
    public static PixelOperations<Rgba32P> CreatePixelOperations()
        => new AssociatedBytePixelOperations<Rgba32P>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is Rgba32P other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(Rgba32P other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();

    /// <inheritdoc />
    public override readonly string ToString() => $"Rgba32P({this.R}, {this.G}, {this.B}, {this.A})";
}
