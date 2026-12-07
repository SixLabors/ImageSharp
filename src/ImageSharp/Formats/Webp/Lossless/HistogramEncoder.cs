// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.
#nullable disable

using System.Buffers;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Compression;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// Builds the entropy image of a lossless image. It clusters the tile histograms and maps each tile to a cluster.
/// </summary>
internal static class HistogramEncoder
{
    /// <summary>
    /// Number of partitions for the three dominant (literal, red and blue) symbol costs.
    /// </summary>
    private const int NumPartitions = 4;

    /// <summary>
    /// The size of the bin-hash corresponding to the three dominant costs.
    /// </summary>
    private const int BinSize = NumPartitions * NumPartitions * NumPartitions;

    /// <summary>
    /// Maximum number of histograms allowed in greedy combining algorithm.
    /// </summary>
    private const int MaxHistoGreedy = 100;

    /// <summary>
    /// The trivial symbol value of a histogram that has no single trivial symbol.
    /// </summary>
    private const uint NonTrivialSym = 0xffffffff;

    /// <summary>
    /// The symbol of a tile whose histogram is empty.
    /// </summary>
    private const ushort InvalidHistogramSymbol = ushort.MaxValue;

    /// <summary>
    /// Builds one histogram for each tile, combines similar histograms and maps each tile to its final histogram.
    /// </summary>
    /// <param name="memoryAllocator">The memory allocator.</param>
    /// <param name="xSize">The image width.</param>
    /// <param name="ySize">The image height.</param>
    /// <param name="refs">The backward references of the image.</param>
    /// <param name="quality">The encoding quality, from 0 to 100. A higher quality spends more time on the combination.</param>
    /// <param name="histoBits">The log2 of the tile size.</param>
    /// <param name="cacheBits">The number of color cache bits.</param>
    /// <param name="imageHisto">Receives the final histograms.</param>
    /// <param name="tmpHisto">A scratch histogram.</param>
    /// <param name="histogramSymbols">Receives the final histogram index of each tile.</param>
    public static void GetHistoImageSymbols(
        MemoryAllocator memoryAllocator,
        int xSize,
        int ySize,
        Vp8LBackwardReferences refs,
        uint quality,
        int histoBits,
        int cacheBits,
        Vp8LHistogramSet imageHisto,
        Vp8LHistogram tmpHisto,
        Span<ushort> histogramSymbols)
    {
        int histoXSize = histoBits > 0 ? LosslessUtils.SubSampleSize(xSize, histoBits) : 1;
        int histoYSize = histoBits > 0 ? LosslessUtils.SubSampleSize(ySize, histoBits) : 1;
        int imageHistoRawSize = histoXSize * histoYSize;
        const int entropyCombineNumBins = BinSize;

        using IMemoryOwner<ushort> tmp = memoryAllocator.Allocate<ushort>(imageHistoRawSize * 2, AllocationOptions.Clean);
        Span<ushort> mapTmp = tmp.Slice(0, imageHistoRawSize);
        Span<ushort> clusterMappings = tmp.Slice(imageHistoRawSize, imageHistoRawSize);

        // HistogramBuild counts into these histograms, so they must start at zero.
        using Vp8LHistogramSet origHisto = new(memoryAllocator, imageHistoRawSize, cacheBits, AllocationOptions.Clean, false);

        // Construct the histograms from the backward references.
        HistogramBuild(xSize, histoBits, refs, origHisto);

        // Copies the histograms and computes its bitCost. histogramSymbols is optimized.
        int numUsed = HistogramCopyAndAnalyze(origHisto, imageHisto, histogramSymbols);

        bool entropyCombine = numUsed > entropyCombineNumBins * 2 && quality < 100;
        if (entropyCombine)
        {
            int numClusters = numUsed;
            double combineCostFactor = GetCombineCostFactor(imageHistoRawSize, quality);
            HistogramAnalyzeEntropyBin(imageHisto, mapTmp);

            // Collapse histograms with similar entropy.
            HistogramCombineEntropyBin(
                memoryAllocator,
                imageHisto,
                histogramSymbols,
                clusterMappings,
                tmpHisto,
                mapTmp,
                entropyCombineNumBins,
                combineCostFactor);

            OptimizeHistogramSymbols(clusterMappings, numClusters, mapTmp, histogramSymbols);
        }

        float x = quality / 100F;

        // Cubic ramp between 1 and MaxHistoGreedy:
        int thresholdSize = (int)(1 + (x * x * x * (MaxHistoGreedy - 1)));
        bool doGreedy = HistogramCombineStochastic(memoryAllocator, imageHisto, thresholdSize);
        if (doGreedy)
        {
            RemoveEmptyHistograms(imageHisto);

            // The merge needs one cluster entry for each histogram. mapTmp is free after the entropy bin step, and it has one entry for
            // each tile histogram, so it has room for each histogram of the set. The merge sets each merged histogram to null, so the
            // cluster numbers are not used.
            HistogramCostOperator costOperator = new(imageHisto);
            _ = HistogramPairMerger.MergeBestPairs(memoryAllocator, ref costOperator, mapTmp[..imageHisto.Count]);
        }

        // Find the optimal map from original histograms to the final ones.
        RemoveEmptyHistograms(imageHisto);
        HistogramRemap(origHisto, imageHisto, histogramSymbols);
    }

    /// <summary>
    /// Removes the null histograms from the set. The remaining histograms keep their order.
    /// </summary>
    /// <param name="histograms">The histograms.</param>
    private static void RemoveEmptyHistograms(Vp8LHistogramSet histograms)
    {
        for (int i = histograms.Count - 1; i >= 0; i--)
        {
            if (histograms[i] == null)
            {
                histograms.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// Construct the histograms from the backward references.
    /// </summary>
    /// <param name="xSize">The image width in pixels.</param>
    /// <param name="histoBits">The base-2 logarithm of the tile width and height in pixels.</param>
    /// <param name="backwardRefs">The backward references of the image, in pixel order.</param>
    /// <param name="histograms">Receives the counts. The set holds one histogram for each tile, in row-major tile order.</param>
    private static void HistogramBuild(
        int xSize,
        int histoBits,
        Vp8LBackwardReferences backwardRefs,
        Vp8LHistogramSet histograms)
    {
        int x = 0, y = 0;
        int histoXSize = LosslessUtils.SubSampleSize(xSize, histoBits);

        // Each token goes to the histogram of its tile. The tile changes only every few tokens, so get the memory of a histogram only
        // when the tile changes, not once for each token.
        int histogramIndex = -1;
        Span<uint> histogram = default;
        int blockCount = backwardRefs.BlockCount;
        for (int block = 0; block < blockCount; block++)
        {
            foreach (PixelOrCopy v in backwardRefs.GetBlock(block))
            {
                int ix = ((y >> histoBits) * histoXSize) + (x >> histoBits);
                if (ix != histogramIndex)
                {
                    histogram = histograms.GetHistogramMemory(ix);
                    histogramIndex = ix;
                }

                Vp8LHistogram.AddToken(histogram, in v, false, 0);
                x += v.Len;
                while (x >= xSize)
                {
                    x -= xSize;
                    y++;
                }
            }
        }
    }

    /// <summary>
    /// Partition histograms to different entropy bins for three dominant (literal,
    /// red and blue) symbol costs and compute the histogram aggregate bitCost.
    /// </summary>
    /// <param name="histograms">The histograms to partition. The method skips null entries.</param>
    /// <param name="binMap">Receives the entropy bin index of each histogram, at the index of the histogram.</param>
    private static void HistogramAnalyzeEntropyBin(Vp8LHistogramSet histograms, Span<ushort> binMap)
    {
        int histoSize = histograms.Count;
        DominantCostRange costRange = new();

        // Analyze the dominant (literal, red and blue) entropy costs.
        for (int i = 0; i < histoSize; i++)
        {
            if (histograms[i] == null)
            {
                continue;
            }

            costRange.UpdateDominantCostRange(histograms[i]);
        }

        // bin-hash histograms on three of the dominant (literal, red and blue)
        // symbol costs and store the resulting bin_id for each histogram.
        for (int i = 0; i < histoSize; i++)
        {
            if (histograms[i] == null)
            {
                continue;
            }

            binMap[i] = (ushort)costRange.GetHistoBinIndex(histograms[i], NumPartitions);
        }
    }

    /// <summary>
    /// Computes the cost of each original histogram and copies the used histograms to the destination set.
    /// An empty histogram is set to null in both sets and its tile gets <see cref="InvalidHistogramSymbol"/>.
    /// The other tiles get consecutive cluster indices.
    /// </summary>
    /// <param name="origHistograms">The original tile histograms.</param>
    /// <param name="histograms">Receives the copies of the used histograms.</param>
    /// <param name="histogramSymbols">Receives the cluster index of each tile.</param>
    /// <returns>The number of used histograms.</returns>
    private static int HistogramCopyAndAnalyze(
        Vp8LHistogramSet origHistograms,
        Vp8LHistogramSet histograms,
        Span<ushort> histogramSymbols)
    {
        for (int clusterId = 0, i = 0; i < origHistograms.Count; i++)
        {
            Vp8LHistogram origHistogram = origHistograms[i];
            origHistogram.UpdateHistogramCost();

            // Skip the histogram if it is completely empty, which can happen for tiles with no information (when they are skipped because of LZ77).
            if (!origHistogram.IsUsed(0) && !origHistogram.IsUsed(1) && !origHistogram.IsUsed(2) && !origHistogram.IsUsed(3) && !origHistogram.IsUsed(4))
            {
                origHistograms[i] = null;
                histograms[i] = null;
                histogramSymbols[i] = InvalidHistogramSymbol;
            }
            else
            {
                origHistogram.CopyTo(histograms[i]);
                histogramSymbols[i] = (ushort)clusterId++;
            }
        }

        int numUsed = 0;
        foreach (ushort h in histogramSymbols)
        {
            if (h != InvalidHistogramSymbol)
            {
                numUsed++;
            }
        }

        return numUsed;
    }

    /// <summary>
    /// Merges each histogram into the first histogram of its entropy bin when the merge saves enough bits.
    /// A merged histogram is removed from the set, and its cluster maps to the cluster of the first histogram.
    /// </summary>
    /// <param name="memoryAllocator">The memory allocator.</param>
    /// <param name="histograms">The histograms.</param>
    /// <param name="clusters">The cluster index of each histogram.</param>
    /// <param name="clusterMappings">Receives the cluster that each cluster merges into.</param>
    /// <param name="curCombo">A scratch histogram for the merge result.</param>
    /// <param name="binMap">The entropy bin of each histogram.</param>
    /// <param name="numBins">The number of entropy bins.</param>
    /// <param name="combineCostFactor">The share of the histogram cost that a merge must save.</param>
    private static void HistogramCombineEntropyBin(
        MemoryAllocator memoryAllocator,
        Vp8LHistogramSet histograms,
        ReadOnlySpan<ushort> clusters,
        Span<ushort> clusterMappings,
        Vp8LHistogram curCombo,
        ReadOnlySpan<ushort> binMap,
        int numBins,
        double combineCostFactor)
    {
        // BinSize is 64. The loop below sets each entry that a bin index reads.
        InlineArray64<HistogramBinInfo> binInfoStorage = default;
        Span<HistogramBinInfo> binInfo = binInfoStorage;
        for (int idx = 0; idx < numBins; idx++)
        {
            binInfo[idx].First = -1;
            binInfo[idx].NumCombineFailures = 0;
        }

        // By default, a cluster matches itself.
        for (int idx = 0; idx < histograms.Count; idx++)
        {
            clusterMappings[idx] = (ushort)idx;
        }

        // Each histogram is merged at most once, so the list holds at most one index for each histogram.
        // No clear: only the first indicesToRemoveCount entries are read, and each of them is written first.
        using IMemoryOwner<int> indicesToRemoveBuffer = memoryAllocator.Allocate<int>(histograms.Count);
        Span<int> indicesToRemove = indicesToRemoveBuffer.GetSpan();
        int indicesToRemoveCount = 0;
        for (int idx = 0; idx < histograms.Count; idx++)
        {
            if (histograms[idx] == null)
            {
                continue;
            }

            int binId = binMap[idx];
            int first = binInfo[binId].First;
            if (first == -1)
            {
                binInfo[binId].First = (short)idx;
            }
            else
            {
                // Try to merge #idx into #first (both share the same binId)
                double bitCost = histograms[idx].BitCost;
                double bitCostThresh = -bitCost * combineCostFactor;
                double currCostDiff = histograms[first].AddEval(histograms[idx], bitCostThresh, curCombo);

                if (currCostDiff < bitCostThresh)
                {
                    // Try to merge two histograms only if the combo is a trivial one or
                    // the two candidate histograms are already non-trivial.
                    // For some images, 'tryCombine' turns out to be false for a lot of
                    // histogram pairs. In that case, we fallback to combining
                    // histograms as usual to avoid increasing the header size.
                    bool tryCombine = curCombo.TrivialSymbol != NonTrivialSym
                        || (histograms[idx].TrivialSymbol == NonTrivialSym && histograms[first].TrivialSymbol == NonTrivialSym);

                    const int maxCombineFailures = 32;
                    if (tryCombine || binInfo[binId].NumCombineFailures >= maxCombineFailures)
                    {
                        // Move the (better) merged histogram to its final slot.
                        (histograms[first], curCombo) = (curCombo, histograms[first]);

                        histograms[idx] = null;
                        indicesToRemove[indicesToRemoveCount++] = idx;
                        clusterMappings[clusters[idx]] = clusters[first];
                    }
                    else
                    {
                        binInfo[binId].NumCombineFailures++;
                    }
                }
            }
        }

        // The indices increase, so a removal from the end does not move the histograms that are still to be removed.
        for (int i = indicesToRemoveCount - 1; i >= 0; i--)
        {
            histograms.RemoveAt(indicesToRemove[i]);
        }
    }

    /// <summary>
    /// Given a Histogram set, the mapping of clusters 'clusterMapping' and the
    /// current assignment of the cells in 'symbols', merge the clusters and assign the smallest possible clusters values.
    /// </summary>
    /// <param name="clusterMappings">The cluster that each cluster merged into. The method replaces each entry with the root cluster of its chain.</param>
    /// <param name="numClusters">The number of entries in <paramref name="clusterMappings"/> to resolve.</param>
    /// <param name="clusterMappingsTmp">The scratch map from a root cluster to its new cluster value. The method clears it before use.</param>
    /// <param name="symbols">
    /// The cluster of each tile. Receives the new cluster value of each tile. Tiles with <see cref="InvalidHistogramSymbol"/> stay unchanged.
    /// </param>
    private static void OptimizeHistogramSymbols(Span<ushort> clusterMappings, int numClusters, Span<ushort> clusterMappingsTmp, Span<ushort> symbols)
    {
        bool doContinue = true;

        // First, assign the lowest cluster to each pixel.
        while (doContinue)
        {
            doContinue = false;
            for (int i = 0; i < numClusters; i++)
            {
                int k = clusterMappings[i];
                while (k != clusterMappings[k])
                {
                    clusterMappings[k] = clusterMappings[clusterMappings[k]];
                    k = clusterMappings[k];
                }

                if (k != clusterMappings[i])
                {
                    doContinue = true;
                    clusterMappings[i] = (ushort)k;
                }
            }
        }

        // Create a mapping from a cluster id to its minimal version.
        int clusterMax = 0;
        clusterMappingsTmp.Clear();

        // Re-map the ids.
        for (int i = 0; i < symbols.Length; i++)
        {
            if (symbols[i] == InvalidHistogramSymbol)
            {
                continue;
            }

            int cluster = clusterMappings[symbols[i]];
            if (cluster > 0 && clusterMappingsTmp[cluster] == 0)
            {
                clusterMax++;
                clusterMappingsTmp[cluster] = (ushort)clusterMax;
            }

            symbols[i] = clusterMappingsTmp[cluster];
        }
    }

    /// <summary>
    /// Perform histogram aggregation using a stochastic approach.
    /// </summary>
    /// <param name="memoryAllocator">The memory allocator.</param>
    /// <param name="histograms">The histograms to combine. The method merges pairs and sets each merged-away histogram to null.</param>
    /// <param name="minClusterSize">The number of used histograms at which the method stops combining.</param>
    /// <returns>true if a greedy approach needs to be performed afterwards, false otherwise.</returns>
    private static bool HistogramCombineStochastic(MemoryAllocator memoryAllocator, Vp8LHistogramSet histograms, int minClusterSize)
    {
        uint seed = 1;
        int triesWithNoSuccess = 0;
        int numUsed = CountUsed(histograms);
        int outerIters = numUsed;
        int numTriesNoSuccess = (int)((uint)outerIters / 2);

        if (numUsed < minClusterSize)
        {
            return true;
        }

        // Priority list of histogram pairs. Its size impacts the quality of the compression and the speed:
        // the smaller the faster but the worse for the compression.
        // The list is a slice of a 10 entry inline array, so its length is the maximum size.
        const int maxSize = 9;
        InlineArray10<HistogramPair> histoPriorityListStorage = default;
        Span<HistogramPair> histoPriorityList = ((Span<HistogramPair>)histoPriorityListStorage)[..maxSize];
        int histoPriorityListSize = 0;

        HistogramCostOperator costOperator = new(histograms);

        // Fill the initial mapping. The mapping holds the index of each used histogram, in increasing order.
        // No clear: only the first numUsed entries are read, and the loop below writes each of them first.
        using IMemoryOwner<int> mappingsBuffer = memoryAllocator.Allocate<int>(histograms.Count);
        Span<int> mappings = mappingsBuffer.GetSpan();
        for (int j = 0, i = 0; i < histograms.Count; i++)
        {
            if (histograms[i] == null)
            {
                continue;
            }

            mappings[j++] = i;
        }

        // Collapse similar histograms.
        for (int i = 0; i < outerIters && numUsed >= minClusterSize && ++triesWithNoSuccess < numTriesNoSuccess; i++)
        {
            double bestCost = histoPriorityListSize == 0 ? 0D : histoPriorityList[0].CostDifference;
            int numTries = (int)((uint)numUsed / 2);
            uint randRange = (uint)((numUsed - 1) * numUsed);

            // Pick random samples.
            for (int j = 0; numUsed >= 2 && j < numTries; j++)
            {
                // Choose two different histograms at random and try to combine them.
                uint tmp = MyRand(ref seed) % randRange;
                int idx1 = (int)(tmp / (numUsed - 1));
                int idx2 = (int)(tmp % (numUsed - 1));
                if (idx2 >= idx1)
                {
                    idx2++;
                }

                idx1 = mappings[idx1];
                idx2 = mappings[idx2];

                // Calculate cost reduction on combination.
                double currCost = HistogramPairMerger.AddPair(ref costOperator, histoPriorityList, ref histoPriorityListSize, idx1, idx2, bestCost);

                // Found a better pair?
                if (currCost < 0)
                {
                    bestCost = currCost;

                    if (histoPriorityListSize == maxSize)
                    {
                        break;
                    }
                }
            }

            if (histoPriorityListSize == 0)
            {
                continue;
            }

            // Get the best histograms.
            int bestIdx1 = histoPriorityList[0].Index1;
            int bestIdx2 = histoPriorityList[0].Index2;

            int mappingIndex = mappings[..numUsed].IndexOf(bestIdx2);
            Span<int> src = mappings.Slice(mappingIndex + 1, numUsed - mappingIndex - 1);
            Span<int> dst = mappings[mappingIndex..];
            src.CopyTo(dst);

            // Merge the histograms and remove bestIdx2 from the list.
            costOperator.Merge(bestIdx1, bestIdx2, histoPriorityList[0].MergedCost);
            numUsed--;

            for (int j = 0; j < histoPriorityListSize;)
            {
                // The pair is updated in place in the list.
                ref HistogramPair p = ref histoPriorityList[j];
                bool isIdx1Best = p.Index1 == bestIdx1 || p.Index1 == bestIdx2;
                bool isIdx2Best = p.Index2 == bestIdx1 || p.Index2 == bestIdx2;
                bool doEval = false;

                // The front pair could have been duplicated by a random pick so
                // check for it all the time nevertheless.
                if (isIdx1Best && isIdx2Best)
                {
                    // Replace the pair with the last one and shrink the list.
                    p = histoPriorityList[--histoPriorityListSize];
                    continue;
                }

                // Any pair containing one of the two best indices should only refer to
                // bestIdx1. Its cost should also be updated.
                if (isIdx1Best)
                {
                    p.Index1 = bestIdx1;
                    doEval = true;
                }
                else if (isIdx2Best)
                {
                    p.Index2 = bestIdx1;
                    doEval = true;
                }

                // Make sure the index order is respected.
                if (p.Index1 > p.Index2)
                {
                    (p.Index1, p.Index2) = (p.Index2, p.Index1);
                }

                if (doEval)
                {
                    // Re-evaluate the cost of an updated pair.
                    HistogramPairMerger.UpdatePair(ref costOperator, ref p, 0D);

                    if (p.CostDifference >= 0D)
                    {
                        p = histoPriorityList[--histoPriorityListSize];
                        continue;
                    }
                }

                HistogramPairMerger.UpdateHead(histoPriorityList, j);
                j++;
            }

            triesWithNoSuccess = 0;
        }

        return numUsed <= minClusterSize;
    }

    /// <summary>
    /// Counts the histograms of the set that are in use. The merge steps set a merged histogram to null.
    /// </summary>
    /// <param name="histograms">The histograms.</param>
    /// <returns>The number of histograms that are not null.</returns>
    private static int CountUsed(Vp8LHistogramSet histograms)
    {
        int used = 0;
        for (int i = 0; i < histograms.Count; i++)
        {
            if (histograms[i] != null)
            {
                used++;
            }
        }

        return used;
    }

    /// <summary>
    /// Maps each original histogram to the output histogram that adds the fewest bits. Then it rebuilds each output histogram
    /// as the sum of the original histograms mapped to it.
    /// </summary>
    /// <param name="input">The original tile histograms. Empty tiles are null.</param>
    /// <param name="output">The final histograms. The set must have no null histograms.</param>
    /// <param name="symbols">Receives the output histogram index of each tile. An empty tile gets the index of the previous tile.</param>
    private static void HistogramRemap(
        Vp8LHistogramSet input,
        Vp8LHistogramSet output,
        Span<ushort> symbols)
    {
        int inSize = input.Count;
        int outSize = output.Count;
        if (outSize > 1)
        {
            for (int i = 0; i < inSize; i++)
            {
                if (input[i] == null)
                {
                    // Arbitrarily set to the previous value if unused to help future LZ77.
                    symbols[i] = symbols[i - 1];
                    continue;
                }

                int bestOut = 0;
                double bestBits = double.MaxValue;
                for (int k = 0; k < outSize; k++)
                {
                    double curBits = output[k].AddThresh(input[i], bestBits);
                    if (k == 0 || curBits < bestBits)
                    {
                        bestBits = curBits;
                        bestOut = k;
                    }
                }

                symbols[i] = (ushort)bestOut;
            }
        }
        else
        {
            for (int i = 0; i < inSize; i++)
            {
                symbols[i] = 0;
            }
        }

        // Recompute each output.
        int paletteCodeBits = output[0].PaletteCodeBits;
        for (int i = 0; i < outSize; i++)
        {
            output[i].Clear();
            output[i].PaletteCodeBits = paletteCodeBits;
        }

        for (int i = 0; i < inSize; i++)
        {
            if (input[i] == null)
            {
                continue;
            }

            int idx = symbols[i];
            input[i].Add(output[idx], output[idx]);
        }
    }

    /// <summary>
    /// Gets the share of the histogram cost that an entropy bin merge must save.
    /// Below quality 90, the factor gets smaller for many histograms and for low quality, so fewer merges occur.
    /// </summary>
    /// <param name="histoSize">The number of tile histograms.</param>
    /// <param name="quality">The encoding quality, from 0 to 100.</param>
    /// <returns>The cost factor.</returns>
    private static double GetCombineCostFactor(int histoSize, uint quality)
    {
        double combineCostFactor = 0.16d;
        if (quality < 90)
        {
            if (histoSize > 256)
            {
                combineCostFactor /= 2.0d;
            }

            if (histoSize > 512)
            {
                combineCostFactor /= 2.0d;
            }

            if (histoSize > 1024)
            {
                combineCostFactor /= 2.0d;
            }

            if (quality <= 50)
            {
                combineCostFactor /= 2.0d;
            }
        }

        return combineCostFactor;
    }

    /// <summary>
    /// Gets the next value of a deterministic pseudo-random sequence.
    /// </summary>
    /// <remarks>
    /// The generator is a Lehmer generator with the multiplier 48271 and the modulus 2^31 - 1.
    /// </remarks>
    /// <param name="seed">The generator state. On return, the next state.</param>
    /// <returns>The next value, from 1 to 2^31 - 2 for a seed in the same range.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static uint MyRand(ref uint seed)
    {
        seed = (uint)(((ulong)seed * 48271u) % 2147483647u);
        return seed;
    }

    /// <summary>
    /// Gives the bit costs of the histograms of a set to <see cref="HistogramPairMerger"/>, and merges two histograms of the set.
    /// </summary>
    /// <remarks>
    /// The cost of a histogram is its <see cref="Vp8LHistogram.BitCost"/>. A merge sets the merged-away histogram to null, as the other
    /// combine steps do, so the later steps skip it.
    /// </remarks>
    private readonly struct HistogramCostOperator : IHistogramCostOperator
    {
        /// <summary>
        /// The histograms that the merge reads and changes.
        /// </summary>
        private readonly Vp8LHistogramSet histograms;

        /// <summary>
        /// Initializes a new instance of the <see cref="HistogramCostOperator"/> struct.
        /// </summary>
        /// <param name="histograms">The histograms to merge. The merge reads and changes the histograms of this set.</param>
        public HistogramCostOperator(Vp8LHistogramSet histograms) => this.histograms = histograms;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.ShortMethod)]
        public double GetCost(int index) => this.histograms[index].BitCost;

        /// <inheritdoc/>
        public double GetMergedCost(int index1, int index2, double costThreshold)
        {
            // The estimate does not compute the sum. It stops when the cost is more than the threshold, and then the cost is a partial
            // cost above the threshold, as the contract allows.
            this.histograms[index1].GetCombinedHistogramEntropy(this.histograms[index2], costThreshold, 0D, out double cost);
            return cost;
        }

        /// <inheritdoc/>
        public void Merge(int index1, int index2, double mergedCost)
        {
            Vp8LHistogram histogram1 = this.histograms[index1];
            this.histograms[index2].Add(histogram1, histogram1);
            histogram1.BitCost = mergedCost;
            this.histograms[index2] = null;
        }
    }
}
