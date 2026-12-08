// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.ColorProfiles.Companding;

/// <content>
/// Provides the shared component formulas and signed scalar and SIMD curves.
/// </content>
public static partial class PqCompanding
{
    /// <summary>
    /// The PQ rational offset.
    /// </summary>
    private const float C1 = 0.8359375F;

    /// <summary>
    /// The PQ numerator scale.
    /// </summary>
    private const float C2 = 18.8515625F;

    /// <summary>
    /// The PQ denominator scale.
    /// </summary>
    private const float C3 = 18.6875F;

    /// <summary>
    /// The PQ outer exponent.
    /// </summary>
    private const float M = 78.84375F;

    /// <summary>
    /// The PQ inner exponent.
    /// </summary>
    private const float N = 0.1593017578125F;

    /// <summary>
    /// The exact common value of 1 minus C1 and C2 minus C3.
    /// </summary>
    private const float RationalOffset = 0.1640625F;

    /// <summary>
    /// Converts a base-two logarithm to the natural logarithm divided by the PQ outer exponent: ln(2) / M.
    /// </summary>
    private const float LogarithmScale = 0.6931471805599453F / M;

    /// <summary>
    /// The degree-1 expm1 coefficient: the reciprocal of 1 factorial.
    /// </summary>
    private const float Expm1FirstCoefficient = 1F;

    /// <summary>
    /// The degree-2 expm1 coefficient: the reciprocal of 2 factorial.
    /// </summary>
    private const float Expm1SecondCoefficient = 1F / 2F;

    /// <summary>
    /// The degree-3 expm1 coefficient: the reciprocal of 3 factorial.
    /// </summary>
    private const float Expm1ThirdCoefficient = 1F / 6F;

    /// <summary>
    /// The degree-4 expm1 coefficient: the reciprocal of 4 factorial.
    /// </summary>
    private const float Expm1FourthCoefficient = 1F / 24F;

    /// <summary>
    /// The degree-5 expm1 coefficient: the reciprocal of 5 factorial.
    /// </summary>
    private const float Expm1FifthCoefficient = 1F / 120F;

    /// <summary>
    /// The degree-6 expm1 coefficient: the reciprocal of 6 factorial.
    /// </summary>
    private const float Expm1SixthCoefficient = 1F / 720F;

    /// <summary>
    /// The degree-7 expm1 coefficient: the reciprocal of 7 factorial.
    /// </summary>
    private const float Expm1SeventhCoefficient = 1F / 5040F;

    /// <summary>
    /// Applies the fractional part of the inverse PQ inner exponent after its integer factor.
    /// </summary>
    private static readonly TensorPrimitives_.PowOperator InverseInnerPower = new((1F / N) - 6F);

    /// <summary>
    /// Applies the PQ inner exponent before evaluating the forward rational term.
    /// </summary>
    private static readonly TensorPrimitives_.PowOperator InnerPower = new(N);

    /// <summary>
    /// Applies the fractional part of the PQ outer exponent after its integer factor.
    /// </summary>
    private static readonly TensorPrimitives_.PowOperator OuterPower = new(M - 78F);

    /// <summary>
    /// Decodes nonnegative PQ components relative to 10000 cd/m².
    /// </summary>
    /// <param name="value">The nonnegative component magnitude, or independent SIMD component magnitudes.</param>
    /// <returns>The converted component magnitudes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float ExpandMagnitude(float value)
    {
        // Write x^(1/M) as 1+d. Evaluating expm1(log(x)/M) retains the small root offset before the PQ rational amplifies it.
        // ln(x) / M is log2(x) * ln(2) / M. Numerics.Log2 gives the same result as each lane of the SIMD overloads.
        // Thus a remainder pixel does not depend on the row length.
        float logarithm = Numerics.Log2(value) * LogarithmScale;

        // Positive-light PQ has log(C1) <= logarithm < log(C2/C3), or approximately [-0.179202,0.008741].
        // The degree-seven expm1 series has truncation error below 2.661e-11 on that interval, before float rounding.
        // For smaller finite inputs the series remains monotone and the numerator floor supplies zero light.
        // Zero and subnormal inputs give a logarithm from about -149 * ln(2) / M to -126 * ln(2) / M. The AVX-512 SIMD
        // logarithm gives negative infinity for zero. All of these give d < -RationalOffset, so the floored numerator gives zero light.
        // Without AVX-512, NaN and infinity give a finite logarithm more than log(C2/C3). The AVX-512 SIMD logarithm gives
        // NaN for NaN and infinity for infinity.
        // Thus the ratio below is negative or NaN, and the result is NaN.
        float polynomial = Expm1SeventhCoefficient;
        polynomial = float.MultiplyAddEstimate(polynomial, logarithm, Expm1SixthCoefficient);
        polynomial = float.MultiplyAddEstimate(polynomial, logarithm, Expm1FifthCoefficient);
        polynomial = float.MultiplyAddEstimate(polynomial, logarithm, Expm1FourthCoefficient);
        polynomial = float.MultiplyAddEstimate(polynomial, logarithm, Expm1ThirdCoefficient);
        polynomial = float.MultiplyAddEstimate(polynomial, logarithm, Expm1SecondCoefficient);
        polynomial = float.MultiplyAddEstimate(polynomial, logarithm, Expm1FirstCoefficient);
        float offset = logarithm * polynomial;

        // C2-C3 = 1-C1 exactly. Use the small offset directly instead of subtracting two values near nineteen.
        float numerator = MathF.Max(RationalOffset + offset, 0F);
        float denominator = float.MultiplyAddEstimate(-C3, offset, RationalOffset);
        float ratio = numerator / denominator;

        // Beyond the pole, the denominator is negative and the fractional power is undefined.
        // Pass NaN to the power operator so the caller applies its usual bounds for an undefined result.
        ratio = ratio < 0F ? float.NaN : ratio;

        // Split 1/N into its exact integer part and its float fractional remainder. This keeps the shared power approximation
        // from amplifying its logarithm error by the full inverse exponent. Integer powers use the same ordered products in every width.
        float square = ratio * ratio;
        float cube = square * ratio;
        return (cube * cube) * TensorPrimitives_.PowOperator.Invoke(ratio, in InverseInnerPower);
    }

    /// <summary>
    /// Decodes nonnegative PQ components relative to 10000 cd/m².
    /// </summary>
    /// <param name="value">The nonnegative component magnitude, or independent SIMD component magnitudes.</param>
    /// <returns>The converted component magnitudes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector128<float> ExpandMagnitude(Vector128<float> value)
    {
        Vector128<float> logarithm = Vector128.Multiply(Vector128_.Log2(value), Vector128.Create(LogarithmScale));

        // Each lane evaluates the same degree-seven expm1 series as the scalar path. No component widens or uses a lane loop.
        Vector128<float> polynomial = Vector128.Create(Expm1SeventhCoefficient);
        polynomial = Vector128.MultiplyAddEstimate(polynomial, logarithm, Vector128.Create(Expm1SixthCoefficient));
        polynomial = Vector128.MultiplyAddEstimate(polynomial, logarithm, Vector128.Create(Expm1FifthCoefficient));
        polynomial = Vector128.MultiplyAddEstimate(polynomial, logarithm, Vector128.Create(Expm1FourthCoefficient));
        polynomial = Vector128.MultiplyAddEstimate(polynomial, logarithm, Vector128.Create(Expm1ThirdCoefficient));
        polynomial = Vector128.MultiplyAddEstimate(polynomial, logarithm, Vector128.Create(Expm1SecondCoefficient));
        polynomial = Vector128.MultiplyAddEstimate(polynomial, logarithm, Vector128.Create(Expm1FirstCoefficient));
        Vector128<float> offset = Vector128.Multiply(logarithm, polynomial);

        Vector128<float> numerator = Vector128.Max(Vector128.Add(Vector128.Create(RationalOffset), offset), Vector128<float>.Zero);
        Vector128<float> denominator = Vector128.MultiplyAddEstimate(Vector128.Create(-C3), offset, Vector128.Create(RationalOffset));
        Vector128<float> ratio = Vector128.Divide(numerator, denominator);

        // Each lane keeps the scalar domain rule before the nonnegative power operation.
        ratio = Vector128.ConditionalSelect(Vector128.LessThan(ratio, Vector128<float>.Zero), Vector128.Create(float.NaN), ratio);

        Vector128<float> square = Vector128.Multiply(ratio, ratio);
        Vector128<float> cube = Vector128.Multiply(square, ratio);
        return Vector128.Multiply(Vector128.Multiply(cube, cube), TensorPrimitives_.PowOperator.Invoke(ratio, in InverseInnerPower));
    }

    /// <summary>
    /// Decodes nonnegative PQ components relative to 10000 cd/m².
    /// </summary>
    /// <param name="value">The nonnegative component magnitude, or independent SIMD component magnitudes.</param>
    /// <returns>The converted component magnitudes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector256<float> ExpandMagnitude(Vector256<float> value)
    {
        Vector256<float> logarithm = Vector256.Multiply(Vector256_.Log2(value), Vector256.Create(LogarithmScale));

        // Each lane evaluates the same degree-seven expm1 series as the scalar path. No component widens or uses a lane loop.
        Vector256<float> polynomial = Vector256.Create(Expm1SeventhCoefficient);
        polynomial = Vector256.MultiplyAddEstimate(polynomial, logarithm, Vector256.Create(Expm1SixthCoefficient));
        polynomial = Vector256.MultiplyAddEstimate(polynomial, logarithm, Vector256.Create(Expm1FifthCoefficient));
        polynomial = Vector256.MultiplyAddEstimate(polynomial, logarithm, Vector256.Create(Expm1FourthCoefficient));
        polynomial = Vector256.MultiplyAddEstimate(polynomial, logarithm, Vector256.Create(Expm1ThirdCoefficient));
        polynomial = Vector256.MultiplyAddEstimate(polynomial, logarithm, Vector256.Create(Expm1SecondCoefficient));
        polynomial = Vector256.MultiplyAddEstimate(polynomial, logarithm, Vector256.Create(Expm1FirstCoefficient));
        Vector256<float> offset = Vector256.Multiply(logarithm, polynomial);

        Vector256<float> numerator = Vector256.Max(Vector256.Add(Vector256.Create(RationalOffset), offset), Vector256<float>.Zero);
        Vector256<float> denominator = Vector256.MultiplyAddEstimate(Vector256.Create(-C3), offset, Vector256.Create(RationalOffset));
        Vector256<float> ratio = Vector256.Divide(numerator, denominator);

        // Each lane keeps the scalar domain rule before the nonnegative power operation.
        ratio = Vector256.ConditionalSelect(Vector256.LessThan(ratio, Vector256<float>.Zero), Vector256.Create(float.NaN), ratio);

        Vector256<float> square = Vector256.Multiply(ratio, ratio);
        Vector256<float> cube = Vector256.Multiply(square, ratio);
        return Vector256.Multiply(Vector256.Multiply(cube, cube), TensorPrimitives_.PowOperator.Invoke(ratio, in InverseInnerPower));
    }

    /// <summary>
    /// Decodes nonnegative PQ components relative to 10000 cd/m².
    /// </summary>
    /// <param name="value">The nonnegative component magnitude, or independent SIMD component magnitudes.</param>
    /// <returns>The converted component magnitudes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector512<float> ExpandMagnitude(Vector512<float> value)
    {
        Vector512<float> logarithm = Vector512.Multiply(Vector512_.Log2(value), Vector512.Create(LogarithmScale));

        // Each lane evaluates the same degree-seven expm1 series as the scalar path. No component widens or uses a lane loop.
        Vector512<float> polynomial = Vector512.Create(Expm1SeventhCoefficient);
        polynomial = Vector512.MultiplyAddEstimate(polynomial, logarithm, Vector512.Create(Expm1SixthCoefficient));
        polynomial = Vector512.MultiplyAddEstimate(polynomial, logarithm, Vector512.Create(Expm1FifthCoefficient));
        polynomial = Vector512.MultiplyAddEstimate(polynomial, logarithm, Vector512.Create(Expm1FourthCoefficient));
        polynomial = Vector512.MultiplyAddEstimate(polynomial, logarithm, Vector512.Create(Expm1ThirdCoefficient));
        polynomial = Vector512.MultiplyAddEstimate(polynomial, logarithm, Vector512.Create(Expm1SecondCoefficient));
        polynomial = Vector512.MultiplyAddEstimate(polynomial, logarithm, Vector512.Create(Expm1FirstCoefficient));
        Vector512<float> offset = Vector512.Multiply(logarithm, polynomial);

        Vector512<float> numerator = Vector512.Max(Vector512.Add(Vector512.Create(RationalOffset), offset), Vector512<float>.Zero);
        Vector512<float> denominator = Vector512.MultiplyAddEstimate(Vector512.Create(-C3), offset, Vector512.Create(RationalOffset));
        Vector512<float> ratio = Vector512.Divide(numerator, denominator);

        // Each lane keeps the scalar domain rule before the nonnegative power operation.
        ratio = Vector512.ConditionalSelect(Vector512.LessThan(ratio, Vector512<float>.Zero), Vector512.Create(float.NaN), ratio);

        Vector512<float> square = Vector512.Multiply(ratio, ratio);
        Vector512<float> cube = Vector512.Multiply(square, ratio);
        return Vector512.Multiply(Vector512.Multiply(cube, cube), TensorPrimitives_.PowOperator.Invoke(ratio, in InverseInnerPower));
    }

    /// <summary>
    /// Encodes nonnegative PQ components relative to 10000 cd/m².
    /// </summary>
    /// <param name="value">The nonnegative component magnitude, or independent SIMD component magnitudes.</param>
    /// <returns>The converted component magnitudes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float CompressMagnitude(float value)
    {
        float power = TensorPrimitives_.PowOperator.Invoke(value, in InnerPower);
        float numerator = C1 + (C2 * power);
        float denominator = 1F + (C3 * power);
        float ratio = numerator / denominator;

        // M = 78 + 0.84375 exactly. Apply the integer factor by squaring so the shared logarithm error is raised only to 0.84375.
        float square = ratio * ratio;
        float fourth = square * square;
        float eighth = fourth * fourth;
        float sixteenth = eighth * eighth;
        float thirtySecond = sixteenth * sixteenth;
        float sixtyFourth = thirtySecond * thirtySecond;
        float integer = ((sixtyFourth * eighth) * fourth) * square;
        return integer * TensorPrimitives_.PowOperator.Invoke(ratio, in OuterPower);
    }

    /// <summary>
    /// Encodes nonnegative PQ components relative to 10000 cd/m².
    /// </summary>
    /// <param name="value">The nonnegative component magnitude, or independent SIMD component magnitudes.</param>
    /// <returns>The converted component magnitudes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector128<float> CompressMagnitude(Vector128<float> value)
    {
        Vector128<float> power = TensorPrimitives_.PowOperator.Invoke(value, in InnerPower);
        Vector128<float> numerator = Vector128.Add(Vector128.Create(C1), Vector128.Multiply(Vector128.Create(C2), power));
        Vector128<float> denominator = Vector128.Add(Vector128.Create(1F), Vector128.Multiply(Vector128.Create(C3), power));
        Vector128<float> ratio = Vector128.Divide(numerator, denominator);

        // The integer multiplication tree and fractional remainder match the scalar path.
        Vector128<float> square = Vector128.Multiply(ratio, ratio);
        Vector128<float> fourth = Vector128.Multiply(square, square);
        Vector128<float> eighth = Vector128.Multiply(fourth, fourth);
        Vector128<float> sixteenth = Vector128.Multiply(eighth, eighth);
        Vector128<float> thirtySecond = Vector128.Multiply(sixteenth, sixteenth);
        Vector128<float> sixtyFourth = Vector128.Multiply(thirtySecond, thirtySecond);
        Vector128<float> integer = Vector128.Multiply(Vector128.Multiply(Vector128.Multiply(sixtyFourth, eighth), fourth), square);
        return Vector128.Multiply(integer, TensorPrimitives_.PowOperator.Invoke(ratio, in OuterPower));
    }

    /// <summary>
    /// Encodes nonnegative PQ components relative to 10000 cd/m².
    /// </summary>
    /// <param name="value">The nonnegative component magnitude, or independent SIMD component magnitudes.</param>
    /// <returns>The converted component magnitudes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector256<float> CompressMagnitude(Vector256<float> value)
    {
        Vector256<float> power = TensorPrimitives_.PowOperator.Invoke(value, in InnerPower);
        Vector256<float> numerator = Vector256.Add(Vector256.Create(C1), Vector256.Multiply(Vector256.Create(C2), power));
        Vector256<float> denominator = Vector256.Add(Vector256.Create(1F), Vector256.Multiply(Vector256.Create(C3), power));
        Vector256<float> ratio = Vector256.Divide(numerator, denominator);

        // The integer multiplication tree and fractional remainder match the scalar path.
        Vector256<float> square = Vector256.Multiply(ratio, ratio);
        Vector256<float> fourth = Vector256.Multiply(square, square);
        Vector256<float> eighth = Vector256.Multiply(fourth, fourth);
        Vector256<float> sixteenth = Vector256.Multiply(eighth, eighth);
        Vector256<float> thirtySecond = Vector256.Multiply(sixteenth, sixteenth);
        Vector256<float> sixtyFourth = Vector256.Multiply(thirtySecond, thirtySecond);
        Vector256<float> integer = Vector256.Multiply(Vector256.Multiply(Vector256.Multiply(sixtyFourth, eighth), fourth), square);
        return Vector256.Multiply(integer, TensorPrimitives_.PowOperator.Invoke(ratio, in OuterPower));
    }

    /// <summary>
    /// Encodes nonnegative PQ components relative to 10000 cd/m².
    /// </summary>
    /// <param name="value">The nonnegative component magnitude, or independent SIMD component magnitudes.</param>
    /// <returns>The converted component magnitudes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector512<float> CompressMagnitude(Vector512<float> value)
    {
        Vector512<float> power = TensorPrimitives_.PowOperator.Invoke(value, in InnerPower);
        Vector512<float> numerator = Vector512.Add(Vector512.Create(C1), Vector512.Multiply(Vector512.Create(C2), power));
        Vector512<float> denominator = Vector512.Add(Vector512.Create(1F), Vector512.Multiply(Vector512.Create(C3), power));
        Vector512<float> ratio = Vector512.Divide(numerator, denominator);

        // The integer multiplication tree and fractional remainder match the scalar path.
        Vector512<float> square = Vector512.Multiply(ratio, ratio);
        Vector512<float> fourth = Vector512.Multiply(square, square);
        Vector512<float> eighth = Vector512.Multiply(fourth, fourth);
        Vector512<float> sixteenth = Vector512.Multiply(eighth, eighth);
        Vector512<float> thirtySecond = Vector512.Multiply(sixteenth, sixteenth);
        Vector512<float> sixtyFourth = Vector512.Multiply(thirtySecond, thirtySecond);
        Vector512<float> integer = Vector512.Multiply(Vector512.Multiply(Vector512.Multiply(sixtyFourth, eighth), fourth), square);
        return Vector512.Multiply(integer, TensorPrimitives_.PowOperator.Invoke(ratio, in OuterPower));
    }

    /// <summary>
    /// Applies the PQ transfer curve to nonnegative components, and applies the luminance normalization.
    /// </summary>
    /// <remarks>
    /// The prepared value is the positive finite normalization factor. The caller calculates it from a validated peak luminance.
    /// <see cref="CompandingUtilities.SymmetricCurve{TCurve, TParameter}"/> applies this curve to signed components.
    /// </remarks>
    internal readonly struct Curve : CompandingUtilities.ICompandingCurve<float>
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Expand(float value, float parameter) => ExpandMagnitude(value) * parameter;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Expand(Vector128<float> value, float parameter)
            => Vector128.Multiply(ExpandMagnitude(value), Vector128.Create(parameter));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Expand(Vector256<float> value, float parameter)
            => Vector256.Multiply(ExpandMagnitude(value), Vector256.Create(parameter));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Expand(Vector512<float> value, float parameter)
            => Vector512.Multiply(ExpandMagnitude(value), Vector512.Create(parameter));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Compress(float value, float parameter)
        {
            // PQ has a nonzero mathematical code at zero light. Zero light keeps the exact zero code.
            float result = CompressMagnitude(value * parameter);
            return value == 0F ? 0F : result;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Compress(Vector128<float> value, float parameter)
        {
            // PQ has a nonzero mathematical code at zero light. Zero light keeps the exact zero code.
            Vector128<float> result = CompressMagnitude(Vector128.Multiply(value, Vector128.Create(parameter)));
            return Vector128.ConditionalSelect(Vector128.Equals(value, Vector128<float>.Zero), Vector128<float>.Zero, result);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Compress(Vector256<float> value, float parameter)
        {
            // PQ has a nonzero mathematical code at zero light. Zero light keeps the exact zero code.
            Vector256<float> result = CompressMagnitude(Vector256.Multiply(value, Vector256.Create(parameter)));
            return Vector256.ConditionalSelect(Vector256.Equals(value, Vector256<float>.Zero), Vector256<float>.Zero, result);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Compress(Vector512<float> value, float parameter)
        {
            // PQ has a nonzero mathematical code at zero light. Zero light keeps the exact zero code.
            Vector512<float> result = CompressMagnitude(Vector512.Multiply(value, Vector512.Create(parameter)));
            return Vector512.ConditionalSelect(Vector512.Equals(value, Vector512<float>.Zero), Vector512<float>.Zero, result);
        }
    }
}
