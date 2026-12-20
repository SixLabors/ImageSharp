// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class A8Tests
{
    /// <summary>
    /// Checks alpha at the storage limits and between byte values.
    /// </summary>
    [Theory]
    [InlineData(0F, byte.MinValue)]
    [InlineData(1F, byte.MaxValue)]
    [InlineData(-1234F, byte.MinValue)]
    [InlineData(1234F, byte.MaxValue)]
    [InlineData(124F / byte.MaxValue, 124)]
    [InlineData(0.1F, 26)]
    public void A8_FromVector4_ClampsAndRoundsAlpha(float alpha, byte expected)
    {
        A8 pixel = PixelOperations<A8>.Instance.FromVector4WithoutCompanding(
            Configuration.Default,
            new Vector4(0F, 0F, 0F, alpha),
            PixelVectorRepresentation.Normalized);

        Assert.Equal(expected, pixel.PackedValue);
    }

    [Fact]
    public void A8_Equality()
    {
        A8 left = new(16);
        A8 right = new(32);

        Assert.True(left == new A8(16));
        Assert.True(left != right);
        Assert.Equal(left, (object)new A8(16));
    }

    [Fact]
    public void A8_FromNormalizedVector4()
    {
        // Arrange
        const int expected = 128;
        Vector4 scaled = PixelOperations<A8>.Instance.ToVector4(Configuration.Default, new A8(128), PixelVectorRepresentation.Normalized);

        // Act
        A8 alpha = PixelOperations<A8>.Instance.FromVector4(Configuration.Default, scaled, PixelVectorRepresentation.Normalized);
        byte actual = alpha.PackedValue;

        // Assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void A8_ToNormalizedVector4()
    {
        // Arrange
        A8 alpha = new(128);

        // Act
        Vector4 actual = PixelOperations<A8>.Instance.ToVector4(Configuration.Default, alpha, PixelVectorRepresentation.Normalized);

        // Assert
        Assert.Equal(0, actual.X);
        Assert.Equal(0, actual.Y);
        Assert.Equal(0, actual.Z);
        Assert.Equal(.5F, actual.W, precision: 2);
    }

    [Fact]
    public void A8_ToVector4()
    {
        // Arrange
        A8 alpha = new(128);

        // Act
        Vector4 actual = PixelOperations<A8>.Instance.ToVector4(Configuration.Default, alpha, PixelVectorRepresentation.Native);

        // Assert
        Assert.Equal(0, actual.X);
        Assert.Equal(0, actual.Y);
        Assert.Equal(0, actual.Z);
        Assert.Equal(.5F, actual.W, precision: 2);
    }

    [Fact]
    public void A8_ToRgba32()
    {
        A8 input = new(128);
        Rgba32 expected = new(0, 0, 0, 128);

        Rgba32 actual = PixelOperations<A8>.Instance.To<Rgba32>(Configuration.Default, input);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void A8_FromBgra5551()
    {
        // arrange
        const byte expected = byte.MaxValue;

        // act
        A8 alpha = PixelOperations<A8>.Instance.From(Configuration.Default, new Bgra5551(0x8000));

        // assert
        Assert.Equal(expected, alpha.PackedValue);
    }

    [Fact]
    public void A8_PixelInformation()
    {
        PixelTypeInfo info = A8.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<A8>() * 8, info.BitsPerPixel);
        Assert.Equal(PixelAlphaRepresentation.Unassociated, info.AlphaRepresentation);
        Assert.Equal(PixelColorType.Alpha, info.ColorType);
        Assert.Equal(PixelColorRange.Sdr, info.ColorRange);

        PixelComponentInfo componentInfo = info.ComponentInfo.Value;
        Assert.Equal(1, componentInfo.ComponentCount);
        Assert.Equal(0, componentInfo.Padding);
        Assert.Equal(8, componentInfo.GetComponentPrecision(0));
        Assert.Equal(8, componentInfo.GetMaximumComponentPrecision());
    }
}
