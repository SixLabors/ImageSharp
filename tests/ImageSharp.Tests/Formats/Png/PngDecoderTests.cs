// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers.Binary;
using System.Runtime.Intrinsics.X86;
using Microsoft.DotNet.RemoteExecutor;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.Memory;
using SixLabors.ImageSharp.Tests.TestUtilities;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;
using SixLabors.ImageSharp.Tests.TestUtilities.ReferenceCodecs;

// ReSharper disable InconsistentNaming
namespace SixLabors.ImageSharp.Tests.Formats.Png;

[Trait("Format", "Png")]
[ValidateDisposedMemoryAllocations]
public partial class PngDecoderTests
{
    private const PixelTypes TestPixelTypes = PixelTypes.Rgba32 | PixelTypes.RgbaVector | PixelTypes.Argb32;

    public static readonly string[] CommonTestImages =
    [
        TestImages.Png.Splash,
        TestImages.Png.FilterVar,

        TestImages.Png.VimImage1,
        TestImages.Png.VimImage2,
        TestImages.Png.VersioningImage1,
        TestImages.Png.VersioningImage2,

        TestImages.Png.SnakeGame,

        TestImages.Png.Rgb24BppTrans,

        TestImages.Png.Bad.ChunkLength1,
        TestImages.Png.Bad.ChunkLength2
    ];

    public static readonly string[] TestImagesIssue1014 =
    [
        TestImages.Png.Issue1014_1, TestImages.Png.Issue1014_2,
        TestImages.Png.Issue1014_3, TestImages.Png.Issue1014_4,
        TestImages.Png.Issue1014_5, TestImages.Png.Issue1014_6
    ];

    public static readonly string[] TestImagesIssue1177 =
    [
        TestImages.Png.Issue1177_1,
        TestImages.Png.Issue1177_2
    ];

    public static readonly string[] CorruptedTestImages =
    [
        TestImages.Png.Bad.CorruptedChunk,
        TestImages.Png.Bad.ZlibOverflow,
        TestImages.Png.Bad.ZlibOverflow2,
        TestImages.Png.Bad.ZlibZtxtBadHeader
    ];

    public static readonly TheoryData<string, Type> PixelFormatRange = new()
    {
        { TestImages.Png.Gray4Bpp, typeof(Image<L8>) },
        { TestImages.Png.L16Bit, typeof(Image<L16>) },
        { TestImages.Png.Gray1BitTrans, typeof(Image<La16>) },
        { TestImages.Png.Gray2BitTrans, typeof(Image<La16>) },
        { TestImages.Png.Gray4BitTrans, typeof(Image<La16>) },
        { TestImages.Png.GrayA8Bit, typeof(Image<La16>) },
        { TestImages.Png.GrayAlpha16Bit, typeof(Image<La32>) },
        { TestImages.Png.Palette8Bpp, typeof(Image<Rgba32>) },
        { TestImages.Png.PalettedTwoColor, typeof(Image<Rgba32>) },
        { TestImages.Png.Rainbow, typeof(Image<Rgb24>) },
        { TestImages.Png.Rgb24BppTrans, typeof(Image<Rgba32>) },
        { TestImages.Png.Kaboom, typeof(Image<Rgba32>) },
        { TestImages.Png.Rgb48Bpp, typeof(Image<Rgb48>) },
        { TestImages.Png.Rgb48BppTrans, typeof(Image<Rgba64>) },
        { TestImages.Png.Rgba64Bpp, typeof(Image<Rgba64>) },
    };

    public static readonly string[] MultiFrameTestFiles =
    [
        TestImages.Png.APng,
        TestImages.Png.SplitIDatZeroLength,
        TestImages.Png.DisposeNone,
        TestImages.Png.DisposeBackground,
        TestImages.Png.DisposeBackgroundRegion,
        TestImages.Png.DisposePreviousFirst,
        TestImages.Png.DisposeBackgroundBeforeRegion,
        TestImages.Png.BlendOverMultiple,
        TestImages.Png.FrameOffset,
        TestImages.Png.DefaultNotAnimated
    ];

    [Theory]
    [MemberData(nameof(PixelFormatRange))]
    public void Decode_NonGeneric_CreatesCorrectImageType(string path, Type type)
    {
        string file = Path.Combine(TestEnvironment.InputImagesDirectoryFullPath, path);
        using Image image = Image.Load(file);
        Assert.IsType(type, image);
    }

    [Theory]
    [MemberData(nameof(PixelFormatRange))]
    public async Task DecodeAsync_NonGeneric_CreatesCorrectImageType(string path, Type type)
    {
        string file = Path.Combine(TestEnvironment.InputImagesDirectoryFullPath, path);
        using Image image = await Image.LoadAsync(file, TestContext.Current.CancellationToken);
        Assert.IsType(type, image);
    }

    [Theory]
    [WithFileCollection(nameof(CommonTestImages), PixelTypes.Rgba32)]
    public void Decode<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ImageComparer.Exact);
    }

    [Theory]
    [WithFileCollection(nameof(MultiFrameTestFiles), PixelTypes.Rgba32)]
    public void Decode_VerifyAllFrames<TPixel>(TestImageProvider<TPixel> provider)
    where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);

        // Some images have many frames, only compare a selection of them.
        static bool Predicate(int i, int _) => i <= 8 || i % 8 == 0;
        image.DebugSaveMultiFrame(provider, predicate: Predicate);
        image.CompareToReferenceOutputMultiFrame(provider, ImageComparer.Exact, predicate: Predicate);
    }

    [Theory]
    [WithFile(TestImages.Png.Splash, PixelTypes.Rgba32)]
    public void PngDecoder_Decode_Resize<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        DecoderOptions options = new(Configuration.Default)
        {
            TargetSize = new Size { Width = 150, Height = 150 }
        };

        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance, options);

        FormattableString details = $"{options.TargetSize.Value.Width}_{options.TargetSize.Value.Height}";

        image.DebugSave(provider, testOutputDetails: details, appendPixelTypeToFileName: false);

        // Floating point differences in FMA used in the ResizeKernel result in minor pixel differences.
        // Output have been manually verified.
        // For more details see discussion: https://github.com/SixLabors/ImageSharp/pull/1513#issuecomment-763643594
        image.CompareToReferenceOutput(
            ImageComparer.TolerantPercentage(Fma.IsSupported ? 0.0003F : 0.0005F),
            provider,
            testOutputDetails: details,
            appendPixelTypeToFileName: false);
    }

    [Theory]
    [WithFile(TestImages.Png.Splash, PixelTypes.Rgba32)]
    public void PngDecoder_Decode_Resize_ScalarResizeKernel(TestImageProvider<Rgba32> provider)
    {
        HwIntrinsics intrinsicsFilter = HwIntrinsics.DisableHWIntrinsic;

        FeatureTestRunner.RunWithHwIntrinsicsFeature(
            RunTest,
            intrinsicsFilter,
            provider,
            string.Empty);

        static void RunTest(string arg1, string notUsed)
        {
            TestImageProvider<Rgba32> provider =
                FeatureTestRunner.DeserializeForXunit<TestImageProvider<Rgba32>>(arg1);

            DecoderOptions options = new(Configuration.Default)
            {
                TargetSize = new Size { Width = 150, Height = 150 }
            };

            using Image<Rgba32> image = provider.GetImage(PngDecoder.Instance, options);

            FormattableString details = $"{options.TargetSize.Value.Width}_{options.TargetSize.Value.Height}";

            image.DebugSave(provider, testOutputDetails: details, appendPixelTypeToFileName: false);

            image.CompareToReferenceOutput(
                ImageComparer.TolerantPercentage(0.0005F),
                provider,
                testOutputDetails: details,
                appendPixelTypeToFileName: false);
        }
    }

    [Theory]
    [WithFile(TestImages.Png.AverageFilter3BytesPerPixel, PixelTypes.Rgba32, 0F)]
    [WithFile(TestImages.Png.AverageFilter4BytesPerPixel, PixelTypes.Rgba32, 3F * 257F)]
    public void Decode_WithAverageFilter<TPixel>(TestImageProvider<TPixel> provider, float tolerance)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
        image.DebugSave(provider);

        // The ICC fixture uses approximate curves. Limit the total RGB error to three eight-bit codes per pixel.
        image.CompareToOriginal(provider, ImageComparer.Tolerant(0F, (int)tolerance));
    }

    [Theory]
    [WithFile(TestImages.Png.Icc.Perceptual, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Icc.PerceptualcLUTOnly, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Icc.SRgbGray, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Icc.SRgbGrayInterlacedRgba32, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Icc.SRgbGrayInterlacedRgba64, PixelTypes.Rgba32)]
    public void Decode_WhenColorProfileHandlingIsConvert_ApplyIccProfile<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(
            PngDecoder.Instance,
            new DecoderOptions(Configuration.Default) { ColorProfileHandling = ColorProfileHandling.Convert });

        image.DebugSave(provider);
        image.CompareToReferenceOutput(provider);
        Assert.Null(image.Metadata.IccProfile);

        DecoderOptions preserveOptions = new(Configuration.Default) { ColorProfileHandling = ColorProfileHandling.Preserve, SkipMetadata = true };
        using Image<TPixel> preserved = provider.GetImage(PngDecoder.Instance, preserveOptions);

        ImageInfo sourceInfo = Image.Identify(TestFile.Create(provider.SourceFileOrDescription).Bytes);
        ImageInfo skippedMetadataInfo = Image.Identify(preserveOptions, TestFile.Create(provider.SourceFileOrDescription).Bytes);

        ImageComparer.Exact.VerifySimilarity(image, preserved);
        Assert.Equal(sourceInfo.Metadata.IccProfile.ToByteArray(), preserved.Metadata.IccProfile.ToByteArray());
        Assert.Equal(sourceInfo.Metadata.IccProfile.ToByteArray(), skippedMetadataInfo.Metadata.IccProfile.ToByteArray());
    }

    /// <summary>
    /// Checks whole-image ICC conversion with straight and associated floating-point destinations.
    /// </summary>
    /// <typeparam name="TPixel">The destination pixel format.</typeparam>
    /// <param name="provider">The real Adobe RGB PNG fixture.</param>
    [Theory]
    [WithFile(TestImages.Png.AverageFilter4BytesPerPixel, PixelTypes.RgbaVector | PixelTypes.RgbaVectorP)]
    public void Decode_IccWithAlpha_UsesStraightColorChannels<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            PixelTests<TPixel>.RunIccAlphaDecode,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512v2 | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic,
            provider);

    /// <summary>
    /// Compares converted pixels with an independent ICC decoder and checks profile handling.
    /// </summary>
    /// <typeparam name="TPixel">The destination pixel format.</typeparam>
    /// <param name="provider">The real Adobe RGB PNG fixture.</param>
    /// <param name="intrinsics">The hardware configuration used for output naming.</param>
    private static void AssertIccAlphaDecode<TPixel>(TestImageProvider<TPixel> provider, string intrinsics)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        DecoderOptions preserveOptions = new(Configuration.Default) { ColorProfileHandling = ColorProfileHandling.Preserve, SkipMetadata = true };
        using Image<TPixel> preserved = provider.GetImage(PngDecoder.Instance, preserveOptions);

        DecoderOptions convertOptions = new(Configuration.Default) { ColorProfileHandling = ColorProfileHandling.Convert };
        using Image<TPixel> converted = provider.GetImage(PngDecoder.Instance, convertOptions);

        TestFile file = TestFile.Create(provider.SourceFileOrDescription);
        ImageInfo sourceInfo = Image.Identify(file.Bytes);

        Assert.NotNull(preserved.Metadata.IccProfile);
        Assert.Equal(sourceInfo.Metadata.IccProfile.ToByteArray(), preserved.Metadata.IccProfile.ToByteArray());
        Assert.Null(converted.Metadata.IccProfile);
        ImageComparer.Exact.VerifySimilarity(preserved, converted);

        using MemoryStream stream = new(file.Bytes);
        DecoderOptions referenceOptions = new(provider.Configuration);
        using Image<TPixel> expected = MagickReferenceDecoder.Png.Decode<TPixel>(referenceOptions, stream);

        // Converted pixels are sRGB; retaining the Adobe RGB profile on the dump would make its displayed colors wrong.
        preserved.Metadata.IccProfile = null;
        preserved.DebugSave(provider, intrinsics, extension: "png", encoder: new PngEncoder { BitDepth = PngBitDepth.Bit16 });

        // This eight-bit fixture includes partial and zero alpha. The allowance covers three one-code RGB differences (771 sixteen-bit units).
        // A zero image threshold rejects every pixel above that allowance, so opaque pixels cannot hide errors at partial alpha.
        ImageComparer.Tolerant(0F, 3 * (ushort.MaxValue / byte.MaxValue)).VerifySimilarity(expected, preserved);
    }

    [Theory]
    [WithFile(TestImages.Png.SubFilter3BytesPerPixel, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.SubFilter4BytesPerPixel, PixelTypes.Rgba32)]
    public void Decode_WithSubFilter<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ImageComparer.Exact);
    }

    [Theory]
    [WithFile(TestImages.Png.UpFilter, PixelTypes.Rgba32)]
    public void Decode_WithUpFilter<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ImageComparer.Exact);
    }

    [Theory]
    [WithFile(TestImages.Png.PaethFilter3BytesPerPixel, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.PaethFilter4BytesPerPixel, PixelTypes.Rgba32)]
    public void Decode_WithPaethFilter<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ImageComparer.Exact);
    }

    [Theory]
    [WithFile(TestImages.Png.GrayA8Bit, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Gray1BitTrans, PixelTypes.Rgba32)]
    public void Decode_GrayWithAlpha<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ImageComparer.Exact);
    }

    [Theory]
    [WithFile(TestImages.Png.Interlaced, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Banner7Adam7InterlaceMode, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Banner8Index, PixelTypes.Rgba32)]
    public void Decode_Interlaced<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ImageComparer.Exact);
    }

    [Theory]
    [WithFile(TestImages.Png.Indexed, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Banner8Index, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.PalettedTwoColor, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.PalettedFourColor, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.PalettedSixteenColor, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Paletted256Colors, PixelTypes.Rgba32)]
    public void Decode_Indexed<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ImageComparer.Exact);
    }

    [Theory]
    [WithFile(TestImages.Png.Rgb48Bpp, PixelTypes.Rgb48, 0F)]
    [WithFile(TestImages.Png.Rgb48BppInterlaced, PixelTypes.Rgb48, 0.05F)]
    public void Decode_48Bpp<TPixel>(TestImageProvider<TPixel> provider, float tolerance)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
        image.DebugSave(provider);

        // The interlaced ICC comparison measured 0.0498%. At 16-bit output, intermediate quantization in the
        // reference decoder may be visible where 8-bit rounding would hide it.
        image.CompareToOriginal(provider, ImageComparer.TolerantPercentage(tolerance));
    }

    [Theory]
    [WithFile(TestImages.Png.Rgba64Bpp, PixelTypes.Rgba64)]
    [WithFile(TestImages.Png.Rgb48BppTrans, PixelTypes.Rgba64)]
    public void Decode_64Bpp<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ImageComparer.Exact);
    }

    [Theory]
    [WithFile(TestImages.Png.GrayAlpha1BitInterlaced, PixelTypes.Rgba32, 0F)]
    [WithFile(TestImages.Png.GrayAlpha2BitInterlaced, PixelTypes.Rgba32, 0F)]
    [WithFile(TestImages.Png.Gray4BitInterlaced, PixelTypes.Rgba32, 0F)]
    [WithFile(TestImages.Png.GrayA8BitInterlaced, PixelTypes.Rgba32, 0.008F)]
    public void Decoder_L8bitInterlaced<TPixel>(TestImageProvider<TPixel> provider, float tolerance)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
        image.DebugSave(provider);

        // The nonzero case allows measured ICC comparison rounding against Magick.
        image.CompareToOriginal(provider, ImageComparer.TolerantPercentage(tolerance));
    }

    /// <summary>
    /// Decodes interlaced 1, 2, and 4-bit images with buffers that end at an inaccessible page.
    /// Then compares the pixels with the reference decoder.
    /// </summary>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithFile(TestImages.Png.GrayAlpha1BitInterlaced, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.GrayAlpha2BitInterlaced, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Gray4BitInterlaced, PixelTypes.Rgba32)]
    public void Decode_InterlacedSubByte_DoesNotReadPastBuffers(TestImageProvider<Rgba32> provider)
    {
        static void RunTest(string providerDump)
        {
            TestImageProvider<Rgba32> provider = BasicSerializer.Deserialize<TestImageProvider<Rgba32>>(providerDump);

            // A read past the end of any decoder buffer stops the child process.
            provider.Configuration.MemoryAllocator = new GuardPageMemoryAllocator();

            using Image<Rgba32> image = provider.GetImage(PngDecoder.Instance);
            image.CompareToOriginal(provider, ImageComparer.Exact);
        }

        RemoteExecutor.Invoke(RunTest, BasicSerializer.Serialize(provider)).Dispose();
    }

    /// <summary>
    /// Decodes the reproducer from
    /// <see href="https://github.com/SixLabors/ImageSharp/security/advisories/GHSA-8r9g-56pg-xr88">GHSA-8r9g-56pg-xr88</see>.
    /// The image is a 32x32, 2-bit grayscale, Adam7 interlaced PNG.
    /// </summary>
    /// <remarks>
    /// The input has two stray bytes after the IHDR chunk. The decoder skips them, but reference decoders reject
    /// the file, so the pixel comparison is in <see cref="Decode_InterlacedSubByte_DoesNotReadPastBuffers"/>.
    /// </remarks>
    [Fact]
    public void Decode_InterlacedSubByte_Ghsa8r9g56pgXr88_DoesNotReadPastBuffers()
    {
        static void RunTest()
        {
            byte[] data = Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAACAAAAAgAgAAAAFrpg0fAAAAAACMSURBVBjTfU1BDgQhCGs4TXiF8WR4pdnTxFcQT4RXDqhz2U22h1qkLQAK" +
                "GIREjbcAAtDAhgIdmB2fsYaKF9IzcYe/cGnAFSZcdQUdX1gfnol0wS2qvAWpqAVNi8JctdkOge4kwz/I6kzBegRNlb2atoWSbwFyJ7ct2LKa" +
                "pvOqIBUe5xj3doS/511/jz+Q5C0X4+RUCwBCgg==");

            // A read past the end of any decoder buffer stops the child process.
            Configuration configuration = Configuration.CreateDefaultInstance();
            configuration.MemoryAllocator = new GuardPageMemoryAllocator();
            DecoderOptions options = new(configuration);

            using MemoryStream stream = new(data);
            using Image<Rgba32> image = PngDecoder.Instance.Decode<Rgba32>(options, stream);
            Assert.Equal(new Size(32, 32), image.Size);
        }

        RemoteExecutor.Invoke(RunTest).Dispose();
    }

    [Theory]
    [WithFile(TestImages.Png.L16Bit, PixelTypes.Rgb48)]
    public void Decode_L16Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ImageComparer.Exact);
    }

    [Theory]
    [WithFile(TestImages.Png.GrayAlpha16Bit, PixelTypes.Rgba64)]
    [WithFile(TestImages.Png.GrayTrns16BitInterlaced, PixelTypes.Rgba64)]
    public void Decode_GrayAlpha16Bit<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ImageComparer.Exact);
    }

    [Theory]
    [WithFile(TestImages.Png.GrayA8BitInterlaced, TestPixelTypes, 0.008F)]
    public void Decoder_CanDecode_Grey8bitInterlaced_WithAlpha<TPixel>(TestImageProvider<TPixel> provider, float tolerance)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
        image.DebugSave(provider);

        // Allow the same measured ICC comparison rounding for each pixel type.
        image.CompareToOriginal(provider, ImageComparer.TolerantPercentage(tolerance));
    }

    [Theory]
    [WithFileCollection(nameof(CorruptedTestImages), PixelTypes.Rgba32)]
    public void Decoder_CanDecode_CorruptedImages<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ImageComparer.Exact);
    }

    [Theory]
    [WithFile(TestImages.Png.Splash, TestPixelTypes)]
    public void Decoder_IsNotBoundToSinglePixelType<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ImageComparer.Exact);
    }

    [Theory]
    [InlineData(TestImages.Png.Bpp1, 1)]
    [InlineData(TestImages.Png.Gray4Bpp, 4)]
    [InlineData(TestImages.Png.Palette8Bpp, 8)]
    [InlineData(TestImages.Png.Pd, 24)]
    [InlineData(TestImages.Png.Blur, 32)]
    [InlineData(TestImages.Png.Rgb48Bpp, 48)]
    [InlineData(TestImages.Png.Rgb48BppInterlaced, 48)]
    public void Identify(string imagePath, int expectedPixelSize)
    {
        TestFile testFile = TestFile.Create(imagePath);
        using MemoryStream stream = new(testFile.Bytes, false);

        ImageInfo imageInfo = Image.Identify(stream);

        Assert.NotNull(imageInfo);
        Assert.Equal(expectedPixelSize, imageInfo.PixelType.BitsPerPixel);
    }

    [Theory]
    [InlineData(TestImages.Png.Bad.WrongCrcDataChunk, 1)]
    [InlineData(TestImages.Png.Bad.Issue2589, 24)]
    public void Identify_IgnoreCrcErrors(string imagePath, int expectedPixelSize)
    {
        TestFile testFile = TestFile.Create(imagePath);
        using MemoryStream stream = new(testFile.Bytes, false);

        ImageInfo imageInfo = Image.Identify(
            new DecoderOptions(Configuration.Default) { SegmentIntegrityHandling = SegmentIntegrityHandling.IgnoreImageData },
            stream);

        Assert.NotNull(imageInfo);
        Assert.Equal(expectedPixelSize, imageInfo.PixelType.BitsPerPixel);
    }

    [Fact]
    public void Identify_AnimatedPng_ReadsFrameCountCorrectly()
    {
        TestFile testFile = TestFile.Create(TestImages.Png.AnimatedFrameCount);

        using MemoryStream stream = new(testFile.Bytes, false);
        ImageInfo imageInfo = Image.Identify(stream);

        Assert.NotNull(imageInfo);
        Assert.Equal(48, imageInfo.FrameMetadataCollection.Count);
    }

    [Fact]
    public void Identify_AnimatedPngWithMaxFrames_ReadsFrameCountCorrectly()
    {
        TestFile testFile = TestFile.Create(TestImages.Png.AnimatedFrameCount);

        using MemoryStream stream = new(testFile.Bytes, false);
        ImageInfo imageInfo = Image.Identify(new DecoderOptions(Configuration.Default) { MaxFrames = 40 }, stream);

        Assert.NotNull(imageInfo);
        Assert.Equal(40, imageInfo.FrameMetadataCollection.Count);
    }

    [Fact]
    public void Load_AnimatedPngWithMaxFrames_ReadsFrameCountCorrectly()
    {
        TestFile testFile = TestFile.Create(TestImages.Png.AnimatedFrameCount);

        using MemoryStream stream = new(testFile.Bytes, false);
        using Image image = Image.Load(new DecoderOptions(Configuration.Default) { MaxFrames = 40 }, stream);

        Assert.NotNull(image);
        Assert.Equal(40, image.Frames.Count);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(100)]
    public void Identify_AnimatedPng_FrameCount_MatchesDecode(int frameCount)
    {
        using Image<Rgba32> image = new(10, 10, Color.Red.ToPixel<Rgba32>());
        for (int i = 1; i < frameCount; i++)
        {
            using ImageFrame<Rgba32> frame = new(Configuration.Default, 10, 10);
            image.Frames.AddFrame(frame);
        }

        using MemoryStream stream = new();
        image.Save(stream, new PngEncoder());
        stream.Position = 0;

        ImageInfo imageInfo = Image.Identify(stream);

        Assert.NotNull(imageInfo);
        Assert.Equal(frameCount, imageInfo.FrameMetadataCollection.Count);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(100)]
    public void Decode_AnimatedPng_FrameCount(int frameCount)
    {
        using Image<Rgba32> image = new(10, 10, Color.Red.ToPixel<Rgba32>());
        for (int i = 1; i < frameCount; i++)
        {
            using ImageFrame<Rgba32> frame = new(Configuration.Default, 10, 10);
            image.Frames.AddFrame(frame);
        }

        using MemoryStream stream = new();
        image.Save(stream, new PngEncoder());
        stream.Position = 0;

        using Image<Rgba32> decoded = Image.Load<Rgba32>(stream);

        Assert.Equal(frameCount, decoded.Frames.Count);
    }

    [Theory]
    [WithFile(TestImages.Png.Bad.MissingDataChunk, PixelTypes.Rgba32)]
    public void Decode_MissingDataChunk_ThrowsException<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Exception ex = Record.Exception(
            () =>
            {
                using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
                image.DebugSave(provider);
            });
        Assert.NotNull(ex);
        Assert.Contains("PNG Image does not contain a data chunk", ex.Message);
    }

    [Theory]
    [WithFile(TestImages.Png.Bad.MissingPaletteChunk1, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Bad.MissingPaletteChunk2, PixelTypes.Rgba32)]
    public void Decode_MissingPaletteChunk_ThrowsException<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Exception ex = Record.Exception(
            () =>
            {
                using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
                image.DebugSave(provider);
            });
        Assert.NotNull(ex);
        Assert.Contains("PNG Image does not contain a palette chunk", ex.Message);
    }

    [Theory]
    [WithFile(TestImages.Png.Bad.InvalidGammaChunk, PixelTypes.Rgba32)]
    public void Decode_InvalidGammaChunk_Ignored<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Exception ex = Record.Exception(
            () =>
            {
                using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
                image.DebugSave(provider);
            });
        Assert.Null(ex);
    }

    [Theory]
    [WithFile(TestImages.Png.Bad.BitDepthZero, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Bad.BitDepthThree, PixelTypes.Rgba32)]
    public void Decode_InvalidBitDepth_ThrowsException<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Exception ex = Record.Exception(
            () =>
            {
                using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
                image.DebugSave(provider);
            });
        Assert.NotNull(ex);
        Assert.Contains("Invalid or unsupported bit depth", ex.Message);
    }

    [Theory]
    [WithFile(TestImages.Png.Bad.ColorTypeOne, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Bad.ColorTypeNine, PixelTypes.Rgba32)]
    public void Decode_InvalidColorType_ThrowsException<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Exception ex = Record.Exception(
            () =>
            {
                using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
                image.DebugSave(provider);
            });
        Assert.NotNull(ex);
        Assert.Contains("Invalid or unsupported color type", ex.Message);
    }

    /// <summary>
    /// Checks that an IDAT chunk with a wrong CRC throws in the modes that do not ignore image data errors.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    /// <param name="integrity">The segment integrity policy.</param>
    [Theory]
    [WithFile(TestImages.Png.Bad.WrongCrcDataChunk, PixelTypes.Rgba32, SegmentIntegrityHandling.Strict)]
    [WithFile(TestImages.Png.Bad.WrongCrcDataChunk, PixelTypes.Rgba32, SegmentIntegrityHandling.IgnoreAncillary)]
    public void Decode_InvalidDataChunkCrc_ThrowsException<TPixel>(TestImageProvider<TPixel> provider, SegmentIntegrityHandling integrity)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        InvalidImageContentException ex = Assert.Throws<InvalidImageContentException>(
            () =>
            {
                using Image<TPixel> image = provider.GetImage(
                    PngDecoder.Instance,
                    new DecoderOptions(Configuration.Default) { SegmentIntegrityHandling = integrity });
            });
        Assert.NotNull(ex);
        Assert.Contains("CRC Error. PNG IDAT chunk is corrupt!", ex.Message);
    }

    // https://github.com/SixLabors/ImageSharp/pull/2589
    [Theory]
    [WithFile(TestImages.Png.Bad.WrongCrcDataChunk, PixelTypes.Rgba32, true)]
    [WithFile(TestImages.Png.Bad.Issue2589, PixelTypes.Rgba32, false)]
    public void Decode_InvalidDataChunkCrc_IgnoreCrcErrors<TPixel>(TestImageProvider<TPixel> provider, bool compare)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(
            PngDecoder.Instance,
            new DecoderOptions(Configuration.Default) { SegmentIntegrityHandling = SegmentIntegrityHandling.IgnoreImageData });

        image.DebugSave(provider);
        if (compare)
        {
            // Magick cannot actually decode this image to compare.
            image.CompareToOriginal(provider, new MagickReferenceDecoder(PngFormat.Instance, false));
        }
    }

    // https://github.com/SixLabors/ImageSharp/issues/1014
    [Theory]
    [WithFileCollection(nameof(TestImagesIssue1014), PixelTypes.Rgba32)]
    public void Issue1014_DataSplitOverMultipleIDatChunks<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Exception ex = Record.Exception(
            () =>
            {
                using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
                image.DebugSave(provider);
                image.CompareToOriginal(provider, ImageComparer.Exact);
            });
        Assert.Null(ex);
    }

    // https://github.com/SixLabors/ImageSharp/issues/1177
    [Theory]
    [WithFileCollection(nameof(TestImagesIssue1177), PixelTypes.Rgba32)]
    public void Issue1177_CRC_Omitted<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Exception ex = Record.Exception(
            () =>
            {
                using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
                image.DebugSave(provider);
                image.CompareToOriginal(provider, ImageComparer.Exact);
            });
        Assert.Null(ex);
    }

    // https://github.com/SixLabors/ImageSharp/issues/1127
    [Theory]
    [WithFile(TestImages.Png.Issue1127, PixelTypes.Rgba32)]
    public void Issue1127<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Exception ex = Record.Exception(
            () =>
            {
                using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
                image.DebugSave(provider);
                image.CompareToOriginal(provider, ImageComparer.Exact);
            });
        Assert.Null(ex);
    }

    // https://github.com/SixLabors/ImageSharp/issues/1047
    [Theory]
    [WithFile(TestImages.Png.Bad.Issue1047_BadEndChunk, PixelTypes.Rgba32)]
    public void Issue1047<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Exception ex = Record.Exception(
            () =>
            {
                using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
                image.DebugSave(provider);

                // We don't have another x-plat reference decoder that can be compared for this image.
                if (TestEnvironment.IsWindows)
                {
                    image.CompareToOriginal(provider, ImageComparer.Exact, SystemDrawingReferenceDecoder.Png);
                }
            });
        Assert.Null(ex);
    }

    // https://github.com/SixLabors/ImageSharp/issues/1765
    [Theory]
    [WithFile(TestImages.Png.Issue1765_Net6DeflateStreamRead, PixelTypes.Rgba32)]
    public void Issue1765<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Exception ex = Record.Exception(
            () =>
            {
                using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
                image.DebugSave(provider);
                image.CompareToOriginal(provider, ImageComparer.Exact);
            });
        Assert.Null(ex);
    }

    // https://github.com/SixLabors/ImageSharp/issues/2209
    [Theory]
    [WithFile(TestImages.Png.Issue2209IndexedWithTransparency, PixelTypes.Rgba32)]
    public void Issue2209_Decode_HasTransparencyIsTrue<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
        PngMetadata metadata = image.Metadata.GetPngMetadata();
        Assert.NotNull(metadata.ColorTable);
        Assert.Contains(metadata.ColorTable.Value.ToArray(), x => x.ToPixel<Rgba32>().A < 255);
    }

    // https://github.com/SixLabors/ImageSharp/issues/2209
    [Theory]
    [InlineData(TestImages.Png.Issue2209IndexedWithTransparency)]
    public void Issue2209_Identify_HasTransparencyIsTrue(string imagePath)
    {
        TestFile testFile = TestFile.Create(imagePath);
        using MemoryStream stream = new(testFile.Bytes, false);
        ImageInfo imageInfo = Image.Identify(stream);
        PngMetadata metadata = imageInfo.Metadata.GetPngMetadata();
        Assert.NotNull(metadata.ColorTable);
        Assert.Contains(metadata.ColorTable.Value.ToArray(), x => x.ToPixel<Rgba32>().A < 255);
    }

    [Theory]
    [WithFile(TestImages.Png.Cgbi.Issue410, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Cgbi.Colors, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Cgbi.Clocks, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Cgbi.Screen, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Cgbi.Flecks, PixelTypes.Rgb24)]
    public void Decode_AppleCgBI<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            RunDecodeAppleCgbi,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX2 | HwIntrinsics.DisableHWIntrinsic,
            provider,
            provider.PixelType.ToString());

    private static void RunDecodeAppleCgbi(string providerDump, string pixelType)
    {
        if (Enum.Parse<PixelTypes>(pixelType) == PixelTypes.Rgb24)
        {
            TestImageProvider<Rgb24> provider =
                FeatureTestRunner.DeserializeForXunit<TestImageProvider<Rgb24>>(providerDump);

            using Image<Rgb24> image = provider.GetImage(PngDecoder.Instance);
            image.DebugSave(provider);
            image.CompareToReferenceOutput(provider, ImageComparer.Exact);

            return;
        }

        TestImageProvider<Rgba32> rgbaProvider =
            FeatureTestRunner.DeserializeForXunit<TestImageProvider<Rgba32>>(providerDump);

        using Image<Rgba32> rgbaImage = rgbaProvider.GetImage(PngDecoder.Instance);
        rgbaImage.DebugSave(rgbaProvider);
        rgbaImage.CompareToReferenceOutput(rgbaProvider, ImageComparer.Exact);
    }

    [Theory]
    [InlineData(TestImages.Png.Cgbi.Colors, 120, 120)]
    [InlineData(TestImages.Png.Cgbi.Issue410, 42, 26)]
    [InlineData(TestImages.Png.Cgbi.Flecks, 510, 512)]
    public void Identify_AppleCgBI(string imagePath, int expectedWidth, int expectedHeight)
    {
        TestFile testFile = TestFile.Create(imagePath);
        using MemoryStream stream = new(testFile.Bytes, false);

        ImageInfo imageInfo = Image.Identify(stream);

        Assert.NotNull(imageInfo);
        Assert.Equal(PngFormat.Instance, imageInfo.Metadata.DecodedImageFormat);
        Assert.Equal(expectedWidth, imageInfo.Width);
        Assert.Equal(expectedHeight, imageInfo.Height);
    }

    [Theory]
    [InlineData(TestImages.Png.Cgbi.BitDepth16)]
    [InlineData(TestImages.Png.Cgbi.Palette)]
    public void Identify_CgBI_IncompatibleHeader_ThrowsInvalidImageContentException(string imagePath)
    {
        TestFile testFile = TestFile.Create(imagePath);
        using MemoryStream stream = new(testFile.Bytes, false);
        InvalidImageContentException ex = Assert.Throws<InvalidImageContentException>(() => Image.Identify(stream));
        Assert.Contains("CgBI is only supported for 8-bit truecolor images", ex.Message);
    }

    [Theory]
    [WithFile(TestImages.Png.Cgbi.BitDepth16, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Cgbi.Palette, PixelTypes.Rgba32)]
    public void Decode_CgBI_IncompatibleHeader_ThrowsInvalidImageContentException<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        InvalidImageContentException ex = Assert.Throws<InvalidImageContentException>(
            () => { using Image<TPixel> image = provider.GetImage(PngDecoder.Instance); });
        Assert.Contains("CgBI is only supported for 8-bit truecolor images", ex.Message);
    }

    [Theory]
    [InlineData(TestImages.Png.Cgbi.BitDepth16)]
    [InlineData(TestImages.Png.Cgbi.Palette)]
    public void Identify_CgBI_AfterHeader_IncompatibleHeader_ThrowsInvalidImageContentException(string imagePath)
    {
        TestFile testFile = TestFile.Create(imagePath);
        byte[] reordered = MoveFirstPngChunkAfterSecond(testFile.Bytes);
        using MemoryStream stream = new(reordered, false);

        InvalidImageContentException ex = Assert.Throws<InvalidImageContentException>(() => Image.Identify(stream));
        Assert.Contains("CgBI is only supported for 8-bit truecolor images", ex.Message);
    }

    [Theory]
    [InlineData(TestImages.Png.Cgbi.BitDepth16)]
    [InlineData(TestImages.Png.Cgbi.Palette)]
    public void Decode_CgBI_AfterHeader_IncompatibleHeader_ThrowsInvalidImageContentException(string imagePath)
    {
        TestFile testFile = TestFile.Create(imagePath);
        byte[] reordered = MoveFirstPngChunkAfterSecond(testFile.Bytes);
        using MemoryStream stream = new(reordered, false);

        InvalidImageContentException ex = Assert.Throws<InvalidImageContentException>(
            () => { using Image<Rgba32> image = PngDecoder.Instance.Decode<Rgba32>(DecoderOptions.Default, stream); });
        Assert.Contains("CgBI is only supported for 8-bit truecolor images", ex.Message);
    }

    /// <summary>
    /// Moves the first PNG chunk after the second while preserving each chunk's data and CRC.
    /// </summary>
    /// <param name="source">A PNG whose first two chunks should be exchanged.</param>
    /// <returns>A copy of the PNG with its first two chunks exchanged.</returns>
    private static byte[] MoveFirstPngChunkAfterSecond(byte[] source)
    {
        const int signatureLength = 8;
        const int chunkOverheadLength = 12;

        int firstChunkLength = BinaryPrimitives.ReadInt32BigEndian(source.AsSpan(signatureLength, 4)) + chunkOverheadLength;
        int secondChunkOffset = signatureLength + firstChunkLength;
        int secondChunkLength = BinaryPrimitives.ReadInt32BigEndian(source.AsSpan(secondChunkOffset, 4)) + chunkOverheadLength;
        byte[] reordered = new byte[source.Length];

        source.AsSpan(0, signatureLength).CopyTo(reordered);
        source.AsSpan(secondChunkOffset, secondChunkLength).CopyTo(reordered.AsSpan(signatureLength));
        source.AsSpan(signatureLength, firstChunkLength).CopyTo(reordered.AsSpan(signatureLength + secondChunkLength));

        // Chunk CRCs cover only each chunk's type and data, so moving complete chunks
        // leaves both checksums valid and isolates ordering as the tested behavior.
        source.AsSpan(secondChunkOffset + secondChunkLength)
            .CopyTo(reordered.AsSpan(signatureLength + secondChunkLength + firstChunkLength));

        return reordered;
    }

    [Theory]
    [WithFile(TestImages.Png.Splash, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Bike, PixelTypes.Rgba32)]
    public void PngDecoder_DegenerateMemoryRequest_ShouldTranslateTo_ImageFormatException<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        provider.LimitAllocatorBufferCapacity().InPixelsSqrt(10);
        InvalidImageContentException ex = Assert.Throws<InvalidImageContentException>(() => provider.GetImage(PngDecoder.Instance));
        Assert.IsType<InvalidMemoryOperationException>(ex.InnerException);
    }

    [Theory]
    [WithFile(TestImages.Png.Splash, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Bike, PixelTypes.Rgba32)]
    public void PngDecoder_CanDecode_WithLimitedAllocatorBufferCapacity(TestImageProvider<Rgba32> provider)
    {
        static void RunTest(string providerDump, string nonContiguousBuffersStr)
        {
            TestImageProvider<Rgba32> provider = BasicSerializer.Deserialize<TestImageProvider<Rgba32>>(providerDump);

            provider.LimitAllocatorBufferCapacity().InPixelsSqrt(100);

            using Image<Rgba32> image = provider.GetImage(PngDecoder.Instance);
            image.DebugSave(provider, testOutputDetails: nonContiguousBuffersStr);
            image.CompareToOriginal(provider);
        }

        string providerDump = BasicSerializer.Serialize(provider);
        RemoteExecutor.Invoke(
                RunTest,
                providerDump,
                "Disco")
            .Dispose();
    }

    [Fact]
    public void Binary_PrematureEof()
    {
        PngDecoder decoder = PngDecoder.Instance;
        PngDecoderOptions options = new(new DecoderOptions(Configuration.Default) { SegmentIntegrityHandling = SegmentIntegrityHandling.IgnoreImageData });
        using EofHitCounter eofHitCounter = EofHitCounter.RunDecoder(TestImages.Png.Bad.FlagOfGermany0000016446, decoder, options);

        // TODO: Try to reduce this to 1.
        Assert.True(eofHitCounter.EofHitCount <= 3);
        Assert.Equal(new Size(200, 120), eofHitCounter.Image.Size);
    }

    [Fact]
    public void Decode_Issue2666()
    {
        string path = Path.GetFullPath(Path.Combine(TestEnvironment.InputImagesDirectoryFullPath, TestImages.Png.Issue2666));
        using Image image = Image.Load(path);
    }

    [Theory]

    [InlineData(TestImages.Png.Bad.BadZTXT)]
    [InlineData(TestImages.Png.Bad.BadZTXT2)]
    public void Decode_BadZTXT(string file)
    {
        string path = Path.GetFullPath(Path.Combine(TestEnvironment.InputImagesDirectoryFullPath, file));
        using Image image = Image.Load(path);
    }

    [Theory]
    [InlineData(TestImages.Png.Bad.BadZTXT)]
    [InlineData(TestImages.Png.Bad.BadZTXT2)]
    public void Info_BadZTXT(string file)
    {
        string path = Path.GetFullPath(Path.Combine(TestEnvironment.InputImagesDirectoryFullPath, file));
        _ = Image.Identify(path);
    }

    [Theory]
    [InlineData(TestImages.Png.Bad.Issue2714BadPalette)]
    public void Decode_BadPalette(string file)
    {
        string path = Path.GetFullPath(Path.Combine(TestEnvironment.InputImagesDirectoryFullPath, file));
        using Image image = Image.Load(path);
    }

    [Theory]
    [WithFile(TestImages.Png.Issue2752, PixelTypes.Rgba32)]
    public void CanDecodeJustOneFrame<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        DecoderOptions options = new(Configuration.Default) { MaxFrames = 1 };
        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance, options);
        Assert.Equal(1, image.Frames.Count);
    }

    [Theory]
    [WithFile(TestImages.Png.Issue2924, PixelTypes.Rgba32)]
    public void CanDecode_Issue2924<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(PngDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToReferenceOutput(provider);
    }

    /// <summary>
    /// Provides non-generic callbacks whose declaring type retains the requested pixel format for RemoteExecutor.
    /// </summary>
    /// <typeparam name="TPixel">The destination pixel format.</typeparam>
    private static class PixelTests<TPixel>
        where TPixel : unmanaged, IPixel<TPixel>
    {
        /// <summary>
        /// Restores the typed provider and runs the assertions with the selected hardware features.
        /// </summary>
        /// <param name="providerDump">The serialized image provider.</param>
        /// <param name="intrinsics">The hardware configuration used for output naming.</param>
        public static void RunIccAlphaDecode(string providerDump, string intrinsics)
            => AssertIccAlphaDecode(FeatureTestRunner.DeserializeForXunit<TestImageProvider<TPixel>>(providerDump), intrinsics);
    }
}
