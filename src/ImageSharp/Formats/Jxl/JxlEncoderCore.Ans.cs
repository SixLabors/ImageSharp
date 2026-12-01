// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl;

/// <summary>
/// Writes entropy-coded streams with ANS, as libjxl does.
/// </summary>
/// <remarks>
/// ANS is the asymmetric numeral system coding of ISO/IEC 18181-1 (JPEG XL core coding system). The decoder reads the tokens in
/// stream order, so the encoder codes them in reverse order and writes the final state first. Each cluster has a normalized
/// distribution of 4096 units and the alias table that <see cref="JxlAnsDecoder"/> builds from it. libjxl uses prefix codes for
/// a stream with fewer than 100 tokens, for forced prefix codes, for the fastest clustering, and for a stream where every context has
/// one symbol; the encoder does the same.
/// </remarks>
internal sealed partial class JxlEncoderCore
{
    /// <summary>
    /// The ANS state at the start of the encoding, and the final state that the decoder checks.
    /// </summary>
    private const uint AnsInitialState = 0x130000;

    /// <summary>
    /// The precision of the reciprocal of a frequency, as in libjxl. With frequencies of at most 4096 and states below 2^32, the
    /// product with the rounded-up reciprocal gives the exact quotient and fits 64 bits.
    /// </summary>
    private const int AnsReciprocalBits = 44;

    /// <summary>
    /// The largest number of bits that one token adds: 16 state bits and 31 extra bits.
    /// </summary>
    private const int AnsMaximumTokenBits = 16 + 31;

    /// <summary>
    /// The smallest number of tokens of a stream that uses ANS, as in libjxl.
    /// </summary>
    private const int AnsMinimumTokenCount = 100;

    /// <summary>
    /// The number of table entries of one ANS cluster: the frequency and the first reverse-map position of each of 256 symbols, the
    /// 64-bit reciprocal of each frequency in 4 entries, then the reverse map of the 4096 states.
    /// </summary>
    private const int AnsClusterTableSize = (6 * 256) + JxlAnsDecoder.ProbabilityTotal;

    /// <summary>
    /// Determines whether a stream uses ANS, as libjxl decides it: the options do not force prefix codes, the clustering is not the
    /// fastest clustering, the stream has at least 100 tokens, and a histogram of a context has more than one symbol.
    /// </summary>
    /// <remarks>
    /// The fastest clustering gives at most 4 clusters, so libjxl stores them with prefix codes. A context with one symbol has zero
    /// entropy. When every context has one symbol, prefix codes store each symbol in zero bits.
    /// </remarks>
    /// <param name="histograms">The histograms of the contexts.</param>
    /// <param name="stride">The number of counts of each histogram.</param>
    /// <param name="tokenCount">The number of tokens.</param>
    /// <param name="options">The entropy options of the stream.</param>
    /// <returns><see langword="true"/> to use ANS; <see langword="false"/> to use prefix codes.</returns>
    private static bool UsesAns(ReadOnlySpan<uint> histograms, int stride, long tokenCount, in JxlEntropyOptions options)
    {
        if (options.ForcePrefixCodes || options.Clustering == JxlClustering.Fastest || tokenCount < AnsMinimumTokenCount)
        {
            return false;
        }

        for (int i = 0; i < histograms.Length; i += stride)
        {
            ReadOnlySpan<uint> histogram = histograms.Slice(i, stride);
            int first = histogram.IndexOfAnyExcept(0U);
            if (first >= 0 && histogram[(first + 1)..].ContainsAnyExcept(0U))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Normalizes the histogram of each cluster, writes its ANS distribution, and builds its encoding tables.
    /// </summary>
    /// <param name="clusters">The counts of each cluster.</param>
    /// <param name="stride">The number of counts of each cluster.</param>
    /// <param name="clusterOrder">The cluster in each position of the stream, or empty for the clusters in order.</param>
    /// <param name="clusterCount">The number of clusters.</param>
    /// <param name="logAlphabetSize">The base-2 logarithm of the ANS table length, 5 to 8.</param>
    /// <param name="strategy">The strategy that gives the precision shifts that the normalization tries.</param>
    /// <param name="tables">Receives <see cref="AnsClusterTableSize"/> entries for each cluster, in stream order.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteAnsDistributions(
        ReadOnlySpan<uint> clusters,
        int stride,
        ReadOnlySpan<byte> clusterOrder,
        int clusterCount,
        int logAlphabetSize,
        JxlAnsHistogramStrategy strategy,
        Span<ushort> tables,
        Span<byte> output)
    {
        int tableLength = 1 << logAlphabetSize;
        int bucketBits = JxlAnsDecoder.ProbabilityBits - logAlphabetSize;
        uint bucketMask = (1U << bucketBits) - 1;
        using IMemoryOwner<ulong> fieldOwner = this.memoryAllocator.Allocate<ulong>(JxlAnsHistogram.MaximumFieldCount);
        using IMemoryOwner<int> frequencyOwner = this.memoryAllocator.Allocate<int>(256 + JxlAnsHistogram.ScratchLength + JxlAnsDecoder.AliasScratchLength);
        using IMemoryOwner<JxlAnsDecoder.Bucket> bucketOwner = this.memoryAllocator.Allocate<JxlAnsDecoder.Bucket>(tableLength);
        Span<ulong> fields = fieldOwner.GetSpan()[..JxlAnsHistogram.MaximumFieldCount];
        Span<int> frequencies = frequencyOwner.GetSpan()[..tableLength];
        Span<int> scratch = frequencyOwner.GetSpan().Slice(256, JxlAnsHistogram.ScratchLength);
        Span<int> aliasScratch = frequencyOwner.GetSpan().Slice(256 + JxlAnsHistogram.ScratchLength, JxlAnsDecoder.AliasScratchLength);
        Span<JxlAnsDecoder.Bucket> buckets = bucketOwner.GetSpan()[..tableLength];

        for (int c = 0; c < clusterCount; c++)
        {
            int cluster = clusterOrder.IsEmpty ? c : clusterOrder[c];
            ReadOnlySpan<uint> histogram = clusters.Slice(cluster * stride, stride);
            int fieldCount = JxlAnsHistogram.Normalize(histogram[..Math.Min(stride, tableLength)], strategy, frequencies, fields, scratch);
            foreach (ulong field in fields[..fieldCount])
            {
                this.WriteBits((int)(field & 255), (uint)(field >> 8), output);
            }

            // The encoder maps each symbol and offset to the state that the decoder maps back to them.
            JxlAnsDecoder.BuildAliasTable(frequencies, buckets, aliasScratch);
            Span<ushort> table = tables.Slice(c * AnsClusterTableSize, AnsClusterTableSize);
            Span<ushort> symbolFrequencies = table[..256];
            Span<ushort> starts = table.Slice(256, 256);
            Span<ulong> reciprocals = MemoryMarshal.Cast<ushort, ulong>(table.Slice(512, 4 * 256));
            Span<ushort> reverse = table[(6 * 256)..];
            int start = 0;
            for (int s = 0; s < tableLength; s++)
            {
                int frequency = frequencies[s];
                symbolFrequencies[s] = (ushort)frequency;
                starts[s] = (ushort)start;
                reciprocals[s] = frequency == 0 ? 0 : ((1UL << AnsReciprocalBits) + (uint)frequency - 1) / (uint)frequency;
                start += frequency;
            }

            for (uint i = 0; i < JxlAnsDecoder.ProbabilityTotal; i++)
            {
                // The same bucket selection as the decoder: below the cutoff the bucket symbol, else the alias symbol.
                int bucketIndex = (int)(i >> bucketBits);
                uint position = i & bucketMask;
                JxlAnsDecoder.Bucket bucket = buckets[bucketIndex];
                bool alias = position >= bucket.Cutoff;
                int symbol = alias ? bucket.AliasSymbol : bucketIndex;
                uint offset = alias ? position + bucket.AliasOffset : position;
                reverse[starts[symbol] + (int)offset] = (ushort)i;
            }
        }
    }

    /// <summary>
    /// Writes the entropy code and the tokens of a stream with one cluster for its values and one for its copy distances, with ANS.
    /// The stream header before the prefix-code bit is already written.
    /// </summary>
    /// <param name="values">The unsigned values, in stream order.</param>
    /// <param name="copies">The start and the length of each copy, in stream order.</param>
    /// <param name="symbolCounts">The counts of the literal tokens and the copy length symbols.</param>
    /// <param name="distanceCounts">The counts of the copy distance tokens.</param>
    /// <param name="distanceToken">The distance token of each copy.</param>
    /// <param name="strategy">The strategy that gives the precision shifts that the normalization tries.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteAnsSampleStream(
        ReadOnlySpan<uint> values,
        ReadOnlySpan<int> copies,
        ReadOnlySpan<uint> symbolCounts,
        ReadOnlySpan<uint> distanceCounts,
        int distanceToken,
        JxlAnsHistogramStrategy strategy,
        Span<byte> output)
    {
        // The copy length symbols start at 224, so a stream with copies needs the 256-symbol table. The 4/2/0 tokens fit 128 symbols.
        bool useCopies = !copies.IsEmpty;
        int logAlphabetSize = useCopies ? 8 : 7;
        this.WriteBits(1, 0, output); // ANS.
        this.WriteBits(2, (uint)(logAlphabetSize - 5), output);
        uint configuration = JxlHybridUint.Split420.GetConfigurationBits(logAlphabetSize, out int configurationBitCount);
        this.WriteBits(configurationBitCount, configuration, output);
        if (useCopies)
        {
            // The distances use the configuration 0/0/0.
            configuration = JxlHybridUint.Zero.GetConfigurationBits(logAlphabetSize, out configurationBitCount);
            this.WriteBits(configurationBitCount, configuration, output);
        }

        using IMemoryOwner<ushort> tableOwner = this.memoryAllocator.Allocate<ushort>(2 * AnsClusterTableSize);
        Span<ushort> tables = tableOwner.GetSpan()[..(2 * AnsClusterTableSize)];
        this.WriteAnsDistributions(symbolCounts[..256], 256, [], 1, logAlphabetSize, strategy, tables, output);
        if (useCopies)
        {
            this.WriteAnsDistributions(distanceCounts, distanceCounts.Length, [], 1, logAlphabetSize, strategy, tables[AnsClusterTableSize..], output);
        }

        // A copy gives its length token in cluster 0 and its distance token in cluster 1. The coder visits the values in reverse order,
        // so it visits the copies from the last one.
        int copyCount = copies.Length / 2;
        int copiedValues = 0;
        for (int c = 0; c < copyCount; c++)
        {
            copiedValues += copies[(2 * c) + 1];
        }

        int tokenCount = values.Length - copiedValues + (2 * copyCount);
        int wordCount = (int)(((long)tokenCount * AnsMaximumTokenBits / 32) + 2);
        using IMemoryOwner<uint> wordOwner = this.memoryAllocator.Allocate<uint>(wordCount);
        Span<uint> words = wordOwner.GetSpan()[..wordCount];
        int firstWord = wordCount;
        ulong low = 0;
        int lowBits = 0;
        uint state = AnsInitialState;
        ReadOnlySpan<ushort> literalTable = tables[..AnsClusterTableSize];
        ReadOnlySpan<ushort> distanceTable = tables.Slice(AnsClusterTableSize, AnsClusterTableSize);
        int copy = copyCount - 1;
        int copyEnd = copy >= 0 ? copies[2 * copy] + copies[(2 * copy) + 1] : -1;
        for (int i = values.Length - 1; i >= 0;)
        {
            if (i == copyEnd - 1)
            {
                int run = copies[(2 * copy) + 1];
                JxlHybridUint.Zero.Encode((uint)(run - CopyMinimumLength), out uint lengthToken, out int lengthBitCount, out uint lengthBits);
                PutAnsSymbol(distanceTable, distanceToken, 0, 0, ref state, ref low, ref lowBits, words, ref firstWord);
                PutAnsSymbol(
                    literalTable, CopySymbolStart + (int)lengthToken, lengthBits, lengthBitCount, ref state, ref low, ref lowBits, words, ref firstWord);

                i -= run;
                copy--;
                copyEnd = copy >= 0 ? copies[2 * copy] + copies[(2 * copy) + 1] : -1;
                continue;
            }

            JxlHybridUint.Encode420(values[i], out uint token, out int bitCount, out uint extraBits);
            PutAnsSymbol(literalTable, (int)token, extraBits, bitCount, ref state, ref low, ref lowBits, words, ref firstWord);
            i--;
        }

        this.WriteAnsBits(state, low, lowBits, words[firstWord..], output);
    }

    /// <summary>
    /// Packs one ANS token: the extra bits in bits 0 to 31, their count in bits 32 to 39, the symbol in bits 40 to 47 and the cluster in
    /// bits 48 to 55.
    /// </summary>
    /// <param name="cluster">The cluster.</param>
    /// <param name="symbol">The symbol, less than 256.</param>
    /// <param name="extraBits">The extra bits.</param>
    /// <param name="extraBitCount">The number of extra bits, at most 31.</param>
    /// <returns>The packed token.</returns>
    private static ulong PackAnsToken(int cluster, int symbol, uint extraBits, int extraBitCount)
        => extraBits | ((ulong)(uint)extraBitCount << 32) | ((ulong)(uint)symbol << 40) | ((ulong)(uint)cluster << 48);

    /// <summary>
    /// Writes the tokens of one ANS stream. The coder visits the tokens in reverse order and puts the bits of each token before the
    /// bits of the tokens after it. Then it writes the final state and the collected bits in stream order, as libjxl does.
    /// </summary>
    /// <param name="tokens">The packed tokens, in stream order. <see cref="PackAnsToken"/> gives the layout.</param>
    /// <param name="tables">The encoding tables of the clusters.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteAnsTokens(ReadOnlySpan<ulong> tokens, ReadOnlySpan<ushort> tables, Span<byte> output)
    {
        // The collected bits fill 32-bit words from the end of the buffer. The low register holds the bits before the stored words.
        int wordCount = (int)(((long)tokens.Length * AnsMaximumTokenBits / 32) + 2);
        using IMemoryOwner<uint> wordOwner = this.memoryAllocator.Allocate<uint>(wordCount);
        Span<uint> words = wordOwner.GetSpan()[..wordCount];
        int firstWord = wordCount;
        ulong low = 0;
        int lowBits = 0;
        uint state = AnsInitialState;

        for (int i = tokens.Length - 1; i >= 0; i--)
        {
            ulong token = tokens[i];
            ReadOnlySpan<ushort> table = tables.Slice((int)((token >> 48) & 255) * AnsClusterTableSize, AnsClusterTableSize);
            PutAnsSymbol(table, (int)((token >> 40) & 255), (uint)token, (int)((token >> 32) & 255), ref state, ref low, ref lowBits, words, ref firstWord);
        }

        this.WriteAnsBits(state, low, lowBits, words[firstWord..], output);
    }

    /// <summary>
    /// Codes one symbol and its extra bits in reverse order, as libjxl does.
    /// </summary>
    /// <param name="table">The encoding table of the cluster of the symbol.</param>
    /// <param name="symbol">The symbol.</param>
    /// <param name="extraBits">The extra bits of the value.</param>
    /// <param name="extraBitCount">The number of extra bits.</param>
    /// <param name="state">The ANS state.</param>
    /// <param name="low">The low register of the collected bits.</param>
    /// <param name="lowBits">The number of bits in the low register.</param>
    /// <param name="words">The stored words of the collected bits, filled from the end.</param>
    /// <param name="firstWord">The index of the first stored word.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void PutAnsSymbol(
        ReadOnlySpan<ushort> table,
        int symbol,
        uint extraBits,
        int extraBitCount,
        ref uint state,
        ref ulong low,
        ref int lowBits,
        Span<uint> words,
        ref int firstWord)
    {
        uint frequency = table[symbol];

        // The decoder reads the state bits of a token, then its extra bits. In reverse order, the extra bits go in first.
        PrependBits(extraBits, extraBitCount, ref low, ref lowBits, words, ref firstWord);

        // The state gives 16 bits when the update would grow it past 32 bits. Then the decoder reads those bits back.
        if ((state >> (32 - JxlAnsDecoder.ProbabilityBits)) >= frequency)
        {
            PrependBits(state & 0xFFFF, 16, ref low, ref lowBits, words, ref firstWord);
            state >>= 16;
        }

        // The quotient and the remainder of the state by the frequency, with the reciprocal in place of a division.
        ulong reciprocal = MemoryMarshal.Cast<ushort, ulong>(table.Slice(512, 4 * 256))[symbol];
        uint quotient = (uint)((state * reciprocal) >> AnsReciprocalBits);
        uint remainder = state - (quotient * frequency);
        state = (quotient << JxlAnsDecoder.ProbabilityBits) + table[(6 * 256) + table[256 + symbol] + (int)remainder];
    }

    /// <summary>
    /// Writes the final ANS state, then the collected bits in stream order.
    /// </summary>
    /// <param name="state">The final state.</param>
    /// <param name="low">The low register of the collected bits.</param>
    /// <param name="lowBits">The number of bits in the low register.</param>
    /// <param name="words">The stored words of the collected bits, in stream order.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteAnsBits(uint state, ulong low, int lowBits, ReadOnlySpan<uint> words, Span<byte> output)
    {
        this.WriteBits(16, state & 0xFFFF, output);
        this.WriteBits(16, state >> 16, output);
        this.WriteBits(lowBits, (uint)low, output);
        foreach (uint word in words)
        {
            this.WriteBits(32, word, output);
        }
    }

    /// <summary>
    /// Puts bits before the collected bits. The collected bits are the low register, then the stored words in stream order.
    /// </summary>
    /// <param name="value">The bits, least-significant bit first.</param>
    /// <param name="count">The number of bits, at most 31.</param>
    /// <param name="low">The low register. Fewer than 32 bits are in it before and after the call.</param>
    /// <param name="lowBits">The number of bits in the low register.</param>
    /// <param name="words">The stored words, filled from the end.</param>
    /// <param name="firstWord">The index of the first stored word.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void PrependBits(uint value, int count, ref ulong low, ref int lowBits, Span<uint> words, ref int firstWord)
    {
        // The new bits go below the register bits. When the register has 32 or more bits, its top 32 bits are the bits just before the
        // stored words, so they become the new first word.
        low = (low << count) | value;
        lowBits += count;
        if (lowBits >= 32)
        {
            lowBits -= 32;
            words[--firstWord] = (uint)(low >> lowBits);
            low &= (1UL << lowBits) - 1;
        }
    }
}
