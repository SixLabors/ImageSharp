// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Holds the dequantization factors of one segment for the lossy decoder.
/// </summary>
internal class Vp8QuantizationMatrix
{
    /// <summary>
    /// Gets the luma dequantization factors: index 0 is the DC factor and index 1 is the AC factor.
    /// </summary>
    public int[] Y1Mat { get; } = new int[2];

    /// <summary>
    /// Gets the luma second-order (Y2) dequantization factors: index 0 is the DC factor and index 1 is the AC factor.
    /// </summary>
    public int[] Y2Mat { get; } = new int[2];

    /// <summary>
    /// Gets the chroma dequantization factors: index 0 is the DC factor and index 1 is the AC factor.
    /// </summary>
    public int[] UvMat { get; } = new int[2];
}
