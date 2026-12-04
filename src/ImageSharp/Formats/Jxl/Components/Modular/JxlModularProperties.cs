// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Modular;

/// <summary>
/// Computes the modular tree properties and predictions of the encoder, which knows every sample before it codes a channel.
/// </summary>
/// <remarks>
/// <para>
/// Property rows are property-major: property p of column x is at <c>properties[(p * stride) + x]</c>.
/// Properties follow the format order: 0 channel, 1 stream, 2 y, 3 x, 4 |N|, 5 |W|, 6 N, 7 W,
/// 8 W minus the gradient property of the preceding column, 9 W+N-NW, 10 W-NW, 11 NW-N, 12 N-NE, 13 N-NN, 14 W-WW,
/// 15 the weighted predictor error, then four properties for each reference channel.
/// </para>
/// <para>
/// Properties wrap in signed 32-bit units. The format computes them with wide integers and stores the low 32 bits,
/// so wrapping int arithmetic gives the same values. Predictions use wide integers where a sum can exceed 32 bits.
/// </para>
/// <para>
/// Neighbors follow the format edge rules. At column zero W is N, or zero on the first row. On the first row N is W.
/// NW is W at column zero or on the first row. NE is N at the last column or on the first row. WW is W below column two.
/// NN is N below row two. NEE is NE at the last two columns or on the first row.
/// </para>
/// </remarks>
internal static class JxlModularProperties
{
    /// <summary>
    /// The property index of the row coordinate.
    /// </summary>
    public const int RowProperty = 2;

    /// <summary>
    /// The property index of W+N-NW, the local gradient.
    /// </summary>
    public const int GradientProperty = 9;

    /// <summary>
    /// The property index of the weighted predictor error.
    /// </summary>
    public const int WeightedProperty = 15;

    /// <summary>
    /// The index of the first reference-channel property. Properties below this index do not read other channels.
    /// </summary>
    public const int FirstReferenceProperty = 16;

    /// <summary>
    /// The number of properties of each reference channel: |value|, value, |gradient residual| and gradient residual.
    /// </summary>
    public const int PropertiesPerReference = 4;

    /// <summary>
    /// The number of predictors that a tree leaf can select.
    /// </summary>
    public const int PredictorCount = 14;

    /// <summary>
    /// The predictor code that always predicts zero.
    /// </summary>
    public const byte ZeroPredictor = 0;

    /// <summary>
    /// The predictor code of the clamped gradient W+N-NW.
    /// </summary>
    public const byte GradientPredictor = 5;

    /// <summary>
    /// The predictor code of the weighted predictor.
    /// </summary>
    public const byte WeightedPredictor = 6;

    /// <summary>
    /// The largest reference-property block accepted by <see cref="JxlModularPredictor.PrepareReferences{TSample}"/>.
    /// </summary>
    private const int ReferenceBlockLength = 64;

    /// <summary>
    /// Defines one nonweighted predictor in column lanes, independently of row traversal.
    /// </summary>
    /// <remarks>
    /// Each lane holds one column. Each member returns the low 32 bits of each prediction, equal to
    /// <see cref="JxlModularPredictor.Predict"/> modulo 2^32.
    /// </remarks>
    private interface IPredictorOperator
    {
        /// <summary>
        /// Predicts 4 columns.
        /// </summary>
        /// <param name="left">The W lanes.</param>
        /// <param name="top">The N lanes.</param>
        /// <param name="topLeft">The NW lanes.</param>
        /// <param name="topRight">The NE lanes.</param>
        /// <param name="leftLeft">The WW lanes.</param>
        /// <param name="topTop">The NN lanes.</param>
        /// <param name="topRightRight">The NEE lanes.</param>
        /// <returns>The predictions.</returns>
        static abstract Vector128<int> Invoke(
            Vector128<int> left,
            Vector128<int> top,
            Vector128<int> topLeft,
            Vector128<int> topRight,
            Vector128<int> leftLeft,
            Vector128<int> topTop,
            Vector128<int> topRightRight);

        /// <summary>
        /// Predicts 8 columns.
        /// </summary>
        /// <param name="left">The W lanes.</param>
        /// <param name="top">The N lanes.</param>
        /// <param name="topLeft">The NW lanes.</param>
        /// <param name="topRight">The NE lanes.</param>
        /// <param name="leftLeft">The WW lanes.</param>
        /// <param name="topTop">The NN lanes.</param>
        /// <param name="topRightRight">The NEE lanes.</param>
        /// <returns>The predictions.</returns>
        static abstract Vector256<int> Invoke(
            Vector256<int> left,
            Vector256<int> top,
            Vector256<int> topLeft,
            Vector256<int> topRight,
            Vector256<int> leftLeft,
            Vector256<int> topTop,
            Vector256<int> topRightRight);

        /// <summary>
        /// Predicts 16 columns.
        /// </summary>
        /// <param name="left">The W lanes.</param>
        /// <param name="top">The N lanes.</param>
        /// <param name="topLeft">The NW lanes.</param>
        /// <param name="topRight">The NE lanes.</param>
        /// <param name="leftLeft">The WW lanes.</param>
        /// <param name="topTop">The NN lanes.</param>
        /// <param name="topRightRight">The NEE lanes.</param>
        /// <returns>The predictions.</returns>
        static abstract Vector512<int> Invoke(
            Vector512<int> left,
            Vector512<int> top,
            Vector512<int> topLeft,
            Vector512<int> topRight,
            Vector512<int> leftLeft,
            Vector512<int> topTop,
            Vector512<int> topRightRight);
    }

    /// <summary>
    /// Computes properties 2 through 14 of one channel row.
    /// </summary>
    /// <param name="row">The current channel row.</param>
    /// <param name="topRow">The preceding row with the same width, or empty for row zero.</param>
    /// <param name="topTopRow">The row two rows up with the same width, or empty for rows zero and one.</param>
    /// <param name="y">The row coordinate, stored as property 2.</param>
    /// <param name="properties">The property-major rows. Rows 2 through 14 receive <paramref name="row"/>.Length values each.</param>
    /// <param name="stride">The distance between two property rows, at least the row width.</param>
    /// <remarks>
    /// Rows 0 and 1 are constant for a channel. The caller fills them once when it needs them.
    /// </remarks>
    public static void ComputeRow(ReadOnlySpan<int> row, ReadOnlySpan<int> topRow, ReadOnlySpan<int> topTopRow, int y, Span<int> properties, int stride)
    {
        int width = row.Length;
        bool hasTop = !topRow.IsEmpty;
        bool hasTopTop = !topTopRow.IsEmpty;
        properties.Slice(RowProperty * stride, width).Fill(y);

        // Slicing each row once validates the complete store range. The vector stores below then need no bounds checks.
        ref int columnRow = ref GetPropertyRow(properties, 3, stride, width);
        ref int topMagnitudeRow = ref GetPropertyRow(properties, 4, stride, width);
        ref int leftMagnitudeRow = ref GetPropertyRow(properties, 5, stride, width);
        ref int topRowProperty = ref GetPropertyRow(properties, 6, stride, width);
        ref int leftRowProperty = ref GetPropertyRow(properties, 7, stride, width);
        ref int gradientChangeRow = ref GetPropertyRow(properties, 8, stride, width);
        ref int gradientRow = ref GetPropertyRow(properties, GradientProperty, stride, width);
        ref int leftDifferenceRow = ref GetPropertyRow(properties, 10, stride, width);
        ref int topLeftDifferenceRow = ref GetPropertyRow(properties, 11, stride, width);
        ref int topRightDifferenceRow = ref GetPropertyRow(properties, 12, stride, width);
        ref int topTopDifferenceRow = ref GetPropertyRow(properties, 13, stride, width);
        ref int leftLeftDifferenceRow = ref GetPropertyRow(properties, 14, stride, width);

        ref int input = ref MemoryMarshal.GetReference(row);
        ref int above = ref MemoryMarshal.GetReference(topRow);
        ref int aboveAbove = ref MemoryMarshal.GetReference(topTopRow);

        // Columns zero and one use the W and WW edge rules. Process them before any vector load reads column x-2.
        int x = 0;
        for (; x < Math.Min(2, width); x++)
        {
            ComputeSample(row, topRow, topTopRow, x, properties, stride);
        }

        // Vector columns satisfy 2 <= x and x+1 < width, so W, WW, N, NW and NE are direct loads.
        // On row zero N, NW and NE are W. On rows zero and one NN is N. Each lane owns one column.
        // Property 8 needs property 9 of column x-1: W(x-1)+N(x-1)-NW(x-1) is WW+NW-N(x-2), or WW on row zero.
        // The lanes compute it from loads, so no lane reads a value that another lane of the same block stores.
        int end = Math.Max(width - 1, x);
        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = (end - x).Vector512Count<int>();
            for (nuint block = 0; block < count; block++, x += Vector512<int>.Count)
            {
                nuint offset = (nuint)x;
                Vector512<int> left = Vector512.LoadUnsafe(ref input, offset - 1);
                Vector512<int> leftLeft = Vector512.LoadUnsafe(ref input, offset - 2);
                Vector512<int> top = hasTop ? Vector512.LoadUnsafe(ref above, offset) : left;
                Vector512<int> topLeft = hasTop ? Vector512.LoadUnsafe(ref above, offset - 1) : left;
                Vector512<int> topRight = hasTop ? Vector512.LoadUnsafe(ref above, offset + 1) : left;
                Vector512<int> topTop = hasTopTop ? Vector512.LoadUnsafe(ref aboveAbove, offset) : top;
                Vector512<int> previousGradient = hasTop ? leftLeft + topLeft - Vector512.LoadUnsafe(ref above, offset - 2) : leftLeft;

                Vector512.CreateSequence(x, 1).StoreUnsafe(ref columnRow, offset);
                Vector512.Abs(top).StoreUnsafe(ref topMagnitudeRow, offset);
                Vector512.Abs(left).StoreUnsafe(ref leftMagnitudeRow, offset);
                top.StoreUnsafe(ref topRowProperty, offset);
                left.StoreUnsafe(ref leftRowProperty, offset);
                (left - previousGradient).StoreUnsafe(ref gradientChangeRow, offset);
                (left + top - topLeft).StoreUnsafe(ref gradientRow, offset);
                (left - topLeft).StoreUnsafe(ref leftDifferenceRow, offset);
                (topLeft - top).StoreUnsafe(ref topLeftDifferenceRow, offset);
                (top - topRight).StoreUnsafe(ref topRightDifferenceRow, offset);
                (top - topTop).StoreUnsafe(ref topTopDifferenceRow, offset);
                (left - leftLeft).StoreUnsafe(ref leftLeftDifferenceRow, offset);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (end - x).Vector256Count<int>();
            for (nuint block = 0; block < count; block++, x += Vector256<int>.Count)
            {
                nuint offset = (nuint)x;
                Vector256<int> left = Vector256.LoadUnsafe(ref input, offset - 1);
                Vector256<int> leftLeft = Vector256.LoadUnsafe(ref input, offset - 2);
                Vector256<int> top = hasTop ? Vector256.LoadUnsafe(ref above, offset) : left;
                Vector256<int> topLeft = hasTop ? Vector256.LoadUnsafe(ref above, offset - 1) : left;
                Vector256<int> topRight = hasTop ? Vector256.LoadUnsafe(ref above, offset + 1) : left;
                Vector256<int> topTop = hasTopTop ? Vector256.LoadUnsafe(ref aboveAbove, offset) : top;
                Vector256<int> previousGradient = hasTop ? leftLeft + topLeft - Vector256.LoadUnsafe(ref above, offset - 2) : leftLeft;

                Vector256.CreateSequence(x, 1).StoreUnsafe(ref columnRow, offset);
                Vector256.Abs(top).StoreUnsafe(ref topMagnitudeRow, offset);
                Vector256.Abs(left).StoreUnsafe(ref leftMagnitudeRow, offset);
                top.StoreUnsafe(ref topRowProperty, offset);
                left.StoreUnsafe(ref leftRowProperty, offset);
                (left - previousGradient).StoreUnsafe(ref gradientChangeRow, offset);
                (left + top - topLeft).StoreUnsafe(ref gradientRow, offset);
                (left - topLeft).StoreUnsafe(ref leftDifferenceRow, offset);
                (topLeft - top).StoreUnsafe(ref topLeftDifferenceRow, offset);
                (top - topRight).StoreUnsafe(ref topRightDifferenceRow, offset);
                (top - topTop).StoreUnsafe(ref topTopDifferenceRow, offset);
                (left - leftLeft).StoreUnsafe(ref leftLeftDifferenceRow, offset);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint count = (end - x).Vector128Count<int>();
            for (nuint block = 0; block < count; block++, x += Vector128<int>.Count)
            {
                nuint offset = (nuint)x;
                Vector128<int> left = Vector128.LoadUnsafe(ref input, offset - 1);
                Vector128<int> leftLeft = Vector128.LoadUnsafe(ref input, offset - 2);
                Vector128<int> top = hasTop ? Vector128.LoadUnsafe(ref above, offset) : left;
                Vector128<int> topLeft = hasTop ? Vector128.LoadUnsafe(ref above, offset - 1) : left;
                Vector128<int> topRight = hasTop ? Vector128.LoadUnsafe(ref above, offset + 1) : left;
                Vector128<int> topTop = hasTopTop ? Vector128.LoadUnsafe(ref aboveAbove, offset) : top;
                Vector128<int> previousGradient = hasTop ? leftLeft + topLeft - Vector128.LoadUnsafe(ref above, offset - 2) : leftLeft;

                Vector128.CreateSequence(x, 1).StoreUnsafe(ref columnRow, offset);
                Vector128.Abs(top).StoreUnsafe(ref topMagnitudeRow, offset);
                Vector128.Abs(left).StoreUnsafe(ref leftMagnitudeRow, offset);
                top.StoreUnsafe(ref topRowProperty, offset);
                left.StoreUnsafe(ref leftRowProperty, offset);
                (left - previousGradient).StoreUnsafe(ref gradientChangeRow, offset);
                (left + top - topLeft).StoreUnsafe(ref gradientRow, offset);
                (left - topLeft).StoreUnsafe(ref leftDifferenceRow, offset);
                (topLeft - top).StoreUnsafe(ref topLeftDifferenceRow, offset);
                (top - topRight).StoreUnsafe(ref topRightDifferenceRow, offset);
                (top - topTop).StoreUnsafe(ref topTopDifferenceRow, offset);
                (left - leftLeft).StoreUnsafe(ref leftLeftDifferenceRow, offset);
            }
        }

        // The remaining columns include the last column, where NE is N. Property 8 reads the stored property 9 of x-1.
        for (; x < width; x++)
        {
            ComputeSample(row, topRow, topTopRow, x, properties, stride);
        }
    }

    /// <summary>
    /// Computes property 9, the local gradient W+N-NW, of one channel row.
    /// </summary>
    /// <param name="row">The current channel row.</param>
    /// <param name="topRow">The preceding row with the same width, or empty for row zero.</param>
    /// <param name="destination">One property value for each column of <paramref name="row"/>.</param>
    public static void ComputeGradientRow(ReadOnlySpan<int> row, ReadOnlySpan<int> topRow, Span<int> destination)
    {
        int width = row.Length;
        bool hasTop = !topRow.IsEmpty;
        ref int input = ref MemoryMarshal.GetReference(row);
        ref int above = ref MemoryMarshal.GetReference(topRow);
        ref int output = ref MemoryMarshal.GetReference(destination[..width]);

        // At column zero W and NW are both N (or zero on row zero), so the property is N there.
        destination[0] = hasTop ? topRow[0] : 0;

        // Each lane owns one column x >= 1. W is a direct load. On row zero N and NW are W, so the property is W.
        int x = 1;
        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = (width - x).Vector512Count<int>();
            for (nuint block = 0; block < count; block++, x += Vector512<int>.Count)
            {
                nuint offset = (nuint)x;
                Vector512<int> left = Vector512.LoadUnsafe(ref input, offset - 1);
                Vector512<int> gradient = hasTop ? left + Vector512.LoadUnsafe(ref above, offset) - Vector512.LoadUnsafe(ref above, offset - 1) : left;
                gradient.StoreUnsafe(ref output, offset);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (width - x).Vector256Count<int>();
            for (nuint block = 0; block < count; block++, x += Vector256<int>.Count)
            {
                nuint offset = (nuint)x;
                Vector256<int> left = Vector256.LoadUnsafe(ref input, offset - 1);
                Vector256<int> gradient = hasTop ? left + Vector256.LoadUnsafe(ref above, offset) - Vector256.LoadUnsafe(ref above, offset - 1) : left;
                gradient.StoreUnsafe(ref output, offset);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint count = (width - x).Vector128Count<int>();
            for (nuint block = 0; block < count; block++, x += Vector128<int>.Count)
            {
                nuint offset = (nuint)x;
                Vector128<int> left = Vector128.LoadUnsafe(ref input, offset - 1);
                Vector128<int> gradient = hasTop ? left + Vector128.LoadUnsafe(ref above, offset) - Vector128.LoadUnsafe(ref above, offset - 1) : left;
                gradient.StoreUnsafe(ref output, offset);
            }
        }

        // The same wrapping equation handles the tail and the complete scalar fallback.
        for (; x < width; x++)
        {
            int left = row[x - 1];
            destination[x] = hasTop ? left + topRow[x] - topRow[x - 1] : left;
        }
    }

    /// <summary>
    /// Computes the reference-channel properties of one channel row.
    /// </summary>
    /// <param name="channels">The stream's channels with signed 32-bit storage.</param>
    /// <param name="channelIndex">The current channel. Earlier channels with the same shape are references, newest first.</param>
    /// <param name="y">The row coordinate.</param>
    /// <param name="referenceCount">The number of reference channels that the tree can read.</param>
    /// <param name="properties">The property-major rows. Rows 16 through 16+4*referenceCount-1 receive one value per column.</param>
    /// <param name="stride">The distance between two property rows, at least the row width.</param>
    /// <remarks>
    /// For each reference the four rows hold |value|, value, |value - gradient| and value - gradient. The gradient is
    /// the clamped gradient of the reference with its own edge rule: W is zero at column zero, N is W on row zero,
    /// and NW is W at column zero or on row zero. Rows of missing references are zero.
    /// </remarks>
    public static void ComputeReferenceRows(
        ReadOnlySpan<JxlModularChannel> channels,
        int channelIndex,
        int y,
        int referenceCount,
        Span<int> properties,
        int stride)
    {
        JxlModularChannel channel = channels[channelIndex];
        int width = channel.Width;
        int found = 0;
        for (int previous = channelIndex - 1; previous >= 0 && found < referenceCount; previous--)
        {
            JxlModularChannel reference = channels[previous];
            if (!channel.HasSameShape(reference))
            {
                continue;
            }

            ReadOnlySpan<int> source = reference.GetRow<int>(y);
            ReadOnlySpan<int> sourceTop = y == 0 ? source : reference.GetRow<int>(y - 1);
            int first = (FirstReferenceProperty + (found * PropertiesPerReference)) * stride;

            // The shared reference operator owns these equations. It accepts blocks of at most 64 columns.
            for (int start = 0; start < width; start += ReferenceBlockLength)
            {
                int length = Math.Min(ReferenceBlockLength, width - start);
                JxlModularPredictor.PrepareReferences(
                    source,
                    sourceTop,
                    start,
                    y != 0,
                    properties.Slice(first + start, length),
                    properties.Slice(first + stride + start, length),
                    properties.Slice(first + (2 * stride) + start, length),
                    properties.Slice(first + (3 * stride) + start, length));
            }

            found++;
        }

        // A tree can name more references than the stream contains. Their properties are zero.
        int end = FirstReferenceProperty + (referenceCount * PropertiesPerReference);
        for (int property = FirstReferenceProperty + (found * PropertiesPerReference); property < end; property++)
        {
            properties.Slice(property * stride, width).Clear();
        }
    }

    /// <summary>
    /// Computes property 15 and the weighted prediction of every column of one row, then advances the weighted state.
    /// </summary>
    /// <param name="predictor">The weighted predictor, reset for this channel before its first row.</param>
    /// <param name="errors">The error rows of <paramref name="predictor"/>.</param>
    /// <param name="row">The current channel row. Its values update the weighted state.</param>
    /// <param name="topRow">The preceding row with the same width, or empty for row zero.</param>
    /// <param name="topTopRow">The row two rows up with the same width, or empty for rows zero and one.</param>
    /// <param name="y">The row coordinate.</param>
    /// <param name="errorProperties">One property 15 value for each column.</param>
    /// <param name="predictions">One weighted prediction for each column.</param>
    /// <remarks>
    /// The weighted state of a column depends on the error of the preceding column, so this loop is serial in x.
    /// The state reads only sample values, not tree decisions, so the encoder can run it before leaf selection.
    /// </remarks>
    public static void ComputeWeightedRow(
        ref JxlWeightedPredictor predictor,
        Span<int> errors,
        ReadOnlySpan<int> row,
        ReadOnlySpan<int> topRow,
        ReadOnlySpan<int> topTopRow,
        int y,
        Span<int> errorProperties,
        Span<long> predictions)
    {
        int width = row.Length;
        bool hasTop = !topRow.IsEmpty;
        bool hasTopTop = !topTopRow.IsEmpty;
        errorProperties = errorProperties[..width];
        predictions = predictions[..width];

        for (int x = 0; x < width; x++)
        {
            int property;
            if (x == 0 || x == width - 1)
            {
                // The outer columns use the W, NW and NE edge rules, and the general error-row access.
                predictions[x] = PredictWeighted(ref predictor, errors, row, topRow, topTopRow, x, y, out property);
            }
            else
            {
                // Interior columns have both W and NE. On row zero N, NW and NE are W. On rows zero and one NN is N.
                int left = row[x - 1];
                int top = hasTop ? topRow[x] : left;
                int topLeft = hasTop ? topRow[x - 1] : left;
                int topRight = hasTop ? topRow[x + 1] : left;
                int topTop = hasTopTop ? topTopRow[x] : top;
                predictions[x] = predictor.PredictInterior(errors, x, y, left, top, topLeft, topRight, topTop, out property);
            }

            errorProperties[x] = property;
            predictor.Update(errors, x, y, row[x]);
        }
    }

    /// <summary>
    /// Computes the weighted prediction of one sample with the format edge rules.
    /// </summary>
    /// <param name="predictor">The weighted predictor state of the channel.</param>
    /// <param name="errors">The error rows of <paramref name="predictor"/>.</param>
    /// <param name="row">The current channel row. Only the values left of <paramref name="x"/> are read.</param>
    /// <param name="topRow">The preceding row with the same width, or empty for row zero.</param>
    /// <param name="topTopRow">The row two rows up with the same width, or empty for rows zero and one.</param>
    /// <param name="x">The column.</param>
    /// <param name="y">The row coordinate.</param>
    /// <param name="property">The value of property 15, the maximum error of the neighbors.</param>
    /// <returns>The weighted prediction.</returns>
    /// <remarks>The caller calls <see cref="JxlWeightedPredictor.Update"/> with the sample value before it predicts the next sample.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long PredictWeighted(
        ref JxlWeightedPredictor predictor,
        ReadOnlySpan<int> errors,
        ReadOnlySpan<int> row,
        ReadOnlySpan<int> topRow,
        ReadOnlySpan<int> topTopRow,
        int x,
        int y,
        out int property)
    {
        LoadNeighbors(row, topRow, topTopRow, x, out int left, out int top, out int topLeft, out int topRight, out _, out int topTop, out _);
        return predictor.Predict(errors, x, y, left, top, topLeft, topRight, topTop, out property);
    }

    /// <summary>
    /// Computes the prediction of one predictor for one sample.
    /// </summary>
    /// <param name="predictor">The predictor code, from 0 through 13.</param>
    /// <param name="row">The current channel row.</param>
    /// <param name="topRow">The preceding row with the same width, or empty for row zero.</param>
    /// <param name="topTopRow">The row two rows up with the same width, or empty for rows zero and one.</param>
    /// <param name="x">The column.</param>
    /// <param name="weightedPrediction">The weighted prediction of this sample. Only predictor 6 reads it.</param>
    /// <returns>The prediction before the leaf offset.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long Predict(byte predictor, ReadOnlySpan<int> row, ReadOnlySpan<int> topRow, ReadOnlySpan<int> topTopRow, int x, long weightedPrediction)
    {
        if (predictor == WeightedPredictor)
        {
            return weightedPrediction;
        }

        LoadNeighbors(
            row, topRow, topTopRow, x, out int left, out int top, out int topLeft, out int topRight, out int leftLeft, out int topTop, out int topRightRight);

        return JxlModularPredictor.Predict(predictor, left, top, topLeft, topRight, leftLeft, topTop, topRightRight);
    }

    /// <summary>
    /// Computes the predictions of all 14 predictors for one sample.
    /// </summary>
    /// <param name="row">The current channel row.</param>
    /// <param name="topRow">The preceding row with the same width, or empty for row zero.</param>
    /// <param name="topTopRow">The row two rows up with the same width, or empty for rows zero and one.</param>
    /// <param name="x">The column.</param>
    /// <param name="weightedPrediction">The weighted prediction of this sample, stored at index 6.</param>
    /// <param name="predictions">At least 14 values. Index p receives the prediction of predictor p.</param>
    public static void PredictAll(
        ReadOnlySpan<int> row,
        ReadOnlySpan<int> topRow,
        ReadOnlySpan<int> topTopRow,
        int x,
        long weightedPrediction,
        Span<long> predictions)
    {
        LoadNeighbors(
            row, topRow, topTopRow, x, out int left, out int top, out int topLeft, out int topRight, out int leftLeft, out int topTop, out int topRightRight);

        predictions = predictions[..PredictorCount];
        for (int p = 0; p < PredictorCount; p++)
        {
            predictions[p] = JxlModularPredictor.Predict((byte)p, left, top, topLeft, topRight, leftLeft, topTop, topRightRight);
        }

        // The shared scalar equations do not contain the weighted predictor. Its prediction comes from the serial weighted state.
        predictions[WeightedPredictor] = weightedPrediction;
    }

    /// <summary>
    /// Packs the residuals of one row for a fixed predictor and a power-of-two residual multiplier.
    /// </summary>
    /// <param name="predictor">The predictor code, from 0 through 13, except 6 (weighted).</param>
    /// <param name="multiplierShift">The base-two logarithm of the leaf multiplier.</param>
    /// <param name="row">The current channel row.</param>
    /// <param name="topRow">The preceding row with the same width, or empty for row zero.</param>
    /// <param name="topTopRow">The row two rows up with the same width, or empty for rows zero and one.</param>
    /// <param name="destination">One zigzag value, JxlSignedPacking.PackSigned((value - prediction) >> multiplierShift), for each column.</param>
    /// <remarks>
    /// The caller selects the predictor so that value - prediction fits signed 32-bit storage for every sample.
    /// Then the wrapped int residual equals the wide residual, and an int shift equals the wide shift.
    /// </remarks>
    public static void PackResiduals(
        byte predictor,
        int multiplierShift,
        ReadOnlySpan<int> row,
        ReadOnlySpan<int> topRow,
        ReadOnlySpan<int> topTopRow,
        Span<uint> destination)
    {
        // Select the predictor once per row. The closed operator types remove the predictor test from every SIMD block.
        switch (predictor)
        {
            case 0:
                PackResiduals<ZeroOperator>(predictor, multiplierShift, row, topRow, topTopRow, destination);
                break;
            case 1:
                PackResiduals<LeftOperator>(predictor, multiplierShift, row, topRow, topTopRow, destination);
                break;
            case 2:
                PackResiduals<TopOperator>(predictor, multiplierShift, row, topRow, topTopRow, destination);
                break;
            case 3:
                PackResiduals<AverageLeftTopOperator>(predictor, multiplierShift, row, topRow, topTopRow, destination);
                break;
            case 4:
                PackResiduals<SelectOperator>(predictor, multiplierShift, row, topRow, topTopRow, destination);
                break;
            case GradientPredictor:
                // The shared gradient packer owns the clamped-gradient equation and the leaf division.
                JxlModularPredictor.PackGradientResiduals(multiplierShift, row, topRow, destination);
                break;
            case 7:
                PackResiduals<TopRightOperator>(predictor, multiplierShift, row, topRow, topTopRow, destination);
                break;
            case 8:
                PackResiduals<TopLeftOperator>(predictor, multiplierShift, row, topRow, topTopRow, destination);
                break;
            case 9:
                PackResiduals<LeftLeftOperator>(predictor, multiplierShift, row, topRow, topTopRow, destination);
                break;
            case 10:
                PackResiduals<AverageLeftTopLeftOperator>(predictor, multiplierShift, row, topRow, topTopRow, destination);
                break;
            case 11:
                PackResiduals<AverageTopTopLeftOperator>(predictor, multiplierShift, row, topRow, topTopRow, destination);
                break;
            case 12:
                PackResiduals<AverageTopTopRightOperator>(predictor, multiplierShift, row, topRow, topTopRow, destination);
                break;
            default:
                PackResiduals<Average4Operator>(predictor, multiplierShift, row, topRow, topTopRow, destination);
                break;
        }
    }

    /// <summary>
    /// Packs the residuals of one row with one selected predictor operator.
    /// </summary>
    /// <typeparam name="TOperator">The predictor arithmetic selected before traversal.</typeparam>
    /// <param name="predictor">The predictor code of the operator. The scalar edge columns use the shared scalar equations.</param>
    /// <param name="multiplierShift">The base-two logarithm of the leaf multiplier.</param>
    /// <param name="row">The current channel row.</param>
    /// <param name="topRow">The preceding row with the same width, or empty for row zero.</param>
    /// <param name="topTopRow">The row two rows up with the same width, or empty for rows zero and one.</param>
    /// <param name="destination">One zigzag value for each column.</param>
    private static void PackResiduals<TOperator>(
        byte predictor,
        int multiplierShift,
        ReadOnlySpan<int> row,
        ReadOnlySpan<int> topRow,
        ReadOnlySpan<int> topTopRow,
        Span<uint> destination)
        where TOperator : struct, IPredictorOperator
    {
        int width = row.Length;
        bool hasTop = !topRow.IsEmpty;
        bool hasTopTop = !topTopRow.IsEmpty;
        ref int input = ref MemoryMarshal.GetReference(row);
        ref int above = ref MemoryMarshal.GetReference(topRow);
        ref int aboveAbove = ref MemoryMarshal.GetReference(topTopRow);
        ref uint output = ref MemoryMarshal.GetReference(destination[..width]);

        // Columns zero and one use the W and WW edge rules. Process them before any vector load reads column x-2.
        int x = 0;
        for (; x < Math.Min(2, width); x++)
        {
            destination[x] = PackResidual(predictor, multiplierShift, row, topRow, topTopRow, x);
        }

        // Vector columns satisfy 2 <= x and x+2 < width, so all seven neighbors are direct loads. On row zero
        // N, NW, NE and NEE are W. On rows zero and one NN is N. Each lane owns one column.
        int end = Math.Max(width - 2, x);
        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = (end - x).Vector512Count<int>();
            for (nuint block = 0; block < count; block++, x += Vector512<int>.Count)
            {
                nuint offset = (nuint)x;
                Vector512<int> value = Vector512.LoadUnsafe(ref input, offset);
                Vector512<int> left = Vector512.LoadUnsafe(ref input, offset - 1);
                Vector512<int> leftLeft = Vector512.LoadUnsafe(ref input, offset - 2);
                Vector512<int> top = hasTop ? Vector512.LoadUnsafe(ref above, offset) : left;
                Vector512<int> topLeft = hasTop ? Vector512.LoadUnsafe(ref above, offset - 1) : left;
                Vector512<int> topRight = hasTop ? Vector512.LoadUnsafe(ref above, offset + 1) : left;
                Vector512<int> topRightRight = hasTop ? Vector512.LoadUnsafe(ref above, offset + 2) : left;
                Vector512<int> topTop = hasTopTop ? Vector512.LoadUnsafe(ref aboveAbove, offset) : top;
                Vector512<int> residual = (value - TOperator.Invoke(left, top, topLeft, topRight, leftLeft, topTop, topRightRight)) >> multiplierShift;
                JxlSignedPacking.PackSigned(residual).StoreUnsafe(ref output, offset);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (end - x).Vector256Count<int>();
            for (nuint block = 0; block < count; block++, x += Vector256<int>.Count)
            {
                nuint offset = (nuint)x;
                Vector256<int> value = Vector256.LoadUnsafe(ref input, offset);
                Vector256<int> left = Vector256.LoadUnsafe(ref input, offset - 1);
                Vector256<int> leftLeft = Vector256.LoadUnsafe(ref input, offset - 2);
                Vector256<int> top = hasTop ? Vector256.LoadUnsafe(ref above, offset) : left;
                Vector256<int> topLeft = hasTop ? Vector256.LoadUnsafe(ref above, offset - 1) : left;
                Vector256<int> topRight = hasTop ? Vector256.LoadUnsafe(ref above, offset + 1) : left;
                Vector256<int> topRightRight = hasTop ? Vector256.LoadUnsafe(ref above, offset + 2) : left;
                Vector256<int> topTop = hasTopTop ? Vector256.LoadUnsafe(ref aboveAbove, offset) : top;
                Vector256<int> residual = (value - TOperator.Invoke(left, top, topLeft, topRight, leftLeft, topTop, topRightRight)) >> multiplierShift;
                JxlSignedPacking.PackSigned(residual).StoreUnsafe(ref output, offset);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint count = (end - x).Vector128Count<int>();
            for (nuint block = 0; block < count; block++, x += Vector128<int>.Count)
            {
                nuint offset = (nuint)x;
                Vector128<int> value = Vector128.LoadUnsafe(ref input, offset);
                Vector128<int> left = Vector128.LoadUnsafe(ref input, offset - 1);
                Vector128<int> leftLeft = Vector128.LoadUnsafe(ref input, offset - 2);
                Vector128<int> top = hasTop ? Vector128.LoadUnsafe(ref above, offset) : left;
                Vector128<int> topLeft = hasTop ? Vector128.LoadUnsafe(ref above, offset - 1) : left;
                Vector128<int> topRight = hasTop ? Vector128.LoadUnsafe(ref above, offset + 1) : left;
                Vector128<int> topRightRight = hasTop ? Vector128.LoadUnsafe(ref above, offset + 2) : left;
                Vector128<int> topTop = hasTopTop ? Vector128.LoadUnsafe(ref aboveAbove, offset) : top;
                Vector128<int> residual = (value - TOperator.Invoke(left, top, topLeft, topRight, leftLeft, topTop, topRightRight)) >> multiplierShift;
                JxlSignedPacking.PackSigned(residual).StoreUnsafe(ref output, offset);
            }
        }

        // The last two columns use the NE and NEE edge rules. The shared scalar equations also handle the tail.
        for (; x < width; x++)
        {
            destination[x] = PackResidual(predictor, multiplierShift, row, topRow, topTopRow, x);
        }
    }

    /// <summary>
    /// Loads the seven prediction neighbors of one sample with the format edge rules.
    /// </summary>
    /// <param name="row">The current channel row.</param>
    /// <param name="topRow">The preceding row, or empty for row zero.</param>
    /// <param name="topTopRow">The row two rows up, or empty for rows zero and one.</param>
    /// <param name="x">The column.</param>
    /// <param name="left">The W neighbor.</param>
    /// <param name="top">The N neighbor.</param>
    /// <param name="topLeft">The NW neighbor.</param>
    /// <param name="topRight">The NE neighbor.</param>
    /// <param name="leftLeft">The WW neighbor.</param>
    /// <param name="topTop">The NN neighbor.</param>
    /// <param name="topRightRight">The NEE neighbor.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void LoadNeighbors(
        ReadOnlySpan<int> row,
        ReadOnlySpan<int> topRow,
        ReadOnlySpan<int> topTopRow,
        int x,
        out int left,
        out int top,
        out int topLeft,
        out int topRight,
        out int leftLeft,
        out int topTop,
        out int topRightRight)
    {
        bool hasTop = !topRow.IsEmpty;
        int width = row.Length;
        left = x != 0 ? row[x - 1] : hasTop ? topRow[0] : 0;
        top = hasTop ? topRow[x] : left;
        topLeft = x != 0 && hasTop ? topRow[x - 1] : left;
        topRight = hasTop && x + 1 < width ? topRow[x + 1] : top;
        leftLeft = x > 1 ? row[x - 2] : left;
        topTop = !topTopRow.IsEmpty ? topTopRow[x] : top;
        topRightRight = hasTop && x + 2 < width ? topRow[x + 2] : topRight;
    }

    /// <summary>
    /// Computes properties 3 through 14 of one column with the scalar edge rules.
    /// </summary>
    /// <param name="row">The current channel row.</param>
    /// <param name="topRow">The preceding row, or empty for row zero.</param>
    /// <param name="topTopRow">The row two rows up, or empty for rows zero and one.</param>
    /// <param name="x">The column. Property 9 of column x-1 is already stored.</param>
    /// <param name="properties">The property-major rows.</param>
    /// <param name="stride">The distance between two property rows.</param>
    private static void ComputeSample(ReadOnlySpan<int> row, ReadOnlySpan<int> topRow, ReadOnlySpan<int> topTopRow, int x, Span<int> properties, int stride)
    {
        LoadNeighbors(row, topRow, topTopRow, x, out int left, out int top, out int topLeft, out int topRight, out int leftLeft, out int topTop, out _);

        // Property 8 reads the gradient of the preceding column, which is zero at the start of each row.
        int previousGradient = x == 0 ? 0 : properties[(GradientProperty * stride) + x - 1];

        // Numerics.Abs has no branch. Its int.MinValue result wraps to int.MinValue, like the low 32 bits of the wide magnitude.
        properties[(3 * stride) + x] = x;
        properties[(4 * stride) + x] = Numerics.Abs(top);
        properties[(5 * stride) + x] = Numerics.Abs(left);
        properties[(6 * stride) + x] = top;
        properties[(7 * stride) + x] = left;
        properties[(8 * stride) + x] = left - previousGradient;
        properties[(GradientProperty * stride) + x] = left + top - topLeft;
        properties[(10 * stride) + x] = left - topLeft;
        properties[(11 * stride) + x] = topLeft - top;
        properties[(12 * stride) + x] = top - topRight;
        properties[(13 * stride) + x] = top - topTop;
        properties[(14 * stride) + x] = left - leftLeft;
    }

    /// <summary>
    /// Borrows the first value of one property row after the row range has been validated.
    /// </summary>
    /// <param name="properties">The property-major rows.</param>
    /// <param name="property">The property index.</param>
    /// <param name="stride">The distance between two property rows.</param>
    /// <param name="width">The row width.</param>
    /// <returns>A reference to column zero of the property row.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ref int GetPropertyRow(Span<int> properties, int property, int stride, int width)
        => ref MemoryMarshal.GetReference(properties.Slice(property * stride, width));

    /// <summary>
    /// Packs the residual of one sample with the scalar edge rules.
    /// </summary>
    /// <param name="predictor">The predictor code, except 6.</param>
    /// <param name="multiplierShift">The base-two logarithm of the leaf multiplier.</param>
    /// <param name="row">The current channel row.</param>
    /// <param name="topRow">The preceding row, or empty for row zero.</param>
    /// <param name="topTopRow">The row two rows up, or empty for rows zero and one.</param>
    /// <param name="x">The column.</param>
    /// <returns>The zigzag value of the shifted residual.</returns>
    private static uint PackResidual(byte predictor, int multiplierShift, ReadOnlySpan<int> row, ReadOnlySpan<int> topRow, ReadOnlySpan<int> topTopRow, int x)
    {
        // The residual fits int by the caller's predictor choice, so its low 32 bits are the exact residual.
        int residual = (int)(row[x] - Predict(predictor, row, topRow, topTopRow, x, 0)) >> multiplierShift;
        return JxlSignedPacking.PackSigned(residual);
    }

    /// <summary>
    /// Computes predictor 13, (6N - 2NN + 7W + WW + NEE + 3NE + 8) / 16 rounded toward zero, in 8 long lanes.
    /// </summary>
    /// <param name="left">The widened W lanes.</param>
    /// <param name="top">The widened N lanes.</param>
    /// <param name="topRight">The widened NE lanes.</param>
    /// <param name="leftLeft">The widened WW lanes.</param>
    /// <param name="topTop">The widened NN lanes.</param>
    /// <param name="topRightRight">The widened NEE lanes.</param>
    /// <returns>The exact wide predictions.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<long> WeightedAverage(
        Vector512<long> left, Vector512<long> top, Vector512<long> topRight, Vector512<long> leftLeft, Vector512<long> topTop, Vector512<long> topRightRight)
    {
        // Shifts and adds replace the small constant products; long lane multiplication needs AVX-512 DQ.
        // Adding 15 to a negative sum before the arithmetic shift rounds toward zero, like integer division by 16.
        Vector512<long> sum = (top << 2) + (top << 1) - (topTop << 1) + (left << 3) - left + leftLeft + topRightRight + (topRight << 1) + topRight
            + Vector512.Create(8L);

        return (sum + ((sum >> 63) & Vector512.Create(15L))) >> 4;
    }

    /// <summary>
    /// Computes predictor 13, (6N - 2NN + 7W + WW + NEE + 3NE + 8) / 16 rounded toward zero, in 4 long lanes.
    /// </summary>
    /// <param name="left">The widened W lanes.</param>
    /// <param name="top">The widened N lanes.</param>
    /// <param name="topRight">The widened NE lanes.</param>
    /// <param name="leftLeft">The widened WW lanes.</param>
    /// <param name="topTop">The widened NN lanes.</param>
    /// <param name="topRightRight">The widened NEE lanes.</param>
    /// <returns>The exact wide predictions.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<long> WeightedAverage(
        Vector256<long> left, Vector256<long> top, Vector256<long> topRight, Vector256<long> leftLeft, Vector256<long> topTop, Vector256<long> topRightRight)
    {
        // Shifts and adds replace the small constant products; long lane multiplication needs AVX-512 DQ.
        // Adding 15 to a negative sum before the arithmetic shift rounds toward zero, like integer division by 16.
        Vector256<long> sum = (top << 2) + (top << 1) - (topTop << 1) + (left << 3) - left + leftLeft + topRightRight + (topRight << 1) + topRight
            + Vector256.Create(8L);

        return (sum + ((sum >> 63) & Vector256.Create(15L))) >> 4;
    }

    /// <summary>
    /// Computes predictor 13, (6N - 2NN + 7W + WW + NEE + 3NE + 8) / 16 rounded toward zero, in 2 long lanes.
    /// </summary>
    /// <param name="left">The widened W lanes.</param>
    /// <param name="top">The widened N lanes.</param>
    /// <param name="topRight">The widened NE lanes.</param>
    /// <param name="leftLeft">The widened WW lanes.</param>
    /// <param name="topTop">The widened NN lanes.</param>
    /// <param name="topRightRight">The widened NEE lanes.</param>
    /// <returns>The exact wide predictions.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<long> WeightedAverage(
        Vector128<long> left, Vector128<long> top, Vector128<long> topRight, Vector128<long> leftLeft, Vector128<long> topTop, Vector128<long> topRightRight)
    {
        // Shifts and adds replace the small constant products; long lane multiplication needs AVX-512 DQ.
        // Adding 15 to a negative sum before the arithmetic shift rounds toward zero, like integer division by 16.
        Vector128<long> sum = (top << 2) + (top << 1) - (topTop << 1) + (left << 3) - left + leftLeft + topRightRight + (topRight << 1) + topRight
            + Vector128.Create(8L);

        return (sum + ((sum >> 63) & Vector128.Create(15L))) >> 4;
    }

    /// <summary>
    /// Predictor 0: zero.
    /// </summary>
    private readonly struct ZeroOperator : IPredictorOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<int> Invoke(
            Vector128<int> left,
            Vector128<int> top,
            Vector128<int> topLeft,
            Vector128<int> topRight,
            Vector128<int> leftLeft,
            Vector128<int> topTop,
            Vector128<int> topRightRight)
            => Vector128<int>.Zero;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<int> Invoke(
            Vector256<int> left,
            Vector256<int> top,
            Vector256<int> topLeft,
            Vector256<int> topRight,
            Vector256<int> leftLeft,
            Vector256<int> topTop,
            Vector256<int> topRightRight)
            => Vector256<int>.Zero;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<int> Invoke(
            Vector512<int> left,
            Vector512<int> top,
            Vector512<int> topLeft,
            Vector512<int> topRight,
            Vector512<int> leftLeft,
            Vector512<int> topTop,
            Vector512<int> topRightRight)
            => Vector512<int>.Zero;
    }

    /// <summary>
    /// Predictor 1: W.
    /// </summary>
    private readonly struct LeftOperator : IPredictorOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<int> Invoke(
            Vector128<int> left,
            Vector128<int> top,
            Vector128<int> topLeft,
            Vector128<int> topRight,
            Vector128<int> leftLeft,
            Vector128<int> topTop,
            Vector128<int> topRightRight)
            => left;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<int> Invoke(
            Vector256<int> left,
            Vector256<int> top,
            Vector256<int> topLeft,
            Vector256<int> topRight,
            Vector256<int> leftLeft,
            Vector256<int> topTop,
            Vector256<int> topRightRight)
            => left;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<int> Invoke(
            Vector512<int> left,
            Vector512<int> top,
            Vector512<int> topLeft,
            Vector512<int> topRight,
            Vector512<int> leftLeft,
            Vector512<int> topTop,
            Vector512<int> topRightRight)
            => left;
    }

    /// <summary>
    /// Predictor 2: N.
    /// </summary>
    private readonly struct TopOperator : IPredictorOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<int> Invoke(
            Vector128<int> left,
            Vector128<int> top,
            Vector128<int> topLeft,
            Vector128<int> topRight,
            Vector128<int> leftLeft,
            Vector128<int> topTop,
            Vector128<int> topRightRight)
            => top;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<int> Invoke(
            Vector256<int> left,
            Vector256<int> top,
            Vector256<int> topLeft,
            Vector256<int> topRight,
            Vector256<int> leftLeft,
            Vector256<int> topTop,
            Vector256<int> topRightRight)
            => top;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<int> Invoke(
            Vector512<int> left,
            Vector512<int> top,
            Vector512<int> topLeft,
            Vector512<int> topRight,
            Vector512<int> leftLeft,
            Vector512<int> topTop,
            Vector512<int> topRightRight)
            => top;
    }

    /// <summary>
    /// Predictor 3: (W + N) / 2, rounded toward zero.
    /// </summary>
    private readonly struct AverageLeftTopOperator : IPredictorOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<int> Invoke(
            Vector128<int> left,
            Vector128<int> top,
            Vector128<int> topLeft,
            Vector128<int> topRight,
            Vector128<int> leftLeft,
            Vector128<int> topTop,
            Vector128<int> topRightRight)
            => Vector128_.AverageRoundToZero(left, top);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<int> Invoke(
            Vector256<int> left,
            Vector256<int> top,
            Vector256<int> topLeft,
            Vector256<int> topRight,
            Vector256<int> leftLeft,
            Vector256<int> topTop,
            Vector256<int> topRightRight)
            => Vector256_.AverageRoundToZero(left, top);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<int> Invoke(
            Vector512<int> left,
            Vector512<int> top,
            Vector512<int> topLeft,
            Vector512<int> topRight,
            Vector512<int> leftLeft,
            Vector512<int> topTop,
            Vector512<int> topRightRight)
            => Vector512_.AverageRoundToZero(left, top);
    }

    /// <summary>
    /// Predictor 4: W when |N - NW| is less than |W - NW|, else N.
    /// </summary>
    private readonly struct SelectOperator : IPredictorOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<int> Invoke(
            Vector128<int> left,
            Vector128<int> top,
            Vector128<int> topLeft,
            Vector128<int> topRight,
            Vector128<int> leftLeft,
            Vector128<int> topTop,
            Vector128<int> topRightRight)
        {
            // Max - Min is the exact distance as an unsigned 32-bit value, without overflow.
            Vector128<uint> topDistance = (Vector128.Max(top, topLeft) - Vector128.Min(top, topLeft)).AsUInt32();
            Vector128<uint> leftDistance = (Vector128.Max(left, topLeft) - Vector128.Min(left, topLeft)).AsUInt32();
            return Vector128.ConditionalSelect(Vector128.LessThan(topDistance, leftDistance).AsInt32(), left, top);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<int> Invoke(
            Vector256<int> left,
            Vector256<int> top,
            Vector256<int> topLeft,
            Vector256<int> topRight,
            Vector256<int> leftLeft,
            Vector256<int> topTop,
            Vector256<int> topRightRight)
        {
            Vector256<uint> topDistance = (Vector256.Max(top, topLeft) - Vector256.Min(top, topLeft)).AsUInt32();
            Vector256<uint> leftDistance = (Vector256.Max(left, topLeft) - Vector256.Min(left, topLeft)).AsUInt32();
            return Vector256.ConditionalSelect(Vector256.LessThan(topDistance, leftDistance).AsInt32(), left, top);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<int> Invoke(
            Vector512<int> left,
            Vector512<int> top,
            Vector512<int> topLeft,
            Vector512<int> topRight,
            Vector512<int> leftLeft,
            Vector512<int> topTop,
            Vector512<int> topRightRight)
        {
            Vector512<uint> topDistance = (Vector512.Max(top, topLeft) - Vector512.Min(top, topLeft)).AsUInt32();
            Vector512<uint> leftDistance = (Vector512.Max(left, topLeft) - Vector512.Min(left, topLeft)).AsUInt32();
            return Vector512.ConditionalSelect(Vector512.LessThan(topDistance, leftDistance).AsInt32(), left, top);
        }
    }

    /// <summary>
    /// Predictor 7: NE.
    /// </summary>
    private readonly struct TopRightOperator : IPredictorOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<int> Invoke(
            Vector128<int> left,
            Vector128<int> top,
            Vector128<int> topLeft,
            Vector128<int> topRight,
            Vector128<int> leftLeft,
            Vector128<int> topTop,
            Vector128<int> topRightRight)
            => topRight;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<int> Invoke(
            Vector256<int> left,
            Vector256<int> top,
            Vector256<int> topLeft,
            Vector256<int> topRight,
            Vector256<int> leftLeft,
            Vector256<int> topTop,
            Vector256<int> topRightRight)
            => topRight;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<int> Invoke(
            Vector512<int> left,
            Vector512<int> top,
            Vector512<int> topLeft,
            Vector512<int> topRight,
            Vector512<int> leftLeft,
            Vector512<int> topTop,
            Vector512<int> topRightRight)
            => topRight;
    }

    /// <summary>
    /// Predictor 8: NW.
    /// </summary>
    private readonly struct TopLeftOperator : IPredictorOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<int> Invoke(
            Vector128<int> left,
            Vector128<int> top,
            Vector128<int> topLeft,
            Vector128<int> topRight,
            Vector128<int> leftLeft,
            Vector128<int> topTop,
            Vector128<int> topRightRight)
            => topLeft;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<int> Invoke(
            Vector256<int> left,
            Vector256<int> top,
            Vector256<int> topLeft,
            Vector256<int> topRight,
            Vector256<int> leftLeft,
            Vector256<int> topTop,
            Vector256<int> topRightRight)
            => topLeft;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<int> Invoke(
            Vector512<int> left,
            Vector512<int> top,
            Vector512<int> topLeft,
            Vector512<int> topRight,
            Vector512<int> leftLeft,
            Vector512<int> topTop,
            Vector512<int> topRightRight)
            => topLeft;
    }

    /// <summary>
    /// Predictor 9: WW.
    /// </summary>
    private readonly struct LeftLeftOperator : IPredictorOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<int> Invoke(
            Vector128<int> left,
            Vector128<int> top,
            Vector128<int> topLeft,
            Vector128<int> topRight,
            Vector128<int> leftLeft,
            Vector128<int> topTop,
            Vector128<int> topRightRight)
            => leftLeft;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<int> Invoke(
            Vector256<int> left,
            Vector256<int> top,
            Vector256<int> topLeft,
            Vector256<int> topRight,
            Vector256<int> leftLeft,
            Vector256<int> topTop,
            Vector256<int> topRightRight)
            => leftLeft;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<int> Invoke(
            Vector512<int> left,
            Vector512<int> top,
            Vector512<int> topLeft,
            Vector512<int> topRight,
            Vector512<int> leftLeft,
            Vector512<int> topTop,
            Vector512<int> topRightRight)
            => leftLeft;
    }

    /// <summary>
    /// Predictor 10: (W + NW) / 2, rounded toward zero.
    /// </summary>
    private readonly struct AverageLeftTopLeftOperator : IPredictorOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<int> Invoke(
            Vector128<int> left,
            Vector128<int> top,
            Vector128<int> topLeft,
            Vector128<int> topRight,
            Vector128<int> leftLeft,
            Vector128<int> topTop,
            Vector128<int> topRightRight)
            => Vector128_.AverageRoundToZero(left, topLeft);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<int> Invoke(
            Vector256<int> left,
            Vector256<int> top,
            Vector256<int> topLeft,
            Vector256<int> topRight,
            Vector256<int> leftLeft,
            Vector256<int> topTop,
            Vector256<int> topRightRight)
            => Vector256_.AverageRoundToZero(left, topLeft);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<int> Invoke(
            Vector512<int> left,
            Vector512<int> top,
            Vector512<int> topLeft,
            Vector512<int> topRight,
            Vector512<int> leftLeft,
            Vector512<int> topTop,
            Vector512<int> topRightRight)
            => Vector512_.AverageRoundToZero(left, topLeft);
    }

    /// <summary>
    /// Predictor 11: (N + NW) / 2, rounded toward zero.
    /// </summary>
    private readonly struct AverageTopTopLeftOperator : IPredictorOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<int> Invoke(
            Vector128<int> left,
            Vector128<int> top,
            Vector128<int> topLeft,
            Vector128<int> topRight,
            Vector128<int> leftLeft,
            Vector128<int> topTop,
            Vector128<int> topRightRight)
            => Vector128_.AverageRoundToZero(top, topLeft);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<int> Invoke(
            Vector256<int> left,
            Vector256<int> top,
            Vector256<int> topLeft,
            Vector256<int> topRight,
            Vector256<int> leftLeft,
            Vector256<int> topTop,
            Vector256<int> topRightRight)
            => Vector256_.AverageRoundToZero(top, topLeft);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<int> Invoke(
            Vector512<int> left,
            Vector512<int> top,
            Vector512<int> topLeft,
            Vector512<int> topRight,
            Vector512<int> leftLeft,
            Vector512<int> topTop,
            Vector512<int> topRightRight)
            => Vector512_.AverageRoundToZero(top, topLeft);
    }

    /// <summary>
    /// Predictor 12: (N + NE) / 2, rounded toward zero.
    /// </summary>
    private readonly struct AverageTopTopRightOperator : IPredictorOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<int> Invoke(
            Vector128<int> left,
            Vector128<int> top,
            Vector128<int> topLeft,
            Vector128<int> topRight,
            Vector128<int> leftLeft,
            Vector128<int> topTop,
            Vector128<int> topRightRight)
            => Vector128_.AverageRoundToZero(top, topRight);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<int> Invoke(
            Vector256<int> left,
            Vector256<int> top,
            Vector256<int> topLeft,
            Vector256<int> topRight,
            Vector256<int> leftLeft,
            Vector256<int> topTop,
            Vector256<int> topRightRight)
            => Vector256_.AverageRoundToZero(top, topRight);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<int> Invoke(
            Vector512<int> left,
            Vector512<int> top,
            Vector512<int> topLeft,
            Vector512<int> topRight,
            Vector512<int> leftLeft,
            Vector512<int> topTop,
            Vector512<int> topRightRight)
            => Vector512_.AverageRoundToZero(top, topRight);
    }

    /// <summary>
    /// Predictor 13: (6N - 2NN + 7W + WW + NEE + 3NE + 8) / 16, rounded toward zero.
    /// </summary>
    private readonly struct Average4Operator : IPredictorOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<int> Invoke(
            Vector128<int> left,
            Vector128<int> top,
            Vector128<int> topLeft,
            Vector128<int> topRight,
            Vector128<int> leftLeft,
            Vector128<int> topTop,
            Vector128<int> topRightRight)
        {
            // The weighted sum needs 36 bits. Compute each half in long lanes, then keep the low 32 bits.
            Vector128<long> lower = WeightedAverage(
                Vector128.WidenLower(left),
                Vector128.WidenLower(top),
                Vector128.WidenLower(topRight),
                Vector128.WidenLower(leftLeft),
                Vector128.WidenLower(topTop),
                Vector128.WidenLower(topRightRight));

            Vector128<long> upper = WeightedAverage(
                Vector128.WidenUpper(left),
                Vector128.WidenUpper(top),
                Vector128.WidenUpper(topRight),
                Vector128.WidenUpper(leftLeft),
                Vector128.WidenUpper(topTop),
                Vector128.WidenUpper(topRightRight));

            return Vector128.Narrow(lower, upper);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<int> Invoke(
            Vector256<int> left,
            Vector256<int> top,
            Vector256<int> topLeft,
            Vector256<int> topRight,
            Vector256<int> leftLeft,
            Vector256<int> topTop,
            Vector256<int> topRightRight)
        {
            Vector256<long> lower = WeightedAverage(
                Vector256.WidenLower(left),
                Vector256.WidenLower(top),
                Vector256.WidenLower(topRight),
                Vector256.WidenLower(leftLeft),
                Vector256.WidenLower(topTop),
                Vector256.WidenLower(topRightRight));

            Vector256<long> upper = WeightedAverage(
                Vector256.WidenUpper(left),
                Vector256.WidenUpper(top),
                Vector256.WidenUpper(topRight),
                Vector256.WidenUpper(leftLeft),
                Vector256.WidenUpper(topTop),
                Vector256.WidenUpper(topRightRight));

            return Vector256.Narrow(lower, upper);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<int> Invoke(
            Vector512<int> left,
            Vector512<int> top,
            Vector512<int> topLeft,
            Vector512<int> topRight,
            Vector512<int> leftLeft,
            Vector512<int> topTop,
            Vector512<int> topRightRight)
        {
            Vector512<long> lower = WeightedAverage(
                Vector512.WidenLower(left),
                Vector512.WidenLower(top),
                Vector512.WidenLower(topRight),
                Vector512.WidenLower(leftLeft),
                Vector512.WidenLower(topTop),
                Vector512.WidenLower(topRightRight));

            Vector512<long> upper = WeightedAverage(
                Vector512.WidenUpper(left),
                Vector512.WidenUpper(top),
                Vector512.WidenUpper(topRight),
                Vector512.WidenUpper(leftLeft),
                Vector512.WidenUpper(topTop),
                Vector512.WidenUpper(topRightRight));

            return Vector512.Narrow(lower, upper);
        }
    }
}
