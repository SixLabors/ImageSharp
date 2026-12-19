// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Filters;

namespace SixLabors.ImageSharp.Tests.Processing.Filters;

[Trait("Category", "Processors")]
public class BrightnessTest : BaseImageOperationsExtensionTest
{
    [Fact]
    public void Brightness_amount_BrightnessProcessorDefaultsSet()
    {
        this.operations.Brightness(1.5F);
        BrightnessProcessor processor = this.Verify<BrightnessProcessor>();

        Assert.Equal(1.5F, processor.Amount);
    }

    [Fact]
    public void Brightness_amount_rect_BrightnessProcessorDefaultsSet()
    {
        this.operations.Brightness(1.5F, this.rect);
        BrightnessProcessor processor = this.Verify<BrightnessProcessor>(this.rect);

        Assert.Equal(1.5F, processor.Amount);
    }

    [Fact]
    public void Brightness_scaled_vector()
    {
        Image<Rgb24> rgbImage = new(Configuration.Default, 100, 100, new Rgb24(0, 0, 0));

        rgbImage.Mutate(x => x.ApplyProcessor(new BrightnessProcessor(2)));

        Assert.Equal(new Rgb24(0, 0, 0), rgbImage[0, 0]);

        rgbImage = new Image<Rgb24>(Configuration.Default, 100, 100, new Rgb24(10, 10, 10));

        rgbImage.Mutate(x => x.ApplyProcessor(new BrightnessProcessor(2)));

        Assert.Equal(new Rgb24(20, 20, 20), rgbImage[0, 0]);

        // Brightness can exceed the storage range. Color conversion saturates to the finite Half endpoint before packing.
        // The IEEE half values 0xFBFF and 0xF7FF represent -65504 and -32752.
        HalfSingle minimum = new(0xFBFF);
        Image<HalfSingle> halfSingleImage = new(Configuration.Default, 100, 100, minimum);

        halfSingleImage.Mutate(x => x.ApplyProcessor(new BrightnessProcessor(2)));

        Assert.Equal(minimum, halfSingleImage[0, 0]);

        halfSingleImage = new Image<HalfSingle>(Configuration.Default, 100, 100, new HalfSingle(0xF7FF));

        halfSingleImage.Mutate(x => x.ApplyProcessor(new BrightnessProcessor(2)));

        Assert.Equal(minimum, halfSingleImage[0, 0]);
    }
}
