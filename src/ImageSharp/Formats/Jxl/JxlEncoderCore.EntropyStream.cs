// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Buffers.Binary;
using System.Numerics.Tensors;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Compression;
using SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl;

/// <summary>
/// Writes one entropy-coded stream with the entropy options of its stream type, as libjxl codes one stream.
/// </summary>
/// <remarks>
/// The stream format is the entropy coding of ISO/IEC 18181-1 (JPEG XL core coding system), annex C. The copy searches use the shared
/// LZ77 owners <see cref="Lz77HashChain"/> and <see cref="Lz77Parser"/>. The best clustering uses <see cref="HistogramPairMerger"/>, and
/// the hybrid integer search uses <see cref="JxlHybridUintSearch"/>.
/// </remarks>
internal sealed partial class JxlEncoderCore
{
    /// <summary>
    /// The largest number of clusters of the fast and the best clustering, as libjxl limits a context map.
    /// </summary>
    private const int MaximumFastClusterCount = 128;

    /// <summary>
    /// The number of counts of each histogram of a stream without copies: the ANS alphabet of 256 symbols. Each literal token of a
    /// configuration of the hybrid integer search is less than it.
    /// </summary>
    private const int LiteralSymbolStride = 256;

    /// <summary>
    /// The number of candidates of the greedy copy search at each position: the match one row above, the match at distance 1, and the
    /// three newest positions with the same hash, as the libjxl greedy search compares three positions.
    /// </summary>
    private const int GreedyCopyCandidates = 5;

    /// <summary>
    /// The number of candidates of the optimal copy search at each position: the match one row above, the match at distance 1, and 256
    /// positions of the hash chain, as the libjxl optimal search follows a chain of 256 positions.
    /// </summary>
    private const int OptimalCopyCandidates = 258;

    /// <summary>
    /// The configuration of the copy length tokens of the fixed greedy cost: 1/0/0.
    /// </summary>
    private static readonly JxlHybridUint GreedyLengthConfiguration = new(1, 0, 0);

    /// <summary>
    /// The configuration of the distance symbol tokens of the fixed greedy cost: 7/0/0.
    /// </summary>
    private static readonly JxlHybridUint GreedyDistanceConfiguration = new(7, 0, 0);

    /// <summary>
    /// Gets the fixed cost in bits of a copy length token of the configuration 1/0/0, as libjxl estimates it for the greedy copy search.
    /// A token past the end uses the last cost.
    /// </summary>
    private static ReadOnlySpan<float> GreedyLengthTokenBits =>
    [
        2.797667318563126F, 3.213177690381199F, 2.5706009246743737F, 2.408392498667534F, 2.829649191872326F, 3.3923087753324577F,
        4.029267451554331F, 4.415576699706408F, 4.509357574741465F, 9.21481543803004F, 10.020590190114898F, 11.858671627804766F,
        12.45853300490526F, 11.713105831990857F, 12.561996324849314F, 13.775477692278367F, 13.174027068768641F
    ];

    /// <summary>
    /// Gets the fixed cost in bits of a distance symbol token of the configuration 7/0/0, as libjxl estimates it for the greedy copy
    /// search. A token past the end uses the last cost.
    /// </summary>
    private static ReadOnlySpan<float> GreedyDistanceTokenBits =>
    [
        6.368282626312716F, 5.680793277090298F, 8.347404197105247F, 7.641619201599141F, 6.914328374119438F, 7.959808291537444F,
        8.70023120759855F, 8.71378518934703F, 9.379132523982769F, 9.110472749092708F, 9.159029569270908F, 9.430936766731973F,
        7.278284055315169F, 7.8278514904267755F, 10.026641158289236F, 9.976049229827066F, 9.64351607048908F, 9.563403863480442F,
        10.171474111762747F, 10.45950155077234F, 9.994813912104219F, 10.322524683741156F, 8.465808729388186F, 8.756254166066853F,
        10.160930174662234F, 10.247329273413435F, 10.04090403724809F, 10.129398517544082F, 9.342311691539546F, 9.07608009102374F,
        10.104799540677513F, 10.378079384990906F, 10.165828974075072F, 10.337595322341553F, 7.940557464567944F, 10.575665823319431F,
        11.023344321751955F, 10.736144698831827F, 11.118277044595054F, 7.468468230648442F, 10.738305230932939F, 10.906980780216568F,
        10.163468216353817F, 10.17805759656433F, 11.167283670483565F, 11.147050200274544F, 10.517921919244333F, 10.651764778156886F,
        10.17074446448919F, 11.217636876224745F, 11.261630721139484F, 11.403140815247259F, 10.892472096873417F, 11.1859607804481F,
        8.017346947551262F, 7.895143720278828F, 11.036577113822025F, 11.170562110315794F, 10.326988722591086F, 10.40872184751056F,
        11.213498225466386F, 11.30580635516863F, 10.672272515665442F, 10.768069466228063F, 11.145257364153565F, 11.64668307145549F,
        10.593156194627339F, 11.207499484844943F, 10.767517766396908F, 10.826629811407042F, 10.737764794499988F, 10.6200448518045F,
        10.191315385198092F, 8.468384171390085F, 11.731295299170432F, 11.824619886654398F, 10.41518844301179F, 10.16310536548649F,
        10.539423685097576F, 10.495136599328031F, 10.469112847728267F, 11.72057686174922F, 10.910326337834674F, 11.378921834673758F,
        11.847759036098536F, 11.92071647623854F, 10.810628276345282F, 11.008601085273893F, 11.910326337834674F, 11.949212023423133F,
        11.298614839104337F, 11.611603659010392F, 10.472930394619985F, 11.835564720850282F, 11.523267392285337F, 12.01055816679611F,
        8.413029688994023F, 11.895784139536406F, 11.984679534970505F, 11.220654278717394F, 11.716311684833672F, 10.61036646226114F,
        10.89849965960364F, 10.203762898863669F, 10.997560826267238F, 11.484217379438984F, 11.792836176993665F, 12.24310468755171F,
        11.464858097919262F, 12.212747017409377F, 11.425595666074955F, 11.572048533398757F, 12.742093965163013F, 11.381874288645637F,
        12.191870445817015F, 11.683156920035426F, 11.152442115262197F, 11.90303691580457F, 11.653292787169159F, 11.938615382266098F,
        16.970641701570223F, 16.853602280380002F, 17.26240782594733F, 16.644655390108507F, 17.14310889757499F, 16.910935455445955F,
        17.505678976959697F, 17.213498225466388F, 2.4162310293553024F, 3.494587244462329F, 3.5258600986408344F, 3.4959806589517095F,
        3.098390886949687F, 3.343454654302911F, 3.588847442290287F, 4.14614790111827F, 5.152948641990529F, 7.433696808092598F,
        9.716311684833672F
    ];

    /// <summary>
    /// Writes one entropy-coded stream with the entropy options of its stream type: the stream header with the entropy code, then the
    /// values.
    /// </summary>
    /// <param name="options">The entropy options of the stream type.</param>
    /// <param name="values">
    /// The unsigned values, in stream order. Only the samples of a modular stream with a local tree can be empty: the global stream codes
    /// no channel when all channels are larger than a group. Then the code has one empty cluster with prefix codes.
    /// </param>
    /// <param name="contexts">The context of each value, or empty when all values use context 0.</param>
    /// <param name="contextCount">The number of contexts of the stream syntax.</param>
    /// <param name="distanceMultiplier">The row width of the stream for the short copy distances, or 0 for a stream without rows.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteSampleStream(
        in JxlEntropyOptions options,
        ReadOnlySpan<uint> values,
        ReadOnlySpan<uint> contexts,
        int contextCount,
        int distanceMultiplier,
        Span<byte> output)
    {
        // One stream is the shortest list of streams that share a code. The header with the code comes first, then the tokens.
        using EntropyStreams streams = this.WriteStreamsCode(options, values, contexts, contextCount, [0, values.Length], [distanceMultiplier], output);
        this.WriteStreamTokens(streams, 0, values, contexts, output);
    }

    /// <summary>
    /// Builds the entropy code that one or more streams share and writes the stream header with the code. The result keeps the tokens of
    /// each stream for <see cref="WriteStreamTokens"/>.
    /// </summary>
    /// <remarks>
    /// This method follows libjxl for a list of streams. It counts the 4/2/0 tokens of each context in all streams, and the copy search of
    /// the options selects copies inside each stream: a copy never crosses a stream boundary, because each stream starts a new decoder
    /// history. libjxl keeps the copies of all streams only when they save more than 0.2 bits for each value plus 16 bits. The histograms
    /// of the contexts, with the copy lengths and the copy distances, go to clusters. The streams use prefix codes for forced prefix codes,
    /// fewer than 100 tokens, the fastest clustering, or contexts with one symbol each, and ANS for the other streams.
    /// </remarks>
    /// <param name="options">The entropy options of the stream type.</param>
    /// <param name="values">The unsigned values of all streams, stream after stream, each in stream order.</param>
    /// <param name="contexts">The context of each value, or empty when all values use context 0.</param>
    /// <param name="contextCount">The number of contexts of the stream syntax.</param>
    /// <param name="streamStarts">The index of the first value of each stream, then the value count.</param>
    /// <param name="rowWidths">The row width of each stream for the short copy distances, or 0 for a stream without rows.</param>
    /// <param name="output">The retained output buffer.</param>
    /// <returns>The entropy code with the tokens of each stream. The caller disposes it.</returns>
    private EntropyStreams WriteStreamsCode(
        in JxlEntropyOptions options,
        ReadOnlySpan<uint> values,
        ReadOnlySpan<uint> contexts,
        int contextCount,
        ReadOnlySpan<int> streamStarts,
        ReadOnlySpan<int> rowWidths,
        Span<byte> output)
    {
        // One pass over each stream gives the 4/2/0 token counts and the runs of values equal to the value before them. A run has at
        // least 3 values, and a different value or the end of its stream ends it, so a stream of n values has fewer than n / 4 + 1 runs.
        // The counts of streams without contexts go to four partial histograms, so the count rows have at least four histograms.
        int streamCount = rowWidths.Length;
        int runCapacity = 2 * ((values.Length / (CopyMinimumLength + 1)) + streamCount);
        int countRows = Math.Max(4, contextCount);
        using IMemoryOwner<int> runOwner = this.memoryAllocator.Allocate<int>(runCapacity + streamCount + 1);
        using IMemoryOwner<uint> tokenCountOwner = this.memoryAllocator.Allocate<uint>(countRows * TokenAlphabetSize, AllocationOptions.Clean);
        Span<int> runs = runOwner.GetSpan()[..runCapacity];
        Span<int> runStarts = runOwner.GetSpan().Slice(runCapacity, streamCount + 1);
        Span<uint> tokenCounts = tokenCountOwner.GetSpan()[..(countRows * TokenAlphabetSize)];
        int runCount = 0;
        for (int stream = 0; stream < streamCount; stream++)
        {
            runStarts[stream] = runCount;
            int start = streamStarts[stream];
            int length = streamStarts[stream + 1] - start;
            if (length != 0)
            {
                ReadOnlySpan<uint> streamContexts = contexts.IsEmpty ? [] : contexts.Slice(start, length);
                runCount += CountTokens(values.Slice(start, length), streamContexts, tokenCounts, runs[(2 * runCount)..]);
            }
        }

        runStarts[streamCount] = runCount;
        if (contexts.IsEmpty)
        {
            // The four partial histograms give the token counts of context 0.
            for (int token = 0; token < TokenAlphabetSize; token++)
            {
                tokenCounts[token] += tokenCounts[TokenAlphabetSize + token] + tokenCounts[(2 * TokenAlphabetSize) + token]
                    + tokenCounts[(3 * TokenAlphabetSize) + token];
            }
        }

        // The partial rows of streams without contexts are no longer needed. The copy search reads one row for each context.
        tokenCounts = tokenCounts[..(contextCount * TokenAlphabetSize)];

        // The copies of each stream: the start in the stream, the length and the distance symbol of each copy, in stream order. A copy
        // covers at least 3 values, so a stream of n values has at most n / 3 copies. The index storage then holds the first copy and the
        // first token of each stream, each with the end of the last stream.
        int copyCapacity = 3 * ((values.Length / CopyMinimumLength) + streamCount);
        IMemoryOwner<int> indexOwner = this.memoryAllocator.Allocate<int>(copyCapacity + (2 * (streamCount + 1)));
        Span<int> copies = indexOwner.GetSpan()[..copyCapacity];
        Span<int> copyStarts = indexOwner.GetSpan().Slice(copyCapacity, streamCount + 1);
        Span<int> tokenStarts = indexOwner.GetSpan().Slice(copyCapacity + streamCount + 1, streamCount + 1);

        // The returned streams take the index and token owners. If a step fails before the return, the catch block disposes both owners.
        IMemoryOwner<uint>? tokenOwner = null;
        try
        {
            int copyCount = this.FindCopies(options, values, contexts, contextCount, tokenCounts, runs, runStarts, streamStarts, rowWidths, copies, copyStarts);
            bool useCopies = copyCount > 0;

            // Without copies, the values are the tokens with their own contexts, and the run search already counted their 4/2/0 tokens. Then
            // the streams need no token copy and no second count.
            ReadOnlySpan<uint> tokenValues = values;
            ReadOnlySpan<uint> tokenContexts = contexts;
            ReadOnlySpan<uint> literalCounts = tokenCounts;
            int tokenCount = values.Length;
            streamStarts.CopyTo(tokenStarts);
            if (useCopies)
            {
                // The tokens of each stream in order, with the context of each token. A copy gives a length token and a distance token.
                // The length token uses the context of the first copied value and has the copy length flag. The distance token uses the
                // distance context, after the contexts of the syntax. Each copy replaces its values with two tokens. Thus a stream has its
                // value count, less the copied values, plus two tokens for each copy.
                int copiedValues = 0;
                for (int c = 0; c < copyCount; c++)
                {
                    copiedValues += copies[(3 * c) + 1];
                }

                tokenCount = values.Length - copiedValues + (2 * copyCount);
                tokenOwner = this.memoryAllocator.Allocate<uint>(2 * tokenCount);
                Span<uint> storedValues = tokenOwner.GetSpan()[..tokenCount];
                Span<uint> storedContexts = tokenOwner.GetSpan().Slice(tokenCount, tokenCount);
                int written = 0;
                for (int stream = 0; stream < streamCount; stream++)
                {
                    int start = streamStarts[stream];
                    int length = streamStarts[stream + 1] - start;
                    ReadOnlySpan<int> streamCopies = copies[(3 * copyStarts[stream])..(3 * copyStarts[stream + 1])];
                    int streamTokens = length + (2 * (streamCopies.Length / 3));
                    for (int c = 1; c < streamCopies.Length; c += 3)
                    {
                        streamTokens -= streamCopies[c];
                    }

                    tokenStarts[stream] = written;
                    ReadOnlySpan<uint> streamContexts = contexts.IsEmpty ? [] : contexts.Slice(start, length);
                    GetTokens(
                        values.Slice(start, length),
                        streamContexts,
                        streamCopies,
                        contextCount,
                        storedValues.Slice(written, streamTokens),
                        storedContexts.Slice(written, streamTokens));

                    written += streamTokens;
                }

                tokenStarts[streamCount] = written;
                tokenValues = storedValues;
                tokenContexts = storedContexts;
                literalCounts = [];
            }

            // The entropy code of all streams from their tokens. The contexts of the streams are the contexts of their syntax.
            EntropyCode code = this.WriteEntropyCode(options, tokenValues, tokenContexts, contextCount, useCopies, literalCounts, output);
            return new EntropyStreams(code, indexOwner, streamCount, copyCapacity, tokenOwner, tokenCount);
        }
        catch
        {
            indexOwner.Dispose();
            tokenOwner?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Writes the tokens of one stream with the entropy code that it shares with the other streams of <see cref="WriteStreamsCode"/>.
    /// </summary>
    /// <param name="streams">The entropy code and the tokens of the streams.</param>
    /// <param name="stream">The index of the stream.</param>
    /// <param name="values">The values of the stream, as the code got them.</param>
    /// <param name="contexts">The contexts of the values of the stream, or empty when all values use context 0.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteStreamTokens(in EntropyStreams streams, int stream, ReadOnlySpan<uint> values, ReadOnlySpan<uint> contexts, Span<byte> output)
    {
        // One cluster with the 4/2/0 configuration and prefix codes writes its literals with the vector field operator.
        EntropyCode code = streams.Code;
        if (code.UsesPrefixCodes && code.ClusterCount == 1 && code.Configurations[0].Is420)
        {
            this.WriteSingleClusterTokens(values, streams.GetCopies(stream), code.MinimumSymbol, code.Lengths, code.Codes, output);
            return;
        }

        // Without copies, the values are the tokens with their own contexts.
        if (streams.HasTokens)
        {
            this.WriteEntropyTokens(code, streams.GetTokenValues(stream), streams.GetTokenContexts(stream), output);
            return;
        }

        this.WriteEntropyTokens(code, values, contexts, output);
    }

    /// <summary>
    /// Builds the entropy code of the tokens of one or more streams that share it, and writes the stream header with the code.
    /// </summary>
    /// <remarks>
    /// This method follows libjxl: it counts the symbols of each context, selects prefix codes or ANS, groups the context histograms in
    /// clusters, chooses the hybrid integer configuration of each cluster, numbers the clusters in the order of their first context, and
    /// writes the copy fields, the context map, the code type, the configurations and the codes.
    /// </remarks>
    /// <param name="options">The entropy options of the stream type.</param>
    /// <param name="tokenValues">The value of each token of all streams. A copy length token has the length less the shortest copy.</param>
    /// <param name="tokenContexts">
    /// The context of each token, with <see cref="JxlHybridUintSearch.CopyLengthFlag"/> for a copy length token. The copy distances use
    /// context <paramref name="contextCount"/>.
    /// </param>
    /// <param name="contextCount">The number of contexts of the tokens, without the distance context.</param>
    /// <param name="useCopies">Whether the streams have copies.</param>
    /// <param name="literalCounts">
    /// The 4/2/0 token counts of streams without copies, with <see cref="TokenAlphabetSize"/> counts for each context, when the caller
    /// has them, else empty. Then the method does not count the tokens again.
    /// </param>
    /// <param name="output">The retained output buffer.</param>
    /// <returns>The entropy code. The caller disposes it.</returns>
    private EntropyCode WriteEntropyCode(
        in JxlEntropyOptions options,
        ReadOnlySpan<uint> tokenValues,
        ReadOnlySpan<uint> tokenContexts,
        int contextCount,
        bool useCopies,
        ReadOnlySpan<uint> literalCounts,
        Span<byte> output)
    {
        // The coded symbols of each context with the configuration of the options. A copy of fewer than 2^31 values has a 0/0/0 length
        // token of at most 32, so the copy symbols end before the first copy symbol plus 33.
        // libjxl puts the copy symbols at 512 for forced prefix codes, else at 224. Each literal token of a searched configuration is
        // less than 256, so a stream without copies needs 256 counts for each context.
        int minimumSymbol = options.ForcePrefixCodes ? 512 : CopySymbolStart;
        int stride = useCopies ? minimumSymbol + 33 : LiteralSymbolStride;
        int symbolContexts = contextCount + (useCopies ? 1 : 0);

        // libjxl counts the histograms with the configuration of the method: 2/0/1 for a context map, else 4/2/0. The searched methods
        // recount each cluster later with the configuration that they choose.
        JxlHybridUint configuration = options.HybridUintMethod == JxlHybridUintMethod.ContextMap
            ? JxlHybridUintSearch.ContextMapConfiguration
            : JxlHybridUint.Split420;

        using IMemoryOwner<uint> symbolCountOwner = this.memoryAllocator.Allocate<uint>(symbolContexts * stride, AllocationOptions.Clean);
        Span<uint> symbolCounts = symbolCountOwner.GetSpan()[..(symbolContexts * stride)];
        if (!literalCounts.IsEmpty && configuration.Is420)
        {
            // The caller counted the 4/2/0 tokens of each context of streams without copies. Each row goes to the row of its context.
            for (int c = 0; c < contextCount; c++)
            {
                literalCounts.Slice(c * TokenAlphabetSize, TokenAlphabetSize).CopyTo(symbolCounts[(c * stride)..]);
            }
        }
        else
        {
            for (int i = 0; i < tokenValues.Length; i++)
            {
                // An empty context span means that all tokens use context 0.
                uint context = tokenContexts.IsEmpty ? 0U : tokenContexts[i];
                if (context >= JxlHybridUintSearch.CopyLengthFlag)
                {
                    // A copy length uses the 0/0/0 configuration of the stream header, and its symbol follows the first copy symbol.
                    JxlHybridUint.Zero.Encode(tokenValues[i], out uint lengthToken, out _, out _);
                    symbolCounts[((int)(context ^ JxlHybridUintSearch.CopyLengthFlag) * stride) + minimumSymbol + (int)lengthToken]++;
                }
                else
                {
                    // A literal and a copy distance use the configuration of their cluster. The distance context is the last row.
                    configuration.Encode(tokenValues[i], out uint token, out _, out _);
                    symbolCounts[((int)context * stride) + (int)token]++;
                }
            }
        }

        // libjxl codes a stream with prefix codes when ANS cannot help: forced prefix codes, few tokens, the fastest clustering, or one
        // symbol in each context. A stream with histogram sets decides from the tokens of its first set.
        int setCount = options.HistogramSetCount;
        bool usePrefixCodes;
        if (setCount == 0)
        {
            usePrefixCodes = !UsesAns(symbolCounts, stride, tokenValues.Length, options);
        }
        else
        {
            ReadOnlySpan<uint> firstSet = symbolCounts[..(symbolContexts / setCount * stride)];
            usePrefixCodes = !UsesAns(firstSet, stride, TensorPrimitives.Sum(firstSet), options);
        }

        // The clusters: at most 4 for the fastest clustering, else at most 128. The best clustering then merges cluster pairs. Histogram
        // sets share at most 128 clusters, and their budget limits the clusters of each set.
        // The cluster scratch holds the cluster counts, a copy of them for the renumbering, and the totals and the used symbol lengths of
        // the clustering. The fast clustering penalizes a merge with a one-symbol histogram only for forced prefix codes, as libjxl does.
        int maximumClusters = setCount != 0
            ? MaximumFastClusterCount
            : Math.Min(symbolContexts, options.Clustering == JxlClustering.Fastest ? MaximumClusterCount : MaximumFastClusterCount);
        IMemoryOwner<byte> contextMapOwner = this.memoryAllocator.Allocate<byte>(symbolContexts);

        // The returned entropy code takes these owners and contextMapOwner. If a step fails before the return, the catch block disposes
        // them.
        IMemoryOwner<JxlHybridUint>? configurationOwner = null;
        IMemoryOwner<ushort>? tableOwner = null;
        IMemoryOwner<byte>? lengthOwner = null;
        IMemoryOwner<uint>? codeOwner = null;
        try
        {
            int clusterLength = (2 * maximumClusters * stride) + (2 * (symbolContexts + maximumClusters));
            using IMemoryOwner<uint> clusterOwner = this.memoryAllocator.Allocate<uint>(clusterLength);
            using IMemoryOwner<float> clusterScratchOwner = this.memoryAllocator.Allocate<float>((4 * symbolContexts) + maximumClusters);
            Span<byte> contextMap = contextMapOwner.GetSpan()[..symbolContexts];
            Span<uint> clusters = clusterOwner.GetSpan()[..(maximumClusters * stride)];
            Span<uint> clusterScratchRows = clusterOwner.GetSpan().Slice(clusters.Length, clusters.Length);
            Span<uint> totals = clusterOwner.GetSpan().Slice(2 * clusters.Length, 2 * (symbolContexts + maximumClusters));
            Span<float> clusterScratch = clusterScratchOwner.GetSpan()[..((4 * symbolContexts) + maximumClusters)];
            int clusterCount;
            if (setCount != 0)
            {
                clusterCount = this.ClusterHistogramSets(symbolCounts, stride, options, usePrefixCodes, contextMap, clusters, totals, clusterScratch);
            }
            else
            {
                clusterCount = ClusterHistograms(
                    symbolCounts, stride, 0, [], maximumClusters, options.ForcePrefixCodes, contextMap, clusters, totals, clusterScratch);

                if (options.Clustering == JxlClustering.Best && clusterCount > 1)
                {
                    clusterCount = this.MergeClusters(clusters, stride, clusterCount, contextMap);
                }
            }

            clusters = clusters[..(clusterCount * stride)];

            // The hybrid integer configuration of each cluster. libjxl chooses it after the clustering, so the search costs the tokens of a
            // whole cluster. The searched methods recount the clusters with their configurations, and the result gives the ANS alphabet size.
            configurationOwner = this.memoryAllocator.Allocate<JxlHybridUint>(clusterCount);
            Span<JxlHybridUint> configurations = configurationOwner.GetSpan()[..clusterCount];
            int logAlphabetSize = JxlHybridUintSearch.ChooseConfigurations(
                options.HybridUintMethod,
                tokenValues,
                tokenContexts,
                contextMap,
                usePrefixCodes,
                options.Streaming,
                JxlHybridUint.Zero,
                useCopies ? (uint)minimumSymbol : uint.MaxValue,
                this.memoryAllocator,
                stride,
                clusters,
                configurations);

            // The clusters in the order of their first context, as libjxl stores them. Then the context map numbers the clusters densely
            // from zero, and its move-to-front form is short. The stored context map is the token context map, with the distance context
            // last. A cluster without a context is not stored.
            clusterCount = this.RenumberClusters(contextMap, clusters, stride, configurations, clusterScratchRows[..clusters.Length]);
            clusters = clusters[..(clusterCount * stride)];
            configurations = configurations[..clusterCount];

            // The decoder reads the stream header in this order: the copy fields, the context map with the distance context, the code type
            // with the ANS alphabet size, the configuration of each cluster, and the codes. A stream with one context has no context map.
            this.WriteStreamHeader(useCopies, minimumSymbol, output);
            if (symbolContexts > 1)
            {
                using IMemoryOwner<uint> mapValueOwner = this.memoryAllocator.Allocate<uint>(2 * symbolContexts);
                this.WriteContextMap(contextMap, clusterCount, mapValueOwner.GetSpan()[..(2 * symbolContexts)], output);
            }

            this.WriteBits(1, usePrefixCodes ? 1U : 0U, output);
            if (!usePrefixCodes)
            {
                this.WriteBits(2, (uint)(logAlphabetSize - 5), output);
            }

            foreach (JxlHybridUint clusterConfiguration in configurations)
            {
                uint fields = clusterConfiguration.GetConfigurationBits(logAlphabetSize, out int fieldBits);
                this.WriteBits(fieldBits, fields, output);
            }

            if (!usePrefixCodes)
            {
                // ANS stores a normalized distribution for each cluster and builds the encoding tables from the same alias tables as the
                // decoder.
                tableOwner = this.memoryAllocator.Allocate<ushort>(clusterCount * AnsClusterTableSize);
                Span<ushort> tables = tableOwner.GetSpan()[..(clusterCount * AnsClusterTableSize)];
                this.WriteAnsDistributions(clusters, stride, [], clusterCount, logAlphabetSize, options.AnsHistogramStrategy, tables, output);
                return new EntropyCode(contextMapOwner, symbolContexts, configurationOwner, clusterCount, minimumSymbol, stride, tableOwner, null, null);
            }

            lengthOwner = this.memoryAllocator.Allocate<byte>(clusterCount * stride);
            codeOwner = this.memoryAllocator.Allocate<uint>(clusterCount * stride);
            Span<byte> lengths = lengthOwner.GetSpan()[..(clusterCount * stride)];
            Span<uint> codes = codeOwner.GetSpan()[..(clusterCount * stride)];
            this.WritePrefixCodes(clusters, stride, clusterCount, lengths, codes, output);
            return new EntropyCode(contextMapOwner, symbolContexts, configurationOwner, clusterCount, minimumSymbol, stride, null, lengthOwner, codeOwner);
        }
        catch
        {
            contextMapOwner.Dispose();
            configurationOwner?.Dispose();
            tableOwner?.Dispose();
            lengthOwner?.Dispose();
            codeOwner?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Writes the tokens of one stream with its entropy code: with ANS as one reverse-coded ANS stream, else with the prefix codes.
    /// </summary>
    /// <param name="code">The entropy code of the stream.</param>
    /// <param name="tokenValues">The value of each token of the stream.</param>
    /// <param name="tokenContexts">The context of each token, with the copy length flag for a copy length token.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteEntropyTokens(in EntropyCode code, ReadOnlySpan<uint> tokenValues, ReadOnlySpan<uint> tokenContexts, Span<byte> output)
    {
        if (code.UsesPrefixCodes)
        {
            this.WritePrefixStreamTokens(
                tokenValues, tokenContexts, code.ContextMap, code.Configurations, code.MinimumSymbol, code.Stride, code.Lengths, code.Codes, output);

            return;
        }

        this.WriteAnsStreamTokens(tokenValues, tokenContexts, code.ContextMap, code.Configurations, code.MinimumSymbol, code.Tables, output);
    }

    /// <summary>
    /// Finds the copies of a list of streams with the copy search of their options, as libjxl does.
    /// </summary>
    /// <remarks>
    /// The run search copies runs of values equal to the value before them. The greedy search copies the longest match at each position.
    /// The optimal search runs the greedy search first. When the greedy copies save bits, it estimates the token costs from the greedy
    /// tokens of all streams and finds the cheapest literals and copies of each stream. libjxl keeps the run and greedy copies of all
    /// streams only when they save more than 0.2 bits for each value plus 16 bits. Each stream has its own matches, and a copy never
    /// crosses a stream boundary.
    /// </remarks>
    /// <param name="options">The entropy options of the streams.</param>
    /// <param name="values">The values of all streams.</param>
    /// <param name="contexts">The context of each value, or empty when all values use context 0.</param>
    /// <param name="contextCount">The number of contexts of the stream syntax.</param>
    /// <param name="tokenCounts">The 4/2/0 token counts of all streams, with <see cref="TokenAlphabetSize"/> counts for each context.</param>
    /// <param name="runs">The runs of each stream: the start in its stream, then the length of each run.</param>
    /// <param name="runStarts">The index of the first run of each stream, then the run count.</param>
    /// <param name="streamStarts">The index of the first value of each stream, then the value count.</param>
    /// <param name="rowWidths">The row width of each stream, or 0.</param>
    /// <param name="copies">Receives the start in its stream, the length and the distance symbol of each copy, stream after stream.</param>
    /// <param name="copyStarts">Receives the index of the first copy of each stream, then the copy count.</param>
    /// <returns>The number of copies.</returns>
    private int FindCopies(
        in JxlEntropyOptions options,
        ReadOnlySpan<uint> values,
        ReadOnlySpan<uint> contexts,
        int contextCount,
        ReadOnlySpan<uint> tokenCounts,
        ReadOnlySpan<int> runs,
        ReadOnlySpan<int> runStarts,
        ReadOnlySpan<int> streamStarts,
        ReadOnlySpan<int> rowWidths,
        Span<int> copies,
        Span<int> copyStarts)
    {
        int streamCount = rowWidths.Length;
        copyStarts.Clear();
        if (options.Lz77Method == JxlLz77Method.None || values.Length <= CopyMinimumLength)
        {
            return 0;
        }

        // The token costs of each context, then the copy penalty of each context.
        using IMemoryOwner<float> bitOwner = this.memoryAllocator.Allocate<float>(tokenCounts.Length + contextCount);
        Span<float> tokenBits = bitOwner.GetSpan()[..tokenCounts.Length];
        GetTokenBits(tokenCounts, TokenAlphabetSize, options.ForcePrefixCodes, tokenBits);
        float minimumSaving = (values.Length * 0.2F) + 16;
        float saving = 0;
        int copyCount = 0;
        if (options.Lz77Method == JxlLz77Method.Rle)
        {
            for (int stream = 0; stream < streamCount; stream++)
            {
                // A run copy has distance 1: the short distance symbol 1, (1, 0), of a stream with rows, else the symbol 0.
                int start = streamStarts[stream];
                int length = streamStarts[stream + 1] - start;
                ReadOnlySpan<uint> streamContexts = contexts.IsEmpty ? [] : contexts.Slice(start, length);
                ReadOnlySpan<int> streamRuns = runs[(2 * runStarts[stream])..(2 * runStarts[stream + 1])];
                copyStarts[stream] = copyCount;
                copyCount += SelectRunCopies(
                    values.Slice(start, length),
                    streamContexts,
                    tokenBits,
                    streamRuns,
                    rowWidths[stream] != 0 ? 1 : 0,
                    copies[(3 * copyCount)..],
                    out float streamSaving);

                saving += streamSaving;
            }

            copyStarts[streamCount] = copyCount;
            if (saving > minimumSaving)
            {
                return copyCount;
            }

            copyStarts.Clear();
            return 0;
        }

        // The penalty of a context is 6 bits less the mean cost of its tokens, and at least 0: a copy symbol costs more in a context
        // whose tokens are cheap.
        Span<float> penalties = bitOwner.GetSpan().Slice(tokenCounts.Length, contextCount);
        for (int c = 0; c < contextCount; c++)
        {
            float totalCost = 0;
            uint total = 0;
            for (int token = 0; token < TokenAlphabetSize; token++)
            {
                uint count = tokenCounts[(c * TokenAlphabetSize) + token];
                total += count;
                totalCost += tokenBits[(c * TokenAlphabetSize) + token] * count;
            }

            penalties[c] = Math.Max(0F, 6F - (totalCost / (total + 1e-8F)));
        }

        // The greedy parse copies each match of at least the shortest copy length. libjxl keeps the copies only when they save enough
        // bits. The optimal search also stops there, because it needs the greedy tokens for its costs.
        int candidates = options.Lz77Method == JxlLz77Method.Optimal ? OptimalCopyCandidates : GreedyCopyCandidates;
        for (int stream = 0; stream < streamCount; stream++)
        {
            int start = streamStarts[stream];
            int length = streamStarts[stream + 1] - start;
            copyStarts[stream] = copyCount;
            if (length <= CopyMinimumLength)
            {
                continue;
            }

            ReadOnlySpan<uint> streamValues = values.Slice(start, length);
            ReadOnlySpan<uint> streamContexts = contexts.IsEmpty ? [] : contexts.Slice(start, length);
            using Buffer2D<uint> offsetLength = this.FindMatches(streamValues, rowWidths[stream], candidates);
            CopyWriter writer = new(copies[(3 * copyCount)..], rowWidths[stream]);
            Lz77Parser.ParseGreedy(offsetLength, length, CopyMinimumLength, CopyMinimumLength, ref writer);
            saving += GetGreedySaving(streamValues, streamContexts, tokenBits, penalties, copies.Slice(3 * copyCount, 3 * writer.Count));
            copyCount += writer.Count;
        }

        copyStarts[streamCount] = copyCount;
        if (saving <= minimumSaving)
        {
            copyStarts.Clear();
            return 0;
        }

        if (options.Lz77Method == JxlLz77Method.Greedy)
        {
            return copyCount;
        }

        // The optimal search estimates its token costs from the tokens of the greedy copies of all streams, with one more context for
        // the distances. Each context row holds the 4/2/0 literal tokens, less than 128, then the 33 copy length tokens.
        int stride = TokenAlphabetSize + 33;
        int costRows = contextCount + 1;
        using IMemoryOwner<uint> countOwner = this.memoryAllocator.Allocate<uint>(costRows * stride, AllocationOptions.Clean);
        using IMemoryOwner<float> costOwner = this.memoryAllocator.Allocate<float>((costRows * stride) + 33);
        Span<uint> counts = countOwner.GetSpan()[..(costRows * stride)];
        Span<float> bits = costOwner.GetSpan()[..(costRows * stride)];
        Span<float> lengthBits = costOwner.GetSpan().Slice(costRows * stride, 33);
        for (int stream = 0; stream < streamCount; stream++)
        {
            int start = streamStarts[stream];
            int length = streamStarts[stream + 1] - start;
            ReadOnlySpan<uint> streamContexts = contexts.IsEmpty ? [] : contexts.Slice(start, length);
            ReadOnlySpan<int> streamCopies = copies[(3 * copyStarts[stream])..(3 * copyStarts[stream + 1])];
            CountGreedyTokens(values.Slice(start, length), streamContexts, streamCopies, contextCount, stride, counts);
        }

        GetTokenBits(counts, stride, options.ForcePrefixCodes, bits);
        GetCopyLengthBits(counts, stride, contextCount, options.ForcePrefixCodes, lengthBits);

        // The greedy copies are counted, so the optimal copies replace them. libjxl builds the matches of each stream again for the
        // optimal parse, and keeps all its copies without a saving test.
        copyCount = 0;
        for (int stream = 0; stream < streamCount; stream++)
        {
            int start = streamStarts[stream];
            int length = streamStarts[stream + 1] - start;
            copyStarts[stream] = copyCount;
            if (length <= CopyMinimumLength)
            {
                continue;
            }

            ReadOnlySpan<uint> streamValues = values.Slice(start, length);
            ReadOnlySpan<uint> streamContexts = contexts.IsEmpty ? [] : contexts.Slice(start, length);
            using Buffer2D<uint> offsetLength = this.FindMatches(streamValues, rowWidths[stream], candidates);
            CopyCost cost = new(streamValues, streamContexts, bits, lengthBits, stride, contextCount);
            CopyWriter writer = new(copies[(3 * copyCount)..], rowWidths[stream]);
            Lz77Parser.ParseOptimal(this.memoryAllocator, offsetLength, length, rowWidths[stream], CopyMinimumLength, ref cost, ref writer);
            copyCount += writer.Count;
        }

        copyStarts[streamCount] = copyCount;
        return copyCount;
    }

    /// <summary>
    /// Finds the longest match at each position of one stream with the window of libjxl.
    /// </summary>
    /// <param name="values">The values of the stream. The stream has more than <see cref="CopyMinimumLength"/> values.</param>
    /// <param name="distanceMultiplier">The row width of the stream, or 0.</param>
    /// <param name="candidates">The number of chain candidates of the search.</param>
    /// <returns>The offset and the length of the match at each flat position. The caller disposes it.</returns>
    private Buffer2D<uint> FindMatches(ReadOnlySpan<uint> values, int distanceMultiplier, int candidates)
    {
        // The match search reads the values as a plane at their flat positions. A row must fit one buffer of the allocator, so the rows
        // have at most one buffer of values. The search and the parses take the value count, so they do not read the positions past the
        // values.
        int width = Math.Min(values.Length, Math.Max(1, this.memoryAllocator.GetBufferCapacityInBytes() / sizeof(uint)));
        int height = ((values.Length - 1) / width) + 1;
        using Buffer2D<uint> plane = this.memoryAllocator.Allocate2D<uint>(width, height);
        Buffer2D<uint> offsetLength = this.memoryAllocator.Allocate2D<uint>(width, height);
        try
        {
            for (int y = 0; y < height; y++)
            {
                int start = y * width;
                values.Slice(start, Math.Min(width, values.Length - start)).CopyTo(plane.DangerousGetRowSpan(y));
            }

            Lz77HashChain.Fill(this.memoryAllocator, plane, values.Length, distanceMultiplier, candidates, Lz77HashChain.MaxWindowSize, false, offsetLength);
            return offsetLength;
        }
        catch
        {
            // If the search fails, the caller gets no plane to dispose. Thus this method disposes offsetLength here.
            offsetLength.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets the tokens of a stream in order: a literal for each value outside the copies, and a length and a distance token for each copy.
    /// </summary>
    /// <param name="values">The values of the stream.</param>
    /// <param name="contexts">The context of each value, or empty when all values use context 0.</param>
    /// <param name="copies">The start, the length and the distance symbol of each copy, in stream order.</param>
    /// <param name="contextCount">The number of contexts of the stream syntax. The distances use this context.</param>
    /// <param name="tokenValues">Receives the value of each token. A copy length token has the length less the shortest copy.</param>
    /// <param name="tokenContexts">
    /// Receives the context of each token. A copy length token has the context of the first copied value with
    /// <see cref="JxlHybridUintSearch.CopyLengthFlag"/>.
    /// </param>
    private static void GetTokens(
        ReadOnlySpan<uint> values,
        ReadOnlySpan<uint> contexts,
        ReadOnlySpan<int> copies,
        int contextCount,
        Span<uint> tokenValues,
        Span<uint> tokenContexts)
    {
        int token = 0;
        int nextCopy = 0;
        int nextCopyStart = copies.IsEmpty ? int.MaxValue : copies[0];
        for (int i = 0; i < values.Length;)
        {
            uint context = contexts.IsEmpty ? 0U : contexts[i];
            if (i != nextCopyStart)
            {
                tokenValues[token] = values[i];
                tokenContexts[token++] = context;
                i++;
                continue;
            }

            // A copy gives its length token in the context of its first value, then its distance token in the distance context.
            int length = copies[nextCopy + 1];
            tokenValues[token] = (uint)(length - CopyMinimumLength);
            tokenContexts[token++] = context | JxlHybridUintSearch.CopyLengthFlag;
            tokenValues[token] = (uint)copies[nextCopy + 2];
            tokenContexts[token++] = (uint)contextCount;
            i += length;
            nextCopy += 3;
            nextCopyStart = nextCopy < copies.Length ? copies[nextCopy] : int.MaxValue;
        }
    }

    /// <summary>
    /// Gets the estimated saving in bits of the greedy copies, as libjxl estimates it before it keeps them. A copy saves the cost of its
    /// literals less the fixed cost of its length and its distance, and less a penalty for a new symbol in the context of its first value.
    /// </summary>
    /// <param name="values">The values of the stream.</param>
    /// <param name="contexts">The context of each value, or empty when all values use context 0.</param>
    /// <param name="tokenBits">The cost of each 4/2/0 token of each context.</param>
    /// <param name="penalties">The penalty of a new copy symbol in each context.</param>
    /// <param name="copies">The start, the length and the distance symbol of each copy.</param>
    /// <returns>The estimated saving in bits.</returns>
    private static float GetGreedySaving(
        ReadOnlySpan<uint> values,
        ReadOnlySpan<uint> contexts,
        ReadOnlySpan<float> tokenBits,
        ReadOnlySpan<float> penalties,
        ReadOnlySpan<int> copies)
    {
        // Each copy saves the cost of its literals by the token costs of the stream, less the fixed libjxl cost of its length and
        // distance tokens, less the penalty of its context.
        float saving = 0;
        for (int c = 0; c < copies.Length; c += 3)
        {
            int start = copies[c];
            int length = copies[c + 1];
            float literalCost = 0;
            for (int i = start; i < start + length; i++)
            {
                JxlHybridUint.Encode420(values[i], out uint token, out int bitCount, out _);
                int context = contexts.IsEmpty ? 0 : (int)contexts[i];
                literalCost += tokenBits[(context * TokenAlphabetSize) + (int)token] + bitCount;
            }

            GreedyLengthConfiguration.Encode((uint)(length - CopyMinimumLength), out uint lengthToken, out int lengthBitCount, out _);
            GreedyDistanceConfiguration.Encode((uint)copies[c + 2], out uint distanceToken, out int distanceBitCount, out _);
            float copyCost = GreedyLengthTokenBits[Math.Min((int)lengthToken, GreedyLengthTokenBits.Length - 1)] + lengthBitCount
                + GreedyDistanceTokenBits[Math.Min((int)distanceToken, GreedyDistanceTokenBits.Length - 1)] + distanceBitCount;

            int startContext = contexts.IsEmpty ? 0 : (int)contexts[start];
            saving += literalCost - copyCost - penalties[startContext];
        }

        return saving;
    }

    /// <summary>
    /// Counts the tokens of the greedy copies for the cost estimate of the optimal search: the 4/2/0 literal tokens and the 0/0/0 copy
    /// length tokens in the context of each token, and the 4/2/0 distance tokens in the distance context.
    /// </summary>
    /// <param name="values">The values of the stream.</param>
    /// <param name="contexts">The context of each value, or empty when all values use context 0.</param>
    /// <param name="copies">The start, the length and the distance symbol of each greedy copy.</param>
    /// <param name="contextCount">The number of contexts of the stream syntax. The distances use this context.</param>
    /// <param name="stride">The number of counts of each context: the literal tokens, then the copy length tokens.</param>
    /// <param name="counts">Receives the token counts. It is cleared.</param>
    private static void CountGreedyTokens(
        ReadOnlySpan<uint> values,
        ReadOnlySpan<uint> contexts,
        ReadOnlySpan<int> copies,
        int contextCount,
        int stride,
        Span<uint> counts)
    {
        int nextCopy = 0;
        int nextCopyStart = copies.IsEmpty ? int.MaxValue : copies[0];
        for (int i = 0; i < values.Length;)
        {
            int context = contexts.IsEmpty ? 0 : (int)contexts[i];
            if (i != nextCopyStart)
            {
                JxlHybridUint.Encode420(values[i], out uint token, out _, out _);
                counts[(context * stride) + (int)token]++;
                i++;
                continue;
            }

            int length = copies[nextCopy + 1];
            JxlHybridUint.Zero.Encode((uint)(length - CopyMinimumLength), out uint lengthToken, out _, out _);
            counts[(context * stride) + TokenAlphabetSize + (int)lengthToken]++;
            JxlHybridUint.Encode420((uint)copies[nextCopy + 2], out uint distanceToken, out _, out _);
            counts[(contextCount * stride) + (int)distanceToken]++;
            i += length;
            nextCopy += 3;
            nextCopyStart = nextCopy < copies.Length ? copies[nextCopy] : int.MaxValue;
        }
    }

    /// <summary>
    /// Gets the cost of each copy length token for the optimal search. The search costs a copy length without its context, so the cost
    /// comes from the count of the token in all contexts and the count of all tokens of those contexts. A stream with one context gets
    /// the cost of libjxl.
    /// </summary>
    /// <param name="counts">The token counts of <see cref="CountGreedyTokens"/>.</param>
    /// <param name="stride">The number of counts of each context.</param>
    /// <param name="contextCount">The number of contexts of the stream syntax.</param>
    /// <param name="forcePrefixCodes">Whether the stream always uses prefix codes. Then each cost is rounded up to whole bits.</param>
    /// <param name="lengthBits">Receives the cost of each 0/0/0 copy length token.</param>
    private static void GetCopyLengthBits(ReadOnlySpan<uint> counts, int stride, int contextCount, bool forcePrefixCodes, Span<float> lengthBits)
    {
        // The total of all tokens of the syntax contexts, without the distance context.
        uint total = 0;
        foreach (uint count in counts[..(contextCount * stride)])
        {
            total += count;
        }

        // -log2(c / t) is log2(t) less log2(c). An unused token costs 12 bits, the largest cost of an ANS symbol, as in the libjxl estimate.
        float totalBits = EntropyEstimates.FastLog2(total);
        for (int token = 0; token < lengthBits.Length; token++)
        {
            uint count = 0;
            for (int c = 0; c < contextCount; c++)
            {
                count += counts[(c * stride) + TokenAlphabetSize + token];
            }

            float cost = count == 0 ? JxlAnsDecoder.ProbabilityBits : count == total ? 0F : totalBits - EntropyEstimates.FastLog2(count);
            lengthBits[token] = forcePrefixCodes ? MathF.Ceiling(cost) : cost;
        }
    }

    /// <summary>
    /// Merges cluster pairs while a merge lowers the total ANS cost, best pair first, as the best clustering of libjxl does. The merged
    /// clusters move to the front, in the order of their first cluster, and the context map gets the new cluster numbers.
    /// </summary>
    /// <param name="clusters">The counts of each cluster, with <paramref name="stride"/> counts each.</param>
    /// <param name="stride">The number of counts of each cluster.</param>
    /// <param name="clusterCount">The number of clusters.</param>
    /// <param name="contextMap">The cluster of each context. It receives the merged cluster of each context.</param>
    /// <returns>The number of merged clusters.</returns>
    private int MergeClusters(Span<uint> clusters, int stride, int clusterCount, Span<byte> contextMap)
    {
        using IMemoryOwner<double> costOwner = this.memoryAllocator.Allocate<double>(clusterCount);
        using IMemoryOwner<ushort> mergedOwner = this.memoryAllocator.Allocate<ushort>(clusterCount);
        using IMemoryOwner<uint> sumOwner = this.memoryAllocator.Allocate<uint>(stride);
        using IMemoryOwner<ulong> fieldOwner = this.memoryAllocator.Allocate<ulong>(JxlAnsHistogram.MaximumFieldCount);
        using IMemoryOwner<int> scratchOwner = this.memoryAllocator.Allocate<int>(JxlAnsHistogram.ScratchLength);
        Span<double> costs = costOwner.GetSpan()[..clusterCount];
        Span<ushort> merged = mergedOwner.GetSpan()[..clusterCount];
        ClusterCostOperator costOperator = new(
            clusters,
            stride,
            costs,
            sumOwner.GetSpan()[..stride],
            fieldOwner.GetSpan()[..JxlAnsHistogram.MaximumFieldCount],
            scratchOwner.GetSpan()[..JxlAnsHistogram.ScratchLength]);

        for (int c = 0; c < clusterCount; c++)
        {
            costs[c] = costOperator.GetPopulationCost(clusters.Slice(c * stride, stride));
        }

        int mergedCount = HistogramPairMerger.MergeBestPairs(this.memoryAllocator, ref costOperator, merged);

        // A merge keeps the cluster with the smaller number, so the first cluster of each merged cluster holds its counts, and merged
        // cluster k starts at a cluster number of k or more. Thus a forward pass moves each merged cluster to row k.
        int next = 0;
        for (int c = 0; c < clusterCount && next < mergedCount; c++)
        {
            if (merged[c] == next)
            {
                if (c != next)
                {
                    clusters.Slice(c * stride, stride).CopyTo(clusters.Slice(next * stride, stride));
                }

                next++;
            }
        }

        for (int c = 0; c < contextMap.Length; c++)
        {
            contextMap[c] = (byte)merged[contextMap[c]];
        }

        return mergedCount;
    }

    /// <summary>
    /// Numbers the clusters in the order of their first context, as libjxl stores them. The context map, the cluster counts and the
    /// configurations get the new order. Then the context map numbers the clusters densely from zero. A cluster without a context is
    /// removed, as libjxl removes the unused histograms of its histogram sets.
    /// </summary>
    /// <param name="contextMap">The cluster of each context.</param>
    /// <param name="clusters">The counts of each cluster, with <paramref name="stride"/> counts each. The used clusters move to the front.</param>
    /// <param name="stride">The number of counts of each cluster.</param>
    /// <param name="configurations">The configuration of each cluster. The used configurations move to the front.</param>
    /// <param name="scratch">Scratch with the length of <paramref name="clusters"/>.</param>
    /// <returns>The number of used clusters.</returns>
    private int RenumberClusters(
        Span<byte> contextMap,
        Span<uint> clusters,
        int stride,
        Span<JxlHybridUint> configurations,
        Span<uint> scratch)
    {
        int clusterCount = configurations.Length;
        InlineArray256<byte> numberStorage = default;
        Span<byte> numbers = numberStorage[..clusterCount];
        numbers.Fill(byte.MaxValue);

        // The first context of each cluster gives the cluster its new number. A cluster without a context keeps no number.
        int next = 0;
        foreach (byte cluster in contextMap)
        {
            if (numbers[cluster] == byte.MaxValue)
            {
                numbers[cluster] = (byte)next++;
            }
        }

        for (int c = 0; c < contextMap.Length; c++)
        {
            contextMap[c] = numbers[contextMap[c]];
        }

        using IMemoryOwner<JxlHybridUint> configurationOwner = this.memoryAllocator.Allocate<JxlHybridUint>(clusterCount);
        Span<JxlHybridUint> oldConfigurations = configurationOwner.GetSpan()[..clusterCount];

        // The counts and the configurations move from the old number to the new number through copies of the old order.
        configurations.CopyTo(oldConfigurations);
        clusters.CopyTo(scratch);
        for (int c = 0; c < clusterCount; c++)
        {
            if (numbers[c] == byte.MaxValue)
            {
                continue;
            }

            configurations[numbers[c]] = oldConfigurations[c];
            scratch.Slice(c * stride, stride).CopyTo(clusters.Slice(numbers[c] * stride, stride));
        }

        return next;
    }

    /// <summary>
    /// Groups the context histograms of each histogram set in clusters, as libjxl does for the AC histograms of its streaming mode.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Cluster 0 is a fixed flat histogram with 16 of each of 256 symbols, which libjxl adds before the first set. Then each set in turn
    /// gets a budget of new clusters: a quarter of the clusters left of 128, or at most 4 when fewer than 20 are left. The budget is at
    /// most the context count of a set, and at most 4 for the fastest clustering.
    /// </para>
    /// <para>
    /// The fast clustering of a set measures each histogram against the stored code of each earlier cluster, and against its new
    /// clusters with the merge cost. Only the new clusters take the counts of the set, so the counts of a cluster at the end of its set
    /// give its stored code. The pair merge of the best clustering does not run, because the flat cluster is always an earlier cluster.
    /// <see cref="RenumberClusters"/> later removes the clusters without a context.
    /// </para>
    /// </remarks>
    /// <param name="histograms">The histograms of all sets, set after set, with <paramref name="stride"/> counts each.</param>
    /// <param name="stride">The number of counts of each histogram and cluster, at least 256.</param>
    /// <param name="options">The entropy options, with the set count.</param>
    /// <param name="usePrefixCodes">Whether the stream uses prefix codes. Otherwise it uses ANS.</param>
    /// <param name="contextMap">Receives the cluster of each context.</param>
    /// <param name="clusters">Receives the counts of each cluster, with space for 128 clusters.</param>
    /// <param name="totals">The totals scratch of the clustering of one set, as <see cref="ClusterHistograms"/> describes it, for 128 clusters.</param>
    /// <param name="scratch">The entropy and distance scratch of the clustering of one set, for 128 clusters.</param>
    /// <returns>The number of clusters.</returns>
    private int ClusterHistogramSets(
        ReadOnlySpan<uint> histograms,
        int stride,
        in JxlEntropyOptions options,
        bool usePrefixCodes,
        Span<byte> contextMap,
        Span<uint> clusters,
        Span<uint> totals,
        Span<float> scratch)
    {
        const int flatCount = 16;
        int setCount = options.HistogramSetCount;
        int setContexts = contextMap.Length / setCount;

        // The code length of each symbol in the stored code of each cluster, then the scratch of one code.
        using IMemoryOwner<float> bitOwner = this.memoryAllocator.Allocate<float>(MaximumFastClusterCount * stride);
        using IMemoryOwner<byte> lengthOwner = this.memoryAllocator.Allocate<byte>(stride);
        using IMemoryOwner<int> frequencyOwner = this.memoryAllocator.Allocate<int>(LiteralSymbolStride + JxlAnsHistogram.ScratchLength);
        using IMemoryOwner<ulong> fieldOwner = this.memoryAllocator.Allocate<ulong>(JxlAnsHistogram.MaximumFieldCount);
        Span<float> bits = bitOwner.GetSpan()[..(MaximumFastClusterCount * stride)];
        Span<byte> lengths = lengthOwner.GetSpan()[..stride];
        Span<int> frequencies = frequencyOwner.GetSpan()[..LiteralSymbolStride];
        Span<int> normalizeScratch = frequencyOwner.GetSpan().Slice(LiteralSymbolStride, JxlAnsHistogram.ScratchLength);
        Span<ulong> fields = fieldOwner.GetSpan()[..JxlAnsHistogram.MaximumFieldCount];

        // The flat cluster: 4096 counts in all. Its ANS code and its prefix code both give each of its symbols 8 bits.
        Span<uint> flat = clusters[..stride];
        flat[..LiteralSymbolStride].Fill(flatCount);
        flat[LiteralSymbolStride..].Clear();
        bits[..LiteralSymbolStride].Fill(8F);
        bits[LiteralSymbolStride..stride].Fill(float.PositiveInfinity);
        int clusterCount = 1;
        for (int set = 0; set < setCount; set++)
        {
            int remaining = MaximumFastClusterCount - clusterCount;
            int budget = Math.Min(remaining < 20 ? Math.Min(remaining, 4) : remaining / 4, setContexts);
            if (options.Clustering == JxlClustering.Fastest)
            {
                budget = Math.Min(budget, MaximumClusterCount);
            }

            int previousCount = clusterCount;
            clusterCount = ClusterHistograms(
                histograms.Slice(set * setContexts * stride, setContexts * stride),
                stride,
                previousCount,
                bits[..(previousCount * stride)],
                previousCount + budget,
                options.ForcePrefixCodes,
                contextMap.Slice(set * setContexts, setContexts),
                clusters,
                totals,
                scratch);

            // The stored code of each new cluster gives the code lengths of the later sets. ANS codes symbol s with
            // 12 - log2(frequency) bits of its 4096 states. A prefix code gives each used symbol its code length. A prefix code with
            // one symbol stores no length, so it cannot code any later histogram, as in libjxl.
            for (int c = previousCount; c < clusterCount; c++)
            {
                ReadOnlySpan<uint> cluster = clusters.Slice(c * stride, stride);
                Span<float> clusterBits = bits.Slice(c * stride, stride);
                clusterBits.Fill(float.PositiveInfinity);
                if (!usePrefixCodes)
                {
                    JxlAnsHistogram.Normalize(cluster[..LiteralSymbolStride], options.AnsHistogramStrategy, frequencies, fields, normalizeScratch);
                    for (int s = 0; s < LiteralSymbolStride; s++)
                    {
                        if (frequencies[s] != 0)
                        {
                            clusterBits[s] = JxlAnsDecoder.ProbabilityBits - EntropyEstimates.FastLog2((uint)frequencies[s]);
                        }
                    }

                    continue;
                }

                int alphabetSize = GetAlphabetSize(cluster);
                int first = cluster.IndexOfAnyExcept(0U);
                if (first < 0 || cluster[(first + 1)..alphabetSize].IndexOfAnyExcept(0U) < 0)
                {
                    continue;
                }

                this.BuildCodeLengths(cluster[..alphabetSize], MaximumPrefixCodeLength, lengths[..alphabetSize]);
                for (int s = 0; s < alphabetSize; s++)
                {
                    if (lengths[s] != 0)
                    {
                        clusterBits[s] = lengths[s];
                    }
                }
            }
        }

        return clusterCount;
    }

    /// <summary>
    /// Writes the copy fields of a stream header: the copy flag and, for a stream with copies, the first copy symbol, the shortest copy
    /// and the 0/0/0 configuration of the copy lengths with the 8-bit alphabet.
    /// </summary>
    /// <param name="useCopies">Whether the stream has copies.</param>
    /// <param name="minimumSymbol">The first copy length symbol: 224, or 512 for forced prefix codes.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteStreamHeader(bool useCopies, int minimumSymbol, Span<byte> output)
    {
        this.WriteBits(1, useCopies ? 1U : 0U, output);
        if (!useCopies)
        {
            return;
        }

        this.WriteU32((uint)minimumSymbol, (0, 224), (0, 512), (0, 4096), (15, 8), output);
        this.WriteU32(CopyMinimumLength, (0, 3), (0, 4), (2, 5), (8, 9), output);
        uint fields = JxlHybridUint.Zero.GetConfigurationBits(8, out int fieldBits);
        this.WriteBits(fieldBits, fields, output);
    }

    /// <summary>
    /// Writes the prefix codes of the clusters: the alphabet size of each cluster, then the code of each cluster.
    /// </summary>
    /// <param name="clusters">The counts of each cluster, with <paramref name="stride"/> counts each.</param>
    /// <param name="stride">The number of counts of each cluster.</param>
    /// <param name="clusterCount">The number of clusters.</param>
    /// <param name="lengths">Receives the code lengths of each cluster, with <paramref name="stride"/> entries each.</param>
    /// <param name="codes">Receives the codes of each cluster, with <paramref name="stride"/> entries each.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WritePrefixCodes(ReadOnlySpan<uint> clusters, int stride, int clusterCount, Span<byte> lengths, Span<uint> codes, Span<byte> output)
    {
        // The stream stores all alphabet sizes before the codes.
        for (int c = 0; c < clusterCount; c++)
        {
            this.WriteAlphabetSize(GetAlphabetSize(clusters.Slice(c * stride, stride)), output);
        }

        // The code entries past the alphabet size stay 0, so no symbol of the stream reads a stale code.
        lengths.Clear();
        codes.Clear();
        for (int c = 0; c < clusterCount; c++)
        {
            ReadOnlySpan<uint> cluster = clusters.Slice(c * stride, stride);
            int alphabetSize = GetAlphabetSize(cluster);
            this.WritePrefixCode(cluster[..alphabetSize], lengths.Slice(c * stride, alphabetSize), codes.Slice(c * stride, alphabetSize), output);
        }
    }

    /// <summary>
    /// Writes the values of a stream with one cluster, the 4/2/0 configuration and prefix codes. The literals between the copies go
    /// through the vector field operator.
    /// </summary>
    /// <param name="values">The values of the stream.</param>
    /// <param name="copies">The start, the length and the distance symbol of each copy, in stream order.</param>
    /// <param name="minimumSymbol">The first copy length symbol.</param>
    /// <param name="lengths">The code lengths of the cluster.</param>
    /// <param name="codes">The codes of the cluster. This method adds the code length in the high 16 bits of each entry.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteSingleClusterTokens(
        ReadOnlySpan<uint> values,
        ReadOnlySpan<int> copies,
        int minimumSymbol,
        ReadOnlySpan<byte> lengths,
        Span<uint> codes,
        Span<byte> output)
    {
        // The symbol table of the field operator: the code in the low 16 bits and the code length in the high 16 bits.
        for (int symbol = 0; symbol < codes.Length; symbol++)
        {
            codes[symbol] |= (uint)lengths[symbol] << 16;
        }

        // The bit state stays in locals as a 64-bit buffer, and each batch checks the buffer capacity once.
        ulong buffer = this.bits;
        int bufferBits = this.pendingBits;
        int bufferedBytes = this.bufferedBytes;
        ref int table = ref Unsafe.As<uint, int>(ref MemoryMarshal.GetReference(codes));
        int nextCopy = 0;
        int nextCopyStart = copies.IsEmpty ? int.MaxValue : copies[0];
        for (int i = 0; i < values.Length;)
        {
            if (bufferedBytes > output.Length - SymbolBatchBytes)
            {
                this.outputStream.Write(output[..bufferedBytes]);
                bufferedBytes = 0;
            }

            // A copy can end after the batch. The batch still has at most one copy or literal for each of its values.
            int end = Math.Min(values.Length, i + SymbolBatchSize);
            while (i < end)
            {
                if (i == nextCopyStart)
                {
                    // The copy length symbol, then the 4/2/0 token of the distance symbol, both in the one cluster.
                    int run = copies[nextCopy + 1];
                    JxlHybridUint.Zero.Encode((uint)(run - CopyMinimumLength), out uint lengthToken, out int lengthBitCount, out uint lengthBits);
                    int lengthEntry = Unsafe.Add(ref table, minimumSymbol + (int)lengthToken);
                    AppendSymbolField(lengthEntry, lengthBits, lengthBitCount, ref buffer, ref bufferBits, ref bufferedBytes, output);
                    JxlHybridUint.Encode420((uint)copies[nextCopy + 2], out uint distanceToken, out int distanceBitCount, out uint distanceBits);
                    int distanceEntry = Unsafe.Add(ref table, (int)distanceToken);
                    AppendSymbolField(distanceEntry, distanceBits, distanceBitCount, ref buffer, ref bufferBits, ref bufferedBytes, output);
                    i += run;
                    nextCopy += 3;
                    nextCopyStart = nextCopy < copies.Length ? copies[nextCopy] : int.MaxValue;
                    continue;
                }

                // A short literal segment between copies has no complete vector block, so it skips the vector traversal.
                int literalEnd = Math.Min(end, nextCopyStart);
                if (literalEnd - i < Vector128<uint>.Count)
                {
                    for (; i < literalEnd; i++)
                    {
                        ulong field = PrefixFieldOperator.GetField(values[i], ref table, out int fieldBits);
                        AppendField(field, fieldBits, ref buffer, ref bufferBits, ref bufferedBytes, output);
                    }

                    continue;
                }

                // The traversal is not inlined, and a local that a call takes by reference stays in memory for the whole method. So the
                // traversal takes copies of the bit state, and the bit state of this loop stays in registers.
                ulong segmentBuffer = buffer;
                int segmentBufferBits = bufferBits;
                int segmentBufferedBytes = bufferedBytes;
                AppendLiterals(values[i..literalEnd], ref table, ref segmentBuffer, ref segmentBufferBits, ref segmentBufferedBytes, output);
                buffer = segmentBuffer;
                bufferBits = segmentBufferBits;
                bufferedBytes = segmentBufferedBytes;
                i = literalEnd;
            }
        }

        this.EndFields(buffer, bufferBits, bufferedBytes, output);
    }

    /// <summary>
    /// Writes the tokens of a stream with prefix codes, with the cluster and the configuration of the context of each token.
    /// </summary>
    /// <param name="tokenValues">The value of each token.</param>
    /// <param name="tokenContexts">The context of each token, with the copy length flag for a copy length token.</param>
    /// <param name="contextMap">The cluster of each context.</param>
    /// <param name="configurations">The configuration of each cluster.</param>
    /// <param name="minimumSymbol">The first copy length symbol.</param>
    /// <param name="stride">The number of code entries of each cluster.</param>
    /// <param name="lengths">The code lengths of each cluster.</param>
    /// <param name="codes">The codes of each cluster.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WritePrefixStreamTokens(
        ReadOnlySpan<uint> tokenValues,
        ReadOnlySpan<uint> tokenContexts,
        ReadOnlySpan<byte> contextMap,
        ReadOnlySpan<JxlHybridUint> configurations,
        int minimumSymbol,
        int stride,
        ReadOnlySpan<byte> lengths,
        ReadOnlySpan<uint> codes,
        Span<byte> output)
    {
        ulong buffer = this.bits;
        int bufferBits = this.pendingBits;
        int bufferedBytes = this.bufferedBytes;
        for (int i = 0; i < tokenValues.Length;)
        {
            if (bufferedBytes > output.Length - SymbolBatchBytes)
            {
                this.outputStream.Write(output[..bufferedBytes]);
                bufferedBytes = 0;
            }

            // Each token writes at most a 15-bit code and 31 extra bits, so a batch of tokens fits the batch bytes.
            int end = Math.Min(tokenValues.Length, i + SymbolBatchSize);
            for (; i < end; i++)
            {
                // The token gives its symbol and extra bits with the configuration of its cluster. A copy length uses the 0/0/0
                // configuration of the stream header and follows the first copy symbol in the code of its cluster. An empty context
                // span means that all tokens use context 0.
                uint context = tokenContexts.IsEmpty ? 0U : tokenContexts[i];
                int offset;
                int symbol;
                int bitCount;
                uint extraBits;
                if (context >= JxlHybridUintSearch.CopyLengthFlag)
                {
                    offset = contextMap[(int)(context ^ JxlHybridUintSearch.CopyLengthFlag)] * stride;
                    JxlHybridUint.Zero.Encode(tokenValues[i], out uint lengthToken, out bitCount, out extraBits);
                    symbol = minimumSymbol + (int)lengthToken;
                }
                else
                {
                    int cluster = contextMap[(int)context];
                    offset = cluster * stride;
                    configurations[cluster].Encode(tokenValues[i], out uint token, out bitCount, out extraBits);
                    symbol = (int)token;
                }

                // The code is least-significant bit first, and the extra bits follow it, so one field holds both. A code of at most
                // 15 bits and at most 31 extra bits fit one 64-bit field.
                int codeLength = lengths[offset + symbol];
                ulong field = codes[offset + symbol] | ((ulong)extraBits << codeLength);
                AppendField(field, codeLength + bitCount, ref buffer, ref bufferBits, ref bufferedBytes, output);
            }
        }

        this.EndFields(buffer, bufferBits, bufferedBytes, output);
    }

    /// <summary>
    /// Writes the tokens of a stream with ANS, with the cluster and the configuration of the context of each token.
    /// </summary>
    /// <param name="tokenValues">The value of each token.</param>
    /// <param name="tokenContexts">The context of each token, with the copy length flag for a copy length token.</param>
    /// <param name="contextMap">The cluster of each context.</param>
    /// <param name="configurations">The configuration of each cluster.</param>
    /// <param name="minimumSymbol">The first copy length symbol.</param>
    /// <param name="tables">The ANS encoding tables of the clusters.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteAnsStreamTokens(
        ReadOnlySpan<uint> tokenValues,
        ReadOnlySpan<uint> tokenContexts,
        ReadOnlySpan<byte> contextMap,
        ReadOnlySpan<JxlHybridUint> configurations,
        int minimumSymbol,
        ReadOnlySpan<ushort> tables,
        Span<byte> output)
    {
        // One cluster with the 4/2/0 configuration and all tokens in context 0 codes the values directly, with no packed copy.
        if (tokenContexts.IsEmpty && configurations.Length == 1 && configurations[0].Is420)
        {
            this.WriteAnsValues(tokenValues, tables, output);
            return;
        }

        // The ANS coder visits the tokens in reverse order, so it needs all tokens of the stream first.
        using IMemoryOwner<ulong> packedOwner = this.memoryAllocator.Allocate<ulong>(tokenValues.Length);
        Span<ulong> packed = packedOwner.GetSpan()[..tokenValues.Length];

        // Each packed token holds its cluster, its symbol and its extra bits, in the layout of PackAnsToken.
        for (int i = 0; i < tokenValues.Length; i++)
        {
            uint context = tokenContexts.IsEmpty ? 0U : tokenContexts[i];
            if (context >= JxlHybridUintSearch.CopyLengthFlag)
            {
                int cluster = contextMap[(int)(context ^ JxlHybridUintSearch.CopyLengthFlag)];
                JxlHybridUint.Zero.Encode(tokenValues[i], out uint lengthToken, out int lengthBitCount, out uint lengthBits);
                packed[i] = PackAnsToken(cluster, minimumSymbol + (int)lengthToken, lengthBits, lengthBitCount);
            }
            else
            {
                int cluster = contextMap[(int)context];
                configurations[cluster].Encode(tokenValues[i], out uint token, out int bitCount, out uint extraBits);
                packed[i] = PackAnsToken(cluster, (int)token, extraBits, bitCount);
            }
        }

        this.WriteAnsTokens(packed, tables, output);
    }

    /// <summary>
    /// Appends one coded symbol and the extra bits of its value from a field operator table entry to the 64-bit field buffer.
    /// </summary>
    /// <param name="entry">The table entry: the code in the low 16 bits and the code length in the high 16 bits.</param>
    /// <param name="extraBits">The extra bits of the value.</param>
    /// <param name="extraBitCount">The number of extra bits.</param>
    /// <param name="buffer">The field buffer. Fewer than 64 bits are pending before and after the call.</param>
    /// <param name="bufferBits">The number of pending bits.</param>
    /// <param name="bufferedBytes">The number of bytes in the output buffer.</param>
    /// <param name="output">The output buffer.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AppendSymbolField(
        int entry,
        uint extraBits,
        int extraBitCount,
        ref ulong buffer,
        ref int bufferBits,
        ref int bufferedBytes,
        Span<byte> output)
    {
        int codeLength = entry >> 16;
        ulong field = (uint)(entry & 0xFFFF) | ((ulong)extraBits << codeLength);
        AppendField(field, codeLength + extraBitCount, ref buffer, ref bufferBits, ref bufferedBytes, output);
    }

    /// <summary>
    /// Gives the bit state of a token writer back to the encoder. The other writers keep fewer than 32 pending bits, so a complete low
    /// word moves on.
    /// </summary>
    /// <param name="buffer">The field buffer.</param>
    /// <param name="bufferBits">The number of pending bits.</param>
    /// <param name="bufferedBytes">The number of bytes in the output buffer.</param>
    /// <param name="output">The output buffer.</param>
    private void EndFields(ulong buffer, int bufferBits, int bufferedBytes, Span<byte> output)
    {
        // A writer without a field has not stored the buffer bytes yet, so the store here covers that case.
        BinaryPrimitives.WriteUInt64LittleEndian(output[bufferedBytes..], buffer);
        if (bufferBits >= 32)
        {
            bufferedBytes += sizeof(uint);
            buffer >>= 32;
            bufferBits -= 32;
        }

        this.bits = buffer;
        this.pendingBits = bufferBits;
        this.bufferedBytes = bufferedBytes;
    }

    /// <summary>
    /// Writes the copies of an LZ77 parse: the start, the length and the distance symbol of each copy. Literals need no entry.
    /// </summary>
    private ref struct CopyWriter : ILz77TokenWriter
    {
        /// <summary>
        /// The copies, with three entries for each copy.
        /// </summary>
        private readonly Span<int> copies;

        /// <summary>
        /// The distance multiplier of the short distances of the stream, or 0.
        /// </summary>
        private readonly int multiplier;

        /// <summary>
        /// Initializes a new instance of the <see cref="CopyWriter"/> struct.
        /// </summary>
        /// <param name="copies">Receives the copies, with three entries for each copy.</param>
        /// <param name="multiplier">The distance multiplier of the short distances of the stream, or 0.</param>
        public CopyWriter(Span<int> copies, int multiplier)
        {
            this.copies = copies;
            this.multiplier = multiplier;
            this.Count = 0;
        }

        /// <summary>
        /// Gets the number of copies.
        /// </summary>
        public int Count { get; private set; }

        /// <inheritdoc/>
        public readonly void WriteLiteral(int position)
        {
        }

        /// <inheritdoc/>
        public void WriteCopy(int position, int length, int distance)
        {
            int index = 3 * this.Count;
            this.copies[index] = position;
            this.copies[index + 1] = length;
            this.copies[index + 2] = Lz77DistanceCodes.GetSymbol(distance, this.multiplier);
            this.Count++;
        }
    }

    /// <summary>
    /// Gives the token costs of a stream to the optimal LZ77 parse, as libjxl estimates them from the tokens of the greedy copies.
    /// </summary>
    private readonly ref struct CopyCost : ILz77CostOperator
    {
        /// <summary>
        /// The values of the stream.
        /// </summary>
        private readonly ReadOnlySpan<uint> values;

        /// <summary>
        /// The context of each value, or empty when all values use context 0.
        /// </summary>
        private readonly ReadOnlySpan<uint> contexts;

        /// <summary>
        /// The cost of each token of each context, with <see cref="stride"/> costs for each context. The distance context is last.
        /// </summary>
        private readonly ReadOnlySpan<float> bits;

        /// <summary>
        /// The cost of each 0/0/0 copy length token.
        /// </summary>
        private readonly ReadOnlySpan<float> lengthBits;

        /// <summary>
        /// The number of costs of each context.
        /// </summary>
        private readonly int stride;

        /// <summary>
        /// The offset of the costs of the distance context.
        /// </summary>
        private readonly int distanceOffset;

        /// <summary>
        /// Initializes a new instance of the <see cref="CopyCost"/> struct.
        /// </summary>
        /// <param name="values">The values of the stream.</param>
        /// <param name="contexts">The context of each value, or empty when all values use context 0.</param>
        /// <param name="bits">The cost of each token of each context. The distance context is last.</param>
        /// <param name="lengthBits">The cost of each 0/0/0 copy length token.</param>
        /// <param name="stride">The number of costs of each context.</param>
        /// <param name="contextCount">The number of contexts of the stream syntax. The distances use this context.</param>
        public CopyCost(
            ReadOnlySpan<uint> values,
            ReadOnlySpan<uint> contexts,
            ReadOnlySpan<float> bits,
            ReadOnlySpan<float> lengthBits,
            int stride,
            int contextCount)
        {
            this.values = values;
            this.contexts = contexts;
            this.bits = bits;
            this.lengthBits = lengthBits;
            this.stride = stride;
            this.distanceOffset = contextCount * stride;
        }

        /// <inheritdoc/>
        public double GetLiteralCost(int position)
        {
            JxlHybridUint.Encode420(this.values[position], out uint token, out int bitCount, out _);
            int context = this.contexts.IsEmpty ? 0 : (int)this.contexts[position];
            return this.bits[(context * this.stride) + (int)token] + bitCount;
        }

        /// <inheritdoc/>
        public double GetLengthCost(int length)
        {
            JxlHybridUint.Zero.Encode((uint)(length - CopyMinimumLength), out uint token, out int bitCount, out _);
            return this.lengthBits[(int)token] + bitCount;
        }

        /// <inheritdoc/>
        public double GetDistanceCost(int symbol)
        {
            JxlHybridUint.Encode420((uint)symbol, out uint token, out int bitCount, out _);
            return this.bits[this.distanceOffset + (int)token] + bitCount;
        }
    }

    /// <summary>
    /// Gives the ANS costs of the clusters to <see cref="HistogramPairMerger"/>, and merges two clusters.
    /// </summary>
    /// <remarks>
    /// libjxl gives a histogram with symbols past the 256 symbols of ANS the largest cost, so it never merges. Here such a histogram costs
    /// 0 and a sum with such symbols costs infinity, so the merge cost is infinity and the pair is never merged, without a float overflow.
    /// </remarks>
    private readonly ref struct ClusterCostOperator : IHistogramCostOperator
    {
        /// <summary>
        /// The counts of each cluster.
        /// </summary>
        private readonly Span<uint> clusters;

        /// <summary>
        /// The number of counts of each cluster.
        /// </summary>
        private readonly int stride;

        /// <summary>
        /// The ANS cost of each cluster.
        /// </summary>
        private readonly Span<double> costs;

        /// <summary>
        /// Scratch for the sum of two clusters.
        /// </summary>
        private readonly Span<uint> sum;

        /// <summary>
        /// Scratch for the fields of the cost estimate.
        /// </summary>
        private readonly Span<ulong> fields;

        /// <summary>
        /// Scratch for the normalization of the cost estimate.
        /// </summary>
        private readonly Span<int> scratch;

        /// <summary>
        /// Initializes a new instance of the <see cref="ClusterCostOperator"/> struct.
        /// </summary>
        /// <param name="clusters">The counts of each cluster.</param>
        /// <param name="stride">The number of counts of each cluster.</param>
        /// <param name="costs">The ANS cost of each cluster.</param>
        /// <param name="sum">Scratch for the sum of two clusters, with <paramref name="stride"/> counts.</param>
        /// <param name="fields">Scratch for the fields of the cost estimate.</param>
        /// <param name="scratch">Scratch for the normalization of the cost estimate.</param>
        public ClusterCostOperator(Span<uint> clusters, int stride, Span<double> costs, Span<uint> sum, Span<ulong> fields, Span<int> scratch)
        {
            this.clusters = clusters;
            this.stride = stride;
            this.costs = costs;
            this.sum = sum;
            this.fields = fields;
            this.scratch = scratch;
        }

        /// <inheritdoc/>
        public double GetCost(int index) => this.costs[index];

        /// <inheritdoc/>
        public double GetMergedCost(int index1, int index2, double costThreshold)
        {
            // The cost of a merge is the ANS cost of the sum of the two clusters. libjxl always computes the full cost, so the threshold is
            // not used.
            ReadOnlySpan<uint> first = this.clusters.Slice(index1 * this.stride, this.stride);
            ReadOnlySpan<uint> second = this.clusters.Slice(index2 * this.stride, this.stride);
            for (int i = 0; i < this.sum.Length; i++)
            {
                this.sum[i] = first[i] + second[i];
            }

            return this.sum.LastIndexOfAnyExcept(0U) >= LiteralSymbolStride ? double.PositiveInfinity : this.GetPopulationCost(this.sum);
        }

        /// <inheritdoc/>
        public void Merge(int index1, int index2, double mergedCost)
        {
            Span<uint> first = this.clusters.Slice(index1 * this.stride, this.stride);
            ReadOnlySpan<uint> second = this.clusters.Slice(index2 * this.stride, this.stride);
            for (int i = 0; i < first.Length; i++)
            {
                first[i] += second[i];
            }

            this.costs[index1] = mergedCost;
        }

        /// <summary>
        /// Gets the ANS cost of a histogram, or 0 for a histogram with a symbol past the 256 symbols of ANS.
        /// </summary>
        /// <param name="histogram">The counts of the histogram.</param>
        /// <returns>The cost in bits.</returns>
        public double GetPopulationCost(ReadOnlySpan<uint> histogram)
        {
            int last = histogram.LastIndexOfAnyExcept(0U);
            return last >= LiteralSymbolStride ? 0D : JxlAnsHistogram.GetPopulationCost(histogram[..(last + 1)], this.fields, this.scratch);
        }
    }

    /// <summary>
    /// The entropy code of one or more streams with the copies and the tokens of each stream. It owns its pooled buffers until it is
    /// disposed. It is not a ref struct, so a frame can keep it until the sections of the streams write their tokens.
    /// </summary>
    private readonly struct EntropyStreams : IDisposable
    {
        /// <summary>
        /// The owner of the copies, then the index of the first copy of each stream, then the index of the first token of each stream.
        /// </summary>
        private readonly IMemoryOwner<int> indexOwner;

        /// <summary>
        /// The owner of the token values, then the token contexts, or null when the streams have no copies and their values are the tokens.
        /// </summary>
        private readonly IMemoryOwner<uint>? tokenOwner;

        /// <summary>
        /// The number of streams.
        /// </summary>
        private readonly int streamCount;

        /// <summary>
        /// The number of copy entries before the copy indices.
        /// </summary>
        private readonly int copyCapacity;

        /// <summary>
        /// The number of tokens of all streams.
        /// </summary>
        private readonly int tokenCount;

        /// <summary>
        /// Initializes a new instance of the <see cref="EntropyStreams"/> struct. The instance takes the owners.
        /// </summary>
        /// <param name="code">The entropy code of the streams.</param>
        /// <param name="indexOwner">The owner of the copies and the indices of each stream.</param>
        /// <param name="streamCount">The number of streams.</param>
        /// <param name="copyCapacity">The number of copy entries before the copy indices.</param>
        /// <param name="tokenOwner">The owner of the tokens, or null when the values are the tokens.</param>
        /// <param name="tokenCount">The number of tokens of all streams.</param>
        public EntropyStreams(EntropyCode code, IMemoryOwner<int> indexOwner, int streamCount, int copyCapacity, IMemoryOwner<uint>? tokenOwner, int tokenCount)
        {
            this.Code = code;
            this.indexOwner = indexOwner;
            this.streamCount = streamCount;
            this.copyCapacity = copyCapacity;
            this.tokenOwner = tokenOwner;
            this.tokenCount = tokenCount;
        }

        /// <summary>
        /// Gets the entropy code of the streams.
        /// </summary>
        public EntropyCode Code { get; }

        /// <summary>
        /// Gets a value indicating whether the streams keep their tokens. Otherwise the values of each stream are its tokens.
        /// </summary>
        public bool HasTokens => this.tokenOwner is not null;

        /// <summary>
        /// Gets the copies of one stream: the start in the stream, the length and the distance symbol of each copy.
        /// </summary>
        /// <param name="stream">The index of the stream.</param>
        /// <returns>The copies of the stream.</returns>
        public ReadOnlySpan<int> GetCopies(int stream)
        {
            Span<int> indices = this.indexOwner.GetSpan();
            int first = indices[this.copyCapacity + stream];
            int end = indices[this.copyCapacity + stream + 1];
            return indices[(3 * first)..(3 * end)];
        }

        /// <summary>
        /// Gets the token values of one stream.
        /// </summary>
        /// <param name="stream">The index of the stream.</param>
        /// <returns>The token values.</returns>
        public ReadOnlySpan<uint> GetTokenValues(int stream) => this.tokenOwner!.GetSpan()[this.GetTokenRange(stream)];

        /// <summary>
        /// Gets the token contexts of one stream, with the copy length flag for a copy length token.
        /// </summary>
        /// <param name="stream">The index of the stream.</param>
        /// <returns>The token contexts.</returns>
        public ReadOnlySpan<uint> GetTokenContexts(int stream)
            => this.tokenOwner!.GetSpan().Slice(this.tokenCount, this.tokenCount)[this.GetTokenRange(stream)];

        /// <summary>
        /// Disposes the pooled buffers of the code and the tokens.
        /// </summary>
        public void Dispose()
        {
            this.Code.Dispose();
            this.indexOwner.Dispose();
            this.tokenOwner?.Dispose();
        }

        /// <summary>
        /// Gets the token range of one stream.
        /// </summary>
        /// <param name="stream">The index of the stream.</param>
        /// <returns>The range of the tokens of the stream.</returns>
        private Range GetTokenRange(int stream)
        {
            int tokenStart = this.copyCapacity + this.streamCount + 1;
            Span<int> indices = this.indexOwner.GetSpan();
            return indices[tokenStart + stream]..indices[tokenStart + stream + 1];
        }
    }

    /// <summary>
    /// The entropy code of one or more streams: the token context map, the configuration of each cluster, and the prefix codes or the ANS
    /// tables. The code owns its pooled buffers until it is disposed. It is not a ref struct, so a VarDCT frame can keep the code of each
    /// AC pass until the AC groups write their tokens.
    /// </summary>
    private readonly struct EntropyCode : IDisposable
    {
        /// <summary>
        /// The owner of the token context map.
        /// </summary>
        private readonly IMemoryOwner<byte> contextMapOwner;

        /// <summary>
        /// The owner of the configurations.
        /// </summary>
        private readonly IMemoryOwner<JxlHybridUint> configurationOwner;

        /// <summary>
        /// The owner of the ANS tables, or null for prefix codes.
        /// </summary>
        private readonly IMemoryOwner<ushort>? tableOwner;

        /// <summary>
        /// The owner of the prefix code lengths, or null for ANS.
        /// </summary>
        private readonly IMemoryOwner<byte>? lengthOwner;

        /// <summary>
        /// The owner of the prefix codes, or null for ANS.
        /// </summary>
        private readonly IMemoryOwner<uint>? codeOwner;

        /// <summary>
        /// The number of token contexts, with the distance context of a stream with copies.
        /// </summary>
        private readonly int contextCount;

        /// <summary>
        /// Initializes a new instance of the <see cref="EntropyCode"/> struct. The code takes the owners.
        /// </summary>
        /// <param name="contextMapOwner">The owner of the token context map.</param>
        /// <param name="contextCount">The number of token contexts, with the distance context of a stream with copies.</param>
        /// <param name="configurationOwner">The owner of the configurations.</param>
        /// <param name="clusterCount">The number of clusters.</param>
        /// <param name="minimumSymbol">The first copy length symbol.</param>
        /// <param name="stride">The number of code entries of each cluster.</param>
        /// <param name="tableOwner">The owner of the ANS tables, or null for prefix codes.</param>
        /// <param name="lengthOwner">The owner of the prefix code lengths, or null for ANS.</param>
        /// <param name="codeOwner">The owner of the prefix codes, or null for ANS.</param>
        public EntropyCode(
            IMemoryOwner<byte> contextMapOwner,
            int contextCount,
            IMemoryOwner<JxlHybridUint> configurationOwner,
            int clusterCount,
            int minimumSymbol,
            int stride,
            IMemoryOwner<ushort>? tableOwner,
            IMemoryOwner<byte>? lengthOwner,
            IMemoryOwner<uint>? codeOwner)
        {
            this.contextMapOwner = contextMapOwner;
            this.contextCount = contextCount;
            this.configurationOwner = configurationOwner;
            this.ClusterCount = clusterCount;
            this.MinimumSymbol = minimumSymbol;
            this.Stride = stride;
            this.tableOwner = tableOwner;
            this.lengthOwner = lengthOwner;
            this.codeOwner = codeOwner;
        }

        /// <summary>
        /// Gets the number of clusters.
        /// </summary>
        public int ClusterCount { get; }

        /// <summary>
        /// Gets the first copy length symbol.
        /// </summary>
        public int MinimumSymbol { get; }

        /// <summary>
        /// Gets the number of code entries of each cluster.
        /// </summary>
        public int Stride { get; }

        /// <summary>
        /// Gets a value indicating whether the code uses prefix codes. Otherwise it uses ANS.
        /// </summary>
        public bool UsesPrefixCodes => this.tableOwner is null;

        /// <summary>
        /// Gets the cluster of each token context.
        /// </summary>
        public ReadOnlySpan<byte> ContextMap => this.contextMapOwner.GetSpan()[..this.contextCount];

        /// <summary>
        /// Gets the configuration of each cluster.
        /// </summary>
        public ReadOnlySpan<JxlHybridUint> Configurations => this.configurationOwner.GetSpan()[..this.ClusterCount];

        /// <summary>
        /// Gets the ANS tables of the clusters. It is empty for prefix codes.
        /// </summary>
        public ReadOnlySpan<ushort> Tables => this.tableOwner is null ? [] : this.tableOwner.GetSpan()[..(this.ClusterCount * AnsClusterTableSize)];

        /// <summary>
        /// Gets the prefix code lengths of the clusters. It is empty for ANS.
        /// </summary>
        public ReadOnlySpan<byte> Lengths => this.lengthOwner is null ? [] : this.lengthOwner.GetSpan()[..(this.ClusterCount * this.Stride)];

        /// <summary>
        /// Gets the prefix codes of the clusters. It is empty for ANS. The single-cluster writer adds the code lengths to the entries.
        /// </summary>
        public Span<uint> Codes => this.codeOwner is null ? [] : this.codeOwner.GetSpan()[..(this.ClusterCount * this.Stride)];

        /// <summary>
        /// Disposes the pooled buffers of the code.
        /// </summary>
        public void Dispose()
        {
            this.contextMapOwner.Dispose();
            this.configurationOwner.Dispose();
            this.tableOwner?.Dispose();
            this.lengthOwner?.Dispose();
            this.codeOwner?.Dispose();
        }
    }
}
