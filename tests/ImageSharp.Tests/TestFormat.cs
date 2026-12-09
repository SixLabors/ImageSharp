// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities;
using SixLabors.ImageSharp.Tests.TestUtilities.ReferenceCodecs;

namespace SixLabors.ImageSharp.Tests;

/// <summary>
/// A test image file.
/// </summary>
public class TestFormat : IImageFormatConfigurationModule, IImageFormat
{
    private readonly Dictionary<Type, object> sampleImages = new();

    // We should not change Configuration.Default in individual tests!
    // Create new configuration instances with new Configuration(TestFormat.GlobalTestFormat) instead!
    public static TestFormat GlobalTestFormat { get; } = new();

    public TestFormat()
    {
        this.Encoder = new TestEncoder(this);
        this.Decoder = new TestDecoder(this);
    }

    public List<DecodeOperation> DecodeCalls { get; } = [];

    public TestEncoder Encoder { get; }

    public TestDecoder Decoder { get; }

    private readonly byte[] header = Guid.NewGuid().ToByteArray();

    public MemoryStream CreateStream(byte[] marker = null)
    {
        MemoryStream ms = new();
        byte[] data = this.header;
        ms.Write(data, 0, data.Length);
        if (marker != null)
        {
            ms.Write(marker, 0, marker.Length);
        }

        ms.Position = 0;
        return ms;
    }

    public void VerifySpecificDecodeCall<TPixel>(byte[] marker, Configuration config)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        DecodeOperation[] discovered = [.. this.DecodeCalls.Where(x => x.IsMatch(marker, config, typeof(TPixel)))];

        Assert.True(discovered.Length > 0, "No calls to decode on this format with the provided options happened");

        foreach (DecodeOperation d in discovered)
        {
            this.DecodeCalls.Remove(d);
        }
    }

    public void VerifyAgnosticDecodeCall(byte[] marker, Configuration config)
    {
        DecodeOperation[] discovered =
            [.. this.DecodeCalls.Where(x => x.IsMatch(marker, config, typeof(TestPixelForAgnosticDecode)))];

        Assert.True(discovered.Length > 0, "No calls to decode on this format with the provided options happened");

        foreach (DecodeOperation d in discovered)
        {
            this.DecodeCalls.Remove(d);
        }
    }

    public Image<TPixel> Sample<TPixel>()
        where TPixel : unmanaged, IPixel<TPixel>
    {
        lock (this.sampleImages)
        {
            if (!this.sampleImages.ContainsKey(typeof(TPixel)))
            {
                this.sampleImages.Add(typeof(TPixel), ReferenceCodecUtilities.EnsureDecodedMetadata(new Image<TPixel>(1, 1), this));
            }

            return (Image<TPixel>)this.sampleImages[typeof(TPixel)];
        }
    }

    public Image SampleAgnostic() => this.Sample<TestPixelForAgnosticDecode>();

    public static string MimeType => "img/test";

    public static string Extension => "test_ext";

    public static IEnumerable<string> SupportedExtensions => ["test_ext"];

    public int HeaderSize => this.header.Length;

    public string Name => Extension;

    public string DefaultMimeType => MimeType;

    public IEnumerable<string> MimeTypes => [MimeType];

    public IEnumerable<string> FileExtensions => SupportedExtensions;

    public bool IsSupportedFileFormat(ReadOnlySpan<byte> fileHeader)
    {
        if (fileHeader.Length < this.header.Length)
        {
            return false;
        }

        for (int i = 0; i < this.header.Length; i++)
        {
            if (fileHeader[i] != this.header[i])
            {
                return false;
            }
        }

        return true;
    }

    public void Configure(Configuration configuration)
    {
        configuration.ImageFormatsManager.AddImageFormatDetector(new TestHeader(this));
        configuration.ImageFormatsManager.SetEncoder(this, new TestEncoder(this));
        configuration.ImageFormatsManager.SetDecoder(this, new TestDecoder(this));
    }

    public struct DecodeOperation
    {
        public byte[] Marker;
        internal Configuration Config;

        public Type PixelType;

        public bool IsMatch(byte[] testMarker, Configuration config, Type pixelType)
        {
            if (this.Config != config || this.PixelType != pixelType)
            {
                return false;
            }

            if (testMarker.Length != this.Marker.Length)
            {
                return false;
            }

            for (int i = 0; i < this.Marker.Length; i++)
            {
                if (testMarker[i] != this.Marker[i])
                {
                    return false;
                }
            }

            return true;
        }
    }

    public class TestHeader : IImageFormatDetector
    {
        private readonly TestFormat testFormat;

        public int HeaderSize => this.testFormat.HeaderSize;

        public bool TryDetectFormat(ReadOnlySpan<byte> header, [NotNullWhen(true)] out IImageFormat format)
        {
            format = this.testFormat.IsSupportedFileFormat(header) ? this.testFormat : null;

            return format != null;
        }

        public TestHeader(TestFormat testFormat) => this.testFormat = testFormat;
    }

    public class TestDecoder : SpecializedImageDecoder<TestDecoderOptions>
    {
        private readonly TestFormat testFormat;

        public TestDecoder(TestFormat testFormat) => this.testFormat = testFormat;

        public int HeaderSize => this.testFormat.HeaderSize;

        public bool IsSupportedFileFormat(Span<byte> header) => this.testFormat.IsSupportedFileFormat(header);

        protected override ImageInfo Identify(DecoderOptions options, Stream stream, CancellationToken cancellationToken)
        {
            using Image<TestPixelForAgnosticDecode> image = this.Decode<TestPixelForAgnosticDecode>(
                this.CreateDefaultSpecializedOptions(options),
                stream,
                cancellationToken);

            ImageMetadata metadata = image.Metadata;
            return new ImageInfo(image.Size, metadata, new List<ImageFrameMetadata>(image.Frames.Select(x => x.Metadata)))
            {
                PixelType = metadata.GetDecodedPixelTypeInfo()
            };
        }

        protected override TestDecoderOptions CreateDefaultSpecializedOptions(DecoderOptions options)
            => new(options);

        protected override Image<TPixel> Decode<TPixel>(TestDecoderOptions options, Stream stream, CancellationToken cancellationToken)
        {
            Configuration configuration = options.GeneralOptions.Configuration;
            using MemoryStream ms = new();
            stream.CopyTo(ms, configuration.StreamProcessingBufferSize);
            byte[] marker = [.. ms.ToArray().Skip(this.testFormat.header.Length)];
            this.testFormat.DecodeCalls.Add(new DecodeOperation
            {
                Marker = marker,
                Config = configuration,
                PixelType = typeof(TPixel)
            });

            // TODO record this happened so we can verify it.
            return this.testFormat.Sample<TPixel>();
        }

        protected override Image Decode(TestDecoderOptions options, Stream stream, CancellationToken cancellationToken)
            => this.Decode<TestPixelForAgnosticDecode>(options, stream, cancellationToken);
    }

    public class TestDecoderOptions : ISpecializedDecoderOptions
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="TestDecoderOptions"/> class.
        /// </summary>
        /// <param name="generalOptions">The general options supplied to the test decoder.</param>
        public TestDecoderOptions(DecoderOptions generalOptions)
        {
            this.GeneralOptions = generalOptions;
        }

        /// <inheritdoc/>
        public DecoderOptions GeneralOptions { get; }
    }

    public class TestEncoder : IImageEncoder
    {
        private readonly TestFormat testFormat;

        public TestEncoder(TestFormat testFormat) => this.testFormat = testFormat;

        public bool SkipMetadata { get; init; }

        public void Encode<TPixel>(Image<TPixel> image, Stream stream)
            where TPixel : unmanaged, IPixel<TPixel>
        {
            // TODO record this happened so we can verify it.
        }

        public Task EncodeAsync<TPixel>(Image<TPixel> image, Stream stream, CancellationToken cancellationToken)
            where TPixel : unmanaged, IPixel<TPixel>
            => Task.CompletedTask;  // TODO record this happened so we can verify it.
    }

    public struct TestPixelForAgnosticDecode : IPixel<TestPixelForAgnosticDecode>
    {
        /// <inheritdoc />
        public static TestPixelForAgnosticDecode FromAbgr32P(Abgr32P source) => default;

        /// <inheritdoc />
        public static TestPixelForAgnosticDecode FromArgb32P(Argb32P source) => default;

        /// <inheritdoc />
        public static TestPixelForAgnosticDecode FromBgra32P(Bgra32P source) => default;

        /// <inheritdoc />
        public static TestPixelForAgnosticDecode FromRgba32P(Rgba32P source) => default;

        /// <inheritdoc />
        public readonly Rgba32P ToRgba32P() => default;

        public readonly Rgba32 ToRgba32() => default;

        public readonly Vector4 ToScaledVector4() => default;

        public readonly Vector4 ToVector4() => default;

        /// <inheritdoc />
        public readonly Vector4 ToUnassociatedScaledVector4() => default;

        /// <inheritdoc />
        public readonly Vector4 ToAssociatedScaledVector4() => default;

        /// <inheritdoc />
        public readonly Vector4 ToUnassociatedVector4() => default;

        /// <inheritdoc />
        public readonly Vector4 ToAssociatedVector4() => default;

        public static PixelTypeInfo GetPixelTypeInfo()
            => PixelTypeInfo.Create<TestPixelForAgnosticDecode>(
                PixelComponentInfo.Create<TestPixelForAgnosticDecode>(2, 8, 8),
                PixelColorType.Red | PixelColorType.Green,
                PixelColorRange.Sdr,
                PixelAlphaRepresentation.None);

        public static PixelOperations<TestPixelForAgnosticDecode> CreatePixelOperations() => new();

        public static TestPixelForAgnosticDecode FromScaledVector4(Vector4 source) => default;

        public static TestPixelForAgnosticDecode FromVector4(Vector4 source) => default;

        /// <inheritdoc />
        public static TestPixelForAgnosticDecode FromUnassociatedScaledVector4(Vector4 source) => default;

        /// <inheritdoc />
        public static TestPixelForAgnosticDecode FromAssociatedScaledVector4(Vector4 source) => default;

        /// <inheritdoc />
        public static TestPixelForAgnosticDecode FromUnassociatedVector4(Vector4 source) => default;

        /// <inheritdoc />
        public static TestPixelForAgnosticDecode FromAssociatedVector4(Vector4 source) => default;

        public static TestPixelForAgnosticDecode FromAbgr32(Abgr32 source) => default;

        public static TestPixelForAgnosticDecode FromArgb32(Argb32 source) => default;

        public static TestPixelForAgnosticDecode FromBgra5551(Bgra5551 source) => default;

        /// <inheritdoc />
        public static TestPixelForAgnosticDecode FromBgr565(Bgr565 source) => default;

        public static TestPixelForAgnosticDecode FromBgr24(Bgr24 source) => default;

        public static TestPixelForAgnosticDecode FromBgra32(Bgra32 source) => default;

        public static TestPixelForAgnosticDecode FromL8(L8 source) => default;

        public static TestPixelForAgnosticDecode FromL16(L16 source) => default;

        public static TestPixelForAgnosticDecode FromLa16(La16 source) => default;

        public static TestPixelForAgnosticDecode FromLa32(La32 source) => default;

        public static TestPixelForAgnosticDecode FromRgb24(Rgb24 source) => default;

        public static TestPixelForAgnosticDecode FromRgba32(Rgba32 source) => default;

        public static TestPixelForAgnosticDecode FromRgb48(Rgb48 source) => default;

        public static TestPixelForAgnosticDecode FromRgba64(Rgba64 source) => default;

        public bool Equals(TestPixelForAgnosticDecode other) => false;

        /// <summary>
        /// Matches <see cref="Equals(TestPixelForAgnosticDecode)"/>, which treats no two values as equal.
        /// </summary>
        /// <param name="obj">The object to compare.</param>
        /// <returns>Always <see langword="false"/>.</returns>
        public override readonly bool Equals(object obj) => false;

        /// <summary>
        /// Returns a constant hash code because the pixel stores no data.
        /// </summary>
        /// <returns>Always zero.</returns>
        public override readonly int GetHashCode() => 0;

        /// <summary>
        /// Compares two values with <see cref="Equals(TestPixelForAgnosticDecode)"/>.
        /// </summary>
        /// <param name="left">The first value.</param>
        /// <param name="right">The second value.</param>
        /// <returns>Always <see langword="false"/>.</returns>
        public static bool operator ==(TestPixelForAgnosticDecode left, TestPixelForAgnosticDecode right) => left.Equals(right);

        /// <summary>
        /// Compares two values with <see cref="Equals(TestPixelForAgnosticDecode)"/>.
        /// </summary>
        /// <param name="left">The first value.</param>
        /// <param name="right">The second value.</param>
        /// <returns>Always <see langword="true"/>.</returns>
        public static bool operator !=(TestPixelForAgnosticDecode left, TestPixelForAgnosticDecode right) => !left.Equals(right);
    }
}
