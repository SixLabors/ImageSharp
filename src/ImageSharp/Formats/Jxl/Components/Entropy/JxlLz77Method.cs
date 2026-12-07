// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;

/// <summary>
/// The search for copies of earlier tokens.
/// </summary>
internal enum JxlLz77Method
{
    /// <summary>
    /// No copies.
    /// </summary>
    None,

    /// <summary>
    /// Copies of the token before only: runs of equal values.
    /// </summary>
    Rle,

    /// <summary>
    /// The greedy copy search: the longest match at each position.
    /// </summary>
    Greedy,

    /// <summary>
    /// The optimal parse: the literals and copies with the smallest total cost.
    /// </summary>
    Optimal
}
