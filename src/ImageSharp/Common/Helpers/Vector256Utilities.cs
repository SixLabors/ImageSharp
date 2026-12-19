// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace SixLabors.ImageSharp.Common.Helpers;

/// <summary>
/// Defines utility methods for <see cref="Vector256{T}"/> that have either:
/// <list type="number">
/// <item>Not yet been normalized in the runtime.</item>
/// <item>Produce codegen that is poorly optimized by the runtime.</item>
/// </list>
/// Should only be used if the intrinsics are available.
/// </summary>
#pragma warning disable SA1649 // File name should match first type name
internal static class Vector256_
#pragma warning restore SA1649 // File name should match first type name
{
    /// <summary>
    /// Selects each 32-bit element from one of two vectors by index.
    /// </summary>
    /// <param name="lower">The vector that supplies indices 0 through 7.</param>
    /// <param name="indices">The source index of each destination element.</param>
    /// <param name="upper">The vector that supplies indices 8 through 15.</param>
    /// <returns>The selected elements.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<int> PermuteVar8x32x2(Vector256<int> lower, Vector256<int> indices, Vector256<int> upper)
    {
        if (Avx512F.VL.IsSupported)
        {
            return Avx512F.VL.PermuteVar8x32x2(lower, indices, upper);
        }

        // The low three bits select a lane; bit three selects its source register.
        // Masking to 0..7 keeps every shuffle index valid, so ShuffleNative needs no out-of-range zeroing.
        Vector256<int> within = indices & Vector256.Create(7);
        Vector256<int> selector = Vector256.Equals(indices & Vector256.Create(8), Vector256.Create(8));
        return Vector256.ConditionalSelect(selector, Vector256.ShuffleNative(upper, within), Vector256.ShuffleNative(lower, within));
    }

    /// <summary>
    /// Approximates base-two exponentials in single-precision SIMD lanes.
    /// </summary>
    /// <param name="value">The binary exponents.</param>
    /// <returns>The powers of two, including the binary32 underflow and overflow ranges.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Exp2(Vector256<float> value)
    {
        if (Avx512DQ.VL.IsSupported)
        {
            // vreduceps with control 0x08 gives value - round(value), with round to nearest even. The fraction is in [-1/2, 1/2].
            // The fraction of an infinity is zero and the fraction of NaN is NaN. The subtraction then gives the integer exactly.
            // vscalefps multiplies by 2^integer with one rounding. Thus it gives subnormal results, zero, infinity and NaN directly.
            Vector256<float> reduced = Avx512DQ.VL.Reduce(value, 0x08);
            return Avx512F.VL.Scale(Exp2Fraction(reduced), value - reduced);
        }

        // An input in [-125, 125] gives an integer from -125 to 125, and 2^fraction is approximately in [2^-0.5, 2^0.5].
        // Thus an addition of the integer to the exponent field gives a normal result. NaN fails the comparison.
        // One test for each block selects the fast path. Thus the fast path has no special handling.
        if (Vector256.LessThanOrEqualAll(Vector256.Abs(value), Vector256.Create(125F)))
        {
            return Exp2Normal(value);
        }

        // The result of MinNative and MaxNative for a NaN lane depends on the platform. The last selection sets NaN lanes to NaN.
        // Inputs less than -151 give zero and inputs more than 129 give infinity. Thus the limits do not change a result.
        // Build small outputs at 2^32 times their magnitude and large outputs at 2^-8 times their magnitude.
        // Then each integer is in the normal range above.
        Vector256<float> exponent = Vector256.MinNative(Vector256.Create(129F), Vector256.MaxNative(Vector256.Create(-151F), value));
        Vector256<float> low = Vector256.LessThan(exponent, Vector256.Create(-125F));
        Vector256<float> high = Vector256.GreaterThan(exponent, Vector256.Create(125F));
        exponent += Vector256.ConditionalSelect(low, Vector256.Create(32F), Vector256<float>.Zero);
        exponent -= Vector256.ConditionalSelect(high, Vector256.Create(8F), Vector256<float>.Zero);

        // Scale the built outputs back. The multiplication by 2^-32 rounds a subnormal result one time, as vscalefps does.
        // The multiplication by 2^8 gives infinity when the result is too large. Then set NaN lanes to NaN.
        Vector256<float> result = Exp2Normal(exponent);
        result *= Vector256.ConditionalSelect(low, Vector256.Create(1F / 4294967296F), Vector256<float>.One);
        result *= Vector256.ConditionalSelect(high, Vector256.Create(256F), Vector256<float>.One);
        return Vector256.ConditionalSelect(Vector256.Equals(value, value), result, value);
    }

    /// <summary>
    /// Approximates natural exponentials without widening float SIMD lanes.
    /// </summary>
    /// <remarks>Each lane uses the scalar multiplier because e^x = 2^(x / ln(2)).</remarks>
    /// <param name="value">The natural logarithms of the outputs.</param>
    /// <returns>The exponentials in the original lane order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Exp(Vector256<float> value)
        => Exp2(value * Vector256.Create(Numerics.InverseLogTwo));

    /// <summary>
    /// Computes the normalized sine cardinal function <c>sin(pi * x) / (pi * x)</c> across eight single-precision lanes.
    /// </summary>
    /// <remarks>
    /// Matches <see cref="Numerics.SinC(float)"/>: values with <c>|x| &lt;= Constants.Epsilon</c> return one,
    /// nonzero integers return zero, and magnitudes below <c>Constants.Epsilon</c> flush to zero.
    /// </remarks>
    /// <param name="value">The input values.</param>
    /// <returns>The normalized sine cardinal of each lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> SinC(Vector256<float> value)
    {
        // Reduce x to t in [-0.5, 0.5] using the nearest integer k:
        //   sin(pi * (k + t)) = (-1)^k * sin(pi * t)
        // Exact nonzero integers give t = 0 and therefore an exact zero result.
        Vector256<float> k = Vector256.Round(value);
        Vector256<float> u = (value - k) * Vector256.Create(MathF.PI);
        Vector256<float> u2 = u * u;

        // Evaluate the odd Taylor series of sin(u) on [-pi/2, pi/2] in Horner form:
        //   sin(u) = u - u^3/3! + u^5/5! - u^7/7! + u^9/9! - u^11/11!
        // The first omitted term |u^13 / 13!| is below 6e-8 at |u| = pi/2 (< 0.5 ULP of float).
        const float invFactorial3 = -1F / 6F;         // -1 / 3!
        const float invFactorial5 = 1F / 120F;        // +1 / 5!
        const float invFactorial7 = -1F / 5040F;      // -1 / 7!
        const float invFactorial9 = 1F / 362880F;     // +1 / 9!
        const float invFactorial11 = -1F / 39916800F; // -1 / 11!

        Vector256<float> poly = Vector256.MultiplyAddEstimate(
            Vector256.Create(invFactorial11),
            u2,
            Vector256.Create(invFactorial9));

        poly = Vector256.MultiplyAddEstimate(poly, u2, Vector256.Create(invFactorial7));
        poly = Vector256.MultiplyAddEstimate(poly, u2, Vector256.Create(invFactorial5));
        poly = Vector256.MultiplyAddEstimate(poly, u2, Vector256.Create(invFactorial3));

        // Flip the sign bit when k is odd to apply (-1)^k without branching.
        Vector256<float> sinU = Vector256.MultiplyAddEstimate(poly * u2, u, u);
        Vector256<int> signFlip = Vector256.ConvertToInt32(k) << 31;
        Vector256<float> sinPiX = (sinU.AsInt32() ^ signFlip).AsSingle();

        // Divide by pi * x, flush tiny results to zero, and return 1 when |x| <= Constants.Epsilon.
        Vector256<float> result = sinPiX / (value * Vector256.Create(MathF.PI));
        Vector256<float> epsilon = Vector256.Create(Constants.Epsilon);

        result = Vector256.ConditionalSelect(
            Vector256.LessThan(Vector256.Abs(result), epsilon),
            Vector256<float>.Zero,
            result);

        return Vector256.ConditionalSelect(
            Vector256.GreaterThan(Vector256.Abs(value), epsilon),
            result,
            Vector256<float>.One);
    }

    /// <summary>
    /// Approximates the zeroth-order modified Bessel function of the first kind, <c>I0(x)</c>,
    /// across eight single-precision lanes.
    /// </summary>
    /// <param name="value">The input values.</param>
    /// <returns>The approximate values of <c>I0(value)</c>, matching <see cref="Numerics.BesselI0(float)"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> BesselI0(Vector256<float> value)
    {
        Vector256<float> ax = Vector256.Abs(value);
        Vector256<float> threshold = Vector256.Create(Numerics.BesselI0Threshold);
        Vector256<float> isSmall = Vector256.LessThanOrEqual(ax, threshold);

        Vector256<float> smallResult = default;
        bool hasSmall = isSmall.AsInt32() != Vector256<int>.Zero;
        if (hasSmall)
        {
            // Abramowitz & Stegun 9.8.1 for |x| <= 3.75 with y = (|x| / 3.75)^2.
            Vector256<float> scaled = ax * Vector256.Create(Numerics.BesselI0InverseThreshold);
            Vector256<float> y = scaled * scaled;
            smallResult = Vector256.MultiplyAddEstimate(
                Vector256.Create(Numerics.BesselI0SmallC6),
                y,
                Vector256.Create(Numerics.BesselI0SmallC5));

            smallResult = Vector256.MultiplyAddEstimate(smallResult, y, Vector256.Create(Numerics.BesselI0SmallC4));
            smallResult = Vector256.MultiplyAddEstimate(smallResult, y, Vector256.Create(Numerics.BesselI0SmallC3));
            smallResult = Vector256.MultiplyAddEstimate(smallResult, y, Vector256.Create(Numerics.BesselI0SmallC2));
            smallResult = Vector256.MultiplyAddEstimate(smallResult, y, Vector256.Create(Numerics.BesselI0SmallC1));
            smallResult = Vector256.MultiplyAddEstimate(smallResult, y, Vector256<float>.One);

            if (isSmall.AsInt32() == Vector256<int>.AllBitsSet)
            {
                return smallResult;
            }
        }

        // Abramowitz & Stegun 9.8.2 for |x| > 3.75 with z = 3.75 / |x|.
        // Substitute threshold on small lanes before dividing and taking Sqrt so discarded lanes stay finite.
        // Map +Infinity explicitly to +Infinity to prevent Exp(+Inf) * (P(0) / Sqrt(+Inf)) = +Inf * 0 = NaN.
        Vector256<float> safeAx = Vector256.ConditionalSelect(isSmall, threshold, ax);
        Vector256<float> z = threshold / safeAx;
        Vector256<float> poly = Vector256.MultiplyAddEstimate(
            Vector256.Create(Numerics.BesselI0LargeC8),
            z,
            Vector256.Create(Numerics.BesselI0LargeC7));

        poly = Vector256.MultiplyAddEstimate(poly, z, Vector256.Create(Numerics.BesselI0LargeC6));
        poly = Vector256.MultiplyAddEstimate(poly, z, Vector256.Create(Numerics.BesselI0LargeC5));
        poly = Vector256.MultiplyAddEstimate(poly, z, Vector256.Create(Numerics.BesselI0LargeC4));
        poly = Vector256.MultiplyAddEstimate(poly, z, Vector256.Create(Numerics.BesselI0LargeC3));
        poly = Vector256.MultiplyAddEstimate(poly, z, Vector256.Create(Numerics.BesselI0LargeC2));
        poly = Vector256.MultiplyAddEstimate(poly, z, Vector256.Create(Numerics.BesselI0LargeC1));
        poly = Vector256.MultiplyAddEstimate(poly, z, Vector256.Create(Numerics.BesselI0LargeC0));

        Vector256<float> largeResult = Exp(safeAx) * (poly / Vector256.Sqrt(safeAx));
        largeResult = Vector256.ConditionalSelect(
            Vector256.Equals(ax, Vector256.Create(float.PositiveInfinity)),
            Vector256.Create(float.PositiveInfinity),
            largeResult);

        return hasSmall ? Vector256.ConditionalSelect(isSmall, smallResult, largeResult) : largeResult;
    }

    /// <summary>
    /// Approximates base-two logarithms in single-precision SIMD lanes.
    /// </summary>
    /// <param name="value">The positive, normal and finite values.</param>
    /// <returns>The approximate logarithms. The logarithm of one is exactly zero.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Log2(Vector256<float> value)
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
        Vector256<int> bits = value.AsInt32();
        Vector256<float> exponent = Vector256.ConvertToSingle(Vector256.ShiftRightArithmetic(bits, 23) - Vector256.Create(127));
        Vector256<float> mantissa = ((bits & Vector256.Create(0x007FFFFF)) | Vector256.Create(0x3F800000)).AsSingle();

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
    public static Vector256<float> Pow(Vector256<float> value, float exponent)
    {
        if (!float.IsFinite(exponent))
        {
            // An infinite power depends only on whether the base is below, equal to or above one. Thus no lane needs a
            // logarithm, and the Log2 error cannot move a base near one to the wrong side of one. A negative infinite
            // exponent reverses zero and infinity.
            Vector256<float> below = Vector256.Create(exponent < 0F ? float.PositiveInfinity : 0F);
            Vector256<float> above = Vector256.Create(exponent < 0F ? 0F : float.PositiveInfinity);
            Vector256<float> special = Vector256.ConditionalSelect(Vector256.LessThan(value, Vector256<float>.One), below, above);

            // NaN bases stay NaN. A NaN exponent gives NaN for all other bases. One gives one for all exponents, NaN included.
            special = Vector256.ConditionalSelect(Vector256.Equals(value, value), special, value);
            if (float.IsNaN(exponent))
            {
                special = Vector256.Create(exponent);
            }

            return Vector256.ConditionalSelect(Vector256.Equals(value, Vector256<float>.One), Vector256<float>.One, special);
        }

        if (Avx512DQ.VL.IsSupported)
        {
            // Log2 gives negative infinity for zero, positive infinity for infinity and NaN for NaN. It also gives the
            // logarithms of subnormal values. Exp2 then applies the IEEE results for a nonzero finite exponent.
            // The logarithm of one is exactly zero, and 2^0 is exactly one.
            return Exp2(Log2(value) * Vector256.Create(exponent));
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
        Vector256<float> zero = Vector256.Equals(value, Vector256<float>.Zero);
        Vector256<uint> ordinary = Vector256.LessThan(value.AsUInt32() - Vector256.Create(lowerBits), Vector256.Create(rangeBits));
        if ((ordinary | zero.AsUInt32()) == Vector256<uint>.AllBitsSet)
        {
            // The Exp2Normal result of a zero lane has no meaning, because its product can be outside [-125, 125].
            // The selection replaces that result. A lane does not change the result of another lane.
            Vector256<float> power = Exp2Normal(Log2(value) * Vector256.Create(exponent));
            return Vector256.ConditionalSelect(zero, Vector256.Create(zeroResult), power);
        }

        // Zero lanes use one as the logarithm input. A multiplication by 2^24 makes positive subnormal inputs normal.
        // The exponent bias of a subnormal lane also removes the scale exponent 24. Thus the logarithm adds the mantissa
        // logarithm and the exponent with one rounding, as the AVX-512 path does. For a normal lane, the logarithm is equal to Log2.
        Vector256<float> normalized = Vector256.ConditionalSelect(zero, Vector256<float>.One, value);
        Vector256<uint> small = Vector256.LessThan(normalized.AsUInt32(), Vector256.Create(smallestNormalBits));
        normalized = Vector256.ConditionalSelect(small.AsSingle(), normalized * Vector256.Create(subnormalScale), normalized);
        Vector256<int> bits = normalized.AsInt32();
        Vector256<int> bias = Vector256.ConditionalSelect(small.AsInt32(), Vector256.Create(151), Vector256.Create(127));
        Vector256<float> mantissa = ((bits & Vector256.Create(0x007FFFFF)) | Vector256.Create(0x3F800000)).AsSingle();
        Vector256<float> logarithm = Log2Mantissa(mantissa) + Vector256.ConvertToSingle(Vector256.ShiftRightArithmetic(bits, 23) - bias);

        // Exp2 applies its own special handling to the large logarithm products.
        Vector256<float> result = Exp2(logarithm * Vector256.Create(exponent));
        result = Vector256.ConditionalSelect(zero, Vector256.Create(zeroResult), result);

        float infinityResult = exponent < 0F ? 0F : float.PositiveInfinity;
        Vector256<float> infinity = Vector256.Equals(value, Vector256.Create(float.PositiveInfinity));
        result = Vector256.ConditionalSelect(infinity, Vector256.Create(infinityResult), result);

        // These selections also prevent a change to the calculation of an ordinary lane by a special lane next to it.
        return Vector256.ConditionalSelect(Vector256.Equals(value, value), result, value);
    }

    /// <summary>
    /// Approximates base-two exponentials for the <see cref="Exp2(Vector256{float})"/> and
    /// <see cref="Pow(Vector256{float}, float)"/> paths without the AVX-512 instructions.
    /// </summary>
    /// <param name="value">The binary exponents, in [-125, 125].</param>
    /// <returns>The approximate powers of two. Each result is normal.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Exp2Normal(Vector256<float> value)
    {
        // Numerics.Exp2RoundingBias splits each exponent into an integer and a fraction in [-1/2, 1/2], as Numerics.Exp2 does.
        Vector256<float> sum = value + Vector256.Create(Numerics.Exp2RoundingBias);
        Vector256<float> fraction = value - (sum - Vector256.Create(Numerics.Exp2RoundingBias));

        // The bits of the sum are the bits of the rounding bias plus the integer. A left shift by 23 moves the integer to the
        // exponent field and removes the bits of the rounding bias. The integer addition then multiplies 2^fraction by 2^integer.
        // The integer is from -125 to 125, and 2^fraction is approximately in [2^-0.5, 2^0.5]. Thus the result is normal.
        return (Exp2Fraction(fraction).AsInt32() + Vector256.ShiftLeft(sum.AsInt32(), 23)).AsSingle();
    }

    /// <summary>
    /// Approximates 2^fraction for the <see cref="Exp2(Vector256{float})"/> paths.
    /// </summary>
    /// <param name="fraction">The fractions in [-1/2, 1/2].</param>
    /// <returns>The approximate powers of two.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Exp2Fraction(Vector256<float> fraction)
    {
        // N(f) / N(-f) is the (2,2) rational approximation of 2^f that Numerics.Exp2A describes. The operations and their order
        // are the same as in Numerics.Exp2. Thus each lane is equal to the scalar result.
        Vector256<float> numerator = Vector256.MultiplyAddEstimate(Vector256.Create(Numerics.Exp2B), fraction, Vector256.Create(Numerics.Exp2A));
        numerator = Vector256.MultiplyAddEstimate(numerator, fraction, Vector256<float>.One);
        Vector256<float> denominator = Vector256.MultiplyAddEstimate(Vector256.Create(Numerics.Exp2DenominatorSlope), fraction, numerator);
        return numerator / denominator;
    }

    /// <summary>
    /// Approximates log2(mantissa) for the <see cref="Log2(Vector256{float})"/> paths.
    /// </summary>
    /// <param name="mantissa">The mantissas in [1, 2).</param>
    /// <returns>The approximate logarithms. One gives exactly zero.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> Log2Mantissa(Vector256<float> mantissa)
    {
        // P(m) / Q(m) is the (3,2) rational approximation of log2(m) that Numerics.Log2P3 describes. Horner's scheme starts
        // from the highest coefficient. The operations and their order are the same as in Numerics.Log2. Thus each lane is
        // equal to the scalar result.
        Vector256<float> numerator = Vector256.MultiplyAddEstimate(Vector256.Create(Numerics.Log2P3), mantissa, Vector256.Create(Numerics.Log2P2));
        numerator = Vector256.MultiplyAddEstimate(numerator, mantissa, Vector256.Create(Numerics.Log2P1));
        numerator = Vector256.MultiplyAddEstimate(numerator, mantissa, Vector256.Create(Numerics.Log2P0));
        Vector256<float> denominator = Vector256.MultiplyAddEstimate(mantissa + Vector256.Create(Numerics.Log2Q1), mantissa, Vector256.Create(Numerics.Log2Q0));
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
    /// A vector containing (<paramref name="left"/> + <paramref name="right"/> + 1) &gt;&gt; 1 in each of its 32 lanes.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<byte> Average(Vector256<byte> left, Vector256<byte> right)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.Average(left, right);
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
    /// A vector containing (<paramref name="left"/> + <paramref name="right"/>) &gt;&gt; 1 in each of its 32 lanes.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<byte> AverageRoundDown(Vector256<byte> left, Vector256<byte> right)
    {
        if (Avx2.IsSupported)
        {
            // VPAVGB rounds up. The complement of both inputs and of the result gives the average rounded down:
            // 255 - ((255 - a) + (255 - b) + 1) / 2, rounded down, is (a + b) / 2, rounded down.
            return ~Avx2.Average(~left, ~right);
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
    /// A vector containing (<paramref name="left"/> + <paramref name="right"/>) / 2, rounded toward zero, in each of its 8 lanes.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<int> AverageRoundToZero(Vector256<int> left, Vector256<int> right)
    {
        // (a & b) + ((a ^ b) >> 1) equals (a + b) >> 1, rounded down, without a 33-bit sum:
        // a + b = 2 * (a & b) + (a ^ b), and the arithmetic shift keeps the sign.
        Vector256<int> difference = left ^ right;
        Vector256<int> floor = (left & right) + (difference >> 1);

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
    /// from <paramref name="left"/> and <paramref name="right"/>, in each of its 16 lanes.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ushort> MultiplyHigh(Vector256<ushort> left, Vector256<ushort> right)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.MultiplyHigh(left, right);
        }

        // Each 32-bit lane holds the full product of two 16-bit values, so the shift gives the exact high half.
        (Vector256<uint> leftLow, Vector256<uint> leftHigh) = Vector256.Widen(left);
        (Vector256<uint> rightLow, Vector256<uint> rightHigh) = Vector256.Widen(right);
        return Vector256.Narrow((leftLow * rightLow) >>> 16, (leftHigh * rightHigh) >>> 16);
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
    /// A vector containing (<paramref name="left"/> + <paramref name="right"/> + 1) &gt;&gt; 1 in each of its 16 lanes.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ushort> Average(Vector256<ushort> left, Vector256<ushort> right)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.Average(left, right);
        }

        // (a | b) - ((a ^ b) >> 1) equals (a + b + 1) >> 1 without the carry into a wider lane:
        // a + b = 2 * (a & b) + (a ^ b), and the shared and differing bits round up together.
        return (left | right) - ((left ^ right) >>> 1);
    }

    /// <summary>
    /// Uses the same control byte to reorder the four values in each 128-bit lane.
    /// </summary>
    /// <param name="vector">The input vector from which values are selected.</param>
    /// <param name="control">The shuffle control byte.</param>
    /// <returns>The <see cref="Vector256{Single}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> ShuffleNative(Vector256<float> vector, [ConstantExpected] byte control)
    {
        if (Avx.IsSupported)
        {
            return Avx.Shuffle(vector, vector, control);
        }

        // Each group of four values has its own indices. No value crosses a lane boundary.
        return Vector256.Create(
            Vector128_.ShuffleNative(vector.GetLower(), control),
            Vector128_.ShuffleNative(vector.GetUpper(), control));
    }

    /// <summary>
    /// Creates a new vector by selecting values from each 128-bit input lane using the corresponding indices.
    /// </summary>
    /// <param name="vector">The input vector from which values are selected.</param>
    /// <param name="indices">The per-element indices used to select values within each 128-bit lane.</param>
    /// <returns>The shuffled <see cref="Vector256{Byte}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<byte> ShufflePerLane(Vector256<byte> vector, Vector256<byte> indices)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.Shuffle(vector, indices);
        }

        // Each half has its own byte indices. Like vpshufb, keep the low four index bits and the high zeroing bit;
        // bits 4-6 must not select outside the 128-bit lane on platforms with different native shuffle semantics.
        // The remaining indices are 0..15 or have the high zeroing bit set, so native byte shuffles preserve this contract.
        Vector128<byte> indexMask = Vector128.Create((byte)0x8F);
        Vector128<byte> lower = Vector128.ShuffleNative(vector.GetLower(), indices.GetLower() & indexMask);
        Vector128<byte> upper = Vector128.ShuffleNative(vector.GetUpper(), indices.GetUpper() & indexMask);
        return Vector256.Create(lower, upper);
    }

    /// <summary>
    /// Creates a new vector by selecting values from each 128-bit input lane, with the same indices in both lanes.
    /// </summary>
    /// <param name="vector">The input vector from which values are selected.</param>
    /// <param name="laneIndices">The per-element indices used in each 128-bit lane.</param>
    /// <returns>The shuffled <see cref="Vector256{Byte}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<byte> ShufflePerLane(Vector256<byte> vector, Vector128<byte> laneIndices)
    {
        // Vector256.Create(lane, lane) can stay a broadcast at each use inside a loop. Four 64-bit elements let the
        // JIT fold constant lane indices into one 32-byte constant.
        Vector128<ulong> halves = laneIndices.AsUInt64();
        ulong lower = halves.GetElement(0);
        ulong upper = halves.GetElement(1);
        return ShufflePerLane(vector, Vector256.Create(lower, upper, lower, upper).AsByte());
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
    public static Vector256<float> DivideByReciprocalParts(
        Vector256<float> value,
        Vector256<float> divisor,
        Vector256<float> high,
        Vector256<float> low)
    {
        if (Fma.IsSupported)
        {
            return Vector256.FusedMultiplyAdd(value, high, value * low);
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
    /// The multiply and the FMA cost less than a vector division. Without a hardware FMA, the vector FMA runs one lane at
    /// a time in software, so this method divides directly.
    /// </para>
    /// </remarks>
    /// <param name="value">The values to divide.</param>
    /// <param name="divisor">The divisor in each lane.</param>
    /// <param name="high">The high part of the reciprocal of the divisor, in each lane.</param>
    /// <param name="low">The low part of the reciprocal of the divisor, in each lane.</param>
    /// <returns>The values divided by the divisor.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<double> DivideByReciprocalParts(
        Vector256<double> value,
        Vector256<double> divisor,
        Vector256<double> high,
        Vector256<double> low)
    {
        if (Fma.IsSupported)
        {
            return Vector256.FusedMultiplyAdd(value, high, value * low);
        }

        return value / divisor;
    }

    /// <summary>
    /// Performs a conversion from a 256-bit vector of 8 single-precision floating-point values to a 256-bit vector of 8 signed 32-bit integer values.
    /// Rounding is equivalent to <see cref="MidpointRounding.ToEven"/>.
    /// </summary>
    /// <param name="vector">The value to convert.</param>
    /// <returns>The <see cref="Vector256{Int32}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<int> ConvertToInt32RoundToEven(Vector256<float> vector)
    {
        if (Avx.IsSupported)
        {
            return Avx.ConvertToVector256Int32(vector);
        }

        Vector256<float> sign = vector & Vector256.Create(-0F);
        Vector256<float> val_2p23_f32 = sign | Vector256.Create(8388608F);

        val_2p23_f32 = (vector + val_2p23_f32) - val_2p23_f32;
        return Vector256.ConvertToInt32(val_2p23_f32 | sign);
    }

    /// <summary>
    /// Converts all values in <paramref name="vector"/> to signed 32-bit integers, rounding midpoint values away from zero.
    /// </summary>
    /// <param name="vector">The values to convert.</param>
    /// <returns>The converted integer values.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<int> ConvertToInt32RoundAwayFromZero(Vector256<float> vector)
    {
        if (Avx.IsSupported)
        {
            // The x86 conversion truncates, so adding one half with each lane's sign implements round-to-nearest with midpoint values away from zero.
            Vector256<float> x86Adjustment = Vector256.Create(.5F) | (vector & Vector256.Create(-0F));
            return Avx.ConvertToVector256Int32WithTruncation(vector + x86Adjustment);
        }

        Vector256<float> sign = vector & Vector256.Create(-0F);
        Vector256<float> fallbackAdjustment = Vector256.Create(.5F) | sign;
        return Vector256.ConvertToInt32(vector + fallbackAdjustment);
    }

    /// <summary>
    /// Performs a multiplication and a negated addition of the <see cref="Vector256{Single}"/>.
    /// </summary>
    /// <remarks>ret = va - (vm0 * vm1)</remarks>
    /// <param name="va">The vector to add to the negated intermediate result.</param>
    /// <param name="vm0">The first vector to multiply.</param>
    /// <param name="vm1">The second vector to multiply.</param>
    /// <returns>The <see cref="Vector256{T}"/>.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    public static Vector256<float> MultiplyAddNegated(
        Vector256<float> va,
        Vector256<float> vm0,
        Vector256<float> vm1)
    {
        if (Fma.IsSupported)
        {
            return Fma.MultiplyAddNegated(vm0, vm1, va);
        }

        return va - (vm0 * vm1);
    }

    /// <summary>
    /// Performs a multiplication and a subtraction of the <see cref="Vector256{Single}"/>.
    /// </summary>
    /// <remarks>ret = (vm0 * vm1) - vs</remarks>
    /// <param name="vs">The vector to subtract from the intermediate result.</param>
    /// <param name="vm0">The first vector to multiply.</param>
    /// <param name="vm1">The second vector to multiply.</param>
    /// <returns>The <see cref="Vector256{T}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> MultiplySubtract(
        Vector256<float> vs,
        Vector256<float> vm0,
        Vector256<float> vm1)
    {
        if (Fma.IsSupported)
        {
            return Fma.MultiplySubtract(vm1, vm0, vs);
        }

        return (vm0 * vm1) - vs;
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
    /// A vector whose lanes together hold <paramref name="accumulator"/> plus the thirty-two absolute differences
    /// </returns>
    /// <remarks>
    /// The spread of the sums across the lanes is not defined, because each platform keeps the grouping
    /// that its own instruction produces. Only the total across all lanes is defined, so the caller must
    /// reduce the result with a horizontal sum and must not read one lane on its own. A lane holds a
    /// 32-bit total, so it cannot overflow until more than sixteen million samples are added to it.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<uint> SumAbsoluteDifferences(Vector256<byte> left, Vector256<byte> right, Vector256<uint> accumulator)
    {
        if (Avx2.IsSupported)
        {
            return accumulator + Avx2.SumAbsoluteDifferences(left, right).AsUInt32();
        }

        return Vector256.Create(
            Vector128_.SumAbsoluteDifferences(left.GetLower(), right.GetLower(), accumulator.GetLower()),
            Vector128_.SumAbsoluteDifferences(left.GetUpper(), right.GetUpper(), accumulator.GetUpper()));
    }

    /// <summary>
    /// Horizontally adds adjacent pairs of single-precision values in <paramref name="left"/> and
    /// <paramref name="right"/> within each 128-bit lane.
    /// </summary>
    /// <param name="left">The vector whose pair sums fill the two lower values of each 128-bit lane.</param>
    /// <param name="right">The vector whose pair sums fill the two upper values of each 128-bit lane.</param>
    /// <returns>
    /// The vector (l0 + l1, l2 + l3, r0 + r1, r2 + r3, l4 + l5, l6 + l7, r4 + r5, r6 + r7).
    /// </returns>
    /// <remarks>
    /// The pairs never cross a 128-bit lane, which is what the x86 instruction does. The portable form applies the
    /// 128-bit operation to each half, so it gives the same bits.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> HorizontalAdd(Vector256<float> left, Vector256<float> right)
    {
        if (Avx.IsSupported)
        {
            return Avx.HorizontalAdd(left, right);
        }

        return Vector256.Create(
            Vector128_.HorizontalAdd(left.GetLower(), right.GetLower()),
            Vector128_.HorizontalAdd(left.GetUpper(), right.GetUpper()));
    }

    /// <summary>
    /// Adds adjacent pairs of single-precision values in <paramref name="left"/>, then in <paramref name="right"/>.
    /// </summary>
    /// <param name="left">The values whose pair sums fill the lower half of the result.</param>
    /// <param name="right">The values whose pair sums fill the upper half of the result.</param>
    /// <returns>
    /// The vector (l0 + l1, l2 + l3, l4 + l5, l6 + l7, r0 + r1, r2 + r3, r4 + r5, r6 + r7).
    /// </returns>
    /// <remarks>
    /// <see cref="HorizontalAdd(Vector256{float}, Vector256{float})"/> gives the same sums in 128-bit lane order:
    /// (l01, l23, r01, r23 | l45, l67, r45, r67), where l01 is l0 + l1. Each 64-bit element holds two sums of one source.
    /// The 64-bit permute (0, 2, 1, 3) puts the left elements first. The permute moves whole sums.
    /// Thus, each sum is the same as the scalar sum of the same two values.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> AddPairwise(Vector256<float> left, Vector256<float> right)
        => Vector256.ShuffleNative(HorizontalAdd(left, right).AsUInt64(), Vector256.Create(0UL, 2, 1, 3)).AsSingle();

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
    public static Vector256<int> MultiplyAddAdjacent(Vector256<short> left, Vector256<short> right)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.MultiplyAddAdjacent(left, right);
        }

        return Vector256.Create(
            Vector128_.MultiplyAddAdjacent(left.GetLower(), right.GetLower()),
            Vector128_.MultiplyAddAdjacent(left.GetUpper(), right.GetUpper()));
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
    /// The x86 instruction pairs within each 128-bit half, so composing the two halves of the
    /// narrower form gives the same lane order on every path.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<short> MultiplyAddAdjacent(Vector256<byte> left, Vector256<sbyte> right)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.MultiplyAddAdjacent(left, right);
        }

        return Vector256.Create(
            Vector128_.MultiplyAddAdjacent(left.GetLower(), right.GetLower()),
            Vector128_.MultiplyAddAdjacent(left.GetUpper(), right.GetUpper()));
    }

    /// <summary>
    /// Shifts each 128-bit lane right by a number of bytes, shifting in zeros.
    /// </summary>
    /// <param name="value">The value to shift.</param>
    /// <param name="numBytes">The number of bytes to shift by.</param>
    /// <returns>The <see cref="Vector256{Byte}"/>.</returns>
    /// <remarks>
    /// The shift stays inside each 128-bit lane, which is what the x86 instruction does. Composing
    /// the two halves of the narrower shim reaches the same result on every other path.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<byte> ShiftRightBytesInLane(Vector256<byte> value, [ConstantExpected(Max = (byte)15)] byte numBytes)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.ShiftRightLogical128BitLane(value, numBytes);
        }

        return Vector256.Create(
            Vector128_.ShiftRightBytesInVector(value.GetLower(), numBytes),
            Vector128_.ShiftRightBytesInVector(value.GetUpper(), numBytes));
    }

    /// <summary>
    /// Shifts each 128-bit lane left by a number of bytes, shifting in zeros.
    /// </summary>
    /// <param name="value">The value to shift.</param>
    /// <param name="numBytes">The number of bytes to shift by.</param>
    /// <returns>The <see cref="Vector256{Byte}"/>.</returns>
    /// <remarks>
    /// The shift stays inside each 128-bit lane, which is what the x86 instruction does. Composing
    /// the two halves of the narrower shim reaches the same result on every other path.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<byte> ShiftLeftBytesInLane(Vector256<byte> value, [ConstantExpected(Max = (byte)15)] byte numBytes)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.ShiftLeftLogical128BitLane(value, numBytes);
        }

        return Vector256.Create(
            Vector128_.ShiftLeftBytesInVector(value.GetLower(), numBytes),
            Vector128_.ShiftLeftBytesInVector(value.GetUpper(), numBytes));
    }

    /// <summary>
    /// Interleaves the upper signed 32-bit integers of each 128-bit lane.
    /// </summary>
    /// <param name="left">The left hand source vector.</param>
    /// <param name="right">The right hand source vector.</param>
    /// <returns>The <see cref="Vector256{Int32}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<int> UnpackHigh(Vector256<int> left, Vector256<int> right)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.UnpackHigh(left, right);
        }

        return Vector256.Create(
            Vector128_.UnpackHigh(left.GetLower(), right.GetLower()),
            Vector128_.UnpackHigh(left.GetUpper(), right.GetUpper()));
    }

    /// <summary>
    /// Interleaves the lower signed 64-bit integers of each 128-bit lane.
    /// </summary>
    /// <param name="left">The left hand source vector.</param>
    /// <param name="right">The right hand source vector.</param>
    /// <returns>The <see cref="Vector256{Int64}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<long> UnpackLow(Vector256<long> left, Vector256<long> right)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.UnpackLow(left, right);
        }

        return Vector256.Create(
            Vector128_.UnpackLow(left.GetLower(), right.GetLower()),
            Vector128_.UnpackLow(left.GetUpper(), right.GetUpper()));
    }

    /// <summary>
    /// Interleaves the upper signed 64-bit integers of each 128-bit lane.
    /// </summary>
    /// <param name="left">The left hand source vector.</param>
    /// <param name="right">The right hand source vector.</param>
    /// <returns>The <see cref="Vector256{Int64}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<long> UnpackHigh(Vector256<long> left, Vector256<long> right)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.UnpackHigh(left, right);
        }

        return Vector256.Create(
            Vector128_.UnpackHigh(left.GetLower(), right.GetLower()),
            Vector128_.UnpackHigh(left.GetUpper(), right.GetUpper()));
    }

    /// <summary>
    /// Interleaves the lower signed 16-bit integers of each 128-bit lane.
    /// </summary>
    /// <param name="left">The left hand source vector.</param>
    /// <param name="right">The right hand source vector.</param>
    /// <returns>The <see cref="Vector256{Int16}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<short> UnpackLow(Vector256<short> left, Vector256<short> right)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.UnpackLow(left, right);
        }

        return Vector256.Create(
            Vector128_.UnpackLow(left.GetLower(), right.GetLower()),
            Vector128_.UnpackLow(left.GetUpper(), right.GetUpper()));
    }

    /// <summary>
    /// Interleaves the upper signed 16-bit integers of each 128-bit lane.
    /// </summary>
    /// <param name="left">The left hand source vector.</param>
    /// <param name="right">The right hand source vector.</param>
    /// <returns>The <see cref="Vector256{Int16}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<short> UnpackHigh(Vector256<short> left, Vector256<short> right)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.UnpackHigh(left, right);
        }

        return Vector256.Create(
            Vector128_.UnpackHigh(left.GetLower(), right.GetLower()),
            Vector128_.UnpackHigh(left.GetUpper(), right.GetUpper()));
    }

    /// <summary>
    /// Widens eight unsigned bytes to signed 32-bit integers.
    /// </summary>
    /// <param name="value">The eight byte lanes.</param>
    /// <returns>The same values in eight integer lanes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<int> Widen(Vector64<byte> value)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.ConvertToVector256Int32(value.ToVector128());
        }

        // Widen bytes before words so values above 127 remain positive on the portable path.
        return Widen(Vector128.WidenLower(value.ToVector128()).AsInt16());
    }

    /// <summary>
    /// Widens eight signed bytes to signed 32-bit integers.
    /// </summary>
    /// <param name="value">The eight signed byte lanes.</param>
    /// <returns>The sign-extended values in eight integer lanes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<int> Widen(Vector64<sbyte> value)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.ConvertToVector256Int32(value.ToVector128());
        }

        return Widen(Vector128.WidenLower(value.ToVector128()));
    }

    /// <summary>
    /// Widens sixteen unsigned 8-bit integers to signed 16-bit integers.
    /// </summary>
    /// <param name="value">The vector to widen.</param>
    /// <returns>The <see cref="Vector256{Int16}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<short> Widen(Vector128<byte> value)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.ConvertToVector256Int16(value);
        }

        return Vector256.WidenLower(Vector256.Create(value, Vector128<byte>.Zero)).AsInt16();
    }

    /// <summary>
    /// Multiplies packed signed 16-bit integers, keeping the high 17 bits, rounds, and packs the
    /// high 16 bits of each result.
    /// </summary>
    /// <param name="left">The left hand source vector.</param>
    /// <param name="right">The right hand source vector.</param>
    /// <returns>The <see cref="Vector256{Int16}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<short> MultiplyHighRoundScale(Vector256<short> left, Vector256<short> right)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.MultiplyHighRoundScale(left, right);
        }

        return Vector256.Create(
            Vector128_.MultiplyHighRoundScale(left.GetLower(), right.GetLower()),
            Vector128_.MultiplyHighRoundScale(left.GetUpper(), right.GetUpper()));
    }

    /// <summary>
    /// Permutes the four 64-bit elements of one vector.
    /// </summary>
    /// <param name="value">The vector to permute.</param>
    /// <param name="control">Two bits per destination element, selecting its source element.</param>
    /// <returns>The <see cref="Vector256{Int64}"/>.</returns>
    /// <remarks>
    /// This crosses the two 128-bit lanes, which the portable shuffle also does when its indices
    /// say so, so the control simply expands into an index vector.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<long> Permute4x64(Vector256<long> value, [ConstantExpected] byte control)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.Permute4x64(value, control);
        }

        // Each two-bit field selects one of four elements. Native indices are therefore always in range.
        return Vector256.ShuffleNative(
            value,
            Vector256.Create(control & 3, (control >> 2) & 3, (control >> 4) & 3, (control >> 6) & 3));
    }

    /// <summary>
    /// Reads eight unaligned 32-bit words from byte storage at the given byte offsets.
    /// </summary>
    /// <param name="table">The first byte of the table.</param>
    /// <param name="byteOffsets">The byte offset of each complete four-byte read, one per lane.</param>
    /// <returns>The gathered words in lane order.</returns>
    /// <remarks>
    /// AVX2 gathers all eight words. Other targets combine two reads through the 128-bit helper.
    /// The caller is responsible for keeping every four-byte read inside the table.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe Vector256<int> Gather(ref byte table, Vector256<int> byteOffsets)
    {
        if (Avx2.IsSupported)
        {
            fixed (byte* pointer = &table)
            {
                return Avx2.GatherVector256((int*)pointer, byteOffsets, 1);
            }
        }

        return Vector256.Create(
            Vector128_.Gather(ref table, byteOffsets.GetLower()),
            Vector128_.Gather(ref table, byteOffsets.GetUpper()));
    }

    /// <summary>
    /// Reads eight 32-bit values from a table, one per lane, at the given element indices.
    /// </summary>
    /// <param name="table">The first element of the table.</param>
    /// <param name="indices">The element index of each lane.</param>
    /// <returns>The <see cref="Vector256{Int32}"/>.</returns>
    /// <remarks>
    /// AVX2 gathers all eight words. Other targets combine two reads through the 128-bit helper.
    /// The caller is responsible for keeping every index inside the table.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe Vector256<int> Gather(ref int table, Vector256<int> indices)
    {
        if (Avx2.IsSupported)
        {
            fixed (int* pointer = &table)
            {
                return Avx2.GatherVector256(pointer, indices, sizeof(int));
            }
        }

        // Reuse the 128-bit helper's AdvSimd lane loads or scalar reads for each half, in the original index order.
        return Vector256.Create(
            Vector128_.Gather(ref table, indices.GetLower()),
            Vector128_.Gather(ref table, indices.GetUpper()));
    }

    /// <summary>
    /// Shifts eight unsigned 32-bit lanes left by their corresponding lane counts, inserting zero bits.
    /// </summary>
    /// <param name="value">The eight unsigned words.</param>
    /// <param name="count">The per-lane shift counts. Each count must be from zero through 31.</param>
    /// <returns>The shifted unsigned words in the same lane order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<uint> ShiftLeftLogicalVariable(Vector256<uint> value, Vector256<uint> count)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.ShiftLeftLogicalVariable(value, count);
        }

        return Vector256.Create(
            Vector128_.ShiftLeftLogicalVariable(value.GetLower(), count.GetLower()),
            Vector128_.ShiftLeftLogicalVariable(value.GetUpper(), count.GetUpper()));
    }

    /// <summary>
    /// Shifts four unsigned 64-bit lanes left by their corresponding lane counts, inserting zero bits.
    /// </summary>
    /// <param name="value">The four unsigned 64-bit words.</param>
    /// <param name="count">The per-lane shift counts. Each count must be from zero through 63.</param>
    /// <returns>The shifted unsigned 64-bit words in the same lane order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ulong> ShiftLeftLogicalVariable(Vector256<ulong> value, Vector256<ulong> count)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.ShiftLeftLogicalVariable(value, count);
        }

        return Vector256.Create(
            Vector128_.ShiftLeftLogicalVariable(value.GetLower(), count.GetLower()),
            Vector128_.ShiftLeftLogicalVariable(value.GetUpper(), count.GetUpper()));
    }

    /// <summary>
    /// Packs signed 32-bit integers to signed 16-bit integers and saturates.
    /// </summary>
    /// <param name="left">The left hand source vector.</param>
    /// <param name="right">The right hand source vector.</param>
    /// <returns>The <see cref="Vector256{UInt16}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ushort> PackUnsignedSaturate(Vector256<int> left, Vector256<int> right)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.PackUnsignedSaturate(left, right);
        }

        Vector256<int> min = Vector256.Create((int)ushort.MinValue);
        Vector256<int> max = Vector256.Create((int)ushort.MaxValue);
        Vector256<uint> lefClamped = Vector256.Clamp(left, min, max).AsUInt32();
        Vector256<uint> rightClamped = Vector256.Clamp(right, min, max).AsUInt32();
        return Vector256.Narrow(lefClamped, rightClamped);
    }

    /// <summary>
    /// Packs signed 32-bit integers to signed 16-bit integers and saturates.
    /// </summary>
    /// <param name="left">The left hand source vector.</param>
    /// <param name="right">The right hand source vector.</param>
    /// <returns>The <see cref="Vector256{Int16}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<short> PackSignedSaturate(Vector256<int> left, Vector256<int> right)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.PackSignedSaturate(left, right);
        }

        Vector256<int> min = Vector256.Create((int)short.MinValue);
        Vector256<int> max = Vector256.Create((int)short.MaxValue);
        Vector256<int> lefClamped = Vector256.Clamp(left, min, max);
        Vector256<int> rightClamped = Vector256.Clamp(right, min, max);
        return Vector256.Narrow(lefClamped, rightClamped);
    }

    /// <summary>
    /// Packs signed 16-bit integers to signed 8-bit integers and saturates.
    /// </summary>
    /// <param name="left">The left hand source vector.</param>
    /// <param name="right">The right hand source vector.</param>
    /// <returns>The <see cref="Vector256{SByte}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<sbyte> PackSignedSaturate(Vector256<short> left, Vector256<short> right)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.PackSignedSaturate(left, right);
        }

        Vector256<short> min = Vector256.Create((short)sbyte.MinValue);
        Vector256<short> max = Vector256.Create((short)sbyte.MaxValue);
        Vector256<short> lefClamped = Vector256.Clamp(left, min, max);
        Vector256<short> rightClamped = Vector256.Clamp(right, min, max);
        return Vector256.Narrow(lefClamped, rightClamped);
    }

    /// <summary>
    /// Narrows 8 32-bit lanes holding values in <c>[0, 255]</c> into the low 8 bytes of a 128-bit register.
    /// </summary>
    /// <param name="value">Eight 32-bit values in <c>[0, 255]</c>.</param>
    /// <returns>Eight packed bytes in lanes 0..7 and zero in lanes 8..15.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> NarrowUInt32ToByte(Vector256<uint> value)
    {
        // Each value fits in one byte. Both paths discard the high bits without saturation.
        // The fallback joins the low and high halves as eight words. A second narrow operation fills the upper eight bytes with zeros.
        if (Avx512F.VL.IsSupported)
        {
            return Avx512F.VL.ConvertToVector128Byte(value);
        }

        Vector128<ushort> words = Vector128.Narrow(value.GetLower(), value.GetUpper());
        return Vector128.Narrow(words, Vector128<ushort>.Zero);
    }

    /// <summary>
    /// Narrows four vectors of signed 32-bit integers to one vector of bytes, in source order, with unsigned saturation.
    /// </summary>
    /// <remarks>
    /// A negative value becomes 0, and a value above 255 becomes 255. Byte k holds element k % 8 of vector k / 8.
    /// </remarks>
    /// <param name="v0">The values for bytes 0 to 7.</param>
    /// <param name="v1">The values for bytes 8 to 15.</param>
    /// <param name="v2">The values for bytes 16 to 23.</param>
    /// <param name="v3">The values for bytes 24 to 31.</param>
    /// <returns>The <see cref="Vector256{Byte}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<byte> NarrowToByteWithSaturation(Vector256<int> v0, Vector256<int> v1, Vector256<int> v2, Vector256<int> v3)
    {
        if (Avx2.IsSupported)
        {
            // The packs work in each 128-bit lane L. After the two steps, dword 4L + j of the result holds the four
            // narrowed bytes of elements 4L to 4L + 3 of vj. The permute moves these dwords back to source order.
            Vector256<short> low = Avx2.PackSignedSaturate(v0, v1);
            Vector256<short> high = Avx2.PackSignedSaturate(v2, v3);
            Vector256<byte> packed = Avx2.PackUnsignedSaturate(low, high);
            return Vector256.ShuffleNative(packed.AsInt32(), Vector256.Create(0, 4, 1, 5, 2, 6, 3, 7)).AsByte();
        }

        // The portable narrowing keeps the source order. The signed step saturates to the 16-bit range. The maximum with
        // zero then makes each value non-negative, so the unsigned step saturates it to [0, 255].
        Vector256<short> lower = Vector256.NarrowWithSaturation(v0, v1);
        Vector256<short> upper = Vector256.NarrowWithSaturation(v2, v3);
        return Vector256.NarrowWithSaturation(
            Vector256.Max(lower, Vector256<short>.Zero).AsUInt16(),
            Vector256.Max(upper, Vector256<short>.Zero).AsUInt16());
    }

    /// <summary>
    /// Returns the lower 128 bits of <paramref name="left"/>, then the lower 128 bits of <paramref name="right"/>.
    /// </summary>
    /// <param name="left">The source of the lower half of the result.</param>
    /// <param name="right">The source of the upper half of the result.</param>
    /// <returns>The <see cref="Vector256{Single}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> CombineLower(Vector256<float> left, Vector256<float> right)

        // The lower half of left stays in place. One insert puts the lower half of right into the upper half of the result.
        => Vector256.Create(left.GetLower(), right.GetLower());

    /// <summary>
    /// Returns the upper 128 bits of <paramref name="left"/>, then the upper 128 bits of <paramref name="right"/>.
    /// </summary>
    /// <param name="left">The source of the lower half of the result.</param>
    /// <param name="right">The source of the upper half of the result.</param>
    /// <returns>The <see cref="Vector256{Single}"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> CombineUpper(Vector256<float> left, Vector256<float> right)
    {
        // Control 0x31 selects the upper half of each source. One instruction replaces an extract and an insert.
        if (Avx.IsSupported)
        {
            return Avx.Permute2x128(left, right, 0x31);
        }

        return Vector256.Create(left.GetUpper(), right.GetUpper());
    }

    /// <summary>
    /// Widens a <see cref="Vector128{Int16}"/> to a <see cref="Vector256{Int32}"/>.
    /// </summary>
    /// <param name="value">The vector to widen.</param>
    /// <returns>The widened <see cref="Vector256{Int32}"/>.</returns>
    public static Vector256<int> Widen(Vector128<short> value)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.ConvertToVector256Int32(value);
        }

        return Vector256.WidenLower(value.ToVector256());
    }

    /// <summary>
    /// Multiply the packed 16-bit integers in <paramref name="left"/> and <paramref name="right"/>, producing
    /// intermediate 32-bit integers, and store the low 16 bits of the intermediate integers in the result.
    /// </summary>
    /// <param name="left">
    /// The first vector containing packed 16-bit integers to multiply.
    /// </param>
    /// <param name="right">
    /// The second vector containing packed 16-bit integers to multiply.
    /// </param>
    /// <returns>
    /// A vector containing the low 16 bits of the products of the packed 16-bit integers
    /// from <paramref name="left"/> and <paramref name="right"/>.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<short> MultiplyLow(Vector256<short> left, Vector256<short> right)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.MultiplyLow(left, right);
        }

        // Widen each half of the short vectors into two int vectors
        (Vector256<int> leftLower, Vector256<int> leftUpper) = Vector256.Widen(left);
        (Vector256<int> rightLower, Vector256<int> rightUpper) = Vector256.Widen(right);

        // Elementwise multiply: each int lane now holds the full 32-bit product
        Vector256<int> prodLo = leftLower * rightLower;
        Vector256<int> prodHi = leftUpper * rightUpper;

        // Narrow the two int vectors back into one short vector
        return Vector256.Narrow(prodLo, prodHi);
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
    public static Vector256<short> MultiplyHigh(Vector256<short> left, Vector256<short> right)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.MultiplyHigh(left, right);
        }

        // Widen each half of the short vectors into two int vectors
        (Vector256<int> leftLower, Vector256<int> leftUpper) = Vector256.Widen(left);
        (Vector256<int> rightLower, Vector256<int> rightUpper) = Vector256.Widen(right);

        // Elementwise multiply: each int lane now holds the full 32-bit product
        Vector256<int> prodLo = leftLower * rightLower;
        Vector256<int> prodHi = leftUpper * rightUpper;

        // Arithmetic shift right by 16 bits to extract the high word
        prodLo >>= 16;
        prodHi >>= 16;

        // Narrow the two int vectors back into one short vector
        return Vector256.Narrow(prodLo, prodHi);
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
    public static Vector256<int> UnpackLow(Vector256<int> left, Vector256<int> right)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.UnpackLow(left, right);
        }

        Vector128<int> lo = Vector128_.UnpackLow(left.GetLower(), right.GetLower());
        Vector128<int> hi = Vector128_.UnpackLow(left.GetUpper(), right.GetUpper());

        return Vector256.Create(lo, hi);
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
    public static Vector256<byte> UnpackHigh(Vector256<byte> left, Vector256<byte> right)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.UnpackHigh(left, right);
        }

        Vector128<byte> lo = Vector128_.UnpackHigh(left.GetLower(), right.GetLower());
        Vector128<byte> hi = Vector128_.UnpackHigh(left.GetUpper(), right.GetUpper());

        return Vector256.Create(lo, hi);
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
    public static Vector256<byte> UnpackLow(Vector256<byte> left, Vector256<byte> right)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.UnpackLow(left, right);
        }

        Vector128<byte> lo = Vector128_.UnpackLow(left.GetLower(), right.GetLower());
        Vector128<byte> hi = Vector128_.UnpackLow(left.GetUpper(), right.GetUpper());

        return Vector256.Create(lo, hi);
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
    public static Vector256<long> MultiplyWideningEven(Vector256<int> left, Vector256<int> right)
    {
        if (Avx2.IsSupported)
        {
            return Avx2.Multiply(left, right);
        }

        return Vector256.Create(
            Vector128_.MultiplyWideningEven(left.GetLower(), right.GetLower()),
            Vector128_.MultiplyWideningEven(left.GetUpper(), right.GetUpper()));
    }
}
