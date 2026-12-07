// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Butteraugli;

/// <content>
/// Computes the squared band differences, the visual masking and the final difference map.
/// </content>
internal sealed partial class JxlButteraugliComparator
{
    /// <summary>
    /// The scale of both weights of the asymmetric high-frequency difference.
    /// </summary>
    private const double AsymmetricWeightScale = 0.8D;

    /// <summary>
    /// The lower limit of the half-open objective, relative to the reference magnitude.
    /// </summary>
    private const float AsymmetricTooSmall = 0.4F;

    /// <summary>
    /// The weight of the X band in the masking input.
    /// </summary>
    private const float MaskingWeightX = 2.5F;

    /// <summary>
    /// The weight of the Y bands in the masking input.
    /// </summary>
    private const float MaskingWeightY = 0.4F;

    /// <summary>
    /// The multiplier of the masking input before the square root.
    /// </summary>
    private const float MaskMultiplier = 6.19424080439F;

    /// <summary>
    /// The bias of the masking input before the square root. It makes the square root behave more linearly.
    /// </summary>
    private const float MaskBias = 12.61050594197F;

    /// <summary>
    /// The multiplier of the squared difference of the blurred masks.
    /// </summary>
    private const float MaskToErrorMultiplier = 10F;

    /// <summary>
    /// The distance in pixels between the center and the neighbors of the fuzzy erosion.
    /// </summary>
    private const int ErosionStep = 3;

    /// <summary>
    /// The weight of the smallest value of the fuzzy erosion.
    /// </summary>
    private const float ErosionWeight0 = 0.45F;

    /// <summary>
    /// The weight of the second smallest value of the fuzzy erosion.
    /// </summary>
    private const float ErosionWeight1 = 0.3F;

    /// <summary>
    /// The weight of the third smallest value of the fuzzy erosion.
    /// </summary>
    private const float ErosionWeight2 = 0.25F;

    /// <summary>
    /// The global scale of the mask values. It maps the good quality threshold to one, with the intensity target normalization of
    /// 80 nits on a 255 scale. The division is in double precision.
    /// </summary>
    private const float GlobalScale = (float)(1D / (17.83F * 0.79079917404F));

    /// <summary>
    /// The offset of the AC mask function.
    /// </summary>
    private const double MaskOffset = 0.829591754942D;

    /// <summary>
    /// The scale of the AC mask function.
    /// </summary>
    private const double MaskScaler = 0.451936922203D;

    /// <summary>
    /// The multiplier of the AC mask function.
    /// </summary>
    private const double MaskNumerator = 2.5485944793D;

    /// <summary>
    /// The offset of the DC mask function.
    /// </summary>
    private const double MaskDcOffset = 0.20025578522D;

    /// <summary>
    /// The scale of the DC mask function.
    /// </summary>
    private const double MaskDcScaler = 3.87449418804D;

    /// <summary>
    /// The multiplier of the DC mask function.
    /// </summary>
    private const double MaskDcNumerator = 0.505054525019D;

    /// <summary>
    /// The square root of the masking bias. The masking input subtracts it, so a zero input stays zero.
    /// </summary>
    private static readonly float MaskBiasRoot = MathF.Sqrt(MaskMultiplier * MaskBias);

    /// <summary>
    /// Replaces each value with a weighted mean of the three smallest values among the value, twice the value, and the eight
    /// neighbors at a distance of <see cref="ErosionStep"/> pixels. Neighbors outside the image are not used.
    /// </summary>
    /// <remarks>
    /// The source is a blurred masking input, so every value is zero or more. The start set (value, twice the value, twice the value)
    /// is then sorted, and the three smallest values do not depend on the order in which the neighbors are inserted.
    /// </remarks>
    /// <param name="source">The blurred masking input of the reference image.</param>
    /// <param name="destination">The eroded mask.</param>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    private static void FuzzyErosion(ReadOnlySpan<float> source, Span<float> destination, int width, int height)
    {
        ref float sourceValue = ref MemoryMarshal.GetReference(source);
        ref float destinationValue = ref MemoryMarshal.GetReference(destination);
        nuint stride = (nuint)width;
        int end = width - ErosionStep;

        for (int y = 0; y < height; y++)
        {
            if (y < ErosionStep || y >= height - ErosionStep)
            {
                for (int x = 0; x < width; x++)
                {
                    destination[(y * width) + x] = ErodeBorderPixel(source, width, height, x, y);
                }

                continue;
            }

            ref float sourceRow = ref Unsafe.Add(ref sourceValue, (nuint)y * stride);
            ref float destinationRow = ref Unsafe.Add(ref destinationValue, (nuint)y * stride);
            int x0 = ErosionStep;

            // All eight neighbors of the interior pixels are inside the image. Each lane handles one pixel with the scalar rule.
            // Smaller widths continue from the first column that a wider width did not process.
            if (Vector512.IsHardwareAccelerated)
            {
                for (; x0 + Vector512<float>.Count <= end; x0 += Vector512<float>.Count)
                {
                    ref float pixel = ref Unsafe.Add(ref sourceRow, (nuint)x0);
                    Erode(Vector512.LoadUnsafe(ref pixel), ref pixel, stride).StoreUnsafe(ref destinationRow, (nuint)x0);
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                for (; x0 + Vector256<float>.Count <= end; x0 += Vector256<float>.Count)
                {
                    ref float pixel = ref Unsafe.Add(ref sourceRow, (nuint)x0);
                    Erode(Vector256.LoadUnsafe(ref pixel), ref pixel, stride).StoreUnsafe(ref destinationRow, (nuint)x0);
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                for (; x0 + Vector128<float>.Count <= end; x0 += Vector128<float>.Count)
                {
                    ref float pixel = ref Unsafe.Add(ref sourceRow, (nuint)x0);
                    Erode(Vector128.LoadUnsafe(ref pixel), ref pixel, stride).StoreUnsafe(ref destinationRow, (nuint)x0);
                }
            }

            for (; x0 < end; x0++)
            {
                ref float pixel = ref Unsafe.Add(ref sourceRow, (nuint)x0);
                Unsafe.Add(ref destinationRow, (nuint)x0) = Erode(pixel, ref pixel, stride);
            }

            // The first and last three columns have neighbors outside the image.
            for (int x = 0; x < ErosionStep; x++)
            {
                destination[(y * width) + x] = ErodeBorderPixel(source, width, height, x, y);
                destination[(y * width) + end + x] = ErodeBorderPixel(source, width, height, end + x, y);
            }
        }
    }

    /// <summary>
    /// Erodes one pixel that can have neighbors outside the image.
    /// </summary>
    /// <param name="source">The blurred masking input.</param>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="x">The column of the pixel.</param>
    /// <param name="y">The row of the pixel.</param>
    /// <returns>The eroded value.</returns>
    private static float ErodeBorderPixel(ReadOnlySpan<float> source, int width, int height, int x, int y)
    {
        int index = (y * width) + x;
        int step = ErosionStep * width;
        bool hasAbove = y >= ErosionStep;
        bool hasBelow = y < height - ErosionStep;
        float minimum0 = source[index];
        float minimum1 = 2 * minimum0;
        float minimum2 = minimum1;

        // The neighbor order is the reference order.
        if (x >= ErosionStep)
        {
            StoreMinimum3(source[index - ErosionStep], ref minimum0, ref minimum1, ref minimum2);
            if (hasAbove)
            {
                StoreMinimum3(source[index - step - ErosionStep], ref minimum0, ref minimum1, ref minimum2);
            }

            if (hasBelow)
            {
                StoreMinimum3(source[index + step - ErosionStep], ref minimum0, ref minimum1, ref minimum2);
            }
        }

        if (x < width - ErosionStep)
        {
            StoreMinimum3(source[index + ErosionStep], ref minimum0, ref minimum1, ref minimum2);
            if (hasAbove)
            {
                StoreMinimum3(source[index - step + ErosionStep], ref minimum0, ref minimum1, ref minimum2);
            }

            if (hasBelow)
            {
                StoreMinimum3(source[index + step + ErosionStep], ref minimum0, ref minimum1, ref minimum2);
            }
        }

        if (hasAbove)
        {
            StoreMinimum3(source[index - step], ref minimum0, ref minimum1, ref minimum2);
        }

        if (hasBelow)
        {
            StoreMinimum3(source[index + step], ref minimum0, ref minimum1, ref minimum2);
        }

        return ((ErosionWeight0 * minimum0) + (ErosionWeight1 * minimum1)) + (ErosionWeight2 * minimum2);
    }

    /// <summary>
    /// Inserts a value into the sorted three smallest values when it is smaller than the largest of them.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="minimum0">The smallest value.</param>
    /// <param name="minimum1">The second smallest value.</param>
    /// <param name="minimum2">The third smallest value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreMinimum3(float value, ref float minimum0, ref float minimum1, ref float minimum2)
    {
        if (value >= minimum2)
        {
            return;
        }

        if (value < minimum0)
        {
            minimum2 = minimum1;
            minimum1 = minimum0;
            minimum0 = value;
        }
        else if (value < minimum1)
        {
            minimum2 = minimum1;
            minimum1 = value;
        }
        else
        {
            minimum2 = value;
        }
    }

    /// <summary>
    /// Erodes one interior pixel. All eight neighbors are inside the image.
    /// </summary>
    /// <param name="center">The value of the pixel.</param>
    /// <param name="pixel">The pixel in the source plane.</param>
    /// <param name="stride">The distance between rows.</param>
    /// <returns>The eroded value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Erode(float center, ref float pixel, nuint stride)
    {
        ref float above = ref Unsafe.Subtract(ref pixel, ErosionStep * stride);
        ref float below = ref Unsafe.Add(ref pixel, ErosionStep * stride);
        float minimum0 = center;
        float minimum1 = 2 * center;
        float minimum2 = minimum1;
        StoreMinimum3(Unsafe.Subtract(ref pixel, (nuint)ErosionStep), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Unsafe.Subtract(ref above, (nuint)ErosionStep), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Unsafe.Subtract(ref below, (nuint)ErosionStep), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Unsafe.Add(ref pixel, (nuint)ErosionStep), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Unsafe.Add(ref above, (nuint)ErosionStep), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Unsafe.Add(ref below, (nuint)ErosionStep), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(above, ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(below, ref minimum0, ref minimum1, ref minimum2);
        return ((ErosionWeight0 * minimum0) + (ErosionWeight1 * minimum1)) + (ErosionWeight2 * minimum2);
    }

    /// <summary>
    /// Erodes consecutive interior pixels. Each lane uses the scalar rule.
    /// </summary>
    /// <remarks>
    /// The minimum and maximum network inserts one value into the sorted three smallest values of each lane: the new smallest value
    /// is the minimum of the old one and the value, and the larger of the two moves on to the next position. This gives the same
    /// three values as the branches of the scalar insertion, also for equal values.
    /// </remarks>
    /// <param name="center">The values of the pixels.</param>
    /// <param name="pixel">The first pixel in the source plane.</param>
    /// <param name="stride">The distance between rows.</param>
    /// <returns>The eroded values.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Erode(Vector128<float> center, ref float pixel, nuint stride)
    {
        ref float above = ref Unsafe.Subtract(ref pixel, ErosionStep * stride);
        ref float below = ref Unsafe.Add(ref pixel, ErosionStep * stride);
        Vector128<float> minimum0 = center;
        Vector128<float> minimum1 = center + center;
        Vector128<float> minimum2 = minimum1;
        StoreMinimum3(Vector128.LoadUnsafe(ref Unsafe.Subtract(ref pixel, (nuint)ErosionStep)), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Vector128.LoadUnsafe(ref Unsafe.Subtract(ref above, (nuint)ErosionStep)), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Vector128.LoadUnsafe(ref Unsafe.Subtract(ref below, (nuint)ErosionStep)), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Vector128.LoadUnsafe(ref pixel, ErosionStep), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Vector128.LoadUnsafe(ref above, ErosionStep), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Vector128.LoadUnsafe(ref below, ErosionStep), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Vector128.LoadUnsafe(ref above), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Vector128.LoadUnsafe(ref below), ref minimum0, ref minimum1, ref minimum2);
        Vector128<float> weighted = (Vector128.Create(ErosionWeight0) * minimum0) + (Vector128.Create(ErosionWeight1) * minimum1);
        return weighted + (Vector128.Create(ErosionWeight2) * minimum2);
    }

    /// <inheritdoc cref="Erode(Vector128{float}, ref float, nuint)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Erode(Vector256<float> center, ref float pixel, nuint stride)
    {
        ref float above = ref Unsafe.Subtract(ref pixel, ErosionStep * stride);
        ref float below = ref Unsafe.Add(ref pixel, ErosionStep * stride);
        Vector256<float> minimum0 = center;
        Vector256<float> minimum1 = center + center;
        Vector256<float> minimum2 = minimum1;
        StoreMinimum3(Vector256.LoadUnsafe(ref Unsafe.Subtract(ref pixel, (nuint)ErosionStep)), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Vector256.LoadUnsafe(ref Unsafe.Subtract(ref above, (nuint)ErosionStep)), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Vector256.LoadUnsafe(ref Unsafe.Subtract(ref below, (nuint)ErosionStep)), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Vector256.LoadUnsafe(ref pixel, ErosionStep), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Vector256.LoadUnsafe(ref above, ErosionStep), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Vector256.LoadUnsafe(ref below, ErosionStep), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Vector256.LoadUnsafe(ref above), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Vector256.LoadUnsafe(ref below), ref minimum0, ref minimum1, ref minimum2);
        Vector256<float> weighted = (Vector256.Create(ErosionWeight0) * minimum0) + (Vector256.Create(ErosionWeight1) * minimum1);
        return weighted + (Vector256.Create(ErosionWeight2) * minimum2);
    }

    /// <inheritdoc cref="Erode(Vector128{float}, ref float, nuint)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> Erode(Vector512<float> center, ref float pixel, nuint stride)
    {
        ref float above = ref Unsafe.Subtract(ref pixel, ErosionStep * stride);
        ref float below = ref Unsafe.Add(ref pixel, ErosionStep * stride);
        Vector512<float> minimum0 = center;
        Vector512<float> minimum1 = center + center;
        Vector512<float> minimum2 = minimum1;
        StoreMinimum3(Vector512.LoadUnsafe(ref Unsafe.Subtract(ref pixel, (nuint)ErosionStep)), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Vector512.LoadUnsafe(ref Unsafe.Subtract(ref above, (nuint)ErosionStep)), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Vector512.LoadUnsafe(ref Unsafe.Subtract(ref below, (nuint)ErosionStep)), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Vector512.LoadUnsafe(ref pixel, ErosionStep), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Vector512.LoadUnsafe(ref above, ErosionStep), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Vector512.LoadUnsafe(ref below, ErosionStep), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Vector512.LoadUnsafe(ref above), ref minimum0, ref minimum1, ref minimum2);
        StoreMinimum3(Vector512.LoadUnsafe(ref below), ref minimum0, ref minimum1, ref minimum2);
        Vector512<float> weighted = (Vector512.Create(ErosionWeight0) * minimum0) + (Vector512.Create(ErosionWeight1) * minimum1);
        return weighted + (Vector512.Create(ErosionWeight2) * minimum2);
    }

    /// <summary>
    /// Inserts the values of each lane into the sorted three smallest values of the lane.
    /// </summary>
    /// <param name="value">The values.</param>
    /// <param name="minimum0">The smallest values.</param>
    /// <param name="minimum1">The second smallest values.</param>
    /// <param name="minimum2">The third smallest values.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreMinimum3(Vector128<float> value, ref Vector128<float> minimum0, ref Vector128<float> minimum1, ref Vector128<float> minimum2)
    {
        Vector128<float> larger0 = Vector128.Max(minimum0, value);
        minimum0 = Vector128.Min(minimum0, value);
        Vector128<float> larger1 = Vector128.Max(minimum1, larger0);
        minimum1 = Vector128.Min(minimum1, larger0);
        minimum2 = Vector128.Min(minimum2, larger1);
    }

    /// <inheritdoc cref="StoreMinimum3(Vector128{float}, ref Vector128{float}, ref Vector128{float}, ref Vector128{float})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreMinimum3(Vector256<float> value, ref Vector256<float> minimum0, ref Vector256<float> minimum1, ref Vector256<float> minimum2)
    {
        Vector256<float> larger0 = Vector256.Max(minimum0, value);
        minimum0 = Vector256.Min(minimum0, value);
        Vector256<float> larger1 = Vector256.Max(minimum1, larger0);
        minimum1 = Vector256.Min(minimum1, larger0);
        minimum2 = Vector256.Min(minimum2, larger1);
    }

    /// <inheritdoc cref="StoreMinimum3(Vector128{float}, ref Vector128{float}, ref Vector128{float}, ref Vector128{float})"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreMinimum3(Vector512<float> value, ref Vector512<float> minimum0, ref Vector512<float> minimum1, ref Vector512<float> minimum2)
    {
        Vector512<float> larger0 = Vector512.Max(minimum0, value);
        minimum0 = Vector512.Min(minimum0, value);
        Vector512<float> larger1 = Vector512.Max(minimum1, larger0);
        minimum1 = Vector512.Min(minimum1, larger0);
        minimum2 = Vector512.Min(minimum2, larger1);
    }

    /// <summary>
    /// Combines the masks and the DC and AC differences into the difference map.
    /// </summary>
    /// <param name="mask">The eroded mask.</param>
    /// <param name="dcX">The DC difference of X.</param>
    /// <param name="dcY">The DC difference of Y.</param>
    /// <param name="dcB">The DC difference of B.</param>
    /// <param name="acX">The AC difference of X.</param>
    /// <param name="acY">The AC difference of Y.</param>
    /// <param name="acB">The AC difference of B.</param>
    /// <param name="xMultiplier">The multiplier of the X differences.</param>
    /// <param name="diffmap">The difference map. Every value is written.</param>
    private static void CombineChannels(
        ReadOnlySpan<float> mask,
        ReadOnlySpan<float> dcX,
        ReadOnlySpan<float> dcY,
        ReadOnlySpan<float> dcB,
        ReadOnlySpan<float> acX,
        ReadOnlySpan<float> acY,
        ReadOnlySpan<float> acB,
        float xMultiplier,
        Buffer2D<float> diffmap)
    {
        int width = diffmap.Width;
        for (int y = 0; y < diffmap.Height; y++)
        {
            int start = y * width;
            ref float maskValue = ref Unsafe.Add(ref MemoryMarshal.GetReference(mask), (nuint)start);
            ref float dcValueX = ref Unsafe.Add(ref MemoryMarshal.GetReference(dcX), (nuint)start);
            ref float dcValueY = ref Unsafe.Add(ref MemoryMarshal.GetReference(dcY), (nuint)start);
            ref float dcValueB = ref Unsafe.Add(ref MemoryMarshal.GetReference(dcB), (nuint)start);
            ref float acValueX = ref Unsafe.Add(ref MemoryMarshal.GetReference(acX), (nuint)start);
            ref float acValueY = ref Unsafe.Add(ref MemoryMarshal.GetReference(acY), (nuint)start);
            ref float acValueB = ref Unsafe.Add(ref MemoryMarshal.GetReference(acB), (nuint)start);
            ref float output = ref MemoryMarshal.GetReference(diffmap.DangerousGetRowSpan(y));
            int x = 0;

            // Each lane combines one pixel with the scalar formula. Smaller widths continue from the first column that a wider
            // width did not process, and the scalar loop handles the rest.
            if (Vector512.IsHardwareAccelerated)
            {
                for (; x + Vector512<float>.Count <= width; x += Vector512<float>.Count)
                {
                    nuint i = (nuint)x;
                    Vector512<float> value = Combine(
                        Vector512.LoadUnsafe(ref maskValue, i),
                        Vector512.LoadUnsafe(ref dcValueX, i),
                        Vector512.LoadUnsafe(ref dcValueY, i),
                        Vector512.LoadUnsafe(ref dcValueB, i),
                        Vector512.LoadUnsafe(ref acValueX, i),
                        Vector512.LoadUnsafe(ref acValueY, i),
                        Vector512.LoadUnsafe(ref acValueB, i),
                        xMultiplier);

                    value.StoreUnsafe(ref output, i);
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                for (; x + Vector256<float>.Count <= width; x += Vector256<float>.Count)
                {
                    nuint i = (nuint)x;
                    Vector256<float> value = Combine(
                        Vector256.LoadUnsafe(ref maskValue, i),
                        Vector256.LoadUnsafe(ref dcValueX, i),
                        Vector256.LoadUnsafe(ref dcValueY, i),
                        Vector256.LoadUnsafe(ref dcValueB, i),
                        Vector256.LoadUnsafe(ref acValueX, i),
                        Vector256.LoadUnsafe(ref acValueY, i),
                        Vector256.LoadUnsafe(ref acValueB, i),
                        xMultiplier);

                    value.StoreUnsafe(ref output, i);
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                for (; x + Vector128<float>.Count <= width; x += Vector128<float>.Count)
                {
                    nuint i = (nuint)x;
                    Vector128<float> value = Combine(
                        Vector128.LoadUnsafe(ref maskValue, i),
                        Vector128.LoadUnsafe(ref dcValueX, i),
                        Vector128.LoadUnsafe(ref dcValueY, i),
                        Vector128.LoadUnsafe(ref dcValueB, i),
                        Vector128.LoadUnsafe(ref acValueX, i),
                        Vector128.LoadUnsafe(ref acValueY, i),
                        Vector128.LoadUnsafe(ref acValueB, i),
                        xMultiplier);

                    value.StoreUnsafe(ref output, i);
                }
            }

            for (; x < width; x++)
            {
                nuint i = (nuint)x;
                Unsafe.Add(ref output, i) = Combine(
                    Unsafe.Add(ref maskValue, i),
                    Unsafe.Add(ref dcValueX, i),
                    Unsafe.Add(ref dcValueY, i),
                    Unsafe.Add(ref dcValueB, i),
                    Unsafe.Add(ref acValueX, i),
                    Unsafe.Add(ref acValueY, i),
                    Unsafe.Add(ref acValueB, i),
                    xMultiplier);
            }
        }
    }

    /// <summary>
    /// Combines the mask and the differences of one pixel: the square root of the DC differences times the DC mask plus the
    /// AC differences times the AC mask. The X differences are multiplied by the X multiplier first.
    /// </summary>
    /// <param name="mask">The eroded mask.</param>
    /// <param name="dcX">The DC difference of X.</param>
    /// <param name="dcY">The DC difference of Y.</param>
    /// <param name="dcB">The DC difference of B.</param>
    /// <param name="acX">The AC difference of X.</param>
    /// <param name="acY">The AC difference of Y.</param>
    /// <param name="acB">The AC difference of B.</param>
    /// <param name="xMultiplier">The multiplier of the X differences.</param>
    /// <returns>The difference map value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Combine(float mask, float dcX, float dcY, float dcB, float acX, float acY, float acB, float xMultiplier)
    {
        float acMask = (float)MaskValue(mask, MaskOffset, MaskScaler, MaskNumerator);
        float dcMask = (float)MaskValue(mask, MaskDcOffset, MaskDcScaler, MaskDcNumerator);
        float dc = (((dcX * xMultiplier) * dcMask) + (dcY * dcMask)) + (dcB * dcMask);
        float ac = (((acX * xMultiplier) * acMask) + (acY * acMask)) + (acB * acMask);
        return MathF.Sqrt(dc + ac);
    }

    /// <summary>
    /// Combines the masks and the differences of consecutive pixels. Each lane uses the scalar formula.
    /// </summary>
    /// <remarks>
    /// The mask functions run in double precision. Widen splits the lanes into the lower and the upper half, and Narrow joins
    /// the rounded results again in the same order.
    /// </remarks>
    /// <param name="mask">The eroded mask.</param>
    /// <param name="dcX">The DC difference of X.</param>
    /// <param name="dcY">The DC difference of Y.</param>
    /// <param name="dcB">The DC difference of B.</param>
    /// <param name="acX">The AC difference of X.</param>
    /// <param name="acY">The AC difference of Y.</param>
    /// <param name="acB">The AC difference of B.</param>
    /// <param name="xMultiplier">The multiplier of the X differences.</param>
    /// <returns>The difference map values.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Combine(
        Vector128<float> mask,
        Vector128<float> dcX,
        Vector128<float> dcY,
        Vector128<float> dcB,
        Vector128<float> acX,
        Vector128<float> acY,
        Vector128<float> acB,
        float xMultiplier)
    {
        (Vector128<double> lower, Vector128<double> upper) = Vector128.Widen(mask);
        Vector128<double> acLower = MaskValue(lower, MaskOffset, MaskScaler, MaskNumerator);
        Vector128<double> acUpper = MaskValue(upper, MaskOffset, MaskScaler, MaskNumerator);
        Vector128<double> dcLower = MaskValue(lower, MaskDcOffset, MaskDcScaler, MaskDcNumerator);
        Vector128<double> dcUpper = MaskValue(upper, MaskDcOffset, MaskDcScaler, MaskDcNumerator);
        Vector128<float> acMask = Vector128.Narrow(acLower, acUpper);
        Vector128<float> dcMask = Vector128.Narrow(dcLower, dcUpper);
        Vector128<float> multiplier = Vector128.Create(xMultiplier);
        Vector128<float> dc = (((dcX * multiplier) * dcMask) + (dcY * dcMask)) + (dcB * dcMask);
        Vector128<float> ac = (((acX * multiplier) * acMask) + (acY * acMask)) + (acB * acMask);
        return Vector128.Sqrt(dc + ac);
    }

    /// <summary>
    /// Combines the masks and the differences of consecutive pixels. Each lane uses the scalar formula.
    /// </summary>
    /// <param name="mask">The eroded mask.</param>
    /// <param name="dcX">The DC difference of X.</param>
    /// <param name="dcY">The DC difference of Y.</param>
    /// <param name="dcB">The DC difference of B.</param>
    /// <param name="acX">The AC difference of X.</param>
    /// <param name="acY">The AC difference of Y.</param>
    /// <param name="acB">The AC difference of B.</param>
    /// <param name="xMultiplier">The multiplier of the X differences.</param>
    /// <returns>The difference map values.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Combine(
        Vector256<float> mask,
        Vector256<float> dcX,
        Vector256<float> dcY,
        Vector256<float> dcB,
        Vector256<float> acX,
        Vector256<float> acY,
        Vector256<float> acB,
        float xMultiplier)
    {
        (Vector256<double> lower, Vector256<double> upper) = Vector256.Widen(mask);
        Vector256<double> acLower = MaskValue(lower, MaskOffset, MaskScaler, MaskNumerator);
        Vector256<double> acUpper = MaskValue(upper, MaskOffset, MaskScaler, MaskNumerator);
        Vector256<double> dcLower = MaskValue(lower, MaskDcOffset, MaskDcScaler, MaskDcNumerator);
        Vector256<double> dcUpper = MaskValue(upper, MaskDcOffset, MaskDcScaler, MaskDcNumerator);
        Vector256<float> acMask = Vector256.Narrow(acLower, acUpper);
        Vector256<float> dcMask = Vector256.Narrow(dcLower, dcUpper);
        Vector256<float> multiplier = Vector256.Create(xMultiplier);
        Vector256<float> dc = (((dcX * multiplier) * dcMask) + (dcY * dcMask)) + (dcB * dcMask);
        Vector256<float> ac = (((acX * multiplier) * acMask) + (acY * acMask)) + (acB * acMask);
        return Vector256.Sqrt(dc + ac);
    }

    /// <summary>
    /// Combines the masks and the differences of consecutive pixels. Each lane uses the scalar formula.
    /// </summary>
    /// <param name="mask">The eroded mask.</param>
    /// <param name="dcX">The DC difference of X.</param>
    /// <param name="dcY">The DC difference of Y.</param>
    /// <param name="dcB">The DC difference of B.</param>
    /// <param name="acX">The AC difference of X.</param>
    /// <param name="acY">The AC difference of Y.</param>
    /// <param name="acB">The AC difference of B.</param>
    /// <param name="xMultiplier">The multiplier of the X differences.</param>
    /// <returns>The difference map values.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> Combine(
        Vector512<float> mask,
        Vector512<float> dcX,
        Vector512<float> dcY,
        Vector512<float> dcB,
        Vector512<float> acX,
        Vector512<float> acY,
        Vector512<float> acB,
        float xMultiplier)
    {
        (Vector512<double> lower, Vector512<double> upper) = Vector512.Widen(mask);
        Vector512<double> acLower = MaskValue(lower, MaskOffset, MaskScaler, MaskNumerator);
        Vector512<double> acUpper = MaskValue(upper, MaskOffset, MaskScaler, MaskNumerator);
        Vector512<double> dcLower = MaskValue(lower, MaskDcOffset, MaskDcScaler, MaskDcNumerator);
        Vector512<double> dcUpper = MaskValue(upper, MaskDcOffset, MaskDcScaler, MaskDcNumerator);
        Vector512<float> acMask = Vector512.Narrow(acLower, acUpper);
        Vector512<float> dcMask = Vector512.Narrow(dcLower, dcUpper);
        Vector512<float> multiplier = Vector512.Create(xMultiplier);
        Vector512<float> dc = (((dcX * multiplier) * dcMask) + (dcY * dcMask)) + (dcB * dcMask);
        Vector512<float> ac = (((acX * multiplier) * acMask) + (acY * acMask)) + (acB * acMask);
        return Vector512.Sqrt(dc + ac);
    }

    /// <summary>
    /// Computes a mask value in double precision: the square of the global scale times (1 + numerator / (scaler * delta + offset)).
    /// </summary>
    /// <param name="delta">The eroded mask value.</param>
    /// <param name="offset">The offset of the mask function.</param>
    /// <param name="scaler">The scale of the mask function.</param>
    /// <param name="numerator">The multiplier of the mask function.</param>
    /// <returns>The mask value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double MaskValue(double delta, double offset, double scaler, double numerator)
    {
        double value = GlobalScale * (1D + (numerator / ((scaler * delta) + offset)));
        return value * value;
    }

    /// <summary>
    /// Computes the mask values of each lane with the scalar formula.
    /// </summary>
    /// <param name="delta">The eroded mask values.</param>
    /// <param name="offset">The offset of the mask function.</param>
    /// <param name="scaler">The scale of the mask function.</param>
    /// <param name="numerator">The multiplier of the mask function.</param>
    /// <returns>The mask values.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<double> MaskValue(Vector128<double> delta, double offset, double scaler, double numerator)
    {
        Vector128<double> ratio = Vector128.Create(numerator) / ((Vector128.Create(scaler) * delta) + Vector128.Create(offset));
        Vector128<double> value = Vector128.Create((double)GlobalScale) * (Vector128<double>.One + ratio);
        return value * value;
    }

    /// <inheritdoc cref="MaskValue(Vector128{double}, double, double, double)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<double> MaskValue(Vector256<double> delta, double offset, double scaler, double numerator)
    {
        Vector256<double> ratio = Vector256.Create(numerator) / ((Vector256.Create(scaler) * delta) + Vector256.Create(offset));
        Vector256<double> value = Vector256.Create((double)GlobalScale) * (Vector256<double>.One + ratio);
        return value * value;
    }

    /// <inheritdoc cref="MaskValue(Vector128{double}, double, double, double)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<double> MaskValue(Vector512<double> delta, double offset, double scaler, double numerator)
    {
        Vector512<double> ratio = Vector512.Create(numerator) / ((Vector512.Create(scaler) * delta) + Vector512.Create(offset));
        Vector512<double> value = Vector512.Create((double)GlobalScale) * (Vector512<double>.One + ratio);
        return value * value;
    }

    /// <summary>
    /// Adds the asymmetric squared difference of a high-frequency band. The first input is the reference band, the second input is
    /// the distorted band, and the target is the AC difference.
    /// </summary>
    /// <remarks>
    /// The symmetric objective adds the squared difference times the first weight. The half-open objective adds the squared distance
    /// of the distorted value to the range [0.4, 1] times the reference magnitude, on the side of the reference sign, times the
    /// second weight.
    /// </remarks>
    private readonly struct AsymmetricDifferenceOperator : IPlaneOperator<AsymmetricDifferenceOperator>
    {
        /// <summary>
        /// The weight of the symmetric objective.
        /// </summary>
        private readonly float greater;

        /// <summary>
        /// The weight of the half-open objective.
        /// </summary>
        private readonly float less;

        /// <summary>
        /// Initializes a new instance of the <see cref="AsymmetricDifferenceOperator"/> struct.
        /// </summary>
        /// <param name="greater">The weight of the symmetric objective before the common scale.</param>
        /// <param name="less">The weight of the half-open objective before the common scale.</param>
        public AsymmetricDifferenceOperator(float greater, float less)
        {
            this.greater = (float)(greater * AsymmetricWeightScale);
            this.less = (float)(less * AsymmetricWeightScale);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(float first, float second, ref float target, in AsymmetricDifferenceOperator state)
        {
            float difference = first - second;
            float total = float.MultiplyAddEstimate(difference * difference, state.greater, target);
            float tooSmall = AsymmetricTooSmall * MathF.Abs(first);
            float tooBig = MathF.Abs(first);
            float distance;
            if (first < 0F)
            {
                distance = second > -tooSmall ? second + tooSmall : (second < -tooBig ? -second - tooBig : 0F);
            }
            else
            {
                distance = second < tooSmall ? tooSmall - second : (second > tooBig ? second - tooBig : 0F);
            }

            target = float.MultiplyAddEstimate(state.less, distance * distance, total);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector128<float> first, Vector128<float> second, ref Vector128<float> target, in AsymmetricDifferenceOperator state)
        {
            Vector128<float> difference = first - second;
            Vector128<float> total = Vector128.MultiplyAddEstimate(difference * difference, Vector128.Create(state.greater), target);
            Vector128<float> tooBig = Vector128.Abs(first);
            Vector128<float> tooSmall = Vector128.Create(AsymmetricTooSmall) * tooBig;
            Vector128<float> belowRange = Vector128.ConditionalSelect(Vector128.LessThan(second, -tooBig), -second - tooBig, Vector128<float>.Zero);
            Vector128<float> ifNegative = Vector128.ConditionalSelect(Vector128.GreaterThan(second, -tooSmall), second + tooSmall, belowRange);
            Vector128<float> aboveRange = Vector128.ConditionalSelect(Vector128.GreaterThan(second, tooBig), second - tooBig, Vector128<float>.Zero);
            Vector128<float> ifPositive = Vector128.ConditionalSelect(Vector128.LessThan(second, tooSmall), tooSmall - second, aboveRange);
            Vector128<float> distance = Vector128.ConditionalSelect(Vector128.LessThan(first, Vector128<float>.Zero), ifNegative, ifPositive);
            target = Vector128.MultiplyAddEstimate(Vector128.Create(state.less), distance * distance, total);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector256<float> first, Vector256<float> second, ref Vector256<float> target, in AsymmetricDifferenceOperator state)
        {
            Vector256<float> difference = first - second;
            Vector256<float> total = Vector256.MultiplyAddEstimate(difference * difference, Vector256.Create(state.greater), target);
            Vector256<float> tooBig = Vector256.Abs(first);
            Vector256<float> tooSmall = Vector256.Create(AsymmetricTooSmall) * tooBig;
            Vector256<float> belowRange = Vector256.ConditionalSelect(Vector256.LessThan(second, -tooBig), -second - tooBig, Vector256<float>.Zero);
            Vector256<float> ifNegative = Vector256.ConditionalSelect(Vector256.GreaterThan(second, -tooSmall), second + tooSmall, belowRange);
            Vector256<float> aboveRange = Vector256.ConditionalSelect(Vector256.GreaterThan(second, tooBig), second - tooBig, Vector256<float>.Zero);
            Vector256<float> ifPositive = Vector256.ConditionalSelect(Vector256.LessThan(second, tooSmall), tooSmall - second, aboveRange);
            Vector256<float> distance = Vector256.ConditionalSelect(Vector256.LessThan(first, Vector256<float>.Zero), ifNegative, ifPositive);
            target = Vector256.MultiplyAddEstimate(Vector256.Create(state.less), distance * distance, total);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector512<float> first, Vector512<float> second, ref Vector512<float> target, in AsymmetricDifferenceOperator state)
        {
            Vector512<float> difference = first - second;
            Vector512<float> total = Vector512.MultiplyAddEstimate(difference * difference, Vector512.Create(state.greater), target);
            Vector512<float> tooBig = Vector512.Abs(first);
            Vector512<float> tooSmall = Vector512.Create(AsymmetricTooSmall) * tooBig;
            Vector512<float> belowRange = Vector512.ConditionalSelect(Vector512.LessThan(second, -tooBig), -second - tooBig, Vector512<float>.Zero);
            Vector512<float> ifNegative = Vector512.ConditionalSelect(Vector512.GreaterThan(second, -tooSmall), second + tooSmall, belowRange);
            Vector512<float> aboveRange = Vector512.ConditionalSelect(Vector512.GreaterThan(second, tooBig), second - tooBig, Vector512<float>.Zero);
            Vector512<float> ifPositive = Vector512.ConditionalSelect(Vector512.LessThan(second, tooSmall), tooSmall - second, aboveRange);
            Vector512<float> distance = Vector512.ConditionalSelect(Vector512.LessThan(first, Vector512<float>.Zero), ifNegative, ifPositive);
            target = Vector512.MultiplyAddEstimate(Vector512.Create(state.less), distance * distance, total);
        }
    }

    /// <summary>
    /// Adds the weighted squared difference of two bands to the target: target = (first - second)^2 * weight + target.
    /// </summary>
    private readonly struct AddSquaredDifferenceOperator : IPlaneOperator<AddSquaredDifferenceOperator>
    {
        /// <summary>
        /// The weight of the squared difference.
        /// </summary>
        private readonly float weight;

        /// <summary>
        /// Initializes a new instance of the <see cref="AddSquaredDifferenceOperator"/> struct.
        /// </summary>
        /// <param name="weight">The weight of the squared difference.</param>
        public AddSquaredDifferenceOperator(float weight) => this.weight = weight;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(float first, float second, ref float target, in AddSquaredDifferenceOperator state)
        {
            float difference = first - second;
            target = float.MultiplyAddEstimate(difference * difference, state.weight, target);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector128<float> first, Vector128<float> second, ref Vector128<float> target, in AddSquaredDifferenceOperator state)
        {
            Vector128<float> difference = first - second;
            target = Vector128.MultiplyAddEstimate(difference * difference, Vector128.Create(state.weight), target);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector256<float> first, Vector256<float> second, ref Vector256<float> target, in AddSquaredDifferenceOperator state)
        {
            Vector256<float> difference = first - second;
            target = Vector256.MultiplyAddEstimate(difference * difference, Vector256.Create(state.weight), target);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector512<float> first, Vector512<float> second, ref Vector512<float> target, in AddSquaredDifferenceOperator state)
        {
            Vector512<float> difference = first - second;
            target = Vector512.MultiplyAddEstimate(difference * difference, Vector512.Create(state.weight), target);
        }
    }

    /// <summary>
    /// Sets the target to the weighted squared difference of two bands: target = (first - second)^2 * weight.
    /// </summary>
    /// <remarks>
    /// The target can be the second input plane. The old target value is not used.
    /// </remarks>
    private readonly struct SetSquaredDifferenceOperator : IPlaneOperator<SetSquaredDifferenceOperator>
    {
        /// <summary>
        /// The weight of the squared difference.
        /// </summary>
        private readonly float weight;

        /// <summary>
        /// Initializes a new instance of the <see cref="SetSquaredDifferenceOperator"/> struct.
        /// </summary>
        /// <param name="weight">The weight of the squared difference.</param>
        public SetSquaredDifferenceOperator(float weight) => this.weight = weight;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(float first, float second, ref float target, in SetSquaredDifferenceOperator state)
        {
            float difference = first - second;
            target = difference * difference * state.weight;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector128<float> first, Vector128<float> second, ref Vector128<float> target, in SetSquaredDifferenceOperator state)
        {
            Vector128<float> difference = first - second;
            target = difference * difference * Vector128.Create(state.weight);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector256<float> first, Vector256<float> second, ref Vector256<float> target, in SetSquaredDifferenceOperator state)
        {
            Vector256<float> difference = first - second;
            target = difference * difference * Vector256.Create(state.weight);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector512<float> first, Vector512<float> second, ref Vector512<float> target, in SetSquaredDifferenceOperator state)
        {
            Vector512<float> difference = first - second;
            target = difference * difference * Vector512.Create(state.weight);
        }
    }

    /// <summary>
    /// Sets the target to the squared X term of the masking input. The first input is the high-frequency X band, and the second
    /// input is the ultra-high-frequency X band.
    /// </summary>
    /// <remarks>
    /// The X term is ((ultra-high + high) * 2.5)^2. <see cref="MaskingInputYOperator"/> then adds the Y term.
    /// </remarks>
    private readonly struct MaskingInputXOperator : IPlaneOperator<EmptyState>
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(float first, float second, ref float target, in EmptyState state)
        {
            float x = (second + first) * MaskingWeightX;
            target = x * x;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector128<float> first, Vector128<float> second, ref Vector128<float> target, in EmptyState state)
        {
            Vector128<float> x = (second + first) * Vector128.Create(MaskingWeightX);
            target = x * x;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector256<float> first, Vector256<float> second, ref Vector256<float> target, in EmptyState state)
        {
            Vector256<float> x = (second + first) * Vector256.Create(MaskingWeightX);
            target = x * x;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector512<float> first, Vector512<float> second, ref Vector512<float> target, in EmptyState state)
        {
            Vector512<float> x = (second + first) * Vector512.Create(MaskingWeightX);
            target = x * x;
        }
    }

    /// <summary>
    /// Adds the squared Y term to the masking input and applies the masking precompute. The first input is the high-frequency Y band,
    /// the second input is the ultra-high-frequency Y band, and the target holds the squared X term.
    /// </summary>
    /// <remarks>
    /// The Y term is ultra-high * 0.4 + high * 0.4. The activity is v = sqrt(x^2 + y^2), and the output is
    /// sqrt(MaskMultiplier * v + MaskMultiplier * MaskBias) - sqrt(MaskMultiplier * MaskBias). The activity is not negative,
    /// so the absolute value of the reference has no effect and is left out.
    /// </remarks>
    private readonly struct MaskingInputYOperator : IPlaneOperator<EmptyState>
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(float first, float second, ref float target, in EmptyState state)
        {
            float y = (second * MaskingWeightY) + (first * MaskingWeightY);
            float activity = MathF.Sqrt(target + (y * y));
            target = MathF.Sqrt((MaskMultiplier * activity) + (MaskMultiplier * MaskBias)) - MaskBiasRoot;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector128<float> first, Vector128<float> second, ref Vector128<float> target, in EmptyState state)
        {
            Vector128<float> weight = Vector128.Create(MaskingWeightY);
            Vector128<float> y = (second * weight) + (first * weight);
            Vector128<float> activity = Vector128.Sqrt(target + (y * y));
            Vector128<float> bias = Vector128.Create(MaskMultiplier * MaskBias);
            target = Vector128.Sqrt((Vector128.Create(MaskMultiplier) * activity) + bias) - Vector128.Create(MaskBiasRoot);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector256<float> first, Vector256<float> second, ref Vector256<float> target, in EmptyState state)
        {
            Vector256<float> weight = Vector256.Create(MaskingWeightY);
            Vector256<float> y = (second * weight) + (first * weight);
            Vector256<float> activity = Vector256.Sqrt(target + (y * y));
            Vector256<float> bias = Vector256.Create(MaskMultiplier * MaskBias);
            target = Vector256.Sqrt((Vector256.Create(MaskMultiplier) * activity) + bias) - Vector256.Create(MaskBiasRoot);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector512<float> first, Vector512<float> second, ref Vector512<float> target, in EmptyState state)
        {
            Vector512<float> weight = Vector512.Create(MaskingWeightY);
            Vector512<float> y = (second * weight) + (first * weight);
            Vector512<float> activity = Vector512.Sqrt(target + (y * y));
            Vector512<float> bias = Vector512.Create(MaskMultiplier * MaskBias);
            target = Vector512.Sqrt((Vector512.Create(MaskMultiplier) * activity) + bias) - Vector512.Create(MaskBiasRoot);
        }
    }

    /// <summary>
    /// Adds the squared difference of the blurred masks to the AC difference of Y: target = (10 * (first - second)) * (first - second) + target.
    /// </summary>
    private readonly struct MaskDifferenceOperator : IPlaneOperator<EmptyState>
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(float first, float second, ref float target, in EmptyState state)
        {
            float difference = first - second;
            target += MaskToErrorMultiplier * difference * difference;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector128<float> first, Vector128<float> second, ref Vector128<float> target, in EmptyState state)
        {
            Vector128<float> difference = first - second;
            target += Vector128.Create(MaskToErrorMultiplier) * difference * difference;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector256<float> first, Vector256<float> second, ref Vector256<float> target, in EmptyState state)
        {
            Vector256<float> difference = first - second;
            target += Vector256.Create(MaskToErrorMultiplier) * difference * difference;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector512<float> first, Vector512<float> second, ref Vector512<float> target, in EmptyState state)
        {
            Vector512<float> difference = first - second;
            target += Vector512.Create(MaskToErrorMultiplier) * difference * difference;
        }
    }
}
