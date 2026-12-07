// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.PixelFormats;

// The alpha operators let each unpack and pack kernel apply the alpha step in registers, between the conversion and
// the store, so no conversion needs a second pass over the row. The kernels are generic over the operator, so the JIT
// compiles one loop for each alpha step, and the identity operator adds no instructions.
//
// The operators read scaled RGBA groups: lanes 4n to 4n + 3 of a vector are one pixel, with alpha in lane 4n + 3.
// A Vector4 is one 128-bit pixel. The scalar pixel conversions call the 128-bit operator with AsVector128, so the
// scalar and the bulk conversions run the same operator.

/// <content>
/// Contains the alpha operators of the pixel conversions.
/// </content>
internal static partial class PixelOperations
{
    /// <summary>
    /// Defines an alpha step that a bulk conversion applies to RGBA vectors in registers.
    /// </summary>
    public interface IAlphaOperator
    {
        /// <summary>
        /// Applies the alpha step to one RGBA pixel.
        /// </summary>
        /// <param name="source">One RGBA pixel.</param>
        /// <returns>The converted pixel.</returns>
        public static abstract Vector128<float> Apply(Vector128<float> source);

        /// <summary>
        /// Applies the alpha step to two RGBA pixels.
        /// </summary>
        /// <param name="source">Two RGBA pixels.</param>
        /// <returns>The converted pixels.</returns>
        public static abstract Vector256<float> Apply(Vector256<float> source);

        /// <summary>
        /// Applies the alpha step to four RGBA pixels.
        /// </summary>
        /// <param name="source">Four RGBA pixels.</param>
        /// <returns>The converted pixels.</returns>
        public static abstract Vector512<float> Apply(Vector512<float> source);
    }

    /// <summary>
    /// Gets the largest value of an unsigned normalized storage component.
    /// </summary>
    /// <typeparam name="TComponent">The storage component: <see cref="byte"/> or <see cref="ushort"/>.</typeparam>
    /// <returns>255 for <see cref="byte"/>, otherwise 65535.</returns>
    /// <remarks>
    /// The JIT compiles each value-type instantiation separately and removes the type test, so the result is a constant.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float GetUnormMaximum<TComponent>()
        where TComponent : unmanaged
        => typeof(TComponent) == typeof(byte) ? byte.MaxValue : ushort.MaxValue;

    /// <summary>
    /// Keeps the components unchanged.
    /// </summary>
    public readonly struct NoAlphaOperator : IAlphaOperator
    {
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
    /// The input must be bounded for pixel conversion. Callers with input that can be out of range use
    /// <see cref="ClampToPixelRange{TAlpha}(Vector128{float})"/> or
    /// <see cref="ClampToPixelRange{TAlpha}(ReadOnlySpan{Vector4}, Span{Vector4})"/>. The product of bounded components is also bounded.
    /// </remarks>
    public readonly struct AssociateOperator : IAlphaOperator
    {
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
    public readonly struct UnassociateOperator : IAlphaOperator
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> source)
        {
            // Processing can leave alpha outside [0, 1], for example negative alpha from resampler ringing.
            // Make it a valid divisor first. Reducing alpha above one before the division would change the straight RGB.
            Vector128<float> alpha = Vector128_.ShuffleNative(source, 0b_11_11_11_11);
            alpha = ColorNumerics.ClampToFinite(alpha, Vector128<float>.Zero, Vector128.Create(float.MaxValue));

            return ClampToPixelRange(Numerics.UnPremultiply(source, alpha));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> source)
        {
            // Each four-lane group uses its own alpha, with the same divisor rule as the 128-bit form.
            Vector256<float> alpha = Vector256_.ShuffleNative(source, 0b_11_11_11_11);
            alpha = ColorNumerics.ClampToFinite(alpha, Vector256<float>.Zero, Vector256.Create(float.MaxValue));

            return ClampToPixelRange(Numerics.UnPremultiply(source, alpha));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> source)
        {
            // Each four-lane group uses its own alpha, with the same divisor rule as the 128-bit form.
            Vector512<float> alpha = Vector512_.ShuffleNative(source, 0b_11_11_11_11);
            alpha = ColorNumerics.ClampToFinite(alpha, Vector512<float>.Zero, Vector512.Create(float.MaxValue));

            return ClampToPixelRange(Numerics.UnPremultiply(source, alpha));
        }
    }

    /// <summary>
    /// Converts unassociated scaled RGBA pixels to associated magnitudes of <typeparamref name="TComponent"/>, with the alpha
    /// value that the destination stores.
    /// </summary>
    /// <remarks>
    /// The components are bounded to [0, 1] first. NaN becomes zero.
    /// The stored alpha is alpha * maximum, rounded to the nearest integer with ties to even, as the packers round.
    /// The maximum is 255 for <see cref="byte"/> and 65535 for <see cref="ushort"/>.
    /// RGB is multiplied by that stored alpha, so the result is associated and in storage units in one step.
    /// </remarks>
    /// <typeparam name="TComponent">The unsigned storage component: <see cref="byte"/> or <see cref="ushort"/>.</typeparam>
    public readonly struct AssociateToUnormOperator<TComponent> : IAlphaOperator
        where TComponent : unmanaged
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> source)
        {
            source = ColorNumerics.ClampToFinite(source, Vector128<float>.Zero, Vector128<float>.One);
            Vector128<float> alpha = Vector128_.ShuffleNative(source, 0b_11_11_11_11);
            Vector128<float> storedAlpha = Vector128.Round(alpha * Vector128.Create(GetUnormMaximum<TComponent>()));

            // RGB is associated with the quantized alpha. The alpha lane stores that value.
            Vector128<float> alphaMask = Vector128.Create(0, 0, 0, -1).AsSingle();
            return Vector128.ConditionalSelect(alphaMask, storedAlpha, source * storedAlpha);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> source)
        {
            source = ColorNumerics.ClampToFinite(source, Vector256<float>.Zero, Vector256<float>.One);
            Vector256<float> alpha = Vector256_.ShuffleNative(source, 0b_11_11_11_11);
            Vector256<float> storedAlpha = Vector256.Round(alpha * Vector256.Create(GetUnormMaximum<TComponent>()));

            // Each four-lane group uses its own stored alpha, as in the 128-bit form.
            Vector256<float> alphaMask = Vector256.Create(0, 0, 0, -1, 0, 0, 0, -1).AsSingle();
            return Vector256.ConditionalSelect(alphaMask, storedAlpha, source * storedAlpha);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> source)
        {
            source = ColorNumerics.ClampToFinite(source, Vector512<float>.Zero, Vector512<float>.One);
            Vector512<float> alpha = Vector512_.ShuffleNative(source, 0b_11_11_11_11);
            Vector512<float> storedAlpha = Vector512.Round(alpha * Vector512.Create(GetUnormMaximum<TComponent>()));

            // Each four-lane group uses its own stored alpha, as in the 128-bit form.
            Vector512<float> alphaMask = Vector512.Create(0, 0, 0, -1, 0, 0, 0, -1, 0, 0, 0, -1, 0, 0, 0, -1).AsSingle();
            return Vector512.ConditionalSelect(alphaMask, storedAlpha, source * storedAlpha);
        }
    }

    /// <summary>
    /// Converts associated scaled RGBA pixels to associated magnitudes of <typeparamref name="TComponent"/>, with the alpha
    /// value that the destination stores.
    /// </summary>
    /// <remarks>
    /// Alpha is made finite and nonnegative. Zero alpha gives zero for all components.
    /// When alpha * maximum is already a whole number, RGB is multiplied by the maximum. This keeps RGB values that are on
    /// storage midpoints. Otherwise, RGB is divided by alpha and multiplied by the stored alpha.
    /// Then RGB is bounded to [0, stored alpha], so the stored pixel is a valid associated color.
    /// The maximum is 255 for <see cref="byte"/> and 65535 for <see cref="ushort"/>.
    /// </remarks>
    /// <typeparam name="TComponent">The unsigned storage component: <see cref="byte"/> or <see cref="ushort"/>.</typeparam>
    public readonly struct ReassociateToUnormOperator<TComponent> : IAlphaOperator
        where TComponent : unmanaged
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Apply(Vector128<float> source)
        {
            Vector128<float> zero = Vector128<float>.Zero;
            Vector128<float> maximum = Vector128.Create(GetUnormMaximum<TComponent>());

            // Keep positive finite alpha for the RGB division. Infinity becomes float.MaxValue.
            Vector128<float> alpha = Vector128_.ShuffleNative(source, 0b_11_11_11_11);
            alpha = ColorNumerics.ClampToFinite(alpha, zero, Vector128.Create(float.MaxValue));
            Vector128<float> scaledAlpha = alpha * maximum;
            Vector128<float> storedAlpha = Vector128.Round(ColorNumerics.ClampToFinite(scaledAlpha, zero, maximum));
            Vector128<float> result = (source / alpha) * storedAlpha;

            Vector128<float> alphaMask = Vector128.Create(0, 0, 0, -1).AsSingle();
            result = Vector128.ConditionalSelect(Vector128.Equals(scaledAlpha, storedAlpha), source * maximum, result);
            result = Vector128.ConditionalSelect(alphaMask, storedAlpha, result);
            result = ColorNumerics.ClampToFinite(result, zero, storedAlpha);
            return Vector128.ConditionalSelect(Vector128.Equals(alpha, zero), zero, result);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Apply(Vector256<float> source)
        {
            Vector256<float> zero = Vector256<float>.Zero;
            Vector256<float> maximum = Vector256.Create(GetUnormMaximum<TComponent>());

            // Each four-lane group uses its own alpha, with the same rules as the 128-bit form.
            Vector256<float> alpha = Vector256_.ShuffleNative(source, 0b_11_11_11_11);
            alpha = ColorNumerics.ClampToFinite(alpha, zero, Vector256.Create(float.MaxValue));
            Vector256<float> scaledAlpha = alpha * maximum;
            Vector256<float> storedAlpha = Vector256.Round(ColorNumerics.ClampToFinite(scaledAlpha, zero, maximum));
            Vector256<float> result = (source / alpha) * storedAlpha;

            Vector256<float> alphaMask = Vector256.Create(0, 0, 0, -1, 0, 0, 0, -1).AsSingle();
            result = Vector256.ConditionalSelect(Vector256.Equals(scaledAlpha, storedAlpha), source * maximum, result);
            result = Vector256.ConditionalSelect(alphaMask, storedAlpha, result);
            result = ColorNumerics.ClampToFinite(result, zero, storedAlpha);
            return Vector256.ConditionalSelect(Vector256.Equals(alpha, zero), zero, result);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Apply(Vector512<float> source)
        {
            Vector512<float> zero = Vector512<float>.Zero;
            Vector512<float> maximum = Vector512.Create(GetUnormMaximum<TComponent>());

            // Each four-lane group uses its own alpha, with the same rules as the 128-bit form.
            Vector512<float> alpha = Vector512_.ShuffleNative(source, 0b_11_11_11_11);
            alpha = ColorNumerics.ClampToFinite(alpha, zero, Vector512.Create(float.MaxValue));
            Vector512<float> scaledAlpha = alpha * maximum;
            Vector512<float> storedAlpha = Vector512.Round(ColorNumerics.ClampToFinite(scaledAlpha, zero, maximum));
            Vector512<float> result = (source / alpha) * storedAlpha;

            Vector512<float> alphaMask = Vector512.Create(0, 0, 0, -1, 0, 0, 0, -1, 0, 0, 0, -1, 0, 0, 0, -1).AsSingle();
            result = Vector512.ConditionalSelect(Vector512.Equals(scaledAlpha, storedAlpha), source * maximum, result);
            result = Vector512.ConditionalSelect(alphaMask, storedAlpha, result);
            result = ColorNumerics.ClampToFinite(result, zero, storedAlpha);
            return Vector512.ConditionalSelect(Vector512.Equals(alpha, zero), zero, result);
        }
    }
}
