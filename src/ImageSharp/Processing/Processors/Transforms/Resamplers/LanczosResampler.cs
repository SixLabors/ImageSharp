// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

/// <summary>
/// The function implements the Lanczos kernel algorithm as described on
/// <see href="https://en.wikipedia.org/wiki/Lanczos_resampling#Algorithm">Wikipedia</see>.
/// </summary>
public readonly struct LanczosResampler : IResampler, IResamplerOperator
{
    /// <summary>
    /// Implements the Lanczos kernel algorithm with a radius of 2.
    /// </summary>
    public static readonly LanczosResampler Lanczos2 = new(2);

    /// <summary>
    /// Implements the Lanczos kernel algorithm with a radius of 3.
    /// </summary>
    public static readonly LanczosResampler Lanczos3 = new(3);

    /// <summary>
    /// Implements the Lanczos kernel algorithm with a radius of 5.
    /// </summary>
    public static readonly LanczosResampler Lanczos5 = new(5);

    /// <summary>
    /// Implements the Lanczos kernel algorithm with a radius of 8.
    /// </summary>
    public static readonly LanczosResampler Lanczos8 = new(8);

    /// <summary>
    /// Initializes a new instance of the <see cref="LanczosResampler"/> struct.
    /// </summary>
    /// <param name="radius">The sampling radius.</param>
    public LanczosResampler(float radius) => this.Radius = radius;

    /// <inheritdoc/>
    public float Radius { get; }

    /// <inheritdoc/>
    [MethodImpl(InliningOptions.ShortMethod)]
    public float GetValue(float x)
    {
        x = MathF.Abs(x);

        float radius = this.Radius;
        if (x < radius)
        {
            return Numerics.SinC(x) * Numerics.SinC(x / radius);
        }

        return 0F;
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    Vector128<float> IResamplerOperator.GetValue(Vector128<float> x)
    {
        // Evaluate sinc(|x|) * sinc(|x| / radius) and clamp weights outside the support window to zero.
        Vector128<float> ax = Vector128.Abs(x);
        Vector128<float> radius = Vector128.Create(this.Radius);
        Vector128<float> value = Vector128_.SinC(ax) * Vector128_.SinC(ax / radius);
        return Vector128.ConditionalSelect(Vector128.LessThan(ax, radius), value, Vector128<float>.Zero);
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    Vector256<float> IResamplerOperator.GetValue(Vector256<float> x)
    {
        // Evaluate sinc(|x|) * sinc(|x| / radius) and clamp weights outside the support window to zero.
        Vector256<float> ax = Vector256.Abs(x);
        Vector256<float> radius = Vector256.Create(this.Radius);
        Vector256<float> value = Vector256_.SinC(ax) * Vector256_.SinC(ax / radius);
        return Vector256.ConditionalSelect(Vector256.LessThan(ax, radius), value, Vector256<float>.Zero);
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    Vector512<float> IResamplerOperator.GetValue(Vector512<float> x)
    {
        // Evaluate sinc(|x|) * sinc(|x| / radius) and clamp weights outside the support window to zero.
        Vector512<float> ax = Vector512.Abs(x);
        Vector512<float> radius = Vector512.Create(this.Radius);
        Vector512<float> value = Vector512_.SinC(ax) * Vector512_.SinC(ax / radius);
        return Vector512.ConditionalSelect(Vector512.LessThan(ax, radius), value, Vector512<float>.Zero);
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
