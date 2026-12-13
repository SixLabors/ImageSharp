// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.ColorProfiles.Icc;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.Tests.TestDataIcc.Conversion;
using SixLabors.ImageSharp.Tests.TestUtilities;
using static SixLabors.ImageSharp.ColorProfiles.ColorProfileConverterExtensionsIcc;
using static SixLabors.ImageSharp.ColorProfiles.Icc.IccColorConverter;

namespace SixLabors.ImageSharp.Tests.ColorProfiles.Icc;

/// <summary>
/// Checks ICC operators at each SIMD width and with hardware intrinsics disabled.
/// </summary>
public class IccColorConverterTests
{
    /// <summary>
    /// Checks a v2 curve-only source against LittleCMS without treating its curves as a perceptual lookup table.
    /// </summary>
    [Fact]
    public void V2CurveProfile_MatchesNativeBlackPointConversion() => FeatureTestRunner.RunWithHwIntrinsicsFeature(
        CheckV2CurveProfile,
        HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Converts RGB black through the real sRGB2014 and Fogra39 profiles at every execution width.
    /// </summary>
    private static void CheckV2CurveProfile()
    {
        ColorProfileConverter converter = new(new ColorConversionOptions
        {
            SourceIccProfile = TestIccProfiles.GetProfile(TestIccProfiles.StandardRgbV2),
            TargetIccProfile = TestIccProfiles.GetProfile(TestIccProfiles.Fogra39),
            UseBlackPointCompensation = false
        });

        // LittleCMS, with perceptual intent and optimization, caching and black-point compensation disabled, gives these CMYK amounts
        // for RGB black. Values use [0,1] ink units, not LittleCMS's [0,100] float CMYK units.
        // The largest measured difference was 1.30E-5; round upward to 2E-5 for single-precision differences.
        Vector4 expected = new(0.770153344F, 0.665583253F, 0.546013594F, 0.999984741F);
        ApproximateFloatComparer comparer = new(2E-5F);
        Rgb[] source = new Rgb[31];
        Cmyk[] actual = new Cmyk[source.Length];

        // Thirty-one pixels exercise all complete SIMD groups and the scalar remainder without changing the source color.
        converter.Convert<Rgb, Cmyk>(source, actual);
        foreach (Cmyk value in actual)
        {
            Assert.Equal(expected, value.ToScaledVector4(), comparer);
        }

        Assert.Equal(expected, converter.Convert<Rgb, Cmyk>(default(Rgb)).ToScaledVector4(), comparer);
    }

    /// <summary>
    /// Verifies that a table that only black point detection uses does not stop the conversion if its data is invalid.
    /// </summary>
    [Fact]
    public void BlackPointCompensation_InvalidDetectionTable_ConvertsWithoutCompensation()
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

        ColorProfileConverter converter = new(new ColorConversionOptions
        {
            SourceIccProfile = profile,
            TargetIccProfile = CompactSrgbV4Profile.Profile,
            UseBlackPointCompensation = true
        });

        Rgb actual = converter.Convert<Cmyk, Rgb>(new Cmyk(0F, 0F, 0F, 1F));

        // The profile supplies no black point, so the result is the LCMS 2.19 value without compensation.
        Assert.Equal(new Vector4(.2158472985F, .2075308859F, .2109746188F, 1F), actual.ToScaledVector4(), new ApproximateFloatComparer(5E-4F));
    }

    /// <summary>
    /// Verifies that a matrix colorant tag without a value is treated as an invalid profile,
    /// instead of throwing <see cref="IndexOutOfRangeException"/>.
    /// </summary>
    /// <param name="emptyTag">The matrix colorant tag to empty.</param>
    [Theory]
    [InlineData(IccProfileTag.RedMatrixColumn)]
    [InlineData(IccProfileTag.GreenMatrixColumn)]
    [InlineData(IccProfileTag.BlueMatrixColumn)]
    public void EmptyMatrixColorantTag_ThrowsInvalidIccProfileException(IccProfileTag emptyTag)
    {
        // A colorant tag with a size of 8 to 19 bytes has no XYZ value.
        IccProfile profile = CreateIdentityMatrixProfile(new IccParametricCurve(1F)).DeepClone();
        IccTagDataEntry[] entries = profile.Entries;
        int index = Array.FindIndex(entries, x => x.TagSignature == emptyTag);
        entries[index] = new IccXyzTagDataEntry([], emptyTag);

        ColorProfileConverter converter = new(new ColorConversionOptions
        {
            SourceIccProfile = profile,
            TargetIccProfile = CompactSrgbV4Profile.Profile
        });

        Assert.Throws<InvalidIccProfileException>(() => converter.Convert<Rgb, Rgb>(new Rgb(1F, 1F, 1F)));
    }

    /// <summary>
    /// Checks profile-based black-point compensation against native CMYK conversion.
    /// </summary>
    /// <param name="compensateBlack">Whether to apply black-point compensation.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BlackPointCompensation_MatchesNativeCmyk(bool compensateBlack)
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            CheckBlackPointCompensation,
            compensateBlack,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Converts two ink samples from the SWOP profile to sRGB. Then converts three RGB samples from sRGB to the SWOP profile.
    /// </summary>
    /// <param name="compensateBlackDump">The serialized compensation setting.</param>
    private static void CheckBlackPointCompensation(string compensateBlackDump)
    {
        bool compensateBlack = FeatureTestRunner.Deserialize<bool>(compensateBlackDump);
        IccProfile sourceProfile = TestIccProfiles.GetProfile(TestIccProfiles.Swop2006).DeepClone();
        sourceProfile.Header.RenderingIntent = IccRenderingIntent.MediaRelativeColorimetric;

        ColorProfileConverter converter = new(new ColorConversionOptions
        {
            SourceIccProfile = sourceProfile,
            TargetIccProfile = CompactSrgbV4Profile.Profile,
            UseBlackPointCompensation = compensateBlack
        });

        // LCMS 2.19 produced these RGB values with relative intent and optimization and caching disabled.
        // Native ink values use percentages; the public CMYK API uses normalized values.
        ReadOnlySpan<Cmyk> samples = [new(0F, 0F, 0F, 1F), new(0F, .5F, 1F, 0F)];
        ReadOnlySpan<Vector4> expected = compensateBlack
            ? [new(.1623211801F, .1506255865F, .1555172056F, 1F), new(.9735323191F, .5876750350F, .1470931470F, 1F)]
            : [new(.2158472985F, .2075308859F, .2109746188F, 1F), new(.9739651084F, .5974054337F, .2050751001F, 1F)];

        Cmyk[] source = new Cmyk[31];
        Rgb[] actual = new Rgb[source.Length];
        for (int i = 0; i < source.Length; i++)
        {
            source[i] = samples[i % samples.Length];
        }

        converter.Convert<Cmyk, Rgb>(source, actual);

        // Use the existing 5e-4 bound for ICC output-curve approximation.
        ApproximateFloatComparer comparer = new(5E-4F);
        for (int i = 0; i < actual.Length; i++)
        {
            Assert.Equal(expected[i % expected.Length], actual[i].ToScaledVector4(), comparer);
            Assert.Equal(expected[i % expected.Length], converter.Convert<Cmyk, Rgb>(source[i]).ToScaledVector4(), comparer);
        }

        // In the direction from sRGB to the SWOP profile, the conversion uses the destination black point of the SWOP profile.
        ColorProfileConverter returnConverter = new(new ColorConversionOptions
        {
            SourceIccProfile = CompactSrgbV4Profile.Profile,
            TargetIccProfile = sourceProfile,
            UseBlackPointCompensation = compensateBlack
        });

        // The transicc tool of LCMS 2.19 gave these ink values, with relative intent and precalculation off.
        // The eight-bit RGB inputs were (0, 0, 0), (10, 20, 30) and (128, 64, 200).
        ReadOnlySpan<Rgb> returnSamples = [new(0F, 0F, 0F), new(10F / 255F, 20F / 255F, 30F / 255F), new(128F / 255F, 64F / 255F, 200F / 255F)];
        ReadOnlySpan<Vector4> returnExpected = compensateBlack
            ? [new(.712871F, .639658F, .667994F, .997177F), new(.857389F, .690867F, .581918F, .842649F), new(.690455F, .892989F, 0F, .004456F)]
            : [new(.705638F, .633158F, .661219F, .999954F), new(.950118F, .677424F, .431342F, .932219F), new(.719402F, .934020F, 0F, .004654F)];

        Rgb[] returnSource = new Rgb[31];
        Cmyk[] returnActual = new Cmyk[returnSource.Length];
        for (int i = 0; i < returnSource.Length; i++)
        {
            returnSource[i] = returnSamples[i % returnSamples.Length];
        }

        returnConverter.Convert<Rgb, Cmyk>(returnSource, returnActual);
        for (int i = 0; i < returnActual.Length; i++)
        {
            Assert.Equal(returnExpected[i % returnExpected.Length], returnActual[i].ToScaledVector4(), comparer);
            Assert.Equal(returnExpected[i % returnExpected.Length], returnConverter.Convert<Rgb, Cmyk>(returnSource[i]).ToScaledVector4(), comparer);
        }

        // An ICC v4 output profile. The transicc tool of LCMS 2.19 gave these RGB values, with relative intent and precalculation off.
        // The ink inputs were (0, 0, 0, 100) and (60, 40, 40, 100) percent.
        IccProfile v4Profile = TestIccProfiles.GetProfile(TestIccProfiles.Cgats21).DeepClone();
        v4Profile.Header.RenderingIntent = IccRenderingIntent.MediaRelativeColorimetric;

        ColorProfileConverter v4Converter = new(new ColorConversionOptions
        {
            SourceIccProfile = v4Profile,
            TargetIccProfile = CompactSrgbV4Profile.Profile,
            UseBlackPointCompensation = compensateBlack
        });

        ReadOnlySpan<Cmyk> v4Samples = [new(0F, 0F, 0F, 1F), new(.6F, .4F, .4F, 1F)];
        ReadOnlySpan<Vector4> v4Expected = compensateBlack
            ? [new(.116963F, .116804F, .108888F, 1F), new(.026576F, .052471F, .047796F, 1F)]
            : [new(.146508F, .146382F, .140150F, 1F), new(.086668F, .100939F, .098230F, 1F)];

        for (int i = 0; i < v4Samples.Length; i++)
        {
            Assert.Equal(v4Expected[i], v4Converter.Convert<Cmyk, Rgb>(v4Samples[i]).ToScaledVector4(), comparer);
        }
    }

    /// <summary>
    /// Checks that ICC curves use signed inputs by default and use magnitudes when requested.
    /// </summary>
    [Fact]
    public void ParametricCurves_UseSignedInputsByDefault() => FeatureTestRunner.RunWithHwIntrinsicsFeature(
        CheckParametricCurves,
        HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Converts exact binary values through identity matrices and a continuous square-root profile in both directions.
    /// </summary>
    private static void CheckParametricCurves()
    {
        IccProfile identityProfile = CreateIdentityMatrixProfile(new IccParametricCurve(1F));
        IccProfile squareRootProfile = CreateIdentityMatrixProfile(new IccParametricCurve(.5F, 1F, 0F, 2F, .25F));

        // The profile defines Y = sqrt(X) for X >= 1/4 and Y = 2X below it.
        // Little CMS uses the linear branch for negative inputs in both directions.
        // The inverse squares Y >= 1/2 and halves Y below 1/2.
        ReadOnlySpan<float> outputInputs = [-4F, -1F, -.125F, 0F, .125F, 1F, 4F];
        ReadOnlySpan<float> outputDefault = [-2F, -.5F, -.0625F, 0F, .0625F, 1F, 16F];
        ReadOnlySpan<float> outputSymmetric = [-16F, -1F, -.0625F, 0F, .0625F, 1F, 16F];

        // Unit magnitudes have exact roots. The smaller values use the exact linear branch.
        // The negative unit input uses a different branch when the curve uses its magnitude.
        ReadOnlySpan<float> sourceInputs = [-1F, -.125F, 0F, .125F, 1F];
        ReadOnlySpan<float> sourceDefault = [-2F, -.25F, 0F, .25F, 1F];
        ReadOnlySpan<float> sourceSymmetric = [-1F, -.25F, 0F, .25F, 1F];
        Rgb[] source = new Rgb[31];
        Rgb[] defaultActual = new Rgb[source.Length];
        Rgb[] symmetricActual = new Rgb[source.Length];

        foreach (bool sourceCurve in new[] { false, true })
        {
            ColorProfileConverter defaultConverter = new(new ColorConversionOptions
            {
                SourceIccProfile = sourceCurve ? squareRootProfile : identityProfile,
                TargetIccProfile = sourceCurve ? identityProfile : squareRootProfile
            });

            ColorProfileConverter symmetricConverter = new(new ColorConversionOptions
            {
                SourceIccProfile = sourceCurve ? squareRootProfile : identityProfile,
                TargetIccProfile = sourceCurve ? identityProfile : squareRootProfile,
                UseSymmetricIccCurves = true
            });

            ReadOnlySpan<float> inputs = sourceCurve ? sourceInputs : outputInputs;
            ReadOnlySpan<float> defaultExpected = sourceCurve ? sourceDefault : outputDefault;
            ReadOnlySpan<float> symmetricExpected = sourceCurve ? sourceSymmetric : outputSymmetric;

            // Shift each channel independently. Thirty-one pixels cover every SIMD width and a scalar tail.
            for (int i = 0; i < source.Length; i++)
            {
                source[i] = new Rgb(inputs[i % inputs.Length], inputs[(i + 1) % inputs.Length], inputs[(i + 2) % inputs.Length]);
            }

            defaultConverter.Convert<Rgb, Rgb>(source, defaultActual);
            symmetricConverter.Convert<Rgb, Rgb>(source, symmetricActual);

            for (int i = 0; i < source.Length; i++)
            {
                Rgb expectedDefault = new(
                    defaultExpected[i % inputs.Length], defaultExpected[(i + 1) % inputs.Length], defaultExpected[(i + 2) % inputs.Length]);

                Rgb expectedSymmetric = new(
                    symmetricExpected[i % inputs.Length], symmetricExpected[(i + 1) % inputs.Length], symmetricExpected[(i + 2) % inputs.Length]);

                Assert.Equal(expectedDefault, defaultActual[i]);
                Assert.Equal(expectedSymmetric, symmetricActual[i]);
                Assert.Equal(expectedDefault, defaultConverter.Convert<Rgb, Rgb>(source[i]));
                Assert.Equal(expectedSymmetric, symmetricConverter.Convert<Rgb, Rgb>(source[i]));
            }
        }
    }

    /// <summary>
    /// Creates a matrix/TRC profile whose independent component axes have no matrix scaling or cross-channel terms.
    /// </summary>
    /// <param name="curve">The transfer curve shared by the three independent axes.</param>
    /// <returns>The profile for exact channel-curve comparisons through the public converter.</returns>
    private static IccProfile CreateIdentityMatrixProfile(IccParametricCurve curve)
        => new(
            new IccProfileHeader
            {
                Class = IccProfileClass.DisplayDevice,
                DataColorSpace = IccColorSpaceType.Rgb,
                ProfileConnectionSpace = IccColorSpaceType.CieXyz,
                RenderingIntent = IccRenderingIntent.MediaRelativeColorimetric
            },
            [
                new IccXyzTagDataEntry([Vector3.UnitX], IccProfileTag.RedMatrixColumn),
                new IccXyzTagDataEntry([Vector3.UnitY], IccProfileTag.GreenMatrixColumn),
                new IccXyzTagDataEntry([Vector3.UnitZ], IccProfileTag.BlueMatrixColumn),
                new IccParametricCurveTagDataEntry(curve, IccProfileTag.RedTrc),
                new IccParametricCurveTagDataEntry(curve, IccProfileTag.GreenTrc),
                new IccParametricCurveTagDataEntry(curve, IccProfileTag.BlueTrc)
            ]);

    /// <summary>
    /// Checks that floating-point PCS adjustment retains negative XYZ at every SIMD width and in the scalar fallback.
    /// </summary>
    [Fact]
    public void FloatingPcsConversion_RetainsNegativeXyz() => FeatureTestRunner.RunWithHwIntrinsicsFeature(
        CheckFloatingPcsConversion,
        HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Connects identical XYZ encodings through their forward and reverse perceptual black-point adjustments.
    /// </summary>
    private static void CheckFloatingPcsConversion()
    {
        IccProfile profile = CompactSrgbV4Profile.Profile;
        ConversionParams source = new(profile, true, IccRenderingIntent.Perceptual, IccInterpolationMethod.Auto, symmetricCurves: false);
        ConversionParams target = new(profile, false, IccRenderingIntent.Perceptual, IccInterpolationMethod.Auto, symmetricCurves: false);
        PcsOperator operation = new(source, target, new ColorConversionOptions());
        Vector4[] inputs = new Vector4[31];
        Vector4[] actual = new Vector4[inputs.Length];

        // The unbounded CMM model retains intermediate XYZ; PcsOperator links the original paper.
        // Inverse black-point adjustments must cancel, including for negative colors and values above one.
        // Thirty-one colors cover sixteen-, eight- and four-lane blocks plus a three-color scalar tail.
        for (int i = 0; i < inputs.Length; i++)
        {
            inputs[i] = new Vector4((i - 16) / 16F, (8 - i) / 16F, i / 16F, 1F);
        }

        new IccColorConverter<PcsOperator>(operation).Convert(inputs, actual, true);

        // The stored adjustment coefficients are rounded floats. Their forward/reverse composition
        // left at most 1.686E-7 error across scalar and SIMD paths. Round upward to 2E-7 for float differences.
        const float tolerance = 2E-7F;
        Assert.Equal(inputs, actual, new ApproximateFloatComparer(tolerance));
        for (int i = 0; i < inputs.Length; i++)
        {
            Assert.Equal(inputs[i], operation.Convert(inputs[i]), new ApproximateFloatComparer(tolerance));
        }
    }

    /// <summary>
    /// Checks that setup-time sRGB specialization preserves the general curve formula at every execution width.
    /// </summary>
    [Fact]
    public void SelectedSRgbCurves_MatchGeneralFormula() => FeatureTestRunner.RunWithHwIntrinsicsFeature(
        CheckSelectedSRgbCurves,
        HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Covers forward and inverse coefficients, HDR inputs, signed zero and exceptional values without changing the power calculation.
    /// </summary>
    private static void CheckSelectedSRgbCurves()
    {
        IccTagDataEntry[] entries =
        [
            IccConversionDataTrc.ParamCurve4,
            new IccParametricCurveTagDataEntry(new IccParametricCurve(3F, 1F, 0F, 1F, 0F))
        ];

        Random random = new(42);
        Vector4[] source = random.GenerateRandomVectorArray(129, -16F, 16F);
        source[0] = new Vector4(-0F, 0F, 1F, .5F);
        source[1] = new Vector4(float.NaN, float.PositiveInfinity, float.NegativeInfinity, .5F);

        foreach (IccTagDataEntry entry in entries)
        {
            foreach (bool inverse in new[] { false, true })
            {
                TrcOperator general = new([entry, entry, entry], inverse);
                Assert.True(general.TryGetSRgb(out SRgbTrcOperator selected));

                // Compare the same formula and power implementation. Specialization must only remove setup decisions.
                Vector4[] expected = new Vector4[source.Length];
                Vector4[] actual = new Vector4[source.Length];
                new IccColorConverter<TrcOperator>(general).Convert(source, expected, true);
                new IccColorConverter<SRgbTrcOperator>(selected).Convert(source, actual, true);
                Assert.Equal(expected, actual, new ApproximateFloatComparer(0F));
            }
        }
    }

    /// <summary>
    /// Checks packed integer interpolation against normalized float tables at every SIMD width.
    /// </summary>
    [Fact]
    public void EncodedCluts_MatchFloatTables() => FeatureTestRunner.RunWithHwIntrinsicsFeature(
        CheckEncodedCluts,
        HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Covers node widths, both integer precisions, grid boundaries, and both interpolation methods.
    /// </summary>
    private static void CheckEncodedCluts()
    {
        byte[][] grids = [[2], [2, 2], [2, 2, 2], [2, 2, 2, 2], [1, 1, byte.MaxValue]];
        ReadOnlySpan<float> levels = [0F, .25F, .5F, .75F, 1F];
        Random random = new(42);
        Vector4[] source = random.GenerateRandomVectorArray(129, -.25F, 1.25F);
        source[0] = Vector4.Zero;
        source[1] = Vector4.One;
        source[2] = new Vector4(float.NaN);
        source[3] = new Vector4(float.PositiveInfinity, float.NegativeInfinity, float.NaN, 1F);
        Vector4[] vertexSource = new Vector4[31];
        Vector4[] vertexActual = new Vector4[vertexSource.Length];

        foreach (byte[] grid in grids)
        {
            int nodes = grid.Aggregate(1, static (product, points) => product * points);
            for (int channels = 1; channels <= 4; channels++)
            {
                float[] values = new float[nodes * channels];
                for (int i = 0; i < values.Length; i++)
                {
                    values[i] = levels[i % levels.Length];
                }

                IccClut template = new(values, grid, IccClutDataType.Float, channels);
                foreach (bool sixteenBit in new[] { false, true })
                {
                    // Use the existing writer for sample encoding. No test-specific byte packing is needed.
                    using IccDataWriter writer = new();
                    _ = sixteenBit ? writer.WriteClut16(template) : writer.WriteClut8(template);
                    byte[] encoded = writer.GetData();
                    IccClutDataType type = sixteenBit ? IccClutDataType.UInt16 : IccClutDataType.UInt8;
                    IccClut materialized = new(encoded.AsMemory(), grid, type, channels);
                    float[] referenceValues = new float[materialized.SampleCount];
                    for (int i = 0; i < referenceValues.Length; i++)
                    {
                        referenceValues[i] = materialized.GetSample(i);
                    }

                    IccClut reference = new(referenceValues, grid, IccClutDataType.Float, channels);

                    foreach (bool trilinear in new[] { false, true })
                    {
                        // Keep the actual table encoded. The separate reference uses the established float interpolation.
                        IccClut packed = new(encoded.AsMemory(), grid, type, channels);
                        IccTagDataEntry[] inputCurves = Enumerable.Repeat<IccTagDataEntry>(IccConversionDataTrc.IdentityCurve, grid.Length).ToArray();
                        IccTagDataEntry[] outputCurves = Enumerable.Repeat<IccTagDataEntry>(IccConversionDataTrc.IdentityCurve, channels).ToArray();
                        IccLutAToBTagDataEntry entry = new(outputCurves, null, null, null, packed, inputCurves);
                        IccColorConverter<LutColorOperator> converter = new(new LutColorOperator(entry, trilinear));
                        ClutOperator expected = new(reference, trilinear);
                        Vector4[] actual = new Vector4[source.Length];
                        converter.Convert(source, actual, true);

                        for (int i = 0; i < source.Length; i++)
                        {
                            // Compare error directly. Decimal rounding can put adjacent floats on opposite sides of a decimal midpoint.
                            Assert.Equal(expected.Convert(source[i]), actual[i], new ApproximateFloatComparer(1E-6F));
                        }

                        // A homogeneous row at the first grid vertex must return that node. The stored samples
                        // provide the expected values directly, including zero for unused output components.
                        Vector4 firstNode = new(
                            referenceValues[0],
                            channels > 1 ? referenceValues[1] : 0F,
                            channels > 2 ? referenceValues[2] : 0F,
                            channels > 3 ? referenceValues[3] : 0F);

                        converter.Convert(vertexSource, vertexActual, true);
                        foreach (Vector4 value in vertexActual)
                        {
                            Assert.Equal(firstNode, value, new ApproximateFloatComparer(1E-6F));
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Checks curve formulas and their inverses against the existing independent expected values.
    /// </summary>
    [Fact]
    public void Curves_MatchExpectedValues() => FeatureTestRunner.RunWithHwIntrinsicsFeature(
        CheckCurves,
        HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks profile stage ordering, mixed lanes, all block widths, in-place conversion and scalar tails.
    /// </summary>
    [Fact]
    public void Tables_MatchExpectedValues() => FeatureTestRunner.RunWithHwIntrinsicsFeature(
        CheckTables,
        HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks that legacy matrices do not change Lab or RGB input, at each SIMD width and in the scalar fallback.
    /// </summary>
    [Fact]
    public void LegacyMatrices_IgnoreNonXyzInputs() => FeatureTestRunner.RunWithHwIntrinsicsFeature(
        CheckLegacyMatrices,
        HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Compares each legacy LUT with an equivalent LUT whose unused matrix is identity.
    /// </summary>
    private static void CheckLegacyMatrices()
    {
        IEnumerable<ITheoryDataRow> data = Enumerable.Concat<ITheoryDataRow>(
            IccConversionDataLutEntry.Lut8ConversionTestData,
            IccConversionDataLutEntry.Lut16ConversionTestData);

        foreach (ITheoryDataRow row in data)
        {
            object[] test = row.GetData();
            foreach (IccColorSpaceType inputColorSpace in new[] { IccColorSpaceType.CieLab, IccColorSpaceType.Rgb })
            {
                // ICC.1 sections 10.10 and 10.11 permit this matrix only for XYZ input.
                // Removing the matrix must therefore leave every Lab or RGB result unchanged.
                SampledLutColorOperator actualOperator;
                SampledLutColorOperator identityOperator;
                if (test[0] is IccLut8TagDataEntry lut8)
                {
                    actualOperator = new(lut8, inputColorSpace, false);
                    IccLut8TagDataEntry identity = new(lut8.InputValues, lut8.ClutValues, lut8.OutputValues);
                    identityOperator = new(identity, inputColorSpace, false);
                }
                else
                {
                    IccLut16TagDataEntry lut16 = (IccLut16TagDataEntry)test[0];
                    actualOperator = new(lut16, inputColorSpace, false);
                    IccLut16TagDataEntry identity = new(lut16.InputValues, lut16.ClutValues, lut16.OutputValues);
                    identityOperator = new(identity, inputColorSpace, false);
                }

                // 31 samples traverse sixteen-, eight- and four-lane blocks, then a three-sample scalar remainder.
                Vector4[] source = Enumerable.Repeat((Vector4)test[1], 31).ToArray();
                Vector4[] actual = new Vector4[source.Length];
                IccColorConverter<SampledLutColorOperator> converter = new(actualOperator);
                converter.Convert(source, actual, true);

                for (int i = 0; i < source.Length; i++)
                {
                    Vector4 expected = identityOperator.Convert(source[i]);
                    Assert.Equal(expected, actual[i], ApproximateFloatComparer.FromPrecision(4));
                    Assert.Equal(expected, actualOperator.Convert(source[i]), ApproximateFloatComparer.FromPrecision(4));
                }
            }
        }
    }

    /// <summary>
    /// Checks scalar/SIMD agreement across every normalized sixteen-bit code, including extreme ICC exponents.
    /// </summary>
    [Fact]
    public void Gamma_MatchesScalarAcrossSixteenBitCodes() => FeatureTestRunner.RunWithHwIntrinsicsFeature(
        CheckGamma,
        HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Uses the scalar ICC curve as the execution reference. Separate formula tests check approximation accuracy.
    /// </summary>
    private static void CheckGamma()
    {
        ReadOnlySpan<float> exponents = [1F / 255F, 0.25F, 1F, 2F, 2.2F, 2.4F, 3F, 4F, 4.1F, 255F, 1F / 2.2F, 1F / 2.4F];
        float[] input = new float[ushort.MaxValue + 1];
        for (int i = 0; i < input.Length; i++)
        {
            input[i] = i / (float)ushort.MaxValue;
        }

        foreach (float exponent in exponents)
        {
            CurveOperator curve = new(new IccCurveTagDataEntry(exponent), false);
            foreach (int width in new[] { 4, 8, 16 })
            {
                InlineArray16<float> output = default;
                Span<float> values = output;
                for (int i = 0; i < input.Length; i += width)
                {
                    ref float source = ref input[i];
                    ref float destination = ref MemoryMarshal.GetReference(values);
                    switch (width)
                    {
                        case 4:
                            curve.Convert(Vector128.LoadUnsafe(ref source)).StoreUnsafe(ref destination);
                            break;
                        case 8:
                            curve.Convert(Vector256.LoadUnsafe(ref source)).StoreUnsafe(ref destination);
                            break;
                        case 16:
                            curve.Convert(Vector512.LoadUnsafe(ref source)).StoreUnsafe(ref destination);
                            break;
                    }

                    for (int lane = 0; lane < width; lane++)
                    {
                        // ICC permits exponents up to 255. Compare the same curve across widths without imposing
                        // MathF.Pow accuracy on the selected approximation. Preserve the tight scalar/SIMD bound.
                        Assert.Equal(curve.Convert(input[i + lane]), values[lane], new ApproximateFloatComparer(1E-6F));
                    }
                }
            }
        }
    }

    /// <summary>
    /// Checks tetrahedral and multilinear interpolation with mixed lanes through every hardware path.
    /// </summary>
    [Fact]
    public void Cluts_MatchCellWeights() => FeatureTestRunner.RunWithHwIntrinsicsFeature(
        CheckClutWeights,
        HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks the largest grid index and constant axes before SIMD table gathers.
    /// </summary>
    [Fact]
    public void Cluts_HandleGridBounds() => FeatureTestRunner.RunWithHwIntrinsicsFeature(
        CheckClutGridBounds,
        HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks the XYZ and Lab achromatic axes with full vector blocks and a scalar tail.
    /// </summary>
    [Fact]
    public void Gray_MatchesAchromaticAxis() => FeatureTestRunner.RunWithHwIntrinsicsFeature(
        CheckGray,
        HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Uses tables with known corner weights to check tetrahedron selection and adjacent four-dimensional slices.
    /// </summary>
    private static void CheckClutWeights()
    {
        ReadOnlySpan<Vector4> samples =
        [
            new(0.75F, 0.5F, 0.25F, 0.5F), new(0.75F, 0.25F, 0.5F, 0.75F),
            new(0.5F, 0.25F, 0.75F, 0.25F), new(0.5F, 0.75F, 0.25F, 0.75F),
            new(0.25F, 0.75F, 0.5F, 0.25F), new(0.25F, 0.5F, 0.75F, 0.5F),
            new(0F), new(1F), new(0.5F), new(-0.25F, 0.5F, 0.75F, 0.25F), new(1.25F, 0.5F, 0.75F, 0.25F)
        ];

        foreach (int dimensions in new[] { 3, 4 })
        {
            // Only the three-dimensional upper corner is one. Its tetrahedral weight is the minimum
            // axis fraction; multilinear interpolation gives their product. The second four-dimensional
            // slice applies 0.25 + 0.5*weight, so blending its first axis has an independent expected result.
            float[] values = dimensions == 3
                ? [0F, 0F, 0F, 0F, 0F, 0F, 0F, 1F]
                : [0F, 0F, 0F, 0F, 0F, 0F, 0F, 1F, 0.25F, 0.25F, 0.25F, 0.25F, 0.25F, 0.25F, 0.25F, 0.75F];
            byte[] grid = dimensions == 3 ? [2, 2, 2] : [2, 2, 2, 2];
            IccClut clut = new(values, grid, IccClutDataType.Float, 1);
            IccTagDataEntry[] inputCurves = Enumerable.Repeat<IccTagDataEntry>(IccConversionDataTrc.IdentityCurve, dimensions).ToArray();
            IccLutAToBTagDataEntry entry = new([IccConversionDataTrc.IdentityCurve], null, null, null, clut, inputCurves);

            foreach (bool trilinear in new[] { false, true })
            {
                IccColorConverter<LutColorOperator> converter = new(new LutColorOperator(entry, trilinear));
                Vector4[] source = new Vector4[31];
                Vector4[] actual = new Vector4[source.Length];
                for (int i = 0; i < source.Length; i++)
                {
                    source[i] = samples[i % samples.Length];
                }

                converter.Convert(source, actual, true);
                for (int i = 0; i < source.Length; i++)
                {
                    Vector4 bounded = ColorNumerics.ClampToFinite(source[i], Vector4.Zero, Vector4.One);
                    Vector3 fractions = dimensions == 3 ? new(bounded.X, bounded.Y, bounded.Z) : new(bounded.Y, bounded.Z, bounded.W);
                    float weight = trilinear ? fractions.X * fractions.Y * fractions.Z : MathF.Min(fractions.X, MathF.Min(fractions.Y, fractions.Z));
                    float expected = dimensions == 3 ? weight : weight + (((0.25F + (0.5F * weight)) - weight) * bounded.X);
                    Assert.Equal(new Vector4(expected, 0F, 0F, 0F), actual[i], ApproximateFloatComparer.FromPrecision(5));
                }
            }
        }
    }

    /// <summary>
    /// Uses an identity axis with the largest byte-sized grid and two single-node axes.
    /// </summary>
    private static void CheckClutGridBounds()
    {
        float[] values = new float[byte.MaxValue];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = i / (float)(values.Length - 1);
        }

        // Only X varies. The other axes have one node, so their index and stride must remain zero.
        IccClut clut = new(values, [byte.MaxValue, 1, 1], IccClutDataType.Float, 1);
        IccTagDataEntry[] inputCurves = Enumerable.Repeat<IccTagDataEntry>(IccConversionDataTrc.IdentityCurve, 3).ToArray();
        IccLutAToBTagDataEntry entry = new([IccConversionDataTrc.IdentityCurve], null, null, null, clut, inputCurves);
        ReadOnlySpan<float> samples = [0F, 1F, .25F, .5F, .75F, -.25F, 1.25F, float.NaN, float.PositiveInfinity,
            float.NegativeInfinity, MathF.BitDecrement(1F)];

        foreach (bool trilinear in new[] { false, true })
        {
            IccColorConverter<LutColorOperator> converter = new(new LutColorOperator(entry, trilinear));

            // Thirty-one colors exercise a 512-bit block, narrower blocks, and a scalar remainder.
            Vector4[] source = new Vector4[31];
            Vector4[] actual = new Vector4[source.Length];
            for (int i = 0; i < source.Length; i++)
            {
                source[i] = new Vector4(samples[i % samples.Length]);
            }

            converter.Convert(source, actual, true);
            for (int i = 0; i < source.Length; i++)
            {
                // The identity ramp returns bounded X; NaN follows the existing clamp rule and becomes zero.
                float expected = ColorNumerics.ClampToFinite(source[i].X, 0F, 1F);
                Assert.Equal(new Vector4(expected, 0F, 0F, 0F), actual[i], ApproximateFloatComparer.FromPrecision(5));
            }
        }
    }

    /// <summary>
    /// Checks a gamma-two gray curve against squared device values and square-root PCS values.
    /// </summary>
    private static void CheckGray()
    {
        ReadOnlySpan<float> samples = [0F, 0.25F, 0.5F, 0.75F, 1F];
        foreach (IccColorSpaceType pcs in new[] { IccColorSpaceType.CieXyz, IccColorSpaceType.CieLab })
        {
            foreach (bool toPcs in new[] { false, true })
            {
                IccColorConverter<GrayTrcOperator> converter = new(new GrayTrcOperator(new IccCurveTagDataEntry(2F), pcs, toPcs));
                Vector4[] source = new Vector4[31];
                Vector4[] expected = new Vector4[source.Length];
                Vector4[] actual = new Vector4[source.Length];
                for (int i = 0; i < source.Length; i++)
                {
                    float value = samples[i % samples.Length];
                    if (toPcs)
                    {
                        source[i] = new Vector4(value, 0.3F, 0.7F, 1F);
                        expected[i] = pcs == IccColorSpaceType.CieLab
                            ? new CieLab(value * value * 100F, 0F, 0F).ToScaledVector4()
                            : new CieXyz(KnownIlluminants.D50Icc.ToVector3() * (value * value)).ToScaledVector4();
                    }
                    else
                    {
                        source[i] = pcs == IccColorSpaceType.CieLab
                            ? new CieLab(value * 100F, 10F, 20F).ToScaledVector4()
                            : new CieXyz(0.3F, value, 0.7F).ToScaledVector4();
                        expected[i] = new Vector4(MathF.Sqrt(value));
                    }
                }

                converter.Convert(source, actual, true);
                for (int i = 0; i < source.Length; i++)
                {
                    // The forward square is exact; the inverse square root uses the measured approximation bound.
                    ApproximateFloatComparer comparer = new(toPcs ? 1E-5F : 5E-4F);
                    Assert.Equal(expected[i], actual[i], comparer);
                }
            }
        }
    }

    /// <summary>
    /// Checks signed bases and IEEE special values against MathF.Pow at each SIMD width.
    /// </summary>
    [Fact]
    public void Gamma_PreservesSpecialValues() => FeatureTestRunner.RunWithHwIntrinsicsFeature(
        CheckSpecialPowers,
        HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks scalar and SIMD agreement throughout the normal float range, including each mantissa interval's upper edge.
    /// </summary>
    [Fact]
    public void Gamma_MatchesScalarAcrossBinaryRanges() => FeatureTestRunner.RunWithHwIntrinsicsFeature(
        CheckPowerRanges,
        HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Varies the binary exponent separately from the significand so extreme values do not hide ordinary SIMD blocks.
    /// </summary>
    private static void CheckPowerRanges()
    {
        ReadOnlySpan<float> exponents = [1F / 255F, 0.25F, 1F / 2.4F, 2.2F, 2.4F, 3F, 4F, 4.1F];
        foreach (float exponent in exponents)
        {
            CurveOperator curve = new(new IccCurveTagDataEntry(exponent), false);
            InlineArray16<float> input = default;
            InlineArray16<float> output = default;
            InlineArray16<float> reference = default;
            Span<float> inputs = input;
            Span<float> actual = output;
            Span<float> expected = reference;
            for (int binaryExponent = -126; binaryExponent <= 127; binaryExponent++)
            {
                for (int interval = 0; interval < 64; interval += inputs.Length)
                {
                    for (int lane = 0; lane < inputs.Length; lane++)
                    {
                        // Cover 64 evenly spaced significands, including values immediately below their boundaries.
                        // ScaleB then sets the IEEE binary exponent exactly, without decimal scaling error.
                        float significand = MathF.BitDecrement(1F + ((interval + lane + 1) / 64F));
                        inputs[lane] = MathF.ScaleB(significand, binaryExponent);
                        expected[lane] = curve.Convert(inputs[lane]);
                    }

                    curve.Convert(Vector512.LoadUnsafe(ref inputs[0])).StoreUnsafe(ref actual[0]);

                    // Mathematical accuracy is measured separately over the recorded native comparison range.
                    // Here every width must match scalar conversion, including subnormal results and overflow.
                    Assert.Equal<float>(expected, actual);

                    for (int i = 0; i < inputs.Length; i += Vector256<float>.Count)
                    {
                        curve.Convert(Vector256.LoadUnsafe(ref inputs[i])).StoreUnsafe(ref actual[0], (uint)i);
                    }

                    Assert.Equal<float>(expected, actual);

                    for (int i = 0; i < inputs.Length; i += Vector128<float>.Count)
                    {
                        curve.Convert(Vector128.LoadUnsafe(ref inputs[i])).StoreUnsafe(ref actual[0], (uint)i);
                    }

                    Assert.Equal<float>(expected, actual);
                }
            }
        }
    }

    /// <summary>
    /// Checks the ICC gamma lower bound, identity curves and IEEE special values at every SIMD width.
    /// </summary>
    private static void CheckSpecialPowers()
    {
        // The final two values straddle the normal/subnormal boundary in IEEE single precision.
        float smallestNormal = MathF.ScaleB(1F, -126);
        float[] inputs =
        [
            float.NegativeInfinity,
            -2F,
            -1F,
            -0F,
            0F,
            0.5F,
            1F,
            2F,
            float.PositiveInfinity,
            float.NaN,
            float.Epsilon,
            -float.Epsilon,
            float.MaxValue,
            float.MinValue,
            smallestNormal,
            MathF.BitDecrement(smallestNormal)
        ];

        ReadOnlySpan<float> exponents = [0F, 1F, 2F, 3F, -1F, -2F, 0.5F, 2.2F, float.PositiveInfinity, float.NegativeInfinity, float.NaN];
        foreach (float exponent in exponents)
        {
            CurveOperator curve = new(new IccCurveTagDataEntry(exponent), false);
            InlineArray16<float> actual = default;
            Span<float> values = actual;
            curve.Convert(Vector512.LoadUnsafe(ref inputs[0])).StoreUnsafe(ref MemoryMarshal.GetReference(values));
            AssertPowerValues(inputs, values, exponent);

            for (int i = 0; i < inputs.Length; i += Vector256<float>.Count)
            {
                curve.Convert(Vector256.LoadUnsafe(ref inputs[i])).StoreUnsafe(ref MemoryMarshal.GetReference(values), (uint)i);
            }

            AssertPowerValues(inputs, values, exponent);

            for (int i = 0; i < inputs.Length; i += Vector128<float>.Count)
            {
                curve.Convert(Vector128.LoadUnsafe(ref inputs[i])).StoreUnsafe(ref MemoryMarshal.GetReference(values), (uint)i);
            }

            AssertPowerValues(inputs, values, exponent);
        }
    }

    /// <summary>
    /// Checks each curve at the supported SIMD widths and through scalar conversion.
    /// </summary>
    private static void CheckCurves()
    {
        foreach (ITheoryDataRow dataRow in Enumerable.Concat<ITheoryDataRow>(
            IccConversionDataTrc.CurveConversionTestData,
            IccConversionDataTrc.ParametricCurveConversionTestData))
        {
            object[] row = dataRow.GetData();
            CurveOperator curve = new((IccTagDataEntry)row[0], (bool)row[1]);
            float input = System.Convert.ToSingle(row[2], CultureInfo.InvariantCulture);
            float expected = System.Convert.ToSingle(row[3], CultureInfo.InvariantCulture);
            InlineArray16<float> actual = default;
            Span<float> values = actual;

            // Direct operators require a supported width, as in shared conversion dispatch.
            // Each store writes only its own width; compare every written lane to check lane order and broadcasts.
            if (Vector512.IsHardwareAccelerated)
            {
                curve.Convert(Vector512.Create(input)).StoreUnsafe(ref MemoryMarshal.GetReference(values));
                foreach (float value in values)
                {
                    Assert.Equal(expected, value, 4);
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                curve.Convert(Vector256.Create(input)).StoreUnsafe(ref MemoryMarshal.GetReference(values));
                foreach (float value in values[..Vector256<float>.Count])
                {
                    Assert.Equal(expected, value, 4);
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                curve.Convert(Vector128.Create(input)).StoreUnsafe(ref MemoryMarshal.GetReference(values));
                foreach (float value in values[..Vector128<float>.Count])
                {
                    Assert.Equal(expected, value, 4);
                }
            }

            Assert.Equal(expected, curve.Convert(input), 4);
        }
    }

    /// <summary>
    /// Reuses the LUT tests' expected values, mixing inputs for the same table across a complete row.
    /// </summary>
    private static void CheckTables()
    {
        IEnumerable<object[]> data = Enumerable.Concat<ITheoryDataRow>(
            IccConversionDataLutEntry.Lut8ConversionTestData,
            IccConversionDataLutEntry.Lut16ConversionTestData)
            .Concat(IccConversionDataLutAB.LutAToBConversionTestData)
            .Concat(IccConversionDataLutAB.LutBToAConversionTestData)
            .Select(row => row.GetData());

        foreach (IGrouping<object, object[]> group in data.GroupBy(row => row[0]))
        {
            IIccColorConverter converter = group.Key switch
            {
                IccLut8TagDataEntry entry => new IccColorConverter<SampledLutColorOperator>(new(entry, IccColorSpaceType.CieXyz, false)),
                IccLut16TagDataEntry entry => new IccColorConverter<SampledLutColorOperator>(new(entry, IccColorSpaceType.CieXyz, false)),
                IccLutAToBTagDataEntry entry => new IccColorConverter<LutColorOperator>(new(entry, false)),
                IccLutBToATagDataEntry entry => new IccColorConverter<LutColorOperator>(new(entry, false)),
                _ => throw new InvalidOperationException("Unexpected ICC fixture tag.")
            };

            object[][] cases = group.ToArray();

            // 31 colors exercise sixteen-, eight- and four-lane blocks plus a three-color scalar tail.
            // The fixture period changes inputs within blocks, exposing channel and lane mixing.
            Vector4[] source = new Vector4[31];
            Vector4[] actual = new Vector4[source.Length + 1];
            Vector4 sentinel = new(-1F);
            actual[^1] = sentinel;
            for (int i = 0; i < source.Length; i++)
            {
                source[i] = (Vector4)cases[i % cases.Length][1];
            }

            converter.Convert(source, actual, true);
            for (int i = 0; i < source.Length; i++)
            {
                Assert.Equal((Vector4)cases[i % cases.Length][2], actual[i], ApproximateFloatComparer.FromPrecision(4));
            }

            // ICC callers reuse their PCS row in place. Conversion must also leave storage beyond that row untouched.
            Assert.Equal(sentinel, actual[^1]);
            converter.Convert(source, source, true);
            for (int i = 0; i < source.Length; i++)
            {
                Assert.Equal((Vector4)cases[i % cases.Length][2], source[i], ApproximateFloatComparer.FromPrecision(4));
            }
        }
    }

    /// <summary>
    /// Checks ICC gamma values and zero signs exactly; ordinary finite results use the dense gamma test's float error bound.
    /// </summary>
    /// <param name="inputs">The power bases.</param>
    /// <param name="actual">The SIMD results.</param>
    /// <param name="exponent">The tested exponent.</param>
    private static void AssertPowerValues(ReadOnlySpan<float> inputs, ReadOnlySpan<float> actual, float exponent)
    {
        for (int i = 0; i < inputs.Length; i++)
        {
            // A double reference rounds once to float. MathF.Pow can underflow too early:
            // Pow(2.9910849E-21F, 2.2F) returns zero, but its double result rounds to float.Epsilon.
            // LittleCMS limits negative ICC gamma inputs to zero, except for an identity curve.
            // A matrix can produce negative device values outside the target gamut. HDR companding has a separate signed contract.
            float expected = exponent == 1F ? inputs[i] : (float)Math.Pow(inputs[i] < 0F ? 0F : inputs[i], exponent);
            if (exponent != 1F && inputs[i] == 0F && float.IsNegative(inputs[i]))
            {
                // The clamp keeps negative zero. The power operator does not define the sign of its result.
                Assert.Equal(MathF.Abs(expected), MathF.Abs(actual[i]));
            }
            else if (expected == 0F)
            {
                int expectedBits = BitConverter.SingleToInt32Bits(expected);
                int actualBits = BitConverter.SingleToInt32Bits(actual[i]);
                if (expectedBits != actualBits)
                {
                    Assert.Fail($"Pow({inputs[i]:R}, {exponent:R}): expected bits {expectedBits:X8}, actual bits {actualBits:X8}.");
                }
            }
            else if (!float.IsFinite(expected))
            {
                Assert.Equal(expected, actual[i]);
            }
            else
            {
                // Retain the recorded approximation's relative bound. One subnormal float step covers rounding
                // where the relative bound is smaller than the spacing between representable values.
                float tolerance = MathF.Max(float.Epsilon, MathF.Abs(expected) * 5E-4F);
                Assert.Equal(expected, actual[i], tolerance);
            }
        }
    }
}
