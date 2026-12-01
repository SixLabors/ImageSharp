// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using BenchmarkDotNet.Attributes;
using ImageMagick;
using ImageMagick.Formats;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests;

namespace SixLabors.ImageSharp.Benchmarks.Codecs;

/// <summary>
/// Encodes one source image to each WebP layout with method 4 and quality 75.
/// </summary>
/// <remarks>
/// Magick encodes through libwebp, the reference implementation, with the same settings. The opaque layouts encode the
/// 2048 x 1536 photo. The alpha layout encodes the 2790 x 2776 lossless Earth image, which has transparent pixels.
/// </remarks>
[MarkdownExporter]
[HtmlExporter]
[Config(typeof(Config.Short))]
public class EncodeWebp
{
    private MagickImage webpMagick;
    private Image<Rgba32> webp;

    // Both libraries write into this stream. Each call rewinds it, so after the first call it has the full capacity,
    // and the results measure the encoders instead of the growth of a new stream.
    private MemoryStream outputStream;

    /// <summary>
    /// Gets or sets the WebP layout that both libraries write: lossy opaque, lossy with alpha, or lossless.
    /// </summary>
    [Params("LossyOpaque", "LossyAlpha", "Lossless")]
    public string Layout { get; set; }

    /// <summary>
    /// Loads the source image of <see cref="Layout"/> for both libraries.
    /// </summary>
    [GlobalSetup]
    public void ReadImages()
    {
        string file = this.Layout == "LossyAlpha" ? TestImages.Webp.Lossless.Earth : TestImages.Jpeg.Baseline.Jpeg420Exif;
        string path = Path.Combine(TestEnvironment.InputImagesDirectoryFullPath, file);
        this.webp = Image.Load<Rgba32>(path);
        this.webpMagick = new MagickImage(path);
        this.outputStream = new MemoryStream();
    }

    /// <summary>
    /// Releases the images and the stream.
    /// </summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        this.webp.Dispose();
        this.webpMagick.Dispose();
        this.outputStream.Dispose();
    }

    [Benchmark(Baseline = true, Description = "Magick Webp")]
    public void MagickWebp()
    {
        this.outputStream.Position = 0;

        // libwebp compresses alpha by default. The lossy settings match the ImageSharp settings below.
        WebPWriteDefines defines = this.Layout == "Lossless"
            ? new() { Lossless = true, Method = 4 }
            : new()
            {
                Lossless = false,
                Method = 4,
                AlphaCompression = WebPAlphaCompression.Compressed,
                FilterStrength = 60,
                SnsStrength = 50,
                Pass = 1
            };

        this.webpMagick.Quality = 75;
        this.webpMagick.Write(this.outputStream, defines);
    }

    [Benchmark(Description = "ImageSharp Webp")]
    public void ImageSharpWebp()
    {
        this.outputStream.Position = 0;
        WebpEncoder encoder = this.Layout == "Lossless"
            ? new()
            {
                FileFormat = WebpFileFormatType.Lossless,
                Method = WebpEncodingMethod.Level4,
                NearLossless = false,
                Quality = 75,

                // This is equal to exact = false in libwebp, which is the default.
                TransparentColorMode = TransparentColorMode.Clear
            }
            : new()
            {
                FileFormat = WebpFileFormatType.Lossy,
                Method = WebpEncodingMethod.Level4,
                Quality = 75,
                UseAlphaCompression = true,
                FilterStrength = 60,
                SpatialNoiseShaping = 50,
                EntropyPasses = 1
            };

        this.webp.Save(this.outputStream, encoder);
    }

    /* Results 01.12.2026
    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10075)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.100
    [Host]     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
    Toolchain=InProcessEmitToolchain  IterationCount=10  IterationTime=100ms
    WarmupCount=10  DOTNET_GCHighMemPercent=0x63

    | Method            | Layout      |       Mean |    Error |  StdDev | Ratio |      Gen0 |      Gen1 |      Gen2 | Allocated | Alloc Ratio |
    |-------------------|-------------|-----------:|---------:|--------:|------:|----------:|----------:|----------:|----------:|------------:|
    | 'Magick Webp'     | Lossless    | 2,178.8 ms | 12.10 ms | 6.33 ms |  1.00 |         - |         - |         - |  21.08 KB |        1.00 |
    | 'ImageSharp Webp' | Lossless    | 1,180.2 ms | 12.38 ms | 8.19 ms |  0.54 | 1000.0000 | 1000.0000 | 1000.0000 |  186.6 KB |        8.85 |
    | 'Magick Webp'     | LossyAlpha  |   434.3 ms |  3.67 ms | 2.43 ms |  1.00 |         - |         - |         - |  15.25 KB |        1.00 |
    | 'ImageSharp Webp' | LossyAlpha  |   410.6 ms |  6.60 ms | 3.45 ms |  0.95 |         - |         - |         - | 163.19 KB |       10.70 |
    | 'Magick Webp'     | LossyOpaque |   182.5 ms |  1.75 ms | 1.04 ms |  1.00 |         - |         - |         - |  21.72 KB |        1.00 |
    | 'ImageSharp Webp' | LossyOpaque |   166.5 ms |  4.50 ms | 2.68 ms |  0.91 |         - |         - |         - |  56.77 KB |        2.61 |
    */
}
