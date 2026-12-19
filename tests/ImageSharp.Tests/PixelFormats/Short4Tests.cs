// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class Short4Tests
{
    /// <summary>
    /// Verifies that packed construction retains every stored bit without numeric conversion.
    /// </summary>
    [Theory]
    [InlineData(0UL)]
    [InlineData(ulong.MaxValue)]
    [InlineData(0x7E01_8000_A53C_1234UL)]
    public void Constructor_FromPackedValue(ulong packed)
    {
        Short4 pixel = new(packed);

        Assert.Equal(packed, pixel.PackedValue);
    }

    [Fact]
    public void Short4_PackedValues()
    {
        Short4 shortValue1 = TestPixel<Short4>.FromNative(new Vector4(11547, 12653, 29623, 193));
        Short4 shortValue2 = TestPixel<Short4>.FromNative(new Vector4(0.1f, -0.3f, 0.5f, -0.7f));

        Assert.Equal(0x00c173b7316d2d1bUL, shortValue1.PackedValue);
        Assert.Equal(18446462598732840960, shortValue2.PackedValue);
        Assert.Equal(0x0UL, TestPixel<Short4>.FromNative(Vector4.Zero).PackedValue);
        Assert.Equal(0x7FFF7FFF7FFF7FFFUL, TestPixel<Short4>.FromNative(Vector4.One * 0x7FFF).PackedValue);
        Assert.Equal(0x8000800080008000, TestPixel<Short4>.FromNative(Vector4.One * -0x8000).PackedValue);
    }

    [Fact]
    public void Short4_ToVector4()
    {
        Assert.Equal(
            Vector4.One * 0x7FFF,
            PixelOperations<Short4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Short4>.FromNative(Vector4.One * 0x7FFF),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.Zero,
            PixelOperations<Short4>.Instance.ToVector4(Configuration.Default, TestPixel<Short4>.FromNative(Vector4.Zero), PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.One * -0x8000,
            PixelOperations<Short4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Short4>.FromNative(Vector4.One * -0x8000),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitX * 0x7FFF,
            PixelOperations<Short4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Short4>.FromNative(Vector4.UnitX * 0x7FFF),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitY * 0x7FFF,
            PixelOperations<Short4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Short4>.FromNative(Vector4.UnitY * 0x7FFF),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitZ * 0x7FFF,
            PixelOperations<Short4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Short4>.FromNative(Vector4.UnitZ * 0x7FFF),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitW * 0x7FFF,
            PixelOperations<Short4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Short4>.FromNative(Vector4.UnitW * 0x7FFF),
                PixelVectorRepresentation.Native));
    }

    [Fact]
    public void Short4_ToNormalizedVector4()
    {
        Assert.Equal(
            Vector4.One,
            PixelOperations<Short4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Short4>.FromNative(Vector4.One * short.MaxValue),
                PixelVectorRepresentation.Normalized));

        Assert.Equal(
            Vector4.Zero,
            PixelOperations<Short4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Short4>.FromNative(Vector4.One * short.MinValue),
                PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void Short4_FromNormalizedVector4()
    {
        Assert.Equal(
            0x8000800080008000UL,
            PixelOperations<Short4>.Instance.FromVector4(Configuration.Default, Vector4.Zero, PixelVectorRepresentation.Normalized).PackedValue);

        Assert.Equal(
            0x7FFF7FFF7FFF7FFFUL,
            PixelOperations<Short4>.Instance.FromVector4(Configuration.Default, Vector4.One, PixelVectorRepresentation.Normalized).PackedValue);
    }

    [Fact]
    public void Short4_BulkScaledConversionsCoverFullSignedRange() =>
        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            AssertShort4BulkScaledConversionsCoverFullSignedRange,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    private static void AssertShort4BulkScaledConversionsCoverFullSignedRange()
    {
        const int length = 17;
        Short4[] source = new Short4[length];
        Vector4[] expectedVectors = new Vector4[length];

        for (int i = 0; i < length; i++)
        {
            bool minimum = (i & 1) == 0;
            source[i].PackedValue = minimum ? 0x8000800080008000UL : 0x7FFF7FFF7FFF7FFFUL;
            expectedVectors[i] = minimum ? Vector4.Zero : Vector4.One;
        }

        Vector4[] actualVectors = new Vector4[length];
        PixelOperations<Short4>.Instance.ToVector4(Configuration.Default, source, actualVectors, PixelVectorRepresentation.Normalized);
        Assert.Equal(expectedVectors, actualVectors);

        Vector4[] destructiveSource = [.. expectedVectors];
        Short4[] actualPixels = new Short4[length];
        PixelOperations<Short4>.Instance.FromVector4(Configuration.Default, destructiveSource, actualPixels, PixelVectorRepresentation.Normalized);
        Assert.Equal(source, actualPixels);

        Vector4 special = new(float.NaN, float.PositiveInfinity, float.NegativeInfinity, 2F);
        const ulong expectedSpecial = 0x7FFF80007FFF8000UL;
        Assert.Equal(
            expectedSpecial,
            PixelOperations<Short4>.Instance.FromVector4(Configuration.Default, special, PixelVectorRepresentation.Normalized).PackedValue);

        Array.Fill(destructiveSource, special);
        PixelOperations<Short4>.Instance.FromVector4(Configuration.Default, destructiveSource, actualPixels, PixelVectorRepresentation.Normalized);
        Assert.All(actualPixels, actual => Assert.Equal(expectedSpecial, actual.PackedValue));
    }

    [Fact]
    public void Short4_Clamping()
    {
        // arrange
        Short4 short1 = TestPixel<Short4>.FromNative(Vector4.One * 1234567.0f);
        Short4 short2 = TestPixel<Short4>.FromNative(Vector4.One * -1234567.0f);

        // act
        Vector4 vector1 = PixelOperations<Short4>.Instance.ToVector4(Configuration.Default, short1, PixelVectorRepresentation.Native);
        Vector4 vector2 = PixelOperations<Short4>.Instance.ToVector4(Configuration.Default, short2, PixelVectorRepresentation.Native);

        // assert
        Assert.Equal(Vector4.One * 0x7FFF, vector1);
        Assert.Equal(Vector4.One * -0x8000, vector2);
    }

    [Fact]
    public void Short4_ToRgba32()
    {
        // arrange
        Short4 shortValue = TestPixel<Short4>.FromNative(new Vector4(11547, 12653, 29623, 193));
        Rgba32 expected = new(172, 177, 243, 128);

        // act
        Rgba32 actual = PixelOperations<Short4>.Instance.To<Rgba32>(Configuration.Default, shortValue);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Short4_FromRgba32_ToRgba32()
    {
        // arrange
        Rgba32 expected = new(20, 38, 0, 255);

        // act
        Short4 short4 = PixelOperations<Short4>.Instance.From(Configuration.Default, expected);
        Rgba32 actual = PixelOperations<Short4>.Instance.To<Rgba32>(Configuration.Default, short4);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Short4_FromBgra32_ToRgba32()
    {
        // arrange
        Bgra32 expected = new(20, 38, 0, 255);

        // act
        Short4 short4 = PixelOperations<Short4>.Instance.From(Configuration.Default, expected);
        Rgba32 temp = PixelOperations<Short4>.Instance.To<Rgba32>(Configuration.Default, short4);
        Bgra32 actual = PixelOperations<Bgra32>.Instance.From(Configuration.Default, temp);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Short4_FromArgb32_ToRgba32()
    {
        // arrange
        Argb32 expected = new(20, 38, 0, 255);

        // act
        Short4 short4 = PixelOperations<Short4>.Instance.From(Configuration.Default, expected);
        Rgba32 temp = PixelOperations<Short4>.Instance.To<Rgba32>(Configuration.Default, short4);
        Argb32 actual = PixelOperations<Argb32>.Instance.From(Configuration.Default, temp);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Short4_FromAbgrb32_ToRgba32()
    {
        // arrange
        Abgr32 expected = new(20, 38, 0, 255);

        // act
        Short4 short4 = PixelOperations<Short4>.Instance.From(Configuration.Default, expected);
        Rgba32 temp = PixelOperations<Short4>.Instance.To<Rgba32>(Configuration.Default, short4);
        Abgr32 actual = PixelOperations<Abgr32>.Instance.From(Configuration.Default, temp);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Short4_FromRgb48_ToRgb48()
    {
        // arrange
        Rgb48 expected = new(65535, 0, 65535);

        // act
        Short4 input = PixelOperations<Short4>.Instance.From(Configuration.Default, expected);
        Rgb48 actual = PixelOperations<Rgb48>.Instance.FromVector4(
            Configuration.Default,
            PixelOperations<Short4>.Instance.ToVector4(
                Configuration.Default,
                input,
                PixelVectorRepresentation.Normalized),
            PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Short4_FromRgba64_ToRgba64()
    {
        // arrange
        Rgba64 expected = new(65535, 0, 65535, 0);

        // act
        Short4 input = PixelOperations<Short4>.Instance.From(Configuration.Default, expected);
        Rgba64 actual = PixelOperations<Rgba64>.Instance.FromVector4(
            Configuration.Default,
            PixelOperations<Short4>.Instance.ToVector4(
                Configuration.Default,
                input,
                PixelVectorRepresentation.Normalized),
            PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Short4_FromBgra5551()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        Short4 short4 = PixelOperations<Short4>.Instance.From(Configuration.Default, new Bgra5551(ushort.MaxValue));

        // assert
        Assert.Equal(expected, PixelOperations<Short4>.Instance.ToVector4(Configuration.Default, short4, PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void Short4_PixelInformation()
    {
        PixelTypeInfo info = Short4.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<Short4>() * 8, info.BitsPerPixel);
        Assert.Equal(PixelAlphaRepresentation.Unassociated, info.AlphaRepresentation);
        Assert.Equal(PixelColorType.RGB | PixelColorType.Alpha, info.ColorType);
        Assert.Equal(PixelColorRange.Sdr, info.ColorRange);

        PixelComponentInfo componentInfo = info.ComponentInfo.Value;
        Assert.Equal(4, componentInfo.ComponentCount);
        Assert.Equal(0, componentInfo.Padding);
        Assert.Equal(16, componentInfo.GetComponentPrecision(0));
        Assert.Equal(16, componentInfo.GetComponentPrecision(1));
        Assert.Equal(16, componentInfo.GetComponentPrecision(2));
        Assert.Equal(16, componentInfo.GetComponentPrecision(3));
        Assert.Equal(16, componentInfo.GetMaximumComponentPrecision());
    }
}
