// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using BenchmarkDotNet.Attributes;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace SixLabors.ImageSharp.Benchmarks.Samplers;

/* Measured 2026-12-12: .NET 10.0.16, X64 RyuJIT x86-64-v4, AMD Ryzen AI MAX+ 395, Rgba32 inputs.

| Method           | Size |       Mean |    Error |   StdDev |   Gen0 | Allocated |
| ---------------- | ---: | ---------: | -------: | -------: | -----: | --------: |
| BlurSingleThread |  400 |   358.2 μs |  5.97 μs |  5.59 μs |      - |   2.65 KB |
| Blur             |  400 |   153.2 μs |  5.35 μs | 15.76 μs | 1.2207 |  21.15 KB |
| BlurSingleThread | 1024 | 2,665.9 μs | 36.09 μs | 31.99 μs |      - |   2.97 KB |
| Blur             | 1024 |   844.3 μs | 16.38 μs | 12.79 μs | 0.9766 |   24.8 KB |
*/

/// <summary>
/// Measures default Gaussian blur throughput without image allocation overhead.
/// </summary>
[Config(typeof(Config.Standard))]
public class GaussianBlur
{
    private Image<Rgba32> image;
    private Image<Rgba32> singleThreadImage;

    /// <summary>
    /// Gets or sets the square image dimension in pixels.
    /// </summary>
    [Params(400, 1024)]
    public int Size { get; set; }

    /// <summary>
    /// Allocates and initializes the benchmark images outside measurement.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        this.image = new Image<Rgba32>(Configuration.Default, this.Size, this.Size, Color.White.ToPixel<Rgba32>());

        Configuration singleThread = Configuration.Default.Clone();
        singleThread.MaxDegreeOfParallelism = 1;
        this.singleThreadImage = new Image<Rgba32>(singleThread, this.Size, this.Size, Color.White.ToPixel<Rgba32>());
    }

    /// <summary>
    /// Disposes the benchmark images after measurement.
    /// </summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        this.image.Dispose();
        this.image = null;
        this.singleThreadImage.Dispose();
        this.singleThreadImage = null;
    }

    /// <summary>
    /// Measures single-threaded default Gaussian blur processing.
    /// </summary>
    [Benchmark]
    public void BlurSingleThread() => this.singleThreadImage.Mutate(c => c.GaussianBlur());

    /// <summary>
    /// Measures parallel default Gaussian blur processing.
    /// </summary>
    [Benchmark]
    public void Blur() => this.image.Mutate(c => c.GaussianBlur());
}
