// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Formats.Webp.Lossless;
using SixLabors.ImageSharp.Formats.Webp.Lossy;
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
public class WebpEncoderTests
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
        // The reference is the source with the same pixels cleared. The lossy error of this encode is 0.0996%.
        using Image<TPixel> image = provider.GetImage();
        using Image<TPixel> expected = image.Clone();
        EncodingUtilities.ReplaceTransparentPixels(expected.Frames.RootFrame);

        using MemoryStream stream = new();
        image.Save(stream, encoder);
        stream.Position = 0;
        using Image<TPixel> actual = Image.Load<TPixel>(stream);

        ImageComparer.TolerantPercentage(0.1F).VerifySimilarity(expected, actual);
    }

    public static void RunEncodeLossy_WithPeakImage()
    {
        TestImageProvider<Rgba32> provider = TestImageProvider<Rgba32>.File(TestImageLossyFullPath);
        using Image<Rgba32> image = provider.GetImage();

        WebpEncoder encoder = new() { FileFormat = WebpFileFormatType.Lossy };
        image.VerifyEncoder(provider, "webp", string.Empty, encoder, ImageComparer.Tolerant(0.04f));
    }

    [Fact]
    public void RunEncodeLossy_WithPeakImage_WithHardwareIntrinsics_Works() => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunEncodeLossy_WithPeakImage, HwIntrinsics.AllowAll);

    [Fact]
    public void RunEncodeLossy_WithPeakImage_WithoutHardwareIntrinsics_Works() => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunEncodeLossy_WithPeakImage, HwIntrinsics.DisableHWIntrinsic);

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

    /// <summary>
    /// The chroma quantizer delta depends on the average chroma susceptibility (uvAlpha) of all macroblocks. libwebp divides the sum by the
    /// number of macroblocks, Mbw * Mbh. Each macroblock of the test image is the same tile: magenta, with a gray right column and a gray
    /// bottom row. The analysis tries the chroma DC and TM predictions. Without neighbor samples, they use the constants 128 and 129. With
    /// neighbor samples, they use the gray edge of the previous macroblock, 128. The chroma of magenta is far from 128 and 129, so the DC
    /// coefficient of each block is in the last histogram bin in each case, and the AC coefficients do not depend on a flat prediction.
    /// Thus, each macroblock of one macroblock row or one macroblock column has the same susceptibility, and the delta is the delta of the
    /// 16x16 tile. A spatial noise shaping strength of 20 scales the delta down, so the delta of this tile is not clamped.
    /// </summary>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    [Theory]
    [InlineData(64, 16)]
    [InlineData(16, 64)]
    public void Encode_Lossy_NonSquareImage_ChromaQuantizerUsesAllMacroblocks(int width, int height)
    {
        static int GetDqUvAc(int width, int height)
        {
            // Gray has the chroma values 128. Magenta has chroma values near 200.
            using Image<Rgba32> image = new(width, height);
            image.ProcessPixelRows(accessor =>
            {
                for (int y = 0; y < accessor.Height; y++)
                {
                    Span<Rgba32> row = accessor.GetRowSpan(y);
                    for (int x = 0; x < row.Length; x++)
                    {
                        row[x] = (x & 15) >= 14 || (y & 15) >= 14 ? new Rgba32(128, 128, 128) : new Rgba32(255, 0, 255);
                    }
                }
            });

            using Vp8Encoder encoder = new(
                Configuration.Default.MemoryAllocator,
                Configuration.Default,
                width,
                height,
                75,
                false,
                WebpEncodingMethod.Default,
                1,
                60,
                20,
                false,
                TransparentColorMode.Preserve);

            using MemoryStream stream = new();
            encoder.EncodeStatic(stream, image);
            return encoder.DqUvAc;
        }

        Assert.Equal(GetDqUvAc(16, 16), GetDqUvAc(width, height));
    }

    /// <summary>
    /// With the best method and quality 100, the lossless encoder tries each transform config and keeps the smallest result. The first config
    /// uses no transform. Each pixel of the gradient has a different color, but a predictor gives the same residual for most pixels. Thus, the
    /// config without transforms cannot be the smallest, and the bitstream starts with a transform.
    /// </summary>
    [Fact]
    public void Encode_Lossless_WithBestQuality_KeepsSmallestConfig()
    {
        using Image<Rgba32> image = new(128, 128);
        image.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < accessor.Height; y++)
            {
                Span<Rgba32> row = accessor.GetRowSpan(y);
                for (int x = 0; x < row.Length; x++)
                {
                    row[x] = new Rgba32((byte)x, (byte)y, (byte)(x + y), 255);
                }
            }
        });

        using MemoryStream stream = new();
        image.Save(stream, new WebpEncoder { FileFormat = WebpFileFormatType.Lossless, Method = WebpEncodingMethod.BestQuality, Quality = 100 });
        byte[] data = stream.ToArray();

        // The file has no VP8X chunk, so the VP8L chunk starts at offset 12, and its payload at offset 20. The payload has the 1-byte signature,
        // 4 bytes of size, alpha and version, and then the transform present bit. See the WebP Lossless Bitstream Specification, section 4.
        Assert.True("VP8L"u8.SequenceEqual(data.AsSpan(12, 4)));
        Assert.Equal(1, data[25] & 1);

        stream.Position = 0;
        using Image<Rgba32> decoded = Image.Load<Rgba32>(stream);
        ImageComparer.Exact.VerifySimilarity(image, decoded);
    }

    /// <summary>
    /// Near-lossless preprocessing changes the pixels that the encoder reads, as libwebp does. Random pixels have no spatial correlation, so
    /// the encoder uses no predictor transform, and the preprocessing is the only near-lossless step. Thus, the decoded pixels are the
    /// preprocessed pixels.
    /// </summary>
    [Fact]
    public void Encode_Lossless_WithNearLossless_AppliesPreprocessing()
    {
        // The preprocessing ignores images that are smaller than 64 pixels in both dimensions.
        const int size = 64;
        const int nearLosslessQuality = 0;
        Random random = new(42);
        uint[] source = new uint[size * size];
        for (int i = 0; i < source.Length; i++)
        {
            source[i] = 0xFF000000u | (uint)random.Next(0x1000000);
        }

        uint[] expected = new uint[size * size];
        NearLosslessEnc.ApplyNearLossless(size, size, nearLosslessQuality, source, expected, size);
        Assert.NotEqual(source, expected);

        // The packed values are in ARGB order, so each value is a Bgra32 pixel in little-endian memory.
        using Image<Bgra32> image = Image.LoadPixelData<Bgra32>(MemoryMarshal.AsBytes(source.AsSpan()), size, size);
        using MemoryStream stream = new();
        image.Save(stream, new WebpEncoder { FileFormat = WebpFileFormatType.Lossless, NearLossless = true, NearLosslessQuality = nearLosslessQuality });

        stream.Position = 0;
        using Image<Bgra32> decoded = Image.Load<Bgra32>(stream);
        uint[] actual = new uint[size * size];
        decoded.CopyPixelDataTo(MemoryMarshal.AsBytes(actual.AsSpan()));
        Assert.Equal(expected, actual);
    }

    /// <summary>
    /// <see cref="TransparentColorMode.Clear"/> sets all components of each pixel with zero alpha to zero. The lossless decode gives the
    /// cleared pixels. With near-lossless, the other pixels can change, but each transparent pixel stays zero.
    /// </summary>
    /// <param name="method">The encoding method.</param>
    /// <param name="nearLossless">Whether to use near-lossless preprocessing.</param>
    [Theory]
    [InlineData(WebpEncodingMethod.Fastest, false)]
    [InlineData(WebpEncodingMethod.Default, false)]
    [InlineData(WebpEncodingMethod.BestQuality, false)]
    [InlineData(WebpEncodingMethod.Default, true)]
    public void Encode_Lossless_WithClearTransparentColor_EncodesClearedPixels(WebpEncodingMethod method, bool nearLossless)
    {
        using Image<Rgba32> source = CreateImageWithTransparentColors();
        using Image<Rgba32> expected = source.Clone();
        EncodingUtilities.ReplaceTransparentPixels(expected.Frames.RootFrame);

        using MemoryStream stream = new();
        source.Save(
            stream,
            new WebpEncoder
            {
                FileFormat = WebpFileFormatType.Lossless,
                Method = method,
                NearLossless = nearLossless,
                NearLosslessQuality = 40,
                TransparentColorMode = TransparentColorMode.Clear
            });

        stream.Position = 0;
        using Image<Rgba32> actual = Image.Load<Rgba32>(stream);
        if (!nearLossless)
        {
            ImageComparer.Exact.VerifySimilarity(expected, actual);
            return;
        }

        expected.ProcessPixelRows(actual, (expectedAccessor, actualAccessor) =>
        {
            for (int y = 0; y < expectedAccessor.Height; y++)
            {
                Span<Rgba32> expectedRow = expectedAccessor.GetRowSpan(y);
                Span<Rgba32> actualRow = actualAccessor.GetRowSpan(y);
                for (int x = 0; x < expectedRow.Length; x++)
                {
                    if (expectedRow[x].A == 0)
                    {
                        Assert.Equal(default, actualRow[x]);
                    }
                }
            }
        });
    }

    /// <summary>
    /// <see cref="TransparentColorMode.Clear"/> sets all components of each pixel with zero alpha to zero before the lossy encode. Thus, the
    /// result is the result of an encode of the cleared image with <see cref="TransparentColorMode.Preserve"/>. The source does not change.
    /// </summary>
    [Fact]
    public void Encode_Lossy_WithClearTransparentColor_EncodesClearedPixels()
    {
        using Image<Rgba32> source = CreateImageWithTransparentColors();
        using Image<Rgba32> unchanged = source.Clone();
        using Image<Rgba32> cleared = source.Clone();
        EncodingUtilities.ReplaceTransparentPixels(cleared.Frames.RootFrame);

        using MemoryStream reference = new();
        cleared.Save(reference, new WebpEncoder { FileFormat = WebpFileFormatType.Lossy, TransparentColorMode = TransparentColorMode.Preserve });
        reference.Position = 0;
        using Image<Rgba32> expected = Image.Load<Rgba32>(reference);

        using MemoryStream encoded = new();
        source.Save(encoded, new WebpEncoder { FileFormat = WebpFileFormatType.Lossy, TransparentColorMode = TransparentColorMode.Clear });
        encoded.Position = 0;
        using Image<Rgba32> actual = Image.Load<Rgba32>(encoded);

        ImageComparer.Exact.VerifySimilarity(expected, actual);
        ImageComparer.Exact.VerifySimilarity(unchanged, source);
    }

    /// <summary>
    /// Creates a 64x64 color gradient. The left half has zero alpha, so its pixels are transparent with colors that are not zero.
    /// </summary>
    /// <returns>The image.</returns>
    private static Image<Rgba32> CreateImageWithTransparentColors()
    {
        Image<Rgba32> image = new(64, 64);
        image.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < accessor.Height; y++)
            {
                Span<Rgba32> row = accessor.GetRowSpan(y);
                for (int x = 0; x < row.Length; x++)
                {
                    row[x] = new Rgba32((byte)(x * 4), (byte)(y * 4), 128, (byte)(x < 32 ? 0 : 255));
                }
            }
        });

        return image;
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

    /// <summary>
    /// The duration field of the ANMF chunk has 24 bits, in milliseconds. A longer duration is written as the longest duration that the
    /// field holds. See the WebP Container Specification, the ANMF chunk: https://developers.google.com/speed/webp/docs/riff_container.
    /// </summary>
    [Fact]
    public void Encode_FrameDurationOutsideField_IsSaturated()
    {
        using Image<Rgba32> image = new(8, 8);
        image.Frames.AddFrame(image.Frames.RootFrame);
        image.Frames.RootFrame.Metadata.GetWebpMetadata().FrameDelay = 1U << 25;
        image.Frames[1].Metadata.GetWebpMetadata().FrameDelay = 100;

        using MemoryStream stream = new();
        image.Save(stream, new WebpEncoder { FileFormat = WebpFileFormatType.Lossless });
        stream.Position = 0;
        using Image<Rgba32> decoded = Image.Load<Rgba32>(stream);

        Assert.Equal((1U << 24) - 1, decoded.Frames.RootFrame.Metadata.GetWebpMetadata().FrameDelay);
        Assert.Equal(100U, decoded.Frames[1].Metadata.GetWebpMetadata().FrameDelay);
    }
}
