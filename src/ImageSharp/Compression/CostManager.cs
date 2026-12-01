// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Compression;

/// <summary>
/// The CostManager is in charge of managing intervals and costs for the optimal LZ77 parse of <see cref="Lz77Parser"/>.
/// It caches the different CostCacheInterval, caches the cost of each copy length in costCache and the CostInterval's.
/// The number of stored CostInterval's is limited by <see cref="CostCacheIntervalSizeMax"/>.
/// </summary>
/// <remarks>
/// <para>
/// The caller owns the pooled buffers for one cost search. It gets each span one time and passes the spans to these methods,
/// so the calls for each position use the spans directly.
/// </para>
/// <para>
/// The stored intervals live in the interval pool. Each link is the index of an interval in the pool, or <see cref="None"/>.
/// The caller keeps two links as local variables and passes them by reference: the head of the stored list, ordered by start,
/// and the head of the free list. The free intervals are linked through <see cref="CostInterval.Next"/>.
/// </para>
/// </remarks>
internal static class CostManager
{
    /// <summary>
    /// The link value for no interval.
    /// </summary>
    public const int None = -1;

    /// <summary>
    /// The maximum number of stored intervals. This is the length of the interval pool. When this number of intervals is stored,
    /// a new interval is written to the costs directly. This empirical value limits the memory use and the time to walk the list.
    /// </summary>
    public const int CostCacheIntervalSizeMax = 500;

    /// <summary>
    /// An interval shorter than this length is written to the costs directly. This constant is empirical.
    /// </summary>
    private const int SkipDistance = 10;

    /// <summary>
    /// The number of entries of the cost ring and of the token length ring of the trace-backwards search. The entry of position p is at
    /// p &amp; <see cref="RingMask"/>.
    /// </summary>
    /// <remarks>
    /// The step of position i reads the cost of position i - 1 and of positions after it. It writes positions up to i + 2 * MaxLength - 2:
    /// a copy that continues the previous copy starts at most at i + MaxLength - 1 and covers at most MaxLength positions, and the stored
    /// intervals and the costs that this class writes are inside such a copy. The search resets the entry of position i + <see cref="RingAhead"/>
    /// at the start of step i. Thus each position gets the start cost before its first write, and the reset never reaches a position that a
    /// later step reads, because <see cref="RingAhead"/> + 1 is less than the ring size.
    /// </remarks>
    public const int RingSize = 1 << 14;

    /// <summary>
    /// The mask that gives the ring entry of a position. See <see cref="RingSize"/>.
    /// </summary>
    public const int RingMask = RingSize - 1;

    /// <summary>
    /// The distance from the current position to the position whose ring entry gets the start cost. It is not less than the farthest position that
    /// a step writes. See <see cref="RingSize"/>.
    /// </summary>
    public const int RingAhead = 2 * Lz77HashChain.MaxLength;

    /// <summary>
    /// Fills the cost cache. Entry k holds the cost of a copy of length k + 1. The entries for the lengths below the shortest copy length
    /// are not written, because no copy has such a length.
    /// </summary>
    /// <typeparam name="TCost">The type of the cost operator.</typeparam>
    /// <param name="cost">The cost operator that gives the cost of each copy length.</param>
    /// <param name="minCopyLength">The shortest copy length. It is one or more, and at most the cost cache length.</param>
    /// <param name="costCache">Receives the cost of each length. The length is the smaller of the value count and the maximum copy length.</param>
    /// <returns>The number of runs of equal values in <paramref name="costCache"/>. This is the length of the cache intervals.</returns>
    public static int BuildCostCache<TCost>(ref TCost cost, int minCopyLength, Span<double> costCache)
        where TCost : struct, ILz77CostOperator, allows ref struct
    {
        int first = minCopyLength - 1;
        costCache[first] = cost.GetLengthCost(minCopyLength);
        int intervalsSize = 1;
        for (int i = first + 1; i < costCache.Length; i++)
        {
            costCache[i] = cost.GetLengthCost(i + 1);
            if (costCache[i] != costCache[i - 1])
            {
                intervalsSize++;
            }
        }

        return intervalsSize;
    }

#pragma warning disable CA1517 // False positive: https://github.com/dotnet/sdk/issues/53388
    /// <summary>
    /// Fills the cache intervals. Each interval holds one run of equal values in the cost cache. The first interval starts at the entry of the
    /// shortest copy length, so <see cref="PushInterval"/> reads the shortest copy length from it.
    /// </summary>
    /// <param name="costCache">The cost cache that <see cref="BuildCostCache"/> filled.</param>
    /// <param name="minCopyLength">The shortest copy length that <see cref="BuildCostCache"/> used.</param>
    /// <param name="cacheIntervals">Receives the runs. The length is the value that <see cref="BuildCostCache"/> returned.</param>
    public static void BuildCacheIntervals(ReadOnlySpan<double> costCache, int minCopyLength, Span<CostCacheInterval> cacheIntervals)
    {
        int first = minCopyLength - 1;
        int current = 0;
        cacheIntervals[0].Start = first;
        cacheIntervals[0].End = first + 1;
        cacheIntervals[0].Cost = costCache[first];
        for (int i = first + 1; i < costCache.Length; i++)
        {
            double costVal = costCache[i];
            if (costVal != cacheIntervals[current].Cost)
            {
                current++;
                cacheIntervals[current].Start = i;
                cacheIntervals[current].Cost = costVal;
            }

            cacheIntervals[current].End = i + 1;
        }
    }
#pragma warning restore CA1517

#pragma warning disable CA1517 // False positive: https://github.com/dotnet/sdk/issues/53388
    /// <summary>
    /// Links all intervals of the pool into the free list.
    /// </summary>
    /// <param name="intervals">The interval pool. The length is <see cref="CostCacheIntervalSizeMax"/>.</param>
    /// <returns>The head of the free list.</returns>
    public static int BuildFreeList(Span<CostInterval> intervals)
    {
        int freeIntervals = None;
        for (int i = 0; i < intervals.Length; i++)
        {
            intervals[i].Next = freeIntervals;
            freeIntervals = i;
        }

        return freeIntervals;
    }
#pragma warning restore CA1517

    /// <summary>
    /// Update the cost at index i by going over all the stored intervals that overlap with i.
    /// </summary>
    /// <param name="intervals">The interval pool.</param>
    /// <param name="head">The first stored interval, or <see cref="None"/>. A removed interval can change it.</param>
    /// <param name="freeIntervals">The head of the free list. A removed interval changes it.</param>
    /// <param name="costs">The ring of the minimum cost found so far for each position. See <see cref="RingSize"/>.</param>
    /// <param name="distArray">The ring of the length of the token that ends at each position with the minimum cost.</param>
    /// <param name="i">The index to update.</param>
    /// <param name="doCleanIntervals">If 'doCleanIntervals' is true, intervals that end before 'i' will be popped.</param>
    public static void UpdateCostAtIndex(
        Span<CostInterval> intervals,
        ref int head,
        ref int freeIntervals,
        Span<float> costs,
        Span<ushort> distArray,
        int i,
        bool doCleanIntervals)
    {
        int current = head;
        while (current != None && intervals[current].Start <= i)
        {
            ref CostInterval interval = ref intervals[current];
            int next = interval.Next;
            if (interval.End <= i)
            {
                if (doCleanIntervals)
                {
                    // The range ends before the position, so it is of no use. Remove it.
                    PopInterval(intervals, ref head, ref freeIntervals, current);
                }
            }
            else
            {
                UpdateCost(costs, distArray, i, interval.Index, interval.Cost);
            }

            current = next;
        }
    }

    /// <summary>
    /// Given a new cost interval defined by its start at position, its length value
    /// and distanceCost, add its contributions to the previous intervals and costs.
    /// If handling the interval or one of its sub-intervals becomes to heavy, its
    /// contribution is added to the costs right away.
    /// </summary>
    /// <param name="intervals">The interval pool.</param>
    /// <param name="head">The first stored interval, or <see cref="None"/>. The changes to the list can change it.</param>
    /// <param name="freeIntervals">The head of the free list. The changes to the list can change it.</param>
    /// <param name="cacheIntervals">The cache intervals that <see cref="BuildCacheIntervals"/> filled.</param>
    /// <param name="costCache">The cost cache that <see cref="BuildCostCache"/> filled.</param>
    /// <param name="costs">The ring of the minimum cost found so far for each position. See <see cref="RingSize"/>.</param>
    /// <param name="distArray">The ring of the length of the token that ends at each position with the minimum cost.</param>
    /// <param name="distanceCost">The cost of the distance plus the cost to reach the value before <paramref name="position"/>.</param>
    /// <param name="position">The first position that the copy covers.</param>
    /// <param name="len">The length of the match. The method tries each copy length from the shortest copy length to this length.</param>
    public static void PushInterval(
        Span<CostInterval> intervals,
        ref int head,
        ref int freeIntervals,
        ReadOnlySpan<CostCacheInterval> cacheIntervals,
        ReadOnlySpan<double> costCache,
        Span<float> costs,
        Span<ushort> distArray,
        double distanceCost,
        int position,
        int len)
    {
        // If the interval is small enough, no need to deal with the heavy
        // interval logic, just serialize it right away.
        // The first cache interval starts at the entry of the shortest copy length, so a shorter copy is not written.
        if (len < SkipDistance)
        {
            for (int j = position + cacheIntervals[0].Start; j < position + len; j++)
            {
                int k = j - position;
                float costTmp = (float)(distanceCost + costCache[k]);

                int ringIndex = j & RingMask;
                if (costs[ringIndex] > costTmp)
                {
                    costs[ringIndex] = costTmp;
                    distArray[ringIndex] = (ushort)(k + 1);
                }
            }

            return;
        }

        int current = head;
        for (int i = 0; i < cacheIntervals.Length && cacheIntervals[i].Start < len; i++)
        {
            // Define the intersection of the ith interval with the new one.
            ref readonly CostCacheInterval cacheInterval = ref cacheIntervals[i];
            int start = position + cacheInterval.Start;
            int end = position + (cacheInterval.End > len ? len : cacheInterval.End);
            float cost = (float)(distanceCost + cacheInterval.Cost);

            int next;
            for (; current != None && intervals[current].Start < end; current = next)
            {
                ref CostInterval interval = ref intervals[current];
                next = interval.Next;

                // Skip a range that ends before the new range starts.
                if (start >= interval.End)
                {
                    continue;
                }

                if (cost >= interval.Cost)
                {
                    // The old range has the smaller cost. Add the part of the new range before the old range.
                    int startNew = interval.End;
                    InsertInterval(intervals, ref head, ref freeIntervals, costs, distArray, current, cost, position, start, interval.Start);
                    start = startNew;
                    if (start >= end)
                    {
                        break;
                    }

                    continue;
                }

                if (start <= interval.Start)
                {
                    if (interval.End <= end)
                    {
                        // The new range covers the old range, so remove the old range.
                        PopInterval(intervals, ref head, ref freeIntervals, current);
                    }
                    else
                    {
                        interval.Start = end;
                        break;
                    }
                }
                else
                {
                    if (end < interval.End)
                    {
                        // The old range covers the new range, so split the old range.
                        int endOriginal = interval.End;
                        interval.End = start;
                        InsertInterval(intervals, ref head, ref freeIntervals, costs, distArray, current, interval.Cost, interval.Index, end, endOriginal);
                        break;
                    }

                    interval.End = start;
                }
            }

            // Insert the remaining interval from start to end.
            InsertInterval(intervals, ref head, ref freeIntervals, costs, distArray, current, cost, position, start, end);
        }
    }

    /// <summary>
    /// Pop an interval from the manager and return it to the free list.
    /// </summary>
    /// <param name="intervals">The interval pool.</param>
    /// <param name="head">The first stored interval. It changes when the removed interval is the head.</param>
    /// <param name="freeIntervals">The head of the free list. It becomes <paramref name="index"/>.</param>
    /// <param name="index">The pool index of the stored interval to remove.</param>
    private static void PopInterval(Span<CostInterval> intervals, ref int head, ref int freeIntervals, int index)
    {
        ref CostInterval interval = ref intervals[index];
        ConnectIntervals(intervals, ref head, interval.Previous, interval.Next);

        interval.Next = freeIntervals;
        freeIntervals = index;
    }

    /// <summary>
    /// Insert an interval in the list by starting at 'intervalIn' as a hint. The intervals are sorted by start.
    /// When <see cref="CostCacheIntervalSizeMax"/> intervals are stored, the interval is written to the costs directly.
    /// </summary>
    /// <param name="intervals">The interval pool.</param>
    /// <param name="head">The first stored interval, or <see cref="None"/>. It changes when the new interval becomes the head.</param>
    /// <param name="freeIntervals">The head of the free list. It changes when the interval is stored.</param>
    /// <param name="costs">The ring of the minimum cost found so far for each position. See <see cref="RingSize"/>.</param>
    /// <param name="distArray">The ring of the length of the token that ends at each position with the minimum cost.</param>
    /// <param name="intervalIn">The pool index of a stored interval near the insert position, or <see cref="None"/>.</param>
    /// <param name="cost">The cost of the interval.</param>
    /// <param name="position">The position that generated the interval.</param>
    /// <param name="start">The first position of the interval.</param>
    /// <param name="end">The position after the last position of the interval.</param>
    private static void InsertInterval(
        Span<CostInterval> intervals,
        ref int head,
        ref int freeIntervals,
        Span<float> costs,
        Span<ushort> distArray,
        int intervalIn,
        float cost,
        int position,
        int start,
        int end)
    {
        if (start >= end)
        {
            return;
        }

        // The pool holds CostCacheIntervalSizeMax intervals and each interval is either stored or free.
        // So the free list is empty exactly when CostCacheIntervalSizeMax intervals are stored.
        if (freeIntervals == None)
        {
            // The pool is full, so apply the range cost to each position now.
            for (int i = start; i < end; i++)
            {
                UpdateCost(costs, distArray, i, position, cost);
            }

            return;
        }

        int index = freeIntervals;
        ref CostInterval intervalNew = ref intervals[index];
        freeIntervals = intervalNew.Next;
        intervalNew.Cost = cost;
        intervalNew.Index = position;
        intervalNew.Start = start;
        intervalNew.End = end;

        PositionOrphanInterval(intervals, ref head, index, intervalIn);
    }

    /// <summary>
    /// Given a current orphan interval and its previous interval, before
    /// it was orphaned (which can be <see cref="None"/>), set it at the right place in the list
    /// of intervals using the start ordering and the previous interval as a hint.
    /// </summary>
    /// <param name="intervals">The interval pool.</param>
    /// <param name="head">The first stored interval, or <see cref="None"/>. It changes when the orphan becomes the head.</param>
    /// <param name="current">The pool index of the orphan interval.</param>
    /// <param name="previous">The pool index of the interval before the orphan, or <see cref="None"/>.</param>
    private static void PositionOrphanInterval(Span<CostInterval> intervals, ref int head, int current, int previous)
    {
        if (previous == None)
        {
            previous = head;
        }

        int start = intervals[current].Start;
        while (previous != None && start < intervals[previous].Start)
        {
            previous = intervals[previous].Previous;
        }

        while (previous != None && intervals[previous].Next != None && intervals[intervals[previous].Next].Start < start)
        {
            previous = intervals[previous].Next;
        }

        ConnectIntervals(intervals, ref head, current, previous != None ? intervals[previous].Next : head);
        ConnectIntervals(intervals, ref head, previous, current);
    }

#pragma warning disable CA1517 // False positive: https://github.com/dotnet/sdk/issues/53388
    /// <summary>
    /// Given two intervals, make 'prev' be the previous one of 'next' in 'manager'.
    /// </summary>
    /// <param name="intervals">The interval pool.</param>
    /// <param name="head">The first stored interval. It becomes 'next' when 'prev' is <see cref="None"/>.</param>
    /// <param name="prev">The pool index of the first interval, or <see cref="None"/> to make 'next' the head.</param>
    /// <param name="next">The pool index of the second interval, or <see cref="None"/>.</param>
    private static void ConnectIntervals(Span<CostInterval> intervals, ref int head, int prev, int next)
    {
        if (prev != None)
        {
            intervals[prev].Next = next;
        }
        else
        {
            head = next;
        }

        if (next != None)
        {
            intervals[next].Previous = prev;
        }
    }
#pragma warning restore CA1517

    /// <summary>
    /// Given the cost and the position that define an interval, update the cost at
    /// position 'i' if it is smaller than the previously computed value.
    /// </summary>
    /// <param name="costs">The ring of the minimum cost found so far for each position. See <see cref="RingSize"/>.</param>
    /// <param name="distArray">The ring of the length of the token that ends at each position with the minimum cost.</param>
    /// <param name="i">The position to update.</param>
    /// <param name="position">The position that generated the interval.</param>
    /// <param name="cost">The cost of the interval.</param>
    private static void UpdateCost(Span<float> costs, Span<ushort> distArray, int i, int position, float cost)
    {
        int k = i - position;
        int ringIndex = i & RingMask;
        if (costs[ringIndex] > cost)
        {
            costs[ringIndex] = cost;
            distArray[ringIndex] = (ushort)(k + 1);
        }
    }
}
