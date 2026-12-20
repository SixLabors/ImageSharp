// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Exr;
using SixLabors.ImageSharp.Formats.Exr.Constants;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Convolution;
using SixLabors.ImageSharp.Processing.Processors.Effects;
using SixLabors.ImageSharp.Processing.Processors.Transforms;
using SixLabors.ImageSharp.Tests.TestUtilities;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;

namespace SixLabors.ImageSharp.Tests.Processing.Processors.Effects;

/// <summary>
/// Tests <see cref="DisplacementMapProcessor"/>.
/// </summary>
[Trait("Category", "Processors")]
[GroupOutput("Effects")]
public class DisplacementMapTest
{
    public const PixelTypes CommonPixelTypes =
        PixelTypes.Rgba32 |
        PixelTypes.Bgra32 |
        PixelTypes.Rgba32P |
        PixelTypes.Rgb24 |
        PixelTypes.Rgba64 |
        PixelTypes.RgbaVector;

    public static readonly string[] InputImages =
    [
        TestImages.Png.CalliphoraPartial,
        TestImages.Png.Ducky
    ];

    public static readonly TheoryData<BorderWrappingMode> BorderModes = new()
    {
        BorderWrappingMode.None,
        BorderWrappingMode.Repeat,
        BorderWrappingMode.Wrap,
        BorderWrappingMode.Mirror,
        BorderWrappingMode.Bounce
    };

    public static readonly TheoryData<string, IResampler> Resamplers = new()
    {
        { nameof(KnownResamplers.Bicubic), KnownResamplers.Bicubic },
        { nameof(KnownResamplers.Triangle), KnownResamplers.Triangle },
        { nameof(KnownResamplers.NearestNeighbor), KnownResamplers.NearestNeighbor }
    };

    /// <summary>
    /// Validates cross-axis multi-frequency wave distortion against reference outputs using default <see cref="KnownResamplers.Bicubic"/> resampling.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithFileCollection(nameof(InputImages), PixelTypes.Rgba32)]
    [WithTestPatternImages(48, 48, PixelTypes.Rgba32)]
    public void ApplyDisplacementMapWave<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<Rgba32> map = CreateWaveMap(provider);
        float scaleX = map.Width * 0.14F;
        float scaleY = map.Height * 0.10F;

        provider.RunValidatingProcessorTest(
            x => x.DisplacementMap(map, scaleX, scaleY, PixelComponent.Red, PixelComponent.Green));
    }

    /// <summary>
    /// Validates smooth radial magnifying-lens distortion against reference outputs using default <see cref="KnownResamplers.Bicubic"/> resampling.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithFileCollection(nameof(InputImages), PixelTypes.Rgba32)]
    [WithTestPatternImages(48, 48, PixelTypes.Rgba32)]
    public void ApplyDisplacementMapRadialLens<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<Rgba32> map = CreateRadialLensMap(provider);
        float scale = MathF.Min(map.Width, map.Height) * 0.34F;

        provider.RunValidatingProcessorTest(
            x => x.DisplacementMap(map, scale, PixelComponent.Red, PixelComponent.Green));
    }

    /// <summary>
    /// Validates all five <see cref="BorderWrappingMode"/> values under strong cross-axis edge displacement.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    /// <param name="mode">The border wrapping mode applied along both axes.</param>
    [Theory]
    [WithFile(TestImages.Png.CalliphoraPartial, nameof(BorderModes), PixelTypes.Rgba32)]
    [WithTestPatternImages(nameof(BorderModes), 48, 48, PixelTypes.Rgba32)]
    public void ApplyDisplacementMapBorderWrap<TPixel>(TestImageProvider<TPixel> provider, BorderWrappingMode mode)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<Rgba32> map = CreateWaveMap(provider);
        float scaleX = map.Width * 0.18F;
        float scaleY = map.Height * 0.14F;

        provider.RunValidatingProcessorTest(
            x => x.DisplacementMap(map, scaleX, scaleY, PixelComponent.Red, PixelComponent.Green, KnownResamplers.Bicubic, mode, mode),
            testOutputDetails: mode.ToString());
    }

    /// <summary>
    /// Validates explicit resampler selection (<see cref="KnownResamplers.Bicubic"/>, <see cref="KnownResamplers.Triangle"/>,
    /// and <see cref="KnownResamplers.NearestNeighbor"/>) on a magnifying radial lens.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    /// <param name="name">The resampler output label.</param>
    /// <param name="sampler">The resampler under test.</param>
    [Theory]
    [WithFile(TestImages.Png.CalliphoraPartial, nameof(Resamplers), PixelTypes.Rgba32)]
    public void ApplyDisplacementMapResampler<TPixel>(TestImageProvider<TPixel> provider, string name, IResampler sampler)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<Rgba32> map = CreateRadialLensMap(provider);
        float scale = MathF.Min(map.Width, map.Height) * 0.34F;

        provider.RunValidatingProcessorTest(
            x => x.DisplacementMap(map, scale, PixelComponent.Red, PixelComponent.Green, sampler),
            testOutputDetails: name);
    }

    /// <summary>
    /// Validates a localized radial lens constrained to a sub-rectangle using <see cref="DisplacementMapProcessor.MapLocation"/>.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithFileCollection(nameof(InputImages), PixelTypes.Rgba32)]
    [WithTestPatternImages(48, 48, PixelTypes.Rgba32)]
    public void ApplyDisplacementMapInBox<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Size imageSize = GetImageSize(provider);
        Size boxSize = new(imageSize.Width / 2, imageSize.Height / 2);
        using Image<Rgba32> lensMap = CreateRadialLensMap(boxSize);
        float scale = MathF.Min(boxSize.Width, boxSize.Height) * 0.36F;

        provider.RunRectangleConstrainedValidatingProcessorTest(
            (x, b) => x.DisplacementMap(
                lensMap,
                scale,
                scale,
                PixelComponent.Red,
                PixelComponent.Green,
                b.Location,
                KnownResamplers.Bicubic,
                BorderWrappingMode.Repeat,
                BorderWrappingMode.Repeat,
                b));
    }

    /// <summary>
    /// Validates that <see cref="DisplacementMapProcessor"/> produces consistent results across pixel formats,
    /// using 16-bit PNG for <see cref="Rgba64"/> and floating-point EXR for <see cref="RgbaVector"/>.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithFile(TestImages.Png.CalliphoraPartial, CommonPixelTypes)]
    public void DisplacementMap_IsNotBoundToSinglePixelType<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        using Image<Rgba32> map = CreateWaveMap(image.Size);
        float scaleX = map.Width * 0.14F;
        float scaleY = map.Height * 0.10F;

        image.Mutate(x => x.DisplacementMap(
            map,
            scaleX,
            scaleY,
            PixelComponent.Red,
            PixelComponent.Green,
            KnownResamplers.Bicubic,
            BorderWrappingMode.Repeat,
            BorderWrappingMode.Repeat));

        // Bicubic filtering can produce signed/extended RGB. Float EXR retains full precision for RgbaVector,
        // and explicit 16-bit PNG retains full precision for Rgba64 (overriding the 8-bit source PNG metadata).
        bool floatingPoint = typeof(TPixel) == typeof(RgbaVector);
        string extension = floatingPoint ? "exr" : "png";
        IImageEncoder encoder = floatingPoint
            ? new ExrEncoder { PixelType = ExrPixelType.Float }
            : typeof(TPixel) == typeof(Rgba64)
                ? new PngEncoder { BitDepth = PngBitDepth.Bit16, ColorType = PngColorType.RgbWithAlpha }
                : null;

        image.DebugSave(provider, extension: extension, encoder: encoder);
        image.CompareToReferenceOutput(ImageComparer.Tolerant(), provider, extension: extension);
    }

    /// <summary>
    /// Validates that <see cref="DisplacementMapProcessor"/> handles discontiguous segmented buffers for both weighted and nearest-neighbor resamplers.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithTestPatternImages(70, 120, PixelTypes.Rgba32)]
    public void DisplacementMapProcessor_WorksWithDiscoBuffers<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<Rgba32> map = CreateWaveMap(new Size(70, 120));

        provider.RunBufferCapacityLimitProcessorTest(
            37,
            c => c.DisplacementMap(
                map,
                18F,
                -14F,
                PixelComponent.Red,
                PixelComponent.Green,
                KnownResamplers.Bicubic,
                BorderWrappingMode.Wrap,
                BorderWrappingMode.Bounce));

        provider.RunBufferCapacityLimitProcessorTest(
            37,
            c => c.DisplacementMap(
                map,
                18F,
                -14F,
                PixelComponent.Red,
                PixelComponent.Green,
                KnownResamplers.NearestNeighbor,
                BorderWrappingMode.Wrap,
                BorderWrappingMode.Bounce));
    }

    /// <summary>
    /// Verifies that SIMD displacement across all feature sets, resamplers, and border wrapping modes matches the exact reference equations.
    /// </summary>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithSolidFilledImages(1, 3, 200, 128, 64, 192, PixelTypes.Rgba32)]
    [WithTestPatternImages(7, 3, PixelTypes.Rgba32)]
    [WithTestPatternImages(17, 3, PixelTypes.Rgba32)]
    [WithTestPatternImages(259, 3, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Ducky, PixelTypes.Rgba32)]
    public void DisplacementMap_MatchesReferenceEquationsAcrossSimdFeatureSets(TestImageProvider<Rgba32> provider)
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            CheckRgba32Simd,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic,
            provider);

    /// <summary>
    /// Verifies that displacement on a real HDR floating-point EXR image preserves exact raw bits for nearest-neighbor
    /// and matches SIMD parity for weighted resampling.
    /// </summary>
    /// <param name="provider">The HDR image provider.</param>
    [Theory]
    [WithFile(TestImages.Exr.UncompressedFloatRgb, PixelTypes.RgbaVector)]
    public void DisplacementMap_HdrImage_PreservesExactExtendedRangePixelsAcrossSimdFeatureSets(TestImageProvider<RgbaVector> provider)
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            CheckHdrSimd,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic,
            provider);

    /// <summary>
    /// Verifies that a custom <see cref="IResampler"/> struct that does not implement the internal SIMD operator
    /// dispatches through the scalar weight path and matches <see cref="KnownResamplers.Triangle"/>.
    /// </summary>
    /// <param name="provider">The source image provider.</param>
    [Theory]
    [WithFile(TestImages.Png.Ducky, PixelTypes.Rgba32)]
    public void DisplacementMap_CustomScalarResampler_MatchesBuiltInTriangle(TestImageProvider<Rgba32> provider)
    {
        using Image<Rgba32> source = provider.GetImage();
        using Image<Rgba32> map = CreateWaveMap(source.Size);
        using Image<Rgba32> expected = source.Clone(
            x => x.DisplacementMap(map, 16F, -12F, PixelComponent.Red, PixelComponent.Green, KnownResamplers.Triangle));

        using Image<Rgba32> actual = source.Clone(
            x => x.DisplacementMap(map, 16F, -12F, PixelComponent.Red, PixelComponent.Green, default(CustomTriangleResampler)));

        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    /// <summary>
    /// Verifies that constructor validation rejects null maps, non-finite scales, undefined components, and invalid resamplers.
    /// </summary>
    [Fact]
    public void DisplacementMapProcessor_ValidatesInputs()
    {
        using Image<Rgba32> map = new(4, 4);

        Assert.Throws<ArgumentNullException>(() => new DisplacementMapProcessor(null, 10F, PixelComponent.Red, PixelComponent.Green));
        Assert.Throws<ArgumentNullException>(() => new DisplacementMapProcessor(map, 10F, PixelComponent.Red, PixelComponent.Green, null));
        Assert.Throws<ArgumentException>(() => new DisplacementMapProcessor(map, 10F, PixelComponent.Red, PixelComponent.Green, new ReferenceTypeResampler()));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DisplacementMapProcessor(map, float.NaN, PixelComponent.Red, PixelComponent.Green));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new DisplacementMapProcessor(map, float.PositiveInfinity, 1F, PixelComponent.Red, PixelComponent.Green));

        Assert.Throws<ArgumentOutOfRangeException>(
            () => new DisplacementMapProcessor(map, 1F, float.NegativeInfinity, PixelComponent.Red, PixelComponent.Green));

        Assert.Throws<ArgumentOutOfRangeException>(() => new DisplacementMapProcessor(map, 10F, (PixelComponent)4, PixelComponent.Green));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DisplacementMapProcessor(map, 10F, PixelComponent.Red, (PixelComponent)99));
    }

    /// <summary>
    /// Verifies that single-frame and multi-frame self-displacement (<c>map == source</c>) produce exact results
    /// without read-after-write corruption across frames.
    /// </summary>
    /// <param name="provider">The source image provider.</param>
    [Theory]
    [WithFile(TestImages.Png.CalliphoraPartial, PixelTypes.Rgba32)]
    public void DisplacementMap_SelfDisplacement_ProducesExactResult(TestImageProvider<Rgba32> provider)
    {
        using Image<Rgba32> source = provider.GetImage();
        using Image<Rgba32> actual = source.Clone();
        using Image<Rgba32> expected = ComputeNearestReference(
            source,
            source,
            24F,
            -18F,
            PixelComponent.Red,
            PixelComponent.Blue,
            Point.Empty,
            BorderWrappingMode.Mirror,
            BorderWrappingMode.Mirror);

        actual.Mutate(x => x.DisplacementMap(
            actual,
            24F,
            -18F,
            PixelComponent.Red,
            PixelComponent.Blue,
            KnownResamplers.NearestNeighbor,
            BorderWrappingMode.Mirror,
            BorderWrappingMode.Mirror));

        ImageComparer.Exact.VerifySimilarity(expected, actual);

        // Multi-frame self-displacement: frame 1 must read the original unmodified frame 0 as its map.
        using Image<Rgba32> small0 = source.Clone(x => x.Resize(24, 24));
        using Image<Rgba32> small1 = small0.Clone(x => x.Flip(FlipMode.Horizontal));
        using Image<Rgba32> multiFrame = small0.Clone();
        multiFrame.Frames.AddFrame(small1.Frames.RootFrame);

        using Image<Rgba32> expectedFrame0 = small0.Clone(x => x.DisplacementMap(small0, 12F, -10F, PixelComponent.Red, PixelComponent.Green));
        using Image<Rgba32> expectedFrame1 = small1.Clone(x => x.DisplacementMap(small0, 12F, -10F, PixelComponent.Red, PixelComponent.Green));

        multiFrame.Mutate(x => x.DisplacementMap(multiFrame, 12F, -10F, PixelComponent.Red, PixelComponent.Green));

        using Image<Rgba32> actualFrame0 = multiFrame.Frames.CloneFrame(0);
        using Image<Rgba32> actualFrame1 = multiFrame.Frames.CloneFrame(1);
        ImageComparer.Exact.VerifySimilarity(expectedFrame0, actualFrame0);
        ImageComparer.Exact.VerifySimilarity(expectedFrame1, actualFrame1);
    }

    /// <summary>
    /// Verifies that a neutral <c>0.5F</c> map is an exact no-op at non-zero scales, and unselected map components have no effect.
    /// </summary>
    /// <param name="provider">The source image provider.</param>
    [Theory]
    [WithFile(TestImages.Png.Ducky, PixelTypes.Rgba32)]
    public void DisplacementMap_NeutralMapAndComponentIsolation_AreExact(TestImageProvider<Rgba32> provider)
    {
        using Image<Rgba32> source = provider.GetImage();

        // Exact 0.5F in every component produces zero displacement at any finite scale for nearest-neighbor and bicubic.
        using (Image<RgbaVector> neutralMap = new(source.Width, source.Height, new RgbaVector { R = 0.5F, G = 0.5F, B = 0.5F, A = 0.5F }))
        {
            using Image<Rgba32> nearest = source.Clone(
                x => x.DisplacementMap(neutralMap, 100F, -75F, PixelComponent.Red, PixelComponent.Alpha, KnownResamplers.NearestNeighbor));

            using Image<Rgba32> bicubic = source.Clone(
                x => x.DisplacementMap(neutralMap, 100F, -75F, PixelComponent.Red, PixelComponent.Alpha, KnownResamplers.Bicubic));

            ImageComparer.Exact.VerifySimilarity(source, nearest);
            ImageComparer.Exact.VerifySimilarity(source, bicubic);
        }

        // Changing unselected Red and Green components must not affect Blue/Alpha displacement.
        using Image<Rgba32> mapA = CreateWaveMap(source.Size);
        using Image<Rgba32> mapB = mapA.Clone();
        for (int y = 0; y < mapB.Height; y++)
        {
            for (int x = 0; x < mapB.Width; x++)
            {
                Rgba32 p = mapB[x, y];
                mapB[x, y] = new Rgba32((byte)(255 - p.R), 0, p.B, p.A);
            }
        }

        using Image<Rgba32> resultA = source.Clone();
        using Image<Rgba32> resultB = source.Clone();
        resultA.Mutate(x => x.DisplacementMap(
            mapA,
            20F,
            16F,
            PixelComponent.Blue,
            PixelComponent.Alpha,
            KnownResamplers.Bicubic,
            BorderWrappingMode.Repeat,
            BorderWrappingMode.Repeat));

        resultB.Mutate(x => x.DisplacementMap(
            mapB,
            20F,
            16F,
            PixelComponent.Blue,
            PixelComponent.Alpha,
            KnownResamplers.Bicubic,
            BorderWrappingMode.Repeat,
            BorderWrappingMode.Repeat));

        ImageComparer.Exact.VerifySimilarity(resultA, resultB);
    }

    /// <summary>
    /// Verifies that displacement maps read unassociated components from premultiplied and cross-format maps
    /// (<see cref="Rgba32P"/>, <see cref="L8"/>, <see cref="Rgba64"/>, and HDR <see cref="RgbaVector"/> including non-finite values)
    /// across multi-frame sources.
    /// </summary>
    /// <param name="provider">The source image provider.</param>
    [Theory]
    [WithTestPatternImages(24, 16, PixelTypes.Rgb24)]
    public void DisplacementMap_PremultipliedAndCrossFormatMaps_MatchReference(TestImageProvider<Rgb24> provider)
    {
        using Image<Rgb24> source = provider.GetImage();

        // Premultiplied map: straight rgb(153, 128, 0) at alpha 128 -> unassociated R = 0.6 (+1 px at scale 10), G = 0.502 (0 px).
        using (Image<Rgba32P> premultipliedMap = new(
            source.Width,
            source.Height,
            PixelOperations<Rgba32P>.Instance.FromVector4(
                Configuration.Default,
                new Vector4(0.6F, 128F / 255F, 0F, 128F / 255F),
                PixelVectorRepresentation.UnassociatedNormalized)))
        using (Image<Rgb24> actual = source.Clone())
        using (Image<Rgb24> expected = ComputeNearestReference(
            source,
            premultipliedMap,
            10F,
            10F,
            PixelComponent.Red,
            PixelComponent.Green,
            Point.Empty,
            BorderWrappingMode.None,
            BorderWrappingMode.None))
        {
            actual.Mutate(x => x.DisplacementMap(premultipliedMap, 10F, PixelComponent.Red, PixelComponent.Green, KnownResamplers.NearestNeighbor));
            ImageComparer.Exact.VerifySimilarity(expected, actual);
        }

        // Grayscale L8 map (R=G=B=L, A=1).
        using (Image<L8> grayMap = CreateWaveMap(source.Size).CloneAs<L8>())
        using (Image<Rgb24> actual = source.Clone())
        using (Image<Rgb24> expected = ComputeNearestReference(
            source,
            grayMap,
            12F,
            8F,
            PixelComponent.Red,
            PixelComponent.Alpha,
            Point.Empty,
            BorderWrappingMode.Wrap,
            BorderWrappingMode.Wrap))
        {
            actual.Mutate(x => x.DisplacementMap(
                grayMap,
                12F,
                8F,
                PixelComponent.Red,
                PixelComponent.Alpha,
                KnownResamplers.NearestNeighbor,
                BorderWrappingMode.Wrap,
                BorderWrappingMode.Wrap));

            ImageComparer.Exact.VerifySimilarity(expected, actual);
        }

        // 16-bit Rgba64 map.
        using (Image<Rgba64> map16 = CreateWaveMap(source.Size).CloneAs<Rgba64>())
        using (Image<Rgb24> actual = source.Clone())
        using (Image<Rgb24> expected = ComputeNearestReference(
            source,
            map16,
            14F,
            -10F,
            PixelComponent.Green,
            PixelComponent.Blue,
            Point.Empty,
            BorderWrappingMode.Mirror,
            BorderWrappingMode.Bounce))
        {
            actual.Mutate(x => x.DisplacementMap(
                map16,
                14F,
                -10F,
                PixelComponent.Green,
                PixelComponent.Blue,
                KnownResamplers.NearestNeighbor,
                BorderWrappingMode.Mirror,
                BorderWrappingMode.Bounce));

            ImageComparer.Exact.VerifySimilarity(expected, actual);
        }

        // HDR RgbaVector map with out-of-[0, 1] values (Red, Green) and NaN/+Infinity (Blue, Alpha) on a multi-frame image.
        using Image<Rgb24> frame1 = source.Clone(x => x.Flip(FlipMode.Horizontal));
        using Image<Rgb24> multiFrame = source.Clone();
        multiFrame.Frames.AddFrame(frame1.Frames.RootFrame);

        using Image<RgbaVector> hdrMap = new(source.Width, source.Height, new RgbaVector { R = 1.5F, G = -0.5F, B = float.NaN, A = float.PositiveInfinity });

        using Image<Rgb24> expected0 = ComputeNearestReference(
            source,
            hdrMap,
            4F,
            4F,
            PixelComponent.Red,
            PixelComponent.Green,
            Point.Empty,
            BorderWrappingMode.Repeat,
            BorderWrappingMode.Repeat);

        using Image<Rgb24> expected1 = ComputeNearestReference(
            frame1,
            hdrMap,
            4F,
            4F,
            PixelComponent.Red,
            PixelComponent.Green,
            Point.Empty,
            BorderWrappingMode.Repeat,
            BorderWrappingMode.Repeat);

        multiFrame.Mutate(x => x.DisplacementMap(
            hdrMap,
            4F,
            4F,
            PixelComponent.Red,
            PixelComponent.Green,
            KnownResamplers.NearestNeighbor,
            BorderWrappingMode.Repeat,
            BorderWrappingMode.Repeat));

        using Image<Rgb24> actual0 = multiFrame.Frames.CloneFrame(0);
        using Image<Rgb24> actual1 = multiFrame.Frames.CloneFrame(1);
        ImageComparer.Exact.VerifySimilarity(expected0, actual0);
        ImageComparer.Exact.VerifySimilarity(expected1, actual1);

        // The conversion maps NaN in blue to -65504 and positive infinity in alpha to 1.
        // Repeat matches the clamped reference. None maps out-of-bounds pixels to default.
        using Image<Rgb24> expectedNonFiniteRepeat = ComputeNearestReference(
            source,
            hdrMap,
            4F,
            4F,
            PixelComponent.Blue,
            PixelComponent.Alpha,
            Point.Empty,
            BorderWrappingMode.Repeat,
            BorderWrappingMode.Repeat);

        using Image<Rgb24> nonFiniteRepeat = source.Clone(
            x => x.DisplacementMap(
                hdrMap,
                4F,
                4F,
                PixelComponent.Blue,
                PixelComponent.Alpha,
                KnownResamplers.NearestNeighbor,
                BorderWrappingMode.Repeat,
                BorderWrappingMode.Repeat));

        using Image<Rgb24> black = new(source.Width, source.Height);
        using Image<Rgb24> nonFiniteBicubicNone = source.Clone(
            x => x.DisplacementMap(
                hdrMap,
                4F,
                4F,
                PixelComponent.Blue,
                PixelComponent.Alpha,
                KnownResamplers.Bicubic,
                BorderWrappingMode.None,
                BorderWrappingMode.None));

        ImageComparer.Exact.VerifySimilarity(expectedNonFiniteRepeat, nonFiniteRepeat);
        ImageComparer.Exact.VerifySimilarity(black, nonFiniteBicubicNone);
    }

    /// <summary>
    /// Verifies that <see cref="DisplacementMapProcessor.MapLocation"/> offsets map sampling (both positive and negative),
    /// treats out-of-map coordinates as zero, and handles out-of-map early-clear rows under <see cref="BorderWrappingMode.None"/>.
    /// </summary>
    /// <param name="provider">The source image provider.</param>
    /// <param name="mapX">The map X placement in source coordinates.</param>
    /// <param name="mapY">The map Y placement in source coordinates.</param>
    [Theory]
    [WithTestPatternImages(32, 24, PixelTypes.Rgba32, 8, 6)]
    [WithTestPatternImages(32, 24, PixelTypes.Rgba32, -5, -4)]
    public void DisplacementMap_MapLocationAndPartialMapCoverage_MatchReference(TestImageProvider<Rgba32> provider, int mapX, int mapY)
    {
        using Image<Rgba32> source = provider.GetImage();
        using Image<Rgba32> map = CreateWaveMap(new Size(12, 10));
        Point mapLocation = new(mapX, mapY);

        // Exercises partial row overlap with mixed wrapping modes.
        using (Image<Rgba32> actual = source.Clone())
        using (Image<Rgba32> expected = ComputeNearestReference(
            source,
            map,
            12F,
            -8F,
            PixelComponent.Red,
            PixelComponent.Blue,
            mapLocation,
            BorderWrappingMode.None,
            BorderWrappingMode.Repeat))
        {
            actual.Mutate(x => x.DisplacementMap(
                map,
                12F,
                -8F,
                PixelComponent.Red,
                PixelComponent.Blue,
                mapLocation,
                KnownResamplers.NearestNeighbor,
                BorderWrappingMode.None,
                BorderWrappingMode.Repeat));

            ImageComparer.Exact.VerifySimilarity(expected, actual);
        }

        // Exercises the !hasMapRow early-clear branch under BorderWrappingMode.None with strong vertical shift.
        using (Image<Rgba32> actual = source.Clone())
        using (Image<Rgba32> expected = ComputeNearestReference(
            source,
            map,
            10F,
            80F,
            PixelComponent.Red,
            PixelComponent.Green,
            mapLocation,
            BorderWrappingMode.None,
            BorderWrappingMode.None))
        {
            actual.Mutate(x => x.DisplacementMap(
                map,
                10F,
                80F,
                PixelComponent.Red,
                PixelComponent.Green,
                mapLocation,
                KnownResamplers.NearestNeighbor,
                BorderWrappingMode.None,
                BorderWrappingMode.None));

            ImageComparer.Exact.VerifySimilarity(expected, actual);
        }

        // Also verifies the !hasMapRow early-clear branch for Bicubic resampling against a full-size zero-padded map.
        using Image<Rgba32> paddedMap = new(source.Width, source.Height);
        for (int y = 0; y < map.Height; y++)
        {
            int dstY = y + mapY;
            if ((uint)dstY >= (uint)paddedMap.Height)
            {
                continue;
            }

            for (int x = 0; x < map.Width; x++)
            {
                int dstX = x + mapX;
                if ((uint)dstX < (uint)paddedMap.Width)
                {
                    paddedMap[dstX, dstY] = map[x, y];
                }
            }
        }

        using Image<Rgba32> actualBicubic = source.Clone(
            x => x.DisplacementMap(
                map,
                10F,
                80F,
                PixelComponent.Red,
                PixelComponent.Green,
                mapLocation,
                KnownResamplers.Bicubic,
                BorderWrappingMode.None,
                BorderWrappingMode.None));

        using Image<Rgba32> expectedBicubic = source.Clone(
            x => x.DisplacementMap(
                paddedMap,
                10F,
                80F,
                PixelComponent.Red,
                PixelComponent.Green,
                KnownResamplers.Bicubic,
                BorderWrappingMode.None,
                BorderWrappingMode.None));

        ImageComparer.Exact.VerifySimilarity(expectedBicubic, actualBicubic);
    }

    /// <summary>
    /// Verifies zero scale, huge scale, disjoint/empty rectangles, and clipped overlapping rectangles.
    /// </summary>
    /// <param name="provider">The source image provider.</param>
    [Theory]
    [WithTestPatternImages(20, 12, PixelTypes.Rgba32)]
    public void DisplacementMap_ZeroScaleHugeScaleAndRectangles_BehaveAsSpecified(TestImageProvider<Rgba32> provider)
    {
        using Image<Rgba32> source = provider.GetImage();
        using Image<Rgba32> map = new(source.Width, source.Height, new Rgba32(0, 0, 0, 255));

        // Zero scale is an exact no-op.
        using (Image<Rgba32> zeroScale = source.Clone())
        {
            zeroScale.Mutate(x => x.DisplacementMap(map, 0F, PixelComponent.Alpha, PixelComponent.Alpha));
            ImageComparer.Exact.VerifySimilarity(source, zeroScale);
        }

        // Huge scale moves every pixel out of bounds to transparent black under BorderWrappingMode.None for both resamplers.
        using (Image<Rgba32> transparent = new(source.Width, source.Height))
        {
            using Image<Rgba32> hugeNearest = source.Clone(
                x => x.DisplacementMap(map, 1e30F, PixelComponent.Alpha, PixelComponent.Alpha, KnownResamplers.NearestNeighbor));

            using Image<Rgba32> hugeBicubic = source.Clone(
                x => x.DisplacementMap(map, 1e30F, PixelComponent.Alpha, PixelComponent.Alpha, KnownResamplers.Bicubic));

            ImageComparer.Exact.VerifySimilarity(transparent, hugeNearest);
            ImageComparer.Exact.VerifySimilarity(transparent, hugeBicubic);
        }

        // Disjoint and empty rectangles are exact no-ops.
        using (Image<Rgba32> disjoint = source.Clone())
        {
            disjoint.Mutate(x => x.DisplacementMap(map, 10F, PixelComponent.Alpha, PixelComponent.Alpha, new Rectangle(50, 50, 10, 10)));
            disjoint.Mutate(x => x.DisplacementMap(map, 10F, PixelComponent.Alpha, PixelComponent.Alpha, Rectangle.Empty));
            ImageComparer.Exact.VerifySimilarity(source, disjoint);
        }

        // Partially out-of-bounds rectangle clips to the image intersection.
        using Image<Rgba32> clipped = source.Clone();
        using Image<Rgba32> expectedClipped = source.Clone();
        clipped.Mutate(x => x.DisplacementMap(map, 4F, PixelComponent.Alpha, PixelComponent.Alpha, new Rectangle(-4, -2, 12, 8)));
        expectedClipped.Mutate(x => x.DisplacementMap(map, 4F, PixelComponent.Alpha, PixelComponent.Alpha, new Rectangle(0, 0, 8, 6)));

        ImageComparer.Exact.VerifySimilarity(expectedClipped, clipped);
    }

    /// <summary>
    /// Verifies SIMD parity for <see cref="Rgba32"/> across all five <see cref="BorderWrappingMode"/> values
    /// for <see cref="KnownResamplers.NearestNeighbor"/> and <see cref="KnownResamplers.Triangle"/>.
    /// </summary>
    /// <param name="serializedProvider">The serialized provider passed through <see cref="FeatureTestRunner"/>.</param>
    private static void CheckRgba32Simd(string serializedProvider)
    {
        TestImageProvider<Rgba32> provider = FeatureTestRunner.DeserializeForXunit<TestImageProvider<Rgba32>>(serializedProvider);
        using Image<Rgba32> source = provider.GetImage();
        using Image<Rgba32> map = CreateWaveMap(source.Size);

        ReadOnlySpan<BorderWrappingMode> modes =
        [
            BorderWrappingMode.None,
            BorderWrappingMode.Repeat,
            BorderWrappingMode.Wrap,
            BorderWrappingMode.Mirror,
            BorderWrappingMode.Bounce,
        ];

        foreach (BorderWrappingMode mode in modes)
        {
            using Image<Rgba32> actualNearest = source.Clone();
            using Image<Rgba32> expectedNearest = ComputeNearestReference(
                source,
                map,
                14F,
                -9F,
                PixelComponent.Red,
                PixelComponent.Green,
                Point.Empty,
                mode,
                mode);

            actualNearest.Mutate(x => x.DisplacementMap(
                map,
                14F,
                -9F,
                PixelComponent.Red,
                PixelComponent.Green,
                KnownResamplers.NearestNeighbor,
                mode,
                mode));

            ImageComparer.Exact.VerifySimilarity(expectedNearest, actualNearest);

            // Built-in SIMD IVectorizedResampler (Triangle) must match a scalar custom Triangle resampler bit-for-bit.
            using Image<Rgba32> simdTriangle = source.Clone(
                x => x.DisplacementMap(map, 14F, -9F, PixelComponent.Red, PixelComponent.Green, KnownResamplers.Triangle, mode, mode));

            using Image<Rgba32> scalarTriangle = source.Clone(
                x => x.DisplacementMap(map, 14F, -9F, PixelComponent.Red, PixelComponent.Green, default(CustomTriangleResampler), mode, mode));

            ImageComparer.Exact.VerifySimilarity(scalarTriangle, simdTriangle);
        }
    }

    /// <summary>
    /// Verifies exact bit preservation for HDR <see cref="RgbaVector"/> source pixels under nearest-neighbor
    /// and SIMD parity under weighted resampling across feature sets.
    /// </summary>
    /// <param name="serializedProvider">The serialized HDR provider passed through <see cref="FeatureTestRunner"/>.</param>
    private static void CheckHdrSimd(string serializedProvider)
    {
        TestImageProvider<RgbaVector> provider = FeatureTestRunner.DeserializeForXunit<TestImageProvider<RgbaVector>>(serializedProvider);
        using Image<RgbaVector> source = provider.GetImage();

        // A 129-pixel width exercises full SIMD blocks plus a scalar remainder on a real HDR photograph.
        source.Mutate(x => x.Resize(129, 17));
        using Image<Rgba32> map = CreateWaveMap(source.Size);

        using Image<RgbaVector> actual = source.Clone();
        using Image<RgbaVector> expected = ComputeNearestReference(
            source,
            map,
            12F,
            -7F,
            PixelComponent.Red,
            PixelComponent.Green,
            Point.Empty,
            BorderWrappingMode.Repeat,
            BorderWrappingMode.None);

        actual.Mutate(x => x.DisplacementMap(
            map,
            12F,
            -7F,
            PixelComponent.Red,
            PixelComponent.Green,
            KnownResamplers.NearestNeighbor,
            BorderWrappingMode.Repeat,
            BorderWrappingMode.None));

        ImageComparer.Exact.VerifySimilarity(expected, actual);

        // Weighted resampling preserves HDR (> 1.0) values and matches scalar resampler evaluation.
        using Image<RgbaVector> simdTriangle = source.Clone(
            x => x.DisplacementMap(
                map,
                12F,
                -7F,
                PixelComponent.Red,
                PixelComponent.Green,
                KnownResamplers.Triangle,
                BorderWrappingMode.Repeat,
                BorderWrappingMode.None));

        using Image<RgbaVector> scalarTriangle = source.Clone(
            x => x.DisplacementMap(
                map,
                12F,
                -7F,
                PixelComponent.Red,
                PixelComponent.Green,
                default(CustomTriangleResampler),
                BorderWrappingMode.Repeat,
                BorderWrappingMode.None));

        ImageComparer.Exact.VerifySimilarity(scalarTriangle, simdTriangle);
    }

    /// <summary>
    /// Reads the dimensions of the image supplied by <paramref name="provider"/> without leaking the temporary image.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    /// <returns>The image dimensions.</returns>
    private static Size GetImageSize<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> probe = provider.GetImage();
        return probe.Size;
    }

    /// <summary>
    /// Builds a cross-axis multi-frequency wave displacement map sized to <paramref name="provider"/>.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    /// <returns>A newly allocated <see cref="Image{Rgba32}"/> wave displacement map.</returns>
    private static Image<Rgba32> CreateWaveMap<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
        => CreateWaveMap(GetImageSize(provider));

    /// <summary>
    /// Builds a cross-axis multi-frequency sinusoidal wave displacement map:
    /// Red varies with Y (bending vertical lines into horizontal waves), Green varies with X (bending horizontal lines into vertical waves),
    /// Blue carries a diagonal ripple, and Alpha carries a vertical ramp.
    /// </summary>
    /// <param name="size">The map dimensions.</param>
    /// <returns>A newly allocated <see cref="Image{Rgba32}"/> wave displacement map.</returns>
    private static Image<Rgba32> CreateWaveMap(Size size)
    {
        Image<Rgba32> map = new(size.Width, size.Height);
        float invW = size.Width > 1 ? 1F / (size.Width - 1) : 0F;
        float invH = size.Height > 1 ? 1F / (size.Height - 1) : 0F;

        for (int y = 0; y < size.Height; y++)
        {
            float ny = y * invH;
            float r = 0.5F + (0.5F * MathF.Sin(ny * MathF.PI * 10F));
            float a = 0.25F + (0.75F * ny);

            for (int x = 0; x < size.Width; x++)
            {
                float nx = x * invW;
                float g = 0.5F + (0.5F * MathF.Sin(nx * MathF.PI * 10F));
                float b = 0.5F + (0.5F * MathF.Cos((nx + ny) * MathF.PI * 8F));
                map[x, y] = PixelOperations<Rgba32>.Instance.FromVector4(Configuration.Default, new Vector4(r, g, b, a), PixelVectorRepresentation.Normalized);
            }
        }

        return map;
    }

    /// <summary>
    /// Builds a smooth circular magnifying-lens displacement map sized to <paramref name="provider"/>.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    /// <returns>A newly allocated <see cref="Image{Rgba32}"/> radial lens displacement map.</returns>
    private static Image<Rgba32> CreateRadialLensMap<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
        => CreateRadialLensMap(GetImageSize(provider));

    /// <summary>
    /// Builds a smooth circular magnifying-lens displacement map that pulls interior pixels radially inward
    /// from the center and smoothly falls off to neutral <c>0.5F</c> outside the inscribed circle.
    /// </summary>
    /// <param name="size">The map dimensions.</param>
    /// <returns>A newly allocated <see cref="Image{Rgba32}"/> radial lens displacement map.</returns>
    private static Image<Rgba32> CreateRadialLensMap(Size size)
    {
        Image<Rgba32> map = new(size.Width, size.Height);
        float cx = (size.Width - 1) * 0.5F;
        float cy = (size.Height - 1) * 0.5F;
        float invRadius = 2F / MathF.Max(1F, MathF.Min(size.Width, size.Height));

        for (int y = 0; y < size.Height; y++)
        {
            float dy = (y - cy) * invRadius;
            for (int x = 0; x < size.Width; x++)
            {
                float dx = (x - cx) * invRadius;
                float r2 = (dx * dx) + (dy * dy);
                float r = 0.5F;
                float g = 0.5F;

                if (r2 < 1F)
                {
                    // Normalize dx * (1 - r^2) by its exact maximum 2 / (3 * sqrt(3)) so the lens uses the full [0, 1]
                    // channel range while remaining smooth and seam-free at the circular boundary r == 1.
                    float strength = 1.2990381F * (1F - r2);
                    r = 0.5F - (dx * strength);
                    g = 0.5F - (dy * strength);
                }

                map[x, y] = PixelOperations<Rgba32>.Instance.FromVector4(
                    Configuration.Default,
                    new Vector4(r, g, 0.5F, 1F),
                    PixelVectorRepresentation.Normalized);
            }
        }

        return map;
    }

    /// <summary>
    /// Computes an independent scalar nearest-neighbor reference image directly from the W3C displacement equation.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <typeparam name="TPixelMap">The map pixel format.</typeparam>
    /// <param name="source">The source image.</param>
    /// <param name="map">The displacement map image.</param>
    /// <param name="scaleX">The horizontal displacement scale, in pixels.</param>
    /// <param name="scaleY">The vertical displacement scale, in pixels.</param>
    /// <param name="xComponent">The map component controlling X displacement.</param>
    /// <param name="yComponent">The map component controlling Y displacement.</param>
    /// <param name="mapLocation">The map origin in source coordinates.</param>
    /// <param name="wrapX">The horizontal border wrapping mode.</param>
    /// <param name="wrapY">The vertical border wrapping mode.</param>
    /// <returns>The expected displaced image.</returns>
    private static Image<TPixel> ComputeNearestReference<TPixel, TPixelMap>(
        Image<TPixel> source,
        Image<TPixelMap> map,
        float scaleX,
        float scaleY,
        PixelComponent xComponent,
        PixelComponent yComponent,
        Point mapLocation,
        BorderWrappingMode wrapX,
        BorderWrappingMode wrapY)
        where TPixel : unmanaged, IPixel<TPixel>
        where TPixelMap : unmanaged, IPixel<TPixelMap>
    {
        Image<TPixel> expected = new(source.Width, source.Height);
        TransformBounds bounds = new(source.Bounds, source.Bounds);

        for (int y = 0; y < source.Height; y++)
        {
            int my = y - mapLocation.Y;
            for (int x = 0; x < source.Width; x++)
            {
                int mx = x - mapLocation.X;
                Vector4 m = (uint)mx < (uint)map.Width && (uint)my < (uint)map.Height
                    ? PixelOperations<TPixelMap>.Instance.ToVector4(Configuration.Default, map[mx, my], PixelVectorRepresentation.UnassociatedNormalized)
                    : Vector4.Zero;

                float cx = SelectComponent(m, xComponent);
                float cy = SelectComponent(m, yComponent);
                float edgeX = (x + 0.5F) + ((cx - 0.5F) * scaleX);
                float edgeY = (y + 0.5F) + ((cy - 0.5F) * scaleY);

                expected[x, y] = TransformUtilities.TryGetNearestNeighborIndices(edgeX, edgeY, bounds, wrapX, wrapY, out int sx, out int sy)
                    ? source[sx, sy]
                    : default;
            }
        }

        return expected;
    }

    /// <summary>
    /// Reads one component from an unassociated <see cref="Vector4"/> pixel.
    /// </summary>
    /// <param name="pixel">The unassociated RGBA vector.</param>
    /// <param name="component">The component to select.</param>
    /// <returns>The selected component value.</returns>
    private static float SelectComponent(Vector4 pixel, PixelComponent component)
        => component switch
        {
            PixelComponent.Red => pixel.X,
            PixelComponent.Green => pixel.Y,
            PixelComponent.Blue => pixel.Z,
            _ => pixel.W,
        };

    /// <summary>
    /// Custom value-type <see cref="IResampler"/> implementing a bilinear triangle kernel without the internal SIMD operator.
    /// </summary>
    private readonly struct CustomTriangleResampler : IResampler
    {
        /// <inheritdoc />
        public float Radius => 1F;

        /// <inheritdoc />
        public float GetValue(float x) => MathF.Max(0F, 1F - MathF.Abs(x));

        /// <inheritdoc />
        public void ApplyTransform<TPixel>(IResamplingTransformImageProcessor<TPixel> processor)
            where TPixel : unmanaged, IPixel<TPixel>
            => processor.ApplyTransform(in this);
    }

    /// <summary>
    /// Reference-type <see cref="IResampler"/> used to verify value-type guard validation.
    /// </summary>
    private sealed class ReferenceTypeResampler : IResampler
    {
        /// <inheritdoc />
        public float Radius => 1F;

        /// <inheritdoc />
        public float GetValue(float x) => MathF.Max(0F, 1F - MathF.Abs(x));

        /// <inheritdoc />
        public void ApplyTransform<TPixel>(IResamplingTransformImageProcessor<TPixel> processor)
            where TPixel : unmanaged, IPixel<TPixel>
        {
        }
    }
}
