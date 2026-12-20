// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class NormalizedShort2Tests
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
        NormalizedShort2 pixel = new(packed);

        Assert.Equal(packed, pixel.PackedValue);
    }

    [Fact]
    public void NormalizedShort2_PackedValue()
    {
        Assert.Equal(0xE6672CCC, TestPixel<NormalizedShort2>.FromNative(new Vector4(0.35f, -0.2f, 0F, 1F)).PackedValue);
        Assert.Equal(3650751693, TestPixel<NormalizedShort2>.FromNative(new Vector4(0.1f, -0.3f, 0F, 1F)).PackedValue);
        Assert.Equal(0x0U, TestPixel<NormalizedShort2>.FromNative(new Vector4(Vector2.Zero, 0F, 1F)).PackedValue);
        Assert.Equal(0x7FFF7FFFU, TestPixel<NormalizedShort2>.FromNative(new Vector4(Vector2.One, 0F, 1F)).PackedValue);
        Assert.Equal(0x80018001, TestPixel<NormalizedShort2>.FromNative(new Vector4(-Vector2.One, 0F, 1F)).PackedValue);

        // TODO: I don't think this can ever pass since the bytes are already truncated.
        // Assert.Equal(3650751693, n.PackedValue);
    }

    [Fact]
    public void NormalizedShort2_ToVector4_PreservesSignedComponents()
    {
        PixelOperations<NormalizedShort2> ops = PixelOperations<NormalizedShort2>.Instance;
        Assert.Equal(
            new Vector4(Vector2.One, 0F, 1F),
            ops.ToVector4(Configuration.Default, TestPixel<NormalizedShort2>.FromNative(new Vector4(Vector2.One, 0F, 1F)), PixelVectorRepresentation.Native));

        Assert.Equal(
            new Vector4(Vector2.Zero, 0F, 1F),
            ops.ToVector4(Configuration.Default, TestPixel<NormalizedShort2>.FromNative(new Vector4(Vector2.Zero, 0F, 1F)), PixelVectorRepresentation.Native));

        Assert.Equal(
            new Vector4(-Vector2.One, 0F, 1F),
            ops.ToVector4(Configuration.Default, TestPixel<NormalizedShort2>.FromNative(new Vector4(-Vector2.One, 0F, 1F)), PixelVectorRepresentation.Native));

        Assert.Equal(
            new Vector4(Vector2.One, 0F, 1F),
            ops.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedShort2>.FromNative(new Vector4(Vector2.One * 1234.0f, 0F, 1F)),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            new Vector4(-Vector2.One, 0F, 1F),
            ops.ToVector4(
                Configuration.Default,
                TestPixel<NormalizedShort2>.FromNative(new Vector4(Vector2.One * -1234.0f, 0F, 1F)),
                PixelVectorRepresentation.Native));
    }

    [Fact]
    public void NormalizedShort2_MinimumStorageCodeDecodesAsNegativeOne() =>
        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            AssertNormalizedShort2MinimumStorageCodeDecodesAsNegativeOne,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    private static void AssertNormalizedShort2MinimumStorageCodeDecodesAsNegativeOne()
    {
        NormalizedShort2 pixel = new() { PackedValue = 0x80008000 };
        Vector4 expectedNative = new(-1F, -1F, 0F, 1F);
        Vector4 expectedScaled = new(0F, 0F, 0F, 1F);

        Assert.Equal(expectedNative, PixelOperations<NormalizedShort2>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native));
        Assert.Equal(expectedScaled, PixelOperations<NormalizedShort2>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));

        NormalizedShort2[] source = new NormalizedShort2[17];
        Vector4[] native = new Vector4[source.Length];
        Vector4[] scaled = new Vector4[source.Length];
        Array.Fill(source, pixel);

        PixelOperations<NormalizedShort2>.Instance.ToVector4(Configuration.Default, source, native, PixelVectorRepresentation.Native);
        PixelOperations<NormalizedShort2>.Instance.ToVector4(Configuration.Default, source, scaled, PixelVectorRepresentation.Normalized);

        for (int i = 0; i < source.Length; i++)
        {
            Assert.Equal(expectedNative, native[i]);
            Assert.Equal(expectedScaled, scaled[i]);
        }

        Vector4[] destructiveSource = new Vector4[source.Length];
        Array.Fill(destructiveSource, expectedScaled);
        NormalizedShort2[] actualPixels = new NormalizedShort2[source.Length];
        PixelOperations<NormalizedShort2>.Instance.FromVector4(Configuration.Default, destructiveSource, actualPixels, PixelVectorRepresentation.Normalized);
        Assert.All(actualPixels, actual => Assert.Equal(0x80018001U, actual.PackedValue));
    }

    [Fact]
    public void NormalizedShort2_ToNormalizedVector4()
    {
        // arrange
        NormalizedShort2 short2 = TestPixel<NormalizedShort2>.FromNative(new Vector4(-Vector2.One, 0F, 1F));

        // act
        Vector4 actual = PixelOperations<NormalizedShort2>.Instance.ToVector4(Configuration.Default, short2, PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(0, actual.X);
        Assert.Equal(0, actual.Y);
        Assert.Equal(0, actual.Z);
        Assert.Equal(1, actual.W);
    }

    [Fact]
    public void NormalizedShort2_FromNormalizedVector4()
    {
        // arrange
        Vector4 scaled = PixelOperations<NormalizedShort2>.Instance.ToVector4(
            Configuration.Default,
            TestPixel<NormalizedShort2>.FromNative(new Vector4(-Vector2.One, 0F, 1F)),
            PixelVectorRepresentation.Normalized);

        const uint expected = 0x80018001;

        // act
        NormalizedShort2 short2 = PixelOperations<NormalizedShort2>.Instance.FromVector4(Configuration.Default, scaled, PixelVectorRepresentation.Normalized);
        uint actual = short2.PackedValue;

        // assert
        Assert.Equal(expected, actual);
        Vector4 value = new(float.NaN, float.PositiveInfinity, 0F, 1F);
        Assert.Equal(
            0x7FFF8001U,
            PixelOperations<NormalizedShort2>.Instance.FromVector4(Configuration.Default, value, PixelVectorRepresentation.Normalized).PackedValue);
    }

    [Fact]
    public void NormalizedShort2_FromBgra5551()
    {
        // arrange
        Vector4 expected = new(1, 1, 0, 1);

        // act
        NormalizedShort2 normalizedShort2 = PixelOperations<NormalizedShort2>.Instance.From(Configuration.Default, new Bgra5551(ushort.MaxValue));

        // assert
        Assert.Equal(expected, PixelOperations<NormalizedShort2>.Instance.ToVector4(Configuration.Default, normalizedShort2, PixelVectorRepresentation.Native));
    }

    [Fact]
    public void NormalizedShort2_PixelInformation()
    {
        PixelTypeInfo info = NormalizedShort2.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<NormalizedShort2>() * 8, info.BitsPerPixel);
        Assert.Equal(PixelAlphaRepresentation.None, info.AlphaRepresentation);
        Assert.Equal(PixelColorType.Red | PixelColorType.Green, info.ColorType);
        Assert.Equal(PixelColorRange.Sdr, info.ColorRange);

        PixelComponentInfo componentInfo = info.ComponentInfo.Value;
        Assert.Equal(2, componentInfo.ComponentCount);
        Assert.Equal(0, componentInfo.Padding);
        Assert.Equal(16, componentInfo.GetComponentPrecision(0));
        Assert.Equal(16, componentInfo.GetComponentPrecision(1));
        Assert.Equal(16, componentInfo.GetMaximumComponentPrecision());
    }
}
