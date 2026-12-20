// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class HalfVector2Tests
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
        HalfVector2 pixel = new(packed);

        Assert.Equal(packed, pixel.PackedValue);
    }

    [Fact]
    public void HalfVector2_PackedValue()
    {
        Assert.Equal(0u, TestPixel<HalfVector2>.FromNative(new Vector4(Vector2.Zero, 0F, 1F)).PackedValue);
        Assert.Equal(1006648320u, TestPixel<HalfVector2>.FromNative(new Vector4(Vector2.One, 0F, 1F)).PackedValue);
        Assert.Equal(3033345638u, TestPixel<HalfVector2>.FromNative(new Vector4(0.1f, -0.3f, 0F, 1F)).PackedValue);
    }

    [Fact]
    public void HalfVector2_ToVector4_PreservesSignedComponents()
    {
        PixelOperations<HalfVector2> ops = PixelOperations<HalfVector2>.Instance;
        Assert.Equal(
            new Vector4(Vector2.Zero, 0F, 1F),
            ops.ToVector4(Configuration.Default, TestPixel<HalfVector2>.FromNative(new Vector4(Vector2.Zero, 0F, 1F)), PixelVectorRepresentation.Native));

        Assert.Equal(
            new Vector4(Vector2.One, 0F, 1F),
            ops.ToVector4(Configuration.Default, TestPixel<HalfVector2>.FromNative(new Vector4(Vector2.One, 0F, 1F)), PixelVectorRepresentation.Native));

        Assert.Equal(
            new Vector4(Vector2.UnitX, 0F, 1F),
            ops.ToVector4(Configuration.Default, TestPixel<HalfVector2>.FromNative(new Vector4(Vector2.UnitX, 0F, 1F)), PixelVectorRepresentation.Native));

        Assert.Equal(
            new Vector4(Vector2.UnitY, 0F, 1F),
            ops.ToVector4(Configuration.Default, TestPixel<HalfVector2>.FromNative(new Vector4(Vector2.UnitY, 0F, 1F)), PixelVectorRepresentation.Native));

        Assert.Equal(
            new Vector4(-2F, 4F, 0F, 1F),
            ops.ToVector4(Configuration.Default, TestPixel<HalfVector2>.FromNative(new Vector4(-2F, 4F, 0F, 1F)), PixelVectorRepresentation.Native));

        Assert.Equal(
            new Vector4((float)Half.MinValue, (float)Half.MaxValue, 0F, 1F),
            ops.ToVector4(
                Configuration.Default,
                TestPixel<HalfVector2>.FromNative(new Vector4((float)Half.MinValue, (float)Half.MaxValue, 0F, 1F)),
                PixelVectorRepresentation.Native));
    }

    [Fact]
    public void HalfVector2_ToNormalizedVector4()
    {
        // arrange
        HalfVector2 halfVector = TestPixel<HalfVector2>.FromNative(new Vector4((float)Half.MinValue, (float)Half.MaxValue, 0F, 1F));

        // act
        Vector4 actual = PixelOperations<HalfVector2>.Instance.ToVector4(Configuration.Default, halfVector, PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal((float)Half.MinValue, actual.X);
        Assert.Equal((float)Half.MaxValue, actual.Y);
        Assert.Equal(0, actual.Z);
        Assert.Equal(1, actual.W);
    }

    [Fact]
    public void HalfVector2_FromNormalizedVector4()
    {
        // arrange
        Vector4 scaled = new((float)Half.MinValue, (float)Half.MaxValue, 0F, 1F);
        const uint expected = 0x7BFF_FBFF;

        // act
        HalfVector2 halfVector = PixelOperations<HalfVector2>.Instance.FromVector4(Configuration.Default, scaled, PixelVectorRepresentation.Normalized);
        uint actual = halfVector.PackedValue;

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void HalfVector2_BulkScaledConversionsPreserveFiniteRange() =>
        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            AssertHalfVector2BulkScaledConversionsPreserveFiniteRange,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    private static void AssertHalfVector2BulkScaledConversionsPreserveFiniteRange()
    {
        HalfVector2 pixel = new() { PackedValue = 0x7BFF_FBFF };
        HalfVector2[] source = new HalfVector2[17];
        Vector4[] expectedVectors = new Vector4[source.Length];
        Array.Fill(source, pixel);
        Array.Fill(expectedVectors, new Vector4((float)Half.MinValue, (float)Half.MaxValue, 0F, 1F));

        Vector4[] actualVectors = new Vector4[source.Length];
        PixelOperations<HalfVector2>.Instance.ToVector4(Configuration.Default, source, actualVectors, PixelVectorRepresentation.Normalized);
        Assert.Equal(expectedVectors, actualVectors);

        Vector4[] destructiveSource = [.. expectedVectors];
        HalfVector2[] actualPixels = new HalfVector2[source.Length];
        PixelOperations<HalfVector2>.Instance.FromVector4(Configuration.Default, destructiveSource, actualPixels, PixelVectorRepresentation.Normalized);
        Assert.Equal(source, actualPixels);
    }

    [Fact]
    public void HalfVector2_ToVector4()
    {
        // arrange
        HalfVector2 halfVector = TestPixel<HalfVector2>.FromNative(new Vector4(.5F, .25F, 0F, 1F));
        Vector4 expected = new(0.5f, .25F, 0, 1);

        // act
        Vector4 actual = PixelOperations<HalfVector2>.Instance.ToVector4(Configuration.Default, halfVector, PixelVectorRepresentation.Native);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void HalfVector2_FromBgra5551()
    {
        // act
        HalfVector2 pixel = PixelOperations<HalfVector2>.Instance.From(Configuration.Default, new Bgra5551(ushort.MaxValue));

        // assert
        Vector4 actual = PixelOperations<HalfVector2>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized);
        Assert.Equal(1F, actual.X);
        Assert.Equal(1F, actual.Y);
        Assert.Equal(0, actual.Z);
        Assert.Equal(1, actual.W);
    }

    [Fact]
    public void HalfVector2_PixelInformation()
    {
        PixelTypeInfo info = HalfVector2.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<HalfVector2>() * 8, info.BitsPerPixel);
        Assert.Equal(PixelAlphaRepresentation.None, info.AlphaRepresentation);
        Assert.Equal(PixelColorType.Red | PixelColorType.Green, info.ColorType);
        Assert.Equal(PixelColorRange.Extended, info.ColorRange);

        PixelComponentInfo componentInfo = info.ComponentInfo.Value;
        Assert.Equal(2, componentInfo.ComponentCount);
        Assert.Equal(0, componentInfo.Padding);
        Assert.Equal(16, componentInfo.GetComponentPrecision(0));
        Assert.Equal(16, componentInfo.GetComponentPrecision(1));
        Assert.Equal(16, componentInfo.GetMaximumComponentPrecision());
    }
}
