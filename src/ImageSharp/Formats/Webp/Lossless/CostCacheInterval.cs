// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Diagnostics;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// The GetLengthCost(costModel, k) are cached in a CostCacheInterval.
/// </summary>
[DebuggerDisplay("Start: {Start}, End: {End}, Cost: {Cost}")]
internal struct CostCacheInterval
{
    /// <summary>
    /// The length cost of all lengths in the interval.
    /// </summary>
    public double Cost;

    /// <summary>
    /// The first length of the interval.
    /// </summary>
    public int Start;

    /// <summary>
    /// The length after the last length of the interval.
    /// </summary>
    public int End;
}
