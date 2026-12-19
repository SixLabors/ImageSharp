// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class NormalizedByte2Tests
{
    /// <summary>
    /// Verifies that packed construction retains every stored bit without numeric conversion.
    /// </summary>
    [Theory]
    [InlineData((ushort)0)]
    [InlineData(ushort.MaxValue)]
    [InlineData((ushort)0xA53C)]
    public void Constructor_FromPackedValue(ushort packed)
    {
        NormalizedByte2 pixel = new(packed);

        Assert.Equal(packed, pixel.PackedValue);
    }

    [Fact]
    public void NormalizedByte2_PackedValue()
    {
        Assert.Equal(0xda0d, TestPixel<NormalizedByte2>.FromNative(new Vector4(0.1f, -0.3f, 0F, 1F)).PackedValue);
        Assert.Equal(0x0, TestPixel<NormalizedByte2>.FromNative(new Vector4(Vector2.Zero, 0F, 1F)).PackedValue);
        Assert.Equal(0x7F7F, TestPixel<NormalizedByte2>.FromNative(new Vector4(Vector2.One, 0F, 1F)).PackedValue);
        Assert.Equal(0x8181, TestPixel<NormalizedByte2>.FromNative(new Vector4(-Vector2.One, 0F, 1F)).PackedValue);
    }

    [Fact]
    public void NormalizedByte2_ToVector4_PreservesSignedComponents()
    {
        PixelOperations<NormalizedByte2> ops = PixelOperations<NormalizedByte2>.Instance;
        Assert.Equal(
            new Vector4(Vector2.One, 0F, 1F),
            ops.ToVector4(Configuration.Default, TestPixel<NormalizedByte2>.FromNative(new Vector4(Vector2.One, 0F, 1F)), PixelVectorRepresentation.Native));

        Assert.Equal(
            new Vector4(Vector2.Zero, 0F, 1F),
            ops.ToVector4(Configuration.Default, TestPixel<NormalizedByte2>.FromNative(new Vector4(Vector2.Zero, 0F, 1F)), PixelVectorRepresentation.Native));

        Assert.Equal(
            new Vector4(-Vector2.One, 0F, 1F),
            ops.ToVector4(Configuration.Default, TestPixel<NormalizedByte2>.FromNative(new Vector4(-Vector2.One, 0F, 1F)), PixelVectorRepresentation.Native));

        Assert.Equal(
            new Vector4(Vector2.One, 0F, 1F),
            ops.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedByte2>.FromNative(new Vector4(Vector2.One * 1234.0f, 0F, 1F)),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            new Vector4(-Vector2.One, 0F, 1F),
            ops.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedByte2>.FromNative(new Vector4(Vector2.One * -1234.0f, 0F, 1F)),
                PixelVectorRepresentation.Native));
    }

    [Fact]
    public void NormalizedByte2_MinimumStorageCodeDecodesAsNegativeOne() =>
        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            AssertNormalizedByte2MinimumStorageCodeDecodesAsNegativeOne,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    private static void AssertNormalizedByte2MinimumStorageCodeDecodesAsNegativeOne()
    {
        NormalizedByte2 pixel = new() { PackedValue = 0x8080 };
        Vector4 expectedNative = new(-1F, -1F, 0F, 1F);
        Vector4 expectedScaled = new(0F, 0F, 0F, 1F);

        Assert.Equal(expectedNative, PixelOperations<NormalizedByte2>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native));
        Assert.Equal(expectedScaled, PixelOperations<NormalizedByte2>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));

        NormalizedByte2[] source = new NormalizedByte2[17];
        Vector4[] native = new Vector4[source.Length];
        Vector4[] scaled = new Vector4[source.Length];
        Array.Fill(source, pixel);

        PixelOperations<NormalizedByte2>.Instance.ToVector4(Configuration.Default, source, native, PixelVectorRepresentation.Native);
        PixelOperations<NormalizedByte2>.Instance.ToVector4(Configuration.Default, source, scaled, PixelVectorRepresentation.Normalized);

        for (int i = 0; i < source.Length; i++)
        {
            Assert.Equal(expectedNative, native[i]);
            Assert.Equal(expectedScaled, scaled[i]);
        }

        Vector4[] destructiveSource = new Vector4[source.Length];
        Array.Fill(destructiveSource, expectedScaled);
        NormalizedByte2[] actualPixels = new NormalizedByte2[source.Length];
        PixelOperations<NormalizedByte2>.Instance.FromVector4(Configuration.Default, destructiveSource, actualPixels, PixelVectorRepresentation.Normalized);
        Assert.All(actualPixels, actual => Assert.Equal((ushort)0x8181, actual.PackedValue));
    }

    [Fact]
    public void NormalizedByte2_ToNormalizedVector4()
    {
        // arrange
        NormalizedByte2 pixel = TestPixel<NormalizedByte2>.FromNative(new Vector4(-Vector2.One, 0F, 1F));

        // act
        Vector4 actual = PixelOperations<NormalizedByte2>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(0, actual.X);
        Assert.Equal(0, actual.Y);
        Assert.Equal(0, actual.Z);
        Assert.Equal(1F, actual.W);
    }

    [Fact]
    public void NormalizedByte2_FromNormalizedVector4()
    {
        // arrange
        Vector4 scaled = PixelOperations<NormalizedByte2>.Instance.ToVector4(
            Configuration.Default,
            TestPixel<NormalizedByte2>.FromNative(new Vector4(-Vector2.One, 0F, 1F)),
            PixelVectorRepresentation.Normalized);

        const uint expected = 0x8181;

        // act
        NormalizedByte2 pixel = PixelOperations<NormalizedByte2>.Instance.FromVector4(Configuration.Default, scaled, PixelVectorRepresentation.Normalized);
        uint actual = pixel.PackedValue;

        // assert
        Assert.Equal(expected, actual);
        Vector4 value = new(float.NaN, float.PositiveInfinity, 0F, 1F);
        Assert.Equal(
            0x7F81U,
            PixelOperations<NormalizedByte2>.Instance.FromVector4(Configuration.Default, value, PixelVectorRepresentation.Normalized).PackedValue);
    }

    [Fact]
    public void NormalizedByte2_FromBgra5551()
    {
        // arrange
        Vector4 expected = new(1, 1, 0, 1);

        // act
        NormalizedByte2 pixel = PixelOperations<NormalizedByte2>.Instance.From(Configuration.Default, new Bgra5551(ushort.MaxValue));

        // assert
        Assert.Equal(expected, PixelOperations<NormalizedByte2>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native));
    }

    [Fact]
    public void NormalizedByte2_PixelInformation()
    {
        PixelTypeInfo info = NormalizedByte2.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<NormalizedByte2>() * 8, info.BitsPerPixel);
        Assert.Equal(PixelAlphaRepresentation.None, info.AlphaRepresentation);
        Assert.Equal(PixelColorType.Red | PixelColorType.Green, info.ColorType);
        Assert.Equal(PixelColorRange.Sdr, info.ColorRange);

        PixelComponentInfo componentInfo = info.ComponentInfo.Value;
        Assert.Equal(2, componentInfo.ComponentCount);
        Assert.Equal(0, componentInfo.Padding);
        Assert.Equal(8, componentInfo.GetComponentPrecision(0));
        Assert.Equal(8, componentInfo.GetComponentPrecision(1));
        Assert.Equal(8, componentInfo.GetMaximumComponentPrecision());
    }
}
