// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Tga;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;
using static SixLabors.ImageSharp.Tests.TestImages.Tga;

// ReSharper disable InconsistentNaming
namespace SixLabors.ImageSharp.Tests.Formats.Tga;

[Trait("Format", "Tga")]
[ValidateDisposedMemoryAllocations]
public class TgaEncoderTests
{
    public static readonly TheoryData<TgaBitsPerPixel> BitsPerPixel =
        new()
        {
            TgaBitsPerPixel.Bit24,
            TgaBitsPerPixel.Bit32
        };

    public static readonly TheoryData<string, TgaBitsPerPixel> TgaBitsPerPixelFiles =
        new()
        {
            { Gray8BitBottomLeft, TgaBitsPerPixel.Bit8 },
            { Bit16BottomLeft, TgaBitsPerPixel.Bit16 },
            { Bit24BottomLeft, TgaBitsPerPixel.Bit24 },
            { Bit32BottomLeft, TgaBitsPerPixel.Bit32 },
        };

    /// <summary>
    /// The encoder preserves the three five-bit color fields and the compression of the source file.
    /// </summary>
    /// <param name="imagePath">The 15-bit TGA file.</param>
    /// <param name="compression">The compression in the source header.</param>
    [Theory]
    [InlineData(Bit15, TgaCompression.None)]
    [InlineData(Bit15Rle, TgaCompression.RunLength)]
    public void TgaEncoder_Preserves15BitTrueColor(string imagePath, TgaCompression compression)
    {
        using Image<Rgba32> input = TestFile.Create(imagePath).CreateRgba32Image();
        using Image<Rgba32> output = input.RoundTripThroughEncoder<Rgba32>(new TgaEncoder());
        TgaMetadata metadata = output.Metadata.GetTgaMetadata();

        Assert.Equal(TgaBitsPerPixel.Bit15, metadata.BitsPerPixel);
        Assert.Equal(0, metadata.AlphaChannelBits);
        Assert.Equal(compression, metadata.Compression);
        ImageComparer.Exact.VerifySimilarity(input, output);
    }

    /// <summary>
    /// Checks that raw and compressed rows round directly from 16 bits per color to five.
    /// </summary>
    /// <param name="depth">The file pixel depth.</param>
    /// <param name="compression">The packet encoding.</param>
    [Theory]
    [InlineData(TgaBitsPerPixel.Bit15, TgaCompression.None)]
    [InlineData(TgaBitsPerPixel.Bit15, TgaCompression.RunLength)]
    [InlineData(TgaBitsPerPixel.Bit16, TgaCompression.None)]
    [InlineData(TgaBitsPerPixel.Bit16, TgaCompression.RunLength)]
    public void TgaEncoder_RoundsFiveBitColorsOnce(TgaBitsPerPixel depth, TgaCompression compression)
    {
        // Red 1058 rounds to 1 at five bits. Rounding first to eight bits gives 4, then 0.
        // The repeated red pixels form a run. The last two pixels form a raw packet.
        using Image<Rgba64> input = new(4, 1, new Rgba64(1058, 0, 0, ushort.MaxValue));
        input[2, 0] = new Rgba64(0, 1058, 0, ushort.MaxValue);
        input[3, 0] = new Rgba64(0, 0, 1058, ushort.MaxValue);

        // The high bit is opaque. Red starts at bit 10, green at bit 5 and blue at bit 0.
        using Image<Bgra5551> expected = new(4, 1, new Bgra5551(0x8400));
        expected[2, 0] = new Bgra5551(0x8020);
        expected[3, 0] = new Bgra5551(0x8001);

        TgaEncoder encoder = new() { BitsPerPixel = depth, Compression = compression };
        using Image<Bgra5551> actual = input.RoundTripThroughEncoder<Bgra5551>(encoder);
        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    [Theory]
    [MemberData(nameof(TgaBitsPerPixelFiles))]
    public void TgaEncoder_PreserveBitsPerPixel(string imagePath, TgaBitsPerPixel bmpBitsPerPixel)
    {
        TgaEncoder options = new();

        TestFile testFile = TestFile.Create(imagePath);
        using Image<Rgba32> input = testFile.CreateRgba32Image();

        using Image<Rgba32> output = input.RoundTripThroughEncoder<Rgba32>(options);
        TgaMetadata meta = output.Metadata.GetTgaMetadata();
        Assert.Equal(bmpBitsPerPixel, meta.BitsPerPixel);
    }

    [Theory]
    [MemberData(nameof(TgaBitsPerPixelFiles))]
    public void TgaEncoder_WithCompression_PreserveBitsPerPixel(string imagePath, TgaBitsPerPixel bmpBitsPerPixel)
    {
        TgaEncoder options = new() { Compression = TgaCompression.RunLength };
        TestFile testFile = TestFile.Create(imagePath);
        using Image<Rgba32> input = testFile.CreateRgba32Image();

        using Image<Rgba32> output = input.RoundTripThroughEncoder<Rgba32>(options);
        TgaMetadata meta = output.Metadata.GetTgaMetadata();
        Assert.Equal(bmpBitsPerPixel, meta.BitsPerPixel);
    }

    [Theory]
    [WithFile(Bit32BottomLeft, PixelTypes.Rgba32)]
    public void TgaEncoder_Bit8_Works<TPixel>(TestImageProvider<TPixel> provider, TgaBitsPerPixel bitsPerPixel = TgaBitsPerPixel.Bit8)

        // Using tolerant comparer here. The results from magick differ slightly. Maybe a different ToGrey method is used. The image looks otherwise ok.
        where TPixel : unmanaged, IPixel<TPixel>
            => TestTgaEncoderCore(provider, bitsPerPixel, TgaCompression.None, useExactComparer: false, compareTolerance: 0.03f);

    [Theory]
    [WithFile(Bit32BottomLeft, PixelTypes.Rgba32)]
    public void TgaEncoder_Bit16_Works<TPixel>(TestImageProvider<TPixel> provider, TgaBitsPerPixel bitsPerPixel = TgaBitsPerPixel.Bit16)
        where TPixel : unmanaged, IPixel<TPixel> => TestTgaEncoderCore(provider, bitsPerPixel, TgaCompression.None, useExactComparer: false);

    [Theory]
    [WithFile(Bit32BottomLeft, PixelTypes.Rgba32)]
    public void TgaEncoder_Bit24_Works<TPixel>(TestImageProvider<TPixel> provider, TgaBitsPerPixel bitsPerPixel = TgaBitsPerPixel.Bit24)
        where TPixel : unmanaged, IPixel<TPixel> => TestTgaEncoderCore(provider, bitsPerPixel, TgaCompression.None);

    [Theory]
    [WithFile(Bit32BottomLeft, PixelTypes.Rgba32)]
    public void TgaEncoder_Bit32_Works<TPixel>(TestImageProvider<TPixel> provider, TgaBitsPerPixel bitsPerPixel = TgaBitsPerPixel.Bit32)
        where TPixel : unmanaged, IPixel<TPixel> => TestTgaEncoderCore(provider, bitsPerPixel, TgaCompression.None);

    [Theory]
    [WithFile(Bit32BottomLeft, PixelTypes.Rgba32)]
    public void TgaEncoder_Bit8_WithRunLengthEncoding_Works<TPixel>(TestImageProvider<TPixel> provider, TgaBitsPerPixel bitsPerPixel = TgaBitsPerPixel.Bit8)

        // Using tolerant comparer here. The results from magick differ slightly. Maybe a different ToGrey method is used. The image looks otherwise ok.
        where TPixel : unmanaged, IPixel<TPixel>
            => TestTgaEncoderCore(provider, bitsPerPixel, TgaCompression.RunLength, useExactComparer: false, compareTolerance: 0.03f);

    [Theory]
    [WithFile(Bit32BottomLeft, PixelTypes.Rgba32)]
    public void TgaEncoder_Bit16_WithRunLengthEncoding_Works<TPixel>(TestImageProvider<TPixel> provider, TgaBitsPerPixel bitsPerPixel = TgaBitsPerPixel.Bit16)
        where TPixel : unmanaged, IPixel<TPixel> => TestTgaEncoderCore(provider, bitsPerPixel, TgaCompression.RunLength, useExactComparer: false);

    [Theory]
    [WithFile(Bit32BottomLeft, PixelTypes.Rgba32)]
    public void TgaEncoder_Bit24_WithRunLengthEncoding_Works<TPixel>(TestImageProvider<TPixel> provider, TgaBitsPerPixel bitsPerPixel = TgaBitsPerPixel.Bit24)
        where TPixel : unmanaged, IPixel<TPixel> => TestTgaEncoderCore(provider, bitsPerPixel, TgaCompression.RunLength);

    [Theory]
    [WithFile(Bit32BottomLeft, PixelTypes.Rgba32)]
    public void TgaEncoder_Bit32_WithRunLengthEncoding_Works<TPixel>(TestImageProvider<TPixel> provider, TgaBitsPerPixel bitsPerPixel = TgaBitsPerPixel.Bit32)
        where TPixel : unmanaged, IPixel<TPixel> => TestTgaEncoderCore(provider, bitsPerPixel, TgaCompression.RunLength);

    [Theory]
    [WithFile(WhiteStripesPattern, PixelTypes.Rgba32, 2748)]
    public void TgaEncoder_DoesNotAlwaysUseRunLengthPackets<TPixel>(TestImageProvider<TPixel> provider, int expectedBytes)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // The test image has alternating black and white pixels, which should make using always RLE data inefficient.
        using Image<TPixel> image = provider.GetImage();
        TgaEncoder options = new() { BitsPerPixel = TgaBitsPerPixel.Bit24, Compression = TgaCompression.RunLength };

        using MemoryStream memStream = new();
        image.Save(memStream, options);
        byte[] imageBytes = memStream.ToArray();

        Assert.Equal(expectedBytes, imageBytes.Length);
    }

    /// <summary>
    /// The compression of the encoder options replaces the compression of the metadata.
    /// </summary>
    /// <param name="imagePath">The image path.</param>
    /// <param name="encoderCompression">The compression of the encoder options.</param>
    /// <param name="expectedImageType">The expected image type in the file header.</param>
    [Theory]
    [InlineData(Bit24RleBottomLeft, null, (byte)TgaImageType.RleTrueColor)]
    [InlineData(Bit24RleBottomLeft, TgaCompression.None, (byte)TgaImageType.TrueColor)]
    [InlineData(Bit24BottomLeft, null, (byte)TgaImageType.TrueColor)]
    [InlineData(Bit24BottomLeft, TgaCompression.RunLength, (byte)TgaImageType.RleTrueColor)]
    public void TgaEncoder_Compression_EncoderOverridesMetadata(string imagePath, TgaCompression? encoderCompression, byte expectedImageType)
    {
        // The decoder sets the compression of the metadata. The encoder value replaces it.
        using Image<Rgba32> input = TestFile.Create(imagePath).CreateRgba32Image();
        using MemoryStream stream = new();
        input.Save(stream, new TgaEncoder { Compression = encoderCompression });

        // The image type is byte 2 of the file header.
        Assert.Equal(expectedImageType, stream.GetBuffer()[2]);
    }

    // Run length encoded pixels should not exceed row boundaries.
    // https://github.com/SixLabors/ImageSharp/pull/2172
    [Fact]
    public void TgaEncoder_RunLengthDoesNotCrossRowBoundaries()
    {
        TgaEncoder options = new() { Compression = TgaCompression.RunLength };

        using Image<Rgba32> input = new(30, 30);
        using MemoryStream memStream = new();
        input.Save(memStream, options);
        byte[] imageBytes = memStream.ToArray();
        Assert.Equal(138, imageBytes.Length);
    }

    [Theory]
    [WithFile(Bit32BottomLeft, PixelTypes.Rgba32, TgaBitsPerPixel.Bit32)]
    [WithFile(Bit24BottomLeft, PixelTypes.Rgba32, TgaBitsPerPixel.Bit24)]
    public void TgaEncoder_WorksWithDiscontiguousBuffers<TPixel>(TestImageProvider<TPixel> provider, TgaBitsPerPixel bitsPerPixel)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        provider.LimitAllocatorBufferCapacity().InPixelsSqrt(100);
        TestTgaEncoderCore(provider, bitsPerPixel, TgaCompression.RunLength);
    }

    [Fact]
    public void Encode_WithTransparentColorBehaviorClear_Works()
    {
        // arrange
        using Image<Rgba32> image = new(50, 50);
        TgaEncoder encoder = new()
        {
            BitsPerPixel = TgaBitsPerPixel.Bit32,
            TransparentColorMode = TransparentColorMode.Clear,
        };
        Rgba32 rgba32 = Color.Blue.ToPixel<Rgba32>();
        image.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < image.Height; y++)
            {
                Span<Rgba32> rowSpan = accessor.GetRowSpan(y);

                // Half of the test image should be transparent.
                if (y > 25)
                {
                    rgba32.A = 0;
                }

                rowSpan.Fill(rgba32);
            }
        });

        // act
        using Image<Rgba32> actual = image.RoundTripThroughEncoder<Rgba32>(encoder);

        // assert
        Rgba32 expectedColor = Color.Blue.ToPixel<Rgba32>();

        actual.ProcessPixelRows(accessor =>
        {
            Rgba32 transparent = Color.Transparent.ToPixel<Rgba32>();
            for (int y = 0; y < accessor.Height; y++)
            {
                Span<Rgba32> rowSpan = accessor.GetRowSpan(y);

                if (y > 25)
                {
                    expectedColor = transparent;
                }

                for (int x = 0; x < accessor.Width; x++)
                {
                    Assert.Equal(expectedColor, rowSpan[x]);
                }
            }
        });
    }

    private static void TestTgaEncoderCore<TPixel>(
        TestImageProvider<TPixel> provider,
        TgaBitsPerPixel bitsPerPixel,
        TgaCompression compression = TgaCompression.None,
        bool useExactComparer = true,
        float compareTolerance = 0.01f)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using Image<TPixel> image = provider.GetImage();
        TgaEncoder encoder = new() { BitsPerPixel = bitsPerPixel, Compression = compression };

        using MemoryStream memStream = new(File.ReadAllBytes(provider.Utility.SaveTestOutputFile(image, null, encoder)));

        using Image<TPixel> encodedImage = (Image<TPixel>)Image.Load(memStream);
        ImageComparingUtils.CompareWithReferenceDecoder(provider, encodedImage, useExactComparer, compareTolerance);
    }
}
