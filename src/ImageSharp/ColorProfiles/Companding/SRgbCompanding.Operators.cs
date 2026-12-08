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
}
