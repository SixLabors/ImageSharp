// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

/// <summary>
/// Implements an algorithm to alter the pixels of an image via resampling transforms.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
public interface IResamplingTransformImageProcessor<TPixel> : IImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <summary>
    /// Applies a resampling transform with the given sampler.
    /// </summary>
    /// <typeparam name="TResampler">The type of sampler.</typeparam>
    /// <param name="sampler">The sampler to use.</param>
    void ApplyTransform<TResampler>(in TResampler sampler)
        where TResampler : struct, IResampler;

    /// <summary>
    /// Applies a resampling transform with a SIMD-vectorized sampler.
    /// </summary>
    /// <typeparam name="TResampler">The type of vectorized sampler.</typeparam>
    /// <param name="sampler">The vectorized sampler to use.</param>
    void ApplyVectorizedTransform<TResampler>(in TResampler sampler)
        where TResampler : struct, IVectorizedResampler
        => this.ApplyTransform(in sampler);
}
