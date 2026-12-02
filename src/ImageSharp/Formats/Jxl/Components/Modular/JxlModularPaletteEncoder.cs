// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Numerics.Tensors;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Formats.Jxl.Components.ColorConverters;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Modular;

/// <summary>
/// Applies the forward palette transforms of the modular encoder (color palettes, channel palettes, lossy and delta palettes) and
/// selects them by the libjxl rules.
/// </summary>
/// <remarks>
/// A palette replaces a run of equally shaped channels with one index channel and inserts the palette as a new first metadata channel.
/// Row c of the palette channel holds component c of each entry. The decoder side is <see cref="JxlModularPalette"/>; the implicit colors
/// and the implicit deltas come from its <see cref="JxlModularPalette.GetValues"/>.
/// The caller gives channels with signed 32-bit storage that it owns.
/// </remarks>
internal static class JxlModularPaletteEncoder
{
    /// <summary>
    /// The default largest number of palette colors. A negative value of the same size asks for image order instead of luma order.
    /// </summary>
    public const int DefaultPaletteColors = 1 << 10;

    /// <summary>
    /// The default channel palette limit of the global stream: a channel gets a palette when fewer than this percentage of the values
    /// in its range occur.
    /// </summary>
    public const float DefaultChannelColorsPreTransformPercent = 95;

    /// <summary>
    /// The default channel palette limit of a group stream, in percent of the value range of the channel.
    /// </summary>
    public const float DefaultChannelColorsPercent = 80;

    /// <summary>
    /// The largest value range of a channel palette that uses a lookup table. A larger range uses a hash table.
    /// </summary>
    private const int MaximumLookupTableSize = 1 << 16;

    /// <summary>
    /// The number of implicit colors: the 4-level cube with 64 entries and the 5-level cube with 125 entries.
    /// </summary>
    private const int ImplicitColorCount = 189;

    /// <summary>
    /// The number of entries of the 4-level implicit cube. The 5-level cube follows it.
    /// </summary>
    private const int SmallCubeEntries = 64;

    /// <summary>
    /// The number of entries of the 5-level implicit cube.
    /// </summary>
    private const int LargeCubeEntries = 125;

    /// <summary>
    /// The number of implicit delta indices, from -143 through -1.
    /// </summary>
    private const int ImplicitDeltaCount = 143;

    /// <summary>
    /// The largest bit depth of the implicit palette values.
    /// </summary>
    private const int MaximumImplicitBitDepth = 24;

    /// <summary>
    /// The zero predictor.
    /// </summary>
    private const byte ZeroPredictor = 0;

    /// <summary>
    /// The predictor of the lossy palette deltas: (6 * N - 2 * NN + 7 * W + WW + NEE + 3 * NE + 8) / 16.
    /// </summary>
    private const byte Average4Predictor = 13;

    /// <summary>
    /// The largest number of explicit delta entries of a lossy palette.
    /// </summary>
    private const int MaximumDeltaCount = 128;

    /// <summary>
    /// The entry flag of a color that the scan has found in the image.
    /// </summary>
    private const int SeenFlag = 1;

    /// <summary>
    /// The entry flag of an implicit color.
    /// </summary>
    private const int ImplicitFlag = 2;

    /// <summary>
    /// The first capacity of the growable cross color table.
    /// </summary>
    private const int CrossTableCapacity = 256;

    /// <summary>
    /// Gets the channel palette percentage of the global stream by the libjxl rules.
    /// </summary>
    /// <param name="lossless">Whether the modular part of the frame is lossless.</param>
    /// <param name="xyb">Whether the frame uses XYB.</param>
    /// <param name="lossyPalette">Whether the lossy palette option is set.</param>
    /// <param name="effort">The encoding effort from 1 through 10.</param>
    /// <param name="hasColor">Whether the image has color channels.</param>
    /// <param name="bitsPerSample">The bits per sample of the color channels.</param>
    /// <returns>The percentage to give <see cref="TryPalettes"/>, or 0 for no channel palettes.</returns>
    public static float GetGlobalChannelColorsPercent(bool lossless, bool xyb, bool lossyPalette, int effort, bool hasColor, int bitsPerSample)
    {
        // Lossy coding clears the lossy palette option, and lossy XYB coding also clears the channel palette before the color transform.
        bool lossyPaletteUsed = lossless && lossyPalette;
        float percent = !lossless && xyb ? 0 : DefaultChannelColorsPreTransformPercent;
        return !lossyPaletteUsed && (effort >= 2 || (hasColor && bitsPerSample > 8)) ? percent : 0;
    }

    /// <summary>
    /// Gets a value indicating whether the global stream tries palettes, by the libjxl rules.
    /// </summary>
    /// <param name="groupwise">Whether the frame codes each group without a global image.</param>
    /// <param name="lossless">Whether the modular part of the frame is lossless.</param>
    /// <param name="responsive">Whether the frame uses the progressive squeeze.</param>
    /// <param name="lossyPalette">Whether the lossy palette option is set.</param>
    /// <returns>True when the caller runs <see cref="TryPalettes"/> on the global stream.</returns>
    /// <remarks>
    /// A global palette interpolates badly in a progressive preview, so progressive lossless coding has no global palette. A lossy palette
    /// is always global.
    /// </remarks>
    public static bool UsesGlobalPalettes(bool groupwise, bool lossless, bool responsive, bool lossyPalette)
        => !groupwise && ((lossless && lossyPalette) || !(responsive && lossless));

    /// <summary>
    /// Gets a value indicating whether each group stream tries local palettes, by the libjxl rules.
    /// </summary>
    /// <param name="lossless">Whether the modular part of the frame is lossless.</param>
    /// <param name="responsive">Whether the frame uses the progressive squeeze.</param>
    /// <param name="lossyPalette">Whether the lossy palette option is set.</param>
    /// <param name="effort">The encoding effort from 1 through 10.</param>
    /// <returns>True when the caller runs <see cref="TryPalettes"/> on each group stream with <see cref="DefaultChannelColorsPercent"/>.</returns>
    public static bool UsesLocalPalettes(bool lossless, bool responsive, bool lossyPalette, int effort)
        => lossless && !responsive && !lossyPalette && effort >= 5;

    /// <summary>
    /// Tries the palettes of one stream image in the libjxl order: a palette of all nonmetadata channels, then a palette of all but the
    /// last channel, then a palette of each remaining channel.
    /// </summary>
    /// <param name="channels">The channel list of the stream. Each applied palette changes it.</param>
    /// <param name="metadataCount">The number of leading metadata channels. Each applied palette adds one.</param>
    /// <param name="bitDepth">The bit depth of the stream image.</param>
    /// <param name="maxBitDepth">The largest channel bit depth. Channel palettes set it to the bit depth of their indices.</param>
    /// <param name="maxValue">The largest channel value. A channel palette lowers it to its largest index.</param>
    /// <param name="paletteColors">
    /// The largest number of colors of a color palette, negative for image order instead of luma order, or 0 for no color palette. Lossy
    /// modular coding gives 0.
    /// </param>
    /// <param name="lossyPalette">Whether a three-channel color palette can be lossy. Lossy modular coding gives false.</param>
    /// <param name="channelColorsPercent">The channel palette percentage, or 0 for no channel palettes.</param>
    /// <param name="effort">The encoding effort from 1 through 10.</param>
    /// <param name="allocator">The allocator of the channel and scratch buffers.</param>
    /// <param name="headers">The list that receives the header of each applied palette, in order.</param>
    /// <remarks>
    /// At effort 8 and higher, a palette stays only when the estimated coded size does not increase. At lower efforts each possible palette
    /// stays.
    /// </remarks>
    public static void TryPalettes(
        List<JxlModularChannel> channels,
        ref int metadataCount,
        int bitDepth,
        ref int maxBitDepth,
        ref int maxValue,
        int paletteColors,
        bool lossyPalette,
        float channelColorsPercent,
        int effort,
        MemoryAllocator allocator,
        List<JxlModularTransformHeader> headers)
    {
        float costBefore = 0;
        int didPalette = 0;

        // The first nonmetadata channel has the size of the stream image.
        float pixelCount = (float)channels[metadataCount].Width * channels[metadataCount].Height;
        int colorChannelCount = channels.Count - metadataCount;

        // The size estimate of the libjxl rules when the effort does not estimate the cost: 4.8 bits per pixel for 8-bit RGB.
        float arbitraryBitsPerPixel = 0.2f * bitDepth * colorChannelCount;

        // A rejected palette at effort 8 and higher needs its source channels back. The list holds them until the cost decision.
        List<JxlModularChannel>? sources = effort >= 8 ? [] : null;

        if (paletteColors != 0 || lossyPalette)
        {
            costBefore = effort >= 7 ? JxlModularRct.EstimateCost(CollectionsMarshal.AsSpan(channels), allocator) : pixelCount * arbitraryBitsPerPixel;

            // The color limit grows with the pixel count and the estimated bits per pixel: a large palette does not help a small image,
            // and a palette helps less when the image is mostly flat or smooth.
            int colorLimit = Math.Min((int)((costBefore * 0.0005f) + (pixelCount / 128) + 128), Math.Abs(paletteColors));
            bool ordered = paletteColors >= 0;

            // First all nonmetadata channels, for example RGBA.
            if (colorChannelCount > 1)
            {
                bool lossy = lossyPalette && colorChannelCount == 3;
                byte predictor = lossy ? Average4Predictor : ZeroPredictor;
                bool applied = MaybeForward(
                    channels,
                    ref metadataCount,
                    metadataCount,
                    colorChannelCount,
                    colorLimit,
                    ordered,
                    lossy,
                    predictor,
                    bitDepth,
                    effort,
                    costBefore,
                    allocator,
                    sources,
                    headers);

                didPalette = applied ? 1 : 0;
            }

            // Then all but the last channel, for example RGB with a separate alpha or CMY with a separate K.
            if (didPalette == 0 && colorChannelCount > 3)
            {
                byte predictor = lossyPalette ? Average4Predictor : ZeroPredictor;
                bool applied = MaybeForward(
                    channels,
                    ref metadataCount,
                    metadataCount,
                    colorChannelCount - 1,
                    colorLimit,
                    ordered,
                    lossyPalette,
                    predictor,
                    bitDepth,
                    effort,
                    costBefore,
                    allocator,
                    sources,
                    headers);

                didPalette = applied ? 1 : 0;
            }
        }

        if (channelColorsPercent <= 0)
        {
            return;
        }

        // Then each remaining channel, as the channel compaction of FLIF. The index channel of a color palette is not one of them.
        int channelCount = channels.Count - metadataCount - didPalette;
        int originalBitDepth = maxBitDepth;
        maxBitDepth = 0;
        if (channelCount > 0 && (didPalette != 0 || costBefore == 0))
        {
            costBefore = effort >= 8 ? JxlModularRct.EstimateCost(CollectionsMarshal.AsSpan(channels), allocator) : 0;
        }

        for (int i = didPalette; i < channelCount + didPalette; i++)
        {
            int begin = metadataCount + i;
            GetRange(channels[begin], out int minimum, out int maximum);

            // A palette helps when fewer than the given percentage of the values in the range occur, and when the palette is smaller than
            // one sixteenth of the pixel count.
            long valueCount = (long)maximum - minimum + 1;
            int colorLimit = Math.Min((int)(pixelCount / 16), (int)(channelColorsPercent / 100.0 * valueCount));
            if (MaybeForwardChannel(
                channels,
                ref metadataCount,
                begin,
                colorLimit,
                minimum,
                maximum,
                bitDepth,
                effort,
                costBefore,
                allocator,
                sources,
                headers,
                out int colorCount))
            {
                // The indices are 0 through colorCount - 1 and each index occurs, so the largest index is colorCount - 1. The bit depth
                // is ceil(log2(largest index)), as libjxl computes it.
                int largest = colorCount - 1;
                maxValue = Math.Min(maxValue, largest);
                int channelBitDepth = largest > 1 ? BitOperations.Log2((uint)largest - 1) + 1 : 0;
                maxBitDepth = Math.Max(maxBitDepth, channelBitDepth);
            }
            else
            {
                maxBitDepth = originalBitDepth;
            }
        }
    }

    /// <summary>
    /// Applies one forward palette to a run of equally shaped nonmetadata channels.
    /// </summary>
    /// <param name="channels">The channel list. On success the index channel replaces the run and the palette becomes channel 0.</param>
    /// <param name="metadataCount">The number of leading metadata channels. On success it grows by one.</param>
    /// <param name="begin">The first channel of the run.</param>
    /// <param name="channelCount">The number of channels of the run. A lossy palette needs 3 or more channels.</param>
    /// <param name="colorLimit">The largest number of explicit colors. More colors cancel a lossless palette.</param>
    /// <param name="ordered">Whether the colors are in luma order instead of image order.</param>
    /// <param name="lossy">Whether the palette can change colors, with error diffusion and delta entries.</param>
    /// <param name="predictor">The predictor of the delta entries: the zero predictor or another nonweighted predictor.</param>
    /// <param name="bitDepth">The bit depth of the stream image.</param>
    /// <param name="allocator">The allocator of the channel and scratch buffers.</param>
    /// <param name="header">The header of the palette, when the method returns true.</param>
    /// <returns>True when the palette is applied; false when the channels do not fit the palette rules.</returns>
    public static bool Forward(
        List<JxlModularChannel> channels,
        ref int metadataCount,
        int begin,
        int channelCount,
        int colorLimit,
        bool ordered,
        bool lossy,
        byte predictor,
        int bitDepth,
        MemoryAllocator allocator,
        out JxlModularTransformHeader header)
    {
        if (!lossy && channelCount == 1)
        {
            header = default;
            if (!CanForward(channels, begin, 1, colorLimit, false, bitDepth))
            {
                return false;
            }

            GetRange(channels[begin], out int minimum, out int maximum);
            return ForwardChannel(channels, ref metadataCount, begin, colorLimit, minimum, maximum, allocator, null, out header);
        }

        return ForwardColors(channels, ref metadataCount, begin, channelCount, colorLimit, ordered, lossy, predictor, bitDepth, allocator, null, out header);
    }

    /// <summary>
    /// Applies a color palette and keeps it only when the cost rules of the effort accept it.
    /// </summary>
    /// <param name="channels">The channel list.</param>
    /// <param name="metadataCount">The number of leading metadata channels.</param>
    /// <param name="begin">The first channel of the run.</param>
    /// <param name="channelCount">The number of channels of the run.</param>
    /// <param name="colorLimit">The largest number of explicit colors.</param>
    /// <param name="ordered">Whether the colors are in luma order.</param>
    /// <param name="lossy">Whether the palette can change colors.</param>
    /// <param name="predictor">The predictor of the delta entries.</param>
    /// <param name="bitDepth">The bit depth of the stream image.</param>
    /// <param name="effort">The encoding effort.</param>
    /// <param name="costBefore">The estimated size before the palette.</param>
    /// <param name="allocator">The allocator.</param>
    /// <param name="sources">The list that holds the source channels until the cost decision, or null when no decision is needed.</param>
    /// <param name="headers">The list that receives the header of an applied palette.</param>
    /// <returns>True when the palette stays.</returns>
    private static bool MaybeForward(
        List<JxlModularChannel> channels,
        ref int metadataCount,
        int begin,
        int channelCount,
        int colorLimit,
        bool ordered,
        bool lossy,
        byte predictor,
        int bitDepth,
        int effort,
        float costBefore,
        MemoryAllocator allocator,
        List<JxlModularChannel>? sources,
        List<JxlModularTransformHeader> headers)
    {
        if (!ForwardColors(
            channels,
            ref metadataCount,
            begin,
            channelCount,
            colorLimit,
            ordered,
            lossy,
            predictor,
            bitDepth,
            allocator,
            sources,
            out JxlModularTransformHeader header))
        {
            return false;
        }

        return Decide(channels, ref metadataCount, begin, effort, costBefore, allocator, sources, headers, header);
    }

    /// <summary>
    /// Applies a channel palette and keeps it only when the cost rules of the effort accept it.
    /// </summary>
    /// <param name="channels">The channel list.</param>
    /// <param name="metadataCount">The number of leading metadata channels.</param>
    /// <param name="begin">The channel.</param>
    /// <param name="colorLimit">The largest number of values.</param>
    /// <param name="minimum">The smallest value of the channel.</param>
    /// <param name="maximum">The largest value of the channel.</param>
    /// <param name="bitDepth">The bit depth of the stream image.</param>
    /// <param name="effort">The encoding effort.</param>
    /// <param name="costBefore">The estimated size before the palette.</param>
    /// <param name="allocator">The allocator.</param>
    /// <param name="sources">The list that holds the source channel until the cost decision, or null when no decision is needed.</param>
    /// <param name="headers">The list that receives the header of an applied palette.</param>
    /// <param name="colorCount">The number of palette values, when the method returns true.</param>
    /// <returns>True when the palette stays.</returns>
    private static bool MaybeForwardChannel(
        List<JxlModularChannel> channels,
        ref int metadataCount,
        int begin,
        int colorLimit,
        int minimum,
        int maximum,
        int bitDepth,
        int effort,
        float costBefore,
        MemoryAllocator allocator,
        List<JxlModularChannel>? sources,
        List<JxlModularTransformHeader> headers,
        out int colorCount)
    {
        colorCount = 0;
        if (!CanForward(channels, begin, 1, colorLimit, false, bitDepth)
            || !ForwardChannel(channels, ref metadataCount, begin, colorLimit, minimum, maximum, allocator, sources, out JxlModularTransformHeader header))
        {
            return false;
        }

        colorCount = header.ColorCount;
        return Decide(channels, ref metadataCount, begin, effort, costBefore, allocator, sources, headers, header);
    }

    /// <summary>
    /// Keeps an applied palette, or removes it when effort 8 or higher estimates a larger coded size.
    /// </summary>
    /// <param name="channels">The channel list after the palette.</param>
    /// <param name="metadataCount">The number of leading metadata channels after the palette.</param>
    /// <param name="begin">The first source channel position before the palette.</param>
    /// <param name="effort">The encoding effort.</param>
    /// <param name="costBefore">The estimated size before the palette.</param>
    /// <param name="allocator">The allocator.</param>
    /// <param name="sources">The source channels, or null when the palette was applied in place.</param>
    /// <param name="headers">The list that receives the header of a kept palette.</param>
    /// <param name="header">The header of the palette.</param>
    /// <returns>True when the palette stays.</returns>
    private static bool Decide(
        List<JxlModularChannel> channels,
        ref int metadataCount,
        int begin,
        int effort,
        float costBefore,
        MemoryAllocator allocator,
        List<JxlModularChannel>? sources,
        List<JxlModularTransformHeader> headers,
        JxlModularTransformHeader header)
    {
        if (sources is null || effort < 8)
        {
            headers.Add(header);
            return true;
        }

        float costAfter;
        try
        {
            costAfter = JxlModularRct.EstimateCost(CollectionsMarshal.AsSpan(channels), allocator);
        }
        catch
        {
            // The channel list holds the palette and the index channel, which the caller disposes. The source channels are only in
            // the source list, so they return to the pool here.
            foreach (JxlModularChannel source in sources)
            {
                source.Dispose();
            }

            sources.Clear();
            throw;
        }

        if (costAfter > costBefore)
        {
            // Remove the palette and the new index channel, and put the untouched source channels back. This is the exact inverse.
            channels[0].Dispose();
            channels.RemoveAt(0);
            metadataCount--;
            channels[begin].Dispose();
            channels[begin] = sources[0];
            channels.InsertRange(begin + 1, CollectionsMarshal.AsSpan(sources)[1..]);
            sources.Clear();
            return false;
        }

        foreach (JxlModularChannel source in sources)
        {
            source.Dispose();
        }

        sources.Clear();
        headers.Add(header);
        return true;
    }

    /// <summary>
    /// Checks the libjxl preconditions of a palette.
    /// </summary>
    /// <param name="channels">The channel list.</param>
    /// <param name="begin">The first channel of the run.</param>
    /// <param name="channelCount">The number of channels of the run.</param>
    /// <param name="colorLimit">The largest number of colors.</param>
    /// <param name="lossy">Whether the palette is lossy.</param>
    /// <param name="bitDepth">The bit depth of the stream image.</param>
    /// <returns>True when the channels have one shape, the bit depth is below 32, and a lossless palette allows 2 or more colors.</returns>
    private static bool CanForward(List<JxlModularChannel> channels, int begin, int channelCount, int colorLimit, bool lossy, int bitDepth)
    {
        if (bitDepth >= 32 || (!lossy && colorLimit < 2))
        {
            return false;
        }

        for (int c = begin + 1; c < begin + channelCount; c++)
        {
            if (!channels[begin].HasSameShape(channels[c]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Gets the smallest and the largest value of a channel.
    /// </summary>
    /// <param name="channel">The nonempty channel.</param>
    /// <param name="minimum">The smallest value.</param>
    /// <param name="maximum">The largest value.</param>
    private static void GetRange(JxlModularChannel channel, out int minimum, out int maximum)
    {
        // The shared tensor operations compare whole rows in vector lanes.
        minimum = int.MaxValue;
        maximum = int.MinValue;
        for (int y = 0; y < channel.Height; y++)
        {
            ReadOnlySpan<int> row = channel.GetRow<int>(y);
            minimum = Math.Min(minimum, TensorPrimitives.Min(row));
            maximum = Math.Max(maximum, TensorPrimitives.Max(row));
        }
    }

    /// <summary>
    /// Applies a lossless palette to one channel: the palette holds the values that occur, in ascending order.
    /// </summary>
    /// <param name="channels">The channel list.</param>
    /// <param name="metadataCount">The number of leading metadata channels.</param>
    /// <param name="begin">The channel.</param>
    /// <param name="colorLimit">The largest number of values.</param>
    /// <param name="minimum">The smallest value of the channel.</param>
    /// <param name="maximum">The largest value of the channel.</param>
    /// <param name="allocator">The allocator.</param>
    /// <param name="sources">The list that receives the source channel, or null to write the indices in place.</param>
    /// <param name="header">The header of the palette, when the method returns true.</param>
    /// <returns>True when the channel has at most <paramref name="colorLimit"/> values.</returns>
    private static bool ForwardChannel(
        List<JxlModularChannel> channels,
        ref int metadataCount,
        int begin,
        int colorLimit,
        int minimum,
        int maximum,
        MemoryAllocator allocator,
        List<JxlModularChannel>? sources,
        out JxlModularTransformHeader header)
    {
        header = default;
        JxlModularChannel source = channels[begin];
        long range = (long)maximum - minimum + 1;

        // An index channel separate from the source is owned here until the commit. In place, it is the source, which the list owns.
        JxlModularChannel palette = default;
        JxlModularChannel indices = default;
        try
        {
            int colorCount;
            if (range > MaximumLookupTableSize)
            {
                // A lookup table over the range would use too much memory. A hash table holds the values instead. A channel has at most
                // one value for each sample, so the sample count also limits the table size.
                int capacity = (int)Math.Min(colorLimit, (long)source.Width * source.Height) + 1;
                using IMemoryOwner<int> tableOwner = allocator.Allocate<int>(ColorTable.GetBufferLength(capacity, 1));
                ColorTable table = new(tableOwner.Memory.Span, capacity, 1);
                Span<int> value = [0];
                for (int y = 0; y < source.Height; y++)
                {
                    ReadOnlySpan<int> row = source.GetRow<int>(y);
                    for (int x = 0; x < row.Length; x++)
                    {
                        // Equal neighbors are common. They need no table probe.
                        if (x > 0 && row[x] == row[x - 1])
                        {
                            continue;
                        }

                        value[0] = row[x];
                        table.FindOrAdd(value, out bool added);
                        if (added && table.Count > colorLimit)
                        {
                            return false;
                        }
                    }
                }

                colorCount = table.Count;
                palette = JxlModularChannel.Allocate(allocator, new JxlModularChannelLayout(new Size(colorCount, 1), -1, -1), false, AllocationOptions.None);
                Span<int> values = palette.GetRow<int>(0);
                for (int entry = 0; entry < colorCount; entry++)
                {
                    values[entry] = table.GetColor(entry)[0];
                }

                // The palette is in ascending order. The value of a table entry becomes its palette index.
                values.Sort();
                for (int index = 0; index < colorCount; index++)
                {
                    value[0] = values[index];
                    table.Values[table.Find(value)] = index;
                }

                indices = sources is null ? source : JxlModularChannel.Allocate(allocator, source.Layout, false, AllocationOptions.None);
                for (int y = 0; y < source.Height; y++)
                {
                    ReadOnlySpan<int> row = source.GetRow<int>(y);
                    Span<int> output = indices.GetRow<int>(y);
                    int index = 0;
                    for (int x = 0; x < row.Length; x++)
                    {
                        // In place, output[x - 1] has replaced row[x - 1]. So the test uses the saved previous value, not row[x - 1].
                        int current = row[x];
                        if (x == 0 || current != value[0])
                        {
                            value[0] = current;
                            index = table.Values[table.Find(value)];
                        }

                        output[x] = index;
                    }
                }
            }
            else
            {
                // Mark each value that occurs. The marks are scatter writes to data-dependent addresses, so this pass is scalar.
                using IMemoryOwner<int> lookupOwner = allocator.Allocate<int>((int)range, AllocationOptions.Clean);
                Span<int> lookup = lookupOwner.Memory.Span;
                colorCount = 0;
                for (int y = 0; y < source.Height; y++)
                {
                    foreach (int sample in source.GetRow<int>(y))
                    {
                        ref int used = ref lookup[sample - minimum];
                        if (used == 0)
                        {
                            used = 1;
                            if (++colorCount > colorLimit)
                            {
                                return false;
                            }
                        }
                    }
                }

                palette = JxlModularChannel.Allocate(allocator, new JxlModularChannelLayout(new Size(colorCount, 1), -1, -1), false, AllocationOptions.None);
                Span<int> values = palette.GetRow<int>(0);
                int index = 0;
                for (int i = 0; i < lookup.Length; i++)
                {
                    if (lookup[i] != 0)
                    {
                        values[index] = i + minimum;
                        lookup[i] = index;
                        index++;
                    }
                }

                // The index channel can be the source channel. The row driver loads each block before it stores the block.
                indices = sources is null ? source : JxlModularChannel.Allocate(allocator, source.Layout, false, AllocationOptions.None);
                LookupOperator operation = new(lookup, minimum);
                for (int y = 0; y < source.Height; y++)
                {
                    JxlSampleConverter.Encode(source.GetRow<int>(y), indices.GetRow<int>(y), operation);
                }
            }

            Commit(channels, ref metadataCount, begin, 1, indices, palette, sources);
            palette = default;
            indices = default;
            header = JxlModularTransformHeader.CreatePalette(begin, 1, colorCount, 0, ZeroPredictor);
            return true;
        }
        finally
        {
            palette.Dispose();
            if (sources is not null)
            {
                indices.Dispose();
            }
        }
    }

    /// <summary>
    /// Replaces the source channels with the index channel and inserts the palette as channel 0.
    /// </summary>
    /// <param name="channels">The channel list.</param>
    /// <param name="metadataCount">The number of leading metadata channels. It grows by one.</param>
    /// <param name="begin">The first source channel.</param>
    /// <param name="channelCount">The number of source channels.</param>
    /// <param name="indices">The index channel. It is the first source channel when <paramref name="sources"/> is null.</param>
    /// <param name="palette">The palette channel.</param>
    /// <param name="sources">The list that receives the source channels, or null to release them.</param>
    private static void Commit(
        List<JxlModularChannel> channels,
        ref int metadataCount,
        int begin,
        int channelCount,
        JxlModularChannel indices,
        JxlModularChannel palette,
        List<JxlModularChannel>? sources)
    {
        if (sources is null)
        {
            // The first source channel holds the indices now. The other source channels are no longer needed.
            for (int c = begin + 1; c < begin + channelCount; c++)
            {
                channels[c].Dispose();
            }
        }
        else
        {
            sources.Clear();
            sources.AddRange(CollectionsMarshal.AsSpan(channels).Slice(begin, channelCount));
        }

        channels[begin] = indices;
        channels.RemoveRange(begin + 1, channelCount - 1);
        channels.Insert(0, palette);
        metadataCount++;
    }

    /// <summary>
    /// Applies a color palette to a run of channels. A lossy palette of 8 or more bits runs a first pass that collects the delta entries.
    /// </summary>
    /// <param name="channels">The channel list.</param>
    /// <param name="metadataCount">The number of leading metadata channels.</param>
    /// <param name="begin">The first channel of the run.</param>
    /// <param name="channelCount">The number of channels of the run.</param>
    /// <param name="colorLimit">The largest number of explicit colors.</param>
    /// <param name="ordered">Whether the colors are in luma order.</param>
    /// <param name="lossy">Whether the palette can change colors.</param>
    /// <param name="predictor">The predictor of the delta entries.</param>
    /// <param name="bitDepth">The bit depth of the stream image.</param>
    /// <param name="allocator">The allocator.</param>
    /// <param name="sources">The list that receives the source channels, or null to write the indices in place.</param>
    /// <param name="header">The header of the palette, when the method returns true.</param>
    /// <returns>True when the palette is applied.</returns>
    private static bool ForwardColors(
        List<JxlModularChannel> channels,
        ref int metadataCount,
        int begin,
        int channelCount,
        int colorLimit,
        bool ordered,
        bool lossy,
        byte predictor,
        int bitDepth,
        MemoryAllocator allocator,
        List<JxlModularChannel>? sources,
        out JxlModularTransformHeader header)
    {
        header = default;
        if (!CanForward(channels, begin, channelCount, colorLimit, lossy, bitDepth))
        {
            return false;
        }

        // The first pass maps the image with the implicit deltas only. It collects the residuals of the chosen entries and their distances,
        // which give the explicit delta entries of the second pass. Both passes share the predictor: a pass without deltas sets it to zero.
        Dictionary<(int First, int Second, int Third), double>? deltaFrequencies = null;
        if (lossy && bitDepth >= 8)
        {
            deltaFrequencies = [];
            if (!Iterate(
                channels,
                ref metadataCount,
                begin,
                channelCount,
                colorLimit,
                ordered,
                lossy,
                ref predictor,
                bitDepth,
                deltaFrequencies,
                false,
                allocator,
                sources,
                out _))
            {
                return false;
            }
        }

        return Iterate(
            channels,
            ref metadataCount,
            begin,
            channelCount,
            colorLimit,
            ordered,
            lossy,
            ref predictor,
            bitDepth,
            deltaFrequencies,
            true,
            allocator,
            sources,
            out header);
    }

    /// <summary>
    /// Runs one pass of a color palette: it builds the palette, maps each pixel to an index and, in the final pass, applies the palette.
    /// </summary>
    /// <param name="channels">The channel list.</param>
    /// <param name="metadataCount">The number of leading metadata channels.</param>
    /// <param name="begin">The first channel of the run.</param>
    /// <param name="channelCount">The number of channels of the run.</param>
    /// <param name="colorLimit">The largest number of explicit colors.</param>
    /// <param name="ordered">Whether the colors are in luma order.</param>
    /// <param name="lossy">Whether the palette can change colors.</param>
    /// <param name="predictor">The predictor of the delta entries. A pass that uses no delta sets it to the zero predictor.</param>
    /// <param name="bitDepth">The bit depth of the stream image.</param>
    /// <param name="deltaFrequencies">The weighted frequencies of the bucketed residuals of the first lossy pass, or null.</param>
    /// <param name="finalPass">Whether this pass applies the palette. A first lossy pass only collects the residuals.</param>
    /// <param name="allocator">The allocator.</param>
    /// <param name="sources">The list that receives the source channels, or null to write the indices in place.</param>
    /// <param name="header">The header of the palette, when the final pass returns true.</param>
    /// <returns>True when the pass succeeds.</returns>
    private static bool Iterate(
        List<JxlModularChannel> channels,
        ref int metadataCount,
        int begin,
        int channelCount,
        int colorLimit,
        bool ordered,
        bool lossy,
        ref byte predictor,
        int bitDepth,
        Dictionary<(int First, int Second, int Third), double>? deltaFrequencies,
        bool finalPass,
        MemoryAllocator allocator,
        List<JxlModularChannel>? sources,
        out JxlModularTransformHeader header)
    {
        header = default;
        ReadOnlySpan<JxlModularChannel> colors = CollectionsMarshal.AsSpan(channels).Slice(begin, channelCount);
        int width = colors[0].Width;
        int height = colors[0].Height;
        int implicitBitDepth = Math.Min(bitDepth, MaximumImplicitBitDepth);

        // The explicit deltas of the final lossy pass are the most frequent residuals of the first pass.
        using IMemoryOwner<int>? deltaOwner = lossy ? allocator.Allocate<int>(3 * MaximumDeltaCount) : null;
        Span<int> deltas = deltaOwner is null ? [] : deltaOwner.Memory.Span;
        int deltaCount = finalPass && deltaFrequencies is not null ? FindFrequentDeltas(deltaFrequencies, width * height, bitDepth, deltas, allocator) : 0;

        // Scratch layout: [one row of each channel | row mask | one color | implicit colors by component | implicit operator table |
        // table entry of each implicit color].
        int implicitColorsStart = (channelCount * width) + width + channelCount;
        int implicitScratchStart = implicitColorsStart + (channelCount * ImplicitColorCount);
        int scratchLength = implicitScratchStart + JxlModularPalette.ImplicitEntryCount + ImplicitColorCount;
        using IMemoryOwner<int> scratchOwner = allocator.Allocate<int>(scratchLength);
        Span<int> scratch = scratchOwner.Memory.Span;
        Span<int> rowColors = scratch[..(channelCount * width)];
        Span<int> mask = scratch.Slice(channelCount * width, width);
        Span<int> color = scratch.Slice((channelCount * width) + width, channelCount);
        Span<int> implicitColors = scratch.Slice(implicitColorsStart, channelCount * ImplicitColorCount);
        Span<int> implicitScratch = scratch.Slice(implicitScratchStart, JxlModularPalette.ImplicitEntryCount);
        Span<int> implicitEntries = scratch.Slice(scratchLength - ImplicitColorCount, ImplicitColorCount);

        // Lossy palettes start with the colors that make a cross of 5 equal pixels more often than 5 times plus 1% of the pixel count.
        int crossCount = 0;
        IMemoryOwner<int>? crossOwner = null;
        try
        {
            if (lossy)
            {
                crossCount = FindCrossColors(colors, rowColors, mask, color, allocator, out crossOwner);
            }

            // The table holds the implicit colors, the cross colors and at most colorLimit + 1 scanned colors. An image has at most one
            // color for each pixel, so the pixel count also limits the table size.
            int capacity = (int)Math.Min(colorLimit, (long)width * height) + 1 + ImplicitColorCount + crossCount;
            using IMemoryOwner<int> tableOwner = allocator.Allocate<int>(ColorTable.GetBufferLength(capacity, channelCount) + capacity);
            Span<int> tableBuffer = tableOwner.Memory.Span;
            ColorTable table = new(tableBuffer[..^capacity], capacity, channelCount);
            Span<int> order = tableBuffer[^capacity..];

            // Add the implicit colors without the seen flag. Component 3 and higher of an implicit color is zero.
            for (int c = 0; c < channelCount; c++)
            {
                JxlModularPalette.GetValues([], implicitScratch, c, implicitBitDepth, 0, implicitColors.Slice(c * ImplicitColorCount, ImplicitColorCount));
            }

            for (int k = 0; k < ImplicitColorCount; k++)
            {
                for (int c = 0; c < channelCount; c++)
                {
                    color[c] = implicitColors[(c * ImplicitColorCount) + k];
                }

                int entry = table.FindOrAdd(color, out _);
                table.Flags[entry] |= ImplicitFlag;
                implicitEntries[k] = entry;
            }

            int orderCount = 0;
            int seenCount = 0;
            if (crossOwner is not null)
            {
                // The cross colors are in lexicographic order. They are seen colors and the first explicit colors.
                Span<int> crossColors = crossOwner.Memory.Span[..(crossCount * channelCount)];
                for (int i = 0; i < crossCount; i++)
                {
                    int entry = table.FindOrAdd(crossColors.Slice(i * channelCount, channelCount), out _);
                    table.Flags[entry] |= SeenFlag;
                    seenCount++;
                    order[orderCount++] = entry;
                }
            }

            // Scan the image. A new color that is not implicit becomes the next explicit color in image order.
            int implicitUsed = 0;
            for (int y = 0; y < height; y++)
            {
                LoadRow(colors, y, rowColors);
                MarkRepeats(rowColors, channelCount, width, mask);
                int previous = 0;
                for (int x = 0; x < width; x++)
                {
                    // A lossy palette stops when it has the color limit.
                    if (lossy && seenCount >= colorLimit)
                    {
                        break;
                    }

                    int entry = previous;
                    if (mask[x] == 0)
                    {
                        GetColor(rowColors, width, x, color);
                        entry = table.FindOrAdd(color, out _);
                        ref int flags = ref table.Flags[entry];
                        if ((flags & SeenFlag) == 0)
                        {
                            flags |= SeenFlag;
                            seenCount++;
                            if ((flags & ImplicitFlag) != 0)
                            {
                                implicitUsed++;
                            }
                            else
                            {
                                order[orderCount++] = entry;
                                if (orderCount > colorLimit)
                                {
                                    return false;
                                }
                            }
                        }
                    }

                    table.Counts[entry]++;
                    previous = entry;
                }
            }

            int colorCount = deltaCount + orderCount;

            // A palette with one color does not help.
            if (!lossy && colorCount + implicitUsed == 1)
            {
                return false;
            }

            // An implicit color that occurs more than 10 times also gets an explicit entry. libjxl tests each implicit index, so a color
            // that two implicit indices share at a low bit depth gets two entries.
            for (int k = 0; k < ImplicitColorCount; k++)
            {
                if (table.Counts[implicitEntries[k]] > 10)
                {
                    colorCount++;
                    order[orderCount++] = implicitEntries[k];
                }
            }

            for (int k = 0; k < ImplicitColorCount; k++)
            {
                table.Values[implicitEntries[k]] = colorCount + k;
            }

            // Row c of the palette holds component c: first the deltas, then the colors. The extra components of a delta are zero.
            JxlModularChannel palette = JxlModularChannel.Allocate(
                allocator, new JxlModularChannelLayout(new Size(colorCount, channelCount), -1, -1), false, AllocationOptions.Clean);

            // An index channel separate from the first color is owned here until the commit. In place, it is the first color, which
            // the list owns.
            JxlModularChannel indices = default;
            try
            {
                for (int c = 0; c < 3 && deltaCount > 0; c++)
                {
                    deltas.Slice(c * MaximumDeltaCount, deltaCount).CopyTo(palette.GetRow<int>(c));
                }

                ReadOnlySpan<int> colorOrder = order[..orderCount];
                if (ordered && channelCount >= 3 && orderCount > 1)
                {
                    SortByLuma(ref table, order[..orderCount], allocator);
                }

                for (int index = 0; index < colorOrder.Length; index++)
                {
                    ReadOnlySpan<int> entryColor = table.GetColor(colorOrder[index]);
                    for (int c = 0; c < channelCount; c++)
                    {
                        palette.GetRow<int>(c)[deltaCount + index] = entryColor[c];
                    }

                    table.Values[colorOrder[index]] = index;
                }

                if (finalPass)
                {
                    indices = sources is null ? colors[0] : JxlModularChannel.Allocate(allocator, colors[0].Layout, false, AllocationOptions.None);
                }

                bool deltaUsed = false;
                if (lossy)
                {
                    Dictionary<(int First, int Second, int Third), double>? collected = finalPass ? null : deltaFrequencies;
                    deltaUsed = MapLossy(colors, palette, indices, colorCount, deltaCount, predictor, bitDepth, collected, finalPass, allocator);
                }
                else
                {
                    for (int y = 0; y < height; y++)
                    {
                        LoadRow(colors, y, rowColors);
                        MarkRepeats(rowColors, channelCount, width, mask);
                        Span<int> output = indices.GetRow<int>(y);
                        int index = 0;
                        for (int x = 0; x < width; x++)
                        {
                            // The scan read the row from the copy, so an in-place output does not change the colors that follow.
                            if (mask[x] == 0)
                            {
                                GetColor(rowColors, width, x, color);
                                index = table.Values[table.Find(color)];
                            }

                            output[x] = index;
                        }
                    }
                }

                if (!deltaUsed)
                {
                    predictor = ZeroPredictor;
                }

                if (!finalPass)
                {
                    return true;
                }

                Commit(channels, ref metadataCount, begin, channelCount, indices, palette, sources);
                palette = default;
                indices = default;
                header = JxlModularTransformHeader.CreatePalette(begin, channelCount, colorCount - deltaCount, deltaCount, predictor);
                return true;
            }
            finally
            {
                palette.Dispose();
                if (sources is not null)
                {
                    indices.Dispose();
                }
            }
        }
        finally
        {
            crossOwner?.Dispose();
        }
    }

    /// <summary>
    /// Copies one row of each channel into a planar scratch row.
    /// </summary>
    /// <param name="colors">The channels.</param>
    /// <param name="y">The row.</param>
    /// <param name="rowColors">The output: component c is at c times the width.</param>
    private static void LoadRow(ReadOnlySpan<JxlModularChannel> colors, int y, Span<int> rowColors)
    {
        int width = colors[0].Width;
        for (int c = 0; c < colors.Length; c++)
        {
            colors[c].GetRow<int>(y).CopyTo(rowColors.Slice(c * width, width));
        }
    }

    /// <summary>
    /// Copies the components of one pixel from a planar scratch row.
    /// </summary>
    /// <param name="rowColors">The planar row.</param>
    /// <param name="width">The row width.</param>
    /// <param name="x">The column.</param>
    /// <param name="color">The output components.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void GetColor(ReadOnlySpan<int> rowColors, int width, int x, Span<int> color)
    {
        for (int c = 0; c < color.Length; c++)
        {
            color[c] = rowColors[(c * width) + x];
        }
    }

    /// <summary>
    /// Marks each pixel of a planar row that has the color of its left neighbor.
    /// </summary>
    /// <param name="rowColors">The planar row.</param>
    /// <param name="channelCount">The number of components.</param>
    /// <param name="width">The row width.</param>
    /// <param name="mask">The output: -1 for a repeated color, else 0. Column 0 is 0.</param>
    private static void MarkRepeats(ReadOnlySpan<int> rowColors, int channelCount, int width, Span<int> mask)
    {
        mask[0] = 0;
        mask[1..width].Fill(-1);
        for (int c = 0; c < channelCount; c++)
        {
            ReadOnlySpan<int> plane = rowColors.Slice(c * width, width);
            AndEqual(mask[1..width], plane[1..], plane[..^1]);
        }
    }

    /// <summary>
    /// Clears each mask entry where two rows differ.
    /// </summary>
    /// <param name="mask">The mask: -1 or 0 for each column.</param>
    /// <param name="first">The first row, with the mask length.</param>
    /// <param name="second">The second row, with the mask length.</param>
    private static void AndEqual(Span<int> mask, ReadOnlySpan<int> first, ReadOnlySpan<int> second)
    {
        ref int maskRef = ref MemoryMarshal.GetReference(mask);
        ref int firstRef = ref MemoryMarshal.GetReference(first);
        ref int secondRef = ref MemoryMarshal.GetReference(second);
        int x = 0;

        // Lane i is column x + i. The equality mask is -1 in equal lanes and 0 elsewhere, as the scalar test.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = mask.Length.Vector512Count<int>();
            for (nuint block = 0; block < count; block++, x += Vector512<int>.Count)
            {
                Vector512<int> equal = Vector512.Equals(Vector512.LoadUnsafe(ref firstRef, (nuint)x), Vector512.LoadUnsafe(ref secondRef, (nuint)x));
                (Vector512.LoadUnsafe(ref maskRef, (nuint)x) & equal).StoreUnsafe(ref maskRef, (nuint)x);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (mask.Length - x).Vector256Count<int>();
            for (nuint block = 0; block < count; block++, x += Vector256<int>.Count)
            {
                Vector256<int> equal = Vector256.Equals(Vector256.LoadUnsafe(ref firstRef, (nuint)x), Vector256.LoadUnsafe(ref secondRef, (nuint)x));
                (Vector256.LoadUnsafe(ref maskRef, (nuint)x) & equal).StoreUnsafe(ref maskRef, (nuint)x);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint count = (mask.Length - x).Vector128Count<int>();
            for (nuint block = 0; block < count; block++, x += Vector128<int>.Count)
            {
                Vector128<int> equal = Vector128.Equals(Vector128.LoadUnsafe(ref firstRef, (nuint)x), Vector128.LoadUnsafe(ref secondRef, (nuint)x));
                (Vector128.LoadUnsafe(ref maskRef, (nuint)x) & equal).StoreUnsafe(ref maskRef, (nuint)x);
            }
        }

        for (; x < mask.Length; x++)
        {
            if (first[x] != second[x])
            {
                mask[x] = 0;
            }
        }
    }

    /// <summary>
    /// Finds the colors of a lossy palette that make a cross often: a pixel with 4 equal neighbors.
    /// </summary>
    /// <param name="colors">The channels.</param>
    /// <param name="rowColors">The planar scratch row.</param>
    /// <param name="mask">The scratch mask row.</param>
    /// <param name="color">The scratch color.</param>
    /// <param name="allocator">The allocator.</param>
    /// <param name="owner">The owner of the found colors in lexicographic order, or null when there are none.</param>
    /// <returns>The number of found colors.</returns>
    private static int FindCrossColors(
        ReadOnlySpan<JxlModularChannel> colors,
        Span<int> rowColors,
        Span<int> mask,
        Span<int> color,
        MemoryAllocator allocator,
        out IMemoryOwner<int>? owner)
    {
        owner = null;
        int channelCount = colors.Length;
        int width = colors[0].Width;
        int height = colors[0].Height;
        if (width < 3 || height < 3)
        {
            return 0;
        }

        // The number of cross colors is not known. The table doubles when it is full.
        int capacity = CrossTableCapacity;
        IMemoryOwner<int> tableOwner = allocator.Allocate<int>(ColorTable.GetBufferLength(capacity, channelCount));
        try
        {
            ColorTable table = new(tableOwner.Memory.Span, capacity, channelCount);
            Span<int> interior = mask[..(width - 2)];
            for (int y = 1; y + 1 < height; y++)
            {
                // A vector pass marks the interior pixels whose 4 neighbors have their color, then a scalar pass counts them.
                interior.Fill(-1);
                for (int c = 0; c < channelCount; c++)
                {
                    ReadOnlySpan<int> row = colors[c].GetRow<int>(y);
                    ReadOnlySpan<int> center = row[1..^1];
                    AndEqual(interior, center, row[..^2]);
                    AndEqual(interior, center, row[2..]);
                    AndEqual(interior, center, colors[c].GetRow<int>(y - 1)[1..^1]);
                    AndEqual(interior, center, colors[c].GetRow<int>(y + 1)[1..^1]);
                }

                LoadRow(colors, y, rowColors);
                for (int x = 1; x + 1 < width; x++)
                {
                    if (interior[x - 1] == 0)
                    {
                        continue;
                    }

                    GetColor(rowColors, width, x, color);
                    if (table.Count == capacity && table.Find(color) < 0)
                    {
                        Grow(ref table, ref tableOwner, ref capacity, channelCount, allocator);
                    }

                    table.Counts[table.FindOrAdd(color, out _)]++;
                }
            }

            // Keep the colors above the frequency bound, in the lexicographic order of a sorted color map.
            long bound = 5 + (long)((float)((long)height * width) * 0.01f);
            int found = 0;
            for (int entry = 0; entry < table.Count; entry++)
            {
                if (table.Counts[entry] > bound)
                {
                    table.Values[found++] = entry;
                }
            }

            if (found == 0)
            {
                return 0;
            }

            // At most 100 colors pass the bound, so an insertion sort is enough.
            Span<int> selected = table.Values[..found];
            for (int i = 1; i < found; i++)
            {
                int entry = selected[i];
                int j = i - 1;
                while (j >= 0 && table.GetColor(selected[j]).SequenceCompareTo(table.GetColor(entry)) > 0)
                {
                    selected[j + 1] = selected[j];
                    j--;
                }

                selected[j + 1] = entry;
            }

            owner = allocator.Allocate<int>(found * channelCount);
            Span<int> output = owner.Memory.Span;
            for (int i = 0; i < found; i++)
            {
                table.GetColor(selected[i]).CopyTo(output.Slice(i * channelCount, channelCount));
            }

            return found;
        }
        finally
        {
            tableOwner.Dispose();
        }
    }

    /// <summary>
    /// Doubles the capacity of a color table and copies its entries and counts.
    /// </summary>
    /// <param name="table">The table. It is replaced.</param>
    /// <param name="owner">The owner of the table buffer. It is replaced and the old owner is released.</param>
    /// <param name="capacity">The capacity. It doubles.</param>
    /// <param name="channelCount">The number of components.</param>
    /// <param name="allocator">The allocator.</param>
    private static void Grow(ref ColorTable table, ref IMemoryOwner<int> owner, ref int capacity, int channelCount, MemoryAllocator allocator)
    {
        int newCapacity = capacity * 2;
        IMemoryOwner<int> newOwner = allocator.Allocate<int>(ColorTable.GetBufferLength(newCapacity, channelCount));
        ColorTable newTable = new(newOwner.Memory.Span, newCapacity, channelCount);
        for (int entry = 0; entry < table.Count; entry++)
        {
            newTable.FindOrAdd(table.GetColor(entry), out _);
            newTable.Counts[entry] = table.Counts[entry];
        }

        owner.Dispose();
        owner = newOwner;
        table = newTable;
        capacity = newCapacity;
    }

    /// <summary>
    /// Sorts the explicit colors: first the colors that occur more than 4 times from bright to dark, then the other colors from dark to
    /// bright.
    /// </summary>
    /// <param name="table">The color table with the counts of the scan.</param>
    /// <param name="order">The table entries of the explicit colors. They are sorted in place.</param>
    /// <param name="allocator">The allocator.</param>
    private static void SortByLuma(ref ColorTable table, Span<int> order, MemoryAllocator allocator)
    {
        // The key is the luma plus 0.1, times 1 plus the alpha when there is a fourth component. A color that occurs more than 4 times
        // gets the negative key. Each sort key holds the float key in its high half, mapped to an int with the same order, and the position
        // in its low half. So equal keys keep the image order and the sort is deterministic.
        using IMemoryOwner<long> keyOwner = allocator.Allocate<long>(order.Length);
        Span<long> keys = keyOwner.Memory.Span;
        for (int i = 0; i < order.Length; i++)
        {
            ReadOnlySpan<int> entryColor = table.GetColor(order[i]);
            float luma = (0.299f * entryColor[0]) + (0.587f * entryColor[1]) + (0.114f * entryColor[2]) + 0.1f;
            if (entryColor.Length > 3)
            {
                luma *= 1f + entryColor[3];
            }

            if (table.Counts[order[i]] > 4)
            {
                luma = -luma;
            }

            int bits = BitConverter.SingleToInt32Bits(luma);
            int sortable = bits >= 0 ? bits : bits ^ int.MaxValue;
            keys[i] = ((long)sortable << 32) | (uint)i;
        }

        keys.Sort(order);
    }

    /// <summary>
    /// Gets the explicit delta entries of a lossy palette from the residual frequencies of the first pass.
    /// </summary>
    /// <param name="frequencies">The summed fourth roots of the distances, by bucketed residual.</param>
    /// <param name="pixelCount">The number of pixels.</param>
    /// <param name="bitDepth">The bit depth of the stream image.</param>
    /// <param name="deltas">The output: component c of entry i is at c times 128 plus i.</param>
    /// <param name="allocator">The allocator of the sort buffer.</param>
    /// <returns>The number of delta entries, at most 128.</returns>
    private static int FindFrequentDeltas(
        Dictionary<(int First, int Second, int Third), double> frequencies,
        int pixelCount,
        int bitDepth,
        Span<int> deltas,
        MemoryAllocator allocator)
    {
        if (frequencies.Count == 0)
        {
            return 0;
        }

        // Weight each frequency by the size of its residual, then sort by weight. Equal weights sort by the residual, so the order is
        // deterministic.
        int bucket = 3 << Math.Max(0, bitDepth - 8);
        float multiplier = 1f / pixelCount;
        using IMemoryOwner<KeyValuePair<(int First, int Second, int Third), double>> sortedOwner =
            allocator.Allocate<KeyValuePair<(int First, int Second, int Third), double>>(frequencies.Count);
        Span<KeyValuePair<(int First, int Second, int Third), double>> sorted = sortedOwner.Memory.Span;
        Span<float> zero = [0, 0, 0];
        Span<int> residual = [0, 0, 0];
        int i = 0;
        foreach (KeyValuePair<(int First, int Second, int Third), double> pair in frequencies)
        {
            residual[0] = pair.Key.First;
            residual[1] = pair.Key.Second;
            residual[2] = pair.Key.Third;
            float distance = MathF.Sqrt(GetColorDistance(zero, residual)) + 1;
            sorted[i++] = new KeyValuePair<(int First, int Second, int Third), double>(pair.Key, pair.Value * ((double)distance * multiplier));
        }

        sorted.Sort(static (a, b) => a.Value != b.Value ? b.Value.CompareTo(a.Value) : a.Key.CompareTo(b.Key));

        // The weight bound 17 comes from libjxl tuning.
        int count = 0;
        foreach (KeyValuePair<(int First, int Second, int Third), double> pair in sorted)
        {
            if (count >= MaximumDeltaCount || pair.Value < 17)
            {
                break;
            }

            deltas[count] = pair.Key.First * bucket;
            deltas[MaximumDeltaCount + count] = pair.Key.Second * bucket;
            deltas[(2 * MaximumDeltaCount) + count] = pair.Key.Third * bucket;
            count++;
        }

        return count;
    }

    /// <summary>
    /// Divides with rounding to the nearest integer, and halves away from zero, symmetric around zero.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="divisor">The positive divisor.</param>
    /// <returns>The rounded quotient.</returns>
    private static int RoundDivide(int value, int divisor)
        => value < 0 ? -((-value + (divisor / 2)) / divisor) : (value + (divisor / 2)) / divisor;

    /// <summary>
    /// Gets the perceptual distance between a target color and a palette color.
    /// </summary>
    /// <param name="target">The target color with the diffused error.</param>
    /// <param name="candidate">The palette color.</param>
    /// <returns>The weighted squared distance plus the squared difference of the weighted sums.</returns>
    /// <remarks>
    /// The vector search uses the same float operations in the same order, so both give the same value.
    /// </remarks>
    private static float GetColorDistance(ReadOnlySpan<float> target, ReadOnlySpan<int> candidate)
    {
        // The first three components get more weight where they are brighter than the average.
        float average = 0;
        if (target.Length >= 3)
        {
            average = (target[0] + candidate[0] + target[1] + candidate[1] + target[2] + candidate[2]) * (1.21f / 3.0f);
        }

        float distance = 0;
        float targetSum = 0;
        float candidateSum = 0;
        for (int c = 0; c < target.Length; c++)
        {
            float difference = target[c] - candidate[c];
            float weight = c == 0 ? 3 : c == 1 ? 5 : 2;
            if (c < 3 && target[c] + candidate[c] >= average)
            {
                weight += c == 2 ? 1.12f : 1.15f;

                // libjxl makes this comparison in double precision.
                if (c == 2 && target[2] + candidate[2] < 1.22 * average)
                {
                    weight -= 0.5f;
                }
            }

            distance += difference * difference * weight * weight;
            int sumWeight = c == 0 ? 3 : c == 1 ? 5 : 1;
            targetSum += target[c] * sumWeight;
            candidateSum += candidate[c] * sumWeight;
        }

        distance *= 4;
        float sumDifference = targetSum - candidateSum;
        return distance + (sumDifference * sumDifference);
    }

    /// <summary>
    /// Gets the implicit palette index of the cube color nearest to a color.
    /// </summary>
    /// <param name="color">The clamped color.</param>
    /// <param name="colorCount">The number of explicit entries, deltas included.</param>
    /// <param name="bitDepth">The implicit bit depth, at most 24.</param>
    /// <param name="largeCube">True for the 5-level cube; false for the 4-level cube.</param>
    /// <returns>The implicit index.</returns>
    private static int GetImplicitIndex(ReadOnlySpan<int> color, int colorCount, int bitDepth, bool largeCube)
    {
        long index = 0;
        long quant = (1L << bitDepth) - 1;
        long half = bitDepth > 1 ? 1L << (bitDepth - 1) : 0;
        long multiplier = 1;
        foreach (int component in color)
        {
            long value = component;
            if (largeCube)
            {
                index += ((4 * value) + half) / quant * multiplier;
                multiplier *= 5;
            }
            else
            {
                // The 4-level cube is offset by 1 / 8 of the range.
                value = Math.Max(0, value - (1L << Math.Max(0, bitDepth - 3)));
                index += Math.Min(((4 * value) + half) / quant, 3) * multiplier;
                multiplier *= 4;
            }
        }

        return (int)(index + colorCount + (largeCube ? SmallCubeEntries : 0));
    }

    /// <summary>
    /// Maps each pixel to the palette entry with the smallest distance plus index penalty, with error diffusion, as the lossy palette of
    /// libjxl does.
    /// </summary>
    /// <param name="colors">The source channels.</param>
    /// <param name="palette">The palette channel: deltas, then colors.</param>
    /// <param name="indices">The index channel of the final pass.</param>
    /// <param name="colorCount">The number of explicit entries, deltas included.</param>
    /// <param name="deltaCount">The number of explicit delta entries.</param>
    /// <param name="predictor">The predictor of the delta entries.</param>
    /// <param name="bitDepth">The bit depth of the stream image.</param>
    /// <param name="deltaFrequencies">The map that collects the residuals in the first pass, or null in the final pass.</param>
    /// <param name="finalPass">Whether the pass diffuses the error into the targets and writes the indices.</param>
    /// <param name="allocator">The allocator.</param>
    /// <returns>True when a chosen entry is a delta.</returns>
    private static bool MapLossy(
        ReadOnlySpan<JxlModularChannel> colors,
        JxlModularChannel palette,
        JxlModularChannel indices,
        int colorCount,
        int deltaCount,
        byte predictor,
        int bitDepth,
        Dictionary<(int First, int Second, int Third), double>? deltaFrequencies,
        bool finalPass,
        MemoryAllocator allocator)
    {
        int channelCount = colors.Length;
        int width = colors[0].Width;
        int height = colors[0].Height;
        int implicitBitDepth = Math.Min(bitDepth, MaximumImplicitBitDepth);

        // Candidate j is index j - 143. The table covers the implicit deltas, the explicit entries and the implicit cubes.
        int stride = ImplicitDeltaCount + colorCount + ImplicitColorCount;
        int searchEnd = ImplicitDeltaCount + colorCount;
        int deltaEnd = ImplicitDeltaCount + deltaCount;

        // Int layout: [candidates by component | 3 quantized rows by component | source row | operator table | clamped color |
        // predictions | best values]. Float layout: [penalties | 3 error rows by component | targets].
        int errorStride = width + 4;
        int rowLength = channelCount * width;
        int intLength = (channelCount * stride) + (4 * rowLength) + JxlModularPalette.ImplicitEntryCount + (3 * channelCount);
        int floatLength = searchEnd + (3 * channelCount * errorStride) + channelCount;
        using IMemoryOwner<int> intOwner = allocator.Allocate<int>(intLength);
        using IMemoryOwner<float> floatOwner = allocator.Allocate<float>(floatLength, AllocationOptions.Clean);
        Span<int> ints = intOwner.Memory.Span;
        Span<float> floats = floatOwner.Memory.Span;
        Span<int> candidates = ints[..(channelCount * stride)];
        Span<int> quantized = ints.Slice(channelCount * stride, 3 * rowLength);
        Span<int> rowColors = ints.Slice((channelCount * stride) + (3 * rowLength), rowLength);
        Span<int> lookupScratch = ints.Slice((channelCount * stride) + (4 * rowLength), JxlModularPalette.ImplicitEntryCount);
        Span<int> clamped = ints.Slice(intLength - (3 * channelCount), channelCount);
        Span<int> predictions = ints.Slice(intLength - (2 * channelCount), channelCount);
        Span<int> best = ints.Slice(intLength - channelCount, channelCount);
        Span<float> penalties = floats[..searchEnd];
        Span<float> errors = floats.Slice(searchEnd, 3 * channelCount * errorStride);
        Span<float> targets = floats.Slice(floatLength - channelCount, channelCount);

        // Each component value of each candidate comes from the shared palette lookup of the decoder.
        for (int c = 0; c < channelCount; c++)
        {
            ReadOnlySpan<int> explicitValues = colorCount == 0 ? [] : palette.GetRow<int>(c);
            JxlModularPalette.GetValues(explicitValues, lookupScratch, c, implicitBitDepth, -ImplicitDeltaCount, candidates.Slice(c * stride, stride));
        }

        // The index penalty favors the cheap implicit deltas and charges the explicit entries.
        for (int j = 0; j < searchEnd; j++)
        {
            int index = j - ImplicitDeltaCount;
            penalties[j] = index == -1 ? -124 : index < 0 ? -2 * index : index < deltaCount ? 250 : 150;
        }

        float scale = 32f / (1L << Math.Max(0, 2 * (implicitBitDepth - 8)));
        long maximumValue = (1L << bitDepth) - 1;
        int lengthLimit = 38 << Math.Max(0, implicitBitDepth - 8);
        int bucket = 3 << Math.Max(0, bitDepth - 8);
        bool deltaUsed = false;
        int firstErrorRow = 0;
        Span<int> ideal = [0, 0, 0];

        for (int y = 0; y < height; y++)
        {
            LoadRow(colors, y, rowColors);
            Span<int> output = finalPass ? indices.GetRow<int>(y) : default;
            int errorRow0 = firstErrorRow;
            int errorRow1 = (firstErrorRow + 1) % 3;
            int errorRow2 = (firstErrorRow + 2) % 3;
            for (int x = 0; x < width; x++)
            {
                for (int c = 0; c < channelCount; c++)
                {
                    predictions[c] = predictor == ZeroPredictor ? 0 : Predict(predictor, quantized.Slice(c * 3 * width, 3 * width), width, x, y);
                }

                float bestDistance = float.PositiveInfinity;
                int bestCandidate = 0;
                int bestIndex = 0;

                // Two error diffusion strengths compete. In the first pass the targets have no diffused error, so both are the same.
                for (int strength = 0; strength < 2; strength++)
                {
                    double multiplier = strength == 0 ? 0.55 : 0.75;
                    float targetSum = 0;
                    for (int c = 0; c < channelCount; c++)
                    {
                        float error = errors[(((errorRow0 * channelCount) + c) * errorStride) + x + 2];
                        float target = (float)(rowColors[(c * width) + x] + (finalPass ? multiplier * error : 0));
                        targets[c] = target;
                        clamped[c] = (int)Math.Clamp((long)MathF.Round(target, MidpointRounding.AwayFromZero), 0, maximumValue);
                        targetSum += target * (c == 0 ? 3 : c == 1 ? 5 : 1);
                    }

                    float searchDistance = bestDistance;
                    int searchCandidate = bestCandidate;
                    SearchCandidates(
                        candidates,
                        stride,
                        channelCount,
                        searchEnd,
                        deltaEnd,
                        penalties,
                        targets,
                        predictions,
                        targetSum,
                        scale,
                        best,
                        ref searchDistance,
                        ref searchCandidate);
                    if (searchDistance < bestDistance)
                    {
                        bestDistance = searchDistance;
                        bestCandidate = searchCandidate;
                        bestIndex = searchCandidate - ImplicitDeltaCount;
                        SetIdeal(targets, predictions, ideal);
                    }

                    // Then the nearest colors of the two implicit cubes. Their candidates follow the explicit entries in the table.
                    for (int cube = 0; cube < 2; cube++)
                    {
                        int index = GetImplicitIndex(clamped, colorCount, implicitBitDepth, cube == 1);
                        int offset = index - colorCount;
                        int candidate = searchEnd + (offset < SmallCubeEntries ? offset : SmallCubeEntries + ((offset - SmallCubeEntries) % LargeCubeEntries));
                        for (int c = 0; c < channelCount; c++)
                        {
                            best[c] = candidates[(c * stride) + candidate];
                        }

                        float distance = (scale * GetColorDistance(targets, best)) + (offset < SmallCubeEntries ? 70 : 256);
                        if (distance < bestDistance)
                        {
                            bestDistance = distance;
                            bestCandidate = candidate;
                            bestIndex = index;
                            SetIdeal(targets, predictions, ideal);
                        }
                    }
                }

                // A delta entry adds the prediction. The implicit deltas have negative indices.
                bool isDelta = bestCandidate < deltaEnd;
                deltaUsed |= isDelta;
                for (int c = 0; c < channelCount; c++)
                {
                    best[c] = candidates[(c * stride) + bestCandidate] + (isDelta ? predictions[c] : 0);
                    quantized[(c * 3 * width) + ((y % 3) * width) + x] = best[c];
                }

                if (deltaFrequencies is not null)
                {
                    // Bucket the residuals as a simple clustering. Zero residuals carry no delta.
                    (int First, int Second, int Third) key = (RoundDivide(ideal[0], bucket), RoundDivide(ideal[1], bucket), RoundDivide(ideal[2], bucket));
                    if (key != (0, 0, 0))
                    {
                        ref double frequency = ref CollectionsMarshal.GetValueRefOrAddDefault(deltaFrequencies, key, out _);
                        frequency += Math.Sqrt(Math.Sqrt(bestDistance));
                    }
                }

                // Diffuse the error of the last targets. A long error vector is shortened to the length limit first.
                float lengthError = 0;
                for (int c = 0; c < channelCount; c++)
                {
                    float localError = targets[c] - best[c];
                    lengthError += localError * localError;
                }

                lengthError = MathF.Sqrt(lengthError);
                float modulate = lengthError > lengthLimit ? lengthLimit / lengthError : 1f;
                for (int c = 0; c < channelCount; c++)
                {
                    Span<float> row0 = errors.Slice(((errorRow0 * channelCount) + c) * errorStride, errorStride);
                    Span<float> row1 = errors.Slice(((errorRow1 * channelCount) + c) * errorStride, errorStride);
                    Span<float> row2 = errors.Slice(((errorRow2 * channelCount) + c) * errorStride, errorStride);
                    Diffuse(targets[c] - best[c], modulate, row0, row1, row2, x);
                }

                if (finalPass)
                {
                    output[x] = bestIndex;
                }
            }

            // Rotate the error rows: row 1 becomes row 0, row 2 becomes row 1, and the old row 0 is cleared as the new row 2.
            for (int c = 0; c < channelCount; c++)
            {
                errors.Slice(((firstErrorRow * channelCount) + c) * errorStride, errorStride).Clear();
            }

            firstErrorRow = (firstErrorRow + 1) % 3;
        }

        return deltaUsed;
    }

    /// <summary>
    /// Stores the residual of the targets against the predictions, truncated toward zero, for the first three components.
    /// </summary>
    /// <param name="targets">The targets.</param>
    /// <param name="predictions">The predictions.</param>
    /// <param name="ideal">The output residuals.</param>
    private static void SetIdeal(ReadOnlySpan<float> targets, ReadOnlySpan<int> predictions, Span<int> ideal)
    {
        for (int c = 0; c < 3; c++)
        {
            ideal[c] = (int)(targets[c] - predictions[c]);
        }
    }

    /// <summary>
    /// Predicts one quantized sample from its quantized neighbors with the modular edge rules.
    /// </summary>
    /// <param name="predictor">The nonweighted predictor.</param>
    /// <param name="rows">Three quantized rows of one component, indexed by the row modulo 3.</param>
    /// <param name="width">The row width.</param>
    /// <param name="x">The column.</param>
    /// <param name="y">The row.</param>
    /// <returns>The prediction.</returns>
    private static int Predict(byte predictor, ReadOnlySpan<int> rows, int width, int x, int y)
    {
        ReadOnlySpan<int> row = rows.Slice((y % 3) * width, width);
        ReadOnlySpan<int> above = y > 0 ? rows.Slice(((y - 1) % 3) * width, width) : default;
        long left = x > 0 ? row[x - 1] : y > 0 ? above[x] : 0;
        long top = y > 0 ? above[x] : left;
        long topLeft = x > 0 && y > 0 ? above[x - 1] : left;
        long topRight = x + 1 < width && y > 0 ? above[x + 1] : top;
        long leftLeft = x > 1 ? row[x - 2] : left;
        long topTop = y > 1 ? rows[(((y - 2) % 3) * width) + x] : top;
        long topRightRight = x + 2 < width && y > 0 ? above[x + 2] : topRight;
        return (int)JxlModularPredictor.Predict(predictor, left, top, topLeft, topRight, leftLeft, topTop, topRightRight);
    }

    /// <summary>
    /// Spreads the error of one component over the following pixels, after it cancels opposite errors of the neighbors.
    /// </summary>
    /// <param name="totalError">The error of the pixel.</param>
    /// <param name="modulate">The factor that limits the length of the error vector.</param>
    /// <param name="row0">The error row of the current row, with 2 padding columns at each end.</param>
    /// <param name="row1">The error row of the next row.</param>
    /// <param name="row2">The error row of the row after the next row.</param>
    /// <param name="x">The column.</param>
    private static void Diffuse(float totalError, float modulate, Span<float> row0, Span<float> row1, Span<float> row2, int x)
    {
        // The neighbors are (row, column offset from x - 2): (1, 2), (0, 3), (0, 4), (1, 1), (1, 3), (2, 2), (1, 0), (1, 4), (2, 1),
        // (2, 3) and (2, 0). The scalar order is the libjxl order, so the sign tests see the same running error.
        ReadOnlySpan<byte> rowsOfNeighbors = [1, 0, 0, 1, 1, 2, 1, 1, 2, 2, 2];
        ReadOnlySpan<byte> columnsOfNeighbors = [2, 3, 4, 1, 3, 2, 0, 4, 1, 3, 0];
        float available = 0;
        for (int i = 0; i < rowsOfNeighbors.Length; i++)
        {
            float neighbor = SelectRow(rowsOfNeighbors[i], row0, row1, row2)[x + columnsOfNeighbors[i]];
            if (float.IsNegative(neighbor) != float.IsNegative(totalError))
            {
                available += neighbor;
            }
        }

        // libjxl computes the weight and the remaining error in double precision and stores them as float.
        float weight = Math.Min((float)(MathF.Abs(totalError) / (MathF.Abs(available) + 1e-3)), 1f);
        for (int i = 0; i < rowsOfNeighbors.Length; i++)
        {
            ref float neighbor = ref SelectRow(rowsOfNeighbors[i], row0, row1, row2)[x + columnsOfNeighbors[i]];
            if (float.IsNegative(neighbor) != float.IsNegative(totalError))
            {
                totalError += weight * neighbor;
                neighbor *= 1 - weight;
            }
        }

        // The remaining error goes 2/14 and 1/14 to the right in this row, and 1/14 to each of 5 columns in the next two rows. Column
        // x - 2 of the next row gets it twice, as in libjxl.
        float remaining = (float)((1.0 / 14) * (totalError * modulate));
        row0[x + 3] += 2 * remaining;
        row0[x + 4] += remaining;
        row1[x] += remaining;
        for (int i = 0; i < 5; i++)
        {
            row1[x + i] += remaining;
            row2[x + i] += remaining;
        }
    }

    /// <summary>
    /// Selects one of three error rows.
    /// </summary>
    /// <param name="row">The row number from 0 through 2.</param>
    /// <param name="row0">Row 0.</param>
    /// <param name="row1">Row 1.</param>
    /// <param name="row2">Row 2.</param>
    /// <returns>The selected row.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Span<float> SelectRow(int row, Span<float> row0, Span<float> row1, Span<float> row2)
        => row == 0 ? row0 : row == 1 ? row1 : row2;

    /// <summary>
    /// Finds the table candidate with the smallest distance plus penalty. A candidate replaces the best only with a smaller value, so
    /// equal values keep the lower candidate, as the scalar loop in index order does.
    /// </summary>
    /// <param name="candidates">The candidate values by component.</param>
    /// <param name="stride">The number of candidates of each component.</param>
    /// <param name="channelCount">The number of components.</param>
    /// <param name="end">The number of candidates to search.</param>
    /// <param name="deltaEnd">The end of the delta candidates. They add the predictions.</param>
    /// <param name="penalties">The penalty of each candidate.</param>
    /// <param name="targets">The target color.</param>
    /// <param name="predictions">The predictions.</param>
    /// <param name="targetSum">The weighted sum of the targets: 3, 5, then 1 for each further component.</param>
    /// <param name="scale">The distance scale of the bit depth.</param>
    /// <param name="scratch">A scratch span with one entry for each component.</param>
    /// <param name="bestDistance">The best value. It is replaced by a smaller value.</param>
    /// <param name="bestCandidate">The best candidate.</param>
    private static void SearchCandidates(
        ReadOnlySpan<int> candidates,
        int stride,
        int channelCount,
        int end,
        int deltaEnd,
        ReadOnlySpan<float> penalties,
        ReadOnlySpan<float> targets,
        ReadOnlySpan<int> predictions,
        float targetSum,
        float scale,
        Span<int> scratch,
        ref float bestDistance,
        ref int bestCandidate)
    {
        ref float penaltyRef = ref MemoryMarshal.GetReference(penalties);
        int j = 0;

        // Lane i holds candidate j + i. Each lane runs the scalar distance equations in the same order. Each lane keeps its own best with
        // a strict comparison, so it keeps its lowest best candidate. The merge takes the smallest value and, among equal values, the
        // lowest candidate, which is the result of the scalar loop over these candidates. Each width merges its result before the next
        // width runs, because the next width searches later candidates.
        if (Vector512.IsHardwareAccelerated && end >= Vector512<int>.Count)
        {
            Vector512<float> laneBest = Vector512.Create(float.PositiveInfinity);
            Vector512<int> laneCandidate = Vector512<int>.Zero;
            Vector512<int> deltaEndVector = Vector512.Create(deltaEnd);
            Vector512<float> scaleVector = Vector512.Create(scale);
            nuint count = end.Vector512Count<int>();
            for (nuint block = 0; block < count; block++, j += Vector512<int>.Count)
            {
                Vector512<int> lanes = Vector512.Create(j) + Vector512<int>.Indices;
                Vector512<int> deltaMask = Vector512.LessThan(lanes, deltaEndVector);
                Vector512<float> distance = GetDistance(candidates, stride, channelCount, j, deltaMask, targets, predictions, targetSum);
                distance = (scaleVector * distance) + Vector512.LoadUnsafe(ref penaltyRef, (nuint)j);
                Vector512<float> better = Vector512.LessThan(distance, laneBest);
                laneBest = Vector512.ConditionalSelect(better, distance, laneBest);
                laneCandidate = Vector512.ConditionalSelect(better.AsInt32(), lanes, laneCandidate);
            }

            MergeLanes(laneBest, laneCandidate, ref bestDistance, ref bestCandidate);
        }

        if (Vector256.IsHardwareAccelerated && end - j >= Vector256<int>.Count)
        {
            Vector256<float> laneBest = Vector256.Create(float.PositiveInfinity);
            Vector256<int> laneCandidate = Vector256<int>.Zero;
            Vector256<int> deltaEndVector = Vector256.Create(deltaEnd);
            Vector256<float> scaleVector = Vector256.Create(scale);
            nuint count = (end - j).Vector256Count<int>();
            for (nuint block = 0; block < count; block++, j += Vector256<int>.Count)
            {
                Vector256<int> lanes = Vector256.Create(j) + Vector256<int>.Indices;
                Vector256<int> deltaMask = Vector256.LessThan(lanes, deltaEndVector);
                Vector256<float> distance = GetDistance(candidates, stride, channelCount, j, deltaMask, targets, predictions, targetSum);
                distance = (scaleVector * distance) + Vector256.LoadUnsafe(ref penaltyRef, (nuint)j);
                Vector256<float> better = Vector256.LessThan(distance, laneBest);
                laneBest = Vector256.ConditionalSelect(better, distance, laneBest);
                laneCandidate = Vector256.ConditionalSelect(better.AsInt32(), lanes, laneCandidate);
            }

            MergeLanes(laneBest, laneCandidate, ref bestDistance, ref bestCandidate);
        }

        if (Vector128.IsHardwareAccelerated && end - j >= Vector128<int>.Count)
        {
            Vector128<float> laneBest = Vector128.Create(float.PositiveInfinity);
            Vector128<int> laneCandidate = Vector128<int>.Zero;
            Vector128<int> deltaEndVector = Vector128.Create(deltaEnd);
            Vector128<float> scaleVector = Vector128.Create(scale);
            nuint count = (end - j).Vector128Count<int>();
            for (nuint block = 0; block < count; block++, j += Vector128<int>.Count)
            {
                Vector128<int> lanes = Vector128.Create(j) + Vector128<int>.Indices;
                Vector128<int> deltaMask = Vector128.LessThan(lanes, deltaEndVector);
                Vector128<float> distance = GetDistance(candidates, stride, channelCount, j, deltaMask, targets, predictions, targetSum);
                distance = (scaleVector * distance) + Vector128.LoadUnsafe(ref penaltyRef, (nuint)j);
                Vector128<float> better = Vector128.LessThan(distance, laneBest);
                laneBest = Vector128.ConditionalSelect(better, distance, laneBest);
                laneCandidate = Vector128.ConditionalSelect(better.AsInt32(), lanes, laneCandidate);
            }

            MergeLanes(laneBest, laneCandidate, ref bestDistance, ref bestCandidate);
        }

        // The tail, and all candidates without hardware acceleration, use the scalar equations.
        Span<int> value = scratch[..channelCount];
        for (; j < end; j++)
        {
            bool isDelta = j < deltaEnd;
            for (int c = 0; c < channelCount; c++)
            {
                value[c] = candidates[(c * stride) + j] + (isDelta ? predictions[c] : 0);
            }

            float distance = (scale * GetColorDistance(targets, value)) + penalties[j];
            if (distance < bestDistance)
            {
                bestDistance = distance;
                bestCandidate = j;
            }
        }
    }

    /// <summary>
    /// Gets the color distances of one block of candidates with the float operations of <see cref="GetColorDistance"/> in the same order.
    /// </summary>
    /// <param name="candidates">The candidate values by component.</param>
    /// <param name="stride">The number of candidates of each component.</param>
    /// <param name="channelCount">The number of components.</param>
    /// <param name="start">The first candidate of the block.</param>
    /// <param name="deltaMask">All bits set in the lanes of the delta candidates. These lanes add the predictions.</param>
    /// <param name="targets">The target color.</param>
    /// <param name="predictions">The predictions.</param>
    /// <param name="targetSum">The weighted sum of the targets.</param>
    /// <returns>The distance of each lane, without the scale.</returns>
    private static Vector512<float> GetDistance(
        ReadOnlySpan<int> candidates,
        int stride,
        int channelCount,
        int start,
        Vector512<int> deltaMask,
        ReadOnlySpan<float> targets,
        ReadOnlySpan<int> predictions,
        float targetSum)
    {
        ref int candidateRef = ref MemoryMarshal.GetReference(candidates);

        // Lane i is candidate start + i. The first three components give the average in the scalar order:
        // ((((t0 + v0) + t1) + v1) + t2) + v2.
        Vector512<float> average = Vector512<float>.Zero;
        if (channelCount >= 3)
        {
            Vector512<float> sum = Vector512.Create(targets[0]) + Vector512.ConvertToSingle(LoadCandidates(ref candidateRef, start, predictions[0], deltaMask));
            sum += Vector512.Create(targets[1]);
            sum += Vector512.ConvertToSingle(LoadCandidates(ref candidateRef, stride + start, predictions[1], deltaMask));
            sum += Vector512.Create(targets[2]);
            sum += Vector512.ConvertToSingle(LoadCandidates(ref candidateRef, (2 * stride) + start, predictions[2], deltaMask));
            average = sum * Vector512.Create(1.21f / 3.0f);
        }

        Vector512<float> distance = Vector512<float>.Zero;
        Vector512<float> candidateSum = Vector512<float>.Zero;
        for (int c = 0; c < channelCount; c++)
        {
            Vector512<int> value = LoadCandidates(ref candidateRef, (c * stride) + start, predictions[c], deltaMask);
            Vector512<float> valueFloat = Vector512.ConvertToSingle(value);
            Vector512<float> target = Vector512.Create(targets[c]);
            Vector512<float> difference = target - valueFloat;
            Vector512<float> weight = Vector512.Create(c == 0 ? 3f : c == 1 ? 5f : 2f);
            if (c < 3)
            {
                // The lanes where the pair sum is at least the average get the brightness weight.
                Vector512<float> pairSum = target + valueFloat;
                Vector512<float> bright = Vector512.GreaterThanOrEqual(pairSum, average);
                weight = Vector512.ConditionalSelect(bright, weight + Vector512.Create(c == 2 ? 1.12f : 1.15f), weight);
                if (c == 2)
                {
                    // The scalar test compares in double precision. Each half of the lanes widens to double. The two double masks narrow
                    // back to one 32-bit mask in the same lane order.
                    (Vector512<double> pairLower, Vector512<double> pairUpper) = Vector512.Widen(pairSum);
                    (Vector512<double> averageLower, Vector512<double> averageUpper) = Vector512.Widen(average);
                    Vector512<double> factor = Vector512.Create(1.22);
                    Vector512<long> belowLower = Vector512.LessThan(pairLower, averageLower * factor).AsInt64();
                    Vector512<long> belowUpper = Vector512.LessThan(pairUpper, averageUpper * factor).AsInt64();
                    Vector512<float> below = Vector512.Narrow(belowLower, belowUpper).AsSingle();
                    weight = Vector512.ConditionalSelect(bright & below, weight - Vector512.Create(0.5f), weight);
                }
            }

            distance += difference * difference * weight * weight;

            // The scalar code multiplies the candidate in integers and then converts the product.
            candidateSum += Vector512.ConvertToSingle(value * (c == 0 ? 3 : c == 1 ? 5 : 1));
        }

        distance *= Vector512.Create(4f);
        Vector512<float> sumDifference = Vector512.Create(targetSum) - candidateSum;
        return distance + (sumDifference * sumDifference);
    }

    /// <summary>
    /// Gets the color distances of one block of candidates with the float operations of <see cref="GetColorDistance"/> in the same order.
    /// </summary>
    /// <param name="candidates">The candidate values by component.</param>
    /// <param name="stride">The number of candidates of each component.</param>
    /// <param name="channelCount">The number of components.</param>
    /// <param name="start">The first candidate of the block.</param>
    /// <param name="deltaMask">All bits set in the lanes of the delta candidates. These lanes add the predictions.</param>
    /// <param name="targets">The target color.</param>
    /// <param name="predictions">The predictions.</param>
    /// <param name="targetSum">The weighted sum of the targets.</param>
    /// <returns>The distance of each lane, without the scale.</returns>
    private static Vector256<float> GetDistance(
        ReadOnlySpan<int> candidates,
        int stride,
        int channelCount,
        int start,
        Vector256<int> deltaMask,
        ReadOnlySpan<float> targets,
        ReadOnlySpan<int> predictions,
        float targetSum)
    {
        ref int candidateRef = ref MemoryMarshal.GetReference(candidates);

        // Lane i is candidate start + i. The equations and their order are those of the 512-bit overload.
        Vector256<float> average = Vector256<float>.Zero;
        if (channelCount >= 3)
        {
            Vector256<float> sum = Vector256.Create(targets[0]) + Vector256.ConvertToSingle(LoadCandidates(ref candidateRef, start, predictions[0], deltaMask));
            sum += Vector256.Create(targets[1]);
            sum += Vector256.ConvertToSingle(LoadCandidates(ref candidateRef, stride + start, predictions[1], deltaMask));
            sum += Vector256.Create(targets[2]);
            sum += Vector256.ConvertToSingle(LoadCandidates(ref candidateRef, (2 * stride) + start, predictions[2], deltaMask));
            average = sum * Vector256.Create(1.21f / 3.0f);
        }

        Vector256<float> distance = Vector256<float>.Zero;
        Vector256<float> candidateSum = Vector256<float>.Zero;
        for (int c = 0; c < channelCount; c++)
        {
            Vector256<int> value = LoadCandidates(ref candidateRef, (c * stride) + start, predictions[c], deltaMask);
            Vector256<float> valueFloat = Vector256.ConvertToSingle(value);
            Vector256<float> target = Vector256.Create(targets[c]);
            Vector256<float> difference = target - valueFloat;
            Vector256<float> weight = Vector256.Create(c == 0 ? 3f : c == 1 ? 5f : 2f);
            if (c < 3)
            {
                Vector256<float> pairSum = target + valueFloat;
                Vector256<float> bright = Vector256.GreaterThanOrEqual(pairSum, average);
                weight = Vector256.ConditionalSelect(bright, weight + Vector256.Create(c == 2 ? 1.12f : 1.15f), weight);
                if (c == 2)
                {
                    (Vector256<double> pairLower, Vector256<double> pairUpper) = Vector256.Widen(pairSum);
                    (Vector256<double> averageLower, Vector256<double> averageUpper) = Vector256.Widen(average);
                    Vector256<double> factor = Vector256.Create(1.22);
                    Vector256<long> belowLower = Vector256.LessThan(pairLower, averageLower * factor).AsInt64();
                    Vector256<long> belowUpper = Vector256.LessThan(pairUpper, averageUpper * factor).AsInt64();
                    Vector256<float> below = Vector256.Narrow(belowLower, belowUpper).AsSingle();
                    weight = Vector256.ConditionalSelect(bright & below, weight - Vector256.Create(0.5f), weight);
                }
            }

            distance += difference * difference * weight * weight;
            candidateSum += Vector256.ConvertToSingle(value * (c == 0 ? 3 : c == 1 ? 5 : 1));
        }

        distance *= Vector256.Create(4f);
        Vector256<float> sumDifference = Vector256.Create(targetSum) - candidateSum;
        return distance + (sumDifference * sumDifference);
    }

    /// <summary>
    /// Gets the color distances of one block of candidates with the float operations of <see cref="GetColorDistance"/> in the same order.
    /// </summary>
    /// <param name="candidates">The candidate values by component.</param>
    /// <param name="stride">The number of candidates of each component.</param>
    /// <param name="channelCount">The number of components.</param>
    /// <param name="start">The first candidate of the block.</param>
    /// <param name="deltaMask">All bits set in the lanes of the delta candidates. These lanes add the predictions.</param>
    /// <param name="targets">The target color.</param>
    /// <param name="predictions">The predictions.</param>
    /// <param name="targetSum">The weighted sum of the targets.</param>
    /// <returns>The distance of each lane, without the scale.</returns>
    private static Vector128<float> GetDistance(
        ReadOnlySpan<int> candidates,
        int stride,
        int channelCount,
        int start,
        Vector128<int> deltaMask,
        ReadOnlySpan<float> targets,
        ReadOnlySpan<int> predictions,
        float targetSum)
    {
        ref int candidateRef = ref MemoryMarshal.GetReference(candidates);

        // Lane i is candidate start + i. The equations and their order are those of the 512-bit overload.
        Vector128<float> average = Vector128<float>.Zero;
        if (channelCount >= 3)
        {
            Vector128<float> sum = Vector128.Create(targets[0]) + Vector128.ConvertToSingle(LoadCandidates(ref candidateRef, start, predictions[0], deltaMask));
            sum += Vector128.Create(targets[1]);
            sum += Vector128.ConvertToSingle(LoadCandidates(ref candidateRef, stride + start, predictions[1], deltaMask));
            sum += Vector128.Create(targets[2]);
            sum += Vector128.ConvertToSingle(LoadCandidates(ref candidateRef, (2 * stride) + start, predictions[2], deltaMask));
            average = sum * Vector128.Create(1.21f / 3.0f);
        }

        Vector128<float> distance = Vector128<float>.Zero;
        Vector128<float> candidateSum = Vector128<float>.Zero;
        for (int c = 0; c < channelCount; c++)
        {
            Vector128<int> value = LoadCandidates(ref candidateRef, (c * stride) + start, predictions[c], deltaMask);
            Vector128<float> valueFloat = Vector128.ConvertToSingle(value);
            Vector128<float> target = Vector128.Create(targets[c]);
            Vector128<float> difference = target - valueFloat;
            Vector128<float> weight = Vector128.Create(c == 0 ? 3f : c == 1 ? 5f : 2f);
            if (c < 3)
            {
                Vector128<float> pairSum = target + valueFloat;
                Vector128<float> bright = Vector128.GreaterThanOrEqual(pairSum, average);
                weight = Vector128.ConditionalSelect(bright, weight + Vector128.Create(c == 2 ? 1.12f : 1.15f), weight);
                if (c == 2)
                {
                    (Vector128<double> pairLower, Vector128<double> pairUpper) = Vector128.Widen(pairSum);
                    (Vector128<double> averageLower, Vector128<double> averageUpper) = Vector128.Widen(average);
                    Vector128<double> factor = Vector128.Create(1.22);
                    Vector128<long> belowLower = Vector128.LessThan(pairLower, averageLower * factor).AsInt64();
                    Vector128<long> belowUpper = Vector128.LessThan(pairUpper, averageUpper * factor).AsInt64();
                    Vector128<float> below = Vector128.Narrow(belowLower, belowUpper).AsSingle();
                    weight = Vector128.ConditionalSelect(bright & below, weight - Vector128.Create(0.5f), weight);
                }
            }

            distance += difference * difference * weight * weight;
            candidateSum += Vector128.ConvertToSingle(value * (c == 0 ? 3 : c == 1 ? 5 : 1));
        }

        distance *= Vector128.Create(4f);
        Vector128<float> sumDifference = Vector128.Create(targetSum) - candidateSum;
        return distance + (sumDifference * sumDifference);
    }

    /// <summary>
    /// Loads the values of one block of candidates of one component, and adds the prediction in the delta lanes.
    /// </summary>
    /// <param name="candidateRef">The first candidate value.</param>
    /// <param name="offset">The offset of the block.</param>
    /// <param name="prediction">The prediction of the component.</param>
    /// <param name="deltaMask">All bits set in the lanes of the delta candidates.</param>
    /// <returns>The candidate values.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<int> LoadCandidates(ref int candidateRef, int offset, int prediction, Vector512<int> deltaMask)
        => Vector512.LoadUnsafe(ref candidateRef, (nuint)offset) + (Vector512.Create(prediction) & deltaMask);

    /// <summary>
    /// Loads the values of one block of candidates of one component, and adds the prediction in the delta lanes.
    /// </summary>
    /// <param name="candidateRef">The first candidate value.</param>
    /// <param name="offset">The offset of the block.</param>
    /// <param name="prediction">The prediction of the component.</param>
    /// <param name="deltaMask">All bits set in the lanes of the delta candidates.</param>
    /// <returns>The candidate values.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> LoadCandidates(ref int candidateRef, int offset, int prediction, Vector256<int> deltaMask)
        => Vector256.LoadUnsafe(ref candidateRef, (nuint)offset) + (Vector256.Create(prediction) & deltaMask);

    /// <summary>
    /// Loads the values of one block of candidates of one component, and adds the prediction in the delta lanes.
    /// </summary>
    /// <param name="candidateRef">The first candidate value.</param>
    /// <param name="offset">The offset of the block.</param>
    /// <param name="prediction">The prediction of the component.</param>
    /// <param name="deltaMask">All bits set in the lanes of the delta candidates.</param>
    /// <returns>The candidate values.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> LoadCandidates(ref int candidateRef, int offset, int prediction, Vector128<int> deltaMask)
        => Vector128.LoadUnsafe(ref candidateRef, (nuint)offset) + (Vector128.Create(prediction) & deltaMask);

    /// <summary>
    /// Merges the best candidate of each lane into the running best. Among the lanes, the smallest value wins, and among equal values the
    /// lowest candidate wins. The running best holds earlier candidates, so it changes only for a smaller value.
    /// </summary>
    /// <param name="laneBest">The best value of each lane.</param>
    /// <param name="laneCandidate">The best candidate of each lane.</param>
    /// <param name="bestDistance">The running best value.</param>
    /// <param name="bestCandidate">The running best candidate.</param>
    private static void MergeLanes(Vector512<float> laneBest, Vector512<int> laneCandidate, ref float bestDistance, ref int bestCandidate)
    {
        float distance = laneBest.GetElement(0);
        int candidate = laneCandidate.GetElement(0);
        for (int i = 1; i < Vector512<float>.Count; i++)
        {
            float laneDistance = laneBest.GetElement(i);
            int lane = laneCandidate.GetElement(i);
            if (laneDistance < distance || (laneDistance == distance && lane < candidate))
            {
                distance = laneDistance;
                candidate = lane;
            }
        }

        if (distance < bestDistance)
        {
            bestDistance = distance;
            bestCandidate = candidate;
        }
    }

    /// <summary>
    /// Merges the best candidate of each lane into the running best. Among the lanes, the smallest value wins, and among equal values the
    /// lowest candidate wins. The running best holds earlier candidates, so it changes only for a smaller value.
    /// </summary>
    /// <param name="laneBest">The best value of each lane.</param>
    /// <param name="laneCandidate">The best candidate of each lane.</param>
    /// <param name="bestDistance">The running best value.</param>
    /// <param name="bestCandidate">The running best candidate.</param>
    private static void MergeLanes(Vector256<float> laneBest, Vector256<int> laneCandidate, ref float bestDistance, ref int bestCandidate)
    {
        float distance = laneBest.GetElement(0);
        int candidate = laneCandidate.GetElement(0);
        for (int i = 1; i < Vector256<float>.Count; i++)
        {
            float laneDistance = laneBest.GetElement(i);
            int lane = laneCandidate.GetElement(i);
            if (laneDistance < distance || (laneDistance == distance && lane < candidate))
            {
                distance = laneDistance;
                candidate = lane;
            }
        }

        if (distance < bestDistance)
        {
            bestDistance = distance;
            bestCandidate = candidate;
        }
    }

    /// <summary>
    /// Merges the best candidate of each lane into the running best. Among the lanes, the smallest value wins, and among equal values the
    /// lowest candidate wins. The running best holds earlier candidates, so it changes only for a smaller value.
    /// </summary>
    /// <param name="laneBest">The best value of each lane.</param>
    /// <param name="laneCandidate">The best candidate of each lane.</param>
    /// <param name="bestDistance">The running best value.</param>
    /// <param name="bestCandidate">The running best candidate.</param>
    private static void MergeLanes(Vector128<float> laneBest, Vector128<int> laneCandidate, ref float bestDistance, ref int bestCandidate)
    {
        float distance = laneBest.GetElement(0);
        int candidate = laneCandidate.GetElement(0);
        for (int i = 1; i < Vector128<float>.Count; i++)
        {
            float laneDistance = laneBest.GetElement(i);
            int lane = laneCandidate.GetElement(i);
            if (laneDistance < distance || (laneDistance == distance && lane < candidate))
            {
                distance = laneDistance;
                candidate = lane;
            }
        }

        if (distance < bestDistance)
        {
            bestDistance = distance;
            bestCandidate = candidate;
        }
    }

    /// <summary>
    /// Maps colors to table entries with open addressing over one pooled buffer.
    /// </summary>
    /// <remarks>
    /// Entries are numbered in insertion order. Each entry has a color, a count, a value and flags that the caller uses.
    /// The probe is a chain of data-dependent loads and compares, so the hash and the probe are scalar.
    /// The slot count is a power of two of at least twice the capacity, so a probe always finds an empty slot.
    /// </remarks>
    private ref struct ColorTable
    {
        /// <summary>
        /// The entry of each slot, or -1 for an empty slot.
        /// </summary>
        private readonly Span<int> slots;

        /// <summary>
        /// The colors of the entries, one after the other.
        /// </summary>
        private readonly Span<int> colors;

        /// <summary>
        /// The number of components of a color.
        /// </summary>
        private readonly int channelCount;

        /// <summary>
        /// Initializes a new instance of the <see cref="ColorTable"/> struct.
        /// </summary>
        /// <param name="buffer">The buffer with at least <see cref="GetBufferLength"/> elements. Its contents can be any values.</param>
        /// <param name="capacity">The largest number of entries.</param>
        /// <param name="channelCount">The number of components of a color.</param>
        public ColorTable(Span<int> buffer, int capacity, int channelCount)
        {
            int slotCount = GetSlotCount(capacity);
            int colorLength = capacity * channelCount;
            this.slots = buffer[..slotCount];
            this.colors = buffer.Slice(slotCount, colorLength);
            this.Counts = buffer.Slice(slotCount + colorLength, capacity);
            this.Values = buffer.Slice(slotCount + colorLength + capacity, capacity);
            this.Flags = buffer.Slice(slotCount + colorLength + (2 * capacity), capacity);
            this.channelCount = channelCount;
            this.Count = 0;
            this.slots.Fill(-1);
            this.Counts.Clear();
            this.Flags.Clear();
        }

        /// <summary>
        /// Gets the count of each entry. The table starts each count at zero.
        /// </summary>
        public Span<int> Counts { get; }

        /// <summary>
        /// Gets the value of each entry. The table does not set the values.
        /// </summary>
        public Span<int> Values { get; }

        /// <summary>
        /// Gets the flags of each entry. The table starts all flags at zero.
        /// </summary>
        public Span<int> Flags { get; }

        /// <summary>
        /// Gets the number of entries.
        /// </summary>
        public int Count { get; private set; }

        /// <summary>
        /// Gets the buffer length of a table.
        /// </summary>
        /// <param name="capacity">The largest number of entries.</param>
        /// <param name="channelCount">The number of components of a color.</param>
        /// <returns>The length of the slots, then the colors, counts, values and flags of the entries.</returns>
        public static int GetBufferLength(int capacity, int channelCount)
            => GetSlotCount(capacity) + (capacity * (channelCount + 3));

        /// <summary>
        /// Gets the color of an entry.
        /// </summary>
        /// <param name="entry">The entry.</param>
        /// <returns>The components of the color.</returns>
        public readonly ReadOnlySpan<int> GetColor(int entry) => this.colors.Slice(entry * this.channelCount, this.channelCount);

        /// <summary>
        /// Finds the entry of a color.
        /// </summary>
        /// <param name="color">The color.</param>
        /// <returns>The entry, or -1 when the table does not have the color.</returns>
        public readonly int Find(scoped ReadOnlySpan<int> color)
        {
            int mask = this.slots.Length - 1;
            for (int slot = GetHash(color) & mask; ; slot = (slot + 1) & mask)
            {
                int entry = this.slots[slot];
                if (entry < 0 || this.GetColor(entry).SequenceEqual(color))
                {
                    return entry;
                }
            }
        }

        /// <summary>
        /// Finds the entry of a color, or adds the color as a new entry. The caller keeps the count below the capacity before an add.
        /// </summary>
        /// <param name="color">The color.</param>
        /// <param name="added">True when the color is a new entry.</param>
        /// <returns>The entry.</returns>
        public int FindOrAdd(scoped ReadOnlySpan<int> color, out bool added)
        {
            int mask = this.slots.Length - 1;
            for (int slot = GetHash(color) & mask; ; slot = (slot + 1) & mask)
            {
                int entry = this.slots[slot];
                if (entry < 0)
                {
                    entry = this.Count++;
                    this.slots[slot] = entry;
                    color.CopyTo(this.colors.Slice(entry * this.channelCount, this.channelCount));
                    added = true;
                    return entry;
                }

                if (this.GetColor(entry).SequenceEqual(color))
                {
                    added = false;
                    return entry;
                }
            }
        }

        /// <summary>
        /// Gets the slot count of a capacity.
        /// </summary>
        /// <param name="capacity">The largest number of entries.</param>
        /// <returns>The smallest power of two that is at least twice the capacity. A load of one half or less keeps the probes short.</returns>
        private static int GetSlotCount(int capacity) => (int)BitOperations.RoundUpToPowerOf2((uint)capacity * 2);

        /// <summary>
        /// Gets the hash of a color.
        /// </summary>
        /// <param name="color">The color.</param>
        /// <returns>A nonnegative hash.</returns>
        private static int GetHash(ReadOnlySpan<int> color)
        {
            // Each component is mixed in by a multiplication with the golden ratio constant. The final shift moves the well-mixed high
            // bits into the low bits that the slot mask keeps.
            uint hash = 0;
            foreach (int component in color)
            {
                hash = (hash + (uint)component) * 0x9E3779B1u;
            }

            return (int)((hash ^ (hash >> 15)) & int.MaxValue);
        }
    }

    /// <summary>
    /// Replaces each value with its entry in a lookup table that starts at the smallest value of the channel.
    /// </summary>
    /// <remarks>
    /// Lane i holds column i of the block. Each lane subtracts the minimum and gathers its table entry, which is the scalar
    /// <c>lookup[value - minimum]</c>. Every value is in the channel range, so each gather index is inside the table.
    /// </remarks>
    private readonly ref struct LookupOperator : JxlSampleConverter.IConversionOperator<int, int>
    {
        /// <summary>
        /// The table, indexed by the value minus <see cref="minimum"/>.
        /// </summary>
        private readonly ReadOnlySpan<int> lookup;

        /// <summary>
        /// The smallest value of the channel.
        /// </summary>
        private readonly int minimum;

        /// <summary>
        /// Initializes a new instance of the <see cref="LookupOperator"/> struct.
        /// </summary>
        /// <param name="lookup">The table, indexed by the value minus <paramref name="minimum"/>.</param>
        /// <param name="minimum">The smallest value of the channel.</param>
        public LookupOperator(ReadOnlySpan<int> lookup, int minimum)
        {
            this.lookup = lookup;
            this.minimum = minimum;
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Invoke(int value) => this.lookup[value - this.minimum];

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector128<int> Invoke(Vector128<int> value)
            => Vector128_.Gather(ref MemoryMarshal.GetReference(this.lookup), value - Vector128.Create(this.minimum));

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector256<int> Invoke(Vector256<int> value)
            => Vector256_.Gather(ref MemoryMarshal.GetReference(this.lookup), value - Vector256.Create(this.minimum));

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector512<int> Invoke(Vector512<int> value)
            => Vector512_.Gather(ref MemoryMarshal.GetReference(this.lookup), value - Vector512.Create(this.minimum));
    }
}
