// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.Formats.Exr;
using SixLabors.ImageSharp.Formats.Exr.Constants;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Effects;
using SixLabors.ImageSharp.Tests.TestUtilities;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;

namespace SixLabors.ImageSharp.Tests.Processing.Processors.Effects;

/// <summary>
/// Tests <see cref="TurbulenceProcessor"/>.
/// </summary>
[Trait("Category", "Processors")]
[GroupOutput("Effects")]
public class TurbulenceTest
{
    public const PixelTypes CommonPixelTypes =
        PixelTypes.Rgba32 |
        PixelTypes.Bgra32 |
        PixelTypes.Rgba32P |
        PixelTypes.Rgb24 |
        PixelTypes.Rgba64 |
        PixelTypes.RgbaVector;

    public static readonly TheoryData<TurbulenceType> TurbulenceTypes = new()
    {
        TurbulenceType.Turbulence,
        TurbulenceType.FractalNoise
    };

    /// <summary>
    /// Verifies both <see cref="TurbulenceType.Turbulence"/> and <see cref="TurbulenceType.FractalNoise"/>
    /// against reference outputs.
    /// </summary>
    /// <typeparam name="TPixel">The target pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    /// <param name="type">The noise mode.</param>
    [Theory]
    [WithBlankImages(nameof(TurbulenceTypes), 128, 128, PixelTypes.Rgba32)]
    public void ApplyTurbulence<TPixel>(TestImageProvider<TPixel> provider, TurbulenceType type)
        where TPixel : unmanaged, IPixel<TPixel> => provider.RunValidatingProcessorTest(
            x => x.Turbulence(type, 0.04F, 4, 2),
            testOutputDetails: type.ToString(),
            appendPixelTypeToFileName: false);

    /// <summary>
    /// Verifies anisotropic frequencies and tile stitching against reference outputs.
    /// </summary>
    /// <typeparam name="TPixel">The target pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    /// <param name="stitchTiles"><see langword="true"/> to wrap the tile lattice, or <see langword="false"/>.</param>
    [Theory]
    [WithBlankImages(128, 128, PixelTypes.Rgba32, false)]
    [WithBlankImages(128, 128, PixelTypes.Rgba32, true)]
    public void ApplyTurbulenceAnisotropic<TPixel>(TestImageProvider<TPixel> provider, bool stitchTiles)
        where TPixel : unmanaged, IPixel<TPixel> => provider.RunValidatingProcessorTest(
            x => x.Turbulence(TurbulenceType.FractalNoise, 0.025F, 0.09F, 4, 5, stitchTiles),
            testOutputDetails: stitchTiles ? "Stitched" : "Unstitched",
            appendPixelTypeToFileName: false);

    /// <summary>
    /// Verifies that <see cref="TurbulenceExtensions.Turbulence(IImageProcessingContext, TurbulenceType, float, int, int, Rectangle)"/>
    /// modifies only pixels inside the target rectangle.
    /// </summary>
    /// <typeparam name="TPixel">The target pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithFile(TestImages.Png.CalliphoraPartial, PixelTypes.Rgba32)]
    public void TurbulenceInBox<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel> => provider.RunRectangleConstrainedValidatingProcessorTest(
            (x, rect) => x.Turbulence(TurbulenceType.FractalNoise, 0.05F, 4, 1, rect));

    /// <summary>
    /// Verifies that <see cref="TurbulenceProcessor"/> produces consistent results across straight,
    /// premultiplied, opaque, 16-bit, and floating-point pixel formats.
    /// </summary>
    /// <typeparam name="TPixel">The target pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithBlankImages(64, 64, CommonPixelTypes)]
    public void Turbulence_IsNotBoundToSinglePixelType<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        image.Mutate(x => x.Turbulence(TurbulenceType.FractalNoise, 0.06F, 3, 7));

        if (typeof(TPixel) == typeof(Rgba64))
        {
            PngEncoder encoder = new()
            {
                BitDepth = PngBitDepth.Bit16,
                ColorType = PngColorType.RgbWithAlpha
            };

            image.DebugSave(provider, encoder: encoder);
            image.CompareToReferenceOutput(ImageComparer.Tolerant(), provider);
            return;
        }

        if (typeof(TPixel) == typeof(RgbaVector))
        {
            ExrEncoder encoder = new() { PixelType = ExrPixelType.Float };
            image.DebugSave(provider, extension: "exr", encoder: encoder);
            image.CompareToReferenceOutput(ImageComparer.Tolerant(), provider, extension: "exr");
            return;
        }

        image.DebugSave(provider);
        image.CompareToReferenceOutput(ImageComparer.Tolerant(), provider);
    }

    /// <summary>
    /// Verifies that <see cref="TurbulenceProcessor"/> produces identical output on discontiguous buffers
    /// for both Perlin noise and constant-fill fast paths.
    /// </summary>
    /// <typeparam name="TPixel">The target pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithBlankImages(64, 64, PixelTypes.Rgba32)]
    public void Turbulence_WorksWithDiscontiguousBuffers<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        provider.RunBufferCapacityLimitProcessorTest(41, c => c.Turbulence(TurbulenceType.FractalNoise, 0.06F, 3, 7));
        provider.RunBufferCapacityLimitProcessorTest(41, c => c.Turbulence(TurbulenceType.FractalNoise, 0F, 0F, 1, 0));
    }

    /// <summary>
    /// Verifies the Park-Miller minimal standard generator against the W3C Filter Effects reference checkpoint.
    /// The 10,000th value from seed 1 is 1,043,618,065.
    /// </summary>
    [Fact]
    public void RandomGeneratorMatchesReferenceSequence()
    {
        long value = 1;
        for (int i = 0; i < 10000; i++)
        {
            value = TurbulenceOperators.NextRandom(value);
        }

        Assert.Equal(1043618065L, value);
    }

    /// <summary>
    /// Verifies that Perlin gradient noise evaluates to zero at integer lattice points.
    /// Produces transparent black for <see cref="TurbulenceType.Turbulence"/> and 0.5 gray at 0.5 alpha for <see cref="TurbulenceType.FractalNoise"/>.
    /// </summary>
    /// <param name="type">The noise mode.</param>
    /// <param name="expectedChannel">The expected value for each RGBA channel.</param>
    [Theory]
    [InlineData(TurbulenceType.Turbulence, 0F)]
    [InlineData(TurbulenceType.FractalNoise, 0.5F)]
    public void LatticePointsEvaluateToExactZeroNoise(TurbulenceType type, float expectedChannel)
    {
        using Image<RgbaVector> image = new(16, 16, new RgbaVector { R = 0.25F, G = 0.5F, B = 0.75F, A = 1F });
        image.Mutate(x => x.Turbulence(type, 1F, 4, 3));

        Vector4 expected = new(expectedChannel);
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                Assert.Equal(expected, PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, image[x, y], PixelVectorRepresentation.Native));
            }
        }
    }

    /// <summary>
    /// Verifies that zero octaves or zero base frequencies produce constant output across all pixels.
    /// </summary>
    /// <param name="type">The noise mode.</param>
    /// <param name="freqX">The horizontal base frequency.</param>
    /// <param name="freqY">The vertical base frequency.</param>
    /// <param name="octaves">The octave count.</param>
    /// <param name="expectedValue">The expected byte value for each RGBA channel.</param>
    [Theory]
    [InlineData(TurbulenceType.Turbulence, 0F, 0F, 4, 0)]
    [InlineData(TurbulenceType.FractalNoise, 0F, 0F, 4, 128)]
    [InlineData(TurbulenceType.Turbulence, 0.08F, 0.08F, 0, 0)]
    [InlineData(TurbulenceType.FractalNoise, 0.08F, 0.08F, 0, 128)]
    public void ZeroFrequencyOrZeroOctavesProducesConstantOutput(
        TurbulenceType type,
        float freqX,
        float freqY,
        int octaves,
        byte expectedValue)
    {
        using Image<Rgba32> image = new(17, 13, new Rgba32(11, 22, 33, 255));
        image.Mutate(x => x.Turbulence(type, freqX, freqY, octaves, 11));

        Rgba32 expected = new(expectedValue, expectedValue, expectedValue, expectedValue);
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                Assert.Equal(expected, image[x, y]);
            }
        }
    }

    /// <summary>
    /// Verifies seed normalization rules.
    /// Seed 0 maps to 1, negative seeds map with <c>-(seed % (2^31 - 2)) + 1</c>, and <see cref="int.MaxValue"/> clamps to <c>2^31 - 2</c>.
    /// </summary>
    [Fact]
    public void SeedNormalizationAndDeterminism()
    {
        using Image<Rgba32> seed0 = new(24, 24);
        using Image<Rgba32> seed1 = new(24, 24);
        using Image<Rgba32> seedNeg1 = new(24, 24);
        using Image<Rgba32> seed2 = new(24, 24);
        using Image<Rgba32> seedMin = new(24, 24);
        using Image<Rgba32> seed3 = new(24, 24);
        using Image<Rgba32> seedMax = new(24, 24);
        using Image<Rgba32> seedMaxMinusOne = new(24, 24);

        seed0.Mutate(x => x.Turbulence(TurbulenceType.Turbulence, 0.11F, 3, 0));
        seed1.Mutate(x => x.Turbulence(TurbulenceType.Turbulence, 0.11F, 3, 1));
        seedNeg1.Mutate(x => x.Turbulence(TurbulenceType.Turbulence, 0.11F, 3, -1));
        seed2.Mutate(x => x.Turbulence(TurbulenceType.Turbulence, 0.11F, 3, 2));
        seedMin.Mutate(x => x.Turbulence(TurbulenceType.Turbulence, 0.11F, 3, int.MinValue));
        seed3.Mutate(x => x.Turbulence(TurbulenceType.Turbulence, 0.11F, 3, 3));
        seedMax.Mutate(x => x.Turbulence(TurbulenceType.Turbulence, 0.11F, 3, int.MaxValue));
        seedMaxMinusOne.Mutate(x => x.Turbulence(TurbulenceType.Turbulence, 0.11F, 3, int.MaxValue - 1));

        bool seed2Differs = false;
        for (int y = 0; y < 24; y++)
        {
            for (int x = 0; x < 24; x++)
            {
                Assert.Equal(seed0[x, y], seed1[x, y]);
                Assert.Equal(seedNeg1[x, y], seed2[x, y]);
                Assert.Equal(seedMin[x, y], seed3[x, y]);
                Assert.Equal(seedMax[x, y], seedMaxMinusOne[x, y]);
                seed2Differs |= seed1[x, y] != seed2[x, y];
            }
        }

        Assert.True(seed2Differs);
    }

    /// <summary>
    /// Verifies that shifting <see cref="TurbulenceProcessor.Offset"/> produces the same noise as a slice of the unshifted noise field.
    /// </summary>
    [Fact]
    public void OffsetShiftsNoiseFieldExactly()
    {
        using Image<RgbaVector> full = new(40, 32);
        using Image<RgbaVector> shifted = new(16, 12);

        full.Mutate(x => x.Turbulence(TurbulenceType.FractalNoise, 0.07F, 0.09F, 4, 17));
        shifted.Mutate(x => x.Turbulence(
            TurbulenceType.FractalNoise,
            0.07F,
            0.09F,
            4,
            17,
            false,
            new PointF(13F, 9F)));

        for (int y = 0; y < shifted.Height; y++)
        {
            for (int x = 0; x < shifted.Width; x++)
            {
                Assert.Equal(full[x + 13, y + 9], shifted[x, y]);
            }
        }
    }

    /// <summary>
    /// Verifies that <see cref="TurbulenceProcessor.StitchTiles"/> wraps the noise lattice periodically across the target rectangle.
    /// Covers both noise modes and period-1 tiles with non-zero offsets.
    /// </summary>
    /// <param name="type">The noise mode.</param>
    /// <param name="rectX">The tile rectangle X coordinate.</param>
    /// <param name="rectY">The tile rectangle Y coordinate.</param>
    /// <param name="width">The tile rectangle width.</param>
    /// <param name="height">The tile rectangle height.</param>
    /// <param name="freqX">The horizontal base frequency.</param>
    /// <param name="freqY">The vertical base frequency.</param>
    /// <param name="offsetX">The horizontal pixel offset.</param>
    /// <param name="offsetY">The vertical pixel offset.</param>
    [Theory]
    [InlineData(TurbulenceType.FractalNoise, 0, 0, 32, 24, 0.07F, 0.09F, 0F, 0F)]
    [InlineData(TurbulenceType.Turbulence, 0, 0, 32, 24, 0.07F, 0.09F, 0F, 0F)]
    [InlineData(TurbulenceType.FractalNoise, 10, 5, 32, 32, 0.03F, 0.03F, 0F, 0F)]
    [InlineData(TurbulenceType.FractalNoise, 0, 0, 32, 32, 0.03F, 0.03F, 10F, 7F)]
    public void StitchTilesMatchesPeriodicOracleAndWraps(
        TurbulenceType type,
        int rectX,
        int rectY,
        int width,
        int height,
        float freqX,
        float freqY,
        float offsetX,
        float offsetY)
    {
        bool fractalNoise = type == TurbulenceType.FractalNoise;
        Rectangle tileRect = new(rectX, rectY, width, height);
        using Image<RgbaVector> image = new(rectX + width, rectY + height);
        image.Mutate(x => x.Turbulence(
            type,
            freqX,
            freqY,
            4,
            9,
            true,
            new PointF(offsetX, offsetY),
            tileRect));

        ScalarReferenceOracle oracle = new(9);
        for (int y = rectY; y < rectY + height; y++)
        {
            for (int x = rectX; x < rectX + width; x++)
            {
                Vector4 expected = oracle.EvaluateStitched(x, y, freqX, freqY, 4, fractalNoise, offsetX, offsetY, tileRect);
                AssertVectorClose(
                    expected,
                    PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, image[x, y], PixelVectorRepresentation.Native),
                    1e-5F);
            }
        }

        // Verify exact periodicity: the oracle at x + width equals pixel x, and at y + height equals pixel y.
        for (int y = rectY; y < rectY + height; y++)
        {
            Vector4 wrappedX = oracle.EvaluateStitched(rectX + width, y, freqX, freqY, 4, fractalNoise, offsetX, offsetY, tileRect);
            AssertVectorClose(
                wrappedX,
                PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, image[rectX, y], PixelVectorRepresentation.Native),
                1e-5F);
        }

        for (int x = rectX; x < rectX + width; x++)
        {
            Vector4 wrappedY = oracle.EvaluateStitched(x, rectY + height, freqX, freqY, 4, fractalNoise, offsetX, offsetY, tileRect);
            AssertVectorClose(
                wrappedY,
                PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, image[x, rectY], PixelVectorRepresentation.Native),
                1e-5F);
        }
    }

    /// <summary>
    /// Verifies that negative offsets that produce lattice coordinates less than <c>-4096</c> stay smooth and match floor semantics.
    /// Also verifies that extreme frequencies and offsets stay finite without overflow.
    /// </summary>
    [Fact]
    public void NegativeAndExtremeCoordinatesRemainContinuousAndFinite()
    {
        // Crossing t = 0: at freq = 0.5, x = 0..15 with offsetX = -8200 gives t = -4..3.5 across the zero boundary.
        using Image<RgbaVector> crossing = new(16, 4);
        crossing.Mutate(x => x.Turbulence(
            TurbulenceType.FractalNoise,
            0.5F,
            0.5F,
            3,
            7,
            false,
            new PointF(-8200F, -8200F)));

        ScalarReferenceOracle oracle = new(7);
        for (int y = 0; y < crossing.Height; y++)
        {
            for (int x = 0; x < crossing.Width; x++)
            {
                Vector4 expected = oracle.Evaluate(x - 8200D, y - 8200D, 0.5F, 0.5F, 3, fractalNoise: true);
                AssertVectorClose(
                    expected,
                    PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, crossing[x, y], PixelVectorRepresentation.Native),
                    1e-5F);
            }
        }

        // Extreme coordinates and stitched high frequencies must stay finite and clamped to [0, 1].
        using Image<RgbaVector> extreme = new(8, 8);
        extreme.Mutate(x => x.Turbulence(
            TurbulenceType.Turbulence,
            1e12F,
            1e12F,
            35,
            3,
            true,
            new PointF(1e20F, -1e20F)));

        for (int y = 0; y < extreme.Height; y++)
        {
            for (int x = 0; x < extreme.Width; x++)
            {
                Vector4 v = PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, extreme[x, y], PixelVectorRepresentation.Native);
                Assert.True(float.IsFinite(v.X) && v.X is >= 0F and <= 1F);
                Assert.True(float.IsFinite(v.Y) && v.Y is >= 0F and <= 1F);
                Assert.True(float.IsFinite(v.Z) && v.Z is >= 0F and <= 1F);
                Assert.True(float.IsFinite(v.W) && v.W is >= 0F and <= 1F);
            }
        }
    }

    /// <summary>
    /// Verifies single-axis zero frequency, clipped and disjoint rectangles, and octave counts more than 30.
    /// </summary>
    [Fact]
    public void EdgeCaseRegionsSingleAxisFrequencyAndHighOctavesWorkCorrectly()
    {
        // Disjoint and empty rectangles leave the destination untouched.
        Rgba32 sentinel = new(12, 34, 56, 78);
        using Image<Rgba32> untouched = new(16, 16, sentinel);
        untouched.Mutate(x => x
            .Turbulence(0.1F, Rectangle.Empty)
            .Turbulence(0.1F, new Rectangle(32, 32, 8, 8)));

        for (int y = 0; y < untouched.Height; y++)
        {
            for (int x = 0; x < untouched.Width; x++)
            {
                Assert.Equal(sentinel, untouched[x, y]);
            }
        }

        // Horizontal-only frequency varies along X and stays constant along Y.
        using Image<Rgba32> horizontalOnly = new(16, 16);
        horizontalOnly.Mutate(x => x.Turbulence(TurbulenceType.FractalNoise, 0.13F, 0F, 3, 4, true));
        bool horizontalVaries = false;
        for (int x = 0; x < 16; x++)
        {
            Rgba32 expectedColumn = horizontalOnly[x, 0];
            horizontalVaries |= expectedColumn != horizontalOnly[0, 0];
            for (int y = 1; y < 16; y++)
            {
                Assert.Equal(expectedColumn, horizontalOnly[x, y]);
            }
        }

        Assert.True(horizontalVaries);

        // Vertical-only frequency varies along Y and stays constant along X.
        using Image<Rgba32> verticalOnly = new(16, 16);
        verticalOnly.Mutate(x => x.Turbulence(TurbulenceType.FractalNoise, 0F, 0.13F, 3, 4, true));
        bool verticalVaries = false;
        for (int y = 0; y < 16; y++)
        {
            Rgba32 expectedRow = verticalOnly[0, y];
            verticalVaries |= expectedRow != verticalOnly[0, 0];
            for (int x = 1; x < 16; x++)
            {
                Assert.Equal(expectedRow, verticalOnly[x, y]);
            }
        }

        Assert.True(verticalVaries);

        // Clipped target rectangle anchors stitched tiling to the full rectangle and leaves exterior pixels untouched.
        Rectangle clippedRect = new(-8, -8, 16, 16);
        RgbaVector sentinelVec = new() { R = 0.1F, G = 0.2F, B = 0.3F, A = 0.4F };
        using Image<RgbaVector> clipped = new(16, 16, sentinelVec);
        clipped.Mutate(x => x.Turbulence(TurbulenceType.Turbulence, 0.1F, 0.1F, 3, 2, true, clippedRect));

        ScalarReferenceOracle clippedOracle = new(2);
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                if (x < 8 && y < 8)
                {
                    Vector4 expected = clippedOracle.EvaluateStitched(x, y, 0.1F, 0.1F, 3, false, 0D, 0D, clippedRect);
                    AssertVectorClose(
                        expected,
                        PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, clipped[x, y], PixelVectorRepresentation.Native),
                        1e-5F);
                }
                else
                {
                    Assert.Equal(sentinelVec, clipped[x, y]);
                }
            }
        }

        // Octaves more than 30 produce identical output to 30 octaves.
        using Image<RgbaVector> oct30 = new(16, 16);
        using Image<RgbaVector> oct100 = new(16, 16);
        oct30.Mutate(x => x.Turbulence(TurbulenceType.FractalNoise, 0.08F, 30, 5));
        oct100.Mutate(x => x.Turbulence(TurbulenceType.FractalNoise, 0.08F, 100, 5));

        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                Assert.Equal(oct30[x, y], oct100[x, y]);
            }
        }
    }

    /// <summary>
    /// Verifies that the processor clamps floating-point output channels to <c>[0, 1]</c> across both noise modes.
    /// </summary>
    /// <param name="type">The noise mode.</param>
    [Theory]
    [MemberData(nameof(TurbulenceTypes))]
    public void FloatingPointOutputIsClampedToUnitRange(TurbulenceType type)
    {
        using Image<RgbaVector> image = new(65, 33);
        image.Mutate(x => x.Turbulence(type, 0.13F, 6, 42));

        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                Vector4 v = PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, image[x, y], PixelVectorRepresentation.Native);
                Assert.InRange(v.X, 0F, 1F);
                Assert.InRange(v.Y, 0F, 1F);
                Assert.InRange(v.Z, 0F, 1F);
                Assert.InRange(v.W, 0F, 1F);
            }
        }
    }

    /// <summary>
    /// Verifies that all frames of a multi-frame image receive identical noise for the same parameters.
    /// </summary>
    [Fact]
    public void MultiFrameImageProcessesEveryFrame()
    {
        Rgba32 frame0Sentinel = new(10, 20, 30, 255);
        Rgba32 frame1Sentinel = new(200, 150, 100, 255);
        using Image<Rgba32> image = new(24, 24, frame0Sentinel);
        using Image<Rgba32> second = new(24, 24, frame1Sentinel);
        _ = image.Frames.AddFrame(second.Frames.RootFrame);

        image.Mutate(x => x.Turbulence(TurbulenceType.Turbulence, 0.08F, 3, 4));

        ImageFrame<Rgba32> frame0 = image.Frames[0];
        ImageFrame<Rgba32> frame1 = image.Frames[1];
        bool hasNonZero = false;

        for (int y = 0; y < 24; y++)
        {
            for (int x = 0; x < 24; x++)
            {
                Assert.Equal(frame0[x, y], frame1[x, y]);
                hasNonZero |= frame0[x, y] != default;
            }
        }

        Assert.True(hasNonZero);
    }

    /// <summary>
    /// Verifies that SIMD paths match the scalar W3C Perlin reference across all hardware intrinsic feature sets.
    /// </summary>
    [Fact]
    public void TurbulenceMatchesReferenceAcrossHardwareIntrinsicFeatureSets()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            ValidateFeatureParity,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Verifies that invalid constructor arguments throw <see cref="ArgumentOutOfRangeException"/>.
    /// </summary>
    [Fact]
    public void ConstructorValidatesParameters()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TurbulenceProcessor((TurbulenceType)99, 0.05F, 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TurbulenceProcessor(-0.01F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TurbulenceProcessor(float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TurbulenceProcessor(float.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TurbulenceProcessor(float.NegativeInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TurbulenceProcessor(TurbulenceType.Turbulence, 0.05F, -0.01F, 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TurbulenceProcessor(TurbulenceType.Turbulence, 0.05F, float.NaN, 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TurbulenceProcessor(TurbulenceType.Turbulence, 0.05F, float.PositiveInfinity, 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TurbulenceProcessor(TurbulenceType.Turbulence, 0.05F, float.NegativeInfinity, 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TurbulenceProcessor(0.05F, -1));

        Assert.Throws<ArgumentOutOfRangeException>(() => new TurbulenceProcessor(
            TurbulenceType.Turbulence,
            0.05F,
            0.05F,
            1,
            0,
            false,
            new PointF(float.NaN, 0F)));

        Assert.Throws<ArgumentOutOfRangeException>(() => new TurbulenceProcessor(
            TurbulenceType.Turbulence,
            0.05F,
            0.05F,
            1,
            0,
            false,
            new PointF(float.PositiveInfinity, 0F)));

        Assert.Throws<ArgumentOutOfRangeException>(() => new TurbulenceProcessor(
            TurbulenceType.Turbulence,
            0.05F,
            0.05F,
            1,
            0,
            false,
            new PointF(float.NegativeInfinity, 0F)));

        Assert.Throws<ArgumentOutOfRangeException>(() => new TurbulenceProcessor(
            TurbulenceType.Turbulence,
            0.05F,
            0.05F,
            1,
            0,
            false,
            new PointF(0F, float.NaN)));

        Assert.Throws<ArgumentOutOfRangeException>(() => new TurbulenceProcessor(
            TurbulenceType.Turbulence,
            0.05F,
            0.05F,
            1,
            0,
            false,
            new PointF(0F, float.PositiveInfinity)));

        Assert.Throws<ArgumentOutOfRangeException>(() => new TurbulenceProcessor(
            TurbulenceType.Turbulence,
            0.05F,
            0.05F,
            1,
            0,
            false,
            new PointF(0F, float.NegativeInfinity)));
    }

    /// <summary>
    /// Verifies both noise modes across remainder widths and single- and multi-octave paths against
    /// an independent double-precision scalar oracle for the W3C algorithm.
    /// </summary>
    private static void ValidateFeatureParity()
    {
        // Widths 1, 2, 3, 4, and 39 (9*4 + 2 + 1) exercise Vector512, Vector256, Vector128, and scalar paths.
        // Testing both 1 octave and 4 octaves exercises StoreFirstAndFinalize and StoreFirst/Accumulate/AccumulateAndFinalize.
        int[] widths = [1, 2, 3, 4, 39];
        int[] octaveCounts = [1, 4];
        const int height = 7;

        ScalarReferenceOracle turbulenceOracle = new(3);
        ScalarReferenceOracle fractalOracle = new(5);

        foreach (int width in widths)
        {
            foreach (int octaves in octaveCounts)
            {
                using Image<RgbaVector> turbulence = new(width, height);
                using Image<RgbaVector> fractal = new(width, height);

                turbulence.Mutate(x => x.Turbulence(TurbulenceType.Turbulence, 0.09F, 0.07F, octaves, 3));
                fractal.Mutate(x => x.Turbulence(TurbulenceType.FractalNoise, 0.08F, 0.11F, octaves, 5));

                for (int y = 0; y < height; y++)
                {
                    for (int x = 0; x < width; x++)
                    {
                        Vector4 expectedTurb = turbulenceOracle.Evaluate(x, y, 0.09F, 0.07F, octaves, fractalNoise: false);
                        Vector4 expectedFrac = fractalOracle.Evaluate(x, y, 0.08F, 0.11F, octaves, fractalNoise: true);
                        AssertVectorClose(
                            expectedTurb,
                            PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, turbulence[x, y], PixelVectorRepresentation.Native),
                            1e-5F);

                        AssertVectorClose(
                            expectedFrac,
                            PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, fractal[x, y], PixelVectorRepresentation.Native),
                            1e-5F);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Verifies that all four lanes of two vectors agree within <paramref name="tolerance"/>.
    /// </summary>
    /// <param name="expected">The expected vector.</param>
    /// <param name="actual">The actual vector.</param>
    /// <param name="tolerance">The maximum allowed absolute difference per component.</param>
    private static void AssertVectorClose(Vector4 expected, Vector4 actual, float tolerance)
    {
        Assert.InRange(MathF.Abs(expected.X - actual.X), 0F, tolerance);
        Assert.InRange(MathF.Abs(expected.Y - actual.Y), 0F, tolerance);
        Assert.InRange(MathF.Abs(expected.Z - actual.Z), 0F, tolerance);
        Assert.InRange(MathF.Abs(expected.W - actual.W), 0F, tolerance);
    }

    /// <summary>
    /// Provides an independent double-precision scalar oracle for the W3C SVG 1.1 Perlin noise algorithm.
    /// </summary>
    private sealed class ScalarReferenceOracle
    {
        private const int BSize = 0x100;
        private const int BMask = 0xFF;
        private const int PerlinN = 0x1000;
        private const int RandM = 2147483647;
        private const int RandA = 16807;
        private const int RandQ = 127773;
        private const int RandR = 2836;
        private readonly int[] lattice = new int[BSize + BSize + 2];
        private readonly double[,,] gradient = new double[4, BSize + BSize + 2, 2];

        /// <summary>
        /// Initializes a new instance of the <see cref="ScalarReferenceOracle"/> class.
        /// </summary>
        /// <param name="seed">The integer seed.</param>
        public ScalarReferenceOracle(int seed)
        {
            long s = seed;
            if (s <= 0)
            {
                s = -(s % (RandM - 1)) + 1;
            }

            if (s > RandM - 1)
            {
                s = RandM - 1;
            }

            for (int k = 0; k < 4; k++)
            {
                for (int i = 0; i < BSize; i++)
                {
                    this.lattice[i] = i;
                    double gx;
                    double gy;
                    do
                    {
                        s = ParkMillerRandom(s);
                        gx = (double)((s % (BSize * 2)) - BSize) / BSize;
                        s = ParkMillerRandom(s);
                        gy = (double)((s % (BSize * 2)) - BSize) / BSize;
                    }
                    while (gx == 0D && gy == 0D);

                    double len = Math.Sqrt((gx * gx) + (gy * gy));
                    this.gradient[k, i, 0] = gx / len;
                    this.gradient[k, i, 1] = gy / len;
                }
            }

            for (int i = BSize - 1; i > 0; i--)
            {
                int k = this.lattice[i];
                s = ParkMillerRandom(s);
                int j = (int)(s % BSize);
                this.lattice[i] = this.lattice[j];
                this.lattice[j] = k;
            }

            for (int i = 0; i < BSize + 2; i++)
            {
                this.lattice[BSize + i] = this.lattice[i];
                for (int k = 0; k < 4; k++)
                {
                    this.gradient[k, BSize + i, 0] = this.gradient[k, i, 0];
                    this.gradient[k, BSize + i, 1] = this.gradient[k, i, 1];
                }
            }
        }

        /// <summary>
        /// Evaluates unstitched unassociated RGBA turbulence or fractal noise at coordinate <c>(px, py)</c>.
        /// </summary>
        /// <param name="px">The X coordinate.</param>
        /// <param name="py">The Y coordinate.</param>
        /// <param name="freqX">The horizontal base frequency.</param>
        /// <param name="freqY">The vertical base frequency.</param>
        /// <param name="octaves">The octave count.</param>
        /// <param name="fractalNoise">
        /// <see langword="true"/> to evaluate fractal noise, or <see langword="false"/> to evaluate turbulence.
        /// </param>
        /// <returns>The clamped unassociated RGBA vector.</returns>
        public Vector4 Evaluate(double px, double py, double freqX, double freqY, int octaves, bool fractalNoise)
            => this.EvaluateCore(px, py, freqX, freqY, octaves, fractalNoise, 0, 0, 0, 0);

        /// <summary>
        /// Evaluates stitched unassociated RGBA turbulence or fractal noise across <paramref name="tileRect"/>.
        /// </summary>
        /// <param name="px">The pixel X coordinate.</param>
        /// <param name="py">The pixel Y coordinate.</param>
        /// <param name="freqX">The horizontal base frequency.</param>
        /// <param name="freqY">The vertical base frequency.</param>
        /// <param name="octaves">The octave count.</param>
        /// <param name="fractalNoise">
        /// <see langword="true"/> to evaluate fractal noise, or <see langword="false"/> to evaluate turbulence.
        /// </param>
        /// <param name="offsetX">The horizontal pixel offset.</param>
        /// <param name="offsetY">The vertical pixel offset.</param>
        /// <param name="tileRect">The tile rectangle.</param>
        /// <returns>The clamped unassociated RGBA vector.</returns>
        public Vector4 EvaluateStitched(
            double px,
            double py,
            double freqX,
            double freqY,
            int octaves,
            bool fractalNoise,
            double offsetX,
            double offsetY,
            Rectangle tileRect)
        {
            double adjX = AdjustStitchFrequency(freqX, tileRect.Width);
            double adjY = AdjustStitchFrequency(freqY, tileRect.Height);
            long w = (long)Math.Floor((tileRect.Width * adjX) + 0.5D);
            long h = (long)Math.Floor((tileRect.Height * adjY) + 0.5D);
            long wrapX = (long)Math.Floor(((tileRect.X + offsetX) * adjX) + PerlinN + w);
            long wrapY = (long)Math.Floor(((tileRect.Y + offsetY) * adjY) + PerlinN + h);
            return this.EvaluateCore(px + offsetX, py + offsetY, adjX, adjY, octaves, fractalNoise, w, wrapX, h, wrapY);
        }

        /// <summary>
        /// Advances the independent Park-Miller PRNG by one step.
        /// </summary>
        /// <param name="seed">The current generator state.</param>
        /// <returns>The next generator state.</returns>
        private static long ParkMillerRandom(long seed)
        {
            long result = (RandA * (seed % RandQ)) - (RandR * (seed / RandQ));
            return result <= 0 ? result + RandM : result;
        }

        /// <summary>
        /// Adjusts a frequency to fit a whole number of lattice cells across <paramref name="size"/>.
        /// </summary>
        /// <param name="frequency">The base frequency.</param>
        /// <param name="size">The tile extent.</param>
        /// <returns>The adjusted frequency.</returns>
        private static double AdjustStitchFrequency(double frequency, double size)
        {
            double low = Math.Floor(size * frequency) / size;
            double high = Math.Ceiling(size * frequency) / size;
            return frequency / low < high / frequency ? low : high;
        }

        /// <summary>
        /// Sums the octaves for all four RGBA channels at coordinate <c>(px, py)</c>.
        /// </summary>
        /// <param name="px">The X coordinate.</param>
        /// <param name="py">The Y coordinate.</param>
        /// <param name="freqX">The horizontal frequency.</param>
        /// <param name="freqY">The vertical frequency.</param>
        /// <param name="octaves">The octave count.</param>
        /// <param name="fractalNoise">
        /// <see langword="true"/> to evaluate fractal noise, or <see langword="false"/> to evaluate turbulence.
        /// </param>
        /// <param name="stitchW">The horizontal stitch period in lattice cells, or 0.</param>
        /// <param name="wrapX">The horizontal wrap threshold.</param>
        /// <param name="stitchH">The vertical stitch period in lattice cells, or 0.</param>
        /// <param name="wrapY">The vertical wrap threshold.</param>
        /// <returns>The clamped unassociated RGBA vector.</returns>
        private Vector4 EvaluateCore(
            double px,
            double py,
            double freqX,
            double freqY,
            int octaves,
            bool fractalNoise,
            long stitchW,
            long wrapX,
            long stitchH,
            long wrapY)
        {
            double[] channels = new double[4];
            for (int k = 0; k < 4; k++)
            {
                double x = px * freqX;
                double y = py * freqY;
                long sw = stitchW;
                long wx = wrapX;
                long sh = stitchH;
                long wy = wrapY;
                double sum = 0D;
                double ratio = 1D;

                for (int octave = 0; octave < octaves; octave++)
                {
                    double n = this.Noise2(k, x, y, sw, wx, sh, wy);
                    sum += (fractalNoise ? n : Math.Abs(n)) / ratio;
                    x *= 2D;
                    y *= 2D;
                    ratio *= 2D;
                    if (sw > 0)
                    {
                        sw *= 2;
                        wx = (2 * wx) - PerlinN;
                    }

                    if (sh > 0)
                    {
                        sh *= 2;
                        wy = (2 * wy) - PerlinN;
                    }
                }

                double value = fractalNoise ? (sum + 1D) * 0.5D : sum;
                channels[k] = Math.Clamp(value, 0D, 1D);
            }

            return new Vector4((float)channels[0], (float)channels[1], (float)channels[2], (float)channels[3]);
        }

        /// <summary>
        /// Evaluates 2D Perlin gradient noise for one channel at scaled coordinates <c>(x, y)</c>.
        /// </summary>
        /// <param name="channel">The channel index in <c>[0, 3]</c>.</param>
        /// <param name="x">The scaled X coordinate.</param>
        /// <param name="y">The scaled Y coordinate.</param>
        /// <param name="stitchW">The horizontal stitch period in lattice cells, or 0.</param>
        /// <param name="wrapX">The horizontal wrap threshold.</param>
        /// <param name="stitchH">The vertical stitch period in lattice cells, or 0.</param>
        /// <param name="wrapY">The vertical wrap threshold.</param>
        /// <returns>The signed gradient noise value for the channel.</returns>
        private double Noise2(int channel, double x, double y, long stitchW, long wrapX, long stitchH, long wrapY)
        {
            double t = x + PerlinN;
            double cell = Math.Floor(t);
            long ix0 = (long)cell;
            if (stitchW > 0 && ix0 >= wrapX)
            {
                ix0 -= stitchW;
            }

            long ix1 = ix0 + 1;
            if (stitchW > 0 && ix1 >= wrapX)
            {
                ix1 -= stitchW;
            }

            double rx0 = t - cell;
            double rx1 = rx0 - 1D;

            t = y + PerlinN;
            cell = Math.Floor(t);
            long iy0 = (long)cell;
            if (stitchH > 0 && iy0 >= wrapY)
            {
                iy0 -= stitchH;
            }

            long iy1 = iy0 + 1;
            if (stitchH > 0 && iy1 >= wrapY)
            {
                iy1 -= stitchH;
            }

            double ry0 = t - cell;
            double ry1 = ry0 - 1D;

            int bx0 = (int)(ix0 & BMask);
            int bx1 = (int)(ix1 & BMask);
            int by0 = (int)(iy0 & BMask);
            int by1 = (int)(iy1 & BMask);

            int i = this.lattice[bx0];
            int j = this.lattice[bx1];
            int b00 = this.lattice[i + by0];
            int b10 = this.lattice[j + by0];
            int b01 = this.lattice[i + by1];
            int b11 = this.lattice[j + by1];

            double sx = rx0 * rx0 * (3D - (2D * rx0));
            double sy = ry0 * ry0 * (3D - (2D * ry0));

            double u = (rx0 * this.gradient[channel, b00, 0]) + (ry0 * this.gradient[channel, b00, 1]);
            double v = (rx1 * this.gradient[channel, b10, 0]) + (ry0 * this.gradient[channel, b10, 1]);
            double a = u + (sx * (v - u));

            u = (rx0 * this.gradient[channel, b01, 0]) + (ry1 * this.gradient[channel, b01, 1]);
            v = (rx1 * this.gradient[channel, b11, 0]) + (ry1 * this.gradient[channel, b11, 1]);
            double b = u + (sx * (v - u));

            return a + (sy * (b - a));
        }
    }
}
