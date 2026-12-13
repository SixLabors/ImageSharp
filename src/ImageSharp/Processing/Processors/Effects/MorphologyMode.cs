// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Processing.Processors.Effects;

/// <summary>
/// Defines the morphological operation to apply to an image.
/// </summary>
public enum MorphologyMode : byte
{
    /// <summary>
    /// Replaces each pixel with the channel-wise minimum across its neighborhood.
    /// </summary>
    Erode = 0,

    /// <summary>
    /// Replaces each pixel with the channel-wise maximum across its neighborhood.
    /// </summary>
    Dilate = 1
}
