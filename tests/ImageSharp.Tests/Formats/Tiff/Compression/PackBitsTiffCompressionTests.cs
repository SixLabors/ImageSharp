// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Formats.Tiff.Compression.Compressors;
using SixLabors.ImageSharp.Formats.Tiff.Compression.Decompressors;
using SixLabors.ImageSharp.IO;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Tests.Memory;

namespace SixLabors.ImageSharp.Tests.Formats.Tiff.Compression;

[Trait("Format", "Tiff")]
public class PackBitsTiffCompressionTests
{
    [Theory]
    [InlineData(new byte[] { }, new byte[] { })]
    [InlineData(new byte[] { 0x00, 0x2A }, new byte[] { 0x2A })] // Read one byte
    [InlineData(new byte[] { 0x01, 0x15, 0x32 }, new byte[] { 0x15, 0x32 })] // Read two bytes
    [InlineData(new byte[] { 0xFF, 0x2A }, new byte[] { 0x2A, 0x2A })] // Repeat two bytes
    [InlineData(new byte[] { 0xFE, 0x2A }, new byte[] { 0x2A, 0x2A, 0x2A })] // Repeat three bytes
    [InlineData(new byte[] { 0x80 }, new byte[] { })] // Read a 'No operation' byte
    [InlineData(new byte[] { 0x01, 0x15, 0x32, 0x80, 0xFF, 0xA2 }, new byte[] { 0x15, 0x32, 0xA2, 0xA2 })] // Read two bytes, nop, repeat two bytes
    [InlineData(new byte[] { 0xFE, 0xAA, 0x02, 0x80, 0x00, 0x2A, 0xFD, 0xAA, 0x03, 0x80, 0x00, 0x2A, 0x22, 0xF7, 0xAA }, new byte[] { 0xAA, 0xAA, 0xAA, 0x80, 0x00, 0x2A, 0xAA, 0xAA, 0xAA, 0xAA, 0x80, 0x00, 0x2A, 0x22, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA })] // Apple PackBits sample
    public void Decompress_ReadsData(byte[] inputData, byte[] expectedResult)
    {
        using MemoryStream memoryStream = new(inputData);
        using BufferedReadStream stream = new(Configuration.Default, memoryStream);
        byte[] buffer = new byte[expectedResult.Length];

        using PackBitsTiffCompression decompressor = new(MemoryAllocator.Create(), default, default);
        decompressor.Decompress(stream, 0, (uint)inputData.Length, 1, buffer, default);

        Assert.Equal(expectedResult, buffer);
    }

    /// <summary>
    /// A run that is longer than the rest of the strip writes the part that fits, as libtiff does.
    /// </summary>
    /// <param name="inputData">The compressed data.</param>
    /// <param name="expectedResult">The expected strip.</param>
    [Theory]
    [InlineData(new byte[] { 0xFE, 0x2A }, new byte[] { 0x2A, 0x2A })] // A repeat run of three bytes. The strip has space for two bytes.
    [InlineData(new byte[] { 0x02, 0x15, 0x32, 0x40 }, new byte[] { 0x15, 0x32 })] // A literal run of three bytes. The strip has space for two bytes.
    public void Decompress_RunLongerThanStrip_WritesPartThatFits(byte[] inputData, byte[] expectedResult)
    {
        using MemoryStream memoryStream = new(inputData);
        using BufferedReadStream stream = new(Configuration.Default, memoryStream);
        byte[] buffer = new byte[expectedResult.Length];

        using PackBitsTiffCompression decompressor = new(MemoryAllocator.Create(), default, default);
        decompressor.Decompress(stream, 0, (uint)inputData.Length, 1, buffer, default);

        Assert.Equal(expectedResult, buffer);
    }

    /// <summary>
    /// The decompressor reuses its memory for each strip. Only the bytes of the byte count are data. If a run needs more bytes, the decode stops there. The
    /// missing samples are zero, not the data of the first strip.
    /// </summary>
    /// <param name="inputData">The compressed data of the second strip.</param>
    [Theory]
    [InlineData(new byte[] { 0x02, 0x15 })] // A literal run of three bytes with one byte of data.
    [InlineData(new byte[] { 0xFE })] // A repeat run without its data byte.
    public void Decompress_RunEndsAfterByteCount_StopsAndClearsMissingSamples(byte[] inputData)
    {
        using PackBitsTiffCompression decompressor = new(MemoryAllocator.Create(), default, default);

        // The first strip is a literal run of four bytes. Its data stays in the reused memory.
        byte[] firstData = [0x03, 0x01, 0x02, 0x03, 0x04];
        using MemoryStream firstMemoryStream = new(firstData);
        using BufferedReadStream firstStream = new(Configuration.Default, firstMemoryStream);
        decompressor.Decompress(firstStream, 0, (uint)firstData.Length, 1, new byte[4], default);

        using MemoryStream memoryStream = new(inputData);
        using BufferedReadStream stream = new(Configuration.Default, memoryStream);
        byte[] buffer = [0x3F, 0x3F, 0x3F];
        decompressor.Decompress(stream, 0, (uint)inputData.Length, 1, buffer, default);

        Assert.Equal(new byte[3], buffer);
    }

    /// <summary>
    /// The byte count of a strip can be more than the bytes that the stream has. Only the bytes that the stream gives are data. The decoder keeps the samples
    /// of that data. The other samples are zero, not the bytes of pooled memory.
    /// </summary>
    [Fact]
    public void Decompress_ByteCountAfterEndOfStream_DecodesDataAndClearsMissingSamples()
    {
        // A repeat run of 62 bytes, then the header of a literal run of 128 bytes. The stream ends after the header.
        byte[] inputData = [0xC3, 0x2A, 0x7F];
        using MemoryStream memoryStream = new(inputData);
        using BufferedReadStream stream = new(Configuration.Default, memoryStream);
        byte[] buffer = new byte[190];
        buffer.AsSpan().Fill(0x3F);

        // The allocator fills new memory with a value that is not zero, as pooled memory can be.
        using PackBitsTiffCompression decompressor = new(new TestMemoryAllocator(0x3F), default, default);
        decompressor.Decompress(stream, 0, 131, 1, buffer, default);

        byte[] expected = new byte[190];
        expected.AsSpan(0, 62).Fill(0x2A);
        Assert.Equal(expected, buffer);
    }

    /// <summary>
    /// The caller uses the buffer again for each strip. Samples that the data does not give are zero, not the bytes of an earlier strip.
    /// </summary>
    [Fact]
    public void Decompress_DataEndsBeforeBufferIsFull_ClearsMissingSamples()
    {
        // A literal run of one byte.
        byte[] inputData = [0x00, 0x2A];
        using MemoryStream memoryStream = new(inputData);
        using BufferedReadStream stream = new(Configuration.Default, memoryStream);
        byte[] buffer = [0x3F, 0x3F, 0x3F, 0x3F];

        using PackBitsTiffCompression decompressor = new(MemoryAllocator.Create(), default, default);
        decompressor.Decompress(stream, 0, (uint)inputData.Length, 1, buffer, default);

        Assert.Equal(new byte[] { 0x2A, 0x00, 0x00, 0x00 }, buffer);
    }

    [Theory]
    [InlineData(new byte[] { 0xAA, 0xAA, 0xAA, 0x80, 0x00, 0x2A, 0xAA, 0xAA, 0xAA, 0xAA, 0x80, 0x00, 0x2A, 0x22, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA }, new byte[] { 0xFE, 0xAA, 0x02, 0x80, 0x00, 0x2A, 0xFD, 0xAA, 0x03, 0x80, 0x00, 0x2A, 0x22, 0xF7, 0xAA })] // Apple PackBits sample
    public void Compress_Works(byte[] inputData, byte[] expectedResult)
    {
        // arrange
        Span<byte> input = inputData.AsSpan();
        byte[] compressed = new byte[expectedResult.Length];

        // act
        PackBitsWriter.PackBits(input, compressed);

        // assert
        Assert.Equal(expectedResult, compressed);
    }
}
