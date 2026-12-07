// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Compression;

/// <summary>
/// Gives the estimated bit costs of the tokens that the optimal LZ77 parse of <see cref="Lz77Parser"/> compares.
/// </summary>
/// <remarks>
/// Each codec implements its own cost model as a struct, so the parse calls the costs with no interface dispatch.
/// </remarks>
internal interface ILz77CostOperator
{
    /// <summary>
    /// Gets the cost of the value at a position when it is written as a literal.
    /// </summary>
    /// <remarks>
    /// The parse calls this method one time for each position, in order from position zero. Thus an operator can keep state that
    /// depends on the earlier values, for example a color cache.
    /// </remarks>
    /// <param name="position">The flat position of the value.</param>
    /// <returns>The cost in bits.</returns>
    public double GetLiteralCost(int position);

    /// <summary>
    /// Gets the cost of the length of a copy, including its extra bits.
    /// </summary>
    /// <remarks>
    /// The parse calls this method before it reads any literal cost, one time for each length from the shortest copy length to the
    /// smaller of the value count and <see cref="Lz77HashChain.MaxLength"/>. A stream that is shorter than the shortest copy length
    /// gets the call for the shortest copy length only.
    /// </remarks>
    /// <param name="length">The number of values of the copy.</param>
    /// <returns>The cost in bits.</returns>
    public double GetLengthCost(int length);

    /// <summary>
    /// Gets the cost of a distance symbol, including its extra bits.
    /// </summary>
    /// <param name="symbol">The zero-based distance symbol that <see cref="Lz77DistanceCodes.GetSymbol"/> gives.</param>
    /// <returns>The cost in bits.</returns>
    public double GetDistanceCost(int symbol);
}
