// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using SixLabors.ImageSharp.Compression;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// Computes the lossless backward references (literals, color cache indices and copies) of an image.
/// </summary>
internal static class BackwardReferenceEncoder
{
    /// <summary>
    /// The start value of an entropy search. It is larger than any real entropy.
    /// </summary>
    private const float MaxEntropy = 1e30f;

    /// <summary>
    /// The number of the smallest plane codes that the box LZ77 search uses as window offsets.
    /// </summary>
    private const int WindowOffsetsSizeMax = 32;

    /// <summary>
    /// The maximum copy length. It is the maximum match length of the shared hash chain.
    /// </summary>
    public const int MaxLength = Lz77HashChain.MaxLength;

    /// <summary>
    /// Minimum number of pixels for which it is cheaper to encode a
    /// distance + length instead of each pixel as a literal.
    /// </summary>
    private const int MinLength = 4;

    /// <summary>
    /// The shortest copy that the WebP format can write. Thus the LZ77 parses try all copy lengths.
    /// </summary>
    private const int MinCopyLength = 1;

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
                    uint pix = Buffer2DExtensions.GetPlaneValue(bgra, pos++, ref pixels, ref pixelsStart);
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
                    // The distance and length histograms do not change with the cache size. They add the same bits to each cache size,
                    // so the compare can leave them out. Only the length prefix is in the literal histogram, so it is counted.
                    int len = v.Len;
                    uint bgraPrev = Buffer2DExtensions.GetPlaneValue(bgra, pos, ref pixels, ref pixelsStart) ^ 0xffffffffu;

                    int extraBits = 0, extraBitsValue = 0;
                    int code = LosslessUtils.PrefixEncode(len, ref extraBits, ref extraBitsValue);
                    for (int i = 0; i <= cacheBitsMax; i++)
                    {
                        ++histogramData[(i * histogramSize) + Vp8LHistogram.LiteralOffset + WebpConstants.NumLiteralCodes + code];
                    }

                    // Update the color caches.
                    do
                    {
                        uint pixel = Buffer2DExtensions.GetPlaneValue(bgra, pos, ref pixels, ref pixelsStart);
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
        CostModel.Build(memoryAllocator, xSize, cacheBits, refsSrc, alphaCosts, redCosts, blueCosts, distanceCosts, literalCosts);

        // The cost search and the token writer each run the color cache from the start, so each has its own cache.
        // A cache has at most 2^11 values, so it comes from the pool. A new cache holds zeros.
        using IMemoryOwner<uint>? costCacheOwner = useColorCache ? memoryAllocator.Allocate<uint>(1 << cacheBits, AllocationOptions.Clean) : null;
        using IMemoryOwner<uint>? writerCacheOwner = useColorCache ? memoryAllocator.Allocate<uint>(1 << cacheBits, AllocationOptions.Clean) : null;

        Span<uint> costCacheColors = useColorCache ? costCacheOwner!.GetSpan() : default;
        CostOperator cost = new(bgra, costCacheColors, cacheBits, alphaCosts, redCosts, blueCosts, distanceCosts, literalCosts);
        TokenWriter writer = new(bgra, refsDst, useColorCache ? writerCacheOwner!.GetSpan() : default, cacheBits);
        Lz77Parser.ParseOptimal(memoryAllocator, hashChain.OffsetLength, xSize * ySize, xSize, MinCopyLength, ref cost, ref writer);
        writer.End();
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
        // The color cache has at most 2^11 values, so it comes from the pool. The owner lives for the pass. A new cache holds zeros.
        using IMemoryOwner<uint>? colorCacheOwner = cacheBits > 0 ? memoryAllocator.Allocate<uint>(1 << cacheBits, AllocationOptions.Clean) : null;

        TokenWriter writer = new(bgra, refs, cacheBits > 0 ? colorCacheOwner!.GetSpan() : default, cacheBits);
        Lz77Parser.ParseGreedy(hashChain.OffsetLength, xSize * ySize, MinLength, MinCopyLength, ref writer);
        writer.End();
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
        Buffer2DExtensions.GetPlaneValue(counts, i + 1, ref currentCounts, ref currentCountsStart) = nextCount;
        uint nextPixel = Buffer2DExtensions.GetPlaneValue(bgra, i + 1, ref pixels, ref pixelsStart);
        for (; i >= 0; --i)
        {
            uint pixel = Buffer2DExtensions.GetPlaneValue(bgra, i, ref pixels, ref pixelsStart);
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

            Buffer2DExtensions.GetPlaneValue(counts, i, ref currentCounts, ref currentCountsStart) = nextCount;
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
        Buffer2DExtensions.GetPlaneValue(hashChainOffsetLength, 0, ref entries, ref entriesStart) = 0;
        for (i = 1; i < pixelCount; i++)
        {
            int ind;
            uint bestEntry = Buffer2DExtensions.GetPlaneValue(bestOffsetLength, i, ref bestEntries, ref bestEntriesStart);
            int bestLength = Lz77HashChain.FindLength(bestEntry);
            int bestOffset = 0;
            bool doCompute = true;

            if (bestLength >= MaxLength)
            {
                // A match of the maximum length at an offset of the window needs no new search.
                bestOffset = Lz77HashChain.FindOffset(bestEntry);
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
                // A match of the previous pixel gives a first match one value shorter. Then only the new window offsets need a check.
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
                        || Buffer2DExtensions.GetPlaneValue(bgra, jOffset, ref windowPixels, ref windowPixelsStart)
                        != Buffer2DExtensions.GetPlaneValue(bgra, i, ref pixels, ref pixelsStart))
                    {
                        continue;
                    }

                    // The longest match is the sum of how many times each pixel is repeated.
                    do
                    {
                        int countsJOffset = Buffer2DExtensions.GetPlaneValue(counts, jOffset, ref windowCounts, ref windowCountsStart);
                        int countsJ = Buffer2DExtensions.GetPlaneValue(counts, j, ref currentCounts, ref currentCountsStart);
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
                        && Buffer2DExtensions.GetPlaneValue(bgra, jOffset, ref windowPixels, ref windowPixelsStart)
                        == Buffer2DExtensions.GetPlaneValue(bgra, j, ref pixels, ref pixelsStart));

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
                Buffer2DExtensions.GetPlaneValue(hashChainOffsetLength, i, ref entries, ref entriesStart) = 0;
                bestOffsetPrev = 0;
                bestLengthPrev = 0;
            }
            else
            {
                uint entry = (uint)((bestOffset << Lz77HashChain.MaxLengthBits) | bestLength);
                Buffer2DExtensions.GetPlaneValue(hashChainOffsetLength, i, ref entries, ref entriesStart) = entry;
                bestOffsetPrev = bestOffset;
                bestLengthPrev = bestLength;
            }
        }

        Buffer2DExtensions.GetPlaneValue(hashChainOffsetLength, 0, ref entries, ref entriesStart) = 0;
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
        uint firstPixel = Buffer2DExtensions.GetPlaneValue(bgra, 0, ref pixels, ref pixelsStart);
        tokens[tokenCount++] = CreateSingleLiteral(firstPixel, useColorCache, cacheColors, cacheShift);
        int i = 1;
        while (i < pixelCount)
        {
            PixelOrCopy v;
            int maxLen = Lz77HashChain.MaxFindCopyLength(pixelCount - i);
            int rleLen = Lz77HashChain.FindMatchLength(bgra, i, i - 1, 0, maxLen, ref pixels, ref pixelsStart, ref left, ref leftStart);
            int prevRowLen = i < xSize
                ? 0
                : Lz77HashChain.FindMatchLength(bgra, i, i - xSize, 0, maxLen, ref pixels, ref pixelsStart, ref above, ref aboveStart);

            if (rleLen >= prevRowLen && rleLen >= MinLength)
            {
                v = PixelOrCopy.CreateCopy(1, (ushort)rleLen);

                // The run copies the same pixel, so the color cache does not change.
                i += rleLen;
            }
            else if (prevRowLen >= MinLength)
            {
                v = PixelOrCopy.CreateCopy((uint)xSize, (ushort)prevRowLen);
                if (useColorCache)
                {
                    for (int k = 0; k < prevRowLen; ++k)
                    {
                        ColorCache.Insert(cacheColors, cacheShift, Buffer2DExtensions.GetPlaneValue(bgra, i + k, ref pixels, ref pixelsStart));
                    }
                }

                i += prevRowLen;
            }
            else
            {
                v = CreateSingleLiteral(Buffer2DExtensions.GetPlaneValue(bgra, i, ref pixels, ref pixelsStart), useColorCache, cacheColors, cacheShift);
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
                        ColorCache.Insert(cacheColors, cacheShift, Buffer2DExtensions.GetPlaneValue(bgra, pixelIndex++, ref pixels, ref pixelsStart));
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
    /// Any other distance gets the distance plus 120. The plane code is the zero-based distance symbol of
    /// <see cref="Lz77DistanceCodes.GetSymbol"/> plus one.
    /// </summary>
    /// <param name="xSize">The image width.</param>
    /// <param name="dist">The backward distance in pixels.</param>
    /// <returns>The distance code.</returns>
    public static int DistanceToPlaneCode(int xSize, int dist) => Lz77DistanceCodes.GetSymbol(dist, xSize) + 1;

    /// <summary>
    /// Gives the WebP cost model to the optimal LZ77 parse. The literal costs use the color cache, as the token writer does.
    /// </summary>
    private ref struct CostOperator : ILz77CostOperator
    {
        /// <summary>
        /// The cost factor of a pixel that the color cache holds. The factor is empirical.
        /// </summary>
        private const double CacheCostFactor = 0.68;

        /// <summary>
        /// The cost factor of a literal pixel. The factor is empirical.
        /// </summary>
        private const double LiteralCostFactor = 0.82;

        /// <summary>
        /// The BGRA pixels, at their flat positions.
        /// </summary>
        private readonly Buffer2D<uint> bgra;

        /// <summary>
        /// The entries of the color cache. They are not read when the color cache is disabled.
        /// </summary>
        private readonly Span<uint> cacheColors;

        /// <summary>
        /// The shift of the color cache hash: 32 minus the cache bits.
        /// </summary>
        private readonly int cacheShift;

        /// <summary>
        /// Whether the color cache is enabled.
        /// </summary>
        private readonly bool useColorCache;

        /// <summary>
        /// The alpha cost table of the cost model.
        /// </summary>
        private readonly ReadOnlySpan<double> alphaCosts;

        /// <summary>
        /// The red cost table of the cost model.
        /// </summary>
        private readonly ReadOnlySpan<double> redCosts;

        /// <summary>
        /// The blue cost table of the cost model.
        /// </summary>
        private readonly ReadOnlySpan<double> blueCosts;

        /// <summary>
        /// The distance cost table of the cost model.
        /// </summary>
        private readonly ReadOnlySpan<double> distanceCosts;

        /// <summary>
        /// The literal cost table of the cost model. It holds the green, length prefix and color cache index costs.
        /// </summary>
        private readonly ReadOnlySpan<double> literalCosts;

        /// <summary>
        /// The buffer of the last pixel read. See <see cref="Buffer2DExtensions.GetPlaneValue{T}"/>.
        /// </summary>
        private Span<uint> pixels;

        /// <summary>
        /// The flat position of the first value of <see cref="pixels"/>.
        /// </summary>
        private int pixelsStart;

        /// <summary>
        /// Initializes a new instance of the <see cref="CostOperator"/> struct.
        /// </summary>
        /// <param name="bgra">The BGRA pixels, at their flat positions.</param>
        /// <param name="cacheColors">The entries of a new color cache, or an empty span when the color cache is disabled.</param>
        /// <param name="cacheBits">The number of color cache bits. 0 disables the color cache.</param>
        /// <param name="alphaCosts">The alpha cost table that <see cref="CostModel.Build"/> filled.</param>
        /// <param name="redCosts">The red cost table that <see cref="CostModel.Build"/> filled.</param>
        /// <param name="blueCosts">The blue cost table that <see cref="CostModel.Build"/> filled.</param>
        /// <param name="distanceCosts">The distance cost table that <see cref="CostModel.Build"/> filled.</param>
        /// <param name="literalCosts">The literal cost table that <see cref="CostModel.Build"/> filled.</param>
        public CostOperator(
            Buffer2D<uint> bgra,
            Span<uint> cacheColors,
            int cacheBits,
            ReadOnlySpan<double> alphaCosts,
            ReadOnlySpan<double> redCosts,
            ReadOnlySpan<double> blueCosts,
            ReadOnlySpan<double> distanceCosts,
            ReadOnlySpan<double> literalCosts)
        {
            this.bgra = bgra;
            this.cacheColors = cacheColors;
            this.cacheShift = 32 - cacheBits;
            this.useColorCache = cacheBits > 0;
            this.alphaCosts = alphaCosts;
            this.redCosts = redCosts;
            this.blueCosts = blueCosts;
            this.distanceCosts = distanceCosts;
            this.literalCosts = literalCosts;
        }

        /// <inheritdoc/>
        public double GetLiteralCost(int position)
        {
            // A pixel that the color cache holds costs its cache index. Any other pixel costs its four components and goes into the cache.
            uint color = Buffer2DExtensions.GetPlaneValue(this.bgra, position, ref this.pixels, ref this.pixelsStart);
            int index = this.useColorCache ? ColorCache.Contains(this.cacheColors, this.cacheShift, color) : -1;
            if (index >= 0)
            {
                return CostModel.GetCacheCost(this.literalCosts, (uint)index) * CacheCostFactor;
            }

            if (this.useColorCache)
            {
                ColorCache.Insert(this.cacheColors, this.cacheShift, color);
            }

            return CostModel.GetLiteralCost(this.alphaCosts, this.redCosts, this.blueCosts, this.literalCosts, color) * LiteralCostFactor;
        }

        /// <inheritdoc/>
        /// <remarks>
        /// The WebP cost model gives a copy of length k + 1 the cost of the length prefix of k.
        /// </remarks>
        public readonly double GetLengthCost(int length) => CostModel.GetLengthCost(this.literalCosts, length - 1);

        /// <inheritdoc/>
        /// <remarks>
        /// The WebP cost model counts the plane codes, which are the distance symbols plus one.
        /// </remarks>
        public readonly double GetDistanceCost(int symbol) => CostModel.GetDistanceCost(this.distanceCosts, symbol + 1);
    }

    /// <summary>
    /// Writes the tokens of an LZ77 parse to backward references. A pixel that the color cache holds becomes a cache index token.
    /// </summary>
    private ref struct TokenWriter : ILz77TokenWriter
    {
        /// <summary>
        /// The BGRA pixels, at their flat positions.
        /// </summary>
        private readonly Buffer2D<uint> bgra;

        /// <summary>
        /// The references that receive the tokens.
        /// </summary>
        private readonly Vp8LBackwardReferences refs;

        /// <summary>
        /// The entries of the color cache. They are not read when the color cache is disabled.
        /// </summary>
        private readonly Span<uint> cacheColors;

        /// <summary>
        /// The shift of the color cache hash: 32 minus the cache bits.
        /// </summary>
        private readonly int cacheShift;

        /// <summary>
        /// Whether the color cache is enabled.
        /// </summary>
        private readonly bool useColorCache;

        /// <summary>
        /// The buffer of the last pixel read. See <see cref="Buffer2DExtensions.GetPlaneValue{T}"/>.
        /// </summary>
        private Span<uint> pixels;

        /// <summary>
        /// The flat position of the first value of <see cref="pixels"/>.
        /// </summary>
        private int pixelsStart;

        /// <summary>
        /// The token block that receives the next token.
        /// </summary>
        private Span<PixelOrCopy> tokens;

        /// <summary>
        /// The number of tokens in <see cref="tokens"/>.
        /// </summary>
        private int tokenCount;

        /// <summary>
        /// Initializes a new instance of the <see cref="TokenWriter"/> struct. It starts a write of the references.
        /// </summary>
        /// <param name="bgra">The BGRA pixels, at their flat positions.</param>
        /// <param name="refs">The references that receive the tokens. Their earlier tokens are replaced.</param>
        /// <param name="cacheColors">The entries of a new color cache, or an empty span when the color cache is disabled.</param>
        /// <param name="cacheBits">The number of color cache bits. 0 disables the color cache.</param>
        public TokenWriter(Buffer2D<uint> bgra, Vp8LBackwardReferences refs, Span<uint> cacheColors, int cacheBits)
        {
            this.bgra = bgra;
            this.refs = refs;
            this.cacheColors = cacheColors;
            this.cacheShift = 32 - cacheBits;
            this.useColorCache = cacheBits > 0;

            // Get the token storage one time for each block.
            this.tokens = refs.BeginWrite();
        }

        /// <inheritdoc/>
        public void WriteLiteral(int position)
        {
            uint pixel = Buffer2DExtensions.GetPlaneValue(this.bgra, position, ref this.pixels, ref this.pixelsStart);
            this.Add(CreateSingleLiteral(pixel, this.useColorCache, this.cacheColors, this.cacheShift));
        }

        /// <inheritdoc/>
        public void WriteCopy(int position, int length, int distance)
        {
            // The decoder puts each copied pixel into the color cache, so the encoder does the same.
            if (this.useColorCache)
            {
                for (int k = 0; k < length; k++)
                {
                    uint pixel = Buffer2DExtensions.GetPlaneValue(this.bgra, position + k, ref this.pixels, ref this.pixelsStart);
                    ColorCache.Insert(this.cacheColors, this.cacheShift, pixel);
                }
            }

            this.Add(PixelOrCopy.CreateCopy((uint)distance, (ushort)length));
        }

        /// <summary>
        /// Ends the write of the references. Call it after the parse.
        /// </summary>
        public readonly void End() => this.refs.EndWrite(this.tokenCount);

        /// <summary>
        /// Adds a token. When the block is full, the token goes to the next block.
        /// </summary>
        /// <param name="token">The token.</param>
        private void Add(PixelOrCopy token)
        {
            if (this.tokenCount == this.tokens.Length)
            {
                this.tokens = this.refs.NextBlock();
                this.tokenCount = 0;
            }

            this.tokens[this.tokenCount++] = token;
        }
    }
}
