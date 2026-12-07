// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using BenchmarkDotNet.Attributes;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Benchmarks.Bulk;

/// <summary>
/// Compares single-pixel extraction with the shared bulk conversion into RgbaVector for every named source format.
/// </summary>
/// <typeparam name="TPixel">The source pixel format.</typeparam>
[Config(typeof(Config.Short))]
[GenericTypeArguments(typeof(Abgr32))]
[GenericTypeArguments(typeof(Abgr32P))]
[GenericTypeArguments(typeof(Argb32))]
[GenericTypeArguments(typeof(Argb32P))]
[GenericTypeArguments(typeof(Bgr24))]
[GenericTypeArguments(typeof(Bgra32))]
[GenericTypeArguments(typeof(Bgra32P))]
[GenericTypeArguments(typeof(Bgra5551))]
[GenericTypeArguments(typeof(L16))]
[GenericTypeArguments(typeof(L8))]
[GenericTypeArguments(typeof(La16))]
[GenericTypeArguments(typeof(La32))]
[GenericTypeArguments(typeof(Rgb24))]
[GenericTypeArguments(typeof(Rgb48))]
[GenericTypeArguments(typeof(Rgba32))]
[GenericTypeArguments(typeof(Rgba32P))]
[GenericTypeArguments(typeof(Rgba64))]
[GenericTypeArguments(typeof(Rgba64P))]
public class ToRgbaVector<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private TPixel[] source = [];
    private RgbaVector[] destination = [];

    /// <summary>
    /// Gets or sets the number of converted pixels.
    /// </summary>
    [Params(1024)]
    public int Count { get; set; }

    /// <summary>
    /// Creates reproducible straight colors and lets each source pixel format apply its own packing and alpha representation.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        this.source = new TPixel[this.Count];
        this.destination = new RgbaVector[this.Count];
        Random random = new(42);

        for (int i = 0; i < this.source.Length; i++)
        {
            Vector4 color = new(random.NextSingle(), random.NextSingle(), random.NextSingle(), random.NextSingle());
            this.source[i] = TPixel.FromUnassociatedScaledVector4(color);
        }
    }

    /// <summary>
    /// Extracts each source pixel through the single-pixel contract.
    /// </summary>
    /// <returns>The last converted pixel.</returns>
    [Benchmark(Baseline = true)]
    public RgbaVector Scalar()
    {
        // Match the named single-pixel methods: associated channels normalize before unassociation.
        if (TPixel.GetPixelTypeInfo().AlphaRepresentation == PixelAlphaRepresentation.Associated)
        {
            for (int i = 0; i < this.source.Length; i++)
            {
                this.destination[i] = RgbaVector.FromAssociatedScaledVector4(this.source[i].ToAssociatedScaledVector4());
            }
        }
        else
        {
            for (int i = 0; i < this.source.Length; i++)
            {
                this.destination[i] = RgbaVector.FromUnassociatedScaledVector4(this.source[i].ToUnassociatedScaledVector4());
            }
        }

        return this.destination[^1];
    }

    /// <summary>
    /// Converts the same pixels directly into their final floating storage through the source bulk API.
    /// </summary>
    /// <returns>The last converted pixel.</returns>
    [Benchmark]
    public RgbaVector Bulk()
    {
        PixelOperations<RgbaVector>.Instance.From(Configuration.Default, this.source, this.destination);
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

| Source   | Method | Count | Mean        | Error       | StdDev    | Ratio | RatioSD | Allocated | Alloc Ratio |
|--------- |------- |------ |------------:|------------:|----------:|------:|--------:|----------:|------------:|
| Abgr32P  | Scalar | 1024  |  2,310.9 ns |   101.65 ns |   5.57 ns |  1.00 |         |         - |          NA |
| Abgr32P  | Bulk   | 1024  |    213.0 ns |    14.69 ns |   0.81 ns |  0.09 |         |         - |          NA |
|          |        |       |             |             |           |       |         |           |             |
| Abgr32   | Scalar | 1024  |  1,356.6 ns |   360.32 ns |  19.75 ns |  1.00 |    0.02 |         - |          NA |
| Abgr32   | Bulk   | 1024  |    125.7 ns |    28.06 ns |   1.54 ns |  0.09 |    0.00 |         - |          NA |
|          |        |       |             |             |           |       |         |           |             |
| Argb32P  | Scalar | 1024  |  2,300.6 ns |    37.10 ns |   2.03 ns |  1.00 |         |         - |          NA |
| Argb32P  | Bulk   | 1024  |    215.4 ns |     3.00 ns |   0.16 ns |  0.09 |         |         - |          NA |
|          |        |       |             |             |           |       |         |           |             |
| Argb32   | Scalar | 1024  |  1,348.8 ns |    52.18 ns |   2.86 ns |  1.00 |         |         - |          NA |
| Argb32   | Bulk   | 1024  |    135.1 ns |    22.63 ns |   1.24 ns |  0.10 |         |         - |          NA |
|          |        |       |             |             |           |       |         |           |             |
| Bgr24    | Scalar | 1024  |  1,253.3 ns |   314.68 ns |  17.25 ns |  1.00 |    0.02 |         - |          NA |
| Bgr24    | Bulk   | 1024  |    128.4 ns |    16.64 ns |   0.91 ns |  0.10 |    0.00 |         - |          NA |
|          |        |       |             |             |           |       |         |           |             |
| Bgra32P  | Scalar | 1024  |  2,329.5 ns |   181.21 ns |   9.93 ns |  1.00 |         |         - |          NA |
| Bgra32P  | Bulk   | 1024  |    205.2 ns |     6.36 ns |   0.35 ns |  0.09 |         |         - |          NA |
|          |        |       |             |             |           |       |         |           |             |
| Bgra32   | Scalar | 1024  |  1,344.7 ns |    63.13 ns |   3.46 ns |  1.00 |         |         - |          NA |
| Bgra32   | Bulk   | 1024  |    137.3 ns |    35.39 ns |   1.94 ns |  0.10 |         |         - |          NA |
|          |        |       |             |             |           |       |         |           |             |
| Bgra5551 | Scalar | 1024  |    1.732 μs |   0.5526 μs | 0.0303 μs |  1.00 |    0.02 |         - |          NA |
| Bgra5551 | Bulk   | 1024  |    1.510 μs |   0.0563 μs | 0.0031 μs |  0.87 |    0.01 |         - |          NA |
|          |        |       |             |             |           |       |         |           |             |
| L16      | Scalar | 1024  |    943.2 ns |   155.08 ns |   8.50 ns |  1.00 |         |         - |          NA |
| L16      | Bulk   | 1024  |    101.8 ns |     8.10 ns |   0.44 ns |  0.11 |         |         - |          NA |
|          |        |       |             |             |           |       |         |           |             |
| L8       | Scalar | 1024  |    951.0 ns |   121.71 ns |   6.67 ns |  1.00 |         |         - |          NA |
| L8       | Bulk   | 1024  |    576.8 ns |    53.71 ns |   2.94 ns |  0.61 |         |         - |          NA |
|          |        |       |             |             |           |       |         |           |             |
| La16     | Scalar | 1024  |    1.298 μs |   0.3234 μs | 0.0177 μs |  1.00 |    0.02 |         - |          NA |
| La16     | Bulk   | 1024  |    1.006 μs |   0.0249 μs | 0.0014 μs |  0.78 |    0.01 |         - |          NA |
|          |        |       |             |             |           |       |         |           |             |
| La32     | Scalar | 1024  | 1,260.67 ns |  636.112 ns | 34.867 ns |  1.00 |    0.03 |         - |          NA |
| La32     | Bulk   | 1024  |    91.17 ns |    0.384 ns |  0.021 ns |  0.07 |    0.00 |         - |          NA |
|          |        |       |             |             |           |       |         |           |             |
| Rgb24    | Scalar | 1024  |  1,244.6 ns |   250.74 ns |  13.74 ns |  1.00 |         |         - |          NA |
| Rgb24    | Bulk   | 1024  |    120.2 ns |     3.93 ns |   0.22 ns |  0.10 |         |         - |          NA |
|          |        |       |             |             |           |       |         |           |             |
| Rgb48    | Scalar | 1024  |  1,655.0 ns |   123.63 ns |   6.78 ns |  1.00 |         |         - |          NA |
| Rgb48    | Bulk   | 1024  |    221.9 ns |     5.87 ns |   0.32 ns |  0.13 |         |         - |          NA |
|          |        |       |             |             |           |       |         |           |             |
| Rgba32P  | Scalar | 1024  |  2,329.2 ns |   829.30 ns |  45.46 ns |  1.00 |    0.02 |         - |          NA |
| Rgba32P  | Bulk   | 1024  |    190.2 ns |     5.24 ns |   0.29 ns |  0.08 |    0.00 |         - |          NA |
|          |        |       |             |             |           |       |         |           |             |
| Rgba32   | Scalar | 1024  | 1,344.04 ns |  109.987 ns |  6.029 ns |  1.00 |         |         - |          NA |
| Rgba32   | Bulk   | 1024  |    81.53 ns |    4.522 ns |  0.248 ns |  0.06 |         |         - |          NA |
|          |        |       |             |             |           |       |         |           |             |
| Rgba64P  | Scalar | 1024  |  2,349.4 ns | 1,072.14 ns |  58.77 ns |  1.00 |    0.03 |         - |          NA |
| Rgba64P  | Bulk   | 1024  |    250.6 ns |     8.41 ns |   0.46 ns |  0.11 |    0.00 |         - |          NA |
|          |        |       |             |             |           |       |         |           |             |
| Rgba64   | Scalar | 1024  |  1,402.4 ns |   409.52 ns |  22.45 ns |  1.00 |    0.02 |         - |          NA |
| Rgba64   | Bulk   | 1024  |    103.1 ns |    10.53 ns |   0.58 ns |  0.07 |    0.00 |         - |          NA |
*/
