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

    /* Results 08.12.2026
BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10075)
AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 11.0.100
  [Host]     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
  DefaultJob : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4

| Method             | Count | Mean       | Error     | StdDev    | Ratio | RatioSD |
|------------------- |------ |-----------:|----------:|----------:|------:|--------:|
| PaddedDestination  | 23    |   9.957 ns | 0.0870 ns | 0.0814 ns |  1.00 |    0.01 |
| PaddedProxyAndCopy | 23    |  11.539 ns | 0.0668 ns | 0.0625 ns |  1.16 |    0.01 |
| ExactDestination   | 23    |   9.214 ns | 0.0578 ns | 0.0513 ns |  0.93 |    0.01 |
|                    |       |            |           |           |       |         |
| PaddedDestination  | 1920  |  83.592 ns | 0.6058 ns | 0.5370 ns |  1.00 |    0.01 |
| PaddedProxyAndCopy | 1920  | 117.670 ns | 0.4576 ns | 0.3821 ns |  1.41 |    0.01 |
| ExactDestination   | 1920  |  82.493 ns | 0.4639 ns | 0.3874 ns |  0.99 |    0.01 |
|                    |       |            |           |           |       |         |
| PaddedDestination  | 1927  |  85.762 ns | 1.0713 ns | 0.9497 ns |  1.00 |    0.02 |
| PaddedProxyAndCopy | 1927  | 121.481 ns | 0.8369 ns | 0.7419 ns |  1.42 |    0.02 |
| ExactDestination   | 1927  |  84.154 ns | 0.7777 ns | 0.7275 ns |  0.98 |    0.01 |
|                    |       |            |           |           |       |         |
| PaddedDestination  | 4242  | 182.512 ns | 1.2176 ns | 1.1389 ns |  1.00 |    0.01 |
| PaddedProxyAndCopy | 4242  | 241.054 ns | 0.7428 ns | 0.5799 ns |  1.32 |    0.01 |
| ExactDestination   | 4242  | 182.697 ns | 0.9349 ns | 0.8287 ns |  1.00 |    0.01 |
*/
}
