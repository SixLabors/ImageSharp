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
/// Both encoders use the selected reconstruction distance and preserve transparent colors.
/// The native reference uses effort two for progressive lossless output and effort one for the other settings.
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
    /// Loads equivalent source pixels before measurement.
    /// </summary>
    [GlobalSetup]
    public void ReadImages()
    {
        this.encoder = new()
        {
            ColorType = JxlColorType.Rgb,
            BitDepth = new(8, 0),
            Distance = this.Distance,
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
        int effort = this.Distance == 0 && this.Progressive ? 2 : 1;
        Console.WriteLine($"libjxl {version / 1000000}.{(version / 1000) % 1000}.{version % 1000}; effort {effort}, distance {this.Distance}, one thread.");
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

            // Effort one's fast lossless path always writes one pass and ignores RESPONSIVE. Effort two
            // selects the ordinary modular encoder so the requested progressive lossless setting takes effect.
            int effort = this.Distance == 0 && this.Progressive ? 2 : 1;
            Check(NativeJxl.JxlEncoderFrameSettingsSetOption(settings, JxlEncoderFrameSettingId.JXL_ENC_FRAME_SETTING_EFFORT, effort));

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
    Toolchain=InProcessEmitToolchain  IterationCount=10  IterationTime=100ms
    WarmupCount=10  DOTNET_GCHighMemPercent=0x63

    | Method     | TestImage                 | Distance | Progressive |       Mean |     Error |    StdDev | Ratio | RatioSD | Allocated | Alloc Ratio |
    |------------|---------------------------|---------:|-------------|-----------:|----------:|----------:|------:|--------:|----------:|------------:|
    | ImageSharp | Jxl/dice.jxl              |        0 | False       |   2.453 ms | 0.0660 ms | 0.0393 ms |  0.28 |    0.01 |    4632 B |        7.26 |
    | Libjxl     | Jxl/dice.jxl              |        0 | False       |   8.778 ms | 0.3061 ms | 0.2025 ms |  1.00 |    0.03 |     638 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              |        0 | True        |   7.372 ms | 1.8273 ms | 1.2086 ms |  0.19 |    0.03 |   34624 B |       23.27 |
    | Libjxl     | Jxl/dice.jxl              |        0 | True        |  38.231 ms | 1.6000 ms | 1.0583 ms |  1.00 |    0.04 |    1488 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              |        1 | False       |   6.979 ms | 0.3633 ms | 0.1900 ms |  0.32 |    0.01 |   26620 B |       14.79 |
    | Libjxl     | Jxl/dice.jxl              |        1 | False       |  22.108 ms | 0.4793 ms | 0.3170 ms |  1.00 |    0.02 |    1800 B |        1.00 |
    | ImageSharp | Jxl/dice.jxl              |        1 | True        |   7.652 ms | 0.3225 ms | 0.2133 ms |  0.26 |    0.01 |   30540 B |       54.15 |
    | Libjxl     | Jxl/dice.jxl              |        1 | True        |  29.515 ms | 0.7353 ms | 0.4864 ms |  1.00 |    0.02 |     564 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   |        0 | False       |   7.582 ms | 0.1406 ms | 0.0930 ms |  0.34 |    0.00 |    5064 B |        3.46 |
    | Libjxl     | Jxl/has_permutation.jxl   |        0 | False       |  22.214 ms | 0.3272 ms | 0.1711 ms |  1.00 |    0.01 |    1464 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   |        0 | True        |  18.082 ms | 0.2158 ms | 0.1427 ms |  0.13 |    0.00 |  102348 B |       21.54 |
    | Libjxl     | Jxl/has_permutation.jxl   |        0 | True        | 142.016 ms | 2.6436 ms | 1.3827 ms |  1.00 |    0.01 |    4752 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   |        1 | False       |  25.245 ms | 0.7375 ms | 0.4389 ms |  0.31 |    0.01 |   55204 B |       25.00 |
    | Libjxl     | Jxl/has_permutation.jxl   |        1 | False       |  80.631 ms | 3.0919 ms | 1.8399 ms |  1.00 |    0.03 |    2208 B |        1.00 |
    | ImageSharp | Jxl/has_permutation.jxl   |        1 | True        |  35.729 ms | 2.2813 ms | 1.3575 ms |  0.30 |    0.01 |   55372 B |        9.61 |
    | Libjxl     | Jxl/has_permutation.jxl   |        1 | True        | 118.923 ms | 3.0481 ms | 2.0161 ms |  1.00 |    0.02 |    5760 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl |        0 | False       |   9.517 ms | 0.0734 ms | 0.0437 ms |  0.26 |    0.00 |    5227 B |        3.18 |
    | Libjxl     | Jxl/issue648_palette0.jxl |        0 | False       |  37.051 ms | 0.3220 ms | 0.1684 ms |  1.00 |    0.01 |    1644 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl |        0 | True        |  21.698 ms | 0.1411 ms | 0.0840 ms |  0.13 |    0.00 |   90316 B |       14.82 |
    | Libjxl     | Jxl/issue648_palette0.jxl |        0 | True        | 163.783 ms | 3.4502 ms | 2.2821 ms |  1.00 |    0.02 |    6096 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl |        1 | False       |  30.237 ms | 0.6114 ms | 0.4044 ms |  0.44 |    0.01 |   46344 B |        7.54 |
    | Libjxl     | Jxl/issue648_palette0.jxl |        1 | False       |  68.178 ms | 0.9160 ms | 0.4791 ms |  1.00 |    0.01 |    6144 B |        1.00 |
    | ImageSharp | Jxl/issue648_palette0.jxl |        1 | True        |  36.062 ms | 0.7136 ms | 0.4720 ms |  0.36 |    0.01 |   50940 B |       10.72 |
    | Libjxl     | Jxl/issue648_palette0.jxl |        1 | True        |  98.843 ms | 1.3112 ms | 0.8673 ms |  1.00 |    0.01 |    4752 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    |        0 | False       |  18.802 ms | 0.7554 ms | 0.4997 ms |  0.25 |    0.01 |    6120 B |        0.95 |
    | Libjxl     | Jxl/progressive_ac.jxl    |        0 | False       |  76.645 ms | 1.3107 ms | 0.6855 ms |  1.00 |    0.01 |    6432 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    |        0 | True        |  45.126 ms | 0.3672 ms | 0.1920 ms |  0.17 |    0.00 |  135920 B |       20.98 |
    | Libjxl     | Jxl/progressive_ac.jxl    |        0 | True        | 273.467 ms | 4.0114 ms | 2.6533 ms |  1.00 |    0.01 |    6480 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    |        1 | False       |  55.916 ms | 1.2281 ms | 0.7308 ms |  0.42 |    0.01 |   66552 B |        9.83 |
    | Libjxl     | Jxl/progressive_ac.jxl    |        1 | False       | 134.294 ms | 2.4018 ms | 1.2562 ms |  1.00 |    0.01 |    6768 B |        1.00 |
    | ImageSharp | Jxl/progressive_ac.jxl    |        1 | True        |  79.757 ms | 2.3843 ms | 1.5771 ms |  0.42 |    0.01 |   74664 B |       12.25 |
    | Libjxl     | Jxl/progressive_ac.jxl    |        1 | True        | 189.833 ms | 5.6298 ms | 3.7237 ms |  1.00 |    0.03 |    6096 B |        1.00 |
    */
}
