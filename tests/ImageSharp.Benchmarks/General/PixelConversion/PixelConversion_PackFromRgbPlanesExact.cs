// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using BenchmarkDotNet.Attributes;
using SixLabors.ImageSharp.PixelFormats;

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
    /// Packs a row using the legacy decoder contract with three writable destination pixels beyond the row.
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

    /* Results 07.12.2026
    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10075)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.100
      [Host]     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
      DefaultJob : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4


    | Method             | Count | Mean       | Error     | StdDev    | Ratio | RatioSD |
    |------------------- |------ |-----------:|----------:|----------:|------:|--------:|
    | PaddedDestination  | 23    |  11.275 ns | 0.1313 ns | 0.1228 ns |  1.00 |    0.01 |
    | PaddedProxyAndCopy | 23    |  15.254 ns | 0.2301 ns | 0.1922 ns |  1.35 |    0.02 |
    | ExactDestination   | 23    |   9.441 ns | 0.1102 ns | 0.0976 ns |  0.84 |    0.01 |
    |                    |       |            |           |           |       |         |
    | PaddedDestination  | 1920  |  87.293 ns | 0.7431 ns | 0.6951 ns |  1.00 |    0.01 |
    | PaddedProxyAndCopy | 1920  | 115.002 ns | 0.9818 ns | 0.9643 ns |  1.32 |    0.01 |
    | ExactDestination   | 1920  |  87.608 ns | 0.8259 ns | 0.7726 ns |  1.00 |    0.01 |
    |                    |       |            |           |           |       |         |
    | PaddedDestination  | 1927  |  88.033 ns | 0.7466 ns | 0.5829 ns |  1.00 |    0.01 |
    | PaddedProxyAndCopy | 1927  | 118.611 ns | 1.3457 ns | 1.1930 ns |  1.35 |    0.02 |
    | ExactDestination   | 1927  |  86.298 ns | 0.5253 ns | 0.4914 ns |  0.98 |    0.01 |
    |                    |       |            |           |           |       |         |
    | PaddedDestination  | 4242  | 187.079 ns | 2.8702 ns | 2.2409 ns |  1.00 |    0.02 |
    | PaddedProxyAndCopy | 4242  | 259.558 ns | 5.1080 ns | 8.1019 ns |  1.39 |    0.05 |
    | ExactDestination   | 4242  | 186.648 ns | 3.5066 ns | 3.1085 ns |  1.00 |    0.02 |
    */
}
