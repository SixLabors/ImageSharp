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

| Source   | Method | Count | Mean        | Error      | StdDev    | Ratio | RatioSD | Allocated | Alloc Ratio |
|--------- |------- |------ |------------:|-----------:|----------:|------:|--------:|----------:|------------:|
| Abgr32P  | Scalar | 1024  |  2,305.7 ns |  226.40 ns |  12.41 ns |  1.00 |         |         - |          NA |
| Abgr32P  | Bulk   | 1024  |    206.5 ns |   20.14 ns |   1.10 ns |  0.09 |         |         - |          NA |
|          |        |       |             |            |           |       |         |           |             |
| Abgr32   | Scalar | 1024  |  1,348.7 ns |  134.97 ns |   7.40 ns |  1.00 |         |         - |          NA |
| Abgr32   | Bulk   | 1024  |    124.6 ns |   38.89 ns |   2.13 ns |  0.09 |         |         - |          NA |
|          |        |       |             |            |           |       |         |           |             |
| Argb32P  | Scalar | 1024  |  2,309.0 ns |  195.71 ns |  10.73 ns |  1.00 |         |         - |          NA |
| Argb32P  | Bulk   | 1024  |    208.5 ns |   40.70 ns |   2.23 ns |  0.09 |         |         - |          NA |
|          |        |       |             |            |           |       |         |           |             |
| Argb32   | Scalar | 1024  |  1,373.0 ns |  166.36 ns |   9.12 ns |  1.00 |         |         - |          NA |
| Argb32   | Bulk   | 1024  |    122.2 ns |   25.16 ns |   1.38 ns |  0.09 |         |         - |          NA |
|          |        |       |             |            |           |       |         |           |             |
| Bgr24    | Scalar | 1024  |  1,330.6 ns |  280.50 ns |  15.38 ns |  1.00 |         |         - |          NA |
| Bgr24    | Bulk   | 1024  |    123.4 ns |   17.07 ns |   0.94 ns |  0.09 |         |         - |          NA |
|          |        |       |             |            |           |       |         |           |             |
| Bgra32P  | Scalar | 1024  |  2,305.2 ns |  137.39 ns |   7.53 ns |  1.00 |         |         - |          NA |
| Bgra32P  | Bulk   | 1024  |    217.0 ns |   19.93 ns |   1.09 ns |  0.09 |         |         - |          NA |
|          |        |       |             |            |           |       |         |           |             |
| Bgra32   | Scalar | 1024  |  1,369.2 ns |  296.76 ns |  16.27 ns |  1.00 |         |         - |          NA |
| Bgra32   | Bulk   | 1024  |    134.8 ns |   25.91 ns |   1.42 ns |  0.10 |         |         - |          NA |
|          |        |       |             |            |           |       |         |           |             |
| Bgra5551 | Scalar | 1024  |    1.890 μs |  4.6287 μs | 0.2537 μs |  1.01 |    0.16 |         - |          NA |
| Bgra5551 | Bulk   | 1024  |    1.513 μs |  0.0280 μs | 0.0015 μs |  0.81 |    0.09 |         - |          NA |
|          |        |       |             |            |           |       |         |           |             |
| L16      | Scalar | 1024  |   948.86 ns |  111.96 ns |  6.137 ns |  1.00 |         |         - |          NA |
| L16      | Bulk   | 1024  |    92.72 ns |   31.37 ns |  1.719 ns |  0.10 |         |         - |          NA |
|          |        |       |             |            |           |       |         |           |             |
| L8       | Scalar | 1024  |    960.0 ns |  226.68 ns |  12.43 ns |  1.00 |    0.02 |         - |          NA |
| L8       | Bulk   | 1024  |    576.0 ns |   15.92 ns |   0.87 ns |  0.60 |    0.01 |         - |          NA |
|          |        |       |             |            |           |       |         |           |             |
| La16     | Scalar | 1024  |    1.276 μs |  0.3780 μs | 0.0207 μs |  1.00 |    0.02 |         - |          NA |
| La16     | Bulk   | 1024  |    1.008 μs |  0.0078 μs | 0.0004 μs |  0.79 |    0.01 |         - |          NA |
|          |        |       |             |            |           |       |         |           |             |
| La32     | Scalar | 1024  | 1,262.49 ns | 218.609 ns | 11.983 ns |  1.00 |         |         - |          NA |
| La32     | Bulk   | 1024  |    95.10 ns |   6.849 ns |  0.375 ns |  0.08 |         |         - |          NA |
|          |        |       |             |            |           |       |         |           |             |
| Rgb24    | Scalar | 1024  |  1,256.8 ns |  267.45 ns |  14.66 ns |  1.00 |         |         - |          NA |
| Rgb24    | Bulk   | 1024  |    121.0 ns |   32.72 ns |   1.79 ns |  0.10 |         |         - |          NA |
|          |        |       |             |            |           |       |         |           |             |
| Rgb48    | Scalar | 1024  |  1,666.5 ns |  500.99 ns |  27.46 ns |  1.00 |    0.02 |         - |          NA |
| Rgb48    | Bulk   | 1024  |    222.7 ns |    6.29 ns |   0.34 ns |  0.13 |    0.00 |         - |          NA |
|          |        |       |             |            |           |       |         |           |             |
| Rgba32P  | Scalar | 1024  |  2,317.7 ns |  515.10 ns |  28.23 ns |  1.00 |         |         - |          NA |
| Rgba32P  | Bulk   | 1024  |    185.3 ns |   57.65 ns |   3.16 ns |  0.08 |         |         - |          NA |
|          |        |       |             |            |           |       |         |           |             |
| Rgba32   | Scalar | 1024  | 1,365.97 ns | 483.970 ns | 26.528 ns |  1.00 |    0.02 |         - |          NA |
| Rgba32   | Bulk   | 1024  |    81.57 ns |   4.903 ns |  0.269 ns |  0.06 |    0.00 |         - |          NA |
|          |        |       |             |            |           |       |         |           |             |
| Rgba64P  | Scalar | 1024  |  2,356.7 ns | 1,358.4 ns |  74.46 ns |  1.00 |    0.04 |         - |          NA |
| Rgba64P  | Bulk   | 1024  |    537.6 ns |   101.8 ns |   5.58 ns |  0.23 |    0.01 |         - |          NA |
|          |        |       |             |            |           |       |         |           |             |
| Rgba64   | Scalar | 1024  |  1,370.2 ns |  364.54 ns |  19.98 ns |  1.00 |    0.02 |         - |          NA |
| Rgba64   | Bulk   | 1024  |    103.9 ns |    3.87 ns |   0.21 ns |  0.08 |    0.00 |         - |          NA |
*/
