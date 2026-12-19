// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Convolution;

namespace SixLabors.ImageSharp.Tests.Processing.Convolution;

[Trait("Category", "Processors")]
public class GaussianBlurTest : BaseImageOperationsExtensionTest
{
    /// <summary>
    /// Checks the effective sigma and radius for automatic and explicit kernel sizes.
    /// </summary>
    [Fact]
    public void GaussianBlur_LimitsTheKernelSize()
    {
        this.operations.GaussianBlur(float.MaxValue);
        GaussianBlurProcessor processor = this.Verify<GaussianBlurProcessor>();

        Assert.Equal(532F, processor.SigmaX);
        Assert.Equal(1596, processor.RadiusX);

        // A caller can select the radius independently of sigma.
        GaussianBlurProcessor explicitRadius = new(2F, int.MaxValue);
        Assert.Equal(2F, explicitRadius.SigmaX);
        Assert.Equal(1596, explicitRadius.RadiusX);
    }

    [Fact]
    public void GaussianBlur_GaussianBlurProcessorDefaultsSet()
    {
        this.operations.GaussianBlur();
        GaussianBlurProcessor processor = this.Verify<GaussianBlurProcessor>();

        Assert.Equal(3f, processor.SigmaX);
        Assert.Equal(3f, processor.SigmaY);
    }

    [Fact]
    public void GaussianBlur_amount_GaussianBlurProcessorDefaultsSet()
    {
        this.operations.GaussianBlur(0.2f);
        GaussianBlurProcessor processor = this.Verify<GaussianBlurProcessor>();

        Assert.Equal(.2f, processor.SigmaX);
        Assert.Equal(.2f, processor.SigmaY);
    }

    [Fact]
    public void GaussianBlur_amount_rect_GaussianBlurProcessorDefaultsSet()
    {
        this.operations.GaussianBlur(this.rect, 0.6f);
        GaussianBlurProcessor processor = this.Verify<GaussianBlurProcessor>(this.rect);

        Assert.Equal(.6f, processor.SigmaX);
        Assert.Equal(.6f, processor.SigmaY);
    }
}
