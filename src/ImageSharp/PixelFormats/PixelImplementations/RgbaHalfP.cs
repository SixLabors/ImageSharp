// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats.Operations.FloatingPoint;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Stores four half-precision values. The first three values contain RGB multiplied by alpha.
/// The color components are stored in red, green, blue, and alpha order.
/// </summary>
/// <remarks>
/// If companding is off and the alpha representation stays the same, native vector conversions preserve the stored IEEE values.
/// Normalized vector conversions limit RGB to [-65504, 65504] and alpha to [0, 1].
/// The packed representation is binary-compatible with <c>DXGI_FORMAT_R16G16B16A16_FLOAT</c>.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public struct RgbaHalfP : IPixel<RgbaHalfP>, IPackedPixel<ulong>
{
    /// <summary>
    /// Gets or sets the associated red component.
    /// </summary>
    public Half R;

    /// <summary>
    /// Gets or sets the associated green component.
    /// </summary>
    public Half G;

    /// <summary>
    /// Gets or sets the associated blue component.
    /// </summary>
    public Half B;

    /// <summary>
    /// Gets or sets the alpha component.
    /// </summary>
    public Half A;

    /// <summary>
    /// Initializes a new instance of the <see cref="RgbaHalfP"/> struct from its packed representation.
    /// </summary>
    /// <remarks>
    /// The half-precision words use R, G, B, A memory order. Integer interpretation follows the platform byte order.
    /// This constructor copies the stored bits without numeric conversion, rounding, or clamping.
    /// RGB codes are already associated with alpha. This constructor applies no alpha conversion.
    /// </remarks>
    /// <param name="packed">The packed component bits.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public RgbaHalfP(ulong packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc />
    public ulong PackedValue
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly get => Unsafe.As<RgbaHalfP, ulong>(ref Unsafe.AsRef(in this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => Unsafe.As<RgbaHalfP, ulong>(ref this) = value;
    }

    /// <summary>
    /// Compares two <see cref="RgbaHalfP"/> values for equality.
    /// </summary>
    /// <param name="left">The left value.</param>
    /// <param name="right">The right value.</param>
    /// <returns><see langword="true"/> when the values are equal.</returns>
    public static bool operator ==(RgbaHalfP left, RgbaHalfP right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="RgbaHalfP"/> values for inequality.
    /// </summary>
    /// <param name="left">The left value.</param>
    /// <param name="right">The right value.</param>
    /// <returns><see langword="true"/> when the values are not equal.</returns>
    public static bool operator !=(RgbaHalfP left, RgbaHalfP right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<RgbaHalfP>(
            PixelComponentInfo.Create<RgbaHalfP>(
                (PixelColorType.Red, 16),
                (PixelColorType.Green, 16),
                (PixelColorType.Blue, 16),
                (PixelColorType.Alpha, 16)),
            PixelColorType.RGB | PixelColorType.Alpha,
            PixelColorRange.Extended,
            PixelAlphaRepresentation.Associated);

    /// <inheritdoc />
    public static PixelOperations<RgbaHalfP> CreatePixelOperations() => new AssociatedHalfPixelOperations<RgbaHalfP>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is RgbaHalfP other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(RgbaHalfP other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();

    /// <inheritdoc />
    public override readonly string ToString()
        => FormattableString.Invariant($"RgbaHalfP({(float)this.R:#0.##}, {(float)this.G:#0.##}, {(float)this.B:#0.##}, {(float)this.A:#0.##})");
}
