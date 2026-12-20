// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Convolution;
using Xunit;

namespace SixLabors.ImageSharp.Tests.Processing.Processors.Convolution;

[Trait("Category", "Processors")]
[GroupOutput("Convolution")]
public class BoxBlurTest : Basic1ParameterConvolutionTests
{
    protected override void Apply(IImageProcessingContext ctx, int value) => ctx.BoxBlur(value);

    protected override void Apply(IImageProcessingContext ctx, int value, Rectangle bounds) =>
        ctx.BoxBlur(bounds, value);

    [Fact]
    public void TransparentPixelsAfterOpaqueRegion_StayExactZeroAndDeterministicAcrossThreads()
    {
        // Opaque red band followed by transparent rows: zero-subtraction box blur must leave every
        // transparent pixel outside the blur reach at exact (0, 0, 0, 0) regardless of thread count.
        using Image<Rgba32> singleThread = CreateTestImage(1);
        using Image<Rgba32> fourThreads = CreateTestImage(4);
        using Image<Rgba32> manyThreads = CreateTestImage(16);

        singleThread.Mutate(ctx => ctx.BoxBlur(5));
        fourThreads.Mutate(ctx => ctx.BoxBlur(5));
        manyThreads.Mutate(ctx => ctx.BoxBlur(5));

        for (int y = 0; y < singleThread.Height; y++)
        {
            for (int x = 0; x < singleThread.Width; x++)
            {
                Rgba32 expected = singleThread[x, y];
                Assert.Equal(expected, fourThreads[x, y]);
                Assert.Equal(expected, manyThreads[x, y]);

                if (y >= 60)
                {
                    Assert.Equal(default, expected);
                }
            }
        }

        static Image<Rgba32> CreateTestImage(int parallelism)
        {
            Configuration configuration = new() { MaxDegreeOfParallelism = parallelism };
            Image<Rgba32> image = new(configuration, 200, 260);
            for (int y = 10; y < 40; y++)
            {
                for (int x = 10; x < 190; x++)
                {
                    image[x, y] = new Rgba32(255, 0, 0, 255);
                }
            }

            return image;
        }
    }

    [Theory]
    [InlineData(BorderWrappingMode.Repeat)]
    [InlineData(BorderWrappingMode.None)]
    [InlineData(BorderWrappingMode.Wrap)]
    [InlineData(BorderWrappingMode.Mirror)]
    [InlineData(BorderWrappingMode.Bounce)]
    public void LargeVerticalRadiusExceedingHeight_MatchesExactSumAcrossBorderModes(BorderWrappingMode mode)
    {
        const int Height = 7;
        const int RadiusY = 12;
        const int KernelHeight = (RadiusY * 2) + 1;

        using Image<RgbaVector> image = new(3, Height);
        RgbaVector[] source = new RgbaVector[Height];
        for (int y = 0; y < Height; y++)
        {
            float v = (y + 1) * 0.125F;
            source[y] = new RgbaVector { R = v, G = v * 0.5F, B = 1F - v, A = 1F };
            for (int x = 0; x < 3; x++)
            {
                image[x, y] = source[y];
            }
        }

        image.Mutate(ctx => ctx.BoxBlur(0, RadiusY, mode, mode));

        for (int y = 0; y < Height; y++)
        {
            RgbaVector expected = default;
            for (int k = -RadiusY; k <= RadiusY; k++)
            {
                int srcY = ConvolutionBorder.MapIndex(y + k, Height, mode);
                if (srcY >= 0)
                {
                    expected.R += source[srcY].R;
                    expected.G += source[srcY].G;
                    expected.B += source[srcY].B;
                    expected.A += source[srcY].A;
                }
            }

            float inv = 1F / KernelHeight;
            float expectedA = expected.A * inv;
            float invA = expectedA > 0F ? 1F / expectedA : 0F;
            Assert.Equal(expected.R * inv * invA, image[1, y].R, 4);
            Assert.Equal(expected.G * inv * invA, image[1, y].G, 4);
            Assert.Equal(expected.B * inv * invA, image[1, y].B, 4);
            Assert.Equal(expectedA, image[1, y].A, 4);
        }
    }
}
