// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

/// <summary>
/// Tests the <see cref="Rgba32"/> struct.
/// </summary>
[Trait("Category", "PixelFormats")]
public class Rgba32Tests
{
    /// <summary>
    /// Tests the equality operators for equality.
    /// </summary>
    [Fact]
    public void AreEqual()
    {
        Rgba32 color1 = new(0, 0, 0);
        Rgba32 color2 = new(0, 0, 0, 255);
        Rgba32 color3 = Color.ParseHex("#000").ToPixel<Rgba32>();
        Rgba32 color4 = Color.ParseHex("#000F").ToPixel<Rgba32>();
        Rgba32 color5 = Color.ParseHex("#000000").ToPixel<Rgba32>();
        Rgba32 color6 = Color.ParseHex("#000000FF").ToPixel<Rgba32>();

        Assert.Equal(color1, color2);
        Assert.Equal(color1, color3);
        Assert.Equal(color1, color4);
        Assert.Equal(color1, color5);
        Assert.Equal(color1, color6);
    }

    /// <summary>
    /// Tests the equality operators for inequality.
    /// </summary>
    [Fact]
    public void AreNotEqual()
    {
        Rgba32 color1 = new(255, 0, 0, 255);
        Rgba32 color2 = new(0, 0, 0, 255);
        Rgba32 color3 = Color.ParseHex("#000").ToPixel<Rgba32>();
        Rgba32 color4 = Color.ParseHex("#000000").ToPixel<Rgba32>();
        Rgba32 color5 = Color.ParseHex("#FF000000").ToPixel<Rgba32>();

        Assert.NotEqual(color1, color2);
        Assert.NotEqual(color1, color3);
        Assert.NotEqual(color1, color4);
        Assert.NotEqual(color1, color5);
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
        Rgba32 pixel = PixelOperations<Rgba32>.Instance.FromVector4WithoutCompanding(
            Configuration.Default,
            source,
            PixelVectorRepresentation.Normalized);

        Assert.Equal(new Rgba32(255, 26, 34, expectedAlpha), pixel);
    }

    /// <summary>
    /// Tests that the individual byte elements are laid out in RGBA order.
    /// </summary>
    [Fact]
    public unsafe void ByteLayout()
    {
        Rgba32 color = new(1, 2, 3, 4);
        byte* colorBase = (byte*)&color;
        Assert.Equal(1, colorBase[0]);
        Assert.Equal(2, colorBase[1]);
        Assert.Equal(3, colorBase[2]);
        Assert.Equal(4, colorBase[3]);

        Assert.Equal(4, sizeof(Rgba32));
    }

    [Fact]
    public void Rgba32_PackedValues()
    {
        Rgba32 pixel = PixelOperations<Rgba32>.Instance.FromVector4WithoutCompanding(
            Configuration.Default,
            new Vector4(+0.1f, -0.3f, +0.5f, -0.7f),
            PixelVectorRepresentation.Native);

        Assert.Equal(0x80001Au, pixel.PackedValue);

        // Test the limits.
        PixelOperations<Rgba32> operations = PixelOperations<Rgba32>.Instance;
        Assert.Equal(0x0U, operations.FromVector4WithoutCompanding(Configuration.Default, Vector4.Zero, PixelVectorRepresentation.Normalized).PackedValue);
        Assert.Equal(0xFFFFFFFF, operations.FromVector4WithoutCompanding(Configuration.Default, Vector4.One, PixelVectorRepresentation.Normalized).PackedValue);
    }

    [Fact]
    public void Rgba32_ToVector4()
    {
        PixelOperations<Rgba32> operations = PixelOperations<Rgba32>.Instance;
        Configuration configuration = Configuration.Default;
        const PixelVectorRepresentation representation = PixelVectorRepresentation.Native;

        Assert.Equal(Vector4.One, operations.ToVector4(configuration, new Rgba32(255, 255, 255, 255), representation));
        Assert.Equal(Vector4.Zero, operations.ToVector4(configuration, new Rgba32(0, 0, 0, 0), representation));
        Assert.Equal(Vector4.UnitX, operations.ToVector4(configuration, new Rgba32(255, 0, 0, 0), representation));
        Assert.Equal(Vector4.UnitY, operations.ToVector4(configuration, new Rgba32(0, 255, 0, 0), representation));
        Assert.Equal(Vector4.UnitZ, operations.ToVector4(configuration, new Rgba32(0, 0, 255, 0), representation));
        Assert.Equal(Vector4.UnitW, operations.ToVector4(configuration, new Rgba32(0, 0, 0, 255), representation));
    }

    [Fact]
    public void Rgba32_ToNormalizedVector4()
    {
        // arrange
        Rgba32 rgba = new(255, 255, 255, 255);

        // act
        Vector4 actual = PixelOperations<Rgba32>.Instance.ToVector4(Configuration.Default, rgba, PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(1, actual.X);
        Assert.Equal(1, actual.Y);
        Assert.Equal(1, actual.Z);
        Assert.Equal(1, actual.W);
    }

    [Fact]
    public void Rgba32_FromNormalizedVector4()
    {
        // arrange
        Rgba32 rgba = new(255, 255, 255, 255);
        const uint expected = 0xFFFFFFFF;

        // act
        Vector4 scaled = PixelOperations<Rgba32>.Instance.ToVector4(Configuration.Default, rgba, PixelVectorRepresentation.Normalized);
        Rgba32 actual = PixelOperations<Rgba32>.Instance.FromVector4(Configuration.Default, scaled, PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(expected, actual.PackedValue);
    }

    [Fact]
    public void Rgba32_Clamping()
    {
        PixelOperations<Rgba32> operations = PixelOperations<Rgba32>.Instance;
        Configuration configuration = Configuration.Default;
        const PixelVectorRepresentation representation = PixelVectorRepresentation.Normalized;

        Assert.Equal(default, operations.FromVector4WithoutCompanding(configuration, Vector4.One * -1234F, representation));
        Assert.Equal(new Rgba32(255, 255, 255, 255), operations.FromVector4WithoutCompanding(configuration, Vector4.One * 1234F, representation));
    }

    [Fact]
    public void Rgba32_ToRgba32()
    {
        // arrange
        Rgba32 rgba = PixelOperations<Rgba32>.Instance.FromVector4WithoutCompanding(
            Configuration.Default,
            new Vector4(+0.1f, -0.3f, +0.5f, -0.7f),
            PixelVectorRepresentation.Native);

        Rgba32 expected = new(0x1a, 0, 0x80, 0);

        // act
        Rgba32 actual = PixelOperations<Rgba32>.Instance.From(Configuration.Default, rgba);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba32_FromRgba32_ToRgba32()
    {
        // arrange
        Rgba32 expected = new(0x1a, 0, 0x80, 0);

        // act
        Rgba32 rgba = PixelOperations<Rgba32>.Instance.From(Configuration.Default, expected);
        Rgba32 actual = PixelOperations<Rgba32>.Instance.From(Configuration.Default, rgba);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba32_FromBgra32_ToRgba32()
    {
        // arrange
        Bgra32 expected = new(0x1a, 0, 0x80, 0);

        // act
        Rgba32 rgba = PixelOperations<Rgba32>.Instance.From(Configuration.Default, expected);
        Bgra32 actual = PixelOperations<Bgra32>.Instance.From(Configuration.Default, rgba);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba32_FromAbgr32_ToRgba32()
    {
        // arrange
        Abgr32 expected = new(0x1a, 0, 0x80, 0);

        // act
        Rgba32 rgba = PixelOperations<Rgba32>.Instance.From(Configuration.Default, expected);
        Abgr32 actual = PixelOperations<Abgr32>.Instance.From(Configuration.Default, rgba);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba32_FromArgb32_ToArgb32()
    {
        // arrange
        Argb32 expected = new(0x1a, 0, 0x80, 0);

        // act
        Rgba32 rgba = PixelOperations<Rgba32>.Instance.From(Configuration.Default, expected);
        Argb32 actual = PixelOperations<Argb32>.Instance.From(Configuration.Default, rgba);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba32_FromRgb48()
    {
        // arrange
        Rgb48 expected = new(65535, 0, 65535);

        // act
        Rgba32 input = PixelOperations<Rgba32>.Instance.From(Configuration.Default, expected);
        Rgb48 actual = PixelOperations<Rgb48>.Instance.FromVector4(
            Configuration.Default,
            PixelOperations<Rgba32>.Instance.ToVector4(
                Configuration.Default,
                input,
                PixelVectorRepresentation.Normalized),
            PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba32_FromRgba64()
    {
        // arrange
        Rgba64 expected = new(65535, 0, 65535, 0);

        // act
        Rgba32 input = PixelOperations<Rgba32>.Instance.From(Configuration.Default, expected);
        Rgba64 actual = PixelOperations<Rgba64>.Instance.FromVector4(
            Configuration.Default,
            PixelOperations<Rgba32>.Instance.ToVector4(
                Configuration.Default,
                input,
                PixelVectorRepresentation.Normalized),
            PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Rgba32_FromBgra5551()
    {
        // arrange
        const uint expected = 0xFFFFFFFF;

        // act
        Rgba32 rgb = PixelOperations<Rgba32>.Instance.From(Configuration.Default, new Bgra5551(ushort.MaxValue));

        // assert
        Assert.Equal(expected, rgb.PackedValue);
    }

    [Fact]
    public void Rgba32_PixelInformation()
    {
        PixelTypeInfo info = Rgba32.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<Rgba32>() * 8, info.BitsPerPixel);
        Assert.Equal(PixelAlphaRepresentation.Unassociated, info.AlphaRepresentation);
        Assert.Equal(PixelColorType.RGB | PixelColorType.Alpha, info.ColorType);
        Assert.Equal(PixelColorRange.Sdr, info.ColorRange);

        PixelComponentInfo componentInfo = info.ComponentInfo.Value;
        Assert.Equal(4, componentInfo.ComponentCount);
        Assert.Equal(0, componentInfo.Padding);
        Assert.Equal(PixelColorType.Red, componentInfo.GetComponentType(0));
        Assert.Equal(PixelColorType.Green, componentInfo.GetComponentType(1));
        Assert.Equal(PixelColorType.Blue, componentInfo.GetComponentType(2));
        Assert.Equal(PixelColorType.Alpha, componentInfo.GetComponentType(3));
        Assert.Equal(8, componentInfo.GetComponentPrecision(0));
        Assert.Equal(8, componentInfo.GetComponentPrecision(1));
        Assert.Equal(8, componentInfo.GetComponentPrecision(2));
        Assert.Equal(8, componentInfo.GetComponentPrecision(3));
        Assert.Equal(8, componentInfo.GetMaximumComponentPrecision());
    }
}
