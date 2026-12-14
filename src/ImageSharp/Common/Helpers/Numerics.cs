// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp;

/// <summary>
/// Provides optimized static methods for trigonometric, logarithmic,
/// and other common mathematical functions.
/// </summary>
internal static class Numerics
{
    /// <summary>
    /// The <see cref="Avx.Blend(Vector256{float}, Vector256{float}, byte)"/> control that takes lanes 3 and 7 (the W lanes) from the second operand.
    /// All other lanes come from the first operand.
    /// </summary>
    public const int BlendAlphaControl = 0b_10_00_10_00;

    /// <summary>
    /// The shuffle control that copies element 3 (W) of each four-lane group into all four lanes of that group.
    /// </summary>
    private const int ShuffleAlphaControl = 0b_11_11_11_11;

    /// <summary>
    /// The largest byte value as a float: the divisor that <see cref="ByteReciprocalHigh"/> and <see cref="ByteReciprocalLow"/>
    /// replace in the vector <c>DivideByReciprocalParts</c> methods.
    /// </summary>
    public const float ByteMaximum = byte.MaxValue;

    /// <summary>
    /// The high part of 1 / 255: the double reciprocal rounded to float.
    /// </summary>
    /// <remarks>
    /// <c>FusedMultiplyAdd(x, ByteReciprocalHigh, x * ByteReciprocalLow)</c> gives the same float as <c>x / 255F</c> for each
    /// integer x from 0 to 255. A multiply by the high part alone can differ in the last bit.
    /// </remarks>
    public const float ByteReciprocalHigh = (float)(1D / ByteMaximum);

    /// <summary>
    /// The low part of 1 / 255: the double reciprocal minus <see cref="ByteReciprocalHigh"/>, rounded to float.
    /// </summary>
    public const float ByteReciprocalLow = (float)((1D / ByteMaximum) - ByteReciprocalHigh);

    /// <summary>
    /// The largest 16-bit unsigned value as a float: the divisor that <see cref="UInt16ReciprocalHigh"/> and
    /// <see cref="UInt16ReciprocalLow"/> replace in the vector <c>DivideByReciprocalParts</c> methods.
    /// </summary>
    public const float UInt16Maximum = ushort.MaxValue;

    /// <summary>
    /// The high part of 1 / 65535: the double reciprocal rounded to float.
    /// </summary>
    /// <remarks>
    /// <c>FusedMultiplyAdd(x, UInt16ReciprocalHigh, x * UInt16ReciprocalLow)</c> gives the same float as <c>x / 65535F</c> for
    /// each integer x from 0 to 65535. A multiply by the high part alone can differ in the last bit.
    /// </remarks>
    public const float UInt16ReciprocalHigh = (float)(1D / UInt16Maximum);

    /// <summary>
    /// The low part of 1 / 65535: the double reciprocal minus <see cref="UInt16ReciprocalHigh"/>, rounded to float.
    /// </summary>
    public const float UInt16ReciprocalLow = (float)((1D / UInt16Maximum) - UInt16ReciprocalHigh);

    // The Log2 and Exp2 coefficients have one owner. The scalar methods here and the Vector128_, Vector256_ and Vector512_
    // methods use the same constants. Thus each lane of a SIMD result is equal to the scalar result.

    /// <summary>
    /// The coefficient of m^3 in P(m), the numerator of the (3,2) rational approximation of log2(m) for m in [1, 2].
    /// </summary>
    /// <remarks>
    /// A near-minimax fit of the absolute error, with P(1) = 0, gives the coefficients of P(m) / Q(m).
    /// Q(m) is m^2 + <see cref="Log2Q1"/> * m + <see cref="Log2Q0"/>.
    /// </remarks>
    public const float Log2P3 = 1.122383997e-01F;

    /// <summary>
    /// The coefficient of m^2 in P(m), the numerator of the log2(m) approximation.
    /// </summary>
    public const float Log2P2 = 3.390680313e+00F;

    /// <summary>
    /// The coefficient of m in P(m), the numerator of the log2(m) approximation.
    /// </summary>
    public const float Log2P1 = -6.601077914e-01F;

    /// <summary>
    /// The constant term of P(m), the numerator of the log2(m) approximation.
    /// </summary>
    /// <remarks>
    /// The value is the negated binary32 sum of <see cref="Log2P3"/>, <see cref="Log2P2"/> and <see cref="Log2P1"/> in the
    /// Horner order. Thus P(1) is exactly zero, and the logarithm of one is exactly zero.
    /// </remarks>
    public const float Log2P0 = -2.842810869e+00F;

    /// <summary>
    /// The coefficient of m in Q(m), the denominator of the log2(m) approximation.
    /// </summary>
    public const float Log2Q1 = 2.821249723e+00F;

    /// <summary>
    /// The constant term of Q(m), the denominator of the log2(m) approximation.
    /// </summary>
    public const float Log2Q0 = 6.551014185e-01F;

    /// <summary>
    /// The coefficient a in N(f) = 1 + a * f + b * f^2. N(f) / N(-f) is a (2,2) rational approximation of 2^f for f in [-1/2, 1/2].
    /// </summary>
    /// <remarks>
    /// The ratio has the symmetry 2^-f = 1 / 2^f, and it gives exactly one at zero.
    /// A near-minimax fit of the relative error gives a and b.
    /// </remarks>
    public const float Exp2A = 3.465714157e-01F;

    /// <summary>
    /// The coefficient b in N(f) = 1 + a * f + b * f^2, the numerator of the 2^f approximation.
    /// </summary>
    public const float Exp2B = 3.993752971e-02F;

    /// <summary>
    /// The value -2 * <see cref="Exp2A"/>. N(-f) is N(f) - (2 * a * f), so one multiply-add gives the denominator from the numerator.
    /// </summary>
    public const float Exp2DenominatorSlope = -6.931428313e-01F;

    /// <summary>
    /// The binary32 value of 1 / ln(2). <see cref="Exp(float)"/> and the SIMD Exp helpers multiply by it to get the
    /// base-two exponent.
    /// </summary>
    public const float InverseLogTwo = 1.4426950408889634F;

    /// <summary>
    /// The value 1.5 * 2^23. For a magnitude less than 2^22, the addition of this value rounds a float to an integer with round
    /// to nearest even. The integer is in the low bits of the sum. The subtraction of this value gives the integer as a float.
    /// </summary>
    public const float Exp2RoundingBias = 12582912F;

    // The modified Bessel I0 coefficients have one owner (Abramowitz & Stegun 9.8.1 and 9.8.2).
    // The scalar methods here and the Vector128_, Vector256_ and Vector512_ methods use the same constants and Horner order,
    // so each SIMD lane equals the scalar result.

    /// <summary>
    /// The magnitude split between the small-argument polynomial (A&amp;S 9.8.1) and the asymptotic expansion (A&amp;S 9.8.2)
    /// for <see cref="BesselI0(float)"/>.
    /// </summary>
    public const float BesselI0Threshold = 3.75F;

    /// <summary>
    /// The reciprocal of <see cref="BesselI0Threshold"/>, used to map <c>|x| &lt;= 3.75</c> onto <c>[0, 1]</c>.
    /// </summary>
    public const float BesselI0InverseThreshold = 1F / BesselI0Threshold;

    /// <summary>
    /// Coefficient of <c>y^1</c> in Abramowitz &amp; Stegun 9.8.1 for <c>I0(x)</c> with <c>y = (x / 3.75)^2</c>.
    /// </summary>
    public const float BesselI0SmallC1 = 3.5156229F;

    /// <summary>
    /// Coefficient of <c>y^2</c> in Abramowitz &amp; Stegun 9.8.1 for <c>I0(x)</c>.
    /// </summary>
    public const float BesselI0SmallC2 = 3.0899424F;

    /// <summary>
    /// Coefficient of <c>y^3</c> in Abramowitz &amp; Stegun 9.8.1 for <c>I0(x)</c>.
    /// </summary>
    public const float BesselI0SmallC3 = 1.2067492F;

    /// <summary>
    /// Coefficient of <c>y^4</c> in Abramowitz &amp; Stegun 9.8.1 for <c>I0(x)</c>.
    /// </summary>
    public const float BesselI0SmallC4 = 0.2659732F;

    /// <summary>
    /// Coefficient of <c>y^5</c> in Abramowitz &amp; Stegun 9.8.1 for <c>I0(x)</c>.
    /// </summary>
    public const float BesselI0SmallC5 = 0.0360768F;

    /// <summary>
    /// Coefficient of <c>y^6</c> in Abramowitz &amp; Stegun 9.8.1 for <c>I0(x)</c>.
    /// </summary>
    public const float BesselI0SmallC6 = 0.0045813F;

    /// <summary>
    /// Constant term in Abramowitz &amp; Stegun 9.8.2 for <c>sqrt(|x|) * exp(-|x|) * I0(x)</c> with <c>z = 3.75 / |x|</c>.
    /// </summary>
    public const float BesselI0LargeC0 = 0.39894228F;

    /// <summary>
    /// Coefficient of <c>z^1</c> in Abramowitz &amp; Stegun 9.8.2 for <c>I0(x)</c>.
    /// </summary>
    public const float BesselI0LargeC1 = 0.01328592F;

    /// <summary>
    /// Coefficient of <c>z^2</c> in Abramowitz &amp; Stegun 9.8.2 for <c>I0(x)</c>.
    /// </summary>
    public const float BesselI0LargeC2 = 0.00225319F;

    /// <summary>
    /// Coefficient of <c>z^3</c> in Abramowitz &amp; Stegun 9.8.2 for <c>I0(x)</c>.
    /// </summary>
    public const float BesselI0LargeC3 = -0.00157565F;

    /// <summary>
    /// Coefficient of <c>z^4</c> in Abramowitz &amp; Stegun 9.8.2 for <c>I0(x)</c>.
    /// </summary>
    public const float BesselI0LargeC4 = 0.00916281F;

    /// <summary>
    /// Coefficient of <c>z^5</c> in Abramowitz &amp; Stegun 9.8.2 for <c>I0(x)</c>.
    /// </summary>
    public const float BesselI0LargeC5 = -0.02057706F;

    /// <summary>
    /// Coefficient of <c>z^6</c> in Abramowitz &amp; Stegun 9.8.2 for <c>I0(x)</c>.
    /// </summary>
    public const float BesselI0LargeC6 = 0.02635537F;

    /// <summary>
    /// Coefficient of <c>z^7</c> in Abramowitz &amp; Stegun 9.8.2 for <c>I0(x)</c>.
    /// </summary>
    public const float BesselI0LargeC7 = -0.01647633F;

    /// <summary>
    /// Coefficient of <c>z^8</c> in Abramowitz &amp; Stegun 9.8.2 for <c>I0(x)</c>.
    /// </summary>
    public const float BesselI0LargeC8 = 0.00392377F;

    /// <summary>
    /// Gets the reciprocal of a divisor in two float parts for the vector <c>DivideByReciprocalParts</c> methods.
    /// </summary>
    /// <remarks>
    /// The high part is the double reciprocal rounded to float. The low part is the rest of the double reciprocal, rounded to float.
    /// Their sum is the reciprocal with about 48 significant bits. <see cref="ByteReciprocalHigh"/> and
    /// <see cref="UInt16ReciprocalHigh"/> hold the same parts for 255 and 65535 as constants.
    /// </remarks>
    /// <param name="divisor">The divisor.</param>
    /// <param name="high">The high part of the reciprocal.</param>
    /// <param name="low">The low part of the reciprocal.</param>
    public static void GetReciprocalParts(float divisor, out float high, out float low)
    {
        double reciprocal = 1D / divisor;
        high = (float)reciprocal;
        low = (float)(reciprocal - high);
    }

    /// <summary>
    /// Gets the reciprocal of a divisor in two double parts for the <c>DivideByReciprocalParts</c> methods.
    /// </summary>
    /// <remarks>
    /// The high part is <c>1 / divisor</c>. The low part is the residual <c>(1 - high * divisor) / divisor</c>,
    /// computed with a single-rounding FMA so their sum represents the reciprocal to about 106 significant bits.
    /// </remarks>
    /// <param name="divisor">The nonzero finite divisor.</param>
    /// <param name="high">The high part of the reciprocal.</param>
    /// <param name="low">The low part of the reciprocal.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void GetReciprocalParts(double divisor, out double high, out double low)
    {
        high = 1D / divisor;
        low = Math.FusedMultiplyAdd(-high, divisor, 1D) / divisor;
    }

    /// <summary>
    /// Divides a double value by a constant divisor using two parts of its reciprocal.
    /// </summary>
    /// <remarks>
    /// With hardware FMA, the multiply and FMA cost less than a division. Without hardware FMA,
    /// <see cref="Math.FusedMultiplyAdd"/> falls back to software, so this method divides directly.
    /// </remarks>
    /// <param name="value">The value to divide.</param>
    /// <param name="divisor">The divisor.</param>
    /// <param name="high">The high part of the reciprocal of the divisor.</param>
    /// <param name="low">The low part of the reciprocal of the divisor.</param>
    /// <returns>The value divided by the divisor.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double DivideByReciprocalParts(double value, double divisor, double high, double low)
    {
        if (Fma.IsSupported || AdvSimd.Arm64.IsSupported)
        {
            return Math.FusedMultiplyAdd(value, high, value * low);
        }

        return value / divisor;
    }

    /// <summary>
    /// Determine the Greatest CommonDivisor (GCD) of two numbers.
    /// </summary>
    /// <param name="a">The first value.</param>
    /// <param name="b">The second value.</param>
    /// <returns>The greatest common divisor, or zero when both values are zero.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GreatestCommonDivisor(int a, int b)
    {
        while (b != 0)
        {
            int temp = b;
            b = a % b;
            a = temp;
        }

        return a;
    }

    /// <summary>
    /// Gets the greatest common divisor of two nonnegative 64-bit values.
    /// </summary>
    /// <param name="a">The first value.</param>
    /// <param name="b">The second value.</param>
    /// <returns>The greatest common divisor, or zero when both values are zero.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GreatestCommonDivisor(ulong a, ulong b)
    {
        // Euclid's remainder step preserves common divisors without a multiplication that can overflow.
        while (b != 0)
        {
            ulong remainder = a % b;
            a = b;
            b = remainder;
        }

        return a;
    }

    /// <summary>
    /// Determine the Least Common Multiple (LCM) of two numbers.
    /// See https://en.wikipedia.org/wiki/Least_common_multiple#Reduction_by_the_greatest_common_divisor.
    /// </summary>
    /// <param name="a">The first value.</param>
    /// <param name="b">The second value.</param>
    /// <returns>The least common multiple of the two values.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int LeastCommonMultiple(int a, int b)
        => a / GreatestCommonDivisor(a, b) * b;

    /// <summary>
    /// Calculates <paramref name="x"/> % 2
    /// </summary>
    /// <param name="x">The value to divide.</param>
    /// <returns>The non-negative remainder, in the range 0 to 1.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Modulo2(int x) => x & 1;

    /// <summary>
    /// Calculates <paramref name="x"/> % 4
    /// </summary>
    /// <param name="x">The value to divide.</param>
    /// <returns>The non-negative remainder, in the range 0 to 3.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Modulo4(int x) => x & 3;

    /// <summary>
    /// Clamps a value to the range 0 to 255.
    /// </summary>
    /// <remarks>
    /// A value in range passes the unsigned compare. A negative value has its high bits set, so its complement shifted down by 24 is 0. A value above 255
    /// and less than 2^24 has its high 8 bits clear, so the same shift gives 255. The callers clamp sums and differences of a few bytes, which are in
    /// that range.
    /// </remarks>
    /// <param name="value">The value.</param>
    /// <returns>The clamped value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte ClampToByte(int value) => (uint)value < 256 ? (byte)value : (byte)(~(uint)value >> 24);

    /// <summary>
    /// Calculates <paramref name="x"/> % 4
    /// </summary>
    /// <param name="x">The value to divide.</param>
    /// <returns>The non-negative remainder, in the range 0 to 3.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static nint Modulo4(nint x) => x & 3;

    /// <summary>
    /// Calculates <paramref name="x"/> % 4
    /// </summary>
    /// <param name="x">The value to divide.</param>
    /// <returns>The remainder, in the range 0 to 3.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static nuint Modulo4(nuint x) => x & 3;

    /// <summary>
    /// Calculates <paramref name="x"/> % 8
    /// </summary>
    /// <param name="x">The value to divide.</param>
    /// <returns>The non-negative remainder, in the range 0 to 7.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Modulo8(int x) => x & 7;

    /// <summary>
    /// Calculates <paramref name="x"/> % 8
    /// </summary>
    /// <param name="x">The value to divide.</param>
    /// <returns>The non-negative remainder, in the range 0 to 7.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static nint Modulo8(nint x) => x & 7;

    /// <summary>
    /// Calculates <paramref name="x"/> % 64
    /// </summary>
    /// <param name="x">The value to divide.</param>
    /// <returns>The non-negative remainder, in the range 0 to 63.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Modulo64(int x) => x & 63;

    /// <summary>
    /// Calculates <paramref name="x"/> % 64
    /// </summary>
    /// <param name="x">The value to divide.</param>
    /// <returns>The non-negative remainder, in the range 0 to 63.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static nint Modulo64(nint x) => x & 63;

    /// <summary>
    /// Calculates <paramref name="x"/> % 256
    /// </summary>
    /// <param name="x">The value to divide.</param>
    /// <returns>The non-negative remainder, in the range 0 to 255.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Modulo256(int x) => x & 255;

    /// <summary>
    /// Calculates <paramref name="x"/> % 256
    /// </summary>
    /// <param name="x">The value to divide.</param>
    /// <returns>The non-negative remainder, in the range 0 to 255.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static nint Modulo256(nint x) => x & 255;

    /// <summary>
    /// Fast (x mod m) calculator, with the restriction that
    /// <paramref name="m"/> should be power of 2.
    /// </summary>
    /// <param name="x">The value to divide.</param>
    /// <param name="m">The divisor. The value must be a positive power of 2.</param>
    /// <returns>The non-negative remainder, in the range 0 to <paramref name="m"/> - 1.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ModuloP2(int x, int m) => x & (m - 1);

    /// <summary>
    /// Calculates the non-negative remainder of <paramref name="x"/> divided by positive <paramref name="m"/>.
    /// </summary>
    /// <param name="x">The value to divide.</param>
    /// <param name="m">The positive divisor.</param>
    /// <returns>The non-negative remainder, in the range 0 to <paramref name="m"/> - 1.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Modulo(int x, int m)
    {
        int remainder = x % m;
        return remainder < 0 ? remainder + m : remainder;
    }

    /// <summary>
    /// Returns the absolute value of a 32-bit signed integer.
    /// Uses bit shifting to speed up the operation compared to <see cref="Math"/>.
    /// </summary>
    /// <param name="x">The number.</param>
    /// <returns>
    /// The absolute value. The value of <see cref="int.MinValue"/> is <see cref="int.MinValue"/>, because the negation wraps.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Abs(int x)
    {
        int y = x >> 31;
        return (x ^ y) - y;
    }

    /// <summary>
    /// Returns a specified number raised to the power of 2
    /// </summary>
    /// <param name="x">A single-precision floating-point number</param>
    /// <returns>The number <paramref name="x" /> raised to the power of 2.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Pow2(float x) => x * x;

    /// <summary>
    /// Returns a specified number raised to the power of 3
    /// </summary>
    /// <param name="x">A single-precision floating-point number</param>
    /// <returns>The number <paramref name="x" /> raised to the power of 3.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Pow3(float x) => x * x * x;

    /// <summary>
    /// Approximates the base-two logarithm.
    /// </summary>
    /// <remarks>
    /// A (3,2) rational approximation in the mantissa gives the result. A sampled measurement gave a maximum absolute error of
    /// 1.3e-6 for inputs from 1e-6 to 1e6.
    /// <para>
    /// The result is equal to each lane of <see cref="Vector128_.Log2(Vector128{float})"/>,
    /// <see cref="Vector256_.Log2(Vector256{float})"/> and <see cref="Vector512_.Log2(Vector512{float})"/>.
    /// The logarithm of one is exactly zero.
    /// </para>
    /// </remarks>
    /// <param name="value">A positive, normal and finite value.</param>
    /// <returns>The approximate base-two logarithm.</returns>
    public static float Log2(float value)
    {
        // The binary32 exponent field is in bits 23 to 30, with a bias of 127. The mantissa field is in bits 0 to 22.
        // The exponent field of one replaces the exponent field. Then the mantissa is in [1, 2).
        int bits = BitConverter.SingleToInt32Bits(value);
        float exponent = (bits >> 23) - 127;
        float mantissa = BitConverter.Int32BitsToSingle((bits & 0x007FFFFF) | 0x3F800000);

        // log2(value) = exponent + log2(mantissa).
        return Log2Mantissa(mantissa) + exponent;
    }

    /// <summary>
    /// Approximates log2(mantissa) for the <see cref="Log2(float)"/> and <see cref="Pow(float, float)"/> paths.
    /// </summary>
    /// <param name="mantissa">The mantissa in [1, 2).</param>
    /// <returns>The approximate logarithm. One gives exactly zero.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Log2Mantissa(float mantissa)
    {
        // P(m) / Q(m) is the (3,2) rational approximation of log2(m) that Log2P3 describes. Horner's scheme starts from the
        // highest coefficient. The SIMD helpers use the same operations in the same order.
        float numerator = float.MultiplyAddEstimate(Log2P3, mantissa, Log2P2);
        numerator = float.MultiplyAddEstimate(numerator, mantissa, Log2P1);
        numerator = float.MultiplyAddEstimate(numerator, mantissa, Log2P0);
        float denominator = float.MultiplyAddEstimate(mantissa + Log2Q1, mantissa, Log2Q0);
        return numerator / denominator;
    }

    /// <summary>
    /// Approximates two raised to the value.
    /// </summary>
    /// <remarks>
    /// A (2,2) rational approximation in the fraction gives the result. A sampled measurement gave a maximum relative
    /// error of 5.3e-7 for inputs from -20 to 20.
    /// <para>
    /// Inputs less than -126 give subnormal results. Inputs of -150 or less give zero. Inputs of 128 or more give infinity.
    /// NaN gives NaN. Integer inputs give exact powers of two, because the fraction is zero and the approximation gives
    /// exactly one at zero. The result is equal to each lane of
    /// <see cref="Vector128_.Exp2(Vector128{float})"/>, <see cref="Vector256_.Exp2(Vector256{float})"/> and
    /// <see cref="Vector512_.Exp2(Vector512{float})"/>.
    /// </para>
    /// </remarks>
    /// <param name="value">The binary exponent.</param>
    /// <returns>The approximate power of two.</returns>
    public static float Exp2(float value)
    {
        if (float.IsNaN(value))
        {
            return value;
        }

        // Inputs less than -151 give zero and inputs more than 129 give infinity. Thus the limits do not change a result.
        // Build small outputs at 2^32 times their magnitude and large outputs at 2^-8 times their magnitude.
        // Then each integer is from -125 to 125, and an addition to the exponent field gives a normal result.
        float exponent = Math.Clamp(value, -151F, 129F);
        bool low = exponent < -125F;
        bool high = exponent > 125F;
        exponent += (low ? 32F : 0F) - (high ? 8F : 0F);

        // Exp2RoundingBias splits the exponent into an integer and a fraction in [-1/2, 1/2].
        float sum = exponent + Exp2RoundingBias;
        float fraction = exponent - (sum - Exp2RoundingBias);

        // N(f) / N(-f) is the (2,2) rational approximation of 2^f that Exp2A describes. The SIMD helpers use the same operations
        // in the same order.
        float numerator = float.MultiplyAddEstimate(Exp2B, fraction, Exp2A);
        numerator = float.MultiplyAddEstimate(numerator, fraction, 1F);
        float denominator = float.MultiplyAddEstimate(Exp2DenominatorSlope, fraction, numerator);

        // The bits of the sum are the bits of Exp2RoundingBias plus the integer. A left shift by 23 moves the integer to the
        // exponent field and removes the bits of Exp2RoundingBias. The integer addition then multiplies 2^fraction by 2^integer.
        int bits = BitConverter.SingleToInt32Bits(numerator / denominator) + (BitConverter.SingleToInt32Bits(sum) << 23);
        float result = BitConverter.Int32BitsToSingle(bits);

        // Scale the built outputs back. The multiplication by 2^-32 rounds a subnormal result one time.
        // The multiplication by 2^8 gives infinity when the result is too large.
        result *= low ? 1F / 4294967296F : 1F;
        return result * (high ? 256F : 1F);
    }

    /// <summary>
    /// Approximates the natural exponential with the <see cref="Exp2(float)"/> approximation.
    /// </summary>
    /// <remarks>
    /// The result is equal to each lane of <see cref="Vector128_.Exp(Vector128{float})"/>,
    /// <see cref="Vector256_.Exp(Vector256{float})"/> and <see cref="Vector512_.Exp(Vector512{float})"/>.
    /// </remarks>
    /// <param name="value">The natural logarithm of the output.</param>
    /// <returns>The approximate exponential.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Exp(float value)
    {
        // e^x = 2^(x / ln(2)). The SIMD helpers use the same binary32 multiplier.
        return Exp2(value * InverseLogTwo);
    }

    /// <summary>
    /// Approximates the natural logarithm with the <see cref="Log2(float)"/> approximation.
    /// </summary>
    /// <param name="value">A positive, normal and finite value.</param>
    /// <returns>The approximate natural logarithm.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Log(float value)
    {
        // ln(x) = log2(x) * ln(2).
        const float logTwo = 0.6931471805599453F;
        return Log2(value) * logTwo;
    }

    /// <summary>
    /// Approximates the base-ten logarithm with the <see cref="Log2(float)"/> approximation.
    /// </summary>
    /// <param name="value">A positive, normal and finite value.</param>
    /// <returns>The approximate base-ten logarithm.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Log10(float value)
    {
        // log10(x) = log2(x) * log10(2).
        const float logTenOfTwo = 0.3010299956639812F;
        return Log2(value) * logTenOfTwo;
    }

    /// <summary>
    /// Approximates the cube root of a signed value with the <see cref="Pow(float, float)"/> approximation and one
    /// Newton step.
    /// </summary>
    /// <remarks>
    /// With fused multiply-add, a sampled measurement gave a maximum error of 0.73 units in the last place for inputs
    /// from 1e-30 to 1e30.
    /// </remarks>
    /// <param name="value">The value. Zero, infinity and NaN keep their value.</param>
    /// <returns>The approximate cube root, with the sign of <paramref name="value"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Cbrt(float value)
    {
        // The cube root is an odd function. Pow accepts only nonnegative bases, so it gets the magnitude.
        float magnitude = MathF.Abs(value);
        float root = Pow(magnitude, 1F / 3F);

        // Pow gives an error of several units in the last place, because the exponent 1/3 multiplies the Log2 error.
        // A sampled measurement gave up to 47 units for inputs from 1e-30 to 1e30. Some callers cube the root again, for
        // example XybTransform for the XYB biases. Cubing makes the error three times larger.
        // Thus one Newton step for r^3 - x refines the root: r' = r - (r^3 - x) / (3 * r^2).
        // The fused multiply-add keeps the residual r^3 - x accurate, because r^3 and x are almost equal.
        // Zero, infinity and NaN roots are exact or have no residual, so they skip the step. Finite nonzero roots are
        // always normal, because the smallest subnormal input has a root near 1e-15.
        if (float.IsNormal(root))
        {
            float square = root * root;
            float residual = MathF.FusedMultiplyAdd(square, root, -magnitude);
            root -= residual / (3F * square);
        }

        return MathF.CopySign(root, value);
    }

    /// <summary>
    /// Raises a nonnegative value to a nonzero exponent with the <see cref="Log2(float)"/> and <see cref="Exp2(float)"/>
    /// approximations.
    /// </summary>
    /// <remarks>
    /// The result is equal to each lane of <see cref="Vector128_.Pow(Vector128{float}, float)"/>,
    /// <see cref="Vector256_.Pow(Vector256{float}, float)"/> and <see cref="Vector512_.Pow(Vector512{float}, float)"/>.
    /// Thus a scalar remainder gives the same result as a SIMD block. One gives exactly one.
    /// Infinite and NaN exponents give the IEEE results.
    /// </remarks>
    /// <param name="value">The nonnegative base.</param>
    /// <param name="exponent">The nonzero exponent.</param>
    /// <returns>The approximate power. The result can be zero, infinity or NaN.</returns>
    public static float Pow(float value, float exponent)
    {
        if (!float.IsFinite(exponent))
        {
            // An infinite power depends only on whether the base is below, equal to or above one. Thus no logarithm is
            // necessary, and the Log2 error cannot move a base near one to the wrong side of one. One gives one for all
            // exponents, NaN included. A NaN exponent gives NaN for all other bases, and a NaN base stays NaN.
            // A negative infinite exponent reverses zero and infinity.
            if (value == 1F || float.IsNaN(exponent))
            {
                return value == 1F ? 1F : exponent;
            }

            if (float.IsNaN(value))
            {
                return value;
            }

            return (value < 1F) == (exponent < 0F) ? float.PositiveInfinity : 0F;
        }

        const float subnormalScale = 1 << 24;

        // Zero gives the same result as the SIMD helpers for both zero signs: zero, or infinity for a negative exponent.
        if (value == 0F)
        {
            return exponent < 0F ? float.PositiveInfinity : 0F;
        }

        if (float.IsPositiveInfinity(value))
        {
            return exponent < 0F ? 0F : value;
        }

        if (float.IsNaN(value))
        {
            return value;
        }

        // Normalize subnormal bases before the logarithm. The exponent bias of a subnormal base also removes the scale
        // exponent 24. Thus the logarithm adds the mantissa logarithm and the exponent with one rounding, as vgetexpps and
        // vgetmantps in the AVX-512 SIMD logarithm do. For a normal base, the logarithm is equal to Log2.
        bool small = BitConverter.SingleToUInt32Bits(value) < 0x00800000;
        int bits = BitConverter.SingleToInt32Bits(small ? value * subnormalScale : value);
        float mantissa = BitConverter.Int32BitsToSingle((bits & 0x007FFFFF) | 0x3F800000);
        float logarithm = Log2Mantissa(mantissa) + ((bits >> 23) - (small ? 151 : 127));
        return Exp2(logarithm * exponent);
    }

    /// <summary>
    /// Returns a specified number raised to the power of 3
    /// </summary>
    /// <param name="x">A double-precision floating-point number</param>
    /// <returns>The number <paramref name="x" /> raised to the power of 3.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Pow3(double x) => x * x * x;

    /// <summary>
    /// Approximates the natural logarithm of one plus a finite nonnegative value with the <see cref="Log(float)"/> approximation.
    /// </summary>
    /// <param name="value">The value to add to one.</param>
    /// <returns>The approximate natural logarithm of one plus <paramref name="value"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Log1P(float value)
    {
        // The addition of one can remove low bits of the value. Thus the result adds their first-order contribution to the
        // logarithm. Then a small positive value does not become zero when the sum rounds to one. The logarithm of one is
        // exactly zero.
        float sum = 1F + value;
        return Log(sum) + ((value - (sum - 1F)) / sum);
    }

    /// <summary>
    /// Approximates the natural logarithm of one plus a finite nonnegative value with the <see cref="Log(float)"/> approximation.
    /// </summary>
    /// <param name="value">The value to add to one.</param>
    /// <returns>The approximate natural logarithm of one plus <paramref name="value"/>.</returns>
    public static double Log1P(double value)
    {
        // The addition of one can remove low bits of the value. Thus the result adds their first-order contribution to the
        // logarithm. Then a small positive value does not become zero when the sum rounds to one. The logarithm of one is
        // exactly zero.
        double sum = 1.0 + value;
        return Log((float)sum) + ((value - (sum - 1.0)) / sum);
    }

    /// <summary>
    /// Implementation of 1D Gaussian G(x) function
    /// </summary>
    /// <param name="x">The x provided to G(x).</param>
    /// <param name="sigma">The spread of the blur.</param>
    /// <returns>The Gaussian G(x)</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Gaussian(float x, float sigma)
    {
        const float numerator = 1.0f;
        float denominator = MathF.Sqrt(2 * MathF.PI) * sigma;

        float exponentNumerator = -x * x;
        float exponentDenominator = 2 * Pow2(sigma);

        float left = numerator / denominator;
        float right = Exp(exponentNumerator / exponentDenominator);

        return left * right;
    }

    /// <summary>
    /// Returns the result of a normalized sine cardinal function for the given value.
    /// SinC(x) = sin(pi*x)/(pi*x).
    /// </summary>
    /// <param name="f">A single-precision floating-point number to calculate the result for.</param>
    /// <returns>
    /// The sine cardinal of <paramref name="f" />.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float SinC(float f)
    {
        if (MathF.Abs(f) > Constants.Epsilon)
        {
            f *= MathF.PI;
            float result = MathF.Sin(f) / f;
            return MathF.Abs(result) < Constants.Epsilon ? 0F : result;
        }

        return 1F;
    }

    /// <summary>
    /// Approximates the zeroth-order modified Bessel function of the first kind, <c>I0(x)</c>.
    /// </summary>
    /// <remarks>
    /// Uses Abramowitz &amp; Stegun 9.8.1 for <c>|x| &lt;= 3.75</c> and 9.8.2 for <c>|x| &gt; 3.75</c>.
    /// Magnitudes above <c>~88.72</c> overflow <see cref="Exp(float)"/> to <see cref="float.PositiveInfinity"/>.
    /// The result matches each lane of <see cref="Vector128_.BesselI0(Vector128{float})"/>,
    /// <see cref="Vector256_.BesselI0(Vector256{float})"/>, and <see cref="Vector512_.BesselI0(Vector512{float})"/>.
    /// </remarks>
    /// <param name="value">The input value.</param>
    /// <returns>The approximate value of <c>I0(value)</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float BesselI0(float value)
    {
        float ax = MathF.Abs(value);
        if (ax <= BesselI0Threshold)
        {
            // Abramowitz & Stegun 9.8.1 with y = (|x| / 3.75)^2; exact 1 at zero.
            float scaled = ax * BesselI0InverseThreshold;
            float y = scaled * scaled;
            float small = float.MultiplyAddEstimate(BesselI0SmallC6, y, BesselI0SmallC5);
            small = float.MultiplyAddEstimate(small, y, BesselI0SmallC4);
            small = float.MultiplyAddEstimate(small, y, BesselI0SmallC3);
            small = float.MultiplyAddEstimate(small, y, BesselI0SmallC2);
            small = float.MultiplyAddEstimate(small, y, BesselI0SmallC1);
            return float.MultiplyAddEstimate(small, y, 1F);
        }

        if (float.IsPositiveInfinity(ax))
        {
            return float.PositiveInfinity;
        }

        // Abramowitz & Stegun 9.8.2 with z = 3.75 / |x|.
        float z = BesselI0Threshold / ax;
        float poly = float.MultiplyAddEstimate(BesselI0LargeC8, z, BesselI0LargeC7);
        poly = float.MultiplyAddEstimate(poly, z, BesselI0LargeC6);
        poly = float.MultiplyAddEstimate(poly, z, BesselI0LargeC5);
        poly = float.MultiplyAddEstimate(poly, z, BesselI0LargeC4);
        poly = float.MultiplyAddEstimate(poly, z, BesselI0LargeC3);
        poly = float.MultiplyAddEstimate(poly, z, BesselI0LargeC2);
        poly = float.MultiplyAddEstimate(poly, z, BesselI0LargeC1);
        poly = float.MultiplyAddEstimate(poly, z, BesselI0LargeC0);
        return Exp(ax) * (poly / MathF.Sqrt(ax));
    }

    /// <summary>
    /// Clamps the associated RGB lanes of one RGBA vector to [0, alpha] while preserving the alpha lane.
    /// </summary>
    /// <param name="source">The associated vector to clamp.</param>
    /// <returns>The clamped vector. NaN RGB maps to zero.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> ClampRgbToAlpha(Vector128<float> source)
    {
        Vector128<float> alpha = Vector128_.ShuffleNative(source, ShuffleAlphaControl);

        // The clamp also bounds W by itself, so select the original W lane to preserve alpha bit-for-bit.
        Vector128<float> clamped = ColorNumerics.ClampToFinite(source, Vector128<float>.Zero, alpha);
        return Vector128.ConditionalSelect(Vector128.Create(0, 0, 0, -1).AsSingle(), source, clamped);
    }

    /// <summary>
    /// Clamps the associated RGB lanes of two RGBA vectors to [0, alpha] while preserving the alpha lanes.
    /// </summary>
    /// <param name="source">Two associated RGBA vectors.</param>
    /// <returns>The clamped vectors. NaN RGB maps to zero.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> ClampRgbToAlpha(Vector256<float> source)
    {
        // The shuffle replicates W inside each 128-bit lane, so each pixel uses its own alpha.
        Vector256<float> alpha = Vector256_.ShuffleNative(source, ShuffleAlphaControl);
        Vector256<float> alphaMask = Vector256.Create(0, 0, 0, -1, 0, 0, 0, -1).AsSingle();

        // The clamp also bounds W by itself, so select the original W lanes to preserve alpha bit-for-bit.
        Vector256<float> clamped = ColorNumerics.ClampToFinite(source, Vector256<float>.Zero, alpha);
        return Vector256.ConditionalSelect(alphaMask, source, clamped);
    }

    /// <summary>
    /// Clamps the associated RGB lanes of four RGBA vectors to [0, alpha] while preserving the alpha lanes.
    /// </summary>
    /// <param name="source">Four associated RGBA vectors.</param>
    /// <returns>The clamped vectors. NaN RGB maps to zero.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> ClampRgbToAlpha(Vector512<float> source)
    {
        // The shuffle replicates W inside each 128-bit lane, so each pixel uses its own alpha.
        Vector512<float> alpha = Vector512_.ShuffleNative(source, ShuffleAlphaControl);
        Vector512<float> alphaMask = Vector512.Create(0, 0, 0, -1, 0, 0, 0, -1, 0, 0, 0, -1, 0, 0, 0, -1).AsSingle();

        // The clamp also bounds W by itself, so select the original W lanes to preserve alpha bit-for-bit.
        Vector512<float> clamped = ColorNumerics.ClampToFinite(source, Vector512<float>.Zero, alpha);
        return Vector512.ConditionalSelect(alphaMask, source, clamped);
    }

    /// <summary>
    /// Clamps the associated RGB lanes of each RGBA vector to [0, alpha] while preserving the alpha lane.
    /// </summary>
    /// <param name="vectors">The associated vectors to clamp.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ClampRgbToAlpha(Span<Vector4> vectors)
    {
        if (Vector512.IsHardwareAccelerated)
        {
            int vectorsPerVector = Vector512<float>.Count / Vector128<float>.Count;
            ref Vector512<float> vectorsBase = ref Unsafe.As<Vector4, Vector512<float>>(ref MemoryMarshal.GetReference(vectors));
            ref Vector512<float> vectorsEnd = ref Unsafe.Add(ref vectorsBase, (uint)(vectors.Length / vectorsPerVector));

            while (Unsafe.IsAddressLessThan(ref vectorsBase, ref vectorsEnd))
            {
                vectorsBase = ClampRgbToAlpha(vectorsBase);
                vectorsBase = ref Unsafe.Add(ref vectorsBase, 1U);
            }

            vectors = vectors[(vectors.Length - (vectors.Length % vectorsPerVector))..];
        }

        if (Vector256.IsHardwareAccelerated)
        {
            int vectorsPerVector = Vector256<float>.Count / Vector128<float>.Count;
            ref Vector256<float> vectorsBase = ref Unsafe.As<Vector4, Vector256<float>>(ref MemoryMarshal.GetReference(vectors));
            ref Vector256<float> vectorsEnd = ref Unsafe.Add(ref vectorsBase, (uint)(vectors.Length / vectorsPerVector));

            while (Unsafe.IsAddressLessThan(ref vectorsBase, ref vectorsEnd))
            {
                vectorsBase = ClampRgbToAlpha(vectorsBase);
                vectorsBase = ref Unsafe.Add(ref vectorsBase, 1U);
            }

            vectors = vectors[(vectors.Length - (vectors.Length % vectorsPerVector))..];
        }

        // The 128-bit form holds one vector. It serves the final vectors and the path without hardware acceleration,
        // so each vector uses the same arithmetic at every width.
        ref Vector128<float> remainderBase = ref Unsafe.As<Vector4, Vector128<float>>(ref MemoryMarshal.GetReference(vectors));
        ref Vector128<float> remainderEnd = ref Unsafe.Add(ref remainderBase, (uint)vectors.Length);

        while (Unsafe.IsAddressLessThan(ref remainderBase, ref remainderEnd))
        {
            remainderBase = ClampRgbToAlpha(remainderBase);
            remainderBase = ref Unsafe.Add(ref remainderBase, 1U);
        }
    }

    /// <summary>
    /// Premultiplies the X, Y, and Z components of one RGBA vector by its W component while preserving W.
    /// </summary>
    /// <param name="source">One RGBA vector.</param>
    /// <returns>The associated vector.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Premultiply(Vector128<float> source)
    {
        Vector128<float> alpha = Vector128_.ShuffleNative(source, ShuffleAlphaControl);

        // Multiplication also squares W, so select the original W lane to preserve alpha bit-for-bit.
        return Vector128.ConditionalSelect(Vector128.Create(0, 0, 0, -1).AsSingle(), source, source * alpha);
    }

    /// <summary>
    /// Premultiplies the X, Y, and Z components of two RGBA vectors by their W components while preserving W.
    /// </summary>
    /// <param name="source">Two RGBA vectors.</param>
    /// <returns>The associated vectors.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Premultiply(Vector256<float> source)
    {
        // The shuffle replicates W inside each 128-bit lane, so each pixel uses its own alpha.
        Vector256<float> alpha = Vector256_.ShuffleNative(source, ShuffleAlphaControl);
        Vector256<float> alphaMask = Vector256.Create(0, 0, 0, -1, 0, 0, 0, -1).AsSingle();

        // Multiplication also squares W, so select the original W lanes to preserve alpha bit-for-bit.
        return Vector256.ConditionalSelect(alphaMask, source, source * alpha);
    }

    /// <summary>
    /// Premultiplies the X, Y, and Z components of four RGBA vectors by their W components while preserving W.
    /// </summary>
    /// <param name="source">Four RGBA vectors.</param>
    /// <returns>The associated vectors.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Premultiply(Vector512<float> source)
    {
        // The shuffle replicates W inside each 128-bit lane, so each pixel uses its own alpha.
        Vector512<float> alpha = Vector512_.ShuffleNative(source, ShuffleAlphaControl);
        Vector512<float> alphaMask = Vector512.Create(0, 0, 0, -1, 0, 0, 0, -1, 0, 0, 0, -1, 0, 0, 0, -1).AsSingle();

        // Multiplication also squares W, so select the original W lanes to preserve alpha bit-for-bit.
        return Vector512.ConditionalSelect(alphaMask, source, source * alpha);
    }

    /// <summary>
    /// Premultiplies the X, Y, and Z components of each vector by its W component while preserving W.
    /// </summary>
    /// <param name="vectors">The vectors to premultiply.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Premultiply(Span<Vector4> vectors)
    {
        if (Vector512.IsHardwareAccelerated)
        {
            int vectorsPerVector = Vector512<float>.Count / Vector128<float>.Count;
            ref Vector512<float> vectorsBase = ref Unsafe.As<Vector4, Vector512<float>>(ref MemoryMarshal.GetReference(vectors));
            ref Vector512<float> vectorsEnd = ref Unsafe.Add(ref vectorsBase, (uint)(vectors.Length / vectorsPerVector));

            while (Unsafe.IsAddressLessThan(ref vectorsBase, ref vectorsEnd))
            {
                vectorsBase = Premultiply(vectorsBase);
                vectorsBase = ref Unsafe.Add(ref vectorsBase, 1U);
            }

            vectors = vectors[(vectors.Length - (vectors.Length % vectorsPerVector))..];
        }

        if (Vector256.IsHardwareAccelerated)
        {
            int vectorsPerVector = Vector256<float>.Count / Vector128<float>.Count;
            ref Vector256<float> vectorsBase = ref Unsafe.As<Vector4, Vector256<float>>(ref MemoryMarshal.GetReference(vectors));
            ref Vector256<float> vectorsEnd = ref Unsafe.Add(ref vectorsBase, (uint)(vectors.Length / vectorsPerVector));

            while (Unsafe.IsAddressLessThan(ref vectorsBase, ref vectorsEnd))
            {
                vectorsBase = Premultiply(vectorsBase);
                vectorsBase = ref Unsafe.Add(ref vectorsBase, 1U);
            }

            vectors = vectors[(vectors.Length - (vectors.Length % vectorsPerVector))..];
        }

        // The 128-bit form holds one vector. It serves the final vectors and the path without hardware acceleration,
        // so each vector uses the same arithmetic at every width.
        ref Vector128<float> remainderBase = ref Unsafe.As<Vector4, Vector128<float>>(ref MemoryMarshal.GetReference(vectors));
        ref Vector128<float> remainderEnd = ref Unsafe.Add(ref remainderBase, (uint)vectors.Length);

        while (Unsafe.IsAddressLessThan(ref remainderBase, ref remainderEnd))
        {
            remainderBase = Premultiply(remainderBase);
            remainderBase = ref Unsafe.Add(ref remainderBase, 1U);
        }
    }

    /// <summary>
    /// Unpremultiplies the X, Y, and Z components of each vector by its W component while preserving W.
    /// Vectors with zero W retain their RGB components because no unassociated value can be recovered.
    /// </summary>
    /// <param name="vectors">The vectors to unpremultiply.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void UnPremultiply(Span<Vector4> vectors)
    {
        if (Vector512.IsHardwareAccelerated)
        {
            int vectorsPerVector = Vector512<float>.Count / Vector128<float>.Count;
            ref Vector512<float> vectorsBase = ref Unsafe.As<Vector4, Vector512<float>>(ref MemoryMarshal.GetReference(vectors));
            ref Vector512<float> vectorsEnd = ref Unsafe.Add(ref vectorsBase, (uint)(vectors.Length / vectorsPerVector));

            while (Unsafe.IsAddressLessThan(ref vectorsBase, ref vectorsEnd))
            {
                vectorsBase = UnPremultiply(vectorsBase);
                vectorsBase = ref Unsafe.Add(ref vectorsBase, 1U);
            }

            vectors = vectors[(vectors.Length - (vectors.Length % vectorsPerVector))..];
        }

        if (Vector256.IsHardwareAccelerated)
        {
            int vectorsPerVector = Vector256<float>.Count / Vector128<float>.Count;
            ref Vector256<float> vectorsBase = ref Unsafe.As<Vector4, Vector256<float>>(ref MemoryMarshal.GetReference(vectors));
            ref Vector256<float> vectorsEnd = ref Unsafe.Add(ref vectorsBase, (uint)(vectors.Length / vectorsPerVector));

            while (Unsafe.IsAddressLessThan(ref vectorsBase, ref vectorsEnd))
            {
                vectorsBase = UnPremultiply(vectorsBase);
                vectorsBase = ref Unsafe.Add(ref vectorsBase, 1U);
            }

            vectors = vectors[(vectors.Length - (vectors.Length % vectorsPerVector))..];
        }

        // The 128-bit form holds one vector. It serves the final vectors and the path without hardware acceleration,
        // so each vector uses the same arithmetic at every width.
        ref Vector128<float> remainderBase = ref Unsafe.As<Vector4, Vector128<float>>(ref MemoryMarshal.GetReference(vectors));
        ref Vector128<float> remainderEnd = ref Unsafe.Add(ref remainderBase, (uint)vectors.Length);

        while (Unsafe.IsAddressLessThan(ref remainderBase, ref remainderEnd))
        {
            remainderBase = UnPremultiply(remainderBase);
            remainderBase = ref Unsafe.Add(ref remainderBase, 1U);
        }
    }

    /// <summary>
    /// Unpremultiplies the RGB lanes of one RGBA vector by its alpha lane while preserving the alpha lane.
    /// When alpha is zero, the RGB lanes remain unchanged because no unassociated value can be recovered.
    /// </summary>
    /// <param name="source">The associated vector.</param>
    /// <returns>The unassociated vector.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> UnPremultiply(Vector128<float> source)
        => UnPremultiply(source, Vector128_.ShuffleNative(source, ShuffleAlphaControl), 1F);

    /// <summary>
    /// Unpremultiplies the RGB lanes of two RGBA vectors by their alpha lanes while preserving the alpha lanes.
    /// When alpha is zero, the RGB lanes remain unchanged because no unassociated value can be recovered.
    /// </summary>
    /// <param name="source">The associated vectors.</param>
    /// <returns>The unassociated vectors.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> UnPremultiply(Vector256<float> source)
        => UnPremultiply(source, Vector256_.ShuffleNative(source, ShuffleAlphaControl), 1F);

    /// <summary>
    /// Unpremultiplies the RGB lanes of four RGBA vectors by their alpha lanes while preserving the alpha lanes.
    /// When alpha is zero, the RGB lanes remain unchanged because no unassociated value can be recovered.
    /// </summary>
    /// <param name="source">The associated vectors.</param>
    /// <returns>The unassociated vectors.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> UnPremultiply(Vector512<float> source)
        => UnPremultiply(source, Vector512_.ShuffleNative(source, ShuffleAlphaControl), 1F);

    /// <summary>
    /// Unpremultiplies the RGB lanes of a vector while preserving its alpha lane.
    /// When alpha is zero, the RGB lanes remain unchanged because no unassociated value can be recovered.
    /// </summary>
    /// <param name="source">The associated vector.</param>
    /// <param name="alpha">The source alpha replicated to every lane.</param>
    /// <returns>The unassociated vector.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> UnPremultiply(Vector128<float> source, Vector128<float> alpha)
    {
        // The result keeps the supplied alpha. Write it to the alpha lane first, as the shared rule requires.
        Vector128<float> alphaMask = Vector128.Create(0, 0, 0, -1).AsSingle();
        return UnPremultiply(Vector128.ConditionalSelect(alphaMask, alpha, source), alpha, 1F);
    }

    /// <summary>
    /// Unpremultiplies the RGB lanes of two vectors while preserving their alpha lanes.
    /// Vectors with zero alpha retain their RGB lanes because no unassociated value can be recovered.
    /// </summary>
    /// <param name="source">The associated vectors.</param>
    /// <param name="alpha">Each source alpha replicated across its four lanes.</param>
    /// <returns>The unassociated vectors.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> UnPremultiply(Vector256<float> source, Vector256<float> alpha)
    {
        // The result keeps the supplied alpha. Write it to the alpha lanes first, as the shared rule requires.
        Vector256<float> alphaMask = Vector256.Create(0, 0, 0, -1, 0, 0, 0, -1).AsSingle();
        return UnPremultiply(Vector256.ConditionalSelect(alphaMask, alpha, source), alpha, 1F);
    }

    /// <summary>
    /// Unpremultiplies the RGB lanes of four vectors while preserving their alpha lanes.
    /// Vectors with zero alpha retain their RGB lanes because no unassociated value can be recovered.
    /// </summary>
    /// <param name="source">The associated vectors.</param>
    /// <param name="alpha">Each source alpha replicated across its four lanes.</param>
    /// <returns>The unassociated vectors.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> UnPremultiply(Vector512<float> source, Vector512<float> alpha)
    {
        // The result keeps the supplied alpha. Write it to the alpha lanes first, as the shared rule requires.
        Vector512<float> alphaMask = Vector512.Create(0, 0, 0, -1, 0, 0, 0, -1, 0, 0, 0, -1, 0, 0, 0, -1).AsSingle();
        return UnPremultiply(Vector512.ConditionalSelect(alphaMask, alpha, source), alpha, 1F);
    }

    /// <summary>
    /// Unpremultiplies the RGB lanes of one RGBA vector by its alpha lane, and divides the result to normalized units.
    /// </summary>
    /// <remarks>
    /// The rule is the rule of <see cref="UnPremultiply(Vector128{float})"/> applied to <paramref name="source"/> divided by
    /// <paramref name="maximum"/>. Both divisions are one division, so each lane rounds once:
    /// RGB divided by alpha is already normalized, and alpha, and RGB at zero alpha, are divided by <paramref name="maximum"/>.
    /// This keeps exact integer results away from rounding midpoints.
    /// </remarks>
    /// <param name="source">The associated vector, with alpha in [0, <paramref name="maximum"/>].</param>
    /// <param name="maximum">The alpha of full opacity.</param>
    /// <returns>The unassociated vector in normalized units.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> UnPremultiply(Vector128<float> source, float maximum)
        => UnPremultiply(source, Vector128_.ShuffleNative(source, ShuffleAlphaControl), maximum);

    /// <summary>
    /// Unpremultiplies the RGB lanes of two RGBA vectors by their alpha lanes, and divides the results to normalized units.
    /// </summary>
    /// <remarks>
    /// The rule is the rule of <see cref="UnPremultiply(Vector128{float}, float)"/>.
    /// </remarks>
    /// <param name="source">The associated vectors, with alpha in [0, <paramref name="maximum"/>].</param>
    /// <param name="maximum">The alpha of full opacity.</param>
    /// <returns>The unassociated vectors in normalized units.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> UnPremultiply(Vector256<float> source, float maximum)
        => UnPremultiply(source, Vector256_.ShuffleNative(source, ShuffleAlphaControl), maximum);

    /// <summary>
    /// Unpremultiplies the RGB lanes of four RGBA vectors by their alpha lanes, and divides the results to normalized units.
    /// </summary>
    /// <remarks>
    /// The rule is the rule of <see cref="UnPremultiply(Vector128{float}, float)"/>.
    /// </remarks>
    /// <param name="source">The associated vectors, with alpha in [0, <paramref name="maximum"/>].</param>
    /// <param name="maximum">The alpha of full opacity.</param>
    /// <returns>The unassociated vectors in normalized units.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> UnPremultiply(Vector512<float> source, float maximum)
        => UnPremultiply(source, Vector512_.ShuffleNative(source, ShuffleAlphaControl), maximum);

    /// <summary>
    /// Divides RGB by alpha and divides alpha by the maximum. Every unpremultiply form of one RGBA vector uses this rule.
    /// </summary>
    /// <remarks>
    /// The alpha lane of <paramref name="source"/> must equal <paramref name="alpha"/>. The public forms set this lane.
    /// A maximum of one keeps alpha, and RGB at zero alpha, unchanged, because a division by one is exact.
    /// </remarks>
    /// <param name="source">The associated vector, with the alpha lane equal to <paramref name="alpha"/>.</param>
    /// <param name="alpha">The source alpha replicated to every lane.</param>
    /// <param name="maximum">The alpha of full opacity.</param>
    /// <returns>The unassociated vector.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> UnPremultiply(Vector128<float> source, Vector128<float> alpha, float maximum)
    {
        // Zero alpha has no mathematical inverse. Its RGB lanes use the maximum as divisor, so the stored RGB is kept.
        // The all-ones lane 3 also selects the maximum, so alpha itself is only normalized.
        Vector128<float> alphaMask = Vector128.Create(0, 0, 0, -1).AsSingle();
        Vector128<float> maximumMask = Vector128.Equals(alpha, Vector128<float>.Zero) | alphaMask;
        return source / Vector128.ConditionalSelect(maximumMask, Vector128.Create(maximum), alpha);
    }

    /// <summary>
    /// Divides RGB by alpha and divides alpha by the maximum for two RGBA vectors.
    /// </summary>
    /// <remarks>
    /// The contract is the contract of <see cref="UnPremultiply(Vector128{float}, Vector128{float}, float)"/>.
    /// </remarks>
    /// <param name="source">The associated vectors, with the alpha lanes equal to <paramref name="alpha"/>.</param>
    /// <param name="alpha">Each source alpha replicated across its four lanes.</param>
    /// <param name="maximum">The alpha of full opacity.</param>
    /// <returns>The unassociated vectors.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> UnPremultiply(Vector256<float> source, Vector256<float> alpha, float maximum)
    {
        // Each four-lane RGBA group uses its own alpha. The all-ones lanes 3 and 7 select the maximum for alpha itself.
        Vector256<float> alphaMask = Vector256.Create(0, 0, 0, -1, 0, 0, 0, -1).AsSingle();
        Vector256<float> maximumMask = Vector256.Equals(alpha, Vector256<float>.Zero) | alphaMask;
        return source / Vector256.ConditionalSelect(maximumMask, Vector256.Create(maximum), alpha);
    }

    /// <summary>
    /// Divides RGB by alpha and divides alpha by the maximum for four RGBA vectors.
    /// </summary>
    /// <remarks>
    /// The contract is the contract of <see cref="UnPremultiply(Vector128{float}, Vector128{float}, float)"/>.
    /// </remarks>
    /// <param name="source">The associated vectors, with the alpha lanes equal to <paramref name="alpha"/>.</param>
    /// <param name="alpha">Each source alpha replicated across its four lanes.</param>
    /// <param name="maximum">The alpha of full opacity.</param>
    /// <returns>The unassociated vectors.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> UnPremultiply(Vector512<float> source, Vector512<float> alpha, float maximum)
    {
        // Each four-lane RGBA group uses its own alpha. The all-ones lanes 3, 7, 11 and 15 select the maximum for alpha itself.
        Vector512<float> alphaMask = Vector512.Create(0, 0, 0, -1, 0, 0, 0, -1, 0, 0, 0, -1, 0, 0, 0, -1).AsSingle();
        Vector512<float> maximumMask = Vector512.Equals(alpha, Vector512<float>.Zero) | alphaMask;
        return source / Vector512.ConditionalSelect(maximumMask, Vector512.Create(maximum), alpha);
    }

    /// <summary>
    /// Permutes the given vector return a new instance with all the values set to <see cref="Vector4.W"/>.
    /// </summary>
    /// <param name="value">The vector.</param>
    /// <returns>The <see cref="Vector4"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 PermuteW(Vector4 value)
    {
        if (Sse.IsSupported)
        {
            return Sse.Shuffle(value.AsVector128(), value.AsVector128(), ShuffleAlphaControl).AsVector4();
        }

        return new Vector4(value.W);
    }

    /// <summary>
    /// Sets the W component of the given vector <paramref name="value"/> to the given value from <paramref name="w"/>.
    /// </summary>
    /// <param name="value">The vector to set.</param>
    /// <param name="w">The vector containing the W value.</param>
    /// <returns>The <see cref="Vector4"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 WithW(Vector4 value, Vector4 w)
    {
        if (Sse41.IsSupported)
        {
            return Sse41.Insert(value.AsVector128(), w.AsVector128(), 0b11_11_0000).AsVector4();
        }

        if (Sse.IsSupported)
        {
            // Create tmp as <w[3], w[0], value[2], value[0]>
            // Then return <value[0], value[1], tmp[2], tmp[0]> (which is <value[0], value[1], value[2], w[3]>)
            Vector128<float> tmp = Sse.Shuffle(w.AsVector128(), value.AsVector128(), 0b00_10_00_11);
            return Sse.Shuffle(value.AsVector128(), tmp, 0b00_10_01_00).AsVector4();
        }

        value.W = w.W;
        return value;
    }

    /// <summary>
    /// Replaces the fourth component in each four-component group without changing the other component bits.
    /// </summary>
    /// <param name="value">The vectors to update.</param>
    /// <param name="w">The vectors that supply each fourth component.</param>
    /// <returns>The vectors with their fourth components replaced.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> WithW(Vector128<float> value, Vector128<float> w)
    {
        // Select only W in each four-lane group. This retains signed zeros and NaN payload bits in all other lanes.
        Vector128<float> mask = Vector128.Create(0, 0, 0, -1).AsSingle();
        return Vector128.ConditionalSelect(mask, w, value);
    }

    /// <summary>
    /// Replaces the fourth component in each four-component group without changing the other component bits.
    /// </summary>
    /// <param name="value">The vectors to update.</param>
    /// <param name="w">The vectors that supply each fourth component.</param>
    /// <returns>The vectors with their fourth components replaced.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> WithW(Vector256<float> value, Vector256<float> w)
    {
        // Lanes 3 and 7 are W. The immediate blend preserves every other lane without arithmetic.
        return Avx.Blend(value, w, BlendAlphaControl);
    }

    /// <summary>
    /// Replaces the fourth component in each four-component group without changing the other component bits.
    /// </summary>
    /// <param name="value">The vectors to update.</param>
    /// <param name="w">The vectors that supply each fourth component.</param>
    /// <returns>The vectors with their fourth components replaced.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> WithW(Vector512<float> value, Vector512<float> w)
    {
        // Select only W in each four-lane group. This retains signed zeros and NaN payload bits in all other lanes.
        Vector512<float> mask = Vector512.Create(0, 0, 0, -1, 0, 0, 0, -1, 0, 0, 0, -1, 0, 0, 0, -1).AsSingle();
        return Vector512.ConditionalSelect(mask, w, value);
    }

    /// <summary>
    /// Replaces the fourth component of each destination vector with the corresponding source value.
    /// All other component bits remain unchanged.
    /// </summary>
    /// <param name="destination">The vectors to update. Their storage must not overlap <paramref name="w"/>.</param>
    /// <param name="w">The fourth components. The span must contain at least one value per destination vector.</param>
    public static void WithW(Span<Vector4> destination, ReadOnlySpan<float> w)
    {
        Guard.MustBeGreaterThanOrEqualTo(w.Length, destination.Length, nameof(w));
        ref float weights = ref MemoryMarshal.GetReference(w);
        ref float output = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(destination));
        int i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            int vectorsPerRegister = Vector512<float>.Count / Vector128<float>.Count;
            int count = destination.Length / vectorsPerRegister;
            Vector512<int> repeatWeights = Vector512.Create(0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3);
            for (int block = 0; block < count; block++, i += vectorsPerRegister)
            {
                // Four source values describe four consecutive [X,Y,Z,W] groups. Repeat each value
                // across its group, then let WithW select only lanes 3, 7, 11 and 15. No arithmetic touches RGB.
                Vector128<float> input = Vector128.LoadUnsafe(ref weights, (nuint)i);
                Vector256<float> pair = Vector256.Create(input, input);
                Vector512<float> expanded = Vector512.ShuffleNative(Vector512.Create(pair, pair), repeatWeights);
                nuint offset = (nuint)(uint)i * (nuint)Vector128<float>.Count;
                Vector512<float> value = Vector512.LoadUnsafe(ref output, offset);
                WithW(value, expanded).StoreUnsafe(ref output, offset);
            }
        }

        // WithW's 256-bit overload uses the existing AVX blend. Keep this gate at its actual instruction requirement.
        if (Avx.IsSupported)
        {
            int vectorsPerRegister = Vector256<float>.Count / Vector128<float>.Count;
            int count = (destination.Length - i) / vectorsPerRegister;
            const byte repeatFirst = 0b_00_00_00_00;
            const byte repeatSecond = 0b_01_01_01_01;
            for (int block = 0; block < count; block++, i += vectorsPerRegister)
            {
                // Read exactly two W values. Place W0 in the low half and W1 in the high half,
                // then repeat each half's first lane. This needs AVX, without an AVX2 permutation dependency.
                Vector128<float> input = Vector64.LoadUnsafe(ref weights, (nuint)i).ToVector128();
                Vector256<float> pair = Vector256.Create(input, Vector128_.ShuffleNative(input, repeatSecond));
                Vector256<float> expanded = Vector256_.ShuffleNative(pair, repeatFirst);
                nuint offset = (nuint)(uint)i * (nuint)Vector128<float>.Count;
                Vector256<float> value = Vector256.LoadUnsafe(ref output, offset);
                WithW(value, expanded).StoreUnsafe(ref output, offset);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; i < destination.Length; i++)
            {
                // One source value supplies lane 3 of one complete vector. Unaligned access needs no row padding.
                nuint offset = (nuint)(uint)i * (nuint)Vector128<float>.Count;
                Vector128<float> value = Vector128.LoadUnsafe(ref output, offset);
                WithW(value, Vector128.Create(Unsafe.Add(ref weights, (uint)i))).StoreUnsafe(ref output, offset);
            }
        }

        // Scalar assignment has the same bit-preserving contract, including NaN payloads and signed zero.
        for (; i < destination.Length; i++)
        {
            destination[i].W = w[i];
        }
    }

    /// <summary>
    /// Replaces the fourth component of every destination vector with one value.
    /// All other component bits remain unchanged.
    /// </summary>
    /// <param name="destination">The vectors to update.</param>
    /// <param name="w">The fourth component to store in every vector.</param>
    public static void WithW(Span<Vector4> destination, float w)
    {
        ref float output = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(destination));
        int i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            int vectorsPerRegister = Vector512<float>.Count / Vector128<float>.Count;
            int count = destination.Length / vectorsPerRegister;
            Vector512<float> expanded = Vector512.Create(w);
            for (int block = 0; block < count; block++, i += vectorsPerRegister)
            {
                // Four complete vectors share the same W. The shared selector retains all twelve other component bit patterns.
                nuint offset = (nuint)(uint)i * (nuint)Vector128<float>.Count;
                Vector512<float> value = Vector512.LoadUnsafe(ref output, offset);
                WithW(value, expanded).StoreUnsafe(ref output, offset);
            }
        }

        if (Avx.IsSupported)
        {
            int vectorsPerRegister = Vector256<float>.Count / Vector128<float>.Count;
            int count = (destination.Length - i) / vectorsPerRegister;
            Vector256<float> expanded = Vector256.Create(w);
            for (int block = 0; block < count; block++, i += vectorsPerRegister)
            {
                // Two complete vectors share W in lanes 3 and 7. Only the selected components are written.
                nuint offset = (nuint)(uint)i * (nuint)Vector128<float>.Count;
                Vector256<float> value = Vector256.LoadUnsafe(ref output, offset);
                WithW(value, expanded).StoreUnsafe(ref output, offset);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<float> expanded = Vector128.Create(w);
            for (; i < destination.Length; i++)
            {
                nuint offset = (nuint)(uint)i * (nuint)Vector128<float>.Count;
                Vector128<float> value = Vector128.LoadUnsafe(ref output, offset);
                WithW(value, expanded).StoreUnsafe(ref output, offset);
            }
        }

        // Fewer complete SIMD groups, or all vectors without SIMD, retain the same scalar assignment rule.
        for (; i < destination.Length; i++)
        {
            destination[i].W = w;
        }
    }

    /// <summary>
    /// Replaces the first three components of each destination vector with the corresponding source vector.
    /// All fourth-component bits remain unchanged.
    /// </summary>
    /// <param name="xyz">The first three components to copy, without arithmetic or range conversion.</param>
    /// <param name="destination">The vectors to update. Its length must cover the source, and its storage must not overlap the source.</param>
    public static void WithXYZ(ReadOnlySpan<Vector3> xyz, Span<Vector4> destination)
    {
        Guard.DestinationShouldNotBeTooShort(xyz, destination, nameof(destination));
        ref float input = ref Unsafe.As<Vector3, float>(ref MemoryMarshal.GetReference(xyz));
        ref float output = ref Unsafe.As<Vector4, float>(ref MemoryMarshal.GetReference(destination));
        int count = xyz.Length;
        int i = 0;

        if (Avx512F.IsSupported)
        {
            // Four source vectors occupy twelve floats. A sixteen-float load includes the next source vectors,
            // so retain the last complete group for smaller widths. The permutation inserts unused W positions;
            // WithW replaces those positions with the destination's original W bits after loading both inputs.
            Vector512<int> insertW = Vector512.Create(0, 1, 2, 0, 3, 4, 5, 0, 6, 7, 8, 0, 9, 10, 11, 0);
            int groups = (count >> 2) - 1;
            for (int block = 0; block < groups; block++)
            {
                Vector512<float> current = Vector512.LoadUnsafe(ref output);
                Vector512<float> source = Vector512.LoadUnsafe(ref input);
                Vector512<float> expanded = Avx512F.PermuteVar16x32(source, insertW);
                WithW(expanded, current).StoreUnsafe(ref output);
                input = ref Unsafe.Add(ref input, 12U);
                output = ref Unsafe.Add(ref output, 16U);
                i += 4;
            }
        }
        else if (Avx2.IsSupported)
        {
            // Two source vectors occupy six floats. Keep the last pair for smaller widths because the
            // eight-float load also reads the next vector. The immediate W selector preserves lanes 3 and 7.
            Vector256<int> insertW = Vector256.Create(0, 1, 2, 0, 3, 4, 5, 0);
            int groups = (count >> 1) - 1;
            for (int block = 0; block < groups; block++)
            {
                Vector256<float> current = Vector256.LoadUnsafe(ref output);
                Vector256<float> source = Vector256.LoadUnsafe(ref input);
                Vector256<float> expanded = Avx2.PermuteVar8x32(source, insertW);
                WithW(expanded, current).StoreUnsafe(ref output);
                input = ref Unsafe.Add(ref input, 6U);
                output = ref Unsafe.Add(ref output, 8U);
                i += 2;
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            // A four-float load reads [X,Y,Z,next X]. At least two source vectors remain at each load,
            // so the extra float is within the source span. Replace it with the existing W and leave one scalar vector.
            for (; i < count - 1; i++)
            {
                Vector128<float> current = Vector128.LoadUnsafe(ref output);
                Vector128<float> source = Vector128.LoadUnsafe(ref input);
                WithW(source, current).StoreUnsafe(ref output);
                input = ref Unsafe.Add(ref input, 3U);
                output = ref Unsafe.Add(ref output, 4U);
            }
        }

        // A three-float assignment cannot overwrite W or read a fourth source float. It retains NaN payloads
        // and signed zeros exactly, including the complete fallback when hardware intrinsics are disabled.
        ref Vector4 destinationStart = ref MemoryMarshal.GetReference(destination);
        for (; i < count; i++)
        {
            Unsafe.As<Vector4, Vector3>(ref Unsafe.Add(ref destinationStart, (uint)i)) = xyz[i];
        }
    }

    /// <summary>
    /// Calculates the cube pow of all the XYZ channels of the input vectors.
    /// </summary>
    /// <param name="vectors">The span of vectors</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void CubePowOnXYZ(Span<Vector4> vectors)
    {
        ref Vector4 baseRef = ref MemoryMarshal.GetReference(vectors);
        ref Vector4 endRef = ref Unsafe.Add(ref baseRef, (uint)vectors.Length);

        while (Unsafe.IsAddressLessThan(ref baseRef, ref endRef))
        {
            Vector4 v = baseRef;
            Vector4 a = PermuteW(v);

            // Fast path for the default gamma exposure, which is 3. In this case we can skip
            // calling Math.Pow 3 times (one per component), as the method is an internal call and
            // introduces quite a bit of overhead. Instead, we can just manually multiply the whole
            // pixel in Vector4 format 3 times, and then restore the alpha channel before copying it
            // back to the target index in the temporary span. The whole iteration will get completely
            // inlined and traslated into vectorized instructions, with much better performance.
            v = v * v * v;
            v = WithW(v, a);

            baseRef = v;
            baseRef = ref Unsafe.Add(ref baseRef, 1U);
        }
    }

    /// <summary>
    /// Performs a linear interpolation between two values based on the given weighting.
    /// </summary>
    /// <param name="value1">The first value.</param>
    /// <param name="value2">The second value.</param>
    /// <param name="amount">A value between 0 and 1 that indicates the weight of <paramref name="value2"/>.</param>
    /// <returns>The <see cref="float"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Lerp(float value1, float value2, float amount)
        => ((value2 - value1) * amount) + value1;

    /// <summary>
    /// Accumulates 8-bit integers into <paramref name="accumulator"/> by
    /// widening them to 32-bit integers and performing four additions.
    /// </summary>
    /// <remarks>
    /// <c>byte(1, 2, 3, 4,  5, 6, 7, 8,  9, 10, 11, 12,  13, 14, 15, 16)</c>
    /// is widened and added onto <paramref name="accumulator"/> as such:
    /// <code>
    ///  accumulator += i32(1, 2, 3, 4);
    ///  accumulator += i32(5, 6, 7, 8);
    ///  accumulator += i32(9, 10, 11, 12);
    ///  accumulator += i32(13, 14, 15, 16);
    /// </code>
    /// </remarks>
    /// <param name="accumulator">The accumulator destination.</param>
    /// <param name="values">The values to accumulate.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Accumulate(ref Vector<uint> accumulator, Vector<byte> values)
    {
        Vector.Widen(values, out Vector<ushort> shortLow, out Vector<ushort> shortHigh);

        Vector.Widen(shortLow, out Vector<uint> intLow, out Vector<uint> intHigh);
        accumulator += intLow;
        accumulator += intHigh;

        Vector.Widen(shortHigh, out intLow, out intHigh);
        accumulator += intLow;
        accumulator += intHigh;
    }

    /// <summary>
    /// Fast division with ceiling for <see cref="uint"/> numbers.
    /// </summary>
    /// <param name="value">Divident value.</param>
    /// <param name="divisor">Divisor value.</param>
    /// <returns>Ceiled division result.</returns>
    public static uint DivideCeil(uint value, uint divisor) => (value + divisor - 1) / divisor;

    /// <summary>
    /// Gets the base-two logarithm of a positive value, rounded up: the smallest n with 2^n not less than the value.
    /// </summary>
    /// <param name="value">The positive value.</param>
    /// <returns>The rounded-up base-two logarithm.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Log2Ceiling(ulong value)
    {
        // The bit length of value - 1 is the rounded-up logarithm. A value of one gives zero bits.
        return 64 - BitOperations.LeadingZeroCount(value - 1);
    }

    /// <summary>
    /// Tells whether input value is outside of the given range.
    /// </summary>
    /// <param name="value">Value.</param>
    /// <param name="min">Minimum value, inclusive.</param>
    /// <param name="max">Maximum value, inclusive.</param>
    /// <returns><see langword="true"/> if the value is outside the inclusive range; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsOutOfRange(int value, int min, int max)
        => (uint)(value - min) > (uint)(max - min);

    /// <summary>
    /// Gets the count of vectors that safely fit into the given span.
    /// </summary>
    /// <typeparam name="TVector">The type of the vector.</typeparam>
    /// <param name="span">The given span.</param>
    /// <returns>Count of vectors that safely fit into the span.</returns>
    public static nuint VectorCount<TVector>(this ReadOnlySpan<byte> span)
        where TVector : struct
        => (uint)span.Length / (uint)Vector<TVector>.Count;

    /// <summary>
    /// Gets the count of vectors that safely fit into the given span.
    /// </summary>
    /// <typeparam name="TVector">The type of the vector.</typeparam>
    /// <param name="span">The given span.</param>
    /// <returns>Count of vectors that safely fit into the span.</returns>
    public static nuint Vector128Count<TVector>(this ReadOnlySpan<byte> span)
        where TVector : struct
        => (uint)span.Length / (uint)Vector128<TVector>.Count;

    /// <summary>
    /// Gets the count of vectors that safely fit into the given span.
    /// </summary>
    /// <typeparam name="TVector">The type of the vector.</typeparam>
    /// <param name="span">The given span.</param>
    /// <returns>Count of vectors that safely fit into the span.</returns>
    public static nuint Vector256Count<TVector>(this ReadOnlySpan<byte> span)
        where TVector : struct
        => (uint)span.Length / (uint)Vector256<TVector>.Count;

    /// <summary>
    /// Gets the count of vectors that safely fit into the given span.
    /// </summary>
    /// <typeparam name="TVector">The type of the vector.</typeparam>
    /// <param name="span">The given span.</param>
    /// <returns>Count of vectors that safely fit into the span.</returns>
    public static nuint Vector512Count<TVector>(this ReadOnlySpan<byte> span)
        where TVector : struct
        => (uint)span.Length / (uint)Vector512<TVector>.Count;

    /// <summary>
    /// Gets the count of vectors that safely fit into the given span.
    /// </summary>
    /// <typeparam name="TVector">The type of the vector.</typeparam>
    /// <param name="span">The given span.</param>
    /// <returns>Count of vectors that safely fit into the span.</returns>
    public static nuint VectorCount<TVector>(this ReadOnlySpan<float> span)
        where TVector : struct
        => (uint)span.Length / (uint)Vector<TVector>.Count;

    /// <summary>
    /// Gets the count of vectors that safely fit into the given span.
    /// </summary>
    /// <typeparam name="TVector">The type of the vector.</typeparam>
    /// <param name="span">The given span.</param>
    /// <returns>Count of vectors that safely fit into the span.</returns>
    public static nuint Vector128Count<TVector>(this ReadOnlySpan<float> span)
        where TVector : struct
        => (uint)span.Length / (uint)Vector128<TVector>.Count;

    /// <summary>
    /// Gets the count of vectors that safely fit into the given span.
    /// </summary>
    /// <typeparam name="TVector">The type of the vector.</typeparam>
    /// <param name="span">The given span.</param>
    /// <returns>Count of vectors that safely fit into the span.</returns>
    public static nuint Vector256Count<TVector>(this ReadOnlySpan<float> span)
        where TVector : struct
        => (uint)span.Length / (uint)Vector256<TVector>.Count;

    /// <summary>
    /// Gets the count of vectors that safely fit into length.
    /// </summary>
    /// <typeparam name="TVector">The type of the vector.</typeparam>
    /// <param name="length">The given length.</param>
    /// <returns>Count of vectors that safely fit into the length.</returns>
    public static nuint Vector256Count<TVector>(this int length)
        where TVector : struct
        => (uint)length / (uint)Vector256<TVector>.Count;

    /// <summary>
    /// Gets the count of vectors that safely fit into the given span.
    /// </summary>
    /// <typeparam name="TVector">The type of the vector.</typeparam>
    /// <param name="span">The given span.</param>
    /// <returns>Count of vectors that safely fit into the span.</returns>
    public static nuint Vector512Count<TVector>(this ReadOnlySpan<float> span)
        where TVector : struct
        => (uint)span.Length / (uint)Vector512<TVector>.Count;

    /// <summary>
    /// Gets the count of vectors that safely fit into a span whose element type matches the vector lane type.
    /// </summary>
    /// <typeparam name="TVector">The type of the span elements and vector lanes.</typeparam>
    /// <param name="span">The given span.</param>
    /// <returns>Count of vectors that safely fit into the span.</returns>
    public static nuint Vector128Count<TVector>(this ReadOnlySpan<TVector> span)
        where TVector : struct
        => (uint)span.Length / (uint)Vector128<TVector>.Count;

    /// <summary>
    /// Gets the count of vectors that safely fit into a span whose element type matches the vector lane type.
    /// </summary>
    /// <typeparam name="TVector">The type of the span elements and vector lanes.</typeparam>
    /// <param name="span">The given span.</param>
    /// <returns>Count of vectors that safely fit into the span.</returns>
    public static nuint Vector256Count<TVector>(this ReadOnlySpan<TVector> span)
        where TVector : struct
        => (uint)span.Length / (uint)Vector256<TVector>.Count;

    /// <summary>
    /// Gets the count of vectors that safely fit into a span whose element type matches the vector lane type.
    /// </summary>
    /// <typeparam name="TVector">The type of the span elements and vector lanes.</typeparam>
    /// <param name="span">The given span.</param>
    /// <returns>Count of vectors that safely fit into the span.</returns>
    public static nuint Vector512Count<TVector>(this ReadOnlySpan<TVector> span)
        where TVector : struct
        => (uint)span.Length / (uint)Vector512<TVector>.Count;

    /// <summary>
    /// Gets the count of vectors that safely fit into the given length.
    /// </summary>
    /// <typeparam name="TVector">The type of the vector.</typeparam>
    /// <param name="length">The given length.</param>
    /// <returns>Count of vectors that safely fit into the length.</returns>
    public static nuint Vector128Count<TVector>(this int length)
        where TVector : struct
        => (uint)length / (uint)Vector128<TVector>.Count;

    /// <summary>
    /// Gets the count of vectors that safely fit into length.
    /// </summary>
    /// <typeparam name="TVector">The type of the vector.</typeparam>
    /// <param name="length">The given length.</param>
    /// <returns>Count of vectors that safely fit into the length.</returns>
    public static nuint Vector512Count<TVector>(this int length)
        where TVector : struct
        => (uint)length / (uint)Vector512<TVector>.Count;
}
