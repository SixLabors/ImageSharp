// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Compression;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// Utility functions related to creating the huffman tables.
/// </summary>
internal static class HuffmanUtils
{
    /// <summary>
    /// The number of input bits that index the first-level Huffman decode table.
    /// </summary>
    public const int HuffmanTableBits = 8;

    /// <summary>
    /// The number of input bits that index a packed table. A group uses a packed table only when the sum of its longest green, red, blue and alpha
    /// code lengths is less than this value.
    /// </summary>
    public const int HuffmanPackedBits = 6;

    /// <summary>
    /// The mask that selects the first-level table index from the input bits.
    /// </summary>
    public const int HuffmanTableMask = (1 << HuffmanTableBits) - 1;

    /// <summary>
    /// The number of entries in a packed table.
    /// </summary>
    public const uint HuffmanPackedTableSize = 1u << HuffmanPackedBits;

    /// <summary>
    /// The bit-reversed value of each 4-bit value.
    /// </summary>
    private static readonly byte[] ReversedBits =
    [
        0x0, 0x8, 0x4, 0xc, 0x2, 0xa, 0x6, 0xe,
        0x1, 0x9, 0x5, 0xd, 0x3, 0xb, 0x7, 0xf
    ];

    /// <summary>
    /// Creates a length-limited Huffman code for a histogram. The histogram counts are first changed to give longer runs of equal code lengths.
    /// </summary>
    /// <param name="histogram">The symbol counts. The method changes the counts.</param>
    /// <param name="treeDepthLimit">The maximum code length.</param>
    /// <param name="bufRle">A scratch buffer with at least one entry for each symbol.</param>
    /// <param name="huffTree">A scratch buffer for the tree nodes, with at least three entries for each symbol.</param>
    /// <param name="codeLengths">Receives the code length of each symbol. Its length sets the number of symbols. The code lengths must start at zero.</param>
    /// <param name="codes">Receives the bit-reversed code of each symbol. It has the length of <paramref name="codeLengths"/>.</param>
    public static void CreateHuffmanTree(
        Span<uint> histogram,
        int treeDepthLimit,
        Span<bool> bufRle,
        Span<HuffmanTree> huffTree,
        Span<byte> codeLengths,
        Span<short> codes)
    {
        int numSymbols = codeLengths.Length;

        // The RLE step reads and writes only the flags of the symbols, so only these flags need a clear.
        Span<bool> goodForRle = bufRle[..numSymbols];
        goodForRle.Clear();
        OptimizeHuffmanForRle(numSymbols, goodForRle, histogram);
        HuffmanCodeLengths.GenerateOptimalTree(huffTree, histogram, numSymbols, treeDepthLimit, codeLengths);

        // Create the actual bit codes for the bit lengths.
        ConvertBitDepthsToSymbols(codeLengths, codes);
    }

    /// <summary>
    /// Change the population counts in a way that the consequent
    /// Huffman tree compression, especially its RLE-part, give smaller output.
    /// </summary>
    /// <param name="length">The number of symbols in <paramref name="counts"/>.</param>
    /// <param name="goodForRle">
    /// The scratch flags, one for each symbol. All flags must be false on entry. Receives true for each count that already belongs to a good RLE run.
    /// </param>
    /// <param name="counts">The population count of each symbol. Receives the changed counts.</param>
    public static void OptimizeHuffmanForRle(int length, Span<bool> goodForRle, Span<uint> counts)
    {
        // 1) Let's make the Huffman code more compatible with rle encoding.
        for (; length >= 0; --length)
        {
            if (length == 0)
            {
                return;  // All zeros.
            }

            if (counts[length - 1] != 0)
            {
                // Now counts[0..length - 1] does not have trailing zeros.
                break;
            }
        }

        // 2) Let's mark all population counts that already can be encoded with an rle code.
        // Let's not spoil any of the existing good rle codes.
        // Mark any seq of 0's that is longer as 5 as a goodForRle.
        // Mark any seq of non-0's that is longer as 7 as a goodForRle.
        uint symbol = counts[0];
        int stride = 0;
        for (int i = 0; i < length + 1; i++)
        {
            if (i == length || counts[i] != symbol)
            {
                if ((symbol == 0 && stride >= 5) || (symbol != 0 && stride >= 7))
                {
                    for (int k = 0; k < stride; k++)
                    {
                        goodForRle[i - k - 1] = true;
                    }
                }

                stride = 1;
                if (i != length)
                {
                    symbol = counts[i];
                }
            }
            else
            {
                ++stride;
            }
        }

        // 3) Let's replace those population counts that lead to more rle codes.
        stride = 0;
        uint limit = counts[0];
        uint sum = 0;
        for (int i = 0; i < length + 1; i++)
        {
            if (i == length || goodForRle[i] || (i != 0 && goodForRle[i - 1]) || !ValuesShouldBeCollapsedToStrideAverage((int)counts[i], (int)limit))
            {
                if (stride >= 4 || (stride >= 3 && sum == 0))
                {
                    uint k;

                    // The stride must end, collapse what we have, if we have enough (4).
                    uint count = (sum + ((uint)stride / 2)) / (uint)stride;
                    if (count < 1)
                    {
                        count = 1;
                    }

                    if (sum == 0)
                    {
                        // Don't make an all zeros stride to be upgraded to ones.
                        count = 0;
                    }

                    for (k = 0; k < stride; k++)
                    {
                        // We don't want to change value at counts[i],
                        // that is already belonging to the next stride. Thus - 1.
                        counts[(int)(i - k - 1)] = count;
                    }
                }

                stride = 0;
                sum = 0;
                if (i < length - 3)
                {
                    // All interesting strides have a count of at least 4, at least when non-zeros.
                    limit = (counts[i] + counts[i + 1] +
                             counts[i + 2] + counts[i + 3] + 2) / 4;
                }
                else if (i < length)
                {
                    limit = counts[i];
                }
                else
                {
                    limit = 0;
                }
            }

            ++stride;
            if (i != length)
            {
                sum += counts[i];
                if (stride >= 4)
                {
                    limit = (sum + ((uint)stride / 2)) / (uint)stride;
                }
            }
        }
    }

    /// <summary>
    /// Converts the code lengths of a Huffman code to code length tokens. Runs of zeros use codes 17 and 18.
    /// Runs of a repeated nonzero length use code 16. The previous nonzero length starts at 8.
    /// </summary>
    /// <param name="codeLengths">The code lengths of the Huffman code.</param>
    /// <param name="tokens">Receives the tokens. A code never has more tokens than symbols.</param>
    /// <returns>The number of tokens.</returns>
    public static int CreateCompressedHuffmanTree(ReadOnlySpan<byte> codeLengths, Span<HuffmanTreeToken> tokens)
    {
        int depthSize = codeLengths.Length;
        int prevValue = 8;  // 8 is the initial value for rle.
        int i = 0;
        int tokenPos = 0;
        while (i < depthSize)
        {
            int value = codeLengths[i];
            int k = i + 1;
            while (k < depthSize && codeLengths[k] == value)
            {
                k++;
            }

            int runs = k - i;
            if (value == 0)
            {
                tokenPos += CodeRepeatedZeros(runs, tokens[tokenPos..]);
            }
            else
            {
                tokenPos += CodeRepeatedValues(runs, tokens[tokenPos..], value, prevValue);
                prevValue = value;
            }

            i += runs;
        }

        return tokenPos;
    }

#pragma warning disable CA1517 // False positive: https://github.com/dotnet/sdk/issues/53388
    /// <summary>
    /// Writes the tokens for a run of zero code lengths. Code 17 repeats a zero 3 to 10 times. Code 18 repeats a zero 11 to 138 times.
    /// A run of fewer than 3 zeros uses literal zeros.
    /// </summary>
    /// <param name="repetitions">The run length.</param>
    /// <param name="tokens">Receives the tokens.</param>
    /// <returns>The number of tokens written.</returns>
    private static int CodeRepeatedZeros(int repetitions, Span<HuffmanTreeToken> tokens)
    {
        int pos = 0;
        while (repetitions >= 1)
        {
            if (repetitions < 3)
            {
                for (int i = 0; i < repetitions; i++)
                {
                    tokens[pos].Code = 0;   // 0-value
                    tokens[pos].ExtraBits = 0;
                    pos++;
                }

                break;
            }

            if (repetitions < 11)
            {
                tokens[pos].Code = 17;
                tokens[pos].ExtraBits = (byte)(repetitions - 3);
                pos++;
                break;
            }

            if (repetitions < 139)
            {
                tokens[pos].Code = 18;
                tokens[pos].ExtraBits = (byte)(repetitions - 11);
                pos++;
                break;
            }

            tokens[pos].Code = 18;
            tokens[pos].ExtraBits = 0x7f;  // 138 repeated 0s
            pos++;
            repetitions -= 138;
        }

        return pos;
    }

    /// <summary>
    /// Writes the tokens for a run of one nonzero code length. When the length differs from the previous nonzero length,
    /// the first token is the length itself. Code 16 then repeats the previous length 3 to 6 times.
    /// </summary>
    /// <param name="repetitions">The run length.</param>
    /// <param name="tokens">Receives the tokens.</param>
    /// <param name="value">The code length of the run.</param>
    /// <param name="prevValue">The previous nonzero code length.</param>
    /// <returns>The number of tokens written.</returns>
    private static int CodeRepeatedValues(int repetitions, Span<HuffmanTreeToken> tokens, int value, int prevValue)
    {
        int pos = 0;

        if (value != prevValue)
        {
            tokens[pos].Code = (byte)value;
            tokens[pos].ExtraBits = 0;
            pos++;
            repetitions--;
        }

        while (repetitions >= 1)
        {
            if (repetitions < 3)
            {
                int i;
                for (i = 0; i < repetitions; i++)
                {
                    tokens[pos].Code = (byte)value;
                    tokens[pos].ExtraBits = 0;
                    pos++;
                }

                break;
            }

            if (repetitions < 7)
            {
                tokens[pos].Code = 16;
                tokens[pos].ExtraBits = (byte)(repetitions - 3);
                pos++;
                break;
            }

            tokens[pos].Code = 16;
            tokens[pos].ExtraBits = 3;
            pos++;
            repetitions -= 6;
        }

        return pos;
    }
#pragma warning restore CA1517

    /// <summary>
    /// Get the actual bit values for a tree of bit depths.
    /// </summary>
    /// <param name="codeLengths">The code length of each symbol.</param>
    /// <param name="codes">Receives the bit-reversed code of each symbol. It has the length of <paramref name="codeLengths"/>.</param>
    private static void ConvertBitDepthsToSymbols(ReadOnlySpan<byte> codeLengths, Span<short> codes)
    {
        // 0 bit-depth means that the symbol does not exist. MaxAllowedCodeLength is 15, so each table has 16 entries.
        InlineArray16<uint> nextCodeStorage = default;
        InlineArray16<int> depthCountStorage = default;
        Span<uint> nextCode = nextCodeStorage;
        Span<int> depthCount = depthCountStorage;

        int len = codeLengths.Length;
        for (int i = 0; i < len; i++)
        {
            int codeLength = codeLengths[i];
            depthCount[codeLength]++;
        }

        depthCount[0] = 0;  // ignore unused symbol.
        nextCode[0] = 0;

        uint code = 0;
        for (int i = 1; i <= WebpConstants.MaxAllowedCodeLength; i++)
        {
            code = (uint)((code + depthCount[i - 1]) << 1);
            nextCode[i] = code;
        }

        for (int i = 0; i < len; i++)
        {
            int codeLength = codeLengths[i];
            codes[i] = (short)ReverseBits(codeLength, nextCode[codeLength]++);
        }
    }

    /// <summary>
    /// Reverses the order of the low bits of a value. The method reverses 4 bits at a time with a lookup table.
    /// </summary>
    /// <param name="numBits">The number of bits to reverse.</param>
    /// <param name="bits">The value.</param>
    /// <returns>The low <paramref name="numBits"/> bits of the value in reverse order.</returns>
    private static uint ReverseBits(int numBits, uint bits)
    {
        uint retval = 0;
        int i = 0;
        while (i < numBits)
        {
            i += 4;
            retval |= (uint)(ReversedBits[bits & 0xf] << (WebpConstants.MaxAllowedCodeLength + 1 - i));
            bits >>= 4;
        }

        retval >>= WebpConstants.MaxAllowedCodeLength + 1 - numBits;
        return retval;
    }

    /// <summary>
    /// Heuristics for selecting the stride ranges to collapse.
    /// </summary>
    /// <param name="a">The population count of the current symbol.</param>
    /// <param name="b">The average population count of the current stride.</param>
    /// <returns><see langword="true"/> if the two counts differ by less than 4; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static bool ValuesShouldBeCollapsedToStrideAverage(int a, int b) => Math.Abs(a - b) < 4;
}
