// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Webp;

/// <summary>
/// Identifies the 256-entry histograms that the lossless encoder fills to estimate the entropy of each transform mode.
/// Each value is the index of one histogram in a buffer of <see cref="HistoTotal"/> histograms.
/// </summary>
internal enum HistogramIndex : byte
{
    /// <summary>
    /// The histogram of the alpha values.
    /// </summary>
    HistoAlpha = 0,

    /// <summary>
    /// The histogram of the alpha differences to the previous pixel.
    /// </summary>
    HistoAlphaPred,

    /// <summary>
    /// The histogram of the green values.
    /// </summary>
    HistoGreen,

    /// <summary>
    /// The histogram of the green differences to the previous pixel.
    /// </summary>
    HistoGreenPred,

    /// <summary>
    /// The histogram of the red values.
    /// </summary>
    HistoRed,

    /// <summary>
    /// The histogram of the red differences to the previous pixel.
    /// </summary>
    HistoRedPred,

    /// <summary>
    /// The histogram of the blue values.
    /// </summary>
    HistoBlue,

    /// <summary>
    /// The histogram of the blue differences to the previous pixel.
    /// </summary>
    HistoBluePred,

    /// <summary>
    /// The histogram of the red values after the subtract green transform.
    /// </summary>
    HistoRedSubGreen,

    /// <summary>
    /// The histogram of the red differences to the previous pixel after the subtract green transform.
    /// </summary>
    HistoRedPredSubGreen,

    /// <summary>
    /// The histogram of the blue values after the subtract green transform.
    /// </summary>
    HistoBlueSubGreen,

    /// <summary>
    /// The histogram of the blue differences to the previous pixel after the subtract green transform.
    /// </summary>
    HistoBluePredSubGreen,

    /// <summary>
    /// The histogram of a pixel hash. Its entropy approximates the cost of a palette.
    /// </summary>
    HistoPalette,

    /// <summary>
    /// The number of histograms.
    /// </summary>
    HistoTotal
}
