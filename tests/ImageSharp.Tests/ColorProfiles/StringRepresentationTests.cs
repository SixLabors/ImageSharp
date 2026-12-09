// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.ColorProfiles;

namespace SixLabors.ImageSharp.Tests.ColorProfiles;

[Trait("Color", "Conversion")]
public class StringRepresentationTests
{
    private static readonly Vector3 One = new(1);
    private static readonly Vector3 Zero = new(0);
    private static readonly Vector3 Random = new(42.4F, 94.5F, 83.4F);
    private static readonly Vector4 Random4 = new(42.4F, 94.5F, 83.4F, 1);

    public static readonly TheoryData<object, string> TestData = new()
    {
        { new CieLab(Zero), "CieLab(0, 0, 0)" },
        { new CieLch(Zero), "CieLch(0, 0, 0)" },
        { new CieLchuv(Zero), "CieLchuv(0, 0, 0)" },
        { new CieLuv(Zero), "CieLuv(0, 0, 0)" },
        { new CieXyz(Zero), "CieXyz(0, 0, 0)" },
        { new CieXyy(Zero), "CieXyy(0, 0, 0)" },
        { new HunterLab(Zero), "HunterLab(0, 0, 0)" },
        { new Lms(Zero), "Lms(0, 0, 0)" },
        { new Rgb(Zero), "Rgb(0, 0, 0)" },
        { new Hsl(Zero), "Hsl(0, 0, 0)" },
        { new Hsv(Zero), "Hsv(0, 0, 0)" },
        { new YCbCr(Zero), "YCbCr(0, 0, 0)" },
        { new CieLab(One), "CieLab(1, 1, 1)" },
        { new CieLch(One), "CieLch(1, 1, 1)" },
        { new CieLchuv(One), "CieLchuv(1, 1, 1)" },
        { new CieLuv(One), "CieLuv(1, 1, 1)" },
        { new CieXyz(One), "CieXyz(1, 1, 1)" },
        { new CieXyy(One), "CieXyy(1, 1, 1)" },
        { new HunterLab(One), "HunterLab(1, 1, 1)" },
        { new Lms(One), "Lms(1, 1, 1)" },
        { new Rgb(One), "Rgb(1, 1, 1)" },
        { new Hsl(One), "Hsl(1, 1, 1)" },
        { new Hsv(One), "Hsv(1, 1, 1)" },
        { new YCbCr(One), "YCbCr(1, 1, 1)" },
        { new CieXyChromaticityCoordinates(1, 1), "CieXyChromaticityCoordinates(1, 1)" },
        { new CieLab(Random), "CieLab(42.4, 94.5, 83.4)" },
        { new CieLch(Random), "CieLch(42.4, 94.5, 83.4)" },
        { new CieLchuv(Random), "CieLchuv(42.4, 94.5, 83.4)" },
        { new CieLuv(Random), "CieLuv(42.4, 94.5, 83.4)" },
        { new CieXyz(Random), "CieXyz(42.4, 94.5, 83.4)" },
        { new CieXyy(Random), "CieXyy(42.4, 94.5, 83.4)" },
        { new HunterLab(Random), "HunterLab(42.4, 94.5, 83.4)" },
        { new Lms(Random), "Lms(42.4, 94.5, 83.4)" },
        { new Rgb(Random), "Rgb(42.4, 94.5, 83.4)" },
        { Rgb.Clamp(new Rgb(Random)), "Rgb(1, 1, 1)" },
        { new Hsl(Random), "Hsl(42.4, 1, 1)" },           // clamping to 1 is expected
        { new Hsv(Random), "Hsv(42.4, 1, 1)" },           // clamping to 1 is expected
        { new Y(Random.X), "Y(1)" },
        { new YCbCr(Random), "YCbCr(1, 1, 1)" },
        { new YccK(Random4), "YccK(1, 1, 1, 1)" },
        { new Cmyk(Random4), "Cmyk(1, 1, 1, 1)" },
    };

    // The rows hold values of different color types, so the declared type is object and the analyzer cannot prove that they serialize.
    // TestDataSerializer serializes each value, so xUnit discovers each row as a separate test case.
    [Theory]
#pragma warning disable xUnit1045 // Avoid using TheoryData type arguments that might not be serializable
    [MemberData(nameof(TestData))]
#pragma warning restore xUnit1045 // Avoid using TheoryData type arguments that might not be serializable
    public void StringRepresentationsAreCorrect(object color, string text) => Assert.Equal(text, color.ToString());
}
