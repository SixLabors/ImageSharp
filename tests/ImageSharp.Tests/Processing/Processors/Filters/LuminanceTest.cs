// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace SixLabors.ImageSharp.Tests.Processing.Processors.Filters;

[Trait("Category", "Processors")]
[GroupOutput("Filters")]
public class LuminanceTest
{
    public static readonly TheoryData<LuminanceMode> LuminanceModeTypes
        = new()
        {
            LuminanceMode.Bt601,
            LuminanceMode.Bt709
        };

    /// <summary>
    /// Use test patterns over loaded images to save decode time.
    /// </summary>
    /// <typeparam name="TPixel">The pixel type of the image.</typeparam>
    [Theory]
    [WithTestPatternImages(nameof(LuminanceModeTypes), 48, 48, PixelTypes.Rgba32)]
    public void ApplyLuminanceFilter<TPixel>(TestImageProvider<TPixel> provider, LuminanceMode value)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        provider.RunValidatingProcessorTest(x => x.Luminance(value), value);
    }
}
