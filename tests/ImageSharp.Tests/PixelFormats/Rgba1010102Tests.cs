// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class Rgba1010102Tests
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
        Rgba1010102 pixel = new(packed);

        Assert.Equal(packed, pixel.PackedValue);
    }

    /// <summary>
    /// Tests the equality operators for equality.
    /// </summary>
    [Fact]
    public void AreEqual()
    {
        Rgba1010102 color1 = default;
        Rgba1010102 color2 = TestPixel<Rgba1010102>.FromNative(new Vector4(0.0f));
        Rgba1010102 color3 = TestPixel<Rgba1010102>.FromNative(new Vector4(1f, 0.0f, 1f, 1f));
        Rgba1010102 color4 = new(color3.PackedValue);

        Assert.Equal(color1, color2);
        Assert.Equal(color3, color4);
    }

    /// <summary>
    /// Tests the equality operators for inequality.
    /// </summary>
    [Fact]
    public void AreNotEqual()
    {
        Rgba1010102 color1 = TestPixel<Rgba1010102>.FromNative(new Vector4(0.0f, 0.0f, 0.0f, 0.0f));
        Rgba1010102 color2 = TestPixel<Rgba1010102>.FromNative(new Vector4(1f));
        Rgba1010102 color3 = TestPixel<Rgba1010102>.FromNative(new Vector4(1f, 0.0f, 0.0f, 1f));
        Rgba1010102 color4 = TestPixel<Rgba1010102>.FromNative(new Vector4(1f, 1f, 0.0f, 1f));

        Assert.NotEqual(color1, color2);
        Assert.NotEqual(color3, color4);
    }

    [Fact]
    public void Rgba1010102_PackedValue()
    {
        const float x = 0x2db;
        const float y = 0x36d;
        const float z = 0x3b7;
        const float w = 0x1;
        Assert.Equal(0x7B7DB6DBU, TestPixel<Rgba1010102>.FromNative(new Vector4(x / 0x3ff, y / 0x3ff, z / 0x3ff, w / 3)).PackedValue);

        Assert.Equal(536871014U, TestPixel<Rgba1010102>.FromNative(new Vector4(0.1f, -0.3f, 0.5f, -0.7f)).PackedValue);

        // Test the limits.
        Assert.Equal(0x0U, TestPixel<Rgba1010102>.FromNative(Vector4.Zero).PackedValue);
        Assert.Equal(0xFFFFFFFF, TestPixel<Rgba1010102>.FromNative(Vector4.One).PackedValue);
    }

    [Fact]
    public void Rgba1010102_ToVector4()
    {
        Assert.Equal(
            Vector4.Zero,
            PixelOperations<Rgba1010102>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Rgba1010102>.FromNative(Vector4.Zero),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.One,
            PixelOperations<Rgba1010102>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Rgba1010102>.FromNative(Vector4.One),
                PixelVectorRepresentation.Native));
    }

    [Fact]
    public void Rgba1010102_ToNormalizedVector4()
    {
        // arrange
        Rgba1010102 rgba = TestPixel<Rgba1010102>.FromNative(Vector4.One);

        // act
        Vector4 actual = PixelOperations<Rgba1010102>.Instance.ToVector4(Configuration.Default, rgba, PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(1, actual.X);
        Assert.Equal(1, actual.Y);
        Assert.Equal(1, actual.Z);
        Assert.Equal(1, actual.W);
    }

    [Fact]
    public void Rgba1010102_FromNormalizedVector4()
    {
        // arrange
        Rgba1010102 rgba = TestPixel<Rgba1010102>.FromNative(Vector4.One);
        const uint expected = 0xFFFFFFFF;

        // act
        Vector4 scaled = PixelOperations<Rgba1010102>.Instance.ToVector4(Configuration.Default, rgba, PixelVectorRepresentation.Normalized);
        Rgba1010102 actual = PixelOperations<Rgba1010102>.Instance.FromVector4(Configuration.Default, scaled, PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(expected, actual.PackedValue);
    }

    [Fact]
    public void Rgba1010102_FromBgra5551()
    {
        // arrange
        const uint expected = 0xFFFFFFFF;

        // act
        Rgba1010102 rgba = PixelOperations<Rgba1010102>.Instance.From(Configuration.Default, new Bgra5551(ushort.MaxValue));

        // assert
        Assert.Equal(expected, rgba.PackedValue);
    }

    [Fact]
    public void Rgba1010102_FromArgb32()
    {
        // arrange
        const uint expectedPackedValue = uint.MaxValue;

        // act
        Rgba1010102 rgba = PixelOperations<Rgba1010102>.Instance.From(Configuration.Default, new Argb32(255, 255, 255, 255));

        // assert
        Assert.Equal(expectedPackedValue, rgba.PackedValue);
    }

    [Fact]
    public void Rgba1010102_FromRgba32()
    {
        // arrange
        const uint expectedPackedValue1 = uint.MaxValue;
        const uint expectedPackedValue2 = 0xFFF003FF;

        // act
        Rgba1010102 rgba1 = PixelOperations<Rgba1010102>.Instance.From(Configuration.Default, new Rgba32(255, 255, 255, 255));
        Rgba1010102 rgba2 = PixelOperations<Rgba1010102>.Instance.From(Configuration.Default, new Rgba32(255, 0, 255, 255));

        // assert
        Assert.Equal(expectedPackedValue1, rgba1.PackedValue);
        Assert.Equal(expectedPackedValue2, rgba2.PackedValue);
    }

    [Fact]
    public void Rgba1010102_FromBgr24()
    {
        // arrange
        const uint expectedPackedValue = uint.MaxValue;

        // act
        Rgba1010102 rgba = PixelOperations<Rgba1010102>.Instance.From(Configuration.Default, new Bgr24(byte.MaxValue, byte.MaxValue, byte.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, rgba.PackedValue);
    }

    [Fact]
    public void Rgba1010102_FromGrey8()
    {
        // arrange
        const uint expectedPackedValue = uint.MaxValue;

        // act
        Rgba1010102 rgba = PixelOperations<Rgba1010102>.Instance.From(Configuration.Default, new L8(byte.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, rgba.PackedValue);
    }

    [Fact]
    public void Rgba1010102_FromGrey16()
    {
        // arrange
        const uint expectedPackedValue = uint.MaxValue;

        // act
        Rgba1010102 rgba = PixelOperations<Rgba1010102>.Instance.From(Configuration.Default, new L16(ushort.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, rgba.PackedValue);
    }

    [Fact]
    public void Rgba1010102_FromRgb24()
    {
        // arrange
        const uint expectedPackedValue = uint.MaxValue;

        // act
        Rgba1010102 rgba = PixelOperations<Rgba1010102>.Instance.From(Configuration.Default, new Rgb24(byte.MaxValue, byte.MaxValue, byte.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, rgba.PackedValue);
    }

    [Fact]
    public void Rgba1010102_FromRgb48()
    {
        // arrange
        const uint expectedPackedValue = uint.MaxValue;

        // act
        Rgba1010102 rgba = PixelOperations<Rgba1010102>.Instance.From(
            Configuration.Default,
            new Rgb48(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, rgba.PackedValue);

        // 19763 * 1023 / 65535 is just above 308.5. A float can round it to the midpoint.
        // Alternate red and blue across a full block, the smaller vector groups and the tail.
        Rgb48[] source = new Rgb48[63];
        for (int i = 0; i < source.Length; i++)
        {
            source[i] = (i & 1) == 0 ? new Rgb48(19763, 0, 0) : new Rgb48(0, 0, 19763);
        }

        Rgba1010102[] destination = new Rgba1010102[source.Length];
        PixelOperations<Rgb48>.Instance.To(Configuration.Default, source, destination);
        for (int i = 0; i < source.Length; i++)
        {
            uint expected = (i & 1) == 0 ? 0xC0000000U | 309U : 0xC0000000U | (309U << 20);
            Assert.Equal(expected, destination[i].PackedValue);
        }

        Assert.Equal(destination[0], PixelOperations<Rgba1010102>.Instance.From(Configuration.Default, source[0]));
        Assert.Equal(destination[0], PixelOperations<Rgba1010102>.Instance.From(Configuration.Default, new Rg32(19763U)));
    }

    [Fact]
    public void Rgba1010102_FromRgba64()
    {
        // arrange
        const uint expectedPackedValue = uint.MaxValue;

        // act
        Rgba1010102 rgba = PixelOperations<Rgba1010102>.Instance.From(
            Configuration.Default, new Rgba64(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue, ushort.MaxValue));

        // assert
        Assert.Equal(expectedPackedValue, rgba.PackedValue);

        // Opaque red must round to 309 in either storage order. Half intensity is 511.5,
        // which rounds to 512. Alpha still uses the full 16-bit range.
        Rgba64P[] source = [new(19763, 0, 0, 65535), new(1, 0, 2, 2), new(0, 0, 19763, 0)];
        Rgba1010102[] destination = new Rgba1010102[source.Length];
        PixelOperations<Rgba64P>.Instance.To(Configuration.Default, source, destination);
        Assert.Equal(0xC0000000U | 309U, destination[0].PackedValue);
        Assert.Equal((1023U << 20) | 512U, destination[1].PackedValue);
        Assert.Equal(309U << 20, destination[2].PackedValue);
        Assert.Equal(destination[0], PixelOperations<Rgba1010102>.Instance.From(Configuration.Default, new Bgra64P(19763, 0, 0, 65535)));
    }

    [Fact]
    public void Rgba1010102_Clamping()
    {
        Assert.Equal(
            Vector4.Zero,
            PixelOperations<Rgba1010102>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Rgba1010102>.FromNative(Vector4.One * -1234.0f),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.One,
            PixelOperations<Rgba1010102>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Rgba1010102>.FromNative(Vector4.One * 1234.0f),
                PixelVectorRepresentation.Native));
    }

    [Fact]
    public void Rgba1010102_ToRgba32()
    {
        // arrange
        Rgba1010102 rgba = TestPixel<Rgba1010102>.FromNative(new Vector4(0.1f, -0.3f, 0.5f, -0.7f));
        Rgba32 expected = new(25, 0, 128, 0);

        // act
        Rgba32 actual = PixelOperations<Rgba1010102>.Instance.To<Rgba32>(Configuration.Default, rgba);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba1010102_PixelInformation()
    {
        PixelTypeInfo info = Rgba1010102.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<Rgba1010102>() * 8, info.BitsPerPixel);
        Assert.Equal(PixelAlphaRepresentation.Unassociated, info.AlphaRepresentation);
        Assert.Equal(PixelColorType.RGB | PixelColorType.Alpha, info.ColorType);
        Assert.Equal(PixelColorRange.Sdr, info.ColorRange);

        PixelComponentInfo componentInfo = info.ComponentInfo.Value;
        Assert.Equal(4, componentInfo.ComponentCount);
        Assert.Equal(0, componentInfo.Padding);
        Assert.Equal(10, componentInfo.GetComponentPrecision(0));
        Assert.Equal(10, componentInfo.GetComponentPrecision(1));
        Assert.Equal(10, componentInfo.GetComponentPrecision(2));
        Assert.Equal(2, componentInfo.GetComponentPrecision(3));
        Assert.Equal(10, componentInfo.GetMaximumComponentPrecision());
    }
}
