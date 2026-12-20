// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Reflection;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Convolution;
using SixLabors.ImageSharp.Processing.Processors.Transforms;
using SixLabors.ImageSharp.Tests.Memory;
using SixLabors.ImageSharp.Tests.TestUtilities;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;

// ReSharper disable InconsistentNaming
namespace SixLabors.ImageSharp.Tests.Processing.Processors.Transforms;

[Trait("Category", "Processors")]
public class ProjectiveTransformTests
{
    private static readonly ImageComparer ValidatorComparer = ImageComparer.TolerantPercentage(0.03f, 3);
    private static readonly ImageComparer TolerantComparer = ImageComparer.TolerantPercentage(0.5f, 3);

    private ITestOutputHelper Output { get; }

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

    public static readonly TheoryData<TaperSide, TaperCorner> TaperMatrixData = new()
    {
        { TaperSide.Bottom, TaperCorner.Both },
        { TaperSide.Bottom, TaperCorner.LeftOrTop },
        { TaperSide.Bottom, TaperCorner.RightOrBottom },
        { TaperSide.Top, TaperCorner.Both },
        { TaperSide.Top, TaperCorner.LeftOrTop },
        { TaperSide.Top, TaperCorner.RightOrBottom },
        { TaperSide.Left, TaperCorner.Both },
        { TaperSide.Left, TaperCorner.LeftOrTop },
        { TaperSide.Left, TaperCorner.RightOrBottom },
        { TaperSide.Right, TaperCorner.Both },
        { TaperSide.Right, TaperCorner.LeftOrTop },
        { TaperSide.Right, TaperCorner.RightOrBottom },
    };

    public static readonly TheoryData<PointF, PointF, PointF, PointF> QuadDistortionData = new()
    {
        { new PointF(0, 0), new PointF(150, 0), new PointF(150, 150), new PointF(0, 150) }, // source == destination
        { new PointF(25, 50), new PointF(210, 25), new PointF(140, 210), new PointF(15, 125) }, // Distortion
        { new PointF(-50, -50), new PointF(200, -50), new PointF(200, 200), new PointF(-50, 200) }, // Scaling
        { new PointF(150, 0), new PointF(150, 150), new PointF(0, 150), new PointF(0, 0) }, // Rotation
    };

    public ProjectiveTransformTests(ITestOutputHelper output) => this.Output = output;

    [Theory]
    [WithTestPatternImages(nameof(ResamplerNames), 150, 150, PixelTypes.Rgba32)]
    public void Transform_WithSampler<TPixel>(TestImageProvider<TPixel> provider, string resamplerName)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        IResampler sampler = GetResampler(resamplerName);
        using Image<TPixel> image = provider.GetImage();
        ProjectiveTransformBuilder builder = new ProjectiveTransformBuilder()
            .AppendTaper(TaperSide.Right, TaperCorner.Both, .5F);

        image.Mutate(i => i.Transform(builder, sampler));

        image.DebugSave(provider, resamplerName);
        image.CompareToReferenceOutput(ValidatorComparer, provider, resamplerName);
    }

    [Theory]
    [WithSolidFilledImages(nameof(TaperMatrixData), 30, 30, nameof(Color.Red), PixelTypes.Rgba32)]
    public void Transform_WithTaperMatrix<TPixel>(TestImageProvider<TPixel> provider, TaperSide taperSide, TaperCorner taperCorner)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        ProjectiveTransformBuilder builder = new ProjectiveTransformBuilder()
            .AppendTaper(taperSide, taperCorner, .5F);

        image.Mutate(i => i.Transform(builder));

        FormattableString testOutputDetails = $"{taperSide}-{taperCorner}";
        image.DebugSave(provider, testOutputDetails);
        image.CompareFirstFrameToReferenceOutput(TolerantComparer, provider, testOutputDetails);
    }

    [Theory]
    [WithTestPatternImages(nameof(QuadDistortionData), 150, 150, PixelTypes.Rgba32)]
    public void Transform_WithQuadDistortion<TPixel>(TestImageProvider<TPixel> provider, PointF topLeft, PointF topRight, PointF bottomRight, PointF bottomLeft)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        ProjectiveTransformBuilder builder = new ProjectiveTransformBuilder()
            .AppendQuadDistortion(topLeft, topRight, bottomRight, bottomLeft);

        image.Mutate(i => i.Transform(builder));

        FormattableString testOutputDetails = $"{topLeft}-{topRight}-{bottomRight}-{bottomLeft}";
        image.DebugSave(provider, testOutputDetails);
        image.CompareFirstFrameToReferenceOutput(TolerantComparer, provider, testOutputDetails);
    }

    [Theory]
    [WithSolidFilledImages(100, 100, 0, 0, 255, PixelTypes.Rgba32)]
    public void RawTransformMatchesDocumentedExample<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Printing some extra output to help investigating rounding errors:
        this.Output.WriteLine($"Vector.IsHardwareAccelerated: {Vector.IsHardwareAccelerated}");

        // This test matches the output described in the example at
        // https://docs.microsoft.com/en-us/xamarin/xamarin-forms/user-interface/graphics/skiasharp/transforms/non-affine
        using Image<TPixel> image = provider.GetImage();
        Matrix4x4 matrix = Matrix4x4.Identity;
        matrix.M14 = 0.01F;

        ProjectiveTransformBuilder builder = new ProjectiveTransformBuilder()
            .AppendMatrix(matrix);

        image.Mutate(i => i.Transform(builder));

        image.DebugSave(provider);
        image.CompareToReferenceOutput(TolerantComparer, provider);
    }

    [Theory]
    [WithSolidFilledImages(290, 154, 0, 0, 255, PixelTypes.Rgba32)]
    public void PerspectiveTransformMatchesCSS<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // https://jsfiddle.net/dFrHS/545/
        // https://github.com/SixLabors/ImageSharp/issues/787
        using Image<TPixel> image = provider.GetImage();
#pragma warning disable SA1117 // Parameters should be on same line or separate lines
        Matrix4x4 matrix = new(
            0.260987f, -0.434909f, 0, -0.0022184f,
            0.373196f, 0.949882f, 0, -0.000312129f,
            0, 0, 1, 0,
            52, 165, 0, 1);
#pragma warning restore SA1117 // Parameters should be on same line or separate lines

        ProjectiveTransformBuilder builder = new ProjectiveTransformBuilder()
            .AppendMatrix(matrix);

        image.Mutate(i => i.Transform(builder));

        image.DebugSave(provider);
        image.CompareToReferenceOutput(TolerantComparer, provider);
    }

    [Fact]
    public void Issue1911()
    {
        using Image<Rgba32> image = new(100, 100);
        image.Mutate(x => x = x.Transform(new Rectangle(0, 0, 99, 100), Matrix4x4.Identity, new Size(99, 100), KnownResamplers.Lanczos2));

        Assert.Equal(99, image.Width);
        Assert.Equal(100, image.Height);
    }

    [Theory]
    [WithTestPatternImages(100, 100, PixelTypes.Rgba32)]
    public void Identity<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();

        Matrix4x4 m = Matrix4x4.Identity;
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

        Matrix4x4 m = Matrix4x4.CreateRotationX(radians, new Vector3(50, 50, 1F)) * Matrix4x4.CreateRotationY(radians, new Vector3(50, 50, 1F));
        Rectangle r = new(25, 25, 50, 50);
        image.Mutate(x => x.Transform(r, m, new Size(100, 100), KnownResamplers.Bicubic));
        image.DebugSave(provider, testOutputDetails: radians);
        image.CompareToReferenceOutput(ValidatorComparer, provider, testOutputDetails: radians);
    }

    [Fact]
    public void TransformRotationDoesNotOffset()
    {
        Rgba32 background = Color.DimGray.ToPixel<Rgba32>();
        Rgba32 marker = Color.Aqua.ToPixel<Rgba32>();

        using Image<Rgba32> img = new(100, 100, background);
        img[0, 0] = marker;

        img.Mutate(c => c.Rotate(180));

        Assert.Equal(marker, img[99, 99]);

        using Image<Rgba32> img2 = new(100, 100, background);
        img2[0, 0] = marker;

        img2.Mutate(
            c =>
            c.Transform(new ProjectiveTransformBuilder().AppendRotationDegrees(180), KnownResamplers.NearestNeighbor));

        using Image<Rgba32> img3 = new(100, 100, background);
        img3[0, 0] = marker;

        img3.Mutate(c => c.Transform(new AffineTransformBuilder().AppendRotationDegrees(180)));

        ImageComparer.Exact.VerifySimilarity(img, img2);
        ImageComparer.Exact.VerifySimilarity(img, img3);
    }

    [Theory]
    [WithTestPatternImages(100, 100, PixelTypes.Rgba32)]
    public void TransformUpdatesSubject<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();

        ExifProfile exifProfile = new();
        exifProfile.SetValue(ExifTag.SubjectLocation, [5, 15]);
        exifProfile.SetValue(ExifTag.SubjectArea, [5, 15, 50, 50]);
        image.Metadata.ExifProfile = exifProfile;

        ProjectiveTransformBuilder builder = new ProjectiveTransformBuilder()
            .AppendRotationDegrees(180);

        image.Mutate(ctx => ctx.Transform(builder));

        // A 180-degree rotation inverts both axes around the image center.
        // The subject location (5, 15) becomes (imageWidth - 5, imageHeight - 15) = (95, 85)
        Assert.Equal(
            [95, 85],
            image.Metadata.ExifProfile.GetValue(ExifTag.SubjectLocation).Value);

        // The subject area is also mirrored around the center.
        // New X = imageWidth - originalX - width
        // New Y = imageHeight - originalY - height
        // (5, 15, 50, 50) becomes (45, 35, 50, 50)
        Assert.Equal(
            [45, 35, 50, 50],
            image.Metadata.ExifProfile.GetValue(ExifTag.SubjectArea).Value);
    }

    /// <summary>
    /// Checks that moving a perspective transform by whole tiles preserves the filter width.
    /// </summary>
    [Fact]
    public void Transform_RepeatedPerspectiveKeepsTheSameScale()
    {
        using Image<Rgba32> source = new(16, 4);
        for (int y = 0; y < source.Height; y++)
        {
            source[4, y] = new Rgba32(255, 0, 0);
        }

        // A narrow line shows whether the downsampling filter reads enough columns.
        // Moving the source by sixteen repeats changes neither its color nor its scale.
        Matrix4x4 distant = Matrix4x4.Identity;
        distant.M11 = 2;
        distant.M14 = -1F / 16;
        distant.M41 = 512;
        distant.M22 = 17;
        Matrix4x4 local = Matrix4x4.CreateTranslation(-256, 0, 0) * distant;
        Size size = new(2, 1);
        using Image<Rgba32> expected = source.Clone(c => c.Transform(
            source.Bounds,
            local,
            size,
            KnownResamplers.Triangle,
            BorderWrappingMode.Wrap,
            BorderWrappingMode.Repeat));
        using Image<Rgba32> actual = source.Clone(c => c.Transform(
            source.Bounds,
            distant,
            size,
            KnownResamplers.Triangle,
            BorderWrappingMode.Wrap,
            BorderWrappingMode.Repeat));

        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    /// <summary>
    /// Checks that a nearest-neighbor tie selects the right pixel under perspective projection.
    /// </summary>
    [Fact]
    public void Transform_NearestPerspectiveTieSelectsRightPixel()
    {
        using Image<Rgba32> image = new(96, 48);
        image[0, 30] = new Rgba32(255, 0, 0);
        image[1, 30] = new Rgba32(0, 0, 255);

        // The projection maps source edge x = 1 to x = 0.5.
        // The center of output row 24 maps to y = 30.625, inside source row 30.
        Matrix4x4 matrix = Matrix4x4.Identity;
        matrix.M11 = 0.25F;
        matrix.M14 = 0.25F;
        matrix.M41 = 0.375F;
        Size size = new(8, 32);

        using Image<Rgba32> actual = image.Clone(c => c.Transform(image.Bounds, matrix, size, KnownResamplers.NearestNeighbor));
        Assert.Equal(image[1, 30], actual[0, 24]);
    }

    /// <summary>
    /// Checks that the allocator capacity limits the scratch allocation for perspective sampling.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="provider">The source image provider.</param>
    [Theory]
    [WithSolidFilledImages(100, 100, 0, 0, 255, PixelTypes.Rgba32)]
    public void Transform_PerspectiveLimitsWorkingBuffer<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        Matrix4x4 matrix = Matrix4x4.Identity;
        matrix.M14 = 0.01F;
        ProjectiveTransformBuilder builder = new ProjectiveTransformBuilder().AppendMatrix(matrix);

        // This capacity leaves space for only part of the output row after the filter weights.
        const int bufferCapacity = 1008;
        TestMemoryAllocator allocator = new() { BufferCapacityInBytes = bufferCapacity };
        allocator.EnableNonThreadSafeLogging();
        Configuration configuration = new() { MemoryAllocator = allocator, MaxDegreeOfParallelism = 1 };

        using Image<TPixel> expected = image.Clone(c => c.Transform(builder));
        using Image<TPixel> actual = image.Clone(configuration, c => c.Transform(builder));

        ImageComparer.Exact.VerifySimilarity(expected, actual);
        TestMemoryAllocator.AllocationRequest scratch = Assert.Single(allocator.AllocationLog, x => x.ElementType == typeof(Vector4));
        Assert.InRange(scratch.LengthInBytes, 1, bufferCapacity);
    }

    /// <summary>
    /// Checks that a small perspective destination fits the single-buffer limit with a large source.
    /// </summary>
    /// <param name="workingBufferSize">The working buffer hint in bytes.</param>
    [Theory]
    [InlineData(1024)]
    [InlineData(16)] // One output pixel leaves no space for cached weights.
    public void Transform_SmallPerspectiveDestinationFitsSingleBufferLimit(int workingBufferSize)
    {
        using Image<Rgba32> image = new(2048, 2048);
        Size size = new(16, 16);
        for (int y = 0; y < size.Height; y++)
        {
            for (int x = 0; x < size.Width; x++)
            {
                image[x, y] = new Rgba32((byte)(16 * x), (byte)(16 * y), 0);
            }
        }

        Matrix4x4 matrix = Matrix4x4.Identity;
        matrix.M14 = 1F / 4096F;
        IResampler sampler = KnownResamplers.Bicubic;
        const int allocationLimit = 1024;
        TestMemoryAllocator allocator = new SingleBufferLimitAllocator(allocationLimit);
        allocator.EnableNonThreadSafeLogging();
        Configuration configuration = new()
        {
            MemoryAllocator = allocator,
            MaxDegreeOfParallelism = 1,
            WorkingBufferSizeHintInBytes = workingBufferSize
        };

        using Image<Rgba32> expected = image.Clone(c => c.Transform(image.Bounds, matrix, size, sampler));
        using Image<Rgba32> actual = image.Clone(configuration, c => c.Transform(image.Bounds, matrix, size, sampler));

        ImageComparer.Exact.VerifySimilarity(expected, actual);
        TestMemoryAllocator.AllocationRequest scratch = Assert.Single(allocator.AllocationLog, x => x.ElementType == typeof(Vector4));
        Assert.InRange(scratch.LengthInBytes, 1, workingBufferSize);
    }

    public static readonly TheoryData<BorderWrappingMode, BorderWrappingMode> BorderWrappingModes =
        new()
        {
            { BorderWrappingMode.Repeat, BorderWrappingMode.Repeat },
            { BorderWrappingMode.Wrap, BorderWrappingMode.Wrap },
            { BorderWrappingMode.Mirror, BorderWrappingMode.Mirror },
            { BorderWrappingMode.Bounce, BorderWrappingMode.Bounce },
        };

    /// <summary>
    /// Compares projective transforms with border wrapping against reference images.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="provider">The source image provider.</param>
    /// <param name="modeX">The horizontal border wrapping mode.</param>
    /// <param name="modeY">The vertical border wrapping mode.</param>
    [Theory]
    [WithTestPatternImages(nameof(BorderWrappingModes), 64, 48, PixelTypes.Rgba32)]
    public void Transform_BorderWrapping<TPixel>(
        TestImageProvider<TPixel> provider,
        BorderWrappingMode modeX,
        BorderWrappingMode modeY)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        ProjectiveTransformBuilder builder = new ProjectiveTransformBuilder()
            .AppendTaper(TaperSide.Top, TaperCorner.Both, 0.6F)
            .AppendTranslation(new PointF(12F, 10F));

        FormattableString testOutputDetails = $"{modeX}_{modeY}";
        image.Mutate(c => c.Transform(builder, KnownResamplers.Bicubic, modeX, modeY));
        image.DebugSave(provider, testOutputDetails);
        image.CompareToReferenceOutput(ValidatorComparer, provider, testOutputDetails);
    }

    /// <summary>
    /// Checks that perspective transforms support border wrapping even across the vanishing line without overflow or stalls.
    /// </summary>
    /// <param name="mode">The border wrapping mode.</param>
    /// <param name="samplerName">The name of the resampler.</param>
    [Theory]
    [InlineData(BorderWrappingMode.Repeat, nameof(KnownResamplers.NearestNeighbor))]
    [InlineData(BorderWrappingMode.Wrap, nameof(KnownResamplers.NearestNeighbor))]
    [InlineData(BorderWrappingMode.Repeat, nameof(KnownResamplers.Triangle))]
    [InlineData(BorderWrappingMode.Wrap, nameof(KnownResamplers.Bicubic))]
    [InlineData(BorderWrappingMode.Mirror, nameof(KnownResamplers.Bicubic))]
    [InlineData(BorderWrappingMode.Bounce, nameof(KnownResamplers.Triangle))]
    public void Transform_PerspectiveBorderWrapping_PreservesSolidColorAcrossHorizon(BorderWrappingMode mode, string samplerName)
    {
        Rgba32 solid = new(90, 140, 210, 255);
        using Image<Rgba32> source = new(16, 16, solid);
        IResampler sampler = GetResampler(samplerName);

        // Projective matrix whose inverse denominator crosses zero within the destination canvas.
        Matrix4x4 matrix = Matrix4x4.Identity;
        matrix.M24 = 0.08F;
        matrix.M41 = 2F;
        matrix.M42 = 2F;

        using Image<Rgba32> actual = source.Clone(
            c => c.Transform(source.Bounds, matrix, new Size(20, 20), sampler, mode, mode));

        for (int y = 0; y < actual.Height; y++)
        {
            for (int x = 0; x < actual.Width; x++)
            {
                Assert.Equal(solid, actual[x, y]);
            }
        }
    }

    private static IResampler GetResampler(string name)
    {
        PropertyInfo property = typeof(KnownResamplers).GetTypeInfo().GetProperty(name);

        if (property is null)
        {
            throw new InvalidOperationException($"No resampler named {name}");
        }

        return (IResampler)property.GetValue(null);
    }

    /// <summary>
    /// Provides a test allocator with an exact byte limit for each buffer.
    /// </summary>
    private sealed class SingleBufferLimitAllocator : TestMemoryAllocator
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="SingleBufferLimitAllocator"/> class.
        /// </summary>
        /// <param name="limit">The maximum buffer size in bytes.</param>
        public SingleBufferLimitAllocator(int limit) => this.SingleBufferAllocationLimitBytes = limit;
    }
}
