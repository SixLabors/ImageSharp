// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class HalfVector4Tests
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
        HalfVector4 pixel = new(packed);

        Assert.Equal(packed, pixel.PackedValue);
    }

    [Fact]
    public void HalfVector4_PackedValue()
    {
        Assert.Equal(0uL, TestPixel<HalfVector4>.FromNative(Vector4.Zero).PackedValue);
        Assert.Equal(4323521613979991040uL, TestPixel<HalfVector4>.FromNative(Vector4.One).PackedValue);
        Assert.Equal(13547034390470638592uL, TestPixel<HalfVector4>.FromNative(-Vector4.One).PackedValue);
        Assert.Equal(15360uL, TestPixel<HalfVector4>.FromNative(Vector4.UnitX).PackedValue);
        Assert.Equal(1006632960uL, TestPixel<HalfVector4>.FromNative(Vector4.UnitY).PackedValue);
        Assert.Equal(65970697666560uL, TestPixel<HalfVector4>.FromNative(Vector4.UnitZ).PackedValue);
        Assert.Equal(4323455642275676160uL, TestPixel<HalfVector4>.FromNative(Vector4.UnitW).PackedValue);
        Assert.Equal(4035285078724390502uL, TestPixel<HalfVector4>.FromNative(new Vector4(0.1f, 0.3f, 0.4f, 0.5f)).PackedValue);
    }

    [Fact]
    public void HalfVector4_ToVector4()
    {
        Assert.Equal(
            Vector4.Zero,
            PixelOperations<HalfVector4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<HalfVector4>.FromNative(Vector4.Zero),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.One,
            PixelOperations<HalfVector4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<HalfVector4>.FromNative(Vector4.One),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            -Vector4.One,
            PixelOperations<HalfVector4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<HalfVector4>.FromNative(-Vector4.One),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitX,
            PixelOperations<HalfVector4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<HalfVector4>.FromNative(Vector4.UnitX),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitY,
            PixelOperations<HalfVector4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<HalfVector4>.FromNative(Vector4.UnitY),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitZ,
            PixelOperations<HalfVector4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<HalfVector4>.FromNative(Vector4.UnitZ),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            Vector4.UnitW,
            PixelOperations<HalfVector4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<HalfVector4>.FromNative(Vector4.UnitW),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            new Vector4(-2F, 4F, .5F, 8F),
            PixelOperations<HalfVector4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<HalfVector4>.FromNative(new Vector4(-2F, 4F, .5F, 8F)),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            new Vector4((float)Half.MinValue, (float)Half.MaxValue, (float)Half.MinValue, (float)Half.MaxValue),
            PixelOperations<HalfVector4>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<HalfVector4>.FromNative(new Vector4(
                    (float)Half.MinValue,
                    (float)Half.MaxValue,
                    (float)Half.MinValue,
                    (float)Half.MaxValue)),
                PixelVectorRepresentation.Native));
    }

    [Fact]
    public void HalfVector4_ToNormalizedVector4()
    {
        // arrange
        Vector4 expected = new((float)Half.MinValue, 0F, (float)Half.MaxValue, 0F);
        HalfVector4 pixel = TestPixel<HalfVector4>.FromNative(new Vector4((float)Half.MinValue, 0F, (float)Half.MaxValue, (float)Half.MinValue));

        // act
        Vector4 actual = PixelOperations<HalfVector4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void HalfVector4_FromNormalizedVector4()
    {
        // arrange
        Vector4 scaled = new((float)Half.MinValue, -32752F, 0F, (float)Half.MaxValue);

        // The low word stores red. The normalized alpha saturates at one (0x3C00).
        const ulong expected = 0x3C00_0000_F7FF_FBFF;

        // act
        HalfVector4 pixel = PixelOperations<HalfVector4>.Instance.FromVector4(Configuration.Default, scaled, PixelVectorRepresentation.Normalized);
        ulong actual = pixel.PackedValue;

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void HalfVector4_BulkScaledConversionsPreserveFiniteRange() =>
        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            AssertHalfVector4BulkScaledConversionsPreserveFiniteRange,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    private static void AssertHalfVector4BulkScaledConversionsPreserveFiniteRange()
    {
        const ulong packedValue = 0xFBFF_7BFF_0000_FBFF;
        HalfVector4 pixel = new() { PackedValue = packedValue };
        HalfVector4[] source = new HalfVector4[17];
        Vector4[] expectedVectors = new Vector4[source.Length];
        Array.Fill(source, pixel);
        Array.Fill(expectedVectors, new Vector4((float)Half.MinValue, 0F, (float)Half.MaxValue, 0F));

        Vector4[] actualVectors = new Vector4[source.Length];
        PixelOperations<HalfVector4>.Instance.ToVector4(Configuration.Default, source, actualVectors, PixelVectorRepresentation.Normalized);
        Assert.Equal(expectedVectors, actualVectors);

        Vector4[] destructiveSource = [.. expectedVectors];
        HalfVector4[] actualPixels = new HalfVector4[source.Length];
        PixelOperations<HalfVector4>.Instance.FromVector4(Configuration.Default, destructiveSource, actualPixels, PixelVectorRepresentation.Normalized);

        // Color conversion retains the HDR RGB limits and replaces the invalid negative opacity with zero.
        HalfVector4 expectedPixel = new(0x0000_7BFF_0000_FBFF);
        Assert.All(actualPixels, actual => Assert.Equal(expectedPixel, actual));
    }

    [Fact]
    public void HalfVector4_FromBgra5551()
    {
        // arrange
        Vector4 expected = Vector4.One;

        // act
        HalfVector4 pixel = PixelOperations<HalfVector4>.Instance.From(Configuration.Default, new Bgra5551(ushort.MaxValue));

        // assert
        Assert.Equal(expected, PixelOperations<HalfVector4>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void HalfVector4_PixelInformation()
    {
        PixelTypeInfo info = HalfVector4.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<HalfVector4>() * 8, info.BitsPerPixel);
        Assert.Equal(PixelAlphaRepresentation.Unassociated, info.AlphaRepresentation);
        Assert.Equal(PixelColorType.RGB | PixelColorType.Alpha, info.ColorType);
        Assert.Equal(PixelColorRange.Extended, info.ColorRange);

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
