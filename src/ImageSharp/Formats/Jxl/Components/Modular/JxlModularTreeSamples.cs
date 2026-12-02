// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Numerics.Tensors;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Modular;

/// <summary>
/// The samples of modular tree learning: for each distinct sample, the residual token of each predictor, the quantized properties
/// and the number of equal samples.
/// </summary>
/// <remarks>
/// The storage is structure-of-arrays in two pooled buffers, as libjxl stores it. The byte buffer holds the token row of each predictor,
/// then the bit count row of each predictor, then the row of each property that is not static. The 16-bit buffer holds the row of each
/// static property, then the count row. All rows have the same stride, the sample capacity. The split search reads one row at a time,
/// so each of its loops reads memory in order. Adding a sample reads each buffer once.
/// Equal samples merge into one sample with a count. A two-choice hash table finds the equal samples while samples are added.
/// </remarks>
internal sealed class JxlModularTreeSamples : IDisposable
{
    /// <summary>
    /// The largest absolute property value that quantization separates. Larger values share the quantized value of this limit.
    /// </summary>
    public const int PropertyRange = 511;

    /// <summary>
    /// The number of property values in a quantization map: -511 to 511.
    /// </summary>
    private const int MappingLength = (2 * PropertyRange) + 1;

    /// <summary>
    /// The range of the sample histograms of the property quantization.
    /// </summary>
    private const int SampleRange = 512;

    /// <summary>
    /// The hash table entry that holds no sample.
    /// </summary>
    private const uint UnusedEntry = uint.MaxValue;

    /// <summary>
    /// The multiplier of the first hash.
    /// </summary>
    private const ulong FirstHashConstant = 0x1e35a7bd;

    /// <summary>
    /// The multiplier of the second hash.
    /// </summary>
    private const ulong SecondHashConstant = 0x1e35a7bd1e35a7bd;

    /// <summary>
    /// The thresholds of the weighted predictor error property for fewer than 32 property values.
    /// </summary>
    private static readonly int[] WeightedThresholds15 = [-127, -63, -31, -15, -7, -3, -1, 0, 1, 3, 7, 15, 31, 63, 127];

    /// <summary>
    /// The thresholds of the weighted predictor error property for 32 to 63 property values.
    /// </summary>
    private static readonly int[] WeightedThresholds29 =
    [
        -255, -191, -127, -95, -63, -47, -31, -23, -15, -11, -7, -5, -3, -1, 0, 1, 3, 5, 7, 11, 15, 23, 31, 47, 63, 95, 127, 191, 255
    ];

    /// <summary>
    /// The thresholds of the weighted predictor error property for 64 or more property values.
    /// </summary>
    private static readonly int[] WeightedThresholds55 =
    [
        -255, -223, -191, -159, -127, -111, -95, -79, -63, -55, -47, -39, -31, -27, -23, -19, -15, -13, -11, -9, -7, -6, -5, -4, -3, -2,
        -1, 0, 1, 2, 3, 4, 5, 6, 7, 9, 11, 13, 15, 19, 23, 27, 31, 39, 47, 55, 63, 79, 95, 111, 127, 159, 191, 223, 255
    ];

    /// <summary>
    /// The hybrid integer configuration of the residual tokens: split exponent 4, 1 leading bit and 2 trailing bits in the token.
    /// </summary>
    private static readonly JxlHybridUint ResidualConfiguration = new(4, 1, 2);

    /// <summary>
    /// The allocator of all sample storage.
    /// </summary>
    private readonly MemoryAllocator allocator;

    /// <summary>
    /// The predictors, in the order of the token rows.
    /// </summary>
    private InlineArray16<JxlModularTreePredictor> predictors;

    /// <summary>
    /// The properties, in the order of the property rows. The static properties come first.
    /// </summary>
    private InlineArray64<int> properties;

    /// <summary>
    /// The number of thresholds of each property.
    /// </summary>
    private InlineArray64<int> thresholdCounts;

    /// <summary>
    /// The row stride of the sample storage, the number of samples that it holds.
    /// </summary>
    private int capacity;

    /// <summary>
    /// The row stride of the threshold storage.
    /// </summary>
    private int thresholdStride;

    /// <summary>
    /// The byte rows: the residual token row of each predictor, then the extra bit count row of each predictor, then the quantized
    /// row of each property that is not static.
    /// </summary>
    private IMemoryOwner<byte>? byteRowOwner;

    /// <summary>
    /// The 16-bit rows: the quantized row of each static property, then the row of the number of equal samples of each distinct sample.
    /// </summary>
    private IMemoryOwner<ushort>? shortRowOwner;

    /// <summary>
    /// The hash table of the sample deduplication. Its length is a power of two.
    /// </summary>
    private IMemoryOwner<uint>? tableOwner;

    /// <summary>
    /// The number of entries of the hash table.
    /// </summary>
    private int tableLength;

    /// <summary>
    /// The thresholds of each property in ascending order, one row for each property. A quantized value is the number of thresholds
    /// below the property value.
    /// </summary>
    private IMemoryOwner<int>? thresholdOwner;

    /// <summary>
    /// The quantized value of each static property value from -511 to 511, one map for each static property.
    /// </summary>
    private IMemoryOwner<ushort>? staticMappingOwner;

    /// <summary>
    /// The quantized value of each other property value from -511 to 511, one map for each property.
    /// </summary>
    private IMemoryOwner<byte>? mappingOwner;

    /// <summary>
    /// Initializes a new instance of the <see cref="JxlModularTreeSamples"/> class with no samples.
    /// </summary>
    /// <param name="allocator">The allocator of all sample storage.</param>
    public JxlModularTreeSamples(MemoryAllocator allocator) => this.allocator = allocator;

    /// <summary>
    /// Gets the number of predictors.
    /// </summary>
    public int PredictorCount { get; private set; }

    /// <summary>
    /// Gets the number of properties.
    /// </summary>
    public int PropertyCount { get; private set; }

    /// <summary>
    /// Gets the number of static properties. They are the first properties.
    /// </summary>
    public int StaticPropertyCount { get; private set; }

    /// <summary>
    /// Gets the number of distinct samples.
    /// </summary>
    public int DistinctSampleCount { get; private set; }

    /// <summary>
    /// Gets the number of added samples, with the equal samples.
    /// </summary>
    public long SampleCount { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the samples have at least one sample.
    /// </summary>
    public bool HasSamples => this.PredictorCount > 0 && this.DistinctSampleCount > 0;

    /// <summary>
    /// Gets the number of equal samples of each distinct sample.
    /// </summary>
    public Span<ushort> Counts
        => this.shortRowOwner is null ? [] : this.shortRowOwner.Memory.Span.Slice(this.StaticPropertyCount * this.capacity, this.DistinctSampleCount);

    /// <summary>
    /// Gets the number of byte rows: a token row and a bit count row for each predictor, and a row for each property that is not static.
    /// </summary>
    private int ByteRowCount => (2 * this.PredictorCount) + this.PropertyCount - this.StaticPropertyCount;

    /// <summary>
    /// Sets the predictors of the token rows. Call this before adding samples.
    /// </summary>
    /// <param name="predictor">The predictor or the predictor set.</param>
    /// <param name="treeMode">The restriction on the tree.</param>
    /// <exception cref="ImageFormatException">The tree mode excludes the weighted predictor and the predictor is weighted.</exception>
    public void SetPredictor(JxlModularTreePredictor predictor, JxlModularTreeMode treeMode)
    {
        if (treeMode == JxlModularTreeMode.WeightedOnly)
        {
            this.predictors[0] = JxlModularTreePredictor.Weighted;
            this.PredictorCount = 1;
            return;
        }

        if (treeMode == JxlModularTreeMode.NoWeighted && predictor == JxlModularTreePredictor.Weighted)
        {
            throw new ImageFormatException("The JPEG XL modular tree mode excludes the weighted predictor.");
        }

        int count;
        if (predictor == JxlModularTreePredictor.Variable)
        {
            // All 14 leaf predictors. The weighted and the gradient predictors swap to the first two places, so the first predictor,
            // the root predictor of the tree, is the weighted predictor.
            for (int i = 0; i < 14; i++)
            {
                this.predictors[i] = (JxlModularTreePredictor)i;
            }

            (this.predictors[0], this.predictors[6]) = (this.predictors[6], this.predictors[0]);
            (this.predictors[1], this.predictors[5]) = (this.predictors[5], this.predictors[1]);
            count = 14;
        }
        else if (predictor == JxlModularTreePredictor.Best)
        {
            this.predictors[0] = JxlModularTreePredictor.Weighted;
            this.predictors[1] = JxlModularTreePredictor.Gradient;
            count = 2;
        }
        else
        {
            this.predictors[0] = predictor;
            count = 1;
        }

        if (treeMode == JxlModularTreeMode.NoWeighted)
        {
            // Remove the weighted predictor and keep the order of the others.
            int kept = 0;
            for (int i = 0; i < count; i++)
            {
                if (this.predictors[i] != JxlModularTreePredictor.Weighted)
                {
                    this.predictors[kept++] = this.predictors[i];
                }
            }

            count = kept;
        }

        this.PredictorCount = count;
    }

    /// <summary>
    /// Sets the properties of the property rows. Call this before adding samples.
    /// </summary>
    /// <param name="splitProperties">The split properties, fewer than 64. The static properties 0 and 1 come first when present.</param>
    /// <param name="treeMode">The restriction on the tree.</param>
    /// <exception cref="ImageFormatException">The tree mode leaves no property.</exception>
    public void SetProperties(ReadOnlySpan<int> splitProperties, JxlModularTreeMode treeMode)
    {
        int count = 0;
        if (treeMode == JxlModularTreeMode.WeightedOnly)
        {
            this.properties[count++] = JxlModularTreeOptions.WeightedProperty;
        }
        else if (treeMode == JxlModularTreeMode.GradientOnly)
        {
            this.properties[count++] = JxlModularTreeOptions.GradientProperty;
        }
        else
        {
            foreach (int property in splitProperties)
            {
                if (treeMode != JxlModularTreeMode.NoWeighted || property != JxlModularTreeOptions.WeightedProperty)
                {
                    this.properties[count++] = property;
                }
            }
        }

        if (count == 0)
        {
            throw new ImageFormatException("The JPEG XL modular tree has no split property.");
        }

        // The static properties are the first properties, each at the index of its property number.
        int staticCount = 0;
        for (int i = 0; i < count; i++)
        {
            staticCount += this.properties[i] < JxlModularTreeOptions.StaticPropertyCount ? 1 : 0;
        }

        this.PropertyCount = count;
        this.StaticPropertyCount = staticCount;
    }

    /// <summary>
    /// Gets the predictor of a token row.
    /// </summary>
    /// <param name="index">The token row.</param>
    /// <returns>The predictor.</returns>
    public JxlModularTreePredictor GetPredictor(int index) => this.predictors[index];

    /// <summary>
    /// Gets the token row of a predictor.
    /// </summary>
    /// <param name="predictor">A predictor of the samples.</param>
    /// <returns>The token row.</returns>
    public int GetPredictorIndex(JxlModularTreePredictor predictor)
    {
        int index = 0;
        while (this.predictors[index] != predictor)
        {
            index++;
        }

        return index;
    }

    /// <summary>
    /// Gets the property of a property row.
    /// </summary>
    /// <param name="index">The property row.</param>
    /// <returns>The property.</returns>
    public int GetProperty(int index) => this.properties[index];

    /// <summary>
    /// Gets the number of quantized values of a property: the number of its thresholds plus one.
    /// </summary>
    /// <param name="index">The property row.</param>
    /// <returns>The number of quantized values.</returns>
    public int GetPropertyValueCount(int index) => this.thresholdCounts[index] + 1;

    /// <summary>
    /// Gets the property value of a quantized value: its threshold. A property value greater than the threshold has a greater quantized
    /// value.
    /// </summary>
    /// <param name="index">The property row.</param>
    /// <param name="quantized">The quantized value, less than the number of thresholds.</param>
    /// <returns>The property value.</returns>
    public int UnquantizeProperty(int index, int quantized) => this.thresholdOwner!.Memory.Span[(index * this.thresholdStride) + quantized];

    /// <summary>
    /// Gets the residual tokens of one predictor.
    /// </summary>
    /// <param name="predictorIndex">The token row.</param>
    /// <returns>The token of each distinct sample.</returns>
    public Span<byte> GetTokens(int predictorIndex) => this.byteRowOwner!.Memory.Span.Slice(predictorIndex * this.capacity, this.DistinctSampleCount);

    /// <summary>
    /// Gets the extra bit counts of the residual tokens of one predictor.
    /// </summary>
    /// <param name="predictorIndex">The token row.</param>
    /// <returns>The extra bit count of each distinct sample.</returns>
    public Span<byte> GetBitCounts(int predictorIndex)
        => this.byteRowOwner!.Memory.Span.Slice((this.PredictorCount + predictorIndex) * this.capacity, this.DistinctSampleCount);

    /// <summary>
    /// Gets the quantized values of one static property.
    /// </summary>
    /// <param name="index">The property row, less than <see cref="StaticPropertyCount"/>.</param>
    /// <returns>The quantized value of each distinct sample.</returns>
    public Span<ushort> GetStaticProperties(int index) => this.shortRowOwner!.Memory.Span.Slice(index * this.capacity, this.DistinctSampleCount);

    /// <summary>
    /// Gets the quantized values of one property that is not static.
    /// </summary>
    /// <param name="index">The property row less the number of static properties.</param>
    /// <returns>The quantized value of each distinct sample.</returns>
    public Span<byte> GetProperties(int index)
        => this.byteRowOwner!.Memory.Span.Slice(((2 * this.PredictorCount) + index) * this.capacity, this.DistinctSampleCount);

    /// <summary>
    /// Gets the quantized value of a static property value.
    /// </summary>
    /// <param name="index">The property row, less than <see cref="StaticPropertyCount"/>.</param>
    /// <param name="value">The property value.</param>
    /// <returns>The quantized value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int QuantizeStaticProperty(int index, int value)
        => this.staticMappingOwner!.Memory.Span[(index * MappingLength) + Math.Clamp(value, -PropertyRange, PropertyRange) + PropertyRange];

    /// <summary>
    /// Reserves storage for more samples and resizes the deduplication table. Call this before the samples of each channel.
    /// </summary>
    /// <param name="extraSampleCount">The expected number of samples to add.</param>
    public void PrepareForSamples(long extraSampleCount)
    {
        long required = this.DistinctSampleCount + extraSampleCount;
        if (required > this.capacity)
        {
            // Grow by at least half the capacity, so many small channels do not copy the rows each time.
            this.Grow((int)Math.Max(required, this.capacity + (this.capacity / 2)));
        }

        // The table has at least 1.5 entries for each possible distinct sample.
        ulong tableSize = (ulong)required * 3 / 2;
        int logSize = BitOperations.Log2(tableSize) + (BitOperations.IsPow2(tableSize) ? 0 : 1);
        this.InitTable(logSize);
    }

    /// <summary>
    /// Adds one sample: the residual token of each predictor and the quantized properties. A sample equal to an earlier sample only
    /// increments the count of the earlier sample.
    /// </summary>
    /// <param name="pixel">The sample value.</param>
    /// <param name="rowProperties">
    /// The property-major rows of the sample row, as <see cref="JxlModularProperties"/> computes them: property p of column x is at
    /// <c>rowProperties[(p * stride) + x]</c>.
    /// </param>
    /// <param name="stride">The distance between two property rows.</param>
    /// <param name="column">The column of the sample.</param>
    /// <param name="predictions">The prediction of each leaf predictor, indexed by predictor code.</param>
    public void AddSample(int pixel, ReadOnlySpan<int> rowProperties, int stride, int column, ReadOnlySpan<long> predictions)
    {
        int index = this.DistinctSampleCount;
        if (index == this.capacity)
        {
            // The sampling is random, so a channel can give more samples than PrepareForSamples reserved.
            this.Grow(this.capacity + Math.Max(this.capacity / 2, 64));
        }

        // The residual of each predictor in its token row order. The residual is the 32-bit difference, as libjxl stores it.
        // Lanes past the predictor count hold zero and are not stored.
        int predictorCount = this.PredictorCount;
        InlineArray16<int> residuals = default;
        for (int i = 0; i < predictorCount; i++)
        {
            residuals[i] = (int)(pixel - predictions[(int)this.predictors[i]]);
        }

        InlineArray16<uint> tokens = default;
        InlineArray16<uint> bitCounts = default;
        EncodeResiduals(residuals, tokens, bitCounts, predictorCount);

        // The token rows come first, then the bit count rows, then the rows of the properties that are not static.
        int capacity = this.capacity;
        Span<byte> byteRows = this.byteRowOwner!.Memory.Span;
        Span<ushort> shortRows = this.shortRowOwner!.Memory.Span;
        for (int i = 0, offset = index; i < predictorCount; i++, offset += capacity)
        {
            byteRows[offset] = (byte)tokens[i];
            byteRows[offset + (predictorCount * capacity)] = (byte)bitCounts[i];
        }

        // The static properties use their own property numbers, which are also their row indices. Each property value is a map read.
        // Only the sampled columns need it, so the loops gather one column.
        int staticCount = this.StaticPropertyCount;
        ReadOnlySpan<ushort> staticMappings = this.staticMappingOwner!.Memory.Span;
        for (int i = 0, offset = index, map = PropertyRange; i < staticCount; i++, offset += capacity, map += MappingLength)
        {
            shortRows[offset] = staticMappings[map + Math.Clamp(rowProperties[(i * stride) + column], -PropertyRange, PropertyRange)];
        }

        ReadOnlySpan<byte> mappings = this.mappingOwner!.Memory.Span;
        int propertyOffset = (2 * predictorCount * capacity) + index;
        for (int i = staticCount, offset = propertyOffset, map = PropertyRange; i < this.PropertyCount; i++, offset += capacity, map += MappingLength)
        {
            byteRows[offset] = mappings[map + Math.Clamp(rowProperties[(this.properties[i] * stride) + column], -PropertyRange, PropertyRange)];
        }

        shortRows[(staticCount * capacity) + index] = 1;
        this.SampleCount++;
        if (!this.AddToTableAndMerge(index, byteRows, shortRows))
        {
            this.DistinctSampleCount++;
        }
    }

    /// <summary>
    /// Releases the deduplication table after the last sample.
    /// </summary>
    public void AllSamplesDone()
    {
        this.tableOwner?.Dispose();
        this.tableOwner = null;
        this.tableLength = 0;
    }

    /// <summary>
    /// Swaps two samples in all rows. Does nothing when both indices are equal.
    /// </summary>
    /// <param name="a">The first sample.</param>
    /// <param name="b">The second sample.</param>
    public void Swap(int a, int b)
    {
        if (a == b)
        {
            return;
        }

        // The count row is the last 16-bit row, so the 16-bit loop swaps the counts too.
        Span<byte> byteRows = this.byteRowOwner!.Memory.Span;
        for (int i = 0, offset = 0; i < this.ByteRowCount; i++, offset += this.capacity)
        {
            (byteRows[offset + a], byteRows[offset + b]) = (byteRows[offset + b], byteRows[offset + a]);
        }

        Span<ushort> shortRows = this.shortRowOwner!.Memory.Span;
        for (int i = 0, offset = 0; i <= this.StaticPropertyCount; i++, offset += this.capacity)
        {
            (shortRows[offset + a], shortRows[offset + b]) = (shortRows[offset + b], shortRows[offset + a]);
        }
    }

    /// <summary>
    /// Chooses the thresholds of each property and builds the maps from property values to quantized values. Call this before adding
    /// samples.
    /// </summary>
    /// <remarks>
    /// The channel and stream ID thresholds are the edges of the multiplier boxes, or else quantiles of the sample counts. The row and
    /// column thresholds are evenly spaced. The sample and difference properties use quantiles of the collected samples. The weighted
    /// predictor error property uses fixed thresholds.
    /// </remarks>
    /// <param name="range">The static property box of all samples.</param>
    /// <param name="multiplierInfo">The multiplier boxes.</param>
    /// <param name="groupSampleCounts">The number of samples of each stream ID.</param>
    /// <param name="channelSampleCounts">The number of samples of each channel.</param>
    /// <param name="pixelSamples">The collected sample values. The method makes them absolute.</param>
    /// <param name="differenceSamples">The collected differences to the left sample. The method makes them absolute.</param>
    /// <param name="maxPropertyValues">The largest number of quantized values of one property, at most 256.</param>
    public void PreQuantizeProperties(
        JxlModularPropertyRange range,
        ReadOnlySpan<JxlModularMultiplierInfo> multiplierInfo,
        ReadOnlySpan<uint> groupSampleCounts,
        ReadOnlySpan<uint> channelSampleCounts,
        Span<int> pixelSamples,
        Span<int> differenceSamples,
        int maxPropertyValues)
    {
        // A threshold row holds the largest of: the quantile thresholds (fewer than maxPropertyValues), the 55 fixed weighted predictor
        // thresholds, and the multiplier box edges (two for each box and static property).
        this.thresholdStride = Math.Max(Math.Max(maxPropertyValues, WeightedThresholds55.Length), 2 * multiplierInfo.Length);
        this.thresholdOwner?.Dispose();
        this.thresholdOwner = this.allocator.Allocate<int>(this.PropertyCount * this.thresholdStride);
        Span<int> thresholds = this.thresholdOwner.Memory.Span;

        // The multiplier box edges that are not edges of the complete range force the channel and stream ID thresholds.
        using IMemoryOwner<int> edgeOwner = this.allocator.Allocate<int>(Math.Max(4 * multiplierInfo.Length, 1));
        Span<int> channelEdges = edgeOwner.Memory.Span[..(2 * multiplierInfo.Length)];
        Span<int> groupEdges = edgeOwner.Memory.Span.Slice(2 * multiplierInfo.Length, 2 * multiplierInfo.Length);
        int channelEdgeCount = 0;
        int groupEdgeCount = 0;
        foreach (ref readonly JxlModularMultiplierInfo info in multiplierInfo)
        {
            JxlModularPropertyRange box = info.Range;
            if (box.ChannelBegin != range.ChannelBegin)
            {
                channelEdges[channelEdgeCount++] = (int)box.ChannelBegin - 1;
            }

            if (box.ChannelEnd != range.ChannelEnd)
            {
                channelEdges[channelEdgeCount++] = (int)box.ChannelEnd - 1;
            }

            if (box.StreamBegin != range.StreamBegin)
            {
                groupEdges[groupEdgeCount++] = (int)box.StreamBegin - 1;
            }

            if (box.StreamEnd != range.StreamEnd)
            {
                groupEdges[groupEdgeCount++] = (int)box.StreamEnd - 1;
            }
        }

        channelEdgeCount = SortUnique(channelEdges[..channelEdgeCount]);
        groupEdgeCount = SortUnique(groupEdges[..groupEdgeCount]);

        // The sample thresholds are computed once on first use. The absolute thresholds first compute the signed thresholds, then make
        // the samples absolute in place. An empty threshold list is computed again on its next use.
        using IMemoryOwner<int> sampleThresholdOwner = this.allocator.Allocate<int>(4 * this.thresholdStride);
        Span<int> pixelThresholds = sampleThresholdOwner.Memory.Span[..this.thresholdStride];
        Span<int> absolutePixelThresholds = sampleThresholdOwner.Memory.Span.Slice(this.thresholdStride, this.thresholdStride);
        Span<int> differenceThresholds = sampleThresholdOwner.Memory.Span.Slice(2 * this.thresholdStride, this.thresholdStride);
        Span<int> absoluteDifferenceThresholds = sampleThresholdOwner.Memory.Span.Slice(3 * this.thresholdStride, this.thresholdStride);

        // The sample histogram covers the clamped sample values -512 to 512. Each quantile computation clears and reuses it.
        using IMemoryOwner<uint> histogramOwner = this.allocator.Allocate<uint>((2 * SampleRange) + 1);
        Span<uint> histogram = histogramOwner.Memory.Span;
        int pixelCount = 0;
        int absolutePixelCount = 0;
        int differenceCount = 0;
        int absoluteDifferenceCount = 0;

        int dynamicCount = this.PropertyCount - this.StaticPropertyCount;
        this.staticMappingOwner?.Dispose();
        this.mappingOwner?.Dispose();
        this.staticMappingOwner = this.allocator.Allocate<ushort>(Math.Max(this.StaticPropertyCount, 1) * MappingLength);
        this.mappingOwner = this.allocator.Allocate<byte>(Math.Max(dynamicCount, 1) * MappingLength);

        for (int i = 0; i < this.PropertyCount; i++)
        {
            int property = this.properties[i];
            Span<int> row = thresholds.Slice(i * this.thresholdStride, this.thresholdStride);
            int count;

            // A reference property row has 4 properties: the absolute value, the value, the absolute and the signed gradient residual.
            int referenceKind = property >= JxlModularTreeOptions.NonReferencePropertyCount
                ? (property - JxlModularTreeOptions.NonReferencePropertyCount) % JxlModularTreeOptions.ReferencePropertyCount
                : -1;

            if (property == 0)
            {
                count = channelEdgeCount > 0
                    ? CopyThresholds(channelEdges[..channelEdgeCount], row)
                    : QuantizeHistogram(channelSampleCounts, maxPropertyValues, row);
            }
            else if (property == 1)
            {
                count = groupEdgeCount > 0
                    ? CopyThresholds(groupEdges[..groupEdgeCount], row)
                    : QuantizeHistogram(groupSampleCounts, maxPropertyValues, row);
            }
            else if (property is 2 or 3)
            {
                // Evenly spaced thresholds over the coordinates 0 to 255.
                count = maxPropertyValues - 1;
                for (int j = 0; j < count; j++)
                {
                    row[j] = ((j + 1) * 256 / maxPropertyValues) - 1;
                }
            }
            else if (property is 6 or 7 or 8 || referenceKind == 1)
            {
                if (pixelCount == 0)
                {
                    pixelCount = QuantizeSamples(pixelSamples, maxPropertyValues, histogram, pixelThresholds);
                }

                count = CopyThresholds(pixelThresholds[..pixelCount], row);
            }
            else if (property is 4 or 5 || referenceKind == 0)
            {
                if (absolutePixelCount == 0)
                {
                    if (pixelCount == 0)
                    {
                        pixelCount = QuantizeSamples(pixelSamples, maxPropertyValues, histogram, pixelThresholds);
                    }

                    Absolute(pixelSamples);
                    absolutePixelCount = QuantizeSamples(pixelSamples, maxPropertyValues, histogram, absolutePixelThresholds);
                }

                count = CopyThresholds(absolutePixelThresholds[..absolutePixelCount], row);
            }
            else if (referenceKind == 2)
            {
                if (absoluteDifferenceCount == 0)
                {
                    if (differenceCount == 0)
                    {
                        differenceCount = QuantizeSamples(differenceSamples, maxPropertyValues, histogram, differenceThresholds);
                    }

                    Absolute(differenceSamples);
                    absoluteDifferenceCount = QuantizeSamples(differenceSamples, maxPropertyValues, histogram, absoluteDifferenceThresholds);
                }

                count = CopyThresholds(absoluteDifferenceThresholds[..absoluteDifferenceCount], row);
            }
            else if (property == JxlModularTreeOptions.WeightedProperty)
            {
                int[] weighted = maxPropertyValues < 32 ? WeightedThresholds15 : maxPropertyValues < 64 ? WeightedThresholds29 : WeightedThresholds55;
                count = CopyThresholds(weighted, row);
            }
            else
            {
                if (differenceCount == 0)
                {
                    differenceCount = QuantizeSamples(differenceSamples, maxPropertyValues, histogram, differenceThresholds);
                }

                count = CopyThresholds(differenceThresholds[..differenceCount], row);
            }

            this.thresholdCounts[i] = count;
            if (i < this.StaticPropertyCount)
            {
                BuildMap(row[..count], this.staticMappingOwner.Memory.Span.Slice(i * MappingLength, MappingLength));
            }
            else
            {
                BuildMap(row[..count], this.mappingOwner.Memory.Span.Slice((i - this.StaticPropertyCount) * MappingLength, MappingLength));
            }
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        this.byteRowOwner?.Dispose();
        this.shortRowOwner?.Dispose();
        this.tableOwner?.Dispose();
        this.thresholdOwner?.Dispose();
        this.staticMappingOwner?.Dispose();
        this.mappingOwner?.Dispose();
        this.byteRowOwner = null;
        this.shortRowOwner = null;
        this.tableOwner = null;
        this.thresholdOwner = null;
        this.staticMappingOwner = null;
        this.mappingOwner = null;
    }

    /// <summary>
    /// Splits the residuals of the predictors into tokens and extra bit counts with the 4/1/2 hybrid integer configuration.
    /// </summary>
    /// <param name="residuals">The signed residuals, one lane for each predictor, 16 lanes.</param>
    /// <param name="tokens">The tokens, one lane for each predictor, 16 lanes.</param>
    /// <param name="bitCounts">The extra bit counts, one lane for each predictor, 16 lanes.</param>
    /// <param name="predictorCount">The number of predictors, from 1 to 14. The lanes after it are not used.</param>
    private static void EncodeResiduals(ReadOnlySpan<int> residuals, Span<uint> tokens, Span<uint> bitCounts, int predictorCount)
    {
        ref int residual = ref MemoryMarshal.GetReference(residuals);
        ref uint token = ref MemoryMarshal.GetReference(tokens);
        ref uint bitCount = ref MemoryMarshal.GetReference(bitCounts);
        nuint count = (nuint)predictorCount;

        // Each lane holds the residual of one predictor. The zigzag mapping (r << 1) ^ (r >> 31) packs the signed residual, then the
        // hybrid integer split gives the token and the extra bit count of each lane. Only the blocks that hold a predictor run. All 16
        // lanes are in the inline arrays, so a partial last block needs no tail. Each lane gives the same result as the scalar path.
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<int> value = Vector512.LoadUnsafe(ref residual);
            ResidualConfiguration.Encode(JxlSignedPacking.PackSigned(value), out Vector512<uint> tokenVector, out Vector512<uint> bitVector, out _);
            tokenVector.StoreUnsafe(ref token);
            bitVector.StoreUnsafe(ref bitCount);
            return;
        }

        if (Vector256.IsHardwareAccelerated)
        {
            for (nuint i = 0; i < count; i += (nuint)Vector256<int>.Count)
            {
                Vector256<int> value = Vector256.LoadUnsafe(ref residual, i);
                ResidualConfiguration.Encode(JxlSignedPacking.PackSigned(value), out Vector256<uint> tokenVector, out Vector256<uint> bitVector, out _);
                tokenVector.StoreUnsafe(ref token, i);
                bitVector.StoreUnsafe(ref bitCount, i);
            }

            return;
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (nuint i = 0; i < count; i += (nuint)Vector128<int>.Count)
            {
                Vector128<int> value = Vector128.LoadUnsafe(ref residual, i);
                ResidualConfiguration.Encode(JxlSignedPacking.PackSigned(value), out Vector128<uint> tokenVector, out Vector128<uint> bitVector, out _);
                tokenVector.StoreUnsafe(ref token, i);
                bitVector.StoreUnsafe(ref bitCount, i);
            }

            return;
        }

        for (int i = 0; i < predictorCount; i++)
        {
            int value = residuals[i];
            ResidualConfiguration.Encode(JxlSignedPacking.PackSigned(value), out tokens[i], out int bits, out _);
            bitCounts[i] = (uint)bits;
        }
    }

    /// <summary>
    /// Sorts values in ascending order and removes the repeated values.
    /// </summary>
    /// <param name="values">The values.</param>
    /// <returns>The number of unique values, at the start of the span.</returns>
    private static int SortUnique(Span<int> values)
    {
        if (values.IsEmpty)
        {
            return 0;
        }

        values.Sort();
        int count = 1;
        for (int i = 1; i < values.Length; i++)
        {
            if (values[i] != values[count - 1])
            {
                values[count++] = values[i];
            }
        }

        return count;
    }

    /// <summary>
    /// Copies a threshold list into a threshold row.
    /// </summary>
    /// <param name="source">The thresholds.</param>
    /// <param name="destination">The threshold row.</param>
    /// <returns>The number of thresholds.</returns>
    private static int CopyThresholds(ReadOnlySpan<int> source, Span<int> destination)
    {
        source.CopyTo(destination);
        return source.Length;
    }

    /// <summary>
    /// Makes each value absolute in place. The absolute value of <see cref="int.MinValue"/> stays <see cref="int.MinValue"/>.
    /// </summary>
    /// <param name="values">The values.</param>
    private static void Absolute(Span<int> values)
    {
        ref int value = ref MemoryMarshal.GetReference(values);
        int i = 0;

        // Each lane holds one value. The vector absolute value wraps int.MinValue to itself, as the two's complement negation does.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = values.Length.Vector512Count<int>();
            for (nuint block = 0; block < count; block++, i += Vector512<int>.Count)
            {
                Vector512.Abs(Vector512.LoadUnsafe(ref value, (nuint)i)).StoreUnsafe(ref value, (nuint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (values.Length - i).Vector256Count<int>();
            for (nuint block = 0; block < count; block++, i += Vector256<int>.Count)
            {
                Vector256.Abs(Vector256.LoadUnsafe(ref value, (nuint)i)).StoreUnsafe(ref value, (nuint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint count = (values.Length - i).Vector128Count<int>();
            for (nuint block = 0; block < count; block++, i += Vector128<int>.Count)
            {
                Vector128.Abs(Vector128.LoadUnsafe(ref value, (nuint)i)).StoreUnsafe(ref value, (nuint)i);
            }
        }

        for (; i < values.Length; i++)
        {
            values[i] = Numerics.Abs(values[i]);
        }
    }

    /// <summary>
    /// Chooses thresholds that split a histogram into chunks of about equal counts: the quantiles of the histogram.
    /// </summary>
    /// <param name="histogram">The count of each value.</param>
    /// <param name="chunkCount">The number of chunks.</param>
    /// <param name="thresholds">The thresholds, at least <paramref name="chunkCount"/> long.</param>
    /// <returns>The number of thresholds, less than <paramref name="chunkCount"/>.</returns>
    private static int QuantizeHistogram(ReadOnlySpan<uint> histogram, int chunkCount, Span<int> thresholds)
    {
        if (histogram.IsEmpty || chunkCount == 0)
        {
            return 0;
        }

        ulong sum = 0;
        foreach (uint count in histogram)
        {
            sum += count;
        }

        if (sum == 0)
        {
            return 0;
        }

        // A value is a threshold when the cumulative count passes the next chunk boundary. A run of empty chunks gives one threshold.
        int thresholdCount = 0;
        ulong cumulative = 0;
        ulong threshold = 1;
        ulong chunks = (ulong)chunkCount;
        for (int i = 0; i < histogram.Length; i++)
        {
            cumulative += histogram[i];
            if (cumulative * chunks >= threshold * sum)
            {
                thresholds[thresholdCount++] = i;
                while (cumulative * chunks >= threshold * sum)
                {
                    threshold++;
                }
            }
        }

        // The last value collects the rest of the histogram, so it is not a threshold.
        return thresholdCount - 1;
    }

    /// <summary>
    /// Chooses quantile thresholds of a set of sample values from -512 to 512.
    /// </summary>
    /// <param name="samples">The sample values.</param>
    /// <param name="chunkCount">The number of chunks.</param>
    /// <param name="histogram">The scratch histogram, 1025 entries. The method clears it.</param>
    /// <param name="thresholds">The thresholds, at least <paramref name="chunkCount"/> long.</param>
    /// <returns>The number of thresholds.</returns>
    private static int QuantizeSamples(ReadOnlySpan<int> samples, int chunkCount, Span<uint> histogram, Span<int> thresholds)
    {
        if (samples.IsEmpty)
        {
            return 0;
        }

        // The histogram starts at the clamped minimum, so the clamped values index it directly.
        int minimum = Math.Clamp(TensorPrimitives.Min(samples), -SampleRange, SampleRange);
        histogram.Clear();
        foreach (int sample in samples)
        {
            histogram[Math.Clamp(sample, -SampleRange, SampleRange) - minimum]++;
        }

        int count = QuantizeHistogram(histogram, chunkCount, thresholds);
        for (int i = 0; i < count; i++)
        {
            thresholds[i] += minimum;
        }

        return count;
    }

    /// <summary>
    /// Builds the map from the property values -511 to 511 to the quantized values: the number of thresholds below each value.
    /// </summary>
    /// <remarks>
    /// The tree splits on property greater than threshold, so the values that are not greater than a threshold share a quantized value.
    /// </remarks>
    /// <typeparam name="T">The quantized value type.</typeparam>
    /// <param name="thresholds">The thresholds in ascending order.</param>
    /// <param name="map">The map, 1023 entries.</param>
    private static void BuildMap<T>(ReadOnlySpan<int> thresholds, Span<T> map)
        where T : unmanaged, IBinaryInteger<T>
    {
        int mapped = 0;
        for (int i = 0; i < MappingLength; i++)
        {
            while (mapped < thresholds.Length && i - PropertyRange > thresholds[mapped])
            {
                mapped++;
            }

            map[i] = T.CreateTruncating(mapped);
        }
    }

    /// <summary>
    /// Puts a sample into the first free entry of its two table entries. A sample with both entries in use stays out of the table.
    /// </summary>
    /// <param name="table">The hash table.</param>
    /// <param name="first">The first table entry of the sample.</param>
    /// <param name="second">The second table entry of the sample.</param>
    /// <param name="sample">The sample.</param>
    private static void AddToTable(Span<uint> table, int first, int second, int sample)
    {
        if (table[first] == UnusedEntry)
        {
            table[first] = (uint)sample;
        }
        else if (table[second] == UnusedEntry)
        {
            table[second] = (uint)sample;
        }
    }

    /// <summary>
    /// Moves the rows to larger storage. The samples keep their indices.
    /// </summary>
    /// <param name="newCapacity">The new row stride, greater than the current one.</param>
    private void Grow(int newCapacity)
    {
        // The 16-bit rows are the static property rows and the count row.
        this.byteRowOwner = this.GrowRows(this.byteRowOwner, this.ByteRowCount, newCapacity);
        this.shortRowOwner = this.GrowRows(this.shortRowOwner, this.StaticPropertyCount + 1, newCapacity);
        this.capacity = newCapacity;
    }

    /// <summary>
    /// Copies the used part of each row to storage with a larger stride.
    /// </summary>
    /// <typeparam name="T">The row element type.</typeparam>
    /// <param name="owner">The current storage, or null before the first sample.</param>
    /// <param name="rowCount">The number of rows.</param>
    /// <param name="newCapacity">The new row stride.</param>
    /// <returns>The new storage.</returns>
    private IMemoryOwner<T> GrowRows<T>(IMemoryOwner<T>? owner, int rowCount, int newCapacity)
        where T : struct
    {
        IMemoryOwner<T> replacement = this.allocator.Allocate<T>(Math.Max(rowCount * newCapacity, 1));
        if (owner is not null)
        {
            Span<T> source = owner.Memory.Span;
            Span<T> destination = replacement.Memory.Span;
            for (int row = 0; row < rowCount; row++)
            {
                source.Slice(row * this.capacity, this.DistinctSampleCount).CopyTo(destination.Slice(row * newCapacity, newCapacity));
            }

            owner.Dispose();
        }

        return replacement;
    }

    /// <summary>
    /// Resizes the deduplication table and adds the distinct samples again.
    /// </summary>
    /// <remarks>
    /// The entries below the smaller of the old and new lengths stay in place, as a resized vector keeps them, and the new entries
    /// are unused. The samples then go into the table again in index order. A saturated sample does not go into the table.
    /// </remarks>
    /// <param name="logSize">The base-two logarithm of the new table length.</param>
    private void InitTable(int logSize)
    {
        int size = 1 << logSize;
        if (this.tableLength == size)
        {
            return;
        }

        IMemoryOwner<uint> replacement = this.allocator.Allocate<uint>(size);
        Span<uint> table = replacement.Memory.Span;
        int kept = Math.Min(size, this.tableLength);
        if (this.tableOwner is not null)
        {
            this.tableOwner.Memory.Span[..kept].CopyTo(table);
            this.tableOwner.Dispose();
        }

        table[kept..].Fill(UnusedEntry);
        this.tableOwner = replacement;
        this.tableLength = size;

        ReadOnlySpan<byte> byteRows = this.byteRowOwner!.Memory.Span;
        ReadOnlySpan<ushort> shortRows = this.shortRowOwner!.Memory.Span;
        ReadOnlySpan<ushort> counts = this.Counts;
        for (int i = 0; i < counts.Length; i++)
        {
            if (counts[i] != ushort.MaxValue)
            {
                AddToTable(table, this.Hash1(i, byteRows, shortRows), this.Hash2(i, byteRows, shortRows), i);
            }
        }
    }

    /// <summary>
    /// Finds a sample equal to the new sample in the table. A found sample counts the new sample. Otherwise the new sample goes
    /// into the table.
    /// </summary>
    /// <param name="sample">The new sample, with count 1.</param>
    /// <param name="byteRows">The byte rows.</param>
    /// <param name="shortRows">The 16-bit rows. The count of a found sample increments.</param>
    /// <returns>True when an equal sample was in the table.</returns>
    private bool AddToTableAndMerge(int sample, ReadOnlySpan<byte> byteRows, Span<ushort> shortRows)
    {
        Span<uint> table = this.tableOwner!.Memory.Span;
        int countRow = this.StaticPropertyCount * this.capacity;
        int first = this.Hash1(sample, byteRows, shortRows);
        int second = this.Hash2(sample, byteRows, shortRows);
        uint entry = table[first];
        if (entry != UnusedEntry && this.IsSameSample(sample, (int)entry, byteRows, shortRows))
        {
            // A count at its limit leaves the table, so later equal samples start a new sample.
            if (++shortRows[countRow + (int)entry] == ushort.MaxValue)
            {
                table[first] = UnusedEntry;
            }

            return true;
        }

        entry = table[second];
        if (entry != UnusedEntry && this.IsSameSample(sample, (int)entry, byteRows, shortRows))
        {
            if (++shortRows[countRow + (int)entry] == ushort.MaxValue)
            {
                table[second] = UnusedEntry;
            }

            return true;
        }

        AddToTable(table, first, second, sample);
        return false;
    }

    /// <summary>
    /// Gets the first table entry of a sample: a multiply-add hash of the token and the bit count of each predictor, then the static
    /// properties, then the other properties.
    /// </summary>
    /// <param name="sample">The sample.</param>
    /// <param name="byteRows">The byte rows.</param>
    /// <param name="shortRows">The 16-bit rows.</param>
    /// <returns>The table entry.</returns>
    private int Hash1(int sample, ReadOnlySpan<byte> byteRows, ReadOnlySpan<ushort> shortRows)
    {
        int capacity = this.capacity;
        int predictorCount = this.PredictorCount;
        int bitCountOffset = predictorCount * capacity;
        ulong hash = FirstHashConstant;
        for (int i = 0, offset = sample; i < predictorCount; i++, offset += capacity)
        {
            hash = (hash * FirstHashConstant) + byteRows[offset];
            hash = (hash * FirstHashConstant) + byteRows[offset + bitCountOffset];
        }

        for (int i = 0, offset = sample; i < this.StaticPropertyCount; i++, offset += capacity)
        {
            hash = (hash * FirstHashConstant) + shortRows[offset];
        }

        for (int i = this.StaticPropertyCount, offset = (2 * bitCountOffset) + sample; i < this.PropertyCount; i++, offset += capacity)
        {
            hash = (hash * FirstHashConstant) + byteRows[offset];
        }

        return (int)((hash >> 16) & (ulong)(this.tableLength - 1));
    }

    /// <summary>
    /// Gets the second table entry of a sample: a multiply-xor hash of the static properties, then the other properties, then the
    /// token and the bit count of each predictor.
    /// </summary>
    /// <param name="sample">The sample.</param>
    /// <param name="byteRows">The byte rows.</param>
    /// <param name="shortRows">The 16-bit rows.</param>
    /// <returns>The table entry.</returns>
    private int Hash2(int sample, ReadOnlySpan<byte> byteRows, ReadOnlySpan<ushort> shortRows)
    {
        int capacity = this.capacity;
        int predictorCount = this.PredictorCount;
        int bitCountOffset = predictorCount * capacity;
        ulong hash = SecondHashConstant;
        for (int i = 0, offset = sample; i < this.StaticPropertyCount; i++, offset += capacity)
        {
            hash = (hash * SecondHashConstant) ^ shortRows[offset];
        }

        for (int i = this.StaticPropertyCount, offset = (2 * bitCountOffset) + sample; i < this.PropertyCount; i++, offset += capacity)
        {
            hash = (hash * SecondHashConstant) ^ byteRows[offset];
        }

        for (int i = 0, offset = sample; i < predictorCount; i++, offset += capacity)
        {
            hash = (hash * SecondHashConstant) ^ byteRows[offset];
            hash = (hash * SecondHashConstant) ^ byteRows[offset + bitCountOffset];
        }

        return (int)((hash >> 16) & (ulong)(this.tableLength - 1));
    }

    /// <summary>
    /// Compares two samples in all rows except the count row.
    /// </summary>
    /// <param name="a">The first sample.</param>
    /// <param name="b">The second sample.</param>
    /// <param name="byteRows">The byte rows.</param>
    /// <param name="shortRows">The 16-bit rows.</param>
    /// <returns>True when the tokens, the bit counts and the quantized properties are equal.</returns>
    private bool IsSameSample(int a, int b, ReadOnlySpan<byte> byteRows, ReadOnlySpan<ushort> shortRows)
    {
        // The byte rows are the tokens, the bit counts and the properties that are not static, so one loop compares them all.
        for (int i = 0, offset = 0; i < this.ByteRowCount; i++, offset += this.capacity)
        {
            if (byteRows[offset + a] != byteRows[offset + b])
            {
                return false;
            }
        }

        for (int i = 0, offset = 0; i < this.StaticPropertyCount; i++, offset += this.capacity)
        {
            if (shortRows[offset + a] != shortRows[offset + b])
            {
                return false;
            }
        }

        return true;
    }
}
