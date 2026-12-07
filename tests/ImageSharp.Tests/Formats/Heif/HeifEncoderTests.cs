// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.ColorProfiles.Icc;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Heif;
using SixLabors.ImageSharp.Formats.Heif.Av1;
using SixLabors.ImageSharp.Formats.Heif.Av1.Color;
using SixLabors.ImageSharp.Formats.Heif.Av1.OpenBitstreamUnit;
using SixLabors.ImageSharp.Formats.Heif.Av1.Pipeline;
using SixLabors.ImageSharp.Formats.Heif.Av1.Pipeline.Quantizers;
using SixLabors.ImageSharp.Formats.Heif.Av1.Transform;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata.Profiles.Cicp;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.Metadata.Profiles.Xmp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.ColorProfiles.Icc;
using SixLabors.ImageSharp.Tests.Formats.Heif.Av1;
using SixLabors.ImageSharp.Tests.Memory;

using SixLabors.ImageSharp.Tests.TestUtilities;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;
using SixLabors.ImageSharp.Tests.TestUtilities.ReferenceCodecs;

namespace SixLabors.ImageSharp.Tests.Formats.Heif;

[Trait("Format", "Heif")]
[ValidateDisposedMemoryAllocations]
public partial class HeifEncoderTests
{
    private const int Av1EightBit = (int)Av1BitDepth.EightBit;
    private const int Av1TenBit = (int)Av1BitDepth.TenBit;
    private const int Yuv400 = (int)Av1ColorFormat.Yuv400;
    private const int Yuv420 = (int)Av1ColorFormat.Yuv420;

    [Fact]
    public void OptionsValidateRange()
    {
        Assert.Throws<ArgumentException>(() => new HeifEncoder { Quality = -1 });
        Assert.Throws<ArgumentException>(() => new HeifEncoder { Quality = 101 });
        Assert.Throws<ArgumentException>(() => new HeifEncoder { AlphaQuality = -1 });
        Assert.Throws<ArgumentException>(() => new HeifEncoder { AlphaQuality = 101 });

        HeifEncoder minimum = new() { Quality = 0, AlphaQuality = 0, Speed = HeifEncodingSpeed.Level0 };
        HeifEncoder maximum = new() { Quality = 100, AlphaQuality = 100, Speed = HeifEncodingSpeed.Level9 };

        Assert.Equal(0, minimum.Quality);
        Assert.Equal(0, minimum.AlphaQuality);
        Assert.Equal(HeifEncodingSpeed.Level0, minimum.Speed);
        Assert.Equal(100, maximum.Quality);
        Assert.Equal(100, maximum.AlphaQuality);
        Assert.Equal(HeifEncodingSpeed.Level9, maximum.Speed);
    }

    [Fact]
    public void Av1ImageSequencePreservesSeparateRootFrame()
    {
        const int width = 8;
        const int height = 8;
        using Image<Rgb24> image = new(width, height);
        for (int row = 0; row < height; row++)
        {
            image.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(row).Fill(new Rgb24(255, 255, 255));
        }

        image.Frames.AddFrame(image.Frames.RootFrame);
        for (int row = 0; row < height; row++)
        {
            image.Frames[1].PixelBuffer.DangerousGetRowSpan(row).Fill(new Rgb24(0, 0, 0));
        }

        image.Frames[1].Metadata.GetHeifMetadata().FrameDelay = new Rational(1, 20);
        using MemoryStream stream = new();
        HeifEncoder encoder = new()
        {
            AnimateRootFrame = false,
            Lossless = true,
            Speed = HeifEncodingSpeed.Level9,
        };

        image.Save(stream, encoder);
        byte[] file = stream.ToArray();
        Span<byte> fileType = GetTopLevelBox(file, Heif4CharCode.Ftyp);
        Assert.Equal(Heif4CharCode.Miaf, (Heif4CharCode)BinaryPrimitives.ReadUInt32BigEndian(fileType[^sizeof(uint)..]));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(GetMetadataChild(file, Heif4CharCode.Pitm)[12..]));

        stream.Position = 0;
        using Image<Rgb24> decoded = Image.Load<Rgb24>(stream);
        Assert.Equal(2, decoded.Frames.Count);
        Assert.False(decoded.Metadata.GetHeifMetadata().AnimateRootFrame);
        Assert.Empty(ImageComparer.Exact.CompareImages(image, decoded));
        Assert.Equal(
            image.Frames[1].Metadata.GetHeifMetadata().FrameDelay,
            decoded.Frames[1].Metadata.GetHeifMetadata().FrameDelay);
    }

    [Fact]
    public void GridDecoderAcceptsSmallerRightAndBottomColorAndAlphaCells()
    {
        const int tileWidth = 64;
        const int tileHeight = 64;
        const int outputWidth = 96;
        const int outputHeight = 96;
        Size[] tileSizes =
        [
            new(tileWidth, tileHeight),
            new(outputWidth - tileWidth, tileHeight),
            new(tileWidth, outputHeight - tileHeight),
            new(outputWidth - tileWidth, outputHeight - tileHeight)
        ];

        Rgba32[] tileColors =
        [
            new(32, 32, 32),
            new(64, 64, 64),
            new(96, 96, 96),
            new(128, 128, 128)
        ];

        ObuColorConfig colorConfig = new()
        {
            IsColorDescriptionPresent = true,
            ColorPrimaries = ObuColorPrimaries.Bt709,
            TransferCharacteristics = ObuTransferCharacteristics.Srgb,
            MatrixCoefficients = ObuMatrixCoefficients.Bt709,
            ColorRange = true,
            IsMonochrome = true,
            SubSamplingX = true,
            SubSamplingY = true,
            BitDepth = Av1BitDepth.EightBit
        };

        List<HeifItem> items = [];
        Dictionary<uint, byte[]> payloads = [];
        HeifItem gridItem = new(Heif4CharCode.Grid, 1);
        gridItem.SetExtent(new Size(outputWidth, outputHeight));
        for (int tileIndex = 0; tileIndex < tileSizes.Length; tileIndex++)
        {
            Size tileSize = tileSizes[tileIndex];
            using Image<Rgba32> tile = new(tileSize.Width, tileSize.Height, tileColors[tileIndex]);
            using MemoryStream payload = new();
            ObuSequenceHeader header = Av1FrameEncoder.Encode(
                Configuration.Default,
                tile.Frames.RootFrame,
                payload,
                colorConfig,
                qIndex: 0,
                speed: HeifEncodingSpeed.Level9);

            uint itemId = (uint)tileIndex + 2;
            HeifItem tileItem = new(Heif4CharCode.Av01, itemId)
            {
                Av1CodecConfiguration = new Av1CodecConfiguration(header)
            };

            tileItem.SetExtent(tileSize);
            items.Add(tileItem);
            payloads.Add(itemId, payload.ToArray());
        }

        // The decode plan gives the tiles to the grid decoder in row order. No alpha item premultiplies a tile.
        GridHeifItemDecoder<Rgba32> decoder = new([.. items], new bool[items.Count], ReadItem);
        Span<byte> descriptor = [0, 0, 1, 1, 0, outputWidth, 0, outputHeight];
        using Image<Rgba32> result = new(outputWidth, outputHeight);
        decoder.DecodeItemData(
            new DecoderOptions(Configuration.Default),
            HeifChromaUpsampling.Auto,
            gridItem,
            descriptor,
            null,
            null,
            null,
            default,
            default,
            false,
            result.Bounds,
            default,
            () => result.Frames.RootFrame.PixelBuffer.GetRegion(result.Bounds),
            result.Metadata,
            TestContext.Current.CancellationToken);

        for (int y = 0; y < outputHeight; y++)
        {
            for (int x = 0; x < outputWidth; x++)
            {
                int tileIndex = (y < tileHeight ? 0 : 2) + (x < tileWidth ? 0 : 1);
                Assert.Equal(tileColors[tileIndex], result[x, y]);
            }
        }

        Rgba32 opaqueColor = new(7, 11, 13);
        using Image<Rgba32> alphaResult = new(outputWidth, outputHeight, opaqueColor);
        using Av1FrameBuffer<byte> alphaFrame = decoder.DecodeAlphaItemData(
            new DecoderOptions(Configuration.Default),
            gridItem,
            descriptor,
            TestContext.Current.CancellationToken);

        Av1YuvConverter.ComposeAlpha(
            Configuration.Default,
            alphaFrame,
            alphaResult.Frames.RootFrame.PixelBuffer.GetRegion(alphaResult.Bounds),
            alphaResult.Size,
            new Rectangle(Point.Empty, alphaResult.Size),
            false,
            default);

        for (int y = 0; y < outputHeight; y++)
        {
            for (int x = 0; x < outputWidth; x++)
            {
                int tileIndex = (y < tileHeight ? 0 : 2) + (x < tileWidth ? 0 : 1);
                Rgba32 expected = opaqueColor;
                expected.A = tileColors[tileIndex].R;
                Assert.Equal(expected, alphaResult[x, y]);
            }
        }

        IMemoryOwner<byte> ReadItem(HeifItem item)
        {
            byte[] payload = payloads[item.Id];
            IMemoryOwner<byte> owner = Configuration.Default.MemoryAllocator.Allocate<byte>(payload.Length);
            payload.CopyTo(owner.Memory.Span);
            return owner;
        }
    }

    [Fact]
    public void GridDecoderRejectsInvalidCellDimensions()
    {
        ObuColorConfig monochromeConfig = new()
        {
            IsColorDescriptionPresent = true,
            ColorPrimaries = ObuColorPrimaries.Bt709,
            TransferCharacteristics = ObuTransferCharacteristics.Srgb,
            MatrixCoefficients = ObuMatrixCoefficients.Bt709,
            ColorRange = true,
            IsMonochrome = true,
            SubSamplingX = true,
            SubSamplingY = true,
            BitDepth = Av1BitDepth.EightBit
        };

        InvalidImageContentException exception = Assert.Throws<InvalidImageContentException>(
            () =>
            {
                using Image<Rgba32> decoded = DecodeSingleCellGrid(63, 64, monochromeConfig);
            });

        Assert.Contains("grid cells must be at least 64 samples", exception.Message, StringComparison.Ordinal);

        // Grid dimensions must preserve chroma alignment on each subsampled axis.
        AssertOddSubsampledDimensionRejected(65, 64, true, false);
        AssertOddSubsampledDimensionRejected(64, 65, true, true);

        static void AssertOddSubsampledDimensionRejected(int width, int height, bool subsamplingX, bool subsamplingY)
        {
            ObuColorConfig colorConfig = new()
            {
                IsColorDescriptionPresent = true,
                ColorPrimaries = ObuColorPrimaries.Bt709,
                TransferCharacteristics = ObuTransferCharacteristics.Srgb,
                MatrixCoefficients = ObuMatrixCoefficients.Bt709,
                ColorRange = true,
                BitDepth = Av1BitDepth.EightBit,
                SubSamplingX = subsamplingX,
                SubSamplingY = subsamplingY
            };

            InvalidImageContentException exception = Assert.Throws<InvalidImageContentException>(
                () =>
                {
                    using Image<Rgba32> decoded = DecodeSingleCellGrid(width, height, colorConfig);
                });

            Assert.Contains("must be even", exception.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Av1OversizedStillImageWritesAndDecodesGrid(bool withIcc)
    {
        // 65537 is the narrowest width beyond the AV1 frame limit, so one lossless row at the fastest speed is
        // the cheapest image that must be written as a two-cell grid. Identity-matrix 4:4:4 keeps RGB exact.
        const int width = 65537;
        using Image<Rgb24> image = new(width, 1);
        image[0, 0] = new Rgb24(1, 2, 3);
        image[32768, 0] = new Rgb24(11, 13, 17);
        image[32769, 0] = new Rgb24(19, 23, 29);
        image[width - 1, 0] = new Rgb24(31, 37, 41);
        image.Metadata.CicpProfile = new CicpProfile(1, 13, 0, true);
        using Image<Rgb24> reference = image.Clone();
        IccProfile profile = withIcc ? TestIccProfiles.GetProfile(TestIccProfiles.RommRgb) : null;
        if (profile is not null)
        {
            image.Metadata.IccProfile = profile;
            ColorConversionOptions options = new()
            {
                SourceIccProfile = CompactSrgbV4Profile.Profile,
                TargetIccProfile = profile
            };

            // Identity coding stores eight-bit RGB unchanged, so this reference rounds only at the final sample precision.
            ColorProfileConverter converter = new(options);
            converter.Convert(reference);
        }

        using MemoryStream stream = new();
        HeifEncoder encoder = new()
        {
            Lossless = true,
            ChromaSubsampling = HeifChromaSubsampling.Yuv444,
            Speed = HeifEncodingSpeed.Level9,
            SkipMetadata = true,
        };

        image.Save(stream, encoder);
        byte[] file = stream.ToArray();

        // The primary item is a one-row, two-column grid descriptor with 32-bit output dimensions.
        Assert.Equal(
            [0, 1, 0, 1, 0, 1, 0, 1, 0, 0, 0, 1],
            GetItemPayload(file, 1).ToArray());

        // Both cells are hidden and derived from the grid in presentation order.
        Assert.Equal(1U, GetItemInfoFlags(file, 2));
        Assert.Equal(1U, GetItemInfoFlags(file, 3));
        ReadOnlySpan<byte> references = GetMetadataChild(file, Heif4CharCode.Iref);
        const int FirstReferenceOffset = 12;
        Assert.Equal(
            Heif4CharCode.Dimg,
            (Heif4CharCode)BinaryPrimitives.ReadUInt32BigEndian(references[(FirstReferenceOffset + 4)..]));

        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(references[(FirstReferenceOffset + 8)..]));
        Assert.Equal(2, BinaryPrimitives.ReadUInt16BigEndian(references[(FirstReferenceOffset + 10)..]));
        Assert.Equal(2, BinaryPrimitives.ReadUInt16BigEndian(references[(FirstReferenceOffset + 12)..]));
        Assert.Equal(3, BinaryPrimitives.ReadUInt16BigEndian(references[(FirstReferenceOffset + 14)..]));

        // The exact comparison covers the samples on both sides of the cell border at columns 32768 and 32769.
        stream.Position = 0;
        using Image<Rgb24> decoded = Image.Load<Rgb24>(stream);
        using MemoryStream referenceStream = new();
        reference.Save(referenceStream, encoder);
        referenceStream.Position = 0;
        using Image<Rgb24> expected = Image.Load<Rgb24>(referenceStream);
        if (profile is not null)
        {
            ColorConversionOptions options = new()
            {
                SourceIccProfile = profile,
                TargetIccProfile = CompactSrgbV4Profile.Profile
            };

            ColorProfileConverter converter = new(options);
            converter.Convert(expected);
            Assert.Equal(profile.ToByteArray(), Assert.IsType<IccProfile>(decoded.Metadata.IccProfile).ToByteArray());
            Assert.Same(profile, image.Metadata.IccProfile);
        }

        ImageComparer.Exact.VerifySimilarity(expected, decoded);
    }

    [Theory]
    [WithFile(TestImages.Webp.Flag, PixelTypes.Rgba32, HeifEncodingSpeed.Level0)]
    [WithFile(TestImages.Webp.Flag, PixelTypes.Rgba32, HeifEncodingSpeed.Level9)]
    public void EncodeScreenContent(TestImageProvider<Rgba32> provider, HeifEncodingSpeed speed)
    {
        using Image<Rgba32> image = provider.GetImage();
        image.Metadata.CicpProfile = new CicpProfile(1, 13, 0, true);
        HeifEncoder encoder = new()
        {
            Quality = 99,
            Speed = speed,
            ChromaSubsampling = HeifChromaSubsampling.Yuv444
        };

        MagickReferenceDecoder referenceDecoder = MagickReferenceDecoder.Heif;
        string outputFile = provider.Utility.SaveTestOutputFile(image, "avif", encoder, speed);

        using FileStream stream = File.OpenRead(outputFile);

        // The only Decode overload that takes a CancellationToken is protected. https://github.com/xunit/xunit/issues/3673
#pragma warning disable xUnit1051
        using Image<Rgba32> reference = referenceDecoder.Decode<Rgba32>(DecoderOptions.Default, stream);
#pragma warning restore xUnit1051
        stream.Position = 0;
        using Image<Rgba32> managed = Image.Load<Rgba32>(stream);
        Assert.Empty(ImageComparer.Exact.CompareImages(reference, managed));
    }

    [Theory]
    [WithFile(TestImages.Png.Ducky, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Splash, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Paletted256Colors, PixelTypes.Rgba32)]
    public void LosslessRgba(TestImageProvider<Rgba32> provider)
    {
        using Image<Rgba32> image = provider.GetImage();

        // Identity 4:4:4 preserves the source RGB samples without matrix or chroma-subsampling losses.
        // Lossless output does not depend on the search speed.
        image.Metadata.CicpProfile = new CicpProfile(1, 13, 0, true);
        HeifEncoder encoder = new()
        {
            Lossless = true,
            Speed = HeifEncodingSpeed.Level9,
        };

        MagickReferenceDecoder referenceDecoder = MagickReferenceDecoder.Heif;
        string outputFile = image.VerifyEncoder(
            provider,
            "avif",
            null,
            encoder,
            ImageComparer.Exact,
            referenceDecoder: referenceDecoder);

        using FileStream stream = File.OpenRead(outputFile);

        // The only Decode overload that takes a CancellationToken is protected. https://github.com/xunit/xunit/issues/3673
#pragma warning disable xUnit1051
        using Image<Rgba32> reference = referenceDecoder.Decode<Rgba32>(DecoderOptions.Default, stream);
#pragma warning restore xUnit1051
        reference.DebugSave(provider, extension: "png", encoder: new PngEncoder());
    }

    /// <summary>
    /// Verifies that an encoding without options uses the avifenc defaults: full range, and the automatic format that avifenc selects, which is 4:0:0 for a
    /// grayscale source, the internal sampling of a JPEG source, and 4:4:4 otherwise.
    /// </summary>
    [Theory]
    [WithFile(TestImages.Png.CalliphoraPartial, PixelTypes.Rgba32, HeifChromaSubsampling.Yuv444)]
    [WithFile(TestImages.Jpeg.Baseline.Turtle420, PixelTypes.Rgba32, HeifChromaSubsampling.Yuv420)]
    [WithFile(TestImages.Jpeg.Baseline.Jpeg444, PixelTypes.Rgba32, HeifChromaSubsampling.Yuv444)]
    [WithFile(TestImages.Jpeg.Baseline.HistogramEqImage, PixelTypes.L8, HeifChromaSubsampling.Monochrome)]
    public void EncodeWithoutOptionsUsesAvifencDefaults<TPixel>(TestImageProvider<TPixel> provider, HeifChromaSubsampling expected)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        using MemoryStream stream = new();
        image.Save(stream, new HeifEncoder());
        stream.Position = 0;

        using Image<TPixel> encoded = Image.Load<TPixel>(stream);
        Assert.Equal(expected, encoded.Metadata.GetHeifMetadata().ChromaSubsampling);
        Assert.True(Assert.IsType<CicpProfile>(encoded.Metadata.CicpProfile).FullRange);
    }

    /// <summary>
    /// Verifies that a decoded HEIF image keeps its chroma sampling when it is encoded again without options.
    /// </summary>
    [Fact]
    public void EncodeWithoutOptionsKeepsDecodedHeifChromaSubsampling()
    {
        using Image<Rgba64> image = Image.Load<Rgba64>(TestFile.GetInputFileFullPath(TestImages.Heif.Av1Profile10Bit420Avif));
        Assert.Equal(HeifChromaSubsampling.Yuv420, image.Metadata.GetHeifMetadata().ChromaSubsampling);

        using MemoryStream stream = new();
        image.Save(stream, new HeifEncoder());
        stream.Position = 0;

        using Image<Rgba64> encoded = Image.Load<Rgba64>(stream);
        Assert.Equal(HeifChromaSubsampling.Yuv420, encoded.Metadata.GetHeifMetadata().ChromaSubsampling);
    }

    [Theory]
    [WithFile(TestImages.Png.Bike, PixelTypes.Rgba32, 90)]
    [WithFile(TestImages.Png.Bike, PixelTypes.Rgba32, 40)]
    [WithFile(TestImages.Jpeg.Baseline.Turtle420, PixelTypes.Rgba32, 75)]
    [WithFile(TestImages.Jpeg.Baseline.Jpeg444, PixelTypes.Rgba32, 60)]
    public void Encode_Lossy_WithDifferentQuality_Works<TPixel>(TestImageProvider<TPixel> provider, int quality)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        HeifEncoder encoder = new()
        {
            Quality = quality,
            Speed = HeifEncodingSpeed.Level9,
        };

        image.VerifyEncoder(provider, "avif", quality, encoder, GetLossyComparer(quality), referenceDecoder: MagickReferenceDecoder.Heif);
    }

    [Theory]
    [WithFile(TestImages.Png.CalliphoraPartial, PixelTypes.Rgba32, HeifChromaSubsampling.Yuv420)]
    [WithFile(TestImages.Png.CalliphoraPartial, PixelTypes.Rgba32, HeifChromaSubsampling.Yuv422)]
    [WithFile(TestImages.Png.CalliphoraPartial, PixelTypes.Rgba32, HeifChromaSubsampling.Yuv444)]
    public void Encode_WithChromaSubsampling_Works<TPixel>(TestImageProvider<TPixel> provider, HeifChromaSubsampling chromaSubsampling)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        HeifEncoder encoder = new()
        {
            Quality = 80,
            ChromaSubsampling = chromaSubsampling,
            Speed = HeifEncodingSpeed.Level9,
        };

        image.VerifyEncoder(provider, "avif", chromaSubsampling, encoder, GetLossyComparer(80), referenceDecoder: MagickReferenceDecoder.Heif);
    }

    [Theory]
    [WithFile(TestImages.Jpeg.Baseline.JpegRgb, PixelTypes.Rgba32, HeifEncodingSpeed.Level0)]
    [WithFile(TestImages.Jpeg.Baseline.JpegRgb, PixelTypes.Rgba32, HeifEncodingSpeed.Level4)]
    [WithFile(TestImages.Jpeg.Baseline.JpegRgb, PixelTypes.Rgba32, HeifEncodingSpeed.Level9)]
    public void Encode_WithDifferentSpeed_Works<TPixel>(TestImageProvider<TPixel> provider, HeifEncodingSpeed speed)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        HeifEncoder encoder = new()
        {
            Quality = 75,
            Speed = speed,
        };

        image.VerifyEncoder(provider, "avif", speed, encoder, GetLossyComparer(75), referenceDecoder: MagickReferenceDecoder.Heif);
    }

    [Theory]
    [WithFile(TestImages.Png.Rgb48BppInterlaced, PixelTypes.Rgba64, HeifBitDepth.Bit10)]
    [WithFile(TestImages.Png.Rgb48BppInterlaced, PixelTypes.Rgba64, HeifBitDepth.Bit12)]
    public void Encode_Lossy_WithHighBitDepth_Works<TPixel>(TestImageProvider<TPixel> provider, HeifBitDepth bitDepth)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();

        // 4:4:4 keeps the check on the bit depth path: the Magick reference decoder upsamples 4:2:0 chroma with the
        // nearest sample, where libavif and the managed decoder interpolate, and this source is high-contrast text.
        HeifEncoder encoder = new()
        {
            Quality = 80,
            BitDepth = bitDepth,
            ChromaSubsampling = HeifChromaSubsampling.Yuv444,
            Speed = HeifEncodingSpeed.Level9,
        };

        image.VerifyEncoder(provider, "avif", bitDepth, encoder, GetLossyComparer(80), referenceDecoder: MagickReferenceDecoder.Heif);
    }

    [Theory]
    [WithFile(TestImages.Png.Transparency, PixelTypes.Rgba32)]
    public void Encode_Lossy_WithAlpha_Works<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        HeifEncoder encoder = new()
        {
            Quality = 80,
            AlphaQuality = 80,
            Speed = HeifEncodingSpeed.Level9,
        };

        image.VerifyEncoder(provider, "avif", null, encoder, GetLossyComparer(80), referenceDecoder: MagickReferenceDecoder.Heif);
    }

    [Theory]
    [WithFile(TestImages.Jpeg.Baseline.HistogramEqImage, PixelTypes.Rgba32)]
    public void Encode_Lossy_Monochrome_Works<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        HeifEncoder encoder = new()
        {
            Quality = 80,
            ChromaSubsampling = HeifChromaSubsampling.Monochrome,
            Speed = HeifEncodingSpeed.Level9,
        };

        // The Magick reference decoder does not expand the limited range of a monochrome stream; libavif (avifdec)
        // does and gives the same samples as the managed decoder, so the managed decoder is the reference here.
        image.VerifyEncoder(provider, "avif", null, encoder, GetLossyComparer(80), referenceDecoder: HeifDecoder.Instance);
    }

    [Theory]
    [WithFile(TestImages.Tiff.Rgba12BitUnassociatedAlphaBigEndian, PixelTypes.Rgba64, HeifBitDepth.Bit12)]
    public void Av1LosslessRoundTripPreservesHighBitDepthSourcePixels(TestImageProvider<Rgba64> provider, HeifBitDepth bitDepth)
    {
        using Image<Rgba64> image = provider.GetImage();

        // Identity 4:4:4 retains the source's native 10/12-bit RGB sample precision without a color matrix.
        image.Metadata.CicpProfile = new CicpProfile(1, 13, 0, true);
        HeifEncoder encoder = new()
        {
            BitDepth = bitDepth,
            ChromaSubsampling = HeifChromaSubsampling.Yuv444,
            Lossless = true,
            Speed = HeifEncodingSpeed.Level9,
        };

        MagickReferenceDecoder referenceDecoder = MagickReferenceDecoder.Heif;
        string outputFile = image.VerifyEncoder(
            provider,
            "avif",
            bitDepth,
            encoder,
            ImageComparer.Exact,
            referenceDecoder: referenceDecoder);

        using FileStream stream = File.OpenRead(outputFile);

        // The only Decode overload that takes a CancellationToken is protected. https://github.com/xunit/xunit/issues/3673
#pragma warning disable xUnit1051
        using Image<Rgba64> reference = referenceDecoder.Decode<Rgba64>(DecoderOptions.Default, stream);
#pragma warning restore xUnit1051
        reference.DebugSave(provider, bitDepth, encoder: new PngEncoder
        {
            BitDepth = PngBitDepth.Bit16
        });
    }

    [Theory]
    [InlineData((ushort)3, (ushort)7, (ushort)7)]
    public void Av1LosslessImageSequencePreservesFramesTimingAndAlpha(
        ushort metadataRepeatCount,
        ushort? encoderRepeatCount,
        ushort expectedRepeatCount)
    {
        const int width = 8;
        const int height = 8;
        const int frameCount = 3;
        using Image<Rgba32> image = new(width, height);
        image.Frames.AddFrame(image.Frames.RootFrame);
        image.Frames.AddFrame(image.Frames.RootFrame);
        for (int frameIndex = 0; frameIndex < frameCount; frameIndex++)
        {
            ImageFrame<Rgba32> frame = image.Frames[frameIndex];
            frame.Metadata.GetHeifMetadata().FrameDelay = frameIndex switch
            {
                0 => new Rational(1, 24),
                1 => new Rational(1, 25),
                _ => new Rational(1, 30)
            };

            for (int row = 0; row < height; row++)
            {
                Span<Rgba32> pixels = frame.PixelBuffer.DangerousGetRowSpan(row);
                for (int column = 0; column < width; column++)
                {
                    pixels[column] = new Rgba32(
                        (byte)((frameIndex * 53) + (column * 19) + row),
                        (byte)((frameIndex * 31) + (row * 23) + column),
                        (byte)((frameIndex * 71) + (column * 7) + (row * 13)),
                        (byte)((frameIndex * 47) + (column * 17) + (row * 11)));
                }
            }
        }

        image.Metadata.CicpProfile = new CicpProfile(1, 13, 0, true);
        image.Metadata.IccProfile = CompactSrgbV4Profile.Profile;
        ExifProfile exifProfile = new();
        exifProfile.SetValue(ExifTag.Software, "ImageSharp AV1 sequence");
        image.Metadata.ExifProfile = exifProfile;
        byte[] xmpData = Encoding.UTF8.GetBytes("<xmp>ImageSharp AV1 sequence</xmp>");
        image.Metadata.XmpProfile = new XmpProfile(xmpData);
        image.Metadata.GetHeifMetadata().RepeatCount = metadataRepeatCount;
        using MemoryStream stream = new();
        HeifEncoder encoder = new()
        {
            Lossless = true,
            RepeatCount = encoderRepeatCount,
            Speed = HeifEncodingSpeed.Level9,
        };

        image.Save(stream, encoder);
        byte[] file = stream.ToArray();
        Assert.Equal((uint)Heif4CharCode.Avis, BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(8)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(GetMetadataChild(file, Heif4CharCode.Pitm)[12..]));

        using (Av1Decoder sampleDecoder = new(Configuration.Default))
        {
            using Av1FrameBuffer<byte> decodedSamplePlanes = sampleDecoder.DecodeFrameBuffer(
                GetItemPayload(file, 1),
                null,
                null,
                out _,
                layeredImageIndex: null);

            using Image<Rgba32> decodedSample = new(Configuration.Default, decodedSamplePlanes.Width, decodedSamplePlanes.Height);
            Av1YuvConverter.ConvertToRgb(
                Configuration.Default,
                decodedSamplePlanes,
                decodedSample.Bounds,
                decodedSample.Frames.RootFrame.PixelBuffer.GetRegion(decodedSample.Bounds),
                decodedSample.Size,
                default,
                null,
                null,
                default,
                default,
                false,
                HeifChromaUpsampling.Auto,
                decodedSamplePlanes.ColorConfig.ColorRange);

            ObuSequenceHeader sampleHeader = sampleDecoder.SequenceHeader;
            Assert.NotNull(sampleHeader);
            Assert.False(sampleHeader.IsStillPicture);
            Assert.False(sampleHeader.IsReducedStillPictureHeader);
        }

        stream.Position = 0;
        DecoderOptions preserveOptions = new(Configuration.Default) { ColorProfileHandling = ColorProfileHandling.Preserve };
        using Image<Rgba32> decoded = Image.Load<Rgba32>(preserveOptions, stream);
        Assert.Equal(frameCount, decoded.Frames.Count);
        Assert.Equal(expectedRepeatCount, decoded.Metadata.GetHeifMetadata().RepeatCount);
        Assert.True(decoded.Metadata.GetHeifMetadata().AnimateRootFrame);
        Assert.Empty(ImageComparer.Exact.CompareImages(image, decoded));
        Assert.Equal(
            CompactSrgbV4Profile.Profile.ToByteArray(),
            Assert.IsType<IccProfile>(decoded.Metadata.IccProfile).ToByteArray());

        ExifProfile decodedExif = Assert.IsType<ExifProfile>(decoded.Metadata.ExifProfile);
        Assert.True(decodedExif.TryGetValue(ExifTag.Software, out IExifValue<string> software));
        Assert.Equal("ImageSharp AV1 sequence", software.Value);
        Assert.Equal(xmpData, Assert.IsType<XmpProfile>(decoded.Metadata.XmpProfile).ToByteArray());
        for (int frameIndex = 0; frameIndex < frameCount; frameIndex++)
        {
            Assert.Equal(
                image.Frames[frameIndex].Metadata.GetHeifMetadata().FrameDelay,
                decoded.Frames[frameIndex].Metadata.GetHeifMetadata().FrameDelay);
        }
    }

    [Fact]
    public void Av1ImageSequenceWritesToPrefixedNonSeekableStream()
    {
        using Image<Rgb24> image = new(8, 8);
        image.Frames.AddFrame(image.Frames.RootFrame);
        image.Frames.RootFrame.Metadata.GetHeifMetadata().FrameDelay = new Rational(1, 10);
        image.Frames[1].Metadata.GetHeifMetadata().FrameDelay = new Rational(1, 20);
        image.Metadata.IccProfile = CompactSrgbV4Profile.Profile;
        ExifProfile exifProfile = new();
        exifProfile.SetValue(ExifTag.Software, "suppressed");
        image.Metadata.ExifProfile = exifProfile;
        image.Metadata.XmpProfile = new XmpProfile(Encoding.UTF8.GetBytes("<xmp>suppressed</xmp>"));
        using MemoryStream storage = new();
        storage.Write([1, 2, 3, 4]);
        long fileStart = storage.Position;
        using NonSeekableStream destination = new(storage);
        HeifEncoder encoder = new()
        {
            SkipMetadata = true,
            Speed = HeifEncodingSpeed.Level9,
        };

        image.Save(destination, encoder);
        storage.Position = fileStart;
        using Image<Rgb24> decoded = Image.Load<Rgb24>(storage);
        Assert.Equal(image.Size, decoded.Size);
        Assert.Equal(image.Frames.Count, decoded.Frames.Count);
        Assert.Equal(CompactSrgbV4Profile.Profile.ToByteArray(), Assert.IsType<IccProfile>(decoded.Metadata.IccProfile).ToByteArray());
        Assert.Null(decoded.Metadata.ExifProfile);
        Assert.Null(decoded.Metadata.XmpProfile);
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
        image.Save(memStream, new HeifEncoder { Lossless = true, Speed = HeifEncodingSpeed.Level9 });
        memStream.Position = 0;

        using Image<TPixel> output = Image.Load<TPixel>(memStream);
        File.WriteAllBytes(provider.Utility.GetTestOutputFileName("avif"), memStream.ToArray());

        // The source is palette based, so it is encoded without loss. Lossless AV1 codes the RGB and alpha samples
        // through the identity matrix, so every decoded frame matches the composited source frame exactly.
        Assert.Equal(image.Frames.Count, output.Frames.Count);
        ImageComparer.Exact.VerifySimilarity(output, image);

        GifMetadata gif = image.Metadata.GetGifMetadata();
        HeifMetadata heif = output.Metadata.GetHeifMetadata();

        Assert.Equal(gif.RepeatCount, heif.RepeatCount);

        for (int i = 0; i < image.Frames.Count; i++)
        {
            GifFrameMetadata gifF = image.Frames[i].Metadata.GetGifMetadata();
            HeifFrameMetadata heifF = output.Frames[i].Metadata.GetHeifMetadata();

            Assert.Equal(gifF.FrameDelay / 100D, heifF.FrameDelay.ToDouble());
        }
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
        image.Save(memStream, new HeifEncoder { Quality = 90, AlphaQuality = 90 });
        memStream.Position = 0;

        using Image<TPixel> output = Image.Load<TPixel>(memStream);
        File.WriteAllBytes(provider.Utility.GetTestOutputFileName("avif"), memStream.ToArray());

        // Lossy AV1 at quality 90 keeps the total difference of each frame within the tolerance that the
        // other lossy HEIF tests use for that quality.
        Assert.Equal(image.Frames.Count, output.Frames.Count);
        GetLossyComparer(90).VerifySimilarity(output, image);

        PngMetadata png = image.Metadata.GetPngMetadata();
        HeifMetadata heif = output.Metadata.GetHeifMetadata();

        Assert.Equal(png.RepeatCount, heif.RepeatCount);

        for (int i = 0; i < image.Frames.Count; i++)
        {
            PngFrameMetadata pngF = image.Frames[i].Metadata.GetPngMetadata();
            HeifFrameMetadata heifF = output.Frames[i].Metadata.GetHeifMetadata();

            Assert.Equal(pngF.FrameDelay.ToDouble(), heifF.FrameDelay.ToDouble());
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
        image.Save(memStream, new HeifEncoder { Quality = 90, AlphaQuality = 90, Speed = HeifEncodingSpeed.Level9 });
        memStream.Position = 0;

        using Image<TPixel> output = Image.Load<TPixel>(memStream);
        File.WriteAllBytes(provider.Utility.GetTestOutputFileName("avif"), memStream.ToArray());

        // Lossy AV1 at quality 90 keeps the total difference of each frame within the tolerance that the
        // other lossy HEIF tests use for that quality.
        Assert.Equal(image.Frames.Count, output.Frames.Count);
        GetLossyComparer(90).VerifySimilarity(output, image);

        WebpMetadata webp = image.Metadata.GetWebpMetadata();
        HeifMetadata heif = output.Metadata.GetHeifMetadata();

        Assert.Equal(webp.RepeatCount, heif.RepeatCount);

        for (int i = 0; i < image.Frames.Count; i++)
        {
            WebpFrameMetadata webpF = image.Frames[i].Metadata.GetWebpMetadata();
            HeifFrameMetadata heifF = output.Frames[i].Metadata.GetHeifMetadata();

            Assert.Equal(webpF.FrameDelay / 1000D, heifF.FrameDelay.ToDouble());
        }
    }

    [Theory]
    [WithFile(TestImages.Png.Bike, PixelTypes.Rgb24)]
    public void Av1WritesStillImageWithRequiredBrandsAndColorDescription(TestImageProvider<Rgb24> provider)
    {
        using Image<Rgb24> image = provider.GetImage();
        using MemoryStream stream = new();
        HeifEncoder encoder = new()
        {
            Quality = 75,
            Speed = HeifEncodingSpeed.Level9,
        };

        image.Save(stream, encoder);
        byte[] file = stream.ToArray();
        ReadOnlySpan<byte> fileType = GetTopLevelBox(file, Heif4CharCode.Ftyp);
        Assert.Equal(28, BinaryPrimitives.ReadInt32BigEndian(fileType));
        Assert.Equal(Heif4CharCode.Ftyp, (Heif4CharCode)BinaryPrimitives.ReadUInt32BigEndian(fileType[4..]));
        Assert.Equal(Heif4CharCode.Avif, (Heif4CharCode)BinaryPrimitives.ReadUInt32BigEndian(fileType[8..]));
        Assert.Equal(0, BinaryPrimitives.ReadInt32BigEndian(fileType[12..]));
        Assert.Equal(Heif4CharCode.Avif, (Heif4CharCode)BinaryPrimitives.ReadUInt32BigEndian(fileType[16..]));
        Assert.Equal(Heif4CharCode.Mif1, (Heif4CharCode)BinaryPrimitives.ReadUInt32BigEndian(fileType[20..]));
        Assert.Equal(Heif4CharCode.Miaf, (Heif4CharCode)BinaryPrimitives.ReadUInt32BigEndian(fileType[24..]));

        stream.Position = 0;
        ImageInfo info = Image.Identify(stream);
        HeifMetadata metadata = info.Metadata.GetHeifMetadata();
        Assert.Equal(image.Size, info.Size);
        Assert.Equal(HeifBitDepth.Bit8, metadata.BitDepth);
        Assert.False(metadata.IsMonochrome);
        Assert.False(metadata.HasAlpha);
        CicpProfile colorProfile = Assert.IsType<CicpProfile>(info.Metadata.CicpProfile);
        Assert.Equal(CicpMatrixCoefficients.ItuRBt601_7_525, colorProfile.MatrixCoefficients);

        // A source without a color description gets the avifenc default: full range.
        Assert.True(colorProfile.FullRange);
    }

    [Theory]
    [InlineData(HeifEncodingSpeed.Level0, false)]
    [InlineData(HeifEncodingSpeed.Level2, false)]
    [InlineData(HeifEncodingSpeed.Level4, false)]
    [InlineData(HeifEncodingSpeed.Level6, false)]
    [InlineData(HeifEncodingSpeed.Level6, true)]
    [InlineData(HeifEncodingSpeed.Level9, true)]
    public void Av1AnimationWithKeyFrameIntervalRoundTrips(HeifEncodingSpeed speed, bool withAlpha)
    {
        // Seven frames with a key frame interval of three put key frames inside the animation. Alpha selects the
        // path without lookahead, which also forces an alpha key frame at each color key frame.
        const int width = 64;
        const int height = 48;
        using Image<Rgba32> image = new(width, height);
        for (int frameIndex = 0; frameIndex < 7; frameIndex++)
        {
            ImageFrame<Rgba32> frame = frameIndex == 0 ? image.Frames.RootFrame : image.Frames.CreateFrame();
            for (int y = 0; y < height; y++)
            {
                Span<Rgba32> row = frame.PixelBuffer.DangerousGetRowSpan(y);
                for (int x = 0; x < width; x++)
                {
                    int value = (2 * (x + frameIndex)) + y;
                    byte alpha = withAlpha ? (byte)(255 - (2 * x)) : (byte)255;
                    row[x] = new Rgba32((byte)value, (byte)(255 - value), (byte)(value / 2), alpha);
                }
            }
        }

        using MemoryStream stream = new();
        HeifEncoder encoder = new()
        {
            Quality = 90,
            AlphaQuality = 90,
            Speed = speed,
            KeyFrameInterval = 3
        };

        image.Save(stream, encoder);

        // Without lookahead the key frames fall exactly on the interval. The lookahead can place one early at a scene cut, so there the gap only stays below
        // the interval. Each color key frame forces an alpha key frame. In good-quality coding the forced key frame is still pending when the next interval
        // starts, so the next alpha frame is a key frame too.
        HeifSequence sequence = ParseSequence(stream.ToArray());
        bool goodQuality = speed <= HeifEncodingSpeed.Level6;
        bool lookahead = speed <= HeifEncodingSpeed.Level6 && !withAlpha;
        int lastKeyFrame = 0;
        for (int i = 0; i < sequence.ColorTrack.Samples.Length; i++)
        {
            bool sync = sequence.ColorTrack.Samples[i].IsSync;
            if (lookahead)
            {
                lastKeyFrame = sync ? i : lastKeyFrame;
                Assert.True(i - lastKeyFrame < 3);
            }
            else
            {
                Assert.Equal(i % 3 == 0, sync);
            }

            if (withAlpha)
            {
                bool followsForcedKeyFrame = goodQuality && i > 1 && (i - 1) % 3 == 0;
                Assert.Equal(sync || followsForcedKeyFrame, sequence.AlphaTrack!.Samples[i].IsSync);
            }
        }

        stream.Position = 0;
        using Image<Rgba32> decoded = Image.Load<Rgba32>(stream);

        Assert.Equal(image.Frames.Count, decoded.Frames.Count);
        for (int i = 0; i < image.Frames.Count; i++)
        {
            using Image<Rgba32> expected = image.Frames.CloneFrame(i);
            using Image<Rgba32> actual = decoded.Frames.CloneFrame(i);
            GetLossyComparer(90).VerifySimilarity(expected, actual);
        }
    }

    [Fact]
    public void Av1AnimationWithAlphaWritesTiles()
    {
        // Tiles apply to every frame of both the color and the alpha track.
        using Image<Rgba32> image = new(128, 64);
        for (int frameIndex = 0; frameIndex < 3; frameIndex++)
        {
            ImageFrame<Rgba32> frame = frameIndex == 0 ? image.Frames.RootFrame : image.Frames.CreateFrame();
            for (int y = 0; y < image.Height; y++)
            {
                Span<Rgba32> row = frame.PixelBuffer.DangerousGetRowSpan(y);
                for (int x = 0; x < image.Width; x++)
                {
                    int value = (2 * (x + frameIndex)) + y;
                    row[x] = new Rgba32((byte)value, (byte)(255 - value), (byte)(value / 2), (byte)(255 - x));
                }
            }
        }

        using MemoryStream stream = new();
        HeifEncoder encoder = new()
        {
            Quality = 90,
            AlphaQuality = 90,
            Speed = HeifEncodingSpeed.Level9,
            TileColumns = HeifTileCount.Two
        };

        image.Save(stream, encoder);
        byte[] file = stream.ToArray();
        HeifSequence sequence = ParseSequence(file);
        foreach (HeifSequenceTrack track in new[] { sequence.ColorTrack, sequence.AlphaTrack! })
        {
            HeifSequenceSample sample = track.Samples[1];
            using Av1Decoder decoder = new(Configuration.Default);
            decoder.DecodePayload(file.AsSpan((int)track.Samples[0].Offset, track.Samples[0].Length).ToArray(), null, null, null, false, out _);
            decoder.DecodePayload(file.AsSpan((int)sample.Offset, sample.Length).ToArray(), null, null, null, false, out _);
            Assert.Equal(2, decoder.FrameHeader.TilesInfo.TileColumnCount);
        }

        stream.Position = 0;
        using Image<Rgba32> decoded = Image.Load<Rgba32>(stream);
        for (int i = 0; i < image.Frames.Count; i++)
        {
            using Image<Rgba32> expected = image.Frames.CloneFrame(i);
            using Image<Rgba32> actual = decoded.Frames.CloneFrame(i);
            GetLossyComparer(90).VerifySimilarity(expected, actual);
        }
    }

    [Fact]
    public void Av1AutoTilingChoosesTilesFromImageSize()
    {
        // A 1024x1024 image gets four tiles of 512x512 samples, and automatic tiling ignores the requested counts.
        using Image<L8> image = new(1024, 1024);
        for (int row = 0; row < image.Height; row++)
        {
            Span<L8> pixels = image.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(row);
            for (int column = 0; column < image.Width; column++)
            {
                pixels[column] = new L8((byte)((column * 7) ^ (row * 11)));
            }
        }

        using MemoryStream stream = new();
        HeifEncoder encoder = new()
        {
            Lossless = true,
            Speed = HeifEncodingSpeed.Level9,
            AutoTiling = true,
            TileColumns = HeifTileCount.SixtyFour
        };

        image.Save(stream, encoder);
        Span<byte> payload = GetItemPayload(stream.ToArray(), 1);
        using Av1Decoder payloadDecoder = new(Configuration.Default);
        using Av1FrameBuffer<byte> planes = payloadDecoder.DecodeFrameBuffer(payload, null, null, out _, layeredImageIndex: null);

        Assert.Equal(2, payloadDecoder.FrameHeader.TilesInfo.TileColumnCount);
        Assert.Equal(2, payloadDecoder.FrameHeader.TilesInfo.TileRowCount);
    }

    private static HeifSequence ParseSequence(byte[] fileBytes)
    {
        using MemoryStream stream = new(fileBytes, false);
        Span<byte> headerBuffer = stackalloc byte[32];
        while (stream.Position < stream.Length)
        {
            long boxLength = HeifBoxReader.ReadHeader(
                stream,
                stream.Length,
                headerBuffer,
                out Heif4CharCode boxType,
                topLevel: true);

            long boxStart = stream.Position;
            if (boxType == Heif4CharCode.Moov)
            {
                HeifSequenceParser parser = new(new DecoderOptions(Configuration.Default) { MaxFrames = 32 });
                return parser.Parse(stream, boxLength, fileStartOffset: 0);
            }

            stream.Position = checked(boxStart + boxLength);
        }

        throw new InvalidOperationException("The file has no movie box.");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(8)]
    public void SharpnessRejectsValuesOutsideRange(int value)
        => Assert.Throws<ArgumentException>(() => new HeifEncoder { Sharpness = value });

    [Theory]
    [InlineData(0, 0)]
    [InlineData(3, 3)]
    [InlineData(7, 7)]
    [InlineData(null, 7)]
    public void Av1StillUsesRequestedSharpnessForTheLoopFilter(int? sharpness, int expected)
    {
        // A still image filters block edges with the requested sharpness, and the image tune defaults to 7. At this
        // quality the image tune does not lower it.
        using Image<Rgb24> image = new(64, 64);
        for (int y = 0; y < image.Height; y++)
        {
            Span<Rgb24> row = image.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(y);
            for (int x = 0; x < image.Width; x++)
            {
                int value = ((x * 13) ^ (y * 7)) & 0xFF;
                row[x] = new Rgb24((byte)value, (byte)(255 - value), (byte)(value / 2));
            }
        }

        using MemoryStream stream = new();
        image.Save(stream, new HeifEncoder { Quality = 90, Speed = HeifEncodingSpeed.Level9, Sharpness = sharpness });
        Span<byte> payload = GetItemPayload(stream.ToArray(), 1);
        using Av1Decoder decoder = new(Configuration.Default);
        using Av1FrameBuffer<byte> planes = decoder.DecodeFrameBuffer(payload, null, null, out _, layeredImageIndex: null);

        Assert.Equal(expected, decoder.FrameHeader.LoopFilterParameters.SharpnessLevel);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task Encode_IsCancellable(int frameCount)
    {
        using CancellationTokenSource cts = new();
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

        // A small processing buffer writes the payload in many pieces, so the cancellation lands while it is written.
        Configuration configuration = Configuration.Default.Clone();
        configuration.StreamProcessingBufferSize = 128;
        using Image<Rgb24> image = Av1EncoderFrameTests.CreateNoiseSequence(configuration, 96, 96, frameCount);
        await Assert.ThrowsAsync<TaskCanceledException>(async () =>
        {
            HeifEncoder encoder = new();
            await image.SaveAsync(pausedStream, encoder, cts.Token);
        });
    }

    [Theory]
    [InlineData(HeifEncodingSpeed.Level3)]
    [InlineData(HeifEncodingSpeed.Level6)]
    public void Av1AnimationWithSharpness3DoesNotReadUnwrittenMemory(HeifEncodingSpeed speed)
    {
        // Sharpness 3 measures the predictions that the frame buffer destination keeps through each mode's search, in
        // blocks that cross the frame edge too. Memory filled with junk must code the same stream as clean memory.
        using Image<Rgb24> clean = Av1EncoderFrameTests.CreateNoiseSequence(70, 46, 4);
        Configuration dirtyConfiguration = Configuration.Default.Clone();
        dirtyConfiguration.MemoryAllocator = new TestMemoryAllocator(dirtyValue: 173);
        using Image<Rgb24> dirty = Av1EncoderFrameTests.CreateNoiseSequence(dirtyConfiguration, 70, 46, 4);
        HeifEncoder encoder = new() { Quality = 60, Speed = speed, Sharpness = 3 };

        using MemoryStream cleanStream = new();
        clean.Save(cleanStream, encoder);
        using MemoryStream dirtyStream = new();
        dirty.Save(dirtyStream, encoder);

        Assert.Equal(cleanStream.ToArray(), dirtyStream.ToArray());
    }

    [Theory]
    [InlineData(HeifEncodingSpeed.Level6, false)]
    [InlineData(HeifEncodingSpeed.Level6, true)]
    [InlineData(HeifEncodingSpeed.Level9, false)]
    public void Av1AnimationWithSharpness3RoundTrips(HeifEncodingSpeed speed, bool withAlpha)
    {
        // Sharpness 3 changes the motion search, the group structure and the mode search of an animation.
        using Image<Rgba32> image = new(64, 48);
        for (int frameIndex = 0; frameIndex < 5; frameIndex++)
        {
            ImageFrame<Rgba32> frame = frameIndex == 0 ? image.Frames.RootFrame : image.Frames.CreateFrame();
            for (int y = 0; y < image.Height; y++)
            {
                Span<Rgba32> row = frame.PixelBuffer.DangerousGetRowSpan(y);
                for (int x = 0; x < image.Width; x++)
                {
                    int value = (2 * (x + (3 * frameIndex))) + y;
                    byte alpha = withAlpha ? (byte)(255 - (2 * x)) : (byte)255;
                    row[x] = new Rgba32((byte)value, (byte)(255 - value), (byte)(value / 2), alpha);
                }
            }
        }

        using MemoryStream stream = new();
        image.Save(stream, new HeifEncoder { Quality = 90, AlphaQuality = 90, Speed = speed, Sharpness = 3 });
        stream.Position = 0;
        using Image<Rgba32> decoded = Image.Load<Rgba32>(stream);

        Assert.Equal(image.Frames.Count, decoded.Frames.Count);
        for (int i = 0; i < image.Frames.Count; i++)
        {
            using Image<Rgba32> expected = image.Frames.CloneFrame(i);
            using Image<Rgba32> actual = decoded.Frames.CloneFrame(i);
            GetLossyComparer(90).VerifySimilarity(expected, actual);
        }
    }

    [Theory]
    [InlineData(HeifTuning.Psnr, false, 0)]
    [InlineData(HeifTuning.Ssim, false, 0)]
    [InlineData(HeifTuning.ImageQuality, true, 7)]
    [InlineData(HeifTuning.Ssimulacra2, true, 7)]
    [InlineData(null, true, 7)]
    public void Av1StillUsesRequestedTuning(HeifTuning? tuning, bool expectedMatrices, int expectedSharpness)
    {
        // The image tune, which a still color image uses by default, turns on the quantization matrices and sharpness 7.
        using Image<Rgb24> image = new(64, 64);
        for (int y = 0; y < image.Height; y++)
        {
            Span<Rgb24> row = image.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(y);
            for (int x = 0; x < image.Width; x++)
            {
                int value = ((x * 13) ^ (y * 7)) & 0xFF;
                row[x] = new Rgb24((byte)value, (byte)(255 - value), (byte)(value / 2));
            }
        }

        using MemoryStream stream = new();
        image.Save(stream, new HeifEncoder { Quality = 90, Speed = HeifEncodingSpeed.Level9, Tuning = tuning });
        Span<byte> payload = GetItemPayload(stream.ToArray(), 1);
        using Av1Decoder decoder = new(Configuration.Default);
        using Av1FrameBuffer<byte> planes = decoder.DecodeFrameBuffer(payload, null, null, out _, layeredImageIndex: null);

        Assert.Equal(expectedMatrices, decoder.FrameHeader.QuantizationParameters.IsUsingQMatrix);
        Assert.Equal(expectedSharpness, decoder.FrameHeader.LoopFilterParameters.SharpnessLevel);
    }

    [Theory]
    [InlineData(HeifEncodingSpeed.Level6, false)]
    [InlineData(HeifEncodingSpeed.Level6, true)]
    [InlineData(HeifEncodingSpeed.Level9, false)]
    public void Av1AnimationWithImageQualityTuningRoundTrips(HeifEncodingSpeed speed, bool withAlpha)
    {
        // The image tune changes the speed features and biases the mode search of an animation toward intra prediction.
        using Image<Rgba32> image = new(64, 48);
        for (int frameIndex = 0; frameIndex < 5; frameIndex++)
        {
            ImageFrame<Rgba32> frame = frameIndex == 0 ? image.Frames.RootFrame : image.Frames.CreateFrame();
            for (int y = 0; y < image.Height; y++)
            {
                Span<Rgba32> row = frame.PixelBuffer.DangerousGetRowSpan(y);
                for (int x = 0; x < image.Width; x++)
                {
                    int value = (2 * (x + (3 * frameIndex))) + y;
                    byte alpha = withAlpha ? (byte)(255 - (2 * x)) : (byte)255;
                    row[x] = new Rgba32((byte)value, (byte)(255 - value), (byte)(value / 2), alpha);
                }
            }
        }

        using MemoryStream stream = new();
        image.Save(stream, new HeifEncoder { Quality = 90, AlphaQuality = 90, Speed = speed, Tuning = HeifTuning.ImageQuality });

        // Only the image tune turns on the quantization matrices of an animation.
        byte[] file = stream.ToArray();
        HeifSequenceSample first = ParseSequence(file).ColorTrack.Samples[0];
        using (Av1Decoder decoder = new(Configuration.Default))
        {
            decoder.DecodePayload(file.AsSpan((int)first.Offset, first.Length).ToArray(), null, null, null, false, out _);
            Assert.True(decoder.FrameHeader.QuantizationParameters.IsUsingQMatrix);
        }

        stream.Position = 0;
        using Image<Rgba32> decoded = Image.Load<Rgba32>(stream);

        Assert.Equal(image.Frames.Count, decoded.Frames.Count);
        for (int i = 0; i < image.Frames.Count; i++)
        {
            using Image<Rgba32> expected = image.Frames.CloneFrame(i);
            using Image<Rgba32> actual = decoded.Frames.CloneFrame(i);
            GetLossyComparer(90).VerifySimilarity(expected, actual);
        }
    }

    [Fact]
    public void Av1AnimationWithComplexityAdaptiveQuantizationRoundTrips()
    {
        // Under a bit budget the key frame of an animation without alpha has a target rate, so its blocks fall in
        // complexity segments with lower quantizers than the frame. The constrained-quality mode keeps the full
        // quantizer range, so the segments have room below the frame quantizer.
        using Image<Rgb24> image = new(96, 64);
        for (int frameIndex = 0; frameIndex < 5; frameIndex++)
        {
            ImageFrame<Rgb24> frame = frameIndex == 0 ? image.Frames.RootFrame : image.Frames.CreateFrame();
            for (int y = 0; y < image.Height; y++)
            {
                Span<Rgb24> row = frame.PixelBuffer.DangerousGetRowSpan(y);
                for (int x = 0; x < image.Width; x++)
                {
                    // Flat left half, detailed right half, so the blocks need different rates.
                    int value = x < 48 ? 96 + frameIndex : (((x + (3 * frameIndex)) * 37) ^ (y * 23)) & 0xFF;
                    row[x] = new Rgb24((byte)value, (byte)(255 - value), (byte)(value / 2));
                }
            }
        }

        using MemoryStream stream = new();
        image.Save(
            stream,
            new HeifEncoder
            {
                Quality = 80,
                Speed = HeifEncodingSpeed.Level6,
                RateControl = HeifRateControl.ConstrainedQuality,
                AdaptiveQuantization = HeifAdaptiveQuantization.Complexity
            });

        byte[] file = stream.ToArray();
        HeifSequenceSample first = ParseSequence(file).ColorTrack.Samples[0];
        using (Av1Decoder decoder = new(Configuration.Default))
        {
            decoder.DecodePayload(file.AsSpan((int)first.Offset, first.Length).ToArray(), null, null, null, false, out _);
            ObuSegmentationParameters segmentation = decoder.FrameHeader.SegmentationParameters;
            Assert.True(segmentation.Enabled);

            // The neutral segment 3 keeps the frame quantizer, and the segments that need more bits get a lower one.
            int[] deltas = new int[5];
            for (int segment = 0; segment < deltas.Length; segment++)
            {
                deltas[segment] = segmentation.GetFeatureData(segment, (int)ObuSegmentationLevelFeature.AlternativeQuantizer);
            }

            // Complexity coding uses five segments, where variance coding uses eight. The rate factors fall from segment 0 to segment 4, so the quantizer
            // deltas rise: segments 0 to 2 get more bits than the frame and segment 4 fewer.
            Assert.Equal(4, segmentation.LastActiveSegmentId);
            Assert.Equal(0, deltas[3]);
            Assert.True(deltas[0] <= deltas[1] && deltas[1] <= deltas[2] && deltas[2] <= 0);
            Assert.True(deltas[4] >= 0);
            Assert.Contains(deltas, delta => delta < 0);
        }

        stream.Position = 0;
        using Image<Rgb24> decoded = Image.Load<Rgb24>(stream);
        Assert.Equal(image.Frames.Count, decoded.Frames.Count);
        for (int i = 0; i < image.Frames.Count; i++)
        {
            using Image<Rgb24> expected = image.Frames.CloneFrame(i);
            using Image<Rgb24> actual = decoded.Frames.CloneFrame(i);
            GetLossyComparer(80).VerifySimilarity(expected, actual);
        }
    }

    [Fact]
    public void Av1AnimationWithVarianceAdaptiveQuantizationRoundTrips()
    {
        // An animation without alpha looks ahead, so its key frame places each block in one of eight variance segments,
        // each with its own quantizer.
        using Image<Rgb24> image = new(96, 64);
        for (int frameIndex = 0; frameIndex < 5; frameIndex++)
        {
            ImageFrame<Rgb24> frame = frameIndex == 0 ? image.Frames.RootFrame : image.Frames.CreateFrame();
            for (int y = 0; y < image.Height; y++)
            {
                Span<Rgb24> row = frame.PixelBuffer.DangerousGetRowSpan(y);
                for (int x = 0; x < image.Width; x++)
                {
                    // Flat left half, detailed right half, so the blocks fall in different segments.
                    int value = x < 48 ? 96 + frameIndex : (((x + (3 * frameIndex)) * 37) ^ (y * 23)) & 0xFF;
                    row[x] = new Rgb24((byte)value, (byte)(255 - value), (byte)(value / 2));
                }
            }
        }

        using MemoryStream stream = new();
        image.Save(stream, new HeifEncoder { Quality = 80, Speed = HeifEncodingSpeed.Level6, AdaptiveQuantization = HeifAdaptiveQuantization.Variance });

        byte[] file = stream.ToArray();
        HeifSequenceSample first = ParseSequence(file).ColorTrack.Samples[0];
        using (Av1Decoder decoder = new(Configuration.Default))
        {
            decoder.DecodePayload(file.AsSpan((int)first.Offset, first.Length).ToArray(), null, null, null, false, out _);
            ObuSegmentationParameters segmentation = decoder.FrameHeader.SegmentationParameters;
            Assert.True(segmentation.Enabled);
            Assert.Equal(7, segmentation.LastActiveSegmentId);
            Assert.NotEqual(
                segmentation.GetFeatureData(0, (int)ObuSegmentationLevelFeature.AlternativeQuantizer),
                segmentation.GetFeatureData(7, (int)ObuSegmentationLevelFeature.AlternativeQuantizer));
        }

        stream.Position = 0;
        using Image<Rgb24> decoded = Image.Load<Rgb24>(stream);
        Assert.Equal(image.Frames.Count, decoded.Frames.Count);
        for (int i = 0; i < image.Frames.Count; i++)
        {
            using Image<Rgb24> expected = image.Frames.CloneFrame(i);
            using Image<Rgb24> actual = decoded.Frames.CloneFrame(i);
            GetLossyComparer(80).VerifySimilarity(expected, actual);
        }
    }

    [Theory]
    [InlineData(HeifTuning.Psnr, true, 2)]
    [InlineData(HeifTuning.Psnr, null, 0)]
    [InlineData(HeifTuning.ImageQuality, false, 0)]
    [InlineData(HeifTuning.Ssimulacra2, null, -20)]
    [InlineData(HeifTuning.ImageQuality, null, -16)]
    public void Av1SeparateChromaQualitySetsTheChromaQuantizerOffset(HeifTuning tuning, bool? separate, int expectedDelta)
    {
        // Other tunes give chroma a small fixed offset, and turning it off keeps chroma at the luma quantizer. The image
        // and SSIMULACRA 2 tunes give 4:2:0 chroma a finer quantizer, which reaches its limit at a low quality.
        using Image<Rgb24> image = new(32, 32, new Rgb24(90, 140, 200));
        using MemoryStream stream = new();
        image.Save(
            stream,
            new HeifEncoder
            {
                Quality = 20,
                Tuning = tuning,
                SeparateChromaQuality = separate,
                ChromaSubsampling = HeifChromaSubsampling.Yuv420
            });

        using Av1Decoder decoder = new(Configuration.Default);
        using Av1FrameBuffer<byte> decoded = decoder.DecodeFrameBuffer(GetItemPayload(stream.ToArray(), 1), null, null, out _, layeredImageIndex: null);
        ObuQuantizationParameters quantization = decoder.FrameHeader!.QuantizationParameters;
        Assert.Equal(expectedDelta, quantization.DeltaQDc[(int)Av1Plane.U]);
        Assert.Equal(expectedDelta, quantization.DeltaQAc[(int)Av1Plane.V]);
    }

    [Theory]
    [InlineData(HeifRateControl.ConstantQuality, HeifEncodingSpeed.Level6)]
    [InlineData(HeifRateControl.ConstrainedQuality, HeifEncodingSpeed.Level6)]
    [InlineData(HeifRateControl.VariableBitRate, HeifEncodingSpeed.Level6)]
    [InlineData(HeifRateControl.ConstantBitRate, HeifEncodingSpeed.Level6)]
    [InlineData(HeifRateControl.ConstantQuality, HeifEncodingSpeed.Level8)]
    [InlineData(HeifRateControl.ConstrainedQuality, HeifEncodingSpeed.Level8)]
    [InlineData(HeifRateControl.VariableBitRate, HeifEncodingSpeed.Level8)]
    public void Av1AnimationInEachRateControlModeRoundTrips(HeifRateControl rateControl, HeifEncodingSpeed speed)
    {
        // Speed 6 codes through the lookahead, speed 8 in real time. Every mode keeps the frames close to the source,
        // and the bit-rate modes keep every coded frame within four quantizer steps of the requested one.
        using Image<Rgb24> image = new(96, 64);
        for (int frameIndex = 0; frameIndex < 4; frameIndex++)
        {
            ImageFrame<Rgb24> frame = frameIndex == 0 ? image.Frames.RootFrame : image.Frames.CreateFrame();
            for (int y = 0; y < image.Height; y++)
            {
                Span<Rgb24> row = frame.PixelBuffer.DangerousGetRowSpan(y);
                for (int x = 0; x < image.Width; x++)
                {
                    int value = ((x + frameIndex) * 3) + (y * 2);
                    row[x] = new Rgb24((byte)value, (byte)(255 - value), (byte)(value / 2));
                }
            }
        }

        using MemoryStream stream = new();
        image.Save(stream, new HeifEncoder { Quality = 80, Speed = speed, RateControl = rateControl });

        if (rateControl is HeifRateControl.VariableBitRate or HeifRateControl.ConstantBitRate)
        {
            byte[] file = stream.ToArray();
            int quantizer = HeifEncoderCore.GetAv1Quantizer(80, imageTune: false);
            using Av1Decoder decoder = new(Configuration.Default);
            foreach (HeifSequenceSample sample in ParseSequence(file).ColorTrack.Samples)
            {
                decoder.DecodePayload(file.AsSpan((int)sample.Offset, sample.Length).ToArray(), null, null, null, false, out _);
                if (!decoder.FrameHeader!.ShowExistingFrame)
                {
                    Assert.InRange(
                        decoder.FrameHeader.QuantizationParameters.BaseQIndex,
                        Av1QuantizationLookup.GetQIndex(quantizer - 4),
                        Av1QuantizationLookup.GetQIndex(quantizer + 4));
                }
            }
        }

        stream.Position = 0;
        using Image<Rgb24> decoded = Image.Load<Rgb24>(stream);
        Assert.Equal(image.Frames.Count, decoded.Frames.Count);
        for (int i = 0; i < image.Frames.Count; i++)
        {
            using Image<Rgb24> expected = image.Frames.CloneFrame(i);
            using Image<Rgb24> actual = decoded.Frames.CloneFrame(i);
            GetLossyComparer(80).VerifySimilarity(expected, actual);
        }
    }

    [Fact]
    public void Av1LayeredImageUnderABitBudgetKeepsEachLayerNearItsQuality()
    {
        // Without fixed quantizers each layer codes within four quantizer steps of its own quality.
        using Image<Rgb24> image = new(64, 48);
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                int value = ((x * 3) + (y * 2)) & 0xFF;
                image[x, y] = new Rgb24((byte)value, (byte)(255 - value), (byte)(value / 2));
            }
        }

        int[] qualities = [10, 40, 80];
        HeifEncoder encoder = new()
        {
            Speed = HeifEncodingSpeed.Level6,
            Tuning = HeifTuning.Ssim,
            RateControl = HeifRateControl.VariableBitRate,
            Layers = [new HeifLayer { Quality = qualities[0] }, new HeifLayer { Quality = qualities[1] }, new HeifLayer { Quality = qualities[2] }]
        };

        using MemoryStream stream = new();
        image.Save(stream, encoder);
        byte[] file = stream.ToArray();
        int[] qIndices = DecodeLayerQIndices(file, GetItemExtents(file, 1));
        for (int layer = 0; layer < qualities.Length; layer++)
        {
            int quantizer = HeifEncoderCore.GetAv1Quantizer(qualities[layer], imageTune: false);
            Assert.InRange(qIndices[layer], Av1QuantizationLookup.GetQIndex(quantizer - 4), Av1QuantizationLookup.GetQIndex(quantizer + 4));
        }
    }

    [Theory]
    [InlineData(HeifEncodingSpeed.Level6)]
    [InlineData(HeifEncodingSpeed.Level9)]
    public void Av1LosslessAnimationRoundTripsWithInterFrames(HeifEncodingSpeed speed)
    {
        // Speed 6 codes through the lookahead and speed 9 in real time. Frames after the first predict from earlier
        // frames and still decode exactly.
        using Image<Rgb24> image = new(48, 32);
        for (int frameIndex = 0; frameIndex < 4; frameIndex++)
        {
            ImageFrame<Rgb24> frame = frameIndex == 0 ? image.Frames.RootFrame : image.Frames.CreateFrame();
            for (int y = 0; y < image.Height; y++)
            {
                Span<Rgb24> row = frame.PixelBuffer.DangerousGetRowSpan(y);
                for (int x = 0; x < image.Width; x++)
                {
                    int value = ((x + frameIndex) * 5) + (y * 3);
                    row[x] = new Rgb24((byte)value, (byte)(255 - value), (byte)(value / 2));
                }
            }
        }

        using MemoryStream stream = new();
        image.Save(stream, new HeifEncoder { Lossless = true, Speed = speed });

        byte[] file = stream.ToArray();
        HeifSequenceSample[] samples = ParseSequence(file).ColorTrack.Samples;
        Assert.Equal(image.Frames.Count, samples.Length);
        Assert.False(samples[^1].IsSync);

        stream.Position = 0;
        using Image<Rgb24> decoded = Image.Load<Rgb24>(stream);
        Assert.Equal(image.Frames.Count, decoded.Frames.Count);
        Assert.Empty(ImageComparer.Exact.CompareImages(image, decoded));
    }

    [Theory]
    [InlineData(HeifEncodingSpeed.Level6)]
    [InlineData(HeifEncodingSpeed.Level9)]
    public void Av1LosslessAnimationWithAlphaRoundTripsWithInterFrames(HeifEncodingSpeed speed)
    {
        // The alpha track predicts its later frames from earlier ones as the color track does, and both decode exactly.
        using Image<Rgba32> image = new(48, 32);
        for (int frameIndex = 0; frameIndex < 4; frameIndex++)
        {
            ImageFrame<Rgba32> frame = frameIndex == 0 ? image.Frames.RootFrame : image.Frames.CreateFrame();
            for (int y = 0; y < image.Height; y++)
            {
                Span<Rgba32> row = frame.PixelBuffer.DangerousGetRowSpan(y);
                for (int x = 0; x < image.Width; x++)
                {
                    int value = ((x + frameIndex) * 5) + (y * 3);
                    byte alpha = (byte)(((x + frameIndex) * 7) ^ (y * 11));
                    row[x] = new Rgba32((byte)value, (byte)(255 - value), (byte)(value / 2), alpha);
                }
            }
        }

        using MemoryStream stream = new();
        image.Save(stream, new HeifEncoder { Lossless = true, Speed = speed });

        byte[] file = stream.ToArray();
        HeifSequence sequence = ParseSequence(file);
        Assert.False(sequence.ColorTrack.Samples[^1].IsSync);
        Assert.False(sequence.AlphaTrack!.Samples[^1].IsSync);

        stream.Position = 0;
        using Image<Rgba32> decoded = Image.Load<Rgba32>(stream);
        Assert.Equal(image.Frames.Count, decoded.Frames.Count);
        Assert.Empty(ImageComparer.Exact.CompareImages(image, decoded));
    }

    [Theory]
    [InlineData(HeifEncodingSpeed.Level6)]
    [InlineData(HeifEncodingSpeed.Level9)]
    public void Av1LosslessGrayAnimationRoundTripsWithInterFrames(HeifEncodingSpeed speed)
    {
        // A gray animation codes one plane, which predicts across frames and decodes exactly.
        using Image<L8> image = new(48, 32);
        for (int frameIndex = 0; frameIndex < 4; frameIndex++)
        {
            ImageFrame<L8> frame = frameIndex == 0 ? image.Frames.RootFrame : image.Frames.CreateFrame();
            for (int y = 0; y < image.Height; y++)
            {
                Span<L8> row = frame.PixelBuffer.DangerousGetRowSpan(y);
                for (int x = 0; x < image.Width; x++)
                {
                    row[x] = new L8((byte)(((x + frameIndex) * 5) + (y * 3)));
                }
            }
        }

        using MemoryStream stream = new();
        image.Save(stream, new HeifEncoder { Lossless = true, Speed = speed });

        byte[] file = stream.ToArray();
        Assert.False(ParseSequence(file).ColorTrack.Samples[^1].IsSync);

        stream.Position = 0;
        using Image<L8> decoded = Image.Load<L8>(stream);
        Assert.Equal(image.Frames.Count, decoded.Frames.Count);
        Assert.Empty(ImageComparer.Exact.CompareImages(image, decoded));
    }

    [Theory]
    [InlineData(HeifRateControl.ConstantQuality)]
    [InlineData(HeifRateControl.ConstrainedQuality)]
    [InlineData(HeifRateControl.VariableBitRate)]
    [InlineData(HeifRateControl.ConstantBitRate)]
    public void Av1LosslessStillStaysLosslessInEveryRateControlMode(HeifRateControl rateControl)
    {
        // A lossless image keeps quantizer zero whatever the rate control would choose.
        using Image<Rgb24> image = new(48, 32);
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                int value = ((x * 37) ^ (y * 23)) & 0xFF;
                image[x, y] = new Rgb24((byte)value, (byte)(255 - value), (byte)(value / 2));
            }
        }

        using MemoryStream stream = new();
        image.Save(stream, new HeifEncoder { Lossless = true, RateControl = rateControl });

        using Av1Decoder decoder = new(Configuration.Default);
        using Av1FrameBuffer<byte> decoded = decoder.DecodeFrameBuffer(GetItemPayload(stream.ToArray(), 1), null, null, out _, layeredImageIndex: null);
        Assert.Equal(0, decoder.FrameHeader!.QuantizationParameters.BaseQIndex);
        Assert.True(decoder.FrameHeader.CodedLossless);
    }

    [Theory]
    [InlineData(HeifChromaSubsampling.Yuv420)]
    [InlineData(HeifChromaSubsampling.Yuv422)]
    public void Av1LosslessWithSubsampledChromaKeepsADecodableMatrix(HeifChromaSubsampling chromaSubsampling)
    {
        // The identity matrix needs 4:4:4 sampling, so subsampled lossless color keeps a matrix the decoder accepts.
        using Image<Rgb24> image = new(48, 32);
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                int value = ((x * 37) ^ (y * 23)) & 0xFF;
                image[x, y] = new Rgb24((byte)value, (byte)(255 - value), (byte)(value / 2));
            }
        }

        using MemoryStream stream = new();
        image.Save(stream, new HeifEncoder { Lossless = true, ChromaSubsampling = chromaSubsampling });

        using Av1Decoder decoder = new(Configuration.Default);
        using Av1FrameBuffer<byte> decoded = decoder.DecodeFrameBuffer(GetItemPayload(stream.ToArray(), 1), null, null, out _, layeredImageIndex: null);
        Assert.NotEqual(ObuMatrixCoefficients.Identity, decoder.SequenceHeader!.ColorConfig.MatrixCoefficients);
        Assert.True(decoder.FrameHeader!.CodedLossless);

        stream.Position = 0;
        using Image<Rgb24> loaded = Image.Load<Rgb24>(stream);
        Assert.Equal(image.Size, loaded.Size);
    }

    [Fact]
    public void Av1RealtimeAnimationWithCyclicRefreshRoundTrips()
    {
        // A real-time animation refreshes part of each inter frame in two boosted segments at lower quantizers.
        using Image<Rgb24> image = new(96, 64);
        for (int frameIndex = 0; frameIndex < 4; frameIndex++)
        {
            ImageFrame<Rgb24> frame = frameIndex == 0 ? image.Frames.RootFrame : image.Frames.CreateFrame();
            for (int y = 0; y < image.Height; y++)
            {
                Span<Rgb24> row = frame.PixelBuffer.DangerousGetRowSpan(y);
                for (int x = 0; x < image.Width; x++)
                {
                    int value = ((x + frameIndex) * 3) + (y * 2);
                    row[x] = new Rgb24((byte)value, (byte)(255 - value), (byte)(value / 2));
                }
            }
        }

        using MemoryStream stream = new();
        image.Save(stream, new HeifEncoder { Quality = 80, Speed = HeifEncodingSpeed.Level8, AdaptiveQuantization = HeifAdaptiveQuantization.CyclicRefresh });

        byte[] file = stream.ToArray();
        HeifSequenceSample[] samples = ParseSequence(file).ColorTrack.Samples;
        using (Av1Decoder decoder = new(Configuration.Default))
        {
            decoder.DecodePayload(file.AsSpan((int)samples[0].Offset, samples[0].Length).ToArray(), null, null, null, false, out _);
            Assert.False(decoder.FrameHeader.SegmentationParameters.Enabled);

            decoder.DecodePayload(file.AsSpan((int)samples[1].Offset, samples[1].Length).ToArray(), null, null, null, false, out _);
            ObuSegmentationParameters segmentation = decoder.FrameHeader.SegmentationParameters;
            Assert.True(segmentation.Enabled);
            Assert.Equal(2, segmentation.LastActiveSegmentId);
            Assert.True(segmentation.GetFeatureData(1, (int)ObuSegmentationLevelFeature.AlternativeQuantizer) < 0);
            Assert.True(
                segmentation.GetFeatureData(2, (int)ObuSegmentationLevelFeature.AlternativeQuantizer) <=
                segmentation.GetFeatureData(1, (int)ObuSegmentationLevelFeature.AlternativeQuantizer));
        }

        stream.Position = 0;
        using Image<Rgb24> decoded = Image.Load<Rgb24>(stream);
        Assert.Equal(image.Frames.Count, decoded.Frames.Count);
        for (int i = 0; i < image.Frames.Count; i++)
        {
            using Image<Rgb24> expected = image.Frames.CloneFrame(i);
            using Image<Rgb24> actual = decoded.Frames.CloneFrame(i);
            GetLossyComparer(80).VerifySimilarity(expected, actual);
        }
    }

    [Theory]
    [InlineData(HeifEncodingSpeed.Level6, false)]
    [InlineData(HeifEncodingSpeed.Level6, true)]
    [InlineData(HeifEncodingSpeed.Level8, true)]
    public void Av1LayeredImageStoresEachLayerAndRoundTrips(HeifEncodingSpeed speed, bool withAlpha)
    {
        // Three layers of rising quality. The first alpha layer has its own quality, and the later ones keep the alpha
        // quality of the encoder.
        using Image<Rgba32> image = new(96, 64);
        for (int y = 0; y < image.Height; y++)
        {
            Span<Rgba32> row = image.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(y);
            for (int x = 0; x < image.Width; x++)
            {
                int value = ((x * 3) + (y * 2)) & 0xFF;
                row[x] = new Rgba32((byte)value, (byte)(255 - value), (byte)(value / 2), (byte)(withAlpha ? 255 - (y * 3) : 255));
            }
        }

        HeifEncoder encoder = new()
        {
            Speed = speed,
            Layers = [new HeifLayer { Quality = 10, AlphaQuality = 30 }, new HeifLayer { Quality = 40 }, new HeifLayer { Quality = 80 }]
        };

        using MemoryStream stream = new();
        if (withAlpha)
        {
            image.Save(stream, encoder);
        }
        else
        {
            using Image<Rgb24> opaque = image.CloneAs<Rgb24>();
            opaque.Save(stream, encoder);
        }

        byte[] file = stream.ToArray();
        (int Offset, int Length)[] color = GetItemExtents(file, 1);
        Assert.Equal(3, color.Length);
        if (withAlpha)
        {
            // Each alpha layer precedes the same color layer.
            (int Offset, int Length)[] alpha = GetItemExtents(file, 2);
            Assert.Equal(3, alpha.Length);
            for (int layer = 0; layer < 3; layer++)
            {
                Assert.Equal(alpha[layer].Offset + alpha[layer].Length, color[layer].Offset);
                if (layer < 2)
                {
                    Assert.Equal(color[layer].Offset + color[layer].Length, alpha[layer + 1].Offset);
                }
            }

            // In constant-quality coding the first alpha layer codes at its own quality and the others at the alpha
            // quality of the encoder, which follows its quality of 60.
            if (speed < HeifEncodingSpeed.Level7)
            {
                int[] alphaQIndices = DecodeLayerQIndices(file, alpha);
                Assert.Equal(
                    [
                        HeifEncoderCore.GetAv1QuantizerIndex(30, imageTune: false),
                        HeifEncoderCore.GetAv1QuantizerIndex(60, imageTune: false),
                        HeifEncoderCore.GetAv1QuantizerIndex(60, imageTune: false),
                    ],
                    alphaQIndices);
            }
        }
        else
        {
            Assert.Equal(color[0].Offset + color[0].Length, color[1].Offset);
            Assert.Equal(color[1].Offset + color[1].Length, color[2].Offset);
        }

        // The layer index of the color item gives the size of each layer but the last.
        ReadOnlySpan<byte> properties = GetMetadataChild(file, Heif4CharCode.Iprp);
        int indexOffset = properties.IndexOf("a1lx"u8);
        Assert.True(indexOffset > 0);
        Assert.Equal(0, properties[indexOffset + 4]);
        Assert.Equal(color[0].Length, BinaryPrimitives.ReadUInt16BigEndian(properties[(indexOffset + 5)..]));
        Assert.Equal(color[1].Length, BinaryPrimitives.ReadUInt16BigEndian(properties[(indexOffset + 7)..]));
        Assert.Equal(0, BinaryPrimitives.ReadUInt16BigEndian(properties[(indexOffset + 9)..]));

        // In constant-quality coding each layer codes at the quantizer of its own quality. Real-time coding narrows
        // the range of each layer to four steps around that quantizer, so the quantizers still fall.
        int[] colorQIndices = DecodeLayerQIndices(file, color);
        if (speed < HeifEncodingSpeed.Level7)
        {
            Assert.Equal(
                [
                    HeifEncoderCore.GetAv1QuantizerIndex(10, imageTune: true),
                    HeifEncoderCore.GetAv1QuantizerIndex(40, imageTune: true),
                    HeifEncoderCore.GetAv1QuantizerIndex(80, imageTune: true)
                ],
                colorQIndices);
        }
        else
        {
            Assert.True(colorQIndices[1] < colorQIndices[0]);
            Assert.True(colorQIndices[2] < colorQIndices[1]);
        }

        stream.Position = 0;
        using Image<Rgba32> decoded = Image.Load<Rgba32>(stream);
        GetLossyComparer(80).VerifySimilarity(image, decoded);
    }

    [Fact]
    public void Av1LayersRejectAnInvalidListAndUnsupportedImages()
    {
        Assert.Throws<ArgumentException>(() => new HeifEncoder { Layers = [new HeifLayer()] });
        Assert.Throws<ArgumentException>(() => new HeifEncoder { Layers = [new(), new(), new(), new(), new()] });
        Assert.Throws<ArgumentException>(() => new HeifEncoder { Layers = [new HeifLayer(), null!] });
        Assert.Throws<ArgumentException>(() => new HeifLayer { Quality = 101 });
        Assert.Throws<ArgumentException>(() => new HeifLayer { AlphaQuality = -1 });

        HeifEncoder layered = new() { Layers = [new HeifLayer { Quality = 20 }, new HeifLayer()] };
        using Image<Rgb24> animation = new(16, 16);
        animation.Frames.CreateFrame();
        using MemoryStream stream = new();
        Assert.Throws<NotSupportedException>(() => animation.Save(stream, layered));

        using Image<Rgb24> still = new(16, 16);
        Assert.Throws<NotSupportedException>(() => still.Save(stream, new HeifEncoder { Lossless = true, Layers = layered.Layers }));

        // A scale must be defined, a layer must be at least half the size of the layer before it, and the last layer
        // must have the size of the image.
        Assert.Throws<ArgumentException>(() => new HeifLayer { Scale = (HeifLayerScale)99 });
        Assert.Throws<ArgumentException>(() => new HeifEncoder
        {
            Layers = [new HeifLayer { Scale = HeifLayerScale.Half }, new HeifLayer { Scale = HeifLayerScale.Eighth }, new HeifLayer()]
        });

        Assert.Throws<ArgumentException>(() => new HeifEncoder
        {
            Layers = [new HeifLayer { Scale = HeifLayerScale.Half }, new HeifLayer { Scale = HeifLayerScale.ThreeQuarters }]
        });
    }

    [Theory]
    [InlineData(HeifEncodingSpeed.Level6, HeifBitDepth.Bit8)]
    [InlineData(HeifEncodingSpeed.Level8, HeifBitDepth.Bit8)]
    [InlineData(HeifEncodingSpeed.Level6, HeifBitDepth.Bit10)]
    public void Av1ScaledLayersCodeEachLayerAtItsSize(HeifEncodingSpeed speed, HeifBitDepth bitDepth)
    {
        // The middle layer is smaller than the first, and the last layer has the size of the image.
        using Image<Rgba32> image = new(96, 64);
        for (int y = 0; y < image.Height; y++)
        {
            Span<Rgba32> row = image.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(y);
            for (int x = 0; x < image.Width; x++)
            {
                int value = ((x * 3) + (y * 2)) & 0xFF;
                row[x] = new Rgba32((byte)value, (byte)(255 - value), (byte)(value / 2), (byte)(255 - (y * 3)));
            }
        }

        HeifEncoder encoder = new()
        {
            Speed = speed,
            BitDepth = bitDepth,
            Layers =
            [
                new HeifLayer { Quality = 20, Scale = HeifLayerScale.ThreeQuarters },
                new HeifLayer { Quality = 40, Scale = HeifLayerScale.Half },
                new HeifLayer { Quality = 80 }
            ]
        };

        using MemoryStream stream = new();
        image.Save(stream, encoder);
        byte[] file = stream.ToArray();

        // Every layer of the color and the alpha codes at its own size and renders at the size of the image.
        Size[] sizes = [new(72, 48), new(48, 32), new(96, 64)];
        foreach (ushort itemId in new ushort[] { 1, 2 })
        {
            (int Offset, int Length)[] extents = GetItemExtents(file, itemId);
            Assert.Equal(3, extents.Length);
            using Av1Decoder decoder = new(Configuration.Default);
            for (int layer = 0; layer < extents.Length; layer++)
            {
                decoder.DecodePayload(file.AsSpan(extents[layer].Offset, extents[layer].Length).ToArray(), null, null, null, false, out _);
                ObuFrameHeader frameHeader = decoder.FrameHeader!;
                Assert.Equal(layer, frameHeader.SpatialId);
                Assert.Equal(sizes[layer].Width, frameHeader.FrameSize.FrameWidth);
                Assert.Equal(sizes[layer].Height, frameHeader.FrameSize.FrameHeight);
                Assert.Equal(image.Width, frameHeader.FrameSize.RenderWidth);
                Assert.Equal(image.Height, frameHeader.FrameSize.RenderHeight);
            }
        }

        stream.Position = 0;
        using Image<Rgba32> decoded = Image.Load<Rgba32>(stream);
        GetLossyComparer(80).VerifySimilarity(image, decoded);
    }

    [Theory]
    [InlineData(HeifTuning.ImageQuality)]
    [InlineData(HeifTuning.Ssim)]
    public void Av1LosslessStaysExactWithRequestedTuning(HeifTuning tuning)
    {
        using Image<Rgb24> image = new(40, 24);
        for (int y = 0; y < image.Height; y++)
        {
            Span<Rgb24> row = image.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(y);
            for (int x = 0; x < image.Width; x++)
            {
                int value = ((x * 29) ^ (y * 11)) & 0xFF;
                row[x] = new Rgb24((byte)value, (byte)(255 - value), (byte)(value / 3));
            }
        }

        // An identity matrix keeps RGB exact, and a tune the caller sets applies to lossless coding too.
        image.Metadata.CicpProfile = new CicpProfile(1, 13, 0, true);
        using MemoryStream stream = new();
        image.Save(stream, new HeifEncoder { Lossless = true, Speed = HeifEncodingSpeed.Level9, Tuning = tuning });
        stream.Position = 0;
        using Image<Rgb24> decoded = Image.Load<Rgb24>(stream);

        Assert.Empty(ImageComparer.Exact.CompareImages(image, decoded));
    }

    [Fact]
    public void KeyFrameIntervalRejectsValuesBelowOne()
        => Assert.Throws<ArgumentException>(() => new HeifEncoder { KeyFrameInterval = 0 });

    [Fact]
    public void Av1WritesAuxiliaryAlphaFromSourcePixelType()
    {
        const int width = 16;
        const int height = 8;
        using Image<Rgba32> image = new(width, height);
        for (int row = 0; row < height; row++)
        {
            Span<Rgba32> pixels = image.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(row);
            for (int column = 0; column < width; column++)
            {
                pixels[column] = column < 8
                    ? new Rgba32(40, 80, 120, 0)
                    : new Rgba32(40, 80, 120, 255);
            }
        }

        using MemoryStream stream = new();
        HeifEncoder encoder = new()
        {
            Quality = 75,
            AlphaQuality = 100,
            Speed = HeifEncodingSpeed.Level9,
        };

        image.Save(stream, encoder);
        byte[] file = stream.ToArray();
        Span<byte> colorPayload = GetItemPayload(file, 1);
        Span<byte> alphaPayload = GetItemPayload(file, 2);
        using Av1Decoder colorDecoder = new(Configuration.Default);
        using Av1FrameBuffer<byte> colorImagePlanes = colorDecoder.DecodeFrameBuffer(colorPayload, null, null, out _, layeredImageIndex: null);
        using Image<Rgba32> colorImage = new(Configuration.Default, colorImagePlanes.Width, colorImagePlanes.Height);
        Av1YuvConverter.ConvertToRgb(
            Configuration.Default,
            colorImagePlanes,
            colorImage.Bounds,
            colorImage.Frames.RootFrame.PixelBuffer.GetRegion(colorImage.Bounds),
            colorImage.Size,
            default,
            null,
            null,
            default,
            default,
            false,
            HeifChromaUpsampling.Auto,
            colorImagePlanes.ColorConfig.ColorRange);

        ObuFrameHeader colorFrameHeader = Assert.IsType<ObuFrameHeader>(colorDecoder.FrameHeader);

        // Quality 75 maps to quantizer 19 through the image-tune curve, which is quantizer index 76.
        Assert.Equal(76, colorFrameHeader.QuantizationParameters.BaseQIndex);

        using Av1Decoder alphaDecoder = new(Configuration.Default);
        using Av1FrameBuffer<byte> alphaImagePlanes = alphaDecoder.DecodeFrameBuffer(alphaPayload, null, null, out _, layeredImageIndex: null);
        using Image<L8> alphaImage = new(Configuration.Default, alphaImagePlanes.Width, alphaImagePlanes.Height);
        Av1YuvConverter.ConvertToRgb(
            Configuration.Default,
            alphaImagePlanes,
            alphaImage.Bounds,
            alphaImage.Frames.RootFrame.PixelBuffer.GetRegion(alphaImage.Bounds),
            alphaImage.Size,
            default,
            null,
            null,
            default,
            default,
            false,
            HeifChromaUpsampling.Auto,
            alphaImagePlanes.ColorConfig.ColorRange);

        ObuSequenceHeader alphaSequenceHeader = Assert.IsType<ObuSequenceHeader>(alphaDecoder.SequenceHeader);
        ObuFrameHeader alphaFrameHeader = Assert.IsType<ObuFrameHeader>(alphaDecoder.FrameHeader);
        Assert.True(alphaSequenceHeader.ColorConfig.IsMonochrome);
        Assert.Equal(4, alphaFrameHeader.QuantizationParameters.BaseQIndex);

        stream.Position = 0;
        using Image<Rgba32> decoded = Image.Load<Rgba32>(stream);
        HeifMetadata metadata = decoded.Metadata.GetHeifMetadata();
        Assert.True(metadata.HasAlpha);
        Assert.InRange(decoded[0, 0].A, (byte)0, (byte)8);
        Assert.InRange(decoded[width - 1, 0].A, (byte)247, byte.MaxValue);
    }

    [Theory]
    [InlineData(HeifBitDepth.Bit8, HeifChromaSubsampling.Monochrome, Av1EightBit, Yuv400)]
    [InlineData(HeifBitDepth.Bit10, HeifChromaSubsampling.Yuv420, Av1TenBit, Yuv420)]
    public void Av1ExplicitPrecisionAndSamplingReachPayload(
        HeifBitDepth bitDepth,
        HeifChromaSubsampling chromaSubsampling,
        int expectedAv1BitDepthValue,
        int expectedColorFormatValue)
    {
        Av1BitDepth expectedAv1BitDepth = (Av1BitDepth)expectedAv1BitDepthValue;
        Av1ColorFormat expectedColorFormat = (Av1ColorFormat)expectedColorFormatValue;
        using Image<Rgb24> image = new(8, 8);
        for (int row = 0; row < image.Height; row++)
        {
            Span<Rgb24> pixels = image.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(row);
            for (int column = 0; column < image.Width; column++)
            {
                pixels[column] = new Rgb24(
                    (byte)(column * 29),
                    (byte)(row * 29),
                    (byte)((column + row) * 13));
            }
        }

        image.Metadata.GetHeifMetadata().BitDepth = HeifBitDepth.Bit10;
        using MemoryStream stream = new();
        HeifEncoder encoder = new()
        {
            BitDepth = bitDepth,
            ChromaSubsampling = chromaSubsampling,
            Speed = HeifEncodingSpeed.Level9,
        };

        image.Save(stream, encoder);
        byte[] file = stream.ToArray();
        Span<byte> payload = GetItemPayload(file, 1);
        using Av1Decoder payloadDecoder = new(Configuration.Default);
        using Av1FrameBuffer<byte> payloadImagePlanes = payloadDecoder.DecodeFrameBuffer(payload, null, null, out _, layeredImageIndex: null);
        using Image<Rgb48> payloadImage = new(Configuration.Default, payloadImagePlanes.Width, payloadImagePlanes.Height);
        Av1YuvConverter.ConvertToRgb(
            Configuration.Default,
            payloadImagePlanes,
            payloadImage.Bounds,
            payloadImage.Frames.RootFrame.PixelBuffer.GetRegion(payloadImage.Bounds),
            payloadImage.Size,
            default,
            null,
            null,
            default,
            default,
            false,
            HeifChromaUpsampling.Auto,
            payloadImagePlanes.ColorConfig.ColorRange);

        ObuSequenceHeader sequenceHeader = Assert.IsType<ObuSequenceHeader>(payloadDecoder.SequenceHeader);
        Assert.Equal(expectedAv1BitDepth, sequenceHeader.ColorConfig.BitDepth);
        Assert.Equal(expectedColorFormat, sequenceHeader.ColorConfig.GetColorFormat());
        Assert.Equal(image.Size, payloadImage.Size);

        stream.Position = 0;
        using Image<Rgb48> decoded = Image.Load<Rgb48>(stream);
        HeifMetadata metadata = decoded.Metadata.GetHeifMetadata();
        Assert.Equal(bitDepth, metadata.BitDepth);
        Assert.Equal(chromaSubsampling == HeifChromaSubsampling.Monochrome, metadata.IsMonochrome);
    }

    [Theory]
    [InlineData(256, 128, HeifTileCount.One, HeifTileCount.One)]
    [InlineData(256, 128, HeifTileCount.Two, HeifTileCount.One)]
    [InlineData(256, 128, HeifTileCount.One, HeifTileCount.Two)]
    [InlineData(256, 128, HeifTileCount.Two, HeifTileCount.Two)]
    [InlineData(256, 128, HeifTileCount.SixtyFour, HeifTileCount.SixtyFour)]
    [InlineData(192, 128, HeifTileCount.Four, HeifTileCount.One)]
    public void Av1WritesRequestedTilesLosslessly(int width, int height, HeifTileCount columns, HeifTileCount rows)
    {
        // A luminance source is coded as monochrome, so lossless coding returns every sample exactly.
        using Image<L8> image = new(width, height);
        for (int row = 0; row < image.Height; row++)
        {
            Span<L8> pixels = image.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(row);
            for (int column = 0; column < image.Width; column++)
            {
                pixels[column] = new L8((byte)((column * 7) ^ (row * 11)));
            }
        }

        using MemoryStream stream = new();
        HeifEncoder encoder = new()
        {
            Lossless = true,
            Speed = HeifEncodingSpeed.Level9,
            TileColumns = columns,
            TileRows = rows
        };

        image.Save(stream, encoder);
        Span<byte> payload = GetItemPayload(stream.ToArray(), 1);
        using Av1Decoder payloadDecoder = new(Configuration.Default);
        using Av1FrameBuffer<byte> planes = payloadDecoder.DecodeFrameBuffer(payload, null, null, out _, layeredImageIndex: null);

        // The requested counts are capped at one tile per superblock in each direction.
        ObuSequenceHeader sequenceHeader = Assert.IsType<ObuSequenceHeader>(payloadDecoder.SequenceHeader);
        int superblockSize = sequenceHeader.Use128x128Superblock ? 128 : 64;
        ObuTileGroupHeader tiles = payloadDecoder.FrameHeader.TilesInfo;
        Assert.Equal(Math.Min((int)columns, (width + superblockSize - 1) / superblockSize), tiles.TileColumnCount);
        Assert.Equal(Math.Min((int)rows, (height + superblockSize - 1) / superblockSize), tiles.TileRowCount);

        stream.Position = 0;
        using Image<L8> decoded = Image.Load<L8>(stream);
        ImageComparer.Exact.VerifySimilarity(image, decoded);
    }

    [Theory]
    [InlineData(512, 512, 0, 0)]
    [InlineData(1024, 1024, 1, 1)]
    [InlineData(2048, 512, 0, 2)]
    [InlineData(512, 2048, 2, 0)]
    [InlineData(4096, 4096, 1, 2)]
    [InlineData(4096, 2048, 1, 2)]
    public void AutoTilingMatchesLibavifTileConfiguration(int width, int height, int expectedRowsLog2, int expectedColumnsLog2)
    {
        // Expected values follow the automatic tiling of libavif with a budget of 8 threads.
        (int rowsLog2, int columnsLog2) = HeifEncoderCore.GetAutomaticTileConfiguration(new Size(width, height));

        Assert.Equal(expectedRowsLog2, rowsLog2);
        Assert.Equal(expectedColumnsLog2, columnsLog2);
    }

    [Fact]
    public void Av1UsesMetadataBitDepthWhenOptionIsNull()
    {
        using Image<Rgb24> image = new(8, 8);
        image.Metadata.GetHeifMetadata().BitDepth = HeifBitDepth.Bit10;
        using MemoryStream stream = new();
        HeifEncoder encoder = new()
        {
            ChromaSubsampling = HeifChromaSubsampling.Yuv444,
            Speed = HeifEncodingSpeed.Level9,
        };

        image.Save(stream, encoder);
        byte[] file = stream.ToArray();
        Span<byte> payload = GetItemPayload(file, 1);
        using Av1Decoder payloadDecoder = new(Configuration.Default);
        using Av1FrameBuffer<byte> payloadImagePlanes = payloadDecoder.DecodeFrameBuffer(payload, null, null, out _, layeredImageIndex: null);
        using Image<Rgb48> payloadImage = new(Configuration.Default, payloadImagePlanes.Width, payloadImagePlanes.Height);
        Av1YuvConverter.ConvertToRgb(
            Configuration.Default,
            payloadImagePlanes,
            payloadImage.Bounds,
            payloadImage.Frames.RootFrame.PixelBuffer.GetRegion(payloadImage.Bounds),
            payloadImage.Size,
            default,
            null,
            null,
            default,
            default,
            false,
            HeifChromaUpsampling.Auto,
            payloadImagePlanes.ColorConfig.ColorRange);

        ObuSequenceHeader sequenceHeader = Assert.IsType<ObuSequenceHeader>(payloadDecoder.SequenceHeader);
        Assert.Equal(Av1BitDepth.TenBit, sequenceHeader.ColorConfig.BitDepth);
    }

    [Fact]
    public void Av1PreservesIdentityMatrixColorDescription()
    {
        Av1PreservesIdentityMatrixColorDescriptionCase(HeifBitDepth.Bit10, false, false, false);
        Av1PreservesIdentityMatrixColorDescriptionCase(HeifBitDepth.Bit12, true, true, false);
        Av1PreservesIdentityMatrixColorDescriptionCase(HeifBitDepth.Bit8, false, false, true);
    }

    private static void Av1PreservesIdentityMatrixColorDescriptionCase(
        HeifBitDepth bitDepth,
        bool fullRange,
        bool sequence,
        bool srgb)
    {
        const int Width = 8;
        const int Height = 8;
        using Image<Rgb24> image = new(Width, Height);
        if (sequence)
        {
            image.Frames.AddFrame(image.Frames.RootFrame);
        }

        for (int frameIndex = 0; frameIndex < image.Frames.Count; frameIndex++)
        {
            ImageFrame<Rgb24> frame = image.Frames[frameIndex];
            frame.Metadata.GetHeifMetadata().FrameDelay = new Rational(1, 25);
            for (int y = 0; y < Height; y++)
            {
                Span<Rgb24> row = frame.PixelBuffer.DangerousGetRowSpan(y);
                for (int x = 0; x < Width; x++)
                {
                    row[x] = new Rgb24(
                        (byte)((x * 31) + y + frameIndex),
                        (byte)((y * 29) + x + frameIndex),
                        (byte)((x * 17) + (y * 11) + frameIndex));
                }
            }
        }

        // BT.2020/PQ identity uses explicit range syntax. Only the BT.709/sRGB identity combination
        // infers full range, so its limited-range metadata must be normalized before pixel conversion.
        CicpProfile profile = srgb ? new(1, 13, 0, fullRange) : new(9, 16, 0, fullRange);
        image.Metadata.CicpProfile = profile;
        bool expectedFullRange = fullRange || srgb;
        using MemoryStream stream = new();
        image.Save(stream, new HeifEncoder
        {
            BitDepth = bitDepth,
            ChromaSubsampling = HeifChromaSubsampling.Yuv444,
            Lossless = true,
            Speed = HeifEncodingSpeed.Level9,
        });

        Assert.Same(profile, image.Metadata.CicpProfile);
        Assert.Equal(fullRange, profile.FullRange);
        byte[] file = stream.ToArray();
        using Av1Decoder sampleDecoder = new(Configuration.Default);
        using Av1FrameBuffer<byte> samplePlanes = sampleDecoder.DecodeFrameBuffer(GetItemPayload(file, 1), null, null, out _, layeredImageIndex: null);
        using Image<Rgb24> sample = new(Configuration.Default, samplePlanes.Width, samplePlanes.Height);
        Av1YuvConverter.ConvertToRgb(
            Configuration.Default,
            samplePlanes,
            sample.Bounds,
            sample.Frames.RootFrame.PixelBuffer.GetRegion(sample.Bounds),
            sample.Size,
            default,
            null,
            null,
            default,
            default,
            false,
            HeifChromaUpsampling.Auto,
            samplePlanes.ColorConfig.ColorRange);

        ObuSequenceHeader header = Assert.IsType<ObuSequenceHeader>(sampleDecoder.SequenceHeader);
        Assert.Equal(ObuMatrixCoefficients.Identity, header.ColorConfig.MatrixCoefficients);
        Assert.Equal((byte)profile.ColorPrimaries, (byte)header.ColorConfig.ColorPrimaries);
        Assert.Equal((byte)profile.TransferCharacteristics, (byte)header.ColorConfig.TransferCharacteristics);
        Assert.Equal(expectedFullRange, header.ColorConfig.ColorRange);
        Assert.Equal(Av1ColorFormat.Yuv444, header.ColorConfig.GetColorFormat());

        stream.Position = 0;
        DecoderOptions options = new(Configuration.Default) { ColorProfileHandling = ColorProfileHandling.Preserve };
        using Image<Rgb24> decoded = Image.Load<Rgb24>(options, stream);
        CicpProfile decodedProfile = Assert.IsType<CicpProfile>(decoded.Metadata.CicpProfile);
        Assert.Equal(profile.ColorPrimaries, decodedProfile.ColorPrimaries);
        Assert.Equal(profile.TransferCharacteristics, decodedProfile.TransferCharacteristics);
        Assert.Equal(CicpMatrixCoefficients.Identity, decodedProfile.MatrixCoefficients);
        Assert.True(decodedProfile.FullRange);
        Assert.Equal(image.Frames.Count, decoded.Frames.Count);
        for (int frameIndex = 0; frameIndex < image.Frames.Count; frameIndex++)
        {
            for (int y = 0; y < Height; y++)
            {
                ReadOnlySpan<Rgb24> expectedRow = image.Frames[frameIndex].PixelBuffer.DangerousGetRowSpan(y);
                ReadOnlySpan<Rgb24> actualRow = decoded.Frames[frameIndex].PixelBuffer.DangerousGetRowSpan(y);
                for (int x = 0; x < Width; x++)
                {
                    // Limited-range conversion rounds onto 219 codes before the lossless codec stage.
                    Assert.InRange((int)actualRow[x].R - expectedRow[x].R, -1, 1);
                    Assert.InRange((int)actualRow[x].G - expectedRow[x].G, -1, 1);
                    Assert.InRange((int)actualRow[x].B - expectedRow[x].B, -1, 1);
                }
            }
        }
    }

    [Theory]
    [InlineData(CicpMatrixCoefficients.Identity, HeifChromaSubsampling.Yuv420)]
    [InlineData(CicpMatrixCoefficients.YCgCoRe, HeifChromaSubsampling.Yuv422)]
    public void Av1SanitizesIncompatibleMatrixWithoutMutatingSourceMetadata(
        CicpMatrixCoefficients matrix,
        HeifChromaSubsampling? subsampling)
    {
        using Image<Rgb24> image = new(8, 8, new Rgb24(32, 96, 192));
        CicpProfile sourceProfile = new(1, 13, (byte)matrix, false);
        image.Metadata.CicpProfile = sourceProfile;
        using MemoryStream stream = new();
        HeifEncoder encoder = new()
        {
            ChromaSubsampling = subsampling,
            Speed = HeifEncodingSpeed.Level9,
        };

        image.Save(stream, encoder);
        Assert.Same(sourceProfile, image.Metadata.CicpProfile);
        Assert.Equal(matrix, sourceProfile.MatrixCoefficients);
        Assert.False(sourceProfile.FullRange);

        stream.Position = 0;
        ImageInfo encoded = Image.Identify(stream);
        CicpProfile encodedProfile = Assert.IsType<CicpProfile>(encoded.Metadata.CicpProfile);
        Assert.Equal(CicpMatrixCoefficients.ItuRBt601_7_525, encodedProfile.MatrixCoefficients);
        Assert.False(encodedProfile.FullRange);

        // A fallback must change the actual encoded conversion as well as its metadata. Compare with the
        // same packed pixels explicitly encoded using that fallback matrix and the requested sampling.
        using Image<Rgb24> explicitConversion = image.Clone();
        explicitConversion.Metadata.CicpProfile = new CicpProfile(1, 13, (byte)CicpMatrixCoefficients.ItuRBt601_7_525, false);
        using MemoryStream expected = new();
        explicitConversion.Save(expected, encoder);
        Assert.Equal(expected.ToArray(), stream.ToArray());
    }

    [Fact]
    public void Av1PreservesIccExifAndXmpMetadata()
    {
        using Image<Rgb24> image = new(8, 8);
        image.Metadata.IccProfile = CompactSrgbV4Profile.Profile;

        ExifProfile generatedExif = new();
        generatedExif.SetValue(ExifTag.Software, "ImageSharp HEIF");
        byte[] exifData = generatedExif.ToByteArray();
        image.Metadata.ExifProfile = generatedExif;

        byte[] xmpData = Encoding.UTF8.GetBytes("<xmp>ImageSharp HEIF</xmp>");
        image.Metadata.XmpProfile = new XmpProfile(xmpData);

        using MemoryStream stream = new();
        HeifEncoder encoder = new()
        {
            Speed = HeifEncodingSpeed.Level9,
        };

        image.Save(stream, encoder);
        byte[] file = stream.ToArray();

        Span<byte> itemInfo = GetMetadataChild(file, Heif4CharCode.Iinf);
        Assert.Equal(3, BinaryPrimitives.ReadUInt16BigEndian(itemInfo[12..]));
        int entryOffset = 14;

        int colorEntryLength = BinaryPrimitives.ReadInt32BigEndian(itemInfo[entryOffset..]);
        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(itemInfo[(entryOffset + 12)..]));
        Assert.Equal(Heif4CharCode.Av01, (Heif4CharCode)BinaryPrimitives.ReadUInt32BigEndian(itemInfo[(entryOffset + 16)..]));
        Assert.Equal([0], itemInfo.Slice(entryOffset + 20, colorEntryLength - 20).ToArray());
        entryOffset += colorEntryLength;

        int exifEntryLength = BinaryPrimitives.ReadInt32BigEndian(itemInfo[entryOffset..]);
        Assert.Equal(2, BinaryPrimitives.ReadUInt16BigEndian(itemInfo[(entryOffset + 12)..]));
        Assert.Equal(Heif4CharCode.Exif, (Heif4CharCode)BinaryPrimitives.ReadUInt32BigEndian(itemInfo[(entryOffset + 16)..]));
        Assert.Equal("Exif\0", Encoding.UTF8.GetString(itemInfo.Slice(entryOffset + 20, exifEntryLength - 20)));
        entryOffset += exifEntryLength;

        int xmpEntryLength = BinaryPrimitives.ReadInt32BigEndian(itemInfo[entryOffset..]);
        Assert.Equal(3, BinaryPrimitives.ReadUInt16BigEndian(itemInfo[(entryOffset + 12)..]));
        Assert.Equal(Heif4CharCode.Mime, (Heif4CharCode)BinaryPrimitives.ReadUInt32BigEndian(itemInfo[(entryOffset + 16)..]));
        Assert.Equal(
            "XMP\0application/rdf+xml\0",
            Encoding.UTF8.GetString(itemInfo.Slice(entryOffset + 20, xmpEntryLength - 20)));

        entryOffset += xmpEntryLength;
        Assert.Equal(itemInfo.Length, entryOffset);

        Span<byte> itemReferences = GetMetadataChild(file, Heif4CharCode.Iref);
        int referenceOffset = 12;
        for (ushort sourceId = 2; sourceId <= 3; sourceId++)
        {
            int referenceLength = BinaryPrimitives.ReadInt32BigEndian(itemReferences[referenceOffset..]);
            Assert.Equal(14, referenceLength);
            Assert.Equal(
                Heif4CharCode.Cdsc,
                (Heif4CharCode)BinaryPrimitives.ReadUInt32BigEndian(itemReferences[(referenceOffset + 4)..]));

            Assert.Equal(sourceId, BinaryPrimitives.ReadUInt16BigEndian(itemReferences[(referenceOffset + 8)..]));
            Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(itemReferences[(referenceOffset + 10)..]));
            Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(itemReferences[(referenceOffset + 12)..]));
            referenceOffset += referenceLength;
        }

        Assert.Equal(itemReferences.Length, referenceOffset);

        Span<byte> encodedExif = GetItemPayload(file, 2);
        Assert.Equal(0U, BinaryPrimitives.ReadUInt32BigEndian(encodedExif));
        Assert.Equal(exifData, encodedExif[4..].ToArray());
        Assert.Equal(xmpData, GetItemPayload(file, 3).ToArray());

        DecoderOptions preserveOptions = new(Configuration.Default) { ColorProfileHandling = ColorProfileHandling.Preserve };
        using Image<Rgb24> decoded = Image.Load<Rgb24>(preserveOptions, file);
        Assert.Equal(
            CompactSrgbV4Profile.Profile.ToByteArray(),
            Assert.IsType<IccProfile>(decoded.Metadata.IccProfile).ToByteArray());

        ExifProfile decodedExif = Assert.IsType<ExifProfile>(decoded.Metadata.ExifProfile);
        Assert.True(decodedExif.TryGetValue(ExifTag.Software, out IExifValue<string> software));
        Assert.Equal("ImageSharp HEIF", software.Value);
        Assert.Equal(xmpData, Assert.IsType<XmpProfile>(decoded.Metadata.XmpProfile).ToByteArray());
    }

    [Fact]
    public void Av1SkipMetadataRetainsIccAndSuppressesExifAndXmp()
    {
        using Image<Rgb24> image = new(8, 8);
        image.Metadata.IccProfile = CompactSrgbV4Profile.Profile;
        ExifProfile exifProfile = new();
        exifProfile.SetValue(ExifTag.Software, "ImageSharp HEIF");
        image.Metadata.ExifProfile = exifProfile;
        image.Metadata.XmpProfile = new XmpProfile(Encoding.UTF8.GetBytes("<xmp>ImageSharp HEIF</xmp>"));

        using MemoryStream stream = new();
        HeifEncoder encoder = new()
        {
            SkipMetadata = true,
            Speed = HeifEncodingSpeed.Level9,
        };

        image.Save(stream, encoder);
        byte[] file = stream.ToArray();
        Span<byte> itemInfo = GetMetadataChild(file, Heif4CharCode.Iinf);
        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(itemInfo[12..]));

        DecoderOptions preserveOptions = new(Configuration.Default) { ColorProfileHandling = ColorProfileHandling.Preserve };
        using Image<Rgb24> decoded = Image.Load<Rgb24>(preserveOptions, file);
        Assert.Equal(CompactSrgbV4Profile.Profile.ToByteArray(), Assert.IsType<IccProfile>(decoded.Metadata.IccProfile).ToByteArray());
        Assert.Null(decoded.Metadata.ExifProfile);
        Assert.Null(decoded.Metadata.XmpProfile);
    }

    [Fact]
    public void Av1WritesStillImageToPrefixedNonSeekableStream()
    {
        using Image<Rgb24> image = new(8, 8);
        using MemoryStream storage = new();
        storage.Write([1, 2, 3, 4]);
        long fileStart = storage.Position;
        using NonSeekableStream destination = new(storage);
        HeifEncoder encoder = new()
        {
            Speed = HeifEncodingSpeed.Level9,
        };

        image.Save(destination, encoder);
        Assert.NotEqual(fileStart, storage.Length);
        storage.Position = fileStart;
        using Image<Rgb24> decoded = Image.Load<Rgb24>(storage);
        Assert.Equal(image.Size, decoded.Size);
    }

    [Fact]
    public void Av1ItemPropertiesWriteRequiredTypesAndEssentialConfiguration()
    {
        ObuSequenceHeader colorHeader = new()
        {
            SequenceProfile = ObuSequenceProfile.Main,
            OperatingPoint = [new ObuOperatingPoint { SequenceLevelIndex = 31 }],
            ColorConfig = new ObuColorConfig
            {
                BitDepth = Av1BitDepth.TenBit,
                SubSamplingX = true,
                SubSamplingY = true
            }
        };

        ObuSequenceHeader alphaHeader = new()
        {
            SequenceProfile = ObuSequenceProfile.Main,
            OperatingPoint = [new ObuOperatingPoint { SequenceLevelIndex = 31 }],
            ColorConfig = new ObuColorConfig
            {
                BitDepth = Av1BitDepth.TenBit,
                IsMonochrome = true,
                SubSamplingX = true,
                SubSamplingY = true
            }
        };

        HeifItem colorItem = new(Heif4CharCode.Av01, 1)
        {
            ChannelBitDepths = [10, 10, 10],
            Av1CodecConfiguration = new Av1CodecConfiguration(colorHeader),
            CicpProfile = new CicpProfile(1, 13, 6, true)
        };

        colorItem.SetExtent(new Size(64, 48));
        HeifItem alphaItem = new(Heif4CharCode.Av01, 2)
        {
            ChannelBitDepths = [10],
            Av1CodecConfiguration = new Av1CodecConfiguration(alphaHeader),
            AuxiliaryType = HeifConstants.AlphaAuxiliaryType
        };

        alphaItem.SetExtent(new Size(64, 48));
        List<HeifItem> items = [colorItem, alphaItem];
        int expectedLength = HeifEncoderCore.GetItemPropertiesBoxLength(items);
        using IMemoryOwner<byte> owner = Configuration.Default.MemoryAllocator.Allocate<byte>(expectedLength);
        Span<byte> propertyBox = owner.Memory.Span[..expectedLength];
        int length = HeifEncoderCore.WriteItemPropertiesBox(propertyBox, 0, items);

        Assert.Equal(length, BinaryPrimitives.ReadInt32BigEndian(propertyBox));
        Assert.Equal(Heif4CharCode.Iprp, (Heif4CharCode)BinaryPrimitives.ReadUInt32BigEndian(propertyBox[4..]));

        const int IpcoOffset = 8;
        int ipcoSize = BinaryPrimitives.ReadInt32BigEndian(propertyBox[IpcoOffset..]);
        Assert.Equal(Heif4CharCode.Ipco, (Heif4CharCode)BinaryPrimitives.ReadUInt32BigEndian(propertyBox[(IpcoOffset + 4)..]));

        Heif4CharCode[] expectedTypes =
        [
            Heif4CharCode.Ispe,
            Heif4CharCode.Pixi,
            Heif4CharCode.Av1C,
            Heif4CharCode.Colr,
            Heif4CharCode.Ispe,
            Heif4CharCode.Pixi,
            Heif4CharCode.Av1C,
            Heif4CharCode.AuxC
        ];

        int propertyOffset = IpcoOffset + 8;
        int ipcoEnd = IpcoOffset + ipcoSize;
        int propertyIndex = 0;
        while (propertyOffset < ipcoEnd)
        {
            int propertySize = BinaryPrimitives.ReadInt32BigEndian(propertyBox[propertyOffset..]);
            Heif4CharCode propertyType = (Heif4CharCode)BinaryPrimitives.ReadUInt32BigEndian(propertyBox[(propertyOffset + 4)..]);
            ReadOnlySpan<byte> payload = propertyBox.Slice(propertyOffset + 8, propertySize - 8);
            Assert.Equal(expectedTypes[propertyIndex], propertyType);
            switch (propertyIndex)
            {
                case 0:
                case 4:
                    Assert.Equal(0, BinaryPrimitives.ReadInt32BigEndian(payload));
                    Assert.Equal(64, BinaryPrimitives.ReadInt32BigEndian(payload[4..]));
                    Assert.Equal(48, BinaryPrimitives.ReadInt32BigEndian(payload[8..]));
                    break;
                case 1:
                    Assert.Equal([0, 0, 0, 0, 3, 10, 10, 10], payload.ToArray());
                    break;
                case 2:
                    Assert.Equal([0x81, 0x1F, 0x4C, 0], payload.ToArray());
                    break;
                case 3:
                    Assert.Equal(Heif4CharCode.Nclx, (Heif4CharCode)BinaryPrimitives.ReadUInt32BigEndian(payload));
                    Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(payload[4..]));
                    Assert.Equal(13, BinaryPrimitives.ReadUInt16BigEndian(payload[6..]));
                    Assert.Equal(6, BinaryPrimitives.ReadUInt16BigEndian(payload[8..]));
                    Assert.Equal(0x80, payload[10]);
                    break;
                case 5:
                    Assert.Equal([0, 0, 0, 0, 1, 10], payload.ToArray());
                    break;
                case 6:
                    Assert.Equal([0x81, 0x1F, 0x5C, 0], payload.ToArray());
                    break;
                case 7:
                    Assert.Equal(0, BinaryPrimitives.ReadInt32BigEndian(payload));
                    Assert.Equal(HeifConstants.AlphaAuxiliaryType, Encoding.UTF8.GetString(payload[4..^1]));
                    Assert.Equal(0, payload[^1]);
                    break;
            }

            propertyOffset += propertySize;
            propertyIndex++;
        }

        Assert.Equal(expectedTypes.Length, propertyIndex);
        Assert.Equal(ipcoEnd, propertyOffset);

        int ipmaOffset = ipcoEnd;
        int ipmaSize = BinaryPrimitives.ReadInt32BigEndian(propertyBox[ipmaOffset..]);
        Assert.Equal(length - ipmaOffset, ipmaSize);
        Assert.Equal(Heif4CharCode.Ipma, (Heif4CharCode)BinaryPrimitives.ReadUInt32BigEndian(propertyBox[(ipmaOffset + 4)..]));
        ReadOnlySpan<byte> ipmaPayload = propertyBox.Slice(ipmaOffset + 8, ipmaSize - 8);
        Assert.Equal(0, BinaryPrimitives.ReadInt32BigEndian(ipmaPayload));
        Assert.Equal(2, BinaryPrimitives.ReadInt32BigEndian(ipmaPayload[4..]));
        Assert.Equal(
            [0, 1, 4, 1, 2, 0x83, 4, 0, 2, 4, 5, 6, 0x87, 8],
            ipmaPayload[8..].ToArray());
    }

    [Fact]
    public void ItemPropertiesUseLargeAssociationsWhenPropertyCountExceedsCompactRange()
    {
        const int ItemCount = 43;
        ObuSequenceHeader sequenceHeader = new()
        {
            SequenceProfile = ObuSequenceProfile.Main,
            OperatingPoint = [new ObuOperatingPoint { SequenceLevelIndex = 31 }],
            ColorConfig = new ObuColorConfig
            {
                BitDepth = Av1BitDepth.EightBit,
                SubSamplingX = true,
                SubSamplingY = true
            }
        };

        Av1CodecConfiguration codecConfiguration = new(sequenceHeader);
        byte[] channelBitDepths = [8, 8, 8];
        List<HeifItem> items = new(ItemCount);
        for (uint itemId = 1; itemId <= ItemCount; itemId++)
        {
            HeifItem item = new(Heif4CharCode.Av01, itemId)
            {
                ChannelBitDepths = channelBitDepths,
                Av1CodecConfiguration = codecConfiguration
            };

            item.SetExtent(new Size(1, 1));
            items.Add(item);
        }

        int expectedLength = HeifEncoderCore.GetItemPropertiesBoxLength(items);
        using IMemoryOwner<byte> owner = Configuration.Default.MemoryAllocator.Allocate<byte>(expectedLength);
        Span<byte> propertyBox = owner.Memory.Span[..expectedLength];
        int length = HeifEncoderCore.WriteItemPropertiesBox(propertyBox, 0, items);
        const int IpcoOffset = 8;
        int ipcoSize = BinaryPrimitives.ReadInt32BigEndian(propertyBox[IpcoOffset..]);
        int ipmaOffset = IpcoOffset + ipcoSize;

        Assert.Equal(1, BinaryPrimitives.ReadInt32BigEndian(propertyBox[(ipmaOffset + 8)..]));
        Assert.Equal(ItemCount, BinaryPrimitives.ReadInt32BigEndian(propertyBox[(ipmaOffset + 12)..]));

        const int AssociationEntrySize = 9;
        int finalEntryOffset = ipmaOffset + 16 + ((ItemCount - 1) * AssociationEntrySize);
        Assert.Equal(ItemCount, BinaryPrimitives.ReadUInt16BigEndian(propertyBox[finalEntryOffset..]));
        Assert.Equal(3, propertyBox[finalEntryOffset + 2]);
        Assert.Equal(127, BinaryPrimitives.ReadUInt16BigEndian(propertyBox[(finalEntryOffset + 3)..]));
        Assert.Equal(128, BinaryPrimitives.ReadUInt16BigEndian(propertyBox[(finalEntryOffset + 5)..]));
        Assert.Equal(0x8081, BinaryPrimitives.ReadUInt16BigEndian(propertyBox[(finalEntryOffset + 7)..]));
    }

    private static Span<byte> GetItemPayload(Span<byte> file, ushort itemId)
    {
        (int Offset, int Length) extent = GetItemExtents(file, itemId)[0];
        return file.Slice(extent.Offset, extent.Length);
    }

    /// <summary>
    /// Decodes the layers of a layered item in order and returns the base quantizer index of each layer. The first
    /// layer is a key frame with three operating points, and each later layer is an inter frame of its own spatial
    /// layer.
    /// </summary>
    /// <param name="file">The encoded file.</param>
    /// <param name="layers">The extent of each layer.</param>
    /// <returns>The base quantizer index of each layer.</returns>
    private static int[] DecodeLayerQIndices(byte[] file, (int Offset, int Length)[] layers)
    {
        using Av1Decoder decoder = new(Configuration.Default);
        int[] qIndices = new int[layers.Length];
        for (int layer = 0; layer < layers.Length; layer++)
        {
            decoder.DecodePayload(file.AsSpan(layers[layer].Offset, layers[layer].Length).ToArray(), null, null, null, false, out _);
            ObuFrameHeader frameHeader = decoder.FrameHeader!;
            Assert.Equal(layer == 0 ? ObuFrameType.KeyFrame : ObuFrameType.InterFrame, frameHeader.FrameType);
            Assert.Equal(layer, frameHeader.SpatialId);
            Assert.Equal(layers.Length, decoder.SequenceHeader!.OperatingPoint.Length);
            qIndices[layer] = frameHeader.QuantizationParameters.BaseQIndex;
        }

        return qIndices;
    }

    /// <summary>
    /// Returns the file offset and length of each extent of an item, in item location order.
    /// </summary>
    /// <param name="file">The encoded file.</param>
    /// <param name="itemId">The item identifier.</param>
    /// <returns>The extents of the item.</returns>
    private static (int Offset, int Length)[] GetItemExtents(Span<byte> file, ushort itemId)
    {
        ReadOnlySpan<byte> location = GetMetadataChild(file, Heif4CharCode.Iloc);
        int offset = 14;
        int itemCount = BinaryPrimitives.ReadUInt16BigEndian(location[offset..]);
        offset += 2;
        for (int itemIndex = 0; itemIndex < itemCount; itemIndex++)
        {
            ushort currentItemId = BinaryPrimitives.ReadUInt16BigEndian(location[offset..]);
            offset += 6;
            int extentCount = BinaryPrimitives.ReadUInt16BigEndian(location[offset..]);
            offset += 2;
            (int Offset, int Length)[] extents = new (int Offset, int Length)[extentCount];
            for (int extentIndex = 0; extentIndex < extentCount; extentIndex++)
            {
                extents[extentIndex] = (
                    checked((int)BinaryPrimitives.ReadUInt64BigEndian(location[offset..])),
                    BinaryPrimitives.ReadInt32BigEndian(location[(offset + 8)..]));

                offset += 12;
            }

            if (currentItemId == itemId)
            {
                return extents;
            }
        }

        throw new InvalidImageContentException($"The encoded file has no location for item {itemId}.");
    }

    private static uint GetItemInfoFlags(Span<byte> file, ushort itemId)
    {
        ReadOnlySpan<byte> itemInformation = GetMetadataChild(file, Heif4CharCode.Iinf);
        int entryOffset = 14;
        while (entryOffset < itemInformation.Length)
        {
            int entrySize = BinaryPrimitives.ReadInt32BigEndian(itemInformation[entryOffset..]);
            ReadOnlySpan<byte> entry = itemInformation.Slice(entryOffset, entrySize);
            ushort currentItemId = BinaryPrimitives.ReadUInt16BigEndian(entry[12..]);
            if (currentItemId == itemId)
            {
                return (uint)((entry[9] << 16) | (entry[10] << 8) | entry[11]);
            }

            entryOffset += entrySize;
        }

        throw new InvalidImageContentException($"The encoded file has no item-information entry for item {itemId}.");
    }

    private static Image<Rgba32> DecodeSingleCellGrid(int width, int height, ObuColorConfig colorConfig)
    {
        using Image<Rgba32> tile = new(width, height, new Rgba32(127, 127, 127));
        using MemoryStream payloadStream = new();
        ObuSequenceHeader header = Av1FrameEncoder.Encode(
            Configuration.Default,
            tile.Frames.RootFrame,
            payloadStream,
            colorConfig,
            qIndex: 0,
            speed: HeifEncodingSpeed.Level9);

        byte[] payload = payloadStream.ToArray();
        HeifItem gridItem = new(Heif4CharCode.Grid, 1);
        gridItem.SetExtent(new Size(width, height));
        HeifItem tileItem = new(Heif4CharCode.Av01, 2)
        {
            Av1CodecConfiguration = new Av1CodecConfiguration(header)
        };

        tileItem.SetExtent(new Size(width, height));
        GridHeifItemDecoder<Rgba32> decoder = new([tileItem], [false], ReadItem);

        byte[] descriptor = new byte[8];
        BinaryPrimitives.WriteUInt16BigEndian(descriptor.AsSpan(4), (ushort)width);
        BinaryPrimitives.WriteUInt16BigEndian(descriptor.AsSpan(6), (ushort)height);
        Image<Rgba32> result = new(width, height);
        try
        {
            decoder.DecodeItemData(
                new DecoderOptions(Configuration.Default),
                HeifChromaUpsampling.Auto,
                gridItem,
                descriptor,
                null,
                null,
                null,
                default,
                default,
                false,
                result.Bounds,
                default,
                () => result.Frames.RootFrame.PixelBuffer.GetRegion(result.Bounds),
                result.Metadata,
                TestContext.Current.CancellationToken);

            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }

        IMemoryOwner<byte> ReadItem(HeifItem item)
        {
            Assert.Equal(tileItem.Id, item.Id);
            IMemoryOwner<byte> owner = Configuration.Default.MemoryAllocator.Allocate<byte>(payload.Length);
            payload.CopyTo(owner.Memory.Span);
            return owner;
        }
    }

    private static Span<byte> GetTopLevelBox(Span<byte> file, Heif4CharCode requestedType)
    {
        int offset = 0;
        while (offset < file.Length)
        {
            int boxSize = BinaryPrimitives.ReadInt32BigEndian(file[offset..]);
            Heif4CharCode boxType = (Heif4CharCode)BinaryPrimitives.ReadUInt32BigEndian(file[(offset + sizeof(uint))..]);
            if (boxType == requestedType)
            {
                return file.Slice(offset, boxSize);
            }

            offset += boxSize;
        }

        throw new InvalidImageContentException($"The encoded file has no {requestedType} top-level box.");
    }

    private static Span<byte> GetMetadataChild(Span<byte> file, Heif4CharCode childType)
    {
        int offset = 0;
        while (offset < file.Length)
        {
            int boxSize = BinaryPrimitives.ReadInt32BigEndian(file[offset..]);
            Heif4CharCode boxType = (Heif4CharCode)BinaryPrimitives.ReadUInt32BigEndian(file[(offset + 4)..]);
            if (boxType == Heif4CharCode.Meta)
            {
                int childOffset = offset + 12;
                int boxEnd = offset + boxSize;
                while (childOffset < boxEnd)
                {
                    int childSize = BinaryPrimitives.ReadInt32BigEndian(file[childOffset..]);
                    Heif4CharCode currentChildType =
                        (Heif4CharCode)BinaryPrimitives.ReadUInt32BigEndian(file[(childOffset + 4)..]);

                    if (currentChildType == childType)
                    {
                        return file.Slice(childOffset, childSize);
                    }

                    childOffset += childSize;
                }
            }

            offset += boxSize;
        }

        throw new InvalidImageContentException($"The encoded file has no {childType} metadata child.");
    }

    /// <summary>
    /// Gets the comparer of a lossy round trip: the tolerance grows as the quality falls.
    /// </summary>
    /// <param name="quality">The encoder quality.</param>
    /// <returns>The comparer.</returns>
    // The bounds allow for the image tune, whose quality curve quantizes more coarsely than the PSNR curve.
    private static ImageComparer GetLossyComparer(int quality)
        => ImageComparer.Tolerant(quality >= 75 ? 0.015F : quality >= 50 ? 0.02F : 0.04F);

    /// <summary>
    /// The time-to-sample box stores each sample duration in a 32-bit field. A longer duration is written as the longest duration that
    /// the field holds. The delays 4294967295/1 and 1/20 second give the timescale 1000, so the first sample duration saturates.
    /// </summary>
    [Fact]
    public void Av1ImageSequence_FrameDelayOutsideField_IsSaturated()
    {
        using Image<Rgb24> image = new(8, 8);
        image.Frames.AddFrame(image.Frames.RootFrame);
        image.Frames.RootFrame.Metadata.GetHeifMetadata().FrameDelay = new Rational(uint.MaxValue, 1);
        image.Frames[1].Metadata.GetHeifMetadata().FrameDelay = new Rational(1, 20);

        using MemoryStream stream = new();
        image.Save(stream, new HeifEncoder { Speed = HeifEncodingSpeed.Level9 });
        stream.Position = 0;
        using Image<Rgb24> decoded = Image.Load<Rgb24>(stream);

        Assert.Equal(new Rational(uint.MaxValue, 1000), decoded.Frames.RootFrame.Metadata.GetHeifMetadata().FrameDelay);
        Assert.Equal(new Rational(1, 20), decoded.Frames[1].Metadata.GetHeifMetadata().FrameDelay);
    }
}
