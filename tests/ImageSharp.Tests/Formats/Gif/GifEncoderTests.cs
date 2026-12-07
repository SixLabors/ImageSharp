// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Heif;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Quantization;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;

// ReSharper disable InconsistentNaming
namespace SixLabors.ImageSharp.Tests.Formats.Gif;

[Trait("Format", "Gif")]
public partial class GifEncoderTests
{
    private const PixelTypes TestPixelTypes = PixelTypes.Rgba32 | PixelTypes.RgbaVector | PixelTypes.Argb32;
    private static readonly ImageComparer ValidatorComparer = ImageComparer.TolerantPercentage(0.0015F);

    public static readonly TheoryData<string, int, int, PixelResolutionUnit> RatioFiles =
    new()
    {
        {
            TestImages.Gif.Rings,
            (int)ImageMetadata.DefaultHorizontalResolution,
            (int)ImageMetadata.DefaultVerticalResolution,
            PixelResolutionUnit.PixelsPerInch
        },
        { TestImages.Gif.Ratio1x4, 1, 4, PixelResolutionUnit.AspectRatio },
        { TestImages.Gif.Ratio4x1, 4, 1, PixelResolutionUnit.AspectRatio }
    };

    public GifEncoderTests()
    {
        // Free the pool on 32 bit:
        if (!TestEnvironment.Is64BitProcess)
        {
            Configuration.Default.MemoryAllocator.ReleaseRetainedResources();
        }
    }

    [Fact]
    public void GifEncoderDefaultInstanceHasNullQuantizer() => Assert.Null(new GifEncoder().Quantizer);

    [Theory]
    [WithTestPatternImages(100, 100, TestPixelTypes, false)]
    [WithTestPatternImages(100, 100, TestPixelTypes, true)]
    public void EncodeGeneratedPatterns<TPixel>(TestImageProvider<TPixel> provider, bool limitAllocationBuffer)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (limitAllocationBuffer)
        {
            provider.LimitAllocatorBufferCapacity().InPixelsSqrt(100);
        }

        using (Image<TPixel> image = provider.GetImage())
        {
            GifEncoder encoder = new()
            {
                // Use the palette quantizer without dithering to ensure results
                // are consistent
                Quantizer = new WebSafePaletteQuantizer(new QuantizerOptions { Dither = null, TransparencyThreshold = 0 })
            };

            // Always save as we need to compare the encoded output.
            provider.Utility.SaveTestOutputFile(image, "gif", encoder);
        }

        // Compare encoded result
        string path = provider.Utility.GetTestOutputFileName("gif", null, true);
        using Image<Rgba32> encoded = Image.Load<Rgba32>(path);
        encoded.CompareToReferenceOutput(ValidatorComparer, provider, null, "gif");
    }

    [Theory]
    [MemberData(nameof(RatioFiles))]
    public void Encode_PreserveRatio(string imagePath, int xResolution, int yResolution, PixelResolutionUnit resolutionUnit)
    {
        GifEncoder options = new();

        TestFile testFile = TestFile.Create(imagePath);
        using Image<Rgba32> input = testFile.CreateRgba32Image();
        using MemoryStream memStream = new();
        input.Save(memStream, options);

        memStream.Position = 0;
        using Image<Rgba32> output = Image.Load<Rgba32>(memStream);
        ImageMetadata meta = output.Metadata;
        Assert.Equal(xResolution, meta.HorizontalResolution);
        Assert.Equal(yResolution, meta.VerticalResolution);
        Assert.Equal(resolutionUnit, meta.ResolutionUnits);
    }

    [Fact]
    public void Encode_IgnoreMetadataIsFalse_CommentsAreWritten()
    {
        GifEncoder options = new();

        TestFile testFile = TestFile.Create(TestImages.Gif.Rings);

        using Image<Rgba32> input = testFile.CreateRgba32Image();
        using MemoryStream memStream = new();
        input.Save(memStream, options);

        memStream.Position = 0;
        using Image<Rgba32> output = Image.Load<Rgba32>(memStream);
        GifMetadata metadata = output.Metadata.GetGifMetadata();
        Assert.Equal(1, metadata.Comments.Count);
        Assert.Equal("ImageSharp", metadata.Comments[0]);
    }

    [Theory]
    [WithFile(TestImages.Gif.Cheers, PixelTypes.Rgba32)]
    public void EncodeGlobalPaletteReturnsSmallerFile<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        GifEncoder encoder = new()
        {
            ColorTableMode = FrameColorTableMode.Global,
            Quantizer = new HexadecatreeQuantizer(new QuantizerOptions { Dither = null })
        };

        // Always save as we need to compare the encoded output.
        provider.Utility.SaveTestOutputFile(image, "gif", encoder, "global");

        encoder = new GifEncoder
        {
            ColorTableMode = FrameColorTableMode.Local,
            Quantizer = new HexadecatreeQuantizer(new QuantizerOptions { Dither = null }),
        };

        provider.Utility.SaveTestOutputFile(image, "gif", encoder, "local");

        FileInfo fileInfoGlobal = new(provider.Utility.GetTestOutputFileName("gif", "global"));
        FileInfo fileInfoLocal = new(provider.Utility.GetTestOutputFileName("gif", "local"));

        Assert.True(fileInfoGlobal.Length < fileInfoLocal.Length);
    }

    [Theory]
    [WithFile(TestImages.Gif.GlobalQuantizationTest, PixelTypes.Rgba32, 427500, 0.1)]
    [WithFile(TestImages.Gif.GlobalQuantizationTest, PixelTypes.Rgba32, 200000, 0.1)]
    [WithFile(TestImages.Gif.GlobalQuantizationTest, PixelTypes.Rgba32, 100000, 0.1)]
    [WithFile(TestImages.Gif.GlobalQuantizationTest, PixelTypes.Rgba32, 50000, 0.1)]
    [WithFile(TestImages.Gif.Cheers, PixelTypes.Rgba32, 4000000, 0.01)]
    [WithFile(TestImages.Gif.Cheers, PixelTypes.Rgba32, 1000000, 0.01)]
    public void Encode_GlobalPalette_DefaultPixelSamplingStrategy<TPixel>(TestImageProvider<TPixel> provider, int maxPixels, double scanRatio)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();

        GifEncoder encoder = new()
        {
            ColorTableMode = FrameColorTableMode.Global,
            PixelSamplingStrategy = new DefaultPixelSamplingStrategy(maxPixels, scanRatio)
        };

        string testOutputFile = provider.Utility.SaveTestOutputFile(
            image,
            "gif",
            encoder,
            testOutputDetails: $"{maxPixels}_{scanRatio}",
            appendPixelTypeToFileName: false);

        // TODO: For proper regression testing of gifs, use a multi-frame reference output, or find a working reference decoder.
        // IImageDecoder referenceDecoder = TestEnvironment.GetReferenceDecoder(testOutputFile);
        // using var encoded = Image.Load<TPixel>(testOutputFile, referenceDecoder);
        // ValidatorComparer.VerifySimilarity(image, encoded);
    }

    [Fact]
    public void NonMutatingEncodePreservesPaletteCount()
    {
        using MemoryStream inStream = new(TestFile.Create(TestImages.Gif.Leo).Bytes);
        using MemoryStream outStream = new();
        inStream.Position = 0;

        Image<Rgba32> image = Image.Load<Rgba32>(inStream);
        GifMetadata metaData = image.Metadata.GetGifMetadata();
        GifFrameMetadata frameMetadata = image.Frames.RootFrame.Metadata.GetGifMetadata();
        FrameColorTableMode colorMode = metaData.ColorTableMode;

        int maxColors;
        if (colorMode == FrameColorTableMode.Global)
        {
            maxColors = metaData.GlobalColorTable.Value.Length;
        }
        else
        {
            maxColors = frameMetadata.LocalColorTable.Value.Length;
        }

        GifEncoder encoder = new()
        {
            ColorTableMode = colorMode,
            Quantizer = new HexadecatreeQuantizer(new QuantizerOptions { MaxColors = maxColors })
        };

        image.Save(outStream, encoder);
        outStream.Position = 0;

        outStream.Position = 0;
        Image<Rgba32> clone = Image.Load<Rgba32>(outStream);

        GifMetadata cloneMetadata = clone.Metadata.GetGifMetadata();
        Assert.Equal(metaData.ColorTableMode, cloneMetadata.ColorTableMode);

        // Gifiddle and Cyotek GifInfo say this image has 64 colors.
        colorMode = cloneMetadata.ColorTableMode;
        if (colorMode == FrameColorTableMode.Global)
        {
            maxColors = metaData.GlobalColorTable.Value.Length;
        }
        else
        {
            maxColors = frameMetadata.LocalColorTable.Value.Length;
        }

        Assert.Equal(64, maxColors);

        for (int i = 0; i < image.Frames.Count; i++)
        {
            GifFrameMetadata iMeta = image.Frames[i].Metadata.GetGifMetadata();
            GifFrameMetadata cMeta = clone.Frames[i].Metadata.GetGifMetadata();

            if (iMeta.ColorTableMode == FrameColorTableMode.Local)
            {
                Assert.Equal(iMeta.LocalColorTable.Value.Length, cMeta.LocalColorTable.Value.Length);
            }

            Assert.Equal(iMeta.FrameDelay, cMeta.FrameDelay);
        }

        image.Dispose();
        clone.Dispose();
    }

    [Theory]
    [WithFile(TestImages.Gif.Issues.Issue2288_A, PixelTypes.Rgba32)]
    [WithFile(TestImages.Gif.Issues.Issue2288_B, PixelTypes.Rgba32)]
    [WithFile(TestImages.Gif.Issues.Issue2288_C, PixelTypes.Rgba32)]
    [WithFile(TestImages.Gif.Issues.Issue2288_D, PixelTypes.Rgba32)]
    public void OptionalExtensionsShouldBeHandledProperly<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        provider.Utility.SaveTestOutputFile(image, extension: "gif");

        using FileStream fs = File.OpenRead(provider.Utility.GetTestOutputFileName("gif"));
        using Image<TPixel> image2 = Image.Load<TPixel>(fs);
        Assert.Equal(image.Frames.Count, image2.Frames.Count);
    }

    [Theory]
    [WithFile(TestImages.Png.APng, PixelTypes.Rgba32)]
    public void Encode_AnimatedFormatTransform_FromPng<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (TestEnvironment.RunsOnCI && !TestEnvironment.IsWindows)
        {
            return;
        }

        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);

        using MemoryStream memStream = new();
        image.Save(memStream, new GifEncoder());
        memStream.Position = 0;

        using Image<TPixel> output = Image.Load<TPixel>(memStream);

        // TODO: Find a better way to compare.
        // The image has been visually checked but the quantization and frame trimming pattern used in the gif encoder
        // means we cannot use an exact comparison nor replicate using the quantizing processor.
        ImageComparer.TolerantPercentage(1.51f).VerifySimilarity(output, image);

        PngMetadata png = image.Metadata.GetPngMetadata();
        GifMetadata gif = output.Metadata.GetGifMetadata();

        Assert.Equal(png.RepeatCount, gif.RepeatCount);

        for (int i = 0; i < image.Frames.Count; i++)
        {
            PngFrameMetadata pngF = image.Frames[i].Metadata.GetPngMetadata();
            GifFrameMetadata gifF = output.Frames[i].Metadata.GetGifMetadata();

            Assert.Equal((int)(pngF.FrameDelay.ToDouble() * 100), gifF.FrameDelay);

            switch (pngF.DisposalMode)
            {
                case FrameDisposalMode.RestoreToBackground:
                    Assert.Equal(FrameDisposalMode.RestoreToBackground, gifF.DisposalMode);
                    break;
                case FrameDisposalMode.DoNotDispose:
                default:
                    Assert.Equal(FrameDisposalMode.DoNotDispose, gifF.DisposalMode);
                    break;
            }
        }
    }

    [Theory]
    [WithFile(TestImages.Webp.Lossless.Animated, PixelTypes.Rgba32)]
    public void Encode_AnimatedFormatTransform_FromWebp<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (TestEnvironment.RunsOnCI && !TestEnvironment.IsWindows)
        {
            return;
        }

        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);

        using MemoryStream memStream = new();
        image.Save(memStream, new GifEncoder());
        memStream.Position = 0;

        using Image<TPixel> output = Image.Load<TPixel>(memStream);

        image.Save(provider.Utility.GetTestOutputFileName("gif"), new GifEncoder());

        // TODO: Find a better way to compare.
        // The image has been visually checked but the quantization and frame trimming pattern used in the gif encoder
        // means we cannot use an exact comparison nor replicate using the quantizing processor.
        ImageComparer.TolerantPercentage(0.776f).VerifySimilarity(output, image);

        WebpMetadata webp = image.Metadata.GetWebpMetadata();
        GifMetadata gif = output.Metadata.GetGifMetadata();

        Assert.Equal(webp.RepeatCount, gif.RepeatCount);

        for (int i = 0; i < image.Frames.Count; i++)
        {
            WebpFrameMetadata webpF = image.Frames[i].Metadata.GetWebpMetadata();
            GifFrameMetadata gifF = output.Frames[i].Metadata.GetGifMetadata();

            Assert.Equal(webpF.FrameDelay, (uint)(gifF.FrameDelay * 10));

            switch (webpF.DisposalMode)
            {
                case FrameDisposalMode.RestoreToBackground:
                    Assert.Equal(FrameDisposalMode.RestoreToBackground, gifF.DisposalMode);
                    break;
                case FrameDisposalMode.DoNotDispose:
                default:
                    Assert.Equal(FrameDisposalMode.DoNotDispose, gifF.DisposalMode);
                    break;
            }
        }
    }

    [Theory]
    [WithFile(TestImages.Heif.AnimatedLeo, PixelTypes.Rgba32)]
    public void Encode_AnimatedFormatTransform_FromHeif<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (TestEnvironment.RunsOnCI && !TestEnvironment.IsWindows)
        {
            return;
        }

        using Image<TPixel> image = provider.GetImage(HeifDecoder.Instance);

        using MemoryStream memStream = new();
        image.Save(memStream, new GifEncoder());
        memStream.Position = 0;

        using Image<TPixel> output = Image.Load<TPixel>(memStream);
        File.WriteAllBytes(provider.Utility.GetTestOutputFileName("gif"), memStream.ToArray());

        // The decoded AV1 frames hold more colors than a gif palette, so the quantizer changes some of them.
        Assert.Equal(image.Frames.Count, output.Frames.Count);
        ImageComparer.TolerantPercentage(0.92f).VerifySimilarity(output, image);

        HeifMetadata heif = image.Metadata.GetHeifMetadata();
        GifMetadata gif = output.Metadata.GetGifMetadata();

        Assert.Equal(heif.RepeatCount, gif.RepeatCount);

        for (int i = 0; i < image.Frames.Count; i++)
        {
            HeifFrameMetadata heifF = image.Frames[i].Metadata.GetHeifMetadata();
            GifFrameMetadata gifF = output.Frames[i].Metadata.GetGifMetadata();

            // GIF stores the frame delay in whole centiseconds.
            Assert.Equal((int)Math.Round(heifF.FrameDelay.ToDouble() * 100), gifF.FrameDelay);

            // HEIF frames are complete images, so they are not disposed.
            Assert.Equal(FrameDisposalMode.DoNotDispose, gifF.DisposalMode);
        }
    }

    public static string[] Animated => TestImages.Gif.Animated;

    [Theory] // (Skip = "Enable for visual animated testing")]
    [WithFileCollection(nameof(Animated), PixelTypes.Rgba32)]
    public void Encode_Animated_VisualTest<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();

        provider.Utility.SaveTestOutputFile(image, "webp", new WebpEncoder() { FileFormat = WebpFileFormatType.Lossless }, "animated");
        provider.Utility.SaveTestOutputFile(image, "webp", new WebpEncoder() { FileFormat = WebpFileFormatType.Lossy }, "animated-lossy");
        provider.Utility.SaveTestOutputFile(image, "png", new PngEncoder(), "animated");
        provider.Utility.SaveTestOutputFile(image, "gif", new GifEncoder(), "animated");
    }

    [Fact]
    public void Encode_WithTransparentColorBehaviorClear_Works()
    {
        // arrange
        using Image<Rgba32> image = new(50, 50);
        GifEncoder encoder = new()
        {
            TransparentColorMode = TransparentColorMode.Clear,
        };
        Rgba32 rgba32 = Color.Blue.ToPixel<Rgba32>();
        image.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < image.Height; y++)
            {
                Span<Rgba32> rowSpan = accessor.GetRowSpan(y);

                // Half of the test image should be transparent.
                if (y > 25)
                {
                    rgba32.A = 0;
                }

                for (int x = 0; x < image.Width; x++)
                {
                    rowSpan[x] = Rgba32.FromRgba32(rgba32);
                }
            }
        });

        // act
        using MemoryStream memStream = new();
        image.Save(memStream, encoder);

        // assert
        memStream.Position = 0;
        using Image<Rgba32> actual = Image.Load<Rgba32>(memStream);
        Rgba32 expectedColor = Color.Blue.ToPixel<Rgba32>();

        actual.ProcessPixelRows(accessor =>
        {
            Rgba32 transparent = Color.Transparent.ToPixel<Rgba32>();
            for (int y = 0; y < accessor.Height; y++)
            {
                Span<Rgba32> rowSpan = accessor.GetRowSpan(y);

                if (y > 25)
                {
                    expectedColor = transparent;
                }

                for (int x = 0; x < accessor.Width; x++)
                {
                    Assert.Equal(expectedColor, rowSpan[x]);
                }
            }
        });
    }

    [Theory]
    [WithFile(TestImages.Gif.Issues.Issue2866, PixelTypes.Rgba32)]
    public void GifEncoder_CanDecode_AndEncode_Issue2866<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();

        // Save the image for visual inspection.
        provider.Utility.SaveTestOutputFile(image, "gif", new GifEncoder(), "animated");

        // Now compare the debug output with the reference output.
        // We do this because the gif encoding is lossy and encoding will lead to differences in the 10s of percent.
        // From the unencoded image, we can see that the image is visually the same.
        static bool Predicate(int i, int _) => i % 8 == 0; // Image has many frames, only compare a selection of them.
        image.CompareDebugOutputToReferenceOutputMultiFrame(provider, ImageComparer.Exact, extension: "gif", predicate: Predicate);
    }

    [Theory]
    [WithFile(TestImages.Gif.Issues.Issue3142, PixelTypes.Rgba32)]
    public void GifEncoder_CanDecode_AndEncode_Issue3142<TPixel>(TestImageProvider<TPixel> provider)
    where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();

        // Save the image for visual inspection.
        provider.Utility.SaveTestOutputFile(image, "gif", new GifEncoder() { Quantizer = KnownQuantizers.Wu }, "animated");

        // Now compare the debug output with the reference output.
        // We do this because the gif encoding is lossy and encoding will lead to differences in the 10s of percent.
        // From the unencoded image, we can see that the image is visually the same.
        static bool Predicate(int i, int _) => i % 8 == 0; // Image has many frames, only compare a selection of them.
        image.CompareDebugOutputToReferenceOutputMultiFrame(provider, ImageComparer.Exact, extension: "gif", predicate: Predicate);
    }

    /// <summary>
    /// A palette from the metadata keeps the exact color of each pixel, also for two colors in one coarse cache bucket.
    /// </summary>
    /// <param name="colorTableMode">The color table mode.</param>
    [Theory]
    [InlineData(FrameColorTableMode.Global)]
    [InlineData(FrameColorTableMode.Local)]
    public void Encode_PaletteFromMetadata_KeepsExactColors(FrameColorTableMode colorTableMode)
    {
        using Image<Rgba32> image = NearColorPalette.CreateImage();
        GifMetadata metadata = image.Metadata.GetGifMetadata();
        GifFrameMetadata frameMetadata = image.Frames.RootFrame.Metadata.GetGifMetadata();
        metadata.ColorTableMode = colorTableMode;
        frameMetadata.ColorTableMode = colorTableMode;

        if (colorTableMode == FrameColorTableMode.Global)
        {
            metadata.GlobalColorTable = NearColorPalette.Palette;
        }
        else
        {
            frameMetadata.LocalColorTable = NearColorPalette.Palette;
        }

        using MemoryStream stream = new();
        image.Save(stream, new GifEncoder());
        stream.Position = 0;
        using Image<Rgba32> output = Image.Load<Rgba32>(stream);

        ImageComparer.Exact.VerifySimilarity(image, output);
    }

    /// <summary>
    /// The delay field of the graphic control extension has 16 bits, in units of 1/100 second. A delay outside the field is written as
    /// the nearest delay that the field holds. A longer delay is 65535, and a negative delay is 0.
    /// </summary>
    [Fact]
    public void Encode_FrameDelayOutsideField_IsSaturated()
    {
        using Image<Rgba32> image = new(8, 8);
        image.Frames.AddFrame(image.Frames.RootFrame);
        image.Frames.RootFrame.Metadata.GetGifMetadata().FrameDelay = 70000;
        image.Frames[1].Metadata.GetGifMetadata().FrameDelay = -5;

        using MemoryStream stream = new();
        image.Save(stream, new GifEncoder());
        stream.Position = 0;
        using Image<Rgba32> decoded = Image.Load<Rgba32>(stream);

        Assert.Equal(ushort.MaxValue, decoded.Frames.RootFrame.Metadata.GetGifMetadata().FrameDelay);
        Assert.Equal(0, decoded.Frames[1].Metadata.GetGifMetadata().FrameDelay);
    }
}
