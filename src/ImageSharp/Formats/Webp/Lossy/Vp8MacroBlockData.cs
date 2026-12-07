// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Data needed to reconstruct a macroblock.
/// </summary>
/// <remarks>
/// The coefficients of the macroblock are in <see cref="Vp8Decoder.Coefficients"/>, so the decoder allocates them once in pooled memory.
/// The decoder keeps one value for each macroblock column in the pooled buffer <see cref="Vp8Decoder.MacroBlockData"/>. A struct with inline
/// modes needs no allocation for each column, and the decoder changes each value in place through a reference.
/// </remarks>
internal struct Vp8MacroBlockData
{
    /// <summary>
    /// The modes. One 16x16 mode (#0) or sixteen 4x4 modes. This is a field, so that the decoder can write the modes in place.
    /// </summary>
    public InlineArray16<byte> Modes;

    /// <summary>
    /// Gets or sets a value indicating whether its intra4x4.
    /// </summary>
    public bool IsI4x4 { get; set; }

    /// <summary>
    /// Gets or sets the chroma prediction mode.
    /// </summary>
    public byte UvMode { get; set; }

    /// <summary>
    /// Gets or sets bit-wise info about the content of each sub-4x4 blocks (in decoding order).
    /// Each of the 4x4 blocks for y/u/v is associated with a 2b code according to:
    ///   code=0 -> no coefficient
    ///   code=1 -> only DC
    ///   code=2 -> first three coefficients are non-zero
    ///   code=3 -> more than three coefficients are non-zero
    /// This allows to call specialized transform functions.
    /// </summary>
    public uint NonZeroY { get; set; }

    /// <summary>
    /// Gets or sets bit-wise info about the content of each sub-4x4 blocks (in decoding order).
    /// Each of the 4x4 blocks for y/u/v is associated with a 2b code according to:
    ///   code=0 -> no coefficient
    ///   code=1 -> only DC
    ///   code=2 -> first three coefficients are non-zero
    ///   code=3 -> more than three coefficients are non-zero
    /// This allows to call specialized transform functions.
    /// </summary>
    public uint NonZeroUv { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the macroblock has no non-zero coefficients.
    /// </summary>
    public bool Skip { get; set; }

    /// <summary>
    /// Gets or sets the segment of the macroblock. It selects the quantizer and the filter strength.
    /// </summary>
    public byte Segment { get; set; }
}
