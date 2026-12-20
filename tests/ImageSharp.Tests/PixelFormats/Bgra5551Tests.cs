// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class Bgra5551Tests
{
    /// <summary>
    /// Verifies that packed construction retains every stored bit without numeric conversion.
    /// </summary>
    [Theory]
    [InlineData((ushort)0)]
    [InlineData(ushort.MaxValue)]
    [InlineData((ushort)0xA53C)]
    public void Constructor_FromPackedValue(ushort packed)
    {
        Bgra5551 pixel = new(packed);

        Assert.Equal(packed, pixel.PackedValue);
    }

    /// <summary>
    /// Tests the equality operators for equality.
    /// </summary>
    [Fact]
    public void AreEqual()
    {
        Bgra5551 color1 = default;
        Bgra5551 color2 = TestPixel<Bgra5551>.FromNative(new Vector4(0.0f));
        Bgra5551 color3 = TestPixel<Bgra5551>.FromNative(new Vector4(1f, 0.0f, 0.0f, 1f));
        Bgra5551 color4 = new(color3.PackedValue);

        Assert.Equal(color1, color2);
        Assert.Equal(color3, color4);
    }

    /// <summary>
    /// Tests the equality operators for inequality.
    /// </summary>
    [Fact]
    public void AreNotEqual()
    {
        Bgra5551 color1 = TestPixel<Bgra5551>.FromNative(new Vector4(0.0f, 0.0f, 0.0f, 0.0f));
        Bgra5551 color2 = TestPixel<Bgra5551>.FromNative(new Vector4(1f));
        Bgra5551 color3 = TestPixel<Bgra5551>.FromNative(new Vector4(1f, 0.0f, 0.0f, 1f));
        Bgra5551 color4 = TestPixel<Bgra5551>.FromNative(new Vector4(1f, 1f, 0.0f, 1f));

        Assert.NotEqual(color1, color2);
        Assert.NotEqual(color3, color4);
    }

    [Fact]
    public void Bgra5551_PackedValue()
    {
        const float x = 0x1a;
        const float y = 0x16;
        const float z = 0xd;
        const float w = 0x1;
        Assert.Equal(0xeacd, TestPixel<Bgra5551>.FromNative(new Vector4(x / 0x1f, y / 0x1f, z / 0x1f, w)).PackedValue);
        Assert.Equal(3088, TestPixel<Bgra5551>.FromNative(new Vector4(0.1f, -0.3f, 0.5f, -0.7f)).PackedValue);

        Assert.Equal(0xFFFF, TestPixel<Bgra5551>.FromNative(Vector4.One).PackedValue);
        Assert.Equal(0x7C00, TestPixel<Bgra5551>.FromNative(Vector4.UnitX).PackedValue);
        Assert.Equal(0x03E0, TestPixel<Bgra5551>.FromNative(Vector4.UnitY).PackedValue);
        Assert.Equal(0x001F, TestPixel<Bgra5551>.FromNative(Vector4.UnitZ).PackedValue);
        Assert.Equal(0x8000, TestPixel<Bgra5551>.FromNative(Vector4.UnitW).PackedValue);

        // Test the limits.
        Assert.Equal(0x0, TestPixel<Bgra5551>.FromNative(Vector4.Zero).PackedValue);
        Assert.Equal(0xFFFF, TestPixel<Bgra5551>.FromNative(Vector4.One).PackedValue);
    }

    [Fact]
    public void Bgra5551_ToVector4()
    {
        Assert.Equal(
            Vector4.Zero,
            PixelOperations<Bgra5551>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Bgra5551>.FromNative(Vector4.Zero),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.One,
            PixelOperations<Bgra5551>.Instance.ToVector4(Configuration.Default, TestPixel<Bgra5551>.FromNative(Vector4.One), PixelVectorRepresentation.Native));
    }

    [Fact]
    public void Bgra5551_ToNormalizedVector4()
    {
        // arrange
        Bgra5551 pixel = TestPixel<Bgra5551>.FromNative(Vector4.One);

        // act
        Vector4 actual = PixelOperations<Bgra5551>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(1, actual.X);
        Assert.Equal(1, actual.Y);
        Assert.Equal(1, actual.Z);
        Assert.Equal(1, actual.W);
    }

    [Fact]
    public void Bgra5551_ToRgba32()
    {
        // arrange
        Bgra5551 pixel = TestPixel<Bgra5551>.FromNative(Vector4.One);
        Rgba32 expected = new(255, 255, 255, 255);

        // act
        Rgba32 actual = PixelOperations<Bgra5551>.Instance.To<Rgba32>(Configuration.Default, pixel);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Bgra5551_FromNormalizedVector4()
    {
        // arrange
        Vector4 scaled = PixelOperations<Bgra5551>.Instance.ToVector4(
            Configuration.Default,
            TestPixel<Bgra5551>.FromNative(Vector4.One),
            PixelVectorRepresentation.Normalized);

        const int expected = 0xFFFF;

        // act
        Bgra5551 pixel = PixelOperations<Bgra5551>.Instance.FromVector4(Configuration.Default, scaled, PixelVectorRepresentation.Normalized);
        ushort actual = pixel.PackedValue;

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Bgra5551_FromBgra5551()
    {
        // arrange
        Bgra5551 expected = TestPixel<Bgra5551>.FromNative(new Vector4(1f, 0.0f, 1f, 1f));

        // act
        Bgra5551 pixel = PixelOperations<Bgra5551>.Instance.From(Configuration.Default, expected);
        Bgra5551 actual = PixelOperations<Bgra5551>.Instance.From(Configuration.Default, pixel);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Bgra5551_FromRgba32()
    {
        // arrange
        const ushort expectedPackedValue1 = ushort.MaxValue;
        const ushort expectedPackedValue2 = 0xFC1F;

        // act
        Bgra5551 bgra1 = PixelOperations<Bgra5551>.Instance.From(Configuration.Default, new Rgba32(255, 255, 255, 255));
        Bgra5551 bgra2 = PixelOperations<Bgra5551>.Instance.From(Configuration.Default, new Rgba32(255, 0, 255, 255));

        // assert
        Assert.Equal(expectedPackedValue1, bgra1.PackedValue);
        Assert.Equal(expectedPackedValue2, bgra2.PackedValue);
    }

    [Fact]
    public void Bgra5551_FromBgra32()
    {
        // arrange
        const ushort expectedPackedValue1 = ushort.MaxValue;
        const ushort expectedPackedValue2 = 0xFC1F;

        // act
        Bgra5551 bgra1 = PixelOperations<Bgra5551>.Instance.From(Configuration.Default, new Bgra32(255, 255, 255, 255));
        Bgra5551 bgra2 = PixelOperations<Bgra5551>.Instance.From(Configuration.Default, new Bgra32(255, 0, 255, 255));

        // assert
        Assert.Equal(expectedPackedValue1, bgra1.PackedValue);
        Assert.Equal(expectedPackedValue2, bgra2.PackedValue);
    }

    [Fact]
    public void Bgra5551_FromArgb32()
    {
        // arrange
        const ushort expectedPackedValue = ushort.MaxValue;

        // act
        Bgra5551 pixel = PixelOperations<Bgra5551>.Instance.From(Configuration.Default, new Argb32(255, 255, 255, 255));

        // assert
        Assert.Equal(expectedPackedValue, pixel.PackedValue);
    }

    [Fact]
    public void Bgra5551_FromRgb48()
    {
        // arrange
        const ushort expectedPackedValue = ushort.MaxValue;

        // act
        Bgra5551 pixel = PixelOperations<Bgra5551>.Instance.From(Configuration.Default, new Rgb48(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, pixel.PackedValue);
    }

    [Fact]
    public void Bgra5551_FromRgba64()
    {
        // arrange
        const ushort expectedPackedValue = ushort.MaxValue;

        // act
        Bgra5551 pixel = PixelOperations<Bgra5551>.Instance.From(
            Configuration.Default, new Rgba64(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue, ushort.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, pixel.PackedValue);
    }

    [Fact]
    public void Bgra5551_FromGrey16()
    {
        // arrange
        const ushort expectedPackedValue = ushort.MaxValue;

        // act
        Bgra5551 pixel = PixelOperations<Bgra5551>.Instance.From(Configuration.Default, new L16(ushort.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, pixel.PackedValue);
    }

    [Fact]
    public void Bgra5551_FromGrey8()
    {
        // arrange
        const ushort expectedPackedValue = ushort.MaxValue;

        // act
        Bgra5551 pixel = PixelOperations<Bgra5551>.Instance.From(Configuration.Default, new L8(byte.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, pixel.PackedValue);
    }

    [Fact]
    public void Bgra5551_FromBgr24()
    {
        // arrange
        const ushort expectedPackedValue = ushort.MaxValue;

        // act
        Bgra5551 pixel = PixelOperations<Bgra5551>.Instance.From(Configuration.Default, new Bgr24(byte.MaxValue, byte.MaxValue, byte.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, pixel.PackedValue);
    }

    [Fact]
    public void Bgra5551_FromRgb24()
    {
        // arrange
        const ushort expectedPackedValue = ushort.MaxValue;

        // act
        Bgra5551 pixel = PixelOperations<Bgra5551>.Instance.From(Configuration.Default, new Rgb24(byte.MaxValue, byte.MaxValue, byte.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, pixel.PackedValue);
    }

    [Fact]
    public void Bgra5551_Clamping()
    {
        Assert.Equal(
            Vector4.Zero,
            PixelOperations<Bgra5551>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Bgra5551>.FromNative(Vector4.One * -1234.0f),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.One,
            PixelOperations<Bgra5551>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Bgra5551>.FromNative(Vector4.One * 1234.0f),
                PixelVectorRepresentation.Native));
    }

    [Fact]
    public void Bgra5551_PixelInformation()
    {
        PixelTypeInfo info = Bgra5551.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<Bgra5551>() * 8, info.BitsPerPixel);
        Assert.Equal(PixelAlphaRepresentation.Unassociated, info.AlphaRepresentation);
        Assert.Equal(PixelColorType.BGR | PixelColorType.Alpha, info.ColorType);
        Assert.Equal(PixelColorRange.Sdr, info.ColorRange);

        PixelComponentInfo componentInfo = info.ComponentInfo.Value;
        Assert.Equal(4, componentInfo.ComponentCount);
        Assert.Equal(0, componentInfo.Padding);
        Assert.Equal(5, componentInfo.GetComponentPrecision(0));
        Assert.Equal(5, componentInfo.GetComponentPrecision(1));
        Assert.Equal(5, componentInfo.GetComponentPrecision(2));
        Assert.Equal(1, componentInfo.GetComponentPrecision(3));
        Assert.Equal(5, componentInfo.GetMaximumComponentPrecision());
    }
}
