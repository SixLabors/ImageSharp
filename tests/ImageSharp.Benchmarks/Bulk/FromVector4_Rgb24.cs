// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using BenchmarkDotNet.Attributes;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Benchmarks.Bulk;

[Config(typeof(Config.Short))]
public class FromVector4_Rgb24 : FromVector4<Rgb24>
{
    /* Results 17.12.2026
    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.101
      [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
      Job-QJIJER : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4

    Arguments=/p:DebugType=portable  IterationCount=5  IterationTime=150ms
    LaunchCount=1  WarmupCount=3

    | Method                      | Count | Mean        | Error      | StdDev     | Ratio | RatioSD | Allocated | Alloc Ratio |
    |---------------------------- |------ |------------:|-----------:|-----------:|------:|--------:|----------:|------------:|
    | PixelOperations_Base        | 7     |    14.34 ns |   1.893 ns |   0.492 ns |  1.00 |    0.04 |         - |          NA |
    | PixelOperations_Specialized | 7     |    24.02 ns |   3.993 ns |   1.037 ns |  1.68 |    0.08 |         - |          NA |
    |                             |       |             |            |            |       |         |           |             |
    | PixelOperations_Base        | 16    |    25.89 ns |   6.091 ns |   1.582 ns |  1.00 |    0.08 |         - |          NA |
    | PixelOperations_Specialized | 16    |    32.98 ns |  14.722 ns |   3.823 ns |  1.28 |    0.15 |         - |          NA |
    |                             |       |             |            |            |       |         |           |             |
    | PixelOperations_Base        | 64    |    94.15 ns |  25.450 ns |   6.609 ns |  1.00 |    0.09 |         - |          NA |
    | PixelOperations_Specialized | 64    |    20.75 ns |   3.492 ns |   0.540 ns |  0.22 |    0.02 |         - |          NA |
    |                             |       |             |            |            |       |         |           |             |
    | PixelOperations_Base        | 67    |   104.24 ns |  48.786 ns |  12.670 ns |  1.01 |    0.16 |         - |          NA |
    | PixelOperations_Specialized | 67    |    28.44 ns |   2.426 ns |   0.375 ns |  0.28 |    0.03 |         - |          NA |
    |                             |       |             |            |            |       |         |           |             |
    | PixelOperations_Base        | 256   |   395.44 ns | 165.773 ns |  43.051 ns |  1.01 |    0.14 |         - |          NA |
    | PixelOperations_Specialized | 256   |    57.39 ns |  13.741 ns |   3.568 ns |  0.15 |    0.02 |         - |          NA |
    |                             |       |             |            |            |       |         |           |             |
    | PixelOperations_Base        | 2048  | 2,892.48 ns | 793.543 ns | 206.081 ns |  1.00 |    0.09 |         - |          NA |
    | PixelOperations_Specialized | 2048  |   522.24 ns |  78.014 ns |  12.073 ns |  0.18 |    0.01 |         - |          NA |
    */
}
