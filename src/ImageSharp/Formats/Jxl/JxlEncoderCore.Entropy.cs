// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Compression;
using SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl;

/// <summary>
/// Writes entropy-coded sample streams with prefix codes built from the stream histogram, and with run-length copies.
/// </summary>
/// <remarks>
/// The stream format is the entropy coding of ISO/IEC 18181-1 (JPEG XL core coding system), annex C: the LZ77 parameters, the
/// context map, the hybrid integer configurations, and the prefix codes in the Brotli format of RFC 7932, section 3.
/// The streams use prefix codes with at most 4 clusters, as libjxl does at effort 1 and 2 outside its fast lossless mode. They use the
/// 4/2/0 hybrid integer configuration, and LZ77 as run-length copies of the previous value when the copies save bits. The fast lossless
/// mode has its own streams.
/// </remarks>
internal sealed partial class JxlEncoderCore
{
    /// <summary>
    /// The first copy-length symbol. Literal tokens are below it. The U32 field of the stream header encodes this value with 2 bits.
    /// </summary>
    private const int CopySymbolStart = 224;

    /// <summary>
    /// The shortest copy. The U32 field of the stream header encodes this value with 2 bits.
    /// </summary>
    private const int CopyMinimumLength = 3;

    /// <summary>
    /// The number of values that the stream writer writes between two checks of the output buffer capacity.
    /// </summary>
    private const int SymbolBatchSize = 256;

    /// <summary>
    /// The largest number of bytes that one batch of the stream writer writes. A value writes at most one symbol of 15 bits with
    /// 29 extra bits. A copy of at least 3 values writes a length symbol of 15 bits with at most 30 extra bits and a distance symbol of
    /// at most 15 bits. So each value of a batch writes at most 64 bits. The 64-bit field writer also stores the 8 bytes of its buffer past the written bytes.
    /// </summary>
    private const int SymbolBatchBytes = (SymbolBatchSize * sizeof(ulong)) + sizeof(ulong);

    /// <summary>
    /// The longest prefix code of the format.
    /// </summary>
    private const int MaximumPrefixCodeLength = 15;

    /// <summary>
    /// The number of symbols of the code-length code: the lengths 0 to 15, and the repeat codes 16 and 17.
    /// </summary>
    private const int CodeLengthCodeCount = 18;

    /// <summary>
    /// The number of 4/2/0 tokens of 32-bit values. The largest token is 16 + (27 * 4) + 3 = 127.
    /// </summary>
    private const int TokenAlphabetSize = 128;

    /// <summary>
    /// The largest number of clusters of one histogram set: 4, as the fastest clustering of libjxl at effort 1 and 2.
    /// </summary>
    private const int MaximumClusterCount = 4;

    /// <summary>
    /// The smallest distance of a histogram from all clusters at which the fast clustering starts another cluster, as in libjxl.
    /// </summary>
    private const float MinimumDistinctClusterDistance = 48F;

    /// <summary>
    /// Gets the order in which the format stores the lengths of the code-length code (RFC 7932, section 3.5).
    /// </summary>
    private static ReadOnlySpan<byte> CodeLengthCodeOrder => [1, 2, 3, 4, 0, 5, 17, 6, 16, 7, 8, 9, 10, 11, 12, 13, 14, 15];

    /// <summary>
    /// Gets the fixed codes that store the lengths 0 to 5 of the code-length code, least-significant bit first (RFC 7932, section 3.5).
    /// </summary>
    private static ReadOnlySpan<byte> CodeLengthLengthCodes => [0, 7, 3, 2, 1, 15];

    /// <summary>
    /// Gets the bit counts of <see cref="CodeLengthLengthCodes"/>.
    /// </summary>
    private static ReadOnlySpan<byte> CodeLengthLengthBits => [2, 4, 3, 2, 2, 4];

    /// <summary>
    /// Writes one entropy-coded stream of values with one cluster for all its contexts: the stream header and the values.
    /// </summary>
    /// <remarks>
    /// The method counts the 4/2/0 tokens of the values. A run of values equal to the value before it becomes a copy with distance 1
    /// when the copy costs fewer bits than the literals, by the token costs of the count. The copies are used only when they save more
    /// than 0.2 bits for each value plus 16 bits, as in libjxl. Then the method builds one length-limited prefix code for the literals and
    /// the copy lengths, and one for the copy distances.
    /// </remarks>
    /// <param name="values">
    /// The unsigned values, in stream order. The stream has at least one value: the callers write no stream for an empty modular channel,
    /// and the other streams always have values.
    /// </param>
    /// <param name="contextCount">The number of contexts of the stream syntax. All contexts use the one cluster of the values.</param>
    /// <param name="distanceSymbol">
    /// The distance symbol of a copy from the value before: 1 for a stream with a row width, where symbol 1 is the short distance (1, 0);
    /// 0 for a stream without one.
    /// </param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteSampleStream(ReadOnlySpan<uint> values, int contextCount, uint distanceSymbol, Span<byte> output)
    {
        // One pass gives the token counts and the runs of values equal to the value before them. A run has at least 3 values, and a
        // different value ends it, so the stream has fewer than n / 4 + 1 runs.
        using IMemoryOwner<int> copyOwner = this.memoryAllocator.Allocate<int>(2 * ((values.Length / (CopyMinimumLength + 1)) + 1));
        using IMemoryOwner<uint> histogramOwner = this.memoryAllocator.Allocate<uint>(4 * TokenAlphabetSize, AllocationOptions.Clean);
        Span<int> copies = copyOwner.GetSpan();
        Span<uint> histograms = histogramOwner.GetSpan();
        int runCount = CountTokens(values, histograms, copies);

        // The four partial histograms give the token counts.
        InlineArray256<uint> literalCountStorage = default;
        Span<uint> literalCounts = literalCountStorage;
        for (int token = 0; token < TokenAlphabetSize; token++)
        {
            literalCounts[token] = histograms[token]
                + histograms[TokenAlphabetSize + token]
                + histograms[(2 * TokenAlphabetSize) + token]
                + histograms[(3 * TokenAlphabetSize) + token];
        }

        // The cost of a token is -log2 of its share of the count. A copy costs about the bits of its length plus one bit.
        InlineArray256<float> tokenBitsStorage = default;
        Span<float> tokenBits = tokenBitsStorage;
        float totalInverse = 1F / values.Length;
        for (int token = 0; token < literalCounts.Length; token++)
        {
            uint count = literalCounts[token];
            tokenBits[token] = count == 0 || count == (uint)values.Length ? 0F : -MathF.Log2(count * totalInverse);
        }

        // A run becomes a copy with distance 1 when the copy costs fewer bits than its literals. The copies keep the run order.
        int copyCount = 0;
        float saving = 0;
        for (int r = 0; r < runCount; r++)
        {
            int start = copies[2 * r];
            int run = copies[(2 * r) + 1];
            JxlHybridUint.Encode420(values[start - 1], out uint token, out int bitCount, out _);
            float literalCost = run * (tokenBits[(int)token] + bitCount);
            float copyCost = (32 - BitOperations.LeadingZeroCount((uint)(run - CopyMinimumLength))) + 1;
            if (literalCost > copyCost)
            {
                copies[2 * copyCount] = start;
                copies[(2 * copyCount) + 1] = run;
                copyCount++;
                saving += literalCost - copyCost;
            }
        }

        bool useCopies = saving > (values.Length * 0.2F) + 16;
        copyCount = useCopies ? copyCount : 0;
        copies = copies[..(2 * copyCount)];

        // The counts of the coded symbols. The copied values are not literals. Each copy adds a length symbol and a distance symbol.
        // The 4/2/0 tokens of 32-bit values are less than 128. A copy of fewer than 2^31 values has a length token of at most 32, so
        // the last symbol is at most 256 and 264 counts hold all symbols.
        InlineArray264<uint> symbolCountStorage = default;
        Span<uint> symbolCounts = symbolCountStorage;
        literalCounts.CopyTo(symbolCounts);
        uint distanceCount = 0;
        for (int c = 0; c < copyCount; c++)
        {
            int start = copies[2 * c];
            int run = copies[(2 * c) + 1];
            JxlHybridUint.Encode420(values[start - 1], out uint token, out _, out _);
            symbolCounts[(int)token] -= (uint)run;
            JxlHybridUint.Zero.Encode((uint)(run - CopyMinimumLength), out uint lengthToken, out _, out _);
            symbolCounts[CopySymbolStart + (int)lengthToken]++;
            distanceCount++;
        }

        // The stream header. With copies, the distances have one more context after the contexts of the syntax. The context map gives
        // the distances cluster 1 and all other contexts cluster 0.
        this.WriteBits(1, useCopies ? 1U : 0U, output);
        if (useCopies)
        {
            this.WriteBits(2, 0, output); // The first copy symbol is 224.
            this.WriteBits(2, 0, output); // The shortest copy is 3.
            this.WriteBits(4, 0, output); // The copy lengths use the hybrid integer configuration 0/0/0 (an 8-bit alphabet).
            this.WriteBits(1, 1, output); // Simple context map.
            this.WriteBits(2, 1, output); // One bit for each entry.
            for (int c = 0; c < contextCount; c++)
            {
                this.WriteBits(1, 0, output); // The values use cluster 0.
            }

            this.WriteBits(1, 1, output); // The distances use cluster 1.
        }
        else if (contextCount > 1)
        {
            this.WriteBits(1, 1, output); // Simple context map.
            this.WriteBits(2, 0, output); // Zero bits for each entry: every context uses cluster 0.
        }

        InlineArray2<uint> distanceCountStorage = default;
        Span<uint> distanceCounts = distanceCountStorage;
        JxlHybridUint.Zero.Encode(distanceSymbol, out uint distanceToken, out _, out _);
        distanceCounts[(int)distanceToken] = distanceCount;

        this.WriteBits(1, 1, output); // Prefix codes.

        // The hybrid integer configuration of each cluster, with the 15-bit prefix alphabet. The copy distances use the configuration
        // 0/0/0: a split of zero with 4 bits.
        this.WriteSplit420Configuration(MaximumPrefixCodeLength, output);
        if (useCopies)
        {
            this.WriteBits(4, 0, output);
        }

        // The alphabet size of each cluster, then its code lengths. The codes are least-significant bit first.
        int symbolAlphabet = GetAlphabetSize(symbolCounts);
        int distanceAlphabet = GetAlphabetSize(distanceCounts);
        this.WriteAlphabetSize(symbolAlphabet, output);
        if (useCopies)
        {
            this.WriteAlphabetSize(distanceAlphabet, output);
        }

        InlineArray264<byte> symbolLengthStorage = default;
        InlineArray264<uint> symbolCodeStorage = default;
        Span<byte> symbolLengths = symbolLengthStorage[..symbolAlphabet];
        Span<uint> symbolCodes = symbolCodeStorage[..symbolAlphabet];
        this.WritePrefixCode(symbolCounts[..symbolAlphabet], symbolLengths, symbolCodes, output);

        InlineArray2<byte> distanceLengthStorage = default;
        InlineArray2<uint> distanceCodeStorage = default;
        Span<byte> distanceLengths = distanceLengthStorage[..distanceAlphabet];
        Span<uint> distanceCodes = distanceCodeStorage[..distanceAlphabet];
        if (useCopies)
        {
            this.WritePrefixCode(distanceCounts[..distanceAlphabet], distanceLengths, distanceCodes, output);
        }

        // The symbol table of the field operator: the code in the low 16 bits and the code length in the high 16 bits.
        for (int symbol = 0; symbol < symbolAlphabet; symbol++)
        {
            symbolCodes[symbol] |= (uint)symbolLengths[symbol] << 16;
        }

        // The values. A copy writes its length symbol and its distance symbol in place of its run. The literals between the copies go
        // through the field operator. The bit state stays in locals as a 64-bit buffer, and each batch checks the buffer capacity once.
        ulong buffer = this.bits;
        int bufferBits = this.pendingBits;
        int bufferedBytes = this.bufferedBytes;
        ref int table = ref Unsafe.As<uint, int>(ref MemoryMarshal.GetReference(symbolCodes));
        int nextCopy = 0;
        int nextCopyStart = copyCount > 0 ? copies[0] : int.MaxValue;

        // A stream without copies has no distance code.
        uint distanceCode = useCopies ? distanceCodes[(int)distanceToken] : 0;
        int distanceLength = useCopies ? distanceLengths[(int)distanceToken] : 0;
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
                    int run = copies[(2 * nextCopy) + 1];
                    JxlHybridUint.Zero.Encode((uint)(run - CopyMinimumLength), out uint lengthToken, out int lengthBitCount, out uint lengthBits);
                    int lengthEntry = Unsafe.Add(ref table, CopySymbolStart + lengthToken);
                    int lengthCodeLength = lengthEntry >> 16;
                    ulong lengthField = (uint)(lengthEntry & 0xFFFF) | ((ulong)lengthBits << lengthCodeLength);
                    AppendField(lengthField, lengthCodeLength + lengthBitCount, ref buffer, ref bufferBits, ref bufferedBytes, output);
                    AppendField(distanceCode, distanceLength, ref buffer, ref bufferBits, ref bufferedBytes, output);
                    i += run;
                    nextCopy++;
                    nextCopyStart = nextCopy < copyCount ? copies[2 * nextCopy] : int.MaxValue;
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

        // The other writers keep fewer than 32 pending bits. The buffer bytes are already stored, so a complete low word only moves on.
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
    /// Counts the 4/2/0 tokens of the values and finds the runs of values equal to the value before them.
    /// </summary>
    /// <remarks>
    /// The vector blocks compare each value with the value before it. A change of that equality starts or ends a run. The token counts
    /// go to four partial histograms by lane, so that equal tokens of adjacent values do not wait for the same counter.
    /// </remarks>
    /// <param name="values">The values, in stream order. The stream has at least one value.</param>
    /// <param name="histograms">Four cleared histograms of <see cref="TokenAlphabetSize"/> counts each. Their sums are the token counts.</param>
    /// <param name="runs">The runs of at least <see cref="CopyMinimumLength"/> values: the start, then the length of each run, in order.</param>
    /// <returns>The number of runs.</returns>
    private static int CountTokens(ReadOnlySpan<uint> values, Span<uint> histograms, Span<int> runs)
    {
        ref uint source = ref MemoryMarshal.GetReference(values);
        ref uint histogram = ref MemoryMarshal.GetReference(histograms);
        InlineArray16<uint> tokenStorage = default;
        ref uint tokens = ref Unsafe.As<InlineArray16<uint>, uint>(ref tokenStorage);
        int runCount = 0;
        int runStart = -1;

        // The first value has no value before it, so it does not continue a run. The blocks start after it.
        JxlHybridUint.Encode420(source, out uint firstToken, out _, out _);
        Unsafe.Add(ref histogram, firstToken)++;
        int position = 1;

        if (Vector512.IsHardwareAccelerated)
        {
            while (position <= values.Length - Vector512<uint>.Count)
            {
                Vector512<uint> lanes = Vector512.LoadUnsafe(ref source, (nuint)position);
                Vector512<uint> previous = Vector512.LoadUnsafe(ref source, (nuint)(position - 1));
                uint equal = (uint)Vector512.Equals(lanes, previous).ExtractMostSignificantBits();
                if (equal == (1U << Vector512<uint>.Count) - 1)
                {
                    SkipRun(values, ref histogram, ref position, ref runStart);
                    continue;
                }

                JxlHybridUint.Encode420(lanes, out Vector512<uint> token, out _, out _);
                token.StoreUnsafe(ref tokens);
                AddTokens(ref histogram, ref tokens, Vector512<uint>.Count);
                AddRuns(equal, Vector512<uint>.Count, position, runs, ref runCount, ref runStart);
                position += Vector512<uint>.Count;
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            while (position <= values.Length - Vector256<uint>.Count)
            {
                Vector256<uint> lanes = Vector256.LoadUnsafe(ref source, (nuint)position);
                Vector256<uint> previous = Vector256.LoadUnsafe(ref source, (nuint)(position - 1));
                uint equal = Vector256.Equals(lanes, previous).ExtractMostSignificantBits();
                if (equal == (1U << Vector256<uint>.Count) - 1)
                {
                    SkipRun(values, ref histogram, ref position, ref runStart);
                    continue;
                }

                JxlHybridUint.Encode420(lanes, out Vector256<uint> token, out _, out _);
                token.StoreUnsafe(ref tokens);
                AddTokens(ref histogram, ref tokens, Vector256<uint>.Count);
                AddRuns(equal, Vector256<uint>.Count, position, runs, ref runCount, ref runStart);
                position += Vector256<uint>.Count;
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            while (position <= values.Length - Vector128<uint>.Count)
            {
                Vector128<uint> lanes = Vector128.LoadUnsafe(ref source, (nuint)position);
                Vector128<uint> previous = Vector128.LoadUnsafe(ref source, (nuint)(position - 1));
                uint equal = Vector128.Equals(lanes, previous).ExtractMostSignificantBits();
                if (equal == (1U << Vector128<uint>.Count) - 1)
                {
                    SkipRun(values, ref histogram, ref position, ref runStart);
                    continue;
                }

                JxlHybridUint.Encode420(lanes, out Vector128<uint> token, out _, out _);
                token.StoreUnsafe(ref tokens);
                AddTokens(ref histogram, ref tokens, Vector128<uint>.Count);
                AddRuns(equal, Vector128<uint>.Count, position, runs, ref runCount, ref runStart);
                position += Vector128<uint>.Count;
            }
        }

        for (; position < values.Length; position++)
        {
            uint value = Unsafe.Add(ref source, (nuint)position);
            JxlHybridUint.Encode420(value, out uint token, out _, out _);
            Unsafe.Add(ref histogram, token)++;
            AddRuns(value == Unsafe.Add(ref source, (nuint)(position - 1)) ? 1U : 0U, 1, position, runs, ref runCount, ref runStart);
        }

        // The last run ends with the stream.
        if (runStart >= 0)
        {
            AddRun(runs, ref runCount, runStart, values.Length - runStart);
        }

        return runCount;
    }

    /// <summary>
    /// Counts a run that continues for at least one complete vector block, and moves past it. All values of the block are equal to the
    /// value before the block, so the run is open after the call. The span search finds the end of the run, and all its values have
    /// the token of that value, so the run adds its count in one step.
    /// </summary>
    /// <param name="values">The values, in stream order.</param>
    /// <param name="histogram">The first count of the four partial histograms.</param>
    /// <param name="position">The stream index of the block. It moves to the first value after the run, or to the end of the stream.</param>
    /// <param name="runStart">The stream index of the first value of the open run, or -1 when no run is open.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SkipRun(ReadOnlySpan<uint> values, ref uint histogram, ref int position, ref int runStart)
    {
        uint value = values[position - 1];
        int run = values[position..].IndexOfAnyExcept(value);
        run = run < 0 ? values.Length - position : run;
        JxlHybridUint.Encode420(value, out uint token, out _, out _);
        Unsafe.Add(ref histogram, token) += (uint)run;

        // The equality of the block opens a run at the block when no run is open. The first value after the run closes it.
        if (runStart < 0)
        {
            runStart = position;
        }

        position += run;
    }

    /// <summary>
    /// Adds the tokens of one vector block to the four partial histograms. Lane i goes to histogram i mod 4.
    /// </summary>
    /// <param name="histogram">The first count of the four histograms.</param>
    /// <param name="tokens">The first token of the block. Each token is less than <see cref="TokenAlphabetSize"/>.</param>
    /// <param name="count">The number of tokens.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddTokens(ref uint histogram, ref uint tokens, int count)
    {
        for (nuint lane = 0; lane < (uint)count; lane++)
        {
            Unsafe.Add(ref histogram, ((lane & 3) * TokenAlphabetSize) + Unsafe.Add(ref tokens, lane))++;
        }
    }

    /// <summary>
    /// Starts and ends the runs of one block from its equality mask. Bit i is set when value i of the block is equal to the value before it.
    /// </summary>
    /// <param name="equal">The equality mask of the block.</param>
    /// <param name="count">The number of values of the block, at most 16.</param>
    /// <param name="position">The stream index of the first value of the block.</param>
    /// <param name="runs">The runs of at least <see cref="CopyMinimumLength"/> values.</param>
    /// <param name="runCount">The number of runs.</param>
    /// <param name="runStart">The stream index of the first value of the open run, or -1 when no run is open.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddRuns(uint equal, int count, int position, Span<int> runs, ref int runCount, ref int runStart)
    {
        // An open run means that the value before the block was equal to its previous value. Each bit of the transitions is a change of
        // the equality from the value before: a run starts at a set bit of the mask and ends at a clear bit. Starts and ends alternate.
        uint before = (equal << 1) | (runStart >= 0 ? 1U : 0U);
        uint transitions = (equal ^ before) & ((1U << count) - 1);
        while (transitions != 0)
        {
            int index = position + BitOperations.TrailingZeroCount(transitions);
            if (runStart < 0)
            {
                runStart = index;
            }
            else
            {
                AddRun(runs, ref runCount, runStart, index - runStart);
                runStart = -1;
            }

            transitions &= transitions - 1;
        }
    }

    /// <summary>
    /// Adds a run to the run list when it is long enough for a copy.
    /// </summary>
    /// <param name="runs">The runs: the start, then the length of each run.</param>
    /// <param name="runCount">The number of runs.</param>
    /// <param name="start">The stream index of the first value of the run.</param>
    /// <param name="length">The number of values of the run.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddRun(Span<int> runs, ref int runCount, int start, int length)
    {
        if (length >= CopyMinimumLength)
        {
            runs[2 * runCount] = start;
            runs[(2 * runCount) + 1] = length;
            runCount++;
        }
    }

    /// <summary>
    /// Appends the fields of literal values to the 64-bit field buffer. The caller makes sure that the output buffer has space for
    /// 8 bytes for each value plus 8 bytes.
    /// </summary>
    /// <param name="values">The literal values, in stream order.</param>
    /// <param name="table">The first entry of the symbol table of <see cref="PrefixFieldOperator"/>.</param>
    /// <param name="buffer">The field buffer. Fewer than 64 bits are pending before and after the call.</param>
    /// <param name="bufferBits">The number of pending bits.</param>
    /// <param name="bufferedBytes">The number of bytes in the output buffer.</param>
    /// <param name="output">The output buffer.</param>
    private static void AppendLiterals(
        ReadOnlySpan<uint> values,
        ref int table,
        ref ulong buffer,
        ref int bufferBits,
        ref int bufferedBytes,
        Span<byte> output)
    {
        // The writes use locals, because writes through the reference parameters would go to memory at each field. The callees are
        // inlined, so the locals stay in registers.
        ulong bits = buffer;
        int pending = bufferBits;
        int written = bufferedBytes;
        ref uint source = ref MemoryMarshal.GetReference(values);
        InlineArray8<ulong> fieldStorage = default;
        InlineArray8<ulong> fieldBitStorage = default;
        ref ulong fields = ref Unsafe.As<InlineArray8<ulong>, ulong>(ref fieldStorage);
        ref ulong fieldBits = ref Unsafe.As<InlineArray8<ulong>, ulong>(ref fieldBitStorage);
        int position = 0;

        // Each block gives one joined field for each pair of values. A block with a field wider than 32 bits writes its values one by one.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = values.Vector512Count();
            for (nuint block = 0; block < count; block++, position += Vector512<uint>.Count)
            {
                Vector512<uint> lanes = Vector512.LoadUnsafe(ref source, (nuint)position);
                if (PrefixFieldOperator.TryGetFields(lanes, ref table, out Vector512<ulong> blockFields, out Vector512<ulong> blockBits))
                {
                    blockFields.StoreUnsafe(ref fields);
                    blockBits.StoreUnsafe(ref fieldBits);
                    AppendFields(ref fields, ref fieldBits, Vector512<ulong>.Count, ref bits, ref pending, ref written, output);
                }
                else
                {
                    AppendLiteralFields(values.Slice(position, Vector512<uint>.Count), ref table, ref bits, ref pending, ref written, output);
                }
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = values[position..].Vector256Count();
            for (nuint block = 0; block < count; block++, position += Vector256<uint>.Count)
            {
                Vector256<uint> lanes = Vector256.LoadUnsafe(ref source, (nuint)position);
                if (PrefixFieldOperator.TryGetFields(lanes, ref table, out Vector256<ulong> blockFields, out Vector256<ulong> blockBits))
                {
                    blockFields.StoreUnsafe(ref fields);
                    blockBits.StoreUnsafe(ref fieldBits);
                    AppendFields(ref fields, ref fieldBits, Vector256<ulong>.Count, ref bits, ref pending, ref written, output);
                }
                else
                {
                    AppendLiteralFields(values.Slice(position, Vector256<uint>.Count), ref table, ref bits, ref pending, ref written, output);
                }
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint count = values[position..].Vector128Count();
            for (nuint block = 0; block < count; block++, position += Vector128<uint>.Count)
            {
                Vector128<uint> lanes = Vector128.LoadUnsafe(ref source, (nuint)position);
                if (PrefixFieldOperator.TryGetFields(lanes, ref table, out Vector128<ulong> blockFields, out Vector128<ulong> blockBits))
                {
                    blockFields.StoreUnsafe(ref fields);
                    blockBits.StoreUnsafe(ref fieldBits);
                    AppendFields(ref fields, ref fieldBits, Vector128<ulong>.Count, ref bits, ref pending, ref written, output);
                }
                else
                {
                    AppendLiteralFields(values.Slice(position, Vector128<uint>.Count), ref table, ref bits, ref pending, ref written, output);
                }
            }
        }

        AppendLiteralFields(values[position..], ref table, ref bits, ref pending, ref written, output);
        buffer = bits;
        bufferBits = pending;
        bufferedBytes = written;
    }

    /// <summary>
    /// Appends the fields of literal values one by one to the 64-bit field buffer.
    /// </summary>
    /// <param name="values">The literal values, in stream order.</param>
    /// <param name="table">The first entry of the symbol table of <see cref="PrefixFieldOperator"/>.</param>
    /// <param name="buffer">The field buffer. Fewer than 64 bits are pending before and after the call.</param>
    /// <param name="bufferBits">The number of pending bits.</param>
    /// <param name="bufferedBytes">The number of bytes in the output buffer.</param>
    /// <param name="output">The output buffer.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AppendLiteralFields(
        ReadOnlySpan<uint> values,
        ref int table,
        ref ulong buffer,
        ref int bufferBits,
        ref int bufferedBytes,
        Span<byte> output)
    {
        foreach (uint value in values)
        {
            ulong field = PrefixFieldOperator.GetField(value, ref table, out int fieldBits);
            AppendField(field, fieldBits, ref buffer, ref bufferBits, ref bufferedBytes, output);
        }
    }

    /// <summary>
    /// Appends the stored joined fields of one vector block to the 64-bit field buffer.
    /// </summary>
    /// <param name="fields">The first stored field.</param>
    /// <param name="fieldBits">The first stored bit count.</param>
    /// <param name="count">The number of fields.</param>
    /// <param name="buffer">The field buffer. Fewer than 64 bits are pending before and after the call.</param>
    /// <param name="bufferBits">The number of pending bits.</param>
    /// <param name="bufferedBytes">The number of bytes in the output buffer.</param>
    /// <param name="output">The output buffer.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AppendFields(
        ref ulong fields,
        ref ulong fieldBits,
        int count,
        ref ulong buffer,
        ref int bufferBits,
        ref int bufferedBytes,
        Span<byte> output)
    {
        for (nuint field = 0; field < (uint)count; field++)
        {
            AppendField(Unsafe.Add(ref fields, field), (int)Unsafe.Add(ref fieldBits, field), ref buffer, ref bufferBits, ref bufferedBytes, output);
        }
    }

    /// <summary>
    /// Appends one field of at most 64 bits to the 64-bit field buffer, least-significant bit first. The caller makes sure that the
    /// output buffer has space for 8 bytes past the written bytes.
    /// </summary>
    /// <param name="field">The field, with all bits above <paramref name="fieldBits"/> clear.</param>
    /// <param name="fieldBits">The number of bits of the field, from 0 to 64.</param>
    /// <param name="buffer">The field buffer. Fewer than 64 bits are pending before and after the call.</param>
    /// <param name="bufferBits">The number of pending bits.</param>
    /// <param name="bufferedBytes">The number of bytes in the output buffer.</param>
    /// <param name="output">The output buffer.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AppendField(ulong field, int fieldBits, ref ulong buffer, ref int bufferBits, ref int bufferedBytes, Span<byte> output)
    {
        // The buffer bytes are stored at each field, so a full buffer only moves on by 8 bytes. The bits of the field that did not fit
        // start the next buffer. The shift is in two steps because a shift of a ulong by 64 bits does not clear it.
        buffer |= field << bufferBits;
        BinaryPrimitives.WriteUInt64LittleEndian(output[bufferedBytes..], buffer);
        int shift = 64 - bufferBits;
        bufferBits += fieldBits;
        if (bufferBits >= 64)
        {
            buffer = (field >> (shift - 1)) >> 1;
            bufferBits -= 64;
            bufferedBytes += sizeof(ulong);
        }
    }

    /// <summary>
    /// Appends one coded symbol and the extra bits of its value to a bit reservoir held in locals. The caller makes sure that the output
    /// buffer has space for the complete words.
    /// </summary>
    /// <param name="code">The prefix code of the symbol, least-significant bit first.</param>
    /// <param name="codeLength">The code length. It is 0 for the only symbol of a code.</param>
    /// <param name="extraBits">The extra bits of the value.</param>
    /// <param name="extraBitCount">The number of extra bits.</param>
    /// <param name="bits">The bit reservoir. Fewer than 32 bits are pending before and after the call.</param>
    /// <param name="pendingBits">The number of pending bits.</param>
    /// <param name="bufferedBytes">The number of bytes in the output buffer.</param>
    /// <param name="output">The output buffer.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AppendSymbol(
        uint code,
        int codeLength,
        uint extraBits,
        int extraBitCount,
        ref ulong bits,
        ref int pendingBits,
        ref int bufferedBytes,
        Span<byte> output)
    {
        // A field of at most 32 bits is one append. A code has at most 15 bits and a value at most 31 extra bits, so a wider field
        // appends the code first. Then fewer than 32 pending bits and the extra bits fit the 64-bit reservoir.
        if (codeLength + extraBitCount > 32)
        {
            bits |= (ulong)code << pendingBits;
            pendingBits += codeLength;
            if (pendingBits >= 32)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(output[bufferedBytes..], (uint)bits);
                bufferedBytes += sizeof(uint);
                bits >>= 32;
                pendingBits -= 32;
            }

            code = extraBits;
            codeLength = extraBitCount;
        }
        else
        {
            code |= extraBits << codeLength;
            codeLength += extraBitCount;
        }

        bits |= (ulong)code << pendingBits;
        pendingBits += codeLength;
        if (pendingBits >= 32)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(output[bufferedBytes..], (uint)bits);
            bufferedBytes += sizeof(uint);
            bits >>= 32;
            pendingBits -= 32;
        }
    }

    /// <summary>
    /// Writes the hybrid integer configuration 4/2/0 for an alphabet of 2^logAlphabetSize symbols: the split exponent, then the
    /// leading and the trailing token bit counts, each with the bits that the remaining width needs.
    /// </summary>
    /// <param name="logAlphabetSize">The base-2 logarithm of the alphabet size: 15 for prefix codes.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteSplit420Configuration(int logAlphabetSize, Span<byte> output)
    {
        this.WriteBits(32 - BitOperations.LeadingZeroCount((uint)logAlphabetSize), 4, output);
        this.WriteBits(3, 2, output);
        this.WriteBits(2, 0, output);
    }

    /// <summary>
    /// Gets the alphabet size of a cluster: one more than its last used symbol, and at least 1.
    /// </summary>
    /// <param name="counts">The symbol counts.</param>
    /// <returns>The alphabet size.</returns>
    private static int GetAlphabetSize(ReadOnlySpan<uint> counts)
    {
        int last = counts.LastIndexOfAnyExcept(0U);
        return last < 0 ? 1 : last + 1;
    }

    /// <summary>
    /// Writes an alphabet size in the variable-length 16-bit format: 0 as one bit, else one bit, 4 bits of the exponent and the bits
    /// below the leading one of the size minus one.
    /// </summary>
    /// <param name="alphabetSize">The alphabet size, from 1 to 2^15.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteAlphabetSize(int alphabetSize, Span<byte> output)
    {
        uint value = (uint)(alphabetSize - 1);
        if (value == 0)
        {
            this.WriteBits(1, 0, output);
            return;
        }

        int exponent = BitOperations.Log2(value);
        this.WriteBits(1, 1, output);
        this.WriteBits(4, (uint)exponent, output);
        this.WriteBits(exponent, value - (1U << exponent), output);
    }

    /// <summary>
    /// Builds the length-limited prefix code of a histogram and writes it in the Brotli format (RFC 7932, section 3.4 and 3.5).
    /// </summary>
    /// <remarks>
    /// An alphabet of one symbol has no stored code. A histogram with at most 4 used symbols uses the simple form: the symbols in order of
    /// their code length. Other histograms store the code lengths with the code-length code, whose lengths use a fixed code.
    /// </remarks>
    /// <param name="counts">The symbol counts. The length is the alphabet size.</param>
    /// <param name="lengths">Receives the code length of each symbol. The only used symbol of a code gets length 0.</param>
    /// <param name="codes">
    /// Receives the code of each used symbol, least-significant bit first. The only used symbol of a code gets code 0, so the symbol
    /// writes no bits.
    /// </param>
    /// <param name="output">The retained output buffer.</param>
    private void WritePrefixCode(ReadOnlySpan<uint> counts, Span<byte> lengths, Span<uint> codes, Span<byte> output)
    {
        // The writers add each code to the bit reservoir without a mask, so a code without bits must be 0. The callers reuse the code
        // buffers between streams.
        lengths.Clear();
        codes.Clear();
        if (counts.Length == 1)
        {
            // The decoder reads no code for a one-symbol alphabet. The symbol has no code bits.
            return;
        }

        InlineArray4<int> usedStorage = default;
        Span<int> used = usedStorage;
        int usedCount = 0;
        for (int i = 0; i < counts.Length && usedCount <= 4; i++)
        {
            if (counts[i] != 0)
            {
                if (usedCount < 4)
                {
                    used[usedCount] = i;
                }

                usedCount++;
            }
        }

        // The simple form stores each symbol with the bits of the largest symbol index.
        int symbolBits = 32 - BitOperations.LeadingZeroCount((uint)(counts.Length - 1));
        if (usedCount <= 1)
        {
            // One used symbol in a larger alphabet: the simple form with one symbol. The symbol has no code bits.
            this.WriteBits(2, 1, output);
            this.WriteBits(2, 0, output);
            this.WriteBits(symbolBits, (uint)(usedCount == 0 ? 0 : used[0]), output);
            return;
        }

        this.BuildCodeLengths(counts, MaximumPrefixCodeLength, lengths);
        BuildCodes(lengths, codes);

        if (usedCount <= 4)
        {
            // The decoder gives the code lengths by position: 2 symbols get 1 bit; 3 symbols get 1, 2, 2; 4 symbols get 2 bits each, or
            // 1, 2, 3, 3 when the tree-select bit is set. So the symbols go in order of their code length.
            Span<int> symbols = used[..usedCount];
            for (int i = 1; i < symbols.Length; i++)
            {
                int symbol = symbols[i];
                int j = i - 1;
                for (; j >= 0 && lengths[symbols[j]] > lengths[symbol]; j--)
                {
                    symbols[j + 1] = symbols[j];
                }

                symbols[j + 1] = symbol;
            }

            this.WriteBits(2, 1, output);
            this.WriteBits(2, (uint)(usedCount - 1), output);
            foreach (int symbol in symbols)
            {
                this.WriteBits(symbolBits, (uint)symbol, output);
            }

            if (usedCount == 4)
            {
                this.WriteBits(1, lengths[symbols[0]] == 1 ? 1U : 0U, output);
            }

            return;
        }

        this.WriteCodeLengths(lengths, output);
    }

    /// <summary>
    /// Writes the code lengths of a prefix code with the code-length code (RFC 7932, section 3.5). A run of equal nonzero lengths uses
    /// symbol 16 and a run of zeros uses symbol 17, as libjxl does.
    /// </summary>
    /// <param name="lengths">The code lengths. The code is complete.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteCodeLengths(ReadOnlySpan<byte> lengths, Span<byte> output)
    {
        // A code with many symbols has at most one token for each length, so the token buffer has the alphabet size.
        using IMemoryOwner<byte> tokenOwner = this.memoryAllocator.Allocate<byte>(2 * lengths.Length);
        Span<byte> tokens = tokenOwner.GetSpan()[..lengths.Length];
        Span<byte> extraBits = tokenOwner.GetSpan().Slice(lengths.Length, lengths.Length);
        int tokenCount = GetCodeLengthTokens(lengths, tokens, extraBits);
        tokens = tokens[..tokenCount];
        extraBits = extraBits[..tokenCount];

        InlineArray18<uint> histogramStorage = default;
        Span<uint> histogram = histogramStorage;
        foreach (byte token in tokens)
        {
            histogram[token]++;
        }

        int usedTokens = 0;
        int onlyToken = 0;
        for (int i = 0; i < CodeLengthCodeCount; i++)
        {
            if (histogram[i] != 0)
            {
                usedTokens++;
                onlyToken = i;
            }
        }

        // The code-length code is limited to 5 bits.
        InlineArray18<byte> tokenLengthStorage = default;
        InlineArray18<uint> tokenCodeStorage = default;
        Span<byte> tokenLengths = tokenLengthStorage;
        Span<uint> tokenCodes = tokenCodeStorage;
        this.BuildCodeLengths(histogram, 5, tokenLengths);
        BuildCodes(tokenLengths, tokenCodes);

        // Skip the trailing unused entries in the storage order, and 2 or 3 leading unused entries.
        ReadOnlySpan<byte> order = CodeLengthCodeOrder;
        int stored = CodeLengthCodeCount;
        if (usedTokens > 1)
        {
            while (stored > 0 && tokenLengths[order[stored - 1]] == 0)
            {
                stored--;
            }
        }

        int skip = 0;
        if (tokenLengths[order[0]] == 0 && tokenLengths[order[1]] == 0)
        {
            skip = tokenLengths[order[2]] == 0 ? 3 : 2;
        }

        this.WriteBits(2, (uint)skip, output);
        for (int i = skip; i < stored; i++)
        {
            int length = tokenLengths[order[i]];
            this.WriteBits(CodeLengthLengthBits[length], CodeLengthLengthCodes[length], output);
        }

        // A code-length code with one used token has no code bits for it.
        if (usedTokens == 1)
        {
            tokenLengths[onlyToken] = 0;
        }

        for (int i = 0; i < tokens.Length; i++)
        {
            int token = tokens[i];
            this.WriteBits(tokenLengths[token], tokenCodes[token], output);
            if (token == 16)
            {
                this.WriteBits(2, extraBits[i], output);
            }
            else if (token == 17)
            {
                this.WriteBits(3, extraBits[i], output);
            }
        }
    }

    /// <summary>
    /// Converts code lengths to the tokens of the code-length code. The trailing zero lengths are not stored. A run uses the repeat
    /// symbols only when the runs of the code are long enough, as libjxl decides it.
    /// </summary>
    /// <param name="lengths">The code lengths.</param>
    /// <param name="tokens">Receives the tokens.</param>
    /// <param name="extraBits">Receives the extra bits of each token.</param>
    /// <returns>The number of tokens.</returns>
    private static int GetCodeLengthTokens(ReadOnlySpan<byte> lengths, Span<byte> tokens, Span<byte> extraBits)
    {
        int length = lengths.LastIndexOfAnyExcept((byte)0) + 1;
        lengths = lengths[..length];

        // Runs are worth their repeat symbols only when the code has many of them.
        bool repeatNonZero = false;
        bool repeatZero = false;
        if (lengths.Length > 50)
        {
            int totalZero = 0;
            int totalNonZero = 0;
            int runsZero = 1;
            int runsNonZero = 1;
            for (int i = 0; i < lengths.Length;)
            {
                byte value = lengths[i];
                int run = lengths[i..].IndexOfAnyExcept(value);
                run = run < 0 ? lengths.Length - i : run;
                if (run >= 3 && value == 0)
                {
                    totalZero += run;
                    runsZero++;
                }

                if (run >= 4 && value != 0)
                {
                    totalNonZero += run;
                    runsNonZero++;
                }

                i += run;
            }

            repeatNonZero = totalNonZero > runsNonZero * 2;
            repeatZero = totalZero > runsZero * 2;
        }

        int count = 0;
        byte previous = 8;
        for (int i = 0; i < lengths.Length;)
        {
            byte value = lengths[i];
            int run = 1;
            if ((value != 0 && repeatNonZero) || (value == 0 && repeatZero))
            {
                run = lengths[i..].IndexOfAnyExcept(value);
                run = run < 0 ? lengths.Length - i : run;
            }

            count = value == 0
                ? AddZeroRun(run, tokens, extraBits, count)
                : AddLengthRun(previous, value, run, tokens, extraBits, count);

            if (value != 0)
            {
                previous = value;
            }

            i += run;
        }

        return count;
    }

    /// <summary>
    /// Adds the tokens of a run of one nonzero code length. Symbol 16 repeats the previous length 3 to 6 times, and a sequence of
    /// symbols 16 multiplies the counts, so the run is written as base-4 digits, the most significant first.
    /// </summary>
    /// <param name="previous">The previous nonzero length.</param>
    /// <param name="value">The length of the run.</param>
    /// <param name="run">The number of lengths in the run.</param>
    /// <param name="tokens">The tokens.</param>
    /// <param name="extraBits">The extra bits of the tokens.</param>
    /// <param name="count">The number of tokens before the run.</param>
    /// <returns>The number of tokens after the run.</returns>
    private static int AddLengthRun(byte previous, byte value, int run, Span<byte> tokens, Span<byte> extraBits, int count)
    {
        if (previous != value)
        {
            tokens[count] = value;
            extraBits[count++] = 0;
            run--;
        }

        if (run == 7)
        {
            tokens[count] = value;
            extraBits[count++] = 0;
            run--;
        }

        if (run < 3)
        {
            for (int i = 0; i < run; i++)
            {
                tokens[count] = value;
                extraBits[count++] = 0;
            }

            return count;
        }

        run -= 3;
        int start = count;
        while (true)
        {
            tokens[count] = 16;
            extraBits[count++] = (byte)(run & 3);
            run >>= 2;
            if (run == 0)
            {
                break;
            }

            run--;
        }

        tokens[start..count].Reverse();
        extraBits[start..count].Reverse();
        return count;
    }

    /// <summary>
    /// Adds the tokens of a run of zero code lengths. Symbol 17 repeats zero 3 to 10 times, and a sequence of symbols 17 multiplies the
    /// counts, so the run is written as base-8 digits, the most significant first.
    /// </summary>
    /// <param name="run">The number of zeros.</param>
    /// <param name="tokens">The tokens.</param>
    /// <param name="extraBits">The extra bits of the tokens.</param>
    /// <param name="count">The number of tokens before the run.</param>
    /// <returns>The number of tokens after the run.</returns>
    private static int AddZeroRun(int run, Span<byte> tokens, Span<byte> extraBits, int count)
    {
        if (run == 11)
        {
            tokens[count] = 0;
            extraBits[count++] = 0;
            run--;
        }

        if (run < 3)
        {
            for (int i = 0; i < run; i++)
            {
                tokens[count] = 0;
                extraBits[count++] = 0;
            }

            return count;
        }

        run -= 3;
        int start = count;
        while (true)
        {
            tokens[count] = 17;
            extraBits[count++] = (byte)(run & 7);
            run >>= 3;
            if (run == 0)
            {
                break;
            }

            run--;
        }

        tokens[start..count].Reverse();
        extraBits[start..count].Reverse();
        return count;
    }

    /// <summary>
    /// Builds the length-limited Huffman code lengths of a histogram with the shared owner.
    /// </summary>
    /// <param name="counts">The symbol counts.</param>
    /// <param name="limit">The largest code length.</param>
    /// <param name="lengths">Receives the code length of each symbol, 0 for an unused symbol.</param>
    private void BuildCodeLengths(ReadOnlySpan<uint> counts, int limit, Span<byte> lengths)
    {
        // The tree needs 3 nodes for each used symbol.
        using IMemoryOwner<HuffmanTree> treeOwner = this.memoryAllocator.Allocate<HuffmanTree>(3 * counts.Length);
        lengths.Clear();
        HuffmanCodeLengths.GenerateOptimalTree(treeOwner.GetSpan(), counts, counts.Length, limit, lengths);
    }

    /// <summary>
    /// Builds the canonical codes of code lengths, least-significant bit first, with the shared table builder that the decoder uses.
    /// </summary>
    /// <param name="lengths">The code lengths. The code is complete.</param>
    /// <param name="codes">Receives the code of each used symbol.</param>
    private static void BuildCodes(ReadOnlySpan<byte> lengths, Span<uint> codes)
    {
        InlineArray264<int> lengthStorage = default;
        InlineArray264<int> sortedStorage = default;
        Span<int> intLengths = lengthStorage[..lengths.Length];
        for (int i = 0; i < lengths.Length; i++)
        {
            intLengths[i] = lengths[i];
        }

        _ = HuffmanTableBuilder.Build([], 8, intLengths, sortedStorage[..lengths.Length], codes);
    }

    /// <summary>
    /// Groups histograms into clusters with the fast clustering of libjxl for prefix codes. The histogram with the largest count starts
    /// the first cluster. Then the histogram farthest from all clusters starts the next cluster, until all histograms are near a cluster.
    /// Each other histogram then joins its nearest cluster.
    /// </summary>
    /// <param name="histograms">The histograms, with <see cref="TokenAlphabetSize"/> counts each.</param>
    /// <param name="clusterOf">Receives the cluster of each histogram. An empty histogram gets cluster 0. The length is the histogram count.</param>
    /// <param name="clusters">Receives the counts of each cluster, with <see cref="TokenAlphabetSize"/> counts each.</param>
    /// <param name="totals">
    /// Scratch for the totals and the used token lengths of the histograms and of the clusters. The length is twice the histogram count
    /// plus the cluster limit.
    /// </param>
    /// <param name="scratch">Scratch for the entropies and the distances. The length is twice the histogram count plus the cluster limit.</param>
    /// <returns>The number of clusters.</returns>
    private static int ClusterHistograms(
        ReadOnlySpan<uint> histograms,
        Span<byte> clusterOf,
        Span<uint> clusters,
        Span<uint> totals,
        Span<float> scratch)
    {
        const byte unassigned = byte.MaxValue;
        int count = clusterOf.Length;
        Span<uint> clusterTotals = totals.Slice(count, MaximumClusterCount);
        Span<float> entropies = scratch[..count];
        Span<float> distances = scratch.Slice(count, count);
        Span<float> clusterEntropies = scratch.Slice(2 * count, MaximumClusterCount);
        int maximum = Math.Min(MaximumClusterCount, count);

        // Each histogram and cluster keeps the length of its used tokens: one more than its last used token. The distance loops stop
        // there, because most contexts use few tokens.
        Span<int> lengths = MemoryMarshal.Cast<uint, int>(totals.Slice(count + MaximumClusterCount, count + MaximumClusterCount));
        Span<int> clusterLengths = lengths.Slice(count, MaximumClusterCount);
        int largest = 0;
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<uint> histogram = histograms.Slice(i * TokenAlphabetSize, TokenAlphabetSize);
            lengths[i] = histogram.LastIndexOfAnyExcept(0U) + 1;
            histogram = histogram[..lengths[i]];
            uint total = 0;
            foreach (uint value in histogram)
            {
                total += value;
            }

            totals[i] = total;
            entropies[i] = GetEntropy(histogram, total);

            // A distance of zero marks a histogram that needs no cluster search: an empty histogram, or a cluster seed.
            distances[i] = total == 0 ? 0F : float.MaxValue;
            clusterOf[i] = total == 0 ? (byte)0 : unassigned;
            if (total > totals[largest])
            {
                largest = i;
            }
        }

        int clusterCount = 0;
        while (clusterCount < maximum)
        {
            Span<uint> cluster = clusters.Slice(clusterCount * TokenAlphabetSize, TokenAlphabetSize);
            histograms.Slice(largest * TokenAlphabetSize, TokenAlphabetSize).CopyTo(cluster);
            clusterLengths[clusterCount] = lengths[largest];
            clusterTotals[clusterCount] = totals[largest];
            clusterEntropies[clusterCount] = entropies[largest];
            clusterOf[largest] = (byte)clusterCount;
            distances[largest] = 0F;

            // Each distance is the distance to the nearest cluster. Only the new cluster can make it smaller.
            largest = 0;
            for (int i = 0; i < count; i++)
            {
                if (distances[i] == 0F)
                {
                    continue;
                }

                int length = Math.Max(lengths[i], clusterLengths[clusterCount]);
                float distance = GetClusterDistance(
                    histograms.Slice(i * TokenAlphabetSize, length),
                    totals[i],
                    entropies[i],
                    cluster[..length],
                    clusterTotals[clusterCount],
                    clusterEntropies[clusterCount]);

                distances[i] = Math.Min(distance, distances[i]);
                if (distances[i] > distances[largest])
                {
                    largest = i;
                }
            }

            clusterCount++;
            if (distances[largest] < MinimumDistinctClusterDistance)
            {
                break;
            }
        }

        for (int i = 0; i < count; i++)
        {
            if (clusterOf[i] != unassigned)
            {
                continue;
            }

            ReadOnlySpan<uint> histogram = histograms.Slice(i * TokenAlphabetSize, TokenAlphabetSize);
            int best = 0;
            float bestDistance = float.MaxValue;
            for (int j = 0; j < clusterCount; j++)
            {
                int length = Math.Max(lengths[i], clusterLengths[j]);
                float distance = GetClusterDistance(
                    histogram[..length],
                    totals[i],
                    entropies[i],
                    clusters.Slice(j * TokenAlphabetSize, length),
                    clusterTotals[j],
                    clusterEntropies[j]);

                if (distance < bestDistance)
                {
                    best = j;
                    bestDistance = distance;
                }
            }

            Span<uint> cluster = clusters.Slice(best * TokenAlphabetSize, TokenAlphabetSize);
            for (int k = 0; k < lengths[i]; k++)
            {
                cluster[k] += histogram[k];
            }

            clusterLengths[best] = Math.Max(clusterLengths[best], lengths[i]);
            clusterTotals[best] += totals[i];
            clusterEntropies[best] = GetEntropy(cluster[..clusterLengths[best]], clusterTotals[best]);
            clusterOf[i] = (byte)best;
        }

        return clusterCount;
    }

    /// <summary>
    /// Gets the Shannon entropy of a histogram in bits: the sum of -count * log2(count / total). A histogram with one used symbol has
    /// zero entropy.
    /// </summary>
    /// <param name="histogram">The counts.</param>
    /// <param name="total">The sum of the counts.</param>
    /// <returns>The entropy.</returns>
    private static float GetEntropy(ReadOnlySpan<uint> histogram, uint total)
    {
        float entropy = 0F;
        float inverseTotal = 1F / total;
        foreach (uint count in histogram)
        {
            if (count != 0 && count != total)
            {
                entropy -= count * MathF.Log2(count * inverseTotal);
            }
        }

        return entropy;
    }

    /// <summary>
    /// Gets the cost in bits of the merge of two histograms, as libjxl measures it for prefix codes: the entropy of the merged histogram
    /// minus the entropies of the two histograms. A prefix code gives a symbol at least one bit when it has two or more symbols, so the
    /// merge costs at least one bit for each value of a histogram with one used symbol.
    /// </summary>
    /// <param name="a">The counts of the first histogram.</param>
    /// <param name="totalA">The total of the first histogram.</param>
    /// <param name="entropyA">The entropy of the first histogram.</param>
    /// <param name="b">The counts of the second histogram.</param>
    /// <param name="totalB">The total of the second histogram.</param>
    /// <param name="entropyB">The entropy of the second histogram.</param>
    /// <returns>The merge cost.</returns>
    private static float GetClusterDistance(
        ReadOnlySpan<uint> a,
        uint totalA,
        float entropyA,
        ReadOnlySpan<uint> b,
        uint totalB,
        float entropyB)
    {
        if (totalA == 0 || totalB == 0)
        {
            return 0F;
        }

        uint total = totalA + totalB;
        float inverseTotal = 1F / total;
        float entropy = 0F;
        int symbolsA = 0;
        int symbolsB = 0;
        int symbols = 0;
        for (int k = 0; k < a.Length; k++)
        {
            uint count = a[k] + b[k];
            if (count == 0)
            {
                continue;
            }

            symbols++;
            symbolsA += a[k] != 0 ? 1 : 0;
            symbolsB += b[k] != 0 ? 1 : 0;
            if (count != total)
            {
                entropy -= count * MathF.Log2(count * inverseTotal);
            }
        }

        float distance = entropy - entropyA - entropyB;
        if (symbols <= 1)
        {
            return distance;
        }

        float single = (symbolsA <= 1 ? totalA : 0F) + (symbolsB <= 1 ? totalB : 0F);
        return Math.Max(distance, single);
    }

    /// <summary>
    /// Writes the entropy code of a histogram set with prefix codes and without copies: the stream header with the context map, then the
    /// 4/2/0 hybrid integer configuration, the alphabet size and the prefix code of each cluster.
    /// </summary>
    /// <remarks>
    /// The method numbers the clusters in the order of their first context, as libjxl does. Then the context map is dense from zero.
    /// </remarks>
    /// <param name="contextMap">The cluster of each context. The method renumbers the clusters in place.</param>
    /// <param name="clusters">The counts of each cluster, with <see cref="TokenAlphabetSize"/> counts each.</param>
    /// <param name="clusterCount">The number of clusters.</param>
    /// <param name="renumber">Receives the new number of each old cluster. The length is twice the cluster limit.</param>
    /// <param name="values">Scratch for the context map streams. The length is twice the context count.</param>
    /// <param name="lengths">Receives the code lengths of each cluster in the new order, with <see cref="TokenAlphabetSize"/> entries each.</param>
    /// <param name="codes">Receives the codes of each cluster in the new order, with <see cref="TokenAlphabetSize"/> entries each.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteHistogramCodes(
        Span<byte> contextMap,
        ReadOnlySpan<uint> clusters,
        int clusterCount,
        Span<byte> renumber,
        Span<uint> values,
        Span<byte> lengths,
        Span<uint> codes,
        Span<byte> output)
    {
        renumber[..clusterCount].Fill(byte.MaxValue);
        int next = 0;
        for (int i = 0; i < contextMap.Length; i++)
        {
            byte cluster = contextMap[i];
            if (renumber[cluster] == byte.MaxValue)
            {
                renumber[cluster] = (byte)next++;
            }

            contextMap[i] = renumber[cluster];
        }

        this.WriteBits(1, 0, output); // No copies.
        this.WriteContextMap(contextMap, clusterCount, values, output);

        // The old number of each new number. Each cluster has a context, so each old number has a new number.
        Span<byte> inverse = renumber.Slice(MaximumClusterCount, clusterCount);
        for (int c = 0; c < clusterCount; c++)
        {
            inverse[renumber[c]] = (byte)c;
        }

        this.WriteBits(1, 1, output); // Prefix codes.
        for (int c = 0; c < clusterCount; c++)
        {
            this.WriteSplit420Configuration(MaximumPrefixCodeLength, output);
        }

        // The alphabet sizes come before all codes, so each size is kept for the code of its cluster.
        InlineArray4<int> alphabetSizeStorage = default;
        Span<int> alphabetSizes = alphabetSizeStorage;
        for (int c = 0; c < clusterCount; c++)
        {
            alphabetSizes[c] = GetAlphabetSize(clusters.Slice(inverse[c] * TokenAlphabetSize, TokenAlphabetSize));
            this.WriteAlphabetSize(alphabetSizes[c], output);
        }

        for (int c = 0; c < clusterCount; c++)
        {
            ReadOnlySpan<uint> cluster = clusters.Slice(inverse[c] * TokenAlphabetSize, TokenAlphabetSize);
            int alphabetSize = alphabetSizes[c];
            this.WritePrefixCode(
                cluster[..alphabetSize],
                lengths.Slice(c * TokenAlphabetSize, alphabetSize),
                codes.Slice(c * TokenAlphabetSize, alphabetSize),
                output);
        }
    }

    /// <summary>
    /// Writes a context map in the smallest of its forms, as libjxl selects it: the simple form with fixed-width entries when the entries
    /// need fewer than 4 bits, or an entropy-coded stream of the entries, with or without the move-to-front transform.
    /// </summary>
    /// <param name="contextMap">The cluster of each context, dense from zero.</param>
    /// <param name="clusterCount">The number of clusters.</param>
    /// <param name="values">Scratch for the two entropy-coded forms. The length is twice the context count.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteContextMap(ReadOnlySpan<byte> contextMap, int clusterCount, Span<uint> values, Span<byte> output)
    {
        if (clusterCount == 1)
        {
            this.WriteBits(1, 1, output); // Simple context map.
            this.WriteBits(2, 0, output); // Zero bits for each entry: every context uses cluster 0.
            return;
        }

        // The plain entries, then their move-to-front ranks: the rank of each cluster in the list of the clusters by last use.
        Span<uint> plain = values[..contextMap.Length];
        Span<uint> moved = values.Slice(contextMap.Length, contextMap.Length);
        InlineArray256<byte> orderStorage = default;
        Span<byte> order = orderStorage;
        for (int i = 0; i < order.Length; i++)
        {
            order[i] = (byte)i;
        }

        for (int i = 0; i < contextMap.Length; i++)
        {
            byte cluster = contextMap[i];
            int rank = order.IndexOf(cluster);
            plain[i] = cluster;
            moved[i] = (uint)rank;
            order[..rank].CopyTo(order[1..]);
            order[0] = cluster;
        }

        // Measure each entropy-coded form by writing it. The whole buffered bytes go to the stream first, so the stream position and
        // the bit reservoir restore the writer.
        this.outputStream.Write(output[..this.bufferedBytes]);
        this.bufferedBytes = 0;
        long position = this.outputStream.Position;
        ulong bits = this.bits;
        int pendingBits = this.pendingBits;

        this.WriteContextMapStream(plain, false, output);
        long plainBits = this.GetWrittenBits(position, pendingBits);
        this.RestoreBits(position, bits, pendingBits);

        this.WriteContextMapStream(moved, true, output);
        long movedBits = this.GetWrittenBits(position, pendingBits);
        this.RestoreBits(position, bits, pendingBits);

        int entryBits = 32 - BitOperations.LeadingZeroCount((uint)(clusterCount - 1));
        long simpleBits = (long)entryBits * contextMap.Length;
        if (entryBits < 4 && simpleBits < plainBits && simpleBits < movedBits)
        {
            this.WriteBits(1, 1, output); // Simple context map.
            this.WriteBits(2, (uint)entryBits, output);
            foreach (byte cluster in contextMap)
            {
                this.WriteBits(entryBits, cluster, output);
            }

            return;
        }

        bool useMoveToFront = movedBits < plainBits;
        this.WriteContextMapStream(useMoveToFront ? moved : plain, useMoveToFront, output);
    }

    /// <summary>
    /// Writes the entropy-coded form of a context map: the form bit, the move-to-front bit, and the entries as a stream with one context.
    /// </summary>
    /// <param name="entries">The entries, plain or as move-to-front ranks.</param>
    /// <param name="moveToFront">Whether the entries are move-to-front ranks.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteContextMapStream(ReadOnlySpan<uint> entries, bool moveToFront, Span<byte> output)
    {
        this.WriteBits(1, 0, output); // Entropy-coded context map.
        this.WriteBits(1, moveToFront ? 1U : 0U, output);

        // The entries have one context and no row width, so a copy from the entry before uses distance symbol 0.
        this.WriteSampleStream(entries, 1, 0, output);
    }

    /// <summary>
    /// Gets the number of bits written since a stream position and a pending bit count.
    /// </summary>
    /// <param name="position">The stream position at the start. The buffered byte count was zero at the start.</param>
    /// <param name="pendingBits">The pending bit count at the start.</param>
    /// <returns>The number of bits.</returns>
    private long GetWrittenBits(long position, int pendingBits)
        => ((this.outputStream.Position - position + this.bufferedBytes) * 8) + this.pendingBits - pendingBits;

    /// <summary>
    /// Restores the writer to a stream position and a bit reservoir. The buffered byte count was zero at that position.
    /// </summary>
    /// <param name="position">The stream position.</param>
    /// <param name="bits">The bit reservoir.</param>
    /// <param name="pendingBits">The pending bit count.</param>
    private void RestoreBits(long position, ulong bits, int pendingBits)
    {
        this.outputStream.Position = position;
        this.bits = bits;
        this.pendingBits = pendingBits;
        this.bufferedBytes = 0;
    }
}
