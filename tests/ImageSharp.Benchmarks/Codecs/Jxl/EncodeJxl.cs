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
        this.pixels = new Rgba32[decoded.Width * decoded.Height];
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

            // The managed progressive option also writes the groups center first, writes no patches, and writes lossy DC in an LF frame.
            if (this.Progressive)
            {
                Check(NativeJxl.JxlEncoderFrameSettingsSetOption(settings, JxlEncoderFrameSettingId.JXL_ENC_FRAME_SETTING_GROUP_ORDER, 1));
                Check(NativeJxl.JxlEncoderFrameSettingsSetOption(settings, JxlEncoderFrameSettingId.JXL_ENC_FRAME_SETTING_PATCHES, 0));
                if (this.Distance > 0)
                {
                    Check(NativeJxl.JxlEncoderFrameSettingsSetOption(settings, JxlEncoderFrameSettingId.JXL_ENC_FRAME_SETTING_PROGRESSIVE_DC, 1));
                }
            }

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
                    nuint length = (nuint)this.pixels.Length * (nuint)Unsafe.SizeOf<Rgba32>();
                    Check(NativeJxl.JxlEncoderAddImageFrame(settings, &format, input, length));
                    NativeJxl.JxlEncoderCloseInput(native);
                    while (true)
                    {
                        byte* next = storage;
                        nuint available = (nuint)buffer.Length;
                        JxlEncoderStatus status = NativeJxl.JxlEncoderProcessOutput(native, &next, &available);
                        output.Write(buffer[..(buffer.Length - (int)available)]);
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

    /* Results 03.12.2026
    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10075)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.100
    [Host]     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
    Job-RCQXAA : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
    Arguments=/p:DebugType=portable  IterationCount=3  LaunchCount=1
    WarmupCount=3

    | Method     | TestImage                 | Distance | Progressive | Effort | Mean           | Error          | StdDev        | Ratio | RatioSD | Gen0       | Gen1       | Gen2       | Allocated  | Alloc Ratio |
    |----------- |-------------------------- |--------- |------------ |------- |---------------:|---------------:|--------------:|------:|--------:|-----------:|-----------:|-----------:|-----------:|------------:|
    | ImageSharp | Jxl/dice.jxl              | 0        | False       | 1      |       2.403 ms |      0.1091 ms |     0.0060 ms |  0.29 |    0.00 |          - |          - |          - |     5848 B |       40.61 |
    | Libjxl     | Jxl/dice.jxl              | 0        | False       | 1      |       8.360 ms |      1.8130 ms |     0.0994 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | False       | 2      |      15.055 ms |      1.3621 ms |     0.0747 ms |  0.59 |    0.00 |          - |          - |          - |   194576 B |    1,351.22 |
    | Libjxl     | Jxl/dice.jxl              | 0        | False       | 2      |      25.438 ms |      1.5977 ms |     0.0876 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | False       | 3      |      46.276 ms |      3.3874 ms |     0.1857 ms |  0.78 |    0.00 |          - |          - |          - |   198176 B |    1,376.22 |
    | Libjxl     | Jxl/dice.jxl              | 0        | False       | 3      |      59.659 ms |      5.3163 ms |     0.2914 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | False       | 4      |     139.754 ms |    473.8350 ms |    25.9725 ms |  0.91 |    0.16 |          - |          - |          - |   224640 B |    1,560.00 |
    | Libjxl     | Jxl/dice.jxl              | 0        | False       | 4      |     154.094 ms |    212.2509 ms |    11.6342 ms |  1.00 |    0.09 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | False       | 5      |     148.380 ms |     16.6737 ms |     0.9139 ms |  0.64 |    0.02 |          - |          - |          - |   269192 B |    1,869.39 |
    | Libjxl     | Jxl/dice.jxl              | 0        | False       | 5      |     232.787 ms |    136.4488 ms |     7.4792 ms |  1.00 |    0.04 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | False       | 6      |     204.679 ms |    259.1636 ms |    14.2056 ms |  0.73 |    0.04 |          - |          - |          - |   273952 B |    1,902.44 |
    | Libjxl     | Jxl/dice.jxl              | 0        | False       | 6      |     281.942 ms |     50.4716 ms |     2.7665 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | False       | 7      |     287.619 ms |     49.1769 ms |     2.6956 ms |  0.68 |    0.01 |          - |          - |          - |   291816 B |    2,026.50 |
    | Libjxl     | Jxl/dice.jxl              | 0        | False       | 7      |     423.448 ms |     13.2616 ms |     0.7269 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | False       | 8      |     606.725 ms |    225.1571 ms |    12.3416 ms |  0.48 |    0.01 |          - |          - |          - |   345200 B |    2,397.22 |
    | Libjxl     | Jxl/dice.jxl              | 0        | False       | 8      |   1,255.794 ms |     90.8838 ms |     4.9816 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | False       | 9      |   1,645.870 ms |    217.5189 ms |    11.9229 ms |  0.54 |    0.00 |          - |          - |          - |   371864 B |    2,582.39 |
    | Libjxl     | Jxl/dice.jxl              | 0        | False       | 9      |   3,031.867 ms |    185.2234 ms |    10.1527 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | False       | 10     |   6,857.108 ms |  3,533.6821 ms |   193.6930 ms |  0.40 |    0.01 | 12000.0000 | 12000.0000 | 12000.0000 |   200888 B |      465.02 |
    | Libjxl     | Jxl/dice.jxl              | 0        | False       | 10     |  17,329.479 ms |    797.6944 ms |    43.7243 ms |  1.00 |    0.00 |          - |          - |          - |      432 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | True        | 1      |      18.461 ms |      2.6649 ms |     0.1461 ms |  0.51 |    0.00 |          - |          - |          - |   463384 B |    3,217.94 |
    | Libjxl     | Jxl/dice.jxl              | 0        | True        | 1      |      36.404 ms |      3.3805 ms |     0.1853 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | True        | 2      |      18.608 ms |      1.0806 ms |     0.0592 ms |  0.53 |    0.01 |          - |          - |          - |   463384 B |    3,217.94 |
    | Libjxl     | Jxl/dice.jxl              | 0        | True        | 2      |      35.345 ms |      8.7380 ms |     0.4790 ms |  1.00 |    0.02 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | True        | 3      |      51.386 ms |      5.6898 ms |     0.3119 ms |  0.73 |    0.01 |          - |          - |          - |   462808 B |    3,213.94 |
    | Libjxl     | Jxl/dice.jxl              | 0        | True        | 3      |      70.725 ms |     21.7837 ms |     1.1940 ms |  1.00 |    0.02 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | True        | 4      |      83.341 ms |     66.0197 ms |     3.6188 ms |  0.66 |    0.04 |          - |          - |          - |   505304 B |    3,509.06 |
    | Libjxl     | Jxl/dice.jxl              | 0        | True        | 4      |     126.319 ms |    106.2475 ms |     5.8238 ms |  1.00 |    0.06 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | True        | 5      |     188.983 ms |    123.3301 ms |     6.7601 ms |  0.98 |    0.03 |  1000.0000 |  1000.0000 |  1000.0000 |   558712 B |    3,879.94 |
    | Libjxl     | Jxl/dice.jxl              | 0        | True        | 5      |     193.196 ms |     27.3326 ms |     1.4982 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | True        | 6      |     210.987 ms |    104.3022 ms |     5.7172 ms |  0.36 |    0.01 |  1000.0000 |  1000.0000 |  1000.0000 |   616464 B |    4,281.00 |
    | Libjxl     | Jxl/dice.jxl              | 0        | True        | 6      |     583.959 ms |     79.1405 ms |     4.3380 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | True        | 7      |     254.881 ms |     12.4831 ms |     0.6842 ms |  0.39 |    0.00 |  1000.0000 |  1000.0000 |  1000.0000 |   631016 B |    4,382.06 |
    | Libjxl     | Jxl/dice.jxl              | 0        | True        | 7      |     645.712 ms |     47.5795 ms |     2.6080 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | True        | 8      |     422.454 ms |      9.6581 ms |     0.5294 ms |  0.40 |    0.00 |  1000.0000 |  1000.0000 |  1000.0000 |   678256 B |    4,710.11 |
    | Libjxl     | Jxl/dice.jxl              | 0        | True        | 8      |   1,056.167 ms |     90.8973 ms |     4.9824 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | True        | 9      |   1,299.960 ms |  1,047.4578 ms |    57.4147 ms |  0.68 |    0.03 |  1000.0000 |  1000.0000 |  1000.0000 |   708088 B |    4,917.28 |
    | Libjxl     | Jxl/dice.jxl              | 0        | True        | 9      |   1,905.088 ms |  1,377.4795 ms |    75.5043 ms |  1.00 |    0.05 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | True        | 10     |   1,525.364 ms |    249.8310 ms |    13.6941 ms |  0.79 |    0.01 |  9000.0000 |  9000.0000 |  9000.0000 |   247344 B |    1,717.67 |
    | Libjxl     | Jxl/dice.jxl              | 0        | True        | 10     |   1,935.061 ms |    122.2068 ms |     6.6986 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | False       | 1      |      12.140 ms |     16.0748 ms |     0.8811 ms |  0.58 |    0.04 |   921.8750 |   921.8750 |   921.8750 |   215631 B |    1,497.44 |
    | Libjxl     | Jxl/dice.jxl              | 1        | False       | 1      |      20.973 ms |      1.6258 ms |     0.0891 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | False       | 2      |      11.408 ms |      0.9974 ms |     0.0547 ms |  0.55 |    0.00 |   921.8750 |   921.8750 |   921.8750 |   215558 B |    1,496.93 |
    | Libjxl     | Jxl/dice.jxl              | 1        | False       | 2      |      20.920 ms |      3.1257 ms |     0.1713 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | False       | 3      |      21.121 ms |      0.7647 ms |     0.0419 ms |  0.65 |    0.01 |  1000.0000 |  1000.0000 |  1000.0000 |   210726 B |    1,463.38 |
    | Libjxl     | Jxl/dice.jxl              | 1        | False       | 3      |      32.300 ms |      5.8548 ms |     0.3209 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | False       | 4      |      34.762 ms |      1.7171 ms |     0.0941 ms |  0.75 |    0.01 |          - |          - |          - |   229624 B |    1,551.51 |
    | Libjxl     | Jxl/dice.jxl              | 1        | False       | 4      |      46.284 ms |     10.4515 ms |     0.5729 ms |  1.00 |    0.02 |          - |          - |          - |      148 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | False       | 5      |     142.556 ms |    296.7524 ms |    16.2660 ms |  1.30 |    0.13 |          - |          - |          - |   259128 B |    1,799.50 |
    | Libjxl     | Jxl/dice.jxl              | 1        | False       | 5      |     109.642 ms |     14.0658 ms |     0.7710 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | False       | 6      |     161.862 ms |    214.9862 ms |    11.7841 ms |  0.97 |    0.06 |          - |          - |          - |   272336 B |    1,891.22 |
    | Libjxl     | Jxl/dice.jxl              | 1        | False       | 6      |     167.366 ms |     17.2174 ms |     0.9437 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | False       | 7      |     232.776 ms |    900.3705 ms |    49.3523 ms |  1.14 |    0.21 |          - |          - |          - |   277528 B |    1,927.28 |
    | Libjxl     | Jxl/dice.jxl              | 1        | False       | 7      |     204.809 ms |     10.6039 ms |     0.5812 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | False       | 8      |     399.577 ms |    466.2605 ms |    25.5573 ms |  0.50 |    0.03 |  1000.0000 |  1000.0000 |  1000.0000 |   206576 B |    1,434.56 |
    | Libjxl     | Jxl/dice.jxl              | 1        | False       | 8      |     791.948 ms |     18.0298 ms |     0.9883 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | False       | 9      |     594.759 ms |    470.7423 ms |    25.8030 ms |  0.50 |    0.02 |  1000.0000 |  1000.0000 |  1000.0000 |   230448 B |    1,600.33 |
    | Libjxl     | Jxl/dice.jxl              | 1        | False       | 9      |   1,195.388 ms |    334.1840 ms |    18.3178 ms |  1.00 |    0.02 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | False       | 10     |     596.980 ms |    484.4671 ms |    26.5553 ms |  0.50 |    0.02 |  1000.0000 |  1000.0000 |  1000.0000 |   230448 B |    1,600.33 |
    | Libjxl     | Jxl/dice.jxl              | 1        | False       | 10     |   1,199.650 ms |     36.8147 ms |     2.0179 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | True        | 1      |      19.295 ms |      3.0437 ms |     0.1668 ms |  0.65 |    0.01 |  3000.0000 |  3000.0000 |  3000.0000 |   135006 B |      937.54 |
    | Libjxl     | Jxl/dice.jxl              | 1        | True        | 1      |      29.744 ms |      5.6092 ms |     0.3075 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | True        | 2      |      19.449 ms |      1.1894 ms |     0.0652 ms |  0.65 |    0.03 |  3000.0000 |  3000.0000 |  3000.0000 |   133560 B |      927.50 |
    | Libjxl     | Jxl/dice.jxl              | 1        | True        | 2      |      30.099 ms |     25.8816 ms |     1.4187 ms |  1.00 |    0.06 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | True        | 3      |      28.119 ms |      1.9810 ms |     0.1086 ms |  0.72 |    0.01 |  3000.0000 |  3000.0000 |  3000.0000 |   143923 B |      999.47 |
    | Libjxl     | Jxl/dice.jxl              | 1        | True        | 3      |      39.290 ms |      8.1655 ms |     0.4476 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | True        | 4      |      34.343 ms |      4.4010 ms |     0.2412 ms |  0.63 |    0.00 |   466.6667 |   466.6667 |   466.6667 |   150884 B |    1,047.81 |
    | Libjxl     | Jxl/dice.jxl              | 1        | True        | 4      |      54.837 ms |      3.6339 ms |     0.1992 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | True        | 5      |     122.535 ms |    394.5504 ms |    21.6266 ms |  1.02 |    0.16 |          - |          - |          - |   171200 B |    1,188.89 |
    | Libjxl     | Jxl/dice.jxl              | 1        | True        | 5      |     119.718 ms |     26.6385 ms |     1.4601 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | True        | 6      |     160.011 ms |    169.0222 ms |     9.2647 ms |  0.87 |    0.04 |          - |          - |          - |   178792 B |    1,241.61 |
    | Libjxl     | Jxl/dice.jxl              | 1        | True        | 6      |     182.904 ms |     40.0446 ms |     2.1950 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | True        | 7      |     220.499 ms |    539.9446 ms |    29.5962 ms |  0.98 |    0.11 |  1000.0000 |  1000.0000 |  1000.0000 |   193040 B |    1,340.56 |
    | Libjxl     | Jxl/dice.jxl              | 1        | True        | 7      |     225.025 ms |     32.0249 ms |     1.7554 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | True        | 8      |     342.217 ms |    508.2177 ms |    27.8571 ms |  0.47 |    0.03 |          - |          - |          - |   283256 B |    1,967.06 |
    | Libjxl     | Jxl/dice.jxl              | 1        | True        | 8      |     734.846 ms |     16.5020 ms |     0.9045 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | True        | 9      |     527.180 ms |    170.9971 ms |     9.3729 ms |  0.47 |    0.01 |  1000.0000 |  1000.0000 |  1000.0000 |   319744 B |    2,220.44 |
    | Libjxl     | Jxl/dice.jxl              | 1        | True        | 9      |   1,118.634 ms |    213.7191 ms |    11.7147 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | True        | 10     |     518.052 ms |    579.9265 ms |    31.7877 ms |  0.46 |    0.02 |  1000.0000 |  1000.0000 |  1000.0000 |   320896 B |    2,228.44 |
    | Libjxl     | Jxl/dice.jxl              | 1        | True        | 10     |   1,132.997 ms |     80.5815 ms |     4.4169 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | False       | 1      |       7.076 ms |      0.5063 ms |     0.0278 ms |  0.33 |    0.00 |          - |          - |          - |     5848 B |       40.61 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | False       | 1      |      21.393 ms |      3.0136 ms |     0.1652 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | False       | 2      |      52.830 ms |      0.3663 ms |     0.0201 ms |  0.55 |    0.01 |          - |          - |          - |   710010 B |    4,930.62 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | False       | 2      |      96.168 ms |     25.5237 ms |     1.3990 ms |  1.00 |    0.02 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | False       | 3      |     185.413 ms |      7.0386 ms |     0.3858 ms |  0.73 |    0.02 |          - |          - |          - |   664360 B |    4,613.61 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | False       | 3      |     255.635 ms |    141.2717 ms |     7.7436 ms |  1.00 |    0.04 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | False       | 4      |     446.046 ms |     60.9073 ms |     3.3385 ms |  0.82 |    0.02 |          - |          - |          - |   660968 B |    4,590.06 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | False       | 4      |     544.792 ms |    203.3806 ms |    11.1480 ms |  1.00 |    0.02 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | False       | 5      |     173.016 ms |     24.6342 ms |     1.3503 ms |  0.42 |    0.05 |          - |          - |          - |   763408 B |    5,301.44 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | False       | 5      |     414.497 ms |  1,207.1751 ms |    66.1693 ms |  1.02 |    0.19 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | False       | 6      |     197.809 ms |    133.9384 ms |     7.3416 ms |  0.51 |    0.02 |          - |          - |          - |   803592 B |    5,580.50 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | False       | 6      |     385.971 ms |    107.0871 ms |     5.8698 ms |  1.00 |    0.02 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | False       | 7      |     225.555 ms |     54.5764 ms |     2.9915 ms |  0.51 |    0.01 |          - |          - |          - |   843776 B |    5,859.56 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | False       | 7      |     446.374 ms |     77.9366 ms |     4.2720 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | False       | 8      |   1,191.814 ms |    104.7635 ms |     5.7424 ms |  0.54 |    0.00 |          - |          - |          - |  1132432 B |    7,864.11 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | False       | 8      |   2,218.667 ms |    278.7916 ms |    15.2815 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | False       | 9      |   2,809.787 ms |     37.1552 ms |     2.0366 ms |  0.59 |    0.00 |          - |          - |          - |  1304392 B |    9,058.28 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | False       | 9      |   4,732.692 ms |    172.9773 ms |     9.4815 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | False       | 10     |  20,910.913 ms |  1,641.2383 ms |    89.9618 ms |  0.83 |    0.00 | 22000.0000 | 22000.0000 | 22000.0000 |  1711880 B |    2,377.61 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | False       | 10     |  25,285.823 ms |    545.0022 ms |    29.8734 ms |  1.00 |    0.00 |          - |          - |          - |      720 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | True        | 1      |      54.113 ms |      8.0750 ms |     0.4426 ms |  0.38 |    0.00 |          - |          - |          - |  1477616 B |   10,261.22 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | True        | 1      |     140.683 ms |     28.2314 ms |     1.5475 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | True        | 2      |      53.713 ms |      6.6161 ms |     0.3627 ms |  0.38 |    0.00 |          - |          - |          - |  1477621 B |   10,261.26 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | True        | 2      |     139.985 ms |      3.4180 ms |     0.1874 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | True        | 3      |     191.163 ms |     20.4021 ms |     1.1183 ms |  0.65 |    0.01 |          - |          - |          - |  1456880 B |   10,117.22 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | True        | 3      |     292.723 ms |     43.4226 ms |     2.3801 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | True        | 4      |     281.489 ms |     34.1754 ms |     1.8733 ms |  0.64 |    0.02 |          - |          - |          - |  1460384 B |   10,141.56 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | True        | 4      |     439.301 ms |    297.3263 ms |    16.2975 ms |  1.00 |    0.05 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | True        | 5      |     394.385 ms |     22.4039 ms |     1.2280 ms |  0.63 |    0.00 |          - |          - |          - |  1605984 B |   11,152.67 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | True        | 5      |     624.072 ms |     64.2804 ms |     3.5234 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | True        | 6      |     485.925 ms |    316.3627 ms |    17.3409 ms |  0.63 |    0.02 |          - |          - |          - |  1838120 B |   12,764.72 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | True        | 6      |     774.043 ms |     95.7987 ms |     5.2510 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | True        | 7      |     556.620 ms |    142.9892 ms |     7.8377 ms |  0.66 |    0.01 |          - |          - |          - |  1834672 B |   12,740.78 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | True        | 7      |     838.100 ms |    111.4176 ms |     6.1072 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | True        | 8      |     858.083 ms |    206.1363 ms |    11.2990 ms |  0.48 |    0.02 |          - |          - |          - |  1929720 B |      157.35 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | True        | 8      |   1,798.633 ms |  1,209.5323 ms |    66.2985 ms |  1.00 |    0.05 |          - |          - |          - |    12264 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | True        | 9      |   1,610.596 ms |     65.7440 ms |     3.6036 ms |  0.56 |    0.00 |          - |          - |          - |  2079528 B |   14,441.17 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | True        | 9      |   2,885.342 ms |    470.3953 ms |    25.7840 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 0        | True        | 10     |   4,946.201 ms |    295.8637 ms |    16.2173 ms |  0.85 |    0.01 | 20000.0000 | 20000.0000 | 20000.0000 |   512624 B |    3,559.89 |
    | Libjxl     | Jxl/has_permutation.jxl   | 0        | True        | 10     |   5,793.684 ms |    948.6814 ms |    52.0004 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | False       | 1      |      36.382 ms |      5.0860 ms |     0.2788 ms |  0.47 |    0.00 |  1500.0000 |  1500.0000 |  1500.0000 |   472505 B |    3,281.28 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | False       | 1      |      77.334 ms |      3.8007 ms |     0.2083 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | False       | 2      |      36.126 ms |      8.1186 ms |     0.4450 ms |  0.46 |    0.01 |  1500.0000 |  1500.0000 |  1500.0000 |   472541 B |    3,281.53 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | False       | 2      |      78.112 ms |     30.4576 ms |     1.6695 ms |  1.00 |    0.03 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | False       | 3      |      78.411 ms |      6.3989 ms |     0.3507 ms |  0.66 |    0.01 |  2000.0000 |  2000.0000 |  2000.0000 |   496424 B |    3,447.39 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | False       | 3      |     119.172 ms |     23.4702 ms |     1.2865 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | False       | 4      |      99.566 ms |     16.3441 ms |     0.8959 ms |  0.72 |    0.01 |  2000.0000 |  2000.0000 |  2000.0000 |   510888 B |    3,547.83 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | False       | 4      |     137.558 ms |     11.7277 ms |     0.6428 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | False       | 5      |     359.468 ms |    366.5727 ms |    20.0931 ms |  0.91 |    0.04 |  2000.0000 |  2000.0000 |  2000.0000 |   523976 B |    3,638.72 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | False       | 5      |     394.981 ms |     53.8196 ms |     2.9500 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | False       | 6      |     591.522 ms |    139.8778 ms |     7.6672 ms |  0.81 |    0.07 |  2000.0000 |  2000.0000 |  2000.0000 |   546400 B |    3,794.44 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | False       | 6      |     733.308 ms |  1,344.0325 ms |    73.6710 ms |  1.01 |    0.12 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | False       | 7      |     620.008 ms |    363.4104 ms |    19.9198 ms |  0.76 |    0.02 |  2000.0000 |  2000.0000 |  2000.0000 |   547056 B |    3,799.00 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | False       | 7      |     819.111 ms |     30.8938 ms |     1.6934 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | False       | 8      |   1,121.791 ms |    641.9713 ms |    35.1886 ms |  0.40 |    0.01 |  5000.0000 |  5000.0000 |  5000.0000 |   278520 B |    1,934.17 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | False       | 8      |   2,815.983 ms |     89.1866 ms |     4.8886 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | False       | 9      |   1,671.925 ms |    731.7499 ms |    40.1097 ms |  0.40 |    0.01 | 12000.0000 | 12000.0000 | 12000.0000 |   334240 B |    2,321.11 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | False       | 9      |   4,195.093 ms |    399.9586 ms |    21.9231 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | False       | 10     |   1,673.596 ms |    397.3436 ms |    21.7797 ms |  0.40 |    0.00 | 12000.0000 | 12000.0000 | 12000.0000 |   333976 B |    2,319.28 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | False       | 10     |   4,183.218 ms |    247.4249 ms |    13.5622 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | True        | 1      |     118.272 ms |    487.6976 ms |    26.7324 ms |  0.97 |    0.19 |  3000.0000 |  3000.0000 |  3000.0000 |   219776 B |    1,526.22 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | True        | 1      |     121.838 ms |     35.1195 ms |     1.9250 ms |  1.00 |    0.02 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | True        | 2      |      75.548 ms |     27.0335 ms |     1.4818 ms |  0.63 |    0.01 |  3000.0000 |  3000.0000 |  3000.0000 |   219776 B |    1,526.22 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | True        | 2      |     119.044 ms |      3.2453 ms |     0.1779 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | True        | 3      |     109.464 ms |    239.0297 ms |    13.1020 ms |  0.69 |    0.07 |  3000.0000 |  3000.0000 |  3000.0000 |   242052 B |    1,680.92 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | True        | 3      |     158.425 ms |     28.6806 ms |     1.5721 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | True        | 4      |     159.244 ms |    364.9711 ms |    20.0053 ms |  0.76 |    0.08 |  3000.0000 |  3000.0000 |  3000.0000 |   271840 B |    1,887.78 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | True        | 4      |     210.039 ms |     20.5011 ms |     1.1237 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | True        | 5      |     401.346 ms |    273.3439 ms |    14.9829 ms |  0.84 |    0.03 |  3000.0000 |  3000.0000 |  3000.0000 |   297568 B |    2,066.44 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | True        | 5      |     477.158 ms |     94.3000 ms |     5.1689 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | True        | 6      |     633.705 ms |    482.0222 ms |    26.4213 ms |  0.84 |    0.03 |  3000.0000 |  3000.0000 |  3000.0000 |   318112 B |    2,209.11 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | True        | 6      |     758.284 ms |     24.1125 ms |     1.3217 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | True        | 7      |     675.181 ms |    261.6542 ms |    14.3422 ms |  0.74 |    0.01 |  3000.0000 |  3000.0000 |  3000.0000 |   319880 B |    2,221.39 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | True        | 7      |     915.246 ms |     36.0731 ms |     1.9773 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | True        | 8      |   1,079.050 ms |    382.0384 ms |    20.9408 ms |  0.36 |    0.02 |  5000.0000 |  5000.0000 |  5000.0000 |   553632 B |    3,844.67 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | True        | 8      |   2,972.034 ms |  2,595.3518 ms |   142.2600 ms |  1.00 |    0.06 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | True        | 9      |   1,611.910 ms |    498.9709 ms |    27.3503 ms |  0.36 |    0.02 | 12000.0000 | 12000.0000 | 12000.0000 |   583304 B |    4,050.72 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | True        | 9      |   4,508.345 ms |  6,080.0184 ms |   333.2663 ms |  1.00 |    0.09 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   | 1        | True        | 10     |   1,616.777 ms |    298.7834 ms |    16.3773 ms |  0.39 |    0.00 | 12000.0000 | 12000.0000 | 12000.0000 |   595864 B |    4,137.94 |
    | Libjxl     | Jxl/has_permutation.jxl   | 1        | True        | 10     |   4,160.491 ms |    253.5066 ms |    13.8955 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | False       | 1      |       9.588 ms |      0.6193 ms |     0.0339 ms |  0.26 |    0.00 |          - |          - |          - |     5848 B |       40.61 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | False       | 1      |      36.439 ms |      5.9870 ms |     0.3282 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | False       | 2      |      66.371 ms |     51.1418 ms |     2.8033 ms |  0.60 |    0.02 |          - |          - |          - |   645000 B |    4,479.17 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | False       | 2      |     110.865 ms |     23.1559 ms |     1.2693 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | False       | 3      |     184.520 ms |     10.6515 ms |     0.5838 ms |  0.80 |    0.00 |          - |          - |          - |   645288 B |    4,481.17 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | False       | 3      |     231.257 ms |     11.5809 ms |     0.6348 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | False       | 4      |     410.864 ms |    249.6903 ms |    13.6864 ms |  0.84 |    0.02 |          - |          - |          - |   809592 B |    5,622.17 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | False       | 4      |     491.101 ms |     73.3923 ms |     4.0229 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | False       | 5      |     593.178 ms |    126.9058 ms |     6.9561 ms |  0.72 |    0.01 |          - |          - |          - |   937904 B |    6,513.22 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | False       | 5      |     818.426 ms |     28.6809 ms |     1.5721 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | False       | 6      |     833.887 ms |     80.6303 ms |     4.4196 ms |  0.67 |    0.03 |          - |          - |          - |   951016 B |    6,604.28 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | False       | 6      |   1,243.346 ms |  1,336.3594 ms |    73.2504 ms |  1.00 |    0.07 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | False       | 7      |   1,516.370 ms |    308.2123 ms |    16.8942 ms |  0.64 |    0.01 |          - |          - |          - |   989784 B |    6,873.50 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | False       | 7      |   2,354.306 ms |    213.9631 ms |    11.7280 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | False       | 8      |   3,089.376 ms |    719.2117 ms |    39.4224 ms |  0.41 |    0.00 |          - |          - |          - |  1140912 B |    7,923.00 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | False       | 8      |   7,538.631 ms |    655.8275 ms |    35.9481 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | False       | 9      |   7,651.634 ms |    258.1911 ms |    14.1523 ms |  0.46 |    0.00 |  1000.0000 |  1000.0000 |  1000.0000 |  1214896 B |    2,812.26 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | False       | 9      |  16,675.947 ms |  1,056.7853 ms |    57.9260 ms |  1.00 |    0.00 |          - |          - |          - |      432 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | False       | 10     |  25,104.598 ms |  3,590.1252 ms |   196.7869 ms |  0.55 |    0.01 | 19000.0000 | 19000.0000 | 19000.0000 |  1473600 B |    1,461.90 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | False       | 10     |  45,318.491 ms |  6,558.9382 ms |   359.5175 ms |  1.00 |    0.01 |          - |          - |          - |     1008 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | True        | 1      |      83.162 ms |     14.6086 ms |     0.8007 ms |  0.50 |    0.01 |          - |          - |          - |  1460832 B |   10,144.67 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | True        | 1      |     166.239 ms |     20.2650 ms |     1.1108 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | True        | 2      |      83.313 ms |     24.9470 ms |     1.3674 ms |  0.50 |    0.01 |          - |          - |          - |  1460824 B |   10,144.61 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | True        | 2      |     166.146 ms |     12.8935 ms |     0.7067 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | True        | 3      |     205.308 ms |     23.9623 ms |     1.3135 ms |  0.72 |    0.01 |          - |          - |          - |  1445416 B |   10,037.61 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | True        | 3      |     284.455 ms |     35.7642 ms |     1.9604 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | True        | 4      |     313.165 ms |     15.5352 ms |     0.8515 ms |  0.64 |    0.00 |          - |          - |          - |  1631896 B |   11,332.61 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | True        | 4      |     489.380 ms |      6.9065 ms |     0.3786 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | True        | 5      |     485.633 ms |    632.0002 ms |    34.6421 ms |  0.66 |    0.04 |          - |          - |          - |  1860560 B |   12,920.56 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | True        | 5      |     737.334 ms |    323.2402 ms |    17.7179 ms |  1.00 |    0.03 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | True        | 6      |     669.899 ms |     83.5390 ms |     4.5791 ms |  0.29 |    0.01 |          - |          - |          - |  2026312 B |   14,071.61 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | True        | 6      |   2,348.298 ms |  2,376.7965 ms |   130.2802 ms |  1.00 |    0.07 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | True        | 7      |     970.555 ms |     59.6228 ms |     3.2681 ms |  0.35 |    0.00 |          - |          - |          - |  2063616 B |   14,330.67 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | True        | 7      |   2,769.547 ms |    739.5239 ms |    40.5358 ms |  1.00 |    0.02 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | True        | 8      |   1,840.584 ms |    137.8307 ms |     7.5550 ms |  0.38 |    0.00 |          - |          - |          - |  2172344 B |   15,085.72 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | True        | 8      |   4,868.889 ms |    794.7783 ms |    43.5645 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | True        | 9      |   5,150.438 ms |    306.2918 ms |    16.7889 ms |  0.58 |    0.01 |          - |          - |          - |  2218592 B |    5,135.63 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | True        | 9      |   8,846.382 ms |  1,608.7732 ms |    88.1823 ms |  1.00 |    0.01 |          - |          - |          - |      432 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | True        | 10     |   6,355.032 ms |    822.3243 ms |    45.0744 ms |  0.78 |    0.01 | 17000.0000 | 17000.0000 | 17000.0000 |   464240 B |    3,223.89 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | True        | 10     |   8,194.761 ms |    921.0670 ms |    50.4868 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | False       | 1      |      36.899 ms |     24.3430 ms |     1.3343 ms |  0.55 |    0.02 |  2000.0000 |  2000.0000 |  2000.0000 |   413099 B |    2,868.74 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | False       | 1      |      67.476 ms |     14.9092 ms |     0.8172 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | False       | 2      |      51.781 ms |    172.7332 ms |     9.4681 ms |  0.77 |    0.12 |  2000.0000 |  2000.0000 |  2000.0000 |   416396 B |    2,891.64 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | False       | 2      |      67.355 ms |     13.3340 ms |     0.7309 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | False       | 3      |     132.515 ms |    548.5633 ms |    30.0686 ms |  1.20 |    0.24 |  2000.0000 |  2000.0000 |  2000.0000 |   433024 B |    3,007.11 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | False       | 3      |     110.727 ms |     64.7777 ms |     3.5507 ms |  1.00 |    0.04 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | False       | 4      |      94.716 ms |     38.7737 ms |     2.1253 ms |  0.77 |    0.02 |  2000.0000 |  2000.0000 |  2000.0000 |   409916 B |    2,846.64 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | False       | 4      |     123.243 ms |     23.1785 ms |     1.2705 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | False       | 5      |     350.570 ms |     96.7413 ms |     5.3027 ms |  0.92 |    0.01 |  2000.0000 |  2000.0000 |  2000.0000 |   441632 B |    3,066.89 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | False       | 5      |     381.408 ms |     43.5404 ms |     2.3866 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | False       | 6      |     531.102 ms |    368.4230 ms |    20.1945 ms |  0.86 |    0.03 |  2000.0000 |  2000.0000 |  2000.0000 |   455696 B |    3,164.56 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | False       | 6      |     618.626 ms |     62.6725 ms |     3.4353 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | False       | 7      |     579.535 ms |    477.3336 ms |    26.1643 ms |  0.82 |    0.03 |  2000.0000 |  2000.0000 |  2000.0000 |   461896 B |    3,207.61 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | False       | 7      |     706.310 ms |     77.4471 ms |     4.2451 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | False       | 8      |   1,039.681 ms |  1,654.8843 ms |    90.7098 ms |  0.41 |    0.03 |  5000.0000 |  5000.0000 |  5000.0000 |   275016 B |    1,909.83 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | False       | 8      |   2,564.276 ms |    109.5557 ms |     6.0051 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | False       | 9      |   1,507.909 ms |    554.6868 ms |    30.4043 ms |  0.40 |    0.01 | 11000.0000 | 11000.0000 | 11000.0000 |   336600 B |    2,337.50 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | False       | 9      |   3,749.443 ms |    355.2392 ms |    19.4719 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | False       | 10     |   1,506.081 ms |  1,007.1313 ms |    55.2043 ms |  0.39 |    0.01 | 11000.0000 | 11000.0000 | 11000.0000 |   328624 B |    2,282.11 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | False       | 10     |   3,816.603 ms |  1,071.6059 ms |    58.7383 ms |  1.00 |    0.02 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | True        | 1      |      62.407 ms |     46.3438 ms |     2.5403 ms |  0.59 |    0.02 |  3333.3333 |  3333.3333 |  3333.3333 |   211480 B |    1,468.61 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | True        | 1      |     105.268 ms |     30.2715 ms |     1.6593 ms |  1.00 |    0.02 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | True        | 2      |      64.734 ms |     79.9736 ms |     4.3836 ms |  0.58 |    0.06 |  3500.0000 |  3500.0000 |  3500.0000 |   215984 B |    1,499.89 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | True        | 2      |     111.976 ms |    193.7529 ms |    10.6203 ms |  1.01 |    0.12 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | True        | 3      |     137.736 ms |    822.9904 ms |    45.1109 ms |  0.94 |    0.28 |  3000.0000 |  3000.0000 |  3000.0000 |   230192 B |    1,598.56 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | True        | 3      |     147.089 ms |    233.3677 ms |    12.7917 ms |  1.01 |    0.11 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | True        | 4      |     136.915 ms |    125.6700 ms |     6.8884 ms |  0.77 |    0.03 |  3000.0000 |  3000.0000 |  3000.0000 |   251856 B |    1,749.00 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | True        | 4      |     178.383 ms |     22.6990 ms |     1.2442 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | True        | 5      |     382.719 ms |     65.0906 ms |     3.5678 ms |  0.81 |    0.09 |  3000.0000 |  3000.0000 |  3000.0000 |   283248 B |    1,967.00 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | True        | 5      |     480.274 ms |  1,177.0148 ms |    64.5162 ms |  1.01 |    0.16 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | True        | 6      |     582.619 ms |    134.7195 ms |     7.3844 ms |  0.83 |    0.01 |  3000.0000 |  3000.0000 |  3000.0000 |   303584 B |    2,108.22 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | True        | 6      |     699.642 ms |    134.3122 ms |     7.3621 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | True        | 7      |     610.317 ms |    479.7930 ms |    26.2991 ms |  0.78 |    0.03 |  3000.0000 |  3000.0000 |  3000.0000 |   301664 B |    2,094.89 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | True        | 7      |     784.766 ms |     86.5909 ms |     4.7463 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | True        | 8      |     978.919 ms |    208.6495 ms |    11.4368 ms |  0.38 |    0.01 |  5000.0000 |  5000.0000 |  5000.0000 |   505288 B |    3,508.94 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | True        | 8      |   2,590.125 ms |  1,251.6868 ms |    68.6092 ms |  1.00 |    0.03 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | True        | 9      |   1,436.033 ms |    497.4329 ms |    27.2660 ms |  0.38 |    0.01 | 10000.0000 | 10000.0000 | 10000.0000 |   530432 B |    3,683.56 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | True        | 9      |   3,753.077 ms |    250.0387 ms |    13.7055 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | True        | 10     |   1,466.773 ms |    267.4632 ms |    14.6606 ms |  0.39 |    0.00 | 10000.0000 | 10000.0000 | 10000.0000 |   535376 B |    3,717.89 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | True        | 10     |   3,795.588 ms |    385.7329 ms |    21.1433 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | False       | 1      |      18.380 ms |      1.3697 ms |     0.0751 ms |  0.24 |    0.00 |          - |          - |          - |     5848 B |       38.73 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | False       | 1      |      77.283 ms |     16.8805 ms |     0.9253 ms |  1.00 |    0.01 |          - |          - |          - |      151 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | False       | 2      |     114.898 ms |     98.2947 ms |     5.3879 ms |  0.62 |    0.03 |          - |          - |          - |   957034 B |    6,646.07 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | False       | 2      |     186.598 ms |     19.8095 ms |     1.0858 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | False       | 3      |     337.851 ms |     93.5972 ms |     5.1304 ms |  0.81 |    0.01 |          - |          - |          - |   965664 B |    6,706.00 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | False       | 3      |     418.816 ms |     57.5795 ms |     3.1561 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | False       | 4      |     749.914 ms |     31.3812 ms |     1.7201 ms |  0.81 |    0.00 |          - |          - |          - |  1188784 B |    8,255.44 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | False       | 4      |     921.398 ms |     15.0748 ms |     0.8263 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | False       | 5      |     960.641 ms |     23.7954 ms |     1.3043 ms |  0.66 |    0.02 |          - |          - |          - |  1364608 B |    9,476.44 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | False       | 5      |   1,457.768 ms |    997.2650 ms |    54.6635 ms |  1.00 |    0.05 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | False       | 6      |   1,342.723 ms |    310.6002 ms |    17.0250 ms |  0.71 |    0.01 |          - |          - |          - |  1425672 B |    9,900.50 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | False       | 6      |   1,891.005 ms |    117.5112 ms |     6.4412 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | False       | 7      |   2,355.585 ms |  1,094.3114 ms |    59.9829 ms |  0.76 |    0.02 |          - |          - |          - |  1458800 B |   10,130.56 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | False       | 7      |   3,115.894 ms |    314.3862 ms |    17.2326 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | False       | 8      |   4,685.768 ms |    399.0813 ms |    21.8750 ms |  0.44 |    0.00 |          - |          - |          - |  1701016 B |   11,812.61 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | False       | 8      |  10,713.123 ms |    281.8718 ms |    15.4503 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | False       | 9      |  14,573.041 ms |  1,837.0141 ms |   100.6929 ms |  0.70 |    0.00 |          - |          - |          - |  1814368 B |    2,519.96 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | False       | 9      |  20,876.527 ms |    887.1330 ms |    48.6268 ms |  1.00 |    0.00 |          - |          - |          - |      720 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | False       | 10     |  53,559.270 ms |  9,128.2184 ms |   500.3485 ms |  0.48 |    0.01 | 21000.0000 | 21000.0000 | 21000.0000 |  1629416 B |      665.61 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | False       | 10     | 112,309.467 ms | 61,021.4245 ms | 3,344.7902 ms |  1.00 |    0.04 |          - |          - |          - |     2448 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | True        | 1      |     134.837 ms |     18.6339 ms |     1.0214 ms |  0.49 |    0.01 |          - |          - |          - |  2275032 B |   15,798.83 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | True        | 1      |     277.719 ms |     69.8599 ms |     3.8293 ms |  1.00 |    0.02 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | True        | 2      |     142.375 ms |    171.2668 ms |     9.3877 ms |  0.52 |    0.03 |          - |          - |          - |  2275032 B |   15,798.83 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | True        | 2      |     276.388 ms |     17.2352 ms |     0.9447 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | True        | 3      |     373.456 ms |     32.0251 ms |     1.7554 ms |  0.72 |    0.01 |          - |          - |          - |  2301384 B |   15,981.83 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | True        | 3      |     515.626 ms |    112.6714 ms |     6.1759 ms |  1.00 |    0.01 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | True        | 4      |     614.680 ms |     98.7005 ms |     5.4101 ms |  0.71 |    0.01 |          - |          - |          - |  2527224 B |   17,550.17 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | True        | 4      |     870.965 ms |      0.9814 ms |     0.0538 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | True        | 5      |     820.164 ms |    104.2043 ms |     5.7118 ms |  0.67 |    0.00 |          - |          - |          - |  2753344 B |   19,120.44 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | True        | 5      |   1,232.114 ms |     77.2580 ms |     4.2348 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | True        | 6      |   1,256.775 ms |    127.8472 ms |     7.0077 ms |  0.24 |    0.00 |          - |          - |          - |  3059208 B |    7,081.50 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | True        | 6      |   5,246.821 ms |    293.4091 ms |    16.0827 ms |  1.00 |    0.00 |          - |          - |          - |      432 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | True        | 7      |   1,637.592 ms |    590.6306 ms |    32.3745 ms |  0.29 |    0.00 |          - |          - |          - |  3118256 B |   21,654.56 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | True        | 7      |   5,739.773 ms |    108.8765 ms |     5.9679 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | True        | 8      |   2,808.885 ms |    192.9889 ms |    10.5784 ms |  0.33 |    0.01 |          - |          - |          - |  3426568 B |    7,931.87 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | True        | 8      |   8,607.293 ms |  4,819.8184 ms |   264.1905 ms |  1.00 |    0.04 |          - |          - |          - |      432 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | True        | 9      |  10,411.290 ms |    631.4661 ms |    34.6128 ms |  0.81 |    0.00 |          - |          - |          - |  3512272 B |   24,390.78 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | True        | 9      |  12,927.933 ms |    393.1190 ms |    21.5482 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 0        | True        | 10     |  16,129.765 ms | 17,149.5444 ms |   940.0244 ms |  0.79 |    0.05 | 24000.0000 | 24000.0000 | 24000.0000 |  5313960 B |      614.47 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 0        | True        | 10     |  20,327.534 ms | 11,216.1910 ms |   614.7973 ms |  1.00 |    0.04 |          - |          - |          - |     8648 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | False       | 1      |     116.612 ms |    240.7609 ms |    13.1969 ms |  0.85 |    0.08 |  4000.0000 |  4000.0000 |  4000.0000 |  4900584 B |    2,229.57 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | False       | 1      |     137.788 ms |     46.2796 ms |     2.5367 ms |  1.00 |    0.02 |          - |          - |          - |     2198 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | False       | 2      |     113.495 ms |    142.5142 ms |     7.8117 ms |  0.80 |    0.06 |  4000.0000 |  4000.0000 |  4000.0000 |  6153048 B |    2,799.38 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | False       | 2      |     141.424 ms |    165.0558 ms |     9.0473 ms |  1.00 |    0.08 |          - |          - |          - |     2198 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | False       | 3      |     147.949 ms |     61.6243 ms |     3.3778 ms |  0.70 |    0.01 |  4000.0000 |  4000.0000 |  4000.0000 |  4879184 B |    1,692.40 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | False       | 3      |     210.982 ms |     34.0893 ms |     1.8686 ms |  1.00 |    0.01 |          - |          - |          - |     2883 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | False       | 4      |     189.629 ms |     66.7742 ms |     3.6601 ms |  0.79 |    0.01 |  4000.0000 |  4000.0000 |  4000.0000 |  6186392 B |    2,145.82 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | False       | 4      |     238.535 ms |     21.3374 ms |     1.1696 ms |  1.00 |    0.01 |          - |          - |          - |     2883 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | False       | 5      |     699.652 ms |    256.2459 ms |    14.0457 ms |  0.95 |    0.02 |  4000.0000 |  4000.0000 |  4000.0000 |  6421416 B |      768.11 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | False       | 5      |     736.093 ms |    115.4749 ms |     6.3296 ms |  1.00 |    0.01 |          - |          - |          - |     8360 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | False       | 6      |   1,113.452 ms |    930.5285 ms |    51.0054 ms |  0.89 |    0.04 |  6000.0000 |  6000.0000 |  6000.0000 |  6507544 B |      778.41 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | False       | 6      |   1,251.895 ms |    794.8976 ms |    43.5710 ms |  1.00 |    0.04 |          - |          - |          - |     8360 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | False       | 7      |   1,182.226 ms |    168.7690 ms |     9.2508 ms |  0.86 |    0.02 |  6000.0000 |  6000.0000 |  6000.0000 |  6523912 B |      780.37 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | False       | 7      |   1,378.273 ms |    780.1475 ms |    42.7625 ms |  1.00 |    0.04 |          - |          - |          - |     8360 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | False       | 8      |   1,984.844 ms |    203.9167 ms |    11.1774 ms |  0.40 |    0.00 | 13000.0000 | 13000.0000 | 13000.0000 | 10863128 B |   25,146.13 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | False       | 8      |   4,950.919 ms |     86.9810 ms |     4.7677 ms |  1.00 |    0.00 |          - |          - |          - |      432 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | False       | 9      |   3,290.670 ms |  1,205.8839 ms |    66.0986 ms |  0.41 |    0.01 | 23000.0000 | 23000.0000 | 23000.0000 | 10032776 B |   69,672.06 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | False       | 9      |   7,951.718 ms |  5,048.2863 ms |   276.7136 ms |  1.00 |    0.04 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | False       | 10     |   3,281.830 ms |  3,114.4291 ms |   170.7124 ms |  0.41 |    0.03 | 23000.0000 | 23000.0000 | 23000.0000 |  4117864 B |   28,596.28 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | False       | 10     |   8,050.783 ms |  7,584.4925 ms |   415.7316 ms |  1.00 |    0.06 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | True        | 1      |     155.614 ms |    359.9305 ms |    19.7290 ms |  0.60 |    0.08 |  7000.0000 |  7000.0000 |  7000.0000 |  2789984 B |   19,374.89 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | True        | 1      |     261.848 ms |    433.9871 ms |    23.7883 ms |  1.01 |    0.11 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | True        | 2      |     158.030 ms |    400.1273 ms |    21.9323 ms |  0.67 |    0.09 |  7000.0000 |  7000.0000 |  7000.0000 |  7265720 B |   50,456.39 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | True        | 2      |     235.265 ms |    331.4496 ms |    18.1679 ms |  1.00 |    0.09 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | True        | 3      |     204.490 ms |    145.0209 ms |     7.9491 ms |  0.67 |    0.11 |  7000.0000 |  7000.0000 |  7000.0000 |  7824128 B |   54,334.22 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | True        | 3      |     313.664 ms |  1,184.3327 ms |    64.9173 ms |  1.03 |    0.25 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | True        | 4      |     277.156 ms |    447.3399 ms |    24.5202 ms |  0.67 |    0.11 |  7000.0000 |  7000.0000 |  7000.0000 |   361712 B |    2,511.89 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | True        | 4      |     421.996 ms |  1,328.6500 ms |    72.8278 ms |  1.02 |    0.21 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | True        | 5      |     742.530 ms |  1,040.9548 ms |    57.0582 ms |  0.86 |    0.06 |  7000.0000 |  7000.0000 |  7000.0000 |   396680 B |    2,754.72 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | True        | 5      |     859.246 ms |     32.6193 ms |     1.7880 ms |  1.00 |    0.00 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | True        | 6      |   1,138.556 ms |    531.1019 ms |    29.1115 ms |  0.78 |    0.04 |  9000.0000 |  9000.0000 |  9000.0000 |  9269336 B |   64,370.39 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | True        | 6      |   1,457.673 ms |  1,518.1280 ms |    83.2137 ms |  1.00 |    0.07 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | True        | 7      |   1,185.051 ms |    291.5338 ms |    15.9800 ms |  0.78 |    0.02 |  9000.0000 |  9000.0000 |  9000.0000 |  7968600 B |   55,337.50 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | True        | 7      |   1,525.200 ms |    607.1168 ms |    33.2781 ms |  1.00 |    0.03 |          - |          - |          - |      144 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | True        | 8      |   1,940.765 ms |    310.6736 ms |    17.0291 ms |  0.39 |    0.00 | 15000.0000 | 15000.0000 | 15000.0000 | 14319256 B |   33,146.43 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | True        | 8      |   5,030.896 ms |    117.8272 ms |     6.4585 ms |  1.00 |    0.00 |          - |          - |          - |      432 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | True        | 9      |   2,784.087 ms |    948.0439 ms |    51.9655 ms |  0.38 |    0.01 | 21000.0000 | 21000.0000 | 21000.0000 | 14143928 B |   32,740.57 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | True        | 9      |   7,346.863 ms |    412.7369 ms |    22.6235 ms |  1.00 |    0.00 |          - |          - |          - |      432 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    | 1        | True        | 10     |   2,888.859 ms |    798.3958 ms |    43.7628 ms |  0.39 |    0.01 | 22000.0000 | 22000.0000 | 22000.0000 | 14151280 B |   98,272.78 |
    | Libjxl     | Jxl/progressive_ac.jxl    | 1        | True        | 10     |   7,468.737 ms |  3,249.2173 ms |   178.1006 ms |  1.00 |    0.03 |          - |          - |          - |      144 B |        1.00 |
    */
}
