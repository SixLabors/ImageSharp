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
    /// <param name="updateMap">The update_mb_segmentation_map flag. The segment map probabilities follow this flag, also without new segment data.</param>
    /// <param name="updateData">The update_segment_feature_data flag. Without new data, the segment values are absolute values of 0.</param>
    /// <param name="absoluteDelta">The segment_feature_mode flag. If it is <see langword="false"/>, each segment value is a delta to the frame value.</param>
    /// <param name="quantizer">The quantizer value of segment 0. A delta can be negative.</param>
    [Theory]
    [InlineData(true, false, true, 0)]
    [InlineData(false, false, true, 0)]
    [InlineData(false, true, false, -100)]
    public void WebpDecoder_Decode_Vp8SegmentHeader_MatchesReference(bool updateMap, bool updateData, bool absoluteDelta, int quantizer)
    {
        byte[] data = CreateVp8KeyFrame(updateMap, updateData, absoluteDelta, quantizer);

        using Image<Rgba32> expected = ReferenceDecoder.Decode<Rgba32>(DecoderOptions.Default, new MemoryStream(data));
        using Image<Rgba32> actual = Image.Load<Rgba32>(data);

        ImageComparer.Exact.VerifySimilarity(expected, actual);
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
    /// not give a complete prefix code. See the WebP Lossless Bitstream Specification, section 3.7.2.1.2 "Normal Code Length Code":
    /// https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// Each stream is valid in all other parts, so only the code length check can reject it.
    /// </summary>
    /// <param name="defect">The defect of the code lengths of the green code.</param>
    [Theory]
    [InlineData("MaxSymbol")]
    [InlineData("RepeatOverflow")]
    [InlineData("IncompleteCode")]
    public void WebpDecoder_Decode_InvalidLosslessCodeLengths_Throws(string defect)
    {
        byte[] data = CreateVp8LFile(1, 1, writeBits =>
        {
            // No transform, no color cache and no meta prefix codes.
            writeBits(0, 1);
            writeBits(0, 1);
            writeBits(0, 1);

            // The green code is a normal code. The code length code has 4 or 5 lengths of 3 bits, in the order 17, 18, 0, 1, 2.
            writeBits(0, 1);
            switch (defect)
            {
                case "MaxSymbol":
                    // Code length symbols 0 and 1 have length 1. Then max_symbol: length_nbits = 2 + (2 * 4) = 10, and max_symbol = 2 + 1000.
                    // The green alphabet has 280 symbols.
                    writeBits(0, 4);
                    writeBits(0, 3);
                    writeBits(0, 3);
                    writeBits(1, 3);
                    writeBits(1, 3);
                    writeBits(1, 1);
                    writeBits(4, 3);
                    writeBits(1000, 10);

                    // Green symbols 0 and 1 have length 1 (code length symbol 1, code 1). The other 278 symbols have length 0 (code 0).
                    writeBits(1, 1);
                    writeBits(1, 1);
                    for (int i = 0; i < 278; i++)
                    {
                        writeBits(0, 1);
                    }

                    break;

                case "RepeatOverflow":
                    // Code length symbols 1 (code 0) and 18 (code 1) have length 1. Symbol 18 repeats a length of 0 for 11 + (7-bit value) symbols.
                    writeBits(0, 4);
                    writeBits(0, 3);
                    writeBits(1, 3);
                    writeBits(0, 3);
                    writeBits(1, 3);
                    writeBits(0, 1);

                    // Green symbols 0 and 1 have length 1. Then 138 + 138 zeros end at symbol 278, and 11 more zeros run past the 280 symbols.
                    writeBits(0, 1);
                    writeBits(0, 1);
                    writeBits(1, 1);
                    writeBits(127, 7);
                    writeBits(1, 1);
                    writeBits(127, 7);
                    writeBits(1, 1);
                    writeBits(0, 7);
                    break;

                default:
                    // Code length symbols 0 (code 0) and 2 (code 1) have length 1.
                    writeBits(1, 4);
                    writeBits(0, 3);
                    writeBits(0, 3);
                    writeBits(1, 3);
                    writeBits(0, 3);
                    writeBits(1, 3);
                    writeBits(0, 1);

                    // Green symbols 0, 1 and 2 have length 2. Three codes of 2 bits use 3 of the 4 leaves, so the code is not complete.
                    writeBits(1, 1);
                    writeBits(1, 1);
                    writeBits(1, 1);
                    for (int i = 0; i < 277; i++)
                    {
                        writeBits(0, 1);
                    }

                    break;
            }

            // The red, blue, alpha and distance codes are simple codes with the one symbol 0.
            for (int i = 0; i < 4; i++)
            {
                writeBits(1, 1);
                writeBits(0, 1);
                writeBits(0, 1);
                writeBits(0, 1);
            }

            // The pixel: green symbol 0. A 1-bit code and a 2-bit code of symbol 0 both have only zero bits.
            writeBits(0, 2);
        });

        Assert.Throws<ImageFormatException>(() => Image.Load<Rgba32>(data));
    }

    /// <summary>
    /// The entropy image of a VP8L stream names group 4095, so the stream has the codes of 4096 groups, but the image uses only one of them.
    /// As libwebp does, the decoder keeps the tables of the used group only. See the WebP Lossless Bitstream Specification, section 6.2.2
    /// "Decoding of Meta Prefix Codes": https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </summary>
    [Fact]
    public void WebpDecoder_Decode_LosslessSparseHuffmanGroups_KeepsOnlyUsedGroups()
    {
        const int usedGroup = 4095;
        byte[] data = CreateVp8LFile(4, 4, writeBits =>
        {
            // No transform and no color cache. The entropy image has a precision of 2 bits, so the 4x4 image has one entropy pixel. The entropy
            // image has no color cache.
            writeBits(0, 1);
            writeBits(0, 1);
            writeBits(1, 1);
            writeBits(0, 3);
            writeBits(0, 1);

            // Five simple codes with one 8-bit symbol each: green 0xFF, red 0x0F, blue 0, alpha 0 and distance 0. The entropy pixel has red 0x0F
            // and green 0xFF, so it names group 0x0FFF.
            foreach (uint symbol in new uint[] { usedGroup & 0xFF, usedGroup >> 8, 0, 0, 0 })
            {
                writeBits(1, 1);
                writeBits(0, 1);
                writeBits(1, 1);
                writeBits(symbol, 8);
            }

            // The codes of each group. The unused groups have simple codes with the one 1-bit symbol 0. The used group has the 8-bit symbols
            // green 200, red 100, blue 50, alpha 255 and distance 0.
            for (int group = 0; group <= usedGroup; group++)
            {
                foreach (uint symbol in new uint[] { 200, 100, 50, 255, 0 })
                {
                    writeBits(1, 1);
                    writeBits(0, 1);
                    if (group == usedGroup)
                    {
                        writeBits(1, 1);
                        writeBits(symbol, 8);
                    }
                    else
                    {
                        writeBits(0, 1);
                        writeBits(0, 1);
                    }
                }
            }

            // The codes of the used group have one symbol each, so the pixels need no bits.
        });

        using Image<Rgba32> expected = ReferenceDecoder.Decode<Rgba32>(DecoderOptions.Default, new MemoryStream(data));

        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        using Image<Rgba32> actual = Image.Load<Rgba32>(data);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        ImageComparer.Exact.VerifySimilarity(expected, actual);

        // The tables of all 4096 groups need 4096 * 2954 entries of 8 bytes, about 97 MB. 2954 is the table size of a group without a color
        // cache (kTableSize in libwebp). The decode of one used group must allocate less than that.
        const long allGroupTablesBytes = 4096L * 2954 * 8;
        Assert.True(allocated < allGroupTablesBytes, $"The decode allocated {allocated} bytes.");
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
        Assert.Equal("VP8X", System.Text.Encoding.ASCII.GetString(data, 12, 4));
        Assert.True(FindChunks(data, "ALPH").Count > 0);
        byte[] withoutFlag = [.. data];
        withoutFlag[20] &= 0xEF;

        using Image<Rgba32> expected = Image.Load<Rgba32>(data);
        using Image<Rgba32> actual = Image.Load<Rgba32>(withoutFlag);

        // The source image has transparent pixels. Thus an opaque decode does not match it.
        bool hasTransparency = false;
        expected.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < accessor.Height && !hasTransparency; y++)
            {
                foreach (Rgba32 pixel in accessor.GetRowSpan(y))
                {
                    hasTransparency |= pixel.A < byte.MaxValue;
                }
            }
        });

        Assert.True(hasTransparency);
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
    /// An animation has two frames that cover the canvas and do not blend. The first frame has an ALPH chunk, and the second frame has none. Each frame
    /// uses only its own ALPH chunk, so the second frame is the opaque VP8 image. See the WebP Container Specification, section "Animation"
    /// (https://developers.google.com/speed/webp/docs/riff_container#animation).
    /// </summary>
    [Fact]
    public void Decode_AnimationFrameWithoutAlphaChunk_DoesNotUseAlphaOfPreviousFrame()
    {
        byte[] data = TestFile.Create(Lossy.AlphaNoCompression).Bytes;
        int alpha = FindChunks(data, "ALPH")[0];
        int vp8 = FindChunks(data, "VP8 ")[0];
        int vp8Size = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(vp8 + 4));
        int vp8End = vp8 + 8 + vp8Size + (vp8Size & 1);

        // The ALPH chunk is the chunk before the VP8 chunk.
        int alphaSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(alpha + 4));
        Assert.Equal(vp8, alpha + 8 + alphaSize + (alphaSize & 1));
        byte[] alphaChunk = data.AsSpan(alpha, vp8 - alpha).ToArray();
        byte[] vp8Chunk = data.AsSpan(vp8, vp8End - vp8).ToArray();

        // The VP8X payload starts at offset 20. Bytes 4 to 9 of the payload are the 24-bit canvas width minus one and height minus one.
        Assert.Equal("VP8X", System.Text.Encoding.ASCII.GetString(data, 12, 4));
        byte[] canvasSize = data.AsSpan(24, 6).ToArray();

        // The VP8X chunk sets the alpha flag (bit 4) and the animation flag (bit 1). The ANIM chunk has a transparent background color and a loop
        // count of 0.
        byte[] vp8X = [.. "VP8X"u8, 10, 0, 0, 0, 0x12, 0, 0, 0, .. canvasSize];
        byte[] anim = [.. "ANIM"u8, 6, 0, 0, 0, 0, 0, 0, 0, 0, 0];

        // Each ANMF payload has the frame X and Y offsets of 0, the frame width and height minus one, a duration of 100 ms, and the flags. The flags
        // value 2 sets "do not blend" and "do not dispose". The image chunks follow.
        static byte[] CreateFrame(byte[] canvasSize, byte[] imageChunks)
        {
            byte[] frame = [.. "ANMF"u8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, .. canvasSize, 100, 0, 0, 2, .. imageChunks];
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(4), (uint)(frame.Length - 8));
            return frame;
        }

        byte[] animation =
        [
            .. "RIFF"u8, 0, 0, 0, 0, .. "WEBP"u8, .. vp8X, .. anim,
            .. CreateFrame(canvasSize, [.. alphaChunk, .. vp8Chunk]),
            .. CreateFrame(canvasSize, vp8Chunk)
        ];
        BinaryPrimitives.WriteUInt32LittleEndian(animation.AsSpan(4), (uint)(animation.Length - 8));

        // The first frame is the image with alpha. The second frame is the opaque image of the same VP8 bitstream.
        byte[] simple = [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBP"u8, .. vp8Chunk];
        BinaryPrimitives.WriteUInt32LittleEndian(simple.AsSpan(4), (uint)(simple.Length - 8));

        using Image<Rgba32> withAlpha = Image.Load<Rgba32>(data);
        using Image<Rgba32> opaque = Image.Load<Rgba32>(simple);
        using Image<Rgba32> actual = Image.Load<Rgba32>(animation);
        Assert.Equal(2, actual.Frames.Count);

        using Image<Rgba32> firstFrame = actual.Frames.CloneFrame(0);
        using Image<Rgba32> secondFrame = actual.Frames.CloneFrame(1);
        ImageComparer.Exact.VerifySimilarity(withAlpha, firstFrame);
        ImageComparer.Exact.VerifySimilarity(opaque, secondFrame);
    }

    /// <summary>
    /// The entropy image of a VP8L stream uses 256 Huffman groups, but the stream ends after the entropy image. Each group needs at least 20 bits, and
    /// libwebp rejects the stream before it allocates the tables. See the WebP Lossless Bitstream Specification, section 6.2.2 "Decoding of Meta Prefix
    /// Codes": https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </summary>
    [Fact]
    public void Decode_LosslessHuffmanGroupsLargerThanData_ThrowsBeforeTableAllocation()
    {
        const int groupCount = 256;
        byte[] data = CreateVp8LFile(64, 64, writeBits =>
        {
            // No transform and no color cache. The entropy image has a precision of 2 bits, so the 64x64 image has 16x16 entropy pixels. The entropy
            // image has no color cache.
            writeBits(0, 1);
            writeBits(0, 1);
            writeBits(1, 1);
            writeBits(0, 3);
            writeBits(0, 1);

            // The green code of the entropy image is a normal code. The code length code has 12 lengths of 3 bits, in the order
            // 17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8. Code length symbols 0 (code 0) and 8 (code 1) have length 1.
            writeBits(0, 1);
            writeBits(12 - 4, 4);
            foreach (uint length in new uint[] { 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 1 })
            {
                writeBits(length, 3);
            }

            // No max_symbol. Green symbols 0 to 255 have length 8, and the 24 length prefix symbols have length 0. Thus 256 codes of 8 bits
            // make a complete code.
            writeBits(0, 1);
            for (int i = 0; i < 280; i++)
            {
                writeBits(i < 256 ? 1u : 0u, 1);
            }

            // The red, blue, alpha and distance codes are simple codes with the one symbol 0.
            for (int i = 0; i < 4; i++)
            {
                writeBits(1, 1);
                writeBits(0, 1);
                writeBits(0, 1);
                writeBits(0, 1);
            }

            // Entropy pixel i has green i and red 0, so it names group i. The canonical code of green symbol i is i. The reader takes the first
            // code bit from the lowest stream bit, so the stream holds the code bits in reverse order.
            for (uint group = 0; group < groupCount; group++)
            {
                uint code = 0;
                for (int b = 0; b < 8; b++)
                {
                    code |= ((group >> b) & 1) << (7 - b);
                }

                writeBits(code, 8);
            }

            // The stream ends here, before the codes of the groups.
        });

        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<ImageFormatException>(() => Image.Load<Rgba32>(data));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        // The tables of the 256 groups need 256 * 2954 entries of 8 bytes, about 6 MB. 2954 is the table size of a group without a color
        // cache (kTableSize in libwebp). The decoder must reject the stream before it allocates them.
        const long groupTablesBytes = groupCount * 2954L * 8;
        Assert.True(allocated < groupTablesBytes, $"The decode allocated {allocated} bytes.");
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

    /// <summary>
    /// Creates a WebP file with one VP8L image. The method writes the VP8L header, and the callback writes the rest of the bitstream.
    /// See the WebP Lossless Bitstream Specification, section 3 "RIFF Header":
    /// https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </summary>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="write">Writes the bitstream after the header. It gets a writer that takes a value and its number of bits.</param>
    /// <returns>The WebP file.</returns>
    private static byte[] CreateVp8LFile(int width, int height, Action<Action<uint, int>> write)
    {
        // The VP8L bits are in least-significant-bit-first order.
        List<byte> payload = [];
        ulong bits = 0;
        int bitCount = 0;

        void WriteBits(uint value, int count)
        {
            bits |= (ulong)value << bitCount;
            bitCount += count;
            while (bitCount >= 8)
            {
                payload.Add((byte)bits);
                bits >>= 8;
                bitCount -= 8;
            }
        }

        // The header: the 0x2F signature, the size, no alpha and version 0.
        WriteBits(0x2F, 8);
        WriteBits((uint)width - 1, 14);
        WriteBits((uint)height - 1, 14);
        WriteBits(0, 1);
        WriteBits(0, 3);

        write(WriteBits);

        // Write the last partial byte, and 4 zero bytes, so that no reader reads past the end of the chunk. A RIFF chunk with an odd size
        // needs a padding byte, so the payload gets one more zero byte instead.
        WriteBits(0, (8 - bitCount) & 7);
        payload.AddRange(new byte[4 + (payload.Count & 1)]);

        byte[] data = [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBPVP8L"u8, 0, 0, 0, 0, .. payload];
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), (uint)(data.Length - 8));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), (uint)payload.Count);
        return data;
    }

    /// <summary>
    /// Creates a WebP file with one 16x16 VP8 key frame. The frame has one intra 16x16 macroblock with DC prediction, a Y2 DC coefficient of 1 and no other
    /// coefficients. The frame quantizer index is 127, and the loop filter is off. Thus, the decoded pixels depend only on the quantizer of the segment.
    /// See RFC 6386, section 19.2 "Frame Header" and section 19.3 "Macroblock Data": https://datatracker.ietf.org/doc/html/rfc6386#section-19.2.
    /// </summary>
    /// <param name="updateMap">The update_mb_segmentation_map flag. The macroblock is in segment 3 when this flag is set.</param>
    /// <param name="updateData">The update_segment_feature_data flag.</param>
    /// <param name="absoluteDelta">The segment_feature_mode flag.</param>
    /// <param name="quantizer">The quantizer value of segment 0.</param>
    /// <returns>The WebP file.</returns>
    private static byte[] CreateVp8KeyFrame(bool updateMap, bool updateData, bool absoluteDelta, int quantizer)
    {
        byte[] firstPartition = WriteBoolData(writer =>
        {
            // Color space and clamping type.
            writer(0, 128);
            writer(0, 128);

            // The segment header. Section 9.3.
            writer(1, 128);
            writer(updateMap ? 1 : 0, 128);
            writer(updateData ? 1 : 0, 128);
            if (updateData)
            {
                writer(absoluteDelta ? 1 : 0, 128);
                WriteSignedValue(writer, quantizer, 7);
                WriteSignedValue(writer, 0, 7);
                WriteSignedValue(writer, 0, 7);
                WriteSignedValue(writer, 0, 7);
                WriteSignedValue(writer, 0, 6);
                WriteSignedValue(writer, 0, 6);
                WriteSignedValue(writer, 0, 6);
                WriteSignedValue(writer, 0, 6);
            }

            // Segment map probabilities of 100, 150 and 200.
            if (updateMap)
            {
                for (int probability = 100; probability <= 200; probability += 50)
                {
                    writer(1, 128);
                    WriteValue(writer, probability, 8);
                }
            }

            // Filter type, a filter level of 0, sharpness, and no loop filter deltas. Section 9.4.
            writer(0, 128);
            WriteValue(writer, 0, 6);
            WriteValue(writer, 0, 3);
            writer(0, 128);

            // One token partition. Section 9.5.
            WriteValue(writer, 0, 2);

            // The quantizer index 127 and no quantizer deltas. Section 9.6.
            WriteValue(writer, 127, 7);
            for (int i = 0; i < 5; i++)
            {
                writer(0, 128);
            }

            // The refresh_entropy_probs flag, and no coefficient probability updates. Section 13.4.
            writer(0, 128);
            for (int t = 0; t < WebpConstants.NumTypes; t++)
            {
                for (int b = 0; b < WebpConstants.NumBands; b++)
                {
                    for (int c = 0; c < WebpConstants.NumCtx; c++)
                    {
                        for (int p = 0; p < WebpConstants.NumProbas; p++)
                        {
                            writer(0, WebpLookupTables.CoeffsUpdateProba[t, b, c, p]);
                        }
                    }
                }
            }

            // No skip flags.
            writer(0, 128);

            // The macroblock header. Segment 3 uses the tree probabilities 100 (first bit) and 200 (third bit). Section 10.
            if (updateMap)
            {
                writer(1, 100);
                writer(1, 200);
            }

            // Intra 16x16 with DC prediction, and chroma DC prediction. Section 11.2.
            writer(1, 145);
            writer(0, 156);
            writer(0, 163);
            writer(0, 142);
        });

        byte[] tokenPartition = WriteBoolData(writer =>
        {
            // The Y2 block (type 1) starts at band 0 with context 0. The tokens are: not EOB, not zero, ONE, a positive sign, and then EOB at band 1
            // with context 1. Section 13.
            writer(1, WebpLookupTables.DefaultCoeffsProba[1, 0, 0, 0]);
            writer(1, WebpLookupTables.DefaultCoeffsProba[1, 0, 0, 1]);
            writer(0, WebpLookupTables.DefaultCoeffsProba[1, 0, 0, 2]);
            writer(0, 128);
            writer(0, WebpLookupTables.DefaultCoeffsProba[1, 1, 1, 0]);

            // Each of the 16 Y blocks (type 0) starts at coefficient 1, which is band 1, with context 0. Each block is EOB.
            for (int i = 0; i < 16; i++)
            {
                writer(0, WebpLookupTables.DefaultCoeffsProba[0, 1, 0, 0]);
            }

            // Each of the 8 chroma blocks (type 2) starts at band 0 with context 0. Each block is EOB.
            for (int i = 0; i < 8; i++)
            {
                writer(0, WebpLookupTables.DefaultCoeffsProba[2, 0, 0, 0]);
            }
        });

        // The frame tag: a key frame, version 0, shown, and the size of the first partition. Then the start code, and the width and height of 16.
        // Section 9.1.
        uint frameTag = 0x10u | ((uint)firstPartition.Length << 5);
        byte[] frame =
        [
            (byte)frameTag, (byte)(frameTag >> 8), (byte)(frameTag >> 16), 0x9d, 0x01, 0x2a, 16, 0, 16, 0, .. firstPartition, .. tokenPartition
        ];

        if ((frame.Length & 1) != 0)
        {
            frame = [.. frame, 0];
        }

        byte[] data = [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBPVP8 "u8, 0, 0, 0, 0, .. frame];
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), (uint)(data.Length - 8));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), (uint)frame.Length);
        return data;

        static void WriteValue(Action<int, int> writer, int value, int bits)
        {
            // A literal value is written with the most significant bit first. Section 9.2.
            for (int i = bits - 1; i >= 0; i--)
            {
                writer((value >> i) & 1, 128);
            }
        }

        static void WriteSignedValue(Action<int, int> writer, int value, int bits)
        {
            // A flag, the magnitude, and the sign. A value of 0 has no magnitude and no sign. Section 9.3.
            writer(value != 0 ? 1 : 0, 128);
            if (value != 0)
            {
                WriteValue(writer, Math.Abs(value), bits);
                writer(value < 0 ? 1 : 0, 128);
            }
        }
    }

    /// <summary>
    /// Runs a boolean entropy encoder, as RFC 6386, section 7.3 "Actual Implementation" defines it:
    /// https://datatracker.ietf.org/doc/html/rfc6386#section-7.3.
    /// </summary>
    /// <param name="write">Writes the data. It gets a writer that takes a bit and the probability of 0 in units of 1/256.</param>
    /// <returns>The encoded data.</returns>
    private static byte[] WriteBoolData(Action<Action<int, int>> write)
    {
        List<byte> output = [];
        uint range = 255;
        uint bottom = 0;
        int bitCount = 24;

        void AddOneToOutput()
        {
            int i = output.Count - 1;
            while (output[i] == 255)
            {
                output[i--] = 0;
            }

            output[i]++;
        }

        void WriteBool(int bit, int probability)
        {
            uint split = 1 + (((range - 1) * (uint)probability) >> 8);
            if (bit != 0)
            {
                bottom += split;
                range -= split;
            }
            else
            {
                range = split;
            }

            while (range < 128)
            {
                range <<= 1;
                if ((bottom & (1u << 31)) != 0)
                {
                    AddOneToOutput();
                }

                bottom <<= 1;
                if (--bitCount == 0)
                {
                    output.Add((byte)(bottom >> 24));
                    bottom &= (1 << 24) - 1;
                    bitCount = 8;
                }
            }
        }

        write(WriteBool);

        // Flush the encoder. The last 4 bytes hold the rest of the interval.
        int c = bitCount;
        uint v = bottom;
        if ((v & (1u << (32 - c))) != 0)
        {
            AddOneToOutput();
        }

        v <<= c & 7;
        c >>= 3;
        while (--c >= 0)
        {
            v <<= 8;
        }

        for (int i = 0; i < 4; i++)
        {
            output.Add((byte)(v >> 24));
            v <<= 8;
        }

        return [.. output];
    }
}
