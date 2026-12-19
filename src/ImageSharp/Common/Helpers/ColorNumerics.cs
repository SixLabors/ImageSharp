// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Metadata.Profiles.Cicp;

namespace SixLabors.ImageSharp;

/// <summary>
/// Provides optimized static methods for common mathematical functions specific
/// to color processing.
/// </summary>
internal static class ColorNumerics
{
    /// <summary>
    /// The maximum RGB component used by floating-point color-vector conversions.
    /// </summary>
    /// <remarks>
    /// This is the largest finite half-precision value. Float and half color conversions use the same range.
    /// The working range leaves headroom for float sums and products. Intermediate calculations can exceed this range.
    /// Native floating-point conversions retain their storage range.
    /// </remarks>
    public const float MaxColorValue = 65504F;

    /// <summary>
    /// The minimum RGB component used by floating-point color-vector conversions.
    /// </summary>
    public const float MinColorValue = -MaxColorValue;

    /// <summary>
    /// The BT.709 weights in RGBA order.
    /// </summary>
    public static readonly Vector4 Bt709 = new(
        Bt709LuminanceOperator.RedWeight,
        Bt709LuminanceOperator.GreenWeight,
        Bt709LuminanceOperator.BlueWeight,
        0F);

    /// <summary>
    /// Gets the white point and primary chromaticities defined by an H.273 color-primary code.
    /// </summary>
    /// <param name="colorPrimaries">The H.273 color-primary code.</param>
    /// <param name="whitePoint">The reference white chromaticity.</param>
    /// <param name="primaries">The red, green and blue chromaticities. Unspecified codes use BT.709 with D65 white.</param>
    public static void GetCicpChromaticityCoordinates(
        CicpColorPrimaries colorPrimaries,
        out CieXyChromaticityCoordinates whitePoint,
        out RgbPrimariesChromaticityCoordinates primaries)
        => (whitePoint, primaries) = colorPrimaries switch
        {
            CicpColorPrimaries.ItuRBt470_6M => (KnownIlluminants.CChromaticity, KnownRgbWorkingSpaces.NTSCRgb.ChromaticityCoordinates),
            CicpColorPrimaries.ItuRBt601_7_625 => (KnownIlluminants.D65Chromaticity, KnownRgbWorkingSpaces.PALSECAMRgb.ChromaticityCoordinates),
            CicpColorPrimaries.ItuRBt601_7_525 or CicpColorPrimaries.SmpteSt240
                => (KnownIlluminants.D65Chromaticity, KnownRgbWorkingSpaces.SMPTECRgb.ChromaticityCoordinates),
            CicpColorPrimaries.GenericFilm => (KnownIlluminants.CChromaticity, KnownRgbWorkingSpaces.GenericFilmPrimaries),
            CicpColorPrimaries.ItuRBt2020_2 => (KnownIlluminants.D65Chromaticity, KnownRgbWorkingSpaces.Rec2020.ChromaticityCoordinates),
            CicpColorPrimaries.SmpteSt428_1 => (KnownIlluminants.EChromaticity, KnownRgbWorkingSpaces.CieXyzPrimaries),
            CicpColorPrimaries.SmpteRp431_2 => (KnownIlluminants.DciP3Chromaticity, KnownRgbWorkingSpaces.DisplayP3.ChromaticityCoordinates),
            CicpColorPrimaries.SmpteEg432_1 => (KnownIlluminants.D65Chromaticity, KnownRgbWorkingSpaces.DisplayP3.ChromaticityCoordinates),
            CicpColorPrimaries.EbuTech3213E => (KnownIlluminants.D65Chromaticity, KnownRgbWorkingSpaces.EbuTech3213EPrimaries),

            // Unspecified primaries use the existing BT.709 primaries and D65 white point.
            _ => (KnownIlluminants.D65Chromaticity, KnownRgbWorkingSpaces.SRgb.ChromaticityCoordinates)
        };

    /// <summary>
    /// Gets unrounded BT.709 luminance from RGB. The alpha component has no effect.
    /// </summary>
    /// <param name="vector">The RGB components and an unused alpha component.</param>
    /// <returns>The unrounded luminance.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float GetBT709Luminance(Vector4 vector)
        => Bt709LuminanceOperator.Invoke(vector.X, vector.Y, vector.Z);

    /// <summary>
    /// Computes BT.709 luminance from three byte values.
    /// </summary>
    /// <param name="r">The red component.</param>
    /// <param name="g">The green component.</param>
    /// <param name="b">The blue component.</param>
    /// <returns>The nearest luminance code. Midpoints round to even.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte Get8BitBT709Luminance(byte r, byte g, byte b)
        => (byte)MathF.Round(Bt709LuminanceOperator.Invoke(r, g, b));

    /// <summary>
    /// Rounds each 16-bit component to a byte before the BT.709 calculation.
    /// </summary>
    /// <param name="r">The red component.</param>
    /// <param name="g">The green component.</param>
    /// <param name="b">The blue component.</param>
    /// <returns>The nearest luminance code. Midpoints round to even.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte Get8BitBT709Luminance(ushort r, ushort g, ushort b)
        => Get8BitBT709Luminance(From16BitTo8Bit(r), From16BitTo8Bit(g), From16BitTo8Bit(b));

    /// <summary>
    /// Expands each byte to a 16-bit component before the BT.709 calculation.
    /// </summary>
    /// <param name="r">The red component.</param>
    /// <param name="g">The green component.</param>
    /// <param name="b">The blue component.</param>
    /// <returns>The nearest luminance code. Midpoints round to even.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort Get16BitBT709Luminance(byte r, byte g, byte b)
        => Get16BitBT709Luminance(From8BitTo16Bit(r), From8BitTo16Bit(g), From8BitTo16Bit(b));

    /// <summary>
    /// Computes BT.709 luminance from three 16-bit components.
    /// </summary>
    /// <param name="r">The red component.</param>
    /// <param name="g">The green component.</param>
    /// <param name="b">The blue component.</param>
    /// <returns>The nearest luminance code. Midpoints round to even.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort Get16BitBT709Luminance(ushort r, ushort g, ushort b)
        => (ushort)MathF.Round(Bt709LuminanceOperator.Invoke(r, g, b));

    /// <summary>
    /// Computes BT.709 luminance from RGB components in the range [0, 65535].
    /// </summary>
    /// <param name="r">The red component.</param>
    /// <param name="g">The green component.</param>
    /// <param name="b">The blue component.</param>
    /// <returns>The nearest luminance code. Midpoints round to even.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort Get16BitBT709Luminance(float r, float g, float b)
        => (ushort)MathF.Round(Bt709LuminanceOperator.Invoke(r, g, b));

    /// <summary>
    /// Scales a value from a 16 bit <see cref="ushort"/> to an
    /// 8 bit <see cref="byte"/> equivalent.
    /// </summary>
    /// <param name="component">The 16 bit component value.</param>
    /// <returns>The <see cref="byte"/></returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte From16BitTo8Bit(ushort component) =>

        // To scale to 8 bits From a 16-bit value V the required value (from the PNG specification) is:
        //
        //    (V * 255) / 65535
        //
        // This reduces to round(V / 257), or floor((V + 128.5)/257)
        //
        // Represent V as the two byte value vhi.vlo.  Make a guess that the
        // result is the top byte of V, vhi, then the correction to this value
        // is:
        //
        //    error = floor(((V-vhi.vhi) + 128.5) / 257)
        //          = floor(((vlo-vhi) + 128.5) / 257)
        //
        // This can be approximated using integer arithmetic (and a signed
        // shift):
        //
        //    error = (vlo-vhi+128) >> 8;
        //
        // The approximate differs from the exact answer only when (vlo-vhi) is
        // 128; it then gives a correction of +1 when the exact correction is
        // 0.  This gives 128 errors.  The exact answer (correct for all 16-bit
        // input values) is:
        //
        //    error = (vlo-vhi+128)*65535 >> 24;
        //
        // An alternative arithmetic calculation which also gives no errors is:
        //
        //    (V * 255 + 32895) >> 16
        (byte)(((component * 255) + 32895) >> 16);

    /// <summary>
    /// Rounds a 32-bit unsigned component to the nearest 16-bit value.
    /// </summary>
    /// <remarks>One 16-bit step equals 65537 input steps. The 64-bit sum prevents overflow near the upper limit.</remarks>
    /// <param name="component">The 32-bit component.</param>
    /// <returns>The nearest 16-bit code.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort From32BitTo16Bit(uint component)
        => (ushort)(((ulong)component + 32768) / 65537);

    /// <summary>
    /// Scales a value from a 32 bit <see cref="uint"/> to an
    /// 8 bit <see cref="byte"/> equivalent.
    /// </summary>
    /// <param name="component">The 32 bit component value.</param>
    /// <returns>The <see cref="byte"/> value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte From32BitTo8Bit(uint component) =>

        // To scale to 8 bits from a 32-bit value V the required value is:
        //
        //    (V * 255) / 4294967295
        //
        // Since:
        //
        //    4294967295 = 255 * 16843009
        //
        // this reduces exactly to:
        //
        //    V / 16843009
        //
        // To round to nearest using integer arithmetic we add half the divisor
        // before dividing:
        //
        //    (V + 16843009 / 2) / 16843009
        //
        // where:
        //
        //    16843009 / 2 = 8421504.5
        //
        // Using 8421504 ensures correct round-to-nearest behaviour:
        //
        //    8421504 -> 0
        //    8421505 -> 1
        //
        // The addition must be performed in 64-bit to avoid overflow for large
        // input values (for example uint.MaxValue).
        //
        // Final exact integer implementation:
        //
        //    ((ulong)V + 8421504) / 16843009
        (byte)((component + 8421504UL) / 16843009UL);

    /// <summary>
    /// Repeats the byte in both halves of a word.
    /// </summary>
    /// <param name="component">The 8-bit component.</param>
    /// <returns>The 16-bit code for the same intensity.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort From8BitTo16Bit(byte component)
        => (ushort)(component * 257);

    /// <summary>
    /// Repeats the word in both halves of a 32-bit component.
    /// </summary>
    /// <param name="component">The 16-bit component.</param>
    /// <returns>The 32-bit code for the same intensity.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint From16BitTo32Bit(ushort component)
        => component * 65537U;

    /// <summary>
    /// Repeats the byte in all four bytes of a 32-bit component.
    /// </summary>
    /// <param name="component">The 8-bit component.</param>
    /// <returns>The 32-bit code for the same intensity.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint From8BitTo32Bit(byte component)
        => component * 16843009U;

    /// <summary>
    /// Scales a normalized component to an unsigned 32-bit integer.
    /// </summary>
    /// <remarks>A float rounds uint.MaxValue to 2^32. A double stores the scale exactly.</remarks>
    /// <param name="component">The finite component in the range [0, 1].</param>
    /// <returns>The nearest integer. Ties round to even.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint FromScaledFloatTo32Bit(float component)
        => (uint)Math.Round(component * (double)uint.MaxValue);

    /// <summary>
    /// Scales an unsigned component to the nearest code at the destination bit depth.
    /// </summary>
    /// <remarks>
    /// The Direct3D 11.3 Functional Specification, sections 3.2.3.5 and 3.2.3.6, gives the UNORM to FLOAT and FLOAT to
    /// UNORM conversions. With exact arithmetic, the two conversions in sequence give this result. See
    /// https://microsoft.github.io/DirectX-Specs/d3d/archive/D3D11_3_FunctionalSpec.htm.
    /// <para/>
    /// The source maximum is odd. An exact midpoint requires
    /// <c>2 * value * destinationMax = sourceMax * (2k + 1)</c> for an integer <c>k</c>.
    /// The left side is even and the right side is odd. Thus a midpoint is impossible.
    /// Adding half the source maximum before integer division rounds the result to the nearest code.
    /// <para/>
    /// The product of two 16-bit codes and the rounding offset fit in 32 bits. Larger codes need a 64-bit product.
    /// For a constant divisor, the JIT can replace division with a multiply and a shift.
    /// </remarks>
    /// <param name="value">The value, from 0 to <paramref name="sourceMax"/>.</param>
    /// <param name="sourceMax">The maximum value at the source bit depth.</param>
    /// <param name="destinationMax">The maximum value at the destination bit depth.</param>
    /// <returns>The scaled value, from 0 to <paramref name="destinationMax"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ScaleUnorm(uint value, uint sourceMax, uint destinationMax)
        => sourceMax <= ushort.MaxValue && destinationMax <= ushort.MaxValue
            ? ((value * destinationMax) + (sourceMax / 2)) / sourceMax
            : (uint)((((ulong)value * destinationMax) + (sourceMax / 2)) / sourceMax);

    /// <summary>
    /// Converts an associated word directly to a straight unsigned component.
    /// </summary>
    /// <param name="value">The stored component.</param>
    /// <param name="alpha">The stored alpha. Zero preserves the stored color.</param>
    /// <param name="maximum">The largest destination code.</param>
    /// <returns>The bounded component rounded to the nearest even code at a midpoint.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Unassociate(ushort value, ushort alpha, uint maximum)
    {
        // A zero alpha has no inverse. In that case, the full word range preserves the stored color.
        // The product needs at most 48 bits. A double represents it exactly.
        // An even divisor can give an exact midpoint. Math.Round selects the even code.
        uint divisor = alpha == 0 ? ushort.MaxValue : alpha;
        return value >= divisor ? maximum : (uint)Math.Round(((double)value * maximum) / divisor);
    }

    /// <summary>
    /// Returns how many bits are required to store the specified number of colors.
    /// The result is the ceiling of log2(colors), and at least 1.
    /// </summary>
    /// <param name="colors">The number of colors.</param>
    /// <returns>
    /// The <see cref="int"/>
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetBitsNeededForColorDepth(int colors)
        => colors <= 2 ? 1 : BitOperations.Log2((uint)(colors - 1)) + 1;

    /// <summary>
    /// Returns how many colors will be created by the specified number of bits.
    /// </summary>
    /// <param name="bitDepth">The bit depth.</param>
    /// <returns>The <see cref="int"/></returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetColorCountForBitDepth(int bitDepth)
        => 1 << bitDepth;

    /// <summary>
    /// Transforms a vector by the color matrix.
    /// </summary>
    /// <param name="vector">The source vector.</param>
    /// <param name="matrix">The transformation color matrix.</param>
    /// <returns>The transformed vector.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 Transform(Vector4 vector, ColorMatrix matrix)
        => Transform(vector.AsVector128(), in matrix.AsROImpl()).AsVector4();

    /// <summary>
    /// Transforms each vector by the color matrix.
    /// </summary>
    /// <param name="vectors">The vectors to transform in place.</param>
    /// <param name="matrix">The transformation color matrix.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Transform(Span<Vector4> vectors, ColorMatrix matrix)
    {
        // Get the read-only view of the rows once. The loop only reads its fields.
        ref readonly ColorMatrix.Impl rows = ref matrix.AsROImpl();

        for (int i = 0; i < vectors.Length; i++)
        {
            vectors[i] = Transform(vectors[i].AsVector128(), in rows).AsVector4();
        }
    }

    /// <summary>
    /// Transforms one RGBA vector by the rows of a color matrix.
    /// </summary>
    /// <remarks>
    /// This follows the runtime form of <see cref="Vector4.Transform(Vector4, Matrix4x4)"/>. Each component of the vector
    /// is broadcast and multiplied by its matrix row, and the products are added with the runtime multiply-add estimate.
    /// The fifth row is the offset, so it is added last.
    /// </remarks>
    /// <param name="vector">The source vector.</param>
    /// <param name="matrix">The rows of the color matrix. The method only reads the row fields.</param>
    /// <returns>The transformed vector.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Transform(Vector128<float> vector, in ColorMatrix.Impl matrix)
    {
        Vector128<float> result = matrix.X.AsVector128() * vector.GetElement(0);
        result = Vector128.MultiplyAddEstimate(matrix.Y.AsVector128(), Vector128.Create(vector.GetElement(1)), result);
        result = Vector128.MultiplyAddEstimate(matrix.Z.AsVector128(), Vector128.Create(vector.GetElement(2)), result);
        result = Vector128.MultiplyAddEstimate(matrix.W.AsVector128(), Vector128.Create(vector.GetElement(3)), result);

        return result + matrix.V.AsVector128();
    }

    /// <summary>
    /// Clamps the value to the inclusive bounds. NaN maps to <paramref name="min"/>.
    /// In-range values retain their bits, including signed zero.
    /// </summary>
    /// <param name="value">The value to clamp.</param>
    /// <param name="min">The minimum inclusive finite value.</param>
    /// <param name="max">The maximum inclusive finite value.</param>
    /// <returns>The clamped <see cref="float"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float ClampToFinite(float value, float min, float max) => ClampToFinite<float>(value, min, max);

    /// <summary>
    /// Clamps the value to the inclusive bounds. NaN maps to <paramref name="min"/>.
    /// In-range values retain their bits, including signed zero.
    /// </summary>
    /// <param name="value">The value to clamp.</param>
    /// <param name="min">The minimum inclusive finite value.</param>
    /// <param name="max">The maximum inclusive finite value.</param>
    /// <returns>The clamped <see cref="double"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double ClampToFinite(double value, double min, double max) => ClampToFinite<double>(value, min, max);

    /// <summary>
    /// Clamps components to the inclusive bounds. NaN maps to <paramref name="min"/>.
    /// In-range components retain their bits, including signed zero.
    /// </summary>
    /// <param name="value">The components to clamp.</param>
    /// <param name="min">The inclusive finite lower bounds.</param>
    /// <param name="max">The inclusive finite upper bounds.</param>
    /// <returns>The clamped components.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector2 ClampToFinite(Vector2 value, Vector2 min, Vector2 max)
        => ClampToFinite(value.AsVector128(), min.AsVector128(), max.AsVector128()).AsVector2();

    /// <summary>
    /// Clamps components to the inclusive bounds. NaN maps to <paramref name="min"/>.
    /// In-range components retain their bits, including signed zero.
    /// </summary>
    /// <param name="value">The components to clamp.</param>
    /// <param name="min">The inclusive finite lower bounds.</param>
    /// <param name="max">The inclusive finite upper bounds.</param>
    /// <returns>The clamped components.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector3 ClampToFinite(Vector3 value, Vector3 min, Vector3 max)
        => ClampToFinite(value.AsVector128(), min.AsVector128(), max.AsVector128()).AsVector3();

    /// <summary>
    /// Clamps components to the inclusive bounds. NaN maps to <paramref name="min"/>.
    /// In-range components retain their bits, including signed zero.
    /// </summary>
    /// <typeparam name="T">The component type.</typeparam>
    /// <param name="value">The components to clamp.</param>
    /// <param name="min">The inclusive finite lower bounds.</param>
    /// <param name="max">The inclusive finite upper bounds.</param>
    /// <returns>The clamped components.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<T> ClampToFinite<T>(Vector128<T> value, Vector128<T> min, Vector128<T> max)
        where T : struct, IFloatingPointIeee754<T>
    {
        // Ordered comparisons map NaN to min and preserve in-range signed zero on every runtime.
        Vector128<T> lowerClamped = Vector128.ConditionalSelect(Vector128.GreaterThanOrEqual(value, min), value, min);
        return Vector128.ConditionalSelect(Vector128.GreaterThan(value, max), max, lowerClamped);
    }

    /// <summary>
    /// Clamps components to the inclusive bounds. NaN maps to <paramref name="min"/>.
    /// In-range components retain their bits, including signed zero.
    /// </summary>
    /// <typeparam name="T">The component type.</typeparam>
    /// <param name="value">The components to clamp.</param>
    /// <param name="min">The inclusive finite lower bounds.</param>
    /// <param name="max">The inclusive finite upper bounds.</param>
    /// <returns>The clamped components.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<T> ClampToFinite<T>(Vector256<T> value, Vector256<T> min, Vector256<T> max)
        where T : struct, IFloatingPointIeee754<T>
    {
        // Ordered comparisons map NaN to min and preserve in-range signed zero on every runtime.
        Vector256<T> lowerClamped = Vector256.ConditionalSelect(Vector256.GreaterThanOrEqual(value, min), value, min);
        return Vector256.ConditionalSelect(Vector256.GreaterThan(value, max), max, lowerClamped);
    }

    /// <summary>
    /// Clamps components to the inclusive bounds. NaN maps to <paramref name="min"/>.
    /// In-range components retain their bits, including signed zero.
    /// </summary>
    /// <typeparam name="T">The component type.</typeparam>
    /// <param name="value">The components to clamp.</param>
    /// <param name="min">The inclusive finite lower bounds.</param>
    /// <param name="max">The inclusive finite upper bounds.</param>
    /// <returns>The clamped components.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<T> ClampToFinite<T>(Vector512<T> value, Vector512<T> min, Vector512<T> max)
        where T : struct, IFloatingPointIeee754<T>
    {
        // Ordered comparisons map NaN to min and preserve in-range signed zero on every runtime.
        Vector512<T> lowerClamped = Vector512.ConditionalSelect(Vector512.GreaterThanOrEqual(value, min), value, min);
        return Vector512.ConditionalSelect(Vector512.GreaterThan(value, max), max, lowerClamped);
    }

    /// <summary>
    /// Clamps components to the inclusive bounds. NaN maps to <paramref name="min"/>.
    /// In-range components retain their bits, including signed zero.
    /// </summary>
    /// <param name="value">The value to clamp.</param>
    /// <param name="min">The minimum inclusive finite value.</param>
    /// <param name="max">The maximum inclusive finite value.</param>
    /// <returns>The clamped <see cref="Vector4"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4 ClampToFinite(Vector4 value, Vector4 min, Vector4 max)
        => Vector128.IsHardwareAccelerated
            ? ClampToFinite(value.AsVector128(), min.AsVector128(), max.AsVector128()).AsVector4()
            : new Vector4(
                ClampToFinite(value.X, min.X, max.X),
                ClampToFinite(value.Y, min.Y, max.Y),
                ClampToFinite(value.Z, min.Z, max.Z),
                ClampToFinite(value.W, min.W, max.W));

    /// <summary>
    /// Clamps the span values to the inclusive bounds. NaN maps to <paramref name="min"/>.
    /// In-range values retain their bits, including signed zero.
    /// </summary>
    /// <param name="span">The span containing the values to clamp.</param>
    /// <param name="min">The minimum inclusive finite value.</param>
    /// <param name="max">The maximum inclusive finite value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ClampToFinite(Span<float> span, float min, float max)
        => ClampToFinite<float>(span, min, max);

    /// <summary>
    /// Clamps the span values to the inclusive bounds. NaN maps to <paramref name="min"/>.
    /// In-range values retain their bits, including signed zero.
    /// </summary>
    /// <param name="span">The span containing the values to clamp.</param>
    /// <param name="min">The minimum inclusive finite value.</param>
    /// <param name="max">The maximum inclusive finite value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ClampToFinite(Span<double> span, double min, double max)
        => ClampToFinite<double>(span, min, max);

    /// <summary>
    /// Clamps a component to the inclusive bounds. NaN maps to <paramref name="min"/>.
    /// In-range values retain their bits, including signed zero.
    /// </summary>
    /// <typeparam name="T">The component type.</typeparam>
    /// <param name="value">The component to clamp.</param>
    /// <param name="min">The inclusive finite lower bound.</param>
    /// <param name="max">The inclusive finite upper bound.</param>
    /// <returns>The clamped component.</returns>
    /// <remarks>Ordered comparisons map NaN to the lower bound. Values in range retain their bits, including signed zero.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T ClampToFinite<T>(T value, T min, T max)
        where T : struct, IFloatingPointIeee754<T>
        => value > max ? max : value >= min ? value : min;

    /// <summary>
    /// Applies the scalar NaN and signed-zero rules to floating-point spans in place.
    /// </summary>
    /// <typeparam name="T">The component type.</typeparam>
    /// <param name="span">The components to clamp.</param>
    /// <param name="min">The inclusive finite lower bound.</param>
    /// <param name="max">The inclusive finite upper bound.</param>
    private static void ClampToFinite<T>(Span<T> span, T min, T max)
        where T : struct, IFloatingPointIeee754<T>
    {
        ref T start = ref MemoryMarshal.GetReference(span);
        int i = 0;

        // Each register uses the same ClampToFinite overload as individual vector callers. Descending widths consume
        // the remainder without overlapping stores, and the final components use the scalar overload.
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<T> lower = Vector512.Create(min);
            Vector512<T> upper = Vector512.Create(max);

            for (; i <= span.Length - Vector512<T>.Count; i += Vector512<T>.Count)
            {
                Vector512<T> value = Vector512.LoadUnsafe(ref start, (nuint)i);
                ClampToFinite(value, lower, upper).StoreUnsafe(ref start, (nuint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<T> lower = Vector256.Create(min);
            Vector256<T> upper = Vector256.Create(max);

            for (; i <= span.Length - Vector256<T>.Count; i += Vector256<T>.Count)
            {
                Vector256<T> value = Vector256.LoadUnsafe(ref start, (nuint)i);
                ClampToFinite(value, lower, upper).StoreUnsafe(ref start, (nuint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<T> lower = Vector128.Create(min);
            Vector128<T> upper = Vector128.Create(max);

            for (; i <= span.Length - Vector128<T>.Count; i += Vector128<T>.Count)
            {
                Vector128<T> value = Vector128.LoadUnsafe(ref start, (nuint)i);
                ClampToFinite(value, lower, upper).StoreUnsafe(ref start, (nuint)i);
            }
        }

        for (; i < span.Length; i++)
        {
            ref T value = ref Unsafe.Add(ref start, (uint)i);
            value = ClampToFinite(value, min, max);
        }
    }
}
