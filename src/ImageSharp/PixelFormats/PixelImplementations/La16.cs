// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Luminance;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Stores luminance and alpha in consecutive bytes.
/// </summary>
/// <remarks>
/// Vector conversions copy luminance to red, green and blue. The fourth component contains alpha.
/// </remarks>
[StructLayout(LayoutKind.Explicit)]
public struct La16 : IPixel<La16>, IPackedPixel<ushort>
{
    /// <summary>
    /// Gets or sets the luminance component.
    /// </summary>
    [FieldOffset(0)]
    public byte L;

    /// <summary>
    /// Gets or sets the alpha component.
    /// </summary>
    [FieldOffset(1)]
    public byte A;

    /// <summary>
    /// Initializes a new instance of the <see cref="La16"/> struct.
    /// </summary>
    /// <param name="l">The luminance component.</param>
    /// <param name="a">The alpha component.</param>
    public La16(byte l, byte a)
    {
        this.L = l;
        this.A = a;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="La16"/> struct from its packed representation.
    /// </summary>
    /// <remarks>
    /// The bytes use luminance, alpha memory order. Integer interpretation follows the platform byte order.
    /// This constructor copies the stored bits without numeric conversion, rounding, or clamping.
    /// </remarks>
    /// <param name="packed">The packed component bits.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public La16(ushort packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc/>
    public ushort PackedValue
    {
        readonly get => Unsafe.As<La16, ushort>(ref Unsafe.AsRef(in this));
        set => Unsafe.As<La16, ushort>(ref this) = value;
    }

    /// <summary>
    /// Compares two <see cref="La16"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="La16"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="La16"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(La16 left, La16 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="La16"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="La16"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="La16"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(La16 left, La16 right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<La16>(
            PixelComponentInfo.Create<La16>((PixelColorType.Luminance, 8), (PixelColorType.Alpha, 8)),
            PixelColorType.Luminance | PixelColorType.Alpha,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.Unassociated);

    /// <inheritdoc/>
    public static PixelOperations<La16> CreatePixelOperations()
        => new LuminanceBytePixelOperations<La16>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is La16 other && this.Equals(other);

    /// <inheritdoc/>
    public readonly bool Equals(La16 other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly string ToString() => $"La16({this.L}, {this.A})";

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();
}
