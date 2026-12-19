// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Drawing;
using System.Drawing.Drawing2D;
using BenchmarkDotNet.Attributes;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Tests;
using SDImage = System.Drawing.Image;

namespace SixLabors.ImageSharp.Benchmarks;

[Config(typeof(Config.StandardInProcess))]
public abstract class Resize<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private byte[] bytes;

    private Image<TPixel> sourceImage;

    private SDImage sourceBitmap;

    protected Configuration Configuration { get; } = new(new JpegConfigurationModule());

    protected int DestSize { get; private set; }

    [GlobalSetup]
    public virtual void Setup()
    {
        if (this.bytes is null)
        {
            this.bytes = File.ReadAllBytes(Path.Combine(TestEnvironment.InputImagesDirectoryFullPath, TestImages.Jpeg.Baseline.Snake));

            this.sourceImage = Image.Load<TPixel>(this.bytes);

            MemoryStream ms1 = new(this.bytes);
            this.sourceBitmap = SDImage.FromStream(ms1);
            this.DestSize = this.sourceBitmap.Width / 2;
        }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        this.bytes = null;
        this.sourceImage.Dispose();
        this.sourceBitmap.Dispose();
    }

    [Benchmark(Baseline = true)]
    public int SystemDrawing()
    {
        using Bitmap destination = new(this.DestSize, this.DestSize);
        using (Graphics g = Graphics.FromImage(destination))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.SmoothingMode = SmoothingMode.HighQuality;

            g.DrawImage(this.sourceBitmap, 0, 0, this.DestSize, this.DestSize);
        }

        return destination.Width;
    }

    [Benchmark(Description = "ImageSharp, MaxDegreeOfParallelism = 1")]
    public int ImageSharp_P1() => this.RunImageSharpResize(1);

    // Parallel cases have been disabled for fast benchmark execution.
    // Uncomment, if you are interested in parallel speedup

    /*
    [Benchmark(Description = "ImageSharp, MaxDegreeOfParallelism = 4")]
    public int ImageSharp_P4() => this.RunImageSharpResize(4);

    [Benchmark(Description = "ImageSharp, MaxDegreeOfParallelism = 8")]
     public int ImageSharp_P8() => this.RunImageSharpResize(8);
    */

    protected int RunImageSharpResize(int maxDegreeOfParallelism)
    {
        this.Configuration.MaxDegreeOfParallelism = maxDegreeOfParallelism;

        using Image<TPixel> clone = this.sourceImage.Clone(this.Configuration, this.ExecuteResizeOperation);
        return clone.Width;
    }

    protected abstract void ExecuteResizeOperation(IImageProcessingContext ctx);
}

public class Resize_Bicubic_Rgba32 : Resize<Rgba32>
{
    protected override void ExecuteResizeOperation(IImageProcessingContext ctx)
        => ctx.Resize(this.DestSize, this.DestSize, KnownResamplers.Bicubic);

    // RESULTS (2026 December)
    // ImageSharp uses Bicubic. System.Drawing uses its HighQualityBicubic filter.
    // Allocated is managed memory. It excludes the native System.Drawing bitmap.
    //
    // BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
    // AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    // .NET SDK 11.0.101
    //   [Host] : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
    //
    // Arguments=/p:DebugType=portable  Toolchain=InProcessEmitToolchain  IterationCount=10
    // LaunchCount=1  WarmupCount=4
    //
    // | Method                                   | Mean     | Error     | StdDev    | Ratio | RatioSD | Gen0   | Gen1   | Gen2   | Allocated | Alloc Ratio |
    // |----------------------------------------- |---------:|----------:|----------:|------:|--------:|-------:|-------:|-------:|----------:|------------:|
    // | SystemDrawing                            | 5.339 ms | 0.3263 ms | 0.1942 ms |  1.00 |    0.05 |      - |      - |      - |     148 B |        1.00 |
    // | 'ImageSharp, MaxDegreeOfParallelism = 1' | 2.177 ms | 0.0331 ms | 0.0173 ms |  0.41 |    0.01 | 3.9063 | 3.9063 | 3.9063 |   53349 B |      360.47 |
}

/// <summary>
/// Compares the effect of the working buffer size hint on Bicubic Resize.
/// </summary>
public class Resize_Bicubic_Rgba32_CompareWorkBufferSizes : Resize_Bicubic_Rgba32
{
    [Params(128, 512, 1024, 8 * 1024)]
    public int WorkingBufferSizeHintInKilobytes { get; set; }

    public override void Setup()
    {
        this.Configuration.WorkingBufferSizeHintInBytes = this.WorkingBufferSizeHintInKilobytes * 1024;
        base.Setup();
    }

    // RESULTS (2026 December)
    // The buffer size hint applies to ImageSharp. System.Drawing supplies the baseline for each size.
    //
    // BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10075)
    // AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    // .NET SDK 11.0.100
    //   [Host] : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
    //
    // Arguments=/p:DebugType=portable  Toolchain=InProcessEmitToolchain
    //
    // | Method                                   | WorkingBufferSizeHintInKilobytes | Mean     | Error     | StdDev    | Ratio | RatioSD | Gen0   | Gen1   | Gen2   | Allocated | Alloc Ratio |
    // |----------------------------------------- |--------------------------------- |---------:|----------:|----------:|------:|--------:|-------:|-------:|-------:|----------:|------------:|
    // | SystemDrawing                            | 128                              | 5.596 ms | 0.1099 ms | 0.2696 ms |  1.00 |    0.07 |      - |      - |      - |     150 B |        1.00 |
    // | 'ImageSharp, MaxDegreeOfParallelism = 1' | 128                              | 2.111 ms | 0.0391 ms | 0.0608 ms |  0.38 |    0.02 |      - |      - |      - |   56562 B |      377.08 |
    // |                                          |                                  |          |           |           |       |         |        |        |        |           |             |
    // | SystemDrawing                            | 512                              | 5.763 ms | 0.1143 ms | 0.1446 ms |  1.00 |    0.03 |      - |      - |      - |     111 B |        1.00 |
    // | 'ImageSharp, MaxDegreeOfParallelism = 1' | 512                              | 2.058 ms | 0.0386 ms | 0.0342 ms |  0.36 |    0.01 | 3.9063 | 3.9063 | 3.9063 |   51852 B |      467.14 |
    // |                                          |                                  |          |           |           |       |         |        |        |        |           |             |
    // | SystemDrawing                            | 1024                             | 5.743 ms | 0.1133 ms | 0.1212 ms |  1.00 |    0.03 |      - |      - |      - |     146 B |        1.00 |
    // | 'ImageSharp, MaxDegreeOfParallelism = 1' | 1024                             | 2.082 ms | 0.0361 ms | 0.0338 ms |  0.36 |    0.01 | 3.9063 | 3.9063 | 3.9063 |   53239 B |      364.65 |
    // |                                          |                                  |          |           |           |       |         |        |        |        |           |             |
    // | SystemDrawing                            | 8192                             | 5.756 ms | 0.1135 ms | 0.1436 ms |  1.00 |    0.03 |      - |      - |      - |     135 B |        1.00 |
    // | 'ImageSharp, MaxDegreeOfParallelism = 1' | 8192                             | 1.958 ms | 0.0385 ms | 0.0443 ms |  0.34 |    0.01 | 7.8125 | 7.8125 | 7.8125 |   48830 B |      361.70 |
}

public class Resize_Bicubic_Bgra32 : Resize<Bgra32>
{
    protected override void ExecuteResizeOperation(IImageProcessingContext ctx)
        => ctx.Resize(this.DestSize, this.DestSize, KnownResamplers.Bicubic);

    // RESULTS (2026 December)
    //
    // BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
    // AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    // .NET SDK 11.0.101
    //   [Host] : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
    //
    // Arguments=/p:DebugType=portable  Toolchain=InProcessEmitToolchain  IterationCount=10
    // LaunchCount=1  WarmupCount=4
    //
    // | Method                                   | Mean     | Error     | StdDev    | Ratio | RatioSD | Gen0   | Allocated | Alloc Ratio |
    // |----------------------------------------- |---------:|----------:|----------:|------:|--------:|-------:|----------:|------------:|
    // | SystemDrawing                            | 5.415 ms | 0.4452 ms | 0.2945 ms |  1.00 |    0.07 |      - |     151 B |        1.00 |
    // | 'ImageSharp, MaxDegreeOfParallelism = 1' | 1.831 ms | 0.0897 ms | 0.0593 ms |  0.34 |    0.02 | 1.9531 |   50840 B |      336.69 |
}

public class Resize_Bicubic_Rgb24 : Resize<Rgb24>
{
    protected override void ExecuteResizeOperation(IImageProcessingContext ctx)
        => ctx.Resize(this.DestSize, this.DestSize, KnownResamplers.Bicubic);

    // RESULTS (2026 December)
    //
    // BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
    // AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    // .NET SDK 11.0.101
    //   [Host] : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
    //
    // Arguments=/p:DebugType=portable  Toolchain=InProcessEmitToolchain  IterationCount=10
    // LaunchCount=1  WarmupCount=4
    //
    // | Method                                   | Mean     | Error     | StdDev    | Ratio | RatioSD | Gen0   | Gen1   | Gen2   | Allocated | Alloc Ratio |
    // |----------------------------------------- |---------:|----------:|----------:|------:|--------:|-------:|-------:|-------:|----------:|------------:|
    // | SystemDrawing                            | 5.727 ms | 0.1975 ms | 0.1306 ms |  1.00 |    0.03 |      - |      - |      - |     150 B |        1.00 |
    // | 'ImageSharp, MaxDegreeOfParallelism = 1' | 1.605 ms | 0.0338 ms | 0.0201 ms |  0.28 |    0.01 | 3.9063 | 1.9531 | 1.9531 |   50863 B |      339.09 |
}

public class Resize_BicubicCompand_Rgba32 : Resize<Rgba32>
{
    protected override void ExecuteResizeOperation(IImageProcessingContext ctx)
        => ctx.Resize(this.DestSize, this.DestSize, KnownResamplers.Bicubic, true);

    // RESULTS (2026 December)
    //
    // BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
    // AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    // .NET SDK 11.0.101
    //   [Host] : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
    //
    // Arguments=/p:DebugType=portable  Toolchain=InProcessEmitToolchain  IterationCount=10
    // LaunchCount=1  WarmupCount=4
    //
    // | Method                                   | Mean     | Error     | StdDev    | Ratio | RatioSD | Gen0   | Gen1   | Gen2   | Allocated | Alloc Ratio |
    // |----------------------------------------- |---------:|----------:|----------:|------:|--------:|-------:|-------:|-------:|----------:|------------:|
    // | SystemDrawing                            | 5.223 ms | 0.1441 ms | 0.0953 ms |  1.00 |    0.02 |      - |      - |      - |     153 B |        1.00 |
    // | 'ImageSharp, MaxDegreeOfParallelism = 1' | 2.732 ms | 0.0498 ms | 0.0297 ms |  0.52 |    0.01 | 3.9063 | 3.9063 | 3.9063 |   53333 B |      348.58 |
}

public class Resize_Bicubic_Compare_Rgba32_Rgb24
{
    private Resize_Bicubic_Rgb24 rgb24;
    private Resize_Bicubic_Rgba32 rgba32;

    [GlobalSetup]
    public void Setup()
    {
        this.rgb24 = new Resize_Bicubic_Rgb24();
        this.rgb24.Setup();
        this.rgba32 = new Resize_Bicubic_Rgba32();
        this.rgba32.Setup();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        this.rgb24.Cleanup();
        this.rgba32.Cleanup();
    }

    [Benchmark]
    public void SystemDrawing() => this.rgba32.SystemDrawing();

    [Benchmark(Baseline = true)]
    public void Rgba32() => this.rgba32.ImageSharp_P1();

    [Benchmark]
    public void Rgb24() => this.rgb24.ImageSharp_P1();

    // RESULTS (2026 December)
    //
    // BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10075)
    // AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    // .NET SDK 11.0.100
    //   [Host]     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
    //   DefaultJob : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
    //
    // | Method        | Mean     | Error     | StdDev    | Ratio | RatioSD |
    // |-------------- |---------:|----------:|----------:|------:|--------:|
    // | SystemDrawing | 5.120 ms | 0.0966 ms | 0.1113 ms |  3.27 |    0.08 |
    // | Rgba32        | 1.566 ms | 0.0185 ms | 0.0164 ms |  1.00 |    0.01 |
    // | Rgb24         | 1.570 ms | 0.0281 ms | 0.0234 ms |  1.00 |    0.02 |
}

/// <summary>
/// Measures the creation of a blank 1280x853 image and its bicubic resize to a 150x99 thumbnail with the default
/// configuration. The other resize benchmarks clone a loaded image and use one thread, so they do not measure this case.
/// </summary>
[Config(typeof(Config.StandardInProcess))]
public class Resize_Bicubic_Rgba32_Thumbnail
{
    /// <summary>
    /// Creates the image and resizes it with the default parallelism.
    /// </summary>
    /// <returns>The width of the resized image.</returns>
    [Benchmark]
    public int ImageSharpResize()
    {
        using Image<Rgba32> image = new(1280, 853);
        image.Mutate(x => x.Resize(150, 99, KnownResamplers.Bicubic));
        return image.Width;
    }

    // RESULTS (2026 December)
    //
    // BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
    // AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    // .NET SDK 11.0.101
    //   [Host] : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
    //
    // Arguments=/p:DebugType=portable  Toolchain=InProcessEmitToolchain  IterationCount=10
    // LaunchCount=1  WarmupCount=4
    //
    // | Method           | Mean     | Error    | StdDev   | Allocated |
    // |----------------- |---------:|---------:|---------:|----------:|
    // | ImageSharpResize | 909.8 μs | 18.46 μs | 12.21 μs |  11.24 KB |
}
