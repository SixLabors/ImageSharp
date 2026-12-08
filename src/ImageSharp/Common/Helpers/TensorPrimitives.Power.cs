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
                : PowerKind.General;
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
            /// All other exponents use the shared power approximation. These include the infinite and NaN exponents, which get
            /// the IEEE results.
            /// </summary>
            General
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

            return Vector512_.Pow(value, state.Exponent);
        }
    }
}
