// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats.Operations.FloatingPoint;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Stores red, green, blue and alpha as 32-bit floating-point values. The RGB values include the alpha factor.
/// If companding is off and the alpha representation stays the same, native vector conversions preserve the stored IEEE values.
/// Normalized vector conversions limit RGB to [-65504, 65504] and alpha to [0, 1].
/// </summary>
/// <remarks>
/// The component layout is binary-compatible with <c>DXGI_FORMAT_R32G32B32A32_FLOAT</c>.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public struct RgbaVectorP : IPixel<RgbaVectorP>
{
    /// <summary>
    /// Gets or sets red multiplied by alpha.
    /// </summary>
    public float R;

    /// <summary>
    /// Gets or sets green multiplied by alpha.
    /// </summary>
    public float G;

    /// <summary>
    /// Gets or sets blue multiplied by alpha.
    /// </summary>
    public float B;

    /// <summary>
    /// Gets or sets the alpha component.
    /// </summary>
    public float A;

    /// <summary>
    /// Compares two pixels for equality.
    /// </summary>
    /// <param name="left">The left pixel.</param>
    /// <param name="right">The right pixel.</param>
    /// <returns>Whether the components are equal.</returns>
    public static bool operator ==(RgbaVectorP left, RgbaVectorP right) => left.Equals(right);

    /// <summary>
    /// Compares two pixels for inequality.
    /// </summary>
    /// <param name="left">The left pixel.</param>
    /// <param name="right">The right pixel.</param>
    /// <returns>Whether the components differ.</returns>
    public static bool operator !=(RgbaVectorP left, RgbaVectorP right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<RgbaVectorP>(
            PixelComponentInfo.Create<RgbaVectorP>(
                (PixelColorType.Red, 32),
                (PixelColorType.Green, 32),
                (PixelColorType.Blue, 32),
                (PixelColorType.Alpha, 32)),
            PixelColorType.RGB | PixelColorType.Alpha,
            PixelColorRange.Extended,
            PixelAlphaRepresentation.Associated);

    /// <inheritdoc />
    public static PixelOperations<RgbaVectorP> CreatePixelOperations()
        => new AssociatedFloatPixelOperations<RgbaVectorP>();

    /// <inheritdoc />
    public override readonly bool Equals(object? obj) => obj is RgbaVectorP other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(RgbaVectorP other)
        => this.R.Equals(other.R) && this.G.Equals(other.G) && this.B.Equals(other.B) && this.A.Equals(other.A);

    /// <inheritdoc />
    public override readonly int GetHashCode() => HashCode.Combine(this.R, this.G, this.B, this.A);

    /// <inheritdoc />
    public override readonly string ToString()
        => FormattableString.Invariant($"RgbaVectorP({this.R:#0.##}, {this.G:#0.##}, {this.B:#0.##}, {this.A:#0.##})");
}
