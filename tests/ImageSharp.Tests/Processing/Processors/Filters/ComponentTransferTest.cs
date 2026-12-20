// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Filters;
using SixLabors.ImageSharp.Tests.TestUtilities;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;

namespace SixLabors.ImageSharp.Tests.Processing.Processors.Filters;

/// <summary>
/// Tests <see cref="ComponentTransferFunction"/> and <see cref="ComponentTransferProcessor"/>.
/// </summary>
[Trait("Category", "Processors")]
[GroupOutput("Filters")]
public class ComponentTransferTest
{
    /// <summary>
    /// The common pixel formats tested across straight and premultiplied representations.
    /// </summary>
    public const PixelTypes CommonPixelTypes =
        PixelTypes.Rgba32 |
        PixelTypes.Bgra32 |
        PixelTypes.Rgba32P;

    /// <summary>
    /// The reference images used by component transfer validation tests.
    /// </summary>
    public static readonly string[] InputImages =
    [
        TestImages.Png.CalliphoraPartial,
        TestImages.Png.Ducky
    ];

    private static readonly ApproximateFloatComparer FloatComparer = new(1e-5F);

    /// <summary>
    /// Verifies linear component transfer against reference outputs.
    /// </summary>
    /// <typeparam name="TPixel">The target pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithFileCollection(nameof(InputImages), PixelTypes.Rgba32)]
    [WithTestPatternImages(48, 48, PixelTypes.Rgba32)]
    public void ApplyLinearFilter<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
        => provider.RunValidatingProcessorTest(
            x => x.ComponentTransfer(new LinearComponentTransferFunction(0.5F, 0.25F)));

    /// <summary>
    /// Verifies gamma component transfer against reference outputs.
    /// </summary>
    /// <typeparam name="TPixel">The target pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithFileCollection(nameof(InputImages), PixelTypes.Rgba32)]
    [WithTestPatternImages(48, 48, PixelTypes.Rgba32)]
    public void ApplyGammaFilter<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
        => provider.RunValidatingProcessorTest(
            x => x.ComponentTransfer(new GammaComponentTransferFunction(1.5F, 2.2F, 0.05F)));

    /// <summary>
    /// Verifies lookup-table component transfer against reference outputs.
    /// </summary>
    /// <typeparam name="TPixel">The target pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithFileCollection(nameof(InputImages), PixelTypes.Rgba32)]
    [WithTestPatternImages(48, 48, PixelTypes.Rgba32)]
    public void ApplyTableFilter<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
        => provider.RunValidatingProcessorTest(
            x => x.ComponentTransfer(new TableComponentTransferFunction([0F, 1F, 0.5F])));

    /// <summary>
    /// Verifies discrete step component transfer against reference outputs.
    /// </summary>
    /// <typeparam name="TPixel">The target pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithFileCollection(nameof(InputImages), PixelTypes.Rgba32)]
    [WithTestPatternImages(48, 48, PixelTypes.Rgba32)]
    public void ApplyDiscreteFilter<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
        => provider.RunValidatingProcessorTest(
            x => x.ComponentTransfer(new DiscreteComponentTransferFunction([0F, 0.33F, 0.67F, 1F])));

    /// <summary>
    /// Verifies that bounded component transfer modifies only pixels inside the target rectangle.
    /// </summary>
    /// <typeparam name="TPixel">The target pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithFileCollection(nameof(InputImages), PixelTypes.Rgba32)]
    [WithTestPatternImages(48, 48, PixelTypes.Rgba32)]
    public void ApplyComponentTransferInBox<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
        => provider.RunRectangleConstrainedValidatingProcessorTest(
            (x, b) => x.ComponentTransfer(
                new GammaComponentTransferFunction(1.5F, 2F, 0.05F),
                new TableComponentTransferFunction([0F, 1F, 0.5F]),
                new LinearComponentTransferFunction(0.5F, 0.25F),
                new DiscreteComponentTransferFunction([0.25F, 0.75F, 1F]),
                b));

    /// <summary>
    /// Verifies that <see cref="ComponentTransferProcessor"/> produces consistent results across pixel formats.
    /// </summary>
    /// <typeparam name="TPixel">The target pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithFile(TestImages.Png.CalliphoraPartial, CommonPixelTypes)]
    public void ComponentTransfer_IsNotBoundToSinglePixelType<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
        => provider.RunValidatingProcessorTest(
            x => x.ComponentTransfer(
                new LinearComponentTransferFunction(0.5F, 0.25F),
                new GammaComponentTransferFunction(1F, 2F, 0F),
                new TableComponentTransferFunction([0F, 1F, 0.5F]),
                new DiscreteComponentTransferFunction([0.25F, 0.75F, 1F])),
            appendPixelTypeToFileName: false);

    /// <summary>
    /// Verifies that <see cref="ComponentTransferProcessor"/> produces identical output on discontiguous buffers.
    /// </summary>
    /// <typeparam name="TPixel">The target pixel format.</typeparam>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithTestPatternImages(70, 120, PixelTypes.Rgba32)]
    public void ComponentTransferProcessor_WorksWithDiscoBuffers<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
        => provider.RunBufferCapacityLimitProcessorTest(
            37,
            c => c.ComponentTransfer(
                new GammaComponentTransferFunction(1.5F, 2F, 0.05F),
                new TableComponentTransferFunction([0F, 1F, 0.5F]),
                new LinearComponentTransferFunction(0.5F, 0.25F),
                new DiscreteComponentTransferFunction([0.2F, 0.8F])));

    /// <summary>
    /// Verifies that <see cref="ComponentTransferProcessor"/> matches W3C equations across SIMD feature sets.
    /// </summary>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithSolidFilledImages(1, 3, 200, 128, 64, 192, PixelTypes.Rgba32)]
    [WithTestPatternImages(7, 3, PixelTypes.Rgba32)]
    [WithTestPatternImages(17, 3, PixelTypes.Rgba32)]
    [WithTestPatternImages(259, 3, PixelTypes.Rgba32)]
    [WithFile(TestImages.Png.Ducky, PixelTypes.Rgba32)]
    public void ComponentTransfer_MatchesReferenceEquationsAcrossSimdFeatureSets(TestImageProvider<Rgba32> provider)
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            CheckRgba32Simd,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic,
            provider);

    /// <summary>
    /// Verifies HDR preservation and reference-equation parity on an EXR image across SIMD feature sets.
    /// </summary>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithFile(TestImages.Exr.UncompressedFloatRgb, PixelTypes.RgbaVector)]
    public void ComponentTransfer_HdrImage_MatchesReferenceEquationsAcrossSimdFeatureSets(TestImageProvider<RgbaVector> provider)
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            CheckHdrSimd,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic,
            provider);

    /// <summary>
    /// Verifies that span <see cref="ComponentTransferFunction.Apply(Span{float})"/> matches scalar evaluation across SIMD feature sets.
    /// </summary>
    [Fact]
    public void ComponentTransferFunction_SpanApply_MatchesScalarAcrossSimdFeatureSets()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            CheckSpanApply,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Verifies properties, value equality, hash codes, and string formatting on all built-in transfer functions.
    /// </summary>
    [Fact]
    public void Functions_PropertiesEqualityAndFormatting()
    {
        LinearComponentTransferFunction linearA = new(0.5F, -0F);
        LinearComponentTransferFunction linearB = new(0.5F, 0F);
        GammaComponentTransferFunction gammaA = new(2F, -0F, 0.1F);
        GammaComponentTransferFunction gammaB = new(2F, 0F, 0.1F);
        float[] backing = [0F, 0.5F, 1F];
        TableComponentTransferFunction tableA = new(backing);
        TableComponentTransferFunction tableB = new([0F, 0.5F, 1F]);
        DiscreteComponentTransferFunction discreteA = new(backing);
        DiscreteComponentTransferFunction discreteB = new([0F, 0.5F, 1F]);

        Assert.Equal(0.5F, linearA.Slope);
        Assert.Equal(0F, linearA.Intercept);
        Assert.Equal(linearA, linearB);
        Assert.Equal(linearA.GetHashCode(), linearB.GetHashCode());
        Assert.Equal("LinearComponentTransferFunction(0.5, 0)", linearA.ToString());
        Assert.False(linearA.Equals(null));

        Assert.Equal(2F, gammaA.Amplitude);
        Assert.Equal(0F, gammaA.Exponent);
        Assert.Equal(0.1F, gammaA.Offset);
        Assert.Equal(gammaA, gammaB);
        Assert.Equal(gammaA.GetHashCode(), gammaB.GetHashCode());
        Assert.Equal("GammaComponentTransferFunction(2, 0, 0.1)", gammaA.ToString());
        Assert.False(gammaA.Equals(null));

        Assert.Equal(backing, tableA.TableValues.ToArray());
        Assert.Equal(tableA, tableB);
        Assert.Equal(tableA.GetHashCode(), tableB.GetHashCode());
        Assert.Equal("TableComponentTransferFunction(Length=3)", tableA.ToString());
        Assert.False(tableA.Equals(null));
        Assert.False(tableA.Equals(discreteA));

        Assert.Equal(backing, discreteA.TableValues.ToArray());
        Assert.Equal(discreteA, discreteB);
        Assert.Equal(discreteA.GetHashCode(), discreteB.GetHashCode());
        Assert.Equal("DiscreteComponentTransferFunction(Length=3)", discreteA.ToString());
        Assert.False(discreteA.Equals(null));
    }

    /// <summary>
    /// Verifies argument validation on all transfer function and processor constructors.
    /// </summary>
    [Fact]
    public void Functions_ValidateInputs()
    {
        Assert.Throws<ArgumentNullException>(() => new TableComponentTransferFunction(null));
        Assert.Throws<ArgumentNullException>(() => new DiscreteComponentTransferFunction(null));
        Assert.Throws<ArgumentException>(() => new TableComponentTransferFunction(ReadOnlyMemory<float>.Empty));
        Assert.Throws<ArgumentException>(() => new DiscreteComponentTransferFunction(ReadOnlyMemory<float>.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TableComponentTransferFunction([0F, float.NaN]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TableComponentTransferFunction([float.PositiveInfinity]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DiscreteComponentTransferFunction([float.NegativeInfinity]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LinearComponentTransferFunction(float.NaN, 0F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LinearComponentTransferFunction(1F, float.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GammaComponentTransferFunction(float.NaN, 1F, 0F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GammaComponentTransferFunction(1F, float.NegativeInfinity, 0F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GammaComponentTransferFunction(1F, 1F, float.NaN));
        Assert.Throws<ArgumentNullException>(() => new ComponentTransferProcessor(null));
    }

    /// <summary>
    /// Verifies exact step-boundary selection in <see cref="DiscreteComponentTransferFunction"/>.
    /// </summary>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithSolidFilledImages(19, 1, 84, 85, 255, 255, PixelTypes.Rgba32)]
    public void ComponentTransfer_DiscreteBoundaries_AreExact(TestImageProvider<Rgba32> provider)
    {
        // R: 84/255 < 1/3 gives 0. G: 85/255 == 1/3 gives 0.5 (128). B: 255/255 == 1 gives 1 (255).
        using Image<Rgba32> actual = provider.GetImage();
        using Image<Rgba32> expected = new(actual.Width, actual.Height, new Rgba32(0, 128, 255, 255));

        actual.Mutate(x => x.ComponentTransfer(new DiscreteComponentTransferFunction([0F, 0.5F, 1F])));

        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    /// <summary>
    /// Verifies zero parameters, negative exponents at base zero, and wide finite lookup tables.
    /// </summary>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithSolidFilledImages(19, 1, 0, 0, 0, 255, PixelTypes.Rgba32)]
    public void ComponentTransfer_EdgeCases_HandleZeroParametersNegativeExponentsAndWideTables(TestImageProvider<Rgba32> provider)
    {
        using Image<Rgba32> actual = provider.GetImage();
        using Image<Rgba32> expected = new(actual.Width, actual.Height, new Rgba32(255, 0, 255, 128));

        // R: 0^-1 = +Infinity maps to 255. G: -1 * 0^-1 = -Infinity maps to 0.
        // B: wide finite table at 0 avoids (upper - lower) * 0 overflow and maps to 255.
        // A: amplitude=0 produces constant 0.5 (128) even with negative exponent at 0.
        actual.Mutate(x => x.ComponentTransfer(
            new GammaComponentTransferFunction(1F, -1F, 0F),
            new GammaComponentTransferFunction(-1F, -1F, 0F),
            new TableComponentTransferFunction([float.MaxValue, -float.MaxValue]),
            new GammaComponentTransferFunction(0F, -2F, 0.5F)));

        ImageComparer.Exact.VerifySimilarity(expected, actual);

        using Image<RgbaVector> constantActual = new(19, 1, new RgbaVector { R = 0F, G = 0.5F, B = 0.25F, A = 1F });
        using Image<RgbaVector> constantExpected = new(19, 1, new RgbaVector { R = 0.3F, G = 0.75F, B = 0.2F, A = 0.6F });

        constantActual.Mutate(x => x.ComponentTransfer(
            new GammaComponentTransferFunction(0F, -2F, 0.3F),
            new GammaComponentTransferFunction(0.25F, 0F, 0.5F),
            new TableComponentTransferFunction([0.2F]),
            new LinearComponentTransferFunction(0F, 0.6F)));

        ImageComparer.Exact.VerifySimilarity(constantExpected, constantActual);
    }

    /// <summary>
    /// Verifies custom subclasses that override scalar or span evaluation.
    /// </summary>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithSolidFilledImages(19, 1, 102, 100, 128, 255, PixelTypes.Rgba32)]
    public void ComponentTransfer_CustomSubclasses_SupportScalarAndSpanOverrides(TestImageProvider<Rgba32> provider)
    {
        using Image<Rgba32> actual = provider.GetImage();
        using Image<Rgba32> expected = new(actual.Width, actual.Height, new Rgba32(153, 50, 128, 255));

        actual.Mutate(x => x.ComponentTransfer(
            new ScalarInvertTransferFunction(),
            new SpanHalveTransferFunction(),
            null,
            null));

        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    /// <summary>
    /// Verifies that premultiplied pixels unassociate before transfer and reassociate afterward.
    /// </summary>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithSolidFilledImages(19, 1, 170, 0, 0, 128, PixelTypes.Rgba32P)]
    public void ComponentTransfer_UnassociatesPremultipliedPixels(TestImageProvider<Rgba32P> provider)
    {
        // Straight (170, 0, 0, 128) packs to premultiplied (85, 0, 0, 128).
        // Unassociated R = 85 / 128 < 2/3 selects 0.5 from discrete(0, 0.5, 1). Inverted alpha is 127/255.
        using Image<Rgba32P> actual = provider.GetImage();
        Rgba32P expectedPixel = PixelOperations<Rgba32P>.Instance.FromVector4(
            Configuration.Default,
            new Vector4(0.5F, 0F, 0F, 127F / 255F),
            PixelVectorRepresentation.UnassociatedNormalized);

        using Image<Rgba32P> expected = new(actual.Width, actual.Height, expectedPixel);

        actual.Mutate(x => x.ComponentTransfer(
            new DiscreteComponentTransferFunction([0F, 0.5F, 1F]),
            null,
            null,
            new TableComponentTransferFunction([1F, 0F])));

        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    /// <summary>
    /// Verifies that transparent premultiplied pixels receive transferred alpha values.
    /// </summary>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithSolidFilledImages(19, 1, 0, 0, 0, 0, PixelTypes.Rgba32P)]
    public void ComponentTransfer_TransformsTransparentPremultipliedPixels(TestImageProvider<Rgba32P> provider)
    {
        using Image<Rgba32P> actual = provider.GetImage();
        using Image<Rgba32P> expected = new(actual.Width, actual.Height, new Rgba32P(0, 0, 0, 255));

        actual.Mutate(x => x.ComponentTransfer(
            null,
            null,
            null,
            new TableComponentTransferFunction([1F, 0F])));

        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    /// <summary>
    /// Verifies that disjoint or empty target rectangles do nothing and partial rectangles clip to the image bounds.
    /// </summary>
    /// <param name="provider">The test image provider.</param>
    [Theory]
    [WithTestPatternImages(20, 12, PixelTypes.Rgba32)]
    public void ComponentTransfer_OutOfBoundsAndDisjointRectangles_AreClippedOrNoOp(TestImageProvider<Rgba32> provider)
    {
        using Image<Rgba32> source = provider.GetImage();

        using (Image<Rgba32> disjoint = source.Clone())
        {
            disjoint.Mutate(x => x.ComponentTransfer(new LinearComponentTransferFunction(0F, 1F), new Rectangle(40, 40, 10, 10)));
            disjoint.Mutate(x => x.ComponentTransfer(new LinearComponentTransferFunction(0F, 1F), Rectangle.Empty));
            ImageComparer.Exact.VerifySimilarity(source, disjoint);
        }

        using Image<Rgba32> clipped = source.Clone();
        using Image<Rgba32> expected = source.Clone();
        clipped.Mutate(x => x.ComponentTransfer(new LinearComponentTransferFunction(0F, 1F), new Rectangle(-5, -3, 12, 8)));
        expected.Mutate(x => x.ComponentTransfer(new LinearComponentTransferFunction(0F, 1F), new Rectangle(0, 0, 7, 5)));

        ImageComparer.Exact.VerifySimilarity(expected, clipped);
    }

    /// <summary>
    /// Verifies that <see cref="ComponentTransferProcessor"/> matches the independent W3C equations across SIMD feature sets.
    /// </summary>
    /// <param name="serializedProvider">The serialized image provider passed through <see cref="FeatureTestRunner"/>.</param>
    private static void CheckRgba32Simd(string serializedProvider)
    {
        TestImageProvider<Rgba32> provider = FeatureTestRunner.DeserializeForXunit<TestImageProvider<Rgba32>>(serializedProvider);
        using Image<Rgba32> source = provider.GetImage();
        using Image<Rgba32> actual = source.Clone();
        using Image<Rgba32> expected = new(source.Width, source.Height);

        actual.Mutate(ctx => ctx.ComponentTransfer(
            new GammaComponentTransferFunction(2F, 2F, 0.1F),
            new TableComponentTransferFunction([0F, 1F, 0.5F]),
            new LinearComponentTransferFunction(0.5F, 0.2F),
            new DiscreteComponentTransferFunction([0.2F, 0.5F, 0.8F])));

        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                Rgba32 pixel = source[x, y];
                float r = pixel.R / 255F;
                float g = pixel.G / 255F;
                float b = pixel.B / 255F;
                float a = pixel.A / 255F;

                // Computes independent reference results directly from the W3C Filter Effects equations.
                float er = (2F * r * r) + 0.1F;
                float eg = g < 0.5F ? 2F * g : 1F - (g - 0.5F);
                float eb = (0.5F * b) + 0.2F;
                float ea = a < (1F / 3F) ? 0.2F : a < (2F / 3F) ? 0.5F : 0.8F;

                expected[x, y] = PixelOperations<Rgba32>.Instance.FromVector4(
                    Configuration.Default,
                    new Vector4(er, eg, eb, ea),
                    PixelVectorRepresentation.Normalized);
            }
        }

        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    /// <summary>
    /// Verifies HDR extended-range preservation and reference-equation parity on a floating-point EXR image across SIMD feature sets.
    /// </summary>
    /// <param name="serializedProvider">The serialized HDR image provider passed through <see cref="FeatureTestRunner"/>.</param>
    private static void CheckHdrSimd(string serializedProvider)
    {
        TestImageProvider<RgbaVector> provider = FeatureTestRunner.DeserializeForXunit<TestImageProvider<RgbaVector>>(serializedProvider);
        using Image<RgbaVector> source = provider.GetImage();

        // A 129-pixel width exercises full SIMD blocks plus a scalar remainder on a real HDR photograph.
        source.Mutate(x => x.Resize(129, 17));

        // All-null must be a bit-exact no-op.
        using (Image<RgbaVector> noOp = source.Clone())
        {
            noOp.Mutate(x => x.ComponentTransfer(null, null, null, null));
            ImageComparer.Exact.VerifySimilarity(source, noOp);
        }

        // Mixed null channels must leave untouched HDR channels bit-identical and scale Red without a clamp.
        using (Image<RgbaVector> mixed = source.Clone())
        using (Image<RgbaVector> expectedMixed = source.Clone())
        {
            mixed.Mutate(x => x.ComponentTransfer(new LinearComponentTransferFunction(2F, 0F), null, null, null));

            for (int y = 0; y < expectedMixed.Height; y++)
            {
                for (int x = 0; x < expectedMixed.Width; x++)
                {
                    RgbaVector p = expectedMixed[x, y];
                    expectedMixed[x, y] = new RgbaVector { R = p.R * 2F, G = p.G, B = p.B, A = p.A };
                }
            }

            ImageComparer.Exact.VerifySimilarity(expectedMixed, mixed);
        }

        // Verifies unclamped HDR outputs (with negative and > 1 values) for Linear, Gamma, Table, and Discrete.
        using Image<RgbaVector> hdr = source.Clone();
        hdr.Mutate(x => x.ComponentTransfer(
            new LinearComponentTransferFunction(2F, -0.5F),
            new GammaComponentTransferFunction(2F, 2F, -0.25F),
            new TableComponentTransferFunction([-5F, 5F]),
            new DiscreteComponentTransferFunction([0.25F, 0.75F])));

        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                RgbaVector s = source[x, y];
                float er = (s.R * 2F) - 0.5F;
                float eg = (2F * MathF.CopySign(s.G * s.G, s.G)) - 0.25F;
                float clampedB = Math.Clamp(s.B, 0F, 1F);
                float eb = ((1F - clampedB) * -5F) + (clampedB * 5F);
                float ea = Math.Clamp(s.A, 0F, 1F) < 0.5F ? 0.25F : 0.75F;

                Assert.Equal(
                    new Vector4(er, eg, eb, ea),
                    PixelOperations<RgbaVector>.Instance.ToVector4(Configuration.Default, hdr[x, y], PixelVectorRepresentation.Native),
                    FloatComparer);
            }
        }
    }

    /// <summary>
    /// Verifies direct <see cref="ComponentTransferFunction.Apply(Span{float})"/> SIMD evaluation against scalar
    /// <see cref="ComponentTransferFunction.Apply(float)"/> and independent formulas across lengths and IEEE edge inputs.
    /// </summary>
    private static void CheckSpanApply()
    {
        ReadOnlySpan<int> lengths = [0, 1, 3, 4, 7, 8, 15, 16, 17, 33];
        ReadOnlySpan<float> samples = [-2F, -0.5F, -0F, 0F, 0.25F, 0.5F, 0.75F, 1F, 1.5F, 2.5F, float.NaN, float.PositiveInfinity, float.NegativeInfinity];
        GammaComponentTransferFunction generalGamma = new(2F, 2.2F, 0.1F);
        GammaComponentTransferFunction zeroExponentGamma = new(2F, 0F, 0.1F);
        ComponentTransferFunction[] functions =
        [
            new LinearComponentTransferFunction(2F, -0.5F),
            new LinearComponentTransferFunction(0F, 0.4F),
            generalGamma,
            zeroExponentGamma,
            new GammaComponentTransferFunction(1F, -1F, 0F),
            new TableComponentTransferFunction([0F, 1F]),
            new TableComponentTransferFunction([-5F, 5F, 2F]),
            new TableComponentTransferFunction([2.5F]),
            new DiscreteComponentTransferFunction([-2F, 0.5F, 4F]),
            new DiscreteComponentTransferFunction([3.5F]),
        ];

        // Zero exponent must preserve the sign of negative HDR inputs under the symmetric curve.
        Assert.Equal(-1.9F, zeroExponentGamma.Apply(-0.5F), FloatComparer);
        Assert.Equal(2.1F, zeroExponentGamma.Apply(0.5F), FloatComparer);

        // Verifies PowerKind.General (exponent 2.2F) against independent MathF.Pow on finite inputs.
        foreach (float input in samples)
        {
            if (float.IsFinite(input))
            {
                float expected = (2F * MathF.CopySign(MathF.Pow(MathF.Abs(input), 2.2F), input)) + 0.1F;
                Assert.Equal(expected, generalGamma.Apply(input), new ApproximateFloatComparer(MathF.Max(1e-4F, MathF.Abs(expected) * 5e-4F)));
            }
        }

        foreach (ComponentTransferFunction function in functions)
        {
            foreach (int length in lengths)
            {
                float[] actual = new float[length];
                for (int i = 0; i < length; i++)
                {
                    actual[i] = samples[i % samples.Length];
                }

                function.Apply(actual);

                for (int i = 0; i < length; i++)
                {
                    float input = samples[i % samples.Length];
                    Assert.Equal(function.Apply(input), actual[i], FloatComparer);
                }
            }
        }
    }

    /// <summary>
    /// Custom transfer function that overrides only scalar <see cref="ComponentTransferFunction.Apply(float)"/>.
    /// </summary>
    private sealed class ScalarInvertTransferFunction : ComponentTransferFunction
    {
        /// <inheritdoc />
        public override float Apply(float value)
            => 1F - value;
    }

    /// <summary>
    /// Custom transfer function that overrides vectorized <see cref="ComponentTransferFunction.Apply(Span{float})"/>.
    /// </summary>
    private sealed class SpanHalveTransferFunction : ComponentTransferFunction
    {
        /// <inheritdoc />
        public override float Apply(float value)
            => value * 0.5F;

        /// <inheritdoc />
        public override void Apply(Span<float> values)
        {
            for (int i = 0; i < values.Length; i++)
            {
                values[i] *= 0.5F;
            }
        }
    }
}
