// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.
#nullable disable

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// On-the-fly info about the current set of residuals.
/// </summary>
/// <remarks>
/// The residual does not keep the coefficients. Each operation gets the 16 coefficients of one block as a span,
/// sets <see cref="Last"/> from them, and then reads them in place.
/// </remarks>
internal class Vp8Residual
{
    /// <summary>
    /// The token id flag that marks a constant probability. The lower 8 bits of such a token hold the probability.
    /// </summary>
    public const int FixedProbaBit = 1 << 14;

    /// <summary>
    /// The probabilities, statistics and level costs of the encoder. The encoder keeps one instance for its lifetime.
    /// </summary>
    private readonly Vp8EncoderProbabilities proba;

    /// <summary>
    /// The start of the current coefficient type in the flat probability and statistics tables.
    /// </summary>
    private int probaOffset;

    /// <summary>
    /// The start of the current coefficient type in the flat level cost table.
    /// </summary>
    private int costOffset;

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8Residual"/> class.
    /// </summary>
    /// <param name="proba">The probabilities, statistics and level costs of the encoder.</param>
    public Vp8Residual(Vp8EncoderProbabilities proba) => this.proba = proba;

    /// <summary>
    /// Gets or sets the position of the first coefficient to code: 1 for the AC blocks of an intra 16x16 macroblock, else 0.
    /// </summary>
    public int First { get; set; }

    /// <summary>
    /// Gets or sets the position of the last non-zero coefficient, or -1 if all coefficients are zero.
    /// </summary>
    public int Last { get; set; }

    /// <summary>
    /// Gets or sets the coefficient type: 0 for i16 AC, 1 for i16 DC, 2 for chroma, 3 for i4.
    /// </summary>
    public int CoeffType { get; set; }

    /// <summary>
    /// Gets the probabilities of the current coefficient type in [band][context][proba] order.
    /// </summary>
    public ReadOnlySpan<byte> Probas => this.proba.Coeffs.AsSpan(this.probaOffset, Vp8EncoderProbabilities.ProbasPerType);

    /// <summary>
    /// Selects the coefficient type and the first position for the next blocks.
    /// </summary>
    /// <param name="first">The position of the first coefficient to code.</param>
    /// <param name="coeffType">The coefficient type.</param>
    public void Init(int first, int coeffType)
    {
        this.First = first;
        this.CoeffType = coeffType;
        this.probaOffset = coeffType * Vp8EncoderProbabilities.ProbasPerType;
        this.costOffset = coeffType * Vp8EncoderProbabilities.CostsPerType;
    }

    /// <summary>
    /// Sets <see cref="Last"/> to the position of the last non-zero coefficient of one block.
    /// </summary>
    /// <param name="coeffs">The 16 coefficients of the block. If <see cref="First"/> is 1, the first coefficient is 0.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public void SetCoeffs(ReadOnlySpan<short> coeffs)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            ref short coeffsRef = ref MemoryMarshal.GetReference(coeffs);
            Vector128<short> c0 = Vector128.LoadUnsafe(ref coeffsRef);
            Vector128<short> c1 = Vector128.LoadUnsafe(ref coeffsRef, 8);

            // Each 16-bit lane of the compare result is 0xFFFF for a zero coefficient and 0 else.
            // The narrow keeps the low byte of each lane, so the 16 byte lanes hold the 16 results in coefficient order.
            Vector128<byte> zero = Vector128.Narrow(
                Vector128.Equals(c0, Vector128<short>.Zero).AsUInt16(),
                Vector128.Equals(c1, Vector128<short>.Zero).AsUInt16());

            // Bit n of the mask is set when coefficient n is not zero. The coefficients before First are zero,
            // so they need no mask. The highest set bit is the position of the last non-zero coefficient.
            uint mask = 0x0000ffffu ^ zero.ExtractMostSignificantBits();
            this.Last = mask != 0 ? BitOperations.Log2(mask) : -1;
        }
        else
        {
            int n;
            this.Last = -1;
            for (n = 15; n >= 0; --n)
            {
                if (coeffs[n] != 0)
                {
                    this.Last = n;
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Records the statistics of the tokens that code one block, without writing the tokens.
    /// </summary>
    /// <param name="ctx">The context of the first token.</param>
    /// <param name="coeffs">The 16 coefficients of the block.</param>
    /// <returns>1 if the block has a non-zero coefficient, else 0.</returns>
    /// <remarks>The fixed probabilities need no statistics.</remarks>
    public int RecordCoeffs(int ctx, ReadOnlySpan<short> coeffs)
    {
        this.SetCoeffs(coeffs);

        // All reads below are in range. The statistics of the coefficient type have NumBands * NumCtx * NumProbas entries. Each
        // index is a (band, context) start plus a probability less than NumProbas. The coefficient positions are less than 16, and the
        // band table has 17 entries. The levels are limited to MaxVariableLevel, which has an entry in the level code table.
        ref uint stats = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(this.proba.Stats), (uint)this.probaOffset);
        ref short coeffsRef = ref MemoryMarshal.GetReference(coeffs);
        ref byte bands = ref MemoryMarshal.GetReference(WebpConstants.Vp8EncBands);
        ref ushort levelCodes = ref MemoryMarshal.GetReference(WebpLookupTables.Vp8LevelCodes);
        int last = this.Last;
        int n = this.First;

        // The band of the positions 0 and 1 is the position itself.
        int s = Vp8EncoderProbabilities.ProbaIndex(n, ctx);
        if (last < 0)
        {
            RecordStats(0, ref Unsafe.Add(ref stats, (uint)s));
            return 0;
        }

        while (n <= last)
        {
            int v;
            RecordStats(1, ref Unsafe.Add(ref stats, (uint)s));  // order of record doesn't matter
            while ((v = Unsafe.Add(ref coeffsRef, (uint)n++)) == 0)
            {
                RecordStats(0, ref Unsafe.Add(ref stats, (uint)(s + 1)));
                s = Vp8EncoderProbabilities.ProbaIndex(Unsafe.Add(ref bands, (uint)n), 0);
            }

            RecordStats(1, ref Unsafe.Add(ref stats, (uint)(s + 1)));
            bool bit = (uint)(v + 1) > 2u;
            if (RecordStats(bit ? 1 : 0, ref Unsafe.Add(ref stats, (uint)(s + 2))) == 0)
            {
                // v = -1 or 1
                s = Vp8EncoderProbabilities.ProbaIndex(Unsafe.Add(ref bands, (uint)n), 1);
            }
            else
            {
                v = Math.Abs(v);
                if (v > WebpConstants.MaxVariableLevel)
                {
                    v = WebpConstants.MaxVariableLevel;
                }

                // The level code table holds the pattern and then the bits of each level.
                nuint codeOffset = (uint)(2 * (v - 1));
                int pattern = Unsafe.Add(ref levelCodes, codeOffset);
                int bits = Unsafe.Add(ref levelCodes, codeOffset + 1);
                int i;
                for (i = 0; (pattern >>= 1) != 0; i++)
                {
                    int mask = 2 << i;
                    if ((pattern & 1) != 0)
                    {
                        RecordStats((bits & mask) != 0 ? 1 : 0, ref Unsafe.Add(ref stats, (uint)(s + 3 + i)));
                    }
                }

                s = Vp8EncoderProbabilities.ProbaIndex(Unsafe.Add(ref bands, (uint)n), 2);
            }
        }

        if (n < 16)
        {
            RecordStats(0, ref Unsafe.Add(ref stats, (uint)s));
        }

        return 1;
    }

    /// <summary>
    /// Records the tokens that code one block and their statistics.
    /// </summary>
    /// <param name="ctx">The context of the first token.</param>
    /// <param name="coeffs">The 16 coefficients of the block.</param>
    /// <param name="tokens">The destination of the tokens.</param>
    /// <param name="count">The number of tokens in <paramref name="tokens"/>. The method adds the new tokens after them.</param>
    /// <returns>1 if the block has a non-zero coefficient, else 0.</returns>
    /// <remarks>
    /// A token holds the bit in bit 15. A token with a variable probability holds the index of the probability in the flat
    /// probability table in bits 0 to 13. A token with a constant probability holds <see cref="FixedProbaBit"/> and the probability.
    /// The emitted bits are the same as the bits that <see cref="BitWriter.Vp8BitWriter.PutCoeffs"/> writes, so the tokens
    /// can be written after the final probabilities are known.
    /// </remarks>
    public int RecordCoeffTokens(int ctx, ReadOnlySpan<short> coeffs, Span<ushort> tokens, ref int count)
    {
        this.SetCoeffs(coeffs);

        // All accesses below are in range. The token span has space for the tokens of a full macroblock. Each probability index is the
        // start of the coefficient type plus a (band, context) start plus a probability less than NumProbas. Thus it is in the statistics
        // table. The coefficient positions are less than 16, and the band table has 17 entries.
        ref uint stats = ref MemoryMarshal.GetArrayDataReference(this.proba.Stats);
        ref ushort tokensRef = ref MemoryMarshal.GetReference(tokens);
        ref short coeffsRef = ref MemoryMarshal.GetReference(coeffs);
        ref byte bands = ref MemoryMarshal.GetReference(WebpConstants.Vp8EncBands);
        int last = this.Last;
        int n = this.First;

        // The band of the positions 0 and 1 is the position itself.
        int baseId = this.probaOffset + Vp8EncoderProbabilities.ProbaIndex(n, ctx);
        if (!AddToken(ref tokensRef, ref count, ref stats, last >= 0, baseId))
        {
            return 0;
        }

        while (n < 16)
        {
            int c = Unsafe.Add(ref coeffsRef, (uint)n++);
            bool sign = c < 0;
            int v = sign ? -c : c;
            if (!AddToken(ref tokensRef, ref count, ref stats, v != 0, baseId + 1))
            {
                baseId = this.probaOffset + Vp8EncoderProbabilities.ProbaIndex(Unsafe.Add(ref bands, (uint)n), 0);
                continue;
            }

            if (!AddToken(ref tokensRef, ref count, ref stats, v > 1, baseId + 2))
            {
                baseId = this.probaOffset + Vp8EncoderProbabilities.ProbaIndex(Unsafe.Add(ref bands, (uint)n), 1);
            }
            else
            {
                if (!AddToken(ref tokensRef, ref count, ref stats, v > 4, baseId + 3))
                {
                    if (AddToken(ref tokensRef, ref count, ref stats, v != 2, baseId + 4))
                    {
                        AddToken(ref tokensRef, ref count, ref stats, v == 4, baseId + 5);
                    }
                }
                else if (!AddToken(ref tokensRef, ref count, ref stats, v > 10, baseId + 6))
                {
                    if (!AddToken(ref tokensRef, ref count, ref stats, v > 6, baseId + 7))
                    {
                        AddConstantToken(ref tokensRef, ref count, v == 6, 159);
                    }
                    else
                    {
                        AddConstantToken(ref tokensRef, ref count, v >= 9, 165);
                        AddConstantToken(ref tokensRef, ref count, (v & 1) == 0, 145);
                    }
                }
                else
                {
                    int mask;
                    ReadOnlySpan<byte> extraProbas;
                    int residue = v - 3;
                    if (residue < (8 << 1))
                    {
                        // Cat3 (3b)
                        AddToken(ref tokensRef, ref count, ref stats, false, baseId + 8);
                        AddToken(ref tokensRef, ref count, ref stats, false, baseId + 9);
                        residue -= 8 << 0;
                        mask = 1 << 2;
                        extraProbas = WebpConstants.Cat3;
                    }
                    else if (residue < (8 << 2))
                    {
                        // Cat4 (4b)
                        AddToken(ref tokensRef, ref count, ref stats, false, baseId + 8);
                        AddToken(ref tokensRef, ref count, ref stats, true, baseId + 9);
                        residue -= 8 << 1;
                        mask = 1 << 3;
                        extraProbas = WebpConstants.Cat4;
                    }
                    else if (residue < (8 << 3))
                    {
                        // Cat5 (5b)
                        AddToken(ref tokensRef, ref count, ref stats, true, baseId + 8);
                        AddToken(ref tokensRef, ref count, ref stats, false, baseId + 10);
                        residue -= 8 << 2;
                        mask = 1 << 4;
                        extraProbas = WebpConstants.Cat5;
                    }
                    else
                    {
                        // Cat6 (11b)
                        AddToken(ref tokensRef, ref count, ref stats, true, baseId + 8);
                        AddToken(ref tokensRef, ref count, ref stats, true, baseId + 10);
                        residue -= 8 << 3;
                        mask = 1 << 10;
                        extraProbas = WebpConstants.Cat6;
                    }

                    // The table of each category has one probability for each extra bit, and the mask has one bit for each extra bit.
                    ref byte tab = ref MemoryMarshal.GetReference(extraProbas);
                    while (mask != 0)
                    {
                        AddConstantToken(ref tokensRef, ref count, (residue & mask) != 0, tab);
                        tab = ref Unsafe.Add(ref tab, 1);
                        mask >>= 1;
                    }
                }

                baseId = this.probaOffset + Vp8EncoderProbabilities.ProbaIndex(Unsafe.Add(ref bands, (uint)n), 2);
            }

            // The sign bit has the probability 128. This gives the same bits as a uniform bit.
            AddConstantToken(ref tokensRef, ref count, sign, 128);
            if (n == 16 || !AddToken(ref tokensRef, ref count, ref stats, n <= last, baseId))
            {
                return 1;   // EOB
            }
        }

        return 1;
    }

    /// <summary>
    /// Calculates the cost (in 1/256 bit units) to code one block and sets <see cref="Last"/>.
    /// </summary>
    /// <param name="ctx0">The context of the first token.</param>
    /// <param name="coeffs">The first of the 16 coefficients of the block. The absolute values are not more than 2047.</param>
    /// <returns>The cost of the block.</returns>
    public int GetResidualCost(int ctx0, ref short coeffs)
    {
        this.SetCoeffs(MemoryMarshal.CreateReadOnlySpan(ref coeffs, 16));
        int n = this.First;

        // The band of the positions 0 and 1 is the position itself.
        ref byte probas = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(this.proba.Coeffs), (uint)this.probaOffset);
        byte p0 = Unsafe.Add(ref probas, (uint)Vp8EncoderProbabilities.ProbaIndex(n, ctx0));
        if (this.Last < 0)
        {
            return LossyUtils.Vp8BitCost(0, p0);
        }

        // bitCost(1, p0) is already incorporated in t[] tables, but only if ctx != 0
        // (as required by the syntax). For ctx0 == 0, we need to add it here or it'll
        // be missing during the loop.
        int cost = ctx0 == 0 ? LossyUtils.Vp8BitCost(1, p0) : 0;
        int last = this.Last;

        // All table reads below are in range:
        // - The cost table offsets come from the constant remap table, and every table has MaxVariableLevel + 1 entries.
        // - The fixed cost table has 2048 entries, and the quantizer limits the absolute levels to 2047.
        ref ushort costs = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(this.proba.LevelCost), (uint)this.costOffset);
        ref ushort remap = ref MemoryMarshal.GetReference(Vp8EncoderProbabilities.RemappedCostOffsets);
        ref short fixedCosts = ref MemoryMarshal.GetReference(WebpLookupTables.Vp8LevelFixedCosts);
        ref ushort t = ref Unsafe.Add(ref costs, (uint)Unsafe.Add(ref remap, (uint)((n * WebpConstants.NumCtx) + ctx0)));

        if (Vector128.IsHardwareAccelerated)
        {
            // Precompute the absolute levels, the clamped levels and the contexts of all 16 coefficients.
            // The 16-bit lanes hold the absolute levels in coefficient order: lanes 0 to 7 of e0 hold the
            // coefficients 0 to 7, the lanes of e1 hold the coefficients 8 to 15. The absolute levels are
            // not more than 2047, so the signed absolute value is also the unsigned value.
            Vector128<ushort> e0 = Vector128.Abs(Vector128.LoadUnsafe(ref coeffs)).AsUInt16();
            Vector128<ushort> e1 = Vector128.Abs(Vector128.LoadUnsafe(ref coeffs, 8)).AsUInt16();

            // The clamp to 2 gives the context of the next coefficient (0, 1 or 2). The clamp to 67 gives the
            // index into the level cost table. Both clamped values fit in a byte, so the narrow keeps them exactly
            // and gives 16 byte lanes in coefficient order.
            Vector128<ushort> maxCtx = Vector128.Create((ushort)2);
            Vector128<ushort> maxLevel = Vector128.Create((ushort)WebpConstants.MaxVariableLevel);
            Vector128<byte> ctxsV = Vector128.Narrow(Vector128.Min(e0, maxCtx), Vector128.Min(e1, maxCtx));
            Vector128<byte> levelsV = Vector128.Narrow(Vector128.Min(e0, maxLevel), Vector128.Min(e1, maxLevel));

            Unsafe.SkipInit(out InlineArray16<byte> ctxs);
            Unsafe.SkipInit(out InlineArray16<byte> levels);
            Unsafe.SkipInit(out InlineArray16<ushort> absLevels);
            ref byte ctxsRef = ref Unsafe.As<InlineArray16<byte>, byte>(ref ctxs);
            ref byte levelsRef = ref Unsafe.As<InlineArray16<byte>, byte>(ref levels);
            ref ushort absLevelsRef = ref Unsafe.As<InlineArray16<ushort>, ushort>(ref absLevels);
            ctxsV.StoreUnsafe(ref ctxsRef);
            levelsV.StoreUnsafe(ref levelsRef);
            e0.StoreUnsafe(ref absLevelsRef);
            e1.StoreUnsafe(ref absLevelsRef, 8);

            // Same as the scalar loop below, with the precomputed values.
            for (; n < last; ++n)
            {
                int ctx = Unsafe.Add(ref ctxsRef, (uint)n);
                int level = Unsafe.Add(ref levelsRef, (uint)n);
                int flevel = Unsafe.Add(ref absLevelsRef, (uint)n);
                cost += Unsafe.Add(ref fixedCosts, (uint)flevel) + Unsafe.Add(ref t, (uint)level);
                t = ref Unsafe.Add(ref costs, (uint)Unsafe.Add(ref remap, (uint)(((n + 1) * WebpConstants.NumCtx) + ctx)));
            }
        }
        else
        {
            for (; n < last; ++n)
            {
                int v = Math.Abs(Unsafe.Add(ref coeffs, (uint)n));
                int ctx = v >= 2 ? 2 : v;
                cost += Unsafe.Add(ref fixedCosts, (uint)v) + Unsafe.Add(ref t, (uint)Math.Min(v, WebpConstants.MaxVariableLevel));
                t = ref Unsafe.Add(ref costs, (uint)Unsafe.Add(ref remap, (uint)(((n + 1) * WebpConstants.NumCtx) + ctx)));
            }
        }

        // Last coefficient is always non-zero.
        {
            int v = Math.Abs(Unsafe.Add(ref coeffs, (uint)n));
            cost += Unsafe.Add(ref fixedCosts, (uint)v) + Unsafe.Add(ref t, (uint)Math.Min(v, WebpConstants.MaxVariableLevel));
            if (n < 15)
            {
                int b = WebpConstants.Vp8EncBands[n + 1];
                int ctx = v == 1 ? 1 : 2;
                byte lastP0 = Unsafe.Add(ref probas, (uint)Vp8EncoderProbabilities.ProbaIndex(b, ctx));
                cost += LossyUtils.Vp8BitCost(0, lastP0);
            }
        }

        return cost;
    }

    /// <summary>
    /// Adds a token with a variable probability and records its statistics.
    /// </summary>
    /// <param name="tokens">The first token of the destination. The caller keeps the destination large enough.</param>
    /// <param name="count">The number of tokens in <paramref name="tokens"/>.</param>
    /// <param name="stats">The first entry of the flat statistics table. The caller keeps the index in the table.</param>
    /// <param name="bit">The bit value.</param>
    /// <param name="probaIndex">The index of the probability in the flat probability table.</param>
    /// <returns>The value of <paramref name="bit"/>.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static bool AddToken(ref ushort tokens, ref int count, ref uint stats, bool bit, int probaIndex)
    {
        int b = bit ? 1 : 0;
        Unsafe.Add(ref tokens, (uint)count++) = (ushort)((b << 15) | probaIndex);
        RecordStats(b, ref Unsafe.Add(ref stats, (uint)probaIndex));
        return bit;
    }

    /// <summary>
    /// Adds a token with a constant probability.
    /// </summary>
    /// <param name="tokens">The first token of the destination. The caller keeps the destination large enough.</param>
    /// <param name="count">The number of tokens in <paramref name="tokens"/>.</param>
    /// <param name="bit">The bit value.</param>
    /// <param name="proba">The probability.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void AddConstantToken(ref ushort tokens, ref int count, bool bit, int proba)
        => Unsafe.Add(ref tokens, (uint)count++) = (ushort)(((bit ? 1 : 0) << 15) | FixedProbaBit | proba);

    /// <summary>
    /// Records one bit in a statistics entry.
    /// </summary>
    /// <param name="bit">The bit value.</param>
    /// <param name="stats">The statistics entry. The lower 16 bits count the 1 bits. The upper 16 bits count all bits.</param>
    /// <returns>The value of <paramref name="bit"/>.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int RecordStats(int bit, ref uint stats)
    {
        // An overflow is inbound. Note we handle this at 0xfffe0000u instead of
        // 0xffff0000u to make sure p + 1u does not overflow.
        if (stats >= 0xfffe0000u)
        {
            stats = ((stats + 1u) >> 1) & 0x7fff7fffu;  // -> divide the stats by 2.
        }

        // Record bit count (lower 16 bits) and increment total count (upper 16 bits).
        stats += 0x00010000u + (uint)bit;

        return bit;
    }
}
