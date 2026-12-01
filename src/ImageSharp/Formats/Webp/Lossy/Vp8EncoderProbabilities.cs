// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Holds the frame-persistent coefficient probabilities, the token statistics and the level cost tables of the encoder.
/// </summary>
/// <remarks>
/// Each table is one contiguous array in [type][band][context][...] order, so that one integer offset selects one entry.
/// The probability index of (type, band, context) is also the token id that the token buffer records.
/// </remarks>
internal class Vp8EncoderProbabilities
{
    /// <summary>
    /// The number of probabilities for one coefficient type: bands * contexts * probabilities.
    /// </summary>
    public const int ProbasPerType = WebpConstants.NumBands * WebpConstants.NumCtx * WebpConstants.NumProbas;

    /// <summary>
    /// The number of level costs for one (type, band, context) entry. The levels go from 0 to <see cref="MaxVariableLevel"/>.
    /// </summary>
    public const int CostsPerContext = MaxVariableLevel + 1;

    /// <summary>
    /// The number of level costs for one coefficient type: bands * contexts * levels.
    /// </summary>
    public const int CostsPerType = WebpConstants.NumBands * WebpConstants.NumCtx * CostsPerContext;

    /// <summary>
    /// The number of probabilities for all coefficient types.
    /// </summary>
    private const int ProbaCount = WebpConstants.NumTypes * ProbasPerType;

    /// <summary>
    /// Last (inclusive) level with variable cost.
    /// </summary>
    private const int MaxVariableLevel = WebpConstants.MaxVariableLevel;

    /// <summary>
    /// Value below which using skipProba is OK.
    /// </summary>
    private const int SkipProbaThreshold = 250;

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8EncoderProbabilities"/> class with the state that <see cref="Reset"/> sets.
    /// </summary>
    public Vp8EncoderProbabilities()
    {
        this.Segments = new byte[3];
        this.Coeffs = new byte[ProbaCount];
        this.Stats = new uint[ProbaCount];
        this.LevelCost = new ushort[WebpConstants.NumTypes * CostsPerType];
        this.Reset();
    }

    /// <summary>
    /// Gets the offsets of the level cost tables inside one coefficient type, for each coefficient position and context.
    /// </summary>
    /// <remarks>
    /// The entry at (position * contexts) + context is ((band of position * contexts) + context) * <see cref="CostsPerContext"/>.
    /// The band of a position is constant, so the map is constant. It lets the cost loop go from one position to the next
    /// with one load and no band lookup. The bands of the positions 0 to 15 are 0, 1, 2, 3, 6, 4, 5, 6, 6, 6, 6, 6, 6, 6, 6, 7.
    /// </remarks>
    public static ReadOnlySpan<ushort> RemappedCostOffsets =>
    [
        0, 68, 136,
        204, 272, 340,
        408, 476, 544,
        612, 680, 748,
        1224, 1292, 1360,
        816, 884, 952,
        1020, 1088, 1156,
        1224, 1292, 1360,
        1224, 1292, 1360,
        1224, 1292, 1360,
        1224, 1292, 1360,
        1224, 1292, 1360,
        1224, 1292, 1360,
        1224, 1292, 1360,
        1224, 1292, 1360,
        1428, 1496, 1564
    ];

    /// <summary>
    /// Gets the default coefficient probabilities as one flat span in [type][band][context][proba] order.
    /// </summary>
    public static ReadOnlySpan<byte> DefaultProbas
        => MemoryMarshal.CreateReadOnlySpan(ref MemoryMarshal.GetArrayDataReference(WebpLookupTables.DefaultCoeffsProba), ProbaCount);

    /// <summary>
    /// Gets the probabilities of the probability updates as one flat span in [type][band][context][proba] order.
    /// </summary>
    public static ReadOnlySpan<byte> UpdateProbas
        => MemoryMarshal.CreateReadOnlySpan(ref MemoryMarshal.GetArrayDataReference(WebpLookupTables.CoeffsUpdateProba), ProbaCount);

    /// <summary>
    /// Gets the probabilities for segment tree.
    /// </summary>
    public byte[] Segments { get; }

    /// <summary>
    /// Gets or sets the final probability of being skipped.
    /// </summary>
    public byte SkipProba { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to use the skip probability.
    /// </summary>
    public bool UseSkipProba { get; set; }

    /// <summary>
    /// Gets the coefficient probabilities in [type][band][context][proba] order.
    /// </summary>
    public byte[] Coeffs { get; }

    /// <summary>
    /// Gets the token statistics in [type][band][context][proba] order.
    /// The lower 16 bits of an entry count the 1 bits. The upper 16 bits count all bits.
    /// </summary>
    public uint[] Stats { get; }

    /// <summary>
    /// Gets the level costs in [type][band][context][level] order.
    /// </summary>
    public ushort[] LevelCost { get; }

    /// <summary>
    /// Gets or sets the number of skipped blocks.
    /// </summary>
    public int NbSkip { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether CalculateLevelCosts() needs to be called.
    /// </summary>
    public bool Dirty { get; set; }

    /// <summary>
    /// Gets the index of the first probability of (band, context) inside one coefficient type.
    /// </summary>
    /// <param name="band">The band.</param>
    /// <param name="ctx">The context.</param>
    /// <returns>The index.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static int ProbaIndex(int band, int ctx) => ((band * WebpConstants.NumCtx) + ctx) * WebpConstants.NumProbas;

    /// <summary>
    /// Calculates the level cost tables from the current probabilities, if the probabilities changed.
    /// </summary>
    public void CalculateLevelCosts()
    {
        if (!this.Dirty)
        {
            return; // Nothing to do.
        }

        ReadOnlySpan<byte> coeffs = this.Coeffs;
        Span<ushort> levelCost = this.LevelCost;
        int entry = 0;
        for (int ctype = 0; ctype < WebpConstants.NumTypes; ++ctype)
        {
            for (int band = 0; band < WebpConstants.NumBands; ++band)
            {
                for (int ctx = 0; ctx < WebpConstants.NumCtx; ++ctx, ++entry)
                {
                    ReadOnlySpan<byte> p = coeffs.Slice(entry * WebpConstants.NumProbas, WebpConstants.NumProbas);
                    Span<ushort> table = levelCost.Slice(entry * CostsPerContext, CostsPerContext);
                    int cost0 = ctx > 0 ? LossyUtils.Vp8BitCost(1, p[0]) : 0;
                    int costBase = LossyUtils.Vp8BitCost(1, p[1]) + cost0;
                    table[0] = (ushort)(LossyUtils.Vp8BitCost(0, p[1]) + cost0);
                    for (int v = 1; v <= MaxVariableLevel; ++v)
                    {
                        table[v] = (ushort)(costBase + VariableLevelCost(v, p));
                    }

                    // Starting at level 67 and up, the variable part of the cost is actually constant.
                }
            }
        }

        // The band of each coefficient position is constant, so the position-to-table map (RemappedCostOffsets) needs no update.
        this.Dirty = false;
    }

    /// <summary>
    /// Selects for each probability the default value or the value from the token statistics, whichever costs fewer bits.
    /// </summary>
    /// <returns>The bit cost (in 1/256 bit units) to signal the probability updates.</returns>
    public int FinalizeTokenProbas()
    {
        bool hasChanged = false;
        int size = 0;
        ReadOnlySpan<uint> statsSpan = this.Stats;
        ReadOnlySpan<byte> defaults = DefaultProbas;
        ReadOnlySpan<byte> updates = UpdateProbas;
        Span<byte> coeffs = this.Coeffs;
        for (int i = 0; i < coeffs.Length; i++)
        {
            uint stats = statsSpan[i];
            int nb = (int)((stats >> 0) & 0xffff);
            int total = (int)((stats >> 16) & 0xffff);
            byte updateProba = updates[i];
            int oldP = defaults[i];
            int newP = CalcTokenProba(nb, total);
            int oldCost = BranchCost(nb, total, oldP) + LossyUtils.Vp8BitCost(0, updateProba);
            int newCost = BranchCost(nb, total, newP) + LossyUtils.Vp8BitCost(1, updateProba) + (8 * 256);
            bool useNewP = oldCost > newCost;
            size += LossyUtils.Vp8BitCost(useNewP ? 1 : 0, updateProba);
            if (useNewP)
            {
                // Only use proba that seem meaningful enough.
                coeffs[i] = (byte)newP;
                hasChanged |= newP != oldP;
                size += 8 * 256;
            }
            else
            {
                coeffs[i] = (byte)oldP;
            }
        }

        this.Dirty = hasChanged;
        return size;
    }

    /// <summary>
    /// Calculates the skip probability from the number of skipped macroblocks.
    /// </summary>
    /// <param name="mbw">The number of macroblocks in a row.</param>
    /// <param name="mbh">The number of macroblock rows.</param>
    /// <returns>The bit cost (in 1/256 bit units) to signal the skip flags.</returns>
    public int FinalizeSkipProba(int mbw, int mbh)
    {
        int nbMbs = mbw * mbh;
        int nbEvents = this.NbSkip;
        this.SkipProba = (byte)CalcSkipProba(nbEvents, nbMbs);
        this.UseSkipProba = this.SkipProba < SkipProbaThreshold;

        int size = 256;
        if (this.UseSkipProba)
        {
            size += (nbEvents * LossyUtils.Vp8BitCost(1, this.SkipProba)) + ((nbMbs - nbEvents) * LossyUtils.Vp8BitCost(0, this.SkipProba));
            size += 8 * 256;   // cost of signaling the skipProba itself.
        }

        return size;
    }

    /// <summary>
    /// Sets all token statistics to zero.
    /// </summary>
    public void ResetTokenStats() => Array.Clear(this.Stats);

    /// <summary>
    /// Sets the state for the start of a frame: the default coefficient and segment probabilities, no skip probability,
    /// no skipped blocks and zero token statistics.
    /// </summary>
    /// <remarks>
    /// The encoder keeps one instance for all frames of an animation, and each frame starts from this state.
    /// The method sets <see cref="Dirty"/>, so <see cref="CalculateLevelCosts"/> writes every level cost again
    /// before the first read. The level costs therefore need no clear.
    /// </remarks>
    public void Reset()
    {
        this.Dirty = true;
        this.UseSkipProba = false;
        this.SkipProba = 0;
        this.NbSkip = 0;
        this.Segments.AsSpan().Fill(255);

        // The default table has the same [type][band][context][proba] order.
        DefaultProbas.CopyTo(this.Coeffs);
        this.ResetTokenStats();
    }

    /// <summary>
    /// Calculates the probability that a macroblock is not skipped, in units of 1/256.
    /// </summary>
    /// <param name="nb">The number of skipped macroblocks.</param>
    /// <param name="total">The number of macroblocks.</param>
    /// <returns>The probability, from 0 to 255. With no macroblocks, 255.</returns>
    private static int CalcSkipProba(long nb, long total) => (int)(total != 0 ? (total - nb) * 255 / total : 255);

    /// <summary>
    /// Calculates the cost of the tree bits that code a level after the non-zero branch. The level code table gives the bits and which
    /// tree probabilities from index 2 they use.
    /// </summary>
    /// <param name="level">The level, from 1 to the maximum variable level.</param>
    /// <param name="probas">The probabilities of one band and context.</param>
    /// <returns>The cost in 1/256 bit units.</returns>
    private static int VariableLevelCost(int level, ReadOnlySpan<byte> probas)
    {
        ReadOnlySpan<ushort> levelCode = WebpLookupTables.Vp8LevelCodes.Slice(2 * (level - 1), 2);
        int pattern = levelCode[0];
        int bits = levelCode[1];
        int cost = 0;
        for (int i = 2; pattern != 0; i++)
        {
            if ((pattern & 1) != 0)
            {
                cost += LossyUtils.Vp8BitCost(bits & 1, probas[i]);
            }

            bits >>= 1;
            pattern >>= 1;
        }

        return cost;
    }

    /// <summary>
    /// Calculates the probability that a token bit is 0, in units of 1/256.
    /// </summary>
    /// <param name="nb">The number of 1 bits.</param>
    /// <param name="total">The number of bits.</param>
    /// <returns>The probability, from 0 to 255. With no 1 bits, 255.</returns>
    private static int CalcTokenProba(int nb, int total) => nb != 0 ? (255 - (nb * 255 / total)) : 255;

    /// <summary>
    /// Calculates the cost of coding <paramref name="nb"/> 1 bits and <paramref name="total"/> - <paramref name="nb"/> 0 bits with one probability.
    /// </summary>
    /// <param name="nb">The number of 1 bits.</param>
    /// <param name="total">The number of bits.</param>
    /// <param name="proba">The probability that a bit is 0, in units of 1/256.</param>
    /// <returns>The cost in 1/256 bit units.</returns>
    private static int BranchCost(int nb, int total, int proba)
        => (nb * LossyUtils.Vp8BitCost(1, (byte)proba)) + ((total - nb) * LossyUtils.Vp8BitCost(0, (byte)proba));
}
