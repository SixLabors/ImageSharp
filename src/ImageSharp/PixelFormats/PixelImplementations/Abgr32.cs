// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Stores alpha, blue, green and red in consecutive bytes. The RGB values are independent of alpha.
/// </summary>
/// <remarks>
/// Vector conversions return red, green, blue and alpha in that order. Each value ranges from 0 to 1.
/// The component constructors take red, green and blue first. The four-component constructor takes alpha last.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public struct Abgr32 : IPixel<Abgr32>, IPackedPixel<uint>
{
    /// <summary>
    /// Gets or sets the alpha component.
    /// </summary>
    public byte A;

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
    /// Initializes a new instance of the <see cref="Abgr32"/> struct.
    /// </summary>
    /// <param name="r">The red component.</param>
    /// <param name="g">The green component.</param>
    /// <param name="b">The blue component.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Abgr32(byte r, byte g, byte b)
    {
        this.R = r;
        this.G = g;
        this.B = b;
        this.A = byte.MaxValue;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Abgr32"/> struct.
    /// </summary>
    /// <param name="r">The red component.</param>
    /// <param name="g">The green component.</param>
    /// <param name="b">The blue component.</param>
    /// <param name="a">The alpha component.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Abgr32(byte r, byte g, byte b, byte a)
    {
        this.R = r;
        this.G = g;
        this.B = b;
        this.A = a;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Abgr32"/> struct.
    /// </summary>
    /// <param name="packed">
    /// The packed value.
    /// </param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Abgr32(uint packed)
        : this() => this.PackedValue = packed;

    /// <summary>
    /// Gets or sets the packed value of the pixel.
    /// </summary>
    public uint PackedValue
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly get => Unsafe.As<Abgr32, uint>(ref Unsafe.AsRef(in this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => Unsafe.As<Abgr32, uint>(ref this) = value;
    }

    /// <summary>
    /// Compares two <see cref="Abgr32"/> pixels for equality.
    /// </summary>
    /// <param name="left">The <see cref="Abgr32"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Abgr32"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(Abgr32 left, Abgr32 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="Abgr32"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Abgr32"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Abgr32"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(Abgr32 left, Abgr32 right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<Abgr32>(
            PixelComponentInfo.Create<Abgr32>(
                (PixelColorType.Alpha, 8),
                (PixelColorType.Blue, 8),
                (PixelColorType.Green, 8),
                (PixelColorType.Red, 8)),
            PixelColorType.Alpha | PixelColorType.BGR,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.Unassociated);

    /// <inheritdoc />
    public static PixelOperations<Abgr32> CreatePixelOperations()
        => new BytePixelOperations<Abgr32>();

    /// <inheritdoc/>
    public override readonly bool Equals(object? obj) => obj is Abgr32 abgr32 && this.Equals(abgr32);

    /// <inheritdoc/>
    public readonly bool Equals(Abgr32 other) => this.PackedValue == other.PackedValue;

    /// <summary>
    /// Gets a string representation of the pixel.
    /// </summary>
    /// <returns>A string representation of the pixel.</returns>
    public override readonly string ToString() => $"Abgr({this.A}, {this.B}, {this.G}, {this.R})";

    /// <inheritdoc/>
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();
}
