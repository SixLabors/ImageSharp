// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using SixLabors.ImageSharp.Formats.Tiff.ColorConverters;
using SixLabors.ImageSharp.Formats.Tiff.Readers;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Benchmarks.Codecs.Tiff;

/// <summary>
/// Compares scalar and bulk decoding of 16-bit RGB and RGBA planes.
/// </summary>
[Config(typeof(Config.Short))]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class TiffPlanar16ColorConversion
{
    private const int Length = 1024;

    private TiffRgb48PlanarDecoder<RgbaVector> rgbReader;
    private TiffRgba64PlanarDecoder<RgbaVector> rgbaReader;
    private TiffRgba64PlanarDecoder<RgbaVector> associatedReader;

    private readonly Image<RgbaVector> rgbDestination = new(Length, 1);
    private readonly Image<RgbaVector> rgbaDestination = new(Length, 1);
    private IMemoryOwner<byte>[] rgbPlanes = [];
    private IMemoryOwner<byte>[] rgbaPlanes = [];

    /// <summary>
    /// Gets or sets whether component words use big-endian byte order.
    /// </summary>
    [Params(false, true)]
    public bool IsBigEndian { get; set; }

    /// <summary>
    /// Initializes identical encoded plane bytes outside the measured methods.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        bool reverseEndianness = this.IsBigEndian == BitConverter.IsLittleEndian;
        this.rgbReader = new(Configuration.Default, this.IsBigEndian);
        this.rgbaReader = new(Configuration.Default, this.IsBigEndian, associated: false);
        this.associatedReader = new(Configuration.Default, this.IsBigEndian, associated: true);
        this.rgbPlanes = new IMemoryOwner<byte>[3];
        this.rgbaPlanes = new IMemoryOwner<byte>[4];
        Random random = new(42);

        for (int channel = 0; channel < this.rgbaPlanes.Length; channel++)
        {
            IMemoryOwner<byte> plane = Configuration.Default.MemoryAllocator.Allocate<byte>(Length * sizeof(ushort));
            this.rgbaPlanes[channel] = plane;
            if (channel < this.rgbPlanes.Length)
            {
                this.rgbPlanes[channel] = plane;
            }

            // Both byte orders contain the same ushort codes. Only their stored byte order differs.
            random.NextBytes(plane.GetSpan());

            if (reverseEndianness)
            {
                Span<ushort> words = MemoryMarshal.Cast<byte, ushort>(plane.GetSpan());
                BinaryPrimitives.ReverseEndianness(words, words);
            }
        }
    }

    /// <summary>
    /// Releases the benchmark planes and destinations.
    /// </summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        foreach (IMemoryOwner<byte> plane in this.rgbaPlanes)
        {
            plane.Dispose();
        }

        this.rgbDestination.Dispose();
        this.rgbaDestination.Dispose();
    }

    /// <summary>
    /// Measures scalar decoding and packing of 16-bit RGB planes.
    /// </summary>
    /// <returns>The last converted pixel.</returns>
    [Benchmark(Baseline = true)]
    [BenchmarkCategory("RGB16")]
    public RgbaVector RgbScalar()
    {
        ReadOnlySpan<ushort> red = MemoryMarshal.Cast<byte, ushort>(this.rgbPlanes[0].GetSpan());
        ReadOnlySpan<ushort> green = MemoryMarshal.Cast<byte, ushort>(this.rgbPlanes[1].GetSpan());
        ReadOnlySpan<ushort> blue = MemoryMarshal.Cast<byte, ushort>(this.rgbPlanes[2].GetSpan());
        Span<RgbaVector> row = this.rgbDestination.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(0);

        // Select byte order once per row so the scalar baseline measures pixel conversion without a reader call per pixel.
        if (this.IsBigEndian == BitConverter.IsLittleEndian)
        {
            for (int x = 0; x < Length; x++)
            {
                row[x] = RgbaVector.FromRgb48(
                    new Rgb48(
                        BinaryPrimitives.ReverseEndianness(red[x]),
                        BinaryPrimitives.ReverseEndianness(green[x]),
                        BinaryPrimitives.ReverseEndianness(blue[x])));
            }
        }
        else
        {
            for (int x = 0; x < Length; x++)
            {
                row[x] = RgbaVector.FromRgb48(new Rgb48(red[x], green[x], blue[x]));
            }
        }

        return row[^1];
    }

    /// <summary>
    /// Measures bulk decoding and packing of 16-bit RGB planes.
    /// </summary>
    /// <returns>The last converted pixel.</returns>
    [Benchmark]
    [BenchmarkCategory("RGB16")]
    public RgbaVector RgbBulk()
    {
        this.rgbReader.Decode(this.rgbPlanes, this.rgbDestination.Frames.RootFrame.PixelBuffer, 0, 0, Length, 1);
        return this.rgbDestination[Length - 1, 0];
    }

    /// <summary>
    /// Measures scalar decoding and packing of 16-bit RGBA planes.
    /// </summary>
    /// <returns>The last converted pixel.</returns>
    [Benchmark(Baseline = true)]
    [BenchmarkCategory("RGBA16")]
    public RgbaVector RgbaScalar()
    {
        ReadOnlySpan<ushort> red = MemoryMarshal.Cast<byte, ushort>(this.rgbaPlanes[0].GetSpan());
        ReadOnlySpan<ushort> green = MemoryMarshal.Cast<byte, ushort>(this.rgbaPlanes[1].GetSpan());
        ReadOnlySpan<ushort> blue = MemoryMarshal.Cast<byte, ushort>(this.rgbaPlanes[2].GetSpan());
        ReadOnlySpan<ushort> alpha = MemoryMarshal.Cast<byte, ushort>(this.rgbaPlanes[3].GetSpan());
        Span<RgbaVector> row = this.rgbaDestination.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(0);

        // Select byte order once per row so the scalar baseline measures pixel conversion without a reader call per pixel.
        if (this.IsBigEndian == BitConverter.IsLittleEndian)
        {
            for (int x = 0; x < Length; x++)
            {
                row[x] = RgbaVector.FromRgba64(
                    new Rgba64(
                        BinaryPrimitives.ReverseEndianness(red[x]),
                        BinaryPrimitives.ReverseEndianness(green[x]),
                        BinaryPrimitives.ReverseEndianness(blue[x]),
                        BinaryPrimitives.ReverseEndianness(alpha[x])));
            }
        }
        else
        {
            for (int x = 0; x < Length; x++)
            {
                row[x] = RgbaVector.FromRgba64(new Rgba64(red[x], green[x], blue[x], alpha[x]));
            }
        }

        return row[^1];
    }

    /// <summary>
    /// Measures bulk decoding and packing of 16-bit RGBA planes.
    /// </summary>
    /// <returns>The last converted pixel.</returns>
    [Benchmark]
    [BenchmarkCategory("RGBA16")]
    public RgbaVector RgbaBulk()
    {
        this.rgbaReader.Decode(this.rgbaPlanes, this.rgbaDestination.Frames.RootFrame.PixelBuffer, 0, 0, Length, 1);
        return this.rgbaDestination[Length - 1, 0];
    }

    /// <summary>
    /// Measures scalar decoding and unassociation of sixteen-bit RGBA planes.
    /// </summary>
    /// <returns>The last converted pixel.</returns>
    [Benchmark(Baseline = true)]
    [BenchmarkCategory("RGBA16Associated")]
    public RgbaVector RgbaAssociatedScalar()
    {
        ReadOnlySpan<ushort> red = MemoryMarshal.Cast<byte, ushort>(this.rgbaPlanes[0].GetSpan());
        ReadOnlySpan<ushort> green = MemoryMarshal.Cast<byte, ushort>(this.rgbaPlanes[1].GetSpan());
        ReadOnlySpan<ushort> blue = MemoryMarshal.Cast<byte, ushort>(this.rgbaPlanes[2].GetSpan());
        ReadOnlySpan<ushort> alpha = MemoryMarshal.Cast<byte, ushort>(this.rgbaPlanes[3].GetSpan());
        Span<RgbaVector> row = this.rgbaDestination.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(0);
        TiffRgba64PlanarOperator colorOperator = default;

        // Select byte order once per row so the scalar baseline measures pixel conversion without a reader call per pixel.
        if (this.IsBigEndian == BitConverter.IsLittleEndian)
        {
            for (int x = 0; x < Length; x++)
            {
                ushort r = BinaryPrimitives.ReverseEndianness(red[x]);
                ushort g = BinaryPrimitives.ReverseEndianness(green[x]);
                ushort b = BinaryPrimitives.ReverseEndianness(blue[x]);
                ushort a = BinaryPrimitives.ReverseEndianness(alpha[x]);
                colorOperator.Convert(ref r, ref g, ref b, ref a);
                row[x] = RgbaVector.FromAssociatedScaledVector4(new Rgba64(r, g, b, a).ToScaledVector4());
            }
        }
        else
        {
            for (int x = 0; x < Length; x++)
            {
                ushort r = red[x];
                ushort g = green[x];
                ushort b = blue[x];
                ushort a = alpha[x];
                colorOperator.Convert(ref r, ref g, ref b, ref a);
                row[x] = RgbaVector.FromAssociatedScaledVector4(new Rgba64(r, g, b, a).ToScaledVector4());
            }
        }

        return row[^1];
    }

    /// <summary>
    /// Measures the same associated sixteen-bit planes through the TIFF bulk reader.
    /// </summary>
    /// <returns>The last converted pixel.</returns>
    [Benchmark]
    [BenchmarkCategory("RGBA16Associated")]
    public RgbaVector RgbaAssociatedBulk()
    {
        this.associatedReader.Decode(this.rgbaPlanes, this.rgbaDestination.Frames.RootFrame.PixelBuffer, 0, 0, Length, 1);
        return this.rgbaDestination[Length - 1, 0];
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

| Method               | Categories       | IsBigEndian | Mean       | Error       | StdDev    | Ratio | RatioSD | Allocated | Alloc Ratio |
|--------------------- |----------------- |------------ |-----------:|------------:|----------:|------:|--------:|----------:|------------:|
| RgbScalar            | RGB16            | False       | 1,665.7 ns |   419.81 ns |  23.01 ns |  1.00 |    0.02 |         - |          NA |
| RgbBulk              | RGB16            | False       |   689.0 ns | 1,315.45 ns |  72.10 ns |  0.41 |    0.04 |         - |          NA |
|                      |                  |             |            |             |           |       |         |           |             |
| RgbScalar            | RGB16            | True        | 1,656.4 ns |   100.31 ns |   5.50 ns |  1.00 |    0.00 |         - |          NA |
| RgbBulk              | RGB16            | True        |   563.8 ns |    49.05 ns |   2.69 ns |  0.34 |    0.00 |         - |          NA |
|                      |                  |             |            |             |           |       |         |           |             |
| RgbaScalar           | RGBA16           | False       | 1,192.5 ns | 2,444.61 ns | 134.00 ns |  1.01 |    0.13 |         - |          NA |
| RgbaBulk             | RGBA16           | False       |   579.0 ns | 1,480.84 ns |  81.17 ns |  0.49 |    0.07 |         - |          NA |
|                      |                  |             |            |             |           |       |         |           |             |
| RgbaScalar           | RGBA16           | True        | 1,255.9 ns |   447.90 ns |  24.55 ns |  1.00 |    0.02 |         - |          NA |
| RgbaBulk             | RGBA16           | True        |   658.4 ns |   953.85 ns |  52.28 ns |  0.52 |    0.04 |         - |          NA |
|                      |                  |             |            |             |           |       |         |           |             |
| RgbaAssociatedScalar | RGBA16Associated | False       | 2,160.3 ns |   198.84 ns |  10.90 ns |  1.00 |    0.01 |         - |          NA |
| RgbaAssociatedBulk   | RGBA16Associated | False       | 1,049.8 ns |   234.99 ns |  12.88 ns |  0.49 |    0.01 |         - |          NA |
|                      |                  |             |            |             |           |       |         |           |             |
| RgbaAssociatedScalar | RGBA16Associated | True        | 2,199.4 ns |   299.26 ns |  16.40 ns |  1.00 |    0.01 |         - |          NA |
| RgbaAssociatedBulk   | RGBA16Associated | True        |   997.1 ns |   525.41 ns |  28.80 ns |  0.45 |    0.01 |         - |          NA |
*/
