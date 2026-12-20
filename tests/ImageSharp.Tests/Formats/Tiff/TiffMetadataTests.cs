// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.Formats.Tiff.Constants;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.Metadata.Profiles.Iptc;
using SixLabors.ImageSharp.Metadata.Profiles.Xmp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;
using static SixLabors.ImageSharp.Tests.TestImages.Tiff;

namespace SixLabors.ImageSharp.Tests.Formats.Tiff;

[Trait("Format", "Tiff")]
public class TiffMetadataTests
{
    [Fact]
    public void CieLab_ImageAndFrameMetadataReportLabSamples()
    {
        TiffMetadata image = new()
        {
            BitsPerSample = new TiffBitsPerSample(16, 16, 16),
            BitsPerPixel = TiffBitsPerPixel.Bit48,
            PhotometricInterpretation = TiffPhotometricInterpretation.CieLab
        };

        TiffFrameMetadata frame = new()
        {
            BitsPerSample = image.BitsPerSample,
            BitsPerPixel = image.BitsPerPixel,
            PhotometricInterpretation = image.PhotometricInterpretation
        };

        Assert.Equal(PixelColorType.Lab, image.ToFormatConnectingMetadata().PixelTypeInfo.ColorType);
        Assert.Equal(PixelColorType.Lab, frame.ToFormatConnectingFrameMetadata().PixelTypeInfo.Value.ColorType);
        Assert.Equal(16, frame.ToFormatConnectingFrameMetadata().PixelTypeInfo.Value.ComponentInfo.Value.GetComponentPrecision(2));
    }

    [Fact]
    public void IncomingCmykPrecisionIsRetainedInImageAndFrameMetadata()
    {
        PixelTypeInfo pixelType = new(64)
        {
            ColorType = PixelColorType.CMYK,
            ComponentInfo = PixelComponentInfo.Create(4, 64, 16, 16, 16, 16)
        };

        TiffMetadata image = TiffMetadata.FromFormatConnectingMetadata(new FormatConnectingMetadata { PixelTypeInfo = pixelType });
        TiffFrameMetadata frame = TiffFrameMetadata.FromFormatConnectingFrameMetadata(new FormatConnectingFrameMetadata { PixelTypeInfo = pixelType });

        Assert.Equal(TiffPhotometricInterpretation.Separated, image.PhotometricInterpretation);
        Assert.Equal(new TiffBitsPerSample(16, 16, 16, 16), image.BitsPerSample);
        Assert.Equal(TiffBitsPerPixel.Bit64, image.BitsPerPixel);
        Assert.Equal(image.BitsPerSample, frame.BitsPerSample);
        Assert.Equal(image.PhotometricInterpretation, frame.PhotometricInterpretation);
        Assert.Equal(TiffInkSet.Cmyk, frame.InkSet);
        Assert.Equal(PixelAlphaRepresentation.None, frame.ToFormatConnectingFrameMetadata().PixelTypeInfo.Value.AlphaRepresentation);
    }

    [Fact]
    public void IncomingRgbAlphaRetainsSampleDepthAndAssociation()
    {
        PixelTypeInfo pixelType = new(32)
        {
            ColorType = PixelColorType.RGB | PixelColorType.Alpha,
            AlphaRepresentation = PixelAlphaRepresentation.Associated,
            ComponentInfo = PixelComponentInfo.Create(4, 32, 8, 8, 8, 8)
        };

        TiffFrameMetadata frame = TiffFrameMetadata.FromFormatConnectingFrameMetadata(new FormatConnectingFrameMetadata { PixelTypeInfo = pixelType });

        Assert.Equal(new TiffBitsPerSample(8, 8, 8, 8), frame.BitsPerSample);
        Assert.Equal(PixelColorType.RGB | PixelColorType.Alpha, frame.ToFormatConnectingFrameMetadata().PixelTypeInfo.Value.ColorType);
        Assert.Equal(PixelAlphaRepresentation.Associated, frame.ToFormatConnectingFrameMetadata().PixelTypeInfo.Value.AlphaRepresentation);
    }

    [Fact]
    public void IncomingAlphaFirstLayoutStoresAlphaPrecisionLast()
    {
        // Use four bytes of storage for a packed A2R10G10B10 layout.
        // Equal component widths would hide an incorrect sample order.
        PixelTypeInfo pixelType = new(32)
        {
            ColorType = PixelColorType.RGB | PixelColorType.Alpha,
            AlphaRepresentation = PixelAlphaRepresentation.Unassociated,
            ComponentInfo = PixelComponentInfo.Create<Byte4>(
                (PixelColorType.Alpha, 2),
                (PixelColorType.Red, 10),
                (PixelColorType.Green, 10),
                (PixelColorType.Blue, 10))
        };

        TiffFrameMetadata frame = TiffFrameMetadata.FromFormatConnectingFrameMetadata(new FormatConnectingFrameMetadata { PixelTypeInfo = pixelType });

        Assert.Equal(new TiffBitsPerSample(10, 10, 10, 2), frame.BitsPerSample);
        Assert.Equal(TiffExtraSampleType.UnassociatedAlphaData, frame.ExtraSampleType);
    }

    [Fact]
    public void IncomingSingleChannelGrayscaleRetainsPrecision()
    {
        PixelTypeInfo pixelType = new(16)
        {
            ColorType = PixelColorType.Luminance,
            ComponentInfo = PixelComponentInfo.Create(1, 16, 16)
        };

        TiffMetadata image = TiffMetadata.FromFormatConnectingMetadata(new FormatConnectingMetadata { PixelTypeInfo = pixelType });
        TiffFrameMetadata frame = TiffFrameMetadata.FromFormatConnectingFrameMetadata(new FormatConnectingFrameMetadata { PixelTypeInfo = pixelType });

        Assert.Equal(TiffPhotometricInterpretation.BlackIsZero, image.PhotometricInterpretation);
        Assert.Equal(new TiffBitsPerSample(16, 0, 0), image.BitsPerSample);
        Assert.Equal(image.BitsPerSample, frame.BitsPerSample);
    }

    [Fact]
    public void IncomingLabRetainsThreeComponentPrecision()
    {
        PixelTypeInfo pixelType = new(48)
        {
            ColorType = PixelColorType.Lab,
            ComponentInfo = PixelComponentInfo.Create(3, 48, 16, 16, 16)
        };

        TiffMetadata image = TiffMetadata.FromFormatConnectingMetadata(new FormatConnectingMetadata { PixelTypeInfo = pixelType });
        TiffFrameMetadata frame = TiffFrameMetadata.FromFormatConnectingFrameMetadata(new FormatConnectingFrameMetadata { PixelTypeInfo = pixelType });

        Assert.Equal(TiffPhotometricInterpretation.CieLab, image.PhotometricInterpretation);
        Assert.Equal(new TiffBitsPerSample(16, 16, 16), image.BitsPerSample);
        Assert.Equal(TiffBitsPerPixel.Bit48, frame.BitsPerPixel);
        Assert.Equal(image.PhotometricInterpretation, frame.PhotometricInterpretation);
    }

    [Fact]
    public void IncomingOneBitPaletteDoesNotSelectFaxCompression()
    {
        PixelTypeInfo pixelType = new(1)
        {
            ColorType = PixelColorType.Indexed,
            ComponentInfo = PixelComponentInfo.Create(1, 1, 1)
        };

        TiffMetadata image = TiffMetadata.FromFormatConnectingMetadata(new FormatConnectingMetadata { PixelTypeInfo = pixelType });

        Assert.Equal(TiffPhotometricInterpretation.PaletteColor, image.PhotometricInterpretation);
        Assert.Equal(TiffCompression.Deflate, image.Compression);
        Assert.Equal(TiffPredictor.None, image.Predictor);
    }

    private class NumberComparer : IEqualityComparer<Number>
    {
        public bool Equals(Number x, Number y) => x.Equals(y);

        public int GetHashCode(Number obj) => obj.GetHashCode();
    }

    /// <summary>
    /// New image and frame metadata use eight-bit RGB, independently of the defaults for absent file tags.
    /// </summary>
    [Fact]
    public void TiffMetadata_DefaultsToEightBitRgb()
    {
        TiffMetadata imageMetadata = new();
        TiffFrameMetadata frameMetadata = new();
        TiffBitsPerSample expected = new(8, 8, 8);

        Assert.Equal(expected, imageMetadata.BitsPerSample);
        Assert.Equal(expected, frameMetadata.BitsPerSample);
        Assert.Equal(TiffBitsPerPixel.Bit24, imageMetadata.BitsPerPixel);
        Assert.Equal(TiffBitsPerPixel.Bit24, frameMetadata.BitsPerPixel);
    }

    [Fact]
    public void TiffMetadata_CloneIsDeep()
    {
        TiffMetadata meta = new()
        {
            ByteOrder = ByteOrder.BigEndian,
            FormatType = TiffFormatType.BigTIFF,
            SampleFormat = TiffSampleFormat.Float
        };

        TiffMetadata clone = meta.DeepClone();

        clone.ByteOrder = ByteOrder.LittleEndian;
        clone.FormatType = TiffFormatType.Default;
        clone.SampleFormat = TiffSampleFormat.UnsignedInteger;

        Assert.Equal(ByteOrder.BigEndian, meta.ByteOrder);
        Assert.Equal(TiffFormatType.BigTIFF, meta.FormatType);
        Assert.Equal(TiffSampleFormat.Float, meta.SampleFormat);
    }

    /// <summary>
    /// Checks that one 32-bit grayscale sample reports its component layout and the range of its sample format.
    /// </summary>
    /// <param name="sampleFormat">The integer or floating-point sample format.</param>
    /// <param name="expectedColorRange">The color range supported by that sample format.</param>
    [Theory]
    [InlineData(TiffSampleFormat.UnsignedInteger, PixelColorRange.Sdr)]
    [InlineData(TiffSampleFormat.Float, PixelColorRange.Extended)]
    public void TiffMetadata_PixelTypeInfo_DescribesSingle32BitGrayscaleSample(TiffSampleFormat sampleFormat, PixelColorRange expectedColorRange)
    {
        TiffMetadata metadata = new()
        {
            BitsPerPixel = TiffBitsPerPixel.Bit32,
            BitsPerSample = new TiffBitsPerSample(32, 0, 0),
            PhotometricInterpretation = TiffPhotometricInterpretation.BlackIsZero,
            SampleFormat = sampleFormat
        };

        PixelTypeInfo info = metadata.GetPixelTypeInfo();

        Assert.Equal(32, info.BitsPerPixel);
        Assert.Equal(PixelColorType.Luminance, info.ColorType);
        Assert.Equal(expectedColorRange, info.ColorRange);
        Assert.Equal(PixelAlphaRepresentation.None, info.AlphaRepresentation);
        Assert.Equal(1, info.ComponentInfo.Value.ComponentCount);
        Assert.Equal(32, info.ComponentInfo.Value.GetComponentPrecision(0));
        Assert.Equal(0, info.ComponentInfo.Value.Padding);
    }

    [Fact]
    public void TiffMetadata_PixelTypeInfo_DescribesTwoComponentGrayscale()
    {
        TiffMetadata metadata = new()
        {
            BitsPerPixel = TiffBitsPerPixel.Bit16,
            BitsPerSample = new TiffBitsPerSample(8, 8, 0),
            PhotometricInterpretation = TiffPhotometricInterpretation.BlackIsZero,
            ExtraSampleType = TiffExtraSampleType.UnassociatedAlphaData
        };

        PixelTypeInfo info = metadata.GetPixelTypeInfo();

        Assert.Equal(PixelColorType.Luminance | PixelColorType.Alpha, info.ColorType);
        Assert.Equal(PixelAlphaRepresentation.Unassociated, info.AlphaRepresentation);
        Assert.Equal(2, info.ComponentInfo.Value.ComponentCount);
        Assert.Equal(8, info.ComponentInfo.Value.GetComponentPrecision(0));
        Assert.Equal(8, info.ComponentInfo.Value.GetComponentPrecision(1));
        Assert.Equal(0, info.ComponentInfo.Value.Padding);
    }

    [Fact]
    public void TiffMetadata_PixelTypeInfo_PreservesAssociatedAlpha()
    {
        TiffMetadata metadata = new()
        {
            BitsPerPixel = TiffBitsPerPixel.Bit128,
            BitsPerSample = new TiffBitsPerSample(32, 32, 32, 32),
            PhotometricInterpretation = TiffPhotometricInterpretation.Rgb,
            ExtraSampleType = TiffExtraSampleType.AssociatedAlphaData
        };

        PixelTypeInfo info = metadata.GetPixelTypeInfo();

        Assert.Equal(PixelColorType.RGB | PixelColorType.Alpha, info.ColorType);
        Assert.Equal(PixelAlphaRepresentation.Associated, info.AlphaRepresentation);
        Assert.Equal(4, info.ComponentInfo.Value.ComponentCount);
        Assert.Equal(32, info.ComponentInfo.Value.GetComponentPrecision(3));
    }

    [Theory]
    [WithFile(SampleMetadata, PixelTypes.Rgba32)]
    public void TiffFrameMetadata_CloneIsDeep<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(TiffDecoder.Instance);
        TiffFrameMetadata meta = image.Frames.RootFrame.Metadata.GetTiffMetadata();
        TiffFrameMetadata cloneSameAsSampleMetaData = meta.DeepClone();
        VerifyExpectedTiffFrameMetaDataIsPresent(cloneSameAsSampleMetaData);

        TiffFrameMetadata clone = meta.DeepClone();

        clone.BitsPerPixel = TiffBitsPerPixel.Bit8;
        clone.Compression = TiffCompression.None;
        clone.PhotometricInterpretation = TiffPhotometricInterpretation.CieLab;
        clone.Predictor = TiffPredictor.Horizontal;

        Assert.NotEqual(meta.BitsPerPixel, clone.BitsPerPixel);
        Assert.NotEqual(meta.Compression, clone.Compression);
        Assert.NotEqual(meta.PhotometricInterpretation, clone.PhotometricInterpretation);
        Assert.NotEqual(meta.Predictor, clone.Predictor);
    }

    private static void VerifyExpectedTiffFrameMetaDataIsPresent(TiffFrameMetadata frameMetaData)
    {
        Assert.NotNull(frameMetaData);
        Assert.Equal(TiffBitsPerPixel.Bit4, frameMetaData.BitsPerPixel);
        Assert.Equal(TiffCompression.Lzw, frameMetaData.Compression);
        Assert.Equal(TiffPhotometricInterpretation.PaletteColor, frameMetaData.PhotometricInterpretation);
    }

    [Theory]
    [InlineData(Calliphora_BiColorUncompressed, 1)]
    [InlineData(GrayscaleUncompressed, 8)]
    [InlineData(GrayscaleUncompressed16Bit, 16)]
    [InlineData(RgbUncompressed, 24)]
    public void Identify_DetectsCorrectBitPerPixel(string imagePath, int expectedBitsPerPixel)
    {
        TestFile testFile = TestFile.Create(imagePath);
        using MemoryStream stream = new(testFile.Bytes, false);

        ImageInfo imageInfo = Image.Identify(stream);

        Assert.NotNull(imageInfo);
        TiffMetadata tiffMetadata = imageInfo.Metadata.GetTiffMetadata();
        Assert.NotNull(tiffMetadata);
        Assert.Equal(expectedBitsPerPixel, imageInfo.PixelType.BitsPerPixel);
    }

    [Theory]
    [InlineData(GrayscaleUncompressed, ByteOrder.BigEndian)]
    [InlineData(LittleEndianByteOrder, ByteOrder.LittleEndian)]
    public void Identify_DetectsCorrectByteOrder(string imagePath, ByteOrder expectedByteOrder)
    {
        TestFile testFile = TestFile.Create(imagePath);
        using MemoryStream stream = new(testFile.Bytes, false);

        ImageInfo imageInfo = Image.Identify(stream);

        Assert.NotNull(imageInfo);
        TiffMetadata tiffMetadata = imageInfo.Metadata.GetTiffMetadata();
        Assert.NotNull(tiffMetadata);
        Assert.Equal(expectedByteOrder, tiffMetadata.ByteOrder);
    }

    [Theory]
    [InlineData(Cmyk, 1, TiffBitsPerPixel.Bit32, TiffPhotometricInterpretation.Separated, TiffInkSet.Cmyk)]
    [InlineData(Cmyk64BitDeflate, 1, TiffBitsPerPixel.Bit64, TiffPhotometricInterpretation.Separated, TiffInkSet.Cmyk)]
    [InlineData(YCbCrJpegCompressed, 1, TiffBitsPerPixel.Bit24, TiffPhotometricInterpretation.YCbCr, null)]
    public void Identify_Frames(string imagePath, int framesCount, TiffBitsPerPixel bitsPerPixel, TiffPhotometricInterpretation photometric, TiffInkSet? inkSet)
    {
        TestFile testFile = TestFile.Create(imagePath);
        using MemoryStream stream = new(testFile.Bytes, false);

        ImageInfo imageInfo = Image.Identify(stream);

        Assert.NotNull(imageInfo);
        TiffMetadata tiffMetadata = imageInfo.Metadata.GetTiffMetadata();
        Assert.NotNull(tiffMetadata);

        Assert.Equal(framesCount, imageInfo.FrameMetadataCollection.Count);

        foreach (ImageFrameMetadata metadata in imageInfo.FrameMetadataCollection)
        {
            TiffFrameMetadata tiffFrameMetadata = metadata.GetTiffMetadata();
            Assert.Equal(bitsPerPixel, tiffFrameMetadata.BitsPerPixel);
            Assert.Equal(photometric, tiffFrameMetadata.PhotometricInterpretation);
            Assert.Equal(inkSet, tiffFrameMetadata.InkSet);
        }
    }

    [Theory]
    [WithFile(SampleMetadata, PixelTypes.Rgba32, false)]
    [WithFile(SampleMetadata, PixelTypes.Rgba32, true)]
    public void MetadataProfiles<TPixel>(TestImageProvider<TPixel> provider, bool ignoreMetadata)
      where TPixel : unmanaged, IPixel<TPixel>
    {
        DecoderOptions options = new(Configuration.Default) { SkipMetadata = ignoreMetadata };
        using Image<TPixel> image = provider.GetImage(TiffDecoder.Instance, options);
        TiffMetadata meta = image.Metadata.GetTiffMetadata();
        ImageFrameMetadata rootFrameMetaData = image.Frames.RootFrame.Metadata;

        Assert.NotNull(meta);
        if (ignoreMetadata)
        {
            Assert.Null(image.Metadata.XmpProfile);
            Assert.Null(image.Metadata.ExifProfile);
            Assert.Null(rootFrameMetaData.XmpProfile);
            Assert.Null(rootFrameMetaData.ExifProfile);
        }
        else
        {
            Assert.NotNull(image.Metadata.XmpProfile);
            Assert.NotNull(image.Metadata.ExifProfile);
            Assert.NotNull(rootFrameMetaData.XmpProfile);
            Assert.NotNull(rootFrameMetaData.ExifProfile);

            Assert.NotSame(rootFrameMetaData.XmpProfile, image.Metadata.XmpProfile);
            Assert.NotSame(rootFrameMetaData.ExifProfile, image.Metadata.ExifProfile);
            Assert.Equal(rootFrameMetaData.XmpProfile.Data, image.Metadata.XmpProfile.Data);
            Assert.Equal(rootFrameMetaData.ExifProfile.ToByteArray(), image.Metadata.ExifProfile.ToByteArray());
            Assert.Equal(2596, rootFrameMetaData.XmpProfile.Data.Length); // padding bytes are trimmed
            Assert.Equal(25, rootFrameMetaData.ExifProfile.Values.Count);
        }
    }

    [Theory]
    [WithFile(InvalidIptcData, PixelTypes.Rgba32)]
    public void CanDecodeImage_WithIptcDataAsLong<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(TiffDecoder.Instance);

        IptcProfile iptcProfile = image.Frames.RootFrame.Metadata.IptcProfile;
        Assert.NotNull(iptcProfile);
        Assert.NotNull(image.Metadata.IptcProfile);
        Assert.NotSame(iptcProfile, image.Metadata.IptcProfile);
        Assert.Equal(iptcProfile.Data, image.Metadata.IptcProfile.Data);

        IptcValue byline = iptcProfile.Values.FirstOrDefault(data => data.Tag == IptcTag.Byline);
        Assert.NotNull(byline);
        Assert.Equal("Studio Mantyniemi", byline.Value);
    }

    [Theory]
    [WithFile(SampleMetadata, PixelTypes.Rgba32)]
    public void BaselineTags<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(TiffDecoder.Instance);
        ImageFrame<TPixel> rootFrame = image.Frames.RootFrame;
        Assert.Equal(32, rootFrame.Width);
        Assert.Equal(32, rootFrame.Height);
        Assert.NotNull(rootFrame.Metadata.XmpProfile);
        Assert.Equal(2596, rootFrame.Metadata.XmpProfile.Data.Length); // padding bytes are trimmed

        ExifProfile exifProfile = rootFrame.Metadata.ExifProfile;
        TiffFrameMetadata tiffFrameMetadata = rootFrame.Metadata.GetTiffMetadata();
        Assert.NotNull(exifProfile);

        Assert.Equal(25, exifProfile.Values.Count);
        Assert.Equal(TiffBitsPerPixel.Bit4, tiffFrameMetadata.BitsPerPixel);
        Assert.Equal(TiffCompression.Lzw, tiffFrameMetadata.Compression);
        Assert.Equal("ImageDescription", exifProfile.GetValue(ExifTag.ImageDescription).Value);
        Assert.Equal("Make", exifProfile.GetValue(ExifTag.Make).Value);
        Assert.Equal("Model", exifProfile.GetValue(ExifTag.Model).Value);
        Assert.Equal("ImageSharp", exifProfile.GetValue(ExifTag.Software).Value);
        Assert.Null(exifProfile.GetValue(ExifTag.DateTime, false)?.Value);
        Assert.Equal("Artist", exifProfile.GetValue(ExifTag.Artist).Value);
        Assert.Null(exifProfile.GetValue(ExifTag.HostComputer, false)?.Value);
        Assert.Equal("Copyright", exifProfile.GetValue(ExifTag.Copyright).Value);
        Assert.Equal(4, exifProfile.GetValue(ExifTag.Rating).Value);
        Assert.Equal(75, exifProfile.GetValue(ExifTag.RatingPercent).Value);
        Rational expectedResolution = new(10, 1, simplify: false);
        Assert.Equal(expectedResolution, exifProfile.GetValue(ExifTag.XResolution).Value);
        Assert.Equal(expectedResolution, exifProfile.GetValue(ExifTag.YResolution).Value);
        Assert.Equal([8u], exifProfile.GetValue(ExifTag.StripOffsets)?.Value, new NumberComparer());
        Assert.Equal([285u], exifProfile.GetValue(ExifTag.StripByteCounts)?.Value, new NumberComparer());
        Assert.Null(exifProfile.GetValue(ExifTag.ExtraSamples, false)?.Value);
        Assert.Equal(32u, exifProfile.GetValue(ExifTag.RowsPerStrip).Value);
        Assert.Null(exifProfile.GetValue(ExifTag.SampleFormat, false));
        Assert.Equal(PixelResolutionUnit.PixelsPerInch, UnitConverter.ExifProfileToResolutionUnit(exifProfile));
        ushort[] colorMap = exifProfile.GetValue(ExifTag.ColorMap)?.Value;
        Assert.NotNull(colorMap);
        Assert.Equal(48, colorMap.Length);
        Assert.Equal(4369, colorMap[0]);
        Assert.Equal(8738, colorMap[1]);
        Assert.Equal(TiffPhotometricInterpretation.PaletteColor, tiffFrameMetadata.PhotometricInterpretation);
        Assert.Equal(1u, exifProfile.GetValue(ExifTag.SamplesPerPixel).Value);

        ImageMetadata imageMetaData = image.Metadata;
        Assert.NotNull(imageMetaData);
        Assert.Equal(PixelResolutionUnit.PixelsPerInch, imageMetaData.ResolutionUnits);
        Assert.Equal(10, imageMetaData.HorizontalResolution);
        Assert.Equal(10, imageMetaData.VerticalResolution);

        TiffMetadata tiffMetaData = image.Metadata.GetTiffMetadata();
        Assert.NotNull(tiffMetaData);
        Assert.Equal(ByteOrder.LittleEndian, tiffMetaData.ByteOrder);
    }

    [Theory]
    [WithFile(MultiframeDeflateWithPreview, PixelTypes.Rgba32)]
    public void SubfileType<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(TiffDecoder.Instance);
        TiffMetadata meta = image.Metadata.GetTiffMetadata();
        Assert.NotNull(meta);

        Assert.Equal(2, image.Frames.Count);

        ExifProfile frame0Exif = image.Frames[0].Metadata.ExifProfile;
        Assert.Equal(TiffNewSubfileType.FullImage, (TiffNewSubfileType)frame0Exif.GetValue(ExifTag.SubfileType).Value);
        Assert.Equal(255, image.Frames[0].Width);
        Assert.Equal(255, image.Frames[0].Height);

        ExifProfile frame1Exif = image.Frames[1].Metadata.ExifProfile;
        Assert.Equal(TiffNewSubfileType.Preview, (TiffNewSubfileType)frame1Exif.GetValue(ExifTag.SubfileType).Value);
        Assert.Equal(255, image.Frames[1].Width);
        Assert.Equal(255, image.Frames[1].Height);
    }

    [Theory]
    [WithFile(SampleMetadata, PixelTypes.Rgba32)]
    public void Encode_PreservesMetadata<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Load Tiff image
        DecoderOptions options = new(Configuration.Default) { SkipMetadata = false };
        using Image<TPixel> image = provider.GetImage(TiffDecoder.Instance, options);

        ImageMetadata inputMetaData = image.Metadata;
        ImageFrame<TPixel> rootFrameInput = image.Frames.RootFrame;
        TiffFrameMetadata frameMetaInput = rootFrameInput.Metadata.GetTiffMetadata();
        XmpProfile xmpProfileInput = rootFrameInput.Metadata.XmpProfile;
        ExifProfile exifProfileInput = rootFrameInput.Metadata.ExifProfile;

        Assert.Equal(TiffCompression.Lzw, frameMetaInput.Compression);
        Assert.Equal(TiffBitsPerPixel.Bit4, frameMetaInput.BitsPerPixel);

        // Save to Tiff
        TiffEncoder tiffEncoder = new() { PhotometricInterpretation = TiffPhotometricInterpretation.Rgb };
        using Image<Rgba32> encodedImage = image.RoundTripThroughEncoder<Rgba32>(tiffEncoder);

        // Assert
        ImageMetadata encodedImageMetaData = encodedImage.Metadata;
        ImageFrame<Rgba32> rootFrameEncodedImage = encodedImage.Frames.RootFrame;
        TiffFrameMetadata tiffMetaDataEncodedRootFrame = rootFrameEncodedImage.Metadata.GetTiffMetadata();
        ExifProfile encodedImageExifProfile = rootFrameEncodedImage.Metadata.ExifProfile;
        XmpProfile encodedImageXmpProfile = rootFrameEncodedImage.Metadata.XmpProfile;

        Assert.Equal(TiffBitsPerPixel.Bit4, tiffMetaDataEncodedRootFrame.BitsPerPixel);
        Assert.Equal(TiffCompression.Lzw, tiffMetaDataEncodedRootFrame.Compression);

        Assert.Equal(inputMetaData.HorizontalResolution, encodedImageMetaData.HorizontalResolution);
        Assert.Equal(inputMetaData.VerticalResolution, encodedImageMetaData.VerticalResolution);
        Assert.Equal(inputMetaData.ResolutionUnits, encodedImageMetaData.ResolutionUnits);

        Assert.Equal(rootFrameInput.Width, rootFrameEncodedImage.Width);
        Assert.Equal(rootFrameInput.Height, rootFrameEncodedImage.Height);

        PixelResolutionUnit resolutionUnitInput = UnitConverter.ExifProfileToResolutionUnit(exifProfileInput);
        PixelResolutionUnit resolutionUnitEncoded = UnitConverter.ExifProfileToResolutionUnit(encodedImageExifProfile);
        Assert.Equal(resolutionUnitInput, resolutionUnitEncoded);
        Assert.Equal(exifProfileInput.GetValue(ExifTag.XResolution).Value.ToDouble(), encodedImageExifProfile.GetValue(ExifTag.XResolution).Value.ToDouble());
        Assert.Equal(exifProfileInput.GetValue(ExifTag.YResolution).Value.ToDouble(), encodedImageExifProfile.GetValue(ExifTag.YResolution).Value.ToDouble());

        Assert.NotNull(xmpProfileInput);
        Assert.NotNull(encodedImageXmpProfile);
        Assert.Equal(xmpProfileInput.Data, encodedImageXmpProfile.Data);

        Assert.Equal(exifProfileInput.GetValue(ExifTag.Software).Value, encodedImageExifProfile.GetValue(ExifTag.Software).Value);
        Assert.Equal(exifProfileInput.GetValue(ExifTag.ImageDescription).Value, encodedImageExifProfile.GetValue(ExifTag.ImageDescription).Value);
        Assert.Equal(exifProfileInput.GetValue(ExifTag.Make).Value, encodedImageExifProfile.GetValue(ExifTag.Make).Value);
        Assert.Equal(exifProfileInput.GetValue(ExifTag.Copyright).Value, encodedImageExifProfile.GetValue(ExifTag.Copyright).Value);
        Assert.Equal(exifProfileInput.GetValue(ExifTag.Artist).Value, encodedImageExifProfile.GetValue(ExifTag.Artist).Value);
        Assert.Equal(exifProfileInput.GetValue(ExifTag.Orientation).Value, encodedImageExifProfile.GetValue(ExifTag.Orientation).Value);
        Assert.Equal(exifProfileInput.GetValue(ExifTag.Model).Value, encodedImageExifProfile.GetValue(ExifTag.Model).Value);

        Assert.Equal((ushort)TiffPlanarConfiguration.Chunky, encodedImageExifProfile.GetValue(ExifTag.PlanarConfiguration)?.Value);
        Assert.Equal(exifProfileInput.Values.Count, encodedImageExifProfile.Values.Count);
    }

    [Theory]
    [WithFile(SampleMetadata, PixelTypes.Rgba32)]
    public void Encode_PreservesMetadata_IptcAndIcc<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Load Tiff image
        DecoderOptions options = new(Configuration.Default) { SkipMetadata = false };
        using Image<TPixel> image = provider.GetImage(TiffDecoder.Instance, options);

        ImageMetadata inputMetaData = image.Metadata;
        ImageFrame<TPixel> rootFrameInput = image.Frames.RootFrame;

        IptcProfile iptcProfile = new();
        iptcProfile.SetValue(IptcTag.Name, "Test name");
        rootFrameInput.Metadata.IptcProfile = iptcProfile;

        // Use a real RGB TIFF profile because Preserve converts pixels when the profile requires it.
        TestFile profileFile = TestFile.Create(Icc.PerceptualRgb8);
        ImageInfo profileInfo = Image.Identify(profileFile.Bytes);
        IccProfile iccProfile = profileInfo.FrameMetadataCollection[0].IccProfile;
        rootFrameInput.Metadata.IccProfile = iccProfile;

        TiffFrameMetadata frameMetaInput = rootFrameInput.Metadata.GetTiffMetadata();
        XmpProfile xmpProfileInput = rootFrameInput.Metadata.XmpProfile;
        ExifProfile exifProfileInput = rootFrameInput.Metadata.ExifProfile;
        IptcProfile iptcProfileInput = rootFrameInput.Metadata.IptcProfile;
        IccProfile iccProfileInput = rootFrameInput.Metadata.IccProfile;

        Assert.Equal(TiffCompression.Lzw, frameMetaInput.Compression);
        Assert.Equal(TiffBitsPerPixel.Bit4, frameMetaInput.BitsPerPixel);

        // Save to Tiff
        TiffEncoder tiffEncoder = new() { PhotometricInterpretation = TiffPhotometricInterpretation.Rgb };
        using Image<Rgba32> encodedImage = image.RoundTripThroughEncoder<Rgba32>(tiffEncoder);

        // Assert
        ImageMetadata encodedImageMetaData = encodedImage.Metadata;
        ImageFrame<Rgba32> rootFrameEncodedImage = encodedImage.Frames.RootFrame;
        TiffFrameMetadata tiffMetaDataEncodedRootFrame = rootFrameEncodedImage.Metadata.GetTiffMetadata();
        ExifProfile encodedImageExifProfile = rootFrameEncodedImage.Metadata.ExifProfile;
        XmpProfile encodedImageXmpProfile = rootFrameEncodedImage.Metadata.XmpProfile;
        IptcProfile encodedImageIptcProfile = rootFrameEncodedImage.Metadata.IptcProfile;
        IccProfile encodedImageIccProfile = rootFrameEncodedImage.Metadata.IccProfile;

        Assert.Equal(TiffBitsPerPixel.Bit4, tiffMetaDataEncodedRootFrame.BitsPerPixel);
        Assert.Equal(TiffCompression.Lzw, tiffMetaDataEncodedRootFrame.Compression);

        Assert.Equal(inputMetaData.HorizontalResolution, encodedImageMetaData.HorizontalResolution);
        Assert.Equal(inputMetaData.VerticalResolution, encodedImageMetaData.VerticalResolution);
        Assert.Equal(inputMetaData.ResolutionUnits, encodedImageMetaData.ResolutionUnits);

        Assert.Equal(rootFrameInput.Width, rootFrameEncodedImage.Width);
        Assert.Equal(rootFrameInput.Height, rootFrameEncodedImage.Height);

        PixelResolutionUnit resolutionUnitInput = UnitConverter.ExifProfileToResolutionUnit(exifProfileInput);
        PixelResolutionUnit resolutionUnitEncoded = UnitConverter.ExifProfileToResolutionUnit(encodedImageExifProfile);
        Assert.Equal(resolutionUnitInput, resolutionUnitEncoded);
        Assert.Equal(exifProfileInput.GetValue(ExifTag.XResolution).Value.ToDouble(), encodedImageExifProfile.GetValue(ExifTag.XResolution).Value.ToDouble());
        Assert.Equal(exifProfileInput.GetValue(ExifTag.YResolution).Value.ToDouble(), encodedImageExifProfile.GetValue(ExifTag.YResolution).Value.ToDouble());

        Assert.NotNull(xmpProfileInput);
        Assert.NotNull(encodedImageXmpProfile);
        Assert.Equal(xmpProfileInput.Data, encodedImageXmpProfile.Data);

        Assert.NotNull(iptcProfileInput);
        Assert.NotNull(encodedImageIptcProfile);
        Assert.Equal(iptcProfileInput.Data, encodedImageIptcProfile.Data);
        Assert.Equal(iptcProfileInput.GetValues(IptcTag.Name)[0].Value, encodedImageIptcProfile.GetValues(IptcTag.Name)[0].Value);

        Assert.NotNull(iccProfileInput);
        Assert.NotNull(encodedImageIccProfile);
        Assert.Equal(iccProfileInput.Entries.Length, encodedImageIccProfile.Entries.Length);
        Assert.Equal(iccProfileInput.Header.Class, encodedImageIccProfile.Header.Class);

        Assert.Equal(exifProfileInput.GetValue(ExifTag.Software).Value, encodedImageExifProfile.GetValue(ExifTag.Software).Value);
        Assert.Equal(exifProfileInput.GetValue(ExifTag.ImageDescription).Value, encodedImageExifProfile.GetValue(ExifTag.ImageDescription).Value);
        Assert.Equal(exifProfileInput.GetValue(ExifTag.Make).Value, encodedImageExifProfile.GetValue(ExifTag.Make).Value);
        Assert.Equal(exifProfileInput.GetValue(ExifTag.Copyright).Value, encodedImageExifProfile.GetValue(ExifTag.Copyright).Value);
        Assert.Equal(exifProfileInput.GetValue(ExifTag.Artist).Value, encodedImageExifProfile.GetValue(ExifTag.Artist).Value);
        Assert.Equal(exifProfileInput.GetValue(ExifTag.Orientation).Value, encodedImageExifProfile.GetValue(ExifTag.Orientation).Value);
        Assert.Equal(exifProfileInput.GetValue(ExifTag.Model).Value, encodedImageExifProfile.GetValue(ExifTag.Model).Value);

        Assert.Equal((ushort)TiffPlanarConfiguration.Chunky, encodedImageExifProfile.GetValue(ExifTag.PlanarConfiguration)?.Value);

        // Adding the IPTC and ICC profiles dynamically increments the number of values in the original EXIF profile by 2
        Assert.Equal(exifProfileInput.Values.Count + 2, encodedImageExifProfile.Values.Count);
    }

    [Theory]
    [WithFile(PaletteDeflateMultistrip, PixelTypes.Rgba32)]
    [WithFile(PaletteUncompressed, PixelTypes.Rgba32)]
    public void TiffDecoder_CanAssign_ColorPalette<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        ImageInfo info = Image.Identify(TestFile.Create(provider.SourceFileOrDescription).Bytes);
        TiffFrameMetadata identified = info.FrameMetadataCollection[0].GetTiffMetadata();
        using Image<TPixel> image = provider.GetImage(TiffDecoder.Instance);
        ImageFrame<TPixel> frame = image.Frames.RootFrame;
        TiffFrameMetadata tiffMeta = frame.Metadata.GetTiffMetadata();

        Assert.Equal(TiffPhotometricInterpretation.PaletteColor, tiffMeta.PhotometricInterpretation);
        Assert.NotNull(tiffMeta.LocalColorTable);
        Assert.NotNull(identified.LocalColorTable);
        Assert.Equal(tiffMeta.LocalColorTable.Value.ToArray(), identified.LocalColorTable.Value.ToArray());
    }
}
