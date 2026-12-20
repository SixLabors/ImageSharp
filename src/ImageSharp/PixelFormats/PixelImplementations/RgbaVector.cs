// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats.Operations.FloatingPoint;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Unpacked pixel type containing four 32-bit floating-point values.
/// The color components are stored in red, green, blue, and alpha order.
/// If companding is off and the alpha representation stays the same, native vector conversions preserve the stored IEEE values.
/// Normalized vector conversions limit RGB to [-65504, 65504] and alpha to [0, 1].
/// </summary>
/// <remarks>
/// The RGB values are independent of alpha. Use <see cref="RgbaVectorP"/> for RGB values multiplied by alpha.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public struct RgbaVector : IPixel<RgbaVector>
{
    /// <summary>
    /// Gets or sets the red component.
    /// </summary>
    public float R;

    /// <summary>
    /// Gets or sets the green component.
    /// </summary>
    public float G;

    /// <summary>
    /// Gets or sets the blue component.
    /// </summary>
    public float B;

    /// <summary>
    /// Gets or sets the alpha component.
    /// </summary>
    public float A;

    /// <summary>
    /// Compares two <see cref="RgbaVector"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="RgbaVector"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="RgbaVector"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(RgbaVector left, RgbaVector right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="RgbaVector"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="RgbaVector"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="RgbaVector"/> on the right side of the operand.</param>
    /// <returns>
    /// True if the <paramref name="left"/> parameter is not equal to the <paramref name="right"/> parameter; otherwise, false.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(RgbaVector left, RgbaVector right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<RgbaVector>(
            PixelComponentInfo.Create<RgbaVector>(
                (PixelColorType.Red, 32),
                (PixelColorType.Green, 32),
                (PixelColorType.Blue, 32),
                (PixelColorType.Alpha, 32)),
            PixelColorType.RGB | PixelColorType.Alpha,
            PixelColorRange.Extended,
            PixelAlphaRepresentation.Unassociated);

    /// <inheritdoc />
    public static PixelOperations<RgbaVector> CreatePixelOperations()
        => new FloatPixelOperations<RgbaVector>();

    /// <inheritdoc/>
    public override readonly bool Equals(object? obj) => obj is RgbaVector other && this.Equals(other);

    /// <inheritdoc/>
    public readonly bool Equals(RgbaVector other) =>
        this.R.Equals(other.R)
        && this.G.Equals(other.G)
        && this.B.Equals(other.B)
        && this.A.Equals(other.A);

    /// <inheritdoc/>
    public override readonly string ToString() => FormattableString.Invariant($"RgbaVector({this.R:#0.##}, {this.G:#0.##}, {this.B:#0.##}, {this.A:#0.##})");

    /// <inheritdoc/>
    public override readonly int GetHashCode() => HashCode.Combine(this.R, this.G, this.B, this.A);
}
