// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Effects;

namespace SixLabors.ImageSharp.Tests.Processing.Effects;

/// <summary>
/// Tests the <see cref="LightingExtensions"/> processing extension methods.
/// </summary>
[Trait("Category", "Processors")]
public class LightingTest : BaseImageOperationsExtensionTest
{
    private static readonly DistantLightSource Light = new(45F, 60F);
    private static readonly DiffuseLightingModel Model = new(Color.White, 1.2F);

    /// <summary>
    /// Verifies that the basic overload sets default surface scale and alpha height component.
    /// </summary>
    [Fact]
    public void Light_Defaults_CorrectProcessor()
    {
        this.operations.Light(Light, Model);
        LightingProcessor processor = this.Verify<LightingProcessor>();

        Assert.Same(Light, processor.Light);
        Assert.Same(Model, processor.Model);
        Assert.Equal(1F, processor.SurfaceScale);
        Assert.Equal(PixelComponent.Alpha, processor.HeightComponent);
    }

    /// <summary>
    /// Verifies that the rectangle overload forwards defaults and the target rectangle.
    /// </summary>
    [Fact]
    public void Light_Rect_CorrectProcessor()
    {
        this.operations.Light(Light, Model, this.rect);
        LightingProcessor processor = this.Verify<LightingProcessor>(this.rect);

        Assert.Same(Light, processor.Light);
        Assert.Same(Model, processor.Model);
        Assert.Equal(1F, processor.SurfaceScale);
        Assert.Equal(PixelComponent.Alpha, processor.HeightComponent);
    }

    /// <summary>
    /// Verifies that the surface scale overload configures <see cref="LightingProcessor.SurfaceScale"/>
    /// and defaults to <see cref="PixelComponent.Alpha"/>.
    /// </summary>
    [Fact]
    public void Light_SurfaceScale_CorrectProcessor()
    {
        this.operations.Light(Light, Model, 5.5F);
        LightingProcessor processor = this.Verify<LightingProcessor>();

        Assert.Same(Light, processor.Light);
        Assert.Same(Model, processor.Model);
        Assert.Equal(5.5F, processor.SurfaceScale);
        Assert.Equal(PixelComponent.Alpha, processor.HeightComponent);
    }

    /// <summary>
    /// Verifies that the surface scale and rectangle overload forwards all arguments.
    /// </summary>
    [Fact]
    public void Light_SurfaceScale_Rect_CorrectProcessor()
    {
        this.operations.Light(Light, Model, 5.5F, this.rect);
        LightingProcessor processor = this.Verify<LightingProcessor>(this.rect);

        Assert.Same(Light, processor.Light);
        Assert.Same(Model, processor.Model);
        Assert.Equal(5.5F, processor.SurfaceScale);
        Assert.Equal(PixelComponent.Alpha, processor.HeightComponent);
    }

    /// <summary>
    /// Verifies that the height component overload configures <see cref="LightingProcessor.HeightComponent"/>.
    /// </summary>
    [Fact]
    public void Light_HeightComponent_CorrectProcessor()
    {
        PointLightSource point = new(new Vector3(10F, 20F, 30F));
        SpecularLightingModel specular = new(Color.CornflowerBlue, 0.8F, 16F);

        this.operations.Light(point, specular, 3.25F, PixelComponent.Red);
        LightingProcessor processor = this.Verify<LightingProcessor>();

        Assert.Same(point, processor.Light);
        Assert.Same(specular, processor.Model);
        Assert.Equal(3.25F, processor.SurfaceScale);
        Assert.Equal(PixelComponent.Red, processor.HeightComponent);
    }

    /// <summary>
    /// Verifies that the full overload forwards surface scale, height component, and target rectangle.
    /// </summary>
    [Fact]
    public void Light_HeightComponent_Rect_CorrectProcessor()
    {
        SpotLightSource spot = new(new Vector3(10F, 20F, 30F), new Vector3(50F, 50F, 0F), 4F, 30F);
        SpecularLightingModel specular = new(Color.Gold, 1.5F, 8F);

        this.operations.Light(spot, specular, 2.5F, PixelComponent.Green, this.rect);
        LightingProcessor processor = this.Verify<LightingProcessor>(this.rect);

        Assert.Same(spot, processor.Light);
        Assert.Same(specular, processor.Model);
        Assert.Equal(2.5F, processor.SurfaceScale);
        Assert.Equal(PixelComponent.Green, processor.HeightComponent);
    }
}
