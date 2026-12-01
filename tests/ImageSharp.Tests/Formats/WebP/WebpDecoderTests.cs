// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers.Binary;
using System.Runtime.Intrinsics.X86;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;
using SixLabors.ImageSharp.Tests.TestUtilities.ReferenceCodecs;
using static SixLabors.ImageSharp.Tests.TestImages.Webp;

// ReSharper disable InconsistentNaming
namespace SixLabors.ImageSharp.Tests.Formats.Webp;

[Trait("Format", "Webp")]
[ValidateDisposedMemoryAllocations]
public class WebpDecoderTests
{
    private static MagickReferenceDecoder ReferenceDecoder => MagickReferenceDecoder.WebP;

    private static string TestImageLossyHorizontalFilterPath => Path.Combine(TestEnvironment.InputImagesDirectoryFullPath, Lossy.AlphaCompressedHorizontalFilter);

    private static string TestImageLossyVerticalFilterPath => Path.Combine(TestEnvironment.InputImagesDirectoryFullPath, Lossy.AlphaCompressedVerticalFilter);

    private static string TestImageLossySimpleFilterPath => Path.Combine(TestEnvironment.InputImagesDirectoryFullPath, Lossy.SimpleFilter02);

    private static string TestImageLossyComplexFilterPath => Path.Combine(TestEnvironment.InputImagesDirectoryFullPath, Lossy.BikeComplexFilter);

    [Theory]
    [InlineData(Lossless.GreenTransform1, 1000, 307, 32)]
    [InlineData(Lossless.BikeThreeTransforms, 250, 195, 24)]
    [InlineData(Lossless.NoTransform2, 128, 128, 24)]
    [InlineData(Lossy.Alpha1, 1000, 307, 32)]
    [InlineData(Lossy.Alpha2, 1000, 307, 32)]
    [InlineData(Lossy.BikeWithExif, 250, 195, 24)]
    public void Identify_DetectsCorrectDimensionsAndBitDepth(
        string imagePath,
        int expectedWidth,
        int expectedHeight,
        int expectedBitsPerPixel)
    {
        TestFile testFile = TestFile.Create(imagePath);
        using MemoryStream stream = new(testFile.Bytes, false);
        ImageInfo imageInfo = Image.Identify(stream);
        Assert.NotNull(imageInfo);
        Assert.Equal(expectedWidth, imageInfo.Width);
        Assert.Equal(expectedHeight, imageInfo.Height);
        Assert.Equal(expectedBitsPerPixel, imageInfo.PixelType.BitsPerPixel);
    }

    [Theory]
    [WithFile(Lossy.BikeWithExif, PixelTypes.Rgba32)]
    [WithFile(Lossy.NoFilter01, PixelTypes.Rgba32)]
    [WithFile(Lossy.NoFilter02, PixelTypes.Rgba32)]
    [WithFile(Lossy.NoFilter03, PixelTypes.Rgba32)]
    [WithFile(Lossy.NoFilter04, PixelTypes.Rgba32)]
    [WithFile(Lossy.NoFilter05, PixelTypes.Rgba32)]
    [WithFile(Lossy.SegmentationNoFilter01, PixelTypes.Rgba32)]
    [WithFile(Lossy.SegmentationNoFilter02, PixelTypes.Rgba32)]
    [WithFile(Lossy.SegmentationNoFilter03, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Lossy_WithoutFilter<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    [Theory]
    [WithFile(Lossy.SimpleFilter01, PixelTypes.Rgba32)]
    [WithFile(Lossy.SimpleFilter02, PixelTypes.Rgba32)]
    [WithFile(Lossy.SimpleFilter03, PixelTypes.Rgba32)]
    [WithFile(Lossy.SimpleFilter04, PixelTypes.Rgba32)]
    [WithFile(Lossy.SimpleFilter05, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Lossy_WithSimpleFilter<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    [Theory]
    [WithFile(Lossy.IccpComplexFilter, PixelTypes.Rgba32)]
    [WithFile(Lossy.VeryShort, PixelTypes.Rgba32)]
    [WithFile(Lossy.BikeComplexFilter, PixelTypes.Rgba32)]
    [WithFile(Lossy.ComplexFilter01, PixelTypes.Rgba32)]
    [WithFile(Lossy.ComplexFilter02, PixelTypes.Rgba32)]
    [WithFile(Lossy.ComplexFilter03, PixelTypes.Rgba32)]
    [WithFile(Lossy.ComplexFilter04, PixelTypes.Rgba32)]
    [WithFile(Lossy.ComplexFilter05, PixelTypes.Rgba32)]
    [WithFile(Lossy.ComplexFilter06, PixelTypes.Rgba32)]
    [WithFile(Lossy.ComplexFilter07, PixelTypes.Rgba32)]
    [WithFile(Lossy.ComplexFilter08, PixelTypes.Rgba32)]
    [WithFile(Lossy.ComplexFilter09, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Lossy_WithComplexFilter<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    [Theory]
    [WithFile(Lossy.Small01, PixelTypes.Rgba32)]
    [WithFile(Lossy.Small02, PixelTypes.Rgba32)]
    [WithFile(Lossy.Small03, PixelTypes.Rgba32)]
    [WithFile(Lossy.Small04, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Lossy_VerySmall<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    [Theory]
    [WithFile(Lossy.SegmentationNoFilter04, PixelTypes.Rgba32)]
    [WithFile(Lossy.SegmentationNoFilter05, PixelTypes.Rgba32)]
    [WithFile(Lossy.SegmentationNoFilter06, PixelTypes.Rgba32)]
    [WithFile(Lossy.SegmentationComplexFilter01, PixelTypes.Rgba32)]
    [WithFile(Lossy.SegmentationComplexFilter02, PixelTypes.Rgba32)]
    [WithFile(Lossy.SegmentationComplexFilter03, PixelTypes.Rgba32)]
    [WithFile(Lossy.SegmentationComplexFilter04, PixelTypes.Rgba32)]
    [WithFile(Lossy.SegmentationComplexFilter05, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Lossy_WithPartitions<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    [Theory]
    [WithFile(Lossy.Partitions01, PixelTypes.Rgba32)]
    [WithFile(Lossy.Partitions02, PixelTypes.Rgba32)]
    [WithFile(Lossy.Partitions03, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Lossy_WithSegmentation<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    [Theory]
    [WithFile(Lossy.Sharpness01, PixelTypes.Rgba32)]
    [WithFile(Lossy.Sharpness02, PixelTypes.Rgba32)]
    [WithFile(Lossy.Sharpness03, PixelTypes.Rgba32)]
    [WithFile(Lossy.Sharpness04, PixelTypes.Rgba32)]
    [WithFile(Lossy.Sharpness05, PixelTypes.Rgba32)]
    [WithFile(Lossy.Sharpness06, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Lossy_WithSharpnessLevel<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    [Theory]
    [WithFile(Lossy.AlphaNoCompression, PixelTypes.Rgba32)]
    [WithFile(Lossy.AlphaNoCompressionNoFilter, PixelTypes.Rgba32)]
    [WithFile(Lossy.AlphaCompressedNoFilter, PixelTypes.Rgba32)]
    [WithFile(Lossy.AlphaNoCompressionHorizontalFilter, PixelTypes.Rgba32)]
    [WithFile(Lossy.AlphaNoCompressionVerticalFilter, PixelTypes.Rgba32)]
    [WithFile(Lossy.AlphaNoCompressionGradientFilter, PixelTypes.Rgba32)]
    [WithFile(Lossy.AlphaCompressedHorizontalFilter, PixelTypes.Rgba32)]
    [WithFile(Lossy.AlphaCompressedVerticalFilter, PixelTypes.Rgba32)]
    [WithFile(Lossy.AlphaCompressedGradientFilter, PixelTypes.Rgba32)]
    [WithFile(Lossy.Alpha1, PixelTypes.Rgba32)]
    [WithFile(Lossy.Alpha2, PixelTypes.Rgba32)]
    [WithFile(Lossy.Alpha3, PixelTypes.Rgba32)]
    [WithFile(Lossy.AlphaThinkingSmiley, PixelTypes.Rgba32)]
    [WithFile(Lossy.AlphaSticker, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Lossy_WithAlpha<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    [Theory]
    [WithFile(Lossless.Alpha, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Lossless_WithAlpha<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    [Theory]
    [WithFile(Lossless.NoTransform1, PixelTypes.Rgba32)]
    [WithFile(Lossless.NoTransform2, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Lossless_WithoutTransforms<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    [Theory]
    [WithFile(Lossless.GreenTransform1, PixelTypes.Rgba32)]
    [WithFile(Lossless.GreenTransform2, PixelTypes.Rgba32)]
    [WithFile(Lossless.GreenTransform3, PixelTypes.Rgba32)]
    [WithFile(Lossless.GreenTransform4, PixelTypes.Rgba32)]

    // TODO: Reference decoder throws here MagickCorruptImageErrorException, webpinfo also indicates an error here, but decoding the image seems to work.
    // [WithFile(Lossless.GreenTransform5, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Lossless_WithSubtractGreenTransform<TPixel>(
        TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    [Theory]
    [WithFile(Lossless.ColorIndexTransform1, PixelTypes.Rgba32)]
    [WithFile(Lossless.ColorIndexTransform2, PixelTypes.Rgba32)]
    [WithFile(Lossless.ColorIndexTransform3, PixelTypes.Rgba32)]
    [WithFile(Lossless.ColorIndexTransform4, PixelTypes.Rgba32)]
    [WithFile(Lossless.ColorIndexTransform5, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Lossless_WithColorIndexTransform<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    [Theory]
    [WithFile(Lossless.PredictorTransform1, PixelTypes.Rgba32)]
    [WithFile(Lossless.PredictorTransform2, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Lossless_WithPredictorTransform<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    [Theory]
    [WithFile(Lossless.CrossColorTransform1, PixelTypes.Rgba32)]
    [WithFile(Lossless.CrossColorTransform2, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Lossless_WithCrossColorTransform<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    [Theory]
    [WithFile(Lossless.TwoTransforms1, PixelTypes.Rgba32)]
    [WithFile(Lossless.TwoTransforms2, PixelTypes.Rgba32)]
    [WithFile(Lossless.TwoTransforms3, PixelTypes.Rgba32)]
    [WithFile(Lossless.TwoTransforms4, PixelTypes.Rgba32)]
    [WithFile(Lossless.TwoTransforms5, PixelTypes.Rgba32)]
    [WithFile(Lossless.TwoTransforms6, PixelTypes.Rgba32)]
    [WithFile(Lossless.TwoTransforms7, PixelTypes.Rgba32)]
    [WithFile(Lossless.TwoTransforms8, PixelTypes.Rgba32)]
    [WithFile(Lossless.TwoTransforms9, PixelTypes.Rgba32)]
    [WithFile(Lossless.TwoTransforms10, PixelTypes.Rgba32)]
    [WithFile(Lossless.TwoTransforms11, PixelTypes.Rgba32)]
    [WithFile(Lossless.TwoTransforms12, PixelTypes.Rgba32)]
    [WithFile(Lossless.TwoTransforms13, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Lossless_WithTwoTransforms<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    [Theory]
    [WithFile(Lossless.ThreeTransforms1, PixelTypes.Rgba32)]
    [WithFile(Lossless.ThreeTransforms2, PixelTypes.Rgba32)]
    [WithFile(Lossless.ThreeTransforms3, PixelTypes.Rgba32)]
    [WithFile(Lossless.ThreeTransforms4, PixelTypes.Rgba32)]
    [WithFile(Lossless.ThreeTransforms5, PixelTypes.Rgba32)]
    [WithFile(Lossless.ThreeTransforms6, PixelTypes.Rgba32)]
    [WithFile(Lossless.ThreeTransforms7, PixelTypes.Rgba32)]
    [WithFile(Lossless.BikeThreeTransforms, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Lossless_WithThreeTransforms<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    [Theory]
    [WithFile(Lossless.Animated, PixelTypes.Rgba32)]
    public void Decode_AnimatedLossless_VerifyAllFrames<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        WebpMetadata webpMetaData = image.Metadata.GetWebpMetadata();
        WebpFrameMetadata frameMetaData = image.Frames.RootFrame.Metadata.GetWebpMetadata();

        image.DebugSaveMultiFrame(provider);
        image.CompareToReferenceOutputMultiFrame(provider, ImageComparer.Exact);

        Assert.Equal(0, webpMetaData.RepeatCount);
        Assert.Equal(150U, frameMetaData.FrameDelay);
        Assert.Equal(12, image.Frames.Count);
    }

    [Theory]
    [InlineData(Lossless.Animated)]
    public void Info_AnimatedLossless_VerifyAllFrames(string imagePath)
    {
        TestFile testFile = TestFile.Create(imagePath);
        using MemoryStream stream = new(testFile.Bytes, false);
        ImageInfo image = WebpDecoder.Instance.Identify(DecoderOptions.Default, stream);
        WebpMetadata webpMetaData = image.Metadata.GetWebpMetadata();
        WebpFrameMetadata frameMetaData = image.FrameMetadataCollection[0].GetWebpMetadata();

        Assert.Equal(0, webpMetaData.RepeatCount);
        Assert.Equal(150U, frameMetaData.FrameDelay);
        Assert.Equal(12, image.FrameCount);
    }

    [Theory]
    [WithFile(Lossy.Animated, PixelTypes.Rgba32)]
    public void Decode_AnimatedLossy_VerifyAllFrames<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        WebpMetadata webpMetaData = image.Metadata.GetWebpMetadata();
        WebpFrameMetadata frameMetaData = image.Frames.RootFrame.Metadata.GetWebpMetadata();

        image.DebugSaveMultiFrame(provider);
        image.CompareToReferenceOutputMultiFrame(provider, ImageComparer.Tolerant(0.04f));

        Assert.Equal(0, webpMetaData.RepeatCount);
        Assert.Equal(150U, frameMetaData.FrameDelay);
        Assert.Equal(12, image.Frames.Count);
    }

    [Theory]
    [InlineData(Lossy.Animated)]
    public void Info_AnimatedLossy_VerifyAllFrames(string imagePath)
    {
        TestFile testFile = TestFile.Create(imagePath);
        using MemoryStream stream = new(testFile.Bytes, false);
        ImageInfo image = WebpDecoder.Instance.Identify(DecoderOptions.Default, stream);
        WebpMetadata webpMetaData = image.Metadata.GetWebpMetadata();
        WebpFrameMetadata frameMetaData = image.FrameMetadataCollection[0].GetWebpMetadata();

        Assert.Equal(0, webpMetaData.RepeatCount);
        Assert.Equal(150U, frameMetaData.FrameDelay);
        Assert.Equal(12, image.FrameCount);
    }

    [Theory]
    [WithFile(Lossless.Animated, PixelTypes.Rgba32)]
    public void Decode_AnimatedLossless_WithFrameDecodingModeFirst_OnlyDecodesOneFrame<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        DecoderOptions options = new() { MaxFrames = 1 };
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance, options);
        Assert.Equal(1, image.Frames.Count);
    }

    [Theory]
    [WithFile(Lossy.AnimatedIssue2528, PixelTypes.Rgba32)]
    public void Decode_AnimatedLossy_IgnoreBackgroundColor_Works<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        WebpDecoderOptions options = new()
        {
            BackgroundColorHandling = BackgroundColorHandling.Ignore,
            GeneralOptions = new DecoderOptions
            {
                MaxFrames = 1
            }
        };
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance, options);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    [Theory]
    [WithFile(Lossy.AnimatedLandscape, PixelTypes.Rgba32)]
    public void Decode_AnimatedLossy_AlphaBlending_Works<TPixel>(TestImageProvider<TPixel> provider)
    where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSaveMultiFrame(provider);
        image.CompareToOriginalMultiFrame(provider, ImageComparer.Exact);
    }

    [Theory]
    [WithFile(Lossless.LossLessCorruptImage1, PixelTypes.Rgba32)]
    [WithFile(Lossless.LossLessCorruptImage2, PixelTypes.Rgba32)]
    [WithFile(Lossless.LossLessCorruptImage4, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Lossless_WithIssues<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // These stored files end before their declared VP8L payload ends. Local libwebp reports NOT_ENOUGH_DATA.
        // Recovery belongs to IgnoreImageData; ignoring ancillary errors must not permit missing image bytes.
        DecoderOptions strict = new() { SegmentIntegrityHandling = SegmentIntegrityHandling.Strict };
        DecoderOptions ancillary = new() { SegmentIntegrityHandling = SegmentIntegrityHandling.IgnoreAncillary };
        Assert.Throws<InvalidImageContentException>(() => provider.GetImage(WebpDecoder.Instance, strict));
        Assert.Throws<InvalidImageContentException>(() => provider.GetImage(WebpDecoder.Instance, ancillary));

        DecoderOptions options = new() { SegmentIntegrityHandling = SegmentIntegrityHandling.IgnoreImageData };
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance, options);
        image.DebugSave(provider);
    }

    [Theory]
    [WithFile(Lossless.BikeThreeTransforms, PixelTypes.Rgba32)]
    public void WebpDecoder_Decode_Resize<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        DecoderOptions options = new()
        {
            TargetSize = new Size { Width = 150, Height = 150 }
        };

        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance, options);

        FormattableString details = $"{options.TargetSize.Value.Width}_{options.TargetSize.Value.Height}";

        image.DebugSave(provider, testOutputDetails: details, appendPixelTypeToFileName: false);

        // Floating point differences in FMA used in the ResizeKernel result in minor pixel differences.
        // Output have been manually verified.
        // For more details see discussion: https://github.com/SixLabors/ImageSharp/pull/1513#issuecomment-763643594
        image.CompareToReferenceOutput(
            ImageComparer.TolerantPercentage(Fma.IsSupported ? 0.0007F : 0.0156F),
            provider,
            testOutputDetails: details,
            appendPixelTypeToFileName: false);
    }

    // https://github.com/SixLabors/ImageSharp/issues/1594
    [Theory]
    [WithFile(Lossy.Issue1594, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Issue1594<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    // https://github.com/SixLabors/ImageSharp/issues/2243
    [Theory]
    [WithFile(Lossy.Issue2243, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Issue2243<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    // https://github.com/SixLabors/ImageSharp/issues/2257
    [Theory]
    [WithFile(Lossy.Issue2257, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Issue2257<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    // https://github.com/SixLabors/ImageSharp/issues/2670
    [Theory]
    [WithFile(Lossy.Issue2670, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Issue2670<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    // https://github.com/SixLabors/ImageSharp/issues/2866
    [Theory]
    [WithFile(Lossy.Issue2866, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Issue2866<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Web
        using Image<TPixel> image = provider.GetImage(
            WebpDecoder.Instance,
            new WebpDecoderOptions { BackgroundColorHandling = BackgroundColorHandling.Ignore });

        // We can't use the reference decoder here.
        // It creates frames of different size without blending the frames.
        image.DebugSave(provider, extension: "webp", encoder: new WebpEncoder());
    }

    [Theory]
    [WithFile(Lossless.LossLessCorruptImage3, PixelTypes.Rgba32)]
    public void WebpDecoder_ThrowImageFormatException_OnInvalidImages<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Ignore the missing tail so this assertion still tests the invalid compressed color transform.
        Assert.Throws<ImageFormatException>(
            () =>
            {
                using (provider.GetImage(WebpDecoder.Instance, new DecoderOptions { SegmentIntegrityHandling = SegmentIntegrityHandling.IgnoreImageData }))
                {
                }
            });
    }

    /// <summary>
    /// Decodes VP8 key frames with segment headers that encoders seldom write, and compares the result with the reference decoder (libwebp).
    /// See RFC 6386, section 9.3 "Segment-Based Adjustments": https://datatracker.ietf.org/doc/html/rfc6386#section-9.3.
    /// </summary>
    /// <param name="provider">The image provider.</param>
    /// <typeparam name="TPixel">The pixel type.</typeparam>
    [Theory]
    [WithFile(Lossy.SegmentMapWithoutData, PixelTypes.Rgba32)]
    [WithFile(Lossy.SegmentNoUpdate, PixelTypes.Rgba32)]
    [WithFile(Lossy.SegmentRelativeDelta, PixelTypes.Rgba32)]
    public void WebpDecoder_Decode_Vp8SegmentHeader_MatchesReference<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.CompareToOriginal(provider, ImageComparer.Exact, ReferenceDecoder);
    }

    private static void RunDecodeLossyWithHorizontalFilter()
    {
        TestImageProvider<Rgba32> provider = TestImageProvider<Rgba32>.File(TestImageLossyHorizontalFilterPath);
        using Image<Rgba32> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    private static void RunDecodeLossyWithVerticalFilter()
    {
        TestImageProvider<Rgba32> provider = TestImageProvider<Rgba32>.File(TestImageLossyVerticalFilterPath);
        using Image<Rgba32> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    private static void RunDecodeLossyWithSimpleFilterTest()
    {
        TestImageProvider<Rgba32> provider = TestImageProvider<Rgba32>.File(TestImageLossySimpleFilterPath);
        using Image<Rgba32> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    private static void RunDecodeLossyWithComplexFilterTest()
    {
        TestImageProvider<Rgba32> provider = TestImageProvider<Rgba32>.File(TestImageLossyComplexFilterPath);
        using Image<Rgba32> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    [Fact]
    public void DecodeLossyWithHorizontalFilter_WithoutHardwareIntrinsics_Works() => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunDecodeLossyWithHorizontalFilter, HwIntrinsics.DisableHWIntrinsic);

    [Fact]
    public void DecodeLossyWithVerticalFilter_WithoutHardwareIntrinsics_Works() => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunDecodeLossyWithVerticalFilter, HwIntrinsics.DisableHWIntrinsic);

    [Fact]
    public void DecodeLossyWithSimpleFilterTest_WithoutHardwareIntrinsics_Works() => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunDecodeLossyWithSimpleFilterTest, HwIntrinsics.DisableHWIntrinsic);

    [Fact]
    public void DecodeLossyWithComplexFilterTest_WithoutHardwareIntrinsics_Works() => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunDecodeLossyWithComplexFilterTest, HwIntrinsics.DisableHWIntrinsic);

    [Theory]
    [InlineData(Lossy.BikeWithExif)]
    public void Decode_VerifyRatio(string imagePath)
    {
        TestFile testFile = TestFile.Create(imagePath);
        using MemoryStream stream = new(testFile.Bytes, false);
        using Image image = WebpDecoder.Instance.Decode(DecoderOptions.Default, stream);
        ImageMetadata meta = image.Metadata;

        Assert.Equal(37.8, meta.HorizontalResolution);
        Assert.Equal(37.8, meta.VerticalResolution);
        Assert.Equal(PixelResolutionUnit.PixelsPerCentimeter, meta.ResolutionUnits);
    }

    [Theory]
    [InlineData(Lossy.BikeWithExif)]
    public void Identify_VerifyRatio(string imagePath)
    {
        TestFile testFile = TestFile.Create(imagePath);
        using MemoryStream stream = new(testFile.Bytes, false);
        ImageInfo image = WebpDecoder.Instance.Identify(DecoderOptions.Default, stream);
        ImageMetadata meta = image.Metadata;

        Assert.Equal(37.8, meta.HorizontalResolution);
        Assert.Equal(37.8, meta.VerticalResolution);
        Assert.Equal(PixelResolutionUnit.PixelsPerCentimeter, meta.ResolutionUnits);
    }

    [Theory]
    [WithFile(Lossy.Issue2925, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Issue2925<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);
        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    [Theory]
    [WithFile(Lossy.Issue2906, PixelTypes.Rgba32)]
    public void WebpDecoder_CanDecode_Issue2906<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance);

        ExifProfile exifProfile = image.Metadata.ExifProfile;
        IExifValue<EncodedString> comment = exifProfile.GetValue(ExifTag.UserComment);

        Assert.NotNull(comment);
        Assert.Equal(EncodedString.CharacterCode.Unicode, comment.Value.Code);
        Assert.StartsWith("1girl, pariya, ", comment.Value.Text);

        image.DebugSave(provider);
        image.CompareToOriginal(provider, ReferenceDecoder);
    }

    [Theory]
    [WithFile(Icc.Perceptual, PixelTypes.Rgba32)]
    [WithFile(Icc.PerceptualcLUTOnly, PixelTypes.Rgba32)]
    public void Decode_WhenColorProfileHandlingIsConvert_ApplyIccProfile<TPixel>(TestImageProvider<TPixel> provider)
    where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage(WebpDecoder.Instance, new DecoderOptions { ColorProfileHandling = ColorProfileHandling.Convert });

        image.DebugSave(provider);
        image.CompareToReferenceOutput(provider);
        Assert.Null(image.Metadata.IccProfile);
    }

    /// <summary>
    /// Checks that ignored container fields and data do not change pixels or metadata.
    /// </summary>
    [Theory]
    [InlineData(ContainerDirectory + "odd-metadata.webp", ContainerDirectory + "reserved-fields.webp")]
    [InlineData(Lossy.Small02, ContainerDirectory + "lossy-trailing.webp")]
    [InlineData(Lossless.NoTransform1, ContainerDirectory + "lossless-trailing.webp")]
    [InlineData(Lossy.AlphaCompressedHorizontalFilter, ContainerDirectory + "alpha-trailing.webp")]
    [InlineData(ContainerDirectory + "odd-metadata.webp", ContainerDirectory + "metadata-trailing.webp")]
    [InlineData(ContainerDirectory + "odd-metadata.webp", ContainerDirectory + "unknown-signed.webp")]
    [InlineData(ContainerDirectory + "odd-metadata.webp", ContainerDirectory + "unknown-unsigned.webp")]
    [InlineData(ContainerDirectory + "odd-metadata.webp", ContainerDirectory + "unknown-maximum.webp")]
    [InlineData(ContainerDirectory + "animation.webp", ContainerDirectory + "animation-trailing.webp")]
    [InlineData(ContainerDirectory + "animation.webp", ContainerDirectory + "animation-unknown.webp")]
    public void Decode_ContainerVariations_PreservePixelsAndMetadata(string originalFile, string modifiedFile)
    {
        // Local libwebp confirms identical still pixels and two frames for each animation variant.
        // The stored files alter reserved fields, append bytes outside RIFF, or add an unknown chunk.
        byte[] original = TestFile.Create(originalFile).Bytes;
        byte[] modified = TestFile.Create(modifiedFile).Bytes;
        DecoderOptions options = new() { MaxFrames = 2 };
        using Image<Rgba32> expected = Image.Load<Rgba32>(options, original);
        using Image<Rgba32> actual = Image.Load<Rgba32>(options, modified);

        ImageComparer.Exact.VerifySimilarity(expected, actual);
        Assert.Equal(expected.Frames.Count, actual.Frames.Count);
        Assert.Equal(expected.Metadata.ExifProfile?.ToByteArray(), actual.Metadata.ExifProfile?.ToByteArray());
        Assert.Equal(expected.Metadata.XmpProfile?.ToByteArray(), actual.Metadata.XmpProfile?.ToByteArray());
        Assert.Equal(expected.Metadata.IccProfile?.ToByteArray(), actual.Metadata.IccProfile?.ToByteArray());

        ImageInfo expectedInfo = Image.Identify(options, original);
        ImageInfo actualInfo = Image.Identify(options, modified);
        Assert.Equal(expectedInfo.Size, actualInfo.Size);
        Assert.Equal(expectedInfo.FrameMetadataCollection.Count, actualInfo.FrameMetadataCollection.Count);
    }

    /// <summary>
    /// Rejects headers and image payloads whose declared extent exceeds RIFF.
    /// </summary>
    [Theory]
    [InlineData(ContainerDirectory + "vp8-crosses-riff.webp")]
    [InlineData(ContainerDirectory + "vp8l-crosses-riff.webp")]
    [InlineData(ContainerDirectory + "vp8x-crosses-riff.webp")]
    [InlineData(ContainerDirectory + "alpha-crosses-riff.webp")]
    [InlineData(ContainerDirectory + "anim-crosses-riff.webp")]
    [InlineData(ContainerDirectory + "frame-crosses-riff.webp")]
    [InlineData(ContainerDirectory + "vp8l-short-header.webp")]
    [InlineData(ContainerDirectory + "vp8x-short-header.webp")]
    public void Decode_ChunkOutsideRiff_RejectsInvalidFraming(string fileName)
    {
        byte[] data = TestFile.Create(fileName).Bytes;

        // These files retain bytes after RIFF. Those bytes must not complete a header or image payload.
        // Framing errors cannot be recovered by ignoring image or ancillary segment contents.
        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new() { SegmentIntegrityHandling = integrity };
            Assert.Throws<InvalidImageContentException>(() => Image.Load(options, data));
            Assert.Throws<InvalidImageContentException>(() => Image.Identify(options, data));
        }
    }

    /// <summary>
    /// Rejects an image payload that borrows bytes from the next animation frame.
    /// </summary>
    [Fact]
    public void Decode_FrameImageOutsideAnmf_RejectsInvalidFraming()
    {
        // The VP8L payload extends into the next ANMF chunk. Local libwebp rejects this file.
        byte[] data = TestFile.Create(ContainerDirectory + "frame-crosses-anmf.webp").Bytes;
        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new() { SegmentIntegrityHandling = integrity };
            Assert.Throws<InvalidImageContentException>(() => Image.Load(options, data));
        }
    }

    /// <summary>
    /// libwebp rejects VP8L code lengths that name more symbols than the alphabet has, that repeat a length past the alphabet, or that do
    /// not give a complete prefix code. See the WebP Lossless Bitstream Specification, section 3.7.2.1.2:
    /// https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </summary>
    /// <param name="imagePath">The crafted file.</param>
    [Theory]
    [InlineData(Lossless.CodeLengthsMaxSymbol)]
    [InlineData(Lossless.CodeLengthsRepeatOverflow)]
    [InlineData(Lossless.CodeLengthsIncomplete)]
    public void WebpDecoder_Decode_InvalidLosslessCodeLengths_Throws(string imagePath)
    {
        byte[] data = TestFile.Create(imagePath).Bytes;
        Assert.Throws<ImageFormatException>(() => Image.Load<Rgba32>(data));
    }

    /// <summary>
    /// The entropy image names group 4095, so the stream has the codes of 4096 groups, but the image uses one of them. As libwebp does, the
    /// decoder keeps the tables of the used group only. The tables of all groups need 4096 * 2954 entries of 8 bytes.
    /// See the WebP Lossless Bitstream Specification, section 6.2.2: https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </summary>
    [Fact]
    public void WebpDecoder_Decode_LosslessSparseHuffmanGroups_KeepsOnlyUsedGroups()
    {
        byte[] data = TestFile.Create(Lossless.SparseHuffmanGroups).Bytes;
        using Image<Rgba32> expected = ReferenceDecoder.Decode<Rgba32>(DecoderOptions.Default, new MemoryStream(data));

        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        using Image<Rgba32> actual = Image.Load<Rgba32>(data);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        ImageComparer.Exact.VerifySimilarity(expected, actual);
        Assert.True(allocated < 4096L * 2954 * 8);
    }

    /// <summary>
    /// Sets the pre-processing value 2 or a reserved bit in the ALPH header byte. libwebp rejects the header.
    /// See the WebP Container Specification, section "Alpha": https://developers.google.com/speed/webp/docs/riff_container#alpha.
    /// </summary>
    /// <param name="imagePath">The lossy image with an ALPH chunk.</param>
    /// <param name="headerBits">The bits to set in the ALPH header byte.</param>
    [Theory]
    [InlineData(Lossy.AlphaNoCompression, 0x20)]
    [InlineData(Lossy.AlphaNoCompression, 0x40)]
    [InlineData(Lossy.AlphaCompressedNoFilter, 0x20)]
    [InlineData(Lossy.AlphaCompressedNoFilter, 0x80)]
    public void WebpDecoder_Decode_AlphaHeaderWithUndefinedValue_Throws(string imagePath, int headerBits)
    {
        byte[] data = (byte[])TestFile.Create(imagePath).Bytes.Clone();

        // RIFF chunks start after the 12-byte file header. Each chunk has a 4-byte type, a 4-byte size, and a payload with padding to an even
        // length. The first payload byte of ALPH is the alpha header.
        int offset = 12;
        while (!data.AsSpan(offset, 4).SequenceEqual("ALPH"u8))
        {
            int size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 4));
            offset += 8 + size + (size & 1);
        }

        data[offset + 8] |= (byte)headerBits;

        Assert.Throws<ImageFormatException>(() => Image.Load<Rgba32>(data));
    }

    /// <summary>
    /// A VP8X file with the alpha flag and no ALPH chunk decodes as the opaque VP8 image. libwebp decodes alpha only from ALPH data.
    /// </summary>
    [Fact]
    public void Decode_AlphaFlagWithoutAlphaChunk_DecodesOpaqueImage()
    {
        byte[] data = TestFile.Create(Lossy.AlphaNoCompression).Bytes;
        int alpha = FindChunks(data, "ALPH")[0];
        int vp8 = FindChunks(data, "VP8 ")[0];

        // The test removes the ALPH chunk and sets the RIFF size. The VP8X chunk keeps its alpha flag.
        byte[] withoutAlpha = [.. data.AsSpan(0, alpha), .. data.AsSpan(vp8)];
        BinaryPrimitives.WriteUInt32LittleEndian(withoutAlpha.AsSpan(4), (uint)(withoutAlpha.Length - 8));

        // The simple file format holds only the VP8 chunk. It is the opaque image of the same bitstream.
        byte[] simple = [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBP"u8, .. data.AsSpan(vp8)];
        BinaryPrimitives.WriteUInt32LittleEndian(simple.AsSpan(4), (uint)(simple.Length - 8));

        using Image<Rgba32> expected = Image.Load<Rgba32>(simple);
        using Image<Rgba32> actual = Image.Load<Rgba32>(withoutAlpha);
        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    /// <summary>
    /// A VP8X file with an ALPH chunk and no alpha flag decodes with the alpha of the ALPH chunk. libwebp decodes alpha from ALPH data, and the alpha
    /// flag does not change the pixels.
    /// </summary>
    [Fact]
    public void Decode_AlphaChunkWithoutAlphaFlag_DecodesAlpha()
    {
        byte[] data = TestFile.Create(Lossy.AlphaNoCompression).Bytes;

        // The VP8X payload starts after the 12-byte RIFF header and the 8-byte chunk header. Bit 4 of its first byte is the alpha flag.
        // See the WebP Container Specification, section "Extended File Format" (https://developers.google.com/speed/webp/docs/riff_container).
        byte[] withoutFlag = [.. data];
        withoutFlag[20] &= 0xEF;

        using Image<Rgba32> expected = Image.Load<Rgba32>(data);
        using Image<Rgba32> actual = Image.Load<Rgba32>(withoutFlag);
        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    /// <summary>
    /// A VP8X file with its ALPH chunk after the VP8 chunk decodes as the opaque VP8 image. libwebp reads the chunks before the first image chunk only, so
    /// it does not use an ALPH chunk after the image chunk. See the WebP Container Specification, section "Extended File Format"
    /// (https://developers.google.com/speed/webp/docs/riff_container).
    /// </summary>
    [Fact]
    public void Decode_AlphaChunkAfterImageChunk_IsNotUsed()
    {
        byte[] data = TestFile.Create(Lossy.AlphaNoCompression).Bytes;
        int alpha = FindChunks(data, "ALPH")[0];
        int vp8 = FindChunks(data, "VP8 ")[0];
        int vp8Size = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(vp8 + 4));
        int vp8End = vp8 + 8 + vp8Size + (vp8Size & 1);

        // The ALPH chunk is the chunk before the VP8 chunk. The test moves it after the VP8 chunk. The RIFF size does not change.
        int alphaSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(alpha + 4));
        Assert.Equal(vp8, alpha + 8 + alphaSize + (alphaSize & 1));
        byte[] alphaAfterImage = [.. data.AsSpan(0, alpha), .. data.AsSpan(vp8, vp8End - vp8), .. data.AsSpan(alpha, vp8 - alpha), .. data.AsSpan(vp8End)];

        // The simple file format holds only the VP8 chunk. It is the opaque image of the same bitstream.
        byte[] simple = [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBP"u8, .. data.AsSpan(vp8, vp8End - vp8)];
        BinaryPrimitives.WriteUInt32LittleEndian(simple.AsSpan(4), (uint)(simple.Length - 8));

        using Image<Rgba32> expected = Image.Load<Rgba32>(simple);
        using Image<Rgba32> actual = Image.Load<Rgba32>(alphaAfterImage);
        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    /// <summary>
    /// An animation has two frames that cover the canvas and do not blend. Both frames hold the VP8 chunk of <see cref="Lossy.AlphaNoCompression"/>.
    /// The first frame also has its ALPH chunk, and the second frame has none. Each frame uses only its own ALPH chunk, so the second frame is the
    /// opaque VP8 image. See the WebP Container Specification, section "Animation" (https://developers.google.com/speed/webp/docs/riff_container#animation).
    /// </summary>
    [Fact]
    public void Decode_AnimationFrameWithoutAlphaChunk_DoesNotUseAlphaOfPreviousFrame()
    {
        byte[] data = TestFile.Create(Lossy.AlphaNoCompression).Bytes;
        int vp8 = FindChunks(data, "VP8 ")[0];

        // The simple file format holds only the VP8 chunk. It is the opaque image of the same bitstream.
        byte[] simple = [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBP"u8, .. data.AsSpan(vp8)];
        BinaryPrimitives.WriteUInt32LittleEndian(simple.AsSpan(4), (uint)(simple.Length - 8));

        using Image<Rgba32> withAlpha = Image.Load<Rgba32>(data);
        using Image<Rgba32> opaque = Image.Load<Rgba32>(simple);
        using Image<Rgba32> actual = Image.Load<Rgba32>(TestFile.Create(Lossy.AnimationFrameWithoutAlpha).Bytes);
        Assert.Equal(2, actual.Frames.Count);

        using Image<Rgba32> firstFrame = actual.Frames.CloneFrame(0);
        using Image<Rgba32> secondFrame = actual.Frames.CloneFrame(1);
        ImageComparer.Exact.VerifySimilarity(withAlpha, firstFrame);
        ImageComparer.Exact.VerifySimilarity(opaque, secondFrame);
    }

    /// <summary>
    /// A VP8L stream whose entropy image names more Huffman groups than the data can hold is not valid. Each group needs at least 20 bits,
    /// and libwebp rejects the stream before it allocates the tables. The first file names group 65535 with one entropy pixel. The second
    /// file uses each of 256 groups and ends before their codes, whose tables need 256 * 2954 entries of 8 bytes.
    /// See the WebP Lossless Bitstream Specification, section 6.2.2: https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </summary>
    /// <param name="imagePath">The crafted file.</param>
    [Theory]
    [InlineData(Lossless.HuffmanGroups65536)]
    [InlineData(Lossless.HuffmanGroups256Truncated)]
    public void Decode_LosslessHuffmanGroupsLargerThanData_Throws(string imagePath)
    {
        byte[] data = TestFile.Create(imagePath).Bytes;

        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<ImageFormatException>(() => Image.Load<Rgba32>(data));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        Assert.True(allocated < 256L * 2954 * 8);
    }

    /// <summary>
    /// libwebp rejects a VP8X still image whose canvas size is not the size of its image chunk. It also rejects a VP8X canvas area of 2^32 or more. The
    /// decoder throws in each mode.
    /// </summary>
    /// <param name="fileName">The file to change.</param>
    /// <param name="canvasWidthMinusOne">The canvas width minus one to write to the VP8X chunk.</param>
    /// <param name="canvasHeightMinusOne">The canvas height minus one to write to the VP8X chunk.</param>
    [Theory]
    [InlineData(ContainerDirectory + "odd-metadata.webp", 2, 1)]
    [InlineData(ContainerDirectory + "animation.webp", 0xFFFFFF, 0xFFFFFF)]
    public void Decode_InvalidVp8XCanvas_Throws(string fileName, int canvasWidthMinusOne, int canvasHeightMinusOne)
    {
        byte[] data = [.. TestFile.Create(fileName).Bytes];

        // The VP8X chunk follows the 12-byte RIFF header. Its payload has 4 bytes of flags, then the 24-bit canvas width minus one and the 24-bit canvas height
        // minus one. See the WebP Container Specification, section "Extended File Format" (https://developers.google.com/speed/webp/docs/riff_container).
        Assert.Equal("VP8X", System.Text.Encoding.ASCII.GetString(data, 12, 4));
        for (int i = 0; i < 3; i++)
        {
            data[24 + i] = (byte)(canvasWidthMinusOne >> (8 * i));
            data[27 + i] = (byte)(canvasHeightMinusOne >> (8 * i));
        }

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new() { SegmentIntegrityHandling = integrity };
            Assert.Throws<InvalidImageContentException>(() => Image.Load<Rgba32>(options, data));
            Assert.Throws<InvalidImageContentException>(() => Image.Identify(options, data));
        }
    }

    /// <summary>
    /// A VP8 partition that starts with 0xFF is not valid. RFC 6386, section 7.2, keeps the value less than the range, and libwebp rejects the
    /// partition. The decoder throws in each mode.
    /// </summary>
    [Fact]
    public void Decode_Vp8PartitionStartsWithValueLargerThanRange_Throws()
    {
        byte[] data = [.. TestFile.Create(Lossy.BikeSmall).Bytes];

        // The first partition follows the 8-byte chunk header and the 10-byte VP8 frame header. See RFC 6386, section 9.1.
        int vp8 = FindChunks(data, "VP8 ")[0];
        data[vp8 + 8 + 10] = 0xFF;

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new() { SegmentIntegrityHandling = integrity };
            Assert.Throws<ImageFormatException>(() => Image.Load<Rgba32>(options, data));
        }
    }

    /// <summary>
    /// Gets the offsets of the top-level RIFF chunks with the given FourCC.
    /// </summary>
    /// <param name="data">The WebP file.</param>
    /// <param name="fourCc">The chunk FourCC.</param>
    /// <returns>The offsets of the chunk headers.</returns>
    private static List<int> FindChunks(byte[] data, string fourCc)
    {
        List<int> offsets = [];

        // The first chunk follows the 12-byte RIFF header. Each chunk has an 8-byte header and an even padded size.
        int offset = 12;
        while (offset + 8 <= data.Length)
        {
            int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 4));
            if (System.Text.Encoding.ASCII.GetString(data, offset, 4) == fourCc)
            {
                offsets.Add(offset);
            }

            offset += 8 + size + (size & 1);
        }

        return offsets;
    }
}
