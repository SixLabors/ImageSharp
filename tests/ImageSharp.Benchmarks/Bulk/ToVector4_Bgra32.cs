// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using BenchmarkDotNet.Attributes;

using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Benchmarks.Bulk;

[Config(typeof(Config.Short))]
public class ToVector4_Bgra32 : ToVector4<Bgra32>
{
    [Benchmark(Baseline = true)]
    public void PixelOperations_Base()
    {
        new PixelOperations<Bgra32>().ToVector4(
            this.Configuration,
            this.Source.GetSpan(),
            this.Destination.GetSpan());
    }

    /* Results 08.12.2026
BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10075)
AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 11.0.100
  [Host]     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
  Job-RCQXAA : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4

Arguments=/p:DebugType=portable  IterationCount=3  LaunchCount=1
WarmupCount=3

| Method                      | Count | Mean        | Error      | StdDev    | Ratio | RatioSD | Gen0   | Allocated | Alloc Ratio |
|---------------------------- |------ |------------:|-----------:|----------:|------:|--------:|-------:|----------:|------------:|
| PixelOperations_Base        | 7     |    15.77 ns |  41.874 ns |  2.295 ns |  1.01 |    0.17 | 0.0014 |      24 B |        1.00 |
| PixelOperations_Specialized | 7     |    16.89 ns |   3.524 ns |  0.193 ns |  1.09 |    0.13 |      - |         - |        0.00 |
|                             |       |             |            |           |       |         |        |           |             |
| PixelOperations_Base        | 16    |    20.11 ns |   3.200 ns |  0.175 ns |  1.00 |    0.01 | 0.0014 |      24 B |        1.00 |
| PixelOperations_Specialized | 16    |    23.12 ns |   2.399 ns |  0.131 ns |  1.15 |    0.01 |      - |         - |        0.00 |
|                             |       |             |            |           |       |         |        |           |             |
| PixelOperations_Base        | 64    |    57.12 ns |   4.433 ns |  0.243 ns |  1.00 |    0.01 | 0.0014 |      24 B |        1.00 |
| PixelOperations_Specialized | 64    |    27.33 ns |   5.732 ns |  0.314 ns |  0.48 |    0.01 |      - |         - |        0.00 |
|                             |       |             |            |           |       |         |        |           |             |
| PixelOperations_Base        | 67    |    59.89 ns |  12.587 ns |  0.690 ns |  1.00 |    0.01 | 0.0014 |      24 B |        1.00 |
| PixelOperations_Specialized | 67    |    27.12 ns |  18.076 ns |  0.991 ns |  0.45 |    0.02 |      - |         - |        0.00 |
|                             |       |             |            |           |       |         |        |           |             |
| PixelOperations_Base        | 256   |   216.20 ns |  31.482 ns |  1.726 ns |  1.00 |    0.01 | 0.0014 |      24 B |        1.00 |
| PixelOperations_Specialized | 256   |    43.52 ns |   5.286 ns |  0.290 ns |  0.20 |    0.00 |      - |         - |        0.00 |
|                             |       |             |            |           |       |         |        |           |             |
| PixelOperations_Base        | 2048  | 1,644.22 ns | 187.145 ns | 10.258 ns |  1.00 |    0.01 |      - |      24 B |        1.00 |
| PixelOperations_Specialized | 2048  |   225.38 ns |   8.606 ns |  0.472 ns |  0.14 |    0.00 |      - |         - |        0.00 |
*/
}

/// <summary>
/// Measures bulk conversion from premultiplied <see cref="Bgra32P"/> pixels to <see cref="System.Numerics.Vector4"/> values.
/// </summary>
[Config(typeof(Config.Analysis))]
public class ToVector4_Bgra32P : ToVector4<Bgra32P>
{
    /// <summary>
    /// Measures the scalar implementation used as the comparison baseline.
    /// </summary>
    [Benchmark(Baseline = true)]
    public void PixelOperations_Base()
    {
        new PixelOperations<Bgra32P>().ToVector4(
            this.Configuration,
            this.Source.GetSpan(),
            this.Destination.GetSpan());
    }

    // BenchmarkDotNet v0.15.8, Windows 11 (10.0.26200.8737/25H2/2025Update/HudsonValley2)
    // AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    // .NET 8.0.28, X64 RyuJIT x86-64-v4
    //
    // | Method                      | Count | Mean        | Error    | StdDev   | Ratio | RatioSD | Code Size | Allocated |
    // |---------------------------- |------ |------------:|---------:|---------:|------:|--------:|----------:|----------:|
    // | PixelOperations_Base        | 64    |    58.05 ns | 3.204 ns | 4.795 ns |  1.01 |    0.11 |     932 B |         - |
    // | PixelOperations_Specialized | 64    |    84.78 ns | 0.467 ns | 0.669 ns |  1.47 |    0.12 |   3,731 B |         - |
    // | PixelOperations_Base        | 256   |   208.93 ns | 0.345 ns | 0.484 ns |  1.00 |    0.00 |     958 B |         - |
    // | PixelOperations_Specialized | 256   |   106.50 ns | 0.280 ns | 0.410 ns |  0.51 |    0.00 |   3,738 B |         - |
    // | PixelOperations_Base        | 2048  | 1,617.39 ns | 3.380 ns | 4.848 ns |  1.00 |    0.00 |     958 B |         - |
    // | PixelOperations_Specialized | 2048  |   269.90 ns | 0.666 ns | 0.976 ns |  0.17 |    0.00 |   3,735 B |         - |
}
