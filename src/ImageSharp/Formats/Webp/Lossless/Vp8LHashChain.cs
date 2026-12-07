// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Compression;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// Holds the best backward match at each pixel of an image. Each entry stores the offset and the length of the match.
/// </summary>
internal sealed class Vp8LHashChain : IDisposable
{
    /// <summary>
    /// The number of bits for the window size.
    /// </summary>
    private const int WindowSizeBits = 20;

    /// <summary>
    /// 1M window (4M bytes) minus 120 special codes for short distances.
    /// </summary>
    private const int WindowSize = (1 << WindowSizeBits) - 120;

    /// <summary>
    /// The memory allocator for the temporary hash table.
    /// </summary>
    private readonly MemoryAllocator memoryAllocator;

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8LHashChain"/> class.
    /// </summary>
    /// <param name="memoryAllocator">The memory allocator.</param>
    /// <param name="width">The width of the largest image of the chain.</param>
    /// <param name="height">The height of the largest image of the chain.</param>
    public Vp8LHashChain(MemoryAllocator memoryAllocator, int width, int height)
    {
        this.memoryAllocator = memoryAllocator;

        // No clear: Fill and the box LZ77 search write each entry they use before it is read. The plane comes from the pool in buffers
        // of whole rows, so a large image causes no unpooled memory. An image of the chain can be smaller than the plane. It uses the
        // flat positions from 0.
        this.OffsetLength = this.memoryAllocator.Allocate2D<uint>(width, height);
        this.Size = width * height;
    }

    /// <summary>
    /// Gets the offset length of each pixel, at the flat position of the pixel.
    /// The 20 most significant bits contain the offset at which the best match is found.
    /// These 20 bits are the limit defined by GetWindowSizeForHashChain (through WindowSize = 1 &lt;&lt; 20).
    /// The lower 12 bits contain the length of the match. <see cref="Lz77HashChain.FindOffset"/> and
    /// <see cref="Lz77HashChain.FindLength"/> read an entry.
    /// </summary>
    public Buffer2D<uint> OffsetLength { get; }

    /// <summary>
    /// Gets the size of the hash chain.
    /// This is the maximum size of the hashchain that can be constructed.
    /// Typically this is the pixel count (width x height) for a given image.
    /// </summary>
    public int Size { get; }

    /// <summary>
    /// Finds the best backward match at each pixel and stores it in <see cref="OffsetLength"/>. The first and the last pixel get no match.
    /// A higher quality searches more candidates in a larger window.
    /// </summary>
    /// <param name="bgra">The BGRA pixels, at their flat positions.</param>
    /// <param name="quality">The encoding quality, from 0 to 100.</param>
    /// <param name="xSize">The image width.</param>
    /// <param name="ySize">The image height.</param>
    /// <param name="lowEffort">Whether to skip the first checks of the pixel above and the previous pixel.</param>
    public void Fill(Buffer2D<uint> bgra, uint quality, int xSize, int ySize, bool lowEffort)
        => Lz77HashChain.Fill(
            this.memoryAllocator,
            bgra,
            xSize * ySize,
            xSize,
            GetMaxItersForQuality(quality),
            GetWindowSizeForHashChain(quality, xSize),
            lowEffort,
            this.OffsetLength);

    /// <summary>
    /// Returns the maximum number of hash chain lookups to do for a
    /// given compression quality. Return value in range [8, 86].
    /// </summary>
    /// <param name="quality">The quality.</param>
    /// <returns>Number of hash chain lookups.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int GetMaxItersForQuality(uint quality) => (int)(8 + (quality * quality / 128));

    /// <summary>
    /// Gets the maximum match distance for a quality. Above quality 75, it is <see cref="WindowSize"/>.
    /// Lower qualities use 256, 64 or 16 rows, but never more than <see cref="WindowSize"/>.
    /// </summary>
    /// <param name="quality">The encoding quality, from 0 to 100.</param>
    /// <param name="xSize">The image width.</param>
    /// <returns>The maximum match distance in pixels.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int GetWindowSizeForHashChain(uint quality, int xSize)
    {
        int maxWindowSize = quality > 75u ? WindowSize
            : quality > 50u ? xSize << 8
            : quality > 25u ? xSize << 6
            : xSize << 4;

        return maxWindowSize > WindowSize ? WindowSize : maxWindowSize;
    }

    /// <inheritdoc />
    public void Dispose() => this.OffsetLength.Dispose();
}
