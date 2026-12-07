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
using SixLabors.ImageSharp.Tests.Memory;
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
    private const int RgbCompression = 0;
    private const int BitFieldsCompression = 3;

    public const PixelTypes CommonNonDefaultPixelTypes = PixelTypes.Rgba32 | PixelTypes.Bgra32 | PixelTypes.RgbaVector;

    public static readonly string[] MiscBmpFiles = Miscellaneous;

    public static readonly string[] BitfieldsBmpFiles = BitFields;

    public static readonly TheoryData<string, int, int, PixelResolutionUnit> RatioFiles =
    new()
    {
        { Car, 3780, 3780, PixelResolutionUnit.PixelsPerMeter },
        { V5Header, 3780, 3780, PixelResolutionUnit.PixelsPerMeter },
        { RLE8, 2835, 2835, PixelResolutionUnit.PixelsPerMeter }
    };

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
        DecoderOptions options = new() { SegmentIntegrityHandling = integrityHandling, SkipMetadata = skipMetadata };

        if (integrityHandling is SegmentIntegrityHandling.Strict && !skipMetadata)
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
    /// The input is the reproducer from GHSA-728h-j83x-rx28.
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
        image.CompareToOriginal(provider, new SystemDrawingReferenceDecoder(BmpFormat.Instance));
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
        BmpDecoderOptions options = new() { RleSkippedPixelHandling = skippedPixelHandling };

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
        BmpDecoderOptions options = new() { RleSkippedPixelHandling = skippedPixelHandling };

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
        BmpDecoderOptions options = new() { RleSkippedPixelHandling = RleSkippedPixelHandling.Black };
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
        BmpDecoderOptions options = new() { RleSkippedPixelHandling = RleSkippedPixelHandling.FirstColorOfPalette };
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
        BmpDecoderOptions options = new() { RleSkippedPixelHandling = RleSkippedPixelHandling.FirstColorOfPalette };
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

        BmpDecoderOptions options = new() { RleSkippedPixelHandling = RleSkippedPixelHandling.FirstColorOfPalette };
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance, options);
        image.DebugSave(provider);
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

        BmpDecoderOptions options = new() { RleSkippedPixelHandling = RleSkippedPixelHandling.FirstColorOfPalette };
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance, options);
        image.DebugSave(provider);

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

        BmpDecoderOptions options = new() { RleSkippedPixelHandling = RleSkippedPixelHandling.Black };
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance, options);
        image.DebugSave(provider);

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
    [WithFile(LessThanFullSizedPalette, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecodeLessThanFullPalette<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(BmpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, MagickReferenceDecoder.Png);
    }

    [Theory]
    [WithFile(OversizedPalette, PixelTypes.Rgba32)]
    [WithFile(Rgb24LargePalette, PixelTypes.Rgba32)]
    public void BmpDecoder_CanDecodeOversizedPalette<TPixel>(TestImageProvider<TPixel> provider)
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
            DecoderOptions options = new() { SegmentIntegrityHandling = integrity };
            Assert.Throws<InvalidImageContentException>(() => Image.Identify(options, data));
            Assert.Throws<InvalidImageContentException>(() =>
            {
                using Image<Rgba32> image = Image.Load<Rgba32>(options, data);
            });
        }
    }

    /// <summary>
    /// Rejects dimensions that require more pixel data than the file contains before requesting pixel storage.
    /// </summary>
    /// <param name="path">The stored bitmap with incomplete RGB or bit-fields pixel data.</param>
    [Theory]
    [InlineData(TruncatedRgb24LargeImage)]
    [InlineData(TruncatedRgb24WideRow)]
    [InlineData(TruncatedBitFields16)]
    [InlineData(TruncatedBitFields32)]
    [InlineData(TruncatedAlphaBitFields32)]
    [InlineData(TruncatedRgb32MaximumDimensions)]
    public void BmpDecoder_PixelDataSmallerThanDeclared_ThrowsBeforeAllocatingPixelBuffer(string path)
    {
        byte[] data = TestFile.Create(path).Bytes;

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            // The allocator's group limit prevents a failed maximum-dimension regression from allocating that image.
            TestMemoryAllocator allocator = new();
            allocator.EnableNonThreadSafeLogging();
            Configuration configuration = Configuration.Default.Clone();
            configuration.MemoryAllocator = allocator;
            DecoderOptions options = new() { Configuration = configuration, SegmentIntegrityHandling = integrity };

            InvalidImageContentException exception = Assert.Throws<InvalidImageContentException>(() =>
            {
                using Image<Rgba32> image = Image.Load<Rgba32>(options, data);
            });

            // An allocation-limit exception is too late. No Rgba32 buffer, including a split buffer, may be requested.
            Assert.Null(exception.InnerException);
            Assert.DoesNotContain(allocator.AllocationLog, request => request.ElementType == typeof(Rgba32));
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
    /// The decoder throws in each mode for header data that ends before the header is complete. It throws before it allocates the pixels. In this test, the
    /// file ends before the three BI_BITFIELDS masks that come after the info header.
    /// </summary>
    [Fact]
    public void BmpDecoder_HeaderDataEndsEarly_ThrowsInvalidImageContentException()
    {
        byte[] data = CreateBitmap(1, 1, 32, BitFieldsCompression, [], [], []);

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new() { SegmentIntegrityHandling = integrity };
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
            DecoderOptions options = new() { SegmentIntegrityHandling = integrity };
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
        uint[] masks = [0x00FF0000, 0x0000FF00, 0x000000FF];
        byte[] data = CreateBitmap(1, 1, 24, BitFieldsCompression, masks, [], [0, 0, 255, 0]);

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new() { SegmentIntegrityHandling = integrity };
            Assert.Throws<InvalidImageContentException>(() => Image.Identify(options, data));
            Assert.Throws<InvalidImageContentException>(() =>
            {
                using Image<Rgba32> image = Image.Load<Rgba32>(options, data);
            });
        }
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
