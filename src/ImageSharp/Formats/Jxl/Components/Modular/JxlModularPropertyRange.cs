// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Modular;

/// <summary>
/// A box over the two static properties: a half-open channel range and a half-open stream ID range.
/// </summary>
internal struct JxlModularPropertyRange
{
    /// <summary>
    /// Initializes a new instance of the <see cref="JxlModularPropertyRange"/> struct.
    /// </summary>
    /// <param name="channelBegin">The first channel in the range.</param>
    /// <param name="channelEnd">The channel after the last channel in the range.</param>
    /// <param name="streamBegin">The first stream ID in the range.</param>
    /// <param name="streamEnd">The stream ID after the last stream ID in the range.</param>
    public JxlModularPropertyRange(uint channelBegin, uint channelEnd, uint streamBegin, uint streamEnd)
    {
        this.ChannelBegin = channelBegin;
        this.ChannelEnd = channelEnd;
        this.StreamBegin = streamBegin;
        this.StreamEnd = streamEnd;
    }

    /// <summary>
    /// Gets or sets the first channel in the range.
    /// </summary>
    public uint ChannelBegin { get; set; }

    /// <summary>
    /// Gets or sets the channel after the last channel in the range.
    /// </summary>
    public uint ChannelEnd { get; set; }

    /// <summary>
    /// Gets or sets the first stream ID in the range.
    /// </summary>
    public uint StreamBegin { get; set; }

    /// <summary>
    /// Gets or sets the stream ID after the last stream ID in the range.
    /// </summary>
    public uint StreamEnd { get; set; }

    /// <summary>
    /// Gets the first value of a static property in the range.
    /// </summary>
    /// <param name="property">The static property: 0 for the channel, 1 for the stream ID.</param>
    /// <returns>The first value in the range.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly uint GetBegin(int property) => property == 0 ? this.ChannelBegin : this.StreamBegin;

    /// <summary>
    /// Gets the value after the last value of a static property in the range.
    /// </summary>
    /// <param name="property">The static property: 0 for the channel, 1 for the stream ID.</param>
    /// <returns>The end of the range.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly uint GetEnd(int property) => property == 0 ? this.ChannelEnd : this.StreamEnd;

    /// <summary>
    /// Sets the first value of a static property in the range.
    /// </summary>
    /// <param name="property">The static property: 0 for the channel, 1 for the stream ID.</param>
    /// <param name="value">The first value in the range.</param>
    public void SetBegin(int property, uint value)
    {
        if (property == 0)
        {
            this.ChannelBegin = value;
        }
        else
        {
            this.StreamBegin = value;
        }
    }

    /// <summary>
    /// Sets the value after the last value of a static property in the range.
    /// </summary>
    /// <param name="property">The static property: 0 for the channel, 1 for the stream ID.</param>
    /// <param name="value">The end of the range.</param>
    public void SetEnd(int property, uint value)
    {
        if (property == 0)
        {
            this.ChannelEnd = value;
        }
        else
        {
            this.StreamEnd = value;
        }
    }
}
