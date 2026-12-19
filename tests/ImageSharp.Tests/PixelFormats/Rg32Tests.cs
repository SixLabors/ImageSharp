// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class Rg32Tests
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
        Rg32 pixel = new(packed);

        Assert.Equal(packed, pixel.PackedValue);
    }

    [Fact]
    public void Rg32_PackedValues()
    {
        const float x = 0xb6dc;
        const float y = 0xA59f;
        Assert.Equal(0xa59fb6dc, TestPixel<Rg32>.FromNative(new Vector4(x / 0xffff, y / 0xffff, 0F, 1F)).PackedValue);
        Assert.Equal(6554U, TestPixel<Rg32>.FromNative(new Vector4(0.1f, -0.3f, 0F, 1F)).PackedValue);

        // Test the limits.
        Assert.Equal(0x0U, TestPixel<Rg32>.FromNative(new Vector4(Vector2.Zero, 0F, 1F)).PackedValue);
        Assert.Equal(0xFFFFFFFF, TestPixel<Rg32>.FromNative(new Vector4(Vector2.One, 0F, 1F)).PackedValue);
    }

    [Fact]
    public void Rg32_ToVector4()
    {
        PixelOperations<Rg32> ops = PixelOperations<Rg32>.Instance;
        Assert.Equal(
            new Vector4(Vector2.Zero, 0F, 1F),
            ops.ToVector4(Configuration.Default, TestPixel<Rg32>.FromNative(new Vector4(Vector2.Zero, 0F, 1F)), PixelVectorRepresentation.Native));

        Assert.Equal(
            new Vector4(Vector2.One, 0F, 1F),
            ops.ToVector4(Configuration.Default, TestPixel<Rg32>.FromNative(new Vector4(Vector2.One, 0F, 1F)), PixelVectorRepresentation.Native));
    }

    [Fact]
    public void Rg32_ToNormalizedVector4()
    {
        // arrange
        Rg32 rg32 = TestPixel<Rg32>.FromNative(new Vector4(Vector2.One, 0F, 1F));

        // act
        Vector4 actual = PixelOperations<Rg32>.Instance.ToVector4(Configuration.Default, rg32, PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(1, actual.X);
        Assert.Equal(1, actual.Y);
        Assert.Equal(0, actual.Z);
        Assert.Equal(1, actual.W);
    }

    [Fact]
    public void Rg32_FromNormalizedVector4()
    {
        // arrange
        Rg32 rg32 = TestPixel<Rg32>.FromNative(new Vector4(Vector2.One, 0F, 1F));
        const uint expected = 0xFFFFFFFF;

        // act
        Vector4 scaled = PixelOperations<Rg32>.Instance.ToVector4(Configuration.Default, rg32, PixelVectorRepresentation.Normalized);
        Rg32 pixel = PixelOperations<Rg32>.Instance.FromVector4(Configuration.Default, scaled, PixelVectorRepresentation.Normalized);
        uint actual = pixel.PackedValue;

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rg32_FromBgra5551()
    {
        // arrange
        const uint expected = 0xFFFFFFFF;

        // act
        Rg32 rg32 = PixelOperations<Rg32>.Instance.From(Configuration.Default, new Bgra5551(ushort.MaxValue));

        // assert
        Assert.Equal(expected, rg32.PackedValue);
    }

    [Fact]
    public void Rg32_Clamping()
    {
        Assert.Equal(
            new Vector4(Vector2.Zero, 0F, 1F),
            PixelOperations<Rg32>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Rg32>.FromNative(new Vector4(Vector2.One * -1234.0f, 0F, 1F)),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            new Vector4(Vector2.One, 0F, 1F),
            PixelOperations<Rg32>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Rg32>.FromNative(new Vector4(Vector2.One * 1234.0f, 0F, 1F)),
                PixelVectorRepresentation.Native));

        Rg32 pixel = PixelOperations<Rg32>.Instance.FromVector4(
            Configuration.Default,
            new Vector4(float.NaN, float.PositiveInfinity, 0F, 1F),
            PixelVectorRepresentation.Normalized);

        Assert.Equal(0xFFFF0000U, pixel.PackedValue);
    }

    [Fact]
    public void Rg32_PixelInformation()
    {
        PixelTypeInfo info = Rg32.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<Rg32>() * 8, info.BitsPerPixel);
        Assert.Equal(PixelAlphaRepresentation.None, info.AlphaRepresentation);
        Assert.Equal(PixelColorType.Red | PixelColorType.Green, info.ColorType);
        Assert.Equal(PixelColorRange.Sdr, info.ColorRange);

        PixelComponentInfo componentInfo = info.ComponentInfo.Value;
        Assert.Equal(2, componentInfo.ComponentCount);
        Assert.Equal(0, componentInfo.Padding);
        Assert.Equal(16, componentInfo.GetComponentPrecision(0));
        Assert.Equal(16, componentInfo.GetComponentPrecision(1));
        Assert.Equal(16, componentInfo.GetMaximumComponentPrecision());
    }
}
