// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Transforms;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.Processing.Processors.Transforms;

[Trait("Category", "Processors")]
public class ResamplerTests
{
    [Theory]
    [InlineData(-2, 0)]
    [InlineData(-1, 0)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    public static void BicubicWindowOscillatesCorrectly(float x, float expected)
    {
        IResampler sampler = KnownResamplers.Bicubic;
        float result = sampler.GetValue(x);

        Assert.Equal(result, expected);
    }

    [Theory]
    [InlineData(-4, 0)]
    [InlineData(-3, 0)]
    [InlineData(-2, 0)]
    [InlineData(-1, 0)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    [InlineData(3, 0)]
    [InlineData(4, 0)]
    public static void KaiserWindowOscillatesCorrectly(float x, float expected)
    {
        IResampler sampler = KnownResamplers.Kaiser;
        float result = sampler.GetValue(x);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(4F, 6.5F)]
    [InlineData(3F, 4F)]
    [InlineData(3F, 2F)]
    [InlineData(3F, 3.75F)]
    [InlineData(3F, 0F)]
    [InlineData(4F, 14F)]
    [InlineData(4F, 40F)]
    public static void KaiserMatchesAnalyticFormula(float radius, float beta)
    {
        KaiserResampler sampler = new(radius, beta);

        Assert.Equal(radius, sampler.Radius);
        Assert.Equal(beta, sampler.Beta);
        Assert.Equal(1F, sampler.GetValue(0F));
        Assert.Equal(0F, sampler.GetValue(radius));
        Assert.Equal(0F, sampler.GetValue(-radius));
        Assert.Equal(0F, sampler.GetValue(radius + 0.5F));
        Assert.Equal(0F, sampler.GetValue(float.NaN));
        Assert.Equal(0F, sampler.GetValue(float.PositiveInfinity));
        Assert.Equal(0F, sampler.GetValue(float.NegativeInfinity));

        double i0Beta = ExactBesselI0(beta);
        const int Steps = 64;
        for (int i = 1; i < Steps; i++)
        {
            float x = (radius * i) / Steps;
            float actualPos = sampler.GetValue(x);
            float actualNeg = sampler.GetValue(-x);

            // Even kernel symmetry must be exact.
            Assert.Equal(actualPos, actualNeg);

            double t = x / (double)radius;
            double u = beta * Math.Sqrt(Math.Max(0D, 1D - (t * t)));
            double piX = Math.PI * x;
            double sinc = Math.Sin(piX) / piX;
            if (Math.Abs(sinc) < Constants.Epsilon)
            {
                sinc = 0D;
            }

            double expected = sinc * (ExactBesselI0(u) / i0Beta);
            Assert.InRange(Math.Abs(actualPos - expected), 0D, 1e-5D);
        }
    }

    [Fact]
    public static void KaiserVectorizedMatchesScalar()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            ValidateKaiserVectorizedMatchesScalar,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    [Fact]
    public static void KaiserResamplerValidatesParameters()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaiserResampler(0F, 6.5F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaiserResampler(-1F, 6.5F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaiserResampler(float.NaN, 6.5F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaiserResampler(float.PositiveInfinity, 6.5F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaiserResampler(float.NegativeInfinity, 6.5F));
        Assert.Throws<ArgumentException>(() => new KaiserResampler(float.Epsilon, 6.5F));

        Assert.Throws<ArgumentOutOfRangeException>(() => new KaiserResampler(4F, -0.1F));
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaiserResampler(4F, float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaiserResampler(4F, float.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaiserResampler(4F, float.NegativeInfinity));
        Assert.Throws<ArgumentException>(() => new KaiserResampler(4F, 120F));
    }

    [Theory]
    [InlineData(-2, 0)]
    [InlineData(-1, 0)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    public static void Lanczos3WindowOscillatesCorrectly(float x, float expected)
    {
        IResampler sampler = KnownResamplers.Lanczos3;
        float result = sampler.GetValue(x);

        Assert.Equal(result, expected);
    }

    [Theory]
    [InlineData(-4, 0)]
    [InlineData(-2, 0)]
    [InlineData(0, 1)]
    [InlineData(2, 0)]
    [InlineData(4, 0)]
    public static void Lanczos5WindowOscillatesCorrectly(float x, float expected)
    {
        IResampler sampler = KnownResamplers.Lanczos5;
        float result = sampler.GetValue(x);

        Assert.Equal(result, expected);
    }

    [Theory]
    [InlineData(-2, 0)]
    [InlineData(-1, 0)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    public static void TriangleWindowOscillatesCorrectly(float x, float expected)
    {
        IResampler sampler = KnownResamplers.Triangle;
        float result = sampler.GetValue(x);

        Assert.Equal(result, expected);
    }

    /// <summary>
    /// Verifies that <see cref="KaiserResampler"/> produces matching weights across scalar, 128-bit, 256-bit, and 512-bit lanes.
    /// </summary>
    private static void ValidateKaiserVectorizedMatchesScalar()
    {
        KaiserResampler[] samplers =
        [
            default,
            new(3F, 0F),
            new(3F, 2.5F),
            new(3F, 3.75F),
            new(3F, 4F),
            KaiserResampler.Kaiser,
            new(4F, 40F),
        ];

        // Include the largest float strictly below 3 to exercise clamping when ax < radius yet ax * invRadius rounds to 1.
        float belowThree = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(3F) - 1);

        // Cover all-large-u vectors, all-small-u vectors, and mixed vectors with boundary/special lanes.
        float[][] sampleGroups =
        [
            [0F, 0.125F, -0.25F, 0.375F, 0.5F, -0.625F, 0.75F, -0.875F, 1.0F, -1.125F, 1.25F, -1.375F, 1.5F, -1.625F, 1.75F, -1.875F],
            [2.6F, -2.7F, 2.8F, -2.9F, belowThree, -belowThree, 3.2F, -3.3F, 3.4F, -3.5F, 3.6F, -3.7F, 3.8F, -3.9F, 3.95F, -3.99F],
            [0F, -0.5F, 1.5F, -2.75F, 3.5F, -3.95F, 4.0F, -4.5F, float.NaN, float.PositiveInfinity, float.NegativeInfinity, 0.0001F, 1F, 2F, 3F, -3.25F],
        ];

        foreach (KaiserResampler sampler in samplers)
        {
            foreach (float[] values in sampleGroups)
            {
                Vector512<float> v512 = sampler.GetValue(Vector512.Create(values));
                for (int i = 0; i < 16; i++)
                {
                    AssertScalarVectorMatch(sampler.GetValue(values[i]), v512.GetElement(i));
                }

                for (int offset = 0; offset < 16; offset += 8)
                {
                    Vector256<float> v256 = sampler.GetValue(Vector256.Create(values.AsSpan(offset, 8)));
                    for (int i = 0; i < 8; i++)
                    {
                        AssertScalarVectorMatch(sampler.GetValue(values[offset + i]), v256.GetElement(i));
                    }
                }

                for (int offset = 0; offset < 16; offset += 4)
                {
                    Vector128<float> v128 = sampler.GetValue(Vector128.Create(values.AsSpan(offset, 4)));
                    for (int i = 0; i < 4; i++)
                    {
                        AssertScalarVectorMatch(sampler.GetValue(values[offset + i]), v128.GetElement(i));
                    }
                }
            }
        }
    }

    /// <summary>
    /// Asserts that a vectorized kernel weight matches the scalar kernel weight.
    /// </summary>
    /// <param name="expected">The scalar weight.</param>
    /// <param name="actual">The SIMD lane weight.</param>
    private static void AssertScalarVectorMatch(float expected, float actual)
    {
        Assert.False(float.IsNaN(actual));
        if (expected is 0F or 1F)
        {
            Assert.Equal(expected, actual);
        }
        else
        {
            Assert.InRange(MathF.Abs(expected - actual), 0F, 1e-6F);
        }
    }

    /// <summary>
    /// Computes the zeroth-order modified Bessel function <c>I0(x)</c> in double precision via its exact power series
    /// <c>sum_{k=0..inf} (x^2 / 4)^k / (k!)^2</c> as an independent test oracle.
    /// </summary>
    private static double ExactBesselI0(double x)
    {
        double sum = 1D;
        double term = 1D;
        double quarterXSquared = 0.25D * x * x;

        for (int k = 1; k < 256; k++)
        {
            term *= quarterXSquared / ((double)k * k);
            sum += term;
            if (term <= sum * 1e-16D)
            {
                break;
            }
        }

        return sum;
    }
}
