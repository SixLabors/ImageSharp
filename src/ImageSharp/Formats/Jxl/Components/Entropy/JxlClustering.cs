// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;

/// <summary>
/// The clustering of the context histograms of an entropy-coded stream.
/// </summary>
internal enum JxlClustering
{
    /// <summary>
    /// The fast clustering with at most 4 clusters. The stream uses prefix codes.
    /// </summary>
    Fastest,

    /// <summary>
    /// The fast clustering: the histogram farthest from all clusters starts the next cluster, and each other histogram joins its nearest
    /// cluster.
    /// </summary>
    Fast,

    /// <summary>
    /// The fast clustering, then the merge of cluster pairs while a merge lowers the total cost, best pair first.
    /// </summary>
    Best
}
