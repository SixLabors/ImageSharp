// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;
using SixLabors.ImageSharp.Formats.Jxl.Components.Modular;
using SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl;

/// <summary>
/// Writes the VarDCT AC coefficients with the contexts of the format and prefix codes built from their histograms.
/// </summary>
/// <remarks>
/// The design follows libjxl at effort 7: the tokens of all AC groups of a pass give the histograms of the pass, the fast clustering
/// groups the histograms, and each cluster has a prefix code with the 4/2/0 hybrid integer configuration and no copies.
/// The contexts are those of the VarDCT AC coefficient coding of ISO/IEC 18181-1 (JPEG XL core coding system): the nonzero count of a
/// block uses the count predicted from the blocks above and to the left, and each coefficient uses the remaining nonzero count, its scan
/// position and whether the coefficient before it is zero.
/// </remarks>
internal sealed partial class JxlEncoderCore
{
    /// <summary>
    /// The number of AC contexts of one block context: the nonzero-count contexts, then the coefficient-density contexts.
    /// </summary>
    private const int AcBlockContextSize = JxlConstants.NonzeroContextCount + JxlConstants.ZeroDensityContextCount;

    /// <summary>
    /// The number of AC contexts of one histogram set with the default block context map.
    /// </summary>
    private const int AcContextCount = JxlConstants.DefaultBlockContextCount * AcBlockContextSize;

    /// <summary>
    /// The number of block contexts that DCT8 blocks use with the default map: Y uses one, and X and B share another.
    /// The encoder counts histograms only for the AC contexts of these block contexts.
    /// </summary>
    private const int AcHistogramBlockContexts = 2;

    /// <summary>
    /// The number of counted AC histograms of one pass.
    /// </summary>
    private const int AcHistogramCount = AcHistogramBlockContexts * AcBlockContextSize;

    /// <summary>
    /// The number of blocks of one AC group, the area of the nonzero-count prediction of one component.
    /// </summary>
    private const int AcGroupBlocks = (GroupDimension / 8) * (GroupDimension / 8);

    /// <summary>
    /// Selects whether the AC tokenizer counts the tokens, writes them, or stores them.
    /// </summary>
    private interface IAcTokenOperation
    {
        /// <summary>
        /// Gets a value indicating whether the operation writes the tokens with the prefix codes of efforts 1 and 2.
        /// </summary>
        public static abstract bool Writes { get; }

        /// <summary>
        /// Gets a value indicating whether the operation stores the tokens for the entropy code of efforts 3 to 10. An operation that
        /// neither writes nor stores counts the tokens in the histograms.
        /// </summary>
        public static abstract bool Stores { get; }
    }

    /// <summary>
    /// Counts or writes the AC tokens of one pass of one AC group in block-row and Y, X, B order, with the contexts that the decoder uses.
    /// </summary>
    /// <typeparam name="TOperation">Counts the tokens, or writes them.</typeparam>
    /// <param name="varDct">The retained quantized coefficients.</param>
    /// <param name="rectangle">The group in block coordinates.</param>
    /// <param name="pass">The spectral pass index.</param>
    /// <param name="passes">One full pass or three spectral passes.</param>
    /// <param name="order">The natural DCT8 coefficient order.</param>
    /// <param name="nonzeros">The nonzero count of each block of the group, for the prediction. It has one region for each component.</param>
    /// <param name="histograms">The counted histograms of the pass, with <see cref="TokenAlphabetSize"/> counts each. It is empty to write.</param>
    /// <param name="clusterOf">The cluster of each counted histogram. It is empty to count.</param>
    /// <param name="lengths">The code lengths of the clusters, with <see cref="TokenAlphabetSize"/> entries each. It is empty to count.</param>
    /// <param name="codes">The codes of the clusters, with <see cref="TokenAlphabetSize"/> entries each. It is empty to count.</param>
    /// <param name="storedValues">Receives the value of each token to store. It is empty to count or write.</param>
    /// <param name="storedContexts">Receives the counted histogram of each token to store. It is empty to count or write.</param>
    /// <param name="storedCount">The number of stored tokens. The method adds the tokens that it stores.</param>
    /// <param name="output">The retained byte buffer.</param>
    /// <param name="cancellationToken">The token checked between block rows.</param>
    private void TokenizeAcGroup<TOperation>(
        JxlVarDctEncoder varDct,
        Rectangle rectangle,
        int pass,
        int passes,
        ReadOnlySpan<uint> order,
        Span<byte> nonzeros,
        Span<uint> histograms,
        ReadOnlySpan<byte> clusterOf,
        ReadOnlySpan<byte> lengths,
        ReadOnlySpan<uint> codes,
        Span<uint> storedValues,
        Span<uint> storedContexts,
        ref int storedCount,
        Span<byte> output,
        CancellationToken cancellationToken)
        where TOperation : struct, IAcTokenOperation
    {
        InlineArray64<int> scanStorage = default;
        Span<int> scan = scanStorage;
        InlineArray64<uint> packedStorage = default;
        Span<uint> packedValues = packedStorage;
        InlineArray64<int> positionStorage = default;
        Span<int> positions = positionStorage;
        InlineArray64<int> indexStorage = default;
        Span<int> indices = indexStorage;
        int selectedCount = 0;
        ReadOnlySpan<byte> frequencyContexts = JxlAcContexts.CoefficientFrequencyContexts;
        ReadOnlySpan<ushort> nonzeroContexts = JxlAcContexts.CoefficientNonzeroContexts;

        // Select each pass's frequencies once. The three spectral regions contain 3, 5 and 55 AC
        // coefficients. Their scan positions retain the natural order, including gaps for earlier passes.
        // Unselected scan entries start at zero and are never changed. Every selected entry is overwritten
        // for every block, so scans need neither another coefficient pass nor a per-block clear.
        for (int k = 1; k < 64; k++)
        {
            int index = (int)order[k];
            int fx = index / 8;
            int fy = index & 7;
            int stage = fx < 2 && fy < 2 ? 0 : fx < 3 && fy < 3 ? 1 : 2;

            if (passes == 1 || pass == stage)
            {
                positions[selectedCount] = k;
                indices[selectedCount++] = index;
            }
        }

        // The bit state stays in locals. Each block checks the buffer capacity once: its three components write at most 3 * 64 tokens,
        // fewer than one batch of the stream writer.
        ulong bits = this.bits;
        int pendingBits = this.pendingBits;
        int bufferedBytes = this.bufferedBytes;
        const int stride = GroupDimension / 8;
        for (int y = rectangle.Y; y < rectangle.Bottom; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = varDct.TryGetCoefficientRow(0, rectangle.X, y, rectangle.Width, out Span<int> rowX);
            _ = varDct.TryGetCoefficientRow(1, rectangle.X, y, rectangle.Width, out Span<int> rowY);
            _ = varDct.TryGetCoefficientRow(2, rectangle.X, y, rectangle.Width, out Span<int> rowB);
            int blockY = y - rectangle.Y;

            for (int x = rectangle.X; x < rectangle.Right; x++)
            {
                int blockX = x - rectangle.X;
                int offset = (blockY * stride) + blockX;
                if (TOperation.Writes && bufferedBytes > output.Length - SymbolBatchBytes)
                {
                    this.outputStream.Write(output[..bufferedBytes]);
                    bufferedBytes = 0;
                }

                for (int encodedComponent = 0; encodedComponent < 3; encodedComponent++)
                {
                    int component = encodedComponent < 2 ? encodedComponent ^ 1 : encodedComponent;
                    ReadOnlySpan<int> row = component switch
                    {
                        0 => rowX,
                        1 => rowY,
                        _ => rowB
                    };

                    // A normal allocator exposes this group row as one contiguous footprint. Small
                    // segments borrow individual blocks instead; both paths visit the same 64-value layout.
                    ReadOnlySpan<int> coefficients = row.IsEmpty
                        ? varDct.GetCoefficientBlock(component, x, y)
                        : row.Slice((x - rectangle.X) * 64, 64);

                    int count = 0;
                    int last = 0;

                    // DC never appears in this scan. Selected positions increase in wire order, so
                    // the final nonzero position also bounds the coefficient symbols that must be emitted.
                    for (int i = 0; i < selectedCount; i++)
                    {
                        int k = positions[i];
                        int value = coefficients[indices[i]];
                        scan[k] = value;

                        if (value != 0)
                        {
                            count++;
                            last = k;
                        }
                    }

                    // The count prediction: 32 for the first block, the block above in the first column, the block to the left in the
                    // first row, else the rounded mean of both. The counts of the earlier blocks of the group are already stored.
                    Span<byte> componentNonzeros = nonzeros.Slice(component * AcGroupBlocks, AcGroupBlocks);
                    int predicted = blockX == 0
                        ? blockY == 0 ? 32 : componentNonzeros[offset - stride]
                        : blockY == 0
                            ? componentNonzeros[offset - 1]
                            : (componentNonzeros[offset - stride] + componentNonzeros[offset - 1] + 1) / 2;

                    componentNonzeros[offset] = (byte)count;

                    // The counted histograms of the Y block context come first, then those of the shared X and B block context.
                    int histogramOffset = component == 1 ? 0 : AcBlockContextSize;
                    AddAcToken<TOperation>(
                        histogramOffset + JxlAcContexts.GetPredictionBucket(predicted),
                        (uint)count,
                        histograms,
                        clusterOf,
                        lengths,
                        codes,
                        storedValues,
                        storedContexts,
                        ref storedCount,
                        ref bits,
                        ref pendingBits,
                        ref bufferedBytes,
                        output);

                    if (last == 0)
                    {
                        continue;
                    }

                    // The coefficient tokens end at the last nonzero coefficient, where the remaining count becomes zero. The first
                    // coefficient uses the zero-before context when the block has few nonzero coefficients, as in the decoder.
                    Span<uint> packed = packedValues[..last];
                    JxlModularPredictor.PackZeroResiduals(scan.Slice(1, last), packed);
                    int densityOffset = histogramOffset + JxlConstants.NonzeroContextCount;
                    int remaining = count;
                    int previous = remaining > 64 / 16 ? 0 : 1;

                    for (int k = 1; k <= last; k++)
                    {
                        uint value = packed[k - 1];
                        int context = densityOffset + nonzeroContexts[remaining] + frequencyContexts[k] + previous;
                        AddAcToken<TOperation>(
                            context,
                            value,
                            histograms,
                            clusterOf,
                            lengths,
                            codes,
                            storedValues,
                            storedContexts,
                            ref storedCount,
                            ref bits,
                            ref pendingBits,
                            ref bufferedBytes,
                            output);

                        previous = value != 0 ? 1 : 0;
                        remaining -= previous;
                    }
                }
            }
        }

        this.bits = bits;
        this.pendingBits = pendingBits;
        this.bufferedBytes = bufferedBytes;
    }

    /// <summary>
    /// Counts one AC token in its histogram, writes it with the prefix code of its cluster, or stores it with its counted histogram.
    /// </summary>
    /// <typeparam name="TOperation">Counts the token, or writes it.</typeparam>
    /// <param name="histogram">The counted histogram of the context.</param>
    /// <param name="value">The unsigned value.</param>
    /// <param name="histograms">The counted histograms. It is empty to write.</param>
    /// <param name="clusterOf">The cluster of each counted histogram. It is empty to count.</param>
    /// <param name="lengths">The code lengths of the clusters. It is empty to count.</param>
    /// <param name="codes">The codes of the clusters. It is empty to count.</param>
    /// <param name="storedValues">Receives the value of each token to store.</param>
    /// <param name="storedContexts">Receives the counted histogram of each token to store.</param>
    /// <param name="storedCount">The number of stored tokens.</param>
    /// <param name="bits">The bit reservoir of the writer.</param>
    /// <param name="pendingBits">The number of pending bits of the writer.</param>
    /// <param name="bufferedBytes">The number of bytes in the output buffer.</param>
    /// <param name="output">The retained byte buffer.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddAcToken<TOperation>(
        int histogram,
        uint value,
        Span<uint> histograms,
        ReadOnlySpan<byte> clusterOf,
        ReadOnlySpan<byte> lengths,
        ReadOnlySpan<uint> codes,
        Span<uint> storedValues,
        Span<uint> storedContexts,
        ref int storedCount,
        ref ulong bits,
        ref int pendingBits,
        ref int bufferedBytes,
        Span<byte> output)
        where TOperation : struct, IAcTokenOperation
    {
        // The stored tokens keep their value. The entropy code chooses the configuration of each cluster later.
        if (TOperation.Stores)
        {
            storedValues[storedCount] = value;
            storedContexts[storedCount++] = (uint)histogram;
            return;
        }

        JxlHybridUint.Encode420(value, out uint token, out int bitCount, out uint extraBits);
        if (TOperation.Writes)
        {
            int index = (clusterOf[histogram] * TokenAlphabetSize) + (int)token;
            AppendSymbol(codes[index], lengths[index], extraBits, bitCount, ref bits, ref pendingBits, ref bufferedBytes, output);
        }
        else
        {
            histograms[(histogram * TokenAlphabetSize) + (int)token]++;
        }
    }

    /// <summary>
    /// Counts the AC tokens of one pass of all AC groups, groups their histograms in clusters, and writes the entropy code of the pass.
    /// </summary>
    /// <param name="varDct">The retained quantized coefficients.</param>
    /// <param name="blocks">The block grid size of the frame.</param>
    /// <param name="pass">The spectral pass index.</param>
    /// <param name="passes">One full pass or three spectral passes.</param>
    /// <param name="order">The natural DCT8 coefficient order.</param>
    /// <param name="counts">
    /// Scratch for the histograms, the clusters, the totals and the context map values. The layout is the counted histograms, the
    /// clusters, the totals and the used token lengths, then twice the context count.
    /// </param>
    /// <param name="bytes">Scratch for the context map, the cluster numbers and the count prediction.</param>
    /// <param name="floats">Scratch for the clustering. The length is twice the counted histogram count plus the cluster limit.</param>
    /// <param name="clusterOf">Receives the cluster of each counted histogram of the pass.</param>
    /// <param name="lengths">Receives the code lengths of the clusters of the pass.</param>
    /// <param name="codes">Receives the codes of the clusters of the pass.</param>
    /// <param name="output">The retained byte buffer.</param>
    /// <param name="cancellationToken">The token checked between block rows.</param>
    private void WriteAcHistograms(
        JxlVarDctEncoder varDct,
        Size blocks,
        int pass,
        int passes,
        ReadOnlySpan<uint> order,
        Span<uint> counts,
        Span<byte> bytes,
        Span<float> floats,
        Span<byte> clusterOf,
        Span<byte> lengths,
        Span<uint> codes,
        Span<byte> output,
        CancellationToken cancellationToken)
    {
        Span<uint> histograms = counts[..(AcHistogramCount * TokenAlphabetSize)];
        Span<uint> clusters = counts.Slice(histograms.Length, MaximumClusterCount * TokenAlphabetSize);
        Span<uint> totals = counts.Slice(histograms.Length + clusters.Length, 2 * (AcHistogramCount + MaximumClusterCount));
        Span<uint> values = counts.Slice(histograms.Length + clusters.Length + totals.Length, 2 * AcContextCount);
        Span<byte> contextMap = bytes[..AcContextCount];
        Span<byte> renumber = bytes.Slice(AcContextCount, 2 * MaximumClusterCount);
        Span<byte> nonzeros = bytes.Slice(AcContextCount + renumber.Length, 3 * AcGroupBlocks);

        histograms.Clear();
        for (int group = 0; group < this.groupCount; group++)
        {
            Rectangle rectangle = this.GetAcGroupBlocks(group, blocks);
            int unused = 0;
            this.TokenizeAcGroup<AcTokenCount>(
                varDct, rectangle, pass, passes, order, nonzeros, histograms, [], [], [], [], [], ref unused, output, cancellationToken);
        }

        int clusterCount = ClusterHistograms(histograms, TokenAlphabetSize, MaximumClusterCount, false, clusterOf, clusters, totals, floats);

        // The full context map. The AC contexts of the block contexts that DCT8 blocks do not use have no tokens. They use cluster 0, like
        // the empty histograms.
        using IMemoryOwner<int> mappedOwner = this.memoryAllocator.Allocate<int>(AcContextCount);
        Span<int> mappedContexts = mappedOwner.GetSpan()[..AcContextCount];
        GetAcHistogramOfContexts(mappedContexts);
        for (int context = 0; context < AcContextCount; context++)
        {
            contextMap[context] = mappedContexts[context] < 0 ? (byte)0 : clusterOf[mappedContexts[context]];
        }

        this.WriteHistogramCodes(contextMap, clusters, clusterCount, renumber, values, lengths, codes, output);

        // The AC groups write with the new cluster numbers.
        foreach (ref byte cluster in clusterOf)
        {
            cluster = renumber[cluster];
        }
    }

    /// <summary>
    /// Gets the block rectangle of one AC group.
    /// </summary>
    /// <param name="group">The AC group index.</param>
    /// <param name="blocks">The block grid size of the frame.</param>
    /// <returns>The group in block coordinates.</returns>
    private Rectangle GetAcGroupBlocks(int group, Size blocks)
    {
        int x = (group % this.groupColumns) * (GroupDimension / 8);
        int y = (group / this.groupColumns) * (GroupDimension / 8);
        return new Rectangle(x, y, Math.Min(GroupDimension / 8, blocks.Width - x), Math.Min(GroupDimension / 8, blocks.Height - y));
    }

    /// <summary>
    /// Stores the AC tokens of one pass of all AC groups, and writes the entropy code of the pass with the options of the effort, as
    /// libjxl codes the AC tokens at efforts 3 to 10. The AC groups write their stored tokens with the code later.
    /// </summary>
    /// <remarks>
    /// The AC groups share the code of the pass, and each group writes its tokens as a separate stream. A count pass gives the exact token
    /// count before the store pass. Efforts 9 and 10 copy runs of equal tokens in each group. libjxl keeps the copies of all groups only
    /// when they save more than 0.2 bits for each token plus 16 bits.
    /// </remarks>
    /// <param name="varDct">The retained quantized coefficients.</param>
    /// <param name="blocks">The block grid size of the frame.</param>
    /// <param name="pass">The spectral pass index.</param>
    /// <param name="passes">One full pass or three spectral passes.</param>
    /// <param name="order">The natural DCT8 coefficient order.</param>
    /// <param name="histograms">Scratch for the counted histograms, with <see cref="TokenAlphabetSize"/> counts each.</param>
    /// <param name="nonzeros">Scratch for the nonzero counts of the blocks of one group.</param>
    /// <param name="groupTokens">Receives the first token of each group, then the token count. The length is the group count plus one.</param>
    /// <param name="tokenOwner">Receives the stored tokens: the values, then the contexts, each with the token count.</param>
    /// <param name="output">The retained byte buffer.</param>
    /// <param name="cancellationToken">The token checked between block rows.</param>
    /// <returns>The entropy code of the pass. The caller disposes it.</returns>
    private EntropyCode WriteAcCode(
        JxlVarDctEncoder varDct,
        Size blocks,
        int pass,
        int passes,
        ReadOnlySpan<uint> order,
        Span<uint> histograms,
        Span<byte> nonzeros,
        Span<int> groupTokens,
        out IMemoryOwner<uint> tokenOwner,
        Span<byte> output,
        CancellationToken cancellationToken)
    {
        // The count pass gives the exact number of tokens, so the store pass needs no bound.
        int unused = 0;
        histograms.Clear();
        for (int group = 0; group < this.groupCount; group++)
        {
            Rectangle rectangle = this.GetAcGroupBlocks(group, blocks);
            this.TokenizeAcGroup<AcTokenCount>(
                varDct, rectangle, pass, passes, order, nonzeros, histograms, [], [], [], [], [], ref unused, output, cancellationToken);
        }

        int tokenCount = 0;
        foreach (uint count in histograms)
        {
            tokenCount += (int)count;
        }

        // The store pass keeps the value and the counted histogram of each token, in group order.
        tokenOwner = this.memoryAllocator.Allocate<uint>(2 * tokenCount);
        Span<uint> values = tokenOwner.GetSpan()[..tokenCount];
        Span<uint> contexts = tokenOwner.GetSpan().Slice(tokenCount, tokenCount);
        int stored = 0;
        for (int group = 0; group < this.groupCount; group++)
        {
            groupTokens[group] = stored;
            Rectangle rectangle = this.GetAcGroupBlocks(group, blocks);
            this.TokenizeAcGroup<AcTokenStore>(
                varDct, rectangle, pass, passes, order, nonzeros, [], [], [], [], values, contexts, ref stored, output, cancellationToken);
        }

        groupTokens[this.groupCount] = stored;

        JxlEntropyOptions options = JxlEntropyOptions.ForAc(this.encoder.Effort);
        bool useCopies = options.Lz77Method == JxlLz77Method.Rle && this.ApplyAcRunCopies(histograms, groupTokens, ref tokenOwner);
        if (useCopies)
        {
            tokenCount = groupTokens[this.groupCount];
            values = tokenOwner.GetSpan()[..tokenCount];
            contexts = tokenOwner.GetSpan().Slice(tokenCount, tokenCount);
        }

        // The stored context map covers all AC contexts. A context of a block context that DCT8 blocks do not use has no tokens.
        using IMemoryOwner<int> mappedOwner = this.memoryAllocator.Allocate<int>(AcContextCount);
        Span<int> mappedContexts = mappedOwner.GetSpan()[..AcContextCount];
        GetAcHistogramOfContexts(mappedContexts);
        return this.WriteEntropyCode(options, values, contexts, AcHistogramCount, useCopies, mappedContexts, [], output);
    }

    /// <summary>
    /// Copies the runs of equal tokens of each AC group, as the libjxl run-length search does for the AC tokens at efforts 9 and 10. The
    /// AC tokens have no row width, so a copy from the token before has distance symbol 0.
    /// </summary>
    /// <param name="histograms">The counted histograms of the tokens. They give the token costs.</param>
    /// <param name="groupTokens">The first token of each group, then the token count. It receives the new offsets when the copies stay.</param>
    /// <param name="tokenOwner">The stored tokens. It receives the tokens with the copies when the copies stay.</param>
    /// <returns><see langword="true"/> when the copies stay.</returns>
    private bool ApplyAcRunCopies(ReadOnlySpan<uint> histograms, Span<int> groupTokens, ref IMemoryOwner<uint> tokenOwner)
    {
        int tokenCount = groupTokens[this.groupCount];
        ReadOnlySpan<uint> values = tokenOwner.GetSpan()[..tokenCount];
        ReadOnlySpan<uint> contexts = tokenOwner.GetSpan().Slice(tokenCount, tokenCount);

        // The token costs come from the counts of all groups, as libjxl estimates them from all streams of the code.
        using IMemoryOwner<float> bitOwner = this.memoryAllocator.Allocate<float>(histograms.Length);
        Span<float> tokenBits = bitOwner.GetSpan()[..histograms.Length];
        GetTokenBits(histograms, TokenAlphabetSize, false, tokenBits);

        // A copy covers at least 3 tokens, so each group has at most n / 3 + 1 copies, and fewer than n / 4 + 1 runs.
        int copyCapacity = 3 * ((tokenCount / CopyMinimumLength) + this.groupCount);
        int runCapacity = 2 * ((tokenCount / (CopyMinimumLength + 1)) + this.groupCount);
        using IMemoryOwner<int> copyOwner = this.memoryAllocator.Allocate<int>(copyCapacity + runCapacity + this.groupCount + 1);
        using IMemoryOwner<uint> partialOwner = this.memoryAllocator.Allocate<uint>(4 * TokenAlphabetSize);
        Span<int> copies = copyOwner.GetSpan()[..copyCapacity];
        Span<int> runs = copyOwner.GetSpan().Slice(copyCapacity, runCapacity);
        Span<int> groupCopies = copyOwner.GetSpan().Slice(copyCapacity + runCapacity, this.groupCount + 1);
        float saving = 0;
        int copyEntries = 0;
        int copiedTokens = 0;
        for (int group = 0; group < this.groupCount; group++)
        {
            groupCopies[group] = copyEntries;
            int start = groupTokens[group];
            int length = groupTokens[group + 1] - start;
            if (length == 0)
            {
                continue;
            }

            // The run search of the stream writer finds the runs. Its partial histograms are not used here.
            ReadOnlySpan<uint> groupValues = values.Slice(start, length);
            partialOwner.GetSpan().Clear();
            int runCount = CountTokens(groupValues, [], partialOwner.GetSpan(), runs);
            ReadOnlySpan<uint> groupContexts = contexts.Slice(start, length);
            int copyCount = SelectRunCopies(groupValues, groupContexts, tokenBits, runs[..(2 * runCount)], 0, copies[copyEntries..], out float groupSaving);
            saving += groupSaving;
            for (int c = 0; c < copyCount; c++)
            {
                copiedTokens += copies[copyEntries + (3 * c) + 1];
            }

            copyEntries += 3 * copyCount;
        }

        groupCopies[this.groupCount] = copyEntries;
        if (saving <= (tokenCount * 0.2F) + 16)
        {
            return false;
        }

        // The tokens with the copies: each copy replaces its tokens with a length token and a distance token.
        int newCount = tokenCount - copiedTokens + (2 * (copyEntries / 3));
        IMemoryOwner<uint> newOwner = this.memoryAllocator.Allocate<uint>(2 * newCount);
        Span<uint> newValues = newOwner.GetSpan()[..newCount];
        Span<uint> newContexts = newOwner.GetSpan().Slice(newCount, newCount);
        int written = 0;
        for (int group = 0; group < this.groupCount; group++)
        {
            int start = groupTokens[group];
            int length = groupTokens[group + 1] - start;
            ReadOnlySpan<int> copyRange = copies[groupCopies[group]..groupCopies[group + 1]];
            int groupNewCount = length;
            for (int c = 0; c < copyRange.Length; c += 3)
            {
                groupNewCount += 2 - copyRange[c + 1];
            }

            groupTokens[group] = written;
            GetTokens(
                values.Slice(start, length),
                contexts.Slice(start, length),
                copyRange,
                AcHistogramCount,
                newValues.Slice(written, groupNewCount),
                newContexts.Slice(written, groupNewCount));
            written += groupNewCount;
        }

        groupTokens[this.groupCount] = written;
        tokenOwner.Dispose();
        tokenOwner = newOwner;
        return true;
    }

    /// <summary>
    /// Gets the counted histogram of each AC context with the default block context map, or -1 for a context that DCT8 blocks do not use.
    /// </summary>
    /// <param name="mappedContexts">Receives the counted histogram of each AC context.</param>
    private static void GetAcHistogramOfContexts(Span<int> mappedContexts)
    {
        // The contexts are the nonzero-count contexts of each block context, then the coefficient contexts of each block context. The
        // counted histograms of the Y block context come first, then those of the shared X and B block context.
        ReadOnlySpan<byte> blockContextMap = JxlAcContexts.DefaultBlockContextMap;
        int yBlockContext = blockContextMap[0];
        int xbBlockContext = blockContextMap[JxlCoefficientOrder.OrderCount];
        const int countContexts = JxlConstants.DefaultBlockContextCount * JxlConstants.NonzeroContextCount;
        for (int context = 0; context < mappedContexts.Length; context++)
        {
            int blockContext = context < countContexts
                ? context % JxlConstants.DefaultBlockContextCount
                : (context - countContexts) / JxlConstants.ZeroDensityContextCount;

            int local = context < countContexts
                ? context / JxlConstants.DefaultBlockContextCount
                : JxlConstants.NonzeroContextCount + ((context - countContexts) % JxlConstants.ZeroDensityContextCount);

            mappedContexts[context] = blockContext == yBlockContext ? local : blockContext == xbBlockContext ? AcBlockContextSize + local : -1;
        }
    }

    /// <summary>
    /// Counts the AC tokens in the histograms.
    /// </summary>
    private readonly struct AcTokenCount : IAcTokenOperation
    {
        /// <inheritdoc/>
        public static bool Writes => false;

        /// <inheritdoc/>
        public static bool Stores => false;
    }

    /// <summary>
    /// Writes the AC tokens with the prefix codes of their clusters.
    /// </summary>
    private readonly struct AcTokenWrite : IAcTokenOperation
    {
        /// <inheritdoc/>
        public static bool Writes => true;

        /// <inheritdoc/>
        public static bool Stores => false;
    }

    /// <summary>
    /// Stores the AC tokens with their counted histograms for the entropy code of efforts 3 to 10.
    /// </summary>
    private readonly struct AcTokenStore : IAcTokenOperation
    {
        /// <inheritdoc/>
        public static bool Writes => false;

        /// <inheritdoc/>
        public static bool Stores => true;
    }
}
