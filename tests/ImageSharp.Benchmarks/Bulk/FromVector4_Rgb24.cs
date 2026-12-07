// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using BenchmarkDotNet.Attributes;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Benchmarks.Bulk;

[Config(typeof(Config.Short))]
public class FromVector4_Rgb24 : FromVector4<Rgb24>
{
    /* Results 08.12.2026
BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10075)
AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 11.0.100
  [Host]     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
  Job-RCQXAA : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4

Arguments=/p:DebugType=portable  IterationCount=3  LaunchCount=1
WarmupCount=3

| Method                      | Count | Mean        | Error      | StdDev   | Ratio | RatioSD | Gen0   | Allocated | Alloc Ratio |
|---------------------------- |------ |------------:|-----------:|---------:|------:|--------:|-------:|----------:|------------:|
| PixelOperations_Base        | 7     |    14.67 ns |   4.618 ns | 0.253 ns |  1.00 |    0.02 | 0.0014 |      24 B |        1.00 |
| PixelOperations_Specialized | 7     |    14.08 ns |   2.349 ns | 0.129 ns |  0.96 |    0.02 |      - |         - |        0.00 |
|                             |       |             |            |          |       |         |        |           |             |
| PixelOperations_Base        | 16    |    19.67 ns |   2.486 ns | 0.136 ns |  1.00 |    0.01 | 0.0014 |      24 B |        1.00 |
| PixelOperations_Specialized | 16    |    19.03 ns |   3.930 ns | 0.215 ns |  0.97 |    0.01 |      - |         - |        0.00 |
|                             |       |             |            |          |       |         |        |           |             |
| PixelOperations_Base        | 64    |    46.36 ns |  11.402 ns | 0.625 ns |  1.00 |    0.02 | 0.0014 |      24 B |        1.00 |
| PixelOperations_Specialized | 64    |    24.54 ns |   3.325 ns | 0.182 ns |  0.53 |    0.01 |      - |         - |        0.00 |
|                             |       |             |            |          |       |         |        |           |             |
| PixelOperations_Base        | 67    |    47.34 ns |   1.646 ns | 0.090 ns |  1.00 |    0.00 | 0.0014 |      24 B |        1.00 |
| PixelOperations_Specialized | 67    |    26.85 ns |   1.147 ns | 0.063 ns |  0.57 |    0.00 |      - |         - |        0.00 |
|                             |       |             |            |          |       |         |        |           |             |
| PixelOperations_Base        | 256   |   159.89 ns |  36.586 ns | 2.005 ns |  1.00 |    0.02 | 0.0014 |      24 B |        1.00 |
| PixelOperations_Specialized | 256   |    56.52 ns |   1.783 ns | 0.098 ns |  0.35 |    0.00 |      - |         - |        0.00 |
|                             |       |             |            |          |       |         |        |           |             |
| PixelOperations_Base        | 2048  | 1,138.24 ns | 135.971 ns | 7.453 ns |  1.00 |    0.01 |      - |      24 B |        1.00 |
| PixelOperations_Specialized | 2048  |   348.59 ns |  34.182 ns | 1.874 ns |  0.31 |    0.00 |      - |         - |        0.00 |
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
