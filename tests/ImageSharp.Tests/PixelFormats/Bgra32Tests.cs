// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class Bgra32Tests
{
    /// <summary>
    /// Verifies that packed construction retains the stored bits and BGRA byte order.
    /// </summary>
    [Theory]
    [InlineData(0U)]
    [InlineData(uint.MaxValue)]
    [InlineData(0xA1B2_C3D4U)]
    public void Constructor_FromPackedValue(uint packed)
    {
        Bgra32 pixel = new(packed);
        byte[] bytes = BitConverter.GetBytes(packed);

        Assert.Equal(packed, pixel.PackedValue);
        Assert.Equal(bytes[0], pixel.B);
        Assert.Equal(bytes[1], pixel.G);
        Assert.Equal(bytes[2], pixel.R);
        Assert.Equal(bytes[3], pixel.A);
    }

    /// <summary>
    /// Checks the byte values for fractional and out-of-range components.
    /// </summary>
    [Theory]
    [InlineData(1F, 0.1F, 0.133F, 0.5F, 255, 26, 34, 128)]
    [InlineData(-1F, 2F, float.NaN, float.PositiveInfinity, 0, 255, 0, 255)]
    public void FromVector4_ClampsAndRoundsComponents(float r, float g, float b, float a, byte expectedR, byte expectedG, byte expectedB, byte expectedA)
    {
        Bgra32 pixel = PixelOperations<Bgra32>.Instance.FromVector4WithoutCompanding(
            Configuration.Default,
            new Vector4(r, g, b, a),
            PixelVectorRepresentation.Normalized);

        Assert.Equal(new Bgra32(expectedR, expectedG, expectedB, expectedA), pixel);
    }

    /// <summary>
    /// Tests the equality operators for equality.
    /// </summary>
    [Fact]
    public void AreEqual()
    {
        Bgra32 color1 = new(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue);
        Bgra32 color2 = new(byte.MaxValue, byte.MaxValue, byte.MaxValue);

        Assert.Equal(color1, color2);
    }

    /// <summary>
    /// Tests the equality operators for inequality.
    /// </summary>
    [Fact]
    public void AreNotEqual()
    {
        Bgra32 color1 = new(0, 0, byte.MaxValue, byte.MaxValue);
        Bgra32 color2 = new(byte.MaxValue, byte.MaxValue, byte.MaxValue);

        Assert.NotEqual(color1, color2);
    }

    public static readonly TheoryData<byte, byte, byte, byte> ColorData =
        new()
        {
            { 1, 2, 3, 4 },
            { 4, 5, 6, 7 },
            { 0, 255, 42, 0 },
            { 1, 2, 3, 255 }
        };

    [Theory]
    [MemberData(nameof(ColorData))]
    public void Constructor(byte b, byte g, byte r, byte a)
    {
        Bgra32 p = new(r, g, b, a);

        Assert.Equal(r, p.R);
        Assert.Equal(g, p.G);
        Assert.Equal(b, p.B);
        Assert.Equal(a, p.A);
    }

    [Fact]
    public unsafe void ByteLayoutIsSequentialBgra()
    {
        Bgra32 color = new(1, 2, 3, 4);
        byte* ptr = (byte*)&color;

        Assert.Equal(3, ptr[0]);
        Assert.Equal(2, ptr[1]);
        Assert.Equal(1, ptr[2]);
        Assert.Equal(4, ptr[3]);
    }

    [Theory]
    [MemberData(nameof(ColorData))]
    public void Equality_WhenTrue(byte b, byte g, byte r, byte a)
    {
        Bgra32 x = new(r, g, b, a);
        Bgra32 y = new(r, g, b, a);

        Assert.True(x.Equals(y));
        Assert.True(x.Equals((object)y));
        Assert.Equal(x.GetHashCode(), y.GetHashCode());
    }

    [Theory]
    [InlineData(1, 2, 3, 4, 1, 2, 3, 5)]
    [InlineData(0, 0, 255, 0, 0, 0, 244, 0)]
    [InlineData(0, 255, 0, 0, 0, 244, 0, 0)]
    [InlineData(1, 255, 0, 0, 0, 255, 0, 0)]
    public void Equality_WhenFalse(byte b1, byte g1, byte r1, byte a1, byte b2, byte g2, byte r2, byte a2)
    {
        Bgra32 x = new(r1, g1, b1, a1);
        Bgra32 y = new(r2, g2, b2, a2);

        Assert.False(x.Equals(y));
        Assert.False(x.Equals((object)y));
    }

    [Fact]
    public void FromRgba32()
    {
        Bgra32 bgra = PixelOperations<Bgra32>.Instance.From(Configuration.Default, new Rgba32(1, 2, 3, 4));

        Assert.Equal(1, bgra.R);
        Assert.Equal(2, bgra.G);
        Assert.Equal(3, bgra.B);
        Assert.Equal(4, bgra.A);
    }

    private static Vector4 Vec(byte r, byte g, byte b, byte a = 255) => new(
        r / 255f,
        g / 255f,
        b / 255f,
        a / 255f);

    [Fact]
    public void FromVector4()
    {
        Bgra32 c = PixelOperations<Bgra32>.Instance.FromVector4(Configuration.Default, Vec(1, 2, 3, 4), PixelVectorRepresentation.Native);

        Assert.Equal(1, c.R);
        Assert.Equal(2, c.G);
        Assert.Equal(3, c.B);
        Assert.Equal(4, c.A);
    }

    [Fact]
    public void ToVector4()
    {
        Bgra32 rgb = new(1, 2, 3, 4);

        Assert.Equal(Vec(1, 2, 3, 4), PixelOperations<Bgra32>.Instance.ToVector4(Configuration.Default, rgb, PixelVectorRepresentation.Native));
    }

    [Fact]
    public void Bgra32_FromBgra5551()
    {
        // arrange
        const uint expected = uint.MaxValue;

        // act
        Bgra32 bgra = PixelOperations<Bgra32>.Instance.From(Configuration.Default, new Bgra5551(ushort.MaxValue));

        // assert
        Assert.Equal(expected, bgra.PackedValue);
    }

    [Fact]
    public void Bgra32_PixelInformation()
    {
        PixelTypeInfo info = Bgra32.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<Bgra32>() * 8, info.BitsPerPixel);
        Assert.Equal(PixelAlphaRepresentation.Unassociated, info.AlphaRepresentation);
        Assert.Equal(PixelColorType.BGR | PixelColorType.Alpha, info.ColorType);
        Assert.Equal(PixelColorRange.Sdr, info.ColorRange);

        PixelComponentInfo componentInfo = info.ComponentInfo.Value;
        Assert.Equal(4, componentInfo.ComponentCount);
        Assert.Equal(0, componentInfo.Padding);
        Assert.Equal(PixelColorType.Blue, componentInfo.GetComponentType(0));
        Assert.Equal(PixelColorType.Green, componentInfo.GetComponentType(1));
        Assert.Equal(PixelColorType.Red, componentInfo.GetComponentType(2));
        Assert.Equal(PixelColorType.Alpha, componentInfo.GetComponentType(3));
        Assert.Equal(8, componentInfo.GetComponentPrecision(0));
        Assert.Equal(8, componentInfo.GetComponentPrecision(1));
        Assert.Equal(8, componentInfo.GetComponentPrecision(2));
        Assert.Equal(8, componentInfo.GetComponentPrecision(3));
        Assert.Equal(8, componentInfo.GetMaximumComponentPrecision());
    }
}
