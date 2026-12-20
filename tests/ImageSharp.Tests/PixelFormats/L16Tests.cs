// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class L16Tests
{
    [Fact]
    public void AreEqual()
    {
        L16 color1 = new(3000);
        L16 color2 = new(3000);

        Assert.Equal(color1, color2);
    }

    [Fact]
    public void AreNotEqual()
    {
        L16 color1 = new(12345);
        L16 color2 = new(54321);

        Assert.NotEqual(color1, color2);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65535)]
    [InlineData(32767)]
    [InlineData(42)]
    public void L16_PackedValue_EqualsInput(ushort input)
        => Assert.Equal(input, new L16(input).PackedValue);

    [Fact]
    public void L16_FromNormalizedVector4()
    {
        // Arrange
        const ushort expected = 32767;
        Vector4 scaled = PixelOperations<L16>.Instance.ToVector4(Configuration.Default, new L16(expected), PixelVectorRepresentation.Normalized);

        // Act
        L16 pixel = PixelOperations<L16>.Instance.FromVector4(Configuration.Default, scaled, PixelVectorRepresentation.Normalized);
        ushort actual = pixel.PackedValue;

        // Assert
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65535)]
    [InlineData(32767)]
    public void L16_ToNormalizedVector4(ushort input)
    {
        // Arrange
        L16 pixel = new(input);

        // Act
        Vector4 actual = PixelOperations<L16>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized);

        // Assert
        float vectorInput = input / 65535F;
        Assert.Equal(vectorInput, actual.X);
        Assert.Equal(vectorInput, actual.Y);
        Assert.Equal(vectorInput, actual.Z);
        Assert.Equal(1F, actual.W);
    }

    [Fact]
    public void L16_FromVector4()
    {
        // Arrange
        const ushort expected = 32767;
        Vector4 vector = PixelOperations<L16>.Instance.ToVector4(Configuration.Default, new L16(expected), PixelVectorRepresentation.Native);

        // Act
        L16 pixel = PixelOperations<L16>.Instance.FromVector4(Configuration.Default, vector, PixelVectorRepresentation.Native);
        ushort actual = pixel.PackedValue;

        // Assert
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65535)]
    [InlineData(32767)]
    public void L16_ToVector4(ushort input)
    {
        // Arrange
        L16 pixel = new(input);

        // Act
        Vector4 actual = PixelOperations<L16>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native);

        // Assert
        float vectorInput = input / 65535F;
        Assert.Equal(vectorInput, actual.X);
        Assert.Equal(vectorInput, actual.Y);
        Assert.Equal(vectorInput, actual.Z);
        Assert.Equal(1F, actual.W);
    }

    [Fact]
    public void L16_FromRgba32()
    {
        // Arrange
        const byte rgb = 128;
        ushort scaledRgb = ColorNumerics.From8BitTo16Bit(rgb);
        ushort expected = ColorNumerics.Get16BitBT709Luminance(scaledRgb, scaledRgb, scaledRgb);

        // Act
        L16 pixel = PixelOperations<L16>.Instance.From(Configuration.Default, new Rgba32(rgb, rgb, rgb));
        ushort actual = pixel.PackedValue;

        // Assert
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65535)]
    [InlineData(8100)]
    public void L16_ToRgba32(ushort input)
    {
        // Arrange
        ushort expected = ColorNumerics.From16BitTo8Bit(input);
        L16 pixel = new(input);

        // Act
        Rgba32 actual = PixelOperations<L16>.Instance.To<Rgba32>(Configuration.Default, pixel);

        // Assert
        Assert.Equal(expected, actual.R);
        Assert.Equal(expected, actual.G);
        Assert.Equal(expected, actual.B);
        Assert.Equal(byte.MaxValue, actual.A);
    }

    [Fact]
    public void L16_FromBgra5551()
    {
        // arrange
        const ushort expected = ushort.MaxValue;

        // act
        L16 pixel = PixelOperations<L16>.Instance.From(Configuration.Default, new Bgra5551(ushort.MaxValue));

        // assert
        Assert.Equal(expected, pixel.PackedValue);
    }

    /// <summary>
    /// Checks exact BT.709 midpoints in a full SIMD group and its last pixel.
    /// </summary>
    [Fact]
    public void L16_FromPackedFields_RoundsWeightedSumOnce()
    {
        // R = 30/31, G = 49/63, B = 2/31. The weighted sum is 50243.5 words.
        Bgr565[] source = new Bgr565[17];
        Array.Fill(source, new Bgr565(0xF622));
        L16[] result = new L16[source.Length];
        PixelOperations<L16>.Instance.From(Configuration.Default, source, result);
        Assert.All(result, pixel => Assert.Equal(new L16(50244), pixel));

        // R = 0, G = 617/1023, B = 28/1023. The weighted sum is 28398.5 words.
        Rgba1010102 color = new((617U << 10) | (28U << 20));
        Assert.Equal(new L16(28398), PixelOperations<L16>.Instance.From(Configuration.Default, color));
    }

    [Fact]
    public void L16_PixelInformation()
    {
        PixelTypeInfo info = L16.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<L16>() * 8, info.BitsPerPixel);
        Assert.Equal(PixelAlphaRepresentation.None, info.AlphaRepresentation);
        Assert.Equal(PixelColorType.Luminance, info.ColorType);
        Assert.Equal(PixelColorRange.Sdr, info.ColorRange);

        PixelComponentInfo componentInfo = info.ComponentInfo.Value;
        Assert.Equal(1, componentInfo.ComponentCount);
        Assert.Equal(0, componentInfo.Padding);
        Assert.Equal(16, componentInfo.GetComponentPrecision(0));
        Assert.Equal(16, componentInfo.GetMaximumComponentPrecision());
    }
}
