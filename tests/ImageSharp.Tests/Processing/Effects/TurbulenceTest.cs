// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Effects;

namespace SixLabors.ImageSharp.Tests.Processing.Effects;

/// <summary>
/// Tests the <see cref="TurbulenceExtensions"/> processing extension methods.
/// </summary>
[Trait("Category", "Processors")]
public class TurbulenceTest : BaseImageOperationsExtensionTest
{
    /// <summary>
    /// Verifies that the uniform base frequency overload sets default turbulence options.
    /// </summary>
    [Fact]
    public void Turbulence_BaseFrequency_CorrectProcessor()
    {
        this.operations.Turbulence(0.05F);
        TurbulenceProcessor processor = this.Verify<TurbulenceProcessor>();

        Assert.Equal(TurbulenceType.Turbulence, processor.Type);
        Assert.Equal(0.05F, processor.BaseFrequencyX);
        Assert.Equal(0.05F, processor.BaseFrequencyY);
        Assert.Equal(1, processor.Octaves);
        Assert.Equal(0, processor.Seed);
        Assert.False(processor.StitchTiles);
        Assert.Equal(PointF.Empty, processor.Offset);
    }

    /// <summary>
    /// Verifies that the uniform base frequency rectangle overload forwards all parameters and the target rectangle.
    /// </summary>
    [Fact]
    public void Turbulence_BaseFrequency_Rect_CorrectProcessor()
    {
        this.operations.Turbulence(0.05F, this.rect);
        TurbulenceProcessor processor = this.Verify<TurbulenceProcessor>(this.rect);

        Assert.Equal(TurbulenceType.Turbulence, processor.Type);
        Assert.Equal(0.05F, processor.BaseFrequencyX);
        Assert.Equal(0.05F, processor.BaseFrequencyY);
        Assert.Equal(1, processor.Octaves);
        Assert.Equal(0, processor.Seed);
        Assert.False(processor.StitchTiles);
        Assert.Equal(PointF.Empty, processor.Offset);
    }

    /// <summary>
    /// Verifies that the uniform base frequency and octaves overload configures the octave count.
    /// </summary>
    [Fact]
    public void Turbulence_BaseFrequency_Octaves_CorrectProcessor()
    {
        this.operations.Turbulence(0.04F, 4);
        TurbulenceProcessor processor = this.Verify<TurbulenceProcessor>();

        Assert.Equal(TurbulenceType.Turbulence, processor.Type);
        Assert.Equal(0.04F, processor.BaseFrequencyX);
        Assert.Equal(0.04F, processor.BaseFrequencyY);
        Assert.Equal(4, processor.Octaves);
        Assert.Equal(0, processor.Seed);
        Assert.False(processor.StitchTiles);
        Assert.Equal(PointF.Empty, processor.Offset);
    }

    /// <summary>
    /// Verifies that the uniform base frequency, octaves, and rectangle overload forwards all parameters and the target rectangle.
    /// </summary>
    [Fact]
    public void Turbulence_BaseFrequency_Octaves_Rect_CorrectProcessor()
    {
        this.operations.Turbulence(0.04F, 4, this.rect);
        TurbulenceProcessor processor = this.Verify<TurbulenceProcessor>(this.rect);

        Assert.Equal(TurbulenceType.Turbulence, processor.Type);
        Assert.Equal(0.04F, processor.BaseFrequencyX);
        Assert.Equal(0.04F, processor.BaseFrequencyY);
        Assert.Equal(4, processor.Octaves);
        Assert.Equal(0, processor.Seed);
        Assert.False(processor.StitchTiles);
        Assert.Equal(PointF.Empty, processor.Offset);
    }

    /// <summary>
    /// Verifies that the type, uniform frequency, octaves, and seed overload configures all parameters.
    /// </summary>
    [Fact]
    public void Turbulence_Type_UniformFrequency_CorrectProcessor()
    {
        this.operations.Turbulence(TurbulenceType.FractalNoise, 0.08F, 3, 42);
        TurbulenceProcessor processor = this.Verify<TurbulenceProcessor>();

        Assert.Equal(TurbulenceType.FractalNoise, processor.Type);
        Assert.Equal(0.08F, processor.BaseFrequencyX);
        Assert.Equal(0.08F, processor.BaseFrequencyY);
        Assert.Equal(3, processor.Octaves);
        Assert.Equal(42, processor.Seed);
        Assert.False(processor.StitchTiles);
        Assert.Equal(PointF.Empty, processor.Offset);
    }

    /// <summary>
    /// Verifies that the type, uniform frequency, octaves, seed, and rectangle overload forwards all parameters and the target rectangle.
    /// </summary>
    [Fact]
    public void Turbulence_Type_UniformFrequency_Rect_CorrectProcessor()
    {
        this.operations.Turbulence(TurbulenceType.FractalNoise, 0.08F, 3, 42, this.rect);
        TurbulenceProcessor processor = this.Verify<TurbulenceProcessor>(this.rect);

        Assert.Equal(TurbulenceType.FractalNoise, processor.Type);
        Assert.Equal(0.08F, processor.BaseFrequencyX);
        Assert.Equal(0.08F, processor.BaseFrequencyY);
        Assert.Equal(3, processor.Octaves);
        Assert.Equal(42, processor.Seed);
        Assert.False(processor.StitchTiles);
        Assert.Equal(PointF.Empty, processor.Offset);
    }

    /// <summary>
    /// Verifies that the per-axis frequency overload assigns independent X and Y frequencies.
    /// </summary>
    [Fact]
    public void Turbulence_PerAxisFrequency_CorrectProcessor()
    {
        this.operations.Turbulence(TurbulenceType.Turbulence, 0.02F, 0.12F, 5, 7);
        TurbulenceProcessor processor = this.Verify<TurbulenceProcessor>();

        Assert.Equal(TurbulenceType.Turbulence, processor.Type);
        Assert.Equal(0.02F, processor.BaseFrequencyX);
        Assert.Equal(0.12F, processor.BaseFrequencyY);
        Assert.Equal(5, processor.Octaves);
        Assert.Equal(7, processor.Seed);
        Assert.False(processor.StitchTiles);
        Assert.Equal(PointF.Empty, processor.Offset);
    }

    /// <summary>
    /// Verifies that the per-axis frequency rectangle overload forwards all parameters and the target rectangle.
    /// </summary>
    [Fact]
    public void Turbulence_PerAxisFrequency_Rect_CorrectProcessor()
    {
        this.operations.Turbulence(TurbulenceType.Turbulence, 0.02F, 0.12F, 5, 7, this.rect);
        TurbulenceProcessor processor = this.Verify<TurbulenceProcessor>(this.rect);

        Assert.Equal(TurbulenceType.Turbulence, processor.Type);
        Assert.Equal(0.02F, processor.BaseFrequencyX);
        Assert.Equal(0.12F, processor.BaseFrequencyY);
        Assert.Equal(5, processor.Octaves);
        Assert.Equal(7, processor.Seed);
        Assert.False(processor.StitchTiles);
        Assert.Equal(PointF.Empty, processor.Offset);
    }

    /// <summary>
    /// Verifies that the stitch-tiles overload forwards <see cref="TurbulenceProcessor.StitchTiles"/>.
    /// </summary>
    [Fact]
    public void Turbulence_StitchTiles_CorrectProcessor()
    {
        this.operations.Turbulence(TurbulenceType.FractalNoise, 0.05F, 0.06F, 4, 13, true);
        TurbulenceProcessor processor = this.Verify<TurbulenceProcessor>();

        Assert.Equal(TurbulenceType.FractalNoise, processor.Type);
        Assert.Equal(0.05F, processor.BaseFrequencyX);
        Assert.Equal(0.06F, processor.BaseFrequencyY);
        Assert.Equal(4, processor.Octaves);
        Assert.Equal(13, processor.Seed);
        Assert.True(processor.StitchTiles);
        Assert.Equal(PointF.Empty, processor.Offset);
    }

    /// <summary>
    /// Verifies that the stitch-tiles rectangle overload forwards all parameters and the target rectangle.
    /// </summary>
    [Fact]
    public void Turbulence_StitchTiles_Rect_CorrectProcessor()
    {
        this.operations.Turbulence(TurbulenceType.FractalNoise, 0.05F, 0.06F, 4, 13, true, this.rect);
        TurbulenceProcessor processor = this.Verify<TurbulenceProcessor>(this.rect);

        Assert.Equal(TurbulenceType.FractalNoise, processor.Type);
        Assert.Equal(0.05F, processor.BaseFrequencyX);
        Assert.Equal(0.06F, processor.BaseFrequencyY);
        Assert.Equal(4, processor.Octaves);
        Assert.Equal(13, processor.Seed);
        Assert.True(processor.StitchTiles);
        Assert.Equal(PointF.Empty, processor.Offset);
    }

    /// <summary>
    /// Verifies that the offset overload forwards <see cref="TurbulenceProcessor.Offset"/>.
    /// </summary>
    [Fact]
    public void Turbulence_Offset_CorrectProcessor()
    {
        PointF offset = new(1.5F, -2.25F);

        this.operations.Turbulence(TurbulenceType.FractalNoise, 0.03F, 0.07F, 6, 99, true, offset);
        TurbulenceProcessor processor = this.Verify<TurbulenceProcessor>();

        Assert.Equal(TurbulenceType.FractalNoise, processor.Type);
        Assert.Equal(0.03F, processor.BaseFrequencyX);
        Assert.Equal(0.07F, processor.BaseFrequencyY);
        Assert.Equal(6, processor.Octaves);
        Assert.Equal(99, processor.Seed);
        Assert.True(processor.StitchTiles);
        Assert.Equal(offset, processor.Offset);
    }

    /// <summary>
    /// Verifies that the offset rectangle overload forwards all parameters and the target rectangle.
    /// </summary>
    [Fact]
    public void Turbulence_Offset_Rect_CorrectProcessor()
    {
        PointF offset = new(1.5F, -2.25F);

        this.operations.Turbulence(TurbulenceType.Turbulence, 0.03F, 0.07F, 6, 99, true, offset, this.rect);
        TurbulenceProcessor processor = this.Verify<TurbulenceProcessor>(this.rect);

        Assert.Equal(TurbulenceType.Turbulence, processor.Type);
        Assert.Equal(0.03F, processor.BaseFrequencyX);
        Assert.Equal(0.07F, processor.BaseFrequencyY);
        Assert.Equal(6, processor.Octaves);
        Assert.Equal(99, processor.Seed);
        Assert.True(processor.StitchTiles);
        Assert.Equal(offset, processor.Offset);
    }
}
