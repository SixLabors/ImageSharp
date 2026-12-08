// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Butteraugli;

/// <content>
/// Converts between the full resolution and the half resolution of the comparison.
/// </content>
internal sealed partial class JxlButteraugliComparator
{
    /// <summary>
    /// The weight of each input pixel of a 2 by 2 block in the half resolution image.
    /// </summary>
    private const float SubSampleWeight = 0.25F;

    /// <summary>
    /// The weight of the half resolution difference map in the full resolution map.
    /// </summary>
    private const float SupersampleWeight = 0.5F;

    /// <summary>
    /// The scale of the full resolution difference map before the half resolution map is added. The averaged image has fewer
    /// errors, and the scale takes this into account. The value is 1 - 0.3 * <see cref="SupersampleWeight"/>, in double precision.
    /// </summary>
    private const double SupersampleScale = 1D - (0.3D * SupersampleWeight);

    /// <summary>
    /// Computes the 2 by 2 box average of a plane.
    /// </summary>
    /// <remarks>
    /// Each output value is ((a / 4 + b / 4) + c / 4) + d / 4, where a and b are the top pixels and c and d the bottom pixels of the
    /// block. This is the order of a row-major accumulation. An odd last column or row has only one input column or row, so its sum
    /// is doubled.
    /// </remarks>
    /// <param name="input">The full resolution plane.</param>
    /// <param name="output">The half resolution plane, with the width and height of the input rounded up after the division by two.</param>
    private static void SubSample(Buffer2D<float> input, Buffer2D<float> output)
    {
        int inputWidth = input.Width;
        int inputHeight = input.Height;
        int pairCount = inputWidth / 2;
        Vector128<float> weight128 = Vector128.Create(SubSampleWeight);
        Vector256<float> weight256 = Vector256.Create(SubSampleWeight);
        Vector512<float> weight512 = Vector512.Create(SubSampleWeight);

        for (int y = 0; y < output.Height; y++)
        {
            ref float top = ref MemoryMarshal.GetReference(input.DangerousGetRowSpan(2 * y));
            bool hasBottom = (2 * y) + 1 < inputHeight;
            ref float bottom = ref hasBottom ? ref MemoryMarshal.GetReference(input.DangerousGetRowSpan((2 * y) + 1)) : ref top;
            ref float destination = ref MemoryMarshal.GetReference(output.DangerousGetRowSpan(y));
            int x = 0;

            // Deinterleave2 splits two vectors of consecutive pixels into the left pixels and the right pixels of the blocks, in
            // block order. Each lane then sums one block with the scalar order. Smaller widths continue from the first block that
            // a wider width did not process.
            if (Vector512.IsHardwareAccelerated)
            {
                for (; x + Vector512<float>.Count <= pairCount; x += Vector512<float>.Count)
                {
                    nuint offset = (nuint)(2 * x);
                    SimdUtils.Deinterleave2(
                        Vector512.LoadUnsafe(ref top, offset).AsInt32(),
                        Vector512.LoadUnsafe(ref top, offset + (nuint)Vector512<float>.Count).AsInt32(),
                        out Vector512<int> topLeft,
                        out Vector512<int> topRight);

                    Vector512<float> sum = (weight512 * topLeft.AsSingle()) + (weight512 * topRight.AsSingle());
                    if (hasBottom)
                    {
                        SimdUtils.Deinterleave2(
                            Vector512.LoadUnsafe(ref bottom, offset).AsInt32(),
                            Vector512.LoadUnsafe(ref bottom, offset + (nuint)Vector512<float>.Count).AsInt32(),
                            out Vector512<int> bottomLeft,
                            out Vector512<int> bottomRight);

                        sum = (sum + (weight512 * bottomLeft.AsSingle())) + (weight512 * bottomRight.AsSingle());
                    }
                    else
                    {
                        sum *= 2F;
                    }

                    sum.StoreUnsafe(ref destination, (nuint)x);
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                for (; x + Vector256<float>.Count <= pairCount; x += Vector256<float>.Count)
                {
                    nuint offset = (nuint)(2 * x);
                    SimdUtils.Deinterleave2(
                        Vector256.LoadUnsafe(ref top, offset).AsInt32(),
                        Vector256.LoadUnsafe(ref top, offset + (nuint)Vector256<float>.Count).AsInt32(),
                        out Vector256<int> topLeft,
                        out Vector256<int> topRight);

                    Vector256<float> sum = (weight256 * topLeft.AsSingle()) + (weight256 * topRight.AsSingle());
                    if (hasBottom)
                    {
                        SimdUtils.Deinterleave2(
                            Vector256.LoadUnsafe(ref bottom, offset).AsInt32(),
                            Vector256.LoadUnsafe(ref bottom, offset + (nuint)Vector256<float>.Count).AsInt32(),
                            out Vector256<int> bottomLeft,
                            out Vector256<int> bottomRight);

                        sum = (sum + (weight256 * bottomLeft.AsSingle())) + (weight256 * bottomRight.AsSingle());
                    }
                    else
                    {
                        sum *= 2F;
                    }

                    sum.StoreUnsafe(ref destination, (nuint)x);
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                for (; x + Vector128<float>.Count <= pairCount; x += Vector128<float>.Count)
                {
                    nuint offset = (nuint)(2 * x);
                    SimdUtils.Deinterleave2(
                        Vector128.LoadUnsafe(ref top, offset).AsInt32(),
                        Vector128.LoadUnsafe(ref top, offset + (nuint)Vector128<float>.Count).AsInt32(),
                        out Vector128<int> topLeft,
                        out Vector128<int> topRight);

                    Vector128<float> sum = (weight128 * topLeft.AsSingle()) + (weight128 * topRight.AsSingle());
                    if (hasBottom)
                    {
                        SimdUtils.Deinterleave2(
                            Vector128.LoadUnsafe(ref bottom, offset).AsInt32(),
                            Vector128.LoadUnsafe(ref bottom, offset + (nuint)Vector128<float>.Count).AsInt32(),
                            out Vector128<int> bottomLeft,
                            out Vector128<int> bottomRight);

                        sum = (sum + (weight128 * bottomLeft.AsSingle())) + (weight128 * bottomRight.AsSingle());
                    }
                    else
                    {
                        sum *= 2F;
                    }

                    sum.StoreUnsafe(ref destination, (nuint)x);
                }
            }

            for (; x < pairCount; x++)
            {
                nuint offset = (nuint)(2 * x);
                float sum = (SubSampleWeight * Unsafe.Add(ref top, offset)) + (SubSampleWeight * Unsafe.Add(ref top, offset + 1));
                if (hasBottom)
                {
                    sum = (sum + (SubSampleWeight * Unsafe.Add(ref bottom, offset))) + (SubSampleWeight * Unsafe.Add(ref bottom, offset + 1));
                }
                else
                {
                    sum *= 2F;
                }

                Unsafe.Add(ref destination, (nuint)x) = sum;
            }

            // The last column of an odd width has one input column.
            if ((inputWidth & 1) != 0)
            {
                nuint offset = (nuint)(inputWidth - 1);
                float sum = SubSampleWeight * Unsafe.Add(ref top, offset);
                sum = hasBottom ? sum + (SubSampleWeight * Unsafe.Add(ref bottom, offset)) : sum * 2F;
                Unsafe.Add(ref destination, (nuint)pairCount) = sum * 2F;
            }
        }
    }

    /// <summary>
    /// Adds the half resolution difference map to the full resolution map. Each half resolution value covers a 2 by 2 block.
    /// </summary>
    /// <remarks>
    /// Each value becomes (float)(value * <see cref="SupersampleScale"/>) + <see cref="SupersampleWeight"/> * source, with the
    /// scale in double precision.
    /// </remarks>
    /// <param name="source">The half resolution difference map.</param>
    /// <param name="destination">The full resolution difference map.</param>
    private static void AddSupersampled(Buffer2D<float> source, Buffer2D<float> destination)
    {
        int width = destination.Width;
        for (int y = 0; y < destination.Height; y++)
        {
            ref float sourceRow = ref MemoryMarshal.GetReference(source.DangerousGetRowSpan(y / 2));
            ref float destinationRow = ref MemoryMarshal.GetReference(destination.DangerousGetRowSpan(y));
            int x = 0;

            // One source vector covers two destination vectors. The permutes repeat each source lane twice, so destination lane i
            // reads source value (x + i) / 2. Widen and Narrow keep the lane order around the double precision scale.
            // Smaller widths continue from the first column that a wider width did not process.
            if (Vector512.IsHardwareAccelerated)
            {
                for (; x + (2 * Vector512<float>.Count) <= width; x += 2 * Vector512<float>.Count)
                {
                    Vector512<int> values = (Vector512.LoadUnsafe(ref sourceRow, (nuint)(x / 2)) * SupersampleWeight).AsInt32();
                    Vector512<int> lowerIndices = Vector512.Create(0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7);
                    Vector512<int> upperIndices = Vector512.Create(8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13, 14, 14, 15, 15);
                    Vector512<float> lower = Vector512_.PermuteVar16x32x2(values, lowerIndices, values).AsSingle();
                    Vector512<float> upper = Vector512_.PermuteVar16x32x2(values, upperIndices, values).AsSingle();
                    AddSupersampled(lower, ref Unsafe.Add(ref destinationRow, (nuint)x));
                    AddSupersampled(upper, ref Unsafe.Add(ref destinationRow, (nuint)(x + Vector512<float>.Count)));
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                for (; x + (2 * Vector256<float>.Count) <= width; x += 2 * Vector256<float>.Count)
                {
                    Vector256<int> values = (Vector256.LoadUnsafe(ref sourceRow, (nuint)(x / 2)) * SupersampleWeight).AsInt32();
                    Vector256<float> lower = Vector256_.PermuteVar8x32x2(values, Vector256.Create(0, 0, 1, 1, 2, 2, 3, 3), values).AsSingle();
                    Vector256<float> upper = Vector256_.PermuteVar8x32x2(values, Vector256.Create(4, 4, 5, 5, 6, 6, 7, 7), values).AsSingle();
                    AddSupersampled(lower, ref Unsafe.Add(ref destinationRow, (nuint)x));
                    AddSupersampled(upper, ref Unsafe.Add(ref destinationRow, (nuint)(x + Vector256<float>.Count)));
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                for (; x + (2 * Vector128<float>.Count) <= width; x += 2 * Vector128<float>.Count)
                {
                    Vector128<float> values = Vector128.LoadUnsafe(ref sourceRow, (nuint)(x / 2)) * SupersampleWeight;
                    Vector128<float> lower = Vector128_.UnpackLow(values, values);
                    Vector128<float> upper = Vector128_.UnpackHigh(values, values);
                    AddSupersampled(lower, ref Unsafe.Add(ref destinationRow, (nuint)x));
                    AddSupersampled(upper, ref Unsafe.Add(ref destinationRow, (nuint)(x + Vector128<float>.Count)));
                }
            }

            for (; x < width; x++)
            {
                ref float value = ref Unsafe.Add(ref destinationRow, (nuint)x);
                value = (float)(value * SupersampleScale) + (SupersampleWeight * Unsafe.Add(ref sourceRow, (nuint)(x / 2)));
            }
        }
    }

    /// <summary>
    /// Scales consecutive destination values in double precision and adds the weighted source values.
    /// </summary>
    /// <param name="weighted">The weighted source value of each destination lane.</param>
    /// <param name="destination">The first destination value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddSupersampled(Vector128<float> weighted, ref float destination)
    {
        (Vector128<double> lower, Vector128<double> upper) = Vector128.Widen(Vector128.LoadUnsafe(ref destination));
        Vector128<double> scale = Vector128.Create(SupersampleScale);
        (Vector128.Narrow(lower * scale, upper * scale) + weighted).StoreUnsafe(ref destination);
    }

    /// <inheritdoc cref="AddSupersampled(Vector128{float}, ref float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddSupersampled(Vector256<float> weighted, ref float destination)
    {
        (Vector256<double> lower, Vector256<double> upper) = Vector256.Widen(Vector256.LoadUnsafe(ref destination));
        Vector256<double> scale = Vector256.Create(SupersampleScale);
        (Vector256.Narrow(lower * scale, upper * scale) + weighted).StoreUnsafe(ref destination);
    }

    /// <inheritdoc cref="AddSupersampled(Vector128{float}, ref float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddSupersampled(Vector512<float> weighted, ref float destination)
    {
        (Vector512<double> lower, Vector512<double> upper) = Vector512.Widen(Vector512.LoadUnsafe(ref destination));
        Vector512<double> scale = Vector512.Create(SupersampleScale);
        (Vector512.Narrow(lower * scale, upper * scale) + weighted).StoreUnsafe(ref destination);
    }
}
