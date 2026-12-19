// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

/// <summary>
/// Tests the <see cref="RgbaVector"/> struct.
/// </summary>
[Trait("Category", "PixelFormats")]
public class RgbaVectorTests
{
    /// <summary>
    /// Tests the equality operators for equality.
    /// </summary>
    [Fact]
    public void AreEqual()
    {
        RgbaVector color1 = new() { A = 1F };
        RgbaVector color3 = Color.ParseHex("#000").ToPixel<RgbaVector>();
        RgbaVector color4 = Color.ParseHex("#000F").ToPixel<RgbaVector>();
        RgbaVector color5 = Color.ParseHex("#000000").ToPixel<RgbaVector>();
        RgbaVector color6 = Color.ParseHex("#000000FF").ToPixel<RgbaVector>();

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
        RgbaVector color1 = new() { R = 1, G = 0, B = 0, A = 1 };
        RgbaVector color2 = new() { R = 0, G = 0, B = 0, A = 1 };
        RgbaVector color3 = Color.ParseHex("#000").ToPixel<RgbaVector>();
        RgbaVector color4 = Color.ParseHex("#000000").ToPixel<RgbaVector>();
        RgbaVector color5 = Color.ParseHex("#FF000000").ToPixel<RgbaVector>();

        Assert.NotEqual(color1, color2);
        Assert.NotEqual(color1, color3);
        Assert.NotEqual(color1, color4);
        Assert.NotEqual(color1, color5);
    }

    /// <summary>
    /// Checks the stored components for opaque and translucent input.
    /// </summary>
    [Theory]
    [InlineData(.864F)]
    [InlineData(1F)]
    public void FromVector4_PreservesComponents(float alpha)
    {
        Vector4 source = new(1F, .1F, .133F, alpha);
        RgbaVector pixel = PixelOperations<RgbaVector>.Instance.FromVector4WithoutCompanding(
            Configuration.Default,
            source,
            PixelVectorRepresentation.Native);

        Assert.Equal(source.X, pixel.R);
        Assert.Equal(source.Y, pixel.G);
        Assert.Equal(source.Z, pixel.B);
        Assert.Equal(source.W, pixel.A);
    }

    /// <summary>
    /// Checks the channel order and the precision of hexadecimal color output.
    /// </summary>
    [Fact]
    public void ColorHexRoundTrip()
    {
        RgbaVector color = Color.ParseHex("#AABBCCDD").ToPixel<RgbaVector>();
        Assert.Equal(170 / 255F, color.R);
        Assert.Equal(187 / 255F, color.G);
        Assert.Equal(204 / 255F, color.B);
        Assert.Equal(221 / 255F, color.A);

        color.A = 170 / 255F;
        color.B = 187 / 255F;
        color.G = 204 / 255F;
        color.R = 221 / 255F;

        Assert.Equal("DDCCBBAA", Color.FromPixel(color).ToHex());

        color.R = 0;

        Assert.Equal("00CCBBAA", Color.FromPixel(color).ToHex());

        color.A = 255 / 255F;

        Assert.Equal("00CCBBFF", Color.FromPixel(color).ToHex());

        // Hex stores one byte per channel. The original floating-point pixel stays unchanged.
        color = new RgbaVector { R = 1.5F, G = 0.5F, B = -0.25F, A = 0.5F };
        Color extended = Color.FromPixel(color);
        Assert.Equal("FF800080", extended.ToHex());
        Assert.Equal(color, extended.ToPixel<RgbaVector>());
    }

    /// <summary>
    /// Tests that the individual float elements are laid out in RGBA order.
    /// </summary>
    [Fact]
    public void FloatLayout()
    {
        RgbaVector color = new() { R = 1F, G = 2, B = 3, A = 4 };
        Vector4 colorBase = Unsafe.As<RgbaVector, Vector4>(ref Unsafe.Add(ref color, 0));
        float[] ordered = new float[4];
        colorBase.CopyTo(ordered);

        Assert.Equal(1, ordered[0]);
        Assert.Equal(2, ordered[1]);
        Assert.Equal(3, ordered[2]);
        Assert.Equal(4, ordered[3]);
    }

    [Fact]
    public void RgbaVector_FromRgb48()
    {
        // arrange
        Rgb48 expected = new(65535, 0, 65535);

        // act
        RgbaVector input = PixelOperations<RgbaVector>.Instance.From(Configuration.Default, expected);
        Rgb48 actual = PixelOperations<Rgb48>.Instance.FromVector4(
            Configuration.Default,
            PixelOperations<RgbaVector>.Instance.ToVector4(
                Configuration.Default,
                input,
                PixelVectorRepresentation.Normalized),
            PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void RgbaVector_FromRgba64()
    {
        // arrange
        Rgba64 expected = new(65535, 0, 65535, 0);

        // act
        RgbaVector input = PixelOperations<RgbaVector>.Instance.From(Configuration.Default, expected);
        Rgba64 actual = PixelOperations<Rgba64>.Instance.FromVector4(
            Configuration.Default,
            PixelOperations<RgbaVector>.Instance.ToVector4(
                Configuration.Default,
                input,
                PixelVectorRepresentation.Normalized),
            PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void RgbaVector_FromBgra5551()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        RgbaVector rgb = PixelOperations<RgbaVector>.Instance.From(Configuration.Default, new Bgra5551(ushort.MaxValue));

        // assert
        Assert.Equal(expected, PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, rgb, PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void RgbaVector_FromGrey16()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        RgbaVector rgba = PixelOperations<RgbaVector>.Instance.From(Configuration.Default, new L16(ushort.MaxValue));

        // assert
        Assert.Equal(expected, PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, rgba, PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void RgbaVector_FromGrey8()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        RgbaVector rgba = PixelOperations<RgbaVector>.Instance.From(Configuration.Default, new L8(byte.MaxValue));

        // assert
        Assert.Equal(expected, PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, rgba, PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void Issue2048()
    {
        // https://github.com/SixLabors/ImageSharp/issues/2048
        RgbaVector green = Color.Green.ToPixel<RgbaVector>();
        using Image<RgbaVector> source = new(Configuration.Default, 1, 1, green);
        using Image<HalfVector4> clone = source.CloneAs<HalfVector4>();

        Rgba32 srcColor = PixelOperations<RgbaVector>.Instance.To<Rgba32>(Configuration.Default, source[0, 0]);
        Rgba32 cloneColor = PixelOperations<HalfVector4>.Instance.To<Rgba32>(Configuration.Default, clone[0, 0]);

        Assert.Equal(srcColor, cloneColor);
    }

    [Fact]
    public void RgbaVector_PixelInformation()
    {
        PixelTypeInfo info = RgbaVector.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<RgbaVector>() * 8, info.BitsPerPixel);
        Assert.Equal(PixelAlphaRepresentation.Unassociated, info.AlphaRepresentation);
        Assert.Equal(PixelColorType.RGB | PixelColorType.Alpha, info.ColorType);
        Assert.Equal(PixelColorRange.Extended, info.ColorRange);

        PixelComponentInfo componentInfo = info.ComponentInfo.Value;
        Assert.Equal(4, componentInfo.ComponentCount);
        Assert.Equal(0, componentInfo.Padding);
        Assert.Equal(32, componentInfo.GetComponentPrecision(0));
        Assert.Equal(32, componentInfo.GetComponentPrecision(1));
        Assert.Equal(32, componentInfo.GetComponentPrecision(2));
        Assert.Equal(32, componentInfo.GetComponentPrecision(3));
        Assert.Equal(32, componentInfo.GetMaximumComponentPrecision());
    }
}

/// <summary>
/// Tests the metadata of the associated floating-point RGBA pixel format.
/// </summary>
public class RgbaVectorPTests : AssociatedAlphaPixelTests<RgbaVectorP>
{
    /// <inheritdoc />
    protected override PixelColorRange ExpectedColorRange => PixelColorRange.Extended;
}
