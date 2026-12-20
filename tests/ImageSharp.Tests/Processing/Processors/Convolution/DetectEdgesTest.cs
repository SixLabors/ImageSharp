// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Formats.Exr;
using SixLabors.ImageSharp.Formats.Exr.Constants;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Convolution;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;

// ReSharper disable InconsistentNaming
namespace SixLabors.ImageSharp.Tests.Processing.Processors.Convolution;

[Trait("Category", "Processors")]
[GroupOutput("Convolution")]
public class DetectEdgesTest
{
    private static readonly ImageComparer OpaqueComparer = ImageComparer.TolerantPercentage(0.01F);

    private static readonly ImageComparer TransparentComparer = ImageComparer.TolerantPercentage(0.5F);

    public static readonly string[] TestImages = [Tests.TestImages.Png.Bike];

    public const PixelTypes CommonNonDefaultPixelTypes = PixelTypes.Rgba32 | PixelTypes.Bgra32 | PixelTypes.RgbaVector;

    public static readonly TheoryData<EdgeDetectorKernel, string> DetectEdgesFilters
        = new()
        {
            { KnownEdgeDetectorKernels.Laplacian3x3, nameof(KnownEdgeDetectorKernels.Laplacian3x3) },
            { KnownEdgeDetectorKernels.Laplacian5x5, nameof(KnownEdgeDetectorKernels.Laplacian5x5) },
            { KnownEdgeDetectorKernels.LaplacianOfGaussian, nameof(KnownEdgeDetectorKernels.LaplacianOfGaussian) },
        };

    public static readonly TheoryData<EdgeDetector2DKernel, string> DetectEdges2DFilters
        = new()
        {
            { KnownEdgeDetectorKernels.Kayyali, nameof(KnownEdgeDetectorKernels.Kayyali) },
            { KnownEdgeDetectorKernels.Prewitt, nameof(KnownEdgeDetectorKernels.Prewitt) },
            { KnownEdgeDetectorKernels.RobertsCross, nameof(KnownEdgeDetectorKernels.RobertsCross) },
            { KnownEdgeDetectorKernels.Scharr, nameof(KnownEdgeDetectorKernels.Scharr) },
            { KnownEdgeDetectorKernels.Sobel, nameof(KnownEdgeDetectorKernels.Sobel) },
        };

    public static readonly TheoryData<EdgeDetectorCompassKernel, string> DetectEdgesCompassFilters
        = new()
        {
            { KnownEdgeDetectorKernels.Kirsch, nameof(KnownEdgeDetectorKernels.Kirsch) },
            { KnownEdgeDetectorKernels.Robinson, nameof(KnownEdgeDetectorKernels.Robinson) },
        };

    /// <summary>
    /// Checks that edge detection rounds the straight color once when it removes alpha.
    /// </summary>
    [Fact]
    public void DetectEdges_PreservesAssociatedColorPrecision()
    {
        // The exact straight red is 32765 * 65535 / 65534, just below 32765.5.
        // A float ratio rounds the result up to the midpoint before the pixel is stored.
        using Image<Rgba64P> image = new(3, 3, new Rgba64P(32765, 0, 0, 65534));
        image[0, 0] = new Rgba64P(0, 0, 0, ushort.MaxValue);

        image.Mutate(context => context.DetectEdges(KnownEdgeDetectorKernels.Laplacian3x3, grayscale: false));

        // Eight times the center minus seven equal neighbors and one black neighbor leaves one red value.
        Assert.Equal(new Rgba64P(32765, 0, 0, ushort.MaxValue), image[1, 1]);
    }

    [Theory]
    [WithFileCollection(nameof(TestImages), PixelTypes.Rgba32)]
    public void DetectEdges_WorksOnWrappedMemoryImage<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
        => provider.RunValidatingProcessorTestOnWrappedMemoryImage(
            ctx =>
            {
                Size size = ctx.GetCurrentSize();
                Rectangle bounds = new(10, 10, size.Width / 2, size.Height / 2);
                ctx.DetectEdges(bounds);
            },
            comparer: OpaqueComparer,
            useReferenceOutputFrom: nameof(this.DetectEdges_InBox));

    [Theory]
    [WithTestPatternImages(nameof(DetectEdgesFilters), 100, 100, PixelTypes.Rgba32)]
    [WithFileCollection(nameof(TestImages), nameof(DetectEdgesFilters), PixelTypes.Rgba32)]
    public void DetectEdges_WorksWithAllFilters<TPixel>(
        TestImageProvider<TPixel> provider,
        EdgeDetectorKernel detector,
        string name)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        bool hasAlpha = provider.SourceFileOrDescription.Contains("TestPattern");
        ImageComparer comparer = hasAlpha ? TransparentComparer : OpaqueComparer;
        using Image<TPixel> image = provider.GetImage();
        image.Mutate(x => x.DetectEdges(detector));
        image.DebugSave(provider, name);
        image.CompareToReferenceOutput(comparer, provider, name);
    }

    [Theory]
    [WithTestPatternImages(nameof(DetectEdges2DFilters), 100, 100, PixelTypes.Rgba32)]
    [WithFileCollection(nameof(TestImages), nameof(DetectEdges2DFilters), PixelTypes.Rgba32)]
    public void DetectEdges2D_WorksWithAllFilters<TPixel>(
        TestImageProvider<TPixel> provider,
        EdgeDetector2DKernel detector,
        string name)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        bool hasAlpha = provider.SourceFileOrDescription.Contains("TestPattern");
        ImageComparer comparer = hasAlpha ? TransparentComparer : OpaqueComparer;
        using Image<TPixel> image = provider.GetImage();
        image.Mutate(x => x.DetectEdges(detector));
        image.DebugSave(provider, name);
        image.CompareToReferenceOutput(comparer, provider, name);
    }

    [Theory]
    [WithTestPatternImages(nameof(DetectEdgesCompassFilters), 100, 100, PixelTypes.Rgba32)]
    [WithFileCollection(nameof(TestImages), nameof(DetectEdgesCompassFilters), PixelTypes.Rgba32)]
    public void DetectEdgesCompass_WorksWithAllFilters<TPixel>(
        TestImageProvider<TPixel> provider,
        EdgeDetectorCompassKernel detector,
        string name)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        bool hasAlpha = provider.SourceFileOrDescription.Contains("TestPattern");
        ImageComparer comparer = hasAlpha ? TransparentComparer : OpaqueComparer;
        using Image<TPixel> image = provider.GetImage();
        image.Mutate(x => x.DetectEdges(detector));
        image.DebugSave(provider, name);
        image.CompareToReferenceOutput(comparer, provider, name);
    }

    [Theory]
    [WithFileCollection(nameof(TestImages), CommonNonDefaultPixelTypes)]
    public void DetectEdges_IsNotBoundToSinglePixelType<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        ImageComparer comparer = typeof(TPixel) == typeof(RgbaVector) ?
            ImageComparer.TolerantPercentage(1f) :
            OpaqueComparer;

        using Image<TPixel> image = provider.GetImage();
        image.Mutate(x => x.DetectEdges());

        // Sobel magnitudes can exceed 1. Float EXR retains those values so the reference checks the full gradient.
        bool floatingPoint = typeof(TPixel) == typeof(RgbaVector);
        string extension = floatingPoint ? "exr" : "png";
        image.DebugSave(provider, extension: extension, encoder: floatingPoint ? new ExrEncoder { PixelType = ExrPixelType.Float } : null);
        image.CompareToReferenceOutput(comparer, provider, extension: extension);
    }

    [Theory]
    [WithFile(Tests.TestImages.Gif.Giphy, PixelTypes.Rgba32)]
    public void DetectEdges_IsAppliedToAllFrames<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        image.Mutate(x => x.DetectEdges());
        image.DebugSave(provider, extension: "gif");
    }

    [Theory]
    [WithFileCollection(nameof(TestImages), PixelTypes.Rgba32)]
    public void DetectEdges_InBox<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        Rectangle bounds = new(10, 10, image.Width / 2, image.Height / 2);

        image.Mutate(x => x.DetectEdges(bounds));
        image.DebugSave(provider);
        image.CompareToReferenceOutput(OpaqueComparer, provider);
    }

    [Theory]
    [WithFile(Tests.TestImages.Png.Bike, nameof(DetectEdgesFilters), PixelTypes.Rgba32)]
    public void WorksWithDiscoBuffers<TPixel>(
        TestImageProvider<TPixel> provider,
        EdgeDetectorKernel detector,
        string _)
        where TPixel : unmanaged, IPixel<TPixel>
        => provider.RunBufferCapacityLimitProcessorTest(
            41,
            c => c.DetectEdges(detector),
            detector);

    [Theory]
    [WithFile(Tests.TestImages.Png.Bike, nameof(DetectEdges2DFilters), PixelTypes.Rgba32)]
    public void WorksWithDiscoBuffers2D<TPixel>(
        TestImageProvider<TPixel> provider,
        EdgeDetector2DKernel detector,
        string _)
        where TPixel : unmanaged, IPixel<TPixel>
        => provider.RunBufferCapacityLimitProcessorTest(
            41,
            c => c.DetectEdges(detector),
            detector);

    [Theory]
    [WithFile(Tests.TestImages.Png.Bike, nameof(DetectEdgesCompassFilters), PixelTypes.Rgba32)]
    public void WorksWithDiscoBuffersCompass<TPixel>(
        TestImageProvider<TPixel> provider,
        EdgeDetectorCompassKernel detector,
        string _)
        where TPixel : unmanaged, IPixel<TPixel>
        => provider.RunBufferCapacityLimitProcessorTest(
            41,
            c => c.DetectEdges(detector),
            detector);
}
