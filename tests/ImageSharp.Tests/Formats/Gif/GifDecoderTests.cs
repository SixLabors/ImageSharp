// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using Microsoft.DotNet.RemoteExecutor;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;

// ReSharper disable InconsistentNaming
namespace SixLabors.ImageSharp.Tests.Formats.Gif;

[Trait("Format", "Gif")]
[ValidateDisposedMemoryAllocations]
public class GifDecoderTests
{
    private const PixelTypes TestPixelTypes = PixelTypes.Rgba32 | PixelTypes.RgbaVector | PixelTypes.Argb32;

    public static readonly string[] MultiFrameTestFiles =
    [
        TestImages.Gif.Giphy, TestImages.Gif.Kumin
    ];

    /// <summary>
    /// Preserve and Convert use the ICC-transformed palette for pixels and metadata while retaining profiles by policy.
    /// </summary>
    /// <typeparam name="TPixel">The output pixel type.</typeparam>
    /// <param name="provider">The GIF fixture provider.</param>
    /// <param name="skipMetadata">Whether optional metadata is skipped.</param>
    [Theory]
    [WithFile(TestImages.Gif.ExifToolIcc, PixelTypes.Rgba32 | PixelTypes.Rgba64 | PixelTypes.RgbaVector, false)]
    [WithFile(TestImages.Gif.ExifToolIcc, PixelTypes.Rgba32 | PixelTypes.Rgba64 | PixelTypes.RgbaVector, true)]
    public void Decode_ExifToolIcc_ConvertsPaletteAndAppliesRetention<TPixel>(TestImageProvider<TPixel> provider, bool skipMetadata)
        where TPixel : unmanaged, IPixel<TPixel>
        => AssertExifToolIccPaletteAndRetention<TPixel>(TestFile.Create(provider.SourceFileOrDescription).Bytes, skipMetadata);

    // Use the same fixture bytes and assertions for ordinary and associated destination pixel types.
    private static void AssertExifToolIccPaletteAndRetention<TPixel>(byte[] source, bool skipMetadata)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        DecoderOptions preserveOptions = new(Configuration.Default) { ColorProfileHandling = ColorProfileHandling.Preserve, SkipMetadata = skipMetadata };
        DecoderOptions convertOptions = new(Configuration.Default) { ColorProfileHandling = ColorProfileHandling.Convert, SkipMetadata = skipMetadata };

        ImageInfo preservedInfo = Image.Identify(preserveOptions, source);
        ImageInfo convertedInfo = Image.Identify(convertOptions, source);

        // GIF's six-byte header and seven-byte logical screen descriptor precede this fixture's 256-entry global RGB table.
        ReadOnlySpan<Rgb24> encodedPalette = MemoryMarshal.Cast<byte, Rgb24>(source.AsSpan(13, 256 * 3));

        using Image<TPixel> preserved = Image.Load<TPixel>(preserveOptions, source);
        using Image<TPixel> converted = Image.Load<TPixel>(convertOptions, source);

        ColorProfileConverter converter = ColorProfileConverter.CreateForDecoding(
            preservedInfo.Metadata.IccProfile,
            MemoryAllocator.Default,
            false);
        Rgb[] expectedPalette = new Rgb[encodedPalette.Length];

        // Convert the encoded lookup once to keep the expected palette independent of GIF pixel expansion.
        for (int i = 0; i < encodedPalette.Length; i++)
        {
            expectedPalette[i] = Rgb.FromScaledVector4(PixelOperations<Rgb24>.Instance.ToVector4(
                Configuration.Default,
                encodedPalette[i],
                PixelVectorRepresentation.Normalized));
        }

        converter.Convert(expectedPalette, expectedPalette);

        ReadOnlySpan<Color> identifiedPalette = preservedInfo.Metadata.GetGifMetadata().GlobalColorTable.Value.Span;
        ReadOnlySpan<Color> convertedInfoPalette = convertedInfo.Metadata.GetGifMetadata().GlobalColorTable.Value.Span;
        ReadOnlySpan<Color> preservedPalette = preserved.Metadata.GetGifMetadata().GlobalColorTable.Value.Span;
        ReadOnlySpan<Color> convertedPalette = converted.Metadata.GetGifMetadata().GlobalColorTable.Value.Span;

        Assert.Equal(256, identifiedPalette.Length);
        Assert.Equal(256, convertedInfoPalette.Length);
        Assert.Equal(256, preservedPalette.Length);
        Assert.Equal(256, convertedPalette.Length);

        for (int i = 0; i < encodedPalette.Length; i++)
        {
            Color expectedIdentified = Color.FromNormalizedVector(expectedPalette[i].ToScaledVector4());
            Color expected = Color.FromPixel(PixelOperations<TPixel>.Instance.FromVector4(
                Configuration.Default, expectedPalette[i].ToScaledVector4(), PixelVectorRepresentation.UnassociatedNormalized));

            Assert.Equal(expectedIdentified, identifiedPalette[i]);
            Assert.Equal(expectedIdentified, convertedInfoPalette[i]);
            Assert.Equal(expected, preservedPalette[i]);
            Assert.Equal(expected, convertedPalette[i]);
        }

        Assert.NotEqual(Color.FromPixel(encodedPalette[100]), identifiedPalette[100]);
        Assert.Equal(identifiedPalette[0], preservedInfo.Metadata.GetGifMetadata().BackgroundColor);
        Assert.Equal(convertedInfoPalette[0], convertedInfo.Metadata.GetGifMetadata().BackgroundColor);
        Assert.Equal(preservedPalette[0], preserved.Metadata.GetGifMetadata().BackgroundColor);
        Assert.Equal(convertedPalette[0], converted.Metadata.GetGifMetadata().BackgroundColor);
        Assert.Equal(preservedInfo.Metadata.IccProfile.ToByteArray(), preserved.Metadata.IccProfile.ToByteArray());
        Assert.Null(convertedInfo.Metadata.IccProfile);
        Assert.Null(converted.Metadata.IccProfile);

        // Every encoded pixel uses palette index 35, so one expected color covers the whole 8x8 frame.
        TPixel expectedPixel = Color.FromNormalizedVector(expectedPalette[35].ToScaledVector4()).ToPixel<TPixel>();

        for (int y = 0; y < preserved.Height; y++)
        {
            for (int x = 0; x < preserved.Width; x++)
            {
                Assert.Equal(expectedPixel, preserved[x, y]);
            }
        }

        ImageComparer.Exact.VerifySimilarity(preserved, converted);
    }

    /// <summary>
    /// Verifies that associated destination pixels retain their alpha representation in converted GIF palettes.
    /// </summary>
    /// <param name="skipMetadata">Whether optional metadata is skipped.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Decode_ExifToolIcc_ConvertsAssociatedPaletteAndAppliesRetention(bool skipMetadata)
    {
        byte[] source = TestFile.Create(TestImages.Gif.ExifToolIcc).Bytes;
        AssertExifToolIccPaletteAndRetention<Rgba32P>(source, skipMetadata);
        AssertExifToolIccPaletteAndRetention<RgbaVectorP>(source, skipMetadata);
    }

    /// <summary>
    /// The four palette colors in the stored frame geometry fixtures.
    /// </summary>
    private static readonly Rgba32[] GeometryTestColorTable =
    [
        new(255, 0, 0), new(0, 255, 0), new(0, 0, 255), new(255, 255, 255)
    ];

    [Theory]
    [WithFileCollection(nameof(MultiFrameTestFiles), PixelTypes.Rgba32)]
    public void Decode_VerifyAllFrames<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        image.DebugSaveMultiFrame(provider);
        image.CompareToReferenceOutputMultiFrame(provider, ImageComparer.Exact);
    }

    [Theory]
    [WithFile(TestImages.Gif.AnimatedLoop, PixelTypes.Rgba32)]
    [WithFile(TestImages.Gif.AnimatedLoopInterlaced, PixelTypes.Rgba32)]
    public void Decode_Animated<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        image.DebugSaveMultiFrame(provider);
        image.CompareToReferenceOutputMultiFrame(provider, ImageComparer.Exact);
    }

    [Theory]
    [WithFile(TestImages.Gif.AnimatedTransparentNoRestore, PixelTypes.Rgba32)]
    [WithFile(TestImages.Gif.AnimatedTransparentRestorePrevious, PixelTypes.Rgba32)]
    [WithFile(TestImages.Gif.AnimatedTransparentLoop, PixelTypes.Rgba32)]
    [WithFile(TestImages.Gif.AnimatedTransparentFirstFrameRestorePrev, PixelTypes.Rgba32)]
    public void Decode_Animated_WithTransparency<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        image.DebugSaveMultiFrame(provider);
        image.CompareToReferenceOutputMultiFrame(provider, ImageComparer.Exact);
    }

    [Theory]
    [WithFile(TestImages.Gif.StaticNontransparent, PixelTypes.Rgba32)]
    [WithFile(TestImages.Gif.StaticTransparent, PixelTypes.Rgba32)]
    public void Decode_Static_No_Animation<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        image.DebugSave(provider);
        image.CompareFirstFrameToReferenceOutput(ImageComparer.Exact, provider);
    }

    [Theory]
    [WithFile(TestImages.Gif.Issues.Issue2450_A, PixelTypes.Rgba32)]
    [WithFile(TestImages.Gif.Issues.Issue2450_B, PixelTypes.Rgba32)]
    public void Decode_Issue2450<TPixel>(TestImageProvider<TPixel> provider)
    where TPixel : unmanaged, IPixel<TPixel>
    {
        // Images have many frames, only compare a selection of them.
        static bool Predicate(int i, int _) => i % 8 == 0;

        using Image<TPixel> image = provider.GetImage();
        image.DebugSaveMultiFrame(provider, predicate: Predicate);
        image.CompareToReferenceOutputMultiFrame(provider, ImageComparer.Exact, predicate: Predicate);
    }

    [Theory]
    [WithFile(TestImages.Gif.Giphy, PixelTypes.Rgba32)]
    public void GifDecoder_Decode_Resize<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        DecoderOptions options = new(Configuration.Default)
        {
            TargetSize = new Size { Width = 150, Height = 150 },
            MaxFrames = 1
        };

        using Image<TPixel> image = provider.GetImage(GifDecoder.Instance, options);

        FormattableString details = $"{options.TargetSize.Value.Width}_{options.TargetSize.Value.Height}";

        image.DebugSave(provider, testOutputDetails: details, appendPixelTypeToFileName: false);

        // Floating point differences in FMA used in the ResizeKernel result in minor pixel differences.
        // Output have been manually verified.
        // For more details see discussion: https://github.com/SixLabors/ImageSharp/pull/1513#issuecomment-763643594
        image.CompareToReferenceOutput(
            ImageComparer.TolerantPercentage(Fma.IsSupported ? 0.0001F : 0.0002F),
            provider,
            testOutputDetails: details,
            appendPixelTypeToFileName: false);
    }

    [Fact]
    public unsafe void Decode_NonTerminatedFinalFrame()
    {
        TestFile testFile = TestFile.Create(TestImages.Gif.Rings);

        int length = testFile.Bytes.Length - 2;

        fixed (byte* data = testFile.Bytes.AsSpan(0, length))
        {
            using UnmanagedMemoryStream stream = new(data, length);
            using Image<Rgba32> image = GifDecoder.Instance.Decode<Rgba32>(DecoderOptions.Default, stream);
            Assert.Equal((200, 200), (image.Width, image.Height));
        }
    }

    [Theory]
    [WithFile(TestImages.Gif.Trans, TestPixelTypes)]
    public void GifDecoder_IsNotBoundToSinglePixelType<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        image.DebugSave(provider);
        image.CompareFirstFrameToReferenceOutput(ImageComparer.Exact, provider);
    }

    [Theory]
    [WithFile(TestImages.Gif.M4nb, PixelTypes.Rgba32, 5)]
    [WithFile(TestImages.Gif.Rings, PixelTypes.Rgba32, 1)]
    [WithFile(TestImages.Gif.MixedDisposal, PixelTypes.Rgba32, 11)]
    public void Decode_VerifyRootFrameAndFrameCount<TPixel>(TestImageProvider<TPixel> provider, int expectedFrameCount)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        Assert.Equal(expectedFrameCount, image.Frames.Count);
        image.DebugSave(provider);
        image.CompareFirstFrameToReferenceOutput(ImageComparer.Exact, provider);
    }

    [Theory]
    [WithFile(TestImages.Gif.Giphy, PixelTypes.Rgba32)]
    public void CanDecodeJustOneFrame<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        DecoderOptions options = new(Configuration.Default) { MaxFrames = 1 };
        using Image<TPixel> image = provider.GetImage(GifDecoder.Instance, options);
        Assert.Equal(1, image.Frames.Count);
    }

    [Theory]
    [WithFile(TestImages.Gif.Giphy, PixelTypes.Rgba32)]
    public void CanDecodeAllFrames<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(GifDecoder.Instance);
        Assert.True(image.Frames.Count > 1);
    }

    [Theory]
    [InlineData(TestImages.Gif.Giphy, 8)]
    [InlineData(TestImages.Gif.Rings, 8)]
    [InlineData(TestImages.Gif.Trans, 8)]
    public void DetectPixelSize(string imagePath, int expectedPixelSize)
    {
        TestFile testFile = TestFile.Create(imagePath);
        using MemoryStream stream = new(testFile.Bytes, false);

        ImageInfo imageInfo = Image.Identify(stream);

        Assert.NotNull(imageInfo);
        Assert.Equal(expectedPixelSize, imageInfo.PixelType.BitsPerPixel);
    }

    [Theory]
    [WithFile(TestImages.Gif.ZeroSize, PixelTypes.Rgba32)]
    [WithFile(TestImages.Gif.ZeroWidth, PixelTypes.Rgba32)]
    [WithFile(TestImages.Gif.ZeroHeight, PixelTypes.Rgba32)]
    public void Decode_WithInvalidDimensions_DoesThrowException<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Exception ex = Record.Exception(
            () =>
            {
                using Image<TPixel> image = provider.GetImage(GifDecoder.Instance);
            });
        Assert.NotNull(ex);
        Assert.Contains("Width or height should not be 0", ex.Message);
    }

    [Theory]
    [WithFile(TestImages.Gif.MaxWidth, PixelTypes.Rgba32, 65535, 1)]
    [WithFile(TestImages.Gif.MaxHeight, PixelTypes.Rgba32, 1, 65535)]
    public void Decode_WithMaxDimensions_Works<TPixel>(TestImageProvider<TPixel> provider, int expectedWidth, int expectedHeight)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(GifDecoder.Instance);
        Assert.Equal(expectedWidth, image.Width);
        Assert.Equal(expectedHeight, image.Height);
    }

    [Fact]
    public void CanDecodeIntermingledImages()
    {
        using Image<Rgba32> kumin1 = Image.Load<Rgba32>(TestFile.Create(TestImages.Gif.Kumin).Bytes);

        // A PNG decode between the two GIF decodes checks that decoder state does not leak between images.
        using Image icon = Image.Load(TestFile.Create(TestImages.Png.Icon).Bytes);
        using Image<Rgba32> kumin2 = Image.Load<Rgba32>(TestFile.Create(TestImages.Gif.Kumin).Bytes);

        for (int i = 0; i < kumin1.Frames.Count; i++)
        {
            ImageFrame<Rgba32> first = kumin1.Frames[i];
            ImageFrame<Rgba32> second = kumin2.Frames[i];

            Assert.True(second.DangerousTryGetSinglePixelMemory(out Memory<Rgba32> secondMemory));

            first.ComparePixelBufferTo(secondMemory.Span);
        }
    }

    // https://github.com/SixLabors/ImageSharp/issues/1530
    [Theory]
    [WithFile(TestImages.Gif.Issues.Issue1530, PixelTypes.Rgba32)]
    public void Issue1530_BadDescriptorDimensions<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        image.DebugSaveMultiFrame(provider);
        image.CompareToReferenceOutputMultiFrame(provider, ImageComparer.Exact);
    }

    // https://github.com/SixLabors/ImageSharp/issues/2758
    [Theory]
    [WithFile(TestImages.Gif.Issues.Issue2758, PixelTypes.Rgba32)]
    public void Issue2758_BadDescriptorDimensions<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        image.DebugSaveMultiFrame(provider);
        image.CompareToReferenceOutputMultiFrame(provider, ImageComparer.Exact);
    }

    // https://github.com/SixLabors/ImageSharp/issues/405
    [Theory]
    [WithFile(TestImages.Gif.Issues.BadAppExtLength, PixelTypes.Rgba32)]
    [WithFile(TestImages.Gif.Issues.BadAppExtLength_2, PixelTypes.Rgba32)]
    public void Issue405_BadApplicationExtensionBlockLength<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(GifDecoder.Instance, new DecoderOptions(Configuration.Default) { MaxFrames = 1 });
        image.DebugSave(provider);

        image.CompareFirstFrameToReferenceOutput(ImageComparer.Exact, provider);
    }

    // https://github.com/SixLabors/ImageSharp/issues/1668
    [Theory]
    [WithFile(TestImages.Gif.Issues.InvalidColorIndex, PixelTypes.Rgba32)]
    public void Issue1668_InvalidColorIndex<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(GifDecoder.Instance, new DecoderOptions(Configuration.Default) { MaxFrames = 1 });
        image.DebugSave(provider);

        image.CompareFirstFrameToReferenceOutput(ImageComparer.Exact, provider);
    }

    [Theory]
    [WithFile(TestImages.Gif.Giphy, PixelTypes.Rgba32)]
    [WithFile(TestImages.Gif.Kumin, PixelTypes.Rgba32)]
    public void GifDecoder_DegenerateMemoryRequest_ShouldTranslateTo_ImageFormatException<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        provider.LimitAllocatorBufferCapacity().InPixelsSqrt(10);
        InvalidImageContentException ex = Assert.Throws<InvalidImageContentException>(() => provider.GetImage(GifDecoder.Instance));
        Assert.IsType<InvalidMemoryOperationException>(ex.InnerException);
    }

    [Theory]
    [WithFile(TestImages.Gif.Giphy, PixelTypes.Rgba32)]
    [WithFile(TestImages.Gif.Kumin, PixelTypes.Rgba32)]
    public void GifDecoder_CanDecode_WithLimitedAllocatorBufferCapacity(
        TestImageProvider<Rgba32> provider)
    {
        static void RunTest(string providerDump, string nonContiguousBuffersStr)
        {
            TestImageProvider<Rgba32> provider
                = BasicSerializer.Deserialize<TestImageProvider<Rgba32>>(providerDump);

            provider.LimitAllocatorBufferCapacity().InPixelsSqrt(100);

            using Image<Rgba32> image = provider.GetImage(GifDecoder.Instance);
            image.DebugSave(provider, nonContiguousBuffersStr);
            image.CompareToOriginal(provider);
        }

        string providerDump = BasicSerializer.Serialize(provider);
        RemoteExecutor.Invoke(
                RunTest,
                providerDump,
                "Disco")
            .Dispose();
    }

    // https://github.com/SixLabors/ImageSharp/issues/1962
    [Theory]
    [WithFile(TestImages.Gif.Issues.Issue1962NoColorTable, PixelTypes.Rgba32)]
    public void Issue1962<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(GifDecoder.Instance, new DecoderOptions(Configuration.Default) { MaxFrames = 1 });
        image.DebugSave(provider);

        image.CompareFirstFrameToReferenceOutput(ImageComparer.Exact, provider);
    }

    // https://github.com/SixLabors/ImageSharp/issues/2012
    [Theory]
    [WithFile(TestImages.Gif.Issues.Issue2012EmptyXmp, PixelTypes.Rgba32)]
    public void Issue2012EmptyXmp<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(GifDecoder.Instance, new DecoderOptions(Configuration.Default) { MaxFrames = 1 });

        image.DebugSave(provider);
        image.CompareFirstFrameToReferenceOutput(ImageComparer.Exact, provider);
    }

    // https://github.com/SixLabors/ImageSharp/issues/2012
    [Theory]
    [WithFile(TestImages.Gif.Issues.Issue2012BadMinCode, PixelTypes.Rgba32)]
    public void Issue2012BadMinCode<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        image.DebugSave(provider);
        image.CompareToReferenceOutput(provider);
    }

    // https://bugzilla.mozilla.org/show_bug.cgi?id=55918
    [Theory]
    [WithFile(TestImages.Gif.Issues.DeferredClearCode, PixelTypes.Rgba32)]
    public void IssueDeferredClearCode<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();

        image.DebugSave(provider);
        image.CompareFirstFrameToReferenceOutput(ImageComparer.Exact, provider);
    }

    // https://github.com/SixLabors/ImageSharp/issues/2743
    [Theory]
    [WithFile(TestImages.Gif.Issues.BadMaxLzwBits, PixelTypes.Rgba32)]
    public void IssueTooLargeLzwBits<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        image.DebugSaveMultiFrame(provider);
        image.CompareToReferenceOutputMultiFrame(provider, ImageComparer.Exact);
    }

    // https://github.com/SixLabors/ImageSharp/issues/2859
    [Theory]
    [WithFile(TestImages.Gif.Issues.Issue2859_A, PixelTypes.Rgba32)]
    [WithFile(TestImages.Gif.Issues.Issue2859_B, PixelTypes.Rgba32)]
    public void Issue2859_LZWPixelStackOverflow<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        image.DebugSaveMultiFrame(provider);
        image.CompareToReferenceOutputMultiFrame(provider, ImageComparer.Exact);
    }

    // https://github.com/SixLabors/ImageSharp/issues/2953
    [Theory]
    [WithFile(TestImages.Gif.Issues.Issue2953, PixelTypes.Rgba32)]
    public void Issue2953<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // We should throw a InvalidImageContentException when trying to identify or load an invalid GIF file.
        TestFile testFile = TestFile.Create(provider.SourceFileOrDescription);

        Assert.Throws<InvalidImageContentException>(() => Image.Identify(testFile.FullPath));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(testFile.FullPath));

        DecoderOptions options = new(Configuration.Default) { SkipMetadata = true };
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(options, testFile.FullPath));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(options, testFile.FullPath));
    }

    [Theory]
    [WithFile(TestImages.Gif.Issues.Issue2980, PixelTypes.Rgba32)]
    public void Issue2980<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        image.DebugSaveMultiFrame(provider);
        image.CompareToReferenceOutputMultiFrame(provider, ImageComparer.Exact);
    }

    [Fact]
    public void Identify_MalformedApplicationExtension_IgnoresNonCriticalErrorsByDefault()
    {
        ImageInfo info = Image.Identify(CreateGifWithMalformedApplicationExtension());
        Assert.Equal(1, info.Width);
        Assert.Equal(1, info.Height);
    }

    [Fact]
    public void Decode_MalformedApplicationExtension_IgnoresNonCriticalErrorsByDefault()
    {
        using Image<Rgba32> image = Image.Load<Rgba32>(CreateGifWithMalformedApplicationExtension());
        Assert.Equal(1, image.Width);
        Assert.Equal(1, image.Height);
    }

    [Fact]
    public void Identify_MalformedApplicationExtension_ThrowsWithStrict()
    {
        DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = SegmentIntegrityHandling.Strict };
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(options, CreateGifWithMalformedApplicationExtension()));
    }

    [Fact]
    public void Decode_MalformedApplicationExtension_ThrowsWithStrict()
    {
        DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = SegmentIntegrityHandling.Strict };
        Assert.Throws<InvalidImageContentException>(() =>
        {
            using Image<Rgba32> image = Image.Load<Rgba32>(options, CreateGifWithMalformedApplicationExtension());
        });
    }

    /// <summary>
    /// Invalid LZW table codes fail unless image data errors are explicitly ignored.
    /// Recovery retains completed rows and continues to the following animation frame.
    /// </summary>
    /// <param name="path">The stored GIF with an invalid first code or an invalid code after a clear.</param>
    /// <param name="completedRows">The number of valid rows before the invalid code.</param>
    /// <param name="frameCount">The number of stored animation frames.</param>
    [Theory]
    [InlineData(TestImages.Gif.LzwCodeOutsideTable, 0, 1)]
    [InlineData(TestImages.Gif.LzwCodeOutsideTableHiddenRow, 1, 2)]
    public void Decode_LzwCodePastCodeTables_RespectsIntegrityHandling(string path, int completedRows, int frameCount)
    {
        byte[] data = TestFile.Create(path).Bytes;

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = integrity };
            if (integrity is not SegmentIntegrityHandling.IgnoreImageData)
            {
                Assert.Throws<InvalidImageContentException>(() =>
                {
                    using Image<Rgba32> image = Image.Load<Rgba32>(options, data);
                });

                continue;
            }

            using Image<Rgba32> actual = Image.Load<Rgba32>(options, data);
            Assert.Equal(new Size(4, frameCount == 1 ? 4 : 2), actual.Size);
            Assert.Equal(frameCount, actual.Frames.Count);

            for (int y = 0; y < actual.Height; y++)
            {
                for (int x = 0; x < actual.Width; x++)
                {
                    // A completed row is red. An undecoded row keeps the frame's transparent background.
                    Assert.Equal(y < completedRows ? new Rgba32(255, 0, 0) : default, actual[x, y]);

                    if (frameCount == 2)
                    {
                        // The complete green frame after the corrupt frame proves that sub-block recovery resumed correctly.
                        Assert.Equal(new Rgba32(0, 255, 0), actual.Frames[1][x, y]);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Identify uses LZW index skipping and must apply the same image data policy as full decoding.
    /// </summary>
    /// <param name="path">The stored GIF with an invalid table code.</param>
    /// <param name="frameCount">The number of stored animation frames.</param>
    [Theory]
    [InlineData(TestImages.Gif.LzwCodeOutsideTable, 1)]
    [InlineData(TestImages.Gif.LzwCodeOutsideTableHiddenRow, 2)]
    public void Identify_LzwCodePastCodeTables_RespectsIntegrityHandling(string path, int frameCount)
    {
        byte[] data = TestFile.Create(path).Bytes;

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = integrity };
            if (integrity is not SegmentIntegrityHandling.IgnoreImageData)
            {
                Assert.Throws<InvalidImageContentException>(() => Image.Identify(options, data));
                continue;
            }

            ImageInfo info = Image.Identify(options, data);
            Assert.Equal(new Size(4, frameCount == 1 ? 4 : 2), info.Size);
            Assert.Equal(frameCount, info.FrameMetadataCollection.Count);
        }
    }

    /// <summary>
    /// Identify reads the LZW data of a frame whose index count is larger than <see cref="int.MaxValue"/>.
    /// It then applies the same image data policy as full decoding.
    /// </summary>
    [Fact]
    public void Identify_LargeFrameWithLzwCodePastCodeTables_RespectsIntegrityHandling()
    {
        // The file has a 1x1 logical screen and one 65535x65535 frame. The first LZW code of the frame is outside the code tables.
        byte[] data = TestFile.Create(TestImages.Gif.Frame65535x65535LzwCodeOutsideTable).Bytes;

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = integrity };
            if (integrity is not SegmentIntegrityHandling.IgnoreImageData)
            {
                Assert.Throws<InvalidImageContentException>(() => Image.Identify(options, data));
                continue;
            }

            ImageInfo info = Image.Identify(options, data);
            Assert.Equal(new Size(1, 1), info.Size);
            Assert.Single(info.FrameMetadataCollection);
        }
    }

    /// <summary>
    /// Keeps the decoded rows by default when the LZW data of a frame ends early.
    /// Throws when the integrity mode does not ignore image data errors.
    /// </summary>
    [Fact]
    public void Decode_TruncatedFrameData_RespectsIntegrityHandling()
    {
        byte[] complete = TestFile.Create(TestImages.Gif.Rings).Bytes;

        // The stored file has one frame. Half of the file ends inside its LZW data.
        byte[] data = complete.AsSpan(0, complete.Length / 2).ToArray();

        foreach (SegmentIntegrityHandling integrity in new[] { SegmentIntegrityHandling.Strict, SegmentIntegrityHandling.IgnoreAncillary })
        {
            DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = integrity };
            Assert.Throws<InvalidImageContentException>(() => Image.Identify(options, data));
            Assert.Throws<InvalidImageContentException>(() =>
            {
                using Image<Rgba32> image = Image.Load<Rgba32>(options, data);
            });
        }

        // The default options ignore image data errors. The frame has no interlace, so the decoder writes its pixels in
        // row order. The indices after the end of the LZW data are 0. The frame has no transparent index, so those
        // pixels get color 0 of the global color table. That table follows the 13-byte header and screen descriptor.
        Rgba32 fill = new(complete[13], complete[14], complete[15], byte.MaxValue);
        using Image<Rgba32> full = Image.Load<Rgba32>(complete);
        using Image<Rgba32> actual = Image.Load<Rgba32>(data);
        using Image<Rgba32> expected = PartialDecodeExpectation.Create(full.Frames.RootFrame, actual.Frames.RootFrame, 1, false, _ => fill);
        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    /// <summary>
    /// Decodes a file that has complete frames but no trailer in every integrity mode.
    /// A missing trailer is not damaged image data.
    /// </summary>
    [Fact]
    public void Decode_MissingTrailer_IsNotImageDataError()
    {
        byte[] complete = TestFile.Create(TestImages.Gif.Rings).Bytes;

        // The last byte of the stored file is the trailer.
        byte[] data = complete.AsSpan(0, complete.Length - 1).ToArray();
        using Image<Rgba32> expected = Image.Load<Rgba32>(complete);

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = integrity };
            using Image<Rgba32> actual = Image.Load<Rgba32>(options, data);
            ImageComparer.Exact.VerifySimilarity(expected, actual);
        }
    }

    /// <summary>
    /// The data sub-blocks of a frame end before its last index. By default, the decoder keeps the decoded rows of the
    /// frame and decodes the next frame. Throws when the integrity mode does not ignore image data errors.
    /// </summary>
    [Fact]
    public void Decode_FrameDataEndsBeforeLastIndex_DecodesNextFrame()
    {
        // GIF89a, sections 18 to 22 and Appendix F. https://www.w3.org/Graphics/GIF/spec-gif89a.txt
        // The 4 x 4 screen has a global color table with 4 colors: black, red, green and blue.
        // Each frame covers the screen and has LZW minimum code size 2. Thus, the clear code is 4, the end code is 5,
        // and each code has 3 bits. The codes repeat clear, index, index, so the code size does not increase.
        // The single sub-block of frame 1 holds the codes of 8 red pixels and a clear code. The block terminator
        // follows, so the data ends before the last 8 indices. Frame 2 holds the codes of 16 green pixels and the end code.
        byte[] data =
        [
            (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a',
            0x04, 0x00, 0x04, 0x00, 0x81, 0x00, 0x00,
            0x00, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00, 0xFF,
            0x2C, 0x00, 0x00, 0x00, 0x00, 0x04, 0x00, 0x04, 0x00, 0x00,
            0x02, 0x05, 0x4C, 0x98, 0x30, 0x61, 0x42, 0x00,
            0x2C, 0x00, 0x00, 0x00, 0x00, 0x04, 0x00, 0x04, 0x00, 0x00,
            0x02, 0x0A, 0x94, 0x28, 0x51, 0xA2, 0x44, 0x89, 0x12, 0x25, 0x4A, 0x05, 0x00,
            0x3B
        ];

        foreach (SegmentIntegrityHandling integrity in new[] { SegmentIntegrityHandling.Strict, SegmentIntegrityHandling.IgnoreAncillary })
        {
            DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = integrity };
            Assert.Throws<InvalidImageContentException>(() => Image.Identify(options, data));
            Assert.Throws<InvalidImageContentException>(() =>
            {
                using Image<Rgba32> image = Image.Load<Rgba32>(options, data);
            });
        }

        // The default options ignore image data errors. The two decoded rows of frame 1 are red. The indices after the
        // end of the data are 0. The frames have no transparent index, so the last two rows get color 0, black.
        // Frame 2 loses no bytes to frame 1, so it is completely green.
        Rgba32 black = new(0, 0, 0);
        Rgba32 red = new(255, 0, 0);
        Rgba32[] firstFrame = [.. Enumerable.Repeat(red, 8), .. Enumerable.Repeat(black, 8)];
        using Image<Rgba32> expected = Image.LoadPixelData(firstFrame, 4, 4);
        using (Image<Rgba32> secondFrame = new(4, 4, new Rgba32(0, 255, 0)))
        {
            expected.Frames.AddFrame(secondFrame.Frames.RootFrame);
        }

        ImageInfo info = Image.Identify(data);
        Assert.Equal(2, info.FrameMetadataCollection.Count);

        using Image<Rgba32> actual = Image.Load<Rgba32>(data);
        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    /// <summary>
    /// A complete green frame comes before a damaged block. The damaged block is image data, because it controls a later frame. In the Strict and
    /// IgnoreAncillary modes, the decoder throws. In the IgnoreImageData mode, the decoder keeps the green frame and each complete frame after a frame without
    /// pixels.
    /// </summary>
    /// <param name="damage">The damaged block after the green frame.</param>
    /// <param name="frameCount">The frame count that the IgnoreImageData mode keeps.</param>
    [Theory]
    [InlineData("TruncatedGraphicControlExtension", 1)]
    [InlineData("TruncatedImageDescriptor", 1)]
    [InlineData("TruncatedLocalColorTable", 1)]
    [InlineData("ZeroSizeImageDescriptor", 2)]
    public void Decode_DamagedBlockAfterFrame_KeepsDecodedFrames(string damage, int frameCount)
    {
        // GIF89a, sections 18 to 23. https://www.w3.org/Graphics/GIF/spec-gif89a.txt
        // The 4 x 4 screen has a global color table with 4 colors: black, red, green and blue.
        byte[] header =
        [
            (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a',
            0x04, 0x00, 0x04, 0x00, 0x81, 0x00, 0x00,
            0x00, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00, 0xFF,
        ];

        // A frame that covers the screen. Its LZW data holds the codes of 16 green pixels and the end code.
        byte[] greenFrame =
        [
            0x2C, 0x00, 0x00, 0x00, 0x00, 0x04, 0x00, 0x04, 0x00, 0x00,
            0x02, 0x0A, 0x94, 0x28, 0x51, 0xA2, 0x44, 0x89, 0x12, 0x25, 0x4A, 0x05, 0x00,
        ];

        byte[] damaged = damage switch
        {
            // The data ends after 2 of the 6 bytes of the extension.
            "TruncatedGraphicControlExtension" => [0x21, 0xF9, 0x04, 0x00],

            // The data ends after 3 of the 9 bytes of the descriptor.
            "TruncatedImageDescriptor" => [0x2C, 0x00, 0x00],

            // The descriptor declares a local color table with 4 entries, but the data ends after 5 of its 12 bytes.
            "TruncatedLocalColorTable" => [0x2C, 0x00, 0x00, 0x00, 0x00, 0x04, 0x00, 0x04, 0x00, 0x81, 0x00, 0x00, 0x00, 0xFF, 0x00],

            // The descriptor has a width of 0. The minimum code size and an empty sub-block list follow it, then a second green frame and the trailer.
            _ => [0x2C, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x04, 0x00, 0x00, 0x02, 0x00, .. greenFrame, 0x3B],
        };

        byte[] data = [.. header, .. greenFrame, .. damaged];

        foreach (SegmentIntegrityHandling integrity in new[] { SegmentIntegrityHandling.Strict, SegmentIntegrityHandling.IgnoreAncillary })
        {
            DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = integrity };
            Assert.Throws<InvalidImageContentException>(() => Image.Identify(options, data));
            Assert.Throws<InvalidImageContentException>(() =>
            {
                using Image<Rgba32> image = Image.Load<Rgba32>(options, data);
            });
        }

        using Image<Rgba32> expected = new(4, 4, new Rgba32(0, 255, 0));
        for (int i = 1; i < frameCount; i++)
        {
            expected.Frames.AddFrame(expected.Frames.RootFrame);
        }

        DecoderOptions ignore = new(Configuration.Default) { SegmentIntegrityHandling = SegmentIntegrityHandling.IgnoreImageData };
        ImageInfo info = Image.Identify(ignore, data);
        Assert.Equal(frameCount, info.FrameMetadataCollection.Count);

        using Image<Rgba32> actual = Image.Load<Rgba32>(ignore, data);
        Assert.Equal(frameCount, actual.Frames.Count);
        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    /// <summary>
    /// An extension with an unknown label comes before the frame. The decoder skips its data sub-blocks, as GIF89a section 12 requires, and decodes the frame
    /// in each integrity mode.
    /// </summary>
    [Fact]
    public void Decode_UnknownExtensionLabel_SkipsExtension()
    {
        // GIF89a, sections 12, 15 and 18 to 22. https://www.w3.org/Graphics/GIF/spec-gif89a.txt
        // The 4 x 4 screen has a global color table with 4 colors: black, red, green and blue. The extension with label 0x99 holds one sub-block with an image
        // separator and two zero bytes. If the decoder reads the sub-block size as a block label, it reads that separator as the start of a frame. That frame
        // has a width of 0. The real frame covers the screen. Its LZW data holds the codes of 16 green pixels and the end code.
        byte[] data =
        [
            (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a',
            0x04, 0x00, 0x04, 0x00, 0x81, 0x00, 0x00,
            0x00, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00, 0xFF,
            0x21, 0x99, 0x03, 0x2C, 0x00, 0x00, 0x00,
            0x2C, 0x00, 0x00, 0x00, 0x00, 0x04, 0x00, 0x04, 0x00, 0x00,
            0x02, 0x0A, 0x94, 0x28, 0x51, 0xA2, 0x44, 0x89, 0x12, 0x25, 0x4A, 0x05, 0x00,
            0x3B
        ];

        using Image<Rgba32> expected = new(4, 4, new Rgba32(0, 255, 0));

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = integrity };
            ImageInfo info = Image.Identify(options, data);
            Assert.Single(info.FrameMetadataCollection);

            using Image<Rgba32> actual = Image.Load<Rgba32>(options, data);
            Assert.Single(actual.Frames);
            ImageComparer.Exact.VerifySimilarity(expected, actual);
        }
    }

    /// <summary>
    /// The first frame has no color table. The decoder reads its LZW minimum code size and skips its data sub-blocks, so it decodes the second frame in each
    /// integrity mode.
    /// </summary>
    [Fact]
    public void Decode_FrameWithoutColorTable_DecodesNextFrame()
    {
        // GIF89a, sections 18 to 22. https://www.w3.org/Graphics/GIF/spec-gif89a.txt
        // The 4 x 4 screen has no global color table. Each frame covers the screen and holds the LZW codes of 16 pixels with index 2 and the end code. The
        // first frame has no local color table, so it has no colors and keeps its transparent pixels. The second frame has a local color table with 4 colors:
        // black, red, green and blue. If the decoder reads the minimum code size as a sub-block size, it loses the block alignment.
        byte[] data =
        [
            (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a',
            0x04, 0x00, 0x04, 0x00, 0x00, 0x00, 0x00,
            0x2C, 0x00, 0x00, 0x00, 0x00, 0x04, 0x00, 0x04, 0x00, 0x00,
            0x02, 0x0A, 0x94, 0x28, 0x51, 0xA2, 0x44, 0x89, 0x12, 0x25, 0x4A, 0x05, 0x00,
            0x2C, 0x00, 0x00, 0x00, 0x00, 0x04, 0x00, 0x04, 0x00, 0x81,
            0x00, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00, 0xFF,
            0x02, 0x0A, 0x94, 0x28, 0x51, 0xA2, 0x44, 0x89, 0x12, 0x25, 0x4A, 0x05, 0x00,
            0x3B
        ];

        // The second frame starts from a copy of the first frame, and its green pixels cover the screen.
        using Image<Rgba32> expected = new(4, 4);
        using (Image<Rgba32> secondFrame = new(4, 4, new Rgba32(0, 255, 0)))
        {
            expected.Frames.AddFrame(secondFrame.Frames.RootFrame);
        }

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new(Configuration.Default) { SegmentIntegrityHandling = integrity };
            ImageInfo info = Image.Identify(options, data);
            Assert.Equal(2, info.FrameMetadataCollection.Count);

            using Image<Rgba32> actual = Image.Load<Rgba32>(options, data);
            Assert.Equal(2, actual.Frames.Count);
            ImageComparer.Exact.VerifySimilarity(expected, actual);
        }
    }

    /// <summary>
    /// Verifies that the decoder returns one frame when MaxFrames is 1 and the first frame uses the RestoreToPrevious disposal method.
    /// </summary>
    [Fact]
    public void Decode_MaxFramesAfterRestoreToPreviousFrame_ReturnsMaxFrames()
    {
        // GIF89a, sections 18 to 23. https://www.w3.org/Graphics/GIF/spec-gif89a.txt
        // The 4 x 4 screen has a global color table with 4 colors: black, red, green and blue. The graphic control extension of the first frame has the
        // packed value 0x0C. Bits 2 to 4 hold the disposal method 3, Restore to Previous. Each frame covers the screen. Its LZW data holds the codes of 16
        // green pixels and the end code.
        byte[] data =
        [
            (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a',
            0x04, 0x00, 0x04, 0x00, 0x81, 0x00, 0x00,
            0x00, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00, 0xFF, 0x00, 0x00, 0x00, 0xFF,
            0x21, 0xF9, 0x04, 0x0C, 0x00, 0x00, 0x00, 0x00,
            0x2C, 0x00, 0x00, 0x00, 0x00, 0x04, 0x00, 0x04, 0x00, 0x00,
            0x02, 0x0A, 0x94, 0x28, 0x51, 0xA2, 0x44, 0x89, 0x12, 0x25, 0x4A, 0x05, 0x00,
            0x2C, 0x00, 0x00, 0x00, 0x00, 0x04, 0x00, 0x04, 0x00, 0x00,
            0x02, 0x0A, 0x94, 0x28, 0x51, 0xA2, 0x44, 0x89, 0x12, 0x25, 0x4A, 0x05, 0x00,
            0x3B
        ];

        DecoderOptions options = new(Configuration.Default) { MaxFrames = 1 };
        using Image<Rgba32> expected = new(4, 4, new Rgba32(0, 255, 0));
        using Image<Rgba32> actual = Image.Load<Rgba32>(options, data);

        Assert.Single(actual.Frames);
        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    /// <summary>
    /// Clips stored frame rows to the logical screen without changing interlace order or later frame parsing.
    /// </summary>
    /// <param name="path">The stored GIF with a four-color row pattern and a second frame containing one white pixel.</param>
    /// <param name="width">The first frame's stored width.</param>
    /// <param name="height">The first frame's stored height.</param>
    /// <param name="left">The first frame's left offset.</param>
    /// <param name="top">The first frame's top offset.</param>
    [Theory]
    [InlineData(TestImages.Gif.Frame20x20At0x0Interlaced, 20, 20, 0, 0)]
    [InlineData(TestImages.Gif.Frame20x20At0x0Sequential, 20, 20, 0, 0)]
    [InlineData(TestImages.Gif.Frame10x10At0x5Interlaced, 10, 10, 0, 5)]
    [InlineData(TestImages.Gif.Frame10x10At0x5Sequential, 10, 10, 0, 5)]
    [InlineData(TestImages.Gif.Frame10x10At5x3Interlaced, 10, 10, 5, 3)]
    [InlineData(TestImages.Gif.Frame10x10At0x10Interlaced, 10, 10, 0, 10)]
    [InlineData(TestImages.Gif.Frame10x10At0x10Sequential, 10, 10, 0, 10)]
    [InlineData(TestImages.Gif.Frame10x20At0x8Interlaced, 10, 20, 0, 8)]
    [InlineData(TestImages.Gif.Frame10x20At0x9Interlaced, 10, 20, 0, 9)]
    [InlineData(TestImages.Gif.Frame10x1At0x0Interlaced, 10, 1, 0, 0)]
    [InlineData(TestImages.Gif.Frame10x2At0x0Interlaced, 10, 2, 0, 0)]
    [InlineData(TestImages.Gif.Frame10x3At0x7Interlaced, 10, 3, 0, 7)]
    [InlineData(TestImages.Gif.Frame10x4At0x0Interlaced, 10, 4, 0, 0)]
    [InlineData(TestImages.Gif.Frame4x4At12x0Interlaced, 4, 4, 12, 0)]
    [InlineData(TestImages.Gif.Frame4x4At12x0Sequential, 4, 4, 12, 0)]
    public void Decode_FrameExceedingLogicalScreen_WritesOnlyRowsInsideCanvas(string path, int width, int height, int left, int top)
    {
        using Image<Rgba32> image = Image.Load<Rgba32>(TestFile.Create(path).Bytes);

        Assert.Equal(new Size(10, 10), image.Size);
        Assert.Equal(2, image.Frames.Count);

        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                // Frame row n contains palette index n modulo four. Pixels outside its rectangle stay transparent.
                bool inFrame = x >= left && x < left + width && y >= top && y < top + height;
                Rgba32 expected = inFrame ? GeometryTestColorTable[(y - top) % 4] : default;
                Assert.Equal(expected, image[x, y]);
            }
        }

        // Even when the first frame is clipped or fully hidden, its data must not consume the next image descriptor.
        Assert.Equal(new Rgba32(255, 255, 255), image.Frames[1][0, 0]);
    }

    // The application extension declares a 5-byte application block (0x05), but GIF application
    // extensions require the fixed identifier/authentication block to be 11 bytes long.
    private static byte[] CreateGifWithMalformedApplicationExtension() =>
        [
            (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a',
            0x01, 0x00, 0x01, 0x00, 0x80, 0x00, 0x00,
            0x00, 0x00, 0x00, 0xFF, 0xFF, 0xFF,
            0x21, 0xFF, 0x05, (byte)'B', (byte)'a', (byte)'d', (byte)'A', (byte)'p', 0x00,
            0x21, 0xF9, 0x04, 0x01, 0x00, 0x00, 0x00, 0x00,
            0x2C, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00,
            0x02, 0x02, 0x44, 0x01, 0x00,
            0x3B
        ];

    /// <summary>
    /// Verifies that a RestoreToPrevious frame after a RestoreToBackground frame restores the cleared canvas. GIF89a section 23
    /// requires the decoder to restore the area to its state before the frame. That state is the canvas after the clear.
    /// </summary>
    [Fact]
    public void Decode_RestoreToPreviousAfterRestoreToBackground_RestoresClearedCanvas()
    {
        Rgba32 red = new(255, 0, 0);
        Rgba32 blue = new(0, 0, 255);
        Rgba32 green = new(0, 255, 0);

        // The first frame is red and clears its area after display.
        using Image<Rgba32> image = new(4, 4, red);
        image.Frames.RootFrame.Metadata.GetGifMetadata().DisposalMode = FrameDisposalMode.RestoreToBackground;

        // The second frame draws blue on the left half of the cleared canvas, and the decoder restores the canvas after display.
        ImageFrame<Rgba32> second = image.Frames.CreateFrame();
        second.Metadata.GetGifMetadata().DisposalMode = FrameDisposalMode.RestoreToPrevious;

        // The third frame draws green on the top row of the cleared canvas.
        ImageFrame<Rgba32> third = image.Frames.CreateFrame();
        third.Metadata.GetGifMetadata().DisposalMode = FrameDisposalMode.DoNotDispose;

        for (int i = 0; i < 4; i++)
        {
            second[0, i] = blue;
            second[1, i] = blue;
            third[i, 0] = green;
        }

        using Image<Rgba32> output = image.RoundTripThroughEncoder<Rgba32>(new GifEncoder());
        Assert.Equal(3, output.Frames.Count);
        Assert.Equal(blue, output.Frames[1][0, 3]);
        Assert.Equal(0, output.Frames[1][3, 3].A);

        // Only the top row of the third frame is visible. The restored canvas under the other rows is clear.
        Assert.Equal(green, output.Frames[2][3, 0]);
        Assert.Equal(0, output.Frames[2][0, 3].A);
        Assert.Equal(0, output.Frames[2][3, 3].A);
    }
}
