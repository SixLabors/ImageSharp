// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors;
using SixLabors.ImageSharp.Processing.Processors.Filters;
using SixLabors.ImageSharp.Tests.TestUtilities;
using Xunit.Sdk;

namespace SixLabors.ImageSharp.Tests.Processing.Filters;

[Trait("Category", "Processors")]
public class ColorBlindnessTest : BaseImageOperationsExtensionTest
{
    public static readonly TheoryData<IXunitSerializable, ColorBlindnessMode> TheoryData = new()
    {
        { new TestType<AchromatomalyProcessor>(), ColorBlindnessMode.Achromatomaly },
        { new TestType<AchromatopsiaProcessor>(), ColorBlindnessMode.Achromatopsia },
        { new TestType<DeuteranomalyProcessor>(), ColorBlindnessMode.Deuteranomaly },
        { new TestType<DeuteranopiaProcessor>(), ColorBlindnessMode.Deuteranopia },
        { new TestType<ProtanomalyProcessor>(), ColorBlindnessMode.Protanomaly },
        { new TestType<ProtanopiaProcessor>(), ColorBlindnessMode.Protanopia },
        { new TestType<TritanomalyProcessor>(), ColorBlindnessMode.Tritanomaly },
        { new TestType<TritanopiaProcessor>(), ColorBlindnessMode.Tritanopia }
    };

    // xUnit infers T from the TestType<T> value in each row.
    // The analyzer cannot infer a type argument from IXunitSerializable, so it reports that the types do not match.
    [Theory]
    [MemberData(nameof(TheoryData))]
#pragma warning disable xUnit1039 // The type argument to theory data is not compatible with the type of the corresponding test method parameter
    public void ColorBlindness_CorrectProcessor<T>(TestType<T> testType, ColorBlindnessMode colorBlindness)
#pragma warning restore xUnit1039 // The type argument to theory data is not compatible with the type of the corresponding test method parameter
        where T : IImageProcessor
    {
        this.operations.ColorBlindness(colorBlindness);
        this.Verify<T>();
    }

    [Theory]
    [MemberData(nameof(TheoryData))]
#pragma warning disable xUnit1039 // The type argument to theory data is not compatible with the type of the corresponding test method parameter
    public void ColorBlindness_rect_CorrectProcessor<T>(TestType<T> testType, ColorBlindnessMode colorBlindness)
#pragma warning restore xUnit1039 // The type argument to theory data is not compatible with the type of the corresponding test method parameter
        where T : IImageProcessor
    {
        this.operations.ColorBlindness(colorBlindness, this.rect);
        this.Verify<T>(this.rect);
    }
}
