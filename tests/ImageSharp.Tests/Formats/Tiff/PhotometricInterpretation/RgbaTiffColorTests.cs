// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers.Binary;
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.Formats.Tiff.ColorConverters;
using SixLabors.ImageSharp.Formats.Tiff.Readers;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Tests.Common;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.Formats.Tiff.PhotometricInterpretation;

[Trait("Format", "Tiff")]
public class RgbaTiffColorTests : PhotometricInterpretationTestBase
{
    [Fact]
    public void DecodeUsesAlphaChannelBitDepth()
    {
        // The single pixel packs 4-bit RGB followed by 8-bit alpha. Using the blue-channel width for alpha would consume
        // only the first alpha nibble and leave the decoded opacity at 8 instead of 128.
        byte[] input = [0xF0, 0x88, 0x00];
        Rgba32[][] expected = [[new Rgba32(255, 0, 136, 128)]];

        AssertDecode(expected, pixels =>
        {
            RgbaTiffColor<Rgba32> color = new(Configuration.Default, TiffExtraSampleType.UnassociatedAlphaData, new TiffBitsPerSample(4, 4, 4, 8));
            color.Decode(input, pixels, 0, 0, 1, 1);
        });
    }

    [Fact]
    public void DecodeAssociatedAlphaRestoresLogicalColor()
    {
        byte[] input = [64, 32, 16, 128];
        Rgba32[][] expected = [[new Rgba32(128, 64, 32, 128)]];

        AssertDecode(expected, pixels =>
        {
            RgbaTiffColor<Rgba32> color = new(Configuration.Default, TiffExtraSampleType.AssociatedAlphaData, new TiffBitsPerSample(8, 8, 8, 8));
            color.Decode(input, pixels, 0, 0, 1, 1);
        });
    }

    [Fact]
    public void DecodeUnassociatedAlphaAssociatesDestinationStorage()
    {
        byte[] input = [128, 64, 32, 128];
        using Image<Rgba32P> image = new(1, 1);

        RgbaTiffColor<Rgba32P> color = new(Configuration.Default, TiffExtraSampleType.UnassociatedAlphaData, new TiffBitsPerSample(8, 8, 8, 8));
        color.Decode(input, image.Frames.RootFrame.PixelBuffer, 0, 0, 1, 1);

        // The decoder receives straight TIFF channels, while Rgba32P stores RGB multiplied by its quantized alpha byte.
        Assert.Equal(new Rgba32P(64, 32, 16, 128), image[0, 0]);
    }

    /// <summary>
    /// Checks straight color recovery for transparent, translucent and opaque TIFF samples.
    /// </summary>
    [Theory]
    [InlineData(0, 0, 0, 0, 0, 0, 0, 0)]
    [InlineData(42, 84, 128, 0, 0, 0, 0, 0)]
    [InlineData(65535, 65535, 65535, 0, 0, 0, 0, 0)]
    [InlineData(65535, 65535, 65535, 65535, 65535, 65535, 65535, 65535)]
    [InlineData(32767, 0, 0, 65535, 32767, 0, 0, 65535)]
    [InlineData(0, 32767, 0, 65535, 0, 32767, 0, 65535)]
    [InlineData(0, 0, 32767, 65535, 0, 0, 32767, 65535)]
    [InlineData(32766, 0, 0, 32766, 65535, 0, 0, 32766)] // Red, 50% Alpha
    [InlineData(0, 32766, 0, 32766, 0, 65535, 0, 32766)] // Green, 50% Alpha
    [InlineData(0, 0, 32766, 32766, 0, 0, 65535, 32766)] // Blue, 50% Alpha

    // 8191 * 65535 / 16383 is just below 32765.5. Round once to the nearest 16-bit code.
    [InlineData(8191, 0, 0, 16383, 32765, 0, 0, 16383)] // Red, 25% Alpha
    [InlineData(0, 8191, 0, 16383, 0, 32765, 0, 16383)] // Green, 25% Alpha
    [InlineData(0, 0, 8191, 16383, 0, 0, 32765, 16383)] // Blue, 25% Alpha
    [InlineData(8191, 0, 0, 0, 0, 0, 0, 0)] // Red, 0% Alpha
    [InlineData(0, 8191, 0, 0, 0, 0, 0, 0)] // Green, 0% Alpha
    [InlineData(0, 0, 8191, 0, 0, 0, 0, 0)] // Blue, 0% Alpha
    public void DecodeAssociatedRgba16_ReturnsStraightComponents(
        ushort r,
        ushort g,
        ushort b,
        ushort a,
        ushort expectedR,
        ushort expectedG,
        ushort expectedB,
        ushort expectedA)
    {
        byte[] data = new byte[8];
        BinaryPrimitives.WriteUInt16LittleEndian(data, r);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), g);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), b);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6), a);

        using Image<Rgba64> image = new(1, 1);
        using TiffRgba64LittleEndianDecoder<Rgba64> decoder = new(Configuration.Default, true);
        decoder.Decode(data, image.Frames.RootFrame.PixelBuffer, 0, 0, 1, 1);

        Assert.Equal(new Rgba64(expectedR, expectedG, expectedB, expectedA), image[0, 0]);
    }

    /// <summary>
    /// Checks that zero alpha clears stored RGB for both straight and associated output.
    /// </summary>
    [Theory]
    [InlineData(24)]
    [InlineData(32)]
    public void DecodeAssociatedWideRgba_WithZeroAlpha_ClearsColor(int bits)
    {
        // Each big-endian input contains nonzero RGB followed by a zero alpha sample.
        byte[] data = bits == 24
            ? [0x12, 0x34, 0x56, 0x65, 0x43, 0x21, 0xAB, 0xCD, 0xEF, 0, 0, 0]
            : [0x12, 0x34, 0x56, 0x78, 0x65, 0x43, 0x21, 0xAB, 0xAB, 0xCD, 0xEF, 0x12, 0, 0, 0, 0];

        Assert.Equal(default, Decode<Rgba64>(bits, data));
        Assert.Equal(default, Decode<Rgba32P>(bits, data));

        static TPixel Decode<TPixel>(int bits, byte[] data)
            where TPixel : unmanaged, IPixel<TPixel>
        {
            using Image<TPixel> image = new(1, 1);
            using TiffBaseColorDecoder<TPixel> decoder = bits == 24
                ? new TiffColorDecoder<TPixel, TiffRgba24Source, TiffRgbaOperator>(
                    Configuration.Default,
                    new TiffRgba24Source(isBigEndian: true, planar: false),
                    new TiffRgbaOperator(1F / 0xFFFFFF, associated: true))
                : new TiffRgba32PackedDecoder<TPixel>(Configuration.Default, isBigEndian: true, associated: true);

            decoder.Decode(data, image.Frames.RootFrame.PixelBuffer, 0, 0, 1, 1);
            return image[0, 0];
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DecodeRgba16_BigEndianMatchesLittleEndianForTargetPixelTypes(bool associated) => FeatureTestRunner.RunWithHwIntrinsicsFeature(
        AssertRgba16ByteOrders,
        associated,
        HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks known 16-bit colors after endian conversion and destination alpha packing.
    /// </summary>
    /// <param name="associatedText">Whether stored RGB is premultiplied.</param>
    private static void AssertRgba16ByteOrders(string associatedText)
    {
        bool associated = FeatureTestRunner.Deserialize<bool>(associatedText);
        TiffExtraSampleType extraSamplesType = associated ? TiffExtraSampleType.AssociatedAlphaData : TiffExtraSampleType.UnassociatedAlphaData;
        const int width = 65;

        // Every code is an eight-bit value times 257, giving exact expected target bytes.
        // The three-sample period crosses complete 32-pixel ushort groups and the final scalar tail.
        // The second pixel has RGB under zero alpha. TIFF gives associated samples with zero alpha no color.
        ReadOnlySpan<ushort> samplePixels = [16448, 8224, 4112, 32896, 4112, 8224, 16448, 0, 51400, 25700, 12850, 65535];
        ushort[] samples = new ushort[width * 4];

        for (int x = 0; x < width; x++)
        {
            samplePixels.Slice((x % 3) * 4, 4).CopyTo(samples.AsSpan(x * 4, 4));
        }

        byte[] littleEndian = new byte[samples.Length * 2];
        byte[] bigEndian = new byte[samples.Length * 2];

        for (int i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(littleEndian.AsSpan(i * 2), samples[i]);
            BinaryPrimitives.WriteUInt16BigEndian(bigEndian.AsSpan(i * 2), samples[i]);
        }

        using Image<Rgba32> littleRgba32 = new(width, 1);
        using Image<Rgba32> bigRgba32 = new(width, 1);
        using Image<Rgba32P> littleRgba32P = new(width, 1);
        using Image<Rgba32P> bigRgba32P = new(width, 1);
        using Image<Rgba64P> littleRgba64P = new(width, 1);
        using Image<Rgba64P> bigRgba64P = new(width, 1);

        using TiffRgba64LittleEndianDecoder<Rgba32> littleDecoder = new(Configuration.Default, associated);
        littleDecoder.Decode(littleEndian, littleRgba32.Frames.RootFrame.PixelBuffer, 0, 0, width, 1);

        new TiffRgba64BigEndianDecoder<Rgba32>(
            Configuration.Default,
            extraSamplesType == TiffExtraSampleType.AssociatedAlphaData).Decode(bigEndian, bigRgba32.Frames.RootFrame.PixelBuffer, 0, 0, width, 1);

        using TiffRgba64LittleEndianDecoder<Rgba32P> littleAssociatedDecoder = new(Configuration.Default, associated);
        littleAssociatedDecoder.Decode(littleEndian, littleRgba32P.Frames.RootFrame.PixelBuffer, 0, 0, width, 1);

        new TiffRgba64BigEndianDecoder<Rgba32P>(
            Configuration.Default,
            extraSamplesType == TiffExtraSampleType.AssociatedAlphaData).Decode(bigEndian, bigRgba32P.Frames.RootFrame.PixelBuffer, 0, 0, width, 1);

        using TiffRgba64LittleEndianDecoder<Rgba64P> littleWordDecoder = new(Configuration.Default, associated);
        littleWordDecoder.Decode(littleEndian, littleRgba64P.Frames.RootFrame.PixelBuffer, 0, 0, width, 1);

        new TiffRgba64BigEndianDecoder<Rgba64P>(
            Configuration.Default,
            extraSamplesType == TiffExtraSampleType.AssociatedAlphaData).Decode(bigEndian, bigRgba64P.Frames.RootFrame.PixelBuffer, 0, 0, width, 1);

        for (int x = 0; x < width; x++)
        {
            Rgba32 expected = (x % 3) switch
            {
                0 => associated ? new Rgba32(128, 64, 32, 128) : new Rgba32(64, 32, 16, 128),
                1 => associated ? new Rgba32(0, 0, 0, 0) : new Rgba32(16, 32, 64, 0),
                _ => new Rgba32(200, 100, 50, 255)
            };

            Rgba32P expectedAssociated = (x % 3) switch
            {
                0 => associated ? new Rgba32P(64, 32, 16, 128) : new Rgba32P(32, 16, 8, 128),
                1 => new Rgba32P(0, 0, 0, 0),
                _ => new Rgba32P(200, 100, 50, 255)
            };

            // Associated words are stored unchanged, except that zero alpha clears RGB.
            // Straight words are multiplied by alpha and rounded to the nearest word.
            Rgba64P expectedWords = (x % 3) switch
            {
                0 => associated ? new Rgba64P(16448, 8224, 4112, 32896) : new Rgba64P(8256, 4128, 2064, 32896),
                1 => new Rgba64P(0, 0, 0, 0),
                _ => new Rgba64P(51400, 25700, 12850, 65535)
            };

            Assert.Equal(expected, littleRgba32[x, 0]);
            Assert.Equal(expected, bigRgba32[x, 0]);
            Assert.Equal(expectedAssociated, littleRgba32P[x, 0]);
            Assert.Equal(expectedAssociated, bigRgba32P[x, 0]);
            Assert.Equal(expectedWords, littleRgba64P[x, 0]);
            Assert.Equal(expectedWords, bigRgba64P[x, 0]);
        }
    }
}
