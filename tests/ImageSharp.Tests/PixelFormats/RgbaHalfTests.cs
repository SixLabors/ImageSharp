// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.PixelFormats;

/// <summary>
/// Tests the half-precision RGBA pixel formats.
/// </summary>
[Trait("Category", "PixelFormats")]
public class RgbaHalfTests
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
        RgbaHalf pixel = new(packed);

        Assert.Equal(packed, pixel.PackedValue);
    }

    /// <summary>
    /// Verifies that the unassociated format has the native layout required by RGBA half-precision surfaces.
    /// </summary>
    [Fact]
    public void RgbaHalfHasRgbaBinary16Layout()
    {
        RgbaHalf pixel = PixelOperations<RgbaHalf>.Instance.FromVector4WithoutCompanding(
            Configuration.Default,
            new Vector4(.25F, .5F, .75F, 1F),
            PixelVectorRepresentation.Native);

        ulong expected = BitConverter.HalfToUInt16Bits((Half).25F)
            | ((ulong)BitConverter.HalfToUInt16Bits((Half).5F) << 16)
            | ((ulong)BitConverter.HalfToUInt16Bits((Half).75F) << 32)
            | ((ulong)BitConverter.HalfToUInt16Bits((Half)1F) << 48);

        Assert.Equal(8, Unsafe.SizeOf<RgbaHalf>());
        Assert.Equal(expected, pixel.PackedValue);
        Assert.Equal(
            new Vector4(.25F, .5F, .75F, 1F),
            PixelOperations<RgbaHalf>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native));

        Assert.Equal(
            PixelOperations<RgbaHalf>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native),
            PixelOperations<RgbaHalf>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
    }

    /// <summary>
    /// Verifies that zero-filled half-precision storage represents transparent black without affine remapping.
    /// </summary>
    [Fact]
    public void RgbaHalfDefaultIsTransparentBlack()
    {
        RgbaHalf pixel = default;

        Assert.Equal(Vector4.Zero, PixelOperations<RgbaHalf>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native));
        Assert.Equal(Vector4.Zero, PixelOperations<RgbaHalf>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
    }

    /// <summary>
    /// Verifies that scaled input retains finite values outside the unit interval.
    /// </summary>
    [Fact]
    public void RgbaHalfFromNormalizedVector4PreservesHdrValues()
    {
        RgbaHalf pixel = PixelOperations<RgbaHalf>.Instance.FromVector4(
            Configuration.Default,
            new Vector4(-1F, .5F, 2F, 1F),
            PixelVectorRepresentation.Normalized);

        Assert.Equal(
            new Vector4(-1F, .5F, 2F, 1F),
            PixelOperations<RgbaHalf>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
    }

    /// <summary>
    /// Verifies that the associated format stores associated half-precision components in the same RGBA order.
    /// </summary>
    [Fact]
    public void RgbaHalfPHasAssociatedRgbaBinary16Layout()
    {
        RgbaHalfP pixel = PixelOperations<RgbaHalfP>.Instance.FromVector4WithoutCompanding(
            Configuration.Default,
            new Vector4(.125F, .25F, .375F, .5F),
            PixelVectorRepresentation.Native);

        ulong expected = BitConverter.HalfToUInt16Bits((Half).125F)
            | ((ulong)BitConverter.HalfToUInt16Bits((Half).25F) << 16)
            | ((ulong)BitConverter.HalfToUInt16Bits((Half).375F) << 32)
            | ((ulong)BitConverter.HalfToUInt16Bits((Half).5F) << 48);

        Assert.Equal(8, Unsafe.SizeOf<RgbaHalfP>());
        Assert.Equal(expected, pixel.PackedValue);
        Assert.Equal(
            new Vector4(.125F, .25F, .375F, .5F),
            PixelOperations<RgbaHalfP>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.AssociatedNormalized));
    }

    /// <summary>
    /// Verifies that zero-filled associated half-precision storage represents transparent black.
    /// </summary>
    [Fact]
    public void RgbaHalfPDefaultIsTransparentBlack()
    {
        RgbaHalfP pixel = default;

        Assert.Equal(Vector4.Zero, PixelOperations<RgbaHalfP>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Native));
        Assert.Equal(Vector4.Zero, PixelOperations<RgbaHalfP>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.Normalized));
        Assert.Equal(
            Vector4.Zero,
            PixelOperations<RgbaHalfP>.Instance.ToVector4(Configuration.Default, pixel, PixelVectorRepresentation.UnassociatedNormalized));
    }

    /// <summary>
    /// Verifies that association uses the alpha value that survives half-precision quantization.
    /// </summary>
    [Fact]
    public void RgbaHalfPQuantizesAlphaBeforeAssociation()
    {
        Vector4 source = new(.75F, .5F, .25F, 1F / 3F);
        float storedAlpha = (float)(Half)source.W;
        RgbaHalfP pixel = PixelOperations<RgbaHalfP>.Instance.FromVector4(Configuration.Default, source, PixelVectorRepresentation.UnassociatedNormalized);

        Assert.Equal((Half)(source.X * storedAlpha), pixel.R);
        Assert.Equal((Half)(source.Y * storedAlpha), pixel.G);
        Assert.Equal((Half)(source.Z * storedAlpha), pixel.B);
        Assert.Equal((Half)storedAlpha, pixel.A);
    }

    /// <summary>
    /// Verifies every bulk representation path against its scalar pixel contract at each SIMD width and tail boundary.
    /// </summary>
    [Fact]
    public void RgbaHalfBulkConversionsMatchScalarAcrossHardwareWidths()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            static () => AssertBulkConversionsMatchScalar<RgbaHalf>(),
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Verifies every associated bulk representation path against its scalar pixel contract at each SIMD width and tail boundary.
    /// </summary>
    [Fact]
    public void RgbaHalfPBulkConversionsMatchScalarAcrossHardwareWidths()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            static () => AssertBulkConversionsMatchScalar<RgbaHalfP>(),
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Verifies the declared component precision and alpha representation for the unassociated format.
    /// </summary>
    [Fact]
    public void RgbaHalfPixelInformationIsCorrect() => AssertPixelInformation<RgbaHalf>(PixelAlphaRepresentation.Unassociated);

    /// <summary>
    /// Verifies the declared component precision and alpha representation for the associated format.
    /// </summary>
    [Fact]
    public void RgbaHalfPPixelInformationIsCorrect() => AssertPixelInformation<RgbaHalfP>(PixelAlphaRepresentation.Associated);

    /// <summary>
    /// Compares bulk conversions with the corresponding scalar pixel operations for representative vector widths and remainders.
    /// </summary>
    /// <typeparam name="TPixel">The half-precision pixel format to test.</typeparam>
    private static void AssertBulkConversionsMatchScalar<TPixel>()
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int[] lengths = [0, 1, 2, 3, 4, 5, 7, 8, 9, 15, 16, 17, 259];
        bool nativeAssociated = TPixel.GetPixelTypeInfo().AlphaRepresentation == PixelAlphaRepresentation.Associated;
        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
        PixelVectorRepresentation[] representations = Enum.GetValues<PixelVectorRepresentation>();

        foreach (int length in lengths)
        {
            TPixel[] pixels = new TPixel[length];

            for (int i = 0; i < length; i++)
            {
                pixels[i] = operations.FromVector4(
                    Configuration.Default,
                    CreateUnassociatedVector(i),
                    PixelVectorRepresentation.UnassociatedNormalized);
            }

            foreach (PixelVectorRepresentation representation in representations)
            {
                // Check native alpha against the explicit alpha mode of the pixel format.
                PixelVectorRepresentation expected = representation switch
                {
                    PixelVectorRepresentation.Native => nativeAssociated
                        ? PixelVectorRepresentation.Associated
                        : PixelVectorRepresentation.Unassociated,
                    PixelVectorRepresentation.Normalized => nativeAssociated
                        ? PixelVectorRepresentation.AssociatedNormalized
                        : PixelVectorRepresentation.UnassociatedNormalized,
                    _ => representation
                };

                Vector4[] expectedVectors = new Vector4[length];
                Vector4[] actualVectors = new Vector4[length];
                Vector4[] sourceVectors = new Vector4[length];
                TPixel[] expectedPixels = new TPixel[length];
                TPixel[] actualPixels = new TPixel[length];

                for (int i = 0; i < length; i++)
                {
                    expectedVectors[i] = operations.ToVector4(Configuration.Default, pixels[i], expected);
                    sourceVectors[i] = CreateUnassociatedVector(i + 19);

                    if (expected is PixelVectorRepresentation.Associated or PixelVectorRepresentation.AssociatedNormalized)
                    {
                        sourceVectors[i] = Numerics.Premultiply(sourceVectors[i]);
                    }

                    expectedPixels[i] = operations.FromVector4(Configuration.Default, sourceVectors[i], expected);
                }

                operations.ToVector4(Configuration.Default, pixels, actualVectors, representation);
                operations.FromVector4(Configuration.Default, sourceVectors, actualPixels, representation);

                Assert.Equal(expectedVectors, actualVectors);
                Assert.Equal(expectedPixels, actualPixels);
            }
        }
    }

    /// <summary>
    /// Creates a deterministic unassociated unit-range vector for bulk conversion tests.
    /// </summary>
    /// <param name="index">The source index used to vary the component values.</param>
    /// <returns>The generated vector.</returns>
    private static Vector4 CreateUnassociatedVector(int index)
        => new(
            ((index * 37) % 101) / 100F,
            ((index * 53) % 101) / 100F,
            ((index * 71) % 101) / 100F,
            ((index * 89) % 101) / 100F);

    /// <summary>
    /// Verifies the component layout and alpha metadata exposed by a half-precision pixel format.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format to inspect.</typeparam>
    /// <param name="alphaRepresentation">The expected alpha representation.</param>
    private static void AssertPixelInformation<TPixel>(PixelAlphaRepresentation alphaRepresentation)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        PixelTypeInfo info = TPixel.GetPixelTypeInfo();
        PixelComponentInfo componentInfo = info.ComponentInfo.Value;

        Assert.Equal(64, info.BitsPerPixel);
        Assert.Equal(alphaRepresentation, info.AlphaRepresentation);
        Assert.Equal(PixelColorType.RGB | PixelColorType.Alpha, info.ColorType);
        Assert.Equal(PixelColorRange.Extended, info.ColorRange);
        Assert.Equal(4, componentInfo.ComponentCount);
        Assert.Equal(0, componentInfo.Padding);

        for (int i = 0; i < componentInfo.ComponentCount; i++)
        {
            Assert.Equal(16, componentInfo.GetComponentPrecision(i));
        }
    }
}

/// <summary>
/// Applies the shared associated-alpha contract to <see cref="RgbaHalfP"/>.
/// </summary>
public class RgbaHalfPAssociatedAlphaTests : AssociatedAlphaPixelTests<RgbaHalfP>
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
        RgbaHalfP pixel = new(packed);

        Assert.Equal(packed, pixel.PackedValue);
    }

    /// <inheritdoc />
    protected override PixelColorRange ExpectedColorRange => PixelColorRange.Extended;
}
