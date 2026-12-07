// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Diagnostics;

namespace SixLabors.ImageSharp.Compression;

/// <summary>
/// A run of cost cache entries with the same copy length cost. See <see cref="CostManager"/>.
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
