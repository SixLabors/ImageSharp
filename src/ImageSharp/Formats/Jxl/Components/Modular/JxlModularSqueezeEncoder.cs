// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Modular;

/// <summary>
/// Applies the forward squeeze transform to a modular channel list and selects the squeeze steps by the libjxl rules.
/// </summary>
/// <remarks>
/// The row arithmetic is <see cref="JxlModularSqueeze.ForwardHorizontal"/> and <see cref="JxlModularSqueeze.ForwardVerticalPair"/>.
/// This type allocates the average and residual channels, runs those row operations and updates the channel list.
/// The caller gives channels with signed 32-bit storage that it owns. The samples have two spare signed bits for the squeeze arithmetic.
/// </remarks>
internal static class JxlModularSqueezeEncoder
{
    /// <summary>
    /// Applies the default squeeze steps to the global stream image, as libjxl does for progressive (responsive) frames.
    /// </summary>
    /// <param name="channels">The channel list of the global stream. This method replaces and adds channels.</param>
    /// <param name="metadataCount">The number of leading metadata channels.</param>
    /// <param name="groupSizeShift">The group size shift of the frame header: the group size is 128 shifted left by this value.</param>
    /// <param name="allocator">The allocator of the average and residual channels.</param>
    /// <param name="steps">An empty list that receives the applied steps, in order. <see cref="Inverse"/> reverses them.</param>
    /// <param name="header">The header of the applied squeeze, when the method returns true.</param>
    /// <returns>True when the method applies a squeeze; false when the default steps are empty.</returns>
    /// <remarks>
    /// Call this method only for a frame that is not coded group by group, uses the progressive squeeze and has a largest channel bit depth
    /// plus 2 below the bit depth limit of the codestream level. The caller adds 2 to the largest bit depth after the call, also when the
    /// method returns false, as libjxl does.
    /// </remarks>
    public static bool ForwardGlobal(
        List<JxlModularChannel> channels,
        int metadataCount,
        int groupSizeShift,
        MemoryAllocator allocator,
        List<JxlModularTransformHeader.SqueezeStep> steps,
        out JxlModularTransformHeader header)
    {
        header = default;
        if (channels.Count == metadataCount)
        {
            return false;
        }

        JxlModularChannel first = channels[metadataCount];
        int channelCount = channels.Count - metadataCount;
        bool secondMatchesFirst = channelCount > 1 && channels[metadataCount + 1].Width == first.Width && channels[metadataCount + 1].Height == first.Height;
        JxlModularSqueeze.GetDefaultSteps(first.Width, first.Height, channelCount, secondMatchesFirst, metadataCount, steps);
        if (steps.Count == 0)
        {
            return false;
        }

        // The default steps stop at an 8 x 8 preview. On a large image they can halve a group-sized channel region to nothing. Count the
        // halvings in each direction. When one direction passes 7 plus the group size shift, plus 3 when both directions have 3 or more
        // halvings, libjxl keeps the steps before the previous step and writes them as explicit steps.
        ReadOnlyMemory<JxlModularTransformHeader.SqueezeStep> written = default;
        int shiftCap = 7 + groupSizeShift;
        int horizontalCount = 0;
        int verticalCount = 0;
        for (int i = 0; i < steps.Count; i++)
        {
            if (steps[i].Horizontal)
            {
                horizontalCount++;
            }
            else
            {
                verticalCount++;
            }

            int dcBoost = Math.Min(horizontalCount, verticalCount) >= 3 ? 3 : 0;
            if (Math.Max(horizontalCount, verticalCount) > shiftCap + dcBoost)
            {
                // The cap is at least 7, so one direction has 8 steps and i is at least 7. The kept count i - 1 is positive.
                steps.RemoveRange(i - 1, steps.Count - (i - 1));
                written = steps.ToArray();
                break;
            }
        }

        Forward(channels, CollectionsMarshal.AsSpan(steps), allocator);
        header = JxlModularTransformHeader.CreateSqueeze(written);
        return true;
    }

    /// <summary>
    /// Applies squeeze steps to a channel list in order.
    /// </summary>
    /// <param name="channels">The channel list. Each step replaces each selected channel with its averages and inserts its residuals.</param>
    /// <param name="steps">The steps. Each step selects nonmetadata channels that exist when the step runs.</param>
    /// <param name="allocator">The allocator of the average and residual channels.</param>
    public static void Forward(List<JxlModularChannel> channels, ReadOnlySpan<JxlModularTransformHeader.SqueezeStep> steps, MemoryAllocator allocator)
    {
        foreach (JxlModularTransformHeader.SqueezeStep step in steps)
        {
            // In-place residuals follow the selected channels. Other residuals go to the end of the list as it is before the step.
            // A residual channel goes after the selected range, so the indices of the selected channels do not change.
            int offset = step.InPlace ? step.Begin + step.ChannelCount : channels.Count;
            for (int c = step.Begin; c < step.Begin + step.ChannelCount; c++)
            {
                JxlModularChannel source = channels[c];
                JxlModularChannel averages;
                JxlModularChannel residuals;
                if (step.Horizontal)
                {
                    SqueezeHorizontal(source, allocator, out averages, out residuals);
                }
                else
                {
                    SqueezeVertical(source, allocator, out averages, out residuals);
                }

                source.Dispose();
                channels[c] = averages;
                channels.Insert(offset + c - step.Begin, residuals);
            }
        }
    }

    /// <summary>
    /// Reverses squeeze steps on a channel list, as the decoder does.
    /// </summary>
    /// <param name="channels">
    /// The channel list after the steps. Each reversed step replaces each average channel with the reconstructed channel and removes its
    /// residual channel. This method disposes the consumed channels.
    /// </param>
    /// <param name="steps">The steps in the order of <see cref="Forward"/>. This method reverses them from the last step.</param>
    /// <param name="allocator">The allocator of the reconstructed channels.</param>
    public static void Inverse(List<JxlModularChannel> channels, ReadOnlySpan<JxlModularTransformHeader.SqueezeStep> steps, MemoryAllocator allocator)
    {
        for (int i = steps.Length - 1; i >= 0; i--)
        {
            JxlModularTransformHeader.SqueezeStep step = steps[i];

            // The forward step put in-place residuals after the selected channels, and the other residuals at the end of the list.
            int residualStart = step.InPlace ? step.Begin + step.ChannelCount : channels.Count - step.ChannelCount;
            for (int c = 0; c < step.ChannelCount; c++)
            {
                JxlModularChannel averages = channels[step.Begin + c];
                JxlModularChannel residuals = channels[residualStart + c];

                // The forward step added one to the shift of the halved direction. The reconstructed channel has the shift before it.
                JxlModularChannelLayout layout = step.Horizontal
                    ? new(new Size(averages.Width + residuals.Width, averages.Height), averages.HorizontalShift - 1, averages.VerticalShift)
                    : new(new Size(averages.Width, averages.Height + residuals.Height), averages.HorizontalShift, averages.VerticalShift - 1);

                // The inverse squeeze writes every output sample before any read.
                JxlModularChannel output = JxlModularChannel.Allocate(allocator, layout, false, AllocationOptions.None);
                JxlModularSqueeze.Apply(averages, residuals, output, step.Horizontal, CancellationToken.None);
                averages.Dispose();
                residuals.Dispose();
                channels[step.Begin + c] = output;
            }

            channels.RemoveRange(residualStart, step.ChannelCount);
        }
    }

    /// <summary>
    /// Splits the columns of one channel into averages and residuals.
    /// </summary>
    /// <param name="source">The source channel.</param>
    /// <param name="allocator">The allocator of the output channels.</param>
    /// <param name="averages">The average channel with the ceiling half of the source width.</param>
    /// <param name="residuals">The residual channel with the floor half of the source width. It is empty for a source width of 1.</param>
    private static void SqueezeHorizontal(JxlModularChannel source, MemoryAllocator allocator, out JxlModularChannel averages, out JxlModularChannel residuals)
    {
        int averageWidth = (source.Width + 1) / 2;
        int horizontalShift = source.HorizontalShift + 1;
        JxlModularChannelLayout averageLayout = new(new Size(averageWidth, source.Height), horizontalShift, source.VerticalShift);
        JxlModularChannelLayout residualLayout = new(new Size(source.Width - averageWidth, source.Height), horizontalShift, source.VerticalShift);
        averages = JxlModularChannel.Allocate(allocator, averageLayout, false, AllocationOptions.None);
        try
        {
            residuals = JxlModularChannel.Allocate(allocator, residualLayout, false, AllocationOptions.None);
        }
        catch
        {
            // If the second allocation fails, the caller gets no channels. Thus this method disposes the averages here.
            averages.Dispose();
            throw;
        }

        // The row operation writes every average and residual. An empty residual channel has no rows, so it gets an empty span.
        for (int y = 0; y < source.Height; y++)
        {
            JxlModularSqueeze.ForwardHorizontal(source.GetRow<int>(y), averages.GetRow<int>(y), residuals.IsEmpty ? [] : residuals.GetRow<int>(y));
        }
    }

    /// <summary>
    /// Splits the rows of one channel into averages and residuals.
    /// </summary>
    /// <param name="source">The source channel.</param>
    /// <param name="allocator">The allocator of the output channels.</param>
    /// <param name="averages">The average channel with the ceiling half of the source height.</param>
    /// <param name="residuals">The residual channel with the floor half of the source height. It is empty for a source height of 1.</param>
    private static void SqueezeVertical(JxlModularChannel source, MemoryAllocator allocator, out JxlModularChannel averages, out JxlModularChannel residuals)
    {
        int height = source.Height;
        int averageHeight = (height + 1) / 2;
        int verticalShift = source.VerticalShift + 1;
        JxlModularChannelLayout averageLayout = new(new Size(source.Width, averageHeight), source.HorizontalShift, verticalShift);
        JxlModularChannelLayout residualLayout = new(new Size(source.Width, height - averageHeight), source.HorizontalShift, verticalShift);
        averages = JxlModularChannel.Allocate(allocator, averageLayout, false, AllocationOptions.None);
        try
        {
            residuals = JxlModularChannel.Allocate(allocator, residualLayout, false, AllocationOptions.None);
        }
        catch
        {
            // If the second allocation fails, the caller gets no channels. Thus this method disposes the averages here.
            averages.Dispose();
            throw;
        }

        // Pair y uses rows 2y and 2y + 1. Its tendency uses the previous odd row and the average of the next pair. An absent previous
        // row, or an absent next pair, is an empty span; the row operation then uses the average of the current pair. A next pair with
        // only one row uses that row as its average.
        for (int y = 0; y < height / 2; y++)
        {
            int row = 2 * y;
            JxlModularSqueeze.ForwardVerticalPair(
                source.GetRow<int>(row),
                source.GetRow<int>(row + 1),
                y == 0 ? [] : source.GetRow<int>(row - 1),
                row + 2 < height ? source.GetRow<int>(row + 2) : [],
                row + 3 < height ? source.GetRow<int>(row + 3) : [],
                averages.GetRow<int>(y),
                residuals.GetRow<int>(y));
        }

        // The last row of an odd height has no pair. It is the last average row unchanged.
        if ((height & 1) != 0)
        {
            source.GetRow<int>(height - 1).CopyTo(averages.GetRow<int>(averageHeight - 1));
        }
    }
}
