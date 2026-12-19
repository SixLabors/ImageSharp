// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Tests;

/// <summary>
/// Unpacked pixel type containing four 64-bit floating-point values typically ranging from 0 to 1.
/// The color components are stored in red, green, blue, and alpha order.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct RgbaDouble : IPixel<RgbaDouble>
{
    /// <summary>
    /// Gets or sets the red component.
    /// </summary>
    public double R;

    /// <summary>
    /// Gets or sets the green component.
    /// </summary>
    public double G;

    /// <summary>
    /// Gets or sets the blue component.
    /// </summary>
    public double B;

    /// <summary>
    /// Gets or sets the alpha component.
    /// </summary>
    public double A;

    /// <summary>
    /// Initializes a new instance of the <see cref="RgbaDouble"/> struct.
    /// </summary>
    /// <param name="r">The red component.</param>
    /// <param name="g">The green component.</param>
    /// <param name="b">The blue component.</param>
    /// <param name="a">The alpha component.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public RgbaDouble(double r, double g, double b, double a = 1)
    {
        this.R = r;
        this.G = g;
        this.B = b;
        this.A = a;
    }

    /// <summary>
    /// Compares two <see cref="RgbaDouble"/> objects for equality.
    /// </summary>
    /// <param name="left">The <see cref="RgbaDouble"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="RgbaDouble"/> on the right side of the operand.</param>
    /// <returns>True if equal; otherwise, false.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static bool operator ==(RgbaDouble left, RgbaDouble right) => left.Equals(right);

    /// <summary>
    /// Compares two <see cref="RgbaDouble"/> objects for inequality.
    /// </summary>
    /// <param name="left">The <see cref="RgbaDouble"/> on the left side of the operand.</param>
    /// <param name="right">The <see cref="RgbaDouble"/> on the right side of the operand.</param>
    /// <returns>True if not equal; otherwise, false.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static bool operator !=(RgbaDouble left, RgbaDouble right) => !left.Equals(right);

    /// <inheritdoc />
    public static PixelTypeInfo GetPixelTypeInfo()
        => PixelTypeInfo.Create<RgbaDouble>(
            PixelComponentInfo.Create<RgbaDouble>(
                (PixelColorType.Red, 64),
                (PixelColorType.Green, 64),
                (PixelColorType.Blue, 64),
                (PixelColorType.Alpha, 64)),
            PixelColorType.RGB | PixelColorType.Alpha,
            PixelColorRange.Extended,
            PixelAlphaRepresentation.Unassociated);

    /// <inheritdoc />
    public static PixelOperations<RgbaDouble> CreatePixelOperations() => new PixelOperations();

    /// <inheritdoc />
    public override readonly bool Equals(object obj) => obj is RgbaDouble other && this.Equals(other);

    /// <inheritdoc />
    public readonly bool Equals(RgbaDouble other)
        => this.R.Equals(other.R) && this.G.Equals(other.G) && this.B.Equals(other.B) && this.A.Equals(other.A);

    /// <inheritdoc />
    public override readonly int GetHashCode() => HashCode.Combine(this.R, this.G, this.B, this.A);

    /// <summary>
    /// Provides bulk conversion operations for <see cref="RgbaDouble"/>.
    /// </summary>
    private sealed class PixelOperations : PixelOperations<RgbaDouble>
    {
        /// <inheritdoc />
        protected internal override RgbaDouble WithAlpha(Configuration configuration, RgbaDouble source, float alpha)
        {
            source.A = alpha;
            return source;
        }

        /// <inheritdoc />
        protected override Vector4 Unpack(RgbaDouble source)
            => new((float)source.R, (float)source.G, (float)source.B, (float)source.A);

        /// <inheritdoc />
        protected override RgbaDouble Pack(Vector4 source)
        {
            Vector4 value = ColorNumerics.ClampToFinite(source, Vector4.Zero, Vector4.One);
            return new RgbaDouble(value.X, value.Y, value.Z, value.W);
        }
    }
}
