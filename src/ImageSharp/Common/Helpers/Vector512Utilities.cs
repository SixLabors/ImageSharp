// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace SixLabors.ImageSharp.Common.Helpers;

/// <summary>
/// Defines utility methods for <see cref="Vector512{T}"/> that have either:
/// <list type="number">
/// <item>Not yet been normalized in the runtime.</item>
/// <item>Produce codegen that is poorly optimized by the runtime.</item>
/// </list>
/// Should only be used if the intrinsics are available.
/// </summary>
#pragma warning disable SA1649 // File name should match first type name
internal static class Vector512_
#pragma warning restore SA1649 // File name should match first type name
{
    /// <summary>
    /// Interleaves the lower eight bytes of each 128-bit lane from two vectors.
    /// </summary>
    /// <param name="left">The first bytes in each output pair.</param>
    /// <param name="right">The second bytes in each output pair.</param>
    /// <returns>The interleaved byte pairs in their original 128-bit lanes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<byte> UnpackLow(Vector512<byte> left, Vector512<byte> right)
    {
        if (Avx512BW.IsSupported)
        {
            return Avx512BW.UnpackLow(left, right);
        }

        // AVX-512F alone does not provide byte unpacking. Each 256-bit half retains the same independent 128-bit lanes.
        return Vector512.Create(Vector256_.UnpackLow(left.GetLower(), right.GetLower()), Vector256_.UnpackLow(left.GetUpper(), right.GetUpper()));
    }

    /// <summary>
    /// Interleaves the upper eight bytes of each 128-bit lane from two vectors.
    /// </summary>
    /// <param name="left">The first bytes in each output pair.</param>
    /// <param name="right">The second bytes in each output pair.</param>
    /// <returns>The interleaved byte pairs in their original 128-bit lanes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<byte> UnpackHigh(Vector512<byte> left, Vector512<byte> right)
    {
        if (Avx512BW.IsSupported)
        {
            return Avx512BW.UnpackHigh(left, right);
        }

        // AVX-512F alone does not provide byte unpacking. Each 256-bit half retains the same independent 128-bit lanes.
        return Vector512.Create(Vector256_.UnpackHigh(left.GetLower(), right.GetLower()), Vector256_.UnpackHigh(left.GetUpper(), right.GetUpper()));
    }

    /// <summary>
    /// Approximates base-two exponentials in single-precision SIMD lanes.
    /// </summary>
    /// <param name="value">The binary exponents.</param>
    /// <returns>The powers of two, including the binary32 underflow and overflow ranges.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Exp2(Vector512<float> value)
    {
        // The binary32 exponent bias. The bits (k + exponentBias) << 23 give 2^k for an integer k from -126 to 127.
        const int exponentBias = 127;

        // The coefficients of N(f) / D(f), a (3,3) rational approximation of 2^f for f in [0, 1).
        // The coefficient with index i multiplies f^i. The coefficient of f^3 in N is one.
        // N(0) / D(0) is almost 1 and N(1) / D(1) is almost 2. Thus the result is almost continuous where the integer part changes.
        const float numerator0 = 9.85506591e+01F;
        const float numerator1 = 4.88687798e+01F;
        const float numerator2 = 1.01749063e+01F;
        const float denominator0 = 9.85506633e+01F;
        const float denominator1 = -1.94414990e+01F;
        const float denominator2 = -2.22328856e-02F;
        const float denominator3 = 2.10242958e-01F;

        // The method builds outputs less than 2^-126 at 2^24 times their magnitude. A multiplication by subnormalScale (2^-24) scales them back.
        const float subnormalScale = 1F / (1 << 24);

        Vector512<float> normal = Vector512.GreaterThanOrEqual(value, Vector512.Create(-126F))
            & Vector512.LessThanOrEqual(value, Vector512.Create(127F));
        bool hasSpecial = normal.AsUInt32() != Vector512<uint>.AllBitsSet;
        Vector512<float> exponent = value;
        Vector512<float> low = default;
        Vector512<float> high = default;
        if (hasSpecial)
        {
            // Build small outputs at 2^24 times their magnitude and large outputs at half their magnitude.
            // Then the floor of each kept exponent is a normal binary32 exponent, from -126 to 127.
            low = Vector512.LessThan(value, Vector512.Create(-126F));
            high = Vector512.GreaterThan(value, Vector512.Create(127F));
            exponent += Vector512.ConditionalSelect(low, Vector512.Create(24F), Vector512<float>.Zero);
            exponent -= Vector512.ConditionalSelect(high, Vector512<float>.One, Vector512<float>.Zero);
        }

        // Split each lane into an integer power and a fraction in [0, 1), as the scalar form does. The exponent bits give the
        // power directly. After the low and high adjustments, lanes from -150 to 128 have floors from -126 to 127.
        // Thus ConvertToInt32Native needs no saturation correction. NaN and out-of-range lanes give undefined powers here.
        // The selections below replace their results.
        Vector512<float> floor = Vector512.Floor(exponent);
        Vector512<float> power = Vector512.ShiftLeft(Vector512.ConvertToInt32Native(floor) + Vector512.Create(exponentBias), 23).AsSingle();
        Vector512<float> fraction = exponent - floor;

        // A (3,3) rational approximation gives 2^fraction. Horner's scheme starts from the highest coefficient.
        // The highest numerator coefficient is one.
        Vector512<float> numerator = fraction + Vector512.Create(numerator2);
        numerator = Vector512.MultiplyAddEstimate(numerator, fraction, Vector512.Create(numerator1));
        numerator = Vector512.MultiplyAddEstimate(numerator, fraction, Vector512.Create(numerator0));

        Vector512<float> denominator = Vector512.MultiplyAddEstimate(fraction, Vector512.Create(denominator3), Vector512.Create(denominator2));
        denominator = Vector512.MultiplyAddEstimate(denominator, fraction, Vector512.Create(denominator1));
        denominator = Vector512.MultiplyAddEstimate(denominator, fraction, Vector512.Create(denominator0));

        // The numerator is about 100 times the result, so a multiplication by the power first can overflow near the top of
        // the range. The power is a power of two. Thus the division first gives the same rounded result while it is normal.
        Vector512<float> result = numerator / denominator * power;
        if (hasSpecial)
        {
            // Scale the built outputs back. Then set lanes less than -150 to zero, lanes more than 128 to infinity, and NaN lanes to NaN.
            result *= Vector512.ConditionalSelect(low, Vector512.Create(subnormalScale), Vector512<float>.One);
            result *= Vector512.ConditionalSelect(high, Vector512.Create(2F), Vector512<float>.One);
            result = Vector512.ConditionalSelect(Vector512.LessThan(value, Vector512.Create(-150F)), Vector512<float>.Zero, result);
            result = Vector512.ConditionalSelect(Vector512.GreaterThan(value, Vector512.Create(128F)), Vector512.Create(float.PositiveInfinity), result);
            result = Vector512.ConditionalSelect(Vector512.Equals(value, value), result, value);
        }

        return result;
    }

    /// <summary>
    /// Approximates natural exponentials without widening float SIMD lanes.
    /// </summary>
    /// <param name="value">The natural logarithms of the outputs.</param>
    /// <returns>The exponentials in the original lane order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Exp(Vector512<float> value)
    {
        const float InverseLogTwo = 1.4426950408889634F;
        return Exp2(value * Vector512.Create(InverseLogTwo));
    }

    /// <summary>
    /// Approximates base-two logarithms in single-precision SIMD lanes.
    /// </summary>
    /// <param name="value">The positive, normal and finite values.</param>
    /// <returns>The approximate logarithms. The approximation is not exactly zero at one.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Log2(Vector512<float> value)
    {
        // The binary32 bits of 2/3, rounded up. The range reduction below removes the exponent of value / (2/3).
        const int twoThirdsBits = 0x3F2AAAAB;

        // The coefficients of P(x) / Q(x), a (2,2) rational approximation of log2(1 + x) for x in [-1/3, 1/3].
        // The coefficient with index i multiplies x^i. numerator0 is almost zero because log2(1) is zero.
        // numerator1 / denominator0 is almost 1 / ln(2), the slope of log2(1 + x) at x = 0.
        const float numerator0 = -1.8503833400518310E-06F;
        const float numerator1 = 1.4287160470083755E+00F;
        const float numerator2 = 7.4245873327820566E-01F;
        const float denominator0 = 9.9032814277590719E-01F;
        const float denominator1 = 1.0096718572241148E+00F;
        const float denominator2 = 1.7409343003366853E-01F;

        // Reduce the range, as the scalar form does. The arithmetic shift gives the exponent of value / (2/3).
        // The subtraction of the exponent leaves a mantissa in [2/3, 4/3), so x = mantissa - 1 is in [-1/3, 1/3].
        Vector512<int> bits = value.AsInt32();
        Vector512<int> exponent = Vector512.ShiftRightArithmetic(bits - Vector512.Create(twoThirdsBits), 23);
        Vector512<float> x = (bits - Vector512.ShiftLeft(exponent, 23)).AsSingle() - Vector512<float>.One;

        // A (2,2) rational approximation gives log2(1 + x). Horner's scheme starts from the highest coefficient.
        Vector512<float> numerator = Vector512.MultiplyAddEstimate(Vector512.Create(numerator2), x, Vector512.Create(numerator1));
        numerator = Vector512.MultiplyAddEstimate(numerator, x, Vector512.Create(numerator0));

        Vector512<float> denominator = Vector512.MultiplyAddEstimate(Vector512.Create(denominator2), x, Vector512.Create(denominator1));
        denominator = Vector512.MultiplyAddEstimate(denominator, x, Vector512.Create(denominator0));

        // log2(value) = exponent + log2(mantissa).
        return (numerator / denominator) + Vector512.ConvertToSingle(exponent);
    }

    /// <summary>
    /// Raises nonnegative values to a nonzero finite power with single-precision SIMD log2 and exp2 approximations.
    /// </summary>
    /// <param name="value">The nonnegative bases.</param>
    /// <param name="exponent">The nonzero finite exponent shared by every component.</param>
    /// <returns>The powers in the original lane order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Pow(Vector512<float> value, float exponent)
    {
        const uint SmallestNormalBits = 0x00800000;
        const uint InfinityBits = 0x7F800000;
        const float SubnormalScale = 1 << 24;

        // A positive, normal, finite base has a bit pattern in [SmallestNormalBits, InfinityBits).
        // A subtraction of the lower bound moves that range to [0, InfinityBits - SmallestNormalBits) as unsigned integers.
        // Subnormal, infinite, NaN and negative bases are outside this range. Zero is also outside it.
        // Black pixels make zero frequent. Thus, the fast path also puts back zero lanes, with the same selection as the special path.
        // One test for each block finds the blocks where no other special handling changes a lane.
        // Ordinary lanes use the same arithmetic on the two paths.
        Vector512<float> zero = Vector512.Equals(value, Vector512<float>.Zero);
        Vector512<uint> ordinary = Vector512.LessThan(
            value.AsUInt32() - Vector512.Create(SmallestNormalBits),
            Vector512.Create(InfinityBits - SmallestNormalBits));

        bool special = (ordinary | zero.AsUInt32()) != Vector512<uint>.AllBitsSet;

        Vector512<uint> small = default;
        Vector512<float> normalized = value;
        if (special)
        {
            // In this path, zero uses a safe logarithm input. The selection after the exponentiation puts back its result.
            // A multiplication by 2^24 makes positive subnormal inputs normal. The code below subtracts 24 from their logarithms.
            Vector512<float> positive = Vector512.ConditionalSelect(zero, Vector512<float>.One, value);
            small = Vector512.LessThan(positive.AsUInt32(), Vector512.Create(SmallestNormalBits));
            normalized = Vector512.ConditionalSelect(small.AsSingle(), positive * Vector512.Create(SubnormalScale), positive);
        }

        Vector512<float> logarithm = Log2(normalized);
        if (special)
        {
            logarithm -= Vector512.ConditionalSelect(small.AsSingle(), Vector512.Create(24F), Vector512<float>.Zero);
        }

        Vector512<float> result = Exp2(logarithm * Vector512.Create(exponent));

        // Exponent zero is handled before this helper. Other powers of zero give zero or positive infinity.
        // On the fast path, the logarithm input of a zero lane has no meaning.
        // This selection replaces the result of a zero lane on the two paths.
        float zeroResult = exponent < 0F ? float.PositiveInfinity : 0F;
        result = Vector512.ConditionalSelect(zero, Vector512.Create(zeroResult), result);

        if (special)
        {
            float infinityResult = exponent < 0F ? 0F : float.PositiveInfinity;
            result = Vector512.ConditionalSelect(Vector512.Equals(value, Vector512.Create(float.PositiveInfinity)), Vector512.Create(infinityResult), result);

            // These selections also prevent a change to the calculation of an ordinary lane by a special lane next to it.
            result = Vector512.ConditionalSelect(Vector512.Equals(value, value), result, value);
        }

        // The logarithm approximation is not exactly zero at one. Thus, the code keeps an exact result for one on the two paths.
        return Vector512.ConditionalSelect(Vector512.Equals(value, Vector512<float>.One), value, result);
    }

    /// <summary>
    /// Average packed unsigned 8-bit integers in <paramref name="left"/> and <paramref name="right"/>, rounding up, and store the results.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed unsigned 8-bit integers to average.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed unsigned 8-bit integers to average.
    /// </param>
    /// <returns>
    /// A vector containing (<paramref name="left"/> + <paramref name="right"/> + 1) &gt;&gt; 1 in each of its 64 lanes.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<byte> Average(Vector512<byte> left, Vector512<byte> right)
    {
        if (Avx512BW.IsSupported)
        {
            return Avx512BW.Average(left, right);
        }

        // (a | b) - ((a ^ b) >> 1) equals (a + b + 1) >> 1 without the carry into a wider lane:
        // a + b = 2 * (a & b) + (a ^ b), and the shared and differing bits round up together.
        return (left | right) - ((left ^ right) >>> 1);
    }

    /// <summary>
    /// Average packed unsigned 8-bit integers in <paramref name="left"/> and <paramref name="right"/>, rounding down, and store the results.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed unsigned 8-bit integers to average.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed unsigned 8-bit integers to average.
    /// </param>
    /// <returns>
    /// A vector containing (<paramref name="left"/> + <paramref name="right"/>) &gt;&gt; 1 in each of its 64 lanes.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<byte> AverageRoundDown(Vector512<byte> left, Vector512<byte> right)
    {
        if (Avx512BW.IsSupported)
        {
            // VPAVGB rounds up. The complement of both inputs and of the result gives the average rounded down:
            // 255 - ((255 - a) + (255 - b) + 1) / 2, rounded down, is (a + b) / 2, rounded down.
            return ~Avx512BW.Average(~left, ~right);
        }

        // (a & b) + ((a ^ b) >> 1) equals (a + b) >> 1 without the carry into a wider lane:
        // a + b = 2 * (a & b) + (a ^ b), and the shift drops the low bit of the differing bits.
        return (left & right) + ((left ^ right) >>> 1);
    }

    /// <summary>
    /// Average packed signed 32-bit integers in <paramref name="left"/> and <paramref name="right"/>, rounding toward zero, and store the results.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed signed 32-bit integers to average.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed signed 32-bit integers to average.
    /// </param>
    /// <returns>
    /// A vector containing (<paramref name="left"/> + <paramref name="right"/>) / 2, rounded toward zero, in each of its 16 lanes.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<int> AverageRoundToZero(Vector512<int> left, Vector512<int> right)
    {
        // (a & b) + ((a ^ b) >> 1) equals (a + b) >> 1, rounded down, without a 33-bit sum:
        // a + b = 2 * (a & b) + (a ^ b), and the arithmetic shift keeps the sign.
        Vector512<int> difference = left ^ right;
        Vector512<int> floor = (left & right) + (difference >> 1);

        // Division rounds toward zero, so a negative floor of an odd sum is one too low.
        // floor >>> 31 is one only when the floor is negative, and bit zero of a ^ b is one only when the sum is odd.
        return floor + (difference & (floor >>> 31));
    }

    /// <summary>
    /// Multiply the packed 16-bit unsigned integers in <paramref name="left"/> and <paramref name="right"/>, producing
    /// intermediate unsigned 32-bit integers, and store the high 16 bits of the intermediate integers in the result.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed 16-bit unsigned integers to multiply.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed 16-bit unsigned integers to multiply.
    /// </param>
    /// <returns>
    /// A vector containing the high 16 bits of the products of the packed 16-bit unsigned integers
    /// from <paramref name="left"/> and <paramref name="right"/>, in each of its 32 lanes.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ushort> MultiplyHigh(Vector512<ushort> left, Vector512<ushort> right)
    {
        if (Avx512BW.IsSupported)
        {
            return Avx512BW.MultiplyHigh(left, right);
        }

        // Each 32-bit lane holds the full product of two 16-bit values, so the shift gives the exact high half.
        (Vector512<uint> leftLow, Vector512<uint> leftHigh) = Vector512.Widen(left);
        (Vector512<uint> rightLow, Vector512<uint> rightHigh) = Vector512.Widen(right);
        return Vector512.Narrow((leftLow * rightLow) >>> 16, (leftHigh * rightHigh) >>> 16);
    }

    /// <summary>
    /// Multiply the packed signed 16-bit integers in <paramref name="left"/> and <paramref name="right"/>, producing
    /// intermediate signed 32-bit integers, and store the high 16 bits of the intermediate integers in the result.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed 16-bit signed integers to multiply.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed 16-bit signed integers to multiply.
    /// </param>
    /// <returns>
    /// A vector containing the high 16 bits of the products of the packed 16-bit signed integers
    /// from <paramref name="left"/> and <paramref name="right"/>, in each of its 32 lanes.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<short> MultiplyHigh(Vector512<short> left, Vector512<short> right)
    {
        if (Avx512BW.IsSupported)
        {
            return Avx512BW.MultiplyHigh(left, right);
        }

        // Each 32-bit lane holds the full signed product of two 16-bit values. The arithmetic shift gives the exact
        // high half, which always fits in 16 bits, so the truncating narrow keeps it.
        (Vector512<int> leftLow, Vector512<int> leftHigh) = Vector512.Widen(left);
        (Vector512<int> rightLow, Vector512<int> rightHigh) = Vector512.Widen(right);
        return Vector512.Narrow((leftLow * rightLow) >> 16, (leftHigh * rightHigh) >> 16);
    }

    /// <summary>
    /// Average packed unsigned 16-bit integers in <paramref name="left"/> and <paramref name="right"/>, rounding up, and store the results.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed unsigned 16-bit integers to average.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed unsigned 16-bit integers to average.
    /// </param>
    /// <returns>
    /// A vector containing (<paramref name="left"/> + <paramref name="right"/> + 1) &gt;&gt; 1 in each of its 32 lanes.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ushort> Average(Vector512<ushort> left, Vector512<ushort> right)
    {
        if (Avx512BW.IsSupported)
        {
            return Avx512BW.Average(left, right);
        }

        // (a | b) - ((a ^ b) >> 1) equals (a + b + 1) >> 1 without the carry into a wider lane:
        // a + b = 2 * (a & b) + (a ^ b), and the shared and differing bits round up together.
        return (left | right) - ((left ^ right) >>> 1);
    }

    /// <summary>
    /// Packs signed 32-bit integers to signed 16-bit integers and saturates.
    /// </summary>
    /// <param name="left">The left hand source vector.</param>
    /// <param name="right">The right hand source vector.</param>
    /// <returns>The <see cref="Vector512{Int16}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<short> PackSignedSaturate(Vector512<int> left, Vector512<int> right)
    {
        if (Avx512BW.IsSupported)
        {
            return Avx512BW.PackSignedSaturate(left, right);
        }

        return Vector512.Create(
            Vector256_.PackSignedSaturate(left.GetLower(), right.GetLower()),
            Vector256_.PackSignedSaturate(left.GetUpper(), right.GetUpper()));
    }

    /// <summary>
    /// Narrows four vectors of signed 32-bit integers to one vector of bytes, in source order, with unsigned saturation.
    /// </summary>
    /// <remarks>
    /// A negative value becomes 0, and a value above 255 becomes 255. Byte k holds element k % 16 of vector k / 16.
    /// </remarks>
    /// <param name="v0">The values for bytes 0 to 15.</param>
    /// <param name="v1">The values for bytes 16 to 31.</param>
    /// <param name="v2">The values for bytes 32 to 47.</param>
    /// <param name="v3">The values for bytes 48 to 63.</param>
    /// <returns>The <see cref="Vector512{Byte}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<byte> NarrowToByteWithSaturation(Vector512<int> v0, Vector512<int> v1, Vector512<int> v2, Vector512<int> v3)
    {
        if (Avx512BW.IsSupported)
        {
            // The packs work in each 128-bit lane L. After the two steps, dword 4L + j of the result holds the four
            // narrowed bytes of elements 4L to 4L + 3 of vj. The permute moves these dwords back to source order.
            Vector512<short> low = Avx512BW.PackSignedSaturate(v0, v1);
            Vector512<short> high = Avx512BW.PackSignedSaturate(v2, v3);
            Vector512<byte> packed = Avx512BW.PackUnsignedSaturate(low, high);
            Vector512<int> order = Vector512.Create(0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15);
            return Vector512.ShuffleNative(packed.AsInt32(), order).AsByte();
        }

        // The portable narrowing keeps the source order. The signed step saturates to the 16-bit range. The maximum with
        // zero then makes each value non-negative, so the unsigned step saturates it to [0, 255].
        Vector512<short> lower = Vector512.NarrowWithSaturation(v0, v1);
        Vector512<short> upper = Vector512.NarrowWithSaturation(v2, v3);
        return Vector512.NarrowWithSaturation(
            Vector512.Max(lower, Vector512<short>.Zero).AsUInt16(),
            Vector512.Max(upper, Vector512<short>.Zero).AsUInt16());
    }

    /// <summary>
    /// Interleaves the lower signed 64-bit integers of each 128-bit lane.
    /// </summary>
    /// <param name="left">The left hand source vector.</param>
    /// <param name="right">The right hand source vector.</param>
    /// <returns>The <see cref="Vector512{Int64}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<long> UnpackLow(Vector512<long> left, Vector512<long> right)
    {
        if (Avx512F.IsSupported)
        {
            return Avx512F.UnpackLow(left, right);
        }

        return Vector512.Create(
            Vector256_.UnpackLow(left.GetLower(), right.GetLower()),
            Vector256_.UnpackLow(left.GetUpper(), right.GetUpper()));
    }

    /// <summary>
    /// Interleaves the upper signed 64-bit integers of each 128-bit lane.
    /// </summary>
    /// <param name="left">The left hand source vector.</param>
    /// <param name="right">The right hand source vector.</param>
    /// <returns>The <see cref="Vector512{Int64}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<long> UnpackHigh(Vector512<long> left, Vector512<long> right)
    {
        if (Avx512F.IsSupported)
        {
            return Avx512F.UnpackHigh(left, right);
        }

        return Vector512.Create(
            Vector256_.UnpackHigh(left.GetLower(), right.GetLower()),
            Vector256_.UnpackHigh(left.GetUpper(), right.GetUpper()));
    }

    /// <summary>
    /// Interleaves the lower signed 16-bit integers of each 128-bit lane.
    /// </summary>
    /// <param name="left">The left hand source vector.</param>
    /// <param name="right">The right hand source vector.</param>
    /// <returns>The <see cref="Vector512{Int16}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<short> UnpackLow(Vector512<short> left, Vector512<short> right)
    {
        if (Avx512BW.IsSupported)
        {
            return Avx512BW.UnpackLow(left, right);
        }

        return Vector512.Create(
            Vector256_.UnpackLow(left.GetLower(), right.GetLower()),
            Vector256_.UnpackLow(left.GetUpper(), right.GetUpper()));
    }

    /// <summary>
    /// Interleaves the upper signed 16-bit integers of each 128-bit lane.
    /// </summary>
    /// <param name="left">The left hand source vector.</param>
    /// <param name="right">The right hand source vector.</param>
    /// <returns>The <see cref="Vector512{Int16}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<short> UnpackHigh(Vector512<short> left, Vector512<short> right)
    {
        if (Avx512BW.IsSupported)
        {
            return Avx512BW.UnpackHigh(left, right);
        }

        return Vector512.Create(
            Vector256_.UnpackHigh(left.GetLower(), right.GetLower()),
            Vector256_.UnpackHigh(left.GetUpper(), right.GetUpper()));
    }

    /// <summary>
    /// Interleaves the lower signed 32-bit integers of each 128-bit lane.
    /// </summary>
    /// <param name="left">The left hand source vector.</param>
    /// <param name="right">The right hand source vector.</param>
    /// <returns>The <see cref="Vector512{Int32}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<int> UnpackLow(Vector512<int> left, Vector512<int> right)
    {
        if (Avx512F.IsSupported)
        {
            return Avx512F.UnpackLow(left, right);
        }

        return Vector512.Create(
            Vector256_.UnpackLow(left.GetLower(), right.GetLower()),
            Vector256_.UnpackLow(left.GetUpper(), right.GetUpper()));
    }

    /// <summary>
    /// Interleaves the upper signed 32-bit integers of each 128-bit lane.
    /// </summary>
    /// <param name="left">The left hand source vector.</param>
    /// <param name="right">The right hand source vector.</param>
    /// <returns>The <see cref="Vector512{Int32}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<int> UnpackHigh(Vector512<int> left, Vector512<int> right)
    {
        if (Avx512F.IsSupported)
        {
            return Avx512F.UnpackHigh(left, right);
        }

        return Vector512.Create(
            Vector256_.UnpackHigh(left.GetLower(), right.GetLower()),
            Vector256_.UnpackHigh(left.GetUpper(), right.GetUpper()));
    }

    /// <summary>
    /// Selects each 32-bit element from one of two vectors by index.
    /// </summary>
    /// <param name="lower">The vector that supplies indices 0 through 15.</param>
    /// <param name="indices">The source index of each destination element.</param>
    /// <param name="upper">The vector that supplies indices 16 through 31.</param>
    /// <returns>The <see cref="Vector512{Int32}"/>.</returns>
    /// <remarks>
    /// An index addresses the 32 elements of the two vectors together. The portable form shuffles
    /// each vector by the low four bits and then selects between the two results on bit four, which
    /// is what the instruction does in one step.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<int> PermuteVar16x32x2(Vector512<int> lower, Vector512<int> indices, Vector512<int> upper)
    {
        if (Avx512F.IsSupported)
        {
            return Avx512F.PermuteVar16x32x2(lower, indices, upper);
        }

        // All masked indices are valid, so the native shuffles do not need out-of-range zeroing.
        Vector512<int> within = indices & Vector512.Create(15);
        Vector512<int> selector = Vector512.Equals(indices & Vector512.Create(16), Vector512.Create(16));
        return Vector512.ConditionalSelect(selector, Vector512.ShuffleNative(upper, within), Vector512.ShuffleNative(lower, within));
    }

    /// <summary>
    /// Horizontally adds adjacent pairs of single-precision values in <paramref name="left"/> and
    /// <paramref name="right"/> within each 128-bit lane.
    /// </summary>
    /// <param name="left">The vector whose pair sums fill the two lower values of each 128-bit lane.</param>
    /// <param name="right">The vector whose pair sums fill the two upper values of each 128-bit lane.</param>
    /// <returns>
    /// For each 128-bit lane k, the values (l[4k] + l[4k + 1], l[4k + 2] + l[4k + 3], r[4k] + r[4k + 1],
    /// r[4k + 2] + r[4k + 3]).
    /// </returns>
    /// <remarks>
    /// This extends the 128-bit lane layout of the narrower horizontal additions to four lanes. There is no 512-bit
    /// horizontal addition instruction, so two two-source permutes gather the first and the second value of every
    /// pair, and one addition adds them. The portable form applies the 256-bit operation to each half.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> HorizontalAdd(Vector512<float> left, Vector512<float> right)
    {
        if (Avx512F.IsSupported)
        {
            // Indices 0 to 15 select from left and 16 to 31 from right. Each group of four fills one 128-bit lane.
            Vector512<int> first = Vector512.Create(0, 2, 16, 18, 4, 6, 20, 22, 8, 10, 24, 26, 12, 14, 28, 30);
            Vector512<int> second = Vector512.Create(1, 3, 17, 19, 5, 7, 21, 23, 9, 11, 25, 27, 13, 15, 29, 31);
            Vector512<float> firstValues = Avx512F.PermuteVar16x32x2(left, first, right);
            Vector512<float> secondValues = Avx512F.PermuteVar16x32x2(left, second, right);
            return firstValues + secondValues;
        }

        return Vector512.Create(
            Vector256_.HorizontalAdd(left.GetLower(), right.GetLower()),
            Vector256_.HorizontalAdd(left.GetUpper(), right.GetUpper()));
    }

    /// <summary>
    /// Adds adjacent pairs of single-precision values in <paramref name="left"/>, then in <paramref name="right"/>.
    /// </summary>
    /// <param name="left">The values whose pair sums fill the lower half of the result.</param>
    /// <param name="right">The values whose pair sums fill the upper half of the result.</param>
    /// <returns>
    /// The vector (l0 + l1, l2 + l3, ..., l14 + l15, r0 + r1, ..., r14 + r15).
    /// </returns>
    /// <remarks>
    /// Two two-source permutes gather the even values and the odd values of both sources in order. Indices 0 to 15
    /// select from left and 16 to 31 from right. One addition then adds each pair. The portable form calls the
    /// 256-bit operation once for each source, with the lower and upper halves of that source as the two operands.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> AddPairwise(Vector512<float> left, Vector512<float> right)
    {
        if (Avx512F.IsSupported)
        {
            Vector512<int> even = Vector512.Create(0, 2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 22, 24, 26, 28, 30);
            Vector512<int> odd = Vector512.Create(1, 3, 5, 7, 9, 11, 13, 15, 17, 19, 21, 23, 25, 27, 29, 31);
            return Avx512F.PermuteVar16x32x2(left, even, right) + Avx512F.PermuteVar16x32x2(left, odd, right);
        }

        return Vector512.Create(
            Vector256_.AddPairwise(left.GetLower(), left.GetUpper()),
            Vector256_.AddPairwise(right.GetLower(), right.GetUpper()));
    }

    /// <summary>
    /// Selects each 64-bit element from one of two vectors by index.
    /// </summary>
    /// <param name="lower">The vector that supplies indices 0 through 7.</param>
    /// <param name="indices">The source index of each destination element.</param>
    /// <param name="upper">The vector that supplies indices 8 through 15.</param>
    /// <returns>The <see cref="Vector512{Int64}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<long> PermuteVar8x64x2(Vector512<long> lower, Vector512<long> indices, Vector512<long> upper)
    {
        if (Avx512F.IsSupported)
        {
            return Avx512F.PermuteVar8x64x2(lower, indices, upper);
        }

        // All masked indices are valid, so the native shuffles do not need out-of-range zeroing.
        Vector512<long> within = indices & Vector512.Create(7L);
        Vector512<long> selector = Vector512.Equals(indices & Vector512.Create(8L), Vector512.Create(8L));
        return Vector512.ConditionalSelect(selector, Vector512.ShuffleNative(upper, within), Vector512.ShuffleNative(lower, within));
    }

    /// <summary>
    /// Selects each 16-bit element from one of two vectors by index.
    /// </summary>
    /// <param name="lower">The vector that supplies indices 0 through 31.</param>
    /// <param name="indices">The source index of each destination element.</param>
    /// <param name="upper">The vector that supplies indices 32 through 63.</param>
    /// <returns>The <see cref="Vector512{Int16}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<short> PermuteVar32x16x2(Vector512<short> lower, Vector512<short> indices, Vector512<short> upper)
    {
        if (Avx512BW.IsSupported)
        {
            return Avx512BW.PermuteVar32x16x2(lower, indices, upper);
        }

        // The low five bits select an element. Bit 5 selects the source vector.
        // All masked indices are valid, so the native shuffles do not need out-of-range zeroing.
        Vector512<short> within = indices & Vector512.Create((short)31);
        Vector512<short> selector = Vector512.Equals(indices & Vector512.Create((short)32), Vector512.Create((short)32));
        return Vector512.ConditionalSelect(selector, Vector512.ShuffleNative(upper, within), Vector512.ShuffleNative(lower, within));
    }

    /// <summary>
    /// Selects each 128-bit lane of the result from one of two vectors.
    /// </summary>
    /// <param name="lower">The vector that supplies the first two destination lanes.</param>
    /// <param name="upper">The vector that supplies the last two destination lanes.</param>
    /// <param name="control">Two bits per destination lane, selecting its source lane.</param>
    /// <returns>The <see cref="Vector512{Int32}"/>.</returns>
    /// <remarks>
    /// The first two destination lanes come from <paramref name="lower"/> and the last two from
    /// <paramref name="upper"/>, which is what the instruction does. The portable form expands the
    /// control into element indices and defers to the two-source permute.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<int> Shuffle4x128(Vector512<int> lower, Vector512<int> upper, [ConstantExpected] byte control)
    {
        if (Avx512F.IsSupported)
        {
            return Avx512F.Shuffle4x128(lower, upper, control);
        }

        // The control is a constant, so selecting whole 128-bit lanes lets the JIT fold each choice
        // away. Building an index vector instead would put a loop and a stack buffer in the path of
        // what is otherwise four register moves.
        return Vector512.Create(
            Vector256.Create(SelectLane(lower, control & 3), SelectLane(lower, (control >> 2) & 3)),
            Vector256.Create(SelectLane(upper, (control >> 4) & 3), SelectLane(upper, (control >> 6) & 3)));
    }

    /// <summary>
    /// Returns one 128-bit lane of a vector.
    /// </summary>
    /// <param name="value">The vector to read.</param>
    /// <param name="lane">The lane index, from zero through three.</param>
    /// <returns>The <see cref="Vector128{Int32}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> SelectLane(Vector512<int> value, int lane)
        => lane switch
        {
            0 => value.GetLower().GetLower(),
            1 => value.GetLower().GetUpper(),
            2 => value.GetUpper().GetLower(),
            _ => value.GetUpper().GetUpper(),
        };

    /// <summary>
    /// Adds the absolute differences of packed unsigned 8-bit integers in <paramref name="left"/> and
    /// <paramref name="right"/> into <paramref name="accumulator"/>.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed unsigned 8-bit integers to compare.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed unsigned 8-bit integers to compare.
    /// </param>
    /// <param name="accumulator">
    /// The running total that the differences are added to.
    /// </param>
    /// <returns>
    /// A vector whose lanes together hold <paramref name="accumulator"/> plus the sixty-four absolute differences
    /// </returns>
    /// <remarks>
    /// The spread of the sums across the lanes is not defined, because each platform keeps the grouping
    /// that its own instruction produces. Only the total across all lanes is defined, so the caller must
    /// reduce the result with a horizontal sum and must not read one lane on its own. A lane holds a
    /// 32-bit total, so it cannot overflow until more than sixteen million samples are added to it.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<uint> SumAbsoluteDifferences(Vector512<byte> left, Vector512<byte> right, Vector512<uint> accumulator)
    {
        if (Avx512BW.IsSupported)
        {
            return accumulator + Avx512BW.SumAbsoluteDifferences(left, right).AsUInt32();
        }

        return Vector512.Create(
            Vector256_.SumAbsoluteDifferences(left.GetLower(), right.GetLower(), accumulator.GetLower()),
            Vector256_.SumAbsoluteDifferences(left.GetUpper(), right.GetUpper(), accumulator.GetUpper()));
    }

    /// <summary>
    /// Widens sixteen unsigned bytes to signed 32-bit integers.
    /// </summary>
    /// <param name="value">The sixteen byte lanes.</param>
    /// <returns>The same values in sixteen integer lanes.</returns>
    /// <remarks>The caller must select the hardware-accelerated 512-bit path before calling this method.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<int> Widen(Vector128<byte> value)
        => Avx512F.ConvertToVector512Int32(value);

    /// <summary>
    /// Widens sixteen signed bytes to signed 32-bit integers.
    /// </summary>
    /// <param name="value">The sixteen signed byte lanes.</param>
    /// <returns>The sign-extended values in sixteen integer lanes.</returns>
    /// <remarks>The caller must select the hardware-accelerated 512-bit path before calling this method.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<int> Widen(Vector128<sbyte> value)
        => Avx512F.ConvertToVector512Int32(value);

    /// <summary>
    /// Widens thirty-two unsigned 8-bit integers to signed 16-bit integers.
    /// </summary>
    /// <param name="value">The vector to widen.</param>
    /// <returns>The <see cref="Vector512{Int16}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<short> Widen(Vector256<byte> value)
    {
        if (Avx512BW.IsSupported)
        {
            return Avx512BW.ConvertToVector512Int16(value);
        }

        return Vector512.Create(
            Vector256_.Widen(value.GetLower()),
            Vector256_.Widen(value.GetUpper()));
    }

    /// <summary>
    /// Shifts each 128-bit lane right by a number of bytes, shifting in zeros.
    /// </summary>
    /// <param name="value">The value to shift.</param>
    /// <param name="numBytes">The number of bytes to shift by.</param>
    /// <returns>The <see cref="Vector512{Byte}"/>.</returns>
    /// <remarks>
    /// The shift stays inside each 128-bit lane, which is what the x86 instruction does. Composing
    /// the two halves of the narrower shim reaches the same result on every other path.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<byte> ShiftRightBytesInLane(Vector512<byte> value, [ConstantExpected(Max = (byte)15)] byte numBytes)
    {
        if (Avx512BW.IsSupported)
        {
            return Avx512BW.ShiftRightLogical128BitLane(value, numBytes);
        }

        return Vector512.Create(
            Vector256_.ShiftRightBytesInLane(value.GetLower(), numBytes),
            Vector256_.ShiftRightBytesInLane(value.GetUpper(), numBytes));
    }

    /// <summary>
    /// Shifts each 128-bit lane left by a number of bytes, shifting in zeros.
    /// </summary>
    /// <param name="value">The value to shift.</param>
    /// <param name="numBytes">The number of bytes to shift by.</param>
    /// <returns>The <see cref="Vector512{Byte}"/>.</returns>
    /// <remarks>
    /// The shift stays inside each 128-bit lane, which is what the x86 instruction does. Composing
    /// the two halves of the narrower shim reaches the same result on every other path.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<byte> ShiftLeftBytesInLane(Vector512<byte> value, [ConstantExpected(Max = (byte)15)] byte numBytes)
    {
        if (Avx512BW.IsSupported)
        {
            return Avx512BW.ShiftLeftLogical128BitLane(value, numBytes);
        }

        return Vector512.Create(
            Vector256_.ShiftLeftBytesInLane(value.GetLower(), numBytes),
            Vector256_.ShiftLeftBytesInLane(value.GetUpper(), numBytes));
    }

    /// <summary>
    /// Creates a new vector by selecting values from each 128-bit input lane using the corresponding indices.
    /// </summary>
    /// <param name="vector">The input vector from which values are selected.</param>
    /// <param name="indices">The per-element indices used to select values within each 128-bit lane.</param>
    /// <returns>The shuffled <see cref="Vector512{Byte}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<byte> ShufflePerLane(Vector512<byte> vector, Vector512<byte> indices)
    {
        if (Avx512BW.IsSupported)
        {
            return Avx512BW.Shuffle(vector, indices);
        }

        return Vector512.Create(
            Vector256_.ShufflePerLane(vector.GetLower(), indices.GetLower()),
            Vector256_.ShufflePerLane(vector.GetUpper(), indices.GetUpper()));
    }

    /// <summary>
    /// Creates a new vector by selecting values from each 128-bit input lane, with the same indices in every lane.
    /// </summary>
    /// <param name="vector">The input vector from which values are selected.</param>
    /// <param name="laneIndices">The per-element indices used in each 128-bit lane.</param>
    /// <returns>The shuffled <see cref="Vector512{Byte}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<byte> ShufflePerLane(Vector512<byte> vector, Vector128<byte> laneIndices)
    {
        // Vector512.Create(Vector128) builds the repeated indices with a broadcast and two inserts at each use, and
        // the JIT does not move them out of a loop. Eight 64-bit elements let the JIT fold constant lane indices
        // into one 64-byte constant.
        Vector128<ulong> halves = laneIndices.AsUInt64();
        ulong lower = halves.GetElement(0);
        ulong upper = halves.GetElement(1);
        return ShufflePerLane(vector, Vector512.Create(lower, upper, lower, upper, lower, upper, lower, upper).AsByte());
    }

    /// <summary>
    /// Multiply packed signed 16-bit integers in <paramref name="left"/> and <paramref name="right"/>, producing
    /// intermediate signed 32-bit integers. Horizontally add adjacent pairs of intermediate 32-bit integers, and
    /// pack the results.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed signed 16-bit integers to multiply and add.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed signed 16-bit integers to multiply and add.
    /// </param>
    /// <returns>
    /// A vector containing the results of multiplying and adding adjacent pairs of packed signed 16-bit integers
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<int> MultiplyAddAdjacent(Vector512<short> left, Vector512<short> right)
    {
        if (Avx512BW.IsSupported)
        {
            return Avx512BW.MultiplyAddAdjacent(left, right);
        }

        return Vector512.Create(
            Vector256_.MultiplyAddAdjacent(left.GetLower(), right.GetLower()),
            Vector256_.MultiplyAddAdjacent(left.GetUpper(), right.GetUpper()));
    }

    /// <summary>
    /// Multiply packed unsigned 8-bit integers in <paramref name="left"/> by packed signed 8-bit integers in
    /// <paramref name="right"/>, producing intermediate signed 16-bit integers. Horizontally add adjacent pairs of
    /// intermediate integers and pack the saturated results.
    /// </summary>
    /// <param name="left">
    /// The vector containing packed unsigned 8-bit integers to multiply and add.
    /// </param>
    /// <param name="right">
    /// The vector containing packed signed 8-bit integers to multiply and add.
    /// </param>
    /// <returns>
    /// A vector containing the saturated results of multiplying and adding adjacent pairs of packed 8-bit integers
    /// </returns>
    /// <remarks>
    /// The x86 instruction pairs within each 128-bit lane, so composing the two halves of the
    /// narrower form gives the same lane order on every path.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<short> MultiplyAddAdjacent(Vector512<byte> left, Vector512<sbyte> right)
    {
        if (Avx512BW.IsSupported)
        {
            return Avx512BW.MultiplyAddAdjacent(left, right);
        }

        return Vector512.Create(
            Vector256_.MultiplyAddAdjacent(left.GetLower(), right.GetLower()),
            Vector256_.MultiplyAddAdjacent(left.GetUpper(), right.GetUpper()));
    }

    /// <summary>
    /// Creates a new vector by selecting values from an input vector using the control.
    /// </summary>
    /// <param name="vector">The input vector from which values are selected.</param>
    /// <param name="control">The shuffle control byte.</param>
    /// <returns>The <see cref="Vector512{Single}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> ShuffleNative(Vector512<float> vector, [ConstantExpected] byte control)
        => Avx512F.Shuffle(vector, vector, control);

    /// <summary>
    /// Divides each lane by a divisor with the reciprocal in two parts: <c>FusedMultiplyAdd(value, high, value * low)</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The parts come from <see cref="Numerics.GetReciprocalParts(float, out float, out float)"/>. Their sum has about 48 significant
    /// bits, and the FMA rounds once. Thus, the result is the same value as <c>value / divisor</c>, except when the exact quotient is
    /// very near the midpoint between two floats. A zero result can have the other sign.
    /// </para>
    /// <para>
    /// For each integer value, the quotient is never that near when the divisor is 2^n - 1 with n from 1 to 31. The same is true
    /// when the divisor is 219 or 224 times a power of two. For each float from 2^-64 to 2^16 in magnitude, the quotient is never
    /// that near when the divisor is 255 or 4095.
    /// Each value must be finite. For an infinite value, the result is NaN when the low part is zero or negative.
    /// </para>
    /// <para>
    /// The multiply and the FMA cost less than a vector division. Vector512 is hardware accelerated only with AVX-512F, which
    /// contains the 512-bit FMA. Thus, this method needs no division fallback.
    /// </para>
    /// </remarks>
    /// <param name="value">The values to divide.</param>
    /// <param name="high">The high part of the reciprocal of the divisor, in each lane.</param>
    /// <param name="low">The low part of the reciprocal of the divisor, in each lane.</param>
    /// <returns>The values divided by the divisor.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> DivideByReciprocalParts(Vector512<float> value, Vector512<float> high, Vector512<float> low)
        => Vector512.FusedMultiplyAdd(value, high, value * low);

    /// <summary>
    /// Performs a conversion from a 512-bit vector of 16 single-precision floating-point values to a 512-bit vector of 16 signed 32-bit integer values.
    /// Rounding is equivalent to <see cref="MidpointRounding.ToEven"/>.
    /// </summary>
    /// <param name="vector">The value to convert.</param>
    /// <returns>The <see cref="Vector128{Int32}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<int> ConvertToInt32RoundToEven(Vector512<float> vector)
        => Avx512F.ConvertToVector512Int32(vector);

    /// <summary>
    /// Converts all values in <paramref name="vector"/> to signed 32-bit integers, rounding midpoint values away from zero.
    /// </summary>
    /// <param name="vector">The values to convert.</param>
    /// <returns>The converted integer values.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<int> ConvertToInt32RoundAwayFromZero(Vector512<float> vector)
    {
        // The x86 conversion truncates, so adding one half with each lane's sign implements round-to-nearest with midpoint values away from zero.
        Vector512<float> half = Vector512.Create(.5F) | (vector & Vector512.Create(-0F));
        return Avx512F.ConvertToVector512Int32WithTruncation(vector + half);
    }

    /// <summary>
    /// Performs a multiplication and a negated addition of the <see cref="Vector512{Single}"/>.
    /// </summary>
    /// <remarks>ret = va - (vm0 * vm1)</remarks>
    /// <param name="va">The vector to add to the negated intermediate result.</param>
    /// <param name="vm0">The first vector to multiply.</param>
    /// <param name="vm1">The second vector to multiply.</param>
    /// <returns>The <see cref="Vector512{T}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> MultiplyAddNegated(
        Vector512<float> va,
        Vector512<float> vm0,
        Vector512<float> vm1)
        => Avx512F.FusedMultiplyAddNegated(vm0, vm1, va);

    /// <summary>
    /// Multiply the signed 32-bit integers in the even lanes of <paramref name="left"/> and <paramref name="right"/>,
    /// and store the signed 64-bit products. The odd lanes are ignored.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed signed 32-bit integers to multiply.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed signed 32-bit integers to multiply.
    /// </param>
    /// <returns>
    /// A vector containing the 64-bit products of the even lanes.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<long> MultiplyWideningEven(Vector512<int> left, Vector512<int> right)
    {
        if (Avx512F.IsSupported)
        {
            return Avx512F.Multiply(left, right);
        }

        return Vector512.Create(
            Vector256_.MultiplyWideningEven(left.GetLower(), right.GetLower()),
            Vector256_.MultiplyWideningEven(left.GetUpper(), right.GetUpper()));
    }

    /// <summary>
    /// Reads sixteen 32-bit values from a table, one per lane, at the given element indices.
    /// </summary>
    /// <param name="table">The first element of the table.</param>
    /// <param name="indices">The element index of each lane.</param>
    /// <returns>The <see cref="Vector512{Int32}"/>.</returns>
    /// <remarks>
    /// The runtime exposes no 512-bit gather. Pin once for both 256-bit halves.
    /// The caller is responsible for keeping every index inside the table.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe Vector512<int> Gather(ref int table, Vector512<int> indices)
    {
        fixed (int* pointer = &table)
        {
            return Gather(pointer, indices);
        }
    }

    /// <summary>
    /// Shifts sixteen unsigned 32-bit lanes left by their corresponding lane counts, inserting zero bits.
    /// </summary>
    /// <param name="value">The sixteen unsigned words.</param>
    /// <param name="count">The per-lane shift counts. Each count must be from zero through 31.</param>
    /// <returns>The shifted unsigned words in the same lane order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<uint> ShiftLeftLogicalVariable(Vector512<uint> value, Vector512<uint> count)
    {
        if (Avx512F.IsSupported)
        {
            return Avx512F.ShiftLeftLogicalVariable(value, count);
        }

        return Vector512.Create(
            Vector256_.ShiftLeftLogicalVariable(value.GetLower(), count.GetLower()),
            Vector256_.ShiftLeftLogicalVariable(value.GetUpper(), count.GetUpper()));
    }

    /// <summary>
    /// Shifts eight unsigned 64-bit lanes left by their corresponding lane counts, inserting zero bits.
    /// </summary>
    /// <param name="value">The eight unsigned 64-bit words.</param>
    /// <param name="count">The per-lane shift counts. Each count must be from zero through 63.</param>
    /// <returns>The shifted unsigned 64-bit words in the same lane order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ulong> ShiftLeftLogicalVariable(Vector512<ulong> value, Vector512<ulong> count)
    {
        if (Avx512F.IsSupported)
        {
            return Avx512F.ShiftLeftLogicalVariable(value, count);
        }

        return Vector512.Create(
            Vector256_.ShiftLeftLogicalVariable(value.GetLower(), count.GetLower()),
            Vector256_.ShiftLeftLogicalVariable(value.GetUpper(), count.GetUpper()));
    }

    /// <summary>
    /// Reads 16 unaligned 32-bit words at byte offsets while the caller keeps the table pinned.
    /// </summary>
    /// <param name="table">The pinned or unmanaged byte storage.</param>
    /// <param name="byteOffsets">The start of each complete four-byte read.</param>
    /// <returns>The gathered words in lane order.</returns>
    /// <remarks>
    /// The caller must select a hardware-supported vector width before calling this helper.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe Vector512<int> Gather(byte* table, Vector512<int> byteOffsets)
    {
        // The runtime exposes gathers up to 256 bits. Both halves read the same pinned storage.
        Vector256<int> lower = Vector256_.Gather(table, byteOffsets.GetLower());
        Vector256<int> upper = Vector256_.Gather(table, byteOffsets.GetUpper());

        // The caller already selected 512-bit hardware support. Join both gathers directly in one register.
        return Avx512F.InsertVector256(lower.AsInt64().ToVector512Unsafe(), upper.AsInt64(), 1).AsInt32();
    }

    /// <summary>
    /// Reads sixteen table values while the caller keeps the table's address stable.
    /// </summary>
    /// <param name="table">The pinned or unmanaged table address.</param>
    /// <param name="indices">Element indices within the table, one per lane.</param>
    /// <returns>The selected 32-bit values in lane order.</returns>
    /// <remarks>
    /// Managed storage must remain pinned until this call returns. Both halves share that pin.
    /// The caller must select a hardware-supported vector width before calling this helper.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe Vector512<int> Gather(int* table, Vector512<int> indices)
    {
        Vector256<int> lower = Vector256_.Gather(table, indices.GetLower());
        Vector256<int> upper = Vector256_.Gather(table, indices.GetUpper());

        // The caller already selected 512-bit hardware support. Join both gathers directly in one register.
        return Avx512F.InsertVector256(lower.AsInt64().ToVector512Unsafe(), upper.AsInt64(), 1).AsInt32();
    }
}
