// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.PixelFormats.Operations;

/// <content>
/// Converts RGBA values. An operator works on one pixel or a register of complete pixels.
/// </content>
internal static partial class PixelOperations
{
    /// <summary>
    /// Defines the same RGBA operation for one scalar pixel and each SIMD width.
    /// </summary>
    public interface IRgbaOperator
    {
        /// <summary>
        /// Gets a value indicating whether the operator returns every input unchanged.
        /// </summary>
        /// <remarks>
        /// Kernels read this value to skip range mapping when the units already match. The JIT compiles each value-type
        /// operator separately, so the value is a constant and the unused branch is removed.
        /// </remarks>
        public static virtual bool IsIdentity => false;

        /// <summary>
        /// Applies the scalar step to one pixel when SIMD is unavailable.
        /// </summary>
        /// <param name="source">One RGBA pixel.</param>
        /// <returns>The converted pixel.</returns>
        public static abstract Vector4 Apply(Vector4 source);

        /// <summary>
        /// Applies the operation to one RGBA pixel.
        /// </summary>
        /// <param name="source">One RGBA pixel.</param>
        /// <returns>The converted pixel.</returns>
        public static abstract Vector128<float> Apply(Vector128<float> source);

        /// <summary>
        /// Applies the operation to two RGBA pixels.
        /// </summary>
        /// <param name="source">Two RGBA pixels.</param>
        /// <returns>The converted pixels.</returns>
        public static abstract Vector256<float> Apply(Vector256<float> source);

        /// <summary>
        /// Applies the operation to four RGBA pixels.
        /// </summary>
        /// <param name="source">Four RGBA pixels.</param>
        /// <returns>The converted pixels.</returns>
        public static abstract Vector512<float> Apply(Vector512<float> source);
    }

    /// <summary>
    /// Keeps all components unchanged, including alpha. A format with no alpha supplies an opaque value before this step.
    /// </summary>
    public readonly struct IdentityOperator : IRgbaOperator
    {
        /// <inheritdoc/>
        public static bool IsIdentity => true;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 Apply(Vector4 source) => source;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> source) => source;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> source) => source;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> source) => source;
    }

    /// <summary>
    /// Multiplies RGB by alpha for straight normalized RGBA pixels.
    /// </summary>
    /// <remarks>
    /// Use <see cref="ClampOperator"/> first if the input can exceed the pixel range.
    /// Multiplication by an alpha in [0, 1] keeps bounded RGB within that range.
    /// </remarks>
    public readonly struct AssociatedAlphaOperator : IRgbaOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 Apply(Vector4 source) => Numerics.Premultiply(source);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> source) => Numerics.Premultiply(source);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> source) => Numerics.Premultiply(source);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> source) => Numerics.Premultiply(source);
    }

    /// <summary>
    /// Divides RGB by alpha for associated normalized RGBA pixels, then bounds the result for pixel conversion.
    /// </summary>
    /// <remarks>
    /// NaN and negative alpha become zero, so RGB is not divided. Positive infinity becomes <see cref="float.MaxValue"/>.
    /// Positive finite alpha, including alpha above one, is kept for the division.
    /// The result has finite RGB in [-65504,65504] and alpha in [0,1].
    /// </remarks>
    public readonly struct UnassociatedAlphaOperator : IRgbaOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 Apply(Vector4 source)
        {
            // If alpha exceeds one, the division still needs its original value. Clamp the result after division.
            source.W = ColorNumerics.ClampToFinite(source.W, 0F, float.MaxValue);
            return ClampOperator.Apply(Numerics.UnPremultiply(source, 1F));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> source)
        {
            // A resampler can produce negative alpha or alpha greater than one.
            // The divisor must be finite and nonnegative. A limit of one here changes the recovered straight RGB.
            Vector128<float> alpha = Vector128_.ShuffleNative(source, 0b_11_11_11_11);
            alpha = ColorNumerics.ClampToFinite(alpha, Vector128<float>.Zero, Vector128.Create(float.MaxValue));

            return ClampOperator.Apply(Numerics.UnPremultiply(source, alpha));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> source)
        {
            // Each four-lane group uses its own alpha, with the same divisor rule as the 128-bit form.
            Vector256<float> alpha = Vector256_.ShuffleNative(source, 0b_11_11_11_11);
            alpha = ColorNumerics.ClampToFinite(alpha, Vector256<float>.Zero, Vector256.Create(float.MaxValue));

            return ClampOperator.Apply(Numerics.UnPremultiply(source, alpha));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> source)
        {
            // Each four-lane group uses its own alpha, with the same divisor rule as the 128-bit form.
            Vector512<float> alpha = Vector512_.ShuffleNative(source, 0b_11_11_11_11);
            alpha = ColorNumerics.ClampToFinite(alpha, Vector512<float>.Zero, Vector512.Create(float.MaxValue));

            return ClampOperator.Apply(Numerics.UnPremultiply(source, alpha));
        }
    }

    /// <summary>
    /// Bounds RGB and alpha to the normalized pixel range in registers.
    /// </summary>
    public readonly struct ClampOperator : IRgbaOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector4 Apply(Vector4 source)
            => ColorNumerics.ClampToFinite(
                source,
                new Vector4(ColorNumerics.MinColorValue, ColorNumerics.MinColorValue, ColorNumerics.MinColorValue, 0F),
                new Vector4(ColorNumerics.MaxColorValue, ColorNumerics.MaxColorValue, ColorNumerics.MaxColorValue, 1F));

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> source)
        {
            // Each group contains RGBA. Float and half pixels share the RGB limits. Opacity stays in [0, 1].
            Vector128<float> minimum = Vector128.Create(ColorNumerics.MinColorValue, ColorNumerics.MinColorValue, ColorNumerics.MinColorValue, 0F);
            Vector128<float> maximum = Vector128.Create(ColorNumerics.MaxColorValue, ColorNumerics.MaxColorValue, ColorNumerics.MaxColorValue, 1F);

            return ColorNumerics.ClampToFinite(source, minimum, maximum);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> source)
        {
            // Repeat the same RGBA bounds for both pixels. Neighboring pixels do not affect each other's limits.
            // Each bound is one Create call with constant lanes, so the JIT emits one constant load. Two joined halves
            // are not constants, and the JIT builds them again in each loop iteration.
            const float min = ColorNumerics.MinColorValue;
            const float max = ColorNumerics.MaxColorValue;
            Vector256<float> minimum = Vector256.Create(min, min, min, 0F, min, min, min, 0F);
            Vector256<float> maximum = Vector256.Create(max, max, max, 1F, max, max, max, 1F);

            return ColorNumerics.ClampToFinite(source, minimum, maximum);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> source)
        {
            // Repeat the same RGBA bounds for all four pixels, as in the narrower paths.
            // Each bound is one Create call with constant lanes, so the JIT emits one constant load. Joined halves are not
            // constants: the JIT inserts them again in each loop iteration and can keep them in stack memory.
            const float min = ColorNumerics.MinColorValue;
            const float max = ColorNumerics.MaxColorValue;
            Vector512<float> minimum = Vector512.Create(min, min, min, 0F, min, min, min, 0F, min, min, min, 0F, min, min, min, 0F);
            Vector512<float> maximum = Vector512.Create(max, max, max, 1F, max, max, max, 1F, max, max, max, 1F, max, max, max, 1F);

            return ColorNumerics.ClampToFinite(source, minimum, maximum);
        }
    }
}
