// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class Rgba64Tests
{
    /// <summary>
    /// Verifies that packed construction retains every stored bit without numeric conversion.
    /// </summary>
    [Theory]
    [InlineData(0UL)]
    [InlineData(ulong.MaxValue)]
    [InlineData(0x7E01_8000_A53C_1234UL)]
    public void Constructor_FromPackedValue(ulong packed)
    {
        Rgba64 pixel = new(packed);

        Assert.Equal(packed, pixel.PackedValue);
    }

    [Fact]
    public void Rgba64_PackedValues()
    {
        Assert.Equal(0x73334CCC2666147BUL, new Rgba64(5243, 9830, 19660, 29491).PackedValue);

        // Test the limits.
        Assert.Equal(0x0UL, new Rgba64(0, 0, 0, 0).PackedValue);
        Assert.Equal(
            0xFFFFFFFFFFFFFFFF,
            new Rgba64(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue, ushort.MaxValue).PackedValue);

        // Test data ordering
        Assert.Equal(0xC7AD8F5C570A1EB8, new Rgba64(0x1EB8, 0x570A, 0x8F5C, 0xC7AD).PackedValue);
    }

    [Fact]
    public void Rgba64_ToVector4()
    {
        Assert.Equal(Vector4.Zero, PixelOperations<Rgba64>.Instance.ToVector4(Configuration.Default, new Rgba64(0, 0, 0, 0), PixelVectorRepresentation.Native));
        Assert.Equal(
            Vector4.One,
            PixelOperations<Rgba64>.Instance.ToVector4(
                Configuration.Default,
                new Rgba64(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue, ushort.MaxValue),
                PixelVectorRepresentation.Native));
    }

    [Theory]
    [InlineData(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue, ushort.MaxValue)]
    [InlineData(0, 0, 0, 0)]
    [InlineData(ushort.MaxValue / 2, 100, 2222, 33333)]
    public void Rgba64_ToNormalizedVector4(ushort r, ushort g, ushort b, ushort a)
    {
        // arrange
        Rgba64 short2 = new(r, g, b, a);

        float max = ushort.MaxValue;
        float rr = r / max;
        float gg = g / max;
        float bb = b / max;
        float aa = a / max;

        // act
        Vector4 actual = PixelOperations<Rgba64>.Instance.ToVector4(Configuration.Default, short2, PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(rr, actual.X);
        Assert.Equal(gg, actual.Y);
        Assert.Equal(bb, actual.Z);
        Assert.Equal(aa, actual.W);
    }

    [Theory]
    [InlineData(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue, ushort.MaxValue)]
    [InlineData(0, 0, 0, 0)]
    [InlineData(ushort.MaxValue / 2, 100, 2222, 33333)]
    public void Rgba64_FromNormalizedVector4(ushort r, ushort g, ushort b, ushort a)
    {
        // arrange
        Rgba64 source = new(r, g, b, a);

        // act
        Vector4 scaled = PixelOperations<Rgba64>.Instance.ToVector4(Configuration.Default, source, PixelVectorRepresentation.Normalized);

        Rgba64 actual = PixelOperations<Rgba64>.Instance.FromVector4(Configuration.Default, scaled, PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(source, actual);
    }

    [Fact]
    public void Rgba64_Clamping()
    {
        Rgba64 zero = PixelOperations<Rgba64>.Instance.FromVector4(Configuration.Default, Vector4.One * -1234.0f, PixelVectorRepresentation.Native);
        Rgba64 one = PixelOperations<Rgba64>.Instance.FromVector4(Configuration.Default, Vector4.One * 1234.0f, PixelVectorRepresentation.Native);

        Assert.Equal(Vector4.Zero, PixelOperations<Rgba64>.Instance.ToVector4(Configuration.Default, zero, PixelVectorRepresentation.Native));
        Assert.Equal(Vector4.One, PixelOperations<Rgba64>.Instance.ToVector4(Configuration.Default, one, PixelVectorRepresentation.Native));
    }

    [Fact]
    public void Rgba64_ToRgba32()
    {
        // arrange
        Rgba64 rgba64 = new(5140, 9766, 19532, 29555);
        Rgba32 expected = new(20, 38, 76, 115);

        // act
        Rgba32 actual = PixelOperations<Rgba64>.Instance.To<Rgba32>(Configuration.Default, rgba64);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba64_FromBgra5551()
    {
        // arrange
        const ushort expected = ushort.MaxValue;

        // act
        Rgba64 rgba = PixelOperations<Rgba64>.Instance.From(Configuration.Default, new Bgra5551(ushort.MaxValue));

        // assert
        Assert.Equal(expected, rgba.R);
        Assert.Equal(expected, rgba.G);
        Assert.Equal(expected, rgba.B);
        Assert.Equal(expected, rgba.A);
    }

    [Fact]
    public void Equality_WhenTrue()
    {
        Rgba64 c1 = new(100, 2000, 3000, 40000);
        Rgba64 c2 = new(100, 2000, 3000, 40000);

        Assert.True(c1.Equals(c2));
        Assert.Equal(c1.GetHashCode(), c2.GetHashCode());
    }

    [Fact]
    public void Equality_WhenFalse()
    {
        Rgba64 c1 = new(100, 2000, 3000, 40000);
        Rgba64 c2 = new(101, 2000, 3000, 40000);
        Rgba64 c3 = new(100, 2000, 3000, 40001);

        Assert.False(c1.Equals(c2));
        Assert.False(c2.Equals(c3));
        Assert.False(c3.Equals(c1));
    }

    /// <summary>
    /// Checks that changes to alpha association round each component once at the destination precision.
    /// </summary>
    [Fact]
    public void Rgba64_AlphaAssociation_RoundsAtDestinationPrecision()
    {
        // Red is just above 32768.5. Green is exactly 32767.5. Blue equals alpha.
        Bgra64P[] source = [new(32768, 32767, 65534, 65534), new(19763, 0, 0, 0)];
        Rgba64[] destination = new Rgba64[source.Length];
        PixelOperations<Bgra64P>.Instance.To(Configuration.Default, source, destination);
        Assert.Equal(new Rgba64(32769, 32768, 65535, 65534), destination[0]);
        Assert.Equal(new Rgba64(19763, 0, 0, 0), destination[1]);

        Rgba64P pixel = new(32768, 32767, 65534, 65534);
        Assert.Equal(destination[0], PixelOperations<Rgba64>.Instance.From(Configuration.Default, pixel));
        Assert.Equal(new Rgb48(32769, 32768, 65535), PixelOperations<Rgb48>.Instance.From(Configuration.Default, pixel));
        Assert.Equal(new Rg32(0x80008001), PixelOperations<Rg32>.Instance.From(Configuration.Default, pixel));

        // Neutral RGB has the same luminance as each channel. Round only after division by alpha.
        Rgba64P gray = new(32768, 32768, 32768, 65534);
        Assert.Equal(new L16(32769), PixelOperations<L16>.Instance.From(Configuration.Default, gray));
        Assert.Equal(new La32(32769, 65534), PixelOperations<La32>.Instance.From(Configuration.Default, gray));

        // Half gray must round up to the even word. Rounding the expanded
        // components before the weighted sum can move it below the midpoint.
        Rgba64P half = new(32763, 32763, 32763, 65526);
        Assert.Equal(new L16(32768), PixelOperations<L16>.Instance.From(Configuration.Default, half));

        // The straight red field is 3 × 1023 / 22 = 139.5. Round to even.
        Rgba64P ratio = new(3, 0, 0, 22);
        Assert.Equal(140U, PixelOperations<Rgba1010102>.Instance.From(Configuration.Default, ratio).PackedValue & 1023U);

        // Red is 178 × 65535 / 191, just above 61074.5. The byte alpha expands to 49087.
        Bgra32P[] inputs = [new(178, 0, 0, 191), new(178, 178, 178, 191)];
        PixelOperations<Bgra32P>.Instance.To(Configuration.Default, inputs, destination);
        Assert.Equal(new Rgba64(61075, 0, 0, 49087), destination[0]);
        Assert.Equal(new Rgba64(61075, 61075, 61075, 49087), destination[1]);
        Assert.Equal(new La32(61075, 49087), PixelOperations<La32>.Instance.From(Configuration.Default, inputs[1]));

        // Red is 59461 × 255 / 65497, just below 231.5. A float intermediate rounds it to 231.5.
        Rgba64P partial = new(59461, 32748, 0, 65497);
        Assert.Equal(new Rgba32(231, 127, 0, 255), PixelOperations<Rgba32>.Instance.From(Configuration.Default, partial));

        Bgra64P[] row = [new(59461, 32748, 0, 65497), new(0, 0, 59461, 65497)];
        Argb32[] bytes = new Argb32[row.Length];
        PixelOperations<Bgra64P>.Instance.To(Configuration.Default, row, bytes);
        Assert.Equal(new Argb32(231, 127, 0, 255), bytes[0]);
        Assert.Equal(new Argb32(0, 0, 231, 255), bytes[1]);

        // The two-bit alpha selects 43690. Red is 751 × 43690 / 1023, just below 32073.5.
        Rgba1010102 fields = new(0x80000000U | 751U);
        Assert.Equal(new Rgba64P(32073, 0, 0, 43690), PixelOperations<Rgba64P>.Instance.From(Configuration.Default, fields));

        // Red is 19763 × 1023 / 65535, just above 308.5.
        Rgba64 straight = new(19763, 0, 0, 1023);
        Assert.Equal(new Rgba64P(309, 0, 0, 1023), PixelOperations<Rgba64P>.Instance.From(Configuration.Default, straight));

        // The new alpha is 254. Red is 49312 × 254 / 65406, just below 191.5.
        Rgba64P[] associated = [new(49312, 0, 0, 65406), new(0, 0, 49312, 65406)];
        Bgra32P[] reduced = new Bgra32P[associated.Length];
        PixelOperations<Rgba64P>.Instance.To(Configuration.Default, associated, reduced);
        Assert.Equal(new Bgra32P(191, 0, 0, 254), reduced[0]);
        Assert.Equal(new Bgra32P(0, 0, 191, 254), reduced[1]);
    }

    [Fact]
    public void Rgba64_FromRgba32()
    {
        Rgba32 source = new(20, 38, 76, 115);
        Rgba64 expected = new(5140, 9766, 19532, 29555);

        Rgba64 actual = PixelOperations<Rgba64>.Instance.From(Configuration.Default, source);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba64_FromBgra32()
    {
        Rgba64 expected = new(5140, 9766, 19532, 29555);
        Bgra32 source = new(20, 38, 76, 115);
        Rgba64 actual = PixelOperations<Rgba64>.Instance.From(Configuration.Default, source);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba64_FromArgb32()
    {
        Rgba64 expected = new(5140, 9766, 19532, 29555);
        Argb32 source = new(20, 38, 76, 115);
        Rgba64 actual = PixelOperations<Rgba64>.Instance.From(Configuration.Default, source);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba64_FromAbgr32()
    {
        Rgba64 expected = new(5140, 9766, 19532, 29555);
        Abgr32 source = new(20, 38, 76, 115);
        Rgba64 actual = PixelOperations<Rgba64>.Instance.From(Configuration.Default, source);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba64_FromRgb24()
    {
        Rgba64 expected = new(5140, 9766, 19532, ushort.MaxValue);
        Rgb24 source = new(20, 38, 76);
        Rgba64 actual = PixelOperations<Rgba64>.Instance.From(Configuration.Default, source);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba64_FromBgr24()
    {
        Rgba64 expected = new(5140, 9766, 19532, ushort.MaxValue);
        Bgr24 source = new(20, 38, 76);
        Rgba64 actual = PixelOperations<Rgba64>.Instance.From(Configuration.Default, source);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba64_FromVector4()
    {
        Vector4 source = new(0f, 0.2f, 0.5f, 1f);
        Rgba64 expected = new(0, 13107, 32768, ushort.MaxValue);

        Rgba64 actual = PixelOperations<Rgba64>.Instance.FromVector4WithoutCompanding(Configuration.Default, source, PixelVectorRepresentation.Native);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ToRgba32_Retval()
    {
        // arrange
        Rgba64 source = new(5140, 9766, 19532, 29555);
        Rgba32 expected = new(20, 38, 76, 115);

        // act
        Rgba32 actual = PixelOperations<Rgba64>.Instance.To<Rgba32>(Configuration.Default, source);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ToBgra32_Retval()
    {
        // arrange
        Rgba64 source = new(5140, 9766, 19532, 29555);
        Bgra32 expected = new(20, 38, 76, 115);

        // act
        Bgra32 actual = PixelOperations<Rgba64>.Instance.To<Bgra32>(Configuration.Default, source);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ToArgb32_Retval()
    {
        // arrange
        Rgba64 source = new(5140, 9766, 19532, 29555);
        Argb32 expected = new(20, 38, 76, 115);

        // act
        Argb32 actual = PixelOperations<Rgba64>.Instance.To<Argb32>(Configuration.Default, source);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ToAbgr32_Retval()
    {
        // arrange
        Rgba64 source = new(5140, 9766, 19532, 29555);
        Abgr32 expected = new(20, 38, 76, 115);

        // act
        Abgr32 actual = PixelOperations<Rgba64>.Instance.To<Abgr32>(Configuration.Default, source);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ToRgb24_Retval()
    {
        // arrange
        Rgba64 source = new(5140, 9766, 19532, 29555);
        Rgb24 expected = new(20, 38, 76);

        // act
        Rgb24 actual = PixelOperations<Rgba64>.Instance.To<Rgb24>(Configuration.Default, source);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ToBgr24_Retval()
    {
        // arrange
        Rgba64 source = new(5140, 9766, 19532, 29555);
        Bgr24 expected = new(20, 38, 76);

        // act
        Bgr24 actual = PixelOperations<Rgba64>.Instance.To<Bgr24>(Configuration.Default, source);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba64_PixelInformation()
    {
        PixelTypeInfo info = Rgba64.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<Rgba64>() * 8, info.BitsPerPixel);
        Assert.Equal(PixelAlphaRepresentation.Unassociated, info.AlphaRepresentation);
        Assert.Equal(PixelColorType.RGB | PixelColorType.Alpha, info.ColorType);
        Assert.Equal(PixelColorRange.Sdr, info.ColorRange);

        PixelComponentInfo componentInfo = info.ComponentInfo.Value;
        Assert.Equal(4, componentInfo.ComponentCount);
        Assert.Equal(0, componentInfo.Padding);
        Assert.Equal(16, componentInfo.GetComponentPrecision(0));
        Assert.Equal(16, componentInfo.GetComponentPrecision(1));
        Assert.Equal(16, componentInfo.GetComponentPrecision(2));
        Assert.Equal(16, componentInfo.GetComponentPrecision(3));
        Assert.Equal(16, componentInfo.GetMaximumComponentPrecision());
    }
}
