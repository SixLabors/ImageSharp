// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// Finds the best backward match at each pixel of an image. Each entry stores the offset and the length of the match.
/// </summary>
internal sealed class Vp8LHashChain : IDisposable
{
    /// <summary>
    /// The hash multiplier of the second pixel of a pixel pair.
    /// </summary>
    private const uint HashMultiplierHi = 0xc6a4a793u;

    /// <summary>
    /// The hash multiplier of the first pixel of a pixel pair.
    /// </summary>
    private const uint HashMultiplierLo = 0x5bd1e996u;

    /// <summary>
    /// The number of bits of a pixel pair hash.
    /// </summary>
    private const int HashBits = 18;

    /// <summary>
    /// The number of entries in the table from a hash to the last pixel with that hash.
    /// </summary>
    private const int HashSize = 1 << HashBits;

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
    /// The lower 12 bits contain the length of the match.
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
    {
        int size = xSize * ySize;
        int iterMax = GetMaxItersForQuality(quality);
        int windowSize = GetWindowSizeForHashChain(quality, xSize);
        int pos;
        Buffer2D<uint> offsetLength = this.OffsetLength;

        // Each plane read keeps the buffer of its last position, so it gets a new buffer only at a buffer end. The reads of the current
        // search pixel, of the match candidates, of the chain links and of the entries of the current search pixel go to different
        // places, so each has its own buffer.
        Span<uint> pixels = default;
        int pixelsStart = 0;
        Span<uint> candidates = default;
        int candidatesStart = 0;
        Span<uint> links = default;
        int linksStart = 0;
        Span<uint> entries = default;
        int entriesStart = 0;

        if (size <= 2)
        {
            LosslessUtils.GetPlaneValue(offsetLength, 0, ref entries, ref entriesStart) = 0;
            LosslessUtils.GetPlaneValue(offsetLength, size - 1, ref entries, ref entriesStart) = 0;
            return;
        }

        using IMemoryOwner<int> hashToFirstIndexBuffer = this.memoryAllocator.Allocate<int>(HashSize);
        Span<int> hashToFirstIndex = hashToFirstIndexBuffer.GetSpan();

        // The chain links each pixel to the previous pixel with the same hash. It uses the offset length memory, with each link stored
        // as the unsigned value of the signed position, so -1 ends the chain. The match search below goes from the last pixel to the
        // first. It reads chain entries only at the current search pixel and below. It writes entries only from the current search
        // pixel down to, but not including, the next search pixel. Thus the search never reads a chain entry after it writes an
        // offset length to it.
        hashToFirstIndex.Fill(-1);

        // Fill the chain linking pixels with the same hash.
        bool bgraComp = LosslessUtils.GetPlaneValue(bgra, 0, ref pixels, ref pixelsStart) == LosslessUtils.GetPlaneValue(bgra, 1, ref pixels, ref pixelsStart);
        for (pos = 0; pos < size - 2;)
        {
            uint hashCode;
            uint pixel = LosslessUtils.GetPlaneValue(bgra, pos, ref pixels, ref pixelsStart);
            uint nextPixel = LosslessUtils.GetPlaneValue(bgra, pos + 1, ref pixels, ref pixelsStart);
            bool bgraCompNext = nextPixel == LosslessUtils.GetPlaneValue(bgra, pos + 2, ref pixels, ref pixelsStart);
            if (bgraComp && bgraCompNext)
            {
                // Consecutive pixels with the same color will share the same hash.
                // We therefore use a different hash: the color and its repetition length.
                uint len = 1;

                // Figure out how far the pixels are the same. The last pixel has a different 64 bit hash,
                // as its next pixel does not have the same color, so we just need to get to
                // the last pixel equal to its follower.
                while (pos + (int)len + 2 < size && LosslessUtils.GetPlaneValue(bgra, (int)(pos + len + 2), ref pixels, ref pixelsStart) == pixel)
                {
                    ++len;
                }

                if (len > BackwardReferenceEncoder.MaxLength)
                {
                    // Skip the pixels that match for distance=1 and length>MaxLength
                    // because they are linked to their predecessor and we automatically
                    // check that in the main for loop below. A skipped pixel has no predecessor in the chain, so its entry is -1.
                    LosslessUtils.FillPlane(offsetLength, pos, (int)(len - BackwardReferenceEncoder.MaxLength), uint.MaxValue);
                    pos += (int)(len - BackwardReferenceEncoder.MaxLength);
                    len = BackwardReferenceEncoder.MaxLength;
                }

                // Process the rest of the hash chain.
                while (len > 0)
                {
                    hashCode = GetPixPairHash64(pixel, len--);
                    LosslessUtils.GetPlaneValue(offsetLength, pos, ref links, ref linksStart) = (uint)hashToFirstIndex[(int)hashCode];
                    hashToFirstIndex[(int)hashCode] = pos++;
                }

                bgraComp = false;
            }
            else
            {
                // Just move one pixel forward.
                hashCode = GetPixPairHash64(pixel, nextPixel);
                LosslessUtils.GetPlaneValue(offsetLength, pos, ref links, ref linksStart) = (uint)hashToFirstIndex[(int)hashCode];
                hashToFirstIndex[(int)hashCode] = pos++;
                bgraComp = bgraCompNext;
            }
        }

        // Process the penultimate pixel.
        uint penultimateHash = GetPixPairHash64(
            LosslessUtils.GetPlaneValue(bgra, pos, ref pixels, ref pixelsStart),
            LosslessUtils.GetPlaneValue(bgra, pos + 1, ref pixels, ref pixelsStart));

        LosslessUtils.GetPlaneValue(offsetLength, pos, ref links, ref linksStart) = (uint)hashToFirstIndex[(int)penultimateHash];

        // Find the best match interval at each pixel, defined by an offset to the
        // pixel and a length. The right-most pixel cannot match anything to the right
        // (hence a best length of 0) and the left-most pixel nothing to the left (hence an offset of 0).
        // The entry of pixel 0 is written after the search, because the search can still read the chain entry of pixel 0.
        LosslessUtils.GetPlaneValue(offsetLength, size - 1, ref entries, ref entriesStart) = 0;
        for (int basePosition = size - 2; basePosition > 0;)
        {
            int maxLen = LosslessUtils.MaxFindCopyLength(size - 1 - basePosition);
            int bgraStart = basePosition;
            int iter = iterMax;
            int bestLength = 0;
            uint bestDistance = 0;
            int minPos = basePosition > windowSize ? basePosition - windowSize : 0;
            int lengthMax = maxLen < 256 ? maxLen : 256;
            pos = (int)LosslessUtils.GetPlaneValue(offsetLength, basePosition, ref entries, ref entriesStart);
            int currLength;

            if (!lowEffort)
            {
                // Heuristic: use the comparison with the above line as an initialization.
                if (basePosition >= (uint)xSize)
                {
                    currLength = LosslessUtils.FindMatchLength(
                        bgra,
                        bgraStart - xSize,
                        bgraStart,
                        bestLength,
                        maxLen,
                        ref candidates,
                        ref candidatesStart,
                        ref pixels,
                        ref pixelsStart);

                    if (currLength > bestLength)
                    {
                        bestLength = currLength;
                        bestDistance = (uint)xSize;
                    }

                    iter--;
                }

                // Heuristic: compare to the previous pixel.
                currLength = LosslessUtils.FindMatchLength(
                    bgra,
                    bgraStart - 1,
                    bgraStart,
                    bestLength,
                    maxLen,
                    ref candidates,
                    ref candidatesStart,
                    ref pixels,
                    ref pixelsStart);

                if (currLength > bestLength)
                {
                    bestLength = currLength;
                    bestDistance = 1;
                }

                iter--;

                // Skip the for loop if we already have the maximum.
                if (bestLength == BackwardReferenceEncoder.MaxLength)
                {
                    pos = minPos - 1;
                }
            }

            uint bestBgra = LosslessUtils.GetPlaneValue(bgra, bgraStart + bestLength, ref pixels, ref pixelsStart);

            for (; pos >= minPos && (--iter > 0); pos = (int)LosslessUtils.GetPlaneValue(offsetLength, pos, ref links, ref linksStart))
            {
                if (LosslessUtils.GetPlaneValue(bgra, pos + bestLength, ref candidates, ref candidatesStart) != bestBgra)
                {
                    continue;
                }

                currLength = LosslessUtils.CommonPrefixLength(bgra, pos, bgraStart, maxLen, ref candidates, ref candidatesStart, ref pixels, ref pixelsStart);
                if (bestLength < currLength)
                {
                    bestLength = currLength;
                    bestDistance = (uint)(basePosition - pos);
                    bestBgra = LosslessUtils.GetPlaneValue(bgra, bgraStart + bestLength, ref pixels, ref pixelsStart);

                    // Stop if we have reached a good enough length.
                    if (bestLength >= lengthMax)
                    {
                        break;
                    }
                }
            }

            // We have the best match but in case the two intervals continue matching
            // to the left, we have the best matches for the left-extended pixels.
            uint maxBasePosition = (uint)basePosition;
            while (true)
            {
                LosslessUtils.GetPlaneValue(offsetLength, basePosition, ref entries, ref entriesStart) =
                    (bestDistance << BackwardReferenceEncoder.MaxLengthBits) | (uint)bestLength;

                --basePosition;

                // Stop if we don't have a match or if we are out of bounds.
                if (bestDistance == 0 || basePosition == 0)
                {
                    break;
                }

                // Stop if we cannot extend the matching intervals to the left.
                if (basePosition < bestDistance
                    || LosslessUtils.GetPlaneValue(bgra, (int)(basePosition - bestDistance), ref candidates, ref candidatesStart)
                    != LosslessUtils.GetPlaneValue(bgra, basePosition, ref pixels, ref pixelsStart))
                {
                    break;
                }

                // Stop if we are matching at its limit because there could be a closer
                // matching interval with the same maximum length. Then again, if the
                // matching interval is as close as possible (best_distance == 1), we will
                // never find anything better so let's continue.
                if (bestLength == BackwardReferenceEncoder.MaxLength && bestDistance != 1
                    && basePosition + BackwardReferenceEncoder.MaxLength < maxBasePosition)
                {
                    break;
                }

                if (bestLength < BackwardReferenceEncoder.MaxLength)
                {
                    bestLength++;
                    maxBasePosition = (uint)basePosition;
                }
            }
        }

        LosslessUtils.GetPlaneValue(offsetLength, 0, ref entries, ref entriesStart) = 0;
    }

    /// <summary>
    /// Gets the length of the best match from an entry of <see cref="OffsetLength"/>.
    /// </summary>
    /// <param name="offsetLength">The entry with the offset and the length of the match.</param>
    /// <returns>The match length.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static int FindLength(uint offsetLength) => (int)(offsetLength & ((1U << BackwardReferenceEncoder.MaxLengthBits) - 1));

    /// <summary>
    /// Gets the offset of the best match from an entry of <see cref="OffsetLength"/>.
    /// </summary>
    /// <param name="offsetLength">The entry with the offset and the length of the match.</param>
    /// <returns>The match offset.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static int FindOffset(uint offsetLength) => (int)(offsetLength >> BackwardReferenceEncoder.MaxLengthBits);

    /// <summary>
    /// Calculates the hash for a pixel pair. A run of equal pixels uses the pair of its color and its repetition length.
    /// </summary>
    /// <param name="first">The first value of the pair.</param>
    /// <param name="second">The second value of the pair.</param>
    /// <returns>The hash.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static uint GetPixPairHash64(uint first, uint second)
    {
        uint key = second * HashMultiplierHi;
        key += first * HashMultiplierLo;
        key >>= 32 - HashBits;
        return key;
    }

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
