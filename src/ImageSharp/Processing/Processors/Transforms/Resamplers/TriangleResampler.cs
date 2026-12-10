// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

/// <summary>
/// The function implements the triangle (bilinear) algorithm.
/// Bilinear interpolation can be used where perfect image transformation with pixel matching is impossible,
/// so that one can calculate and assign appropriate intensity values to pixels.
/// </summary>
public readonly struct TriangleResampler : IResampler, IResamplerOperator
{
    /// <inheritdoc/>
    public float Radius => 1;

    /// <inheritdoc/>
    [MethodImpl(InliningOptions.ShortMethod)]
    public float GetValue(float x)
    {
        x = MathF.Abs(x);

        if (x < 1F)
        {
            return 1F - x;
        }

        return 0F;
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    Vector128<float> IResamplerOperator.GetValue(Vector128<float> x)
        => Vector128.Max(Vector128<float>.Zero, Vector128<float>.One - Vector128.Abs(x));

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    Vector256<float> IResamplerOperator.GetValue(Vector256<float> x)
        => Vector256.Max(Vector256<float>.Zero, Vector256<float>.One - Vector256.Abs(x));

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    Vector512<float> IResamplerOperator.GetValue(Vector512<float> x)
        => Vector512.Max(Vector512<float>.Zero, Vector512<float>.One - Vector512.Abs(x));

    /// <inheritdoc/>
    [MethodImpl(InliningOptions.ShortMethod)]
    public void ApplyTransform<TPixel>(IResamplingTransformImageProcessor<TPixel> processor)
        where TPixel : unmanaged, IPixel<TPixel>
        => processor.ApplyTransform(in this);

    /// <inheritdoc/>
    [MethodImpl(InliningOptions.ShortMethod)]
    void IResamplerOperator.ApplyTransform<TPixel>(TransformProcessor<TPixel> processor)
        => processor.ApplyTransformOperator(in this);
}
