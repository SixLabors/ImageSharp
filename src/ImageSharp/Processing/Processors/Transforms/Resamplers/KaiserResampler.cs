// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

/// <summary>
/// Implements the Kaiser-windowed sinc resampling kernel for sharp image resizing with minimal halo artifacts.
/// </summary>
/// <remarks>
/// <para>
/// A sinc filter preserves fine image detail during resize operations, and the Kaiser window smoothly tapers the filter
/// to suppress ringing halos around high-contrast edges.
/// Use this resampler when you want crisp photographs with cleaner edges than standard Lanczos resampling.
/// </para>
/// <para>
/// The kernel evaluates <c>sinc(x) * I0(beta * sqrt(1 - (x / radius)^2)) / I0(beta)</c> for <c>|x| &lt; radius</c>,
/// where <c>I0</c> is the zeroth-order modified Bessel function of the first kind.
/// See <see href="https://usage.imagemagick.org/filter/#kaiser"/>.
/// </para>
/// </remarks>
public readonly struct KaiserResampler : IVectorizedResampler
{
    private readonly float invRadius;
    private readonly float i0Beta;

    /// <summary>
    /// Implements the Kaiser-windowed sinc kernel with a radius of 4 and a beta of 6.5.
    /// </summary>
    public static readonly KaiserResampler Kaiser = new(4F, 6.5F);

    /// <summary>
    /// Initializes a new instance of the <see cref="KaiserResampler"/> struct.
    /// </summary>
    /// <param name="radius">The sampling radius. Must be finite and greater than zero.</param>
    /// <param name="beta">
    /// The Kaiser window shape parameter. Must be finite, greater than or equal to zero, and produce a finite <c>I0(beta)</c>.
    /// Higher values attenuate sidelobes more strongly and reduce ringing at the cost of a wider mainlobe.
    /// Zero produces an unwindowed truncated sinc kernel.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="radius"/> is not finite or is less than or equal to zero,
    /// or <paramref name="beta"/> is not finite or is less than zero.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="radius"/> is too small to have a finite reciprocal,
    /// or <paramref name="beta"/> is too large to produce a finite <c>I0(beta)</c>.
    /// </exception>
    public KaiserResampler(float radius, float beta)
    {
        Guard.MustBeGreaterThan(radius, 0F, nameof(radius));
        Guard.MustBeLessThanOrEqualTo(radius, float.MaxValue, nameof(radius));
        Guard.MustBeBetweenOrEqualTo(beta, 0F, float.MaxValue, nameof(beta));

        float reciprocalRadius = 1F / radius;
        Guard.IsTrue(float.IsFinite(reciprocalRadius), nameof(radius), "Radius must have a finite reciprocal.");

        float denominator = Numerics.BesselI0(beta);
        Guard.IsTrue(float.IsFinite(denominator), nameof(beta), "Beta must produce a finite Bessel I0 value.");

        this.Radius = radius;
        this.Beta = beta;
        this.invRadius = reciprocalRadius;
        this.i0Beta = denominator;
    }

    /// <inheritdoc/>
    public float Radius { get; }

    /// <summary>
    /// Gets the Kaiser window shape parameter.
    /// </summary>
    public float Beta { get; }

    /// <inheritdoc/>
    [MethodImpl(InliningOptions.ShortMethod)]
    public float GetValue(float x)
    {
        float ax = MathF.Abs(x);
        if (ax < this.Radius)
        {
            float t = ax * this.invRadius;
            float oneMinusT2 = MathF.Max(0F, float.MultiplyAddEstimate(-t, t, 1F));
            float window = Numerics.BesselI0(this.Beta * MathF.Sqrt(oneMinusT2)) / this.i0Beta;
            return Numerics.SinC(ax) * window;
        }

        return 0F;
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector128<float> GetValue(Vector128<float> x)
    {
        // Evaluate sinc(|x|) * I0(beta * sqrt(1 - (|x| / radius)^2)) / I0(beta) across 4 lanes
        // and clamp weights outside |x| < radius to zero.
        Vector128<float> ax = Vector128.Abs(x);
        Vector128<float> t = ax * Vector128.Create(this.invRadius);
        Vector128<float> oneMinusT2 = Vector128.Max(Vector128<float>.Zero, Vector128.MultiplyAddEstimate(-t, t, Vector128<float>.One));
        Vector128<float> window = Vector128_.BesselI0(Vector128.Create(this.Beta) * Vector128.Sqrt(oneMinusT2)) / Vector128.Create(this.i0Beta);
        Vector128<float> value = Vector128_.SinC(ax) * window;
        return Vector128.ConditionalSelect(Vector128.LessThan(ax, Vector128.Create(this.Radius)), value, Vector128<float>.Zero);
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector256<float> GetValue(Vector256<float> x)
    {
        // Evaluate sinc(|x|) * I0(beta * sqrt(1 - (|x| / radius)^2)) / I0(beta) across 8 lanes
        // and clamp weights outside |x| < radius to zero.
        Vector256<float> ax = Vector256.Abs(x);
        Vector256<float> t = ax * Vector256.Create(this.invRadius);
        Vector256<float> oneMinusT2 = Vector256.Max(Vector256<float>.Zero, Vector256.MultiplyAddEstimate(-t, t, Vector256<float>.One));
        Vector256<float> window = Vector256_.BesselI0(Vector256.Create(this.Beta) * Vector256.Sqrt(oneMinusT2)) / Vector256.Create(this.i0Beta);
        Vector256<float> value = Vector256_.SinC(ax) * window;
        return Vector256.ConditionalSelect(Vector256.LessThan(ax, Vector256.Create(this.Radius)), value, Vector256<float>.Zero);
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector512<float> GetValue(Vector512<float> x)
    {
        // Evaluate sinc(|x|) * I0(beta * sqrt(1 - (|x| / radius)^2)) / I0(beta) across 16 lanes
        // and clamp weights outside |x| < radius to zero.
        Vector512<float> ax = Vector512.Abs(x);
        Vector512<float> t = ax * Vector512.Create(this.invRadius);
        Vector512<float> oneMinusT2 = Vector512.Max(Vector512<float>.Zero, Vector512.MultiplyAddEstimate(-t, t, Vector512<float>.One));
        Vector512<float> window = Vector512_.BesselI0(Vector512.Create(this.Beta) * Vector512.Sqrt(oneMinusT2)) / Vector512.Create(this.i0Beta);
        Vector512<float> value = Vector512_.SinC(ax) * window;
        return Vector512.ConditionalSelect(Vector512.LessThan(ax, Vector512.Create(this.Radius)), value, Vector512<float>.Zero);
    }

    /// <inheritdoc/>
    [MethodImpl(InliningOptions.ShortMethod)]
    public void ApplyTransform<TPixel>(IResamplingTransformImageProcessor<TPixel> processor)
        where TPixel : unmanaged, IPixel<TPixel>
        => processor.ApplyVectorizedTransform(in this);
}
