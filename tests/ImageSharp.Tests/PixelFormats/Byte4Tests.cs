// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class Byte4Tests
{
    /// <summary>
    /// Verifies that packed construction retains every stored bit without numeric conversion.
    /// </summary>
    [Theory]
    [InlineData(0U)]
    [InlineData(uint.MaxValue)]
    [InlineData(0xA17E_80FDU)]
    public void Constructor_FromPackedValue(uint packed)
    {
        Byte4 pixel = new(packed);

        Assert.Equal(packed, pixel.PackedValue);
    }

    /// <summary>
    /// Tests the equality operators for equality.
    /// </summary>
    [Fact]
    public void AreEqual()
    {
        Byte4 color1 = default;
        Byte4 color2 = TestPixel<Byte4>.FromNative(new Vector4(0f));
        Byte4 color3 = TestPixel<Byte4>.FromNative(new Vector4(1f, 0f, 1f, 1f));
        Byte4 color4 = new(color3.PackedValue);

        Assert.Equal(color1, color2);
        Assert.Equal(color3, color4);
    }

    /// <summary>
    /// Tests the equality operators for inequality.
    /// </summary>
    [Fact]
    public void AreNotEqual()
    {
        Byte4 color1 = TestPixel<Byte4>.FromNative(new Vector4(0f, 0f, 0f, 0f));
        Byte4 color2 = TestPixel<Byte4>.FromNative(new Vector4(1f));
        Byte4 color3 = TestPixel<Byte4>.FromNative(new Vector4(1f, 0f, 0f, 1f));
        Byte4 color4 = TestPixel<Byte4>.FromNative(new Vector4(1f, 1f, 0f, 1f));

        Assert.NotEqual(color1, color2);
        Assert.NotEqual(color3, color4);
    }

    [Fact]
    public void Byte4_PackedValue()
    {
        Assert.Equal(128U, TestPixel<Byte4>.FromNative(new Vector4(127.5f, -12.3f, 0.5f, -0.7f)).PackedValue);
        Assert.Equal(0x1a7b362dU, TestPixel<Byte4>.FromNative(new Vector4(0x2d, 0x36, 0x7b, 0x1a)).PackedValue);
        Assert.Equal(0x0U, TestPixel<Byte4>.FromNative(Vector4.Zero).PackedValue);
        Assert.Equal(0xFFFFFFFF, TestPixel<Byte4>.FromNative(Vector4.One * 255).PackedValue);
    }

    [Fact]
    public void Byte4_ToVector4()
    {
        Assert.Equal(
            Vector4.One * 255,
            PixelOperations<Byte4>.Instance.ToVector4(Configuration.Default, TestPixel<Byte4>.FromNative(Vector4.One * 255), PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.Zero,
            PixelOperations<Byte4>.Instance.ToVector4(Configuration.Default, TestPixel<Byte4>.FromNative(Vector4.Zero), PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitX * 255,
            PixelOperations<Byte4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Byte4>.FromNative(Vector4.UnitX * 255),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitY * 255,
            PixelOperations<Byte4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Byte4>.FromNative(Vector4.UnitY * 255),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitZ * 255,
            PixelOperations<Byte4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Byte4>.FromNative(Vector4.UnitZ * 255),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitW * 255,
            PixelOperations<Byte4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Byte4>.FromNative(Vector4.UnitW * 255),
                PixelVectorRepresentation.Native));
    }

    [Fact]
    public void Byte4_ToNormalizedVector4()
    {
        // arrange
        Byte4 pixel = TestPixel<Byte4>.FromNative(Vector4.One * 255);

        // act
        Vector4 actual = PixelOperations<Byte4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(1, actual.X);
        Assert.Equal(1, actual.Y);
        Assert.Equal(1, actual.Z);
        Assert.Equal(1, actual.W);
    }

    [Fact]
    public void Byte4_ToRgba32()
    {
        // arrange
        Byte4 pixel = TestPixel<Byte4>.FromNative(new Vector4(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue));
        Rgba32 expected = new(255, 255, 255, 255);

        // act
        Rgba32 actual = PixelOperations<Byte4>.Instance.To<Rgba32>(Configuration.Default, pixel);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Byte4_FromNormalizedVector4()
    {
        // arrange
        Vector4 scaled = PixelOperations<Byte4>.Instance.ToVector4(
            Configuration.Default,
            TestPixel<Byte4>.FromNative(Vector4.One * 255),
            PixelVectorRepresentation.Normalized);

        const uint expected = 0xFFFFFFFF;

        // act
        Byte4 pixel = PixelOperations<Byte4>.Instance.FromVector4(Configuration.Default, scaled, PixelVectorRepresentation.Normalized);
        uint actual = pixel.PackedValue;

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Byte4_FromArgb32()
    {
        // arrange
        const uint expectedPackedValue = uint.MaxValue;

        // act
        Byte4 pixel = PixelOperations<Byte4>.Instance.From(Configuration.Default, new Argb32(255, 255, 255, 255));

        // assert
        Assert.Equal(expectedPackedValue, pixel.PackedValue);
    }

    [Fact]
    public void Byte4_FromBgr24()
    {
        // arrange
        const uint expectedPackedValue = uint.MaxValue;

        // act
        Byte4 pixel = PixelOperations<Byte4>.Instance.From(Configuration.Default, new Bgr24(byte.MaxValue, byte.MaxValue, byte.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, pixel.PackedValue);
    }

    [Fact]
    public void Byte4_FromGrey8()
    {
        // arrange
        const uint expectedPackedValue = uint.MaxValue;

        // act
        Byte4 pixel = PixelOperations<Byte4>.Instance.From(Configuration.Default, new L8(byte.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, pixel.PackedValue);
    }

    [Fact]
    public void Byte4_FromGrey16()
    {
        // arrange
        const uint expectedPackedValue = uint.MaxValue;

        // act
        Byte4 pixel = PixelOperations<Byte4>.Instance.From(Configuration.Default, new L16(ushort.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, pixel.PackedValue);
    }

    [Fact]
    public void Byte4_FromRgb24()
    {
        // arrange
        const uint expectedPackedValue = uint.MaxValue;

        // act
        Byte4 pixel = PixelOperations<Byte4>.Instance.From(Configuration.Default, new Rgb24(byte.MaxValue, byte.MaxValue, byte.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, pixel.PackedValue);
    }

    [Fact]
    public void Byte4_FromBgra5551()
    {
        // arrange
        const uint expected = 0xFFFFFFFF;

        // act
        Byte4 pixel = PixelOperations<Byte4>.Instance.From(Configuration.Default, new Bgra5551(ushort.MaxValue));

        // assert
        Assert.Equal(expected, pixel.PackedValue);
    }

    [Fact]
    public void Byte4_FromRgba32()
    {
        // arrange
        const uint expectedPackedValue1 = uint.MaxValue;

        // act
        Byte4 pixel = PixelOperations<Byte4>.Instance.From(Configuration.Default, new Rgba32(255, 255, 255, 255));

        // assert
        Assert.Equal(expectedPackedValue1, pixel.PackedValue);
    }

    [Fact]
    public void Byte4_FromRgb48()
    {
        // arrange
        const uint expectedPackedValue = uint.MaxValue;

        // act
        Byte4 pixel = PixelOperations<Byte4>.Instance.From(Configuration.Default, new Rgb48(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, pixel.PackedValue);
    }

    [Fact]
    public void Byte4_FromRgba64()
    {
        // arrange
        const uint expectedPackedValue = uint.MaxValue;

        // act
        Byte4 pixel
            = PixelOperations<Byte4>.Instance.From(
                Configuration.Default,
                new Rgba64(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue, ushort.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, pixel.PackedValue);
    }

    [Fact]
    public void Byte4_Clamping()
    {
        Assert.Equal(
            Vector4.Zero,
            PixelOperations<Byte4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Byte4>.FromNative(Vector4.One * -1234.0f),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.One * 255,
            PixelOperations<Byte4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Byte4>.FromNative(Vector4.One * 1234.0f),
                PixelVectorRepresentation.Native));
    }

    [Fact]
    public void Byte4_PixelInformation()
    {
        PixelTypeInfo info = Byte4.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<Byte4>() * 8, info.BitsPerPixel);
        Assert.Equal(PixelAlphaRepresentation.Unassociated, info.AlphaRepresentation);
        Assert.Equal(PixelColorType.RGB | PixelColorType.Alpha, info.ColorType);
        Assert.Equal(PixelColorRange.Sdr, info.ColorRange);

        PixelComponentInfo componentInfo = info.ComponentInfo.Value;
        Assert.Equal(4, componentInfo.ComponentCount);
        Assert.Equal(0, componentInfo.Padding);
        Assert.Equal(8, componentInfo.GetComponentPrecision(0));
        Assert.Equal(8, componentInfo.GetComponentPrecision(1));
        Assert.Equal(8, componentInfo.GetComponentPrecision(2));
        Assert.Equal(8, componentInfo.GetComponentPrecision(3));
        Assert.Equal(8, componentInfo.GetMaximumComponentPrecision());
    }
}
