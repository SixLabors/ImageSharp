// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.ColorProfiles.Companding;

/// <content>
/// Provides scalar and SIMD curves for SDR and extended-range companding.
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
    /// Applies the sRGB curve with the published IEC 61966-2-1 coefficients to SDR components.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Components from the end of the linear segment to one use a (4,4) rational approximation in place of the power segment. Thus the curve has
    /// no logarithm and no exponential. Expansion uses a rational approximation in the input. Compression uses a rational
    /// approximation in the square root of the input. Sampled measurements gave a maximum error of 0.00076% of the exact result
    /// for expansion and 0.00026% for compression.
    /// </para>
    /// <para>
    /// The approximations are fitted only up to one. The SDR range limits the results to one, so a component more than one
    /// gives the result of one. The curve accepts nonnegative components. <see cref="CompandingUtilities.SymmetricCurve{TCurve}"/>
    /// applies it to signed components.
    /// </para>
    /// </remarks>
    internal readonly struct SdrCurve : CompandingUtilities.ICompandingCurve
    {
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

        /// <inheritdoc/>
        public static PixelColorRange ColorRange => PixelColorRange.Sdr;

        /// <inheritdoc/>
        public static float Expand(float value)
        {
            // A component more than one gives the result of one. NaN stays NaN, as in the SIMD methods.
            float x = MathF.Min(value, 1F);
            if (x <= Coefficients.NonlinearThreshold)
            {
                return x / LinearSlope;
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
            return numerator / denominator;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Expand(Vector128<float> value)
        {
            // A component more than one gives the result of one. Min keeps NaN lanes NaN, as in the scalar method.
            Vector128<float> x = Vector128.Min(value, Vector128<float>.One);

            // Horner's scheme starts from the highest coefficient of each polynomial.
            Vector128<float> numerator = Vector128.MultiplyAddEstimate(Vector128.Create(ExpandNumerator4), x, Vector128.Create(ExpandNumerator3));
            numerator = Vector128.MultiplyAddEstimate(numerator, x, Vector128.Create(ExpandNumerator2));
            numerator = Vector128.MultiplyAddEstimate(numerator, x, Vector128.Create(ExpandNumerator1));
            numerator = Vector128.MultiplyAddEstimate(numerator, x, Vector128.Create(ExpandNumerator0));

            Vector128<float> denominator = Vector128.MultiplyAddEstimate(Vector128.Create(ExpandDenominator4), x, Vector128.Create(ExpandDenominator3));
            denominator = Vector128.MultiplyAddEstimate(denominator, x, Vector128.Create(ExpandDenominator2));
            denominator = Vector128.MultiplyAddEstimate(denominator, x, Vector128.Create(ExpandDenominator1));
            denominator = Vector128.MultiplyAddEstimate(denominator, x, Vector128.Create(ExpandDenominator0));

            // The linear segment shares the division. Its lanes divide the component by the linear slope, as the scalar method does.
            Vector128<float> linear = Vector128.LessThanOrEqual(x, Vector128.Create(Coefficients.NonlinearThreshold));
            numerator = Vector128.ConditionalSelect(linear, x, numerator);
            denominator = Vector128.ConditionalSelect(linear, Vector128.Create(LinearSlope), denominator);
            return numerator / denominator;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Expand(Vector256<float> value)
        {
            // A component more than one gives the result of one. Min keeps NaN lanes NaN, as in the scalar method.
            Vector256<float> x = Vector256.Min(value, Vector256<float>.One);

            // Horner's scheme starts from the highest coefficient of each polynomial.
            Vector256<float> numerator = Vector256.MultiplyAddEstimate(Vector256.Create(ExpandNumerator4), x, Vector256.Create(ExpandNumerator3));
            numerator = Vector256.MultiplyAddEstimate(numerator, x, Vector256.Create(ExpandNumerator2));
            numerator = Vector256.MultiplyAddEstimate(numerator, x, Vector256.Create(ExpandNumerator1));
            numerator = Vector256.MultiplyAddEstimate(numerator, x, Vector256.Create(ExpandNumerator0));

            Vector256<float> denominator = Vector256.MultiplyAddEstimate(Vector256.Create(ExpandDenominator4), x, Vector256.Create(ExpandDenominator3));
            denominator = Vector256.MultiplyAddEstimate(denominator, x, Vector256.Create(ExpandDenominator2));
            denominator = Vector256.MultiplyAddEstimate(denominator, x, Vector256.Create(ExpandDenominator1));
            denominator = Vector256.MultiplyAddEstimate(denominator, x, Vector256.Create(ExpandDenominator0));

            // The linear segment shares the division. Its lanes divide the component by the linear slope, as the scalar method does.
            Vector256<float> linear = Vector256.LessThanOrEqual(x, Vector256.Create(Coefficients.NonlinearThreshold));
            numerator = Vector256.ConditionalSelect(linear, x, numerator);
            denominator = Vector256.ConditionalSelect(linear, Vector256.Create(LinearSlope), denominator);
            return numerator / denominator;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Expand(Vector512<float> value)
        {
            // A component more than one gives the result of one. Min keeps NaN lanes NaN, as in the scalar method.
            Vector512<float> x = Vector512.Min(value, Vector512<float>.One);

            // Horner's scheme starts from the highest coefficient of each polynomial.
            Vector512<float> numerator = Vector512.MultiplyAddEstimate(Vector512.Create(ExpandNumerator4), x, Vector512.Create(ExpandNumerator3));
            numerator = Vector512.MultiplyAddEstimate(numerator, x, Vector512.Create(ExpandNumerator2));
            numerator = Vector512.MultiplyAddEstimate(numerator, x, Vector512.Create(ExpandNumerator1));
            numerator = Vector512.MultiplyAddEstimate(numerator, x, Vector512.Create(ExpandNumerator0));

            Vector512<float> denominator = Vector512.MultiplyAddEstimate(Vector512.Create(ExpandDenominator4), x, Vector512.Create(ExpandDenominator3));
            denominator = Vector512.MultiplyAddEstimate(denominator, x, Vector512.Create(ExpandDenominator2));
            denominator = Vector512.MultiplyAddEstimate(denominator, x, Vector512.Create(ExpandDenominator1));
            denominator = Vector512.MultiplyAddEstimate(denominator, x, Vector512.Create(ExpandDenominator0));

            // The linear segment shares the division. Its lanes divide the component by the linear slope, as the scalar method does.
            Vector512<float> linear = Vector512.LessThanOrEqual(x, Vector512.Create(Coefficients.NonlinearThreshold));
            numerator = Vector512.ConditionalSelect(linear, x, numerator);
            denominator = Vector512.ConditionalSelect(linear, Vector512.Create(LinearSlope), denominator);
            return numerator / denominator;
        }

        /// <inheritdoc/>
        public static float Compress(float value)
        {
            // A component more than one gives the result of one. NaN stays NaN, as in the SIMD methods.
            float x = MathF.Min(value, 1F);
            if (x <= Coefficients.LinearThreshold)
            {
                return x * LinearSlope;
            }

            // The variable of the polynomials is the square root of the component.
            // Horner's scheme starts from the highest coefficient of each polynomial.
            float root = MathF.Sqrt(x);
            float numerator = float.MultiplyAddEstimate(CompressNumerator4, root, CompressNumerator3);
            numerator = float.MultiplyAddEstimate(numerator, root, CompressNumerator2);
            numerator = float.MultiplyAddEstimate(numerator, root, CompressNumerator1);
            numerator = float.MultiplyAddEstimate(numerator, root, CompressNumerator0);

            float denominator = float.MultiplyAddEstimate(CompressDenominator4, root, CompressDenominator3);
            denominator = float.MultiplyAddEstimate(denominator, root, CompressDenominator2);
            denominator = float.MultiplyAddEstimate(denominator, root, CompressDenominator1);
            denominator = float.MultiplyAddEstimate(denominator, root, CompressDenominator0);
            return numerator / denominator;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Compress(Vector128<float> value)
        {
            // A component more than one gives the result of one. Min keeps NaN lanes NaN, as in the scalar method.
            // The variable of the polynomials is the square root of the component.
            Vector128<float> x = Vector128.Min(value, Vector128<float>.One);
            Vector128<float> root = Vector128.Sqrt(x);

            // Horner's scheme starts from the highest coefficient of each polynomial.
            Vector128<float> numerator = Vector128.MultiplyAddEstimate(Vector128.Create(CompressNumerator4), root, Vector128.Create(CompressNumerator3));
            numerator = Vector128.MultiplyAddEstimate(numerator, root, Vector128.Create(CompressNumerator2));
            numerator = Vector128.MultiplyAddEstimate(numerator, root, Vector128.Create(CompressNumerator1));
            numerator = Vector128.MultiplyAddEstimate(numerator, root, Vector128.Create(CompressNumerator0));

            Vector128<float> denominator = Vector128.MultiplyAddEstimate(Vector128.Create(CompressDenominator4), root, Vector128.Create(CompressDenominator3));
            denominator = Vector128.MultiplyAddEstimate(denominator, root, Vector128.Create(CompressDenominator2));
            denominator = Vector128.MultiplyAddEstimate(denominator, root, Vector128.Create(CompressDenominator1));
            denominator = Vector128.MultiplyAddEstimate(denominator, root, Vector128.Create(CompressDenominator0));

            // The linear segment multiplies the component by the linear slope, as the scalar method does.
            return Vector128.ConditionalSelect(
                Vector128.LessThanOrEqual(x, Vector128.Create(Coefficients.LinearThreshold)),
                x * Vector128.Create(LinearSlope),
                numerator / denominator);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Compress(Vector256<float> value)
        {
            // A component more than one gives the result of one. Min keeps NaN lanes NaN, as in the scalar method.
            // The variable of the polynomials is the square root of the component.
            Vector256<float> x = Vector256.Min(value, Vector256<float>.One);
            Vector256<float> root = Vector256.Sqrt(x);

            // Horner's scheme starts from the highest coefficient of each polynomial.
            Vector256<float> numerator = Vector256.MultiplyAddEstimate(Vector256.Create(CompressNumerator4), root, Vector256.Create(CompressNumerator3));
            numerator = Vector256.MultiplyAddEstimate(numerator, root, Vector256.Create(CompressNumerator2));
            numerator = Vector256.MultiplyAddEstimate(numerator, root, Vector256.Create(CompressNumerator1));
            numerator = Vector256.MultiplyAddEstimate(numerator, root, Vector256.Create(CompressNumerator0));

            Vector256<float> denominator = Vector256.MultiplyAddEstimate(Vector256.Create(CompressDenominator4), root, Vector256.Create(CompressDenominator3));
            denominator = Vector256.MultiplyAddEstimate(denominator, root, Vector256.Create(CompressDenominator2));
            denominator = Vector256.MultiplyAddEstimate(denominator, root, Vector256.Create(CompressDenominator1));
            denominator = Vector256.MultiplyAddEstimate(denominator, root, Vector256.Create(CompressDenominator0));

            // The linear segment multiplies the component by the linear slope, as the scalar method does.
            return Vector256.ConditionalSelect(
                Vector256.LessThanOrEqual(x, Vector256.Create(Coefficients.LinearThreshold)),
                x * Vector256.Create(LinearSlope),
                numerator / denominator);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Compress(Vector512<float> value)
        {
            // A component more than one gives the result of one. Min keeps NaN lanes NaN, as in the scalar method.
            // The variable of the polynomials is the square root of the component.
            Vector512<float> x = Vector512.Min(value, Vector512<float>.One);
            Vector512<float> root = Vector512.Sqrt(x);

            // Horner's scheme starts from the highest coefficient of each polynomial.
            Vector512<float> numerator = Vector512.MultiplyAddEstimate(Vector512.Create(CompressNumerator4), root, Vector512.Create(CompressNumerator3));
            numerator = Vector512.MultiplyAddEstimate(numerator, root, Vector512.Create(CompressNumerator2));
            numerator = Vector512.MultiplyAddEstimate(numerator, root, Vector512.Create(CompressNumerator1));
            numerator = Vector512.MultiplyAddEstimate(numerator, root, Vector512.Create(CompressNumerator0));

            Vector512<float> denominator = Vector512.MultiplyAddEstimate(Vector512.Create(CompressDenominator4), root, Vector512.Create(CompressDenominator3));
            denominator = Vector512.MultiplyAddEstimate(denominator, root, Vector512.Create(CompressDenominator2));
            denominator = Vector512.MultiplyAddEstimate(denominator, root, Vector512.Create(CompressDenominator1));
            denominator = Vector512.MultiplyAddEstimate(denominator, root, Vector512.Create(CompressDenominator0));

            // The linear segment multiplies the component by the linear slope, as the scalar method does.
            return Vector512.ConditionalSelect(
                Vector512.LessThanOrEqual(x, Vector512.Create(Coefficients.LinearThreshold)),
                x * Vector512.Create(LinearSlope),
                numerator / denominator);
        }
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
}
