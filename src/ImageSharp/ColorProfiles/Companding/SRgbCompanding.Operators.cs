// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.ColorProfiles.Companding;

/// <content>
/// Provides scalar and SIMD curves for extended-range companding.
/// </content>
public static partial class SRgbCompanding
{
    /// <summary>
    /// The slope of the linear segment in the compression direction.
    /// </summary>
    internal const float LinearSlope = 12.92F;

    /// <summary>
    /// The exponent of the power segment in the expansion direction.
    /// </summary>
    private const float ExpandExponent = 2.4F;

    // The coefficients of P(x) / Q(x), a (4,4) rational approximation of ((x + 0.055) / 1.055)^2.4 for x in [0.04045, 1].
    // The coefficient with index i multiplies x^i.
    private const float ExpandNumerator0 = 2.200248328e-04F;
    private const float ExpandNumerator1 = 1.043637593e-02F;
    private const float ExpandNumerator2 = 1.624820318e-01F;
    private const float ExpandNumerator3 = 7.961564959e-01F;
    private const float ExpandNumerator4 = 8.210152774e-01F;
    private const float ExpandDenominator0 = 2.631846970e-01F;
    private const float ExpandDenominator1 = 1.076976492e+00F;
    private const float ExpandDenominator2 = 4.987528350e-01F;
    private const float ExpandDenominator3 = -5.512498495e-02F;
    private const float ExpandDenominator4 = 6.521209011e-03F;

    // The coefficients of P(s) / Q(s), a (4,4) rational approximation of 1.055 * x^(1 / 2.4) - 0.055 for x in [0.0031308, 1].
    // The variable s is the square root of x. The coefficient with index i multiplies s^i.
    private const float CompressNumerator0 = -5.135152395e-04F;
    private const float CompressNumerator1 = 5.287254571e-03F;
    private const float CompressNumerator2 = 3.903842876e-01F;
    private const float CompressNumerator3 = 1.474205315e+00F;
    private const float CompressNumerator4 = 7.352629620e-01F;
    private const float CompressDenominator0 = 1.004519624e-02F;
    private const float CompressDenominator1 = 3.036675394e-01F;
    private const float CompressDenominator2 = 1.340816930e+00F;
    private const float CompressDenominator3 = 9.258482155e-01F;
    private const float CompressDenominator4 = 2.424867759e-02F;

    // The coefficients of a degree 4 polynomial in r that interpolates 2^(0.4 * r) at r = 0, 1, 2, 3 and 4.
    // The coefficient with index i multiplies r^i. The coefficient of r^0 is one.
    // The float evaluation at these points is within one unit in the last place.
    private const float ExpandScale1 = 2.767322659e-01F;
    private const float ExpandScale2 = 3.951060027e-02F;
    private const float ExpandScale3 = 2.830824815e-03F;
    private const float ExpandScale4 = 4.342253960e-04F;

    // The coefficients of a degree 5 polynomial in r that interpolates 2^(r / 6) at r = 0, 1, 2, 3, 4 and 5.
    // The coefficient with index i multiplies r^i. The coefficient of r^0 is one.
    // The float evaluation at these points is within one unit in the last place.
    private const float CompressScale1 = 1.155250371e-01F;
    private const float CompressScale2 = 6.671804935e-03F;
    private const float CompressScale3 = 2.578990825e-04F;
    private const float CompressScale4 = 7.075961094e-06F;
    private const float CompressScale5 = 2.295230672e-07F;

    /// <summary>
    /// The published IEC 61966-2-1 coefficients of the sRGB curve.
    /// </summary>
    internal readonly struct Coefficients : CompandingUtilities.ITransferCoefficients
    {
        /// <inheritdoc/>
        public static float Scale => 1.055F;

        /// <inheritdoc/>
        public static float Offset => 0.055F;

        /// <inheritdoc/>
        public static float NonlinearThreshold => 0.04045F;

        /// <inheritdoc/>
        /// <remarks>
        /// IEC 61966-2-1 gives 0.0031308. This value is the float quotient of the nonlinear threshold and the linear slope.
        /// </remarks>
        public static float LinearThreshold => 0.04045F / LinearSlope;
    }

    /// <summary>
    /// Applies the sRGB curve shape with a linear segment and a power segment. The coefficients come from <typeparamref name="TCoefficients"/>.
    /// </summary>
    /// <remarks>
    /// The curve accepts nonnegative components. <see cref="CompandingUtilities.SymmetricCurve{TCurve}"/> applies it to signed components.
    /// IEC 61966-2-1 and ITU-T H.273 use this shape with different coefficients.
    /// </remarks>
    /// <typeparam name="TCoefficients">The coefficients of the curve.</typeparam>
    internal readonly struct PowerCurve<TCoefficients> : CompandingUtilities.ICompandingCurve
        where TCoefficients : CompandingUtilities.ITransferCoefficients
    {
        /// <inheritdoc/>
        public static float Expand(float value)
            => value <= TCoefficients.NonlinearThreshold
            ? value / LinearSlope
            : Numerics.Pow((value + TCoefficients.Offset) / TCoefficients.Scale, ExpandExponent);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Expand(Vector128<float> value)
        {
            Vector128<float> linear = Vector128.Divide(value, Vector128.Create(LinearSlope));
            Vector128<float> basis = Vector128.Divide(Vector128.Add(value, Vector128.Create(TCoefficients.Offset)), Vector128.Create(TCoefficients.Scale));
            Vector128<float> nonlinear = Vector128_.Pow(basis, ExpandExponent);
            Vector128<float> result = Vector128.ConditionalSelect(
                Vector128.LessThanOrEqual(value, Vector128.Create(TCoefficients.NonlinearThreshold)),
                linear,
                nonlinear);

            return result;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Expand(Vector256<float> value)
        {
            Vector256<float> linear = Vector256.Divide(value, Vector256.Create(LinearSlope));
            Vector256<float> basis = Vector256.Divide(Vector256.Add(value, Vector256.Create(TCoefficients.Offset)), Vector256.Create(TCoefficients.Scale));
            Vector256<float> nonlinear = Vector256_.Pow(basis, ExpandExponent);
            Vector256<float> result = Vector256.ConditionalSelect(
                Vector256.LessThanOrEqual(value, Vector256.Create(TCoefficients.NonlinearThreshold)),
                linear,
                nonlinear);

            return result;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Expand(Vector512<float> value)
        {
            Vector512<float> linear = Vector512.Divide(value, Vector512.Create(LinearSlope));
            Vector512<float> basis = Vector512.Divide(Vector512.Add(value, Vector512.Create(TCoefficients.Offset)), Vector512.Create(TCoefficients.Scale));
            Vector512<float> nonlinear = Vector512_.Pow(basis, ExpandExponent);
            Vector512<float> result = Vector512.ConditionalSelect(
                Vector512.LessThanOrEqual(value, Vector512.Create(TCoefficients.NonlinearThreshold)),
                linear,
                nonlinear);

            return result;
        }

        /// <inheritdoc/>
        public static float Compress(float value)
            => value <= TCoefficients.LinearThreshold
            ? value * LinearSlope
            : (TCoefficients.Scale * Numerics.Pow(value, 1F / ExpandExponent)) - TCoefficients.Offset;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Compress(Vector128<float> value)
        {
            Vector128<float> linear = Vector128.Multiply(value, Vector128.Create(LinearSlope));
            Vector128<float> power = Vector128_.Pow(value, 1F / ExpandExponent);
            Vector128<float> nonlinear = (Vector128.Create(TCoefficients.Scale) * power) - Vector128.Create(TCoefficients.Offset);
            Vector128<float> result = Vector128.ConditionalSelect(
                Vector128.LessThanOrEqual(value, Vector128.Create(TCoefficients.LinearThreshold)),
                linear,
                nonlinear);

            return result;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Compress(Vector256<float> value)
        {
            Vector256<float> linear = Vector256.Multiply(value, Vector256.Create(LinearSlope));
            Vector256<float> power = Vector256_.Pow(value, 1F / ExpandExponent);
            Vector256<float> nonlinear = (Vector256.Create(TCoefficients.Scale) * power) - Vector256.Create(TCoefficients.Offset);
            Vector256<float> result = Vector256.ConditionalSelect(
                Vector256.LessThanOrEqual(value, Vector256.Create(TCoefficients.LinearThreshold)),
                linear,
                nonlinear);

            return result;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Compress(Vector512<float> value)
        {
            Vector512<float> linear = Vector512.Multiply(value, Vector512.Create(LinearSlope));
            Vector512<float> power = Vector512_.Pow(value, 1F / ExpandExponent);
            Vector512<float> nonlinear = (Vector512.Create(TCoefficients.Scale) * power) - Vector512.Create(TCoefficients.Offset);
            Vector512<float> result = Vector512.ConditionalSelect(
                Vector512.LessThanOrEqual(value, Vector512.Create(TCoefficients.LinearThreshold)),
                linear,
                nonlinear);

            return result;
        }
    }

    /// <summary>
    /// Applies the sRGB curve with the published IEC 61966-2-1 coefficients.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Components from the junction to one use a (4,4) rational approximation in place of the power segment.
    /// For SDR expansion, the SRgbCompandingComparison benchmark measured about five times the throughput of the power curve.
    /// Expansion uses a rational approximation in the input. A sampled measurement gave a maximum error of 0.00076% of the exact result on [0.04045, 1].
    /// Compression uses a rational approximation in the square root of the input.
    /// </para>
    /// <para>
    /// Components more than one use a range reduction. A power of two moves the component into the interval of the rational approximation.
    /// Then a factor, a power of two times the value of a polynomial, puts back the removed part of the power segment.
    /// The curve accepts nonnegative components. <see cref="CompandingUtilities.SymmetricCurve{TCurve}"/> applies it to signed components.
    /// </para>
    /// </remarks>
    internal readonly struct Curve : CompandingUtilities.ICompandingCurve
    {
        /// <inheritdoc/>
        public static float Expand(float value)
        {
            if (value <= Coefficients.NonlinearThreshold)
            {
                return value / LinearSlope;
            }

            // NaN skips the range reduction. The polynomials then give NaN, the same result as the NaN lanes of the SIMD methods.
            float x = value;
            int exponent = 0;
            bool extended = value > 1F;
            if (extended)
            {
                // Infinity gives infinity.
                if (float.IsPositiveInfinity(value))
                {
                    return value;
                }

                // Write value + offset as m * 2^k with m in [0.5, 1). The SIMD methods explain the reduction.
                int bits = BitConverter.SingleToInt32Bits(value + Coefficients.Offset);
                x = BitConverter.Int32BitsToSingle((bits & 0x007FFFFF) | 0x3F000000) - Coefficients.Offset;
                exponent = Math.Min((int)((uint)bits >> 23) - 126, 56);
            }

            // Horner's scheme starts from the highest coefficient of each polynomial.
            float numerator = float.MultiplyAddEstimate(ExpandNumerator4, x, ExpandNumerator3);
            numerator = float.MultiplyAddEstimate(numerator, x, ExpandNumerator2);
            numerator = float.MultiplyAddEstimate(numerator, x, ExpandNumerator1);
            numerator = float.MultiplyAddEstimate(numerator, x, ExpandNumerator0);

            float denominator = float.MultiplyAddEstimate(ExpandDenominator4, x, ExpandDenominator3);
            denominator = float.MultiplyAddEstimate(denominator, x, ExpandDenominator2);
            denominator = float.MultiplyAddEstimate(denominator, x, ExpandDenominator1);
            denominator = float.MultiplyAddEstimate(denominator, x, ExpandDenominator0);

            float result = numerator / denominator;
            if (extended)
            {
                int quotient = (exponent * 52) >> 8;
                float remainder = exponent - (quotient * 5);
                float power = BitConverter.Int32BitsToSingle((exponent + quotient + 127) << 23);

                float fraction = float.MultiplyAddEstimate(ExpandScale4, remainder, ExpandScale3);
                fraction = float.MultiplyAddEstimate(fraction, remainder, ExpandScale2);
                fraction = float.MultiplyAddEstimate(fraction, remainder, ExpandScale1);
                fraction = float.MultiplyAddEstimate(fraction, remainder, 1F);

                result = result * (fraction * power) * power;
            }

            return result;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Expand(Vector128<float> value)
        {
            // Only a register with a lane more than one, or a NaN lane, uses the range reduction. SDR registers do not.
            // NaN fails the comparison and goes to the range reduction. The result is NaN, as in the scalar method.
            Vector128<float> fitted = Vector128.LessThanOrEqual(value, Vector128<float>.One);
            bool extended = fitted.AsUInt32() != Vector128<uint>.AllBitsSet;
            Vector128<float> x = value;
            Vector128<int> exponent = default;
            if (extended)
            {
                // Write value + offset as m * 2^k with m in [0.5, 1). Binary32 exponent bits e give k = e - 126.
                // Then ((value + offset) / scale)^2.4 = 2^(2.4 * k) * ((m - offset + offset) / scale)^2.4.
                // Thus the curve of value is 2^(2.4 * k) times the curve of m - offset. The rational approximation covers m - offset in [0.445, 0.945).
                Vector128<int> bits = (value + Vector128.Create(Coefficients.Offset)).AsInt32();
                Vector128<float> mantissa = ((bits & Vector128.Create(0x007FFFFF)) | Vector128.Create(0x3F000000)).AsSingle();
                x = Vector128.ConditionalSelect(fitted, value, mantissa - Vector128.Create(Coefficients.Offset));

                // A k of 55 or more gives a result more than float.MaxValue. The limit 56 keeps the result infinite and the scale bits below valid.
                exponent = Vector128.Min(Vector128.ShiftRightLogical(bits, 23) - Vector128.Create(126), Vector128.Create(56));
            }

            // Horner's scheme starts from the highest coefficient of each polynomial.
            Vector128<float> numerator = Vector128.MultiplyAddEstimate(Vector128.Create(ExpandNumerator4), x, Vector128.Create(ExpandNumerator3));
            numerator = Vector128.MultiplyAddEstimate(numerator, x, Vector128.Create(ExpandNumerator2));
            numerator = Vector128.MultiplyAddEstimate(numerator, x, Vector128.Create(ExpandNumerator1));
            numerator = Vector128.MultiplyAddEstimate(numerator, x, Vector128.Create(ExpandNumerator0));

            Vector128<float> denominator = Vector128.MultiplyAddEstimate(Vector128.Create(ExpandDenominator4), x, Vector128.Create(ExpandDenominator3));
            denominator = Vector128.MultiplyAddEstimate(denominator, x, Vector128.Create(ExpandDenominator2));
            denominator = Vector128.MultiplyAddEstimate(denominator, x, Vector128.Create(ExpandDenominator1));
            denominator = Vector128.MultiplyAddEstimate(denominator, x, Vector128.Create(ExpandDenominator0));

            // The linear segment shares the division. Its lanes divide the value by the linear slope, as the scalar method does.
            Vector128<float> linear = Vector128.LessThanOrEqual(value, Vector128.Create(Coefficients.NonlinearThreshold));
            numerator = Vector128.ConditionalSelect(linear, value, numerator);
            denominator = Vector128.ConditionalSelect(linear, Vector128.Create(LinearSlope), denominator);
            Vector128<float> result = numerator / denominator;

            if (extended)
            {
                // Split k = 5 * q + r with r from 0 to 4. Then 2.4 * k = 2 * (k + q) + 0.4 * r.
                // (k * 52) >> 8 is k / 5 rounded down for k from 0 to 63. The selection below discards the values of the fitted lanes.
                Vector128<int> quotient = Vector128.ShiftRightLogical(exponent * Vector128.Create(52), 8);
                Vector128<float> remainder = Vector128.ConvertToSingle(exponent - (quotient * Vector128.Create(5)));
                Vector128<float> power = Vector128.ShiftLeft(exponent + quotient + Vector128.Create(127), 23).AsSingle();

                // The interpolation polynomial gives 2^(0.4 * r).
                Vector128<float> fraction = Vector128.MultiplyAddEstimate(Vector128.Create(ExpandScale4), remainder, Vector128.Create(ExpandScale3));
                fraction = Vector128.MultiplyAddEstimate(fraction, remainder, Vector128.Create(ExpandScale2));
                fraction = Vector128.MultiplyAddEstimate(fraction, remainder, Vector128.Create(ExpandScale1));
                fraction = Vector128.MultiplyAddEstimate(fraction, remainder, Vector128<float>.One);

                // The factor 2^(2.4 * k) is 2^(2 * (k + q)) * 2^(0.4 * r). Two multiplications by the power 2^(k + q) keep each factor normal.
                // A multiplication by a power of two is exact until the result overflows to infinity.
                Vector128<float> reduced = result * (fraction * power) * power;
                result = Vector128.ConditionalSelect(fitted, result, reduced);

                // Infinity gives infinity and NaN gives NaN.
                result = Vector128.ConditionalSelect(Vector128.LessThan(value, Vector128.Create(float.PositiveInfinity)), result, value);
            }

            return result;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Expand(Vector256<float> value)
        {
            // Only a register with a lane more than one, or a NaN lane, uses the range reduction. SDR registers do not.
            // NaN fails the comparison and goes to the range reduction. The result is NaN, as in the scalar method.
            Vector256<float> fitted = Vector256.LessThanOrEqual(value, Vector256<float>.One);
            bool extended = fitted.AsUInt32() != Vector256<uint>.AllBitsSet;
            Vector256<float> x = value;
            Vector256<int> exponent = default;
            if (extended)
            {
                // Write value + offset as m * 2^k with m in [0.5, 1). Binary32 exponent bits e give k = e - 126.
                // Then ((value + offset) / scale)^2.4 = 2^(2.4 * k) * ((m - offset + offset) / scale)^2.4.
                // Thus the curve of value is 2^(2.4 * k) times the curve of m - offset. The rational approximation covers m - offset in [0.445, 0.945).
                Vector256<int> bits = (value + Vector256.Create(Coefficients.Offset)).AsInt32();
                Vector256<float> mantissa = ((bits & Vector256.Create(0x007FFFFF)) | Vector256.Create(0x3F000000)).AsSingle();
                x = Vector256.ConditionalSelect(fitted, value, mantissa - Vector256.Create(Coefficients.Offset));

                // A k of 55 or more gives a result more than float.MaxValue. The limit 56 keeps the result infinite and the scale bits below valid.
                exponent = Vector256.Min(Vector256.ShiftRightLogical(bits, 23) - Vector256.Create(126), Vector256.Create(56));
            }

            // Horner's scheme starts from the highest coefficient of each polynomial.
            Vector256<float> numerator = Vector256.MultiplyAddEstimate(Vector256.Create(ExpandNumerator4), x, Vector256.Create(ExpandNumerator3));
            numerator = Vector256.MultiplyAddEstimate(numerator, x, Vector256.Create(ExpandNumerator2));
            numerator = Vector256.MultiplyAddEstimate(numerator, x, Vector256.Create(ExpandNumerator1));
            numerator = Vector256.MultiplyAddEstimate(numerator, x, Vector256.Create(ExpandNumerator0));

            Vector256<float> denominator = Vector256.MultiplyAddEstimate(Vector256.Create(ExpandDenominator4), x, Vector256.Create(ExpandDenominator3));
            denominator = Vector256.MultiplyAddEstimate(denominator, x, Vector256.Create(ExpandDenominator2));
            denominator = Vector256.MultiplyAddEstimate(denominator, x, Vector256.Create(ExpandDenominator1));
            denominator = Vector256.MultiplyAddEstimate(denominator, x, Vector256.Create(ExpandDenominator0));

            // The linear segment shares the division. Its lanes divide the value by the linear slope, as the scalar method does.
            Vector256<float> linear = Vector256.LessThanOrEqual(value, Vector256.Create(Coefficients.NonlinearThreshold));
            numerator = Vector256.ConditionalSelect(linear, value, numerator);
            denominator = Vector256.ConditionalSelect(linear, Vector256.Create(LinearSlope), denominator);
            Vector256<float> result = numerator / denominator;

            if (extended)
            {
                // Split k = 5 * q + r with r from 0 to 4. Then 2.4 * k = 2 * (k + q) + 0.4 * r.
                // (k * 52) >> 8 is k / 5 rounded down for k from 0 to 63. The selection below discards the values of the fitted lanes.
                Vector256<int> quotient = Vector256.ShiftRightLogical(exponent * Vector256.Create(52), 8);
                Vector256<float> remainder = Vector256.ConvertToSingle(exponent - (quotient * Vector256.Create(5)));
                Vector256<float> power = Vector256.ShiftLeft(exponent + quotient + Vector256.Create(127), 23).AsSingle();

                // The interpolation polynomial gives 2^(0.4 * r).
                Vector256<float> fraction = Vector256.MultiplyAddEstimate(Vector256.Create(ExpandScale4), remainder, Vector256.Create(ExpandScale3));
                fraction = Vector256.MultiplyAddEstimate(fraction, remainder, Vector256.Create(ExpandScale2));
                fraction = Vector256.MultiplyAddEstimate(fraction, remainder, Vector256.Create(ExpandScale1));
                fraction = Vector256.MultiplyAddEstimate(fraction, remainder, Vector256<float>.One);

                // The factor 2^(2.4 * k) is 2^(2 * (k + q)) * 2^(0.4 * r). Two multiplications by the power 2^(k + q) keep each factor normal.
                // A multiplication by a power of two is exact until the result overflows to infinity.
                Vector256<float> reduced = result * (fraction * power) * power;
                result = Vector256.ConditionalSelect(fitted, result, reduced);

                // Infinity gives infinity and NaN gives NaN.
                result = Vector256.ConditionalSelect(Vector256.LessThan(value, Vector256.Create(float.PositiveInfinity)), result, value);
            }

            return result;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Expand(Vector512<float> value)
        {
            // Only a register with a lane more than one, or a NaN lane, uses the range reduction. SDR registers do not.
            // NaN fails the comparison and goes to the range reduction. The result is NaN, as in the scalar method.
            Vector512<float> fitted = Vector512.LessThanOrEqual(value, Vector512<float>.One);
            bool extended = fitted.AsUInt32() != Vector512<uint>.AllBitsSet;
            Vector512<float> x = value;
            Vector512<int> exponent = default;
            if (extended)
            {
                // Write value + offset as m * 2^k with m in [0.5, 1). Binary32 exponent bits e give k = e - 126.
                // Then ((value + offset) / scale)^2.4 = 2^(2.4 * k) * ((m - offset + offset) / scale)^2.4.
                // Thus the curve of value is 2^(2.4 * k) times the curve of m - offset. The rational approximation covers m - offset in [0.445, 0.945).
                Vector512<int> bits = (value + Vector512.Create(Coefficients.Offset)).AsInt32();
                Vector512<float> mantissa = ((bits & Vector512.Create(0x007FFFFF)) | Vector512.Create(0x3F000000)).AsSingle();
                x = Vector512.ConditionalSelect(fitted, value, mantissa - Vector512.Create(Coefficients.Offset));

                // A k of 55 or more gives a result more than float.MaxValue. The limit 56 keeps the result infinite and the scale bits below valid.
                exponent = Vector512.Min(Vector512.ShiftRightLogical(bits, 23) - Vector512.Create(126), Vector512.Create(56));
            }

            // Horner's scheme starts from the highest coefficient of each polynomial.
            Vector512<float> numerator = Vector512.MultiplyAddEstimate(Vector512.Create(ExpandNumerator4), x, Vector512.Create(ExpandNumerator3));
            numerator = Vector512.MultiplyAddEstimate(numerator, x, Vector512.Create(ExpandNumerator2));
            numerator = Vector512.MultiplyAddEstimate(numerator, x, Vector512.Create(ExpandNumerator1));
            numerator = Vector512.MultiplyAddEstimate(numerator, x, Vector512.Create(ExpandNumerator0));

            Vector512<float> denominator = Vector512.MultiplyAddEstimate(Vector512.Create(ExpandDenominator4), x, Vector512.Create(ExpandDenominator3));
            denominator = Vector512.MultiplyAddEstimate(denominator, x, Vector512.Create(ExpandDenominator2));
            denominator = Vector512.MultiplyAddEstimate(denominator, x, Vector512.Create(ExpandDenominator1));
            denominator = Vector512.MultiplyAddEstimate(denominator, x, Vector512.Create(ExpandDenominator0));

            // The linear segment shares the division. Its lanes divide the value by the linear slope, as the scalar method does.
            Vector512<float> linear = Vector512.LessThanOrEqual(value, Vector512.Create(Coefficients.NonlinearThreshold));
            numerator = Vector512.ConditionalSelect(linear, value, numerator);
            denominator = Vector512.ConditionalSelect(linear, Vector512.Create(LinearSlope), denominator);
            Vector512<float> result = numerator / denominator;

            if (extended)
            {
                // Split k = 5 * q + r with r from 0 to 4. Then 2.4 * k = 2 * (k + q) + 0.4 * r.
                // (k * 52) >> 8 is k / 5 rounded down for k from 0 to 63. The selection below discards the values of the fitted lanes.
                Vector512<int> quotient = Vector512.ShiftRightLogical(exponent * Vector512.Create(52), 8);
                Vector512<float> remainder = Vector512.ConvertToSingle(exponent - (quotient * Vector512.Create(5)));
                Vector512<float> power = Vector512.ShiftLeft(exponent + quotient + Vector512.Create(127), 23).AsSingle();

                // The interpolation polynomial gives 2^(0.4 * r).
                Vector512<float> fraction = Vector512.MultiplyAddEstimate(Vector512.Create(ExpandScale4), remainder, Vector512.Create(ExpandScale3));
                fraction = Vector512.MultiplyAddEstimate(fraction, remainder, Vector512.Create(ExpandScale2));
                fraction = Vector512.MultiplyAddEstimate(fraction, remainder, Vector512.Create(ExpandScale1));
                fraction = Vector512.MultiplyAddEstimate(fraction, remainder, Vector512<float>.One);

                // The factor 2^(2.4 * k) is 2^(2 * (k + q)) * 2^(0.4 * r). Two multiplications by the power 2^(k + q) keep each factor normal.
                // A multiplication by a power of two is exact until the result overflows to infinity.
                Vector512<float> reduced = result * (fraction * power) * power;
                result = Vector512.ConditionalSelect(fitted, result, reduced);

                // Infinity gives infinity and NaN gives NaN.
                result = Vector512.ConditionalSelect(Vector512.LessThan(value, Vector512.Create(float.PositiveInfinity)), result, value);
            }

            return result;
        }

        /// <inheritdoc/>
        public static float Compress(float value)
        {
            if (value <= Coefficients.LinearThreshold)
            {
                return value * LinearSlope;
            }

            // NaN skips the range reduction. The polynomials then give NaN, the same result as the NaN lanes of the SIMD methods.
            // The variable of the polynomials is the square root of the magnitude.
            float root = MathF.Sqrt(value);
            int exponent = 0;
            bool extended = value > 1F;
            if (extended)
            {
                // Infinity gives infinity.
                if (float.IsPositiveInfinity(value))
                {
                    return value;
                }

                // Write the root as m * 2^j with m in [0.5, 1). The SIMD methods explain the reduction.
                int bits = BitConverter.SingleToInt32Bits(root);
                root = BitConverter.Int32BitsToSingle((bits & 0x007FFFFF) | 0x3F000000);
                exponent = (int)((uint)bits >> 23) - 126;
            }

            // Horner's scheme starts from the highest coefficient of each polynomial.
            float numerator = float.MultiplyAddEstimate(CompressNumerator4, root, CompressNumerator3);
            numerator = float.MultiplyAddEstimate(numerator, root, CompressNumerator2);
            numerator = float.MultiplyAddEstimate(numerator, root, CompressNumerator1);
            numerator = float.MultiplyAddEstimate(numerator, root, CompressNumerator0);

            float denominator = float.MultiplyAddEstimate(CompressDenominator4, root, CompressDenominator3);
            denominator = float.MultiplyAddEstimate(denominator, root, CompressDenominator2);
            denominator = float.MultiplyAddEstimate(denominator, root, CompressDenominator1);
            denominator = float.MultiplyAddEstimate(denominator, root, CompressDenominator0);

            float result = numerator / denominator;
            if (extended)
            {
                int product = exponent * 5;
                int quotient = (product * 171) >> 10;
                float remainder = product - (quotient * 6);
                float power = BitConverter.Int32BitsToSingle((quotient + 127) << 23);

                float fraction = float.MultiplyAddEstimate(CompressScale5, remainder, CompressScale4);
                fraction = float.MultiplyAddEstimate(fraction, remainder, CompressScale3);
                fraction = float.MultiplyAddEstimate(fraction, remainder, CompressScale2);
                fraction = float.MultiplyAddEstimate(fraction, remainder, CompressScale1);
                fraction = float.MultiplyAddEstimate(fraction, remainder, 1F);

                result = float.MultiplyAddEstimate(result + Coefficients.Offset, fraction * power, -Coefficients.Offset);
            }

            return result;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Compress(Vector128<float> value)
        {
            // Only a register with a lane more than one, or a NaN lane, uses the range reduction. SDR registers do not.
            // NaN fails the comparison and goes to the range reduction. The result is NaN, as in the scalar method.
            // The variable of the polynomials is the square root of the magnitude.
            Vector128<float> root = Vector128.Sqrt(value);
            Vector128<float> fitted = Vector128.LessThanOrEqual(value, Vector128<float>.One);
            bool extended = fitted.AsUInt32() != Vector128<uint>.AllBitsSet;
            Vector128<int> exponent = default;
            if (extended)
            {
                // Write the root as m * 2^j with m in [0.5, 1). Binary32 exponent bits e give j = e - 126.
                // Then value^(1 / 2.4) = root^(5 / 6) = 2^(5 * j / 6) * m^(5 / 6).
                // The rational approximation at m gives scale * m^(5 / 6) - offset, the curve of m^2.
                // Thus the curve of value is 2^(5 * j / 6) * (curve of m^2 + offset) - offset.
                Vector128<int> bits = root.AsInt32();
                Vector128<float> mantissa = ((bits & Vector128.Create(0x007FFFFF)) | Vector128.Create(0x3F000000)).AsSingle();
                root = Vector128.ConditionalSelect(fitted, root, mantissa);
                exponent = Vector128.ShiftRightLogical(bits, 23) - Vector128.Create(126);
            }

            // Horner's scheme starts from the highest coefficient of each polynomial.
            Vector128<float> numerator = Vector128.MultiplyAddEstimate(Vector128.Create(CompressNumerator4), root, Vector128.Create(CompressNumerator3));
            numerator = Vector128.MultiplyAddEstimate(numerator, root, Vector128.Create(CompressNumerator2));
            numerator = Vector128.MultiplyAddEstimate(numerator, root, Vector128.Create(CompressNumerator1));
            numerator = Vector128.MultiplyAddEstimate(numerator, root, Vector128.Create(CompressNumerator0));

            Vector128<float> denominator = Vector128.MultiplyAddEstimate(Vector128.Create(CompressDenominator4), root, Vector128.Create(CompressDenominator3));
            denominator = Vector128.MultiplyAddEstimate(denominator, root, Vector128.Create(CompressDenominator2));
            denominator = Vector128.MultiplyAddEstimate(denominator, root, Vector128.Create(CompressDenominator1));
            denominator = Vector128.MultiplyAddEstimate(denominator, root, Vector128.Create(CompressDenominator0));

            Vector128<float> linear = value * Vector128.Create(LinearSlope);
            Vector128<float> result = Vector128.ConditionalSelect(
                Vector128.LessThanOrEqual(value, Vector128.Create(Coefficients.LinearThreshold)),
                linear,
                numerator / denominator);

            if (extended)
            {
                // Split 5 * j = 6 * n + r with r from 0 to 5. Then 2^(5 * j / 6) = 2^n * 2^(r / 6).
                // (5 * j * 171) >> 10 is 5 * j / 6 rounded down for 5 * j from 0 to 510. A finite value has a j of 65 or less.
                // The selections below discard the values of the fitted lanes, infinite lanes and NaN lanes.
                Vector128<int> product = exponent * Vector128.Create(5);
                Vector128<int> quotient = Vector128.ShiftRightLogical(product * Vector128.Create(171), 10);
                Vector128<float> remainder = Vector128.ConvertToSingle(product - (quotient * Vector128.Create(6)));
                Vector128<float> power = Vector128.ShiftLeft(quotient + Vector128.Create(127), 23).AsSingle();

                // The interpolation polynomial gives 2^(r / 6).
                Vector128<float> fraction = Vector128.MultiplyAddEstimate(Vector128.Create(CompressScale5), remainder, Vector128.Create(CompressScale4));
                fraction = Vector128.MultiplyAddEstimate(fraction, remainder, Vector128.Create(CompressScale3));
                fraction = Vector128.MultiplyAddEstimate(fraction, remainder, Vector128.Create(CompressScale2));
                fraction = Vector128.MultiplyAddEstimate(fraction, remainder, Vector128.Create(CompressScale1));
                fraction = Vector128.MultiplyAddEstimate(fraction, remainder, Vector128<float>.One);

                // The multiplication of the fraction by the power of two is exact.
                Vector128<float> reduced = Vector128.MultiplyAddEstimate(
                    result + Vector128.Create(Coefficients.Offset),
                    fraction * power,
                    Vector128.Create(-Coefficients.Offset));

                result = Vector128.ConditionalSelect(fitted, result, reduced);

                // Infinity gives infinity and NaN gives NaN.
                result = Vector128.ConditionalSelect(Vector128.LessThan(value, Vector128.Create(float.PositiveInfinity)), result, value);
            }

            return result;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Compress(Vector256<float> value)
        {
            // Only a register with a lane more than one, or a NaN lane, uses the range reduction. SDR registers do not.
            // NaN fails the comparison and goes to the range reduction. The result is NaN, as in the scalar method.
            // The variable of the polynomials is the square root of the magnitude.
            Vector256<float> root = Vector256.Sqrt(value);
            Vector256<float> fitted = Vector256.LessThanOrEqual(value, Vector256<float>.One);
            bool extended = fitted.AsUInt32() != Vector256<uint>.AllBitsSet;
            Vector256<int> exponent = default;
            if (extended)
            {
                // Write the root as m * 2^j with m in [0.5, 1). Binary32 exponent bits e give j = e - 126.
                // Then value^(1 / 2.4) = root^(5 / 6) = 2^(5 * j / 6) * m^(5 / 6).
                // The rational approximation at m gives scale * m^(5 / 6) - offset, the curve of m^2.
                // Thus the curve of value is 2^(5 * j / 6) * (curve of m^2 + offset) - offset.
                Vector256<int> bits = root.AsInt32();
                Vector256<float> mantissa = ((bits & Vector256.Create(0x007FFFFF)) | Vector256.Create(0x3F000000)).AsSingle();
                root = Vector256.ConditionalSelect(fitted, root, mantissa);
                exponent = Vector256.ShiftRightLogical(bits, 23) - Vector256.Create(126);
            }

            // Horner's scheme starts from the highest coefficient of each polynomial.
            Vector256<float> numerator = Vector256.MultiplyAddEstimate(Vector256.Create(CompressNumerator4), root, Vector256.Create(CompressNumerator3));
            numerator = Vector256.MultiplyAddEstimate(numerator, root, Vector256.Create(CompressNumerator2));
            numerator = Vector256.MultiplyAddEstimate(numerator, root, Vector256.Create(CompressNumerator1));
            numerator = Vector256.MultiplyAddEstimate(numerator, root, Vector256.Create(CompressNumerator0));

            Vector256<float> denominator = Vector256.MultiplyAddEstimate(Vector256.Create(CompressDenominator4), root, Vector256.Create(CompressDenominator3));
            denominator = Vector256.MultiplyAddEstimate(denominator, root, Vector256.Create(CompressDenominator2));
            denominator = Vector256.MultiplyAddEstimate(denominator, root, Vector256.Create(CompressDenominator1));
            denominator = Vector256.MultiplyAddEstimate(denominator, root, Vector256.Create(CompressDenominator0));

            Vector256<float> linear = value * Vector256.Create(LinearSlope);
            Vector256<float> result = Vector256.ConditionalSelect(
                Vector256.LessThanOrEqual(value, Vector256.Create(Coefficients.LinearThreshold)),
                linear,
                numerator / denominator);

            if (extended)
            {
                // Split 5 * j = 6 * n + r with r from 0 to 5. Then 2^(5 * j / 6) = 2^n * 2^(r / 6).
                // (5 * j * 171) >> 10 is 5 * j / 6 rounded down for 5 * j from 0 to 510. A finite value has a j of 65 or less.
                // The selections below discard the values of the fitted lanes, infinite lanes and NaN lanes.
                Vector256<int> product = exponent * Vector256.Create(5);
                Vector256<int> quotient = Vector256.ShiftRightLogical(product * Vector256.Create(171), 10);
                Vector256<float> remainder = Vector256.ConvertToSingle(product - (quotient * Vector256.Create(6)));
                Vector256<float> power = Vector256.ShiftLeft(quotient + Vector256.Create(127), 23).AsSingle();

                // The interpolation polynomial gives 2^(r / 6).
                Vector256<float> fraction = Vector256.MultiplyAddEstimate(Vector256.Create(CompressScale5), remainder, Vector256.Create(CompressScale4));
                fraction = Vector256.MultiplyAddEstimate(fraction, remainder, Vector256.Create(CompressScale3));
                fraction = Vector256.MultiplyAddEstimate(fraction, remainder, Vector256.Create(CompressScale2));
                fraction = Vector256.MultiplyAddEstimate(fraction, remainder, Vector256.Create(CompressScale1));
                fraction = Vector256.MultiplyAddEstimate(fraction, remainder, Vector256<float>.One);

                // The multiplication of the fraction by the power of two is exact.
                Vector256<float> reduced = Vector256.MultiplyAddEstimate(
                    result + Vector256.Create(Coefficients.Offset),
                    fraction * power,
                    Vector256.Create(-Coefficients.Offset));

                result = Vector256.ConditionalSelect(fitted, result, reduced);

                // Infinity gives infinity and NaN gives NaN.
                result = Vector256.ConditionalSelect(Vector256.LessThan(value, Vector256.Create(float.PositiveInfinity)), result, value);
            }

            return result;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Compress(Vector512<float> value)
        {
            // Only a register with a lane more than one, or a NaN lane, uses the range reduction. SDR registers do not.
            // NaN fails the comparison and goes to the range reduction. The result is NaN, as in the scalar method.
            // The variable of the polynomials is the square root of the magnitude.
            Vector512<float> root = Vector512.Sqrt(value);
            Vector512<float> fitted = Vector512.LessThanOrEqual(value, Vector512<float>.One);
            bool extended = fitted.AsUInt32() != Vector512<uint>.AllBitsSet;
            Vector512<int> exponent = default;
            if (extended)
            {
                // Write the root as m * 2^j with m in [0.5, 1). Binary32 exponent bits e give j = e - 126.
                // Then value^(1 / 2.4) = root^(5 / 6) = 2^(5 * j / 6) * m^(5 / 6).
                // The rational approximation at m gives scale * m^(5 / 6) - offset, the curve of m^2.
                // Thus the curve of value is 2^(5 * j / 6) * (curve of m^2 + offset) - offset.
                Vector512<int> bits = root.AsInt32();
                Vector512<float> mantissa = ((bits & Vector512.Create(0x007FFFFF)) | Vector512.Create(0x3F000000)).AsSingle();
                root = Vector512.ConditionalSelect(fitted, root, mantissa);
                exponent = Vector512.ShiftRightLogical(bits, 23) - Vector512.Create(126);
            }

            // Horner's scheme starts from the highest coefficient of each polynomial.
            Vector512<float> numerator = Vector512.MultiplyAddEstimate(Vector512.Create(CompressNumerator4), root, Vector512.Create(CompressNumerator3));
            numerator = Vector512.MultiplyAddEstimate(numerator, root, Vector512.Create(CompressNumerator2));
            numerator = Vector512.MultiplyAddEstimate(numerator, root, Vector512.Create(CompressNumerator1));
            numerator = Vector512.MultiplyAddEstimate(numerator, root, Vector512.Create(CompressNumerator0));

            Vector512<float> denominator = Vector512.MultiplyAddEstimate(Vector512.Create(CompressDenominator4), root, Vector512.Create(CompressDenominator3));
            denominator = Vector512.MultiplyAddEstimate(denominator, root, Vector512.Create(CompressDenominator2));
            denominator = Vector512.MultiplyAddEstimate(denominator, root, Vector512.Create(CompressDenominator1));
            denominator = Vector512.MultiplyAddEstimate(denominator, root, Vector512.Create(CompressDenominator0));

            Vector512<float> linear = value * Vector512.Create(LinearSlope);
            Vector512<float> result = Vector512.ConditionalSelect(
                Vector512.LessThanOrEqual(value, Vector512.Create(Coefficients.LinearThreshold)),
                linear,
                numerator / denominator);

            if (extended)
            {
                // Split 5 * j = 6 * n + r with r from 0 to 5. Then 2^(5 * j / 6) = 2^n * 2^(r / 6).
                // (5 * j * 171) >> 10 is 5 * j / 6 rounded down for 5 * j from 0 to 510. A finite value has a j of 65 or less.
                // The selections below discard the values of the fitted lanes, infinite lanes and NaN lanes.
                Vector512<int> product = exponent * Vector512.Create(5);
                Vector512<int> quotient = Vector512.ShiftRightLogical(product * Vector512.Create(171), 10);
                Vector512<float> remainder = Vector512.ConvertToSingle(product - (quotient * Vector512.Create(6)));
                Vector512<float> power = Vector512.ShiftLeft(quotient + Vector512.Create(127), 23).AsSingle();

                // The interpolation polynomial gives 2^(r / 6).
                Vector512<float> fraction = Vector512.MultiplyAddEstimate(Vector512.Create(CompressScale5), remainder, Vector512.Create(CompressScale4));
                fraction = Vector512.MultiplyAddEstimate(fraction, remainder, Vector512.Create(CompressScale3));
                fraction = Vector512.MultiplyAddEstimate(fraction, remainder, Vector512.Create(CompressScale2));
                fraction = Vector512.MultiplyAddEstimate(fraction, remainder, Vector512.Create(CompressScale1));
                fraction = Vector512.MultiplyAddEstimate(fraction, remainder, Vector512<float>.One);

                // The multiplication of the fraction by the power of two is exact.
                Vector512<float> reduced = Vector512.MultiplyAddEstimate(
                    result + Vector512.Create(Coefficients.Offset),
                    fraction * power,
                    Vector512.Create(-Coefficients.Offset));

                result = Vector512.ConditionalSelect(fitted, result, reduced);

                // Infinity gives infinity and NaN gives NaN.
                result = Vector512.ConditionalSelect(Vector512.LessThan(value, Vector512.Create(float.PositiveInfinity)), result, value);
            }

            return result;
        }
    }
}
