// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;

/// <content>
/// Contains the column operators of the downsampling methods, the driver that applies them to a row, and their kernels.
/// </content>
internal static partial class JxlDownsampler
{
    /// <summary>
    /// The number of result samples on each side of the center tap of the decoder's twofold upsampling.
    /// </summary>
    private const int UpsamplingRadius = 2;

    /// <summary>
    /// The number of taps on each axis of the decoder's twofold upsampling.
    /// </summary>
    private const int UpsamplingSize = (2 * UpsamplingRadius) + 1;

    /// <summary>
    /// The number of weights of one upsampling phase.
    /// </summary>
    private const int UpsamplingKernelArea = UpsamplingSize * UpsamplingSize;

    /// <summary>
    /// The number of weights of the four phases of the twofold upsampling.
    /// </summary>
    private const int UpsamplingKernelsLength = 4 * UpsamplingKernelArea;

    /// <summary>
    /// The number of source rows and columns that the transposed upsampling reads for one result sample: [2x - 4, 2x + 6).
    /// </summary>
    private const int AntiUpsamplingRows = 10;

    /// <summary>
    /// The offset of the first source column of the transposed upsampling from 2x.
    /// </summary>
    private const int AntiUpsamplingFirstOffset = -4;

    /// <summary>
    /// The number of taps on each axis of the sharper kernel.
    /// </summary>
    private const int SharperKernelSize = 12;

    /// <summary>
    /// The offset of the sharper kernel center: tap k reads source column 2x + k - 5. Taps 5 and 6 are the 2 x 2 source area of
    /// the output sample, which gives its bounds.
    /// </summary>
    private const int SharperKernelCenter = (SharperKernelSize - 1) / 2;

    /// <summary>
    /// The number of samples that each part of a split row has after the output width. See <see cref="LoadSplitRow"/>.
    /// </summary>
    private const int SharperSplitPadding = 5;

    /// <summary>
    /// The scale of the mask in the ringing bound of the iterative method.
    /// </summary>
    private const float RingingMaskMultiplier = 2F;

    /// <summary>
    /// The smallest positive normal float. libjxl starts its maximum searches at this value, not at the lowest float. A bound of
    /// samples that are all smaller is this value.
    /// </summary>
    private const float SmallestNormal = 1.17549435E-38F;

    /// <summary>
    /// Defines the computation of one output sample from its column, for scalar values and for each SIMD width.
    /// </summary>
    /// <remarks>
    /// Each lane computes one output column. Every overload uses the scalar operation order in each lane, so all widths give the
    /// same results.
    /// </remarks>
    private interface IColumnOperator
    {
        /// <summary>
        /// Computes one output sample.
        /// </summary>
        /// <param name="x">The output column.</param>
        /// <param name="value">The output sample.</param>
        public void Invoke(int x, out float value);

        /// <summary>
        /// Computes the output samples of consecutive columns.
        /// </summary>
        /// <param name="x">The first output column. All lanes are in the vector range of the operator.</param>
        /// <param name="value">The output samples. Lane i holds column x + i.</param>
        public void Invoke(int x, out Vector128<float> value);

        /// <inheritdoc cref="Invoke(int, out Vector128{float})"/>
        public void Invoke(int x, out Vector256<float> value);

        /// <inheritdoc cref="Invoke(int, out Vector128{float})"/>
        public void Invoke(int x, out Vector512<float> value);
    }

    /// <summary>
    /// Gets the 12 x 12 weights of the sharper kernel, in row-major order.
    /// </summary>
    /// <remarks>
    /// libjxl declares the weights as double constants in a float array, so each weight is the double value rounded to float.
    /// For these values, that two-step rounding gives the same float as the direct rounding of a float literal.
    /// </remarks>
    private static ReadOnlySpan<float> SharperKernel =>
    [
        -0.000314256996835F, -0.000314256996835F, -0.000897597057705F, -0.000562751488849F,
        -0.000176807273646F, 0.001864627368902F, 0.001864627368902F, -0.000176807273646F,
        -0.000562751488849F, -0.000897597057705F, -0.000314256996835F, -0.000314256996835F,
        -0.000314256996835F, -0.001527942804748F, -0.000121760530512F, 0.000191123989093F,
        0.010193185932466F, 0.058637519197110F, 0.058637519197110F, 0.010193185932466F,
        0.000191123989093F, -0.000121760530512F, -0.001527942804748F, -0.000314256996835F,
        -0.000897597057705F, -0.000121760530512F, 0.000946363683751F, 0.007113577630288F,
        0.000437956841058F, -0.000372823835211F, -0.000372823835211F, 0.000437956841058F,
        0.007113577630288F, 0.000946363683751F, -0.000121760530512F, -0.000897597057705F,
        -0.000562751488849F, 0.000191123989093F, 0.007113577630288F, 0.044592622228814F,
        0.000222278879007F, -0.162864473015945F, -0.162864473015945F, 0.000222278879007F,
        0.044592622228814F, 0.007113577630288F, 0.000191123989093F, -0.000562751488849F,
        -0.000176807273646F, 0.010193185932466F, 0.000437956841058F, 0.000222278879007F,
        -0.000913092543974F, -0.017071696107902F, -0.017071696107902F, -0.000913092543974F,
        0.000222278879007F, 0.000437956841058F, 0.010193185932466F, -0.000176807273646F,
        0.001864627368902F, 0.058637519197110F, -0.000372823835211F, -0.162864473015945F,
        -0.017071696107902F, 0.414660099370354F, 0.414660099370354F, -0.017071696107902F,
        -0.162864473015945F, -0.000372823835211F, 0.058637519197110F, 0.001864627368902F,
        0.001864627368902F, 0.058637519197110F, -0.000372823835211F, -0.162864473015945F,
        -0.017071696107902F, 0.414660099370354F, 0.414660099370354F, -0.017071696107902F,
        -0.162864473015945F, -0.000372823835211F, 0.058637519197110F, 0.001864627368902F,
        -0.000176807273646F, 0.010193185932466F, 0.000437956841058F, 0.000222278879007F,
        -0.000913092543974F, -0.017071696107902F, -0.017071696107902F, -0.000913092543974F,
        0.000222278879007F, 0.000437956841058F, 0.010193185932466F, -0.000176807273646F,
        -0.000562751488849F, 0.000191123989093F, 0.007113577630288F, 0.044592622228814F,
        0.000222278879007F, -0.162864473015945F, -0.162864473015945F, 0.000222278879007F,
        0.044592622228814F, 0.007113577630288F, 0.000191123989093F, -0.000562751488849F,
        -0.000897597057705F, -0.000121760530512F, 0.000946363683751F, 0.007113577630288F,
        0.000437956841058F, -0.000372823835211F, -0.000372823835211F, 0.000437956841058F,
        0.007113577630288F, 0.000946363683751F, -0.000121760530512F, -0.000897597057705F,
        -0.000314256996835F, -0.001527942804748F, -0.000121760530512F, 0.000191123989093F,
        0.010193185932466F, 0.058637519197110F, 0.058637519197110F, 0.010193185932466F,
        0.000191123989093F, -0.000121760530512F, -0.001527942804748F, -0.000314256996835F,
        -0.000314256996835F, -0.000314256996835F, -0.000897597057705F, -0.000562751488849F,
        -0.000176807273646F, 0.001864627368902F, 0.001864627368902F, -0.000176807273646F,
        -0.000562751488849F, -0.000897597057705F, -0.000314256996835F, -0.000314256996835F,
    ];

    /// <summary>
    /// Applies a column operator to one output row with the widest supported SIMD width.
    /// </summary>
    /// <typeparam name="TOperator">The operation.</typeparam>
    /// <param name="operation">The operation, prepared for this row.</param>
    /// <param name="destination">The output row. Its length sets the column count.</param>
    /// <param name="vectorStart">The first column of the vector range. The columns before it take the scalar path.</param>
    /// <param name="vectorEnd">
    /// The end of the vector range, from <paramref name="vectorStart"/> to the destination length. The columns after the last
    /// complete vector take the scalar path.
    /// </param>
    /// <remarks>
    /// The vector range holds the columns whose taps are all inside the operator rows without edge handling. The scalar path
    /// handles the edges and gives the same value as a lane would give for an interior column.
    /// </remarks>
    private static void ApplyColumns<TOperator>(TOperator operation, Span<float> destination, int vectorStart, int vectorEnd)
        where TOperator : struct, IColumnOperator, allows ref struct
    {
        ref float output = ref MemoryMarshal.GetReference(destination);
        int x = 0;
        for (; x < vectorStart; x++)
        {
            operation.Invoke(x, out Unsafe.Add(ref output, (nuint)x));
        }

        // Each operator loads all its inputs before the driver stores the output, so an input row can be the destination row.
        // Smaller widths continue from the first column that a wider width did not process.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = (vectorEnd - x).Vector512Count<float>();
            for (nuint block = 0; block < count; block++, x += Vector512<float>.Count)
            {
                operation.Invoke(x, out Vector512<float> value);
                value.StoreUnsafe(ref output, (nuint)x);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (vectorEnd - x).Vector256Count<float>();
            for (nuint block = 0; block < count; block++, x += Vector256<float>.Count)
            {
                operation.Invoke(x, out Vector256<float> value);
                value.StoreUnsafe(ref output, (nuint)x);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint count = (vectorEnd - x).Vector128Count<float>();
            for (nuint block = 0; block < count; block++, x += Vector128<float>.Count)
            {
                operation.Invoke(x, out Vector128<float> value);
                value.StoreUnsafe(ref output, (nuint)x);
            }
        }

        for (; x < destination.Length; x++)
        {
            operation.Invoke(x, out Unsafe.Add(ref output, (nuint)x));
        }
    }

    /// <summary>
    /// Gets the derivative of an upsampled sample with respect to one result sample, without the bound.
    /// </summary>
    /// <param name="kernels">The four phase kernels of the twofold upsampling, from <see cref="Decoder.JxlUpsampler.PrepareDefaultKernels"/>.</param>
    /// <param name="dx">The column of the upsampled sample minus two times the result column, in [-4, 6).</param>
    /// <param name="dy">The row of the upsampled sample minus two times the result row, in [-4, 6).</param>
    /// <returns>The weight that the upsampling of that sample gives the result sample.</returns>
    /// <remarks>
    /// The upsampled sample 2x + dx reads result column x + (dx &gt;&gt; 1) at its center tap, so the result sample x is at tap
    /// 2 - (dx &gt;&gt; 1). The arithmetic shift rounds down for negative offsets, as the division of a positive column does.
    /// The offset range keeps both taps in [0, 5).
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float GetDerivative(ReadOnlySpan<float> kernels, int dx, int dy)
    {
        int phase = ((dy & 1) * 2) + (dx & 1);
        int kx = UpsamplingRadius - (dx >> 1);
        int ky = UpsamplingRadius - (dy >> 1);
        return kernels[(phase * UpsamplingKernelArea) + (ky * UpsamplingSize) + kx];
    }

    /// <summary>
    /// Returns the smaller value in the libjxl minimum order: the new value replaces the current value only when it is less.
    /// </summary>
    /// <param name="current">The current minimum.</param>
    /// <param name="value">The new value.</param>
    /// <returns>The new minimum. For equal values, for example -0 and +0, it is the current value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float KeepMinimum(float current, float value) => value < current ? value : current;

    /// <inheritdoc cref="KeepMinimum(float, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> KeepMinimum(Vector128<float> current, Vector128<float> value)
        => Vector128.ConditionalSelect(Vector128.LessThan(value, current), value, current);

    /// <inheritdoc cref="KeepMinimum(float, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> KeepMinimum(Vector256<float> current, Vector256<float> value)
        => Vector256.ConditionalSelect(Vector256.LessThan(value, current), value, current);

    /// <inheritdoc cref="KeepMinimum(float, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> KeepMinimum(Vector512<float> current, Vector512<float> value)
        => Vector512.ConditionalSelect(Vector512.LessThan(value, current), value, current);

    /// <summary>
    /// Returns the larger value in the libjxl maximum order: the new value replaces the current value only when it is greater.
    /// </summary>
    /// <param name="current">The current maximum.</param>
    /// <param name="value">The new value.</param>
    /// <returns>The new maximum. For equal values, for example -0 and +0, it is the current value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float KeepMaximum(float current, float value) => current < value ? value : current;

    /// <inheritdoc cref="KeepMaximum(float, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> KeepMaximum(Vector128<float> current, Vector128<float> value)
        => Vector128.ConditionalSelect(Vector128.LessThan(current, value), value, current);

    /// <inheritdoc cref="KeepMaximum(float, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> KeepMaximum(Vector256<float> current, Vector256<float> value)
        => Vector256.ConditionalSelect(Vector256.LessThan(current, value), value, current);

    /// <inheritdoc cref="KeepMaximum(float, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> KeepMaximum(Vector512<float> current, Vector512<float> value)
        => Vector512.ConditionalSelect(Vector512.LessThan(current, value), value, current);

    /// <summary>
    /// Bounds a value in the libjxl order: a value below the lower bound becomes the lower bound, then a value above the upper
    /// bound becomes the upper bound.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="lower">The lower bound.</param>
    /// <param name="upper">The upper bound.</param>
    /// <returns>The bounded value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Bound(float value, float lower, float upper)
    {
        value = value < lower ? lower : value;
        return value > upper ? upper : value;
    }

    /// <inheritdoc cref="Bound(float, float, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Bound(Vector128<float> value, Vector128<float> lower, Vector128<float> upper)
    {
        value = Vector128.ConditionalSelect(Vector128.LessThan(value, lower), lower, value);
        return Vector128.ConditionalSelect(Vector128.GreaterThan(value, upper), upper, value);
    }

    /// <inheritdoc cref="Bound(float, float, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Bound(Vector256<float> value, Vector256<float> lower, Vector256<float> upper)
    {
        value = Vector256.ConditionalSelect(Vector256.LessThan(value, lower), lower, value);
        return Vector256.ConditionalSelect(Vector256.GreaterThan(value, upper), upper, value);
    }

    /// <inheritdoc cref="Bound(float, float, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> Bound(Vector512<float> value, Vector512<float> lower, Vector512<float> upper)
    {
        value = Vector512.ConditionalSelect(Vector512.LessThan(value, lower), lower, value);
        return Vector512.ConditionalSelect(Vector512.GreaterThan(value, upper), upper, value);
    }

    /// <summary>
    /// Keeps the two smallest values of a sequence, as the libjxl mask does.
    /// </summary>
    /// <param name="value">The new value.</param>
    /// <param name="first">The smallest value so far. It is never greater than <paramref name="second"/>.</param>
    /// <param name="second">The second smallest value so far.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreMin2(float value, ref float first, ref float second)
    {
        if (value < second)
        {
            if (value < first)
            {
                second = first;
                first = value;
            }
            else
            {
                second = value;
            }
        }
    }

    /// <inheritdoc cref="StoreMin2(float, ref float, ref float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreMin2(Vector128<float> value, ref Vector128<float> first, ref Vector128<float> second)
    {
        // The masks give the two branches of the scalar form. The inner branch needs the outer condition too.
        Vector128<float> belowSecond = Vector128.LessThan(value, second);
        Vector128<float> belowFirst = Vector128.LessThan(value, first) & belowSecond;
        second = Vector128.ConditionalSelect(belowSecond, Vector128.ConditionalSelect(belowFirst, first, value), second);
        first = Vector128.ConditionalSelect(belowFirst, value, first);
    }

    /// <inheritdoc cref="StoreMin2(float, ref float, ref float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreMin2(Vector256<float> value, ref Vector256<float> first, ref Vector256<float> second)
    {
        Vector256<float> belowSecond = Vector256.LessThan(value, second);
        Vector256<float> belowFirst = Vector256.LessThan(value, first) & belowSecond;
        second = Vector256.ConditionalSelect(belowSecond, Vector256.ConditionalSelect(belowFirst, first, value), second);
        first = Vector256.ConditionalSelect(belowFirst, value, first);
    }

    /// <inheritdoc cref="StoreMin2(float, ref float, ref float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreMin2(Vector512<float> value, ref Vector512<float> first, ref Vector512<float> second)
    {
        Vector512<float> belowSecond = Vector512.LessThan(value, second);
        Vector512<float> belowFirst = Vector512.LessThan(value, first) & belowSecond;
        second = Vector512.ConditionalSelect(belowSecond, Vector512.ConditionalSelect(belowFirst, first, value), second);
        first = Vector512.ConditionalSelect(belowFirst, value, first);
    }

    /// <summary>
    /// Adds consecutive samples of one row to a minimum and a maximum, in column order.
    /// </summary>
    /// <param name="row">The row.</param>
    /// <param name="start">The first column.</param>
    /// <param name="count">The number of columns.</param>
    /// <param name="minimum">The minimum. It is read and written.</param>
    /// <param name="maximum">The maximum. It is read and written.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddRowBounds(ReadOnlySpan<float> row, int start, int count, ref float minimum, ref float maximum)
    {
        for (int i = start; i < start + count; i++)
        {
            float value = row[i];
            minimum = KeepMinimum(minimum, value);
            maximum = KeepMaximum(maximum, value);
        }
    }

    /// <summary>
    /// Adds consecutive samples of one row to the minimum and the maximum of each lane, in column order.
    /// </summary>
    /// <param name="row">The row.</param>
    /// <param name="start">The first column of lane zero. Lane i starts at column start + i.</param>
    /// <param name="count">The number of columns of each lane.</param>
    /// <param name="minimum">The minimum of each lane. It is read and written.</param>
    /// <param name="maximum">The maximum of each lane. It is read and written.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddRowBounds(ReadOnlySpan<float> row, int start, int count, ref Vector128<float> minimum, ref Vector128<float> maximum)
    {
        ref float origin = ref MemoryMarshal.GetReference(row);
        for (int i = start; i < start + count; i++)
        {
            Vector128<float> value = Vector128.LoadUnsafe(ref origin, (nuint)i);
            minimum = KeepMinimum(minimum, value);
            maximum = KeepMaximum(maximum, value);
        }
    }

    /// <inheritdoc cref="AddRowBounds(ReadOnlySpan{float}, int, int, ref Vector128{float}, ref Vector128{float})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddRowBounds(ReadOnlySpan<float> row, int start, int count, ref Vector256<float> minimum, ref Vector256<float> maximum)
    {
        ref float origin = ref MemoryMarshal.GetReference(row);
        for (int i = start; i < start + count; i++)
        {
            Vector256<float> value = Vector256.LoadUnsafe(ref origin, (nuint)i);
            minimum = KeepMinimum(minimum, value);
            maximum = KeepMaximum(maximum, value);
        }
    }

    /// <inheritdoc cref="AddRowBounds(ReadOnlySpan{float}, int, int, ref Vector128{float}, ref Vector128{float})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddRowBounds(ReadOnlySpan<float> row, int start, int count, ref Vector512<float> minimum, ref Vector512<float> maximum)
    {
        ref float origin = ref MemoryMarshal.GetReference(row);
        for (int i = start; i < start + count; i++)
        {
            Vector512<float> value = Vector512.LoadUnsafe(ref origin, (nuint)i);
            minimum = KeepMinimum(minimum, value);
            maximum = KeepMaximum(maximum, value);
        }
    }

    /// <summary>
    /// Adds the five weighted taps of one upsampling row to a sum, in column order.
    /// </summary>
    /// <param name="row">The extended result row.</param>
    /// <param name="x">The first tap column: the result column, because the row has two edge samples before it.</param>
    /// <param name="weights">The five weights of this kernel row.</param>
    /// <param name="sum">The sum.</param>
    /// <returns>The sum plus each tap times its weight, one tap at a time.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float AddUpsamplingTaps(ReadOnlySpan<float> row, int x, ReadOnlySpan<float> weights, float sum)
    {
        for (int k = 0; k < UpsamplingSize; k++)
        {
            sum += row[x + k] * weights[k];
        }

        return sum;
    }

    /// <inheritdoc cref="AddUpsamplingTaps(ReadOnlySpan{float}, int, ReadOnlySpan{float}, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> AddUpsamplingTaps(ReadOnlySpan<float> row, int x, ReadOnlySpan<float> weights, Vector128<float> sum)
    {
        ref float origin = ref Unsafe.Add(ref MemoryMarshal.GetReference(row), (nuint)x);
        ref float weight = ref MemoryMarshal.GetReference(weights);
        for (nuint k = 0; k < UpsamplingSize; k++)
        {
            sum += Vector128.LoadUnsafe(ref origin, k) * Vector128.Create(Unsafe.Add(ref weight, k));
        }

        return sum;
    }

    /// <inheritdoc cref="AddUpsamplingTaps(ReadOnlySpan{float}, int, ReadOnlySpan{float}, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> AddUpsamplingTaps(ReadOnlySpan<float> row, int x, ReadOnlySpan<float> weights, Vector256<float> sum)
    {
        ref float origin = ref Unsafe.Add(ref MemoryMarshal.GetReference(row), (nuint)x);
        ref float weight = ref MemoryMarshal.GetReference(weights);
        for (nuint k = 0; k < UpsamplingSize; k++)
        {
            sum += Vector256.LoadUnsafe(ref origin, k) * Vector256.Create(Unsafe.Add(ref weight, k));
        }

        return sum;
    }

    /// <inheritdoc cref="AddUpsamplingTaps(ReadOnlySpan{float}, int, ReadOnlySpan{float}, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> AddUpsamplingTaps(ReadOnlySpan<float> row, int x, ReadOnlySpan<float> weights, Vector512<float> sum)
    {
        ref float origin = ref Unsafe.Add(ref MemoryMarshal.GetReference(row), (nuint)x);
        ref float weight = ref MemoryMarshal.GetReference(weights);
        for (nuint k = 0; k < UpsamplingSize; k++)
        {
            sum += Vector512.LoadUnsafe(ref origin, k) * Vector512.Create(Unsafe.Add(ref weight, k));
        }

        return sum;
    }

    /// <summary>
    /// Adds one term of the transposed upsampling to a float sum with the libjxl double precision step.
    /// </summary>
    /// <param name="sum">The sum.</param>
    /// <param name="derivative">The derivative, widened from float.</param>
    /// <param name="sample">The sample.</param>
    /// <returns>(float)(sum + derivative * sample), with the add in double precision.</returns>
    /// <remarks>
    /// libjxl keeps the sum in float but computes each step in double precision. The double product of two floats is exact,
    /// so only the add and the conversion back to float round.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float AddDerivativeTerm(float sum, double derivative, float sample) => (float)(sum + (derivative * sample));

    /// <inheritdoc cref="AddDerivativeTerm(float, double, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> AddDerivativeTerm(Vector128<float> sum, double derivative, Vector128<float> sample)
    {
        // Widen splits the lanes into a lower and an upper half of doubles. Narrow joins them again in the same lane order and
        // rounds each lane to float, as the scalar conversion does.
        (Vector128<double> sumLower, Vector128<double> sumUpper) = Vector128.Widen(sum);
        (Vector128<double> sampleLower, Vector128<double> sampleUpper) = Vector128.Widen(sample);
        Vector128<double> weight = Vector128.Create(derivative);
        return Vector128.Narrow(sumLower + (weight * sampleLower), sumUpper + (weight * sampleUpper));
    }

    /// <inheritdoc cref="AddDerivativeTerm(float, double, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> AddDerivativeTerm(Vector256<float> sum, double derivative, Vector256<float> sample)
    {
        (Vector256<double> sumLower, Vector256<double> sumUpper) = Vector256.Widen(sum);
        (Vector256<double> sampleLower, Vector256<double> sampleUpper) = Vector256.Widen(sample);
        Vector256<double> weight = Vector256.Create(derivative);
        return Vector256.Narrow(sumLower + (weight * sampleLower), sumUpper + (weight * sampleUpper));
    }

    /// <inheritdoc cref="AddDerivativeTerm(float, double, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> AddDerivativeTerm(Vector512<float> sum, double derivative, Vector512<float> sample)
    {
        (Vector512<double> sumLower, Vector512<double> sumUpper) = Vector512.Widen(sum);
        (Vector512<double> sampleLower, Vector512<double> sampleUpper) = Vector512.Widen(sample);
        Vector512<double> weight = Vector512.Create(derivative);
        return Vector512.Narrow(sumLower + (weight * sampleLower), sumUpper + (weight * sampleUpper));
    }

    /// <summary>
    /// Loads factor vectors of consecutive samples and separates them into the factor phases of the box columns.
    /// </summary>
    /// <param name="row">The first sample.</param>
    /// <param name="factor">The factor: 2, 4 or 8.</param>
    /// <param name="first">Storage for at least factor vectors.</param>
    /// <param name="second">More storage for at least factor vectors.</param>
    /// <returns>The phases: lane i of vector k holds sample (factor * i) + k.</returns>
    /// <remarks>
    /// One round of <see cref="SimdUtils.Deinterleave2(Vector128{int}, Vector128{int}, out Vector128{int}, out Vector128{int})"/>
    /// on all vector pairs puts the even samples before the odd samples. This moves sample s to position s / 2, or to
    /// (count / 2) + (s - 1) / 2 for odd s: a right rotation of the bits of s. After log2(factor) rounds, sample (factor * i) + k
    /// is at position (k * lanes) + i, which is lane i of vector k.
    /// </remarks>
    private static Span<Vector128<float>> LoadPhases(ref float row, int factor, Span<Vector128<float>> first, Span<Vector128<float>> second)
    {
        for (int k = 0; k < factor; k++)
        {
            first[k] = Vector128.LoadUnsafe(ref row, (nuint)(k * Vector128<float>.Count));
        }

        int half = factor / 2;
        for (int step = 1; step < factor; step *= 2)
        {
            for (int k = 0; k < half; k++)
            {
                SimdUtils.Deinterleave2(first[2 * k].AsInt32(), first[(2 * k) + 1].AsInt32(), out Vector128<int> even, out Vector128<int> odd);
                second[k] = even.AsSingle();
                second[half + k] = odd.AsSingle();
            }

            Span<Vector128<float>> swap = first;
            first = second;
            second = swap;
        }

        return first;
    }

    /// <inheritdoc cref="LoadPhases(ref float, int, Span{Vector128{float}}, Span{Vector128{float}})"/>
    private static Span<Vector256<float>> LoadPhases(ref float row, int factor, Span<Vector256<float>> first, Span<Vector256<float>> second)
    {
        for (int k = 0; k < factor; k++)
        {
            first[k] = Vector256.LoadUnsafe(ref row, (nuint)(k * Vector256<float>.Count));
        }

        int half = factor / 2;
        for (int step = 1; step < factor; step *= 2)
        {
            for (int k = 0; k < half; k++)
            {
                SimdUtils.Deinterleave2(first[2 * k].AsInt32(), first[(2 * k) + 1].AsInt32(), out Vector256<int> even, out Vector256<int> odd);
                second[k] = even.AsSingle();
                second[half + k] = odd.AsSingle();
            }

            Span<Vector256<float>> swap = first;
            first = second;
            second = swap;
        }

        return first;
    }

    /// <inheritdoc cref="LoadPhases(ref float, int, Span{Vector128{float}}, Span{Vector128{float}})"/>
    private static Span<Vector512<float>> LoadPhases(ref float row, int factor, Span<Vector512<float>> first, Span<Vector512<float>> second)
    {
        for (int k = 0; k < factor; k++)
        {
            first[k] = Vector512.LoadUnsafe(ref row, (nuint)(k * Vector512<float>.Count));
        }

        int half = factor / 2;
        for (int step = 1; step < factor; step *= 2)
        {
            for (int k = 0; k < half; k++)
            {
                SimdUtils.Deinterleave2(first[2 * k].AsInt32(), first[(2 * k) + 1].AsInt32(), out Vector512<int> even, out Vector512<int> odd);
                second[k] = even.AsSingle();
                second[half + k] = odd.AsSingle();
            }

            Span<Vector512<float>> swap = first;
            first = second;
            second = swap;
        }

        return first;
    }

    /// <summary>
    /// Adds the samples of one source row to the running sums of the box areas, and divides by the sample count after the last row.
    /// </summary>
    private readonly ref struct BoxOperator : IColumnOperator
    {
        private readonly ReadOnlySpan<float> source;
        private readonly ReadOnlySpan<float> sums;
        private readonly int factor;
        private readonly int finalRowCount;

        /// <summary>
        /// Initializes a new instance of the <see cref="BoxOperator"/> struct.
        /// </summary>
        /// <param name="source">The source row, with the samples to read.</param>
        /// <param name="sums">The running sums. The driver writes the new sums to the same row.</param>
        /// <param name="factor">The factor: 2, 4 or 8.</param>
        /// <param name="finalRowCount">The number of source rows of the areas when this is their last row, else zero.</param>
        public BoxOperator(ReadOnlySpan<float> source, ReadOnlySpan<float> sums, int factor, int finalRowCount)
        {
            this.source = source;
            this.sums = sums;
            this.factor = factor;
            this.finalRowCount = finalRowCount;
        }

        /// <inheritdoc/>
        /// <remarks>The last area of a row can have fewer columns. It sums and counts only its columns inside the source.</remarks>
        public void Invoke(int x, out float value)
        {
            int start = x * this.factor;
            int columns = Math.Min(this.factor, this.source.Length - start);
            float sum = this.sums[x];
            for (int i = 0; i < columns; i++)
            {
                sum += this.source[start + i];
            }

            value = this.finalRowCount == 0 ? sum : sum / (this.finalRowCount * columns);
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector128<float> value)
        {
            Unsafe.SkipInit(out InlineArray8<Vector128<float>> first);
            Unsafe.SkipInit(out InlineArray8<Vector128<float>> second);
            ref float row = ref Unsafe.Add(ref MemoryMarshal.GetReference(this.source), (nuint)(x * this.factor));
            Span<Vector128<float>> phases = LoadPhases(ref row, this.factor, first, second);

            // Each lane adds the columns of its area in column order, as the scalar path does.
            Vector128<float> sum = Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(this.sums), (nuint)x);
            for (int k = 0; k < this.factor; k++)
            {
                sum += phases[k];
            }

            value = this.finalRowCount == 0 ? sum : sum / (this.finalRowCount * this.factor);
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector256<float> value)
        {
            Unsafe.SkipInit(out InlineArray8<Vector256<float>> first);
            Unsafe.SkipInit(out InlineArray8<Vector256<float>> second);
            ref float row = ref Unsafe.Add(ref MemoryMarshal.GetReference(this.source), (nuint)(x * this.factor));
            Span<Vector256<float>> phases = LoadPhases(ref row, this.factor, first, second);
            Vector256<float> sum = Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(this.sums), (nuint)x);
            for (int k = 0; k < this.factor; k++)
            {
                sum += phases[k];
            }

            value = this.finalRowCount == 0 ? sum : sum / (this.finalRowCount * this.factor);
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector512<float> value)
        {
            Unsafe.SkipInit(out InlineArray8<Vector512<float>> first);
            Unsafe.SkipInit(out InlineArray8<Vector512<float>> second);
            ref float row = ref Unsafe.Add(ref MemoryMarshal.GetReference(this.source), (nuint)(x * this.factor));
            Span<Vector512<float>> phases = LoadPhases(ref row, this.factor, first, second);
            Vector512<float> sum = Vector512.LoadUnsafe(ref MemoryMarshal.GetReference(this.sums), (nuint)x);
            for (int k = 0; k < this.factor; k++)
            {
                sum += phases[k];
            }

            value = this.finalRowCount == 0 ? sum : sum / (this.finalRowCount * this.factor);
        }
    }

    /// <summary>
    /// Computes the contrast mask: the second smallest absolute difference between a box average sample and its four axial
    /// neighbors. A missing neighbor at the edge is the center sample.
    /// </summary>
    private readonly ref struct MaskOperator : IColumnOperator
    {
        private readonly ReadOnlySpan<float> north;
        private readonly ReadOnlySpan<float> center;
        private readonly ReadOnlySpan<float> south;

        /// <summary>
        /// Initializes a new instance of the <see cref="MaskOperator"/> struct.
        /// </summary>
        /// <param name="north">The row above, clamped to the plane.</param>
        /// <param name="center">The current row. Its length is the plane width.</param>
        /// <param name="south">The row below, clamped to the plane.</param>
        public MaskOperator(ReadOnlySpan<float> north, ReadOnlySpan<float> center, ReadOnlySpan<float> south)
        {
            this.north = north;
            this.center = center;
            this.south = south;
        }

        /// <inheritdoc/>
        public void Invoke(int x, out float value)
        {
            float center = this.center[x];
            float west = x > 0 ? this.center[x - 1] : center;
            float east = x + 1 < this.center.Length ? this.center[x + 1] : center;
            float first = float.MaxValue;
            float second = float.MaxValue;
            StoreMin2(MathF.Abs(center - west), ref first, ref second);
            StoreMin2(MathF.Abs(center - east), ref first, ref second);
            StoreMin2(MathF.Abs(center - this.north[x]), ref first, ref second);
            StoreMin2(MathF.Abs(center - this.south[x]), ref first, ref second);
            value = second;
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector128<float> value)
        {
            ref float row = ref MemoryMarshal.GetReference(this.center);
            Vector128<float> center = Vector128.LoadUnsafe(ref row, (nuint)x);
            Vector128<float> first = Vector128.Create(float.MaxValue);
            Vector128<float> second = first;
            StoreMin2(Vector128.Abs(center - Vector128.LoadUnsafe(ref row, (nuint)(x - 1))), ref first, ref second);
            StoreMin2(Vector128.Abs(center - Vector128.LoadUnsafe(ref row, (nuint)(x + 1))), ref first, ref second);
            StoreMin2(Vector128.Abs(center - Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(this.north), (nuint)x)), ref first, ref second);
            StoreMin2(Vector128.Abs(center - Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(this.south), (nuint)x)), ref first, ref second);
            value = second;
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector256<float> value)
        {
            ref float row = ref MemoryMarshal.GetReference(this.center);
            Vector256<float> center = Vector256.LoadUnsafe(ref row, (nuint)x);
            Vector256<float> first = Vector256.Create(float.MaxValue);
            Vector256<float> second = first;
            StoreMin2(Vector256.Abs(center - Vector256.LoadUnsafe(ref row, (nuint)(x - 1))), ref first, ref second);
            StoreMin2(Vector256.Abs(center - Vector256.LoadUnsafe(ref row, (nuint)(x + 1))), ref first, ref second);
            StoreMin2(Vector256.Abs(center - Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(this.north), (nuint)x)), ref first, ref second);
            StoreMin2(Vector256.Abs(center - Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(this.south), (nuint)x)), ref first, ref second);
            value = second;
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector512<float> value)
        {
            ref float row = ref MemoryMarshal.GetReference(this.center);
            Vector512<float> center = Vector512.LoadUnsafe(ref row, (nuint)x);
            Vector512<float> first = Vector512.Create(float.MaxValue);
            Vector512<float> second = first;
            StoreMin2(Vector512.Abs(center - Vector512.LoadUnsafe(ref row, (nuint)(x - 1))), ref first, ref second);
            StoreMin2(Vector512.Abs(center - Vector512.LoadUnsafe(ref row, (nuint)(x + 1))), ref first, ref second);
            StoreMin2(Vector512.Abs(center - Vector512.LoadUnsafe(ref MemoryMarshal.GetReference(this.north), (nuint)x)), ref first, ref second);
            StoreMin2(Vector512.Abs(center - Vector512.LoadUnsafe(ref MemoryMarshal.GetReference(this.south), (nuint)x)), ref first, ref second);
            value = second;
        }
    }

    /// <summary>
    /// Separates the column pairs of a source row: it returns the left column of pair k and stores the right column at index k
    /// of a second row.
    /// </summary>
    private readonly ref struct SplitRowOperator : IColumnOperator
    {
        private readonly ReadOnlySpan<float> source;
        private readonly Span<float> right;

        /// <summary>
        /// Initializes a new instance of the <see cref="SplitRowOperator"/> struct.
        /// </summary>
        /// <param name="source">The source row.</param>
        /// <param name="right">The row that receives the right column of each pair. It does not overlap the source.</param>
        public SplitRowOperator(ReadOnlySpan<float> source, Span<float> right)
        {
            this.source = source;
            this.right = right;
        }

        /// <inheritdoc/>
        public void Invoke(int x, out float value)
        {
            value = this.source[2 * x];
            this.right[x] = this.source[(2 * x) + 1];
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector128<float> value)
        {
            ref float pairs = ref Unsafe.Add(ref MemoryMarshal.GetReference(this.source), (nuint)(2 * x));
            SimdUtils.Deinterleave2(
                Vector128.LoadUnsafe(ref pairs).AsInt32(),
                Vector128.LoadUnsafe(ref pairs, (nuint)Vector128<float>.Count).AsInt32(),
                out Vector128<int> leftColumns,
                out Vector128<int> rightColumns);

            rightColumns.AsSingle().StoreUnsafe(ref MemoryMarshal.GetReference(this.right), (nuint)x);
            value = leftColumns.AsSingle();
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector256<float> value)
        {
            ref float pairs = ref Unsafe.Add(ref MemoryMarshal.GetReference(this.source), (nuint)(2 * x));
            SimdUtils.Deinterleave2(
                Vector256.LoadUnsafe(ref pairs).AsInt32(),
                Vector256.LoadUnsafe(ref pairs, (nuint)Vector256<float>.Count).AsInt32(),
                out Vector256<int> leftColumns,
                out Vector256<int> rightColumns);

            rightColumns.AsSingle().StoreUnsafe(ref MemoryMarshal.GetReference(this.right), (nuint)x);
            value = leftColumns.AsSingle();
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector512<float> value)
        {
            ref float pairs = ref Unsafe.Add(ref MemoryMarshal.GetReference(this.source), (nuint)(2 * x));
            SimdUtils.Deinterleave2(
                Vector512.LoadUnsafe(ref pairs).AsInt32(),
                Vector512.LoadUnsafe(ref pairs, (nuint)Vector512<float>.Count).AsInt32(),
                out Vector512<int> leftColumns,
                out Vector512<int> rightColumns);

            rightColumns.AsSingle().StoreUnsafe(ref MemoryMarshal.GetReference(this.right), (nuint)x);
            value = leftColumns.AsSingle();
        }
    }

    /// <summary>
    /// Computes one sample of the sharper method: the 12 x 12 kernel sum, bounded by the 2 x 2 source area widened by the mask.
    /// </summary>
    /// <remarks>
    /// Each ring row has the split layout of <see cref="LoadSplitRow"/>. Kernel tap k of output column x reads clamped column
    /// 2x + k, which is even[x + k / 2] for even k and odd[x + (k - 1) / 2] for odd k. So the lanes of a vector read consecutive
    /// samples, and the edge clamping needs no extra work.
    /// </remarks>
    private readonly ref struct SharperOperator : IColumnOperator
    {
        private readonly ReadOnlySpan<float> window;
        private readonly ReadOnlySpan<int> rows;
        private readonly int half;
        private readonly ReadOnlySpan<float> mask;

        /// <summary>
        /// Initializes a new instance of the <see cref="SharperOperator"/> struct.
        /// </summary>
        /// <param name="window">The ring of split rows.</param>
        /// <param name="rows">The offsets in the ring of the 12 clamped source rows [2y - 5, 2y + 6].</param>
        /// <param name="half">The length of each part of a split row. The odd part starts at this offset.</param>
        /// <param name="mask">The mask row of the output row.</param>
        public SharperOperator(ReadOnlySpan<float> window, ReadOnlySpan<int> rows, int half, ReadOnlySpan<float> mask)
        {
            this.window = window;
            this.rows = rows;
            this.half = half;
            this.mask = mask;
        }

        /// <inheritdoc/>
        /// <remarks>
        /// libjxl uses "if below, else if above" for the final bound. The sequential bound gives the same value, because the lower
        /// bound is never above the upper bound: the maximum starts at <see cref="SmallestNormal"/> and the mask is not negative.
        /// </remarks>
        public void Invoke(int x, out float value)
        {
            ref float origin = ref MemoryMarshal.GetReference(this.window);
            ref float kernel = ref MemoryMarshal.GetReference(SharperKernel);

            // Kernel rows and columns 5 and 6 are the 2 x 2 source area: columns 2x and 2x + 1 are odd[x + 2] and even[x + 3].
            float minimum = float.MaxValue;
            float maximum = SmallestNormal;
            for (int ky = SharperKernelCenter; ky <= SharperKernelCenter + 1; ky++)
            {
                ref float even = ref Unsafe.Add(ref origin, (nuint)(this.rows[ky] + x));
                float left = Unsafe.Add(ref even, (nuint)(this.half + 2));
                float right = Unsafe.Add(ref even, 3U);
                minimum = KeepMinimum(minimum, left);
                maximum = KeepMaximum(maximum, left);
                minimum = KeepMinimum(minimum, right);
                maximum = KeepMaximum(maximum, right);
            }

            // libjxl adds the 144 products one at a time in row-major tap order.
            float sum = 0F;
            for (int ky = 0; ky < SharperKernelSize; ky++)
            {
                ref float even = ref Unsafe.Add(ref origin, (nuint)(this.rows[ky] + x));
                ref float odd = ref Unsafe.Add(ref even, (nuint)this.half);
                ref float weights = ref Unsafe.Add(ref kernel, (nuint)(ky * SharperKernelSize));
                for (nuint k = 0; k < SharperKernelSize / 2; k++)
                {
                    sum += Unsafe.Add(ref even, k) * Unsafe.Add(ref weights, 2 * k);
                    sum += Unsafe.Add(ref odd, k) * Unsafe.Add(ref weights, (2 * k) + 1);
                }
            }

            // libjxl multiplies the mask by one, which does not change it.
            float margin = this.mask[x];
            value = Bound(sum, minimum - margin, maximum + margin);
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector128<float> value)
        {
            ref float origin = ref MemoryMarshal.GetReference(this.window);
            ref float kernel = ref MemoryMarshal.GetReference(SharperKernel);
            Vector128<float> minimum = Vector128.Create(float.MaxValue);
            Vector128<float> maximum = Vector128.Create(SmallestNormal);
            for (int ky = SharperKernelCenter; ky <= SharperKernelCenter + 1; ky++)
            {
                ref float even = ref Unsafe.Add(ref origin, (nuint)(this.rows[ky] + x));
                Vector128<float> left = Vector128.LoadUnsafe(ref even, (nuint)(this.half + 2));
                Vector128<float> right = Vector128.LoadUnsafe(ref even, 3U);
                minimum = KeepMinimum(minimum, left);
                maximum = KeepMaximum(maximum, left);
                minimum = KeepMinimum(minimum, right);
                maximum = KeepMaximum(maximum, right);
            }

            Vector128<float> sum = Vector128<float>.Zero;
            for (int ky = 0; ky < SharperKernelSize; ky++)
            {
                ref float even = ref Unsafe.Add(ref origin, (nuint)(this.rows[ky] + x));
                ref float odd = ref Unsafe.Add(ref even, (nuint)this.half);
                ref float weights = ref Unsafe.Add(ref kernel, (nuint)(ky * SharperKernelSize));
                for (nuint k = 0; k < SharperKernelSize / 2; k++)
                {
                    sum += Vector128.LoadUnsafe(ref even, k) * Vector128.Create(Unsafe.Add(ref weights, 2 * k));
                    sum += Vector128.LoadUnsafe(ref odd, k) * Vector128.Create(Unsafe.Add(ref weights, (2 * k) + 1));
                }
            }

            Vector128<float> margin = Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(this.mask), (nuint)x);
            value = Bound(sum, minimum - margin, maximum + margin);
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector256<float> value)
        {
            ref float origin = ref MemoryMarshal.GetReference(this.window);
            ref float kernel = ref MemoryMarshal.GetReference(SharperKernel);
            Vector256<float> minimum = Vector256.Create(float.MaxValue);
            Vector256<float> maximum = Vector256.Create(SmallestNormal);
            for (int ky = SharperKernelCenter; ky <= SharperKernelCenter + 1; ky++)
            {
                ref float even = ref Unsafe.Add(ref origin, (nuint)(this.rows[ky] + x));
                Vector256<float> left = Vector256.LoadUnsafe(ref even, (nuint)(this.half + 2));
                Vector256<float> right = Vector256.LoadUnsafe(ref even, 3U);
                minimum = KeepMinimum(minimum, left);
                maximum = KeepMaximum(maximum, left);
                minimum = KeepMinimum(minimum, right);
                maximum = KeepMaximum(maximum, right);
            }

            Vector256<float> sum = Vector256<float>.Zero;
            for (int ky = 0; ky < SharperKernelSize; ky++)
            {
                ref float even = ref Unsafe.Add(ref origin, (nuint)(this.rows[ky] + x));
                ref float odd = ref Unsafe.Add(ref even, (nuint)this.half);
                ref float weights = ref Unsafe.Add(ref kernel, (nuint)(ky * SharperKernelSize));
                for (nuint k = 0; k < SharperKernelSize / 2; k++)
                {
                    sum += Vector256.LoadUnsafe(ref even, k) * Vector256.Create(Unsafe.Add(ref weights, 2 * k));
                    sum += Vector256.LoadUnsafe(ref odd, k) * Vector256.Create(Unsafe.Add(ref weights, (2 * k) + 1));
                }
            }

            Vector256<float> margin = Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(this.mask), (nuint)x);
            value = Bound(sum, minimum - margin, maximum + margin);
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector512<float> value)
        {
            ref float origin = ref MemoryMarshal.GetReference(this.window);
            ref float kernel = ref MemoryMarshal.GetReference(SharperKernel);
            Vector512<float> minimum = Vector512.Create(float.MaxValue);
            Vector512<float> maximum = Vector512.Create(SmallestNormal);
            for (int ky = SharperKernelCenter; ky <= SharperKernelCenter + 1; ky++)
            {
                ref float even = ref Unsafe.Add(ref origin, (nuint)(this.rows[ky] + x));
                Vector512<float> left = Vector512.LoadUnsafe(ref even, (nuint)(this.half + 2));
                Vector512<float> right = Vector512.LoadUnsafe(ref even, 3U);
                minimum = KeepMinimum(minimum, left);
                maximum = KeepMaximum(maximum, left);
                minimum = KeepMinimum(minimum, right);
                maximum = KeepMaximum(maximum, right);
            }

            Vector512<float> sum = Vector512<float>.Zero;
            for (int ky = 0; ky < SharperKernelSize; ky++)
            {
                ref float even = ref Unsafe.Add(ref origin, (nuint)(this.rows[ky] + x));
                ref float odd = ref Unsafe.Add(ref even, (nuint)this.half);
                ref float weights = ref Unsafe.Add(ref kernel, (nuint)(ky * SharperKernelSize));
                for (nuint k = 0; k < SharperKernelSize / 2; k++)
                {
                    sum += Vector512.LoadUnsafe(ref even, k) * Vector512.Create(Unsafe.Add(ref weights, 2 * k));
                    sum += Vector512.LoadUnsafe(ref odd, k) * Vector512.Create(Unsafe.Add(ref weights, (2 * k) + 1));
                }
            }

            Vector512<float> margin = Vector512.LoadUnsafe(ref MemoryMarshal.GetReference(this.mask), (nuint)x);
            value = Bound(sum, minimum - margin, maximum + margin);
        }
    }

    /// <summary>
    /// Computes the minimum and the maximum of the 5 x 5 result area of each result sample, which bound its four upsampled
    /// samples. It returns the minimum and stores the maximum itself.
    /// </summary>
    private readonly ref struct BoundsOperator : IColumnOperator
    {
        private readonly ReadOnlySpan<float> row0;
        private readonly ReadOnlySpan<float> row1;
        private readonly ReadOnlySpan<float> row2;
        private readonly ReadOnlySpan<float> row3;
        private readonly ReadOnlySpan<float> row4;
        private readonly Span<float> maximum;

        /// <summary>
        /// Initializes a new instance of the <see cref="BoundsOperator"/> struct.
        /// </summary>
        /// <param name="row0">The extended result row two rows above, clamped to the plane.</param>
        /// <param name="row1">The extended result row one row above, clamped to the plane.</param>
        /// <param name="row2">The extended result row.</param>
        /// <param name="row3">The extended result row one row below, clamped to the plane.</param>
        /// <param name="row4">The extended result row two rows below, clamped to the plane.</param>
        /// <param name="maximum">The row that receives the maxima. It does not overlap the other rows.</param>
        public BoundsOperator(
            ReadOnlySpan<float> row0,
            ReadOnlySpan<float> row1,
            ReadOnlySpan<float> row2,
            ReadOnlySpan<float> row3,
            ReadOnlySpan<float> row4,
            Span<float> maximum)
        {
            this.row0 = row0;
            this.row1 = row1;
            this.row2 = row2;
            this.row3 = row3;
            this.row4 = row4;
            this.maximum = maximum;
        }

        /// <inheritdoc/>
        public void Invoke(int x, out float value)
        {
            // The extended rows have two clamped samples before the result samples, so taps [x - 2, x + 2] are [x, x + 5).
            float minimum = float.MaxValue;
            float maximum = SmallestNormal;
            AddRowBounds(this.row0, x, UpsamplingSize, ref minimum, ref maximum);
            AddRowBounds(this.row1, x, UpsamplingSize, ref minimum, ref maximum);
            AddRowBounds(this.row2, x, UpsamplingSize, ref minimum, ref maximum);
            AddRowBounds(this.row3, x, UpsamplingSize, ref minimum, ref maximum);
            AddRowBounds(this.row4, x, UpsamplingSize, ref minimum, ref maximum);
            this.maximum[x] = maximum;
            value = minimum;
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector128<float> value)
        {
            Vector128<float> minimum = Vector128.Create(float.MaxValue);
            Vector128<float> maximum = Vector128.Create(SmallestNormal);
            AddRowBounds(this.row0, x, UpsamplingSize, ref minimum, ref maximum);
            AddRowBounds(this.row1, x, UpsamplingSize, ref minimum, ref maximum);
            AddRowBounds(this.row2, x, UpsamplingSize, ref minimum, ref maximum);
            AddRowBounds(this.row3, x, UpsamplingSize, ref minimum, ref maximum);
            AddRowBounds(this.row4, x, UpsamplingSize, ref minimum, ref maximum);
            maximum.StoreUnsafe(ref MemoryMarshal.GetReference(this.maximum), (nuint)x);
            value = minimum;
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector256<float> value)
        {
            Vector256<float> minimum = Vector256.Create(float.MaxValue);
            Vector256<float> maximum = Vector256.Create(SmallestNormal);
            AddRowBounds(this.row0, x, UpsamplingSize, ref minimum, ref maximum);
            AddRowBounds(this.row1, x, UpsamplingSize, ref minimum, ref maximum);
            AddRowBounds(this.row2, x, UpsamplingSize, ref minimum, ref maximum);
            AddRowBounds(this.row3, x, UpsamplingSize, ref minimum, ref maximum);
            AddRowBounds(this.row4, x, UpsamplingSize, ref minimum, ref maximum);
            maximum.StoreUnsafe(ref MemoryMarshal.GetReference(this.maximum), (nuint)x);
            value = minimum;
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector512<float> value)
        {
            Vector512<float> minimum = Vector512.Create(float.MaxValue);
            Vector512<float> maximum = Vector512.Create(SmallestNormal);
            AddRowBounds(this.row0, x, UpsamplingSize, ref minimum, ref maximum);
            AddRowBounds(this.row1, x, UpsamplingSize, ref minimum, ref maximum);
            AddRowBounds(this.row2, x, UpsamplingSize, ref minimum, ref maximum);
            AddRowBounds(this.row3, x, UpsamplingSize, ref minimum, ref maximum);
            AddRowBounds(this.row4, x, UpsamplingSize, ref minimum, ref maximum);
            maximum.StoreUnsafe(ref MemoryMarshal.GetReference(this.maximum), (nuint)x);
            value = minimum;
        }
    }

    /// <summary>
    /// Computes the error of one upsampling phase: the source sample minus the bounded upsampling of the result.
    /// </summary>
    /// <remarks>
    /// Column x of the operator is result column x. It gives upsampled column 2x + phase. The upsampling sums the 25 taps one at
    /// a time in row-major order, then bounds the sum by the result area, as libjxl does.
    /// </remarks>
    private readonly ref struct UpsamplingOperator : IColumnOperator
    {
        private readonly ReadOnlySpan<float> row0;
        private readonly ReadOnlySpan<float> row1;
        private readonly ReadOnlySpan<float> row2;
        private readonly ReadOnlySpan<float> row3;
        private readonly ReadOnlySpan<float> row4;
        private readonly ReadOnlySpan<float> kernel;
        private readonly ReadOnlySpan<float> minimum;
        private readonly ReadOnlySpan<float> maximum;
        private readonly ReadOnlySpan<float> original;
        private readonly int phase;

        /// <summary>
        /// Initializes a new instance of the <see cref="UpsamplingOperator"/> struct.
        /// </summary>
        /// <param name="row0">The extended result row two rows above, clamped to the plane.</param>
        /// <param name="row1">The extended result row one row above, clamped to the plane.</param>
        /// <param name="row2">The extended result row.</param>
        /// <param name="row3">The extended result row one row below, clamped to the plane.</param>
        /// <param name="row4">The extended result row two rows below, clamped to the plane.</param>
        /// <param name="kernel">The 25 weights of the phase.</param>
        /// <param name="minimum">The minima from <see cref="BoundsOperator"/>.</param>
        /// <param name="maximum">The maxima from <see cref="BoundsOperator"/>.</param>
        /// <param name="original">The source row, with the samples to read.</param>
        /// <param name="phase">The horizontal phase: zero for the even columns, one for the odd columns.</param>
        public UpsamplingOperator(
            ReadOnlySpan<float> row0,
            ReadOnlySpan<float> row1,
            ReadOnlySpan<float> row2,
            ReadOnlySpan<float> row3,
            ReadOnlySpan<float> row4,
            ReadOnlySpan<float> kernel,
            ReadOnlySpan<float> minimum,
            ReadOnlySpan<float> maximum,
            ReadOnlySpan<float> original,
            int phase)
        {
            this.row0 = row0;
            this.row1 = row1;
            this.row2 = row2;
            this.row3 = row3;
            this.row4 = row4;
            this.kernel = kernel;
            this.minimum = minimum;
            this.maximum = maximum;
            this.original = original;
            this.phase = phase;
        }

        /// <inheritdoc/>
        public void Invoke(int x, out float value)
        {
            ReadOnlySpan<float> kernel = this.kernel;
            float sum = 0F;
            sum = AddUpsamplingTaps(this.row0, x, kernel[..UpsamplingSize], sum);
            sum = AddUpsamplingTaps(this.row1, x, kernel.Slice(UpsamplingSize, UpsamplingSize), sum);
            sum = AddUpsamplingTaps(this.row2, x, kernel.Slice(2 * UpsamplingSize, UpsamplingSize), sum);
            sum = AddUpsamplingTaps(this.row3, x, kernel.Slice(3 * UpsamplingSize, UpsamplingSize), sum);
            sum = AddUpsamplingTaps(this.row4, x, kernel.Slice(4 * UpsamplingSize, UpsamplingSize), sum);
            float upsampled = Bound(sum, this.minimum[x], this.maximum[x]);

            // libjxl computes 1 * source + -1 * upsampled. Both products are exact, so this is the difference.
            value = this.original[(2 * x) + this.phase] - upsampled;
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector128<float> value)
        {
            ReadOnlySpan<float> kernel = this.kernel;
            Vector128<float> sum = Vector128<float>.Zero;
            sum = AddUpsamplingTaps(this.row0, x, kernel[..UpsamplingSize], sum);
            sum = AddUpsamplingTaps(this.row1, x, kernel.Slice(UpsamplingSize, UpsamplingSize), sum);
            sum = AddUpsamplingTaps(this.row2, x, kernel.Slice(2 * UpsamplingSize, UpsamplingSize), sum);
            sum = AddUpsamplingTaps(this.row3, x, kernel.Slice(3 * UpsamplingSize, UpsamplingSize), sum);
            sum = AddUpsamplingTaps(this.row4, x, kernel.Slice(4 * UpsamplingSize, UpsamplingSize), sum);
            Vector128<float> upsampled = Bound(
                sum,
                Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(this.minimum), (nuint)x),
                Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(this.maximum), (nuint)x));

            // The source columns [2x, 2x + 2 * lanes) separate into the even and the odd columns of the lanes.
            ref float pairs = ref Unsafe.Add(ref MemoryMarshal.GetReference(this.original), (nuint)(2 * x));
            SimdUtils.Deinterleave2(
                Vector128.LoadUnsafe(ref pairs).AsInt32(),
                Vector128.LoadUnsafe(ref pairs, (nuint)Vector128<float>.Count).AsInt32(),
                out Vector128<int> even,
                out Vector128<int> odd);

            value = (this.phase == 0 ? even : odd).AsSingle() - upsampled;
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector256<float> value)
        {
            ReadOnlySpan<float> kernel = this.kernel;
            Vector256<float> sum = Vector256<float>.Zero;
            sum = AddUpsamplingTaps(this.row0, x, kernel[..UpsamplingSize], sum);
            sum = AddUpsamplingTaps(this.row1, x, kernel.Slice(UpsamplingSize, UpsamplingSize), sum);
            sum = AddUpsamplingTaps(this.row2, x, kernel.Slice(2 * UpsamplingSize, UpsamplingSize), sum);
            sum = AddUpsamplingTaps(this.row3, x, kernel.Slice(3 * UpsamplingSize, UpsamplingSize), sum);
            sum = AddUpsamplingTaps(this.row4, x, kernel.Slice(4 * UpsamplingSize, UpsamplingSize), sum);
            Vector256<float> upsampled = Bound(
                sum,
                Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(this.minimum), (nuint)x),
                Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(this.maximum), (nuint)x));

            ref float pairs = ref Unsafe.Add(ref MemoryMarshal.GetReference(this.original), (nuint)(2 * x));
            SimdUtils.Deinterleave2(
                Vector256.LoadUnsafe(ref pairs).AsInt32(),
                Vector256.LoadUnsafe(ref pairs, (nuint)Vector256<float>.Count).AsInt32(),
                out Vector256<int> even,
                out Vector256<int> odd);

            value = (this.phase == 0 ? even : odd).AsSingle() - upsampled;
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector512<float> value)
        {
            ReadOnlySpan<float> kernel = this.kernel;
            Vector512<float> sum = Vector512<float>.Zero;
            sum = AddUpsamplingTaps(this.row0, x, kernel[..UpsamplingSize], sum);
            sum = AddUpsamplingTaps(this.row1, x, kernel.Slice(UpsamplingSize, UpsamplingSize), sum);
            sum = AddUpsamplingTaps(this.row2, x, kernel.Slice(2 * UpsamplingSize, UpsamplingSize), sum);
            sum = AddUpsamplingTaps(this.row3, x, kernel.Slice(3 * UpsamplingSize, UpsamplingSize), sum);
            sum = AddUpsamplingTaps(this.row4, x, kernel.Slice(4 * UpsamplingSize, UpsamplingSize), sum);
            Vector512<float> upsampled = Bound(
                sum,
                Vector512.LoadUnsafe(ref MemoryMarshal.GetReference(this.minimum), (nuint)x),
                Vector512.LoadUnsafe(ref MemoryMarshal.GetReference(this.maximum), (nuint)x));

            ref float pairs = ref Unsafe.Add(ref MemoryMarshal.GetReference(this.original), (nuint)(2 * x));
            SimdUtils.Deinterleave2(
                Vector512.LoadUnsafe(ref pairs).AsInt32(),
                Vector512.LoadUnsafe(ref pairs, (nuint)Vector512<float>.Count).AsInt32(),
                out Vector512<int> even,
                out Vector512<int> odd);

            value = (this.phase == 0 ? even : odd).AsSingle() - upsampled;
        }
    }

    /// <summary>
    /// Computes the transposed upsampling of one result sample: the sum of each upsampled sample in [2x - 4, 2x + 6) times
    /// its derivative with respect to the result sample. Columns and rows outside the plane are left out.
    /// </summary>
    /// <remarks>
    /// Each row in the window has the even columns in its first half and the odd columns from offset half. The sum adds the
    /// terms row by row and column by column with the double precision step of <see cref="AddDerivativeTerm(float, double, float)"/>.
    /// </remarks>
    private readonly ref struct AntiUpsamplingOperator : IColumnOperator
    {
        private readonly ReadOnlySpan<float> window;
        private readonly ReadOnlySpan<int> rows;
        private readonly ReadOnlySpan<float> kernels;
        private readonly int firstOffset;
        private readonly int width;
        private readonly int half;

        /// <summary>
        /// Initializes a new instance of the <see cref="AntiUpsamplingOperator"/> struct.
        /// </summary>
        /// <param name="window">The rows of upsampled samples.</param>
        /// <param name="rows">The offsets in the window of the rows inside the plane, from the first row in order.</param>
        /// <param name="firstOffset">The first row minus two times the result row.</param>
        /// <param name="width">The width of the upsampled plane.</param>
        /// <param name="half">The offset of the odd columns in a row: the result width.</param>
        /// <param name="kernels">The four phase kernels of the twofold upsampling.</param>
        public AntiUpsamplingOperator(ReadOnlySpan<float> window, ReadOnlySpan<int> rows, int firstOffset, int width, int half, ReadOnlySpan<float> kernels)
        {
            this.window = window;
            this.rows = rows;
            this.kernels = kernels;
            this.firstOffset = firstOffset;
            this.width = width;
            this.half = half;
        }

        /// <inheritdoc/>
        public void Invoke(int x, out float value)
        {
            int center = 2 * x;
            int start = Math.Max(center + AntiUpsamplingFirstOffset, 0);
            int end = Math.Min(center + AntiUpsamplingFirstOffset + AntiUpsamplingRows, this.width);
            float sum = 0F;
            for (int r = 0; r < this.rows.Length; r++)
            {
                int dy = this.firstOffset + r;
                int row = this.rows[r];
                for (int column = start; column < end; column++)
                {
                    float sample = this.window[row + ((column & 1) * this.half) + (column >> 1)];
                    sum = AddDerivativeTerm(sum, GetDerivative(this.kernels, column - center, dy), sample);
                }
            }

            value = sum;
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector128<float> value)
        {
            // All ten columns of each lane are inside the plane. Column 2x + dx of lane zero is at (dx & 1) * half + x + (dx >> 1),
            // and lane i reads the next samples, because column 2(x + i) + dx is i samples further in the same half. The terms
            // are added in the scalar order, so each lane gives the scalar value.
            ref float origin = ref MemoryMarshal.GetReference(this.window);
            Vector128<float> sum = Vector128<float>.Zero;
            for (int r = 0; r < this.rows.Length; r++)
            {
                int dy = this.firstOffset + r;
                int row = this.rows[r] + x;
                for (int dx = AntiUpsamplingFirstOffset; dx < AntiUpsamplingFirstOffset + AntiUpsamplingRows; dx++)
                {
                    Vector128<float> sample = Vector128.LoadUnsafe(ref origin, (nuint)(row + ((dx & 1) * this.half) + (dx >> 1)));
                    sum = AddDerivativeTerm(sum, GetDerivative(this.kernels, dx, dy), sample);
                }
            }

            value = sum;
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector256<float> value)
        {
            ref float origin = ref MemoryMarshal.GetReference(this.window);
            Vector256<float> sum = Vector256<float>.Zero;
            for (int r = 0; r < this.rows.Length; r++)
            {
                int dy = this.firstOffset + r;
                int row = this.rows[r] + x;
                for (int dx = AntiUpsamplingFirstOffset; dx < AntiUpsamplingFirstOffset + AntiUpsamplingRows; dx++)
                {
                    Vector256<float> sample = Vector256.LoadUnsafe(ref origin, (nuint)(row + ((dx & 1) * this.half) + (dx >> 1)));
                    sum = AddDerivativeTerm(sum, GetDerivative(this.kernels, dx, dy), sample);
                }
            }

            value = sum;
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector512<float> value)
        {
            ref float origin = ref MemoryMarshal.GetReference(this.window);
            Vector512<float> sum = Vector512<float>.Zero;
            for (int r = 0; r < this.rows.Length; r++)
            {
                int dy = this.firstOffset + r;
                int row = this.rows[r] + x;
                for (int dx = AntiUpsamplingFirstOffset; dx < AntiUpsamplingFirstOffset + AntiUpsamplingRows; dx++)
                {
                    Vector512<float> sample = Vector512.LoadUnsafe(ref origin, (nuint)(row + ((dx & 1) * this.half) + (dx >> 1)));
                    sum = AddDerivativeTerm(sum, GetDerivative(this.kernels, dx, dy), sample);
                }
            }

            value = sum;
        }
    }

    /// <summary>
    /// Bounds the iterative result by the 3 x 3 area of the sharper result, widened by two times the mask.
    /// </summary>
    private readonly ref struct RingingOperator : IColumnOperator
    {
        private readonly ReadOnlySpan<float> north;
        private readonly ReadOnlySpan<float> center;
        private readonly ReadOnlySpan<float> south;
        private readonly ReadOnlySpan<float> mask;
        private readonly ReadOnlySpan<float> result;

        /// <summary>
        /// Initializes a new instance of the <see cref="RingingOperator"/> struct.
        /// </summary>
        /// <param name="north">The sharper row above, or an empty span for the first row.</param>
        /// <param name="center">The sharper row. Its length is the plane width.</param>
        /// <param name="south">The sharper row below, or an empty span for the last row.</param>
        /// <param name="mask">The mask row.</param>
        /// <param name="result">The iterative result row.</param>
        public RingingOperator(
            ReadOnlySpan<float> north,
            ReadOnlySpan<float> center,
            ReadOnlySpan<float> south,
            ReadOnlySpan<float> mask,
            ReadOnlySpan<float> result)
        {
            this.north = north;
            this.center = center;
            this.south = south;
            this.mask = mask;
            this.result = result;
        }

        /// <inheritdoc/>
        public void Invoke(int x, out float value)
        {
            // The bounds start at the center sample, then add the area in row-major order. libjxl skips the samples outside the
            // plane. The center sample is part of the area too.
            float minimum = this.center[x];
            float maximum = minimum;
            int start = Math.Max(x - 1, 0);
            int count = Math.Min(x + 2, this.center.Length) - start;
            if (!this.north.IsEmpty)
            {
                AddRowBounds(this.north, start, count, ref minimum, ref maximum);
            }

            AddRowBounds(this.center, start, count, ref minimum, ref maximum);
            if (!this.south.IsEmpty)
            {
                AddRowBounds(this.south, start, count, ref minimum, ref maximum);
            }

            float margin = this.mask[x] * RingingMaskMultiplier;
            value = Bound(this.result[x], minimum - margin, maximum + margin);
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector128<float> value)
        {
            Vector128<float> minimum = Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(this.center), (nuint)x);
            Vector128<float> maximum = minimum;
            if (!this.north.IsEmpty)
            {
                AddRowBounds(this.north, x - 1, 3, ref minimum, ref maximum);
            }

            AddRowBounds(this.center, x - 1, 3, ref minimum, ref maximum);
            if (!this.south.IsEmpty)
            {
                AddRowBounds(this.south, x - 1, 3, ref minimum, ref maximum);
            }

            Vector128<float> margin = Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(this.mask), (nuint)x) * RingingMaskMultiplier;
            value = Bound(Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(this.result), (nuint)x), minimum - margin, maximum + margin);
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector256<float> value)
        {
            Vector256<float> minimum = Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(this.center), (nuint)x);
            Vector256<float> maximum = minimum;
            if (!this.north.IsEmpty)
            {
                AddRowBounds(this.north, x - 1, 3, ref minimum, ref maximum);
            }

            AddRowBounds(this.center, x - 1, 3, ref minimum, ref maximum);
            if (!this.south.IsEmpty)
            {
                AddRowBounds(this.south, x - 1, 3, ref minimum, ref maximum);
            }

            Vector256<float> margin = Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(this.mask), (nuint)x) * RingingMaskMultiplier;
            value = Bound(Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(this.result), (nuint)x), minimum - margin, maximum + margin);
        }

        /// <inheritdoc/>
        public void Invoke(int x, out Vector512<float> value)
        {
            Vector512<float> minimum = Vector512.LoadUnsafe(ref MemoryMarshal.GetReference(this.center), (nuint)x);
            Vector512<float> maximum = minimum;
            if (!this.north.IsEmpty)
            {
                AddRowBounds(this.north, x - 1, 3, ref minimum, ref maximum);
            }

            AddRowBounds(this.center, x - 1, 3, ref minimum, ref maximum);
            if (!this.south.IsEmpty)
            {
                AddRowBounds(this.south, x - 1, 3, ref minimum, ref maximum);
            }

            Vector512<float> margin = Vector512.LoadUnsafe(ref MemoryMarshal.GetReference(this.mask), (nuint)x) * RingingMaskMultiplier;
            value = Bound(Vector512.LoadUnsafe(ref MemoryMarshal.GetReference(this.result), (nuint)x), minimum - margin, maximum + margin);
        }
    }
}
