// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Filter information.
/// </summary>
/// <remarks>
/// The decoder computes one value for each segment and macroblock type, and copies it for each macroblock. A struct makes the copy an assignment with no
/// allocation. <see cref="Vp8Decoder.PrecomputeFilterStrengths"/> clamps the levels, so each value is in its range.
/// </remarks>
internal struct Vp8FilterInfo
{
    /// <summary>
    /// Gets or sets the filter limit in [3..189], or 0 if no filtering.
    /// </summary>
    public byte Limit { get; set; }

    /// <summary>
    /// Gets or sets the inner limit in [1..63], or 0 if no filtering.
    /// </summary>
    public byte InnerLevel { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to do inner filtering.
    /// </summary>
    public bool UseInnerFiltering { get; set; }

    /// <summary>
    /// Gets or sets the high edge variance threshold in [0..2].
    /// </summary>
    public byte HighEdgeVarianceThreshold { get; set; }
}
