// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;

internal static partial class JxlQuantization
{
    /// <summary>
    /// Gets the number of values in the three component planes of one quantization family.
    /// </summary>
    /// <param name="family">The quantization family, from zero through 16.</param>
    /// <returns>Three times the coefficient count of the family.</returns>
    public static int GetMatrixLength(int family) => MatrixComponentCount * BlockSize * BlockSize * MatrixBlockWidths[family] * MatrixBlockHeights[family];

    /// <summary>
    /// Generates the forward weights and the dequantization factors of one default quantization family.
    /// </summary>
    /// <param name="family">The quantization family, from zero through 16.</param>
    /// <param name="weights">
    /// The X, Y and B forward weight planes, with <see cref="GetMatrixLength"/> values. The rows follow the shorter axis and the
    /// columns the longer axis, as in the coefficient layout. The encoder multiplies each coefficient by its weight. The weights of
    /// the lowest frequencies are zero.
    /// </param>
    /// <param name="dequantization">The reciprocal of each weight, in the same layout. The decoder multiplies each quantized value by it.</param>
    public static void GenerateLibraryMatrices(int family, Span<float> weights, Span<float> dequantization)
    {
        InlineArray128<float> parametersStorage = default;
        Span<float> parameters = parametersStorage;
        int rows = MatrixBlockWidths[family];
        int columns = MatrixBlockHeights[family];
        MatrixDescription description = GetLibraryMatrix(family, parameters);
        GenerateMatrix(description, parameters, BlockSize * rows, BlockSize * columns, weights, CancellationToken.None);
        weights.CopyTo(dequantization);
        InvertQuantizationWeights(dequantization);

        // The first 'columns' positions of the first 'rows' rows are the lowest frequencies. The DC image codes them, so their
        // quantized AC values must be zero. Zero weights give zero values, and the chroma-from-luma residuals of X and B then keep
        // the whole low-frequency part for the DC image. The dequantization planes keep their values.
        int area = BlockSize * BlockSize * rows * columns;
        for (int component = 0; component < MatrixComponentCount; component++)
        {
            for (int y = 0; y < rows; y++)
            {
                weights.Slice((component * area) + (y * BlockSize * columns), columns).Clear();
            }
        }
    }

    /// <summary>
    /// Selects the X and B matrix scale codes of a VarDCT frame.
    /// </summary>
    /// <param name="x">
    /// The X plane area of the statistics, padded to whole blocks, before inverse Gaborish. This is the whole frame, or the first DC
    /// group in the streaming mode.
    /// </param>
    /// <param name="y">The Y plane area, with the same layout.</param>
    /// <param name="b">The B plane area, with the same layout.</param>
    /// <param name="distance">The positive perceptual distance.</param>
    /// <param name="effort">The encoder effort, from 1 through 10.</param>
    /// <param name="xScale">The 3-bit X scale code. Each code above two multiplies the X weights by 1.25.</param>
    /// <param name="bScale">The 3-bit B scale code. Each code above two multiplies the B weights by 1.25.</param>
    /// <remarks>
    /// The X code starts at three and increases by one at each distance above 2.5, 5.5 and 9.5. At effort 7 and up, the
    /// largest neighbor differences of the frame can increase both codes. Frames with sharp chroma edges then keep more chroma precision.
    /// </remarks>
    public static void ComputeMatrixScales(
        Buffer2DRegion<float> x,
        Buffer2DRegion<float> y,
        Buffer2DRegion<float> b,
        float distance,
        int effort,
        out int xScale,
        out int bScale)
    {
        xScale = 3;
        xScale += distance > 2.5F ? 1 : 0;
        xScale += distance > 5.5F ? 1 : 0;
        xScale += distance > 9.5F ? 1 : 0;
        bScale = 2;
        if (effort < 7)
        {
            return;
        }

        // The statistics use the left and top neighbors of each sample, so the first row and column are only neighbors.
        float differenceX = 0F;
        float differenceB = 0F;
        float exposedBlue = 0F;
        for (int row = 1; row < x.Height; row++)
        {
            differenceX = MathF.Max(differenceX, GetMaximumGradient(x.DangerousGetRowSpan(row), x.DangerousGetRowSpan(row - 1)));
            AccumulateBlueGradient(
                y.DangerousGetRowSpan(row),
                b.DangerousGetRowSpan(row),
                y.DangerousGetRowSpan(row - 1),
                b.DangerousGetRowSpan(row - 1),
                ref differenceB,
                ref exposedBlue);
        }

        // The thresholds are double-precision constants. Each single-precision statistic is widened before the comparison.
        int pixelatedX = differenceX >= .026D ? 3 : differenceX >= .022D ? 2 : differenceX >= .015D ? 1 : 0;
        int exposed = exposedBlue >= .13D ? 1 : 0;
        int pixelatedB = differenceB > .38D ? 2 + exposed : differenceB > .33D ? 1 + exposed : differenceB > .28D ? exposed : 0;
        xScale = Math.Max(xScale, 2 + pixelatedX);
        bScale = 2 + pixelatedB;
    }

    /// <summary>
    /// Gets the largest absolute difference of each sample of a row from its left and top neighbors.
    /// </summary>
    /// <param name="row">The current row. Column zero is only a neighbor.</param>
    /// <param name="above">The previous row, with the same width.</param>
    /// <returns>The largest difference, or zero for a row of one sample.</returns>
    private static float GetMaximumGradient(ReadOnlySpan<float> row, ReadOnlySpan<float> above)
    {
        int width = row.Length;
        ref float current = ref MemoryMarshal.GetReference(row);
        ref float top = ref MemoryMarshal.GetReference(above);
        Vector128<float> lanes = Vector128<float>.Zero;
        int i = 1;

        // Lane k holds column i + k. The left neighbor is the same load moved back by one column. The maximum is exact,
        // so the lane order and the final reduction give the scalar result. Each wider accumulator folds into 128 bits.
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<float> maximum = Vector512<float>.Zero;
            nuint count = (width - i).Vector512Count<float>();
            for (nuint block = 0; block < count; block++, i += Vector512<float>.Count)
            {
                Vector512<float> value = Vector512.LoadUnsafe(ref current, (nuint)i);
                Vector512<float> left = Vector512.Abs(value - Vector512.LoadUnsafe(ref current, (nuint)(i - 1)));
                maximum = Vector512.Max(maximum, Vector512.Max(left, Vector512.Abs(value - Vector512.LoadUnsafe(ref top, (nuint)i))));
            }

            Vector256<float> half = Vector256.Max(maximum.GetLower(), maximum.GetUpper());
            lanes = Vector128.Max(lanes, Vector128.Max(half.GetLower(), half.GetUpper()));
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<float> maximum = Vector256<float>.Zero;
            nuint count = (width - i).Vector256Count<float>();
            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                Vector256<float> value = Vector256.LoadUnsafe(ref current, (nuint)i);
                Vector256<float> left = Vector256.Abs(value - Vector256.LoadUnsafe(ref current, (nuint)(i - 1)));
                maximum = Vector256.Max(maximum, Vector256.Max(left, Vector256.Abs(value - Vector256.LoadUnsafe(ref top, (nuint)i))));
            }

            lanes = Vector128.Max(lanes, Vector128.Max(maximum.GetLower(), maximum.GetUpper()));
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint count = (width - i).Vector128Count<float>();
            for (nuint block = 0; block < count; block++, i += Vector128<float>.Count)
            {
                Vector128<float> value = Vector128.LoadUnsafe(ref current, (nuint)i);
                Vector128<float> left = Vector128.Abs(value - Vector128.LoadUnsafe(ref current, (nuint)(i - 1)));
                lanes = Vector128.Max(lanes, Vector128.Max(left, Vector128.Abs(value - Vector128.LoadUnsafe(ref top, (nuint)i))));
            }
        }

        float result = MathF.Max(MathF.Max(lanes.GetElement(0), lanes.GetElement(1)), MathF.Max(lanes.GetElement(2), lanes.GetElement(3)));
        for (; i < width; i++)
        {
            float value = Unsafe.Add(ref current, (nuint)i);
            float left = MathF.Abs(value - Unsafe.Add(ref current, (nuint)(i - 1)));
            result = MathF.Max(result, MathF.Max(left, MathF.Abs(value - Unsafe.Add(ref top, (nuint)i))));
        }

        return result;
    }

    /// <summary>
    /// Adds one row to the blue statistics: the largest change of B - Y between neighbors, and the largest exposed blue edge.
    /// </summary>
    /// <param name="y">The current Y row. Column zero is only a neighbor.</param>
    /// <param name="b">The current B row.</param>
    /// <param name="aboveY">The previous Y row.</param>
    /// <param name="aboveB">The previous B row.</param>
    /// <param name="difference">The largest absolute difference of B - Y from its left and top neighbors.</param>
    /// <param name="exposed">
    /// The largest value of (B - 1.2 * Y) * (|B - left B| + |B - top B|). The start value is zero, and a negative first factor
    /// gives a value of zero or less. Thus the maximum needs no sign test.
    /// </param>
    private static void AccumulateBlueGradient(
        ReadOnlySpan<float> y,
        ReadOnlySpan<float> b,
        ReadOnlySpan<float> aboveY,
        ReadOnlySpan<float> aboveB,
        ref float difference,
        ref float exposed)
    {
        int width = y.Length;
        ref float currentY = ref MemoryMarshal.GetReference(y);
        ref float currentB = ref MemoryMarshal.GetReference(b);
        ref float topY = ref MemoryMarshal.GetReference(aboveY);
        ref float topB = ref MemoryMarshal.GetReference(aboveB);
        Vector128<float> differences = Vector128<float>.Zero;
        Vector128<float> edges = Vector128<float>.Zero;
        int i = 1;

        // Lane k holds column i + k. B - 1.2 * Y uses double precision and rounds to single precision once, as the scalar form does.
        // Widen gives the low and high lane halves as doubles, and Narrow joins them again in the same lane order.
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<float> differenceLanes = Vector512<float>.Zero;
            Vector512<float> edgeLanes = Vector512<float>.Zero;
            nuint count = (width - i).Vector512Count<float>();
            for (nuint block = 0; block < count; block++, i += Vector512<float>.Count)
            {
                Vector512<float> valueY = Vector512.LoadUnsafe(ref currentY, (nuint)i);
                Vector512<float> valueB = Vector512.LoadUnsafe(ref currentB, (nuint)i);
                Vector512<float> leftB = Vector512.LoadUnsafe(ref currentB, (nuint)(i - 1));
                Vector512<float> upB = Vector512.LoadUnsafe(ref topB, (nuint)i);
                Vector512<float> chroma = valueB - valueY;
                Vector512<float> left = Vector512.Abs(chroma - (leftB - Vector512.LoadUnsafe(ref currentY, (nuint)(i - 1))));
                Vector512<float> up = Vector512.Abs(chroma - (upB - Vector512.LoadUnsafe(ref topY, (nuint)i)));
                differenceLanes = Vector512.Max(differenceLanes, Vector512.Max(left, up));

                (Vector512<double> lowerY, Vector512<double> upperY) = Vector512.Widen(valueY);
                (Vector512<double> lowerB, Vector512<double> upperB) = Vector512.Widen(valueB);
                Vector512<double> factor = Vector512.Create(1.2D);
                Vector512<float> blue = Vector512.Narrow(lowerB - (lowerY * factor), upperB - (upperY * factor));
                Vector512<float> gradient = Vector512.Abs(valueB - leftB) + Vector512.Abs(valueB - upB);
                edgeLanes = Vector512.Max(edgeLanes, blue * gradient);
            }

            Vector256<float> differenceHalf = Vector256.Max(differenceLanes.GetLower(), differenceLanes.GetUpper());
            Vector256<float> edgeHalf = Vector256.Max(edgeLanes.GetLower(), edgeLanes.GetUpper());
            differences = Vector128.Max(differences, Vector128.Max(differenceHalf.GetLower(), differenceHalf.GetUpper()));
            edges = Vector128.Max(edges, Vector128.Max(edgeHalf.GetLower(), edgeHalf.GetUpper()));
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<float> differenceLanes = Vector256<float>.Zero;
            Vector256<float> edgeLanes = Vector256<float>.Zero;
            nuint count = (width - i).Vector256Count<float>();
            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                Vector256<float> valueY = Vector256.LoadUnsafe(ref currentY, (nuint)i);
                Vector256<float> valueB = Vector256.LoadUnsafe(ref currentB, (nuint)i);
                Vector256<float> leftB = Vector256.LoadUnsafe(ref currentB, (nuint)(i - 1));
                Vector256<float> upB = Vector256.LoadUnsafe(ref topB, (nuint)i);
                Vector256<float> chroma = valueB - valueY;
                Vector256<float> left = Vector256.Abs(chroma - (leftB - Vector256.LoadUnsafe(ref currentY, (nuint)(i - 1))));
                Vector256<float> up = Vector256.Abs(chroma - (upB - Vector256.LoadUnsafe(ref topY, (nuint)i)));
                differenceLanes = Vector256.Max(differenceLanes, Vector256.Max(left, up));

                (Vector256<double> lowerY, Vector256<double> upperY) = Vector256.Widen(valueY);
                (Vector256<double> lowerB, Vector256<double> upperB) = Vector256.Widen(valueB);
                Vector256<double> factor = Vector256.Create(1.2D);
                Vector256<float> blue = Vector256.Narrow(lowerB - (lowerY * factor), upperB - (upperY * factor));
                Vector256<float> gradient = Vector256.Abs(valueB - leftB) + Vector256.Abs(valueB - upB);
                edgeLanes = Vector256.Max(edgeLanes, blue * gradient);
            }

            differences = Vector128.Max(differences, Vector128.Max(differenceLanes.GetLower(), differenceLanes.GetUpper()));
            edges = Vector128.Max(edges, Vector128.Max(edgeLanes.GetLower(), edgeLanes.GetUpper()));
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint count = (width - i).Vector128Count<float>();
            for (nuint block = 0; block < count; block++, i += Vector128<float>.Count)
            {
                Vector128<float> valueY = Vector128.LoadUnsafe(ref currentY, (nuint)i);
                Vector128<float> valueB = Vector128.LoadUnsafe(ref currentB, (nuint)i);
                Vector128<float> leftB = Vector128.LoadUnsafe(ref currentB, (nuint)(i - 1));
                Vector128<float> upB = Vector128.LoadUnsafe(ref topB, (nuint)i);
                Vector128<float> chroma = valueB - valueY;
                Vector128<float> left = Vector128.Abs(chroma - (leftB - Vector128.LoadUnsafe(ref currentY, (nuint)(i - 1))));
                Vector128<float> up = Vector128.Abs(chroma - (upB - Vector128.LoadUnsafe(ref topY, (nuint)i)));
                differences = Vector128.Max(differences, Vector128.Max(left, up));

                (Vector128<double> lowerY, Vector128<double> upperY) = Vector128.Widen(valueY);
                (Vector128<double> lowerB, Vector128<double> upperB) = Vector128.Widen(valueB);
                Vector128<double> factor = Vector128.Create(1.2D);
                Vector128<float> blue = Vector128.Narrow(lowerB - (lowerY * factor), upperB - (upperY * factor));
                Vector128<float> gradient = Vector128.Abs(valueB - leftB) + Vector128.Abs(valueB - upB);
                edges = Vector128.Max(edges, blue * gradient);
            }
        }

        float differenceResult = MathF.Max(
            MathF.Max(differences.GetElement(0), differences.GetElement(1)),
            MathF.Max(differences.GetElement(2), differences.GetElement(3)));

        float edgeResult = MathF.Max(MathF.Max(edges.GetElement(0), edges.GetElement(1)), MathF.Max(edges.GetElement(2), edges.GetElement(3)));
        for (; i < width; i++)
        {
            float valueY = Unsafe.Add(ref currentY, (nuint)i);
            float valueB = Unsafe.Add(ref currentB, (nuint)i);
            float leftB = Unsafe.Add(ref currentB, (nuint)(i - 1));
            float upB = Unsafe.Add(ref topB, (nuint)i);
            float chroma = valueB - valueY;
            float left = MathF.Abs(chroma - (leftB - Unsafe.Add(ref currentY, (nuint)(i - 1))));
            float up = MathF.Abs(chroma - (upB - Unsafe.Add(ref topY, (nuint)i)));
            differenceResult = MathF.Max(differenceResult, MathF.Max(left, up));

            float blue = (float)(valueB - (valueY * 1.2D));
            edgeResult = MathF.Max(edgeResult, blue * (MathF.Abs(valueB - leftB) + MathF.Abs(valueB - upB)));
        }

        difference = MathF.Max(difference, differenceResult);
        exposed = MathF.Max(exposed, edgeResult);
    }

    /// <summary>
    /// Quantizes one component of a transform. Each frequency quadrant of the transform uses its own dead zone.
    /// </summary>
    /// <param name="input">The signed coefficients in the transform layout. The length is a multiple of 64.</param>
    /// <param name="weights">The positive forward matrix weights, one for each coefficient.</param>
    /// <param name="multiplier">The quantizer scale times the matrix multiplier.</param>
    /// <param name="width">The row length of the transform layout. It is 8 times a power of two.</param>
    /// <param name="thresholds">
    /// The minimum retained magnitudes of the top-left, top-right, bottom-left and bottom-right quadrants, in quantized coefficient units.
    /// </param>
    /// <param name="output">The quantized signed coefficients, one for each coefficient.</param>
    public static void QuantizeAc(
        ReadOnlySpan<float> input,
        ReadOnlySpan<float> weights,
        float multiplier,
        int width,
        ReadOnlySpan<float> thresholds,
        Span<int> output)
    {
        int count = input.Length;
        int partLength = count / 2;
        int half = width / 2;
        int columnMask = width - 1;
        ref float coefficient = ref MemoryMarshal.GetReference(input);
        ref float weight = ref MemoryMarshal.GetReference(weights[..count]);
        ref int destination = ref MemoryMarshal.GetReference(output[..count]);

        // One pass covers the whole transform. The top half of the rows holds quadrants 0 and 1, and the bottom half holds
        // quadrants 2 and 3. A half has 32 times a power of two values, so no vector holds values of both halves. Lane j of the
        // vector at index i is in the right quadrant when its column (i + j) & (width - 1) is at least width / 2. Thus a DCT8 row
        // of 8 values fills one Vector256, and one Vector512 holds two rows. The dead zone only selects the value that the
        // compare reads, so each lane gives the result of the scalar loop, which applies the same equation.
        for (int part = 0; part < 2; part++)
        {
            int i = part * partLength;
            int end = i + partLength;
            float leftThreshold = thresholds[2 * part];
            float rightThreshold = thresholds[(2 * part) + 1];
            if (Vector512.IsHardwareAccelerated)
            {
                Vector512<float> left = Vector512.Create(leftThreshold);
                Vector512<float> right = Vector512.Create(rightThreshold);
                Vector512<int> columnMaskVector = Vector512.Create(columnMask);
                Vector512<int> halfColumn = Vector512.Create(half);
                for (; i < end; i += Vector512<float>.Count)
                {
                    Vector512<int> columns = (Vector512.Create(i) + Vector512<int>.Indices) & columnMaskVector;
                    Vector512<float> limit = Vector512.ConditionalSelect(Vector512.LessThan(columns, halfColumn).AsSingle(), left, right);
                    QuantizeAc(Vector512.LoadUnsafe(ref coefficient, (nuint)i), Vector512.LoadUnsafe(ref weight, (nuint)i), multiplier, limit)
                        .StoreUnsafe(ref destination, (nuint)i);
                }
            }
            else if (Vector256.IsHardwareAccelerated)
            {
                Vector256<float> left = Vector256.Create(leftThreshold);
                Vector256<float> right = Vector256.Create(rightThreshold);
                Vector256<int> columnMaskVector = Vector256.Create(columnMask);
                Vector256<int> halfColumn = Vector256.Create(half);
                for (; i < end; i += Vector256<float>.Count)
                {
                    Vector256<int> columns = (Vector256.Create(i) + Vector256<int>.Indices) & columnMaskVector;
                    Vector256<float> limit = Vector256.ConditionalSelect(Vector256.LessThan(columns, halfColumn).AsSingle(), left, right);
                    QuantizeAc(Vector256.LoadUnsafe(ref coefficient, (nuint)i), Vector256.LoadUnsafe(ref weight, (nuint)i), multiplier, limit)
                        .StoreUnsafe(ref destination, (nuint)i);
                }
            }
            else if (Vector128.IsHardwareAccelerated)
            {
                Vector128<float> left = Vector128.Create(leftThreshold);
                Vector128<float> right = Vector128.Create(rightThreshold);
                Vector128<int> columnMaskVector = Vector128.Create(columnMask);
                Vector128<int> halfColumn = Vector128.Create(half);
                for (; i < end; i += Vector128<float>.Count)
                {
                    Vector128<int> columns = (Vector128.Create(i) + Vector128<int>.Indices) & columnMaskVector;
                    Vector128<float> limit = Vector128.ConditionalSelect(Vector128.LessThan(columns, halfColumn).AsSingle(), left, right);
                    QuantizeAc(Vector128.LoadUnsafe(ref coefficient, (nuint)i), Vector128.LoadUnsafe(ref weight, (nuint)i), multiplier, limit)
                        .StoreUnsafe(ref destination, (nuint)i);
                }
            }
            else
            {
                for (; i < end; i++)
                {
                    float threshold = (i & columnMask) < half ? leftThreshold : rightThreshold;
                    Unsafe.Add(ref destination, (nuint)i) =
                        QuantizeAc(Unsafe.Add(ref coefficient, (nuint)i), Unsafe.Add(ref weight, (nuint)i), multiplier, threshold);
                }
            }
        }
    }

    /// <summary>
    /// Applies the component matrix multiplier, dead zone and nearest-even integer rounding.
    /// </summary>
    /// <param name="value">The signed coefficient or color-correlation residual.</param>
    /// <param name="weight">The positive forward matrix weight.</param>
    /// <param name="multiplier">The frame scale times AC quantizer and component multiplier.</param>
    /// <param name="threshold">The minimum retained magnitude in quantized coefficient units.</param>
    /// <returns>The quantized signed coefficient.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int QuantizeAc(float value, float weight, float multiplier, float threshold)
    {
        float scaled = (weight * multiplier) * value;
        return MathF.Abs(scaled) >= threshold ? (int)MathF.Round(scaled) : 0;
    }

    /// <inheritdoc cref="QuantizeAc(float, float, float, float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> QuantizeAc(
        Vector128<float> value, Vector128<float> weight, float multiplier, Vector128<float> threshold)
    {
        Vector128<float> scaled = (weight * Vector128.Create(multiplier)) * value;
        scaled = Vector128.ConditionalSelect(Vector128.GreaterThanOrEqual(Vector128.Abs(scaled), threshold), scaled, Vector128<float>.Zero);
        return Vector128_.ConvertToInt32RoundToEven(scaled);
    }

    /// <inheritdoc cref="QuantizeAc(float, float, float, float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> QuantizeAc(
        Vector256<float> value, Vector256<float> weight, float multiplier, Vector256<float> threshold)
    {
        Vector256<float> scaled = (weight * Vector256.Create(multiplier)) * value;
        scaled = Vector256.ConditionalSelect(Vector256.GreaterThanOrEqual(Vector256.Abs(scaled), threshold), scaled, Vector256<float>.Zero);
        return Vector256_.ConvertToInt32RoundToEven(scaled);
    }

    /// <inheritdoc cref="QuantizeAc(float, float, float, float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<int> QuantizeAc(
        Vector512<float> value, Vector512<float> weight, float multiplier, Vector512<float> threshold)
    {
        Vector512<float> scaled = (weight * Vector512.Create(multiplier)) * value;
        scaled = Vector512.ConditionalSelect(Vector512.GreaterThanOrEqual(Vector512.Abs(scaled), threshold), scaled, Vector512<float>.Zero);
        return Vector512_.ConvertToInt32RoundToEven(scaled);
    }

    /// <summary>
    /// Reconstructs one quantized AC coefficient as the decoder does: the bias-adjusted value times the dequantization weight,
    /// then times the AC step. The encoder uses it to remove the reconstructed Y from X and B before they are quantized.
    /// </summary>
    /// <param name="quantized">The quantized signed coefficient.</param>
    /// <param name="inverseWeight">The dequantization matrix weight of the coefficient position.</param>
    /// <param name="step">The AC step: the global scale denominator over the global scale, over the block quantizer.</param>
    /// <param name="unitBias">The component's unit-magnitude bias.</param>
    /// <param name="numerator">The correction numerator for magnitudes of at least two.</param>
    /// <returns>The reconstructed coefficient.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float DequantizeAc(int quantized, float inverseWeight, float step, float unitBias, float numerator)
        => (AdjustBias(quantized, unitBias, numerator) * inverseWeight) * step;

    /// <inheritdoc cref="DequantizeAc(int, float, float, float, float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> DequantizeAc(Vector128<int> quantized, Vector128<float> inverseWeight, float step, float unitBias, float numerator)
        => (AdjustBias(Vector128.ConvertToSingle(quantized), unitBias, numerator) * inverseWeight) * Vector128.Create(step);

    /// <inheritdoc cref="DequantizeAc(int, float, float, float, float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> DequantizeAc(Vector256<int> quantized, Vector256<float> inverseWeight, float step, float unitBias, float numerator)
        => (AdjustBias(Vector256.ConvertToSingle(quantized), unitBias, numerator) * inverseWeight) * Vector256.Create(step);

    /// <inheritdoc cref="DequantizeAc(int, float, float, float, float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> DequantizeAc(Vector512<int> quantized, Vector512<float> inverseWeight, float step, float unitBias, float numerator)
        => (AdjustBias(Vector512.ConvertToSingle(quantized), unitBias, numerator) * inverseWeight) * Vector512.Create(step);
}
