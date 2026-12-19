// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;

namespace SixLabors.ImageSharp.Tests.Formats;

public class AnimationUtilitiesTests
{
    /// <summary>
    /// Checks that APNG and lossless WebP restore the displayed frame after source-over blending.
    /// </summary>
    /// <param name="compand">Whether the decoder blends in linear light.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Encode_PartialAlphaOver_RestoresDisplayedFrame(bool compand)
    {
        Configuration configuration = Configuration.Default.GetCompandingConfiguration(compand);

        // The displayed opacity rises from one third to two thirds. The encoder must store a half-opaque
        // foreground. Its gray level depends on the working space. Both blends must restore the same gray.
        using Image<Rgba32> source = new(configuration, 17, 1, new Rgba32(0, 0, 0, 85));
        ImageFrame<Rgba32> second = source.Frames.CreateFrame(new Rgba32(153, 153, 153, 170));
        second.Metadata.GetPngMetadata().BlendMode = FrameBlendMode.Over;
        second.Metadata.GetWebpMetadata().BlendMode = FrameBlendMode.Over;

        IImageEncoder[] encoders =
        [
            new PngEncoder { ColorType = PngColorType.RgbWithAlpha, BitDepth = PngBitDepth.Bit8 },
            new WebpEncoder { FileFormat = WebpFileFormatType.Lossless }
        ];

        foreach (IImageEncoder encoder in encoders)
        {
            using MemoryStream stream = new();
            source.Save(stream, encoder);
            stream.Position = 0;

            using Image<Rgba32> decoded = Image.Load<Rgba32>(new DecoderOptions(configuration), stream);
            ImageComparer.Exact.VerifySimilarity(source, decoded);
        }
    }

    /// <summary>
    /// Checks that a missing reference frame compares against the canvas color stored in the frame's pixel format.
    /// </summary>
    /// <param name="provider">The existing color fixture decoded without an alpha component.</param>
    [Theory]
    [WithFile(TestImages.Webp.Lossless.WithIccpAndAlpha, PixelTypes.Rgb24)]
    public void DeDuplicatePixels_BackgroundUsesFramePixelFormat(TestImageProvider<Rgb24> provider)
    {
        using Image<Rgb24> source = provider.GetImage();
        using Image<Rgb24> result = new(provider.Configuration, source.Width, source.Height);
        using Image<Rgb24> background = new(provider.Configuration, source.Width, source.Height, Color.Transparent.ToPixel<Rgb24>());
        using Image<Rgb24> expected = new(provider.Configuration, source.Width, source.Height);
        ImageFrame<Rgb24> reference = background.Frames.RootFrame;

        // A missing reference frame must behave like a reference frame filled with the same converted canvas color.
        // Rgb24 has no alpha channel. Both cases compare against opaque black, without restoring Color.Transparent's alpha.
        (bool Difference, Rectangle Bounds) actualBounds = AnimationUtilities.DeDuplicatePixels(
            provider.Configuration,
            null,
            source.Frames.RootFrame,
            null,
            result.Frames.RootFrame,
            Color.Transparent,
            Color.Transparent,
            AnimationBlendMode.Over,
            ClampingMode.None);

        (bool Difference, Rectangle Bounds) expectedBounds = AnimationUtilities.DeDuplicatePixels(
            provider.Configuration,
            reference,
            source.Frames.RootFrame,
            null,
            expected.Frames.RootFrame,
            Color.Transparent,
            Color.Transparent,
            AnimationBlendMode.Over,
            ClampingMode.None);

        Assert.Equal(expectedBounds, actualBounds);
        ImageComparer.Exact.VerifySimilarity(expected, result);
    }

    /// <summary>
    /// Checks that deduplication retains stored associated components and replaces duplicates with the requested background.
    /// </summary>
    /// <typeparam name="TPixel">The associated pixel format.</typeparam>
    /// <param name="provider">The existing image with zero, partial and opaque alpha.</param>
    [Theory]
    [WithFile(TestImages.Webp.Lossless.WithIccpAndAlpha, PixelTypes.Rgba32P | PixelTypes.Bgra32P | PixelTypes.Argb32P)]
    [WithFile(TestImages.Webp.Lossless.WithIccpAndAlpha, PixelTypes.Abgr32P | PixelTypes.RgbaVectorP)]
    public void DeDuplicatePixels_PreservesAssociatedSamples<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            PixelTests<TPixel>.RunAssociatedSamples,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic,
            provider);

    /// <summary>
    /// Checks native copying and duplicate replacement without unassociating the stored samples.
    /// </summary>
    /// <typeparam name="TPixel">The associated pixel format.</typeparam>
    /// <param name="provider">The existing alpha fixture.</param>
    private static void AssertAssociatedSamples<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> source = provider.GetImage();
        using Image<TPixel> result = new(provider.Configuration, source.Width, source.Height);
        ImageFrame<TPixel> frame = source.Frames.RootFrame;

        // Source blending must copy the original stored components even when every pixel matches the reference frame.
        (bool difference, _) = AnimationUtilities.DeDuplicatePixels(
            provider.Configuration, frame, frame, null, result.Frames.RootFrame, Color.Transparent, Color.Transparent, AnimationBlendMode.Source);

        Assert.False(difference);
        ImageComparer.Exact.VerifySimilarity(source, result);

        // A partial-alpha replacement must be packed once into TPixel, then copied to every duplicate without changing its association.
        Color background = Color.FromPixel(new Rgba32(128, 64, 32, 128));
        using Image<TPixel> expected = new(provider.Configuration, source.Width, source.Height, background.ToPixel<TPixel>());
        (difference, _) = AnimationUtilities.DeDuplicatePixels(
            provider.Configuration, frame, frame, null, result.Frames.RootFrame, Color.Transparent, background, AnimationBlendMode.Over);

        Assert.False(difference);
        ImageComparer.Exact.VerifySimilarity(expected, result);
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
        public static void RunAssociatedSamples(string providerDump)
            => AssertAssociatedSamples(FeatureTestRunner.DeserializeForXunit<TestImageProvider<TPixel>>(providerDump));
    }
}
