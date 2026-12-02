// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Numerics.Tensors;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Modular;

/// <content>
/// The split search of tree learning: the greedy search for the split of each node with the largest estimated saving.
/// </content>
internal static partial class JxlModularTreeLearner
{
    /// <summary>
    /// The histogram length unit. Each histogram has a multiple of 16 symbols, so each vector width covers it with no tail.
    /// </summary>
    private const int SymbolPadding = 16;

    /// <summary>
    /// The largest number of residual tokens. The 4/1/2 configuration gives tokens below 240 for 32-bit values.
    /// </summary>
    private const int MaxSymbolCount = 256;

    /// <summary>
    /// The smallest probability that the cost estimate gives a symbol: the smallest ANS probability, 1 / 4096.
    /// </summary>
    private const float MinProbability = 1F / (1 << JxlAnsDecoder.ProbabilityBits);

    /// <summary>
    /// The overlap of a multiplier box and the static property box of a node.
    /// </summary>
    private enum IntersectionType
    {
        /// <summary>
        /// The boxes do not overlap.
        /// </summary>
        None,

        /// <summary>
        /// An edge of the multiplier box crosses the node box.
        /// </summary>
        Partial,

        /// <summary>
        /// The node box is inside the multiplier box.
        /// </summary>
        Inside
    }

    /// <summary>
    /// Splits the root leaf and then each new leaf while a split saves more than the threshold.
    /// </summary>
    /// <remarks>
    /// For each node and each property, the search adds the token histogram of each property value to the histogram below the
    /// split, and removes it from the histogram above the split. The entropy estimates of both sides give the cost of each split.
    /// The split with the smallest cost wins, with a preference for splits on the static properties and for splits without the
    /// weighted predictor, which are faster to decode. A multiplier box edge inside a node forces a split along that edge.
    /// </remarks>
    /// <param name="allocator">The allocator of the search storage.</param>
    /// <param name="samples">The samples. The search reorders them, so the samples of each node are adjacent.</param>
    /// <param name="threshold">The smallest estimated saving in bits of a split.</param>
    /// <param name="multiplierInfo">The multiplier boxes.</param>
    /// <param name="initialRange">The static property box of all samples.</param>
    /// <param name="fastDecodeMultiplier">The largest cost ratio for a split that is faster to decode than the best split.</param>
    /// <param name="tree">The tree with only its root leaf, which has the first predictor.</param>
    private static void FindBestSplit(
        MemoryAllocator allocator,
        JxlModularTreeSamples samples,
        float threshold,
        ReadOnlySpan<JxlModularMultiplierInfo> multiplierInfo,
        JxlModularPropertyRange initialRange,
        float fastDecodeMultiplier,
        JxlModularEncoderTree tree)
    {
        int predictorCount = samples.PredictorCount;
        int propertyCount = samples.PropertyCount;
        int staticCount = samples.StaticPropertyCount;
        int maxValueCount = 1;
        for (int i = 0; i < propertyCount; i++)
        {
            maxValueCount = Math.Max(maxValueCount, samples.GetPropertyValueCount(i));
        }

        // All search storage, sized for the largest node. The count increase rows and the extra bit increases are zero between
        // properties: each use clears the entries that it reads.
        int countsLength = predictorCount * MaxSymbolCount;
        int increaseLength = maxValueCount * MaxSymbolCount;
        int intLength = countsLength + increaseLength + maxValueCount + (2 * MaxSymbolCount);
        using IMemoryOwner<int> intOwner = allocator.Allocate<int>(intLength, AllocationOptions.Clean);
        using IMemoryOwner<long> extraBitsOwner = allocator.Allocate<long>(maxValueCount, AllocationOptions.Clean);
        using IMemoryOwner<CostInfo> costOwner = allocator.Allocate<CostInfo>(2 * maxValueCount);
        Span<int> allCounts = intOwner.Memory.Span[..countsLength];
        Span<int> countIncrease = intOwner.Memory.Span.Slice(countsLength, increaseLength);
        Span<int> valueUseCounts = intOwner.Memory.Span.Slice(countsLength + increaseLength, maxValueCount);
        Span<int> countsAbove = intOwner.Memory.Span.Slice(countsLength + increaseLength + maxValueCount, MaxSymbolCount);
        Span<int> countsBelow = intOwner.Memory.Span.Slice(countsLength + increaseLength + maxValueCount + MaxSymbolCount, MaxSymbolCount);
        Span<long> extraBitsIncrease = extraBitsOwner.Memory.Span;
        Span<CostInfo> leftCosts = costOwner.Memory.Span[..maxValueCount];
        Span<CostInfo> rightCosts = costOwner.Memory.Span.Slice(maxValueCount, maxValueCount);
        InlineArray16<uint> totalExtraBits = default;

        // The nodes to visit, as a stack. Each split pushes its right child, then its left child.
        IMemoryOwner<NodeInfo> nodeOwner = allocator.Allocate<NodeInfo>(64);
        try
        {
            int nodeCount = 0;
            nodeOwner.Memory.Span[nodeCount++] = new NodeInfo(0, 0, samples.DistinctSampleCount, initialRange);

            // A lower threshold gives a noisier estimate, so it discourages a change of predictor more.
            float changePredictorPenalty = 800F / (100F + threshold);

            while (nodeCount > 0)
            {
                NodeInfo info = nodeOwner.Memory.Span[--nodeCount];
                int position = info.Position;
                int begin = info.Begin;
                int end = info.End;
                JxlModularPropertyRange range = info.Range;
                if (begin == end)
                {
                    continue;
                }

                SplitInfo bestStaticConstant = SplitInfo.Create();
                SplitInfo bestStatic = SplitInfo.Create();
                SplitInfo bestNonStatic = SplitInfo.Create();
                SplitInfo bestNoWeighted = SplitInfo.Create();
                SplitInfo forcedSplit = SplitInfo.Create();
                ReadOnlySpan<ushort> sampleCounts = samples.Counts[begin..end];

                // The largest token of the node over all predictors, padded so each histogram is a whole number of vectors.
                int symbolCount = 0;
                for (int predictor = 0; predictor < predictorCount; predictor++)
                {
                    symbolCount = Math.Max(symbolCount, TensorPrimitives.Max<byte>(samples.GetTokens(predictor)[begin..end]) + 1);
                }

                symbolCount = (symbolCount + SymbolPadding - 1) & ~(SymbolPadding - 1);

                // The token histogram and the extra bits of the node for each predictor.
                Span<int> counts = allCounts[..(predictorCount * symbolCount)];
                counts.Clear();
                for (int predictor = 0; predictor < predictorCount; predictor++)
                {
                    ReadOnlySpan<byte> tokens = samples.GetTokens(predictor)[begin..end];
                    ReadOnlySpan<byte> bitCounts = samples.GetBitCounts(predictor)[begin..end];
                    Span<int> histogram = counts.Slice(predictor * symbolCount, symbolCount);
                    long extraBits = 0;
                    for (int i = 0; i < tokens.Length; i++)
                    {
                        int count = sampleCounts[i];
                        histogram[tokens[i]] += count;
                        extraBits += bitCounts[i] * count;
                    }

                    // The extra bit total keeps its low 32 bits, as in libjxl.
                    totalExtraBits[predictor] = (uint)extraBits;
                }

                // All histograms of the node have the same total, the sample count of the node.
                int total = TensorPrimitives.Sum<int>(counts[..symbolCount]);

                // The cost of the node as a leaf with its current predictor.
                JxlModularTreePredictor nodePredictor = tree[position].Predictor;
                int nodePredictorIndex = samples.GetPredictorIndex(nodePredictor);
                float baseBits = EstimateBits(counts.Slice(nodePredictorIndex * symbolCount, symbolCount), total) + totalExtraBits[nodePredictorIndex];

                // The multiplier boxes cut halfway through the static property ranges of a node. A node inside a box takes its
                // multiplier. A node that a box edge crosses splits along that edge, even when it is not a leaf, so the tree needs
                // fewer nodes.
                bool forced = false;
                foreach (ref readonly JxlModularMultiplierInfo multiplier in multiplierInfo)
                {
                    IntersectionType intersection = BoxIntersects(range, multiplier.Range, out int axis, out uint value);
                    if (intersection == IntersectionType.None)
                    {
                        continue;
                    }

                    if (intersection == IntersectionType.Inside)
                    {
                        tree[position].Multiplier = multiplier.Multiplier;
                        break;
                    }

                    forcedSplit.Value = samples.QuantizeStaticProperty(axis, (int)value);
                    forcedSplit.Property = axis;
                    forcedSplit.LeftCost = (baseBits / 2) - threshold;
                    forcedSplit.RightCost = forcedSplit.LeftCost;
                    forcedSplit.LeftPredictor = nodePredictor;
                    forcedSplit.RightPredictor = nodePredictor;
                    forcedSplit.Position = begin + (forcedSplit.Property < staticCount
                        ? CountNotGreater<ushort>(samples.GetStaticProperties(forcedSplit.Property)[begin..end], forcedSplit.Value)
                        : CountNotGreater<byte>(samples.GetProperties(forcedSplit.Property - staticCount)[begin..end], forcedSplit.Value));

                    forced = true;
                    break;
                }

                ref SplitInfo best = ref forcedSplit;
                if (!forced)
                {
                    best = ref bestNonStatic;
                    for (int property = 0; property < propertyCount && baseBits > threshold; property++)
                    {
                        int valueCount = samples.GetPropertyValueCount(property);
                        Span<int> useCounts = valueUseCounts[..valueCount];
                        useCounts.Clear();

                        // Count the samples of each used property value. The split candidates lie between the first and the last
                        // used value.
                        int firstUsed;
                        int lastUsed;
                        if (property < staticCount)
                        {
                            CountValues<ushort>(samples.GetStaticProperties(property)[begin..end], useCounts, out firstUsed, out lastUsed);
                        }
                        else
                        {
                            CountValues<byte>(samples.GetProperties(property - staticCount)[begin..end], useCounts, out firstUsed, out lastUsed);
                        }

                        int candidateCount = lastUsed - firstUsed;
                        Span<CostInfo> left = leftCosts[..candidateCount];
                        Span<CostInfo> right = rightCosts[..candidateCount];
                        left.Fill(CostInfo.Create());
                        right.Fill(CostInfo.Create());

                        for (int predictor = 0; predictor < predictorCount; predictor++)
                        {
                            ReadOnlySpan<byte> tokens = samples.GetTokens(predictor)[begin..end];
                            ReadOnlySpan<byte> bitCounts = samples.GetBitCounts(predictor)[begin..end];
                            if (property < staticCount)
                            {
                                CollectExtraBitsIncrease<ushort>(
                                    samples.GetStaticProperties(property)[begin..end],
                                    tokens,
                                    bitCounts,
                                    sampleCounts,
                                    countIncrease,
                                    extraBitsIncrease,
                                    symbolCount);
                            }
                            else
                            {
                                CollectExtraBitsIncrease<byte>(
                                    samples.GetProperties(property - staticCount)[begin..end],
                                    tokens,
                                    bitCounts,
                                    sampleCounts,
                                    countIncrease,
                                    extraBitsIncrease,
                                    symbolCount);
                            }

                            Span<int> above = countsAbove[..symbolCount];
                            Span<int> below = countsBelow[..symbolCount];
                            counts.Slice(predictor * symbolCount, symbolCount).CopyTo(above);
                            below.Clear();
                            long extraBitsBelow = 0;
                            int totalBelow = 0;
                            JxlModularTreePredictor candidate = samples.GetPredictor(predictor);

                            // Never discourage a move away from the weighted predictor. When all else is equal, disfavor the
                            // weighted predictor (slower) and favor the zero predictor (faster when it is the only predictor of a
                            // channel).
                            float penalty = 0;
                            if (candidate != nodePredictor && nodePredictor != JxlModularTreePredictor.Weighted)
                            {
                                penalty = changePredictorPenalty;
                            }

                            if (candidate == JxlModularTreePredictor.Weighted)
                            {
                                penalty = (float)(penalty + 1e-8);
                            }

                            if (candidate == JxlModularTreePredictor.Zero)
                            {
                                penalty = (float)(penalty - 1e-8);
                            }

                            // Exclude the last used value, so neither side of a split is empty.
                            for (int i = firstUsed; i < lastUsed; i++)
                            {
                                if (useCounts[i] == 0)
                                {
                                    continue;
                                }

                                // Each increase is used once, so the move clears it for the next predictor.
                                extraBitsBelow += extraBitsIncrease[i];
                                extraBitsIncrease[i] = 0;
                                totalBelow += MoveCounts(countIncrease.Slice(i * symbolCount, symbolCount), above, below);

                                float rightCost = EstimateBits(above, total - totalBelow) + totalExtraBits[predictor] - extraBitsBelow;
                                float leftCost = EstimateBits(below, totalBelow) + extraBitsBelow;

                                ref CostInfo rightInfo = ref right[i - firstUsed];
                                if (rightCost + penalty < rightInfo.Total)
                                {
                                    rightInfo.Cost = rightCost;
                                    rightInfo.ExtraCost = penalty;
                                    rightInfo.Predictor = candidate;
                                }

                                ref CostInfo leftInfo = ref left[i - firstUsed];
                                if (leftCost + penalty < leftInfo.Total)
                                {
                                    leftInfo.Cost = leftCost;
                                    leftInfo.ExtraCost = penalty;
                                    leftInfo.Predictor = candidate;
                                }
                            }
                        }

                        // Find the split with the smallest sum of the costs of both sides. Each split candidate updates the best
                        // split of its class: static with a zero-cost side, static, with the weighted predictor, or without it.
                        int splitProperty = samples.GetProperty(property);
                        int split = begin;
                        for (int i = firstUsed; i < lastUsed; i++)
                        {
                            if (useCounts[i] == 0)
                            {
                                continue;
                            }

                            split += useCounts[i];
                            float rightCost = right[i - firstUsed].Cost;
                            float leftCost = left[i - firstUsed].Cost;
                            bool usesWeighted = splitProperty == JxlModularTreeOptions.WeightedProperty
                                || left[i - firstUsed].Predictor == JxlModularTreePredictor.Weighted
                                || right[i - firstUsed].Predictor == JxlModularTreePredictor.Weighted;

                            bool zeroEntropySide = rightCost == 0 || leftCost == 0;
                            ref SplitInfo bestOfClass = ref bestNoWeighted;
                            if (splitProperty < JxlModularTreeOptions.StaticPropertyCount)
                            {
                                bestOfClass = ref zeroEntropySide ? ref bestStaticConstant : ref bestStatic;
                            }
                            else if (usesWeighted)
                            {
                                bestOfClass = ref bestNonStatic;
                            }

                            if (leftCost + rightCost < bestOfClass.Cost)
                            {
                                bestOfClass.Property = property;
                                bestOfClass.Value = i;
                                bestOfClass.Position = split;
                                bestOfClass.LeftCost = leftCost;
                                bestOfClass.LeftPredictor = left[i - firstUsed].Predictor;
                                bestOfClass.RightCost = rightCost;
                                bestOfClass.RightPredictor = right[i - firstUsed].Predictor;
                            }
                        }

                        // The last used value collected increases that the loop did not read. Clear them for the next property.
                        extraBitsIncrease[lastUsed] = 0;
                        countIncrease.Slice(lastUsed * symbolCount, symbolCount).Clear();
                    }

                    // Avoid the weighted predictor when it is not much better.
                    if (bestNoWeighted.Cost + threshold < baseBits && bestNoWeighted.Cost <= fastDecodeMultiplier * best.Cost)
                    {
                        best = ref bestNoWeighted;
                    }

                    // Split on a static property when it is not much more expensive.
                    if (bestStatic.Cost + threshold < baseBits && bestStatic.Cost <= fastDecodeMultiplier * best.Cost)
                    {
                        best = ref bestStatic;
                    }

                    // Split on a static property to make a constant node when possible.
                    if (bestStaticConstant.Cost + threshold < baseBits)
                    {
                        best = ref bestStaticConstant;
                    }
                }

                // The compare is the negation of "saves more than the threshold", so a NaN cost never splits.
                if (!(best.Cost + threshold < baseBits))
                {
                    continue;
                }

                // Split the node. The left child takes the samples above the split value, with the predictor of the upper side.
                int splitPropertyNumber = samples.GetProperty(best.Property);
                int splitValue = samples.UnquantizeProperty(best.Property, best.Value);
                int leftChild = tree.Count;
                ref JxlModularEncoderTree.Node node = ref tree[position];
                node.LeftChild = leftChild;
                node.RightChild = leftChild + 1;
                node.SplitValue = splitValue;
                node.Property = splitPropertyNumber;
                tree.Add(JxlModularEncoderTree.Node.Leaf(best.RightPredictor));
                tree.Add(JxlModularEncoderTree.Node.Leaf(best.LeftPredictor));

                // Sort the samples of the node: the samples at or below the split value first.
                if (best.Property < staticCount)
                {
                    SplitTreeSamples<ushort>(samples, samples.GetStaticProperties(best.Property), begin, best.Position, end, best.Value);
                }
                else
                {
                    SplitTreeSamples<byte>(samples, samples.GetProperties(best.Property - staticCount), begin, best.Position, end, best.Value);
                }

                // The children narrow the static property range of the split property.
                JxlModularPropertyRange rightRange = range;
                JxlModularPropertyRange leftRange = range;
                if (splitPropertyNumber < JxlModularTreeOptions.StaticPropertyCount)
                {
                    rightRange.SetEnd(splitPropertyNumber, (uint)(splitValue + 1));
                    leftRange.SetBegin(splitPropertyNumber, (uint)(splitValue + 1));
                }

                if (nodeCount + 2 > nodeOwner.Memory.Length)
                {
                    IMemoryOwner<NodeInfo> replacement = allocator.Allocate<NodeInfo>(nodeOwner.Memory.Length * 2);
                    nodeOwner.Memory.Span[..nodeCount].CopyTo(replacement.Memory.Span);
                    nodeOwner.Dispose();
                    nodeOwner = replacement;
                }

                Span<NodeInfo> stack = nodeOwner.Memory.Span;
                stack[nodeCount++] = new NodeInfo(leftChild + 1, begin, best.Position, rightRange);
                stack[nodeCount++] = new NodeInfo(leftChild, best.Position, end, leftRange);
            }
        }
        finally
        {
            nodeOwner.Dispose();
        }
    }

    /// <summary>
    /// Estimates the coded size of a histogram in bits: each symbol costs -log2 of its probability, and no less probable than
    /// 1 / 4096, the smallest ANS probability. A histogram with one symbol costs nothing.
    /// </summary>
    /// <remarks>
    /// The estimate follows the libjxl steps: p = count * (1 / total) in float, max(p, 1 / 4096), log2 from
    /// <see cref="TensorPrimitives_.Log2Operator"/>, zero when the count is the total, then bits -= count * log2. Each lane keeps its
    /// own sum, and the lane sums add at the end. A zero count adds 0 * log2(1 / 4096), which is zero.
    /// </remarks>
    /// <param name="counts">The histogram, a multiple of 16 symbols long.</param>
    /// <param name="total">The sum of the counts, greater than zero.</param>
    /// <returns>The estimated size in bits.</returns>
    private static float EstimateBits(ReadOnlySpan<int> counts, int total)
    {
        float inverseTotal = 1F / total;
        ref int start = ref MemoryMarshal.GetReference(counts);
        nuint length = (nuint)counts.Length;

        // Each lane holds the count of one symbol. The compare with the total gives an all-ones lane for the only used symbol, and the
        // and-not clears its logarithm. The length is a multiple of 16, so each width needs no tail.
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<int> totalVector = Vector512.Create(total);
            Vector512<float> inverse = Vector512.Create(inverseTotal);
            Vector512<float> minimum = Vector512.Create(MinProbability);
            Vector512<float> bits = Vector512<float>.Zero;
            for (nuint i = 0; i < length; i += (nuint)Vector512<int>.Count)
            {
                Vector512<int> count = Vector512.LoadUnsafe(ref start, i);
                Vector512<float> countFloat = Vector512.ConvertToSingle(count);
                Vector512<float> log = Vector512_.Log2(Vector512.MaxNative(countFloat * inverse, minimum));
                bits -= countFloat * Vector512.AndNot(log, Vector512.Equals(count, totalVector).AsSingle());
            }

            return Vector512.Sum(bits);
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<int> totalVector = Vector256.Create(total);
            Vector256<float> inverse = Vector256.Create(inverseTotal);
            Vector256<float> minimum = Vector256.Create(MinProbability);
            Vector256<float> bits = Vector256<float>.Zero;
            for (nuint i = 0; i < length; i += (nuint)Vector256<int>.Count)
            {
                Vector256<int> count = Vector256.LoadUnsafe(ref start, i);
                Vector256<float> countFloat = Vector256.ConvertToSingle(count);
                Vector256<float> log = Vector256_.Log2(Vector256.MaxNative(countFloat * inverse, minimum));
                bits -= countFloat * Vector256.AndNot(log, Vector256.Equals(count, totalVector).AsSingle());
            }

            return Vector256.Sum(bits);
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<int> totalVector = Vector128.Create(total);
            Vector128<float> inverse = Vector128.Create(inverseTotal);
            Vector128<float> minimum = Vector128.Create(MinProbability);
            Vector128<float> bits = Vector128<float>.Zero;
            for (nuint i = 0; i < length; i += (nuint)Vector128<int>.Count)
            {
                Vector128<int> count = Vector128.LoadUnsafe(ref start, i);
                Vector128<float> countFloat = Vector128.ConvertToSingle(count);
                Vector128<float> log = Vector128_.Log2(Vector128.MaxNative(countFloat * inverse, minimum));
                bits -= countFloat * Vector128.AndNot(log, Vector128.Equals(count, totalVector).AsSingle());
            }

            return Vector128.Sum(bits);
        }

        float scalarBits = 0;
        foreach (int count in counts)
        {
            float countFloat = count;
            float log = count == total ? 0 : default(TensorPrimitives_.Log2Operator).Invoke(MathF.Max(countFloat * inverseTotal, MinProbability));
            scalarBits -= countFloat * log;
        }

        return scalarBits;
    }

    /// <summary>
    /// Moves the histogram of one property value from the histogram above the split to the histogram below the split, and clears it.
    /// </summary>
    /// <param name="increase">The histogram of the property value, a multiple of 16 symbols long. The method clears it.</param>
    /// <param name="above">The histogram above the split.</param>
    /// <param name="below">The histogram below the split.</param>
    /// <returns>The sum of the moved counts.</returns>
    private static int MoveCounts(Span<int> increase, Span<int> above, Span<int> below)
    {
        ref int increaseStart = ref MemoryMarshal.GetReference(increase);
        ref int aboveStart = ref MemoryMarshal.GetReference(above);
        ref int belowStart = ref MemoryMarshal.GetReference(below);
        nuint length = (nuint)increase.Length;

        // Each lane holds one symbol of the three histograms: above -= increase, below += increase, increase = 0. A vector sum
        // collects the moved counts. Integer adds are exact, so each lane gives the scalar result. The length is a multiple of 16,
        // so each width needs no tail.
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<int> sum = Vector512<int>.Zero;
            for (nuint i = 0; i < length; i += (nuint)Vector512<int>.Count)
            {
                Vector512<int> value = Vector512.LoadUnsafe(ref increaseStart, i);
                (Vector512.LoadUnsafe(ref aboveStart, i) - value).StoreUnsafe(ref aboveStart, i);
                (Vector512.LoadUnsafe(ref belowStart, i) + value).StoreUnsafe(ref belowStart, i);
                Vector512<int>.Zero.StoreUnsafe(ref increaseStart, i);
                sum += value;
            }

            return Vector512.Sum(sum);
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<int> sum = Vector256<int>.Zero;
            for (nuint i = 0; i < length; i += (nuint)Vector256<int>.Count)
            {
                Vector256<int> value = Vector256.LoadUnsafe(ref increaseStart, i);
                (Vector256.LoadUnsafe(ref aboveStart, i) - value).StoreUnsafe(ref aboveStart, i);
                (Vector256.LoadUnsafe(ref belowStart, i) + value).StoreUnsafe(ref belowStart, i);
                Vector256<int>.Zero.StoreUnsafe(ref increaseStart, i);
                sum += value;
            }

            return Vector256.Sum(sum);
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<int> sum = Vector128<int>.Zero;
            for (nuint i = 0; i < length; i += (nuint)Vector128<int>.Count)
            {
                Vector128<int> value = Vector128.LoadUnsafe(ref increaseStart, i);
                (Vector128.LoadUnsafe(ref aboveStart, i) - value).StoreUnsafe(ref aboveStart, i);
                (Vector128.LoadUnsafe(ref belowStart, i) + value).StoreUnsafe(ref belowStart, i);
                Vector128<int>.Zero.StoreUnsafe(ref increaseStart, i);
                sum += value;
            }

            return Vector128.Sum(sum);
        }

        int total = 0;
        for (int i = 0; i < increase.Length; i++)
        {
            int value = increase[i];
            above[i] -= value;
            below[i] += value;
            increase[i] = 0;
            total += value;
        }

        return total;
    }

    /// <summary>
    /// Adds the token histogram and the extra bits of each property value of a node.
    /// </summary>
    /// <typeparam name="T">The quantized property type.</typeparam>
    /// <param name="values">The quantized property of each sample of the node.</param>
    /// <param name="tokens">The token of each sample of the node.</param>
    /// <param name="bitCounts">The extra bit count of each sample of the node.</param>
    /// <param name="sampleCounts">The count of each sample of the node.</param>
    /// <param name="countIncrease">The histogram of each property value, <paramref name="symbolCount"/> symbols each.</param>
    /// <param name="extraBitsIncrease">The extra bits of each property value.</param>
    /// <param name="symbolCount">The histogram length.</param>
    private static void CollectExtraBitsIncrease<T>(
        ReadOnlySpan<T> values,
        ReadOnlySpan<byte> tokens,
        ReadOnlySpan<byte> bitCounts,
        ReadOnlySpan<ushort> sampleCounts,
        Span<int> countIncrease,
        Span<long> extraBitsIncrease,
        int symbolCount)
        where T : unmanaged, IBinaryInteger<T>
    {
        // Each sample adds to the histogram row of its property value: a scatter, so the loop is scalar.
        for (int i = 0; i < values.Length; i++)
        {
            int count = sampleCounts[i];
            int value = int.CreateTruncating(values[i]);
            countIncrease[(value * symbolCount) + tokens[i]] += count;
            extraBitsIncrease[value] += bitCounts[i] * count;
        }
    }

    /// <summary>
    /// Counts the samples of each property value of a node and finds the first and the last used value.
    /// </summary>
    /// <typeparam name="T">The quantized property type.</typeparam>
    /// <param name="values">The quantized property of each sample of the node, at least one.</param>
    /// <param name="useCounts">The cleared count of each property value.</param>
    /// <param name="firstUsed">The smallest used value.</param>
    /// <param name="lastUsed">The largest used value.</param>
    private static void CountValues<T>(ReadOnlySpan<T> values, Span<int> useCounts, out int firstUsed, out int lastUsed)
        where T : unmanaged, IBinaryInteger<T>
    {
        foreach (T value in values)
        {
            useCounts[int.CreateTruncating(value)]++;
        }

        firstUsed = 0;
        while (useCounts[firstUsed] == 0)
        {
            firstUsed++;
        }

        lastUsed = useCounts.Length - 1;
        while (useCounts[lastUsed] == 0)
        {
            lastUsed--;
        }
    }

    /// <summary>
    /// Counts the samples whose quantized property is not greater than a value.
    /// </summary>
    /// <typeparam name="T">The quantized property type.</typeparam>
    /// <param name="values">The quantized property of each sample.</param>
    /// <param name="value">The quantized split value.</param>
    /// <returns>The number of samples at or below the value.</returns>
    private static int CountNotGreater<T>(ReadOnlySpan<T> values, int value)
        where T : unmanaged, IBinaryInteger<T>
    {
        int count = 0;
        foreach (T v in values)
        {
            count += int.CreateTruncating(v) <= value ? 1 : 0;
        }

        return count;
    }

    /// <summary>
    /// Moves the samples at or below the split value before <paramref name="position"/> and the others after it, with swaps.
    /// </summary>
    /// <typeparam name="T">The quantized property type.</typeparam>
    /// <param name="samples">The samples.</param>
    /// <param name="values">The complete row of the split property. Swaps update it.</param>
    /// <param name="begin">The first sample of the node.</param>
    /// <param name="position">The first sample above the split after the sort.</param>
    /// <param name="end">The sample after the node.</param>
    /// <param name="value">The quantized split value.</param>
    private static void SplitTreeSamples<T>(JxlModularTreeSamples samples, ReadOnlySpan<T> values, int begin, int position, int end, int value)
        where T : unmanaged, IBinaryInteger<T>
    {
        // Two cursors: one finds the next sample above the split before the position, the other the next sample at or below the
        // split after the position. Each pair swaps.
        int lower = begin;
        int upper = position;
        do
        {
            while (lower < position && int.CreateTruncating(values[lower]) <= value)
            {
                lower++;
            }

            while (upper < end && int.CreateTruncating(values[upper]) > value)
            {
                upper++;
            }

            if (lower < position && upper < end)
            {
                samples.Swap(lower, upper);
            }

            lower++;
            upper++;
        }
        while (lower < position && upper < end);
    }

    /// <summary>
    /// Finds how a multiplier box overlaps the static property box of a node.
    /// </summary>
    /// <param name="needle">The static property box of the node.</param>
    /// <param name="haystack">The multiplier box.</param>
    /// <param name="partialAxis">The static property of the last crossing edge.</param>
    /// <param name="partialValue">The property value at or below which the samples are on the lower side of that edge.</param>
    /// <returns>The overlap.</returns>
    private static IntersectionType BoxIntersects(JxlModularPropertyRange needle, JxlModularPropertyRange haystack, out int partialAxis, out uint partialValue)
    {
        partialAxis = 0;
        partialValue = 0;
        bool partial = false;
        for (int i = 0; i < JxlModularTreeOptions.StaticPropertyCount; i++)
        {
            uint needleBegin = needle.GetBegin(i);
            uint needleEnd = needle.GetEnd(i);
            uint haystackBegin = haystack.GetBegin(i);
            uint haystackEnd = haystack.GetEnd(i);
            if (haystackBegin >= needleEnd || haystackEnd <= needleBegin)
            {
                return IntersectionType.None;
            }

            if (haystackBegin <= needleBegin && haystackEnd >= needleEnd)
            {
                continue;
            }

            partial = true;
            partialAxis = i;
            partialValue = haystackBegin > needleBegin && haystackBegin < needleEnd ? haystackBegin - 1 : haystackEnd - 1;
        }

        return partial ? IntersectionType.Partial : IntersectionType.Inside;
    }

    /// <summary>
    /// A node to visit: its tree position, its samples and its static property box.
    /// </summary>
    private readonly struct NodeInfo
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="NodeInfo"/> struct.
        /// </summary>
        /// <param name="position">The tree position of the node.</param>
        /// <param name="begin">The first sample of the node.</param>
        /// <param name="end">The sample after the node.</param>
        /// <param name="range">The static property box of the node.</param>
        public NodeInfo(int position, int begin, int end, JxlModularPropertyRange range)
        {
            this.Position = position;
            this.Begin = begin;
            this.End = end;
            this.Range = range;
        }

        /// <summary>
        /// Gets the tree position of the node.
        /// </summary>
        public int Position { get; }

        /// <summary>
        /// Gets the first sample of the node.
        /// </summary>
        public int Begin { get; }

        /// <summary>
        /// Gets the sample after the node.
        /// </summary>
        public int End { get; }

        /// <summary>
        /// Gets the static property box of the node.
        /// </summary>
        public JxlModularPropertyRange Range { get; }
    }

    /// <summary>
    /// The best cost of one side of a split candidate, over the predictors.
    /// </summary>
    private struct CostInfo
    {
        /// <summary>
        /// The estimated size in bits.
        /// </summary>
        public float Cost;

        /// <summary>
        /// The predictor penalty.
        /// </summary>
        public float ExtraCost;

        /// <summary>
        /// The predictor of the cost.
        /// </summary>
        public JxlModularTreePredictor Predictor;

        /// <summary>
        /// Gets the cost with the penalty.
        /// </summary>
        public readonly float Total => this.Cost + this.ExtraCost;

        /// <summary>
        /// Gets a cost that each candidate beats.
        /// </summary>
        /// <returns>The cost.</returns>
        public static CostInfo Create() => new() { Cost = float.MaxValue };
    }

    /// <summary>
    /// A split candidate: the property row, the quantized split value, the sample position of the split and the cost and predictor
    /// of each side. The left side holds the samples at or below the split value.
    /// </summary>
    private struct SplitInfo
    {
        /// <summary>
        /// The property row.
        /// </summary>
        public int Property;

        /// <summary>
        /// The quantized split value.
        /// </summary>
        public int Value;

        /// <summary>
        /// The first sample above the split value.
        /// </summary>
        public int Position;

        /// <summary>
        /// The cost of the samples at or below the split value.
        /// </summary>
        public float LeftCost;

        /// <summary>
        /// The cost of the samples above the split value.
        /// </summary>
        public float RightCost;

        /// <summary>
        /// The predictor of the samples at or below the split value.
        /// </summary>
        public JxlModularTreePredictor LeftPredictor;

        /// <summary>
        /// The predictor of the samples above the split value.
        /// </summary>
        public JxlModularTreePredictor RightPredictor;

        /// <summary>
        /// Gets the cost of both sides.
        /// </summary>
        public readonly float Cost => this.LeftCost + this.RightCost;

        /// <summary>
        /// Gets a split that each candidate beats.
        /// </summary>
        /// <returns>The split.</returns>
        public static SplitInfo Create() => new() { LeftCost = float.MaxValue, RightCost = float.MaxValue };
    }
}
