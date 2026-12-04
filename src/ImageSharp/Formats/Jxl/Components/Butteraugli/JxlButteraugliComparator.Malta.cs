// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Butteraugli;

/// <content>
/// Compares the frequency bands with the Malta line filters.
/// </content>
internal sealed partial class JxlButteraugliComparator
{
    /// <summary>
    /// The half length of the line filters, used in the normalization of the weights.
    /// </summary>
    private const double MaltaLineLength = 3.75D;

    /// <summary>
    /// The weight scale of the symmetric objective.
    /// </summary>
    private const float MaltaWeightGreater = 0.5F;

    /// <summary>
    /// The weight scale of the half-open objectives.
    /// </summary>
    private const float MaltaWeightLess = 0.33F;

    /// <summary>
    /// The radius of the line filters in pixels.
    /// </summary>
    private const int MaltaRadius = 4;

    /// <summary>
    /// The width and height of the window of one line filter output.
    /// </summary>
    private const int MaltaWindowSize = (2 * MaltaRadius) + 1;

    /// <summary>
    /// Defines the line filters of one Malta variant.
    /// </summary>
    /// <remarks>
    /// The window is the 9 by 9 pixel square around the output pixel. Row r of the window is r - 4 pixels from the output row,
    /// and column c is c - 4 pixels from the output column. The output is the sum of the squared line sums. For the SIMD overloads,
    /// lane i belongs to the window one column to the right of lane i - 1, so one unaligned load per tap gives the tap of each lane.
    /// The members are static, so callers pass the type and not an instance.
    /// </remarks>
    private interface IMaltaOperator
    {
        /// <summary>
        /// Gets the multiplier of the filter weights.
        /// </summary>
        public static abstract double LineMultiplier { get; }

        /// <summary>
        /// Adds the filter output of one pixel to an accumulated difference.
        /// </summary>
        /// <param name="accumulator">The accumulated difference of the pixel.</param>
        /// <param name="window">The top-left value of the window.</param>
        /// <param name="stride">The distance between window rows.</param>
        /// <returns>The accumulated difference plus the filter output.</returns>
        public static abstract float Invoke(float accumulator, ref float window, nuint stride);

        /// <summary>
        /// Adds the filter outputs of consecutive pixels to their accumulated differences.
        /// </summary>
        /// <param name="accumulator">The accumulated differences of the pixels.</param>
        /// <param name="window">The top-left value of the window of the first lane.</param>
        /// <param name="stride">The distance between window rows.</param>
        /// <returns>The accumulated differences plus the filter outputs.</returns>
        public static abstract Vector128<float> Invoke(Vector128<float> accumulator, ref float window, nuint stride);

        /// <inheritdoc cref="Invoke(Vector128{float}, ref float, nuint)"/>
        public static abstract Vector256<float> Invoke(Vector256<float> accumulator, ref float window, nuint stride);

        /// <inheritdoc cref="Invoke(Vector128{float}, ref float, nuint)"/>
        public static abstract Vector512<float> Invoke(Vector512<float> accumulator, ref float window, nuint stride);
    }

    /// <summary>
    /// Adds the Malta difference of two bands to an accumulated difference plane.
    /// </summary>
    /// <typeparam name="TOperator">The type of the Malta variant.</typeparam>
    /// <param name="reference">The band of the reference image.</param>
    /// <param name="test">The band of the distorted image.</param>
    /// <param name="weightGreater">The weight of the symmetric objective.</param>
    /// <param name="weightLess">The weight of the half-open objectives.</param>
    /// <param name="norm">The normalization constant of the band.</param>
    /// <param name="differences">The scratch plane for the weighted pixel differences.</param>
    /// <param name="blockDifference">The accumulated difference plane.</param>
    private static void AddMaltaDifference<TOperator>(
        Buffer2D<float> reference,
        Buffer2D<float> test,
        double weightGreater,
        double weightLess,
        double norm,
        Buffer2D<float> differences,
        Span<float> blockDifference)
        where TOperator : struct, IMaltaOperator
    {
        int width = reference.Width;
        int height = reference.Height;

        // The weights are in double precision, and only the products with the norm round to float.
        double lineScale = (MaltaLineLength * 2D) + 1D;
        double greater = TOperator.LineMultiplier * Math.Sqrt(MaltaWeightGreater * weightGreater) / lineScale;
        double less = TOperator.LineMultiplier * Math.Sqrt(MaltaWeightLess * weightLess) / lineScale;
        Span<float> difference = differences.DangerousGetSingleSpan();
        MaltaDifferenceOperator differenceOperator = new((float)norm, (float)(greater * norm), (float)(less * norm));
        ApplyPlaneOperator<MaltaDifferenceOperator, MaltaDifferenceOperator>(
            reference.DangerousGetSingleSpan(),
            test.DangerousGetSingleSpan(),
            difference,
            differenceOperator);

        ref float differenceValue = ref MemoryMarshal.GetReference(difference);
        ref float blockValue = ref MemoryMarshal.GetReference(blockDifference);
        nuint stride = (nuint)width;
        int end = width - MaltaRadius;

        for (int y = 0; y < height; y++)
        {
            if (y < MaltaRadius || y >= height - MaltaRadius)
            {
                for (int x = 0; x < width; x++)
                {
                    AddPaddedMaltaUnit<TOperator>(difference, width, height, x, y, ref blockValue);
                }

                continue;
            }

            // Window row 0 of output row y is image row y - 4, and window column 0 of output column x is image column x - 4.
            ref float windowRow = ref Unsafe.Add(ref differenceValue, (nuint)(y - MaltaRadius) * stride);
            ref float blockRow = ref Unsafe.Add(ref blockValue, (nuint)y * stride);
            int x0 = MaltaRadius;

            // Every tap of the interior pixels is inside the image, so the lanes read the plane directly.
            // Smaller widths continue from the first column that a wider width did not process.
            if (Vector512.IsHardwareAccelerated)
            {
                for (; x0 + Vector512<float>.Count <= end; x0 += Vector512<float>.Count)
                {
                    ref float window = ref Unsafe.Add(ref windowRow, (nuint)(x0 - MaltaRadius));
                    TOperator.Invoke(Vector512.LoadUnsafe(ref blockRow, (nuint)x0), ref window, stride).StoreUnsafe(ref blockRow, (nuint)x0);
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                for (; x0 + Vector256<float>.Count <= end; x0 += Vector256<float>.Count)
                {
                    ref float window = ref Unsafe.Add(ref windowRow, (nuint)(x0 - MaltaRadius));
                    TOperator.Invoke(Vector256.LoadUnsafe(ref blockRow, (nuint)x0), ref window, stride).StoreUnsafe(ref blockRow, (nuint)x0);
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                for (; x0 + Vector128<float>.Count <= end; x0 += Vector128<float>.Count)
                {
                    ref float window = ref Unsafe.Add(ref windowRow, (nuint)(x0 - MaltaRadius));
                    TOperator.Invoke(Vector128.LoadUnsafe(ref blockRow, (nuint)x0), ref window, stride).StoreUnsafe(ref blockRow, (nuint)x0);
                }
            }

            for (; x0 < end; x0++)
            {
                ref float block = ref Unsafe.Add(ref blockRow, (nuint)x0);
                block = TOperator.Invoke(block, ref Unsafe.Add(ref windowRow, (nuint)(x0 - MaltaRadius)), stride);
            }

            // The first and last four columns have taps outside the image.
            for (int x = 0; x < MaltaRadius; x++)
            {
                AddPaddedMaltaUnit<TOperator>(difference, width, height, x, y, ref blockValue);
                AddPaddedMaltaUnit<TOperator>(difference, width, height, end + x, y, ref blockValue);
            }
        }
    }

    /// <summary>
    /// Adds the filter output of one pixel near the border. The taps outside the image read zero.
    /// </summary>
    /// <typeparam name="TOperator">The type of the Malta variant.</typeparam>
    /// <param name="difference">The weighted pixel differences.</param>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="x">The column of the pixel.</param>
    /// <param name="y">The row of the pixel.</param>
    /// <param name="block">The first value of the accumulated difference plane.</param>
    private static void AddPaddedMaltaUnit<TOperator>(ReadOnlySpan<float> difference, int width, int height, int x, int y, ref float block)
        where TOperator : struct, IMaltaOperator
    {
        // The 9 by 9 window copy has zeros for the taps outside the image. The filter then reads it with a stride of nine.
        InlineArray128<float> padded = default;
        Span<float> window = padded;
        for (int row = 0; row < MaltaWindowSize; row++)
        {
            int sourceY = y + row - MaltaRadius;
            if ((uint)sourceY >= (uint)height)
            {
                continue;
            }

            int start = Math.Max(0, x - MaltaRadius);
            int stop = Math.Min(width, x + MaltaRadius + 1);
            int windowStart = (row * MaltaWindowSize) + start - (x - MaltaRadius);
            difference.Slice((sourceY * width) + start, stop - start).CopyTo(window[windowStart..]);
        }

        ref float value = ref Unsafe.Add(ref block, (nuint)((y * width) + x));
        value = TOperator.Invoke(value, ref MemoryMarshal.GetReference(window), MaltaWindowSize);
    }

    /// <summary>
    /// Adds the half-open objectives of the Malta difference in double precision.
    /// </summary>
    /// <remarks>
    /// For a negative reference value, a distorted value above -0.55 times its magnitude decreases the difference, and a
    /// distorted value below -1.05 times its magnitude increases it. The positive case mirrors this. The term is the scale
    /// times the distance to the range limit. The SIMD form adds the scale times a signed distance, which is zero where no
    /// objective applies. Subtracting a product gives the same value as adding its negation, so each lane matches the scalar form.
    /// </remarks>
    /// <param name="reference">The reference values.</param>
    /// <param name="test">The distorted values.</param>
    /// <param name="sum">The symmetric difference.</param>
    /// <param name="scale">The scale of the half-open objectives.</param>
    /// <returns>The corrected difference.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<double> AddHalfOpenObjectives(Vector128<double> reference, Vector128<double> test, Vector128<double> sum, Vector128<double> scale)
    {
        Vector128<double> magnitude = Vector128.Abs(reference);
        Vector128<double> tooSmall = Vector128.Create(0.55D) * magnitude;
        Vector128<double> tooBig = Vector128.Create(1.05D) * magnitude;
        Vector128<double> belowZero = Vector128.ConditionalSelect(Vector128.LessThan(test, -tooBig), -test - tooBig, Vector128<double>.Zero);
        Vector128<double> ifNegative = Vector128.ConditionalSelect(Vector128.GreaterThan(test, -tooSmall), -(test + tooSmall), belowZero);
        Vector128<double> aboveZero = Vector128.ConditionalSelect(Vector128.GreaterThan(test, tooBig), -(test - tooBig), Vector128<double>.Zero);
        Vector128<double> ifPositive = Vector128.ConditionalSelect(Vector128.LessThan(test, tooSmall), tooSmall - test, aboveZero);
        Vector128<double> distance = Vector128.ConditionalSelect(Vector128.LessThan(reference, Vector128<double>.Zero), ifNegative, ifPositive);
        return sum + (scale * distance);
    }

    /// <inheritdoc cref="AddHalfOpenObjectives(Vector128{double}, Vector128{double}, Vector128{double}, Vector128{double})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<double> AddHalfOpenObjectives(Vector256<double> reference, Vector256<double> test, Vector256<double> sum, Vector256<double> scale)
    {
        Vector256<double> magnitude = Vector256.Abs(reference);
        Vector256<double> tooSmall = Vector256.Create(0.55D) * magnitude;
        Vector256<double> tooBig = Vector256.Create(1.05D) * magnitude;
        Vector256<double> belowZero = Vector256.ConditionalSelect(Vector256.LessThan(test, -tooBig), -test - tooBig, Vector256<double>.Zero);
        Vector256<double> ifNegative = Vector256.ConditionalSelect(Vector256.GreaterThan(test, -tooSmall), -(test + tooSmall), belowZero);
        Vector256<double> aboveZero = Vector256.ConditionalSelect(Vector256.GreaterThan(test, tooBig), -(test - tooBig), Vector256<double>.Zero);
        Vector256<double> ifPositive = Vector256.ConditionalSelect(Vector256.LessThan(test, tooSmall), tooSmall - test, aboveZero);
        Vector256<double> distance = Vector256.ConditionalSelect(Vector256.LessThan(reference, Vector256<double>.Zero), ifNegative, ifPositive);
        return sum + (scale * distance);
    }

    /// <inheritdoc cref="AddHalfOpenObjectives(Vector128{double}, Vector128{double}, Vector128{double}, Vector128{double})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<double> AddHalfOpenObjectives(Vector512<double> reference, Vector512<double> test, Vector512<double> sum, Vector512<double> scale)
    {
        Vector512<double> magnitude = Vector512.Abs(reference);
        Vector512<double> tooSmall = Vector512.Create(0.55D) * magnitude;
        Vector512<double> tooBig = Vector512.Create(1.05D) * magnitude;
        Vector512<double> belowZero = Vector512.ConditionalSelect(Vector512.LessThan(test, -tooBig), -test - tooBig, Vector512<double>.Zero);
        Vector512<double> ifNegative = Vector512.ConditionalSelect(Vector512.GreaterThan(test, -tooSmall), -(test + tooSmall), belowZero);
        Vector512<double> aboveZero = Vector512.ConditionalSelect(Vector512.GreaterThan(test, tooBig), -(test - tooBig), Vector512<double>.Zero);
        Vector512<double> ifPositive = Vector512.ConditionalSelect(Vector512.LessThan(test, tooSmall), tooSmall - test, aboveZero);
        Vector512<double> distance = Vector512.ConditionalSelect(Vector512.LessThan(reference, Vector512<double>.Zero), ifNegative, ifPositive);
        return sum + (scale * distance);
    }

    /// <summary>
    /// Adds five values in the order of the reference: (a + b) + (c + (d + e)).
    /// </summary>
    /// <param name="a">Value 1.</param>
    /// <param name="b">Value 2.</param>
    /// <param name="c">Value 3.</param>
    /// <param name="d">Value 4.</param>
    /// <param name="e">Value 5.</param>
    /// <returns>The sum.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Sum(float a, float b, float c, float d, float e)
        => (a + b) + (c + (d + e));

    /// <inheritdoc cref="Sum(float, float, float, float, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Sum(Vector128<float> a, Vector128<float> b, Vector128<float> c, Vector128<float> d, Vector128<float> e)
        => (a + b) + (c + (d + e));

    /// <inheritdoc cref="Sum(float, float, float, float, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Sum(Vector256<float> a, Vector256<float> b, Vector256<float> c, Vector256<float> d, Vector256<float> e)
        => (a + b) + (c + (d + e));

    /// <inheritdoc cref="Sum(float, float, float, float, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> Sum(Vector512<float> a, Vector512<float> b, Vector512<float> c, Vector512<float> d, Vector512<float> e)
        => (a + b) + (c + (d + e));

    /// <summary>
    /// Adds seven values in the order of the reference: (a + b) + (c + ((d + e) + (f + g))).
    /// </summary>
    /// <param name="a">Value 1.</param>
    /// <param name="b">Value 2.</param>
    /// <param name="c">Value 3.</param>
    /// <param name="d">Value 4.</param>
    /// <param name="e">Value 5.</param>
    /// <param name="f">Value 6.</param>
    /// <param name="g">Value 7.</param>
    /// <returns>The sum.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Sum(float a, float b, float c, float d, float e, float f, float g)
        => (a + b) + (c + ((d + e) + (f + g)));

    /// <inheritdoc cref="Sum(float, float, float, float, float, float, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Sum(
        Vector128<float> a,
        Vector128<float> b,
        Vector128<float> c,
        Vector128<float> d,
        Vector128<float> e,
        Vector128<float> f,
        Vector128<float> g)
        => (a + b) + (c + ((d + e) + (f + g)));

    /// <inheritdoc cref="Sum(float, float, float, float, float, float, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Sum(
        Vector256<float> a,
        Vector256<float> b,
        Vector256<float> c,
        Vector256<float> d,
        Vector256<float> e,
        Vector256<float> f,
        Vector256<float> g)
        => (a + b) + (c + ((d + e) + (f + g)));

    /// <inheritdoc cref="Sum(float, float, float, float, float, float, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> Sum(
        Vector512<float> a,
        Vector512<float> b,
        Vector512<float> c,
        Vector512<float> d,
        Vector512<float> e,
        Vector512<float> f,
        Vector512<float> g)
        => (a + b) + (c + ((d + e) + (f + g)));

    /// <summary>
    /// Adds nine values in the order of the reference: (((a + b) + (c + d)) + ((e + f) + (g + h))) + i.
    /// </summary>
    /// <param name="a">Value 1.</param>
    /// <param name="b">Value 2.</param>
    /// <param name="c">Value 3.</param>
    /// <param name="d">Value 4.</param>
    /// <param name="e">Value 5.</param>
    /// <param name="f">Value 6.</param>
    /// <param name="g">Value 7.</param>
    /// <param name="h">Value 8.</param>
    /// <param name="i">Value 9.</param>
    /// <returns>The sum.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Sum(float a, float b, float c, float d, float e, float f, float g, float h, float i)
        => (((a + b) + (c + d)) + ((e + f) + (g + h))) + i;

    /// <inheritdoc cref="Sum(float, float, float, float, float, float, float, float, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Sum(
        Vector128<float> a,
        Vector128<float> b,
        Vector128<float> c,
        Vector128<float> d,
        Vector128<float> e,
        Vector128<float> f,
        Vector128<float> g,
        Vector128<float> h,
        Vector128<float> i)
        => (((a + b) + (c + d)) + ((e + f) + (g + h))) + i;

    /// <inheritdoc cref="Sum(float, float, float, float, float, float, float, float, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Sum(
        Vector256<float> a,
        Vector256<float> b,
        Vector256<float> c,
        Vector256<float> d,
        Vector256<float> e,
        Vector256<float> f,
        Vector256<float> g,
        Vector256<float> h,
        Vector256<float> i)
        => (((a + b) + (c + d)) + ((e + f) + (g + h))) + i;

    /// <inheritdoc cref="Sum(float, float, float, float, float, float, float, float, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> Sum(
        Vector512<float> a,
        Vector512<float> b,
        Vector512<float> c,
        Vector512<float> d,
        Vector512<float> e,
        Vector512<float> f,
        Vector512<float> g,
        Vector512<float> h,
        Vector512<float> i)
        => (((a + b) + (c + d)) + ((e + f) + (g + h))) + i;

    /// <summary>
    /// Computes the weighted pixel difference that the Malta filters read.
    /// </summary>
    /// <remarks>
    /// The symmetric objective is the scaled difference. The scale shrinks as the mean magnitude grows. The half-open objectives
    /// then add a term where the distorted value leaves a range around the reference value. The first input is the reference band,
    /// the second input is the distorted band, and the target receives the weighted difference.
    /// </remarks>
    private readonly struct MaltaDifferenceOperator : IPlaneOperator<MaltaDifferenceOperator>
    {
        /// <summary>
        /// The normalization constant of the band.
        /// </summary>
        private readonly float norm;

        /// <summary>
        /// The numerator of the symmetric objective scale.
        /// </summary>
        private readonly float greater;

        /// <summary>
        /// The numerator of the half-open objective scale.
        /// </summary>
        private readonly float less;

        /// <summary>
        /// Initializes a new instance of the <see cref="MaltaDifferenceOperator"/> struct.
        /// </summary>
        /// <param name="norm">The normalization constant of the band.</param>
        /// <param name="greater">The numerator of the symmetric objective scale.</param>
        /// <param name="less">The numerator of the half-open objective scale.</param>
        public MaltaDifferenceOperator(float norm, float greater, float less)
        {
            this.norm = norm;
            this.greater = greater;
            this.less = less;
        }

        /// <inheritdoc/>
        public static void Invoke(float first, float second, ref float target, in MaltaDifferenceOperator state)
        {
            float denominator = state.norm + (0.5F * (MathF.Abs(first) + MathF.Abs(second)));
            float difference = state.greater / denominator * (first - second);
            double scale = state.less / denominator;
            double reference = first;
            double test = second;
            double tooSmall = 0.55D * Math.Abs(reference);
            double tooBig = 1.05D * Math.Abs(reference);

            if (first < 0F)
            {
                if (test > -tooSmall)
                {
                    difference = (float)(difference - (scale * (test + tooSmall)));
                }
                else if (test < -tooBig)
                {
                    difference = (float)(difference + (scale * (-test - tooBig)));
                }
            }
            else if (test < tooSmall)
            {
                difference = (float)(difference + (scale * (tooSmall - test)));
            }
            else if (test > tooBig)
            {
                difference = (float)(difference - (scale * (test - tooBig)));
            }

            target = difference;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector128<float> first, Vector128<float> second, ref Vector128<float> target, in MaltaDifferenceOperator state)
        {
            Vector128<float> denominator = Vector128.Create(state.norm) + (Vector128.Create(0.5F) * (Vector128.Abs(first) + Vector128.Abs(second)));
            Vector128<float> difference = Vector128.Create(state.greater) / denominator * (first - second);
            Vector128<float> scale = Vector128.Create(state.less) / denominator;

            // The half-open objectives run in double precision. Widen splits the lanes into the lower and the upper half,
            // and Narrow joins them again in the same order.
            (Vector128<double> referenceLower, Vector128<double> referenceUpper) = Vector128.Widen(first);
            (Vector128<double> testLower, Vector128<double> testUpper) = Vector128.Widen(second);
            (Vector128<double> differenceLower, Vector128<double> differenceUpper) = Vector128.Widen(difference);
            (Vector128<double> scaleLower, Vector128<double> scaleUpper) = Vector128.Widen(scale);
            target = Vector128.Narrow(
                AddHalfOpenObjectives(referenceLower, testLower, differenceLower, scaleLower),
                AddHalfOpenObjectives(referenceUpper, testUpper, differenceUpper, scaleUpper));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector256<float> first, Vector256<float> second, ref Vector256<float> target, in MaltaDifferenceOperator state)
        {
            Vector256<float> denominator = Vector256.Create(state.norm) + (Vector256.Create(0.5F) * (Vector256.Abs(first) + Vector256.Abs(second)));
            Vector256<float> difference = Vector256.Create(state.greater) / denominator * (first - second);
            Vector256<float> scale = Vector256.Create(state.less) / denominator;
            (Vector256<double> referenceLower, Vector256<double> referenceUpper) = Vector256.Widen(first);
            (Vector256<double> testLower, Vector256<double> testUpper) = Vector256.Widen(second);
            (Vector256<double> differenceLower, Vector256<double> differenceUpper) = Vector256.Widen(difference);
            (Vector256<double> scaleLower, Vector256<double> scaleUpper) = Vector256.Widen(scale);
            target = Vector256.Narrow(
                AddHalfOpenObjectives(referenceLower, testLower, differenceLower, scaleLower),
                AddHalfOpenObjectives(referenceUpper, testUpper, differenceUpper, scaleUpper));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector512<float> first, Vector512<float> second, ref Vector512<float> target, in MaltaDifferenceOperator state)
        {
            Vector512<float> denominator = Vector512.Create(state.norm) + (Vector512.Create(0.5F) * (Vector512.Abs(first) + Vector512.Abs(second)));
            Vector512<float> difference = Vector512.Create(state.greater) / denominator * (first - second);
            Vector512<float> scale = Vector512.Create(state.less) / denominator;
            (Vector512<double> referenceLower, Vector512<double> referenceUpper) = Vector512.Widen(first);
            (Vector512<double> testLower, Vector512<double> testUpper) = Vector512.Widen(second);
            (Vector512<double> differenceLower, Vector512<double> differenceUpper) = Vector512.Widen(difference);
            (Vector512<double> scaleLower, Vector512<double> scaleUpper) = Vector512.Widen(scale);
            target = Vector512.Narrow(
                AddHalfOpenObjectives(referenceLower, testLower, differenceLower, scaleLower),
                AddHalfOpenObjectives(referenceUpper, testUpper, differenceUpper, scaleUpper));
        }
    }

    /// <summary>
    /// Applies the sixteen five-tap line filters that the medium- and high-frequency bands use.
    /// </summary>
    /// <remarks>
    /// Each line has five taps two pixels apart: the center, two taps on each side, and a length of nine pixels.
    /// </remarks>
    private readonly struct LowFrequencyMaltaOperator : IMaltaOperator
    {
        /// <inheritdoc/>
        public static double LineMultiplier => 0.611612573796D;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Invoke(float accumulator, ref float window, nuint stride)
        {
            ref float row0 = ref window;
            ref float row1 = ref Unsafe.Add(ref window, stride);
            ref float row2 = ref Unsafe.Add(ref window, 2 * stride);
            ref float row3 = ref Unsafe.Add(ref window, 3 * stride);
            ref float row4 = ref Unsafe.Add(ref window, 4 * stride);
            ref float row5 = ref Unsafe.Add(ref window, 5 * stride);
            ref float row6 = ref Unsafe.Add(ref window, 6 * stride);
            ref float row7 = ref Unsafe.Add(ref window, 7 * stride);
            ref float row8 = ref Unsafe.Add(ref window, 8 * stride);
            float center = Unsafe.Add(ref row4, (nuint)4);

            float sum0 = Sum(row4, Unsafe.Add(ref row4, (nuint)2), center, Unsafe.Add(ref row4, (nuint)6), Unsafe.Add(ref row4, (nuint)8));

            float sum1 = Sum(
                Unsafe.Add(ref row0, (nuint)4),
                Unsafe.Add(ref row2, (nuint)4),
                center,
                Unsafe.Add(ref row6, (nuint)4),
                Unsafe.Add(ref row8, (nuint)4));

            float sum2 = Sum(
                Unsafe.Add(ref row1, (nuint)1),
                Unsafe.Add(ref row2, (nuint)2),
                center,
                Unsafe.Add(ref row6, (nuint)6),
                Unsafe.Add(ref row7, (nuint)7));

            float sum3 = Sum(
                Unsafe.Add(ref row1, (nuint)7),
                Unsafe.Add(ref row2, (nuint)6),
                center,
                Unsafe.Add(ref row6, (nuint)2),
                Unsafe.Add(ref row7, (nuint)1));

            float sum4 = Sum(
                Unsafe.Add(ref row0, (nuint)5),
                Unsafe.Add(ref row2, (nuint)5),
                center,
                Unsafe.Add(ref row6, (nuint)3),
                Unsafe.Add(ref row8, (nuint)3));

            float sum5 = Sum(
                Unsafe.Add(ref row0, (nuint)3),
                Unsafe.Add(ref row2, (nuint)3),
                center,
                Unsafe.Add(ref row6, (nuint)5),
                Unsafe.Add(ref row8, (nuint)5));

            float sum6 = Sum(row3, Unsafe.Add(ref row3, (nuint)2), center, Unsafe.Add(ref row5, (nuint)6), Unsafe.Add(ref row5, (nuint)8));
            float sum7 = Sum(row5, Unsafe.Add(ref row5, (nuint)2), center, Unsafe.Add(ref row3, (nuint)6), Unsafe.Add(ref row3, (nuint)8));

            float sum8 = Sum(
                Unsafe.Add(ref row1, (nuint)2),
                Unsafe.Add(ref row2, (nuint)3),
                center,
                Unsafe.Add(ref row6, (nuint)5),
                Unsafe.Add(ref row7, (nuint)6));

            float sum9 = Sum(
                Unsafe.Add(ref row1, (nuint)6),
                Unsafe.Add(ref row2, (nuint)5),
                center,
                Unsafe.Add(ref row6, (nuint)3),
                Unsafe.Add(ref row7, (nuint)2));

            float sum10 = Sum(
                Unsafe.Add(ref row2, (nuint)1),
                Unsafe.Add(ref row3, (nuint)2),
                center,
                Unsafe.Add(ref row5, (nuint)6),
                Unsafe.Add(ref row6, (nuint)7));

            float sum11 = Sum(
                Unsafe.Add(ref row2, (nuint)7),
                Unsafe.Add(ref row3, (nuint)6),
                center,
                Unsafe.Add(ref row5, (nuint)2),
                Unsafe.Add(ref row6, (nuint)1));

            float sum12 = Sum(row6, Unsafe.Add(ref row5, (nuint)2), center, Unsafe.Add(ref row3, (nuint)6), Unsafe.Add(ref row2, (nuint)8));
            float sum13 = Sum(row2, Unsafe.Add(ref row3, (nuint)2), center, Unsafe.Add(ref row5, (nuint)6), Unsafe.Add(ref row6, (nuint)8));

            float sum14 = Sum(
                Unsafe.Add(ref row0, (nuint)2),
                Unsafe.Add(ref row2, (nuint)3),
                center,
                Unsafe.Add(ref row6, (nuint)5),
                Unsafe.Add(ref row8, (nuint)6));

            float sum15 = Sum(
                Unsafe.Add(ref row0, (nuint)6),
                Unsafe.Add(ref row2, (nuint)5),
                center,
                Unsafe.Add(ref row6, (nuint)3),
                Unsafe.Add(ref row8, (nuint)2));

            float unit = sum0 * sum0;
            unit = float.MultiplyAddEstimate(sum1, sum1, unit);
            unit = float.MultiplyAddEstimate(sum2, sum2, unit);
            unit = float.MultiplyAddEstimate(sum3, sum3, unit);
            unit = float.MultiplyAddEstimate(sum4, sum4, unit);
            unit = float.MultiplyAddEstimate(sum5, sum5, unit);
            unit = float.MultiplyAddEstimate(sum6, sum6, unit);
            unit = float.MultiplyAddEstimate(sum7, sum7, unit);
            unit = float.MultiplyAddEstimate(sum8, sum8, unit);
            unit = float.MultiplyAddEstimate(sum9, sum9, unit);
            unit = float.MultiplyAddEstimate(sum10, sum10, unit);
            unit = float.MultiplyAddEstimate(sum11, sum11, unit);
            unit = float.MultiplyAddEstimate(sum12, sum12, unit);
            unit = float.MultiplyAddEstimate(sum13, sum13, unit);
            unit = float.MultiplyAddEstimate(sum14, sum14, unit);
            unit = float.MultiplyAddEstimate(sum15, sum15, unit);
            return accumulator + unit;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<float> accumulator, ref float window, nuint stride)
        {
            ref float row0 = ref window;
            ref float row1 = ref Unsafe.Add(ref window, stride);
            ref float row2 = ref Unsafe.Add(ref window, 2 * stride);
            ref float row3 = ref Unsafe.Add(ref window, 3 * stride);
            ref float row4 = ref Unsafe.Add(ref window, 4 * stride);
            ref float row5 = ref Unsafe.Add(ref window, 5 * stride);
            ref float row6 = ref Unsafe.Add(ref window, 6 * stride);
            ref float row7 = ref Unsafe.Add(ref window, 7 * stride);
            ref float row8 = ref Unsafe.Add(ref window, 8 * stride);
            Vector128<float> center = Vector128.LoadUnsafe(ref row4, 4);

            Vector128<float> sum0 = Sum(
                Vector128.LoadUnsafe(ref row4),
                Vector128.LoadUnsafe(ref row4, 2),
                center,
                Vector128.LoadUnsafe(ref row4, 6),
                Vector128.LoadUnsafe(ref row4, 8));

            Vector128<float> sum1 = Sum(
                Vector128.LoadUnsafe(ref row0, 4),
                Vector128.LoadUnsafe(ref row2, 4),
                center,
                Vector128.LoadUnsafe(ref row6, 4),
                Vector128.LoadUnsafe(ref row8, 4));

            Vector128<float> sum2 = Sum(
                Vector128.LoadUnsafe(ref row1, 1),
                Vector128.LoadUnsafe(ref row2, 2),
                center,
                Vector128.LoadUnsafe(ref row6, 6),
                Vector128.LoadUnsafe(ref row7, 7));

            Vector128<float> sum3 = Sum(
                Vector128.LoadUnsafe(ref row1, 7),
                Vector128.LoadUnsafe(ref row2, 6),
                center,
                Vector128.LoadUnsafe(ref row6, 2),
                Vector128.LoadUnsafe(ref row7, 1));

            Vector128<float> sum4 = Sum(
                Vector128.LoadUnsafe(ref row0, 5),
                Vector128.LoadUnsafe(ref row2, 5),
                center,
                Vector128.LoadUnsafe(ref row6, 3),
                Vector128.LoadUnsafe(ref row8, 3));

            Vector128<float> sum5 = Sum(
                Vector128.LoadUnsafe(ref row0, 3),
                Vector128.LoadUnsafe(ref row2, 3),
                center,
                Vector128.LoadUnsafe(ref row6, 5),
                Vector128.LoadUnsafe(ref row8, 5));

            Vector128<float> sum6 = Sum(
                Vector128.LoadUnsafe(ref row3),
                Vector128.LoadUnsafe(ref row3, 2),
                center,
                Vector128.LoadUnsafe(ref row5, 6),
                Vector128.LoadUnsafe(ref row5, 8));

            Vector128<float> sum7 = Sum(
                Vector128.LoadUnsafe(ref row5),
                Vector128.LoadUnsafe(ref row5, 2),
                center,
                Vector128.LoadUnsafe(ref row3, 6),
                Vector128.LoadUnsafe(ref row3, 8));

            Vector128<float> sum8 = Sum(
                Vector128.LoadUnsafe(ref row1, 2),
                Vector128.LoadUnsafe(ref row2, 3),
                center,
                Vector128.LoadUnsafe(ref row6, 5),
                Vector128.LoadUnsafe(ref row7, 6));

            Vector128<float> sum9 = Sum(
                Vector128.LoadUnsafe(ref row1, 6),
                Vector128.LoadUnsafe(ref row2, 5),
                center,
                Vector128.LoadUnsafe(ref row6, 3),
                Vector128.LoadUnsafe(ref row7, 2));

            Vector128<float> sum10 = Sum(
                Vector128.LoadUnsafe(ref row2, 1),
                Vector128.LoadUnsafe(ref row3, 2),
                center,
                Vector128.LoadUnsafe(ref row5, 6),
                Vector128.LoadUnsafe(ref row6, 7));

            Vector128<float> sum11 = Sum(
                Vector128.LoadUnsafe(ref row2, 7),
                Vector128.LoadUnsafe(ref row3, 6),
                center,
                Vector128.LoadUnsafe(ref row5, 2),
                Vector128.LoadUnsafe(ref row6, 1));

            Vector128<float> sum12 = Sum(
                Vector128.LoadUnsafe(ref row6),
                Vector128.LoadUnsafe(ref row5, 2),
                center,
                Vector128.LoadUnsafe(ref row3, 6),
                Vector128.LoadUnsafe(ref row2, 8));

            Vector128<float> sum13 = Sum(
                Vector128.LoadUnsafe(ref row2),
                Vector128.LoadUnsafe(ref row3, 2),
                center,
                Vector128.LoadUnsafe(ref row5, 6),
                Vector128.LoadUnsafe(ref row6, 8));

            Vector128<float> sum14 = Sum(
                Vector128.LoadUnsafe(ref row0, 2),
                Vector128.LoadUnsafe(ref row2, 3),
                center,
                Vector128.LoadUnsafe(ref row6, 5),
                Vector128.LoadUnsafe(ref row8, 6));

            Vector128<float> sum15 = Sum(
                Vector128.LoadUnsafe(ref row0, 6),
                Vector128.LoadUnsafe(ref row2, 5),
                center,
                Vector128.LoadUnsafe(ref row6, 3),
                Vector128.LoadUnsafe(ref row8, 2));

            Vector128<float> unit = sum0 * sum0;
            unit = Vector128.MultiplyAddEstimate(sum1, sum1, unit);
            unit = Vector128.MultiplyAddEstimate(sum2, sum2, unit);
            unit = Vector128.MultiplyAddEstimate(sum3, sum3, unit);
            unit = Vector128.MultiplyAddEstimate(sum4, sum4, unit);
            unit = Vector128.MultiplyAddEstimate(sum5, sum5, unit);
            unit = Vector128.MultiplyAddEstimate(sum6, sum6, unit);
            unit = Vector128.MultiplyAddEstimate(sum7, sum7, unit);
            unit = Vector128.MultiplyAddEstimate(sum8, sum8, unit);
            unit = Vector128.MultiplyAddEstimate(sum9, sum9, unit);
            unit = Vector128.MultiplyAddEstimate(sum10, sum10, unit);
            unit = Vector128.MultiplyAddEstimate(sum11, sum11, unit);
            unit = Vector128.MultiplyAddEstimate(sum12, sum12, unit);
            unit = Vector128.MultiplyAddEstimate(sum13, sum13, unit);
            unit = Vector128.MultiplyAddEstimate(sum14, sum14, unit);
            unit = Vector128.MultiplyAddEstimate(sum15, sum15, unit);
            return accumulator + unit;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<float> accumulator, ref float window, nuint stride)
        {
            ref float row0 = ref window;
            ref float row1 = ref Unsafe.Add(ref window, stride);
            ref float row2 = ref Unsafe.Add(ref window, 2 * stride);
            ref float row3 = ref Unsafe.Add(ref window, 3 * stride);
            ref float row4 = ref Unsafe.Add(ref window, 4 * stride);
            ref float row5 = ref Unsafe.Add(ref window, 5 * stride);
            ref float row6 = ref Unsafe.Add(ref window, 6 * stride);
            ref float row7 = ref Unsafe.Add(ref window, 7 * stride);
            ref float row8 = ref Unsafe.Add(ref window, 8 * stride);
            Vector256<float> center = Vector256.LoadUnsafe(ref row4, 4);

            Vector256<float> sum0 = Sum(
                Vector256.LoadUnsafe(ref row4),
                Vector256.LoadUnsafe(ref row4, 2),
                center,
                Vector256.LoadUnsafe(ref row4, 6),
                Vector256.LoadUnsafe(ref row4, 8));

            Vector256<float> sum1 = Sum(
                Vector256.LoadUnsafe(ref row0, 4),
                Vector256.LoadUnsafe(ref row2, 4),
                center,
                Vector256.LoadUnsafe(ref row6, 4),
                Vector256.LoadUnsafe(ref row8, 4));

            Vector256<float> sum2 = Sum(
                Vector256.LoadUnsafe(ref row1, 1),
                Vector256.LoadUnsafe(ref row2, 2),
                center,
                Vector256.LoadUnsafe(ref row6, 6),
                Vector256.LoadUnsafe(ref row7, 7));

            Vector256<float> sum3 = Sum(
                Vector256.LoadUnsafe(ref row1, 7),
                Vector256.LoadUnsafe(ref row2, 6),
                center,
                Vector256.LoadUnsafe(ref row6, 2),
                Vector256.LoadUnsafe(ref row7, 1));

            Vector256<float> sum4 = Sum(
                Vector256.LoadUnsafe(ref row0, 5),
                Vector256.LoadUnsafe(ref row2, 5),
                center,
                Vector256.LoadUnsafe(ref row6, 3),
                Vector256.LoadUnsafe(ref row8, 3));

            Vector256<float> sum5 = Sum(
                Vector256.LoadUnsafe(ref row0, 3),
                Vector256.LoadUnsafe(ref row2, 3),
                center,
                Vector256.LoadUnsafe(ref row6, 5),
                Vector256.LoadUnsafe(ref row8, 5));

            Vector256<float> sum6 = Sum(
                Vector256.LoadUnsafe(ref row3),
                Vector256.LoadUnsafe(ref row3, 2),
                center,
                Vector256.LoadUnsafe(ref row5, 6),
                Vector256.LoadUnsafe(ref row5, 8));

            Vector256<float> sum7 = Sum(
                Vector256.LoadUnsafe(ref row5),
                Vector256.LoadUnsafe(ref row5, 2),
                center,
                Vector256.LoadUnsafe(ref row3, 6),
                Vector256.LoadUnsafe(ref row3, 8));

            Vector256<float> sum8 = Sum(
                Vector256.LoadUnsafe(ref row1, 2),
                Vector256.LoadUnsafe(ref row2, 3),
                center,
                Vector256.LoadUnsafe(ref row6, 5),
                Vector256.LoadUnsafe(ref row7, 6));

            Vector256<float> sum9 = Sum(
                Vector256.LoadUnsafe(ref row1, 6),
                Vector256.LoadUnsafe(ref row2, 5),
                center,
                Vector256.LoadUnsafe(ref row6, 3),
                Vector256.LoadUnsafe(ref row7, 2));

            Vector256<float> sum10 = Sum(
                Vector256.LoadUnsafe(ref row2, 1),
                Vector256.LoadUnsafe(ref row3, 2),
                center,
                Vector256.LoadUnsafe(ref row5, 6),
                Vector256.LoadUnsafe(ref row6, 7));

            Vector256<float> sum11 = Sum(
                Vector256.LoadUnsafe(ref row2, 7),
                Vector256.LoadUnsafe(ref row3, 6),
                center,
                Vector256.LoadUnsafe(ref row5, 2),
                Vector256.LoadUnsafe(ref row6, 1));

            Vector256<float> sum12 = Sum(
                Vector256.LoadUnsafe(ref row6),
                Vector256.LoadUnsafe(ref row5, 2),
                center,
                Vector256.LoadUnsafe(ref row3, 6),
                Vector256.LoadUnsafe(ref row2, 8));

            Vector256<float> sum13 = Sum(
                Vector256.LoadUnsafe(ref row2),
                Vector256.LoadUnsafe(ref row3, 2),
                center,
                Vector256.LoadUnsafe(ref row5, 6),
                Vector256.LoadUnsafe(ref row6, 8));

            Vector256<float> sum14 = Sum(
                Vector256.LoadUnsafe(ref row0, 2),
                Vector256.LoadUnsafe(ref row2, 3),
                center,
                Vector256.LoadUnsafe(ref row6, 5),
                Vector256.LoadUnsafe(ref row8, 6));

            Vector256<float> sum15 = Sum(
                Vector256.LoadUnsafe(ref row0, 6),
                Vector256.LoadUnsafe(ref row2, 5),
                center,
                Vector256.LoadUnsafe(ref row6, 3),
                Vector256.LoadUnsafe(ref row8, 2));

            Vector256<float> unit = sum0 * sum0;
            unit = Vector256.MultiplyAddEstimate(sum1, sum1, unit);
            unit = Vector256.MultiplyAddEstimate(sum2, sum2, unit);
            unit = Vector256.MultiplyAddEstimate(sum3, sum3, unit);
            unit = Vector256.MultiplyAddEstimate(sum4, sum4, unit);
            unit = Vector256.MultiplyAddEstimate(sum5, sum5, unit);
            unit = Vector256.MultiplyAddEstimate(sum6, sum6, unit);
            unit = Vector256.MultiplyAddEstimate(sum7, sum7, unit);
            unit = Vector256.MultiplyAddEstimate(sum8, sum8, unit);
            unit = Vector256.MultiplyAddEstimate(sum9, sum9, unit);
            unit = Vector256.MultiplyAddEstimate(sum10, sum10, unit);
            unit = Vector256.MultiplyAddEstimate(sum11, sum11, unit);
            unit = Vector256.MultiplyAddEstimate(sum12, sum12, unit);
            unit = Vector256.MultiplyAddEstimate(sum13, sum13, unit);
            unit = Vector256.MultiplyAddEstimate(sum14, sum14, unit);
            unit = Vector256.MultiplyAddEstimate(sum15, sum15, unit);
            return accumulator + unit;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<float> accumulator, ref float window, nuint stride)
        {
            ref float row0 = ref window;
            ref float row1 = ref Unsafe.Add(ref window, stride);
            ref float row2 = ref Unsafe.Add(ref window, 2 * stride);
            ref float row3 = ref Unsafe.Add(ref window, 3 * stride);
            ref float row4 = ref Unsafe.Add(ref window, 4 * stride);
            ref float row5 = ref Unsafe.Add(ref window, 5 * stride);
            ref float row6 = ref Unsafe.Add(ref window, 6 * stride);
            ref float row7 = ref Unsafe.Add(ref window, 7 * stride);
            ref float row8 = ref Unsafe.Add(ref window, 8 * stride);
            Vector512<float> center = Vector512.LoadUnsafe(ref row4, 4);

            Vector512<float> sum0 = Sum(
                Vector512.LoadUnsafe(ref row4),
                Vector512.LoadUnsafe(ref row4, 2),
                center,
                Vector512.LoadUnsafe(ref row4, 6),
                Vector512.LoadUnsafe(ref row4, 8));

            Vector512<float> sum1 = Sum(
                Vector512.LoadUnsafe(ref row0, 4),
                Vector512.LoadUnsafe(ref row2, 4),
                center,
                Vector512.LoadUnsafe(ref row6, 4),
                Vector512.LoadUnsafe(ref row8, 4));

            Vector512<float> sum2 = Sum(
                Vector512.LoadUnsafe(ref row1, 1),
                Vector512.LoadUnsafe(ref row2, 2),
                center,
                Vector512.LoadUnsafe(ref row6, 6),
                Vector512.LoadUnsafe(ref row7, 7));

            Vector512<float> sum3 = Sum(
                Vector512.LoadUnsafe(ref row1, 7),
                Vector512.LoadUnsafe(ref row2, 6),
                center,
                Vector512.LoadUnsafe(ref row6, 2),
                Vector512.LoadUnsafe(ref row7, 1));

            Vector512<float> sum4 = Sum(
                Vector512.LoadUnsafe(ref row0, 5),
                Vector512.LoadUnsafe(ref row2, 5),
                center,
                Vector512.LoadUnsafe(ref row6, 3),
                Vector512.LoadUnsafe(ref row8, 3));

            Vector512<float> sum5 = Sum(
                Vector512.LoadUnsafe(ref row0, 3),
                Vector512.LoadUnsafe(ref row2, 3),
                center,
                Vector512.LoadUnsafe(ref row6, 5),
                Vector512.LoadUnsafe(ref row8, 5));

            Vector512<float> sum6 = Sum(
                Vector512.LoadUnsafe(ref row3),
                Vector512.LoadUnsafe(ref row3, 2),
                center,
                Vector512.LoadUnsafe(ref row5, 6),
                Vector512.LoadUnsafe(ref row5, 8));

            Vector512<float> sum7 = Sum(
                Vector512.LoadUnsafe(ref row5),
                Vector512.LoadUnsafe(ref row5, 2),
                center,
                Vector512.LoadUnsafe(ref row3, 6),
                Vector512.LoadUnsafe(ref row3, 8));

            Vector512<float> sum8 = Sum(
                Vector512.LoadUnsafe(ref row1, 2),
                Vector512.LoadUnsafe(ref row2, 3),
                center,
                Vector512.LoadUnsafe(ref row6, 5),
                Vector512.LoadUnsafe(ref row7, 6));

            Vector512<float> sum9 = Sum(
                Vector512.LoadUnsafe(ref row1, 6),
                Vector512.LoadUnsafe(ref row2, 5),
                center,
                Vector512.LoadUnsafe(ref row6, 3),
                Vector512.LoadUnsafe(ref row7, 2));

            Vector512<float> sum10 = Sum(
                Vector512.LoadUnsafe(ref row2, 1),
                Vector512.LoadUnsafe(ref row3, 2),
                center,
                Vector512.LoadUnsafe(ref row5, 6),
                Vector512.LoadUnsafe(ref row6, 7));

            Vector512<float> sum11 = Sum(
                Vector512.LoadUnsafe(ref row2, 7),
                Vector512.LoadUnsafe(ref row3, 6),
                center,
                Vector512.LoadUnsafe(ref row5, 2),
                Vector512.LoadUnsafe(ref row6, 1));

            Vector512<float> sum12 = Sum(
                Vector512.LoadUnsafe(ref row6),
                Vector512.LoadUnsafe(ref row5, 2),
                center,
                Vector512.LoadUnsafe(ref row3, 6),
                Vector512.LoadUnsafe(ref row2, 8));

            Vector512<float> sum13 = Sum(
                Vector512.LoadUnsafe(ref row2),
                Vector512.LoadUnsafe(ref row3, 2),
                center,
                Vector512.LoadUnsafe(ref row5, 6),
                Vector512.LoadUnsafe(ref row6, 8));

            Vector512<float> sum14 = Sum(
                Vector512.LoadUnsafe(ref row0, 2),
                Vector512.LoadUnsafe(ref row2, 3),
                center,
                Vector512.LoadUnsafe(ref row6, 5),
                Vector512.LoadUnsafe(ref row8, 6));

            Vector512<float> sum15 = Sum(
                Vector512.LoadUnsafe(ref row0, 6),
                Vector512.LoadUnsafe(ref row2, 5),
                center,
                Vector512.LoadUnsafe(ref row6, 3),
                Vector512.LoadUnsafe(ref row8, 2));

            Vector512<float> unit = sum0 * sum0;
            unit = Vector512.MultiplyAddEstimate(sum1, sum1, unit);
            unit = Vector512.MultiplyAddEstimate(sum2, sum2, unit);
            unit = Vector512.MultiplyAddEstimate(sum3, sum3, unit);
            unit = Vector512.MultiplyAddEstimate(sum4, sum4, unit);
            unit = Vector512.MultiplyAddEstimate(sum5, sum5, unit);
            unit = Vector512.MultiplyAddEstimate(sum6, sum6, unit);
            unit = Vector512.MultiplyAddEstimate(sum7, sum7, unit);
            unit = Vector512.MultiplyAddEstimate(sum8, sum8, unit);
            unit = Vector512.MultiplyAddEstimate(sum9, sum9, unit);
            unit = Vector512.MultiplyAddEstimate(sum10, sum10, unit);
            unit = Vector512.MultiplyAddEstimate(sum11, sum11, unit);
            unit = Vector512.MultiplyAddEstimate(sum12, sum12, unit);
            unit = Vector512.MultiplyAddEstimate(sum13, sum13, unit);
            unit = Vector512.MultiplyAddEstimate(sum14, sum14, unit);
            unit = Vector512.MultiplyAddEstimate(sum15, sum15, unit);
            return accumulator + unit;
        }
    }

    /// <summary>
    /// Applies the sixteen line filters that the ultra-high-frequency bands use.
    /// </summary>
    /// <remarks>
    /// Each line has seven or nine adjacent taps. Lines 13 to 16 repeat lines 8, 7, 6 and 5, so their sums are reused
    /// and only added again. The reference computes the same sums again, which gives the same values.
    /// </remarks>
    private readonly struct HighFrequencyMaltaOperator : IMaltaOperator
    {
        /// <inheritdoc/>
        public static double LineMultiplier => 0.39905817637D;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Invoke(float accumulator, ref float window, nuint stride)
        {
            ref float row0 = ref window;
            ref float row1 = ref Unsafe.Add(ref window, stride);
            ref float row2 = ref Unsafe.Add(ref window, 2 * stride);
            ref float row3 = ref Unsafe.Add(ref window, 3 * stride);
            ref float row4 = ref Unsafe.Add(ref window, 4 * stride);
            ref float row5 = ref Unsafe.Add(ref window, 5 * stride);
            ref float row6 = ref Unsafe.Add(ref window, 6 * stride);
            ref float row7 = ref Unsafe.Add(ref window, 7 * stride);
            ref float row8 = ref Unsafe.Add(ref window, 8 * stride);
            float center = Unsafe.Add(ref row4, (nuint)4);

            float sum0 = Sum(
                row4,
                Unsafe.Add(ref row4, (nuint)1),
                Unsafe.Add(ref row4, (nuint)2),
                Unsafe.Add(ref row4, (nuint)3),
                center,
                Unsafe.Add(ref row4, (nuint)5),
                Unsafe.Add(ref row4, (nuint)6),
                Unsafe.Add(ref row4, (nuint)7),
                Unsafe.Add(ref row4, (nuint)8));

            float sum1 = Sum(
                Unsafe.Add(ref row0, (nuint)4),
                Unsafe.Add(ref row1, (nuint)4),
                Unsafe.Add(ref row2, (nuint)4),
                Unsafe.Add(ref row3, (nuint)4),
                center,
                Unsafe.Add(ref row5, (nuint)4),
                Unsafe.Add(ref row6, (nuint)4),
                Unsafe.Add(ref row7, (nuint)4),
                Unsafe.Add(ref row8, (nuint)4));

            float sum2 = Sum(
                Unsafe.Add(ref row1, (nuint)1),
                Unsafe.Add(ref row2, (nuint)2),
                Unsafe.Add(ref row3, (nuint)3),
                center,
                Unsafe.Add(ref row5, (nuint)5),
                Unsafe.Add(ref row6, (nuint)6),
                Unsafe.Add(ref row7, (nuint)7));

            float sum3 = Sum(
                Unsafe.Add(ref row1, (nuint)7),
                Unsafe.Add(ref row2, (nuint)6),
                Unsafe.Add(ref row3, (nuint)5),
                center,
                Unsafe.Add(ref row5, (nuint)3),
                Unsafe.Add(ref row6, (nuint)2),
                Unsafe.Add(ref row7, (nuint)1));

            float sum4 = Sum(
                Unsafe.Add(ref row0, (nuint)5),
                Unsafe.Add(ref row1, (nuint)5),
                Unsafe.Add(ref row2, (nuint)5),
                Unsafe.Add(ref row3, (nuint)4),
                center,
                Unsafe.Add(ref row5, (nuint)4),
                Unsafe.Add(ref row6, (nuint)3),
                Unsafe.Add(ref row7, (nuint)3),
                Unsafe.Add(ref row8, (nuint)3));

            float sum5 = Sum(
                Unsafe.Add(ref row0, (nuint)3),
                Unsafe.Add(ref row1, (nuint)3),
                Unsafe.Add(ref row2, (nuint)3),
                Unsafe.Add(ref row3, (nuint)4),
                center,
                Unsafe.Add(ref row5, (nuint)4),
                Unsafe.Add(ref row6, (nuint)5),
                Unsafe.Add(ref row7, (nuint)5),
                Unsafe.Add(ref row8, (nuint)5));

            float sum6 = Sum(
                row3,
                Unsafe.Add(ref row3, (nuint)1),
                Unsafe.Add(ref row3, (nuint)2),
                Unsafe.Add(ref row4, (nuint)3),
                center,
                Unsafe.Add(ref row4, (nuint)5),
                Unsafe.Add(ref row5, (nuint)6),
                Unsafe.Add(ref row5, (nuint)7),
                Unsafe.Add(ref row5, (nuint)8));

            float sum7 = Sum(
                row5,
                Unsafe.Add(ref row5, (nuint)1),
                Unsafe.Add(ref row5, (nuint)2),
                Unsafe.Add(ref row4, (nuint)3),
                center,
                Unsafe.Add(ref row4, (nuint)5),
                Unsafe.Add(ref row3, (nuint)6),
                Unsafe.Add(ref row3, (nuint)7),
                Unsafe.Add(ref row3, (nuint)8));

            float sum8 = Sum(
                Unsafe.Add(ref row1, (nuint)2),
                Unsafe.Add(ref row2, (nuint)3),
                Unsafe.Add(ref row3, (nuint)3),
                center,
                Unsafe.Add(ref row5, (nuint)5),
                Unsafe.Add(ref row6, (nuint)5),
                Unsafe.Add(ref row7, (nuint)6));

            float sum9 = Sum(
                Unsafe.Add(ref row1, (nuint)6),
                Unsafe.Add(ref row2, (nuint)5),
                Unsafe.Add(ref row3, (nuint)5),
                center,
                Unsafe.Add(ref row5, (nuint)3),
                Unsafe.Add(ref row6, (nuint)3),
                Unsafe.Add(ref row7, (nuint)2));

            float sum10 = Sum(
                Unsafe.Add(ref row2, (nuint)1),
                Unsafe.Add(ref row3, (nuint)2),
                Unsafe.Add(ref row3, (nuint)3),
                center,
                Unsafe.Add(ref row5, (nuint)5),
                Unsafe.Add(ref row5, (nuint)6),
                Unsafe.Add(ref row6, (nuint)7));

            float sum11 = Sum(
                Unsafe.Add(ref row2, (nuint)7),
                Unsafe.Add(ref row3, (nuint)6),
                Unsafe.Add(ref row3, (nuint)5),
                center,
                Unsafe.Add(ref row5, (nuint)3),
                Unsafe.Add(ref row5, (nuint)2),
                Unsafe.Add(ref row6, (nuint)1));

            float unit = sum0 * sum0;
            unit = float.MultiplyAddEstimate(sum1, sum1, unit);
            unit = float.MultiplyAddEstimate(sum2, sum2, unit);
            unit = float.MultiplyAddEstimate(sum3, sum3, unit);
            unit = float.MultiplyAddEstimate(sum4, sum4, unit);
            unit = float.MultiplyAddEstimate(sum5, sum5, unit);
            unit = float.MultiplyAddEstimate(sum6, sum6, unit);
            unit = float.MultiplyAddEstimate(sum7, sum7, unit);
            unit = float.MultiplyAddEstimate(sum8, sum8, unit);
            unit = float.MultiplyAddEstimate(sum9, sum9, unit);
            unit = float.MultiplyAddEstimate(sum10, sum10, unit);
            unit = float.MultiplyAddEstimate(sum11, sum11, unit);
            unit = float.MultiplyAddEstimate(sum7, sum7, unit);
            unit = float.MultiplyAddEstimate(sum6, sum6, unit);
            unit = float.MultiplyAddEstimate(sum5, sum5, unit);
            unit = float.MultiplyAddEstimate(sum4, sum4, unit);
            return accumulator + unit;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<float> accumulator, ref float window, nuint stride)
        {
            ref float row0 = ref window;
            ref float row1 = ref Unsafe.Add(ref window, stride);
            ref float row2 = ref Unsafe.Add(ref window, 2 * stride);
            ref float row3 = ref Unsafe.Add(ref window, 3 * stride);
            ref float row4 = ref Unsafe.Add(ref window, 4 * stride);
            ref float row5 = ref Unsafe.Add(ref window, 5 * stride);
            ref float row6 = ref Unsafe.Add(ref window, 6 * stride);
            ref float row7 = ref Unsafe.Add(ref window, 7 * stride);
            ref float row8 = ref Unsafe.Add(ref window, 8 * stride);
            Vector128<float> center = Vector128.LoadUnsafe(ref row4, 4);

            Vector128<float> sum0 = Sum(
                Vector128.LoadUnsafe(ref row4),
                Vector128.LoadUnsafe(ref row4, 1),
                Vector128.LoadUnsafe(ref row4, 2),
                Vector128.LoadUnsafe(ref row4, 3),
                center,
                Vector128.LoadUnsafe(ref row4, 5),
                Vector128.LoadUnsafe(ref row4, 6),
                Vector128.LoadUnsafe(ref row4, 7),
                Vector128.LoadUnsafe(ref row4, 8));

            Vector128<float> sum1 = Sum(
                Vector128.LoadUnsafe(ref row0, 4),
                Vector128.LoadUnsafe(ref row1, 4),
                Vector128.LoadUnsafe(ref row2, 4),
                Vector128.LoadUnsafe(ref row3, 4),
                center,
                Vector128.LoadUnsafe(ref row5, 4),
                Vector128.LoadUnsafe(ref row6, 4),
                Vector128.LoadUnsafe(ref row7, 4),
                Vector128.LoadUnsafe(ref row8, 4));

            Vector128<float> sum2 = Sum(
                Vector128.LoadUnsafe(ref row1, 1),
                Vector128.LoadUnsafe(ref row2, 2),
                Vector128.LoadUnsafe(ref row3, 3),
                center,
                Vector128.LoadUnsafe(ref row5, 5),
                Vector128.LoadUnsafe(ref row6, 6),
                Vector128.LoadUnsafe(ref row7, 7));

            Vector128<float> sum3 = Sum(
                Vector128.LoadUnsafe(ref row1, 7),
                Vector128.LoadUnsafe(ref row2, 6),
                Vector128.LoadUnsafe(ref row3, 5),
                center,
                Vector128.LoadUnsafe(ref row5, 3),
                Vector128.LoadUnsafe(ref row6, 2),
                Vector128.LoadUnsafe(ref row7, 1));

            Vector128<float> sum4 = Sum(
                Vector128.LoadUnsafe(ref row0, 5),
                Vector128.LoadUnsafe(ref row1, 5),
                Vector128.LoadUnsafe(ref row2, 5),
                Vector128.LoadUnsafe(ref row3, 4),
                center,
                Vector128.LoadUnsafe(ref row5, 4),
                Vector128.LoadUnsafe(ref row6, 3),
                Vector128.LoadUnsafe(ref row7, 3),
                Vector128.LoadUnsafe(ref row8, 3));

            Vector128<float> sum5 = Sum(
                Vector128.LoadUnsafe(ref row0, 3),
                Vector128.LoadUnsafe(ref row1, 3),
                Vector128.LoadUnsafe(ref row2, 3),
                Vector128.LoadUnsafe(ref row3, 4),
                center,
                Vector128.LoadUnsafe(ref row5, 4),
                Vector128.LoadUnsafe(ref row6, 5),
                Vector128.LoadUnsafe(ref row7, 5),
                Vector128.LoadUnsafe(ref row8, 5));

            Vector128<float> sum6 = Sum(
                Vector128.LoadUnsafe(ref row3),
                Vector128.LoadUnsafe(ref row3, 1),
                Vector128.LoadUnsafe(ref row3, 2),
                Vector128.LoadUnsafe(ref row4, 3),
                center,
                Vector128.LoadUnsafe(ref row4, 5),
                Vector128.LoadUnsafe(ref row5, 6),
                Vector128.LoadUnsafe(ref row5, 7),
                Vector128.LoadUnsafe(ref row5, 8));

            Vector128<float> sum7 = Sum(
                Vector128.LoadUnsafe(ref row5),
                Vector128.LoadUnsafe(ref row5, 1),
                Vector128.LoadUnsafe(ref row5, 2),
                Vector128.LoadUnsafe(ref row4, 3),
                center,
                Vector128.LoadUnsafe(ref row4, 5),
                Vector128.LoadUnsafe(ref row3, 6),
                Vector128.LoadUnsafe(ref row3, 7),
                Vector128.LoadUnsafe(ref row3, 8));

            Vector128<float> sum8 = Sum(
                Vector128.LoadUnsafe(ref row1, 2),
                Vector128.LoadUnsafe(ref row2, 3),
                Vector128.LoadUnsafe(ref row3, 3),
                center,
                Vector128.LoadUnsafe(ref row5, 5),
                Vector128.LoadUnsafe(ref row6, 5),
                Vector128.LoadUnsafe(ref row7, 6));

            Vector128<float> sum9 = Sum(
                Vector128.LoadUnsafe(ref row1, 6),
                Vector128.LoadUnsafe(ref row2, 5),
                Vector128.LoadUnsafe(ref row3, 5),
                center,
                Vector128.LoadUnsafe(ref row5, 3),
                Vector128.LoadUnsafe(ref row6, 3),
                Vector128.LoadUnsafe(ref row7, 2));

            Vector128<float> sum10 = Sum(
                Vector128.LoadUnsafe(ref row2, 1),
                Vector128.LoadUnsafe(ref row3, 2),
                Vector128.LoadUnsafe(ref row3, 3),
                center,
                Vector128.LoadUnsafe(ref row5, 5),
                Vector128.LoadUnsafe(ref row5, 6),
                Vector128.LoadUnsafe(ref row6, 7));

            Vector128<float> sum11 = Sum(
                Vector128.LoadUnsafe(ref row2, 7),
                Vector128.LoadUnsafe(ref row3, 6),
                Vector128.LoadUnsafe(ref row3, 5),
                center,
                Vector128.LoadUnsafe(ref row5, 3),
                Vector128.LoadUnsafe(ref row5, 2),
                Vector128.LoadUnsafe(ref row6, 1));

            Vector128<float> unit = sum0 * sum0;
            unit = Vector128.MultiplyAddEstimate(sum1, sum1, unit);
            unit = Vector128.MultiplyAddEstimate(sum2, sum2, unit);
            unit = Vector128.MultiplyAddEstimate(sum3, sum3, unit);
            unit = Vector128.MultiplyAddEstimate(sum4, sum4, unit);
            unit = Vector128.MultiplyAddEstimate(sum5, sum5, unit);
            unit = Vector128.MultiplyAddEstimate(sum6, sum6, unit);
            unit = Vector128.MultiplyAddEstimate(sum7, sum7, unit);
            unit = Vector128.MultiplyAddEstimate(sum8, sum8, unit);
            unit = Vector128.MultiplyAddEstimate(sum9, sum9, unit);
            unit = Vector128.MultiplyAddEstimate(sum10, sum10, unit);
            unit = Vector128.MultiplyAddEstimate(sum11, sum11, unit);
            unit = Vector128.MultiplyAddEstimate(sum7, sum7, unit);
            unit = Vector128.MultiplyAddEstimate(sum6, sum6, unit);
            unit = Vector128.MultiplyAddEstimate(sum5, sum5, unit);
            unit = Vector128.MultiplyAddEstimate(sum4, sum4, unit);
            return accumulator + unit;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<float> accumulator, ref float window, nuint stride)
        {
            ref float row0 = ref window;
            ref float row1 = ref Unsafe.Add(ref window, stride);
            ref float row2 = ref Unsafe.Add(ref window, 2 * stride);
            ref float row3 = ref Unsafe.Add(ref window, 3 * stride);
            ref float row4 = ref Unsafe.Add(ref window, 4 * stride);
            ref float row5 = ref Unsafe.Add(ref window, 5 * stride);
            ref float row6 = ref Unsafe.Add(ref window, 6 * stride);
            ref float row7 = ref Unsafe.Add(ref window, 7 * stride);
            ref float row8 = ref Unsafe.Add(ref window, 8 * stride);
            Vector256<float> center = Vector256.LoadUnsafe(ref row4, 4);

            Vector256<float> sum0 = Sum(
                Vector256.LoadUnsafe(ref row4),
                Vector256.LoadUnsafe(ref row4, 1),
                Vector256.LoadUnsafe(ref row4, 2),
                Vector256.LoadUnsafe(ref row4, 3),
                center,
                Vector256.LoadUnsafe(ref row4, 5),
                Vector256.LoadUnsafe(ref row4, 6),
                Vector256.LoadUnsafe(ref row4, 7),
                Vector256.LoadUnsafe(ref row4, 8));

            Vector256<float> sum1 = Sum(
                Vector256.LoadUnsafe(ref row0, 4),
                Vector256.LoadUnsafe(ref row1, 4),
                Vector256.LoadUnsafe(ref row2, 4),
                Vector256.LoadUnsafe(ref row3, 4),
                center,
                Vector256.LoadUnsafe(ref row5, 4),
                Vector256.LoadUnsafe(ref row6, 4),
                Vector256.LoadUnsafe(ref row7, 4),
                Vector256.LoadUnsafe(ref row8, 4));

            Vector256<float> sum2 = Sum(
                Vector256.LoadUnsafe(ref row1, 1),
                Vector256.LoadUnsafe(ref row2, 2),
                Vector256.LoadUnsafe(ref row3, 3),
                center,
                Vector256.LoadUnsafe(ref row5, 5),
                Vector256.LoadUnsafe(ref row6, 6),
                Vector256.LoadUnsafe(ref row7, 7));

            Vector256<float> sum3 = Sum(
                Vector256.LoadUnsafe(ref row1, 7),
                Vector256.LoadUnsafe(ref row2, 6),
                Vector256.LoadUnsafe(ref row3, 5),
                center,
                Vector256.LoadUnsafe(ref row5, 3),
                Vector256.LoadUnsafe(ref row6, 2),
                Vector256.LoadUnsafe(ref row7, 1));

            Vector256<float> sum4 = Sum(
                Vector256.LoadUnsafe(ref row0, 5),
                Vector256.LoadUnsafe(ref row1, 5),
                Vector256.LoadUnsafe(ref row2, 5),
                Vector256.LoadUnsafe(ref row3, 4),
                center,
                Vector256.LoadUnsafe(ref row5, 4),
                Vector256.LoadUnsafe(ref row6, 3),
                Vector256.LoadUnsafe(ref row7, 3),
                Vector256.LoadUnsafe(ref row8, 3));

            Vector256<float> sum5 = Sum(
                Vector256.LoadUnsafe(ref row0, 3),
                Vector256.LoadUnsafe(ref row1, 3),
                Vector256.LoadUnsafe(ref row2, 3),
                Vector256.LoadUnsafe(ref row3, 4),
                center,
                Vector256.LoadUnsafe(ref row5, 4),
                Vector256.LoadUnsafe(ref row6, 5),
                Vector256.LoadUnsafe(ref row7, 5),
                Vector256.LoadUnsafe(ref row8, 5));

            Vector256<float> sum6 = Sum(
                Vector256.LoadUnsafe(ref row3),
                Vector256.LoadUnsafe(ref row3, 1),
                Vector256.LoadUnsafe(ref row3, 2),
                Vector256.LoadUnsafe(ref row4, 3),
                center,
                Vector256.LoadUnsafe(ref row4, 5),
                Vector256.LoadUnsafe(ref row5, 6),
                Vector256.LoadUnsafe(ref row5, 7),
                Vector256.LoadUnsafe(ref row5, 8));

            Vector256<float> sum7 = Sum(
                Vector256.LoadUnsafe(ref row5),
                Vector256.LoadUnsafe(ref row5, 1),
                Vector256.LoadUnsafe(ref row5, 2),
                Vector256.LoadUnsafe(ref row4, 3),
                center,
                Vector256.LoadUnsafe(ref row4, 5),
                Vector256.LoadUnsafe(ref row3, 6),
                Vector256.LoadUnsafe(ref row3, 7),
                Vector256.LoadUnsafe(ref row3, 8));

            Vector256<float> sum8 = Sum(
                Vector256.LoadUnsafe(ref row1, 2),
                Vector256.LoadUnsafe(ref row2, 3),
                Vector256.LoadUnsafe(ref row3, 3),
                center,
                Vector256.LoadUnsafe(ref row5, 5),
                Vector256.LoadUnsafe(ref row6, 5),
                Vector256.LoadUnsafe(ref row7, 6));

            Vector256<float> sum9 = Sum(
                Vector256.LoadUnsafe(ref row1, 6),
                Vector256.LoadUnsafe(ref row2, 5),
                Vector256.LoadUnsafe(ref row3, 5),
                center,
                Vector256.LoadUnsafe(ref row5, 3),
                Vector256.LoadUnsafe(ref row6, 3),
                Vector256.LoadUnsafe(ref row7, 2));

            Vector256<float> sum10 = Sum(
                Vector256.LoadUnsafe(ref row2, 1),
                Vector256.LoadUnsafe(ref row3, 2),
                Vector256.LoadUnsafe(ref row3, 3),
                center,
                Vector256.LoadUnsafe(ref row5, 5),
                Vector256.LoadUnsafe(ref row5, 6),
                Vector256.LoadUnsafe(ref row6, 7));

            Vector256<float> sum11 = Sum(
                Vector256.LoadUnsafe(ref row2, 7),
                Vector256.LoadUnsafe(ref row3, 6),
                Vector256.LoadUnsafe(ref row3, 5),
                center,
                Vector256.LoadUnsafe(ref row5, 3),
                Vector256.LoadUnsafe(ref row5, 2),
                Vector256.LoadUnsafe(ref row6, 1));

            Vector256<float> unit = sum0 * sum0;
            unit = Vector256.MultiplyAddEstimate(sum1, sum1, unit);
            unit = Vector256.MultiplyAddEstimate(sum2, sum2, unit);
            unit = Vector256.MultiplyAddEstimate(sum3, sum3, unit);
            unit = Vector256.MultiplyAddEstimate(sum4, sum4, unit);
            unit = Vector256.MultiplyAddEstimate(sum5, sum5, unit);
            unit = Vector256.MultiplyAddEstimate(sum6, sum6, unit);
            unit = Vector256.MultiplyAddEstimate(sum7, sum7, unit);
            unit = Vector256.MultiplyAddEstimate(sum8, sum8, unit);
            unit = Vector256.MultiplyAddEstimate(sum9, sum9, unit);
            unit = Vector256.MultiplyAddEstimate(sum10, sum10, unit);
            unit = Vector256.MultiplyAddEstimate(sum11, sum11, unit);
            unit = Vector256.MultiplyAddEstimate(sum7, sum7, unit);
            unit = Vector256.MultiplyAddEstimate(sum6, sum6, unit);
            unit = Vector256.MultiplyAddEstimate(sum5, sum5, unit);
            unit = Vector256.MultiplyAddEstimate(sum4, sum4, unit);
            return accumulator + unit;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<float> accumulator, ref float window, nuint stride)
        {
            ref float row0 = ref window;
            ref float row1 = ref Unsafe.Add(ref window, stride);
            ref float row2 = ref Unsafe.Add(ref window, 2 * stride);
            ref float row3 = ref Unsafe.Add(ref window, 3 * stride);
            ref float row4 = ref Unsafe.Add(ref window, 4 * stride);
            ref float row5 = ref Unsafe.Add(ref window, 5 * stride);
            ref float row6 = ref Unsafe.Add(ref window, 6 * stride);
            ref float row7 = ref Unsafe.Add(ref window, 7 * stride);
            ref float row8 = ref Unsafe.Add(ref window, 8 * stride);
            Vector512<float> center = Vector512.LoadUnsafe(ref row4, 4);

            Vector512<float> sum0 = Sum(
                Vector512.LoadUnsafe(ref row4),
                Vector512.LoadUnsafe(ref row4, 1),
                Vector512.LoadUnsafe(ref row4, 2),
                Vector512.LoadUnsafe(ref row4, 3),
                center,
                Vector512.LoadUnsafe(ref row4, 5),
                Vector512.LoadUnsafe(ref row4, 6),
                Vector512.LoadUnsafe(ref row4, 7),
                Vector512.LoadUnsafe(ref row4, 8));

            Vector512<float> sum1 = Sum(
                Vector512.LoadUnsafe(ref row0, 4),
                Vector512.LoadUnsafe(ref row1, 4),
                Vector512.LoadUnsafe(ref row2, 4),
                Vector512.LoadUnsafe(ref row3, 4),
                center,
                Vector512.LoadUnsafe(ref row5, 4),
                Vector512.LoadUnsafe(ref row6, 4),
                Vector512.LoadUnsafe(ref row7, 4),
                Vector512.LoadUnsafe(ref row8, 4));

            Vector512<float> sum2 = Sum(
                Vector512.LoadUnsafe(ref row1, 1),
                Vector512.LoadUnsafe(ref row2, 2),
                Vector512.LoadUnsafe(ref row3, 3),
                center,
                Vector512.LoadUnsafe(ref row5, 5),
                Vector512.LoadUnsafe(ref row6, 6),
                Vector512.LoadUnsafe(ref row7, 7));

            Vector512<float> sum3 = Sum(
                Vector512.LoadUnsafe(ref row1, 7),
                Vector512.LoadUnsafe(ref row2, 6),
                Vector512.LoadUnsafe(ref row3, 5),
                center,
                Vector512.LoadUnsafe(ref row5, 3),
                Vector512.LoadUnsafe(ref row6, 2),
                Vector512.LoadUnsafe(ref row7, 1));

            Vector512<float> sum4 = Sum(
                Vector512.LoadUnsafe(ref row0, 5),
                Vector512.LoadUnsafe(ref row1, 5),
                Vector512.LoadUnsafe(ref row2, 5),
                Vector512.LoadUnsafe(ref row3, 4),
                center,
                Vector512.LoadUnsafe(ref row5, 4),
                Vector512.LoadUnsafe(ref row6, 3),
                Vector512.LoadUnsafe(ref row7, 3),
                Vector512.LoadUnsafe(ref row8, 3));

            Vector512<float> sum5 = Sum(
                Vector512.LoadUnsafe(ref row0, 3),
                Vector512.LoadUnsafe(ref row1, 3),
                Vector512.LoadUnsafe(ref row2, 3),
                Vector512.LoadUnsafe(ref row3, 4),
                center,
                Vector512.LoadUnsafe(ref row5, 4),
                Vector512.LoadUnsafe(ref row6, 5),
                Vector512.LoadUnsafe(ref row7, 5),
                Vector512.LoadUnsafe(ref row8, 5));

            Vector512<float> sum6 = Sum(
                Vector512.LoadUnsafe(ref row3),
                Vector512.LoadUnsafe(ref row3, 1),
                Vector512.LoadUnsafe(ref row3, 2),
                Vector512.LoadUnsafe(ref row4, 3),
                center,
                Vector512.LoadUnsafe(ref row4, 5),
                Vector512.LoadUnsafe(ref row5, 6),
                Vector512.LoadUnsafe(ref row5, 7),
                Vector512.LoadUnsafe(ref row5, 8));

            Vector512<float> sum7 = Sum(
                Vector512.LoadUnsafe(ref row5),
                Vector512.LoadUnsafe(ref row5, 1),
                Vector512.LoadUnsafe(ref row5, 2),
                Vector512.LoadUnsafe(ref row4, 3),
                center,
                Vector512.LoadUnsafe(ref row4, 5),
                Vector512.LoadUnsafe(ref row3, 6),
                Vector512.LoadUnsafe(ref row3, 7),
                Vector512.LoadUnsafe(ref row3, 8));

            Vector512<float> sum8 = Sum(
                Vector512.LoadUnsafe(ref row1, 2),
                Vector512.LoadUnsafe(ref row2, 3),
                Vector512.LoadUnsafe(ref row3, 3),
                center,
                Vector512.LoadUnsafe(ref row5, 5),
                Vector512.LoadUnsafe(ref row6, 5),
                Vector512.LoadUnsafe(ref row7, 6));

            Vector512<float> sum9 = Sum(
                Vector512.LoadUnsafe(ref row1, 6),
                Vector512.LoadUnsafe(ref row2, 5),
                Vector512.LoadUnsafe(ref row3, 5),
                center,
                Vector512.LoadUnsafe(ref row5, 3),
                Vector512.LoadUnsafe(ref row6, 3),
                Vector512.LoadUnsafe(ref row7, 2));

            Vector512<float> sum10 = Sum(
                Vector512.LoadUnsafe(ref row2, 1),
                Vector512.LoadUnsafe(ref row3, 2),
                Vector512.LoadUnsafe(ref row3, 3),
                center,
                Vector512.LoadUnsafe(ref row5, 5),
                Vector512.LoadUnsafe(ref row5, 6),
                Vector512.LoadUnsafe(ref row6, 7));

            Vector512<float> sum11 = Sum(
                Vector512.LoadUnsafe(ref row2, 7),
                Vector512.LoadUnsafe(ref row3, 6),
                Vector512.LoadUnsafe(ref row3, 5),
                center,
                Vector512.LoadUnsafe(ref row5, 3),
                Vector512.LoadUnsafe(ref row5, 2),
                Vector512.LoadUnsafe(ref row6, 1));

            Vector512<float> unit = sum0 * sum0;
            unit = Vector512.MultiplyAddEstimate(sum1, sum1, unit);
            unit = Vector512.MultiplyAddEstimate(sum2, sum2, unit);
            unit = Vector512.MultiplyAddEstimate(sum3, sum3, unit);
            unit = Vector512.MultiplyAddEstimate(sum4, sum4, unit);
            unit = Vector512.MultiplyAddEstimate(sum5, sum5, unit);
            unit = Vector512.MultiplyAddEstimate(sum6, sum6, unit);
            unit = Vector512.MultiplyAddEstimate(sum7, sum7, unit);
            unit = Vector512.MultiplyAddEstimate(sum8, sum8, unit);
            unit = Vector512.MultiplyAddEstimate(sum9, sum9, unit);
            unit = Vector512.MultiplyAddEstimate(sum10, sum10, unit);
            unit = Vector512.MultiplyAddEstimate(sum11, sum11, unit);
            unit = Vector512.MultiplyAddEstimate(sum7, sum7, unit);
            unit = Vector512.MultiplyAddEstimate(sum6, sum6, unit);
            unit = Vector512.MultiplyAddEstimate(sum5, sum5, unit);
            unit = Vector512.MultiplyAddEstimate(sum4, sum4, unit);
            return accumulator + unit;
        }
    }
}
