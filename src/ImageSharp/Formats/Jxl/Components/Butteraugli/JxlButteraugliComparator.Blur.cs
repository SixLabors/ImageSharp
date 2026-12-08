// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Butteraugli;

/// <content>
/// Blurs the planes with the separable Gaussian kernels of the comparison.
/// </content>
internal sealed partial class JxlButteraugliComparator
{
    /// <summary>
    /// The center, distance-one and distance-two weights of the opsin blur: a Gaussian with sigma 1.2 and radius 2,
    /// normalized to a sum of one. The weights come from <see cref="BlurKernel"/>, whose scaled weights start at the outer tap.
    /// </summary>
    private static readonly Vector3 OpsinWeights = CreateOpsinWeights();

    /// <summary>
    /// The blur that separates the low frequencies from XYB.
    /// </summary>
    private static readonly BlurKernel LowFrequencyKernel = new(7.15593339443F);

    /// <summary>
    /// The blur that separates the medium frequencies from the low-frequency residual.
    /// </summary>
    private static readonly BlurKernel HighFrequencyKernel = new(3.22489901262F);

    /// <summary>
    /// The blur that separates the high frequencies from the medium-frequency residual.
    /// </summary>
    private static readonly BlurKernel UltraHighFrequencyKernel = new(1.56416327805F);

    /// <summary>
    /// The blur of the masking planes.
    /// </summary>
    private static readonly BlurKernel MaskKernel = new(2.7F);

    /// <summary>
    /// Blurs a working plane with a separable truncated Gaussian. Near the borders, the kernel drops the taps outside the image
    /// and renormalizes the remaining weights.
    /// </summary>
    /// <remarks>
    /// The reference does a horizontal pass that writes a transposed image and then the same pass on the transposed image.
    /// This method does the same two passes without the transposes: a horizontal pass and then a vertical pass.
    /// Each output value uses the same taps, weights and order of additions, so the values are the same.
    /// </remarks>
    /// <param name="input">The input plane. It can be <paramref name="output"/>.</param>
    /// <param name="kernel">The kernel.</param>
    /// <param name="temp">The horizontal pass output. It is not <paramref name="input"/> or <paramref name="output"/>.</param>
    /// <param name="output">The output plane.</param>
    private static void Blur(Buffer2D<float> input, BlurKernel kernel, Buffer2D<float> temp, Buffer2D<float> output)
    {
        int width = input.Width;
        int height = input.Height;
        int radius = kernel.Radius;
        Span<float> source = input.DangerousGetSingleSpan();
        Span<float> horizontal = temp.DangerousGetSingleSpan();
        Span<float> destination = output.DangerousGetSingleSpan();

        // Horizontal pass. One run over the whole plane applies the interior formula to every position from column radius on.
        // The run also writes the border columns of the rows below with taps from two rows, but the border pass then overwrites
        // every border column. One long run has one remainder for the whole plane instead of one per row.
        if (width > 2 * radius)
        {
            ref float horizontalStart = ref MemoryMarshal.GetReference(horizontal);
            ConvolveRun(ref MemoryMarshal.GetReference(source), ref Unsafe.Add(ref horizontalStart, (nuint)radius), (width * height) - (2 * radius), 1, kernel);
        }

        ConvolveBorderColumns(source, horizontal, width, height, kernel);

        // Vertical pass. The interior rows form one run with a step of one row.
        if (height > 2 * radius)
        {
            ref float destinationStart = ref MemoryMarshal.GetReference(destination);
            ref float output0 = ref Unsafe.Add(ref destinationStart, (nuint)(radius * width));
            ConvolveRun(ref MemoryMarshal.GetReference(horizontal), ref output0, (height - (2 * radius)) * width, (nuint)width, kernel);
        }

        ConvolveBorderRows(horizontal, destination, width, height, kernel);
    }

    /// <summary>
    /// Applies the interior formula of a symmetric kernel to a run of outputs.
    /// </summary>
    /// <remarks>
    /// Output i reads the inputs at i + (tap times step) for each tap from 0 through 2 times radius, so input tap 0 of output 0 is
    /// at <paramref name="input"/>. The formula multiplies each sum of two mirrored taps by the scaled weight, adds pair i to
    /// accumulator i mod 4, and then adds the center product and the accumulators from left to right. This is the reference order.
    /// </remarks>
    /// <param name="input">The first input tap of the first output.</param>
    /// <param name="output">The first output.</param>
    /// <param name="count">The number of outputs.</param>
    /// <param name="step">The distance between two taps.</param>
    /// <param name="kernel">The kernel. Its radius is at least three.</param>
    private static void ConvolveRun(ref float input, ref float output, int count, nuint step, BlurKernel kernel)
    {
        ReadOnlySpan<float> weights = kernel.ScaledWeights;
        ref float weight = ref MemoryMarshal.GetReference(weights);
        int radius = kernel.Radius;
        nuint diameter = (nuint)(2 * radius) * step;
        nuint centerOffset = (nuint)radius * step;
        float weight0 = weights[0];
        float weight1 = weights[1];
        float weight2 = weights[2];
        float weight3 = radius >= 4 ? weights[3] : 0F;
        float centerWeight = weights[radius];
        int i = 0;

        // Each lane computes one output. Tap t of the lane is at offset t times step from the first tap of the lane,
        // so one unaligned load per tap gives the taps of consecutive outputs. The lane math is the scalar formula.
        // Pairs 0 through 3 start the four accumulators. The loop adds four more pairs per step, one to each accumulator,
        // and the last one to three pairs go to accumulators 0, 1 and 2. So pair t always goes to accumulator t mod 4.
        // Pair 3 has weight zero when the radius is less than four, and its accumulator is then not added.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint vectors = count.Vector512Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector512<float>.Count)
            {
                ref float first = ref Unsafe.Add(ref input, (nuint)i);
                Vector512<float> sum0 = ConvolvePair(Vector512<float>.Zero, ref first, 0, diameter, weight0);
                Vector512<float> sum1 = ConvolvePair(Vector512<float>.Zero, ref first, step, diameter - step, weight1);
                Vector512<float> sum2 = ConvolvePair(Vector512<float>.Zero, ref first, 2 * step, diameter - (2 * step), weight2);
                Vector512<float> sum3 = ConvolvePair(Vector512<float>.Zero, ref first, 3 * step, diameter - (3 * step), weight3);
                int tap = 4;
                for (; tap + 4 <= radius; tap += 4)
                {
                    nuint left = (nuint)tap * step;
                    ref float tapWeight = ref Unsafe.Add(ref weight, (nuint)tap);
                    sum0 = ConvolvePair(sum0, ref first, left, diameter - left, tapWeight);
                    left += step;
                    sum1 = ConvolvePair(sum1, ref first, left, diameter - left, Unsafe.Add(ref tapWeight, (nuint)1));
                    left += step;
                    sum2 = ConvolvePair(sum2, ref first, left, diameter - left, Unsafe.Add(ref tapWeight, (nuint)2));
                    left += step;
                    sum3 = ConvolvePair(sum3, ref first, left, diameter - left, Unsafe.Add(ref tapWeight, (nuint)3));
                }

                if (tap < radius)
                {
                    nuint left = (nuint)tap * step;
                    sum0 = ConvolvePair(sum0, ref first, left, diameter - left, Unsafe.Add(ref weight, (nuint)tap));
                }

                if (tap + 1 < radius)
                {
                    nuint left = (nuint)(tap + 1) * step;
                    sum1 = ConvolvePair(sum1, ref first, left, diameter - left, Unsafe.Add(ref weight, (nuint)(tap + 1)));
                }

                if (tap + 2 < radius)
                {
                    nuint left = (nuint)(tap + 2) * step;
                    sum2 = ConvolvePair(sum2, ref first, left, diameter - left, Unsafe.Add(ref weight, (nuint)(tap + 2)));
                }

                Vector512<float> result = (((Vector512.LoadUnsafe(ref first, centerOffset) * Vector512.Create(centerWeight)) + sum0) + sum1) + sum2;
                if (radius >= 4)
                {
                    result += sum3;
                }

                result.StoreUnsafe(ref output, (nuint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint vectors = (count - i).Vector256Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector256<float>.Count)
            {
                ref float first = ref Unsafe.Add(ref input, (nuint)i);
                Vector256<float> sum0 = ConvolvePair(Vector256<float>.Zero, ref first, 0, diameter, weight0);
                Vector256<float> sum1 = ConvolvePair(Vector256<float>.Zero, ref first, step, diameter - step, weight1);
                Vector256<float> sum2 = ConvolvePair(Vector256<float>.Zero, ref first, 2 * step, diameter - (2 * step), weight2);
                Vector256<float> sum3 = ConvolvePair(Vector256<float>.Zero, ref first, 3 * step, diameter - (3 * step), weight3);
                int tap = 4;
                for (; tap + 4 <= radius; tap += 4)
                {
                    nuint left = (nuint)tap * step;
                    ref float tapWeight = ref Unsafe.Add(ref weight, (nuint)tap);
                    sum0 = ConvolvePair(sum0, ref first, left, diameter - left, tapWeight);
                    left += step;
                    sum1 = ConvolvePair(sum1, ref first, left, diameter - left, Unsafe.Add(ref tapWeight, (nuint)1));
                    left += step;
                    sum2 = ConvolvePair(sum2, ref first, left, diameter - left, Unsafe.Add(ref tapWeight, (nuint)2));
                    left += step;
                    sum3 = ConvolvePair(sum3, ref first, left, diameter - left, Unsafe.Add(ref tapWeight, (nuint)3));
                }

                if (tap < radius)
                {
                    nuint left = (nuint)tap * step;
                    sum0 = ConvolvePair(sum0, ref first, left, diameter - left, Unsafe.Add(ref weight, (nuint)tap));
                }

                if (tap + 1 < radius)
                {
                    nuint left = (nuint)(tap + 1) * step;
                    sum1 = ConvolvePair(sum1, ref first, left, diameter - left, Unsafe.Add(ref weight, (nuint)(tap + 1)));
                }

                if (tap + 2 < radius)
                {
                    nuint left = (nuint)(tap + 2) * step;
                    sum2 = ConvolvePair(sum2, ref first, left, diameter - left, Unsafe.Add(ref weight, (nuint)(tap + 2)));
                }

                Vector256<float> result = (((Vector256.LoadUnsafe(ref first, centerOffset) * Vector256.Create(centerWeight)) + sum0) + sum1) + sum2;
                if (radius >= 4)
                {
                    result += sum3;
                }

                result.StoreUnsafe(ref output, (nuint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint vectors = (count - i).Vector128Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector128<float>.Count)
            {
                ref float first = ref Unsafe.Add(ref input, (nuint)i);
                Vector128<float> sum0 = ConvolvePair(Vector128<float>.Zero, ref first, 0, diameter, weight0);
                Vector128<float> sum1 = ConvolvePair(Vector128<float>.Zero, ref first, step, diameter - step, weight1);
                Vector128<float> sum2 = ConvolvePair(Vector128<float>.Zero, ref first, 2 * step, diameter - (2 * step), weight2);
                Vector128<float> sum3 = ConvolvePair(Vector128<float>.Zero, ref first, 3 * step, diameter - (3 * step), weight3);
                int tap = 4;
                for (; tap + 4 <= radius; tap += 4)
                {
                    nuint left = (nuint)tap * step;
                    ref float tapWeight = ref Unsafe.Add(ref weight, (nuint)tap);
                    sum0 = ConvolvePair(sum0, ref first, left, diameter - left, tapWeight);
                    left += step;
                    sum1 = ConvolvePair(sum1, ref first, left, diameter - left, Unsafe.Add(ref tapWeight, (nuint)1));
                    left += step;
                    sum2 = ConvolvePair(sum2, ref first, left, diameter - left, Unsafe.Add(ref tapWeight, (nuint)2));
                    left += step;
                    sum3 = ConvolvePair(sum3, ref first, left, diameter - left, Unsafe.Add(ref tapWeight, (nuint)3));
                }

                if (tap < radius)
                {
                    nuint left = (nuint)tap * step;
                    sum0 = ConvolvePair(sum0, ref first, left, diameter - left, Unsafe.Add(ref weight, (nuint)tap));
                }

                if (tap + 1 < radius)
                {
                    nuint left = (nuint)(tap + 1) * step;
                    sum1 = ConvolvePair(sum1, ref first, left, diameter - left, Unsafe.Add(ref weight, (nuint)(tap + 1)));
                }

                if (tap + 2 < radius)
                {
                    nuint left = (nuint)(tap + 2) * step;
                    sum2 = ConvolvePair(sum2, ref first, left, diameter - left, Unsafe.Add(ref weight, (nuint)(tap + 2)));
                }

                Vector128<float> result = (((Vector128.LoadUnsafe(ref first, centerOffset) * Vector128.Create(centerWeight)) + sum0) + sum1) + sum2;
                if (radius >= 4)
                {
                    result += sum3;
                }

                result.StoreUnsafe(ref output, (nuint)i);
            }
        }

        for (; i < count; i++)
        {
            ref float first = ref Unsafe.Add(ref input, (nuint)i);
            float sum0 = ConvolvePair(0F, ref first, 0, diameter, weight0);
            float sum1 = ConvolvePair(0F, ref first, step, diameter - step, weight1);
            float sum2 = ConvolvePair(0F, ref first, 2 * step, diameter - (2 * step), weight2);
            float sum3 = ConvolvePair(0F, ref first, 3 * step, diameter - (3 * step), weight3);
            int tap = 4;
            for (; tap + 4 <= radius; tap += 4)
            {
                nuint left = (nuint)tap * step;
                ref float tapWeight = ref Unsafe.Add(ref weight, (nuint)tap);
                sum0 = ConvolvePair(sum0, ref first, left, diameter - left, tapWeight);
                left += step;
                sum1 = ConvolvePair(sum1, ref first, left, diameter - left, Unsafe.Add(ref tapWeight, (nuint)1));
                left += step;
                sum2 = ConvolvePair(sum2, ref first, left, diameter - left, Unsafe.Add(ref tapWeight, (nuint)2));
                left += step;
                sum3 = ConvolvePair(sum3, ref first, left, diameter - left, Unsafe.Add(ref tapWeight, (nuint)3));
            }

            if (tap < radius)
            {
                nuint left = (nuint)tap * step;
                sum0 = ConvolvePair(sum0, ref first, left, diameter - left, Unsafe.Add(ref weight, (nuint)tap));
            }

            if (tap + 1 < radius)
            {
                nuint left = (nuint)(tap + 1) * step;
                sum1 = ConvolvePair(sum1, ref first, left, diameter - left, Unsafe.Add(ref weight, (nuint)(tap + 1)));
            }

            if (tap + 2 < radius)
            {
                nuint left = (nuint)(tap + 2) * step;
                sum2 = ConvolvePair(sum2, ref first, left, diameter - left, Unsafe.Add(ref weight, (nuint)(tap + 2)));
            }

            float result = (((Unsafe.Add(ref first, centerOffset) * centerWeight) + sum0) + sum1) + sum2;
            if (radius >= 4)
            {
                result += sum3;
            }

            Unsafe.Add(ref output, (nuint)i) = result;
        }
    }

    /// <summary>
    /// Adds one symmetric tap pair of the convolution to an accumulator: sum + (input[left] + input[right]) * weight.
    /// </summary>
    /// <param name="sum">The accumulator.</param>
    /// <param name="first">The first tap of the output.</param>
    /// <param name="left">The offset of the left tap.</param>
    /// <param name="right">The offset of the right tap.</param>
    /// <param name="weight">The weight of the pair.</param>
    /// <returns>The new accumulator.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float ConvolvePair(float sum, ref float first, nuint left, nuint right, float weight)
        => sum + ((Unsafe.Add(ref first, left) + Unsafe.Add(ref first, right)) * weight);

    /// <summary>
    /// Adds one symmetric tap pair of the convolution to the accumulator of each lane with the scalar formula.
    /// Lane x reads the taps at first + x + left and first + x + right.
    /// </summary>
    /// <param name="sum">The accumulators.</param>
    /// <param name="first">The first tap of the first lane.</param>
    /// <param name="left">The offset of the left tap.</param>
    /// <param name="right">The offset of the right tap.</param>
    /// <param name="weight">The weight of the pair.</param>
    /// <returns>The new accumulators.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> ConvolvePair(Vector128<float> sum, ref float first, nuint left, nuint right, float weight)
        => sum + ((Vector128.LoadUnsafe(ref first, left) + Vector128.LoadUnsafe(ref first, right)) * Vector128.Create(weight));

    /// <inheritdoc cref="ConvolvePair(Vector128{float}, ref float, nuint, nuint, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> ConvolvePair(Vector256<float> sum, ref float first, nuint left, nuint right, float weight)
        => sum + ((Vector256.LoadUnsafe(ref first, left) + Vector256.LoadUnsafe(ref first, right)) * Vector256.Create(weight));

    /// <inheritdoc cref="ConvolvePair(Vector128{float}, ref float, nuint, nuint, float)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> ConvolvePair(Vector512<float> sum, ref float first, nuint left, nuint right, float weight)
        => sum + ((Vector512.LoadUnsafe(ref first, left) + Vector512.LoadUnsafe(ref first, right)) * Vector512.Create(weight));

    /// <summary>
    /// Applies the horizontal border formula to the columns within one radius of the left and right edges.
    /// </summary>
    /// <param name="source">The input plane.</param>
    /// <param name="destination">The output plane.</param>
    /// <param name="width">The plane width.</param>
    /// <param name="height">The plane height.</param>
    /// <param name="kernel">The kernel.</param>
    private static void ConvolveBorderColumns(ReadOnlySpan<float> source, Span<float> destination, int width, int height, BlurKernel kernel)
    {
        // A narrow plane has no interior. Then the right border starts after the left border, so no column is computed twice.
        int radius = kernel.Radius;
        int leftEnd = Math.Min(width, radius);
        int rightStart = Math.Max(leftEnd, width > radius ? width - radius : 0);
        for (int x = 0; x < leftEnd; x++)
        {
            ConvolveBorderColumn(source, destination, width, height, kernel, x);
        }

        for (int x = rightStart; x < width; x++)
        {
            ConvolveBorderColumn(source, destination, width, height, kernel, x);
        }
    }

    /// <summary>
    /// Applies the horizontal border formula to one column: the taps inside the image, divided by the sum of their weights.
    /// </summary>
    /// <param name="source">The input plane.</param>
    /// <param name="destination">The output plane.</param>
    /// <param name="width">The plane width.</param>
    /// <param name="height">The plane height.</param>
    /// <param name="kernel">The kernel.</param>
    /// <param name="x">The column.</param>
    private static void ConvolveBorderColumn(ReadOnlySpan<float> source, Span<float> destination, int width, int height, BlurKernel kernel, int x)
    {
        ReadOnlySpan<float> weights = kernel.Weights;
        int radius = kernel.Radius;
        int first = Math.Max(0, x - radius);
        int last = Math.Min(width - 1, x + radius);
        float total = 0F;
        for (int j = first; j <= last; j++)
        {
            total += weights[j - x + radius];
        }

        float scale = 1F / total;
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<float> row = source.Slice(y * width, width);
            float sum = 0F;
            for (int j = first; j <= last; j++)
            {
                sum += row[j] * weights[j - x + radius];
            }

            destination[(y * width) + x] = sum * scale;
        }
    }

    /// <summary>
    /// Applies the vertical border formula to the rows within one radius of the top and bottom edges.
    /// </summary>
    /// <param name="source">The horizontal pass output.</param>
    /// <param name="destination">The output plane.</param>
    /// <param name="width">The plane width.</param>
    /// <param name="height">The plane height.</param>
    /// <param name="kernel">The kernel.</param>
    private static void ConvolveBorderRows(ReadOnlySpan<float> source, Span<float> destination, int width, int height, BlurKernel kernel)
    {
        // A short plane has no interior. Then the bottom border starts after the top border, so no row is computed twice.
        int radius = kernel.Radius;
        int topEnd = Math.Min(height, radius);
        int bottomStart = Math.Max(topEnd, height > radius ? height - radius : 0);
        for (int y = 0; y < topEnd; y++)
        {
            ConvolveBorderRow(source, destination, width, height, kernel, y);
        }

        for (int y = bottomStart; y < height; y++)
        {
            ConvolveBorderRow(source, destination, width, height, kernel, y);
        }
    }

    /// <summary>
    /// Applies the vertical border formula to one row: the taps inside the image, divided by the sum of their weights.
    /// </summary>
    /// <param name="source">The horizontal pass output.</param>
    /// <param name="destination">The output plane.</param>
    /// <param name="width">The plane width.</param>
    /// <param name="height">The plane height.</param>
    /// <param name="kernel">The kernel.</param>
    /// <param name="y">The row.</param>
    private static void ConvolveBorderRow(ReadOnlySpan<float> source, Span<float> destination, int width, int height, BlurKernel kernel, int y)
    {
        ReadOnlySpan<float> weights = kernel.Weights;
        int radius = kernel.Radius;
        int first = Math.Max(0, y - radius);
        int last = Math.Min(height - 1, y + radius);
        float total = 0F;
        for (int j = first; j <= last; j++)
        {
            total += weights[j - y + radius];
        }

        float scale = 1F / total;
        ref float input = ref MemoryMarshal.GetReference(source);
        ref float output = ref Unsafe.Add(ref MemoryMarshal.GetReference(destination), (nuint)(y * width));
        int x = 0;

        // Each lane computes one column. The lane adds the products of the rows first through last in order, from zero,
        // and then multiplies by the scale. This is the scalar formula.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint vectors = width.Vector512Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, x += Vector512<float>.Count)
            {
                Vector512<float> sum = Vector512<float>.Zero;
                for (int j = first; j <= last; j++)
                {
                    sum += Vector512.LoadUnsafe(ref input, (nuint)((j * width) + x)) * Vector512.Create(weights[j - y + radius]);
                }

                (sum * Vector512.Create(scale)).StoreUnsafe(ref output, (nuint)x);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint vectors = (width - x).Vector256Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, x += Vector256<float>.Count)
            {
                Vector256<float> sum = Vector256<float>.Zero;
                for (int j = first; j <= last; j++)
                {
                    sum += Vector256.LoadUnsafe(ref input, (nuint)((j * width) + x)) * Vector256.Create(weights[j - y + radius]);
                }

                (sum * Vector256.Create(scale)).StoreUnsafe(ref output, (nuint)x);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint vectors = (width - x).Vector128Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, x += Vector128<float>.Count)
            {
                Vector128<float> sum = Vector128<float>.Zero;
                for (int j = first; j <= last; j++)
                {
                    sum += Vector128.LoadUnsafe(ref input, (nuint)((j * width) + x)) * Vector128.Create(weights[j - y + radius]);
                }

                (sum * Vector128.Create(scale)).StoreUnsafe(ref output, (nuint)x);
            }
        }

        for (; x < width; x++)
        {
            float sum = 0F;
            for (int j = first; j <= last; j++)
            {
                sum += Unsafe.Add(ref input, (nuint)((j * width) + x)) * weights[j - y + radius];
            }

            Unsafe.Add(ref output, (nuint)x) = sum * scale;
        }
    }

    /// <summary>
    /// Creates the separable weights of the opsin blur.
    /// </summary>
    /// <returns>The center, distance-one and distance-two weights.</returns>
    private static Vector3 CreateOpsinWeights()
    {
        ReadOnlySpan<float> weights = new BlurKernel(1.2F).ScaledWeights;
        return new Vector3(weights[2], weights[1], weights[0]);
    }

    /// <summary>
    /// Holds the weights of a truncated Gaussian blur.
    /// </summary>
    private sealed class BlurKernel
    {
        /// <summary>
        /// The weights of all taps, before normalization.
        /// </summary>
        private readonly float[] weights;

        /// <summary>
        /// The weights of taps 0 through radius, divided by the sum of all weights.
        /// </summary>
        private readonly float[] scaledWeights;

        /// <summary>
        /// Initializes a new instance of the <see cref="BlurKernel"/> class.
        /// </summary>
        /// <param name="sigma">The standard deviation of the Gaussian.</param>
        public BlurKernel(float sigma)
        {
            // The kernel stops at 2.25 sigma, with a radius of at least one. The single-precision product is truncated.
            const float accuracy = 2.25F;
            double scaler = -1D / (2D * sigma * sigma);
            int radius = Math.Max(1, (int)(accuracy * MathF.Abs(sigma)));
            this.weights = new float[(2 * radius) + 1];
            for (int i = -radius; i <= radius; i++)
            {
                this.weights[i + radius] = Numerics.Exp((float)(scaler * i * i));
            }

            float total = 0F;
            foreach (float weight in this.weights)
            {
                total += weight;
            }

            float scale = 1F / total;
            this.scaledWeights = new float[radius + 1];
            for (int i = 0; i <= radius; i++)
            {
                this.scaledWeights[i] = this.weights[i] * scale;
            }
        }

        /// <summary>
        /// Gets the radius. The kernel has 2 times radius plus 1 taps.
        /// </summary>
        public int Radius => this.scaledWeights.Length - 1;

        /// <summary>
        /// Gets the weights of all taps, before normalization. The border formula normalizes the taps inside the image.
        /// </summary>
        public ReadOnlySpan<float> Weights => this.weights;

        /// <summary>
        /// Gets the weights of taps 0 through radius, divided by the sum of all weights. The interior formula uses them.
        /// </summary>
        public ReadOnlySpan<float> ScaledWeights => this.scaledWeights;
    }
}
