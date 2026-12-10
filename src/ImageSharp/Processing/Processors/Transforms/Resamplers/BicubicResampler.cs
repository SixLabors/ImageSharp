// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

/// <summary>
/// The function implements the bicubic kernel algorithm W(x) as described on
/// <see href="https://en.wikipedia.org/wiki/Bicubic_interpolation#Bicubic_convolution_algorithm">Wikipedia</see>
/// A commonly used algorithm within image processing that preserves sharpness better than triangle interpolation.
/// </summary>
public readonly struct BicubicResampler : IResampler, IResamplerOperator
{
    /// <inheritdoc/>
    public float Radius => 2;

    /// <inheritdoc/>
    [MethodImpl(InliningOptions.ShortMethod)]
    public float GetValue(float x)
    {
        x = MathF.Abs(x);

        // Given the coefficient "a" as -0.5F.
        if (x <= 1F)
        {
            // Below simplified result = ((a + 2F) * (x * x * x)) - ((a + 3F) * (x * x)) + 1;
            return (((1.5F * x) - 2.5F) * x * x) + 1;
        }
        else if (x < 2F)
        {
            // Below simplified result = (a * (x * x * x)) - ((5F * a) * (x * x)) + ((8F * a) * x) - (4F * a);
            return (((((-0.5F * x) + 2.5F) * x) - 4) * x) + 2;
        }

        return 0;
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    Vector128<float> IResamplerOperator.GetValue(Vector128<float> x)
    {
        // Evaluate both piecewise cubics branchlessly across all 4 lanes and select by |x| <= 1 and |x| < 2.
        Vector128<float> ax = Vector128.Abs(x);
        Vector128<float> ax2 = ax * ax;

        Vector128<float> inner = Vector128.MultiplyAddEstimate(
            Vector128.MultiplyAddEstimate(Vector128.Create(1.5F), ax, Vector128.Create(-2.5F)),
            ax2,
            Vector128<float>.One);

        Vector128<float> outer = Vector128.MultiplyAddEstimate(Vector128.Create(-0.5F), ax, Vector128.Create(2.5F));
        outer = Vector128.MultiplyAddEstimate(outer, ax, Vector128.Create(-4F));
        outer = Vector128.MultiplyAddEstimate(outer, ax, Vector128.Create(2F));

        Vector128<float> outerMasked = Vector128.ConditionalSelect(
            Vector128.LessThan(ax, Vector128.Create(2F)),
            outer,
            Vector128<float>.Zero);

        return Vector128.ConditionalSelect(
            Vector128.LessThanOrEqual(ax, Vector128<float>.One),
            inner,
            outerMasked);
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    Vector256<float> IResamplerOperator.GetValue(Vector256<float> x)
    {
        // Evaluate both piecewise cubics branchlessly across all 8 lanes and select by |x| <= 1 and |x| < 2.
        Vector256<float> ax = Vector256.Abs(x);
        Vector256<float> ax2 = ax * ax;

        Vector256<float> inner = Vector256.MultiplyAddEstimate(
            Vector256.MultiplyAddEstimate(Vector256.Create(1.5F), ax, Vector256.Create(-2.5F)),
            ax2,
            Vector256<float>.One);

        Vector256<float> outer = Vector256.MultiplyAddEstimate(Vector256.Create(-0.5F), ax, Vector256.Create(2.5F));
        outer = Vector256.MultiplyAddEstimate(outer, ax, Vector256.Create(-4F));
        outer = Vector256.MultiplyAddEstimate(outer, ax, Vector256.Create(2F));

        Vector256<float> outerMasked = Vector256.ConditionalSelect(
            Vector256.LessThan(ax, Vector256.Create(2F)),
            outer,
            Vector256<float>.Zero);

        return Vector256.ConditionalSelect(
            Vector256.LessThanOrEqual(ax, Vector256<float>.One),
            inner,
            outerMasked);
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    Vector512<float> IResamplerOperator.GetValue(Vector512<float> x)
    {
        // Evaluate both piecewise cubics branchlessly across all 16 lanes and select by |x| <= 1 and |x| < 2.
        Vector512<float> ax = Vector512.Abs(x);
        Vector512<float> ax2 = ax * ax;

        Vector512<float> inner = Vector512.MultiplyAddEstimate(
            Vector512.MultiplyAddEstimate(Vector512.Create(1.5F), ax, Vector512.Create(-2.5F)),
            ax2,
            Vector512<float>.One);

        Vector512<float> outer = Vector512.MultiplyAddEstimate(Vector512.Create(-0.5F), ax, Vector512.Create(2.5F));
        outer = Vector512.MultiplyAddEstimate(outer, ax, Vector512.Create(-4F));
        outer = Vector512.MultiplyAddEstimate(outer, ax, Vector512.Create(2F));

        Vector512<float> outerMasked = Vector512.ConditionalSelect(
            Vector512.LessThan(ax, Vector512.Create(2F)),
            outer,
            Vector512<float>.Zero);

        return Vector512.ConditionalSelect(
            Vector512.LessThanOrEqual(ax, Vector512<float>.One),
            inner,
            outerMasked);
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
