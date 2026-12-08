// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Metadata.Profiles.Cicp;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.ColorProfiles.Companding;

/// <content>
/// Provides scalar and SIMD curves for each H.273 transfer family.
/// </content>
internal static partial class CicpCompanding
{
    /// <summary>
    /// Converts base-ten logarithms and powers to base-two logarithms and powers: log2(10).
    /// </summary>
    private const float LogTwoOfTen = 3.321928094887362F;

    /// <summary>
    /// Converts nonlinear signal values to their H.273 linear-domain values using the selected SIMD width.
    /// </summary>
    /// <param name="transferCharacteristics">The signaled transfer characteristics.</param>
    /// <param name="value">The nonlinear signal values.</param>
    /// <returns>The corresponding linear-domain values.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> ToLinearCore(CicpTransferCharacteristics transferCharacteristics, Vector128<float> value)
    {
        switch (transferCharacteristics)
        {
            case CicpTransferCharacteristics.ItuRBt709_6:
            case CicpTransferCharacteristics.ItuRBt601_7:
            case CicpTransferCharacteristics.ItuRBt2020_2_10bit:
            case CicpTransferCharacteristics.ItuRBt2020_2_12bit:
                return CompandingUtilities.Expand<Bt709Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Gamma2_2:
                return CompandingUtilities.Expand<Gamma22Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Gamma2_8:
                return CompandingUtilities.Expand<Gamma28Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.SmpteSt240:
                return CompandingUtilities.Expand<Smpte240Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Linear:
                return CompandingUtilities.Expand<LinearCurve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Log100:
                return CompandingUtilities.Expand<Log100Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Log100Sqrt:
                return CompandingUtilities.Expand<Log100SqrtCurve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Iec61966_2_4:
                return CompandingUtilities.Expand<Iec61966Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.ItuRBt1361_0:
                return CompandingUtilities.Expand<Bt1361Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Iec61966_2_1:
                return CompandingUtilities.Expand<CompandingUtilities.SymmetricCurve<SRgbCompanding.PowerCurve<SrgbCoefficients>>>(
                    value,
                    PixelColorRange.Extended);
            case CicpTransferCharacteristics.SmpteSt2084:
                return CompandingUtilities.Expand<PqCurve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.SmpteSt428_1:
                return CompandingUtilities.Expand<Smpte428Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.AribStdB67:
                return CompandingUtilities.Expand<HlgCurve>(value, PixelColorRange.Extended);
            default:
                return CompandingUtilities.Expand<Bt709Curve>(value, PixelColorRange.Extended);
        }
    }

    /// <summary>
    /// Converts nonlinear signal values to their H.273 linear-domain values using the selected SIMD width.
    /// </summary>
    /// <param name="transferCharacteristics">The signaled transfer characteristics.</param>
    /// <param name="value">The nonlinear signal values.</param>
    /// <returns>The corresponding linear-domain values.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> ToLinearCore(CicpTransferCharacteristics transferCharacteristics, Vector256<float> value)
    {
        switch (transferCharacteristics)
        {
            case CicpTransferCharacteristics.ItuRBt709_6:
            case CicpTransferCharacteristics.ItuRBt601_7:
            case CicpTransferCharacteristics.ItuRBt2020_2_10bit:
            case CicpTransferCharacteristics.ItuRBt2020_2_12bit:
                return CompandingUtilities.Expand<Bt709Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Gamma2_2:
                return CompandingUtilities.Expand<Gamma22Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Gamma2_8:
                return CompandingUtilities.Expand<Gamma28Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.SmpteSt240:
                return CompandingUtilities.Expand<Smpte240Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Linear:
                return CompandingUtilities.Expand<LinearCurve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Log100:
                return CompandingUtilities.Expand<Log100Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Log100Sqrt:
                return CompandingUtilities.Expand<Log100SqrtCurve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Iec61966_2_4:
                return CompandingUtilities.Expand<Iec61966Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.ItuRBt1361_0:
                return CompandingUtilities.Expand<Bt1361Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Iec61966_2_1:
                return CompandingUtilities.Expand<CompandingUtilities.SymmetricCurve<SRgbCompanding.PowerCurve<SrgbCoefficients>>>(
                    value,
                    PixelColorRange.Extended);
            case CicpTransferCharacteristics.SmpteSt2084:
                return CompandingUtilities.Expand<PqCurve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.SmpteSt428_1:
                return CompandingUtilities.Expand<Smpte428Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.AribStdB67:
                return CompandingUtilities.Expand<HlgCurve>(value, PixelColorRange.Extended);
            default:
                return CompandingUtilities.Expand<Bt709Curve>(value, PixelColorRange.Extended);
        }
    }

    /// <summary>
    /// Converts nonlinear signal values to their H.273 linear-domain values using the selected SIMD width.
    /// </summary>
    /// <param name="transferCharacteristics">The signaled transfer characteristics.</param>
    /// <param name="value">The nonlinear signal values.</param>
    /// <returns>The corresponding linear-domain values.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> ToLinearCore(CicpTransferCharacteristics transferCharacteristics, Vector512<float> value)
    {
        switch (transferCharacteristics)
        {
            case CicpTransferCharacteristics.ItuRBt709_6:
            case CicpTransferCharacteristics.ItuRBt601_7:
            case CicpTransferCharacteristics.ItuRBt2020_2_10bit:
            case CicpTransferCharacteristics.ItuRBt2020_2_12bit:
                return CompandingUtilities.Expand<Bt709Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Gamma2_2:
                return CompandingUtilities.Expand<Gamma22Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Gamma2_8:
                return CompandingUtilities.Expand<Gamma28Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.SmpteSt240:
                return CompandingUtilities.Expand<Smpte240Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Linear:
                return CompandingUtilities.Expand<LinearCurve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Log100:
                return CompandingUtilities.Expand<Log100Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Log100Sqrt:
                return CompandingUtilities.Expand<Log100SqrtCurve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Iec61966_2_4:
                return CompandingUtilities.Expand<Iec61966Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.ItuRBt1361_0:
                return CompandingUtilities.Expand<Bt1361Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Iec61966_2_1:
                return CompandingUtilities.Expand<CompandingUtilities.SymmetricCurve<SRgbCompanding.PowerCurve<SrgbCoefficients>>>(
                    value,
                    PixelColorRange.Extended);
            case CicpTransferCharacteristics.SmpteSt2084:
                return CompandingUtilities.Expand<PqCurve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.SmpteSt428_1:
                return CompandingUtilities.Expand<Smpte428Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.AribStdB67:
                return CompandingUtilities.Expand<HlgCurve>(value, PixelColorRange.Extended);
            default:
                return CompandingUtilities.Expand<Bt709Curve>(value, PixelColorRange.Extended);
        }
    }

    /// <summary>
    /// Converts linear signal values to their H.273 nonlinear-domain values using the selected SIMD width.
    /// </summary>
    /// <param name="transferCharacteristics">The signaled transfer characteristics.</param>
    /// <param name="value">The linear signal values.</param>
    /// <returns>The corresponding nonlinear-domain values.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> ToGammaCore(CicpTransferCharacteristics transferCharacteristics, Vector128<float> value)
    {
        switch (transferCharacteristics)
        {
            case CicpTransferCharacteristics.ItuRBt709_6:
            case CicpTransferCharacteristics.ItuRBt601_7:
            case CicpTransferCharacteristics.ItuRBt2020_2_10bit:
            case CicpTransferCharacteristics.ItuRBt2020_2_12bit:
                return CompandingUtilities.Compress<Bt709Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Gamma2_2:
                return CompandingUtilities.Compress<Gamma22Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Gamma2_8:
                return CompandingUtilities.Compress<Gamma28Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.SmpteSt240:
                return CompandingUtilities.Compress<Smpte240Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Linear:
                return CompandingUtilities.Compress<LinearCurve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Log100:
                return CompandingUtilities.Compress<Log100Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Log100Sqrt:
                return CompandingUtilities.Compress<Log100SqrtCurve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Iec61966_2_4:
                return CompandingUtilities.Compress<Iec61966Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.ItuRBt1361_0:
                return CompandingUtilities.Compress<Bt1361Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Iec61966_2_1:
                return CompandingUtilities.Compress<CompandingUtilities.SymmetricCurve<SRgbCompanding.PowerCurve<SrgbCoefficients>>>(
                    value,
                    PixelColorRange.Extended);
            case CicpTransferCharacteristics.SmpteSt2084:
                return CompandingUtilities.Compress<PqCurve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.SmpteSt428_1:
                return CompandingUtilities.Compress<Smpte428Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.AribStdB67:
                return CompandingUtilities.Compress<HlgCurve>(value, PixelColorRange.Extended);
            default:
                return CompandingUtilities.Compress<Bt709Curve>(value, PixelColorRange.Extended);
        }
    }

    /// <summary>
    /// Converts linear signal values to their H.273 nonlinear-domain values using the selected SIMD width.
    /// </summary>
    /// <param name="transferCharacteristics">The signaled transfer characteristics.</param>
    /// <param name="value">The linear signal values.</param>
    /// <returns>The corresponding nonlinear-domain values.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> ToGammaCore(CicpTransferCharacteristics transferCharacteristics, Vector256<float> value)
    {
        switch (transferCharacteristics)
        {
            case CicpTransferCharacteristics.ItuRBt709_6:
            case CicpTransferCharacteristics.ItuRBt601_7:
            case CicpTransferCharacteristics.ItuRBt2020_2_10bit:
            case CicpTransferCharacteristics.ItuRBt2020_2_12bit:
                return CompandingUtilities.Compress<Bt709Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Gamma2_2:
                return CompandingUtilities.Compress<Gamma22Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Gamma2_8:
                return CompandingUtilities.Compress<Gamma28Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.SmpteSt240:
                return CompandingUtilities.Compress<Smpte240Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Linear:
                return CompandingUtilities.Compress<LinearCurve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Log100:
                return CompandingUtilities.Compress<Log100Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Log100Sqrt:
                return CompandingUtilities.Compress<Log100SqrtCurve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Iec61966_2_4:
                return CompandingUtilities.Compress<Iec61966Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.ItuRBt1361_0:
                return CompandingUtilities.Compress<Bt1361Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Iec61966_2_1:
                return CompandingUtilities.Compress<CompandingUtilities.SymmetricCurve<SRgbCompanding.PowerCurve<SrgbCoefficients>>>(
                    value,
                    PixelColorRange.Extended);
            case CicpTransferCharacteristics.SmpteSt2084:
                return CompandingUtilities.Compress<PqCurve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.SmpteSt428_1:
                return CompandingUtilities.Compress<Smpte428Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.AribStdB67:
                return CompandingUtilities.Compress<HlgCurve>(value, PixelColorRange.Extended);
            default:
                return CompandingUtilities.Compress<Bt709Curve>(value, PixelColorRange.Extended);
        }
    }

    /// <summary>
    /// Converts linear signal values to their H.273 nonlinear-domain values using the selected SIMD width.
    /// </summary>
    /// <param name="transferCharacteristics">The signaled transfer characteristics.</param>
    /// <param name="value">The linear signal values.</param>
    /// <returns>The corresponding nonlinear-domain values.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> ToGammaCore(CicpTransferCharacteristics transferCharacteristics, Vector512<float> value)
    {
        switch (transferCharacteristics)
        {
            case CicpTransferCharacteristics.ItuRBt709_6:
            case CicpTransferCharacteristics.ItuRBt601_7:
            case CicpTransferCharacteristics.ItuRBt2020_2_10bit:
            case CicpTransferCharacteristics.ItuRBt2020_2_12bit:
                return CompandingUtilities.Compress<Bt709Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Gamma2_2:
                return CompandingUtilities.Compress<Gamma22Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Gamma2_8:
                return CompandingUtilities.Compress<Gamma28Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.SmpteSt240:
                return CompandingUtilities.Compress<Smpte240Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Linear:
                return CompandingUtilities.Compress<LinearCurve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Log100:
                return CompandingUtilities.Compress<Log100Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Log100Sqrt:
                return CompandingUtilities.Compress<Log100SqrtCurve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Iec61966_2_4:
                return CompandingUtilities.Compress<Iec61966Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.ItuRBt1361_0:
                return CompandingUtilities.Compress<Bt1361Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.Iec61966_2_1:
                return CompandingUtilities.Compress<CompandingUtilities.SymmetricCurve<SRgbCompanding.PowerCurve<SrgbCoefficients>>>(
                    value,
                    PixelColorRange.Extended);
            case CicpTransferCharacteristics.SmpteSt2084:
                return CompandingUtilities.Compress<PqCurve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.SmpteSt428_1:
                return CompandingUtilities.Compress<Smpte428Curve>(value, PixelColorRange.Extended);
            case CicpTransferCharacteristics.AribStdB67:
                return CompandingUtilities.Compress<HlgCurve>(value, PixelColorRange.Extended);
            default:
                return CompandingUtilities.Compress<Bt709Curve>(value, PixelColorRange.Extended);
        }
    }

    /// <summary>
    /// The ITU-T H.273 coefficients for the Rec. 709 curve shape.
    /// </summary>
    private readonly struct Bt709Coefficients : CompandingUtilities.ITransferCoefficients
    {
        /// <inheritdoc/>
        public static float Scale => Bt709Alpha;

        /// <inheritdoc/>
        public static float Offset => Bt709Alpha - 1F;

        /// <inheritdoc/>
        public static float NonlinearThreshold => Rec709Companding.LinearSlope * Bt709Beta;

        /// <inheritdoc/>
        public static float LinearThreshold => Bt709Beta;
    }

    /// <summary>
    /// Applies the ItuRBt709_6 transfer curve with its specified coefficients and range rules.
    /// </summary>
    private readonly struct Bt709Curve : CompandingUtilities.ICompandingCurve
    {
        /// <summary>
        /// Applies the inverse BT.709-family opto-electronic transfer function.
        /// </summary>
        /// <param name="value">The nonlinear signal value.</param>
        /// <returns>The linear signal value.</returns>
        public static float Expand(float value)
        {
            if (value < 0F)
            {
                return 0F;
            }

            if (value < Rec709Companding.LinearSlope * Bt709Beta)
            {
                return value / Rec709Companding.LinearSlope;
            }

            return value < 1F
                ? Rec709Companding.Curve<Bt709Coefficients>.Expand(value)
                : 1F;
        }

        /// <summary>
        /// Applies the inverse BT.709-family opto-electronic transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The nonlinear signal values.</param>
        /// <returns>The linear signal values.</returns>
        public static Vector128<float> Expand(Vector128<float> value)
        {
            Vector128<float> zero = Vector128.Create(0F);
            Vector128<float> one = Vector128.Create(1F);
            Vector128<float> converted = Rec709Companding.Curve<Bt709Coefficients>.Expand(value);

            // H.273 limits this curve to [0,1]. The shared curve does not limit extended RGB. Thus this method limits the input.
            // Keep the original comparison order, including the result for nonfinite input.
            Vector128<float> bounded = Vector128.ConditionalSelect(Vector128.LessThan(value, one), converted, one);
            return Vector128.ConditionalSelect(Vector128.LessThan(value, zero), zero, bounded);
        }

        /// <summary>
        /// Applies the inverse BT.709-family opto-electronic transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The nonlinear signal values.</param>
        /// <returns>The linear signal values.</returns>
        public static Vector256<float> Expand(Vector256<float> value)
        {
            Vector256<float> zero = Vector256.Create(0F);
            Vector256<float> one = Vector256.Create(1F);
            Vector256<float> converted = Rec709Companding.Curve<Bt709Coefficients>.Expand(value);

            // H.273 limits this curve to [0,1]. The shared curve does not limit extended RGB. Thus this method limits the input.
            // Keep the original comparison order, including the result for nonfinite input.
            Vector256<float> bounded = Vector256.ConditionalSelect(Vector256.LessThan(value, one), converted, one);
            return Vector256.ConditionalSelect(Vector256.LessThan(value, zero), zero, bounded);
        }

        /// <summary>
        /// Applies the inverse BT.709-family opto-electronic transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The nonlinear signal values.</param>
        /// <returns>The linear signal values.</returns>
        public static Vector512<float> Expand(Vector512<float> value)
        {
            Vector512<float> zero = Vector512.Create(0F);
            Vector512<float> one = Vector512.Create(1F);
            Vector512<float> converted = Rec709Companding.Curve<Bt709Coefficients>.Expand(value);

            // H.273 limits this curve to [0,1]. The shared curve does not limit extended RGB. Thus this method limits the input.
            // Keep the original comparison order, including the result for nonfinite input.
            Vector512<float> bounded = Vector512.ConditionalSelect(Vector512.LessThan(value, one), converted, one);
            return Vector512.ConditionalSelect(Vector512.LessThan(value, zero), zero, bounded);
        }

        /// <summary>
        /// Applies the BT.709-family opto-electronic transfer function.
        /// </summary>
        /// <param name="value">The linear signal value.</param>
        /// <returns>The nonlinear signal value.</returns>
        public static float Compress(float value)
        {
            if (value < 0F)
            {
                return 0F;
            }

            if (value < Bt709Beta)
            {
                return value * Rec709Companding.LinearSlope;
            }

            return value < 1F
                ? Rec709Companding.Curve<Bt709Coefficients>.Compress(value)
                : 1F;
        }

        /// <summary>
        /// Applies the BT.709-family opto-electronic transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The linear signal values.</param>
        /// <returns>The nonlinear signal values.</returns>
        public static Vector128<float> Compress(Vector128<float> value)
        {
            Vector128<float> zero = Vector128.Create(0F);
            Vector128<float> one = Vector128.Create(1F);
            Vector128<float> converted = Rec709Companding.Curve<Bt709Coefficients>.Compress(value);

            // H.273 limits this curve to [0,1]. The shared curve does not limit extended RGB. Thus this method limits the input.
            // Keep the original comparison order, including the result for nonfinite input.
            Vector128<float> bounded = Vector128.ConditionalSelect(Vector128.LessThan(value, one), converted, one);
            return Vector128.ConditionalSelect(Vector128.LessThan(value, zero), zero, bounded);
        }

        /// <summary>
        /// Applies the BT.709-family opto-electronic transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The linear signal values.</param>
        /// <returns>The nonlinear signal values.</returns>
        public static Vector256<float> Compress(Vector256<float> value)
        {
            Vector256<float> zero = Vector256.Create(0F);
            Vector256<float> one = Vector256.Create(1F);
            Vector256<float> converted = Rec709Companding.Curve<Bt709Coefficients>.Compress(value);

            // H.273 limits this curve to [0,1]. The shared curve does not limit extended RGB. Thus this method limits the input.
            // Keep the original comparison order, including the result for nonfinite input.
            Vector256<float> bounded = Vector256.ConditionalSelect(Vector256.LessThan(value, one), converted, one);
            return Vector256.ConditionalSelect(Vector256.LessThan(value, zero), zero, bounded);
        }

        /// <summary>
        /// Applies the BT.709-family opto-electronic transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The linear signal values.</param>
        /// <returns>The nonlinear signal values.</returns>
        public static Vector512<float> Compress(Vector512<float> value)
        {
            Vector512<float> zero = Vector512.Create(0F);
            Vector512<float> one = Vector512.Create(1F);
            Vector512<float> converted = Rec709Companding.Curve<Bt709Coefficients>.Compress(value);

            // H.273 limits this curve to [0,1]. The shared curve does not limit extended RGB. Thus this method limits the input.
            // Keep the original comparison order, including the result for nonfinite input.
            Vector512<float> bounded = Vector512.ConditionalSelect(Vector512.LessThan(value, one), converted, one);
            return Vector512.ConditionalSelect(Vector512.LessThan(value, zero), zero, bounded);
        }
    }

    /// <summary>
    /// Applies the Gamma2_2 transfer curve with its specified coefficients and range rules.
    /// </summary>
    private readonly struct Gamma22Curve : CompandingUtilities.ICompandingCurve
    {
        /// <summary>
        /// The H.273 power exponent for this transfer characteristic.
        /// </summary>
        private const float Gamma = 2.2F;

        /// <inheritdoc/>
        public static float Expand(float value)
        {
            return Numerics.Pow(Math.Clamp(value, 0F, 1F), Gamma);
        }

        /// <inheritdoc/>
        public static Vector128<float> Expand(Vector128<float> value)
        {
            Vector128<float> zero = Vector128.Create(0F);
            Vector128<float> one = Vector128.Create(1F);

            return Vector128_.Pow(Vector128.Min(Vector128.Max(value, zero), one), Gamma);
        }

        /// <inheritdoc/>
        public static Vector256<float> Expand(Vector256<float> value)
        {
            Vector256<float> zero = Vector256.Create(0F);
            Vector256<float> one = Vector256.Create(1F);

            return Vector256_.Pow(Vector256.Min(Vector256.Max(value, zero), one), Gamma);
        }

        /// <inheritdoc/>
        public static Vector512<float> Expand(Vector512<float> value)
        {
            Vector512<float> zero = Vector512.Create(0F);
            Vector512<float> one = Vector512.Create(1F);

            return Vector512_.Pow(Vector512.Min(Vector512.Max(value, zero), one), Gamma);
        }

        /// <inheritdoc/>
        public static float Compress(float value)
        {
            return Numerics.Pow(Math.Clamp(value, 0F, 1F), 1F / Gamma);
        }

        /// <inheritdoc/>
        public static Vector128<float> Compress(Vector128<float> value)
        {
            Vector128<float> zero = Vector128.Create(0F);
            Vector128<float> one = Vector128.Create(1F);

            return Vector128_.Pow(Vector128.Min(Vector128.Max(value, zero), one), 1F / Gamma);
        }

        /// <inheritdoc/>
        public static Vector256<float> Compress(Vector256<float> value)
        {
            Vector256<float> zero = Vector256.Create(0F);
            Vector256<float> one = Vector256.Create(1F);

            return Vector256_.Pow(Vector256.Min(Vector256.Max(value, zero), one), 1F / Gamma);
        }

        /// <inheritdoc/>
        public static Vector512<float> Compress(Vector512<float> value)
        {
            Vector512<float> zero = Vector512.Create(0F);
            Vector512<float> one = Vector512.Create(1F);

            return Vector512_.Pow(Vector512.Min(Vector512.Max(value, zero), one), 1F / Gamma);
        }
    }

    /// <summary>
    /// Applies the Gamma2_8 transfer curve with its specified coefficients and range rules.
    /// </summary>
    private readonly struct Gamma28Curve : CompandingUtilities.ICompandingCurve
    {
        /// <summary>
        /// The H.273 power exponent for this transfer characteristic.
        /// </summary>
        private const float Gamma = 2.8F;

        /// <inheritdoc/>
        public static float Expand(float value)
        {
            return Numerics.Pow(Math.Clamp(value, 0F, 1F), Gamma);
        }

        /// <inheritdoc/>
        public static Vector128<float> Expand(Vector128<float> value)
        {
            Vector128<float> zero = Vector128.Create(0F);
            Vector128<float> one = Vector128.Create(1F);

            return Vector128_.Pow(Vector128.Min(Vector128.Max(value, zero), one), Gamma);
        }

        /// <inheritdoc/>
        public static Vector256<float> Expand(Vector256<float> value)
        {
            Vector256<float> zero = Vector256.Create(0F);
            Vector256<float> one = Vector256.Create(1F);

            return Vector256_.Pow(Vector256.Min(Vector256.Max(value, zero), one), Gamma);
        }

        /// <inheritdoc/>
        public static Vector512<float> Expand(Vector512<float> value)
        {
            Vector512<float> zero = Vector512.Create(0F);
            Vector512<float> one = Vector512.Create(1F);

            return Vector512_.Pow(Vector512.Min(Vector512.Max(value, zero), one), Gamma);
        }

        /// <inheritdoc/>
        public static float Compress(float value)
        {
            return Numerics.Pow(Math.Clamp(value, 0F, 1F), 1F / Gamma);
        }

        /// <inheritdoc/>
        public static Vector128<float> Compress(Vector128<float> value)
        {
            Vector128<float> zero = Vector128.Create(0F);
            Vector128<float> one = Vector128.Create(1F);

            return Vector128_.Pow(Vector128.Min(Vector128.Max(value, zero), one), 1F / Gamma);
        }

        /// <inheritdoc/>
        public static Vector256<float> Compress(Vector256<float> value)
        {
            Vector256<float> zero = Vector256.Create(0F);
            Vector256<float> one = Vector256.Create(1F);

            return Vector256_.Pow(Vector256.Min(Vector256.Max(value, zero), one), 1F / Gamma);
        }

        /// <inheritdoc/>
        public static Vector512<float> Compress(Vector512<float> value)
        {
            Vector512<float> zero = Vector512.Create(0F);
            Vector512<float> one = Vector512.Create(1F);

            return Vector512_.Pow(Vector512.Min(Vector512.Max(value, zero), one), 1F / Gamma);
        }
    }

    /// <summary>
    /// Applies the SmpteSt240 transfer curve with its specified coefficients and range rules.
    /// </summary>
    private readonly struct Smpte240Curve : CompandingUtilities.ICompandingCurve
    {
        /// <summary>
        /// Applies the inverse SMPTE ST 240 opto-electronic transfer function.
        /// </summary>
        /// <param name="value">The nonlinear signal value.</param>
        /// <returns>The linear signal value.</returns>
        public static float Expand(float value)
        {
            if (value < 0F)
            {
                return 0F;
            }

            if (value < 4F * Smpte240Beta)
            {
                return value / 4F;
            }

            return value < 1F
                ? Numerics.Pow((value + (Smpte240Alpha - 1F)) / Smpte240Alpha, 1F / Rec709Companding.CompressExponent)
                : 1F;
        }

        /// <summary>
        /// Applies the inverse SMPTE ST 240 opto-electronic transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The nonlinear signal values.</param>
        /// <returns>The linear signal values.</returns>
        public static Vector128<float> Expand(Vector128<float> value)
        {
            Vector128<float> zero = Vector128.Create(0F);
            Vector128<float> one = Vector128.Create(1F);
            Vector128<float> linear = Vector128.Divide(value, Vector128.Create(4F));
            Vector128<float> baseValue = Vector128.Divide(Vector128.Add(value, Vector128.Create(Smpte240Alpha - 1F)), Vector128.Create(Smpte240Alpha));
            Vector128<float> nonlinear = Vector128_.Pow(Vector128.Max(baseValue, zero), 1F / Rec709Companding.CompressExponent);
            Vector128<float> belowOne = Vector128.ConditionalSelect(Vector128.LessThan(value, Vector128.Create(4F * Smpte240Beta)), linear, nonlinear);
            Vector128<float> bounded = Vector128.ConditionalSelect(Vector128.LessThan(value, one), belowOne, one);
            return Vector128.ConditionalSelect(Vector128.LessThan(value, zero), zero, bounded);
        }

        /// <summary>
        /// Applies the inverse SMPTE ST 240 opto-electronic transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The nonlinear signal values.</param>
        /// <returns>The linear signal values.</returns>
        public static Vector256<float> Expand(Vector256<float> value)
        {
            Vector256<float> zero = Vector256.Create(0F);
            Vector256<float> one = Vector256.Create(1F);
            Vector256<float> linear = Vector256.Divide(value, Vector256.Create(4F));
            Vector256<float> baseValue = Vector256.Divide(Vector256.Add(value, Vector256.Create(Smpte240Alpha - 1F)), Vector256.Create(Smpte240Alpha));
            Vector256<float> nonlinear = Vector256_.Pow(Vector256.Max(baseValue, zero), 1F / Rec709Companding.CompressExponent);
            Vector256<float> belowOne = Vector256.ConditionalSelect(Vector256.LessThan(value, Vector256.Create(4F * Smpte240Beta)), linear, nonlinear);
            Vector256<float> bounded = Vector256.ConditionalSelect(Vector256.LessThan(value, one), belowOne, one);
            return Vector256.ConditionalSelect(Vector256.LessThan(value, zero), zero, bounded);
        }

        /// <summary>
        /// Applies the inverse SMPTE ST 240 opto-electronic transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The nonlinear signal values.</param>
        /// <returns>The linear signal values.</returns>
        public static Vector512<float> Expand(Vector512<float> value)
        {
            Vector512<float> zero = Vector512.Create(0F);
            Vector512<float> one = Vector512.Create(1F);
            Vector512<float> linear = Vector512.Divide(value, Vector512.Create(4F));
            Vector512<float> baseValue = Vector512.Divide(Vector512.Add(value, Vector512.Create(Smpte240Alpha - 1F)), Vector512.Create(Smpte240Alpha));
            Vector512<float> nonlinear = Vector512_.Pow(Vector512.Max(baseValue, zero), 1F / Rec709Companding.CompressExponent);
            Vector512<float> belowOne = Vector512.ConditionalSelect(Vector512.LessThan(value, Vector512.Create(4F * Smpte240Beta)), linear, nonlinear);
            Vector512<float> bounded = Vector512.ConditionalSelect(Vector512.LessThan(value, one), belowOne, one);
            return Vector512.ConditionalSelect(Vector512.LessThan(value, zero), zero, bounded);
        }

        /// <summary>
        /// Applies the SMPTE ST 240 opto-electronic transfer function.
        /// </summary>
        /// <param name="value">The linear signal value.</param>
        /// <returns>The nonlinear signal value.</returns>
        public static float Compress(float value)
        {
            if (value < 0F)
            {
                return 0F;
            }

            if (value < Smpte240Beta)
            {
                return value * 4F;
            }

            return value < 1F
                ? (Smpte240Alpha * Numerics.Pow(value, Rec709Companding.CompressExponent)) - (Smpte240Alpha - 1F)
                : 1F;
        }

        /// <summary>
        /// Applies the SMPTE ST 240 opto-electronic transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The linear signal values.</param>
        /// <returns>The nonlinear signal values.</returns>
        public static Vector128<float> Compress(Vector128<float> value)
        {
            Vector128<float> zero = Vector128.Create(0F);
            Vector128<float> one = Vector128.Create(1F);
            Vector128<float> linear = Vector128.Multiply(value, Vector128.Create(4F));
            Vector128<float> nonlinear = Vector128.Subtract(
                Vector128.Multiply(Vector128.Create(Smpte240Alpha), Vector128_.Pow(Vector128.Max(value, zero), Rec709Companding.CompressExponent)),
                Vector128.Create(Smpte240Alpha - 1F));

            Vector128<float> belowOne = Vector128.ConditionalSelect(Vector128.LessThan(value, Vector128.Create(Smpte240Beta)), linear, nonlinear);
            Vector128<float> bounded = Vector128.ConditionalSelect(Vector128.LessThan(value, one), belowOne, one);
            return Vector128.ConditionalSelect(Vector128.LessThan(value, zero), zero, bounded);
        }

        /// <summary>
        /// Applies the SMPTE ST 240 opto-electronic transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The linear signal values.</param>
        /// <returns>The nonlinear signal values.</returns>
        public static Vector256<float> Compress(Vector256<float> value)
        {
            Vector256<float> zero = Vector256.Create(0F);
            Vector256<float> one = Vector256.Create(1F);
            Vector256<float> linear = Vector256.Multiply(value, Vector256.Create(4F));
            Vector256<float> nonlinear = Vector256.Subtract(
                Vector256.Multiply(Vector256.Create(Smpte240Alpha), Vector256_.Pow(Vector256.Max(value, zero), Rec709Companding.CompressExponent)),
                Vector256.Create(Smpte240Alpha - 1F));

            Vector256<float> belowOne = Vector256.ConditionalSelect(Vector256.LessThan(value, Vector256.Create(Smpte240Beta)), linear, nonlinear);
            Vector256<float> bounded = Vector256.ConditionalSelect(Vector256.LessThan(value, one), belowOne, one);
            return Vector256.ConditionalSelect(Vector256.LessThan(value, zero), zero, bounded);
        }

        /// <summary>
        /// Applies the SMPTE ST 240 opto-electronic transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The linear signal values.</param>
        /// <returns>The nonlinear signal values.</returns>
        public static Vector512<float> Compress(Vector512<float> value)
        {
            Vector512<float> zero = Vector512.Create(0F);
            Vector512<float> one = Vector512.Create(1F);
            Vector512<float> linear = Vector512.Multiply(value, Vector512.Create(4F));
            Vector512<float> nonlinear = Vector512.Subtract(
                Vector512.Multiply(Vector512.Create(Smpte240Alpha), Vector512_.Pow(Vector512.Max(value, zero), Rec709Companding.CompressExponent)),
                Vector512.Create(Smpte240Alpha - 1F));

            Vector512<float> belowOne = Vector512.ConditionalSelect(Vector512.LessThan(value, Vector512.Create(Smpte240Beta)), linear, nonlinear);
            Vector512<float> bounded = Vector512.ConditionalSelect(Vector512.LessThan(value, one), belowOne, one);
            return Vector512.ConditionalSelect(Vector512.LessThan(value, zero), zero, bounded);
        }
    }

    /// <summary>
    /// Applies the Linear transfer curve with its specified coefficients and range rules.
    /// </summary>
    private readonly struct LinearCurve : CompandingUtilities.ICompandingCurve
    {
        /// <inheritdoc/>
        public static float Expand(float value)
        {
            return Math.Clamp(value, 0F, 1F);
        }

        /// <inheritdoc/>
        public static Vector128<float> Expand(Vector128<float> value)
        {
            Vector128<float> zero = Vector128.Create(0F);
            Vector128<float> one = Vector128.Create(1F);

            return Vector128.Min(Vector128.Max(value, zero), one);
        }

        /// <inheritdoc/>
        public static Vector256<float> Expand(Vector256<float> value)
        {
            Vector256<float> zero = Vector256.Create(0F);
            Vector256<float> one = Vector256.Create(1F);

            return Vector256.Min(Vector256.Max(value, zero), one);
        }

        /// <inheritdoc/>
        public static Vector512<float> Expand(Vector512<float> value)
        {
            Vector512<float> zero = Vector512.Create(0F);
            Vector512<float> one = Vector512.Create(1F);

            return Vector512.Min(Vector512.Max(value, zero), one);
        }

        /// <inheritdoc/>
        public static float Compress(float value)
        {
            return Math.Clamp(value, 0F, 1F);
        }

        /// <inheritdoc/>
        public static Vector128<float> Compress(Vector128<float> value)
        {
            Vector128<float> zero = Vector128.Create(0F);
            Vector128<float> one = Vector128.Create(1F);

            return Vector128.Min(Vector128.Max(value, zero), one);
        }

        /// <inheritdoc/>
        public static Vector256<float> Compress(Vector256<float> value)
        {
            Vector256<float> zero = Vector256.Create(0F);
            Vector256<float> one = Vector256.Create(1F);

            return Vector256.Min(Vector256.Max(value, zero), one);
        }

        /// <inheritdoc/>
        public static Vector512<float> Compress(Vector512<float> value)
        {
            Vector512<float> zero = Vector512.Create(0F);
            Vector512<float> one = Vector512.Create(1F);

            return Vector512.Min(Vector512.Max(value, zero), one);
        }
    }

    /// <summary>
    /// Applies the Log100 transfer curve with its specified coefficients and range rules.
    /// </summary>
    private readonly struct Log100Curve : CompandingUtilities.ICompandingCurve
    {
        /// <summary>
        /// The largest linear input encoded as zero.
        /// </summary>
        private const float LinearCutoff = 0.01F;

        /// <summary>
        /// The midpoint of the linear interval represented by zero.
        /// </summary>
        private const float ZeroCodeValue = 0.005F;

        /// <inheritdoc/>
        public static float Expand(float value)
        {
            // Zero represents the linear interval [0,0.01]. Its midpoint minimizes the largest round-trip error.
            // 10^(2(x-1)) is 2^(2 log2(10) (x-1)). Numerics.Exp2 gives the same result as each lane of the SIMD overloads.
            return value <= 0F
                ? ZeroCodeValue
                : Numerics.Exp2((MathF.Min(value, 1F) - 1F) * (2F * LogTwoOfTen));
        }

        /// <inheritdoc/>
        public static Vector128<float> Expand(Vector128<float> value)
        {
            Vector128<float> zero = Vector128.Create(0F);
            Vector128<float> one = Vector128.Create(1F);

            // H.273 assigns an interval to zero for logarithmic curves. The scalar midpoint convention is
            // selected lane-wise after evaluating the positive branch, which keeps the hot path branchless.
            Vector128<float> exponent = Vector128.Multiply(Vector128.Subtract(Vector128.Min(value, one), one), Vector128.Create(2F * LogTwoOfTen));
            Vector128<float> positive = Vector128_.Exp2(exponent);
            return Vector128.ConditionalSelect(Vector128.LessThanOrEqual(value, zero), Vector128.Create(ZeroCodeValue), positive);
        }

        /// <inheritdoc/>
        public static Vector256<float> Expand(Vector256<float> value)
        {
            Vector256<float> zero = Vector256.Create(0F);
            Vector256<float> one = Vector256.Create(1F);

            // H.273 assigns an interval to zero for logarithmic curves. The scalar midpoint convention is
            // selected lane-wise after evaluating the positive branch, which keeps the hot path branchless.
            Vector256<float> exponent = Vector256.Multiply(Vector256.Subtract(Vector256.Min(value, one), one), Vector256.Create(2F * LogTwoOfTen));
            Vector256<float> positive = Vector256_.Exp2(exponent);
            return Vector256.ConditionalSelect(Vector256.LessThanOrEqual(value, zero), Vector256.Create(ZeroCodeValue), positive);
        }

        /// <inheritdoc/>
        public static Vector512<float> Expand(Vector512<float> value)
        {
            Vector512<float> zero = Vector512.Create(0F);
            Vector512<float> one = Vector512.Create(1F);

            // H.273 assigns an interval to zero for logarithmic curves. The scalar midpoint convention is
            // selected lane-wise after evaluating the positive branch, which keeps the hot path branchless.
            Vector512<float> exponent = Vector512.Multiply(Vector512.Subtract(Vector512.Min(value, one), one), Vector512.Create(2F * LogTwoOfTen));
            Vector512<float> positive = Vector512_.Exp2(exponent);
            return Vector512.ConditionalSelect(Vector512.LessThanOrEqual(value, zero), Vector512.Create(ZeroCodeValue), positive);
        }

        /// <inheritdoc/>
        public static float Compress(float value)
        {
            // log10(x) / 2 is log2(x) / (2 log2(10)). Numerics.Log2 gives the same result as each lane of the SIMD overloads.
            // Numerics.Log2 does not accept NaN. NaN keeps its value, as in the SIMD overloads.
            if (float.IsNaN(value))
            {
                return value;
            }

            return value <= LinearCutoff
                ? 0F
                : 1F + (Numerics.Log2(MathF.Min(value, 1F)) / (2F * LogTwoOfTen));
        }

        /// <inheritdoc/>
        public static Vector128<float> Compress(Vector128<float> value)
        {
            Vector128<float> zero = Vector128.Create(0F);
            Vector128<float> one = Vector128.Create(1F);

            // ConditionalSelect evaluates both branches. Bound the unused logarithm input so negative values do not produce NaN in that branch.
            Vector128<float> threshold = Vector128.Create(LinearCutoff);
            Vector128<float> bounded = Vector128.Min(Vector128.Max(value, threshold), one);
            Vector128<float> positive = Vector128.Add(one, Vector128.Divide(Vector128_.Log2(bounded), Vector128.Create(2F * LogTwoOfTen)));

            // Log2 does not accept NaN. NaN lanes keep their value, as in the scalar method.
            positive = Vector128.ConditionalSelect(Vector128.Equals(value, value), positive, value);
            return Vector128.ConditionalSelect(Vector128.LessThanOrEqual(value, threshold), zero, positive);
        }

        /// <inheritdoc/>
        public static Vector256<float> Compress(Vector256<float> value)
        {
            Vector256<float> zero = Vector256.Create(0F);
            Vector256<float> one = Vector256.Create(1F);

            // ConditionalSelect evaluates both branches. Bound the unused logarithm input so negative values do not produce NaN in that branch.
            Vector256<float> threshold = Vector256.Create(LinearCutoff);
            Vector256<float> bounded = Vector256.Min(Vector256.Max(value, threshold), one);
            Vector256<float> positive = Vector256.Add(one, Vector256.Divide(Vector256_.Log2(bounded), Vector256.Create(2F * LogTwoOfTen)));

            // Log2 does not accept NaN. NaN lanes keep their value, as in the scalar method.
            positive = Vector256.ConditionalSelect(Vector256.Equals(value, value), positive, value);
            return Vector256.ConditionalSelect(Vector256.LessThanOrEqual(value, threshold), zero, positive);
        }

        /// <inheritdoc/>
        public static Vector512<float> Compress(Vector512<float> value)
        {
            Vector512<float> zero = Vector512.Create(0F);
            Vector512<float> one = Vector512.Create(1F);

            // ConditionalSelect evaluates both branches. Bound the unused logarithm input so negative values do not produce NaN in that branch.
            Vector512<float> threshold = Vector512.Create(LinearCutoff);
            Vector512<float> bounded = Vector512.Min(Vector512.Max(value, threshold), one);
            Vector512<float> positive = Vector512.Add(one, Vector512.Divide(Vector512_.Log2(bounded), Vector512.Create(2F * LogTwoOfTen)));

            // Log2 does not accept NaN. NaN lanes keep their value, as in the scalar method.
            positive = Vector512.ConditionalSelect(Vector512.Equals(value, value), positive, value);
            return Vector512.ConditionalSelect(Vector512.LessThanOrEqual(value, threshold), zero, positive);
        }
    }

    /// <summary>
    /// Applies the Log100Sqrt transfer curve with its specified coefficients and range rules.
    /// </summary>
    private readonly struct Log100SqrtCurve : CompandingUtilities.ICompandingCurve
    {
        /// <summary>
        /// The largest linear input encoded as zero.
        /// </summary>
        private const float LinearCutoff = 0.00316227766F;

        /// <summary>
        /// The midpoint of the linear interval represented by zero.
        /// </summary>
        private const float ZeroCodeValue = 0.00158113883F;

        /// <inheritdoc/>
        public static float Expand(float value)
        {
            // Use the midpoint of this logarithmic curve's interval for zero, as for Log100.
            // 10^(2.5(x-1)) is 2^(2.5 log2(10) (x-1)). Numerics.Exp2 gives the same result as each lane of the SIMD overloads.
            return value <= 0F
                ? ZeroCodeValue
                : Numerics.Exp2((MathF.Min(value, 1F) - 1F) * (2.5F * LogTwoOfTen));
        }

        /// <inheritdoc/>
        public static Vector128<float> Expand(Vector128<float> value)
        {
            Vector128<float> zero = Vector128.Create(0F);
            Vector128<float> one = Vector128.Create(1F);

            Vector128<float> exponent = Vector128.Multiply(Vector128.Subtract(Vector128.Min(value, one), one), Vector128.Create(2.5F * LogTwoOfTen));
            Vector128<float> positive = Vector128_.Exp2(exponent);
            return Vector128.ConditionalSelect(Vector128.LessThanOrEqual(value, zero), Vector128.Create(ZeroCodeValue), positive);
        }

        /// <inheritdoc/>
        public static Vector256<float> Expand(Vector256<float> value)
        {
            Vector256<float> zero = Vector256.Create(0F);
            Vector256<float> one = Vector256.Create(1F);

            Vector256<float> exponent = Vector256.Multiply(Vector256.Subtract(Vector256.Min(value, one), one), Vector256.Create(2.5F * LogTwoOfTen));
            Vector256<float> positive = Vector256_.Exp2(exponent);
            return Vector256.ConditionalSelect(Vector256.LessThanOrEqual(value, zero), Vector256.Create(ZeroCodeValue), positive);
        }

        /// <inheritdoc/>
        public static Vector512<float> Expand(Vector512<float> value)
        {
            Vector512<float> zero = Vector512.Create(0F);
            Vector512<float> one = Vector512.Create(1F);

            Vector512<float> exponent = Vector512.Multiply(Vector512.Subtract(Vector512.Min(value, one), one), Vector512.Create(2.5F * LogTwoOfTen));
            Vector512<float> positive = Vector512_.Exp2(exponent);
            return Vector512.ConditionalSelect(Vector512.LessThanOrEqual(value, zero), Vector512.Create(ZeroCodeValue), positive);
        }

        /// <inheritdoc/>
        public static float Compress(float value)
        {
            // log10(x) / 2.5 is log2(x) / (2.5 log2(10)). Numerics.Log2 gives the same result as each lane of the SIMD overloads.
            // Numerics.Log2 does not accept NaN. NaN keeps its value, as in the SIMD overloads.
            if (float.IsNaN(value))
            {
                return value;
            }

            return value <= LinearCutoff
                ? 0F
                : 1F + (Numerics.Log2(MathF.Min(value, 1F)) / (2.5F * LogTwoOfTen));
        }

        /// <inheritdoc/>
        public static Vector128<float> Compress(Vector128<float> value)
        {
            Vector128<float> zero = Vector128.Create(0F);
            Vector128<float> one = Vector128.Create(1F);

            // ConditionalSelect evaluates both branches. Bound the unused logarithm input so negative values do not produce NaN in that branch.
            Vector128<float> threshold = Vector128.Create(LinearCutoff);
            Vector128<float> bounded = Vector128.Min(Vector128.Max(value, threshold), one);
            Vector128<float> positive = Vector128.Add(one, Vector128.Divide(Vector128_.Log2(bounded), Vector128.Create(2.5F * LogTwoOfTen)));

            // Log2 does not accept NaN. NaN lanes keep their value, as in the scalar method.
            positive = Vector128.ConditionalSelect(Vector128.Equals(value, value), positive, value);
            return Vector128.ConditionalSelect(Vector128.LessThanOrEqual(value, threshold), zero, positive);
        }

        /// <inheritdoc/>
        public static Vector256<float> Compress(Vector256<float> value)
        {
            Vector256<float> zero = Vector256.Create(0F);
            Vector256<float> one = Vector256.Create(1F);

            // ConditionalSelect evaluates both branches. Bound the unused logarithm input so negative values do not produce NaN in that branch.
            Vector256<float> threshold = Vector256.Create(LinearCutoff);
            Vector256<float> bounded = Vector256.Min(Vector256.Max(value, threshold), one);
            Vector256<float> positive = Vector256.Add(one, Vector256.Divide(Vector256_.Log2(bounded), Vector256.Create(2.5F * LogTwoOfTen)));

            // Log2 does not accept NaN. NaN lanes keep their value, as in the scalar method.
            positive = Vector256.ConditionalSelect(Vector256.Equals(value, value), positive, value);
            return Vector256.ConditionalSelect(Vector256.LessThanOrEqual(value, threshold), zero, positive);
        }

        /// <inheritdoc/>
        public static Vector512<float> Compress(Vector512<float> value)
        {
            Vector512<float> zero = Vector512.Create(0F);
            Vector512<float> one = Vector512.Create(1F);

            // ConditionalSelect evaluates both branches. Bound the unused logarithm input so negative values do not produce NaN in that branch.
            Vector512<float> threshold = Vector512.Create(LinearCutoff);
            Vector512<float> bounded = Vector512.Min(Vector512.Max(value, threshold), one);
            Vector512<float> positive = Vector512.Add(one, Vector512.Divide(Vector512_.Log2(bounded), Vector512.Create(2.5F * LogTwoOfTen)));

            // Log2 does not accept NaN. NaN lanes keep their value, as in the scalar method.
            positive = Vector512.ConditionalSelect(Vector512.Equals(value, value), positive, value);
            return Vector512.ConditionalSelect(Vector512.LessThanOrEqual(value, threshold), zero, positive);
        }
    }

    /// <summary>
    /// Applies the Iec61966_2_4 transfer curve with its specified coefficients and range rules.
    /// </summary>
    private readonly struct Iec61966Curve : CompandingUtilities.ICompandingCurve
    {
        /// <summary>
        /// Applies the inverse extended IEC 61966-2-4 transfer function.
        /// </summary>
        /// <param name="value">The nonlinear signal value.</param>
        /// <returns>The linear signal value.</returns>
        public static float Expand(float value)
        {
            if (value < -Rec709Companding.LinearSlope * Bt709Beta)
            {
                return -Numerics.Pow((value - (Bt709Alpha - 1F)) / -Bt709Alpha, 1F / Rec709Companding.CompressExponent);
            }

            return value < Rec709Companding.LinearSlope * Bt709Beta
                ? value / Rec709Companding.LinearSlope
                : Rec709Companding.Curve<Bt709Coefficients>.Expand(value);
        }

        /// <summary>
        /// Applies the inverse extended IEC 61966-2-4 transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The nonlinear signal values.</param>
        /// <returns>The linear signal values.</returns>
        public static Vector128<float> Expand(Vector128<float> value)
        {
            Vector128<float> negativeBase = Vector128.Divide(Vector128.Subtract(value, Vector128.Create(Bt709Alpha - 1F)), Vector128.Create(-Bt709Alpha));
            Vector128<float> negative = Vector128.Negate(
                Vector128_.Pow(Vector128.Max(negativeBase, Vector128.Create(0F)), 1F / Rec709Companding.CompressExponent));

            Vector128<float> linear = Vector128.Divide(value, Vector128.Create(Rec709Companding.LinearSlope));
            Vector128<float> positiveBase = Vector128.Divide(Vector128.Add(value, Vector128.Create(Bt709Alpha - 1F)), Vector128.Create(Bt709Alpha));
            Vector128<float> positive = Vector128_.Pow(Vector128.Max(positiveBase, Vector128.Create(0F)), 1F / Rec709Companding.CompressExponent);
            Vector128<float> centerOrPositive = Vector128.ConditionalSelect(
                Vector128.LessThan(value, Vector128.Create(Rec709Companding.LinearSlope * Bt709Beta)),
                linear,
                positive);

            return Vector128.ConditionalSelect(
                Vector128.LessThan(value, Vector128.Create(-Rec709Companding.LinearSlope * Bt709Beta)),
                negative,
                centerOrPositive);
        }

        /// <summary>
        /// Applies the inverse extended IEC 61966-2-4 transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The nonlinear signal values.</param>
        /// <returns>The linear signal values.</returns>
        public static Vector256<float> Expand(Vector256<float> value)
        {
            Vector256<float> negativeBase = Vector256.Divide(Vector256.Subtract(value, Vector256.Create(Bt709Alpha - 1F)), Vector256.Create(-Bt709Alpha));
            Vector256<float> negative = Vector256.Negate(
                Vector256_.Pow(Vector256.Max(negativeBase, Vector256.Create(0F)), 1F / Rec709Companding.CompressExponent));

            Vector256<float> linear = Vector256.Divide(value, Vector256.Create(Rec709Companding.LinearSlope));
            Vector256<float> positiveBase = Vector256.Divide(Vector256.Add(value, Vector256.Create(Bt709Alpha - 1F)), Vector256.Create(Bt709Alpha));
            Vector256<float> positive = Vector256_.Pow(Vector256.Max(positiveBase, Vector256.Create(0F)), 1F / Rec709Companding.CompressExponent);
            Vector256<float> centerOrPositive = Vector256.ConditionalSelect(
                Vector256.LessThan(value, Vector256.Create(Rec709Companding.LinearSlope * Bt709Beta)),
                linear,
                positive);

            return Vector256.ConditionalSelect(
                Vector256.LessThan(value, Vector256.Create(-Rec709Companding.LinearSlope * Bt709Beta)),
                negative,
                centerOrPositive);
        }

        /// <summary>
        /// Applies the inverse extended IEC 61966-2-4 transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The nonlinear signal values.</param>
        /// <returns>The linear signal values.</returns>
        public static Vector512<float> Expand(Vector512<float> value)
        {
            Vector512<float> negativeBase = Vector512.Divide(Vector512.Subtract(value, Vector512.Create(Bt709Alpha - 1F)), Vector512.Create(-Bt709Alpha));
            Vector512<float> negative = Vector512.Negate(
                Vector512_.Pow(Vector512.Max(negativeBase, Vector512.Create(0F)), 1F / Rec709Companding.CompressExponent));

            Vector512<float> linear = Vector512.Divide(value, Vector512.Create(Rec709Companding.LinearSlope));
            Vector512<float> positiveBase = Vector512.Divide(Vector512.Add(value, Vector512.Create(Bt709Alpha - 1F)), Vector512.Create(Bt709Alpha));
            Vector512<float> positive = Vector512_.Pow(Vector512.Max(positiveBase, Vector512.Create(0F)), 1F / Rec709Companding.CompressExponent);
            Vector512<float> centerOrPositive = Vector512.ConditionalSelect(
                Vector512.LessThan(value, Vector512.Create(Rec709Companding.LinearSlope * Bt709Beta)),
                linear,
                positive);

            return Vector512.ConditionalSelect(
                Vector512.LessThan(value, Vector512.Create(-Rec709Companding.LinearSlope * Bt709Beta)),
                negative,
                centerOrPositive);
        }

        /// <summary>
        /// Applies the extended IEC 61966-2-4 transfer function.
        /// </summary>
        /// <param name="value">The linear signal value.</param>
        /// <returns>The nonlinear signal value.</returns>
        public static float Compress(float value)
        {
            if (value < -Bt709Beta)
            {
                return (-Bt709Alpha * Numerics.Pow(-value, Rec709Companding.CompressExponent)) + (Bt709Alpha - 1F);
            }

            return value < Bt709Beta
                ? value * Rec709Companding.LinearSlope
                : Rec709Companding.Curve<Bt709Coefficients>.Compress(value);
        }

        /// <summary>
        /// Applies the extended IEC 61966-2-4 transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The linear signal values.</param>
        /// <returns>The nonlinear signal values.</returns>
        public static Vector128<float> Compress(Vector128<float> value)
        {
            Vector128<float> zero = Vector128.Create(0F);
            Vector128<float> negative = Vector128.Add(
                Vector128.Negate(Vector128.Multiply(
                    Vector128.Create(Bt709Alpha),
                    Vector128_.Pow(Vector128.Max(Vector128.Negate(value), zero), Rec709Companding.CompressExponent))),
                Vector128.Create(Bt709Alpha - 1F));

            Vector128<float> linear = Vector128.Multiply(value, Vector128.Create(Rec709Companding.LinearSlope));
            Vector128<float> positive = Vector128.Subtract(
                Vector128.Multiply(Vector128.Create(Bt709Alpha), Vector128_.Pow(Vector128.Max(value, zero), Rec709Companding.CompressExponent)),
                Vector128.Create(Bt709Alpha - 1F));

            Vector128<float> centerOrPositive = Vector128.ConditionalSelect(Vector128.LessThan(value, Vector128.Create(Bt709Beta)), linear, positive);
            return Vector128.ConditionalSelect(Vector128.LessThan(value, Vector128.Create(-Bt709Beta)), negative, centerOrPositive);
        }

        /// <summary>
        /// Applies the extended IEC 61966-2-4 transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The linear signal values.</param>
        /// <returns>The nonlinear signal values.</returns>
        public static Vector256<float> Compress(Vector256<float> value)
        {
            Vector256<float> zero = Vector256.Create(0F);
            Vector256<float> negative = Vector256.Add(
                Vector256.Negate(Vector256.Multiply(
                    Vector256.Create(Bt709Alpha),
                    Vector256_.Pow(Vector256.Max(Vector256.Negate(value), zero), Rec709Companding.CompressExponent))),
                Vector256.Create(Bt709Alpha - 1F));

            Vector256<float> linear = Vector256.Multiply(value, Vector256.Create(Rec709Companding.LinearSlope));
            Vector256<float> positive = Vector256.Subtract(
                Vector256.Multiply(Vector256.Create(Bt709Alpha), Vector256_.Pow(Vector256.Max(value, zero), Rec709Companding.CompressExponent)),
                Vector256.Create(Bt709Alpha - 1F));

            Vector256<float> centerOrPositive = Vector256.ConditionalSelect(Vector256.LessThan(value, Vector256.Create(Bt709Beta)), linear, positive);
            return Vector256.ConditionalSelect(Vector256.LessThan(value, Vector256.Create(-Bt709Beta)), negative, centerOrPositive);
        }

        /// <summary>
        /// Applies the extended IEC 61966-2-4 transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The linear signal values.</param>
        /// <returns>The nonlinear signal values.</returns>
        public static Vector512<float> Compress(Vector512<float> value)
        {
            Vector512<float> zero = Vector512.Create(0F);
            Vector512<float> negative = Vector512.Add(
                Vector512.Negate(Vector512.Multiply(
                    Vector512.Create(Bt709Alpha),
                    Vector512_.Pow(Vector512.Max(Vector512.Negate(value), zero), Rec709Companding.CompressExponent))),
                Vector512.Create(Bt709Alpha - 1F));

            Vector512<float> linear = Vector512.Multiply(value, Vector512.Create(Rec709Companding.LinearSlope));
            Vector512<float> positive = Vector512.Subtract(
                Vector512.Multiply(Vector512.Create(Bt709Alpha), Vector512_.Pow(Vector512.Max(value, zero), Rec709Companding.CompressExponent)),
                Vector512.Create(Bt709Alpha - 1F));

            Vector512<float> centerOrPositive = Vector512.ConditionalSelect(Vector512.LessThan(value, Vector512.Create(Bt709Beta)), linear, positive);
            return Vector512.ConditionalSelect(Vector512.LessThan(value, Vector512.Create(-Bt709Beta)), negative, centerOrPositive);
        }
    }

    /// <summary>
    /// Applies the ItuRBt1361_0 transfer curve with its specified coefficients and range rules.
    /// </summary>
    private readonly struct Bt1361Curve : CompandingUtilities.ICompandingCurve
    {
        /// <summary>
        /// The scale of the negative nonlinear segment specified by H.273.
        /// </summary>
        private const float NegativeScale = -0.27482420670236F;

        /// <summary>
        /// The offset of the negative nonlinear segment specified by H.273.
        /// </summary>
        private const float NegativeOffset = 0.02482420670236F;

        /// <summary>
        /// Applies the inverse extended BT.1361 transfer function.
        /// </summary>
        /// <param name="value">The nonlinear signal value.</param>
        /// <returns>The linear signal value.</returns>
        public static float Expand(float value)
        {
            if (value < -0.25F)
            {
                return -0.25F;
            }

            if (value < 0F)
            {
                return Numerics.Pow((value - NegativeOffset) / NegativeScale, 1F / Rec709Companding.CompressExponent) / -4F;
            }

            return Bt709Curve.Expand(value);
        }

        /// <summary>
        /// Applies the inverse extended BT.1361 transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The nonlinear signal values.</param>
        /// <returns>The linear signal values.</returns>
        public static Vector128<float> Expand(Vector128<float> value)
        {
            Vector128<float> zero = Vector128.Create(0F);
            Vector128<float> negativeBase = Vector128.Divide(
                Vector128.Subtract(value, Vector128.Create(NegativeOffset)),
                Vector128.Create(NegativeScale));

            Vector128<float> negative = Vector128.Divide(
                Vector128_.Pow(Vector128.Max(negativeBase, zero), 1F / Rec709Companding.CompressExponent),
                Vector128.Create(-4F));

            Vector128<float> negativeOrPositive = Vector128.ConditionalSelect(
                Vector128.LessThan(value, zero),
                negative,
                Bt709Curve.Expand(value));

            return Vector128.ConditionalSelect(Vector128.LessThan(value, Vector128.Create(-0.25F)), Vector128.Create(-0.25F), negativeOrPositive);
        }

        /// <summary>
        /// Applies the inverse extended BT.1361 transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The nonlinear signal values.</param>
        /// <returns>The linear signal values.</returns>
        public static Vector256<float> Expand(Vector256<float> value)
        {
            Vector256<float> zero = Vector256.Create(0F);
            Vector256<float> negativeBase = Vector256.Divide(
                Vector256.Subtract(value, Vector256.Create(NegativeOffset)),
                Vector256.Create(NegativeScale));

            Vector256<float> negative = Vector256.Divide(
                Vector256_.Pow(Vector256.Max(negativeBase, zero), 1F / Rec709Companding.CompressExponent),
                Vector256.Create(-4F));

            Vector256<float> negativeOrPositive = Vector256.ConditionalSelect(
                Vector256.LessThan(value, zero),
                negative,
                Bt709Curve.Expand(value));

            return Vector256.ConditionalSelect(Vector256.LessThan(value, Vector256.Create(-0.25F)), Vector256.Create(-0.25F), negativeOrPositive);
        }

        /// <summary>
        /// Applies the inverse extended BT.1361 transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The nonlinear signal values.</param>
        /// <returns>The linear signal values.</returns>
        public static Vector512<float> Expand(Vector512<float> value)
        {
            Vector512<float> zero = Vector512.Create(0F);
            Vector512<float> negativeBase = Vector512.Divide(
                Vector512.Subtract(value, Vector512.Create(NegativeOffset)),
                Vector512.Create(NegativeScale));

            Vector512<float> negative = Vector512.Divide(
                Vector512_.Pow(Vector512.Max(negativeBase, zero), 1F / Rec709Companding.CompressExponent),
                Vector512.Create(-4F));

            Vector512<float> negativeOrPositive = Vector512.ConditionalSelect(
                Vector512.LessThan(value, zero),
                negative,
                Bt709Curve.Expand(value));

            return Vector512.ConditionalSelect(Vector512.LessThan(value, Vector512.Create(-0.25F)), Vector512.Create(-0.25F), negativeOrPositive);
        }

        /// <summary>
        /// Applies the extended BT.1361 transfer function.
        /// </summary>
        /// <param name="value">The linear signal value.</param>
        /// <returns>The nonlinear signal value.</returns>
        public static float Compress(float value)
        {
            if (value < -0.25F)
            {
                return -0.25F;
            }

            if (value < 0F)
            {
                return (NegativeScale * Numerics.Pow(-4F * value, Rec709Companding.CompressExponent)) + NegativeOffset;
            }

            return Bt709Curve.Compress(value);
        }

        /// <summary>
        /// Applies the extended BT.1361 transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The linear signal values.</param>
        /// <returns>The nonlinear signal values.</returns>
        public static Vector128<float> Compress(Vector128<float> value)
        {
            Vector128<float> zero = Vector128.Create(0F);
            Vector128<float> negativePower = Vector128_.Pow(
                Vector128.Max(Vector128.Multiply(Vector128.Create(-4F), value), zero),
                Rec709Companding.CompressExponent);

            Vector128<float> negative = Vector128.Add(
                Vector128.Multiply(Vector128.Create(NegativeScale), negativePower),
                Vector128.Create(NegativeOffset));

            Vector128<float> negativeOrPositive = Vector128.ConditionalSelect(
                Vector128.LessThan(value, zero),
                negative,
                Bt709Curve.Compress(value));

            return Vector128.ConditionalSelect(Vector128.LessThan(value, Vector128.Create(-0.25F)), Vector128.Create(-0.25F), negativeOrPositive);
        }

        /// <summary>
        /// Applies the extended BT.1361 transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The linear signal values.</param>
        /// <returns>The nonlinear signal values.</returns>
        public static Vector256<float> Compress(Vector256<float> value)
        {
            Vector256<float> zero = Vector256.Create(0F);
            Vector256<float> negativePower = Vector256_.Pow(
                Vector256.Max(Vector256.Multiply(Vector256.Create(-4F), value), zero),
                Rec709Companding.CompressExponent);

            Vector256<float> negative = Vector256.Add(
                Vector256.Multiply(Vector256.Create(NegativeScale), negativePower),
                Vector256.Create(NegativeOffset));

            Vector256<float> negativeOrPositive = Vector256.ConditionalSelect(
                Vector256.LessThan(value, zero),
                negative,
                Bt709Curve.Compress(value));

            return Vector256.ConditionalSelect(Vector256.LessThan(value, Vector256.Create(-0.25F)), Vector256.Create(-0.25F), negativeOrPositive);
        }

        /// <summary>
        /// Applies the extended BT.1361 transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The linear signal values.</param>
        /// <returns>The nonlinear signal values.</returns>
        public static Vector512<float> Compress(Vector512<float> value)
        {
            Vector512<float> zero = Vector512.Create(0F);
            Vector512<float> negativePower = Vector512_.Pow(
                Vector512.Max(Vector512.Multiply(Vector512.Create(-4F), value), zero),
                Rec709Companding.CompressExponent);

            Vector512<float> negative = Vector512.Add(
                Vector512.Multiply(Vector512.Create(NegativeScale), negativePower),
                Vector512.Create(NegativeOffset));

            Vector512<float> negativeOrPositive = Vector512.ConditionalSelect(
                Vector512.LessThan(value, zero),
                negative,
                Bt709Curve.Compress(value));

            return Vector512.ConditionalSelect(Vector512.LessThan(value, Vector512.Create(-0.25F)), Vector512.Create(-0.25F), negativeOrPositive);
        }
    }

    /// <summary>
    /// The ITU-T H.273 coefficients for the sRGB curve shape.
    /// </summary>
    /// <remarks>
    /// These coefficients make the curve continuous in value and slope. IEC 61966-2-1 publishes rounded coefficients that are different.
    /// </remarks>
    private readonly struct SrgbCoefficients : CompandingUtilities.ITransferCoefficients
    {
        /// <inheritdoc/>
        public static float Scale => SrgbAlpha;

        /// <inheritdoc/>
        public static float Offset => SrgbAlpha - 1F;

        /// <inheritdoc/>
        public static float NonlinearThreshold => SRgbCompanding.LinearSlope * SrgbBeta;

        /// <inheritdoc/>
        public static float LinearThreshold => SrgbBeta;
    }

    /// <summary>
    /// Applies the SmpteSt2084 transfer curve with its specified coefficients and range rules.
    /// </summary>
    private readonly struct PqCurve : CompandingUtilities.ICompandingCurve
    {
        /// <summary>
        /// Applies the inverse SMPTE ST 2084 perceptual-quantizer transfer function.
        /// </summary>
        /// <param name="value">The nonlinear signal value.</param>
        /// <returns>The normalized linear signal value.</returns>
        public static float Expand(float value)
        {
            if (value <= 0F)
            {
                return 0F;
            }

            // The SIMD overloads limit the result to one. The scalar path applies the same limit.
            return MathF.Min(PqCompanding.ExpandMagnitude(MathF.Min(value, 1F)), 1F);
        }

        /// <summary>
        /// Applies the inverse SMPTE ST 2084 perceptual-quantizer transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The nonlinear signal values.</param>
        /// <returns>The normalized linear signal values.</returns>
        public static Vector128<float> Expand(Vector128<float> value)
        {
            Vector128<float> zero = Vector128<float>.Zero;
            Vector128<float> bounded = Vector128.Min(Vector128.Max(value, zero), Vector128.Create(1F));

            // CICP retains its specified unit domain. The shared owner supplies only the positive curve arithmetic.
            Vector128<float> positive = PqCompanding.ExpandMagnitude(bounded);
            positive = Vector128.Min(positive, Vector128.Create(1F));
            return Vector128.ConditionalSelect(Vector128.LessThanOrEqual(value, zero), zero, positive);
        }

        /// <summary>
        /// Applies the inverse SMPTE ST 2084 perceptual-quantizer transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The nonlinear signal values.</param>
        /// <returns>The normalized linear signal values.</returns>
        public static Vector256<float> Expand(Vector256<float> value)
        {
            Vector256<float> zero = Vector256<float>.Zero;
            Vector256<float> bounded = Vector256.Min(Vector256.Max(value, zero), Vector256.Create(1F));

            // CICP retains its specified unit domain. The shared owner supplies only the positive curve arithmetic.
            Vector256<float> positive = PqCompanding.ExpandMagnitude(bounded);
            positive = Vector256.Min(positive, Vector256.Create(1F));
            return Vector256.ConditionalSelect(Vector256.LessThanOrEqual(value, zero), zero, positive);
        }

        /// <summary>
        /// Applies the inverse SMPTE ST 2084 perceptual-quantizer transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The nonlinear signal values.</param>
        /// <returns>The normalized linear signal values.</returns>
        public static Vector512<float> Expand(Vector512<float> value)
        {
            Vector512<float> zero = Vector512<float>.Zero;
            Vector512<float> bounded = Vector512.Min(Vector512.Max(value, zero), Vector512.Create(1F));

            // CICP retains its specified unit domain. The shared owner supplies only the positive curve arithmetic.
            Vector512<float> positive = PqCompanding.ExpandMagnitude(bounded);
            positive = Vector512.Min(positive, Vector512.Create(1F));
            return Vector512.ConditionalSelect(Vector512.LessThanOrEqual(value, zero), zero, positive);
        }

        /// <summary>
        /// Applies the SMPTE ST 2084 perceptual-quantizer transfer function.
        /// </summary>
        /// <param name="value">The normalized linear signal value.</param>
        /// <returns>The nonlinear signal value.</returns>
        public static float Compress(float value)
        {
            if (value <= 0F)
            {
                return 0F;
            }

            // The SIMD overloads limit the result to one. The scalar path applies the same limit.
            return MathF.Min(PqCompanding.CompressMagnitude(MathF.Min(value, 1F)), 1F);
        }

        /// <summary>
        /// Applies the SMPTE ST 2084 perceptual-quantizer transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The normalized linear signal values.</param>
        /// <returns>The nonlinear signal values.</returns>
        public static Vector128<float> Compress(Vector128<float> value)
        {
            Vector128<float> zero = Vector128<float>.Zero;
            Vector128<float> bounded = Vector128.Min(Vector128.Max(value, zero), Vector128.Create(1F));

            // CICP retains its specified unit domain. The shared owner supplies only the positive curve arithmetic.
            Vector128<float> positive = PqCompanding.CompressMagnitude(bounded);
            positive = Vector128.Min(positive, Vector128.Create(1F));
            return Vector128.ConditionalSelect(Vector128.LessThanOrEqual(value, zero), zero, positive);
        }

        /// <summary>
        /// Applies the SMPTE ST 2084 perceptual-quantizer transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The normalized linear signal values.</param>
        /// <returns>The nonlinear signal values.</returns>
        public static Vector256<float> Compress(Vector256<float> value)
        {
            Vector256<float> zero = Vector256<float>.Zero;
            Vector256<float> bounded = Vector256.Min(Vector256.Max(value, zero), Vector256.Create(1F));

            // CICP retains its specified unit domain. The shared owner supplies only the positive curve arithmetic.
            Vector256<float> positive = PqCompanding.CompressMagnitude(bounded);
            positive = Vector256.Min(positive, Vector256.Create(1F));
            return Vector256.ConditionalSelect(Vector256.LessThanOrEqual(value, zero), zero, positive);
        }

        /// <summary>
        /// Applies the SMPTE ST 2084 perceptual-quantizer transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The normalized linear signal values.</param>
        /// <returns>The nonlinear signal values.</returns>
        public static Vector512<float> Compress(Vector512<float> value)
        {
            Vector512<float> zero = Vector512<float>.Zero;
            Vector512<float> bounded = Vector512.Min(Vector512.Max(value, zero), Vector512.Create(1F));

            // CICP retains its specified unit domain. The shared owner supplies only the positive curve arithmetic.
            Vector512<float> positive = PqCompanding.CompressMagnitude(bounded);
            positive = Vector512.Min(positive, Vector512.Create(1F));
            return Vector512.ConditionalSelect(Vector512.LessThanOrEqual(value, zero), zero, positive);
        }
    }

    /// <summary>
    /// Applies the SmpteSt428_1 transfer curve with its specified coefficients and range rules.
    /// </summary>
    private readonly struct Smpte428Curve : CompandingUtilities.ICompandingCurve
    {
        /// <summary>
        /// The H.273 power exponent for this transfer characteristic.
        /// </summary>
        private const float Gamma = 2.6F;

        /// <inheritdoc/>
        public static float Expand(float value)
        {
            return Numerics.Pow(MathF.Max(value, 0F), Gamma) / Smpte428Scale;
        }

        /// <inheritdoc/>
        public static Vector128<float> Expand(Vector128<float> value)
        {
            Vector128<float> zero = Vector128.Create(0F);

            return Vector128.Divide(Vector128_.Pow(Vector128.Max(value, zero), Gamma), Vector128.Create(Smpte428Scale));
        }

        /// <inheritdoc/>
        public static Vector256<float> Expand(Vector256<float> value)
        {
            Vector256<float> zero = Vector256.Create(0F);

            return Vector256.Divide(Vector256_.Pow(Vector256.Max(value, zero), Gamma), Vector256.Create(Smpte428Scale));
        }

        /// <inheritdoc/>
        public static Vector512<float> Expand(Vector512<float> value)
        {
            Vector512<float> zero = Vector512.Create(0F);

            return Vector512.Divide(Vector512_.Pow(Vector512.Max(value, zero), Gamma), Vector512.Create(Smpte428Scale));
        }

        /// <inheritdoc/>
        public static float Compress(float value)
        {
            return Numerics.Pow(Smpte428Scale * MathF.Max(value, 0F), 1F / Gamma);
        }

        /// <inheritdoc/>
        public static Vector128<float> Compress(Vector128<float> value)
        {
            Vector128<float> zero = Vector128.Create(0F);

            return Vector128_.Pow(Vector128.Multiply(Vector128.Create(Smpte428Scale), Vector128.Max(value, zero)), 1F / Gamma);
        }

        /// <inheritdoc/>
        public static Vector256<float> Compress(Vector256<float> value)
        {
            Vector256<float> zero = Vector256.Create(0F);

            return Vector256_.Pow(Vector256.Multiply(Vector256.Create(Smpte428Scale), Vector256.Max(value, zero)), 1F / Gamma);
        }

        /// <inheritdoc/>
        public static Vector512<float> Compress(Vector512<float> value)
        {
            Vector512<float> zero = Vector512.Create(0F);

            return Vector512_.Pow(Vector512.Multiply(Vector512.Create(Smpte428Scale), Vector512.Max(value, zero)), 1F / Gamma);
        }
    }

    /// <summary>
    /// Applies the AribStdB67 transfer curve with its specified coefficients and range rules.
    /// </summary>
    private readonly struct HlgCurve : CompandingUtilities.ICompandingCurve
    {
        /// <summary>
        /// Applies the inverse HLG opto-electronic transfer function.
        /// </summary>
        /// <param name="value">The nonlinear signal value.</param>
        /// <returns>The normalized linear signal value.</returns>
        public static float Expand(float value)
        {
            if (value <= 0F)
            {
                return 0F;
            }

            return HlgCompanding.Curve.Expand(MathF.Min(value, 1F));
        }

        /// <summary>
        /// Applies the inverse HLG opto-electronic transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The nonlinear signal values.</param>
        /// <returns>The normalized linear signal values.</returns>
        public static Vector128<float> Expand(Vector128<float> value)
        {
            Vector128<float> zero = Vector128<float>.Zero;
            Vector128<float> bounded = Vector128.Min(Vector128.Max(value, zero), Vector128.Create(1F));

            // CICP retains its specified unit domain. The shared owner supplies only the positive curve arithmetic.
            Vector128<float> positive = HlgCompanding.Curve.Expand(bounded);
            return Vector128.ConditionalSelect(Vector128.LessThanOrEqual(value, zero), zero, positive);
        }

        /// <summary>
        /// Applies the inverse HLG opto-electronic transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The nonlinear signal values.</param>
        /// <returns>The normalized linear signal values.</returns>
        public static Vector256<float> Expand(Vector256<float> value)
        {
            Vector256<float> zero = Vector256<float>.Zero;
            Vector256<float> bounded = Vector256.Min(Vector256.Max(value, zero), Vector256.Create(1F));

            // CICP retains its specified unit domain. The shared owner supplies only the positive curve arithmetic.
            Vector256<float> positive = HlgCompanding.Curve.Expand(bounded);
            return Vector256.ConditionalSelect(Vector256.LessThanOrEqual(value, zero), zero, positive);
        }

        /// <summary>
        /// Applies the inverse HLG opto-electronic transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The nonlinear signal values.</param>
        /// <returns>The normalized linear signal values.</returns>
        public static Vector512<float> Expand(Vector512<float> value)
        {
            Vector512<float> zero = Vector512<float>.Zero;
            Vector512<float> bounded = Vector512.Min(Vector512.Max(value, zero), Vector512.Create(1F));

            // CICP retains its specified unit domain. The shared owner supplies only the positive curve arithmetic.
            Vector512<float> positive = HlgCompanding.Curve.Expand(bounded);
            return Vector512.ConditionalSelect(Vector512.LessThanOrEqual(value, zero), zero, positive);
        }

        /// <summary>
        /// Applies the HLG opto-electronic transfer function.
        /// </summary>
        /// <param name="value">The normalized linear signal value.</param>
        /// <returns>The nonlinear signal value.</returns>
        public static float Compress(float value)
        {
            if (value <= 0F)
            {
                return 0F;
            }

            return HlgCompanding.Curve.Compress(MathF.Min(value, 1F));
        }

        /// <summary>
        /// Applies the HLG opto-electronic transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The normalized linear signal values.</param>
        /// <returns>The nonlinear signal values.</returns>
        public static Vector128<float> Compress(Vector128<float> value)
        {
            Vector128<float> zero = Vector128<float>.Zero;
            Vector128<float> bounded = Vector128.Min(Vector128.Max(value, zero), Vector128.Create(1F));

            // CICP retains its specified unit domain. The shared owner supplies only the positive curve arithmetic.
            Vector128<float> positive = HlgCompanding.Curve.Compress(bounded);
            return Vector128.ConditionalSelect(Vector128.LessThanOrEqual(value, zero), zero, positive);
        }

        /// <summary>
        /// Applies the HLG opto-electronic transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The normalized linear signal values.</param>
        /// <returns>The nonlinear signal values.</returns>
        public static Vector256<float> Compress(Vector256<float> value)
        {
            Vector256<float> zero = Vector256<float>.Zero;
            Vector256<float> bounded = Vector256.Min(Vector256.Max(value, zero), Vector256.Create(1F));

            // CICP retains its specified unit domain. The shared owner supplies only the positive curve arithmetic.
            Vector256<float> positive = HlgCompanding.Curve.Compress(bounded);
            return Vector256.ConditionalSelect(Vector256.LessThanOrEqual(value, zero), zero, positive);
        }

        /// <summary>
        /// Applies the HLG opto-electronic transfer function to a SIMD vector.
        /// </summary>
        /// <param name="value">The normalized linear signal values.</param>
        /// <returns>The nonlinear signal values.</returns>
        public static Vector512<float> Compress(Vector512<float> value)
        {
            Vector512<float> zero = Vector512<float>.Zero;
            Vector512<float> bounded = Vector512.Min(Vector512.Max(value, zero), Vector512.Create(1F));

            // CICP retains its specified unit domain. The shared owner supplies only the positive curve arithmetic.
            Vector512<float> positive = HlgCompanding.Curve.Compress(bounded);
            return Vector512.ConditionalSelect(Vector512.LessThanOrEqual(value, zero), zero, positive);
        }
    }
}
