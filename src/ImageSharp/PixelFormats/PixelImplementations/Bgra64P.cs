// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Unsigned;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Packed pixel type containing associated red, green, blue, and alpha components as 16-bit unsigned normalized values.
/// Memory contains blue, green, red and alpha in that order.
/// </summary>
/// <remarks>
/// Component fields expose storage values in <c>[0, 65535]</c>. The native component, packed, and vector representations
/// use associated alpha.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public struct Bgra64P : IPixel<Bgra64P>, IPackedPixel<ulong>
{
    /// <summary>
    /// Gets or sets the associated blue component.
    /// </summary>
    public ushort B;

    /// <summary>
    /// Gets or sets the associated green component.
    /// </summary>
    public ushort G;

    /// <summary>
    /// Gets or sets the associated red component.
    /// </summary>
    public ushort R;

    /// <summary>
    /// Gets or sets the alpha component.
    /// </summary>
    public ushort A;

    /// <summary>
    /// Initializes a new instance of the <see cref="Bgra64P"/> struct from associated components.
    /// </summary>
    /// <param name="r">The associated red component.</param>
    /// <param name="g">The associated green component.</param>
    /// <param name="b">The associated blue component.</param>
    public Bgra64P(ushort r, ushort g, ushort b)
        : this(r, g, b, ushort.MaxValue)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Bgra64P"/> struct from associated components.
    /// </summary>
    /// <param name="r">The associated red component.</param>
    /// <param name="g">The associated green component.</param>
    /// <param name="b">The associated blue component.</param>
    /// <param name="a">The alpha component.</param>
    public Bgra64P(ushort r, ushort g, ushort b, ushort a)
    {
        this.R = r;
        this.G = g;
        this.B = b;
        this.A = a;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Bgra64P"/> struct from a packed associated value.
    /// </summary>
    /// <remarks>
    /// The 16-bit words use B, G, R, A memory order. Integer interpretation follows the platform byte order.
    /// This constructor copies the stored bits without numeric conversion, rounding, or clamping.
    /// </remarks>
    /// <param name="packed">The packed associated value.</param>
    public Bgra64P(ulong packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc />
    public ulong PackedValue
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly get => Unsafe.As<Bgra64P, ulong>(ref Unsafe.AsRef(in this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => Unsafe.As<Bgra64P, ulong>(ref this) = value;
    }

    /// <summary>
    /// Compares two <see cref="Bgra64P"/> values for equality.
    /// </summary>
    /// <param name="left">The left value.</param>
    /// <param name="right">The right value.</param>
    /// <returns><see langword="true"/> when the values are equal.</returns>
    public static bool operator ==(Bgra64P left, Bgra64P right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="Bgra64P"/> values for inequality.
    /// </summary>
    /// <param name="left">The left value.</param>
    /// <param name="right">The right value.</param>
    /// <returns><see langword="true"/> when the values are not equal.</returns>
    public static bool operator !=(Bgra64P left, Bgra64P right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<Bgra64P>(
            PixelComponentInfo.Create<Bgra64P>(
                (PixelColorType.Blue, 16),
                (PixelColorType.Green, 16),
                (PixelColorType.Red, 16),
                (PixelColorType.Alpha, 16)),
            PixelColorType.BGR | PixelColorType.Alpha,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.Associated);

    /// <inheritdoc />
    public static PixelOperations<Bgra64P> CreatePixelOperations()
        => new AssociatedUInt16PixelOperations<Bgra64P>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is Bgra64P other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(Bgra64P other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();

    /// <inheritdoc />
    public override readonly string ToString() => $"Bgra64P({this.R}, {this.G}, {this.B}, {this.A})";
}
