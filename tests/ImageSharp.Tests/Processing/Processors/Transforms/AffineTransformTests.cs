// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Reflection;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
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
            Rgba32 rgba = pixel.ToRgba32();
            if (rgba.A == 0)
            {
                continue;
            }

            Assert.Equal(white, rgba.Rgb);
        }
    }

    private void PrintMatrix(Matrix3x2 a)
    {
        string s = $"{a.M11:F10},{a.M12:F10},{a.M21:F10},{a.M22:F10},{a.M31:F10},{a.M32:F10}";
        this.output.WriteLine(s);
    }
}
