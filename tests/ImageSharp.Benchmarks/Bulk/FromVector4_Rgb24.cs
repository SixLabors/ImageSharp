// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using BenchmarkDotNet.Attributes;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Benchmarks.Bulk;

[Config(typeof(Config.Short))]
public class FromVector4_Rgb24 : FromVector4<Rgb24>
{
    /* Results 07.12.2026
    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10075)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.100
      [Host]     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
      Job-RCQXAA : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4

    Arguments=/p:DebugType=portable  IterationCount=3  LaunchCount=1
    WarmupCount=3

    | Method                      | Count | Mean        | Error      | StdDev    | Ratio | RatioSD | Gen0   | Allocated | Alloc Ratio |
    |---------------------------- |------ |------------:|-----------:|----------:|------:|--------:|-------:|----------:|------------:|
    | PixelOperations_Base        | 7     |    16.23 ns |   0.030 ns |  0.002 ns |  1.00 |    0.00 | 0.0014 |      24 B |        1.00 |
    | PixelOperations_Specialized | 7     |    18.06 ns |   6.563 ns |  0.360 ns |  1.11 |    0.02 |      - |         - |        0.00 |
    |                             |       |             |            |           |       |         |        |           |             |
    | PixelOperations_Base        | 16    |    22.87 ns |   4.893 ns |  0.268 ns |  1.00 |    0.01 | 0.0014 |      24 B |        1.00 |
    | PixelOperations_Specialized | 16    |    22.26 ns |  45.503 ns |  2.494 ns |  0.97 |    0.09 |      - |         - |        0.00 |
    |                             |       |             |            |           |       |         |        |           |             |
    | PixelOperations_Base        | 64    |    53.02 ns | 100.631 ns |  5.516 ns |  1.01 |    0.12 | 0.0014 |      24 B |        1.00 |
    | PixelOperations_Specialized | 64    |    26.51 ns |  14.697 ns |  0.806 ns |  0.50 |    0.04 |      - |         - |        0.00 |
    |                             |       |             |            |           |       |         |        |           |             |
    | PixelOperations_Base        | 67    |    61.41 ns | 133.295 ns |  7.306 ns |  1.01 |    0.15 | 0.0014 |      24 B |        1.00 |
    | PixelOperations_Specialized | 67    |    42.71 ns | 114.955 ns |  6.301 ns |  0.70 |    0.12 |      - |         - |        0.00 |
    |                             |       |             |            |           |       |         |        |           |             |
    | PixelOperations_Base        | 256   |   214.65 ns | 101.349 ns |  5.555 ns |  1.00 |    0.03 | 0.0014 |      24 B |        1.00 |
    | PixelOperations_Specialized | 256   |    65.69 ns |  35.620 ns |  1.952 ns |  0.31 |    0.01 |      - |         - |        0.00 |
    |                             |       |             |            |           |       |         |        |           |             |
    | PixelOperations_Base        | 2048  | 1,276.80 ns | 735.628 ns | 40.322 ns |  1.00 |    0.04 |      - |      24 B |        1.00 |
    | PixelOperations_Specialized | 2048  |   381.62 ns | 171.269 ns |  9.388 ns |  0.30 |    0.01 |      - |         - |        0.00 |
    */
}

/*
 BenchmarkDotNet v0.13.10, Windows 11 (10.0.22631.3085/23H2/2023Update/SunValley3)
11th Gen Intel Core i7-11370H 3.30GHz, 1 CPU, 8 logical and 4 physical cores
.NET SDK 8.0.200-preview.23624.5
  [Host]     : .NET 8.0.1 (8.0.123.58001), X64 RyuJIT AVX2
  Job-NEHCEM : .NET 8.0.1 (8.0.123.58001), X64 RyuJIT AVX2

Runtime=.NET 8.0  Arguments=/p:DebugType=portable  IterationCount=3
LaunchCount=1  WarmupCount=3

| Method                      | Count | Mean        | Error     | StdDev   | Ratio | Gen0   | Allocated | Alloc Ratio |
|---------------------------- |------ |------------:|----------:|---------:|------:|-------:|----------:|------------:|
| PixelOperations_Base        | 64    |    95.87 ns |  13.60 ns | 0.745 ns |  1.00 |      - |         - |          NA |
| PixelOperations_Specialized | 64    |    97.34 ns |  30.34 ns | 1.663 ns |  1.02 |      - |         - |          NA |
|                             |       |             |           |          |       |        |           |             |
| PixelOperations_Base        | 256   |   337.80 ns |  88.10 ns | 4.829 ns |  1.00 |      - |         - |          NA |
| PixelOperations_Specialized | 256   |   195.07 ns |  30.54 ns | 1.674 ns |  0.58 | 0.0153 |      96 B |          NA |
|                             |       |             |           |          |       |        |           |             |
| PixelOperations_Base        | 2048  | 2,561.79 ns | 162.45 ns | 8.905 ns |  1.00 |      - |         - |          NA |
| PixelOperations_Specialized | 2048  |   741.85 ns |  18.05 ns | 0.989 ns |  0.29 | 0.0153 |      96 B |          NA |
 */
