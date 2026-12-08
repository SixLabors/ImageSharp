// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Diagnostics;

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Holds the mode decisions and the segment data of one macroblock for the encoder.
/// </summary>
/// <remarks>
/// The encoder keeps one value for each macroblock in one pooled buffer, so the type is a struct. The default value is
/// a 4x4 prediction, chroma mode 0, no skip, segment 0 and susceptibility 0.
/// </remarks>
[DebuggerDisplay("Type: {MacroBlockType}, Alpha: {Alpha}, UvMode: {UvMode}")]
internal struct Vp8MacroBlockInfo
{
    /// <summary>
    /// Gets or sets the luma prediction type: 16x16 or 4x4.
    /// </summary>
    public Vp8MacroBlockType MacroBlockType { get; set; }

    /// <summary>
    /// Gets or sets the chroma prediction mode.
    /// </summary>
    public int UvMode { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether all quantized coefficients are zero, so the macroblock can be skipped.
    /// </summary>
    public bool Skip { get; set; }

    /// <summary>
    /// Gets or sets the segment, from 0 to 3.
    /// </summary>
    public int Segment { get; set; }

    /// <summary>
    /// Gets or sets the susceptibility. The analysis stores the mixed susceptibility, and the segment assignment replaces it with the segment center.
    /// </summary>
    public int Alpha { get; set; }
}
