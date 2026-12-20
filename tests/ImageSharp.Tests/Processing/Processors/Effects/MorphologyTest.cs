// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Convolution;
using SixLabors.ImageSharp.Processing.Processors.Effects;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;
using Xunit;

namespace SixLabors.ImageSharp.Tests.Processing.Processors.Effects;

[Trait("Category", "Processors")]
[GroupOutput("Effects")]
public class MorphologyTest
{
    public const PixelTypes CommonPixelTypes = PixelTypes.Rgba32 | PixelTypes.Bgra32 | PixelTypes.Rgba32P | PixelTypes.RgbaVector;

    public static readonly TheoryData<int, int> MorphologyValues = new()
    {
        { 3, 3 },
        { 5, 2 }
    };

    public static readonly string[] InputImages =
    [
        TestImages.Png.CalliphoraPartial,
        TestImages.Png.Ducky
    ];

    private static readonly ImageComparer ValidatorComparer = ImageComparer.TolerantPercentage(0.01F);

    [Theory]
    [WithFileCollection(nameof(InputImages), nameof(MorphologyValues), PixelTypes.Rgba32)]
    public void ErodeFullImage<TPixel>(TestImageProvider<TPixel> provider, int radiusX, int radiusY)
        where TPixel : unmanaged, IPixel<TPixel>
        => provider.RunValidatingProcessorTest(
            x =>
            {
                x.Erode(radiusX, radiusY);
                return $"{radiusX}-{radiusY}";
            },
            ValidatorComparer,
            appendPixelTypeToFileName: false);

    [Theory]
    [WithFileCollection(nameof(InputImages), nameof(MorphologyValues), PixelTypes.Rgba32)]
    public void DilateFullImage<TPixel>(TestImageProvider<TPixel> provider, int radiusX, int radiusY)
        where TPixel : unmanaged, IPixel<TPixel>
        => provider.RunValidatingProcessorTest(
            x =>
            {
                x.Dilate(radiusX, radiusY);
                return $"{radiusX}-{radiusY}";
            },
            ValidatorComparer,
            appendPixelTypeToFileName: false);

    [Theory]
    [WithFileCollection(nameof(InputImages), nameof(MorphologyValues), PixelTypes.Rgba32)]
    [WithTestPatternImages(nameof(MorphologyValues), 100, 100, PixelTypes.Rgba32)]
    public void ErodeInBox<TPixel>(TestImageProvider<TPixel> provider, int radiusX, int radiusY)
        where TPixel : unmanaged, IPixel<TPixel>
        => provider.RunRectangleConstrainedValidatingProcessorTest(
            (x, rect) => x.Erode(rect, radiusX, radiusY),
            $"{radiusX}-{radiusY}",
            ValidatorComparer);

    [Theory]
    [WithFileCollection(nameof(InputImages), nameof(MorphologyValues), PixelTypes.Rgba32)]
    [WithTestPatternImages(nameof(MorphologyValues), 100, 100, PixelTypes.Rgba32)]
    public void DilateInBox<TPixel>(TestImageProvider<TPixel> provider, int radiusX, int radiusY)
        where TPixel : unmanaged, IPixel<TPixel>
        => provider.RunRectangleConstrainedValidatingProcessorTest(
            (x, rect) => x.Dilate(rect, radiusX, radiusY),
            $"{radiusX}-{radiusY}",
            ValidatorComparer);

    [Theory]
    [WithFile(TestImages.Png.CalliphoraPartial, CommonPixelTypes)]
    public void Erode_IsNotBoundToSinglePixelType<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        image.Mutate(x => x.Erode(3, 3));
        image.DebugSave(provider, "3-3");
        image.CompareToReferenceOutput(ValidatorComparer, provider, "3-3", appendPixelTypeToFileName: false);
    }

    [Theory]
    [WithFile(TestImages.Png.CalliphoraPartial, CommonPixelTypes)]
    public void Dilate_IsNotBoundToSinglePixelType<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        image.Mutate(x => x.Dilate(3, 3));
        image.DebugSave(provider, "3-3");
        image.CompareToReferenceOutput(ValidatorComparer, provider, "3-3", appendPixelTypeToFileName: false);
    }

    [Theory]
    [InlineData(BorderWrappingMode.Repeat)]
    [InlineData(BorderWrappingMode.Mirror)]
    [InlineData(BorderWrappingMode.Bounce)]
    [InlineData(BorderWrappingMode.Wrap)]
    public void OnImageSmallerThanRadius_LeavesSolidColorUnchanged(BorderWrappingMode mode)
    {
        // 8 rows against radius 15: a uniform image must stay unchanged for every wrapping border mode.
        Rgba32 red = new(255, 0, 0, 255);
        using Image<Rgba32> eroded = new(130, 8, red);
        using Image<Rgba32> dilated = new(130, 8, red);

        eroded.Mutate(x => x.Erode(15, 15, mode, mode));
        dilated.Mutate(x => x.Dilate(15, 15, mode, mode));

        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 130; x++)
            {
                Assert.Equal(red, eroded[x, y]);
                Assert.Equal(red, dilated[x, y]);
            }
        }
    }

    [Theory]
    [InlineData(BorderWrappingMode.Repeat, new[] { 1F, 1F, 2F, 2F, 3F })]
    [InlineData(BorderWrappingMode.None, new[] { 0F, 1F, 2F, 2F, 0F })]
    [InlineData(BorderWrappingMode.Wrap, new[] { 1F, 1F, 2F, 2F, 1F })]
    [InlineData(BorderWrappingMode.Mirror, new[] { 1F, 1F, 2F, 2F, 3F })]
    [InlineData(BorderWrappingMode.Bounce, new[] { 1F, 1F, 2F, 2F, 3F })]
    public void Erode_Radius1_MatchesExactBorderDefinition_HorizontalAndVertical(BorderWrappingMode borderMode, float[] expected)
    {
        // Sequence [1, 4, 2, 5, 3] with radius 1 (window width 3):
        //   Repeat/Mirror/Bounce: [1, 1, 2, 2, 3]
        //   None:                 [0, 1, 2, 2, 0]
        //   Wrap:                 [1, 1, 2, 2, 1]
        float[] input = [1F, 4F, 2F, 5F, 3F];
        using Image<RgbaVector> horiz = new(5, 1);
        using Image<RgbaVector> vert = new(1, 5);

        for (int i = 0; i < 5; i++)
        {
            RgbaVector p = new() { R = input[i], G = input[i], B = input[i], A = 1F };
            horiz[i, 0] = p;
            vert[0, i] = p;
        }

        horiz.Mutate(ctx => ctx.Erode(1, 0, borderMode, borderMode));
        vert.Mutate(ctx => ctx.Erode(0, 1, borderMode, borderMode));

        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(expected[i], horiz[i, 0].R);
            Assert.Equal(expected[i], vert[0, i].R);
        }
    }

    [Theory]
    [InlineData(BorderWrappingMode.Repeat, new[] { 2F, 2F, 2F, 9F, 9F })]
    [InlineData(BorderWrappingMode.None, new[] { 2F, 2F, 2F, 9F, 9F })]
    [InlineData(BorderWrappingMode.Wrap, new[] { 9F, 2F, 2F, 9F, 9F })]
    [InlineData(BorderWrappingMode.Mirror, new[] { 2F, 2F, 2F, 9F, 9F })]
    [InlineData(BorderWrappingMode.Bounce, new[] { 2F, 2F, 2F, 9F, 9F })]
    public void Dilate_Radius1_DistinguishesWrapFromRepeat_HorizontalAndVertical(BorderWrappingMode borderMode, float[] expected)
    {
        // Sequence [1, 2, 1, 2, 9] with radius 1: Wrap pulls 9 from index 4 into index 0; Repeat/Mirror/Bounce/None give 2.
        float[] input = [1F, 2F, 1F, 2F, 9F];
        using Image<RgbaVector> horiz = new(5, 1);
        using Image<RgbaVector> vert = new(1, 5);

        for (int i = 0; i < 5; i++)
        {
            RgbaVector p = new() { R = input[i], G = input[i], B = input[i], A = 1F };
            horiz[i, 0] = p;
            vert[0, i] = p;
        }

        horiz.Mutate(ctx => ctx.Dilate(1, 0, borderMode, borderMode));
        vert.Mutate(ctx => ctx.Dilate(0, 1, borderMode, borderMode));

        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(expected[i], horiz[i, 0].R);
            Assert.Equal(expected[i], vert[0, i].R);
        }
    }

    [Fact]
    public void BorderNone_ExactBlockMultipleHeightAndWidth_DoesNotCorruptLastInteriorPixel()
    {
        // Regression test: extent = 6, radius = 1 (window = 3 divides 6 evenly) on all-ones under BorderWrappingMode.None.
        // Pixels 1..4 are completely in bounds and must stay 1; only boundary pixels 0 and 5 erode to 0.
        float[] expected = [0F, 1F, 1F, 1F, 1F, 0F];
        using Image<RgbaVector> horiz = new(6, 1, new RgbaVector { R = 1F, G = 1F, B = 1F, A = 1F });
        using Image<RgbaVector> vert = new(1, 6, new RgbaVector { R = 1F, G = 1F, B = 1F, A = 1F });

        horiz.Mutate(ctx => ctx.Erode(1, 0, BorderWrappingMode.None, BorderWrappingMode.None));
        vert.Mutate(ctx => ctx.Erode(0, 1, BorderWrappingMode.None, BorderWrappingMode.None));

        for (int i = 0; i < 6; i++)
        {
            Assert.Equal(expected[i], horiz[i, 0].R);
            Assert.Equal(expected[i], vert[0, i].R);
        }
    }

    [Fact]
    public void BorderNone_ExactWindowEqualsExtent_KeepsCenterPixelInBounds()
    {
        // extent = 5, radius = 2 => window = 5 == extent. Center pixel (index 2) covers [0..4] in bounds and stays 1;
        // outer pixels [0, 1, 3, 4] touch out-of-bounds zero and erode to 0.
        float[] expected = [0F, 0F, 1F, 0F, 0F];
        using Image<RgbaVector> horiz = new(5, 1, new RgbaVector { R = 1F, G = 1F, B = 1F, A = 1F });
        using Image<RgbaVector> vert = new(1, 5, new RgbaVector { R = 1F, G = 1F, B = 1F, A = 1F });

        horiz.Mutate(ctx => ctx.Erode(2, 0, BorderWrappingMode.None, BorderWrappingMode.None));
        vert.Mutate(ctx => ctx.Erode(0, 2, BorderWrappingMode.None, BorderWrappingMode.None));

        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(expected[i], horiz[i, 0].R);
            Assert.Equal(expected[i], vert[0, i].R);
        }
    }

    [Theory]
    [InlineData(BorderWrappingMode.Mirror)]
    [InlineData(BorderWrappingMode.Bounce)]
    [InlineData(BorderWrappingMode.Repeat)]
    [InlineData(BorderWrappingMode.Wrap)]
    public void LargeRadiusBetweenHalfAndFullExtent_DoesNotThrowAndMatchesDefinition(BorderWrappingMode borderMode)
    {
        // Regression test: height = 6, radiusY = 4 => 2 * radiusY + 1 = 9 > height while radiusY < height - 1.
        // Sequence [1, 2, 3, 4, 5, 6] eroded with radius 4:
        //   Repeat/Mirror/Bounce: x = 0..4 include index 0 (1), x = 5 covers [1..5] -> min = 2.
        //   Wrap: window width 9 >= 6 covers all indices -> all 1.
        float[] input = [1F, 2F, 3F, 4F, 5F, 6F];
        float[] expected = borderMode == BorderWrappingMode.Wrap ?
            [1F, 1F, 1F, 1F, 1F, 1F] :
            [1F, 1F, 1F, 1F, 1F, 2F];

        using Image<RgbaVector> horiz = new(6, 1);
        using Image<RgbaVector> vert = new(1, 6);
        for (int i = 0; i < 6; i++)
        {
            RgbaVector p = new() { R = input[i], G = input[i], B = input[i], A = 1F };
            horiz[i, 0] = p;
            vert[0, i] = p;
        }

        horiz.Mutate(ctx => ctx.Erode(4, 0, borderMode, borderMode));
        vert.Mutate(ctx => ctx.Erode(0, 4, borderMode, borderMode));

        for (int i = 0; i < 6; i++)
        {
            Assert.Equal(expected[i], horiz[i, 0].R);
            Assert.Equal(expected[i], vert[0, i].R);
        }
    }

    [Fact]
    public void BorderNone_PreservesSignedHdrValues_HorizontalAndVertical()
    {
        // Sequence [-2, -1, 3, -0.5] with radius 1 and BorderWrappingMode.None (0 outside):
        //   Erode:  [-2, -2, -1, -0.5]
        //   Dilate: [0, 3, 3, 3]
        float[] input = [-2F, -1F, 3F, -0.5F];
        float[] expectedErode = [-2F, -2F, -1F, -0.5F];
        float[] expectedDilate = [0F, 3F, 3F, 3F];

        using Image<RgbaVector> erodedH = new(4, 1);
        using Image<RgbaVector> dilatedH = new(4, 1);
        using Image<RgbaVector> erodedV = new(1, 4);
        using Image<RgbaVector> dilatedV = new(1, 4);

        for (int i = 0; i < 4; i++)
        {
            RgbaVector p = new() { R = input[i], G = input[i], B = input[i], A = 1F };
            erodedH[i, 0] = p;
            dilatedH[i, 0] = p;
            erodedV[0, i] = p;
            dilatedV[0, i] = p;
        }

        erodedH.Mutate(ctx => ctx.Erode(1, 0, BorderWrappingMode.None, BorderWrappingMode.None));
        dilatedH.Mutate(ctx => ctx.Dilate(1, 0, BorderWrappingMode.None, BorderWrappingMode.None));
        erodedV.Mutate(ctx => ctx.Erode(0, 1, BorderWrappingMode.None, BorderWrappingMode.None));
        dilatedV.Mutate(ctx => ctx.Dilate(0, 1, BorderWrappingMode.None, BorderWrappingMode.None));

        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(expectedErode[i], erodedH[i, 0].R);
            Assert.Equal(expectedDilate[i], dilatedH[i, 0].R);
            Assert.Equal(expectedErode[i], erodedV[0, i].R);
            Assert.Equal(expectedDilate[i], dilatedV[0, i].R);
        }
    }

    [Fact]
    public void Separable2D_ParallelMultiStripWithUnlimitedParallelism_ExpandsAndContractsImpulse()
    {
        // 260 x 140 image exercising parallel multi-row intervals with MaxDegreeOfParallelism = -1.
        Configuration configuration = new() { MaxDegreeOfParallelism = -1 };
        Rgba32 black = new(0, 0, 0, 255);
        Rgba32 white = new(255, 255, 255, 255);

        using Image<Rgba32> image = new(configuration, 260, 140, black);
        image[130, 70] = white;

        image.Mutate(ctx => ctx.Dilate(3, 2, BorderWrappingMode.Repeat, BorderWrappingMode.Repeat));

        for (int y = 0; y < 140; y++)
        {
            for (int x = 0; x < 260; x++)
            {
                bool inside = x >= 127 && x <= 133 && y >= 68 && y <= 72;
                Assert.Equal(inside ? white : black, image[x, y]);
            }
        }

        image.Mutate(ctx => ctx.Erode(3, 2, BorderWrappingMode.Repeat, BorderWrappingMode.Repeat));

        for (int y = 0; y < 140; y++)
        {
            for (int x = 0; x < 260; x++)
            {
                bool center = x == 130 && y == 70;
                Assert.Equal(center ? white : black, image[x, y]);
            }
        }
    }

    [Fact]
    public void BorderNone_LargeRadiusExceedingExtent_AppliesZeroOutsideBothAxes()
    {
        // extent = 6, radius = 4 => window = 9 > 6 while radius < extent - 1.
        // Every window extends outside bounds so zero enters every output pixel.
        // Input [-6, -5, -4, -3, -2, -1]:
        //   Erode:  [-6, -6, -6, -6, -6, -5]
        //   Dilate: [0, 0, 0, 0, 0, 0]
        float[] input = [-6F, -5F, -4F, -3F, -2F, -1F];
        float[] expectedErode = [-6F, -6F, -6F, -6F, -6F, -5F];

        using Image<RgbaVector> erodeH = new(6, 1);
        using Image<RgbaVector> erodeV = new(1, 6);
        using Image<RgbaVector> dilateH = new(6, 1);
        using Image<RgbaVector> dilateV = new(1, 6);

        for (int i = 0; i < 6; i++)
        {
            RgbaVector p = new() { R = input[i], G = input[i], B = input[i], A = 1F };
            erodeH[i, 0] = p;
            erodeV[0, i] = p;
            dilateH[i, 0] = p;
            dilateV[0, i] = p;
        }

        erodeH.Mutate(ctx => ctx.Erode(4, 0, BorderWrappingMode.None, BorderWrappingMode.None));
        erodeV.Mutate(ctx => ctx.Erode(0, 4, BorderWrappingMode.None, BorderWrappingMode.None));
        dilateH.Mutate(ctx => ctx.Dilate(4, 0, BorderWrappingMode.None, BorderWrappingMode.None));
        dilateV.Mutate(ctx => ctx.Dilate(0, 4, BorderWrappingMode.None, BorderWrappingMode.None));

        for (int i = 0; i < 6; i++)
        {
            Assert.Equal(expectedErode[i], erodeH[i, 0].R);
            Assert.Equal(expectedErode[i], erodeV[0, i].R);
            Assert.Equal(0F, dilateH[i, 0].R);
            Assert.Equal(0F, dilateV[0, i].R);
        }
    }

    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    public void VerticalWrap_MultiBlockAndExactBlockMultiple_MatchesDefinition(int height)
    {
        // radiusY = 1 => window = 3:
        //   height = 4: totalVirtual = 6 (exact multiple of window 3).
        //   height = 6: totalVirtual = 8 (trailing partial block of length 2).
        using Image<RgbaVector> image = new(1, height);
        for (int y = 0; y < height; y++)
        {
            float v = (y + 1) * 0.1F;
            image[0, y] = new RgbaVector { R = v, G = v, B = v, A = 1F };
        }

        image.Mutate(ctx => ctx.Dilate(0, 1, BorderWrappingMode.Wrap, BorderWrappingMode.Wrap));

        for (int y = 0; y < height; y++)
        {
            int prev = (y - 1 + height) % height;
            int next = (y + 1) % height;
            float expected = MathF.Max((prev + 1) * 0.1F, MathF.Max((y + 1) * 0.1F, (next + 1) * 0.1F));
            Assert.Equal(expected, image[0, y].R);
        }
    }

    [Fact]
    public void FullCoverage_ParallelNonUniformImage_FindsGlobalExtremum()
    {
        // Each radius covers the entire axis, including the two end pixels.
        Configuration configuration = new() { MaxDegreeOfParallelism = -1 };
        Rgba32 dark = new(10, 20, 30, 255);
        Rgba32 bright = new(240, 220, 200, 255);

        using Image<Rgba32> vertical = new(configuration, 260, 140, dark);
        vertical[173, 97] = bright;
        vertical.Mutate(ctx => ctx.Dilate(0, 140, BorderWrappingMode.Repeat, BorderWrappingMode.Repeat));

        for (int y = 0; y < 140; y++)
        {
            Assert.Equal(bright, vertical[173, y]);
            Assert.Equal(dark, vertical[172, y]);
            Assert.Equal(dark, vertical[174, y]);
        }

        using Image<Rgba32> horizontal = new(configuration, 256, 140, dark);
        horizontal[173, 97] = bright;
        horizontal.Mutate(ctx => ctx.Dilate(256, 0, BorderWrappingMode.Repeat, BorderWrappingMode.Repeat));

        for (int x = 0; x < horizontal.Width; x++)
        {
            Assert.Equal(bright, horizontal[x, 97]);
            Assert.Equal(dark, horizontal[x, 96]);
            Assert.Equal(dark, horizontal[x, 98]);
        }
    }

    /// <summary>
    /// Checks that dilation reaches the last supported column and leaves the next column unchanged.
    /// </summary>
    [Fact]
    public void Dilate_LimitsTheRadiusTo256Pixels()
    {
        Rgba32 red = new(255, 0, 0);
        using Image<Rgba32> image = new(258, 2);
        image[0, 0] = red;
        image.Mutate(ctx => ctx.Dilate(int.MaxValue, 0));

        Assert.Equal(red, image[256, 0]);
        Assert.Equal(default, image[257, 0]);
        Assert.Equal(default, image[256, 1]);
    }

    [Fact]
    public void ZeroRadiusAndExtremeRadius_HandleBoundaryCasesCleanly()
    {
        RgbaVector sample = new() { R = 0.5F, G = 0.25F, B = 0.75F, A = 1F };
        using Image<RgbaVector> noop = new(7, 5, sample);
        noop.Mutate(ctx => ctx.Erode(0, 0, BorderWrappingMode.None, BorderWrappingMode.None));
        Assert.Equal(sample, noop[3, 2]);

        using Image<RgbaVector> single = new(1, 1, sample);
        single.Mutate(ctx => ctx.Erode(int.MaxValue, int.MaxValue, BorderWrappingMode.None, BorderWrappingMode.None));
        Assert.Equal(new RgbaVector { R = 0F, G = 0F, B = 0F, A = 0F }, single[0, 0]);
    }

    [Fact]
    public void NegativeRadius_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MorphologyProcessor(MorphologyMode.Erode, -1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MorphologyProcessor(MorphologyMode.Dilate, 0, -1));
    }
}
