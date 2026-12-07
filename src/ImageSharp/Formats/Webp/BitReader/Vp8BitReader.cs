// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Webp.BitReader;

/// <summary>
/// A bit reader for VP8 streams.
/// </summary>
internal class Vp8BitReader : BitReaderBase
{
    /// <summary>
    /// The number of bits that one refill loads. A refill reads 8 bytes and keeps 7 of them.
    /// </summary>
    private const int BitsCount = 56;

    /// <summary>
    /// Current value.
    /// </summary>
    private ulong value;

    /// <summary>
    /// Current range minus 1. In [127, 254] interval.
    /// </summary>
    private uint range;

    /// <summary>
    /// Number of valid bits left.
    /// </summary>
    private int bits;

    /// <summary>
    /// Max packed-read position of the buffer.
    /// </summary>
    private uint bufferMax;

    /// <summary>
    /// End position of the partition in the buffer. The reader does not read at or after this position.
    /// </summary>
    private uint bufferEnd;

    /// <summary>
    /// True if input is exhausted.
    /// </summary>
    private bool eof;

    /// <summary>
    /// Byte position in buffer.
    /// </summary>
    private long pos;

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8BitReader"/> class.
    /// </summary>
    /// <param name="inputStream">The input stream to read from.</param>
    /// <param name="imageDataSize">The raw image data size in bytes.</param>
    /// <param name="memoryAllocator">Used for allocating memory during reading data from the stream.</param>
    /// <param name="partitionLength">The partition length.</param>
    /// <param name="startPos">Start index in the data array. Defaults to 0.</param>
    public Vp8BitReader(Stream inputStream, uint imageDataSize, MemoryAllocator memoryAllocator, uint partitionLength, int startPos = 0)
        : base(inputStream, (int)imageDataSize, memoryAllocator)
    {
        Guard.MustBeLessThan(imageDataSize, int.MaxValue, nameof(imageDataSize));

        this.ImageDataSize = imageDataSize;
        this.PartitionLength = partitionLength;
        this.IsStartValid = this.InitBitreader(partitionLength, startPos);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8BitReader"/> class.
    /// </summary>
    /// <param name="imageData">The raw encoded image data.</param>
    /// <param name="partitionLength">The partition length.</param>
    /// <param name="startPos">Start index in the data array. Defaults to 0.</param>
    public Vp8BitReader(IMemoryOwner<byte> imageData, uint partitionLength, int startPos = 0)
        : base(imageData)
    {
        this.ImageDataSize = (uint)imageData.Memory.Length;
        this.PartitionLength = partitionLength;
        this.IsStartValid = this.InitBitreader(partitionLength, startPos);
    }

    /// <summary>
    /// Gets a value indicating whether a read went past the end of the data.
    /// The reader then returns zero bits. libwebp treats this as the end of the data.
    /// </summary>
    public bool Eof => this.eof;

    /// <summary>
    /// Gets the size of the raw encoded image data in bytes.
    /// </summary>
    public uint ImageDataSize { get; }

    /// <summary>
    /// Gets the length in bytes of the partition that the reader started with.
    /// </summary>
    public uint PartitionLength { get; }

    /// <summary>
    /// Gets a value indicating whether the first byte of the partition is less than the start range of 255. RFC 6386, section 7.2, keeps the value
    /// less than the range at all times. Thus, a partition that starts with 0xFF is not valid.
    /// </summary>
    public bool IsStartValid { get; }

    /// <summary>
    /// Reads one bit with the probability <paramref name="prob"/> that the bit is 0, in units of 1/256.
    /// </summary>
    /// <param name="prob">The probability.</param>
    /// <returns>The bit.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public int GetBit(int prob) => GetBit(this, ref this.value, ref this.bits, ref this.range, prob);

    /// <summary>
    /// Copies the arithmetic state to the locals of a decode loop. The reader keeps only the input position.
    /// </summary>
    /// <param name="value">The value window.</param>
    /// <param name="bits">The number of valid bits below the 8-bit comparison window.</param>
    /// <param name="range">The range minus 1.</param>
    public void LoadState(out ulong value, out int bits, out uint range)
    {
        value = this.value;
        bits = this.bits;
        range = this.range;
    }

    /// <summary>
    /// Copies the arithmetic state from the locals of a decode loop.
    /// </summary>
    /// <param name="value">The value window.</param>
    /// <param name="bits">The number of valid bits below the 8-bit comparison window.</param>
    /// <param name="range">The range minus 1.</param>
    public void StoreState(ulong value, int bits, uint range)
    {
        this.value = value;
        this.bits = bits;
        this.range = range;
    }

    /// <summary>
    /// Reads one bit with the probability <paramref name="prob"/> that the bit is 0, in units of 1/256. See RFC 6386, section 7.3.
    /// </summary>
    /// <remarks>
    /// The arithmetic state is in the caller's locals, so the JIT can keep it in registers. A field of a class stays in memory, and each bit then waits
    /// for a store and a load. Only the input position is in <paramref name="reader"/>. A refill uses it once for each 56 bits.
    /// </remarks>
    /// <param name="reader">The reader that holds the input position.</param>
    /// <param name="value">The value window.</param>
    /// <param name="bits">The number of valid bits below the 8-bit comparison window.</param>
    /// <param name="range">The range minus 1, from 127 to 254.</param>
    /// <param name="prob">The probability.</param>
    /// <returns>The bit.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetBit(Vp8BitReader reader, ref ulong value, ref int bits, ref uint range, int prob)
    {
        if (bits < 0)
        {
            Refill(reader, ref value, ref bits);
        }

        // The range is range - 1, so the split is split - 1 too. The bit is 1 when the window is more than split - 1.
        uint split = (range * (uint)prob) >> 8;
        uint newRange;
        int bit;
        if ((value >> bits) > split)
        {
            value -= (ulong)(split + 1) << bits;
            newRange = range - split;
            bit = 1;
        }
        else
        {
            newRange = split + 1;
            bit = 0;
        }

        // The new range is from 1 to 255. The shift moves it back to 128 to 255.
        int shift = 7 ^ BitOperations.Log2(newRange);
        range = (newRange << shift) - 1;
        bits -= shift;
        return bit;
    }

    /// <summary>
    /// Reads one sign bit with the probability 1/2, and applies it to <paramref name="v"/>.
    /// </summary>
    /// <remarks>
    /// A sign is a coin flip, so a branch would mispredict about half of the time. The mask is -1 when the bit is 1 and 0 when it is 0. With the
    /// probability 1/2 the new range is at least 128, so the shift is always 1.
    /// </remarks>
    /// <param name="reader">The reader that holds the input position.</param>
    /// <param name="value">The value window.</param>
    /// <param name="bits">The number of valid bits below the 8-bit comparison window.</param>
    /// <param name="range">The range minus 1, from 127 to 254.</param>
    /// <param name="v">The magnitude.</param>
    /// <returns>The magnitude, negated when the bit is 1.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetSigned(Vp8BitReader reader, ref ulong value, ref int bits, ref uint range, int v)
    {
        if (bits < 0)
        {
            Refill(reader, ref value, ref bits);
        }

        uint split = range >> 1;
        ulong mask = (split - (value >> bits)) >> 31;
        bits--;
        range = (range + (uint)mask) | 1;
        value -= ((split + 1) & mask) << (bits + 1);
        return (v ^ (int)mask) - (int)mask;
    }

    /// <summary>
    /// Reads one flag bit with the probability 1/2.
    /// </summary>
    /// <returns><see langword="true"/> if the bit is 1; otherwise <see langword="false"/>.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public bool ReadBool() => this.ReadValue(1) is 1;

    /// <summary>
    /// Reads an unsigned value of <paramref name="nBits"/> bits, most significant bit first. Each bit has the probability 1/2.
    /// </summary>
    /// <param name="nBits">The number of bits to read, from 1 to 32.</param>
    /// <returns>The value.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public uint ReadValue(int nBits)
    {
        DebugGuard.MustBeGreaterThan(nBits, 0, nameof(nBits));
        DebugGuard.MustBeLessThanOrEqualTo(nBits, 32, nameof(nBits));

        uint v = 0;
        while (nBits-- > 0)
        {
            v |= (uint)this.GetBit(0x80) << nBits;
        }

        return v;
    }

    /// <summary>
    /// Reads a magnitude of <paramref name="nBits"/> bits and then one sign bit. Each bit has the probability 1/2.
    /// </summary>
    /// <param name="nBits">The number of magnitude bits to read, from 1 to 32.</param>
    /// <returns>The magnitude, negated when the sign bit is 1.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public int ReadSignedValue(int nBits)
    {
        DebugGuard.MustBeGreaterThan(nBits, 0, nameof(nBits));
        DebugGuard.MustBeLessThanOrEqualTo(nBits, 32, nameof(nBits));

        int value = (int)this.ReadValue(nBits);
        return this.ReadValue(1) != 0 ? -value : value;
    }

    /// <summary>
    /// Sets the reader to the start of a partition and loads the first bytes.
    /// </summary>
    /// <param name="size">The partition size.</param>
    /// <param name="pos">The start of the partition in the data.</param>
    /// <returns>
    /// <see langword="true"/> if the first value is not larger than the range. Otherwise <see langword="false"/>.
    /// </returns>
    private bool InitBitreader(uint size, int pos = 0)
    {
        long posPlusSize = pos + size;
        this.range = 255 - 1;
        this.value = 0;
        this.bits = -8; // to load the very first 8 bits.
        this.eof = false;
        this.pos = pos;
        this.bufferEnd = (uint)posPlusSize;
        this.bufferMax = (uint)(size > 8 ? posPlusSize - 8 + 1 : pos);

        Refill(this, ref this.value, ref this.bits);

        // The range field holds Range - 1. Thus, the first 8 bits of the value must be 254 or less.
        return (this.value >> this.bits) <= this.range;
    }

    /// <summary>
    /// Loads the next bytes below the value window. The window holds fewer than 8 valid bits, so 7 more bytes fit.
    /// </summary>
    /// <param name="reader">The reader that holds the input position.</param>
    /// <param name="value">The value window.</param>
    /// <param name="bits">The number of valid bits below the 8-bit comparison window. It is negative.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Refill(Vp8BitReader reader, ref ulong value, ref int bits)
    {
        if (reader.pos < reader.bufferMax)
        {
            // The position is at least 8 bytes before the end of the partition. The load reads 8 bytes in big-endian order and keeps 7 of them.
            ulong inBits = reader.LoadNextBytes();
            value = (inBits >> (64 - BitsCount)) | (value << BitsCount);
            bits += BitsCount;
        }
        else
        {
            // The rare path near the end of the partition works on the fields, so the locals of the caller do not need an address.
            reader.value = value;
            reader.bits = bits;
            reader.LoadFinalBytes();
            value = reader.value;
            bits = reader.bits;
        }
    }

    /// <summary>
    /// Reads the next 8 bytes in big-endian order and moves the position by the 7 bytes that a refill keeps.
    /// </summary>
    /// <remarks>
    /// The JIT inlines <see cref="GetBit(Vp8BitReader, ref ulong, ref int, ref uint, int)"/> at many places in each decode loop, and each place has a refill.
    /// The input comes through <see cref="IMemoryOwner{T}.Memory"/>, and each inlined read of it adds a <see cref="Memory{T}"/> temporary to the stack
    /// frame of the loop. The JIT clears these temporaries at each call of the loop method. In the coefficient parse, that was a 648-byte clear for each
    /// 4x4 block. A refill happens once for each 56 bits, so a call here costs much less than that clear.
    /// </remarks>
    /// <returns>The 8 bytes as a big-endian value.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private ulong LoadNextBytes()
    {
        ulong inBits = BinaryPrimitives.ReadUInt64BigEndian(this.Data.Memory.Span.Slice((int)this.pos, 8));
        this.pos += BitsCount >> 3;
        return inBits;
    }

    /// <summary>
    /// Loads one byte near the end of the partition. Past the end, the first call shifts in 8 zero bits and sets <see cref="Eof"/>.
    /// Later calls set the bit count to 0, so shifts stay defined and the reader returns zero bits.
    /// </summary>
    private void LoadFinalBytes()
    {
        // Only read 8bits at a time.
        if (this.pos < this.bufferEnd)
        {
            this.bits += 8;
            this.value = this.Data.Memory.Span[(int)this.pos++] | (this.value << 8);
        }
        else if (!this.eof)
        {
            this.value <<= 8;
            this.bits += 8;
            this.eof = true;
        }
        else
        {
            this.bits = 0;  // This is to avoid undefined behaviour with shifts.
        }
    }
}
