// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.InteropServices;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;

/// <summary>
/// Normalizes a symbol histogram to the 4096 ANS probability units and gives the fields of its stored distribution.
/// </summary>
/// <remarks>
/// The distribution format is the ANS distribution of ISO/IEC 18181-1 (JPEG XL core coding system), as <see cref="JxlAnsDecoder"/>
/// reads it. The normalization follows libjxl: a flat distribution, a one- or two-symbol distribution, or the general form with a
/// precision shift. The general form rounds the counts to the values that the shift can store, then moves probability between the
/// symbols while the entropy gain is positive. The method selects the form and the shift with the smallest cost. The strategy gives the
/// shifts that it tries, as in libjxl: 0, 6 and 12 for <see cref="JxlAnsHistogramStrategy.Fast"/>, the even shifts from 0 to 12 for
/// <see cref="JxlAnsHistogramStrategy.Approximate"/>, and all shifts from 0 to 11 for <see cref="JxlAnsHistogramStrategy.Precise"/>.
/// </remarks>
internal static class JxlAnsHistogram
{
    /// <summary>
    /// The largest number of fields of a stored distribution: the form fields, then for each of at most 256 symbols a frequency code,
    /// a repeat marker with its 3 count fields, and the precision bits.
    /// </summary>
    public const int MaximumFieldCount = 16 + (256 * 6);

    /// <summary>
    /// The number of scratch entries of <see cref="Normalize"/>: two frequency candidates, three entries for each adjustable symbol, and
    /// the repeat runs and the frequency codes of the stored form, 256 each.
    /// </summary>
    public const int ScratchLength = 7 * 256;

    /// <summary>
    /// The largest number of symbols that the one- or two-symbol form stores.
    /// </summary>
    private const int MaximumSmallSymbols = 2;

    /// <summary>
    /// The shortest run of equal frequencies after a frequency that the general form stores as a repeat.
    /// </summary>
    private const int MinimumRepeat = 5;

    /// <summary>
    /// The frequency code of a repeat.
    /// </summary>
    private const int RepeatCode = JxlAnsDecoder.ProbabilityBits + 1;

    /// <summary>
    /// Gets the code lengths of the fixed prefix code of the frequency codes 0 to 13.
    /// </summary>
    private static ReadOnlySpan<byte> FrequencyCodeLengths => [5, 4, 4, 4, 4, 4, 3, 3, 3, 3, 3, 6, 7, 7];

    /// <summary>
    /// Gets the codes of the fixed prefix code of the frequency codes 0 to 13, least-significant bit first.
    /// </summary>
    private static ReadOnlySpan<byte> FrequencyCodes => [17, 11, 15, 3, 9, 7, 4, 2, 5, 6, 0, 33, 1, 65];

    /// <summary>
    /// Normalizes a histogram and writes the fields of its stored distribution.
    /// </summary>
    /// <param name="histogram">The symbol counts. The last used symbol is at most 255.</param>
    /// <param name="strategy">The strategy that gives the precision shifts to try.</param>
    /// <param name="frequencies">
    /// Receives the normalized frequency of each symbol. They add up to 4096. The length is the ANS table length, larger than the last
    /// used symbol. The symbols after the alphabet get frequency 0.
    /// </param>
    /// <param name="fields">
    /// Receives the stored distribution as fields: the value in the high bits and the bit count in the low 8 bits. The length is
    /// <see cref="MaximumFieldCount"/>.
    /// </param>
    /// <param name="scratch">Scratch for the general form, with <see cref="ScratchLength"/> entries.</param>
    /// <returns>The number of fields.</returns>
    public static int Normalize(ReadOnlySpan<uint> histogram, JxlAnsHistogramStrategy strategy, Span<int> frequencies, Span<ulong> fields, Span<int> scratch)
    {
        histogram = histogram[..(histogram.LastIndexOfAnyExcept(0U) + 1)];
        frequencies.Clear();
        InlineArray2<int> symbolStorage = default;
        Span<int> symbols = symbolStorage;
        int symbolCount = CountSymbols(histogram, symbols, out ulong total);
        if (symbolCount <= 1)
        {
            // One symbol, or symbol 0 of an empty histogram, gets the full probability in the one-symbol form.
            frequencies[symbols[0]] = JxlAnsDecoder.ProbabilityTotal;
            return WriteSmall(symbols[..1], frequencies, fields);
        }

        // The cost search used the fields as scratch. Write the selected form last.
        Search(histogram, total, symbols, symbolCount, strategy, fields, scratch, out int method, out int omitted);
        scratch[..histogram.Length].CopyTo(frequencies);
        if (method != 0 && symbolCount <= MaximumSmallSymbols)
        {
            return WriteSmall(symbols, frequencies, fields);
        }

        return WriteFields(method, frequencies[..histogram.Length], omitted, fields, scratch.Slice(5 * 256, 2 * 256));
    }

    /// <summary>
    /// Gets the estimated number of bits of a histogram with ANS: the bits of the stored distribution plus the bits of the symbols, for
    /// the normalization of <see cref="JxlAnsHistogramStrategy.Fast"/> with the smallest cost. The clustering and the hybrid integer
    /// search compare histograms with this cost, as libjxl does.
    /// </summary>
    /// <param name="histogram">The symbol counts. The last used symbol is at most 255.</param>
    /// <param name="fields">Scratch for the fields, with <see cref="MaximumFieldCount"/> entries.</param>
    /// <param name="scratch">Scratch for the general form, with <see cref="ScratchLength"/> entries.</param>
    /// <returns>The estimated number of bits.</returns>
    public static float GetPopulationCost(ReadOnlySpan<uint> histogram, Span<ulong> fields, Span<int> scratch)
    {
        histogram = histogram[..(histogram.LastIndexOfAnyExcept(0U) + 1)];
        InlineArray2<int> symbolStorage = default;
        Span<int> symbols = symbolStorage;
        int symbolCount = CountSymbols(histogram, symbols, out ulong total);
        if (symbolCount <= 1)
        {
            // The one-symbol form stores the symbol and no symbol bits. An empty histogram stores symbol 0 in this form.
            return GetFieldBits(1, default, 0, symbols[..1], 1, fields, default);
        }

        return Search(histogram, total, symbols, symbolCount, JxlAnsHistogramStrategy.Fast, fields, scratch, out _, out _);
    }

    /// <summary>
    /// Gets the used symbols of a histogram and the sum of its counts.
    /// </summary>
    /// <param name="histogram">The counts of the alphabet.</param>
    /// <param name="symbols">Receives the first two used symbols. Entries without a used symbol stay 0.</param>
    /// <param name="total">The sum of the counts.</param>
    /// <returns>The number of used symbols.</returns>
    private static int CountSymbols(ReadOnlySpan<uint> histogram, Span<int> symbols, out ulong total)
    {
        total = 0;
        int symbolCount = 0;
        for (int i = 0; i < histogram.Length; i++)
        {
            total += histogram[i];
            if (histogram[i] != 0)
            {
                if (symbolCount < MaximumSmallSymbols)
                {
                    symbols[symbolCount] = i;
                }

                symbolCount++;
            }
        }

        return symbolCount;
    }

    /// <summary>
    /// Finds the stored form with the smallest cost for a histogram with two or more used symbols: the flat form, or the normalization
    /// of each precision shift of the strategy in the one- or two-symbol form or the general form.
    /// </summary>
    /// <param name="histogram">The counts of the alphabet. The last count is not 0.</param>
    /// <param name="total">The sum of the counts.</param>
    /// <param name="symbols">The first two used symbols.</param>
    /// <param name="symbolCount">The number of used symbols, at least 2.</param>
    /// <param name="strategy">The strategy that gives the precision shifts to try.</param>
    /// <param name="fields">Scratch for the fields, with <see cref="MaximumFieldCount"/> entries.</param>
    /// <param name="scratch">
    /// Scratch for the general form, with <see cref="ScratchLength"/> entries. Receives the frequencies of the selected form in the
    /// first entries, one for each symbol of the alphabet.
    /// </param>
    /// <param name="method">Receives the selected form: 0 for flat, else the precision shift plus one.</param>
    /// <param name="omitted">Receives the symbol whose frequency the general form does not store.</param>
    /// <returns>The cost of the selected form: the bits of its fields plus the estimated bits of the symbols.</returns>
    private static float Search(
        ReadOnlySpan<uint> histogram,
        ulong total,
        ReadOnlySpan<int> symbols,
        int symbolCount,
        JxlAnsHistogramStrategy strategy,
        Span<ulong> fields,
        Span<int> scratch,
        out int method,
        out int omitted)
    {
        // The flat form gives each symbol of the alphabet the same frequency. The first symbols get one more unit of the remainder.
        int alphabetSize = histogram.Length;
        Span<int> best = scratch[..alphabetSize];
        Span<int> candidate = scratch.Slice(256, alphabetSize);
        Span<int> bins = scratch.Slice(512, 3 * 256);
        Span<int> forms = scratch.Slice(5 * 256, 2 * 256);
        int quotient = JxlAnsDecoder.ProbabilityTotal / alphabetSize;
        int remainder = JxlAnsDecoder.ProbabilityTotal % alphabetSize;
        best[..remainder].Fill(quotient + 1);
        best[remainder..].Fill(quotient);
        method = 0;
        omitted = 0;
        Tables tables = Tables.Instance;
        float bestCost = GetFieldBits(0, best, 0, symbols, symbolCount, fields, forms) + GetFlatDataBits(total, alphabetSize, tables);

        // The fast strategy tries the shifts 0, 6 and 12, the approximate strategy the even shifts from 0 to 12, and the precise
        // strategy all shifts from 0 to 11. The shifts 11 and 12 store the same counts, so they give the same method.
        int shiftStep = strategy == JxlAnsHistogramStrategy.Fast ? JxlAnsDecoder.ProbabilityBits / 2 : strategy == JxlAnsHistogramStrategy.Approximate ? 2 : 1;
        int lastShift = strategy == JxlAnsHistogramStrategy.Precise ? JxlAnsDecoder.ProbabilityBits - 1 : JxlAnsDecoder.ProbabilityBits;
        for (int shift = 0; shift <= lastShift; shift += shiftStep)
        {
            int shiftMethod = Math.Min(shift, JxlAnsDecoder.ProbabilityBits - 1) + 1;
            if (!Rebalance(histogram, total, shiftMethod - 1, candidate, tables, bins, out int shiftOmitted))
            {
                continue;
            }

            float cost = GetFieldBits(shiftMethod, candidate, shiftOmitted, symbols, symbolCount, fields, forms)
                + GetDataBits(histogram, total, candidate, tables);

            if (cost < bestCost)
            {
                bestCost = cost;
                method = shiftMethod;
                omitted = shiftOmitted;
                candidate.CopyTo(best);
            }
        }

        return bestCost;
    }

    /// <summary>
    /// Gets the number of bits of the stored distribution, without the fields.
    /// </summary>
    /// <param name="method">The form: 0 for flat, else the precision shift plus one.</param>
    /// <param name="frequencies">The normalized frequencies of the alphabet.</param>
    /// <param name="omitted">The symbol whose frequency the general form does not store.</param>
    /// <param name="symbols">The first used symbols, for the one- or two-symbol form.</param>
    /// <param name="symbolCount">The number of used symbols.</param>
    /// <param name="fields">Scratch for the fields.</param>
    /// <param name="scratch">Scratch for the general form, with 2 * 256 entries.</param>
    /// <returns>The number of bits.</returns>
    private static int GetFieldBits(
        int method,
        ReadOnlySpan<int> frequencies,
        int omitted,
        ReadOnlySpan<int> symbols,
        int symbolCount,
        Span<ulong> fields,
        Span<int> scratch)
    {
        int count = method != 0 && symbolCount <= MaximumSmallSymbols
            ? WriteSmall(symbols, frequencies, fields)
            : WriteFields(method, frequencies, omitted, fields, scratch);

        int bits = 0;
        foreach (ulong field in fields[..count])
        {
            bits += (int)(field & 255);
        }

        return bits;
    }

    /// <summary>
    /// Writes the fields of the one- or two-symbol form.
    /// </summary>
    /// <param name="symbols">The used symbols.</param>
    /// <param name="frequencies">The frequencies. The first symbol has the stored frequency, and the second symbol has the rest.</param>
    /// <param name="fields">Receives the fields.</param>
    /// <returns>The number of fields.</returns>
    private static int WriteSmall(ReadOnlySpan<int> symbols, ReadOnlySpan<int> frequencies, Span<ulong> fields)
    {
        int count = 0;
        fields[count++] = Field(1, 1); // The one- or two-symbol form.
        fields[count++] = Field((uint)(symbols.Length - 1), 1);
        foreach (int symbol in symbols)
        {
            count = AddVarUInt8(symbol, fields, count);
        }

        if (symbols.Length == 2)
        {
            fields[count++] = Field((uint)frequencies[symbols[0]], JxlAnsDecoder.ProbabilityBits);
        }

        return count;
    }

    /// <summary>
    /// Writes the fields of the flat form or the general form.
    /// </summary>
    /// <param name="method">The form: 0 for flat, else the precision shift plus one.</param>
    /// <param name="frequencies">The normalized frequencies of the alphabet.</param>
    /// <param name="omitted">The symbol whose frequency the general form does not store.</param>
    /// <param name="fields">Receives the fields.</param>
    /// <param name="scratch">Scratch for the repeat runs and the frequency codes, with 2 * 256 entries.</param>
    /// <returns>The number of fields.</returns>
    private static int WriteFields(int method, ReadOnlySpan<int> frequencies, int omitted, Span<ulong> fields, Span<int> scratch)
    {
        int alphabetSize = frequencies.Length;
        int count = 0;
        fields[count++] = Field(0, 1); // Not the one- or two-symbol form.
        if (method == 0)
        {
            fields[count++] = Field(1, 1); // The flat form.
            return AddVarUInt8(alphabetSize - 1, fields, count);
        }

        fields[count++] = Field(0, 1); // The general form.

        // The precision shift is method - 1, with a unary bit count of at most 3, then the bits below the leading one of the method.
        int log = BitOperations.Log2((uint)method);
        fields[count++] = Field((1U << log) - 1, log);
        if (log != 3)
        {
            fields[count++] = Field(0, 1);
        }

        fields[count++] = Field((uint)(method & ((1 << log) - 1)), log);
        count = AddVarUInt8(alphabetSize - 3, fields, count);

        // The run of equal frequencies that starts at each symbol. A run does not contain the omitted symbol or the symbol after it,
        // because the decoder gives the omitted symbol no stored frequency.
        // Only the first symbol of a run gets its length. The loops below read the other entries as 0.
        Span<int> same = scratch[..256];
        same.Clear();
        int last = 0;
        for (int i = 1; i <= alphabetSize; i++)
        {
            if (i == alphabetSize || i == omitted || i == omitted + 1 || frequencies[i] != frequencies[last])
            {
                same[last] = i - last;
                last = i;
            }
        }

        // The frequency code of a symbol is the bit width of its frequency. The omitted symbol gets the first largest code, so the
        // decoder finds it.
        Span<int> widths = scratch.Slice(256, 256);
        widths.Clear();
        int omittedWidth = 10;
        for (int i = 0; i < alphabetSize; i++)
        {
            if (i != omitted && frequencies[i] > 0)
            {
                widths[i] = BitOperations.Log2((uint)frequencies[i]) + 1;
                omittedWidth = Math.Max(omittedWidth, widths[i] + (i < omitted ? 1 : 0));
            }
        }

        widths[omitted] = omittedWidth;
        ReadOnlySpan<byte> codeLengths = FrequencyCodeLengths;
        ReadOnlySpan<byte> codes = FrequencyCodes;
        for (int i = 0; i < alphabetSize; i++)
        {
            fields[count++] = Field(codes[widths[i]], codeLengths[widths[i]]);
            if (same[i] >= MinimumRepeat)
            {
                fields[count++] = Field(codes[RepeatCode], codeLengths[RepeatCode]);
                count = AddVarUInt8(same[i] - MinimumRepeat, fields, count);
                i += same[i] - 1;
            }
        }

        // The precision bits of each stored frequency above 1, below its leading one.
        int shift = method - 1;
        if (shift != 0)
        {
            for (int i = 0; i < alphabetSize; i++)
            {
                if (widths[i] > 1 && i != omitted)
                {
                    int precision = GetPrecision(widths[i] - 1, shift);
                    int dropped = widths[i] - 1 - precision;
                    fields[count++] = Field((uint)((frequencies[i] >> dropped) - (1 << precision)), precision);
                }

                if (same[i] >= MinimumRepeat)
                {
                    i += same[i] - 1;
                }
            }
        }

        return count;
    }

    /// <summary>
    /// Rounds the counts to the frequencies that a precision shift can store, then moves probability between the symbols while the
    /// entropy gain is positive, as libjxl does. The symbol with the largest count gets the rest of the 4096 units.
    /// </summary>
    /// <param name="histogram">The counts of the alphabet.</param>
    /// <param name="total">The sum of the counts.</param>
    /// <param name="shift">The precision shift, from 0 to 11.</param>
    /// <param name="frequencies">Receives the frequencies of the alphabet.</param>
    /// <param name="tables">The tables of the stored frequencies.</param>
    /// <param name="scratch">Scratch for the adjustable symbols, with 3 * 256 entries.</param>
    /// <param name="omitted">Receives the symbol with the rest of the units. The general form does not store it.</param>
    /// <returns><see langword="true"/> when the rest is positive.</returns>
    private static bool Rebalance(
        ReadOnlySpan<uint> histogram,
        ulong total,
        int shift,
        Span<int> frequencies,
        Tables tables,
        Span<int> scratch,
        out int omitted)
    {
        const int tableSize = JxlAnsDecoder.ProbabilityTotal;
        ReadOnlySpan<Allowed> allowed = tables.Allowed.AsSpan(shift * tableSize, tableSize);
        ReadOnlySpan<ushort> allowedIndex = tables.AllowedIndex.AsSpan(shift * tableSize, tableSize);
        ReadOnlySpan<uint> lg2 = tables.Lg2;

        // Each adjustable symbol keeps its count, its index in the stored frequencies and its position. The stored frequencies are in
        // decreasing order, so a smaller index is a larger frequency.
        Span<uint> binFrequencies = MemoryMarshal.Cast<int, uint>(scratch[..256]);
        Span<int> binIndexes = scratch.Slice(256, 256);
        Span<int> binSymbols = scratch.Slice(512, 256);
        int binCount = 0;

        double norm = (double)tableSize / total;
        int remainderPosition = 0;
        uint maximumFrequency = 0;
        int rest = tableSize;
        for (int n = 0; n < histogram.Length; n++)
        {
            uint frequency = histogram[n];
            if (frequency > maximumFrequency)
            {
                remainderPosition = n;
                maximumFrequency = frequency;
            }

            double target = frequency * norm;
            int value = Math.Max((int)Math.Round(target, MidpointRounding.AwayFromZero), frequency > 0 ? 1 : 0);
            value = Math.Min(value, tableSize - 1);
            int step = 1 << GetSmallestIncrementLog(value, shift);
            value &= ~(step - 1);
            frequencies[n] = value;
            rest -= value;
            if (target > 1.0)
            {
                binFrequencies[binCount] = frequency;
                binIndexes[binCount] = allowedIndex[value];
                binSymbols[binCount++] = n;
            }
        }

        // The symbol with the largest count balances the total. It is not adjustable.
        int remainderBin = binSymbols[..binCount].IndexOf(remainderPosition);
        binFrequencies[(remainderBin + 1)..binCount].CopyTo(binFrequencies[remainderBin..]);
        binIndexes[(remainderBin + 1)..binCount].CopyTo(binIndexes[remainderBin..]);
        binSymbols[(remainderBin + 1)..binCount].CopyTo(binSymbols[remainderBin..]);
        binCount--;
        rest += frequencies[remainderPosition];

        if (binCount != 0)
        {
            // The entropy change of one step of each step size in the balancing symbol.
            InlineArray12<long> increaseStorage = default;
            InlineArray12<long> decreaseStorage = default;
            Span<long> balanceIncrease = increaseStorage;
            Span<long> balanceDecrease = decreaseStorage;
            int maximumLog = allowed[1].StepLog;
            while (true)
            {
                for (int log = 0; log <= maximumLog; log++)
                {
                    int delta = 1 << log;
                    if (rest >= tableSize)
                    {
                        // Pull a large rest into range: permit all increase steps, forbid all decrease steps.
                        balanceIncrease[log] = 0;
                        balanceDecrease[log] = 0;
                    }
                    else if (rest > 1)
                    {
                        balanceIncrease[log] = rest > delta ? maximumFrequency * (long)(lg2[rest] - lg2[rest - delta]) : long.MaxValue;
                        balanceDecrease[log] = rest + delta < tableSize ? maximumFrequency * (long)(lg2[rest + delta] - lg2[rest]) : 0;
                    }
                    else
                    {
                        // Pull a zero or negative rest into range: forbid all increase steps, permit all decrease steps.
                        balanceIncrease[log] = long.MaxValue;
                        balanceDecrease[log] = long.MaxValue;
                    }
                }

                // The increase step with the largest entropy gain for each unit, the first of equal gains. The gain of a step is the
                // entropy gain of the adjustable symbol less the loss of the balancing symbol.
                int bestIncrease = 0;
                long bestIncreaseGain = GetGain(binFrequencies[0], allowed[binIndexes[0]], balanceIncrease);
                for (int b = 1; b < binCount; b++)
                {
                    long gain = GetGain(binFrequencies[b], allowed[binIndexes[b]], balanceIncrease);
                    if ((bestIncreaseGain >> allowed[binIndexes[bestIncrease]].StepLog) < (gain >> allowed[binIndexes[b]].StepLog))
                    {
                        bestIncrease = b;
                        bestIncreaseGain = gain;
                    }
                }

                if (bestIncreaseGain > 0)
                {
                    rest -= 1 << allowed[binIndexes[bestIncrease]--].StepLog;
                    continue;
                }

                // The decrease step with the smallest entropy loss for each unit, the first of equal losses. The change of a step is the
                // entropy change of the adjustable symbol less the gain of the balancing symbol.
                int bestDecrease = 0;
                long bestDecreaseGain = GetGain(binFrequencies[0], allowed[binIndexes[0] + 1], balanceDecrease);
                for (int b = 1; b < binCount; b++)
                {
                    long gain = GetGain(binFrequencies[b], allowed[binIndexes[b] + 1], balanceDecrease);
                    if ((gain >> allowed[binIndexes[b] + 1].StepLog) < (bestDecreaseGain >> allowed[binIndexes[bestDecrease] + 1].StepLog))
                    {
                        bestDecrease = b;
                        bestDecreaseGain = gain;
                    }
                }

                if (bestDecreaseGain >= 0)
                {
                    break;
                }

                rest += 1 << allowed[++binIndexes[bestDecrease]].StepLog;
            }

            for (int b = 0; b < binCount; b++)
            {
                frequencies[binSymbols[b]] = allowed[binIndexes[b]].Count;
            }

            // The balancing symbol needs room to grow its bit width. Else the first symbol with a 12-bit frequency balances instead.
            for (int n = 0; n < remainderPosition; n++)
            {
                if (frequencies[n] >= tableSize / 2)
                {
                    frequencies[remainderPosition] = frequencies[n];
                    remainderPosition = n;
                    break;
                }
            }
        }

        frequencies[remainderPosition] = rest;
        omitted = remainderPosition;
        return rest > 0;
    }

    /// <summary>
    /// Gets the entropy change of one step of an adjustable symbol, less the change of the balancing symbol for the same step size.
    /// </summary>
    /// <param name="frequency">The count of the adjustable symbol.</param>
    /// <param name="step">The stored frequency that gives the step: its size and its logarithm ratio.</param>
    /// <param name="balance">The change of the balancing symbol for each step size.</param>
    /// <returns>The fixed-point entropy change.</returns>
    private static long GetGain(uint frequency, Allowed step, ReadOnlySpan<long> balance)
        => (frequency * (long)step.DeltaLg2) - balance[step.StepLog];

    /// <summary>
    /// Gets the estimated number of bits of the values with normalized frequencies: the sum of -count * log2(frequency / 4096).
    /// </summary>
    /// <param name="histogram">The counts of the alphabet.</param>
    /// <param name="total">The sum of the counts.</param>
    /// <param name="frequencies">The normalized frequencies of the alphabet.</param>
    /// <param name="tables">The fixed-point logarithm table.</param>
    /// <returns>The number of bits.</returns>
    private static float GetDataBits(ReadOnlySpan<uint> histogram, ulong total, ReadOnlySpan<int> frequencies, Tables tables)
    {
        long sum = 0;
        for (int i = 0; i < histogram.Length; i++)
        {
            sum += histogram[i] * (long)tables.Lg2[frequencies[i]];
        }

        // The integer sum converts to float, then the scale by 2^-31 is exact. That gives the same rounding as libjxl.
        return (total - MathF.ScaleB(sum, -31)) * JxlAnsDecoder.ProbabilityBits;
    }

    /// <summary>
    /// Gets the estimated number of bits of the values with the flat distribution: total * log2(alphabet size).
    /// </summary>
    /// <param name="total">The sum of the counts.</param>
    /// <param name="alphabetSize">The alphabet size.</param>
    /// <param name="tables">The fixed-point logarithm table.</param>
    /// <returns>The number of bits.</returns>
    private static float GetFlatDataBits(ulong total, int alphabetSize, Tables tables)
    {
        // The product is an integer in 64 bits, as in libjxl. It converts to float once, and the scale by 2^-31 is exact.
        return MathF.ScaleB(total * ((ulong)tables.Lg2[alphabetSize] * JxlAnsDecoder.ProbabilityBits), -31);
    }

    /// <summary>
    /// Gets the number of precision bits that a frequency with a leading-one position stores at a precision shift.
    /// </summary>
    /// <param name="log">The position of the leading one of the frequency.</param>
    /// <param name="shift">The precision shift.</param>
    /// <returns>The number of precision bits.</returns>
    private static int GetPrecision(int log, int shift) => Math.Clamp(shift - ((JxlAnsDecoder.ProbabilityBits - log) >> 1), 0, log);

    /// <summary>
    /// Gets the base-2 logarithm of the step between the stored frequencies near a frequency at a precision shift.
    /// </summary>
    /// <param name="count">The frequency.</param>
    /// <param name="shift">The precision shift.</param>
    /// <returns>The logarithm of the step.</returns>
    private static int GetSmallestIncrementLog(int count, int shift)
    {
        if (count == 0)
        {
            return 0;
        }

        int log = BitOperations.Log2((uint)count);
        return log - GetPrecision(log, shift);
    }

    /// <summary>
    /// Adds the fields of a value from 0 to 255 in the variable-length 8-bit format: 0 as one bit, else one bit, 3 bits of the
    /// exponent and the bits below the leading one.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="fields">The fields.</param>
    /// <param name="count">The number of fields before the value.</param>
    /// <returns>The number of fields after the value.</returns>
    private static int AddVarUInt8(int value, Span<ulong> fields, int count)
    {
        if (value == 0)
        {
            fields[count++] = Field(0, 1);
            return count;
        }

        int log = BitOperations.Log2((uint)value);
        fields[count++] = Field(1, 1);
        fields[count++] = Field((uint)log, 3);
        fields[count++] = Field((uint)(value - (1 << log)), log);
        return count;
    }

    /// <summary>
    /// Packs one field: the value in the high bits and the bit count in the low 8 bits.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="bitCount">The bit count, at most 32.</param>
    /// <returns>The packed field.</returns>
    private static ulong Field(uint value, int bitCount) => ((ulong)value << 8) | (uint)bitCount;

    /// <summary>
    /// One stored frequency of a precision shift: the frequency, the base-2 logarithm of the step to the next larger stored frequency,
    /// and the fixed-point logarithm of their ratio.
    /// </summary>
    private struct Allowed
    {
        /// <summary>
        /// The frequency.
        /// </summary>
        public ushort Count;

        /// <summary>
        /// The base-2 logarithm of the step to the next larger stored frequency.
        /// </summary>
        public ushort StepLog;

        /// <summary>
        /// The logarithm of the ratio of the next larger stored frequency to this frequency, as 2^31 * log2(ratio) / 12.
        /// </summary>
        public int DeltaLg2;
    }

    /// <summary>
    /// Holds the fixed tables of the normalization. The tables are built when an encoder first uses ANS.
    /// </summary>
    private sealed class Tables
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="Tables"/> class.
        /// </summary>
        private Tables()
        {
            const int tableSize = JxlAnsDecoder.ProbabilityTotal;
            this.Lg2 = new uint[tableSize + 1];
            for (int i = 1; i < this.Lg2.Length; i++)
            {
                this.Lg2[i] = (uint)Math.Round(Math.ScaleB(Math.Log2(i) / JxlAnsDecoder.ProbabilityBits, 31), MidpointRounding.AwayFromZero);
            }

            // For each shift, the stored frequencies in decreasing order, and the index of each stored frequency.
            this.Allowed = new Allowed[JxlAnsDecoder.ProbabilityBits * tableSize];
            this.AllowedIndex = new ushort[JxlAnsDecoder.ProbabilityBits * tableSize];
            for (int shift = 0; shift < JxlAnsDecoder.ProbabilityBits; shift++)
            {
                Span<Allowed> allowed = this.Allowed.AsSpan(shift * tableSize, tableSize);
                Span<ushort> index = this.AllowedIndex.AsSpan(shift * tableSize, tableSize);
                int last = -1;
                int slot = 0;
                for (int i = tableSize - 1; i >= 0; i--)
                {
                    int current = i & ~((1 << GetSmallestIncrementLog(i, shift)) - 1);
                    if (current == last)
                    {
                        continue;
                    }

                    last = current;
                    allowed[slot].Count = (ushort)current;
                    index[current] = (ushort)slot;
                    if (current == 0)
                    {
                        // The smallest frequency has no decrease step.
                        allowed[slot].DeltaLg2 = int.MaxValue;
                        allowed[slot].StepLog = 0;
                    }
                    else if (slot > 0)
                    {
                        int previous = allowed[slot - 1].Count;
                        allowed[slot].DeltaLg2 = (int)Math.Round(
                            Math.ScaleB(Math.Log2((double)previous / current) / JxlAnsDecoder.ProbabilityBits, 31),
                            MidpointRounding.AwayFromZero);

                        allowed[slot].StepLog = (ushort)BitOperations.Log2((uint)(previous - current));
                    }

                    slot++;
                }
            }
        }

        /// <summary>
        /// Gets the shared tables.
        /// </summary>
        public static Tables Instance { get; } = new();

        /// <summary>
        /// Gets the fixed-point logarithms of the frequencies 0 to 4096, as 2^31 * log2(i) / 12.
        /// </summary>
        public uint[] Lg2 { get; }

        /// <summary>
        /// Gets the stored frequencies of each shift, 4096 entries for each shift.
        /// </summary>
        public Allowed[] Allowed { get; }

        /// <summary>
        /// Gets the index in <see cref="Allowed"/> of each stored frequency of each shift.
        /// </summary>
        public ushort[] AllowedIndex { get; }
    }
}
