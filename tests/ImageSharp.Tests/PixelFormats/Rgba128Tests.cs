// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class Rgba128Tests
{
    [Theory]
    [InlineData(1, 2, 3, 4)]
    [InlineData(50, 70, 80, 90)]
    [InlineData(1000, 2000, 3000, 4000)]
    public void Constructor(uint r, uint g, uint b, uint a)
    {
        Rgba128 p = new(r, g, b, a);

        Assert.Equal(r, p.R);
        Assert.Equal(g, p.G);
        Assert.Equal(b, p.B);
    }

    [Fact]
    public void Rgba128_ToVector4()
    {
        Assert.Equal(
            Vector4.Zero,
            PixelOperations<Rgba128>.Instance.ToVector4(Configuration.Default, new Rgba128(0, 0, 0, 0), PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.One,
            PixelOperations<Rgba128>.Instance.ToVector4(
                Configuration.Default,
                new Rgba128(uint.MaxValue, uint.MaxValue, uint.MaxValue, uint.MaxValue),
                PixelVectorRepresentation.Native));

        Assert.Equal(new Vector4(0.5F, 0.5F, 0.5F, 0.5F), PixelOperations<Rgba128>.Instance.ToVector4(
            Configuration.Default, new Rgba128(uint.MaxValue / 2, uint.MaxValue / 2, uint.MaxValue / 2, uint.MaxValue / 2), PixelVectorRepresentation.Native));
    }

    [Theory]
    [InlineData(uint.MaxValue, uint.MaxValue, uint.MaxValue, uint.MaxValue)]
    [InlineData(0, 0, 0, 0)]
    [InlineData(uint.MaxValue / 2, 100, 2222, 3333)]
    public void Rgba128_ToNormalizedVector4(uint r, uint g, uint b, uint a)
    {
        // arrange
        Rgba128 rgb = new(r, g, b, a);

        float max = uint.MaxValue;
        float rr = r / max;
        float gg = g / max;
        float bb = b / max;
        float aa = a / max;

        // act
        Vector4 actual = PixelOperations<Rgba128>.Instance.ToVector4(Configuration.Default, rgb, PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(rr, actual.X);
        Assert.Equal(gg, actual.Y);
        Assert.Equal(bb, actual.Z);
        Assert.Equal(aa, actual.W);
    }

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(5000, 100, 2222, 3333)]
    public void Rgba128_FromNormalizedVector4(uint r, uint g, uint b, uint a)
    {
        // arrange
        Rgba128 source = new(r, g, b, a);
        Vector4 scaled = PixelOperations<Rgba128>.Instance.ToVector4(Configuration.Default, source, PixelVectorRepresentation.Normalized);

        // act
        Rgba128 actual = PixelOperations<Rgba128>.Instance.FromVector4(Configuration.Default, scaled, PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(source, actual);
    }

    [Fact]
    public void Rgba128_ToRgba32()
    {
        // arrange
        Rgba128 rgb96 = new((uint)(uint.MaxValue * 0.1), uint.MaxValue / 2, uint.MaxValue, uint.MaxValue);
        Rgba32 expected = new(25, 127, 255, 255);

        // act
        Rgba32 actual = PixelOperations<Rgba128>.Instance.To<Rgba32>(Configuration.Default, rgb96);

        // assert
        Assert.Equal(expected, actual);
        Assert.Equal(new Rgb24(25, 127, 255), PixelOperations<Rgba128>.Instance.To<Rgb24>(Configuration.Default, rgb96));
    }

    /// <summary>
    /// Checks that removing or adding alpha keeps all 32 bits of each color component.
    /// </summary>
    [Fact]
    public void Rgba128_ToRgb96_PreservesColorComponents()
    {
        // Vary the low bits across vector groups and the last three pixels.
        Rgba128[] source = new Rgba128[31];
        for (int i = 0; i < source.Length; i++)
        {
            source[i] = new Rgba128(0x7FFFFFFFU - (uint)i, 0x80000000U + (uint)i, uint.MaxValue - (uint)i, 0);
        }

        Rgb96[] rgb = new Rgb96[source.Length];
        Rgba128[] opaque = new Rgba128[source.Length];
        PixelOperations<Rgb96>.Instance.From(Configuration.Default, source, rgb);
        PixelOperations<Rgba128>.Instance.From(Configuration.Default, rgb, opaque);

        for (int i = 0; i < source.Length; i++)
        {
            Rgba128 pixel = source[i];
            Assert.Equal(new Rgb96(pixel.R, pixel.G, pixel.B), rgb[i]);
            Assert.Equal(new Rgba128(pixel.R, pixel.G, pixel.B, uint.MaxValue), opaque[i]);
        }
    }

    /// <summary>
    /// Checks the two 32-bit values on either side of half intensity. Both convert to the same float.
    /// </summary>
    [Fact]
    public void Rgba128_ToStraightPixels_RoundsAtHalfIntensity()
    {
        Rgba128 source = new(0x7FFFFFFF, 0x80000000, 0xFFFF0000, 0x0000FFFF);
        Configuration configuration = Configuration.Default;
        Assert.Equal(new Bgr24(127, 128, 255), PixelOperations<Bgr24>.Instance.From(configuration, source));
        Assert.Equal(new Bgra32(127, 128, 255, 0), PixelOperations<Rgba128>.Instance.To<Bgra32>(configuration, source));
        Assert.Equal(new Argb32(127, 128, 255, 0), PixelOperations<Argb32>.Instance.From(configuration, source));
        Assert.Equal(new Abgr32(127, 128, 255, 0), PixelOperations<Rgba128>.Instance.To<Abgr32>(configuration, source));

        // Color must retain the low bits until the destination has rounded each channel.
        Color color = Color.FromPixel(source);
        Assert.Equal(source, color.ToPixel<Rgba128>());
        Assert.Equal(new Rgba32(127, 128, 255, 0), color.ToPixel<Rgba32>());

        // Changing opacity must preserve both sides of the rounding boundary.
        Color opaque = color.WithAlpha(1F);
        Assert.Equal(new Rgba128(source.R, source.G, source.B, uint.MaxValue), opaque.ToPixel<Rgba128>());
        Assert.Equal(new Rgba32(127, 128, 255, 255), opaque.ToPixel<Rgba32>());
        Assert.NotEqual(opaque, Color.FromPixel(new Rgba128(source.G, source.G, source.B, uint.MaxValue)));

        Color rgb = Color.FromPixel(new Rgb96(source.R, source.G, source.B));
        Assert.Equal(new Rgba128(source.R, source.G, source.B, 0x80000000), rgb.WithAlpha(0.5F).ToPixel<Rgba128>());

        // A float would make both red and green exactly 0.5 before association.
        Rgba128[] input = [new(0x7FFFFFFF, 0x80000000, 0, uint.MaxValue), new(0, 0, 0, 0x7FFFFFFF)];
        Rgba64P[] associated = new Rgba64P[input.Length];
        PixelOperations<Rgba128>.Instance.To(configuration, input, associated);
        Assert.Equal(new Rgba64P(32767, 32768, 0, 65535), associated[0]);
        Assert.Equal(new Rgba64P(0, 0, 0, 32767), associated[1]);
        Color opaqueRed = Color.FromPixel(input[0]);
        Assert.Equal(associated[0], opaqueRed.ToPixel<Rgba64P>());
        Assert.Equal(associated[0], opaqueRed.WithAlpha(1F).ToPixel<Rgba64P>());

        // At half the stored alpha, red rounds to the even 32-bit code. The alpha byte repeats four times.
        Rgba32P partial = new(1, 0, 2, 2);
        Assert.Equal(new Rgba128(0x80000000, 0, uint.MaxValue, 0x02020202), Color.FromPixel(partial).ToPixel<Rgba128>());

        // A 32-bit gray just below half intensity rounds down. A single float would lose that distinction.
        Rgba128 gray = new(0x7FFFFFFF, 0x7FFFFFFF, 0x7FFFFFFF, 0x80000000);
        Assert.Equal(new La32(32767, 32768), PixelOperations<La32>.Instance.From(configuration, gray));

        // Green contributes less than half a word step. Rounding green first would produce one.
        Assert.Equal(new L16(0), PixelOperations<L16>.Instance.From(configuration, new Rgb96(0, 32769, 0)));

        // Blue and alpha round in opposite directions from the high 16 bits.
        Assert.Equal(new Rgba64(32767, 32768, 65534, 1), PixelOperations<Rgba64>.Instance.From(configuration, source));
    }

    /// <summary>
    /// Checks 16-bit rounding and alpha across a full block and a partial block.
    /// </summary>
    [Fact]
    public void Rgba128_ToRgb48_RoundsBeforeChangingAlpha()
    {
        Rgba128[] source = new Rgba128[95];
        for (int i = 0; i < source.Length; i++)
        {
            // Each blue value is an exact 16-bit intensity. Red and green straddle half intensity.
            source[i] = new Rgba128(0x7FFFFFFF, 0x80000000, (uint)i * 65537, 0);
        }

        Rgb48[] rgb = new Rgb48[source.Length];
        Rgb96[] colors = new Rgb96[source.Length];
        Rgba64[] opaque = new Rgba64[source.Length];
        PixelOperations<Rgba128>.Instance.To(Configuration.Default, source, rgb);
        PixelOperations<Rgba128>.Instance.To(Configuration.Default, source, colors);
        PixelOperations<Rgba64>.Instance.From(Configuration.Default, colors, opaque);

        for (int i = 0; i < source.Length; i++)
        {
            Assert.Equal(new Rgb48(32767, 32768, (ushort)i), rgb[i]);
            Assert.Equal(new Rgba64(32767, 32768, (ushort)i, ushort.MaxValue), opaque[i]);
        }
    }

    [Fact]
    public void Equality_WhenTrue()
    {
        Rgba128 c1 = new(100, 2000, 3000, 4000);
        Rgba128 c2 = new(100, 2000, 3000, 4000);

        Assert.True(c1.Equals(c2));
        Assert.Equal(c1.GetHashCode(), c2.GetHashCode());
    }

    [Fact]
    public void Equality_WhenFalse()
    {
        Rgba128 c1 = new(100, 2000, 3000, 4000);
        Rgba128 c2 = new(101, 2000, 3000, 4000);
        Rgba128 c3 = new(100, 2000, 3001, 4000);

        Assert.False(c1.Equals(c2));
        Assert.False(c2.Equals(c3));
        Assert.False(c3.Equals(c1));
    }

    [Fact]
    public void Rgba128_FromRgba32()
    {
        // arrange
        Rgba32 source = new(25, 127, 255, 255);
        Rgba128 expected = new(421075225, 2139062143, uint.MaxValue, uint.MaxValue);

        // act
        Rgba128 actual = PixelOperations<Rgba128>.Instance.From(Configuration.Default, source);

        // assert
        Assert.Equal(expected, actual);
        Assert.Equal(expected, PixelOperations<Rgba128>.Instance.From(Configuration.Default, source));
        Assert.Equal(expected, PixelOperations<Rgba32>.Instance.To<Rgba128>(Configuration.Default, source));
    }

    [Fact]
    public void Rgba128_FromRgb24()
    {
        // arrange
        Rgb24 source = new(25, 127, 255);
        Rgba128 expected = new(421075225, 2139062143, uint.MaxValue, uint.MaxValue);

        // act
        Rgba128 actual = PixelOperations<Rgba128>.Instance.From(Configuration.Default, source);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba128_FromRgb48()
    {
        // arrange
        Rgb48 source = new(0, 32767, ushort.MaxValue);
        Rgba128 expected = new(0, 2147450879, uint.MaxValue, uint.MaxValue);

        // act
        Rgba128 actual = PixelOperations<Rgba128>.Instance.From(Configuration.Default, source);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba128_FromRgba64()
    {
        // arrange
        Rgba64 source = new(0, 32767, ushort.MaxValue, ushort.MaxValue);
        Rgba128 expected = new(0, 2147450879, uint.MaxValue, uint.MaxValue);

        // act
        Rgba128 actual = PixelOperations<Rgba128>.Instance.From(Configuration.Default, source);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba128_FromLa32()
    {
        // arrange
        La32 source = new(32767, ushort.MaxValue);
        Rgba128 expected = new(2147450879, 2147450879, 2147450879, uint.MaxValue);

        // act
        Rgba128 actual = PixelOperations<Rgba128>.Instance.From(Configuration.Default, source);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba128_FromLa16()
    {
        // arrange
        La16 source = new(127, byte.MaxValue);
        Rgba128 expected = new(2139062143, 2139062143, 2139062143, uint.MaxValue);

        // act
        Rgba128 actual = PixelOperations<Rgba128>.Instance.From(Configuration.Default, source);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba128_FromL16()
    {
        // arrange
        L16 source = new(32767);
        Rgba128 expected = new(2147450879, 2147450879, 2147450879, uint.MaxValue);

        // act
        Rgba128 actual = PixelOperations<Rgba128>.Instance.From(Configuration.Default, source);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba128_FromL8()
    {
        // arrange
        L8 source = new(127);
        Rgba128 expected = new(2139062143, 2139062143, 2139062143, uint.MaxValue);

        // act
        Rgba128 actual = PixelOperations<Rgba128>.Instance.From(Configuration.Default, source);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba128_FromBgra32()
    {
        // arrange
        Bgra32 source = new(127, 25, 255);
        Rgba128 expected = new(2139062143, 421075225, uint.MaxValue, uint.MaxValue);

        // act
        Rgba128 actual = PixelOperations<Rgba128>.Instance.From(Configuration.Default, source);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba128_FromBgr24()
    {
        // arrange
        Bgr24 source = new(127, 25, 255);
        Rgba128 expected = new(2139062143, 421075225, uint.MaxValue, uint.MaxValue);

        // act
        Rgba128 actual = PixelOperations<Rgba128>.Instance.From(Configuration.Default, source);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba128_FromBgra5551()
    {
        // arrange
        Bgra5551 source = new(ushort.MaxValue);
        Rgba128 expected = new(uint.MaxValue, uint.MaxValue, uint.MaxValue, uint.MaxValue);

        // act
        Rgba128 actual = PixelOperations<Rgba128>.Instance.From(Configuration.Default, source);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba128_FromArgb32()
    {
        // arrange
        Argb32 source = new(127, 25, 255);
        Rgba128 expected = new(2139062143, 421075225, uint.MaxValue, uint.MaxValue);

        // act
        Rgba128 actual = PixelOperations<Rgba128>.Instance.From(Configuration.Default, source);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba128_FromAbgr32()
    {
        // arrange
        Abgr32 source = new(127, 25, 255);
        Rgba128 expected = new(2139062143, 421075225, uint.MaxValue, uint.MaxValue);

        // act
        Rgba128 actual = PixelOperations<Rgba128>.Instance.From(Configuration.Default, source);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba128_PixelInformation()
    {
        PixelTypeInfo info = Rgba128.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<Rgba128>() * 8, info.BitsPerPixel);
        Assert.Equal(PixelAlphaRepresentation.Unassociated, info.AlphaRepresentation);
        Assert.Equal(PixelColorType.RGB | PixelColorType.Alpha, info.ColorType);
        Assert.Equal(PixelColorRange.Sdr, info.ColorRange);

        PixelComponentInfo? maybeComponentInfo = info.ComponentInfo;
        Assert.NotNull(maybeComponentInfo);
        PixelComponentInfo componentInfo = maybeComponentInfo.Value;

        Assert.Equal(4, componentInfo.ComponentCount);
        Assert.Equal(0, componentInfo.Padding);
        Assert.Equal(32, componentInfo.GetComponentPrecision(0));
        Assert.Equal(32, componentInfo.GetComponentPrecision(1));
        Assert.Equal(32, componentInfo.GetComponentPrecision(2));
        Assert.Equal(32, componentInfo.GetComponentPrecision(3));
        Assert.Equal(32, componentInfo.GetMaximumComponentPrecision());
    }
}
