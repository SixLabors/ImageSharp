// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using BenchmarkDotNet.Attributes;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Tests;
using SkiaSharp;

namespace SixLabors.ImageSharp.Benchmarks.Processing;

/// <summary>
/// Compares affine and perspective transforms with the same bicubic filter in ImageSharp and SkiaSharp.
/// </summary>
[Config(typeof(Config.StandardInProcess))]
public class BicubicTransformResampling
{
    private static readonly SKSamplingOptions Sampling = new(SKCubicResampler.CatmullRom);
    private static readonly Size DestinationSize = new(512, 384);

    private Image<Rgba32> source;
    private SKBitmap skiaBitmap;
    private SKImage skiaSource;
    private Configuration configuration;
    private Matrix3x2 affine;
    private Matrix4x4 projective;
    private SKMatrix skiaMatrix;

    /// <summary>
    /// Gets or sets a value indicating whether the mapping includes perspective.
    /// </summary>
    [Params(false, true)]
    public bool Perspective { get; set; }

    /// <summary>
    /// Prepares identical source pixels and checks that both libraries produce the same image within one 8-bit code per channel.
    /// </summary>
    [GlobalSetup]
    public unsafe void Setup()
    {
        string path = Path.Combine(TestEnvironment.InputImagesDirectoryFullPath, TestImages.Jpeg.Baseline.Snake);
        this.source = Image.Load<Rgba32>(path);
        this.source.Mutate(x => x.Crop(765, 507));
        this.configuration = this.source.Configuration.Clone();
        this.configuration.MaxDegreeOfParallelism = 1;

        SKImageInfo sourceInfo = new(this.source.Width, this.source.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        this.skiaBitmap = new SKBitmap(sourceInfo);
        this.source.CopyPixelDataTo(new Span<byte>(this.skiaBitmap.GetPixels().ToPointer(), this.skiaBitmap.ByteCount));
        this.skiaBitmap.SetImmutable();
        this.skiaSource = SKImage.FromBitmap(this.skiaBitmap);

        // Both maps magnify on both source axes. ImageSharp therefore uses the same fixed cubic support as Skia.
        // The destination stays within the source, including the filter taps, so both libraries read the same samples.
        Matrix3x2 inverseAffine = new(0.7F, 0.12F, -0.08F, 0.72F, 128.1875F, 100.375F);
        Matrix3x2.Invert(inverseAffine, out this.affine);
        Matrix4x4 inverseProjective = new(inverseAffine) { M14 = 1F / 4096F };
        Matrix4x4.Invert(inverseProjective, out this.projective);

        Matrix4x4 matrix = this.Perspective ? this.projective : new Matrix4x4(this.affine);

        // System.Numerics uses row vectors. Skia uses column vectors.
        this.skiaMatrix = new(
            matrix.M11,
            matrix.M21,
            matrix.M41,
            matrix.M12,
            matrix.M22,
            matrix.M42,
            matrix.M14,
            matrix.M24,
            matrix.M44);

        using Image<Rgba32> imageSharp = this.ResampleImageSharp();
        using SKBitmap skia = this.ResampleSkia();
        byte[] imageSharpPixels = new byte[skia.ByteCount];
        imageSharp.CopyPixelDataTo(imageSharpPixels);
        ReadOnlySpan<byte> skiaPixels = new(skia.GetPixels().ToPointer(), skia.ByteCount);

        // Allow one code per channel for conversion to 8-bit pixels.
        int maximumDifference = 0;
        for (int i = 0; i < imageSharpPixels.Length; i++)
        {
            maximumDifference = Math.Max(maximumDifference, Math.Abs(imageSharpPixels[i] - skiaPixels[i]));
        }

        if (maximumDifference > 1)
        {
            throw new InvalidOperationException($"Bicubic output differs by up to {maximumDifference} codes. Perspective: {this.Perspective}.");
        }
    }

    /// <summary>
    /// Releases the source pixels for both libraries.
    /// </summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        this.source.Dispose();
        this.skiaSource.Dispose();
        this.skiaBitmap.Dispose();
    }

    /// <summary>
    /// Resamples the source into a new ImageSharp image.
    /// </summary>
    /// <returns>The output width.</returns>
    [Benchmark]
    public int ImageSharp()
    {
        using Image<Rgba32> image = this.ResampleImageSharp();
        return image.Width;
    }

    /// <summary>
    /// Resamples the source into a new Skia bitmap.
    /// </summary>
    /// <returns>The output width.</returns>
    [Benchmark(Baseline = true)]
    public int SkiaSharp()
    {
        using SKBitmap bitmap = this.ResampleSkia();
        return bitmap.Width;
    }

    /// <summary>
    /// Allocates and fills the ImageSharp output.
    /// </summary>
    /// <returns>The transformed image.</returns>
    private Image<Rgba32> ResampleImageSharp()
        => this.source.Clone(this.configuration, context => _ = this.Perspective
            ? context.Transform(this.source.Bounds, this.projective, DestinationSize, KnownResamplers.Bicubic)
            : context.Transform(this.source.Bounds, this.affine, DestinationSize, KnownResamplers.Bicubic));

    /// <summary>
    /// Allocates and fills the Skia output.
    /// </summary>
    /// <returns>The transformed bitmap.</returns>
    private SKBitmap ResampleSkia()
    {
        SKImageInfo info = new(DestinationSize.Width, DestinationSize.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        SKBitmap bitmap = new(info);
        using SKCanvas canvas = new(bitmap);
        canvas.SetMatrix(this.skiaMatrix);
        canvas.DrawImage(this.skiaSource, 0, 0, Sampling);
        return bitmap;
    }

    /* Results 17.12.2026
    ImageSharp uses one worker. SkiaSharp 3.119.4 uses a CPU bitmap.
    Both outputs match within one 8-bit code per channel.
    Allocated is managed memory. It excludes Skia's native bitmap memory.

    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.101
      [Host] : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4

    Arguments=/p:DebugType=portable  Toolchain=InProcessEmitToolchain  IterationCount=10
    LaunchCount=1  WarmupCount=4

    | Method     | Perspective | Mean       | Error    | StdDev   | Ratio | Gen0   | Allocated | Alloc Ratio |
    |----------- |------------ |-----------:|---------:|---------:|------:|-------:|----------:|------------:|
    | ImageSharp | False       |   924.1 μs | 52.40 μs | 34.66 μs |  0.27 | 0.9766 |   30040 B |      163.26 |
    | SkiaSharp  | False       | 3,477.0 μs | 48.76 μs | 32.25 μs |  1.00 |      - |     184 B |        1.00 |
    |            |             |            |          |          |       |        |           |             |
    | ImageSharp | True        |   972.3 μs | 64.78 μs | 42.85 μs |  0.27 | 0.9766 |   30057 B |      143.81 |
    | SkiaSharp  | True        | 3,576.3 μs | 34.93 μs | 23.10 μs |  1.00 |      - |     209 B |        1.00 |
    */
}
