// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using BenchmarkDotNet.Attributes;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.PixelFormats.Operations;

namespace SixLabors.ImageSharp.Benchmarks.General.PixelConversion;

/// <summary>
/// Measures planar RGB packing for padded and exact-length decoder rows.
/// </summary>
public class PixelConversion_PackFromRgbPlanesExact
{
    private byte[] red;
    private byte[] green;
    private byte[] blue;
    private Rgb24[] exactDestination;
    private Rgb24[] paddedDestination;

    /// <summary>
    /// Gets or sets the decoded row width.
    /// </summary>
    // 23 and 1927 end in the 4-pixel steps and the scalar remainder after the 16-pixel batches.
    [Params(23, 1920, 1927, 4242)]
    public int Count { get; set; }

    /// <summary>
    /// Creates deterministic component planes and destination rows outside the measured operation.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        this.red = new byte[this.Count];
        this.green = new byte[this.Count];
        this.blue = new byte[this.Count];
        this.exactDestination = new Rgb24[this.Count];
        this.paddedDestination = new Rgb24[this.Count + 3];

        new Random(42).NextBytes(this.red);
        new Random(43).NextBytes(this.green);
        new Random(44).NextBytes(this.blue);
    }

    /// <summary>
    /// Packs a row with three writable destination pixels beyond the row.
    /// </summary>
    [Benchmark(Baseline = true)]
    public void PaddedDestination() => SimdUtils.PackFromRgbPlanes(this.red, this.green, this.blue, this.paddedDestination);

    /// <summary>
    /// Packs through a padded proxy and copies the completed row, matching the former decoder fallback.
    /// </summary>
    [Benchmark]
    public void PaddedProxyAndCopy()
    {
        SimdUtils.PackFromRgbPlanes(this.red, this.green, this.blue, this.paddedDestination);
        this.paddedDestination.AsSpan(0, this.Count).CopyTo(this.exactDestination);
    }

    /// <summary>
    /// Packs a row directly into the exact-length destination exposed by an image frame.
    /// </summary>
    [Benchmark]
    public void ExactDestination() => SimdUtils.PackFromRgbPlanes(this.red, this.green, this.blue, this.exactDestination);

    /// <summary>
    /// Packs the same exact-length row through the pixel conversion used by decoders.
    /// </summary>
    [Benchmark]
    public void PackFromRgbPlanes()
        => PixelOperations.PackFromRgbPlanes(Configuration.Default, this.red, this.green, this.blue, this.exactDestination);

    /* Results 17.12.2026
    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.101
      [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
      Job-OSLCDH : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4

    IterationCount=5  IterationTime=150ms  LaunchCount=1
    WarmupCount=3

    | Method             | Count | Mean       | Error      | StdDev     | Ratio | RatioSD | Allocated | Alloc Ratio |
    |------------------- |------ |-----------:|-----------:|-----------:|------:|--------:|----------:|------------:|
    | PaddedDestination  | 23    |   9.063 ns |   2.250 ns |  0.5843 ns |  1.00 |    0.08 |         - |          NA |
    | PaddedProxyAndCopy | 23    |  11.190 ns |   1.253 ns |  0.3254 ns |  1.24 |    0.08 |         - |          NA |
    | ExactDestination   | 23    |  11.093 ns |   8.360 ns |  2.1710 ns |  1.23 |    0.23 |         - |          NA |
    | PackFromRgbPlanes  | 23    |  13.001 ns |   4.966 ns |  1.2895 ns |  1.44 |    0.15 |         - |          NA |
    |                    |       |            |            |            |       |         |           |             |
    | PaddedDestination  | 1920  |  88.955 ns |  14.674 ns |  3.8108 ns |  1.00 |    0.06 |         - |          NA |
    | PaddedProxyAndCopy | 1920  | 126.378 ns |  35.702 ns |  9.2716 ns |  1.42 |    0.11 |         - |          NA |
    | ExactDestination   | 1920  |  89.702 ns |  23.419 ns |  6.0819 ns |  1.01 |    0.07 |         - |          NA |
    | PackFromRgbPlanes  | 1920  |  90.163 ns |   9.615 ns |  1.4879 ns |  1.02 |    0.04 |         - |          NA |
    |                    |       |            |            |            |       |         |           |             |
    | PaddedDestination  | 1927  |  86.544 ns |  10.801 ns |  2.8051 ns |  1.00 |    0.04 |         - |          NA |
    | PaddedProxyAndCopy | 1927  | 119.396 ns |  16.394 ns |  4.2576 ns |  1.38 |    0.06 |         - |          NA |
    | ExactDestination   | 1927  |  86.266 ns |   2.953 ns |  0.4570 ns |  1.00 |    0.03 |         - |          NA |
    | PackFromRgbPlanes  | 1927  |  94.225 ns |  11.758 ns |  3.0535 ns |  1.09 |    0.05 |         - |          NA |
    |                    |       |            |            |            |       |         |           |             |
    | PaddedDestination  | 4242  | 185.836 ns |  12.046 ns |  3.1282 ns |  1.00 |    0.02 |         - |          NA |
    | PaddedProxyAndCopy | 4242  | 288.584 ns | 106.925 ns | 27.7682 ns |  1.55 |    0.14 |         - |          NA |
    | ExactDestination   | 4242  | 190.156 ns |  16.771 ns |  4.3554 ns |  1.02 |    0.03 |         - |          NA |
    | PackFromRgbPlanes  | 4242  | 189.646 ns |  32.704 ns |  5.0609 ns |  1.02 |    0.03 |         - |          NA |
    */
}
