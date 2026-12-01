// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Formats.Tiff.Compression.Compressors;
using SixLabors.ImageSharp.Formats.Tiff.Compression.Decompressors;
using SixLabors.ImageSharp.IO;
using SixLabors.ImageSharp.Memory;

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
    /// The decompressor reuses its memory for each strip. Only the bytes of the byte count are data. A run that needs more bytes is damaged, as in libtiff.
    /// </summary>
    /// <param name="inputData">The compressed data of the second strip.</param>
    [Theory]
    [InlineData(new byte[] { 0x02, 0x15 })] // A literal run of three bytes with one byte of data.
    [InlineData(new byte[] { 0xFE })] // A repeat run without its data byte.
    public void Decompress_RunEndsAfterByteCount_ThrowsImageFormatException(byte[] inputData)
    {
        using PackBitsTiffCompression decompressor = new(MemoryAllocator.Create(), default, default);

        // The first strip is a literal run of four bytes. Its data stays in the reused memory.
        byte[] firstData = [0x03, 0x01, 0x02, 0x03, 0x04];
        using MemoryStream firstMemoryStream = new(firstData);
        using BufferedReadStream firstStream = new(Configuration.Default, firstMemoryStream);
        decompressor.Decompress(firstStream, 0, (uint)firstData.Length, 1, new byte[4], default);

        using MemoryStream memoryStream = new(inputData);
        using BufferedReadStream stream = new(Configuration.Default, memoryStream);
        byte[] buffer = new byte[3];

        Assert.Throws<ImageFormatException>(() => decompressor.Decompress(stream, 0, (uint)inputData.Length, 1, buffer, default));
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
