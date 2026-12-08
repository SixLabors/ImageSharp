// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.ColorProfiles.Companding;

/// <content>
/// Provides the scalar and SIMD curve for nonnegative components.
/// </content>
public static partial class HlgCompanding
{
    /// <summary>
    /// The HLG logarithmic scale.
    /// </summary>
    private const float A = 0.17883277F;

    /// <summary>
    /// The HLG logarithmic offset.
    /// </summary>
    private const float B = 0.28466892F;

    /// <summary>
    /// The HLG output offset.
    /// </summary>
    private const float C = 0.55991073F;

    /// <summary>
    /// Converts the HLG exponent (value - C) / A to a base-two exponent: log2(e) / A.
    /// </summary>
    private const float ExponentScale = 1.4426950408889634F / A;

    /// <summary>
    /// Converts a base-two logarithm to the HLG logarithmic term A * ln(x): A * ln(2).
    /// </summary>
    private const float LogarithmScale = A * 0.6931471805599453F;

    /// <summary>
    /// Applies the HLG transfer curve to nonnegative components.
    /// </summary>
    /// <remarks>
    /// <see cref="CompandingUtilities.SymmetricCurve{TCurve}"/> applies this curve to signed components.
    /// </remarks>
    internal readonly struct Curve : CompandingUtilities.ICompandingCurve
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Expand(float value)
        {
            // The quadratic lower segment meets the logarithmic upper segment at signal 0.5 (scene light 1/12).
            // e^((value - C) / A) is 2^((value - C) * log2(e) / A). Numerics.Exp2 gives the same result as each lane of the SIMD
            // overloads. Thus a remainder pixel does not depend on the row length.
            return value <= 0.5F
                ? (value * value) / 3F
                : (Numerics.Exp2((value - C) * ExponentScale) + B) / 12F;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Expand(Vector128<float> value)
        {
            Vector128<float> linear = Vector128.Divide(Vector128.Multiply(value, value), Vector128.Create(3F));
            Vector128<float> exponent = Vector128.Multiply(Vector128.Subtract(value, Vector128.Create(C)), Vector128.Create(ExponentScale));
            Vector128<float> logarithmic = Vector128.Divide(Vector128.Add(Vector128_.Exp2(exponent), Vector128.Create(B)), Vector128.Create(12F));
            return Vector128.ConditionalSelect(Vector128.LessThanOrEqual(value, Vector128.Create(0.5F)), linear, logarithmic);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Expand(Vector256<float> value)
        {
            Vector256<float> linear = Vector256.Divide(Vector256.Multiply(value, value), Vector256.Create(3F));
            Vector256<float> exponent = Vector256.Multiply(Vector256.Subtract(value, Vector256.Create(C)), Vector256.Create(ExponentScale));
            Vector256<float> logarithmic = Vector256.Divide(Vector256.Add(Vector256_.Exp2(exponent), Vector256.Create(B)), Vector256.Create(12F));
            return Vector256.ConditionalSelect(Vector256.LessThanOrEqual(value, Vector256.Create(0.5F)), linear, logarithmic);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Expand(Vector512<float> value)
        {
            Vector512<float> linear = Vector512.Divide(Vector512.Multiply(value, value), Vector512.Create(3F));
            Vector512<float> exponent = Vector512.Multiply(Vector512.Subtract(value, Vector512.Create(C)), Vector512.Create(ExponentScale));
            Vector512<float> logarithmic = Vector512.Divide(Vector512.Add(Vector512_.Exp2(exponent), Vector512.Create(B)), Vector512.Create(12F));
            return Vector512.ConditionalSelect(Vector512.LessThanOrEqual(value, Vector512.Create(0.5F)), linear, logarithmic);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Compress(float value)
        {
            // A * ln(x) is A * ln(2) * log2(x). Numerics.Log2 gives the same result as each lane of the SIMD overloads.
            // Thus a remainder pixel does not depend on the row length.
            // Numerics.Log2 accepts only finite values. NaN and infinity keep their value, as in the SIMD overloads.
            if (float.IsNaN(value) || float.IsPositiveInfinity(value))
            {
                return value;
            }

            return value <= 1F / 12F
                ? MathF.Sqrt(3F * value)
                : (LogarithmScale * Numerics.Log2((12F * value) - B)) + C;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Compress(Vector128<float> value)
        {
            Vector128<float> linear = Vector128.Sqrt(Vector128.Multiply(Vector128.Create(3F), value));

            // SIMD calculates both branches. Max keeps the logarithm input of inactive lanes positive. The selected branch does not change.
            Vector128<float> logarithmInput = Vector128.Max(
                Vector128.Subtract(Vector128.Multiply(Vector128.Create(12F), value), Vector128.Create(B)),
                Vector128.Create(float.Epsilon));

            Vector128<float> logarithmic = Vector128.Add(
                Vector128.Multiply(Vector128.Create(LogarithmScale), Vector128_.Log2(logarithmInput)),
                Vector128.Create(C));

            // Log2 accepts only finite values. NaN and infinite lanes keep their value, as in the scalar method.
            logarithmic = Vector128.ConditionalSelect(Vector128.LessThan(value, Vector128.Create(float.PositiveInfinity)), logarithmic, value);
            return Vector128.ConditionalSelect(Vector128.LessThanOrEqual(value, Vector128.Create(1F / 12F)), linear, logarithmic);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Compress(Vector256<float> value)
        {
            Vector256<float> linear = Vector256.Sqrt(Vector256.Multiply(Vector256.Create(3F), value));

            // SIMD calculates both branches. Max keeps the logarithm input of inactive lanes positive. The selected branch does not change.
            Vector256<float> logarithmInput = Vector256.Max(
                Vector256.Subtract(Vector256.Multiply(Vector256.Create(12F), value), Vector256.Create(B)),
                Vector256.Create(float.Epsilon));

            Vector256<float> logarithmic = Vector256.Add(
                Vector256.Multiply(Vector256.Create(LogarithmScale), Vector256_.Log2(logarithmInput)),
                Vector256.Create(C));

            // Log2 accepts only finite values. NaN and infinite lanes keep their value, as in the scalar method.
            logarithmic = Vector256.ConditionalSelect(Vector256.LessThan(value, Vector256.Create(float.PositiveInfinity)), logarithmic, value);
            return Vector256.ConditionalSelect(Vector256.LessThanOrEqual(value, Vector256.Create(1F / 12F)), linear, logarithmic);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Compress(Vector512<float> value)
        {
            Vector512<float> linear = Vector512.Sqrt(Vector512.Multiply(Vector512.Create(3F), value));

            // SIMD calculates both branches. Max keeps the logarithm input of inactive lanes positive. The selected branch does not change.
            Vector512<float> logarithmInput = Vector512.Max(
                Vector512.Subtract(Vector512.Multiply(Vector512.Create(12F), value), Vector512.Create(B)),
                Vector512.Create(float.Epsilon));

            Vector512<float> logarithmic = Vector512.Add(
                Vector512.Multiply(Vector512.Create(LogarithmScale), Vector512_.Log2(logarithmInput)),
                Vector512.Create(C));

            // Log2 accepts only finite values. NaN and infinite lanes keep their value, as in the scalar method.
            logarithmic = Vector512.ConditionalSelect(Vector512.LessThan(value, Vector512.Create(float.PositiveInfinity)), logarithmic, value);
            return Vector512.ConditionalSelect(Vector512.LessThanOrEqual(value, Vector512.Create(1F / 12F)), linear, logarithmic);
        }
    }
}
