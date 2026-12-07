// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Compression;

/// <summary>
/// Gives the costs of a set of histograms to <see cref="HistogramPairMerger"/> and merges two histograms of the set.
/// </summary>
/// <remarks>
/// <para>
/// An index identifies each histogram. The operator owns the histograms and their costs. Each codec gives its own cost: for example, the
/// WebP lossless encoder gives its Huffman bit estimate, and the JPEG XL encoder gives its ANS population cost.
/// </para>
/// <para>
/// The merge methods have a type argument with a struct constraint for the operator. Thus the JIT compiles one merge loop for each
/// operator, and the calls to the operator are direct calls that it can inline.
/// </para>
/// </remarks>
internal interface IHistogramCostOperator
{
    /// <summary>
    /// Gets the cost of a histogram. After a merge, the cost of the merged histogram is the cost that <see cref="Merge"/> received.
    /// </summary>
    /// <param name="index">The index of the histogram.</param>
    /// <returns>The cost in bits.</returns>
    double GetCost(int index);

    /// <summary>
    /// Gets the cost of the sum of two histograms. The method does not change the histograms.
    /// </summary>
    /// <param name="index1">The index of the first histogram.</param>
    /// <param name="index2">The index of the second histogram.</param>
    /// <param name="costThreshold">
    /// The cost above which the merge pair is of no use. The method can stop when the cost is more than this value. Then it returns a partial
    /// cost that is more than this value. A method that always computes the full cost can ignore it.
    /// </param>
    /// <returns>The cost in bits.</returns>
    double GetMergedCost(int index1, int index2, double costThreshold);

    /// <summary>
    /// Adds the second histogram to the first histogram. The merge does not use the second histogram again.
    /// </summary>
    /// <param name="index1">The index of the histogram that receives the sum. It is less than <paramref name="index2"/>.</param>
    /// <param name="index2">The index of the histogram to add.</param>
    /// <param name="mergedCost">The cost of the sum, from <see cref="GetMergedCost"/>. It becomes the cost of the first histogram.</param>
    void Merge(int index1, int index2, double mergedCost);
}
