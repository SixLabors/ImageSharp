// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using BenchmarkDotNet.Attributes;

using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Benchmarks.Bulk;

[Config(typeof(Config.Short))]
public class ToVector4_Rgb24 : ToVector4<Rgb24>
{
    [Benchmark(Baseline = true)]
    public void PixelOperations_Base() => BasePixelOperations<Rgb24>.Shared.ToVector4(
            this.Configuration,
            this.Source.GetSpan(),
            this.Destination.GetSpan(),
            PixelVectorRepresentation.Native);

    /* Results 17.12.2026
    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.101
      [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
      Job-QJIJER : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4

    Arguments=/p:DebugType=portable  IterationCount=5  IterationTime=150ms
    LaunchCount=1  WarmupCount=3

    | Method                      | Count | Mean         | Error      | StdDev    | Ratio | Allocated | Alloc Ratio |
    |---------------------------- |------ |-------------:|-----------:|----------:|------:|----------:|------------:|
    | PixelOperations_Base        | 7     |     60.62 ns |   1.006 ns |  0.156 ns |  1.00 |         - |          NA |
    | PixelOperations_Specialized | 7     |     17.43 ns |   1.356 ns |  0.210 ns |  0.29 |         - |          NA |
    |                             |       |              |            |           |       |           |             |
    | PixelOperations_Base        | 16    |    134.91 ns |   3.221 ns |  0.498 ns |  1.00 |         - |          NA |
    | PixelOperations_Specialized | 16    |     19.58 ns |   2.674 ns |  0.695 ns |  0.15 |         - |          NA |
    |                             |       |              |            |           |       |           |             |
    | PixelOperations_Base        | 64    |    536.64 ns |   8.801 ns |  2.286 ns |  1.00 |         - |          NA |
    | PixelOperations_Specialized | 64    |     30.06 ns |   4.482 ns |  1.164 ns |  0.06 |         - |          NA |
    |                             |       |              |            |           |       |           |             |
    | PixelOperations_Base        | 67    |    563.08 ns |  11.015 ns |  2.860 ns |  1.00 |         - |          NA |
    | PixelOperations_Specialized | 67    |     35.89 ns |   7.738 ns |  2.010 ns |  0.06 |         - |          NA |
    |                             |       |              |            |           |       |           |             |
    | PixelOperations_Base        | 256   |  2,133.91 ns |  45.998 ns | 11.946 ns |  1.00 |         - |          NA |
    | PixelOperations_Specialized | 256   |     75.35 ns |   7.655 ns |  1.988 ns |  0.04 |         - |          NA |
    |                             |       |              |            |           |       |           |             |
    | PixelOperations_Base        | 2048  | 17,054.09 ns | 261.851 ns | 68.002 ns |  1.00 |         - |          NA |
    | PixelOperations_Specialized | 2048  |    547.52 ns |  18.046 ns |  2.793 ns |  0.03 |         - |          NA |
    */
}
