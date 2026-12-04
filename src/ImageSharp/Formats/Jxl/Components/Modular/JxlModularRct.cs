// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Compression;
using SixLabors.ImageSharp.Formats.Jxl.Components.ColorConverters;
using SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Modular;

/// <summary>
/// Applies the forward reversible color transforms (RCT) of the modular encoder, selects them by the libjxl rules and estimates the
/// coded size of a modular stream image.
/// </summary>
/// <remarks>
/// An RCT type is the permutation times 7 plus the arithmetic operation. The permutations are 0 RGB, 1 GBR, 2 BRG, 3 RBG, 4 GRB and 5 BGR.
/// Operations 0 to 5 keep the first channel. Bit 0 of the operation subtracts the first channel from the third channel. The high
/// bits select the second channel arithmetic: 1 subtracts the first channel, 2 subtracts the floor average of the first and third
/// channels. Operation 6 is YCoCg. <see cref="JxlModularColorTransform"/> applies the inverse with the same numbering.
/// A transform changes the channel list and the samples in place. The caller gives channels with signed 32-bit storage that it owns.
/// </remarks>
internal static class JxlModularRct
{
    /// <summary>
    /// The RCT type of YCoCg with no permutation.
    /// </summary>
    public const int YCoCg = 6;

    /// <summary>
    /// The RCT type that moves the second channel to the front: RGB to GRB with no arithmetic.
    /// </summary>
    private const int MoveOneToFront = 28;

    /// <summary>
    /// The RCT type that moves the third channel to the front: RGB to BRG with no arithmetic.
    /// </summary>
    private const int MoveTwoToFront = 14;

    /// <summary>
    /// The number of tokens of the hybrid integer configuration 4/2/0 for 32-bit values. The largest token is 127.
    /// </summary>
    private const int CostTokenCount = 128;

    /// <summary>
    /// The number of cost contexts. A context is the bucket of the largest difference between the left, top and top-left samples.
    /// </summary>
    private const int CostContextCount = 17;

    /// <summary>
    /// The largest neighbor difference that selects its own bucket. Larger differences use the last context.
    /// </summary>
    private const int CostMaximumDifference = 500;

    /// <summary>
    /// The lowest effort that searches the per-group RCT. Lower efforts use a global YCoCg.
    /// </summary>
    private const int SearchMinimumEffort = 5;

    /// <summary>
    /// Gets the RCT types that the per-group search tries, in the libjxl order. The first entry is the no-op baseline and the second
    /// is YCoCg. The 19 types give different results; the other 23 types are equal to one of them, except for the channel order or sign.
    /// </summary>
    private static ReadOnlySpan<byte> SearchTypes => [0, 6, 5, 10, 26, 40, 12, 19, 8, 4, 9, 15, 16, 17, 32, 33, 2, 1, 3];

    /// <summary>
    /// Gets the cost context of each capped neighbor difference: the number of the thresholds 1, 3, 5, 7, 11, 15, 23, 31, 47, 63, 95,
    /// 127, 191, 255, 392 and 500 that are not greater than the difference.
    /// </summary>
    private static ReadOnlySpan<byte> CostContexts =>
    [
        0, 1, 1, 2, 2, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 6, 6, 6, 6, 6, 6, 6, 6, 7, 7, 7, 7, 7, 7, 7, 7, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10,
        10, 10, 10, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 11, 12, 12, 12,
        12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12,
        12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13,
        13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13,
        13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 13, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14,
        14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14,
        14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14,
        14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 14, 15, 15, 15, 15,
        15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15,
        15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15,
        15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 16
    ];

    /// <summary>
    /// Gets the RCT type of the global modular stream by the libjxl rules.
    /// </summary>
    /// <param name="colorspace">The requested RCT type from 1 to 41, 0 for no RCT, or a negative value for the automatic choice.</param>
    /// <param name="effort">The encoding effort from 1 to 10.</param>
    /// <param name="lossless">Whether the modular part of the frame is lossless.</param>
    /// <param name="responsive">Whether the frame uses the progressive squeeze.</param>
    /// <returns>The RCT type to apply to the first three nonmetadata channels, or 0 for no global RCT.</returns>
    /// <remarks>
    /// Call this method only when the frame does not use XYB, the image has color, the global stream has 3 or more nonmetadata
    /// channels, and the largest channel bit depth plus 1 is less than the bit depth limit of the codestream level. A nonzero type adds
    /// one bit to the largest channel bit depth. Lossless coding at effort 5 and higher with the automatic choice uses
    /// <see cref="Search"/> on each group instead.
    /// </remarks>
    public static int GetGlobalType(int colorspace, int effort, bool lossless, bool responsive)
    {
        // The per-group search does not suit squeezed channels. Responsive lossless coding uses YCoCg in its place.
        if (responsive && lossless && colorspace < 0)
        {
            colorspace = YCoCg;
        }

        if (colorspace < 0)
        {
            return !lossless || effort < SearchMinimumEffort ? YCoCg : 0;
        }

        return colorspace;
    }

    /// <summary>
    /// Applies one forward RCT to three equally shaped channels in place.
    /// </summary>
    /// <param name="channels">The channel list. This method permutes the three channel entries and changes their samples.</param>
    /// <param name="begin">The first of the three channels.</param>
    /// <param name="rctType">The RCT type from 1 to 41.</param>
    /// <returns>The header of the transform.</returns>
    public static JxlModularTransformHeader Forward(List<JxlModularChannel> channels, int begin, int rctType)
    {
        Span<JxlModularChannel> colors = CollectionsMarshal.AsSpan(channels).Slice(begin, 3);
        int permutation = rctType / 7;

        // The decoder applies the inverse arithmetic, then moves output 0 to position p % 3, output 1 to (p + 1 + p / 3) % 3 and
        // output 2 to (p + 2 - p / 3) % 3. The forward transform takes the channels from these positions before the arithmetic. Moving
        // the channel entries moves the sample ownership and copies no samples.
        JxlModularChannel first = colors[permutation % 3];
        JxlModularChannel second = colors[(permutation + 1 + (permutation / 3)) % 3];
        JxlModularChannel third = colors[(permutation + 2 - (permutation / 3)) % 3];
        colors[0] = first;
        colors[1] = second;
        colors[2] = third;

        // Operation 0 only permutes the channels.
        int operation = rctType % 7;
        if (operation != 0)
        {
            Apply(operation, first, second, third, first, second, third);
        }

        return JxlModularTransformHeader.CreateColorTransform(begin, rctType);
    }

    /// <summary>
    /// Searches the RCT of one group stream by the estimated coded size, as libjxl does at effort 5 and higher, and applies the best type.
    /// </summary>
    /// <param name="channels">The channel list of the group stream. The first three nonmetadata channels have the same shape.</param>
    /// <param name="metadataCount">The number of leading metadata channels.</param>
    /// <param name="effort">The encoding effort from 1 to 10. It sets the number of RCT types to try.</param>
    /// <param name="allocator">The allocator of the candidate planes and the cost buffers.</param>
    /// <param name="header">The header of the applied transform, when the method returns true.</param>
    /// <returns>True when an RCT is applied; false when no candidate is smaller than the untransformed channels.</returns>
    /// <remarks>
    /// Call this method only for lossless modular data without XYB, with color, with the automatic RCT choice, without the progressive
    /// squeeze, and when the global stream keeps a spare bit for an RCT. This method needs 3 or more nonmetadata channels.
    /// </remarks>
    public static bool Search(
        List<JxlModularChannel> channels,
        int metadataCount,
        int effort,
        MemoryAllocator allocator,
        out JxlModularTransformHeader header)
    {
        header = default;

        // Effort 5 tries 4 types, effort 6 tries 5, effort 7 tries 7, effort 8 tries 9 and the higher efforts try all 19.
        // Each count includes the no-op baseline.
        int count = effort switch
        {
            < SearchMinimumEffort => 0,
            5 => 4,
            6 => 5,
            7 => 7,
            8 => 9,
            _ => SearchTypes.Length
        };

        if (count == 0 || channels.Count - metadataCount < 3)
        {
            return false;
        }

        Span<JxlModularChannel> image = CollectionsMarshal.AsSpan(channels);
        float bestCost = EstimateCost(image, allocator);

        // The locals keep the source planes. The list entries receive candidate planes. Thus the cost estimate sees the complete stream
        // image with the candidate in place of the three source channels.
        Span<JxlModularChannel> colors = image.Slice(metadataCount, 3);
        JxlModularChannel first = colors[0];
        JxlModularChannel second = colors[1];
        JxlModularChannel third = colors[2];
        int bestType = 0;
        int lastType = 0;
        int candidateCount = 0;
        bool applied = false;
        try
        {
            for (; candidateCount < 3; candidateCount++)
            {
                colors[candidateCount] = JxlModularChannel.Allocate(allocator, first.Layout, false, AllocationOptions.None);
            }

            // A candidate replaces the best type only when its cost is strictly smaller. Thus ties keep the earlier type.
            for (int i = 1; i < count; i++)
            {
                lastType = SearchTypes[i];
                ForwardCopy(first, second, third, colors, lastType);
                float cost = EstimateCost(image, allocator);
                if (cost < bestCost)
                {
                    bestCost = cost;
                    bestType = lastType;
                }
            }

            if (bestType == 0)
            {
                return false;
            }

            // The candidate planes already hold the last type. If the best type is a different type, this method computes it again
            // from the source planes.
            if (bestType != lastType)
            {
                ForwardCopy(first, second, third, colors, bestType);
            }

            applied = true;
        }
        finally
        {
            // If this method applies no type, or if an exception occurs, only the locals hold the replaced source channels. Thus this
            // block disposes the candidates that exist. Then it restores the source channels in the list, so the caller disposes them
            // with the list.
            if (!applied)
            {
                for (int c = 0; c < candidateCount; c++)
                {
                    colors[c].Dispose();
                }

                colors[0] = first;
                colors[1] = second;
                colors[2] = third;
            }
        }

        // The candidate planes replace the source planes in the list. Thus this method disposes the source planes.
        first.Dispose();
        second.Dispose();
        third.Dispose();
        header = JxlModularTransformHeader.CreateColorTransform(metadataCount, bestType);
        return true;
    }

    /// <summary>
    /// Moves one channel to the front of each run of channels with channel permutations, as the libjxl move-to-front option does.
    /// </summary>
    /// <param name="channels">The channel list. This method permutes the channel entries.</param>
    /// <param name="metadataCount">The number of leading metadata channels.</param>
    /// <param name="fromChannel">The distance of the channel to move, or zero or a negative value for no move.</param>
    /// <param name="headers">The list that receives the header of each applied permutation, in order.</param>
    public static void MoveToFront(List<JxlModularChannel> channels, int metadataCount, int fromChannel, List<JxlModularTransformHeader> headers)
    {
        if (fromChannel <= 0)
        {
            return;
        }

        for (int target = 0; target + fromChannel < channels.Count; target++)
        {
            // A distance of one swaps two neighbors with GRB. A distance of two rotates three channels with BRG.
            int position = fromChannel;
            while (position > 0)
            {
                int begin;
                int type;
                if (position == 1)
                {
                    begin = target;
                    type = MoveOneToFront;
                    position--;
                }
                else
                {
                    begin = target + position - 2;
                    type = MoveTwoToFront;
                    position -= 2;
                }

                // An RCT needs three existing channels of one shape, all metadata or all nonmetadata. Other positions are skipped.
                if (begin + 2 < channels.Count
                    && (begin < metadataCount) == (begin + 2 < metadataCount)
                    && channels[begin].HasSameShape(channels[begin + 1])
                    && channels[begin].HasSameShape(channels[begin + 2]))
                {
                    headers.Add(Forward(channels, begin, type));
                }
            }
        }
    }

    /// <summary>
    /// Estimates the coded size of a modular stream image in bits, as libjxl does to compare transforms.
    /// </summary>
    /// <param name="channels">The channels of the stream image, metadata channels included.</param>
    /// <param name="allocator">The allocator of the row and histogram buffers.</param>
    /// <returns>The estimated size in bits.</returns>
    /// <remarks>
    /// Each sample is predicted with the clamped gradient. The packed residual is split with the hybrid integer configuration 4/2/0.
    /// The token is counted in the context of the largest difference between the left, top and top-left samples. The estimate of each
    /// channel is the Shannon entropy of the context histograms plus the extra bits of the tokens.
    /// </remarks>
    public static float EstimateCost(ReadOnlySpan<JxlModularChannel> channels, MemoryAllocator allocator)
    {
        int width = 0;
        foreach (JxlModularChannel channel in channels)
        {
            if (!channel.IsEmpty)
            {
                width = Math.Max(width, channel.Width);
            }
        }

        if (width == 0)
        {
            return 0;
        }

        // Layout: [tokens of one row | capped differences of one row | 17 histograms of 128 counts].
        using IMemoryOwner<uint> owner = allocator.Allocate<uint>((2 * width) + (CostContextCount * CostTokenCount));
        Span<uint> buffer = owner.Memory.Span;
        Span<uint> histograms = buffer.Slice(2 * width, CostContextCount * CostTokenCount);
        ReadOnlySpan<byte> contexts = CostContexts;
        ulong extraBits = 0;
        double entropyBits = 0;
        float fraction = 0;

        foreach (JxlModularChannel channel in channels)
        {
            if (channel.IsEmpty)
            {
                continue;
            }

            histograms.Clear();
            Span<uint> tokens = buffer[..channel.Width];
            Span<uint> differences = buffer.Slice(width, channel.Width);
            for (int y = 0; y < channel.Height; y++)
            {
                Span<int> row = channel.GetRow<int>(y);
                if (y == 0)
                {
                    // The first row predicts from the left sample. All its tokens use context 0, the context of equal neighbors.
                    JxlModularPredictor.PackGradientResiduals(0, row, [], tokens);
                    JxlSampleConverter.Encode<uint, uint, Token420Operator, EmptyState>(tokens, tokens, default);
                    foreach (uint token in tokens)
                    {
                        histograms[(int)token]++;
                    }

                    continue;
                }

                ReadOnlySpan<int> top = channel.GetRow<int>(y - 1);
                JxlModularPredictor.PackGradientResiduals(0, row, top, tokens);
                TokenizeWithDifferences(row, top, tokens, differences);

                // A histogram increment is a scatter to a data-dependent address. Two equal addresses in one vector would lose a count,
                // so the increments are scalar.
                for (int x = 0; x < tokens.Length; x++)
                {
                    histograms[(contexts[(int)differences[x]] * CostTokenCount) + (int)tokens[x]]++;
                }
            }

            for (int context = 0; context < CostContextCount; context++)
            {
                // The entropy is total * log2(total) minus the sum of count * log2(count), as the other encoder entropy estimates. A token
                // of 16 or more has (token >> 2) - 2 extra bits, so the histogram also gives the extra bits.
                Span<uint> histogram = histograms.Slice(context * CostTokenCount, CostTokenCount);
                uint total = 0;
                float entropy = 0;
                for (int token = 0; token < CostTokenCount; token++)
                {
                    uint tokenCount = histogram[token];
                    if (tokenCount == 0)
                    {
                        continue;
                    }

                    total += tokenCount;
                    entropy -= EntropyEstimates.FastSLog2(tokenCount);
                    if (token >= 16)
                    {
                        extraBits += (ulong)tokenCount * (uint)((token >> 2) - 2);
                    }
                }

                // libjxl adds the whole bits of each histogram and the sum of their fractions separately.
                entropy += EntropyEstimates.FastSLog2(total);
                float whole = MathF.Floor(entropy);
                entropyBits += whole;
                fraction += entropy - whole;
            }
        }

        return (float)(extraBits + entropyBits + MathF.Floor(fraction));
    }

    /// <summary>
    /// Applies the arithmetic of an RCT type to three source channels and writes the result to three other channels.
    /// </summary>
    /// <param name="first">The first source channel.</param>
    /// <param name="second">The second source channel.</param>
    /// <param name="third">The third source channel.</param>
    /// <param name="outputs">The three output channels with the source shape.</param>
    /// <param name="rctType">The RCT type from 1 to 41.</param>
    private static void ForwardCopy(
        JxlModularChannel first,
        JxlModularChannel second,
        JxlModularChannel third,
        ReadOnlySpan<JxlModularChannel> outputs,
        int rctType)
    {
        // Select the permuted sources as Forward does. Output k receives the result of permuted source k.
        InlineArray3<JxlModularChannel> sources = default;
        sources[0] = first;
        sources[1] = second;
        sources[2] = third;
        int permutation = rctType / 7;
        Apply(
            rctType % 7,
            sources[permutation % 3],
            sources[(permutation + 1 + (permutation / 3)) % 3],
            sources[(permutation + 2 - (permutation / 3)) % 3],
            outputs[0],
            outputs[1],
            outputs[2]);
    }

    /// <summary>
    /// Applies one forward RCT operation to all rows of three equally shaped channels.
    /// </summary>
    /// <param name="operation">The arithmetic operation from 0 to 6.</param>
    /// <param name="first">The first source channel.</param>
    /// <param name="second">The second source channel.</param>
    /// <param name="third">The third source channel.</param>
    /// <param name="firstOutput">The first output channel. It can be the first source channel.</param>
    /// <param name="secondOutput">The second output channel. It can be the second source channel.</param>
    /// <param name="thirdOutput">The third output channel. It can be the third source channel.</param>
    private static void Apply(
        int operation,
        JxlModularChannel first,
        JxlModularChannel second,
        JxlModularChannel third,
        JxlModularChannel firstOutput,
        JxlModularChannel secondOutput,
        JxlModularChannel thirdOutput)
    {
        for (int y = 0; y < first.Height; y++)
        {
            JxlModularColorTransform.ApplyForward(
                operation,
                first.GetRow<int>(y),
                second.GetRow<int>(y),
                third.GetRow<int>(y),
                firstOutput.GetRow<int>(y),
                secondOutput.GetRow<int>(y),
                thirdOutput.GetRow<int>(y));
        }
    }

    /// <summary>
    /// Replaces the packed residuals of a row after the first row with their tokens, and stores the capped neighbor difference of each
    /// column.
    /// </summary>
    /// <param name="row">The sample row.</param>
    /// <param name="top">The preceding sample row.</param>
    /// <param name="tokens">The packed residuals of the row. They receive the tokens.</param>
    /// <param name="differences">The output row of the largest neighbor differences, capped at 500.</param>
    private static void TokenizeWithDifferences(ReadOnlySpan<int> row, ReadOnlySpan<int> top, Span<uint> tokens, Span<uint> differences)
    {
        // Column 0 uses the top sample as the left and the top-left sample, so its neighbors are equal and its difference is 0.
        JxlHybridUint.Encode420(tokens[0], out uint firstToken, out _, out _);
        tokens[0] = firstToken;
        differences[0] = 0;

        ref int rowRef = ref MemoryMarshal.GetReference(row);
        ref int topRef = ref MemoryMarshal.GetReference(top);
        ref uint tokenRef = ref MemoryMarshal.GetReference(tokens);
        ref uint differenceRef = ref MemoryMarshal.GetReference(differences);
        uint cap = CostMaximumDifference;
        int x = 1;

        // Lane i is column x + i. The left samples are the row loaded one column earlier, and the top-left samples are the top row loaded
        // one column earlier. The largest minus the smallest neighbor is at most 2^32 - 1, so the wrapped int difference read as uint is
        // exact, and the unsigned minimum gives the capped scalar value. The counts start after column 0, so no load passes the row end.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = (row.Length - x).Vector512Count<int>();
            for (nuint block = 0; block < count; block++, x += Vector512<int>.Count)
            {
                Vector512<int> left = Vector512.LoadUnsafe(ref rowRef, (nuint)(x - 1));
                Vector512<int> above = Vector512.LoadUnsafe(ref topRef, (nuint)x);
                Vector512<int> aboveLeft = Vector512.LoadUnsafe(ref topRef, (nuint)(x - 1));
                Vector512<int> high = Vector512.Max(Vector512.Max(left, above), aboveLeft);
                Vector512<int> low = Vector512.Min(Vector512.Min(left, above), aboveLeft);
                Vector512.Min((high - low).AsUInt32(), Vector512.Create(cap)).StoreUnsafe(ref differenceRef, (nuint)x);

                JxlHybridUint.Encode420(Vector512.LoadUnsafe(ref tokenRef, (nuint)x), out Vector512<uint> token, out _, out _);
                token.StoreUnsafe(ref tokenRef, (nuint)x);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (row.Length - x).Vector256Count<int>();
            for (nuint block = 0; block < count; block++, x += Vector256<int>.Count)
            {
                Vector256<int> left = Vector256.LoadUnsafe(ref rowRef, (nuint)(x - 1));
                Vector256<int> above = Vector256.LoadUnsafe(ref topRef, (nuint)x);
                Vector256<int> aboveLeft = Vector256.LoadUnsafe(ref topRef, (nuint)(x - 1));
                Vector256<int> high = Vector256.Max(Vector256.Max(left, above), aboveLeft);
                Vector256<int> low = Vector256.Min(Vector256.Min(left, above), aboveLeft);
                Vector256.Min((high - low).AsUInt32(), Vector256.Create(cap)).StoreUnsafe(ref differenceRef, (nuint)x);

                JxlHybridUint.Encode420(Vector256.LoadUnsafe(ref tokenRef, (nuint)x), out Vector256<uint> token, out _, out _);
                token.StoreUnsafe(ref tokenRef, (nuint)x);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint count = (row.Length - x).Vector128Count<int>();
            for (nuint block = 0; block < count; block++, x += Vector128<int>.Count)
            {
                Vector128<int> left = Vector128.LoadUnsafe(ref rowRef, (nuint)(x - 1));
                Vector128<int> above = Vector128.LoadUnsafe(ref topRef, (nuint)x);
                Vector128<int> aboveLeft = Vector128.LoadUnsafe(ref topRef, (nuint)(x - 1));
                Vector128<int> high = Vector128.Max(Vector128.Max(left, above), aboveLeft);
                Vector128<int> low = Vector128.Min(Vector128.Min(left, above), aboveLeft);
                Vector128.Min((high - low).AsUInt32(), Vector128.Create(cap)).StoreUnsafe(ref differenceRef, (nuint)x);

                JxlHybridUint.Encode420(Vector128.LoadUnsafe(ref tokenRef, (nuint)x), out Vector128<uint> token, out _, out _);
                token.StoreUnsafe(ref tokenRef, (nuint)x);
            }
        }

        for (; x < row.Length; x++)
        {
            int left = row[x - 1];
            int above = top[x];
            int aboveLeft = top[x - 1];
            int high = Math.Max(Math.Max(left, above), aboveLeft);
            int low = Math.Min(Math.Min(left, above), aboveLeft);
            differences[x] = Math.Min((uint)(high - low), cap);

            JxlHybridUint.Encode420(tokens[x], out uint token, out _, out _);
            tokens[x] = token;
        }
    }

    /// <summary>
    /// Replaces packed residuals with their hybrid integer 4/2/0 tokens.
    /// </summary>
    /// <remarks>
    /// Each uint lane holds one packed residual. The shared hybrid integer split gives the scalar token in each lane.
    /// </remarks>
    private readonly struct Token420Operator : JxlSampleConverter.IConversionOperator<uint, uint, EmptyState>
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint Invoke(uint value, in EmptyState state)
        {
            JxlHybridUint.Encode420(value, out uint token, out _, out _);
            return token;
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<uint> Invoke(Vector128<uint> value, in EmptyState state)
        {
            JxlHybridUint.Encode420(value, out Vector128<uint> token, out _, out _);
            return token;
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<uint> Invoke(Vector256<uint> value, in EmptyState state)
        {
            JxlHybridUint.Encode420(value, out Vector256<uint> token, out _, out _);
            return token;
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<uint> Invoke(Vector512<uint> value, in EmptyState state)
        {
            JxlHybridUint.Encode420(value, out Vector512<uint> token, out _, out _);
            return token;
        }
    }
}
