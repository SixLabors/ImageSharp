// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers.Binary;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.Formats.Tiff.Constants;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Tests.Memory;
using SixLabors.ImageSharp.Tests.TestUtilities.ImageComparison;
using static SixLabors.ImageSharp.Tests.TestImages.Tiff;

namespace SixLabors.ImageSharp.Tests.Formats.Tiff;

/// <summary>
/// Tests strip allocation and directory traversal with stored TIFF inputs.
/// </summary>
[Trait("Format", "Tiff")]
[ValidateDisposedMemoryAllocations]
public class TiffDecoderStripLayoutTests
{
    /// <summary>
    /// The ImageWidth tag.
    /// </summary>
    private const ushort TiffImageWidthTag = 256;

    /// <summary>
    /// The ImageLength tag.
    /// </summary>
    private const ushort TiffImageLengthTag = 257;

    /// <summary>
    /// The RowsPerStrip tag.
    /// </summary>
    private const ushort TiffRowsPerStripTag = 278;

    /// <summary>
    /// The StripByteCounts tag.
    /// </summary>
    private const ushort TiffStripByteCountsTag = 279;

    /// <summary>
    /// The PlanarConfiguration tag.
    /// </summary>
    private const ushort TiffPlanarConfigurationTag = 284;

    /// <summary>
    /// The TileWidth tag.
    /// </summary>
    private const ushort TiffTileWidthTag = 322;

    /// <summary>
    /// The TileLength tag.
    /// </summary>
    private const ushort TiffTileLengthTag = 323;

    /// <summary>
    /// The StripOffsets tag.
    /// </summary>
    private const ushort TiffStripOffsetsTag = 273;

    /// <summary>
    /// The TileByteCounts tag.
    /// </summary>
    private const ushort TiffTileByteCountsTag = 325;

    /// <summary>
    /// The YCbCrSubSampling tag.
    /// </summary>
    private const ushort TiffYCbCrSubSamplingTag = 530;

    /// <summary>
    /// A missing RowsPerStrip or a value greater than the image height describes one strip per plane.
    /// </summary>
    /// <param name="path">The stored TIFF input.</param>
    [Theory]
    [InlineData(ChunkyRowsPerStripMissing)]
    [InlineData(ChunkyRowsPerStripLarge)]
    [InlineData(ChunkyRowsPerStripMax)]
    [InlineData(PlanarRowsPerStripMissing)]
    [InlineData(PlanarRowsPerStripLarge)]
    [InlineData(PlanarRowsPerStripMax)]
    public void Decode_RowsPerStripMissingOrAboveHeight_DecodesAllRows(string path)
    {
        using Image<Rgb24> expected = Image.Load<Rgb24>(TestFile.Create(StripLayoutRgbReference).Bytes);
        byte[] data = TestFile.Create(path).Bytes;

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new() { SegmentIntegrityHandling = integrity };
            using Image<Rgb24> actual = Image.Load<Rgb24>(options, data);

            ImageComparer.Exact.VerifySimilarity(expected, actual);
        }
    }

    /// <summary>
    /// Reading an uncompressed strip in rows preserves every 16-bit component.
    /// </summary>
    /// <param name="path">The stored single-strip or multiple-strip input.</param>
    [Theory]
    [InlineData(ChunkyRgb16SingleStrip)]
    [InlineData(ChunkyRgb16MultipleStrips)]
    [InlineData(PlanarRgb16SingleStrip)]
    [InlineData(PlanarRgb16MultipleStrips)]
    public void Decode_UncompressedStripAboveBufferLimit_DecodesAllRows(string path)
    {
        byte[] data = TestFile.Create(path).Bytes;
        using Image<Rgb48> expected = Image.Load<Rgb48>(data);
        Configuration configuration = Configuration.Default.Clone();
        configuration.MemoryAllocator = MemoryAllocator.Create(new MemoryAllocatorOptions { SingleBufferAllocationLimitMegabytes = 1 });

        // Each full strip exceeds 1 MiB, including each separate plane. A row fits within the limit.
        // The final strip in the multiple-strip inputs contains only the remaining 100 rows.
        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new() { Configuration = configuration, SegmentIntegrityHandling = integrity };
            using Image<Rgb48> actual = Image.Load<Rgb48>(options, data);

            ImageComparer.Exact.VerifySimilarity(expected, actual);
        }
    }

    /// <summary>
    /// Subsampled chroma planes require fewer stored samples than their expanded destination buffers.
    /// </summary>
    [Fact]
    public void Decode_SubsampledPlanarYCbCr_DoesNotRequireExpandedChromaInFile()
    {
        byte[] data = TestFile.Create(PlanarYCbCrSubsampled).Bytes;

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new() { SegmentIntegrityHandling = integrity };
            using Image<Rgb24> image = Image.Load<Rgb24>(options, data);

            // Y = 64 with neutral Cb and Cr = 128 represents gray 64 in every pixel.
            Assert.Equal(new Size(4, 2), image.Size);
            for (int y = 0; y < image.Height; y++)
            {
                for (int x = 0; x < image.Width; x++)
                {
                    Assert.Equal(new Rgb24(64, 64, 64), image[x, y]);
                }
            }
        }
    }

    /// <summary>
    /// A zero strip height is invalid in every integrity mode.
    /// </summary>
    /// <param name="path">The stored TIFF with RowsPerStrip set to zero.</param>
    [Theory]
    [InlineData(ChunkyRowsPerStripZero)]
    [InlineData(PlanarRowsPerStripZero)]
    public void Decode_ZeroRowsPerStrip_ThrowsImageFormatException(string path)
    {
        byte[] data = TestFile.Create(path).Bytes;

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new() { SegmentIntegrityHandling = integrity };
            Assert.Throws<ImageFormatException>(() =>
            {
                using Image<Rgb24> image = Image.Load<Rgb24>(options, data);
            });
        }
    }

    /// <summary>
    /// Short image data follows the integrity policy without reading past the declared strip or reusing old samples.
    /// </summary>
    /// <param name="path">The stored TIFF whose strip ends halfway through its second row.</param>
    /// <param name="limitBuffer">Whether to force row-by-row reads.</param>
    [Theory]
    [InlineData(ChunkyRgb16ShortStrip, false)]
    [InlineData(ChunkyRgb16ShortStrip, true)]
    [InlineData(PlanarRgb16ShortStrip, false)]
    [InlineData(PlanarRgb16ShortStrip, true)]
    public void Decode_ShortUncompressedStrip_UsesImageDataIntegrityPolicy(string path, bool limitBuffer)
    {
        byte[] data = TestFile.Create(path).Bytes;
        Configuration configuration = Configuration.Default.Clone();
        if (limitBuffer)
        {
            configuration.MemoryAllocator = MemoryAllocator.Create(new MemoryAllocatorOptions { SingleBufferAllocationLimitMegabytes = 1 });
        }

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new() { Configuration = configuration, SegmentIntegrityHandling = integrity };
            if (integrity != SegmentIntegrityHandling.IgnoreImageData)
            {
                Assert.Throws<InvalidImageContentException>(() =>
                {
                    using Image<Rgb48> image = Image.Load<Rgb48>(options, data);
                });
            }
            else
            {
                using Image<Rgb48> image = Image.Load<Rgb48>(options, data);

                // The fixtures contain more bytes after StripByteCounts. Those bytes must not become image samples.
                // Samples before the declared end survive. Missing samples are zero in both read paths.
                Assert.Equal(new Rgb48(0, 13621, 27242), image[0, 0]);
                Assert.Equal(new Rgb48(25957, 39578, 53199), image[0, 1]);
                Assert.Equal(default, image[1023, 1]);
                Assert.Equal(default, image[0, 2]);
                Assert.Equal(default, image[1023, 699]);
            }
        }
    }

    /// <summary>
    /// A compressed planar strip can decode fewer samples than the plane has. The missing samples are zero, not the bytes of pooled memory.
    /// </summary>
    [Fact]
    public void Decode_PlanarPackBitsStripWithMissingSamples_DoesNotUsePooledMemory()
    {
        const int size = 64;

        // Each plane has one PackBits strip: a literal run of one byte. A plane needs 4096 bytes.
        byte[] strip = [0x00, 0x2A];
        const int entryCount = 10;
        const int bitsPerSampleOffset = 8 + 2 + (entryCount * 12) + 4;
        const int stripOffsetsOffset = bitsPerSampleOffset + 6;
        const int stripByteCountsOffset = stripOffsetsOffset + 12;
        const int dataOffset = stripByteCountsOffset + 12;

        using MemoryStream stream = new();
        using (BinaryWriter writer = new(stream, System.Text.Encoding.ASCII, true))
        {
            void WriteEntry(ushort tag, ushort type, uint count, uint value)
            {
                writer.Write(tag);
                writer.Write(type);
                writer.Write(count);
                writer.Write(value);
            }

            // Little-endian header with the IFD at offset 8. Type 3 is SHORT and type 4 is LONG.
            writer.Write((byte)'I');
            writer.Write((byte)'I');
            writer.Write((ushort)42);
            writer.Write(8u);
            writer.Write((ushort)entryCount);
            WriteEntry(TiffImageWidthTag, 4, 1, size);
            WriteEntry(TiffImageLengthTag, 4, 1, size);
            WriteEntry(258, 3, 3, bitsPerSampleOffset);
            WriteEntry(259, 3, 1, (uint)TiffCompression.PackBits);
            WriteEntry(262, 3, 1, (uint)TiffPhotometricInterpretation.Rgb);
            WriteEntry(TiffStripOffsetsTag, 4, 3, stripOffsetsOffset);
            WriteEntry(277, 3, 1, 3);
            WriteEntry(TiffRowsPerStripTag, 4, 1, size);
            WriteEntry(TiffStripByteCountsTag, 4, 3, stripByteCountsOffset);
            WriteEntry(TiffPlanarConfigurationTag, 3, 1, (uint)TiffPlanarConfiguration.Planar);
            writer.Write(0u);

            for (int i = 0; i < 3; i++)
            {
                writer.Write((ushort)8);
            }

            for (int i = 0; i < 3; i++)
            {
                writer.Write((uint)(dataOffset + (i * strip.Length)));
            }

            for (int i = 0; i < 3; i++)
            {
                writer.Write((uint)strip.Length);
            }

            for (int i = 0; i < 3; i++)
            {
                writer.Write(strip);
            }
        }

        // The allocator fills new memory with a value that is not zero, as pooled memory can be.
        Configuration configuration = Configuration.Default.Clone();
        configuration.MemoryAllocator = new TestMemoryAllocator(0x3F);
        DecoderOptions options = new() { Configuration = configuration };

        using Image<Rgb24> image = Image.Load<Rgb24>(options, stream.ToArray());

        Assert.Equal(new Rgb24(0x2A, 0x2A, 0x2A), image[0, 0]);
        Assert.Equal(default, image[1, 0]);
        Assert.Equal(default, image[size - 1, size - 1]);
    }

    /// <summary>
    /// A failed image allocation reports the declared dimensions.
    /// </summary>
    [Fact]
    public void Decode_FrameAboveAllocationLimit_ThrowsWithRealDimensions()
    {
        byte[] data = TestFile.Create(FrameAboveAllocationLimit).Bytes;
        Configuration configuration = Configuration.Default.Clone();
        configuration.MemoryAllocator = MemoryAllocator.Create(new MemoryAllocatorOptions { AllocationLimitMegabytes = 100 });
        DecoderOptions options = new() { Configuration = configuration };

        InvalidImageContentException ex = Assert.Throws<InvalidImageContentException>(() =>
        {
            using Image<L8> image = Image.Load<L8>(options, data);
        });

        Assert.Contains("20000x15000", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Directory links determine frame order even when their file offsets decrease.
    /// </summary>
    /// <param name="path">The stored TIFF or BigTIFF with reversed directory offsets.</param>
    [Theory]
    [InlineData(ReverseDirectories)]
    [InlineData(BigTiffReverseDirectories)]
    public void Decode_DirectoriesStoredInReverseFileOrder_DecodesAllFrames(string path)
    {
        byte[] data = TestFile.Create(path).Bytes;

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new() { SegmentIntegrityHandling = integrity };
            using Image<L8> image = Image.Load<L8>(options, data);
            ImageInfo info = Image.Identify(options, data);

            Assert.Equal(2, image.Frames.Count);
            Assert.Equal(2, info.FrameMetadataCollection.Count);
            Assert.Equal(new Size(2, 2), image.Size);
            Assert.Equal(new L8(10), image.Frames[0][0, 0]);
            Assert.Equal(new L8(11), image.Frames[0][1, 0]);
            Assert.Equal(new L8(12), image.Frames[0][0, 1]);
            Assert.Equal(new L8(13), image.Frames[0][1, 1]);
            Assert.Equal(new L8(20), image.Frames[1][0, 0]);
            Assert.Equal(new L8(21), image.Frames[1][1, 0]);
            Assert.Equal(new L8(22), image.Frames[1][0, 1]);
            Assert.Equal(new L8(23), image.Frames[1][1, 1]);
        }
    }

    /// <summary>
    /// A repeated directory offset is a structural error in every integrity mode.
    /// </summary>
    /// <param name="path">The stored TIFF or BigTIFF with a circular directory chain.</param>
    [Theory]
    [InlineData(DirectoryLoopOne)]
    [InlineData(DirectoryLoopTwo)]
    [InlineData(DirectoryLoopTwoReverse)]
    [InlineData(DirectoryLoopThreeReverse)]
    [InlineData(BigTiffDirectoryLoopOne)]
    [InlineData(BigTiffDirectoryLoopTwo)]
    [InlineData(BigTiffDirectoryLoopTwoReverse)]
    [InlineData(BigTiffDirectoryLoopThreeReverse)]
    public void Decode_DirectoryChainRevisitsDirectory_ThrowsImageFormatException(string path)
    {
        byte[] data = TestFile.Create(path).Bytes;

        foreach (SegmentIntegrityHandling integrity in Enum.GetValues<SegmentIntegrityHandling>())
        {
            DecoderOptions options = new() { SegmentIntegrityHandling = integrity };
            ImageFormatException identifyError = Assert.Throws<ImageFormatException>(() => Image.Identify(options, data));
            ImageFormatException decodeError = Assert.Throws<ImageFormatException>(() =>
            {
                using Image<L8> image = Image.Load<L8>(options, data);
            });

            Assert.Contains("circular", identifyError.Message, StringComparison.Ordinal);
            Assert.Contains("circular", decodeError.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A chunky tiled IFD can store its tile layout in the strip tags. Without StripByteCounts, the tiles have no byte counts. The decoder rejects the IFD
    /// before the frame exists.
    /// </summary>
    [Fact]
    public void Decode_TiledStripOffsetsWithoutByteCounts_ThrowsImageFormatException()
    {
        using Image<Rgb24> source = CreateNoiseImage(16, 16, 4);
        using MemoryStream stream = new();
        source.SaveAsTiff(stream);
        byte[] data = stream.ToArray();

        // The tile tags take the places of RowsPerStrip and StripByteCounts. Thus the IFD has StripOffsets, TileWidth and TileLength, and no byte counts.
        SetDirectoryTag(data, 0, TiffRowsPerStripTag, TiffTileWidthTag);
        SetDirectoryTag(data, 0, TiffStripByteCountsTag, TiffTileLengthTag);
        SetDirectoryTagValue(data, 0, TiffTileWidthTag, 16);
        SetDirectoryTagValue(data, 0, TiffTileLengthTag, 16);

        ImageFormatException exception = Assert.Throws<ImageFormatException>(() =>
        {
            using Image<Rgb24> image = Image.Load<Rgb24>(data);
        });

        Assert.Equal("StripByteCounts are missing and are required for decoding the TIFF image!", exception.Message);
    }

    /// <summary>
    /// TIFF 6.0 requires TileByteCounts with TileOffsets (section 15, page 68). The decoder rejects a tiled IFD without TileByteCounts before the frame
    /// exists.
    /// </summary>
    [Fact]
    public void Decode_TileOffsetsWithoutTileByteCounts_ThrowsImageFormatException()
    {
        byte[] data = [.. TestFile.Create(TiledChunky).Bytes];

        // Tag 65000 is in the private range, and the decoder does not use it. Thus the IFD has TileOffsets and no TileByteCounts.
        SetDirectoryTag(data, 0, TiffTileByteCountsTag, 65000);

        ImageFormatException exception = Assert.Throws<ImageFormatException>(() =>
        {
            using Image<Rgb24> image = Image.Load<Rgb24>(data);
        });

        Assert.Equal("TileByteCounts are missing and are required for decoding the TIFF image!", exception.Message);
    }

    /// <summary>
    /// A file can hold more strips than the image height needs. The last strip of the image then has fewer rows than RowsPerStrip. The decoder reads those
    /// rows, and no extra strip, as libtiff does.
    /// </summary>
    [Fact]
    public void Decode_ChunkyStripsAfterLastRow_DecodesShortLastStrip()
    {
        // A row of 1000 Rgb24 pixels is 3000 bytes. Thus the encoder writes 2 rows in each 8 KB strip: 3 strips for 5 rows.
        using Image<Rgb24> source = CreateNoiseImage(1000, 5, 5);
        using MemoryStream stream = new();
        source.SaveAsTiff(stream, new TiffEncoder { Compression = TiffCompression.None });
        byte[] data = stream.ToArray();

        // With 3 rows, the image needs 2 strips. The second strip has 1 row. The third strip is extra.
        SetDirectoryTagValue(data, 0, TiffImageLengthTag, 3);

        using Image<Rgb24> expected = source.Clone(x => x.Crop(new Rectangle(0, 0, 1000, 3)));
        using Image<Rgb24> actual = Image.Load<Rgb24>(data);
        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    /// <summary>
    /// "If SamplesPerPixel is 1, PlanarConfiguration is irrelevant". See TIFF 6.0 specification, section 8, page 38. A one-sample image with
    /// PlanarConfiguration 2 decodes as the same chunky image.
    /// </summary>
    [Fact]
    public void Decode_OneSamplePlanar_DecodesAsChunky()
    {
        using Image<Rgb24> source = CreateNoiseImage(16, 16, 6);
        using MemoryStream stream = new();
        TiffEncoder encoder = new() { BitsPerPixel = TiffBitsPerPixel.Bit8, PhotometricInterpretation = TiffPhotometricInterpretation.BlackIsZero };
        source.SaveAsTiff(stream, encoder);
        byte[] original = stream.ToArray();

        byte[] data = [.. original];
        SetDirectoryTagValue(data, 0, TiffPlanarConfigurationTag, 2);

        using Image<Rgb24> expected = Image.Load<Rgb24>(original);
        using Image<Rgb24> actual = Image.Load<Rgb24>(data);
        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    /// <summary>
    /// TIFF 6.0 allows only the YCbCrSubSampling values 1, 2 and 4 (section 21, page 92). A zero factor is not valid, and the TIFF YCbCr readers cannot
    /// divide by it.
    /// </summary>
    /// <param name="horizontal">The horizontal subsampling factor.</param>
    /// <param name="vertical">The vertical subsampling factor.</param>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(2, 0)]
    public void Decode_ZeroYCbCrSubSampling_ThrowsImageFormatException(ushort horizontal, ushort vertical)
    {
        byte[] data = [.. TestFile.Create(FlowerYCbCr888Contiguoush2v2).Bytes];

        // The entry holds the two SHORT factors in its 4-byte value field.
        Span<byte> value = GetDirectoryEntry(data, 0, TiffYCbCrSubSamplingTag)[8..];
        BinaryPrimitives.WriteUInt16LittleEndian(value, horizontal);
        BinaryPrimitives.WriteUInt16LittleEndian(value[2..], vertical);

        Assert.Throws<ImageFormatException>(() =>
        {
            using Image<Rgb24> image = Image.Load<Rgb24>(data);
        });
    }

    /// <summary>
    /// The nested JPEG decoder does not read the TIFF YCbCrSubSampling values. Thus a zero factor does not stop the decode of JPEG data. Only the TIFF YCbCr
    /// readers divide by the factors.
    /// </summary>
    [Fact]
    public void Decode_JpegWithZeroYCbCrSubSampling_DecodesImage()
    {
        byte[] original = TestFile.Create(YCbCrJpegCompressed).Bytes;
        byte[] data = [.. original];

        // The entry holds the two SHORT factors in its 4-byte value field.
        GetDirectoryEntry(data, 0, TiffYCbCrSubSamplingTag)[8..].Clear();

        using Image<Rgba32> expected = Image.Load<Rgba32>(original);
        using Image<Rgba32> actual = Image.Load<Rgba32>(data);
        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    /// <summary>
    /// TIFF 6.0 requires ImageWidth and ImageLength (section 8, page 34). An image frame without pixels is not valid. The decoder rejects it before it
    /// allocates the frame.
    /// </summary>
    /// <param name="tag">The ImageWidth or the ImageLength tag.</param>
    [Theory]
    [InlineData(TiffImageWidthTag)]
    [InlineData(TiffImageLengthTag)]
    public void Decode_ZeroWidthOrHeight_ThrowsImageFormatException(ushort tag)
    {
        using Image<Rgb24> source = CreateNoiseImage(16, 16, 7);
        using MemoryStream stream = new();
        source.SaveAsTiff(stream);
        byte[] data = stream.ToArray();
        SetDirectoryTagValue(data, 0, tag, 0);

        Assert.Throws<ImageFormatException>(() =>
        {
            using Image<Rgb24> image = Image.Load<Rgb24>(data);
        });
    }

    /// <summary>
    /// Planar offsets are grouped by plane, StripsPerImage entries for each plane. StripsPerImage comes from the image height. See TIFF 6.0 specification,
    /// section 8, RowsPerStrip and StripOffsets, pages 39-40. The decoder ignores the extra offsets at the end of the list, as libtiff does.
    /// </summary>
    [Fact]
    public void Decode_PlanarExtraStripOffsets_UsesStripsOfImageHeight()
    {
        // The file is 1024 x 700 with 600 rows per strip: 2 strips for each of 3 planes. The StripOffsets LONG array holds 6 offsets. A count of 9 adds
        // the next 3 values of the file to the end of the list.
        byte[] original = TestFile.Create(PlanarRgb16MultipleStrips).Bytes;
        byte[] data = [.. original];
        Span<byte> entry = GetDirectoryEntry(data, 0, TiffStripOffsetsTag);
        Assert.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]));
        BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], 9);

        using Image<Rgb48> expected = Image.Load<Rgb48>(original);
        using Image<Rgb48> actual = Image.Load<Rgb48>(data);
        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    /// <summary>
    /// The default YCbCrSubSampling value is 2, 2. See TIFF 6.0 specification, section 21, YCbCrSubSampling, page 92. An IFD without the tag uses the
    /// default value, not the value of the IFD before it.
    /// </summary>
    [Fact]
    public void Decode_LaterDirectoryWithoutYCbCrSubSampling_UsesDefault()
    {
        // The first IFD uses 4, 4. The second IFD stores 2, 2 data. Tag 65000 is in the private range, and the decoder does not use it.
        byte[] second = TestFile.Create(FlowerYCbCr888Contiguoush2v2).Bytes;
        byte[] data = AppendDirectory(TestFile.Create(FlowerYCbCr888Contiguoush4v4).Bytes, second);
        SetDirectoryTag(data, 1, TiffYCbCrSubSamplingTag, 65000);

        using Image<Rgba32> expected = Image.Load<Rgba32>(second);
        using Image<Rgba32> image = Image.Load<Rgba32>(data);
        Assert.Equal(2, image.Frames.Count);

        using Image<Rgba32> actual = image.Frames.CloneFrame(1);
        ImageComparer.Exact.VerifySimilarity(expected, actual);
    }

    /// <summary>
    /// The nested JPEG decoder handles the subsampling of JPEG data. The frame metadata keeps the YCbCrSubSampling value of the file.
    /// </summary>
    [Fact]
    public void Decode_JpegYCbCrSubSampling_KeepsTagValue()
    {
        byte[] data = TestFile.Create(Issues2679).Bytes;

        // The file stores the two SHORT factors 2, 2 in the 4-byte value field of the entry.
        Span<byte> value = GetDirectoryEntry([.. data], 0, TiffYCbCrSubSamplingTag)[8..];
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(value));
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(value[2..]));

        using Image<Rgba32> image = Image.Load<Rgba32>(data);
        Assert.True(image.Frames.RootFrame.Metadata.ExifProfile.TryGetValue(ExifTag.YCbCrSubsampling, out IExifValue<ushort[]> subsampling));
        Assert.Equal(new ushort[] { 2, 2 }, subsampling.Value);
    }

    /// <summary>
    /// Creates an image of fixed pseudo-random noise.
    /// </summary>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="seed">The seed of the noise.</param>
    /// <returns>The image.</returns>
    private static Image<Rgb24> CreateNoiseImage(int width, int height, int seed)
    {
        Random random = new(seed);
        Image<Rgb24> image = new(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                image[x, y] = new Rgb24((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
            }
        }

        return image;
    }

    /// <summary>
    /// Sets the value of a SHORT or LONG tag in an IFD of a little-endian TIFF file.
    /// </summary>
    /// <remarks>
    /// The 8-byte header holds the offset of the first IFD at byte 4. An IFD holds a 2-byte entry count, the 12-byte entries, and the 4-byte offset of the next
    /// IFD. An entry holds the tag, the type, the count, and a value that fits in 4 bytes. See the TIFF 6.0 specification, section 2, "Image File Directory",
    /// pages 13-16 (https://www.itu.int/itudoc/itu-t/com16/tiff-fx/docs/tiff6.pdf).
    /// </remarks>
    /// <param name="data">The TIFF file.</param>
    /// <param name="directory">The index of the IFD in the directory chain.</param>
    /// <param name="tag">The tag to change.</param>
    /// <param name="value">The new value.</param>
    private static void SetDirectoryTagValue(byte[] data, int directory, ushort tag, uint value)
    {
        Span<byte> entry = GetDirectoryEntry(data, directory, tag);

        // Type 3 is SHORT and type 4 is LONG.
        ushort type = BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]);
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]));
        if (type == 3)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(entry[8..], (ushort)value);
        }
        else
        {
            Assert.Equal(4, type);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], value);
        }
    }

    /// <summary>
    /// Appends the first IFD of a little-endian TIFF file to the IFD chain of another little-endian TIFF file.
    /// </summary>
    /// <remarks>
    /// The method copies the second file after the first file. Then it adds the length of the first file to each offset in the copied IFD: the value
    /// offsets of entries with more than 4 value bytes, and the StripOffsets values. See <see cref="SetDirectoryTagValue"/> for the IFD layout.
    /// </remarks>
    /// <param name="first">The file with the first IFD. It has one IFD.</param>
    /// <param name="second">The file with the IFD to append. It has one IFD.</param>
    /// <returns>The file with two IFDs.</returns>
    private static byte[] AppendDirectory(byte[] first, byte[] second)
    {
        // The byte sizes of the TIFF field types 1 to 12. See TIFF 6.0 specification, section 2, page 15.
        ReadOnlySpan<int> typeSizes = [0, 1, 1, 2, 4, 8, 1, 1, 2, 4, 8, 4, 8];
        uint delta = (uint)first.Length;
        byte[] data = [.. first, .. second];

        int firstDirectory = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        int firstCount = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(firstDirectory));
        int secondDirectory = (int)(BinaryPrimitives.ReadUInt32LittleEndian(second.AsSpan(4)) + delta);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(firstDirectory + 2 + (firstCount * 12)), (uint)secondDirectory);

        int count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(secondDirectory));
        for (int i = 0; i < count; i++)
        {
            Span<byte> entry = data.AsSpan(secondDirectory + 2 + (i * 12), 12);
            ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(entry);
            int type = BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]);
            uint valueCount = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
            Span<byte> values = entry[8..];
            if (valueCount * typeSizes[type] > 4)
            {
                uint valueOffset = BinaryPrimitives.ReadUInt32LittleEndian(values) + delta;
                BinaryPrimitives.WriteUInt32LittleEndian(values, valueOffset);
                values = data.AsSpan((int)valueOffset, (int)(valueCount * typeSizes[type]));
            }

            if (tag == TiffStripOffsetsTag)
            {
                Assert.Equal(4, type);
                for (int j = 0; j < valueCount; j++)
                {
                    Span<byte> offset = values.Slice(j * 4, 4);
                    BinaryPrimitives.WriteUInt32LittleEndian(offset, BinaryPrimitives.ReadUInt32LittleEndian(offset) + delta);
                }
            }
        }

        return data;
    }

    /// <summary>
    /// Changes the tag of an entry in an IFD of a little-endian TIFF file. The entry keeps its type, count and value.
    /// </summary>
    /// <remarks>See <see cref="SetDirectoryTagValue"/> for the IFD layout.</remarks>
    /// <param name="data">The TIFF file.</param>
    /// <param name="directory">The index of the IFD in the directory chain.</param>
    /// <param name="tag">The tag to change.</param>
    /// <param name="newTag">The new tag.</param>
    private static void SetDirectoryTag(byte[] data, int directory, ushort tag, ushort newTag)
        => BinaryPrimitives.WriteUInt16LittleEndian(GetDirectoryEntry(data, directory, tag), newTag);

    /// <summary>
    /// Gets the 12-byte entry of a tag in an IFD of a little-endian TIFF file.
    /// </summary>
    /// <remarks>See <see cref="SetDirectoryTagValue"/> for the IFD layout.</remarks>
    /// <param name="data">The TIFF file.</param>
    /// <param name="directory">The index of the IFD in the directory chain.</param>
    /// <param name="tag">The tag of the entry.</param>
    /// <returns>The entry.</returns>
    private static Span<byte> GetDirectoryEntry(byte[] data, int directory, ushort tag)
    {
        Assert.Equal((byte)'I', data[0]);
        int offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        for (int i = 0; i < directory; i++)
        {
            int count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));
            offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 2 + (count * 12)));
        }

        int entryCount = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));
        for (int i = 0; i < entryCount; i++)
        {
            Span<byte> entry = data.AsSpan(offset + 2 + (i * 12), 12);
            if (BinaryPrimitives.ReadUInt16LittleEndian(entry) == tag)
            {
                return entry;
            }
        }

        Assert.Fail($"The IFD does not have the tag {tag}.");
        return default;
    }
}
