// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Metadata.Profiles.Cicp;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.ColorProfiles.Companding;

/// <summary>
/// Applies the transfer characteristics defined by H.273.
/// </summary>
/// <remarks>
/// Inputs use the selected H.273 curve's normalized component units, not integer sample values or video-range offsets.
/// Expand and ToLinear accept nonlinear input. Compress and ToGamma accept linear input.
/// SDR inputs use [0,1]. Extended inputs use [-65504,65504] in the same normalized units.
/// APIs without a colorRange parameter expect extended inputs, subject to the selected curve's domain restrictions.
/// PQ and HLG restrict both linear and nonlinear components to [0,1], including when the selected range is extended.
/// RGB results are clamped to the selected normalized range. RGBA APIs retain alpha.
/// SIMD component APIs treat every lane as color data, including the fourth lane.
/// After curve evaluation, NaN results map to the lower bound; infinite results map to the corresponding bounds.
/// The transfer functions and their coefficients are defined in Section 8.2 and Table 3 of
/// <see href="https://www.itu.int/rec/T-REC-H.273-201612-S/en">ITU-T H.273 (2016)</see>.
/// </remarks>
internal static partial class CicpCompanding
{
    /// <summary>
    /// The BT.709 and BT.2020 nonlinear scale factor.
    /// </summary>
    private const float Bt709Alpha = 1.09929682680944F;

    /// <summary>
    /// The BT.709 and BT.2020 linear-domain transition point.
    /// </summary>
    private const float Bt709Beta = 0.018053968510807F;

    /// <summary>
    /// The SMPTE ST 240 nonlinear scale factor.
    /// </summary>
    private const float Smpte240Alpha = 1.111572195921731F;

    /// <summary>
    /// The SMPTE ST 240 linear-domain transition point.
    /// </summary>
    private const float Smpte240Beta = 0.022821585529445F;

    /// <summary>
    /// The H.273 code 13 scale. Together with SrgbBeta it makes the curve continuous in value and slope.
    /// </summary>
    private const float SrgbAlpha = 1.0550107189475866F;

    /// <summary>
    /// The H.273 code 13 linear-domain junction. IEC sRGB instead uses its published rounded coefficients.
    /// </summary>
    private const float SrgbBeta = 0.0030412825601275209F;

    /// <summary>
    /// The SMPTE ST 428 luminance normalization factor.
    /// </summary>
    private const float Smpte428Scale = 0.91655527974030934F;

    /// <summary>
    /// Expands RGB with the H.273 curve.
    /// </summary>
    /// <param name="values">The normalized nonlinear RGB colors. Each vector contains RGB in X, Y, Z and unchanged alpha in W.</param>
    /// <param name="transferCharacteristics">The signaled transfer curve.</param>
    /// <param name="colorRange">The expected normalized RGB input range and final result limits. The H.273 curve can impose narrower limits.</param>
    public static void Expand(Span<Vector4> values, CicpTransferCharacteristics transferCharacteristics, PixelColorRange colorRange)
    {
        ExpandCore(values, transferCharacteristics, colorRange);
    }

    /// <summary>
    /// Expands RGB with the H.273 curve.
    /// </summary>
    /// <param name="value">The normalized nonlinear RGB color. X, Y, Z contain RGB; W contains unchanged alpha.</param>
    /// <param name="transferCharacteristics">The signaled transfer curve.</param>
    /// <param name="colorRange">The expected normalized RGB input range and final result limits. The H.273 curve can impose narrower limits.</param>
    /// <returns>The converted color with unchanged alpha.</returns>
    public static Vector4 Expand(Vector4 value, CicpTransferCharacteristics transferCharacteristics, PixelColorRange colorRange)
    {
        ExpandCore(MemoryMarshal.CreateSpan(ref value, 1), transferCharacteristics, colorRange);
        return value;
    }

    /// <summary>
    /// Compresses RGB with the H.273 curve.
    /// </summary>
    /// <param name="values">The normalized linear RGB colors. Each vector contains RGB in X, Y, Z and unchanged alpha in W.</param>
    /// <param name="transferCharacteristics">The signaled transfer curve.</param>
    /// <param name="colorRange">The expected normalized RGB input range and final result limits. The H.273 curve can impose narrower limits.</param>
    public static void Compress(Span<Vector4> values, CicpTransferCharacteristics transferCharacteristics, PixelColorRange colorRange)
    {
        CompressCore(values, transferCharacteristics, colorRange);
    }

    /// <summary>
    /// Compresses RGB with the H.273 curve.
    /// </summary>
    /// <param name="value">The normalized linear RGB color. X, Y, Z contain RGB; W contains unchanged alpha.</param>
    /// <param name="transferCharacteristics">The signaled transfer curve.</param>
    /// <param name="colorRange">The expected normalized RGB input range and final result limits. The H.273 curve can impose narrower limits.</param>
    /// <returns>The converted color with unchanged alpha.</returns>
    public static Vector4 Compress(Vector4 value, CicpTransferCharacteristics transferCharacteristics, PixelColorRange colorRange)
    {
        CompressCore(MemoryMarshal.CreateSpan(ref value, 1), transferCharacteristics, colorRange);
        return value;
    }

    /// <summary>
    /// Converts one nonlinear component with the signaled H.273 transfer curve.
    /// </summary>
    /// <param name="transferCharacteristics">The signaled transfer characteristic.</param>
    /// <param name="value">The normalized nonlinear component in the selected H.273 curve's domain.</param>
    /// <returns>The converted component.</returns>
    public static float ToLinear(CicpTransferCharacteristics transferCharacteristics, float value)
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
                // H.273 leaves unspecified and reserved values to the application. Retain the BT.709 default.
                return CompandingUtilities.Expand<Bt709Curve>(value, PixelColorRange.Extended);
        }
    }

    /// <summary>
    /// Converts four nonlinear signal values to their H.273 linear-domain values.
    /// </summary>
    /// <param name="transferCharacteristics">The signaled transfer characteristics.</param>
    /// <param name="value">The normalized nonlinear components in the selected H.273 curve's domain. Every SIMD lane is a color component.</param>
    /// <returns>The corresponding linear-domain values.</returns>
    public static Vector128<float> ToLinear(CicpTransferCharacteristics transferCharacteristics, Vector128<float> value)
        => ToLinearCore(transferCharacteristics, value);

    /// <summary>
    /// Converts eight nonlinear signal values to their H.273 linear-domain values.
    /// </summary>
    /// <param name="transferCharacteristics">The signaled transfer characteristics.</param>
    /// <param name="value">The normalized nonlinear components in the selected H.273 curve's domain. Every SIMD lane is a color component.</param>
    /// <returns>The corresponding linear-domain values.</returns>
    public static Vector256<float> ToLinear(CicpTransferCharacteristics transferCharacteristics, Vector256<float> value)
        => ToLinearCore(transferCharacteristics, value);

    /// <summary>
    /// Converts sixteen nonlinear signal values to their H.273 linear-domain values.
    /// </summary>
    /// <param name="transferCharacteristics">The signaled transfer characteristics.</param>
    /// <param name="value">The normalized nonlinear components in the selected H.273 curve's domain. Every SIMD lane is a color component.</param>
    /// <returns>The corresponding linear-domain values.</returns>
    public static Vector512<float> ToLinear(CicpTransferCharacteristics transferCharacteristics, Vector512<float> value)
        => ToLinearCore(transferCharacteristics, value);

    /// <summary>
    /// Expands RGB directly with the H.273 curve's range rules and retains alpha.
    /// </summary>
    /// <param name="values">The normalized nonlinear RGB colors. Each vector contains RGB in X, Y, Z and unchanged alpha in W.</param>
    /// <param name="transferCharacteristics">The transfer curve and its specified range rules.</param>
    public static void ExpandExtended(Span<Vector4> values, CicpTransferCharacteristics transferCharacteristics)
        => ExpandCore(values, transferCharacteristics, PixelColorRange.Extended);

    /// <summary>
    /// Selects one transfer curve and applies the requested RGB result range.
    /// </summary>
    /// <param name="values">The colors to transform. Alpha remains unchanged.</param>
    /// <param name="transferCharacteristics">The transfer curve.</param>
    /// <param name="colorRange">The range applied to the converted RGB components.</param>
    private static void ExpandCore(Span<Vector4> values, CicpTransferCharacteristics transferCharacteristics, PixelColorRange colorRange)
    {
        // Select one curve type for the complete span. Its operator calls the scalar or SIMD
        // arithmetic directly, without another transfer-characteristic switch inside the bulk loop.
        switch (transferCharacteristics)
        {
            case CicpTransferCharacteristics.ItuRBt709_6:
            case CicpTransferCharacteristics.ItuRBt601_7:
            case CicpTransferCharacteristics.ItuRBt2020_2_10bit:
            case CicpTransferCharacteristics.ItuRBt2020_2_12bit:
                CompandingUtilities.Expand<Bt709Curve>(values, colorRange);
                break;
            case CicpTransferCharacteristics.Gamma2_2:
                CompandingUtilities.Expand<Gamma22Curve>(values, colorRange);
                break;
            case CicpTransferCharacteristics.Gamma2_8:
                CompandingUtilities.Expand<Gamma28Curve>(values, colorRange);
                break;
            case CicpTransferCharacteristics.SmpteSt240:
                CompandingUtilities.Expand<Smpte240Curve>(values, colorRange);
                break;
            case CicpTransferCharacteristics.Linear:
                CompandingUtilities.Expand<LinearCurve>(values, colorRange);
                break;
            case CicpTransferCharacteristics.Log100:
                CompandingUtilities.Expand<Log100Curve>(values, colorRange);
                break;
            case CicpTransferCharacteristics.Log100Sqrt:
                CompandingUtilities.Expand<Log100SqrtCurve>(values, colorRange);
                break;
            case CicpTransferCharacteristics.Iec61966_2_4:
                CompandingUtilities.Expand<Iec61966Curve>(values, colorRange);
                break;
            case CicpTransferCharacteristics.ItuRBt1361_0:
                CompandingUtilities.Expand<Bt1361Curve>(values, colorRange);
                break;
            case CicpTransferCharacteristics.Iec61966_2_1:
                CompandingUtilities.Expand<CompandingUtilities.SymmetricCurve<SRgbCompanding.PowerCurve<SrgbCoefficients>>>(values, colorRange);
                break;
            case CicpTransferCharacteristics.SmpteSt2084:
                CompandingUtilities.Expand<PqCurve>(values, colorRange);
                break;
            case CicpTransferCharacteristics.SmpteSt428_1:
                CompandingUtilities.Expand<Smpte428Curve>(values, colorRange);
                break;
            case CicpTransferCharacteristics.AribStdB67:
                CompandingUtilities.Expand<HlgCurve>(values, colorRange);
                break;
            default:
                CompandingUtilities.Expand<Bt709Curve>(values, colorRange);
                break;
        }
    }

    /// <summary>
    /// Converts one linear component with the signaled H.273 transfer curve.
    /// </summary>
    /// <param name="transferCharacteristics">The signaled transfer characteristic.</param>
    /// <param name="value">The normalized linear component in the selected H.273 curve's domain.</param>
    /// <returns>The converted component.</returns>
    public static float ToGamma(CicpTransferCharacteristics transferCharacteristics, float value)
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
                // H.273 leaves unspecified and reserved values to the application. Retain the BT.709 default.
                return CompandingUtilities.Compress<Bt709Curve>(value, PixelColorRange.Extended);
        }
    }

    /// <summary>
    /// Converts four linear signal values to their H.273 nonlinear-domain values.
    /// </summary>
    /// <param name="transferCharacteristics">The signaled transfer characteristics.</param>
    /// <param name="value">The normalized linear components in the selected H.273 curve's domain. Every SIMD lane is a color component.</param>
    /// <returns>The corresponding nonlinear-domain values.</returns>
    public static Vector128<float> ToGamma(CicpTransferCharacteristics transferCharacteristics, Vector128<float> value)
        => ToGammaCore(transferCharacteristics, value);

    /// <summary>
    /// Converts eight linear signal values to their H.273 nonlinear-domain values.
    /// </summary>
    /// <param name="transferCharacteristics">The signaled transfer characteristics.</param>
    /// <param name="value">The normalized linear components in the selected H.273 curve's domain. Every SIMD lane is a color component.</param>
    /// <returns>The corresponding nonlinear-domain values.</returns>
    public static Vector256<float> ToGamma(CicpTransferCharacteristics transferCharacteristics, Vector256<float> value)
        => ToGammaCore(transferCharacteristics, value);

    /// <summary>
    /// Converts sixteen linear signal values to their H.273 nonlinear-domain values.
    /// </summary>
    /// <param name="transferCharacteristics">The signaled transfer characteristics.</param>
    /// <param name="value">The normalized linear components in the selected H.273 curve's domain. Every SIMD lane is a color component.</param>
    /// <returns>The corresponding nonlinear-domain values.</returns>
    public static Vector512<float> ToGamma(CicpTransferCharacteristics transferCharacteristics, Vector512<float> value)
        => ToGammaCore(transferCharacteristics, value);

    /// <summary>
    /// Compresses RGB directly with the H.273 curve's range rules and retains alpha.
    /// </summary>
    /// <param name="values">The normalized linear RGB colors. Each vector contains RGB in X, Y, Z and unchanged alpha in W.</param>
    /// <param name="transferCharacteristics">The transfer curve and its specified range rules.</param>
    public static void CompressExtended(Span<Vector4> values, CicpTransferCharacteristics transferCharacteristics)
        => CompressCore(values, transferCharacteristics, PixelColorRange.Extended);

    /// <summary>
    /// Selects one transfer curve and applies the requested RGB result range.
    /// </summary>
    /// <param name="values">The colors to transform. Alpha remains unchanged.</param>
    /// <param name="transferCharacteristics">The transfer curve.</param>
    /// <param name="colorRange">The range applied to the converted RGB components.</param>
    private static void CompressCore(Span<Vector4> values, CicpTransferCharacteristics transferCharacteristics, PixelColorRange colorRange)
    {
        // Select one curve type for the complete span. Its operator calls the scalar or SIMD
        // arithmetic directly, without another transfer-characteristic switch inside the bulk loop.
        switch (transferCharacteristics)
        {
            case CicpTransferCharacteristics.ItuRBt709_6:
            case CicpTransferCharacteristics.ItuRBt601_7:
            case CicpTransferCharacteristics.ItuRBt2020_2_10bit:
            case CicpTransferCharacteristics.ItuRBt2020_2_12bit:
                CompandingUtilities.Compress<Bt709Curve>(values, colorRange);
                break;
            case CicpTransferCharacteristics.Gamma2_2:
                CompandingUtilities.Compress<Gamma22Curve>(values, colorRange);
                break;
            case CicpTransferCharacteristics.Gamma2_8:
                CompandingUtilities.Compress<Gamma28Curve>(values, colorRange);
                break;
            case CicpTransferCharacteristics.SmpteSt240:
                CompandingUtilities.Compress<Smpte240Curve>(values, colorRange);
                break;
            case CicpTransferCharacteristics.Linear:
                CompandingUtilities.Compress<LinearCurve>(values, colorRange);
                break;
            case CicpTransferCharacteristics.Log100:
                CompandingUtilities.Compress<Log100Curve>(values, colorRange);
                break;
            case CicpTransferCharacteristics.Log100Sqrt:
                CompandingUtilities.Compress<Log100SqrtCurve>(values, colorRange);
                break;
            case CicpTransferCharacteristics.Iec61966_2_4:
                CompandingUtilities.Compress<Iec61966Curve>(values, colorRange);
                break;
            case CicpTransferCharacteristics.ItuRBt1361_0:
                CompandingUtilities.Compress<Bt1361Curve>(values, colorRange);
                break;
            case CicpTransferCharacteristics.Iec61966_2_1:
                CompandingUtilities.Compress<CompandingUtilities.SymmetricCurve<SRgbCompanding.PowerCurve<SrgbCoefficients>>>(values, colorRange);
                break;
            case CicpTransferCharacteristics.SmpteSt2084:
                CompandingUtilities.Compress<PqCurve>(values, colorRange);
                break;
            case CicpTransferCharacteristics.SmpteSt428_1:
                CompandingUtilities.Compress<Smpte428Curve>(values, colorRange);
                break;
            case CicpTransferCharacteristics.AribStdB67:
                CompandingUtilities.Compress<HlgCurve>(values, colorRange);
                break;
            default:
                CompandingUtilities.Compress<Bt709Curve>(values, colorRange);
                break;
        }
    }
}
