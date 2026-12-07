// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Compression;
using SixLabors.ImageSharp.Formats.Jxl.Components.ColorConverters;
using SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Modular;

/// <summary>
/// Converts the channels of one modular stream to residual tokens with a global tree.
/// </summary>
/// <remarks>
/// <para>
/// Each token has a value, JxlSignedPacking.PackSigned((value - prediction - offset) / multiplier), and a context, the leaf context ID.
/// A channel selects the first applicable path in this order: weighted-only lookup table, one gradient leaf,
/// gradient-only lookup table, one zero leaf, one leaf with a power-of-two multiplier, the tree without and with
/// the weighted predictor. Every path gives the same tokens as the general tree path.
/// </para>
/// <para>
/// Residual invariant: the caller selects predictors and trees so that value - prediction - offset fits signed 32-bit
/// storage for every sample. The format packs only 32-bit residuals, and the decoder restores 32-bit samples.
/// Under this invariant wrapped int arithmetic gives exact residuals, and the gradient property W+N-NW also fits 32 bits.
/// </para>
/// </remarks>
internal sealed class JxlModularTokenizer : IDisposable
{
    /// <summary>
    /// The half range of property values that a lookup table covers. Tables cover -8192 through 8191.
    /// </summary>
    public const int LookupRange = 512 << 4;

    /// <summary>
    /// The number of entries in a property lookup table.
    /// </summary>
    private const int LookupLength = 2 * LookupRange;

    /// <summary>
    /// The number of integers in one lookup-table construction frame: excluded begin, included end and node index.
    /// </summary>
    private const int LookupFrameLength = 3;

    /// <summary>
    /// The number of contexts of the weighted predictor cost estimate: one more than the number of cutoffs.
    /// </summary>
    private const int WeightedCostContextCount = 34;

    /// <summary>
    /// The number of 4/2/0 tokens of a 32-bit packed residual: the largest token is 16 + (27 * 4) + 3.
    /// </summary>
    private const int WeightedCostTokenCount = 128;

    /// <summary>
    /// The allocator for all scratch buffers.
    /// </summary>
    private readonly MemoryAllocator allocator;

    /// <summary>
    /// The decoder workspace that owns reduced trees, flat trees, interval lookups and weighted error rows.
    /// </summary>
    private readonly JxlModularWorkspace workspace;

    /// <summary>
    /// The property-major rows of the current channel row.
    /// </summary>
    private IMemoryOwner<int>? properties;

    /// <summary>
    /// The weighted predictions of the current channel row.
    /// </summary>
    private IMemoryOwner<long>? weightedPredictions;

    /// <summary>
    /// The context lookup table of a weighted-only or gradient-only tree.
    /// </summary>
    private IMemoryOwner<int>? lookupTable;

    /// <summary>
    /// The pending ranges while the lookup table is built.
    /// </summary>
    private IMemoryOwner<int>? lookupStack;

    /// <summary>
    /// The reduced tree that built the current <see cref="lookupTable"/>.
    /// </summary>
    private IMemoryOwner<JxlModularTree.Node>? lookupNodes;

    /// <summary>
    /// The node count of the tree in <see cref="lookupNodes"/>, or 0 when no table is built from it.
    /// </summary>
    private int lookupNodeCount;

    /// <summary>
    /// The result of the build of the current <see cref="lookupTable"/>: whether the table is complete.
    /// </summary>
    private bool lookupTableComplete;

    /// <summary>
    /// The context histograms of the weighted predictor cost estimate. Each estimate clears the histograms of each channel.
    /// </summary>
    private IMemoryOwner<uint>? weightedCostHistograms;

    /// <summary>
    /// Indicates whether the scratch buffers have been released.
    /// </summary>
    private bool isDisposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="JxlModularTokenizer"/> class without renting unused buffers.
    /// </summary>
    /// <param name="allocator">The encoder's allocator.</param>
    public JxlModularTokenizer(MemoryAllocator allocator)
    {
        this.allocator = allocator;
        this.workspace = new JxlModularWorkspace(allocator);
    }

    /// <summary>
    /// Gets the 33 sorted cutoffs of the weighted error property in the weighted predictor cost estimate.
    /// </summary>
    private static ReadOnlySpan<int> WeightedCostCutoffs =>
    [
        -500, -392, -255, -191, -127, -95, -63, -47, -31, -23, -15, -11, -7, -4, -3, -1, 0,
        1, 3, 5, 7, 11, 15, 23, 31, 47, 63, 95, 127, 191, 255, 392, 500
    ];

    /// <summary>
    /// Counts the tokens of one stream.
    /// </summary>
    /// <param name="channels">The stream's channels.</param>
    /// <param name="maximumChannelSize">The largest coded width and height. The first larger non-metadata channel ends the stream.</param>
    /// <returns>The number of samples in the coded channels, which is the number of tokens.</returns>
    public static long GetTokenCount(ReadOnlySpan<JxlModularChannel> channels, int maximumChannelSize)
    {
        long count = 0;
        foreach (JxlModularChannel channel in channels)
        {
            if (EndsStream(channel, maximumChannelSize))
            {
                break;
            }

            count += (long)channel.Width * channel.Height;
        }

        return count;
    }

    /// <summary>
    /// Removes the decisions on the static properties channel and stream, and records what the remaining tree needs.
    /// </summary>
    /// <param name="source">The breadth-first global tree in decoded form.</param>
    /// <param name="destination">Node storage at least as long as <paramref name="source"/>.</param>
    /// <param name="channel">The value of property 0.</param>
    /// <param name="stream">The value of property 1.</param>
    /// <param name="propertyCount">The property range of the remaining splits, at least 16.</param>
    /// <param name="usesWeighted">Whether a remaining split reads property 15 or a remaining leaf uses predictor 6.</param>
    /// <param name="weightedOnly">Whether all remaining splits read property 15 and all remaining leaves use predictor 6.</param>
    /// <param name="gradientOnly">Whether all remaining splits read property 9 and all remaining leaves use predictor 5.</param>
    /// <returns>The number of nodes in the reduced breadth-first tree. Splits keep adjacent children.</returns>
    /// <remarks>
    /// A split sends values greater than its threshold to its first child. The decoder needs the same reduction for each channel.
    /// </remarks>
    public static int FilterTree(
        ReadOnlySpan<JxlModularTree.Node> source,
        Span<JxlModularTree.Node> destination,
        int channel,
        int stream,
        out int propertyCount,
        out bool usesWeighted,
        out bool weightedOnly,
        out bool gradientOnly)
    {
        // Pending source nodes and completed destination nodes share one breadth-first array. A processed split appends
        // its two source children before it replaces itself with destination indices, so no separate queue is needed.
        // Every source node has one parent, so the reduced tree cannot have more nodes than the source tree.
        destination[0] = source[0];
        int count = 1;
        propertyCount = JxlModularProperties.FirstReferenceProperty;
        usesWeighted = false;
        weightedOnly = true;
        gradientOnly = true;
        for (int i = 0; i < count; i++)
        {
            JxlModularTree.Node node = destination[i];
            while (node.Property == 0 || node.Property == 1)
            {
                int property = node.Property == 0 ? channel : stream;
                node = source[node.FirstChild + (property > node.Value ? 0 : 1)];
            }

            if (node.Property < 0)
            {
                destination[i] = node;
                usesWeighted |= node.Predictor == JxlModularProperties.WeightedPredictor;
                weightedOnly &= node.Predictor == JxlModularProperties.WeightedPredictor;
                gradientOnly &= node.Predictor == JxlModularProperties.GradientPredictor;
            }
            else
            {
                destination[count] = source[node.FirstChild];
                destination[count + 1] = source[node.FirstChild + 1];
                destination[i] = new JxlModularTree.Node(node.Property, node.Value, count, node.Predictor, node.Multiplier);
                count += 2;
                propertyCount = Math.Max(propertyCount, node.Property + 1);
                usesWeighted |= node.Property == JxlModularProperties.WeightedProperty;
                weightedOnly &= node.Property == JxlModularProperties.WeightedProperty;
                gradientOnly &= node.Property == JxlModularProperties.GradientProperty;
            }
        }

        return count;
    }

    /// <summary>
    /// Maps every value from -8192 through 8191 of the single split property of a reduced tree to its leaf context.
    /// </summary>
    /// <param name="nodes">The reduced tree. All splits read the same property.</param>
    /// <param name="table">The 16384-entry table. Entry v + 8192 receives the context of property value v.</param>
    /// <param name="stack">Scratch with three integers for each node.</param>
    /// <returns>
    /// True when every split threshold is from -8193 through 8190 and every leaf has offset zero and multiplier one.
    /// Otherwise the table is incomplete and the caller must walk the tree.
    /// </returns>
    /// <remarks>
    /// Contexts are stored as int, so a global tree with more than 65536 leaves keeps its exact context IDs.
    /// </remarks>
    public static bool TryBuildLookupTable(ReadOnlySpan<JxlModularTree.Node> nodes, Span<int> table, Span<int> stack)
    {
        // Each frame is a value range with an excluded begin and an included end. This matches the tree rule:
        // values greater than a threshold go to the first child, and other values go to the second child.
        stack[0] = -LookupRange - 1;
        stack[1] = LookupRange - 1;
        stack[2] = 0;
        int pending = 1;
        while (pending != 0)
        {
            pending--;
            int frame = pending * LookupFrameLength;
            int begin = stack[frame];
            int end = stack[frame + 1];
            ref readonly JxlModularTree.Node node = ref nodes[stack[frame + 2]];
            if (begin < -LookupRange - 1 || begin >= LookupRange - 1 || end > LookupRange - 1)
            {
                return false;
            }

            if (node.Property < 0)
            {
                // The table holds only contexts, so a leaf must not change the prediction or scale the residual.
                if (node.Value != 0 || node.Multiplier != 1)
                {
                    return false;
                }

                // A valid tree has no empty range. An empty range writes nothing.
                if (end > begin)
                {
                    table[(begin + 1 + LookupRange)..(end + 1 + LookupRange)].Fill(node.FirstChild);
                }

                continue;
            }

            // A depth-first stack holds at most one pending sibling for each level, so it never exceeds the node count.
            int greater = pending * LookupFrameLength;
            stack[greater] = node.Value;
            stack[greater + 1] = end;
            stack[greater + 2] = node.FirstChild;
            stack[greater + 3] = begin;
            stack[greater + 4] = node.Value;
            stack[greater + 5] = node.FirstChild + 1;
            pending += 2;
        }

        return true;
    }

    /// <summary>
    /// Tokenizes every coded channel of one stream.
    /// </summary>
    /// <param name="channels">The stream's channels with signed 32-bit storage.</param>
    /// <param name="streamId">The stream ID, the value of property 1.</param>
    /// <param name="tree">The global tree in decoded form. A leaf stores its context ID in FirstChild.</param>
    /// <param name="weightedPredictor">The weighted predictor parameters of the stream header.</param>
    /// <param name="maximumChannelSize">The largest coded width and height. The first larger non-metadata channel ends the stream.</param>
    /// <param name="values">Receives one packed residual for each sample of each coded channel, in channel and row order.</param>
    /// <param name="contexts">Receives the leaf context of each value.</param>
    /// <returns>The image width of the stream: the largest width of the nonempty coded channels, or 0 when the stream has no tokens.</returns>
    /// <remarks>
    /// <paramref name="values"/> and <paramref name="contexts"/> need <see cref="GetTokenCount"/> entries. Empty channels have no tokens.
    /// </remarks>
    public int Tokenize(
        ReadOnlySpan<JxlModularChannel> channels,
        int streamId,
        ReadOnlySpan<JxlModularTree.Node> tree,
        JxlWeightedPredictor weightedPredictor,
        int maximumChannelSize,
        Span<uint> values,
        Span<uint> contexts)
    {
        // The scratch serves the widest coded channel and the widest property range of the tree, so it is resolved once for the stream
        // instead of once for each channel. A reduced channel tree reads no property past the range of the complete tree.
        int maxWidth = 0;
        foreach (JxlModularChannel channel in channels)
        {
            if (EndsStream(channel, maximumChannelSize))
            {
                break;
            }

            maxWidth = Math.Max(maxWidth, channel.IsEmpty ? 0 : channel.Width);
        }

        if (maxWidth == 0)
        {
            return 0;
        }

        int maxPropertyCount = JxlModularProperties.FirstReferenceProperty;
        foreach (ref readonly JxlModularTree.Node node in tree)
        {
            maxPropertyCount = Math.Max(maxPropertyCount, node.Property + 1);
        }

        // ComputeReferenceRows writes all rows of each reference channel, so the rows end at a whole reference group.
        maxPropertyCount = GetPropertyRowCount(maxPropertyCount);

        // The lookup table has a fixed length, so it is allocated once and keeps its contents between streams.
        Span<JxlModularTree.Node> reduced = this.workspace.PrepareChannelTree(tree.Length);
        Span<int> table = Prepare(ref this.lookupTable, LookupLength, this.allocator);
        Span<int> properties = Prepare(ref this.properties, maxPropertyCount * maxWidth, this.allocator);
        Span<int> errors = this.workspace.PrepareErrors(maxWidth);
        Span<long> predictions = Prepare(ref this.weightedPredictions, maxWidth, this.allocator);

        int imageWidth = 0;
        int position = 0;
        for (int i = 0; i < channels.Length; i++)
        {
            JxlModularChannel channel = channels[i];
            if (EndsStream(channel, maximumChannelSize))
            {
                break;
            }

            // The image width sets the copy distance model of the stream. The decoder takes it from the nonempty coded channels only, so
            // an empty channel, such as a squeeze residual of height 0, must not change it.
            if (channel.IsEmpty)
            {
                continue;
            }

            imageWidth = Math.Max(imageWidth, channel.Width);

            int count = channel.Width * channel.Height;
            this.TokenizeChannel(
                channels,
                i,
                streamId,
                tree,
                weightedPredictor,
                reduced,
                table,
                properties,
                errors,
                predictions,
                values.Slice(position, count),
                contexts.Slice(position, count));

            position += count;
        }

        return imageWidth;
    }

    /// <summary>
    /// Estimates the coded size of a stream image with one weighted predictor preset, as libjxl does to select the preset of a stream.
    /// </summary>
    /// <param name="channels">The channels of the stream image with signed 32-bit storage. Every channel counts, also a large one.</param>
    /// <param name="mode">The weighted predictor preset, from 0 through 4.</param>
    /// <returns>The estimated size in bits, or <see cref="float.MaxValue"/> when a residual does not fit signed 32-bit storage.</returns>
    /// <remarks>
    /// Each sample is predicted with the weighted predictor alone. Its context is the number of the 33 fixed cutoffs that are not below
    /// the weighted error property, so there are 34 contexts. The packed residual is split with the hybrid integer configuration 4/2/0.
    /// The estimate is the Shannon entropy of the context histograms of each channel plus the extra bits of all tokens.
    /// </remarks>
    public float EstimateWeightedCost(ReadOnlySpan<JxlModularChannel> channels, int mode)
    {
        int width = 0;
        foreach (JxlModularChannel channel in channels)
        {
            width = Math.Max(width, channel.Width);
        }

        JxlWeightedPredictor predictor = JxlWeightedPredictor.Create(mode);
        Span<int> errors = this.workspace.PrepareErrors(width);
        Span<int> errorProperties = Prepare(ref this.properties, width, this.allocator);
        Span<long> predictions = Prepare(ref this.weightedPredictions, width, this.allocator);
        Span<uint> histograms = Prepare(ref this.weightedCostHistograms, WeightedCostContextCount * WeightedCostTokenCount, this.allocator);
        ReadOnlySpan<int> cutoffs = WeightedCostCutoffs;
        double entropyBits = 0;
        ulong extraBits = 0;

        foreach (JxlModularChannel channel in channels)
        {
            if (channel.IsEmpty)
            {
                continue;
            }

            histograms.Clear();
            predictor.Reset(errors, channel.Width);
            for (int y = 0; y < channel.Height; y++)
            {
                Span<int> row = channel.GetRow<int>(y);
                JxlModularProperties.ComputeWeightedRow(
                    ref predictor,
                    errors,
                    row,
                    y == 0 ? [] : channel.GetRow<int>(y - 1),
                    y < 2 ? [] : channel.GetRow<int>(y - 2),
                    y,
                    errorProperties,
                    predictions);

                // The weighted state is serial in x, so the predictions come first. The bins are then computed in SIMD lanes;
                // each histogram increment is a scatter to a data-dependent address, so the increments stay scalar.
                long rowExtraBits = GetWeightedCostBins(row, predictions, errorProperties);
                if (rowExtraBits < 0)
                {
                    return float.MaxValue;
                }

                extraBits += (ulong)rowExtraBits;
                foreach (int bin in errorProperties[..row.Length])
                {
                    histograms[bin]++;
                }
            }

            // The entropy of each context histogram is total * log2(total) minus the sum of count * log2(count).
            for (int context = 0; context < WeightedCostContextCount; context++)
            {
                ReadOnlySpan<uint> histogram = histograms.Slice(context * WeightedCostTokenCount, WeightedCostTokenCount);
                uint total = 0;
                double entropy = 0;
                foreach (uint count in histogram)
                {
                    total += count;
                    entropy -= EntropyEstimates.FastSLog2(count);
                }

                entropyBits += entropy + EntropyEstimates.FastSLog2(total);
            }
        }

        return (float)(entropyBits + extraBits);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (this.isDisposed)
        {
            return;
        }

        this.weightedCostHistograms?.Dispose();
        this.lookupNodes?.Dispose();
        this.lookupStack?.Dispose();
        this.lookupTable?.Dispose();
        this.weightedPredictions?.Dispose();
        this.properties?.Dispose();
        this.workspace.Dispose();
        this.isDisposed = true;
    }

    /// <summary>
    /// Gets a value indicating whether a channel ends the coded part of a stream.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <param name="maximumChannelSize">The largest coded width and height.</param>
    /// <returns>True for a non-metadata channel wider or taller than the limit. Group streams code that channel.</returns>
    private static bool EndsStream(JxlModularChannel channel, int maximumChannelSize)
        => !channel.IsMetadata && (channel.Width > maximumChannelSize || channel.Height > maximumChannelSize);

    /// <summary>
    /// Gets the number of property rows for a tree that reads the properties below a count.
    /// </summary>
    /// <remarks>
    /// A reference channel has <see cref="JxlModularProperties.PropertiesPerReference"/> rows, and
    /// <see cref="JxlModularProperties.ComputeReferenceRows"/> writes all of them. So the row count goes up to the end of the last
    /// reference channel that the tree reads.
    /// </remarks>
    /// <param name="propertyCount">The largest property that the tree reads plus one, at least the first reference property.</param>
    /// <returns>The number of property rows.</returns>
    private static int GetPropertyRowCount(int propertyCount)
    {
        int referenceCount = (propertyCount - JxlModularProperties.FirstReferenceProperty + JxlModularProperties.PropertiesPerReference - 1)
            / JxlModularProperties.PropertiesPerReference;

        return JxlModularProperties.FirstReferenceProperty + (referenceCount * JxlModularProperties.PropertiesPerReference);
    }

    /// <summary>
    /// Replaces the weighted error properties of one row with the histogram bins of the weighted predictor cost estimate.
    /// </summary>
    /// <param name="row">The channel row.</param>
    /// <param name="predictions">The weighted predictions of the row.</param>
    /// <param name="properties">The weighted error property of each column. Each value is replaced by its bin.</param>
    /// <returns>The extra bits of the row's tokens, or -1 when a residual does not fit signed 32-bit storage.</returns>
    /// <remarks>
    /// The bin is context * 128 + token. The context is the number of the 33 cutoffs that are not below the property.
    /// The token is the hybrid integer 4/2/0 token of the packed residual value - prediction.
    /// </remarks>
    private static long GetWeightedCostBins(ReadOnlySpan<int> row, ReadOnlySpan<long> predictions, Span<int> properties)
    {
        int width = row.Length;
        ReadOnlySpan<int> cutoffs = WeightedCostCutoffs;
        ref int input = ref MemoryMarshal.GetReference(row);
        ref long predicted = ref MemoryMarshal.GetReference(predictions[..width]);
        ref int bins = ref MemoryMarshal.GetReference(properties[..width]);
        long extraBits = 0;
        int x = 0;

        // Each lane owns one column. Two long vectors narrow to one int vector of the same columns; narrowing keeps the low
        // 32 bits, as the scalar cast does. The int subtraction wraps, and a lane overflows when value and prediction have
        // different signs and the residual sign differs from the value sign. Each cutoff that is not below the property
        // gives an all-ones compare lane, so subtracting the masks counts the cutoffs. Each lane stores its bin over its own
        // property after the load, so no lane reads a value that another lane stores. One token has at most 32 extra bits,
        // so the per-lane uint totals of one row do not overflow.
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<int> overflow = Vector512<int>.Zero;
            Vector512<uint> bitTotal = Vector512<uint>.Zero;
            nuint count = width.Vector512Count<int>();
            for (nuint block = 0; block < count; block++, x += Vector512<int>.Count)
            {
                nuint offset = (nuint)x;
                Vector512<int> value = Vector512.LoadUnsafe(ref input, offset);
                Vector512<int> prediction = Vector512.Narrow(
                    Vector512.LoadUnsafe(ref predicted, offset), Vector512.LoadUnsafe(ref predicted, offset + (nuint)Vector512<long>.Count));

                Vector512<int> residual = value - prediction;
                overflow |= (value ^ prediction) & (value ^ residual);

                Vector512<int> property = Vector512.LoadUnsafe(ref bins, offset);
                Vector512<int> context = Vector512<int>.Zero;
                for (int i = 0; i < cutoffs.Length; i++)
                {
                    context -= Vector512.GreaterThanOrEqual(Vector512.Create(cutoffs[i]), property);
                }

                JxlHybridUint.Encode420(JxlSignedPacking.PackSigned(residual), out Vector512<uint> token, out Vector512<uint> bitCount, out _);
                bitTotal += bitCount;
                ((context * WeightedCostTokenCount) + token.AsInt32()).StoreUnsafe(ref bins, offset);
            }

            if (Vector512.ExtractMostSignificantBits(overflow) != 0)
            {
                return -1;
            }

            extraBits += Vector512.Sum(bitTotal);
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<int> overflow = Vector256<int>.Zero;
            Vector256<uint> bitTotal = Vector256<uint>.Zero;
            nuint count = (width - x).Vector256Count<int>();
            for (nuint block = 0; block < count; block++, x += Vector256<int>.Count)
            {
                nuint offset = (nuint)x;
                Vector256<int> value = Vector256.LoadUnsafe(ref input, offset);
                Vector256<int> prediction = Vector256.Narrow(
                    Vector256.LoadUnsafe(ref predicted, offset), Vector256.LoadUnsafe(ref predicted, offset + (nuint)Vector256<long>.Count));

                Vector256<int> residual = value - prediction;
                overflow |= (value ^ prediction) & (value ^ residual);

                Vector256<int> property = Vector256.LoadUnsafe(ref bins, offset);
                Vector256<int> context = Vector256<int>.Zero;
                for (int i = 0; i < cutoffs.Length; i++)
                {
                    context -= Vector256.GreaterThanOrEqual(Vector256.Create(cutoffs[i]), property);
                }

                JxlHybridUint.Encode420(JxlSignedPacking.PackSigned(residual), out Vector256<uint> token, out Vector256<uint> bitCount, out _);
                bitTotal += bitCount;
                ((context * WeightedCostTokenCount) + token.AsInt32()).StoreUnsafe(ref bins, offset);
            }

            if (Vector256.ExtractMostSignificantBits(overflow) != 0)
            {
                return -1;
            }

            extraBits += Vector256.Sum(bitTotal);
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<int> overflow = Vector128<int>.Zero;
            Vector128<uint> bitTotal = Vector128<uint>.Zero;
            nuint count = (width - x).Vector128Count<int>();
            for (nuint block = 0; block < count; block++, x += Vector128<int>.Count)
            {
                nuint offset = (nuint)x;
                Vector128<int> value = Vector128.LoadUnsafe(ref input, offset);
                Vector128<int> prediction = Vector128.Narrow(
                    Vector128.LoadUnsafe(ref predicted, offset), Vector128.LoadUnsafe(ref predicted, offset + (nuint)Vector128<long>.Count));

                Vector128<int> residual = value - prediction;
                overflow |= (value ^ prediction) & (value ^ residual);

                Vector128<int> property = Vector128.LoadUnsafe(ref bins, offset);
                Vector128<int> context = Vector128<int>.Zero;
                for (int i = 0; i < cutoffs.Length; i++)
                {
                    context -= Vector128.GreaterThanOrEqual(Vector128.Create(cutoffs[i]), property);
                }

                JxlHybridUint.Encode420(JxlSignedPacking.PackSigned(residual), out Vector128<uint> token, out Vector128<uint> bitCount, out _);
                bitTotal += bitCount;
                ((context * WeightedCostTokenCount) + token.AsInt32()).StoreUnsafe(ref bins, offset);
            }

            if (Vector128.ExtractMostSignificantBits(overflow) != 0)
            {
                return -1;
            }

            extraBits += Vector128.Sum(bitTotal);
        }

        for (; x < width; x++)
        {
            long residual = (long)row[x] - (int)predictions[x];
            if (residual != (int)residual)
            {
                return -1;
            }

            // The cutoffs are sorted, so the count is the number of cutoffs after the last cutoff below the property.
            int property = properties[x];
            int context = 0;
            for (int i = cutoffs.Length - 1; i >= 0 && cutoffs[i] >= property; i--)
            {
                context++;
            }

            JxlHybridUint.Encode420(JxlSignedPacking.PackSigned((int)residual), out uint token, out int bitCount, out _);
            properties[x] = (context * WeightedCostTokenCount) + (int)token;
            extraBits += bitCount;
        }

        return extraBits;
    }

    /// <summary>
    /// Packs value - weighted prediction for every column of one row.
    /// </summary>
    /// <param name="row">The channel row.</param>
    /// <param name="predictions">The weighted predictions of the row.</param>
    /// <param name="values">One zigzag residual for each column.</param>
    private static void PackWeightedResiduals(ReadOnlySpan<int> row, ReadOnlySpan<long> predictions, Span<uint> values)
    {
        int width = row.Length;
        ref int input = ref MemoryMarshal.GetReference(row);
        ref long predicted = ref MemoryMarshal.GetReference(predictions[..width]);
        ref uint output = ref MemoryMarshal.GetReference(values[..width]);
        int x = 0;

        // Two long vectors narrow to one int vector of the same columns. Narrowing keeps the low 32 bits.
        // By the residual invariant the wrapped int difference is the exact residual.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = width.Vector512Count<int>();
            for (nuint block = 0; block < count; block++, x += Vector512<int>.Count)
            {
                nuint offset = (nuint)x;
                Vector512<int> prediction = Vector512.Narrow(
                    Vector512.LoadUnsafe(ref predicted, offset), Vector512.LoadUnsafe(ref predicted, offset + (nuint)Vector512<long>.Count));

                Vector512<int> residual = Vector512.LoadUnsafe(ref input, offset) - prediction;
                JxlSignedPacking.PackSigned(residual).StoreUnsafe(ref output, offset);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (width - x).Vector256Count<int>();
            for (nuint block = 0; block < count; block++, x += Vector256<int>.Count)
            {
                nuint offset = (nuint)x;
                Vector256<int> prediction = Vector256.Narrow(
                    Vector256.LoadUnsafe(ref predicted, offset), Vector256.LoadUnsafe(ref predicted, offset + (nuint)Vector256<long>.Count));

                Vector256<int> residual = Vector256.LoadUnsafe(ref input, offset) - prediction;
                JxlSignedPacking.PackSigned(residual).StoreUnsafe(ref output, offset);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint count = (width - x).Vector128Count<int>();
            for (nuint block = 0; block < count; block++, x += Vector128<int>.Count)
            {
                nuint offset = (nuint)x;
                Vector128<int> prediction = Vector128.Narrow(
                    Vector128.LoadUnsafe(ref predicted, offset), Vector128.LoadUnsafe(ref predicted, offset + (nuint)Vector128<long>.Count));

                Vector128<int> residual = Vector128.LoadUnsafe(ref input, offset) - prediction;
                JxlSignedPacking.PackSigned(residual).StoreUnsafe(ref output, offset);
            }
        }

        for (; x < width; x++)
        {
            int residual = (int)(row[x] - predictions[x]);
            values[x] = JxlSignedPacking.PackSigned(residual);
        }
    }

    /// <summary>
    /// Grows one scratch allocation when the current one is too small.
    /// </summary>
    /// <typeparam name="T">The unmanaged element type.</typeparam>
    /// <param name="owner">The retained allocation.</param>
    /// <param name="length">The required length.</param>
    /// <param name="allocator">The allocator for a larger replacement.</param>
    /// <returns>The exact requested span. The contents are not cleared.</returns>
    private static Span<T> Prepare<T>(ref IMemoryOwner<T>? owner, int length, MemoryAllocator allocator)
        where T : unmanaged
    {
        if (owner is null || owner.Memory.Length < length)
        {
            // Allocate first, so a failed rent leaves the old owner disposable.
            IMemoryOwner<T> replacement = allocator.Allocate<T>(length);
            owner?.Dispose();
            owner = replacement;
        }

        return owner.Memory.Span[..length];
    }

    /// <summary>
    /// Tokenizes one nonempty channel with the first applicable path.
    /// </summary>
    /// <param name="channels">The stream's channels.</param>
    /// <param name="channelIndex">The channel, also the value of property 0.</param>
    /// <param name="streamId">The value of property 1.</param>
    /// <param name="tree">The global tree.</param>
    /// <param name="weightedPredictor">The weighted predictor parameters.</param>
    /// <param name="reduced">Scratch for the reduced tree, at least as long as <paramref name="tree"/>.</param>
    /// <param name="table">The lookup table, <see cref="LookupLength"/> entries. It keeps its contents between channels.</param>
    /// <param name="properties">Scratch for the property rows: the property range of the tree times the channel width.</param>
    /// <param name="errors">Scratch for the weighted error rows of the channel width.</param>
    /// <param name="predictions">Scratch for the weighted predictions of one row.</param>
    /// <param name="values">One value for each sample of the channel.</param>
    /// <param name="contexts">One context for each sample of the channel.</param>
    private void TokenizeChannel(
        ReadOnlySpan<JxlModularChannel> channels,
        int channelIndex,
        int streamId,
        ReadOnlySpan<JxlModularTree.Node> tree,
        JxlWeightedPredictor weightedPredictor,
        Span<JxlModularTree.Node> reduced,
        Span<int> table,
        Span<int> properties,
        Span<int> errors,
        Span<long> predictions,
        Span<uint> values,
        Span<uint> contexts)
    {
        JxlModularChannel channel = channels[channelIndex];
        int nodeCount = FilterTree(
            tree, reduced, channelIndex, streamId, out int propertyCount, out bool usesWeighted, out bool weightedOnly, out bool gradientOnly);

        ReadOnlySpan<JxlModularTree.Node> nodes = reduced[..nodeCount];

        // A tree with one property and contexts only maps property values directly to contexts.
        // Weighted-only and gradient-only trees cannot both apply, because their leaves use different predictors.
        if (weightedOnly || gradientOnly)
        {
            // The table depends only on the reduced tree. The channels of a stream, and the same channels of other streams, often
            // reduce to the same tree, so an equal tree keeps the table and its build result instead of filling 16384 entries again.
            bool sameTree = nodeCount == this.lookupNodeCount;
            if (sameTree)
            {
                ReadOnlySpan<JxlModularTree.Node> built = this.lookupNodes!.Memory.Span[..nodeCount];
                for (int i = 0; i < nodeCount && sameTree; i++)
                {
                    ref readonly JxlModularTree.Node a = ref nodes[i];
                    ref readonly JxlModularTree.Node b = ref built[i];
                    sameTree = a.Property == b.Property && a.Value == b.Value && a.FirstChild == b.FirstChild
                        && a.Predictor == b.Predictor && a.Multiplier == b.Multiplier;
                }
            }

            if (!sameTree)
            {
                // Clear the cache first, so a failed allocation cannot leave a cache entry for a changed table.
                this.lookupNodeCount = 0;
                Span<int> stack = Prepare(ref this.lookupStack, LookupFrameLength * nodeCount, this.allocator);
                this.lookupTableComplete = TryBuildLookupTable(nodes, table, stack);
                nodes.CopyTo(Prepare(ref this.lookupNodes, nodeCount, this.allocator));
                this.lookupNodeCount = nodeCount;
            }

            if (!this.lookupTableComplete)
            {
                weightedOnly = false;
                gradientOnly = false;
            }
        }

        ref readonly JxlModularTree.Node leaf = ref nodes[0];
        bool singleLeaf = nodes.Length == 1;
        bool plainLeaf = singleLeaf && leaf.Value == 0 && leaf.Multiplier == 1;

        if (weightedOnly)
        {
            TokenizeWeightedLookup(channel, weightedPredictor, table, properties, errors, predictions, values, contexts);
            return;
        }

        int width = channel.Width;
        if (plainLeaf && leaf.Predictor == JxlModularProperties.GradientPredictor)
        {
            for (int y = 0; y < channel.Height; y++)
            {
                JxlModularPredictor.PackGradientResiduals(0, channel.GetRow<int>(y), y == 0 ? [] : channel.GetRow<int>(y - 1), values.Slice(y * width, width));
            }

            contexts.Fill((uint)leaf.FirstChild);
            return;
        }

        if (gradientOnly)
        {
            TokenizeGradientLookup(channel, table, properties, values, contexts);
            return;
        }

        if (plainLeaf && leaf.Predictor == JxlModularProperties.ZeroPredictor)
        {
            // The zero predictor codes the raw signed carriers, also float bit patterns, in zigzag order without a subtraction.
            for (int y = 0; y < channel.Height; y++)
            {
                JxlSampleConverter.Encode<int, uint, JxlSignedPacking.PackOperator, EmptyState>(
                    channel.GetRow<int>(y),
                    values.Slice(y * width, width),
                    default);
            }

            contexts.Fill((uint)leaf.FirstChild);
            return;
        }

        if (singleLeaf && leaf.Predictor != JxlModularProperties.WeightedPredictor && leaf.Value == 0 && BitOperations.IsPow2(leaf.Multiplier))
        {
            // A power-of-two multiplier divides the residual exactly, so an arithmetic shift replaces the division.
            int shift = BitOperations.Log2(leaf.Multiplier);
            for (int y = 0; y < channel.Height; y++)
            {
                JxlModularProperties.PackResiduals(
                    leaf.Predictor,
                    shift,
                    channel.GetRow<int>(y),
                    y == 0 ? [] : channel.GetRow<int>(y - 1),
                    y < 2 ? [] : channel.GetRow<int>(y - 2),
                    values.Slice(y * width, width));
            }

            contexts.Fill((uint)leaf.FirstChild);
            return;
        }

        // The general paths select one leaf representation per channel, as the decoder does.
        // The property rows use the channel width as stride. A tree that reads one row of a reference channel gets all rows of that
        // reference channel, because ComputeReferenceRows writes all of them.
        properties = properties[..(GetPropertyRowCount(propertyCount) * width)];
        if (singleLeaf)
        {
            TokenizeTree<JxlModularTree.SingleLeafTreeOperator>(
                channels, channelIndex, nodes, [], default, propertyCount, usesWeighted, weightedPredictor, properties, errors, predictions, values, contexts);

            return;
        }

        JxlModularTree.Lookup lookup = JxlModularTree.PrepareLookup(nodes, (long)width * channel.Height, this.workspace);
        if (!lookup.IsEmpty)
        {
            TokenizeTree<JxlModularTree.IntervalTreeOperator>(
                channels, channelIndex, nodes, [], lookup, propertyCount, usesWeighted, weightedPredictor, properties, errors, predictions, values, contexts);

            return;
        }

        ReadOnlySpan<JxlModularTree.FlatNode> flatNodes = JxlModularTree.PrepareFlatTree(nodes, this.workspace);
        TokenizeTree<JxlModularTree.FlatTreeOperator>(
            channels,
            channelIndex,
            nodes,
            flatNodes,
            default,
            propertyCount,
            usesWeighted,
            weightedPredictor,
            properties,
            errors,
            predictions,
            values,
            contexts);
    }

    /// <summary>
    /// Tokenizes a weighted-only channel whose contexts come from a property 15 lookup table.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <param name="weightedPredictor">The weighted predictor parameters.</param>
    /// <param name="table">The context of each property 15 value.</param>
    /// <param name="properties">Scratch for one property row of the channel width.</param>
    /// <param name="errors">Scratch for the weighted error rows of the channel width.</param>
    /// <param name="predictions">Scratch for the weighted predictions of one row.</param>
    /// <param name="values">One value for each sample.</param>
    /// <param name="contexts">One context for each sample.</param>
    private static void TokenizeWeightedLookup(
        JxlModularChannel channel,
        JxlWeightedPredictor weightedPredictor,
        ReadOnlySpan<int> table,
        Span<int> properties,
        Span<int> errors,
        Span<long> predictions,
        Span<uint> values,
        Span<uint> contexts)
    {
        int width = channel.Width;
        Span<int> propertyRow = properties[..width];
        weightedPredictor.Reset(errors, width);
        PropertyLookupOperator lookup = new(table);

        // The weighted state is serial in x. The table read and the residuals of the completed row are vector passes.
        for (int y = 0; y < channel.Height; y++)
        {
            Span<int> row = channel.GetRow<int>(y);
            JxlModularProperties.ComputeWeightedRow(
                ref weightedPredictor,
                errors,
                row,
                y == 0 ? [] : channel.GetRow<int>(y - 1),
                y < 2 ? [] : channel.GetRow<int>(y - 2),
                y,
                propertyRow,
                predictions);

            JxlSampleConverter.Encode<int, uint, PropertyLookupOperator, PropertyLookupOperator>(propertyRow, contexts.Slice(y * width, width), in lookup);
            PackWeightedResiduals(row, predictions, values.Slice(y * width, width));
        }
    }

    /// <summary>
    /// Tokenizes a gradient-only channel whose contexts come from a property 9 lookup table.
    /// </summary>
    /// <param name="channel">The channel.</param>
    /// <param name="table">The context of each property 9 value.</param>
    /// <param name="properties">Scratch for one property row of the channel width.</param>
    /// <param name="values">One value for each sample.</param>
    /// <param name="contexts">One context for each sample.</param>
    private static void TokenizeGradientLookup(
        JxlModularChannel channel,
        ReadOnlySpan<int> table,
        Span<int> properties,
        Span<uint> values,
        Span<uint> contexts)
    {
        int width = channel.Width;
        Span<int> propertyRow = properties[..width];
        PropertyLookupOperator lookup = new(table);

        // Every leaf predicts the clamped gradient without an offset or multiplier. Only the context changes with property 9.
        // By the residual invariant property 9 fits 32 bits, so the wrapped property equals the wide property.
        for (int y = 0; y < channel.Height; y++)
        {
            Span<int> row = channel.GetRow<int>(y);
            ReadOnlySpan<int> topRow = y == 0 ? [] : channel.GetRow<int>(y - 1);
            JxlModularPredictor.PackGradientResiduals(0, row, topRow, values.Slice(y * width, width));
            JxlModularProperties.ComputeGradientRow(row, topRow, propertyRow);
            JxlSampleConverter.Encode<int, uint, PropertyLookupOperator, PropertyLookupOperator>(propertyRow, contexts.Slice(y * width, width), in lookup);
        }
    }

    /// <summary>
    /// Tokenizes one channel with a general tree walk.
    /// </summary>
    /// <typeparam name="TTreeOperator">The leaf representation selected for this channel.</typeparam>
    /// <param name="channels">The stream's channels.</param>
    /// <param name="channelIndex">The channel.</param>
    /// <param name="nodes">The reduced tree.</param>
    /// <param name="flatNodes">The flat tree, or empty for other representations.</param>
    /// <param name="lookup">The interval lookup, or empty for other representations.</param>
    /// <param name="propertyCount">The property range of the reduced tree.</param>
    /// <param name="usesWeighted">Whether the reduced tree reads property 15 or predictor 6.</param>
    /// <param name="weightedPredictor">The weighted predictor parameters.</param>
    /// <param name="properties">The property rows, <paramref name="propertyCount"/> rows of the channel width.</param>
    /// <param name="errors">Scratch for the weighted error rows of the channel width.</param>
    /// <param name="predictions">Scratch for the weighted predictions of one row.</param>
    /// <param name="values">One value for each sample.</param>
    /// <param name="contexts">One context for each sample.</param>
    private static void TokenizeTree<TTreeOperator>(
        ReadOnlySpan<JxlModularChannel> channels,
        int channelIndex,
        ReadOnlySpan<JxlModularTree.Node> nodes,
        ReadOnlySpan<JxlModularTree.FlatNode> flatNodes,
        in JxlModularTree.Lookup lookup,
        int propertyCount,
        bool usesWeighted,
        JxlWeightedPredictor weightedPredictor,
        Span<int> properties,
        Span<int> errors,
        Span<long> predictions,
        Span<uint> values,
        Span<uint> contexts)
        where TTreeOperator : struct, JxlModularTree.ITreeOperator
    {
        JxlModularChannel channel = channels[channelIndex];
        int width = channel.Width;
        int referenceCount = (GetPropertyRowCount(propertyCount) - JxlModularProperties.FirstReferenceProperty) / JxlModularProperties.PropertiesPerReference;

        // Row 15 of the property rows also holds the weighted error property of a single weighted leaf.
        if (usesWeighted)
        {
            weightedPredictor.Reset(errors, width);
        }

        // Find the properties that the splits read, and test whether every leaf has the same predictor, offset zero and
        // multiplier one. Then the residual does not depend on the leaf, and only the context needs the tree walk.
        InlineArray4<ulong> seenStorage = default;
        Span<ulong> seen = seenStorage;
        int sharedPredictor = -1;
        bool sharedLeaf = true;
        foreach (ref readonly JxlModularTree.Node node in nodes)
        {
            if (node.Property >= 0)
            {
                seen[node.Property >> 6] |= 1UL << (node.Property & 63);
            }
            else
            {
                sharedLeaf &= node.Value == 0 && node.Multiplier == 1 && (sharedPredictor < 0 || node.Predictor == sharedPredictor);
                sharedPredictor = node.Predictor;
            }
        }

        // Copy only the properties that the splits read. The leaf selectors read them at their format indices.
        // The reduced tree has no split on properties 0 and 1. Properties 2 through 14 come from one row pass. When property 9
        // is the only one of them, the gradient row pass alone fills it with the same values.
        InlineArray256<byte> usedStorage = default;
        Span<byte> used = usedStorage;
        int usedCount = 0;
        bool computeAll = false;
        bool computeGradient = false;
        for (int word = 0; word < seen.Length; word++)
        {
            for (ulong bits = seen[word]; bits != 0; bits &= bits - 1)
            {
                int property = (word << 6) + BitOperations.TrailingZeroCount(bits);
                used[usedCount++] = (byte)property;
                computeGradient |= property == JxlModularProperties.GradientProperty;
                computeAll |= property < JxlModularProperties.WeightedProperty && property != JxlModularProperties.GradientProperty;
            }
        }

        InlineArray256<int> sampleProperties = default;
        for (int y = 0; y < channel.Height; y++)
        {
            Span<int> row = channel.GetRow<int>(y);
            ReadOnlySpan<int> topRow = y == 0 ? [] : channel.GetRow<int>(y - 1);
            ReadOnlySpan<int> topTopRow = y < 2 ? [] : channel.GetRow<int>(y - 2);

            // All properties except 15 are vector row operations. Property 15 and the weighted prediction are serial.
            if (TTreeOperator.UsesProperties)
            {
                if (computeAll)
                {
                    JxlModularProperties.ComputeRow(row, topRow, topTopRow, y, properties, width);
                }
                else if (computeGradient)
                {
                    JxlModularProperties.ComputeGradientRow(row, topRow, properties.Slice(JxlModularProperties.GradientProperty * width, width));
                }

                if (referenceCount != 0)
                {
                    JxlModularProperties.ComputeReferenceRows(channels, channelIndex, y, referenceCount, properties, width);
                }
            }

            if (usesWeighted)
            {
                JxlModularProperties.ComputeWeightedRow(
                    ref weightedPredictor,
                    errors,
                    row,
                    topRow,
                    topTopRow,
                    y,
                    properties.Slice(JxlModularProperties.WeightedProperty * width, width),
                    predictions);
            }

            Span<uint> valueRow = values.Slice(y * width, width);
            Span<uint> contextRow = contexts.Slice(y * width, width);
            if (sharedLeaf)
            {
                // The shared row packers give the low 32 bits of value - prediction, as the per-sample cast below does.
                if (sharedPredictor == JxlModularProperties.WeightedPredictor)
                {
                    PackWeightedResiduals(row, predictions, valueRow);
                }
                else
                {
                    JxlModularProperties.PackResiduals((byte)sharedPredictor, 0, row, topRow, topTopRow, valueRow);
                }

                // A single leaf gives the same context to every sample, so the row needs no tree walk.
                if (nodes.Length == 1)
                {
                    contextRow.Fill((uint)nodes[0].FirstChild);
                    continue;
                }

                for (int x = 0; x < width; x++)
                {
                    for (int i = 0; i < usedCount; i++)
                    {
                        int property = used[i];
                        sampleProperties[property] = properties[(property * width) + x];
                    }

                    contextRow[x] = (uint)TTreeOperator.SelectLeaf(nodes, flatNodes, in lookup, ref sampleProperties).FirstChild;
                }

                continue;
            }

            for (int x = 0; x < width; x++)
            {
                for (int i = 0; i < usedCount; i++)
                {
                    int property = used[i];
                    sampleProperties[property] = properties[(property * width) + x];
                }

                ref readonly JxlModularTree.Node leaf = ref TTreeOperator.SelectLeaf(nodes, flatNodes, in lookup, ref sampleProperties);
                long weighted = usesWeighted ? predictions[x] : 0;
                long difference = row[x] - (JxlModularProperties.Predict(leaf.Predictor, row, topRow, topTopRow, x, weighted) + leaf.Value);

                // The multiplier divides the residual of a valid leaf. Long division truncates toward zero, like the format.
                // Most leaves have multiplier one, and a division by one returns the dividend, so the division is skipped for them.
                int residual = leaf.Multiplier == 1 ? (int)difference : (int)(difference / leaf.Multiplier);
                valueRow[x] = JxlSignedPacking.PackSigned(residual);
                contextRow[x] = (uint)leaf.FirstChild;
            }
        }
    }

    /// <summary>
    /// Reads the context of a property value from a lookup table.
    /// </summary>
    /// <remarks>
    /// Each lane clamps one property to -8192..8191 and adds 8192, so every gather index is inside the table. All thresholds lie
    /// inside the table range, so a clamped value selects the same leaf as the original value. Each lane gives the scalar result.
    /// </remarks>
    private readonly ref struct PropertyLookupOperator : JxlSampleConverter.IConversionOperator<int, uint, PropertyLookupOperator>
    {
        /// <summary>
        /// The <see cref="LookupLength"/>-entry table from <see cref="TryBuildLookupTable"/>.
        /// </summary>
        private readonly ReadOnlySpan<int> table;

        /// <summary>
        /// Initializes a new instance of the <see cref="PropertyLookupOperator"/> struct.
        /// </summary>
        /// <param name="table">The table from <see cref="TryBuildLookupTable"/>, at least <see cref="LookupLength"/> entries long.</param>
        public PropertyLookupOperator(ReadOnlySpan<int> table) => this.table = table[..LookupLength];

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint Invoke(int value, in PropertyLookupOperator state)
            => (uint)state.table[Math.Clamp(value, -LookupRange, LookupRange - 1) + LookupRange];

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<uint> Invoke(Vector128<int> value, in PropertyLookupOperator state)
        {
            Vector128<int> index = Vector128.Clamp(value, Vector128.Create(-LookupRange), Vector128.Create(LookupRange - 1)) + Vector128.Create(LookupRange);
            return Vector128_.Gather(ref MemoryMarshal.GetReference(state.table), index).AsUInt32();
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<uint> Invoke(Vector256<int> value, in PropertyLookupOperator state)
        {
            Vector256<int> index = Vector256.Clamp(value, Vector256.Create(-LookupRange), Vector256.Create(LookupRange - 1)) + Vector256.Create(LookupRange);
            return Vector256_.Gather(ref MemoryMarshal.GetReference(state.table), index).AsUInt32();
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<uint> Invoke(Vector512<int> value, in PropertyLookupOperator state)
        {
            Vector512<int> index = Vector512.Clamp(value, Vector512.Create(-LookupRange), Vector512.Create(LookupRange - 1)) + Vector512.Create(LookupRange);
            return Vector512_.Gather(ref MemoryMarshal.GetReference(state.table), index).AsUInt32();
        }
    }
}
