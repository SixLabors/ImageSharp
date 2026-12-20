// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Reflection;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Convolution;
using SixLabors.ImageSharp.Processing.Processors.Transforms;
using SixLabors.ImageSharp.Tests.Memory;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;

namespace SixLabors.ImageSharp.Tests.Processing.Transforms;

[Trait("Category", "Processors")]
public class AffineTransformTests
{
    private readonly ITestOutputHelper output;
    private static readonly ImageComparer ValidatorComparer = ImageComparer.TolerantPercentage(0.033F, 3);

    /// <summary>
    /// angleDeg, sx, sy, tx, ty
    /// </summary>
    public static readonly TheoryData<float, float, float, float, float> TransformValues
        = new()
        {
            { 0, 1, 1, 0, 0 },
            { 50, 1, 1, 0, 0 },
            { 0, 1, 1, 20, 10 },
            { 50, 1, 1, 20, 10 },
            { 0, 1, 1, -20, -10 },
            { 50, 1, 1, -20, -10 },
            { 50, 1.5f, 1.5f, 0, 0 },
            { 50, 1.1F, 1.3F, 30, -20 },
            { 0, 2f, 1f, 0, 0 },
            { 0, 1f, 2f, 0, 0 },
        };

    public static readonly TheoryData<string> ResamplerNames = new()
    {
        nameof(KnownResamplers.Bicubic),
        nameof(KnownResamplers.Box),
        nameof(KnownResamplers.CatmullRom),
        nameof(KnownResamplers.Hermite),
        nameof(KnownResamplers.Lanczos2),
        nameof(KnownResamplers.Lanczos3),
        nameof(KnownResamplers.Lanczos5),
        nameof(KnownResamplers.Lanczos8),
        nameof(KnownResamplers.MitchellNetravali),
        nameof(KnownResamplers.NearestNeighbor),
        nameof(KnownResamplers.Robidoux),
        nameof(KnownResamplers.RobidouxSharp),
        nameof(KnownResamplers.Spline),
        nameof(KnownResamplers.Triangle),
        nameof(KnownResamplers.Welch),
    };

    public static readonly TheoryData<string> Transform_DoesNotCreateEdgeArtifacts_ResamplerNames =
        new()
        {
            nameof(KnownResamplers.NearestNeighbor),
            nameof(KnownResamplers.Triangle),
            nameof(KnownResamplers.Bicubic),
            nameof(KnownResamplers.Lanczos8),
        };

    public AffineTransformTests(ITestOutputHelper output) => this.output = output;

    /// <summary>
    /// The output of an "all white" image should be "all white" or transparent, regardless of the transformation and the resampler.
    /// </summary>
    /// <typeparam name="TPixel">The pixel type of the image.</typeparam>
    [Theory]
    [WithSolidFilledImages(nameof(Transform_DoesNotCreateEdgeArtifacts_ResamplerNames), 5, 5, 255, 255, 255, 255, PixelTypes.Rgba32)]
    public void Transform_DoesNotCreateEdgeArtifacts<TPixel>(TestImageProvider<TPixel> provider, string resamplerName)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        IResampler resampler = GetResampler(resamplerName);
        using Image<TPixel> image = provider.GetImage();
        AffineTransformBuilder builder = new AffineTransformBuilder()
            .AppendRotationDegrees(30);

        image.Mutate(c => c.Transform(builder, resampler));
        image.DebugSave(provider, resamplerName);

        VerifyAllPixelsAreWhiteOrTransparent(image);
    }

    [Theory]
    [WithTestPatternImages(nameof(TransformValues), 100, 50, PixelTypes.Rgba32)]
    public void Transform_RotateScaleTranslate<TPixel>(
        TestImageProvider<TPixel> provider,
        float angleDeg,
        float sx,
        float sy,
        float tx,
        float ty)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        FormattableString testOutputDetails = $"R({angleDeg})_S({sx},{sy})_T({tx},{ty})";
        image.DebugSave(provider, $"{testOutputDetails}_original");
        AffineTransformBuilder builder = new AffineTransformBuilder()
            .AppendRotationDegrees(angleDeg)
            .AppendScale(new SizeF(sx, sy))
            .AppendTranslation(new PointF(tx, ty));

        this.PrintMatrix(builder.BuildMatrix(image.Size));

        image.Mutate(i => i.Transform(builder, KnownResamplers.Bicubic));

        image.DebugSave(provider, testOutputDetails);
        image.CompareToReferenceOutput(ValidatorComparer, provider, testOutputDetails);
    }

    [Theory]
    [WithTestPatternImages(96, 96, PixelTypes.Rgba32, 50, 0.8f)]
    public void Transform_RotateScale_ManuallyCentered<TPixel>(TestImageProvider<TPixel> provider, float angleDeg, float s)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        AffineTransformBuilder builder = new AffineTransformBuilder()
            .AppendRotationDegrees(angleDeg)
            .AppendScale(new SizeF(s, s));

        image.Mutate(i => i.Transform(builder, KnownResamplers.Bicubic));

        FormattableString testOutputDetails = $"R({angleDeg})_S({s})";
        image.DebugSave(provider, testOutputDetails);
        image.CompareToReferenceOutput(ValidatorComparer, provider, testOutputDetails);
    }

    public static readonly TheoryData<int, int, int, int> Transform_IntoRectangle_Data =
        new()
        {
            { 0, 0, 10, 10 },
            { 0, 0, 5, 10 },
            { 0, 0, 10, 5 },
            { 5, 0, 5, 10 },
            { -5, -5, 20, 20 }
        };

    /// <summary>
    /// Testing transforms using custom source rectangles:
    /// https://github.com/SixLabors/ImageSharp/pull/386#issuecomment-357104963
    /// </summary>
    /// <typeparam name="TPixel">The pixel type of the image.</typeparam>
    [Theory]
    [WithTestPatternImages(96, 48, PixelTypes.Rgba32)]
    public void Transform_FromSourceRectangle1<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Rectangle rectangle = new(48, 0, 48, 24);

        using Image<TPixel> image = provider.GetImage();
        image.DebugSave(provider, $"_original");
        AffineTransformBuilder builder = new AffineTransformBuilder()
            .AppendScale(new SizeF(2, 1.5F));

        image.Mutate(i => i.Transform(rectangle, builder, KnownResamplers.Spline));

        image.DebugSave(provider);
        image.CompareToReferenceOutput(ValidatorComparer, provider);
    }

    [Theory]
    [WithTestPatternImages(96, 48, PixelTypes.Rgba32)]
    public void Transform_FromSourceRectangle2<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Rectangle rectangle = new(0, 24, 48, 24);

        using Image<TPixel> image = provider.GetImage();
        AffineTransformBuilder builder = new AffineTransformBuilder()
            .AppendScale(new SizeF(1F, 2F));

        image.Mutate(i => i.Transform(rectangle, builder, KnownResamplers.Spline));

        image.DebugSave(provider);
        image.CompareToReferenceOutput(ValidatorComparer, provider);
    }

    [Theory]
    [WithTestPatternImages(nameof(ResamplerNames), 150, 150, PixelTypes.Rgba32)]
    public void Transform_WithSampler<TPixel>(TestImageProvider<TPixel> provider, string resamplerName)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        IResampler sampler = GetResampler(resamplerName);
        using Image<TPixel> image = provider.GetImage();
        AffineTransformBuilder builder = new AffineTransformBuilder()
            .AppendRotationDegrees(50)
            .AppendScale(new SizeF(.6F, .6F));

        image.Mutate(i => i.Transform(builder, sampler));

        image.DebugSave(provider, resamplerName);
        image.CompareToReferenceOutput(ValidatorComparer, provider, resamplerName);
    }

    [Theory]
    [WithTestPatternImages(100, 100, PixelTypes.Rgba32, 21)]
    public void WorksWithDiscoBuffers<TPixel>(TestImageProvider<TPixel> provider, int bufferCapacityInPixelRows)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        AffineTransformBuilder builder = new AffineTransformBuilder()
            .AppendRotationDegrees(50)
            .AppendScale(new SizeF(.6F, .6F));
        provider.RunBufferCapacityLimitProcessorTest(
            bufferCapacityInPixelRows,
            c => c.Transform(builder));
    }

    [Fact]
    public void Issue1911()
    {
        using Image<Rgba32> image = new(100, 100);
        image.Mutate(x => x = x.Transform(new Rectangle(0, 0, 99, 100), Matrix3x2.Identity, new Size(99, 100), KnownResamplers.Lanczos2));

        Assert.Equal(99, image.Width);
        Assert.Equal(100, image.Height);
    }

    [Theory]
    [WithSolidFilledImages(4, 4, nameof(Color.Red), PixelTypes.Rgba32)]
    public void Issue2753<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();

        AffineTransformBuilder builder =
            new AffineTransformBuilder().AppendRotationDegrees(270, new Vector2(3.5f, 3.5f));
        image.Mutate(x => x.BackgroundColor(Color.Red));
        image.Mutate(x => x = x.Transform(builder));

        image.DebugSave(provider);

        Assert.Equal(4, image.Width);
        Assert.Equal(7, image.Height);
    }

    [Theory]
    [WithFile(TestImages.Png.Issue3000, PixelTypes.Rgba32, 3, 3)]
    [WithFile(TestImages.Png.Issue3000, PixelTypes.Rgba32, 4, 4)]
    public void Issue3000<TPixel>(TestImageProvider<TPixel> provider, float x, float y)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();

        image.Mutate(c => c
        .Transform(new AffineTransformBuilder().AppendRotationDegrees(90, new Vector2(x, y))));

        string details = $"p-{x}-{y}";
        image.DebugSave(provider, testOutputDetails: details);
        image.CompareToReferenceOutput(ValidatorComparer, provider, testOutputDetails: details);
    }

    [Theory]
    [WithTestPatternImages(100, 100, PixelTypes.Rgba32)]
    public void Identity<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();

        Matrix3x2 m = Matrix3x2.Identity;
        Rectangle r = new(25, 25, 50, 50);
        image.Mutate(x => x.Transform(r, m, new Size(100, 100), KnownResamplers.Bicubic));
        image.DebugSave(provider);
        image.CompareToReferenceOutput(ValidatorComparer, provider);
    }

    [Theory]
    [WithTestPatternImages(100, 100, PixelTypes.Rgba32, 0.0001F)]
    [WithTestPatternImages(100, 100, PixelTypes.Rgba32, 57F)]
    [WithTestPatternImages(100, 100, PixelTypes.Rgba32, 0F)]
    public void Transform_With_Custom_Dimensions<TPixel>(TestImageProvider<TPixel> provider, float radians)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();

        Matrix3x2 m = Matrix3x2.CreateRotation(radians, new Vector2(50, 50));
        Rectangle r = new(25, 25, 50, 50);
        image.Mutate(x => x.Transform(r, m, new Size(100, 100), KnownResamplers.Bicubic));
        image.DebugSave(provider, testOutputDetails: radians);
        image.CompareToReferenceOutput(ValidatorComparer, provider, testOutputDetails: radians);
    }

    [Theory]
    [WithSolidFilledImages(100, 100, "DimGray", PixelTypes.Rgba32)]
    public void TransformRotationDoesNotOffset<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Rgba32 background = Color.DimGray.ToPixel<Rgba32>();
        TPixel marker = Color.Aqua.ToPixel<TPixel>();

        using Image<TPixel> canvas = provider.GetImage();

        using Image<TPixel> img = canvas.Clone();
        img[0, 0] = marker;

        img.Mutate(c => c.Rotate(180));

        Assert.Equal(marker, img[99, 99]);

        img.DebugSave(provider, "Rotate180");

        using Image<TPixel> img2 = canvas.Clone();
        img2[0, 0] = marker;

        img2.Mutate(
            c =>
            c.Transform(new AffineTransformBuilder().AppendRotationDegrees(180), KnownResamplers.NearestNeighbor));

        img.DebugSave(provider, "AffineRotate180NN");

        using Image<TPixel> img3 = canvas.Clone();
        img3[0, 0] = marker;

        img3.Mutate(c => c.Transform(new AffineTransformBuilder().AppendRotationDegrees(180)));

        img3.DebugSave(provider, "AffineRotate180Bicubic");

        ImageComparer.Exact.VerifySimilarity(img, img2);
        ImageComparer.Exact.VerifySimilarity(img, img3);
    }

    /// <summary>
    /// Checks that both transforms select the same nearest pixels as Resize on a matching grid.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="provider">The source image provider.</param>
    [Theory]
    [WithTestPatternImages(96, 48, PixelTypes.Rgba32)]
    public void Transform_NearestDownscaleMatchesResize<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        Rectangle source = new(0, 24, 64, 24);
        Size size = new(60, 24);
        Matrix3x2 matrix = Matrix3x2.CreateScale(15F / 16F, 1F) * Matrix3x2.CreateTranslation(0F, -source.Y);
        IResampler sampler = KnownResamplers.NearestNeighbor;

        // At this scale, the center of output column 7 falls on source edge 8.
        using Image<TPixel> expected = image.Clone(c => c.Crop(source).Resize(size, sampler, compand: false));
        using Image<TPixel> affine = image.Clone(c => c.Transform(source, matrix, size, sampler));
        using Image<TPixel> projective = image.Clone(c => c.Transform(source, new Matrix4x4(matrix), size, sampler));

        ImageComparer.Exact.VerifySimilarity(expected, affine);
        ImageComparer.Exact.VerifySimilarity(expected, projective);
    }

    /// <summary>
    /// Checks that clipping the destination leaves the nearest sample positions unchanged.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="provider">The source image provider.</param>
    [Theory]
    [WithTestPatternImages(96, 48, PixelTypes.Rgba32)]
    public void Transform_ClippedNearestDownscaleMatchesResize<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        Rectangle source = new(0, 24, 64, 24);
        Size size = new(60, 24);
        Size clippedSize = new(59, 24);
        Matrix3x2 matrix = Matrix3x2.CreateScale(15F / 16F, 1F) * Matrix3x2.CreateTranslation(0F, -source.Y);
        IResampler sampler = KnownResamplers.NearestNeighbor;

        using Image<TPixel> expected = image.Clone(c => c.Crop(source)
            .Resize(size, sampler, compand: false)
            .Crop(clippedSize.Width, clippedSize.Height));
        using Image<TPixel> actual = image.Clone(c => c.Transform(source, matrix, clippedSize, sampler));

        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    /// <summary>
    /// Checks that a nearest-neighbor tie selects the right pixel when the mapped width is fractional.
    /// </summary>
    [Fact]
    public void Transform_NearestFractionalWidthSelectsRightPixel()
    {
        using Image<Rgba32> image = new(96, 48);
        image[7, 24] = new Rgba32(255, 0, 0);
        image[8, 24] = new Rgba32(0, 0, 255);

        // The scale maps the source width to 24.375. The center of output column 7 maps to source edge 8.
        Rectangle source = new(0, 24, 26, 24);
        Size size = new(25, 24);
        Matrix3x2 matrix = Matrix3x2.CreateScale(15F / 16F, 1F) * Matrix3x2.CreateTranslation(0F, -source.Y);

        using Image<Rgba32> actual = image.Clone(c => c.Transform(source, matrix, size, KnownResamplers.NearestNeighbor));
        Assert.Equal(image[8, 24], actual[7, 0]);
    }

    /// <summary>
    /// Checks that a source position just left of a pixel edge selects the left pixel.
    /// </summary>
    [Fact]
    public void Transform_NearestTranslationJustPastHalfPixelSelectsLeftPixel()
    {
        using Image<Rgba32> image = new(2, 1);
        image[0, 0] = new Rgba32(255, 0, 0);
        image[1, 0] = new Rgba32(0, 0, 255);

        // The center of output column 1 maps to just below source x = 1.
        Matrix3x2 matrix = Matrix3x2.CreateTranslation(MathF.BitIncrement(0.5F), 0F);
        using Image<Rgba32> actual = image.Clone(c => c.Transform(image.Bounds, matrix, image.Size, KnownResamplers.NearestNeighbor));

        Assert.Equal(image[0, 0], actual[1, 0]);
    }

    /// <summary>
    /// Checks that clipping the source rectangle leaves an interior nearest sample unchanged.
    /// </summary>
    /// <param name="sourceWidth">The width of the source rectangle.</param>
    [Theory]
    [InlineData(10)]
    [InlineData(9)]
    public void Transform_NearestSourceClipKeepsInteriorSample(int sourceWidth)
    {
        using Image<Rgba32> image = new(10, 1);
        image[4, 0] = new Rgba32(255, 0, 0);
        image[5, 0] = new Rgba32(0, 0, 255);

        // The stored scale is slightly greater than 0.1. The center of output column 1 maps to just below source x = 5.
        Rectangle source = new(0, 0, sourceWidth, 1);
        Size size = new(3, 2);
        Matrix3x2 matrix = new(0.1F, 0.125F, 0F, 1F, 1F, 0F);
        using Image<Rgba32> actual = image.Clone(c => c.Transform(source, matrix, size, KnownResamplers.NearestNeighbor));

        Assert.Equal(image[4, 0], actual[1, 1]);
    }

    /// <summary>
    /// Checks that the working buffer hint limits the scratch allocation for a rotated downscale.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="provider">The source image provider.</param>
    [Theory]
    [WithTestPatternImages(96, 96, PixelTypes.Rgba32)]
    public void Transform_RotatedDownscaleLimitsWorkingBuffer<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        AffineTransformBuilder builder = new AffineTransformBuilder()
            .AppendRotationDegrees(50F)
            .AppendScale(new SizeF(0.8F, 0.8F));

        // This hint leaves space for only part of the output row after the filter weights.
        const int workingBufferSize = 512;
        TestMemoryAllocator allocator = new();
        allocator.EnableNonThreadSafeLogging();
        Configuration configuration = new()
        {
            MemoryAllocator = allocator,
            MaxDegreeOfParallelism = 1,
            WorkingBufferSizeHintInBytes = workingBufferSize
        };

        using Image<TPixel> expected = image.Clone(c => c.Transform(builder, KnownResamplers.Bicubic));
        using Image<TPixel> actual = image.Clone(configuration, c => c.Transform(builder, KnownResamplers.Bicubic));

        ImageComparer.Exact.VerifySimilarity(expected, actual);
        TestMemoryAllocator.AllocationRequest scratch = Assert.Single(allocator.AllocationLog, x => x.ElementType == typeof(Vector4));
        Assert.InRange(scratch.LengthInBytes, 1, workingBufferSize);
    }

    /// <summary>
    /// Checks that each transform uses the resize filter on a matching grid.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="provider">The source image provider.</param>
    /// <param name="useProjectiveMatrix">Whether to use the projective transform overload.</param>
    [Theory]
    [WithTestPatternImages(96, 48, PixelTypes.Rgba32, false)]
    [WithTestPatternImages(96, 48, PixelTypes.Rgba32, true)]
    public void Transform_SplineDownscaleMatchesResize<TPixel>(TestImageProvider<TPixel> provider, bool useProjectiveMatrix)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        Rectangle source = new(48, 0, 48, 24);
        Size size = new(24, 12);
        Matrix3x2 matrix = Matrix3x2.CreateScale(0.5F) * Matrix3x2.CreateTranslation(-24F, 0F);
        IResampler sampler = KnownResamplers.Spline;
        TestMemoryAllocator allocator = new();
        allocator.EnableNonThreadSafeLogging();
        Configuration configuration = new() { MemoryAllocator = allocator, MaxDegreeOfParallelism = 1 };

        using Image<TPixel> expected = image.Clone(c => c.Crop(source).Resize(size, sampler, compand: false));
        using Image<TPixel> actual = useProjectiveMatrix
            ? image.Clone(configuration, c => c.Transform(source, new Matrix4x4(matrix), size, sampler))
            : image.Clone(configuration, c => c.Transform(source, matrix, size, sampler));

        ImageComparer.Exact.VerifySimilarity(expected, actual);
        Assert.Contains(allocator.AllocationLog, x => x.ElementType == typeof(float));
    }

    /// <summary>
    /// Checks that clipping preserves the Box weights at the edge of the filter support.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="provider">The source image provider.</param>
    [Theory]
    [WithTestPatternImages(96, 48, PixelTypes.Rgba32)]
    public void Transform_ClippedBoxDownscaleMatchesResize<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        Rectangle source = new(0, 24, 13, 8);
        Size size = new(10, 8);
        Size clippedSize = new(9, 8);
        Matrix3x2 matrix = Matrix3x2.CreateScale(10F / 13F, 1F) * Matrix3x2.CreateTranslation(0F, -source.Y);
        IResampler sampler = KnownResamplers.Box;

        // At output column 4, the filter includes source column 6 at the end of its support.
        using Image<TPixel> expected = image.Clone(c => c.Crop(source)
            .Resize(size, sampler, compand: false)
            .Crop(clippedSize.Width, clippedSize.Height));
        using Image<TPixel> actual = image.Clone(c => c.Transform(source, matrix, clippedSize, sampler));

        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    /// <summary>
    /// Checks that a worker allocation failure releases its buffers and preserves the Box output.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="provider">The source image provider.</param>
    [Theory]
    [WithTestPatternImages(96, 48, PixelTypes.Rgba32)]
    public void Transform_BoxAllocationFailurePreservesOutput<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        Rectangle source = new(0, 24, 13, 8);
        Size size = new(10, 8);
        Matrix3x2 matrix = Matrix3x2.CreateScale(10F / 13F, 1F) * Matrix3x2.CreateTranslation(0F, -source.Y);
        IResampler sampler = KnownResamplers.Box;
        using Image<TPixel> expected = image.Clone(c => c.Crop(source).Resize(size, sampler, compand: false));

        TestMemoryAllocator allocator = new();
        allocator.EnableNonThreadSafeLogging();
        Configuration configuration = new() { MemoryAllocator = allocator, MaxDegreeOfParallelism = 1 };
        using Image<TPixel> cached = image.Clone(configuration, c => c.Transform(source, matrix, size, sampler));
        ImageComparer.Exact.VerifySimilarity(expected, cached);

        // Fail the last worker allocation, after the maps and earlier worker buffers exist.
        int failureAttempt = allocator.AllocationLog.Last(x => x.ElementType == typeof(Vector4)).AllocationId;
        TestMemoryAllocator failingAllocator = new() { FailAtAllocation = failureAttempt };
        failingAllocator.EnableNonThreadSafeLogging();
        Configuration failingConfiguration = new() { MemoryAllocator = failingAllocator, MaxDegreeOfParallelism = 1 };

        using (Image<TPixel> actual = image.Clone(failingConfiguration, c => c.Transform(source, matrix, size, sampler)))
        {
            ImageComparer.Exact.VerifySimilarity(expected, actual);
        }

        Assert.True(failingAllocator.AllocationAttemptCount >= failureAttempt);
        Assert.Equal(0, failingAllocator.LiveBufferBytes);
    }

    /// <summary>
    /// Checks that a filtered transform preserves colors on one-pixel-tall and one-pixel-wide images.
    /// </summary>
    /// <param name="width">The source width.</param>
    /// <param name="height">The source height.</param>
    /// <param name="samplerName">The name of the resampler.</param>
    [Theory]
    [InlineData(2, 1, nameof(KnownResamplers.Bicubic))]
    [InlineData(1, 2, nameof(KnownResamplers.Bicubic))]
    [InlineData(2, 1, nameof(KnownResamplers.Triangle))]
    [InlineData(1, 1, nameof(KnownResamplers.Bicubic))]
    public void Transform_SinglePixelAxisMatchesResize(int width, int height, string samplerName)
    {
        using Image<Rgba32> source = new(width, height);
        source[0, 0] = new Rgba32(255, 0, 0, 255);
        if (width > 1)
        {
            source[1, 0] = new Rgba32(0, 0, 255, 255);
        }
        else if (height > 1)
        {
            source[0, 1] = new Rgba32(0, 0, 255, 255);
        }

        Size targetSize = new(20, 20);
        Matrix3x2 matrix = Matrix3x2.CreateScale(targetSize.Width / (float)width, targetSize.Height / (float)height);
        IResampler sampler = GetResampler(samplerName);

        using Image<Rgba32> expected = source.Clone(c => c.Resize(targetSize, sampler, false));
        using Image<Rgba32> affine = source.Clone(c => c.Transform(source.Bounds, matrix, targetSize, sampler));
        using Image<Rgba32> projective = source.Clone(c => c.Transform(source.Bounds, new Matrix4x4(matrix), targetSize, sampler));

        ImageComparer.Tolerant(0F, ushort.MaxValue / byte.MaxValue).VerifySimilarity(expected, affine);
        ImageComparer.Tolerant(0F, ushort.MaxValue / byte.MaxValue).VerifySimilarity(expected, projective);
    }

    public static readonly TheoryData<BorderWrappingMode, BorderWrappingMode, string> BorderWrappingTestData =
        new()
        {
            { BorderWrappingMode.None, BorderWrappingMode.None, nameof(KnownResamplers.Bicubic) },
            { BorderWrappingMode.Repeat, BorderWrappingMode.Repeat, nameof(KnownResamplers.Bicubic) },
            { BorderWrappingMode.Wrap, BorderWrappingMode.Wrap, nameof(KnownResamplers.Bicubic) },
            { BorderWrappingMode.Mirror, BorderWrappingMode.Mirror, nameof(KnownResamplers.Bicubic) },
            { BorderWrappingMode.Bounce, BorderWrappingMode.Bounce, nameof(KnownResamplers.Bicubic) },
            { BorderWrappingMode.Repeat, BorderWrappingMode.None, nameof(KnownResamplers.Bicubic) },
            { BorderWrappingMode.Wrap, BorderWrappingMode.Mirror, nameof(KnownResamplers.Bicubic) },
            { BorderWrappingMode.Repeat, BorderWrappingMode.Repeat, nameof(KnownResamplers.NearestNeighbor) },
            { BorderWrappingMode.Wrap, BorderWrappingMode.Wrap, nameof(KnownResamplers.NearestNeighbor) },
            { BorderWrappingMode.Mirror, BorderWrappingMode.Mirror, nameof(KnownResamplers.NearestNeighbor) },
            { BorderWrappingMode.Bounce, BorderWrappingMode.Bounce, nameof(KnownResamplers.NearestNeighbor) },
            { BorderWrappingMode.Repeat, BorderWrappingMode.Repeat, nameof(KnownResamplers.Triangle) },
        };

    /// <summary>
    /// Compares affine transforms with border wrapping against reference images.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="provider">The source image provider.</param>
    /// <param name="modeX">The horizontal border wrapping mode.</param>
    /// <param name="modeY">The vertical border wrapping mode.</param>
    /// <param name="samplerName">The name of the resampler.</param>
    [Theory]
    [WithTestPatternImages(nameof(BorderWrappingTestData), 64, 48, PixelTypes.Rgba32)]
    public void Transform_BorderWrapping<TPixel>(
        TestImageProvider<TPixel> provider,
        BorderWrappingMode modeX,
        BorderWrappingMode modeY,
        string samplerName)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        IResampler sampler = GetResampler(samplerName);
        AffineTransformBuilder builder = new AffineTransformBuilder()
            .AppendRotationDegrees(25F)
            .AppendTranslation(new PointF(20F, 15F));

        FormattableString testOutputDetails = $"{modeX}_{modeY}_{samplerName}";
        image.Mutate(c => c.Transform(builder, sampler, modeX, modeY));
        image.DebugSave(provider, testOutputDetails);
        image.CompareToReferenceOutput(ValidatorComparer, provider, testOutputDetails);
    }

    /// <summary>
    /// Checks that an identity matrix expands wrapped borders when the destination exceeds the source bounds.
    /// </summary>
    /// <param name="samplerName">The name of the resampler.</param>
    [Theory]
    [InlineData(nameof(KnownResamplers.NearestNeighbor))]
    [InlineData(nameof(KnownResamplers.Triangle))]
    [InlineData(nameof(KnownResamplers.Bicubic))]
    public void Transform_IdentityWithLargerDestination_AppliesBorderWrapping(string samplerName)
    {
        using Image<Rgba32> source = new(4, 3);
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                source[x, y] = new Rgba32((byte)(50 * x), (byte)(80 * y), 200, 255);
            }
        }

        IResampler sampler = GetResampler(samplerName);
        using Image<Rgba32> wrapped = source.Clone(
            c => c.Transform(
                source.Bounds,
                Matrix3x2.Identity,
                new Size(8, 6),
                sampler,
                BorderWrappingMode.Wrap,
                BorderWrappingMode.Wrap));

        for (int y = 0; y < wrapped.Height; y++)
        {
            for (int x = 0; x < wrapped.Width; x++)
            {
                Assert.Equal(source[x % source.Width, y % source.Height], wrapped[x, y]);
            }
        }
    }

    /// <summary>
    /// Checks that Repeat border wrapping preserves a solid opaque color across fractional translation, rotation, and skew.
    /// </summary>
    /// <param name="samplerName">The name of the resampler.</param>
    [Theory]
    [InlineData(nameof(KnownResamplers.Triangle))]
    [InlineData(nameof(KnownResamplers.Bicubic))]
    [InlineData(nameof(KnownResamplers.NearestNeighbor))]
    public void Transform_RepeatSolidColor_HasNoTransparentBorderEdges(string samplerName)
    {
        Rgba32 solid = new(180, 90, 45, 255);
        using Image<Rgba32> source = new(12, 8, solid);
        IResampler sampler = GetResampler(samplerName);

        Matrix3x2[] matrices =
        [
            Matrix3x2.CreateTranslation(0.75F, 0.25F),
            Matrix3x2.CreateScale(40F / 12F, 40F / 12F) * Matrix3x2.CreateTranslation(0F, 16F + (2F / 3F)),
            Matrix3x2.CreateRotation(0.3F, new Vector2(6F, 4F)) * Matrix3x2.CreateTranslation(4F, 4F),
            Matrix3x2.CreateSkew(-0.35F, 0F) * Matrix3x2.CreateTranslation(6F, 2F)
        ];

        foreach (Matrix3x2 matrix in matrices)
        {
            using Image<Rgba32> actual = source.Clone(
                c => c.Transform(
                    source.Bounds,
                    matrix,
                    new Size(44, 44),
                    sampler,
                    BorderWrappingMode.Repeat,
                    BorderWrappingMode.Repeat));

            for (int y = 0; y < actual.Height; y++)
            {
                for (int x = 0; x < actual.Width; x++)
                {
                    Assert.Equal(solid, actual[x, y]);
                }
            }
        }
    }

    /// <summary>
    /// Checks that two repeats of a 2.5-pixel region move a sample by exactly five columns.
    /// </summary>
    [Fact]
    public void Transform_FractionalRepeatPreservesPeriod()
    {
        using Image<Rgba32> source = new(3, 1);
        source[1, 0] = new Rgba32(255, 0, 0);

        // The first and sixth centers map to x = 1 and x = 6.
        // Both positions lie on the left edge of the second source pixel.
        RectangleF region = new(0.2F, 0, 2.5F, 1);
        Matrix3x2 shift = Matrix3x2.CreateTranslation(-0.5F, 0);
        using Image<Rgba32> actual = source.Clone(c => c.Transform(
            region,
            shift,
            new Size(6, 1),
            KnownResamplers.NearestNeighbor,
            BorderWrappingMode.Wrap,
            BorderWrappingMode.Repeat));

        Assert.Equal(source[1, 0], actual[0, 0]);
        Assert.Equal(source[1, 0], actual[5, 0]);
    }

    /// <summary>
    /// Checks that a reflected coordinate just below zero still selects the first pixel.
    /// </summary>
    [Fact]
    public void Transform_MirrorAtLeftEdgeSelectsFirstPixel()
    {
        using Image<Rgba32> source = new(2, 1);
        source[0, 0] = new Rgba32(255, 0, 0);

        // The destination center maps to x = -5e-17. Adding a full mirror
        // period to this value rounds the result to the end of the period.
        Matrix3x2 scale = Matrix3x2.CreateScale(-1E16F, 1F);
        using Image<Rgba32> actual = source.Clone(c => c.Transform(
            source.Bounds,
            scale,
            new Size(1, 1),
            KnownResamplers.NearestNeighbor,
            BorderWrappingMode.Mirror,
            BorderWrappingMode.Repeat));

        Assert.Equal(source[0, 0], actual[0, 0]);
    }

    /// <summary>
    /// Checks that a filter can read both ends of a cropped row when only the join is visible.
    /// </summary>
    [Fact]
    public void Transform_FractionalRepeatFiltersBothEndsOfTheRow()
    {
        using Image<Rgba32> source = new(11, 1);
        source[0, 0] = new Rgba32(240, 0, 0);
        source[10, 0] = new Rgba32(0, 0, 240);

        // The two end pixels each contribute a quarter pixel to the tile.
        // The destination center lies exactly where these equal parts meet.
        RectangleF region = new(0.75F, 0, 9.5F, 1);
        Matrix3x2 shift = Matrix3x2.CreateTranslation(-0.25F, 0);
        using Image<Rgba32> actual = source.Clone(c => c.Transform(
            region,
            shift,
            new Size(1, 1),
            KnownResamplers.Triangle,
            BorderWrappingMode.Wrap,
            BorderWrappingMode.Repeat));

        Assert.Equal(new Rgba32(120, 0, 120), actual[0, 0]);
    }

    /// <summary>
    /// Checks that filtered Wrap blends opposite edges across the seam and Repeat holds the border pixel value.
    /// </summary>
    [Fact]
    public void Transform_TriangleFilteredWrapping_BlendsEdgesAccordingToMode()
    {
        Rgba32 red = new(255, 0, 0, 255);
        Rgba32 blue = new(0, 0, 255, 255);
        using Image<Rgba32> source = new(4, 2);
        for (int y = 0; y < source.Height; y++)
        {
            source[0, y] = red;
            source[1, y] = red;
            source[2, y] = blue;
            source[3, y] = blue;
        }

        // Shift right by 0.5 px: destination pixel x = 0 has center at source edge x = 0.0 (pixel center -0.5),
        // halfway between source sample -1 and source sample 0.
        Matrix3x2 shift = Matrix3x2.CreateTranslation(0.5F, 0F);

        using Image<Rgba32> wrapped = source.Clone(
            c => c.Transform(source.Bounds, shift, source.Size, KnownResamplers.Triangle, BorderWrappingMode.Wrap, BorderWrappingMode.Repeat));

        using Image<Rgba32> repeated = source.Clone(
            c => c.Transform(source.Bounds, shift, source.Size, KnownResamplers.Triangle, BorderWrappingMode.Repeat, BorderWrappingMode.Repeat));

        using Image<Rgba32> mixed = source.Clone(
            c => c.Transform(
                source.Bounds,
                Matrix3x2.CreateTranslation(0.75F, 2F),
                new Size(4, 4),
                KnownResamplers.Triangle,
                BorderWrappingMode.Repeat,
                BorderWrappingMode.None));

        // Wrap blends pixel 3 (blue) and pixel 0 (red) equally at x = 0.
        Assert.InRange(wrapped[0, 0].R, 127, 128);
        Assert.InRange(wrapped[0, 0].B, 127, 128);
        Assert.Equal(255, wrapped[0, 0].A);

        // Repeat clamps sample -1 to pixel 0 (red), keeping x = 0 pure red.
        Assert.Equal(red, repeated[0, 0]);

        // Mixed (Repeat X, None Y) keeps opaque clamped X rows inside Y=[2..3] and transparent outside Y=[0..1].
        Assert.Equal(default, mixed[0, 0]);
        Assert.Equal(default, mixed[0, 1]);
        Assert.Equal(red, mixed[0, 2]);
        Assert.Equal(red, mixed[0, 3]);
    }

    /// <summary>
    /// Checks that downscaling with Repeat or Wrap wraps filter taps instead of taking the clipped resize shortcut.
    /// </summary>
    [Fact]
    public void Transform_DownscaleWithBorderWrapping_WrapsFilterTaps()
    {
        Rgba32 black = new(0, 0, 0, 255);
        Rgba32 white = new(255, 255, 255, 255);
        using Image<Rgba32> source = new(4, 1);
        source[0, 0] = black;
        source[1, 0] = white;
        source[2, 0] = white;
        source[3, 0] = black;

        Matrix3x2 halfScale = Matrix3x2.CreateScale(0.5F, 1F);

        using Image<Rgba32> none = source.Clone(
            c => c.Transform(source.Bounds, halfScale, new Size(2, 1), KnownResamplers.Triangle, BorderWrappingMode.None, BorderWrappingMode.None));

        using Image<Rgba32> repeat = source.Clone(
            c => c.Transform(source.Bounds, halfScale, new Size(2, 1), KnownResamplers.Triangle, BorderWrappingMode.Repeat, BorderWrappingMode.Repeat));

        // For 4 -> 2 with Triangle (scale 2, radius 2), pixel 0 has center 0.5 and taps [-1, 0, 1, 2]
        // with weights [0.25, 0.75, 0.75, 0.25].
        // None drops tap -1 -> (0.75 + 0.25) / 1.75 white = 146.
        // Repeat clamps tap -1 to pixel 0 (black) -> (0.75 + 0.25) / 2.0 white = 128.
        Assert.InRange(none[0, 0].R, 145, 147);
        Assert.InRange(repeat[0, 0].R, 127, 128);
    }

    /// <summary>
    /// Checks that a translation larger than the precision of the projected
    /// coordinate still uses the correct position inside a repeated tile.
    /// </summary>
    [Fact]
    public void Transform_LargeTranslationPreservesRepeatRemainder()
    {
        using Image<Rgba32> source = new(3, 1, new Rgba32(0, 0, 0));
        source[1, 0] = new Rgba32(240, 0, 0);

        // Two to the sixtieth has remainder one when divided by three.
        // At this magnitude a double cannot retain the half-pixel offset.
        Matrix3x2 translation = Matrix3x2.CreateTranslation(-MathF.ScaleB(1F, 60), 0);
        using Image<Rgba32> actual = source.Clone(c => c.Transform(
            source.Bounds,
            translation,
            new Size(1, 1),
            KnownResamplers.Triangle,
            BorderWrappingMode.Wrap,
            BorderWrappingMode.Repeat));

        Assert.Equal(new Rgba32(120, 0, 0), actual[0, 0]);
    }

    /// <summary>
    /// Checks that a filter can read its last tap when its radius rounds
    /// the right endpoint up to a whole pixel.
    /// </summary>
    [Fact]
    public void Transform_FractionalCropIncludesLastBicubicSample()
    {
        Rgba32 red = new(255, 0, 0);
        using Image<Rgba32> source = new(4, 1, red);
        using Image<Rgba32> result = source.Clone(c => c.Transform(
            new RectangleF(0.25F, 0, 3.75F, 1),
            Matrix3x2.CreateTranslation(-0.9999998807907104F, 0),
            new Size(1, 1),
            KnownResamplers.Bicubic,
            BorderWrappingMode.None,
            BorderWrappingMode.Repeat));

        Assert.Equal(red, result[0, 0]);
    }

    /// <summary>
    /// Checks that filtering both sides of a fractional repeat gives the same
    /// pixels with and without space for a converted source region.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <param name="provider">The source image provider.</param>
    /// <param name="samplerName">The filter to apply.</param>
    [Theory]
    [WithTestPatternImages(765, 507, PixelTypes.Rgba32, nameof(KnownResamplers.Triangle))]
    [WithTestPatternImages(765, 507, PixelTypes.Rgba32, nameof(KnownResamplers.Bicubic))]
    [WithTestPatternImages(765, 507, PixelTypes.Rgba32, nameof(KnownResamplers.Lanczos3))]
    public void Transform_FractionalRepeatMatchesDirectSampling<TPixel>(TestImageProvider<TPixel> provider, string samplerName)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> source = provider.GetImage();
        Configuration direct = source.Configuration.Clone();
        direct.WorkingBufferSizeHintInBytes = 256;
        IResampler sampler = GetResampler(samplerName);
        RectangleF region = new(0.25F, 0, 764.5F, 507);
        Size size = new(512, 128);

        // The join moves across the first strip. The next strips lie entirely
        // in the second tile. Both sides must keep their original filter weights.
        Matrix3x2 inverse = new(0.7F, 0.04F, -0.08F, 0.72F, 718.1875F, 100.375F);
        Matrix3x2.Invert(inverse, out Matrix3x2 affine);
        Matrix4x4 inversePerspective = new(inverse) { M14 = 1F / 4096F };
        Matrix4x4.Invert(inversePerspective, out Matrix4x4 perspective);

        void ApplyAffine(IImageProcessingContext c)
            => c.Transform(region, affine, size, sampler, BorderWrappingMode.Wrap, BorderWrappingMode.Repeat);

        void ApplyPerspective(IImageProcessingContext c)
            => c.Transform(region, perspective, size, sampler, BorderWrappingMode.Wrap, BorderWrappingMode.Repeat);

        using Image<TPixel> affineExpected = source.Clone(direct, ApplyAffine);
        using Image<TPixel> affineActual = source.Clone(ApplyAffine);
        ImageComparer.Exact.VerifySimilarity(affineExpected, affineActual);

        using Image<TPixel> perspectiveExpected = source.Clone(direct, ApplyPerspective);
        using Image<TPixel> perspectiveActual = source.Clone(ApplyPerspective);
        ImageComparer.Exact.VerifySimilarity(perspectiveExpected, perspectiveActual);
    }

    /// <summary>
    /// Checks that pre-converted strip sampling and direct sampling produce identical results for every wrapping mode,
    /// including on a discontiguous source buffer.
    /// </summary>
    /// <param name="mode">The border wrapping mode.</param>
    /// <param name="samplerName">The name of the resampler.</param>
    [Theory]
    [InlineData(BorderWrappingMode.None, nameof(KnownResamplers.Bicubic))]
    [InlineData(BorderWrappingMode.Repeat, nameof(KnownResamplers.Bicubic))]
    [InlineData(BorderWrappingMode.Wrap, nameof(KnownResamplers.Bicubic))]
    [InlineData(BorderWrappingMode.Mirror, nameof(KnownResamplers.Bicubic))]
    [InlineData(BorderWrappingMode.Bounce, nameof(KnownResamplers.Bicubic))]
    [InlineData(BorderWrappingMode.Repeat, nameof(KnownResamplers.Triangle))]
    [InlineData(BorderWrappingMode.Mirror, nameof(KnownResamplers.Triangle))]
    [InlineData(BorderWrappingMode.Bounce, nameof(KnownResamplers.Triangle))]
    public void Transform_BorderWrapping_RegionAndDirectPathsMatch(BorderWrappingMode mode, string samplerName)
    {
        using Image<Rgba32> source = new(16, 12);
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                source[x, y] = new Rgba32((byte)(x * 16), (byte)(y * 20), (byte)((x + y) * 9), 255);
            }
        }

        IResampler sampler = GetResampler(samplerName);
        Matrix3x2 matrix = Matrix3x2.CreateRotation(0.25F, new Vector2(8F, 6F)) * Matrix3x2.CreateTranslation(3.3F, -2.7F);
        Size targetSize = new(24, 20);

        using Image<Rgba32> regionPath = source.Clone(c => c.Transform(source.Bounds, matrix, targetSize, sampler, mode, mode));

        // Force SampleDirect by leaving too little scratch buffer for pre-converted strip regions.
        Configuration directConfiguration = new() { WorkingBufferSizeHintInBytes = 256, MaxDegreeOfParallelism = 1 };
        using Image<Rgba32> directPath = source.Clone(
            directConfiguration,
            c => c.Transform(source.Bounds, matrix, targetSize, sampler, mode, mode));

        // Force a segmented (discontiguous) source buffer so segmented direct reads are verified too.
        Configuration segmentedConfiguration = new()
        {
            MemoryAllocator = new TestMemoryAllocator { BufferCapacityInBytes = 128 },
            WorkingBufferSizeHintInBytes = 256,
            MaxDegreeOfParallelism = 1
        };

        using Image<Rgba32> segmentedSource = new(segmentedConfiguration, source.Width, source.Height);
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                segmentedSource[x, y] = source[x, y];
            }
        }

        using Image<Rgba32> segmentedPath = segmentedSource.Clone(
            segmentedConfiguration,
            c => c.Transform(segmentedSource.Bounds, matrix, targetSize, sampler, mode, mode));

        ImageComparer.Exact.VerifySimilarity(regionPath, directPath);
        ImageComparer.Exact.VerifySimilarity(regionPath, segmentedPath);
    }

    /// <summary>
    /// Checks that one-pixel images handle Bounce and all other border wrapping modes without errors.
    /// </summary>
    /// <param name="mode">The border wrapping mode.</param>
    [Theory]
    [InlineData(BorderWrappingMode.Repeat)]
    [InlineData(BorderWrappingMode.Wrap)]
    [InlineData(BorderWrappingMode.Mirror)]
    [InlineData(BorderWrappingMode.Bounce)]
    public void Transform_SinglePixelImage_AllWrapModesPreserveColor(BorderWrappingMode mode)
    {
        Rgba32 color = new(64, 192, 128, 255);
        using Image<Rgba32> source = new(1, 1, color);
        Matrix3x2 matrix = Matrix3x2.CreateTranslation(2.25F, 1.75F);

        foreach (IResampler sampler in new IResampler[] { KnownResamplers.NearestNeighbor, KnownResamplers.Triangle, KnownResamplers.Bicubic })
        {
            using Image<Rgba32> actual = source.Clone(
                c => c.Transform(source.Bounds, matrix, new Size(6, 5), sampler, mode, mode));

            for (int y = 0; y < actual.Height; y++)
            {
                for (int x = 0; x < actual.Width; x++)
                {
                    Assert.Equal(color, actual[x, y]);
                }
            }
        }
    }

    private static IResampler GetResampler(string name)
    {
        PropertyInfo property = typeof(KnownResamplers).GetTypeInfo().GetProperty(name)
                                ?? throw new InvalidOperationException($"No resampler named {name}");

        return (IResampler)property.GetValue(null);
    }

    private static void VerifyAllPixelsAreWhiteOrTransparent<TPixel>(Image<TPixel> image)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Assert.True(image.Frames.RootFrame.DangerousTryGetSinglePixelMemory(out Memory<TPixel> data));
        Rgb24 white = new(255, 255, 255);
        foreach (TPixel pixel in data.Span)
        {
            Rgba32 rgba = PixelOperations<TPixel>.Instance.To<Rgba32>(image.Configuration, pixel);
            if (rgba.A == 0)
            {
                continue;
            }

            Assert.Equal(white, new Rgb24(rgba.R, rgba.G, rgba.B));
        }
    }

    private void PrintMatrix(Matrix3x2 a)
    {
        string s = $"{a.M11:F10},{a.M12:F10},{a.M21:F10},{a.M22:F10},{a.M31:F10},{a.M32:F10}";
        this.output.WriteLine(s);
    }
}
