// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class Bgra4444Tests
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
        Bgra4444 pixel = new(packed);

        Assert.Equal(packed, pixel.PackedValue);
    }

    /// <summary>
    /// Tests the equality operators for equality.
    /// </summary>
    [Fact]
    public void AreEqual()
    {
        Bgra4444 color1 = default;
        Bgra4444 color2 = TestPixel<Bgra4444>.FromNative(new Vector4(0.0f));
        Bgra4444 color3 = TestPixel<Bgra4444>.FromNative(new Vector4(1.0f, 0.0f, 1.0f, 1.0f));
        Bgra4444 color4 = new(color3.PackedValue);

        Assert.Equal(color1, color2);
        Assert.Equal(color3, color4);
    }

    /// <summary>
    /// Tests the equality operators for inequality.
    /// </summary>
    [Fact]
    public void AreNotEqual()
    {
        Bgra4444 color1 = TestPixel<Bgra4444>.FromNative(new Vector4(0.0f, 0.0f, 0.0f, 0.0f));
        Bgra4444 color2 = TestPixel<Bgra4444>.FromNative(new Vector4(1.0f));
        Bgra4444 color3 = TestPixel<Bgra4444>.FromNative(new Vector4(1.0f, 0.0f, 0.0f, 1.0f));
        Bgra4444 color4 = TestPixel<Bgra4444>.FromNative(new Vector4(1.0f, 1.0f, 0.0f, 1.0f));

        Assert.NotEqual(color1, color2);
        Assert.NotEqual(color3, color4);
    }

    [Fact]
    public void Bgra4444_PackedValue()
    {
        Assert.Equal(520, TestPixel<Bgra4444>.FromNative(new Vector4(0.1f, -0.3f, 0.5f, -0.7f)).PackedValue);
        Assert.Equal(0x0, TestPixel<Bgra4444>.FromNative(Vector4.Zero).PackedValue);
        Assert.Equal(0xFFFF, TestPixel<Bgra4444>.FromNative(Vector4.One).PackedValue);
        Assert.Equal(0x0F00, TestPixel<Bgra4444>.FromNative(Vector4.UnitX).PackedValue);
        Assert.Equal(0x00F0, TestPixel<Bgra4444>.FromNative(Vector4.UnitY).PackedValue);
        Assert.Equal(0x000F, TestPixel<Bgra4444>.FromNative(Vector4.UnitZ).PackedValue);
        Assert.Equal(0xF000, TestPixel<Bgra4444>.FromNative(Vector4.UnitW).PackedValue);
    }

    [Fact]
    public void Bgra4444_ToVector4()
    {
        Assert.Equal(
            Vector4.One,
            PixelOperations<Bgra4444>.Instance.ToVector4(Configuration.Default, TestPixel<Bgra4444>.FromNative(Vector4.One), PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.Zero,
            PixelOperations<Bgra4444>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Bgra4444>.FromNative(Vector4.Zero),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitX,
            PixelOperations<Bgra4444>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Bgra4444>.FromNative(Vector4.UnitX),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitY,
            PixelOperations<Bgra4444>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Bgra4444>.FromNative(Vector4.UnitY),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitZ,
            PixelOperations<Bgra4444>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Bgra4444>.FromNative(Vector4.UnitZ),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitW,
            PixelOperations<Bgra4444>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Bgra4444>.FromNative(Vector4.UnitW),
                PixelVectorRepresentation.Native));
    }

    [Fact]
    public void Bgra4444_ToNormalizedVector4()
    {
        // arrange
        Bgra4444 pixel = TestPixel<Bgra4444>.FromNative(Vector4.One);

        // act
        Vector4 actual = PixelOperations<Bgra4444>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(1, actual.X);
        Assert.Equal(1, actual.Y);
        Assert.Equal(1, actual.Z);
        Assert.Equal(1, actual.W);
    }

    [Fact]
    public void Bgra4444_ToRgba32()
    {
        // arrange
        Bgra4444 pixel = TestPixel<Bgra4444>.FromNative(Vector4.One);
        Rgba32 expected = new(255, 255, 255, 255);

        // act
        Rgba32 actual = PixelOperations<Bgra4444>.Instance.To<Rgba32>(Configuration.Default, pixel);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Bgra4444_FromNormalizedVector4()
    {
        // arrange
        Vector4 scaled = PixelOperations<Bgra4444>.Instance.ToVector4(
            Configuration.Default,
            TestPixel<Bgra4444>.FromNative(Vector4.One),
            PixelVectorRepresentation.Normalized);

        const int expected = 0xFFFF;

        // act
        Bgra4444 pixel = PixelOperations<Bgra4444>.Instance.FromVector4(Configuration.Default, scaled, PixelVectorRepresentation.Normalized);
        ushort actual = pixel.PackedValue;

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Bgra4444_FromBgra5551()
    {
        // arrange
        const ushort expected = ushort.MaxValue;

        // act
        Bgra4444 pixel = PixelOperations<Bgra4444>.Instance.From(Configuration.Default, new Bgra5551(ushort.MaxValue));

        // assert
        Assert.Equal(expected, pixel.PackedValue);
    }

    [Fact]
    public void Bgra4444_FromArgb32()
    {
        // arrange
        const ushort expectedPackedValue = ushort.MaxValue;

        // act
        Bgra4444 pixel = PixelOperations<Bgra4444>.Instance.From(Configuration.Default, new Argb32(255, 255, 255, 255));

        // assert
        Assert.Equal(expectedPackedValue, pixel.PackedValue);
    }

    [Fact]
    public void Bgra4444_FromRgba32()
    {
        // arrange
        const ushort expectedPackedValue1 = ushort.MaxValue;
        const ushort expectedPackedValue2 = 0xFF0F;

        // act
        Bgra4444 bgra1 = PixelOperations<Bgra4444>.Instance.From(Configuration.Default, new Rgba32(255, 255, 255, 255));
        Bgra4444 bgra2 = PixelOperations<Bgra4444>.Instance.From(Configuration.Default, new Rgba32(255, 0, 255, 255));

        // assert
        Assert.Equal(expectedPackedValue1, bgra1.PackedValue);
        Assert.Equal(expectedPackedValue2, bgra2.PackedValue);
    }

    [Fact]
    public void Bgra4444_FromRgb48()
    {
        // arrange
        const ushort expectedPackedValue = ushort.MaxValue;

        // act
        Bgra4444 pixel = PixelOperations<Bgra4444>.Instance.From(Configuration.Default, new Rgb48(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, pixel.PackedValue);
    }

    [Fact]
    public void Bgra4444_FromRgba64()
    {
        // arrange
        const ushort expectedPackedValue = ushort.MaxValue;

        // act
        Bgra4444 pixel = PixelOperations<Bgra4444>.Instance.From(
            Configuration.Default, new Rgba64(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue, ushort.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, pixel.PackedValue);
    }

    [Fact]
    public void Bgra4444_FromGrey16()
    {
        // arrange
        const ushort expectedPackedValue = ushort.MaxValue;

        // act
        Bgra4444 pixel = PixelOperations<Bgra4444>.Instance.From(Configuration.Default, new L16(ushort.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, pixel.PackedValue);
    }

    [Fact]
    public void Bgra4444_FromGrey8()
    {
        // arrange
        const ushort expectedPackedValue = ushort.MaxValue;

        // act
        Bgra4444 pixel = PixelOperations<Bgra4444>.Instance.From(Configuration.Default, new L8(byte.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, pixel.PackedValue);
    }

    [Fact]
    public void Bgra4444_FromBgr24()
    {
        // arrange
        const ushort expectedPackedValue = ushort.MaxValue;

        // act
        Bgra4444 pixel = PixelOperations<Bgra4444>.Instance.From(Configuration.Default, new Bgr24(byte.MaxValue, byte.MaxValue, byte.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, pixel.PackedValue);
    }

    [Fact]
    public void Bgra4444_FromRgb24()
    {
        // arrange
        const ushort expectedPackedValue = ushort.MaxValue;

        // act
        Bgra4444 pixel = PixelOperations<Bgra4444>.Instance.From(Configuration.Default, new Rgb24(byte.MaxValue, byte.MaxValue, byte.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, pixel.PackedValue);
    }

    [Fact]
    public void Bgra4444_Clamping()
    {
        Assert.Equal(
            Vector4.Zero,
            PixelOperations<Bgra4444>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Bgra4444>.FromNative(Vector4.One * -1234.0f),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.One,
            PixelOperations<Bgra4444>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Bgra4444>.FromNative(Vector4.One * 1234.0f),
                PixelVectorRepresentation.Native));
    }

    [Fact]
    public void Bgra4444_PixelInformation()
    {
        PixelTypeInfo info = Bgra4444.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<Bgra4444>() * 8, info.BitsPerPixel);
        Assert.Equal(PixelAlphaRepresentation.Unassociated, info.AlphaRepresentation);
        Assert.Equal(PixelColorType.BGR | PixelColorType.Alpha, info.ColorType);
        Assert.Equal(PixelColorRange.Sdr, info.ColorRange);

        PixelComponentInfo componentInfo = info.ComponentInfo.Value;
        Assert.Equal(4, componentInfo.ComponentCount);
        Assert.Equal(0, componentInfo.Padding);
        Assert.Equal(4, componentInfo.GetComponentPrecision(0));
        Assert.Equal(4, componentInfo.GetComponentPrecision(1));
        Assert.Equal(4, componentInfo.GetComponentPrecision(2));
        Assert.Equal(4, componentInfo.GetComponentPrecision(3));
        Assert.Equal(4, componentInfo.GetMaximumComponentPrecision());
    }
}
