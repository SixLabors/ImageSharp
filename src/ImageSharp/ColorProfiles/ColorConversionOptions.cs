// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.ColorProfiles.WorkingSpaces;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;

namespace SixLabors.ImageSharp.ColorProfiles;

/// <summary>
/// Provides options for color profile conversion.
/// </summary>
public class ColorConversionOptions
{
    private Matrix4x4 adaptationMatrix;
    private YCbCrTransform yCbCrTransform;
    private XybTransform? xybTransform;
    private readonly Lazy<XybTransform> preparedXybTransform;

    /// <summary>
    /// Initializes a new instance of the <see cref="ColorConversionOptions"/> class.
    /// </summary>
    public ColorConversionOptions()
    {
        this.AdaptationMatrix = KnownChromaticAdaptationMatrices.Bradford;
        this.YCbCrTransform = KnownYCbCrMatrices.BT601;

        // Read the working spaces when XYB conversion first requests the transform. Object initializers
        // finish before conversion, and Lazy<T> shares one completed transform across concurrent callers.
        this.preparedXybTransform = new(() => this.XybTransform.Prepare(
            this.SourceRgbWorkingSpace.RgbToCieXyzMatrix,
            this.TargetRgbWorkingSpace.CieXyzToRgbMatrix));
    }

    /// <summary>
    /// Gets the memory allocator.
    /// </summary>
    public MemoryAllocator MemoryAllocator { get; init; } = MemoryAllocator.Default;

    /// <summary>
    /// Gets the source white point used for chromatic adaptation in conversions from/to XYZ color space.
    /// </summary>
    public CieXyz SourceWhitePoint { get; init; } = KnownIlluminants.D50;

    /// <summary>
    /// Gets the destination white point used for chromatic adaptation in conversions from/to XYZ color space.
    /// </summary>
    public CieXyz TargetWhitePoint { get; init; } = KnownIlluminants.D50;

    /// <summary>
    /// Gets the source working space used for companding in conversions from/to XYZ color space.
    /// </summary>
    public RgbWorkingSpace SourceRgbWorkingSpace { get; init; } = KnownRgbWorkingSpaces.SRgb;

    /// <summary>
    /// Gets the destination working space used for companding in conversions from/to XYZ color space.
    /// </summary>
    public RgbWorkingSpace TargetRgbWorkingSpace { get; init; } = KnownRgbWorkingSpaces.SRgb;

    /// <summary>
    /// Gets the matrices, biases and intensity used for XYB conversion.
    /// The default is <see cref="KnownXybTransforms.Iso18181"/>, with the standard JPEG XL coefficients and an intensity target of 255 nits.
    /// </summary>
    /// <remarks>
    /// The matrices must match <see cref="SourceRgbWorkingSpace"/> when converting from XYB,
    /// or <see cref="TargetRgbWorkingSpace"/> when converting to XYB. The ISO coefficients require sRGB primaries and D65.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is an uninitialized transform with a zero intensity target.</exception>
    public XybTransform XybTransform
    {
        get => this.xybTransform ?? KnownXybTransforms.Iso18181;
        init
        {
            // A default struct bypasses the transform constructor. Reject its zero intensity before scaling matrices.
            Guard.MustBeGreaterThan(value.IntensityTarget, 0F, nameof(value));

            this.xybTransform = value;
        }
    }

    /// <summary>
    /// Gets the YCbCr matrix to used to perform conversions from/to RGB.
    /// </summary>
    public YCbCrTransform YCbCrTransform
    {
        get => this.yCbCrTransform;
        init
        {
            this.yCbCrTransform = value;
            this.TransposedYCbCrTransform = value.Transpose();
        }
    }

    /// <summary>
    /// Gets the source ICC profile.
    /// </summary>
    public IccProfile? SourceIccProfile { get; init; }

    /// <summary>
    /// Gets the target ICC profile.
    /// </summary>
    public IccProfile? TargetIccProfile { get; init; }

    /// <summary>
    /// Gets the interpolation method used for ICC color lookup tables. Defaults to <see cref="IccInterpolationMethod.Auto"/>.
    /// </summary>
    public IccInterpolationMethod IccInterpolationMethod { get; init; }

    /// <summary>
    /// Gets a value indicating whether gamma and parametric ICC curves use the magnitude of a negative input
    /// and set a negative sign on the result. The default is <see langword="false"/>, which uses the signed input directly.
    /// </summary>
    public bool UseSymmetricIccCurves { get; init; }

    /// <summary>
    /// Gets a value indicating whether ICC conversion maps the source black point to the target black point.
    /// </summary>
    /// <remarks>
    /// <para>The default is <see langword="false"/>.</para>
    /// <para>
    /// When the value is <see langword="true"/>, the conversion scales all colors.
    /// The darkest color of the source profile becomes the darkest color of the target profile. White does not change.
    /// Use this value when the two devices have a different black, for example a printer and a display.
    /// </para>
    /// <para>In these cases, the conversion makes no adjustment, even if the value is <see langword="true"/>:</para>
    /// <list type="bullet">
    /// <item><description>The rendering intent is absolute colorimetric.</description></item>
    /// <item><description>
    /// The source profile or the target profile is not an RGB, grayscale, or CMYK profile.
    /// Or its class is not input, display, output, or color space.
    /// </description></item>
    /// <item><description>The two profiles have the same black point.</description></item>
    /// </list>
    /// </remarks>
    public bool UseBlackPointCompensation { get; init; }

    /// <summary>
    /// Gets the transformation matrix used in conversion to perform chromatic adaptation.
    /// <see cref="KnownChromaticAdaptationMatrices"/> for further information. Default is Bradford.
    /// </summary>
    public Matrix4x4 AdaptationMatrix
    {
        get => this.adaptationMatrix;
        init
        {
            this.adaptationMatrix = value;
            _ = Matrix4x4.Invert(value, out Matrix4x4 inverted);
            this.InverseAdaptationMatrix = inverted;
        }
    }

    internal YCbCrTransform TransposedYCbCrTransform { get; private set; }

    /// <summary>
    /// Gets the intensity-scaled XYB-to-XYZ and XYZ-to-XYB matrices, prepared on first XYB conversion.
    /// </summary>
    internal XybTransform PreparedXybTransform => this.preparedXybTransform.Value;

    internal Matrix4x4 InverseAdaptationMatrix { get; private set; }
}
