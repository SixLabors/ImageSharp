// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// The probabilities of a VP8 frame: the segment map tree and the coefficient tokens.
/// </summary>
internal class Vp8Probabilities
{
    /// <summary>
    /// The number of token positions in the coefficient table: the 16 coefficients, and one more for the read after the last coefficient.
    /// </summary>
    public const int NumPositions = 16 + 1;

    /// <summary>
    /// The distance between the probabilities of two contexts.
    /// </summary>
    public const int ContextStride = WebpConstants.NumProbas;

    /// <summary>
    /// The distance between the probabilities of two token positions.
    /// </summary>
    public const int PositionStride = WebpConstants.NumCtx * ContextStride;

    /// <summary>
    /// The distance between the probabilities of two block types.
    /// </summary>
    public const int TypeStride = NumPositions * PositionStride;

    /// <summary>
    /// The number of probabilities in the segment tree.
    /// </summary>
    private const int MbFeatureTreeProbs = 3;

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8Probabilities"/> class.
    /// </summary>
    public Vp8Probabilities()
    {
        this.Segments = new uint[MbFeatureTreeProbs];
        this.Segments.AsSpan().Fill(255);
        this.Coefficients = new byte[WebpConstants.NumTypes * TypeStride];
    }

    /// <summary>
    /// Gets the probabilities of the segment map tree.
    /// </summary>
    public uint[] Segments { get; }

    /// <summary>
    /// Gets the coefficient token probabilities, in the layout [type][position][context][probability].
    /// </summary>
    /// <remarks>
    /// The frame header gives the probabilities for each of the 8 bands. The table holds a copy for each token position, with the band of the position. Thus
    /// the token loop reads a probability with one offset, with no lookup of the band. See RFC 6386, section 13.
    /// </remarks>
    public byte[] Coefficients { get; }
}
