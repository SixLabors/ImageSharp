// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Buffers.Binary;
using System.Numerics.Tensors;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Compression;
using SixLabors.ImageSharp.Formats.Jxl.Components;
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
    /// <remarks>
    /// The stream is the one stream of <see cref="WriteStreamsCode"/>: the first <paramref name="length"/> entries of row 0.
    /// </remarks>
    /// <param name="options">The entropy options of the stream type.</param>
    /// <param name="values">
    /// The unsigned values in row 0, in stream order. Only the samples of a modular stream with a local tree can be empty: the global
    /// stream codes no channel when all channels are larger than a group. Then the code has one empty cluster with prefix codes.
    /// </param>
    /// <param name="contexts">The context of each value in row 0, or <see langword="null"/> when all values use context 0.</param>
    /// <param name="length">The number of values. Row 0 can be longer.</param>
    /// <param name="contextCount">The number of contexts of the stream syntax.</param>
    /// <param name="distanceMultiplier">The row width of the stream for the short copy distances, or 0 for a stream without rows.</param>
    /// <param name="output">The retained output buffer.</param>
    /// <param name="scratch">The entropy scratch of the encoder.</param>
    private void WriteSampleStream(
        in JxlEntropyOptions options,
        Buffer2D<uint> values,
        Buffer2D<uint>? contexts,
        int length,
        int contextCount,
        int distanceMultiplier,
        Span<byte> output,
        EntropyScratch scratch)
    {
        // One stream is the shortest list of streams that share a code. The header with the code comes first, then the tokens.
        // The code is used only here, so it keeps its parts in the scratch storage.
        using EntropyStreams streams = this.WriteStreamsCode(
            options, values, contexts, contextCount, [0], [0], [length], [distanceMultiplier], false, scratch, output);

        EntropyCode code = streams.Code;
        ReadOnlySpan<uint> streamValues = values.DangerousGetRowSpan(0)[..length];
        ReadOnlySpan<uint> streamContexts = contexts is null ? [] : contexts.DangerousGetRowSpan(0)[..length];
        this.WriteStreamTokens(
            streams, 0, streamValues, streamContexts, code.ContextMap, code.Configurations, code.Tables, code.Lengths, code.Codes, streams.AnsWords, output);
    }

    /// <summary>
    /// Builds the entropy code that one or more streams share and writes the stream header with the code. The result keeps the tokens of
    /// each stream for <see cref="WriteStreamTokens"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This method follows libjxl for a list of streams. It counts the 4/2/0 tokens of each context in all streams, and the copy search of
    /// the options selects copies inside each stream: a copy never crosses a stream boundary, because each stream starts a new decoder
    /// history. libjxl keeps the copies of all streams only when they save more than 0.2 bits for each value plus 16 bits. The histograms
    /// of the contexts, with the copy lengths and the copy distances, go to clusters. The streams use prefix codes for forced prefix codes,
    /// fewer than 100 tokens, the fastest clustering, or contexts with one symbol each, and ANS for the other streams.
    /// </para>
    /// <para>
    /// Each stream is a part of one row of the buffers, as libjxl keeps one token vector for each stream. A stream never crosses a row.
    /// Every pass over the streams gets the span of each stream once and gives it to the per-stream steps, so no step copies the values
    /// of all streams to one buffer. The tokens of streams with copies use the rows and the starts of the values, because a stream has
    /// never more tokens than values.
    /// </para>
    /// </remarks>
    /// <param name="options">The entropy options of the stream type.</param>
    /// <param name="values">The unsigned values of the streams. Stream s has the values of its row from its start, in stream order.</param>
    /// <param name="contexts">
    /// The context of each value, in the layout of <paramref name="values"/>, or <see langword="null"/> when all values use context 0.
    /// </param>
    /// <param name="contextCount">The number of contexts of the stream syntax.</param>
    /// <param name="streamRows">The row of each stream in <paramref name="values"/> and <paramref name="contexts"/>.</param>
    /// <param name="streamStarts">The first column of each stream in its row.</param>
    /// <param name="streamLengths">The number of values of each stream.</param>
    /// <param name="distanceMultipliers">The row width of each stream for the short copy distances, or 0 for a stream without rows.</param>
    /// <param name="retainCode">
    /// Whether the caller keeps the code while it builds other codes with <paramref name="scratch"/>. Then the code owns its parts.
    /// Otherwise the parts are in the scratch storage, which stays valid until the next code of the scratch.
    /// </param>
    /// <param name="scratch">The entropy scratch. A caller that builds several codes keeps one scratch for all of them.</param>
    /// <param name="output">The retained output buffer.</param>
    /// <returns>The entropy code with the tokens of each stream. The caller disposes it.</returns>
    private EntropyStreams WriteStreamsCode(
        in JxlEntropyOptions options,
        Buffer2D<uint> values,
        Buffer2D<uint>? contexts,
        int contextCount,
        ReadOnlySpan<int> streamRows,
        ReadOnlySpan<int> streamStarts,
        ReadOnlySpan<int> streamLengths,
        ReadOnlySpan<int> distanceMultipliers,
        bool retainCode,
        EntropyScratch scratch,
        Span<byte> output)
    {
        // One pass over each stream gives the 4/2/0 token counts. Only the run copy search reads the runs of values equal to the value
        // before them, so only that search finds them. A run has at least 3 values, and a different value or the end of its stream ends
        // it, so a stream of n values has fewer than n / 4 + 1 runs. The counts of streams without contexts go to four partial
        // histograms, so the count rows have at least four histograms.
        int streamCount = streamLengths.Length;

        // The rows hold more values than one span, so the total is a 64-bit sum. The copy index below holds up to one entry for each
        // value and seven entries for each stream, and its length is an int.
        long valueTotal = 0;
        foreach (int length in streamLengths)
        {
            valueTotal += length;
        }

        if (valueTotal + (7L * streamCount) + 1 > int.MaxValue)
        {
            throw new ImageFormatException("The JPEG XL entropy code has too many values for one frame.");
        }

        int valueCount = (int)valueTotal;
        bool findRuns = options.Lz77Method == JxlLz77Method.Rle;
        int runCapacity = findRuns ? 2 * ((valueCount / (CopyMinimumLength + 1)) + streamCount) : 0;
        int countRows = Math.Max(4, contextCount);
        Span<int> runs = [];
        Span<int> runStarts = [];
        if (findRuns)
        {
            Span<int> runStorage = scratch.GetRuns(runCapacity + streamCount + 1);
            runs = runStorage[..runCapacity];
            runStarts = runStorage.Slice(runCapacity, streamCount + 1);
        }

        Span<uint> tokenCounts = scratch.GetTokenCounts(countRows * TokenAlphabetSize);
        tokenCounts.Clear();
        int runCount = 0;
        for (int stream = 0; stream < streamCount; stream++)
        {
            int row = streamRows[stream];
            int start = streamStarts[stream];
            int length = streamLengths[stream];
            ReadOnlySpan<uint> streamValues = values.DangerousGetRowSpan(row).Slice(start, length);
            ReadOnlySpan<uint> streamContexts = contexts is null ? [] : contexts.DangerousGetRowSpan(row).Slice(start, length);
            if (!findRuns)
            {
                CountLiteralTokens(streamValues, streamContexts, tokenCounts);
                continue;
            }

            runStarts[stream] = runCount;
            if (length != 0)
            {
                runCount += CountTokens(streamValues, streamContexts, tokenCounts, runs[(2 * runCount)..]);
            }
        }

        if (findRuns)
        {
            runStarts[streamCount] = runCount;
        }

        if (contexts is null)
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

        // A copy search runs only when it can give a copy: a copy method, more values than the shortest copy, and for the run search at
        // least one run. Only then does the copy index exist. It holds the copies: the start in the stream, the length and the distance
        // symbol of each copy, in stream order. Each run gives at most one run copy. A greedy or optimal copy covers at least 3 values,
        // so a stream of n values has at most n / 3 copies. After the copies come the first copy of each stream with the copy count, then
        // the row, the start and the token count of each stream for the tokens with copies.
        bool searchCopies = options.Lz77Method != JxlLz77Method.None && valueCount > CopyMinimumLength && (!findRuns || runCount != 0);
        int copyCapacity = !searchCopies ? 0 : findRuns ? 3 * runCount : 3 * ((valueCount / CopyMinimumLength) + streamCount);

        // The returned streams take the index, token and word owners. If a step fails before the return, the catch block disposes the
        // index and token owners, and the code disposes itself when the word allocation fails.
        IMemoryOwner<int>? indexOwner = null;
        Buffer2D<uint>? tokenValues = null;
        Buffer2D<uint>? tokenContexts = null;
        try
        {
            int copyCount = 0;
            Span<int> indices = [];
            if (searchCopies)
            {
                indexOwner = this.memoryAllocator.Allocate<int>(copyCapacity + (4 * streamCount) + 1);
                indices = indexOwner.GetSpan();
                copyCount = this.FindCopies(
                    options,
                    values,
                    contexts,
                    contextCount,
                    tokenCounts,
                    runs,
                    runStarts,
                    streamRows,
                    streamStarts,
                    streamLengths,
                    distanceMultipliers,
                    valueCount,
                    indices[..copyCapacity],
                    indices.Slice(copyCapacity, streamCount + 1),
                    scratch);

                // Without kept copies, the streams need no copy index.
                if (copyCount == 0)
                {
                    indexOwner.Dispose();
                    indexOwner = null;
                }
            }

            // Without copies, the values are the tokens with their own contexts, and the token search already counted their 4/2/0 tokens.
            // Then the streams need no token copy and no second count.
            bool useCopies = copyCount > 0;
            Buffer2D<uint> codeValues = values;
            Buffer2D<uint>? codeContexts = contexts;
            ReadOnlySpan<int> codeLengths = streamLengths;
            ReadOnlySpan<uint> literalCounts = tokenCounts;
            int tokenCount = valueCount;
            if (useCopies)
            {
                // The tokens of each stream in order, with the context of each token. A copy gives a length token and a distance token.
                // The length token uses the context of the first copied value and has the copy length flag. The distance token uses the
                // distance context, after the contexts of the syntax. Each copy replaces at least 3 values with two tokens. Thus a stream
                // has its value count, less the copied values, plus two tokens for each copy, and its tokens fit the place of its values
                // in the token buffers.
                ReadOnlySpan<int> copies = indices[..copyCapacity];
                ReadOnlySpan<int> copyStarts = indices.Slice(copyCapacity, streamCount + 1);
                Span<int> tokenRows = indices.Slice(copyCapacity + streamCount + 1, streamCount);
                Span<int> tokenStarts = indices.Slice(copyCapacity + (2 * streamCount) + 1, streamCount);
                Span<int> tokenLengths = indices.Slice(copyCapacity + (3 * streamCount) + 1, streamCount);
                streamRows.CopyTo(tokenRows);
                streamStarts.CopyTo(tokenStarts);
                tokenValues = AllocateTokenRows(this.memoryAllocator, values.Width, values.Height);
                tokenContexts = AllocateTokenRows(this.memoryAllocator, values.Width, values.Height);
                tokenCount = 0;
                for (int stream = 0; stream < streamCount; stream++)
                {
                    int row = streamRows[stream];
                    int start = streamStarts[stream];
                    int length = streamLengths[stream];
                    ReadOnlySpan<int> streamCopies = copies[(3 * copyStarts[stream])..(3 * copyStarts[stream + 1])];
                    int streamTokens = length + (2 * (streamCopies.Length / 3));
                    for (int c = 1; c < streamCopies.Length; c += 3)
                    {
                        streamTokens -= streamCopies[c];
                    }

                    ReadOnlySpan<uint> streamContexts = contexts is null ? [] : contexts.DangerousGetRowSpan(row).Slice(start, length);
                    GetTokens(
                        values.DangerousGetRowSpan(row).Slice(start, length),
                        streamContexts,
                        streamCopies,
                        contextCount,
                        tokenValues.DangerousGetRowSpan(row).Slice(start, streamTokens),
                        tokenContexts.DangerousGetRowSpan(row).Slice(start, streamTokens));

                    tokenLengths[stream] = streamTokens;
                    tokenCount += streamTokens;
                }

                codeValues = tokenValues;
                codeContexts = tokenContexts;
                codeLengths = tokenLengths;
                literalCounts = [];
            }

            // The ANS coder visits the tokens of a stream in reverse order, so it collects their bits in 32-bit words before it writes
            // them. A token adds at most AnsMaximumTokenBits bits, and the words of the longest stream serve every stream of the code.
            int longestStream = 0;
            foreach (int length in codeLengths)
            {
                longestStream = Math.Max(longestStream, length);
            }

            // The entropy code of all streams from their tokens. The contexts of the streams are the contexts of their syntax.
            EntropyCode code = this.WriteEntropyCode(
                options,
                codeValues,
                codeContexts,
                streamRows,
                streamStarts,
                codeLengths,
                tokenCount,
                contextCount,
                useCopies,
                literalCounts,
                (int)(((long)longestStream * AnsMaximumTokenBits / 32) + 2),
                retainCode,
                scratch,
                output);

            return new EntropyStreams(code, indexOwner, streamCount, copyCapacity, tokenValues, tokenContexts);
        }
        catch
        {
            indexOwner?.Dispose();
            tokenValues?.Dispose();
            tokenContexts?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Allocates rows of token storage. Each row holds one or more streams.
    /// </summary>
    /// <remarks>
    /// A buffer of rows keeps each row inside one buffer of the allocator. When one row is larger than one buffer of the allocator, the
    /// rows get one contiguous buffer, so any row width is valid.
    /// </remarks>
    /// <param name="allocator">The allocator of the storage.</param>
    /// <param name="width">The number of tokens of each row.</param>
    /// <param name="height">The number of rows.</param>
    /// <returns>The token rows. Their values are not defined. The caller disposes them.</returns>
    private static Buffer2D<uint> AllocateTokenRows(MemoryAllocator allocator, int width, int height)
        => allocator.Allocate2D<uint>(width, height, (long)width * sizeof(uint) > allocator.GetBufferCapacityInBytes());

    /// <summary>
    /// Writes the tokens of one stream with the entropy code that it shares with the other streams of <see cref="WriteStreamsCode"/>.
    /// </summary>
    /// <remarks>
    /// The caller gets the spans of the code once for all streams of the code, so a loop over the streams does not get them again.
    /// </remarks>
    /// <param name="streams">The entropy code and the tokens of the streams.</param>
    /// <param name="stream">The index of the stream.</param>
    /// <param name="values">The values of the stream, as the code got them.</param>
    /// <param name="contexts">The contexts of the values of the stream, or empty when all values use context 0.</param>
    /// <param name="contextMap">The <see cref="EntropyCode.ContextMap"/> of the code.</param>
    /// <param name="configurations">The <see cref="EntropyCode.Configurations"/> of the code.</param>
    /// <param name="tables">The <see cref="EntropyCode.Tables"/> of the code.</param>
    /// <param name="lengths">The <see cref="EntropyCode.Lengths"/> of the code.</param>
    /// <param name="codes">The <see cref="EntropyCode.Codes"/> of the code.</param>
    /// <param name="ansWords">The <see cref="EntropyStreams.AnsWords"/> of the streams.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteStreamTokens(
        in EntropyStreams streams,
        int stream,
        ReadOnlySpan<uint> values,
        ReadOnlySpan<uint> contexts,
        ReadOnlySpan<byte> contextMap,
        ReadOnlySpan<JxlHybridUint> configurations,
        ReadOnlySpan<ushort> tables,
        ReadOnlySpan<byte> lengths,
        ReadOnlySpan<uint> codes,
        Span<uint> ansWords,
        Span<byte> output)
    {
        // One cluster with the 4/2/0 configuration and prefix codes writes its literals with the vector field operator.
        EntropyCode code = streams.Code;
        if (code.UsesSingleClusterTokens)
        {
            this.WriteSingleClusterTokens(values, streams.GetCopies(stream), code.MinimumSymbol, codes, output);
            return;
        }

        // Without copies, the values are the tokens with their own contexts.
        if (streams.HasTokens)
        {
            values = streams.GetTokenValues(stream);
            contexts = streams.GetTokenContexts(stream);
        }

        if (code.UsesPrefixCodes)
        {
            this.WritePrefixStreamTokens(values, contexts, contextMap, configurations, code.MinimumSymbol, code.Stride, lengths, codes, output);
            return;
        }

        this.WriteAnsStreamTokens(values, contexts, contextMap, configurations, code.MinimumSymbol, tables, ansWords, output);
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
    /// <param name="tokenValues">
    /// The value of each token of the streams. Stream s has the tokens of its row from its start. A copy length token has the length less
    /// the shortest copy.
    /// </param>
    /// <param name="tokenContexts">
    /// The context of each token, in the layout of <paramref name="tokenValues"/>, with <see cref="JxlHybridUintSearch.CopyLengthFlag"/>
    /// for a copy length token, or <see langword="null"/> when all tokens use context 0. The copy distances use context
    /// <paramref name="contextCount"/>.
    /// </param>
    /// <param name="streamRows">The row of each stream.</param>
    /// <param name="streamStarts">The first column of each stream in its row.</param>
    /// <param name="streamLengths">The number of tokens of each stream.</param>
    /// <param name="tokenCount">The number of tokens of all streams.</param>
    /// <param name="contextCount">The number of contexts of the tokens, without the distance context.</param>
    /// <param name="useCopies">Whether the streams have copies.</param>
    /// <param name="literalCounts">
    /// The 4/2/0 token counts of streams without copies, with <see cref="TokenAlphabetSize"/> counts for each context, when the caller
    /// has them, else empty. Then the method does not count the tokens again.
    /// </param>
    /// <param name="wordCount">The number of ANS bit words of the longest stream. A code with prefix codes keeps no words.</param>
    /// <param name="retainCode">
    /// Whether the code owns its parts. Otherwise the parts are in the scratch storage until the next code of <paramref name="scratch"/>.
    /// </param>
    /// <param name="scratch">The entropy scratch.</param>
    /// <param name="output">The retained output buffer.</param>
    /// <returns>The entropy code. The caller disposes it.</returns>
    private EntropyCode WriteEntropyCode(
        in JxlEntropyOptions options,
        Buffer2D<uint> tokenValues,
        Buffer2D<uint>? tokenContexts,
        ReadOnlySpan<int> streamRows,
        ReadOnlySpan<int> streamStarts,
        ReadOnlySpan<int> streamLengths,
        int tokenCount,
        int contextCount,
        bool useCopies,
        ReadOnlySpan<uint> literalCounts,
        int wordCount,
        bool retainCode,
        EntropyScratch scratch,
        Span<byte> output)
    {
        // The coded symbols of each context with the configuration of the options. A copy of fewer than 2^31 values has a 0/0/0 length
        // token of at most 32, so the copy symbols end before the first copy symbol plus 33.
        // libjxl puts the copy symbols at 512 for forced prefix codes, else at 224. Each literal token of a searched configuration is
        // less than 256, so a stream without copies needs 256 counts for each context.
        int minimumSymbol = options.ForcePrefixCodes ? 512 : CopySymbolStart;
        int symbolContexts = contextCount + (useCopies ? 1 : 0);

        // libjxl counts the histograms with the configuration of the method: 2/0/1 for a context map, else 4/2/0. The searched methods
        // recount each cluster later with the configuration that they choose.
        JxlHybridUint configuration = options.HybridUintMethod == JxlHybridUintMethod.ContextMap
            ? JxlHybridUintSearch.ContextMapConfiguration
            : JxlHybridUint.Split420;

        // The 4/2/0 configuration gives each token of a stream without copies a value less than TokenAlphabetSize. Then the token counts
        // of the caller are the context histograms, with TokenAlphabetSize counts each and with no copy. The clusters keep the stride of
        // the tokens of the searched configurations, and of the flat cluster of the histogram sets, which is 256. The method None keeps
        // the 4/2/0 configuration, so without histogram sets its clusters also use TokenAlphabetSize.
        bool useLiteralCounts = !literalCounts.IsEmpty && configuration.Is420;
        bool literalStride = useLiteralCounts && options.HybridUintMethod == JxlHybridUintMethod.None && options.HistogramSetCount == 0;
        int stride = useCopies ? minimumSymbol + 33 : literalStride ? TokenAlphabetSize : LiteralSymbolStride;
        int histogramStride = useLiteralCounts ? TokenAlphabetSize : stride;
        ReadOnlySpan<uint> symbolCounts;
        if (useLiteralCounts)
        {
            symbolCounts = literalCounts;
        }
        else
        {
            // Each stream adds the symbol counts of its tokens. Without contexts, all tokens use context 0.
            Span<uint> counts = scratch.GetSymbolCounts(symbolContexts * stride);
            counts.Clear();
            for (int stream = 0; stream < streamLengths.Length; stream++)
            {
                int row = streamRows[stream];
                int start = streamStarts[stream];
                int length = streamLengths[stream];
                ReadOnlySpan<uint> streamContexts = tokenContexts is null ? [] : tokenContexts.DangerousGetRowSpan(row).Slice(start, length);
                CountSymbols(tokenValues.DangerousGetRowSpan(row).Slice(start, length), streamContexts, configuration, stride, minimumSymbol, counts);
            }

            symbolCounts = counts;
        }

        // libjxl codes a stream with prefix codes when ANS cannot help: forced prefix codes, few tokens, the fastest clustering, or one
        // symbol in each context. A stream with histogram sets decides from the tokens of its first set.
        int setCount = options.HistogramSetCount;
        bool usePrefixCodes;
        if (setCount == 0)
        {
            usePrefixCodes = !UsesAns(symbolCounts, histogramStride, tokenCount, options);
        }
        else
        {
            ReadOnlySpan<uint> firstSet = symbolCounts[..(symbolContexts / setCount * histogramStride)];
            usePrefixCodes = !UsesAns(firstSet, histogramStride, TensorPrimitives.Sum(firstSet), options);
        }

        // The clusters: at most 4 for the fastest clustering, else at most 128. The best clustering then merges cluster pairs. Histogram
        // sets share at most 128 clusters, and their budget limits the clusters of each set.
        // The cluster scratch holds the cluster counts, a copy of them for the renumbering, and the totals and the used symbol lengths of
        // the clustering. The fast clustering penalizes a merge with a one-symbol histogram only for forced prefix codes, as libjxl does.
        int maximumClusters = setCount != 0
            ? MaximumFastClusterCount
            : Math.Min(symbolContexts, options.Clustering == JxlClustering.Fastest ? MaximumClusterCount : MaximumFastClusterCount);

        int clusterLength = (2 * maximumClusters * stride) + (2 * (symbolContexts + maximumClusters));
        Span<uint> clusterStorage = scratch.GetClusters(clusterLength);
        Span<float> clusterScratch = scratch.GetClusterScratch((4 * symbolContexts) + maximumClusters);
        Span<byte> contextMap = scratch.GetContextMap(symbolContexts);
        Span<uint> clusters = clusterStorage[..(maximumClusters * stride)];
        Span<uint> clusterScratchRows = clusterStorage.Slice(clusters.Length, clusters.Length);
        Span<uint> totals = clusterStorage.Slice(2 * clusters.Length, 2 * (symbolContexts + maximumClusters));
        int clusterCount;
        if (setCount != 0)
        {
            clusterCount = ClusterHistogramSets(
                symbolCounts, histogramStride, stride, options, usePrefixCodes, contextMap, clusters, totals, clusterScratch, scratch);
        }
        else
        {
            clusterCount = ClusterHistograms(
                symbolCounts, histogramStride, stride, 0, [], maximumClusters, options.ForcePrefixCodes, contextMap, clusters, totals, clusterScratch);

            if (options.Clustering == JxlClustering.Best && clusterCount > 1)
            {
                clusterCount = this.MergeClusters(clusters, stride, clusterCount, contextMap, scratch);
            }
        }

        clusters = clusters[..(clusterCount * stride)];

        // The code keeps all its parts in one buffer, sized for the clusters of the clustering. The renumbering below can only remove
        // clusters. Prefix codes keep no bit words, so the word count of the buffer is zero for them.
        int clusterCapacity = clusterCount;
        int codeWordCount = usePrefixCodes ? 0 : wordCount;
        int storageLength = EntropyCode.GetStorageLength(symbolContexts, clusterCapacity, stride, usePrefixCodes, codeWordCount);
        IMemoryOwner<uint> storageOwner = retainCode ? this.memoryAllocator.Allocate<uint>(storageLength) : scratch.GetCodeStorage(storageLength);

        // A retained code takes the storage. If a step fails before the return, the catch block disposes the storage of a retained code.
        try
        {
            EntropyCode.GetParts(
                storageOwner.GetSpan()[..storageLength],
                symbolContexts,
                clusterCapacity,
                stride,
                usePrefixCodes,
                codeWordCount,
                out Span<JxlHybridUint> configurations,
                out Span<byte> storedContextMap,
                out Span<ushort> tables,
                out _,
                out Span<uint> codes,
                out Span<byte> lengths);

            // The hybrid integer configuration of each cluster. libjxl chooses it after the clustering, so the search costs the tokens of a
            // whole cluster. The searched methods recount the clusters with their configurations, and the result gives the ANS alphabet size.
            // Only a search reads the search scratch. The clustering is complete, so the integer and field buffers are free.
            Span<int> searchIntegers = [];
            Span<uint> searchValues = [];
            Span<ulong> searchFields = [];
            if (JxlHybridUintSearch.GetScratchLengths(
                options.HybridUintMethod, options.Streaming, clusterCount, tokenCount, out int integerLength, out int valueLength))
            {
                searchIntegers = scratch.GetIntegers(integerLength);
                searchValues = scratch.GetSearchValues(valueLength);
                searchFields = scratch.GetFields(JxlAnsHistogram.MaximumFieldCount);
            }

            int logAlphabetSize = JxlHybridUintSearch.ChooseConfigurations(
                options.HybridUintMethod,
                tokenValues,
                tokenContexts,
                streamRows,
                streamStarts,
                streamLengths,
                tokenCount,
                contextMap,
                usePrefixCodes,
                options.Streaming,
                JxlHybridUint.Zero,
                useCopies ? (uint)minimumSymbol : uint.MaxValue,
                stride,
                clusters,
                configurations,
                searchIntegers,
                searchValues,
                searchFields);

            // The clusters in the order of their first context, as libjxl stores them. Then the context map numbers the clusters densely
            // from zero, and its move-to-front form is short. The stored context map is the token context map, with the distance context
            // last. A cluster without a context is not stored.
            clusterCount = RenumberClusters(
                contextMap, clusters, stride, configurations, clusterScratchRows[..clusters.Length], scratch.GetConfigurations(clusterCount));

            clusters = clusters[..(clusterCount * stride)];
            configurations = configurations[..clusterCount];
            contextMap.CopyTo(storedContextMap);

            // The decoder reads the stream header in this order: the copy fields, the context map with the distance context, the code type
            // with the ANS alphabet size, the configuration of each cluster, and the codes. A stream with one context has no context map.
            this.WriteStreamHeader(useCopies, minimumSymbol, output);
            if (symbolContexts > 1)
            {
                this.WriteContextMap(storedContextMap, clusterCount, scratch, output);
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
                tables = tables[..(clusterCount * AnsClusterTableSize)];
                this.WriteAnsDistributions(clusters, stride, [], clusterCount, logAlphabetSize, options.AnsHistogramStrategy, tables, scratch, output);
                return new EntropyCode(
                    storageOwner, retainCode, storageLength, symbolContexts, clusterCapacity, clusterCount, minimumSymbol, stride, false, false, codeWordCount);
            }

            lengths = lengths[..(clusterCount * stride)];
            codes = codes[..(clusterCount * stride)];
            this.WritePrefixCodes(clusters, stride, clusterCount, lengths, codes, scratch, output);

            // One cluster with the 4/2/0 configuration writes its literals with the vector field operator. Its symbol table holds the code
            // in the low 16 bits and the code length in the high 16 bits. The header is written, so the code gets the lengths once here
            // and not once for each stream.
            bool singleCluster = clusterCount == 1 && configurations[0].Is420;
            if (singleCluster)
            {
                for (int symbol = 0; symbol < codes.Length; symbol++)
                {
                    codes[symbol] |= (uint)lengths[symbol] << 16;
                }
            }

            return new EntropyCode(
                storageOwner, retainCode, storageLength, symbolContexts, clusterCapacity, clusterCount, minimumSymbol, stride, true, singleCluster, 0);
        }
        catch
        {
            if (retainCode)
            {
                storageOwner.Dispose();
            }

            throw;
        }
    }

    /// <summary>
    /// Adds the symbol counts of the tokens of one stream to the context rows: the token of a literal or a copy distance with the
    /// configuration of the counts, and the 0/0/0 token of a copy length after the first copy symbol.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A histogram scatter cannot use vector stores, because lanes can add to the same count. So the vector blocks compute the count
    /// index of each lane, and a scalar loop adds the counts. Lane i of a block holds token i of the block. The lane index is
    /// <c>row * stride + symbol</c>. The row is the context without <see cref="JxlHybridUintSearch.CopyLengthFlag"/>. The symbol is the
    /// token of the configuration, or the first copy symbol plus the 0/0/0 token when the flag is set. The flag is bit 31, so a signed
    /// compare with zero gives the mask of the copy length lanes.
    /// </para>
    /// <para>
    /// The vector forms of <see cref="JxlHybridUint.Encode(Vector128{uint}, out Vector128{uint}, out Vector128{uint}, out Vector128{uint})"/>
    /// and <see cref="JxlHybridUint.Encode000(Vector128{uint}, out Vector128{uint}, out Vector128{uint}, out Vector128{uint})"/> give the
    /// scalar token in each lane. Each lane computes both tokens and keeps one, so the vector index equals the scalar index. The tokens
    /// after the last complete block use the scalar loop.
    /// </para>
    /// </remarks>
    /// <param name="tokenValues">The value of each token of the stream.</param>
    /// <param name="tokenContexts">
    /// The context of each token, with <see cref="JxlHybridUintSearch.CopyLengthFlag"/> for a copy length token, or empty when all tokens
    /// use context 0.
    /// </param>
    /// <param name="configuration">The configuration of the literal and distance tokens.</param>
    /// <param name="stride">The number of counts of each context row.</param>
    /// <param name="minimumSymbol">The first copy length symbol.</param>
    /// <param name="counts">The count rows. The method adds to them.</param>
    private static void CountSymbols(
        ReadOnlySpan<uint> tokenValues,
        ReadOnlySpan<uint> tokenContexts,
        JxlHybridUint configuration,
        int stride,
        int minimumSymbol,
        Span<uint> counts)
    {
        ref uint source = ref MemoryMarshal.GetReference(tokenValues);
        ref uint contextBase = ref MemoryMarshal.GetReference(tokenContexts);
        ref uint countBase = ref MemoryMarshal.GetReference(counts);
        bool hasContexts = !tokenContexts.IsEmpty;
        const uint contextMask = ~JxlHybridUintSearch.CopyLengthFlag;
        InlineArray16<uint> indexStorage = default;
        ref uint indices = ref Unsafe.As<InlineArray16<uint>, uint>(ref indexStorage);
        int position = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            nuint blockCount = tokenValues.Length.Vector512Count<uint>();
            for (nuint block = 0; block < blockCount; block++, position += Vector512<uint>.Count)
            {
                Vector512<uint> lanes = Vector512.LoadUnsafe(ref source, (nuint)position);
                configuration.Encode(lanes, out Vector512<uint> symbols, out _, out _);
                if (hasContexts)
                {
                    Vector512<uint> context = Vector512.LoadUnsafe(ref contextBase, (nuint)position);
                    Vector512<uint> isLength = Vector512.LessThan(context.AsInt32(), Vector512<int>.Zero).AsUInt32();
                    JxlHybridUint.Encode000(lanes, out Vector512<uint> lengthTokens, out _, out _);
                    symbols = Vector512.ConditionalSelect(isLength, lengthTokens + Vector512.Create((uint)minimumSymbol), symbols);
                    symbols += (context & Vector512.Create(contextMask)) * (uint)stride;
                }

                symbols.StoreUnsafe(ref indices);
                AddSymbolCounts(ref countBase, ref indices, Vector512<uint>.Count);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint blockCount = (tokenValues.Length - position).Vector256Count<uint>();
            for (nuint block = 0; block < blockCount; block++, position += Vector256<uint>.Count)
            {
                Vector256<uint> lanes = Vector256.LoadUnsafe(ref source, (nuint)position);
                configuration.Encode(lanes, out Vector256<uint> symbols, out _, out _);
                if (hasContexts)
                {
                    Vector256<uint> context = Vector256.LoadUnsafe(ref contextBase, (nuint)position);
                    Vector256<uint> isLength = Vector256.LessThan(context.AsInt32(), Vector256<int>.Zero).AsUInt32();
                    JxlHybridUint.Encode000(lanes, out Vector256<uint> lengthTokens, out _, out _);
                    symbols = Vector256.ConditionalSelect(isLength, lengthTokens + Vector256.Create((uint)minimumSymbol), symbols);
                    symbols += (context & Vector256.Create(contextMask)) * (uint)stride;
                }

                symbols.StoreUnsafe(ref indices);
                AddSymbolCounts(ref countBase, ref indices, Vector256<uint>.Count);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint blockCount = (tokenValues.Length - position).Vector128Count<uint>();
            for (nuint block = 0; block < blockCount; block++, position += Vector128<uint>.Count)
            {
                Vector128<uint> lanes = Vector128.LoadUnsafe(ref source, (nuint)position);
                configuration.Encode(lanes, out Vector128<uint> symbols, out _, out _);
                if (hasContexts)
                {
                    Vector128<uint> context = Vector128.LoadUnsafe(ref contextBase, (nuint)position);
                    Vector128<uint> isLength = Vector128.LessThan(context.AsInt32(), Vector128<int>.Zero).AsUInt32();
                    JxlHybridUint.Encode000(lanes, out Vector128<uint> lengthTokens, out _, out _);
                    symbols = Vector128.ConditionalSelect(isLength, lengthTokens + Vector128.Create((uint)minimumSymbol), symbols);
                    symbols += (context & Vector128.Create(contextMask)) * (uint)stride;
                }

                symbols.StoreUnsafe(ref indices);
                AddSymbolCounts(ref countBase, ref indices, Vector128<uint>.Count);
            }
        }

        for (; position < tokenValues.Length; position++)
        {
            uint value = Unsafe.Add(ref source, (nuint)position);
            uint context = hasContexts ? Unsafe.Add(ref contextBase, (nuint)position) : 0U;
            uint symbol;
            if (context >= JxlHybridUintSearch.CopyLengthFlag)
            {
                // A copy length uses the 0/0/0 configuration of the stream header, and its symbol follows the first copy symbol.
                JxlHybridUint.Zero.Encode(value, out uint lengthToken, out _, out _);
                symbol = (uint)minimumSymbol + lengthToken;
            }
            else
            {
                // A literal and a copy distance use the configuration of their cluster. The distance context is the last row.
                configuration.Encode(value, out symbol, out _, out _);
            }

            Unsafe.Add(ref countBase, ((nuint)(context & contextMask) * (nuint)stride) + symbol)++;
        }
    }

    /// <summary>
    /// Adds one count for each count index of one vector block.
    /// </summary>
    /// <param name="counts">The first count of the count rows.</param>
    /// <param name="indices">The first count index of the block.</param>
    /// <param name="count">The number of indices.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddSymbolCounts(ref uint counts, ref uint indices, int count)
    {
        for (nuint lane = 0; lane < (uint)count; lane++)
        {
            Unsafe.Add(ref counts, (nuint)Unsafe.Add(ref indices, lane))++;
        }
    }

    /// <summary>
    /// Finds the copies of a list of streams with the copy search of their options, as libjxl does.
    /// </summary>
    /// <remarks>
    /// The run search copies runs of values equal to the value before them. The greedy search copies the longest match at each position.
    /// The optimal search runs the greedy search first. When the greedy copies save bits, it estimates the token costs from the greedy
    /// tokens of all streams and finds the cheapest literals and copies of each stream. libjxl keeps the run and greedy copies of all
    /// streams only when they save more than 0.2 bits for each value plus 16 bits. Each stream has its own matches, and a copy never
    /// crosses a stream boundary. Each pass over the streams gets the span of each stream once.
    /// </remarks>
    /// <param name="options">The entropy options of the streams. The copy method is not <see cref="JxlLz77Method.None"/>.</param>
    /// <param name="values">The values of the streams. Stream s has the values of its row from its start.</param>
    /// <param name="contexts">
    /// The context of each value, in the layout of <paramref name="values"/>, or <see langword="null"/> when all values use context 0.
    /// </param>
    /// <param name="contextCount">The number of contexts of the stream syntax.</param>
    /// <param name="tokenCounts">The 4/2/0 token counts of all streams, with <see cref="TokenAlphabetSize"/> counts for each context.</param>
    /// <param name="runs">The runs of each stream: the start in its stream, then the length of each run.</param>
    /// <param name="runStarts">The index of the first run of each stream, then the run count.</param>
    /// <param name="streamRows">The row of each stream.</param>
    /// <param name="streamStarts">The first column of each stream in its row.</param>
    /// <param name="streamLengths">The number of values of each stream.</param>
    /// <param name="distanceMultipliers">The row width of each stream, or 0.</param>
    /// <param name="valueCount">The number of values of all streams. It is more than <see cref="CopyMinimumLength"/>.</param>
    /// <param name="copies">Receives the start in its stream, the length and the distance symbol of each copy, stream after stream.</param>
    /// <param name="copyStarts">
    /// Receives the index of the first copy of each stream, then the copy count. Its values are not defined when the result is 0.
    /// </param>
    /// <param name="scratch">
    /// The scratch of the code. The search uses its code bit, symbol count, cluster scratch and match plane buffers. The clustering
    /// reads those buffers only after the search.
    /// </param>
    /// <returns>The number of kept copies.</returns>
    private int FindCopies(
        in JxlEntropyOptions options,
        Buffer2D<uint> values,
        Buffer2D<uint>? contexts,
        int contextCount,
        ReadOnlySpan<uint> tokenCounts,
        ReadOnlySpan<int> runs,
        ReadOnlySpan<int> runStarts,
        ReadOnlySpan<int> streamRows,
        ReadOnlySpan<int> streamStarts,
        ReadOnlySpan<int> streamLengths,
        ReadOnlySpan<int> distanceMultipliers,
        int valueCount,
        Span<int> copies,
        Span<int> copyStarts,
        EntropyScratch scratch)
    {
        // The token costs of each context, then the copy penalty of each context.
        int streamCount = streamLengths.Length;
        Span<float> bitStorage = scratch.GetCodeBits(tokenCounts.Length + contextCount);
        Span<float> tokenBits = bitStorage[..tokenCounts.Length];
        GetTokenBits(tokenCounts, TokenAlphabetSize, options.ForcePrefixCodes, tokenBits);
        float minimumSaving = (valueCount * 0.2F) + 16;
        float saving = 0;
        int copyCount = 0;
        if (options.Lz77Method == JxlLz77Method.Rle)
        {
            for (int stream = 0; stream < streamCount; stream++)
            {
                // A run copy has distance 1: the short distance symbol 1, (1, 0), of a stream with rows, else the symbol 0.
                int row = streamRows[stream];
                int start = streamStarts[stream];
                int length = streamLengths[stream];
                ReadOnlySpan<uint> streamContexts = contexts is null ? [] : contexts.DangerousGetRowSpan(row).Slice(start, length);
                ReadOnlySpan<int> streamRuns = runs[(2 * runStarts[stream])..(2 * runStarts[stream + 1])];
                copyStarts[stream] = copyCount;
                copyCount += SelectRunCopies(
                    values.DangerousGetRowSpan(row).Slice(start, length),
                    streamContexts,
                    tokenBits,
                    streamRuns,
                    distanceMultipliers[stream] != 0 ? 1 : 0,
                    copies[(3 * copyCount)..],
                    out float streamSaving);

                saving += streamSaving;
            }

            copyStarts[streamCount] = copyCount;
            return saving > minimumSaving ? copyCount : 0;
        }

        // The penalty of a context is 6 bits less the mean cost of its tokens, and at least 0: a copy symbol costs more in a context
        // whose tokens are cheap.
        Span<float> penalties = bitStorage.Slice(tokenCounts.Length, contextCount);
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
        // The match search reads the values as a plane at their flat positions. A row must fit one buffer of the allocator, so a row has
        // at most one buffer of values. The planes have the rows of the longest stream, so all streams share them. The search and the
        // parses take the value count of a stream, so they do not read the positions past its values.
        int candidates = options.Lz77Method == JxlLz77Method.Optimal ? OptimalCopyCandidates : GreedyCopyCandidates;
        int longestStream = TensorPrimitives.Max(streamLengths);
        int planeWidth = Math.Min(longestStream, Math.Max(1, this.memoryAllocator.GetBufferCapacityInBytes() / sizeof(uint)));
        scratch.GetMatchPlanes(planeWidth, ((longestStream - 1) / planeWidth) + 1, out Buffer2D<uint> plane, out Buffer2D<uint> offsetLength);
        for (int stream = 0; stream < streamCount; stream++)
        {
            int length = streamLengths[stream];
            copyStarts[stream] = copyCount;
            if (length <= CopyMinimumLength)
            {
                continue;
            }

            int row = streamRows[stream];
            int start = streamStarts[stream];
            ReadOnlySpan<uint> streamValues = values.DangerousGetRowSpan(row).Slice(start, length);
            ReadOnlySpan<uint> streamContexts = contexts is null ? [] : contexts.DangerousGetRowSpan(row).Slice(start, length);
            this.FindMatches(streamValues, distanceMultipliers[stream], candidates, plane, offsetLength);
            CopyWriter writer = new(copies[(3 * copyCount)..], distanceMultipliers[stream]);
            Lz77Parser.ParseGreedy(offsetLength, length, CopyMinimumLength, CopyMinimumLength, ref writer);
            saving += GetGreedySaving(streamValues, streamContexts, tokenBits, penalties, copies.Slice(3 * copyCount, 3 * writer.Count));
            copyCount += writer.Count;
        }

        copyStarts[streamCount] = copyCount;
        if (saving <= minimumSaving)
        {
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
        Span<uint> counts = scratch.GetSymbolCounts(costRows * stride);
        counts.Clear();
        Span<float> costStorage = scratch.GetClusterScratch((costRows * stride) + 33);
        Span<float> bits = costStorage[..(costRows * stride)];
        Span<float> lengthBits = costStorage.Slice(costRows * stride, 33);
        for (int stream = 0; stream < streamCount; stream++)
        {
            int row = streamRows[stream];
            int start = streamStarts[stream];
            int length = streamLengths[stream];
            ReadOnlySpan<uint> streamContexts = contexts is null ? [] : contexts.DangerousGetRowSpan(row).Slice(start, length);
            ReadOnlySpan<int> streamCopies = copies[(3 * copyStarts[stream])..(3 * copyStarts[stream + 1])];
            CountGreedyTokens(values.DangerousGetRowSpan(row).Slice(start, length), streamContexts, streamCopies, contextCount, stride, counts);
        }

        GetTokenBits(counts, stride, options.ForcePrefixCodes, bits);
        GetCopyLengthBits(counts, stride, contextCount, options.ForcePrefixCodes, lengthBits);

        // The greedy copies are counted, so the optimal copies replace them. libjxl builds the matches of each stream again for the
        // optimal parse, and keeps all its copies without a saving test.
        copyCount = 0;
        for (int stream = 0; stream < streamCount; stream++)
        {
            int length = streamLengths[stream];
            copyStarts[stream] = copyCount;
            if (length <= CopyMinimumLength)
            {
                continue;
            }

            int row = streamRows[stream];
            int start = streamStarts[stream];
            ReadOnlySpan<uint> streamValues = values.DangerousGetRowSpan(row).Slice(start, length);
            ReadOnlySpan<uint> streamContexts = contexts is null ? [] : contexts.DangerousGetRowSpan(row).Slice(start, length);
            this.FindMatches(streamValues, distanceMultipliers[stream], candidates, plane, offsetLength);
            CopyCost cost = new(streamValues, streamContexts, bits, lengthBits, stride, contextCount);
            CopyWriter writer = new(copies[(3 * copyCount)..], distanceMultipliers[stream]);
            Lz77Parser.ParseOptimal(this.memoryAllocator, offsetLength, length, distanceMultipliers[stream], CopyMinimumLength, ref cost, ref writer);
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
    /// <param name="plane">The value plane. It has rows of at most one allocator buffer and holds at least the values.</param>
    /// <param name="offsetLength">
    /// Receives the offset and the length of the match at each flat position. It has the dimensions of <paramref name="plane"/>.
    /// </param>
    private void FindMatches(ReadOnlySpan<uint> values, int distanceMultiplier, int candidates, Buffer2D<uint> plane, Buffer2D<uint> offsetLength)
    {
        // The flat position p is row p / width and column p % width of the plane, as the search reads it.
        int width = plane.Width;
        for (int start = 0, y = 0; start < values.Length; start += width, y++)
        {
            values.Slice(start, Math.Min(width, values.Length - start)).CopyTo(plane.DangerousGetRowSpan(y));
        }

        Lz77HashChain.Fill(this.memoryAllocator, plane, values.Length, distanceMultiplier, candidates, Lz77HashChain.MaxWindowSize, false, offsetLength);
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
        uint total = TensorPrimitives.Sum(counts[..(contextCount * stride)]);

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
    /// <param name="scratch">
    /// The scratch of the code. The merge uses its cluster cost, cluster number, search value, field and integer buffers. The code reads
    /// those buffers only after the merge.
    /// </param>
    /// <returns>The number of merged clusters.</returns>
    private int MergeClusters(Span<uint> clusters, int stride, int clusterCount, Span<byte> contextMap, EntropyScratch scratch)
    {
        Span<double> costs = scratch.GetClusterCosts(clusterCount);
        Span<ushort> merged = scratch.GetClusterNumbers(clusterCount);
        ClusterCostOperator costOperator = new(
            clusters,
            stride,
            costs,
            scratch.GetSearchValues(stride),
            scratch.GetFields(JxlAnsHistogram.MaximumFieldCount),
            scratch.GetIntegers(JxlAnsHistogram.ScratchLength));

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
    /// <param name="oldConfigurations">Scratch with the length of <paramref name="configurations"/>.</param>
    /// <returns>The number of used clusters.</returns>
    private static int RenumberClusters(
        Span<byte> contextMap,
        Span<uint> clusters,
        int stride,
        Span<JxlHybridUint> configurations,
        Span<uint> scratch,
        Span<JxlHybridUint> oldConfigurations)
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
    /// <param name="histograms">The histograms of all sets, set after set, with <paramref name="histogramStride"/> counts each.</param>
    /// <param name="histogramStride">The number of counts of each histogram, at most <paramref name="stride"/>.</param>
    /// <param name="stride">The number of counts of each cluster, at least 256.</param>
    /// <param name="options">The entropy options, with the set count.</param>
    /// <param name="usePrefixCodes">Whether the stream uses prefix codes. Otherwise it uses ANS.</param>
    /// <param name="contextMap">Receives the cluster of each context.</param>
    /// <param name="clusters">Receives the counts of each cluster, with space for 128 clusters.</param>
    /// <param name="totals">The totals scratch of the clustering of one set, as <see cref="ClusterHistograms"/> describes it, for 128 clusters.</param>
    /// <param name="scratch">The entropy and distance scratch of the clustering of one set, for 128 clusters.</param>
    /// <param name="entropyScratch">The entropy scratch for the stored codes of the clusters.</param>
    /// <returns>The number of clusters.</returns>
    private static int ClusterHistogramSets(
        ReadOnlySpan<uint> histograms,
        int histogramStride,
        int stride,
        in JxlEntropyOptions options,
        bool usePrefixCodes,
        Span<byte> contextMap,
        Span<uint> clusters,
        Span<uint> totals,
        Span<float> scratch,
        EntropyScratch entropyScratch)
    {
        const int flatCount = 16;
        int setCount = options.HistogramSetCount;
        int setContexts = contextMap.Length / setCount;

        // The code length of each symbol in the stored code of each cluster, then the scratch of one code: its lengths, the Huffman
        // tree, and the ANS frequencies with their normalization scratch and fields.
        Span<float> bits = entropyScratch.GetCodeBits(MaximumFastClusterCount * stride);
        Span<byte> lengths = entropyScratch.GetBytes(stride);
        Span<HuffmanTree> trees = entropyScratch.GetTrees(3 * stride);
        Span<int> frequencyStorage = entropyScratch.GetIntegers(LiteralSymbolStride + JxlAnsHistogram.ScratchLength);
        Span<int> frequencies = frequencyStorage[..LiteralSymbolStride];
        Span<int> normalizeScratch = frequencyStorage.Slice(LiteralSymbolStride, JxlAnsHistogram.ScratchLength);
        Span<ulong> fields = entropyScratch.GetFields(JxlAnsHistogram.MaximumFieldCount);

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
                histograms.Slice(set * setContexts * histogramStride, setContexts * histogramStride),
                histogramStride,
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

                BuildCodeLengths(cluster[..alphabetSize], MaximumPrefixCodeLength, lengths[..alphabetSize], trees);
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
    /// <param name="scratch">The entropy scratch. It gives the code scratch that every cluster uses in turn.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WritePrefixCodes(
        ReadOnlySpan<uint> clusters,
        int stride,
        int clusterCount,
        Span<byte> lengths,
        Span<uint> codes,
        EntropyScratch scratch,
        Span<byte> output)
    {
        // The code scratch serves the largest alphabet and the 18 symbols of the code-length code: 3 tree nodes and 2 table builder
        // entries for each symbol, and a token and its extra bits for each code length.
        int symbolLimit = Math.Max(stride, CodeLengthCodeCount);
        Span<HuffmanTree> trees = scratch.GetTrees(3 * symbolLimit);
        Span<int> work = scratch.GetIntegers(2 * symbolLimit);
        Span<byte> tokens = scratch.GetBytes(2 * stride);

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
            this.WritePrefixCode(
                cluster[..alphabetSize], lengths.Slice(c * stride, alphabetSize), codes.Slice(c * stride, alphabetSize), trees, work, tokens, output);
        }
    }

    /// <summary>
    /// Writes the values of a stream with one cluster, the 4/2/0 configuration and prefix codes. The literals between the copies go
    /// through the vector field operator.
    /// </summary>
    /// <param name="values">The values of the stream.</param>
    /// <param name="copies">The start, the length and the distance symbol of each copy, in stream order.</param>
    /// <param name="minimumSymbol">The first copy length symbol.</param>
    /// <param name="codes">
    /// The symbol table of the field operator: the code of each symbol of the cluster in the low 16 bits and the code length in the high
    /// 16 bits.
    /// </param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteSingleClusterTokens(
        ReadOnlySpan<uint> values,
        ReadOnlySpan<int> copies,
        int minimumSymbol,
        ReadOnlySpan<uint> codes,
        Span<byte> output)
    {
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
                    int lengthEntry = Unsafe.Add(ref table, (nuint)(minimumSymbol + (int)lengthToken));
                    AppendSymbolField(lengthEntry, lengthBits, lengthBitCount, ref buffer, ref bufferBits, ref bufferedBytes, output);
                    JxlHybridUint.Encode420((uint)copies[nextCopy + 2], out uint distanceToken, out int distanceBitCount, out uint distanceBits);
                    int distanceEntry = Unsafe.Add(ref table, (nuint)distanceToken);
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
    /// Writes the tokens of a stream with ANS, with the cluster and the configuration of the context of each token. The coder visits the
    /// tokens in reverse order and puts the bits of each token before the bits of the tokens after it. Then it writes the final state and
    /// the collected bits in stream order, as libjxl does.
    /// </summary>
    /// <param name="tokenValues">The value of each token.</param>
    /// <param name="tokenContexts">The context of each token, with the copy length flag for a copy length token.</param>
    /// <param name="contextMap">The cluster of each context.</param>
    /// <param name="configurations">The configuration of each cluster.</param>
    /// <param name="minimumSymbol">The first copy length symbol.</param>
    /// <param name="tables">The ANS encoding tables of the clusters.</param>
    /// <param name="words">Scratch for the collected bits of the stream: AnsMaximumTokenBits bits for each token, in 32-bit words, plus 2.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteAnsStreamTokens(
        ReadOnlySpan<uint> tokenValues,
        ReadOnlySpan<uint> tokenContexts,
        ReadOnlySpan<byte> contextMap,
        ReadOnlySpan<JxlHybridUint> configurations,
        int minimumSymbol,
        ReadOnlySpan<ushort> tables,
        Span<uint> words,
        Span<byte> output)
    {
        // One cluster with the 4/2/0 configuration and all tokens in context 0 codes the values with the fixed 4/2/0 split.
        if (tokenContexts.IsEmpty && configurations.Length == 1 && configurations[0].Is420)
        {
            this.WriteAnsValues(tokenValues, tables, words, output);
            return;
        }

        // The collected bits fill 32-bit words from the end of the buffer. The low register holds the bits before the stored words.
        int firstWord = words.Length;
        ulong low = 0;
        int lowBits = 0;
        uint state = AnsInitialState;
        bool hasContexts = !tokenContexts.IsEmpty;
        ref ushort tableBase = ref MemoryMarshal.GetReference(tables);
        ref uint valueBase = ref MemoryMarshal.GetReference(tokenValues);
        ref uint contextBase = ref MemoryMarshal.GetReference(tokenContexts);
        ref byte clusterBase = ref MemoryMarshal.GetReference(contextMap);
        ref JxlHybridUint configurationBase = ref MemoryMarshal.GetReference(configurations);

        // Each token finds its cluster and splits its value as the coder visits it, so the stream needs no packed copy of its tokens.
        // An empty context span means that all tokens use context 0.
        for (nuint i = (nuint)tokenValues.Length; i > 0;)
        {
            uint value = Unsafe.Add(ref valueBase, --i);
            uint context = hasContexts ? Unsafe.Add(ref contextBase, i) : 0U;
            nuint cluster;
            uint symbol;
            int bitCount;
            uint extraBits;
            if (context >= JxlHybridUintSearch.CopyLengthFlag)
            {
                // A copy length uses the 0/0/0 configuration of the stream header, and its symbol follows the first copy symbol.
                cluster = Unsafe.Add(ref clusterBase, (nuint)(context ^ JxlHybridUintSearch.CopyLengthFlag));
                JxlHybridUint.Zero.Encode(value, out uint lengthToken, out bitCount, out extraBits);
                symbol = (uint)minimumSymbol + lengthToken;
            }
            else
            {
                cluster = Unsafe.Add(ref clusterBase, (nuint)context);
                Unsafe.Add(ref configurationBase, cluster).Encode(value, out symbol, out bitCount, out extraBits);
            }

            ref ushort table = ref Unsafe.Add(ref tableBase, cluster * AnsClusterTableSize);
            PutAnsSymbol(ref table, symbol, extraBits, bitCount, ref state, ref low, ref lowBits, words, ref firstWord);
        }

        this.WriteAnsBits(state, low, lowBits, words[firstWord..], output);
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
    /// <remarks>
    /// Streams without copies keep no index and no tokens: their values are their tokens. Streams with copies keep the copy index and
    /// the token buffers. The tokens of each stream are in the row and from the start of its values.
    /// </remarks>
    private readonly struct EntropyStreams : IDisposable
    {
        /// <summary>
        /// The owner of the copies, then the index of the first copy of each stream with the copy count, then the token row, the token
        /// start and the token count of each stream. It is null when the streams have no copies.
        /// </summary>
        private readonly IMemoryOwner<int>? indexOwner;

        /// <summary>
        /// The token values, or null when the streams have no copies and their values are the tokens.
        /// </summary>
        private readonly Buffer2D<uint>? tokenValues;

        /// <summary>
        /// The token contexts, or null when the streams have no copies.
        /// </summary>
        private readonly Buffer2D<uint>? tokenContexts;

        /// <summary>
        /// The number of streams.
        /// </summary>
        private readonly int streamCount;

        /// <summary>
        /// The number of copy entries before the copy indices.
        /// </summary>
        private readonly int copyCapacity;

        /// <summary>
        /// Initializes a new instance of the <see cref="EntropyStreams"/> struct. The instance takes the owners.
        /// </summary>
        /// <param name="code">The entropy code of the streams.</param>
        /// <param name="indexOwner">The owner of the copies and the token layout of each stream, or null when the streams have no copies.</param>
        /// <param name="streamCount">The number of streams.</param>
        /// <param name="copyCapacity">The number of copy entries before the copy indices.</param>
        /// <param name="tokenValues">The token values, or null when the values are the tokens.</param>
        /// <param name="tokenContexts">The token contexts, or null when the values are the tokens.</param>
        public EntropyStreams(
            EntropyCode code,
            IMemoryOwner<int>? indexOwner,
            int streamCount,
            int copyCapacity,
            Buffer2D<uint>? tokenValues,
            Buffer2D<uint>? tokenContexts)
        {
            this.Code = code;
            this.indexOwner = indexOwner;
            this.streamCount = streamCount;
            this.copyCapacity = copyCapacity;
            this.tokenValues = tokenValues;
            this.tokenContexts = tokenContexts;
        }

        /// <summary>
        /// Gets the entropy code of the streams.
        /// </summary>
        public EntropyCode Code { get; }

        /// <summary>
        /// Gets a value indicating whether the streams keep their tokens. Otherwise the values of each stream are its tokens.
        /// </summary>
        public bool HasTokens => this.tokenValues is not null;

        /// <summary>
        /// Gets the collected bit words of the ANS coder. Each stream of the code uses them in turn. They are empty for prefix codes.
        /// </summary>
        public Span<uint> AnsWords => this.Code.AnsWords;

        /// <summary>
        /// Gets the copies of one stream: the start in the stream, the length and the distance symbol of each copy.
        /// </summary>
        /// <param name="stream">The index of the stream.</param>
        /// <returns>The copies of the stream. They are empty when the streams have no copies.</returns>
        public ReadOnlySpan<int> GetCopies(int stream)
        {
            if (this.indexOwner is null)
            {
                return [];
            }

            Span<int> indices = this.indexOwner.GetSpan();
            int first = indices[this.copyCapacity + stream];
            int end = indices[this.copyCapacity + stream + 1];
            return indices[(3 * first)..(3 * end)];
        }

        /// <summary>
        /// Gets the token values of one stream. The streams have tokens.
        /// </summary>
        /// <param name="stream">The index of the stream.</param>
        /// <returns>The token values.</returns>
        public ReadOnlySpan<uint> GetTokenValues(int stream) => this.GetStreamTokens(this.tokenValues!, stream);

        /// <summary>
        /// Gets the token contexts of one stream, with the copy length flag for a copy length token. The streams have tokens.
        /// </summary>
        /// <param name="stream">The index of the stream.</param>
        /// <returns>The token contexts.</returns>
        public ReadOnlySpan<uint> GetTokenContexts(int stream) => this.GetStreamTokens(this.tokenContexts!, stream);

        /// <summary>
        /// Disposes the pooled buffers of the code, the copies and the tokens.
        /// </summary>
        public void Dispose()
        {
            this.Code.Dispose();
            this.indexOwner?.Dispose();
            this.tokenValues?.Dispose();
            this.tokenContexts?.Dispose();
        }

        /// <summary>
        /// Gets the entries of one stream in a token buffer: the token count of the stream from its start in its row.
        /// </summary>
        /// <param name="tokens">The token values or the token contexts.</param>
        /// <param name="stream">The index of the stream.</param>
        /// <returns>The entries of the stream.</returns>
        private Span<uint> GetStreamTokens(Buffer2D<uint> tokens, int stream)
        {
            // The token rows, starts and counts follow the first copy of each stream with the copy count.
            ReadOnlySpan<int> layout = this.indexOwner!.GetSpan()[(this.copyCapacity + this.streamCount + 1)..];
            int row = layout[stream];
            int start = layout[this.streamCount + stream];
            int length = layout[(2 * this.streamCount) + stream];
            return tokens.DangerousGetRowSpan(row).Slice(start, length);
        }
    }

    /// <summary>
    /// The entropy code of one or more streams: the token context map, the configuration of each cluster, and the prefix codes or the ANS
    /// tables with the ANS bit words. The code owns one pooled buffer with all its parts until it is disposed. It is not a ref struct, so a
    /// VarDCT frame can keep the code of each AC pass until the AC groups write their tokens.
    /// </summary>
    /// <remarks>
    /// The buffer holds the parts in this order: the configurations, the context map, then the prefix codes and the prefix code lengths, or
    /// the ANS tables and the ANS bit words. Each part starts at a 32-bit entry, so each part keeps the alignment of its entries. The buffer
    /// has room for the clusters of the clustering. The stored clusters can be fewer.
    /// </remarks>
    private readonly struct EntropyCode : IDisposable
    {
        /// <summary>
        /// The owner of the parts of the code.
        /// </summary>
        private readonly IMemoryOwner<uint> storageOwner;

        /// <summary>
        /// Whether the code disposes <see cref="storageOwner"/>. A code in the scratch storage does not.
        /// </summary>
        private readonly bool ownsStorage;

        /// <summary>
        /// The number of 32-bit entries of the parts.
        /// </summary>
        private readonly int storageLength;

        /// <summary>
        /// The number of token contexts, with the distance context of a stream with copies.
        /// </summary>
        private readonly int contextCount;

        /// <summary>
        /// The number of clusters that the buffer has room for.
        /// </summary>
        private readonly int clusterCapacity;

        /// <summary>
        /// The number of ANS bit words, or 0 for prefix codes.
        /// </summary>
        private readonly int wordCount;

        /// <summary>
        /// Initializes a new instance of the <see cref="EntropyCode"/> struct.
        /// </summary>
        /// <param name="storageOwner">The owner of the parts, in the layout that <see cref="GetStorageLength"/> sizes.</param>
        /// <param name="ownsStorage">Whether the code takes <paramref name="storageOwner"/> and disposes it.</param>
        /// <param name="storageLength">The number of 32-bit entries of the parts.</param>
        /// <param name="contextCount">The number of token contexts, with the distance context of a stream with copies.</param>
        /// <param name="clusterCapacity">The number of clusters that the buffer has room for.</param>
        /// <param name="clusterCount">The number of clusters.</param>
        /// <param name="minimumSymbol">The first copy length symbol.</param>
        /// <param name="stride">The number of code entries of each cluster.</param>
        /// <param name="usesPrefixCodes">Whether the code uses prefix codes. Otherwise it uses ANS.</param>
        /// <param name="usesSingleClusterTokens">
        /// Whether the code has one cluster with the 4/2/0 configuration and prefix codes. Then each code entry also holds its code length
        /// in the high 16 bits.
        /// </param>
        /// <param name="wordCount">The number of ANS bit words, or 0 for prefix codes.</param>
        public EntropyCode(
            IMemoryOwner<uint> storageOwner,
            bool ownsStorage,
            int storageLength,
            int contextCount,
            int clusterCapacity,
            int clusterCount,
            int minimumSymbol,
            int stride,
            bool usesPrefixCodes,
            bool usesSingleClusterTokens,
            int wordCount)
        {
            this.storageOwner = storageOwner;
            this.ownsStorage = ownsStorage;
            this.storageLength = storageLength;
            this.contextCount = contextCount;
            this.clusterCapacity = clusterCapacity;
            this.ClusterCount = clusterCount;
            this.MinimumSymbol = minimumSymbol;
            this.Stride = stride;
            this.UsesPrefixCodes = usesPrefixCodes;
            this.UsesSingleClusterTokens = usesSingleClusterTokens;
            this.wordCount = wordCount;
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
        public bool UsesPrefixCodes { get; }

        /// <summary>
        /// Gets a value indicating whether the code has one cluster with the 4/2/0 configuration and prefix codes. Then the streams write
        /// their literals with the vector field operator, and each entry of <see cref="Codes"/> holds the code length in the high 16 bits.
        /// </summary>
        public bool UsesSingleClusterTokens { get; }

        /// <summary>
        /// Gets the cluster of each token context.
        /// </summary>
        public ReadOnlySpan<byte> ContextMap
        {
            get
            {
                this.GetParts(out _, out Span<byte> contextMap, out _, out _, out _, out _);
                return contextMap;
            }
        }

        /// <summary>
        /// Gets the configuration of each cluster.
        /// </summary>
        public ReadOnlySpan<JxlHybridUint> Configurations
        {
            get
            {
                this.GetParts(out Span<JxlHybridUint> configurations, out _, out _, out _, out _, out _);
                return configurations[..this.ClusterCount];
            }
        }

        /// <summary>
        /// Gets the ANS tables of the clusters. It is empty for prefix codes.
        /// </summary>
        public ReadOnlySpan<ushort> Tables
        {
            get
            {
                this.GetParts(out _, out _, out Span<ushort> tables, out _, out _, out _);
                return this.UsesPrefixCodes ? [] : tables[..(this.ClusterCount * AnsClusterTableSize)];
            }
        }

        /// <summary>
        /// Gets the collected bit words of the ANS coder, with room for the longest stream. Each stream of the code uses them in turn. They
        /// are empty for prefix codes.
        /// </summary>
        public Span<uint> AnsWords
        {
            get
            {
                this.GetParts(out _, out _, out _, out Span<uint> words, out _, out _);
                return words;
            }
        }

        /// <summary>
        /// Gets the prefix code lengths of the clusters. It is empty for ANS.
        /// </summary>
        public ReadOnlySpan<byte> Lengths
        {
            get
            {
                this.GetParts(out _, out _, out _, out _, out _, out Span<byte> lengths);
                return this.UsesPrefixCodes ? lengths[..(this.ClusterCount * this.Stride)] : [];
            }
        }

        /// <summary>
        /// Gets the prefix codes of the clusters. It is empty for ANS. When <see cref="UsesSingleClusterTokens"/> is set, each entry also
        /// holds its code length in the high 16 bits.
        /// </summary>
        public ReadOnlySpan<uint> Codes
        {
            get
            {
                this.GetParts(out _, out _, out _, out _, out Span<uint> codes, out _);
                return this.UsesPrefixCodes ? codes[..(this.ClusterCount * this.Stride)] : [];
            }
        }

        /// <summary>
        /// Gets the number of 32-bit entries of the parts of a code.
        /// </summary>
        /// <param name="contextCount">The number of token contexts.</param>
        /// <param name="clusterCapacity">The number of clusters that the buffer has room for.</param>
        /// <param name="stride">The number of code entries of each cluster.</param>
        /// <param name="usesPrefixCodes">Whether the code uses prefix codes. Otherwise it uses ANS.</param>
        /// <param name="wordCount">The number of ANS bit words, or 0 for prefix codes.</param>
        /// <returns>The number of entries.</returns>
        public static int GetStorageLength(int contextCount, int clusterCapacity, int stride, bool usesPrefixCodes, int wordCount)
        {
            int length = GetEntryCount(clusterCapacity * Unsafe.SizeOf<JxlHybridUint>()) + GetEntryCount(contextCount);
            return usesPrefixCodes
                ? length + (clusterCapacity * stride) + GetEntryCount(clusterCapacity * stride)
                : length + GetEntryCount(clusterCapacity * AnsClusterTableSize * sizeof(ushort)) + wordCount;
        }

        /// <summary>
        /// Gets the parts of a code from its buffer. The parts of the other code type are empty.
        /// </summary>
        /// <param name="storage">The <see cref="GetStorageLength"/> entries of the buffer.</param>
        /// <param name="contextCount">The number of token contexts.</param>
        /// <param name="clusterCapacity">The number of clusters that the buffer has room for.</param>
        /// <param name="stride">The number of code entries of each cluster.</param>
        /// <param name="usesPrefixCodes">Whether the code uses prefix codes. Otherwise it uses ANS.</param>
        /// <param name="wordCount">The number of ANS bit words, or 0 for prefix codes.</param>
        /// <param name="configurations">Receives the configuration of each cluster of the capacity.</param>
        /// <param name="contextMap">Receives the cluster of each token context.</param>
        /// <param name="tables">Receives the ANS tables of each cluster of the capacity.</param>
        /// <param name="words">Receives the ANS bit words.</param>
        /// <param name="codes">Receives the prefix codes of each cluster of the capacity.</param>
        /// <param name="lengths">Receives the prefix code lengths of each cluster of the capacity.</param>
        public static void GetParts(
            Span<uint> storage,
            int contextCount,
            int clusterCapacity,
            int stride,
            bool usesPrefixCodes,
            int wordCount,
            out Span<JxlHybridUint> configurations,
            out Span<byte> contextMap,
            out Span<ushort> tables,
            out Span<uint> words,
            out Span<uint> codes,
            out Span<byte> lengths)
        {
            int configurationEntries = GetEntryCount(clusterCapacity * Unsafe.SizeOf<JxlHybridUint>());
            int contextMapEntries = GetEntryCount(contextCount);
            configurations = MemoryMarshal.Cast<uint, JxlHybridUint>(storage[..configurationEntries])[..clusterCapacity];
            contextMap = MemoryMarshal.AsBytes(storage.Slice(configurationEntries, contextMapEntries))[..contextCount];
            Span<uint> codeStorage = storage[(configurationEntries + contextMapEntries)..];
            if (usesPrefixCodes)
            {
                int codeCount = clusterCapacity * stride;
                codes = codeStorage[..codeCount];
                lengths = MemoryMarshal.AsBytes(codeStorage.Slice(codeCount, GetEntryCount(codeCount)))[..codeCount];
                tables = [];
                words = [];
                return;
            }

            int tableCount = clusterCapacity * AnsClusterTableSize;
            int tableEntries = GetEntryCount(tableCount * sizeof(ushort));
            tables = MemoryMarshal.Cast<uint, ushort>(codeStorage[..tableEntries])[..tableCount];
            words = codeStorage.Slice(tableEntries, wordCount);
            codes = [];
            lengths = [];
        }

        /// <summary>
        /// Disposes the pooled buffer of the code when the code owns it.
        /// </summary>
        public void Dispose()
        {
            if (this.ownsStorage)
            {
                this.storageOwner.Dispose();
            }
        }

        /// <summary>
        /// Gets the number of 32-bit entries that hold a number of bytes.
        /// </summary>
        /// <param name="byteCount">The number of bytes.</param>
        /// <returns>The number of entries.</returns>
        private static int GetEntryCount(int byteCount) => (byteCount + sizeof(uint) - 1) / sizeof(uint);

        /// <summary>
        /// Gets the parts of this code.
        /// </summary>
        /// <param name="configurations">Receives the configuration of each cluster of the capacity.</param>
        /// <param name="contextMap">Receives the cluster of each token context.</param>
        /// <param name="tables">Receives the ANS tables of each cluster of the capacity.</param>
        /// <param name="words">Receives the ANS bit words.</param>
        /// <param name="codes">Receives the prefix codes of each cluster of the capacity.</param>
        /// <param name="lengths">Receives the prefix code lengths of each cluster of the capacity.</param>
        private void GetParts(
            out Span<JxlHybridUint> configurations,
            out Span<byte> contextMap,
            out Span<ushort> tables,
            out Span<uint> words,
            out Span<uint> codes,
            out Span<byte> lengths)
            => GetParts(
                this.storageOwner.GetSpan()[..this.storageLength],
                this.contextCount,
                this.clusterCapacity,
                this.Stride,
                this.UsesPrefixCodes,
                this.wordCount,
                out configurations,
                out contextMap,
                out tables,
                out words,
                out codes,
                out lengths);
    }

    /// <summary>
    /// The pooled work buffers of the entropy code search. A caller that builds several codes keeps one scratch for all of them, so each
    /// buffer is allocated once and grows only when a later code needs more.
    /// </summary>
    /// <remarks>
    /// Each getter owns one buffer. A getter call can replace its buffer, so a span from a getter is valid until the next call of the same
    /// getter. The buffers are not cleared: a caller clears the part that it counts into.
    /// </remarks>
    private sealed class EntropyScratch : IDisposable
    {
        /// <summary>
        /// The allocator of the buffers.
        /// </summary>
        private readonly MemoryAllocator allocator;

        /// <summary>
        /// The owner of the 4/2/0 token count rows.
        /// </summary>
        private IMemoryOwner<uint>? tokenCountOwner;

        /// <summary>
        /// The number of entries of <see cref="tokenCountOwner"/>, or 0 before its first allocation.
        /// </summary>
        private int tokenCountCapacity;

        /// <summary>
        /// The owner of the runs and the first run of each stream.
        /// </summary>
        private IMemoryOwner<int>? runOwner;

        /// <summary>
        /// The number of entries of <see cref="runOwner"/>, or 0 before its first allocation.
        /// </summary>
        private int runCapacity;

        /// <summary>
        /// The owner of the symbol counts of the contexts.
        /// </summary>
        private IMemoryOwner<uint>? symbolCountOwner;

        /// <summary>
        /// The number of entries of <see cref="symbolCountOwner"/>, or 0 before its first allocation.
        /// </summary>
        private int symbolCountCapacity;

        /// <summary>
        /// The owner of the cluster histograms.
        /// </summary>
        private IMemoryOwner<uint>? clusterOwner;

        /// <summary>
        /// The number of entries of <see cref="clusterOwner"/>, or 0 before its first allocation.
        /// </summary>
        private int clusterCapacity;

        /// <summary>
        /// The owner of the cluster search scratch.
        /// </summary>
        private IMemoryOwner<float>? clusterScratchOwner;

        /// <summary>
        /// The number of entries of <see cref="clusterScratchOwner"/>, or 0 before its first allocation.
        /// </summary>
        private int clusterScratchCapacity;

        /// <summary>
        /// The token value row of <see cref="GetTokenRows"/>, or null before its first allocation.
        /// </summary>
        private Buffer2D<uint>? tokenValueRow;

        /// <summary>
        /// The token context row of <see cref="GetTokenRows"/>, or null before its first allocation.
        /// </summary>
        private Buffer2D<uint>? tokenContextRow;

        /// <summary>
        /// The width of <see cref="tokenValueRow"/> and <see cref="tokenContextRow"/>, or 0 before their allocation.
        /// </summary>
        private int tokenRowCapacity;

        /// <summary>
        /// The owner of the parts of a code that is used only until the next code of this scratch.
        /// </summary>
        private IMemoryOwner<uint>? codeStorageOwner;

        /// <summary>
        /// The number of entries of <see cref="codeStorageOwner"/>, or 0 before its first allocation.
        /// </summary>
        private int codeStorageCapacity;

        /// <summary>
        /// The owner of the cluster of each context while the clustering runs.
        /// </summary>
        private IMemoryOwner<byte>? contextMapOwner;

        /// <summary>
        /// The number of entries of <see cref="contextMapOwner"/>, or 0 before its first allocation.
        /// </summary>
        private int contextMapCapacity;

        /// <summary>
        /// The owner of the configurations in the old cluster order.
        /// </summary>
        private IMemoryOwner<JxlHybridUint>? configurationOwner;

        /// <summary>
        /// The number of entries of <see cref="configurationOwner"/>, or 0 before its first allocation.
        /// </summary>
        private int configurationCapacity;

        /// <summary>
        /// The owner of the ANS distribution fields.
        /// </summary>
        private IMemoryOwner<ulong>? fieldOwner;

        /// <summary>
        /// The number of entries of <see cref="fieldOwner"/>, or 0 before its first allocation.
        /// </summary>
        private int fieldCapacity;

        /// <summary>
        /// The owner of the integer work buffer.
        /// </summary>
        private IMemoryOwner<int>? integerOwner;

        /// <summary>
        /// The number of entries of <see cref="integerOwner"/>, or 0 before its first allocation.
        /// </summary>
        private int integerCapacity;

        /// <summary>
        /// The owner of the alias table buckets.
        /// </summary>
        private IMemoryOwner<JxlAnsDecoder.Bucket>? bucketOwner;

        /// <summary>
        /// The number of entries of <see cref="bucketOwner"/>, or 0 before its first allocation.
        /// </summary>
        private int bucketCapacity;

        /// <summary>
        /// The owner of the Huffman tree nodes.
        /// </summary>
        private IMemoryOwner<HuffmanTree>? treeOwner;

        /// <summary>
        /// The number of entries of <see cref="treeOwner"/>, or 0 before its first allocation.
        /// </summary>
        private int treeCapacity;

        /// <summary>
        /// The owner of the byte work buffer.
        /// </summary>
        private IMemoryOwner<byte>? byteOwner;

        /// <summary>
        /// The number of entries of <see cref="byteOwner"/>, or 0 before its first allocation.
        /// </summary>
        private int byteCapacity;

        /// <summary>
        /// The owner of the code bit estimates.
        /// </summary>
        private IMemoryOwner<float>? codeBitOwner;

        /// <summary>
        /// The number of entries of <see cref="codeBitOwner"/>, or 0 before its first allocation.
        /// </summary>
        private int codeBitCapacity;

        /// <summary>
        /// The owner of the unsigned scratch of the hybrid integer search.
        /// </summary>
        private IMemoryOwner<uint>? searchValueOwner;

        /// <summary>
        /// The number of entries of <see cref="searchValueOwner"/>, or 0 before its first allocation.
        /// </summary>
        private int searchValueCapacity;

        /// <summary>
        /// The owner of the cluster costs of the best clustering.
        /// </summary>
        private IMemoryOwner<double>? clusterCostOwner;

        /// <summary>
        /// The number of entries of <see cref="clusterCostOwner"/>, or 0 before its first allocation.
        /// </summary>
        private int clusterCostCapacity;

        /// <summary>
        /// The owner of the merged cluster numbers of the best clustering.
        /// </summary>
        private IMemoryOwner<ushort>? clusterNumberOwner;

        /// <summary>
        /// The number of entries of <see cref="clusterNumberOwner"/>, or 0 before its first allocation.
        /// </summary>
        private int clusterNumberCapacity;

        /// <summary>
        /// The value plane of <see cref="GetMatchPlanes"/>, or null before its first allocation.
        /// </summary>
        private Buffer2D<uint>? matchValuePlane;

        /// <summary>
        /// The match plane of <see cref="GetMatchPlanes"/>, or null before its first allocation.
        /// </summary>
        private Buffer2D<uint>? matchPlane;

        /// <summary>
        /// The scratch of the context map streams, or null before the first context map stream.
        /// </summary>
        private EntropyScratch? contextMapScratch;

        /// <summary>
        /// Initializes a new instance of the <see cref="EntropyScratch"/> class. It allocates no buffer until a getter needs it.
        /// </summary>
        /// <param name="allocator">The allocator of the buffers.</param>
        public EntropyScratch(MemoryAllocator allocator) => this.allocator = allocator;

        /// <summary>
        /// Gets the 4/2/0 token count rows.
        /// </summary>
        /// <param name="length">The number of counts.</param>
        /// <returns>The counts. Their values are not defined.</returns>
        public Span<uint> GetTokenCounts(int length) => JxlScratchBuffer.Rent(this.allocator, ref this.tokenCountOwner, ref this.tokenCountCapacity, length);

        /// <summary>
        /// Gets the runs and the first run of each stream.
        /// </summary>
        /// <param name="length">The number of entries.</param>
        /// <returns>The entries. Their values are not defined.</returns>
        public Span<int> GetRuns(int length) => JxlScratchBuffer.Rent(this.allocator, ref this.runOwner, ref this.runCapacity, length);

        /// <summary>
        /// Gets the symbol counts of the contexts.
        /// </summary>
        /// <param name="length">The number of counts.</param>
        /// <returns>The counts. Their values are not defined.</returns>
        public Span<uint> GetSymbolCounts(int length) => JxlScratchBuffer.Rent(this.allocator, ref this.symbolCountOwner, ref this.symbolCountCapacity, length);

        /// <summary>
        /// Gets the cluster histograms.
        /// </summary>
        /// <param name="length">The number of counts.</param>
        /// <returns>The counts. Their values are not defined.</returns>
        public Span<uint> GetClusters(int length) => JxlScratchBuffer.Rent(this.allocator, ref this.clusterOwner, ref this.clusterCapacity, length);

        /// <summary>
        /// Gets the cluster search scratch.
        /// </summary>
        /// <param name="length">The number of entries.</param>
        /// <returns>The entries. Their values are not defined.</returns>
        public Span<float> GetClusterScratch(int length)
            => JxlScratchBuffer.Rent(this.allocator, ref this.clusterScratchOwner, ref this.clusterScratchCapacity, length);

        /// <summary>
        /// Gets one row of token values and one row of token contexts for streams that a caller codes one at a time. When the rows are
        /// too short, the method disposes them and allocates rows of the requested length.
        /// </summary>
        /// <remarks>
        /// The entropy code methods do not call this getter on the scratch that they use. Thus the rows stay valid while
        /// <see cref="WriteSampleStream"/> codes a stream of them with the same scratch.
        /// </remarks>
        /// <param name="length">The number of tokens, at least 1.</param>
        /// <param name="values">Receives the value row: row 0, with at least <paramref name="length"/> entries.</param>
        /// <param name="contexts">Receives the context row: row 0, with at least <paramref name="length"/> entries.</param>
        public void GetTokenRows(int length, out Buffer2D<uint> values, out Buffer2D<uint> contexts)
        {
            if (this.tokenValueRow is null || this.tokenContextRow is null || this.tokenRowCapacity < length)
            {
                // The fields are null and the capacity is 0 while the allocations run, so a failed allocation leaves no disposed row for
                // Dispose.
                this.tokenValueRow?.Dispose();
                this.tokenValueRow = null;
                this.tokenContextRow?.Dispose();
                this.tokenContextRow = null;
                this.tokenRowCapacity = 0;
                this.tokenValueRow = AllocateTokenRows(this.allocator, length, 1);
                this.tokenContextRow = AllocateTokenRows(this.allocator, length, 1);
                this.tokenRowCapacity = length;
            }

            values = this.tokenValueRow;
            contexts = this.tokenContextRow;
        }

        /// <summary>
        /// Gets the cluster of each context while the clustering runs.
        /// </summary>
        /// <param name="length">The number of contexts.</param>
        /// <returns>The entries. Their values are not defined.</returns>
        public Span<byte> GetContextMap(int length) => JxlScratchBuffer.Rent(this.allocator, ref this.contextMapOwner, ref this.contextMapCapacity, length);

        /// <summary>
        /// Gets the storage of the parts of a code that is used only until the next code of this scratch. The scratch keeps the owner.
        /// </summary>
        /// <param name="length">The number of 32-bit entries.</param>
        /// <returns>The owner of at least <paramref name="length"/> entries. Their values are not defined.</returns>
        public IMemoryOwner<uint> GetCodeStorage(int length)
        {
            JxlScratchBuffer.Rent(this.allocator, ref this.codeStorageOwner, ref this.codeStorageCapacity, length);
            return this.codeStorageOwner!;
        }

        /// <summary>
        /// Gets the configurations in the old cluster order.
        /// </summary>
        /// <param name="length">The number of configurations.</param>
        /// <returns>The configurations. Their values are not defined.</returns>
        public Span<JxlHybridUint> GetConfigurations(int length)
            => JxlScratchBuffer.Rent(this.allocator, ref this.configurationOwner, ref this.configurationCapacity, length);

        /// <summary>
        /// Gets the ANS distribution fields.
        /// </summary>
        /// <param name="length">The number of fields.</param>
        /// <returns>The fields. Their values are not defined.</returns>
        public Span<ulong> GetFields(int length) => JxlScratchBuffer.Rent(this.allocator, ref this.fieldOwner, ref this.fieldCapacity, length);

        /// <summary>
        /// Gets the integer work buffer.
        /// </summary>
        /// <param name="length">The number of integers.</param>
        /// <returns>The integers. Their values are not defined.</returns>
        public Span<int> GetIntegers(int length) => JxlScratchBuffer.Rent(this.allocator, ref this.integerOwner, ref this.integerCapacity, length);

        /// <summary>
        /// Gets the alias table buckets.
        /// </summary>
        /// <param name="length">The number of buckets.</param>
        /// <returns>The buckets. Their values are not defined.</returns>
        public Span<JxlAnsDecoder.Bucket> GetBuckets(int length)
            => JxlScratchBuffer.Rent(this.allocator, ref this.bucketOwner, ref this.bucketCapacity, length);

        /// <summary>
        /// Gets the Huffman tree nodes.
        /// </summary>
        /// <param name="length">The number of nodes.</param>
        /// <returns>The nodes. Their values are not defined.</returns>
        public Span<HuffmanTree> GetTrees(int length) => JxlScratchBuffer.Rent(this.allocator, ref this.treeOwner, ref this.treeCapacity, length);

        /// <summary>
        /// Gets the byte work buffer.
        /// </summary>
        /// <param name="length">The number of bytes.</param>
        /// <returns>The bytes. Their values are not defined.</returns>
        public Span<byte> GetBytes(int length) => JxlScratchBuffer.Rent(this.allocator, ref this.byteOwner, ref this.byteCapacity, length);

        /// <summary>
        /// Gets the code bit estimates.
        /// </summary>
        /// <param name="length">The number of estimates.</param>
        /// <returns>The estimates. Their values are not defined.</returns>
        public Span<float> GetCodeBits(int length) => JxlScratchBuffer.Rent(this.allocator, ref this.codeBitOwner, ref this.codeBitCapacity, length);

        /// <summary>
        /// Gets the unsigned scratch of <see cref="JxlHybridUintSearch.ChooseConfigurations"/>.
        /// </summary>
        /// <param name="length">The number of values.</param>
        /// <returns>The values. Their values are not defined.</returns>
        public Span<uint> GetSearchValues(int length) => JxlScratchBuffer.Rent(this.allocator, ref this.searchValueOwner, ref this.searchValueCapacity, length);

        /// <summary>
        /// Gets the cluster costs of the best clustering.
        /// </summary>
        /// <param name="length">The number of clusters.</param>
        /// <returns>The costs. Their values are not defined.</returns>
        public Span<double> GetClusterCosts(int length)
            => JxlScratchBuffer.Rent(this.allocator, ref this.clusterCostOwner, ref this.clusterCostCapacity, length);

        /// <summary>
        /// Gets the merged cluster numbers of the best clustering.
        /// </summary>
        /// <param name="length">The number of clusters.</param>
        /// <returns>The cluster numbers. Their values are not defined.</returns>
        public Span<ushort> GetClusterNumbers(int length)
            => JxlScratchBuffer.Rent(this.allocator, ref this.clusterNumberOwner, ref this.clusterNumberCapacity, length);

        /// <summary>
        /// Gets the value plane and the match plane of the copy search. When the planes are too small, the method disposes them and
        /// allocates planes of the requested size.
        /// </summary>
        /// <param name="width">The number of values of one row. A row fits one buffer of the allocator.</param>
        /// <param name="height">The number of rows.</param>
        /// <param name="values">Receives the value plane, with at least the requested width and height.</param>
        /// <param name="offsetLength">Receives the match plane, with the dimensions of <paramref name="values"/>.</param>
        public void GetMatchPlanes(int width, int height, out Buffer2D<uint> values, out Buffer2D<uint> offsetLength)
        {
            if (this.matchValuePlane is null || this.matchPlane is null || this.matchValuePlane.Width < width || this.matchValuePlane.Height < height)
            {
                // The fields are null while the allocations run, so a failed allocation leaves no disposed plane for Dispose.
                this.matchValuePlane?.Dispose();
                this.matchValuePlane = null;
                this.matchPlane?.Dispose();
                this.matchPlane = null;
                this.matchValuePlane = this.allocator.Allocate2D<uint>(width, height);
                this.matchPlane = this.allocator.Allocate2D<uint>(width, height);
            }

            values = this.matchValuePlane;
            offsetLength = this.matchPlane;
        }

        /// <summary>
        /// Gets the scratch of the context map streams. A context map stream is written while the code that owns the context map still
        /// uses the buffers of this scratch, so it needs its own scratch. The scratch is created on first use and lives as long as this
        /// scratch.
        /// </summary>
        /// <returns>The scratch of the context map streams.</returns>
        public EntropyScratch GetContextMapScratch() => this.contextMapScratch ??= new EntropyScratch(this.allocator);

        /// <summary>
        /// Disposes all buffers and the scratch of the context map streams.
        /// </summary>
        public void Dispose()
        {
            this.contextMapScratch?.Dispose();
            this.searchValueOwner?.Dispose();
            this.tokenCountOwner?.Dispose();
            this.runOwner?.Dispose();
            this.symbolCountOwner?.Dispose();
            this.clusterOwner?.Dispose();
            this.clusterScratchOwner?.Dispose();
            this.tokenValueRow?.Dispose();
            this.tokenContextRow?.Dispose();
            this.contextMapOwner?.Dispose();
            this.codeStorageOwner?.Dispose();
            this.configurationOwner?.Dispose();
            this.fieldOwner?.Dispose();
            this.integerOwner?.Dispose();
            this.bucketOwner?.Dispose();
            this.treeOwner?.Dispose();
            this.byteOwner?.Dispose();
            this.codeBitOwner?.Dispose();
            this.clusterCostOwner?.Dispose();
            this.clusterNumberOwner?.Dispose();
            this.matchValuePlane?.Dispose();
            this.matchPlane?.Dispose();
        }
    }
}
