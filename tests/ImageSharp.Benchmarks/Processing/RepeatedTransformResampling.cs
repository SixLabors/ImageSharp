// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using BenchmarkDotNet.Attributes;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Convolution;
using SixLabors.ImageSharp.Tests;

namespace SixLabors.ImageSharp.Benchmarks.Processing;

/// <summary>
/// Measures filtering across a repeated image boundary with the default parallel settings.
/// </summary>
[Config(typeof(Config.StandardInProcess))]
public class RepeatedTransformResampling
{
    private static readonly Size DestinationSize = new(512, 384);

    private Image<Rgba32> source;
    private RectangleF region;
    private Matrix3x2 affine;
    private Matrix4x4 projective;

    /// <summary>
    /// Gets or sets a value indicating whether the tile has partial edge pixels.
    /// </summary>
    [Params(false, true)]
    public bool Fractional { get; set; }

    /// <summary>
    /// Loads the same source as the interior transform benchmark and places the
    /// right edge inside the output.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        string path = Path.Combine(TestEnvironment.InputImagesDirectoryFullPath, TestImages.Jpeg.Baseline.Snake);
        this.source = Image.Load<Rgba32>(path);
        this.source.Mutate(x => x.Crop(765, 507));
        this.region = this.Fractional ? new RectangleF(0.25F, 0, 764.5F, 507) : this.source.Bounds;

        // Keep the vertical filter inside the image. Only the horizontal filter
        // crosses a repeat. Skew changes the column of the join on each row.
        Matrix3x2 inverse = new(0.7F, 0.04F, -0.08F, 0.72F, 718.1875F, 100.375F);
        Matrix3x2.Invert(inverse, out this.affine);
        Matrix4x4 perspective = new(inverse) { M14 = 1F / 4096F };
        Matrix4x4.Invert(perspective, out this.projective);
    }

    /// <summary>
    /// Releases the source image.
    /// </summary>
    [GlobalCleanup]
    public void Cleanup() => this.source.Dispose();

    /// <summary>
    /// Filters the repeated source with an affine transform.
    /// </summary>
    /// <returns>The output width.</returns>
    [Benchmark]
    public int Affine()
    {
        using Image<Rgba32> image = this.source.Clone(c => c.Transform(
            this.region,
            this.affine,
            DestinationSize,
            KnownResamplers.Bicubic,
            BorderWrappingMode.Wrap,
            BorderWrappingMode.Repeat));

        return image.Width;
    }

    /// <summary>
    /// Filters the repeated source with a perspective transform.
    /// </summary>
    /// <returns>The output width.</returns>
    [Benchmark]
    public int Perspective()
    {
        using Image<Rgba32> image = this.source.Clone(c => c.Transform(
            this.region,
            this.projective,
            DestinationSize,
            KnownResamplers.Bicubic,
            BorderWrappingMode.Wrap,
            BorderWrappingMode.Repeat));

        return image.Width;
    }

    /* Results 20.12.2026
    ImageSharp uses the default parallel settings for a 512 × 384 destination.
    The repeat width is 765 pixels for the full source and 764.5 pixels for the fractional source.

    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.101
      [Host] : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4

    Arguments=/p:DebugType=portable  Toolchain=InProcessEmitToolchain  IterationCount=12
    IterationTime=350ms  LaunchCount=1  WarmupCount=6

    | Method      | Fractional | Mean     | Error   | StdDev  | Gen0   | Allocated |
    |------------ |----------- |---------:|--------:|--------:|-------:|----------:|
    | Affine      | False      | 203.3 μs | 2.73 μs | 1.81 μs | 2.3364 |  38.42 KB |
    | Perspective | False      | 216.8 μs | 3.57 μs | 2.12 μs | 1.8029 |  38.39 KB |
    | Affine      | True       | 199.9 μs | 1.53 μs | 1.11 μs | 2.2727 |  38.39 KB |
    | Perspective | True       | 204.7 μs | 1.34 μs | 0.97 μs | 2.3364 |  38.44 KB |
    */
}
