// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class HalfSingleTests
{
    /// <summary>
    /// Verifies that packed construction preserves finite values, signed zero, infinity, and NaN bits.
    /// </summary>
    [Theory]
    [InlineData((ushort)0)]
    [InlineData((ushort)0x8000)]
    [InlineData((ushort)0x3C00)]
    [InlineData((ushort)0x7C00)]
    [InlineData((ushort)0x7E01)]
    [InlineData(ushort.MaxValue)]
    public void Constructor_FromPackedValue(ushort packed)
    {
        HalfSingle pixel = new(packed);

        Assert.Equal(packed, pixel.PackedValue);
    }

    /// <summary>
    /// Checks the difference between a packed bit pattern and a numeric value.
    /// </summary>
    [Fact]
    public void PackedBitsDifferFromNumericValue()
    {
        // The constructor copies bits. The vector conversion encodes the number one.
        HalfSingle packed = new(1);
        HalfSingle numeric = TestPixel<HalfSingle>.FromNative(new Vector4(1F, 0F, 0F, 1F));

        Assert.Equal((ushort)0x0001, packed.PackedValue);
        Assert.Equal((ushort)0x3C00, numeric.PackedValue);
    }

    [Fact]
    public void HalfSingle_PackedValue()
    {
        Assert.Equal(11878, TestPixel<HalfSingle>.FromNative(new Vector4(0.1F, 0F, 0F, 1F)).PackedValue);
        Assert.Equal(46285, TestPixel<HalfSingle>.FromNative(new Vector4(-0.3F, 0F, 0F, 1F)).PackedValue);

        // Test limits
        Assert.Equal(15360, TestPixel<HalfSingle>.FromNative(new Vector4(1F, 0F, 0F, 1F)).PackedValue);
        Assert.Equal(0, TestPixel<HalfSingle>.FromNative(new Vector4(0F, 0F, 0F, 1F)).PackedValue);
        Assert.Equal(48128, TestPixel<HalfSingle>.FromNative(new Vector4(-1F, 0F, 0F, 1F)).PackedValue);
    }

    [Fact]
    public void HalfSingle_ToVector4()
    {
        // arrange
        HalfSingle pixel = TestPixel<HalfSingle>.FromNative(new Vector4(-2F, 0F, 0F, 1F));
        Vector4 expected = new(-2F, 0, 0, 1);

        // act
        Vector4 actual = PixelOperations<HalfSingle>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native);

        // assert
        Assert.Equal(expected, actual);

        Vector4 minimum = PixelOperations<HalfSingle>.Instance.ToVector4(
            Configuration.Default,
            TestPixel<HalfSingle>.FromNative(new Vector4((float)Half.MinValue, 0F, 0F, 1F)),
            PixelVectorRepresentation.Native);

        Assert.Equal((float)Half.MinValue, minimum.X);

        Vector4 maximum = PixelOperations<HalfSingle>.Instance.ToVector4(
            Configuration.Default,
            TestPixel<HalfSingle>.FromNative(new Vector4((float)Half.MaxValue, 0F, 0F, 1F)),
            PixelVectorRepresentation.Native);

        Assert.Equal((float)Half.MaxValue, maximum.X);
    }

    [Fact]
    public void HalfSingle_ToNormalizedVector4()
    {
        Assert.Equal(
            new Vector4((float)Half.MinValue, 0F, 0F, 1F),
            PixelOperations<HalfSingle>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<HalfSingle>.FromNative(new Vector4((float)Half.MinValue, 0F, 0F, 1F)),
                PixelVectorRepresentation.Normalized));

        Assert.Equal(
            new Vector4(0F, 0F, 0F, 1F),
            PixelOperations<HalfSingle>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<HalfSingle>.FromNative(new Vector4(0F, 0F, 0F, 1F)),
                PixelVectorRepresentation.Normalized));

        Assert.Equal(
            new Vector4((float)Half.MaxValue, 0F, 0F, 1F),
            PixelOperations<HalfSingle>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<HalfSingle>.FromNative(new Vector4((float)Half.MaxValue, 0F, 0F, 1F)),
                PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void HalfSingle_FromNormalizedVector4()
    {
        HalfSingle minimum = PixelOperations<HalfSingle>.Instance.FromVector4(
            Configuration.Default,
            new Vector4((float)Half.MinValue, 0F, 0F, 1F),
            PixelVectorRepresentation.Normalized);

        Assert.Equal((ushort)0xFBFF, minimum.PackedValue);

        HalfSingle zero = PixelOperations<HalfSingle>.Instance.FromVector4(
            Configuration.Default,
            new Vector4(0F, 0F, 0F, 1F),
            PixelVectorRepresentation.Normalized);

        Assert.Equal((ushort)0, zero.PackedValue);

        HalfSingle maximum = PixelOperations<HalfSingle>.Instance.FromVector4(
            Configuration.Default,
            new Vector4((float)Half.MaxValue, 0F, 0F, 1F),
            PixelVectorRepresentation.Normalized);

        Assert.Equal((ushort)0x7BFF, maximum.PackedValue);
    }

    [Fact]
    public void HalfSingle_BulkScaledConversionsPreserveFiniteRange() =>
        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            AssertHalfSingleBulkScaledConversionsPreserveFiniteRange,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    private static void AssertHalfSingleBulkScaledConversionsPreserveFiniteRange()
    {
        ushort[] packedValues = [0xFBFF, 0, 0x7BFF];
        Vector4[] scaledValues = [new((float)Half.MinValue, 0F, 0F, 1F), new(0F, 0F, 0F, 1F), new((float)Half.MaxValue, 0F, 0F, 1F)];
        HalfSingle[] source = new HalfSingle[17];
        Vector4[] expectedVectors = new Vector4[source.Length];

        for (int i = 0; i < source.Length; i++)
        {
            int valueIndex = i % packedValues.Length;
            source[i].PackedValue = packedValues[valueIndex];
            expectedVectors[i] = scaledValues[valueIndex];
        }

        Vector4[] actualVectors = new Vector4[source.Length];
        PixelOperations<HalfSingle>.Instance.ToVector4(Configuration.Default, source, actualVectors, PixelVectorRepresentation.Normalized);
        Assert.Equal(expectedVectors, actualVectors);

        Vector4[] destructiveSource = [.. expectedVectors];
        HalfSingle[] actualPixels = new HalfSingle[source.Length];
        PixelOperations<HalfSingle>.Instance.FromVector4(Configuration.Default, destructiveSource, actualPixels, PixelVectorRepresentation.Normalized);
        Assert.Equal(source, actualPixels);
    }

    [Fact]
    public void HalfSingle_PixelInformation()
    {
        PixelTypeInfo info = HalfSingle.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<HalfSingle>() * 8, info.BitsPerPixel);
        Assert.Equal(PixelAlphaRepresentation.None, info.AlphaRepresentation);
        Assert.Equal(PixelColorType.Red, info.ColorType);
        Assert.Equal(PixelColorRange.Extended, info.ColorRange);

        PixelComponentInfo componentInfo = info.ComponentInfo.Value;
        Assert.Equal(1, componentInfo.ComponentCount);
        Assert.Equal(0, componentInfo.Padding);
        Assert.Equal(16, componentInfo.GetComponentPrecision(0));
        Assert.Equal(16, componentInfo.GetMaximumComponentPrecision());
    }
}
