// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

[Trait("Category", "PixelFormats")]
public class Short2Tests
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
        Short2 pixel = new(packed);

        Assert.Equal(packed, pixel.PackedValue);
    }

    [Fact]
    public void Short2_PackedValues()
    {
        // Test ordering
        Assert.Equal(0x361d2db1U, TestPixel<Short2>.FromNative(new Vector4(0x2db1, 0x361d, 0F, 1F)).PackedValue);
        Assert.Equal(4294639744, TestPixel<Short2>.FromNative(new Vector4(127.5f, -5.3f, 0F, 1F)).PackedValue);

        // Test the limits.
        Assert.Equal(0x0U, TestPixel<Short2>.FromNative(new Vector4(Vector2.Zero, 0F, 1F)).PackedValue);
        Assert.Equal(0x7FFF7FFFU, TestPixel<Short2>.FromNative(new Vector4(Vector2.One * 0x7FFF, 0F, 1F)).PackedValue);
        Assert.Equal(0x80008000, TestPixel<Short2>.FromNative(new Vector4(Vector2.One * -0x8000, 0F, 1F)).PackedValue);
    }

    [Fact]
    public void Short2_ToVector4()
    {
        PixelOperations<Short2> ops = PixelOperations<Short2>.Instance;
        Assert.Equal(
            new Vector4(0x7FFF, 0x7FFF, 0, 1),
            ops.ToVector4(Configuration.Default, TestPixel<Short2>.FromNative(new Vector4(Vector2.One * 0x7FFF, 0F, 1F)), PixelVectorRepresentation.Native));

        Assert.Equal(
            new Vector4(0, 0, 0, 1),
            ops.ToVector4(Configuration.Default, TestPixel<Short2>.FromNative(new Vector4(Vector2.Zero, 0F, 1F)), PixelVectorRepresentation.Native));

        Assert.Equal(
            new Vector4(-0x8000, -0x8000, 0, 1),
            ops.ToVector4(Configuration.Default, TestPixel<Short2>.FromNative(new Vector4(Vector2.One * -0x8000, 0F, 1F)), PixelVectorRepresentation.Native));

        Assert.Equal(
            new Vector4(0x7FFF, 0, 0, 1),
            ops.ToVector4(Configuration.Default, TestPixel<Short2>.FromNative(new Vector4(Vector2.UnitX * 0x7FFF, 0F, 1F)), PixelVectorRepresentation.Native));

        Assert.Equal(
            new Vector4(0, 0x7FFF, 0, 1),
            ops.ToVector4(Configuration.Default, TestPixel<Short2>.FromNative(new Vector4(Vector2.UnitY * 0x7FFF, 0F, 1F)), PixelVectorRepresentation.Native));
    }

    [Fact]
    public void Short2_Clamping()
    {
        PixelOperations<Short2> operations = PixelOperations<Short2>.Instance;
        Assert.Equal(
            new Vector4(0x7FFF, 0x7FFF, 0, 1),
            operations.ToVector4(
                Configuration.Default,
                TestPixel<Short2>.FromNative(new Vector4(Vector2.One * 1234567.0f, 0F, 1F)),
                PixelVectorRepresentation.Native));

        Assert.Equal(
            new Vector4(-0x8000, -0x8000, 0, 1),
            operations.ToVector4(
                Configuration.Default,
                TestPixel<Short2>.FromNative(new Vector4(Vector2.One * -1234567.0f, 0F, 1F)),
                PixelVectorRepresentation.Native));

        Short2 pixel = operations.FromVector4(
            Configuration.Default,
            new Vector4(float.NaN, float.PositiveInfinity, 0F, 1F),
            PixelVectorRepresentation.Normalized);

        Assert.Equal(0x7FFF8000U, pixel.PackedValue);
    }

    [Fact]
    public void Short2_ToNormalizedVector4()
    {
        Assert.Equal(
            new Vector4(1F, 1F, 0F, 1F),
            PixelOperations<Short2>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Short2>.FromNative(new Vector4(Vector2.One * short.MaxValue, 0F, 1F)),
                PixelVectorRepresentation.Normalized));

        Assert.Equal(
            new Vector4(0F, 0F, 0F, 1F),
            PixelOperations<Short2>.Instance.ToVector4(
                Configuration.Default,
                TestPixel<Short2>.FromNative(new Vector4(Vector2.One * short.MinValue, 0F, 1F)),
                PixelVectorRepresentation.Normalized));
    }

    [Fact]
    public void Short2_FromNormalizedVector4()
    {
        Assert.Equal(
            0x80008000U,
            PixelOperations<Short2>.Instance.FromVector4(Configuration.Default, new Vector4(0F, 0F, 0F, 1F), PixelVectorRepresentation.Normalized).PackedValue);

        Assert.Equal(
            0x7FFF7FFFU,
            PixelOperations<Short2>.Instance.FromVector4(Configuration.Default, Vector4.One, PixelVectorRepresentation.Normalized).PackedValue);
    }

    [Fact]
    public void Short2_BulkScaledConversionsCoverFullSignedRange() =>
        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            AssertShort2BulkScaledConversionsCoverFullSignedRange,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    private static void AssertShort2BulkScaledConversionsCoverFullSignedRange()
    {
        const int length = 17;
        Short2[] source = new Short2[length];
        Vector4[] expectedVectors = new Vector4[length];

        for (int i = 0; i < length; i++)
        {
            bool minimum = (i & 1) == 0;
            source[i].PackedValue = minimum ? 0x80008000U : 0x7FFF7FFFU;
            expectedVectors[i] = minimum ? new Vector4(0F, 0F, 0F, 1F) : new Vector4(1F, 1F, 0F, 1F);
        }

        Vector4[] actualVectors = new Vector4[length];
        PixelOperations<Short2>.Instance.ToVector4(Configuration.Default, source, actualVectors, PixelVectorRepresentation.Normalized);
        Assert.Equal(expectedVectors, actualVectors);

        Vector4[] destructiveSource = [.. expectedVectors];
        Short2[] actualPixels = new Short2[length];
        PixelOperations<Short2>.Instance.FromVector4(Configuration.Default, destructiveSource, actualPixels, PixelVectorRepresentation.Normalized);
        Assert.Equal(source, actualPixels);
    }

    [Fact]
    public void Short2_ToRgba32()
    {
        // arrange
        Short2 short2 = TestPixel<Short2>.FromNative(new Vector4(127.5f, -5.3f, 0F, 1F));
        Rgba32 expected = new(128, 127, 0, 255);

        // act
        Rgba32 actual = PixelOperations<Short2>.Instance.To<Rgba32>(Configuration.Default, short2);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Short2_FromRgba32_ToRgba32()
    {
        // arrange
        Rgba32 expected = new(20, 38, 0, 255);

        // act
        Short2 short2 = PixelOperations<Short2>.Instance.From(Configuration.Default, expected);
        Rgba32 actual = PixelOperations<Short2>.Instance.To<Rgba32>(Configuration.Default, short2);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Short2_FromRgb48()
    {
        // arrange
        Rgb48 expected = new(65535, 65535, 0);

        // act
        Short2 input = PixelOperations<Short2>.Instance.From(Configuration.Default, expected);
        Rgb48 actual = PixelOperations<Rgb48>.Instance.FromVector4(
            Configuration.Default,
            PixelOperations<Short2>.Instance.ToVector4(
                Configuration.Default,
                input,
                PixelVectorRepresentation.Normalized),
            PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Short2_FromRgba64()
    {
        // arrange
        Rgba64 expected = new(65535, 65535, 0, 65535);

        // act
        Short2 input = PixelOperations<Short2>.Instance.From(Configuration.Default, expected);
        Rgba64 actual = PixelOperations<Rgba64>.Instance.FromVector4(
            Configuration.Default,
            PixelOperations<Short2>.Instance.ToVector4(
                Configuration.Default,
                input,
                PixelVectorRepresentation.Normalized),
            PixelVectorRepresentation.Normalized);

        // assert
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Short2_FromBgra5551()
    {
        // act
        Short2 short2 = PixelOperations<Short2>.Instance.From(Configuration.Default, new Bgra5551(ushort.MaxValue));

        // assert
        Vector4 actual = PixelOperations<Short2>.Instance.ToVector4(Configuration.Default, short2, PixelVectorRepresentation.Normalized);
        Assert.Equal(1, actual.X);
        Assert.Equal(1, actual.Y);
        Assert.Equal(0, actual.Z);
        Assert.Equal(1, actual.W);
    }

    [Fact]
    public void Short2_PixelInformation()
    {
        PixelTypeInfo info = Short2.GetPixelTypeInfo();
        Assert.Equal(Unsafe.SizeOf<Short2>() * 8, info.BitsPerPixel);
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
