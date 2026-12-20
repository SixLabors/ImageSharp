// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Filters;

namespace SixLabors.ImageSharp.Tests.Processing.Filters;

[Trait("Category", "Processors")]
public class LuminanceTest : BaseImageOperationsExtensionTest
{
    /// <summary>
    /// Checks that the mask reads RGB multiplied by alpha.
    /// </summary>
    [Fact]
    public void LuminanceMask_CorrectProcessor()
    {
        this.operations.LuminanceMask();
        Assert.True(this.Verify<FilterProcessor>().PremultiplyAlpha);
    }

    /// <summary>
    /// Checks that the mask uses the selected area and the same alpha representation.
    /// </summary>
    [Fact]
    public void LuminanceMask_rect_CorrectProcessor()
    {
        this.operations.LuminanceMask(this.rect);
        Assert.True(this.Verify<FilterProcessor>(this.rect).PremultiplyAlpha);
    }

    [Fact]
    public void Luminance_mode_CorrectProcessor()
    {
        this.operations.Luminance(LuminanceMode.Bt709);
        this.Verify<LuminanceBt709Processor>();
    }

    [Fact]
    public void Luminance_mode_rect_CorrectProcessor()
    {
        this.operations.Luminance(LuminanceMode.Bt709, this.rect);
        this.Verify<LuminanceBt709Processor>(this.rect);
    }

    [Fact]
    public void Luminance_rect_CorrectProcessor()
    {
        this.operations.Luminance(this.rect);
        this.Verify<LuminanceBt709Processor>(this.rect);
    }
}
