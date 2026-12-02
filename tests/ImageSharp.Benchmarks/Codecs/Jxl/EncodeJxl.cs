// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Runtime.CompilerServices;
using BenchmarkDotNet.Attributes;
using JxlNet;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Jxl;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests;
using ManagedEncoder = SixLabors.ImageSharp.Formats.Jxl.JxlEncoder;
using NativeJxl = JxlNet.Jxl;

namespace SixLabors.ImageSharp.Benchmarks.Codecs.Jxl;

/// <summary>
/// Compares complete single-threaded encoding of the same unassociated sRGB eight-bit RGBA pixels.
/// </summary>
/// <remarks>
/// Both encoders use the selected reconstruction distance and effort, and preserve transparent colors. Effort one of libjxl writes
/// progressive lossless output with its fast lossless mode, which ignores the progressive setting, so both encoders use effort two there.
/// Both timed methods include encoder creation, encoding and disposal. Both write into one shared output stream.
/// </remarks>
[MarkdownExporter]
[Config(typeof(Config.Short))]
public unsafe class EncodeJxl
{
    /// <summary>
    /// The managed settings, with explicit color, distance and precision instead of decoded-file metadata.
    /// </summary>
    private ManagedEncoder encoder;

    /// <summary>
    /// The effort that both encoders use: <see cref="Effort"/>, or two for progressive lossless output at effort one.
    /// </summary>
    private int effort;

    /// <summary>
    /// The contiguous source pixels shared by the managed image and the native frame input.
    /// </summary>
    private Rgba32[] pixels;

    /// <summary>
    /// The image view over the prepared source pixels, retained until global cleanup.
    /// </summary>
    private Image<Rgba32> image;

    /// <summary>
    /// The output stream for both encoders. Each call rewinds it, so after the first call it has the full capacity,
    /// and the results measure the encoders instead of the growth of a new stream.
    /// </summary>
    private MemoryStream outputStream;

    /// <summary>
    /// Gets or sets the stored input decoded before benchmark measurement.
    /// </summary>
    [Params(TestImages.Jxl.EmptyPalette, TestImages.Jxl.PermutedSections, TestImages.Jxl.ProgressiveAc, TestImages.Jxl.Dice)]
    public string TestImage { get; set; }

    /// <summary>
    /// Gets or sets the reconstruction distance. Zero selects lossless encoding; one selects lossy encoding.
    /// </summary>
    [Params(0F, 1F)]
    public float Distance { get; set; }

    /// <summary>
    /// Gets or sets whether both encoders write progressive output.
    /// </summary>
    [Params(false, true)]
    public bool Progressive { get; set; }

    /// <summary>
    /// Gets or sets the encoding effort of both encoders: each libjxl effort from 1 through 10.
    /// </summary>
    [Params(1, 2, 3, 4, 5, 6, 7, 8, 9, 10)]
    public int Effort { get; set; }

    /// <summary>
    /// Loads equivalent source pixels before measurement.
    /// </summary>
    [GlobalSetup]
    public void ReadImages()
    {
        // Both encoders use the same effort, so both run the same entropy settings.
        this.effort = this.Distance == 0 && this.Progressive && this.Effort == 1 ? 2 : this.Effort;
        this.encoder = new()
        {
            ColorType = JxlColorType.Rgb,
            BitDepth = new(8, 0),
            Distance = this.Distance,
            Effort = this.effort,
            Progressive = this.Progressive,
            SkipMetadata = true,
            TransparentColorMode = TransparentColorMode.Preserve
        };

        byte[] bytes = File.ReadAllBytes(Path.Combine(TestEnvironment.InputImagesDirectoryFullPath, this.TestImage));
        DecoderOptions options = new(Configuration.Default) { SkipMetadata = true, ColorProfileHandling = ColorProfileHandling.Convert };
        using Image<Rgba32> decoded = Image.Load<Rgba32>(options, bytes);
        this.pixels = new Rgba32[checked(decoded.Width * decoded.Height)];
        decoded.CopyPixelDataTo(this.pixels);

        // Both encoders read this same array. The image view has fresh metadata because conversion above produced sRGB pixels.
        // File decoding, color conversion, pixel packing and this one-time contiguous copy are outside measurement.
        this.image = Image.WrapMemory<Rgba32>(this.pixels.AsMemory(), decoded.Width, decoded.Height);
        this.outputStream = new MemoryStream();

        uint version = NativeJxl.JxlEncoderVersion();
        string nativeVersion = $"{version / 1000000}.{(version / 1000) % 1000}.{version % 1000}";
        Console.WriteLine($"libjxl {nativeVersion}; effort {this.effort}, distance {this.Distance}, one thread.");
        Console.WriteLine($"Progressive: {this.Progressive}.");
        Console.WriteLine($"{this.TestImage}: {this.image.Width} x {this.image.Height}, unassociated sRGB RGBA8.");
    }

    /// <summary>
    /// Releases the source image view and the output stream after measurement. Its managed pixel array remains owned by this benchmark instance.
    /// </summary>
    [GlobalCleanup]
    public void Cleanup()
    {
        this.image.Dispose();
        this.outputStream.Dispose();
    }

    /// <summary>
    /// Encodes the prepared pixels into the shared output stream.
    /// </summary>
    /// <returns>The complete encoded length in bytes.</returns>
    [Benchmark]
    public long ImageSharp()
    {
        // The rewound stream keeps the bytes of the previous call, so the position after the write is the encoded length.
        this.outputStream.Position = 0;
        this.image.Save(this.outputStream, this.encoder);
        return this.outputStream.Position;
    }

    /// <summary>
    /// Creates the native encoder, encodes the prepared pixels into the shared output stream and releases the encoder.
    /// </summary>
    /// <returns>The complete encoded length in bytes.</returns>
    [Benchmark(Baseline = true)]
    public long Libjxl()
    {
        // The rewound stream keeps the bytes of the previous call, so the position after the write is the encoded length.
        this.outputStream.Position = 0;
        this.EncodeLibjxl(this.outputStream);
        return this.outputStream.Position;
    }

    /// <summary>
    /// Writes one raw codestream through the existing native bindings, with one thread and preserved hidden colors.
    /// </summary>
    /// <param name="output">The stream that receives complete encoded bytes.</param>
    private void EncodeLibjxl(MemoryStream output)
    {
        global::JxlNet.JxlEncoder* native = NativeJxl.JxlEncoderCreate(null);
        if (native is null)
        {
            throw new OutOfMemoryException("libjxl could not allocate an encoder.");
        }

        try
        {
            // A null parallel runner keeps native work on this calling thread. Native output uses a raw codestream.
            Check(NativeJxl.JxlEncoderSetParallelRunner(native, IntPtr.Zero, null));
            Check(NativeJxl.JxlEncoderUseContainer(native, 0));

            JxlBasicInfo info;
            NativeJxl.JxlEncoderInitBasicInfo(&info);
            info.xsize = (uint)this.image.Width;
            info.ysize = (uint)this.image.Height;
            info.bits_per_sample = 8;
            info.num_color_channels = 3;
            info.num_extra_channels = 1;
            info.alpha_bits = 8;
            info.alpha_premultiplied = 0;
            info.uses_original_profile = this.Distance == 0 ? 1 : 0;
            Check(NativeJxl.JxlEncoderSetBasicInfo(native, &info));

            JxlColorEncoding color;
            NativeJxl.JxlColorEncodingSetToSRGB(&color, 0);
            Check(NativeJxl.JxlEncoderSetColorEncoding(native, &color));

            JxlEncoderFrameSettings* settings = NativeJxl.JxlEncoderFrameSettingsCreate(native, null);
            if (settings is null)
            {
                throw new OutOfMemoryException("libjxl could not allocate frame settings.");
            }

            Check(NativeJxl.JxlEncoderSetFrameLossless(settings, this.Distance == 0 ? 1 : 0));
            Check(NativeJxl.JxlEncoderSetFrameDistance(settings, this.Distance));
            Check(NativeJxl.JxlEncoderSetExtraChannelDistance(settings, 0, 0F));

            // Effort one's fast lossless path always writes one pass and ignores RESPONSIVE, so progressive lossless output uses effort
            // two. The managed encoder uses the same effort.
            Check(NativeJxl.JxlEncoderFrameSettingsSetOption(settings, JxlEncoderFrameSettingId.JXL_ENC_FRAME_SETTING_EFFORT, this.effort));

            // Native lossless output uses modular Squeeze progression. Lossy output uses VarDCT spectral AC passes.
            Check(NativeJxl.JxlEncoderFrameSettingsSetOption(
                settings,
                this.Distance == 0 ? JxlEncoderFrameSettingId.JXL_ENC_FRAME_SETTING_RESPONSIVE : JxlEncoderFrameSettingId.JXL_ENC_FRAME_SETTING_PROGRESSIVE_AC,
                this.Progressive ? 1 : 0));

            // Preserve RGB even where alpha is zero. The managed encoder uses TransparentColorMode.Preserve.
            Check(NativeJxl.JxlEncoderFrameSettingsSetOption(settings, JxlEncoderFrameSettingId.JXL_ENC_FRAME_SETTING_KEEP_INVISIBLE, 1));

            JxlPixelFormat format = new()
            {
                num_channels = 4,
                data_type = JxlDataType.JXL_TYPE_UINT8,
                endianness = JxlEndianness.JXL_NATIVE_ENDIAN
            };

            using IMemoryOwner<byte> bufferOwner = this.image.Configuration.MemoryAllocator.Allocate<byte>(this.image.Configuration.StreamProcessingBufferSize);
            Span<byte> buffer = bufferOwner.Memory.Span;
            fixed (Rgba32* input = this.pixels)
            {
                fixed (byte* storage = buffer)
                {
                    // Pin the shared source for the complete operation. Native input preparation and any internal copies remain measured.
                    nuint length = checked((nuint)this.pixels.Length * (nuint)Unsafe.SizeOf<Rgba32>());
                    Check(NativeJxl.JxlEncoderAddImageFrame(settings, &format, input, length));
                    NativeJxl.JxlEncoderCloseInput(native);
                    while (true)
                    {
                        byte* next = storage;
                        nuint available = (nuint)buffer.Length;
                        JxlEncoderStatus status = NativeJxl.JxlEncoderProcessOutput(native, &next, &available);
                        output.Write(buffer[..(buffer.Length - checked((int)available))]);
                        if (status == JxlEncoderStatus.JXL_ENC_SUCCESS)
                        {
                            break;
                        }

                        if (status != JxlEncoderStatus.JXL_ENC_NEED_MORE_OUTPUT)
                        {
                            throw new InvalidOperationException($"libjxl did not complete benchmark encoding: {NativeJxl.JxlEncoderGetError(native)}.");
                        }
                    }
                }
            }
        }
        finally
        {
            // Destroying the encoder also releases its frame settings and retained native input.
            NativeJxl.JxlEncoderDestroy(native);
        }
    }

    /// <summary>
    /// Stops setup or measurement when the native encoder rejects a required setting or input operation.
    /// </summary>
    /// <param name="status">The status returned by the native operation.</param>
    private static void Check(JxlEncoderStatus status)
    {
        if (status != JxlEncoderStatus.JXL_ENC_SUCCESS)
        {
            throw new InvalidOperationException($"libjxl rejected a benchmark encoder operation: {status}.");
        }
    }

    /* Results 01.12.2026
    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10075)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.100
    [Host]     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
    Job-RCQXAA : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
    Arguments=/p:DebugType=portable  IterationCount=3  LaunchCount=1
    WarmupCount=3

    | Method     | TestImage                 | Distance | Progressive | Effort | Mean         | Error         | StdDev      | Ratio | RatioSD | Gen0      | Gen1      | Gen2      | Allocated | Alloc Ratio |
    |----------- |-------------------------- |--------- |------------ |------- |-------------:|--------------:|------------:|------:|--------:|----------:|----------:|----------:|----------:|------------:|
    | ImageSharp | Jxl/dice.jxl              | 0        | False       | 1      |     2.536 ms |     1.2774 ms |   0.0700 ms |  0.29 |    0.01 |         - |         - |         - |    5784 B |       40.17 |
    | Libjxl     | Jxl/dice.jxl              | 0        | False       | 1      |     8.599 ms |     0.9837 ms |   0.0539 ms |  1.00 |    0.01 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | False       | 7      |    20.886 ms |     2.9631 ms |   0.1624 ms |  0.05 |    0.00 |         - |         - |         - |   89304 B |      620.17 |
    | Libjxl     | Jxl/dice.jxl              | 0        | False       | 7      |   456.616 ms |   680.4777 ms |  37.2993 ms |  1.00 |    0.10 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | True        | 1      |    20.541 ms |     3.5520 ms |   0.1947 ms |  0.55 |    0.01 |         - |         - |         - |  118576 B |      823.44 |
    | Libjxl     | Jxl/dice.jxl              | 0        | True        | 1      |    37.078 ms |     4.8575 ms |   0.2663 ms |  1.00 |    0.01 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | True        | 7      |    24.667 ms |     7.0732 ms |   0.3877 ms |  0.04 |    0.00 |         - |         - |         - |  177472 B |    1,232.44 |
    | Libjxl     | Jxl/dice.jxl              | 0        | True        | 7      |   667.213 ms |   127.2421 ms |   6.9746 ms |  1.00 |    0.01 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | False       | 1      |    10.495 ms |     3.8178 ms |   0.2093 ms |  0.48 |    0.01 |         - |         - |         - |   83296 B |      578.44 |
    | Libjxl     | Jxl/dice.jxl              | 1        | False       | 1      |    21.676 ms |     3.8847 ms |   0.2129 ms |  1.00 |    0.01 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | False       | 7      |    13.181 ms |     1.5161 ms |   0.0831 ms |  0.06 |    0.00 |         - |         - |         - |  124192 B |      862.44 |
    | Libjxl     | Jxl/dice.jxl              | 1        | False       | 7      |   221.027 ms |   330.8318 ms |  18.1340 ms |  1.00 |    0.10 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | True        | 1      |    14.916 ms |     3.6490 ms |   0.2000 ms |  0.42 |    0.04 |         - |         - |         - |  104464 B |      725.44 |
    | Libjxl     | Jxl/dice.jxl              | 1        | True        | 1      |    35.500 ms |    74.1526 ms |   4.0646 ms |  1.01 |    0.14 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | True        | 7      |    14.276 ms |     4.2716 ms |   0.2341 ms |  0.06 |    0.00 |         - |         - |         - |  150688 B |    1,046.44 |
    | Libjxl     | Jxl/dice.jxl              | 1        | True        | 7      |   237.424 ms |   129.0155 ms |   7.0718 ms |  1.00 |    0.04 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | False       | 1      |     6.868 ms |     0.5650 ms |   0.0310 ms |  0.31 |    0.00 |         - |         - |         - |    5784 B |       40.17 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | False       | 1      |    21.997 ms |     1.2291 ms |   0.0674 ms |  1.00 |    0.00 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | False       | 7      |   101.353 ms |    51.9547 ms |   2.8478 ms |  0.22 |    0.01 |         - |         - |         - |  268008 B |    1,861.17 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | False       | 7      |   462.933 ms |   174.7789 ms |   9.5802 ms |  1.00 |    0.03 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | True        | 1      |    70.815 ms |     3.7398 ms |   0.2050 ms |  0.51 |    0.00 |         - |         - |         - |  436248 B |    3,029.50 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | True        | 1      |   139.148 ms |     5.1158 ms |   0.2804 ms |  1.00 |    0.00 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | True        | 7      |   112.259 ms |    48.9724 ms |   2.6843 ms |  0.13 |    0.00 |         - |         - |         - |  539928 B |    3,749.50 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | True        | 7      |   893.584 ms |   279.9671 ms |  15.3459 ms |  1.00 |    0.02 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | False       | 1      |    43.380 ms |     9.2360 ms |   0.5063 ms |  0.54 |    0.01 |         - |         - |         - |  250648 B |    1,740.61 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | False       | 1      |    80.200 ms |     4.9012 ms |   0.2687 ms |  1.00 |    0.00 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | False       | 7      |    53.096 ms |    16.0813 ms |   0.8815 ms |  0.06 |    0.00 |         - |         - |         - |  321640 B |    2,233.61 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | False       | 7      |   866.252 ms |   849.3004 ms |  46.5530 ms |  1.00 |    0.07 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | True        | 1      |    56.012 ms |     9.7797 ms |   0.5361 ms |  0.46 |    0.00 |         - |         - |         - |  250939 B |    1,742.63 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | True        | 1      |   120.885 ms |     4.1904 ms |   0.2297 ms |  1.00 |    0.00 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | True        | 7      |    68.486 ms |    18.5364 ms |   1.0160 ms |  0.07 |    0.00 |         - |         - |         - |  325096 B |    2,257.61 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | True        | 7      |   954.031 ms |   367.3484 ms |  20.1356 ms |  1.00 |    0.03 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | False       | 1      |     9.931 ms |     0.7518 ms |   0.0412 ms |  0.26 |    0.01 |         - |         - |         - |    5784 B |       40.17 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | False       | 1      |    38.240 ms |    26.8396 ms |   1.4712 ms |  1.00 |    0.05 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | False       | 7      |    79.511 ms |    22.7548 ms |   1.2473 ms |  0.03 |    0.00 |         - |         - |         - |  365208 B |    2,536.17 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | False       | 7      | 2,445.623 ms |    83.6316 ms |   4.5841 ms |  1.00 |    0.00 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | True        | 1      |    82.607 ms |    21.8710 ms |   1.1988 ms |  0.48 |    0.01 |         - |         - |         - |  340744 B |    2,366.28 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | True        | 1      |   171.506 ms |    27.1490 ms |   1.4881 ms |  1.00 |    0.01 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | True        | 7      |    91.310 ms |    34.0987 ms |   1.8691 ms |  0.03 |    0.00 |         - |         - |         - |  556024 B |    3,861.28 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | True        | 7      | 2,787.022 ms |   698.4258 ms |  38.2831 ms |  1.00 |    0.02 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | False       | 1      |    44.337 ms |    15.2658 ms |   0.8368 ms |  0.63 |    0.02 |         - |         - |         - |  196008 B |    1,361.17 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | False       | 1      |    70.770 ms |    32.5092 ms |   1.7819 ms |  1.00 |    0.03 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | False       | 7      |    72.828 ms |   138.5487 ms |   7.5943 ms |  0.10 |    0.01 | 1000.0000 | 1000.0000 | 1000.0000 |  255842 B |    1,776.68 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | False       | 7      |   733.230 ms |   428.7585 ms |  23.5017 ms |  1.00 |    0.04 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | True        | 1      |    52.197 ms |    23.0057 ms |   1.2610 ms |  0.51 |    0.01 |         - |         - |         - |  216744 B |    1,505.17 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | True        | 1      |   103.136 ms |    43.5625 ms |   2.3878 ms |  1.00 |    0.03 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | True        | 7      |    74.511 ms |    39.5711 ms |   2.1690 ms |  0.09 |    0.00 |  500.0000 |  500.0000 |  500.0000 |  291952 B |    2,027.44 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | True        | 7      |   790.771 ms |    26.3003 ms |   1.4416 ms |  1.00 |    0.00 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | False       | 1      |    18.194 ms |     3.2548 ms |   0.1784 ms |  0.24 |    0.00 |         - |         - |         - |    5784 B |       38.30 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | False       | 1      |    76.962 ms |     3.5263 ms |   0.1933 ms |  1.00 |    0.00 |         - |         - |         - |     151 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | False       | 7      |   151.893 ms |    30.7386 ms |   1.6849 ms |  0.05 |    0.00 |         - |         - |         - |  562200 B |    3,904.17 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | False       | 7      | 3,197.032 ms | 2,021.1106 ms | 110.7839 ms |  1.00 |    0.04 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | True        | 1      |   142.595 ms |    21.3880 ms |   1.1724 ms |  0.50 |    0.02 |         - |         - |         - |  522064 B |    3,625.44 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | True        | 1      |   288.304 ms |   189.2371 ms |  10.3727 ms |  1.00 |    0.04 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | True        | 7      |   164.546 ms |   123.0256 ms |   6.7434 ms |  0.03 |    0.00 |         - |         - |         - |  887360 B |    6,162.22 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | True        | 7      | 5,801.781 ms |   479.4668 ms |  26.2812 ms |  1.00 |    0.01 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | False       | 1      |    83.360 ms |    53.7045 ms |   2.9437 ms |  0.62 |    0.02 |         - |         - |         - |  296436 B |    2,058.58 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | False       | 1      |   134.546 ms |    22.9804 ms |   1.2596 ms |  1.00 |    0.01 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | False       | 7      |   114.413 ms |    54.2449 ms |   2.9733 ms |  0.08 |    0.00 | 1000.0000 | 1000.0000 | 1000.0000 |  386800 B |    2,686.11 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | False       | 7      | 1,353.871 ms |   139.7637 ms |   7.6609 ms |  1.00 |    0.01 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | True        | 1      |   107.474 ms |    30.9455 ms |   1.6962 ms |  0.55 |    0.01 |         - |         - |         - |  317172 B |    2,202.58 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | True        | 1      |   196.066 ms |    34.0613 ms |   1.8670 ms |  1.00 |    0.01 |         - |         - |         - |     144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | True        | 7      |   139.141 ms |    39.6387 ms |   2.1727 ms |  0.09 |    0.00 | 1000.0000 | 1000.0000 | 1000.0000 |  437480 B |    3,038.06 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | True        | 7      | 1,505.959 ms |   152.0187 ms |   8.3327 ms |  1.00 |    0.01 |         - |         - |         - |     144 B |        1.00 |
    */
}
