// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class NormalizedByte4Tests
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
        NormalizedByte4 pixel = new(packed);

        Assert.Equal(packed, pixel.PackedValue);
    }

    /// <summary>
    /// Tests the equality operators for equality.
    /// </summary>
    [Fact]
    public void AreEqual()
    {
        NormalizedByte4 color1 = default;
        NormalizedByte4 color2 = TestPixel<NormalizedByte4>.FromNative(new Vector4(0.0f));
        NormalizedByte4 color3 = TestPixel<NormalizedByte4>.FromNative(new Vector4(1f, 0.0f, 1f, 1f));
        NormalizedByte4 color4 = new(color3.PackedValue);

        Assert.Equal(color1, color2);
        Assert.Equal(color3, color4);
    }

    /// <summary>
    /// Tests the equality operators for inequality.
    /// </summary>
    [Fact]
    public void AreNotEqual()
    {
        NormalizedByte4 color1 = TestPixel<NormalizedByte4>.FromNative(new Vector4(0.0f, 0.0f, 0.0f, 0.0f));
        NormalizedByte4 color2 = TestPixel<NormalizedByte4>.FromNative(new Vector4(1f));
        NormalizedByte4 color3 = TestPixel<NormalizedByte4>.FromNative(new Vector4(1f, 0.0f, 0.0f, 1f));
        NormalizedByte4 color4 = TestPixel<NormalizedByte4>.FromNative(new Vector4(1f, 1f, 0.0f, 1f));

        Assert.NotEqual(color1, color2);
        Assert.NotEqual(color3, color4);
    }

    [Fact]
    public void NormalizedByte4_PackedValues()
    {
        Assert.Equal(0xA740DA0D, TestPixel<NormalizedByte4>.FromNative(new Vector4(0.1f, -0.3f, 0.5f, -0.7f)).PackedValue);
        Assert.Equal(958796544U, TestPixel<NormalizedByte4>.FromNative(new Vector4(0.0008f, 0.15f, 0.30f, 0.45f)).PackedValue);
        Assert.Equal(0x0U, TestPixel<NormalizedByte4>.FromNative(Vector4.Zero).PackedValue);
        Assert.Equal(0x7F7F7F7FU, TestPixel<NormalizedByte4>.FromNative(Vector4.One).PackedValue);
        Assert.Equal(0x81818181, TestPixel<NormalizedByte4>.FromNative(-Vector4.One).PackedValue);
    }

    [Fact]
    public void NormalizedByte4_ToVector4()
    {
        Assert.Equal(
            Vector4.One,
            PixelOperations<NormalizedByte4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedByte4>.FromNative(Vector4.One),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.Zero,
            PixelOperations<NormalizedByte4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedByte4>.FromNative(Vector4.Zero),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            -Vector4.One,
            PixelOperations<NormalizedByte4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedByte4>.FromNative(-Vector4.One),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.One,
            PixelOperations<NormalizedByte4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedByte4>.FromNative(Vector4.One * 1234.0f),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            -Vector4.One,
            PixelOperations<NormalizedByte4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedByte4>.FromNative(Vector4.One * -1234.0f),
                PixelVectorRepresentation.Native));
    }

    [Fact]
    public void NormalizedByte4_MinimumStorageCodeDecodesAsNegativeOne() =>
        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            AssertNormalizedByte4MinimumStorageCodeDecodesAsNegativeOne,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    private static void AssertNormalizedByte4MinimumStorageCodeDecodesAsNegativeOne()
    {
        NormalizedByte4 pixel = new() { PackedValue = 0x80808080 };

        Assert.Equal(-Vector4.One, PixelOperations<NormalizedByte4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native));
        Assert.Equal(Vector4.Zero, PixelOperations<NormalizedByte4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));

        NormalizedByte4[] source = new NormalizedByte4[17];
        Vector4[] native = new Vector4[source.Length];
        Vector4[] scaled = new Vector4[source.Length];
        Array.Fill(source, pixel);

        PixelOperations<NormalizedByte4>.Instance.ToVector4(Configuration.Default, source, native, PixelVectorRepresentation.Native);
        PixelOperations<NormalizedByte4>.Instance.ToVector4(Configuration.Default, source, scaled, PixelVectorRepresentation.Normalized);

        for (int i = 0; i < source.Length; i++)
        {
            Assert.Equal(-Vector4.One, native[i]);
            Assert.Equal(Vector4.Zero, scaled[i]);
        }

        Vector4[] destructiveSource = new Vector4[source.Length];
        NormalizedByte4[] actualPixels = new NormalizedByte4[source.Length];
        PixelOperations<NormalizedByte4>.Instance.FromVector4(Configuration.Default, destructiveSource, actualPixels, PixelVectorRepresentation.Normalized);
        Assert.All(actualPixels, actual => Assert.Equal(0x81818181U, actual.PackedValue));
    }

    [Fact]
    public void NormalizedByte4_ToNormalizedVector4()
    {
        // arrange
        NormalizedByte4 short4 = TestPixel<NormalizedByte4>.FromNative(-Vector4.One);

        // act
        Vector4 actual = PixelOperations<NormalizedByte4>.Instance.ToVector4(Configuration.Default, short4, PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(0, actual.X);
        Assert.Equal(0, actual.Y);
        Assert.Equal(0, actual.Z);
        Assert.Equal(0, actual.W);
    }

    [Fact]
    public void NormalizedByte4_FromNormalizedVector4()
    {
        // arrange
        Vector4 scaled = PixelOperations<NormalizedByte4>.Instance.ToVector4(
            Configuration.Default,
            TestPixel<NormalizedByte4>.FromNative(-Vector4.One),
            PixelVectorRepresentation.Normalized);

        const uint expected = 0x81818181;

        // act
        NormalizedByte4 pixel = PixelOperations<NormalizedByte4>.Instance.FromVector4(Configuration.Default, scaled, PixelVectorRepresentation.Normalized);
        uint actual = pixel.PackedValue;

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void NormalizedByte4_FromArgb32()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        NormalizedByte4 pixel = PixelOperations<NormalizedByte4>.Instance.From(Configuration.Default, new Argb32(255, 255, 255, 255));

        // assert
        Assert.Equal(expected, PixelOperations<NormalizedByte4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void NormalizedByte4_FromBgr24()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        NormalizedByte4 pixel
            = PixelOperations<NormalizedByte4>.Instance.From(Configuration.Default, new Bgr24(byte.MaxValue, byte.MaxValue, byte.MaxValue));

        // assert
        Assert.Equal(expected, PixelOperations<NormalizedByte4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void NormalizedByte4_FromGrey8()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        NormalizedByte4 pixel = PixelOperations<NormalizedByte4>.Instance.From(Configuration.Default, new L8(byte.MaxValue));

        // assert
        Assert.Equal(expected, PixelOperations<NormalizedByte4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void NormalizedByte4_FromGrey16()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        NormalizedByte4 pixel = PixelOperations<NormalizedByte4>.Instance.From(Configuration.Default, new L16(ushort.MaxValue));

        // assert
        Assert.Equal(expected, PixelOperations<NormalizedByte4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void NormalizedByte4_FromRgb24()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        NormalizedByte4 pixel
            = PixelOperations<NormalizedByte4>.Instance.From(Configuration.Default, new Rgb24(byte.MaxValue, byte.MaxValue, byte.MaxValue));

        // assert
        Assert.Equal(expected, PixelOperations<NormalizedByte4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void NormalizedByte4_FromRgba32()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        NormalizedByte4 pixel = PixelOperations<NormalizedByte4>.Instance.From(Configuration.Default, new Rgba32(255, 255, 255, 255));

        // assert
        Assert.Equal(expected, PixelOperations<NormalizedByte4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void NormalizedByte4_FromBgra5551()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        NormalizedByte4 pixel = PixelOperations<NormalizedByte4>.Instance.From(Configuration.Default, new Bgra5551(ushort.MaxValue));

        // assert
        Assert.Equal(expected, PixelOperations<NormalizedByte4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native));
    }

    [Fact]
    public void NormalizedByte4_FromRgb48()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        NormalizedByte4 pixel
            = PixelOperations<NormalizedByte4>.Instance.From(Configuration.Default, new Rgb48(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue));

        // assert
        Assert.Equal(expected, PixelOperations<NormalizedByte4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void NormalizedByte4_FromRgba64()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        NormalizedByte4 pixel = PixelOperations<NormalizedByte4>.Instance.From(
            Configuration.Default, new Rgba64(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue, ushort.MaxValue));

        // assert
        Assert.Equal(expected, PixelOperations<NormalizedByte4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void NormalizedByte4_ToRgba32()
    {
        // arrange
        NormalizedByte4 pixel = TestPixel<NormalizedByte4>.FromNative(new Vector4(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue));
        Rgba32 expected = new(255, 255, 255, 255);

        // act
        Rgba32 actual = PixelOperations<NormalizedByte4>.Instance.To<Rgba32>(Configuration.Default, pixel);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void NormalizedByte4_PixelInformation()
    {
        PixelTypeInfo info = NormalizedByte4.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<NormalizedByte4>() * 8, info.BitsPerPixel);
        Assert.Equal(PixelAlphaRepresentation.Unassociated, info.AlphaRepresentation);
        Assert.Equal(PixelColorType.RGB | PixelColorType.Alpha, info.ColorType);
        Assert.Equal(PixelColorRange.Sdr, info.ColorRange);

        PixelComponentInfo componentInfo = info.ComponentInfo.Value;
        Assert.Equal(4, componentInfo.ComponentCount);
        Assert.Equal(0, componentInfo.Padding);
        Assert.Equal(8, componentInfo.GetComponentPrecision(0));
        Assert.Equal(8, componentInfo.GetComponentPrecision(1));
        Assert.Equal(8, componentInfo.GetComponentPrecision(2));
        Assert.Equal(8, componentInfo.GetComponentPrecision(3));
        Assert.Equal(8, componentInfo.GetMaximumComponentPrecision());
    }
}
