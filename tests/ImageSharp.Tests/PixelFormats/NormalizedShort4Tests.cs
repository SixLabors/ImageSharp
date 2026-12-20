// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class NormalizedShort4Tests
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
        NormalizedShort4 pixel = new(packed);

        Assert.Equal(packed, pixel.PackedValue);
    }

    /// <summary>
    /// Tests the equality operators for equality.
    /// </summary>
    [Fact]
    public void AreEqual()
    {
        NormalizedShort4 color1 = default;
        NormalizedShort4 color2 = TestPixel<NormalizedShort4>.FromNative(new Vector4(0.0f));
        NormalizedShort4 color3 = TestPixel<NormalizedShort4>.FromNative(new Vector4(1f, 0.0f, 1f, 1f));
        NormalizedShort4 color4 = new(color3.PackedValue);

        Assert.Equal(color1, color2);
        Assert.Equal(color3, color4);
    }

    /// <summary>
    /// Tests the equality operators for inequality.
    /// </summary>
    [Fact]
    public void AreNotEqual()
    {
        NormalizedShort4 color1 = TestPixel<NormalizedShort4>.FromNative(new Vector4(0.0f, 0.0f, 0.0f, 0.0f));
        NormalizedShort4 color2 = TestPixel<NormalizedShort4>.FromNative(new Vector4(1f));
        NormalizedShort4 color3 = TestPixel<NormalizedShort4>.FromNative(new Vector4(1f, 0.0f, 0.0f, 1f));
        NormalizedShort4 color4 = TestPixel<NormalizedShort4>.FromNative(new Vector4(1f, 1f, 0.0f, 1f));

        Assert.NotEqual(color1, color2);
        Assert.NotEqual(color3, color4);
    }

    [Fact]
    public void NormalizedShort4_PackedValues()
    {
        Assert.Equal(0xa6674000d99a0ccd, TestPixel<NormalizedShort4>.FromNative(new Vector4(0.1f, -0.3f, 0.5f, -0.7f)).PackedValue);
        Assert.Equal(4150390751449251866UL, TestPixel<NormalizedShort4>.FromNative(new Vector4(0.0008f, 0.15f, 0.30f, 0.45f)).PackedValue);
        Assert.Equal(0x0UL, TestPixel<NormalizedShort4>.FromNative(Vector4.Zero).PackedValue);
        Assert.Equal(0x7FFF7FFF7FFF7FFFUL, TestPixel<NormalizedShort4>.FromNative(Vector4.One).PackedValue);
        Assert.Equal(0x8001800180018001, TestPixel<NormalizedShort4>.FromNative(-Vector4.One).PackedValue);
    }

    [Fact]
    public void NormalizedShort4_ToVector4()
    {
        // Test ToVector4
        Assert.Equal(
            Vector4.One,
            PixelOperations<NormalizedShort4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedShort4>.FromNative(Vector4.One),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.Zero,
            PixelOperations<NormalizedShort4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedShort4>.FromNative(Vector4.Zero),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            -Vector4.One,
            PixelOperations<NormalizedShort4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedShort4>.FromNative(-Vector4.One),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.One,
            PixelOperations<NormalizedShort4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedShort4>.FromNative(Vector4.One * 1234.0f),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            -Vector4.One,
            PixelOperations<NormalizedShort4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedShort4>.FromNative(Vector4.One * -1234.0f),
                PixelVectorRepresentation.Native));
    }

    [Fact]
    public void NormalizedShort4_MinimumStorageCodeDecodesAsNegativeOne() =>
        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            AssertNormalizedShort4MinimumStorageCodeDecodesAsNegativeOne,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    private static void AssertNormalizedShort4MinimumStorageCodeDecodesAsNegativeOne()
    {
        NormalizedShort4 pixel = new() { PackedValue = 0x8000800080008000 };

        Assert.Equal(-Vector4.One, PixelOperations<NormalizedShort4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native));
        Assert.Equal(Vector4.Zero, PixelOperations<NormalizedShort4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));

        NormalizedShort4[] source = new NormalizedShort4[17];
        Vector4[] native = new Vector4[source.Length];
        Vector4[] scaled = new Vector4[source.Length];
        Array.Fill(source, pixel);

        PixelOperations<NormalizedShort4>.Instance.ToVector4(Configuration.Default, source, native, PixelVectorRepresentation.Native);
        PixelOperations<NormalizedShort4>.Instance.ToVector4(Configuration.Default, source, scaled, PixelVectorRepresentation.Normalized);

        for (int i = 0; i < source.Length; i++)
        {
            Assert.Equal(-Vector4.One, native[i]);
            Assert.Equal(Vector4.Zero, scaled[i]);
        }

        Vector4[] destructiveSource = new Vector4[source.Length];
        NormalizedShort4[] actualPixels = new NormalizedShort4[source.Length];
        PixelOperations<NormalizedShort4>.Instance.FromVector4(Configuration.Default, destructiveSource, actualPixels, PixelVectorRepresentation.Normalized);
        Assert.All(actualPixels, actual => Assert.Equal(0x8001800180018001UL, actual.PackedValue));

        Vector4 special = new(float.NaN, float.PositiveInfinity, float.NegativeInfinity, 2F);
        const ulong expectedSpecial = 0x7FFF80017FFF8001UL;
        Assert.Equal(
            expectedSpecial,
            PixelOperations<NormalizedShort4>.Instance.FromVector4(Configuration.Default, special, PixelVectorRepresentation.Normalized).PackedValue);

        Array.Fill(destructiveSource, special);
        PixelOperations<NormalizedShort4>.Instance.FromVector4(Configuration.Default, destructiveSource, actualPixels, PixelVectorRepresentation.Normalized);
        Assert.All(actualPixels, actual => Assert.Equal(expectedSpecial, actual.PackedValue));
    }

    [Fact]
    public void NormalizedShort4_ToNormalizedVector4()
    {
        // arrange
        NormalizedShort4 short4 = TestPixel<NormalizedShort4>.FromNative(Vector4.One);

        // act
        Vector4 actual = PixelOperations<NormalizedShort4>.Instance.ToVector4(Configuration.Default, short4, PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(1, actual.X);
        Assert.Equal(1, actual.Y);
        Assert.Equal(1, actual.Z);
        Assert.Equal(1, actual.W);
    }

    [Fact]
    public void NormalizedShort4_FromNormalizedVector4()
    {
        // arrange
        Vector4 scaled = PixelOperations<NormalizedShort4>.Instance.ToVector4(
            Configuration.Default,
            TestPixel<NormalizedShort4>.FromNative(Vector4.One),
            PixelVectorRepresentation.Normalized);

        const ulong expected = 0x7FFF7FFF7FFF7FFF;

        // act
        NormalizedShort4 pixel = PixelOperations<NormalizedShort4>.Instance.FromVector4(Configuration.Default, scaled, PixelVectorRepresentation.Normalized);
        ulong actual = pixel.PackedValue;

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void NormalizedShort4_FromArgb32()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        NormalizedShort4 pixel = PixelOperations<NormalizedShort4>.Instance.From(Configuration.Default, new Argb32(255, 255, 255, 255));

        // assert
        Assert.Equal(expected, PixelOperations<NormalizedShort4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void NormalizedShort4_FromBgr24()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        NormalizedShort4 pixel
            = PixelOperations<NormalizedShort4>.Instance.From(Configuration.Default, new Bgr24(byte.MaxValue, byte.MaxValue, byte.MaxValue));

        // assert
        Assert.Equal(expected, PixelOperations<NormalizedShort4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void NormalizedShort4_FromGrey8()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        NormalizedShort4 pixel = PixelOperations<NormalizedShort4>.Instance.From(Configuration.Default, new L8(byte.MaxValue));

        // assert
        Assert.Equal(expected, PixelOperations<NormalizedShort4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void NormalizedShort4_FromGrey16()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        NormalizedShort4 pixel = PixelOperations<NormalizedShort4>.Instance.From(Configuration.Default, new L16(ushort.MaxValue));

        // assert
        Assert.Equal(expected, PixelOperations<NormalizedShort4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void NormalizedShort4_FromRgb24()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        NormalizedShort4 pixel
            = PixelOperations<NormalizedShort4>.Instance.From(Configuration.Default, new Rgb24(byte.MaxValue, byte.MaxValue, byte.MaxValue));

        // assert
        Assert.Equal(expected, PixelOperations<NormalizedShort4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void NormalizedShort4_FromRgba32()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        NormalizedShort4 pixel = PixelOperations<NormalizedShort4>.Instance.From(Configuration.Default, new Rgba32(255, 255, 255, 255));

        // assert
        Assert.Equal(expected, PixelOperations<NormalizedShort4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void NormalizedShort4_FromRgb48()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        NormalizedShort4 pixel
            = PixelOperations<NormalizedShort4>.Instance.From(Configuration.Default, new Rgb48(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue));

        // assert
        Assert.Equal(expected, PixelOperations<NormalizedShort4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void NormalizedShort4_FromRgba64()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        NormalizedShort4 pixel = PixelOperations<NormalizedShort4>.Instance.From(
            Configuration.Default, new Rgba64(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue, ushort.MaxValue));

        // assert
        Assert.Equal(expected, PixelOperations<NormalizedShort4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void NormalizedShort4_ToRgba32()
    {
        // arrange
        NormalizedShort4 pixel = TestPixel<NormalizedShort4>.FromNative(new Vector4(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue));
        Rgba32 expected = new(255, 255, 255, 255);

        // act
        Rgba32 actual = PixelOperations<NormalizedShort4>.Instance.To<Rgba32>(Configuration.Default, pixel);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void NormalizedShort4_FromBgra5551()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        NormalizedShort4 normalizedShort4 = PixelOperations<NormalizedShort4>.Instance.From(Configuration.Default, new Bgra5551(ushort.MaxValue));

        // assert
        Assert.Equal(expected, PixelOperations<NormalizedShort4>.Instance.ToVector4(Configuration.Default, normalizedShort4, PixelVectorRepresentation.Native));
    }

    [Fact]
    public void NormalizedShort4_PixelInformation()
    {
        PixelTypeInfo info = NormalizedShort4.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<NormalizedShort4>() * 8, info.BitsPerPixel);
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
