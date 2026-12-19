// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class Argb32Tests
{
    /// <summary>
    /// Tests the equality operators for equality.
    /// </summary>
    [Fact]
    public void AreEqual()
    {
        Argb32 color1 = new(0, 0, 0, 0);
        Argb32 color2 = TestPixel<Argb32>.FromNative(new Vector4(0.0f));
        Argb32 color3 = TestPixel<Argb32>.FromNative(new Vector4(1f, 0.0f, 1f, 1f));
        Argb32 color4 = new(255, 0, 255, 255);

        Assert.Equal(color1, color2);
        Assert.Equal(color3, color4);
    }

    /// <summary>
    /// Tests the equality operators for inequality.
    /// </summary>
    [Fact]
    public void AreNotEqual()
    {
        Argb32 color1 = new(0, 0, 0, 0);
        Argb32 color2 = TestPixel<Argb32>.FromNative(new Vector4(1f));
        Argb32 color3 = TestPixel<Argb32>.FromNative(new Vector4(1f, 0.0f, 0.0f, 1f));
        Argb32 color4 = new(255, 255, 0, 255);

        Assert.NotEqual(color1, color2);
        Assert.NotEqual(color3, color4);
    }

    /// <summary>
    /// Checks the stored components for opaque and translucent input.
    /// </summary>
    [Theory]
    [InlineData(.864F, 220)]
    [InlineData(1F, 255)]
    [InlineData(.5F, 128)]
    public void FromVector4_RoundsComponents(float alpha, byte expectedAlpha)
    {
        Vector4 source = new(1F, .1F, .133F, alpha);
        Argb32 pixel = PixelOperations<Argb32>.Instance.FromVector4WithoutCompanding(
            Configuration.Default,
            source,
            PixelVectorRepresentation.Normalized);

        Assert.Equal(new Argb32(255, 26, 34, expectedAlpha), pixel);
    }

    [Fact]
    public void Argb32_PackedValue()
    {
        Assert.Equal(0x80001a00u, TestPixel<Argb32>.FromNative(new Vector4(+0.1f, -0.3f, +0.5f, -0.7f)).PackedValue);
        Assert.Equal(0x0U, TestPixel<Argb32>.FromNative(Vector4.Zero).PackedValue);
        Assert.Equal(0xFFFFFFFF, TestPixel<Argb32>.FromNative(Vector4.One).PackedValue);
    }

    [Fact]
    public void Argb32_ToVector4()
    {
        Assert.Equal(
            Vector4.One,
            PixelOperations<Argb32>.Instance.ToVector4(Configuration.Default, TestPixel<Argb32>.FromNative(Vector4.One), PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.Zero,
            PixelOperations<Argb32>.Instance.ToVector4(Configuration.Default, TestPixel<Argb32>.FromNative(Vector4.Zero), PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitX,
            PixelOperations<Argb32>.Instance.ToVector4(Configuration.Default, TestPixel<Argb32>.FromNative(Vector4.UnitX), PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitY,
            PixelOperations<Argb32>.Instance.ToVector4(Configuration.Default, TestPixel<Argb32>.FromNative(Vector4.UnitY), PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitZ,
            PixelOperations<Argb32>.Instance.ToVector4(Configuration.Default, TestPixel<Argb32>.FromNative(Vector4.UnitZ), PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitW,
            PixelOperations<Argb32>.Instance.ToVector4(Configuration.Default, TestPixel<Argb32>.FromNative(Vector4.UnitW), PixelVectorRepresentation.Native));
    }

    [Fact]
    public void Argb32_ToNormalizedVector4()
    {
        // arrange
        Argb32 argb = TestPixel<Argb32>.FromNative(Vector4.One);

        // act
        Vector4 actual = PixelOperations<Argb32>.Instance.ToVector4(Configuration.Default, argb, PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(1, actual.X);
        Assert.Equal(1, actual.Y);
        Assert.Equal(1, actual.Z);
        Assert.Equal(1, actual.W);
    }

    [Fact]
    public void Argb32_FromNormalizedVector4()
    {
        // arrange
        Vector4 scaled = PixelOperations<Argb32>.Instance.ToVector4(
            Configuration.Default,
            TestPixel<Argb32>.FromNative(Vector4.One),
            PixelVectorRepresentation.Normalized);

        const uint expected = 0xFFFFFFFF;

        // act
        Argb32 pixel = PixelOperations<Argb32>.Instance.FromVector4(Configuration.Default, scaled, PixelVectorRepresentation.Normalized);
        uint actual = pixel.PackedValue;

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Argb32_FromBgra5551()
    {
        // arrange
        const uint expected = uint.MaxValue;

        // act
        Argb32 argb = PixelOperations<Argb32>.Instance.From(Configuration.Default, new Bgra5551(ushort.MaxValue));

        // assert
        Assert.Equal(expected, argb.PackedValue);
    }

    [Fact]
    public void Argb32_Clamping()
    {
        Assert.Equal(
            Vector4.Zero,
            PixelOperations<Argb32>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Argb32>.FromNative(Vector4.One * -1234.0f),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.One,
            PixelOperations<Argb32>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Argb32>.FromNative(Vector4.One * +1234.0f),
                PixelVectorRepresentation.Native));
    }

    [Fact]
    public void Argb32_PixelInformation()
    {
        PixelTypeInfo info = Argb32.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<Argb32>() * 8, info.BitsPerPixel);
        Assert.Equal(PixelAlphaRepresentation.Unassociated, info.AlphaRepresentation);
        Assert.Equal(PixelColorType.Alpha | PixelColorType.RGB, info.ColorType);
        Assert.Equal(PixelColorRange.Sdr, info.ColorRange);

        PixelComponentInfo componentInfo = info.ComponentInfo.Value;
        Assert.NotEqual(Rgba32.GetPixelTypeInfo().ComponentInfo.Value, componentInfo);
        Assert.Equal(4, componentInfo.ComponentCount);
        Assert.Equal(0, componentInfo.Padding);
        Assert.Equal(PixelColorType.Alpha, componentInfo.GetComponentType(0));
        Assert.Equal(PixelColorType.Red, componentInfo.GetComponentType(1));
        Assert.Equal(PixelColorType.Green, componentInfo.GetComponentType(2));
        Assert.Equal(PixelColorType.Blue, componentInfo.GetComponentType(3));
        Assert.Equal(8, componentInfo.GetComponentPrecision(0));
        Assert.Equal(8, componentInfo.GetComponentPrecision(1));
        Assert.Equal(8, componentInfo.GetComponentPrecision(2));
        Assert.Equal(8, componentInfo.GetComponentPrecision(3));
        Assert.Equal(8, componentInfo.GetMaximumComponentPrecision());
    }
}
