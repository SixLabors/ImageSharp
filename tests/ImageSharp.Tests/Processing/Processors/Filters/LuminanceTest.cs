// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;

namespace SixLabors.ImageSharp.Tests.Processing.Processors.Filters;

[Trait("Category", "Processors")]
[GroupOutput("Filters")]
public class LuminanceTest
{
    public static readonly TheoryData<LuminanceMode> LuminanceModeTypes
        = new()
        {
            LuminanceMode.Bt601,
            LuminanceMode.Bt709
        };

    /// <summary>
    /// Checks the luminance mask across the colors and alpha gradients of the test pattern.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format of the test pattern.</typeparam>
    /// <param name="provider">The mask source.</param>
    /// <param name="compand">Whether to calculate luminance in linear RGB.</param>
    [Theory]
    [WithTestPatternImages(48, 48, PixelTypes.Rgba32, false)]
    [WithTestPatternImages(48, 48, PixelTypes.Rgba32, true)]
    public void ApplyLuminanceMask<TPixel>(TestImageProvider<TPixel> provider, bool compand)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        provider.RunValidatingProcessorTest(
            context => context.SetGraphicsOptions(options => options.Compand = compand).LuminanceMask(),
            compand ? "LinearRgb" : "SRgb");
    }

    /// <summary>
    /// Checks that the mask leaves the pixels outside the rectangle unchanged.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format of the test pattern.</typeparam>
    /// <param name="provider">The mask source.</param>
    [Theory]
    [WithTestPatternImages(48, 48, PixelTypes.Rgba32)]
    public void ApplyLuminanceMaskInBox<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        provider.RunRectangleConstrainedValidatingProcessorTest((context, bounds) => context.LuminanceMask(bounds));
    }

    /// <summary>
    /// Checks the CSS mask weights and the limits of the selected area.
    /// </summary>
    /// <param name="provider">The source for the primary colors.</param>
    [Theory]
    [WithBlankImages(4, 1, PixelTypes.Rgba64)]
    public void LuminanceMask_UsesCssWeightsInsideRectangle(TestImageProvider<Rgba64> provider)
    {
        using Image<Rgba64> image = provider.GetImage();
        image[0, 0] = new Rgba64(65535, 65535, 65535, 32768);
        image[1, 0] = new Rgba64(65535, 0, 0, 32768);
        image[2, 0] = new Rgba64(0, 65535, 0, 32768);
        image[3, 0] = new Rgba64(0, 0, 65535, 32768);

        image.Mutate(context => context.LuminanceMask(new Rectangle(1, 0, 3, 1)));

        // SVG 1.1, section 15.10. At 16 bits each primary distinguishes these weights from BT.709.
        // The first pixel lies outside the selected area.
        using Image<Rgba64> expected = new(4, 1);
        expected[0, 0] = new Rgba64(65535, 65535, 65535, 32768);
        expected[1, 0] = new Rgba64(0, 0, 0, 6963);
        expected[2, 0] = new Rgba64(0, 0, 0, 23442);
        expected[3, 0] = new Rgba64(0, 0, 0, 2363);
        ImageComparer.Exact.VerifySimilarity(expected, image);
    }

    /// <summary>
    /// Use test patterns over loaded images to save decode time.
    /// </summary>
    /// <typeparam name="TPixel">The pixel type of the image.</typeparam>
    [Theory]
    [WithTestPatternImages(nameof(LuminanceModeTypes), 48, 48, PixelTypes.Rgba32)]
    public void ApplyLuminanceFilter<TPixel>(TestImageProvider<TPixel> provider, LuminanceMode value)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        provider.RunValidatingProcessorTest(x => x.Luminance(value), value);
    }
}
