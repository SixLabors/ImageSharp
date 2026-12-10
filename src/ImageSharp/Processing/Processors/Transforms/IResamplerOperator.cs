// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

/// <summary>
/// Evaluates a resampling kernel across SIMD lanes.
/// </summary>
/// <remarks>
/// Built-in weighted resamplers implement this interface. Transform and resize processors evaluate
/// filter weights across multiple taps or pixels in parallel. Custom <see cref="IResampler"/>
/// implementations evaluate through <see cref="IResampler.GetValue(float)"/>.
/// </remarks>
internal interface IResamplerOperator : IResampler
{
    /// <summary>
    /// Evaluates the resampling kernel for four distances.
    /// </summary>
    /// <param name="x">The four sample distances.</param>
    /// <returns>The four filter weights.</returns>
    Vector128<float> GetValue(Vector128<float> x);

    /// <summary>
    /// Evaluates the resampling kernel for eight distances.
    /// </summary>
    /// <param name="x">The eight sample distances.</param>
    /// <returns>The eight filter weights.</returns>
    Vector256<float> GetValue(Vector256<float> x);

    /// <summary>
    /// Evaluates the resampling kernel for sixteen distances.
    /// </summary>
    /// <param name="x">The sixteen sample distances.</param>
    /// <returns>The sixteen filter weights.</returns>
    Vector512<float> GetValue(Vector512<float> x);

    /// <summary>
    /// Applies a resampling transform on <paramref name="processor"/> with this concrete operator type.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="processor">The transform processor to dispatch to.</param>
    void ApplyTransform<TPixel>(TransformProcessor<TPixel> processor)
        where TPixel : unmanaged, IPixel<TPixel>;
}
