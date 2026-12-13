// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System;
using System.Numerics;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace SixLabors.ImageSharp.Tests.PixelFormats.PixelBlenders;

public sealed class ArithmeticPixelBlenderTests
{
    public static readonly TheoryData<int> SpanLengths = new()
    {
        1,
        2,
        3,
        4,
        5,
        7,
        8,
        9,
        17,
    };

    public static readonly TheoryData<float, float, float, float> Coefficients = new()
    {
        { 0F, 1F, 1F, 0F },
        { 1F, 0F, 0F, 0F },
        { 0.5F, 0.5F, 0.5F, 0.1F },
        { -0.25F, 0.75F, 0.5F, 0.05F },
    };

    private static Configuration Configuration => Configuration.Default;

    [Theory]
    [MemberData(nameof(Coefficients))]
    public void Blend_SinglePixel_MatchesArithmeticEquation_Rgba32(float k1, float k2, float k3, float k4)
        => VerifySinglePixel<Rgba32>(k1, k2, k3, k4, 1F / 128F);

    [Theory]
    [MemberData(nameof(Coefficients))]
    public void Blend_SinglePixel_MatchesArithmeticEquation_Bgra32(float k1, float k2, float k3, float k4)
        => VerifySinglePixel<Bgra32>(k1, k2, k3, k4, 1F / 128F);

    [Theory]
    [MemberData(nameof(Coefficients))]
    public void Blend_SinglePixel_MatchesArithmeticEquation_Rgba32P(float k1, float k2, float k3, float k4)
        => VerifySinglePixel<Rgba32P>(k1, k2, k3, k4, 1F / 128F);

    [Theory]
    [MemberData(nameof(Coefficients))]
    public void Blend_SinglePixel_MatchesArithmeticEquation_RgbaVector(float k1, float k2, float k3, float k4)
        => VerifySinglePixel<RgbaVector>(k1, k2, k3, k4, 1E-5F);

    [Theory]
    [MemberData(nameof(SpanLengths))]
    public void Blend_AllRowOverloads_MatchScalarReferenceAcrossSimdWidths_Rgba32(int length)
        => VerifyAllRowOverloads<Rgba32>(length, 1F / 128F);

    [Theory]
    [MemberData(nameof(SpanLengths))]
    public void Blend_AllRowOverloads_MatchScalarReferenceAcrossSimdWidths_Rgba32P(int length)
        => VerifyAllRowOverloads<Rgba32P>(length, 1F / 128F);

    [Theory]
    [MemberData(nameof(SpanLengths))]
    public void Blend_AllRowOverloads_MatchScalarReferenceAcrossSimdWidths_RgbaVector(int length)
        => VerifyAllRowOverloads<RgbaVector>(length, 1E-5F);

    [Fact]
    public void Blend_PreservesHdrRgbAndClampsAlpha_RgbaVector()
    {
        PixelBlender<RgbaVector> blender = PixelBlenders<RgbaVector>.GetArithmeticPixelBlender(0F, 2F, 2F, 0F);

        RgbaVector background = new(0.8F, 0.4F, 0.2F, 0.75F);
        RgbaVector source = new(0.9F, 0.6F, 0.3F, 0.75F);

        RgbaVector actual = blender.Blend(background, source, 1F);

        // Premultiplied RGB exceeds 1.0 and alpha sums to 3.0 -> alpha clamps to 1.0 while HDR RGB stays unclamped.
        Vector4 expectedPremul = (2F * Premultiply(source.ToVector4())) + (2F * Premultiply(background.ToVector4()));
        expectedPremul.W = Math.Clamp(expectedPremul.W, 0F, 1F);
        Vector4 expected = Unpremultiply(expectedPremul);

        AssertVector4Equal(expected, actual.ToVector4(), 1E-5F);
    }

    [Fact]
    public void Blend_NegativeCoefficientsClampAlphaToZero_RgbaVector()
    {
        PixelBlender<RgbaVector> blender = PixelBlenders<RgbaVector>.GetArithmeticPixelBlender(0F, -1F, 0F, 0F);

        RgbaVector background = new(0.5F, 0.5F, 0.5F, 0.5F);
        RgbaVector source = new(0.5F, 0.5F, 0.5F, 0.5F);

        RgbaVector actual = blender.Blend(background, source, 1F);

        Assert.Equal(0F, actual.A);
    }

    private static void VerifySinglePixel<TPixel>(float k1, float k2, float k3, float k4, float tolerance)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        PixelBlender<TPixel> blender = PixelBlenders<TPixel>.GetArithmeticPixelBlender(k1, k2, k3, k4);
        bool isAssociated = TPixel.GetPixelTypeInfo().AlphaRepresentation == PixelAlphaRepresentation.Associated;

        Vector4[] backgrounds =
        [
            new(0.2F, 0.4F, 0.8F, 0.5F),
            new(1F, 0.5F, 0F, 1F),
            new(0F, 0F, 0F, 0F),
        ];

        Vector4[] sources =
        [
            new(0.6F, 0.2F, 0.4F, 0.8F),
            new(0.25F, 0.75F, 0.5F, 0.4F),
            new(1F, 1F, 1F, 1F),
        ];

        float[] amounts = [0F, 0.5F, 1F];

        foreach (Vector4 bgStraight in backgrounds)
        {
            TPixel bg = FromStraight<TPixel>(bgStraight, isAssociated);
            Vector4 bgPremul = bg.ToAssociatedScaledVector4();

            foreach (Vector4 srcStraight in sources)
            {
                TPixel src = FromStraight<TPixel>(srcStraight, isAssociated);
                Vector4 srcPremul = src.ToAssociatedScaledVector4();

                foreach (float amount in amounts)
                {
                    TPixel actual = blender.Blend(bg, src, amount);
                    Vector4 expectedPremul = EvaluateReference(bgPremul, srcPremul, amount, k1, k2, k3, k4);
                    TPixel expected = PackFromPremultiplied<TPixel>(expectedPremul, isAssociated);

                    AssertVector4Equal(expected.ToAssociatedScaledVector4(), actual.ToAssociatedScaledVector4(), tolerance);
                }
            }
        }
    }

    private static void VerifyAllRowOverloads<TPixel>(int length, float tolerance)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        const float K1 = 0.5F;
        const float K2 = 0.6F;
        const float K3 = 0.4F;
        const float K4 = 0.05F;
        const float ScalarAmount = 0.75F;

        PixelBlender<TPixel> blender = PixelBlenders<TPixel>.GetArithmeticPixelBlender(K1, K2, K3, K4);
        bool isAssociated = TPixel.GetPixelTypeInfo().AlphaRepresentation == PixelAlphaRepresentation.Associated;

        TPixel[] background = new TPixel[length];
        TPixel[] source = new TPixel[length];
        float[] amounts = new float[length];
        float[] coverage = new float[length];

        for (int i = 0; i < length; i++)
        {
            float t = (i + 1F) / (length + 1F);
            background[i] = FromStraight<TPixel>(new Vector4(t, 1F - t, 0.5F * t, 0.3F + (0.6F * t)), isAssociated);
            source[i] = FromStraight<TPixel>(new Vector4(1F - (0.5F * t), t, 0.2F + (0.7F * t), 0.25F + (0.7F * (1F - t))), isAssociated);
            amounts[i] = 0.2F + (0.7F * t);
            coverage[i] = (i % 3) * 0.5F;
        }

        TPixel constantSource = source[0];
        TPixel[] destination = new TPixel[length];

        // 1. Span source + scalar amount.
        blender.Blend(Configuration, destination, background, source, ScalarAmount);
        for (int i = 0; i < length; i++)
        {
            TPixel expected = blender.Blend(background[i], source[i], ScalarAmount);
            AssertVector4Equal(expected.ToAssociatedScaledVector4(), destination[i].ToAssociatedScaledVector4(), tolerance);
        }

        // 2. Constant source + scalar amount.
        blender.Blend(Configuration, destination, background, constantSource, ScalarAmount);
        for (int i = 0; i < length; i++)
        {
            TPixel expected = blender.Blend(background[i], constantSource, ScalarAmount);
            AssertVector4Equal(expected.ToAssociatedScaledVector4(), destination[i].ToAssociatedScaledVector4(), tolerance);
        }

        // 3. Span source + span amount.
        blender.Blend(Configuration, destination, background, source, amounts);
        for (int i = 0; i < length; i++)
        {
            TPixel expected = blender.Blend(background[i], source[i], amounts[i]);
            AssertVector4Equal(expected.ToAssociatedScaledVector4(), destination[i].ToAssociatedScaledVector4(), tolerance);
        }

        // 4. Constant source + span amount.
        blender.Blend(Configuration, destination, background, constantSource, amounts);
        for (int i = 0; i < length; i++)
        {
            TPixel expected = blender.Blend(background[i], constantSource, amounts[i]);
            AssertVector4Equal(expected.ToAssociatedScaledVector4(), destination[i].ToAssociatedScaledVector4(), tolerance);
        }

        // 5. Span source + scalar amount + coverage.
        blender.BlendWithCoverage(Configuration, destination, background, source, ScalarAmount, coverage);
        for (int i = 0; i < length; i++)
        {
            Vector4 bgPremul = background[i].ToAssociatedScaledVector4();
            Vector4 blended = EvaluateReference(bgPremul, source[i].ToAssociatedScaledVector4(), ScalarAmount, K1, K2, K3, K4);
            TPixel expected = PackFromPremultiplied<TPixel>(Vector4.Lerp(bgPremul, blended, coverage[i]), isAssociated);
            AssertVector4Equal(expected.ToAssociatedScaledVector4(), destination[i].ToAssociatedScaledVector4(), tolerance);
        }

        // 6. Constant source + scalar amount + coverage.
        blender.BlendWithCoverage(Configuration, destination, background, constantSource, ScalarAmount, coverage);
        for (int i = 0; i < length; i++)
        {
            Vector4 bgPremul = background[i].ToAssociatedScaledVector4();
            Vector4 blended = EvaluateReference(bgPremul, constantSource.ToAssociatedScaledVector4(), ScalarAmount, K1, K2, K3, K4);
            TPixel expected = PackFromPremultiplied<TPixel>(Vector4.Lerp(bgPremul, blended, coverage[i]), isAssociated);
            AssertVector4Equal(expected.ToAssociatedScaledVector4(), destination[i].ToAssociatedScaledVector4(), tolerance);
        }

        // 7. Span source + span amount + coverage.
        blender.BlendWithCoverage(Configuration, destination, background, source, amounts, coverage);
        for (int i = 0; i < length; i++)
        {
            Vector4 bgPremul = background[i].ToAssociatedScaledVector4();
            Vector4 blended = EvaluateReference(bgPremul, source[i].ToAssociatedScaledVector4(), amounts[i], K1, K2, K3, K4);
            TPixel expected = PackFromPremultiplied<TPixel>(Vector4.Lerp(bgPremul, blended, coverage[i]), isAssociated);
            AssertVector4Equal(expected.ToAssociatedScaledVector4(), destination[i].ToAssociatedScaledVector4(), tolerance);
        }

        // 8. Constant source + span amount + coverage.
        blender.BlendWithCoverage(Configuration, destination, background, constantSource, amounts, coverage);
        for (int i = 0; i < length; i++)
        {
            Vector4 bgPremul = background[i].ToAssociatedScaledVector4();
            Vector4 blended = EvaluateReference(bgPremul, constantSource.ToAssociatedScaledVector4(), amounts[i], K1, K2, K3, K4);
            TPixel expected = PackFromPremultiplied<TPixel>(Vector4.Lerp(bgPremul, blended, coverage[i]), isAssociated);
            AssertVector4Equal(expected.ToAssociatedScaledVector4(), destination[i].ToAssociatedScaledVector4(), tolerance);
        }
    }

    private static TPixel FromStraight<TPixel>(Vector4 straight, bool isAssociated)
        where TPixel : unmanaged, IPixel<TPixel>
        => isAssociated
            ? TPixel.FromAssociatedScaledVector4(Premultiply(straight))
            : TPixel.FromUnassociatedScaledVector4(straight);

    private static TPixel PackFromPremultiplied<TPixel>(Vector4 premultiplied, bool isAssociated)
        where TPixel : unmanaged, IPixel<TPixel>
        => isAssociated
            ? TPixel.FromAssociatedScaledVector4(premultiplied)
            : TPixel.FromUnassociatedScaledVector4(Unpremultiply(premultiplied));

    private static Vector4 EvaluateReference(
        Vector4 backgroundPremul,
        Vector4 sourcePremul,
        float amount,
        float k1,
        float k2,
        float k3,
        float k4)
    {
        Vector4 scaledSource = sourcePremul * Math.Clamp(amount, 0F, 1F);
        Vector4 result = (k1 * scaledSource * backgroundPremul)
            + (k2 * scaledSource)
            + (k3 * backgroundPremul)
            + new Vector4(k4);

        result.W = Math.Clamp(result.W, 0F, 1F);
        return result;
    }

    private static Vector4 Premultiply(Vector4 straight)
        => new(straight.X * straight.W, straight.Y * straight.W, straight.Z * straight.W, straight.W);

    private static Vector4 Unpremultiply(Vector4 premultiplied)
        => premultiplied.W > 0F
            ? new Vector4(
                premultiplied.X / premultiplied.W,
                premultiplied.Y / premultiplied.W,
                premultiplied.Z / premultiplied.W,
                premultiplied.W)
            : Vector4.Zero;

    private static void AssertVector4Equal(Vector4 expected, Vector4 actual, float tolerance)
    {
        Assert.InRange(actual.X, expected.X - tolerance, expected.X + tolerance);
        Assert.InRange(actual.Y, expected.Y - tolerance, expected.Y + tolerance);
        Assert.InRange(actual.Z, expected.Z - tolerance, expected.Z + tolerance);
        Assert.InRange(actual.W, expected.W - tolerance, expected.W + tolerance);
    }
}
