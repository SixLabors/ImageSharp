// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Tests.TestUtilities;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;

namespace SixLabors.ImageSharp.Tests.Formats.Jpg;

[Trait("Format", "Jpg")]
public partial class JpegEncoderTests
{
    private static JpegEncoder JpegEncoder => new();

    private static readonly TheoryData<int> TestQualities = new()
    {
        40,
        80,
        100,
    };

    public static readonly TheoryData<JpegColorType, int, float> NonSubsampledEncodingSetups = new()
    {
        { JpegColorType.Rgb, 100, 0.0238f / 100 },
        { JpegColorType.Rgb, 80,  1.3044f / 100 },
        { JpegColorType.Rgb, 40,  2.9879f / 100 },
        { JpegColorType.YCbCrRatio444, 100, 0.0780f / 100 },
        { JpegColorType.YCbCrRatio444, 80,  1.4585f / 100 },
        { JpegColorType.YCbCrRatio444, 40,  3.1413f / 100 },
    };

    // Each table below holds the limits of one test image. A limit is the largest difference measured on x64 with AVX-512, AVX2,
    // SSE and scalar code, as a percentage with four decimal places, raised by one in the last place.
    public static readonly TheoryData<JpegColorType, int, float> TestPattern600x400EncodingSetups = new()
    {
        { JpegColorType.Rgb, 100, 0.0041f / 100 },
        { JpegColorType.Rgb, 80,  0.3411f / 100 },
        { JpegColorType.Rgb, 40,  0.9998f / 100 },
        { JpegColorType.YCbCrRatio444, 100, 0.0503f / 100 },
        { JpegColorType.YCbCrRatio444, 80,  0.9872f / 100 },
        { JpegColorType.YCbCrRatio444, 40,  2.4337f / 100 },
    };

    public static readonly TheoryData<JpegColorType, int, float> TestPattern158x24EncodingSetups = new()
    {
        { JpegColorType.Rgb, 100, 0.0066f / 100 },
        { JpegColorType.Rgb, 80,  0.6196f / 100 },
        { JpegColorType.Rgb, 40,  1.7573f / 100 },
        { JpegColorType.YCbCrRatio444, 100, 0.0556f / 100 },
        { JpegColorType.YCbCrRatio444, 80,  1.3915f / 100 },
        { JpegColorType.YCbCrRatio444, 40,  3.7519f / 100 },
    };

    public static readonly TheoryData<JpegColorType, int, float> TestPattern153x21EncodingSetups = new()
    {
        { JpegColorType.Rgb, 100, 0.0072f / 100 },
        { JpegColorType.Rgb, 80,  0.6239f / 100 },
        { JpegColorType.Rgb, 40,  1.8432f / 100 },
        { JpegColorType.YCbCrRatio444, 100, 0.0538f / 100 },
        { JpegColorType.YCbCrRatio444, 80,  1.3263f / 100 },
        { JpegColorType.YCbCrRatio444, 40,  3.6587f / 100 },
    };

    public static readonly TheoryData<JpegColorType, int, float> TestPattern143x81EncodingSetups = new()
    {
        { JpegColorType.Rgb, 100, 0.0054f / 100 },
        { JpegColorType.Rgb, 80,  0.5105f / 100 },
        { JpegColorType.Rgb, 40,  1.5341f / 100 },
        { JpegColorType.YCbCrRatio444, 100, 0.0511f / 100 },
        { JpegColorType.YCbCrRatio444, 80,  1.1448f / 100 },
        { JpegColorType.YCbCrRatio444, 40,  3.0923f / 100 },
    };

    public static readonly TheoryData<JpegColorType, int, float> TestPattern138x24EncodingSetups = new()
    {
        { JpegColorType.Rgb, 100, 0.0070f / 100 },
        { JpegColorType.Rgb, 80,  0.5993f / 100 },
        { JpegColorType.Rgb, 40,  1.6854f / 100 },
        { JpegColorType.YCbCrRatio444, 100, 0.0548f / 100 },
        { JpegColorType.YCbCrRatio444, 80,  1.4204f / 100 },
        { JpegColorType.YCbCrRatio444, 40,  3.6841f / 100 },
    };

    public static readonly TheoryData<JpegColorType, int, float> TestPattern96x48EncodingSetups = new()
    {
        { JpegColorType.Rgb, 100, 0.0059f / 100 },
        { JpegColorType.Rgb, 80,  0.4048f / 100 },
        { JpegColorType.Rgb, 40,  1.2324f / 100 },
        { JpegColorType.YCbCrRatio444, 100, 0.0495f / 100 },
        { JpegColorType.YCbCrRatio444, 80,  0.9196f / 100 },
        { JpegColorType.YCbCrRatio444, 40,  2.2742f / 100 },
    };

    public static readonly TheoryData<JpegColorType, int, float> TestPattern73x71EncodingSetups = new()
    {
        { JpegColorType.Rgb, 100, 0.0035f / 100 },
        { JpegColorType.Rgb, 80,  0.4296f / 100 },
        { JpegColorType.Rgb, 40,  1.1475f / 100 },
        { JpegColorType.YCbCrRatio444, 100, 0.0524f / 100 },
        { JpegColorType.YCbCrRatio444, 80,  1.2328f / 100 },
        { JpegColorType.YCbCrRatio444, 40,  2.9088f / 100 },
    };

    public static readonly TheoryData<JpegColorType, int, float> TestPattern48x24EncodingSetups = new()
    {
        { JpegColorType.Rgb, 100, 0.0050f / 100 },
        { JpegColorType.Rgb, 80,  0.5486f / 100 },
        { JpegColorType.Rgb, 40,  1.5557f / 100 },
        { JpegColorType.YCbCrRatio444, 100, 0.0550f / 100 },
        { JpegColorType.YCbCrRatio444, 80,  1.3013f / 100 },
        { JpegColorType.YCbCrRatio444, 40,  3.5000f / 100 },
    };

    public static readonly TheoryData<JpegColorType, int, float> SolidGray1x1EncodingSetups = new()
    {
        { JpegColorType.Rgb, 100, 0.0001f / 100 },
        { JpegColorType.Rgb, 80,  0.0001f / 100 },
        { JpegColorType.Rgb, 40,  0.2943f / 100 },
        { JpegColorType.YCbCrRatio444, 100, 0.0001f / 100 },
        { JpegColorType.YCbCrRatio444, 80,  0.0001f / 100 },
        { JpegColorType.YCbCrRatio444, 40,  0.0001f / 100 },
    };

    public static readonly TheoryData<JpegColorType, int, float> SolidColor1x1EncodingSetups = new()
    {
        { JpegColorType.Rgb, 100, 0.0001f / 100 },
        { JpegColorType.Rgb, 80,  0.0001f / 100 },
        { JpegColorType.Rgb, 40,  0.1962f / 100 },
        { JpegColorType.YCbCrRatio444, 100, 0.0001f / 100 },
        { JpegColorType.YCbCrRatio444, 80,  0.0982f / 100 },
        { JpegColorType.YCbCrRatio444, 40,  0.1962f / 100 },
    };

    public static readonly TheoryData<JpegColorType, int, float> TestPattern7x5EncodingSetups = new()
    {
        { JpegColorType.Rgb, 100, 0.0170f / 100 },
        { JpegColorType.Rgb, 80,  1.1290f / 100 },
        { JpegColorType.Rgb, 40,  3.9217f / 100 },
        { JpegColorType.YCbCrRatio444, 100, 0.0814f / 100 },
        { JpegColorType.YCbCrRatio444, 80,  2.5576f / 100 },
        { JpegColorType.YCbCrRatio444, 40,  6.5996f / 100 },
    };

    public static readonly TheoryData<JpegColorType, int, float> TestPattern46x8EncodingSetups = new()
    {
        { JpegColorType.Rgb, 100, 0.0097f / 100 },
        { JpegColorType.Rgb, 80,  1.1359f / 100 },
        { JpegColorType.Rgb, 40,  3.2136f / 100 },
        { JpegColorType.YCbCrRatio444, 100, 0.0697f / 100 },
        { JpegColorType.YCbCrRatio444, 80,  2.1480f / 100 },
        { JpegColorType.YCbCrRatio444, 40,  5.7416f / 100 },
    };

    public static readonly TheoryData<JpegColorType, int, float> TestPattern51x7EncodingSetups = new()
    {
        { JpegColorType.Rgb, 100, 0.0087f / 100 },
        { JpegColorType.Rgb, 80,  0.8918f / 100 },
        { JpegColorType.Rgb, 40,  2.6876f / 100 },
        { JpegColorType.YCbCrRatio444, 100, 0.0619f / 100 },
        { JpegColorType.YCbCrRatio444, 80,  1.9241f / 100 },
        { JpegColorType.YCbCrRatio444, 40,  5.7180f / 100 },
    };

    public static readonly TheoryData<JpegColorType, int, float> TestPattern96x96EncodingSetups = new()
    {
        { JpegColorType.Rgb, 100, 0.0050f / 100 },
        { JpegColorType.Rgb, 80,  0.4094f / 100 },
        { JpegColorType.Rgb, 40,  1.2119f / 100 },
        { JpegColorType.YCbCrRatio444, 100, 0.0504f / 100 },
        { JpegColorType.YCbCrRatio444, 80,  0.9069f / 100 },
        { JpegColorType.YCbCrRatio444, 40,  2.2988f / 100 },
    };

    public static readonly TheoryData<JpegColorType, int, float> TestPattern48x48EncodingSetups = new()
    {
        { JpegColorType.Rgb, 100, 0.0052f / 100 },
        { JpegColorType.Rgb, 80,  0.4357f / 100 },
        { JpegColorType.Rgb, 40,  1.3448f / 100 },
        { JpegColorType.YCbCrRatio444, 100, 0.0504f / 100 },
        { JpegColorType.YCbCrRatio444, 80,  1.0495f / 100 },
        { JpegColorType.YCbCrRatio444, 40,  2.7977f / 100 },
    };

    public static readonly TheoryData<JpegColorType, int, float> SubsampledEncodingSetups = new()
    {
        { JpegColorType.YCbCrRatio422, 100, 0.4895f / 100 },
        { JpegColorType.YCbCrRatio422, 80,  1.6043f / 100 },
        { JpegColorType.YCbCrRatio422, 40,  3.1996f / 100 },
        { JpegColorType.YCbCrRatio420, 100, 0.5790f / 100 },
        { JpegColorType.YCbCrRatio420, 80,  1.6692f / 100 },
        { JpegColorType.YCbCrRatio420, 40,  3.2324f / 100 },
        { JpegColorType.YCbCrRatio411, 100, 0.6868f / 100 },
        { JpegColorType.YCbCrRatio411, 80,  1.7139f / 100 },
        { JpegColorType.YCbCrRatio411, 40,  3.2634f / 100 },
        { JpegColorType.YCbCrRatio410, 100, 0.7357f / 100 },
        { JpegColorType.YCbCrRatio410, 80,  1.7495f / 100 },
        { JpegColorType.YCbCrRatio410, 40,  3.2911f / 100 },
    };

    public static readonly TheoryData<JpegColorType, int, float> LuminanceEncodingSetups = new()
    {
        { JpegColorType.Luminance, 100, 0.0175f / 100 },
        { JpegColorType.Luminance, 80,  0.6730f / 100 },
        { JpegColorType.Luminance, 40, 0.9943f / 100 },
    };

    [Theory]
    [WithFile(TestImages.Png.CalliphoraPartial, nameof(NonSubsampledEncodingSetups), PixelTypes.Rgb24)]
    [WithFile(TestImages.Png.CalliphoraPartial, nameof(SubsampledEncodingSetups), PixelTypes.Rgb24)]
    [WithFile(TestImages.Png.BikeGrayscale, nameof(LuminanceEncodingSetups), PixelTypes.L8)]
    public void EncodeBaseline_Interleaved<TPixel>(TestImageProvider<TPixel> provider, JpegColorType colorType, int quality, float tolerance)
        where TPixel : unmanaged, IPixel<TPixel> => TestJpegEncoderCore(provider, colorType, quality, tolerance);

    [Theory]
    [WithFile(TestImages.Png.CalliphoraPartial, nameof(NonSubsampledEncodingSetups), PixelTypes.Rgb24)]
    [WithFile(TestImages.Png.CalliphoraPartial, nameof(SubsampledEncodingSetups), PixelTypes.Rgb24)]
    [WithFile(TestImages.Png.BikeGrayscale, nameof(LuminanceEncodingSetups), PixelTypes.L8)]
    public void EncodeBaseline_NonInterleavedMode<TPixel>(TestImageProvider<TPixel> provider, JpegColorType colorType, int quality, float tolerance)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();

        JpegEncoder encoder = new()
        {
            Quality = quality,
            ColorType = colorType,
            Interleaved = false,
        };
        string info = $"{colorType}-Q{quality}";

        ImageComparer comparer = new TolerantImageComparer(tolerance);

        image.DebugSave(provider, testOutputDetails: $"{info}_Input", extension: "png");
        image.VerifyEncoder(provider, "jpeg", info, encoder, comparer);
    }

    [Theory]
    [WithTestPatternImages(nameof(TestPattern600x400EncodingSetups), 600, 400, PixelTypes.Rgb24)]
    [WithTestPatternImages(nameof(TestPattern158x24EncodingSetups), 158, 24, PixelTypes.Rgb24)]
    [WithTestPatternImages(nameof(TestPattern153x21EncodingSetups), 153, 21, PixelTypes.Rgb24)]
    [WithTestPatternImages(nameof(TestPattern143x81EncodingSetups), 143, 81, PixelTypes.Rgb24)]
    [WithTestPatternImages(nameof(TestPattern138x24EncodingSetups), 138, 24, PixelTypes.Rgb24)]
    [WithTestPatternImages(nameof(TestPattern96x48EncodingSetups), 96, 48, PixelTypes.Rgb24)]
    [WithTestPatternImages(nameof(TestPattern73x71EncodingSetups), 73, 71, PixelTypes.Rgb24)]
    [WithTestPatternImages(nameof(TestPattern48x24EncodingSetups), 48, 24, PixelTypes.Rgb24)]
    public void EncodeBaseline_WorksWithDifferentSizes<TPixel>(TestImageProvider<TPixel> provider, JpegColorType colorType, int quality, float tolerance)
        where TPixel : unmanaged, IPixel<TPixel> => TestJpegEncoderCore(provider, colorType, quality, tolerance);

    [Theory]
    [WithSolidFilledImages(nameof(SolidGray1x1EncodingSetups), 1, 1, 100, 100, 100, 255, PixelTypes.L8)]
    [WithSolidFilledImages(nameof(SolidColor1x1EncodingSetups), 1, 1, 255, 100, 50, 255, PixelTypes.Rgb24)]
    [WithTestPatternImages(nameof(TestPattern7x5EncodingSetups), 7, 5, PixelTypes.Rgb24)]
    [WithTestPatternImages(nameof(TestPattern46x8EncodingSetups), 46, 8, PixelTypes.Rgb24)]
    [WithTestPatternImages(nameof(TestPattern51x7EncodingSetups), 51, 7, PixelTypes.Rgb24)]
    public void EncodeBaseline_WithSmallImages_WorksWithDifferentSizes<TPixel>(
        TestImageProvider<TPixel> provider,
        JpegColorType colorType,
        int quality,
        float tolerance)
        where TPixel : unmanaged, IPixel<TPixel> => TestJpegEncoderCore(provider, colorType, quality, tolerance);

    [Theory]
    [WithSolidFilledImages(1, 1, 100, 100, 100, 255, PixelTypes.Rgb24, 100)]
    [WithSolidFilledImages(1, 1, 100, 100, 100, 255, PixelTypes.L8, 100)]
    [WithSolidFilledImages(1, 1, 100, 100, 100, 255, PixelTypes.L16, 100)]
    [WithSolidFilledImages(1, 1, 100, 100, 100, 255, PixelTypes.La16, 100)]
    [WithSolidFilledImages(1, 1, 100, 100, 100, 255, PixelTypes.La32, 100)]
    public void EncodeBaseline_Grayscale<TPixel>(TestImageProvider<TPixel> provider, int quality)
        where TPixel : unmanaged, IPixel<TPixel> => TestJpegEncoderCore(provider, JpegColorType.Luminance, quality, 0.0001f / 100);

    [Theory]
    [WithTestPatternImages(nameof(TestPattern96x96EncodingSetups), 96, 96, PixelTypes.Rgb24 | PixelTypes.Bgr24)]
    [WithTestPatternImages(nameof(TestPattern48x48EncodingSetups), 48, 48, PixelTypes.Rgb24 | PixelTypes.Bgr24)]
    public void EncodeBaseline_IsNotBoundToSinglePixelType<TPixel>(TestImageProvider<TPixel> provider, JpegColorType colorType, int quality, float tolerance)
        where TPixel : unmanaged, IPixel<TPixel> => TestJpegEncoderCore(provider, colorType, quality, tolerance);

    // Each row has the limit for its image. The chroma subsampling of the test pattern loses most.
    [Theory]
    [WithFile(TestImages.Png.CalliphoraPartial, PixelTypes.Rgb24, JpegColorType.YCbCrRatio444, 0.0767f / 100)]
    [WithTestPatternImages(587, 821, PixelTypes.Rgb24, JpegColorType.YCbCrRatio444, 0.0503f / 100)]
    [WithTestPatternImages(677, 683, PixelTypes.Rgb24, JpegColorType.YCbCrRatio420, 3.2843f / 100)]
    [WithSolidFilledImages(400, 400, nameof(Color.Red), PixelTypes.Rgb24, JpegColorType.YCbCrRatio420, 0.0980f / 100)]
    public void EncodeBaseline_WorksWithDiscontiguousBuffers<TPixel>(TestImageProvider<TPixel> provider, JpegColorType colorType, float tolerance)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        provider.LimitAllocatorBufferCapacity().InBytesSqrt(200);
        TestJpegEncoderCore(provider, colorType, 100, tolerance);
    }

    [Theory]
    [WithFile(TestImages.Png.CalliphoraPartial, nameof(NonSubsampledEncodingSetups), PixelTypes.Rgb24)]
    [WithFile(TestImages.Png.CalliphoraPartial, nameof(SubsampledEncodingSetups), PixelTypes.Rgb24)]
    [WithFile(TestImages.Png.BikeGrayscale, nameof(LuminanceEncodingSetups), PixelTypes.L8)]
    public void EncodeProgressive_DefaultNumberOfScans<TPixel>(TestImageProvider<TPixel> provider, JpegColorType colorType, int quality, float tolerance)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();

        JpegEncoder encoder = new()
        {
            Quality = quality,
            ColorType = colorType,
            Progressive = true
        };
        string info = $"{colorType}-Q{quality}";

        ImageComparer comparer = new TolerantImageComparer(tolerance);

        image.DebugSave(provider, testOutputDetails: $"{info}_Input", extension: "png");
        image.VerifyEncoder(provider, "jpeg", info, encoder, comparer);
    }

    [Theory]
    [WithFile(TestImages.Png.CalliphoraPartial, nameof(NonSubsampledEncodingSetups), PixelTypes.Rgb24)]
    [WithFile(TestImages.Png.CalliphoraPartial, nameof(SubsampledEncodingSetups), PixelTypes.Rgb24)]
    [WithFile(TestImages.Png.BikeGrayscale, nameof(LuminanceEncodingSetups), PixelTypes.L8)]
    public void EncodeProgressive_CustomNumberOfScans<TPixel>(TestImageProvider<TPixel> provider, JpegColorType colorType, int quality, float tolerance)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();

        JpegEncoder encoder = new()
        {
            Quality = quality,
            ColorType = colorType,
            Progressive = true,
            ProgressiveScans = 4,
            RestartInterval = 7
        };
        string info = $"{colorType}-Q{quality}";

        using Image<TPixel> image2 = image.RoundTripThroughEncoder<TPixel>(encoder);

        // TEMP: Save decoded output as PNG so we can do a pixel compare.
        image2.DebugSave(provider, testOutputDetails: info, extension: "png");

        ImageComparer comparer = new TolerantImageComparer(tolerance);
        image.DebugSave(provider, testOutputDetails: $"{info}_Input", extension: "png");
        image.VerifyEncoder(provider, "jpeg", info, encoder, comparer);
    }

    [Theory]
    [InlineData(JpegColorType.YCbCrRatio420)]
    [InlineData(JpegColorType.YCbCrRatio444)]
    public async Task Encode_IsCancellable(JpegColorType colorType)
    {
        CancellationTokenSource cts = new();
        using PausedStream pausedStream = new(new MemoryStream());
        pausedStream.OnWaiting(s =>
        {
            // after some writing
            if (s.Position >= 500)
            {
                cts.Cancel();
                pausedStream.Release();
            }
            else
            {
                // allows this/next wait to unblock
                pausedStream.Next();
            }
        });

        using Image<Rgba32> image = new(5000, 5000);
        await Assert.ThrowsAsync<TaskCanceledException>(async () =>
        {
            JpegEncoder encoder = new() { ColorType = colorType };
            await image.SaveAsync(pausedStream, encoder, cts.Token);
        });
    }

    // https://github.com/SixLabors/ImageSharp/issues/2595
    [Theory]
    [WithFile(TestImages.Jpeg.Baseline.ForestBridgeDifferentComponentsQuality, PixelTypes.Bgra32)]
    [WithFile(TestImages.Jpeg.Baseline.ForestBridgeDifferentComponentsQuality, PixelTypes.Rgb24)]
    public static void Issue2595<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        image.Mutate(x => x.Crop(132, 1606));

        int[] quality = [100, 50];
        JpegColorType[] colors = [JpegColorType.YCbCrRatio444, JpegColorType.YCbCrRatio420];

        // The limit for each quality and color type, in the order of the two loops.
        float[] limits = [0.0465f / 100, 0.0185f / 100, 1.9925f / 100, 2.0746f / 100];
        for (int i = 0; i < quality.Length; i++)
        {
            int q = quality[i];
            for (int j = 0; j < colors.Length; j++)
            {
                JpegColorType c = colors[j];
                ImageComparer comparer = new TolerantImageComparer(limits[(i * colors.Length) + j]);
                image.VerifyEncoder(provider, "jpeg", $"{q}-{c}", new JpegEncoder() { Quality = q, ColorType = c }, comparer);
            }
        }
    }

    /// <summary>
    /// Encodes the image of the provider and compares the decoded result with the image.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="provider">The image provider.</param>
    /// <param name="colorType">The color type of the encoder.</param>
    /// <param name="quality">The quality of the encoder.</param>
    /// <param name="tolerance">The normalized difference that the comparison permits.</param>
    private static void TestJpegEncoderCore<TPixel>(TestImageProvider<TPixel> provider, JpegColorType colorType, int quality, float tolerance)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();

        JpegEncoder encoder = new()
        {
            Quality = quality,
            ColorType = colorType
        };
        string info = $"{colorType}-Q{quality}";

        ImageComparer comparer = new TolerantImageComparer(tolerance);

        image.DebugSave(provider, testOutputDetails: $"{info}_Input", extension: "png");
        image.VerifyEncoder(provider, "jpeg", info, encoder, comparer);
    }
}
