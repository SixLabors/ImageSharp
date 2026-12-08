// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Webp.BitReader;

/// <summary>
/// A bit reader for reading lossless webp streams.
/// </summary>
/// <remarks>
/// The reader keeps the bits that it did not read in the low end of a 64-bit value, in least-significant-bit-first order. A refill loads 8 bytes with one
/// read and keeps the whole bytes that fit, so each refill gives at least 56 bits. The decode loops copy the state to locals with
/// <see cref="LoadState"/>, use the static members, and copy it back with <see cref="StoreState"/>. Thus the JIT can keep the state in registers.
/// </remarks>
internal class Vp8LBitReader : BitReaderBase
{
    /// <summary>
    /// The number of bits that make sure that a refill is necessary. A Huffman symbol uses at most 15 bits and the extra bits of a length or a distance use at
    /// most 18 bits. Thus, after a refill, two reads can follow before the next refill.
    /// </summary>
    private const int RefillBits = 32;

    /// <summary>
    /// The length of the data, in bytes.
    /// </summary>
    private readonly int length;

    /// <summary>
    /// The bits that are not read. The low <see cref="bitCount"/> bits are valid.
    /// </summary>
    private ulong value;

    /// <summary>
    /// The number of valid bits in <see cref="value"/>.
    /// </summary>
    private int bitCount;

    /// <summary>
    /// The position of the next byte to load. After the end of the data, the position continues to count the zero bytes that the refills add.
    /// </summary>
    private int position;

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8LBitReader"/> class.
    /// </summary>
    /// <param name="data">Lossless compressed image data.</param>
    public Vp8LBitReader(IMemoryOwner<byte> data)
        : base(data)
        => this.length = data.Memory.Length;

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8LBitReader"/> class.
    /// </summary>
    /// <param name="inputStream">The input stream to read from.</param>
    /// <param name="imageDataSize">The raw image data size in bytes.</param>
    /// <param name="memoryAllocator">Used for allocating memory during reading data from the stream.</param>
    public Vp8LBitReader(Stream inputStream, uint imageDataSize, MemoryAllocator memoryAllocator)
        : this(ReadImageDataFromStream(inputStream, (int)imageDataSize, memoryAllocator))
    {
    }

    /// <summary>
    /// Gets the length of the data, in bytes.
    /// </summary>
    public int Length => this.length;

    /// <summary>
    /// Gets an upper bound of the number of bits that are not read: the bytes that are not loaded and the 64 bits of the window. libwebp uses the same bound
    /// to reject a stream that is too short for its Huffman groups.
    /// </summary>
    public ulong MaxBitsLeft => ((ulong)Math.Max(this.length - this.position, 0) * 8) + 64;

    /// <summary>
    /// Reads a value of up to 24 bits. The bits of each byte are read in least-significant-bit-first order. After the end of the data, the bits are 0.
    /// </summary>
    /// <param name="nBits">The number of bits to read, from 1 to 24.</param>
    /// <returns>The value.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public uint ReadValue(int nBits)
    {
        DebugGuard.MustBeBetweenOrEqualTo(nBits, 1, 24, nameof(nBits));

        ref byte data = ref MemoryMarshal.GetReference(this.Data.Memory.Span);
        Refill(ref data, this.length, ref this.value, ref this.bitCount, ref this.position);
        return ReadBits(nBits, ref this.value, ref this.bitCount);
    }

    /// <summary>
    /// Reads a single bit from the stream.
    /// </summary>
    /// <returns>True if the bit read was 1, false otherwise.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public bool ReadBit() => this.ReadValue(1) != 0;

    /// <summary>
    /// Returns a value that tells if a read used bits after the end of the data.
    /// </summary>
    /// <returns>True, if a read used bits after the end of the data.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public bool IsEndOfStream() => IsEndOfStream(this.length, this.bitCount, this.position);

    /// <summary>
    /// Copies the bit state to the locals of a decode loop.
    /// </summary>
    /// <param name="bits">The bits that are not read.</param>
    /// <param name="count">The number of valid bits.</param>
    /// <param name="next">The position of the next byte to load.</param>
    public void LoadState(out ulong bits, out int count, out int next)
    {
        bits = this.value;
        count = this.bitCount;
        next = this.position;
    }

    /// <summary>
    /// Copies the bit state from the locals of a decode loop.
    /// </summary>
    /// <param name="bits">The bits that are not read.</param>
    /// <param name="count">The number of valid bits.</param>
    /// <param name="next">The position of the next byte to load.</param>
    public void StoreState(ulong bits, int count, int next)
    {
        this.value = bits;
        this.bitCount = count;
        this.position = next;
    }

    /// <summary>
    /// Makes sure that at least 32 bits are valid. A refill gives at least 56 bits.
    /// </summary>
    /// <param name="data">The first byte of the data.</param>
    /// <param name="length">The length of the data, in bytes.</param>
    /// <param name="bits">The bits that are not read.</param>
    /// <param name="count">The number of valid bits.</param>
    /// <param name="next">The position of the next byte to load.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Refill(ref byte data, int length, ref ulong bits, ref int count, ref int next)
    {
        if (count >= RefillBits)
        {
            return;
        }

        // One 8-byte load puts byte k at bit count + 8k. The bytes that fit in the 64 bits are whole when count + 8k <= 56, so the refill keeps
        // (63 - count) / 8 bytes and the count becomes 56 + (count % 8), that is count | 56. The bits above the count hold the next bytes of the data. They
        // are the same bits that the next load puts there, so the OR of the next load keeps them correct.
        ulong loaded = next <= length - sizeof(ulong)
            ? BinaryPrimitives.ReadUInt64LittleEndian(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref data, (uint)next), sizeof(ulong)))
            : LoadTail(ref data, length, next);

        bits |= loaded << count;
        next += (63 - count) >> 3;
        count |= 56;
    }

    /// <summary>
    /// Reads a value of up to 24 bits. At least that many bits must be valid.
    /// </summary>
    /// <param name="nBits">The number of bits to read.</param>
    /// <param name="bits">The bits that are not read.</param>
    /// <param name="count">The number of valid bits.</param>
    /// <returns>The value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ReadBits(int nBits, ref ulong bits, ref int count)
    {
        uint result = (uint)bits & ((1u << nBits) - 1);
        Skip(nBits, ref bits, ref count);
        return result;
    }

    /// <summary>
    /// Skips bits that the caller looked up in the low bits of <paramref name="bits"/>. At least that many bits must be valid.
    /// </summary>
    /// <param name="nBits">The number of bits to skip, from 0 to 63.</param>
    /// <param name="bits">The bits that are not read.</param>
    /// <param name="count">The number of valid bits.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Skip(int nBits, ref ulong bits, ref int count)
    {
        bits >>= nBits;
        count -= nBits;
    }

    /// <summary>
    /// Returns a value that tells if a read used bits after the end of the data. The bits that the reads used are the loaded bits minus the valid bits.
    /// </summary>
    /// <param name="length">The length of the data, in bytes.</param>
    /// <param name="count">The number of valid bits.</param>
    /// <param name="next">The position of the next byte to load.</param>
    /// <returns>True, if a read used bits after the end of the data.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsEndOfStream(int length, int count, int next) => ((long)next * 8) - count > (long)length * 8;

    /// <summary>
    /// Loads the bytes from <paramref name="next"/> to the end of the data. The bytes after the end are 0.
    /// </summary>
    /// <param name="data">The first byte of the data.</param>
    /// <param name="length">The length of the data, in bytes.</param>
    /// <param name="next">The position of the first byte to load.</param>
    /// <returns>The loaded bytes, in little-endian order.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ulong LoadTail(ref byte data, int length, int next)
    {
        ulong loaded = 0;
        for (int i = next; i < length; i++)
        {
            loaded |= (ulong)Unsafe.Add(ref data, (uint)i) << ((i - next) * 8);
        }

        return loaded;
    }
}
