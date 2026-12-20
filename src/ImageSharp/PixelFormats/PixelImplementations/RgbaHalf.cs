// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats.Operations.FloatingPoint;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Packed pixel type containing four 16-bit floating-point values.
/// The color components are stored in red, green, blue, and alpha order.
/// </summary>
/// <remarks>
/// If companding is off and the alpha representation stays the same, native vector conversions preserve the stored IEEE values.
/// Normalized vector conversions limit RGB to [-65504, 65504] and alpha to [0, 1].
/// The packed representation is binary-compatible with <c>DXGI_FORMAT_R16G16B16A16_FLOAT</c>.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public struct RgbaHalf : IPixel<RgbaHalf>, IPackedPixel<ulong>
{
    /// <summary>
    /// Gets or sets the red component.
    /// </summary>
    public Half R;

    /// <summary>
    /// Gets or sets the green component.
    /// </summary>
    public Half G;

    /// <summary>
    /// Gets or sets the blue component.
    /// </summary>
    public Half B;

    /// <summary>
    /// Gets or sets the alpha component.
    /// </summary>
    public Half A;

    /// <summary>
    /// Initializes a new instance of the <see cref="RgbaHalf"/> struct from its packed representation.
    /// </summary>
    /// <remarks>
    /// The half-precision words use R, G, B, A memory order. Integer interpretation follows the platform byte order.
    /// This constructor copies the stored bits without numeric conversion, rounding, or clamping.
    /// </remarks>
    /// <param name="packed">The packed component bits.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public RgbaHalf(ulong packed)
        : this() => this.PackedValue = packed;

    /// <inheritdoc />
    public ulong PackedValue
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly get => Unsafe.As<RgbaHalf, ulong>(ref Unsafe.AsRef(in this));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => Unsafe.As<RgbaHalf, ulong>(ref this) = value;
    }

    /// <summary>
    /// Compares two <see cref="RgbaHalf"/> values for equality.
    /// </summary>
    /// <param name="left">The left value.</param>
    /// <param name="right">The right value.</param>
    /// <returns><see langword="true"/> when the values are equal.</returns>
    public static bool operator ==(RgbaHalf left, RgbaHalf right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="RgbaHalf"/> values for inequality.
    /// </summary>
    /// <param name="left">The left value.</param>
    /// <param name="right">The right value.</param>
    /// <returns><see langword="true"/> when the values are not equal.</returns>
    public static bool operator !=(RgbaHalf left, RgbaHalf right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<RgbaHalf>(
            PixelComponentInfo.Create<RgbaHalf>(
                (PixelColorType.Red, 16),
                (PixelColorType.Green, 16),
                (PixelColorType.Blue, 16),
                (PixelColorType.Alpha, 16)),
            PixelColorType.RGB | PixelColorType.Alpha,
            PixelColorRange.Extended,
            PixelAlphaRepresentation.Unassociated);

    /// <inheritdoc />
    public static PixelOperations<RgbaHalf> CreatePixelOperations() => new HalfPixelOperations<RgbaHalf>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is RgbaHalf other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(RgbaHalf other) => this.PackedValue.Equals(other.PackedValue);

    /// <inheritdoc />
    public override readonly int GetHashCode() => this.PackedValue.GetHashCode();

    /// <inheritdoc />
    public override readonly string ToString()
        => FormattableString.Invariant($"RgbaHalf({(float)this.R:#0.##}, {(float)this.G:#0.##}, {(float)this.B:#0.##}, {(float)this.A:#0.##})");
}
