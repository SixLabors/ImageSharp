// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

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
            // The SIMD exponential gives the same result as the SIMD overloads. Thus a remainder pixel does not depend on the row length.
            return value <= 0.5F
                ? (value * value) / 3F
                : (Vector128.Exp(Vector128.CreateScalarUnsafe((value - C) / A)).ToScalar() + B) / 12F;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Expand(Vector128<float> value)
        {
            Vector128<float> linear = Vector128.Divide(Vector128.Multiply(value, value), Vector128.Create(3F));
            Vector128<float> exponent = Vector128.Divide(Vector128.Subtract(value, Vector128.Create(C)), Vector128.Create(A));
            Vector128<float> logarithmic = Vector128.Divide(Vector128.Add(Vector128.Exp(exponent), Vector128.Create(B)), Vector128.Create(12F));
            return Vector128.ConditionalSelect(Vector128.LessThanOrEqual(value, Vector128.Create(0.5F)), linear, logarithmic);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Expand(Vector256<float> value)
        {
            Vector256<float> linear = Vector256.Divide(Vector256.Multiply(value, value), Vector256.Create(3F));
            Vector256<float> exponent = Vector256.Divide(Vector256.Subtract(value, Vector256.Create(C)), Vector256.Create(A));
            Vector256<float> logarithmic = Vector256.Divide(Vector256.Add(Vector256.Exp(exponent), Vector256.Create(B)), Vector256.Create(12F));
            return Vector256.ConditionalSelect(Vector256.LessThanOrEqual(value, Vector256.Create(0.5F)), linear, logarithmic);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Expand(Vector512<float> value)
        {
            Vector512<float> linear = Vector512.Divide(Vector512.Multiply(value, value), Vector512.Create(3F));
            Vector512<float> exponent = Vector512.Divide(Vector512.Subtract(value, Vector512.Create(C)), Vector512.Create(A));
            Vector512<float> logarithmic = Vector512.Divide(Vector512.Add(Vector512.Exp(exponent), Vector512.Create(B)), Vector512.Create(12F));
            return Vector512.ConditionalSelect(Vector512.LessThanOrEqual(value, Vector512.Create(0.5F)), linear, logarithmic);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Compress(float value)
        {
            // The SIMD logarithm gives the same result as the SIMD overloads. Thus a remainder pixel does not depend on the row length.
            return value <= 1F / 12F
                ? MathF.Sqrt(3F * value)
                : (A * Vector128.Log(Vector128.CreateScalarUnsafe((12F * value) - B)).ToScalar()) + C;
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

            Vector128<float> logarithmic = Vector128.Add(Vector128.Multiply(Vector128.Create(A), Vector128.Log(logarithmInput)), Vector128.Create(C));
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

            Vector256<float> logarithmic = Vector256.Add(Vector256.Multiply(Vector256.Create(A), Vector256.Log(logarithmInput)), Vector256.Create(C));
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

            Vector512<float> logarithmic = Vector512.Add(Vector512.Multiply(Vector512.Create(A), Vector512.Log(logarithmInput)), Vector512.Create(C));
            return Vector512.ConditionalSelect(Vector512.LessThanOrEqual(value, Vector512.Create(1F / 12F)), linear, logarithmic);
        }
    }
}
