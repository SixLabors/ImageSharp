// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

/// <summary>
/// The function implements the box algorithm. Similar to nearest neighbor when upscaling.
/// When downscaling the pixels will average, merging together.
/// </summary>
public readonly struct BoxResampler : IVectorizedResampler
{
    /// <inheritdoc/>
    public float Radius => 0.5F;

    /// <inheritdoc/>
    [MethodImpl(InliningOptions.ShortMethod)]
    public float GetValue(float x)
    {
        if (x > -0.5F && x <= 0.5F)
        {
            return 1;
        }

        return 0;
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector128<float> GetValue(Vector128<float> x)
    {
        // Return 1 inside the half-open box window (-0.5, 0.5] and 0 outside.
        Vector128<float> inWindow = Vector128.GreaterThan(x, Vector128.Create(-0.5F))
            & Vector128.LessThanOrEqual(x, Vector128.Create(0.5F));

        return Vector128.ConditionalSelect(inWindow, Vector128<float>.One, Vector128<float>.Zero);
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector256<float> GetValue(Vector256<float> x)
    {
        // Return 1 inside the half-open box window (-0.5, 0.5] and 0 outside.
        Vector256<float> inWindow = Vector256.GreaterThan(x, Vector256.Create(-0.5F))
            & Vector256.LessThanOrEqual(x, Vector256.Create(0.5F));

        return Vector256.ConditionalSelect(inWindow, Vector256<float>.One, Vector256<float>.Zero);
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector512<float> GetValue(Vector512<float> x)
    {
        // Return 1 inside the half-open box window (-0.5, 0.5] and 0 outside.
        Vector512<float> inWindow = Vector512.GreaterThan(x, Vector512.Create(-0.5F))
            & Vector512.LessThanOrEqual(x, Vector512.Create(0.5F));

        return Vector512.ConditionalSelect(inWindow, Vector512<float>.One, Vector512<float>.Zero);
    }

    /// <inheritdoc/>
    [MethodImpl(InliningOptions.ShortMethod)]
    public void ApplyTransform<TPixel>(IResamplingTransformImageProcessor<TPixel> processor)
        where TPixel : unmanaged, IPixel<TPixel>
        => processor.ApplyVectorizedTransform(in this);
}
