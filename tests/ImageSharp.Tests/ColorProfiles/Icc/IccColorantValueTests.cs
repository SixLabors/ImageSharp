// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.ColorProfiles.Icc;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;

namespace SixLabors.ImageSharp.Tests.ColorProfiles.Icc;

/// <summary>
/// Tests that a matrix/TRC profile with a colorant tag without values is rejected as an invalid
/// profile instead of crashing with an out-of-range read of the empty value array.
/// </summary>
/// <remarks>
/// An XYZType tag of 8 to 19 bytes reads zero XYZ values, so the tag entry carries an empty array.
/// </remarks>
public class IccColorantValueTests
{
    [Theory]
    [InlineData(IccProfileTag.RedMatrixColumn)]
    [InlineData(IccProfileTag.GreenMatrixColumn)]
    [InlineData(IccProfileTag.BlueMatrixColumn)]
    public void Transform_WithColorantTagWithoutValue_ThrowsInvalidIccProfileException(IccProfileTag emptyColorantTag)
    {
        IccProfile profile = CreateMatrixTrcProfile(emptyColorantTag);
        ColorProfileConverter converter = new(new ColorConversionOptions
        {
            SourceIccProfile = profile,
            TargetIccProfile = CompactSrgbV4Profile.Profile
        });

        Assert.Throws<InvalidIccProfileException>(() => converter.GetIccTransform());
    }

    [Theory]
    [InlineData(IccProfileTag.RedMatrixColumn)]
    [InlineData(IccProfileTag.GreenMatrixColumn)]
    [InlineData(IccProfileTag.BlueMatrixColumn)]
    public void CreateForDecoding_WithColorantTagWithoutValue_IgnoresProfile(IccProfileTag emptyColorantTag)
    {
        IccProfile profile = CreateMatrixTrcProfile(emptyColorantTag);
        profile.WasRecovered = true;

        // A decoder ignores a profile it cannot use and keeps decoding the stored samples.
        Assert.Null(ColorProfileConverter.CreateForDecoding(profile, MemoryAllocator.Default, false));
    }

    /// <summary>
    /// Creates an RGB matrix/TRC profile where one colorant tag has no XYZ values.
    /// </summary>
    /// <param name="emptyColorantTag">The colorant tag whose value array is empty.</param>
    /// <returns>The profile.</returns>
    private static IccProfile CreateMatrixTrcProfile(IccProfileTag emptyColorantTag)
    {
        IccProfileHeader header = new()
        {
            Class = IccProfileClass.DisplayDevice,
            DataColorSpace = IccColorSpaceType.Rgb,
            ProfileConnectionSpace = IccColorSpaceType.CieXyz,
            RenderingIntent = IccRenderingIntent.MediaRelativeColorimetric,
            Version = new IccVersion(4, 3, 0),
        };

        IccTagDataEntry[] entries =
        [
            CreateColorant(IccProfileTag.RedMatrixColumn, emptyColorantTag, new Vector3(0.4360747F, 0.2225045F, 0.0139322F)),
            CreateColorant(IccProfileTag.GreenMatrixColumn, emptyColorantTag, new Vector3(0.3850649F, 0.7168786F, 0.0971045F)),
            CreateColorant(IccProfileTag.BlueMatrixColumn, emptyColorantTag, new Vector3(0.1430804F, 0.0606169F, 0.7141733F)),

            // An empty ICC curve is the standard identity transfer function.
            new IccCurveTagDataEntry([], IccProfileTag.RedTrc),
            new IccCurveTagDataEntry([], IccProfileTag.GreenTrc),
            new IccCurveTagDataEntry([], IccProfileTag.BlueTrc),
        ];

        return new IccProfile(header, entries);
    }

    private static IccXyzTagDataEntry CreateColorant(IccProfileTag tag, IccProfileTag emptyColorantTag, Vector3 colorant)
        => tag == emptyColorantTag
            ? new IccXyzTagDataEntry([], tag)
            : new IccXyzTagDataEntry([colorant], tag);
}
