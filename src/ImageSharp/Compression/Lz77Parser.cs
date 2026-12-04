// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Compression;

/// <summary>
/// Chooses the literals and the copies of a stream of values from the matches of <see cref="Lz77HashChain"/>.
/// The WebP lossless encoder and the JPEG XL encoder share these parses. Each codec gives its cost model and its token storage as structs.
/// </summary>
internal static class Lz77Parser
{
    /// <summary>
    /// Chooses greedy LZ77 tokens from the hash chain matches. A match can be shortened when the next match then reaches further.
    /// </summary>
    /// <typeparam name="TWriter">The type of the token writer.</typeparam>
    /// <param name="offsetLength">The match of each position, from <see cref="Lz77HashChain.Fill"/>.</param>
    /// <param name="count">The number of values.</param>
    /// <param name="minMatchLength">
    /// The shortest match that the parse uses. A shorter match gives a literal. It is at least <paramref name="minCopyLength"/>.
    /// </param>
    /// <param name="minCopyLength">The shortest copy that the format can write. It is one or more.</param>
    /// <param name="writer">Receives the tokens.</param>
    public static void ParseGreedy<TWriter>(Buffer2D<uint> offsetLength, int count, int minMatchLength, int minCopyLength, ref TWriter writer)
        where TWriter : struct, ILz77TokenWriter, allows ref struct
    {
        int lastChecked = -1;

        // The hash chain entries are read in order. The search for a longer reach reads entries ahead of the current position,
        // so it has its own buffer.
        Span<uint> entries = default;
        int entriesStart = 0;
        Span<uint> reachEntries = default;
        int reachEntriesStart = 0;

        for (int i = 0; i < count;)
        {
            // Try a copy at position i with the match of the hash chain.
            uint entry = Buffer2DExtensions.GetPlaneValue(offsetLength, i, ref entries, ref entriesStart);
            int offset = Lz77HashChain.FindOffset(entry);
            int length = Lz77HashChain.FindLength(entry);
            if (length >= minMatchLength)
            {
                int matchLength = length;
                int maxReach = 0;
                int lastCut = i + matchLength >= count ? count - 1 : i + matchLength;

                // Start after the positions that an earlier match already checked.
                lastChecked = i > lastChecked ? i : lastChecked;

                // The longest match at i is known. A shorter copy [i, j) can be better when the match at j then reaches further than the
                // match at i + length. Thus the search keeps the cut j with the furthest reach of the copy [i, j) and the match at j.
                for (int j = lastChecked + 1; j <= lastCut; j++)
                {
                    int nextLength = Lz77HashChain.FindLength(Buffer2DExtensions.GetPlaneValue(offsetLength, j, ref reachEntries, ref reachEntriesStart));
                    int reach = j + (nextLength >= minMatchLength ? nextLength : 1);

                    // A cut after one value gives a literal. Any other cut gives a copy, which must not be shorter than the format allows.
                    int cut = j - i;
                    if (reach > maxReach && (cut == 1 || cut >= minCopyLength))
                    {
                        length = cut;
                        maxReach = reach;
                        if (maxReach >= count)
                        {
                            break;
                        }
                    }
                }
            }
            else
            {
                length = 1;
            }

            // Write a literal or a copy.
            if (length == 1)
            {
                writer.WriteLiteral(i);
            }
            else
            {
                writer.WriteCopy(i, length, offset);
            }

            i += length;
        }
    }

    /// <summary>
    /// Chooses the LZ77 tokens with the lowest estimated cost. The search is a shortest path search over literals and the hash chain
    /// copies. At each position it tries the match of the hash chain with each copy length up to the match length.
    /// </summary>
    /// <typeparam name="TCost">The type of the cost operator.</typeparam>
    /// <typeparam name="TWriter">The type of the token writer.</typeparam>
    /// <param name="memoryAllocator">The memory allocator for the temporary buffers.</param>
    /// <param name="offsetLength">The match of each position, from <see cref="Lz77HashChain.Fill"/>.</param>
    /// <param name="count">
    /// The number of values. The values are at the flat positions 0 to <paramref name="count"/> minus one of the plane of
    /// <paramref name="offsetLength"/>.
    /// </param>
    /// <param name="multiplier">The distance multiplier of <see cref="Lz77DistanceCodes.GetSymbol"/>, or zero for no short distances.</param>
    /// <param name="minCopyLength">The shortest copy that the format can write. It is one or more.</param>
    /// <param name="cost">The cost model.</param>
    /// <param name="writer">Receives the tokens.</param>
    public static void ParseOptimal<TCost, TWriter>(
        MemoryAllocator memoryAllocator,
        Buffer2D<uint> offsetLength,
        int count,
        int multiplier,
        int minCopyLength,
        ref TCost cost,
        ref TWriter writer)
        where TCost : struct, ILz77CostOperator, allows ref struct
        where TWriter : struct, ILz77TokenWriter, allows ref struct
    {
        // The plane has one token length for each position, with the row width of the match plane. A shared match plane can have more
        // rows than the values need, so the plane has only the rows of the values. It comes from the pool in buffers of whole rows, so a
        // large stream causes no unpooled memory. No clear: the search writes the length of each position before the trace reads it.
        using Buffer2D<ushort> lengths = memoryAllocator.Allocate2D<ushort>(offsetLength.Width, ((count - 1) / offsetLength.Width) + 1);

        FindCheapestLengths(memoryAllocator, offsetLength, count, multiplier, minCopyLength, ref cost, lengths);
        int chosenPathSize = TraceBackwards(lengths, count);
        int chosenPathStart = count - chosenPathSize;
        FollowChosenPath(offsetLength, lengths, chosenPathStart, chosenPathSize, ref writer);
    }

    /// <summary>
    /// Computes the minimum cost to reach each position, as a shortest path search over literals and hash chain copies.
    /// For each position, it stores the length of the last token on the cheapest path that ends at that position.
    /// </summary>
    /// <typeparam name="TCost">The type of the cost operator.</typeparam>
    /// <param name="memoryAllocator">The memory allocator for the temporary buffers.</param>
    /// <param name="offsetLength">The match of each position, from <see cref="Lz77HashChain.Fill"/>.</param>
    /// <param name="count">The number of values.</param>
    /// <param name="multiplier">The distance multiplier of <see cref="Lz77DistanceCodes.GetSymbol"/>, or zero for no short distances.</param>
    /// <param name="minCopyLength">The shortest copy that the format can write. It is one or more.</param>
    /// <param name="cost">The cost model.</param>
    /// <param name="lengths">Receives the length of the last token of the cheapest path to each position, at the flat position.</param>
    private static void FindCheapestLengths<TCost>(
        MemoryAllocator memoryAllocator,
        Buffer2D<uint> offsetLength,
        int count,
        int multiplier,
        int minCopyLength,
        ref TCost cost,
        Buffer2D<ushort> lengths)
        where TCost : struct, ILz77CostOperator, allows ref struct
    {
        int previousOffset = -1;
        int previousLength = -1;
        double offsetCost = -1;
        int firstOffsetIsConstant = -1;
        int reach = 0;

        // The search reads the hash chain entries in order. The reach loop reads entries ahead of the current position,
        // so it has its own buffer.
        Span<uint> entries = default;
        int entriesStart = 0;
        Span<uint> reachEntries = default;
        int reachEntriesStart = 0;
        Span<ushort> lengthsBuffer = default;
        int lengthsStart = 0;

        // The cost manager buffers live for the search. No clear: each entry is written before it is read.
        // The cost cache holds the cost of each copy length that can occur. It has at least the entry of the shortest copy length,
        // so that the first cache interval exists for a stream that is shorter than the shortest copy.
        int costCacheSize = Math.Max(count > Lz77HashChain.MaxLength ? Lz77HashChain.MaxLength : count, minCopyLength);
        using IMemoryOwner<double> costCacheBuffer = memoryAllocator.Allocate<double>(costCacheSize);
        Span<double> costCache = costCacheBuffer.GetSpan()[..costCacheSize];
        int cacheIntervalsSize = CostManager.BuildCostCache(ref cost, minCopyLength, costCache);

        using IMemoryOwner<CostCacheInterval> cacheIntervalsBuffer = memoryAllocator.Allocate<CostCacheInterval>(cacheIntervalsSize);
        Span<CostCacheInterval> cacheIntervals = cacheIntervalsBuffer.GetSpan()[..cacheIntervalsSize];
        CostManager.BuildCacheIntervals(costCache, minCopyLength, cacheIntervals);

        // The interval pool starts with all intervals in the free list and no stored interval.
        using IMemoryOwner<CostInterval> intervalsBuffer = memoryAllocator.Allocate<CostInterval>(CostManager.CostCacheIntervalSizeMax);
        Span<CostInterval> intervals = intervalsBuffer.GetSpan()[..CostManager.CostCacheIntervalSizeMax];
        int freeIntervals = CostManager.BuildFreeList(intervals);
        int intervalHead = CostManager.None;

        // The search keeps the cost and the token length of each position in rings of CostManager.RingSize entries, at the index
        // position & CostManager.RingMask. CostManager.RingSize explains why the ring holds all positions that the search can read or write.
        // Each position starts with a high cost, because the search keeps the minimum. The search writes each token length to the ring
        // first. When the step of position i ends, no later step changes position i - 1, so its token length goes to the plane.
        using IMemoryOwner<float> costsBuffer = memoryAllocator.Allocate<float>(CostManager.RingSize);
        Span<float> costs = costsBuffer.GetSpan()[..CostManager.RingSize];
        costs.Fill(1e38f);
        using IMemoryOwner<ushort> lengthRingBuffer = memoryAllocator.Allocate<ushort>(CostManager.RingSize);
        Span<ushort> lengthRing = lengthRingBuffer.GetSpan()[..CostManager.RingSize];

        // Add first value as literal.
        AddSingleLiteral(cost.GetLiteralCost(0), 0, 0.0f, costs, lengthRing);

        for (int i = 1; i < count; i++)
        {
            // A position enters the reach of the search CostManager.RingAhead positions before the current position. Its ring entry belonged
            // to a position that the search no longer reads, so it gets the start cost now.
            costs[(i + CostManager.RingAhead) & CostManager.RingMask] = 1e38f;

            float previousCost = costs[(i - 1) & CostManager.RingMask];
            uint entry = Buffer2DExtensions.GetPlaneValue(offsetLength, i, ref entries, ref entriesStart);
            int offset = Lz77HashChain.FindOffset(entry);
            int length = Lz77HashChain.FindLength(entry);

            // Try adding the value as a literal.
            AddSingleLiteral(cost.GetLiteralCost(i), i, previousCost, costs, lengthRing);

            // A match of 2 or more values gives copies.
            if (length >= 2)
            {
                if (offset != previousOffset)
                {
                    offsetCost = cost.GetDistanceCost(Lz77DistanceCodes.GetSymbol(offset, multiplier));
                    firstOffsetIsConstant = 1;
                    CostManager.PushInterval(
                        intervals,
                        ref intervalHead,
                        ref freeIntervals,
                        cacheIntervals,
                        costCache,
                        costs,
                        lengthRing,
                        previousCost + offsetCost,
                        i,
                        length);
                }
                else
                {
                    // The distance is the same as at the position before, so the copies of this position mostly repeat the copies of
                    // the position before, for example in a region of one color. Thus the search pushes the copies only from the end of
                    // the reach of the earlier copies, in place of a push for each position.
                    if (firstOffsetIsConstant != 0)
                    {
                        reach = i - 1 + previousLength - 1;
                        firstOffsetIsConstant = 0;
                    }

                    if (i + length - 1 > reach)
                    {
                        int nextLength = 0;
                        int j;
                        for (j = i; j <= reach; j++)
                        {
                            uint nextEntry = Buffer2DExtensions.GetPlaneValue(offsetLength, j + 1, ref reachEntries, ref reachEntriesStart);
                            int nextOffset = Lz77HashChain.FindOffset(nextEntry);
                            nextLength = Lz77HashChain.FindLength(nextEntry);
                            if (nextOffset != offset)
                            {
                                uint endEntry = Buffer2DExtensions.GetPlaneValue(offsetLength, j, ref reachEntries, ref reachEntriesStart);
                                nextLength = Lz77HashChain.FindLength(endEntry);
                                break;
                            }
                        }

                        // Update the cost at j - 1 and j.
                        CostManager.UpdateCostAtIndex(intervals, ref intervalHead, ref freeIntervals, costs, lengthRing, j - 1, false);
                        CostManager.UpdateCostAtIndex(intervals, ref intervalHead, ref freeIntervals, costs, lengthRing, j, false);

                        CostManager.PushInterval(
                            intervals,
                            ref intervalHead,
                            ref freeIntervals,
                            cacheIntervals,
                            costCache,
                            costs,
                            lengthRing,
                            costs[(j - 1) & CostManager.RingMask] + offsetCost,
                            j,
                            nextLength);

                        reach = j + nextLength - 1;
                    }
                }
            }

            CostManager.UpdateCostAtIndex(intervals, ref intervalHead, ref freeIntervals, costs, lengthRing, i, true);
            previousOffset = offset;
            previousLength = length;

            // No later step changes position i - 1.
            Buffer2DExtensions.GetPlaneValue(lengths, i - 1, ref lengthsBuffer, ref lengthsStart) = lengthRing[(i - 1) & CostManager.RingMask];
        }

        Buffer2DExtensions.GetPlaneValue(lengths, count - 1, ref lengthsBuffer, ref lengthsStart) = lengthRing[(count - 1) & CostManager.RingMask];
    }

    /// <summary>
    /// Follows the token lengths back from the last position to build the cheapest path.
    /// The path is written in forward order at the end of the plane.
    /// </summary>
    /// <param name="lengths">
    /// The token length of the cheapest path to each position, at the flat position. On return, the end holds the chosen path.
    /// </param>
    /// <param name="count">The number of values.</param>
    /// <returns>The number of tokens in the chosen path.</returns>
    private static int TraceBackwards(Buffer2D<ushort> lengths, int count)
    {
        // The path position is never below the current position, so the path overwrites only lengths that the trace has read.
        Span<ushort> current = default;
        int currentStart = 0;
        Span<ushort> path = default;
        int pathStart = 0;
        int chosenPathSize = 0;
        int pathPosition = count;
        int position = count - 1;
        while (position >= 0)
        {
            ushort length = Buffer2DExtensions.GetPlaneValue(lengths, position, ref current, ref currentStart);
            pathPosition--;
            chosenPathSize++;
            Buffer2DExtensions.GetPlaneValue(lengths, pathPosition, ref path, ref pathStart) = length;
            position -= length;
        }

        return chosenPathSize;
    }

    /// <summary>
    /// Writes the tokens of a chosen path. A length of 1 gives a literal. Other lengths give a copy with the hash chain offset.
    /// </summary>
    /// <typeparam name="TWriter">The type of the token writer.</typeparam>
    /// <param name="offsetLength">The match of each position, from <see cref="Lz77HashChain.Fill"/>.</param>
    /// <param name="chosenPath">The plane that holds the token lengths of the path in forward order.</param>
    /// <param name="chosenPathStart">The flat position of the first token length of the path.</param>
    /// <param name="chosenPathSize">The number of tokens in the path.</param>
    /// <param name="writer">Receives the tokens.</param>
    private static void FollowChosenPath<TWriter>(
        Buffer2D<uint> offsetLength,
        Buffer2D<ushort> chosenPath,
        int chosenPathStart,
        int chosenPathSize,
        ref TWriter writer)
        where TWriter : struct, ILz77TokenWriter, allows ref struct
    {
        int i = 0;

        // The path and the hash chain entries are read in order.
        Span<ushort> path = default;
        int pathStart = 0;
        Span<uint> entries = default;
        int entriesStart = 0;

        for (int step = 0; step < chosenPathSize; step++)
        {
            int length = Buffer2DExtensions.GetPlaneValue(chosenPath, chosenPathStart + step, ref path, ref pathStart);
            if (length != 1)
            {
                // The search pushed each copy at its first position with the match of that position, so the entry gives the distance.
                int offset = Lz77HashChain.FindOffset(Buffer2DExtensions.GetPlaneValue(offsetLength, i, ref entries, ref entriesStart));
                writer.WriteCopy(i, length, offset);
                i += length;
            }
            else
            {
                writer.WriteLiteral(i);
                i++;
            }
        }
    }

    /// <summary>
    /// Tries to reach a position with one literal from the previous position.
    /// The cost is updated when this is cheaper than the stored cost.
    /// </summary>
    /// <param name="literalCost">The cost of the literal at <paramref name="position"/>.</param>
    /// <param name="position">The position.</param>
    /// <param name="previousCost">The cost to reach the previous position.</param>
    /// <param name="costs">The ring of the minimum cost to reach each position. See <see cref="CostManager.RingSize"/>.</param>
    /// <param name="lengthRing">The ring of the token length of the cheapest path to each position.</param>
    private static void AddSingleLiteral(double literalCost, int position, float previousCost, Span<float> costs, Span<ushort> lengthRing)
    {
        // The sum is in double precision, and the compare reads the stored float cost as a double.
        double costValue = previousCost + literalCost;
        int ringIndex = position & CostManager.RingMask;
        if (costs[ringIndex] > costValue)
        {
            costs[ringIndex] = (float)costValue;
            lengthRing[ringIndex] = 1;  // only one is inserted.
        }
    }
}
