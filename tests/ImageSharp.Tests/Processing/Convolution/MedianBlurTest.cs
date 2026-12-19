// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Convolution;

namespace SixLabors.ImageSharp.Tests.Processing.Convolution;

[Trait("Category", "Processors")]
public class MedianBlurTest : BaseImageOperationsExtensionTest
{
    /// <summary>
    /// Checks the maximum size of the median window.
    /// </summary>
    [Fact]
    public void MedianBlur_LimitsTheRadius()
    {
        this.operations.MedianBlur(int.MaxValue, false);
        MedianBlurProcessor processor = this.Verify<MedianBlurProcessor>();

        Assert.Equal(31, processor.Radius);
    }

    [Fact]
    public void Median_radius_MedianProcessorDefaultsSet()
    {
        this.operations.MedianBlur(3, true);
        MedianBlurProcessor processor = this.Verify<MedianBlurProcessor>();

        Assert.Equal(3, processor.Radius);
        Assert.True(processor.PreserveAlpha);
    }

    [Fact]
    public void Median_radius_rect_MedianProcessorDefaultsSet()
    {
        this.operations.MedianBlur(this.rect, 5, false);
        MedianBlurProcessor processor = this.Verify<MedianBlurProcessor>(this.rect);

        Assert.Equal(5, processor.Radius);
        Assert.False(processor.PreserveAlpha);
    }
}
