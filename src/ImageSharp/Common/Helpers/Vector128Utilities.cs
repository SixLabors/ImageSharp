// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.Wasm;
using System.Runtime.Intrinsics.X86;

namespace SixLabors.ImageSharp.Common.Helpers;

/// <summary>
/// Defines utility methods for <see cref="Vector128{T}"/> that have either:
/// <list type="number">
/// <item>Not yet been normalized in the runtime.</item>
/// <item>Produce codegen that is poorly optimized by the runtime.</item>
/// </list>
/// Should only be used if the intrinsics are available.
/// </summary>
#pragma warning disable SA1649 // File name should match first type name
internal static class Vector128_
#pragma warning restore SA1649 // File name should match first type name
{
    /// <summary>
    /// Approximates base-two exponentials in single-precision SIMD lanes.
    /// </summary>
    /// <param name="value">The binary exponents.</param>
    /// <returns>The powers of two, including the binary32 underflow and overflow ranges.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Exp2(Vector128<float> value)
    {
        if (Avx512DQ.VL.IsSupported)
        {
            // vreduceps with control 0x08 gives value - round(value), with round to nearest even. The fraction is in [-1/2, 1/2].
            // The fraction of an infinity is zero and the fraction of NaN is NaN. The subtraction then gives the integer exactly.
            // vscalefps multiplies by 2^integer with one rounding. Thus it gives subnormal results, zero, infinity and NaN directly.
            Vector128<float> reduced = Avx512DQ.VL.Reduce(value, 0x08);
            return Avx512F.VL.Scale(Exp2Fraction(reduced), value - reduced);
        }

        // An input in [-125, 125] gives an integer from -125 to 125, and 2^fraction is approximately in [2^-0.5, 2^0.5].
        // Thus an addition of the integer to the exponent field gives a normal result. NaN fails the comparison.
        // One test for each block selects the fast path. Thus the fast path has no special handling.
        if (Vector128.LessThanOrEqualAll(Vector128.Abs(value), Vector128.Create(125F)))
        {
            return Exp2Normal(value);
        }

        // The result of MinNative and MaxNative for a NaN lane depends on the platform. The last selection sets NaN lanes to NaN.
        // Inputs less than -151 give zero and inputs more than 129 give infinity. Thus the limits do not change a result.
        // Build small outputs at 2^32 times their magnitude and large outputs at 2^-8 times their magnitude.
        // Then each integer is in the normal range above.
        Vector128<float> exponent = Vector128.MinNative(Vector128.Create(129F), Vector128.MaxNative(Vector128.Create(-151F), value));
        Vector128<float> low = Vector128.LessThan(exponent, Vector128.Create(-125F));
        Vector128<float> high = Vector128.GreaterThan(exponent, Vector128.Create(125F));
        exponent += Vector128.ConditionalSelect(low, Vector128.Create(32F), Vector128<float>.Zero);
        exponent -= Vector128.ConditionalSelect(high, Vector128.Create(8F), Vector128<float>.Zero);

        // Scale the built outputs back. The multiplication by 2^-32 rounds a subnormal result one time, as vscalefps does.
        // The multiplication by 2^8 gives infinity when the result is too large. Then set NaN lanes to NaN.
        Vector128<float> result = Exp2Normal(exponent);
        result *= Vector128.ConditionalSelect(low, Vector128.Create(1F / 4294967296F), Vector128<float>.One);
        result *= Vector128.ConditionalSelect(high, Vector128.Create(256F), Vector128<float>.One);
        return Vector128.ConditionalSelect(Vector128.Equals(value, value), result, value);
    }

    /// <summary>
    /// Approximates natural exponentials without widening float SIMD lanes.
    /// </summary>
    /// <param name="value">The natural logarithms of the outputs.</param>
    /// <returns>The exponentials in the original lane order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Exp(Vector128<float> value)

        // Use the scalar identity e^x = 2^(x / ln(2)) in each lane.
        => Exp2(value * Vector128.Create(Numerics.InverseLogTwo));

    /// <summary>
    /// Computes the normalized sine cardinal function <c>sin(pi * x) / (pi * x)</c> across four single-precision lanes.
    /// </summary>
    /// <remarks>
    /// Matches <see cref="Numerics.SinC(float)"/>: values with <c>|x| &lt;= Constants.Epsilon</c> return one,
    /// nonzero integers return zero, and magnitudes below <c>Constants.Epsilon</c> flush to zero.
    /// </remarks>
    /// <param name="value">The input values.</param>
    /// <returns>The normalized sine cardinal of each lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> SinC(Vector128<float> value)
    {
        // Reduce x to t in [-0.5, 0.5] using the nearest integer k:
        //   sin(pi * (k + t)) = (-1)^k * sin(pi * t)
        // Exact nonzero integers give t = 0 and therefore an exact zero result.
        Vector128<float> k = Vector128.Round(value);
        Vector128<float> u = (value - k) * Vector128.Create(MathF.PI);
        Vector128<float> u2 = u * u;

        // Evaluate the odd Taylor series of sin(u) on [-pi/2, pi/2] in Horner form:
        //   sin(u) = u - u^3/3! + u^5/5! - u^7/7! + u^9/9! - u^11/11!
        // The first omitted term |u^13 / 13!| is below 6e-8 at |u| = pi/2 (< 0.5 ULP of float).
        const float invFactorial3 = -1F / 6F;         // -1 / 3!
        const float invFactorial5 = 1F / 120F;        // +1 / 5!
        const float invFactorial7 = -1F / 5040F;      // -1 / 7!
        const float invFactorial9 = 1F / 362880F;     // +1 / 9!
        const float invFactorial11 = -1F / 39916800F; // -1 / 11!

        Vector128<float> poly = Vector128.MultiplyAddEstimate(
            Vector128.Create(invFactorial11),
            u2,
            Vector128.Create(invFactorial9));

        poly = Vector128.MultiplyAddEstimate(poly, u2, Vector128.Create(invFactorial7));
        poly = Vector128.MultiplyAddEstimate(poly, u2, Vector128.Create(invFactorial5));
        poly = Vector128.MultiplyAddEstimate(poly, u2, Vector128.Create(invFactorial3));

        // Flip the sign bit when k is odd to apply (-1)^k without branching.
        Vector128<float> sinU = Vector128.MultiplyAddEstimate(poly * u2, u, u);
        Vector128<int> signFlip = Vector128.ConvertToInt32(k) << 31;
        Vector128<float> sinPiX = (sinU.AsInt32() ^ signFlip).AsSingle();

        // Divide by pi * x, flush tiny results to zero, and return 1 when |x| <= Constants.Epsilon.
        Vector128<float> result = sinPiX / (value * Vector128.Create(MathF.PI));
        Vector128<float> epsilon = Vector128.Create(Constants.Epsilon);

        result = Vector128.ConditionalSelect(
            Vector128.LessThan(Vector128.Abs(result), epsilon),
            Vector128<float>.Zero,
            result);

        return Vector128.ConditionalSelect(
            Vector128.GreaterThan(Vector128.Abs(value), epsilon),
            result,
            Vector128<float>.One);
    }

    /// <summary>
    /// Approximates the zeroth-order modified Bessel function of the first kind, <c>I0(x)</c>,
    /// across four single-precision lanes.
    /// </summary>
    /// <param name="value">The input values.</param>
    /// <returns>The approximate values of <c>I0(value)</c>, matching <see cref="Numerics.BesselI0(float)"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> BesselI0(Vector128<float> value)
    {
        Vector128<float> ax = Vector128.Abs(value);
        Vector128<float> threshold = Vector128.Create(Numerics.BesselI0Threshold);
        Vector128<float> isSmall = Vector128.LessThanOrEqual(ax, threshold);

        Vector128<float> smallResult = default;
        bool hasSmall = isSmall.AsInt32() != Vector128<int>.Zero;
        if (hasSmall)
        {
            // Abramowitz & Stegun 9.8.1 for |x| <= 3.75 with y = (|x| / 3.75)^2.
            Vector128<float> scaled = ax * Vector128.Create(Numerics.BesselI0InverseThreshold);
            Vector128<float> y = scaled * scaled;
            smallResult = Vector128.MultiplyAddEstimate(
                Vector128.Create(Numerics.BesselI0SmallC6),
                y,
                Vector128.Create(Numerics.BesselI0SmallC5));

            smallResult = Vector128.MultiplyAddEstimate(smallResult, y, Vector128.Create(Numerics.BesselI0SmallC4));
            smallResult = Vector128.MultiplyAddEstimate(smallResult, y, Vector128.Create(Numerics.BesselI0SmallC3));
            smallResult = Vector128.MultiplyAddEstimate(smallResult, y, Vector128.Create(Numerics.BesselI0SmallC2));
            smallResult = Vector128.MultiplyAddEstimate(smallResult, y, Vector128.Create(Numerics.BesselI0SmallC1));
            smallResult = Vector128.MultiplyAddEstimate(smallResult, y, Vector128<float>.One);

            if (isSmall.AsInt32() == Vector128<int>.AllBitsSet)
            {
                return smallResult;
            }
        }

        // Abramowitz & Stegun 9.8.2 for |x| > 3.75 with z = 3.75 / |x|.
        // Substitute threshold on small lanes before dividing and taking Sqrt so discarded lanes stay finite.
        // Map +Infinity explicitly to +Infinity to prevent Exp(+Inf) * (P(0) / Sqrt(+Inf)) = +Inf * 0 = NaN.
        Vector128<float> safeAx = Vector128.ConditionalSelect(isSmall, threshold, ax);
        Vector128<float> z = threshold / safeAx;
        Vector128<float> poly = Vector128.MultiplyAddEstimate(
            Vector128.Create(Numerics.BesselI0LargeC8),
            z,
            Vector128.Create(Numerics.BesselI0LargeC7));

        poly = Vector128.MultiplyAddEstimate(poly, z, Vector128.Create(Numerics.BesselI0LargeC6));
        poly = Vector128.MultiplyAddEstimate(poly, z, Vector128.Create(Numerics.BesselI0LargeC5));
        poly = Vector128.MultiplyAddEstimate(poly, z, Vector128.Create(Numerics.BesselI0LargeC4));
        poly = Vector128.MultiplyAddEstimate(poly, z, Vector128.Create(Numerics.BesselI0LargeC3));
        poly = Vector128.MultiplyAddEstimate(poly, z, Vector128.Create(Numerics.BesselI0LargeC2));
        poly = Vector128.MultiplyAddEstimate(poly, z, Vector128.Create(Numerics.BesselI0LargeC1));
        poly = Vector128.MultiplyAddEstimate(poly, z, Vector128.Create(Numerics.BesselI0LargeC0));

        Vector128<float> largeResult = Exp(safeAx) * (poly / Vector128.Sqrt(safeAx));
        largeResult = Vector128.ConditionalSelect(
            Vector128.Equals(ax, Vector128.Create(float.PositiveInfinity)),
            Vector128.Create(float.PositiveInfinity),
            largeResult);

        return hasSmall ? Vector128.ConditionalSelect(isSmall, smallResult, largeResult) : largeResult;
    }

    /// <summary>
    /// Approximates base-two logarithms in single-precision SIMD lanes.
    /// </summary>
    /// <param name="value">The positive, normal and finite values.</param>
    /// <returns>The approximate logarithms. The logarithm of one is exactly zero.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Log2(Vector128<float> value)
    {
        if (Avx512F.VL.IsSupported)
        {
            // vgetmantps with control 0x04 gives the mantissa of the magnitude in [1, 2). vgetexpps gives the unbiased exponent.
            // For positive normal values, these are the same as the results of the bit operations below.
            // The AVX-512 Pow path also uses this path for zero, subnormal, infinite and NaN values. vgetexpps gives negative
            // infinity for zero, positive infinity for infinity and the exact exponent of a subnormal value. NaN stays NaN.
            return Log2Mantissa(Avx512F.VL.GetMantissa(value, 0x04)) + Avx512F.VL.GetExponent(value);
        }

        // The binary32 exponent field is in bits 23 to 30, with a bias of 127. The mantissa field is in bits 0 to 22.
        // The exponent field of one replaces the exponent field. Then the mantissa is in [1, 2).
        Vector128<int> bits = value.AsInt32();
        Vector128<float> exponent = Vector128.ConvertToSingle(Vector128.ShiftRightArithmetic(bits, 23) - Vector128.Create(127));
        Vector128<float> mantissa = ((bits & Vector128.Create(0x007FFFFF)) | Vector128.Create(0x3F800000)).AsSingle();

        // log2(value) = exponent + log2(mantissa).
        return Log2Mantissa(mantissa) + exponent;
    }

    /// <summary>
    /// Raises nonnegative values to a nonzero power with single-precision SIMD log2 and exp2 approximations.
    /// Infinite and NaN exponents give the IEEE results.
    /// </summary>
    /// <param name="value">The nonnegative bases.</param>
    /// <param name="exponent">The nonzero exponent shared by every component.</param>
    /// <returns>The powers in the original lane order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Pow(Vector128<float> value, float exponent)
    {
        if (!float.IsFinite(exponent))
        {
            // An infinite power depends only on whether the base is below, equal to or above one. Thus no lane needs a
            // logarithm, and the Log2 error cannot move a base near one to the wrong side of one. A negative infinite
            // exponent reverses zero and infinity.
            Vector128<float> below = Vector128.Create(exponent < 0F ? float.PositiveInfinity : 0F);
            Vector128<float> above = Vector128.Create(exponent < 0F ? 0F : float.PositiveInfinity);
            Vector128<float> special = Vector128.ConditionalSelect(Vector128.LessThan(value, Vector128<float>.One), below, above);

            // NaN bases stay NaN. A NaN exponent gives NaN for all other bases. One gives one for all exponents, NaN included.
            special = Vector128.ConditionalSelect(Vector128.Equals(value, value), special, value);
            if (float.IsNaN(exponent))
            {
                special = Vector128.Create(exponent);
            }

            return Vector128.ConditionalSelect(Vector128.Equals(value, Vector128<float>.One), Vector128<float>.One, special);
        }

        if (Avx512DQ.VL.IsSupported)
        {
            // Log2 gives negative infinity for zero, positive infinity for infinity and NaN for NaN. It also gives the
            // logarithms of subnormal values. Exp2 then applies the IEEE results for a nonzero finite exponent.
            // The logarithm of one is exactly zero, and 2^0 is exactly one.
            return Exp2(Log2(value) * Vector128.Create(exponent));
        }

        const uint smallestNormalBits = 0x00800000;
        const float subnormalScale = 1 << 24;

        // Exponent zero is handled before this helper. Other powers of zero give zero or positive infinity.
        float zeroResult = exponent < 0F ? float.PositiveInfinity : 0F;

        // The fast path takes the bases in [2^-whole, 2^whole). The base-two logarithm of such a base is in [-whole, whole],
        // within the Log2 error. whole * |exponent| is at most 124, so the Exp2 input is in [-125, 125]. For that input,
        // Exp2Normal gives the Exp2 result, and the fast path needs no other test. whole is at most 126, so each base is
        // positive and normal.
        // The binary32 exponent field of the exponent gives a power of two 2^k more than |exponent|. Then 124 / 2^k is less
        // than 124 / |exponent|, and integer shifts give it without a division. Shift counts of 7 or more give 0 or 126.
        int k = ((BitConverter.SingleToInt32Bits(exponent) >> 23) & 0xFF) - 126;
        int whole = k >= 0 ? 124 >> Math.Min(k, 7) : Math.Min(124 << Math.Min(-k, 7), 126);
        uint lowerBits = (uint)(127 - whole) << 23;
        uint rangeBits = ((uint)(127 + whole) << 23) - lowerBits;

        // A subtraction of the lower bound moves the range to [0, rangeBits) as unsigned integers.
        // Zero, subnormal, infinite, NaN, negative and large bases are outside this range.
        // Black pixels make zero frequent. Thus the fast path also accepts zero lanes.
        // One test for each block selects the fast path. Ordinary lanes use the same arithmetic on the two paths.
        Vector128<float> zero = Vector128.Equals(value, Vector128<float>.Zero);
        Vector128<uint> ordinary = Vector128.LessThan(value.AsUInt32() - Vector128.Create(lowerBits), Vector128.Create(rangeBits));
        if ((ordinary | zero.AsUInt32()) == Vector128<uint>.AllBitsSet)
        {
            // The Exp2Normal result of a zero lane has no meaning, because its product can be outside [-125, 125].
            // The selection replaces that result. A lane does not change the result of another lane.
            Vector128<float> power = Exp2Normal(Log2(value) * Vector128.Create(exponent));
            return Vector128.ConditionalSelect(zero, Vector128.Create(zeroResult), power);
        }

        // Zero lanes use one as the logarithm input. A multiplication by 2^24 makes positive subnormal inputs normal.
        // The exponent bias of a subnormal lane also removes the scale exponent 24. Thus the logarithm adds the mantissa
        // logarithm and the exponent with one rounding, as the AVX-512 path does. For a normal lane, the logarithm is equal to Log2.
        Vector128<float> normalized = Vector128.ConditionalSelect(zero, Vector128<float>.One, value);
        Vector128<uint> small = Vector128.LessThan(normalized.AsUInt32(), Vector128.Create(smallestNormalBits));
        normalized = Vector128.ConditionalSelect(small.AsSingle(), normalized * Vector128.Create(subnormalScale), normalized);
        Vector128<int> bits = normalized.AsInt32();
        Vector128<int> bias = Vector128.ConditionalSelect(small.AsInt32(), Vector128.Create(151), Vector128.Create(127));
        Vector128<float> mantissa = ((bits & Vector128.Create(0x007FFFFF)) | Vector128.Create(0x3F800000)).AsSingle();
        Vector128<float> logarithm = Log2Mantissa(mantissa) + Vector128.ConvertToSingle(Vector128.ShiftRightArithmetic(bits, 23) - bias);

        // Exp2 applies its own special handling to the large logarithm products.
        Vector128<float> result = Exp2(logarithm * Vector128.Create(exponent));
        result = Vector128.ConditionalSelect(zero, Vector128.Create(zeroResult), result);

        float infinityResult = exponent < 0F ? 0F : float.PositiveInfinity;
        Vector128<float> infinity = Vector128.Equals(value, Vector128.Create(float.PositiveInfinity));
        result = Vector128.ConditionalSelect(infinity, Vector128.Create(infinityResult), result);

        // These selections also prevent a change to the calculation of an ordinary lane by a special lane next to it.
        return Vector128.ConditionalSelect(Vector128.Equals(value, value), result, value);
    }

    /// <summary>
    /// Approximates base-two exponentials for the <see cref="Exp2(Vector128{float})"/> and
    /// <see cref="Pow(Vector128{float}, float)"/> paths without the AVX-512 instructions.
    /// </summary>
    /// <param name="value">The binary exponents, in [-125, 125].</param>
    /// <returns>The approximate powers of two. Each result is normal.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Exp2Normal(Vector128<float> value)
    {
        // Numerics.Exp2RoundingBias splits each exponent into an integer and a fraction in [-1/2, 1/2], as Numerics.Exp2 does.
        Vector128<float> sum = value + Vector128.Create(Numerics.Exp2RoundingBias);
        Vector128<float> fraction = value - (sum - Vector128.Create(Numerics.Exp2RoundingBias));

        // The bits of the sum are the bits of the rounding bias plus the integer. A left shift by 23 moves the integer to the
        // exponent field and removes the bits of the rounding bias. The integer addition then multiplies 2^fraction by 2^integer.
        // The integer is from -125 to 125, and 2^fraction is approximately in [2^-0.5, 2^0.5]. Thus the result is normal.
        return (Exp2Fraction(fraction).AsInt32() + Vector128.ShiftLeft(sum.AsInt32(), 23)).AsSingle();
    }

    /// <summary>
    /// Approximates 2^fraction for the <see cref="Exp2(Vector128{float})"/> paths.
    /// </summary>
    /// <param name="fraction">The fractions in [-1/2, 1/2].</param>
    /// <returns>The approximate powers of two.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Exp2Fraction(Vector128<float> fraction)
    {
        // N(f) / N(-f) is the (2,2) rational approximation of 2^f that Numerics.Exp2A describes. The operations and their order
        // are the same as in Numerics.Exp2. Thus each lane is equal to the scalar result.
        Vector128<float> numerator = Vector128.MultiplyAddEstimate(Vector128.Create(Numerics.Exp2B), fraction, Vector128.Create(Numerics.Exp2A));
        numerator = Vector128.MultiplyAddEstimate(numerator, fraction, Vector128<float>.One);
        Vector128<float> denominator = Vector128.MultiplyAddEstimate(Vector128.Create(Numerics.Exp2DenominatorSlope), fraction, numerator);
        return numerator / denominator;
    }

    /// <summary>
    /// Approximates log2(mantissa) for the <see cref="Log2(Vector128{float})"/> paths.
    /// </summary>
    /// <param name="mantissa">The mantissas in [1, 2).</param>
    /// <returns>The approximate logarithms. One gives exactly zero.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Log2Mantissa(Vector128<float> mantissa)
    {
        // P(m) / Q(m) is the (3,2) rational approximation of log2(m) that Numerics.Log2P3 describes. Horner's scheme starts
        // from the highest coefficient. The operations and their order are the same as in Numerics.Log2. Thus each lane is
        // equal to the scalar result.
        Vector128<float> numerator = Vector128.MultiplyAddEstimate(Vector128.Create(Numerics.Log2P3), mantissa, Vector128.Create(Numerics.Log2P2));
        numerator = Vector128.MultiplyAddEstimate(numerator, mantissa, Vector128.Create(Numerics.Log2P1));
        numerator = Vector128.MultiplyAddEstimate(numerator, mantissa, Vector128.Create(Numerics.Log2P0));
        Vector128<float> denominator = Vector128.MultiplyAddEstimate(mantissa + Vector128.Create(Numerics.Log2Q1), mantissa, Vector128.Create(Numerics.Log2Q0));
        return numerator / denominator;
    }

    /// <summary>
    /// Average packed unsigned 8-bit integers in <paramref name="left"/> and <paramref name="right"/>, and store the results.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed unsigned 8-bit integers to average.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed unsigned 8-bit integers to average.
    /// </param>
    /// <returns>
    /// A vector containing the average of the packed unsigned 8-bit integers
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Average(Vector128<byte> left, Vector128<byte> right)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.Average(left, right);
        }

        if (AdvSimd.IsSupported)
        {
            return AdvSimd.FusedAddRoundedHalving(left, right);
        }

        // Account for potential 9th bit to ensure correct rounded result.
        return Vector128.Narrow(
            (Vector128.WidenLower(left) + Vector128.WidenLower(right) + Vector128<ushort>.One) >> 1,
            (Vector128.WidenUpper(left) + Vector128.WidenUpper(right) + Vector128<ushort>.One) >> 1);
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
    /// A vector containing (<paramref name="left"/> + <paramref name="right"/>) &gt;&gt; 1 in each of its 16 lanes.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> AverageRoundDown(Vector128<byte> left, Vector128<byte> right)
    {
        if (Sse2.IsSupported)
        {
            // PAVGB rounds up. The complement of both inputs and of the result gives the average rounded down:
            // 255 - ((255 - a) + (255 - b) + 1) / 2, rounded down, is (a + b) / 2, rounded down.
            return ~Sse2.Average(~left, ~right);
        }

        if (AdvSimd.IsSupported)
        {
            // The halving add of ARM rounds down.
            return AdvSimd.FusedAddHalving(left, right);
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
    /// A vector containing (<paramref name="left"/> + <paramref name="right"/>) / 2, rounded toward zero, in each of its 4 lanes.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> AverageRoundToZero(Vector128<int> left, Vector128<int> right)
    {
        // (a & b) + ((a ^ b) >> 1) equals (a + b) >> 1, rounded down, without a 33-bit sum:
        // a + b = 2 * (a & b) + (a ^ b), and the arithmetic shift keeps the sign.
        Vector128<int> difference = left ^ right;
        Vector128<int> floor = (left & right) + (difference >> 1);

        // Division rounds toward zero, so a negative floor of an odd sum is one too low.
        // floor >>> 31 is one only when the floor is negative, and bit zero of a ^ b is one only when the sum is odd.
        return floor + (difference & (floor >>> 31));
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
    /// A vector containing (<paramref name="left"/> + <paramref name="right"/> + 1) &gt;&gt; 1 in each of its 8 lanes.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ushort> Average(Vector128<ushort> left, Vector128<ushort> right)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.Average(left, right);
        }

        if (AdvSimd.IsSupported)
        {
            return AdvSimd.FusedAddRoundedHalving(left, right);
        }

        // (a | b) - ((a ^ b) >> 1) equals (a + b + 1) >> 1 without the carry into a wider lane:
        // a + b = 2 * (a & b) + (a ^ b), and the shared and differing bits round up together.
        return (left | right) - ((left ^ right) >>> 1);
    }

    /// <summary>
    /// Selects each byte from <paramref name="right"/> where the high bit of the matching <paramref name="mask"/> byte
    /// is set, and from <paramref name="left"/> where it is clear.
    /// </summary>
    /// <param name="left">The bytes selected where the high bit of the mask byte is clear.</param>
    /// <param name="right">The bytes selected where the high bit of the mask byte is set.</param>
    /// <param name="mask">The selection mask. Only the high bit of each byte is used.</param>
    /// <returns>The selected bytes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> BlendVariable(Vector128<byte> left, Vector128<byte> right, Vector128<byte> mask)
    {
        if (Sse41.IsSupported)
        {
            return Sse41.BlendVariable(left, right, mask);
        }

        // ConditionalSelect selects bit by bit. A signed compare with zero sets all bits of each byte that has its
        // high bit set, so the bitwise select then works on whole bytes. The compare is pcmpgtb on SSE2 and cmlt on Arm.
        Vector128<byte> selectRight = Vector128.LessThan(mask.AsSByte(), Vector128<sbyte>.Zero).AsByte();
        return Vector128.ConditionalSelect(selectRight, right, left);
    }

    /// <summary>
    /// Creates a new vector by selecting values from an input vector using the control.
    /// </summary>
    /// <param name="vector">The input vector from which values are selected.</param>
    /// <param name="control">The shuffle control byte.</param>
    /// <returns>The <see cref="Vector128{Single}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> ShuffleNative(Vector128<float> vector, [ConstantExpected] byte control)
    {
        if (Sse.IsSupported)
        {
            return Sse.Shuffle(vector, vector, control);
        }

        // Don't use InverseMMShuffle here as we want to avoid the cast.
        Vector128<int> indices = Vector128.Create(
            control & 0x3,
            (control >> 2) & 0x3,
            (control >> 4) & 0x3,
            (control >> 6) & 0x3);

        return Vector128.ShuffleNative(vector, indices);
    }

    /// <summary>
    /// Creates a new vector by selecting values from an input vector using the control.
    /// </summary>
    /// <param name="vector">The input vector from which values are selected.</param>
    /// <param name="control">The shuffle control byte.</param>
    /// <returns>The <see cref="Vector128{Single}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> ShuffleNative(Vector128<int> vector, [ConstantExpected] byte control)
    {
        // Don't use InverseMMShuffle here as we want to avoid the cast.
        Vector128<int> indices = Vector128.Create(
            control & 0x3,
            (control >> 2) & 0x3,
            (control >> 4) & 0x3,
            (control >> 6) & 0x3);

        return Vector128.ShuffleNative(vector, indices);
    }

    /// <summary>
    /// Shuffle 16-bit integers in the high 64 bits of <paramref name="value"/> using the control in <paramref name="control"/>.
    /// Store the results in the high 64 bits of the destination, with the low 64 bits being copied from <paramref name="value"/>.
    /// </summary>
    /// <param name="value">The input vector containing packed 16-bit integers to shuffle.</param>
    /// <param name="control">The shuffle control byte.</param>
    /// <returns>
    /// A vector containing the shuffled 16-bit integers in the high 64 bits, with the low 64 bits copied from <paramref name="value"/>.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> ShuffleHigh(Vector128<short> value, [ConstantExpected] byte control)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.ShuffleHigh(value, control);
        }

        // Don't use InverseMMShuffle here as we want to avoid the cast.
        Vector128<short> indices = Vector128.Create(
           0,
           1,
           2,
           3,
           (short)((control & 0x3) + 4),
           (short)(((control >> 2) & 0x3) + 4),
           (short)(((control >> 4) & 0x3) + 4),
           (short)(((control >> 6) & 0x3) + 4));

        return Vector128.ShuffleNative(value, indices);
    }

    /// <summary>
    /// Shuffle 16-bit integers in the low 64 bits of <paramref name="value"/> using the control in <paramref name="control"/>.
    /// Store the results in the low 64 bits of the destination, with the high 64 bits being copied from <paramref name="value"/>.
    /// </summary>
    /// <param name="value">The input vector containing packed 16-bit integers to shuffle.</param>
    /// <param name="control">The shuffle control byte.</param>
    /// <returns>
    /// A vector containing the shuffled 16-bit integers in the low 64 bits, with the high 64 bits copied from <paramref name="value"/>.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> ShuffleLow(Vector128<short> value, [ConstantExpected] byte control)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.ShuffleLow(value, control);
        }

        // Don't use InverseMMShuffle here as we want to avoid the cast.
        Vector128<short> indices = Vector128.Create(
           (short)(control & 0x3),
           (short)((control >> 2) & 0x3),
           (short)((control >> 4) & 0x3),
           (short)((control >> 6) & 0x3),
           4,
           5,
           6,
           7);

        return Vector128.ShuffleNative(value, indices);
    }

    /// <summary>
    /// Counts leading zero bits independently in four unsigned 32-bit lanes.
    /// </summary>
    /// <param name="value">The four unsigned words.</param>
    /// <returns>The zero count of each lane, from zero through 32. A zero input has 32 leading zero bits.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<uint> LeadingZeroCount(Vector128<uint> value)
    {
        if (Avx512CD.VL.IsSupported)
        {
            return Avx512CD.VL.LeadingZeroCount(value);
        }

        if (AdvSimd.IsSupported)
        {
            return AdvSimd.LeadingZeroCount(value);
        }

        // Build the four counts directly. No temporary span or wider vector is needed.
        return Vector128.Create(
            (uint)BitOperations.LeadingZeroCount(value.GetElement(0)),
            (uint)BitOperations.LeadingZeroCount(value.GetElement(1)),
            (uint)BitOperations.LeadingZeroCount(value.GetElement(2)),
            (uint)BitOperations.LeadingZeroCount(value.GetElement(3)));
    }

    /// <summary>
    /// Shifts four unsigned 32-bit lanes right by their corresponding lane counts, inserting zero bits.
    /// </summary>
    /// <param name="value">The four unsigned words.</param>
    /// <param name="count">The per-lane shift counts. Each count must be from zero through 31.</param>
    /// <returns>The shifted unsigned words in the same lane order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<uint> ShiftRightLogicalVariable(Vector128<uint> value, Vector128<uint> count)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.ShiftRightLogicalVariable(value, count);
        }

        if (AdvSimd.IsSupported)
        {
            // ARM logical shifts use signed counts: negative counts shift right. The caller's 0..31
            // bound keeps negation exact and matches AVX2 and the scalar unsigned right-shift semantics.
            return AdvSimd.ShiftLogical(value, -count.AsInt32());
        }

        return Vector128.Create(
            value.GetElement(0) >> (int)count.GetElement(0),
            value.GetElement(1) >> (int)count.GetElement(1),
            value.GetElement(2) >> (int)count.GetElement(2),
            value.GetElement(3) >> (int)count.GetElement(3));
    }

    /// <summary>
    /// Shifts four unsigned 32-bit lanes left by their corresponding lane counts, inserting zero bits.
    /// </summary>
    /// <param name="value">The four unsigned words.</param>
    /// <param name="count">The per-lane shift counts. Each count must be from zero through 31.</param>
    /// <returns>The shifted unsigned words in the same lane order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<uint> ShiftLeftLogicalVariable(Vector128<uint> value, Vector128<uint> count)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.ShiftLeftLogicalVariable(value, count);
        }

        if (AdvSimd.IsSupported)
        {
            // ARM logical shifts use signed counts: positive counts shift left. The 0..31 bound keeps the reinterpretation exact.
            return AdvSimd.ShiftLogical(value, count.AsInt32());
        }

        if (Sse41.IsSupported)
        {
            // A left shift by n is a product with 2^n. The float with the biased exponent n + 127 is 2^n, and the truncating conversion
            // gives it as an int lane. For n = 31 the conversion overflows to 0x80000000, which is 2^31 as an unsigned lane.
            Vector128<int> power = Sse2.ConvertToVector128Int32WithTruncation(((count + Vector128.Create(127U)) << 23).AsSingle());
            return Sse41.MultiplyLow(value, power.AsUInt32());
        }

        return Vector128.Create(
            value.GetElement(0) << (int)count.GetElement(0),
            value.GetElement(1) << (int)count.GetElement(1),
            value.GetElement(2) << (int)count.GetElement(2),
            value.GetElement(3) << (int)count.GetElement(3));
    }

    /// <summary>
    /// Shifts two unsigned 64-bit lanes left by their corresponding lane counts, inserting zero bits.
    /// </summary>
    /// <param name="value">The two unsigned 64-bit words.</param>
    /// <param name="count">The per-lane shift counts. Each count must be from zero through 63.</param>
    /// <returns>The shifted unsigned 64-bit words in the same lane order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ulong> ShiftLeftLogicalVariable(Vector128<ulong> value, Vector128<ulong> count)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.ShiftLeftLogicalVariable(value, count);
        }

        if (AdvSimd.IsSupported)
        {
            // ARM logical shifts use signed counts: positive counts shift left. The 0..63 bound keeps the reinterpretation exact.
            return AdvSimd.ShiftLogical(value, count.AsInt64());
        }

        if (Sse2.IsSupported)
        {
            // SSE2 shifts both lanes by the low count. Shift once by each count, then take the low lane of the first result and the
            // high lane of the second.
            Vector128<ulong> low = Sse2.ShiftLeftLogical(value, count);
            Vector128<ulong> high = Sse2.ShiftLeftLogical(value, Sse2.UnpackHigh(count, count));
            return Sse2.Shuffle(low.AsDouble(), high.AsDouble(), 0b10).AsUInt64();
        }

        return Vector128.Create(value.GetElement(0) << (int)count.GetElement(0), value.GetElement(1) << (int)count.GetElement(1));
    }

    /// <summary>
    /// Shifts a 128-bit value right by a specified number of bytes while shifting in zeros.
    /// </summary>
    /// <param name="value">The value to shift.</param>
    /// <param name="numBytes">The number of bytes to shift by.</param>
    /// <returns>The <see cref="Vector128{Byte}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> ShiftRightBytesInVector(Vector128<byte> value, [ConstantExpected(Max = (byte)15)] byte numBytes)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.ShiftRightLogical128BitLane(value, numBytes);
        }

        if (AdvSimd.IsSupported)
        {
            return AdvSimd.ExtractVector128(value, Vector128<byte>.Zero, numBytes);
        }

        return Vector128.Shuffle(value, Vector128.Create((byte)0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15) + Vector128.Create(numBytes));
    }

    /// <summary>
    /// Shifts a 128-bit value left by a specified number of bytes while shifting in zeros.
    /// </summary>
    /// <param name="value">The value to shift.</param>
    /// <param name="numBytes">The number of bytes to shift by.</param>
    /// <returns>The <see cref="Vector128{Byte}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> ShiftLeftBytesInVector(Vector128<byte> value, [ConstantExpected(Max = (byte)15)] byte numBytes)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.ShiftLeftLogical128BitLane(value, numBytes);
        }

        if (AdvSimd.IsSupported)
        {
#pragma warning disable CA1857 // A constant is expected for the parameter
            return AdvSimd.ExtractVector128(Vector128<byte>.Zero, value, (byte)(Vector128<byte>.Count - numBytes));
#pragma warning restore CA1857 // A constant is expected for the parameter
        }

        return Vector128.Shuffle(value, Vector128.Create((byte)0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15) - Vector128.Create(numBytes));
    }

    /// <summary>
    /// Right aligns elements of two source 128-bit values depending on bits in a mask.
    /// </summary>
    /// <param name="left">The left hand source vector.</param>
    /// <param name="right">The right hand source vector.</param>
    /// <param name="mask">An 8-bit mask used for the operation.</param>
    /// <returns>The <see cref="Vector128{Byte}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> AlignRight(Vector128<byte> left, Vector128<byte> right, [ConstantExpected(Max = (byte)15)] byte mask)
    {
        if (Ssse3.IsSupported)
        {
            return Ssse3.AlignRight(left, right, mask);
        }

        if (AdvSimd.IsSupported)
        {
            return AdvSimd.ExtractVector128(right, left, mask);
        }

#pragma warning disable CA1857 // A constant is expected for the parameter
        return ShiftLeftBytesInVector(left, (byte)(Vector128<byte>.Count - mask)) | ShiftRightBytesInVector(right, mask);
#pragma warning restore CA1857 // A constant is expected for the parameter
    }

    /// <summary>
    /// Divides each lane by the divisor with the reciprocal in two parts: <c>FusedMultiplyAdd(value, high, value * low)</c>.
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
    /// The multiply and the FMA cost less than a vector division. Without a hardware FMA, the vector FMA runs one lane at a time
    /// in software. Thus, the method then divides.
    /// </para>
    /// </remarks>
    /// <param name="value">The values to divide.</param>
    /// <param name="divisor">The divisor in each lane.</param>
    /// <param name="high">The high part of the reciprocal of the divisor, in each lane.</param>
    /// <param name="low">The low part of the reciprocal of the divisor, in each lane.</param>
    /// <returns>The values divided by the divisor.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> DivideByReciprocalParts(
        Vector128<float> value,
        Vector128<float> divisor,
        Vector128<float> high,
        Vector128<float> low)
    {
        if (Fma.IsSupported || AdvSimd.IsSupported)
        {
            return Vector128.FusedMultiplyAdd(value, high, value * low);
        }

        return value / divisor;
    }

    /// <summary>
    /// Divides each double lane of <paramref name="value"/> by the constant divisor using two parts of its reciprocal.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="Numerics.GetReciprocalParts(double, out double, out double)"/> supplies <paramref name="high"/> and
    /// <paramref name="low"/>. The sum of <paramref name="high"/> and <paramref name="low"/> represents the reciprocal to
    /// about 106 significant bits, and the FMA rounds once.
    /// </para>
    /// <para>
    /// The multiply and the FMA cost less than a vector division. Without a hardware double FMA, the vector FMA runs one
    /// lane at a time in software, so this method divides directly.
    /// </para>
    /// </remarks>
    /// <param name="value">The values to divide.</param>
    /// <param name="divisor">The divisor in each lane.</param>
    /// <param name="high">The high part of the reciprocal of the divisor, in each lane.</param>
    /// <param name="low">The low part of the reciprocal of the divisor, in each lane.</param>
    /// <returns>The values divided by the divisor.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<double> DivideByReciprocalParts(
        Vector128<double> value,
        Vector128<double> divisor,
        Vector128<double> high,
        Vector128<double> low)
    {
        if (Fma.IsSupported || AdvSimd.Arm64.IsSupported)
        {
            return Vector128.FusedMultiplyAdd(value, high, value * low);
        }

        return value / divisor;
    }

    /// <summary>
    /// Performs a conversion from a 128-bit vector of 4 single-precision floating-point values to a 128-bit vector of 4 signed 32-bit integer values.
    /// Rounding is equivalent to <see cref="MidpointRounding.ToEven"/>.
    /// </summary>
    /// <param name="vector">The value to convert.</param>
    /// <returns>The <see cref="Vector128{Int32}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> ConvertToInt32RoundToEven(Vector128<float> vector)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.ConvertToVector128Int32(vector);
        }

        if (AdvSimd.IsSupported)
        {
            return AdvSimd.ConvertToInt32RoundToEven(vector);
        }

        if (PackedSimd.IsSupported)
        {
            return PackedSimd.ConvertToInt32Saturate(PackedSimd.RoundToNearest(vector));
        }

        Vector128<float> sign = vector & Vector128.Create(-0F);
        Vector128<float> val_2p23_f32 = sign | Vector128.Create(8388608F);

        val_2p23_f32 = (vector + val_2p23_f32) - val_2p23_f32;
        return Vector128.ConvertToInt32(val_2p23_f32 | sign);
    }

    /// <summary>
    /// Converts all values in <paramref name="vector"/> to signed 32-bit integers, rounding midpoint values away from zero.
    /// </summary>
    /// <param name="vector">The values to convert.</param>
    /// <returns>The converted integer values.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> ConvertToInt32RoundAwayFromZero(Vector128<float> vector)
    {
        if (Sse2.IsSupported)
        {
            // The x86 conversion truncates, so adding one half with each lane's sign implements round-to-nearest with midpoint values away from zero.
            Vector128<float> x86Adjustment = Vector128.Create(.5F) | (vector & Vector128.Create(-0F));
            return Sse2.ConvertToVector128Int32WithTruncation(vector + x86Adjustment);
        }

        if (AdvSimd.IsSupported)
        {
            return AdvSimd.ConvertToInt32RoundAwayFromZero(vector);
        }

        Vector128<float> sign = vector & Vector128.Create(-0F);
        Vector128<float> fallbackAdjustment = Vector128.Create(.5F) | sign;
        return Vector128.ConvertToInt32(vector + fallbackAdjustment);
    }

    /// <summary>
    /// Packs signed 16-bit integers to unsigned 8-bit integers and saturates.
    /// </summary>
    /// <param name="left">The left hand source vector.</param>
    /// <param name="right">The right hand source vector.</param>
    /// <returns>The <see cref="Vector128{Int16}"/>.</returns>
    public static Vector128<byte> PackUnsignedSaturate(Vector128<short> left, Vector128<short> right)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.PackUnsignedSaturate(left, right);
        }

        if (AdvSimd.IsSupported)
        {
            return AdvSimd.ExtractNarrowingSaturateUnsignedUpper(AdvSimd.ExtractNarrowingSaturateUnsignedLower(left), right);
        }

        if (PackedSimd.IsSupported)
        {
            return PackedSimd.ConvertNarrowingSaturateUnsigned(left, right);
        }

        Vector128<short> min = Vector128.Create((short)byte.MinValue);
        Vector128<short> max = Vector128.Create((short)byte.MaxValue);
        Vector128<ushort> lefClamped = Vector128.Clamp(left, min, max).AsUInt16();
        Vector128<ushort> rightClamped = Vector128.Clamp(right, min, max).AsUInt16();
        return Vector128.Narrow(lefClamped, rightClamped);
    }

    /// <summary>
    /// Packs signed 32-bit integers to unsigned 16-bit integers and saturates.
    /// </summary>
    /// <param name="left">The left hand source vector.</param>
    /// <param name="right">The right hand source vector.</param>
    /// <returns>The <see cref="Vector128{UInt16}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ushort> PackUnsignedSaturate(Vector128<int> left, Vector128<int> right)
    {
        if (Sse41.IsSupported)
        {
            return Sse41.PackUnsignedSaturate(left, right);
        }

        if (AdvSimd.IsSupported)
        {
            return AdvSimd.ExtractNarrowingSaturateUnsignedUpper(AdvSimd.ExtractNarrowingSaturateUnsignedLower(left), right);
        }

        if (PackedSimd.IsSupported)
        {
            return PackedSimd.ConvertNarrowingSaturateUnsigned(left, right);
        }

        Vector128<int> min = Vector128.Create((int)ushort.MinValue);
        Vector128<int> max = Vector128.Create((int)ushort.MaxValue);
        Vector128<uint> lefClamped = Vector128.Clamp(left, min, max).AsUInt32();
        Vector128<uint> rightClamped = Vector128.Clamp(right, min, max).AsUInt32();
        return Vector128.Narrow(lefClamped, rightClamped);
    }

    /// <summary>
    /// Gets the sum of the absolute differences of bytes 0 to 7 of <paramref name="left"/> and <paramref name="right"/> in 32-bit lane 0.
    /// The other lanes are not defined.
    /// </summary>
    /// <remarks>
    /// The sum is at most 2040, so it also fits a signed 32-bit compare. On x64 the sum is one PSADBW, which gives the sum of each 8-byte half. On Arm64,
    /// three widening pairwise adds fold the 8 differences into 64-bit lane 0.
    /// </remarks>
    /// <param name="left">The first vector.</param>
    /// <param name="right">The second vector.</param>
    /// <returns>A vector with the sum in 32-bit lane 0.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<uint> SumAbsoluteDifferencesLow(Vector128<byte> left, Vector128<byte> right)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.SumAbsoluteDifferences(left, right).AsUInt32();
        }

        if (AdvSimd.IsSupported)
        {
            Vector128<ushort> pairs = AdvSimd.AddPairwiseWidening(AdvSimd.AbsoluteDifference(left, right));
            return AdvSimd.AddPairwiseWidening(AdvSimd.AddPairwiseWidening(pairs)).AsUInt32();
        }

        // Unsigned lanes make the absolute difference the larger value minus the smaller one, so the subtraction cannot wrap.
        Vector128<byte> difference = Vector128.Max(left, right) - Vector128.Min(left, right);
        ulong low = difference.AsUInt64().ToScalar();
        uint sum = 0;
        for (int i = 0; i < 8; i++)
        {
            sum += (uint)(low >> (8 * i)) & 0xff;
        }

        return Vector128.CreateScalar(sum);
    }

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
    /// A vector whose lanes together hold <paramref name="accumulator"/> plus the sixteen absolute differences
    /// </returns>
    /// <remarks>
    /// The spread of the sums across the lanes is not defined, because each platform keeps the grouping
    /// that its own instruction produces. Only the total across all lanes is defined, so the caller must
    /// reduce the result with a horizontal sum and must not read one lane on its own. A lane holds a
    /// 32-bit total, so it cannot overflow until more than sixteen million samples are added to it.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<uint> SumAbsoluteDifferences(Vector128<byte> left, Vector128<byte> right, Vector128<uint> accumulator)
    {
        if (Sse2.IsSupported)
        {
            // The instruction puts the two eight-byte totals in 16-bit lanes 0 and 4, which are 32-bit
            // lanes 0 and 2, and leaves the rest zero.
            return accumulator + Sse2.SumAbsoluteDifferences(left, right).AsUInt32();
        }

        if (AdvSimd.IsSupported)
        {
            // Two widening pairwise adds fold the sixteen 8-bit differences into four 32-bit lanes.
            Vector128<ushort> pairs = AdvSimd.AddPairwiseWidening(AdvSimd.AbsoluteDifference(left, right));
            return accumulator + AdvSimd.AddPairwiseWidening(pairs);
        }

        // Unsigned lanes make the absolute difference the larger value minus the smaller one, so the
        // subtraction needs no widening and cannot wrap.
        Vector128<byte> difference = Vector128.Max(left, right) - Vector128.Min(left, right);
        (Vector128<ushort> lower, Vector128<ushort> upper) = Vector128.Widen(difference);
        (Vector128<uint> first, Vector128<uint> second) = Vector128.Widen(lower);
        (Vector128<uint> third, Vector128<uint> fourth) = Vector128.Widen(upper);
        return accumulator + first + second + third + fourth;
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
    public static Vector128<int> MultiplyAddAdjacent(Vector128<short> left, Vector128<short> right)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.MultiplyAddAdjacent(left, right);
        }

        if (AdvSimd.IsSupported)
        {
            Vector128<int> prodLo = AdvSimd.MultiplyWideningLower(left.GetLower(), right.GetLower());
            Vector128<int> prodHi = AdvSimd.MultiplyWideningUpper(left, right);

            if (AdvSimd.Arm64.IsSupported)
            {
                return AdvSimd.Arm64.AddPairwise(prodLo, prodHi);
            }

            Vector64<int> v0 = AdvSimd.AddPairwise(prodLo.GetLower(), prodLo.GetUpper());
            Vector64<int> v1 = AdvSimd.AddPairwise(prodHi.GetLower(), prodHi.GetUpper());
            return Vector128.Create(v0, v1);
        }

        {
            // Widen each half of the short vectors into two int vectors
            (Vector128<int> leftLo, Vector128<int> leftHi) = Vector128.Widen(left);
            (Vector128<int> rightLo, Vector128<int> rightHi) = Vector128.Widen(right);

            // Elementwise multiply: each int lane now holds the full 32-bit product
            Vector128<int> prodLo = leftLo * rightLo;
            Vector128<int> prodHi = leftHi * rightHi;

            // Extract the low and high parts of the products shuffling them to form a result we can add together.
            // Use out-of-bounds to zero out the unused lanes.
            Vector128<int> v0 = Vector128.Shuffle(prodLo, Vector128.Create(0, 2, 8, 8));
            Vector128<int> v1 = Vector128.Shuffle(prodHi, Vector128.Create(8, 8, 0, 2));
            Vector128<int> v2 = Vector128.Shuffle(prodLo, Vector128.Create(1, 3, 8, 8));
            Vector128<int> v3 = Vector128.Shuffle(prodHi, Vector128.Create(8, 8, 1, 3));

            return v0 + v1 + v2 + v3;
        }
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
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> MultiplyAddAdjacent(Vector128<byte> left, Vector128<sbyte> right)
    {
        if (Ssse3.IsSupported)
        {
            return Ssse3.MultiplyAddAdjacent(left, right);
        }

        // One product cannot leave a signed 16-bit lane, because the largest magnitude is 255 * -128,
        // so the widened multiply is exact. A pair sum can leave it, so the pairs are added in 32-bit
        // lanes and clamped before they narrow, which is the saturation the x86 instruction applies.
        (Vector128<ushort> leftLower, Vector128<ushort> leftUpper) = Vector128.Widen(left);
        (Vector128<short> rightLower, Vector128<short> rightUpper) = Vector128.Widen(right);
        (Vector128<int> lowerFirst, Vector128<int> lowerSecond) = Vector128.Widen(leftLower.AsInt16() * rightLower);
        (Vector128<int> upperFirst, Vector128<int> upperSecond) = Vector128.Widen(leftUpper.AsInt16() * rightUpper);

        Vector128<int> min = Vector128.Create((int)short.MinValue);
        Vector128<int> max = Vector128.Create((int)short.MaxValue);
        return Vector128.Narrow(
            Vector128.Clamp(HorizontalAdd(lowerFirst, lowerSecond), min, max),
            Vector128.Clamp(HorizontalAdd(upperFirst, upperSecond), min, max));
    }

    /// <summary>
    /// Horizontally add adjacent pairs of 32-bit integers in <paramref name="left"/> and <paramref name="right"/>, and
    /// pack the signed 32-bit results.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed signed 32-bit integers to add.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed signed 32-bit integers to add.
    /// </param>
    /// <returns>
    /// A vector containing the results of horizontally adding adjacent pairs of packed signed 32-bit integers
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> HorizontalAdd(Vector128<int> left, Vector128<int> right)
    {
        if (Ssse3.IsSupported)
        {
            return Ssse3.HorizontalAdd(left, right);
        }

        if (AdvSimd.Arm64.IsSupported)
        {
            return AdvSimd.Arm64.AddPairwise(left, right);
        }

        if (AdvSimd.IsSupported)
        {
            Vector64<int> leftPairs = AdvSimd.AddPairwise(left.GetLower(), left.GetUpper());
            Vector64<int> rightPairs = AdvSimd.AddPairwise(right.GetLower(), right.GetUpper());
            return Vector128.Create(leftPairs, rightPairs);
        }

        {
            // Gather the even and the odd lanes of each source into the half of the result that
            // source owns, then add. An out-of-range index zeroes the lanes the other source fills.
            Vector128<int> v0 = Vector128.Shuffle(left, Vector128.Create(0, 2, 8, 8));
            Vector128<int> v1 = Vector128.Shuffle(left, Vector128.Create(1, 3, 8, 8));
            Vector128<int> v2 = Vector128.Shuffle(right, Vector128.Create(8, 8, 0, 2));
            Vector128<int> v3 = Vector128.Shuffle(right, Vector128.Create(8, 8, 1, 3));

            return v0 + v1 + v2 + v3;
        }
    }

    /// <summary>
    /// Horizontally adds adjacent pairs of single-precision values in <paramref name="left"/> and
    /// <paramref name="right"/>.
    /// </summary>
    /// <param name="left">The vector whose pair sums fill the two lower lanes of the result.</param>
    /// <param name="right">The vector whose pair sums fill the two upper lanes of the result.</param>
    /// <returns>
    /// The vector (left[0] + left[1], left[2] + left[3], right[0] + right[1], right[2] + right[3]).
    /// </returns>
    /// <remarks>
    /// Each lane is one rounded addition of two adjacent values, so every path gives the same bits. The portable
    /// form gathers the even and the odd values of both sources and adds the two vectors once. It must not add a
    /// zero to a pair sum, because that would change a negative zero.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> HorizontalAdd(Vector128<float> left, Vector128<float> right)
    {
        if (Sse3.IsSupported)
        {
            return Sse3.HorizontalAdd(left, right);
        }

        if (AdvSimd.Arm64.IsSupported)
        {
            return AdvSimd.Arm64.AddPairwise(left, right);
        }

        if (AdvSimd.IsSupported)
        {
            Vector64<float> leftPairs = AdvSimd.AddPairwise(left.GetLower(), left.GetUpper());
            Vector64<float> rightPairs = AdvSimd.AddPairwise(right.GetLower(), right.GetUpper());
            return Vector128.Create(leftPairs, rightPairs);
        }

        // Each shuffle puts the even values of a source in its lower half and the odd values in its upper half.
        Vector128<float> leftSorted = Vector128.Shuffle(left, Vector128.Create(0, 2, 1, 3));
        Vector128<float> rightSorted = Vector128.Shuffle(right, Vector128.Create(0, 2, 1, 3));
        Vector128<float> even = Vector128.Create(leftSorted.GetLower(), rightSorted.GetLower());
        Vector128<float> odd = Vector128.Create(leftSorted.GetUpper(), rightSorted.GetUpper());
        return even + odd;
    }

    /// <summary>
    /// Packs signed 32-bit integers to signed 16-bit integers and saturates.
    /// </summary>
    /// <param name="left">The left hand source vector.</param>
    /// <param name="right">The right hand source vector.</param>
    /// <returns>The <see cref="Vector128{Int16}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> PackSignedSaturate(Vector128<int> left, Vector128<int> right)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.PackSignedSaturate(left, right);
        }

        if (AdvSimd.IsSupported)
        {
            Vector64<short> lower = AdvSimd.ExtractNarrowingSaturateLower(left);
            return AdvSimd.ExtractNarrowingSaturateUpper(lower, right);
        }

        Vector128<int> min = Vector128.Create((int)short.MinValue);
        Vector128<int> max = Vector128.Create((int)short.MaxValue);
        return Vector128.Narrow(Vector128.Clamp(left, min, max), Vector128.Clamp(right, min, max));
    }

    /// <summary>
    /// Widens sixteen unsigned bytes to four vectors of signed 32-bit integers, in source order.
    /// </summary>
    /// <remarks>Element j of vector k holds byte 4k + j.</remarks>
    /// <param name="value">The sixteen byte lanes.</param>
    /// <param name="v0">The values of bytes 0 to 3.</param>
    /// <param name="v1">The values of bytes 4 to 7.</param>
    /// <param name="v2">The values of bytes 8 to 11.</param>
    /// <param name="v3">The values of bytes 12 to 15.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Widen(
        Vector128<byte> value,
        out Vector128<int> v0,
        out Vector128<int> v1,
        out Vector128<int> v2,
        out Vector128<int> v3)
    {
        if (Sse41.IsSupported)
        {
            // pmovzxbd widens the four lowest bytes. A byte shift of 4, 8, or 12 moves the next group of four bytes to the lowest position.
            v0 = Sse41.ConvertToVector128Int32(value);
            v1 = Sse41.ConvertToVector128Int32(Sse2.ShiftRightLogical128BitLane(value, 4));
            v2 = Sse41.ConvertToVector128Int32(Sse2.ShiftRightLogical128BitLane(value, 8));
            v3 = Sse41.ConvertToVector128Int32(Sse2.ShiftRightLogical128BitLane(value, 12));
            return;
        }

        // Bytes widen to words, then words to 32-bit integers. On Arm64, the first step uses uxtl and uxtl2,
        // and the second step uses sxtl and sxtl2. Each word is in [0, 255]. Thus, the signed widening gives
        // the same values as an unsigned widening.
        (Vector128<ushort> lower, Vector128<ushort> upper) = Vector128.Widen(value);
        (v0, v1) = Vector128.Widen(lower.AsInt16());
        (v2, v3) = Vector128.Widen(upper.AsInt16());
    }

    /// <summary>
    /// Packs the low byte of each 32-bit lane into the first four bytes of a register.
    /// </summary>
    /// <remarks>
    /// Byte positions 0, 4, 8 and 12 hold the low bytes in input order.
    /// The shuffle repeats these four bytes in each 32-bit lane. It discards the high bits without saturation.
    /// </remarks>
    /// <param name="value">The four lanes. Only the low byte of each lane contributes to the result.</param>
    /// <returns>Four packed bytes repeated in each 32-bit lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> NarrowUInt32ToByte(Vector128<uint> value)
        => Vector128.ShuffleNative(value.AsByte(), Vector128.Create((byte)0, 4, 8, 12, 0, 4, 8, 12, 0, 4, 8, 12, 0, 4, 8, 12));

    /// <summary>
    /// Narrows four vectors of signed 32-bit integers to one vector of bytes, in source order, with unsigned saturation.
    /// </summary>
    /// <remarks>
    /// A negative value becomes 0, and a value above 255 becomes 255. Byte k holds element k % 4 of vector k / 4.
    /// The 128-bit packs keep the source order on every platform.
    /// </remarks>
    /// <param name="v0">The values for bytes 0 to 3.</param>
    /// <param name="v1">The values for bytes 4 to 7.</param>
    /// <param name="v2">The values for bytes 8 to 11.</param>
    /// <param name="v3">The values for bytes 12 to 15.</param>
    /// <returns>The <see cref="Vector128{Byte}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> NarrowToByteWithSaturation(Vector128<int> v0, Vector128<int> v1, Vector128<int> v2, Vector128<int> v3)
        => PackUnsignedSaturate(PackSignedSaturate(v0, v1), PackSignedSaturate(v2, v3));

    /// <summary>
    /// Packs signed 16-bit integers to signed 8-bit integers and saturates.
    /// </summary>
    /// <param name="left">The left hand source vector.</param>
    /// <param name="right">The right hand source vector.</param>
    /// <returns>The <see cref="Vector128{SByte}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<sbyte> PackSignedSaturate(Vector128<short> left, Vector128<short> right)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.PackSignedSaturate(left, right);
        }

        if (AdvSimd.IsSupported)
        {
            Vector64<sbyte> lower = AdvSimd.ExtractNarrowingSaturateLower(left);
            return AdvSimd.ExtractNarrowingSaturateUpper(lower, right);
        }

        Vector128<short> min = Vector128.Create((short)sbyte.MinValue);
        Vector128<short> max = Vector128.Create((short)sbyte.MaxValue);
        return Vector128.Narrow(Vector128.Clamp(left, min, max), Vector128.Clamp(right, min, max));
    }

    /// <summary>
    /// Multiplies packed signed 16-bit integers, keeping the high 17 bits, rounds, and packs the
    /// high 16 bits of each result.
    /// </summary>
    /// <param name="left">The left hand source vector.</param>
    /// <param name="right">The right hand source vector.</param>
    /// <returns>The <see cref="Vector128{Int16}"/>.</returns>
    /// <remarks>
    /// The rounding term is added at bit 14 and the sum shifts right by 15, which is what the x86
    /// instruction does. The product of two signed 16-bit values fits a 32-bit lane, so the widened
    /// form is exact and needs no saturation.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> MultiplyHighRoundScale(Vector128<short> left, Vector128<short> right)
    {
        if (Ssse3.IsSupported)
        {
            return Ssse3.MultiplyHighRoundScale(left, right);
        }

        (Vector128<int> leftLower, Vector128<int> leftUpper) = Vector128.Widen(left);
        (Vector128<int> rightLower, Vector128<int> rightUpper) = Vector128.Widen(right);
        Vector128<int> rounding = Vector128.Create(1 << 14);
        Vector128<int> lower = ((leftLower * rightLower) + rounding) >> 15;
        Vector128<int> upper = ((leftUpper * rightUpper) + rounding) >> 15;
        return Vector128.Narrow(lower, upper);
    }

    /// <summary>
    /// Horizontally add adjacent pairs of 16-bit integers in <paramref name="left"/> and <paramref name="right"/>, and
    /// pack the signed 16-bit results.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed signed 16-bit integers to add.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed signed 16-bit integers to add.
    /// </param>
    /// <returns>
    /// A vector containing the results of horizontally adding adjacent pairs of packed signed 16-bit integers
    /// </returns>
    public static Vector128<short> HorizontalAdd(Vector128<short> left, Vector128<short> right)
    {
        if (Ssse3.IsSupported)
        {
            return Ssse3.HorizontalAdd(left, right);
        }

        if (AdvSimd.Arm64.IsSupported)
        {
            return AdvSimd.Arm64.AddPairwise(left, right);
        }

        if (AdvSimd.IsSupported)
        {
            Vector128<int> v0 = AdvSimd.AddPairwiseWidening(left);
            Vector128<int> v1 = AdvSimd.AddPairwiseWidening(right);

            return Vector128.Narrow(v0, v1);
        }

        {
            // Extract the low and high parts of the products shuffling them to form a result we can add together.
            // Use out-of-bounds to zero out the unused lanes.
            Vector128<short> even = Vector128.Create(0, 2, 4, 6, 8, 8, 8, 8);
            Vector128<short> odd = Vector128.Create(1, 3, 5, 7, 8, 8, 8, 8);
            Vector128<short> v0 = Vector128.Shuffle(right, even);
            Vector128<short> v1 = Vector128.Shuffle(right, odd);
            Vector128<short> v2 = Vector128.Shuffle(left, even);
            Vector128<short> v3 = Vector128.Shuffle(left, odd);

            return v0 + v1 + v2 + v3;
        }
    }

    /// <summary>
    /// Multiply the packed 16-bit integers in <paramref name="left"/> and <paramref name="right"/>, producing
    /// intermediate 32-bit integers, and store the high 16 bits of the intermediate integers in the result.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed 16-bit integers to multiply.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed 16-bit integers to multiply.
    /// </param>
    /// <returns>
    /// A vector containing the high 16 bits of the products of the packed 16-bit integers
    /// from <paramref name="left"/> and <paramref name="right"/>.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> MultiplyHigh(Vector128<short> left, Vector128<short> right)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.MultiplyHigh(left, right);
        }

        if (AdvSimd.IsSupported)
        {
            Vector128<int> prodLo = AdvSimd.MultiplyWideningLower(left.GetLower(), right.GetLower());
            Vector128<int> prodHi = AdvSimd.MultiplyWideningUpper(left, right);

            prodLo >>= 16;
            prodHi >>= 16;

            return Vector128.Narrow(prodLo, prodHi);
        }

        {
            // Widen each half of the short vectors into two int vectors
            (Vector128<int> leftLo, Vector128<int> leftHi) = Vector128.Widen(left);
            (Vector128<int> rightLo, Vector128<int> rightHi) = Vector128.Widen(right);

            // Elementwise multiply: each int lane now holds the full 32-bit product
            Vector128<int> prodLo = leftLo * rightLo;
            Vector128<int> prodHi = leftHi * rightHi;

            // Arithmetic shift right by 16 bits to extract the high word
            prodLo >>= 16;
            prodHi >>= 16;

            // Narrow the two int vectors back into one short vector
            return Vector128.Narrow(prodLo, prodHi);
        }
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
    /// from <paramref name="left"/> and <paramref name="right"/>.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ushort> MultiplyHigh(Vector128<ushort> left, Vector128<ushort> right)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.MultiplyHigh(left, right);
        }

        if (AdvSimd.IsSupported)
        {
            Vector128<uint> prodLo = AdvSimd.MultiplyWideningLower(left.GetLower(), right.GetLower());
            Vector128<uint> prodHi = AdvSimd.MultiplyWideningUpper(left, right);

            prodLo >>= 16;
            prodHi >>= 16;

            return Vector128.Narrow(prodLo, prodHi);
        }

        {
            // Widen each half of the short vectors into two uint vectors
            (Vector128<uint> leftLo, Vector128<uint> leftHi) = Vector128.Widen(left);
            (Vector128<uint> rightLo, Vector128<uint> rightHi) = Vector128.Widen(right);

            // Elementwise multiply: each int lane now holds the full 32-bit product
            Vector128<uint> prodLo = leftLo * rightLo;
            Vector128<uint> prodHi = leftHi * rightHi;

            // Arithmetic shift right by 16 bits to extract the high word
            prodLo >>= 16;
            prodHi >>= 16;

            // Narrow the two int vectors back into one short vector
            return Vector128.Narrow(prodLo, prodHi);
        }
    }

    /// <summary>
    /// Unpack and interleave 64-bit integers from the high half of <paramref name="left"/> and <paramref name="right"/>
    /// and store the results in the result.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed 64-bit integers to unpack from the high half.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed 64-bit integers to unpack from the high half.
    /// </param>
    /// <returns>
    /// A vector containing the unpacked and interleaved 64-bit integers from the high
    /// halves of <paramref name="left"/> and <paramref name="right"/>.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<long> UnpackHigh(Vector128<long> left, Vector128<long> right)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.UnpackHigh(left, right);
        }

        if (AdvSimd.Arm64.IsSupported)
        {
            return AdvSimd.Arm64.ZipHigh(left, right);
        }

        return Vector128.Create(left.GetUpper(), right.GetUpper());
    }

    /// <summary>
    /// Interleaves the high 64-bit floating-point components of two vectors.
    /// </summary>
    /// <param name="left">The first vector.</param>
    /// <param name="right">The second vector.</param>
    /// <returns>The interleaved high components.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<double> UnpackHigh(Vector128<double> left, Vector128<double> right)
        => UnpackHigh(left.AsInt64(), right.AsInt64()).AsDouble();

    /// <summary>
    /// Interleaves the low 64-bit floating-point components of two vectors.
    /// </summary>
    /// <param name="left">The first vector.</param>
    /// <param name="right">The second vector.</param>
    /// <returns>The interleaved low components.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<double> UnpackLow(Vector128<double> left, Vector128<double> right)
        => UnpackLow(left.AsInt64(), right.AsInt64()).AsDouble();

    /// <summary>
    /// Interleaves the high 32-bit floating-point components of two vectors.
    /// </summary>
    /// <param name="left">The first vector.</param>
    /// <param name="right">The second vector.</param>
    /// <returns>The interleaved high components.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> UnpackHigh(Vector128<float> left, Vector128<float> right)
        => UnpackHigh(left.AsInt32(), right.AsInt32()).AsSingle();

    /// <summary>
    /// Interleaves the low 32-bit floating-point components of two vectors.
    /// </summary>
    /// <param name="left">The first vector.</param>
    /// <param name="right">The second vector.</param>
    /// <returns>The interleaved low components.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> UnpackLow(Vector128<float> left, Vector128<float> right)
        => UnpackLow(left.AsInt32(), right.AsInt32()).AsSingle();

    /// <summary>
    /// Unpack and interleave 64-bit integers from the low half of <paramref name="left"/> and <paramref name="right"/>
    /// and store the results in the result.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed 64-bit integers to unpack from the low half.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed 64-bit integers to unpack from the low half.
    /// </param>
    /// <returns>
    /// A vector containing the unpacked and interleaved 64-bit integers from the low
    /// halves of <paramref name="left"/> and <paramref name="right"/>.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<long> UnpackLow(Vector128<long> left, Vector128<long> right)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.UnpackLow(left, right);
        }

        if (AdvSimd.Arm64.IsSupported)
        {
            return AdvSimd.Arm64.ZipLow(left, right);
        }

        return Vector128.Create(left.GetLower(), right.GetLower());
    }

    /// <summary>
    /// Unpack and interleave 32-bit integers from the high half of <paramref name="left"/> and <paramref name="right"/>
    /// and store the results in the result.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed 32-bit integers to unpack from the high half.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed 32-bit integers to unpack from the high half.
    /// </param>
    /// <returns>
    /// A vector containing the unpacked and interleaved 32-bit integers from the high
    /// halves of <paramref name="left"/> and <paramref name="right"/>.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> UnpackHigh(Vector128<int> left, Vector128<int> right)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.UnpackHigh(left, right);
        }

        if (AdvSimd.Arm64.IsSupported)
        {
            return AdvSimd.Arm64.ZipHigh(left, right);
        }

        Vector128<int> unpacked = Vector128.Create(left.GetUpper(), right.GetUpper());
        return Vector128.ShuffleNative(unpacked, Vector128.Create(0, 2, 1, 3));
    }

    /// <summary>
    /// Unpack and interleave 32-bit integers from the low half of <paramref name="left"/> and <paramref name="right"/>
    /// and store the results in the result.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed 32-bit integers to unpack from the low half.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed 32-bit integers to unpack from the low half.
    /// </param>
    /// <returns>
    /// A vector containing the unpacked and interleaved 32-bit integers from the low
    /// halves of <paramref name="left"/> and <paramref name="right"/>.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> UnpackLow(Vector128<int> left, Vector128<int> right)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.UnpackLow(left, right);
        }

        if (AdvSimd.Arm64.IsSupported)
        {
            return AdvSimd.Arm64.ZipLow(left, right);
        }

        Vector128<int> unpacked = Vector128.Create(left.GetLower(), right.GetLower());
        return Vector128.ShuffleNative(unpacked, Vector128.Create(0, 2, 1, 3));
    }

    /// <summary>
    /// Unpack and interleave 16-bit integers from the high half of <paramref name="left"/> and <paramref name="right"/>
    /// and store the results in the result.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed 16-bit integers to unpack from the high half.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed 16-bit integers to unpack from the high half.
    /// </param>
    /// <returns>
    /// A vector containing the unpacked and interleaved 16-bit integers from the high
    /// halves of <paramref name="left"/> and <paramref name="right"/>.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> UnpackHigh(Vector128<short> left, Vector128<short> right)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.UnpackHigh(left, right);
        }

        if (AdvSimd.Arm64.IsSupported)
        {
            return AdvSimd.Arm64.ZipHigh(left, right);
        }

        Vector128<short> unpacked = Vector128.Create(left.GetUpper(), right.GetUpper());
        return Vector128.ShuffleNative(unpacked, Vector128.Create(0, 4, 1, 5, 2, 6, 3, 7));
    }

    /// <summary>
    /// Unpack and interleave 16-bit integers from the low half of <paramref name="left"/> and <paramref name="right"/>
    /// and store the results in the result.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed 16-bit integers to unpack from the low half.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed 16-bit integers to unpack from the low half.
    /// </param>
    /// <returns>
    /// A vector containing the unpacked and interleaved 16-bit integers from the low
    /// halves of <paramref name="left"/> and <paramref name="right"/>.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> UnpackLow(Vector128<short> left, Vector128<short> right)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.UnpackLow(left, right);
        }

        if (AdvSimd.Arm64.IsSupported)
        {
            return AdvSimd.Arm64.ZipLow(left, right);
        }

        Vector128<short> unpacked = Vector128.Create(left.GetLower(), right.GetLower());
        return Vector128.ShuffleNative(unpacked, Vector128.Create(0, 4, 1, 5, 2, 6, 3, 7));
    }

    /// <summary>
    /// Unpack and interleave 8-bit integers from the high half of <paramref name="left"/> and <paramref name="right"/>
    /// and store the results in the result.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed 8-bit integers to unpack from the high half.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed 8-bit integers to unpack from the high half.
    /// </param>
    /// <returns>
    /// A vector containing the unpacked and interleaved 8-bit integers from the high
    /// halves of <paramref name="left"/> and <paramref name="right"/>.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> UnpackHigh(Vector128<byte> left, Vector128<byte> right)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.UnpackHigh(left, right);
        }

        if (AdvSimd.Arm64.IsSupported)
        {
            return AdvSimd.Arm64.ZipHigh(left, right);
        }

        Vector128<byte> unpacked = Vector128.Create(left.GetUpper(), right.GetUpper());
        return Vector128.ShuffleNative(unpacked, Vector128.Create((byte)0, 8, 1, 9, 2, 10, 3, 11, 4, 12, 5, 13, 6, 14, 7, 15));
    }

    /// <summary>
    /// Unpack and interleave 8-bit integers from the low half of <paramref name="left"/> and <paramref name="right"/>
    /// and store the results in the result.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed 8-bit integers to unpack from the low half.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed 8-bit integers to unpack from the low half.
    /// </param>
    /// <returns>
    /// A vector containing the unpacked and interleaved 8-bit integers from the low
    /// halves of <paramref name="left"/> and <paramref name="right"/>.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> UnpackLow(Vector128<byte> left, Vector128<byte> right)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.UnpackLow(left, right);
        }

        if (AdvSimd.Arm64.IsSupported)
        {
            return AdvSimd.Arm64.ZipLow(left, right);
        }

        Vector128<byte> unpacked = Vector128.Create(left.GetLower(), right.GetLower());
        return Vector128.ShuffleNative(unpacked, Vector128.Create((byte)0, 8, 1, 9, 2, 10, 3, 11, 4, 12, 5, 13, 6, 14, 7, 15));
    }

    /// <summary>
    /// Unpack and interleave 8-bit signed integers from the high half of <paramref name="left"/> and <paramref name="right"/>
    /// and store the results in the result.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed 8-bit signed integers to unpack from the high half.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed 8-bit signed integers to unpack from the high half.
    /// </param>
    /// <returns>
    /// A vector containing the unpacked and interleaved 8-bit signed integers from the high
    /// halves of <paramref name="left"/> and <paramref name="right"/>.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<sbyte> UnpackHigh(Vector128<sbyte> left, Vector128<sbyte> right)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.UnpackHigh(left, right);
        }

        if (AdvSimd.Arm64.IsSupported)
        {
            return AdvSimd.Arm64.ZipHigh(left, right);
        }

        Vector128<sbyte> unpacked = Vector128.Create(left.GetUpper(), right.GetUpper());
        return Vector128.ShuffleNative(unpacked, Vector128.Create(0, 8, 1, 9, 2, 10, 3, 11, 4, 12, 5, 13, 6, 14, 7, 15));
    }

    /// <summary>
    /// Unpack and interleave 8-bit signed integers from the low half of <paramref name="left"/> and <paramref name="right"/>
    /// and store the results in the result.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed 8-bit signed integers to unpack from the low half.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed 8-bit signed integers to unpack from the low half.
    /// </param>
    /// <returns>
    /// A vector containing the unpacked and interleaved 8-bit signed integers from the low
    /// halves of <paramref name="left"/> and <paramref name="right"/>.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<sbyte> UnpackLow(Vector128<sbyte> left, Vector128<sbyte> right)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.UnpackLow(left, right);
        }

        if (AdvSimd.Arm64.IsSupported)
        {
            return AdvSimd.Arm64.ZipLow(left, right);
        }

        Vector128<sbyte> unpacked = Vector128.Create(left.GetLower(), right.GetLower());
        return Vector128.ShuffleNative(unpacked, Vector128.Create(0, 8, 1, 9, 2, 10, 3, 11, 4, 12, 5, 13, 6, 14, 7, 15));
    }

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
    public static Vector128<long> MultiplyWideningEven(Vector128<int> left, Vector128<int> right)
    {
        if (Sse41.IsSupported)
        {
            return Sse41.Multiply(left, right);
        }

        if (AdvSimd.Arm64.IsSupported)
        {
            return AdvSimd.MultiplyWideningLower(
                AdvSimd.Arm64.UnzipEven(left, left).GetLower(),
                AdvSimd.Arm64.UnzipEven(right, right).GetLower());
        }

        // Sign-extend the even lanes in place, then multiply the 64-bit lanes.
        return ((left.AsInt64() << 32) >> 32) * ((right.AsInt64() << 32) >> 32);
    }

    /// <summary>
    /// Reads four unaligned 32-bit words from byte storage at the given byte offsets.
    /// </summary>
    /// <param name="table">The first byte of the table.</param>
    /// <param name="byteOffsets">The byte offset of each complete four-byte read, one per lane.</param>
    /// <returns>The gathered words in lane order.</returns>
    /// <remarks>
    /// AVX2 gathers the four words. AdvSimd loads each word directly into its result lane; other targets use unaligned scalar reads.
    /// The caller is responsible for keeping every four-byte read inside the table.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe Vector128<int> Gather(ref byte table, Vector128<int> byteOffsets)
    {
        // AVX2 provides 128-bit gathers too. Four-color remainders can use them after wider blocks have finished.
        if (Avx2.IsSupported)
        {
            fixed (byte* pointer = &table)
            {
                return Avx2.GatherVector128((int*)pointer, byteOffsets, 1);
            }
        }

        // Store the four offsets once so each address can be calculated without repeated vector lane extraction.
        InlineArray4<int> lanes = default;
        ref int first = ref Unsafe.As<InlineArray4<int>, int>(ref lanes);
        byteOffsets.StoreUnsafe(ref first);

        if (AdvSimd.IsSupported)
        {
            // NEON has no indexed gather. Each LD1 reads one unaligned word directly into its constant result lane.
            // All four lanes are overwritten; the words do not pass through scalar registers before insertion.
            fixed (byte* pointer = &table)
            {
                Vector128<int> result = Vector128<int>.Zero;
                result = AdvSimd.LoadAndInsertScalar(result, 0, (int*)(pointer + (uint)Unsafe.Add(ref first, 0U)));
                result = AdvSimd.LoadAndInsertScalar(result, 1, (int*)(pointer + (uint)Unsafe.Add(ref first, 1U)));
                result = AdvSimd.LoadAndInsertScalar(result, 2, (int*)(pointer + (uint)Unsafe.Add(ref first, 2U)));
                return AdvSimd.LoadAndInsertScalar(result, 3, (int*)(pointer + (uint)Unsafe.Add(ref first, 3U)));
            }
        }

        return Vector128.Create(
            Unsafe.ReadUnaligned<int>(ref Unsafe.Add(ref table, (uint)Unsafe.Add(ref first, 0U))),
            Unsafe.ReadUnaligned<int>(ref Unsafe.Add(ref table, (uint)Unsafe.Add(ref first, 1U))),
            Unsafe.ReadUnaligned<int>(ref Unsafe.Add(ref table, (uint)Unsafe.Add(ref first, 2U))),
            Unsafe.ReadUnaligned<int>(ref Unsafe.Add(ref table, (uint)Unsafe.Add(ref first, 3U))));
    }

    /// <summary>
    /// Reads four 32-bit values from a table, one per lane, at the given element indices.
    /// </summary>
    /// <param name="table">The first element of the table.</param>
    /// <param name="indices">The element index of each lane.</param>
    /// <returns>The <see cref="Vector128{Int32}"/>.</returns>
    /// <remarks>
    /// AVX2 gathers the four words. AdvSimd loads each word directly into its result lane; other targets use scalar reads.
    /// The caller is responsible for keeping every index inside the table.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe Vector128<int> Gather(ref int table, Vector128<int> indices)
    {
        // AVX2 provides 128-bit gathers too. Four-color remainders can use them after wider blocks have finished.
        if (Avx2.IsSupported)
        {
            fixed (int* pointer = &table)
            {
                return Avx2.GatherVector128(pointer, indices, sizeof(int));
            }
        }

        InlineArray4<int> lanes = default;
        ref int first = ref Unsafe.As<InlineArray4<int>, int>(ref lanes);
        indices.StoreUnsafe(ref first);

        if (AdvSimd.IsSupported)
        {
            // Keep the managed table pinned across all four lane loads. Indices count words, not bytes.
            // LD1 writes each word directly into its constant result lane, avoiding separate scalar-register inserts.
            fixed (int* pointer = &table)
            {
                Vector128<int> result = Vector128<int>.Zero;
                result = AdvSimd.LoadAndInsertScalar(result, 0, pointer + (uint)Unsafe.Add(ref first, 0U));
                result = AdvSimd.LoadAndInsertScalar(result, 1, pointer + (uint)Unsafe.Add(ref first, 1U));
                result = AdvSimd.LoadAndInsertScalar(result, 2, pointer + (uint)Unsafe.Add(ref first, 2U));
                return AdvSimd.LoadAndInsertScalar(result, 3, pointer + (uint)Unsafe.Add(ref first, 3U));
            }
        }

        return Vector128.Create(
            Unsafe.Add(ref table, (uint)Unsafe.Add(ref first, 0U)),
            Unsafe.Add(ref table, (uint)Unsafe.Add(ref first, 1U)),
            Unsafe.Add(ref table, (uint)Unsafe.Add(ref first, 2U)),
            Unsafe.Add(ref table, (uint)Unsafe.Add(ref first, 3U)));
    }
}
