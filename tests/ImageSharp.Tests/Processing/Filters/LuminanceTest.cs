// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Filters;

namespace SixLabors.ImageSharp.Tests.Processing.Filters;

[Trait("Category", "Processors")]
public class LuminanceTest : BaseImageOperationsExtensionTest
{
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
