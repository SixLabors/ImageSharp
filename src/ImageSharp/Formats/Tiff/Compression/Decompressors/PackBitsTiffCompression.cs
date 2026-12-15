// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.
#nullable disable

using System.Buffers;
using SixLabors.ImageSharp.IO;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Tiff.Compression.Decompressors;

/// <summary>
/// Class to handle cases where TIFF image data is compressed using PackBits compression.
/// </summary>
internal sealed class PackBitsTiffCompression : TiffBaseDecompressor
{
    private IMemoryOwner<byte> compressedDataMemory;

    /// <summary>
    /// Initializes a new instance of the <see cref="PackBitsTiffCompression" /> class.
    /// </summary>
    /// <param name="memoryAllocator">The memoryAllocator to use for buffer allocations.</param>
    /// <param name="width">The width of the image.</param>
    /// <param name="bitsPerPixel">The number of bits per pixel.</param>
    public PackBitsTiffCompression(MemoryAllocator memoryAllocator, int width, int bitsPerPixel)
            : base(memoryAllocator, width, bitsPerPixel)
    {
    }

    /// <inheritdoc/>
    protected override void Decompress(BufferedReadStream stream, int byteCount, int stripHeight, Span<byte> buffer, CancellationToken cancellationToken)
    {
        if (this.compressedDataMemory == null)
        {
            this.compressedDataMemory = this.Allocator.Allocate<byte>(byteCount);
        }
        else if (this.compressedDataMemory.Length() < byteCount)
        {
            this.compressedDataMemory.Dispose();
            this.compressedDataMemory = this.Allocator.Allocate<byte>(byteCount);
        }

        Span<byte> compressedData = this.compressedDataMemory.GetSpan();

        // The byte count can be more than the bytes that remain in the stream. The memory comes from a pool and is not clear. Thus only the bytes that the
        // stream gives are data.
        byteCount = stream.Read(compressedData, 0, byteCount);
        int compressedOffset = 0;
        int decompressedOffset = 0;

        while (compressedOffset < byteCount)
        {
            byte headerByte = compressedData[compressedOffset];

            if (headerByte <= 127)
            {
                int literalOffset = compressedOffset + 1;
                int literalLength = compressedData[compressedOffset] + 1;

                // The memory can be longer than the data. If the data of a run ends before all its bytes, the decode stops there.
                if ((literalOffset + literalLength) > byteCount)
                {
                    break;
                }

                compressedData.Slice(literalOffset, literalLength).CopyTo(buffer[decompressedOffset..]);

                compressedOffset += literalLength + 1;
                decompressedOffset += literalLength;
            }
            else if (headerByte == 0x80)
            {
                compressedOffset += 1;
            }
            else
            {
                // The byte that the run repeats must be in the data.
                if (compressedOffset + 1 >= byteCount)
                {
                    break;
                }

                byte repeatData = compressedData[compressedOffset + 1];
                int repeatLength = 257 - headerByte;

                buffer.Slice(decompressedOffset, repeatLength).Fill(repeatData);

                compressedOffset += 2;
                decompressedOffset += repeatLength;
            }
        }

        // The decoder keeps the samples that the data gives. The caller uses the buffer again for each strip or tile. Samples that the data does not give
        // must not keep the bytes of an earlier strip or tile, so they are zero.
        buffer[decompressedOffset..].Clear();
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing) => this.compressedDataMemory?.Dispose();
}
