// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Diagnostics.CodeAnalysis;

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Holds the chroma DC diffusion errors of one macroblock: three errors for each of the two chroma channels.
/// The six values are kept in one flat inline buffer, channel by channel.
/// </summary>
internal struct Vp8DiffusionErrors
{
    /// <summary>
    /// The errors. The error at <c>index</c> of channel <c>channel</c> is at <c>(channel * 3) + index</c>.
    /// </summary>
    private InlineArray6<int> values;

    /// <summary>
    /// Gets a reference to one diffusion error.
    /// </summary>
    /// <param name="channel">The chroma channel: 0 for U, 1 for V.</param>
    /// <param name="index">The error index in the channel, from 0 to 2.</param>
    /// <returns>The reference to the error.</returns>
    [UnscopedRef]
    public ref int this[int channel, int index] => ref this.values[(channel * 3) + index];
}
