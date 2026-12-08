// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Modular;

/// <summary>
/// The restriction on a learned modular tree. A restricted tree lets the decoder use a fast path.
/// </summary>
internal enum JxlModularTreeMode
{
    /// <summary>
    /// The tree splits only on the gradient property.
    /// </summary>
    GradientOnly,

    /// <summary>
    /// The tree uses only the weighted predictor and splits only on the weighted predictor error property.
    /// </summary>
    WeightedOnly,

    /// <summary>
    /// The tree uses neither the weighted predictor nor its error property.
    /// </summary>
    NoWeighted,

    /// <summary>
    /// The tree has no restriction.
    /// </summary>
    Default
}
