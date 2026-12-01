// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers.Binary;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Heif;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Quantization;
using SixLabors.ImageSharp.Tests.TestUtilities;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;
using SixLabors.ImageSharp.Tests.TestUtilities.ReferenceCodecs;
using static SixLabors.ImageSharp.Tests.TestImages.Webp;

namespace SixLabors.ImageSharp.Tests.Formats.Webp;

[Trait("Format", "Webp")]
public partial class WebpEncoderTests
{
    private static string TestImageLossyFullPath => Path.Combine(TestEnvironment.InputImagesDirectoryFullPath, Lossy.NoFilter06);

    /// <summary>
    /// Selected EXIF parts are respected whether the lazy profile is installed before or after synchronization.
    /// </summary>
    /// <param name="reentrant">Whether the stream installs the profile after metadata synchronization.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Encode_LazyExifProfile_AppliesSelectedParts(bool reentrant)
    {
        ExifProfile source = new();
        source.SetValue(ExifTag.Make, "POC");
        source.SetValue(ExifTag.GPSLatitudeRef, "N");
        ExifProfile filteredLazy = new(source.ToByteArray())
        {
            Parts = ExifParts.IfdTags | ExifParts.ExifTags
        };

        using Image<Rgba32> image = new(1, 1);
        using MemoryStream output = reentrant
            ? new SwapOnCanSeekStream(() => image.Metadata.ExifProfile = filteredLazy)
            : new MemoryStream();

        if (!reentrant)
        {
            image.Metadata.ExifProfile = filteredLazy;
        }

        image.SaveAsWebp(output);
        output.Position = 0;
        using Image decoded = Image.Load(output);

        Assert.NotNull(decoded.Metadata.ExifProfile);
        Assert.True(decoded.Metadata.ExifProfile.TryGetValue(ExifTag.Make, out IExifValue<string> make));
        Assert.Equal("POC", make.Value);
        Assert.False(decoded.Metadata.ExifProfile.TryGetValue(ExifTag.GPSLatitudeRef, out _));
    }

    /// <summary>
    /// Replaces metadata at the stream capability check, after encoder synchronization has completed.
    /// </summary>
    private sealed class SwapOnCanSeekStream : MemoryStream
    {
        private Action callback;

        /// <summary>
        /// Initializes a stream that invokes the callback on its first capability check.
        /// </summary>
        /// <param name="callback">The metadata replacement callback.</param>
        public SwapOnCanSeekStream(Action callback) => this.callback = callback;

        /// <inheritdoc/>
        public override bool CanSeek
        {
            get
            {
                Action action = this.callback;
                this.callback = null;
                action?.Invoke();

                return base.CanSeek;
            }
        }
    }

    [Theory]
    [WithFile(Lossless.Animated, PixelTypes.Rgba32)]
    public void Encode_AnimatedLossless<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        WebpEncoder encoder = new()
        {
            FileFormat = WebpFileFormatType.Lossless,
            Quality = 100
        };

        // Always save as we need to compare the encoded output.
        provider.Utility.SaveTestOutputFile(image, "webp", encoder);

        // Compare encoded result
        image.VerifyEncoder(provider, "webp", string.Empty, encoder);
    }

    [Theory]
    [WithFile(Lossy.Animated, PixelTypes.Rgba32)]
    [WithFile(Lossy.AnimatedLandscape, PixelTypes.Rgba32)]
    public void Encode_AnimatedLossy<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        WebpEncoder encoder = new()
        {
            FileFormat = WebpFileFormatType.Lossy,
            Quality = 100
        };

        // Always save as we need to compare the encoded output.
        provider.Utility.SaveTestOutputFile(image, "webp", encoder);

        // Compare encoded result
        // The reference decoder seems to produce differences up to 0.1% but the input/output have been
        // checked to be correct.
        string path = provider.Utility.GetTestOutputFileName("webp", null, true);
        using Image<Rgba32> encoded = Image.Load<Rgba32>(path);
        encoded.CompareToReferenceOutput(ImageComparer.Tolerant(0.01f), provider, null, "webp");
    }

    [Theory]
    [WithFile(TestImages.Gif.Leo, PixelTypes.Rgba32)]
    public void Encode_AnimatedFormatTransform_FromGif<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (TestEnvironment.RunsOnCI && !TestEnvironment.IsWindows)
        {
            return;
        }

        using Image<TPixel> image = provider.GetImage(GifDecoder.Instance);
        using MemoryStream memStream = new();

        image.Save(memStream, new WebpEncoder());
        memStream.Position = 0;

        using Image<TPixel> output = Image.Load<TPixel>(memStream);

        ImageComparer.Exact.VerifySimilarity(output, image);

        GifMetadata gif = image.Metadata.GetGifMetadata();
        WebpMetadata webp = output.Metadata.GetWebpMetadata();

        Assert.Equal(gif.RepeatCount, webp.RepeatCount);

        for (int i = 0; i < image.Frames.Count; i++)
        {
            GifFrameMetadata gifF = image.Frames[i].Metadata.GetGifMetadata();
            WebpFrameMetadata webpF = output.Frames[i].Metadata.GetWebpMetadata();

            Assert.Equal(gifF.FrameDelay, (int)(webpF.FrameDelay / 10));

            switch (gifF.DisposalMode)
            {
                case FrameDisposalMode.RestoreToBackground:
                    Assert.Equal(FrameDisposalMode.RestoreToBackground, webpF.DisposalMode);
                    break;
                case FrameDisposalMode.RestoreToPrevious:
                case FrameDisposalMode.Unspecified:
                case FrameDisposalMode.DoNotDispose:
                default:
                    Assert.Equal(FrameDisposalMode.DoNotDispose, webpF.DisposalMode);
                    break;
            }
        }
    }

    [Theory]

    // [WithFile(AlphaBlend, PixelTypes.Rgba32)]
    // [WithFile(AlphaBlend2, PixelTypes.Rgba32)]
    [WithFile(AlphaBlend3, PixelTypes.Rgba32)]

    // [WithFile(AlphaBlend4, PixelTypes.Rgba32)]
    public void Encode_AlphaBlended<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        WebpEncoder encoder = new()
        {
            FileFormat = WebpFileFormatType.Lossless
        };

        QuantizerOptions options = new()
        {
            TransparencyThreshold = 128 / 255F
        };

        // First save as gif to gif using different quantizers with default options.
        // Alpha thresholding is 64/255F.
        GifEncoder gifEncoder = new()
        {
            Quantizer = new HexadecatreeQuantizer(options)
        };
        provider.Utility.SaveTestOutputFile(image, "gif", gifEncoder, "hexadecatree");

        gifEncoder = new GifEncoder
        {
            Quantizer = new WuQuantizer(options)
        };
        provider.Utility.SaveTestOutputFile(image, "gif", gifEncoder, "wu");

        // Now clone and quantize the image using the same quantizers  without alpha thresholding and save as webp.
        options = new QuantizerOptions
        {
            TransparencyThreshold = 0
        };

        using Image<TPixel> cloned1 = image.Clone();
        cloned1.Mutate(c => c.Quantize(new HexadecatreeQuantizer(options)));
        provider.Utility.SaveTestOutputFile(cloned1, "webp", encoder, "hexadecatree");

        using Image<TPixel> cloned2 = image.Clone();
        cloned2.Mutate(c => c.Quantize(new WuQuantizer(options)));
        provider.Utility.SaveTestOutputFile(cloned2, "webp", encoder, "wu");

        // Now blend the images with a blue background and save as webp.
        using Image<Rgba32> background1 = new(image.Width, image.Height, Color.White.ToPixel<Rgba32>());
        background1.Mutate(c => c.DrawImage(cloned1, 1));
        provider.Utility.SaveTestOutputFile(background1, "webp", encoder, "hexadecatree-blended");

        using Image<Rgba32> background2 = new(image.Width, image.Height, Color.White.ToPixel<Rgba32>());
        background2.Mutate(c => c.DrawImage(cloned2, 1));
        provider.Utility.SaveTestOutputFile(background2, "webp", encoder, "wu-blended");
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
        image.Save(memStream, new WebpEncoder());
        memStream.Position = 0;

        provider.Utility.SaveTestOutputFile(image, "gif", new GifEncoder());
        provider.Utility.SaveTestOutputFile(image, "png", new PngEncoder());
        provider.Utility.SaveTestOutputFile(image, "webp", new WebpEncoder());

        using Image<TPixel> output = Image.Load<TPixel>(memStream);
        ImageComparer.Exact.VerifySimilarity(output, image);
        PngMetadata png = image.Metadata.GetPngMetadata();
        WebpMetadata webp = output.Metadata.GetWebpMetadata();

        Assert.Equal(png.RepeatCount, webp.RepeatCount);

        for (int i = 0; i < image.Frames.Count; i++)
        {
            PngFrameMetadata pngF = image.Frames[i].Metadata.GetPngMetadata();
            WebpFrameMetadata webpF = output.Frames[i].Metadata.GetWebpMetadata();

            Assert.Equal((uint)(pngF.FrameDelay.ToDouble() * 1000), webpF.FrameDelay);

            switch (pngF.BlendMode)
            {
                case FrameBlendMode.Source:
                    Assert.Equal(FrameBlendMode.Source, webpF.BlendMode);
                    break;
                case FrameBlendMode.Over:
                default:
                    Assert.Equal(FrameBlendMode.Over, webpF.BlendMode);
                    break;
            }

            switch (pngF.DisposalMode)
            {
                case FrameDisposalMode.RestoreToBackground:
                    Assert.Equal(FrameDisposalMode.RestoreToBackground, webpF.DisposalMode);
                    break;
                case FrameDisposalMode.DoNotDispose:
                default:
                    Assert.Equal(FrameDisposalMode.DoNotDispose, webpF.DisposalMode);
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
        image.Save(memStream, new WebpEncoder());
        memStream.Position = 0;

        using Image<TPixel> output = Image.Load<TPixel>(memStream);
        File.WriteAllBytes(provider.Utility.GetTestOutputFileName("webp"), memStream.ToArray());
        Assert.Equal(image.Frames.Count, output.Frames.Count);
        ImageComparer.Exact.VerifySimilarity(output, image);

        HeifMetadata heif = image.Metadata.GetHeifMetadata();
        WebpMetadata webp = output.Metadata.GetWebpMetadata();

        Assert.Equal(heif.RepeatCount, webp.RepeatCount);

        for (int i = 0; i < image.Frames.Count; i++)
        {
            HeifFrameMetadata heifF = image.Frames[i].Metadata.GetHeifMetadata();
            WebpFrameMetadata webpF = output.Frames[i].Metadata.GetWebpMetadata();

            Assert.Equal((uint)(heifF.FrameDelay.ToDouble() * 1000), webpF.FrameDelay);

            // HEIF frames are complete images, so they replace the canvas and are not disposed.
            Assert.Equal(FrameBlendMode.Source, webpF.BlendMode);
            Assert.Equal(FrameDisposalMode.DoNotDispose, webpF.DisposalMode);
        }
    }

    [Theory]
    [WithFile(TestImages.Jpeg.Baseline.Jpeg410, PixelTypes.Rgba32, WebpFileFormatType.Lossy)] // Input is lossy jpeg.
    [WithFile(Flag, PixelTypes.Rgba32, WebpFileFormatType.Lossless)] // Input is lossless png.
    [WithFile(Lossless.NoTransform1, PixelTypes.Rgba32, WebpFileFormatType.Lossless)]
    [WithFile(Lossy.BikeWithExif, PixelTypes.Rgba32, WebpFileFormatType.Lossy)]
    public void Encode_PreserveEncodingType<TPixel>(TestImageProvider<TPixel> provider, WebpFileFormatType expectedFormat)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        WebpEncoder options = new();
        using Image<TPixel> input = provider.GetImage();
        using MemoryStream memoryStream = new();
        input.Save(memoryStream, options);

        memoryStream.Position = 0;
        using Image<Rgba32> output = Image.Load<Rgba32>(memoryStream);

        ImageMetadata meta = output.Metadata;
        WebpMetadata webpMetaData = meta.GetWebpMetadata();
        Assert.Equal(expectedFormat, webpMetaData.FileFormat);
    }

    [Theory]
    [WithFile(Flag, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.PalettedTwoColor, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Paletted256Colors, PixelTypes.Rgba32)]
    public void Encode_Lossless_WithPalette_Works<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        WebpEncoder encoder = new()
        {
            FileFormat = WebpFileFormatType.Lossless,
            Quality = 100,
            Method = WebpEncodingMethod.BestQuality
        };

        using Image<TPixel> image = provider.GetImage();
        image.VerifyEncoder(provider, "webp", string.Empty, encoder);
    }

    [Theory]
    [WithFile(TestImages.Bmp.Car, PixelTypes.Rgba32, WebpFileFormatType.Lossless, WebpEncodingMethod.Default, 75, false)]
    [WithFile(TestImages.Bmp.Car, PixelTypes.Rgba32, WebpFileFormatType.Lossless, WebpEncodingMethod.BestQuality, 100, false)]
    [WithFile(TestImages.Bmp.Car, PixelTypes.Rgba32, WebpFileFormatType.Lossless, WebpEncodingMethod.Default, 75, true)]
    [WithFile(TestImages.Webp.Flag, PixelTypes.Rgba32, WebpFileFormatType.Lossless, WebpEncodingMethod.BestQuality, 100, false)]
    [WithFile(Lossless.ThreeTransforms1, PixelTypes.Rgba32, WebpFileFormatType.Lossless, WebpEncodingMethod.Default, 75, false)]
    [WithFile(Lossless.TwoTransforms4, PixelTypes.Rgba32, WebpFileFormatType.Lossless, WebpEncodingMethod.BestQuality, 100, false)]
    [WithFile(Lossy.Alpha1, PixelTypes.Rgba32, WebpFileFormatType.Lossy, WebpEncodingMethod.Default, 75, false)]
    [WithFile(TestImages.Bmp.Car, PixelTypes.Rgba32, WebpFileFormatType.Lossy, WebpEncodingMethod.BestQuality, 75, false)]
    public void Encode_WorksWithDiscontiguousBuffers<TPixel>(
        TestImageProvider<TPixel> provider,
        WebpFileFormatType fileFormat,
        WebpEncodingMethod method,
        int quality,
        bool nearLossless)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // The encoder reads its pixel planes by flat position. The output must not depend on where the allocator splits a plane into
        // buffers, so an encode with small buffers must give the same bytes as an encode with one buffer for each plane.
        WebpEncoder encoder = new()
        {
            FileFormat = fileFormat,
            Method = method,
            Quality = quality,
            NearLossless = nearLossless,
            NearLosslessQuality = nearLossless ? 60 : 100
        };

        using MemoryStream contiguous = new();
        using (Image<TPixel> image = provider.GetImage())
        {
            image.SaveAsWebp(contiguous, encoder);
        }

        // 100 x 100 bytes holds a few rows of these images in each buffer, so each plane has many buffer ends.
        provider.LimitAllocatorBufferCapacity().InBytesSqrt(100);
        using MemoryStream discontiguous = new();
        using Image<TPixel> source = provider.GetImage();
        source.SaveAsWebp(discontiguous, encoder);

        Assert.Equal(contiguous.ToArray(), discontiguous.ToArray());

        // A lossless encode without the near-lossless step must decode to the source pixels.
        if (fileFormat == WebpFileFormatType.Lossless && !nearLossless)
        {
            discontiguous.Position = 0;
            using Image<TPixel> decoded = Image.Load<TPixel>(discontiguous);
            ImageComparer.Exact.VerifySimilarity(source, decoded);
        }
    }

    [Theory]
    [WithFile(TestImages.Bmp.Car, PixelTypes.Rgba32, 100)]
    [WithFile(TestImages.Bmp.Car, PixelTypes.Rgba32, 80)]
    [WithFile(TestImages.Bmp.Car, PixelTypes.Rgba32, 20)]
    public void Encode_Lossless_WithDifferentQuality_Works<TPixel>(TestImageProvider<TPixel> provider, int quality)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        WebpEncoder encoder = new()
        {
            FileFormat = WebpFileFormatType.Lossless,
            Quality = quality
        };

        using Image<TPixel> image = provider.GetImage();
        string testOutputDetails = $"lossless_q{quality}";
        image.VerifyEncoder(provider, "webp", testOutputDetails, encoder);
    }

    [Theory]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 0, 75)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 1, 75)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 2, 75)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 3, 75)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 4, 75)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 5, 75)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 6, 75)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 0, 100)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 1, 100)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 2, 100)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 3, 100)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 4, 100)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 5, 100)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 6, 100)]
    public void Encode_Lossless_WithDifferentMethodAndQuality_Works<TPixel>(TestImageProvider<TPixel> provider, WebpEncodingMethod method, int quality)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        WebpEncoder encoder = new()
        {
            FileFormat = WebpFileFormatType.Lossless,
            Method = method,
            Quality = quality
        };

        using Image<TPixel> image = provider.GetImage();
        string testOutputDetails = $"lossless_m{method}_q{quality}";
        image.VerifyEncoder(provider, "webp", testOutputDetails, encoder);
    }

    [Theory]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 15114)]
    public void Encode_Lossless_WithBestQuality_HasExpectedSize<TPixel>(TestImageProvider<TPixel> provider, int expectedBytes)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        WebpEncoder encoder = new()
        {
            FileFormat = WebpFileFormatType.Lossless,
            Method = WebpEncodingMethod.BestQuality
        };

        using Image<TPixel> image = provider.GetImage();
        using MemoryStream memoryStream = new();
        image.Save(memoryStream, encoder);

        Assert.Equal(memoryStream.Length, expectedBytes);
    }

    [Theory]
    [WithFile(RgbTestPattern100x100, PixelTypes.Rgba32, 85)]
    [WithFile(RgbTestPattern100x100, PixelTypes.Rgba32, 60)]
    [WithFile(RgbTestPattern80x80, PixelTypes.Rgba32, 40)]
    [WithFile(RgbTestPattern80x80, PixelTypes.Rgba32, 20)]
    [WithFile(RgbTestPattern80x80, PixelTypes.Rgba32, 10)]
    [WithFile(RgbTestPattern63x63, PixelTypes.Rgba32, 40)]
    public void Encode_Lossless_WithNearLosslessFlag_Works<TPixel>(TestImageProvider<TPixel> provider, int nearLosslessQuality)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        WebpEncoder encoder = new()
        {
            FileFormat = WebpFileFormatType.Lossless,
            NearLossless = true,
            NearLosslessQuality = nearLosslessQuality
        };

        using Image<TPixel> image = provider.GetImage();
        string testOutputDetails = $"nearlossless_q{nearLosslessQuality}";
        image.VerifyEncoder(provider, "webp", testOutputDetails, encoder, customComparer: GetComparer(nearLosslessQuality));
    }

    [Theory]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 0)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 1)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 2)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 3)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 4)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 5)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 6)]
    [WithFile(Lossy.Alpha1, PixelTypes.Rgba32, 4)]
    public void Encode_Lossless_WithPreserveTransparentColor_Works<TPixel>(TestImageProvider<TPixel> provider, WebpEncodingMethod method)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        WebpEncoder encoder = new()
        {
            FileFormat = WebpFileFormatType.Lossless,
            Method = method,
            TransparentColorMode = TransparentColorMode.Preserve
        };

        using Image<TPixel> image = provider.GetImage();
        string testOutputDetails = $"lossless_m{method}";
        image.VerifyEncoder(provider, "webp", testOutputDetails, encoder);
    }

    [Fact]
    public void Encode_Lossless_OneByOnePixel_Works()
    {
        // Just make sure, encoding 1 pixel by 1 pixel does not throw an exception.
        using Image<Rgba32> image = new(1, 1);
        WebpEncoder encoder = new() { FileFormat = WebpFileFormatType.Lossless };
        using (MemoryStream memStream = new())
        {
            image.SaveAsWebp(memStream, encoder);
        }
    }

    [Theory]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 100)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 75)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 20)]
    public void Encode_Lossy_WithDifferentQuality_Works<TPixel>(TestImageProvider<TPixel> provider, int quality)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        WebpEncoder encoder = new()
        {
            FileFormat = WebpFileFormatType.Lossy,
            Quality = quality
        };

        using Image<TPixel> image = provider.GetImage();
        string testOutputDetails = $"lossy_q{quality}";
        image.VerifyEncoder(provider, "webp", testOutputDetails, encoder, customComparer: GetComparer(quality));
    }

    [Theory]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 100)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 80)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 50)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 30)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 10)]
    public void Encode_Lossy_WithDifferentFilterStrength_Works<TPixel>(TestImageProvider<TPixel> provider, int filterStrength)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        WebpEncoder encoder = new()
        {
            FileFormat = WebpFileFormatType.Lossy,
            FilterStrength = filterStrength
        };

        using Image<TPixel> image = provider.GetImage();
        string testOutputDetails = $"lossy_f{filterStrength}";
        image.VerifyEncoder(provider, "webp", testOutputDetails, encoder, customComparer: GetComparer(75));
    }

    [Theory]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 100)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 80)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 50)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 30)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 10)]
    public void Encode_Lossy_WithDifferentSpatialNoiseShapingStrength_Works<TPixel>(TestImageProvider<TPixel> provider, int snsStrength)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        WebpEncoder encoder = new()
        {
            FileFormat = WebpFileFormatType.Lossy,
            SpatialNoiseShaping = snsStrength
        };

        using Image<TPixel> image = provider.GetImage();
        string testOutputDetails = $"lossy_sns{snsStrength}";
        image.VerifyEncoder(provider, "webp", testOutputDetails, encoder, customComparer: GetComparer(75));
    }

    [Theory]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 0, 75)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 1, 75)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 2, 75)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 3, 75)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 4, 75)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 5, 75)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 6, 75)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 0, 100)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 1, 100)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 2, 100)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 3, 100)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 4, 100)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 5, 100)]
    [WithFile(Lossy.NoFilter06, PixelTypes.Rgba32, 6, 100)]
    public void Encode_Lossy_WithDifferentMethodsAndQuality_Works<TPixel>(TestImageProvider<TPixel> provider, WebpEncodingMethod method, int quality)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        WebpEncoder encoder = new()
        {
            FileFormat = WebpFileFormatType.Lossy,
            Method = method,
            Quality = quality
        };

        using Image<TPixel> image = provider.GetImage();
        string testOutputDetails = $"lossy_m{method}_q{quality}";
        image.VerifyEncoder(provider, "webp", testOutputDetails, encoder, customComparer: GetComparer(quality));
    }

    [Theory]
    [WithFile(TestImages.Png.Transparency, PixelTypes.Rgba32)]
    public void Encode_Lossy_WithAlpha_Works<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // All quantizer paths apply the same luma AC sharpening. This stored fixture therefore uses
        // one size bound for the scalar, SSE4.1 and AVX2 paths.
        const int expectedFileSize = 64060;

        WebpEncoder encoder = new()
        {
            FileFormat = WebpFileFormatType.Lossy,
            UseAlphaCompression = false
        };

        using Image<TPixel> image = provider.GetImage();
        string encodedFile = image.VerifyEncoder(
            provider,
            "webp",
            "with_alpha",
            encoder,
            ImageComparer.Tolerant(0.04f),
            referenceDecoder: MagickReferenceDecoder.WebP);

        int encodedBytes = File.ReadAllBytes(encodedFile).Length;
        Assert.True(encodedBytes <= expectedFileSize, $"encoded bytes are {encodedBytes} and should be smaller then expected file size of {expectedFileSize}");
    }

    [Theory]
    [WithFile(TestImages.Png.Transparency, PixelTypes.Rgba32)]
    public void Encode_Lossy_WithAlphaUsingCompression_Works<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // All quantizer paths apply the same luma AC sharpening. This stored fixture therefore uses
        // one size bound for the scalar, SSE4.1 and AVX2 paths.
        const int expectedFileSize = 16240;

        WebpEncoder encoder = new()
        {
            FileFormat = WebpFileFormatType.Lossy,
            UseAlphaCompression = true
        };

        using Image<TPixel> image = provider.GetImage();
        string encodedFile = image.VerifyEncoder(
            provider,
            "webp",
            "with_alpha_compressed",
            encoder,
            ImageComparer.Tolerant(0.04f),
            referenceDecoder: MagickReferenceDecoder.WebP);

        int encodedBytes = File.ReadAllBytes(encodedFile).Length;
        Assert.True(encodedBytes <= expectedFileSize, $"encoded bytes are {encodedBytes} and should be smaller then expected file size of {expectedFileSize}");
    }

    /// <summary>
    /// The lossy encoder selects the alpha filter with the fast filter selection of libwebp. A plane with 16 alpha values or fewer uses no filter.
    /// At efforts 0 to 3, a plane with 17 to 192 values makes one trial with the estimated filter. Thus the ALPH header records that filter.
    /// The alpha data is lossless, so the decoded alpha is equal to the source alpha.
    /// </summary>
    /// <remarks>
    /// The alpha value at (x, y) is ((columnStep * x) &amp; columnMask) + ((rowStep * y) &amp; rowMask). The estimate samples every second value of
    /// every second row. A sample puts |value - prediction| / 16 in a bin, and the filter with the lowest sum of used bin indices wins. A tie keeps
    /// the first filter in the order None, Horizontal, Vertical, Gradient. The sums of the column term and the row term stay in 0..255, so the
    /// gradient prediction of each case is exact.
    /// <list type="bullet">
    /// <item>(80 * x) &amp; 240 has 16 values, so the filter is None.</item>
    /// <item>7 * x + ((48 * y) &amp; 48) has 80 values. The horizontal and the gradient differences are in bin 0. The vertical differences are 16 and
    /// the running mean differences reach 24, so these filters use bin 1. Horizontal wins the tie with Gradient.</item>
    /// <item>(40 * x) &amp; 248 has 32 values and equal rows. The vertical and the gradient differences are 0. Vertical wins the tie.</item>
    /// <item>((40 * x) &amp; 120) + ((24 * y) &amp; 120) has 31 values. Only the gradient differences are 0, so the filter is Gradient.</item>
    /// </list>
    /// </remarks>
    /// <param name="width">The image width.</param>
    /// <param name="columnStep">The step of the column term.</param>
    /// <param name="columnMask">The mask of the column term.</param>
    /// <param name="rowStep">The step of the row term.</param>
    /// <param name="rowMask">The mask of the row term.</param>
    /// <param name="expectedFilter">The expected filter in bits 2 and 3 of the ALPH header: 0 None, 1 Horizontal, 2 Vertical, 3 Gradient.</param>
    [Theory]
    [InlineData(64, 80, 240, 0, 0, 0)]
    [InlineData(20, 7, 255, 48, 48, 1)]
    [InlineData(64, 40, 248, 0, 0, 2)]
    [InlineData(64, 40, 120, 24, 120, 3)]
    public void Encode_Lossy_AlphaFilter_FollowsFastFilterSelection(int width, int columnStep, int columnMask, int rowStep, int rowMask, int expectedFilter)
    {
        const int height = 64;
        using Image<A8> expected = new(width, height);
        expected.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < accessor.Height; y++)
            {
                Span<A8> row = accessor.GetRowSpan(y);
                for (int x = 0; x < row.Length; x++)
                {
                    row[x] = new A8((byte)(((columnStep * x) & columnMask) + ((rowStep * y) & rowMask)));
                }
            }
        });

        // Effort 3 tries no filter as a second trial only for a plane with more than 192 values.
        WebpEncoder encoder = new()
        {
            FileFormat = WebpFileFormatType.Lossy,
            Method = WebpEncodingMethod.Level3
        };

        using Image<Rgba32> image = expected.CloneAs<Rgba32>();
        using MemoryStream stream = new();
        image.Save(stream, encoder);
        byte[] data = stream.ToArray();

        // RIFF chunks start after the 12-byte file header. Each chunk has a 4-byte type, a 4-byte size, and a payload with padding to an even length.
        // The first payload byte of ALPH is the alpha header.
        int offset = 12;
        while (!data.AsSpan(offset, 4).SequenceEqual("ALPH"u8))
        {
            int size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 4));
            offset += 8 + size + (size & 1);
        }

        Assert.Equal(expectedFilter, (data[offset + 8] >> 2) & 0x03);

        using Image<A8> actual = Image.Load<A8>(data);
        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    [Theory]
    [WithFile(TestPatternOpaque, PixelTypes.Rgba32)]
    [WithFile(TestPatternOpaqueSmall, PixelTypes.Rgba32)]
    public void Encode_Lossless_WorksWithTestPattern<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();

        WebpEncoder encoder = new() { FileFormat = WebpFileFormatType.Lossless };
        image.VerifyEncoder(provider, "webp", string.Empty, encoder);
    }

    [Theory]
    [WithFile(TestPatternOpaque, PixelTypes.Rgba32)]
    [WithFile(TestPatternOpaqueSmall, PixelTypes.Rgba32)]
    public void Encode_Lossy_WorksWithTestPattern<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();

        WebpEncoder encoder = new() { FileFormat = WebpFileFormatType.Lossy };
        image.VerifyEncoder(provider, "webp", string.Empty, encoder, ImageComparer.Tolerant(0.04f));
    }

    // https://github.com/SixLabors/ImageSharp/issues/2763
    [Theory]
    [WithFile(Lossy.Issue2763, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Issue2763<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        WebpEncoder encoder = new()
        {
            Quality = 84,
            FileFormat = WebpFileFormatType.Lossless
        };

        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
        image.DebugSave(provider);
        image.VerifyEncoder(provider, "webp", string.Empty, encoder);
    }

    // https://github.com/SixLabors/ImageSharp/issues/2801
    [Theory]
    [WithFile(Lossy.Issue2801, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Issue2801<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        WebpEncoder encoder = new()
        {
            Quality = 100
        };

        // The default transparent color mode is Clear, so the encoded image has zero RGB in each pixel with zero alpha.
        // The reference is the source with the same pixels cleared.
        using Image<TPixel> image = provider.GetImage();
        using Image<TPixel> expected = image.Clone();
        EncodingUtilities.ReplaceTransparentPixels(expected.Frames.RootFrame);

        using MemoryStream stream = new();
        image.Save(stream, encoder);
        stream.Position = 0;
        using Image<TPixel> actual = Image.Load<TPixel>(stream);

        ImageComparer.TolerantPercentage(0.0994F).VerifySimilarity(expected, actual);
    }

    [Theory]
    [WithFile(Lossy.Issue2801, PixelTypes.Rgba32)]
    public void Encode_Lossy_WithClearTransparentColor_EncodesClearedPixels<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> source = provider.GetImage();
        using Image<TPixel> unchanged = source.Clone();

        // Clear a copy through the existing pixel API. Encoding it with Preserve defines the expected Clear output.
        using Image<TPixel> expected = source.Clone();
        EncodingUtilities.ReplaceTransparentPixels(expected.Frames.RootFrame);

        using MemoryStream reference = new();
        expected.Save(reference, new WebpEncoder { FileFormat = WebpFileFormatType.Lossy, TransparentColorMode = TransparentColorMode.Preserve });
        reference.Position = 0;
        using Image<Rgba32> expectedPixels = Image.Load<Rgba32>(reference);

        using MemoryStream encoded = new();
        source.Save(encoded, new WebpEncoder { FileFormat = WebpFileFormatType.Lossy, TransparentColorMode = TransparentColorMode.Clear });
        encoded.Position = 0;
        using Image<Rgba32> actual = Image.Load<Rgba32>(encoded);

        ImageComparer.Exact.VerifySimilarity(expectedPixels, actual);

        // The encoder clears a staged copy of each row. The source pixels do not change.
        ImageComparer.Exact.VerifySimilarity(unchanged, source);
    }

    public static void RunEncodeLossy_WithPeakImage()
    {
        TestImageProvider<Rgba32> provider = TestImageProvider<Rgba32>.File(TestImageLossyFullPath);
        using Image<Rgba32> image = provider.GetImage();

        WebpEncoder encoder = new() { FileFormat = WebpFileFormatType.Lossy };
        image.VerifyEncoder(provider, "webp", string.Empty, encoder, ImageComparer.Tolerant(0.04f));
    }

    [Fact]
    public void RunEncodeLossy_WithPeakImage_WithHardwareIntrinsics_Works()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunEncodeLossy_WithPeakImage, HwIntrinsics.AllowAll);

    [Fact]
    public void RunEncodeLossy_WithPeakImage_WithoutHardwareIntrinsics_Works()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunEncodeLossy_WithPeakImage, HwIntrinsics.DisableHWIntrinsic);

    [Theory]
    [WithFile(TestPatternOpaque, PixelTypes.Rgba32)]
    public void CanSave_NonSeekableStream<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        WebpEncoder encoder = new();

        using MemoryStream seekable = new();
        image.Save(seekable, encoder);

        using MemoryStream memoryStream = new();
        using NonSeekableStream nonSeekable = new(memoryStream);

        image.Save(nonSeekable, encoder);

        Assert.True(seekable.ToArray().SequenceEqual(memoryStream.ToArray()));
    }

    [Theory]
    [WithFile(TestPatternOpaque, PixelTypes.Rgba32)]
    public async Task CanSave_NonSeekableStream_Async<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        WebpEncoder encoder = new();

        await using MemoryStream seekable = new();
        image.Save(seekable, encoder);

        await using MemoryStream memoryStream = new();
        await using NonSeekableStream nonSeekable = new(memoryStream);

        await image.SaveAsync(nonSeekable, encoder);

        Assert.True(seekable.ToArray().SequenceEqual(memoryStream.ToArray()));
    }

    private static ImageComparer GetComparer(int quality)
    {
        float tolerance = 0.01f; // ~1.0%

        if (quality < 30)
        {
            tolerance = 0.02f; // ~2.0%
        }

        return ImageComparer.Tolerant(tolerance);
    }
}
