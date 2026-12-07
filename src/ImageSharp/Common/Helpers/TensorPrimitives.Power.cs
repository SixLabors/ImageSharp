// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.Common.Helpers;

/// <content>
/// Configures a fixed power before component traversal.
/// </content>
internal static partial class TensorPrimitives_
{
    /// <summary>
    /// Raises components in place to a fixed power.
    /// </summary>
    /// <param name="values">The power bases. No base is less than zero.</param>
    /// <param name="exponent">The exponent shared by all components.</param>
    public static void Pow(Span<float> values, float exponent) => Invoke<PowOperator, PowOperator>(values, values, new PowOperator(exponent));

    /// <summary>
    /// Classifies the exponent once and raises bases that are zero or more to that exponent.
    /// </summary>
    /// <remarks>
    /// No base is less than zero. All callers clamp the base, or use its magnitude and restore the sign themselves.
    /// Thus, the operator has no rules for negative bases. NaN bases give NaN.
    /// The sign of the result for a negative zero base is not defined.
    /// The operator is its own state. The constructor classifies the exponent one time. Each call reads that result from the state.
    /// </remarks>
    public readonly struct PowOperator : IUnaryOperator<PowOperator>
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="PowOperator"/> struct.
        /// </summary>
        /// <param name="exponent">The fixed exponent for the complete curve or span.</param>
        public PowOperator(float exponent)
        {
            this.Exponent = exponent;
            this.Kind = exponent == 0F ? PowerKind.Zero
                : exponent == 1F ? PowerKind.Identity
                : exponent == 2F ? PowerKind.Square
                : exponent == 3F ? PowerKind.Cube
                : !float.IsFinite(exponent) ? PowerKind.NonFinite
                : PowerKind.Finite;
        }

        /// <summary>
        /// Identifies the exponent cases selected before traversal.
        /// </summary>
        public enum PowerKind
        {
            /// <summary>
            /// Every base raised to zero returns one.
            /// </summary>
            Zero,

            /// <summary>
            /// A power of one returns the original base.
            /// </summary>
            Identity,

            /// <summary>
            /// Squaring uses one multiplication instead of logarithm and exponential approximations.
            /// </summary>
            Square,

            /// <summary>
            /// Cubing uses two multiplications instead of logarithm and exponential approximations.
            /// </summary>
            Cube,

            /// <summary>
            /// Nonfinite exponents use IEEE comparisons without evaluating a logarithm.
            /// </summary>
            NonFinite,

            /// <summary>
            /// Other finite exponents use the logarithm and exponential approximations.
            /// </summary>
            Finite
        }

        /// <summary>
        /// Gets the exponent shared by every component.
        /// </summary>
        public float Exponent { get; }

        /// <summary>
        /// Gets the operation selected during exponent classification.
        /// </summary>
        public PowerKind Kind { get; }

        /// <inheritdoc/>
        public static float Invoke(float value, in PowOperator state)
        {
            switch (state.Kind)
            {
                case PowerKind.Zero:
                    return 1F;
                case PowerKind.Identity:
                    return value;
                case PowerKind.Square:
                    return value * value;
                case PowerKind.Cube:
                    return value * value * value;
                case PowerKind.NonFinite:
                    return MathF.Pow(value, state.Exponent);
            }

            // Use the SIMD approximation in scalar remainders too. A pixel's result must not depend on row length or SIMD support.
            return Numerics.Pow(value, state.Exponent);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<float> value, in PowOperator state)
        {
            switch (state.Kind)
            {
                case PowerKind.Zero:
                    return Vector128<float>.One;
                case PowerKind.Identity:
                    return value;
                case PowerKind.Square:
                    return value * value;
                case PowerKind.Cube:
                    return value * value * value;
            }

            if (state.Kind == PowerKind.NonFinite)
            {
                // Infinite powers depend only on whether the base is below, equal to, or above one.
                // A negative infinite exponent reverses zero and infinity. No lane needs scalar power evaluation.
                Vector128<float> below = Vector128.Create(state.Exponent < 0F ? float.PositiveInfinity : 0F);
                Vector128<float> above = Vector128.Create(state.Exponent < 0F ? 0F : float.PositiveInfinity);
                Vector128<float> special = Vector128.ConditionalSelect(Vector128.LessThan(value, Vector128<float>.One), below, above);
                special = Vector128.ConditionalSelect(Vector128.Equals(value, Vector128<float>.One), Vector128<float>.One, special);

                // NaN bases remain NaN. A NaN exponent also returns NaN, except that positive one always returns one.
                special = Vector128.ConditionalSelect(Vector128.Equals(value, value), special, value);
                if (float.IsNaN(state.Exponent))
                {
                    special = Vector128.ConditionalSelect(
                        Vector128.Equals(value, Vector128<float>.One),
                        Vector128<float>.One,
                        Vector128.Create(state.Exponent));
                }

                return special;
            }

            return Vector128_.Pow(value, state.Exponent);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<float> value, in PowOperator state)
        {
            switch (state.Kind)
            {
                case PowerKind.Zero:
                    return Vector256<float>.One;
                case PowerKind.Identity:
                    return value;
                case PowerKind.Square:
                    return value * value;
                case PowerKind.Cube:
                    return value * value * value;
            }

            if (state.Kind == PowerKind.NonFinite)
            {
                // Infinite powers depend only on whether the base is below, equal to, or above one.
                // A negative infinite exponent reverses zero and infinity. No lane needs scalar power evaluation.
                Vector256<float> below = Vector256.Create(state.Exponent < 0F ? float.PositiveInfinity : 0F);
                Vector256<float> above = Vector256.Create(state.Exponent < 0F ? 0F : float.PositiveInfinity);
                Vector256<float> special = Vector256.ConditionalSelect(Vector256.LessThan(value, Vector256<float>.One), below, above);
                special = Vector256.ConditionalSelect(Vector256.Equals(value, Vector256<float>.One), Vector256<float>.One, special);

                // NaN bases remain NaN. A NaN exponent also returns NaN, except that positive one always returns one.
                special = Vector256.ConditionalSelect(Vector256.Equals(value, value), special, value);
                if (float.IsNaN(state.Exponent))
                {
                    special = Vector256.ConditionalSelect(
                        Vector256.Equals(value, Vector256<float>.One),
                        Vector256<float>.One,
                        Vector256.Create(state.Exponent));
                }

                return special;
            }

            return Vector256_.Pow(value, state.Exponent);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<float> value, in PowOperator state)
        {
            switch (state.Kind)
            {
                case PowerKind.Zero:
                    return Vector512<float>.One;
                case PowerKind.Identity:
                    return value;
                case PowerKind.Square:
                    return value * value;
                case PowerKind.Cube:
                    return value * value * value;
            }

            if (state.Kind == PowerKind.NonFinite)
            {
                // Infinite powers depend only on whether the base is below, equal to, or above one.
                // A negative infinite exponent reverses zero and infinity. No lane needs scalar power evaluation.
                Vector512<float> below = Vector512.Create(state.Exponent < 0F ? float.PositiveInfinity : 0F);
                Vector512<float> above = Vector512.Create(state.Exponent < 0F ? 0F : float.PositiveInfinity);
                Vector512<float> special = Vector512.ConditionalSelect(Vector512.LessThan(value, Vector512<float>.One), below, above);
                special = Vector512.ConditionalSelect(Vector512.Equals(value, Vector512<float>.One), Vector512<float>.One, special);

                // NaN bases remain NaN. A NaN exponent also returns NaN, except that positive one always returns one.
                special = Vector512.ConditionalSelect(Vector512.Equals(value, value), special, value);
                if (float.IsNaN(state.Exponent))
                {
                    special = Vector512.ConditionalSelect(
                        Vector512.Equals(value, Vector512<float>.One),
                        Vector512<float>.One,
                        Vector512.Create(state.Exponent));
                }

                return special;
            }

            return Vector512_.Pow(value, state.Exponent);
        }
    }
}
