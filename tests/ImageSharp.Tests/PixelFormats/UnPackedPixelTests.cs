// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class UnPackedPixelTests
{
    /// <summary>
    /// Checks that byte components expand to normalized floats in RGBA order.
    /// </summary>
    [Fact]
    public void FromBytes_PreservesChannelOrder()
    {
        Rgba32 color = new(24, 48, 96, 192);
        RgbaVector actual = PixelOperations<RgbaVector>.Instance.From(Configuration.Default, color);

        Assert.Equal(24 / 255F, actual.R);
        Assert.Equal(48 / 255F, actual.G);
        Assert.Equal(96 / 255F, actual.B);
        Assert.Equal(192 / 255F, actual.A);
    }

    /// <summary>
    /// Checks the byte values for translucent and opaque input in both vector ranges.
    /// </summary>
    [Theory]
    [InlineData(PixelVectorRepresentation.Native, 192)]
    [InlineData(PixelVectorRepresentation.Normalized, 192)]
    [InlineData(PixelVectorRepresentation.Native, 255)]
    public void FromVector4_PreservesChannelOrder(PixelVectorRepresentation representation, byte alpha)
    {
        Vector4 components = new(24 / 255F, 48 / 255F, 96 / 255F, alpha / 255F);
        Rgba32 actual = PixelOperations<Rgba32>.Instance.FromVector4WithoutCompanding(Configuration.Default, components, representation);

        Assert.Equal(new Rgba32(24, 48, 96, alpha), actual);
    }

    /// <summary>
    /// Checks both pixel types against the component values in the hex string.
    /// </summary>
    [Fact]
    public void FromHex_PreservesChannelOrder()
    {
        Color color = Color.ParseHex("183060C0");
        RgbaVector pixel = color.ToPixel<RgbaVector>();

        Assert.Equal(new Rgba32(24, 48, 96, 192), color.ToPixel<Rgba32>());
        Assert.Equal(24 / 255F, pixel.R);
        Assert.Equal(48 / 255F, pixel.G);
        Assert.Equal(96 / 255F, pixel.B);
        Assert.Equal(192 / 255F, pixel.A);
    }

    [Fact]
    public void Color_Types_To_Vector4_Produce_Equal_OutPut()
    {
        Rgba32 color = new(24, 48, 96, 192);
        RgbaVector colorVector = new() { R = 24 / 255F, G = 48 / 255F, B = 96 / 255F, A = 192 / 255F };

        Assert.Equal(
            PixelOperations<Rgba32>.Instance.ToVector4(Configuration.Default, color, PixelVectorRepresentation.Native),
            PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, colorVector, PixelVectorRepresentation.Native));
    }

    [Fact]
    public void Color_Types_To_RgbaBytes_Produce_Equal_OutPut()
    {
        Rgba32 color = new(24, 48, 96, 192);
        RgbaVector colorVector = new() { R = 24 / 255F, G = 48 / 255F, B = 96 / 255F, A = 192 / 255F };

        Rgba32 rgba = PixelOperations<Rgba32>.Instance.To<Rgba32>(Configuration.Default, color);
        Rgba32 rgbaVector = PixelOperations<RgbaVector>.Instance.To<Rgba32>(Configuration.Default, colorVector);

        Assert.Equal(rgba, rgbaVector);
    }

    [Fact]
    public void Color_Types_To_Hex_Produce_Equal_OutPut()
    {
        Rgba32 color = new(24, 48, 96, 192);
        RgbaVector colorVector = new() { R = 24 / 255F, G = 48 / 255F, B = 96 / 255F, A = 192 / 255F };

        Assert.Equal("183060C0", Color.FromPixel(color).ToHex());
        Assert.Equal("183060C0", Color.FromPixel(colorVector).ToHex());
    }
}
