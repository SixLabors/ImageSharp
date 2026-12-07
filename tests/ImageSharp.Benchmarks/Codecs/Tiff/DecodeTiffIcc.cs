// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using BenchmarkDotNet.Attributes;
using ImageMagick;
using SixLabors.ImageSharp.ColorProfiles.Icc;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests;

namespace SixLabors.ImageSharp.Benchmarks.Codecs.Tiff;

/// <summary>
/// Compares TIFF decoding with embedded-profile conversion to sRGB.
/// </summary>
[Config(typeof(Config.Short))]
public class DecodeTiffIcc
{
    private byte[] data;
    private ImageMagick.ColorProfile targetProfile;
    private RenderingIntent renderingIntent;

    // Both libraries read from this stream. Each call rewinds it, so the results measure the decoders only.
    private MemoryStream inputStream;

    /// <summary>
    /// Gets or sets the real TIFF supplying encoded samples and an embedded ICC profile.
    /// </summary>
    [Params(
        TestImages.Tiff.Icc.PerceptualRgb8,
        TestImages.Tiff.Icc.PerceptualRgb16,
        TestImages.Tiff.Icc.PerceptualCmyk,
        TestImages.Tiff.Icc.PerceptualCieLab,
        TestImages.Tiff.Icc.PerceptualRgb8Webp)]
    public string TestImage { get; set; }

    /// <summary>
    /// Loads the original TIFF and prepares the native converter's target profile before measurement.
    /// </summary>
    [GlobalSetup]
    public void Setup()
    {
        this.data = File.ReadAllBytes(Path.Combine(TestEnvironment.InputImagesDirectoryFullPath, this.TestImage));
        ImageInfo info = Image.Identify(this.data);
        if (!IccProfile.TryGetIccProfileForColorConversion(info.Metadata.IccProfile, out IccProfile profile))
        {
            throw new InvalidOperationException("The TIFF benchmark requires an embedded profile that converts to sRGB.");
        }

        // Match the reference decoder's intent mapping. A MagickImage constructor alone does not request ICC conversion.
        this.renderingIntent = profile.Header.RenderingIntent switch
        {
            IccRenderingIntent.Perceptual => RenderingIntent.Perceptual,
            IccRenderingIntent.MediaRelativeColorimetric => RenderingIntent.Relative,
            IccRenderingIntent.Saturation => RenderingIntent.Saturation,
            IccRenderingIntent.AbsoluteColorimetric => RenderingIntent.Absolute,
            _ => RenderingIntent.Undefined
        };

        this.targetProfile = new ImageMagick.ColorProfile(CompactSrgbV4Profile.Profile.ToByteArray());
        this.inputStream = new MemoryStream(this.data, false);
    }

    /// <summary>
    /// Releases the shared input stream.
    /// </summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        this.inputStream.Dispose();
        this.inputStream = null;
    }

    /// <summary>
    /// Decodes the original TIFF and converts its embedded profile to sRGB through ImageMagick.
    /// </summary>
    /// <returns>The decoded image width.</returns>
    [Benchmark(Baseline = true)]
    public uint ImageMagick()
    {
        this.inputStream.Position = 0;
        using MagickImage image = new(this.inputStream, new MagickReadSettings { Format = MagickFormat.Tiff });
        image.RenderingIntent = this.renderingIntent;
        image.BlackPointCompensation = false;

        // Include the profile transform in the timed operation; keep native pixels at Magick.NET's Q16 precision.
        if (!image.TransformColorSpace(this.targetProfile))
        {
            throw new InvalidOperationException("ImageMagick did not apply the TIFF's embedded ICC profile.");
        }

        return image.Width;
    }

    /// <summary>
    /// Decodes the original TIFF to Rgba32 in sRGB while retaining its embedded profile.
    /// </summary>
    /// <returns>The decoded image size.</returns>
    [Benchmark]
    public Size ImageSharp()
    {
        this.inputStream.Position = 0;
        using Image<Rgba32> image = Image.Load<Rgba32>(
            new DecoderOptions(Configuration.Default) { ColorProfileHandling = ColorProfileHandling.Preserve },
            this.inputStream);
        return image.Size;
    }

    /* Results 08.12.2026
BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10075)
AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
.NET SDK 11.0.100
  [Host]     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
  Job-RCQXAA : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4

Arguments=/p:DebugType=portable  IterationCount=3  LaunchCount=1
WarmupCount=3

| Method      | TestImage                                   | Mean         | Error         | StdDev     | Ratio | RatioSD | Gen0     | Gen1     | Gen2     | Allocated  | Alloc Ratio |
|------------ |-------------------------------------------- |-------------:|--------------:|-----------:|------:|--------:|---------:|---------:|---------:|-----------:|------------:|
| ImageMagick | Tiff/icc-profiles/Perceptual_CIELAB.tiff    |  1,254.60 μs |    192.777 μs |  10.567 μs |  1.00 |    0.01 |        - |        - |        - |    6.32 KB |        1.00 |
| ImageSharp  | Tiff/icc-profiles/Perceptual_CIELAB.tiff    |    157.69 μs |     38.973 μs |   2.136 μs |  0.13 |    0.00 |   1.4648 |        - |        - |   27.47 KB |        4.35 |
|             |                                             |              |               |            |       |         |          |          |          |            |             |
| ImageMagick | Tiff/icc-profiles/Perceptual_CMYK.tiff      | 57,612.86 μs | 10,815.889 μs | 592.855 μs | 1.000 |    0.01 |        - |        - |        - |    7.73 KB |        1.00 |
| ImageSharp  | Tiff/icc-profiles/Perceptual_CMYK.tiff      |    494.23 μs |    142.792 μs |   7.827 μs | 0.009 |    0.00 | 341.7969 | 332.0313 | 328.1250 | 2829.22 KB |      366.12 |
|             |                                             |              |               |            |       |         |          |          |          |            |             |
| ImageMagick | Tiff/icc-profiles/Perceptual_RGB16.tiff     | 17,603.20 μs |  5,290.058 μs | 289.966 μs | 1.000 |    0.02 |        - |        - |        - |     6.7 KB |        1.00 |
| ImageSharp  | Tiff/icc-profiles/Perceptual_RGB16.tiff     |     56.71 μs |      1.509 μs |   0.083 μs | 0.003 |    0.00 |   1.7090 |        - |        - |    28.8 KB |        4.30 |
|             |                                             |              |               |            |       |         |          |          |          |            |             |
| ImageMagick | Tiff/icc-profiles/Perceptual_RGB8_Webp.tiff | 16,638.50 μs |  1,075.033 μs |  58.926 μs | 1.000 |    0.00 |        - |        - |        - |    5.88 KB |        1.00 |
| ImageSharp  | Tiff/icc-profiles/Perceptual_RGB8_Webp.tiff |     60.97 μs |      9.372 μs |   0.514 μs | 0.004 |    0.00 |   1.7090 |        - |        - |   29.46 KB |        5.01 |
|             |                                             |              |               |            |       |         |          |          |          |            |             |
| ImageMagick | Tiff/icc-profiles/Perceptual_RGB8.tiff      | 17,541.43 μs |  4,401.742 μs | 241.274 μs | 1.000 |    0.02 |        - |        - |        - |     6.7 KB |        1.00 |
| ImageSharp  | Tiff/icc-profiles/Perceptual_RGB8.tiff      |     56.49 μs |     18.227 μs |   0.999 μs | 0.003 |    0.00 |   1.7090 |        - |        - |   28.46 KB |        4.25 |
*/
}
