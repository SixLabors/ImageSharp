// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics.Tensors;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Butteraugli;

/// <summary>
/// Compares images with the butteraugli psychovisual metric. The comparator keeps the analysis of one reference image
/// and compares it with any number of distorted images of the same size.
/// </summary>
/// <remarks>
/// <para>
/// The inputs are planar linear sRGB images: one plane each for red, green and blue. The input value one is
/// <see cref="JxlButteraugliParameters.IntensityTarget"/> nits. The output is a difference map with one value per pixel,
/// and a score, which is the largest value of the map. An image narrower or shorter than eight pixels gives a zero map.
/// </para>
/// <para>
/// The comparison follows the reference encoder: the same constants, the same order of operations and single-precision math,
/// with double precision only where the reference uses it. A fused multiply-add of the reference maps to <c>MultiplyAddEstimate</c>,
/// and a separate multiply and add stays separate. The difference map is the sum of the full-resolution map and the
/// half-resolution map, as in the reference encoder.
/// </para>
/// </remarks>
internal sealed partial class JxlButteraugliComparator : IDisposable
{
    /// <summary>
    /// The smallest width and height that the comparator analyzes. Smaller images give a zero map.
    /// </summary>
    private const int MinimumSize = 8;

    /// <summary>
    /// The Malta weight of the medium-frequency Y channel.
    /// </summary>
    private const double MediumFrequencyMaltaWeight = 37.0819870399;

    /// <summary>
    /// The Malta norm of the medium-frequency Y channel.
    /// </summary>
    private const double MediumFrequencyMaltaNorm = 130262059.556;

    /// <summary>
    /// The Malta weight of the medium-frequency X channel.
    /// </summary>
    private const double MediumFrequencyMaltaWeightX = 8246.75321353;

    /// <summary>
    /// The Malta norm of the medium-frequency X channel.
    /// </summary>
    private const double MediumFrequencyMaltaNormX = 1009002.70582;

    /// <summary>
    /// The Malta weight of the high-frequency Y channel.
    /// </summary>
    private const double HighFrequencyMaltaWeight = 18.7237414387;

    /// <summary>
    /// The Malta norm of the high-frequency Y channel.
    /// </summary>
    private const double HighFrequencyMaltaNorm = 4498534.45232;

    /// <summary>
    /// The Malta weight of the high-frequency X channel.
    /// </summary>
    private const double HighFrequencyMaltaWeightX = 6923.99476109;

    /// <summary>
    /// The Malta norm of the high-frequency X channel.
    /// </summary>
    private const double HighFrequencyMaltaNormX = 8051.15833247;

    /// <summary>
    /// The Malta weight of the ultra-high-frequency Y channel.
    /// </summary>
    private const double UltraHighFrequencyMaltaWeight = 1.10039032555;

    /// <summary>
    /// The Malta norm of the ultra-high-frequency Y channel.
    /// </summary>
    private const double UltraHighFrequencyMaltaNorm = 71.7800275169;

    /// <summary>
    /// The Malta weight of the ultra-high-frequency X channel.
    /// </summary>
    private const double UltraHighFrequencyMaltaWeightX = 173.5;

    /// <summary>
    /// The Malta norm of the ultra-high-frequency X channel.
    /// </summary>
    private const double UltraHighFrequencyMaltaNormX = 5.0;

    /// <summary>
    /// The weight of the asymmetric squared difference of the high-frequency X channel.
    /// </summary>
    private const double HighFrequencyWeightX = 400.0;

    /// <summary>
    /// The weight of the asymmetric squared difference of the high-frequency Y channel.
    /// The high-frequency B channel has no weight, because the comparison has no high-frequency B plane.
    /// </summary>
    private const double HighFrequencyWeightY = 1.50815703118;

    /// <summary>
    /// The weight of the squared difference of the medium-frequency X channel.
    /// </summary>
    private const double MediumFrequencyWeightX = 2150.0;

    /// <summary>
    /// The weight of the squared difference of the medium-frequency Y channel.
    /// </summary>
    private const double MediumFrequencyWeightY = 10.6195433239;

    /// <summary>
    /// The weight of the squared difference of the medium-frequency B channel.
    /// </summary>
    private const double MediumFrequencyWeightB = 16.2176043152;

    /// <summary>
    /// The weight of the squared difference of the low-frequency X channel.
    /// </summary>
    private const double LowFrequencyWeightX = 29.2353797994;

    /// <summary>
    /// The weight of the squared difference of the low-frequency Y channel.
    /// </summary>
    private const double LowFrequencyWeightY = 0.844626970982;

    /// <summary>
    /// The weight of the squared difference of the low-frequency B channel.
    /// </summary>
    private const double LowFrequencyWeightB = 0.703646627719;

    /// <summary>
    /// The analysis at full resolution, or <see langword="null"/> when the image is smaller than <see cref="MinimumSize"/>.
    /// </summary>
    private readonly Level? level;

    /// <summary>
    /// The analysis at half resolution, or <see langword="null"/> when the half-resolution image is smaller than <see cref="MinimumSize"/>.
    /// </summary>
    private readonly HalfResolution? half;

    /// <summary>
    /// Initializes a new instance of the <see cref="JxlButteraugliComparator"/> class and analyzes the reference image.
    /// </summary>
    /// <param name="allocator">The allocator of the working planes. The comparator keeps the planes until it is disposed.</param>
    /// <param name="red">The red plane of the reference image, in linear sRGB.</param>
    /// <param name="green">The green plane of the reference image, in linear sRGB. It has the size of <paramref name="red"/>.</param>
    /// <param name="blue">The blue plane of the reference image, in linear sRGB. It has the size of <paramref name="red"/>.</param>
    /// <param name="parameters">The comparison settings.</param>
    public JxlButteraugliComparator(
        MemoryAllocator allocator,
        Buffer2D<float> red,
        Buffer2D<float> green,
        Buffer2D<float> blue,
        JxlButteraugliParameters parameters)
    {
        this.Width = red.Width;
        this.Height = red.Height;
        if (this.Width < MinimumSize || this.Height < MinimumSize)
        {
            return;
        }

        try
        {
            this.level = new Level(allocator, red, green, blue, parameters);

            // The half-resolution size rounds up. The reference encoder adds its map only when both sides are at least eight pixels.
            int halfWidth = (this.Width + 1) / 2;
            int halfHeight = (this.Height + 1) / 2;
            if (halfWidth >= MinimumSize && halfHeight >= MinimumSize)
            {
                this.half = new HalfResolution(allocator, red, green, blue, parameters);
            }
        }
        catch
        {
            // The caller gets no instance to dispose. If the half-resolution analysis fails, this constructor disposes the full-resolution analysis.
            this.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets the width of the reference image.
    /// </summary>
    public int Width { get; }

    /// <summary>
    /// Gets the height of the reference image.
    /// </summary>
    public int Height { get; }

    /// <summary>
    /// Converts a butteraugli score to a fuzzy class value that is continuous at the class boundary.
    /// </summary>
    /// <param name="score">The butteraugli score.</param>
    /// <returns>The class value: 2 for a perfect match, 1 at the quality boundary and 0 for a bad match.</returns>
    public static double FuzzyClass(double score)
    {
        const double fuzzyWidthUp = 4.8;
        const double fuzzyWidthDown = 4.8;
        const double maximum = 2.0;
        const double scaler = .7777;
        double value;
        if (score < 1D)
        {
            // The value goes from [1, 2] to [0, 1], then to [scaler, 2].
            value = maximum / (1D + Numerics.Exp((float)((score - 1D) * fuzzyWidthDown)));
            value -= 1D;
            value *= 2D - scaler;
            value += scaler;
        }
        else
        {
            // The value goes to [0, scaler].
            value = maximum / (1D + Numerics.Exp((float)((score - 1D) * fuzzyWidthUp)));
            value *= scaler;
        }

        return value;
    }

    /// <summary>
    /// Finds the butteraugli score that gives a fuzzy class value. This is the inverse of <see cref="FuzzyClass"/>.
    /// </summary>
    /// <param name="seek">The class value, from 0 (bad) to 2 (good).</param>
    /// <returns>The score.</returns>
    public static double FuzzyInverse(double seek)
    {
        // A binary search: the class value falls when the score rises.
        double position = 0D;
        for (double range = 1D; range >= 1E-10; range *= .5)
        {
            double current = FuzzyClass(position);
            if (current < seek)
            {
                position -= range;
            }
            else
            {
                position += range;
            }
        }

        return position;
    }

    /// <summary>
    /// Compares a distorted image with the reference image.
    /// </summary>
    /// <param name="red">The red plane of the distorted image, in linear sRGB. It has the size of the reference image.</param>
    /// <param name="green">The green plane of the distorted image, in linear sRGB. It has the size of the reference image.</param>
    /// <param name="blue">The blue plane of the distorted image, in linear sRGB. It has the size of the reference image.</param>
    /// <param name="diffmap">The difference map with one value per pixel. It has the size of the reference image.</param>
    /// <returns>The butteraugli score, which is the largest value of the difference map.</returns>
    public float Compare(Buffer2D<float> red, Buffer2D<float> green, Buffer2D<float> blue, Buffer2D<float> diffmap)
    {
        if (this.level is null)
        {
            diffmap.Clear(0F);
            return 0F;
        }

        this.level.ComputeDiffmap(red, green, blue, diffmap);
        if (this.half is not null)
        {
            this.half.ComputeDiffmap(red, green, blue);
            AddSupersampled(this.half.Diffmap, diffmap);
        }

        return GetScore(diffmap);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        this.level?.Dispose();
        this.half?.Dispose();
    }

    /// <summary>
    /// Gets the score of a difference map, which is the largest value of the map and not less than zero.
    /// </summary>
    /// <param name="diffmap">The difference map.</param>
    /// <returns>The score.</returns>
    private static float GetScore(Buffer2D<float> diffmap)
    {
        // The maximum does not depend on the order, so the SIMD reduction of each row gives the scalar result.
        float score = 0F;
        for (int y = 0; y < diffmap.Height; y++)
        {
            score = MathF.Max(score, TensorPrimitives.Max(diffmap.DangerousGetRowSpan(y)));
        }

        return score;
    }

    /// <summary>
    /// Holds the half-resolution analysis and its working planes.
    /// </summary>
    private sealed class HalfResolution : IDisposable
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="HalfResolution"/> class and analyzes the subsampled reference image.
        /// </summary>
        /// <param name="allocator">The allocator of the working planes.</param>
        /// <param name="red">The full-resolution red plane of the reference image.</param>
        /// <param name="green">The full-resolution green plane of the reference image.</param>
        /// <param name="blue">The full-resolution blue plane of the reference image.</param>
        /// <param name="parameters">The comparison settings.</param>
        public HalfResolution(MemoryAllocator allocator, Buffer2D<float> red, Buffer2D<float> green, Buffer2D<float> blue, JxlButteraugliParameters parameters)
        {
            int width = (red.Width + 1) / 2;
            int height = (red.Height + 1) / 2;
            try
            {
                this.Red = allocator.Allocate2D<float>(width, height, true);
                this.Green = allocator.Allocate2D<float>(width, height, true);
                this.Blue = allocator.Allocate2D<float>(width, height, true);
                this.Diffmap = allocator.Allocate2D<float>(width, height, true);

                // Only the Level constructor reads the subsampled reference planes. Then the same planes hold each subsampled distorted image.
                SubSample(red, this.Red);
                SubSample(green, this.Green);
                SubSample(blue, this.Blue);
                this.Level = new Level(allocator, this.Red, this.Green, this.Blue, parameters);
            }
            catch
            {
                // The caller gets no instance to dispose. Thus this constructor disposes the planes that it allocated before the failure.
                this.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Gets the red plane of the subsampled image.
        /// </summary>
        public Buffer2D<float> Red { get; }

        /// <summary>
        /// Gets the green plane of the subsampled image.
        /// </summary>
        public Buffer2D<float> Green { get; }

        /// <summary>
        /// Gets the blue plane of the subsampled image.
        /// </summary>
        public Buffer2D<float> Blue { get; }

        /// <summary>
        /// Gets the half-resolution difference map of the last comparison.
        /// </summary>
        public Buffer2D<float> Diffmap { get; }

        /// <summary>
        /// Gets the half-resolution analysis.
        /// </summary>
        public Level Level { get; }

        /// <summary>
        /// Subsamples a distorted image and computes its half-resolution difference map into <see cref="Diffmap"/>.
        /// </summary>
        /// <param name="red">The full-resolution red plane of the distorted image.</param>
        /// <param name="green">The full-resolution green plane of the distorted image.</param>
        /// <param name="blue">The full-resolution blue plane of the distorted image.</param>
        public void ComputeDiffmap(Buffer2D<float> red, Buffer2D<float> green, Buffer2D<float> blue)
        {
            SubSample(red, this.Red);
            SubSample(green, this.Green);
            SubSample(blue, this.Blue);
            this.Level.ComputeDiffmap(this.Red, this.Green, this.Blue, this.Diffmap);
        }

        /// <inheritdoc/>
        /// <remarks>
        /// A failed constructor also calls this method, so a member can be <see langword="null"/>.
        /// </remarks>
        public void Dispose()
        {
            this.Level?.Dispose();
            this.Red?.Dispose();
            this.Green?.Dispose();
            this.Blue?.Dispose();
            this.Diffmap?.Dispose();
        }
    }
}
