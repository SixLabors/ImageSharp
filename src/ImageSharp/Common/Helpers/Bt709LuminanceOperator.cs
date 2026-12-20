// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp;

/// <summary>
/// Computes BT.709 luminance from RGB components.
/// </summary>
/// <remarks>
/// The floating-point overloads return luminance in the input units. The integer overloads return 16-bit or 32-bit unsigned codes.
/// Each SIMD lane uses the same pixel index in all three color planes.
/// At every width, the calculation adds the red and green products first.
/// A fused multiply-add can change the result near a rounding boundary.
/// </remarks>
internal static class Bt709LuminanceOperator
{
    // The BT.709 coefficients have four decimal places. Keep their numerators
    // so a 32-bit source can retain every bit until the final rounding step.
    private const int Denominator = 10000;
    private const int Red = 2126;
    private const int Green = 7152;
    private const int Blue = 722;

    /// <summary>
    /// The contribution of red to luminance.
    /// </summary>
    public const float RedWeight = Red / (float)Denominator;

    /// <summary>
    /// The contribution of green to luminance.
    /// </summary>
    public const float GreenWeight = Green / (float)Denominator;

    /// <summary>
    /// The contribution of blue to luminance.
    /// </summary>
    public const float BlueWeight = Blue / (float)Denominator;

    /// <summary>
    /// Converts unsigned RGB to 16-bit or 32-bit unsigned luminance.
    /// </summary>
    /// <typeparam name="TComponent">The unsigned destination component (<see cref="ushort"/> or <see cref="uint"/>).</typeparam>
    /// <param name="red">The red component.</param>
    /// <param name="green">The green component.</param>
    /// <param name="blue">The blue component.</param>
    /// <param name="maximum">The positive code for full intensity. For associated colors, this is the nonzero alpha code.</param>
    /// <returns>The nearest luminance code. Midpoints round to even.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TComponent ToUnsigned<TComponent>(uint red, uint green, uint blue, uint maximum)
        where TComponent : unmanaged, IBinaryInteger<TComponent>, IUnsignedNumber<TComponent>, IMinMaxValue<TComponent>
    {
        // The sum fits in 46 bits. Double represents each product and the sum exactly.
        // Clamp each associated component to its alpha before applying the weights.
        double sum = ((double)Math.Min(red, maximum) * Red) + ((double)Math.Min(green, maximum) * Green) + ((double)Math.Min(blue, maximum) * Blue);

        if (Unsafe.SizeOf<TComponent>() == sizeof(ushort))
        {
            // One 16-bit step spans 65537 full-range 32-bit codes. This ratio cancels the factor of 65535.
            // For 16-bit inputs, the weighted sum times 65535 fits in 46 bits. Both paths round only after division.
            uint code16 = maximum == uint.MaxValue
                ? (uint)Math.Round(sum / (Denominator * 65537D))
                : (uint)Math.Round(sum * ushort.MaxValue / (Denominator * (double)maximum));

            return TComponent.CreateTruncating(code16);
        }

        // For full-range 32-bit input, the weighted sum is already in 32-bit units scaled by Denominator.
        uint code32 = maximum == uint.MaxValue
            ? (uint)Math.Round(sum / Denominator)
            : (uint)Math.Round((sum / (Denominator * (double)maximum)) * uint.MaxValue);

        return TComponent.CreateTruncating(code32);
    }

    /// <inheritdoc cref="ToUnsigned{TComponent}(uint, uint, uint, uint)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<uint> ToUnsigned<TComponent>(Vector512<uint> red, Vector512<uint> green, Vector512<uint> blue, Vector512<uint> maximum)
        where TComponent : unmanaged, IBinaryInteger<TComponent>, IUnsignedNumber<TComponent>, IMinMaxValue<TComponent>
    {
        // Each input lane holds one component. The two halves contain pixels 0 to 7 and 8 to 15.
        // The wider lanes keep each weighted sum exact. Narrow restores the original pixel order.
        (Vector512<ulong> r0, Vector512<ulong> r1) = Vector512.Widen(Vector512.Min(red, maximum));
        (Vector512<ulong> g0, Vector512<ulong> g1) = Vector512.Widen(Vector512.Min(green, maximum));
        (Vector512<ulong> b0, Vector512<ulong> b1) = Vector512.Widen(Vector512.Min(blue, maximum));
        (Vector512<ulong> m0, Vector512<ulong> m1) = Vector512.Widen(maximum);
        return Vector512.Narrow(Weight(r0, g0, b0, m0), Weight(r1, g1, b1, m1));

        // Each half uses the same scale as the scalar calculation.
        // The JIT eliminates the unused TComponent size branch during generic specialization.
        static Vector512<ulong> Weight(Vector512<ulong> r, Vector512<ulong> g, Vector512<ulong> b, Vector512<ulong> range)
        {
            Vector512<double> sum = (Vector512.ConvertToDouble(r.AsInt64()) * Red) +
                (Vector512.ConvertToDouble(g.AsInt64()) * Green) +
                (Vector512.ConvertToDouble(b.AsInt64()) * Blue);

            Vector512<double> divisor = Vector512.ConvertToDouble(range.AsInt64()) * Denominator;
            bool fullRange = Vector512.EqualsAll(range, Vector512.Create((ulong)uint.MaxValue));
            Vector512<double> value = Unsafe.SizeOf<TComponent>() == sizeof(ushort)
                ? (fullRange ? sum / (Denominator * 65537D) : (sum * ushort.MaxValue) / divisor)
                : (fullRange ? sum / Denominator : (sum / divisor) * uint.MaxValue);

            return Vector512.ConvertToInt64(Vector512.Round(value)).AsUInt64();
        }
    }

    /// <inheritdoc cref="ToUnsigned{TComponent}(uint, uint, uint, uint)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<uint> ToUnsigned<TComponent>(Vector256<uint> red, Vector256<uint> green, Vector256<uint> blue, Vector256<uint> maximum)
        where TComponent : unmanaged, IBinaryInteger<TComponent>, IUnsignedNumber<TComponent>, IMinMaxValue<TComponent>
    {
        // Each input lane holds one component. The two halves contain pixels 0 to 3 and 4 to 7.
        // The wider lanes keep each weighted sum exact. Narrow restores the original pixel order.
        (Vector256<ulong> r0, Vector256<ulong> r1) = Vector256.Widen(Vector256.Min(red, maximum));
        (Vector256<ulong> g0, Vector256<ulong> g1) = Vector256.Widen(Vector256.Min(green, maximum));
        (Vector256<ulong> b0, Vector256<ulong> b1) = Vector256.Widen(Vector256.Min(blue, maximum));
        (Vector256<ulong> m0, Vector256<ulong> m1) = Vector256.Widen(maximum);
        return Vector256.Narrow(Weight(r0, g0, b0, m0), Weight(r1, g1, b1, m1));

        // Each half uses the same scale as the scalar calculation.
        static Vector256<ulong> Weight(Vector256<ulong> r, Vector256<ulong> g, Vector256<ulong> b, Vector256<ulong> range)
        {
            Vector256<double> sum = (Vector256.ConvertToDouble(r.AsInt64()) * Red) +
                (Vector256.ConvertToDouble(g.AsInt64()) * Green) +
                (Vector256.ConvertToDouble(b.AsInt64()) * Blue);

            Vector256<double> divisor = Vector256.ConvertToDouble(range.AsInt64()) * Denominator;
            bool fullRange = Vector256.EqualsAll(range, Vector256.Create((ulong)uint.MaxValue));
            Vector256<double> value = Unsafe.SizeOf<TComponent>() == sizeof(ushort)
                ? (fullRange ? sum / (Denominator * 65537D) : (sum * ushort.MaxValue) / divisor)
                : (fullRange ? sum / Denominator : (sum / divisor) * uint.MaxValue);

            return Vector256.ConvertToInt64(Vector256.Round(value)).AsUInt64();
        }
    }

    /// <inheritdoc cref="ToUnsigned{TComponent}(uint, uint, uint, uint)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<uint> ToUnsigned<TComponent>(Vector128<uint> red, Vector128<uint> green, Vector128<uint> blue, Vector128<uint> maximum)
        where TComponent : unmanaged, IBinaryInteger<TComponent>, IUnsignedNumber<TComponent>, IMinMaxValue<TComponent>
    {
        // Each input lane holds one component. The two halves contain pixels 0 to 1 and 2 to 3.
        // The wider lanes keep each weighted sum exact. Narrow restores the original pixel order.
        (Vector128<ulong> r0, Vector128<ulong> r1) = Vector128.Widen(Vector128.Min(red, maximum));
        (Vector128<ulong> g0, Vector128<ulong> g1) = Vector128.Widen(Vector128.Min(green, maximum));
        (Vector128<ulong> b0, Vector128<ulong> b1) = Vector128.Widen(Vector128.Min(blue, maximum));
        (Vector128<ulong> m0, Vector128<ulong> m1) = Vector128.Widen(maximum);
        return Vector128.Narrow(Weight(r0, g0, b0, m0), Weight(r1, g1, b1, m1));

        // Each half uses the same scale as the scalar calculation.
        static Vector128<ulong> Weight(Vector128<ulong> r, Vector128<ulong> g, Vector128<ulong> b, Vector128<ulong> range)
        {
            Vector128<double> sum = (Vector128.ConvertToDouble(r.AsInt64()) * Red) +
                (Vector128.ConvertToDouble(g.AsInt64()) * Green) +
                (Vector128.ConvertToDouble(b.AsInt64()) * Blue);

            Vector128<double> divisor = Vector128.ConvertToDouble(range.AsInt64()) * Denominator;
            bool fullRange = Vector128.EqualsAll(range, Vector128.Create((ulong)uint.MaxValue));
            Vector128<double> value = Unsafe.SizeOf<TComponent>() == sizeof(ushort)
                ? (fullRange ? sum / (Denominator * 65537D) : (sum * ushort.MaxValue) / divisor)
                : (fullRange ? sum / Denominator : (sum / divisor) * uint.MaxValue);

            return Vector128.ConvertToInt64(Vector128.Round(value)).AsUInt64();
        }
    }

    /// <summary>
    /// Computes luminance for one pixel.
    /// </summary>
    /// <param name="red">The red component.</param>
    /// <param name="green">The green component.</param>
    /// <param name="blue">The blue component.</param>
    /// <returns>The unrounded luminance in the input units.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Invoke(float red, float green, float blue)
        => ((red * RedWeight) + (green * GreenWeight)) + (blue * BlueWeight);

    /// <summary>
    /// Computes luminance for four pixels.
    /// </summary>
    /// <param name="red">The red components.</param>
    /// <param name="green">The green components.</param>
    /// <param name="blue">The blue components.</param>
    /// <returns>The luminance in source order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Invoke(Vector128<float> red, Vector128<float> green, Vector128<float> blue)
        => ((red * RedWeight) + (green * GreenWeight)) + (blue * BlueWeight);

    /// <summary>
    /// Computes luminance for eight pixels.
    /// </summary>
    /// <param name="red">The red components.</param>
    /// <param name="green">The green components.</param>
    /// <param name="blue">The blue components.</param>
    /// <returns>The luminance in source order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<float> Invoke(Vector256<float> red, Vector256<float> green, Vector256<float> blue)
        => ((red * RedWeight) + (green * GreenWeight)) + (blue * BlueWeight);

    /// <summary>
    /// Computes luminance for sixteen pixels.
    /// </summary>
    /// <param name="red">The red components.</param>
    /// <param name="green">The green components.</param>
    /// <param name="blue">The blue components.</param>
    /// <returns>The luminance in source order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Invoke(Vector512<float> red, Vector512<float> green, Vector512<float> blue)
        => ((red * RedWeight) + (green * GreenWeight)) + (blue * BlueWeight);
}
