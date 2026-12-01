// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Holds the segment header values that the lossy encoder writes and the estimated cost of the segment map.
/// </summary>
internal class Vp8EncoderSegmentHeader
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8EncoderSegmentHeader"/> class.
    /// </summary>
    /// <param name="segmentCount">Number of segments.</param>
    public Vp8EncoderSegmentHeader(int segmentCount)
    {
        this.SegmentCount = segmentCount;
        this.UpdateMap = this.SegmentCount > 1;
        this.Size = 0;
    }

    /// <summary>
    /// Gets or sets the actual number of segments. 1 segment only = unused.
    /// </summary>
    /// <remarks>
    /// The encoder lowers the number when it merges equal segments.
    /// </remarks>
    public int SegmentCount { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to update the segment map or not. Must be false if there's only 1 segment.
    /// </summary>
    public bool UpdateMap { get; set; }

    /// <summary>
    /// Gets or sets the bit-cost for transmitting the segment map.
    /// </summary>
    public int Size { get; set; }
}
