// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.ColorProfiles.Companding;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Filters;
using SixLabors.ImageSharp.Processing.Processors.Normalization;
using SixLabors.ImageSharp.Processing.Processors.Quantization;

namespace SixLabors.ImageSharp.Tests.ColorProfiles;

/// <summary>
/// Verifies global sRGB companding across pixel operations, pixel blenders, configuration views, and image processors.
/// </summary>
public class GlobalCompandingTests
{
    private static readonly int[] TestLengths = [0, 1, 3, 17, 63, 64, 65];

    /// <summary>
    /// Checks the mean of black and white in a one-color palette. Half intensity in linear RGB is 188 in sRGB.
    /// </summary>
    /// <param name="compand">Whether to average in linear RGB.</param>
    /// <param name="expected">The expected sRGB value.</param>
    [Theory]
    [InlineData(false, 128)]
    [InlineData(true, 188)]
    public void QuantizersAverageColorsInTheSelectedSpace(bool compand, byte expected)
    {
        QuantizerOptions options = new() { MaxColors = 1, Dither = null };
        using Image<Rgba32> source = new(2, 1);
        source[0, 0] = new Rgba32(0, 0, 0, 192);

        // A half-byte alpha mean distinguishes the tree's rounding from Wu's rounding to even.
        source[1, 0] = new Rgba32(255, 255, 255, 193);

        foreach (IQuantizer quantizer in new IQuantizer[] { new HexadecatreeQuantizer(options), new WuQuantizer(options) })
        {
            using Image<Rgba32> result = source.Clone(ctx => ctx.SetGraphicsOptions(o => o.Compand = compand).Quantize(quantizer));
            byte alpha = quantizer is HexadecatreeQuantizer ? (byte)193 : (byte)192;
            Rgba32 mean = new(expected, expected, expected, alpha);
            Assert.Equal(mean, result[0, 0]);
            Assert.Equal(mean, result[1, 0]);
        }
    }

    /// <summary>
    /// Checks that unpacking expands RGB before association and preserves the requested units.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="provider">The test format and its native range.</param>
    [Theory]
    [WithBlankImages(1, 1, PixelTypes.All)]
    public void BulkUnpackCompandingMatchesReferenceAcrossPixelFamilies<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Configuration companded = provider.Configuration;
        companded.SetGraphicsOptions(o => o.Compand = true);

        PixelOperations<TPixel> ops = PixelOperations<TPixel>.Instance;
        PixelTypeInfo info = TPixel.GetPixelTypeInfo();
        (Vector4 scale, Vector4 offset, float tolerance) = GetNativeRange(provider.PixelType);
        (PixelVectorRepresentation Representation, bool Native, bool Associated)[] representations = GetRepresentations(info.AlphaRepresentation);

        foreach (int length in TestLengths)
        {
            TPixel[] source = CreateTestPixels<TPixel>(companded, length);
            Vector4[] straight = new Vector4[length];
            Vector4[] actual = new Vector4[length];
            ops.ToVector4WithoutCompanding(companded, source, straight, PixelVectorRepresentation.UnassociatedNormalized);

            foreach ((PixelVectorRepresentation representation, bool native, bool associated) in representations)
            {
                ops.ToVector4(companded, source, actual, representation);
                for (int i = 0; i < length; i++)
                {
                    Vector4 expected = SRgbCompanding.Expand(straight[i], info.ColorRange);
                    if (associated)
                    {
                        expected = AssociateClamped(expected);
                    }

                    if (native)
                    {
                        expected = Vector4.MultiplyAddEstimate(expected, scale, offset);
                    }

                    AssertVectorsClose(expected, actual[i], native ? tolerance : 2e-5F);
                    Assert.Equal(ops.ToVector4(companded, source[i], representation), actual[i]);
                }
            }
        }
    }

    /// <summary>
    /// Checks that packing compresses straight RGB and handles negative alpha from resampling.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="provider">The test format and its native range.</param>
    [Theory]
    [WithBlankImages(1, 1, PixelTypes.All)]
    public void BulkPackCompandingMatchesReferenceAndHandlesNegativeAlphaAcrossPixelFamilies<TPixel>(TestImageProvider<TPixel> provider)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Configuration companded = provider.Configuration;
        companded.SetGraphicsOptions(o => o.Compand = true);

        PixelOperations<TPixel> ops = PixelOperations<TPixel>.Instance;
        PixelTypeInfo info = TPixel.GetPixelTypeInfo();
        (Vector4 scale, Vector4 offset, _) = GetNativeRange(provider.PixelType);
        (PixelVectorRepresentation Representation, bool Native, bool Associated)[] representations = GetRepresentations(info.AlphaRepresentation);
        Vector4[] pattern =
        [
            new(0.2F, 0.5F, 0.8F, 1F),
            new(0.1F, 0.25F, 0.4F, 0.5F),
            new(0.05F, 0.15F, 0.2F, 0.25F),
            new(0.5F, 0.2F, 0.1F, -0.5F),
            new(0.3F, 0.4F, 0.5F, 0F),
            Vector4.Zero,
        ];

        foreach (int length in TestLengths)
        {
            Vector4[] input = new Vector4[length];
            Vector4[] reference = new Vector4[length];
            TPixel[] expected = new TPixel[length];
            TPixel[] actual = new TPixel[length];

            foreach ((PixelVectorRepresentation representation, bool native, bool associated) in representations)
            {
                for (int i = 0; i < length; i++)
                {
                    Vector4 straight = pattern[i % pattern.Length];
                    Vector4 value = straight;
                    Vector4 compressed = SRgbCompanding.Compress(straight, info.ColorRange);
                    if (associated)
                    {
                        if (straight.W > 0F)
                        {
                            value = AssociateClamped(straight);
                            compressed = AssociateClamped(compressed);
                        }
                        else
                        {
                            // Pass the original RGB and nonpositive alpha to the operation.
                            // A straight destination retains RGB. Associated storage clears it.
                            compressed = info.AlphaRepresentation == PixelAlphaRepresentation.Associated
                                ? Vector4.Zero
                                : new Vector4(compressed.X, compressed.Y, compressed.Z, 0F);
                        }
                    }

                    input[i] = native ? Vector4.MultiplyAddEstimate(value, scale, offset) : value;
                    reference[i] = compressed;
                }

                PixelVectorRepresentation normalized = associated
                    ? PixelVectorRepresentation.AssociatedNormalized
                    : PixelVectorRepresentation.UnassociatedNormalized;

                ops.FromVector4WithoutCompanding(companded, reference, expected, normalized);
                ops.FromVector4(companded, input, actual, representation);

                for (int i = 0; i < length; i++)
                {
                    AssertVectorsClose(
                        ops.ToVector4WithoutCompanding(companded, expected[i], PixelVectorRepresentation.UnassociatedNormalized),
                        ops.ToVector4WithoutCompanding(companded, actual[i], PixelVectorRepresentation.UnassociatedNormalized),
                        2e-3F);

                    Assert.Equal(ops.FromVector4(companded, input[i], representation), actual[i]);
                }
            }
        }
    }

    /// <summary>
    /// Verifies that associated unpacking on extended floating-point and half-precision formats clamps alpha to [0, 1] before association.
    /// </summary>
    [Fact]
    public void ExtendedFloatAndHalfToAssociatedVector4ClampsAlphaUnderCompanding()
    {
        Configuration companded = CreateCompandedConfiguration();
        Vector4[] raw =
        [
            new(0.5F, 0.25F, 0.1F, 2.5F),
            new(0.5F, 0.25F, 0.1F, -1.5F),
            new(0.5F, 0.25F, 0.1F, float.PositiveInfinity),
            new(0.5F, 0.25F, 0.1F, float.NaN),
        ];

        RgbaVector[] rgbaSource = new RgbaVector[raw.Length];
        RgbaVectorP[] rgbaPSource = new RgbaVectorP[raw.Length];
        HalfVector4[] halfSource = new HalfVector4[raw.Length];
        HalfVector4P[] halfPSource = new HalfVector4P[raw.Length];
        for (int i = 0; i < raw.Length; i++)
        {
            rgbaSource[i] = new RgbaVector { R = raw[i].X, G = raw[i].Y, B = raw[i].Z, A = raw[i].W };
            rgbaPSource[i] = new RgbaVectorP { R = raw[i].X, G = raw[i].Y, B = raw[i].Z, A = raw[i].W };
            halfSource[i] = PixelOperations<HalfVector4>.Instance.FromVector4WithoutCompanding(Configuration.Default, raw[i], PixelVectorRepresentation.Native);
            halfPSource[i] = PixelOperations<HalfVector4P>.Instance.FromVector4(Configuration.Default, raw[i], PixelVectorRepresentation.Associated);
        }

        Vector4[] rgbaDest = new Vector4[raw.Length];
        Vector4[] rgbaPDest = new Vector4[raw.Length];
        Vector4[] halfDest = new Vector4[raw.Length];
        Vector4[] halfPDest = new Vector4[raw.Length];
        PixelOperations<RgbaVector>.Instance.ToVector4(companded, rgbaSource, rgbaDest, PixelVectorRepresentation.Associated);
        PixelOperations<RgbaVectorP>.Instance.ToVector4(companded, rgbaPSource, rgbaPDest, PixelVectorRepresentation.Associated);
        PixelOperations<HalfVector4>.Instance.ToVector4(companded, halfSource, halfDest, PixelVectorRepresentation.Associated);
        PixelOperations<HalfVector4P>.Instance.ToVector4(companded, halfPSource, halfPDest, PixelVectorRepresentation.Associated);

        for (int i = 0; i < raw.Length; i++)
        {
            Vector4 expectedRgba = AssociateClamped(
                SRgbCompanding.Expand(PixelOperations<RgbaVector>.Instance.ToVector4(
                    Configuration.Default,
                    rgbaSource[i],
                    PixelVectorRepresentation.Unassociated)));

            Vector4 expectedRgbaP = AssociateClamped(
                SRgbCompanding.Expand(PixelOperations<RgbaVectorP>.Instance.ToVector4(
                    Configuration.Default,
                    rgbaPSource[i],
                    PixelVectorRepresentation.Unassociated)));

            Vector4 expectedHalf = AssociateClamped(
                SRgbCompanding.Expand(PixelOperations<HalfVector4>.Instance.ToVector4(
                    Configuration.Default,
                    halfSource[i],
                    PixelVectorRepresentation.Unassociated)));

            Vector4 expectedHalfP = AssociateClamped(
                SRgbCompanding.Expand(PixelOperations<HalfVector4P>.Instance.ToVector4(
                    Configuration.Default,
                    halfPSource[i],
                    PixelVectorRepresentation.Unassociated)));

            AssertVectorsClose(expectedRgba, rgbaDest[i], 1e-5F);
            AssertVectorsClose(expectedRgbaP, rgbaPDest[i], 1e-5F);
            AssertVectorsClose(expectedHalf, halfDest[i], 1e-4F);
            AssertVectorsClose(expectedHalfP, halfPDest[i], 1e-4F);
        }
    }

    /// <summary>
    /// Verifies that pure pixel-format storage conversions do not apply companding even when the configuration enables it.
    /// </summary>
    [Fact]
    public void FormatStorageCopyDoesNotCompand()
    {
        Configuration companded = CreateCompandedConfiguration();
        Rgba32[] source = [new(128, 64, 192, 200), new(50, 100, 150, 255)];
        Rgba32P[] assoc = new Rgba32P[source.Length];
        Rgba32[] roundTrip = new Rgba32[source.Length];
        Rgba64[] wide = new Rgba64[source.Length];
        RgbaVector[] vectorCopy = new RgbaVector[source.Length];
        Rgba64P[] wideAssoc = new Rgba64P[source.Length];
        RgbaVectorP[] vectorAssocFromWide = new RgbaVectorP[source.Length];

        PixelOperations<Rgba32P>.Instance.From(companded, source, assoc);
        PixelOperations<Rgba32>.Instance.From(companded, assoc, roundTrip);
        PixelOperations<Rgba64>.Instance.From(companded, source, wide);
        PixelOperations<RgbaVector>.Instance.From(companded, source, vectorCopy);
        PixelOperations<Rgba64P>.Instance.From(companded, source, wideAssoc);
        PixelOperations<RgbaVectorP>.Instance.From(companded, wideAssoc, vectorAssocFromWide);

        Rgba32[] expectedRoundTrip = new Rgba32[source.Length];
        Rgba32P[] expectedAssoc = new Rgba32P[source.Length];
        Rgba64[] expectedWide = new Rgba64[source.Length];
        RgbaVector[] expectedVectorCopy = new RgbaVector[source.Length];
        Rgba64P[] expectedWideAssoc = new Rgba64P[source.Length];
        RgbaVectorP[] expectedVectorAssocFromWide = new RgbaVectorP[source.Length];
        PixelOperations<Rgba32P>.Instance.From(Configuration.Default, source, expectedAssoc);
        PixelOperations<Rgba32>.Instance.From(Configuration.Default, expectedAssoc, expectedRoundTrip);
        PixelOperations<Rgba64>.Instance.From(Configuration.Default, source, expectedWide);
        PixelOperations<RgbaVector>.Instance.From(Configuration.Default, source, expectedVectorCopy);
        PixelOperations<Rgba64P>.Instance.From(Configuration.Default, source, expectedWideAssoc);
        PixelOperations<RgbaVectorP>.Instance.From(Configuration.Default, expectedWideAssoc, expectedVectorAssocFromWide);

        Assert.Equal(expectedAssoc, assoc);
        Assert.Equal(expectedRoundTrip, roundTrip);
        Assert.Equal(expectedWide, wide);
        Assert.Equal(expectedVectorCopy, vectorCopy);
        Assert.Equal(expectedWideAssoc, wideAssoc);
        Assert.Equal(expectedVectorAssocFromWide, vectorAssocFromWide);

        // Half and float can both store these components exactly. Expanding them would exceed the half range.
        RgbaVector hdr = new() { R = 256F, G = -256F, B = 0.5F, A = 1F };
        RgbaHalf half = PixelOperations<RgbaHalf>.Instance.FromVector4WithoutCompanding(
            Configuration.Default,
            new Vector4(256F, -256F, 0.5F, 1F),
            PixelVectorRepresentation.Native);

        Assert.Equal(half, PixelOperations<RgbaHalf>.Instance.From(companded, hdr));
        Assert.Equal(hdr, PixelOperations<RgbaVector>.Instance.From(companded, half));

        Color stored = Color.FromPixel(half);
        Assert.Equal(new Vector4(256F, -256F, 0.5F, 1F), stored.ToNormalizedVector4());
        Assert.Equal(hdr, stored.ToPixel<RgbaVector>(companded));

        Color[] colors = new Color[1];
        RgbaHalf[] result = new RgbaHalf[1];
        Color.FromPixel([hdr], colors);
        Color.ToPixel(colors, result, companded);
        Assert.Equal(half, result[0]);
    }

    /// <summary>
    /// Verifies <see cref="GraphicsOptions.Compand"/> configuration cloning and non-leakage across cloning processors.
    /// </summary>
    [Fact]
    public void GraphicsOptionsCompandLifecycleAndCloningSafety()
    {
        Configuration custom = new();
        Assert.False(custom.GetGraphicsOptions().Compand);

        custom.SetGraphicsOptions(o => o.Compand = true);
        custom.MaxDegreeOfParallelism = 2;
        custom.PreferContiguousImageBuffers = true;
        Assert.True(custom.GetGraphicsOptions().Compand);

        object key = new();
        object value = new();
        custom.Properties[key] = value;
        Configuration cloned = custom.Clone();
        Assert.Same(value, cloned.Properties[key]);
        Assert.NotSame(custom.GetGraphicsOptions(), cloned.GetGraphicsOptions());
        cloned.Properties.Remove(key);
        Assert.Same(value, custom.Properties[key]);
        Assert.Same(value, custom.GetCompandingConfiguration(false).Properties[key]);

        Assert.True(cloned.GetGraphicsOptions().Compand);
        Assert.True(cloned.PreferContiguousImageBuffers);
        Assert.Equal(2, cloned.MaxDegreeOfParallelism);

        using Image<Rgba32> image = new(8, 8, new Rgba32(128, 128, 128, 255));
        using Image<Rgba32> resized = image.Clone(ctx => ctx
            .SetGraphicsOptions(o => o.Compand = true)
            .Resize(4, 4));

        Assert.False(resized.Configuration.GetGraphicsOptions().Compand);
        Assert.Same(Configuration.Default, resized.Configuration);

        // The caller can choose a different configuration from the source and override it for a single operation.
        using Image<Rgba32> copy = image.Clone(custom, _ => { });
        using Image<Rgba32> filtered = image.Clone(custom, ctx => ctx.Invert());
        using Image<Rgba32> scaled = image.Clone(custom, ctx => ctx.SetGraphicsOptions(o => o.Compand = false).Resize(4, 4));
        Assert.Same(custom, copy.Configuration);
        Assert.Same(custom, filtered.Configuration);
        Assert.Same(custom, scaled.Configuration);
        Assert.Same(custom, scaled.Frames.RootFrame.Configuration);
        Assert.True(custom.Compand);
    }

    /// <summary>
    /// Verifies companded pixel blenders across two-row, constant-source, and arithmetic blend overloads.
    /// </summary>
    [Fact]
    public void PixelBlenderCompandingMatchesLinearSpaceBlending()
    {
        Configuration companded = CreateCompandedConfiguration();
        PixelBlender<Rgba32> blender = PixelBlenders<Rgba32>.GetPixelBlender(
            PixelColorBlendingMode.Normal,
            PixelAlphaCompositionMode.SrcOver);

        Rgba32 bg = new(0, 0, 0, 255);
        Rgba32 fg = new(255, 255, 255, 128);

        Rgba32[] destRow = new Rgba32[1];
        blender.Blend(companded, destRow, [bg], [fg], 1F);

        Rgba32[] constantDestRow = new Rgba32[1];
        blender.Blend(companded, constantDestRow, [bg], fg, 1F);

        Assert.Equal(destRow[0], constantDestRow[0]);
        Assert.Equal(destRow[0], blender.Blend(companded, bg, fg, 1F));

        // 50% linear light (0.502) compresses to ~188 in sRGB, whereas uncompanded SrcOver gives ~128.
        Assert.InRange(destRow[0].R, 186, 190);

        // Verify constant-source blending compands non-extreme source colors too (128 sRGB != 0.5 linear).
        Rgba32 midBg = new(0, 0, 0, 255);
        Rgba32 midFg = new(128, 128, 128, 128);
        blender.Blend(companded, destRow, [midBg], [midFg], 1F);
        blender.Blend(companded, constantDestRow, [midBg], midFg, 1F);
        Assert.Equal(destRow[0], constantDestRow[0]);

        ArithmeticBlend arithmetic = new(0F, 0.5F, 0.5F, 0F);
        PixelBlender<Rgba32> arithmeticBlender = PixelBlenders<Rgba32>.GetPixelBlender(arithmetic);
        Rgba32 white = new(255, 255, 255, 255);
        arithmeticBlender.Blend(companded, destRow, [bg], [white], 1F);
        Assert.Equal(destRow[0], arithmeticBlender.Blend(companded, bg, white, 1F));
        Assert.InRange(destRow[0].R, 186, 190);
    }

    /// <summary>
    /// Verifies that color matrix filtering under global companding evaluates linear RGB before compressing back to sRGB.
    /// </summary>
    [Fact]
    public void ColorMatrixFilterRespectsGlobalCompanding()
    {
        // Rgba32(25, 0, 0, 255) has sRGB R ~ 0.09804 -> linear R ~ 0.00972.
        // Multiplying by 50 in linear light gives ~0.486 -> sRGB ~185.
        // Uncompanded 50 * 0.09804 = 4.9 -> saturates to 255.
        ColorMatrix matrix = new(
            50F,
            0F,
            0F,
            0F,
            0F,
            1F,
            0F,
            0F,
            0F,
            0F,
            1F,
            0F,
            0F,
            0F,
            0F,
            1F,
            0F,
            0F,
            0F,
            0F);

        using Image<Rgba32> uncompanded = new(4, 4, new Rgba32(25, 0, 0, 255));
        using Image<Rgba32> companded = uncompanded.Clone();

        uncompanded.Mutate(ctx => ctx.Filter(matrix));
        companded.Mutate(ctx => ctx.SetGraphicsOptions(o => o.Compand = true).Filter(matrix));

        Assert.Equal(255, uncompanded[0, 0].R);
        Assert.InRange(companded[0, 0].R, 183, 187);
    }

    /// <summary>
    /// Verifies that component transfer evaluates its threshold in linear RGB when global companding is enabled.
    /// </summary>
    [Fact]
    public void ComponentTransferRespectsGlobalCompanding()
    {
        // Linear 0.5 corresponds to sRGB ~187.5 (187 expands below 0.5; 188 expands above 0.5).
        DiscreteComponentTransferFunction discrete = new([0F, 1F]);
        using Image<Rgba32> image = new(2, 1);
        image[0, 0] = new Rgba32(187, 187, 187, 255);
        image[1, 0] = new Rgba32(188, 188, 188, 255);

        image.Mutate(ctx => ctx
            .SetGraphicsOptions(o => o.Compand = true)
            .ComponentTransfer(discrete, discrete, discrete, null));

        Assert.Equal(0, image[0, 0].R);
        Assert.Equal(255, image[1, 0].R);
    }

    /// <summary>
    /// Verifies that convolution blur averages in linear light when global companding is enabled.
    /// </summary>
    [Fact]
    public void BoxBlurRespectsGlobalCompanding()
    {
        using Image<Rgba32> uncompanded = CreateCheckerboard(8, 8);
        using Image<Rgba32> companded = uncompanded.Clone();

        uncompanded.Mutate(ctx => ctx.BoxBlur(2));
        companded.Mutate(ctx => ctx.SetGraphicsOptions(o => o.Compand = true).BoxBlur(2));

        // Mid-point of black and white is ~128 in sRGB space and ~188 in linear light.
        Assert.InRange(uncompanded[4, 4].R, 120, 140);
        Assert.InRange(companded[4, 4].R, 180, 196);
    }

    /// <summary>
    /// Verifies resize companding inheritance and explicit <see cref="ResizeOptions.Compand"/> overrides.
    /// </summary>
    [Fact]
    public void ResizeInheritsAndOverridesGlobalCompanding()
    {
        using Image<Rgba32> checkerboard = CreateCheckerboard(8, 8);

        using Image<Rgba32> inheritedTrue = checkerboard.Clone(ctx => ctx
            .SetGraphicsOptions(o => o.Compand = true)
            .Resize(4, 4, KnownResamplers.Box));

        using Image<Rgba32> overrideFalse = checkerboard.Clone(ctx => ctx
            .SetGraphicsOptions(o => o.Compand = true)
            .Resize(new ResizeOptions { Size = new Size(4, 4), Sampler = KnownResamplers.Box, Compand = false }));

        using Image<Rgba32> explicitArgFalse = checkerboard.Clone(ctx => ctx
            .SetGraphicsOptions(o => o.Compand = true)
            .Resize(4, 4, KnownResamplers.Box, false));

        using Image<Rgba32> overrideTrue = checkerboard.Clone(ctx => ctx
            .Resize(new ResizeOptions { Size = new Size(4, 4), Sampler = KnownResamplers.Box, Compand = true }));

        Assert.InRange(inheritedTrue[1, 1].R, 185, 191);
        Assert.InRange(overrideTrue[1, 1].R, 185, 191);
        Assert.InRange(overrideFalse[1, 1].R, 125, 130);
        Assert.InRange(explicitArgFalse[1, 1].R, 125, 130);
    }

    /// <summary>
    /// Verifies that explicit overlay options select the same blend space as the processing context.
    /// </summary>
    [Fact]
    public void OverlayOptionsOverrideContextCompanding()
    {
        GraphicsOptions options = new() { Compand = true };
        using Image<Rgba32> black = new(4, 4, Color.Black.ToPixel<Rgba32>());
        using Image<Rgba32> white = new(4, 4, new Rgba32(255, 255, 255, 128));

        using Image<Rgba32> background = white.Clone(ctx => ctx.BackgroundColor(options, Color.Black));
        using Image<Rgba32> glow = black.Clone(ctx => ctx.Glow(options, Color.White.WithAlpha(.5F)));
        using Image<Rgba32> vignette = black.Clone(ctx => ctx.Vignette(options, Color.White));
        using Image<Rgba32> inherited = black.Clone(ctx => ctx.SetGraphicsOptions(options).Vignette(Color.White));

        // A half-transparent white pixel over black gives sRGB 188 when the blender works in linear light.
        Assert.Equal(188, background[0, 0].R);
        Assert.Equal(188, glow[2, 2].R);
        Assert.Equal(inherited[0, 0], vignette[0, 0]);
    }

    /// <summary>
    /// Verifies that error diffusion uses the working space selected on the processing context.
    /// </summary>
    [Fact]
    public void ErrorDiffusionUsesContextCompanding()
    {
        Color[] palette = [Color.Black, Color.White];
        using Image<Rgba32> source = new(2, 1, new Rgba32(100, 100, 100));
        using Image<Rgba32> encoded = source.Clone(ctx => ctx.Dither(KnownDitherings.FloydSteinberg, palette));
        using Image<Rgba32> linear = source.Clone(ctx => ctx
            .SetGraphicsOptions(options => options.Compand = true)
            .Dither(KnownDitherings.FloydSteinberg, palette));

        // The first pixel maps to black. Its neighbor receives 7/16 of the error.
        // In sRGB this gives 144. In linear light the result converts back to sRGB 119.
        Assert.Equal(Color.White.ToPixel<Rgba32>(), encoded[1, 0]);
        Assert.Equal(Color.Black.ToPixel<Rgba32>(), linear[1, 0]);
    }

    /// <summary>
    /// Verifies that <see cref="DrawImageExtensions"/> inherits context companding and honors explicit <see cref="GraphicsOptions.Compand"/> overrides.
    /// </summary>
    [Fact]
    public void DrawImageInheritsAndOverridesGlobalCompanding()
    {
        using Image<Rgba32> bg = new(4, 4, new Rgba32(0, 0, 0, 255));
        using Image<Rgba32> fg = new(4, 4, new Rgba32(255, 255, 255, 128));

        using Image<Rgba32> inherited = bg.Clone(ctx => ctx
            .SetGraphicsOptions(o => o.Compand = true)
            .DrawImage(fg, 1F));

        using Image<Rgba32> explicitTrue = bg.Clone(ctx => ctx
            .DrawImage(fg, new GraphicsOptions { Compand = true }));

        using Image<Rgba32> explicitFalseOverContextTrue = bg.Clone(ctx => ctx
            .SetGraphicsOptions(o => o.Compand = true)
            .DrawImage(fg, new GraphicsOptions { Compand = false }));

        using Image<Rgba32> whiteFg = new(4, 4, new Rgba32(255, 255, 255, 255));
        using Image<Rgba32> arithmeticCompanded = bg.Clone(ctx => ctx
            .DrawImage(
                whiteFg,
                new GraphicsOptions
                {
                    ArithmeticBlend = new ArithmeticBlend(0F, 0.5F, 0.5F, 0F),
                    Compand = true,
                }));

        using Image<Rgba32> rectCompanded = bg.Clone(ctx => ctx
            .DrawImage(fg, Point.Empty, new Rectangle(0, 0, 2, 2), new GraphicsOptions { Compand = true }));

        Assert.InRange(inherited[0, 0].R, 186, 190);
        Assert.InRange(explicitTrue[0, 0].R, 186, 190);
        Assert.InRange(explicitFalseOverContextTrue[0, 0].R, 126, 130);
        Assert.InRange(arithmeticCompanded[0, 0].R, 186, 190);
        Assert.InRange(rectCompanded[0, 0].R, 186, 190);

        Assert.Throws<ArgumentNullException>(() => bg.Mutate(ctx => ctx.DrawImage(
            null,
            Point.Empty,
            new GraphicsOptions { ArithmeticBlend = new ArithmeticBlend(0F, 1F, 0F, 0F), Compand = true })));
    }

    /// <summary>
    /// Verifies that global companding applies to bokeh blur and displacement map operations without silent opt-outs.
    /// </summary>
    [Fact]
    public void BokehBlurAndDisplacementMapRespectGlobalCompanding()
    {
        using Image<Rgba32> checkerboard = CreateCheckerboard(16, 16);
        using Image<Rgba32> uncompandedBokeh = checkerboard.Clone(ctx => ctx.BokehBlur(2, 1, 1F));
        using Image<Rgba32> compandedBokeh = checkerboard.Clone(ctx => ctx
            .SetGraphicsOptions(o => o.Compand = true)
            .BokehBlur(2, 1, 1F));

        Assert.True(compandedBokeh[8, 8].R > uncompandedBokeh[8, 8].R + 20);

        // A uniform map with R = 192 shifts X by +0.5 pixels with scale = 2, sampling the midpoint between black and white.
        using Image<Rgba32> map = new(16, 16, new Rgba32(192, 128, 128, 255));
        using Image<Rgba32> uncompandedDisplaced = checkerboard.Clone(ctx => ctx
            .DisplacementMap(map, 2F, PixelComponent.Red, PixelComponent.Green, KnownResamplers.Triangle));
        using Image<Rgba32> compandedDisplaced = checkerboard.Clone(ctx => ctx
            .SetGraphicsOptions(o => o.Compand = true)
            .DisplacementMap(map, 2F, PixelComponent.Red, PixelComponent.Green, KnownResamplers.Triangle));

        Assert.True(compandedDisplaced[8, 8].R > uncompandedDisplaced[8, 8].R + 20);
    }

    /// <summary>
    /// Verifies that map channels can use linear RGB independently of source interpolation.
    /// </summary>
    /// <param name="compand">Whether to interpolate source colors in linear RGB.</param>
    /// <param name="compandMap">Whether to read the red channel in linear RGB.</param>
    /// <param name="sourceX">The source column for the center pixel.</param>
    [Theory]
    [InlineData(false, false, 9)]
    [InlineData(true, false, 9)]
    [InlineData(false, true, 8)]
    [InlineData(true, true, 8)]
    public void DisplacementMapUsesTheSelectedMapSpace(bool compand, bool compandMap, int sourceX)
    {
        using Image<Rgba32> source = new(16, 16);
        source[8, 8] = new Rgba32(0, 0, 255);
        source[9, 8] = new Rgba32(255, 0, 0);
        using Image<Rgba32> map = new(16, 16, new Rgba32(192, 0, 0, 255));

        // Red is about 0.75 as stored and 0.53 in linear RGB. At scale 4 the
        // nearest sample moves one column to the right only for the stored value.
        DisplacementMapOptions options = new()
        {
            ScaleX = 4F,
            ScaleY = 0F,
            XComponent = PixelComponent.Red,
            Sampler = KnownResamplers.NearestNeighbor,
            CompandMap = compandMap
        };

        using Image<Rgba32> result = source.Clone(ctx => ctx
            .SetGraphicsOptions(o => o.Compand = compand)
            .DisplacementMap(map, options));

        Assert.Equal(source[sourceX, 8], result[8, 8]);
    }

    /// <summary>
    /// Verifies that affine transforms sample in linear light on both resize-grid and direct-sampled paths when global companding is enabled.
    /// </summary>
    [Fact]
    public void AffineTransformRespectsGlobalCompanding()
    {
        using Image<Rgba32> checkerboard = CreateCheckerboard(16, 16);
        AffineTransformBuilder scaleBuilder = new AffineTransformBuilder().AppendScale(new Vector2(0.5F, 0.5F));

        using Image<Rgba32> uncompanded = checkerboard.Clone(ctx => ctx.Transform(scaleBuilder, KnownResamplers.Box));
        using Image<Rgba32> companded = checkerboard.Clone(ctx => ctx
            .SetGraphicsOptions(o => o.Compand = true)
            .Transform(scaleBuilder, KnownResamplers.Box));

        Assert.InRange(uncompanded[2, 2].R, 125, 130);
        Assert.InRange(companded[2, 2].R, 185, 191);

        // A fractional translation exercises direct pixel sampling rather than the axis-aligned resize-grid fast path.
        AffineTransformBuilder translateBuilder = new AffineTransformBuilder().AppendTranslation(new Vector2(0.5F, 0F));
        using Image<Rgba32> directUncompanded = checkerboard.Clone(ctx => ctx.Transform(translateBuilder, KnownResamplers.Triangle));
        using Image<Rgba32> directCompanded = checkerboard.Clone(ctx => ctx
            .SetGraphicsOptions(o => o.Compand = true)
            .Transform(translateBuilder, KnownResamplers.Triangle));

        Assert.InRange(directUncompanded[8, 8].R, 125, 130);
        Assert.InRange(directCompanded[8, 8].R, 185, 191);
    }

    /// <summary>
    /// Verifies that constant-output turbulence applies global companding consistently.
    /// </summary>
    [Fact]
    public void TurbulenceConstantFastPathRespectsGlobalCompanding()
    {
        using Image<Rgba32> uncompanded = new(8, 8);
        using Image<Rgba32> companded = new(8, 8);

        uncompanded.Mutate(ctx => ctx.Turbulence(TurbulenceType.FractalNoise, 0.05F, 0, 0));
        companded.Mutate(ctx => ctx
            .SetGraphicsOptions(o => o.Compand = true)
            .Turbulence(TurbulenceType.FractalNoise, 0.05F, 0, 0));

        // 0-octave fractal noise evaluates to 0.5 across RGBA: 128 uncompanded, ~188 companded RGB with 128 alpha.
        Assert.InRange(uncompanded[0, 0].R, 127, 128);
        Assert.InRange(companded[0, 0].R, 186, 189);
        Assert.InRange(companded[0, 0].A, 127, 128);
    }

    /// <summary>
    /// Verifies that <see cref="ProcessingExtensions.ProcessPixelRowsAsVector4"/> inherits global companding.
    /// </summary>
    [Fact]
    public void ProcessPixelRowsAsVector4InheritsGlobalCompanding()
    {
        using Image<Rgba32> image = new(4, 1, new Rgba32(188, 188, 188, 255));
        float observedLinear = 0F;

        image.Mutate(ctx => ctx
            .SetGraphicsOptions(o => o.Compand = true)
            .ProcessPixelRowsAsVector4(
                row =>
                {
                    observedLinear = row[0].X;
                    row[0] = new Vector4(0.5F, 0.5F, 0.5F, 1F);
                },
                PixelConversionModifiers.None));

        Assert.InRange(observedLinear, 0.49F, 0.52F);
        Assert.InRange(image[0, 0].R, 186, 190);

        // A row operation that owns its transfer curve must receive and return encoded RGB.
        const PixelConversionModifiers encoded = PixelConversionModifiers.SkipCompanding | PixelConversionModifiers.SRgbCompand;
        image[0, 0] = new Rgba32(128, 64, 32, 255);
        image.Mutate(ctx => ctx
            .SetGraphicsOptions(o => o.Compand = true)
            .ProcessPixelRowsAsVector4(
                row =>
                {
                    Assert.Equal(128F / 255F, row[0].X, 6);
                    row[0] = new Vector4(0.5F, 0F, 0F, 1F);
                },
                encoded));

        Assert.Equal(128, image[0, 0].R);

        // Verify associated storage (Rgba32P) with Premultiply | Normalize also inherits global companding.
        using Image<Rgba32P> assocImage = new(
            4,
            1,
            PixelOperations<Rgba32P>.Instance.FromVector4(
                Configuration.Default,
                new Vector4(188F / 255F, 188F / 255F, 188F / 255F, 0.5F),
                PixelVectorRepresentation.UnassociatedNormalized));

        float observedAssocLinear = 0F;

        assocImage.Mutate(ctx => ctx
            .SetGraphicsOptions(o => o.Compand = true)
            .ProcessPixelRowsAsVector4(
                row =>
                {
                    observedAssocLinear = row[0].X;
                    row[0] = new Vector4(0.25F, 0.25F, 0.25F, 0.5F);
                },
                PixelConversionModifiers.Premultiply | PixelConversionModifiers.Normalize));

        // Linear 0.5 * alpha 0.5 = 0.25 associated linear; packing back gives sRGB ~188 * 0.5 = ~94.
        Assert.InRange(observedAssocLinear, 0.24F, 0.27F);
        Assert.InRange(assocImage[0, 0].R, 92, 96);
    }

    /// <summary>
    /// Verifies that histogram equalization border handling matches interior bulk handling when global companding is enabled.
    /// </summary>
    [Fact]
    public void HistogramEqualizationBorderMatchesInteriorUnderCompanding()
    {
        HistogramEqualizationOptions options = new()
        {
            Method = HistogramEqualizationMethod.AdaptiveTileInterpolation,
            NumberOfTiles = 2,
        };

        using Image<Rgba32> image = new(16, 16, new Rgba32(128, 128, 128, 255));
        image.Mutate(ctx => ctx
            .SetGraphicsOptions(o => o.Compand = true)
            .HistogramEqualization(options));

        Rgba32 interior = image[8, 8];
        Assert.Equal(interior, image[0, 0]);
        Assert.Equal(interior, image[15, 15]);
    }

    /// <summary>
    /// Verifies that encoding and decoding do not compand stored pixel values even when the configuration enables companding.
    /// </summary>
    [Fact]
    public void CodecRoundTripDoesNotCompandPixels()
    {
        Configuration companded = CreateCompandedConfiguration();
        Rgba32 expected = new(128, 64, 192, 255);
        using Image<Rgba32> source = new(companded, 4, 4, expected);
        using MemoryStream stream = new();

        source.SaveAsPng(stream);
        stream.Position = 0;

        using Image<Rgba32> loaded = Image.Load<Rgba32>(new DecoderOptions(companded), stream);
        Assert.Equal(expected, loaded[0, 0]);
        Assert.Same(companded, loaded.Configuration);
    }

    /// <summary>
    /// Creates a configuration clone with <see cref="GraphicsOptions.Compand"/> enabled.
    /// </summary>
    /// <returns>The companding configuration.</returns>
    private static Configuration CreateCompandedConfiguration()
    {
        Configuration configuration = Configuration.Default.Clone();
        configuration.SetGraphicsOptions(o => o.Compand = true);
        return configuration;
    }

    /// <summary>
    /// Creates a deterministic sequence of test pixels covering opaque, semi-transparent, and boundary values.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="configuration">The configuration for the test.</param>
    /// <param name="length">The number of pixels to create.</param>
    /// <returns>The test pixels.</returns>
    private static TPixel[] CreateTestPixels<TPixel>(Configuration configuration, int length)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Vector4[] samples =
        [
            new(0F, 0F, 0F, 0F),
            new(0.25F, 0.5F, 0.75F, 1F),
            new(0.1F, 0.3F, 0.9F, 0.5F),
            new(0.6F, 0.2F, 0.8F, 0.25F),
            new(1F, 1F, 1F, 1F),
        ];

        TPixel[] pixels = new TPixel[length];
        PixelOperations<TPixel> ops = PixelOperations<TPixel>.Instance;
        for (int i = 0; i < length; i++)
        {
            pixels[i] = ops.FromVector4WithoutCompanding(configuration, samples[i % samples.Length], PixelVectorRepresentation.UnassociatedNormalized);
        }

        return pixels;
    }

    /// <summary>
    /// Lists the units and alpha expected for each vector representation.
    /// </summary>
    /// <param name="alpha">The alpha representation of the stored pixel.</param>
    /// <returns>The six representations with their expected units and alpha.</returns>
    private static (PixelVectorRepresentation Representation, bool Native, bool Associated)[] GetRepresentations(PixelAlphaRepresentation alpha)
        =>
        [
            (PixelVectorRepresentation.Native, true, alpha == PixelAlphaRepresentation.Associated),
            (PixelVectorRepresentation.Unassociated, true, false),
            (PixelVectorRepresentation.Associated, true, true),
            (PixelVectorRepresentation.Normalized, false, alpha == PixelAlphaRepresentation.Associated),
            (PixelVectorRepresentation.UnassociatedNormalized, false, false),
            (PixelVectorRepresentation.AssociatedNormalized, false, true),
        ];

    /// <summary>
    /// Gets the native range from the format contract. Two-channel inputs keep alpha
    /// in unit coordinates so the test can supply associated RGB with nonpositive alpha.
    /// </summary>
    /// <param name="pixelType">The format selected by the test provider.</param>
    /// <returns>The scale and offset from normalized units and the tolerance in native units.</returns>
    private static (Vector4 Scale, Vector4 Offset, float Tolerance) GetNativeRange(PixelTypes pixelType)
        => pixelType switch
        {
            PixelTypes.Byte4 => (new Vector4(byte.MaxValue), Vector4.Zero, 1e-2F),
            PixelTypes.Short4 => (new Vector4(ushort.MaxValue), new Vector4(short.MinValue), 2F),
            PixelTypes.Short2 => (new Vector4(ushort.MaxValue, ushort.MaxValue, 0F, 1F), new Vector4(short.MinValue, short.MinValue, 0F, 0F), 2F),
            PixelTypes.NormalizedShort2 or PixelTypes.NormalizedByte2 => (new Vector4(2F, 2F, 0F, 1F), new Vector4(-1F, -1F, 0F, 0F), 1e-2F),
            PixelTypes.NormalizedShort4 or PixelTypes.NormalizedByte4 or PixelTypes.NormalizedByte4P => (new Vector4(2F), -Vector4.One, 1e-2F),
            _ => (Vector4.One, Vector4.Zero, 2e-5F)
        };

    /// <summary>
    /// Creates an alternating black-and-white checkerboard image.
    /// </summary>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <returns>The checkerboard image.</returns>
    private static Image<Rgba32> CreateCheckerboard(int width, int height)
    {
        Image<Rgba32> image = new(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                image[x, y] = ((x + y) & 1) == 0 ? new Rgba32(255, 255, 255, 255) : new Rgba32(0, 0, 0, 255);
            }
        }

        return image;
    }

    /// <summary>
    /// Clamps alpha to [0, 1] (mapping NaN to 0 and positive infinity to 1) and premultiplies RGB by that alpha.
    /// </summary>
    /// <param name="unassociated">The unassociated vector.</param>
    /// <returns>The associated vector.</returns>
    private static Vector4 AssociateClamped(Vector4 unassociated)
    {
        float alpha = Math.Clamp(unassociated.W, 0F, 1F);
        if (!float.IsFinite(unassociated.W))
        {
            alpha = float.IsPositiveInfinity(unassociated.W) ? 1F : 0F;
        }

        return new Vector4(unassociated.X * alpha, unassociated.Y * alpha, unassociated.Z * alpha, alpha);
    }

    /// <summary>
    /// Asserts that all four vector components match within <paramref name="tolerance"/>.
    /// </summary>
    /// <param name="expected">The expected vector.</param>
    /// <param name="actual">The actual vector.</param>
    /// <param name="tolerance">The maximum allowed absolute difference per channel.</param>
    private static void AssertVectorsClose(Vector4 expected, Vector4 actual, float tolerance)
        => Assert.True(
            MathF.Abs(expected.X - actual.X) <= tolerance &&
            MathF.Abs(expected.Y - actual.Y) <= tolerance &&
            MathF.Abs(expected.Z - actual.Z) <= tolerance &&
            MathF.Abs(expected.W - actual.W) <= tolerance,
            $"Expected {expected}, actual {actual} (tolerance {tolerance}).");
}
