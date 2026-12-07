// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers.Binary;
using System.Numerics;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using SixLabors.ImageSharp.Formats.Tiff.ColorConverters;
using SixLabors.ImageSharp.Formats.Tiff.Readers;
using SixLabors.ImageSharp.Formats.Tiff.Utils;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Benchmarks.Codecs.Tiff;

/// <summary>
/// Compares scalar and bulk TIFF integer row decoding for Rgba32 output.
/// </summary>
[Config(typeof(Config.Short))]
[DisassemblyDiagnoser(maxDepth: 5)]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class TiffIntegerColorConversion
{
    private const int Length = 1024;

    private readonly WhiteIsZero8TiffColor<Rgba32> white8Reader = new(Configuration.Default);
    private readonly TiffBitGrayscaleDecoder<Rgba32> gray4Reader = new(Configuration.Default, 4, whiteIsZero: false);
    private readonly TiffNibbleColorDecoder<Rgba32, TiffRgb444Source, TiffNibbleOperator> rgb444Reader = new(
        Configuration.Default,
        default,
        new TiffNibbleOperator(hasAlpha: false, associated: false));

    private readonly TiffNibbleColorDecoder<Rgba32, TiffRgba4444Source, TiffNibbleOperator> rgba4444Reader = new(
        Configuration.Default,
        default,
        new TiffNibbleOperator(hasAlpha: true, associated: false));

    private readonly TiffGrayL16Reader<Rgba32> white16BigReader = new(Configuration.Default, isBigEndian: true, whiteIsZero: true);
    private readonly TiffGrayL16Reader<Rgba32> white16LittleReader = new(Configuration.Default, isBigEndian: false, whiteIsZero: true);
    private readonly TiffGrayL16Reader<Rgba32> black16BigReader = new(Configuration.Default, isBigEndian: true, whiteIsZero: false);
    private readonly TiffRgba64BigEndianDecoder<Rgba32> rgba16BigReader = new(Configuration.Default, associated: false);
    private readonly TiffRgba64BigEndianDecoder<Rgba32> rgba16BigAssociatedReader = new(Configuration.Default, associated: true);
    private readonly TiffRgba64LittleEndianDecoder<Rgba32> rgba16LittleAssociatedReader = new(Configuration.Default, associated: true);

    private readonly Image<Rgba32> destination = new(Length, 1);
    private readonly byte[] grayBigInput = new byte[Length * 2];
    private readonly byte[] grayLittleInput = new byte[Length * 2];
    private readonly byte[] rgbaBigInput = new byte[Length * 8];
    private readonly byte[] rgbaLittleInput = new byte[Length * 8];

    /// <summary>
    /// Initializes equivalent byte-order variants outside the measured methods.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        // The fixed seed gives both byte orders the same 16-bit channel values for each method pair.
        Random random = new(42);

        for (int i = 0; i < Length; i++)
        {
            // Write the same channel values in both byte orders so each scalar and bulk pair decodes identical samples.
            ushort gray = (ushort)random.Next(ushort.MaxValue + 1);
            ushort red = (ushort)random.Next(ushort.MaxValue + 1);
            ushort green = (ushort)random.Next(ushort.MaxValue + 1);
            ushort blue = (ushort)random.Next(ushort.MaxValue + 1);
            ushort alpha = i == 0 ? (ushort)0 : (ushort)random.Next(ushort.MaxValue + 1);

            BinaryPrimitives.WriteUInt16BigEndian(this.grayBigInput.AsSpan(i * 2), gray);
            BinaryPrimitives.WriteUInt16LittleEndian(this.grayLittleInput.AsSpan(i * 2), gray);
            BinaryPrimitives.WriteUInt16BigEndian(this.rgbaBigInput.AsSpan(i * 8), red);
            BinaryPrimitives.WriteUInt16BigEndian(this.rgbaBigInput.AsSpan((i * 8) + 2), green);
            BinaryPrimitives.WriteUInt16BigEndian(this.rgbaBigInput.AsSpan((i * 8) + 4), blue);
            BinaryPrimitives.WriteUInt16BigEndian(this.rgbaBigInput.AsSpan((i * 8) + 6), alpha);
            BinaryPrimitives.WriteUInt16LittleEndian(this.rgbaLittleInput.AsSpan(i * 8), red);
            BinaryPrimitives.WriteUInt16LittleEndian(this.rgbaLittleInput.AsSpan((i * 8) + 2), green);
            BinaryPrimitives.WriteUInt16LittleEndian(this.rgbaLittleInput.AsSpan((i * 8) + 4), blue);
            BinaryPrimitives.WriteUInt16LittleEndian(this.rgbaLittleInput.AsSpan((i * 8) + 6), alpha);
        }
    }

    /// <summary>
    /// Releases the associated reader's conversion row and destination image after benchmarking.
    /// </summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        this.rgba16LittleAssociatedReader.Dispose();
        this.destination.Dispose();
    }

    /// <summary>
    /// Measures scalar eight-bit WhiteIsZero decoding.
    /// </summary>
    /// <returns>The final converted pixel.</returns>
    [Benchmark(Baseline = true)]
    [BenchmarkCategory("White8")]
    public Rgba32 White8Scalar()
    {
        Span<Rgba32> row = this.destination.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(0);

        for (int i = 0; i < Length; i++)
        {
            row[i] = Rgba32.FromL8(new L8((byte)(255 - this.grayBigInput[i])));
        }

        return row[^1];
    }

    /// <summary>
    /// Measures shared SIMD byte inversion and bulk pixel packing.
    /// </summary>
    /// <returns>The final converted pixel.</returns>
    [Benchmark]
    [BenchmarkCategory("White8")]
    public Rgba32 White8Bulk()
    {
        // Both methods use the same first 1024 source bytes; the remaining bytes belong to the 16-bit cases.
        this.white8Reader.Decode(this.grayBigInput, this.destination.Frames.RootFrame.PixelBuffer, 0, 0, Length, 1);
        return this.destination[Length - 1, 0];
    }

    /// <summary>
    /// Measures scalar four-bit grayscale decoding.
    /// </summary>
    /// <returns>The final converted pixel.</returns>
    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Gray4")]
    public Rgba32 Gray4Scalar()
    {
        Span<Rgba32> row = this.destination.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(0);
        BitReader reader = new(this.grayBigInput);

        for (int i = 0; i < Length; i++)
        {
            // Repeating a four-bit code in both nibbles gives its exact eight-bit gray intensity.
            row[i] = Rgba32.FromL8(new L8((byte)(reader.ReadBits(4) * 17)));
        }

        return row[^1];
    }

    /// <summary>
    /// Measures packed grayscale extraction and shared SIMD normalization.
    /// </summary>
    /// <returns>The final converted pixel.</returns>
    [Benchmark]
    [BenchmarkCategory("Gray4")]
    public Rgba32 Gray4Bulk()
    {
        this.gray4Reader.Decode(this.grayBigInput, this.destination.Frames.RootFrame.PixelBuffer, 0, 0, Length, 1);
        return this.destination[Length - 1, 0];
    }

    /// <summary>
    /// Measures scalar four-bit RGB decoding.
    /// </summary>
    /// <returns>The final converted pixel.</returns>
    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Rgb444")]
    public Rgba32 Rgb444Scalar()
    {
        Span<Rgba32> row = this.destination.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(0);
        BitReader reader = new(this.grayBigInput);

        for (int i = 0; i < Length; i++)
        {
            // TIFF stores R, G, and B nibbles in order. Normalize before the destination pixel packs the result.
            Vector4 value = new(reader.ReadBits(4) / 15F, reader.ReadBits(4) / 15F, reader.ReadBits(4) / 15F, 1F);
            row[i] = Rgba32.FromUnassociatedScaledVector4(value);
        }

        return row[^1];
    }

    /// <summary>
    /// Measures four-bit RGB decoding through the shared SIMD traversal.
    /// </summary>
    /// <returns>The final converted pixel.</returns>
    [Benchmark]
    [BenchmarkCategory("Rgb444")]
    public Rgba32 Rgb444Bulk()
    {
        this.rgb444Reader.Decode(this.grayBigInput, this.destination.Frames.RootFrame.PixelBuffer, 0, 0, Length, 1);
        return this.destination[Length - 1, 0];
    }

    /// <summary>
    /// Measures scalar four-bit straight RGBA decoding.
    /// </summary>
    /// <returns>The final converted pixel.</returns>
    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Rgba4444")]
    public Rgba32 Rgba4444Scalar()
    {
        Span<Rgba32> row = this.destination.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(0);
        BitReader reader = new(this.grayBigInput);

        for (int i = 0; i < Length; i++)
        {
            Vector4 value = new(reader.ReadBits(4) / 15F, reader.ReadBits(4) / 15F, reader.ReadBits(4) / 15F, reader.ReadBits(4) / 15F);
            row[i] = Rgba32.FromUnassociatedScaledVector4(value);
        }

        return row[^1];
    }

    /// <summary>
    /// Measures four-bit straight RGBA decoding through the shared SIMD traversal.
    /// </summary>
    /// <returns>The final converted pixel.</returns>
    [Benchmark]
    [BenchmarkCategory("Rgba4444")]
    public Rgba32 Rgba4444Bulk()
    {
        this.rgba4444Reader.Decode(this.grayBigInput, this.destination.Frames.RootFrame.PixelBuffer, 0, 0, Length, 1);
        return this.destination[Length - 1, 0];
    }

    /// <summary>
    /// Measures scalar big-endian white-is-zero 16-bit decoding.
    /// </summary>
    /// <returns>The final converted pixel.</returns>
    [Benchmark(Baseline = true)]
    [BenchmarkCategory("White16BigEndian")]
    public Rgba32 White16BigEndianScalar()
    {
        Span<Rgba32> row = this.destination.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(0);
        int offset = 0;

        for (int i = 0; i < Length; i++)
        {
            ushort intensity = (ushort)(ushort.MaxValue - BinaryPrimitives.ReadUInt16BigEndian(this.grayBigInput.AsSpan(offset, 2)));
            offset += 2;
            row[i] = Rgba32.FromL16(new L16(intensity));
        }

        return row[^1];
    }

    /// <summary>
    /// Measures bulk big-endian white-is-zero 16-bit decoding.
    /// </summary>
    /// <returns>The final converted pixel.</returns>
    [Benchmark]
    [BenchmarkCategory("White16BigEndian")]
    public Rgba32 White16BigEndianBulk()
    {
        this.white16BigReader.Decode(this.grayBigInput, this.destination.Frames.RootFrame.PixelBuffer, 0, 0, Length, 1);
        return this.destination[Length - 1, 0];
    }

    /// <summary>
    /// Measures scalar little-endian white-is-zero 16-bit decoding.
    /// </summary>
    /// <returns>The final converted pixel.</returns>
    [Benchmark(Baseline = true)]
    [BenchmarkCategory("White16LittleEndian")]
    public Rgba32 White16LittleEndianScalar()
    {
        Span<Rgba32> row = this.destination.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(0);
        int offset = 0;

        for (int i = 0; i < Length; i++)
        {
            ushort intensity = (ushort)(ushort.MaxValue - BinaryPrimitives.ReadUInt16LittleEndian(this.grayLittleInput.AsSpan(offset, 2)));
            offset += 2;
            row[i] = Rgba32.FromL16(new L16(intensity));
        }

        return row[^1];
    }

    /// <summary>
    /// Measures bulk little-endian white-is-zero 16-bit decoding.
    /// </summary>
    /// <returns>The final converted pixel.</returns>
    [Benchmark]
    [BenchmarkCategory("White16LittleEndian")]
    public Rgba32 White16LittleEndianBulk()
    {
        this.white16LittleReader.Decode(this.grayLittleInput, this.destination.Frames.RootFrame.PixelBuffer, 0, 0, Length, 1);
        return this.destination[Length - 1, 0];
    }

    /// <summary>
    /// Measures scalar big-endian black-is-zero 16-bit decoding.
    /// </summary>
    /// <returns>The final converted pixel.</returns>
    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Black16BigEndian")]
    public Rgba32 Black16BigEndianScalar()
    {
        Span<Rgba32> row = this.destination.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(0);
        int offset = 0;

        for (int i = 0; i < Length; i++)
        {
            ushort intensity = BinaryPrimitives.ReadUInt16BigEndian(this.grayBigInput.AsSpan(offset, 2));
            offset += 2;
            row[i] = Rgba32.FromL16(new L16(intensity));
        }

        return row[^1];
    }

    /// <summary>
    /// Measures bulk big-endian black-is-zero 16-bit decoding.
    /// </summary>
    /// <returns>The final converted pixel.</returns>
    [Benchmark]
    [BenchmarkCategory("Black16BigEndian")]
    public Rgba32 Black16BigEndianBulk()
    {
        this.black16BigReader.Decode(this.grayBigInput, this.destination.Frames.RootFrame.PixelBuffer, 0, 0, Length, 1);
        return this.destination[Length - 1, 0];
    }

    /// <summary>
    /// Measures scalar big-endian straight-alpha RGBA decoding with 16 bits per channel.
    /// </summary>
    /// <returns>The final converted pixel.</returns>
    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Rgba16BigEndianStraight")]
    public Rgba32 Rgba16BigEndianStraightScalar()
    {
        Span<Rgba32> row = this.destination.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(0);

        for (int i = 0; i < Length; i++)
        {
            int offset = i * 8;
            ushort r = BinaryPrimitives.ReadUInt16BigEndian(this.rgbaBigInput.AsSpan(offset, 2));
            ushort g = BinaryPrimitives.ReadUInt16BigEndian(this.rgbaBigInput.AsSpan(offset + 2, 2));
            ushort b = BinaryPrimitives.ReadUInt16BigEndian(this.rgbaBigInput.AsSpan(offset + 4, 2));
            ushort a = BinaryPrimitives.ReadUInt16BigEndian(this.rgbaBigInput.AsSpan(offset + 6, 2));
            row[i] = Rgba32.FromRgba64(new Rgba64(r, g, b, a));
        }

        return row[^1];
    }

    /// <summary>
    /// Measures bulk big-endian straight-alpha RGBA decoding with 16 bits per channel.
    /// </summary>
    /// <returns>The final converted pixel.</returns>
    [Benchmark]
    [BenchmarkCategory("Rgba16BigEndianStraight")]
    public Rgba32 Rgba16BigEndianStraightBulk()
    {
        this.rgba16BigReader.Decode(this.rgbaBigInput, this.destination.Frames.RootFrame.PixelBuffer, 0, 0, Length, 1);
        return this.destination[Length - 1, 0];
    }

    /// <summary>
    /// Measures scalar big-endian associated-alpha RGBA decoding with 16 bits per channel.
    /// </summary>
    /// <returns>The final converted pixel.</returns>
    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Rgba16BigEndianAssociated")]
    public Rgba32 Rgba16BigEndianAssociatedScalar()
    {
        Span<Rgba32> row = this.destination.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(0);

        for (int i = 0; i < Length; i++)
        {
            int offset = i * 8;
            ushort r = BinaryPrimitives.ReadUInt16BigEndian(this.rgbaBigInput.AsSpan(offset, 2));
            ushort g = BinaryPrimitives.ReadUInt16BigEndian(this.rgbaBigInput.AsSpan(offset + 2, 2));
            ushort b = BinaryPrimitives.ReadUInt16BigEndian(this.rgbaBigInput.AsSpan(offset + 4, 2));
            ushort a = BinaryPrimitives.ReadUInt16BigEndian(this.rgbaBigInput.AsSpan(offset + 6, 2));
            row[i] = TiffUtilities.ColorFromRgba64Premultiplied<Rgba32>(r, g, b, a);
        }

        return row[^1];
    }

    /// <summary>
    /// Measures bulk big-endian associated-alpha RGBA decoding with 16 bits per channel.
    /// </summary>
    /// <returns>The final converted pixel.</returns>
    [Benchmark]
    [BenchmarkCategory("Rgba16BigEndianAssociated")]
    public Rgba32 Rgba16BigEndianAssociatedBulk()
    {
        this.rgba16BigAssociatedReader.Decode(this.rgbaBigInput, this.destination.Frames.RootFrame.PixelBuffer, 0, 0, Length, 1);
        return this.destination[Length - 1, 0];
    }

    /// <summary>
    /// Measures scalar little-endian associated-alpha RGBA decoding with 16 bits per channel.
    /// </summary>
    /// <returns>The final converted pixel.</returns>
    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Rgba16LittleEndianAssociated")]
    public Rgba32 Rgba16LittleEndianAssociatedScalar()
    {
        Span<Rgba32> row = this.destination.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(0);

        for (int i = 0; i < Length; i++)
        {
            int offset = i * 8;
            ushort r = BinaryPrimitives.ReadUInt16LittleEndian(this.rgbaLittleInput.AsSpan(offset, 2));
            ushort g = BinaryPrimitives.ReadUInt16LittleEndian(this.rgbaLittleInput.AsSpan(offset + 2, 2));
            ushort b = BinaryPrimitives.ReadUInt16LittleEndian(this.rgbaLittleInput.AsSpan(offset + 4, 2));
            ushort a = BinaryPrimitives.ReadUInt16LittleEndian(this.rgbaLittleInput.AsSpan(offset + 6, 2));

            // The little-endian bulk decoder retains RGB when alpha is zero; the TIFF utility would clear it.
            row[i] = Rgba32.FromAssociatedScaledVector4(new Rgba64(r, g, b, a).ToScaledVector4());
        }

        return row[^1];
    }

    /// <summary>
    /// Measures bulk little-endian associated-alpha RGBA decoding with 16 bits per channel.
    /// </summary>
    /// <returns>The final converted pixel.</returns>
    [Benchmark]
    [BenchmarkCategory("Rgba16LittleEndianAssociated")]
    public Rgba32 Rgba16LittleEndianAssociatedBulk()
    {
        this.rgba16LittleAssociatedReader.Decode(this.rgbaLittleInput, this.destination.Frames.RootFrame.PixelBuffer, 0, 0, Length, 1);
        return this.destination[Length - 1, 0];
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

| Method                             | Categories                   | Mean       | Error        | StdDev    | Ratio | RatioSD | Code Size | Allocated | Alloc Ratio |
|----------------------------------- |----------------------------- |-----------:|-------------:|----------:|------:|--------:|----------:|----------:|------------:|
| Black16BigEndianScalar             | Black16BigEndian             | 1,017.4 ns |     76.92 ns |   4.22 ns |  1.00 |    0.01 |   1,107 B |         - |          NA |
| Black16BigEndianBulk               | Black16BigEndian             |   291.6 ns |     14.49 ns |   0.79 ns |  0.29 |    0.00 |   8,659 B |         - |          NA |
|                                    |                              |            |              |           |       |         |           |           |             |
| Gray4Scalar                        | Gray4                        | 2,395.7 ns |  7,005.43 ns | 383.99 ns |  1.02 |    0.21 |   1,612 B |         - |          NA |
| Gray4Bulk                          | Gray4                        | 1,310.8 ns |    267.76 ns |  14.68 ns |  0.56 |    0.09 |  10,413 B |         - |          NA |
|                                    |                              |            |              |           |       |         |           |           |             |
| Rgb444Scalar                       | Rgb444                       | 6,380.1 ns |  3,703.65 ns | 203.01 ns |  1.00 |    0.04 |   2,803 B |         - |          NA |
| Rgb444Bulk                         | Rgb444                       | 1,648.9 ns |  1,006.45 ns |  55.17 ns |  0.26 |    0.01 |   7,409 B |         - |          NA |
|                                    |                              |            |              |           |       |         |           |           |             |
| Rgba16BigEndianAssociatedScalar    | Rgba16BigEndianAssociated    | 4,055.7 ns |    557.12 ns |  30.54 ns |  1.00 |    0.01 |   1,626 B |         - |          NA |
| Rgba16BigEndianAssociatedBulk      | Rgba16BigEndianAssociated    | 1,961.4 ns |  3,491.75 ns | 191.39 ns |  0.48 |    0.04 |   9,107 B |         - |          NA |
|                                    |                              |            |              |           |       |         |           |           |             |
| Rgba16BigEndianStraightScalar      | Rgba16BigEndianStraight      | 2,518.0 ns |    275.89 ns |  15.12 ns |  1.00 |    0.01 |   1,585 B |         - |          NA |
| Rgba16BigEndianStraightBulk        | Rgba16BigEndianStraight      |   477.2 ns |    146.59 ns |   8.04 ns |  0.19 |    0.00 |   8,240 B |         - |          NA |
|                                    |                              |            |              |           |       |         |           |           |             |
| Rgba16LittleEndianAssociatedScalar | Rgba16LittleEndianAssociated | 3,983.3 ns |  1,627.69 ns |  89.22 ns |  1.00 |    0.03 |   1,900 B |         - |          NA |
| Rgba16LittleEndianAssociatedBulk   | Rgba16LittleEndianAssociated |   761.8 ns |    218.80 ns |  11.99 ns |  0.19 |    0.00 |   7,839 B |         - |          NA |
|                                    |                              |            |              |           |       |         |           |           |             |
| Rgba4444Scalar                     | Rgba4444                     | 8,165.3 ns | 10,739.09 ns | 588.65 ns |  1.00 |    0.09 |   3,278 B |         - |          NA |
| Rgba4444Bulk                       | Rgba4444                     |   697.8 ns |    262.55 ns |  14.39 ns |  0.09 |    0.01 |   6,238 B |         - |          NA |
|                                    |                              |            |              |           |       |         |           |           |             |
| White16BigEndianScalar             | White16BigEndian             | 1,199.0 ns |    194.11 ns |  10.64 ns |  1.00 |    0.01 |   1,118 B |         - |          NA |
| White16BigEndianBulk               | White16BigEndian             |   299.5 ns |     10.92 ns |   0.60 ns |  0.25 |    0.00 |   8,664 B |         - |          NA |
|                                    |                              |            |              |           |       |         |           |           |             |
| White16LittleEndianScalar          | White16LittleEndian          | 1,018.4 ns |     92.02 ns |   5.04 ns |  1.00 |    0.01 |   1,113 B |         - |          NA |
| White16LittleEndianBulk            | White16LittleEndian          |   324.3 ns |     27.20 ns |   1.49 ns |  0.32 |    0.00 |   8,996 B |         - |          NA |
|                                    |                              |            |              |           |       |         |           |           |             |
| White8Scalar                       | White8                       |   581.3 ns |     60.39 ns |   3.31 ns |  1.00 |    0.01 |   1,129 B |         - |          NA |
| White8Bulk                         | White8                       |   144.9 ns |     14.16 ns |   0.78 ns |  0.25 |    0.00 |   1,255 B |         - |          NA |
*/
