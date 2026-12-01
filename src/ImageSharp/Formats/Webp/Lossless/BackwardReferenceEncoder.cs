// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// Computes the lossless backward references (literals, color cache indices and copies) of an image.
/// </summary>
internal static class BackwardReferenceEncoder
{
    /// <summary>
    /// Maximum bit length.
    /// </summary>
    public const int MaxLengthBits = 12;

    /// <summary>
    /// The start value of an entropy search. It is larger than any real entropy.
    /// </summary>
    private const float MaxEntropy = 1e30f;

    /// <summary>
    /// The number of the smallest plane codes that the box LZ77 search uses as window offsets.
    /// </summary>
    private const int WindowOffsetsSizeMax = 32;

    /// <summary>
    /// We want the max value to be attainable and stored in MaxLengthBits bits.
    /// </summary>
    public const int MaxLength = (1 << MaxLengthBits) - 1;

    /// <summary>
    /// Minimum number of pixels for which it is cheaper to encode a
    /// distance + length instead of each pixel as a literal.
    /// </summary>
    private const int MinLength = 4;

    /// <summary>
    /// Finds the best backward references with a color cache and, when <paramref name="doNotCache"/> is set, also the best backward references
    /// without a color cache.
    /// </summary>
    /// <remarks>
    /// Each LZ77 type in <paramref name="lz77TypesToTry"/> gives references without a cache. When <paramref name="doNotCache"/> is set, their cost
    /// is compared first. Then the best cache size is found and the references get the cache codes. The best result of each case is kept. For
    /// quality 25 and up, the trace-backwards search then tries to improve the LZ77 results.
    /// The method swaps the slots of <paramref name="refs"/>, so the caller reads the results from the slots after the call.
    /// </remarks>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="bgra">The image pixels, at their flat positions.</param>
    /// <param name="quality">The encoding quality, from 0 to 100.</param>
    /// <param name="lz77TypesToTry">The <see cref="Vp8LLz77Type"/> flags of the LZ77 types to try.</param>
    /// <param name="cacheBitsMax">The maximum number of color cache bits. 0 disables the color cache.</param>
    /// <param name="doNotCache">Whether to also find the best references without a color cache.</param>
    /// <param name="memoryAllocator">The memory allocator.</param>
    /// <param name="hashChain">The hash chain of the image.</param>
    /// <param name="refs">
    /// The reference buffers. Slot 0 gets the best references with a color cache. When <paramref name="doNotCache"/> is set, slot 1 gets the best
    /// references without a color cache, and slot 2 is the working buffer. Else slot 1 is the working buffer.
    /// </param>
    /// <param name="cacheBitsBest">The number of color cache bits of the references in slot 0. 0 means no color cache.</param>
    public static void GetBackwardReferences(
        int width,
        int height,
        Buffer2D<uint> bgra,
        uint quality,
        int lz77TypesToTry,
        int cacheBitsMax,
        bool doNotCache,
        MemoryAllocator memoryAllocator,
        Vp8LHashChain hashChain,
        Span<Vp8LBackwardReferences> refs,
        out int cacheBitsBest)
    {
        // Index 0 of the best values is for a color cache, index 1 for no color cache.
        int tmpIndex = doNotCache ? 2 : 1;
        int lz77TypeBestCache = 0;
        int lz77TypeBestNoCache = 0;
        double bitCostBestCache = double.MaxValue;
        double bitCostBestNoCache = double.MaxValue;
        cacheBitsBest = 0;

        // The box hash chain is for the box LZ77 type only, which runs at most one time.
        using Vp8LHashChain? hashChainBox = (lz77TypesToTry & (int)Vp8LLz77Type.Lz77Box) != 0 ? new Vp8LHashChain(memoryAllocator, width, height) : null;

        for (int lz77Type = 1; lz77TypesToTry > 0; lz77TypesToTry &= ~lz77Type, lz77Type <<= 1)
        {
            if ((lz77TypesToTry & lz77Type) == 0)
            {
                continue;
            }

            Vp8LBackwardReferences tmp = refs[tmpIndex];
            switch ((Vp8LLz77Type)lz77Type)
            {
                case Vp8LLz77Type.Lz77Rle:
                    BackwardReferencesRle(width, height, memoryAllocator, bgra, 0, tmp);
                    break;
                case Vp8LLz77Type.Lz77Standard:
                    // Compute LZ77 with no cache (0 bits), as the ideal LZ77 with a color cache is not that different in practice.
                    BackwardReferencesLz77(width, height, memoryAllocator, bgra, 0, hashChain, tmp);
                    break;
                case Vp8LLz77Type.Lz77Box:
                    BackwardReferencesLz77Box(width, height, bgra, 0, memoryAllocator, hashChain, hashChainBox!, tmp);
                    break;
            }

            // The case without a color cache comes first: the color cache step below changes the working references.
            double bitCostNoCache = 0;
            if (doNotCache)
            {
                using OwnedVp8LHistogram histo = OwnedVp8LHistogram.Create(memoryAllocator, tmp, 0);
                bitCostNoCache = histo.EstimateBits();
                if (bitCostNoCache < bitCostBestNoCache)
                {
                    // A copy, not a swap: the color cache step below must start from these references.
                    tmp.CopyTo(refs[1]);
                    bitCostBestNoCache = bitCostNoCache;
                    lz77TypeBestNoCache = lz77Type;
                }
            }

            // Next, try with a color cache and update the references.
            int cacheBits = CalculateBestCacheSize(memoryAllocator, bgra, quality, tmp, cacheBitsMax);
            if (cacheBits > 0)
            {
                BackwardRefsWithLocalCache(memoryAllocator, bgra, cacheBits, tmp);
            }

            double bitCost;
            if (doNotCache && cacheBits == 0)
            {
                // The references did not change, so the cost of the case without a color cache applies.
                bitCost = bitCostNoCache;
            }
            else
            {
                using OwnedVp8LHistogram histo = OwnedVp8LHistogram.Create(memoryAllocator, tmp, cacheBits);
                bitCost = histo.EstimateBits();
            }

            if (bitCost < bitCostBestCache)
            {
                (refs[0], refs[tmpIndex]) = (refs[tmpIndex], refs[0]);
                bitCostBestCache = bitCost;
                lz77TypeBestCache = lz77Type;
                cacheBitsBest = cacheBits;
            }
        }

        // Improve on simple LZ77 but only for high quality (TraceBackwards is costly). The case without a color cache comes first, as above.
        for (int i = doNotCache ? 1 : 0; i >= 0; i--)
        {
            int lz77TypeBest = i == 1 ? lz77TypeBestNoCache : lz77TypeBestCache;
            double bitCostBest = i == 1 ? bitCostBestNoCache : bitCostBestCache;
            if ((lz77TypeBest == (int)Vp8LLz77Type.Lz77Standard || lz77TypeBest == (int)Vp8LLz77Type.Lz77Box) && quality >= 25)
            {
                Vp8LHashChain hashChainTmp = lz77TypeBest == (int)Vp8LLz77Type.Lz77Standard ? hashChain : hashChainBox!;
                int cacheBits = i == 1 ? 0 : cacheBitsBest;
                BackwardReferencesTraceBackwards(width, height, memoryAllocator, bgra, cacheBits, hashChainTmp, refs[i], refs[tmpIndex]);
                using OwnedVp8LHistogram histo = OwnedVp8LHistogram.Create(memoryAllocator, refs[tmpIndex], cacheBits);
                double bitCostTrace = histo.EstimateBits();
                if (bitCostTrace < bitCostBest)
                {
                    (refs[i], refs[tmpIndex]) = (refs[tmpIndex], refs[i]);
                }
            }

            BackwardReferences2DLocality(width, refs[i]);

            if (i == 1 && lz77TypeBestCache == lz77TypeBestNoCache && cacheBitsBest == 0)
            {
                // The best case with a color cache uses no cache and the same LZ77 type, so both results are the same.
                refs[1].CopyTo(refs[0]);
                break;
            }
        }
    }

    /// <summary>
    /// Finds the number of color cache bits that gives the smallest entropy for the references.
    /// A quality of 25 or less disables the color cache.
    /// </summary>
    /// <param name="memoryAllocator">The memory allocator.</param>
    /// <param name="bgra">The image pixels, at their flat positions.</param>
    /// <param name="quality">The encoding quality, from 0 to 100.</param>
    /// <param name="refs">The backward references without a color cache.</param>
    /// <param name="bestCacheBits">The maximum number of cache bits. 0 disables the color cache.</param>
    /// <returns>The best number of cache bits, from 0 to <paramref name="bestCacheBits"/>.</returns>
    private static int CalculateBestCacheSize(
        MemoryAllocator memoryAllocator,
        Buffer2D<uint> bgra,
        uint quality,
        Vp8LBackwardReferences refs,
        int bestCacheBits)
    {
        int cacheBitsMax = quality <= 25 ? 0 : bestCacheBits;
        if (cacheBitsMax == 0)
        {
            // Local color cache is disabled.
            return 0;
        }

        double entropyMin = MaxEntropy;
        int pos = 0;

        // Each histogram has the size for cacheBitsMax, which is the largest cache size of the search.
        // The histograms count the literals directly, so they must start at zero.
        // The set has at most 12 histograms, so one buffer holds it.
        using Vp8LHistogramSet histos = new(memoryAllocator, cacheBitsMax + 1, cacheBitsMax, AllocationOptions.Clean, true);
        for (int i = 0; i <= cacheBitsMax; i++)
        {
            histos[i].PaletteCodeBits = i;
        }

        // The caches of 1 to cacheBitsMax bits are in one pooled buffer: cache i has 1 << i values at offset (1 << i) - 1. The caches start empty.
        using IMemoryOwner<uint> cacheOwner = memoryAllocator.Allocate<uint>((2 << cacheBitsMax) - 1, AllocationOptions.Clean);
        Span<uint> caches = cacheOwner.GetSpan();

        // Find the cacheBits giving the lowest entropy. All histograms have the size for cacheBitsMax, so histogram i
        // starts at i * histogramSize in the memory of the set. Get that memory once, not once for each pixel.
        Span<uint> histogramData = histos.Buffer;
        int histogramSize = histos.HistogramSize;

        // The pixels are read in order, so the plane read gets a new buffer only at a buffer end.
        Span<uint> pixels = default;
        int pixelsStart = 0;
        int blockCount = refs.BlockCount;
        for (int block = 0; block < blockCount; block++)
        {
            foreach (PixelOrCopy v in refs.GetBlock(block))
            {
                if (v.IsLiteral())
                {
                    uint pix = LosslessUtils.GetPlaneValue(bgra, pos++, ref pixels, ref pixelsStart);
                    int a = (int)(pix >> 24) & 0xff;
                    int r = (int)(pix >> 16) & 0xff;
                    int g = (int)(pix >> 8) & 0xff;
                    int b = (int)(pix >> 0) & 0xff;

                    // The keys of the caches can be derived from the longest one.
                    int key = ColorCache.HashPix(pix, 32 - cacheBitsMax);

                    // Do not use the color cache for cacheBits = 0.
                    ++histogramData[Vp8LHistogram.BlueOffset + b];
                    ++histogramData[Vp8LHistogram.LiteralOffset + g];
                    ++histogramData[Vp8LHistogram.RedOffset + r];
                    ++histogramData[Vp8LHistogram.AlphaOffset + a];

                    // Deal with cacheBits > 0.
                    for (int i = cacheBitsMax; i >= 1; --i, key >>= 1)
                    {
                        int histogramStart = i * histogramSize;
                        ref uint cached = ref caches[(1 << i) - 1 + key];
                        if (cached == pix)
                        {
                            ++histogramData[histogramStart + Vp8LHistogram.LiteralOffset + WebpConstants.NumLiteralCodes + WebpConstants.NumLengthCodes + key];
                        }
                        else
                        {
                            cached = pix;
                            ++histogramData[histogramStart + Vp8LHistogram.BlueOffset + b];
                            ++histogramData[histogramStart + Vp8LHistogram.LiteralOffset + g];
                            ++histogramData[histogramStart + Vp8LHistogram.RedOffset + r];
                            ++histogramData[histogramStart + Vp8LHistogram.AlphaOffset + a];
                        }
                    }
                }
                else
                {
                    // We should compute the contribution of the (distance, length)
                    // histograms but those are the same independently from the cache size.
                    // As those constant contributions are in the end added to the other
                    // histogram contributions, we can ignore them, except for the length
                    // prefix that is part of the literal_ histogram.
                    int len = v.Len;
                    uint bgraPrev = LosslessUtils.GetPlaneValue(bgra, pos, ref pixels, ref pixelsStart) ^ 0xffffffffu;

                    int extraBits = 0, extraBitsValue = 0;
                    int code = LosslessUtils.PrefixEncode(len, ref extraBits, ref extraBitsValue);
                    for (int i = 0; i <= cacheBitsMax; i++)
                    {
                        ++histogramData[(i * histogramSize) + Vp8LHistogram.LiteralOffset + WebpConstants.NumLiteralCodes + code];
                    }

                    // Update the color caches.
                    do
                    {
                        uint pixel = LosslessUtils.GetPlaneValue(bgra, pos, ref pixels, ref pixelsStart);
                        if (pixel != bgraPrev)
                        {
                            // Efficiency: insert only if the color changes.
                            int key = ColorCache.HashPix(pixel, 32 - cacheBitsMax);
                            for (int i = cacheBitsMax; i >= 1; --i, key >>= 1)
                            {
                                caches[(1 << i) - 1 + key] = pixel;
                            }

                            bgraPrev = pixel;
                        }

                        pos++;
                    }
                    while (--len != 0);
                }
            }
        }

        for (int i = 0; i <= cacheBitsMax; i++)
        {
            double entropy = histos[i].EstimateBits();
            if (i == 0 || entropy < entropyMin)
            {
                entropyMin = entropy;
                bestCacheBits = i;
            }
        }

        return bestCacheBits;
    }

    /// <summary>
    /// Finds the token sequence with the lowest estimated cost and writes it to the destination.
    /// The cost model comes from the source references. The search uses the matches of the hash chain.
    /// </summary>
    /// <param name="xSize">The image width.</param>
    /// <param name="ySize">The image height.</param>
    /// <param name="memoryAllocator">The memory allocator.</param>
    /// <param name="bgra">The BGRA pixels, at their flat positions.</param>
    /// <param name="cacheBits">The number of color cache bits. 0 disables the color cache.</param>
    /// <param name="hashChain">The hash chain with the best match at each pixel.</param>
    /// <param name="refsSrc">The references that give the cost model.</param>
    /// <param name="refsDst">Receives the new references.</param>
    private static void BackwardReferencesTraceBackwards(
        int xSize,
        int ySize,
        MemoryAllocator memoryAllocator,
        Buffer2D<uint> bgra,
        int cacheBits,
        Vp8LHashChain hashChain,
        Vp8LBackwardReferences refsSrc,
        Vp8LBackwardReferences refsDst)
    {
        // The plane has one token length for each pixel. It comes from the pool in buffers of whole rows, so a large image causes no
        // unpooled memory. No clear: the search writes the length of each pixel before the trace reads it.
        int distArraySize = xSize * ySize;
        using Buffer2D<ushort> distArray = memoryAllocator.Allocate2D<ushort>(xSize, ySize);

        BackwardReferencesHashChainDistanceOnly(xSize, ySize, memoryAllocator, bgra, cacheBits, hashChain, refsSrc, distArray);
        int chosenPathSize = TraceBackwards(distArray, distArraySize);
        int chosenPathStart = distArraySize - chosenPathSize;
        BackwardReferencesHashChainFollowChosenPath(memoryAllocator, bgra, cacheBits, distArray, chosenPathStart, chosenPathSize, hashChain, refsDst);
    }

    /// <summary>
    /// Computes the minimum cost to reach each pixel, as a shortest path search over literals, cache indices and hash chain copies.
    /// For each pixel, it stores the length of the last token on the cheapest path that ends at that pixel.
    /// </summary>
    /// <param name="xSize">The image width.</param>
    /// <param name="ySize">The image height.</param>
    /// <param name="memoryAllocator">The memory allocator.</param>
    /// <param name="bgra">The BGRA pixels, at their flat positions.</param>
    /// <param name="cacheBits">The number of color cache bits. 0 disables the color cache.</param>
    /// <param name="hashChain">The hash chain with the best match at each pixel.</param>
    /// <param name="refs">The references that give the cost model.</param>
    /// <param name="distArray">Receives the length of the last token of the cheapest path to each pixel, at the flat position of the pixel.</param>
    private static void BackwardReferencesHashChainDistanceOnly(
        int xSize,
        int ySize,
        MemoryAllocator memoryAllocator,
        Buffer2D<uint> bgra,
        int cacheBits,
        Vp8LHashChain hashChain,
        Vp8LBackwardReferences refs,
        Buffer2D<ushort> distArray)
    {
        int pixCount = xSize * ySize;
        bool useColorCache = cacheBits > 0;
        int literalArraySize = WebpConstants.NumLiteralCodes + WebpConstants.NumLengthCodes + (cacheBits > 0 ? 1 << cacheBits : 0);

        // The five cost tables of the cost model are slices of one pooled buffer.
        // No clear: CostModel.Build writes each entry of each table before any read.
        const int valuesInBytes = CostModel.ValuesInBytes;
        using IMemoryOwner<double> costTablesBuffer = memoryAllocator.Allocate<double>((3 * valuesInBytes) + WebpConstants.NumDistanceCodes + literalArraySize);
        Span<double> costTables = costTablesBuffer.GetSpan();
        Span<double> alphaCosts = costTables[..valuesInBytes];
        Span<double> redCosts = costTables.Slice(valuesInBytes, valuesInBytes);
        Span<double> blueCosts = costTables.Slice(2 * valuesInBytes, valuesInBytes);
        Span<double> distanceCosts = costTables.Slice(3 * valuesInBytes, WebpConstants.NumDistanceCodes);
        Span<double> literalCosts = costTables.Slice((3 * valuesInBytes) + WebpConstants.NumDistanceCodes, literalArraySize);
        int offsetPrev = -1;
        int lenPrev = -1;
        double offsetCost = -1;
        int firstOffsetIsConstant = -1;  // initialized with 'impossible' value.
        int reach = 0;

        // The color cache has at most 2^11 values, so it comes from the pool. The owner lives for the pass. A new cache holds zeros.
        using IMemoryOwner<uint>? colorCacheOwner = useColorCache ? memoryAllocator.Allocate<uint>(1 << cacheBits, AllocationOptions.Clean) : null;
        Span<uint> cacheColors = useColorCache ? colorCacheOwner!.GetSpan() : default;
        int cacheShift = 32 - cacheBits;

        CostModel.Build(memoryAllocator, xSize, cacheBits, refs, alphaCosts, redCosts, blueCosts, distanceCosts, literalCosts);
        Buffer2D<uint> offsetLength = hashChain.OffsetLength;

        // The search reads the pixels and the hash chain entries in order. The reach loop reads entries ahead of the current pixel,
        // so it has its own buffer.
        Span<uint> pixels = default;
        int pixelsStart = 0;
        Span<uint> entries = default;
        int entriesStart = 0;
        Span<uint> reachEntries = default;
        int reachEntriesStart = 0;
        Span<ushort> lengths = default;
        int lengthsStart = 0;

        // The cost manager buffers live for the search. No clear: each entry is written before it is read.
        // The cost cache holds the cost of each copy length that can occur.
        int costCacheSize = pixCount > MaxLength ? MaxLength : pixCount;
        using IMemoryOwner<double> costCacheBuffer = memoryAllocator.Allocate<double>(costCacheSize);
        Span<double> costCache = costCacheBuffer.GetSpan()[..costCacheSize];
        int cacheIntervalsSize = CostManager.BuildCostCache(literalCosts, costCache);

        using IMemoryOwner<CostCacheInterval> cacheIntervalsBuffer = memoryAllocator.Allocate<CostCacheInterval>(cacheIntervalsSize);
        Span<CostCacheInterval> cacheIntervals = cacheIntervalsBuffer.GetSpan()[..cacheIntervalsSize];
        CostManager.BuildCacheIntervals(costCache, cacheIntervals);

        // The interval pool starts with all intervals in the free list and no stored interval.
        using IMemoryOwner<CostInterval> intervalsBuffer = memoryAllocator.Allocate<CostInterval>(CostManager.CostCacheIntervalSizeMax);
        Span<CostInterval> intervals = intervalsBuffer.GetSpan()[..CostManager.CostCacheIntervalSizeMax];
        int freeIntervals = CostManager.BuildFreeList(intervals);
        int intervalHead = CostManager.None;

        // The search keeps the cost and the token length of each pixel in rings of CostManager.RingSize entries, at the index
        // position & CostManager.RingMask. CostManager.RingSize explains why the ring holds all pixels that the search can read or write.
        // Each pixel starts with a high cost, because the search keeps the minimum. The search writes each token length to the ring
        // first. When the step of pixel i ends, no later step changes pixel i - 1, so its token length goes to the plane.
        using IMemoryOwner<float> costsBuffer = memoryAllocator.Allocate<float>(CostManager.RingSize);
        Span<float> costs = costsBuffer.GetSpan()[..CostManager.RingSize];
        costs.Fill(1e38f);
        using IMemoryOwner<ushort> lengthsBuffer = memoryAllocator.Allocate<ushort>(CostManager.RingSize);
        Span<ushort> lengthRing = lengthsBuffer.GetSpan()[..CostManager.RingSize];

        // Add first pixel as literal.
        AddSingleLiteralWithCostModel(
            LosslessUtils.GetPlaneValue(bgra, 0, ref pixels, ref pixelsStart),
            cacheColors,
            cacheShift,
            alphaCosts,
            redCosts,
            blueCosts,
            literalCosts,
            0,
            useColorCache,
            0.0f,
            costs,
            lengthRing);

        for (int i = 1; i < pixCount; i++)
        {
            // A pixel enters the reach of the search CostManager.RingAhead pixels before the current pixel. Its ring entry belonged to a
            // pixel that the search no longer reads, so it gets the start cost now.
            costs[(i + CostManager.RingAhead) & CostManager.RingMask] = 1e38f;

            float prevCost = costs[(i - 1) & CostManager.RingMask];
            uint entry = LosslessUtils.GetPlaneValue(offsetLength, i, ref entries, ref entriesStart);
            int offset = Vp8LHashChain.FindOffset(entry);
            int len = Vp8LHashChain.FindLength(entry);

            // Try adding the pixel as a literal.
            AddSingleLiteralWithCostModel(
                LosslessUtils.GetPlaneValue(bgra, i, ref pixels, ref pixelsStart),
                cacheColors,
                cacheShift,
                alphaCosts,
                redCosts,
                blueCosts,
                literalCosts,
                i,
                useColorCache,
                prevCost,
                costs,
                lengthRing);

            // If we are dealing with a non-literal.
            if (len >= 2)
            {
                if (offset != offsetPrev)
                {
                    int code = DistanceToPlaneCode(xSize, offset);
                    offsetCost = CostModel.GetDistanceCost(distanceCosts, code);
                    firstOffsetIsConstant = 1;
                    CostManager.PushInterval(
                        intervals,
                        ref intervalHead,
                        ref freeIntervals,
                        cacheIntervals,
                        costCache,
                        costs,
                        lengthRing,
                        prevCost + offsetCost,
                        i,
                        len);
                }
                else
                {
                    // Instead of considering all contributions from a pixel i by calling:
                    // CostManager.PushInterval(..., prevCost + offsetCost, i, len);
                    // we optimize these contributions in case offsetCost stays the same
                    // for consecutive pixels. This describes a set of pixels similar to a
                    // previous set (e.g. constant color regions).
                    if (firstOffsetIsConstant != 0)
                    {
                        reach = i - 1 + lenPrev - 1;
                        firstOffsetIsConstant = 0;
                    }

                    if (i + len - 1 > reach)
                    {
                        int lenJ = 0;
                        int j;
                        for (j = i; j <= reach; j++)
                        {
                            uint entryJ = LosslessUtils.GetPlaneValue(offsetLength, j + 1, ref reachEntries, ref reachEntriesStart);
                            int offsetJ = Vp8LHashChain.FindOffset(entryJ);
                            lenJ = Vp8LHashChain.FindLength(entryJ);
                            if (offsetJ != offset)
                            {
                                lenJ = Vp8LHashChain.FindLength(LosslessUtils.GetPlaneValue(offsetLength, j, ref reachEntries, ref reachEntriesStart));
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
                            lenJ);

                        reach = j + lenJ - 1;
                    }
                }
            }

            CostManager.UpdateCostAtIndex(intervals, ref intervalHead, ref freeIntervals, costs, lengthRing, i, true);
            offsetPrev = offset;
            lenPrev = len;

            // No later step changes pixel i - 1.
            LosslessUtils.GetPlaneValue(distArray, i - 1, ref lengths, ref lengthsStart) = lengthRing[(i - 1) & CostManager.RingMask];
        }

        LosslessUtils.GetPlaneValue(distArray, pixCount - 1, ref lengths, ref lengthsStart) = lengthRing[(pixCount - 1) & CostManager.RingMask];
    }

    /// <summary>
    /// Follows the token lengths back from the last pixel to build the cheapest path.
    /// The path is written in forward order at the end of the array.
    /// </summary>
    /// <param name="distArray">
    /// The token length of the cheapest path to each pixel, at the flat position of the pixel. On return, the end holds the chosen path.
    /// </param>
    /// <param name="distArraySize">The number of pixels.</param>
    /// <returns>The number of tokens in the chosen path.</returns>
    private static int TraceBackwards(Buffer2D<ushort> distArray, int distArraySize)
    {
        // The path position is never below the current position, so the path overwrites only lengths that the trace has read.
        Span<ushort> current = default;
        int currentStart = 0;
        Span<ushort> path = default;
        int pathStart = 0;
        int chosenPathSize = 0;
        int pathPos = distArraySize;
        int curPos = distArraySize - 1;
        while (curPos >= 0)
        {
            ushort cur = LosslessUtils.GetPlaneValue(distArray, curPos, ref current, ref currentStart);
            pathPos--;
            chosenPathSize++;
            LosslessUtils.GetPlaneValue(distArray, pathPos, ref path, ref pathStart) = cur;
            curPos -= cur;
        }

        return chosenPathSize;
    }

    /// <summary>
    /// Creates the references for a chosen path. A length of 1 gives a literal or a cache index. Other lengths give a copy with the hash chain offset.
    /// </summary>
    /// <param name="memoryAllocator">The memory allocator of the color cache.</param>
    /// <param name="bgra">The BGRA pixels, at their flat positions.</param>
    /// <param name="cacheBits">The number of color cache bits. 0 disables the color cache.</param>
    /// <param name="chosenPath">The plane that holds the token lengths of the path in forward order.</param>
    /// <param name="chosenPathStart">The flat position of the first token length of the path.</param>
    /// <param name="chosenPathSize">The number of tokens in the path.</param>
    /// <param name="hashChain">The hash chain with the best match at each pixel.</param>
    /// <param name="backwardRefs">Receives the references.</param>
    private static void BackwardReferencesHashChainFollowChosenPath(
        MemoryAllocator memoryAllocator,
        Buffer2D<uint> bgra,
        int cacheBits,
        Buffer2D<ushort> chosenPath,
        int chosenPathStart,
        int chosenPathSize,
        Vp8LHashChain hashChain,
        Vp8LBackwardReferences backwardRefs)
    {
        bool useColorCache = cacheBits > 0;

        // The color cache has at most 2^11 values, so it comes from the pool. The owner lives for the pass. A new cache holds zeros.
        using IMemoryOwner<uint>? colorCacheOwner = useColorCache ? memoryAllocator.Allocate<uint>(1 << cacheBits, AllocationOptions.Clean) : null;
        Span<uint> cacheColors = useColorCache ? colorCacheOwner!.GetSpan() : default;
        int cacheShift = 32 - cacheBits;
        Buffer2D<uint> offsetLength = hashChain.OffsetLength;
        int i = 0;

        // The path, the pixels and the hash chain entries are read in order.
        Span<ushort> path = default;
        int pathStart = 0;
        Span<uint> pixels = default;
        int pixelsStart = 0;
        Span<uint> entries = default;
        int entriesStart = 0;

        // Get the token storage one time for each block. Each path step adds one token.
        Span<PixelOrCopy> tokens = backwardRefs.BeginWrite();
        int tokenCount = 0;
        for (int ix = 0; ix < chosenPathSize; ix++)
        {
            PixelOrCopy v;
            int len = LosslessUtils.GetPlaneValue(chosenPath, chosenPathStart + ix, ref path, ref pathStart);
            if (len != 1)
            {
                int offset = Vp8LHashChain.FindOffset(LosslessUtils.GetPlaneValue(offsetLength, i, ref entries, ref entriesStart));
                v = PixelOrCopy.CreateCopy((uint)offset, (ushort)len);

                if (useColorCache)
                {
                    for (int k = 0; k < len; k++)
                    {
                        ColorCache.Insert(cacheColors, cacheShift, LosslessUtils.GetPlaneValue(bgra, i + k, ref pixels, ref pixelsStart));
                    }
                }

                i += len;
            }
            else
            {
                uint pixel = LosslessUtils.GetPlaneValue(bgra, i, ref pixels, ref pixelsStart);
                int idx = useColorCache ? ColorCache.Contains(cacheColors, cacheShift, pixel) : -1;
                if (idx >= 0)
                {
                    // useColorCache is true and color cache contains the pixel.
                    // Push pixel as a color cache index.
                    v = PixelOrCopy.CreateCacheIdx(idx);
                }
                else
                {
                    if (useColorCache)
                    {
                        ColorCache.Insert(cacheColors, cacheShift, pixel);
                    }

                    v = PixelOrCopy.CreateLiteral(pixel);
                }

                i++;
            }

            if (tokenCount == tokens.Length)
            {
                tokens = backwardRefs.NextBlock();
                tokenCount = 0;
            }

            tokens[tokenCount++] = v;
        }

        backwardRefs.EndWrite(tokenCount);
    }

    /// <summary>
    /// Tries to reach a pixel with one literal or cache index from the previous pixel.
    /// The cost is updated when this is cheaper than the stored cost. The cost factors are empirical.
    /// </summary>
    /// <param name="color">The BGRA pixel at <paramref name="idx"/>.</param>
    /// <param name="cacheColors">The entries of the color cache. They are not read when the color cache is disabled.</param>
    /// <param name="cacheShift">The shift of the color cache hash: 32 minus the cache bits.</param>
    /// <param name="alphaCosts">The alpha cost table of the cost model.</param>
    /// <param name="redCosts">The red cost table of the cost model.</param>
    /// <param name="blueCosts">The blue cost table of the cost model.</param>
    /// <param name="literalCosts">The literal cost table of the cost model. It holds the green and color cache index costs.</param>
    /// <param name="idx">The pixel index.</param>
    /// <param name="useColorCache">Whether the color cache is enabled.</param>
    /// <param name="prevCost">The cost to reach the previous pixel.</param>
    /// <param name="cost">The ring of the minimum cost to reach each pixel. See <see cref="CostManager.RingSize"/>.</param>
    /// <param name="distArray">The ring of the token length of the cheapest path to each pixel.</param>
    private static void AddSingleLiteralWithCostModel(
        uint color,
        Span<uint> cacheColors,
        int cacheShift,
        ReadOnlySpan<double> alphaCosts,
        ReadOnlySpan<double> redCosts,
        ReadOnlySpan<double> blueCosts,
        ReadOnlySpan<double> literalCosts,
        int idx,
        bool useColorCache,
        float prevCost,
        Span<float> cost,
        Span<ushort> distArray)
    {
        double costVal = prevCost;
        int ix = useColorCache ? ColorCache.Contains(cacheColors, cacheShift, color) : -1;
        if (ix >= 0)
        {
            const double mul0 = 0.68;
            costVal += CostModel.GetCacheCost(literalCosts, (uint)ix) * mul0;
        }
        else
        {
            const double mul1 = 0.82;
            if (useColorCache)
            {
                ColorCache.Insert(cacheColors, cacheShift, color);
            }

            costVal += CostModel.GetLiteralCost(alphaCosts, redCosts, blueCosts, literalCosts, color) * mul1;
        }

        int ringIndex = idx & CostManager.RingMask;
        if (cost[ringIndex] > costVal)
        {
            cost[ringIndex] = (float)costVal;
            distArray[ringIndex] = 1;  // only one is inserted.
        }
    }

    /// <summary>
    /// Computes greedy LZ77 references from the hash chain matches.
    /// A match can be shortened when the next match then reaches further.
    /// </summary>
    /// <param name="xSize">The image width.</param>
    /// <param name="ySize">The image height.</param>
    /// <param name="memoryAllocator">The memory allocator of the color cache.</param>
    /// <param name="bgra">The BGRA pixels, at their flat positions.</param>
    /// <param name="cacheBits">The number of color cache bits. 0 disables the color cache.</param>
    /// <param name="hashChain">The hash chain with the best match at each pixel.</param>
    /// <param name="refs">Receives the references.</param>
    private static void BackwardReferencesLz77(
        int xSize,
        int ySize,
        MemoryAllocator memoryAllocator,
        Buffer2D<uint> bgra,
        int cacheBits,
        Vp8LHashChain hashChain,
        Vp8LBackwardReferences refs)
    {
        int iLastCheck = -1;
        bool useColorCache = cacheBits > 0;
        int pixCount = xSize * ySize;

        // The color cache has at most 2^11 values, so it comes from the pool. The owner lives for the pass. A new cache holds zeros.
        using IMemoryOwner<uint>? colorCacheOwner = useColorCache ? memoryAllocator.Allocate<uint>(1 << cacheBits, AllocationOptions.Clean) : null;
        Span<uint> cacheColors = useColorCache ? colorCacheOwner!.GetSpan() : default;
        int cacheShift = 32 - cacheBits;
        Buffer2D<uint> offsetLength = hashChain.OffsetLength;

        // The pixels and the hash chain entries are read in order. The search for a longer reach reads entries ahead of the current pixel,
        // so it has its own buffer.
        Span<uint> pixels = default;
        int pixelsStart = 0;
        Span<uint> entries = default;
        int entriesStart = 0;
        Span<uint> reachEntries = default;
        int reachEntriesStart = 0;

        // Get the token storage one time for each block.
        Span<PixelOrCopy> tokens = refs.BeginWrite();
        int tokenCount = 0;
        for (int i = 0; i < pixCount;)
        {
            // Alternative #1: Code the pixels starting at 'i' using backward reference.
            int j;
            uint entry = LosslessUtils.GetPlaneValue(offsetLength, i, ref entries, ref entriesStart);
            int offset = Vp8LHashChain.FindOffset(entry);
            int len = Vp8LHashChain.FindLength(entry);
            if (len >= MinLength)
            {
                int lenIni = len;
                int maxReach = 0;
                int jMax = i + lenIni >= pixCount ? pixCount - 1 : i + lenIni;

                // Only start from what we have not checked already.
                iLastCheck = i > iLastCheck ? i : iLastCheck;

                // We know the best match for the current pixel but we try to find the
                // best matches for the current pixel AND the next one combined.
                // The naive method would use the intervals:
                // [i,i+len) + [i+len, length of best match at i+len)
                // while we check if we can use:
                // [i,j) (where j<=i+len) + [j, length of best match at j)
                for (j = iLastCheck + 1; j <= jMax; j++)
                {
                    int lenJ = Vp8LHashChain.FindLength(LosslessUtils.GetPlaneValue(offsetLength, j, ref reachEntries, ref reachEntriesStart));
                    int reach = j + (lenJ >= MinLength ? lenJ : 1); // 1 for single literal.
                    if (reach > maxReach)
                    {
                        len = j - i;
                        maxReach = reach;
                        if (maxReach >= pixCount)
                        {
                            break;
                        }
                    }
                }
            }
            else
            {
                len = 1;
            }

            // Go with literal or backward reference.
            PixelOrCopy v;
            if (len == 1)
            {
                v = CreateSingleLiteral(LosslessUtils.GetPlaneValue(bgra, i, ref pixels, ref pixelsStart), useColorCache, cacheColors, cacheShift);
            }
            else
            {
                v = PixelOrCopy.CreateCopy((uint)offset, (ushort)len);
                if (useColorCache)
                {
                    for (j = i; j < i + len; j++)
                    {
                        ColorCache.Insert(cacheColors, cacheShift, LosslessUtils.GetPlaneValue(bgra, j, ref pixels, ref pixelsStart));
                    }
                }
            }

            if (tokenCount == tokens.Length)
            {
                tokens = refs.NextBlock();
                tokenCount = 0;
            }

            tokens[tokenCount++] = v;
            i += len;
        }

        refs.EndWrite(tokenCount);
    }

    /// <summary>
    /// Computes LZ77 references whose matches have a small distance cost: only the 32 lowest plane codes are used.
    /// </summary>
    /// <param name="xSize">The image width.</param>
    /// <param name="ySize">The image height.</param>
    /// <param name="bgra">The image pixels, at their flat positions.</param>
    /// <param name="cacheBits">The number of color cache bits. 0 disables the color cache.</param>
    /// <param name="memoryAllocator">The memory allocator.</param>
    /// <param name="hashChainBest">The hash chain of the image, with the best match of each pixel.</param>
    /// <param name="hashChain">The hash chain that gets the box-limited matches.</param>
    /// <param name="refs">The references that get the result.</param>
    private static void BackwardReferencesLz77Box(
        int xSize,
        int ySize,
        Buffer2D<uint> bgra,
        int cacheBits,
        MemoryAllocator memoryAllocator,
        Vp8LHashChain hashChainBest,
        Vp8LHashChain hashChain,
        Vp8LBackwardReferences refs)
    {
        int pixelCount = xSize * ySize;

        // windowOffsets must start at zero, because a zero entry marks a plane code that no offset reaches.
        // The default value of an inline array has every element zero. WindowOffsetsSizeMax is 32.
        InlineArray32<int> windowOffsetsStorage = default;
        InlineArray32<int> windowOffsetsNewStorage = default;
        Span<int> windowOffsets = windowOffsetsStorage;
        Span<int> windowOffsetsNew = windowOffsetsNewStorage;
        int windowOffsetsSize = 0;
        int windowOffsetsNewSize = 0;

        // No clear: the loop below writes every entry of counts. The plane comes from the pool in buffers of whole rows, so a large
        // image causes no unpooled memory.
        using Buffer2D<short> counts = memoryAllocator.Allocate2D<short>(xSize, ySize);
        Buffer2D<uint> bestOffsetLength = hashChainBest.OffsetLength;
        int bestOffsetPrev = -1;
        int bestLengthPrev = -1;

        // Each plane read keeps the buffer of its last position. The reads at the current pixel and at the window offsets go to
        // different places, so each has its own buffer.
        Span<uint> pixels = default;
        int pixelsStart = 0;
        Span<uint> windowPixels = default;
        int windowPixelsStart = 0;
        Span<short> currentCounts = default;
        int currentCountsStart = 0;
        Span<short> windowCounts = default;
        int windowCountsStart = 0;
        Span<uint> bestEntries = default;
        int bestEntriesStart = 0;
        Span<uint> entries = default;
        int entriesStart = 0;

        // counts[i] counts how many times a pixel is repeated starting at position i.
        int i = pixelCount - 2;
        short nextCount = 1;
        LosslessUtils.GetPlaneValue(counts, i + 1, ref currentCounts, ref currentCountsStart) = nextCount;
        uint nextPixel = LosslessUtils.GetPlaneValue(bgra, i + 1, ref pixels, ref pixelsStart);
        for (; i >= 0; --i)
        {
            uint pixel = LosslessUtils.GetPlaneValue(bgra, i, ref pixels, ref pixelsStart);
            if (pixel == nextPixel)
            {
                // Max out the counts to MaxLength.
                if (nextCount != MaxLength)
                {
                    nextCount++;
                }
            }
            else
            {
                nextCount = 1;
            }

            LosslessUtils.GetPlaneValue(counts, i, ref currentCounts, ref currentCountsStart) = nextCount;
            nextPixel = pixel;
        }

        // Figure out the window offsets around a pixel. They are stored in a
        // spiraling order around the pixel as defined by DistanceToPlaneCode.
        for (int y = 0; y <= 6; y++)
        {
            for (int x = -6; x <= 6; x++)
            {
                int offset = (y * xSize) + x;

                // Ignore offsets that bring us after the pixel.
                if (offset <= 0)
                {
                    continue;
                }

                int planeCode = DistanceToPlaneCode(xSize, offset) - 1;
                if (planeCode >= WindowOffsetsSizeMax)
                {
                    continue;
                }

                windowOffsets[planeCode] = offset;
            }
        }

        // For narrow images, not all plane codes are reached, so remove those.
        for (i = 0; i < WindowOffsetsSizeMax; i++)
        {
            if (windowOffsets[i] == 0)
            {
                continue;
            }

            windowOffsets[windowOffsetsSize++] = windowOffsets[i];
        }

        // Given a pixel P, find the offsets that reach pixels unreachable from P-1
        // with any of the offsets in windowOffsets[].
        for (i = 0; i < windowOffsetsSize; i++)
        {
            bool isReachable = false;
            for (int j = 0; j < windowOffsetsSize && !isReachable; j++)
            {
                isReachable |= windowOffsets[i] == windowOffsets[j] + 1;
            }

            if (!isReachable)
            {
                windowOffsetsNew[windowOffsetsNewSize] = windowOffsets[i];
                ++windowOffsetsNewSize;
            }
        }

        Buffer2D<uint> hashChainOffsetLength = hashChain.OffsetLength;
        LosslessUtils.GetPlaneValue(hashChainOffsetLength, 0, ref entries, ref entriesStart) = 0;
        for (i = 1; i < pixelCount; i++)
        {
            int ind;
            uint bestEntry = LosslessUtils.GetPlaneValue(bestOffsetLength, i, ref bestEntries, ref bestEntriesStart);
            int bestLength = Vp8LHashChain.FindLength(bestEntry);
            int bestOffset = 0;
            bool doCompute = true;

            if (bestLength >= MaxLength)
            {
                // Do not recompute the best match if we already have a maximal one in the window.
                bestOffset = Vp8LHashChain.FindOffset(bestEntry);
                for (ind = 0; ind < windowOffsetsSize; ind++)
                {
                    if (bestOffset == windowOffsets[ind])
                    {
                        doCompute = false;
                        break;
                    }
                }
            }

            if (doCompute)
            {
                // Figure out if we should use the offset/length from the previous pixel
                // as an initial guess and therefore only inspect the offsets in windowOffsetsNew[].
                bool usePrev = bestLengthPrev is > 1 and < MaxLength;
                int numInd = usePrev ? windowOffsetsNewSize : windowOffsetsSize;
                bestLength = usePrev ? bestLengthPrev - 1 : 0;
                bestOffset = usePrev ? bestOffsetPrev : 0;

                // Find the longest match in a window around the pixel.
                for (ind = 0; ind < numInd; ind++)
                {
                    int currLength = 0;
                    int j = i;
                    int jOffset = usePrev ? i - windowOffsetsNew[ind] : i - windowOffsets[ind];
                    if (jOffset < 0
                        || LosslessUtils.GetPlaneValue(bgra, jOffset, ref windowPixels, ref windowPixelsStart)
                        != LosslessUtils.GetPlaneValue(bgra, i, ref pixels, ref pixelsStart))
                    {
                        continue;
                    }

                    // The longest match is the sum of how many times each pixel is repeated.
                    do
                    {
                        int countsJOffset = LosslessUtils.GetPlaneValue(counts, jOffset, ref windowCounts, ref windowCountsStart);
                        int countsJ = LosslessUtils.GetPlaneValue(counts, j, ref currentCounts, ref currentCountsStart);
                        if (countsJOffset != countsJ)
                        {
                            currLength += countsJOffset < countsJ ? countsJOffset : countsJ;
                            break;
                        }

                        // The same color is repeated counts_pos times at jOffset and j.
                        currLength += countsJOffset;
                        jOffset += countsJOffset;
                        j += countsJOffset;
                    }
                    while (currLength <= MaxLength
                        && j < pixelCount
                        && LosslessUtils.GetPlaneValue(bgra, jOffset, ref windowPixels, ref windowPixelsStart)
                        == LosslessUtils.GetPlaneValue(bgra, j, ref pixels, ref pixelsStart));

                    if (bestLength < currLength)
                    {
                        bestOffset = usePrev ? windowOffsetsNew[ind] : windowOffsets[ind];
                        if (currLength >= MaxLength)
                        {
                            bestLength = MaxLength;
                            break;
                        }

                        bestLength = currLength;
                    }
                }
            }

            if (bestLength <= MinLength)
            {
                LosslessUtils.GetPlaneValue(hashChainOffsetLength, i, ref entries, ref entriesStart) = 0;
                bestOffsetPrev = 0;
                bestLengthPrev = 0;
            }
            else
            {
                LosslessUtils.GetPlaneValue(hashChainOffsetLength, i, ref entries, ref entriesStart) = (uint)((bestOffset << MaxLengthBits) | bestLength);
                bestOffsetPrev = bestOffset;
                bestLengthPrev = bestLength;
            }
        }

        LosslessUtils.GetPlaneValue(hashChainOffsetLength, 0, ref entries, ref entriesStart) = 0;
        BackwardReferencesLz77(xSize, ySize, memoryAllocator, bgra, cacheBits, hashChain, refs);
    }

    /// <summary>
    /// Computes references that use only copies from the previous pixel or from the pixel above.
    /// </summary>
    /// <param name="xSize">The image width.</param>
    /// <param name="ySize">The image height.</param>
    /// <param name="memoryAllocator">The memory allocator of the color cache.</param>
    /// <param name="bgra">The BGRA pixels, at their flat positions.</param>
    /// <param name="cacheBits">The number of color cache bits. 0 disables the color cache.</param>
    /// <param name="refs">Receives the references.</param>
    private static void BackwardReferencesRle(
        int xSize,
        int ySize,
        MemoryAllocator memoryAllocator,
        Buffer2D<uint> bgra,
        int cacheBits,
        Vp8LBackwardReferences refs)
    {
        int pixelCount = xSize * ySize;
        bool useColorCache = cacheBits > 0;

        // The color cache has at most 2^11 values, so it comes from the pool. The owner lives for the pass. A new cache holds zeros.
        using IMemoryOwner<uint>? colorCacheOwner = useColorCache ? memoryAllocator.Allocate<uint>(1 << cacheBits, AllocationOptions.Clean) : null;
        Span<uint> cacheColors = useColorCache ? colorCacheOwner!.GetSpan() : default;
        int cacheShift = 32 - cacheBits;

        // The current pixels, the previous pixels and the pixels above are read in order, each with its own buffer.
        Span<uint> pixels = default;
        int pixelsStart = 0;
        Span<uint> left = default;
        int leftStart = 0;
        Span<uint> above = default;
        int aboveStart = 0;

        // Get the token storage one time for each block. A block holds at least one token, so the first literal fits.
        Span<PixelOrCopy> tokens = refs.BeginWrite();
        int tokenCount = 0;

        // Add first pixel as literal.
        tokens[tokenCount++] = CreateSingleLiteral(LosslessUtils.GetPlaneValue(bgra, 0, ref pixels, ref pixelsStart), useColorCache, cacheColors, cacheShift);
        int i = 1;
        while (i < pixelCount)
        {
            PixelOrCopy v;
            int maxLen = LosslessUtils.MaxFindCopyLength(pixelCount - i);
            int rleLen = LosslessUtils.FindMatchLength(bgra, i, i - 1, 0, maxLen, ref pixels, ref pixelsStart, ref left, ref leftStart);
            int prevRowLen = i < xSize
                ? 0
                : LosslessUtils.FindMatchLength(bgra, i, i - xSize, 0, maxLen, ref pixels, ref pixelsStart, ref above, ref aboveStart);

            if (rleLen >= prevRowLen && rleLen >= MinLength)
            {
                v = PixelOrCopy.CreateCopy(1, (ushort)rleLen);

                // We don't need to update the color cache here since it is always the
                // same pixel being copied, and that does not change the color cache state.
                i += rleLen;
            }
            else if (prevRowLen >= MinLength)
            {
                v = PixelOrCopy.CreateCopy((uint)xSize, (ushort)prevRowLen);
                if (useColorCache)
                {
                    for (int k = 0; k < prevRowLen; ++k)
                    {
                        ColorCache.Insert(cacheColors, cacheShift, LosslessUtils.GetPlaneValue(bgra, i + k, ref pixels, ref pixelsStart));
                    }
                }

                i += prevRowLen;
            }
            else
            {
                v = CreateSingleLiteral(LosslessUtils.GetPlaneValue(bgra, i, ref pixels, ref pixelsStart), useColorCache, cacheColors, cacheShift);
                i++;
            }

            if (tokenCount == tokens.Length)
            {
                tokens = refs.NextBlock();
                tokenCount = 0;
            }

            tokens[tokenCount++] = v;
        }

        refs.EndWrite(tokenCount);
    }

    /// <summary>
    /// Replaces the literals that the color cache holds with cache index tokens, in place.
    /// </summary>
    /// <param name="memoryAllocator">The memory allocator of the color cache.</param>
    /// <param name="bgra">The image pixels, at their flat positions.</param>
    /// <param name="cacheBits">The number of color cache bits.</param>
    /// <param name="refs">The backward references to update.</param>
    private static void BackwardRefsWithLocalCache(MemoryAllocator memoryAllocator, Buffer2D<uint> bgra, int cacheBits, Vp8LBackwardReferences refs)
    {
        // The pixels are read in order, so the plane read gets a new buffer only at a buffer end.
        Span<uint> pixels = default;
        int pixelsStart = 0;
        int pixelIndex = 0;

        // A new cache holds zeros.
        using IMemoryOwner<uint> colorCacheOwner = memoryAllocator.Allocate<uint>(1 << cacheBits, AllocationOptions.Clean);
        Span<uint> cacheColors = colorCacheOwner.GetSpan();
        int cacheShift = 32 - cacheBits;
        int blockCount = refs.BlockCount;
        for (int block = 0; block < blockCount; block++)
        {
            foreach (ref PixelOrCopy v in refs.GetBlock(block))
            {
                if (v.IsLiteral())
                {
                    uint bgraLiteral = v.BgraOrDistance;
                    int ix = ColorCache.Contains(cacheColors, cacheShift, bgraLiteral);
                    if (ix >= 0)
                    {
                        // Color cache contains bgraLiteral
                        v = PixelOrCopy.CreateCacheIdx(ix);
                    }
                    else
                    {
                        ColorCache.Insert(cacheColors, cacheShift, bgraLiteral);
                    }

                    pixelIndex++;
                }
                else
                {
                    // refs was created without local cache, so it can not have cache indexes.
                    for (int k = 0; k < v.Len; ++k)
                    {
                        ColorCache.Insert(cacheColors, cacheShift, LosslessUtils.GetPlaneValue(bgra, pixelIndex++, ref pixels, ref pixelsStart));
                    }
                }
            }
        }
    }

    /// <summary>
    /// Converts the pixel distance of each copy to its plane code, in place.
    /// </summary>
    /// <param name="xSize">The image width.</param>
    /// <param name="refs">The references to convert.</param>
    private static void BackwardReferences2DLocality(int xSize, Vp8LBackwardReferences refs)
    {
        int blockCount = refs.BlockCount;
        for (int block = 0; block < blockCount; block++)
        {
            foreach (ref PixelOrCopy v in refs.GetBlock(block))
            {
                if (v.IsCopy())
                {
                    int dist = (int)v.BgraOrDistance;
                    int transformedDist = DistanceToPlaneCode(xSize, dist);
                    v = PixelOrCopy.CreateCopy((uint)transformedDist, v.Len);
                }
            }
        }
    }

    /// <summary>
    /// Creates the token of one pixel: a cache index when the color cache holds the pixel. Otherwise, a literal, and the pixel is stored
    /// in the color cache.
    /// </summary>
    /// <param name="pixel">The BGRA pixel.</param>
    /// <param name="useColorCache">Whether the color cache is enabled.</param>
    /// <param name="cacheColors">The entries of the color cache. They are not read when the color cache is disabled.</param>
    /// <param name="cacheShift">The shift of the color cache hash: 32 minus the cache bits.</param>
    /// <returns>The token.</returns>
    private static PixelOrCopy CreateSingleLiteral(uint pixel, bool useColorCache, Span<uint> cacheColors, int cacheShift)
    {
        PixelOrCopy v;
        if (useColorCache)
        {
            int key = ColorCache.HashPix(pixel, cacheShift);
            if (cacheColors[key] == pixel)
            {
                v = PixelOrCopy.CreateCacheIdx(key);
            }
            else
            {
                v = PixelOrCopy.CreateLiteral(pixel);
                cacheColors[key] = pixel;
            }
        }
        else
        {
            v = PixelOrCopy.CreateLiteral(pixel);
        }

        return v;
    }

    /// <summary>
    /// Converts a pixel distance to a distance code. A distance to one of the 120 nearest 2D neighbors gets a code from 1 to 120.
    /// Any other distance gets the distance plus 120.
    /// </summary>
    /// <param name="xSize">The image width.</param>
    /// <param name="dist">The backward distance in pixels.</param>
    /// <returns>The distance code.</returns>
    public static int DistanceToPlaneCode(int xSize, int dist)
    {
        int yOffset = dist / xSize;
        int xOffset = dist - (yOffset * xSize);
        if (xOffset <= 8 && yOffset < 8)
        {
            return (int)WebpLookupTables.PlaneToCodeLut[(yOffset * 16) + 8 - xOffset] + 1;
        }
        else if (xOffset > xSize - 8 && yOffset < 7)
        {
            return (int)WebpLookupTables.PlaneToCodeLut[((yOffset + 1) * 16) + 8 + (xSize - xOffset)] + 1;
        }

        return dist + 120;
    }
}
