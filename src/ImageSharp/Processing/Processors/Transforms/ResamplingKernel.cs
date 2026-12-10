// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics.Tensors;
using System.Runtime.CompilerServices;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

/// <summary>
/// Describes the source samples and weights for one axis of a resampling filter.
/// </summary>
internal readonly struct ResamplingKernel
{
    private readonly double center;

    /// <summary>
    /// Initializes a new instance of the <see cref="ResamplingKernel"/> struct.
    /// </summary>
    /// <param name="center">The filter center, with source sample centers at integer positions.</param>
    /// <param name="radius">The filter radius in source coordinates.</param>
    /// <param name="first">The first sample in the source region.</param>
    /// <param name="last">The last sample in the source region.</param>
    /// <param name="snapToInteger">Whether to round endpoints that are within the resize tolerance of an integer.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ResamplingKernel(double center, double radius, int first, int last, bool snapToInteger)
    {
        this.center = center;

        // Include the sample centers inside the filter support. Resize snaps endpoints
        // so that positions with the same fractional part can share a cached kernel.
        double left = Math.Max(first, center - radius);
        double right = Math.Min(last, center + radius);
        this.Start = (int)(snapToInteger ? TolerantMath.Default.Ceiling(left) : Math.Ceiling(left));
        this.End = (int)(snapToInteger ? TolerantMath.Default.Floor(right) : Math.Floor(right));
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ResamplingKernel"/> struct from single-precision bounds.
    /// </summary>
    /// <param name="center">The filter center in single precision, with source sample centers at integer positions.</param>
    /// <param name="radius">The filter radius in source coordinates.</param>
    /// <param name="first">The first sample in the source region.</param>
    /// <param name="last">The last sample in the source region.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ResamplingKernel(float center, float radius, int first, int last)
    {
        this.center = center;

        // Compute the clipped tap interval in single precision when snap-to-integer is not needed.
        // This avoids double conversions and double rounding instructions per pixel in filtered transforms.
        float left = MathF.Max(first, center - radius);
        float right = MathF.Min(last, center + radius);
        this.Start = (int)MathF.Ceiling(left);
        this.End = (int)MathF.Floor(right);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ResamplingKernel"/> struct without clipping to source bounds.
    /// </summary>
    /// <param name="center">The filter center in single precision, with source sample centers at integer positions.</param>
    /// <param name="radius">The filter radius in source coordinates.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ResamplingKernel(float center, float radius)
    {
        this.center = center;
        this.Start = (int)MathF.Ceiling(center - radius);
        this.End = (int)MathF.Floor(center + radius);
    }

    /// <summary>
    /// Gets the filter center in source sample-center coordinates.
    /// </summary>
    public double Center => this.center;

    /// <summary>
    /// Gets the first source sample inside the kernel.
    /// </summary>
    public int Start { get; }

    /// <summary>
    /// Gets the number of source samples inside the kernel.
    /// </summary>
    public int Length => this.End < this.Start ? 0 : this.End - this.Start + 1;

    /// <summary>
    /// Gets the last source sample inside the kernel.
    /// </summary>
    private int End { get; }

    /// <summary>
    /// Creates a kernel at an output pixel on a resize grid.
    /// </summary>
    /// <param name="index">The output index relative to the destination rectangle.</param>
    /// <param name="ratio">The source length divided by the destination length.</param>
    /// <param name="radius">The kernel radius in source samples.</param>
    /// <param name="sourceLength">The source length along this axis.</param>
    /// <returns>The kernel with indices relative to the source rectangle.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ResamplingKernel AtResizePosition(int index, double ratio, double radius, int sourceLength)
        => new(((index + 0.5D) * ratio) - 0.5D, radius, 0, sourceLength - 1, true);

    /// <summary>
    /// Evaluates the filter at the source sample centers in this kernel.
    /// </summary>
    /// <typeparam name="TResampler">The resampler type.</typeparam>
    /// <param name="sampler">The filter kernel.</param>
    /// <param name="scale">The filter scale in source coordinates.</param>
    /// <param name="weights">One weight per source sample.</param>
    /// <param name="normalize">Whether to scale the weights to a sum of one.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void FillWeights<TResampler>(in TResampler sampler, double scale, Span<float> weights, bool normalize)
        where TResampler : struct, IResampler
    {
        float sum = this.WriteWeights(in sampler, scale, weights, normalize);
        if (normalize && sum > 0F)
        {
            TensorPrimitives.Divide(weights, sum, weights);
        }
    }

    /// <summary>
    /// Stores the filter weights and optionally sums them in source order.
    /// </summary>
    /// <typeparam name="TResampler">The resampler type.</typeparam>
    /// <param name="sampler">The filter kernel.</param>
    /// <param name="scale">The filter scale in source coordinates.</param>
    /// <param name="weights">One weight per source sample.</param>
    /// <param name="sumWeights">Whether to calculate the weight sum.</param>
    /// <returns>The weight sum, or zero when the caller does not need it.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float WriteWeights<TResampler>(in TResampler sampler, double scale, Span<float> weights, bool sumWeights)
        where TResampler : struct, IResampler
    {
        int start = this.Start;
        double center = this.center;

        // Hoist scale == 1 and sumWeights outside the loop and iterate over weights.Length
        // so the JIT eliminates span bounds checks and per-tap branches.
        if (scale == 1D)
        {
            if (sumWeights)
            {
                float sum = 0F;
                for (int i = 0; i < weights.Length; i++)
                {
                    float value = sampler.GetValue((float)((start + i) - center));
                    sum += value;
                    weights[i] = value;
                }

                return sum;
            }

            for (int i = 0; i < weights.Length; i++)
            {
                weights[i] = sampler.GetValue((float)((start + i) - center));
            }

            return 0F;
        }

        if (sumWeights)
        {
            float sum = 0F;
            for (int i = 0; i < weights.Length; i++)
            {
                float value = sampler.GetValue((float)(((start + i) - center) / scale));
                sum += value;
                weights[i] = value;
            }

            return sum;
        }

        for (int i = 0; i < weights.Length; i++)
        {
            weights[i] = sampler.GetValue((float)(((start + i) - center) / scale));
        }

        return 0F;
    }

    /// <summary>
    /// Evaluates the filter at one source sample center.
    /// </summary>
    /// <typeparam name="TResampler">The resampler type.</typeparam>
    /// <param name="sampler">The filter kernel.</param>
    /// <param name="scale">The filter scale in source coordinates.</param>
    /// <param name="sample">The source sample index.</param>
    /// <returns>The unnormalized filter weight.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float GetWeight<TResampler>(in TResampler sampler, double scale, int sample)
        where TResampler : struct, IResampler
    {
        double distance = sample - this.center;
        return sampler.GetValue((float)(scale == 1D ? distance : distance / scale));
    }

    /// <summary>
    /// Gets the divisor for weights evaluated without a weight buffer.
    /// </summary>
    /// <typeparam name="TResampler">The resampler type.</typeparam>
    /// <param name="sampler">The filter kernel.</param>
    /// <param name="scale">The filter scale in source coordinates.</param>
    /// <param name="normalize">Whether to normalize weights with a positive sum.</param>
    /// <returns>The sum of the weights if it is positive and normalization is requested. Otherwise, one.</returns>
    public float GetWeightDivisor<TResampler>(in TResampler sampler, double scale, bool normalize)
        where TResampler : struct, IResampler
    {
        if (!normalize)
        {
            return 1F;
        }

        // Use the same addition order as FillWeights.
        float sum = 0F;
        for (int i = 0; i < this.Length; i++)
        {
            sum += this.GetWeight(in sampler, scale, this.Start + i);
        }

        return sum > 0F ? sum : 1F;
    }
}
