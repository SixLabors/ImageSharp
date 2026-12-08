// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics.Tensors;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Decoder;

/// <summary>
/// Produces the eight noise strengths of a frame: estimated from the image, or simulated for a photographic ISO value.
/// </summary>
/// <remarks>
/// The estimation follows the libjxl rules. Flat 8x8 blocks are selected by a patch self-similarity score. Their Laplacian
/// response gives the noise level at their mean intensity, and a scaled conjugate gradient fit turns these levels into the
/// eight strengths. <see cref="JxlNoise"/> reads the values that this type produces.
/// </remarks>
internal static class JxlNoiseEncoder
{
    /// <summary>
    /// The number of strengths in the noise table.
    /// </summary>
    public const int StrengthCount = 8;

    /// <summary>
    /// The strength denominator. Each ten-bit field holds units of 1/1024.
    /// </summary>
    private const float NoisePrecision = 1024F;

    /// <summary>
    /// The largest strength that rounds to the largest ten-bit field.
    /// </summary>
    private const float MaximumStrength = 1023.4999F / NoisePrecision;

    /// <summary>
    /// The smallest Butteraugli distance with default noise estimation.
    /// </summary>
    private const float MinimumDistance = 99F;

    /// <summary>
    /// The side of the estimation blocks.
    /// </summary>
    private const int BlockSize = 8;

    /// <summary>
    /// The number of window positions of the self-similarity score: 5 columns times 4 rows.
    /// </summary>
    private const int SadCount = 20;

    /// <summary>
    /// The number of window columns of the self-similarity score.
    /// </summary>
    private const int SadColumns = 5;

    /// <summary>
    /// The number of window rows of the self-similarity score.
    /// </summary>
    private const int SadRows = 4;

    /// <summary>
    /// The number of bins of the score histogram.
    /// </summary>
    private const int BinCount = 256;

    /// <summary>
    /// The largest mean fit error of a kept strength table.
    /// </summary>
    private const double MaximumFitError = 1e-3;

    /// <summary>
    /// The smallest strength that makes the decoder add noise.
    /// </summary>
    private const float MinimumStrength = 1e-3F;

    /// <summary>
    /// Gets a value indicating whether libjxl estimates noise for these settings.
    /// </summary>
    /// <param name="modular">Whether the frame uses modular encoding.</param>
    /// <param name="distance">The Butteraugli distance.</param>
    /// <returns><see langword="true"/> for VarDCT frames with a distance of at least 99.</returns>
    /// <remarks>
    /// The default libjxl threshold of 99 makes estimation rare. The noise option of libjxl can force it on or off,
    /// and a photon-noise ISO or a manual table replaces it in both frame encodings. Streaming, JPEG reconstruction
    /// and DC frames never estimate noise.
    /// </remarks>
    public static bool IsEnabled(bool modular, float distance) => !modular && distance >= MinimumDistance;

    /// <summary>
    /// Estimates the noise strengths of an XYB frame.
    /// </summary>
    /// <param name="colors">The X, Y and B planes.</param>
    /// <param name="size">The frame size padded to complete 8x8 blocks, the size that libjxl uses.</param>
    /// <param name="distance">The Butteraugli distance. Small distances reduce the strengths.</param>
    /// <param name="strengths">The destination of the eight strengths. It is cleared when the frame gets no noise.</param>
    /// <param name="allocator">The allocator for the scratch planes.</param>
    /// <param name="cancellationToken">The token checked between block rows.</param>
    /// <returns><see langword="true"/> when a strength exceeds the decoder activation threshold.</returns>
    public static bool Estimate(
        ReadOnlySpan<Buffer2D<float>> colors,
        Size size,
        float distance,
        Span<float> strengths,
        MemoryAllocator allocator,
        CancellationToken cancellationToken)
    {
        strengths[..StrengthCount].Clear();
        int blockColumns = size.Width / BlockSize;
        int blockRows = size.Height / BlockSize;
        int blockCount = blockColumns * blockRows;
        if (blockCount == 0)
        {
            // libjxl gets an empty histogram with mode zero, and a zero threshold gives no noise.
            return false;
        }

        // Full noise starts at distance 1.6. libjxl ramps it from 25% at distance 1 and uses full noise below distance 1.
        float qualityCoefficient = 1F;
        float rampUp = (distance - 1F) / .6F;
        if (rampUp < 1F)
        {
            qualityCoefficient = .25F + (.75F * rampUp);
        }

        if (rampUp < 0F)
        {
            qualityCoefficient = 1F;
        }

        // The model uses the channel 0.5 * (X + Y). Eight extra columns let the vector score windows load past the last block.
        int averageWidth = blockColumns * BlockSize;
        using Buffer2D<float> average = allocator.Allocate2D<float>(averageWidth + BlockSize, blockRows * BlockSize, AllocationOptions.Clean);
        for (int y = 0; y < blockRows * BlockSize; y++)
        {
            // The shared tensor operator computes (Y + X) * 0.5 in vector lanes, the scalar equation of libjxl.
            TensorPrimitives.AddMultiply(
                colors[1].DangerousGetRowSpan(y)[..averageWidth],
                colors[0].DangerousGetRowSpan(y)[..averageWidth],
                .5F,
                average.DangerousGetRowSpan(y)[..averageWidth]);
        }

        using IMemoryOwner<float> scoreOwner = allocator.Allocate<float>(blockCount);
        using IMemoryOwner<int> histogramOwner = allocator.Allocate<int>(BinCount, AllocationOptions.Clean);
        Span<float> scores = scoreOwner.Memory.Span[..blockCount];
        Span<int> histogram = histogramOwner.Memory.Span[..BinCount];
        InlineArray24<float> sadStorage = default;
        Span<float> sad = sadStorage;
        for (int blockY = 0; blockY < blockRows; blockY++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int blockX = 0; blockX < blockColumns; blockX++)
            {
                float score = GetSelfSimilarityScore(average, blockX * BlockSize, blockY * BlockSize, sad[..SadCount]);
                scores[(blockY * blockColumns) + blockX] = score;
                histogram[Math.Clamp((int)(score * BinCount), 0, BinCount - 1)]++;
            }
        }

        // The most common score is taken as the score of flat blocks. A large threshold means a strong texture pattern,
        // which the model would mistake for noise.
        int mode = 0;
        for (int i = 0; i < BinCount; i++)
        {
            if (histogram[i] > histogram[mode])
            {
                mode = i;
            }
        }

        float threshold = (float)mode / BinCount;
        if (threshold > .15F || threshold <= 0F)
        {
            return false;
        }

        using IMemoryOwner<NoiseLevel> levelOwner = allocator.Allocate<NoiseLevel>(blockCount);
        Span<NoiseLevel> levels = levelOwner.Memory.Span;
        InlineArray128<float> paddedStorage = default;
        Span<float> padded = paddedStorage;
        int levelCount = 0;
        for (int blockY = 0; blockY < blockRows; blockY++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int blockX = 0; blockX < blockColumns; blockX++)
            {
                if (scores[(blockY * blockColumns) + blockX] <= threshold)
                {
                    levels[levelCount++] = GetNoiseLevel(average, blockX * BlockSize, blockY * BlockSize, padded);
                }
            }
        }

        if (levelCount == 0)
        {
            // libjxl divides by zero here. The NaN table that results has no active strength, which is the same result.
            return false;
        }

        return FitStrengths(levels[..levelCount], qualityCoefficient * 1.4F, strengths);
    }

    /// <summary>
    /// Computes the noise strengths of a camera sensor at a photographic ISO value.
    /// </summary>
    /// <param name="width">The full frame width.</param>
    /// <param name="height">The full frame height.</param>
    /// <param name="iso">The positive ISO value.</param>
    /// <param name="strengths">The destination of the eight strengths.</param>
    /// <remarks>
    /// The model is a 35 mm sensor with a daylight spectrum. Its noise is the quadrature sum of read noise, photon shot noise
    /// and photo response nonuniformity, converted to XYB through the derivative of the opsin cube root at each intensity.
    /// The eight points cover XYB intensities (0, 2i / 6, 2i / 6). The float arithmetic follows libjxl.
    /// </remarks>
    public static void SimulatePhotonNoise(int width, int height, float iso, Span<float> strengths)
    {
        // Photons per lux second and square micrometer, effective quantum efficiency, response nonuniformity,
        // read noise in electrons, and the 36 mm x 24 mm sensor area in square micrometers.
        const float photonsPerLuxSecond = 11260F;
        const float quantumEfficiency = .20F;
        const float responseNonuniformity = .005F;
        const float readNoise = 3F;
        const float sensorArea = 36000F * 24000;
        float bias = -KnownXybTransforms.Iso18181.Biases.Y;
        float biasCubeRoot = Numerics.Cbrt(bias);

        // The ISO value gives the exposure of 18% gray: H = 10 lux seconds / ISO.
        float exposure18 = 10 / iso;
        float pixelArea = sensorArea / ((long)width * height);
        float electrons18 = quantumEfficiency * photonsPerLuxSecond * exposure18 * pixelArea;
        float normalization = .22F * MathF.Sqrt((1F / 128F * (1F / 128F)) + (1F / 128F * (1F / 128F)) + (2F * 127F / 128F * (2F * 127F / 128F))) * 1.13F;
        for (int i = 0; i < StrengthCount; i++)
        {
            float scaledIndex = i / (StrengthCount - 2F);
            float intensity = 2 * scaledIndex;
            float shifted = intensity + biasCubeRoot;
            float linear = MathF.Max(0F, (shifted * shifted * shifted) - bias);
            float electrons = electrons18 * (linear / .18F);
            float scaledResponse = responseNonuniformity * electrons;
            float noise = MathF.Sqrt((readNoise * readNoise) + electrons + (scaledResponse * scaledResponse));
            float linearNoise = noise * (.18F / electrons18);
            float cubeRoot = Numerics.Cbrt(linear + bias);
            float opsinDerivative = (1F / 3) / (cubeRoot * cubeRoot);
            strengths[i] = Math.Clamp(linearNoise * opsinDerivative / normalization, 0F, MaximumStrength);
        }
    }

    /// <summary>
    /// Converts the strengths to the ten-bit fields of the frame header.
    /// </summary>
    /// <param name="strengths">The eight nonnegative strengths, each at most 1023.4999 / 1024.</param>
    /// <param name="fields">The destination of the eight fields. Each one is written with ten bits, in table order.</param>
    public static void GetFields(ReadOnlySpan<float> strengths, Span<uint> fields)
    {
        for (int i = 0; i < StrengthCount; i++)
        {
            fields[i] = (uint)MathF.Round(strengths[i] * NoisePrecision, MidpointRounding.AwayFromZero);
        }
    }

    /// <summary>
    /// Computes the self-similarity score of one 8x8 block.
    /// </summary>
    /// <param name="average">The padded 0.5 * (X + Y) plane.</param>
    /// <param name="x">The block left column.</param>
    /// <param name="y">The block top row.</param>
    /// <param name="sad">Scratch for the 20 window sums.</param>
    /// <returns>The mean of the 10 smallest window sums.</returns>
    /// <remarks>
    /// The center 3-wide, 4-high patch starts at offset (2, 2). It is compared with the 20 patches at offsets 0 through 4
    /// horizontally and 0 through 3 vertically. Like rank order absolute distance, only the smaller half of the sums counts.
    /// </remarks>
    private static float GetSelfSimilarityScore(Buffer2D<float> average, int x, int y, Span<float> sad)
    {
        if (Vector256.IsHardwareAccelerated)
        {
            // One Vector256 holds the sums of the eight window columns 0 through 7 of one window row. Lanes 5 through 7
            // read the padding and are discarded. For each center sample, the window samples of all columns are one
            // contiguous load. Each lane adds its 12 terms in the scalar order, so every kept lane equals the scalar sum.
            InlineArray8<float> laneStorage = default;
            Span<float> lanes = laneStorage;
            for (int windowY = 0; windowY < SadRows; windowY++)
            {
                Vector256<float> sum = Vector256<float>.Zero;
                for (int cy = 0; cy < SadRows; cy++)
                {
                    ref float window = ref MemoryMarshal.GetReference(average.DangerousGetRowSpan(y + windowY + cy));
                    ReadOnlySpan<float> center = average.DangerousGetRowSpan(y + 2 + cy);
                    for (int cx = 0; cx < 3; cx++)
                    {
                        sum += Vector256.Abs(Vector256.Create(center[x + 2 + cx]) - Vector256.LoadUnsafe(ref window, (nuint)(x + cx)));
                    }
                }

                sum.CopyTo(lanes);
                lanes[..SadColumns].CopyTo(sad.Slice(windowY * SadColumns, SadColumns));
            }
        }
        else
        {
            for (int windowY = 0; windowY < SadRows; windowY++)
            {
                for (int windowX = 0; windowX < SadColumns; windowX++)
                {
                    float sum = 0;
                    for (int cy = 0; cy < SadRows; cy++)
                    {
                        ReadOnlySpan<float> window = average.DangerousGetRowSpan(y + windowY + cy);
                        ReadOnlySpan<float> center = average.DangerousGetRowSpan(y + 2 + cy);
                        for (int cx = 0; cx < 3; cx++)
                        {
                            sum += MathF.Abs(center[x + 2 + cx] - window[x + windowX + cx]);
                        }
                    }

                    sad[(windowY * SadColumns) + windowX] = sum;
                }
            }
        }

        // The rank selection of 20 values is scalar. The smaller half is added in sorted order, as in libjxl.
        sad.Sort();
        float total = 0;
        for (int i = 0; i < SadCount / 2; i++)
        {
            total += sad[i];
        }

        return total / (SadCount / 2);
    }

    /// <summary>
    /// Computes the mean intensity and the mean absolute Laplacian response of one 8x8 block.
    /// </summary>
    /// <param name="average">The padded 0.5 * (X + Y) plane.</param>
    /// <param name="x">The block left column.</param>
    /// <param name="y">The block top row.</param>
    /// <param name="padded">Scratch for the eight block rows with one mirrored sample on each side.</param>
    /// <returns>The noise level at the block intensity.</returns>
    /// <remarks>
    /// The 3x3 Laplacian has center 5, edges -1 and corners -0.25. Outside the block, each sample is mirrored about the
    /// edge sample, without repeating it. Both sums add samples in row-major order, as in libjxl, so they use scalar adds.
    /// </remarks>
    private static NoiseLevel GetNoiseLevel(Buffer2D<float> average, int x, int y, Span<float> padded)
    {
        // Each padded row is [s1, s0, s1, ..., s7, s6]: the block row with its mirrored neighbors.
        const int paddedWidth = BlockSize + 2;
        float mean = 0;
        for (int row = 0; row < BlockSize; row++)
        {
            ReadOnlySpan<float> source = average.DangerousGetRowSpan(y + row).Slice(x, BlockSize);
            Span<float> target = padded.Slice(row * paddedWidth, paddedWidth);
            source.CopyTo(target[1..]);
            target[0] = source[1];
            target[BlockSize + 1] = source[BlockSize - 2];
            foreach (float value in source)
            {
                mean += value;
            }
        }

        mean /= BlockSize * BlockSize;
        float level = 0;
        InlineArray8<float> filteredStorage = default;
        Span<float> filtered = filteredStorage;
        for (int row = 0; row < BlockSize; row++)
        {
            ReadOnlySpan<float> above = padded.Slice((row == 0 ? 1 : row - 1) * paddedWidth, paddedWidth);
            ReadOnlySpan<float> middle = padded.Slice(row * paddedWidth, paddedWidth);
            ReadOnlySpan<float> below = padded.Slice((row == BlockSize - 1 ? BlockSize - 2 : row + 1) * paddedWidth, paddedWidth);
            if (Vector256.IsHardwareAccelerated)
            {
                // One Vector256 holds the eight block columns. The loads at offsets 0, 1 and 2 give the left, center and
                // right samples of every lane. The nine products are added in the scalar order of rows, then columns.
                Vector256<float> sum = (Vector256.Create(above) * -.25F) + (Vector256.Create(above[1..]) * -1F) + (Vector256.Create(above[2..]) * -.25F);
                sum = sum + (Vector256.Create(middle) * -1F) + (Vector256.Create(middle[1..]) * 5F) + (Vector256.Create(middle[2..]) * -1F);
                sum = sum + (Vector256.Create(below) * -.25F) + (Vector256.Create(below[1..]) * -1F) + (Vector256.Create(below[2..]) * -.25F);
                Vector256.Abs(sum).CopyTo(filtered);
            }
            else
            {
                for (int column = 0; column < BlockSize; column++)
                {
                    float sum = (above[column] * -.25F) + (above[column + 1] * -1F) + (above[column + 2] * -.25F);
                    sum = sum + (middle[column] * -1F) + (middle[column + 1] * 5F) + (middle[column + 2] * -1F);
                    sum = sum + (below[column] * -.25F) + (below[column + 1] * -1F) + (below[column + 2] * -.25F);
                    filtered[column] = MathF.Abs(sum);
                }
            }

            foreach (float value in filtered)
            {
                level += value;
            }
        }

        return new NoiseLevel(mean, level / (BlockSize * BlockSize));
    }

    /// <summary>
    /// Fits the eight strengths to the measured noise levels.
    /// </summary>
    /// <param name="levels">The measured levels.</param>
    /// <param name="multiplier">The quality coefficient times 1.4.</param>
    /// <param name="strengths">The destination of the strengths.</param>
    /// <returns><see langword="true"/> when the fit is good and a strength exceeds the activation threshold.</returns>
    /// <remarks>
    /// The loss is the asymmetric squared error of the piecewise linear table at each level, with weight 1.1 above the level,
    /// plus 0.005 * levelCount times the squared differences of neighbor strengths. The optimizer is the scaled conjugate
    /// gradient method of Moller (Neural Networks 6, 1993, pp. 525-533), started at the mean level, with 40 iterations at most.
    /// It works on eight doubles, so it is scalar code.
    /// </remarks>
    private static bool FitStrengths(ReadOnlySpan<NoiseLevel> levels, float multiplier, Span<float> strengths)
    {
        const double sigma0 = .0001;
        const double lambdaMinimum = 1e-15;
        const double lambdaMaximum = 1e15;
        const double gradientThreshold = 1e-8 * 1e-8;
        const int maximumIterations = 40;

        float average = 0;
        foreach (NoiseLevel level in levels)
        {
            average += level.Level;
        }

        average /= levels.Length;
        InlineArray8<double> wStorage = default;
        InlineArray8<double> candidateStorage = default;
        InlineArray8<double> gradientStorage = default;
        InlineArray8<double> trialGradientStorage = default;
        InlineArray8<double> previousGradientStorage = default;
        InlineArray8<double> directionStorage = default;
        InlineArray8<double> stepStorage = default;
        Span<double> w = wStorage;
        Span<double> candidate = candidateStorage;
        Span<double> gradient = gradientStorage;
        Span<double> trialGradient = trialGradientStorage;
        Span<double> previousGradient = previousGradientStorage;
        Span<double> direction = directionStorage;
        Span<double> step = stepStorage;
        w.Fill(average);

        // The loss function returns the negative gradient. The names follow Moller: r is the negative gradient,
        // p the search direction, lambda the scale and delta the comparison of actual and predicted reduction.
        double loss = ComputeLoss(levels, w, gradient, false);
        gradient.CopyTo(previousGradient);
        gradient.CopyTo(direction);
        double lambda = 1;
        double directionSquared = 0;
        double curvature = 0;
        double slope = 0;
        bool success = true;
        int successCount = 0;
        for (int iteration = 0; iteration < maximumIterations; iteration++)
        {
            if (success)
            {
                slope = -Dot(direction, gradient);
                if (slope >= 0)
                {
                    gradient.CopyTo(direction);
                    slope = -Dot(direction, gradient);
                }

                directionSquared = Dot(direction, direction);
                double sigma = sigma0 / Math.Sqrt(directionSquared);
                AddScaled(w, sigma, direction, step);
                ComputeLoss(levels, step, trialGradient, false);
                curvature = 0;
                for (int i = 0; i < StrengthCount; i++)
                {
                    curvature += direction[i] * (gradient[i] - trialGradient[i]);
                }

                curvature /= sigma;
            }

            double scaledCurvature = curvature + (lambda * directionSquared);
            if (scaledCurvature <= 0)
            {
                scaledCurvature = lambda * directionSquared;
                lambda -= curvature / directionSquared;
            }

            double alpha = -slope / scaledCurvature;
            AddScaled(w, alpha, direction, candidate);
            double candidateLoss = ComputeLoss(levels, candidate, trialGradient, false);
            double delta = 2.0 * (candidateLoss - loss) / (alpha * slope);
            success = delta >= 0;
            if (success)
            {
                successCount++;
                candidate.CopyTo(w);
                gradient.CopyTo(previousGradient);
                trialGradient.CopyTo(gradient);
                loss = candidateLoss;
                if (Dot(gradient, gradient) <= gradientThreshold)
                {
                    break;
                }
            }

            if (delta < .25)
            {
                lambda = Math.Min(4.0 * lambda, lambdaMaximum);
            }
            else if (delta > .75)
            {
                lambda = Math.Max(.25 * lambda, lambdaMinimum);
            }

            if (successCount % StrengthCount == 0)
            {
                gradient.CopyTo(direction);
                lambda = 1;
            }
            else if (success)
            {
                double beta = 0;
                for (int i = 0; i < StrengthCount; i++)
                {
                    beta += (previousGradient[i] - gradient[i]) * gradient[i];
                }

                beta /= slope;
                for (int i = 0; i < StrengthCount; i++)
                {
                    direction[i] = (beta * direction[i]) + gradient[i];
                }
            }
        }

        // Scale for the quality, then clamp to the ten-bit range. The double-to-float conversion before the clamp follows libjxl.
        for (int i = 0; i < StrengthCount; i++)
        {
            w[i] = Math.Clamp((float)(w[i] * multiplier), 0F, MaximumStrength);
        }

        // A poor approximation gives no noise at all.
        if (ComputeLoss(levels, w, trialGradient, true) / levels.Length > MaximumFitError)
        {
            return false;
        }

        bool hasAny = false;
        for (int i = 0; i < StrengthCount; i++)
        {
            strengths[i] = (float)w[i];
            hasAny |= MathF.Abs(strengths[i]) > MinimumStrength;
        }

        return hasAny;
    }

    /// <summary>
    /// Computes the fit loss and its negative gradient.
    /// </summary>
    /// <param name="levels">The measured levels.</param>
    /// <param name="w">The eight strengths.</param>
    /// <param name="negativeGradient">The destination of the negative gradient.</param>
    /// <param name="skipRegularization">Whether to omit the smoothness term.</param>
    /// <returns>The loss.</returns>
    /// <remarks>The mixed float and double arithmetic follows libjxl.</remarks>
    private static double ComputeLoss(ReadOnlySpan<NoiseLevel> levels, ReadOnlySpan<double> w, Span<double> negativeGradient, bool skipRegularization)
    {
        const double regularization = .005;
        const double asymmetry = 1.1;
        double loss = 0;
        negativeGradient[..StrengthCount].Clear();
        foreach (NoiseLevel level in levels)
        {
            // The table index scale is 6: intensity 1 maps to point 6, and point 7 extends the last interval.
            float scaled = MathF.Max(0F, level.Intensity * (StrengthCount - 2));
            int index = (int)MathF.Truncate(scaled);
            float fraction = scaled - index;
            if (scaled >= StrengthCount - 1)
            {
                index = StrengthCount - 2;
                fraction = 1F;
            }

            double lowWeight = 1F - fraction;
            double value = (w[index] * lowWeight) + (w[index + 1] * fraction);
            double distance = value - level.Level;
            double weight = distance > 0 ? asymmetry : 1;
            loss += weight * distance * distance;
            negativeGradient[index] -= weight * lowWeight * distance;
            negativeGradient[index + 1] -= weight * fraction * distance;
        }

        if (skipRegularization)
        {
            return loss;
        }

        for (int i = 0; i + 1 < StrengthCount; i++)
        {
            double difference = w[i] - w[i + 1];
            loss += regularization * levels.Length * difference * difference;
            negativeGradient[i] -= regularization * difference * levels.Length;
            negativeGradient[i + 1] += regularization * difference * levels.Length;
        }

        return loss;
    }

    /// <summary>
    /// Computes the dot product of two eight-element vectors in index order.
    /// </summary>
    /// <param name="first">The first vector.</param>
    /// <param name="second">The second vector.</param>
    /// <returns>The sum of the products.</returns>
    private static double Dot(ReadOnlySpan<double> first, ReadOnlySpan<double> second)
    {
        double sum = 0;
        for (int i = 0; i < StrengthCount; i++)
        {
            sum += first[i] * second[i];
        }

        return sum;
    }

    /// <summary>
    /// Computes origin + scale * direction for eight elements.
    /// </summary>
    /// <param name="origin">The origin.</param>
    /// <param name="scale">The step scale.</param>
    /// <param name="direction">The direction.</param>
    /// <param name="destination">The destination.</param>
    private static void AddScaled(ReadOnlySpan<double> origin, double scale, ReadOnlySpan<double> direction, Span<double> destination)
    {
        for (int i = 0; i < StrengthCount; i++)
        {
            destination[i] = origin[i] + (scale * direction[i]);
        }
    }

    /// <summary>
    /// Holds the noise level measured in one flat block.
    /// </summary>
    private readonly struct NoiseLevel
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="NoiseLevel"/> struct.
        /// </summary>
        /// <param name="intensity">The mean 0.5 * (X + Y) of the block.</param>
        /// <param name="level">The mean absolute Laplacian response of the block.</param>
        public NoiseLevel(float intensity, float level)
        {
            this.Intensity = intensity;
            this.Level = level;
        }

        /// <summary>
        /// Gets the mean 0.5 * (X + Y) of the block.
        /// </summary>
        public float Intensity { get; }

        /// <summary>
        /// Gets the mean absolute Laplacian response of the block.
        /// </summary>
        public float Level { get; }
    }
}
