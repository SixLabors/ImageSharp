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
    public int Count { get; set; } = 1024;

    /// <summary>
    /// Creates reproducible straight colors and lets each source pixel format apply its own packing and alpha representation.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        this.source = new TPixel[this.Count];
        this.destination = new RgbaVector[this.Count];
        Configuration configuration = Configuration.Default;
        Random random = new(42);

        for (int i = 0; i < this.source.Length; i++)
        {
            Vector4 color = new(random.NextSingle(), random.NextSingle(), random.NextSingle(), random.NextSingle());
            this.source[i] = PixelOperations<TPixel>.Instance.FromVector4(configuration, color, PixelVectorRepresentation.UnassociatedNormalized);
        }
    }

    /// <summary>
    /// Extracts each source pixel through the single-pixel contract.
    /// </summary>
    /// <returns>The last converted pixel.</returns>
    [Benchmark(Baseline = true)]
    public RgbaVector Scalar()
    {
        Configuration configuration = Configuration.Default;
        PixelOperations<RgbaVector> operations = PixelOperations<RgbaVector>.Instance;
        for (int i = 0; i < this.source.Length; i++)
        {
            this.destination[i] = operations.From(configuration, this.source[i]);
        }

        return this.destination[^1];
    }

    /// <summary>
    /// Converts the same pixels with the span overload.
    /// </summary>
    /// <returns>The last converted pixel.</returns>
    [Benchmark]
    public RgbaVector Bulk()
    {
        PixelOperations<RgbaVector>.Instance.From(Configuration.Default, this.source, this.destination);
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

| Source   | Method |        Mean |       Error |    StdDev | Ratio | RatioSD | Allocated | Alloc Ratio |
|--------- |------- |------------:|------------:|----------:|------:|--------:|----------:|------------:|
| Abgr32P  | Scalar |  1,464.8 ns | 2,642.83 ns | 144.86 ns |  1.01 |    0.13 |         - |          NA |
| Abgr32P  | Bulk   |    398.3 ns |    90.25 ns |   4.95 ns |  0.27 |    0.03 |         - |          NA |
| Abgr32   | Scalar |  1,270.0 ns |    368.2 ns |  20.18 ns |  1.00 |    0.02 |         - |          NA |
| Abgr32   | Bulk   |    389.4 ns |    609.3 ns |  33.40 ns |  0.31 |    0.02 |         - |          NA |
| Argb32P  | Scalar |  1,145.8 ns |    452.5 ns |  24.80 ns |  1.00 |    0.03 |         - |          NA |
| Argb32P  | Bulk   |    357.4 ns |    154.4 ns |   8.47 ns |  0.31 |    0.01 |         - |          NA |
| Argb32   | Scalar |  1,002.0 ns |    268.7 ns |  14.73 ns |  1.00 |    0.02 |         - |          NA |
| Argb32   | Bulk   |    349.7 ns |    134.3 ns |   7.36 ns |  0.35 |    0.01 |         - |          NA |
| Bgr24    | Scalar | 11,555.7 ns | 17,273.0 ns | 946.79 ns |  1.00 |    0.10 |         - |          NA |
| Bgr24    | Bulk   |    336.2 ns |    172.9 ns |   9.48 ns |  0.03 |    0.00 |         - |          NA |
| Bgra32P  | Scalar |  1,256.8 ns |    424.0 ns |  23.24 ns |  1.00 |    0.02 |         - |          NA |
| Bgra32P  | Bulk   |    403.1 ns |    315.2 ns |  17.28 ns |  0.32 |    0.01 |         - |          NA |
| Bgra32   | Scalar |  1,424.8 ns |    855.4 ns |  46.89 ns |  1.00 |    0.04 |         - |          NA |
| Bgra32   | Bulk   |    439.6 ns |    133.2 ns |   7.30 ns |  0.31 |    0.01 |         - |          NA |
| Bgra5551 | Scalar |  1,659.0 ns |   562.94 ns |  30.86 ns |  1.00 |    0.02 |         - |          NA |
| Bgra5551 | Bulk   |    147.3 ns |    50.13 ns |   2.75 ns |  0.09 |    0.00 |         - |          NA |
| L16      | Scalar | 1,195.69 ns |   621.67 ns | 34.076 ns |  1.00 |    0.03 |         - |          NA |
| L16      | Bulk   |    82.72 ns |    18.85 ns |  1.033 ns |  0.07 |    0.00 |         - |          NA |
| L8       | Scalar |  1,167.0 ns |   533.96 ns |  29.27 ns |  1.00 |    0.03 |         - |          NA |
| L8       | Bulk   |    100.9 ns |    61.76 ns |   3.39 ns |  0.09 |    0.00 |         - |          NA |
| La16     | Scalar |  1,493.9 ns | 1,169.14 ns |  64.08 ns |  1.00 |    0.05 |         - |          NA |
| La16     | Bulk   |    105.0 ns |    49.03 ns |   2.69 ns |  0.07 |    0.00 |         - |          NA |
| La32     | Scalar | 1,333.15 ns |   130.85 ns |  7.173 ns |  1.00 |         |         - |          NA |
| La32     | Bulk   |    93.61 ns |    24.47 ns |  1.341 ns |  0.07 |         |         - |          NA |
| Rgb24    | Scalar | 10,034.1 ns |    476.4 ns |  26.11 ns |  1.00 |         |         - |          NA |
| Rgb24    | Bulk   |    272.0 ns |    184.7 ns |  10.12 ns |  0.03 |         |         - |          NA |
| Rgb48    | Scalar |  9,675.0 ns |   731.78 ns |  40.11 ns |  1.00 |         |         - |          NA |
| Rgb48    | Bulk   |    228.0 ns |    67.13 ns |   3.68 ns |  0.02 |         |         - |          NA |
| Rgba32P  | Scalar |  1,116.6 ns |    474.8 ns |  26.03 ns |  1.00 |    0.03 |         - |          NA |
| Rgba32P  | Bulk   |    379.2 ns |    329.0 ns |  18.04 ns |  0.34 |    0.02 |         - |          NA |
| Rgba32   | Scalar |  1,004.7 ns |    238.4 ns |  13.07 ns |  1.00 |    0.02 |         - |          NA |
| Rgba32   | Bulk   |    342.6 ns |    148.7 ns |   8.15 ns |  0.34 |    0.01 |         - |          NA |
| Rgba64P  | Scalar |  1,127.4 ns |    798.4 ns |  43.77 ns |  1.00 |    0.05 |         - |          NA |
| Rgba64P  | Bulk   |    368.9 ns |    142.0 ns |   7.78 ns |  0.33 |    0.01 |         - |          NA |
| Rgba64   | Scalar |    931.1 ns |    71.86 ns |   3.94 ns |  1.00 |         |         - |          NA |
| Rgba64   | Bulk   |    961.7 ns |    77.85 ns |   4.27 ns |  1.03 |         |         - |          NA |
*/
