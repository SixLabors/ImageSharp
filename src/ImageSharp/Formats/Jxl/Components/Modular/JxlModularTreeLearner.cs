// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Modular;

/// <summary>
/// Builds the modular trees of the encoder: learned trees, the predefined trees, the merge of the trees of stream runs, and the tree
/// tokens.
/// </summary>
internal static partial class JxlModularTreeLearner
{
    /// <summary>
    /// The tree token context of a split value.
    /// </summary>
    private const uint SplitValueContext = 0;

    /// <summary>
    /// The tree token context of a node property. A leaf writes property zero.
    /// </summary>
    private const uint PropertyContext = 1;

    /// <summary>
    /// The tree token context of a leaf predictor.
    /// </summary>
    private const uint PredictorContext = 2;

    /// <summary>
    /// The tree token context of a leaf predictor offset.
    /// </summary>
    private const uint OffsetContext = 3;

    /// <summary>
    /// The tree token context of the base-two logarithm of the largest power of two that divides a leaf multiplier.
    /// </summary>
    private const uint MultiplierLogContext = 4;

    /// <summary>
    /// The tree token context of the odd part of a leaf multiplier, minus one.
    /// </summary>
    private const uint MultiplierBitsContext = 5;

    /// <summary>
    /// The largest number of tree nodes that the format allows.
    /// </summary>
    private const int MaxTreeNodeCount = 1 << 22;

    /// <summary>
    /// The first sample capacity of the property quantization samples.
    /// </summary>
    private const int InitialPixelSampleCapacity = 1024;

    /// <summary>
    /// The first state word of the sample selection generator, xorshift128+.
    /// </summary>
    private const ulong RandomSeed0 = 0x94D049BB133111EB;

    /// <summary>
    /// The second state word of the sample selection generator. The quantization sample generator adds the stream ID to it.
    /// </summary>
    private const ulong RandomSeed1 = 0xBF58476D1CE4E5B9;

    /// <summary>
    /// Gets the 33 sorted split values of the fixed DC trees.
    /// </summary>
    private static ReadOnlySpan<int> FixedTreeCutoffs =>
    [
        -500, -392, -255, -191, -127, -95, -63, -47, -31, -23, -15, -11, -7, -4, -3, -1, 0,
        1, 3, 5, 7, 11, 15, 23, 31, 47, 63, 95, 127, 191, 255, 392, 500
    ];

    /// <summary>
    /// Learns one tree for a run of streams. The samples of all streams of the run go into one sample set.
    /// </summary>
    /// <param name="allocator">The allocator of the sample and search storage.</param>
    /// <param name="channels">The channels of all streams with signed 32-bit storage, stream after stream.</param>
    /// <param name="streamStarts">
    /// The first channel of each stream, then the channel count. Stream s has the channels from <c>streamStarts[s]</c> to
    /// <c>streamStarts[s + 1]</c>.
    /// </param>
    /// <param name="streamIds">The stream ID of each stream. The IDs of the run are consecutive and ascending.</param>
    /// <param name="streamOptions">The tree options of each stream. The first stream of the run gives the learning options.</param>
    /// <param name="start">The first stream of the run.</param>
    /// <param name="stop">The stream after the last stream of the run.</param>
    /// <param name="multiplierInfo">The multiplier boxes. The tree splits along their edges.</param>
    /// <param name="tree">The empty tree that receives the nodes.</param>
    public static void LearnTree(
        MemoryAllocator allocator,
        ReadOnlySpan<JxlModularChannel> channels,
        ReadOnlySpan<int> streamStarts,
        ReadOnlySpan<int> streamIds,
        ReadOnlySpan<JxlModularTreeOptions> streamOptions,
        int start,
        int stop,
        ReadOnlySpan<JxlModularMultiplierInfo> multiplierInfo,
        JxlModularEncoderTree tree)
    {
        ref readonly JxlModularTreeOptions first = ref streamOptions[start];
        using JxlModularTreeSamples samples = new(allocator);
        samples.SetPredictor(first.Predictor, first.TreeMode);
        samples.SetProperties(first.SplitProperties.Span, first.TreeMode);

        // One pass finds the sizes of the count and scratch buffers. The scratch rows are for the widest channel, so every channel
        // reuses one set of buffers.
        int maxChannelCount = 0;
        int maxWidth = 0;
        int maxPropertyRowCount = 0;
        for (int i = start; i < stop; i++)
        {
            maxChannelCount = Math.Max(maxChannelCount, streamStarts[i + 1] - streamStarts[i]);
            maxPropertyRowCount = Math.Max(
                maxPropertyRowCount,
                JxlModularTreeOptions.NonReferencePropertyCount + (JxlModularTreeOptions.ReferencePropertyCount * streamOptions[i].ReferenceChannelCount));

            foreach (JxlModularChannel channel in channels[streamStarts[i]..streamStarts[i + 1]])
            {
                maxWidth = Math.Max(maxWidth, channel.Width);
            }
        }

        // The sample counts are indexed by stream ID and by channel index. The channel ID list of each stream reuses one buffer.
        using IMemoryOwner<uint> groupCountOwner = allocator.Allocate<uint>(streamIds[stop - 1] + 1, AllocationOptions.Clean);
        using IMemoryOwner<uint> channelCountOwner = allocator.Allocate<uint>(maxChannelCount, AllocationOptions.Clean);
        using IMemoryOwner<int> channelIdOwner = allocator.Allocate<int>(maxChannelCount);
        Span<uint> groupSampleCounts = groupCountOwner.Memory.Span;
        Span<uint> channelSampleCounts = channelCountOwner.Memory.Span;
        Span<int> channelIds = channelIdOwner.Memory.Span;

        // The quantization samples grow while they are collected, so the owners change. They are released in the finally block, and
        // the first owner also when the second allocation fails.
        IMemoryOwner<int> pixelOwner = allocator.Allocate<int>(InitialPixelSampleCapacity);
        IMemoryOwner<int> differenceOwner;
        try
        {
            differenceOwner = allocator.Allocate<int>(InitialPixelSampleCapacity);
        }
        catch
        {
            pixelOwner.Dispose();
            throw;
        }

        try
        {
            int pixelSampleCount = 0;
            for (int i = start; i < stop; i++)
            {
                CollectPixelSamples(
                    allocator,
                    channels[streamStarts[i]..streamStarts[i + 1]],
                    in streamOptions[i],
                    streamIds[i],
                    groupSampleCounts,
                    channelSampleCounts,
                    channelIds,
                    ref pixelOwner,
                    ref differenceOwner,
                    ref pixelSampleCount);
            }

            JxlModularPropertyRange range = new(0, (uint)maxChannelCount, (uint)streamIds[start], (uint)streamIds[stop - 1] + 1);
            samples.PreQuantizeProperties(
                range,
                multiplierInfo,
                groupSampleCounts,
                channelSampleCounts,
                pixelOwner.Memory.Span[..pixelSampleCount],
                differenceOwner.Memory.Span[..pixelSampleCount],
                first.MaxPropertyValues);

            // The pixel count starts with the channels of the first stream, then each gathered sample adds one. Learning uses it only to
            // scale the split threshold by the sampled fraction.
            long totalPixels = 0;
            foreach (JxlModularChannel channel in channels[streamStarts[start]..streamStarts[start + 1]])
            {
                if (!channel.IsMetadata && (channel.Width > first.MaxChannelSize || channel.Height > first.MaxChannelSize))
                {
                    break;
                }

                totalPixels += (long)channel.Width * channel.Height;
            }

            totalPixels = Math.Max(totalPixels, 1);

            using IMemoryOwner<int> propertyOwner = allocator.Allocate<int>(maxPropertyRowCount * maxWidth);
            using IMemoryOwner<int> errorOwner = allocator.Allocate<int>(JxlWeightedPredictor.GetStorageLength(maxWidth));
            using IMemoryOwner<long> weightedPredictionOwner = allocator.Allocate<long>(maxWidth);
            Span<int> properties = propertyOwner.Memory.Span;
            Span<int> errors = errorOwner.Memory.Span;
            Span<long> weightedPredictions = weightedPredictionOwner.Memory.Span;

            for (int i = start; i < stop; i++)
            {
                ReadOnlySpan<JxlModularChannel> streamChannels = channels[streamStarts[i]..streamStarts[i + 1]];
                if (streamChannels.IsEmpty)
                {
                    continue;
                }

                // A stream without weighted prediction leaves keeps the default weighted header. The error property still uses it.
                ref readonly JxlModularTreeOptions options = ref streamOptions[i];
                JxlWeightedPredictor weightedPredictor = JxlWeightedPredictor.Create(
                    options.Predictor is JxlModularTreePredictor.Weighted or JxlModularTreePredictor.Best or JxlModularTreePredictor.Variable
                        ? options.WeightedPredictorMode
                        : 0);

                for (int c = 0; c < streamChannels.Length; c++)
                {
                    JxlModularChannel channel = streamChannels[c];
                    if (!channel.IsMetadata && (channel.Width > options.MaxChannelSize || channel.Height > options.MaxChannelSize))
                    {
                        break;
                    }

                    if (channel.Width == 0 || channel.Height == 0)
                    {
                        continue;
                    }

                    GatherTreeData(
                        streamChannels,
                        c,
                        streamIds[i],
                        ref weightedPredictor,
                        in options,
                        samples,
                        properties,
                        errors,
                        weightedPredictions,
                        ref totalPixels);
                }
            }

            // The root is a leaf with the first predictor. Without samples it stays the only node.
            tree.Add(JxlModularEncoderTree.Node.Leaf(samples.GetPredictor(0)));
            if (!samples.HasSamples)
            {
                return;
            }

            // An empty channel range has no upper limit for learning. The stream range ends after the last stream ID, so it is never
            // empty.
            if (range.ChannelEnd == 0)
            {
                range.ChannelEnd = uint.MaxValue;
            }

            // A split must save more bits when more of the pixels are in the sample set. The float and double steps match libjxl.
            float pixelFraction = (float)samples.SampleCount / totalPixels;
            float requiredCost = (float)((pixelFraction * 0.9) + 0.1);
            samples.AllSamplesDone();
            FindBestSplit(allocator, samples, first.SplitThreshold * requiredCost, multiplierInfo, range, first.FastDecodeMultiplier, tree);
        }
        finally
        {
            pixelOwner.Dispose();
            differenceOwner.Dispose();
        }
    }

    /// <summary>
    /// Builds a tree that does not depend on the samples.
    /// </summary>
    /// <param name="kind">The tree kind. <see cref="JxlModularTreeKind.Learn"/> is not a predefined tree.</param>
    /// <param name="totalPixels">The number of samples that the tree codes. Small images get smaller trees.</param>
    /// <param name="bitDepth">The sample bit depth. The fixed DC trees scale their split values for more than 11 bits.</param>
    /// <param name="previousPropertyCount">The number of reference channels. The gradient DC tree splits on the first reference when it is not zero.</param>
    /// <param name="tree">The empty tree that receives the nodes.</param>
    public static void PredefinedTree(JxlModularTreeKind kind, long totalPixels, int bitDepth, int previousPropertyCount, JxlModularEncoderTree tree)
    {
        switch (kind)
        {
            case JxlModularTreeKind.JpegTranscodeAcMetadata:
            case JxlModularTreeKind.TrivialTreeNoPredictor:
                // All the samples are zero, so one leaf with the zero predictor is enough.
                tree.Add(JxlModularEncoderTree.Node.Leaf(JxlModularTreePredictor.Zero));
                return;

            case JxlModularTreeKind.FastAcMetadata:
                // All the samples are zero except the quantization field.
                tree.Add(JxlModularEncoderTree.Node.Leaf(JxlModularTreePredictor.Left));
                return;

            case JxlModularTreeKind.AcMetadata:
                if (totalPixels < 1024)
                {
                    tree.Add(JxlModularEncoderTree.Node.Leaf(JxlModularTreePredictor.Left));
                    return;
                }

                // Channel 0 and 1 are the chroma from luma factors, channel 2 the AC strategy and the quantization field, and channel 3 the
                // edge-preserving filter field. Each split names its left child. The right child follows the left child.
                // Nodes 0 to 2 split on the channel.
                AddSplit(tree, 0, 1, 1);
                AddSplit(tree, 0, 2, 3);
                AddSplit(tree, 0, 0, 5);

                // Node 3 is the filter field (all 0 or 4): N > 3. Node 4 is the strategy and quantization channel: y > 0.
                AddSplit(tree, 6, 3, 21);
                AddSplit(tree, 2, 0, 7);

                // Nodes 5 and 6 are the chroma from luma factors.
                tree.Add(JxlModularEncoderTree.Node.Leaf(JxlModularTreePredictor.Gradient));
                tree.Add(JxlModularEncoderTree.Node.Leaf(JxlModularTreePredictor.Gradient));

                // Node 7 splits the quantization field on the W value. Node 8 splits the AC strategy into four segments on the W value:
                // 8x8 from 0 to 3, large squares 4 and 5, large rectangles 6 to 11, and 8x8 from 12.
                AddSplit(tree, 7, 5, 9);
                AddSplit(tree, 7, 5, 15);

                // The quantization field segments.
                AddSplit(tree, 7, 11, 11);
                AddSplit(tree, 7, 3, 13);
                for (int i = 0; i < 4; i++)
                {
                    tree.Add(JxlModularEncoderTree.Node.Leaf(JxlModularTreePredictor.Left));
                }

                // The AC strategy segments.
                AddSplit(tree, 7, 11, 17);
                AddSplit(tree, 7, 3, 19);
                for (int i = 0; i < 4; i++)
                {
                    tree.Add(JxlModularEncoderTree.Node.Leaf(JxlModularTreePredictor.Zero));
                }

                // The filter field: W > 3.
                AddSplit(tree, 7, 3, 23);
                AddSplit(tree, 7, 3, 25);
                for (int i = 0; i < 4; i++)
                {
                    tree.Add(JxlModularEncoderTree.Node.Leaf(JxlModularTreePredictor.Zero));
                }

                return;

            case JxlModularTreeKind.WeightedFixedDc:
                MakeFixedTree(JxlModularTreeOptions.WeightedProperty, FixedTreeCutoffs, JxlModularTreePredictor.Weighted, totalPixels, bitDepth, tree);
                return;

            default:
                // The gradient DC tree splits on the value of the first reference channel when there is one, else on the gradient property.
                int property = previousPropertyCount > 0
                    ? JxlModularTreeOptions.NonReferencePropertyCount + 2
                    : JxlModularTreeOptions.GradientProperty;

                MakeFixedTree(property, FixedTreeCutoffs, JxlModularTreePredictor.Gradient, totalPixels, bitDepth, tree);
                return;
        }
    }

    /// <summary>
    /// Merges the trees of stream runs into one tree with splits on the stream ID property.
    /// </summary>
    /// <param name="trees">The tree of each run.</param>
    /// <param name="treeSplits">The first stream ID of each run, then the stream ID after the last run.</param>
    /// <param name="begin">The first run to merge.</param>
    /// <param name="end">The run after the last run to merge.</param>
    /// <param name="tree">The tree that receives the nodes.</param>
    public static void MergeTrees(ReadOnlySpan<JxlModularEncoderTree> trees, ReadOnlySpan<int> treeSplits, int begin, int end, JxlModularEncoderTree tree)
    {
        if (end == begin + 1)
        {
            // Append the tree of the run. Its child indices move by the node count before it.
            // Leaf children are not used, so only the splits change.
            int offset = tree.Count;
            foreach (JxlModularEncoderTree.Node source in trees[begin].Nodes)
            {
                JxlModularEncoderTree.Node node = source;
                if (node.Property >= 0)
                {
                    node.LeftChild += offset;
                    node.RightChild += offset;
                }

                tree.Add(in node);
            }

            return;
        }

        // The stream IDs from treeSplits[mid] go to the left child, which has the later runs.
        int middle = (begin + end) / 2;
        int current = tree.Count;
        tree.Add(JxlModularEncoderTree.Node.Split(1, treeSplits[middle] - 1, 0, 0));

        tree[current].LeftChild = tree.Count;
        MergeTrees(trees, treeSplits, middle, end, tree);

        tree[current].RightChild = tree.Count;
        MergeTrees(trees, treeSplits, begin, middle, tree);
    }

    /// <summary>
    /// Writes the tree tokens and the decoded form of a tree. The nodes go in breadth-first order, so the children of each split
    /// are adjacent.
    /// </summary>
    /// <param name="allocator">The allocator of the node queue.</param>
    /// <param name="tree">The tree.</param>
    /// <param name="values">The token values, at least <see cref="JxlModularEncoderTree.TokenCount"/> of them.</param>
    /// <param name="contexts">The token contexts, from 0 to 5, one for each token value.</param>
    /// <param name="decodedTree">
    /// The decoded tree, one node for each tree node. The first child of a leaf is its context, the leaf number in breadth-first order.
    /// </param>
    /// <returns>The number of tokens.</returns>
    /// <exception cref="ImageFormatException">The tree has more nodes than the format allows.</exception>
    public static int TokenizeTree(
        MemoryAllocator allocator,
        JxlModularEncoderTree tree,
        Span<uint> values,
        Span<uint> contexts,
        Span<JxlModularTree.Node> decodedTree)
    {
        if (tree.Count > MaxTreeNodeCount)
        {
            throw new ImageFormatException("The JPEG XL modular tree has more nodes than the format allows.");
        }

        // Each node goes into the queue once, so the queue needs no wrap. The head and the tail only increase.
        using IMemoryOwner<int> queueOwner = allocator.Allocate<int>(tree.Count);
        Span<int> queue = queueOwner.Memory.Span;
        int head = 0;
        int tail = 0;
        queue[tail++] = 0;

        int tokenCount = 0;
        int decodedCount = 0;
        int leafCount = 0;
        while (head < tail)
        {
            ref readonly JxlModularEncoderTree.Node node = ref tree[queue[head++]];
            values[tokenCount] = (uint)(node.Property + 1);
            contexts[tokenCount++] = PropertyContext;

            if (node.Property < 0)
            {
                // The multiplier is the odd part shifted left by its trailing zero count.
                int offset = (int)node.PredictorOffset;
                int multiplierLog = BitOperations.TrailingZeroCount(node.Multiplier);

                values[tokenCount] = (uint)node.Predictor;
                contexts[tokenCount++] = PredictorContext;
                values[tokenCount] = JxlSignedPacking.PackSigned(offset);
                contexts[tokenCount++] = OffsetContext;
                values[tokenCount] = (uint)multiplierLog;
                contexts[tokenCount++] = MultiplierLogContext;
                values[tokenCount] = (node.Multiplier >> multiplierLog) - 1;
                contexts[tokenCount++] = MultiplierBitsContext;

                decodedTree[decodedCount++] = new JxlModularTree.Node(-1, offset, leafCount++, (byte)node.Predictor, node.Multiplier);
                continue;
            }

            // The children of this split come after all the nodes that are in the queue now, so their first index is the decoded count
            // plus the queue length plus one.
            decodedTree[decodedCount] = new JxlModularTree.Node(node.Property, node.SplitValue, decodedCount + (tail - head) + 1, 0, 1);
            decodedCount++;

            queue[tail++] = node.LeftChild;
            queue[tail++] = node.RightChild;
            values[tokenCount] = JxlSignedPacking.PackSigned(node.SplitValue);
            contexts[tokenCount++] = SplitValueContext;
        }

        return tokenCount;
    }

    /// <summary>
    /// Adds a split whose right child follows its left child.
    /// </summary>
    /// <param name="tree">The tree.</param>
    /// <param name="property">The split property.</param>
    /// <param name="splitValue">The split value.</param>
    /// <param name="leftChild">The child for the samples whose property is greater than the split value.</param>
    private static void AddSplit(JxlModularEncoderTree tree, int property, int splitValue, int leftChild)
        => tree.Add(JxlModularEncoderTree.Node.Split(property, splitValue, leftChild, leftChild + 1));

    /// <summary>
    /// Builds a balanced tree that splits one property at sorted split values, with the same predictor in every leaf.
    /// </summary>
    /// <param name="property">The split property.</param>
    /// <param name="cutoffs">The sorted split values, at most 63 of them.</param>
    /// <param name="predictor">The predictor of every leaf.</param>
    /// <param name="pixelCount">The number of samples that the tree codes. Fewer samples give a lower tree.</param>
    /// <param name="bitDepth">The sample bit depth. Each bit above 11 doubles the split values, up to four times.</param>
    /// <param name="tree">The empty tree that receives the nodes.</param>
    private static void MakeFixedTree(
        int property,
        ReadOnlySpan<int> cutoffs,
        JxlModularTreePredictor predictor,
        long pixelCount,
        int bitDepth,
        JxlModularEncoderTree tree)
    {
        // A node with fewer than minGap split values stays a leaf. Small images get fewer nodes.
        ulong pixels = (ulong)pixelCount;
        int logPixels = BitOperations.Log2(pixels) + (BitOperations.IsPow2(pixels) ? 0 : 1);
        int minGap = logPixels < 14 ? 8 * (14 - logPixels) : 0;
        int shift = bitDepth > 11 ? Math.Min(4, bitDepth - 11) : 0;

        // The breadth-first queue adds a leaf for each entry it adds, so entry k is node k. The queue is then the node range of each
        // node: the cutoffs from begin to end that the node can still split on. A tree of n cutoffs has at most 2n+1 nodes.
        InlineArray128<byte> beginStorage = default;
        InlineArray128<byte> endStorage = default;
        Span<byte> begins = beginStorage;
        Span<byte> ends = endStorage;
        begins[0] = 0;
        ends[0] = (byte)cutoffs.Length;
        tree.Add(JxlModularEncoderTree.Node.Leaf(predictor));

        for (int node = 0; node < tree.Count; node++)
        {
            int begin = begins[node];
            int end = ends[node];
            if (begin + minGap >= end)
            {
                continue;
            }

            // The upper half goes to the left child, because the left child takes the property values above the split value.
            int split = (begin + end) / 2;
            int left = tree.Count;
            tree[node] = JxlModularEncoderTree.Node.Split(property, cutoffs[split] << shift, left, left + 1);

            begins[left] = (byte)(split + 1);
            ends[left] = (byte)end;
            tree.Add(JxlModularEncoderTree.Node.Leaf(predictor));

            begins[left + 1] = (byte)begin;
            ends[left + 1] = (byte)split;
            tree.Add(JxlModularEncoderTree.Node.Leaf(predictor));
        }
    }

    /// <summary>
    /// Collects a random tenth of the samples that tree learning uses, and counts the samples of each stream and channel.
    /// The values and the differences to the left value give the quantization thresholds of the sample properties.
    /// </summary>
    /// <param name="allocator">The allocator of the sample storage.</param>
    /// <param name="channels">The channels of the stream.</param>
    /// <param name="options">The tree options of the stream.</param>
    /// <param name="streamId">The stream ID. It also seeds the random selection.</param>
    /// <param name="groupSampleCounts">The sample count of each stream ID. The stream adds its count.</param>
    /// <param name="channelSampleCounts">The sample count of each channel index. Each channel adds its count.</param>
    /// <param name="channelIds">The scratch list of the selected channels, at least the channel count long.</param>
    /// <param name="pixelOwner">The collected values. The storage grows when it is full.</param>
    /// <param name="differenceOwner">The collected differences. The storage grows when it is full.</param>
    /// <param name="sampleCount">The number of collected values and differences.</param>
    private static void CollectPixelSamples(
        MemoryAllocator allocator,
        ReadOnlySpan<JxlModularChannel> channels,
        in JxlModularTreeOptions options,
        int streamId,
        Span<uint> groupSampleCounts,
        Span<uint> channelSampleCounts,
        Span<int> channelIds,
        ref IMemoryOwner<int> pixelOwner,
        ref IMemoryOwner<int> differenceOwner,
        ref int sampleCount)
    {
        if (options.SampleFraction == 0)
        {
            return;
        }

        // The selection takes a tenth of the learning fraction. The float and double steps match libjxl.
        float fraction = (float)Math.Min(options.SampleFraction * 0.1, 0.99);
        float inverseLog = (float)(1.0 / MathF.Log(1F - fraction));

        // Channels of width 1 have no left neighbor and are skipped. The counts use wrapping 32-bit sums.
        int channelIdCount = 0;
        long totalPixels = 0;
        for (int i = 0; i < channels.Length; i++)
        {
            JxlModularChannel channel = channels[i];
            if (!channel.IsMetadata && (channel.Width > options.MaxChannelSize || channel.Height > options.MaxChannelSize))
            {
                break;
            }

            if (channel.Width <= 1 || channel.Height == 0)
            {
                continue;
            }

            long channelPixels = (long)channel.Width * channel.Height;
            channelIds[channelIdCount++] = i;
            groupSampleCounts[streamId] += (uint)channelPixels;
            channelSampleCounts[i] += (uint)channelPixels;
            totalPixels += channelPixels;
        }

        if (channelIdCount == 0)
        {
            return;
        }

        ReadOnlySpan<int> selectedIds = channelIds[..channelIdCount];
        Reserve(allocator, ref pixelOwner, sampleCount, sampleCount + (int)(fraction * totalPixels));
        Reserve(allocator, ref differenceOwner, sampleCount, sampleCount + (int)(fraction * totalPixels));
        Span<int> pixels = pixelOwner.Memory.Span;
        Span<int> differences = differenceOwner.Memory.Span;

        // The gaps between selected samples follow a geometric distribution, so each sample is selected with the given fraction.
        ulong state0 = RandomSeed0;
        ulong state1 = RandomSeed1 + (ulong)streamId;
        int index = 0;
        int y = 0;
        ulong x = 0;
        AdvanceSample(channels, selectedIds, NextGeometric(ref state0, ref state1, inverseLog), ref index, ref y, ref x);
        for (; index < selectedIds.Length; AdvanceSample(channels, selectedIds, NextGeometric(ref state0, ref state1, inverseLog) + 1, ref index, ref y, ref x))
        {
            // The random gaps can select more samples than the expected count. The storage then grows, and the spans follow it.
            if (sampleCount == pixels.Length)
            {
                Reserve(allocator, ref pixelOwner, sampleCount, sampleCount + 1);
                Reserve(allocator, ref differenceOwner, sampleCount, sampleCount + 1);
                pixels = pixelOwner.Memory.Span;
                differences = differenceOwner.Memory.Span;
            }

            // The width is at least 2, so column 0 uses column 1 as its neighbor. The 32-bit difference is the low half of the wide
            // difference.
            ReadOnlySpan<int> row = channels[selectedIds[index]].GetRow<int>(y);
            int column = (int)x;
            int value = row[column];
            pixels[sampleCount] = value;
            differences[sampleCount] = value - row[column == 0 ? 1 : column - 1];
            sampleCount++;
        }
    }

    /// <summary>
    /// Moves the sample position forward in row order over the selected channels.
    /// </summary>
    /// <param name="channels">The channels of the stream.</param>
    /// <param name="channelIds">The selected channels.</param>
    /// <param name="amount">The number of samples to move.</param>
    /// <param name="index">The selected channel. It reaches the channel count after the last sample.</param>
    /// <param name="y">The row.</param>
    /// <param name="x">The column.</param>
    private static void AdvanceSample(
        ReadOnlySpan<JxlModularChannel> channels,
        ReadOnlySpan<int> channelIds,
        ulong amount,
        ref int index,
        ref int y,
        ref ulong x)
    {
        x += amount;
        while (x >= (ulong)channels[channelIds[index]].Width)
        {
            x -= (ulong)channels[channelIds[index]].Width;
            y++;
            if (y == channels[channelIds[index]].Height)
            {
                index++;
                y = 0;
                if (index >= channelIds.Length)
                {
                    return;
                }
            }
        }
    }

    /// <summary>
    /// Grows a sample storage to at least the required length. The storage at least doubles, and the first values stay.
    /// </summary>
    /// <param name="allocator">The allocator of the storage.</param>
    /// <param name="owner">The storage. It changes when it grows.</param>
    /// <param name="count">The number of values to keep.</param>
    /// <param name="required">The required length.</param>
    private static void Reserve(MemoryAllocator allocator, ref IMemoryOwner<int> owner, int count, int required)
    {
        if (required <= owner.Memory.Length)
        {
            return;
        }

        IMemoryOwner<int> replacement = allocator.Allocate<int>(Math.Max(required, 2 * owner.Memory.Length));
        owner.Memory.Span[..count].CopyTo(replacement.Memory.Span);
        owner.Dispose();
        owner = replacement;
    }

    /// <summary>
    /// Adds the selected samples of one channel to the sample set. Each sample has its quantized properties and the residual token of
    /// each predictor.
    /// </summary>
    /// <param name="channels">The channels of the stream. The earlier channels are the references.</param>
    /// <param name="channelIndex">The channel.</param>
    /// <param name="streamId">The stream ID, property 1.</param>
    /// <param name="weightedPredictor">The weighted predictor with the header of the stream. The method resets it for the channel.</param>
    /// <param name="options">The tree options of the stream.</param>
    /// <param name="samples">The sample set.</param>
    /// <param name="properties">The scratch property rows, at least the property row count times the channel width.</param>
    /// <param name="errors">The scratch weighted predictor errors, at least the storage length for the channel width.</param>
    /// <param name="weightedPredictions">The scratch weighted predictions, at least the channel width.</param>
    /// <param name="totalPixels">The number of samples looked at. Each sample of the channel adds one.</param>
    private static void GatherTreeData(
        ReadOnlySpan<JxlModularChannel> channels,
        int channelIndex,
        int streamId,
        ref JxlWeightedPredictor weightedPredictor,
        in JxlModularTreeOptions options,
        JxlModularTreeSamples samples,
        Span<int> properties,
        Span<int> errors,
        Span<long> weightedPredictions,
        ref long totalPixels)
    {
        JxlModularChannel channel = channels[channelIndex];
        int width = channel.Width;
        int height = channel.Height;
        int referenceCount = options.ReferenceChannelCount;

        // The property rows are property-major with one row of the channel width for each property. Rows 0 and 1 are the channel
        // and the stream ID, which are constant for the channel.
        int stride = width;
        properties[..width].Fill(channelIndex);
        properties.Slice(stride, width).Fill(streamId);
        Span<int> errorProperties = properties.Slice(JxlModularTreeOptions.WeightedProperty * stride, width);
        weightedPredictor.Reset(errors, width);

        // A fraction of 0 disables learning. A small channel gives at least 1024 samples. The float and double steps match libjxl.
        double pixelFraction = Math.Min(1F, options.SampleFraction);
        if (pixelFraction > 0)
        {
            pixelFraction = Math.Max(pixelFraction, Math.Min(1.0, 1024.0 / ((long)width * height)));
        }

        // A sample is selected when the high half of the next random value is at most this threshold.
        ulong threshold = (ulong)((ulong.MaxValue >> 32) * pixelFraction);
        ulong state0 = RandomSeed0;
        ulong state1 = RandomSeed1;
        samples.PrepareForSamples((long)((pixelFraction * height * width) + 64));

        // One predictor needs only its own prediction. A predictor set needs all of them, indexed by predictor code.
        bool multiplePredictors = samples.PredictorCount != 1;
        byte singlePredictor = (byte)samples.GetPredictor(0);
        InlineArray16<long> predictionStorage = default;
        Span<long> predictions = predictionStorage;

        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<int> row = channel.GetRow<int>(y);
            ReadOnlySpan<int> topRow = y > 0 ? channel.GetRow<int>(y - 1) : default;
            ReadOnlySpan<int> topTopRow = y > 1 ? channel.GetRow<int>(y - 2) : default;

            // The row work is vectorized in the property operator. The weighted state is serial in x, and it runs for every sample,
            // because the error property and the next samples need it.
            JxlModularProperties.ComputeRow(row, topRow, topTopRow, y, properties, stride);
            if (referenceCount > 0)
            {
                JxlModularProperties.ComputeReferenceRows(channels, channelIndex, y, referenceCount, properties, stride);
            }

            JxlModularProperties.ComputeWeightedRow(ref weightedPredictor, errors, row, topRow, topTopRow, y, errorProperties, weightedPredictions);

            // The random sequence is serial, so the selection is a scalar loop. Only the selected columns compute predictions.
            for (int x = 0; x < width; x++)
            {
                if ((NextRandom(ref state0, ref state1) >> 32) > threshold)
                {
                    continue;
                }

                if (multiplePredictors)
                {
                    JxlModularProperties.PredictAll(row, topRow, topTopRow, x, weightedPredictions[x], predictions);
                }
                else
                {
                    predictions[singlePredictor] = JxlModularProperties.Predict(singlePredictor, row, topRow, topTopRow, x, weightedPredictions[x]);
                }

                samples.AddSample(row[x], properties, stride, x, predictions);
            }
        }

        totalPixels += (long)width * height;
    }

    /// <summary>
    /// Gets the next value of the xorshift128+ generator.
    /// </summary>
    /// <param name="state0">The first state word.</param>
    /// <param name="state1">The second state word.</param>
    /// <returns>The sum of the two state words before the step.</returns>
    private static ulong NextRandom(ref ulong state0, ref ulong state1)
    {
        ulong mixed = state0;
        ulong next = state1;
        ulong result = mixed + next;
        state0 = next;
        mixed ^= mixed << 23;
        mixed ^= next ^ (mixed >> 18) ^ (next >> 5);
        state1 = mixed;
        return result;
    }

    /// <summary>
    /// Gets the next value of a geometric distribution: the number of failed trials before the first success.
    /// </summary>
    /// <param name="state0">The first state word of the generator.</param>
    /// <param name="state1">The second state word of the generator.</param>
    /// <param name="inverseLog">One divided by the natural logarithm of one minus the success probability.</param>
    /// <returns>The number of failed trials.</returns>
    private static uint NextGeometric(ref ulong state0, ref ulong state1, float inverseLog)
    {
        // The top 23 bits are the mantissa of a float in [1, 2). Minus one, this is a uniform float in [0, 1).
        float uniform = BitConverter.UInt32BitsToSingle((uint)(NextRandom(ref state0, ref state1) >> 41) | 0x3F800000U) - 1F;
        return (uint)(MathF.Log(1F - uniform) * inverseLog);
    }
}
