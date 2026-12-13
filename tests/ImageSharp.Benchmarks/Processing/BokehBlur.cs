// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using BenchmarkDotNet.Attributes;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Tests;

namespace SixLabors.ImageSharp.Benchmarks.Processing;

/* Measured 2026-12-12: .NET 10.0.16, X64 RyuJIT x86-64-v4, AMD Ryzen AI MAX+ 395, 1024 by 1024 RgbaVectorP inputs.

| Method | FileName                  |     Mean |     Error |    StdDev | Allocated |
| ------ | ------------------------- | -------: | --------: | --------: | --------: |
| Blur   | Exr/openexr_comp_none.exr | 8.108 ms | 0.1608 ms | 0.3974 ms |  97.33 KB |
| Blur   | Png/CalliphoraPartial.png | 8.101 ms | 0.1558 ms | 0.3672 ms |   95.3 KB |
*/

/// <summary>
/// Measures Bokeh processing for SDR and HDR input values, excluding decoding and input restoration.
/// </summary>
[Config(typeof(Config.Standard))]
public class BokehBlur
{
    private const int BatchSize = 4;
    private Image<RgbaVectorP> source;
    private Image<RgbaVectorP>[] working;

    /// <summary>
    /// Gets or sets the SDR or HDR source fixture.
    /// </summary>
    [Params(TestImages.Png.CalliphoraPartial, TestImages.Exr.OpenExrHdrHalf)]
    public string FileName { get; set; }

    /// <summary>
    /// Loads and resizes the source to 1024 by 1024 pixels outside measurement.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        this.source = Image.Load<RgbaVectorP>(Path.Combine(TestEnvironment.InputImagesDirectoryFullPath, this.FileName));
        this.source.Mutate(x => x.Resize(1024, 1024));

        this.working = new Image<RgbaVectorP>[BatchSize];
    }

    /// <summary>
    /// Restores the four input images outside measurement. The batch matches the recorded benchmark's pool reuse.
    /// </summary>
    [IterationSetup]
    public void Reset()
    {
        for (int i = 0; i < this.working.Length; i++)
        {
            this.working[i] = this.source.Clone();
        }
    }

    /// <summary>
    /// Disposes the processed images outside measurement.
    /// </summary>
    [IterationCleanup]
    public void Release()
    {
        foreach (Image<RgbaVectorP> image in this.working)
        {
            image.Dispose();
        }
    }

    /// <summary>
    /// Disposes the immutable source after measurement.
    /// </summary>
    [GlobalCleanup]
    public void Cleanup() => this.source.Dispose();

    /// <summary>
    /// Measures default bokeh processing. BenchmarkDotNet reports elapsed time and managed allocations per image.
    /// </summary>
    [Benchmark(OperationsPerInvoke = BatchSize)]
    public void Blur()
    {
        foreach (Image<RgbaVectorP> image in this.working)
        {
            image.Mutate(x => x.BokehBlur());
        }
    }
}
