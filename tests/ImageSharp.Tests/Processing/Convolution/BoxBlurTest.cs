// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Convolution;

namespace SixLabors.ImageSharp.Tests.Processing.Convolution;

[Trait("Category", "Processors")]
public class BoxBlurTest : BaseImageOperationsExtensionTest
{
    /// <summary>
    /// Checks the effective radii on two independent axes.
    /// </summary>
    [Fact]
    public void BoxBlur_LimitsTheKernelSize()
    {
        this.operations.BoxBlur(int.MaxValue, 7);
        BoxBlurProcessor processor = this.Verify<BoxBlurProcessor>();

        Assert.Equal(1596, processor.RadiusX);
        Assert.Equal(7, processor.RadiusY);
    }

    [Fact]
    public void BoxBlur_BoxBlurProcessorDefaultsSet()
    {
        this.operations.BoxBlur();
        BoxBlurProcessor processor = this.Verify<BoxBlurProcessor>();

        Assert.Equal(7, processor.RadiusX);
        Assert.Equal(7, processor.RadiusY);
    }

    [Fact]
    public void BoxBlur_amount_BoxBlurProcessorDefaultsSet()
    {
        this.operations.BoxBlur(34);
        BoxBlurProcessor processor = this.Verify<BoxBlurProcessor>();

        Assert.Equal(34, processor.RadiusX);
        Assert.Equal(34, processor.RadiusY);
    }

    [Fact]
    public void BoxBlur_amount_rect_BoxBlurProcessorDefaultsSet()
    {
        this.operations.BoxBlur(this.rect, 5);
        BoxBlurProcessor processor = this.Verify<BoxBlurProcessor>(this.rect);

        Assert.Equal(5, processor.RadiusX);
        Assert.Equal(5, processor.RadiusY);
    }
}
