// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Diagnostics;

namespace SixLabors.ImageSharp.Compression;

/// <summary>
/// A pair of histograms that <see cref="HistogramPairMerger"/> can merge, with the cost of the merge.
/// The pairs are values in a priority list buffer, so a pair is never allocated on its own.
/// </summary>
[DebuggerDisplay("Index1: {Index1}, Index2: {Index2}, CostDifference: {CostDifference}, MergedCost: {MergedCost}")]
internal struct HistogramPair
{
    /// <summary>
    /// The index of the first histogram. It is less than <see cref="Index2"/>.
    /// </summary>
    public int Index1;

    /// <summary>
    /// The index of the second histogram.
    /// </summary>
    public int Index2;

    /// <summary>
    /// The cost of the merged histogram minus the costs of the two histograms. A negative value means that the merge saves bits.
    /// </summary>
    public double CostDifference;

    /// <summary>
    /// The cost of the merged histogram.
    /// </summary>
    public double MergedCost;
}
