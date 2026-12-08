// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;

/// <summary>
/// The search for the hybrid integer configuration of each cluster.
/// </summary>
internal enum JxlHybridUintMethod
{
    /// <summary>
    /// The configuration 4/2/0 for each cluster.
    /// </summary>
    None,

    /// <summary>
    /// The best of 4 configurations for each cluster.
    /// </summary>
    Fast,

    /// <summary>
    /// The configuration 2/0/1 for each cluster, which suits context map entries.
    /// </summary>
    ContextMap,

    /// <summary>
    /// The best of 28 configurations for each cluster.
    /// </summary>
    Best
}
