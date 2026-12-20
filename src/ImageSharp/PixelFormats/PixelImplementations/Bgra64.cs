// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Packed pixel type containing four 16-bit unsigned normalized values.
/// </summary>
/// <remarks>
/// Component fields expose storage values in <c>[0, 65535]</c>.
/// <see cref="PixelOperations{TPixel}.ToVector4(Configuration, TPixel, PixelVectorRepresentation)"/> and normalized vector conversions
/// return them in <c>[0, 1]</c>. Memory contains blue, green, red and alpha in that order.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public struct Bgra64 : IPixel<Bgra64>, IPackedPixel<ulong>
{
    /// <summary>
    /// Gets or sets the blue component.
    /// </summary>
    public ushort B;

    /// <summary>
    /// Gets or sets the green component.
    /// </summary>
    public ushort G;

    /// <summary>
    /// Gets or sets the red component.
    /// </summary>
    public ushort R;

    /// <summary>
    /// Gets or sets the alpha component.
    /// </summary>
    public ushort A;

    /// <summary>
    /// Initializes a new instance of the <see cref="Bgra64"/> struct.
    /// </summary>
    /// <param name="r">The red component.</param>
    /// <param name="g">The green component.</param>
    /// <param name="b">The blue component.</param>
    /// <param name="a">The alpha component.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Bgra64(ushort r, ushort g, ushort b, ushort a)
    {
        this.R = r;
        this.G = g;
        this.B = b;
        this.A = a;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Bgra64"/> struct from its packed representation.
    /// </summary>
    /// <remarks>
    /// The 16-bit words use B, G, R, A memory order. Integer interpretation follows the platform byte order.
    /// This constructor copies the stored bits without numeric conversion, rounding, or clamping.
    /// </remarks>
    /// <param name="packed">The packed component bits.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Bgra64(ulong packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc/>
    public ulong PackedValue
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly get => Unsafe.As<Bgra64, ulong>(ref Unsafe.AsRef(in this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => Unsafe.As<Bgra64, ulong>(ref this) = value;
    }

    /// <summary>
    /// Compares two <see cref="Bgra64"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Bgra64"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Bgra64"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(Bgra64 left, Bgra64 right) => left.PackedValue == right.PackedValue;

    /// <summary>
    /// Compares two <see cref="Bgra64"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="Bgra64"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="Bgra64"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(Bgra64 left, Bgra64 right) => left.PackedValue != right.PackedValue;

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<Bgra64>(
            PixelComponentInfo.Create<Bgra64>(
                (PixelColorType.Blue, 16),
                (PixelColorType.Green, 16),
                (PixelColorType.Red, 16),
                (PixelColorType.Alpha, 16)),
            PixelColorType.BGR | PixelColorType.Alpha,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.Unassociated);

    /// <inheritdoc />
    public static PixelOperations<Bgra64> CreatePixelOperations()
        => new UInt16PixelOperations<Bgra64>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is Bgra64 rgba64 && this.Equals(rgba64);

    /// <inheritdoc />
    public readonly bool Equals(Bgra64 other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly string ToString() => $"Bgra64({this.R}, {this.G}, {this.B}, {this.A})";

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();
}
