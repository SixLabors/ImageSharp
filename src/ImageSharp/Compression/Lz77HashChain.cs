// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Compression;

/// <summary>
/// Finds the longest backward match at each position of a stream of values. The stream is a plane read at flat positions.
/// Each entry of the offset length plane stores the distance and the length of the match at its position.
/// </summary>
/// <remarks>
/// The search has no cost model: it keeps the longest match. The LZ77 parses of <see cref="Lz77Parser"/> read the entries.
/// </remarks>
internal static class Lz77HashChain
{
    /// <summary>
    /// The number of bits of the match length in an entry.
    /// </summary>
    public const int MaxLengthBits = 12;

    /// <summary>
    /// The maximum match length. It is the largest value that <see cref="MaxLengthBits"/> bits store.
    /// </summary>
    public const int MaxLength = (1 << MaxLengthBits) - 1;

    /// <summary>
    /// The maximum match distance. An entry stores the distance in the 20 bits above the length.
    /// </summary>
    public const int MaxWindowSize = (1 << (32 - MaxLengthBits)) - 1;

    /// <summary>
    /// The hash multiplier of the second value of a value pair.
    /// </summary>
    private const uint HashMultiplierHi = 0xc6a4a793u;

    /// <summary>
    /// The hash multiplier of the first value of a value pair.
    /// </summary>
    private const uint HashMultiplierLo = 0x5bd1e996u;

    /// <summary>
    /// The number of bits of a value pair hash.
    /// </summary>
    private const int HashBits = 18;

    /// <summary>
    /// The number of entries in the table from a hash to the last position with that hash.
    /// </summary>
    private const int HashSize = 1 << HashBits;

    /// <summary>
    /// Finds the longest backward match at each position and stores it in <paramref name="offsetLength"/>. The first and the last
    /// position get no match.
    /// </summary>
    /// <param name="memoryAllocator">The memory allocator for the temporary hash table.</param>
    /// <param name="values">The values, at their flat positions.</param>
    /// <param name="count">The number of values. It is one or more.</param>
    /// <param name="rowWidth">
    /// The number of values of one row. The search first tries the match one row above. Zero disables that candidate.
    /// </param>
    /// <param name="iterationCount">The maximum number of candidates to compare at each position, including the first candidates.</param>
    /// <param name="windowSize">The maximum match distance. It is at most <see cref="MaxWindowSize"/>.</param>
    /// <param name="lowEffort">Whether to skip the first candidates: the match one row above and the match at distance one.</param>
    /// <param name="offsetLength">
    /// Receives the match of each position, at the flat position. It has at least <paramref name="count"/> values.
    /// <see cref="FindOffset"/> and <see cref="FindLength"/> read an entry.
    /// </param>
    public static void Fill(
        MemoryAllocator memoryAllocator,
        Buffer2D<uint> values,
        int count,
        int rowWidth,
        int iterationCount,
        int windowSize,
        bool lowEffort,
        Buffer2D<uint> offsetLength)
    {
        int position;

        // Each plane read keeps the buffer of its last position, so it gets a new buffer only at a buffer end. The reads of the current
        // search position, of the match candidates, of the chain links and of the entries of the current search position go to different
        // places, so each has its own buffer.
        Span<uint> current = default;
        int currentStart = 0;
        Span<uint> candidates = default;
        int candidatesStart = 0;
        Span<uint> links = default;
        int linksStart = 0;
        Span<uint> entries = default;
        int entriesStart = 0;

        if (count <= 2)
        {
            Buffer2DExtensions.GetPlaneValue(offsetLength, 0, ref entries, ref entriesStart) = 0;
            Buffer2DExtensions.GetPlaneValue(offsetLength, count - 1, ref entries, ref entriesStart) = 0;
            return;
        }

        using IMemoryOwner<int> hashToLastPositionBuffer = memoryAllocator.Allocate<int>(HashSize);
        Span<int> hashToLastPosition = hashToLastPositionBuffer.GetSpan();

        // The chain links each position to the previous position with the same hash. It uses the offset length memory, with each link stored
        // as the unsigned value of the signed position, so -1 ends the chain. The match search below goes from the last position to the
        // first. It reads chain entries only at the current search position and below. It writes entries only from the current search
        // position down to, but not including, the next search position. Thus the search never reads a chain entry after it writes an
        // offset length to it.
        hashToLastPosition.Fill(-1);

        // Fill the chain linking positions with the same hash.
        uint firstValue = Buffer2DExtensions.GetPlaneValue(values, 0, ref current, ref currentStart);
        bool equalsFollower = firstValue == Buffer2DExtensions.GetPlaneValue(values, 1, ref current, ref currentStart);
        for (position = 0; position < count - 2;)
        {
            uint hashCode;
            uint value = Buffer2DExtensions.GetPlaneValue(values, position, ref current, ref currentStart);
            uint nextValue = Buffer2DExtensions.GetPlaneValue(values, position + 1, ref current, ref currentStart);
            bool nextEqualsFollower = nextValue == Buffer2DExtensions.GetPlaneValue(values, position + 2, ref current, ref currentStart);
            if (equalsFollower && nextEqualsFollower)
            {
                // Equal consecutive values give equal pair hashes. Thus a run uses the pair of its value and its remaining length.
                uint run = 1;

                // Find the end of the run. The last value of the run has a different follower, so it gets the normal pair hash, and the
                // run ends at the last value that is equal to its follower.
                while (position + (int)run + 2 < count
                    && Buffer2DExtensions.GetPlaneValue(values, (int)(position + run + 2), ref current, ref currentStart) == value)
                {
                    ++run;
                }

                if (run > MaxLength)
                {
                    // Skip the values that match at distance 1 for more than MaxLength values. The search below always tries distance 1,
                    // so these positions need no chain. A skipped position has no predecessor in the chain, so its entry is -1.
                    Buffer2DExtensions.FillPlane(offsetLength, position, (int)(run - MaxLength), uint.MaxValue);
                    position += (int)(run - MaxLength);
                    run = MaxLength;
                }

                // Link each remaining position of the run.
                while (run > 0)
                {
                    hashCode = GetPairHash(value, run--);
                    Buffer2DExtensions.GetPlaneValue(offsetLength, position, ref links, ref linksStart) = (uint)hashToLastPosition[(int)hashCode];
                    hashToLastPosition[(int)hashCode] = position++;
                }

                equalsFollower = false;
            }
            else
            {
                // Link the position and move one position forward.
                hashCode = GetPairHash(value, nextValue);
                Buffer2DExtensions.GetPlaneValue(offsetLength, position, ref links, ref linksStart) = (uint)hashToLastPosition[(int)hashCode];
                hashToLastPosition[(int)hashCode] = position++;
                equalsFollower = nextEqualsFollower;
            }
        }

        // Process the penultimate position.
        uint penultimateHash = GetPairHash(
            Buffer2DExtensions.GetPlaneValue(values, position, ref current, ref currentStart),
            Buffer2DExtensions.GetPlaneValue(values, position + 1, ref current, ref currentStart));

        Buffer2DExtensions.GetPlaneValue(offsetLength, position, ref links, ref linksStart) = (uint)hashToLastPosition[(int)penultimateHash];

        // Find the longest match at each position as a distance and a length. The last position has no values after it, so its length
        // is 0. The first position has no values before it, so its distance is 0.
        // The entry of position 0 is written after the search, because the search can still read the chain entry of position 0.
        Buffer2DExtensions.GetPlaneValue(offsetLength, count - 1, ref entries, ref entriesStart) = 0;
        for (int basePosition = count - 2; basePosition > 0;)
        {
            int limit = MaxFindCopyLength(count - 1 - basePosition);
            int start = basePosition;
            int tries = iterationCount;
            int bestLength = 0;
            uint bestDistance = 0;
            int windowStart = basePosition > windowSize ? basePosition - windowSize : 0;
            int goodLength = limit < 256 ? limit : 256;
            position = (int)Buffer2DExtensions.GetPlaneValue(offsetLength, basePosition, ref entries, ref entriesStart);
            int length;

            if (!lowEffort)
            {
                // First try the match one row above.
                // A row width of zero has no line above. Distance zero would compare a position with itself.
                if (rowWidth != 0 && basePosition >= (uint)rowWidth)
                {
                    length = FindMatchLength(
                        values,
                        start - rowWidth,
                        start,
                        bestLength,
                        limit,
                        ref candidates,
                        ref candidatesStart,
                        ref current,
                        ref currentStart);

                    if (length > bestLength)
                    {
                        bestLength = length;
                        bestDistance = (uint)rowWidth;
                    }

                    tries--;
                }

                // Then try the match at distance 1.
                length = FindMatchLength(
                    values,
                    start - 1,
                    start,
                    bestLength,
                    limit,
                    ref candidates,
                    ref candidatesStart,
                    ref current,
                    ref currentStart);

                if (length > bestLength)
                {
                    bestLength = length;
                    bestDistance = 1;
                }

                tries--;

                // A match of the maximum length needs no chain search.
                if (bestLength == MaxLength)
                {
                    position = windowStart - 1;
                }
            }

            uint bestEndValue = Buffer2DExtensions.GetPlaneValue(values, start + bestLength, ref current, ref currentStart);

            for (;
                position >= windowStart && (--tries > 0);
                position = (int)Buffer2DExtensions.GetPlaneValue(offsetLength, position, ref links, ref linksStart))
            {
                if (Buffer2DExtensions.GetPlaneValue(values, position + bestLength, ref candidates, ref candidatesStart) != bestEndValue)
                {
                    continue;
                }

                length = CommonPrefixLength(values, position, start, limit, ref candidates, ref candidatesStart, ref current, ref currentStart);
                if (bestLength < length)
                {
                    bestLength = length;
                    bestDistance = (uint)(basePosition - position);
                    bestEndValue = Buffer2DExtensions.GetPlaneValue(values, start + bestLength, ref current, ref currentStart);

                    // Stop at a long enough match.
                    if (bestLength >= goodLength)
                    {
                        break;
                    }
                }
            }

            // When the two ranges also match to the left, the same distance gives the best match of each position to the left, with a
            // length one more at each step.
            uint maxBasePosition = (uint)basePosition;
            while (true)
            {
                uint entry = (bestDistance << MaxLengthBits) | (uint)bestLength;
                Buffer2DExtensions.GetPlaneValue(offsetLength, basePosition, ref entries, ref entriesStart) = entry;

                --basePosition;

                // Stop at no match or at the first position.
                if (bestDistance == 0 || basePosition == 0)
                {
                    break;
                }

                // Stop when the ranges do not match one more value to the left.
                if (basePosition < bestDistance
                    || Buffer2DExtensions.GetPlaneValue(values, (int)(basePosition - bestDistance), ref candidates, ref candidatesStart)
                    != Buffer2DExtensions.GetPlaneValue(values, basePosition, ref current, ref currentStart))
                {
                    break;
                }

                // Stop at the maximum length, because a nearer match of the same length can exist. Distance 1 is the nearest distance,
                // so its matches continue.
                if (bestLength == MaxLength && bestDistance != 1 && basePosition + MaxLength < maxBasePosition)
                {
                    break;
                }

                if (bestLength < MaxLength)
                {
                    bestLength++;
                    maxBasePosition = (uint)basePosition;
                }
            }
        }

        Buffer2DExtensions.GetPlaneValue(offsetLength, 0, ref entries, ref entriesStart) = 0;
    }

    /// <summary>
    /// Gets the length of the match between two pixel sequences. A match that is not longer than <paramref name="bestLenMatch"/> is of no use
    /// to the caller, so the method first compares the values at <paramref name="bestLenMatch"/> and returns 0 when they differ.
    /// </summary>
    /// <param name="array1">The first pixel sequence. It covers at least <paramref name="maxLimit"/> values.</param>
    /// <param name="array2">The second pixel sequence. It covers at least <paramref name="maxLimit"/> values.</param>
    /// <param name="bestLenMatch">The length of the best match found so far.</param>
    /// <param name="maxLimit">The maximum number of values to compare.</param>
    /// <returns>
    /// The number of equal leading values, up to <paramref name="maxLimit"/>. The result is 0 when the values at <paramref name="bestLenMatch"/> differ.
    /// </returns>
    public static int FindMatchLength(ReadOnlySpan<uint> array1, ReadOnlySpan<uint> array2, int bestLenMatch, int maxLimit)
    {
        // Before 'expensive' linear match, check if the two arrays match at the
        // current best length index.
        if (array1[bestLenMatch] != array2[bestLenMatch])
        {
            return 0;
        }

        // The runtime compares the sequences with its SIMD prefix scan. Both views end at the limit, so an equal prefix cannot go past it.
        return array1[..maxLimit].CommonPrefixLength(array2[..maxLimit]);
    }

    /// <summary>
    /// Limits a copy length to the maximum length that a backward reference can store.
    /// </summary>
    /// <param name="len">The number of pixels available.</param>
    /// <returns>The smaller of the length and <see cref="MaxLength"/>.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static int MaxFindCopyLength(int len) => len < MaxLength ? len : MaxLength;

    /// <summary>
    /// Gets the length of the match between the pixel sequences at two flat positions of a plane. A match that is not longer than
    /// <paramref name="bestLenMatch"/> is of no use to the caller, so the method first compares the values at
    /// <paramref name="bestLenMatch"/> and returns 0 when they differ.
    /// </summary>
    /// <param name="plane">The pixel plane.</param>
    /// <param name="position1">The flat position of the first sequence.</param>
    /// <param name="position2">The flat position of the second sequence.</param>
    /// <param name="bestLenMatch">The length of the best match found so far.</param>
    /// <param name="maxLimit">The maximum match length. Both sequences have at least this number of values in the plane.</param>
    /// <param name="buffer1">The buffer of the last read of the first sequence. See <see cref="Buffer2DExtensions.GetPlaneValue{T}"/>.</param>
    /// <param name="start1">The flat position of the first value of <paramref name="buffer1"/>.</param>
    /// <param name="buffer2">The buffer of the last read of the second sequence. See <see cref="Buffer2DExtensions.GetPlaneValue{T}"/>.</param>
    /// <param name="start2">The flat position of the first value of <paramref name="buffer2"/>.</param>
    /// <returns>
    /// The number of equal leading values, up to <paramref name="maxLimit"/>. The result is 0 when the values at <paramref name="bestLenMatch"/> differ.
    /// </returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static int FindMatchLength(
        Buffer2D<uint> plane,
        int position1,
        int position2,
        int bestLenMatch,
        int maxLimit,
        ref Span<uint> buffer1,
        ref int start1,
        ref Span<uint> buffer2,
        ref int start2)
    {
        uint value1 = Buffer2DExtensions.GetPlaneValue(plane, position1 + bestLenMatch, ref buffer1, ref start1);
        uint value2 = Buffer2DExtensions.GetPlaneValue(plane, position2 + bestLenMatch, ref buffer2, ref start2);
        if (value1 != value2)
        {
            return 0;
        }

        return CommonPrefixLength(plane, position1, position2, maxLimit, ref buffer1, ref start1, ref buffer2, ref start2);
    }

    /// <summary>
    /// Gets the number of equal leading values of the pixel sequences at two flat positions of a plane.
    /// </summary>
    /// <param name="plane">The pixel plane.</param>
    /// <param name="position1">The flat position of the first sequence.</param>
    /// <param name="position2">The flat position of the second sequence.</param>
    /// <param name="maxLimit">The maximum length. Both sequences have at least this number of values in the plane.</param>
    /// <param name="buffer1">The buffer of the last read of the first sequence. See <see cref="Buffer2DExtensions.GetPlaneValue{T}"/>.</param>
    /// <param name="start1">The flat position of the first value of <paramref name="buffer1"/>.</param>
    /// <param name="buffer2">The buffer of the last read of the second sequence. See <see cref="Buffer2DExtensions.GetPlaneValue{T}"/>.</param>
    /// <param name="start2">The flat position of the first value of <paramref name="buffer2"/>.</param>
    /// <returns>The number of equal leading values, up to <paramref name="maxLimit"/>.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static int CommonPrefixLength(
        Buffer2D<uint> plane,
        int position1,
        int position2,
        int maxLimit,
        ref Span<uint> buffer1,
        ref int start1,
        ref Span<uint> buffer2,
        ref int start2)
    {
        // Usually both sequences are in the buffers of the last reads. Then one runtime SIMD prefix scan compares them.
        int offset1 = position1 - start1;
        int offset2 = position2 - start2;
        if (offset1 >= 0 && buffer1.Length - offset1 >= maxLimit && offset2 >= 0 && buffer2.Length - offset2 >= maxLimit)
        {
            return buffer1.Slice(offset1, maxLimit).CommonPrefixLength(buffer2.Slice(offset2, maxLimit));
        }

        return CommonPrefixLengthAcrossBuffers(plane, position1, position2, maxLimit, ref buffer1, ref start1, ref buffer2, ref start2);
    }

    /// <summary>
    /// Gets the number of equal leading values of two pixel sequences when a sequence is not in the buffer of its last read, or
    /// continues after the end of that buffer.
    /// </summary>
    /// <param name="plane">The pixel plane.</param>
    /// <param name="position1">The flat position of the first sequence.</param>
    /// <param name="position2">The flat position of the second sequence.</param>
    /// <param name="maxLimit">The maximum length. Both sequences have at least this number of values in the plane.</param>
    /// <param name="buffer1">The buffer of the last read of the first sequence. It receives the buffer of the last compared value.</param>
    /// <param name="start1">The flat position of the first value of <paramref name="buffer1"/>.</param>
    /// <param name="buffer2">The buffer of the last read of the second sequence. It receives the buffer of the last compared value.</param>
    /// <param name="start2">The flat position of the first value of <paramref name="buffer2"/>.</param>
    /// <returns>The number of equal leading values, up to <paramref name="maxLimit"/>.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int CommonPrefixLengthAcrossBuffers(
        Buffer2D<uint> plane,
        int position1,
        int position2,
        int maxLimit,
        ref Span<uint> buffer1,
        ref int start1,
        ref Span<uint> buffer2,
        ref int start2)
    {
        // Compare one segment at a time. A segment ends at the end of a buffer of either sequence or at the limit.
        int length = 0;
        while (length < maxLimit)
        {
            Buffer2DExtensions.GetPlaneValue(plane, position1 + length, ref buffer1, ref start1);
            Buffer2DExtensions.GetPlaneValue(plane, position2 + length, ref buffer2, ref start2);
            int offset1 = position1 + length - start1;
            int offset2 = position2 + length - start2;
            int count = Math.Min(maxLimit - length, Math.Min(buffer1.Length - offset1, buffer2.Length - offset2));
            int equal = buffer1.Slice(offset1, count).CommonPrefixLength(buffer2.Slice(offset2, count));
            length += equal;
            if (equal < count)
            {
                break;
            }
        }

        return length;
    }

    /// <summary>
    /// Gets the length of the match from an entry of the offset length plane.
    /// </summary>
    /// <param name="offsetLength">The entry with the offset and the length of the match.</param>
    /// <returns>The match length.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static int FindLength(uint offsetLength) => (int)(offsetLength & ((1U << MaxLengthBits) - 1));

    /// <summary>
    /// Gets the offset (the backward distance) of the match from an entry of the offset length plane. Zero means no match.
    /// </summary>
    /// <param name="offsetLength">The entry with the offset and the length of the match.</param>
    /// <returns>The match offset.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static int FindOffset(uint offsetLength) => (int)(offsetLength >> MaxLengthBits);

    /// <summary>
    /// Calculates the hash for a value pair. A run of equal values uses the pair of its value and its repetition length.
    /// </summary>
    /// <param name="first">The first value of the pair.</param>
    /// <param name="second">The second value of the pair.</param>
    /// <returns>The hash.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static uint GetPairHash(uint first, uint second)
    {
        uint key = second * HashMultiplierHi;
        key += first * HashMultiplierLo;
        key >>= 32 - HashBits;
        return key;
    }
}
