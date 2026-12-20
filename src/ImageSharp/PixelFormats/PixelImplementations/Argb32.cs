// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Stores alpha, red, green and blue in consecutive bytes. The RGB values are independent of alpha.
/// </summary>
/// <remarks>
/// Vector conversions return red, green, blue and alpha in that order. Each value ranges from 0 to 1.
/// The component constructors take red, green and blue first. The four-component constructor takes alpha last.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public struct Argb32 : IPixel<Argb32>, IPackedPixel<uint>
{
    /// <summary>
    /// Gets or sets the alpha component.
    /// </summary>
    public byte A;

    /// <summary>
    /// Gets or sets the red component.
    /// </summary>
    public byte R;

    /// <summary>
    /// Gets or sets the green component.
    /// </summary>
    public byte G;

    /// <summary>
    /// Gets or sets the blue component.
    /// </summary>
    public byte B;

    /// <summary>
    /// Initializes a new instance of the <see cref="Argb32"/> struct.
    /// </summary>
    /// <param name="r">The red component.</param>
    /// <param name="g">The green component.</param>
    /// <param name="b">The blue component.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Argb32(byte r, byte g, byte b)
    {
        this.R = r;
        this.G = g;
        this.B = b;
        this.A = byte.MaxValue;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Argb32"/> struct.
    /// </summary>
    /// <param name="r">The red component.</param>
    /// <param name="g">The green component.</param>
    /// <param name="b">The blue component.</param>
    /// <param name="a">The alpha component.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Argb32(byte r, byte g, byte b, byte a)
    {
        this.R = r;
        this.G = g;
        this.B = b;
        this.A = a;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Argb32"/> struct.
    /// </summary>
    /// <param name="packed">
    /// The packed value.
    /// </param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Argb32(uint packed)
        : this() => this.PackedValue = packed;

    /// <summary>
    /// Gets or sets the packed representation of the Argb32 struct.
    /// </summary>
    public uint PackedValue
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly get => Unsafe.As<Argb32, uint>(ref Unsafe.AsRef(in this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => Unsafe.As<Argb32, uint>(ref this) = value;
    }

    /// <summary>
    /// Compares two <see cref="Argb32"/> pixels for equality.
    /// </summary>
    /// <param name="left">The <see cref="Argb32"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Argb32"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(Argb32 left, Argb32 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="Argb32"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Argb32"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Argb32"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(Argb32 left, Argb32 right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<Argb32>(
            PixelComponentInfo.Create<Argb32>(
                (PixelColorType.Alpha, 8),
                (PixelColorType.Red, 8),
                (PixelColorType.Green, 8),
                (PixelColorType.Blue, 8)),
            PixelColorType.Alpha | PixelColorType.RGB,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.Unassociated);

    /// <inheritdoc />
    public static PixelOperations<Argb32> CreatePixelOperations()
        => new BytePixelOperations<Argb32>();

    /// <inheritdoc/>
    public override readonly bool Equals(object? obj) => obj is Argb32 argb32 && this.Equals(argb32);

    /// <inheritdoc/>
    public readonly bool Equals(Argb32 other) => this.PackedValue == other.PackedValue;

    /// <summary>
    /// Gets a string representation of the pixel.
    /// </summary>
    /// <returns>A string representation of the pixel.</returns>
    public override readonly string ToString() => $"Argb({this.A}, {this.R}, {this.G}, {this.B})";

    /// <inheritdoc/>
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();
}
