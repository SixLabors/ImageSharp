// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Convolution;
using SixLabors.ImageSharp.Processing.Processors.Dithering;
using SixLabors.ImageSharp.Processing.Processors.Filters;
using SixLabors.ImageSharp.Processing.Processors.Normalization;

namespace SixLabors.ImageSharp.Tests.Processing;

[Trait("Category", "Processors")]
public class AlphaAssociationProcessorTests
{
    [Theory]
    [InlineData(ProcessorCase.Opaque)]
    [InlineData(ProcessorCase.Invert)]
    [InlineData(ProcessorCase.ColorMatrix)]
    [InlineData(ProcessorCase.Convolution)]
    [InlineData(ProcessorCase.ConvolutionPreserveAlpha)]
    [InlineData(ProcessorCase.Convolution2D)]
    [InlineData(ProcessorCase.Convolution2DPreserveAlpha)]
    [InlineData(ProcessorCase.Convolution2Pass)]
    [InlineData(ProcessorCase.Convolution2PassPreserveAlpha)]
    [InlineData(ProcessorCase.Median)]
    [InlineData(ProcessorCase.MedianPreserveAlpha)]
    [InlineData(ProcessorCase.BokehBlur)]
    [InlineData(ProcessorCase.ResizeUnassociated)]
    [InlineData(ProcessorCase.AffineTransform)]
    [InlineData(ProcessorCase.ProjectiveTransform)]
    [InlineData(ProcessorCase.OrderedDither)]
    [InlineData(ProcessorCase.EntropyCrop)]
    public void EquivalentAlphaRepresentationsProduceEquivalentResults(ProcessorCase processor)
    {
        using Image<RgbaVector> unassociated = processor == ProcessorCase.EntropyCrop ? CreateEntropyCropImage() : CreateTestImage();
        using Image<ScaledRgbaVectorP> associated = CreateAssociatedImage(unassociated);

        ApplyProcessor(unassociated, processor);
        ApplyProcessor(associated, processor);

        AssertEquivalent(unassociated, associated);
    }

    /// <summary>
    /// Histogram processors and companded resizing give the same results for equivalent extended colors in either alpha representation.
    /// </summary>
    /// <param name="processor">The processor to compare. Its result depends on the color range of the pixel format.</param>
    [Theory]
    [InlineData(ProcessorCase.ResizeCompanded)]
    [InlineData(ProcessorCase.OilPaint)]
    [InlineData(ProcessorCase.HistogramGlobal)]
    [InlineData(ProcessorCase.HistogramAdaptiveSlidingWindow)]
    [InlineData(ProcessorCase.HistogramAdaptiveTileInterpolation)]
    [InlineData(ProcessorCase.HistogramAutoLevel)]
    [InlineData(ProcessorCase.HistogramAutoLevelSeparateChannels)]
    public void ColorRangeProcessorsTreatEquivalentExtendedAlphaRepresentationsEqually(ProcessorCase processor)
    {
        using Image<RgbaVector> unassociated = CreateTestImage();

        // Both formats declare Extended. The SDR test format selects a different histogram mapping and a different sRGB curve,
        // so it cannot isolate alpha representation in these comparisons.
        using Image<RgbaVectorP> associated = unassociated.CloneAs<RgbaVectorP>();

        ApplyProcessor(unassociated, processor);
        ApplyProcessor(associated, processor);

        AssertEquivalent(unassociated, associated);
    }

    /// <summary>
    /// Verifies the native-range bulk hooks required by the public associated-alpha operation contract.
    /// </summary>
    [Fact]
    public void ScaledAssociatedPixelNativeBulkConversionsMatchScalarConversions()
    {
        const int length = 259;
        ScaledRgbaVectorP pixel
            = PixelOperations<ScaledRgbaVectorP>.Instance.FromVector4(
                Configuration.Default,
                new Vector4(.8F, .4F, .2F, .5F),
                PixelVectorRepresentation.UnassociatedNormalized);

        ScaledRgbaVectorP[] pixels = new ScaledRgbaVectorP[length];
        Vector4[] expectedVectors = new Vector4[length];
        Vector4[] actualVectors = new Vector4[length];
        ScaledRgbaVectorP[] expectedPixels = new ScaledRgbaVectorP[length];
        ScaledRgbaVectorP[] actualPixels = new ScaledRgbaVectorP[length];
        PixelOperations<ScaledRgbaVectorP> operations = PixelOperations<ScaledRgbaVectorP>.Instance;

        Array.Fill(pixels, pixel);

        for (int i = 0; i < length; i++)
        {
            expectedVectors[i] = PixelOperations<ScaledRgbaVectorP>.Instance.ToVector4(
                Configuration.Default,
                pixels[i],
                PixelVectorRepresentation.Unassociated);
        }

        operations.ToVector4(Configuration.Default, pixels, actualVectors, PixelVectorRepresentation.Unassociated);
        Assert.Equal(expectedVectors, actualVectors);

        for (int i = 0; i < length; i++)
        {
            expectedVectors[i] = PixelOperations<ScaledRgbaVectorP>.Instance.ToVector4(Configuration.Default, pixels[i], PixelVectorRepresentation.Associated);
        }

        operations.ToVector4(Configuration.Default, pixels, actualVectors, PixelVectorRepresentation.Associated);
        Assert.Equal(expectedVectors, actualVectors);

        for (int i = 0; i < length; i++)
        {
            expectedVectors[i] = PixelOperations<ScaledRgbaVectorP>.Instance.ToVector4(
                Configuration.Default,
                pixels[i],
                PixelVectorRepresentation.Unassociated);

            expectedPixels[i] = PixelOperations<ScaledRgbaVectorP>.Instance.FromVector4(
                Configuration.Default,
                expectedVectors[i],
                PixelVectorRepresentation.Unassociated);
        }

        operations.FromVector4(Configuration.Default, expectedVectors, actualPixels, PixelVectorRepresentation.Unassociated);
        Assert.Equal(expectedPixels, actualPixels);

        for (int i = 0; i < length; i++)
        {
            expectedVectors[i] = PixelOperations<ScaledRgbaVectorP>.Instance.ToVector4(Configuration.Default, pixels[i], PixelVectorRepresentation.Associated);
            expectedPixels[i] = PixelOperations<ScaledRgbaVectorP>.Instance.FromVector4(
                Configuration.Default,
                expectedVectors[i],
                PixelVectorRepresentation.Associated);
        }

        operations.FromVector4(Configuration.Default, expectedVectors, actualPixels, PixelVectorRepresentation.Associated);
        Assert.Equal(expectedPixels, actualPixels);
    }

    [Fact]
    public void ErrorDiffusionUsesLogicalUnassociatedError()
    {
        Vector4 background = new(.25F, .25F, .25F, .5F);
        using Image<RgbaVector> unassociated = new(
            4,
            4,
            PixelOperations<RgbaVector>.Instance.FromVector4(Configuration.Default, background, PixelVectorRepresentation.Normalized));

        using Image<ScaledRgbaVectorP> associated = CreateAssociatedImage(unassociated);

        Vector4 source = new(.5F, .5F, .5F, .5F);
        Vector4 transformed = new(.25F, .25F, .25F, .5F);
        RgbaVector unassociatedSource = PixelOperations<RgbaVector>.Instance.FromVector4(Configuration.Default, source, PixelVectorRepresentation.Normalized);
        RgbaVector unassociatedTransformed = PixelOperations<RgbaVector>.Instance.FromVector4(
            Configuration.Default,
            transformed,
            PixelVectorRepresentation.Normalized);

        ScaledRgbaVectorP associatedSource = PixelOperations<ScaledRgbaVectorP>.Instance.FromVector4(
            Configuration.Default,
            source,
            PixelVectorRepresentation.UnassociatedNormalized);

        ScaledRgbaVectorP associatedTransformed = PixelOperations<ScaledRgbaVectorP>.Instance.FromVector4(
            Configuration.Default,
            transformed,
            PixelVectorRepresentation.UnassociatedNormalized);

        ErrorDither.FloydSteinberg.Dither(
            unassociated.Configuration,
            unassociated.Configuration.Compand,
            unassociated.Frames.RootFrame,
            unassociated.Bounds,
            unassociatedSource,
            unassociatedTransformed,
            1,
            1,
            1F);

        ErrorDither.FloydSteinberg.Dither(
            associated.Configuration,
            associated.Configuration.Compand,
            associated.Frames.RootFrame,
            associated.Bounds,
            associatedSource,
            associatedTransformed,
            1,
            1,
            1F);

        AssertEquivalent(unassociated, associated);
    }

    [Fact]
    public void AffineTransformFractionalEdgesMatchNormalPixelConversion()
    {
        using Image<Rgba32> rgba = new(4, 4, new Rgba32(255, 64, 16, 255));
        using Image<Bgra32> bgra = rgba.CloneAs<Bgra32>();
        using Image<Rgb24> rgb = rgba.CloneAs<Rgb24>();

        ApplyProcessor(rgba, ProcessorCase.AffineTransform);
        ApplyProcessor(bgra, ProcessorCase.AffineTransform);
        ApplyProcessor(rgb, ProcessorCase.AffineTransform);

        // Alpha-less output drops fractional coverage after unassociation, just like a normal pixel-format conversion.
        using Image<Bgra32> expectedBgra = rgba.CloneAs<Bgra32>();
        using Image<Rgb24> expectedRgb = rgba.CloneAs<Rgb24>();

        Assert.Equal(rgba.Size, bgra.Size);
        Assert.Equal(rgba.Size, rgb.Size);

        bool foundFractionalCoverage = false;
        for (int y = 0; y < rgba.Height; y++)
        {
            for (int x = 0; x < rgba.Width; x++)
            {
                Rgba32 pixel = rgba[x, y];

                if (pixel.A is > 0 and < 255)
                {
                    foundFractionalCoverage = true;
                    Assert.Equal(new Rgba32(255, 64, 16, pixel.A), pixel);
                }

                Assert.Equal(expectedBgra[x, y], bgra[x, y]);
                Assert.Equal(expectedRgb[x, y], rgb[x, y]);
            }
        }

        Assert.True(foundFractionalCoverage);
    }

    [Fact]
    public void ConvolutionDoesNotObserveColorBehindZeroAlpha()
    {
        using Image<RgbaVector> hiddenColor = new(3, 1);
        using Image<RgbaVector> transparentBlack = new(3, 1);

        hiddenColor[0, 0] = new RgbaVector { R = 1, G = 0, B = 0, A = 0 };
        hiddenColor[1, 0] = new RgbaVector { R = 0, G = 0, B = 1, A = 1 };
        hiddenColor[2, 0] = new RgbaVector { R = 1, G = 0, B = 0, A = 0 };
        transparentBlack[1, 0] = hiddenColor[1, 0];

        ApplyProcessor(hiddenColor, ProcessorCase.Convolution);
        ApplyProcessor(transparentBlack, ProcessorCase.Convolution);

        // Associated filtering makes fully transparent RGB unobservable before the kernel is evaluated.
        for (int x = 0; x < hiddenColor.Width; x++)
        {
            Assert.Equal(transparentBlack[x, 0], hiddenColor[x, 0]);
        }
    }

    private static Image<RgbaVector> CreateTestImage()
    {
        Image<RgbaVector> image = new(8, 8);

        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                float alpha = ((x + (2 * y)) % 3) switch
                {
                    0 => .25F,
                    1 => .5F,
                    _ => 1F
                };

                // Dyadic components and alpha make the initial association round trip exact in binary floating point.
                float red = ((x + y) & 7) / 8F;
                float green = (((3 * x) + y + 1) & 7) / 8F;
                float blue = ((x + (5 * y) + 2) & 7) / 8F;
                image[x, y] = new RgbaVector { R = red, G = green, B = blue, A = alpha };
            }
        }

        return image;
    }

    private static Image<RgbaVector> CreateEntropyCropImage()
    {
        Image<RgbaVector> image = new(8, 8, new RgbaVector { R = 0, G = 0, B = 0, A = 1 });

        for (int y = 2; y < 6; y++)
        {
            for (int x = 2; x < 6; x++)
            {
                image[x, y] = new RgbaVector { R = 1, G = 1, B = 1, A = 1 };
            }
        }

        return image;
    }

    private static Image<ScaledRgbaVectorP> CreateAssociatedImage(Image<RgbaVector> source)
    {
        Image<ScaledRgbaVectorP> image = new(source.Width, source.Height);

        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                Vector4 vector = PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, source[x, y], PixelVectorRepresentation.Normalized);
                vector = Numerics.Premultiply(vector.AsVector128()).AsVector4();
                image[x, y] = PixelOperations<ScaledRgbaVectorP>.Instance.FromVector4(Configuration.Default, vector, PixelVectorRepresentation.Normalized);
            }
        }

        return image;
    }

    private static void ApplyProcessor<TPixel>(Image<TPixel> image, ProcessorCase processor)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (processor == ProcessorCase.Opaque)
        {
            using OpaqueProcessor<TPixel> opaque = new(image.Configuration, image, image.Bounds);
            opaque.Apply(image.Frames.RootFrame);
            return;
        }

        if (processor is ProcessorCase.Convolution2D or ProcessorCase.Convolution2DPreserveAlpha)
        {
            DenseMatrix<float> kernelX = new float[,]
            {
                { -.25F, 0, .25F },
                { -.5F, 0, .5F },
                { -.25F, 0, .25F }
            };
            DenseMatrix<float> kernelY = new float[,]
            {
                { -.25F, -.5F, -.25F },
                { 0, 0, 0 },
                { .25F, .5F, .25F }
            };

            using Convolution2DProcessor<TPixel> convolution = new(
                image.Configuration,
                kernelX,
                kernelY,
                processor == ProcessorCase.Convolution2DPreserveAlpha,
                image,
                image.Bounds);

            convolution.Apply(image.Frames.RootFrame);
            return;
        }

        if (processor is ProcessorCase.Convolution2Pass or ProcessorCase.Convolution2PassPreserveAlpha)
        {
            float[] kernel = [.25F, .5F, .25F];
            using Convolution2PassProcessor<TPixel> convolution = new(
                image.Configuration,
                kernel,
                processor == ProcessorCase.Convolution2PassPreserveAlpha,
                image,
                image.Bounds,
                BorderWrappingMode.Repeat,
                BorderWrappingMode.Repeat);

            convolution.Apply(image.Frames.RootFrame);
            return;
        }

        image.Mutate(context =>
        {
            switch (processor)
            {
                case ProcessorCase.Invert:
                    context.Invert();
                    break;
                case ProcessorCase.ColorMatrix:
                    ColorMatrix matrix = new()
                    {
                        M11 = .5F,
                        M22 = .5F,
                        M33 = .5F,
                        M41 = .25F,
                        M42 = .25F,
                        M43 = .25F,
                        M14 = .125F,
                        M24 = .125F,
                        M34 = .125F,
                        M44 = .5F
                    };

                    context.Filter(matrix);
                    break;
                case ProcessorCase.Convolution:
                    context.Convolve(new float[,] { { .25F, .5F, .25F } });
                    break;
                case ProcessorCase.ConvolutionPreserveAlpha:
                    context.Convolve(new float[,] { { .25F, .5F, .25F } }, true);
                    break;
                case ProcessorCase.Median:
                    context.MedianBlur(1, false);
                    break;
                case ProcessorCase.MedianPreserveAlpha:
                    context.MedianBlur(1, true);
                    break;
                case ProcessorCase.BokehBlur:
                    context.BokehBlur(2, 2, 2F);
                    break;
                case ProcessorCase.OilPaint:
                    context.OilPaint(4, 3);
                    break;
                case ProcessorCase.HistogramGlobal:
                    context.HistogramEqualization(CreateHistogramOptions(HistogramEqualizationMethod.Global));
                    break;
                case ProcessorCase.HistogramAdaptiveSlidingWindow:
                    context.HistogramEqualization(CreateHistogramOptions(HistogramEqualizationMethod.AdaptiveSlidingWindow));
                    break;
                case ProcessorCase.HistogramAdaptiveTileInterpolation:
                    context.HistogramEqualization(CreateHistogramOptions(HistogramEqualizationMethod.AdaptiveTileInterpolation));
                    break;
                case ProcessorCase.HistogramAutoLevel:
                    context.HistogramEqualization(CreateHistogramOptions(HistogramEqualizationMethod.AutoLevel));
                    break;
                case ProcessorCase.HistogramAutoLevelSeparateChannels:
                    HistogramEqualizationOptions options = CreateHistogramOptions(HistogramEqualizationMethod.AutoLevel);
                    options.SyncChannels = false;
                    context.HistogramEqualization(options);
                    break;
                case ProcessorCase.ResizeCompanded:
                    context.Resize(new ResizeOptions
                    {
                        Size = new Size(5, 5),
                        Sampler = KnownResamplers.Box,
                        Compand = true,
                        PremultiplyAlpha = true
                    });
                    break;
                case ProcessorCase.ResizeUnassociated:
                    context.Resize(new ResizeOptions
                    {
                        Size = new Size(5, 5),
                        Sampler = KnownResamplers.Box,
                        PremultiplyAlpha = false
                    });
                    break;
                case ProcessorCase.AffineTransform:
                    context.Transform(image.Bounds, Matrix3x2.CreateTranslation(.5F, .5F), image.Size, KnownResamplers.Bicubic);
                    break;
                case ProcessorCase.ProjectiveTransform:
                    context.Transform(image.Bounds, Matrix4x4.CreateTranslation(.5F, .5F, 0), image.Size, KnownResamplers.Bicubic);
                    break;
                case ProcessorCase.OrderedDither:
                    context.Dither(KnownDitherings.Bayer4x4);
                    break;
                case ProcessorCase.EntropyCrop:
                    context.EntropyCrop(.5F);
                    break;
            }
        });
    }

    private static HistogramEqualizationOptions CreateHistogramOptions(HistogramEqualizationMethod method)
        => new()
        {
            Method = method,
            LuminanceLevels = 16,
            NumberOfTiles = 2
        };

    /// <summary>
    /// Compares logical colors after both alpha representations use the same sixteen-bit destination.
    /// </summary>
    /// <typeparam name="TPixel">The associated source format.</typeparam>
    /// <param name="unassociated">The processed straight colors.</param>
    /// <param name="associated">The processed associated colors.</param>
    private static void AssertEquivalent<TPixel>(Image<RgbaVector> unassociated, Image<TPixel> associated)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Materialize both representations through the same 16-bit logical-color boundary. Their floating-point storage paths
        // can differ by one rounding operation when associated results are unassociated for RgbaVector storage.
        using Image<Rgba64> expected = unassociated.CloneAs<Rgba64>();
        using Image<Rgba64> actual = associated.CloneAs<Rgba64>();

        Assert.Equal(expected.Size, actual.Size);

        for (int y = 0; y < expected.Height; y++)
        {
            for (int x = 0; x < expected.Width; x++)
            {
                Assert.Equal(expected[x, y], actual[x, y]);
            }
        }
    }

    public enum ProcessorCase
    {
        Opaque,
        Invert,
        ColorMatrix,
        Convolution,
        ConvolutionPreserveAlpha,
        Convolution2D,
        Convolution2DPreserveAlpha,
        Convolution2Pass,
        Convolution2PassPreserveAlpha,
        Median,
        MedianPreserveAlpha,
        BokehBlur,
        OilPaint,
        HistogramGlobal,
        HistogramAdaptiveSlidingWindow,
        HistogramAdaptiveTileInterpolation,
        HistogramAutoLevel,
        HistogramAutoLevelSeparateChannels,
        ResizeCompanded,
        ResizeUnassociated,
        AffineTransform,
        ProjectiveTransform,
        OrderedDither,
        EntropyCrop
    }
}
