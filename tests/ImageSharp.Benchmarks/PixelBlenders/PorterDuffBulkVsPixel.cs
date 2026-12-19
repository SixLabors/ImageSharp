// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.PixelFormats.PixelBlenders;

namespace SixLabors.ImageSharp.Benchmarks;

/// <summary>
/// Compares source-over blending for one row and for each pixel in the same row.
/// </summary>
public class PorterDuffBulkVsPixel
{
    private readonly PixelBlender<Rgba32> blender = DefaultPixelBlenders<Rgba32>.NormalSrcOver;
    private readonly Configuration configuration = Configuration.Default.Clone();
    private Rgba32[] background;
    private Rgba32[] source;
    private Rgba32[] destination;
    private float[] amount;
    private Vector4[] workingBuffer;

    /// <summary>
    /// Gets or sets the number of pixels in the row.
    /// </summary>
    [Params(7, 800, 4096)]
    public int Count { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to blend in linear RGB.
    /// </summary>
    [ParamsAllValues]
    public bool Compand { get; set; }

    /// <summary>
    /// Creates the inputs for both methods. A separate destination keeps the inputs unchanged.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        this.configuration.SetGraphicsOptions(options => options.Compand = this.Compand);
        this.background = new Rgba32[this.Count];
        this.source = new Rgba32[this.Count];
        this.destination = new Rgba32[this.Count];
        this.amount = new float[this.Count];
        this.workingBuffer = new Vector4[this.Count * 3];

        Random random = new(42);
        random.NextBytes(MemoryMarshal.AsBytes(this.background.AsSpan()));
        random.NextBytes(MemoryMarshal.AsBytes(this.source.AsSpan()));
        for (int i = 0; i < this.Count; i++)
        {
            this.amount[i] = random.NextSingle();
        }
    }

    /// <summary>
    /// Blends one pixel per call.
    /// </summary>
    [Benchmark(Baseline = true)]
    public void BulkPixelConvert()
    {
        for (int i = 0; i < this.destination.Length; i++)
        {
            this.destination[i] = this.blender.Blend(this.configuration, this.background[i], this.source[i], this.amount[i]);
        }
    }

    /// <summary>
    /// Blends the same pixels in one call with reusable row storage.
    /// </summary>
    [Benchmark]
    public void BulkVectorConvert()
        => this.blender.Blend<Rgba32>(this.configuration, this.destination, this.background, this.source, this.amount, this.workingBuffer);
}

/* Results 17.12.2026
BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 11.0.101
  [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
  Job-HUFTUD : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4

IterationCount=5  LaunchCount=1  WarmupCount=5

| Method            | Count | Compand | Mean          | Error        | StdDev       | Ratio | RatioSD | Allocated | Alloc Ratio |
|------------------ |------ |-------- |--------------:|-------------:|-------------:|------:|--------:|----------:|------------:|
| BulkPixelConvert  | 7     | False   |      65.18 ns |     4.070 ns |     1.057 ns |  1.00 |    0.02 |         - |          NA |
| BulkVectorConvert | 7     | False   |      50.11 ns |     4.008 ns |     1.041 ns |  0.77 |    0.02 |         - |          NA |
|                   |       |         |               |              |              |       |         |           |             |
| BulkPixelConvert  | 7     | True    |     178.08 ns |     9.164 ns |     2.380 ns |  1.00 |    0.02 |         - |          NA |
| BulkVectorConvert | 7     | True    |      97.70 ns |     6.146 ns |     1.596 ns |  0.55 |    0.01 |         - |          NA |
|                   |       |         |               |              |              |       |         |           |             |
| BulkPixelConvert  | 800   | False   |   7,524.66 ns |   606.991 ns |   157.634 ns |  1.00 |    0.03 |         - |          NA |
| BulkVectorConvert | 800   | False   |   1,342.71 ns |   112.831 ns |    29.302 ns |  0.18 |    0.00 |         - |          NA |
|                   |       |         |               |              |              |       |         |           |             |
| BulkPixelConvert  | 800   | True    |  20,080.78 ns |   942.219 ns |   244.691 ns |  1.00 |    0.02 |         - |          NA |
| BulkVectorConvert | 800   | True    |   2,655.06 ns |   151.009 ns |    39.217 ns |  0.13 |    0.00 |         - |          NA |
|                   |       |         |               |              |              |       |         |           |             |
| BulkPixelConvert  | 4096  | False   |  38,095.86 ns | 2,350.528 ns |   610.425 ns |  1.00 |    0.02 |         - |          NA |
| BulkVectorConvert | 4096  | False   |   6,794.10 ns |   193.220 ns |    50.179 ns |  0.18 |    0.00 |         - |          NA |
|                   |       |         |               |              |              |       |         |           |             |
| BulkPixelConvert  | 4096  | True    | 103,440.89 ns | 8,596.799 ns | 2,232.561 ns |  1.00 |    0.03 |         - |          NA |
| BulkVectorConvert | 4096  | True    |  13,644.66 ns |   466.467 ns |   121.140 ns |  0.13 |    0.00 |         - |          NA |
*/
