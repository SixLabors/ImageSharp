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
/// Compares ImageSharp and SkiaSharp nearest-neighbor resampling on identical pixels.
/// </summary>
[Config(typeof(Config.StandardInProcess))]
public class NearestNeighborResampling
{
    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Nearest);
    private Image<Rgba32> imageSharpSource;
    private SKBitmap skiaBitmap;
    private SKImage skiaSource;
    private Configuration configuration;
    private Size destinationSize;
    private Matrix3x2 affine;
    private Matrix4x4 projective;
    private SKMatrix skiaMatrix;

    /// <summary>
    /// Gets or sets the source-to-destination mapping.
    /// </summary>
    [Params(Mapping.IntegerResize, Mapping.FractionalResize, Mapping.Affine, Mapping.Projective)]
    public Mapping Operation { get; set; }

    /// <summary>
    /// Describes the mapping from source pixels to destination pixels.
    /// </summary>
    public enum Mapping
    {
        /// <summary>Resizes with a three-pixel source step on both axes.</summary>
        IntegerResize,

        /// <summary>Resizes with a fractional source step on both axes.</summary>
        FractionalResize,

        /// <summary>Downscales and rotates.</summary>
        Affine,

        /// <summary>Downscales and rotates with perspective.</summary>
        Projective
    }

    /// <summary>
    /// Prepares both libraries from one decoded image and checks the result before measurement.
    /// </summary>
    [GlobalSetup]
    public unsafe void Setup()
    {
        string path = Path.Combine(TestEnvironment.InputImagesDirectoryFullPath, TestImages.Jpeg.Baseline.Snake);
        this.imageSharpSource = Image.Load<Rgba32>(path);
        this.imageSharpSource.Mutate(x => x.Crop(765, 507));
        this.configuration = this.imageSharpSource.Configuration.Clone();
        this.configuration.MaxDegreeOfParallelism = 1;

        // Copy the opaque source once so both libraries read the same RGBA bytes.
        SKImageInfo sourceInfo = new(this.imageSharpSource.Width, this.imageSharpSource.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        this.skiaBitmap = new SKBitmap(sourceInfo);
        this.imageSharpSource.CopyPixelDataTo(new Span<byte>(this.skiaBitmap.GetPixels().ToPointer(), this.skiaBitmap.ByteCount));
        this.skiaBitmap.SetImmutable();
        this.skiaSource = SKImage.FromBitmap(this.skiaBitmap);

        this.destinationSize = this.Operation == Mapping.IntegerResize ? new Size(255, 169) : new Size(256, 170);

        // The inverse maps place the destination inside the image and keep samples clear of source pixel edges.
        // This isolates sampling throughput from edge coverage and the choice of pixel at an exact tie.
        Matrix3x2 inverseAffine = new(2F, 0.25F, -0.25F, 2F, 64.1875F, 64.1875F);
        Matrix3x2.Invert(inverseAffine, out this.affine);
        Matrix4x4 inverseProjective = new(inverseAffine)
        {
            // W changes by 1/1024 per destination column. The offset keeps the projected samples clear of ties.
            M14 = 1F / 1024F,
            M41 = 64.375F,
            M42 = 64.375F
        };

        Matrix4x4.Invert(inverseProjective, out this.projective);
        Matrix4x4 matrix = this.Operation == Mapping.Projective ? this.projective : new Matrix4x4(this.affine);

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
        if (!skiaPixels.SequenceEqual(imageSharpPixels))
        {
            throw new InvalidOperationException($"Nearest-neighbor output differs for {this.Operation}.");
        }
    }

    /// <summary>
    /// Releases the source pixels for both libraries.
    /// </summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        this.imageSharpSource.Dispose();
        this.skiaSource.Dispose();
        this.skiaBitmap.Dispose();
    }

    /// <summary>
    /// Resamples the source into a new ImageSharp image.
    /// </summary>
    [Benchmark]
    public int ImageSharp()
    {
        using Image<Rgba32> image = this.ResampleImageSharp();
        return image.Width;
    }

    /// <summary>
    /// Resamples the source into a new Skia bitmap.
    /// </summary>
    [Benchmark(Baseline = true)]
    public int SkiaSharp()
    {
        using SKBitmap bitmap = this.ResampleSkia();
        return bitmap.Width;
    }

    /// <summary>
    /// Allocates and fills the ImageSharp output.
    /// </summary>
    private Image<Rgba32> ResampleImageSharp()
        => this.imageSharpSource.Clone(this.configuration, context => _ = this.Operation switch
        {
            Mapping.Affine => context.Transform(this.imageSharpSource.Bounds, this.affine, this.destinationSize, KnownResamplers.NearestNeighbor),
            Mapping.Projective => context.Transform(this.imageSharpSource.Bounds, this.projective, this.destinationSize, KnownResamplers.NearestNeighbor),
            _ => context.Resize(this.destinationSize, KnownResamplers.NearestNeighbor, false)
        });

    /// <summary>
    /// Allocates and fills the Skia output.
    /// </summary>
    private SKBitmap ResampleSkia()
    {
        SKImageInfo info = new(this.destinationSize.Width, this.destinationSize.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        if (this.Operation is Mapping.IntegerResize or Mapping.FractionalResize)
        {
            return this.skiaBitmap.Resize(info, Sampling);
        }

        SKBitmap bitmap = new(info);
        using SKCanvas canvas = new(bitmap);
        canvas.SetMatrix(this.skiaMatrix);
        canvas.DrawImage(this.skiaSource, 0, 0, Sampling);
        return bitmap;
    }

    /* Results 10.12.2026
    ImageSharp uses one worker. SkiaSharp 3.119.4 uses a CPU bitmap.
    Each operation produces identical pixels in both libraries.
    Allocated is managed memory. It excludes Skia's native bitmap memory.

    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10075)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.100
      [Host] : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4

    Arguments=/p:DebugType=portable  Toolchain=InProcessEmitToolchain

    | Method     | Operation        | Mean     | Error    | StdDev   | Median   | Ratio | RatioSD | Gen0   | Gen1   | Allocated | Alloc Ratio |
    |----------- |----------------- |---------:|---------:|---------:|---------:|------:|--------:|-------:|-------:|----------:|------------:|
    | ImageSharp | IntegerResize    | 33.57 μs | 0.650 μs | 0.821 μs | 33.49 μs |  0.46 |    0.01 | 1.7700 | 0.1221 |   30280 B |       99.28 |
    | SkiaSharp  | IntegerResize    | 73.13 μs | 0.292 μs | 0.259 μs | 73.08 μs |  1.00 |    0.00 |      - |      - |     305 B |        1.00 |
    |            |                  |          |          |          |          |       |         |        |        |           |             |
    | ImageSharp | FractionalResize | 34.94 μs | 0.150 μs | 0.125 μs | 34.92 μs |  0.46 |    0.00 | 1.7700 | 0.1221 |   30280 B |       99.28 |
    | SkiaSharp  | FractionalResize | 75.15 μs | 0.817 μs | 0.638 μs | 74.90 μs |  1.00 |    0.01 |      - |      - |     305 B |        1.00 |
    |            |                  |          |          |          |          |       |         |        |        |           |             |
    | ImageSharp | Affine           | 62.75 μs | 1.226 μs | 1.363 μs | 62.89 μs |  0.73 |    0.05 | 1.7090 | 0.1221 |   29801 B |      161.09 |
    | SkiaSharp  | Affine           | 86.17 μs | 2.006 μs | 5.914 μs | 82.25 μs |  1.00 |    0.10 |      - |      - |     185 B |        1.00 |
    |            |                  |          |          |          |          |       |         |        |        |           |             |
    | ImageSharp | Projective       | 57.46 μs | 1.003 μs | 0.889 μs | 57.02 μs |  0.59 |    0.01 | 1.7700 | 0.1221 |   29800 B |      161.08 |
    | SkiaSharp  | Projective       | 98.17 μs | 0.252 μs | 0.197 μs | 98.11 μs |  1.00 |    0.00 |      - |      - |     185 B |        1.00 |
    */
}
