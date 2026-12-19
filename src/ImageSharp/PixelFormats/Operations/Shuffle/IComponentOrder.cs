// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.PixelFormats.Operations.Shuffle;

/// <summary>
/// Supplies a permutation to the general shuffle.
/// </summary>
internal interface IComponentOrder
{
    /// <summary>
    /// Gets four two-bit source indices. Bits 0 and 1 select the source for the first output.
    /// Bits 6 and 7 select the source for the last output.
    /// </summary>
    public static abstract byte Order { get; }
}
