// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Extensions.Convolution;
using SixLabors.ImageSharp.Processing.Processors;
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

    [Fact]
    public void Convolution2Pass_AsymmetricKernels_UsesKernelYLengthForVerticalMap()
    {
        using Image<Rgba32> image = new(5, 7, new Rgba32(0, 0, 0, 255));
        image[2, 3] = new Rgba32(255, 255, 255, 255);

        float[] kernelX = [1F];
        float[] kernelY = [0.2F, 0.2F, 0.2F, 0.2F, 0.2F];

        using IImageProcessor<Rgba32> processor = new Convolution2PassProcessor<Rgba32>(
            Configuration.Default,
            kernelX,
            kernelY,
            false,
            image,
            image.Bounds,
            BorderWrappingMode.Repeat,
            BorderWrappingMode.Repeat);

        processor.Execute();

        // A 1x5 vertical average spreads the single white impulse at (2, 3) across rows 1..5 in column 2.
        for (int y = 0; y < image.Height; y++)
        {
            byte expected = y is >= 1 and <= 5 ? (byte)51 : (byte)0;
            Assert.Equal(new Rgba32(expected, expected, expected, 255), image[2, y]);
        }
    }
}
