// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Filters;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;

namespace SixLabors.ImageSharp.Tests.Processing.Processors.Filters;

[Trait("Category", "Processors")]
[GroupOutput("Filters")]
public class FilterTest
{
    private static readonly ImageComparer ValidatorComparer = ImageComparer.TolerantPercentage(0.0218f, 3);

    /// <summary>
    /// Checks that the matrix reads and writes the selected alpha representation.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format of the test pattern.</typeparam>
    /// <param name="provider">The source image with partially opaque pixels.</param>
    /// <param name="premultiplyAlpha">Whether to keep associated RGB constant.</param>
    [Theory]
    [WithTestPatternImages(48, 48, PixelTypes.Rgba32, false)]
    [WithTestPatternImages(48, 48, PixelTypes.Rgba32, true)]
    public void ApplyFilterWithAlpha<TPixel>(TestImageProvider<TPixel> provider, bool premultiplyAlpha)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Halving alpha while keeping associated RGB constant doubles straight RGB up to the channel limit.
        ColorMatrix matrix = ColorMatrix.Identity;
        matrix.M44 = 0.5F;
        provider.RunValidatingProcessorTest(
            context => context.ApplyProcessor(new FilterProcessor(matrix, premultiplyAlpha)),
            premultiplyAlpha ? "Associated" : "Unassociated");
    }

    // Testing the generic FilterProcessor with more than one pixel type intentionally.
    // There is no need to do this with the specialized ones.
    [Theory]
    [WithTestPatternImages(48, 48, PixelTypes.Rgba32 | PixelTypes.Bgra32)]
    public void ApplyFilter<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        ColorMatrix m = CreateCombinedTestFilterMatrix();

        provider.RunValidatingProcessorTest(x => x.Filter(m), comparer: ValidatorComparer);
    }

    [Theory]
    [WithTestPatternImages(48, 48, PixelTypes.Rgba32)]
    public void ApplyFilterInBox<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        ColorMatrix m = CreateCombinedTestFilterMatrix();

        provider.RunRectangleConstrainedValidatingProcessorTest((x, b) => x.Filter(m, b), comparer: ValidatorComparer);
    }

    [Theory]
    [WithTestPatternImages(70, 120, PixelTypes.Rgba32)]
    public void FilterProcessor_WorksWithDiscoBuffers<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        ColorMatrix m = CreateCombinedTestFilterMatrix();

        provider.RunBufferCapacityLimitProcessorTest(37, c => c.Filter(m));
    }

    private static ColorMatrix CreateCombinedTestFilterMatrix()
    {
        ColorMatrix brightness = KnownFilterMatrices.CreateBrightnessFilter(0.9F);
        ColorMatrix hue = KnownFilterMatrices.CreateHueFilter(180F);
        ColorMatrix saturation = KnownFilterMatrices.CreateSaturateFilter(1.5F);
        return brightness * hue * saturation;
    }
}
