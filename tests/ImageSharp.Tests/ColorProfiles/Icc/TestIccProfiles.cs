// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Collections.Concurrent;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using Wacton.Unicolour;
using Wacton.Unicolour.Icc;

namespace SixLabors.ImageSharp.Tests.ColorProfiles.Icc;

internal static class TestIccProfiles
{
    private static readonly ConcurrentDictionary<string, IccProfile> ProfileCache = new();
    private static readonly ConcurrentDictionary<string, Wacton.Unicolour.Configuration> UnicolourConfigurationCache = new();
    private static readonly ConcurrentDictionary<string, Wacton.Unicolour.Configuration> UnicolourV4ConfigurationCache = new();

    /// <summary>
    /// v2 CMYK -> LAB, output, lut16
    /// </summary>
    public const string Fogra39 = "Coated_Fogra39L_VIGC_300.icc";

    /// <summary>
    /// v2 CMYK -> LAB, output, lut16
    /// </summary>
    public const string Swop2006 = "SWOP2006_Coated5v2.icc";

    /// <summary>
    /// v2 CMYK -> LAB, output, lut8 (A2B tags)
    /// </summary>
    public const string JapanColor2011 = "JapanColor2011Coated.icc";

    /// <summary>
    /// v2 CMYK -> LAB, output, lut8 (B2A tags)
    /// </summary>
    public const string JapanColor2003 = "JapanColor2003WebCoated.icc";

    /// <summary>
    /// v4 CMYK -> LAB, output, lutAToB: B-CLUT-A
    /// </summary>
    public const string Cgats21 = "CGATS21_CRPC7.icc";

    /// <summary>
    /// v4 RGB -> XYZ, colorspace, lutAToB: B-Matrix-M [only intent 0]
    /// </summary>
    public const string RommRgb = "ISO22028-2_ROMM-RGB.icc";

    /// <summary>
    /// v4 RGB -> LAB, colorspace, lutAToB: B-Matrix-M-CLUT-A [only intent 0 & 1]
    /// </summary>
    public const string StandardRgbV4 = "sRGB_v4_ICC_preference.icc";

    /// <summary>
    /// v2 CMYK -> LAB, output
    /// </summary>
    public const string Issue129 = "issue-129.icc";

    /// <summary>
    /// v2 RGB -> XYZ, display, TRCs
    /// </summary>
    public const string StandardRgbV2 = "sRGB2014.icc";

    /// <summary>
    /// Adobe Dot Gain 20%: v2 GRAY printer profile with a sampled kTRC curve.
    /// </summary>
    public const string DotGain20 = "DotGain20.icc";

    public static IccProfile GetProfile(string file)
        => ProfileCache.GetOrAdd(file, f => new IccProfile(File.ReadAllBytes(GetFullPath(f))));

    public static Wacton.Unicolour.Configuration GetUnicolourConfiguration(string file)
        => UnicolourConfigurationCache.GetOrAdd(
            file,
            f => new Wacton.Unicolour.Configuration(null, null, null, null, null, new IccConfiguration(GetFullPath(f), Intent.Unspecified, f)));

    /// <summary>
    /// Gets the Unicolour configuration for a copy of the profile whose header states major version 4.
    /// </summary>
    /// <remarks>
    /// Unicolour reads the profile from a file when it creates the configuration. Each call of the cache factory writes its own
    /// temporary file. The factory can run more than one time for a profile when tests run in parallel, so the calls do not share a file.
    /// The cache keeps one configuration for each profile.
    /// </remarks>
    /// <param name="file">The profile filename.</param>
    /// <returns>The cached configuration of the version 4 copy.</returns>
    public static Wacton.Unicolour.Configuration GetUnicolourConfigurationAsV4(string file)
        => UnicolourV4ConfigurationCache.GetOrAdd(
            file,
            f =>
            {
                byte[] bytes = File.ReadAllBytes(GetFullPath(f));

                // Byte 8 of the profile header is the major version.
                bytes[8] = 4;
                string path = Path.Combine(Path.GetTempPath(), $"{Path.GetFileNameWithoutExtension(f)}_{Guid.NewGuid():N}.icc");
                File.WriteAllBytes(path, bytes);

                try
                {
                    return new Wacton.Unicolour.Configuration(null, null, null, null, null, new IccConfiguration(path, Intent.Unspecified, f));
                }
                finally
                {
                    File.Delete(path);
                }
            });

    /// <summary>
    /// Gets the absolute path of an existing ICC test fixture.
    /// </summary>
    /// <param name="file">The profile filename or an absolute fixture path.</param>
    /// <returns>The absolute fixture path.</returns>
    public static string GetFullPath(string file)
        => Path.GetFullPath(Path.Combine(".", "TestDataIcc", "Profiles", file));
}
