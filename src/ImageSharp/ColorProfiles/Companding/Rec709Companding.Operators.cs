// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.ColorProfiles.Companding;

/// <content>
/// Provides scalar and SIMD curves for extended-range companding.
/// </content>
public static partial class Rec709Companding
{
    /// <summary>
    /// The slope of the linear segment in the compression direction.
    /// </summary>
    internal const float LinearSlope = 4.5F;

    /// <summary>
    /// The exponent of the power segment in the compression direction.
    /// </summary>
    internal const float CompressExponent = 0.45F;

    /// <summary>
    /// The published Rec. 709 coefficients.
    /// </summary>
    internal readonly struct Coefficients : CompandingUtilities.ITransferCoefficients
    {
        /// <inheritdoc/>
        public static float Scale => 1.099F;

        /// <inheritdoc/>
        public static float Offset => 0.099F;

        /// <inheritdoc/>
        public static float NonlinearThreshold => 0.081F;

        /// <inheritdoc/>
        public static float LinearThreshold => 0.018F;
    }

    /// <summary>
    /// Applies the Rec. 709 curve shape with a linear segment and a power segment. The coefficients come from <typeparamref name="TCoefficients"/>.
    /// </summary>
    /// <remarks>
    /// Rec. 709, Rec. 2020 and the BT.709 family of ITU-T H.273 use this shape with different coefficients.
    /// The linear segment also applies to negative components. Values more than reference white use the power segment.
    /// </remarks>
    /// <typeparam name="TCoefficients">The coefficients of the curve.</typeparam>
    internal readonly struct Curve<TCoefficients> : CompandingUtilities.ICompandingCurve
        where TCoefficients : CompandingUtilities.ITransferCoefficients
    {
        /// <inheritdoc/>
        public static float Expand(float value)
            => value < TCoefficients.NonlinearThreshold
            ? value / LinearSlope
            : Numerics.Pow((value + TCoefficients.Offset) / TCoefficients.Scale, 1F / CompressExponent);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Expand(Vector128<float> value)
        {
            // Lanes in the linear segment do not use the power result. Their base can be negative.
            // Max sets that base to zero, because Pow needs a nonnegative base. Max changes no selected result.
            Vector128<float> linear = Vector128.Divide(value, Vector128.Create(LinearSlope));
            Vector128<float> basis = Vector128.Divide(Vector128.Add(value, Vector128.Create(TCoefficients.Offset)), Vector128.Create(TCoefficients.Scale));
            Vector128<float> nonlinear = Vector128_.Pow(Vector128.Max(basis, Vector128<float>.Zero), 1F / CompressExponent);
            return Vector128.ConditionalSelect(Vector128.LessThan(value, Vector128.Create(TCoefficients.NonlinearThreshold)), linear, nonlinear);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Expand(Vector256<float> value)
        {
            // Lanes in the linear segment do not use the power result. Their base can be negative.
            // Max sets that base to zero, because Pow needs a nonnegative base. Max changes no selected result.
            Vector256<float> linear = Vector256.Divide(value, Vector256.Create(LinearSlope));
            Vector256<float> basis = Vector256.Divide(Vector256.Add(value, Vector256.Create(TCoefficients.Offset)), Vector256.Create(TCoefficients.Scale));
            Vector256<float> nonlinear = Vector256_.Pow(Vector256.Max(basis, Vector256<float>.Zero), 1F / CompressExponent);
            return Vector256.ConditionalSelect(Vector256.LessThan(value, Vector256.Create(TCoefficients.NonlinearThreshold)), linear, nonlinear);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Expand(Vector512<float> value)
        {
            // Lanes in the linear segment do not use the power result. Their base can be negative.
            // Max sets that base to zero, because Pow needs a nonnegative base. Max changes no selected result.
            Vector512<float> linear = Vector512.Divide(value, Vector512.Create(LinearSlope));
            Vector512<float> basis = Vector512.Divide(Vector512.Add(value, Vector512.Create(TCoefficients.Offset)), Vector512.Create(TCoefficients.Scale));
            Vector512<float> nonlinear = Vector512_.Pow(Vector512.Max(basis, Vector512<float>.Zero), 1F / CompressExponent);
            return Vector512.ConditionalSelect(Vector512.LessThan(value, Vector512.Create(TCoefficients.NonlinearThreshold)), linear, nonlinear);
        }

        /// <inheritdoc/>
        public static float Compress(float value)
            => value < TCoefficients.LinearThreshold
            ? LinearSlope * value
            : (TCoefficients.Scale * Numerics.Pow(value, CompressExponent)) - TCoefficients.Offset;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Compress(Vector128<float> value)
        {
            // Lanes in the linear segment do not use the power result. Their base can be negative.
            // Max sets that base to zero, because Pow needs a nonnegative base. Max changes no selected result.
            Vector128<float> linear = Vector128.Multiply(value, Vector128.Create(LinearSlope));
            Vector128<float> power = Vector128_.Pow(Vector128.Max(value, Vector128<float>.Zero), CompressExponent);
            Vector128<float> nonlinear = (Vector128.Create(TCoefficients.Scale) * power) - Vector128.Create(TCoefficients.Offset);
            return Vector128.ConditionalSelect(Vector128.LessThan(value, Vector128.Create(TCoefficients.LinearThreshold)), linear, nonlinear);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Compress(Vector256<float> value)
        {
            // Lanes in the linear segment do not use the power result. Their base can be negative.
            // Max sets that base to zero, because Pow needs a nonnegative base. Max changes no selected result.
            Vector256<float> linear = Vector256.Multiply(value, Vector256.Create(LinearSlope));
            Vector256<float> power = Vector256_.Pow(Vector256.Max(value, Vector256<float>.Zero), CompressExponent);
            Vector256<float> nonlinear = (Vector256.Create(TCoefficients.Scale) * power) - Vector256.Create(TCoefficients.Offset);
            return Vector256.ConditionalSelect(Vector256.LessThan(value, Vector256.Create(TCoefficients.LinearThreshold)), linear, nonlinear);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Compress(Vector512<float> value)
        {
            // Lanes in the linear segment do not use the power result. Their base can be negative.
            // Max sets that base to zero, because Pow needs a nonnegative base. Max changes no selected result.
            Vector512<float> linear = Vector512.Multiply(value, Vector512.Create(LinearSlope));
            Vector512<float> power = Vector512_.Pow(Vector512.Max(value, Vector512<float>.Zero), CompressExponent);
            Vector512<float> nonlinear = (Vector512.Create(TCoefficients.Scale) * power) - Vector512.Create(TCoefficients.Offset);
            return Vector512.ConditionalSelect(Vector512.LessThan(value, Vector512.Create(TCoefficients.LinearThreshold)), linear, nonlinear);
        }
    }
}
