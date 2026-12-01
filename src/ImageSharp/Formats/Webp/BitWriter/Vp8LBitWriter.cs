// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers.Binary;
using SixLabors.ImageSharp.Formats.Webp.Lossless;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Webp.BitWriter;

/// <summary>
/// A bit writer for writing lossless webp streams.
/// </summary>
internal class Vp8LBitWriter : BitWriterBase
{
    /// <summary>
    /// This is the minimum amount of size the memory buffer is guaranteed to grow when extra space is needed.
    /// </summary>
    private const int MinExtraSize = 32768;

    /// <summary>
    /// The number of bytes that one flush moves from the bit accumulator to the buffer.
    /// </summary>
    private const int WriterBytes = 4;

    /// <summary>
    /// The number of bits that one flush moves from the bit accumulator to the buffer.
    /// </summary>
    private const int WriterBits = 32;

    /// <summary>
    /// Bit accumulator.
    /// </summary>
    private ulong bits;

    /// <summary>
    /// Number of bits used in accumulator.
    /// </summary>
    private int used;

    /// <summary>
    /// Current write position.
    /// </summary>
    private int cur;

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8LBitWriter"/> class.
    /// </summary>
    /// <param name="memoryAllocator">The memory allocator for the buffer.</param>
    /// <param name="expectedSize">The expected size in bytes.</param>
    public Vp8LBitWriter(MemoryAllocator memoryAllocator, int expectedSize)
        : base(memoryAllocator, expectedSize)
    {
    }

    /// <inheritdoc/>
    public override int NumBytes => this.cur + ((this.used + 7) >> 3);

    /// <summary>
    /// Gets the current write position: the pending bits, the number of pending bits, and the byte position.
    /// </summary>
    public (ulong Bits, int Used, int Cur) Position => (this.bits, this.used, this.cur);

    /// <summary>
    /// This function writes bits into bytes in increasing addresses (little endian),
    /// and within a byte least-significant-bit first. This function can write up to 32 bits in one go.
    /// </summary>
    /// <param name="bits">The bits to write. Only the low <paramref name="nBits"/> bits can be set.</param>
    /// <param name="nBits">The number of bits to write, in the range 0 to 32. A value of 0 writes nothing.</param>
    public void PutBits(uint bits, int nBits)
    {
        if (nBits > 0)
        {
            if (this.used >= 32)
            {
                this.PutBitsFlushBits();
            }

            this.bits |= (ulong)bits << this.used;
            this.used += nBits;
        }
    }

    /// <summary>
    /// Moves the writer back to a position that <see cref="Position"/> returned earlier. The bytes before that position stay unchanged.
    /// </summary>
    /// <param name="position">The saved write position.</param>
    public void Reset((ulong Bits, int Used, int Cur) position)
    {
        this.bits = position.Bits;
        this.used = position.Used;
        this.cur = position.Cur;
    }

    /// <summary>
    /// Writes the Huffman code of one symbol.
    /// </summary>
    /// <param name="codeLengths">The code lengths of the Huffman code.</param>
    /// <param name="codes">The bit-reversed codes of the Huffman code.</param>
    /// <param name="codeIndex">The index of the symbol in <paramref name="codeLengths"/> and <paramref name="codes"/>.</param>
    public void WriteHuffmanCode(ReadOnlySpan<byte> codeLengths, ReadOnlySpan<short> codes, int codeIndex)
    {
        int depth = codeLengths[codeIndex];
        int symbol = codes[codeIndex];
        this.PutBits((uint)symbol, depth);
    }

    /// <summary>
    /// Writes the Huffman code of one symbol and then its extra bits, in one write.
    /// </summary>
    /// <param name="codeLengths">The code lengths of the Huffman code.</param>
    /// <param name="codes">The bit-reversed codes of the Huffman code.</param>
    /// <param name="codeIndex">The index of the symbol in <paramref name="codeLengths"/> and <paramref name="codes"/>.</param>
    /// <param name="bits">The extra bits.</param>
    /// <param name="nBits">The number of extra bits. The code length plus this number must be 32 or less.</param>
    public void WriteHuffmanCodeWithExtraBits(ReadOnlySpan<byte> codeLengths, ReadOnlySpan<short> codes, int codeIndex, int bits, int nBits)
    {
        int depth = codeLengths[codeIndex];
        int symbol = codes[codeIndex];
        this.PutBits((uint)((bits << depth) | symbol), depth + nBits);
    }

    /// <summary>
    /// Creates a writer with the same written bytes and bit state.
    /// </summary>
    /// <remarks>
    /// The clone has the same capacity, so it can write another encoding of the same image without growth.
    /// Only the written bytes are copied. The caller disposes the clone.
    /// </remarks>
    /// <returns>The new writer.</returns>
    public Vp8LBitWriter Clone()
    {
        Vp8LBitWriter clone = new(this.MemoryAllocator, this.Buffer.Length)
        {
            bits = this.bits,
            used = this.used,
            cur = this.cur
        };

        this.Buffer[..this.cur].CopyTo(clone.Buffer);
        return clone;
    }

    /// <inheritdoc/>
    public override void Finish()
    {
        this.BitWriterResize((this.used + 7) >> 3);
        while (this.used > 0)
        {
            this.Buffer[this.cur++] = (byte)this.bits;
            this.bits >>= 8;
            this.used -= 8;
        }

        this.used = 0;
    }

    /// <inheritdoc />
    public override void WriteEncodedImageToStream(Stream stream)
    {
        uint size = (uint)this.NumBytes + 1; // One byte extra for the VP8L signature
        uint pad = size & 1;

        // Write magic bytes indicating its a lossless webp.
        // TagSize is 4, so the 4 byte inline array holds one tag or one size.
        InlineArray4<byte> scratchStorage = default;
        Span<byte> scratchBuffer = scratchStorage;
        BinaryPrimitives.WriteUInt32BigEndian(scratchBuffer, (uint)WebpChunkType.Vp8L);
        stream.Write(scratchBuffer);

        // Write Vp8 Header.
        BinaryPrimitives.WriteUInt32LittleEndian(scratchBuffer, size);
        stream.Write(scratchBuffer);
        stream.WriteByte(WebpConstants.Vp8LHeaderMagicByte);

        // Write the encoded bytes of the image to the stream.
        this.WriteToStream(stream);
        if (pad == 1)
        {
            stream.WriteByte(0);
        }
    }

    /// <summary>
    /// Internal function for PutBits flushing 32 bits from the written state.
    /// </summary>
    private void PutBitsFlushBits()
    {
        // The buffer span is read once. Only a resize replaces the buffer, so the span is read again only after a resize.
        Span<byte> buffer = this.Buffer;
        if (this.cur + WriterBytes > buffer.Length)
        {
            // Ask for the current capacity plus MinExtraSize after the write position. The new capacity is then
            // at least the write position plus MinExtraSize, so the next 4 bytes always fit, and a small buffer grows fast.
            this.BitWriterResize(buffer.Length + MinExtraSize);
            buffer = this.Buffer;
        }

        // The low 32 bits of the accumulator are the next 4 bytes of the stream, in little-endian order.
        BinaryPrimitives.WriteUInt32LittleEndian(buffer[this.cur..], (uint)this.bits);

        this.cur += WriterBytes;
        this.bits >>= WriterBits;
        this.used -= WriterBits;
    }

    /// <summary>
    /// Resizes the buffer to write to.
    /// </summary>
    /// <param name="extraSize">The extra size in bytes needed.</param>
    public override void BitWriterResize(int extraSize)
    {
        int sizeRequired = this.cur + extraSize;

        // Grow only when the buffer is full. Finish calls this method for each image, and usually the bytes fit.
        if (sizeRequired <= this.Buffer.Length)
        {
            return;
        }

        this.ResizeBuffer(this.Buffer.Length, sizeRequired);
    }
}
