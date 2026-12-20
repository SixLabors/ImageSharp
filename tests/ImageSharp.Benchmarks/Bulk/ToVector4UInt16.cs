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
        Configuration configuration = Configuration.Default;
        Random random = new(42);

        for (int i = 0; i < this.source.Length; i++)
        {
            Vector4 color = new(random.NextSingle(), random.NextSingle(), random.NextSingle(), random.NextSingle());
            this.source[i] = PixelOperations<TPixel>.Instance.FromVector4(configuration, color, PixelVectorRepresentation.UnassociatedNormalized);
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
        Configuration configuration = Configuration.Default;
        for (int i = 0; i < this.source.Length; i++)
        {
            this.destination[i] = PixelOperations<TPixel>.Instance.ToVector4(
                configuration,
                this.source[i],
                PixelVectorRepresentation.UnassociatedNormalized);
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
        PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, this.source, this.destination, PixelVectorRepresentation.UnassociatedNormalized);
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
        Configuration configuration = Configuration.Default;
        for (int i = 0; i < this.source.Length; i++)
        {
            this.destination[i] = PixelOperations<TPixel>.Instance.ToVector4(
                configuration,
                this.source[i],
                PixelVectorRepresentation.AssociatedNormalized);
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
        PixelOperations<TPixel>.Instance.ToVector4(Configuration.Default, this.source, this.destination, PixelVectorRepresentation.AssociatedNormalized);
        return this.destination[^1];
    }
}

/* Results 17.12.2026
BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 11.0.101
  [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
  Job-RCQXAA : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4

Arguments=/p:DebugType=portable  IterationCount=3  LaunchCount=1
WarmupCount=3

| Source | Method             | Categories   | Count |         Mean |        Error |     StdDev | Ratio | RatioSD | Allocated | Alloc Ratio |
|------- |------------------- |------------- |------ |-------------:|-------------:|-----------:|------:|--------:|----------:|------------:|
| L16    | AssociatedScalar   | Associated   | 64    |    101.29 ns |    77.096 ns |   4.226 ns |  1.00 |    0.05 |         - |          NA |
| L16    | AssociatedBulk     | Associated   | 64    |     17.57 ns |     4.633 ns |   0.254 ns |  0.17 |    0.01 |         - |          NA |
| L16    | AssociatedScalar   | Associated   | 1024  |  1,579.88 ns | 1,369.153 ns |  75.048 ns |  1.00 |    0.06 |         - |          NA |
| L16    | AssociatedBulk     | Associated   | 1024  |    102.97 ns |    55.091 ns |   3.020 ns |  0.07 |    0.00 |         - |          NA |
| L16    | UnassociatedScalar | Unassociated | 64    |     75.28 ns |   129.931 ns |   7.122 ns |  1.01 |    0.12 |         - |          NA |
| L16    | UnassociatedBulk   | Unassociated | 64    |     17.72 ns |     8.115 ns |   0.445 ns |  0.24 |    0.02 |         - |          NA |
| L16    | UnassociatedScalar | Unassociated | 1024  |  1,074.13 ns |   236.154 ns |  12.944 ns |  1.00 |    0.01 |         - |          NA |
| L16    | UnassociatedBulk   | Unassociated | 1024  |     84.10 ns |    52.482 ns |   2.877 ns |  0.08 |    0.00 |         - |          NA |
| La32   | AssociatedScalar   | Associated   | 64    |    110.85 ns |     69.21 ns |   3.793 ns |  1.00 |    0.04 |         - |          NA |
| La32   | AssociatedBulk     | Associated   | 64    |     14.90 ns |     20.39 ns |   1.118 ns |  0.13 |    0.01 |         - |          NA |
| La32   | AssociatedScalar   | Associated   | 1024  |  1,791.61 ns |    800.43 ns |  43.874 ns |  1.00 |    0.03 |         - |          NA |
| La32   | AssociatedBulk     | Associated   | 1024  |    189.21 ns |     32.95 ns |   1.806 ns |  0.11 |    0.00 |         - |          NA |
| La32   | UnassociatedScalar | Unassociated | 64    |     84.72 ns |     44.13 ns |   2.419 ns |  1.00 |    0.03 |         - |          NA |
| La32   | UnassociatedBulk   | Unassociated | 64    |     14.25 ns |     17.08 ns |   0.936 ns |  0.17 |    0.01 |         - |          NA |
| La32   | UnassociatedScalar | Unassociated | 1024  |  1,446.65 ns |  2,957.37 ns | 162.103 ns |  1.01 |    0.13 |         - |          NA |
| La32   | UnassociatedBulk   | Unassociated | 1024  |     97.22 ns |     41.44 ns |   2.271 ns |  0.07 |    0.01 |         - |          NA |
| Rg32   | AssociatedScalar   | Associated   | 64    |     89.49 ns |    12.139 ns |   0.665 ns |  1.00 |    0.01 |         - |          NA |
| Rg32   | AssociatedBulk     | Associated   | 64    |     13.16 ns |     3.390 ns |   0.186 ns |  0.15 |    0.00 |         - |          NA |
| Rg32   | AssociatedScalar   | Associated   | 1024  |  1,400.03 ns |   374.996 ns |  20.555 ns |  1.00 |    0.02 |         - |          NA |
| Rg32   | AssociatedBulk     | Associated   | 1024  |    109.81 ns |     5.672 ns |   0.311 ns |  0.08 |    0.00 |         - |          NA |
| Rg32   | UnassociatedScalar | Unassociated | 64    |     58.96 ns |     9.992 ns |   0.548 ns |  1.00 |    0.01 |         - |          NA |
| Rg32   | UnassociatedBulk   | Unassociated | 64    |     12.78 ns |     3.047 ns |   0.167 ns |  0.22 |    0.00 |         - |          NA |
| Rg32   | UnassociatedScalar | Unassociated | 1024  |    948.07 ns |   726.868 ns |  39.842 ns |  1.00 |    0.05 |         - |          NA |
| Rg32   | UnassociatedBulk   | Unassociated | 1024  |    110.22 ns |    14.708 ns |   0.806 ns |  0.12 |    0.00 |         - |          NA |
| Rgb48  | AssociatedScalar   | Associated   | 64    |    647.31 ns |    27.171 ns |   1.489 ns |  1.00 |         |         - |          NA |
| Rgb48  | AssociatedBulk     | Associated   | 64    |     17.93 ns |    10.948 ns |   0.600 ns |  0.03 |         |         - |          NA |
| Rgb48  | AssociatedScalar   | Associated   | 1024  | 10,327.92 ns |   129.283 ns |   7.086 ns |  1.00 |         |         - |          NA |
| Rgb48  | AssociatedBulk     | Associated   | 1024  |    232.91 ns |   185.288 ns |  10.156 ns |  0.02 |         |         - |          NA |
| Rgb48  | UnassociatedScalar | Unassociated | 64    |    536.52 ns |    92.398 ns |   5.065 ns |  1.00 |         |         - |          NA |
| Rgb48  | UnassociatedBulk   | Unassociated | 64    |     21.70 ns |     9.942 ns |   0.545 ns |  0.04 |         |         - |          NA |
| Rgb48  | UnassociatedScalar | Unassociated | 1024  |  8,500.23 ns |   388.474 ns |  21.294 ns |  1.00 |         |         - |          NA |
| Rgb48  | UnassociatedBulk   | Unassociated | 1024  |    227.46 ns |    22.160 ns |   1.215 ns |  0.03 |         |         - |          NA |
| Rgba64 | AssociatedScalar   | Associated   | 64    |     88.00 ns |    12.213 ns |   0.669 ns |  1.00 |    0.01 |         - |          NA |
| Rgba64 | AssociatedBulk     | Associated   | 64    |    118.66 ns |     4.199 ns |   0.230 ns |  1.35 |    0.01 |         - |          NA |
| Rgba64 | AssociatedScalar   | Associated   | 1024  |  1,377.48 ns |   302.957 ns |  16.606 ns |  1.00 |    0.01 |         - |          NA |
| Rgba64 | AssociatedBulk     | Associated   | 1024  |  1,177.14 ns |   127.872 ns |   7.009 ns |  0.85 |    0.01 |         - |          NA |
| Rgba64 | UnassociatedScalar | Unassociated | 64    |     60.35 ns |    42.393 ns |   2.324 ns |  1.00 |    0.05 |         - |          NA |
| Rgba64 | UnassociatedBulk   | Unassociated | 64    |     68.40 ns |     3.778 ns |   0.207 ns |  1.13 |    0.04 |         - |          NA |
| Rgba64 | UnassociatedScalar | Unassociated | 1024  |  1,092.37 ns |   599.990 ns |  32.887 ns |  1.00 |    0.04 |         - |          NA |
| Rgba64 | UnassociatedBulk   | Unassociated | 1024  |    318.41 ns |   100.411 ns |   5.504 ns |  0.29 |    0.01 |         - |          NA |
*/
