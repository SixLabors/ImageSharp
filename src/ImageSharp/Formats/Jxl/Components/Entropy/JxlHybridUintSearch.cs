// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Formats.Jxl.Components.ColorConverters;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;

/// <summary>
/// Chooses the hybrid integer configuration of each cluster of an entropy-coded stream, as libjxl does.
/// </summary>
/// <remarks>
/// <see cref="JxlHybridUintMethod.None"/> gives each cluster the configuration 4/2/0, and <see cref="JxlHybridUintMethod.ContextMap"/>
/// gives each cluster the configuration 2/0/1. <see cref="JxlHybridUintMethod.Fast"/> tries 4 configurations and
/// <see cref="JxlHybridUintMethod.Best"/> tries 28. For each cluster, the search makes the tokens of the cluster values with each
/// configuration. It keeps the configuration with the smallest cost: the ANS cost of the token histogram, plus the literal bits, plus
/// an estimate of the bits of the configuration. libjxl uses the ANS cost also for a stream with prefix codes, so the search does too.
/// </remarks>
internal static class JxlHybridUintSearch
{
    /// <summary>
    /// The flag in a context entry that marks the value of a copy length. The other bits are the context.
    /// </summary>
    public const uint CopyLengthFlag = 1U << 31;

    /// <summary>
    /// The number of counts of the token scratch histograms: the ANS alphabet of 256 symbols. A literal token of a searched
    /// configuration is below it.
    /// </summary>
    private const int HistogramStride = 256;

    /// <summary>
    /// The number of partial histograms of <see cref="AddTokens"/>.
    /// </summary>
    private const int PartialHistogramCount = 4;

    /// <summary>
    /// The number of values that <see cref="AddTokens"/> converts to tokens before it counts them. It is a multiple of
    /// <see cref="PartialHistogramCount"/>, so each token keeps the partial histogram of its value position.
    /// </summary>
    private const int TokenChunkLength = 64;

    /// <summary>
    /// Gets the configurations of <see cref="JxlHybridUintMethod.Fast"/> as the split exponent, the leading bits and the trailing bits of
    /// each: the default 4/2/0, 4/1/2 with parity, 0/0/0 for the smallest histograms, and 2/0/1 for context maps.
    /// </summary>
    private static ReadOnlySpan<byte> FastConfigurations => [4, 2, 0, 4, 1, 2, 0, 0, 0, 2, 0, 1];

    /// <summary>
    /// Gets the configurations of <see cref="JxlHybridUintMethod.Best"/> as the split exponent, the leading bits and the trailing bits of
    /// each. The splits 4, 5 and 3 come with less precise leading bits, a sign bit or a sign and parity bits. Then come configurations
    /// for near-lossless residuals, 0/0/0, 2/0/1 for context maps, and the direct configurations from 7/0/0 to 12/0/0.
    /// </summary>
    private static ReadOnlySpan<byte> BestConfigurations =>
    [
        4, 2, 0, 4, 1, 0, 4, 2, 1, 4, 2, 2, 4, 1, 2,
        5, 2, 0, 5, 1, 0, 5, 2, 1, 5, 2, 2, 5, 1, 2,
        3, 2, 0, 3, 1, 0, 3, 2, 1, 3, 1, 2,
        4, 1, 3, 5, 1, 4, 5, 2, 3, 6, 1, 5, 6, 2, 4, 6, 0, 0,
        0, 0, 0, 2, 0, 1, 7, 0, 0, 8, 0, 0, 9, 0, 0, 10, 0, 0, 11, 0, 0, 12, 0, 0
    ];

    /// <summary>
    /// Gets the configuration 2/0/1 of <see cref="JxlHybridUintMethod.ContextMap"/>: values below 4 are direct, and each larger token
    /// keeps the lowest value bit.
    /// </summary>
    public static JxlHybridUint ContextMapConfiguration { get; } = new(2, 0, 1);

    /// <summary>
    /// Chooses the hybrid integer configuration of each cluster and gives the token histograms of the chosen configurations.
    /// </summary>
    /// <param name="method">The search method.</param>
    /// <param name="values">The value of each token of the stream, in any order.</param>
    /// <param name="contexts">
    /// The context of each token, or empty when all tokens use context 0. <see cref="CopyLengthFlag"/> marks a token whose value is a copy
    /// length less the shortest copy length.
    /// </param>
    /// <param name="contextMap">The cluster of each context.</param>
    /// <param name="usePrefixCodes">Whether the stream uses prefix codes. Otherwise it uses ANS.</param>
    /// <param name="streaming">
    /// Whether the stream uses the histogram parameters of the libjxl streaming mode. Then no method searches, and ANS uses 8 bits.
    /// </param>
    /// <param name="copyLengthConfiguration">The configuration of the copy lengths. The search does not change it.</param>
    /// <param name="minimumCopySymbol">The first copy length symbol, or <see cref="uint.MaxValue"/> for a stream without copies.</param>
    /// <param name="allocator">The allocator of the scratch memory.</param>
    /// <param name="stride">
    /// The number of counts of each cluster histogram. It holds the copy length symbols: at least the first copy length symbol plus the
    /// copy length tokens for a stream with copies, else 256.
    /// </param>
    /// <param name="histograms">
    /// The <paramref name="stride"/> counts of each cluster. On input, the counts of the tokens with the configuration 4/2/0 and of
    /// the copy length symbols. For <see cref="JxlHybridUintMethod.Fast"/> and <see cref="JxlHybridUintMethod.Best"/>, each cluster with a
    /// chosen configuration receives the counts of the tokens with that configuration and of the copy length symbols. The other methods
    /// do not change the counts.
    /// </param>
    /// <param name="configurations">Receives the configuration of each cluster. The length is the number of clusters.</param>
    /// <returns>
    /// The base-2 logarithm of the alphabet size: 15 for prefix codes. For ANS, the smallest value from 5 that holds the largest symbol of
    /// the searched histograms, else 8 in the streaming mode or for a stream with copies, and 7 for a stream without copies.
    /// </returns>
    public static int ChooseConfigurations(
        JxlHybridUintMethod method,
        ReadOnlySpan<uint> values,
        ReadOnlySpan<uint> contexts,
        ReadOnlySpan<byte> contextMap,
        bool usePrefixCodes,
        bool streaming,
        JxlHybridUint copyLengthConfiguration,
        uint minimumCopySymbol,
        MemoryAllocator allocator,
        int stride,
        Span<uint> histograms,
        Span<JxlHybridUint> configurations)
    {
        const int prefixAlphabetBits = 15;

        // The fixed methods give every cluster one configuration, and the histograms that the caller counted with it stay valid.
        // libjxl also uses 4/2/0 for each cluster of the searched methods when no configuration of the list fits the alphabet. In
        // the streaming mode, libjxl does not search and keeps the default configuration.
        configurations.Fill(method == JxlHybridUintMethod.ContextMap ? ContextMapConfiguration : JxlHybridUint.Split420);
        if (streaming || (method != JxlHybridUintMethod.Fast && method != JxlHybridUintMethod.Best))
        {
            return usePrefixCodes ? prefixAlphabetBits : streaming || minimumCopySymbol != uint.MaxValue ? 8 : 7;
        }

        // The values of each cluster go together, and after them the copy lengths of each cluster. Group g holds the values of cluster
        // g, and group clusterCount + g the copy lengths of cluster g. The integer scratch holds the group offsets, the write position
        // of each group and the scratch of the ANS cost. The unsigned scratch holds the largest value of each group, the grouped values,
        // the partial histograms and the histogram of one configuration.
        int clusterCount = configurations.Length;
        int groupCount = 2 * clusterCount;
        int partialLength = PartialHistogramCount * HistogramStride;
        using IMemoryOwner<int> integerOwner = allocator.Allocate<int>((2 * groupCount) + 1 + JxlAnsHistogram.ScratchLength, AllocationOptions.Clean);
        using IMemoryOwner<uint> valueOwner = allocator.Allocate<uint>(groupCount + values.Length + partialLength + HistogramStride);
        using IMemoryOwner<ulong> fieldOwner = allocator.Allocate<ulong>(JxlAnsHistogram.MaximumFieldCount);
        Span<int> integers = integerOwner.GetSpan();
        Span<int> offsets = integers[..(groupCount + 1)];
        Span<int> positions = integers.Slice(groupCount + 1, groupCount);
        Span<int> costScratch = integers.Slice((2 * groupCount) + 1, JxlAnsHistogram.ScratchLength);
        Span<uint> unsignedScratch = valueOwner.GetSpan();
        Span<uint> maxima = unsignedScratch[..groupCount];
        Span<uint> grouped = unsignedScratch.Slice(groupCount, values.Length);
        Span<uint> partials = unsignedScratch.Slice(groupCount + values.Length, partialLength);
        Span<uint> candidate = unsignedScratch.Slice(groupCount + values.Length + partialLength, HistogramStride);
        Span<ulong> fields = fieldOwner.GetSpan()[..JxlAnsHistogram.MaximumFieldCount];

        // The first pass counts the values of each group and finds the largest value of each group. The positions hold the counts.
        maxima.Clear();
        for (int i = 0; i < values.Length; i++)
        {
            uint context = contexts.IsEmpty ? 0U : contexts[i];
            int group = contextMap[(int)(context & ~CopyLengthFlag)] + ((int)(context >> 31) * clusterCount);
            positions[group]++;
            maxima[group] = Math.Max(maxima[group], values[i]);
        }

        for (int g = 0; g < groupCount; g++)
        {
            offsets[g + 1] = offsets[g] + positions[g];
        }

        // The second pass puts each value at the write position of its group.
        offsets[..groupCount].CopyTo(positions);
        for (int i = 0; i < values.Length; i++)
        {
            uint context = contexts.IsEmpty ? 0U : contexts[i];
            int group = contextMap[(int)(context & ~CopyLengthFlag)] + ((int)(context >> 31) * clusterCount);
            grouped[positions[group]++] = values[i];
        }

        ReadOnlySpan<byte> list = method == JxlHybridUintMethod.Best ? BestConfigurations : FastConfigurations;
        int maximumSymbol = 0;
        for (int c = 0; c < clusterCount; c++)
        {
            ReadOnlySpan<uint> clusterValues = grouped[offsets[c]..offsets[c + 1]];
            Span<uint> histogram = histograms.Slice(c * stride, stride);
            float bestCost = float.MaxValue;
            for (int i = 0; i < list.Length; i += 3)
            {
                JxlHybridUint configuration = new(list[i], list[i + 1], list[i + 2]);

                // The token of the largest value with all trailing bits set is the largest token of the cluster, because a larger
                // value has a token at least as large in its leading-one position and leading bits. A configuration is valid only when
                // that token is in the ANS alphabet and below the copy length symbols.
                configuration.Encode(maxima[c], out uint lastToken, out _, out _);
                lastToken |= (1U << configuration.LowBits) - 1;
                if (lastToken >= HistogramStride || lastToken >= minimumCopySymbol)
                {
                    continue;
                }

                int symbolCount = (int)lastToken + 1;
                candidate[..symbolCount].Clear();
                AddTokens(clusterValues, configuration, 0, symbolCount, partials, candidate);

                // The literal bits of a token are the same for each value of the token, so the token counts give their sum.
                long extraBits = 0;
                for (int token = 0; token < symbolCount; token++)
                {
                    extraBits += candidate[token] * (long)configuration.GetExtraBitCount((uint)token);
                }

                // The cost of the stored configuration is the bits of the leading width and of the trailing width. libjxl leaves out the
                // bits of the split exponent, which depend on the alphabet. The float sums keep the libjxl order and rounding.
                float cost = JxlAnsHistogram.GetPopulationCost(candidate[..symbolCount], fields, costScratch);
                cost += extraBits;
                cost += 32 - BitOperations.LeadingZeroCount((uint)configuration.SplitExponent);
                cost += 32 - BitOperations.LeadingZeroCount((uint)(configuration.SplitExponent - configuration.HighBits));
                if (cost < bestCost)
                {
                    bestCost = cost;
                    configurations[c] = configuration;
                    candidate[..symbolCount].CopyTo(histogram);
                    histogram[symbolCount..].Clear();
                }
            }

            // The copy lengths of the cluster use their own configuration, after the copy length symbols. A cluster without a chosen
            // configuration keeps its input counts, which already hold the copy length symbols.
            int lengthStart = offsets[clusterCount + c];
            int lengthEnd = offsets[clusterCount + c + 1];
            if (bestCost != float.MaxValue && lengthEnd > lengthStart)
            {
                copyLengthConfiguration.Encode(maxima[clusterCount + c], out uint lastLengthToken, out _, out _);
                lastLengthToken |= (1U << copyLengthConfiguration.LowBits) - 1;
                AddTokens(grouped[lengthStart..lengthEnd], copyLengthConfiguration, (int)minimumCopySymbol, (int)lastLengthToken + 1, partials, histogram);
            }

            maximumSymbol = Math.Max(maximumSymbol, histogram.LastIndexOfAnyExcept(0U));
        }

        if (usePrefixCodes)
        {
            return prefixAlphabetBits;
        }

        // The ANS header stores the logarithm less 5, so the smallest alphabet has 32 symbols.
        int logAlphabetSize = 5;
        while (maximumSymbol >= 1 << logAlphabetSize)
        {
            logAlphabetSize++;
        }

        return logAlphabetSize;
    }

    /// <summary>
    /// Adds the tokens of one block to four partial histograms. Token k of the block goes to partial histogram k mod 4.
    /// </summary>
    /// <remarks>
    /// Equal tokens of adjacent values go to different counters, so their increments do not wait for each other. The caller adds the
    /// partial histograms together when it needs the totals.
    /// </remarks>
    /// <param name="tokens">The tokens of the block. Each token is less than <paramref name="stride"/>.</param>
    /// <param name="partials">The four partial histograms, one after the other.</param>
    /// <param name="stride">The number of counts of one partial histogram.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void AddPartialCounts(ReadOnlySpan<uint> tokens, Span<uint> partials, int stride)
    {
        ref uint token = ref MemoryMarshal.GetReference(tokens);
        ref uint counts = ref MemoryMarshal.GetReference(partials);
        for (nuint k = 0; k < (uint)tokens.Length; k++)
        {
            Unsafe.Add(ref counts, ((k & 3) * (nuint)stride) + Unsafe.Add(ref token, k))++;
        }
    }

    /// <summary>
    /// Adds the tokens of values with a configuration to a histogram.
    /// </summary>
    /// <remarks>
    /// <see cref="JxlSampleConverter.Encode{TSource, TDestination, TOperator}"/> converts each chunk of values to tokens with the vector
    /// forms of <see cref="JxlHybridUint.Encode(Vector128{uint}, out Vector128{uint}, out Vector128{uint}, out Vector128{uint})"/>. The
    /// token counts then go to four partial histograms by position, so that equal tokens of adjacent values do not wait for the same
    /// counter.
    /// </remarks>
    /// <param name="values">The values.</param>
    /// <param name="configuration">The configuration of the values.</param>
    /// <param name="symbolOffset">The symbol of token 0 in the histogram.</param>
    /// <param name="symbolCount">The number of tokens: one more than the largest token. The offset plus the count fits the histogram.</param>
    /// <param name="partials">Scratch for <see cref="PartialHistogramCount"/> partial histograms of <see cref="HistogramStride"/> counts.</param>
    /// <param name="histogram">The histogram that receives the token counts.</param>
    private static void AddTokens(
        ReadOnlySpan<uint> values,
        JxlHybridUint configuration,
        int symbolOffset,
        int symbolCount,
        Span<uint> partials,
        Span<uint> histogram)
    {
        for (int p = 0; p < PartialHistogramCount; p++)
        {
            partials.Slice(p * HistogramStride, symbolCount).Clear();
        }

        // Each chunk starts at a multiple of 4, so token k of a chunk has the partial histogram of its value position.
        InlineArray64<uint> tokenStorage = default;
        Span<uint> tokens = tokenStorage;
        TokenOperator operation = new(configuration);
        for (int start = 0; start < values.Length; start += TokenChunkLength)
        {
            ReadOnlySpan<uint> chunk = values.Slice(start, Math.Min(TokenChunkLength, values.Length - start));
            Span<uint> chunkTokens = tokens[..chunk.Length];
            JxlSampleConverter.Encode(chunk, chunkTokens, operation);
            AddPartialCounts(chunkTokens, partials, HistogramStride);
        }

        for (int token = 0; token < symbolCount; token++)
        {
            histogram[symbolOffset + token] += partials[token]
                + partials[HistogramStride + token]
                + partials[(2 * HistogramStride) + token]
                + partials[(3 * HistogramStride) + token];
        }
    }

    /// <summary>
    /// Replaces values with their tokens in one hybrid integer configuration.
    /// </summary>
    /// <remarks>
    /// Each uint lane holds one value. The vector forms of the configuration give the scalar token in each lane.
    /// </remarks>
    private readonly struct TokenOperator : JxlSampleConverter.IConversionOperator<uint, uint>
    {
        /// <summary>
        /// The configuration of the values.
        /// </summary>
        private readonly JxlHybridUint configuration;

        /// <summary>
        /// Initializes a new instance of the <see cref="TokenOperator"/> struct.
        /// </summary>
        /// <param name="configuration">The configuration of the values.</param>
        public TokenOperator(JxlHybridUint configuration) => this.configuration = configuration;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Invoke(uint value)
        {
            this.configuration.Encode(value, out uint token, out _, out _);
            return token;
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector128<uint> Invoke(Vector128<uint> value)
        {
            this.configuration.Encode(value, out Vector128<uint> token, out _, out _);
            return token;
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector256<uint> Invoke(Vector256<uint> value)
        {
            this.configuration.Encode(value, out Vector256<uint> token, out _, out _);
            return token;
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector512<uint> Invoke(Vector512<uint> value)
        {
            this.configuration.Encode(value, out Vector512<uint> token, out _, out _);
            return token;
        }
    }
}
