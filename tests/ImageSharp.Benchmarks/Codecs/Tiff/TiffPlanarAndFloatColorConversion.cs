// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using BenchmarkDotNet.Attributes;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Formats.Tiff.ColorConverters;
using SixLabors.ImageSharp.Formats.Tiff.Readers;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Benchmarks.Codecs.Tiff;

/// <summary>
/// Compares scalar and bulk conversion for planar high-depth, planar Lab, and floating-point TIFF layouts.
/// </summary>
[Config(typeof(Config.Short))]
public class TiffPlanarAndFloatColorConversion
{
    private const int Length = 1024;
    private const float Scale24 = 1F / 0xFFFFFF;
    private const float Scale32 = 1F / uint.MaxValue;

    private readonly Image<RgbaVector> destination = new(Length, 1);
    private readonly ColorProfileConverter scalarConverter = new();
    private IMemoryOwner<byte>[] planes = [];
    private byte[] packed = [];
    private bool isPacked;
    private TiffBaseColorDecoder<RgbaVector> packedDecoder;
    private TiffBasePlanarColorDecoder<RgbaVector> planarDecoder;

    /// <summary>
    /// Identifies the stored component layout and alpha representation.
    /// </summary>
    public enum SampleLayout
    {
        /// <summary>
        /// Packed floating-point RGB samples.
        /// </summary>
        FloatRgb32,

        /// <summary>
        /// Packed straight floating-point RGBA samples.
        /// </summary>
        FloatRgba32,

        /// <summary>
        /// Packed associated floating-point RGBA samples.
        /// </summary>
        FloatRgba32Associated,

        /// <summary>
        /// Separate RGB planes with 24-bit unsigned samples.
        /// </summary>
        PlanarRgb24,

        /// <summary>
        /// Separate straight RGBA planes with 24-bit unsigned samples.
        /// </summary>
        PlanarRgba24,

        /// <summary>
        /// Separate associated RGBA planes with 24-bit unsigned samples.
        /// </summary>
        PlanarRgba24Associated,

        /// <summary>
        /// Separate RGB planes with 32-bit unsigned samples.
        /// </summary>
        PlanarRgb32,

        /// <summary>
        /// Separate straight RGBA planes with 32-bit unsigned samples.
        /// </summary>
        PlanarRgba32,

        /// <summary>
        /// Separate associated RGBA planes with 32-bit unsigned samples.
        /// </summary>
        PlanarRgba32Associated,

        /// <summary>
        /// Separate lightness and signed chroma planes with eight-bit samples.
        /// </summary>
        PlanarLab8,

        /// <summary>
        /// Separate lightness and signed chroma planes with sixteen-bit samples.
        /// </summary>
        PlanarLab16,
    }

    /// <summary>
    /// Gets or sets the TIFF component layout.
    /// </summary>
    [ParamsAllValues]
    public SampleLayout Layout { get; set; }

    /// <summary>
    /// Prepares equivalent big-endian component data and configures the actual TIFF reader outside measurement.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        this.isPacked = this.Layout is SampleLayout.FloatRgb32 or SampleLayout.FloatRgba32 or SampleLayout.FloatRgba32Associated;
        int channels = this.Layout switch
        {
            SampleLayout.FloatRgb32 or SampleLayout.PlanarRgb24 or SampleLayout.PlanarRgb32 or SampleLayout.PlanarLab8 or SampleLayout.PlanarLab16 => 3,
            _ => 4
        };
        int sampleBytes = this.Layout switch
        {
            SampleLayout.PlanarLab8 => 1,
            SampleLayout.PlanarLab16 => 2,
            SampleLayout.PlanarRgb24 or SampleLayout.PlanarRgba24 or SampleLayout.PlanarRgba24Associated => 3,
            _ => 4
        };

        this.planes = new IMemoryOwner<byte>[channels];
        Random random = new(42);

        for (int channel = 0; channel < channels; channel++)
        {
            this.planes[channel] = Configuration.Default.MemoryAllocator.Allocate<byte>(Length * sampleBytes);
            Span<byte> plane = this.planes[channel].GetSpan();
            random.NextBytes(plane);

            if (this.isPacked)
            {
                // Floating RGB includes negative and greater-than-one samples. Alpha stays in its normal opacity range.
                for (int i = 0; i < Length; i++)
                {
                    float value = channel == 3 ? random.NextSingle() : (random.NextSingle() * 2F) - .5F;
                    BinaryPrimitives.WriteSingleBigEndian(plane.Slice(i * sizeof(float), sizeof(float)), value);
                }
            }
        }

        if (this.isPacked)
        {
            this.packed = new byte[Length * channels * sampleBytes];

            for (int i = 0; i < Length; i++)
            {
                for (int channel = 0; channel < channels; channel++)
                {
                    // Interleave the same encoded words used by the scalar source reader.
                    this.planes[channel].GetSpan().Slice(i * sampleBytes, sampleBytes).CopyTo(
                        this.packed.AsSpan(((i * channels) + channel) * sampleBytes, sampleBytes));
                }
            }
        }

        switch (this.Layout)
        {
            case SampleLayout.FloatRgb32:
                this.packedDecoder = new TiffColorDecoder<RgbaVector, TiffFloat32Source, TiffRgbOperator>(
                    Configuration.Default,
                    new(true, false),
                    new(1F));

                break;
            case SampleLayout.FloatRgba32:
                this.packedDecoder = new TiffColorDecoder<RgbaVector, TiffFloat32Source, TiffRgbaOperator>(
                    Configuration.Default,
                    new(true, true),
                    new(1F, associated: false));

                break;
            case SampleLayout.FloatRgba32Associated:
                this.packedDecoder = new TiffColorDecoder<RgbaVector, TiffFloat32Source, TiffRgbaOperator>(
                    Configuration.Default,
                    new(true, true),
                    new(1F, associated: true));

                break;
            case SampleLayout.PlanarRgb24:
                this.planarDecoder = new TiffPlanarColorDecoder<RgbaVector, TiffRgb24Source, TiffRgbOperator>(
                    Configuration.Default,
                    new(true, true),
                    new(Scale24));

                break;
            case SampleLayout.PlanarRgba24:
                this.planarDecoder = new TiffPlanarColorDecoder<RgbaVector, TiffRgba24Source, TiffRgbaOperator>(
                    Configuration.Default,
                    new(true, true),
                    new(Scale24, associated: false));

                break;
            case SampleLayout.PlanarRgba24Associated:
                this.planarDecoder = new TiffPlanarColorDecoder<RgbaVector, TiffRgba24Source, TiffRgbaOperator>(
                    Configuration.Default,
                    new(true, true),
                    new(Scale24, associated: true));

                break;
            case SampleLayout.PlanarRgb32:
                this.planarDecoder = new TiffPlanarColorDecoder<RgbaVector, TiffRgb32Source, TiffRgbOperator>(
                    Configuration.Default,
                    new(true, true),
                    new(Scale32));

                break;
            case SampleLayout.PlanarRgba32:
                this.planarDecoder = new TiffPlanarColorDecoder<RgbaVector, TiffRgba32Source, TiffRgbaOperator>(
                    Configuration.Default,
                    new(true, true),
                    new(Scale32, associated: false));

                break;
            case SampleLayout.PlanarRgba32Associated:
                this.planarDecoder = new TiffPlanarColorDecoder<RgbaVector, TiffRgba32Source, TiffRgbaOperator>(
                    Configuration.Default,
                    new(true, true),
                    new(Scale32, associated: true));

                break;
            case SampleLayout.PlanarLab8:
                this.planarDecoder = new TiffLabPlanarColorDecoder<RgbaVector, TiffLab8Source>(
                    Configuration.Default,
                    new(true),
                    new(),
                    Configuration.Default.MemoryAllocator);

                break;
            case SampleLayout.PlanarLab16:
                this.planarDecoder = new TiffLabPlanarColorDecoder<RgbaVector, TiffLab16Source>(
                    Configuration.Default,
                    new(true, true),
                    new(),
                    Configuration.Default.MemoryAllocator);

                break;
        }
    }

    /// <summary>
    /// Releases the readers' conversion rows, encoded component planes, and destination.
    /// </summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        this.packedDecoder?.Dispose();
        this.planarDecoder?.Dispose();

        foreach (IMemoryOwner<byte> plane in this.planes)
        {
            plane.Dispose();
        }

        this.destination.Dispose();
    }

    /// <summary>
    /// Reads and converts the row through the existing scalar source and color APIs.
    /// </summary>
    /// <returns>The final converted pixel.</returns>
    [Benchmark(Baseline = true)]
    public RgbaVector Scalar() => this.Layout switch
    {
        SampleLayout.FloatRgb32 => this.ConvertScalar<TiffFloat32Source, TiffRgbOperator>(new(true, false), new(1F)),
        SampleLayout.FloatRgba32 => this.ConvertScalar<TiffFloat32Source, TiffRgbaOperator>(new(true, true), new(1F, associated: false)),
        SampleLayout.FloatRgba32Associated => this.ConvertScalar<TiffFloat32Source, TiffRgbaOperator>(new(true, true), new(1F, associated: true)),
        SampleLayout.PlanarRgb24 => this.ConvertScalar<TiffRgb24Source, TiffRgbOperator>(new(true, true), new(Scale24)),
        SampleLayout.PlanarRgba24 => this.ConvertScalar<TiffRgba24Source, TiffRgbaOperator>(new(true, true), new(Scale24, associated: false)),
        SampleLayout.PlanarRgba24Associated => this.ConvertScalar<TiffRgba24Source, TiffRgbaOperator>(new(true, true), new(Scale24, associated: true)),
        SampleLayout.PlanarRgb32 => this.ConvertScalar<TiffRgb32Source, TiffRgbOperator>(new(true, true), new(Scale32)),
        SampleLayout.PlanarRgba32 => this.ConvertScalar<TiffRgba32Source, TiffRgbaOperator>(new(true, true), new(Scale32, associated: false)),
        SampleLayout.PlanarRgba32Associated => this.ConvertScalar<TiffRgba32Source, TiffRgbaOperator>(new(true, true), new(Scale32, associated: true)),
        SampleLayout.PlanarLab8 => this.ConvertLabScalar<TiffLab8Source>(new(true)),
        SampleLayout.PlanarLab16 => this.ConvertLabScalar<TiffLab16Source>(new(true, true)),
        _ => throw new ArgumentOutOfRangeException(nameof(this.Layout))
    };

    /// <summary>
    /// Decodes the same component bytes through the actual TIFF bulk reader.
    /// </summary>
    /// <returns>The final converted pixel.</returns>
    [Benchmark]
    public RgbaVector Bulk()
    {
        if (this.isPacked)
        {
            this.packedDecoder.Decode(this.packed, this.destination.Frames.RootFrame.PixelBuffer, 0, 0, Length, 1);
        }
        else
        {
            this.planarDecoder.Decode(this.planes, this.destination.Frames.RootFrame.PixelBuffer, 0, 0, Length, 1);
        }

        return this.destination[Length - 1, 0];
    }

    /// <summary>
    /// Runs the scalar component reader and photometric operator with the same alpha packing as the bulk decoder.
    /// </summary>
    /// <typeparam name="TSource">The stored component layout.</typeparam>
    /// <typeparam name="TOperator">The photometric calculation.</typeparam>
    /// <param name="source">The scalar component reader.</param>
    /// <param name="colorOperator">The operator that converts the source samples to RGB.</param>
    /// <returns>The final converted pixel.</returns>
    private RgbaVector ConvertScalar<TSource, TOperator>(TSource source, TOperator colorOperator)
        where TSource : struct, ITiffColorSource<float>
        where TOperator : struct, ITiffColorOperator<float>
    {
        ReadOnlySpan<byte> first = this.isPacked ? this.packed : this.planes[0].GetSpan();
        ReadOnlySpan<byte> second = this.isPacked ? [] : this.planes[1].GetSpan();
        ReadOnlySpan<byte> third = this.isPacked ? [] : this.planes[2].GetSpan();
        ReadOnlySpan<byte> fourth = !this.isPacked && this.planes.Length == 4 ? this.planes[3].GetSpan() : [];
        Configuration configuration = this.destination.Configuration;
        Span<RgbaVector> row = this.destination.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(0);

        // Alpha interpretation is invariant for the complete row. Keep its decision outside the scalar loops.
        if (colorOperator.AlphaRepresentation == PixelAlphaRepresentation.Associated)
        {
            for (int i = 0; i < Length; i++)
            {
                source.Read(first, second, third, fourth, i, out float r, out float g, out float b, out float a);
                colorOperator.Convert(ref r, ref g, ref b, ref a);
                row[i] = PixelOperations<RgbaVector>.Instance.FromVector4WithoutCompanding(
                    configuration,
                    new Vector4(r, g, b, a),
                    PixelVectorRepresentation.AssociatedNormalized);
            }
        }
        else
        {
            for (int i = 0; i < Length; i++)
            {
                source.Read(first, second, third, fourth, i, out float r, out float g, out float b, out float a);
                colorOperator.Convert(ref r, ref g, ref b, ref a);
                row[i] = PixelOperations<RgbaVector>.Instance.FromVector4WithoutCompanding(
                    configuration,
                    new Vector4(r, g, b, a),
                    PixelVectorRepresentation.UnassociatedNormalized);
            }
        }

        return row[^1];
    }

    /// <summary>
    /// Converts planar Lab samples through the scalar profile converter before packing floating RGB.
    /// </summary>
    /// <typeparam name="TSource">The Lab component layout.</typeparam>
    /// <param name="source">The scalar Lab reader.</param>
    /// <returns>The final converted pixel.</returns>
    private RgbaVector ConvertLabScalar<TSource>(TSource source)
        where TSource : struct, ITiffColorSource<float>
    {
        ReadOnlySpan<byte> lightness = this.planes[0].GetSpan();
        ReadOnlySpan<byte> chromaA = this.planes[1].GetSpan();
        ReadOnlySpan<byte> chromaB = this.planes[2].GetSpan();
        Configuration configuration = this.destination.Configuration;
        Span<RgbaVector> row = this.destination.Frames.RootFrame.PixelBuffer.DangerousGetRowSpan(0);

        for (int i = 0; i < Length; i++)
        {
            source.Read(lightness, chromaA, chromaB, [], i, out float l, out float a, out float b, out _);
            CieLab lab = new(l, a, b);
            Rgb rgb = this.scalarConverter.Convert<CieLab, Rgb>(in lab);
            row[i] = PixelOperations<RgbaVector>.Instance.FromVector4WithoutCompanding(
                configuration,
                new Vector4(rgb.ToScaledVector3(), 1F),
                PixelVectorRepresentation.UnassociatedNormalized);
        }

        return row[^1];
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

| Method | Layout                 | Mean        | Error        | StdDev    | Ratio | RatioSD | Allocated | Alloc Ratio |
|------- |----------------------- |------------:|-------------:|----------:|------:|--------:|----------:|------------:|
| Scalar | FloatRgb32             |  1,250.4 ns |    686.53 ns |  37.63 ns |  1.00 |    0.04 |         - |          NA |
| Bulk   | FloatRgb32             |    773.3 ns |    238.95 ns |  13.10 ns |  0.62 |    0.02 |         - |          NA |
|        |                        |             |              |           |       |         |           |             |
| Scalar | FloatRgba32            |  1,575.0 ns |    387.62 ns |  21.25 ns |  1.00 |    0.02 |         - |          NA |
| Bulk   | FloatRgba32            |    758.1 ns |     74.28 ns |   4.07 ns |  0.48 |    0.01 |         - |          NA |
|        |                        |             |              |           |       |         |           |             |
| Scalar | FloatRgba32Associated  |  2,347.3 ns |    462.37 ns |  25.34 ns |  1.00 |    0.01 |         - |          NA |
| Bulk   | FloatRgba32Associated  |  1,096.4 ns |    283.97 ns |  15.57 ns |  0.47 |    0.01 |         - |          NA |
|        |                        |             |              |           |       |         |           |             |
| Scalar | PlanarRgb24            |  2,992.6 ns |    709.37 ns |  38.88 ns |  1.00 |    0.02 |         - |          NA |
| Bulk   | PlanarRgb24            |  2,983.1 ns |    997.34 ns |  54.67 ns |  1.00 |    0.02 |         - |          NA |
|        |                        |             |              |           |       |         |           |             |
| Scalar | PlanarRgba24           |  3,839.2 ns |    509.11 ns |  27.91 ns |  1.00 |    0.01 |         - |          NA |
| Bulk   | PlanarRgba24           |  2,949.1 ns |  2,006.12 ns | 109.96 ns |  0.77 |    0.03 |         - |          NA |
|        |                        |             |              |           |       |         |           |             |
| Scalar | PlanarRgba24Associated |  4,791.8 ns | 10,682.22 ns | 585.53 ns |  1.01 |    0.15 |         - |          NA |
| Bulk   | PlanarRgba24Associated |  3,459.2 ns |  3,577.99 ns | 196.12 ns |  0.73 |    0.08 |         - |          NA |
|        |                        |             |              |           |       |         |           |             |
| Scalar | PlanarRgb32            |  2,280.7 ns |  2,959.16 ns | 162.20 ns |  1.00 |    0.09 |         - |          NA |
| Bulk   | PlanarRgb32            |  3,188.2 ns |  2,268.17 ns | 124.33 ns |  1.40 |    0.10 |         - |          NA |
|        |                        |             |              |           |       |         |           |             |
| Scalar | PlanarRgba32           |  3,009.9 ns |  6,490.02 ns | 355.74 ns |  1.01 |    0.14 |         - |          NA |
| Bulk   | PlanarRgba32           |  3,692.7 ns |    725.29 ns |  39.76 ns |  1.24 |    0.12 |         - |          NA |
|        |                        |             |              |           |       |         |           |             |
| Scalar | PlanarRgba32Associated |  3,608.1 ns |  3,060.47 ns | 167.75 ns |  1.00 |    0.06 |         - |          NA |
| Bulk   | PlanarRgba32Associated |  3,443.0 ns |  1,420.26 ns |  77.85 ns |  0.96 |    0.04 |         - |          NA |
|        |                        |             |              |           |       |         |           |             |
| Scalar | PlanarLab8             | 51,924.7 ns |  7,994.22 ns | 438.19 ns |  1.00 |    0.01 |         - |          NA |
| Bulk   | PlanarLab8             |  4,134.1 ns |  1,281.18 ns |  70.23 ns |  0.08 |    0.00 |         - |          NA |
|        |                        |             |              |           |       |         |           |             |
| Scalar | PlanarLab16            | 52,319.0 ns |  4,042.73 ns | 221.60 ns |  1.00 |    0.01 |         - |          NA |
| Bulk   | PlanarLab16            |  4,275.3 ns |    962.85 ns |  52.78 ns |  0.08 |    0.00 |         - |          NA |
*/
