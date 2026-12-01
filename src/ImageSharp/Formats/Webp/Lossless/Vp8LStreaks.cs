// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// Holds the streak statistics of a histogram that estimate the cost of its Huffman code lengths.
/// </summary>
/// <remarks>
/// The type is a value type, so a cost estimate keeps it on the stack. The default value has all counts set to zero.
/// </remarks>
internal struct Vp8LStreaks
{
    /// <summary>
    /// The number of streaks longer than 3. Index 0 is for streaks of zeros, index 1 for streaks of a nonzero value.
    /// </summary>
    public InlineArray2<int> Counts;

    /// <summary>
    /// The sum of the streak lengths. The index is <c>(isNonZero * 2) + isLong</c>: isNonZero is 1 for a streak of a nonzero
    /// value, and isLong is 1 for a streak longer than 3.
    /// </summary>
    public InlineArray4<int> Streaks;

    /// <summary>
    /// Computes the estimated cost of the Huffman code lengths from the streak statistics.
    /// </summary>
    /// <returns>The estimated cost in bits.</returns>
    public readonly double FinalHuffmanCost()
    {
        // The constants in this function are experimental and got rounded from
        // their original values in 1/8 when switched to 1/1024.
        double retval = InitialHuffmanCost();

        // Second coefficient: Many zeros in the histogram are covered efficiently
        // by a run-length encode. Originally 2/8.
        retval += (this.Counts[0] * 1.5625) + (0.234375 * this.Streaks[1]);

        // Second coefficient: Constant values are encoded less efficiently, but still
        // RLE'ed. Originally 6/8.
        retval += (this.Counts[1] * 2.578125) + (0.703125 * this.Streaks[3]);

        // 0s are usually encoded more efficiently than non-0s.
        // Originally 15/8.
        retval += 1.796875 * this.Streaks[0];

        // Originally 26/8.
        retval += 3.28125 * this.Streaks[2];

        return retval;
    }

    /// <summary>
    /// Gets the base cost of a Huffman code before the streak costs are added.
    /// </summary>
    /// <returns>The base cost in bits.</returns>
    private static double InitialHuffmanCost()
    {
        // Small bias because Huffman code length is typically not stored in full length.
        int huffmanCodeOfHuffmanCodeSize = WebpConstants.CodeLengthCodes * 3;
        double smallBias = 9.1;
        return huffmanCodeOfHuffmanCodeSize - smallBias;
    }
}
