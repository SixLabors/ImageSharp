// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Numerics.Tensors;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Formats.Jxl.Components.Decoder;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;

/// <summary>
/// Computes the VarDCT coefficient orders, their permutation tokens and the block context map, as the libjxl encoder does.
/// </summary>
/// <remarks>
/// <para>
/// One instance serves every area and pass of a frame. The caller owns the zero counts: one count set of <see cref="CountSetLength"/>
/// counts, cleared before each area. Call <see cref="AddBlock"/> for the first block of each counted transform, then
/// <see cref="ComputeOrders"/> for each pass. The orders move coefficient positions with more zeros to the end of the scan.
/// </para>
/// <para>
/// A strategy map has one byte for each 8x8 block: the raw strategy shifted left by one, with bit zero set on the first block
/// of each transform. Every block that a transform covers holds the strategy of that transform. This is the libjxl layout.
/// </para>
/// </remarks>
internal sealed class JxlCoefficientOrderEncoder
{
    /// <summary>
    /// The length of a pass order table: all 13 families with their 3 components, in 64-coefficient units times 64.
    /// </summary>
    public const int OrderTableLength = OrderTableBlocks * CoefficientBlockArea;

    /// <summary>
    /// The largest block context map that <see cref="TryFindBlockContextMap"/> writes: 3 components, 13 families, 2 quantization segments.
    /// </summary>
    public const int MaximumQuantizationContextMapLength = 3 * JxlCoefficientOrder.OrderCount * MaximumQuantizationSegments;

    /// <summary>
    /// The largest number of quantization field thresholds that <see cref="TryFindBlockContextMap"/> writes.
    /// </summary>
    public const int MaximumQuantizationThresholds = MaximumQuantizationSegments - 1;

    /// <summary>
    /// The largest number of luma DC thresholds that <see cref="ComputeJpegBlockContextMap"/> writes.
    /// </summary>
    public const int MaximumJpegDcThresholds = 7;

    /// <summary>
    /// The largest block context map that <see cref="ComputeJpegBlockContextMap"/> writes: 3 components, 13 families, 8 DC buckets.
    /// </summary>
    public const int MaximumJpegContextMapLength = 3 * JxlCoefficientOrder.OrderCount * (MaximumJpegDcThresholds + 1);

    /// <summary>
    /// The number of JPEG luma DC histogram bins. JPEG DC values are from -1024 to 1023.
    /// </summary>
    public const int JpegDcBinCount = 2048;

    /// <summary>
    /// The number of 64-coefficient units in a pass order table.
    /// </summary>
    private const int OrderTableBlocks = 6156;

    /// <summary>
    /// The number of coefficients in one 8x8 block.
    /// </summary>
    private const int CoefficientBlockArea = 64;

    /// <summary>
    /// The number of raw quantization field values, from 1 to 256.
    /// </summary>
    private const int QuantizationValueCount = 256;

    /// <summary>
    /// The largest number of quantization field segments of the libjxl search. It splits the field in at most two segments.
    /// </summary>
    private const int MaximumQuantizationSegments = 2;

    /// <summary>
    /// The highest effort that uses the libjxl speed tier Falcon or faster. Those tiers use only the DCT8 order family.
    /// </summary>
    private const int FalconEffort = 3;

    /// <summary>
    /// The highest effort that uses the libjxl speed tier Squirrel or faster. When only the DCT8 order can change, those tiers count
    /// about half of the transforms.
    /// </summary>
    private const int SquirrelEffort = 7;

    /// <summary>
    /// The largest value of the upper 32 random bits that selects a transform: (2^32 - 1) * 0.5, truncated to an integer.
    /// </summary>
    private const ulong SampleThreshold = (ulong)(uint.MaxValue * .5D);

    /// <summary>
    /// The start of each family in one count set: the zero counts of its 3 components, then the number of counted transforms. Unused
    /// for families that cannot change.
    /// </summary>
    private readonly InlineArray13<int> countOffsets;

    /// <summary>
    /// Initializes a new instance of the <see cref="JxlCoefficientOrderEncoder"/> class for one frame.
    /// </summary>
    /// <param name="customizableOrders">
    /// The order families that can change in any area of the frame: the union of the masks from <see cref="ComputeUsedOrders"/>.
    /// </param>
    public JxlCoefficientOrderEncoder(uint customizableOrders)
    {
        // Counts are needed only for the families that can change. Each one holds 3 components of its order size, then the number of
        // counted transforms.
        int length = 0;
        ReadOnlySpan<byte> representatives = JxlCoefficientOrder.OrderFamilyStrategies;
        for (int family = 0; family < JxlCoefficientOrder.OrderCount; family++)
        {
            if ((customizableOrders & (1U << family)) != 0)
            {
                this.countOffsets[family] = length;
                length += (3 * JxlCoefficientOrder.GetCoefficientOrderSize(representatives[family])) + 1;
            }
        }

        this.CountSetLength = length;
    }

    /// <summary>
    /// Gets the offsets of each component order in 64-coefficient units, in family-major, X, Y, B order. The last entry is the table end.
    /// </summary>
    private static ReadOnlySpan<ushort> OrderOffsets =>
    [
        0, 1, 2, 3, 4, 5, 6, 10, 14, 18,
        34, 50, 66, 68, 70, 72, 76, 80, 84, 92,
        100, 108, 172, 236, 300, 332, 364, 396, 652, 908,
        1164, 1292, 1420, 1548, 2572, 3596, 4620, 5132, 5644, OrderTableBlocks
    ];

    /// <summary>
    /// Gets the number of counts of one count set: the zero counts and the transform count of each family that can change. It is 0
    /// when no family can change.
    /// </summary>
    public int CountSetLength { get; }

    /// <summary>
    /// Gets the offset of one component order in a pass order table of <see cref="OrderTableLength"/> entries.
    /// </summary>
    /// <param name="family">The order family, from 0 to 12.</param>
    /// <param name="component">The component in X, Y, B order.</param>
    /// <returns>The offset of the first scan position of that order.</returns>
    public static int GetOrderOffset(int family, int component) => OrderOffsets[(3 * family) + component] * CoefficientBlockArea;

    /// <summary>
    /// Finds the order families that the transforms use, and the families that the encoder can change.
    /// </summary>
    /// <remarks>
    /// At effort 3 and lower, libjxl uses only DCT8, so both masks are one. Families of transforms larger than 32x32 never
    /// change. A frame smaller than 5x5 blocks in both directions uses only the default orders.
    /// </remarks>
    /// <param name="effort">The encoding effort, from 1 to 10.</param>
    /// <param name="strategies">The strategy map of the frame, or of one DC group in the streaming mode.</param>
    /// <param name="customizableOrders">The order families that the encoder can change.</param>
    /// <returns>The order families that the transforms use.</returns>
    public static uint ComputeUsedOrders(int effort, Buffer2DRegion<byte> strategies, out uint customizableOrders)
    {
        if (effort <= FalconEffort)
        {
            customizableOrders = 1;
            return 1;
        }

        uint used = 0;
        ReadOnlySpan<byte> families = JxlCoefficientOrder.StrategyOrderFamilies;
        for (int y = 0; y < strategies.Height; y++)
        {
            ReadOnlySpan<byte> row = strategies.DangerousGetRowSpan(y);

            // Rows hold long runs of equal bytes: one value for each DCT8 block, and the same value across a large transform.
            // The vectorized IndexOfAnyExcept skips each run, so only the first byte of a run sets its family bit.
            while (!row.IsEmpty)
            {
                byte packed = row[0];
                used |= 1U << families[packed >> 1];
                int next = row.IndexOfAnyExcept(packed);
                row = next < 0 ? [] : row[next..];
            }
        }

        // Families 0 to 6 hold the transforms up to 32x32. Larger transforms keep their default orders.
        customizableOrders = strategies.Width < 5 && strategies.Height < 5 ? 0 : used & 0x7F;
        return used;
    }

    /// <summary>
    /// Returns whether the zero counts use only a sample of the transforms.
    /// </summary>
    /// <remarks>When only the DCT8 order can change at effort 7 and lower, libjxl counts about half of the transforms.</remarks>
    /// <param name="effort">The encoding effort, from 1 to 10.</param>
    /// <param name="customizableOrders">The order families that can change, from <see cref="ComputeUsedOrders"/>.</param>
    /// <returns><see langword="true"/> when <see cref="SampleBlock"/> selects only some transforms.</returns>
    public static bool UsesBlockSampling(int effort, uint customizableOrders) => effort <= SquirrelEffort && customizableOrders == 1;

    /// <summary>
    /// Advances the block sampler. Returns whether the zero counts include the next transform.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Call this method for the first block of every transform of the frame, or of one DC group in the streaming mode. Call it group
    /// by group, and in raster order in each group. Also call it for a transform whose order family cannot change. The sampled
    /// transforms depend on this call order, as in libjxl.
    /// </para>
    /// <para>
    /// In libjxl, each pass has its own sampler. All these samplers start in the same state, so they select the same transforms. Thus
    /// one sampler can decide for all passes.
    /// </para>
    /// </remarks>
    /// <param name="random">The sampler of the frame or of the DC group, created with the increment 0.</param>
    /// <returns><see langword="true"/> when the upper 32 bits of the next value are at most half of <see cref="uint.MaxValue"/>.</returns>
    public static bool SampleBlock(ref JxlXorShift128Plus random) => (random.Next() >> 32) <= SampleThreshold;

    /// <summary>
    /// Counts the zero values that one counted transform reads. The counts go to the order family of the transform.
    /// </summary>
    /// <remarks>
    /// Call this method only for a counted transform whose order family can change. The last count of the family is the number of
    /// counted transforms. <see cref="ComputeOrders"/> uses it for the positions outside a pass.
    /// </remarks>
    /// <param name="zeroCounts">One count set of <see cref="CountSetLength"/> counts.</param>
    /// <param name="strategy">The raw strategy of the transform, from 0 to 26.</param>
    /// <param name="x">The X values that the transform counts, in the coefficient layout of its order family.</param>
    /// <param name="y">The Y values that the transform counts, in the coefficient layout of its order family.</param>
    /// <param name="b">The B values that the transform counts, in the coefficient layout of its order family.</param>
    public void AddBlock(Span<long> zeroCounts, byte strategy, ReadOnlySpan<int> x, ReadOnlySpan<int> y, ReadOnlySpan<int> b)
    {
        int family = JxlCoefficientOrder.StrategyOrderFamilies[strategy];
        int size = JxlCoefficientOrder.GetCoefficientOrderSize(strategy);
        Span<long> counts = zeroCounts.Slice(this.countOffsets[family], (3 * size) + 1);
        CountZeros(x, counts[..size]);
        CountZeros(y, counts.Slice(size, size));
        CountZeros(b, counts.Slice(2 * size, size));
        counts[3 * size]++;
    }

    /// <summary>
    /// Computes the orders of one pass from the zero counts of one area.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each order is the natural order, stably sorted by the zero count of each position divided by the square root of the
    /// order size. The lowest-frequency positions stay first. A family whose sorted orders equal the natural orders for all
    /// 3 components is not sent. A used family that cannot change gets the natural order. Families of earlier frames or
    /// passes keep their orders.
    /// </para>
    /// <para>
    /// libjxl counts the zeros of the split coefficients of a pass. A split value outside the pass is zero, so each counted transform
    /// counts a zero there. Thus the count of a position outside the pass region is the number of counted transforms, and the count of
    /// a position inside it is the zero count of the whole coefficients. The region is the rectangle of the upper limit without the
    /// rectangle of the lower limit. Limit n is n * columns by n * rows coefficients at the start of the coefficient layout of a
    /// transform that covers columns by rows blocks, with columns at least rows. The limits 0 and 8 cover the whole layout, so the
    /// counts are used as they are.
    /// </para>
    /// </remarks>
    /// <param name="zeroCounts">One count set of <see cref="CountSetLength"/> counts.</param>
    /// <param name="usedOrders">The order families that the transforms of the area use.</param>
    /// <param name="customizableOrders">The order families that can change in the area.</param>
    /// <param name="lowerLimit">The frequency limit of the earlier passes: 0, or the lower limit of the pass of a progressive frame.</param>
    /// <param name="upperLimit">The frequency limit of the pass: 8, or the upper limit of the pass of a progressive frame.</param>
    /// <param name="previousUsedOrders">The used order families of the earlier areas. Their orders do not change.</param>
    /// <param name="allUsedOrders">The sent order families of this pass. The families sent by this call are added.</param>
    /// <param name="orders">The pass order table of <see cref="OrderTableLength"/> scan positions.</param>
    /// <param name="keys">Scratch for the sort keys of the largest used order.</param>
    /// <param name="natural">Scratch for the natural order of the largest used order.</param>
    /// <param name="cancellationToken">The token checked for each family.</param>
    public void ComputeOrders(
        ReadOnlySpan<long> zeroCounts,
        uint usedOrders,
        uint customizableOrders,
        int lowerLimit,
        int upperLimit,
        uint previousUsedOrders,
        ref uint allUsedOrders,
        Span<uint> orders,
        Span<ulong> keys,
        Span<uint> natural,
        CancellationToken cancellationToken)
    {
        uint currentUsedOrders = customizableOrders;
        uint pending = usedOrders & ~previousUsedOrders & ~allUsedOrders;
        if (pending == 0)
        {
            allUsedOrders |= currentUsedOrders;
            return;
        }

        ReadOnlySpan<byte> representatives = JxlCoefficientOrder.OrderFamilyStrategies;
        for (int family = 0; family < JxlCoefficientOrder.OrderCount; family++)
        {
            uint bit = 1U << family;
            if ((bit & pending) == 0)
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            byte strategy = representatives[family];
            int size = JxlCoefficientOrder.GetCoefficientOrderSize(strategy);
            Span<uint> familyNatural = natural[..size];
            JxlCoefficientOrder.WriteNaturalCoefficientOrder(strategy, familyNatural, cancellationToken);

            // A used order that is not sent must be the natural order, because the decoder uses the natural order for it.
            if ((bit & currentUsedOrders) == 0)
            {
                for (int component = 0; component < 3; component++)
                {
                    familyNatural.CopyTo(orders.Slice(GetOrderOffset(family, component), size));
                }

                continue;
            }

            // libjxl computes 1 / sqrt(size) in double and stores it as float. The zero count is quantized with this factor,
            // so positions with similar counts keep their natural order and the permutation is cheaper to code.
            float inverseSquareRoot = (float)(1D / Math.Sqrt(size));
            int lowestFrequencyCount = size / CoefficientBlockArea;
            bool isNondefault = false;

            // The pass region in the layout of the family. All strategies of a family have the same longer and shorter side. A layout
            // row has 8 * columns values, a power of two, so a shift and a mask give the row and the column of a position.
            int columns = Math.Max(JxlCoefficientOrder.StrategyWidths[strategy], JxlCoefficientOrder.StrategyHeights[strategy]);
            int rows = Math.Min(JxlCoefficientOrder.StrategyWidths[strategy], JxlCoefficientOrder.StrategyHeights[strategy]);
            int rowShift = BitOperations.Log2((uint)(8 * columns));
            int columnMask = (8 * columns) - 1;
            int lowerRows = rows * lowerLimit;
            int lowerColumns = columns * lowerLimit;
            int upperRows = rows * upperLimit;
            int upperColumns = columns * upperLimit;
            ReadOnlySpan<long> familyCounts = zeroCounts.Slice(this.countOffsets[family], (3 * size) + 1);
            long transformCount = familyCounts[3 * size];
            for (int component = 0; component < 3; component++)
            {
                ReadOnlySpan<long> counts = familyCounts.Slice(component * size, size);
                Span<ulong> componentKeys = keys[..size];

                // libjxl sets the count of each lowest-frequency position to -1. Then -1 / sqrt(size) + 0.1 truncates to zero,
                // so those positions get the count zero here. They are the first natural positions, so they stay first.
                for (int i = 0; i < lowestFrequencyCount; i++)
                {
                    componentKeys[i] = (ulong)i;
                }

                for (int i = lowestFrequencyCount; i < size; i++)
                {
                    int position = (int)familyNatural[i];
                    int row = position >> rowShift;
                    int column = position & columnMask;
                    bool inPass = row < upperRows && column < upperColumns && (row >= lowerRows || column >= lowerColumns);
                    long zeroCount = inPass ? counts[position] : transformCount;
                    ulong count = (ulong)((zeroCount * inverseSquareRoot) + .1F);
                    componentKeys[i] = (count << 16) | (uint)i;
                }

                // The low 16 bits hold the natural index. The largest order (256x256) has 65536 indices, so they fit, and every key
                // is unique. An unstable sort then gives the stable order.
                componentKeys.Sort();
                Span<uint> order = orders.Slice(GetOrderOffset(family, component), size);
                for (int i = 0; i < size; i++)
                {
                    uint position = familyNatural[(int)(componentKeys[i] & 0xFFFF)];
                    order[i] = position;
                    isNondefault |= position != familyNatural[i];
                }
            }

            if (!isNondefault)
            {
                currentUsedOrders &= ~bit;
            }
        }

        allUsedOrders |= currentUsedOrders;
    }

    /// <summary>
    /// Gets the largest number of permutation tokens that <see cref="TokenizeOrders"/> writes for the sent order families.
    /// </summary>
    /// <param name="sentOrders">The sent order families of the pass.</param>
    /// <returns>The token capacity: for each family and component, one length token and one token for each nonfixed position.</returns>
    public static int GetMaximumTokenCount(uint sentOrders)
    {
        int count = 0;
        ReadOnlySpan<byte> representatives = JxlCoefficientOrder.OrderFamilyStrategies;
        for (int family = 0; family < JxlCoefficientOrder.OrderCount; family++)
        {
            if ((sentOrders & (1U << family)) != 0)
            {
                int size = JxlCoefficientOrder.GetCoefficientOrderSize(representatives[family]);
                count += 3 * (1 + size - (size / CoefficientBlockArea));
            }
        }

        return count;
    }

    /// <summary>
    /// Converts the sent orders of a pass to permutation tokens.
    /// </summary>
    /// <remarks>
    /// For each sent family and each component, the scan positions become natural-order indices. Their Lehmer code after the
    /// fixed lowest-frequency prefix is sent without its trailing zeros. The first token is the number of sent digits, with
    /// the context of the order size. Each digit uses the context of the preceding digit. A context is the bit length of its
    /// value, limited to 7. The writer codes all tokens with one entropy code of 8 contexts, and writes nothing when no
    /// family is sent.
    /// </remarks>
    /// <param name="sentOrders">The sent order families of the pass.</param>
    /// <param name="orders">The pass order table.</param>
    /// <param name="scratch">
    /// Scratch for the natural order, its inverse, the Lehmer code and the Fenwick tree of the largest sent order: 4 times the
    /// <see cref="GetMaximumOrderSize"/> of the sent orders, plus one.
    /// </param>
    /// <param name="values">The token values, at least <see cref="GetMaximumTokenCount"/> long.</param>
    /// <param name="contexts">The token contexts, from 0 to 7, with the same length.</param>
    /// <param name="cancellationToken">The token checked for each family.</param>
    /// <returns>The number of tokens written.</returns>
    public static int TokenizeOrders(
        uint sentOrders,
        ReadOnlySpan<uint> orders,
        Span<uint> scratch,
        Span<uint> values,
        Span<uint> contexts,
        CancellationToken cancellationToken)
    {
        if (sentOrders == 0)
        {
            return 0;
        }

        // The scratch holds the natural order, its inverse, the Lehmer code and the Fenwick tree of the largest sent order.
        int maximumSize = GetMaximumOrderSize(sentOrders);
        ReadOnlySpan<byte> representatives = JxlCoefficientOrder.OrderFamilyStrategies;
        int tokenCount = 0;
        for (int family = 0; family < JxlCoefficientOrder.OrderCount; family++)
        {
            if ((sentOrders & (1U << family)) == 0)
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            byte strategy = representatives[family];
            int size = JxlCoefficientOrder.GetCoefficientOrderSize(strategy);
            int skip = size / CoefficientBlockArea;
            Span<uint> natural = scratch[..size];
            Span<uint> inverse = scratch.Slice(maximumSize, size);
            Span<uint> code = scratch.Slice(2 * maximumSize, size);
            Span<uint> tree = scratch.Slice(3 * maximumSize, size + 1);
            JxlCoefficientOrder.WriteNaturalCoefficientOrder(strategy, natural, cancellationToken);
            for (int i = 0; i < size; i++)
            {
                inverse[(int)natural[i]] = (uint)i;
            }

            for (int component = 0; component < 3; component++)
            {
                ReadOnlySpan<uint> order = orders.Slice(GetOrderOffset(family, component), size);
                for (int i = 0; i < size; i++)
                {
                    code[i] = inverse[(int)order[i]];
                }

                tokenCount += TokenizePermutation(code, tree, skip, values[tokenCount..], contexts[tokenCount..]);
            }
        }

        return tokenCount;
    }

    /// <summary>
    /// Converts one permutation to permutation tokens: the number of sent Lehmer digits after the skipped prefix, then the digits.
    /// </summary>
    /// <remarks>
    /// The Lehmer code is sent without its trailing zeros. The first token has the context of the permutation size. Each digit has the
    /// context of the preceding digit. A context is the bit length of its value, limited to 7. The coefficient orders and the TOC
    /// permutation of a frame use these tokens with one entropy code of <see cref="JxlPermutation.ContextCount"/> contexts.
    /// </remarks>
    /// <param name="permutation">The permutation of 0 to n-1. This method replaces it with its Lehmer code.</param>
    /// <param name="tree">The Fenwick tree scratch of n+1 entries.</param>
    /// <param name="skip">The number of leading digits that the decoder knows. They are not sent.</param>
    /// <param name="values">The token values, at least n + 1 - skip long.</param>
    /// <param name="contexts">The token contexts, from 0 to 7, with the same length.</param>
    /// <returns>The number of tokens written.</returns>
    public static int TokenizePermutation(Span<uint> permutation, Span<uint> tree, int skip, Span<uint> values, Span<uint> contexts)
    {
        ComputeLehmerCode(permutation, tree);
        int end = permutation.Length;
        while (end > skip && permutation[end - 1] == 0)
        {
            end--;
        }

        int tokenCount = 0;
        values[tokenCount] = (uint)(end - skip);
        contexts[tokenCount++] = GetPermutationContext((uint)permutation.Length);
        uint last = 0;
        for (int i = skip; i < end; i++)
        {
            values[tokenCount] = permutation[i];
            contexts[tokenCount++] = GetPermutationContext(last);
            last = permutation[i];
        }

        return tokenCount;
    }

    /// <summary>
    /// Finds the block context map that splits the blocks by order family and quantization field, at effort 4 and higher.
    /// </summary>
    /// <remarks>
    /// <para>
    /// libjxl keeps the default map below effort 4 and for frames with fewer than 1024 * distance blocks. Frames with at least
    /// 8192 * distance blocks split the quantization field in two segments of equal block count. Each family and segment
    /// pair is a cluster. The smallest clusters merge into the next smallest until at most
    /// clamp(blocks / (1024 * distance) / 2, 2, 9) clusters remain. Chroma uses the luma clusters, clamped to at most
    /// clamp(blocks / (1024 * distance) / 3, 1, 5) contexts.
    /// </para>
    /// <para>
    /// The cluster sort is stable here. libjxl uses an unstable sort, so its merge order of clusters with equal counts
    /// depends on the standard library. The DC thresholds stay empty.
    /// </para>
    /// </remarks>
    /// <param name="effort">The encoding effort, from 1 to 10.</param>
    /// <param name="distance">The perceptual distance of the frame, at least 0.01 as libjxl clamps it at its boundary.</param>
    /// <param name="rawQuantizationField">
    /// The raw quantization field, from 1 to 256 on every block, including covered blocks. This is the whole frame, or the first DC
    /// group in the streaming mode.
    /// </param>
    /// <param name="strategies">The strategy map of the same blocks.</param>
    /// <param name="allocator">The allocator for the occurrence counts.</param>
    /// <param name="quantizationThresholds">The quantization field thresholds, at least <see cref="MaximumQuantizationThresholds"/> long.</param>
    /// <param name="thresholdCount">The number of thresholds written.</param>
    /// <param name="contextMap">
    /// The block context map, at least <see cref="MaximumQuantizationContextMapLength"/> long. The written length is
    /// 3 * 13 * (thresholdCount + 1), in the decoder layout: component (Y, X, B), family, then quantization segment.
    /// </param>
    /// <param name="contextCount">The number of block contexts of the map.</param>
    /// <returns><see langword="true"/> when the frame uses the written map; <see langword="false"/> when it keeps the default map.</returns>
    public static bool TryFindBlockContextMap(
        int effort,
        float distance,
        Buffer2DRegion<int> rawQuantizationField,
        Buffer2DRegion<byte> strategies,
        MemoryAllocator allocator,
        Span<uint> quantizationThresholds,
        out int thresholdCount,
        Span<byte> contextMap,
        out int contextCount)
    {
        thresholdCount = 0;
        contextCount = 0;
        if (effort <= FalconEffort)
        {
            return false;
        }

        // libjxl converts these float products to integers with truncation.
        ulong total = (ulong)rawQuantizationField.Width * (ulong)rawQuantizationField.Height;
        ulong sizeForContextModel = (ulong)((1 << 10) * distance);
        if (total < sizeForContextModel)
        {
            return false;
        }

        // The first 13 * 256 counts hold the quantization histogram of each family. The last 256 hold their sum.
        const int histogramLength = JxlCoefficientOrder.OrderCount * QuantizationValueCount;
        using IMemoryOwner<long> histogramOwner = allocator.Allocate<long>(histogramLength + QuantizationValueCount, AllocationOptions.Clean);
        Span<long> familyCounts = histogramOwner.Memory.Span[..histogramLength];
        Span<long> quantizationCounts = histogramOwner.Memory.Span.Slice(histogramLength, QuantizationValueCount);
        ReadOnlySpan<byte> families = JxlCoefficientOrder.StrategyOrderFamilies;
        for (int y = 0; y < rawQuantizationField.Height; y++)
        {
            ReadOnlySpan<int> quantizationRow = rawQuantizationField.DangerousGetRowSpan(y);
            ReadOnlySpan<byte> strategyRow = strategies.DangerousGetRowSpan(y);

            // Each block increments one bin that its data selects. A scatter increment has no lane form, so this loop is scalar.
            for (int x = 0; x < quantizationRow.Length; x++)
            {
                familyCounts[(families[strategyRow[x] >> 1] * QuantizationValueCount) + quantizationRow[x] - 1]++;
            }
        }

        // The quantization histogram of all blocks is the sum of the family histograms, so the block loop counts each block once.
        for (int family = 0; family < JxlCoefficientOrder.OrderCount; family++)
        {
            TensorPrimitives.Add(quantizationCounts, familyCounts.Slice(family * QuantizationValueCount, QuantizationValueCount), quantizationCounts);
        }

        // Split the quantization field into segments of nearly equal block count. A threshold j puts the raw values above j
        // into the next segment. This search writes at most one threshold: with two segments, a second cut needs a sum above the total.
        ulong sizeForQuantizationSplit = (ulong)((1 << 13) * distance);
        ulong segmentCount = total < sizeForQuantizationSplit ? 1UL : MaximumQuantizationSegments;
        ulong sum = 0;
        ulong next = 1;
        int lastCut = QuantizationValueCount;
        ulong cut = total * next / segmentCount;
        for (int j = 0; j < QuantizationValueCount; j++)
        {
            sum += (ulong)quantizationCounts[j];
            if (sum > cut)
            {
                if (j != 0)
                {
                    quantizationThresholds[thresholdCount++] = (uint)j;
                }

                lastCut = j;
                while (sum > cut)
                {
                    next++;
                    cut = total * next / segmentCount;
                }
            }
            else if (next > (ulong)thresholdCount + 1 && j - 1 == lastCut && j != 0)
            {
                // The first cut was at value zero, which cannot be a threshold. The next value starts the second segment.
                quantizationThresholds[thresholdCount++] = (uint)j;
            }
        }

        // Count the blocks of each family and segment pair. The cluster index is family * segments + segment.
        int segments = thresholdCount + 1;
        int clusterCount = JxlCoefficientOrder.OrderCount * segments;
        InlineArray26<long> countStorage = default;
        Span<long> counts = countStorage;
        for (int family = 0; family < JxlCoefficientOrder.OrderCount; family++)
        {
            ReadOnlySpan<long> histogram = familyCounts.Slice(family * QuantizationValueCount, QuantizationValueCount);
            int segment = 0;
            for (int j = 0; j < QuantizationValueCount; j++)
            {
                if (segment < thresholdCount && j == quantizationThresholds[segment])
                {
                    segment++;
                }

                counts[(family * segments) + segment] += histogram[j];
            }
        }

        // Merge the smallest cluster into the next smallest until the cluster limit is reached. The list is small, so a
        // stable insertion sort by descending count is sufficient.
        Span<byte> remap = contextMap[..clusterCount];
        InlineArray26<byte> clusterStorage = default;
        Span<byte> clusters = clusterStorage;
        for (int i = 0; i < clusterCount; i++)
        {
            remap[i] = (byte)i;
            clusters[i] = (byte)i;
        }

        ulong ratio = total / sizeForContextModel;
        int lumaClusterLimit = (int)Math.Clamp(ratio / 2, 2UL, 9UL);
        int chromaClusterLimit = (int)Math.Clamp(ratio / 3, 1UL, 5UL);
        int remaining = clusterCount;
        while (remaining > lumaClusterLimit)
        {
            for (int i = 1; i < remaining; i++)
            {
                byte cluster = clusters[i];
                int k = i - 1;
                while (k >= 0 && counts[clusters[k]] < counts[cluster])
                {
                    clusters[k + 1] = clusters[k];
                    k--;
                }

                clusters[k + 1] = cluster;
            }

            byte smallest = clusters[remaining - 1];
            byte target = clusters[remaining - 2];
            counts[target] += counts[smallest];
            counts[smallest] = 0;
            remap[smallest] = target;
            remaining--;
        }

        // Follow each merge chain to its final cluster, then number the final clusters in order of first use.
        for (int i = 0; i < clusterCount; i++)
        {
            while (remap[remap[i]] != remap[i])
            {
                remap[i] = remap[remap[i]];
            }
        }

        InlineArray26<byte> labelStorage = default;
        Span<byte> labels = labelStorage[..clusterCount];
        labels.Fill((byte)clusterCount);
        int labelCount = 0;
        for (int i = 0; i < clusterCount; i++)
        {
            if (labels[remap[i]] == clusterCount)
            {
                labels[remap[i]] = (byte)labelCount++;
            }

            remap[i] = labels[remap[i]];
        }

        // Luma uses the clusters directly. X and B share contexts after the luma contexts: the largest clusters keep their own
        // context, and the others share the last chroma context.
        int maximum = labelCount - 1;
        for (int i = clusterCount; i < 3 * clusterCount; i++)
        {
            int context = labelCount + Math.Clamp((int)remap[i % clusterCount], 0, chromaClusterLimit - 1);
            contextMap[i] = (byte)context;
            maximum = Math.Max(maximum, context);
        }

        contextCount = maximum + 1;
        return true;
    }

    /// <summary>
    /// Computes the luma DC thresholds and the block context map of a recompressed JPEG frame.
    /// </summary>
    /// <remarks>
    /// libjxl uses more DC buckets for larger and higher quality images: ceil(log2(luma blocks)) minus
    /// ceil(log2(sum of the first five AC quantization values)) minus 7, clamped to 1 to 7 thresholds. The thresholds split
    /// the luma DC histogram into buckets of nearly equal block count. JPEG uses only DCT8, so only family 0 gets its own
    /// contexts: one for each luma DC bucket, and for color images one for each two buckets in each chroma component.
    /// </remarks>
    /// <param name="lumaDcCounts">The <see cref="JpegDcBinCount"/> bins of the luma DC histogram. Bin i counts DC value i - 1024.</param>
    /// <param name="lumaDcTotal">The positive number of luma blocks.</param>
    /// <param name="lowFrequencyQuantizationSum">The positive sum of the quantization table entries 1 to 5 of the first JPEG XL component.</param>
    /// <param name="grayscale">Whether the JPEG has one component.</param>
    /// <param name="lumaDcThresholds">The luma DC thresholds, at least <see cref="MaximumJpegDcThresholds"/> long.</param>
    /// <param name="contextMap">
    /// The block context map, at least <see cref="MaximumJpegContextMapLength"/> long. The written length is 3 * 13 * (thresholds + 1).
    /// </param>
    /// <param name="contextCount">The number of block contexts of the map.</param>
    /// <returns>The number of luma DC thresholds. The X and B DC thresholds and the quantization thresholds are empty.</returns>
    public static int ComputeJpegBlockContextMap(
        ReadOnlySpan<long> lumaDcCounts,
        long lumaDcTotal,
        int lowFrequencyQuantizationSum,
        bool grayscale,
        Span<int> lumaDcThresholds,
        Span<byte> contextMap,
        out int contextCount)
    {
        int requested = Numerics.Log2Ceiling((ulong)lumaDcTotal) - Numerics.Log2Ceiling((uint)lowFrequencyQuantizationSum) - 7;
        requested = Math.Clamp(requested, 1, MaximumJpegDcThresholds);
        int thresholdCount = 0;
        long sum = 0;
        long cut = lumaDcTotal / (requested + 1);
        for (int j = 0; j < JpegDcBinCount; j++)
        {
            sum += lumaDcCounts[j];
            if (sum > cut)
            {
                lumaDcThresholds[thresholdCount++] = j - 1025;
                cut = lumaDcTotal * (thresholdCount + 1) / (requested + 1);
            }
        }

        int dcContextCount = thresholdCount + 1;
        int componentLength = JxlCoefficientOrder.OrderCount * dcContextCount;
        contextMap[..(3 * componentLength)].Clear();
        for (int i = 0; i < dcContextCount; i++)
        {
            contextMap[i] = (byte)i;
            if (grayscale)
            {
                contextMap[componentLength + i] = (byte)dcContextCount;
                contextMap[(2 * componentLength) + i] = (byte)dcContextCount;
            }
            else
            {
                contextMap[componentLength + i] = (byte)(dcContextCount + (i / 2));
                contextMap[(2 * componentLength) + i] = (byte)(dcContextCount + ((dcContextCount - 1) / 2) + 1 + (i / 2));
            }
        }

        // The last B context is the largest entry for color images; grayscale images end at the shared chroma context.
        contextCount = grayscale
            ? dcContextCount + 1
            : contextMap[(2 * componentLength) + dcContextCount - 1] + 1;

        return thresholdCount;
    }

    /// <summary>
    /// Adds one to the count of each position that holds a zero coefficient.
    /// </summary>
    /// <param name="coefficients">The coefficients of one component, a multiple of 64 values.</param>
    /// <param name="counts">The zero count of each position, with the same length.</param>
    private static void CountZeros(ReadOnlySpan<int> coefficients, Span<long> counts)
    {
        ref int source = ref MemoryMarshal.GetReference(coefficients);
        ref long destination = ref MemoryMarshal.GetReference(counts);
        int length = coefficients.Length;
        int i = 0;

        // Lane k compares coefficient i+k with zero. An equal lane is all ones, which is -1 as a signed integer. The widened
        // mask gives two vectors of 64-bit lanes for positions i+k, and subtracting -1 adds one, the same as the scalar
        // count += value == 0 ? 1 : 0. Lengths are multiples of 64, so the vector loops normally leave no remainder.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = length.Vector512Count<int>();
            for (nuint block = 0; block < count; block++, i += Vector512<int>.Count)
            {
                nuint position = (nuint)i;
                Vector512<int> zero = Vector512.Equals(Vector512.LoadUnsafe(ref source, position), Vector512<int>.Zero);
                (Vector512<long> lower, Vector512<long> upper) = Vector512.Widen(zero);
                (Vector512.LoadUnsafe(ref destination, position) - lower).StoreUnsafe(ref destination, position);
                (Vector512.LoadUnsafe(ref destination, position + (nuint)Vector512<long>.Count) - upper)
                    .StoreUnsafe(ref destination, position + (nuint)Vector512<long>.Count);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (length - i).Vector256Count<int>();
            for (nuint block = 0; block < count; block++, i += Vector256<int>.Count)
            {
                nuint position = (nuint)i;
                Vector256<int> zero = Vector256.Equals(Vector256.LoadUnsafe(ref source, position), Vector256<int>.Zero);
                (Vector256<long> lower, Vector256<long> upper) = Vector256.Widen(zero);
                (Vector256.LoadUnsafe(ref destination, position) - lower).StoreUnsafe(ref destination, position);
                (Vector256.LoadUnsafe(ref destination, position + (nuint)Vector256<long>.Count) - upper)
                    .StoreUnsafe(ref destination, position + (nuint)Vector256<long>.Count);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint count = (length - i).Vector128Count<int>();
            for (nuint block = 0; block < count; block++, i += Vector128<int>.Count)
            {
                nuint position = (nuint)i;
                Vector128<int> zero = Vector128.Equals(Vector128.LoadUnsafe(ref source, position), Vector128<int>.Zero);
                (Vector128<long> lower, Vector128<long> upper) = Vector128.Widen(zero);
                (Vector128.LoadUnsafe(ref destination, position) - lower).StoreUnsafe(ref destination, position);
                (Vector128.LoadUnsafe(ref destination, position + (nuint)Vector128<long>.Count) - upper)
                    .StoreUnsafe(ref destination, position + (nuint)Vector128<long>.Count);
            }
        }

        for (; i < length; i++)
        {
            Unsafe.Add(ref destination, (nuint)i) += Unsafe.Add(ref source, (nuint)i) == 0 ? 1 : 0;
        }
    }

    /// <summary>
    /// Replaces a permutation with its Lehmer code in place.
    /// </summary>
    /// <remarks>
    /// Digit i is the value at i minus the number of smaller values before it. A Fenwick tree over the values counts the
    /// values already seen. Each digit reads value i before it writes digit i, so the code can replace the permutation.
    /// </remarks>
    /// <param name="permutation">The permutation of 0 to n-1, replaced by its Lehmer code.</param>
    /// <param name="tree">The Fenwick tree scratch of n+1 entries.</param>
    private static void ComputeLehmerCode(Span<uint> permutation, Span<uint> tree)
    {
        tree.Clear();
        uint length = (uint)permutation.Length;
        for (int index = 0; index < permutation.Length; index++)
        {
            uint value = permutation[index];

            // The prefix sum of nodes 1 to value+1 counts the earlier values below this value. Node value+1 is still zero.
            uint smaller = 0;
            for (uint node = value + 1; node != 0; node &= node - 1)
            {
                smaller += tree[(int)node];
            }

            permutation[index] = value - smaller;
            for (uint node = value + 1; node < length + 1; node += node & (~node + 1))
            {
                tree[(int)node]++;
            }
        }
    }

    /// <summary>
    /// Gets the largest order size of the families in a mask.
    /// </summary>
    /// <param name="families">The nonzero mask of order families.</param>
    /// <returns>The largest number of coefficients of one family order.</returns>
    public static int GetMaximumOrderSize(uint families)
    {
        int maximum = 0;
        ReadOnlySpan<byte> representatives = JxlCoefficientOrder.OrderFamilyStrategies;
        for (int family = 0; family < JxlCoefficientOrder.OrderCount; family++)
        {
            if ((families & (1U << family)) != 0)
            {
                maximum = Math.Max(maximum, JxlCoefficientOrder.GetCoefficientOrderSize(representatives[family]));
            }
        }

        return maximum;
    }

    /// <summary>
    /// Selects the permutation context of a value: its bit length, limited to 7.
    /// </summary>
    /// <param name="value">The order size or the preceding Lehmer digit.</param>
    /// <returns>The context, from 0 to 7.</returns>
    private static uint GetPermutationContext(uint value) => (uint)Math.Min(32 - BitOperations.LeadingZeroCount(value), JxlPermutation.ContextCount - 1);
}
