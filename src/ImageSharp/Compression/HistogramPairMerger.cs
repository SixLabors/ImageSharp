// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Compression;

/// <summary>
/// Clusters histograms by pair merges. Each step merges the pair of histograms whose merge saves the most bits. The WebP lossless and the
/// JPEG XL encoders share it. Each encoder gives its histogram cost through an <see cref="IHistogramCostOperator"/>.
/// </summary>
/// <remarks>
/// The pairs are in a priority list. The list keeps only one rule: the pair at index 0 has the smallest cost difference. Each added pair is
/// compared with the head and takes its place when it is better. Each removal pass compares each pair that stays with the head. Thus the
/// head is always the best pair, without the cost of a sorted list. When two pairs have the same cost difference, the pair that reached the
/// head first stays at the head.
/// </remarks>
internal static class HistogramPairMerger
{
    /// <summary>
    /// Merges histogram pairs, best pair first, while a merge reduces the total cost. Then it gets the cluster of each histogram.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A merge keeps the histogram with the smaller index. Thus the first histogram of each cluster, in index order, holds the counts and the
    /// cost of the whole cluster. The method does not use the other histograms again.
    /// </para>
    /// <para>
    /// The method computes the merged cost of each pair at the start, and of each new pair after a merge. The pair list holds up to
    /// count * (count - 1) / 2 pairs. Thus the method is for small histogram sets.
    /// </para>
    /// </remarks>
    /// <typeparam name="TOperator">The histogram cost operator.</typeparam>
    /// <param name="memoryAllocator">The memory allocator for the pair list.</param>
    /// <param name="histograms">The histograms and their costs.</param>
    /// <param name="clusters">
    /// Receives the cluster of each histogram. The length is the number of histograms. The clusters are numbered from 0, in the index order
    /// of the first histogram of each cluster.
    /// </param>
    /// <returns>The number of clusters.</returns>
    public static int MergeBestPairs<TOperator>(MemoryAllocator memoryAllocator, ref TOperator histograms, scoped Span<ushort> clusters)
        where TOperator : struct, IHistogramCostOperator, allows ref struct
    {
        int count = clusters.Length;

        // Each histogram starts as its own cluster. A merged histogram gets the index of the histogram that it merges into. Thus a histogram
        // is in use while its entry is its own index.
        for (int i = 0; i < count; i++)
        {
            clusters[i] = (ushort)i;
        }

        // The list holds each pair of histograms in use at most once. A merge removes each pair that holds one of the two histograms
        // before it adds the pairs of the merged histogram. Thus the list never holds more than count * (count - 1) / 2 pairs, and
        // AddPair never finds the list full.
        // No clear: only the first pairCount pairs are read, and each of them is written first.
        using IMemoryOwner<HistogramPair> pairBuffer = memoryAllocator.Allocate<HistogramPair>(count * (count - 1) / 2);
        Span<HistogramPair> pairs = pairBuffer.GetSpan();
        int pairCount = 0;

        for (int i = 0; i < count; i++)
        {
            for (int j = i + 1; j < count; j++)
            {
                AddPair(ref histograms, pairs, ref pairCount, i, j, 0D);
            }
        }

        while (pairCount > 0)
        {
            int index1 = pairs[0].Index1;
            int index2 = pairs[0].Index2;
            histograms.Merge(index1, index2, pairs[0].MergedCost);
            clusters[index2] = (ushort)index1;

            // Remove the pairs that hold one of the two merged histograms. Their costs are out of date. Each pair that stays is compared
            // with the head, so the best pair is at the head again after the pass.
            for (int i = 0; i < pairCount;)
            {
                ref HistogramPair pair = ref pairs[i];
                if (pair.Index1 == index1 || pair.Index2 == index1 || pair.Index1 == index2 || pair.Index2 == index2)
                {
                    // Move the last pair to this place and shrink the list. The loop then checks the moved pair.
                    pair = pairs[--pairCount];
                }
                else
                {
                    UpdateHead(pairs, i);
                    i++;
                }
            }

            // Add the pairs of the merged histogram and each other histogram in use.
            for (int i = 0; i < count; i++)
            {
                if (i == index1 || clusters[i] != i)
                {
                    continue;
                }

                AddPair(ref histograms, pairs, ref pairCount, index1, i, 0D);
            }
        }

        // Each merged histogram points to a histogram with a smaller index. Thus one pass in index order resolves each chain: when the pass
        // gets to a histogram, the entry of the histogram that it points to already holds the final cluster number.
        int clusterCount = 0;
        for (int i = 0; i < count; i++)
        {
            int target = clusters[i];
            clusters[i] = target == i ? (ushort)clusterCount++ : clusters[target];
        }

        return clusterCount;
    }

    /// <summary>
    /// Adds the pair of two histograms to the priority list when its cost difference is less than a threshold.
    /// </summary>
    /// <typeparam name="TOperator">The histogram cost operator.</typeparam>
    /// <param name="histograms">The histograms and their costs.</param>
    /// <param name="pairs">The priority list. Its length is the maximum number of pairs.</param>
    /// <param name="pairCount">The number of pairs in the list. The method adds one when it adds the pair.</param>
    /// <param name="index1">The index of one histogram.</param>
    /// <param name="index2">The index of the other histogram.</param>
    /// <param name="threshold">The cost difference that the pair must be less than. It is 0 or a negative cost difference.</param>
    /// <returns>The cost difference of the added pair, or 0 when the method does not add the pair.</returns>
    public static double AddPair<TOperator>(
        ref TOperator histograms,
        scoped Span<HistogramPair> pairs,
        scoped ref int pairCount,
        int index1,
        int index2,
        double threshold)
        where TOperator : struct, IHistogramCostOperator, allows ref struct
    {
        if (pairCount == pairs.Length)
        {
            return 0D;
        }

        if (index1 > index2)
        {
            (index1, index2) = (index2, index1);
        }

        HistogramPair pair = default;
        pair.Index1 = index1;
        pair.Index2 = index2;
        UpdatePair(ref histograms, ref pair, threshold);

        // Do not keep a pair that does not reduce the cost by more than the threshold.
        if (pair.CostDifference >= threshold)
        {
            return 0D;
        }

        pairs[pairCount] = pair;
        UpdateHead(pairs, pairCount);
        pairCount++;

        return pair.CostDifference;
    }

    /// <summary>
    /// Computes the merged cost and the cost difference of a pair. Call it when one histogram of the pair has changed.
    /// </summary>
    /// <typeparam name="TOperator">The histogram cost operator.</typeparam>
    /// <param name="histograms">The histograms and their costs.</param>
    /// <param name="pair">The pair. Receives the merged cost and the cost difference.</param>
    /// <param name="threshold">
    /// The cost difference above which the pair is of no use. The cost estimate can stop when the difference is more than this value.
    /// </param>
    public static void UpdatePair<TOperator>(ref TOperator histograms, scoped ref HistogramPair pair, double threshold)
        where TOperator : struct, IHistogramCostOperator, allows ref struct
    {
        double sumCost = histograms.GetCost(pair.Index1) + histograms.GetCost(pair.Index2);
        pair.MergedCost = histograms.GetMergedCost(pair.Index1, pair.Index2, sumCost + threshold);
        pair.CostDifference = pair.MergedCost - sumCost;
    }

    /// <summary>
    /// Moves a pair to the head of the priority list when its cost difference is less than the cost difference of the head.
    /// The two pairs change places.
    /// </summary>
    /// <param name="pairs">The priority list.</param>
    /// <param name="index">The index of the pair to compare with the head.</param>
    public static void UpdateHead(Span<HistogramPair> pairs, int index)
    {
        if (pairs[index].CostDifference < pairs[0].CostDifference)
        {
            (pairs[index], pairs[0]) = (pairs[0], pairs[index]);
        }
    }
}
