// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.Processing.Processors.Filters;

/// <summary>
/// Scales and shifts a channel linearly with <c>slope * value + intercept</c>.
/// </summary>
/// <remarks>
/// <para>
/// Use a linear transfer to adjust brightness and contrast or to invert a channel.
/// For example, <c>slope = -1</c> and <c>intercept = 1</c> invert a channel,
/// values of <see cref="Slope"/> above 1 increase contrast, and <see cref="Intercept"/> shifts brightness up or down.
/// </para>
/// <para>
/// Matches the <c>linear</c> transfer type in W3C Filter Effects Module Level 1:
/// <see href="https://www.w3.org/TR/filter-effects/"/>.
/// </para>
/// </remarks>
public sealed class LinearComponentTransferFunction : ComponentTransferFunction, IEquatable<LinearComponentTransferFunction>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LinearComponentTransferFunction"/> class.
    /// </summary>
    /// <param name="slope">The multiplier applied to the channel value.</param>
    /// <param name="intercept">The constant offset added to the scaled value.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slope"/> or <paramref name="intercept"/> is not finite.</exception>
    public LinearComponentTransferFunction(float slope, float intercept)
    {
        Guard.MustBeBetweenOrEqualTo(slope, float.MinValue, float.MaxValue, nameof(slope));
        Guard.MustBeBetweenOrEqualTo(intercept, float.MinValue, float.MaxValue, nameof(intercept));

        // Normalize -0F to +0F so equal functions carry identical bit patterns and formatting.
        this.Slope = slope + 0F;
        this.Intercept = intercept + 0F;
    }

    /// <summary>
    /// Gets the multiplier applied to the channel value.
    /// </summary>
    public float Slope { get; }

    /// <summary>
    /// Gets the constant offset added to the scaled value.
    /// </summary>
    public float Intercept { get; }

    /// <inheritdoc />
    public override float Apply(float value)
        => this.Slope == 0F ? this.Intercept : (value * this.Slope) + this.Intercept;

    /// <inheritdoc />
    public override void Apply(Span<float> values)
    {
        if (this.Slope == 0F)
        {
            values.Fill(this.Intercept);
            return;
        }

        LinearOperator op = new(this.Slope, this.Intercept);
        TensorPrimitives_.Invoke<LinearOperator, LinearOperator>(values, values, in op);
    }

    /// <inheritdoc />
    public bool Equals(LinearComponentTransferFunction? other)
        => other is not null &&
           this.Slope.Equals(other.Slope) &&
           this.Intercept.Equals(other.Intercept);

    /// <inheritdoc />
    public override bool Equals(object? obj)
        => obj is LinearComponentTransferFunction other && this.Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
        => HashCode.Combine(this.Slope, this.Intercept);

    /// <inheritdoc />
    public override string ToString()
        => FormattableString.Invariant($"LinearComponentTransferFunction({this.Slope}, {this.Intercept})");

    /// <summary>
    /// Applies unclamped linear transfer for HDR values across scalar and SIMD lanes with <see cref="TensorPrimitives_"/>.
    /// </summary>
    private readonly struct LinearOperator : TensorPrimitives_.IUnaryOperator<LinearOperator>
    {
        private readonly float slope;
        private readonly float intercept;

        /// <summary>
        /// Initializes a new instance of the <see cref="LinearOperator"/> struct.
        /// </summary>
        /// <param name="slope">The multiplier.</param>
        /// <param name="intercept">The additive offset.</param>
        public LinearOperator(float slope, float intercept)
        {
            this.slope = slope;
            this.intercept = intercept;
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Invoke(float value, in LinearOperator state)
            => (value * state.slope) + state.intercept;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<float> value, in LinearOperator state)
            => (value * Vector128.Create(state.slope)) + Vector128.Create(state.intercept);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<float> value, in LinearOperator state)
            => (value * Vector256.Create(state.slope)) + Vector256.Create(state.intercept);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<float> value, in LinearOperator state)
            => (value * Vector512.Create(state.slope)) + Vector512.Create(state.intercept);
    }
}
