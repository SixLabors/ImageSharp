// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles.Conversion.Icc;
using SixLabors.ImageSharp.ColorProfiles.Icc;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;

namespace SixLabors.ImageSharp.ColorProfiles;

internal static class ColorProfileConverterExtensionsIcc
{
    private static readonly float[] PcsV2FromBlackPointScale =
        [0.9965153F, 0.9965269F, 0.9965208F, 1F,
         0.9965153F, 0.9965269F, 0.9965208F, 1F,
         0.9965153F, 0.9965269F, 0.9965208F, 1F,
         0.9965153F, 0.9965269F, 0.9965208F, 1F];

    private static readonly float[] PcsV2FromBlackPointOffset =
        [0.00336F, 0.0034731F, 0.00287F, 0F,
         0.00336F, 0.0034731F, 0.00287F, 0F,
         0.00336F, 0.0034731F, 0.00287F, 0F,
         0.00336F, 0.0034731F, 0.00287F, 0F];

    private static readonly float[] PcsV2ToBlackPointScale =
        [1.0034969F, 1.0034852F, 1.0034913F, 1F,
         1.0034969F, 1.0034852F, 1.0034913F, 1F,
         1.0034969F, 1.0034852F, 1.0034913F, 1F,
         1.0034969F, 1.0034852F, 1.0034913F, 1F];

    private static readonly float[] PcsV2ToBlackPointOffset =
        [0.0033717495F, 0.0034852044F, 0.0028800198F, 0F,
         0.0033717495F, 0.0034852044F, 0.0028800198F, 0F,
         0.0033717495F, 0.0034852044F, 0.0028800198F, 0F,
         0.0033717495F, 0.0034852044F, 0.0028800198F, 0F];

    /// <summary>
    /// Converts a color value from one ICC color profile to another using the specified color profile converter.
    /// </summary>
    /// <remarks>
    /// This method performs color conversion using ICC profiles, ensuring accurate color mapping
    /// between different color spaces. Both the source and target ICC profiles must be provided in the converter's
    /// options. The method supports perceptual adjustments when required by the profiles.
    /// </remarks>
    /// <typeparam name="TFrom">The type representing the source color profile. Must implement <see cref="IColorProfile{TFrom}"/>.</typeparam>
    /// <typeparam name="TTo">The type representing the destination color profile. Must implement <see cref="IColorProfile{TTo}"/>.</typeparam>
    /// <param name="converter">The color profile converter configured with source and target ICC profiles.</param>
    /// <param name="source">The color value to convert, defined in the source color profile.</param>
    /// <returns>
    /// A color value in the target color profile, resulting from the ICC profile-based conversion of the source value.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown if either the source or target ICC profile is missing from the converter options.
    /// </exception>
    internal static TTo ConvertUsingIccProfile<TFrom, TTo>(this ColorProfileConverter converter, in TFrom source)
        where TFrom : struct, IColorProfile<TFrom>
        where TTo : struct, IColorProfile<TTo>
    {
        // TODO: Validation of ICC Profiles against color profile. Is this possible?
        if (converter.Options.SourceIccProfile is null)
        {
            throw new InvalidOperationException("Source ICC profile is missing.");
        }

        if (converter.Options.TargetIccProfile is null)
        {
            throw new InvalidOperationException("Target ICC profile is missing.");
        }

        // The embedded source profile supplies the connection's intent. Use it for both transform
        // selection and PCS adjustment; the destination header may recommend a different intent.
        IccRenderingIntent renderingIntent = converter.Options.SourceIccProfile.Header.RenderingIntent;
        ConversionParams sourceParams = new(converter.Options.SourceIccProfile, toPcs: true, renderingIntent);
        ConversionParams targetParams = new(converter.Options.TargetIccProfile, toPcs: false, renderingIntent);

        ColorProfileConverter pcsConverter = new(new ColorConversionOptions
        {
            MemoryAllocator = converter.Options.MemoryAllocator,
            SourceWhitePoint = KnownIlluminants.D50Icc,
            TargetWhitePoint = KnownIlluminants.D50Icc
        });

        // Normalize the source, then convert to the PCS space.
        Vector4 sourcePcs = sourceParams.Converter.Calculate(source.ToScaledVector4());

        // If both profiles need PCS adjustment, they both share the same unadjusted PCS space
        // cancelling out the need to make the adjustment
        // except if using TRC transforms, which always requires perceptual handling
        // TODO: this does not include adjustment for absolute intent, which would double existing complexity, suggest throwing exception and addressing in future update
        bool anyProfileNeedsPerceptualAdjustment = sourceParams.HasNoPerceptualHandling || targetParams.HasNoPerceptualHandling;
        bool oneProfileHasV2PerceptualAdjustment = sourceParams.HasV2PerceptualHandling ^ targetParams.HasV2PerceptualHandling;

        Vector4 targetPcs = anyProfileNeedsPerceptualAdjustment || oneProfileHasV2PerceptualAdjustment
            ? GetTargetPcsWithPerceptualAdjustment(sourcePcs, sourceParams, targetParams, pcsConverter)
            : GetTargetPcsWithoutAdjustment(sourcePcs, sourceParams, targetParams, pcsConverter);

        return TTo.FromScaledVector4(targetParams.Converter.Calculate(targetPcs));
    }

    /// <summary>
    /// Converts a span of color values from a source color profile to a destination color profile using ICC profiles.
    /// </summary>
    /// <remarks>
    /// This method performs color conversion by transforming the input values through the Profile
    /// Connection Space (PCS) as defined by the provided ICC profiles. Perceptual adjustments are applied as required
    /// by the profiles. The method does not support absolute colorimetric intent and will not perform such
    /// conversions.
    /// </remarks>
    /// <typeparam name="TFrom">The type representing the source color profile. Must implement <see cref="IColorProfile{TFrom}"/>.</typeparam>
    /// <typeparam name="TTo">The type representing the destination color profile. Must implement <see cref="IColorProfile{TTo}"/>.</typeparam>
    /// <param name="converter">The color profile converter that provides conversion options and ICC profiles.</param>
    /// <param name="source">
    /// A read-only span containing the source color values to convert. The values must conform to the source color
    /// profile.
    /// </param>
    /// <param name="destination">
    /// A span to receive the converted color values in the destination color profile. Must be at least as large as the
    /// source span.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Thrown if the source or target ICC profile is missing from the converter options.
    /// </exception>
    internal static void ConvertUsingIccProfile<TFrom, TTo>(this ColorProfileConverter converter, ReadOnlySpan<TFrom> source, Span<TTo> destination)
        where TFrom : struct, IColorProfile<TFrom>
        where TTo : struct, IColorProfile<TTo>
    {
        // TODO: Validation of ICC Profiles against color profile. Is this possible?
        if (converter.Options.SourceIccProfile is null)
        {
            throw new InvalidOperationException("Source ICC profile is missing.");
        }

        if (converter.Options.TargetIccProfile is null)
        {
            throw new InvalidOperationException("Target ICC profile is missing.");
        }

        Guard.MustBeGreaterThanOrEqualTo(source.Length, destination.Length, nameof(destination));

        IccTransform transform = new(converter.Options.SourceIccProfile, converter.Options.TargetIccProfile, false);
        transform.Convert(source, destination, converter.Options.MemoryAllocator);
    }

    /// <summary>
    /// Builds the transform that will convert the decoder's samples to sRGB.
    /// </summary>
    /// <param name="profile">The selected source profile, or null for default color conversion.</param>
    /// <returns>The transform, or null if the decoder must use its default conversion.</returns>
    public static IccTransform? CreateDecodingTransform(IccProfile? profile)
    {
        if (profile is null || profile.IsUnusableForDecoding)
        {
            return null;
        }

        try
        {
            // A recovered profile can be missing the tags that define the transform.
            // Build it before any samples are changed, so the caller can use its normal fallback.
            if (profile.Header.ProfileConnectionSpace is not (IccColorSpaceType.CieLab or IccColorSpaceType.CieXyz))
            {
                throw new InvalidIccProfileException("The ICC profile connection space is not supported.");
            }

            // The black of a print profile is lighter than sRGB black. Black point compensation maps
            // the black of the source profile to sRGB black, so the shadows keep their contrast.
            return new IccTransform(profile, CompactSrgbV4Profile.Profile, true);
        }
        catch (Exception ex) when (profile.WasRecovered && (ex is InvalidIccProfileException or ArgumentException or NotSupportedException or NotImplementedException))
        {
            profile.IsUnusableForDecoding = true;
            return null;
        }
    }

    /// <summary>
    /// Checks if the profile describes a device that supports black point detection.
    /// </summary>
    /// <param name="profile">The ICC profile.</param>
    /// <returns>Whether the profile supports black point detection.</returns>
    private static bool SupportsBlackPointCompensation(IccProfile profile)
        => profile.Header.DataColorSpace is IccColorSpaceType.Rgb or IccColorSpaceType.Gray or IccColorSpaceType.Cmyk
        && profile.Header.Class is IccProfileClass.InputDevice or IccProfileClass.DisplayDevice or IccProfileClass.OutputDevice or IccProfileClass.ColorSpace;

    /// <summary>
    /// Creates a transform that only black point detection uses.
    /// </summary>
    /// <param name="profile">The device profile.</param>
    /// <param name="toPcs">Whether the transform converts device values to the PCS.</param>
    /// <param name="intent">The rendering intent of the transform.</param>
    /// <returns>The transform, or null if the profile cannot supply it.</returns>
    private static ConversionParams? CreateBlackPointConversion(IccProfile profile, bool toPcs, IccRenderingIntent intent)
    {
        if (!IccConverterBase.SupportsConversion(profile, toPcs, intent))
        {
            return null;
        }

        try
        {
            return new ConversionParams(profile, toPcs, intent);
        }
        catch (Exception ex) when (ex is InvalidIccProfileException or ArgumentException or NotSupportedException or NotImplementedException)
        {
            // The color conversion does not use this transform, so invalid data in its table must not stop the conversion.
            // The profile then supplies no black point.
            return null;
        }
    }

    /// <summary>
    /// Detects the neutral black point of an ICC device in D50 XYZ units.
    /// </summary>
    /// <remarks>
    /// The procedure is section 4.2.3 of ISO 18619, "Image technology colour management - Black point compensation".
    /// The section numbers in this file are from the ICC version of that standard (2013).
    /// </remarks>
    /// <param name="profile">The device profile.</param>
    /// <param name="intent">The rendering intent of the connection.</param>
    /// <param name="pcsOptions">The D50 Lab and XYZ conversion settings.</param>
    /// <param name="existingForward">The device-to-PCS transform to reuse, or null to create one.</param>
    /// <returns>The black point, or zero if the profile cannot provide it.</returns>
    private static Vector3 DetectBlackPoint(
        IccProfile profile,
        IccRenderingIntent intent,
        ColorConversionOptions pcsOptions,
        ConversionParams? existingForward)
    {
        if (profile.Header.Version.Major >= 4
            && intent is IccRenderingIntent.Perceptual or IccRenderingIntent.Saturation)
        {
            if (!IccConverterBase.IsMatrixShaper(profile))
            {
                // ICC v4 tables use the reference-medium black point for these intents.
                return new Vector3(.00336F, .0034731F, .00287F);
            }

            // Matrix profiles use their relative colorimetric black point for these intents.
            intent = IccRenderingIntent.MediaRelativeColorimetric;
            existingForward = null;
        }

        CieLab lab;

        if (intent == IccRenderingIntent.MediaRelativeColorimetric
            && profile.Header.Class == IccProfileClass.OutputDevice && profile.Header.DataColorSpace == IccColorSpaceType.Cmyk)
        {
            if (!IccConverterBase.SupportsBlackPointIntent(profile, IccRenderingIntent.Perceptual))
            {
                return Vector3.Zero;
            }

            // Maximum ink can exceed the profile's ink limit. Use the perceptual reverse table to get printable black.
            // The relative forward table measures that black in the connection space.
            ConversionParams? reverse = CreateBlackPointConversion(profile, false, IccRenderingIntent.Perceptual);
            ConversionParams? forward = reverse is null ? null : existingForward ?? CreateBlackPointConversion(profile, true, intent);

            if (reverse is null || forward is null)
            {
                return Vector3.Zero;
            }

            Vector4 blackPcs = reverse.PcsType == IccColorSpaceType.CieLab ? default(CieLab).ToScaledVector4() : Vector4.Zero;

            if (profile.Header.Version.Major >= 4)
            {
                // The perceptual table of an ICC v4 profile uses the reference-medium black point, not zero.
                // Little CMS 2.19 maps PCS black to that black point before this table. This code does the same.
                CieXyz perceptualBlack = new(.00336F, .0034731F, .00287F);
                blackPcs = reverse.PcsType == IccColorSpaceType.CieLab
                    ? CieLab.FromProfileConnectingSpace(pcsOptions, in perceptualBlack).ToScaledVector4()
                    : perceptualBlack.ToScaledVector4();
            }

            if (reverse.Is16BitLutEntry && reverse.PcsType == IccColorSpaceType.CieLab)
            {
                // Legacy Lab tables encode L*=100 as 0xFF00.
                blackPcs = LabToLabV2(blackPcs);
            }

            Vector4 deviceBlack = reverse.Converter.Calculate(blackPcs);
            lab = DecodeBlackPointPcs(forward.Converter.Calculate(deviceBlack), forward, pcsOptions);

            // ISO 18619, 4.2.3: an L* above 50 becomes 50, and a* and b* become zero.
            lab = new CieLab(MathF.Min(lab.L, 50F), 0F, 0F);
        }
        else
        {
            // The transform can fall back to AToB0. Black point detection needs a table for the selected intent or matrix and curve tags.
            if (!IccConverterBase.SupportsBlackPointIntent(profile, intent))
            {
                return Vector3.Zero;
            }

            ConversionParams? forward = existingForward ?? CreateBlackPointConversion(profile, true, intent);

            if (forward is null)
            {
                return Vector3.Zero;
            }

            Vector4 endpoint = profile.Header.DataColorSpace == IccColorSpaceType.Cmyk ? Vector4.One : Vector4.Zero;
            lab = DecodeBlackPointPcs(forward.Converter.Calculate(endpoint), forward, pcsOptions);

            // ISO 18619, 4.2.3: an L* above 50 becomes 50, and a* and b* become zero.
            // ISO 18619 does not give the two other limits. Little CMS 2.19 has them.
            // This code keeps them so that the result is the same: an L* above 95 or below 0 becomes 0.
            lab = new CieLab(lab.L is < 0F or > 95F ? 0F : MathF.Min(lab.L, 50F), 0F, 0F);
        }

        return lab.ToProfileConnectingSpace(pcsOptions).ToVector3();
    }

    /// <summary>
    /// Converts encoded Lab or XYZ values to Lab.
    /// </summary>
    /// <param name="encoded">The encoded PCS value.</param>
    /// <param name="profile">The profile transform that supplies the PCS encoding.</param>
    /// <param name="options">The D50 conversion settings.</param>
    /// <returns>The output in ordinary Lab units.</returns>
    private static CieLab DecodeBlackPointPcs(Vector4 encoded, ConversionParams profile, ColorConversionOptions options)
    {
        if (profile.PcsType == IccColorSpaceType.CieLab)
        {
            return CieLab.FromScaledVector4(profile.Is16BitLutEntry ? LabV2ToLab(encoded) : encoded);
        }

        CieXyz xyz = CieXyz.FromScaledVector4(encoded);
        return CieLab.FromProfileConnectingSpace(options, in xyz);
    }

    private static Vector4 GetTargetPcsWithoutAdjustment(
        Vector4 sourcePcs,
        ConversionParams sourceParams,
        ConversionParams targetParams,
        ColorProfileConverter pcsConverter)
    {
        // Profile connecting spaces can only be Lab, XYZ.
        // 16-bit Lab encodings changed from v2 to v4, but 16-bit LUTs always use the legacy encoding regardless of version
        // so ensure that Lab is using the correct encoding when a 16-bit LUT is used
        switch (sourceParams.PcsType)
        {
            // Convert from Lab to XYZ.
            case IccColorSpaceType.CieLab when targetParams.PcsType is IccColorSpaceType.CieXyz:
            {
                sourcePcs = sourceParams.Is16BitLutEntry ? LabV2ToLab(sourcePcs) : sourcePcs;
                CieLab lab = CieLab.FromScaledVector4(sourcePcs);
                CieXyz xyz = pcsConverter.Convert<CieLab, CieXyz>(in lab);
                return xyz.ToScaledVector4();
            }

            // Convert from XYZ to Lab.
            case IccColorSpaceType.CieXyz when targetParams.PcsType is IccColorSpaceType.CieLab:
            {
                CieXyz xyz = CieXyz.FromScaledVector4(sourcePcs);
                CieLab lab = pcsConverter.Convert<CieXyz, CieLab>(in xyz);
                Vector4 targetPcs = lab.ToScaledVector4();
                return targetParams.Is16BitLutEntry ? LabToLabV2(targetPcs) : targetPcs;
            }

            // Convert from XYZ to XYZ.
            case IccColorSpaceType.CieXyz when targetParams.PcsType is IccColorSpaceType.CieXyz:
            {
                CieXyz xyz = CieXyz.FromScaledVector4(sourcePcs);
                CieXyz targetXyz = pcsConverter.Convert<CieXyz, CieXyz>(in xyz);
                return targetXyz.ToScaledVector4();
            }

            // Convert from Lab to Lab.
            case IccColorSpaceType.CieLab when targetParams.PcsType is IccColorSpaceType.CieLab:
            {
                // if both source and target LUT use same v2 LAB encoding, no need to correct them
                if (sourceParams.Is16BitLutEntry && targetParams.Is16BitLutEntry)
                {
                    CieLab sourceLab = CieLab.FromScaledVector4(sourcePcs);
                    CieLab targetLab = pcsConverter.Convert<CieLab, CieLab>(in sourceLab);
                    return targetLab.ToScaledVector4();
                }
                else
                {
                    sourcePcs = sourceParams.Is16BitLutEntry ? LabV2ToLab(sourcePcs) : sourcePcs;
                    CieLab sourceLab = CieLab.FromScaledVector4(sourcePcs);
                    CieLab targetLab = pcsConverter.Convert<CieLab, CieLab>(in sourceLab);
                    Vector4 targetPcs = targetLab.ToScaledVector4();
                    return targetParams.Is16BitLutEntry ? LabToLabV2(targetPcs) : targetPcs;
                }
            }

            default:
                throw new ArgumentOutOfRangeException($"Source PCS {sourceParams.PcsType} to target PCS {targetParams.PcsType} is not supported");
        }
    }

    private static void GetTargetPcsWithoutAdjustment(
        Span<Vector4> pcs,
        ConversionParams sourceParams,
        ConversionParams targetParams,
        ColorProfileConverter pcsConverter)
    {
        // Profile connecting spaces can only be Lab, XYZ.
        // 16-bit Lab encodings changed from v2 to v4, but 16-bit LUTs always use the legacy encoding regardless of version
        // so ensure that Lab is using the correct encoding when a 16-bit LUT is used
        switch (sourceParams.PcsType)
        {
            // Convert from Lab to XYZ.
            case IccColorSpaceType.CieLab when targetParams.PcsType is IccColorSpaceType.CieXyz:
            {
                if (sourceParams.Is16BitLutEntry)
                {
                    LabV2ToLab(pcs, pcs);
                }

                using IMemoryOwner<CieLab> pcsFromBuffer = pcsConverter.Options.MemoryAllocator.Allocate<CieLab>(pcs.Length);
                Span<CieLab> pcsFrom = pcsFromBuffer.GetSpan();

                using IMemoryOwner<CieXyz> pcsToBuffer = pcsConverter.Options.MemoryAllocator.Allocate<CieXyz>(pcs.Length);
                Span<CieXyz> pcsTo = pcsToBuffer.GetSpan();

                CieLab.FromScaledVector4(pcs, pcsFrom);
                pcsConverter.Convert<CieLab, CieXyz>(pcsFrom, pcsTo);

                CieXyz.ToScaledVector4(pcsTo, pcs);
                break;
            }

            // Convert from XYZ to Lab.
            case IccColorSpaceType.CieXyz when targetParams.PcsType is IccColorSpaceType.CieLab:
            {
                using IMemoryOwner<CieXyz> pcsFromBuffer = pcsConverter.Options.MemoryAllocator.Allocate<CieXyz>(pcs.Length);
                Span<CieXyz> pcsFrom = pcsFromBuffer.GetSpan();

                using IMemoryOwner<CieLab> pcsToBuffer = pcsConverter.Options.MemoryAllocator.Allocate<CieLab>(pcs.Length);
                Span<CieLab> pcsTo = pcsToBuffer.GetSpan();

                CieXyz.FromScaledVector4(pcs, pcsFrom);
                pcsConverter.Convert<CieXyz, CieLab>(pcsFrom, pcsTo);

                CieLab.ToScaledVector4(pcsTo, pcs);

                if (targetParams.Is16BitLutEntry)
                {
                    LabToLabV2(pcs, pcs);
                }

                break;
            }

            // Convert from XYZ to XYZ.
            case IccColorSpaceType.CieXyz when targetParams.PcsType is IccColorSpaceType.CieXyz:
            {
                using IMemoryOwner<CieXyz> pcsFromToBuffer = pcsConverter.Options.MemoryAllocator.Allocate<CieXyz>(pcs.Length);
                Span<CieXyz> pcsFromTo = pcsFromToBuffer.GetSpan();

                CieXyz.FromScaledVector4(pcs, pcsFromTo);
                pcsConverter.Convert<CieXyz, CieXyz>(pcsFromTo, pcsFromTo);

                CieXyz.ToScaledVector4(pcsFromTo, pcs);
                break;
            }

            // Convert from Lab to Lab.
            case IccColorSpaceType.CieLab when targetParams.PcsType is IccColorSpaceType.CieLab:
            {
                using IMemoryOwner<CieLab> pcsFromToBuffer = pcsConverter.Options.MemoryAllocator.Allocate<CieLab>(pcs.Length);
                Span<CieLab> pcsFromTo = pcsFromToBuffer.GetSpan();

                // if both source and target LUT use same v2 LAB encoding, no need to correct them
                if (sourceParams.Is16BitLutEntry && targetParams.Is16BitLutEntry)
                {
                    CieLab.FromScaledVector4(pcs, pcsFromTo);
                    pcsConverter.Convert<CieLab, CieLab>(pcsFromTo, pcsFromTo);
                    CieLab.ToScaledVector4(pcsFromTo, pcs);
                }
                else
                {
                    if (sourceParams.Is16BitLutEntry)
                    {
                        LabV2ToLab(pcs, pcs);
                    }

                    CieLab.FromScaledVector4(pcs, pcsFromTo);
                    pcsConverter.Convert<CieLab, CieLab>(pcsFromTo, pcsFromTo);
                    CieLab.ToScaledVector4(pcsFromTo, pcs);

                    if (targetParams.Is16BitLutEntry)
                    {
                        LabToLabV2(pcs, pcs);
                    }
                }

                break;
            }

            default:
                throw new ArgumentOutOfRangeException($"Source PCS {sourceParams.PcsType} to target PCS {targetParams.PcsType} is not supported");
        }
    }

    /// <summary>
    /// Effectively this is <see cref="GetTargetPcsWithoutAdjustment(Vector4, ConversionParams, ConversionParams, ColorProfileConverter)"/> with an extra step in the middle.
    /// It adjusts PCS by compensating for the black point used for perceptual intent in v2 profiles.
    /// The adjustment needs to be performed in XYZ space, potentially an overhead of 2 more conversions.
    /// Not required if both spaces need V2 correction, since they both have the same understanding of the PCS.
    /// Not compatible with PCS adjustment for absolute intent.
    /// </summary>
    /// <param name="sourcePcs">The source PCS values.</param>
    /// <param name="sourceParams">The source profile parameters.</param>
    /// <param name="targetParams">The target profile parameters.</param>
    /// <param name="pcsConverter">The converter to use for the PCS adjustments.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the source or target PCS is not supported.</exception>
    private static Vector4 GetTargetPcsWithPerceptualAdjustment(
        Vector4 sourcePcs,
        ConversionParams sourceParams,
        ConversionParams targetParams,
        ColorProfileConverter pcsConverter)
    {
        // all conversions are funneled through XYZ in case PCS adjustments need to be made
        CieXyz xyz;

        switch (sourceParams.PcsType)
        {
            // 16-bit Lab encodings changed from v2 to v4, but 16-bit LUTs always use the legacy encoding regardless of version
            // so convert Lab to modern v4 encoding when returned from a 16-bit LUT
            case IccColorSpaceType.CieLab:
                sourcePcs = sourceParams.Is16BitLutEntry ? LabV2ToLab(sourcePcs) : sourcePcs;
                CieLab lab = CieLab.FromScaledVector4(sourcePcs);
                xyz = pcsConverter.Convert<CieLab, CieXyz>(in lab);
                break;
            case IccColorSpaceType.CieXyz:
                xyz = CieXyz.FromScaledVector4(sourcePcs);
                break;
            default:
                throw new ArgumentOutOfRangeException($"Source PCS {sourceParams.PcsType} is not supported");
        }

        bool oneProfileHasV2PerceptualAdjustment = sourceParams.HasV2PerceptualHandling ^ targetParams.HasV2PerceptualHandling;

        // when converting from device to PCS with v2 perceptual intent
        // the black point needs to be adjusted to v4 after converting the PCS values
        if (sourceParams.HasNoPerceptualHandling ||
            (oneProfileHasV2PerceptualAdjustment && sourceParams.HasV2PerceptualHandling))
        {
            Vector3 vector = xyz.ToVector3();

            // when using LAB PCS, negative values are clipped before PCS adjustment (in DemoIccMAX)
            if (sourceParams.PcsType == IccColorSpaceType.CieLab)
            {
                vector = Vector3.Max(vector, Vector3.Zero);
            }

            xyz = new CieXyz(AdjustPcsFromV2BlackPoint(vector));
        }

        // when converting from PCS to device with v2 perceptual intent
        // the black point needs to be adjusted to v2 before converting the PCS values
        if (targetParams.HasNoPerceptualHandling ||
            (oneProfileHasV2PerceptualAdjustment && targetParams.HasV2PerceptualHandling))
        {
            Vector3 vector = AdjustPcsToV2BlackPoint(xyz.AsVector3Unsafe());

            // when using XYZ PCS, negative values are clipped after PCS adjustment (in DemoIccMAX)
            if (targetParams.PcsType == IccColorSpaceType.CieXyz)
            {
                vector = Vector3.Max(vector, Vector3.Zero);
            }

            xyz = new CieXyz(vector);
        }

        switch (targetParams.PcsType)
        {
            // 16-bit Lab encodings changed from v2 to v4, but 16-bit LUTs always use the legacy encoding regardless of version
            // so convert Lab back to legacy encoding before using in a 16-bit LUT
            case IccColorSpaceType.CieLab:
                CieLab lab = pcsConverter.Convert<CieXyz, CieLab>(in xyz);
                Vector4 targetPcs = lab.ToScaledVector4();
                return targetParams.Is16BitLutEntry ? LabToLabV2(targetPcs) : targetPcs;
            case IccColorSpaceType.CieXyz:
                return xyz.ToScaledVector4();
            default:
                throw new ArgumentOutOfRangeException($"Target PCS {targetParams.PcsType} is not supported");
        }
    }

    /// <summary>
    /// Effectively this is <see cref="GetTargetPcsWithoutAdjustment(Span{Vector4}, ConversionParams, ConversionParams, ColorProfileConverter)"/> with an extra step in the middle.
    /// It adjusts PCS by compensating for the black point used for perceptual intent in v2 profiles.
    /// The adjustment needs to be performed in XYZ space, potentially an overhead of 2 more conversions.
    /// Not required if both spaces need V2 correction, since they both have the same understanding of the PCS.
    /// Not compatible with PCS adjustment for absolute intent.
    /// With black point compensation, the black points of the two profiles replace the v2 adjustment.
    /// </summary>
    /// <param name="pcs">The PCS values from the source.</param>
    /// <param name="sourceParams">The source profile parameters.</param>
    /// <param name="targetParams">The target profile parameters.</param>
    /// <param name="pcsConverter">The converter to use for the PCS adjustments.</param>
    /// <param name="compensateBlack">Whether to use the black points from the two profiles.</param>
    /// <param name="blackScale">The scale for each XYZ component.</param>
    /// <param name="blackOffset">The offset for each XYZ component.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the source or target PCS is not supported.</exception>
    private static void GetTargetPcsWithPerceptualAdjustment(
        Span<Vector4> pcs,
        ConversionParams sourceParams,
        ConversionParams targetParams,
        ColorProfileConverter pcsConverter,
        bool compensateBlack,
        Vector3 blackScale,
        Vector3 blackOffset)
    {
        // All conversions are funneled through XYZ in case PCS adjustments need to be made
        using IMemoryOwner<CieXyz> xyzBuffer = pcsConverter.Options.MemoryAllocator.Allocate<CieXyz>(pcs.Length);
        Span<CieXyz> xyz = xyzBuffer.GetSpan();

        switch (sourceParams.PcsType)
        {
            // 16-bit Lab encodings changed from v2 to v4, but 16-bit LUTs always use the legacy encoding regardless of version
            // so convert Lab to modern v4 encoding when returned from a 16-bit LUT
            case IccColorSpaceType.CieLab:
            {
                if (sourceParams.Is16BitLutEntry)
                {
                    LabV2ToLab(pcs, pcs);
                }

                using IMemoryOwner<CieLab> pcsFromBuffer = pcsConverter.Options.MemoryAllocator.Allocate<CieLab>(pcs.Length);
                Span<CieLab> pcsFrom = pcsFromBuffer.GetSpan();
                CieLab.FromScaledVector4(pcs, pcsFrom);
                pcsConverter.Convert<CieLab, CieXyz>(pcsFrom, xyz);
                break;
            }

            case IccColorSpaceType.CieXyz:
                CieXyz.FromScaledVector4(pcs, xyz);
                break;
            default:
                throw new ArgumentOutOfRangeException($"Source PCS {sourceParams.PcsType} is not supported");
        }

        if (compensateBlack)
        {
            // ISO 18619, 4.2.7: multiply each XYZ value by the scale, then add the offset.
            // Negative values stay negative. A clip here changes the color before the target matrix or curves.
            // One pass of Vector3 operations changes the values in place, with no temporary buffer.
            for (int i = 0; i < xyz.Length; i++)
            {
                xyz[i] = new CieXyz((xyz[i].AsVector3Unsafe() * blackScale) + blackOffset);
            }
        }
        else
        {
            bool oneProfileHasV2PerceptualAdjustment = sourceParams.HasV2PerceptualHandling ^ targetParams.HasV2PerceptualHandling;

            using IMemoryOwner<Vector4> vectorBuffer = pcsConverter.Options.MemoryAllocator.Allocate<Vector4>(pcs.Length);
            Span<Vector4> vector = vectorBuffer.GetSpan();

            // When converting from device to PCS with v2 perceptual intent
            // the black point needs to be adjusted to v4 after converting the PCS values
            if (sourceParams.HasNoPerceptualHandling ||
                (oneProfileHasV2PerceptualAdjustment && sourceParams.HasV2PerceptualHandling))
            {
                CieXyz.ToVector4(xyz, vector);

                // When using LAB PCS, negative values are clipped before PCS adjustment (in DemoIccMAX)
                if (sourceParams.PcsType == IccColorSpaceType.CieLab)
                {
                    ClipNegative(vector);
                }

                AdjustPcsFromV2BlackPoint(vector, vector);
                CieXyz.FromVector4(vector, xyz);
            }

            // When converting from PCS to device with v2 perceptual intent
            // the black point needs to be adjusted to v2 before converting the PCS values
            if (targetParams.HasNoPerceptualHandling ||
                (oneProfileHasV2PerceptualAdjustment && targetParams.HasV2PerceptualHandling))
            {
                CieXyz.ToVector4(xyz, vector);
                AdjustPcsToV2BlackPoint(vector, vector);

                // When using XYZ PCS, negative values are clipped after PCS adjustment (in DemoIccMAX)
                if (targetParams.PcsType == IccColorSpaceType.CieXyz)
                {
                    ClipNegative(vector);
                }

                CieXyz.FromVector4(vector, xyz);
            }
        }

        switch (targetParams.PcsType)
        {
            // 16-bit Lab encodings changed from v2 to v4, but 16-bit LUTs always use the legacy encoding regardless of version
            // so convert Lab back to legacy encoding before using in a 16-bit LUT
            case IccColorSpaceType.CieLab:
            {
                using IMemoryOwner<CieLab> pcsToBuffer = pcsConverter.Options.MemoryAllocator.Allocate<CieLab>(pcs.Length);
                Span<CieLab> pcsTo = pcsToBuffer.GetSpan();
                pcsConverter.Convert<CieXyz, CieLab>(xyz, pcsTo);

                CieLab.ToScaledVector4(pcsTo, pcs);

                if (targetParams.Is16BitLutEntry)
                {
                    LabToLabV2(pcs, pcs);
                }

                break;
            }

            case IccColorSpaceType.CieXyz:
                CieXyz.ToScaledVector4(xyz, pcs);
                break;
            default:
                throw new ArgumentOutOfRangeException($"Target PCS {targetParams.PcsType} is not supported");
        }
    }

    // as per DemoIccMAX icPerceptual values in IccCmm.h
    // refBlack = 0.00336F, 0.0034731F, 0.00287F
    // refWhite = 0.9642F, 1.0000F, 0.8249F
    // scale = 1 - (refBlack / refWhite)
    // offset = refBlack
    private static Vector3 AdjustPcsFromV2BlackPoint(Vector3 xyz)
        => (xyz * new Vector3(0.9965153F, 0.9965269F, 0.9965208F)) + new Vector3(0.00336F, 0.0034731F, 0.00287F);

    // as per DemoIccMAX icPerceptual values in IccCmm.h
    // refBlack = 0.00336F, 0.0034731F, 0.00287F
    // refWhite = 0.9642F, 1.0000F, 0.8249F
    // scale = 1 / (1 - (refBlack / refWhite))
    // offset = -refBlack * scale
    private static Vector3 AdjustPcsToV2BlackPoint(Vector3 xyz)
        => (xyz * new Vector3(1.0034969F, 1.0034852F, 1.0034913F)) - new Vector3(0.0033717495F, 0.0034852044F, 0.0028800198F);

    private static void AdjustPcsFromV2BlackPoint(Span<Vector4> source, Span<Vector4> destination)
    {
        if (Vector.IsHardwareAccelerated && Vector<float>.IsSupported &&
            Vector<float>.Count <= Vector512<float>.Count &&
            source.Length * 4 >= Vector<float>.Count)
        {
            // TODO: Check our constants. They may require scaling.
            Vector<float> vScale = new(PcsV2FromBlackPointScale.AsSpan()[..Vector<float>.Count]);
            Vector<float> vOffset = new(PcsV2FromBlackPointOffset.AsSpan()[..Vector<float>.Count]);

            // SIMD loop
            int i = 0;
            int simdBatchSize = Vector<float>.Count / 4; // Number of Vector4 elements per SIMD batch
            for (; i <= source.Length - simdBatchSize; i += simdBatchSize)
            {
                // Load the vector from source span
                Vector<float> v = Unsafe.ReadUnaligned<Vector<float>>(ref Unsafe.As<Vector4, byte>(ref source[i]));

                // Scale and offset the vector
                v *= vScale;
                v += vOffset;

                // Write the vector to the destination span
                Unsafe.WriteUnaligned(ref Unsafe.As<Vector4, byte>(ref destination[i]), v);
            }

            // Scalar fallback for remaining elements
            for (; i < source.Length; i++)
            {
                Vector4 s = source[i];
                s *= new Vector4(0.9965153F, 0.9965269F, 0.9965208F, 1F);
                s += new Vector4(0.00336F, 0.0034731F, 0.00287F, 0F);
                destination[i] = s;
            }
        }
        else
        {
            // Scalar fallback if SIMD is not supported
            for (int i = 0; i < source.Length; i++)
            {
                Vector4 s = source[i];
                s *= new Vector4(0.9965153F, 0.9965269F, 0.9965208F, 1F);
                s += new Vector4(0.00336F, 0.0034731F, 0.00287F, 0F);
                destination[i] = s;
            }
        }
    }

    private static void AdjustPcsToV2BlackPoint(Span<Vector4> source, Span<Vector4> destination)
    {
        if (Vector.IsHardwareAccelerated && Vector<float>.IsSupported &&
            Vector<float>.Count <= Vector512<float>.Count &&
            source.Length * 4 >= Vector<float>.Count)
        {
            // TODO: Check our constants. They may require scaling.
            Vector<float> vScale = new(PcsV2ToBlackPointScale.AsSpan()[..Vector<float>.Count]);
            Vector<float> vOffset = new(PcsV2ToBlackPointOffset.AsSpan()[..Vector<float>.Count]);

            // SIMD loop
            int i = 0;
            int simdBatchSize = Vector<float>.Count / 4; // Number of Vector4 elements per SIMD batch
            for (; i <= source.Length - simdBatchSize; i += simdBatchSize)
            {
                // Load the vector from source span
                Vector<float> v = Unsafe.ReadUnaligned<Vector<float>>(ref Unsafe.As<Vector4, byte>(ref source[i]));

                // Scale and offset the vector
                v *= vScale;
                v -= vOffset;

                // Write the vector to the destination span
                Unsafe.WriteUnaligned(ref Unsafe.As<Vector4, byte>(ref destination[i]), v);
            }

            // Scalar fallback for remaining elements
            for (; i < source.Length; i++)
            {
                Vector4 s = source[i];
                s *= new Vector4(1.0034969F, 1.0034852F, 1.0034913F, 1F);
                s -= new Vector4(0.0033717495F, 0.0034852044F, 0.0028800198F, 0F);
                destination[i] = s;
            }
        }
        else
        {
            // Scalar fallback if SIMD is not supported
            for (int i = 0; i < source.Length; i++)
            {
                Vector4 s = source[i];
                s *= new Vector4(1.0034969F, 1.0034852F, 1.0034913F, 1F);
                s -= new Vector4(0.0033717495F, 0.0034852044F, 0.0028800198F, 0F);
                destination[i] = s;
            }
        }
    }

    private static void ClipNegative(Span<Vector4> source)
    {
        // Vector4 values are contiguous floats, so flattening preserves the component order
        // while allowing one shared tensor traversal to process every channel and SIMD tail.
        Span<float> values = MemoryMarshal.Cast<Vector4, float>(source);
        TensorPrimitives_.Max(values, 0F, values);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector4 LabToLabV2(Vector4 input)
        => input * 65280F / 65535F;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector4 LabV2ToLab(Vector4 input)
        => input * 65535F / 65280F;

    private static void LabToLabV2(Span<Vector4> source, Span<Vector4> destination)
        => LabToLab(source, destination, 65280F / 65535F);

    private static void LabV2ToLab(Span<Vector4> source, Span<Vector4> destination)
        => LabToLab(source, destination, 65535F / 65280F);

    private static void LabToLab(Span<Vector4> source, Span<Vector4> destination, [ConstantExpected] float scale)
    {
        // Reinterpreting both spans exposes all four components to one multiplication traversal;
        // the source and destination retain their original Vector4 boundaries after the operation.
        TensorPrimitives_.Multiply(MemoryMarshal.Cast<Vector4, float>(source), scale, MemoryMarshal.Cast<Vector4, float>(destination));
    }

    /// <summary>
    /// Holds the source and target conversions for the current pixel conversion.
    /// </summary>
    internal readonly struct IccTransform
    {
        private readonly ConversionParams sourceParams;
        private readonly ConversionParams targetParams;
        private readonly bool adjustPerceptual;
        private readonly bool compensateBlack;
        private readonly Vector3 blackScale;
        private readonly Vector3 blackOffset;

        /// <summary>
        /// Initializes a new instance of the <see cref="IccTransform"/> struct.
        /// Uses the source profile's rendering intent for both transforms.
        /// </summary>
        /// <param name="source">The source ICC profile.</param>
        /// <param name="target">The target ICC profile.</param>
        /// <param name="useBlackPointCompensation">
        /// Whether to map the black point of the source to the black point of the target.
        /// The target must be a matrix profile, because the black point of a table-based target needs a different procedure.
        /// </param>
        public IccTransform(IccProfile source, IccProfile target, bool useBlackPointCompensation)
        {
            IccRenderingIntent renderingIntent = source.Header.RenderingIntent;
            this.sourceParams = new ConversionParams(source, toPcs: true, renderingIntent);
            this.targetParams = new ConversionParams(target, toPcs: false, renderingIntent);

            bool detectBlack = useBlackPointCompensation
                && renderingIntent != IccRenderingIntent.AbsoluteColorimetric
                && SupportsBlackPointCompensation(source) && SupportsBlackPointCompensation(target);

            if (detectBlack)
            {
                ColorConversionOptions pcsOptions = new()
                {
                    SourceWhitePoint = KnownIlluminants.D50Icc,
                    TargetWhitePoint = KnownIlluminants.D50Icc
                };

                // ISO 18619, 4.2.6: each XYZ scale is the target black-to-white range divided by the source range.
                // The offset keeps D50 white fixed. The transform keeps the two values for pixel conversion.
                // ISO 18619, 4.2.3 gives the source black point.
                // ISO 18619, 4.2.4: a target that is not LUT-based uses the same procedure.
                Vector3 sourceBlack = DetectBlackPoint(source, renderingIntent, pcsOptions, this.sourceParams);
                Vector3 targetBlack = DetectBlackPoint(target, renderingIntent, pcsOptions, null);
                Vector3 white = KnownIlluminants.D50Icc.ToVector3();
                Vector3 scale = (targetBlack - white) / (sourceBlack - white);
                Vector3 offset = -white * (targetBlack - sourceBlack) / (sourceBlack - white);

                // Little CMS 2.19 does not apply an adjustment that is almost the identity. This code does the same.
                // The measure is the sum of the scale differences from 1 and the offsets in the 1.15 fixed-point XYZ encoding.
                Vector3 difference = Vector3.Abs(scale - Vector3.One) + Vector3.Abs(offset / (1F + (32767F / 32768F)));
                if (difference.X + difference.Y + difference.Z >= .002F)
                {
                    this.compensateBlack = true;
                    this.blackScale = scale;
                    this.blackOffset = offset;
                }
            }

            // If both profiles need PCS adjustment, they both share the same unadjusted PCS space
            // cancelling out the need to make the adjustment
            // except if using TRC transforms, which always requires perceptual handling
            // TODO: this does not include adjustment for absolute intent, which would double existing complexity,
            // suggest throwing exception and addressing in future update
            bool anyProfileNeedsPerceptualAdjustment = this.sourceParams.HasNoPerceptualHandling || this.targetParams.HasNoPerceptualHandling;
            bool oneProfileHasV2PerceptualAdjustment = this.sourceParams.HasV2PerceptualHandling ^ this.targetParams.HasV2PerceptualHandling;

            // The black points replace the v2 perceptual adjustment, also when the two black points are equal.
            this.adjustPerceptual = !detectBlack && (anyProfileNeedsPerceptualAdjustment || oneProfileHasV2PerceptualAdjustment);
        }

        /// <summary>
        /// Converts samples through the source and target transforms.
        /// </summary>
        /// <typeparam name="TFrom">The source color type.</typeparam>
        /// <typeparam name="TTo">The target color type.</typeparam>
        /// <param name="source">The input samples.</param>
        /// <param name="destination">The destination for the converted samples.</param>
        /// <param name="allocator">The allocator for temporary storage.</param>
        public void Convert<TFrom, TTo>(ReadOnlySpan<TFrom> source, Span<TTo> destination, MemoryAllocator allocator)
            where TFrom : struct, IColorProfile<TFrom>
            where TTo : struct, IColorProfile<TTo>
        {
            ColorProfileConverter pcsConverter = new(new ColorConversionOptions
            {
                MemoryAllocator = allocator,
                SourceWhitePoint = KnownIlluminants.D50Icc,
                TargetWhitePoint = KnownIlluminants.D50Icc
            });

            using IMemoryOwner<Vector4> pcsBuffer = allocator.Allocate<Vector4>(source.Length);
            Span<Vector4> pcs = pcsBuffer.GetSpan();

            // Normalize the source, then convert to the PCS space.
            TFrom.ToScaledVector4(source, pcs);
            this.sourceParams.Converter.Calculate(pcs, pcs);

            if (this.compensateBlack || this.adjustPerceptual)
            {
                GetTargetPcsWithPerceptualAdjustment(
                    pcs, this.sourceParams, this.targetParams, pcsConverter, this.compensateBlack, this.blackScale, this.blackOffset);
            }
            else
            {
                GetTargetPcsWithoutAdjustment(pcs, this.sourceParams, this.targetParams, pcsConverter);
            }

            // Convert to the target space.
            this.targetParams.Converter.Calculate(pcs, pcs);
            TTo.FromScaledVector4(pcs, destination);
        }
    }

    private class ConversionParams
    {
        private readonly IccProfile profile;

        /// <summary>
        /// Initializes a new instance of the <see cref="ConversionParams"/> class.
        /// </summary>
        /// <param name="profile">The profile used by this transform.</param>
        /// <param name="toPcs">Whether this transform converts device values to the PCS.</param>
        /// <param name="renderingIntent">The rendering intent shared by both profiles.</param>
        internal ConversionParams(IccProfile profile, bool toPcs, IccRenderingIntent renderingIntent)
        {
            this.profile = profile;
            this.Intent = renderingIntent;
            this.Converter = toPcs ? new IccDataToPcsConverter(profile, renderingIntent) : new IccPcsToDataConverter(profile, renderingIntent);
        }

        internal IccConverterBase Converter { get; }

        internal IccProfileHeader Header => this.profile.Header;

        /// <summary>
        /// Gets the rendering intent selected for this profile connection.
        /// </summary>
        internal IccRenderingIntent Intent { get; }

        internal IccColorSpaceType PcsType => this.Header.ProfileConnectionSpace;

        internal IccVersion Version => this.Header.Version;

        internal bool HasV2PerceptualHandling => this.Intent == IccRenderingIntent.Perceptual && this.Version.Major == 2;

        internal bool HasNoPerceptualHandling => this.Intent == IccRenderingIntent.Perceptual && this.Converter.IsTrc;

        internal bool Is16BitLutEntry => this.Converter.Is16BitLutEntry;
    }
}
