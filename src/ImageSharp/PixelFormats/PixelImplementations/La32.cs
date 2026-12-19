// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats.Operations.Luminance;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Stores luminance and alpha as unsigned 16-bit components.
/// </summary>
/// <remarks>
/// Vector conversions copy luminance to red, green and blue. The fourth component contains alpha.
/// </remarks>
[StructLayout(LayoutKind.Explicit)]
public struct La32 : IPixel<La32>, IPackedPixel<uint>
{
    /// <summary>
    /// Gets or sets the luminance component.
    /// </summary>
    [FieldOffset(0)]
    public ushort L;

    /// <summary>
    /// Gets or sets the alpha component.
    /// </summary>
    [FieldOffset(2)]
    public ushort A;

    /// <summary>
    /// Initializes a new instance of the <see cref="La32"/> struct.
    /// </summary>
    /// <param name="l">The luminance component.</param>
    /// <param name="a">The alpha component.</param>
    public La32(ushort l, ushort a)
    {
        this.L = l;
        this.A = a;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="La32"/> struct from its packed representation.
    /// </summary>
    /// <remarks>
    /// Luminance and alpha use consecutive 16-bit words in memory. Integer interpretation follows the platform byte order.
    /// This constructor copies the stored bits without numeric conversion, rounding, or clamping.
    /// </remarks>
    /// <param name="packed">The packed component bits.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public La32(uint packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc/>
    public uint PackedValue
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly get => Unsafe.As<La32, uint>(ref Unsafe.AsRef(in this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => Unsafe.As<La32, uint>(ref this) = value;
    }

    /// <summary>
    /// Compares two <see cref="La32"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="La32"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="La32"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(La32 left, La32 right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="La32"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="La32"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="La32"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(La32 left, La32 right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<La32>(
            PixelComponentInfo.Create<La32>((PixelColorType.Luminance, 16), (PixelColorType.Alpha, 16)),
            PixelColorType.Luminance | PixelColorType.Alpha,
            PixelColorRange.Sdr,
            PixelAlphaRepresentation.Unassociated);

    /// <inheritdoc/>
    public static PixelOperations<La32> CreatePixelOperations()
        => new LuminanceUInt16PixelOperations<La32>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is La32 other && this.Equals(other);

    /// <inheritdoc/>
    public readonly bool Equals(La32 other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly string ToString() => $"La32({this.L}, {this.A})";

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();
}
