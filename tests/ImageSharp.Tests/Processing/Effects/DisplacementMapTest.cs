// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Convolution;
using SixLabors.ImageSharp.Processing.Processors.Effects;

namespace SixLabors.ImageSharp.Tests.Processing.Effects;

/// <summary>
/// Tests the <see cref="DisplacementMapExtensions"/> processing extension methods.
/// </summary>
[Trait("Category", "Processors")]
public class DisplacementMapTest : BaseImageOperationsExtensionTest
{
    /// <summary>
    /// Verifies that the uniform-scale overload defaults to <see cref="KnownResamplers.Bicubic"/> and transparent border wrapping.
    /// </summary>
    [Fact]
    public void DisplacementMap_UniformScale_CorrectProcessor()
    {
        using Image<Rgba32> map = new(4, 4);
        this.operations.DisplacementMap(map, 12F, PixelComponent.Red, PixelComponent.Green);
        DisplacementMapProcessor processor = this.Verify<DisplacementMapProcessor>();

        Assert.Same(map, processor.Map);
        Assert.Equal(12F, processor.ScaleX);
        Assert.Equal(12F, processor.ScaleY);
        Assert.Equal(PixelComponent.Red, processor.XComponent);
        Assert.Equal(PixelComponent.Green, processor.YComponent);
        Assert.Equal(Point.Empty, processor.MapLocation);
        Assert.Same(KnownResamplers.Bicubic, processor.Sampler);
        Assert.Equal(BorderWrappingMode.None, processor.BorderWrapModeX);
        Assert.Equal(BorderWrappingMode.None, processor.BorderWrapModeY);
    }

    /// <summary>
    /// Verifies that the uniform-scale resampler overload forwards the explicit resampler.
    /// </summary>
    [Fact]
    public void DisplacementMap_UniformScale_Sampler_CorrectProcessor()
    {
        using Image<Rgba32> map = new(4, 4);
        this.operations.DisplacementMap(map, 12F, PixelComponent.Red, PixelComponent.Green, KnownResamplers.Triangle);
        DisplacementMapProcessor processor = this.Verify<DisplacementMapProcessor>();

        Assert.Same(map, processor.Map);
        Assert.Equal(12F, processor.ScaleX);
        Assert.Equal(12F, processor.ScaleY);
        Assert.Same(KnownResamplers.Triangle, processor.Sampler);
    }

    /// <summary>
    /// Verifies that the per-axis scale overload assigns independent X and Y scales with <see cref="KnownResamplers.Bicubic"/>.
    /// </summary>
    [Fact]
    public void DisplacementMap_PerAxisScale_CorrectProcessor()
    {
        using Image<Rgba32> map = new(4, 4);
        this.operations.DisplacementMap(map, 10F, -6F, PixelComponent.Blue, PixelComponent.Alpha);
        DisplacementMapProcessor processor = this.Verify<DisplacementMapProcessor>();

        Assert.Same(map, processor.Map);
        Assert.Equal(10F, processor.ScaleX);
        Assert.Equal(-6F, processor.ScaleY);
        Assert.Equal(PixelComponent.Blue, processor.XComponent);
        Assert.Equal(PixelComponent.Alpha, processor.YComponent);
        Assert.Equal(Point.Empty, processor.MapLocation);
        Assert.Same(KnownResamplers.Bicubic, processor.Sampler);
        Assert.Equal(BorderWrappingMode.None, processor.BorderWrapModeX);
        Assert.Equal(BorderWrappingMode.None, processor.BorderWrapModeY);
    }

    /// <summary>
    /// Verifies that the per-axis scale resampler overload forwards the explicit resampler.
    /// </summary>
    [Fact]
    public void DisplacementMap_PerAxisScale_Sampler_CorrectProcessor()
    {
        using Image<Rgba32> map = new(4, 4);
        this.operations.DisplacementMap(map, 10F, -6F, PixelComponent.Blue, PixelComponent.Alpha, KnownResamplers.NearestNeighbor);
        DisplacementMapProcessor processor = this.Verify<DisplacementMapProcessor>();

        Assert.Same(map, processor.Map);
        Assert.Equal(10F, processor.ScaleX);
        Assert.Equal(-6F, processor.ScaleY);
        Assert.Same(KnownResamplers.NearestNeighbor, processor.Sampler);
    }

    /// <summary>
    /// Verifies that the border-wrap overload forwards resampler and both border wrapping modes.
    /// </summary>
    [Fact]
    public void DisplacementMap_BorderWrapModes_CorrectProcessor()
    {
        using Image<Rgba32> map = new(4, 4);
        this.operations.DisplacementMap(
            map,
            8F,
            4F,
            PixelComponent.Red,
            PixelComponent.Blue,
            KnownResamplers.Triangle,
            BorderWrappingMode.Repeat,
            BorderWrappingMode.Mirror);

        DisplacementMapProcessor processor = this.Verify<DisplacementMapProcessor>();

        Assert.Same(map, processor.Map);
        Assert.Same(KnownResamplers.Triangle, processor.Sampler);
        Assert.Equal(BorderWrappingMode.Repeat, processor.BorderWrapModeX);
        Assert.Equal(BorderWrappingMode.Mirror, processor.BorderWrapModeY);
    }

    /// <summary>
    /// Verifies that the map-location overload forwards map placement, resampler, and border wrapping modes.
    /// </summary>
    [Fact]
    public void DisplacementMap_MapLocation_CorrectProcessor()
    {
        using Image<Rgba32> map = new(4, 4);
        Point location = new(7, -3);
        this.operations.DisplacementMap(
            map,
            8F,
            4F,
            PixelComponent.Green,
            PixelComponent.Alpha,
            location,
            KnownResamplers.Lanczos3,
            BorderWrappingMode.Wrap,
            BorderWrappingMode.Bounce);

        DisplacementMapProcessor processor = this.Verify<DisplacementMapProcessor>();

        Assert.Same(map, processor.Map);
        Assert.Equal(location, processor.MapLocation);
        Assert.Same(KnownResamplers.Lanczos3, processor.Sampler);
        Assert.Equal(BorderWrappingMode.Wrap, processor.BorderWrapModeX);
        Assert.Equal(BorderWrappingMode.Bounce, processor.BorderWrapModeY);
    }

    /// <summary>
    /// Verifies that the bounded uniform-scale overload forwards the target rectangle.
    /// </summary>
    [Fact]
    public void DisplacementMap_UniformScale_Rect_CorrectProcessor()
    {
        using Image<Rgba32> map = new(4, 4);
        this.operations.DisplacementMap(map, 12F, PixelComponent.Red, PixelComponent.Green, this.rect);
        DisplacementMapProcessor processor = this.Verify<DisplacementMapProcessor>(this.rect);

        Assert.Same(map, processor.Map);
        Assert.Equal(12F, processor.ScaleX);
        Assert.Equal(12F, processor.ScaleY);
        Assert.Same(KnownResamplers.Bicubic, processor.Sampler);
    }

    /// <summary>
    /// Verifies that the bounded uniform-scale resampler overload forwards the explicit resampler and target rectangle.
    /// </summary>
    [Fact]
    public void DisplacementMap_UniformScale_Sampler_Rect_CorrectProcessor()
    {
        using Image<Rgba32> map = new(4, 4);
        this.operations.DisplacementMap(map, 12F, PixelComponent.Red, PixelComponent.Green, KnownResamplers.Triangle, this.rect);
        DisplacementMapProcessor processor = this.Verify<DisplacementMapProcessor>(this.rect);

        Assert.Same(map, processor.Map);
        Assert.Same(KnownResamplers.Triangle, processor.Sampler);
    }

    /// <summary>
    /// Verifies that the bounded per-axis scale overload forwards the target rectangle.
    /// </summary>
    [Fact]
    public void DisplacementMap_PerAxisScale_Rect_CorrectProcessor()
    {
        using Image<Rgba32> map = new(4, 4);
        this.operations.DisplacementMap(map, 10F, -6F, PixelComponent.Blue, PixelComponent.Alpha, this.rect);
        DisplacementMapProcessor processor = this.Verify<DisplacementMapProcessor>(this.rect);

        Assert.Same(map, processor.Map);
        Assert.Equal(10F, processor.ScaleX);
        Assert.Equal(-6F, processor.ScaleY);
        Assert.Same(KnownResamplers.Bicubic, processor.Sampler);
    }

    /// <summary>
    /// Verifies that the bounded per-axis scale resampler overload forwards the explicit resampler and target rectangle.
    /// </summary>
    [Fact]
    public void DisplacementMap_PerAxisScale_Sampler_Rect_CorrectProcessor()
    {
        using Image<Rgba32> map = new(4, 4);
        this.operations.DisplacementMap(map, 10F, -6F, PixelComponent.Blue, PixelComponent.Alpha, KnownResamplers.NearestNeighbor, this.rect);
        DisplacementMapProcessor processor = this.Verify<DisplacementMapProcessor>(this.rect);

        Assert.Same(map, processor.Map);
        Assert.Same(KnownResamplers.NearestNeighbor, processor.Sampler);
    }

    /// <summary>
    /// Verifies that the bounded border-wrap overload forwards resampler, border wrapping modes, and target rectangle.
    /// </summary>
    [Fact]
    public void DisplacementMap_BorderWrapModes_Rect_CorrectProcessor()
    {
        using Image<Rgba32> map = new(4, 4);
        this.operations.DisplacementMap(
            map,
            8F,
            4F,
            PixelComponent.Red,
            PixelComponent.Blue,
            KnownResamplers.Triangle,
            BorderWrappingMode.Repeat,
            BorderWrappingMode.Mirror,
            this.rect);

        DisplacementMapProcessor processor = this.Verify<DisplacementMapProcessor>(this.rect);

        Assert.Same(map, processor.Map);
        Assert.Same(KnownResamplers.Triangle, processor.Sampler);
        Assert.Equal(BorderWrappingMode.Repeat, processor.BorderWrapModeX);
        Assert.Equal(BorderWrappingMode.Mirror, processor.BorderWrapModeY);
    }

    /// <summary>
    /// Verifies that the bounded map-location overload forwards map placement, resampler, border wrapping modes, and target rectangle.
    /// </summary>
    [Fact]
    public void DisplacementMap_MapLocation_Rect_CorrectProcessor()
    {
        using Image<Rgba32> map = new(4, 4);
        Point location = new(5, 9);
        this.operations.DisplacementMap(
            map,
            8F,
            4F,
            PixelComponent.Green,
            PixelComponent.Alpha,
            location,
            KnownResamplers.Lanczos3,
            BorderWrappingMode.Wrap,
            BorderWrappingMode.Bounce,
            this.rect);

        DisplacementMapProcessor processor = this.Verify<DisplacementMapProcessor>(this.rect);

        Assert.Same(map, processor.Map);
        Assert.Equal(location, processor.MapLocation);
        Assert.Same(KnownResamplers.Lanczos3, processor.Sampler);
        Assert.Equal(BorderWrappingMode.Wrap, processor.BorderWrapModeX);
        Assert.Equal(BorderWrappingMode.Bounce, processor.BorderWrapModeY);
    }
}
