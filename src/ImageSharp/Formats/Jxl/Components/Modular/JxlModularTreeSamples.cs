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
/// <para>
/// The storage is structure-of-arrays in two pooled 2D buffers, as libjxl stores it in one vector for each row. The byte buffer holds
/// the token row of each predictor, then the bit count row of each predictor, then the row of each property that is not static. The
/// 16-bit buffer holds the row of each static property, then the count row. Each property uses as many physical rows as it needs.
/// The split search scans contiguous spans of each property in sample order.
/// </para>
/// <para>
/// Equal samples merge into one sample with a count. A two-choice hash table finds the equal samples. The new samples go into a staging
/// buffer of <see cref="BatchSize"/> samples with the same property order. Each batch hashes, compares and stores one property
/// at a time. The stored rows can span segments, so copies use contiguous spans and indexed operations cache the current segment.
/// </para>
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
    /// The number of bins in one signed or absolute property histogram, including both ends of the clamped range.
    /// </summary>
    private const int SampleHistogramLength = (2 * SampleRange) + 1;

    /// <summary>
    /// The number of samples in one batch of new samples. It is also the number of swaps in one batch of the sample sort, and the
    /// number of samples in one batch of the table refill.
    /// </summary>
    private const int BatchSize = 1024;

    /// <summary>
    /// The number of <see cref="BatchSize"/> long parts of the batch work buffer: the two table entries, the match flags, the two
    /// candidate lists of two parts each, the new samples and their counts.
    /// </summary>
    private const int BatchWorkParts = 9;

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
    /// The reserved sample count for the current tree, excluding any padding at the end of each property row.
    /// </summary>
    private int capacity;

    /// <summary>
    /// The row stride of the threshold storage.
    /// </summary>
    private int thresholdStride;

    /// <summary>
    /// The number of new samples in the staging buffers.
    /// </summary>
    private int stagedCount;

    /// <summary>
    /// The prepared property storage, allocated on the first sampled channel and reused for later trees.
    /// </summary>
    private SampleRows? sampleRows;

    /// <summary>
    /// The byte rows of the new samples, with the same property order as <see cref="SampleRows"/> and a row stride of <see cref="BatchSize"/>.
    /// </summary>
    private IMemoryOwner<byte>? stagedByteOwner;

    /// <summary>
    /// The number of entries of <see cref="stagedByteOwner"/>.
    /// </summary>
    private int stagedByteCapacity;

    /// <summary>
    /// The static property rows of the new samples, with a row stride of <see cref="BatchSize"/>. A new sample has a count of 1, so
    /// the staging has no count row.
    /// </summary>
    private IMemoryOwner<ushort>? stagedShortOwner;

    /// <summary>
    /// The number of entries of <see cref="stagedShortOwner"/>.
    /// </summary>
    private int stagedShortCapacity;

    /// <summary>
    /// The work entries of one batch, <see cref="BatchWorkParts"/> parts of <see cref="BatchSize"/> entries.
    /// </summary>
    private IMemoryOwner<int>? batchOwner;

    /// <summary>
    /// The number of entries of <see cref="batchOwner"/>.
    /// </summary>
    private int batchCapacity;

    /// <summary>
    /// The two hashes of each sample of one batch, two parts of <see cref="BatchSize"/> entries.
    /// </summary>
    private IMemoryOwner<ulong>? hashOwner;

    /// <summary>
    /// The number of entries of <see cref="hashOwner"/>.
    /// </summary>
    private int hashCapacity;

    /// <summary>
    /// The hash table of the sample deduplication. The first <see cref="tableLength"/> entries are the table.
    /// </summary>
    private IMemoryOwner<uint>? tableOwner;

    /// <summary>
    /// The number of entries of <see cref="tableOwner"/>.
    /// </summary>
    private int tableCapacity;

    /// <summary>
    /// The number of entries of the hash table, a power of two, or 0 when the table is empty.
    /// </summary>
    private int tableLength;

    /// <summary>
    /// The thresholds of each property in ascending order, one row for each property. A quantized value is the number of thresholds
    /// below the property value.
    /// </summary>
    private IMemoryOwner<int>? thresholdOwner;

    /// <summary>
    /// The number of entries of <see cref="thresholdOwner"/>.
    /// </summary>
    private int thresholdCapacity;

    /// <summary>
    /// The quantized value of each static property value from -511 to 511, one map for each static property.
    /// </summary>
    private IMemoryOwner<ushort>? staticMappingOwner;

    /// <summary>
    /// The number of entries of <see cref="staticMappingOwner"/>.
    /// </summary>
    private int staticMappingCapacity;

    /// <summary>
    /// The quantized value of each other property value from -511 to 511, one map for each property.
    /// </summary>
    private IMemoryOwner<byte>? mappingOwner;

    /// <summary>
    /// The number of entries of <see cref="mappingOwner"/>.
    /// </summary>
    private int mappingCapacity;

    /// <summary>
    /// The work entries of the property quantization: the multiplier box edges, then the four sample threshold rows.
    /// </summary>
    private IMemoryOwner<int>? quantizationOwner;

    /// <summary>
    /// The number of entries of <see cref="quantizationOwner"/>.
    /// </summary>
    private int quantizationCapacity;

    /// <summary>
    /// The four sample histograms used for property quantization.
    /// </summary>
    private IMemoryOwner<uint>? histogramOwner;

    /// <summary>
    /// The number of entries of <see cref="histogramOwner"/>.
    /// </summary>
    private int histogramCapacity;

    /// <summary>
    /// Initializes a new instance of the <see cref="JxlModularTreeSamples"/> class with no samples.
    /// </summary>
    /// <param name="allocator">The allocator of all sample storage.</param>
    public JxlModularTreeSamples(MemoryAllocator allocator) => this.allocator = allocator;

    /// <summary>
    /// One step of a sample hash: it combines one value into the hash. The vector overloads do the step in each 64-bit lane.
    /// </summary>
    private interface IHashOperator
    {
        /// <summary>
        /// Combines one value into one hash.
        /// </summary>
        /// <param name="hash">The hash.</param>
        /// <param name="value">The value.</param>
        /// <returns>The new hash.</returns>
        public static abstract ulong Invoke(ulong hash, ulong value);

        /// <summary>
        /// Combines the value of each lane into the hash of the same lane.
        /// </summary>
        /// <param name="hash">The hashes.</param>
        /// <param name="value">The values.</param>
        /// <returns>The new hashes.</returns>
        public static abstract Vector128<ulong> Invoke(Vector128<ulong> hash, Vector128<ulong> value);

        /// <summary>
        /// Combines the value of each lane into the hash of the same lane.
        /// </summary>
        /// <param name="hash">The hashes.</param>
        /// <param name="value">The values.</param>
        /// <returns>The new hashes.</returns>
        public static abstract Vector256<ulong> Invoke(Vector256<ulong> hash, Vector256<ulong> value);

        /// <summary>
        /// Combines the value of each lane into the hash of the same lane.
        /// </summary>
        /// <param name="hash">The hashes.</param>
        /// <param name="value">The values.</param>
        /// <returns>The new hashes.</returns>
        public static abstract Vector512<ulong> Invoke(Vector512<ulong> hash, Vector512<ulong> value);
    }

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
    /// Gets the staging byte rows of the new samples for <see cref="AddSample"/>. They stay in place from
    /// <see cref="PrepareForSamples"/> until the next call of it.
    /// </summary>
    public Span<byte> StagedBytes => this.stagedByteOwner!.GetSpan()[..(this.ByteRowCount * BatchSize)];

    /// <summary>
    /// Gets the staging static property rows of the new samples for <see cref="AddSample"/>. They stay in place under the same rules as
    /// <see cref="StagedBytes"/>.
    /// </summary>
    public Span<ushort> StagedShorts => this.stagedShortOwner!.GetSpan()[..(this.StaticPropertyCount * BatchSize)];

    /// <summary>
    /// Gets the deduplication hash table. It stays in place from <see cref="PrepareForSamples"/> until the next call of it.
    /// </summary>
    public Span<uint> Table => this.tableOwner!.GetSpan()[..this.tableLength];

    /// <summary>
    /// Gets the quantization maps of the static properties, one map of 1023 entries for each static property.
    /// </summary>
    public ReadOnlySpan<ushort> StaticMappings => this.staticMappingOwner!.GetSpan()[..(this.StaticPropertyCount * MappingLength)];

    /// <summary>
    /// Gets the quantization maps of the properties that are not static, one map of 1023 entries for each property.
    /// </summary>
    public ReadOnlySpan<byte> Mappings => this.mappingOwner!.GetSpan()[..((this.PropertyCount - this.StaticPropertyCount) * MappingLength)];

    /// <summary>
    /// Gets the threshold rows of the properties, one row of the threshold stride for each property.
    /// </summary>
    public ReadOnlySpan<int> Thresholds => this.thresholdOwner!.GetSpan()[..(this.PropertyCount * this.thresholdStride)];

    /// <summary>
    /// Gets the number of byte rows: a token row and a bit count row for each predictor, and a row for each property that is not static.
    /// </summary>
    private int ByteRowCount => (2 * this.PredictorCount) + this.PropertyCount - this.StaticPropertyCount;

    /// <summary>
    /// Removes all samples, so the next tree learns from new samples. The storage stays for the next samples.
    /// </summary>
    public void Reset()
    {
        // The rows have no samples, so the next growth only checks the buffer sizes. The empty table fills all its entries again.
        this.DistinctSampleCount = 0;
        this.SampleCount = 0;
        this.capacity = 0;
        this.tableLength = 0;
        this.stagedCount = 0;
    }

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
    /// <param name="thresholds">The rows from <see cref="Thresholds"/>, resolved once by the caller.</param>
    /// <param name="index">The property row.</param>
    /// <param name="quantized">The quantized value, less than the number of thresholds.</param>
    /// <returns>The property value.</returns>
    public int UnquantizeProperty(ReadOnlySpan<int> thresholds, int index, int quantized) => thresholds[(index * this.thresholdStride) + quantized];

    /// <summary>
    /// Gets the number of equal samples of each distinct sample.
    /// </summary>
    /// <remarks>Get a row once before a loop over its samples. The storage does not move after <see cref="FinishSampling"/>.</remarks>
    /// <param name="rows">The prepared sample storage.</param>
    /// <returns>The count row in distinct sample order.</returns>
    public SampleRow<ushort> GetCounts(SampleRows rows) => rows.GetShortRow(this.StaticPropertyCount);

    /// <summary>
    /// Gets the extra bit counts of the residual tokens of one predictor.
    /// </summary>
    /// <param name="rows">The prepared sample storage.</param>
    /// <param name="predictorIndex">The token row.</param>
    /// <returns>The extra bit count of each distinct sample.</returns>
    public SampleRow<byte> GetBitCounts(SampleRows rows, int predictorIndex) => rows.GetByteRow(this.PredictorCount + predictorIndex);

    /// <summary>
    /// Gets the quantized values of one property that is not static.
    /// </summary>
    /// <param name="rows">The prepared sample storage.</param>
    /// <param name="index">The property row less the number of static properties.</param>
    /// <returns>The quantized value of each distinct sample.</returns>
    public SampleRow<byte> GetProperties(SampleRows rows, int index) => rows.GetByteRow((2 * this.PredictorCount) + index);

    /// <summary>
    /// Gets the quantized value of a static property value.
    /// </summary>
    /// <param name="staticMappings">The maps from <see cref="StaticMappings"/>, resolved once by the caller.</param>
    /// <param name="index">The property row, less than <see cref="StaticPropertyCount"/>.</param>
    /// <param name="value">The property value.</param>
    /// <returns>The quantized value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int QuantizeStaticProperty(ReadOnlySpan<ushort> staticMappings, int index, int value)
        => staticMappings[(index * MappingLength) + Math.Clamp(value, -PropertyRange, PropertyRange) + PropertyRange];

    /// <summary>
    /// Reserves the estimated sample storage and sizes the deduplication table before gathering a channel.
    /// </summary>
    /// <param name="estimatedCount">The number of new samples estimated by libjxl, including its allowance for overshoot.</param>
    /// <param name="batchWork">The work entries to reuse for all batches of the channel.</param>
    /// <param name="hashes">The sample hashes to reuse for all batches of the channel.</param>
    /// <returns>The allocated property storage for this channel's batches.</returns>
    public SampleRows PrepareForSamples(long estimatedCount, out Span<int> batchWork, out Span<ulong> hashes)
    {
        long required = this.DistinctSampleCount + estimatedCount;
        if (required > int.MaxValue)
        {
            throw new ImageFormatException("The JPEG XL modular stream has too many tree samples.");
        }

        // Reuse the existing rows when the estimate fits. If the estimate is low, a batch grows them only for distinct samples.
        SampleRows rows = this.sampleRows is { } existing && required <= this.capacity
            ? existing
            : this.Grow((int)Math.Max(required, Math.Min(int.MaxValue, this.capacity + (this.capacity / 2L))));

        // The staging and the batch work buffers are small and the same for each channel, so the rent only allocates on first use and
        // when the row count grows. An empty static row set still rents one row, because an allocation has at least one entry.
        JxlScratchBuffer.Rent(this.allocator, ref this.stagedByteOwner, ref this.stagedByteCapacity, this.ByteRowCount * BatchSize);
        JxlScratchBuffer.Rent(this.allocator, ref this.stagedShortOwner, ref this.stagedShortCapacity, Math.Max(this.StaticPropertyCount, 1) * BatchSize);
        batchWork = JxlScratchBuffer.Rent(this.allocator, ref this.batchOwner, ref this.batchCapacity, BatchWorkParts * BatchSize);
        hashes = JxlScratchBuffer.Rent(this.allocator, ref this.hashOwner, ref this.hashCapacity, 2 * BatchSize);

        // libjxl sizes the table from the estimate. Changing its size can change collisions and which samples merge.
        ulong tableSize = (ulong)required * 3 / 2;
        int logSize = BitOperations.Log2(tableSize) + (BitOperations.IsPow2(tableSize) ? 0 : 1);
        this.InitTable(rows, logSize, batchWork, hashes);
        return rows;
    }

    /// <summary>
    /// Stages one sample's residual tokens and quantized properties.
    /// </summary>
    /// <remarks>
    /// The caller flushes each full batch before staging another sample and flushes any remaining samples at the end of the channel.
    /// </remarks>
    /// <param name="pixel">The sample value.</param>
    /// <param name="rowProperties">
    /// The property-major rows of the sample row, as <see cref="JxlModularProperties"/> computes them: property p of column x is at
    /// <c>rowProperties[(p * stride) + x]</c>.
    /// </param>
    /// <param name="stride">The distance between two property rows.</param>
    /// <param name="column">The column of the sample.</param>
    /// <param name="predictions">The prediction of each leaf predictor, indexed by predictor code.</param>
    /// <param name="stagedBytes">The rows from <see cref="StagedBytes"/>.</param>
    /// <param name="stagedShorts">The rows from <see cref="StagedShorts"/>.</param>
    /// <param name="staticMappings">The maps from <see cref="StaticMappings"/>.</param>
    /// <param name="mappings">The maps from <see cref="Mappings"/>.</param>
    /// <returns>Whether the batch is full.</returns>
    public bool AddSample(
        int pixel,
        ReadOnlySpan<int> rowProperties,
        int stride,
        int column,
        ReadOnlySpan<long> predictions,
        Span<byte> stagedBytes,
        Span<ushort> stagedShorts,
        ReadOnlySpan<ushort> staticMappings,
        ReadOnlySpan<byte> mappings)
    {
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

        // The staging rows have the layout of the rows with a stride of one batch: the token rows, the bit count rows, then the rows
        // of the properties that are not static.
        int index = this.stagedCount;
        for (int i = 0, offset = index; i < predictorCount; i++, offset += BatchSize)
        {
            stagedBytes[offset] = (byte)tokens[i];
            stagedBytes[offset + (predictorCount * BatchSize)] = (byte)bitCounts[i];
        }

        // The static properties use their own property numbers, which are also their row indices. Each property value is a map read.
        // Only the sampled columns need it, so the loops gather one column.
        int staticCount = this.StaticPropertyCount;
        for (int i = 0, offset = index, map = PropertyRange; i < staticCount; i++, offset += BatchSize, map += MappingLength)
        {
            stagedShorts[offset] = staticMappings[map + Math.Clamp(rowProperties[(i * stride) + column], -PropertyRange, PropertyRange)];
        }

        int propertyOffset = (2 * predictorCount * BatchSize) + index;
        for (int i = staticCount, offset = propertyOffset, map = PropertyRange; i < this.PropertyCount; i++, offset += BatchSize, map += MappingLength)
        {
            stagedBytes[offset] = mappings[map + Math.Clamp(rowProperties[(this.properties[i] * stride) + column], -PropertyRange, PropertyRange)];
        }

        this.SampleCount++;
        this.stagedCount = index + 1;
        return this.stagedCount == BatchSize;
    }

    /// <summary>
    /// Commits a full batch or the final partial batch of a channel. A staged sample equal to an earlier sample only increments
    /// that sample's count.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The result is the same as one sample at a time in staging order. During a batch, a table entry with a stored sample can only
    /// become unused, because only a new sample goes into an unused entry. So the compares with the stored samples of the entries run
    /// first, row by row. Each row keeps only the candidates that are still equal, so most candidates stop at the first rows.
    /// </para>
    /// <para>
    /// The merge then runs in staging order. An entry that still holds its stored sample uses the result of the row compare. An entry
    /// with a new sample of the same batch compares the staging rows. The new samples then go into the rows, one row at a time.
    /// </para>
    /// </remarks>
    /// <param name="rows">The prepared sample storage.</param>
    /// <param name="stagedBytes">The rows from <see cref="StagedBytes"/>.</param>
    /// <param name="stagedShorts">The rows from <see cref="StagedShorts"/>.</param>
    /// <param name="table">The table from <see cref="Table"/>.</param>
    /// <param name="batchWork">The work entries reserved for the channel.</param>
    /// <param name="hashes">The sample hashes reserved for the channel.</param>
    public void FlushSamples(
        SampleRows rows,
        ReadOnlySpan<byte> stagedBytes,
        ReadOnlySpan<ushort> stagedShorts,
        Span<uint> table,
        Span<int> batchWork,
        Span<ulong> hashes)
    {
        int count = this.stagedCount;
        if (count == 0)
        {
            return;
        }

        this.stagedCount = 0;
        Span<int> firsts = batchWork[..BatchSize];
        Span<int> seconds = batchWork.Slice(BatchSize, BatchSize);
        Span<int> matches = batchWork.Slice(2 * BatchSize, BatchSize);
        Span<int> candidates = batchWork.Slice(3 * BatchSize, 2 * BatchSize);
        Span<int> candidateEntries = batchWork.Slice(5 * BatchSize, 2 * BatchSize);
        Span<int> newSamples = batchWork.Slice(7 * BatchSize, BatchSize);
        Span<int> newCounts = batchWork.Slice(8 * BatchSize, BatchSize);
        this.HashStaged(stagedBytes, stagedShorts, count, hashes, firsts, seconds);

        // A candidate is a staged sample and a table entry with a stored sample. Its code is the staged sample times two plus the
        // choice: 0 for the first entry and 1 for the second entry. An unused entry is greater than all sample indices, so one compare
        // excludes it.
        uint stored = (uint)this.DistinctSampleCount;
        int candidateCount = 0;
        matches[..count].Clear();
        for (int i = 0; i < count; i++)
        {
            uint entry = table[firsts[i]];
            if (entry < stored)
            {
                candidates[candidateCount] = i << 1;
                candidateEntries[candidateCount++] = (int)entry;
            }

            entry = table[seconds[i]];
            if (entry < stored)
            {
                candidates[candidateCount] = (i << 1) | 1;
                candidateEntries[candidateCount++] = (int)entry;
            }
        }

        int byteRowCount = this.ByteRowCount;
        int staticCount = this.StaticPropertyCount;
        for (int row = 0; row < byteRowCount && candidateCount > 0; row++)
        {
            candidateCount = KeepEqual(
                rows.GetByteRow(row),
                stagedBytes.Slice(row * BatchSize, count),
                candidates,
                candidateEntries,
                candidateCount);
        }

        for (int row = 0; row < staticCount && candidateCount > 0; row++)
        {
            candidateCount = KeepEqual(
                rows.GetShortRow(row),
                stagedShorts.Slice(row * BatchSize, count),
                candidates,
                candidateEntries,
                candidateCount);
        }

        // Bit 0 of a match flag is the first entry and bit 1 is the second entry.
        foreach (int candidate in candidates[..candidateCount])
        {
            matches[candidate >> 1] |= 1 << (candidate & 1);
        }

        // The merge in staging order. A new sample gets the next index after the stored samples and the earlier new samples.
        SampleRow<ushort> counts = this.GetCounts(rows);
        int newCount = 0;
        for (int i = 0; i < count; i++)
        {
            bool merged = false;
            for (int choice = 0; choice < 2 && !merged; choice++)
            {
                int slot = choice == 0 ? firsts[i] : seconds[i];
                uint entry = table[slot];
                if (entry == UnusedEntry)
                {
                    continue;
                }

                bool same = entry < stored
                    ? ((matches[i] >> choice) & 1) != 0
                    : this.IsSameStagedSample(stagedBytes, stagedShorts, i, newSamples[(int)(entry - stored)]);

                if (!same)
                {
                    continue;
                }

                // A count at its limit leaves the table, so later equal samples start a new sample.
                int total = entry < stored ? ++counts[(int)entry] : ++newCounts[(int)(entry - stored)];
                if (total == ushort.MaxValue)
                {
                    table[slot] = UnusedEntry;
                }

                merged = true;
            }

            if (!merged)
            {
                AddToTable(table, firsts[i], seconds[i], (int)stored + newCount);
                newSamples[newCount] = i;
                newCounts[newCount++] = 1;
            }
        }

        if (newCount == 0)
        {
            return;
        }

        // Deduplication has finished, so the append knows exactly how many new slots it needs. The hash table stays in place.
        if (newCount > int.MaxValue - (int)stored)
        {
            throw new ImageFormatException("The JPEG XL modular stream has too many tree samples.");
        }

        int required = (int)stored + newCount;
        if (required > this.capacity)
        {
            long grown = this.capacity + Math.Max(this.capacity / 2L, 64);
            rows = this.Grow((int)Math.Max(required, Math.Min(int.MaxValue, grown)));

            // Growth replaces the backing buffers, so the count view must follow the new rows.
            counts = this.GetCounts(rows);
        }

        // Each row gets the values of the new samples in staging order.
        ReadOnlySpan<int> order = newSamples[..newCount];
        for (int row = 0; row < byteRowCount; row++)
        {
            SampleRow<byte> destination = rows.GetByteRow(row);
            Gather(stagedBytes.Slice(row * BatchSize, count), order, destination, (int)stored);
        }

        for (int row = 0; row < staticCount; row++)
        {
            Gather(stagedShorts.Slice(row * BatchSize, count), order, rows.GetShortRow(row), (int)stored);
        }

        // Convert each contiguous part of the append. Every count fits in ushort.
        for (int written = 0; written < newCount;)
        {
            Span<ushort> destination = counts.GetSpan((int)stored + written, newCount - written);
            TensorPrimitives.ConvertTruncating<int, ushort>(newCounts.Slice(written, destination.Length), destination);
            written += destination.Length;
        }

        this.DistinctSampleCount = required;
    }

    /// <summary>
    /// Finishes collection and returns the property rows available for split search.
    /// </summary>
    /// <returns>The allocated rows when there are distinct samples, otherwise null.</returns>
    public SampleRows? FinishSampling()
    {
        if (this.PredictorCount == 0 || this.DistinctSampleCount == 0)
        {
            return null;
        }

        // The deduplication table is no longer used. Keep its storage for the next tree.
        this.tableLength = 0;
        return this.sampleRows;
    }

    /// <summary>
    /// Sorts the samples of a node by one property: the samples at or below the split value move before <paramref name="position"/>,
    /// and the others move after it.
    /// </summary>
    /// <param name="rows">The prepared sample storage.</param>
    /// <param name="index">The property row.</param>
    /// <param name="begin">The first sample of the node.</param>
    /// <param name="position">The first sample above the split after the sort.</param>
    /// <param name="end">The sample after the node.</param>
    /// <param name="value">The quantized split value.</param>
    public void SplitSamples(SampleRows rows, int index, int begin, int position, int end, int value)
    {
        Span<int> work = this.batchOwner!.GetSpan();
        Span<int> lowers = work[..BatchSize];
        Span<int> uppers = work.Slice(BatchSize, BatchSize);
        if (index < this.StaticPropertyCount)
        {
            this.SplitSamples(rows, rows.GetShortRow(index), begin, position, end, value, lowers, uppers);
        }
        else
        {
            this.SplitSamples(rows, this.GetProperties(rows, index - this.StaticPropertyCount), begin, position, end, value, lowers, uppers);
        }
    }

    /// <summary>
    /// Clears the reusable histograms before the property sampling pass.
    /// </summary>
    /// <param name="pixels">The signed and absolute histograms for pixel values.</param>
    /// <param name="differences">The signed and absolute histograms for differences to the neighboring pixel.</param>
    public void PreparePropertyHistograms(out PropertyHistogram pixels, out PropertyHistogram differences)
    {
        Span<uint> storage = JxlScratchBuffer.Rent(this.allocator, ref this.histogramOwner, ref this.histogramCapacity, 4 * SampleHistogramLength);
        storage.Clear();
        pixels = new PropertyHistogram(storage[..(2 * SampleHistogramLength)]);
        differences = new PropertyHistogram(storage[(2 * SampleHistogramLength)..]);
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
    /// <param name="pixels">The histograms of the selected pixel values.</param>
    /// <param name="differences">The histograms of the differences to the neighboring pixel.</param>
    /// <param name="maxPropertyValues">The largest number of quantized values of one property, at most 256.</param>
    public void PreQuantizeProperties(
        JxlModularPropertyRange range,
        ReadOnlySpan<JxlModularMultiplierInfo> multiplierInfo,
        ReadOnlySpan<uint> groupSampleCounts,
        ReadOnlySpan<uint> channelSampleCounts,
        PropertyHistogram pixels,
        PropertyHistogram differences,
        int maxPropertyValues)
    {
        // A threshold row holds the largest of: the quantile thresholds (fewer than maxPropertyValues), the 55 fixed weighted predictor
        // thresholds, and the multiplier box edges (two for each box and static property).
        int thresholdStride = Math.Max(Math.Max(maxPropertyValues, WeightedThresholds55.Length), 2 * multiplierInfo.Length);
        this.thresholdStride = thresholdStride;
        Span<int> thresholds = JxlScratchBuffer.Rent(this.allocator, ref this.thresholdOwner, ref this.thresholdCapacity, this.PropertyCount * thresholdStride);

        // The work entries are the channel edges and the stream ID edges, two of each for each multiplier box, then the four sample
        // threshold rows.
        int edgeLength = 2 * multiplierInfo.Length;
        Span<int> work = JxlScratchBuffer.Rent(
            this.allocator, ref this.quantizationOwner, ref this.quantizationCapacity, (2 * edgeLength) + (4 * thresholdStride));

        // The multiplier box edges that are not edges of the complete range force the channel and stream ID thresholds.
        Span<int> channelEdges = work[..edgeLength];
        Span<int> groupEdges = work.Slice(edgeLength, edgeLength);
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

        // libjxl caches nonempty signed thresholds before making the samples absolute. If the signed thresholds are empty, a later
        // property recomputes them from the now absolute samples. Switch the active histogram to keep that behavior.
        ReadOnlySpan<uint> pixelHistogram = pixels.Signed;
        ReadOnlySpan<uint> differenceHistogram = differences.Signed;
        Span<int> sampleThresholds = work[(2 * edgeLength)..];
        Span<int> pixelThresholds = sampleThresholds[..thresholdStride];
        Span<int> absolutePixelThresholds = sampleThresholds.Slice(thresholdStride, thresholdStride);
        Span<int> differenceThresholds = sampleThresholds.Slice(2 * thresholdStride, thresholdStride);
        Span<int> absoluteDifferenceThresholds = sampleThresholds.Slice(3 * thresholdStride, thresholdStride);

        int pixelCount = 0;
        int absolutePixelCount = 0;
        int differenceCount = 0;
        int absoluteDifferenceCount = 0;

        int dynamicCount = this.PropertyCount - this.StaticPropertyCount;
        Span<ushort> staticMappings = JxlScratchBuffer.Rent(
            this.allocator, ref this.staticMappingOwner, ref this.staticMappingCapacity, Math.Max(this.StaticPropertyCount, 1) * MappingLength);
        Span<byte> mappings = JxlScratchBuffer.Rent(this.allocator, ref this.mappingOwner, ref this.mappingCapacity, Math.Max(dynamicCount, 1) * MappingLength);

        for (int i = 0; i < this.PropertyCount; i++)
        {
            int property = this.properties[i];
            Span<int> row = thresholds.Slice(i * thresholdStride, thresholdStride);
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
                    pixelCount = QuantizeSampleHistogram(pixelHistogram, maxPropertyValues, pixelThresholds);
                }

                count = CopyThresholds(pixelThresholds[..pixelCount], row);
            }
            else if (property is 4 or 5 || referenceKind == 0)
            {
                if (absolutePixelCount == 0)
                {
                    if (pixelCount == 0)
                    {
                        pixelCount = QuantizeSampleHistogram(pixelHistogram, maxPropertyValues, pixelThresholds);
                    }

                    pixelHistogram = pixels.Absolute;
                    absolutePixelCount = QuantizeSampleHistogram(pixelHistogram, maxPropertyValues, absolutePixelThresholds);
                }

                count = CopyThresholds(absolutePixelThresholds[..absolutePixelCount], row);
            }
            else if (referenceKind == 2)
            {
                if (absoluteDifferenceCount == 0)
                {
                    if (differenceCount == 0)
                    {
                        differenceCount = QuantizeSampleHistogram(differenceHistogram, maxPropertyValues, differenceThresholds);
                    }

                    differenceHistogram = differences.Absolute;
                    absoluteDifferenceCount = QuantizeSampleHistogram(differenceHistogram, maxPropertyValues, absoluteDifferenceThresholds);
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
                    differenceCount = QuantizeSampleHistogram(differenceHistogram, maxPropertyValues, differenceThresholds);
                }

                count = CopyThresholds(differenceThresholds[..differenceCount], row);
            }

            this.thresholdCounts[i] = count;
            if (i < this.StaticPropertyCount)
            {
                BuildMap(row[..count], staticMappings.Slice(i * MappingLength, MappingLength));
            }
            else
            {
                BuildMap(row[..count], mappings.Slice((i - this.StaticPropertyCount) * MappingLength, MappingLength));
            }
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        this.sampleRows?.Dispose();
        this.stagedByteOwner?.Dispose();
        this.stagedShortOwner?.Dispose();
        this.batchOwner?.Dispose();
        this.hashOwner?.Dispose();
        this.tableOwner?.Dispose();
        this.thresholdOwner?.Dispose();
        this.staticMappingOwner?.Dispose();
        this.mappingOwner?.Dispose();
        this.quantizationOwner?.Dispose();
        this.histogramOwner?.Dispose();
        this.sampleRows = null;
        this.stagedByteOwner = null;
        this.stagedShortOwner = null;
        this.batchOwner = null;
        this.hashOwner = null;
        this.tableOwner = null;
        this.thresholdOwner = null;
        this.staticMappingOwner = null;
        this.mappingOwner = null;
        this.quantizationOwner = null;
        this.histogramOwner = null;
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
    /// Chooses quantile thresholds of the sample histogram and converts its bin numbers back to sample values.
    /// </summary>
    /// <param name="histogram">The counts of sample values from -512 to 512.</param>
    /// <param name="chunkCount">The number of chunks.</param>
    /// <param name="thresholds">The thresholds, at least <paramref name="chunkCount"/> long.</param>
    /// <returns>The number of thresholds.</returns>
    private static int QuantizeSampleHistogram(ReadOnlySpan<uint> histogram, int chunkCount, Span<int> thresholds)
    {
        int count = QuantizeHistogram(histogram, chunkCount, thresholds);
        for (int i = 0; i < count; i++)
        {
            thresholds[i] -= SampleRange;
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
    /// Copies the values of the new samples into a row slice in staging order.
    /// </summary>
    /// <typeparam name="T">The row element type.</typeparam>
    /// <param name="staged">The staging row of the batch.</param>
    /// <param name="order">The staged sample of each new sample, in ascending order.</param>
    /// <param name="destination">The row receiving the new samples.</param>
    /// <param name="start">The index of the first new sample.</param>
    private static void Gather<T>(ReadOnlySpan<T> staged, ReadOnlySpan<int> order, SampleRow<T> destination, int start)
        where T : unmanaged
    {
        // A complete batch already has the right order. Both paths resolve the destination once per segment.
        bool copyAll = order.Length == staged.Length;
        for (int written = 0; written < order.Length;)
        {
            Span<T> row = destination.GetSpan(start + written, order.Length - written);
            if (copyAll)
            {
                staged.Slice(written, row.Length).CopyTo(row);
            }
            else
            {
                for (int i = 0; i < row.Length; i++)
                {
                    row[i] = staged[order[written + i]];
                }
            }

            written += row.Length;
        }
    }

    /// <summary>
    /// Removes the candidates whose stored sample has a different value in one row than their staged sample.
    /// </summary>
    /// <typeparam name="T">The row element type.</typeparam>
    /// <param name="row">The row of the stored samples.</param>
    /// <param name="staged">The same row of the staged samples.</param>
    /// <param name="candidates">The candidate codes: the staged sample times two plus the table entry choice.</param>
    /// <param name="entries">The stored sample of each candidate.</param>
    /// <param name="count">The number of candidates.</param>
    /// <returns>The number of kept candidates, at the start of both spans.</returns>
    private static int KeepEqual<T>(SampleRow<T> row, ReadOnlySpan<T> staged, Span<int> candidates, Span<int> entries, int count)
        where T : unmanaged, IEquatable<T>
    {
        // The stored samples are at data-dependent indices, so the compare is a scalar gather. The kept candidates keep their order.
        int kept = 0;
        for (int i = 0; i < count; i++)
        {
            int candidate = candidates[i];
            int entry = entries[i];
            if (row[entry].Equals(staged[candidate >> 1]))
            {
                candidates[kept] = candidate;
                entries[kept++] = entry;
            }
        }

        return kept;
    }

    /// <summary>
    /// Swaps pairs of samples in one row.
    /// </summary>
    /// <typeparam name="T">The row element type.</typeparam>
    /// <param name="row">The row.</param>
    /// <param name="lowers">The first sample of each pair.</param>
    /// <param name="uppers">The second sample of each pair.</param>
    private static void Swap<T>(SampleRow<T> row, ReadOnlySpan<int> lowers, ReadOnlySpan<int> uppers)
        where T : unmanaged
    {
        // Each cursor caches its own segment. Both views still refer to the same samples.
        SampleRow<T> upperRow = row;
        for (int i = 0; i < lowers.Length; i++)
        {
            ref T lower = ref row[lowers[i]];
            ref T upper = ref upperRow[uppers[i]];
            (lower, upper) = (upper, lower);
        }
    }

    /// <summary>
    /// Combines one row of byte values into the hash of each sample.
    /// </summary>
    /// <typeparam name="TOperator">The hash step.</typeparam>
    /// <param name="hashes">The hash of each sample.</param>
    /// <param name="values">The value of each sample, as long as <paramref name="hashes"/>.</param>
    private static void Combine<TOperator>(Span<ulong> hashes, ReadOnlySpan<byte> values)
        where TOperator : IHashOperator
    {
        ref ulong hash = ref MemoryMarshal.GetReference(hashes);
        ref byte value = ref MemoryMarshal.GetReference(values);
        nuint length = (nuint)values.Length;
        nuint i = 0;

        // Each block reads 8 bytes as one 64-bit value into the low half of a vector, and widens them to 8 16-bit lanes. Each
        // lane is one sample, so the hash steps of the lanes are independent.
        if (Vector128.IsHardwareAccelerated)
        {
            for (; i + 8 <= length; i += 8)
            {
                Vector128<byte> packed = Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref value, i))).AsByte();
                Combine<TOperator>(ref Unsafe.Add(ref hash, i), Vector128.WidenLower(packed));
            }
        }

        for (; i < length; i++)
        {
            Unsafe.Add(ref hash, i) = TOperator.Invoke(Unsafe.Add(ref hash, i), Unsafe.Add(ref value, i));
        }
    }

    /// <summary>
    /// Combines one row of 16-bit values into the hash of each sample.
    /// </summary>
    /// <typeparam name="TOperator">The hash step.</typeparam>
    /// <param name="hashes">The hash of each sample.</param>
    /// <param name="values">The value of each sample, as long as <paramref name="hashes"/>.</param>
    private static void Combine<TOperator>(Span<ulong> hashes, ReadOnlySpan<ushort> values)
        where TOperator : IHashOperator
    {
        ref ulong hash = ref MemoryMarshal.GetReference(hashes);
        ref ushort value = ref MemoryMarshal.GetReference(values);
        nuint length = (nuint)values.Length;
        nuint i = 0;

        // Each block reads 8 16-bit lanes, one sample in each lane.
        if (Vector128.IsHardwareAccelerated)
        {
            for (; i + 8 <= length; i += 8)
            {
                Combine<TOperator>(ref Unsafe.Add(ref hash, i), Vector128.LoadUnsafe(ref value, i));
            }
        }

        for (; i < length; i++)
        {
            Unsafe.Add(ref hash, i) = TOperator.Invoke(Unsafe.Add(ref hash, i), Unsafe.Add(ref value, i));
        }
    }

    /// <summary>
    /// Combines 8 values into the hashes of 8 samples.
    /// </summary>
    /// <typeparam name="TOperator">The hash step.</typeparam>
    /// <param name="hash">The hash of the first sample. The 7 hashes after it are the hashes of the other samples.</param>
    /// <param name="values">The value of each sample, one in each 16-bit lane.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Combine<TOperator>(ref ulong hash, Vector128<ushort> values)
        where TOperator : IHashOperator
    {
        // The values widen to 64-bit lanes, so each lane does the scalar 64-bit step with wraparound. The 512-bit path widens the low
        // 8 lanes twice. The 256-bit path widens to 8 32-bit lanes, then to two vectors of 4 64-bit lanes. The 128-bit path makes
        // four vectors of 2 64-bit lanes.
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<ulong> wide = Vector512.WidenLower(Vector512.WidenLower(values.ToVector256Unsafe().ToVector512Unsafe()));
            TOperator.Invoke(Vector512.LoadUnsafe(ref hash), wide).StoreUnsafe(ref hash);
            return;
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<uint> wide = Vector256.WidenLower(values.ToVector256Unsafe());
            TOperator.Invoke(Vector256.LoadUnsafe(ref hash), Vector256.WidenLower(wide)).StoreUnsafe(ref hash);
            TOperator.Invoke(Vector256.LoadUnsafe(ref hash, 4), Vector256.WidenUpper(wide)).StoreUnsafe(ref hash, 4);
            return;
        }

        Vector128<uint> lower = Vector128.WidenLower(values);
        Vector128<uint> upper = Vector128.WidenUpper(values);
        TOperator.Invoke(Vector128.LoadUnsafe(ref hash), Vector128.WidenLower(lower)).StoreUnsafe(ref hash);
        TOperator.Invoke(Vector128.LoadUnsafe(ref hash, 2), Vector128.WidenUpper(lower)).StoreUnsafe(ref hash, 2);
        TOperator.Invoke(Vector128.LoadUnsafe(ref hash, 4), Vector128.WidenLower(upper)).StoreUnsafe(ref hash, 4);
        TOperator.Invoke(Vector128.LoadUnsafe(ref hash, 6), Vector128.WidenUpper(upper)).StoreUnsafe(ref hash, 6);
    }

    /// <summary>
    /// Gets the table entry of each hash: bits 16 and up, masked to the table length.
    /// </summary>
    /// <param name="hashes">The hashes.</param>
    /// <param name="mask">The table length minus one.</param>
    /// <param name="entries">The table entry of each hash.</param>
    private static void GetEntries(ReadOnlySpan<ulong> hashes, int mask, Span<int> entries)
    {
        ref ulong hash = ref MemoryMarshal.GetReference(hashes);
        ref int entry = ref MemoryMarshal.GetReference(entries);
        nuint length = (nuint)hashes.Length;
        nuint i = 0;

        // Each 64-bit lane is one hash. The masked entry is less than 2^31, so the narrow of two vectors to one vector of 32-bit lanes
        // keeps it, and each lane gives the scalar result.
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<ulong> maskVector = Vector512.Create((ulong)mask);
            for (; i + 16 <= length; i += 16)
            {
                Vector512<ulong> low = Vector512.ShiftRightLogical(Vector512.LoadUnsafe(ref hash, i), 16) & maskVector;
                Vector512<ulong> high = Vector512.ShiftRightLogical(Vector512.LoadUnsafe(ref hash, i + 8), 16) & maskVector;
                Vector512.Narrow(low, high).AsInt32().StoreUnsafe(ref entry, i);
            }
        }
        else if (Vector256.IsHardwareAccelerated)
        {
            Vector256<ulong> maskVector = Vector256.Create((ulong)mask);
            for (; i + 8 <= length; i += 8)
            {
                Vector256<ulong> low = Vector256.ShiftRightLogical(Vector256.LoadUnsafe(ref hash, i), 16) & maskVector;
                Vector256<ulong> high = Vector256.ShiftRightLogical(Vector256.LoadUnsafe(ref hash, i + 4), 16) & maskVector;
                Vector256.Narrow(low, high).AsInt32().StoreUnsafe(ref entry, i);
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            Vector128<ulong> maskVector = Vector128.Create((ulong)mask);
            for (; i + 4 <= length; i += 4)
            {
                Vector128<ulong> low = Vector128.ShiftRightLogical(Vector128.LoadUnsafe(ref hash, i), 16) & maskVector;
                Vector128<ulong> high = Vector128.ShiftRightLogical(Vector128.LoadUnsafe(ref hash, i + 2), 16) & maskVector;
                Vector128.Narrow(low, high).AsInt32().StoreUnsafe(ref entry, i);
            }
        }

        for (; i < length; i++)
        {
            Unsafe.Add(ref entry, i) = (int)((Unsafe.Add(ref hash, i) >> 16) & (ulong)mask);
        }
    }

    /// <summary>
    /// Allocates or grows both sample buffers while preserving the existing sample indices.
    /// </summary>
    /// <param name="newCapacity">The minimum number of sample slots to reserve.</param>
    /// <returns>The prepared sample storage.</returns>
    private SampleRows Grow(int newCapacity)
    {
        int byteCount = this.ByteRowCount;
        int shortCount = this.StaticPropertyCount + 1;
        SampleRows rows;
        if (this.sampleRows is { } existing)
        {
            // Keep the storage object stable while replacing either backing buffer. Callers can obtain fresh row views after a growth.
            int byteStride = existing.ByteStride;
            existing.Bytes = this.GrowRows(existing.Bytes, byteCount, newCapacity, ref byteStride);
            existing.ByteStride = byteStride;

            int shortStride = existing.ShortStride;
            existing.Shorts = this.GrowRows(existing.Shorts, shortCount, newCapacity, ref shortStride);
            existing.ShortStride = shortStride;
            rows = existing;
        }
        else
        {
            int byteStride = 0;
            int shortStride = 0;
            Buffer2D<byte> bytes = this.GrowRows<byte>(null, byteCount, newCapacity, ref byteStride);
            Buffer2D<ushort>? shorts = null;
            try
            {
                shorts = this.GrowRows<ushort>(null, shortCount, newCapacity, ref shortStride);
                rows = new SampleRows(bytes, byteStride, shorts, shortStride);
                this.sampleRows = rows;
            }
            catch
            {
                shorts?.Dispose();
                bytes.Dispose();
                throw;
            }
        }

        this.capacity = newCapacity;
        return rows;
    }

    /// <summary>
    /// Grows the property storage while keeping the sample indices in each row.
    /// </summary>
    /// <typeparam name="T">The row element type.</typeparam>
    /// <param name="rows">The current storage, or null before the first sample.</param>
    /// <param name="rowCount">The number of properties to store.</param>
    /// <param name="newCapacity">The minimum number of sample slots per property.</param>
    /// <param name="rowStride">The number of sample slots between properties, updated after a successful growth.</param>
    /// <returns>The storage for the requested capacity.</returns>
    private Buffer2D<T> GrowRows<T>(Buffer2D<T>? rows, int rowCount, int newCapacity, ref int rowStride)
        where T : unmanaged
    {
        if (rows is not null && rowStride >= newCapacity && rows.Height / (rowStride / rows.Width) >= rowCount)
        {
            return rows;
        }

        // A physical row holds at most one sample batch. A property can occupy many physical rows,
        // so growing the sample count adds rows without increasing the allocator's row alignment.
        int width = Math.Min(newCapacity, BatchSize);
        int blocks = ((newCapacity - 1) / width) + 1;
        int newStride = blocks * width;
        Buffer2D<T> replacement = this.allocator.Allocate2D<T>(width, blocks * rowCount);
        if (rows is not null)
        {
            // Copy logical property rows, with the memory group handling segment boundaries and the padding between properties.
            int count = this.DistinctSampleCount;
            if (count > 0)
            {
                rows.MemoryGroup.CopyTo(rowStride, replacement.MemoryGroup, newStride, count, rowCount);
            }

            rows.Dispose();
        }

        rowStride = newStride;
        return replacement;
    }

    /// <summary>
    /// Resizes the deduplication table and adds the distinct samples again.
    /// </summary>
    /// <remarks>
    /// The entries below the smaller of the old and new lengths stay in place, as a resized vector keeps them, and the new entries
    /// are unused. The samples then go into the table again in index order. A saturated sample does not go into the table. Each batch
    /// of samples copies its rows into the staging rows, so the hashes use the staging code.
    /// </remarks>
    /// <param name="rows">The prepared sample storage.</param>
    /// <param name="logSize">The base-two logarithm of the new table length.</param>
    /// <param name="batchWork">The work entries reserved for the channel.</param>
    /// <param name="hashes">The sample hashes reserved for the channel.</param>
    private void InitTable(SampleRows rows, int logSize, Span<int> batchWork, Span<ulong> hashes)
    {
        int size = 1 << logSize;
        if (this.tableLength == size)
        {
            return;
        }

        // Storage with enough entries keeps the table, so the kept entries stay in place. Only storage that is too short moves.
        int kept = Math.Min(size, this.tableLength);
        Span<uint> table = JxlScratchBuffer.Grow(this.allocator, ref this.tableOwner, ref this.tableCapacity, kept, size)[..size];
        table[kept..].Fill(UnusedEntry);
        this.tableLength = size;

        // The staging rows are empty, because each channel flushes its samples before the next PrepareForSamples call.
        Span<byte> stagedBytes = this.StagedBytes;
        Span<ushort> stagedShorts = this.StagedShorts;
        Span<int> firsts = batchWork[..BatchSize];
        Span<int> seconds = batchWork.Slice(BatchSize, BatchSize);
        int byteRowCount = this.ByteRowCount;
        int staticCount = this.StaticPropertyCount;
        int sampleCount = this.DistinctSampleCount;
        SampleRow<ushort> sampleCounts = this.GetCounts(rows);
        for (int start = 0; start < sampleCount; start += BatchSize)
        {
            int count = Math.Min(BatchSize, sampleCount - start);
            for (int row = 0; row < byteRowCount; row++)
            {
                SampleRow<byte> values = rows.GetByteRow(row);
                values.CopyTo(start, stagedBytes.Slice(row * BatchSize, count));
            }

            for (int row = 0; row < staticCount; row++)
            {
                rows.GetShortRow(row).CopyTo(start, stagedShorts.Slice(row * BatchSize, count));
            }

            this.HashStaged(stagedBytes, stagedShorts, count, hashes, firsts, seconds);
            for (int i = 0; i < count; i++)
            {
                if (sampleCounts[start + i] != ushort.MaxValue)
                {
                    AddToTable(table, firsts[i], seconds[i], start + i);
                }
            }
        }
    }

    /// <summary>
    /// Gets the two table entries of each staged sample.
    /// </summary>
    /// <remarks>
    /// The first hash is a multiply-add hash of the token and the bit count of each predictor, then the static properties, then the
    /// other properties. The second hash is a multiply-xor hash of the static properties, then the other properties, then the token
    /// and the bit count of each predictor. Each step combines one row into the hashes of all samples, so the hash order is the row
    /// order.
    /// </remarks>
    /// <param name="stagedBytes">The staging byte rows.</param>
    /// <param name="stagedShorts">The staging static property rows.</param>
    /// <param name="count">The number of staged samples.</param>
    /// <param name="hashes">The hash work entries, two parts of <see cref="BatchSize"/> entries.</param>
    /// <param name="firsts">The first table entry of each staged sample.</param>
    /// <param name="seconds">The second table entry of each staged sample.</param>
    private void HashStaged(
        ReadOnlySpan<byte> stagedBytes,
        ReadOnlySpan<ushort> stagedShorts,
        int count,
        Span<ulong> hashes,
        Span<int> firsts,
        Span<int> seconds)
    {
        int predictorCount = this.PredictorCount;
        int staticCount = this.StaticPropertyCount;
        int byteRowCount = this.ByteRowCount;
        int bitCountRow = predictorCount * BatchSize;

        Span<ulong> first = hashes[..count];
        first.Fill(FirstHashConstant);
        for (int i = 0, offset = 0; i < predictorCount; i++, offset += BatchSize)
        {
            Combine<FirstHashOperator>(first, stagedBytes.Slice(offset, count));
            Combine<FirstHashOperator>(first, stagedBytes.Slice(offset + bitCountRow, count));
        }

        for (int i = 0; i < staticCount; i++)
        {
            Combine<FirstHashOperator>(first, stagedShorts.Slice(i * BatchSize, count));
        }

        for (int row = 2 * predictorCount; row < byteRowCount; row++)
        {
            Combine<FirstHashOperator>(first, stagedBytes.Slice(row * BatchSize, count));
        }

        Span<ulong> second = hashes.Slice(BatchSize, count);
        second.Fill(SecondHashConstant);
        for (int i = 0; i < staticCount; i++)
        {
            Combine<SecondHashOperator>(second, stagedShorts.Slice(i * BatchSize, count));
        }

        for (int row = 2 * predictorCount; row < byteRowCount; row++)
        {
            Combine<SecondHashOperator>(second, stagedBytes.Slice(row * BatchSize, count));
        }

        for (int i = 0, offset = 0; i < predictorCount; i++, offset += BatchSize)
        {
            Combine<SecondHashOperator>(second, stagedBytes.Slice(offset, count));
            Combine<SecondHashOperator>(second, stagedBytes.Slice(offset + bitCountRow, count));
        }

        int mask = this.tableLength - 1;
        GetEntries(first, mask, firsts[..count]);
        GetEntries(second, mask, seconds[..count]);
    }

    /// <summary>
    /// Compares two staged samples in all staging rows.
    /// </summary>
    /// <param name="stagedBytes">The staging byte rows.</param>
    /// <param name="stagedShorts">The staging static property rows.</param>
    /// <param name="a">The first staged sample.</param>
    /// <param name="b">The second staged sample.</param>
    /// <returns>True when the tokens, the bit counts and the quantized properties are equal.</returns>
    private bool IsSameStagedSample(ReadOnlySpan<byte> stagedBytes, ReadOnlySpan<ushort> stagedShorts, int a, int b)
    {
        // The byte rows are the tokens, the bit counts and the properties that are not static, so one loop compares them all.
        int byteRowCount = this.ByteRowCount;
        for (int i = 0, offset = 0; i < byteRowCount; i++, offset += BatchSize)
        {
            if (stagedBytes[offset + a] != stagedBytes[offset + b])
            {
                return false;
            }
        }

        for (int i = 0, offset = 0; i < this.StaticPropertyCount; i++, offset += BatchSize)
        {
            if (stagedShorts[offset + a] != stagedShorts[offset + b])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Sorts the samples of a node by the values of one property row.
    /// </summary>
    /// <remarks>
    /// Two cursors find the pairs of samples on the wrong side of the position, as libjxl does, and each pair swaps in all rows. A
    /// cursor reads only the samples after it, and a swap moves only the samples before both cursors. So the pairs collect in batches,
    /// and each batch swaps one row at a time with the same result.
    /// </remarks>
    /// <typeparam name="T">The quantized property type.</typeparam>
    /// <param name="rows">The prepared sample storage.</param>
    /// <param name="values">The complete row of the split property. The swaps update it.</param>
    /// <param name="begin">The first sample of the node.</param>
    /// <param name="position">The first sample above the split after the sort.</param>
    /// <param name="end">The sample after the node.</param>
    /// <param name="value">The quantized split value.</param>
    /// <param name="lowers">The work entries for the first sample of each pair, <see cref="BatchSize"/> entries.</param>
    /// <param name="uppers">The work entries for the second sample of each pair, <see cref="BatchSize"/> entries.</param>
    private void SplitSamples<T>(
        SampleRows rows,
        SampleRow<T> values,
        int begin,
        int position,
        int end,
        int value,
        Span<int> lowers,
        Span<int> uppers)
        where T : unmanaged, IBinaryInteger<T>
    {
        // One cursor finds the next sample above the split before the position, the other the next sample at or below the split after
        // the position.
        int lower = begin;
        int upper = position;
        SampleRow<T> upperValues = values;
        do
        {
            int pairCount = 0;
            do
            {
                while (lower < position && int.CreateTruncating(values[lower]) <= value)
                {
                    lower++;
                }

                while (upper < end && int.CreateTruncating(upperValues[upper]) > value)
                {
                    upper++;
                }

                if (lower < position && upper < end)
                {
                    lowers[pairCount] = lower;
                    uppers[pairCount++] = upper;
                }

                lower++;
                upper++;
            }
            while (pairCount < BatchSize && lower < position && upper < end);

            this.SwapSamples(rows, lowers[..pairCount], uppers[..pairCount]);
        }
        while (lower < position && upper < end);
    }

    /// <summary>
    /// Swaps pairs of samples in all rows, one row at a time.
    /// </summary>
    /// <param name="rows">The prepared sample storage.</param>
    /// <param name="lowers">The first sample of each pair.</param>
    /// <param name="uppers">The second sample of each pair.</param>
    private void SwapSamples(SampleRows rows, ReadOnlySpan<int> lowers, ReadOnlySpan<int> uppers)
    {
        if (lowers.IsEmpty)
        {
            return;
        }

        // The count row is the last 16-bit row, so the 16-bit loop swaps the counts too.
        for (int row = 0; row < this.ByteRowCount; row++)
        {
            Swap(rows.GetByteRow(row), lowers, uppers);
        }

        for (int row = 0; row <= this.StaticPropertyCount; row++)
        {
            Swap(rows.GetShortRow(row), lowers, uppers);
        }
    }

    /// <summary>
    /// Counts the signed and absolute values of one sampled property. Both histograms clamp to the same range before quantization.
    /// </summary>
    public readonly ref struct PropertyHistogram
    {
        /// <summary>The bins of the signed samples.</summary>
        private readonly Span<uint> signed;

        /// <summary>The bins of the absolute samples.</summary>
        private readonly Span<uint> absolute;

        /// <summary>
        /// Initializes a new instance of the <see cref="PropertyHistogram"/> struct over cleared storage.
        /// </summary>
        /// <param name="storage">Storage for exactly two histograms.</param>
        public PropertyHistogram(Span<uint> storage)
        {
            this.signed = storage[..SampleHistogramLength];
            this.absolute = storage[SampleHistogramLength..];
        }

        /// <summary>Gets the counts of the signed samples.</summary>
        public ReadOnlySpan<uint> Signed => this.signed;

        /// <summary>Gets the counts of the absolute samples.</summary>
        public ReadOnlySpan<uint> Absolute => this.absolute;

        /// <summary>Adds the sample and its absolute value to their histograms.</summary>
        /// <param name="sample">The sample before clamping.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Add(int sample)
        {
            // The absolute value uses the same wrapping math as the old sample conversion. int.MinValue remains negative.
            this.signed[Math.Clamp(sample, -SampleRange, SampleRange) + SampleRange]++;
            this.absolute[Math.Clamp(Numerics.Abs(sample), -SampleRange, SampleRange) + SampleRange]++;
        }
    }

    /// <summary>
    /// Views the samples of one property or predictor across the backing memory segments.
    /// </summary>
    /// <remarks>
    /// The cache holds the current contiguous run. Sequential operations take one span per run, and indexed
    /// operations reuse the run until they cross a segment boundary.
    /// </remarks>
    /// <typeparam name="T">The sample element type.</typeparam>
    public ref struct SampleRow<T>
        where T : unmanaged
    {
        /// <summary>The backing 2D storage shared by all property rows of this element type.</summary>
        private readonly Buffer2D<T> rows;

        /// <summary>The first physical row owned by this logical property row.</summary>
        private readonly int firstRow;

        /// <summary>The number of consecutive physical rows owned by this logical property row.</summary>
        private readonly int physicalRowsPerProperty;

        /// <summary>The number of samples stored in each physical row.</summary>
        private readonly int rowWidth;

        /// <summary>The contiguous run containing the last visited sample.</summary>
        private Span<T> segment;

        /// <summary>The first sample index of the cached run relative to the property.</summary>
        private int segmentStart;

        /// <summary>
        /// Initializes a new instance of the <see cref="SampleRow{T}"/> struct.
        /// </summary>
        /// <param name="rows">The 2D sample storage allocated by <see cref="PrepareForSamples"/>.</param>
        /// <param name="row">The logical property row.</param>
        /// <param name="rowStride">The number of sample slots between property rows.</param>
        public SampleRow(Buffer2D<T> rows, int row, int rowStride)
        {
            // GrowRows allocates rows with Width = min(capacity, BatchSize) and sets rowStride = blocks * Width,
            // so rowStride / Width is always the exact count of physical rows owned by each logical property row.
            this.rows = rows;
            this.rowWidth = rows.Width;
            this.physicalRowsPerProperty = rowStride / this.rowWidth;
            this.firstRow = row * this.physicalRowsPerProperty;
            this.segment = default;
            this.segmentStart = 0;

            this.MoveToSegment(0);
        }

        /// <summary>
        /// Gets a reference to the value of one sample.
        /// </summary>
        /// <param name="sample">The sample index within the property.</param>
        /// <returns>The value in the backing storage.</returns>
        public ref T this[int sample]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                if ((uint)(sample - this.segmentStart) >= (uint)this.segment.Length)
                {
                    this.MoveToSegment(sample);
                }

                return ref this.segment[sample - this.segmentStart];
            }
        }

        /// <summary>
        /// Gets the next contiguous part of a sample range.
        /// </summary>
        /// <param name="start">The first sample to read.</param>
        /// <param name="length">The number of samples still needed.</param>
        /// <returns>The portion of the range in the current segment.</returns>
        public Span<T> GetSpan(int start, int length)
        {
            if ((uint)(start - this.segmentStart) >= (uint)this.segment.Length)
            {
                this.MoveToSegment(start);
            }

            Span<T> remaining = this.segment[(start - this.segmentStart)..];
            return remaining[..Math.Min(remaining.Length, length)];
        }

        /// <summary>
        /// Copies a consecutive range of samples into a staging row.
        /// </summary>
        /// <param name="start">The first sample to copy.</param>
        /// <param name="destination">The destination span. Its length is the number of samples to copy.</param>
        public void CopyTo(int start, Span<T> destination)
        {
            while (!destination.IsEmpty)
            {
                ReadOnlySpan<T> source = this.GetSpan(start, destination.Length);
                source.CopyTo(destination);
                start += source.Length;
                destination = destination[source.Length..];
            }
        }

        /// <summary>
        /// Loads the contiguous block of physical rows that contains the requested sample.
        /// </summary>
        /// <param name="sample">The sample index outside the cached segment.</param>
        private void MoveToSegment(int sample)
        {
            // Convert the sample index to its physical row within this property.
            // Request all contiguous rows from that physical row, then clamp to this property so the span stops before the next property.
            int rowOffset = sample / this.rowWidth;
            int remainingRows = this.physicalRowsPerProperty - rowOffset;
            Span<T> contiguous = this.rows.DangerousGetRows(this.firstRow + rowOffset, out int availableRows);
            int clampedRows = Math.Min(availableRows, remainingRows);

            this.segmentStart = rowOffset * this.rowWidth;
            this.segment = contiguous[..(clampedRows * this.rowWidth)];
        }
    }

    /// <summary>
    /// The step of the first sample hash: the hash times <see cref="FirstHashConstant"/>, plus the value.
    /// </summary>
    /// <remarks>Each lane does the scalar step with 64-bit wraparound, so each lane gives the scalar result.</remarks>
    private readonly struct FirstHashOperator : IHashOperator
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ulong Invoke(ulong hash, ulong value) => (hash * FirstHashConstant) + value;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<ulong> Invoke(Vector128<ulong> hash, Vector128<ulong> value) => (hash * FirstHashConstant) + value;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<ulong> Invoke(Vector256<ulong> hash, Vector256<ulong> value) => (hash * FirstHashConstant) + value;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<ulong> Invoke(Vector512<ulong> hash, Vector512<ulong> value) => (hash * FirstHashConstant) + value;
    }

    /// <summary>
    /// The step of the second sample hash: the hash times <see cref="SecondHashConstant"/>, then exclusive-or the value.
    /// </summary>
    /// <remarks>Each lane does the scalar step with 64-bit wraparound, so each lane gives the scalar result.</remarks>
    private readonly struct SecondHashOperator : IHashOperator
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ulong Invoke(ulong hash, ulong value) => (hash * SecondHashConstant) ^ value;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<ulong> Invoke(Vector128<ulong> hash, Vector128<ulong> value) => (hash * SecondHashConstant) ^ value;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<ulong> Invoke(Vector256<ulong> hash, Vector256<ulong> value) => (hash * SecondHashConstant) ^ value;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<ulong> Invoke(Vector512<ulong> hash, Vector512<ulong> value) => (hash * SecondHashConstant) ^ value;
    }

    /// <summary>
    /// Owns the two buffers for a prepared sample set.
    /// </summary>
    /// <remarks>Preparing the first channel creates both buffers. Later channels reuse this object and may replace the buffers.</remarks>
    public sealed class SampleRows : IDisposable
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="SampleRows"/> class.
        /// </summary>
        /// <param name="bytes">The allocated byte storage.</param>
        /// <param name="byteStride">The stride of the byte rows.</param>
        /// <param name="shorts">The allocated 16-bit storage.</param>
        /// <param name="shortStride">The stride of the 16-bit rows.</param>
        public SampleRows(Buffer2D<byte> bytes, int byteStride, Buffer2D<ushort> shorts, int shortStride)
        {
            this.Bytes = bytes;
            this.ByteStride = byteStride;
            this.Shorts = shorts;
            this.ShortStride = shortStride;
        }

        /// <summary>
        /// Gets or sets the bytes of the tokens, extra bit counts and non-static properties.
        /// </summary>
        public Buffer2D<byte> Bytes { get; set; }

        /// <summary>
        /// Gets or sets the values of the static properties and the counts.
        /// </summary>
        public Buffer2D<ushort> Shorts { get; set; }

        /// <summary>Gets or sets the number of sample slots between consecutive byte rows.</summary>
        public int ByteStride { get; set; }

        /// <summary>Gets or sets the number of sample slots between consecutive 16-bit rows.</summary>
        public int ShortStride { get; set; }

        /// <summary>
        /// Gets a view of one byte row across the backing segments.
        /// </summary>
        /// <param name="row">The logical byte row.</param>
        /// <returns>The row in sample order.</returns>
        public SampleRow<byte> GetByteRow(int row) => new(this.Bytes, row, this.ByteStride);

        /// <summary>
        /// Gets a view of one 16-bit row across the backing segments.
        /// </summary>
        /// <param name="row">The logical 16-bit row.</param>
        /// <returns>The row in sample order.</returns>
        public SampleRow<ushort> GetShortRow(int row) => new(this.Shorts, row, this.ShortStride);

        /// <inheritdoc/>
        public void Dispose()
        {
            this.Shorts.Dispose();
            this.Bytes.Dispose();
        }
    }
}
