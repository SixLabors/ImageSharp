// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using BenchmarkDotNet.Attributes;

using ImageMagick;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests;

namespace SixLabors.ImageSharp.Benchmarks.Codecs;

/// <summary>
/// Decodes one WebP file of each layout to <see cref="Rgba32"/> pixels.
/// </summary>
/// <remarks>
/// Magick decodes through libwebp, the reference implementation. Each layout reads a fixed file, so each build decodes
/// the same bytes.
/// </remarks>
[MarkdownExporter]
[HtmlExporter]
[Config(typeof(Config.Short))]
public class DecodeWebp
{
    private byte[] webpBytes;

    // Both libraries read from this stream. Each call rewinds it, so the results measure the decoders only.
    private MemoryStream webpStream;

    /// <summary>
    /// Gets or sets the WebP layout: lossy opaque (VP8, 3648 x 2736), lossy with alpha (ALPH and VP8, 2790 x 2776),
    /// or lossless (VP8L, 2790 x 2776).
    /// </summary>
    [Params("LossyOpaque", "LossyAlpha", "Lossless")]
    public string Layout { get; set; }

    /// <summary>
    /// Reads the file of <see cref="Layout"/>.
    /// </summary>
    [GlobalSetup]
    public void ReadImages()
    {
        string file = this.Layout switch
        {
            "LossyOpaque" => TestImages.Webp.Lossy.WithXmp,
            "LossyAlpha" => TestImages.Webp.Lossy.Earth,
            _ => TestImages.Webp.Lossless.Earth,
        };

        this.webpBytes = File.ReadAllBytes(Path.Combine(TestEnvironment.InputImagesDirectoryFullPath, file));
        this.webpStream = new MemoryStream(this.webpBytes, false);
    }

    /// <summary>
    /// Releases the input stream.
    /// </summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        this.webpStream.Dispose();
        this.webpStream = null;
    }

    [Benchmark(Baseline = true, Description = "Magick Webp")]
    public uint WebpMagick()
    {
        MagickReadSettings settings = new() { Format = MagickFormat.WebP };
        this.webpStream.Position = 0;
        using MagickImage image = new(this.webpStream, settings);
        return image.Width;
    }

    [Benchmark(Description = "ImageSharp Webp")]
    public int WebpImageSharp()
    {
        this.webpStream.Position = 0;
        using Image<Rgba32> image = Image.Load<Rgba32>(this.webpStream);
        return image.Height;
    }

    /* Results 01.12.2026
    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10075)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.100
    [Host]     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
    Toolchain=InProcessEmitToolchain  IterationCount=10  IterationTime=100ms
    WarmupCount=10  DOTNET_GCHighMemPercent=0x63

    | Method            | Layout      |      Mean |    Error |   StdDev | Ratio | RatioSD | Gen0 | Gen1 | Gen2 | Allocated | Alloc Ratio |
    |-------------------|-------------|----------:|---------:|---------:|------:|--------:|-----:|-----:|-----:|----------:|------------:|
    | 'Magick Webp'     | Lossless    | 107.18 ms | 1.768 ms | 1.169 ms |  1.00 |    0.01 |    - |    - |    - |  17.49 KB |        1.00 |
    | 'ImageSharp Webp' | Lossless    |  64.30 ms | 1.786 ms | 1.181 ms |  0.60 |    0.01 |    - |    - |    - |  13.83 KB |        0.79 |
    | 'Magick Webp'     | LossyAlpha  |  69.86 ms | 1.796 ms | 1.069 ms |  1.00 |    0.02 |    - |    - |    - |  23.96 KB |        1.00 |
    | 'ImageSharp Webp' | LossyAlpha  |  33.50 ms | 0.938 ms | 0.621 ms |  0.48 |    0.01 |    - |    - |    - |  20.02 KB |        0.84 |
    | 'Magick Webp'     | LossyOpaque |  63.01 ms | 1.192 ms | 0.788 ms |  1.00 |    0.02 |    - |    - |    - |  13.66 KB |        1.00 |
    | 'ImageSharp Webp' | LossyOpaque |  34.70 ms | 0.544 ms | 0.323 ms |  0.55 |    0.01 |    - |    - |    - |  90.09 KB |        6.60 |
    */
}
