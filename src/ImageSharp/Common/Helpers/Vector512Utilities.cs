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
    /// Concatenates <paramref name="left"/> (high) and <paramref name="right"/> (low),
    /// shifts right by <paramref name="count"/> 32-bit single-precision lanes, and returns the lower 512 bits.
    /// </summary>
    /// <remarks>The caller must check <see cref="Avx512F.IsSupported"/> before calling this method.</remarks>
    /// <param name="left">The upper source vector.</param>
    /// <param name="right">The lower source vector.</param>
    /// <param name="count">The number of 32-bit lanes to shift right (0 to 15).</param>
    /// <returns>The right-aligned <see cref="Vector512{T}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> AlignRight(
        Vector512<float> left,
        Vector512<float> right,
        [ConstantExpected(Max = (byte)15)] byte count)
        => Avx512F.AlignRight32(left.AsInt32(), right.AsInt32(), count).AsSingle();

    /// <summary>
    /// Approximates base-two exponentials in single-precision SIMD lanes.
    /// </summary>
    /// <param name="value">The binary exponents.</param>
    /// <returns>The powers of two, including the binary32 underflow and overflow ranges.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Exp2(Vector512<float> value)
    {
        if (Avx512DQ.IsSupported)
        {
            // vreduceps with control 0x08 gives value - round(value), with round to nearest even. The fraction is in [-1/2, 1/2].
            // The fraction of an infinity is zero and the fraction of NaN is NaN. The subtraction then gives the integer exactly.
            // vscalefps multiplies by 2^integer with one rounding. Thus it gives subnormal results, zero, infinity and NaN directly.
            Vector512<float> reduced = Avx512DQ.Reduce(value, 0x08);
            return Avx512F.Scale(Exp2Fraction(reduced), value - reduced);
        }

        // An input in [-125, 125] gives an integer from -125 to 125, and 2^fraction is approximately in [2^-0.5, 2^0.5].
        // Thus an addition of the integer to the exponent field gives a normal result. NaN fails the comparison.
        // One test for each block selects the fast path. Thus the fast path has no special handling.
        if (Vector512.LessThanOrEqualAll(Vector512.Abs(value), Vector512.Create(125F)))
        {
            return Exp2Normal(value);
        }

        // The result of MinNative and MaxNative for a NaN lane depends on the platform. The last selection sets NaN lanes to NaN.
        // Inputs less than -151 give zero and inputs more than 129 give infinity. Thus the limits do not change a result.
        // Build small outputs at 2^32 times their magnitude and large outputs at 2^-8 times their magnitude.
        // Then each integer is in the normal range above.
        Vector512<float> exponent = Vector512.MinNative(Vector512.Create(129F), Vector512.MaxNative(Vector512.Create(-151F), value));
        Vector512<float> low = Vector512.LessThan(exponent, Vector512.Create(-125F));
        Vector512<float> high = Vector512.GreaterThan(exponent, Vector512.Create(125F));
        exponent += Vector512.ConditionalSelect(low, Vector512.Create(32F), Vector512<float>.Zero);
        exponent -= Vector512.ConditionalSelect(high, Vector512.Create(8F), Vector512<float>.Zero);

        // Scale the built outputs back. The multiplication by 2^-32 rounds a subnormal result one time, as vscalefps does.
        // The multiplication by 2^8 gives infinity when the result is too large. Then set NaN lanes to NaN.
        Vector512<float> result = Exp2Normal(exponent);
        result *= Vector512.ConditionalSelect(low, Vector512.Create(1F / 4294967296F), Vector512<float>.One);
        result *= Vector512.ConditionalSelect(high, Vector512.Create(256F), Vector512<float>.One);
        return Vector512.ConditionalSelect(Vector512.Equals(value, value), result, value);
    }

    /// <summary>
    /// Approximates natural exponentials without widening float SIMD lanes.
    /// </summary>
    /// <remarks>Each lane uses the scalar multiplier because e^x = 2^(x / ln(2)).</remarks>
    /// <param name="value">The natural logarithms of the outputs.</param>
    /// <returns>The exponentials in the original lane order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Exp(Vector512<float> value)
        => Exp2(value * Vector512.Create(Numerics.InverseLogTwo));

    /// <summary>
    /// Computes the normalized sine cardinal function <c>sin(pi * x) / (pi * x)</c> across sixteen single-precision lanes.
    /// </summary>
    /// <remarks>
    /// Matches <see cref="Numerics.SinC(float)"/>: values with <c>|x| &lt;= Constants.Epsilon</c> return one,
    /// nonzero integers return zero, and magnitudes below <c>Constants.Epsilon</c> flush to zero.
    /// </remarks>
    /// <param name="value">The input values.</param>
    /// <returns>The normalized sine cardinal of each lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> SinC(Vector512<float> value)
    {
        // Reduce x to t in [-0.5, 0.5] using the nearest integer k:
        //   sin(pi * (k + t)) = (-1)^k * sin(pi * t)
        // Exact nonzero integers give t = 0 and therefore an exact zero result.
        Vector512<float> k = Vector512.Round(value);
        Vector512<float> u = (value - k) * Vector512.Create(MathF.PI);
        Vector512<float> u2 = u * u;

        // Evaluate the odd Taylor series of sin(u) on [-pi/2, pi/2] in Horner form:
        //   sin(u) = u - u^3/3! + u^5/5! - u^7/7! + u^9/9! - u^11/11!
        // The first omitted term |u^13 / 13!| is below 6e-8 at |u| = pi/2 (< 0.5 ULP of float).
        const float invFactorial3 = -1F / 6F;         // -1 / 3!
        const float invFactorial5 = 1F / 120F;        // +1 / 5!
        const float invFactorial7 = -1F / 5040F;      // -1 / 7!
        const float invFactorial9 = 1F / 362880F;     // +1 / 9!
        const float invFactorial11 = -1F / 39916800F; // -1 / 11!

        Vector512<float> poly = Vector512.MultiplyAddEstimate(
            Vector512.Create(invFactorial11),
            u2,
            Vector512.Create(invFactorial9));

        poly = Vector512.MultiplyAddEstimate(poly, u2, Vector512.Create(invFactorial7));
        poly = Vector512.MultiplyAddEstimate(poly, u2, Vector512.Create(invFactorial5));
        poly = Vector512.MultiplyAddEstimate(poly, u2, Vector512.Create(invFactorial3));

        // Flip the sign bit when k is odd to apply (-1)^k without branching.
        Vector512<float> sinU = Vector512.MultiplyAddEstimate(poly * u2, u, u);
        Vector512<int> signFlip = Vector512.ConvertToInt32(k) << 31;
        Vector512<float> sinPiX = (sinU.AsInt32() ^ signFlip).AsSingle();

        // Divide by pi * x, flush tiny results to zero, and return 1 when |x| <= Constants.Epsilon.
        Vector512<float> result = sinPiX / (value * Vector512.Create(MathF.PI));
        Vector512<float> epsilon = Vector512.Create(Constants.Epsilon);

        result = Vector512.ConditionalSelect(
            Vector512.LessThan(Vector512.Abs(result), epsilon),
            Vector512<float>.Zero,
            result);

        return Vector512.ConditionalSelect(
            Vector512.GreaterThan(Vector512.Abs(value), epsilon),
            result,
            Vector512<float>.One);
    }

    /// <summary>
    /// Approximates the zeroth-order modified Bessel function of the first kind, <c>I0(x)</c>,
    /// across sixteen single-precision lanes.
    /// </summary>
    /// <param name="value">The input values.</param>
    /// <returns>The approximate values of <c>I0(value)</c>, matching <see cref="Numerics.BesselI0(float)"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> BesselI0(Vector512<float> value)
    {
        Vector512<float> ax = Vector512.Abs(value);
        Vector512<float> threshold = Vector512.Create(Numerics.BesselI0Threshold);
        Vector512<float> isSmall = Vector512.LessThanOrEqual(ax, threshold);

        Vector512<float> smallResult = default;
        bool hasSmall = isSmall.AsInt32() != Vector512<int>.Zero;
        if (hasSmall)
        {
            // Abramowitz & Stegun 9.8.1 for |x| <= 3.75 with y = (|x| / 3.75)^2.
            Vector512<float> scaled = ax * Vector512.Create(Numerics.BesselI0InverseThreshold);
            Vector512<float> y = scaled * scaled;
            smallResult = Vector512.MultiplyAddEstimate(
                Vector512.Create(Numerics.BesselI0SmallC6),
                y,
                Vector512.Create(Numerics.BesselI0SmallC5));

            smallResult = Vector512.MultiplyAddEstimate(smallResult, y, Vector512.Create(Numerics.BesselI0SmallC4));
            smallResult = Vector512.MultiplyAddEstimate(smallResult, y, Vector512.Create(Numerics.BesselI0SmallC3));
            smallResult = Vector512.MultiplyAddEstimate(smallResult, y, Vector512.Create(Numerics.BesselI0SmallC2));
            smallResult = Vector512.MultiplyAddEstimate(smallResult, y, Vector512.Create(Numerics.BesselI0SmallC1));
            smallResult = Vector512.MultiplyAddEstimate(smallResult, y, Vector512<float>.One);

            if (isSmall.AsInt32() == Vector512<int>.AllBitsSet)
            {
                return smallResult;
            }
        }

        // Abramowitz & Stegun 9.8.2 for |x| > 3.75 with z = 3.75 / |x|.
        // Substitute threshold on small lanes before dividing and taking Sqrt so discarded lanes stay finite.
        // Map +Infinity explicitly to +Infinity to prevent Exp(+Inf) * (P(0) / Sqrt(+Inf)) = +Inf * 0 = NaN.
        Vector512<float> safeAx = Vector512.ConditionalSelect(isSmall, threshold, ax);
        Vector512<float> z = threshold / safeAx;
        Vector512<float> poly = Vector512.MultiplyAddEstimate(
            Vector512.Create(Numerics.BesselI0LargeC8),
            z,
            Vector512.Create(Numerics.BesselI0LargeC7));

        poly = Vector512.MultiplyAddEstimate(poly, z, Vector512.Create(Numerics.BesselI0LargeC6));
        poly = Vector512.MultiplyAddEstimate(poly, z, Vector512.Create(Numerics.BesselI0LargeC5));
        poly = Vector512.MultiplyAddEstimate(poly, z, Vector512.Create(Numerics.BesselI0LargeC4));
        poly = Vector512.MultiplyAddEstimate(poly, z, Vector512.Create(Numerics.BesselI0LargeC3));
        poly = Vector512.MultiplyAddEstimate(poly, z, Vector512.Create(Numerics.BesselI0LargeC2));
        poly = Vector512.MultiplyAddEstimate(poly, z, Vector512.Create(Numerics.BesselI0LargeC1));
        poly = Vector512.MultiplyAddEstimate(poly, z, Vector512.Create(Numerics.BesselI0LargeC0));

        Vector512<float> largeResult = Exp(safeAx) * (poly / Vector512.Sqrt(safeAx));
        largeResult = Vector512.ConditionalSelect(
            Vector512.Equals(ax, Vector512.Create(float.PositiveInfinity)),
            Vector512.Create(float.PositiveInfinity),
            largeResult);

        return hasSmall ? Vector512.ConditionalSelect(isSmall, smallResult, largeResult) : largeResult;
    }

    /// <summary>
    /// Approximates base-two logarithms in single-precision SIMD lanes.
    /// </summary>
    /// <param name="value">The positive, normal and finite values.</param>
    /// <returns>The approximate logarithms. The logarithm of one is exactly zero.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Log2(Vector512<float> value)
    {
        if (Avx512F.IsSupported)
        {
            // vgetmantps with control 0x04 gives the mantissa of the magnitude in [1, 2). vgetexpps gives the unbiased exponent.
            // For positive normal values, these are the same as the results of the bit operations below.
            // The AVX-512 Pow path also uses this path for zero, subnormal, infinite and NaN values. vgetexpps gives negative
            // infinity for zero, positive infinity for infinity and the exact exponent of a subnormal value. NaN stays NaN.
            return Log2Mantissa(Avx512F.GetMantissa(value, 0x04)) + Avx512F.GetExponent(value);
        }

        // The binary32 exponent field is in bits 23 to 30, with a bias of 127. The mantissa field is in bits 0 to 22.
        // The exponent field of one replaces the exponent field. Then the mantissa is in [1, 2).
        Vector512<int> bits = value.AsInt32();
        Vector512<float> exponent = Vector512.ConvertToSingle(Vector512.ShiftRightArithmetic(bits, 23) - Vector512.Create(127));
        Vector512<float> mantissa = ((bits & Vector512.Create(0x007FFFFF)) | Vector512.Create(0x3F800000)).AsSingle();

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
    public static Vector512<float> Pow(Vector512<float> value, float exponent)
    {
        if (!float.IsFinite(exponent))
        {
            // An infinite power depends only on whether the base is below, equal to or above one. Thus no lane needs a
            // logarithm, and the Log2 error cannot move a base near one to the wrong side of one. A negative infinite
            // exponent reverses zero and infinity.
            Vector512<float> below = Vector512.Create(exponent < 0F ? float.PositiveInfinity : 0F);
            Vector512<float> above = Vector512.Create(exponent < 0F ? 0F : float.PositiveInfinity);
            Vector512<float> special = Vector512.ConditionalSelect(Vector512.LessThan(value, Vector512<float>.One), below, above);

            // NaN bases stay NaN. A NaN exponent gives NaN for all other bases. One gives one for all exponents, NaN included.
            special = Vector512.ConditionalSelect(Vector512.Equals(value, value), special, value);
            if (float.IsNaN(exponent))
            {
                special = Vector512.Create(exponent);
            }

            return Vector512.ConditionalSelect(Vector512.Equals(value, Vector512<float>.One), Vector512<float>.One, special);
        }

        if (Avx512DQ.IsSupported)
        {
            // Log2 gives negative infinity for zero, positive infinity for infinity and NaN for NaN. It also gives the
            // logarithms of subnormal values. Exp2 then applies the IEEE results for a nonzero finite exponent.
            // The logarithm of one is exactly zero, and 2^0 is exactly one.
            return Exp2(Log2(value) * Vector512.Create(exponent));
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
        Vector512<float> zero = Vector512.Equals(value, Vector512<float>.Zero);
        Vector512<uint> ordinary = Vector512.LessThan(value.AsUInt32() - Vector512.Create(lowerBits), Vector512.Create(rangeBits));
        if ((ordinary | zero.AsUInt32()) == Vector512<uint>.AllBitsSet)
        {
            // The Exp2Normal result of a zero lane has no meaning, because its product can be outside [-125, 125].
            // The selection replaces that result. A lane does not change the result of another lane.
            Vector512<float> power = Exp2Normal(Log2(value) * Vector512.Create(exponent));
            return Vector512.ConditionalSelect(zero, Vector512.Create(zeroResult), power);
        }

        // Zero lanes use one as the logarithm input. A multiplication by 2^24 makes positive subnormal inputs normal.
        // The exponent bias of a subnormal lane also removes the scale exponent 24. Thus the logarithm adds the mantissa
        // logarithm and the exponent with one rounding, as the AVX-512 path does. For a normal lane, the logarithm is equal to Log2.
        Vector512<float> normalized = Vector512.ConditionalSelect(zero, Vector512<float>.One, value);
        Vector512<uint> small = Vector512.LessThan(normalized.AsUInt32(), Vector512.Create(smallestNormalBits));
        normalized = Vector512.ConditionalSelect(small.AsSingle(), normalized * Vector512.Create(subnormalScale), normalized);
        Vector512<int> bits = normalized.AsInt32();
        Vector512<int> bias = Vector512.ConditionalSelect(small.AsInt32(), Vector512.Create(151), Vector512.Create(127));
        Vector512<float> mantissa = ((bits & Vector512.Create(0x007FFFFF)) | Vector512.Create(0x3F800000)).AsSingle();
        Vector512<float> logarithm = Log2Mantissa(mantissa) + Vector512.ConvertToSingle(Vector512.ShiftRightArithmetic(bits, 23) - bias);

        // Exp2 applies its own special handling to the large logarithm products.
        Vector512<float> result = Exp2(logarithm * Vector512.Create(exponent));
        result = Vector512.ConditionalSelect(zero, Vector512.Create(zeroResult), result);

        float infinityResult = exponent < 0F ? 0F : float.PositiveInfinity;
        Vector512<float> infinity = Vector512.Equals(value, Vector512.Create(float.PositiveInfinity));
        result = Vector512.ConditionalSelect(infinity, Vector512.Create(infinityResult), result);

        // These selections also prevent a change to the calculation of an ordinary lane by a special lane next to it.
        return Vector512.ConditionalSelect(Vector512.Equals(value, value), result, value);
    }

    /// <summary>
    /// Approximates base-two exponentials for the <see cref="Exp2(Vector512{float})"/> and
    /// <see cref="Pow(Vector512{float}, float)"/> paths without the AVX-512 instructions.
    /// </summary>
    /// <param name="value">The binary exponents, in [-125, 125].</param>
    /// <returns>The approximate powers of two. Each result is normal.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> Exp2Normal(Vector512<float> value)
    {
        // Numerics.Exp2RoundingBias splits each exponent into an integer and a fraction in [-1/2, 1/2], as Numerics.Exp2 does.
        Vector512<float> sum = value + Vector512.Create(Numerics.Exp2RoundingBias);
        Vector512<float> fraction = value - (sum - Vector512.Create(Numerics.Exp2RoundingBias));

        // The bits of the sum are the bits of the rounding bias plus the integer. A left shift by 23 moves the integer to the
        // exponent field and removes the bits of the rounding bias. The integer addition then multiplies 2^fraction by 2^integer.
        // The integer is from -125 to 125, and 2^fraction is approximately in [2^-0.5, 2^0.5]. Thus the result is normal.
        return (Exp2Fraction(fraction).AsInt32() + Vector512.ShiftLeft(sum.AsInt32(), 23)).AsSingle();
    }

    /// <summary>
    /// Approximates 2^fraction for the <see cref="Exp2(Vector512{float})"/> paths.
    /// </summary>
    /// <param name="fraction">The fractions in [-1/2, 1/2].</param>
    /// <returns>The approximate powers of two.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> Exp2Fraction(Vector512<float> fraction)
    {
        // N(f) / N(-f) is the (2,2) rational approximation of 2^f that Numerics.Exp2A describes. The operations and their order
        // are the same as in Numerics.Exp2. Thus each lane is equal to the scalar result.
        Vector512<float> numerator = Vector512.MultiplyAddEstimate(Vector512.Create(Numerics.Exp2B), fraction, Vector512.Create(Numerics.Exp2A));
        numerator = Vector512.MultiplyAddEstimate(numerator, fraction, Vector512<float>.One);
        Vector512<float> denominator = Vector512.MultiplyAddEstimate(Vector512.Create(Numerics.Exp2DenominatorSlope), fraction, numerator);
        return numerator / denominator;
    }

    /// <summary>
    /// Approximates log2(mantissa) for the <see cref="Log2(Vector512{float})"/> paths.
    /// </summary>
    /// <param name="mantissa">The mantissas in [1, 2).</param>
    /// <returns>The approximate logarithms. One gives exactly zero.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> Log2Mantissa(Vector512<float> mantissa)
    {
        // P(m) / Q(m) is the (3,2) rational approximation of log2(m) that Numerics.Log2P3 describes. Horner's scheme starts
        // from the highest coefficient. The operations and their order are the same as in Numerics.Log2. Thus each lane is
        // equal to the scalar result.
        Vector512<float> numerator = Vector512.MultiplyAddEstimate(Vector512.Create(Numerics.Log2P3), mantissa, Vector512.Create(Numerics.Log2P2));
        numerator = Vector512.MultiplyAddEstimate(numerator, mantissa, Vector512.Create(Numerics.Log2P1));
        numerator = Vector512.MultiplyAddEstimate(numerator, mantissa, Vector512.Create(Numerics.Log2P0));
        Vector512<float> denominator = Vector512.MultiplyAddEstimate(mantissa + Vector512.Create(Numerics.Log2Q1), mantissa, Vector512.Create(Numerics.Log2Q0));
        return numerator / denominator;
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
    /// Narrows 16 32-bit lanes holding values in <c>[0, 255]</c> into 16 contiguous bytes in lane order.
    /// </summary>
    /// <param name="value">Sixteen 32-bit values in <c>[0, 255]</c>.</param>
    /// <returns>Sixteen packed bytes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> NarrowUInt32ToByte(Vector512<uint> value)
    {
        // Each value fits in one byte. Both paths discard the high bits without saturation.
        // The fallback joins the low and high halves as sixteen words, then packs the words into bytes in the same order.
        if (Avx512F.IsSupported)
        {
            return Avx512F.ConvertToVector128Byte(value);
        }

        Vector256<ushort> words = Vector256.Narrow(value.GetLower(), value.GetUpper());
        return Vector128.Narrow(words.GetLower(), words.GetUpper());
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
    {
        if (Avx512F.IsSupported)
        {
            return Avx512F.ConvertToVector512Int32(value);
        }

        // Each half supplies eight unsigned bytes. Keep the lower eight values first.
        return Vector512.Create(Vector256_.Widen(value.GetLower()), Vector256_.Widen(value.GetUpper()));
    }

    /// <summary>
    /// Widens sixteen signed bytes to signed 32-bit integers.
    /// </summary>
    /// <param name="value">The sixteen signed byte lanes.</param>
    /// <returns>The sign-extended values in sixteen integer lanes.</returns>
    /// <remarks>The caller must select the hardware-accelerated 512-bit path before calling this method.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<int> Widen(Vector128<sbyte> value)
    {
        if (Avx512F.IsSupported)
        {
            return Avx512F.ConvertToVector512Int32(value);
        }

        // The signed overload extends the sign of each byte in both halves.
        return Vector512.Create(Vector256_.Widen(value.GetLower()), Vector256_.Widen(value.GetUpper()));
    }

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
    /// Uses the same control byte to reorder the four values in each 128-bit lane.
    /// </summary>
    /// <param name="vector">The input vector from which values are selected.</param>
    /// <param name="control">The shuffle control byte.</param>
    /// <returns>The <see cref="Vector512{Single}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> ShuffleNative(Vector512<float> vector, [ConstantExpected] byte control)
    {
        if (Avx512F.IsSupported)
        {
            return Avx512F.Shuffle(vector, vector, control);
        }

        // Both halves use the same control byte for each of their two 128-bit lanes.
        return Vector512.Create(
            Vector256_.ShuffleNative(vector.GetLower(), control),
            Vector256_.ShuffleNative(vector.GetUpper(), control));
    }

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
    /// Divides each double lane of <paramref name="value"/> by the constant divisor using two parts of its reciprocal.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="Numerics.GetReciprocalParts(double, out double, out double)"/> supplies <paramref name="high"/> and
    /// <paramref name="low"/>. The sum of <paramref name="high"/> and <paramref name="low"/> represents the reciprocal to
    /// about 106 significant bits, and the FMA rounds once.
    /// </para>
    /// <para>
    /// Vector512 is hardware accelerated only with AVX-512F, which includes 512-bit double FMA. Thus, this method needs no
    /// division fallback.
    /// </para>
    /// </remarks>
    /// <param name="value">The values to divide.</param>
    /// <param name="high">The high part of the reciprocal of the divisor, in each lane.</param>
    /// <param name="low">The low part of the reciprocal of the divisor, in each lane.</param>
    /// <returns>The values divided by the divisor.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<double> DivideByReciprocalParts(Vector512<double> value, Vector512<double> high, Vector512<double> low)
        => Vector512.FusedMultiplyAdd(value, high, value * low);

    /// <summary>
    /// Performs a conversion from a 512-bit vector of 16 single-precision floating-point values to a 512-bit vector of 16 signed 32-bit integer values.
    /// Rounding is equivalent to <see cref="MidpointRounding.ToEven"/>.
    /// </summary>
    /// <param name="vector">The value to convert.</param>
    /// <returns>The 16 rounded integers in their original lane order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<int> ConvertToInt32RoundToEven(Vector512<float> vector)
        => Avx512F.IsSupported
            ? Avx512F.ConvertToVector512Int32(vector)
            : Vector512.ConvertToInt32(Vector512.Round(vector));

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
    /// The runtime exposes no 512-bit gather. On AVX-512, pin once for both 256-bit halves and join them directly.
    /// The caller is responsible for keeping every index inside the table.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe Vector512<int> Gather(ref int table, Vector512<int> indices)
    {
        if (Avx512F.IsSupported && Avx2.IsSupported)
        {
            fixed (int* pointer = &table)
            {
                Vector256<int> lower = Avx2.GatherVector256(pointer, indices.GetLower(), sizeof(int));
                Vector256<int> upper = Avx2.GatherVector256(pointer, indices.GetUpper(), sizeof(int));
                return Avx512F.InsertVector256(lower.AsInt64().ToVector512Unsafe(), upper.AsInt64(), 1).AsInt32();
            }
        }

        return Vector512.Create(
            Vector256_.Gather(ref table, indices.GetLower()),
            Vector256_.Gather(ref table, indices.GetUpper()));
    }

    /// <summary>
    /// Reads sixteen unaligned 32-bit words from byte storage at the given byte offsets.
    /// </summary>
    /// <param name="table">The first byte of the table.</param>
    /// <param name="byteOffsets">The byte offset of each complete four-byte read, one per lane.</param>
    /// <returns>The gathered words in lane order.</returns>
    /// <remarks>
    /// The runtime exposes no 512-bit gather. On AVX-512, pin once for both 256-bit halves and join them directly.
    /// The caller is responsible for keeping every four-byte read inside the table.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe Vector512<int> Gather(ref byte table, Vector512<int> byteOffsets)
    {
        if (Avx512F.IsSupported && Avx2.IsSupported)
        {
            fixed (byte* pointer = &table)
            {
                Vector256<int> lower = Avx2.GatherVector256((int*)pointer, byteOffsets.GetLower(), 1);
                Vector256<int> upper = Avx2.GatherVector256((int*)pointer, byteOffsets.GetUpper(), 1);
                return Avx512F.InsertVector256(lower.AsInt64().ToVector512Unsafe(), upper.AsInt64(), 1).AsInt32();
            }
        }

        return Vector512.Create(
            Vector256_.Gather(ref table, byteOffsets.GetLower()),
            Vector256_.Gather(ref table, byteOffsets.GetUpper()));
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
}
