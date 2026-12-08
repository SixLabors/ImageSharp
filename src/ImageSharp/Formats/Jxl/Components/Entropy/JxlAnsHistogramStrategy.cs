// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;

/// <summary>
/// The search for the stored ANS distribution of a cluster. A distribution stores its probabilities with a precision shift, and the
/// search tries some shifts and keeps the one with the smallest stored and coded size.
/// </summary>
internal enum JxlAnsHistogramStrategy
{
    /// <summary>
    /// The shifts 0, 6 and 12.
    /// </summary>
    Fast,

    /// <summary>
    /// The even shifts from 0 to 12.
    /// </summary>
    Approximate,

    /// <summary>
    /// All shifts from 0 to 11.
    /// </summary>
    Precise
}
