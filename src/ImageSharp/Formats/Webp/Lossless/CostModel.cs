// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Compression;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// Estimates the bit cost of each lossless symbol from the symbol statistics of a set of backward references.
/// </summary>
/// <remarks>
/// The caller owns the memory of the five cost tables. It gets the spans one time and passes them to these methods,
/// so the per-pixel cost lookups do not get the memory of the buffer again.
/// </remarks>
internal static class CostModel
{
    /// <summary>
    /// The number of 8-bit values. This is the length of the alpha, red and blue cost tables.
    /// </summary>
    public const int ValuesInBytes = 256;

    /// <summary>
    /// Builds the cost tables from the symbol statistics of the backward references.
    /// The distances are converted to plane codes before they are counted.
    /// </summary>
    /// <param name="memoryAllocator">The memory allocator for the temporary histogram.</param>
    /// <param name="xSize">The image width.</param>
    /// <param name="cacheBits">The number of color cache bits.</param>
    /// <param name="backwardRefs">The backward references to measure.</param>
    /// <param name="alphaCosts">Receives the estimated bit cost of each alpha value. The length is <see cref="ValuesInBytes"/>.</param>
    /// <param name="redCosts">Receives the estimated bit cost of each red value. The length is <see cref="ValuesInBytes"/>.</param>
    /// <param name="blueCosts">Receives the estimated bit cost of each blue value. The length is <see cref="ValuesInBytes"/>.</param>
    /// <param name="distanceCosts">
    /// Receives the estimated bit cost of each distance prefix code. The length is <see cref="WebpConstants.NumDistanceCodes"/>.
    /// </param>
    /// <param name="literalCosts">
    /// Receives the estimated bit cost of each green and length prefix symbol and each color cache index.
    /// The length is the literal array size of <paramref name="cacheBits"/>.
    /// </param>
    public static void Build(
        MemoryAllocator memoryAllocator,
        int xSize,
        int cacheBits,
        Vp8LBackwardReferences backwardRefs,
        Span<double> alphaCosts,
        Span<double> redCosts,
        Span<double> blueCosts,
        Span<double> distanceCosts,
        Span<double> literalCosts)
    {
        using OwnedVp8LHistogram histogram = OwnedVp8LHistogram.Create(memoryAllocator, cacheBits);

        // The following code is similar to HistogramCreate but converts the distance to plane code.
        histogram.StoreRefs(backwardRefs, true, xSize);

        ConvertPopulationCountTableToBitEstimates(histogram.NumCodes(), histogram.Literal, literalCosts);
        ConvertPopulationCountTableToBitEstimates(ValuesInBytes, histogram.Red, redCosts);
        ConvertPopulationCountTableToBitEstimates(ValuesInBytes, histogram.Blue, blueCosts);
        ConvertPopulationCountTableToBitEstimates(ValuesInBytes, histogram.Alpha, alphaCosts);
        ConvertPopulationCountTableToBitEstimates(WebpConstants.NumDistanceCodes, histogram.Distance, distanceCosts);
    }

    /// <summary>
    /// Gets the estimated bit cost of a copy length.
    /// </summary>
    /// <param name="literalCosts">The literal cost table that <see cref="Build"/> filled.</param>
    /// <param name="length">The copy length.</param>
    /// <returns>The cost of the length prefix symbol plus its extra bits.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static double GetLengthCost(ReadOnlySpan<double> literalCosts, int length)
    {
        int extraBits = 0;
        int code = LosslessUtils.PrefixEncodeBits(length, ref extraBits);
        return literalCosts[ValuesInBytes + code] + extraBits;
    }

    /// <summary>
    /// Gets the estimated bit cost of a copy distance.
    /// </summary>
    /// <param name="distanceCosts">The distance cost table that <see cref="Build"/> filled.</param>
    /// <param name="distance">The distance plane code.</param>
    /// <returns>The cost of the distance prefix symbol plus its extra bits.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static double GetDistanceCost(ReadOnlySpan<double> distanceCosts, int distance)
    {
        int extraBits = 0;
        int code = LosslessUtils.PrefixEncodeBits(distance, ref extraBits);
        return distanceCosts[code] + extraBits;
    }

    /// <summary>
    /// Gets the estimated bit cost of a color cache index.
    /// </summary>
    /// <param name="literalCosts">The literal cost table that <see cref="Build"/> filled.</param>
    /// <param name="idx">The color cache index.</param>
    /// <returns>The cost of the cache symbol.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static double GetCacheCost(ReadOnlySpan<double> literalCosts, uint idx)
    {
        int literalIdx = (int)(ValuesInBytes + WebpConstants.NumLengthCodes + idx);
        return literalCosts[literalIdx];
    }

    /// <summary>
    /// Gets the estimated bit cost of a literal pixel.
    /// </summary>
    /// <param name="alphaCosts">The alpha cost table that <see cref="Build"/> filled.</param>
    /// <param name="redCosts">The red cost table that <see cref="Build"/> filled.</param>
    /// <param name="blueCosts">The blue cost table that <see cref="Build"/> filled.</param>
    /// <param name="literalCosts">The literal cost table that <see cref="Build"/> filled. The green values use its first entries.</param>
    /// <param name="v">The BGRA pixel.</param>
    /// <returns>The sum of the costs of the alpha, red, green and blue values.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static double GetLiteralCost(
        ReadOnlySpan<double> alphaCosts,
        ReadOnlySpan<double> redCosts,
        ReadOnlySpan<double> blueCosts,
        ReadOnlySpan<double> literalCosts,
        uint v)
        => alphaCosts[(int)(v >> 24)] + redCosts[(int)((v >> 16) & 0xff)] + literalCosts[(int)((v >> 8) & 0xff)] + blueCosts[(int)(v & 0xff)];

    /// <summary>
    /// Converts symbol counts to estimated bit costs. The cost of a symbol is log2(total count) - log2(symbol count).
    /// When at most one symbol occurs, all costs are 0, because a single-symbol code needs no bits.
    /// </summary>
    /// <param name="numSymbols">The number of symbols.</param>
    /// <param name="populationCounts">The count of each symbol.</param>
    /// <param name="output">Receives the estimated cost of each symbol.</param>
    private static void ConvertPopulationCountTableToBitEstimates(int numSymbols, ReadOnlySpan<uint> populationCounts, Span<double> output)
    {
        uint sum = 0;
        int nonzeros = 0;
        for (int i = 0; i < numSymbols; i++)
        {
            sum += populationCounts[i];
            if (populationCounts[i] > 0)
            {
                nonzeros++;
            }
        }

        if (nonzeros <= 1)
        {
            output[..numSymbols].Clear();
        }
        else
        {
            double logsum = EntropyEstimates.FastLog2(sum);
            for (int i = 0; i < numSymbols; i++)
            {
                output[i] = logsum - EntropyEstimates.FastLog2(populationCounts[i]);
            }
        }
    }
}
