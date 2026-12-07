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

    /* Results 01.12.2026. The Lossless rows are from 03.12.2026.
    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10075)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.100
    [Host]     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
    Job-RCQXAA : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
    Arguments=/p:DebugType=portable  IterationCount=3  LaunchCount=1
    WarmupCount=3

    | Method            | Layout      | Mean       | Error     | StdDev   | Ratio | RatioSD | Gen0      | Gen1      | Gen2      | Allocated | Alloc Ratio |
    |------------------ |------------ |-----------:|----------:|---------:|------:|--------:|----------:|----------:|----------:|----------:|------------:|
    | 'Magick Webp'     | Lossless    | 2,125.0 ms |  195.1 ms |  10.7 ms |  1.00 |       - |         - |         - |         - |  14.61 KB |        1.00 |
    | 'ImageSharp Webp' | Lossless    | 1,167.0 ms |  238.0 ms |  13.0 ms |  0.55 |       - | 4000.0000 | 4000.0000 | 4000.0000 | 4038.73 KB |     276.45 |
    | 'Magick Webp'     | LossyAlpha  |   425.4 ms |  53.59 ms |  2.94 ms |  1.00 |    0.01 |         - |         - |         - |  15.58 KB |        1.00 |
    | 'ImageSharp Webp' | LossyAlpha  |   401.9 ms | 147.98 ms |  8.11 ms |  0.94 |    0.02 |         - |         - |         - | 157.42 KB |       10.11 |
    | 'Magick Webp'     | LossyOpaque |   178.3 ms |  12.54 ms |  0.69 ms |  1.00 |    0.00 |         - |         - |         - |   6.72 KB |        1.00 |
    | 'ImageSharp Webp' | LossyOpaque |   161.6 ms |  54.70 ms |  3.00 ms |  0.91 |    0.01 |         - |         - |         - |  49.27 KB |        7.33 |
    */
}
