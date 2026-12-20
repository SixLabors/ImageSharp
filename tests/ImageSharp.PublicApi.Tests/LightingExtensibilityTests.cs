// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.ColorProfiles.Companding;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Effects;

namespace SixLabors.ImageSharp.PublicApi.Tests;

/// <summary>
/// Verifies that external code can subclass and apply <see cref="LightSource"/> and <see cref="LightingModel"/>
/// outside the ImageSharp assembly.
/// </summary>
public class LightingExtensibilityTests
{
    /// <summary>
    /// Verifies that an external scalar-only <see cref="LightSource"/> subclass executes through the base span loop.
    /// </summary>
    [Fact]
    public void ScalarLightSourceCanBeSubclassedExternally()
    {
        ExternalScalarLightSource light = new();
        DiffuseLightingModel model = new(Color.White, 1F);
        using Image<Rgba32> image = new(2, 1, new Rgba32(0, 0, 0, 255));

        image.Mutate(x => x.Light(light, model));

        Assert.True(light.WasInvoked);
        Assert.Equal(new Rgba32(128, 128, 128, 255), image[0, 0]);
        Assert.Equal(new Rgba32(128, 128, 128, 255), image[1, 0]);
    }

    /// <summary>
    /// Verifies that an external <see cref="LightSource"/> subclass can override
    /// <see cref="LightSource.GetLight(ReadOnlySpan{Vector3}, Span{Vector4})"/>.
    /// </summary>
    [Fact]
    public void SpanLightSourceCanBeSubclassedExternally()
    {
        ExternalSpanLightSource light = new();
        DiffuseLightingModel model = new(Color.White, 1F);
        using Image<Rgba32> image = new(2, 1, new Rgba32(0, 0, 0, 255));

        image.Mutate(x => x.Light(light, model));

        Assert.True(light.SpanOverrideInvoked);
        Assert.Equal(new Rgba32(64, 64, 64, 255), image[0, 0]);
        Assert.Equal(new Rgba32(64, 64, 64, 255), image[1, 0]);
    }

    /// <summary>
    /// Verifies that an external scalar-only <see cref="LightingModel"/> subclass executes through the base span loop.
    /// </summary>
    [Fact]
    public void ScalarLightingModelCanBeSubclassedExternally()
    {
        DistantLightSource light = new(Vector3.UnitZ);
        ExternalScalarLightingModel model = new();
        using Image<Rgba32> image = new(2, 1, new Rgba32(0, 0, 0, 255));

        image.Mutate(x => x.Light(light, model));

        Assert.True(model.WasInvoked);
        Assert.Equal(new Rgba32(51, 102, 204, 255), image[0, 0]);
        Assert.Equal(new Rgba32(51, 102, 204, 255), image[1, 0]);
    }

    /// <summary>
    /// Verifies that an external <see cref="LightingModel"/> subclass can override
    /// <see cref="LightingModel.Shade(ReadOnlySpan{Vector3}, ReadOnlySpan{Vector4}, Span{Vector4})"/>.
    /// </summary>
    [Fact]
    public void SpanLightingModelCanBeSubclassedExternally()
    {
        DistantLightSource light = new(Vector3.UnitZ);
        ExternalSpanLightingModel model = new();
        using Image<Rgba32> image = new(2, 1, new Rgba32(0, 0, 0, 255));

        image.Mutate(x => x.Light(light, model));

        Assert.True(model.SpanOverrideInvoked);
        Assert.Equal(new Rgba32(204, 102, 51, 255), image[0, 0]);
        Assert.Equal(new Rgba32(204, 102, 51, 255), image[1, 0]);

        // A model with encoded constants can prepare a different instance for linear RGB.
        image[0, 0] = new Rgba32(0, 0, 0, 255);
        image.Mutate(x => x.SetGraphicsOptions(options => options.Compand = true).Light(light, model));
        Assert.Equal(new Rgba32(204, 102, 51, 255), image[0, 0]);
    }

    /// <summary>
    /// External <see cref="LightSource"/> subclass that overrides only scalar <see cref="GetLight(Vector3)"/>.
    /// </summary>
    private sealed class ExternalScalarLightSource : LightSource
    {
        /// <summary>
        /// Gets a value indicating whether <see cref="GetLight(Vector3)"/> ran.
        /// </summary>
        public bool WasInvoked { get; private set; }

        /// <inheritdoc />
        public override Vector4 GetLight(Vector3 surfacePosition)
        {
            this.WasInvoked = true;
            return new Vector4(0F, 0F, 1F, 0.5F);
        }
    }

    /// <summary>
    /// External <see cref="LightSource"/> subclass that overrides bulk <see cref="GetLight(ReadOnlySpan{Vector3}, Span{Vector4})"/>.
    /// </summary>
    private sealed class ExternalSpanLightSource : LightSource
    {
        /// <summary>
        /// Gets a value indicating whether <see cref="GetLight(ReadOnlySpan{Vector3}, Span{Vector4})"/> ran.
        /// </summary>
        public bool SpanOverrideInvoked { get; private set; }

        /// <inheritdoc />
        public override Vector4 GetLight(Vector3 surfacePosition)
            => new(0F, 0F, 1F, 0.25F);

        /// <inheritdoc />
        public override void GetLight(ReadOnlySpan<Vector3> surfacePositions, Span<Vector4> destination)
        {
            this.SpanOverrideInvoked = true;
            destination[..surfacePositions.Length].Fill(new Vector4(0F, 0F, 1F, 0.25F));
        }
    }

    /// <summary>
    /// External <see cref="LightingModel"/> subclass that overrides only scalar <see cref="Shade(Vector3, Vector4)"/>.
    /// </summary>
    private sealed class ExternalScalarLightingModel : LightingModel
    {
        /// <summary>
        /// Gets a value indicating whether <see cref="Shade(Vector3, Vector4)"/> ran.
        /// </summary>
        public bool WasInvoked { get; private set; }

        /// <inheritdoc />
        public override Vector4 Shade(Vector3 normal, Vector4 light)
        {
            this.WasInvoked = true;
            float dot = MathF.Max(0F, Vector3.Dot(normal, new Vector3(light.X, light.Y, light.Z))) * light.W;
            return new Vector4(0.2F * dot, 0.4F * dot, 0.8F * dot, 1F);
        }
    }

    /// <summary>
    /// External <see cref="LightingModel"/> subclass that overrides bulk <see cref="Shade(ReadOnlySpan{Vector3}, ReadOnlySpan{Vector4}, Span{Vector4})"/>.
    /// </summary>
    private sealed class ExternalSpanLightingModel : LightingModel
    {
        /// <summary>
        /// Gets a value indicating whether <see cref="Shade(ReadOnlySpan{Vector3}, ReadOnlySpan{Vector4}, Span{Vector4})"/> ran.
        /// </summary>
        public bool SpanOverrideInvoked { get; private set; }

        /// <summary>
        /// Gets the light color in the space used by this instance.
        /// </summary>
        private Vector4 Color { get; init; } = new(0.8F, 0.4F, 0.2F, 1F);

        /// <inheritdoc />
        protected override LightingModel ToLinearRgb()
            => new ExternalSpanLightingModel { Color = SRgbCompanding.Expand(this.Color) };

        /// <inheritdoc />
        public override Vector4 Shade(Vector3 normal, Vector4 light) => this.Color;

        /// <inheritdoc />
        public override void Shade(ReadOnlySpan<Vector3> normals, ReadOnlySpan<Vector4> lights, Span<Vector4> destination)
        {
            this.SpanOverrideInvoked = true;
            destination[..normals.Length].Fill(this.Color);
        }
    }
}
