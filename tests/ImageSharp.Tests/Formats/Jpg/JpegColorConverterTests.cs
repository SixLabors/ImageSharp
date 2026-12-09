// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.ColorProfiles.Icc;
using SixLabors.ImageSharp.Formats.Jpeg.Components;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.Tests.ColorProfiles;
using SixLabors.ImageSharp.Tests.ColorProfiles.Icc;
using SixLabors.ImageSharp.Tests.TestUtilities;

namespace SixLabors.ImageSharp.Tests.Formats.Jpg;

[Trait("Format", "Jpg")]
public partial class JpegColorConverterTests
{
    private const float MaxColorChannelValue = 255F;
    private const float ColorProfileTolerance = 0.1F / MaxColorChannelValue;
    private const float ToRgbTolerance = 0.0001F;
    private const float FromRgbTolerance = 0.01F;

    /// <summary>
    /// Verifies that unsupported color spaces are rejected by the converter factory.
    /// </summary>
    [Fact]
    public void GetConverterThrowsExceptionOnInvalidColorSpace()
    {
        const JpegColorSpace invalidColorSpace = (JpegColorSpace)(-1);

        Assert.Throws<InvalidImageContentException>(() => JpegColorConverterBase.GetConverter(invalidColorSpace, 8));
    }

    /// <summary>
    /// Verifies that unsupported JPEG sample precisions are rejected by the converter factory.
    /// </summary>
    [Fact]
    public void GetConverterThrowsExceptionOnInvalidPrecision()
    {
        const int invalidPrecision = 9;

        Assert.Throws<InvalidImageContentException>(() => JpegColorConverterBase.GetConverter(JpegColorSpace.YCbCr, invalidPrecision));
    }

    /// <summary>
    /// Verifies that every supported color-space and precision pair resolves to the shared operator converter.
    /// </summary>
    /// <param name="colorSpace">The JPEG color space.</param>
    /// <param name="precision">The JPEG sample precision.</param>
    [Theory]
    [InlineData(JpegColorSpace.Luminance, 8)]
    [InlineData(JpegColorSpace.Luminance, 12)]
    [InlineData(JpegColorSpace.Ycck, 8)]
    [InlineData(JpegColorSpace.Ycck, 12)]
    [InlineData(JpegColorSpace.Cmyk, 8)]
    [InlineData(JpegColorSpace.Cmyk, 12)]
    [InlineData(JpegColorSpace.RGB, 8)]
    [InlineData(JpegColorSpace.RGB, 12)]
    [InlineData(JpegColorSpace.YCbCr, 8)]
    [InlineData(JpegColorSpace.YCbCr, 12)]
    [InlineData(JpegColorSpace.TiffCmyk, 8)]
    [InlineData(JpegColorSpace.TiffCmyk, 12)]
    [InlineData(JpegColorSpace.TiffYccK, 8)]
    [InlineData(JpegColorSpace.TiffYccK, 12)]
    internal void GetConverterReturnsValidConverter(JpegColorSpace colorSpace, int precision)
    {
        JpegColorConverterBase converter = JpegColorConverterBase.GetConverter(colorSpace, precision);

        Assert.True(converter.IsAvailable);
        Assert.Equal(colorSpace, converter.ColorSpace);
        Assert.Equal(precision, converter.Precision);
    }

    /// <summary>
    /// Verifies that the converter factory closes the shared traversal over the matching color-model operator.
    /// </summary>
    /// <param name="colorSpace">The JPEG color space.</param>
    /// <param name="expectedType">The expected closed converter type.</param>
    [Theory]
    [InlineData(JpegColorSpace.Luminance, typeof(JpegColorConverterBase.JpegColorConverter<JpegColorConverterBase.GrayScaleOperator>))]
    [InlineData(JpegColorSpace.RGB, typeof(JpegColorConverterBase.JpegColorConverter<JpegColorConverterBase.RgbOperator>))]
    [InlineData(JpegColorSpace.Cmyk, typeof(JpegColorConverterBase.JpegColorConverter<JpegColorConverterBase.CmykOperator>))]
    [InlineData(JpegColorSpace.YCbCr, typeof(JpegColorConverterBase.JpegColorConverter<JpegColorConverterBase.YCbCrOperator>))]
    [InlineData(JpegColorSpace.Ycck, typeof(JpegColorConverterBase.JpegColorConverter<JpegColorConverterBase.YccKOperator>))]
    [InlineData(JpegColorSpace.TiffCmyk, typeof(JpegColorConverterBase.JpegColorConverter<JpegColorConverterBase.TiffCmykOperator>))]
    [InlineData(JpegColorSpace.TiffYccK, typeof(JpegColorConverterBase.JpegColorConverter<JpegColorConverterBase.TiffYccKOperator>))]
    internal void GetConverterReturnsClosedOperatorConverter(JpegColorSpace colorSpace, Type expectedType)
    {
        JpegColorConverterBase converter = JpegColorConverterBase.GetConverter(colorSpace, 8);

        Assert.Equal(expectedType, converter.GetType());
    }

    /// <summary>
    /// Verifies the replacement converter against independent definitions of the established JPEG color models.
    /// </summary>
    /// <param name="colorSpace">The JPEG color space.</param>
    /// <param name="componentCount">The number of component planes owned by the color model.</param>
    [Theory]
    [InlineData(JpegColorSpace.Luminance, 1)]
    [InlineData(JpegColorSpace.RGB, 3)]
    [InlineData(JpegColorSpace.Cmyk, 4)]
    [InlineData(JpegColorSpace.YCbCr, 3)]
    [InlineData(JpegColorSpace.Ycck, 4)]
    internal void ConvertToRgbMatchesColorModelDefinition(JpegColorSpace colorSpace, int componentCount)
    {
        const int length = 128;
        JpegColorConverterBase.ComponentValues source = CreateRandomValues(length, componentCount, 8);
        JpegColorConverterBase converter = JpegColorConverterBase.GetConverter(colorSpace, 8);
        byte[] r = new byte[length];
        byte[] g = new byte[length];
        byte[] b = new byte[length];

        converter.ConvertToRgb(source, r, g, b);

        for (int i = 0; i < length; i++)
        {
            AssertColorModelDefinition(colorSpace, source, r[i], g[i], b[i], i);
        }
    }

    /// <summary>
    /// Verifies the adaptive traversal against each operator's scalar definition around every SIMD boundary.
    /// </summary>
    /// <param name="colorSpace">The JPEG color space.</param>
    /// <param name="componentCount">The number of component planes owned by the color model.</param>
    /// <param name="precision">The JPEG sample precision.</param>
    [Theory]
    [InlineData(JpegColorSpace.Luminance, 1, 8)]
    [InlineData(JpegColorSpace.Luminance, 1, 12)]
    [InlineData(JpegColorSpace.RGB, 3, 8)]
    [InlineData(JpegColorSpace.RGB, 3, 12)]
    [InlineData(JpegColorSpace.Cmyk, 4, 8)]
    [InlineData(JpegColorSpace.Cmyk, 4, 12)]
    [InlineData(JpegColorSpace.YCbCr, 3, 8)]
    [InlineData(JpegColorSpace.YCbCr, 3, 12)]
    [InlineData(JpegColorSpace.Ycck, 4, 8)]
    [InlineData(JpegColorSpace.Ycck, 4, 12)]
    [InlineData(JpegColorSpace.TiffCmyk, 4, 8)]
    [InlineData(JpegColorSpace.TiffCmyk, 4, 12)]
    [InlineData(JpegColorSpace.TiffYccK, 4, 8)]
    [InlineData(JpegColorSpace.TiffYccK, 4, 12)]
    internal void OperatorTraversalMatchesScalarDefinition(JpegColorSpace colorSpace, int componentCount, int precision)
    {
        switch (colorSpace)
        {
            case JpegColorSpace.Luminance:
                ValidateOperator<JpegColorConverterBase.GrayScaleOperator>(componentCount, precision);
                break;
            case JpegColorSpace.RGB:
                ValidateOperator<JpegColorConverterBase.RgbOperator>(componentCount, precision);
                break;
            case JpegColorSpace.Cmyk:
                ValidateOperator<JpegColorConverterBase.CmykOperator>(componentCount, precision);
                break;
            case JpegColorSpace.YCbCr:
                ValidateOperator<JpegColorConverterBase.YCbCrOperator>(componentCount, precision);
                break;
            case JpegColorSpace.Ycck:
                ValidateOperator<JpegColorConverterBase.YccKOperator>(componentCount, precision);
                break;
            case JpegColorSpace.TiffCmyk:
                ValidateOperator<JpegColorConverterBase.TiffCmykOperator>(componentCount, precision);
                break;
            case JpegColorSpace.TiffYccK:
                ValidateOperator<JpegColorConverterBase.TiffYccKOperator>(componentCount, precision);
                break;
            default:
                Assert.Fail($"Unexpected JPEG color space: {colorSpace}.");
                break;
        }
    }

    /// <summary>
    /// Verifies ICC decoding against independently composed color-model and profile conversions.
    /// </summary>
    /// <param name="colorSpace">The JPEG color space.</param>
    /// <param name="componentCount">The number of component planes owned by the color model.</param>
    /// <param name="precision">The JPEG sample precision.</param>
    [Theory]
    [InlineData(JpegColorSpace.Luminance, 1, 8)]
    [InlineData(JpegColorSpace.Luminance, 1, 12)]
    [InlineData(JpegColorSpace.RGB, 3, 8)]
    [InlineData(JpegColorSpace.RGB, 3, 12)]
    [InlineData(JpegColorSpace.YCbCr, 3, 8)]
    [InlineData(JpegColorSpace.YCbCr, 3, 12)]
    [InlineData(JpegColorSpace.Cmyk, 4, 8)]
    [InlineData(JpegColorSpace.Cmyk, 4, 12)]
    [InlineData(JpegColorSpace.Ycck, 4, 8)]
    [InlineData(JpegColorSpace.Ycck, 4, 12)]
    [InlineData(JpegColorSpace.TiffCmyk, 4, 8)]
    [InlineData(JpegColorSpace.TiffCmyk, 4, 12)]
    [InlineData(JpegColorSpace.TiffYccK, 4, 8)]
    [InlineData(JpegColorSpace.TiffYccK, 4, 12)]
    internal void ConvertToRgbWithIccMatchesColorProfileDefinition(JpegColorSpace colorSpace, int componentCount, int precision)
    {
        const int length = 65;
        JpegColorConverterBase.ComponentValues source = CreateRandomValues(length, componentCount, precision);
        JpegColorConverterBase.ComponentValues actual = CreateRandomValues(length, componentCount, precision);
        JpegColorConverterBase converter = JpegColorConverterBase.GetConverter(colorSpace, precision);

        // YccK and CMYK profiles describe the conventional CMYK values produced after JPEG inversion
        // and any YccK model transform. Three-component models use an RGB profile, while grayscale
        // needs a one-channel profile so the profile's declared data space agrees with the Y input.
        IccProfile profile = colorSpace switch
        {
            JpegColorSpace.Luminance => CreateGrayProfile(),
            JpegColorSpace.Cmyk or JpegColorSpace.Ycck or JpegColorSpace.TiffCmyk or JpegColorSpace.TiffYccK
                => TestIccProfiles.GetProfile(TestIccProfiles.Fogra39),
            _ => CompactSrgbV4Profile.Profile,
        };

        ColorConversionOptions options = new()
        {
            SourceIccProfile = profile,
            TargetIccProfile = CompactSrgbV4Profile.Profile,
        };

        // The converter under test gets its own instance, so the reference below uses independently built transforms.
        // The decoder converts each row in place, with one vector for each sample. The test covers all source models in that storage.
        Vector4[] actualRgb = new Vector4[length];
        converter.ConvertToRgb(actual, actualRgb, new ColorProfileConverter(options));
        ColorProfileConverter profileConverter = new(options);
        ColorProfileConverter modelConverter = new();
        float maximumValue = MathF.Pow(2, precision) - 1;
        float chromaShift = (MathF.Ceiling(maximumValue * .5F) / maximumValue) - .5F;
        Rgb[] grayscaleExpected = null;

        if (colorSpace == JpegColorSpace.Luminance)
        {
            // The profile converter has distinct scalar and span entry points. Production converts the complete
            // grayscale row, so the independent reference must exercise that same public span contract.
            Y[] luminance = new Y[length];
            grayscaleExpected = new Rgb[length];

            for (int i = 0; i < length; i++)
            {
                luminance[i] = new Y(source.Component0[i] / maximumValue);
            }

            profileConverter.Convert<Y, Rgb>(luminance, grayscaleExpected);
        }

        for (int i = 0; i < length; i++)
        {
            float c0 = source.Component0[i] / maximumValue;
            float c1 = componentCount >= 2 ? source.Component1[i] / maximumValue : 0;
            float c2 = componentCount >= 3 ? source.Component2[i] / maximumValue : 0;
            float c3 = componentCount == 4 ? source.Component3[i] / maximumValue : 0;
            Rgb expected;

            switch (colorSpace)
            {
                case JpegColorSpace.Luminance:
                    expected = grayscaleExpected[i];
                    break;

                case JpegColorSpace.RGB:
                    expected = profileConverter.Convert<Rgb, Rgb>(new Rgb(c0, c1, c2));
                    break;

                case JpegColorSpace.YCbCr:
                    // The general model uses a normalized 0.5 midpoint. JPEG uses the integer code midpoint.
                    // Keep the adjusted components intact; the value constructor would clip negative chroma.
                    YCbCr ycbcr = YCbCr.FromScaledVector4(new Vector4(c0, c1 - chromaShift, c2 - chromaShift, 0F));
                    Rgb rgb = ycbcr.ToProfileConnectingSpace(modelConverter.Options);

                    // JPEG device RGB is bounded before ICC, including overshoot from the YCbCr matrix.
                    rgb = new Rgb(Vector3.Clamp(rgb.ToScaledVector3(), Vector3.Zero, Vector3.One));
                    expected = profileConverter.Convert<Rgb, Rgb>(rgb);
                    break;

                case JpegColorSpace.Cmyk:
                    expected = profileConverter.Convert<Cmyk, Rgb>(new Cmyk(1F - c0, 1F - c1, 1F - c2, 1F - c3));
                    break;

                case JpegColorSpace.Ycck:
                case JpegColorSpace.TiffYccK:
                    // Decode the chromatic matrix independently, without deriving a new K from its RGB result.
                    YCbCr coded = YCbCr.FromScaledVector4(new Vector4(c0, c1 - chromaShift, c2 - chromaShift, 0F));
                    Rgb device = coded.ToProfileConnectingSpace(modelConverter.Options);
                    Vector4 ink = new(device.ToScaledVector3(), 1F - c3);
                    ink = colorSpace == JpegColorSpace.Ycck ? ink : Vector4.One - ink;
                    expected = profileConverter.Convert<Cmyk, Rgb>(Cmyk.FromScaledVector4(ink));
                    break;

                case JpegColorSpace.TiffCmyk:
                    expected = profileConverter.Convert<Cmyk, Rgb>(new Cmyk(c0, c1, c2, c3));
                    break;

                default:
                    Assert.Fail($"Unexpected JPEG color space: {colorSpace}.");
                    return;
            }

            // Direct model conversion applies only the coding matrix; it must not add a working-space round trip.
            Assert.Equal(expected.R, actualRgb[i].X, ToRgbTolerance);
            Assert.Equal(expected.G, actualRgb[i].Y, ToRgbTolerance);
            Assert.Equal(expected.B, actualRgb[i].Z, ToRgbTolerance);

            // JPEG pixels are opaque. The decoder packs W as alpha for pixel formats that store it.
            Assert.Equal(1F, actualRgb[i].W);
        }
    }

    /// <summary>
    /// Checks ICC encoding against independently composed profile and JPEG model conversions under each SIMD feature set.
    /// </summary>
    /// <param name="precision">The JPEG sample precision.</param>
    [Theory]
    [InlineData(8)]
    [InlineData(12)]
    public void IccEncodingMatchesProfileDefinition(int precision)
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(
            AssertIccEncoding,
            precision,
            HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks fractional source samples, JPEG coding conventions and SIMD tails for each supported color model.
    /// </summary>
    /// <param name="serialized">The JPEG sample precision.</param>
    private static void AssertIccEncoding(string serialized)
    {
        int precision = FeatureTestRunner.Deserialize<int>(serialized);
        float maximumValue = (1 << precision) - 1;
        JpegColorSpace[] spaces =
        [
            JpegColorSpace.Luminance, JpegColorSpace.RGB, JpegColorSpace.YCbCr,
            JpegColorSpace.Cmyk, JpegColorSpace.Ycck, JpegColorSpace.TiffCmyk, JpegColorSpace.TiffYccK
        ];

        // Include black, white, primary colors and fractional samples that an RGB byte intermediate would change.
        Rgb[] colors = [new(0F, 0F, 0F), new(1F, 1F, 1F), new(1F, 0F, 0F), new(0F, 1F, 0F), new(0F, 0F, 1F), new(.123F, .456F, .789F)];
        int[] lengths = [3, 17, 65];

        foreach (JpegColorSpace space in spaces)
        {
            int componentCount = space == JpegColorSpace.Luminance ? 1 : space is JpegColorSpace.RGB or JpegColorSpace.YCbCr ? 3 : 4;
            IccProfile profile = componentCount switch
            {
                1 => CreateGrayProfile(),
                4 => TestIccProfiles.GetProfile(TestIccProfiles.Fogra39),
                _ => TestIccProfiles.GetProfile(TestIccProfiles.RommRgb)
            };

            ColorConversionOptions options = new()
            {
                SourceIccProfile = CompactSrgbV4Profile.Profile,
                TargetIccProfile = profile
            };

            ColorProfileConverter actualConverter = new(options);
            ColorProfileConverter referenceConverter = new(options);
            ColorProfileConverter modelConverter = new();
            JpegColorConverterBase jpegConverter = JpegColorConverterBase.GetConverter(space, precision);

            foreach (int length in lengths)
            {
                Rgb[] source = new Rgb[length];
                Vector4[] expected = new Vector4[length];

                for (int i = 0; i < length; i++)
                {
                    source[i] = colors[i % colors.Length];
                }

                // Build device samples through the public profile API. The assertions below independently apply JPEG scaling and inversion.
                if (componentCount == 1)
                {
                    Y[] luminance = new Y[length];
                    referenceConverter.Convert<Rgb, Y>(source, luminance);

                    for (int i = 0; i < length; i++)
                    {
                        expected[i] = luminance[i].ToScaledVector4();
                    }
                }
                else
                {
                    for (int i = 0; i < length; i++)
                    {
                        if (componentCount == 4)
                        {
                            Cmyk cmyk = referenceConverter.Convert<Rgb, Cmyk>(source[i]);

                            // Keep the ICC device values intact. YCCK changes their coding, not the CMYK separation.
                            expected[i] = cmyk.ToScaledVector4();
                        }
                        else
                        {
                            Rgb rgb = referenceConverter.Convert<Rgb, Rgb>(source[i]);

                            // JPEG cannot store extended RGB. Bound device samples before its YCbCr matrix or direct RGB scaling.
                            rgb = new Rgb(Vector3.Clamp(rgb.ToScaledVector3(), Vector3.Zero, Vector3.One));
                            expected[i] = space == JpegColorSpace.YCbCr
                                ? YCbCr.FromProfileConnectingSpace(modelConverter.Options, in rgb).ToScaledVector4()
                                : rgb.ToScaledVector4();
                        }
                    }
                }

                JpegColorConverterBase.ComponentValues actual = CreateRandomValues(length, componentCount, precision);
                Rgb[] scratch = new Rgb[length];

                // The converter takes straight sRGB vectors and uses their storage for its output.
                Vector4[] vectors = new Vector4[length];
                Rgb.ToScaledVector4(source, vectors);
                jpegConverter.ConvertFromRgb(vectors, actual, actualConverter, scratch);

                bool inverted = space is JpegColorSpace.Cmyk or JpegColorSpace.Ycck;

                for (int i = 0; i < length; i++)
                {
                    Vector4 code = (inverted ? Vector4.One - expected[i] : expected[i]) * maximumValue;
                    if (space is JpegColorSpace.Ycck or JpegColorSpace.TiffYccK)
                    {
                        // Adobe projects CMY ink values; TIFF projects their RGB complements. K comes directly from ICC.
                        Vector4 device = expected[i];
                        Vector3 chromatic = new(device.X, device.Y, device.Z);
                        chromatic = space == JpegColorSpace.Ycck ? chromatic : Vector3.One - chromatic;
                        Rgb matrixInput = new(chromatic);
                        YCbCr matrixOutput = YCbCr.FromProfileConnectingSpace(modelConverter.Options, in matrixInput);
                        code = matrixOutput.ToScaledVector4() * maximumValue;

                        code.W = (inverted ? 1F - device.W : device.W) * maximumValue;
                    }

                    if (space is JpegColorSpace.YCbCr or JpegColorSpace.Ycck or JpegColorSpace.TiffYccK)
                    {
                        // The shared color model centers chroma at 0.5; JPEG uses the integer midpoint.
                        float chromaOffset = MathF.Ceiling(maximumValue * .5F) - (maximumValue * .5F);
                        code.Y += chromaOffset;
                        code.Z += chromaOffset;
                    }

                    Assert.Equal(code.X, actual.Component0[i], FromRgbTolerance);

                    if (componentCount >= 3)
                    {
                        Assert.Equal(code.Y, actual.Component1[i], FromRgbTolerance);
                        Assert.Equal(code.Z, actual.Component2[i], FromRgbTolerance);
                    }

                    if (componentCount == 4)
                    {
                        Assert.Equal(code.W, actual.Component3[i], FromRgbTolerance);
                    }

                    Assert.Equal(colors[i % colors.Length], source[i]);
                }
            }

            // Exercise the matching decode path in the same feature process, including overlapping scratch and RGB output.
            new JpegColorConverterTests().ConvertToRgbWithIccMatchesColorProfileDefinition(space, componentCount, precision);
        }
    }

    /// <summary>
    /// Verifies that the shared converter retains its scalar behavior when hardware intrinsics are disabled.
    /// </summary>
    [Fact]
    public void OperatorTraversalMatchesScalarWithoutHardwareIntrinsics()
        => FeatureTestRunner.RunWithHwIntrinsicsFeature(RunWithoutHardwareIntrinsics, HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Verifies TIFF YccK encoding against the canonical normalized color-profile conversion.
    /// </summary>
    [Fact]
    public void TiffYccKOperatorFromRgbMatchesColorProfileDefinition() => FeatureTestRunner.RunWithHwIntrinsicsFeature(
        AssertTiffYccKFromRgb,
        HwIntrinsics.AllowAll | HwIntrinsics.DisableAVX512F | HwIntrinsics.DisableAVX | HwIntrinsics.DisableHWIntrinsic);

    /// <summary>
    /// Checks TIFF YccK encoding against the established color-profile reference.
    /// </summary>
    private static void AssertTiffYccKFromRgb()
    {
        const int maximumLength = 40;
        const float maximumValue = 255F;
        const float halfValue = 128F;
        float[] rSeed = [0, 255, 255, 0, 0, 127, 32, 240, 0, 255, 255, 0, 0, 127, 32, 240, 0, 255, 64, 192];
        float[] gSeed = [0, 255, 0, 255, 0, 127, 160, 16, 0, 255, 0, 255, 0, 127, 160, 16, 255, 0, 128, 96];
        float[] bSeed = [0, 255, 0, 0, 255, 127, 224, 80, 255, 0, 255, 0, 0, 127, 224, 80, 0, 255, 192, 32];
        float[] r = new float[maximumLength];
        float[] g = new float[maximumLength];
        float[] b = new float[maximumLength];
        JpegColorConverterBase converter = JpegColorConverterBase.GetConverter(JpegColorSpace.TiffYccK, 8);

        // Repeating the color set provides enough lanes to exercise every SIMD width and mixed-width tail.
        rSeed.CopyTo(r, 0);
        rSeed.CopyTo(r, rSeed.Length);
        gSeed.CopyTo(g, 0);
        gSeed.CopyTo(g, gSeed.Length);
        bSeed.CopyTo(b, 0);
        bSeed.CopyTo(b, bSeed.Length);

        ColorProfileConverter reference = new();
        int[] lengths = [1, 3, 4, 7, 8, 15, 16, 31, 32, 40];

        foreach (int length in lengths)
        {
            float[] y = new float[length];
            float[] cb = new float[length];
            float[] cr = new float[length];
            float[] k = new float[length];
            JpegColorConverterBase.ComponentValues values = new(4, y, cb, cr, k);

            converter.ConvertFromRgb(r.AsSpan(0, length), g.AsSpan(0, length), b.AsSpan(0, length), values);

            for (int i = 0; i < length; i++)
            {
                Rgb rgb = new(r[i] / maximumValue, g[i] / maximumValue, b[i] / maximumValue);
                YccK expected = YccK.FromProfileConnectingSpace(reference.Options, in rgb);

                Assert.Equal(expected.Y * maximumValue, y[i], ToRgbTolerance);

                // JPEG centers chroma on the integer midpoint, while the color-profile definition uses exactly 0.5.
                Assert.Equal(halfValue + ((expected.Cb - 0.5F) * maximumValue), cb[i], ToRgbTolerance);
                Assert.Equal(halfValue + ((expected.Cr - 0.5F) * maximumValue), cr[i], ToRgbTolerance);
                Assert.Equal(expected.K * maximumValue, k[i], ToRgbTolerance);
            }
        }
    }

    /// <summary>
    /// Runs the disabled-intrinsics scalar comparison inside the feature-test process.
    /// </summary>
    /// <param name="arg">The unused feature-test argument.</param>
    private static void RunWithoutHardwareIntrinsics(string arg)
        => ValidateOperator<JpegColorConverterBase.YCbCrOperator>(3, 8);

    /// <summary>
    /// Checks one closed operator converter at every scalar and SIMD transition length.
    /// </summary>
    /// <typeparam name="TOperator">The color-model operator under test.</typeparam>
    /// <param name="componentCount">The number of component planes owned by the operator.</param>
    /// <param name="precision">The JPEG sample precision.</param>
    private static void ValidateOperator<TOperator>(int componentCount, int precision)
        where TOperator : struct, JpegColorConverterBase.IJpegColorConverterOperator
    {
        JpegColorConverterBase converter = new JpegColorConverterBase.JpegColorConverter<TOperator>(precision);
        int[] lengths = [1, 3, 4, 7, 8, 15, 16, 31, 32, 40, 63, 64, 127, 128];

        // The lengths are next to the float vector counts (4, 8, 16) and the byte vector counts (16, 32, 64).
        // Thus, the test covers each full width, each mixed-width tail, and the scalar remainder. The lengths 63 and 127 use all widths that are smaller than the row in one call.
        foreach (int length in lengths)
        {
            ValidateConversionToRgb<TOperator>(converter, length, componentCount, precision);
            ValidateConversionFromRgb<TOperator>(converter, length, componentCount, precision);
        }
    }

    /// <summary>
    /// Compares the adaptive component-to-RGB traversal with repeated scalar operator calls.
    /// </summary>
    /// <typeparam name="TOperator">The color-model operator under test.</typeparam>
    /// <param name="converter">The adaptive converter.</param>
    /// <param name="length">The number of samples to convert.</param>
    /// <param name="componentCount">The number of source component planes.</param>
    /// <param name="precision">The JPEG sample precision.</param>
    private static void ValidateConversionToRgb<TOperator>(JpegColorConverterBase converter, int length, int componentCount, int precision)
        where TOperator : struct, JpegColorConverterBase.IJpegColorConverterOperator
    {
        JpegColorConverterBase.ComponentValues expected = CreateRandomValues(length, componentCount, precision);
        JpegColorConverterBase.ComponentValues source = CreateRandomValues(length, componentCount, precision);
        float maximumValue = MathF.Pow(2, precision) - 1;
        float halfValue = MathF.Ceiling(maximumValue * 0.5F);
        float scale = 1F / maximumValue;

        for (int i = 0; i < length; i++)
        {
            ref float c0 = ref expected.Component0[i];
            ref float c1 = ref expected.Component1[i];
            ref float c2 = ref expected.Component2[i];
            float c3 = componentCount == 4 ? expected.Component3[i] : 0;

            TOperator.ConvertToRgb(ref c0, ref c1, ref c2, c3, maximumValue, halfValue, scale);
        }

        byte[] r = new byte[length];
        byte[] g = new byte[length];
        byte[] b = new byte[length];
        converter.ConvertToRgb(source, r, g, b);

        // The scalar and vector operator forms use the same operations, so the converted bytes must be exact.
        CompareBytes(expected.Component0, r);
        CompareBytes(expected.Component1, g);
        CompareBytes(expected.Component2, b);
    }

    /// <summary>
    /// Compares the adaptive RGB-to-component traversal with repeated scalar operator calls.
    /// </summary>
    /// <typeparam name="TOperator">The color-model operator under test.</typeparam>
    /// <param name="converter">The adaptive converter.</param>
    /// <param name="length">The number of samples to convert.</param>
    /// <param name="componentCount">The number of destination component planes.</param>
    /// <param name="precision">The JPEG sample precision.</param>
    private static void ValidateConversionFromRgb<TOperator>(JpegColorConverterBase converter, int length, int componentCount, int precision)
        where TOperator : struct, JpegColorConverterBase.IJpegColorConverterOperator
    {
        JpegColorConverterBase.ComponentValues expected = CreateRandomValues(length, componentCount, precision);
        JpegColorConverterBase.ComponentValues actual = CreateRandomValues(length, componentCount, precision);
        Random random = new(precision);
        float[] r = CreateRandomValues(length, random);
        float[] g = CreateRandomValues(length, random);
        float[] b = CreateRandomValues(length, random);
        float maximumValue = MathF.Pow(2, precision) - 1;
        float halfValue = MathF.Ceiling(maximumValue * 0.5F);
        float scale = 1F / maximumValue;

        for (int i = 0; i < length; i++)
        {
            TOperator.ConvertFromRgb(r[i], g[i], b[i], maximumValue, halfValue, scale, out expected.Component0[i], out float c1, out float c2, out float c3);

            if (componentCount >= 2)
            {
                expected.Component1[i] = c1;
            }

            if (componentCount >= 3)
            {
                expected.Component2[i] = c2;
            }

            if (componentCount == 4)
            {
                expected.Component3[i] = c3;
            }
        }

        converter.ConvertFromRgb(r, g, b, actual);
        CompareSequence(expected.Component0, actual.Component0, FromRgbTolerance);

        if (componentCount >= 2)
        {
            CompareSequence(expected.Component1, actual.Component1, FromRgbTolerance);
        }

        if (componentCount >= 3)
        {
            CompareSequence(expected.Component2, actual.Component2, FromRgbTolerance);
        }

        if (componentCount == 4)
        {
            CompareSequence(expected.Component3, actual.Component3, FromRgbTolerance);
        }
    }

    /// <summary>
    /// Creates deterministic component planes in the configured JPEG sample domain.
    /// </summary>
    /// <param name="length">The number of samples in each plane.</param>
    /// <param name="componentCount">The number of independent component planes.</param>
    /// <param name="precision">The JPEG sample precision and deterministic random seed.</param>
    /// <returns>The generated component planes.</returns>
    private static JpegColorConverterBase.ComponentValues CreateRandomValues(int length, int componentCount, int precision)
    {
        Random random = new(precision);
        float maximumValue = MathF.Pow(2, precision) - 1;
        float[] c0 = CreateRandomValues(length, random, maximumValue);
        float[] c1 = componentCount >= 2 ? CreateRandomValues(length, random, maximumValue) : c0;
        float[] c2 = componentCount >= 3 ? CreateRandomValues(length, random, maximumValue) : c0;
        float[] c3 = componentCount == 4 ? CreateRandomValues(length, random, maximumValue) : [];

        return new JpegColorConverterBase.ComponentValues(componentCount, c0, c1, c2, c3);
    }

    /// <summary>
    /// Creates deterministic RGB samples in ImageSharp's byte-scaled encoder domain.
    /// </summary>
    /// <param name="length">The number of samples.</param>
    /// <param name="random">The deterministic random source.</param>
    /// <returns>The generated samples.</returns>
    private static float[] CreateRandomValues(int length, Random random)
        => CreateRandomValues(length, random, 255F);

    /// <summary>
    /// Creates deterministic samples between zero and the supplied inclusive domain maximum.
    /// </summary>
    /// <param name="length">The number of samples.</param>
    /// <param name="random">The deterministic random source.</param>
    /// <param name="maximumValue">The upper bound of the sample domain.</param>
    /// <returns>The generated samples.</returns>
    private static float[] CreateRandomValues(int length, Random random, float maximumValue)
    {
        float[] values = new float[length];

        for (int i = 0; i < values.Length; i++)
        {
            values[i] = random.NextSingle() * maximumValue;
        }

        return values;
    }

    /// <summary>
    /// Creates an identity-transfer grayscale profile for the one-channel ICC test path.
    /// </summary>
    /// <returns>The grayscale ICC profile.</returns>
    private static IccProfile CreateGrayProfile()
    {
        IccProfileHeader header = new()
        {
            Class = IccProfileClass.InputDevice,
            DataColorSpace = IccColorSpaceType.Gray,
            ProfileConnectionSpace = IccColorSpaceType.CieXyz,
            RenderingIntent = IccRenderingIntent.MediaRelativeColorimetric,
            Version = new IccVersion(4, 3, 0),
        };

        // An empty ICC curve is the standard identity transfer function. Tagging it as GrayTrc gives
        // the profile converter a complete one-channel device-to-PCS path without test-only LUT data.
        IccTagDataEntry[] entries = [new IccCurveTagDataEntry(IccProfileTag.GrayTrc)];
        return new IccProfile(header, entries);
    }

    /// <summary>
    /// Compares one converted sample with an independent definition of its JPEG color model.
    /// </summary>
    /// <param name="colorSpace">The JPEG color space.</param>
    /// <param name="source">The unmodified source component planes.</param>
    /// <param name="r">The converted red byte.</param>
    /// <param name="g">The converted green byte.</param>
    /// <param name="b">The converted blue byte.</param>
    /// <param name="index">The sample index.</param>
    private static void AssertColorModelDefinition(
        JpegColorSpace colorSpace,
        in JpegColorConverterBase.ComponentValues source,
        byte r,
        byte g,
        byte b,
        int index)
    {
        float c0 = source.Component0[index];
        float c1 = source.Component1[index];
        float c2 = source.Component2[index];
        float c3 = 0;
        Rgb expected;

        switch (colorSpace)
        {
            case JpegColorSpace.Luminance:
                float luminance = c0 / MaxColorChannelValue;
                expected = new Rgb(luminance, luminance, luminance);
                break;
            case JpegColorSpace.RGB:
                expected = new Rgb(c0 / MaxColorChannelValue, c1 / MaxColorChannelValue, c2 / MaxColorChannelValue);

                break;
            case JpegColorSpace.Cmyk:
                c3 = source.Component3[index] / MaxColorChannelValue;
                expected = new Rgb(c0 * c3 / MaxColorChannelValue, c1 * c3 / MaxColorChannelValue, c2 * c3 / MaxColorChannelValue);

                break;
            case JpegColorSpace.YCbCr:
                c1 -= 128F;
                c2 -= 128F;

                // JPEG applies the BT.601 matrix in the integer sample domain and rounds before normalization.
                expected = new Rgb(
                    MathF.Round(c0 + (1.402F * c2), MidpointRounding.AwayFromZero) / MaxColorChannelValue,
                    MathF.Round(c0 - (0.344136F * c1) - (0.714136F * c2), MidpointRounding.AwayFromZero) / MaxColorChannelValue,
                    MathF.Round(c0 + (1.772F * c1), MidpointRounding.AwayFromZero) / MaxColorChannelValue);

                break;
            case JpegColorSpace.Ycck:
                c1 -= 128F;
                c2 -= 128F;
                c3 = source.Component3[index] / MaxColorChannelValue;

                // Adobe YccK reconstructs inverted RGB first, then applies the normalized black component.
                expected = new Rgb(
                    (MaxColorChannelValue - MathF.Round(c0 + (1.402F * c2), MidpointRounding.AwayFromZero)) * c3 / MaxColorChannelValue,
                    (MaxColorChannelValue - MathF.Round(c0 - (0.344136F * c1) - (0.714136F * c2), MidpointRounding.AwayFromZero)) * c3 / MaxColorChannelValue,
                    (MaxColorChannelValue - MathF.Round(c0 + (1.772F * c1), MidpointRounding.AwayFromZero)) * c3 / MaxColorChannelValue);

                break;
            default:
                Assert.Fail($"Unexpected JPEG color space: {colorSpace}.");
                return;
        }

        // JPEG reconstruction can give values outside the normalized RGB gamut. The byte conversion saturates these values.
        // Each byte is the rounded value of the scaled color. Thus, the byte is within half a byte step of the definition,
        // plus the model tolerance.
        Rgb clampedExpected = Rgb.Clamp(expected);
        const float byteTolerance = 0.5F + (ColorProfileTolerance * MaxColorChannelValue);

        Assert.True(
            MathF.Abs((clampedExpected.R * MaxColorChannelValue) - r) <= byteTolerance,
            $"Red {clampedExpected.R} and {r} are not equal at index {index}.");
        Assert.True(
            MathF.Abs((clampedExpected.G * MaxColorChannelValue) - g) <= byteTolerance,
            $"Green {clampedExpected.G} and {g} are not equal at index {index}.");
        Assert.True(
            MathF.Abs((clampedExpected.B * MaxColorChannelValue) - b) <= byteTolerance,
            $"Blue {clampedExpected.B} and {b} are not equal at index {index}.");
    }

    /// <summary>
    /// Compares the bytes of normalized colors with the converted bytes.
    /// </summary>
    /// <remarks>
    /// The expected byte is the normalized color times 255, plus one half, truncated and saturated to [0, 255].
    /// This is the documented rule of the byte conversion.
    /// </remarks>
    /// <param name="expected">The expected normalized colors.</param>
    /// <param name="actual">The converted bytes.</param>
    private static void CompareBytes(ReadOnlySpan<float> expected, byte[] actual)
    {
        Assert.Equal(expected.Length, actual.Length);

        for (int i = 0; i < expected.Length; i++)
        {
            float scaled = (expected[i] * MaxColorChannelValue) + 0.5F;
            int expectedByte = scaled <= 0 ? 0 : scaled >= byte.MaxValue ? byte.MaxValue : (int)scaled;
            Assert.Equal(expectedByte, actual[i]);
        }
    }

    /// <summary>
    /// Compares two component planes using an absolute floating-point tolerance.
    /// </summary>
    /// <param name="expected">The scalar reference values.</param>
    /// <param name="actual">The adaptive traversal values.</param>
    /// <param name="tolerance">The maximum permitted absolute difference.</param>
    private static void CompareSequence(ReadOnlySpan<float> expected, ReadOnlySpan<float> actual, float tolerance)
    {
        Assert.Equal(expected.Length, actual.Length);

        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], actual[i], tolerance);
        }
    }
}
