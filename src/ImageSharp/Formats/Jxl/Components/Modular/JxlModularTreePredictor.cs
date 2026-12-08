// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Modular;

/// <summary>
/// The predictor setting of the modular tree encoder. Values 0 through 13 are the predictor codes of a tree leaf.
/// <see cref="Best"/> and <see cref="Variable"/> are encoder sets: tree learning selects one predictor for each leaf from the set.
/// </summary>
internal enum JxlModularTreePredictor : byte
{
    /// <summary>
    /// Predicts zero.
    /// </summary>
    Zero = 0,

    /// <summary>
    /// Predicts the left sample.
    /// </summary>
    Left = 1,

    /// <summary>
    /// Predicts the top sample.
    /// </summary>
    Top = 2,

    /// <summary>
    /// Predicts the mean of the left and top samples.
    /// </summary>
    Average0 = 3,

    /// <summary>
    /// Predicts the left or the top sample, the one nearer to the gradient.
    /// </summary>
    Select = 4,

    /// <summary>
    /// Predicts the gradient left + top - top-left, clamped to the range of the left and top samples.
    /// </summary>
    Gradient = 5,

    /// <summary>
    /// Predicts with the self-correcting weighted predictor.
    /// </summary>
    Weighted = 6,

    /// <summary>
    /// Predicts the top-right sample.
    /// </summary>
    TopRight = 7,

    /// <summary>
    /// Predicts the top-left sample.
    /// </summary>
    TopLeft = 8,

    /// <summary>
    /// Predicts the sample two columns to the left.
    /// </summary>
    LeftLeft = 9,

    /// <summary>
    /// Predicts the mean of the left and top-left samples.
    /// </summary>
    Average1 = 10,

    /// <summary>
    /// Predicts the mean of the top-left and top samples.
    /// </summary>
    Average2 = 11,

    /// <summary>
    /// Predicts the mean of the top and top-right samples.
    /// </summary>
    Average3 = 12,

    /// <summary>
    /// Predicts a weighted mean of six neighbor samples.
    /// </summary>
    Average4 = 13,

    /// <summary>
    /// The encoder set of the weighted and the gradient predictors.
    /// </summary>
    Best = 14,

    /// <summary>
    /// The encoder set of all 14 leaf predictors.
    /// </summary>
    Variable = 15
}
