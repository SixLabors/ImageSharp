// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;
using static SixLabors.ImageSharp.Tests.TestImages.Bmp;

// ReSharper disable InconsistentNaming
namespace SixLabors.ImageSharp.Tests.Formats.Bmp;

[Trait("Format", "Bmp")]
public class BmpMetadataTests
{
    [Fact]
    public void CloneIsDeep()
    {
        BmpMetadata meta = new()
        { BitsPerPixel = BmpBitsPerPixel.Bit24, InfoHeaderType = BmpInfoHeaderType.Os2Version2 };
        BmpMetadata clone = meta.DeepClone();

        clone.BitsPerPixel = BmpBitsPerPixel.Bit32;
        clone.InfoHeaderType = BmpInfoHeaderType.WinVersion2;

        Assert.False(meta.BitsPerPixel.Equals(clone.BitsPerPixel));
        Assert.False(meta.InfoHeaderType.Equals(clone.InfoHeaderType));
    }

    [Theory]
    [InlineData(WinBmpv2, BmpInfoHeaderType.WinVersion2)]
    [InlineData(WinBmpv3, BmpInfoHeaderType.WinVersion3)]
    [InlineData(WinBmpv4, BmpInfoHeaderType.WinVersion4)]
    [InlineData(WinBmpv5, BmpInfoHeaderType.WinVersion5)]
    [InlineData(Os2v2Short, BmpInfoHeaderType.Os2Version2Short)]
    [InlineData(Rgb32h52AdobeV3, BmpInfoHeaderType.AdobeVersion3)]
    [InlineData(Rgba32bf56AdobeV3, BmpInfoHeaderType.AdobeVersion3WithAlpha)]
    [InlineData(Os2v2, BmpInfoHeaderType.Os2Version2)]
    public void Identify_DetectsCorrectBitmapInfoHeaderType(string imagePath, BmpInfoHeaderType expectedInfoHeaderType)
    {
        TestFile testFile = TestFile.Create(imagePath);
        using MemoryStream stream = new(testFile.Bytes, false);
        ImageInfo imageInfo = Image.Identify(stream);
        Assert.NotNull(imageInfo);
        BmpMetadata bitmapMetadata = imageInfo.Metadata.GetBmpMetadata();
        Assert.NotNull(bitmapMetadata);
        Assert.Equal(expectedInfoHeaderType, bitmapMetadata.InfoHeaderType);
    }

    [Theory]
    [WithFile(TestImages.Bmp.IccProfile, PixelTypes.Rgba32)]
    public void Decoder_CanReadColorProfile<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        ImageSharp.Metadata.ImageMetadata metaData = image.Metadata;
        Assert.NotNull(metaData);
        Assert.NotNull(metaData.IccProfile);
        Assert.Equal(16, metaData.IccProfile.Entries.Length);
    }

    [Fact]
    public void Identify_MalformedIccProfile_IgnoresNonCriticalErrorsByDefault()
    {
        ImageInfo info = Image.Identify(CreateBmpWithMalformedIccProfile());
        Assert.Equal(1, info.Width);
        Assert.Equal(1, info.Height);
    }

    [Fact]
    public void Decode_MalformedIccProfile_IgnoresNonCriticalErrorsByDefault()
    {
        using Image<Rgba32> image = Image.Load<Rgba32>(CreateBmpWithMalformedIccProfile());
        Assert.Equal(1, image.Width);
        Assert.Equal(1, image.Height);
    }

    [Fact]
    public void Identify_MalformedIccProfile_ThrowsWithStrict()
    {
        DecoderOptions options = new() { SegmentIntegrityHandling = SegmentIntegrityHandling.Strict };
        Assert.Throws<InvalidIccProfileException>(() => Image.Identify(options, CreateBmpWithMalformedIccProfile()));
    }

    [Fact]
    public void Decode_MalformedIccProfile_ThrowsWithStrict()
    {
        DecoderOptions options = new() { SegmentIntegrityHandling = SegmentIntegrityHandling.Strict };
        Assert.Throws<InvalidIccProfileException>(() =>
        {
            using Image<Rgba32> image = Image.Load<Rgba32>(options, CreateBmpWithMalformedIccProfile());
        });
    }

    /// <summary>
    /// Checks that Identify and Decode do not read the profile data of a linked profile as ICC data.
    /// </summary>
    /// <param name="provider">The existing BMP with an embedded profile.</param>
    [Theory]
    [WithFile(TestImages.Bmp.IccProfile, PixelTypes.Rgba32)]
    public void DecodeAndIdentify_LinkedProfile_DoesNotReadIccProfile(TestImageProvider<Rgba32> provider)
    {
        byte[] encoded = TestFile.Create(provider.SourceFileOrDescription).Bytes.ToArray();
        Span<byte> infoHeaderData = encoded.AsSpan(BmpFileHeader.Size, BmpInfoHeader.SizeV5);
        BmpInfoHeader header = BmpInfoHeader.ParseV5(infoHeaderData);

        // A linked profile stores a null-terminated file name at the profile offset. Strict handling throws for any ICC
        // data that the decoder reads, so the file name must not be read as a profile.
        byte[] fileName = "profile.icc\0"u8.ToArray();
        fileName.CopyTo(encoded.AsSpan(BmpFileHeader.Size + header.ProfileData));
        header.CsType = BmpColorSpace.PROFILE_LINKED;
        header.ProfileSize = fileName.Length;
        header.WriteV5Header(infoHeaderData);

        DecoderOptions options = new() { SegmentIntegrityHandling = SegmentIntegrityHandling.Strict };
        using Image<Rgba32> expected = provider.GetImage();
        ImageInfo info = Image.Identify(options, encoded);
        using Image<Rgba32> image = Image.Load<Rgba32>(options, encoded);

        Assert.Equal(expected.Size, info.Size);
        Assert.Null(info.Metadata.IccProfile);
        Assert.Equal(expected.Size, image.Size);
        Assert.Null(image.Metadata.IccProfile);
    }

    private static byte[] CreateBmpWithMalformedIccProfile()
        => CorruptedMetadataImageFactory.CreateImageWithMalformedIccProfile(new BmpEncoder());

    [Theory]
    [InlineData(BmpBitsPerPixel.Bit8, PixelColorType.Indexed)]
    [InlineData(BmpBitsPerPixel.Bit16, PixelColorType.BGR)]
    [InlineData(BmpBitsPerPixel.Bit24, PixelColorType.BGR)]
    [InlineData(BmpBitsPerPixel.Bit32, PixelColorType.BGR | PixelColorType.Alpha)]
    public void GetPixelTypeInfo_ReportsStorageOrder(BmpBitsPerPixel bitsPerPixel, PixelColorType expected)
    {
        // A bitmap stores blue first, so each direct color depth reports BGR.
        BmpMetadata metadata = new() { BitsPerPixel = bitsPerPixel };

        Assert.Equal(expected, metadata.GetPixelTypeInfo().ColorType);
    }

    [Fact]
    public void GetPixelTypeInfo_Bit16_ReportsEncodedLayout()
    {
        // The encoder writes 16-bit pixels with the 5-5-5 layout.
        BmpMetadata metadata = new() { BitsPerPixel = BmpBitsPerPixel.Bit16 };
        PixelComponentInfo info = metadata.GetPixelTypeInfo().ComponentInfo.Value;

        Assert.Equal(3, info.ComponentCount);
        Assert.Equal(5, info.GetComponentPrecision(0));
        Assert.Equal(5, info.GetComponentPrecision(1));
        Assert.Equal(5, info.GetComponentPrecision(2));
    }
}
