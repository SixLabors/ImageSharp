// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Stores blue, green, red and alpha in consecutive bytes. The RGB values are independent of alpha.
/// </summary>
/// <remarks>
/// Vector conversions return red, green, blue and alpha in that order. Each value ranges from 0 to 1.
/// The memory layout matches <c>System.Drawing.Imaging.PixelFormat.Format32bppArgb</c>.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public struct Bgra32 : IPixel<Bgra32>, IPackedPixel<uint>
{
    /// <summary>
    /// Gets or sets the blue component.
    /// </summary>
    public byte B;

    /// <summary>
    /// Gets or sets the green component.
    /// </summary>
    public byte G;

    /// <summary>
    /// Gets or sets the red component.
    /// </summary>
    public byte R;

    /// <summary>
    /// Gets or sets the alpha component.
    /// </summary>
    public byte A;

    /// <summary>
    /// Initializes a new instance of the <see cref="Bgra32"/> struct.
    /// </summary>
    /// <param name="r">The red component.</param>
    /// <param name="g">The green component.</param>
    /// <param name="b">The blue component.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Bgra32(byte r, byte g, byte b)
    {
        this.R = r;
        this.G = g;
        this.B = b;
        this.A = byte.MaxValue;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Bgra32"/> struct.
    /// </summary>
    /// <param name="r">The red component.</param>
    /// <param name="g">The green component.</param>
    /// <param name="b">The blue component.</param>
    /// <param name="a">The alpha component.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Bgra32(byte r, byte g, byte b, byte a)
    {
        this.R = r;
        this.G = g;
        this.B = b;
        this.A = a;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Bgra32"/> struct from its packed representation.
    /// </summary>
    /// <remarks>
    /// The bytes use B, G, R, A memory order. Integer interpretation follows the platform byte order.
    /// On little-endian systems, the integer layout is <c>0xAARRGGBB</c>.
    /// This constructor copies the stored bits without color conversion or alpha association.
    /// </remarks>
    /// <param name="packed">The packed component bits.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Bgra32(uint packed)
        : this() => this.PackedValue = packed;

    /// <summary>
    /// Gets or sets the packed representation of the Bgra32 struct.
    /// </summary>
    public uint PackedValue
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly get => Unsafe.As<Bgra32, uint>(ref Unsafe.AsRef(in this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => Unsafe.As<Bgra32, uint>(ref this) = value;
    }

    /// <summary>
    /// Compares two <see cref="Bgra32"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Bgra32"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Bgra32"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(Bgra32 left, Bgra32 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="Bgra32"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Bgra32"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Bgra32"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(Bgra32 left, Bgra32 right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<Bgra32>(
            PixelComponentInfo.Create<Bgra32>(
                (PixelColorType.Blue, 8),
                (PixelColorType.Green, 8),
                (PixelColorType.Red, 8),
                (PixelColorType.Alpha, 8)),
            PixelColorType.BGR | PixelColorType.Alpha,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.Unassociated);

    /// <inheritdoc/>
    public static PixelOperations<Bgra32> CreatePixelOperations()
        => new BytePixelOperations<Bgra32>();

    /// <inheritdoc/>
    public override readonly bool Equals(object? obj) => obj is Bgra32 other && this.Equals(other);

    /// <inheritdoc/>
    public readonly bool Equals(Bgra32 other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc/>
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();

    /// <inheritdoc />
    public override readonly string ToString() => $"Bgra32({this.B}, {this.G}, {this.R}, {this.A})";
}
