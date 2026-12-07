// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Compression;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// Holds bit entropy results and entropy-related functions.
/// </summary>
/// <remarks>
/// The type is a value type, so a cost estimate keeps it on the stack. Each method that collects a population calls
/// <see cref="Init"/> first, so the default value is a valid start state.
/// </remarks>
internal struct Vp8LBitEntropy
{
    /// <summary>
    /// Not a trivial literal symbol.
    /// </summary>
    private const uint NonTrivialSym = 0xffffffff;

    /// <summary>
    /// Gets or sets the entropy.
    /// </summary>
    public double Entropy { get; set; }

    /// <summary>
    /// Gets or sets the sum of the population.
    /// </summary>
    public uint Sum { get; set; }

    /// <summary>
    /// Gets or sets the number of non-zero elements in the population.
    /// </summary>
    public int NoneZeros { get; set; }

    /// <summary>
    /// Gets or sets the maximum value in the population.
    /// </summary>
    public uint MaxVal { get; set; }

    /// <summary>
    /// Gets or sets the index of the last non-zero in the population.
    /// </summary>
    public uint NoneZeroCode { get; set; }

    /// <summary>
    /// Sets all results to zero and the index of the last nonzero to the value for no trivial symbol.
    /// </summary>
    public void Init()
    {
        this.Entropy = 0.0d;
        this.Sum = 0;
        this.NoneZeros = 0;
        this.MaxVal = 0;
        this.NoneZeroCode = NonTrivialSym;
    }

    /// <summary>
    /// Mixes the entropy with the minimum cost of a Huffman code for the population. A population with at most one nonzero
    /// value costs nothing.
    /// </summary>
    /// <returns>The refined entropy in bits.</returns>
    public readonly double BitsEntropyRefine()
    {
        double mix;
        if (this.NoneZeros < 5)
        {
            if (this.NoneZeros <= 1)
            {
                return 0;
            }

            // Two symbols, they will be 0 and 1 in a Huffman code.
            // Let's mix in a bit of entropy to favor good clustering when
            // distributions of these are combined.
            if (this.NoneZeros == 2)
            {
                return (0.99 * this.Sum) + (0.01 * this.Entropy);
            }

            // No matter what the entropy says, we cannot be better than minLimit
            // with Huffman coding. I am mixing a bit of entropy into the
            // minLimit since it produces much better (~0.5 %) compression results
            // perhaps because of better entropy clustering.
            if (this.NoneZeros == 3)
            {
                mix = 0.95;
            }
            else
            {
                mix = 0.7;  // nonzeros == 4.
            }
        }
        else
        {
            mix = 0.627;
        }

        double minLimit = (2 * this.Sum) - this.MaxVal;
        minLimit = (mix * minLimit) + ((1.0 - mix) * this.Entropy);
        return this.Entropy < minLimit ? minLimit : this.Entropy;
    }

    /// <summary>
    /// Gets the entropy for the distribution 'array', without the streak statistics.
    /// </summary>
    /// <param name="array">The population.</param>
    /// <param name="n">The number of entries to read.</param>
    public void BitsEntropyUnrefined(ReadOnlySpan<uint> array, int n)
    {
        this.Init();

        for (int i = 0; i < n; i++)
        {
            if (array[i] != 0)
            {
                this.Sum += array[i];
                this.NoneZeroCode = (uint)i;
                this.NoneZeros++;
                this.Entropy -= EntropyEstimates.FastSLog2(array[i]);
                if (this.MaxVal < array[i])
                {
                    this.MaxVal = array[i];
                }
            }
        }

        this.Entropy += EntropyEstimates.FastSLog2(this.Sum);
    }

    /// <summary>
    /// Get the entropy for the distribution 'X'.
    /// </summary>
    /// <param name="x">The population.</param>
    /// <param name="length">The number of entries to read.</param>
    /// <param name="stats">Receives the streak statistics. It must start with zero counts.</param>
    public void BitsEntropyUnrefined(ReadOnlySpan<uint> x, int length, ref Vp8LStreaks stats)
    {
        int i;
        int iPrev = 0;
        uint xPrev = x[0];

        this.Init();

        for (i = 1; i < length; i++)
        {
            uint xi = x[i];
            if (xi != xPrev)
            {
                this.GetEntropyUnrefined(xi, i, ref xPrev, ref iPrev, ref stats);
            }
        }

        this.GetEntropyUnrefined(0, i, ref xPrev, ref iPrev, ref stats);

        this.Entropy += EntropyEstimates.FastSLog2(this.Sum);
    }

    /// <summary>
    /// Gets the entropy for the sum of the distributions 'X' and 'Y', without computing the sum.
    /// </summary>
    /// <param name="x">The first population.</param>
    /// <param name="y">The second population.</param>
    /// <param name="length">The number of entries to read.</param>
    /// <param name="stats">Receives the streak statistics. It must start with zero counts.</param>
    public void GetCombinedEntropyUnrefined(ReadOnlySpan<uint> x, ReadOnlySpan<uint> y, int length, ref Vp8LStreaks stats)
    {
        int i;
        int iPrev = 0;
        uint xyPrev = x[0] + y[0];

        this.Init();

        for (i = 1; i < length; i++)
        {
            uint xy = x[i] + y[i];
            if (xy != xyPrev)
            {
                this.GetEntropyUnrefined(xy, i, ref xyPrev, ref iPrev, ref stats);
            }
        }

        this.GetEntropyUnrefined(0, i, ref xyPrev, ref iPrev, ref stats);

        this.Entropy += EntropyEstimates.FastSLog2(this.Sum);
    }

    /// <summary>
    /// Adds the streak of equal values that ends before index <paramref name="i"/> to the entropy and the streak statistics.
    /// </summary>
    /// <param name="val">The value at index <paramref name="i"/>. It starts the next streak.</param>
    /// <param name="i">The index after the streak.</param>
    /// <param name="valPrev">The value of the streak. Receives <paramref name="val"/>.</param>
    /// <param name="iPrev">The first index of the streak. Receives <paramref name="i"/>.</param>
    /// <param name="stats">The streak statistics to update.</param>
    private void GetEntropyUnrefined(uint val, int i, ref uint valPrev, ref int iPrev, ref Vp8LStreaks stats)
    {
        int streak = i - iPrev;

        // Gather info for the bit entropy.
        if (valPrev != 0)
        {
            this.Sum += (uint)(valPrev * streak);
            this.NoneZeros += streak;
            this.NoneZeroCode = (uint)iPrev;
            this.Entropy -= EntropyEstimates.FastSLog2(valPrev) * streak;
            if (this.MaxVal < valPrev)
            {
                this.MaxVal = valPrev;
            }
        }

        // Gather info for the Huffman cost.
        int isNonZero = valPrev != 0 ? 1 : 0;
        int isLong = streak > 3 ? 1 : 0;
        stats.Counts[isNonZero] += isLong;
        stats.Streaks[(isNonZero * 2) + isLong] += streak;

        valPrev = val;
        iPrev = i;
    }
}
