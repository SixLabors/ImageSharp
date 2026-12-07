// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Modular;

/// <summary>
/// The kind of modular tree for a run of streams: a learned tree or one of the predefined trees.
/// </summary>
internal enum JxlModularTreeKind
{
    /// <summary>
    /// One zero-predictor leaf, for streams whose samples are all zero.
    /// </summary>
    TrivialTreeNoPredictor,

    /// <summary>
    /// A tree learned from the samples of the streams.
    /// </summary>
    Learn,

    /// <summary>
    /// One zero-predictor leaf, for the AC metadata of a transcoded JPEG image, whose samples are all zero.
    /// </summary>
    JpegTranscodeAcMetadata,

    /// <summary>
    /// One left-predictor leaf, for the AC metadata at effort 3 and below.
    /// </summary>
    FastAcMetadata,

    /// <summary>
    /// The fixed AC metadata tree. It splits on the channel, the row and the left sample.
    /// </summary>
    AcMetadata,

    /// <summary>
    /// A fixed balanced tree of weighted-predictor leaves that splits on the weighted predictor error property.
    /// </summary>
    WeightedFixedDc,

    /// <summary>
    /// A fixed balanced tree of gradient-predictor leaves that splits on the gradient property.
    /// </summary>
    GradientFixedDc
}
