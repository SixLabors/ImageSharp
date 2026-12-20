// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Convolution;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;

namespace SixLabors.ImageSharp.Tests.Processing.Processors.Convolution;

[GroupOutput("Convolution")]
public class ConvolutionTests
{
    private static readonly ImageComparer ValidatorComparer = ImageComparer.TolerantPercentage(0.05F);

    public static readonly TheoryData<DenseMatrix<float>> Values = new()
    {
        // Sharpening kernel.
        new float[,]
        {
            { -1, -1, -1 },
            { -1, 16, -1 },
            { -1, -1, -1 }
        }
    };

    public static readonly string[] InputImages =
    [
        TestImages.Bmp.Car,
        TestImages.Png.CalliphoraPartial,
        TestImages.Png.Blur
    ];

    /// <summary>
    /// Checks the two output ranges on a kernel that doubles all four channels.
    /// </summary>
    /// <param name="clampOutput">Whether to limit the sum before recovering straight RGB.</param>
    /// <param name="expectedRed">The expected red channel.</param>
    [Theory]
    [InlineData(false, 100)]
    [InlineData(true, 200)]
    public void Convolve_AppliesOutputLimitsAfterTheLastPass(bool clampOutput, byte expectedRed)
    {
        // A single horizontal weight exercises the in-place path. Seven pixels
        // cover a full group of four and the two smaller vector widths.
        DenseMatrix<float> kernel = new float[,] { { 2F } };
        ConvolutionProcessor processor = new(in kernel, false, BorderWrappingMode.Repeat, BorderWrappingMode.Repeat)
        {
            ClampOutput = clampOutput
        };

        using Image<Rgba32> image = new(7, 1, new Rgba32(100, 0, 0));
        image.Mutate(x => x.ApplyProcessor(processor));

        for (int x = 0; x < image.Width; x++)
        {
            Assert.Equal(new Rgba32(expectedRed, 0, 0), image[x, 0]);
        }
    }

    /// <summary>
    /// Checks that an identity kernel still limits extended colors when requested.
    /// </summary>
    /// <param name="preserveAlpha">Whether the kernel operates on straight colors.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Convolve_ClampsExtendedColorWithIdentityKernel(bool preserveAlpha)
    {
        DenseMatrix<float> kernel = new float[,] { { 1F } };
        ConvolutionProcessor processor = new(in kernel, preserveAlpha, BorderWrappingMode.Repeat, BorderWrappingMode.Repeat)
        {
            ClampOutput = true
        };

        RgbaVector source = new() { R = 2F, G = -1F, B = 0.25F, A = 0.5F };
        using Image<RgbaVector> image = new(1, 1, source);
        image.Mutate(x => x.ApplyProcessor(processor));

        // The associated red must stop at 0.5, which gives one in straight storage.
        Assert.Equal(new RgbaVector { R = 1F, G = 0F, B = 0.25F, A = 0.5F }, image[0, 0]);
    }

    [Theory]
    [WithFileCollection(nameof(InputImages), nameof(Values), PixelTypes.Rgba32)]
    public void OnFullImage<TPixel>(TestImageProvider<TPixel> provider, DenseMatrix<float> value)
        where TPixel : unmanaged, IPixel<TPixel>
        => provider.RunValidatingProcessorTest(
            x => x.Convolve(value),
            string.Join('_', value.Data),
            ValidatorComparer);

    [Theory]
    [WithFileCollection(nameof(InputImages), nameof(Values), PixelTypes.Rgba32)]
    public void InBox<TPixel>(TestImageProvider<TPixel> provider, DenseMatrix<float> value)
        where TPixel : unmanaged, IPixel<TPixel>
        => provider.RunRectangleConstrainedValidatingProcessorTest(
            (x, rect) => x.Convolve(rect, value),
            string.Join('_', value.Data),
            ValidatorComparer);
}
