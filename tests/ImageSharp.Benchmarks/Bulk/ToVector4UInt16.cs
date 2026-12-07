// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Benchmarks.Bulk;

/// <summary>
/// Compares scalar and bulk sixteen-bit extraction in both alpha representations.
/// </summary>
/// <typeparam name="TPixel">The unsigned sixteen-bit source pixel format.</typeparam>
[Config(typeof(Config.Short))]
[GenericTypeArguments(typeof(L16))]
[GenericTypeArguments(typeof(La32))]
[GenericTypeArguments(typeof(Rg32))]
[GenericTypeArguments(typeof(Rgb48))]
[GenericTypeArguments(typeof(Rgba64))]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class ToVector4UInt16<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private TPixel[] source = [];
    private Vector4[] destination = [];

    /// <summary>
    /// Gets or sets the number of converted pixels.
    /// </summary>
    [Params(64, 1024)]
    public int Count { get; set; }

    /// <summary>
    /// Creates reproducible full-precision pixels outside the timed methods.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        this.source = new TPixel[this.Count];
        this.destination = new Vector4[this.Count];
        Random random = new(42);

        for (int i = 0; i < this.source.Length; i++)
        {
            Vector4 color = new(random.NextSingle(), random.NextSingle(), random.NextSingle(), random.NextSingle());
            this.source[i] = TPixel.FromUnassociatedScaledVector4(color);
        }
    }

    /// <summary>
    /// Extracts straight scaled components one pixel at a time.
    /// </summary>
    /// <returns>The last vector.</returns>
    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Unassociated")]
    public Vector4 UnassociatedScalar()
    {
        for (int i = 0; i < this.source.Length; i++)
        {
            this.destination[i] = this.source[i].ToUnassociatedScaledVector4();
        }

        return this.destination[^1];
    }

    /// <summary>
    /// Extracts the same straight components with the shared bulk API.
    /// </summary>
    /// <returns>The last vector.</returns>
    [Benchmark]
    [BenchmarkCategory("Unassociated")]
    public Vector4 UnassociatedBulk()
    {
        PixelOperations<TPixel>.Instance.ToUnassociatedScaledVector4(Configuration.Default, this.source, this.destination);
        return this.destination[^1];
    }

    /// <summary>
    /// Extracts associated scaled components one pixel at a time.
    /// </summary>
    /// <returns>The last vector.</returns>
    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Associated")]
    public Vector4 AssociatedScalar()
    {
        for (int i = 0; i < this.source.Length; i++)
        {
            this.destination[i] = this.source[i].ToAssociatedScaledVector4();
        }

        return this.destination[^1];
    }

    /// <summary>
    /// Extracts the same associated components with the shared bulk API.
    /// </summary>
    /// <returns>The last vector.</returns>
    [Benchmark]
    [BenchmarkCategory("Associated")]
    public Vector4 AssociatedBulk()
    {
        PixelOperations<TPixel>.Instance.ToAssociatedScaledVector4(Configuration.Default, this.source, this.destination);
        return this.destination[^1];
    }
}

/* Results 08.12.2026
BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10075)
AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 11.0.100
  [Host]     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
  Job-RCQXAA : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4

Arguments=/p:DebugType=portable  IterationCount=3  LaunchCount=1
WarmupCount=3

| Source | Method             | Categories   | Count | Mean        | Error       | StdDev     | Ratio | RatioSD | Allocated | Alloc Ratio |
|------- |------------------- |------------- |------ |------------:|------------:|-----------:|------:|--------:|----------:|------------:|
| L16    | AssociatedScalar   | Associated   | 64    |    49.06 ns |    2.211 ns |   0.121 ns |  1.00 |         |         - |          NA |
| L16    | AssociatedBulk     | Associated   | 64    |    12.39 ns |    1.127 ns |   0.062 ns |  0.25 |         |         - |          NA |
|        |                    |              |       |             |             |            |       |         |           |             |
| L16    | AssociatedScalar   | Associated   | 1024  |   816.07 ns |   23.128 ns |   1.268 ns |  1.00 |         |         - |          NA |
| L16    | AssociatedBulk     | Associated   | 1024  |    89.15 ns |    6.003 ns |   0.329 ns |  0.11 |         |         - |          NA |
|        |                    |              |       |             |             |            |       |         |           |             |
| L16    | UnassociatedScalar | Unassociated | 64    |    49.11 ns |    4.037 ns |   0.221 ns |  1.00 |         |         - |          NA |
| L16    | UnassociatedBulk   | Unassociated | 64    |    10.18 ns |    0.615 ns |   0.034 ns |  0.21 |         |         - |          NA |
|        |                    |              |       |             |             |            |       |         |           |             |
| L16    | UnassociatedScalar | Unassociated | 1024  |   816.87 ns |   56.210 ns |   3.081 ns |  1.00 |         |         - |          NA |
| L16    | UnassociatedBulk   | Unassociated | 1024  |    90.60 ns |   16.198 ns |   0.888 ns |  0.11 |         |         - |          NA |
|        |                    |              |       |             |             |            |       |         |           |             |
| La32   | AssociatedScalar   | Associated   | 64    |    71.68 ns |    3.838 ns |   0.210 ns |  1.00 |    0.00 |         - |          NA |
| La32   | AssociatedBulk     | Associated   | 64    |    11.89 ns |    0.756 ns |   0.041 ns |  0.17 |    0.00 |         - |          NA |
|        |                    |              |       |             |             |            |       |         |           |             |
| La32   | AssociatedScalar   | Associated   | 1024  | 1,176.46 ns |  312.027 ns |  17.103 ns |  1.00 |    0.02 |         - |          NA |
| La32   | AssociatedBulk     | Associated   | 1024  |   157.18 ns |   23.411 ns |   1.283 ns |  0.13 |    0.00 |         - |          NA |
|        |                    |              |       |             |             |            |       |         |           |             |
| La32   | UnassociatedScalar | Unassociated | 64    |    62.11 ns |    9.363 ns |   0.513 ns |  1.00 |    0.01 |         - |          NA |
| La32   | UnassociatedBulk   | Unassociated | 64    |    10.95 ns |    0.758 ns |   0.042 ns |  0.18 |    0.00 |         - |          NA |
|        |                    |              |       |             |             |            |       |         |           |             |
| La32   | UnassociatedScalar | Unassociated | 1024  | 1,016.02 ns |   11.977 ns |   0.656 ns |  1.00 |    0.00 |         - |          NA |
| La32   | UnassociatedBulk   | Unassociated | 1024  |    98.40 ns |   12.657 ns |   0.694 ns |  0.10 |    0.00 |         - |          NA |
|        |                    |              |       |             |             |            |       |         |           |             |
| Rg32   | AssociatedScalar   | Associated   | 64    |   44.221 ns |   8.9953 ns |  0.4931 ns |  1.00 |    0.01 |         - |          NA |
| Rg32   | AssociatedBulk     | Associated   | 64    |    8.412 ns |   2.0696 ns |  0.1134 ns |  0.19 |    0.00 |         - |          NA |
|        |                    |              |       |             |             |            |       |         |           |             |
| Rg32   | AssociatedScalar   | Associated   | 1024  |  670.980 ns | 163.6277 ns |  8.9690 ns |  1.00 |    0.02 |         - |          NA |
| Rg32   | AssociatedBulk     | Associated   | 1024  |  101.898 ns |  17.0403 ns |  0.9340 ns |  0.15 |    0.00 |         - |          NA |
|        |                    |              |       |             |             |            |       |         |           |             |
| Rg32   | UnassociatedScalar | Unassociated | 64    |   44.496 ns |  10.0586 ns |  0.5513 ns |  1.00 |    0.02 |         - |          NA |
| Rg32   | UnassociatedBulk   | Unassociated | 64    |   15.817 ns |   0.2804 ns |  0.0154 ns |  0.36 |    0.00 |         - |          NA |
|        |                    |              |       |             |             |            |       |         |           |             |
| Rg32   | UnassociatedScalar | Unassociated | 1024  |  658.341 ns | 372.3435 ns | 20.4094 ns |  1.00 |    0.04 |         - |          NA |
| Rg32   | UnassociatedBulk   | Unassociated | 1024  |   98.390 ns |  15.9369 ns |  0.8736 ns |  0.15 |    0.00 |         - |          NA |
|        |                    |              |       |             |             |            |       |         |           |             |
| Rgb48  | AssociatedScalar   | Associated   | 64    |    93.21 ns |    2.339 ns |   0.128 ns |  1.00 |         |         - |          NA |
| Rgb48  | AssociatedBulk     | Associated   | 64    |    18.75 ns |   28.325 ns |   1.553 ns |  0.20 |         |         - |          NA |
|        |                    |              |       |             |             |            |       |         |           |             |
| Rgb48  | AssociatedScalar   | Associated   | 1024  | 1,513.90 ns |   48.417 ns |   2.654 ns |  1.00 |         |         - |          NA |
| Rgb48  | AssociatedBulk     | Associated   | 1024  |   224.73 ns |   33.891 ns |   1.858 ns |  0.15 |         |         - |          NA |
|        |                    |              |       |             |             |            |       |         |           |             |
| Rgb48  | UnassociatedScalar | Unassociated | 64    |    93.28 ns |    6.040 ns |   0.331 ns |  1.00 |         |         - |          NA |
| Rgb48  | UnassociatedBulk   | Unassociated | 64    |    18.18 ns |    3.243 ns |   0.178 ns |  0.19 |         |         - |          NA |
|        |                    |              |       |             |             |            |       |         |           |             |
| Rgb48  | UnassociatedScalar | Unassociated | 1024  | 1,512.49 ns |   62.178 ns |   3.408 ns |  1.00 |         |         - |          NA |
| Rgb48  | UnassociatedBulk   | Unassociated | 1024  |   221.71 ns |   36.413 ns |   1.996 ns |  0.15 |         |         - |          NA |
|        |                    |              |       |             |             |            |       |         |           |             |
| Rgba64 | AssociatedScalar   | Associated   | 64    |    61.98 ns |   11.871 ns |   0.651 ns |  1.00 |    0.01 |         - |          NA |
| Rgba64 | AssociatedBulk     | Associated   | 64    |    12.98 ns |    1.150 ns |   0.063 ns |  0.21 |    0.00 |         - |          NA |
|        |                    |              |       |             |             |            |       |         |           |             |
| Rgba64 | AssociatedScalar   | Associated   | 1024  | 1,009.62 ns |  669.513 ns |  36.698 ns |  1.00 |    0.04 |         - |          NA |
| Rgba64 | AssociatedBulk     | Associated   | 1024  |   132.15 ns |   19.612 ns |   1.075 ns |  0.13 |    0.00 |         - |          NA |
|        |                    |              |       |             |             |            |       |         |           |             |
| Rgba64 | UnassociatedScalar | Unassociated | 64    |    56.95 ns |   14.373 ns |   0.788 ns |  1.00 |    0.02 |         - |          NA |
| Rgba64 | UnassociatedBulk   | Unassociated | 64    |    12.01 ns |    1.534 ns |   0.084 ns |  0.21 |    0.00 |         - |          NA |
|        |                    |              |       |             |             |            |       |         |           |             |
| Rgba64 | UnassociatedScalar | Unassociated | 1024  |   914.07 ns |   74.294 ns |   4.072 ns |  1.00 |    0.01 |         - |          NA |
| Rgba64 | UnassociatedBulk   | Unassociated | 1024  |    97.01 ns |   18.553 ns |   1.017 ns |  0.11 |    0.00 |         - |          NA |
*/
