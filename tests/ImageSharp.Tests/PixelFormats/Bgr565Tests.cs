// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class Bgr565Tests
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
        Bgr565 pixel = new(packed);

        Assert.Equal(packed, pixel.PackedValue);
    }

    /// <summary>
    /// Tests the equality operators for equality.
    /// </summary>
    [Fact]
    public void AreEqual()
    {
        Bgr565 color1 = default;
        Bgr565 color2 = TestPixel<Bgr565>.FromNative(new Vector4(new Vector3(0.0f), 1F));
        Bgr565 color3 = TestPixel<Bgr565>.FromNative(new Vector4(new Vector3(1.0f, 0.0f, 1.0f), 1F));
        Bgr565 color4 = new(color3.PackedValue);

        Assert.Equal(color1, color2);
        Assert.Equal(color3, color4);
    }

    /// <summary>
    /// Tests the equality operators for inequality.
    /// </summary>
    [Fact]
    public void AreNotEqual()
    {
        Bgr565 color1 = TestPixel<Bgr565>.FromNative(new Vector4(0.0f, 0.0f, 0.0f, 1F));
        Bgr565 color2 = TestPixel<Bgr565>.FromNative(new Vector4(new Vector3(1.0f), 1F));
        Bgr565 color3 = TestPixel<Bgr565>.FromNative(new Vector4(new Vector3(1.0f, 0.0f, 0.0f), 1F));
        Bgr565 color4 = TestPixel<Bgr565>.FromNative(new Vector4(1.0f, 1.0f, 0.0f, 1F));

        Assert.NotEqual(color1, color2);
        Assert.NotEqual(color3, color4);
    }

    [Fact]
    public void Bgr565_PackedValue()
    {
        Assert.Equal(6160, TestPixel<Bgr565>.FromNative(new Vector4(0.1F, -0.3F, 0.5F, 1F)).PackedValue);
        Assert.Equal(0x0, TestPixel<Bgr565>.FromNative(new Vector4(Vector3.Zero, 1F)).PackedValue);
        Assert.Equal(0xFFFF, TestPixel<Bgr565>.FromNative(new Vector4(Vector3.One, 1F)).PackedValue);

        // Make sure the swizzle is correct.
        Assert.Equal(0xF800, TestPixel<Bgr565>.FromNative(new Vector4(Vector3.UnitX, 1F)).PackedValue);
        Assert.Equal(0x07E0, TestPixel<Bgr565>.FromNative(new Vector4(Vector3.UnitY, 1F)).PackedValue);
        Assert.Equal(0x001F, TestPixel<Bgr565>.FromNative(new Vector4(Vector3.UnitZ, 1F)).PackedValue);
    }

    [Fact]
    public void Bgr565_ToVector4()
    {
        PixelOperations<Bgr565> ops = PixelOperations<Bgr565>.Instance;
        const PixelVectorRepresentation mode = PixelVectorRepresentation.Native;
        Assert.Equal(Vector4.One, ops.ToVector4(Configuration.Default, new Bgr565(0xFFFF), mode));
        Assert.Equal(Vector4.UnitW, ops.ToVector4(Configuration.Default, new Bgr565(0), mode));
        Assert.Equal(new Vector4(1F, 0F, 0F, 1F), ops.ToVector4(Configuration.Default, new Bgr565(0xF800), mode));
        Assert.Equal(new Vector4(0F, 1F, 0F, 1F), ops.ToVector4(Configuration.Default, new Bgr565(0x07E0), mode));
        Assert.Equal(new Vector4(0F, 0F, 1F, 1F), ops.ToVector4(Configuration.Default, new Bgr565(0x001F), mode));
    }

    [Fact]
    public void Bgr565_ToNormalizedVector4()
    {
        // arrange
        Bgr565 bgr = TestPixel<Bgr565>.FromNative(new Vector4(Vector3.One, 1F));

        // act
        Vector4 actual = PixelOperations<Bgr565>.Instance.ToVector4(Configuration.Default, bgr, PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(1, actual.X);
        Assert.Equal(1, actual.Y);
        Assert.Equal(1, actual.Z);
        Assert.Equal(1, actual.W);
    }

    [Fact]
    public void Bgr565_FromNormalizedVector4()
    {
        // arrange
        Vector4 scaled = PixelOperations<Bgr565>.Instance.ToVector4(
            Configuration.Default,
            TestPixel<Bgr565>.FromNative(new Vector4(Vector3.One, 1F)),
            PixelVectorRepresentation.Normalized);

        const int expected = 0xFFFF;

        // act
        Bgr565 pixel = PixelOperations<Bgr565>.Instance.FromVector4(Configuration.Default, scaled, PixelVectorRepresentation.Normalized);
        ushort actual = pixel.PackedValue;

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Bgr565_FromBgra5551()
    {
        // arrange
        const ushort expected = ushort.MaxValue;

        // act
        Bgr565 bgr = PixelOperations<Bgr565>.Instance.From(Configuration.Default, new Bgra5551(ushort.MaxValue));

        // assert
        Assert.Equal(expected, bgr.PackedValue);
    }

    [Fact]
    public void Bgr565_FromArgb32()
    {
        // arrange
        const ushort expected1 = ushort.MaxValue;
        const ushort expected2 = ushort.MaxValue;

        // act
        Bgr565 bgr1 = PixelOperations<Bgr565>.Instance.From(Configuration.Default, new Argb32(255, 255, 255, 255));
        Bgr565 bgr2 = PixelOperations<Bgr565>.Instance.From(Configuration.Default, new Argb32(255, 255, 255, 0));

        // assert
        Assert.Equal(expected1, bgr1.PackedValue);
        Assert.Equal(expected2, bgr2.PackedValue);
    }

    [Fact]
    public void Bgr565_FromRgba32()
    {
        // arrange
        const ushort expected1 = ushort.MaxValue;
        const ushort expected2 = ushort.MaxValue;

        // act
        Bgr565 bgr1 = PixelOperations<Bgr565>.Instance.From(Configuration.Default, new Rgba32(255, 255, 255, 255));
        Bgr565 bgr2 = PixelOperations<Bgr565>.Instance.From(Configuration.Default, new Rgba32(255, 255, 255, 0));

        // assert
        Assert.Equal(expected1, bgr1.PackedValue);
        Assert.Equal(expected2, bgr2.PackedValue);
    }

    [Fact]
    public void Bgr565_ToRgba32()
    {
        // arrange
        Bgr565 pixel = TestPixel<Bgr565>.FromNative(new Vector4(Vector3.One, 1F));
        Rgba32 expected = new(255, 255, 255, 255);

        // act
        Rgba32 actual = PixelOperations<Bgr565>.Instance.To<Rgba32>(Configuration.Default, pixel);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Bgra565_FromRgb48()
    {
        // arrange
        const ushort expectedPackedValue = ushort.MaxValue;

        // act
        Bgr565 bgr = PixelOperations<Bgr565>.Instance.From(Configuration.Default, new Rgb48(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, bgr.PackedValue);
    }

    [Fact]
    public void Bgra565_FromRgba64()
    {
        // arrange
        const ushort expectedPackedValue = ushort.MaxValue;

        // act
        Bgr565 bgr = PixelOperations<Bgr565>.Instance.From(
            Configuration.Default, new Rgba64(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue, ushort.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, bgr.PackedValue);
    }

    [Fact]
    public void Bgr565_FromBgr24()
    {
        // arrange
        const ushort expected = ushort.MaxValue;

        // act
        Bgr565 bgr = PixelOperations<Bgr565>.Instance.From(Configuration.Default, new Bgr24(byte.MaxValue, byte.MaxValue, byte.MaxValue));

        // assert
        Assert.Equal(expected, bgr.PackedValue);
    }

    [Fact]
    public void Bgr565_FromRgb24()
    {
        // arrange
        const ushort expected = ushort.MaxValue;

        // act
        Bgr565 bgr = PixelOperations<Bgr565>.Instance.From(Configuration.Default, new Rgb24(byte.MaxValue, byte.MaxValue, byte.MaxValue));

        // assert
        Assert.Equal(expected, bgr.PackedValue);
    }

    [Fact]
    public void Bgr565_FromGrey8()
    {
        // arrange
        const ushort expected = ushort.MaxValue;

        // act
        Bgr565 bgr = PixelOperations<Bgr565>.Instance.From(Configuration.Default, new L8(byte.MaxValue));

        // assert
        Assert.Equal(expected, bgr.PackedValue);
    }

    [Fact]
    public void Bgr565_FromGrey16()
    {
        // arrange
        const ushort expected = ushort.MaxValue;

        // act
        Bgr565 bgr = PixelOperations<Bgr565>.Instance.From(Configuration.Default, new L16(ushort.MaxValue));

        // assert
        Assert.Equal(expected, bgr.PackedValue);
    }

    [Fact]
    public void Bgr565_Clamping()
    {
        Assert.Equal(
            Vector4.UnitW,
            PixelOperations<Bgr565>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Bgr565>.FromNative(new Vector4(Vector3.One * -1234F, 1F)),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.One,
            PixelOperations<Bgr565>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Bgr565>.FromNative(new Vector4(Vector3.One * 1234F, 1F)),
                PixelVectorRepresentation.Native));

        Vector4 value = new(float.NaN, float.PositiveInfinity, float.NegativeInfinity, 1F);
        Assert.Equal(
            (ushort)0x07E0,
            PixelOperations<Bgr565>.Instance.FromVector4(Configuration.Default, value, PixelVectorRepresentation.Normalized).PackedValue);
    }

    [Fact]
    public void Bgr565_PixelInformation()
    {
        PixelTypeInfo info = Bgr565.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<Bgr565>() * 8, info.BitsPerPixel);
        Assert.Equal(PixelAlphaRepresentation.None, info.AlphaRepresentation);
        Assert.Equal(PixelColorType.BGR, info.ColorType);
        Assert.Equal(PixelColorRange.Sdr, info.ColorRange);

        PixelComponentInfo componentInfo = info.ComponentInfo.Value;
        Assert.Equal(3, componentInfo.ComponentCount);
        Assert.Equal(0, componentInfo.Padding);
        Assert.Equal(5, componentInfo.GetComponentPrecision(0));
        Assert.Equal(6, componentInfo.GetComponentPrecision(1));
        Assert.Equal(5, componentInfo.GetComponentPrecision(2));
        Assert.Equal(6, componentInfo.GetMaximumComponentPrecision());
    }
}
