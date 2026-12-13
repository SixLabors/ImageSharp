// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.ColorProfiles.Icc;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;

namespace SixLabors.ImageSharp.ColorProfiles;

/// <summary>
/// Allows the conversion of color profiles.
/// </summary>
public class ColorProfileConverter
{
    /// <summary>
    /// The ICC transforms, built on first use. They depend only on the immutable options and hold no mutable state,
    /// so every conversion and every thread shares them.
    /// </summary>
    private readonly Lazy<ColorProfileConverterExtensionsIcc.IccTransform> iccTransform;

    private readonly bool useIccProfiles;

    /// <summary>
    /// Initializes a new instance of the <see cref="ColorProfileConverter"/> class.
    /// </summary>
    public ColorProfileConverter()
        : this(new ColorConversionOptions())
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ColorProfileConverter"/> class.
    /// </summary>
    /// <param name="options">The color profile conversion options.</param>
    public ColorProfileConverter(ColorConversionOptions options)
    {
        this.Options = options;
        this.useIccProfiles = options.SourceIccProfile != null && options.TargetIccProfile != null;

        // Retain the factory once instead of allocating it for each converted row.
        // PublicationOnly publishes one transform and permits retry after a failed construction, as before.
        this.iccTransform = new(() => new ColorProfileConverterExtensionsIcc.IccTransform(this.Options), LazyThreadSafetyMode.PublicationOnly);
    }

    /// <summary>
    /// Gets the color profile conversion options.
    /// </summary>
    public ColorConversionOptions Options { get; }

    /// <summary>
    /// Gets the ICC transforms of this converter, building them on first use.
    /// </summary>
    /// <returns>The <see cref="ColorProfileConverterExtensionsIcc.IccTransform"/>.</returns>
    internal ColorProfileConverterExtensionsIcc.IccTransform GetIccTransform()
        => this.iccTransform.Value;

    internal (CieXyz From, CieXyz To) GetChromaticAdaptionWhitePoints<TFrom, TTo>()
               where TFrom : struct, IColorProfile
               where TTo : struct, IColorProfile
    {
        CieXyz sourceWhitePoint = TFrom.GetChromaticAdaptionWhitePointSource() == ChromaticAdaptionWhitePointSource.WhitePoint
            ? this.Options.SourceWhitePoint
            : this.Options.SourceRgbWorkingSpace.WhitePoint;

        CieXyz targetWhitePoint = TTo.GetChromaticAdaptionWhitePointSource() == ChromaticAdaptionWhitePointSource.WhitePoint
            ? this.Options.TargetWhitePoint
            : this.Options.TargetRgbWorkingSpace.WhitePoint;

        return (sourceWhitePoint, targetWhitePoint);
    }

    /// <summary>
    /// Creates the converter that a decoder uses to convert samples from the source profile to sRGB.
    /// </summary>
    /// <param name="sourceProfile">The profile of the decoded samples.</param>
    /// <param name="allocator">The allocator for conversion buffers.</param>
    /// <param name="useSymmetricIccCurves">
    /// Selects how a gamma curve or a parametric curve converts a sample below zero.
    /// <see langword="true"/>: the curve converts the positive value of the sample, then makes the result negative. Libjxl does this.
    /// <see langword="false"/>: the curve converts the negative sample directly. Little CMS does this.
    /// The JPEG XL decoder passes <see langword="true"/>. All other decoders pass <see langword="false"/>.
    /// </param>
    /// <returns>The converter, or null if the profile cannot supply a transform.</returns>
    /// <exception cref="InvalidImageContentException">The profile is invalid and the decoder that read it uses the strict mode.</exception>
    internal static ColorProfileConverter? CreateForDecoding(IccProfile sourceProfile, MemoryAllocator allocator, bool useSymmetricIccCurves)
    {
        if (sourceProfile.IsUnusableForDecoding)
        {
            return null;
        }

        // All decoders get their options here. Only the curve setting of the caller is different.
        ColorProfileConverter converter = new(new ColorConversionOptions
        {
            MemoryAllocator = allocator,
            SourceIccProfile = sourceProfile,
            TargetIccProfile = CompactSrgbV4Profile.Profile,
            UseSymmetricIccCurves = useSymmetricIccCurves,

            // The black of a print profile is lighter than sRGB black.
            // Without compensation, a relative colorimetric conversion keeps that difference.
            // Then dark colors are too light on a display.
            // With compensation, the conversion maps the black of the source profile to sRGB black.
            UseBlackPointCompensation = true
        });

        // A profile with valid tag ranges can still have a tag that cannot supply a transform, such as a colorant tag without a value.
        // Build the transform on the converter that will use it. Check before any pixels are written.
        try
        {
            _ = converter.GetIccTransform();
        }
        catch (InvalidIccProfileException ex)
        {
            // The profile is ancillary data. The Strict mode reports the damage. The other modes continue without the profile.
            if (!sourceProfile.IgnoresAncillaryErrors)
            {
                throw new InvalidImageContentException("Invalid ICC profile.", ex);
            }

            sourceProfile.IsUnusableForDecoding = true;
            return null;
        }
        catch (Exception ex) when (sourceProfile.WasRecovered && ex is ArgumentException or NotSupportedException or NotImplementedException)
        {
            // Recovery can leave tag data that the transform cannot use. A complete profile that this library does not support keeps its exception.
            sourceProfile.IsUnusableForDecoding = true;
            return null;
        }

        return converter;
    }

    /// <summary>
    /// Checks whether the converter uses an ICC profile pair.
    /// </summary>
    /// <returns>Whether ICC conversion is enabled.</returns>
    internal bool ShouldUseIccProfiles() => this.useIccProfiles;
}
