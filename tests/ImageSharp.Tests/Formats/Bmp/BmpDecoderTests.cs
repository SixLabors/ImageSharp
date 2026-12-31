// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers.Binary;
using Microsoft.DotNet.RemoteExecutor;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Tests.TestUtilities;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;
using SixLabors.ImageSharp.Tests.TestUtilities.ReferenceCodecs;
using static SixLabors.ImageSharp.Tests.TestImages.Bmp;

// ReSharper disable InconsistentNaming
namespace SixLabors.ImageSharp.Tests.Formats.Bmp;

[Trait("Format", "Bmp")]
[ValidateDisposedMemoryAllocations]
public class BmpDecoderTests
{
    public const PixelTypes CommonNonDefaultPixelTypes = PixelTypes.Rgba32 | PixelTypes.Bgra32 | PixelTypes.RgbaVector;

    // The compression values of a BITMAPINFOHEADER.
    private const int RgbCompression = 0;
    private const int Rle8Compression = 1;
    private const int Rle4Compression = 2;
    private const int BitFieldsCompression = 3;
    private const int AlphaBitFieldsCompression = 6;

    public static readonly string[] MiscBmpFiles = Miscellaneous;

    public static readonly string[] BitfieldsBmpFiles = BitFields;

    public static readonly TheoryData<string, int, int, PixelResolutionUnit> RatioFiles =
    new()
    {
        { Car, 3780, 3780, PixelResolutionUnit.PixelsPerMeter },
        { V5Header, 3780, 3780, PixelResolutionUnit.PixelsPerMeter },
        { RLE8, 2835, 2835, PixelResolutionUnit.PixelsPerMeter }
    };

    private static readonly Rgba32 Red = new(255, 0, 0, 255);
    private static readonly Rgba32 Green = new(0, 255, 0, 255);
    private static readonly Rgba32 Blue = new(0, 0, 255, 255);
    private static readonly Rgba32 OpaqueBlack = new(0, 0, 0, 255);

    // An RLE4 palette as B, G, R and a reserved byte: index 0 black, 1 red, 2 green, 3 blue.
    private static readonly byte[] Rle4Palette = [0, 0, 0, 0, 0, 0, 255, 0, 0, 255, 0, 0, 255, 0, 0, 0];

    [Theory]
    [InlineData(SegmentIntegrityHandling.Strict, false)]
    [InlineData(SegmentIntegrityHandling.IgnoreAncillary, false)]
    [InlineData(SegmentIntegrityHandling.IgnoreImageData, false)]
    [InlineData(SegmentIntegrityHandling.Strict, true)]
    [InlineData(SegmentIntegrityHandling.IgnoreAncillary, true)]
    [InlineData(SegmentIntegrityHandling.IgnoreImageData, true)]
    public void Decode_WithProfileLargerThanRemainingData_RespectsOptions(SegmentIntegrityHandling integrityHandling, bool skipMetadata)
    {
        // The V5 header declares PROFILE_EMBEDDED ("MBED") at byte 70, so the profile fields apply. The profile offset
        // points past the end of the 142-byte file.
        byte[] payload = Convert.FromHexString(
            "424D8E000000000000008A0000007C0000000100000001000000010018000000" +
            "0000000000000000000000000000000000000000000000000000000000000000" +
            "0000000000004445424D00000000000000000000000000000000000000000000" +
            "000000000000000000000000000000000000000000000000000000000000C800" +
            "00000000004000000000000000");
        DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = integrityHandling, SkipMetadata = skipMetadata };

        if (integrityHandling is SegmentIntegrityHandling.Strict)
        {
            Assert.Throws<InvalidImageContentException>(() => Image.Load(options, payload));
            Assert.Throws<InvalidImageContentException>(() => Image.Identify(options, payload));
        }
        else
        {
            using Image<Rgba32> image = Image.Load<Rgba32>(options, payload);

            Assert.Equal(new Size(1, 1), image.Size);
            Assert.Equal(new Rgba32(0, 0, 0), image[0, 0]);
            Assert.Null(image.Metadata.IccProfile);

            ImageInfo info = Image.Identify(options, payload);

            Assert.Equal(image.Size, info.Size);
            Assert.Null(info.Metadata.IccProfile);
        }
    }

    /// <summary>
    /// Verifies that a BMP color table larger than the input is rejected before the palette is allocated.
    /// </summary>
    [Fact]
    public void Decode_WithColorTableLargerThanInput_ThrowsBeforeAllocating()
    {
        // 62-byte BMP: 2x2, 1 bpp, ClrUsed = 0x1C000000, pixel data offset 0x7FFFFFF0.
        byte[] payload = Convert.FromHexString(
            "424D3E00000000000000F0FFFF7F28000000020000000200000001000100000000000000000000000000" +
            "000000000000001C000000000000000000000000");

        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(payload));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(payload));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        // The declared color table needs about 1.75 GB. Rejecting it before the allocation costs far less.
        Assert.True(allocated < 1024 * 1024, $"Identify and Load allocated {allocated} bytes.");
    }

    /// <summary>
    /// A run that continues past the last pixel cannot change the image, so the decoder discards the rest of the run.
    /// </summary>
    /// <param name="integrityHandling">The segment integrity handling.</param>
    [Theory]
    [InlineData(SegmentIntegrityHandling.Strict)]
    [InlineData(SegmentIntegrityHandling.IgnoreAncillary)]
    [InlineData(SegmentIntegrityHandling.IgnoreImageData)]
    public void Decode_Rle8RunPastLastPixel_DecodesCompleteImage(SegmentIntegrityHandling integrityHandling)
    {
        // One encoded run of 6 pixels with palette index 1, for a 2 x 2 image of 4 pixels.
        byte[] payload = CreateRle8Bitmap(2, 2, [6, 1, 0, 1]);
        DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = integrityHandling };

        using Image<Rgba32> image = Image.Load<Rgba32>(options, payload);

        Rgba32 red = new(255, 0, 0, 255);
        Assert.Equal(red, image[0, 0]);
        Assert.Equal(red, image[1, 0]);
        Assert.Equal(red, image[0, 1]);
        Assert.Equal(red, image[1, 1]);
    }

    /// <summary>
    /// RLE data that ends before the last pixel throws in the Strict and IgnoreAncillary modes. In the IgnoreImageData
    /// mode, the decoder keeps the pixels decoded before the end.
    /// </summary>
    [Fact]
    public void Decode_TruncatedRle8_UsesImageDataIntegrityPolicy()
    {
        // One encoded run of 2 pixels with palette index 1 fills the first stored row, the bottom image row.
        // The data then ends before the second stored row.
        byte[] payload = CreateRle8Bitmap(2, 2, [2, 1]);

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = integrity };
            if (integrity != SegmentIntegrityHandling.IgnoreImageData)
            {
                Assert.Throws<InvalidImageContentException>(() =>
                {
                    using Image<Rgba32> image = Image.Load<Rgba32>(options, payload);
                });

                continue;
            }

            using Image<Rgba32> image = Image.Load<Rgba32>(options, payload);

            // The decoded row keeps its color. The row that the data does not reach keeps the cleared image buffer.
            Rgba32[] expectedPixels = [default, default, Red, Red];
            using Image<Rgba32> expected = Image.LoadPixelData<Rgba32>(expectedPixels, 2, 2);
            ImageComparer.Exact.VerifySimilarity(expected, image);
        }
    }

    /// <summary>
    /// An RLE4 absolute run that a row end splits after an odd pixel count continues on the low nibble of a byte.
    /// </summary>
    [Fact]
    public void Decode_Rle4AbsoluteRunAcrossRowEnd_KeepsNibbleOrder()
    {
        // A 3 x 2 image. The absolute run has 5 indices: 1, 2, 3, 1, 2, packed two in each byte, high nibble first.
        // The 3 bytes of run data have one pad byte. Pixels 0 to 2 fill the first stored row (the bottom image row).
        // Pixel 3, the low nibble of the second byte, starts the second stored row. End of bitmap skips the last pixel.
        byte[] payload = CreateBitmap(3, 2, 4, Rle4Compression, [], Rle4Palette, [0, 5, 0x12, 0x31, 0x20, 0, 0, 1]);

        using Image<Rgba32> image = Image.Load<Rgba32>(payload);

        Assert.Equal(Red, image[0, 1]);
        Assert.Equal(Green, image[1, 1]);
        Assert.Equal(Blue, image[2, 1]);
        Assert.Equal(Red, image[0, 0]);
        Assert.Equal(Green, image[1, 0]);
        Assert.Equal(OpaqueBlack, image[2, 0]);
    }

    /// <summary>
    /// An RLE4 encoded run alternates its two nibbles over the full run, also when a row end splits the run after an
    /// odd pixel count.
    /// </summary>
    [Fact]
    public void Decode_Rle4EncodedRunAcrossRowEnd_KeepsAlternation()
    {
        // A 3 x 2 image. The encoded run has 5 pixels of the indices 1, 2, 1, 2, 1. Pixels 0 to 2 fill the first stored
        // row (the bottom image row). Pixel 3 (index 2) starts the second stored row. End of bitmap skips the last pixel.
        byte[] payload = CreateBitmap(3, 2, 4, Rle4Compression, [], Rle4Palette, [5, 0x12, 0, 1]);

        using Image<Rgba32> image = Image.Load<Rgba32>(payload);

        Assert.Equal(Red, image[0, 1]);
        Assert.Equal(Green, image[1, 1]);
        Assert.Equal(Red, image[2, 1]);
        Assert.Equal(Green, image[0, 0]);
        Assert.Equal(Red, image[1, 0]);
        Assert.Equal(OpaqueBlack, image[2, 0]);
    }

    /// <summary>
    /// ImageMagick also compresses the padding of each RLE8 row, so the runs of a line hold more pixels than the image width.
    /// The end of line starts the next row, and the next line replaces the extra pixels.
    /// </summary>
    [Fact]
    public void Decode_Rle8LineWithRowPadding_DiscardsPadding()
    {
        // ImageMagick 6.9.12 wrote this data for a 5 x 3 image. The runs of each line have 8 pixels.
        byte[] payload = CreateRle8Bitmap(
            5,
            3,
            [
                3, 1, 5, 0, 0, 0,
                1, 1, 2, 0, 1, 1, 4, 0, 0, 0,
                1, 0, 2, 1, 1, 0, 1, 1, 3, 0, 0, 0,
                0, 1
            ]);

        using Image<Rgba32> image = Image.Load<Rgba32>(payload);

        Rgba32[] expectedPixels =
        [
            OpaqueBlack, Red, Red, OpaqueBlack, Red,
            Red, OpaqueBlack, OpaqueBlack, Red, OpaqueBlack,
            Red, Red, Red, OpaqueBlack, OpaqueBlack
        ];

        using Image<Rgba32> expected = Image.LoadPixelData<Rgba32>(expectedPixels, 5, 3);
        ImageComparer.Exact.VerifySimilarity(expected, image);
    }

    /// <summary>
    /// In a narrow image, the padding of a line can continue past the last pixel before the last line starts.
    /// </summary>
    [Fact]
    public void Decode_Rle8PaddingPastLastPixel_ReadsRemainingLines()
    {
        // ImageMagick 6.9.12 wrote this data for a 1 x 3 image. The runs of each line have 4 pixels.
        byte[] payload = CreateRle8Bitmap(1, 3, [1, 1, 3, 0, 0, 0, 4, 0, 0, 0, 1, 1, 3, 0, 0, 0, 0, 1]);

        using Image<Rgba32> image = Image.Load<Rgba32>(payload);

        Assert.Equal(Red, image[0, 0]);
        Assert.Equal(OpaqueBlack, image[0, 1]);
        Assert.Equal(Red, image[0, 2]);
    }

    /// <summary>
    /// An end of line after a delta ends the row that the delta moved to.
    /// </summary>
    [Fact]
    public void Decode_Rle8EndOfLineAfterDelta_EndsRowOfDelta()
    {
        // A 2 x 3 image. The first line has one red pixel, a delta of one row, and one more red pixel. The second line is the
        // last stored row (the top image row) and is red.
        byte[] payload = CreateRle8Bitmap(2, 3, [1, 1, 0, 2, 0, 1, 1, 1, 0, 0, 2, 1, 0, 1]);

        using Image<Rgba32> image = Image.Load<Rgba32>(payload);

        Rgba32[] expectedPixels = [Red, Red, OpaqueBlack, Red, Red, OpaqueBlack];
        using Image<Rgba32> expected = Image.LoadPixelData<Rgba32>(expectedPixels, 2, 3);
        ImageComparer.Exact.VerifySimilarity(expected, image);
    }

    /// <summary>
    /// A line without pixels skips a full row.
    /// </summary>
    [Fact]
    public void Decode_Rle8EmptyLine_SkipsRow()
    {
        // A 2 x 3 image. The first line (the bottom image row) and the last line are red. The line between them has only an
        // end of line.
        byte[] payload = CreateRle8Bitmap(2, 3, [2, 1, 0, 0, 0, 0, 2, 1, 0, 1]);

        using Image<Rgba32> image = Image.Load<Rgba32>(payload);

        Rgba32[] expectedPixels = [Red, Red, OpaqueBlack, OpaqueBlack, Red, Red];
        using Image<Rgba32> expected = Image.LoadPixelData<Rgba32>(expectedPixels, 2, 3);
        ImageComparer.Exact.VerifySimilarity(expected, image);
    }

    /// <summary>
    /// An end of line discards the pixels of an RLE4 run that are past the end of the row.
    /// </summary>
    /// <param name="run">The run of the first line. It starts with the indices 1, 2 and 1, and has 5 pixels.</param>
    [Theory]
    [InlineData(new byte[] { 0, 5, 0x12, 0x13, 0x20, 0 })]
    [InlineData(new byte[] { 5, 0x12 })]
    public void Decode_Rle4RunPastRowEndBeforeEndOfLine_DiscardsExtraPixels(byte[] run)
    {
        // A 3 x 2 image. An end of line follows the run. The second line (the top image row) has one pixel with index 3.
        // End of bitmap skips the last two pixels.
        byte[] payload = CreateBitmap(3, 2, 4, Rle4Compression, [], Rle4Palette, [.. run, 0, 0, 1, 0x33, 0, 1]);

        using Image<Rgba32> image = Image.Load<Rgba32>(payload);

        Rgba32[] expectedPixels = [Blue, OpaqueBlack, OpaqueBlack, Red, Green, Red];
        using Image<Rgba32> expected = Image.LoadPixelData<Rgba32>(expectedPixels, 3, 2);
        ImageComparer.Exact.VerifySimilarity(expected, image);
    }

    /// <summary>
    /// BI_RGB does not use the fourth byte of a 32-bit pixel. Thus a bitmap with a version 3 header is opaque, also when
    /// that byte is not 0. Identify and Decode both give the color type without alpha.
    /// </summary>
    [Fact]
    public void Decode_Rgb32V3_IgnoresFourthByte()
    {
        // A 1 x 2 image of B, G, R and fourth-byte pixels. The first stored row (the bottom image row) is red with 0. The
        // second stored row (the top image row) is blue with 128.
        byte[] payload = CreateBitmap(1, 2, 32, RgbCompression, [], [], [0, 0, 255, 0, 255, 0, 0, 128]);

        ImageInfo info = Image.Identify(payload);
        using Image<Rgba32> image = Image.Load<Rgba32>(payload);

        // Both rows are opaque. The top image row is blue, and the bottom image row is red.
        Rgba32[] expectedPixels = [Blue, Red];
        using Image<Rgba32> expected = Image.LoadPixelData<Rgba32>(expectedPixels, 1, 2);
        ImageComparer.Exact.VerifySimilarity(expected, image);
        Assert.Equal(BmpColorType.Bgr, info.Metadata.GetBmpMetadata().ColorType);
        Assert.Equal(BmpColorType.Bgr, image.Metadata.GetBmpMetadata().ColorType);
    }

    /// <summary>
    /// A 16-bit bitmap with an alpha mask takes its alpha from that mask. A 4-bit channel widens to 8 bits by bit
    /// replication, so 0b1000 becomes 0b1000_1000.
    /// </summary>
    [Fact]
    public void Decode_Bitfields16WithAlphaMask_UsesAlpha()
    {
        // A 1 x 1 image with 4-4-4-4 A, R, G, B masks. The sample 0x8F00 has red 15 and alpha 8. The row is 2 bytes
        // with 2 bytes of padding.
        byte[] payload = CreateBitmap(1, 1, 16, AlphaBitFieldsCompression, [0x0F00, 0x00F0, 0x000F, 0xF000], [], [0x00, 0x8F, 0, 0]);

        using Image<Rgba32> image = Image.Load<Rgba32>(payload);

        Assert.Equal(new Rgba32(255, 0, 0, 136), image[0, 0]);
    }

    /// <summary>
    /// A 32-bit bitmap with channel masks of fewer than 8 bits widens each channel to 8 bits by bit replication. The
    /// Bgra32 decode writes the same color as the Rgba32 decode.
    /// </summary>
    [Fact]
    public void Decode_Bitfields32WithFiveBitMasks_WidensChannels()
    {
        // A 1 x 1 image with 5-5-5 masks. The sample 0x7E01 has red 31, green 16 and blue 1.
        // Bit replication gives 31 -> 255, 16 -> 132 (0b10000_100) and 1 -> 8 (0b00001_000). No alpha mask: opaque.
        byte[] payload = CreateBitmap(1, 1, 32, BitFieldsCompression, [0x7C00, 0x03E0, 0x001F], [], [0x01, 0x7E, 0, 0]);

        using Image<Rgba32> rgba = Image.Load<Rgba32>(payload);
        using Image<Bgra32> bgra = Image.Load<Bgra32>(payload);

        Assert.Equal(new Rgba32(255, 132, 8, 255), rgba[0, 0]);
        Assert.Equal(new Bgra32(255, 132, 8, 255), bgra[0, 0]);
    }

    /// <summary>
    /// RGB data that ends before the last row throws in the Strict and IgnoreAncillary modes. In the IgnoreImageData
    /// mode, the decoder keeps the rows decoded before the end.
    /// </summary>
    [Fact]
    public void Decode_TruncatedRgb24_UsesImageDataIntegrityPolicy()
    {
        // A 2 x 2 image with only the first stored row (the bottom image row): red, green, then 2 bytes of padding.
        byte[] payload = CreateBitmap(2, 2, 24, RgbCompression, [], [], [0, 0, 255, 0, 255, 0, 0, 0]);

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = integrity };
            if (integrity != SegmentIntegrityHandling.IgnoreImageData)
            {
                Assert.Throws<InvalidImageContentException>(() =>
                {
                    using Image<Rgba32> image = Image.Load<Rgba32>(options, payload);
                });

                continue;
            }

            using Image<Rgba32> image = Image.Load<Rgba32>(options, payload);

            // The stored row is the bottom image row. The top image row keeps the cleared image buffer.
            Rgba32[] expectedPixels = [default, default, Red, Green];
            using Image<Rgba32> expected = Image.LoadPixelData<Rgba32>(expectedPixels, 2, 2);
            ImageComparer.Exact.VerifySimilarity(expected, image);
        }
    }

    [Theory]
    [WithFileCollection(nameof(MiscBmpFiles), PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecode_MiscellaneousBitmaps<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);

        if (TestEnvironment.IsWindows)
        {
            image.CompareToOriginal(provider);
        }
    }

    [Theory]
    [WithFile(Car, PixelTypes.Rgba32)]
    [WithFile(F, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecode_MiscellaneousBitmaps_WithLimitedAllocatorBufferCapacity(
        TestImageProvider<Rgba32> provider)
    {
        static void RunTest(string providerDump, string nonContiguousBuffersStr)
        {
            TestImageProvider<Rgba32> provider = BasicSerializer.Deserialize<TestImageProvider<Rgba32>>(providerDump);

            provider.LimitAllocatorBufferCapacity().InPixelsSqrt(100);

            using Image<Rgba32> image = provider.GetImage(BmpDecoder.Instance);
            image.DebugSave(provider, nonContiguousBuffersStr);

            if (TestEnvironment.IsWindows)
            {
                image.CompareToOriginal(provider);
            }
        }

        string providerDump = BasicSerializer.Serialize(provider);
        RemoteExecutor.Invoke(RunTest, providerDump, "Disco").Dispose();
    }

    [Theory]
    [WithFile(Bit32Rgb, PixelTypes.Rgba32)]
    [WithFile(Bit16, PixelTypes.Rgba32)]
    public void BmpDecoder_DegenerateMemoryRequest_ShouldTranslateTo_ImageFormatException<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        provider.LimitAllocatorBufferCapacity().InPixelsSqrt(10);
        InvalidImageContentException ex = Assert.Throws<InvalidImageContentException>(() => provider.GetImage(BmpDecoder.Instance));
        Assert.IsType<InvalidMemoryOperationException>(ex.InnerException);
    }

    [Theory]
    [WithFileCollection(nameof(BitfieldsBmpFiles), PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecodeBitfields<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToReferenceOutput(provider);
    }

    [Theory]
    [WithFile(Bit16Inverted, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecode_16Bit_Inverted<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToReferenceOutput(provider);
    }

    [Theory]
    [WithFile(Bit8Inverted, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecode_8Bit_Inverted<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider);
    }

    [Theory]
    [WithFile(Bit1, PixelTypes.Rgba32)]
    [WithFile(Bit1Pal1, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecode_1Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, new SystemDrawingReferenceDecoder(BmpFormat.Instance));
    }

    [Theory]
    [WithFile(Bit2, PixelTypes.Rgba32)]
    [WithFile(Bit2Color, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecode_2Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);

        // Reference decoder cant decode 2-bit, compare to reference output instead.
        image.CompareToReferenceOutput(provider, extension: "png");
    }

    [Theory]
    [WithFile(Bit4, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecode_4Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider);
    }

    [Theory]
    [WithFile(Bit8, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecode_8Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider);
    }

    [Theory]
    [WithFile(Bit16, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecode_16Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);

        // The Direct3D UNORM rules give a 5-bit channel c as round(c * 255 / 31). System.Drawing widens by bit
        // replication, which differs by 1 for some values, so the reference is the UNORM decode of the file.
        image.CompareToReferenceOutput(provider);
    }

    [Theory]
    [WithFile(Bit32Rgb, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecode_32Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider);
    }

    [Theory]
    [WithFile(Rgba32v4, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecode_32BitV4Header_Fast<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider);
    }

    [Theory]
    [WithFile(RLE4Cut, PixelTypes.Rgba32)]
    [WithFile(RLE4Delta, PixelTypes.Rgba32)]
    [WithFile(Rle4Delta320240, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecode_RunLengthEncoded_4Bit_WithDelta<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        RleSkippedPixelHandling skippedPixelHandling = RleSkippedPixelHandling.Black;
        BmpDecoderOptions options = new(new DecoderOptions(Configuration.Default)) { RleSkippedPixelHandling = skippedPixelHandling };

        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance, options);
        image.DebugSave(provider);
        image.CompareToReferenceOutput(provider);
    }

    [Theory]
    [WithFile(RLE4, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecode_RunLengthEncoded_4Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        RleSkippedPixelHandling skippedPixelHandling = TestEnvironment.IsWindows ? RleSkippedPixelHandling.Black : RleSkippedPixelHandling.FirstColorOfPalette;
        BmpDecoderOptions options = new(new DecoderOptions(Configuration.Default)) { RleSkippedPixelHandling = skippedPixelHandling };

        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance, options);
        image.DebugSave(provider);
        image.CompareToOriginal(provider);
    }

    [Theory]
    [WithFile(RLE8Cut, PixelTypes.Rgba32)]
    [WithFile(RLE8Delta, PixelTypes.Rgba32)]
    [WithFile(Rle8Delta320240, PixelTypes.Rgba32)]
    [WithFile(Rle8Blank160120, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecode_RunLengthEncoded_8Bit_WithDelta_SystemDrawingRefDecoder<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        BmpDecoderOptions options = new(new DecoderOptions(Configuration.Default)) { RleSkippedPixelHandling = RleSkippedPixelHandling.Black };
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance, options);
        image.DebugSave(provider);
        if (TestEnvironment.IsWindows)
        {
            image.CompareToOriginal(provider, new SystemDrawingReferenceDecoder(BmpFormat.Instance));
        }
    }

    // An RLE-compressed image that uses “delta” codes, to skip over some pixels.
    [Theory]
    [WithFile(RLE8Delta, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecode_RunLengthEncoded_8Bit_WithDelta_MagickRefDecoder<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        BmpDecoderOptions options = new(new DecoderOptions(Configuration.Default)) { RleSkippedPixelHandling = RleSkippedPixelHandling.FirstColorOfPalette };
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance, options);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, MagickReferenceDecoder.Png);
    }

    // An RLE-compressed image that uses “delta” codes, and early EOL & EOBMP markers, to skip over some pixels.
    [Theory]
    [WithFile(RLE8Cut, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecode_RunLengthEncoded_8Bit_WithDeltaAndEOL_MagickRefDecoder<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        BmpDecoderOptions options = new(new DecoderOptions(Configuration.Default)) { RleSkippedPixelHandling = RleSkippedPixelHandling.FirstColorOfPalette };
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance, options);
        image.DebugSave(provider);
        image.CompareToReferenceOutput(provider);
    }

    [Theory]
    [WithFile(RLE8, PixelTypes.Rgba32, false)]
    [WithFile(RLE8, PixelTypes.Rgba32, true)]
    public void BmpDecoder_CanDecode_RunLengthEncoded_8Bit<TPixel>(TestImageProvider<TPixel> provider, bool enforceDiscontiguousBuffers)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (enforceDiscontiguousBuffers)
        {
            provider.LimitAllocatorBufferCapacity().InBytesSqrt(400);
        }

        BmpDecoderOptions options = new(new DecoderOptions(Configuration.Default)) { RleSkippedPixelHandling = RleSkippedPixelHandling.FirstColorOfPalette };
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance, options);
        image.DebugSave(provider, enforceDiscontiguousBuffers);
        image.CompareToOriginal(provider, MagickReferenceDecoder.Png);
    }

    [Theory]
    [WithFile(RLE8Inverted, PixelTypes.Rgba32, false)]
    [WithFile(RLE8Inverted, PixelTypes.Rgba32, true)]
    public void BmpDecoder_CanDecode_RunLengthEncoded_8Bit_Inverted<TPixel>(TestImageProvider<TPixel> provider, bool enforceDiscontiguousBuffers)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (enforceDiscontiguousBuffers)
        {
            provider.LimitAllocatorBufferCapacity().InBytesSqrt(400);
        }

        BmpDecoderOptions options = new(new DecoderOptions(Configuration.Default)) { RleSkippedPixelHandling = RleSkippedPixelHandling.FirstColorOfPalette };
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance, options);
        image.DebugSave(provider, enforceDiscontiguousBuffers);

        // The Reference decoder does not support decoding compressed bmp which are inverted (with negative height).
        image.CompareToReferenceOutput(provider);
    }

    [Theory]
    [WithFile(RLE24, PixelTypes.Rgba32, false)]
    [WithFile(RLE24Cut, PixelTypes.Rgba32, false)]
    [WithFile(RLE24Delta, PixelTypes.Rgba32, false)]
    [WithFile(RLE24, PixelTypes.Rgba32, true)]
    [WithFile(RLE24Cut, PixelTypes.Rgba32, true)]
    [WithFile(RLE24Delta, PixelTypes.Rgba32, true)]
    public void BmpDecoder_CanDecode_RunLengthEncoded_24Bit<TPixel>(TestImageProvider<TPixel> provider, bool enforceNonContiguous)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (enforceNonContiguous)
        {
            provider.LimitAllocatorBufferCapacity().InBytesSqrt(400);
        }

        BmpDecoderOptions options = new(new DecoderOptions(Configuration.Default)) { RleSkippedPixelHandling = RleSkippedPixelHandling.Black };
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance, options);
        image.DebugSave(provider, enforceNonContiguous);

        // Neither System.Drawing nor MagickReferenceDecoder decode this file.
        // Compare to reference output instead.
        image.CompareToReferenceOutput(provider, extension: "png");
    }

    [Theory]
    [WithFile(RgbaAlphaBitfields, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecodeAlphaBitfields<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);

        // Neither System.Drawing nor MagickReferenceDecoder decode this file.
        // Compare to reference output instead.
        image.CompareToReferenceOutput(provider, extension: "png");
    }

    [Theory]
    [WithFile(Bit32Rgba, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecodeBitmap_WithAlphaChannel<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, MagickReferenceDecoder.Png);
    }

    [Theory]
    [WithFile(Rgba321010102, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecodeBitfields_WithUnusualBitmasks<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);

        // Choosing large tolerance of 6.1 here, because for some reason with the MagickReferenceDecoder the alpha channel
        // seems to be wrong. This bitmap has an alpha channel of two bits. In many cases this alpha channel has a value of 3,
        // which should be remapped to 255 for RGBA32, but the magick decoder has a value of 191 set.
        // The total difference without the alpha channel is still: 0.0204%
        // Exporting the image as PNG with GIMP yields to the same result as the ImageSharp implementation.
        image.CompareToOriginal(provider, ImageComparer.TolerantPercentage(6.1f), MagickReferenceDecoder.Png);
    }

    [Theory]
    [WithFile(WinBmpv2, PixelTypes.Rgba32)]
    [WithFile(CoreHeader, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecodeBmpv2<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);

        // Do not validate. Reference files will fail validation.
        image.CompareToOriginal(provider, new MagickReferenceDecoder(PngFormat.Instance, false));
    }

    [Theory]
    [WithFile(WinBmpv3, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecodeBmpv3<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider);
    }

    [Theory]
    [WithFile(Rgb24LargePalette, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecodeLargeDirectColorPalette<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);
        if (TestEnvironment.IsWindows)
        {
            image.CompareToOriginal(provider);
        }
    }

    [Theory]

    // This indexed palette declares 300 entries at 8 bpp, exceeding the format's 256-entry limit.
    [WithFile(OversizedPalette, PixelTypes.Rgba32)]

    // This 8-bit core-header palette contains only 252 entries instead of the full 256-entry table.
    [WithFile(LessThanFullSizedPalette, PixelTypes.Rgba32)]
    [WithFile(InvalidPaletteSize, PixelTypes.Rgba32)]
    public void BmpDecoder_ThrowsInvalidImageContentException_OnInvalidPaletteSize<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
        => Assert.Throws<InvalidImageContentException>(() =>
        {
            using (provider.GetImage(BmpDecoder.Instance))
            {
            }
        });

    [Theory]
    [WithFile(Rgb24jpeg, PixelTypes.Rgba32)]
    [WithFile(Rgb24png, PixelTypes.Rgba32)]
    public void BmpDecoder_ThrowsNotSupportedException_OnUnsupportedBitmaps<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
        => Assert.Throws<NotSupportedException>(() =>
        {
            using (provider.GetImage(BmpDecoder.Instance))
            {
            }
        });

    [Theory]
    [WithFile(Rgb32h52AdobeV3, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecodeAdobeBmpv3<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, MagickReferenceDecoder.Png);
    }

    [Theory]
    [WithFile(Rgba32bf56AdobeV3, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecodeAdobeBmpv3_WithAlpha<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, MagickReferenceDecoder.Png);
    }

    [Theory]
    [WithFile(WinBmpv4, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecodeBmpv4<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider);
    }

    [Theory]
    [WithFile(WinBmpv5, PixelTypes.Rgba32)]
    [WithFile(V5Header, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecodeBmpv5<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider);
    }

    [Theory]
    [WithFile(Pal8Offset, PixelTypes.Rgba32)]
    public void BmpDecoder_RespectsFileHeaderOffset<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider);
    }

    [Theory]
    [WithFile(F, CommonNonDefaultPixelTypes)]
    public void BmpDecoder_IsNotBoundToSinglePixelType<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider);
    }

    [Theory]
    [WithFile(Bit8Palette4, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecode4BytePerEntryPalette<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider);
    }

    [Theory]
    [InlineData(Bit32Rgb, 32)]
    [InlineData(Bit32Rgba, 32)]
    [InlineData(Car, 24)]
    [InlineData(F, 24)]
    [InlineData(NegHeight, 24)]
    [InlineData(Bit16, 16)]
    [InlineData(Bit16Inverted, 16)]
    [InlineData(Bit8, 8)]
    [InlineData(Bit8Inverted, 8)]
    [InlineData(Bit4, 4)]
    [InlineData(Bit1, 1)]
    [InlineData(Bit1Pal1, 1)]
    public void Identify_DetectsCorrectPixelType(string imagePath, int expectedPixelSize)
    {
        TestFile testFile = TestFile.Create(imagePath);
        using MemoryStream stream = new(testFile.Bytes, false);
        ImageInfo imageInfo = Image.Identify(stream);
        Assert.NotNull(imageInfo);
        Assert.Equal(expectedPixelSize, imageInfo.PixelType.BitsPerPixel);
    }

    [Theory]
    [InlineData(Bit32Rgb, 127, 64)]
    [InlineData(Car, 600, 450)]
    [InlineData(Bit16, 127, 64)]
    [InlineData(Bit16Inverted, 127, 64)]
    [InlineData(Bit8, 127, 64)]
    [InlineData(Bit8Inverted, 127, 64)]
    [InlineData(RLE8, 491, 272)]
    [InlineData(RLE8Inverted, 491, 272)]
    public void Identify_DetectsCorrectWidthAndHeight(string imagePath, int expectedWidth, int expectedHeight)
    {
        TestFile testFile = TestFile.Create(imagePath);
        using MemoryStream stream = new(testFile.Bytes, false);
        ImageInfo imageInfo = Image.Identify(stream);
        Assert.NotNull(imageInfo);
        Assert.Equal(expectedWidth, imageInfo.Width);
        Assert.Equal(expectedHeight, imageInfo.Height);
    }

    [Theory]
    [MemberData(nameof(RatioFiles))]
    public void Decode_VerifyRatio(string imagePath, int xResolution, int yResolution, PixelResolutionUnit resolutionUnit)
    {
        TestFile testFile = TestFile.Create(imagePath);
        using MemoryStream stream = new(testFile.Bytes, false);

        using Image<Rgba32> image = BmpDecoder.Instance.Decode<Rgba32>(DecoderOptions.Default, stream);
        ImageMetadata meta = image.Metadata;
        Assert.Equal(xResolution, meta.HorizontalResolution);
        Assert.Equal(yResolution, meta.VerticalResolution);
        Assert.Equal(resolutionUnit, meta.ResolutionUnits);
    }

    [Theory]
    [WithFile(Os2v2Short, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecode_Os2v2XShortHeader<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);

        // Neither System.Drawing or MagickReferenceDecoder can correctly decode this file.
        // Compare to reference output instead.
        image.CompareToReferenceOutput(provider, extension: "png");
    }

    [Theory]
    [WithFile(Os2v2, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecode_Os2v2Header<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);

        // System.Drawing can not decode this image. MagickReferenceDecoder can decode it,
        // Compare to reference output instead.
        image.CompareToReferenceOutput(provider, extension: "png");
    }

    /// <summary>
    /// The bmpsuite file pal1huffmsb.bmp holds the image of pal1wb.bmp as OS/2 Huffman 1D data, which libtiff wrote. The
    /// two files decode to the same pixels.
    /// </summary>
    [Fact]
    public void BmpDecoder_CanDecode_Os2v2Huffman1D()
    {
        using Image<Rgba32> expected = Image.Load<Rgba32>(TestFile.Create(Bit1WhiteBlack).Bytes);
        using Image<Rgba32> image = Image.Load<Rgba32>(TestFile.Create(Os2v2Huffman1D).Bytes);

        BmpMetadata metadata = image.Metadata.GetBmpMetadata();
        Assert.Equal(BmpInfoHeaderType.Os2Version2, metadata.InfoHeaderType);
        Assert.Equal(BmpCompression.Huffman1D, metadata.Compression);
        ImageComparer.Exact.VerifySimilarity(expected, image);
    }

    /// <summary>
    /// Fill bits can come before each EOL code. See ITU-T T.4 (07/2003), section 4.1.3, page 4:
    /// https://www.itu.int/rec/T-REC-T.4
    /// The test puts 52 fill bits before the first EOL code of the bmpsuite file. Thus the fill bits and the EOL code are
    /// 64 bits. The data decodes to the same pixels.
    /// </summary>
    [Fact]
    public void Decode_Huffman1DLongFill_DecodesSameRows()
    {
        // The data starts with the EOL code on a byte boundary. A shift of the data by 52 bits puts 52 zero bits before
        // it. bfOffBits is at byte 10 of the file header.
        byte[] data = TestFile.Create(Os2v2Huffman1D).Bytes;
        int offset = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(10));
        System.Numerics.BigInteger bits = new(data.AsSpan(offset), true, true);
        int length = data.Length - offset;
        byte[] shifted = (bits << (((length + 7) * 8) - (length * 8) - 52)).ToByteArray(true, true);

        // The shift adds 52 bits, so the data needs 7 more bytes, and the last 4 bits are zero padding.
        byte[] filled = new byte[offset + length + 7];
        data.AsSpan(0, offset).CopyTo(filled);
        shifted.CopyTo(filled.AsSpan(filled.Length - shifted.Length));

        using Image<Rgba32> expected = Image.Load<Rgba32>(TestFile.Create(Bit1WhiteBlack).Bytes);
        using Image<Rgba32> image = Image.Load<Rgba32>(filled);

        ImageComparer.Exact.VerifySimilarity(expected, image);
    }

    /// <summary>
    /// Huffman 1D data that ends early throws in the Strict and IgnoreAncillary modes, as RGB and RLE data that ends
    /// early does. In the IgnoreImageData mode, the decoder keeps the rows decoded before the end.
    /// </summary>
    [Fact]
    public void Decode_TruncatedHuffman1D_UsesImageDataIntegrityPolicy()
    {
        // bfOffBits is at byte 10 of the file header. The rows are stored from the bottom up, and pal1wb.bmp holds the
        // same image.
        byte[] data = TestFile.Create(Os2v2Huffman1D).Bytes;
        int offset = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(10));
        using Image<Rgba32> reference = Image.Load<Rgba32>(TestFile.Create(Bit1WhiteBlack).Bytes);
        int width = reference.Width;
        int height = reference.Height;

        // An EOL code comes before the first row and after each row. Thus EOL code n + 1 ends stored row n.
        int completeRows = height / 2;
        long cutBit = FindEolEnd(data.AsSpan(offset), completeRows + 1);

        // Keep the data up to the byte that holds the last bit of that EOL code. The bits after the EOL code in that byte
        // become 0, as fill bits. Thus the data ends after the EOL code, and it holds no code of the next row.
        byte[] truncated = data[..(offset + (int)(cutBit >> 3) + 1)];
        truncated[^1] &= (byte)(0xFF << (7 - (int)(cutBit & 7)));

        // The stored rows before the end are the bottom rows of the image. The other rows keep the cleared image buffer.
        using Image<Rgba32> decodedRows = reference.Clone(x => x.Crop(new Rectangle(0, height - completeRows, width, completeRows)));
        using Image<Rgba32> expected = new(width, height);
        expected.Mutate(x => x.DrawImage(decodedRows, new Point(0, height - completeRows), PixelColorBlendingMode.Normal, PixelAlphaCompositionMode.Src, 1F));

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = integrity };
            if (integrity != SegmentIntegrityHandling.IgnoreImageData)
            {
                Assert.Throws<InvalidImageContentException>(() =>
                {
                    using Image<Rgba32> image = Image.Load<Rgba32>(options, truncated);
                });

                continue;
            }

            using Image<Rgba32> image = Image.Load<Rgba32>(options, truncated);
            ImageComparer.Exact.VerifySimilarity(expected, image);
        }
    }

    /// <summary>
    /// A row that starts with bits that are no code is damaged. The decoder skips the bits up to the next EOL code, and
    /// the row keeps its cleared bits, which select color 0. The other rows keep their places. The damage throws in the
    /// Strict and IgnoreAncillary modes.
    /// </summary>
    [Fact]
    public void Decode_Huffman1DRowWithoutCode_KeepsOtherRows()
    {
        // bfOffBits is at byte 10 of the file header. The rows are stored from the bottom up, and pal1wb.bmp holds the
        // same image.
        byte[] data = TestFile.Create(Os2v2Huffman1D).Bytes;
        int offset = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(10));
        using Image<Rgba32> reference = Image.Load<Rgba32>(TestFile.Create(Bit1WhiteBlack).Bytes);
        int width = reference.Width;
        int height = reference.Height;

        // Stored row n starts after EOL code n + 1. Its first 10 code bits become 9 zero bits and a 1 bit. No run code
        // starts with 8 or more zero bits, and an EOL code has 11. Each row of 127 pixels has more than 10 code bits, so
        // the change stays inside the row.
        Assert.Equal(127, width);
        int damagedRow = height / 2;
        long start = FindEolEnd(data.AsSpan(offset), damagedRow + 1) + 1;
        byte[] damaged = (byte[])data.Clone();
        for (int i = 0; i < 10; i++)
        {
            long bit = start + i;
            int index = offset + (int)(bit >> 3);
            int mask = 0x80 >> (int)(bit & 7);
            damaged[index] = (byte)(i == 9 ? damaged[index] | mask : damaged[index] & ~mask);
        }

        // The OS/2 v2 color table follows the 14-byte file header and the info header, whose size is the first field of
        // the info header. Each entry is B, G, R and one reserved byte.
        int colorTable = 14 + BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(14));
        Rgba32 color0 = new(data[colorTable + 2], data[colorTable + 1], data[colorTable], byte.MaxValue);
        using Image<Rgba32> clearedRow = new(width, 1, color0);
        using Image<Rgba32> expected = reference.Clone(x => x.DrawImage(clearedRow, new Point(0, height - 1 - damagedRow), 1F));

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = integrity };
            if (integrity != SegmentIntegrityHandling.IgnoreImageData)
            {
                Assert.Throws<InvalidImageContentException>(() =>
                {
                    using Image<Rgba32> image = Image.Load<Rgba32>(options, damaged);
                });

                continue;
            }

            using Image<Rgba32> image = Image.Load<Rgba32>(options, damaged);
            ImageComparer.Exact.VerifySimilarity(expected, image);
        }
    }

    [Theory]
    [WithFile(Os2BitmapArray, PixelTypes.Rgba32)]
    [WithFile(Os2BitmapArray9s, PixelTypes.Rgba32)]
    [WithFile(Os2BitmapArrayDiamond, PixelTypes.Rgba32)]
    [WithFile(Os2BitmapArraySkater, PixelTypes.Rgba32)]
    [WithFile(Os2BitmapArraySpade, PixelTypes.Rgba32)]
    [WithFile(Os2BitmapArraySunflower, PixelTypes.Rgba32)]
    [WithFile(Os2BitmapArrayMarble, PixelTypes.Rgba32)]
    [WithFile(Os2BitmapArrayWarpd, PixelTypes.Rgba32)]
    [WithFile(Os2BitmapArrayPines, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecode_Os2BitmapArray<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);

        // Neither System.Drawing or MagickReferenceDecoder can correctly decode this file.
        // Compare to reference output instead.
        image.CompareToReferenceOutput(provider, extension: "png");
    }

    [Theory]
    [WithFile(Issue2696, PixelTypes.Rgba32)]
    public void BmpDecoder_ThrowsException_Issue2696<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        InvalidImageContentException ex = Assert.Throws<InvalidImageContentException>(() =>
            {
                using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
            });
        Assert.IsType<InvalidMemoryOperationException>(ex.InnerException);
    }

    // https://github.com/SixLabors/ImageSharp/issues/3067
    [Fact]
    public void BmpDecoder_ThrowsException_Issue3067()
    {
        // Construct minimal BMP with bitsPerPixel = 0
        byte[] bmp = new byte[54];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BitConverter.GetBytes(54).CopyTo(bmp, 2);
        BitConverter.GetBytes(54).CopyTo(bmp, 10);
        BitConverter.GetBytes(40).CopyTo(bmp, 14);
        BitConverter.GetBytes(1).CopyTo(bmp, 18);
        BitConverter.GetBytes(1).CopyTo(bmp, 22);
        BitConverter.GetBytes((short)1).CopyTo(bmp, 26);
        BitConverter.GetBytes((short)0).CopyTo(bmp, 28);  // bitsPerPixel = 0

        using MemoryStream stream = new(bmp);

        Assert.Throws<InvalidImageContentException>(() =>
        {
            using Image image = BmpDecoder.Instance.Decode(DecoderOptions.Default, stream);
        });
    }

    // https://github.com/SixLabors/ImageSharp/issues/3074
    [Fact]
    public void BmpDecoder_ThrowsException_Issue3074()
    {
        // Crafted BMP: pixel data offset = 0x7FFFFFFF, actual file = 35 bytes
        byte[] data =
        [
            0x42, 0x4D,                         // "BM" signature
            0x3A, 0x00, 0x00, 0x00,             // file size: 58
            0x00, 0x00, 0x00, 0x00,             // reserved
            0xFF, 0xFF, 0xFF, 0x7F,             // pixel offset: 0x7FFFFFFF (2,147,483,647)
            0x28, 0x00, 0x00, 0x00,             // DIB header size: 40
            0x01, 0x00, 0x00, 0x00,             // width: 1
            0x01, 0xFF, 0x00, 0x00,             // height: 65281
            0x01, 0x00,                         // color planes: 1
            0x08, 0x00,                         // bits per pixel: 8
            0x00, 0x00, 0x00, 0x00,             // compression: RGB
            0x00, 0x00, 0x00 // (truncated)
        ];

        using MemoryStream stream = new(data);

        Assert.Throws<InvalidImageContentException>(() =>
        {
            using Image<Rgba32> image = Image.Load<Rgba32>(stream);
        });
    }

    /// <summary>
    /// Invalid RGB bit depths cannot define a pixel layout, even when image data errors are ignored.
    /// </summary>
    /// <param name="path">The stored bitmap with an unsupported RGB bit depth.</param>
    [Theory]
    [InlineData(InvalidRgbDepth0)]
    [InlineData(InvalidRgbDepth3)]
    [InlineData(InvalidRgbDepth7)]
    [InlineData(InvalidRgbDepth12)]
    [InlineData(InvalidRgbDepth33)]
    public void BmpDecoder_InvalidUncompressedBitsPerPixel_ThrowsInvalidImageContentException(string path)
    {
        byte[] data = TestFile.Create(path).Bytes;

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = integrity };
            Assert.Throws<InvalidImageContentException>(() => Image.Identify(options, data));
            Assert.Throws<InvalidImageContentException>(() =>
            {
                using Image<Rgba32> image = Image.Load<Rgba32>(options, data);
            });
        }
    }

    /// <summary>
    /// The decoder throws in each mode for header data that ends before the header is complete. It throws before it allocates the pixels. In this test, the
    /// file ends before the three BI_BITFIELDS masks that come after the info header.
    /// </summary>
    [Fact]
    public void BmpDecoder_HeaderDataEndsEarly_ThrowsInvalidImageContentException()
    {
        byte[] data = CreateBitmap(1, 1, 32, BitFieldsCompression, [], [], []);

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = integrity };
            Assert.Throws<InvalidImageContentException>(() => Image.Identify(options, data));
            Assert.Throws<InvalidImageContentException>(() =>
            {
                using Image<Rgba32> image = Image.Load<Rgba32>(options, data);
            });
        }
    }

    /// <summary>
    /// The pixel data starts after the headers. The decoder throws in each mode for an offset inside the headers.
    /// </summary>
    [Fact]
    public void BmpDecoder_PixelOffsetInsideHeaders_ThrowsInvalidImageContentException()
    {
        byte[] data = CreateBitmap(1, 1, 24, RgbCompression, [], [], [0, 0, 255, 0]);

        // The file header stores the pixel data offset at byte 10. Offset 34 is inside the 40-byte info header.
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(10), 34);

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = integrity };
            Assert.Throws<InvalidImageContentException>(() => Image.Identify(options, data));
            Assert.Throws<InvalidImageContentException>(() =>
            {
                using Image<Rgba32> image = Image.Load<Rgba32>(options, data);
            });
        }
    }

    /// <summary>
    /// BI_BITFIELDS is valid only at 16 and 32 bits. The decoder throws in each mode for a 24-bit BI_BITFIELDS header.
    /// </summary>
    [Fact]
    public void BmpDecoder_BitFields24Bit_ThrowsInvalidImageContentException()
    {
        uint[] masks = [BmpConstants.Bgra32Masks.Red, BmpConstants.Bgra32Masks.Green, BmpConstants.Bgra32Masks.Blue];
        byte[] data = CreateBitmap(1, 1, 24, BitFieldsCompression, masks, [], [0, 0, 255, 0]);

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = integrity };
            Assert.Throws<InvalidImageContentException>(() => Image.Identify(options, data));
            Assert.Throws<InvalidImageContentException>(() =>
            {
                using Image<Rgba32> image = Image.Load<Rgba32>(options, data);
            });
        }
    }

    /// <summary>
    /// RGB and bit-field data that ends before the last row throws in the Strict and IgnoreAncillary modes. In the
    /// IgnoreImageData mode, the image has its declared size and keeps the rows decoded before the end.
    /// </summary>
    /// <param name="path">The stored bitmap with incomplete RGB or bit-fields pixel data.</param>
    /// <param name="width">The declared width.</param>
    /// <param name="height">The declared height.</param>
    [Theory]
    [InlineData(TruncatedRgb24LargeImage, 4000, 4000)]
    [InlineData(TruncatedRgb24WideRow, 100000, 1)]
    [InlineData(TruncatedBitFields16, 100000, 1)]
    [InlineData(TruncatedBitFields32, 100000, 1)]
    [InlineData(TruncatedAlphaBitFields32, 100000, 1)]
    public void BmpDecoder_PixelDataSmallerThanDeclared_UsesImageDataIntegrityPolicy(string path, int width, int height)
    {
        byte[] data = TestFile.Create(path).Bytes;

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = integrity };
            if (integrity != SegmentIntegrityHandling.IgnoreImageData)
            {
                Assert.Throws<InvalidImageContentException>(() =>
                {
                    using Image<Rgba32> image = Image.Load<Rgba32>(options, data);
                });

                continue;
            }

            using Image<Rgba32> image = Image.Load<Rgba32>(options, data);

            // Each file has 72 bytes of pixel data, fewer than its first row needs. Thus no row decodes, and each
            // pixel keeps the cleared image buffer.
            Assert.Equal(new Size(width, height), image.Size);
            image.ProcessPixelRows(accessor =>
            {
                for (int y = 0; y < accessor.Height; y++)
                {
                    Assert.Equal(-1, accessor.GetRowSpan(y).IndexOfAnyExcept(default(Rgba32)));
                }
            });
        }
    }

    /// <summary>
    /// Dimensions past the allocator limit fail at the image allocation, as they do for each other decoder.
    /// </summary>
    [Fact]
    public void BmpDecoder_DimensionsPastAllocatorLimit_ThrowsInvalidImageContentException()
    {
        // The file declares 2147483647 x 2147483647 pixels.
        byte[] data = TestFile.Create(TruncatedRgb32MaximumDimensions).Bytes;

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = integrity };

            InvalidImageContentException exception = Assert.Throws<InvalidImageContentException>(() =>
            {
                using Image<Rgba32> image = Image.Load<Rgba32>(options, data);
            });

            Assert.IsType<InvalidMemoryOperationException>(exception.InnerException);
        }
    }

    /// <summary>
    /// Accepts a missing padding byte after the final stored row in either row order.
    /// </summary>
    /// <param name="path">The stored one-column bitmap with a red top pixel and a blue bottom pixel.</param>
    [Theory]
    [InlineData(MissingFinalRowPadding)]
    [InlineData(MissingFinalRowPaddingTopDown)]
    public void BmpDecoder_MissingLastRowPadding_Decodes(string path)
    {
        using Image<Rgb24> actual = Image.Load<Rgb24>(TestFile.Create(path).Bytes);

        Assert.Equal(new Size(1, 2), actual.Size);
        Assert.Equal(new Rgb24(255, 0, 0), actual[0, 0]);
        Assert.Equal(new Rgb24(0, 0, 255), actual[0, 1]);
    }

    /// <summary>
    /// Verifies that a Windows BITMAPINFOHEADER with the compression value 100 or 101 is not supported. ImageSharp uses these values for the OS/2 RLE24 and
    /// Huffman 1D compressions. A Windows header does not define them.
    /// </summary>
    /// <param name="compression">The compression value of the header.</param>
    /// <param name="bitsPerPixel">The bit count that the OS/2 header allows for the compression.</param>
    [Theory]
    [InlineData(100, 24)]
    [InlineData(101, 1)]
    public void BmpDecoder_WindowsHeaderWithOs2Compression_ThrowsNotSupportedException(int compression, short bitsPerPixel)
    {
        // A 1x1 bitmap. As RLE24 data, the bytes are a run of 1 red pixel and the end of bitmap command. The header check occurs before the decoder reads the
        // pixel data.
        byte[] data = CreateBitmap(1, 1, bitsPerPixel, compression, [], [], [1, 0, 0, 255, 0, 1]);

        Assert.Throws<NotSupportedException>(() => Image.Identify(data));
        Assert.Throws<NotSupportedException>(() =>
        {
            using Image<Rgba32> image = Image.Load<Rgba32>(data);
        });
    }

    /// <summary>
    /// Gets the position of the last bit of an EOL code in Huffman 1D data.
    /// </summary>
    /// <remarks>
    /// An EOL code is 11 zero bits, then a 1 bit, and fill bits before it are more zero bits. No valid row holds an EOL
    /// code. Thus each 1 bit after 11 or more zero bits ends an EOL code. See ITU-T T.4 (07/2003), sections 4.1.2 and
    /// 4.1.3, page 4: https://www.itu.int/rec/T-REC-T.4
    /// The first code bit is the most significant bit of a byte.
    /// </remarks>
    /// <param name="data">The Huffman 1D data.</param>
    /// <param name="number">The number of the EOL code. The first EOL code is 1.</param>
    /// <returns>The bit position from the start of the data.</returns>
    private static long FindEolEnd(ReadOnlySpan<byte> data, int number)
    {
        int count = 0;
        int zeros = 0;
        for (long bit = 0; ; bit++)
        {
            if (((data[(int)(bit >> 3)] >> (7 - (int)(bit & 7))) & 1) == 0)
            {
                zeros++;
                continue;
            }

            if (zeros >= 11 && ++count == number)
            {
                return bit;
            }

            zeros = 0;
        }
    }

    /// <summary>
    /// Creates an 8-bit RLE bitmap with a two-color palette: index 0 is black and index 1 is red.
    /// </summary>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="data">The RLE8 data.</param>
    /// <returns>The encoded bitmap.</returns>
    private static byte[] CreateRle8Bitmap(int width, int height, byte[] data)
        => CreateBitmap(width, height, 8, Rle8Compression, [], [0, 0, 0, 0, 0, 0, 255, 0], data);

    /// <summary>
    /// Creates a bitmap with a 40-byte BITMAPINFOHEADER. A positive height stores the bottom row first.
    /// </summary>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="bitsPerPixel">The bit count of one pixel.</param>
    /// <param name="compression">The compression value of the header.</param>
    /// <param name="masks">
    /// The channel masks after the header: R, G, B for BI_BITFIELDS, or R, G, B, A for BI_ALPHABITFIELDS. Empty for
    /// the other compressions.
    /// </param>
    /// <param name="palette">The palette entries as B, G, R and a reserved byte. Empty for no palette.</param>
    /// <param name="data">The pixel data.</param>
    /// <returns>The encoded bitmap.</returns>
    private static byte[] CreateBitmap(int width, int height, short bitsPerPixel, int compression, uint[] masks, byte[] palette, byte[] data)
    {
        const int fileHeaderSize = 14;
        const int infoHeaderSize = 40;
        int pixelOffset = fileHeaderSize + infoHeaderSize + (masks.Length * 4) + palette.Length;

        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream);

        // File header: signature, file size, two reserved words, pixel data offset.
        writer.Write((byte)'B');
        writer.Write((byte)'M');
        writer.Write(pixelOffset + data.Length);
        writer.Write(0);
        writer.Write(pixelOffset);

        // BITMAPINFOHEADER: size, width, height, planes, bit count, compression, image size, two resolutions, the
        // palette color count and the important color count.
        writer.Write(infoHeaderSize);
        writer.Write(width);
        writer.Write(height);
        writer.Write((short)1);
        writer.Write(bitsPerPixel);
        writer.Write(compression);
        writer.Write(data.Length);
        writer.Write(0);
        writer.Write(0);
        writer.Write(palette.Length / 4);
        writer.Write(0);

        foreach (uint mask in masks)
        {
            writer.Write(mask);
        }

        writer.Write(palette);
        writer.Write(data);
        writer.Flush();

        return stream.ToArray();
    }
}
