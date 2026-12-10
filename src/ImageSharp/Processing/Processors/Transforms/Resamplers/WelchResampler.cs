// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

/// <summary>
/// The function implements the welch algorithm.
/// <see href="https://usage.imagemagick.org/filter/"/>
/// </summary>
public readonly struct WelchResampler : IResampler, IResamplerOperator
{
    /// <inheritdoc/>
    public float Radius => 3;

    /// <inheritdoc/>
    [MethodImpl(InliningOptions.ShortMethod)]
    public float GetValue(float x)
    {
        x = MathF.Abs(x);

        if (x < 3F)
        {
            return Numerics.SinC(x) * (1F - (x * x / 9F));
        }

        return 0F;
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    Vector128<float> IResamplerOperator.GetValue(Vector128<float> x)
    {
        // Evaluate sinc(|x|) * (1 - x^2 / 9) and clamp weights outside the radius-3 support to zero.
        Vector128<float> ax = Vector128.Abs(x);
        Vector128<float> window = Vector128.MultiplyAddEstimate(ax * ax, Vector128.Create(-1F / 9F), Vector128<float>.One);
        Vector128<float> value = Vector128_.SinC(ax) * window;
        return Vector128.ConditionalSelect(Vector128.LessThan(ax, Vector128.Create(3F)), value, Vector128<float>.Zero);
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    Vector256<float> IResamplerOperator.GetValue(Vector256<float> x)
    {
        // Evaluate sinc(|x|) * (1 - x^2 / 9) and clamp weights outside the radius-3 support to zero.
        Vector256<float> ax = Vector256.Abs(x);
        Vector256<float> window = Vector256.MultiplyAddEstimate(ax * ax, Vector256.Create(-1F / 9F), Vector256<float>.One);
        Vector256<float> value = Vector256_.SinC(ax) * window;
        return Vector256.ConditionalSelect(Vector256.LessThan(ax, Vector256.Create(3F)), value, Vector256<float>.Zero);
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    Vector512<float> IResamplerOperator.GetValue(Vector512<float> x)
    {
        // Evaluate sinc(|x|) * (1 - x^2 / 9) and clamp weights outside the radius-3 support to zero.
        Vector512<float> ax = Vector512.Abs(x);
        Vector512<float> window = Vector512.MultiplyAddEstimate(ax * ax, Vector512.Create(-1F / 9F), Vector512<float>.One);
        Vector512<float> value = Vector512_.SinC(ax) * window;
        return Vector512.ConditionalSelect(Vector512.LessThan(ax, Vector512.Create(3F)), value, Vector512<float>.Zero);
    }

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
