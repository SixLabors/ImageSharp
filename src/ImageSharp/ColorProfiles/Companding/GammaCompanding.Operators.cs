// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.ColorProfiles.Companding;

/// <content>
/// Provides scalar and SIMD curves for extended-range companding.
/// </content>
public static partial class GammaCompanding
{
    /// <summary>
    /// Raises nonnegative components to the prepared exponent.
    /// </summary>
    /// <remarks>
    /// The curve accepts nonnegative components.
    /// <see cref="CompandingUtilities.SymmetricCurve{TCurve, TParameter}"/> applies this curve to signed components.
    /// The two directions use the same function. Expansion gets the gamma as the exponent. Compression gets the reciprocal of the gamma.
    /// The caller creates one PowOperator for each call. Its constructor classifies the exponent.
    /// Thus exact exponents, for example 2, do not use the approximation.
    /// </remarks>
    internal readonly struct Curve : CompandingUtilities.ICompandingCurve<TensorPrimitives_.PowOperator>
    {
        /// <inheritdoc/>
        public static float Expand(float value, TensorPrimitives_.PowOperator parameter)
            => TensorPrimitives_.PowOperator.Invoke(value, in parameter);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Expand(Vector128<float> value, TensorPrimitives_.PowOperator parameter)
            => TensorPrimitives_.PowOperator.Invoke(value, in parameter);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Expand(Vector256<float> value, TensorPrimitives_.PowOperator parameter)
            => TensorPrimitives_.PowOperator.Invoke(value, in parameter);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Expand(Vector512<float> value, TensorPrimitives_.PowOperator parameter)
            => TensorPrimitives_.PowOperator.Invoke(value, in parameter);

        /// <inheritdoc/>
        public static float Compress(float value, TensorPrimitives_.PowOperator parameter)
            => TensorPrimitives_.PowOperator.Invoke(value, in parameter);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Compress(Vector128<float> value, TensorPrimitives_.PowOperator parameter)
            => TensorPrimitives_.PowOperator.Invoke(value, in parameter);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Compress(Vector256<float> value, TensorPrimitives_.PowOperator parameter)
            => TensorPrimitives_.PowOperator.Invoke(value, in parameter);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Compress(Vector512<float> value, TensorPrimitives_.PowOperator parameter)
            => TensorPrimitives_.PowOperator.Invoke(value, in parameter);
    }
}
