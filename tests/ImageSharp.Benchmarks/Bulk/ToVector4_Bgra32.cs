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
    public void PixelOperations_Base() => BasePixelOperations<Bgra32>.Shared.ToVector4(
            this.Configuration,
            this.Source.GetSpan(),
            this.Destination.GetSpan(),
            PixelVectorRepresentation.Native);

    /* Results 17.12.2026
    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.101
      [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
      Job-RCQXAA : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4

    Arguments=/p:DebugType=portable  IterationCount=3  LaunchCount=1
    WarmupCount=3

    | Method                      | Count | Mean         | Error      | StdDev     | Ratio | RatioSD | Allocated | Alloc Ratio |
    |---------------------------- |------ |-------------:|-----------:|-----------:|------:|--------:|----------:|------------:|
    | PixelOperations_Base        | 7     |     9.185 ns |   6.780 ns |  0.3716 ns |  1.00 |    0.05 |         - |          NA |
    | PixelOperations_Specialized | 7     |    14.796 ns |  11.162 ns |  0.6118 ns |  1.61 |    0.08 |         - |          NA |
    |                             |       |              |            |            |       |         |           |             |
    | PixelOperations_Base        | 16    |    16.799 ns |  43.072 ns |  2.3609 ns |  1.01 |    0.18 |         - |          NA |
    | PixelOperations_Specialized | 16    |    18.060 ns |  21.759 ns |  1.1927 ns |  1.09 |    0.15 |         - |          NA |
    |                             |       |              |            |            |       |         |           |             |
    | PixelOperations_Base        | 64    |    46.323 ns |  24.688 ns |  1.3532 ns |  1.00 |    0.04 |         - |          NA |
    | PixelOperations_Specialized | 64    |    35.803 ns |  11.965 ns |  0.6558 ns |  0.77 |    0.02 |         - |          NA |
    |                             |       |              |            |            |       |         |           |             |
    | PixelOperations_Base        | 67    |    49.353 ns |  26.893 ns |  1.4741 ns |  1.00 |    0.04 |         - |          NA |
    | PixelOperations_Specialized | 67    |    33.742 ns |  19.510 ns |  1.0694 ns |  0.68 |    0.03 |         - |          NA |
    |                             |       |              |            |            |       |         |           |             |
    | PixelOperations_Base        | 256   |   194.776 ns | 267.860 ns | 14.6823 ns |  1.00 |    0.09 |         - |          NA |
    | PixelOperations_Specialized | 256   |   195.504 ns |  91.320 ns |  5.0056 ns |  1.01 |    0.07 |         - |          NA |
    |                             |       |              |            |            |       |         |           |             |
    | PixelOperations_Base        | 2048  | 1,711.142 ns | 498.337 ns | 27.3155 ns |  1.00 |    0.02 |         - |          NA |
    | PixelOperations_Specialized | 2048  |   675.095 ns | 999.749 ns | 54.7996 ns |  0.39 |    0.03 |         - |          NA |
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
    public void PixelOperations_Base() => BasePixelOperations<Bgra32P>.Shared.ToVector4(
            this.Configuration,
            this.Source.GetSpan(),
            this.Destination.GetSpan(),
            PixelVectorRepresentation.Native);

    // #### 2026-12-17 ####
    //
    // BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
    // AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    // .NET SDK 11.0.101
    //   [Host]   : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
    //   ShortRun : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
    //
    // Job=ShortRun  Arguments=/p:DebugType=portable  IterationCount=5
    // IterationTime=150ms  LaunchCount=1  WarmupCount=3
    //
    // | Method                      | Count | Mean         | Error       | StdDev     | Ratio | RatioSD | Code Size | Allocated | Alloc Ratio |
    // |---------------------------- |------ |-------------:|------------:|-----------:|------:|--------:|----------:|----------:|------------:|
    // | PixelOperations_Base        | 7     |     8.597 ns |   0.3860 ns |  0.0597 ns |  1.00 |    0.01 |   1,101 B |         - |          NA |
    // | PixelOperations_Specialized | 7     |    14.485 ns |   3.4090 ns |  0.5276 ns |  1.68 |    0.06 |   1,582 B |         - |          NA |
    // |                             |       |              |             |            |       |         |           |           |             |
    // | PixelOperations_Base        | 16    |    15.186 ns |   2.3402 ns |  0.6077 ns |  1.00 |    0.05 |   1,101 B |         - |          NA |
    // | PixelOperations_Specialized | 16    |    17.827 ns |   1.2875 ns |  0.1992 ns |  1.18 |    0.04 |   1,582 B |         - |          NA |
    // |                             |       |              |             |            |       |         |           |           |             |
    // | PixelOperations_Base        | 64    |    48.681 ns |   3.9410 ns |  0.6099 ns |  1.00 |    0.02 |   1,101 B |         - |          NA |
    // | PixelOperations_Specialized | 64    |    33.763 ns |   1.1352 ns |  0.2948 ns |  0.69 |    0.01 |   1,582 B |         - |          NA |
    // |                             |       |              |             |            |       |         |           |           |             |
    // | PixelOperations_Base        | 67    |    53.011 ns |  11.5732 ns |  3.0055 ns |  1.00 |    0.07 |   1,101 B |         - |          NA |
    // | PixelOperations_Specialized | 67    |    42.533 ns |   3.8456 ns |  0.9987 ns |  0.80 |    0.04 |   1,582 B |         - |          NA |
    // |                             |       |              |             |            |       |         |           |           |             |
    // | PixelOperations_Base        | 256   |   179.068 ns |  26.0684 ns |  6.7699 ns |  1.00 |    0.05 |   1,101 B |         - |          NA |
    // | PixelOperations_Specialized | 256   |   108.305 ns |  23.2947 ns |  6.0495 ns |  0.61 |    0.04 |   1,582 B |         - |          NA |
    // |                             |       |              |             |            |       |         |           |           |             |
    // | PixelOperations_Base        | 2048  | 1,337.690 ns | 116.1707 ns | 17.9775 ns |  1.00 |    0.02 |   1,101 B |         - |          NA |
    // | PixelOperations_Specialized | 2048  |   722.129 ns |  52.7409 ns |  8.1617 ns |  0.54 |    0.01 |   1,582 B |         - |          NA |
}
