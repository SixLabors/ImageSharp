// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Benchmarks.General.PixelConversion;

/// <summary>
/// Measures every optimized conversion between the six byte-packed RGB and RGBA pixel layouts.
/// </summary>
[Config(typeof(Config.Short))]
public class PackedPixelConversion
{
    private byte[] source3;
    private byte[] source4;
    private byte[] destination3;
    private byte[] destination4;

    /// <summary>
    /// Gets or sets the number of pixels converted by each invocation.
    /// </summary>
    [Params(7, 256, 4096)]
    public int Count { get; set; }

    /// <summary>
    /// Creates deterministic source buffers and correctly sized destination buffers.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        this.source3 = new byte[this.Count * 3];
        this.source4 = new byte[this.Count * 4];
        this.destination3 = new byte[this.Count * 3];
        this.destination4 = new byte[this.Count * 4];

        // Non-repeating channel values prevent the JIT or hardware from benefiting from
        // zero-filled inputs while keeping both benchmark revisions byte-for-byte identical.
        new Random(42).NextBytes(this.source3);
        new Random(42).NextBytes(this.source4);
    }

    /// <summary>
    /// Converts RGBA pixels to ARGB pixels.
    /// </summary>
    [Benchmark]
    public void Rgba32ToArgb32() => Convert<Rgba32, Argb32>(this.source4, this.destination4);

    /// <summary>
    /// Converts RGBA pixels to ABGR pixels.
    /// </summary>
    [Benchmark]
    public void Rgba32ToAbgr32() => Convert<Rgba32, Abgr32>(this.source4, this.destination4);

    /// <summary>
    /// Converts RGBA pixels to BGRA pixels.
    /// </summary>
    [Benchmark]
    public void Rgba32ToBgra32() => Convert<Rgba32, Bgra32>(this.source4, this.destination4);

    /// <summary>
    /// Converts RGBA pixels to RGB pixels.
    /// </summary>
    [Benchmark]
    public void Rgba32ToRgb24() => Convert<Rgba32, Rgb24>(this.source4, this.destination3);

    /// <summary>
    /// Converts RGBA pixels to BGR pixels.
    /// </summary>
    [Benchmark]
    public void Rgba32ToBgr24() => Convert<Rgba32, Bgr24>(this.source4, this.destination3);

    /// <summary>
    /// Converts ARGB pixels to RGBA pixels.
    /// </summary>
    [Benchmark]
    public void Argb32ToRgba32() => Convert<Argb32, Rgba32>(this.source4, this.destination4);

    /// <summary>
    /// Converts ARGB pixels to ABGR pixels.
    /// </summary>
    [Benchmark]
    public void Argb32ToAbgr32() => Convert<Argb32, Abgr32>(this.source4, this.destination4);

    /// <summary>
    /// Converts ARGB pixels to BGRA pixels.
    /// </summary>
    [Benchmark]
    public void Argb32ToBgra32() => Convert<Argb32, Bgra32>(this.source4, this.destination4);

    /// <summary>
    /// Converts ARGB pixels to RGB pixels.
    /// </summary>
    [Benchmark]
    public void Argb32ToRgb24() => Convert<Argb32, Rgb24>(this.source4, this.destination3);

    /// <summary>
    /// Converts ARGB pixels to BGR pixels.
    /// </summary>
    [Benchmark]
    public void Argb32ToBgr24() => Convert<Argb32, Bgr24>(this.source4, this.destination3);

    /// <summary>
    /// Converts ABGR pixels to RGBA pixels.
    /// </summary>
    [Benchmark]
    public void Abgr32ToRgba32() => Convert<Abgr32, Rgba32>(this.source4, this.destination4);

    /// <summary>
    /// Converts ABGR pixels to ARGB pixels.
    /// </summary>
    [Benchmark]
    public void Abgr32ToArgb32() => Convert<Abgr32, Argb32>(this.source4, this.destination4);

    /// <summary>
    /// Converts ABGR pixels to BGRA pixels.
    /// </summary>
    [Benchmark]
    public void Abgr32ToBgra32() => Convert<Abgr32, Bgra32>(this.source4, this.destination4);

    /// <summary>
    /// Converts ABGR pixels to RGB pixels.
    /// </summary>
    [Benchmark]
    public void Abgr32ToRgb24() => Convert<Abgr32, Rgb24>(this.source4, this.destination3);

    /// <summary>
    /// Converts ABGR pixels to BGR pixels.
    /// </summary>
    [Benchmark]
    public void Abgr32ToBgr24() => Convert<Abgr32, Bgr24>(this.source4, this.destination3);

    /// <summary>
    /// Converts BGRA pixels to RGBA pixels.
    /// </summary>
    [Benchmark]
    public void Bgra32ToRgba32() => Convert<Bgra32, Rgba32>(this.source4, this.destination4);

    /// <summary>
    /// Converts BGRA pixels to ARGB pixels.
    /// </summary>
    [Benchmark]
    public void Bgra32ToArgb32() => Convert<Bgra32, Argb32>(this.source4, this.destination4);

    /// <summary>
    /// Converts BGRA pixels to ABGR pixels.
    /// </summary>
    [Benchmark]
    public void Bgra32ToAbgr32() => Convert<Bgra32, Abgr32>(this.source4, this.destination4);

    /// <summary>
    /// Converts BGRA pixels to RGB pixels.
    /// </summary>
    [Benchmark]
    public void Bgra32ToRgb24() => Convert<Bgra32, Rgb24>(this.source4, this.destination3);

    /// <summary>
    /// Converts BGRA pixels to BGR pixels.
    /// </summary>
    [Benchmark]
    public void Bgra32ToBgr24() => Convert<Bgra32, Bgr24>(this.source4, this.destination3);

    /// <summary>
    /// Converts RGB pixels to RGBA pixels.
    /// </summary>
    [Benchmark]
    public void Rgb24ToRgba32() => Convert<Rgb24, Rgba32>(this.source3, this.destination4);

    /// <summary>
    /// Converts RGB pixels to ARGB pixels.
    /// </summary>
    [Benchmark]
    public void Rgb24ToArgb32() => Convert<Rgb24, Argb32>(this.source3, this.destination4);

    /// <summary>
    /// Converts RGB pixels to ABGR pixels.
    /// </summary>
    [Benchmark]
    public void Rgb24ToAbgr32() => Convert<Rgb24, Abgr32>(this.source3, this.destination4);

    /// <summary>
    /// Converts RGB pixels to BGRA pixels.
    /// </summary>
    [Benchmark]
    public void Rgb24ToBgra32() => Convert<Rgb24, Bgra32>(this.source3, this.destination4);

    /// <summary>
    /// Converts RGB pixels to BGR pixels.
    /// </summary>
    [Benchmark]
    public void Rgb24ToBgr24() => Convert<Rgb24, Bgr24>(this.source3, this.destination3);

    /// <summary>
    /// Converts BGR pixels to RGBA pixels.
    /// </summary>
    [Benchmark]
    public void Bgr24ToRgba32() => Convert<Bgr24, Rgba32>(this.source3, this.destination4);

    /// <summary>
    /// Converts BGR pixels to ARGB pixels.
    /// </summary>
    [Benchmark]
    public void Bgr24ToArgb32() => Convert<Bgr24, Argb32>(this.source3, this.destination4);

    /// <summary>
    /// Converts BGR pixels to ABGR pixels.
    /// </summary>
    [Benchmark]
    public void Bgr24ToAbgr32() => Convert<Bgr24, Abgr32>(this.source3, this.destination4);

    /// <summary>
    /// Converts BGR pixels to BGRA pixels.
    /// </summary>
    [Benchmark]
    public void Bgr24ToBgra32() => Convert<Bgr24, Bgra32>(this.source3, this.destination4);

    /// <summary>
    /// Converts BGR pixels to RGB pixels.
    /// </summary>
    [Benchmark]
    public void Bgr24ToRgb24() => Convert<Bgr24, Rgb24>(this.source3, this.destination3);

    /// <summary>
    /// Converts a full buffer of packed source pixels to the destination layout.
    /// </summary>
    /// <typeparam name="TSource">The source format.</typeparam>
    /// <typeparam name="TDestination">The destination format.</typeparam>
    /// <param name="source">The source bytes.</param>
    /// <param name="destination">The destination bytes.</param>
    private static void Convert<TSource, TDestination>(ReadOnlySpan<byte> source, Span<byte> destination)
        where TSource : unmanaged, IPixel<TSource>
        where TDestination : unmanaged, IPixel<TDestination>
        => PixelOperations<TSource>.Instance.To(
            Configuration.Default,
            MemoryMarshal.Cast<byte, TSource>(source),
            MemoryMarshal.Cast<byte, TDestination>(destination));
}

/* Results 17.12.2026
BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10253)
AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 11.0.101
  [Host]     : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4
  Job-QJIJER : .NET 10.0.16 (10.0.16, 10.0.1626.57010), X64 RyuJIT x86-64-v4

Arguments=/p:DebugType=portable  IterationCount=5  IterationTime=150ms
LaunchCount=1  WarmupCount=3

| Method         | Count | Mean       | Error      | StdDev    | Allocated |
|--------------- |------ |-----------:|-----------:|----------:|----------:|
| Rgba32ToBgra32 | 7     |   4.757 ns |  2.0226 ns | 0.3130 ns |         - |
| Rgba32ToRgb24  | 7     |   6.948 ns |  2.8075 ns | 0.7291 ns |         - |
| Rgb24ToRgba32  | 7     |   4.786 ns |  0.8641 ns | 0.2244 ns |         - |
| Rgb24ToBgr24   | 7     |   6.765 ns |  0.9181 ns | 0.2384 ns |         - |
| Rgba32ToBgra32 | 256   |  11.246 ns |  1.1181 ns | 0.2904 ns |         - |
| Rgba32ToRgb24  | 256   |   9.097 ns |  0.3256 ns | 0.0846 ns |         - |
| Rgb24ToRgba32  | 256   |  12.257 ns |  0.8258 ns | 0.2144 ns |         - |
| Rgb24ToBgr24   | 256   |  11.442 ns |  0.8620 ns | 0.2239 ns |         - |
| Rgba32ToBgra32 | 4096  | 110.667 ns |  4.1905 ns | 1.0882 ns |         - |
| Rgba32ToRgb24  | 4096  |  78.042 ns |  4.4452 ns | 1.1544 ns |         - |
| Rgb24ToRgba32  | 4096  | 109.082 ns | 16.8694 ns | 4.3809 ns |         - |
| Rgb24ToBgr24   | 4096  | 120.533 ns | 18.8233 ns | 4.8884 ns |         - |
*/
