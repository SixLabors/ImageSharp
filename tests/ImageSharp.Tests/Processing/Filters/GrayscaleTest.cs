// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Filters;

namespace SixLabors.ImageSharp.Tests.Processing.Filters;

[Trait("Category", "Processors")]
public class GrayscaleTest : BaseImageOperationsExtensionTest
{
    [Fact]
    public void Grayscale_mode_CorrectProcessor()
    {
        this.operations.Grayscale(GrayscaleMode.Bt709);
        this.Verify<GrayscaleBt709Processor>();
    }

    [Fact]
    public void Grayscale_mode_rect_CorrectProcessor()
    {
        this.operations.Grayscale(GrayscaleMode.Bt709, this.rect);
        this.Verify<GrayscaleBt709Processor>(this.rect);
    }

    [Fact]
    public void Grayscale_rect_CorrectProcessor()
    {
        this.operations.Grayscale(this.rect);
        this.Verify<GrayscaleBt709Processor>(this.rect);
    }
}
