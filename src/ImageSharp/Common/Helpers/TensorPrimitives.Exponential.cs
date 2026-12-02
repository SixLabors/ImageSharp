// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.Common.Helpers;

/// <content>
/// Approximates base-two logarithms and exponentials of components.
/// </content>
internal static partial class TensorPrimitives_
{
    /// <summary>
    /// Approximates the base-two logarithm of each component.
    /// </summary>
    /// <remarks>
    /// Each component is positive, normal and finite. The scalar form gives the same result as each SIMD lane.
    /// The approximation is not exactly zero at one.
    /// </remarks>
    public readonly struct Log2Operator : IUnaryOperator
    {
        /// <inheritdoc/>
        public float Invoke(float value)
        {
            const float ExponentScale = 1F / (1 << 23);
            const float Offset = 124.225514990F;
            const float Linear = 1.498030302F;
            const float Numerator = 1.725879990F;
            const float Denominator = 0.3520887068F;

            // Keep the 23 mantissa bits and set exponent 126 to put the mantissa in [0.5,1).
            // Combine the encoded exponent and the rational mantissa correction to approximate log2.
            int bits = BitConverter.SingleToInt32Bits(value);
            float mantissa = BitConverter.Int32BitsToSingle((bits & 0x007FFFFF) | 0x3F000000);
            float logarithm = ((float)bits * ExponentScale) - Offset;
            logarithm -= Linear * mantissa;
            return logarithm - (Numerator / (Denominator + mantissa));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector128<float> Invoke(Vector128<float> value) => Vector128_.Log2(value);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector256<float> Invoke(Vector256<float> value) => Vector256_.Log2(value);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector512<float> Invoke(Vector512<float> value) => Vector512_.Log2(value);
    }

    /// <summary>
    /// Approximates two raised to each component.
    /// </summary>
    /// <remarks>
    /// The results include the binary32 underflow and overflow ranges. NaN gives NaN.
    /// The scalar form gives the same result as each SIMD lane.
    /// </remarks>
    public readonly struct Exp2Operator : IUnaryOperator
    {
        /// <inheritdoc/>
        public float Invoke(float value)
        {
            const float SignificandScale = 1 << 23;
            const float Offset = 121.274057500F;
            const float Linear = 1.490129070F;
            const float Numerator = 27.728023300F;
            const float Denominator = 4.84252568F;
            const float SubnormalScale = 1 << 24;

            if (float.IsNaN(value))
            {
                return value;
            }

            if (value < -150F)
            {
                return 0F;
            }

            if (value > 128F)
            {
                return float.PositiveInfinity;
            }

            // Construct normal exponent bits, then scale into the subnormal or upper boundary range.
            // Small outputs are built at 2^24 times their magnitude and large outputs at half their magnitude.
            bool low = value < -126F;
            bool high = value > 127F;
            float exponent = value + (low ? 24F : 0F) - (high ? 1F : 0F);

            // Approximate exponent and mantissa bits together. Reinterpretation replaces a separate exponentiation step.
            float fraction = exponent - MathF.Floor(exponent);
            float bits = exponent + Offset - (Linear * fraction);
            bits += Numerator / (Denominator - fraction);
            bits *= SignificandScale;
            bits = Math.Clamp(bits, 0F, (float)0x7F800000);
            float result = BitConverter.Int32BitsToSingle((int)bits);
            result *= low ? 1F / SubnormalScale : 1F;
            return result * (high ? 2F : 1F);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector128<float> Invoke(Vector128<float> value) => Vector128_.Exp2(value);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector256<float> Invoke(Vector256<float> value) => Vector256_.Exp2(value);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector512<float> Invoke(Vector512<float> value) => Vector512_.Exp2(value);
    }
}
