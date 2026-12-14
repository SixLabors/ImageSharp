// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

/// <summary>
/// Encapsulates a SIMD-vectorized interpolation algorithm for resampling images.
/// </summary>
public interface IVectorizedResampler : IResampler
{
    /// <summary>
    /// Evaluates the resampling kernel for four sample distances.
    /// </summary>
    /// <param name="x">The four sample distances.</param>
    /// <returns>The four filter weights.</returns>
    Vector128<float> GetValue(Vector128<float> x);

    /// <summary>
    /// Evaluates the resampling kernel for eight sample distances.
    /// </summary>
    /// <param name="x">The eight sample distances.</param>
    /// <returns>The eight filter weights.</returns>
    Vector256<float> GetValue(Vector256<float> x);

    /// <summary>
    /// Evaluates the resampling kernel for sixteen sample distances.
    /// </summary>
    /// <param name="x">The sixteen sample distances.</param>
    /// <returns>The sixteen filter weights.</returns>
    Vector512<float> GetValue(Vector512<float> x);
}
