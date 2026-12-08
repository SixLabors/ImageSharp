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
/// <remarks>
/// One instance learns and tokenizes the trees of one image, one tree after the other. Its work buffers grow only for a larger tree,
/// so the trees of all streams share one set of buffers.
/// </remarks>
internal sealed partial class JxlModularTreeLearner : IDisposable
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
    /// The allocator of the work buffers.
    /// </summary>
    private readonly MemoryAllocator allocator;

    /// <summary>
    /// The sample set of the tree that is learned. Each tree resets it.
    /// </summary>
    private readonly JxlModularTreeSamples samples;

    /// <summary>
    /// The sample counts of the property quantization: the count of each stream ID, then the count of each channel index.
    /// </summary>
    private IMemoryOwner<uint>? sampleCountOwner;

    /// <summary>
    /// The number of entries of <see cref="sampleCountOwner"/>.
    /// </summary>
    private int sampleCountCapacity;

    /// <summary>
    /// The rows of the sample gathering: the selected channel list, then the property rows, then the weighted predictor errors.
    /// </summary>
    private IMemoryOwner<int>? rowOwner;

    /// <summary>
    /// The number of entries of <see cref="rowOwner"/>.
    /// </summary>
    private int rowCapacity;

    /// <summary>
    /// The weighted predictions of one sample row.
    /// </summary>
    private IMemoryOwner<long>? predictionOwner;

    /// <summary>
    /// The number of entries of <see cref="predictionOwner"/>.
    /// </summary>
    private int predictionCapacity;

    /// <summary>
    /// The histograms of the split search: the token counts of each predictor, the count increase rows, the value use counts, and
    /// the histograms above and below the split.
    /// </summary>
    private IMemoryOwner<int>? histogramOwner;

    /// <summary>
    /// The number of entries of <see cref="histogramOwner"/>.
    /// </summary>
    private int histogramCapacity;

    /// <summary>
    /// The extra bit increase of each property value of the split search.
    /// </summary>
    private IMemoryOwner<long>? extraBitsOwner;

    /// <summary>
    /// The number of entries of <see cref="extraBitsOwner"/>.
    /// </summary>
    private int extraBitsCapacity;

    /// <summary>
    /// The costs of the split search: the left costs, then the right costs of each property value.
    /// </summary>
    private IMemoryOwner<CostInfo>? costOwner;

    /// <summary>
    /// The number of entries of <see cref="costOwner"/>.
    /// </summary>
    private int costCapacity;

    /// <summary>
    /// The node stack of the split search.
    /// </summary>
    private IMemoryOwner<NodeInfo>? stackOwner;

    /// <summary>
    /// The number of entries of <see cref="stackOwner"/>.
    /// </summary>
    private int stackCapacity;

    /// <summary>
    /// The node queue of the tree tokenization.
    /// </summary>
    private IMemoryOwner<int>? queueOwner;

    /// <summary>
    /// The number of entries of <see cref="queueOwner"/>.
    /// </summary>
    private int queueCapacity;

    /// <summary>
    /// The decoded form of the last tokenized tree.
    /// </summary>
    private IMemoryOwner<JxlModularTree.Node>? decodedOwner;

    /// <summary>
    /// The number of entries of <see cref="decodedOwner"/>.
    /// </summary>
    private int decodedCapacity;

    /// <summary>
    /// Initializes a new instance of the <see cref="JxlModularTreeLearner"/> class. The work buffers are allocated on first use.
    /// </summary>
    /// <param name="allocator">The allocator of the work buffers.</param>
    public JxlModularTreeLearner(MemoryAllocator allocator)
    {
        this.allocator = allocator;
        this.samples = new JxlModularTreeSamples(allocator);
    }

    /// <summary>
    /// The property rows and the weighted pass that the tree samples read.
    /// </summary>
    [Flags]
    private enum PropertyRows
    {
        /// <summary>
        /// The samples read no row from 2 to 15.
        /// </summary>
        None = 0,

        /// <summary>
        /// The samples read property 9, the gradient.
        /// </summary>
        Gradient = 1,

        /// <summary>
        /// The samples read a property from 2 to 14 other than 9.
        /// </summary>
        All = 2,

        /// <summary>
        /// The samples read property 15 or the weighted prediction.
        /// </summary>
        Weighted = 4
    }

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
    public void LearnTree(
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
        JxlModularTreeSamples samples = this.samples;
        samples.Reset();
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

        // The sample counts are indexed by stream ID and by channel index. They are sums, so they start at zero.
        int groupCount = streamIds[stop - 1] + 1;
        Span<uint> sampleCounts = JxlScratchBuffer.Rent(this.allocator, ref this.sampleCountOwner, ref this.sampleCountCapacity, groupCount + maxChannelCount);
        sampleCounts.Clear();
        Span<uint> groupSampleCounts = sampleCounts[..groupCount];
        Span<uint> channelSampleCounts = sampleCounts[groupCount..];

        // The row buffer holds the channel ID list of the collection, then the property rows and the weighted predictor errors of the
        // widest channel, so every channel reuses one set of rows.
        int propertyLength = maxPropertyRowCount * maxWidth;
        Span<int> rowBuffer = JxlScratchBuffer.Rent(
            this.allocator, ref this.rowOwner, ref this.rowCapacity, maxChannelCount + propertyLength + JxlWeightedPredictor.GetStorageLength(maxWidth));

        Span<int> channelIds = rowBuffer[..maxChannelCount];

        // Property quantization only uses the distribution of the selected values and differences. Count them as they are read.
        samples.PreparePropertyHistograms(out JxlModularTreeSamples.PropertyHistogram pixels, out JxlModularTreeSamples.PropertyHistogram differences);
        for (int i = start; i < stop; i++)
        {
            CollectPixelSamples(
                channels[streamStarts[i]..streamStarts[i + 1]],
                in streamOptions[i],
                streamIds[i],
                groupSampleCounts,
                channelSampleCounts,
                channelIds,
                pixels,
                differences);
        }

        JxlModularPropertyRange range = new(0, (uint)maxChannelCount, (uint)streamIds[start], (uint)streamIds[stop - 1] + 1);
        samples.PreQuantizeProperties(
            range,
            multiplierInfo,
            groupSampleCounts,
            channelSampleCounts,
            pixels,
            differences,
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

        Span<int> properties = rowBuffer.Slice(maxChannelCount, propertyLength);
        Span<int> errors = rowBuffer[(maxChannelCount + propertyLength)..];
        Span<long> weightedPredictions = JxlScratchBuffer.Rent(this.allocator, ref this.predictionOwner, ref this.predictionCapacity, maxWidth);

        // The samples read only their own properties and predictors. Rows 2 to 14 come from one vector pass, or property 9 alone
        // from the gradient pass, or none. The weighted pass runs only when property 15 or the weighted predictor is a sample input.
        // The rows that a sample reads have the same values in each case.
        PropertyRows rows = PropertyRows.None;
        for (int i = 0; i < samples.PropertyCount; i++)
        {
            int property = samples.GetProperty(i);
            if (property == JxlModularTreeOptions.WeightedProperty)
            {
                rows |= PropertyRows.Weighted;
            }
            else if (property == JxlModularTreeOptions.GradientProperty)
            {
                rows |= PropertyRows.Gradient;
            }
            else if (property >= JxlModularProperties.RowProperty && property < JxlModularTreeOptions.WeightedProperty)
            {
                rows |= PropertyRows.All;
            }
        }

        for (int i = 0; i < samples.PredictorCount; i++)
        {
            rows |= samples.GetPredictor(i) == JxlModularTreePredictor.Weighted ? PropertyRows.Weighted : PropertyRows.None;
        }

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
                    rows,
                    properties,
                    errors,
                    weightedPredictions,
                    ref totalPixels);
            }
        }

        // The root is a leaf with the first predictor. Without samples it stays the only node.
        tree.Add(JxlModularEncoderTree.Node.Leaf(samples.GetPredictor(0)));
        JxlModularTreeSamples.SampleRows? sampleRows = samples.FinishSampling();
        if (sampleRows is null)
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
        this.FindBestSplit(samples, sampleRows, first.SplitThreshold * requiredCost, multiplierInfo, range, first.FastDecodeMultiplier, tree);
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

                // Channel 0 and 1 are the chroma-from-luma factors, channel 2 the AC strategy and the quantization field, and channel 3 the
                // edge-preserving filter field. Each split names its left child. The right child follows the left child.
                // Nodes 0 to 2 split on the channel.
                AddSplit(tree, 0, 1, 1);
                AddSplit(tree, 0, 2, 3);
                AddSplit(tree, 0, 0, 5);

                // Node 3 is the filter field (all 0 or 4): N > 3. Node 4 is the strategy and quantization channel: y > 0.
                AddSplit(tree, 6, 3, 21);
                AddSplit(tree, 2, 0, 7);

                // Nodes 5 and 6 are the chroma-from-luma factors.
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
        // The merged tree has every run node and one stream split for each run after the first, so the storage grows once and the
        // recursion fills one span.
        int nodeCount = end - begin - 1;
        foreach (JxlModularEncoderTree runTree in trees[begin..end])
        {
            nodeCount += runTree.Count;
        }

        int first = tree.Count;
        int written = 0;
        MergeTrees(trees, treeSplits, begin, end, tree.Append(nodeCount), first, ref written);
    }

    /// <summary>
    /// Writes the tree tokens and the decoded form of a tree. The nodes go in breadth-first order, so the children of each split
    /// are adjacent.
    /// </summary>
    /// <param name="tree">The tree.</param>
    /// <param name="values">The token values, at least <see cref="JxlModularEncoderTree.TokenCount"/> of them.</param>
    /// <param name="contexts">The token contexts, from 0 to 5, one for each token value.</param>
    /// <param name="decodedTree">
    /// The decoded tree, one node for each tree node. The first child of a leaf is its context, the leaf number in breadth-first order.
    /// The nodes are in the storage of this instance, so they stay valid until the next call of this method.
    /// </param>
    /// <returns>The number of tokens.</returns>
    /// <exception cref="ImageFormatException">The tree has more nodes than the format allows.</exception>
    public int TokenizeTree(JxlModularEncoderTree tree, Span<uint> values, Span<uint> contexts, out Span<JxlModularTree.Node> decodedTree)
    {
        if (tree.Count > MaxTreeNodeCount)
        {
            throw new ImageFormatException("The JPEG XL modular tree has more nodes than the format allows.");
        }

        // Each node goes into the queue once, so the queue needs no wrap. The head and the tail only increase.
        Span<int> queue = JxlScratchBuffer.Rent(this.allocator, ref this.queueOwner, ref this.queueCapacity, tree.Count);
        decodedTree = JxlScratchBuffer.Rent(this.allocator, ref this.decodedOwner, ref this.decodedCapacity, tree.Count);
        ReadOnlySpan<JxlModularEncoderTree.Node> treeNodes = tree.Nodes;
        int head = 0;
        int tail = 0;
        queue[tail++] = 0;

        int tokenCount = 0;
        int decodedCount = 0;
        int leafCount = 0;
        while (head < tail)
        {
            ref readonly JxlModularEncoderTree.Node node = ref treeNodes[queue[head++]];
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

    /// <inheritdoc/>
    public void Dispose()
    {
        this.samples.Dispose();
        this.sampleCountOwner?.Dispose();
        this.rowOwner?.Dispose();
        this.predictionOwner?.Dispose();
        this.histogramOwner?.Dispose();
        this.extraBitsOwner?.Dispose();
        this.costOwner?.Dispose();
        this.stackOwner?.Dispose();
        this.queueOwner?.Dispose();
        this.decodedOwner?.Dispose();
    }

    /// <summary>
    /// Writes the merge of the trees of a range of runs into reserved nodes.
    /// </summary>
    /// <param name="trees">The tree of each run.</param>
    /// <param name="treeSplits">The first stream ID of each run, then the stream ID after the last run.</param>
    /// <param name="begin">The first run to merge.</param>
    /// <param name="end">The run after the last run to merge.</param>
    /// <param name="nodes">The reserved nodes of the merged tree.</param>
    /// <param name="first">The tree index of <paramref name="nodes"/>[0]. Child indices are tree indices.</param>
    /// <param name="count">The number of written nodes. Each written node adds one.</param>
    private static void MergeTrees(
        ReadOnlySpan<JxlModularEncoderTree> trees,
        ReadOnlySpan<int> treeSplits,
        int begin,
        int end,
        Span<JxlModularEncoderTree.Node> nodes,
        int first,
        ref int count)
    {
        if (end == begin + 1)
        {
            // Append the tree of the run. Its child indices move by the node count before it.
            // Leaf children are not used, so only the splits change.
            int offset = first + count;
            foreach (JxlModularEncoderTree.Node source in trees[begin].Nodes)
            {
                JxlModularEncoderTree.Node node = source;
                if (node.Property >= 0)
                {
                    node.LeftChild += offset;
                    node.RightChild += offset;
                }

                nodes[count++] = node;
            }

            return;
        }

        // The stream IDs from treeSplits[mid] go to the left child, which has the later runs. The left child follows the split.
        int middle = (begin + end) / 2;
        int current = count++;
        nodes[current] = JxlModularEncoderTree.Node.Split(1, treeSplits[middle] - 1, first + count, 0);
        MergeTrees(trees, treeSplits, middle, end, nodes, first, ref count);

        nodes[current].RightChild = first + count;
        MergeTrees(trees, treeSplits, begin, middle, nodes, first, ref count);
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

        // The breadth-first queue adds two entries for each split, so entry k is node k. The queue is then the node range of each
        // node: the cutoffs from begin to end that the node can still split on. A tree of n cutoffs has at most 2n+1 nodes.
        // The first pass finds the split cutoff of each node and the node count. The second pass writes the nodes into storage that
        // grows once.
        const byte noSplit = byte.MaxValue;
        InlineArray128<byte> beginStorage = default;
        InlineArray128<byte> endStorage = default;
        InlineArray128<byte> splitStorage = default;
        Span<byte> begins = beginStorage;
        Span<byte> ends = endStorage;
        Span<byte> splits = splitStorage;
        begins[0] = 0;
        ends[0] = (byte)cutoffs.Length;
        int count = 1;

        for (int node = 0; node < count; node++)
        {
            int begin = begins[node];
            int end = ends[node];
            if (begin + minGap >= end)
            {
                splits[node] = noSplit;
                continue;
            }

            // The upper half goes to the left child, because the left child takes the property values above the split value.
            int split = (begin + end) / 2;
            splits[node] = (byte)split;
            begins[count] = (byte)(split + 1);
            ends[count] = (byte)end;
            begins[count + 1] = (byte)begin;
            ends[count + 1] = (byte)split;
            count += 2;
        }

        // The children of the splits follow in split order from node 1, as the queue added them. The tree is empty, so the node
        // indices are tree indices.
        Span<JxlModularEncoderTree.Node> nodes = tree.Append(count);
        int left = 1;
        for (int node = 0; node < count; node++)
        {
            if (splits[node] == noSplit)
            {
                nodes[node] = JxlModularEncoderTree.Node.Leaf(predictor);
                continue;
            }

            nodes[node] = JxlModularEncoderTree.Node.Split(property, cutoffs[splits[node]] << shift, left, left + 1);
            left += 2;
        }
    }

    /// <summary>
    /// Collects a random tenth of the samples that tree learning uses, and counts the samples of each stream and channel.
    /// The values and the differences to the left value give the quantization thresholds of the sample properties.
    /// </summary>
    /// <param name="channels">The channels of the stream.</param>
    /// <param name="options">The tree options of the stream.</param>
    /// <param name="streamId">The stream ID. It also seeds the random selection.</param>
    /// <param name="groupSampleCounts">The sample count of each stream ID. The stream adds its count.</param>
    /// <param name="channelSampleCounts">The sample count of each channel index. Each channel adds its count.</param>
    /// <param name="channelIds">The scratch list of the selected channels, at least the channel count long.</param>
    /// <param name="pixels">The histograms of the selected pixel values.</param>
    /// <param name="differences">The histograms of the differences to the neighboring pixel.</param>
    private static void CollectPixelSamples(
        ReadOnlySpan<JxlModularChannel> channels,
        in JxlModularTreeOptions options,
        int streamId,
        Span<uint> groupSampleCounts,
        Span<uint> channelSampleCounts,
        Span<int> channelIds,
        JxlModularTreeSamples.PropertyHistogram pixels,
        JxlModularTreeSamples.PropertyHistogram differences)
    {
        if (options.SampleFraction == 0)
        {
            return;
        }

        float fraction = GetCollectionFraction(in options);

        // The ratio of two logarithms does not depend on their base. Thus the shared base-two logarithm can replace the
        // natural logarithm in the geometric distribution.
        float inverseLog = 1F / Numerics.Log2(1F - fraction);

        // Channels of width 1 have no left neighbor and are skipped. The counts use wrapping 32-bit sums.
        int channelIdCount = 0;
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
        }

        if (channelIdCount == 0)
        {
            return;
        }

        ReadOnlySpan<int> selectedIds = channelIds[..channelIdCount];

        // The gaps between selected samples follow a geometric distribution, so each sample is selected with the given fraction.
        // The quantization sample generator adds the stream ID to the second seed word.
        JxlXorShift128Plus random = new((ulong)streamId);
        int index = 0;
        int y = 0;
        ulong x = 0;
        AdvanceSample(channels, selectedIds, NextGeometric(ref random, inverseLog), ref index, ref y, ref x);
        while (index < selectedIds.Length)
        {
            // Several gaps can land in this row. Resolve its span once and keep the same sequence of selected positions.
            int channelIndex = index;
            int rowIndex = y;
            ReadOnlySpan<int> row = channels[selectedIds[channelIndex]].GetRow<int>(rowIndex);
            do
            {
                // The width is at least 2, so column 0 uses column 1 as its neighbor. The difference wraps to 32 bits.
                int column = (int)x;
                int value = row[column];
                pixels.Add(value);
                differences.Add(value - row[column == 0 ? 1 : column - 1]);
                AdvanceSample(channels, selectedIds, NextGeometric(ref random, inverseLog) + 1, ref index, ref y, ref x);
            }
            while (index == channelIndex && y == rowIndex);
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
    /// Adds the selected samples of one channel to the sample set. Each sample has its quantized properties and the residual token of
    /// each predictor.
    /// </summary>
    /// <param name="channels">The channels of the stream. The earlier channels are the references.</param>
    /// <param name="channelIndex">The channel.</param>
    /// <param name="streamId">The stream ID, property 1.</param>
    /// <param name="weightedPredictor">
    /// The weighted predictor with the header of the stream. This method resets it for the channel when the samples read the weighted pass.
    /// </param>
    /// <param name="options">The tree options of the stream.</param>
    /// <param name="samples">The sample set.</param>
    /// <param name="rows">The property rows and the weighted pass that the samples read.</param>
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
        PropertyRows rows,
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
        Span<int> gradientProperties = properties.Slice(JxlModularTreeOptions.GradientProperty * stride, width);
        bool computeAll = (rows & PropertyRows.All) != 0;
        bool computeGradient = !computeAll && (rows & PropertyRows.Gradient) != 0;
        bool computeWeighted = (rows & PropertyRows.Weighted) != 0;
        if (computeWeighted)
        {
            weightedPredictor.Reset(errors, width);
        }

        // A fraction of 0 disables learning. A small channel gives at least 1024 samples. The float and double steps match libjxl.
        double pixelFraction = Math.Min(1F, options.SampleFraction);
        if (pixelFraction > 0)
        {
            pixelFraction = Math.Max(pixelFraction, Math.Min(1.0, 1024.0 / ((long)width * height)));
        }

        // A sample is selected when the high half of the next random value is at most this threshold.
        ulong threshold = (ulong)((ulong.MaxValue >> 32) * pixelFraction);
        JxlXorShift128Plus random = new(0);
        JxlModularTreeSamples.SampleRows sampleRows = samples.PrepareForSamples(
            (long)((pixelFraction * height * width) + 64),
            out Span<int> batchWork,
            out Span<ulong> hashes);

        // The staging rows, the table and the maps stay in place until the next PrepareForSamples call, so the spans are resolved once
        // here. The samples go into the staging rows, and each full batch moves to the sample rows one row at a time.
        Span<byte> stagedBytes = samples.StagedBytes;
        Span<ushort> stagedShorts = samples.StagedShorts;
        Span<uint> table = samples.Table;
        ReadOnlySpan<ushort> staticMappings = samples.StaticMappings;
        ReadOnlySpan<byte> mappings = samples.Mappings;

        // One predictor needs only its own prediction. A predictor set needs all of them, indexed by predictor code.
        bool multiplePredictors = samples.PredictorCount != 1;
        byte singlePredictor = (byte)samples.GetPredictor(0);
        InlineArray16<long> predictionStorage = default;
        Span<long> predictions = predictionStorage;

        // Keep the row state across batch commits. A batch can end mid-row, and the weighted predictor must see each row once.
        ReadOnlySpan<int> row = default;
        ReadOnlySpan<int> topRow = default;
        ReadOnlySpan<int> topTopRow = default;
        int x = 0;
        int y = 0;

        do
        {
            bool batchFull = false;
            while (y < height && !batchFull)
            {
                if (x == 0)
                {
                    row = channel.GetRow<int>(y);

                    // The row work is vectorized in the property operators. The weighted state is serial in x, and it runs for every sample
                    // when the samples read it, because the error property and the next samples need it.
                    if (computeAll)
                    {
                        JxlModularProperties.ComputeRow(row, topRow, topTopRow, y, properties, stride);
                    }
                    else if (computeGradient)
                    {
                        JxlModularProperties.ComputeGradientRow(row, topRow, gradientProperties);
                    }

                    if (referenceCount > 0)
                    {
                        JxlModularProperties.ComputeReferenceRows(channels, channelIndex, y, referenceCount, properties, stride);
                    }

                    if (computeWeighted)
                    {
                        JxlModularProperties.ComputeWeightedRow(ref weightedPredictor, errors, row, topRow, topTopRow, y, errorProperties, weightedPredictions);
                    }
                }

                // The generator advances once per pixel, including rejected candidates. The next batch resumes at the next column.
                while (x < width)
                {
                    int column = x++;
                    if ((random.Next() >> 32) > threshold)
                    {
                        continue;
                    }

                    if (multiplePredictors)
                    {
                        JxlModularProperties.PredictAll(row, topRow, topTopRow, column, weightedPredictions[column], predictions);
                    }
                    else
                    {
                        predictions[singlePredictor] =
                            JxlModularProperties.Predict(singlePredictor, row, topRow, topTopRow, column, weightedPredictions[column]);
                    }

                    batchFull = samples.AddSample(
                        row[column], properties, stride, column, predictions, stagedBytes, stagedShorts, staticMappings, mappings);

                    if (batchFull)
                    {
                        break;
                    }
                }

                if (x == width)
                {
                    topTopRow = topRow;
                    topRow = row;
                    x = 0;
                    y++;
                }
            }

            // Flush the full batch, or the final partial batch. Only now can the number of distinct samples require more storage.
            samples.FlushSamples(sampleRows, stagedBytes, stagedShorts, table, batchWork, hashes);
        }
        while (y < height);

        totalPixels += (long)width * height;
    }

    /// <summary>
    /// Gets the fraction of the samples of one stream that the property quantization collects.
    /// </summary>
    /// <param name="options">The tree options of the stream.</param>
    /// <returns>The fraction, from 0 to 0.99.</returns>
    private static float GetCollectionFraction(in JxlModularTreeOptions options)
    {
        // The selection takes a tenth of the learning fraction. The float and double steps match libjxl.
        return (float)Math.Min(options.SampleFraction * 0.1, 0.99);
    }

    /// <summary>
    /// Gets the next value of a geometric distribution: the number of failed trials before the first success.
    /// </summary>
    /// <param name="random">The generator.</param>
    /// <param name="inverseLog">One divided by the base-two logarithm of one minus the success probability.</param>
    /// <returns>The number of failed trials.</returns>
    private static uint NextGeometric(ref JxlXorShift128Plus random, float inverseLog)
    {
        // The top 23 bits are the mantissa of a float in [1, 2). Minus one, this is a uniform float in [0, 1).
        float uniform = BitConverter.UInt32BitsToSingle((uint)(random.Next() >> 41) | 0x3F800000U) - 1F;
        return (uint)(Numerics.Log2(1F - uniform) * inverseLog);
    }
}
