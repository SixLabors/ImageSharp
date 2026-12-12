// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.ColorProfiles.Icc;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using Wacton.Unicolour;
using Wacton.Unicolour.Icc;
using Xunit.Abstractions;
using Rgb = SixLabors.ImageSharp.ColorProfiles.Rgb;

namespace SixLabors.ImageSharp.Tests.ColorProfiles.Icc;

public class ColorProfileConverterTests(ITestOutputHelper testOutputHelper)
{
    // for 3-channel spaces, 4th item is ignored
    private static readonly List<float[]> Inputs =
    [
        [0, 0, 0, 0],
        [1, 0, 0, 0],
        [0, 1, 0, 0],
        [0, 0, 1, 0],
        [0, 0, 0, 1],
        [1, 1, 1, 1],
        [0.5f, 0.5f, 0.5f, 0.5f],
        [0.199678659f, 0.67982769f, 0.805381715f, 0.982666492f], // requires clipping before source is PCS adjusted for Fogra39 -> sRGBv2
        [0.776568174f, 0.961630166f, 0.31032759f, 0.895294666f], // requires clipping after target is PCS adjusted for Fogra39 -> sRGBv2
        [GetNormalizedRandomValue(), GetNormalizedRandomValue(), GetNormalizedRandomValue(), GetNormalizedRandomValue()]
    ];

    [Theory]
    [InlineData(TestIccProfiles.Fogra39, TestIccProfiles.Fogra39)] // CMYK -> LAB -> CMYK (commonly used v2 profiles)
    [InlineData(TestIccProfiles.Fogra39, TestIccProfiles.Swop2006)] // CMYK -> LAB -> CMYK (commonly used v2 profiles)
    [InlineData(TestIccProfiles.Swop2006, TestIccProfiles.Fogra39)] // CMYK -> LAB -> CMYK (commonly used v2 profiles)
    [InlineData(TestIccProfiles.Swop2006, TestIccProfiles.Swop2006)] // CMYK -> LAB -> CMYK (commonly used v2 profiles)
    [InlineData(TestIccProfiles.Fogra39, TestIccProfiles.JapanColor2003)] // CMYK -> LAB -> CMYK (different bit depth v2 LUTs, 8-bit vs 16-bit)
    [InlineData(TestIccProfiles.JapanColor2011, TestIccProfiles.Fogra39)] // CMYK -> LAB -> CMYK (different LUT versions, v2 vs v4)
    [InlineData(TestIccProfiles.Fogra39, TestIccProfiles.Cgats21)] // CMYK -> LAB -> RGB (different LUT versions, v2 vs v4)
    [InlineData(TestIccProfiles.Fogra39, TestIccProfiles.StandardRgbV4)] // RGB -> LAB -> CMYK (different LUT versions, v4 vs v2)
    [InlineData(TestIccProfiles.StandardRgbV4, TestIccProfiles.Fogra39)] // RGB -> LAB -> XYZ -> RGB (different LUT elements, B-Matrix-M-CLUT-A vs B-Matrix-M)
    [InlineData(TestIccProfiles.StandardRgbV4, TestIccProfiles.RommRgb)] // RGB -> XYZ -> LAB -> RGB (different LUT elements, B-Matrix-M vs B-Matrix-M-CLUT-A)
    [InlineData(TestIccProfiles.RommRgb, TestIccProfiles.StandardRgbV4)] // CMYK -> LAB -> CMYK (different bit depth v2 LUTs, 16-bit vs 8-bit)
    [InlineData(TestIccProfiles.Fogra39, TestIccProfiles.StandardRgbV2, 0.0005)] // CMYK -> LAB -> XYZ -> RGB (different LUT tags, A2B vs TRC) --- tolerance slightly higher due to difference in inverse curve implementation
    [InlineData(TestIccProfiles.StandardRgbV2, TestIccProfiles.Fogra39)] // RGB -> XYZ -> LAB -> CMYK (different LUT tags, TRC vs A2B)
    public void CanConvertIccProfiles(string sourceProfile, string targetProfile, double tolerance = 0.000005)
    {
        List<Vector4> actual = Inputs.ConvertAll(input => GetActualTargetValues(input, sourceProfile, targetProfile));
        AssertConversion(sourceProfile, targetProfile, actual, tolerance, testOutputHelper);
    }

    [Theory]
    [InlineData(TestIccProfiles.Fogra39, TestIccProfiles.Fogra39)] // CMYK -> LAB -> CMYK (commonly used v2 profiles)
    [InlineData(TestIccProfiles.Fogra39, TestIccProfiles.Swop2006)] // CMYK -> LAB -> CMYK (commonly used v2 profiles)
    [InlineData(TestIccProfiles.Swop2006, TestIccProfiles.Fogra39)] // CMYK -> LAB -> CMYK (commonly used v2 profiles)
    [InlineData(TestIccProfiles.Swop2006, TestIccProfiles.Swop2006)] // CMYK -> LAB -> CMYK (commonly used v2 profiles)
    [InlineData(TestIccProfiles.Fogra39, TestIccProfiles.JapanColor2003)] // CMYK -> LAB -> CMYK (different bit depth v2 LUTs, 8-bit vs 16-bit)
    [InlineData(TestIccProfiles.JapanColor2011, TestIccProfiles.Fogra39)] // CMYK -> LAB -> CMYK (different LUT versions, v2 vs v4)
    [InlineData(TestIccProfiles.Fogra39, TestIccProfiles.Cgats21)] // CMYK -> LAB -> RGB (different LUT versions, v2 vs v4)
    [InlineData(TestIccProfiles.Fogra39, TestIccProfiles.StandardRgbV4)] // RGB -> LAB -> CMYK (different LUT versions, v4 vs v2)
    [InlineData(TestIccProfiles.StandardRgbV4, TestIccProfiles.Fogra39)] // RGB -> LAB -> XYZ -> RGB (different LUT elements, B-Matrix-M-CLUT-A vs B-Matrix-M)
    [InlineData(TestIccProfiles.StandardRgbV4, TestIccProfiles.RommRgb)] // RGB -> XYZ -> LAB -> RGB (different LUT elements, B-Matrix-M vs B-Matrix-M-CLUT-A)
    [InlineData(TestIccProfiles.RommRgb, TestIccProfiles.StandardRgbV4)] // CMYK -> LAB -> CMYK (different bit depth v2 LUTs, 16-bit vs 8-bit)
    [InlineData(TestIccProfiles.Fogra39, TestIccProfiles.StandardRgbV2, 0.0005)] // CMYK -> LAB -> XYZ -> RGB (different LUT tags, A2B vs TRC) --- tolerance slightly higher due to difference in inverse curve implementation
    [InlineData(TestIccProfiles.StandardRgbV2, TestIccProfiles.Fogra39)] // RGB -> XYZ -> LAB -> CMYK (different LUT tags, TRC vs A2B)
    [InlineData(TestIccProfiles.Issue129, TestIccProfiles.StandardRgbV4)] // CMYK -> LAB -> -> XYZ -> RGB
    public void CanBulkConvertIccProfiles(string sourceProfile, string targetProfile, double tolerance = 0.000005)
    {
        List<Vector4> actual = GetBulkActualTargetValues(Inputs, sourceProfile, targetProfile);
        AssertConversion(sourceProfile, targetProfile, actual, tolerance, testOutputHelper);
    }

    /// <summary>
    /// Verifies that a table that only black point detection uses does not stop the conversion if its data is invalid.
    /// </summary>
    [Fact]
    public void DecodingTransform_InvalidDetectionTable_ConvertsWithoutCompensation()
    {
        // An ICC file can give a lut16Type table with curves of one entry. The table transform needs two or more entries.
        // This profile has valid tables for the color conversion. Only the table for black point detection is invalid.
        IccProfile profile = TestIccProfiles.GetProfile(TestIccProfiles.Swop2006).DeepClone();
        profile.Header.RenderingIntent = IccRenderingIntent.MediaRelativeColorimetric;

        IccTagDataEntry[] entries = profile.Entries;
        int index = Array.FindIndex(entries, x => x.TagSignature == IccProfileTag.BToA0);
        IccLut16TagDataEntry table = (IccLut16TagDataEntry)entries[index];
        IccLut[] inputValues = [new IccLut(new float[1]), new IccLut(new float[1]), new IccLut(new float[1])];
        entries[index] = new IccLut16TagDataEntry(inputValues, table.ClutValues, table.OutputValues, IccProfileTag.BToA0);

        ColorProfileConverterExtensionsIcc.IccTransform transform = new(profile, CompactSrgbV4Profile.Profile, true);
        Cmyk[] source = [new Cmyk(0F, 0F, 0F, 1F)];
        Rgb[] actual = new Rgb[1];
        transform.Convert<Cmyk, Rgb>(source, actual, Configuration.Default.MemoryAllocator);

        // The profile supplies no black point, so the result is the LittleCMS 2.19 value without compensation.
        Assert.Equal(new Vector4(.2158472985F, .2075308859F, .2109746188F, 1F), actual[0].ToScaledVector4(), new ApproximateFloatComparer(5E-4F));
    }

    /// <summary>
    /// Verifies the decoding transform of two CMYK print profiles with and without black point compensation.
    /// </summary>
    /// <param name="compensateBlack">Whether to use black point compensation.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DecodingTransform_BlackPointCompensation_MatchesLittleCms(bool compensateBlack)
    {
        // The transicc tool of LittleCMS 2.19 gave the expected RGB values, with relative colorimetric intent and precalculation off.
        // Use the existing 5e-4 bound for ICC output-curve approximation.
        ApproximateFloatComparer comparer = new(5E-4F);

        // An ICC v2 output profile. The ink inputs were (0, 0, 0, 100) and (0, 50, 100, 0) percent.
        AssertTransform(
            TestIccProfiles.Swop2006,
            [new Cmyk(0F, 0F, 0F, 1F), new Cmyk(0F, .5F, 1F, 0F)],
            compensateBlack
                ? [new Vector4(.1623211801F, .1506255865F, .1555172056F, 1F), new Vector4(.9735323191F, .5876750350F, .1470931470F, 1F)]
                : [new Vector4(.2158472985F, .2075308859F, .2109746188F, 1F), new Vector4(.9739651084F, .5974054337F, .2050751001F, 1F)]);

        // An ICC v4 output profile. The ink inputs were (0, 0, 0, 100) and (60, 40, 40, 100) percent.
        AssertTransform(
            TestIccProfiles.Cgats21,
            [new Cmyk(0F, 0F, 0F, 1F), new Cmyk(.6F, .4F, .4F, 1F)],
            compensateBlack
                ? [new Vector4(.116963F, .116804F, .108888F, 1F), new Vector4(.026576F, .052471F, .047796F, 1F)]
                : [new Vector4(.146508F, .146382F, .140150F, 1F), new Vector4(.086668F, .100939F, .098230F, 1F)]);

        // Converts the samples from the profile to sRGB and compares them with the expected values.
        void AssertTransform(string name, Cmyk[] samples, Vector4[] expected)
        {
            IccProfile profile = TestIccProfiles.GetProfile(name).DeepClone();
            profile.Header.RenderingIntent = IccRenderingIntent.MediaRelativeColorimetric;

            ColorProfileConverterExtensionsIcc.IccTransform transform = new(profile, CompactSrgbV4Profile.Profile, compensateBlack);
            Rgb[] actual = new Rgb[samples.Length];
            transform.Convert<Cmyk, Rgb>(samples, actual, Configuration.Default.MemoryAllocator);

            for (int i = 0; i < actual.Length; i++)
            {
                Assert.Equal(expected[i], actual[i].ToScaledVector4(), comparer);
            }
        }
    }

    /// <summary>
    /// Verifies that both transforms use the source rendering intent when the profile headers disagree.
    /// </summary>
    /// <param name="targetFile">The destination profile, using either curves or a LUT.</param>
    /// <param name="tolerance">The normalized tolerance for differences in reference interpolation.</param>
    [Theory]
    [InlineData(TestIccProfiles.StandardRgbV2, 0.0005)]
    [InlineData(TestIccProfiles.StandardRgbV4, 1D / ushort.MaxValue)] // One 16-bit LUT code value for float versus double interpolation.
    public void Convert_UsesSourceRenderingIntentForBothProfiles(string targetFile, double tolerance)
    {
        IccProfile sourceProfile = TestIccProfiles.GetProfile(TestIccProfiles.Fogra39).DeepClone();
        sourceProfile.Header.RenderingIntent = IccRenderingIntent.MediaRelativeColorimetric;
        IccProfile targetProfile = TestIccProfiles.GetProfile(targetFile);
        ColorProfileConverter converter = new(new ColorConversionOptions
        {
            SourceIccProfile = sourceProfile,
            TargetIccProfile = targetProfile
        });

        // Explicitly select the same intent in the independent reference converter. Its unspecified
        // intent uses each profile's header, which would reproduce the conflicting-intent defect.
        Wacton.Unicolour.Configuration sourceConfig = new(iccConfig: new IccConfiguration(
            Path.Combine("TestDataIcc", "Profiles", TestIccProfiles.Fogra39), Intent.RelativeColorimetric));

        Wacton.Unicolour.Configuration targetConfig = new(iccConfig: new IccConfiguration(
            Path.Combine("TestDataIcc", "Profiles", targetFile), Intent.RelativeColorimetric));

        Cmyk[] inputs =
        [
            new(0, 0, 0, 0), new(0, 0, 0, 1),
            new(0, 1, 1, 0), new(1, 0, 1, 0), new(1, 1, 0, 0), new(0, 0, 1, 0),
            new(0.25F, 0.5F, 0.75F, 0.125F)
        ];

        Rgb[] bulk = new Rgb[inputs.Length];
        converter.Convert<Cmyk, Rgb>(inputs, bulk);

        for (int i = 0; i < inputs.Length; i++)
        {
            Cmyk input = inputs[i];
            Unicolour reference = new(sourceConfig, new Channels(input.C, input.M, input.Y, input.K));
            Unicolour expected = reference.ConvertToConfiguration(targetConfig);
            Assert.Null(expected.Icc.Error);
            Vector4 scalar = converter.Convert<Cmyk, Rgb>(input).ToScaledVector4();
            Vector4 span = bulk[i].ToScaledVector4();

            for (int channel = 0; channel < 3; channel++)
            {
                Assert.Equal(expected.Icc.Values[channel], scalar[channel], tolerance);
                Assert.Equal(expected.Icc.Values[channel], span[channel], tolerance);
            }
        }

        // Conversion must not rewrite a profile that may be shared with other callers.
        Assert.Equal(IccRenderingIntent.Perceptual, targetProfile.Header.RenderingIntent);
    }

    private static void AssertConversion(string sourceProfile, string targetProfile, List<Vector4> actual, double tolerance, ITestOutputHelper testOutputHelper)
    {
        List<double[]> expected = Inputs.ConvertAll(input => GetExpectedTargetValues(sourceProfile, targetProfile, input, testOutputHelper));
        Assert.Equal(expected.Count, actual.Count);

        for (int i = 0; i < expected.Count; i++)
        {
            Log(testOutputHelper, Inputs[i], expected[i], actual[i]);
            for (int j = 0; j < expected[i].Length; j++)
            {
                Assert.Equal(expected[i][j], actual[i][j], tolerance);
            }
        }
    }

    private static double[] GetExpectedTargetValues(string sourceProfile, string targetProfile, float[] input, ITestOutputHelper testOutputHelper)
    {
        Wacton.Unicolour.Configuration sourceConfig = TestIccProfiles.GetUnicolourConfiguration(sourceProfile);
        Wacton.Unicolour.Configuration targetConfig = TestIccProfiles.GetUnicolourConfiguration(targetProfile);

        if (sourceConfig.Icc.Error != null || targetConfig.Icc.Error != null)
        {
            Assert.Fail("Unicolour does not support the ICC profile - test values will need to be calculated manually");
        }

        /* This is a hack to trick Unicolour to work in the same way as ImageSharp.
         * ImageSharp bypasses PCS adjustment for v2 perceptual intent if source and target both need it
         * as they both share the same understanding of what the PCS is (see ColorProfileConverterExtensionsIcc.GetTargetPcsWithPerceptualAdjustment)
         * Unicolour does not support a direct profile-to-profile conversion so will always perform PCS adjustment for v2 perceptual intent.
         * However, PCS adjustment clips negative XYZ values, causing those particular values in Unicolour and ImageSharp to diverge.
         * It's unclear to me if there's a fundamental correct answer here.
         *
         * There are two obvious ways to keep Unicolour and ImageSharp values aligned:
         * 1. Make ImageSharp always perform PCS adjustment, clipping negative XYZ values during the process - but creates a lot more calculations
         * 2. Make Unicolour stop performing PCS adjustment, allowing negative XYZ values during conversion
         *
         * Option 2 is implemented by modifying the profiles so they claim to be v4 profiles
         * since v4 perceptual profiles do not apply PCS adjustment.
         */
        bool isSourcePerceptualV2 = sourceConfig.Icc.Intent == Intent.Perceptual && sourceConfig.Icc.Profile!.Header.ProfileVersion.Major == 2;
        bool isTargetPerceptualV2 = targetConfig.Icc.Intent == Intent.Perceptual && targetConfig.Icc.Profile!.Header.ProfileVersion.Major == 2;
        if (isSourcePerceptualV2 && isTargetPerceptualV2)
        {
            sourceConfig = GetUnicolourConfigAsV4Header(sourceConfig);
            targetConfig = GetUnicolourConfigAsV4Header(targetConfig);
        }

        Channels channels = new([.. input.Select(value => (double)value)]);
        Unicolour source = new(sourceConfig, channels);
        Unicolour target = source.ConvertToConfiguration(targetConfig);
        if (target.Icc.Error != null)
        {
            testOutputHelper.WriteLine($"Error during Unicolour ICC conversion of supported profile: {target.Icc.Error}");
        }

        return target.Icc.Values;
    }

    private static Wacton.Unicolour.Configuration GetUnicolourConfigAsV4Header(Wacton.Unicolour.Configuration config)
    {
        string profilePath = config.Icc.Profile!.FileInfo.FullName;
        string modifiedFilename = $"{Path.GetFileNameWithoutExtension(profilePath)}_modified.icc";
        string modifiedProfile = Path.Combine(Path.GetDirectoryName(profilePath)!, modifiedFilename);

        Wacton.Unicolour.Configuration modifiedConfig;
        if (!TestIccProfiles.HasUnicolourConfiguration(modifiedProfile))
        {
            byte[] bytes = File.ReadAllBytes(profilePath);
            bytes[8] = 4; // byte 8 of profile is major version
            File.WriteAllBytes(modifiedProfile, bytes);
            modifiedConfig = TestIccProfiles.GetUnicolourConfiguration(modifiedProfile);
            File.Delete(modifiedProfile);
        }
        else
        {
            modifiedConfig = TestIccProfiles.GetUnicolourConfiguration(modifiedProfile);
        }

        return modifiedConfig;
    }

    private static Vector4 GetActualTargetValues(float[] input, string sourceProfile, string targetProfile)
    {
        ColorProfileConverter converter = new(new ColorConversionOptions
        {
            SourceIccProfile = TestIccProfiles.GetProfile(sourceProfile),
            TargetIccProfile = TestIccProfiles.GetProfile(targetProfile)
        });

        IccColorSpaceType sourceDataSpace = converter.Options.SourceIccProfile!.Header.DataColorSpace;
        IccColorSpaceType targetDataSpace = converter.Options.TargetIccProfile!.Header.DataColorSpace;
        return sourceDataSpace switch
        {
            IccColorSpaceType.Cmyk when targetDataSpace == IccColorSpaceType.Cmyk
                => converter.Convert<Cmyk, Cmyk>(new Cmyk(new Vector4(input))).ToScaledVector4(),
            IccColorSpaceType.Cmyk when targetDataSpace == IccColorSpaceType.Rgb
                => converter.Convert<Cmyk, Rgb>(new Cmyk(new Vector4(input))).ToScaledVector4(),
            IccColorSpaceType.Rgb when targetDataSpace == IccColorSpaceType.Cmyk
                => converter.Convert<Rgb, Cmyk>(new Rgb(new Vector3(input))).ToScaledVector4(),
            IccColorSpaceType.Rgb when targetDataSpace == IccColorSpaceType.Rgb
                => converter.Convert<Rgb, Rgb>(new Rgb(new Vector3(input))).ToScaledVector4(),
            _ => throw new NotSupportedException($"Unsupported ICC profile data color space conversion: {sourceDataSpace} -> {targetDataSpace}")
        };
    }

    private static List<Vector4> GetBulkActualTargetValues(List<float[]> inputs, string sourceProfile, string targetProfile)
    {
        ColorProfileConverter converter = new(new ColorConversionOptions
        {
            SourceIccProfile = TestIccProfiles.GetProfile(sourceProfile),
            TargetIccProfile = TestIccProfiles.GetProfile(targetProfile)
        });

        IccColorSpaceType sourceDataSpace = converter.Options.SourceIccProfile!.Header.DataColorSpace;
        IccColorSpaceType targetDataSpace = converter.Options.TargetIccProfile!.Header.DataColorSpace;

        switch (sourceDataSpace)
        {
            case IccColorSpaceType.Cmyk:
            {
                Span<Cmyk> inputSpan = inputs.Select(x => new Cmyk(new Vector4(x))).ToArray();

                switch (targetDataSpace)
                {
                    case IccColorSpaceType.Cmyk:
                    {
                        Span<Cmyk> outputSpan = stackalloc Cmyk[inputs.Count];
                        converter.Convert<Cmyk, Cmyk>(inputSpan, outputSpan);
                        return [.. outputSpan.ToArray().Select(x => x.ToScaledVector4())];
                    }

                    case IccColorSpaceType.Rgb:
                    {
                        Span<Rgb> outputSpan = stackalloc Rgb[inputs.Count];
                        converter.Convert<Cmyk, Rgb>(inputSpan, outputSpan);
                        return [.. outputSpan.ToArray().Select(x => x.ToScaledVector4())];
                    }

                    default:
                        throw new NotSupportedException($"Unsupported ICC profile data color space conversion: {sourceDataSpace} -> {targetDataSpace}");
                }
            }

            case IccColorSpaceType.Rgb:
            {
                Span<Rgb> inputSpan = inputs.Select(x => new Rgb(new Vector3(x))).ToArray();

                switch (targetDataSpace)
                {
                    case IccColorSpaceType.Cmyk:
                    {
                        Span<Cmyk> outputSpan = stackalloc Cmyk[inputs.Count];
                        converter.Convert<Rgb, Cmyk>(inputSpan, outputSpan);
                        return [.. outputSpan.ToArray().Select(x => x.ToScaledVector4())];
                    }

                    case IccColorSpaceType.Rgb:
                    {
                        Span<Rgb> outputSpan = stackalloc Rgb[inputs.Count];
                        converter.Convert<Rgb, Rgb>(inputSpan, outputSpan);
                        return [.. outputSpan.ToArray().Select(x => x.ToScaledVector4())];
                    }

                    default:
                        throw new NotSupportedException($"Unsupported ICC profile data color space conversion: {sourceDataSpace} -> {targetDataSpace}");
                }
            }

            default:
                throw new NotSupportedException($"Unsupported ICC profile data color space conversion: {sourceDataSpace} -> {targetDataSpace}");
        }
    }

    private static float GetNormalizedRandomValue()
    {
        // Generate a random value between 0 (inclusive) and 1 (exclusive).
        double value = Random.Shared.NextDouble();

        // If the random value is exactly 0, return 0F to ensure inclusivity at the lower bound.
        // For non-zero values, add a small increment (0.0000001F) to ensure the range
        // is inclusive at the upper bound while retaining precision.
        // Clamp the result between 0 and 1 to ensure it does not exceed the bounds.
        return value == 0 ? 0F : Math.Clamp((float)value + 0.0000001F, 0, 1);
    }

    private static void Log(ITestOutputHelper testOutputHelper, float[] input, double[] expected, Vector4 actual)
    {
        string inputText = string.Join(", ", input);
        string expectedText = string.Join(", ", expected.Select(x => $"{x:f8}"));
        testOutputHelper.WriteLine($"Input {inputText} · Expected output {expectedText} · Actual output {actual}");
    }
}
