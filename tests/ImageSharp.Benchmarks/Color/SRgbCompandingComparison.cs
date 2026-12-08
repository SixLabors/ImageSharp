// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Globalization;
using System.Numerics;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using SixLabors.ImageSharp.ColorProfiles.Companding;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Benchmarks;

/// <summary>
/// Measures the sRGB power curve, which uses the shared power helpers, and the SDR rational curve, for expansion and compression.
/// </summary>
/// <remarks>
/// Each benchmark converts the same colors through the shared companding traversal. Thus the measurement includes the alpha mask and the color range.
/// The setup writes the maximum error of each curve as a percentage of the exact IEC 61966-2-1 result in double precision.
/// The SDR curve is fitted only up to one, so its error is written only for intervals in the SDR range.
/// </remarks>
[Config(typeof(Config.Short))]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class SRgbCompandingComparison
{
    private const int Count = 4096;

    private Vector4[] source;
    private Vector4[] destination;

    /// <summary>
    /// Gets or sets the largest input magnitude. One gives SDR input. Two gives extended input, where half of the magnitudes are more than one.
    /// </summary>
    [Params(1F, 2F)]
    public float Maximum { get; set; }

    /// <summary>
    /// Creates repeatable signed colors, and writes the accuracy of the curves one time.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        Random random = new(42);
        this.source = new Vector4[Count];
        this.destination = new Vector4[Count];
        for (int i = 0; i < Count; i++)
        {
            this.source[i] = new Vector4(
                ((random.NextSingle() * 2F) - 1F) * this.Maximum,
                ((random.NextSingle() * 2F) - 1F) * this.Maximum,
                ((random.NextSingle() * 2F) - 1F) * this.Maximum,
                1F);
        }

        if (this.Maximum == 1F)
        {
            // The bands separate the linear segment, the region more than the junction with small results,
            // the remaining SDR interval, and the extended range more than one.
            ReadOnlySpan<float> expandBounds = [0F, SRgbCompanding.Coefficients.NonlinearThreshold, .05F, .1F, .5F, 1F, 2F, 16F];
            for (int i = 1; i < expandBounds.Length; i++)
            {
                WriteAccuracy(false, expandBounds[i - 1], expandBounds[i]);
            }

            ReadOnlySpan<float> compressBounds = [0F, SRgbCompanding.Coefficients.LinearThreshold, .01F, .1F, .5F, 1F, 2F, 16F];
            for (int i = 1; i < compressBounds.Length; i++)
            {
                WriteAccuracy(true, compressBounds[i - 1], compressBounds[i]);
            }
        }
    }

    /// <summary>
    /// Expands with the power curve.
    /// </summary>
    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Expand")]
    public void ExpandPower()
    {
        this.source.CopyTo(this.destination, 0);
        CompandingUtilities.Expand<CompandingUtilities.SymmetricCurve<SRgbCompanding.PowerCurve<SRgbCompanding.Coefficients>>>(
            this.destination,
            PixelColorRange.Extended);
    }

    /// <summary>
    /// Compresses with the power curve.
    /// </summary>
    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Compress")]
    public void CompressPower()
    {
        this.source.CopyTo(this.destination, 0);
        CompandingUtilities.Compress<CompandingUtilities.SymmetricCurve<SRgbCompanding.PowerCurve<SRgbCompanding.Coefficients>>>(
            this.destination,
            PixelColorRange.Extended);
    }

    /// <summary>
    /// Expands with the SDR rational curve and the SDR result limits.
    /// </summary>
    [Benchmark]
    [BenchmarkCategory("Expand")]
    public void ExpandSdr()
    {
        this.source.CopyTo(this.destination, 0);
        CompandingUtilities.Expand<CompandingUtilities.SymmetricCurve<SRgbCompanding.SdrCurve>>(this.destination, PixelColorRange.Sdr);
    }

    /// <summary>
    /// Compresses with the SDR rational curve and the SDR result limits.
    /// </summary>
    [Benchmark]
    [BenchmarkCategory("Compress")]
    public void CompressSdr()
    {
        this.source.CopyTo(this.destination, 0);
        CompandingUtilities.Compress<CompandingUtilities.SymmetricCurve<SRgbCompanding.SdrCurve>>(this.destination, PixelColorRange.Sdr);
    }

    /// <summary>
    /// Writes the maximum error of the curves as a percentage of the exact result, for evenly spaced inputs in one interval.
    /// </summary>
    /// <param name="compress">True for compression. False for expansion.</param>
    /// <param name="minimum">The first input.</param>
    /// <param name="maximum">The last input.</param>
    private static void WriteAccuracy(bool compress, float minimum, float maximum)
    {
        const int sampleCount = 1 << 20;
        double powerError = 0;
        double sdrError = 0;
        for (int i = 0; i <= sampleCount; i++)
        {
            float value = minimum + ((maximum - minimum) * i / sampleCount);
            double expected = compress ? ExactCompress(value) : ExactExpand(value);
            if (expected != 0)
            {
                float power = compress
                    ? SRgbCompanding.PowerCurve<SRgbCompanding.Coefficients>.Compress(value)
                    : SRgbCompanding.PowerCurve<SRgbCompanding.Coefficients>.Expand(value);

                powerError = Math.Max(powerError, Math.Abs(power - expected) / expected);

                float sdr = compress ? SRgbCompanding.SdrCurve.Compress(value) : SRgbCompanding.SdrCurve.Expand(value);
                sdrError = Math.Max(sdrError, Math.Abs(sdr - expected) / expected);
            }
        }

        Console.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "// {0} maximum error (% of exact) for input [{1}, {2}]: Power {3:G2}%{4}",
            compress ? "Compress" : "Expand",
            minimum,
            maximum,
            powerError * 100,
            maximum <= 1F ? string.Format(CultureInfo.InvariantCulture, ", Sdr {0:G2}%", sdrError * 100) : string.Empty));
    }

    /// <summary>
    /// Calculates the exact IEC 61966-2-1 expansion for a nonnegative input in double precision.
    /// </summary>
    /// <param name="value">The nonnegative sRGB component.</param>
    /// <returns>The linear component.</returns>
    private static double ExactExpand(double value)
        => value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);

    /// <summary>
    /// Calculates the exact IEC 61966-2-1 compression for a nonnegative input in double precision.
    /// </summary>
    /// <param name="value">The nonnegative linear component.</param>
    /// <returns>The sRGB component.</returns>
    private static double ExactCompress(double value)
        => value <= 0.04045 / 12.92 ? value * 12.92 : (1.055 * Math.Pow(value, 1 / 2.4)) - 0.055;

    /* Results 08.12.2026
    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10075)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.100
    [Host]     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
    Job-LLNDTB : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
    Arguments=/p:DebugType=portable  IterationCount=3  LaunchCount=5
    WarmupCount=3

    | Method        | Categories | Maximum | Mean     | Error     | StdDev    | Ratio | Allocated | Alloc Ratio |
    |-------------- |----------- |-------- |---------:|----------:|----------:|------:|----------:|------------:|
    | CompressPower | Compress   | 1       | 4.512 us | 0.0100 us | 0.0094 us |  1.00 |         - |          NA |
    | CompressSdr   | Compress   | 1       | 2.918 us | 0.0049 us | 0.0046 us |  0.65 |         - |          NA |
    | CompressPower | Compress   | 2       | 4.492 us | 0.0063 us | 0.0059 us |  1.00 |         - |          NA |
    | CompressSdr   | Compress   | 2       | 2.908 us | 0.0051 us | 0.0048 us |  0.65 |         - |          NA |
    | ExpandPower   | Expand     | 1       | 5.136 us | 0.0355 us | 0.0332 us |  1.00 |         - |          NA |
    | ExpandSdr     | Expand     | 1       | 2.669 us | 0.0093 us | 0.0087 us |  0.52 |         - |          NA |
    | ExpandPower   | Expand     | 2       | 5.110 us | 0.0071 us | 0.0066 us |  1.00 |         - |          NA |
    | ExpandSdr     | Expand     | 2       | 2.669 us | 0.0128 us | 0.0119 us |  0.52 |         - |          NA |

    Expand maximum error (% of exact) for input [0, 0.04045]: Power 6.5E-06%, Sdr 6.5E-06%
    Expand maximum error (% of exact) for input [0.04045, 0.05]: Power 0.00013%, Sdr 0.00076%
    Expand maximum error (% of exact) for input [0.05, 0.1]: Power 0.00015%, Sdr 0.00055%
    Expand maximum error (% of exact) for input [0.1, 0.5]: Power 0.00013%, Sdr 0.00024%
    Expand maximum error (% of exact) for input [0.5, 1]: Power 0.00011%, Sdr 3.3E-05%
    Expand maximum error (% of exact) for input [1, 2]: Power 0.00012%
    Expand maximum error (% of exact) for input [2, 16]: Power 0.00017%
    Compress maximum error (% of exact) for input [0, 0.003130805]: Power 7.1E-05%, Sdr 7.1E-05%
    Compress maximum error (% of exact) for input [0.003130805, 0.01]: Power 0.00016%, Sdr 0.00026%
    Compress maximum error (% of exact) for input [0.01, 0.1]: Power 0.0001%, Sdr 9.7E-05%
    Compress maximum error (% of exact) for input [0.1, 0.5]: Power 7.9E-05%, Sdr 5.4E-05%
    Compress maximum error (% of exact) for input [0.5, 1]: Power 7E-05%, Sdr 4.4E-05%
    Compress maximum error (% of exact) for input [1, 2]: Power 6.5E-05%
    Compress maximum error (% of exact) for input [2, 16]: Power 7.5E-05%
    */
}
