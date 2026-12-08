// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.ColorProfiles.Companding;

/// <summary>
/// Implements sRGB companding.
/// </summary>
/// <remarks>
/// Inputs use normalized RGB component units, not native integer channel values.
/// Compress accepts linear RGB. Expand accepts nonlinear RGB encoded with this transfer curve.
/// SDR inputs use [0,1]. Extended inputs use [-65504,65504] in the same normalized units.
/// Overloads without a colorRange parameter expect extended inputs.
/// RGB results are clamped to the selected normalized range. Alpha remains unchanged.
/// After curve evaluation, NaN results map to the lower bound; infinite results map to the corresponding bounds.
/// For more info see:
/// <see href="http://www.brucelindbloom.com/index.html?Eqn_RGB_to_XYZ.html"/>
/// <see href="http://www.brucelindbloom.com/index.html?Eqn_XYZ_to_RGB.html"/>
/// </remarks>
public static partial class SRgbCompanding
{
    /// <summary>
    /// Compresses linear RGB within the extended color range and retains alpha.
    /// </summary>
    /// <param name="vectors">The normalized linear RGB colors. Each vector contains RGB in X, Y, Z and unchanged alpha in W.</param>
    public static void Compress(Span<Vector4> vectors)
        => CompandingUtilities.Compress<CompandingUtilities.SymmetricCurve<PowerCurve<Coefficients>>>(vectors, PixelColorRange.Extended);

    /// <summary>
    /// Compresses linear RGB in the requested color range. Alpha does not change.
    /// </summary>
    /// <param name="vectors">The normalized linear RGB colors. Each vector contains RGB in X, Y, Z and unchanged alpha in W.</param>
    /// <param name="colorRange">The expected normalized RGB input range and the result limits: [0,1] for SDR or [-65504,65504] for extended RGB.</param>
    public static void Compress(Span<Vector4> vectors, PixelColorRange colorRange)
    {
        // SDR results are limited to one, so SDR uses the faster rational curve.
        if (colorRange == PixelColorRange.Sdr)
        {
            CompandingUtilities.Compress<CompandingUtilities.SymmetricCurve<SdrCurve>>(vectors, colorRange);
            return;
        }

        CompandingUtilities.Compress<CompandingUtilities.SymmetricCurve<PowerCurve<Coefficients>>>(vectors, colorRange);
    }

    /// <summary>
    /// Expands nonlinear RGB within the extended color range and retains alpha.
    /// </summary>
    /// <param name="vectors">The normalized nonlinear RGB colors. Each vector contains RGB in X, Y, Z and unchanged alpha in W.</param>
    public static void Expand(Span<Vector4> vectors)
        => CompandingUtilities.Expand<CompandingUtilities.SymmetricCurve<PowerCurve<Coefficients>>>(vectors, PixelColorRange.Extended);

    /// <summary>
    /// Expands nonlinear RGB in the requested color range. Alpha does not change.
    /// </summary>
    /// <param name="vectors">The normalized nonlinear RGB colors. Each vector contains RGB in X, Y, Z and unchanged alpha in W.</param>
    /// <param name="colorRange">The expected normalized RGB input range and the result limits: [0,1] for SDR or [-65504,65504] for extended RGB.</param>
    public static void Expand(Span<Vector4> vectors, PixelColorRange colorRange)
    {
        // SDR results are limited to one, so SDR uses the faster rational curve.
        if (colorRange == PixelColorRange.Sdr)
        {
            CompandingUtilities.Expand<CompandingUtilities.SymmetricCurve<SdrCurve>>(vectors, colorRange);
            return;
        }

        CompandingUtilities.Expand<CompandingUtilities.SymmetricCurve<PowerCurve<Coefficients>>>(vectors, colorRange);
    }

    /// <summary>
    /// Compresses linear RGB within the extended color range and retains alpha.
    /// </summary>
    /// <param name="vector">The normalized linear RGB color. X, Y, Z contain RGB; W contains unchanged alpha.</param>
    /// <returns>The <see cref="Vector4"/>.</returns>
    public static Vector4 Compress(Vector4 vector)
        => CompandingUtilities.Compress<CompandingUtilities.SymmetricCurve<PowerCurve<Coefficients>>>(vector, PixelColorRange.Extended);

    /// <summary>
    /// Compresses linear RGB in the requested color range. Alpha does not change.
    /// </summary>
    /// <param name="vector">The normalized linear RGB color. X, Y, Z contain RGB; W contains unchanged alpha.</param>
    /// <param name="colorRange">The expected normalized RGB input range and the result limits: [0,1] for SDR or [-65504,65504] for extended RGB.</param>
    /// <returns>The converted color with unchanged alpha.</returns>
    public static Vector4 Compress(Vector4 vector, PixelColorRange colorRange)
    {
        // SDR results are limited to one, so SDR uses the faster rational curve.
        return colorRange == PixelColorRange.Sdr
            ? CompandingUtilities.Compress<CompandingUtilities.SymmetricCurve<SdrCurve>>(vector, colorRange)
            : CompandingUtilities.Compress<CompandingUtilities.SymmetricCurve<PowerCurve<Coefficients>>>(vector, colorRange);
    }

    /// <summary>
    /// Expands nonlinear RGB within the extended color range and retains alpha.
    /// </summary>
    /// <param name="vector">The normalized nonlinear RGB color. X, Y, Z contain RGB; W contains unchanged alpha.</param>
    /// <returns>The <see cref="Vector4"/>.</returns>
    public static Vector4 Expand(Vector4 vector)
        => CompandingUtilities.Expand<CompandingUtilities.SymmetricCurve<PowerCurve<Coefficients>>>(vector, PixelColorRange.Extended);

    /// <summary>
    /// Expands nonlinear RGB in the requested color range. Alpha does not change.
    /// </summary>
    /// <param name="vector">The normalized nonlinear RGB color. X, Y, Z contain RGB; W contains unchanged alpha.</param>
    /// <param name="colorRange">The expected normalized RGB input range and the result limits: [0,1] for SDR or [-65504,65504] for extended RGB.</param>
    /// <returns>The converted color with unchanged alpha.</returns>
    public static Vector4 Expand(Vector4 vector, PixelColorRange colorRange)
    {
        // SDR results are limited to one, so SDR uses the faster rational curve.
        return colorRange == PixelColorRange.Sdr
            ? CompandingUtilities.Expand<CompandingUtilities.SymmetricCurve<SdrCurve>>(vector, colorRange)
            : CompandingUtilities.Expand<CompandingUtilities.SymmetricCurve<PowerCurve<Coefficients>>>(vector, colorRange);
    }
}
