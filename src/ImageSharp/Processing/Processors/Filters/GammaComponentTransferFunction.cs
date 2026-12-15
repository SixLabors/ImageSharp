// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.Processing.Processors.Filters;

/// <summary>
/// Applies a power curve to a channel with <c>amplitude * sign(value) * pow(|value|, exponent) + offset</c>.
/// </summary>
/// <remarks>
/// <para>
/// Use a gamma transfer to lighten or darken midtones and keep black and white anchored.
/// An <see cref="Exponent"/> between 0 and 1 brightens midtones, and an exponent above 1 darkens midtones.
/// Negative HDR values use the same symmetric curve and keep their original sign.
/// </para>
/// <para>
/// Matches the <c>gamma</c> transfer type in W3C Filter Effects Module Level 1:
/// <see href="https://www.w3.org/TR/filter-effects/"/>.
/// </para>
/// </remarks>
public sealed class GammaComponentTransferFunction : ComponentTransferFunction, IEquatable<GammaComponentTransferFunction>
{
    private readonly TensorPrimitives_.PowOperator power;

    /// <summary>
    /// Initializes a new instance of the <see cref="GammaComponentTransferFunction"/> class.
    /// </summary>
    /// <param name="amplitude">The multiplier applied to the exponentiated channel value.</param>
    /// <param name="exponent">The exponent applied to the channel value.</param>
    /// <param name="offset">The constant offset added after scaling.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="amplitude"/>, <paramref name="exponent"/>, or <paramref name="offset"/> is not finite.
    /// </exception>
    public GammaComponentTransferFunction(float amplitude, float exponent, float offset)
    {
        Guard.MustBeBetweenOrEqualTo(amplitude, float.MinValue, float.MaxValue, nameof(amplitude));
        Guard.MustBeBetweenOrEqualTo(exponent, float.MinValue, float.MaxValue, nameof(exponent));
        Guard.MustBeBetweenOrEqualTo(offset, float.MinValue, float.MaxValue, nameof(offset));

        // Normalize -0F to +0F so equal functions carry identical bit patterns and formatting.
        this.Amplitude = amplitude + 0F;
        this.Exponent = exponent + 0F;
        this.Offset = offset + 0F;
        this.power = new TensorPrimitives_.PowOperator(this.Exponent);
    }

    /// <summary>
    /// Gets the multiplier applied to the exponentiated channel value.
    /// </summary>
    public float Amplitude { get; }

    /// <summary>
    /// Gets the exponent applied to the channel value.
    /// </summary>
    public float Exponent { get; }

    /// <summary>
    /// Gets the constant offset added after scaling.
    /// </summary>
    public float Offset { get; }

    /// <inheritdoc />
    public override float Apply(float value)
    {
        if (this.Amplitude == 0F)
        {
            return this.Offset;
        }

        GammaOperator op = new(this.Amplitude, this.Offset, in this.power);
        return GammaOperator.Invoke(value, in op);
    }

    /// <inheritdoc />
    public override void Apply(Span<float> values)
    {
        // Collapses zero amplitude first so negative exponents never produce 0 * +Infinity = NaN at base 0.
        // Zero exponents run through the PowerKind.Zero fast path in PowOperator and preserve CopySign for negative HDR inputs.
        if (this.Amplitude == 0F)
        {
            values.Fill(this.Offset);
            return;
        }

        GammaOperator op = new(this.Amplitude, this.Offset, in this.power);
        TensorPrimitives_.Invoke<GammaOperator, GammaOperator>(values, values, in op);
    }

    /// <inheritdoc />
    public bool Equals(GammaComponentTransferFunction? other)
        => other is not null &&
           this.Amplitude.Equals(other.Amplitude) &&
           this.Exponent.Equals(other.Exponent) &&
           this.Offset.Equals(other.Offset);

    /// <inheritdoc />
    public override bool Equals(object? obj)
        => obj is GammaComponentTransferFunction other && this.Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
        => HashCode.Combine(this.Amplitude, this.Exponent, this.Offset);

    /// <inheritdoc />
    public override string ToString()
        => FormattableString.Invariant($"GammaComponentTransferFunction({this.Amplitude}, {this.Exponent}, {this.Offset})");

    /// <summary>
    /// Applies symmetric gamma transfer for HDR values across scalar and SIMD lanes with <see cref="TensorPrimitives_"/>.
    /// </summary>
    private readonly struct GammaOperator : TensorPrimitives_.IUnaryOperator<GammaOperator>
    {
        private readonly float amplitude;
        private readonly float offset;
        private readonly TensorPrimitives_.PowOperator power;

        /// <summary>
        /// Initializes a new instance of the <see cref="GammaOperator"/> struct.
        /// </summary>
        /// <param name="amplitude">The scale multiplier.</param>
        /// <param name="offset">The additive offset.</param>
        /// <param name="power">The prepared power operator.</param>
        public GammaOperator(float amplitude, float offset, in TensorPrimitives_.PowOperator power)
        {
            this.amplitude = amplitude;
            this.offset = offset;
            this.power = power;
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Invoke(float value, in GammaOperator state)
        {
            // Matches the extended-range symmetric curve of GammaCompanding so negative HDR values preserve sign with no NaN.
            float powered = MathF.CopySign(TensorPrimitives_.PowOperator.Invoke(MathF.Abs(value), in state.power), value);
            return (powered * state.amplitude) + state.offset;
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<float> value, in GammaOperator state)
        {
            Vector128<float> powered = Vector128.CopySign(TensorPrimitives_.PowOperator.Invoke(Vector128.Abs(value), in state.power), value);
            return (powered * Vector128.Create(state.amplitude)) + Vector128.Create(state.offset);
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<float> value, in GammaOperator state)
        {
            Vector256<float> powered = Vector256.CopySign(TensorPrimitives_.PowOperator.Invoke(Vector256.Abs(value), in state.power), value);
            return (powered * Vector256.Create(state.amplitude)) + Vector256.Create(state.offset);
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<float> value, in GammaOperator state)
        {
            Vector512<float> powered = Vector512.CopySign(TensorPrimitives_.PowOperator.Invoke(Vector512.Abs(value), in state.power), value);
            return (powered * Vector512.Create(state.amplitude)) + Vector512.Create(state.offset);
        }
    }
}
