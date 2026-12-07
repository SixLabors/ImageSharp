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
    /// The effort that both encoders use. Progressive lossless output at effort one uses effort two.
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
    [Params(TestImages.Jxl.Dice, TestImages.Jxl.EmptyPalette)]
    public string TestImage { get; set; }

    /// <summary>
    /// Gets the lossless and lossy settings tested on each input by both encoders.
    /// </summary>
    public static IEnumerable<EncodingCase> EncodingCases =>
    [
        new(0F, false, 1),
        new(0F, false, 3),
        new(0F, false, 5),
        new(0F, true, 3),
        new(1F, false, 1),
        new(1F, false, 3),
        new(1F, false, 5),
        new(1F, false, 7),
        new(1F, true, 5)
    ];

    /// <summary>
    /// Gets or sets the settings that both encoders use for this case.
    /// </summary>
    [ParamsSource(nameof(EncodingCases))]
    public EncodingCase Settings { get; set; }

    /// <summary>
    /// Loads equivalent source pixels before measurement.
    /// </summary>
    [GlobalSetup]
    public void ReadImages()
    {
        // Both encoders use the same effort, so both run the same entropy settings.
        EncodingCase settings = this.Settings;
        this.effort = settings.Distance == 0 && settings.Progressive && settings.Effort == 1 ? 2 : settings.Effort;
        this.encoder = new()
        {
            ColorType = JxlColorType.Rgb,
            BitDepth = new(8, 0),
            Distance = settings.Distance,
            Effort = this.effort,
            Progressive = settings.Progressive,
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
        Console.WriteLine($"libjxl {nativeVersion}; effort {this.effort}, distance {settings.Distance}, one thread.");
        Console.WriteLine($"Progressive: {settings.Progressive}.");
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
        EncodingCase options = this.Settings;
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
            info.uses_original_profile = options.Distance == 0 ? 1 : 0;
            Check(NativeJxl.JxlEncoderSetBasicInfo(native, &info));

            JxlColorEncoding color;
            NativeJxl.JxlColorEncodingSetToSRGB(&color, 0);
            Check(NativeJxl.JxlEncoderSetColorEncoding(native, &color));

            JxlEncoderFrameSettings* settings = NativeJxl.JxlEncoderFrameSettingsCreate(native, null);
            if (settings is null)
            {
                throw new OutOfMemoryException("libjxl could not allocate frame settings.");
            }

            Check(NativeJxl.JxlEncoderSetFrameLossless(settings, options.Distance == 0 ? 1 : 0));
            Check(NativeJxl.JxlEncoderSetFrameDistance(settings, options.Distance));
            Check(NativeJxl.JxlEncoderSetExtraChannelDistance(settings, 0, 0F));

            // Effort one's fast lossless path always writes one pass and ignores RESPONSIVE, so progressive lossless output uses effort
            // two. The managed encoder uses the same effort.
            Check(NativeJxl.JxlEncoderFrameSettingsSetOption(settings, JxlEncoderFrameSettingId.JXL_ENC_FRAME_SETTING_EFFORT, this.effort));

            // Native lossless output uses modular Squeeze progression. Lossy output uses VarDCT spectral AC passes.
            JxlEncoderFrameSettingId progressiveOption = options.Distance == 0
                ? JxlEncoderFrameSettingId.JXL_ENC_FRAME_SETTING_RESPONSIVE
                : JxlEncoderFrameSettingId.JXL_ENC_FRAME_SETTING_PROGRESSIVE_AC;

            Check(NativeJxl.JxlEncoderFrameSettingsSetOption(settings, progressiveOption, options.Progressive ? 1 : 0));

            // The managed progressive option also writes the groups center first, writes no patches, and writes lossy DC in an LF frame.
            if (options.Progressive)
            {
                Check(NativeJxl.JxlEncoderFrameSettingsSetOption(settings, JxlEncoderFrameSettingId.JXL_ENC_FRAME_SETTING_GROUP_ORDER, 1));
                Check(NativeJxl.JxlEncoderFrameSettingsSetOption(settings, JxlEncoderFrameSettingId.JXL_ENC_FRAME_SETTING_PATCHES, 0));
                if (options.Distance > 0)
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

    /// <summary>
    /// The encoding settings for a single benchmark case.
    /// </summary>
    /// <param name="distance">The reconstruction distance.</param>
    /// <param name="progressive">Whether to write progressive output.</param>
    /// <param name="effort">The encoding effort.</param>
    public readonly struct EncodingCase(float distance, bool progressive, int effort)
    {
        /// <summary>
        /// Gets the reconstruction distance. Zero selects lossless encoding and one selects lossy encoding.
        /// </summary>
        public float Distance { get; } = distance;

        /// <summary>
        /// Gets a value indicating whether to write progressive output.
        /// </summary>
        public bool Progressive { get; } = progressive;

        /// <summary>
        /// Gets the encoding effort.
        /// </summary>
        public int Effort { get; } = effort;

        /// <summary>
        /// Returns the settings as they appear in the benchmark report.
        /// </summary>
        /// <returns>The distance, progressive mode and effort.</returns>
        public override string ToString()
            => FormattableString.Invariant($"Distance: {this.Distance}, Progressive: {this.Progressive}, Effort: {this.Effort}");
    }

    /* Results 05.12.2026
    BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.10075)
    AMD RYZEN AI MAX+ 395 w/ Radeon 8060S 3.00GHz, 1 CPU, 32 logical and 16 physical cores
    .NET SDK 11.0.100
    [Host]     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
    Job-RCQXAA : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v4
    Arguments=/p:DebugType=portable  IterationCount=3  LaunchCount=1
    WarmupCount=3

    | Method     | TestImage                 | Distance | Progressive | Effort |       Mean |     StdDev | Ratio |
    |------------|---------------------------|----------|-------------|--------|-----------:|-----------:|------:|
    | ImageSharp | Jxl/dice.jxl              | 0        | False       | 1      |   2.639 ms |  0.0284 ms |  0.29 |
    | Libjxl     | Jxl/dice.jxl              | 0        | False       | 1      |   9.095 ms |  0.1792 ms |  1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | False       | 3      |  45.437 ms |  0.7545 ms |  0.70 |
    | Libjxl     | Jxl/dice.jxl              | 0        | False       | 3      |  64.898 ms |  1.0681 ms |  1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | False       | 5      | 148.623 ms |  5.0373 ms |  0.63 |
    | Libjxl     | Jxl/dice.jxl              | 0        | False       | 5      | 235.742 ms |  4.1030 ms |  1.00 |
    | ImageSharp | Jxl/dice.jxl              | 0        | True        | 3      |  46.728 ms |  1.2658 ms |  0.61 |
    | Libjxl     | Jxl/dice.jxl              | 0        | True        | 3      |  76.329 ms |  3.0298 ms |  1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | False       | 1      |   7.998 ms |  0.0390 ms |  0.34 |
    | Libjxl     | Jxl/dice.jxl              | 1        | False       | 1      |  23.397 ms |  0.3313 ms |  1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | False       | 3      |  19.656 ms |  2.7232 ms |  0.57 |
    | Libjxl     | Jxl/dice.jxl              | 1        | False       | 3      |  34.747 ms |  0.2641 ms |  1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | False       | 5      |  90.468 ms |  7.7220 ms |  0.73 |
    | Libjxl     | Jxl/dice.jxl              | 1        | False       | 5      | 123.802 ms |  5.6043 ms |  1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | False       | 7      | 193.586 ms | 25.4957 ms |  0.86 |
    | Libjxl     | Jxl/dice.jxl              | 1        | False       | 7      | 226.431 ms |  3.0206 ms |  1.00 |
    | ImageSharp | Jxl/dice.jxl              | 1        | True        | 5      |  61.096 ms |  3.6410 ms |  0.45 |
    | Libjxl     | Jxl/dice.jxl              | 1        | True        | 5      | 136.417 ms | 10.3285 ms |  1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | False       | 1      |  10.561 ms |  0.3112 ms |  0.26 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | False       | 1      |  40.760 ms |  1.0867 ms |  1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | False       | 3      | 173.065 ms |  4.7962 ms |  0.68 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | False       | 3      | 255.289 ms | 14.2067 ms |  1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | False       | 5      | 558.823 ms |  9.9998 ms |  0.62 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | False       | 5      | 896.221 ms | 40.2013 ms |  1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 0        | True        | 3      | 186.801 ms |  4.4501 ms |  0.61 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 0        | True        | 3      | 306.693 ms |  8.5875 ms |  1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | False       | 1      |  23.184 ms |  0.0928 ms |  0.33 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | False       | 1      |  69.511 ms |  0.7335 ms |  1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | False       | 3      |  67.542 ms |  3.9083 ms |  0.56 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | False       | 3      | 121.815 ms |  6.7280 ms |  1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | False       | 5      | 225.867 ms |  5.3618 ms |  0.41 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | False       | 5      | 547.311 ms | 23.7645 ms |  1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | False       | 7      | 469.506 ms | 16.8563 ms |  0.61 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | False       | 7      | 773.136 ms | 61.4656 ms |  1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl | 1        | True        | 5      | 204.619 ms |  1.7832 ms |  0.45 |
    | Libjxl     | Jxl/issue648_palette0.jxl | 1        | True        | 5      | 456.544 ms |  0.3576 ms |  1.00 |
    */
}
