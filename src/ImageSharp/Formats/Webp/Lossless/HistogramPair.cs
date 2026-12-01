// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Diagnostics;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// Pair of histograms. Negative Idx1 value means that pair is out-of-date.
/// The pairs are values in a priority queue buffer, so a pair is never allocated on its own.
/// </summary>
[DebuggerDisplay("Idx1: {Idx1}, Idx2: {Idx2}, CostDiff: {CostDiff}, CostCombo: {CostCombo}")]
internal struct HistogramPair
{
    /// <summary>
    /// The index of the first histogram. It is less than <see cref="Idx2"/>.
    /// </summary>
    public int Idx1;

    /// <summary>
    /// The index of the second histogram.
    /// </summary>
    public int Idx2;

    /// <summary>
    /// The cost of the combined histogram minus the costs of the two histograms.
    /// </summary>
    public double CostDiff;

    /// <summary>
    /// The cost of the combined histogram.
    /// </summary>
    public double CostCombo;
}
