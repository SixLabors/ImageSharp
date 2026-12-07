// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers.Binary;
using System.Numerics;
using System.Numerics.Tensors;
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
    /// Gets the estimated cost in bits of each token of each context, as the libjxl copy search estimates it before the codes exist.
    /// </summary>
    /// <remarks>
    /// A used token costs -log2 of its share of the count of its context, rounded up to whole bits for forced prefix codes. The only token
    /// of a context costs nothing. An unused token costs 12 bits, the largest cost of an ANS symbol.
    /// </remarks>
    /// <param name="counts">The token counts, with <paramref name="stride"/> counts for each context.</param>
    /// <param name="stride">The number of counts of each context.</param>
    /// <param name="forcePrefixCodes">Whether the stream always uses prefix codes.</param>
    /// <param name="tokenBits">Receives the cost of each token of each context, in the layout of <paramref name="counts"/>.</param>
    private static void GetTokenBits(ReadOnlySpan<uint> counts, int stride, bool forcePrefixCodes, Span<float> tokenBits)
    {
        for (int offset = 0; offset < counts.Length; offset += stride)
        {
            ReadOnlySpan<uint> context = counts.Slice(offset, stride);
            Span<float> bits = tokenBits.Slice(offset, stride);
            uint total = TensorPrimitives.Sum(context);

            // -log2(c / t) is log2(t) less log2(c), from the shared estimate of log2.
            float totalBits = EntropyEstimates.FastLog2(total);
            for (int token = 0; token < context.Length; token++)
            {
                uint count = context[token];
                float cost = count == 0 ? JxlAnsDecoder.ProbabilityBits : count == total ? 0F : totalBits - EntropyEstimates.FastLog2(count);
                bits[token] = forcePrefixCodes ? MathF.Ceiling(cost) : cost;
            }
        }
    }

    /// <summary>
    /// Selects the runs that become copies from the value before, as the libjxl run-length search does. A run becomes a copy when its
    /// literals cost more than the copy: about the bits of the copy length plus one bit. libjxl keeps the copies of all streams of a code
    /// only when they save more than 0.2 bits for each value plus 16 bits, so the caller compares the saving.
    /// </summary>
    /// <param name="values">The values of the stream.</param>
    /// <param name="contexts">The context of each value, or empty when all values use context 0.</param>
    /// <param name="tokenBits">The cost of each 4/2/0 token of each context, with <see cref="TokenAlphabetSize"/> costs for each context.</param>
    /// <param name="runs">
    /// The runs of at least <see cref="CopyMinimumLength"/> values equal to the value before them: the start, then the length of each run,
    /// in order.
    /// </param>
    /// <param name="distanceSymbol">The distance symbol of distance 1.</param>
    /// <param name="copies">Receives the start, the length and the distance symbol of each selected run, in order.</param>
    /// <param name="saving">Receives the estimated saving of the selected copies in bits.</param>
    /// <returns>The number of selected copies.</returns>
    private static int SelectRunCopies(
        ReadOnlySpan<uint> values,
        ReadOnlySpan<uint> contexts,
        ReadOnlySpan<float> tokenBits,
        ReadOnlySpan<int> runs,
        int distanceSymbol,
        Span<int> copies,
        out float saving)
    {
        int copyCount = 0;
        saving = 0;
        for (int r = 0; r < runs.Length; r += 2)
        {
            int start = runs[r];
            int run = runs[r + 1];

            // All values of a run have the token of the value before the run. Without contexts, all of them have the same cost.
            JxlHybridUint.Encode420(values[start - 1], out uint token, out int bitCount, out _);
            float literalCost = run * bitCount;
            if (contexts.IsEmpty)
            {
                literalCost += run * tokenBits[(int)token];
            }
            else
            {
                foreach (uint context in contexts.Slice(start, run))
                {
                    literalCost += tokenBits[((int)context * TokenAlphabetSize) + (int)token];
                }
            }

            // The copy length token has about the bits of the length less the shortest copy, and one more bit for the token itself.
            float copyCost = (32 - BitOperations.LeadingZeroCount((uint)(run - CopyMinimumLength))) + 1;
            if (literalCost > copyCost)
            {
                copies[3 * copyCount] = start;
                copies[(3 * copyCount) + 1] = run;
                copies[(3 * copyCount) + 2] = distanceSymbol;
                copyCount++;
                saving += literalCost - copyCost;
            }
        }

        return copyCount;
    }

    /// <summary>
    /// Adds the 4/2/0 token counts of the values and finds the runs of values equal to the value before them.
    /// </summary>
    /// <remarks>
    /// The vector blocks encode the tokens and compare each value with the value before it. A change of that equality starts or ends a
    /// run. Without contexts, the counts go to four partial histograms by lane, so that equal tokens of adjacent values do not wait for
    /// the same counter. With contexts, each count goes to the row of the context of its value.
    /// </remarks>
    /// <param name="values">The values, in stream order. The stream has at least one value.</param>
    /// <param name="contexts">The context of each value, or empty when all values use context 0.</param>
    /// <param name="histograms">
    /// The count rows of <see cref="TokenAlphabetSize"/> counts each. The method adds to them. Without contexts, four partial histograms
    /// whose sums are the token counts. With contexts, one row for each context.
    /// </param>
    /// <param name="runs">
    /// The runs of at least <see cref="CopyMinimumLength"/> values: the start in the stream, then the length of each run, in order.
    /// </param>
    /// <returns>The number of runs.</returns>
    private static int CountTokens(ReadOnlySpan<uint> values, ReadOnlySpan<uint> contexts, Span<uint> histograms, Span<int> runs)
    {
        ref uint source = ref MemoryMarshal.GetReference(values);
        ref uint contextBase = ref MemoryMarshal.GetReference(contexts);
        ref uint histogram = ref MemoryMarshal.GetReference(histograms);
        bool hasContexts = !contexts.IsEmpty;
        InlineArray16<uint> tokenStorage = default;
        ref uint tokens = ref Unsafe.As<InlineArray16<uint>, uint>(ref tokenStorage);
        int runCount = 0;
        int runStart = -1;

        // The first value has no value before it, so it does not continue a run. The blocks start after it.
        JxlHybridUint.Encode420(source, out uint firstToken, out _, out _);
        Unsafe.Add(ref histogram, (hasContexts ? (nuint)contextBase * TokenAlphabetSize : 0) + firstToken)++;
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
                    SkipRun(values, contexts, ref histogram, ref position, ref runStart);
                    continue;
                }

                JxlHybridUint.Encode420(lanes, out Vector512<uint> token, out _, out _);
                token.StoreUnsafe(ref tokens);
                AddTokens(ref histogram, ref tokens, hasContexts, ref Unsafe.Add(ref contextBase, (nuint)position), Vector512<uint>.Count);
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
                    SkipRun(values, contexts, ref histogram, ref position, ref runStart);
                    continue;
                }

                JxlHybridUint.Encode420(lanes, out Vector256<uint> token, out _, out _);
                token.StoreUnsafe(ref tokens);
                AddTokens(ref histogram, ref tokens, hasContexts, ref Unsafe.Add(ref contextBase, (nuint)position), Vector256<uint>.Count);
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
                    SkipRun(values, contexts, ref histogram, ref position, ref runStart);
                    continue;
                }

                JxlHybridUint.Encode420(lanes, out Vector128<uint> token, out _, out _);
                token.StoreUnsafe(ref tokens);
                AddTokens(ref histogram, ref tokens, hasContexts, ref Unsafe.Add(ref contextBase, (nuint)position), Vector128<uint>.Count);
                AddRuns(equal, Vector128<uint>.Count, position, runs, ref runCount, ref runStart);
                position += Vector128<uint>.Count;
            }
        }

        for (; position < values.Length; position++)
        {
            uint value = Unsafe.Add(ref source, (nuint)position);
            JxlHybridUint.Encode420(value, out uint token, out _, out _);
            Unsafe.Add(ref histogram, (hasContexts ? (nuint)Unsafe.Add(ref contextBase, (nuint)position) * TokenAlphabetSize : 0) + token)++;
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
    /// Adds the 4/2/0 token counts of the values, without the run search. A stream uses it when its copy search does not read runs.
    /// </summary>
    /// <remarks>
    /// The vector blocks encode the tokens of their lanes. Without contexts, the counts go to four partial histograms by lane, so that
    /// equal tokens of adjacent values do not wait for the same counter. With contexts, each count goes to the row of the context of its
    /// value. The counts are the same as the counts of <see cref="CountTokens"/>.
    /// </remarks>
    /// <param name="values">The values, in stream order.</param>
    /// <param name="contexts">The context of each value, or empty when all values use context 0.</param>
    /// <param name="histograms">
    /// The count rows of <see cref="TokenAlphabetSize"/> counts each. The method adds to them. Without contexts, four partial histograms
    /// whose sums are the token counts. With contexts, one row for each context.
    /// </param>
    private static void CountLiteralTokens(ReadOnlySpan<uint> values, ReadOnlySpan<uint> contexts, Span<uint> histograms)
    {
        ref uint source = ref MemoryMarshal.GetReference(values);
        ref uint contextBase = ref MemoryMarshal.GetReference(contexts);
        ref uint histogram = ref MemoryMarshal.GetReference(histograms);
        bool hasContexts = !contexts.IsEmpty;
        InlineArray16<uint> tokenStorage = default;
        ref uint tokens = ref Unsafe.As<InlineArray16<uint>, uint>(ref tokenStorage);
        int position = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            nuint blockCount = values.Length.Vector512Count<uint>();
            for (nuint block = 0; block < blockCount; block++, position += Vector512<uint>.Count)
            {
                JxlHybridUint.Encode420(Vector512.LoadUnsafe(ref source, (nuint)position), out Vector512<uint> token, out _, out _);
                token.StoreUnsafe(ref tokens);
                AddTokens(ref histogram, ref tokens, hasContexts, ref Unsafe.Add(ref contextBase, (nuint)position), Vector512<uint>.Count);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint blockCount = (values.Length - position).Vector256Count<uint>();
            for (nuint block = 0; block < blockCount; block++, position += Vector256<uint>.Count)
            {
                JxlHybridUint.Encode420(Vector256.LoadUnsafe(ref source, (nuint)position), out Vector256<uint> token, out _, out _);
                token.StoreUnsafe(ref tokens);
                AddTokens(ref histogram, ref tokens, hasContexts, ref Unsafe.Add(ref contextBase, (nuint)position), Vector256<uint>.Count);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint blockCount = (values.Length - position).Vector128Count<uint>();
            for (nuint block = 0; block < blockCount; block++, position += Vector128<uint>.Count)
            {
                JxlHybridUint.Encode420(Vector128.LoadUnsafe(ref source, (nuint)position), out Vector128<uint> token, out _, out _);
                token.StoreUnsafe(ref tokens);
                AddTokens(ref histogram, ref tokens, hasContexts, ref Unsafe.Add(ref contextBase, (nuint)position), Vector128<uint>.Count);
            }
        }

        for (; position < values.Length; position++)
        {
            JxlHybridUint.Encode420(Unsafe.Add(ref source, (nuint)position), out uint token, out _, out _);
            Unsafe.Add(ref histogram, (hasContexts ? (nuint)Unsafe.Add(ref contextBase, (nuint)position) * TokenAlphabetSize : 0) + token)++;
        }
    }

    /// <summary>
    /// Counts a run that continues for at least one complete vector block, and moves past it. All values of the block are equal to the
    /// value before the block, so the run is open after the call. The span search finds the end of the run, and all its values have
    /// the token of that value. Without contexts, the run adds its count in one step. With contexts, each value adds one count to the row
    /// of its context.
    /// </summary>
    /// <param name="values">The values, in stream order.</param>
    /// <param name="contexts">The context of each value, or empty when all values use context 0.</param>
    /// <param name="histogram">The first count of the count rows.</param>
    /// <param name="position">The stream index of the block. It moves to the first value after the run, or to the end of the stream.</param>
    /// <param name="runStart">The stream index of the first value of the open run, or -1 when no run is open.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SkipRun(ReadOnlySpan<uint> values, ReadOnlySpan<uint> contexts, ref uint histogram, ref int position, ref int runStart)
    {
        uint value = values[position - 1];
        int run = values[position..].IndexOfAnyExcept(value);
        run = run < 0 ? values.Length - position : run;
        JxlHybridUint.Encode420(value, out uint token, out _, out _);
        if (contexts.IsEmpty)
        {
            Unsafe.Add(ref histogram, token) += (uint)run;
        }
        else
        {
            foreach (uint context in contexts.Slice(position, run))
            {
                Unsafe.Add(ref histogram, ((nuint)context * TokenAlphabetSize) + token)++;
            }
        }

        // The equality of the block opens a run at the block when no run is open. The first value after the run closes it.
        if (runStart < 0)
        {
            runStart = position;
        }

        position += run;
    }

    /// <summary>
    /// Adds the tokens of one vector block to the count rows. Without contexts, lane i goes to the partial histogram i mod 4. With
    /// contexts, each lane goes to the row of the context of its value.
    /// </summary>
    /// <param name="histogram">The first count of the count rows.</param>
    /// <param name="tokens">The first token of the block. Each token is less than <see cref="TokenAlphabetSize"/>.</param>
    /// <param name="hasContexts">Whether the values have contexts.</param>
    /// <param name="contexts">The context of the first value of the block. It is not read without contexts.</param>
    /// <param name="count">The number of tokens.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddTokens(ref uint histogram, ref uint tokens, bool hasContexts, ref uint contexts, int count)
    {
        if (hasContexts)
        {
            for (nuint lane = 0; lane < (uint)count; lane++)
            {
                Unsafe.Add(ref histogram, ((nuint)Unsafe.Add(ref contexts, lane) * TokenAlphabetSize) + Unsafe.Add(ref tokens, lane))++;
            }

            return;
        }

        JxlHybridUintSearch.AddPartialCounts(
            MemoryMarshal.CreateReadOnlySpan(ref tokens, count), MemoryMarshal.CreateSpan(ref histogram, 4 * TokenAlphabetSize), TokenAlphabetSize);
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
    /// <param name="trees">Scratch for 3 tree nodes for each symbol of the alphabet and of the code-length code.</param>
    /// <param name="work">Scratch for 2 table builder entries for each symbol of the alphabet and of the code-length code.</param>
    /// <param name="tokens">Scratch for the code-length tokens and their extra bits: twice the alphabet size.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WritePrefixCode(
        ReadOnlySpan<uint> counts,
        Span<byte> lengths,
        Span<uint> codes,
        Span<HuffmanTree> trees,
        Span<int> work,
        Span<byte> tokens,
        Span<byte> output)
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

        BuildCodeLengths(counts, MaximumPrefixCodeLength, lengths, trees);
        BuildCodes(lengths, codes, work);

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

        this.WriteCodeLengths(lengths, trees, work, tokens, output);
    }

    /// <summary>
    /// Writes the code lengths of a prefix code with the code-length code (RFC 7932, section 3.5). A run of equal nonzero lengths uses
    /// symbol 16 and a run of zeros uses symbol 17, as libjxl does.
    /// </summary>
    /// <param name="lengths">The code lengths. The code is complete.</param>
    /// <param name="trees">Scratch for the tree nodes of the code-length code: 3 for each of its 18 symbols.</param>
    /// <param name="work">Scratch for the table builder entries of the code-length code: 2 for each of its 18 symbols.</param>
    /// <param name="tokenScratch">Scratch for the tokens and their extra bits: twice the length of <paramref name="lengths"/>.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteCodeLengths(ReadOnlySpan<byte> lengths, Span<HuffmanTree> trees, Span<int> work, Span<byte> tokenScratch, Span<byte> output)
    {
        // A code with many symbols has at most one token for each length, so the token buffer has the alphabet size.
        Span<byte> tokens = tokenScratch[..lengths.Length];
        Span<byte> extraBits = tokenScratch.Slice(lengths.Length, lengths.Length);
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
        BuildCodeLengths(histogram, 5, tokenLengths, trees);
        BuildCodes(tokenLengths, tokenCodes, work);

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
    /// <param name="trees">Scratch for the tree: 3 nodes for each symbol of <paramref name="counts"/>.</param>
    private static void BuildCodeLengths(ReadOnlySpan<uint> counts, int limit, Span<byte> lengths, Span<HuffmanTree> trees)
    {
        lengths.Clear();
        HuffmanCodeLengths.GenerateOptimalTree(trees, counts, counts.Length, limit, lengths);
    }

    /// <summary>
    /// Builds the canonical codes of code lengths, least-significant bit first, with the shared table builder that the decoder uses.
    /// </summary>
    /// <param name="lengths">The code lengths. The code is complete.</param>
    /// <param name="codes">Receives the code of each used symbol.</param>
    /// <param name="work">Scratch for the table builder: twice the length of <paramref name="lengths"/>.</param>
    private static void BuildCodes(ReadOnlySpan<byte> lengths, Span<uint> codes, Span<int> work)
    {
        // The table builder takes integer lengths and a sort buffer of the alphabet size.
        Span<int> intLengths = work[..lengths.Length];
        Span<int> sorted = work.Slice(lengths.Length, lengths.Length);
        for (int i = 0; i < lengths.Length; i++)
        {
            intLengths[i] = lengths[i];
        }

        _ = HuffmanTableBuilder.Build([], 8, intLengths, sorted, codes);
    }

    /// <summary>
    /// Groups histograms into clusters with the fast clustering of libjxl. The histogram with the largest count starts the first cluster.
    /// Then the histogram farthest from all clusters starts the next cluster, until all histograms are near a cluster or the cluster limit
    /// is reached. Each other histogram then joins its nearest cluster.
    /// </summary>
    /// <remarks>
    /// The clustering can also add new clusters after earlier clusters with stored codes, as libjxl does for the histogram sets of its
    /// streaming mode. The distance from a histogram to an earlier cluster is the extra cost of the stored code. The histogram farthest
    /// from the earlier clusters then starts the first new cluster, and only the new clusters take counts.
    /// </remarks>
    /// <param name="histograms">The histograms, with <paramref name="histogramStride"/> counts each.</param>
    /// <param name="histogramStride">
    /// The number of counts of each histogram, at most <paramref name="stride"/>. A cluster row has zero counts after the counts of its
    /// histograms.
    /// </param>
    /// <param name="stride">The number of counts of each cluster and of each stored code.</param>
    /// <param name="previousCount">The number of earlier clusters. The new clusters follow them.</param>
    /// <param name="previousBits">
    /// The code length of each symbol in the stored code of each earlier cluster, with <paramref name="stride"/> lengths each. A symbol that
    /// a code cannot code has an infinite length.
    /// </param>
    /// <param name="maximumClusters">The largest number of clusters, with the earlier clusters, at most 255.</param>
    /// <param name="prefixCodes">
    /// Whether the stream always uses prefix codes. Then a merge costs at least one bit for each value of a histogram with one used
    /// symbol, as libjxl measures it for forced prefix codes.
    /// </param>
    /// <param name="clusterOf">Receives the cluster of each histogram. An empty histogram gets cluster 0. The length is the histogram count.</param>
    /// <param name="clusters">
    /// Receives the counts of each new cluster, with <paramref name="stride"/> counts each. The rows of the earlier clusters do not change.
    /// </param>
    /// <param name="totals">
    /// Scratch for the totals and the used symbol lengths of the histograms and of the clusters. The length is twice the histogram count
    /// plus twice the cluster limit.
    /// </param>
    /// <param name="scratch">
    /// Scratch for the entropies, the distances and the nearest earlier cluster of each histogram. The length is 4 times the histogram
    /// count plus the cluster limit.
    /// </param>
    /// <returns>The number of clusters, with the earlier clusters.</returns>
    private static int ClusterHistograms(
        ReadOnlySpan<uint> histograms,
        int histogramStride,
        int stride,
        int previousCount,
        ReadOnlySpan<float> previousBits,
        int maximumClusters,
        bool prefixCodes,
        Span<byte> clusterOf,
        Span<uint> clusters,
        Span<uint> totals,
        Span<float> scratch)
    {
        const byte unassigned = byte.MaxValue;
        int count = clusterOf.Length;
        Span<uint> clusterTotals = totals.Slice(count, maximumClusters);
        Span<float> entropies = scratch[..count];
        Span<float> distances = scratch.Slice(count, count);
        Span<float> clusterEntropies = scratch.Slice(2 * count, maximumClusters);

        // The nearest earlier cluster of each histogram and its distance. The assignment starts from them, so it does not measure the
        // stored codes again.
        Span<float> earlierDistances = scratch.Slice((2 * count) + maximumClusters, count);
        Span<int> earlierClusters = MemoryMarshal.Cast<float, int>(scratch.Slice((3 * count) + maximumClusters, count));
        int maximum = Math.Min(maximumClusters, previousCount + count);

        // Each histogram and cluster keeps the length of its used symbols: one more than its last used symbol. The distance loops stop
        // there, because most contexts use few symbols.
        Span<int> lengths = MemoryMarshal.Cast<uint, int>(totals.Slice(count + maximumClusters, count + maximumClusters));
        Span<int> clusterLengths = lengths.Slice(count, maximumClusters);
        int largest = 0;
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<uint> histogram = histograms.Slice(i * histogramStride, histogramStride);
            lengths[i] = histogram.LastIndexOfAnyExcept(0U) + 1;
            histogram = histogram[..lengths[i]];
            uint total = TensorPrimitives.Sum(histogram);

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

        if (previousCount > 0)
        {
            // Each distance starts at the smallest extra cost of an earlier code. The first histogram with the largest distance starts
            // the first new cluster. When no distance is positive, the largest histogram starts it. The first earlier cluster with the
            // smallest cost is the nearest, as in the assignment below. When no earlier code can code a histogram, cluster 0 is kept.
            int farthest = 0;
            for (int i = 0; i < count; i++)
            {
                if (distances[i] == 0F)
                {
                    continue;
                }

                ReadOnlySpan<uint> histogram = histograms.Slice(i * histogramStride, lengths[i]);
                int nearest = 0;
                for (int j = 0; j < previousCount; j++)
                {
                    float divergence = GetDivergence(histogram, entropies[i], previousBits.Slice(j * stride, lengths[i]));
                    if (divergence < distances[i])
                    {
                        nearest = j;
                        distances[i] = divergence;
                    }
                }

                earlierDistances[i] = distances[i];
                earlierClusters[i] = nearest;
                if (distances[i] > distances[farthest])
                {
                    farthest = i;
                }
            }

            if (distances[farthest] > 0F)
            {
                largest = farthest;
            }
        }

        int clusterCount = previousCount;
        while (clusterCount < maximum)
        {
            Span<uint> cluster = clusters.Slice(clusterCount * stride, stride);
            histograms.Slice(largest * histogramStride, histogramStride).CopyTo(cluster);
            cluster[histogramStride..].Clear();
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
                    histograms.Slice(i * histogramStride, length),
                    totals[i],
                    entropies[i],
                    cluster[..length],
                    clusterTotals[clusterCount],
                    clusterEntropies[clusterCount],
                    prefixCodes);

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

            // The nearest earlier cluster comes first, so a new cluster must be strictly nearer to replace it.
            ReadOnlySpan<uint> histogram = histograms.Slice(i * histogramStride, histogramStride);
            int best = previousCount > 0 ? earlierClusters[i] : 0;
            float bestDistance = previousCount > 0 ? earlierDistances[i] : float.MaxValue;
            for (int j = previousCount; j < clusterCount; j++)
            {
                int length = Math.Max(lengths[i], clusterLengths[j]);
                float distance = GetClusterDistance(
                    histogram[..length],
                    totals[i],
                    entropies[i],
                    clusters.Slice(j * stride, length),
                    clusterTotals[j],
                    clusterEntropies[j],
                    prefixCodes);

                if (distance < bestDistance)
                {
                    best = j;
                    bestDistance = distance;
                }
            }

            // An earlier cluster keeps its stored code, so only a new cluster takes the counts.
            clusterOf[i] = (byte)best;
            if (best < previousCount)
            {
                continue;
            }

            Span<uint> cluster = clusters.Slice(best * stride, stride);
            for (int k = 0; k < lengths[i]; k++)
            {
                cluster[k] += histogram[k];
            }

            clusterLengths[best] = Math.Max(clusterLengths[best], lengths[i]);
            clusterTotals[best] += totals[i];
            clusterEntropies[best] = GetEntropy(cluster[..clusterLengths[best]], clusterTotals[best]);
        }

        return clusterCount;
    }

    /// <summary>
    /// Gets the extra cost in bits when a stored code codes a histogram instead of the ideal code of the histogram: the code length of
    /// each count less the entropy of the histogram (the Kullback-Leibler divergence), as libjxl measures it.
    /// </summary>
    /// <param name="histogram">The used counts of the histogram.</param>
    /// <param name="entropy">The entropy of the histogram.</param>
    /// <param name="bits">
    /// The code length of each symbol in the stored code, with the length of <paramref name="histogram"/>. A symbol that the code cannot
    /// code has an infinite length.
    /// </param>
    /// <returns>The extra cost. It is infinite when the histogram uses a symbol that the code cannot code.</returns>
    private static float GetDivergence(ReadOnlySpan<uint> histogram, float entropy, ReadOnlySpan<float> bits)
    {
        // Lane k holds symbol i + k. A zero count adds nothing, also for an infinite length, so the lanes with a zero count add zero
        // instead of their product (0 * infinity is NaN). The counts fit in int, so the signed conversion is exact. The lane sums give
        // the scalar sum in another order.
        ref uint countBase = ref MemoryMarshal.GetReference(histogram);
        ref float bitBase = ref MemoryMarshal.GetReference(bits);
        float cost = 0F;
        int i = 0;
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<float> sum = Vector512<float>.Zero;
            nuint blockCount = (histogram.Length - i).Vector512Count<float>();
            for (nuint block = 0; block < blockCount; block++, i += Vector512<float>.Count)
            {
                Vector512<float> counts = Vector512.ConvertToSingle(Vector512.LoadUnsafe(ref countBase, (nuint)i).AsInt32());
                Vector512<float> product = counts * Vector512.LoadUnsafe(ref bitBase, (nuint)i);
                sum += Vector512.ConditionalSelect(Vector512.Equals(counts, Vector512<float>.Zero), Vector512<float>.Zero, product);
            }

            cost += Vector512.Sum(sum);
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<float> sum = Vector256<float>.Zero;
            nuint blockCount = (histogram.Length - i).Vector256Count<float>();
            for (nuint block = 0; block < blockCount; block++, i += Vector256<float>.Count)
            {
                Vector256<float> counts = Vector256.ConvertToSingle(Vector256.LoadUnsafe(ref countBase, (nuint)i).AsInt32());
                Vector256<float> product = counts * Vector256.LoadUnsafe(ref bitBase, (nuint)i);
                sum += Vector256.ConditionalSelect(Vector256.Equals(counts, Vector256<float>.Zero), Vector256<float>.Zero, product);
            }

            cost += Vector256.Sum(sum);
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<float> sum = Vector128<float>.Zero;
            nuint blockCount = (histogram.Length - i).Vector128Count<float>();
            for (nuint block = 0; block < blockCount; block++, i += Vector128<float>.Count)
            {
                Vector128<float> counts = Vector128.ConvertToSingle(Vector128.LoadUnsafe(ref countBase, (nuint)i).AsInt32());
                Vector128<float> product = counts * Vector128.LoadUnsafe(ref bitBase, (nuint)i);
                sum += Vector128.ConditionalSelect(Vector128.Equals(counts, Vector128<float>.Zero), Vector128<float>.Zero, product);
            }

            cost += Vector128.Sum(sum);
        }

        for (; i < histogram.Length; i++)
        {
            uint count = Unsafe.Add(ref countBase, (nuint)i);
            if (count != 0)
            {
                cost += count * Unsafe.Add(ref bitBase, (nuint)i);
            }
        }

        return cost - entropy;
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
        // The sum of -c * log2(c / t) is t * log2(t) less the sum of c * log2(c). The shared estimate of v * log2(v) gives both terms, as
        // the WebP lossless encoder computes its entropy. A zero count adds nothing, and one used symbol gives zero.
        // Lane k of a block compares count i + k with zero. Only the nonzero counts subtract their term, in lane order. A zero term
        // leaves the float sum unchanged, so the result is the same as the scalar sum over all counts. The estimate reads a table, which
        // has no lane form, so the terms stay scalar.
        float entropy = EntropyEstimates.FastSLog2(total);
        ref uint countBase = ref MemoryMarshal.GetReference(histogram);
        int i = 0;
        if (Vector512.IsHardwareAccelerated)
        {
            nuint blockCount = histogram.Length.Vector512Count<uint>();
            for (nuint block = 0; block < blockCount; block++, i += Vector512<uint>.Count)
            {
                ref uint counts = ref Unsafe.Add(ref countBase, (nuint)i);
                ulong nonzero = (~Vector512.Equals(Vector512.LoadUnsafe(ref counts), Vector512<uint>.Zero)).ExtractMostSignificantBits();
                entropy = SubtractCountTerms(entropy, ref counts, nonzero);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint blockCount = (histogram.Length - i).Vector256Count<uint>();
            for (nuint block = 0; block < blockCount; block++, i += Vector256<uint>.Count)
            {
                ref uint counts = ref Unsafe.Add(ref countBase, (nuint)i);
                uint nonzero = (~Vector256.Equals(Vector256.LoadUnsafe(ref counts), Vector256<uint>.Zero)).ExtractMostSignificantBits();
                entropy = SubtractCountTerms(entropy, ref counts, nonzero);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint blockCount = (histogram.Length - i).Vector128Count<uint>();
            for (nuint block = 0; block < blockCount; block++, i += Vector128<uint>.Count)
            {
                ref uint counts = ref Unsafe.Add(ref countBase, (nuint)i);
                uint nonzero = (~Vector128.Equals(Vector128.LoadUnsafe(ref counts), Vector128<uint>.Zero)).ExtractMostSignificantBits();
                entropy = SubtractCountTerms(entropy, ref counts, nonzero);
            }
        }

        for (; i < histogram.Length; i++)
        {
            entropy -= EntropyEstimates.FastSLog2(Unsafe.Add(ref countBase, (nuint)i));
        }

        return entropy;
    }

    /// <summary>
    /// Gets the cost in bits of the merge of two histograms, as libjxl measures it: the entropy of the merged histogram minus the
    /// entropies of the two histograms. For forced prefix codes, a code gives a symbol at least one bit when it has two or more symbols,
    /// so the merge costs at least one bit for each value of a histogram with one used symbol.
    /// </summary>
    /// <param name="a">The counts of the first histogram.</param>
    /// <param name="totalA">The total of the first histogram.</param>
    /// <param name="entropyA">The entropy of the first histogram.</param>
    /// <param name="b">The counts of the second histogram, with the length of <paramref name="a"/>.</param>
    /// <param name="totalB">The total of the second histogram.</param>
    /// <param name="entropyB">The entropy of the second histogram.</param>
    /// <param name="prefixCodes">Whether the stream always uses prefix codes. Only then the method counts the used symbols.</param>
    /// <returns>The merge cost.</returns>
    private static float GetClusterDistance(
        ReadOnlySpan<uint> a,
        uint totalA,
        float entropyA,
        ReadOnlySpan<uint> b,
        uint totalB,
        float entropyB,
        bool prefixCodes)
    {
        if (totalA == 0 || totalB == 0)
        {
            return 0F;
        }

        // Lane k of a block holds the merged count of symbol k + k0. The nonzero mask of the sums selects the terms of the merged
        // entropy, which subtract in lane order, as GetEntropy describes. The masks of the two histograms count their used symbols, and
        // the mask of the sums counts the used symbols of the merge. The sums go to a stack block, so the scalar terms read them back.
        uint total = totalA + totalB;
        float entropy = EntropyEstimates.FastSLog2(total);
        int symbolsA = 0;
        int symbolsB = 0;
        int symbols = 0;
        ref uint aBase = ref MemoryMarshal.GetReference(a);
        ref uint bBase = ref MemoryMarshal.GetReference(b);
        InlineArray16<uint> sumStorage = default;
        ref uint sums = ref Unsafe.As<InlineArray16<uint>, uint>(ref sumStorage);
        int k = 0;
        if (Vector512.IsHardwareAccelerated)
        {
            nuint blockCount = a.Length.Vector512Count<uint>();
            for (nuint block = 0; block < blockCount; block++, k += Vector512<uint>.Count)
            {
                Vector512<uint> countA = Vector512.LoadUnsafe(ref aBase, (nuint)k);
                Vector512<uint> countB = Vector512.LoadUnsafe(ref bBase, (nuint)k);
                Vector512<uint> sum = countA + countB;
                ulong nonzero = (~Vector512.Equals(sum, Vector512<uint>.Zero)).ExtractMostSignificantBits();
                if (prefixCodes)
                {
                    symbols += BitOperations.PopCount(nonzero);
                    symbolsA += BitOperations.PopCount((~Vector512.Equals(countA, Vector512<uint>.Zero)).ExtractMostSignificantBits());
                    symbolsB += BitOperations.PopCount((~Vector512.Equals(countB, Vector512<uint>.Zero)).ExtractMostSignificantBits());
                }

                sum.StoreUnsafe(ref sums);
                entropy = SubtractCountTerms(entropy, ref sums, nonzero);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint blockCount = (a.Length - k).Vector256Count<uint>();
            for (nuint block = 0; block < blockCount; block++, k += Vector256<uint>.Count)
            {
                Vector256<uint> countA = Vector256.LoadUnsafe(ref aBase, (nuint)k);
                Vector256<uint> countB = Vector256.LoadUnsafe(ref bBase, (nuint)k);
                Vector256<uint> sum = countA + countB;
                uint nonzero = (~Vector256.Equals(sum, Vector256<uint>.Zero)).ExtractMostSignificantBits();
                if (prefixCodes)
                {
                    symbols += BitOperations.PopCount(nonzero);
                    symbolsA += BitOperations.PopCount((~Vector256.Equals(countA, Vector256<uint>.Zero)).ExtractMostSignificantBits());
                    symbolsB += BitOperations.PopCount((~Vector256.Equals(countB, Vector256<uint>.Zero)).ExtractMostSignificantBits());
                }

                sum.StoreUnsafe(ref sums);
                entropy = SubtractCountTerms(entropy, ref sums, nonzero);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint blockCount = (a.Length - k).Vector128Count<uint>();
            for (nuint block = 0; block < blockCount; block++, k += Vector128<uint>.Count)
            {
                Vector128<uint> countA = Vector128.LoadUnsafe(ref aBase, (nuint)k);
                Vector128<uint> countB = Vector128.LoadUnsafe(ref bBase, (nuint)k);
                Vector128<uint> sum = countA + countB;
                uint nonzero = (~Vector128.Equals(sum, Vector128<uint>.Zero)).ExtractMostSignificantBits();
                if (prefixCodes)
                {
                    symbols += BitOperations.PopCount(nonzero);
                    symbolsA += BitOperations.PopCount((~Vector128.Equals(countA, Vector128<uint>.Zero)).ExtractMostSignificantBits());
                    symbolsB += BitOperations.PopCount((~Vector128.Equals(countB, Vector128<uint>.Zero)).ExtractMostSignificantBits());
                }

                sum.StoreUnsafe(ref sums);
                entropy = SubtractCountTerms(entropy, ref sums, nonzero);
            }
        }

        for (; k < a.Length; k++)
        {
            uint countA = Unsafe.Add(ref aBase, (nuint)k);
            uint countB = Unsafe.Add(ref bBase, (nuint)k);
            uint count = countA + countB;
            if (count == 0)
            {
                continue;
            }

            if (prefixCodes)
            {
                symbols++;
                symbolsA += countA != 0 ? 1 : 0;
                symbolsB += countB != 0 ? 1 : 0;
            }

            entropy -= EntropyEstimates.FastSLog2(count);
        }

        float distance = entropy - entropyA - entropyB;
        if (!prefixCodes || symbols <= 1)
        {
            return distance;
        }

        float single = (symbolsA <= 1 ? totalA : 0F) + (symbolsB <= 1 ? totalB : 0F);
        return Math.Max(distance, single);
    }

    /// <summary>
    /// Subtracts the estimate of count * log2(count) of the counts of one block that a lane mask selects, in lane order.
    /// </summary>
    /// <param name="entropy">The entropy sum.</param>
    /// <param name="counts">The first count of the block.</param>
    /// <param name="mask">Bit k is set when count k of the block is a term.</param>
    /// <returns>The entropy sum less the selected terms.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float SubtractCountTerms(float entropy, ref uint counts, ulong mask)
    {
        for (; mask != 0; mask &= mask - 1)
        {
            entropy -= EntropyEstimates.FastSLog2(Unsafe.Add(ref counts, (nuint)BitOperations.TrailingZeroCount(mask)));
        }

        return entropy;
    }

    /// <summary>
    /// Writes a context map in the smallest of its forms, as libjxl selects it: the simple form with fixed-width entries when the entries
    /// need fewer than 4 bits, or an entropy-coded stream of the entries, with or without the move-to-front transform.
    /// </summary>
    /// <param name="contextMap">The cluster of each context, dense from zero.</param>
    /// <param name="clusterCount">The number of clusters.</param>
    /// <param name="scratch">The entropy scratch of the caller. It gives the scratch of the streams of the entropy-coded forms.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteContextMap(ReadOnlySpan<byte> contextMap, int clusterCount, EntropyScratch scratch, Span<byte> output)
    {
        if (clusterCount == 1)
        {
            this.WriteBits(1, 1, output); // Simple context map.
            this.WriteBits(2, 0, output); // Zero bits for each entry: every context uses cluster 0.
            return;
        }

        // The plain entries, then their move-to-front ranks: the rank of each cluster in the list of the clusters by last use. Each form
        // is the one stream of its own token row: the plain entries use the value row and the ranks use the context row of the token rows
        // of the context map scratch. The streams of the entries use that scratch, so they do not change the buffers of the caller. A
        // context map with more than one cluster has at least two entries.
        EntropyScratch streamScratch = scratch.GetContextMapScratch();
        streamScratch.GetTokenRows(contextMap.Length, out Buffer2D<uint> plainBuffer, out Buffer2D<uint> movedBuffer);
        Span<uint> plain = plainBuffer.DangerousGetRowSpan(0)[..contextMap.Length];
        Span<uint> moved = movedBuffer.DangerousGetRowSpan(0)[..contextMap.Length];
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

        this.WriteContextMapStream(plainBuffer, contextMap.Length, false, streamScratch, output);
        long plainBits = this.GetWrittenBits(position, pendingBits);
        this.RestoreBits(position, bits, pendingBits);

        this.WriteContextMapStream(movedBuffer, contextMap.Length, true, streamScratch, output);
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
        this.WriteContextMapStream(useMoveToFront ? movedBuffer : plainBuffer, contextMap.Length, useMoveToFront, streamScratch, output);
    }

    /// <summary>
    /// Writes the entropy-coded form of a context map: the form bit, the move-to-front bit, and the entries as a stream with one context.
    /// </summary>
    /// <param name="entries">The entries at the start of row 0, plain or as move-to-front ranks.</param>
    /// <param name="length">The number of entries.</param>
    /// <param name="moveToFront">Whether the entries are move-to-front ranks.</param>
    /// <param name="scratch">The entropy scratch of the context map streams.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteContextMapStream(Buffer2D<uint> entries, int length, bool moveToFront, EntropyScratch scratch, Span<byte> output)
    {
        this.WriteBits(1, 0, output); // Entropy-coded context map.
        this.WriteBits(1, moveToFront ? 1U : 0U, output);

        // The entries have one context and no row width. A context map of 2 or fewer entries cannot have copies.
        JxlEntropyOptions options = JxlEntropyOptions.ForContextMap(length);
        this.WriteSampleStream(options, entries, null, length, 1, 0, output, scratch);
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
