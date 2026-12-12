// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.
#nullable disable

using SixLabors.ImageSharp.Metadata.Profiles.Icc;

namespace SixLabors.ImageSharp.ColorProfiles.Conversion.Icc;

/// <summary>
/// Color converter for ICC profiles
/// </summary>
internal abstract partial class IccConverterBase
{
    /// <summary>
    /// Checks for RGB matrix and curve tags or a grayscale curve tag.
    /// </summary>
    /// <param name="profile">The profile to check.</param>
    /// <returns>Whether the profile has the tags, regardless of the selected transform.</returns>
    public static bool IsMatrixShaper(IccProfile profile)
        => profile.Header.DataColorSpace switch
        {
            IccColorSpaceType.Rgb => CheckMethodTrc(profile) == ConversionMethod.ColorTrc,
            IccColorSpaceType.Gray => HasTag(profile, IccProfileTag.GrayTrc),
            _ => false
        };

    /// <summary>
    /// Checks if the profile can supply a black point for the selected intent.
    /// </summary>
    /// <param name="profile">The device profile.</param>
    /// <param name="renderingIntent">The selected rendering intent.</param>
    /// <returns>Whether the profile has a device-to-PCS table for the intent or has matrix and curve tags.</returns>
    public static bool SupportsBlackPointIntent(IccProfile profile, IccRenderingIntent renderingIntent)
    {
        // ICC.1 gives one table tag for each intent. Absolute colorimetric intent uses the relative colorimetric table.
        bool hasTable = renderingIntent switch
        {
            IccRenderingIntent.Perceptual => HasTag(profile, IccProfileTag.AToB0),
            IccRenderingIntent.MediaRelativeColorimetric or IccRenderingIntent.AbsoluteColorimetric => HasTag(profile, IccProfileTag.AToB1),
            IccRenderingIntent.Saturation => HasTag(profile, IccProfileTag.AToB2),
            _ => false
        };

        return hasTable || IsMatrixShaper(profile);
    }

    /// <summary>
    /// Checks if this converter can build the transform that the profile selects for an intent and a direction.
    /// </summary>
    /// <param name="profile">The device profile.</param>
    /// <param name="toPcs">Whether the transform converts device values to the PCS.</param>
    /// <param name="renderingIntent">The requested rendering intent.</param>
    /// <returns>Whether the selected transform is a matrix and curve transform, a gray curve transform, or a table of a supported type.</returns>
    public static bool SupportsConversion(IccProfile profile, bool toPcs, IccRenderingIntent renderingIntent)
    {
        // The selection of a table method looks at the tags of the two directions. The transform needs the tag of its direction.
        IccProfileTag tag;
        switch (GetConversionMethod(profile, renderingIntent))
        {
            case ConversionMethod.ColorTrc:
                // The matrix columns must be XYZ values. Each curve must be a curve or a parametric curve.
                return GetTag(profile, IccProfileTag.RedMatrixColumn) is IccXyzTagDataEntry
                    && GetTag(profile, IccProfileTag.GreenMatrixColumn) is IccXyzTagDataEntry
                    && GetTag(profile, IccProfileTag.BlueMatrixColumn) is IccXyzTagDataEntry
                    && GetTag(profile, IccProfileTag.RedTrc) is IccCurveTagDataEntry or IccParametricCurveTagDataEntry
                    && GetTag(profile, IccProfileTag.GreenTrc) is IccCurveTagDataEntry or IccParametricCurveTagDataEntry
                    && GetTag(profile, IccProfileTag.BlueTrc) is IccCurveTagDataEntry or IccParametricCurveTagDataEntry;
            case ConversionMethod.GrayTrc:
                return GetTag(profile, IccProfileTag.GrayTrc) is IccCurveTagDataEntry or IccParametricCurveTagDataEntry;
            case ConversionMethod.A0:
                tag = toPcs ? IccProfileTag.AToB0 : IccProfileTag.BToA0;
                break;
            case ConversionMethod.A1:
                tag = toPcs ? IccProfileTag.AToB1 : IccProfileTag.BToA1;
                break;
            case ConversionMethod.A2:
                tag = toPcs ? IccProfileTag.AToB2 : IccProfileTag.BToA2;
                break;
            default:
                // Multi process element tables are not supported.
                return false;
        }

        // The file gives the curve length of a lut16Type table and the grid size of each table.
        // Interpolation needs two or more entries in a curve and two or more points on each grid axis.
        IccClut clut;
        switch (GetTag(profile, tag))
        {
            case IccLut16TagDataEntry lut16:
                if (!Array.TrueForAll(lut16.InputValues, static x => x.Values.Length >= 2)
                    || !Array.TrueForAll(lut16.OutputValues, static x => x.Values.Length >= 2))
                {
                    return false;
                }

                clut = lut16.ClutValues;
                break;
            case IccLut8TagDataEntry lut8:
                clut = lut8.ClutValues;
                break;
            case IccLutAToBTagDataEntry lutAToB:
                clut = lutAToB.ClutValues;
                break;
            case IccLutBToATagDataEntry lutBToA:
                clut = lutBToA.ClutValues;
                break;
            default:
                return false;
        }

        // The two newer table types can have no grid.
        return clut is null || Array.TrueForAll(clut.GridPointCount, static x => x >= 2);
    }

    private static ConversionMethod GetConversionMethod(IccProfile profile, IccRenderingIntent renderingIntent) => profile.Header.Class switch
    {
        IccProfileClass.InputDevice or
        IccProfileClass.DisplayDevice or
        IccProfileClass.OutputDevice or
        IccProfileClass.ColorSpace => CheckMethod1(profile, renderingIntent),
        IccProfileClass.DeviceLink or IccProfileClass.Abstract => CheckMethod2(profile),
        _ => ConversionMethod.Invalid,
    };

    private static ConversionMethod CheckMethod1(IccProfile profile, IccRenderingIntent renderingIntent)
    {
        ConversionMethod method = CheckMethodD(profile, renderingIntent);
        if (method != ConversionMethod.Invalid)
        {
            return method;
        }

        method = CheckMethodA(profile, renderingIntent);
        if (method != ConversionMethod.Invalid)
        {
            return method;
        }

        method = CheckMethodA0(profile);
        if (method != ConversionMethod.Invalid)
        {
            return method;
        }

        method = CheckMethodTrc(profile);
        if (method != ConversionMethod.Invalid)
        {
            return method;
        }

        return ConversionMethod.Invalid;
    }

    private static ConversionMethod CheckMethodD(IccProfile profile, IccRenderingIntent renderingIntent)
    {
        if ((HasTag(profile, IccProfileTag.DToB0) || HasTag(profile, IccProfileTag.BToD0))
            && renderingIntent == IccRenderingIntent.Perceptual)
        {
            return ConversionMethod.D0;
        }

        if ((HasTag(profile, IccProfileTag.DToB1) || HasTag(profile, IccProfileTag.BToD1))
            && renderingIntent == IccRenderingIntent.MediaRelativeColorimetric)
        {
            return ConversionMethod.D1;
        }

        if ((HasTag(profile, IccProfileTag.DToB2) || HasTag(profile, IccProfileTag.BToD2))
            && renderingIntent == IccRenderingIntent.Saturation)
        {
            return ConversionMethod.D2;
        }

        if ((HasTag(profile, IccProfileTag.DToB3) || HasTag(profile, IccProfileTag.BToD3))
            && renderingIntent == IccRenderingIntent.AbsoluteColorimetric)
        {
            return ConversionMethod.D3;
        }

        return ConversionMethod.Invalid;
    }

    private static ConversionMethod CheckMethodA(IccProfile profile, IccRenderingIntent renderingIntent)
    {
        if ((HasTag(profile, IccProfileTag.AToB0) || HasTag(profile, IccProfileTag.BToA0))
            && renderingIntent == IccRenderingIntent.Perceptual)
        {
            return ConversionMethod.A0;
        }

        if ((HasTag(profile, IccProfileTag.AToB1) || HasTag(profile, IccProfileTag.BToA1))
            && renderingIntent == IccRenderingIntent.MediaRelativeColorimetric)
        {
            return ConversionMethod.A1;
        }

        if ((HasTag(profile, IccProfileTag.AToB2) || HasTag(profile, IccProfileTag.BToA2))
            && renderingIntent == IccRenderingIntent.Saturation)
        {
            return ConversionMethod.A2;
        }

        return ConversionMethod.Invalid;
    }

    private static ConversionMethod CheckMethodA0(IccProfile profile)
    {
        bool valid = HasTag(profile, IccProfileTag.AToB0) || HasTag(profile, IccProfileTag.BToA0);
        return valid ? ConversionMethod.A0 : ConversionMethod.Invalid;
    }

    private static ConversionMethod CheckMethodTrc(IccProfile profile)
    {
        if (HasTag(profile, IccProfileTag.RedMatrixColumn)
            && HasTag(profile, IccProfileTag.GreenMatrixColumn)
            && HasTag(profile, IccProfileTag.BlueMatrixColumn)
            && HasTag(profile, IccProfileTag.RedTrc)
            && HasTag(profile, IccProfileTag.GreenTrc)
            && HasTag(profile, IccProfileTag.BlueTrc))
        {
            return ConversionMethod.ColorTrc;
        }

        if (HasTag(profile, IccProfileTag.GrayTrc))
        {
            return ConversionMethod.GrayTrc;
        }

        return ConversionMethod.Invalid;
    }

    private static ConversionMethod CheckMethod2(IccProfile profile)
    {
        if (HasTag(profile, IccProfileTag.DToB0) || HasTag(profile, IccProfileTag.BToD0))
        {
            return ConversionMethod.D0;
        }

        if (HasTag(profile, IccProfileTag.AToB0) || HasTag(profile, IccProfileTag.AToB0))
        {
            return ConversionMethod.A0;
        }

        return ConversionMethod.Invalid;
    }

    private static bool HasTag(IccProfile profile, IccProfileTag tag)
        => profile.Entries.Any(t => t.TagSignature == tag);

    private static IccTagDataEntry GetTag(IccProfile profile, IccProfileTag tag)
        => Array.Find(profile.Entries, t => t.TagSignature == tag);

    private static T GetTag<T>(IccProfile profile, IccProfileTag tag)
        where T : IccTagDataEntry
        => profile.Entries.OfType<T>().FirstOrDefault(t => t.TagSignature == tag);
}
