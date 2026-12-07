// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Modular;

/// <summary>
/// The residual multiplier of the channels and streams in one box of static properties. Tree learning splits the tree along the box
/// edges and gives each leaf inside the box this multiplier.
/// </summary>
internal struct JxlModularMultiplierInfo : IComparable<JxlModularMultiplierInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="JxlModularMultiplierInfo"/> struct.
    /// </summary>
    /// <param name="range">The box of channels and stream IDs.</param>
    /// <param name="multiplier">The residual multiplier, the quantization factor of the channels.</param>
    public JxlModularMultiplierInfo(JxlModularPropertyRange range, uint multiplier)
    {
        this.Range = range;
        this.Multiplier = multiplier;
    }

    /// <summary>
    /// Gets or sets the box of channels and stream IDs.
    /// </summary>
    public JxlModularPropertyRange Range { get; set; }

    /// <summary>
    /// Gets or sets the residual multiplier.
    /// </summary>
    public uint Multiplier { get; set; }

    /// <summary>
    /// Compares the entries by channel range, then by stream range, then by multiplier.
    /// </summary>
    /// <param name="other">The other entry.</param>
    /// <returns>A negative value when this entry comes first, zero when the entries are equal, else a positive value.</returns>
    public readonly int CompareTo(JxlModularMultiplierInfo other)
    {
        JxlModularPropertyRange range = this.Range;
        JxlModularPropertyRange otherRange = other.Range;
        int result = range.ChannelBegin.CompareTo(otherRange.ChannelBegin);
        if (result == 0)
        {
            result = range.ChannelEnd.CompareTo(otherRange.ChannelEnd);
        }

        if (result == 0)
        {
            result = range.StreamBegin.CompareTo(otherRange.StreamBegin);
        }

        if (result == 0)
        {
            result = range.StreamEnd.CompareTo(otherRange.StreamEnd);
        }

        return result != 0 ? result : this.Multiplier.CompareTo(other.Multiplier);
    }
}
