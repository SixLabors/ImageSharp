// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Filters;

namespace SixLabors.ImageSharp.Tests.Processing.Filters;

/// <summary>
/// Tests the <see cref="ComponentTransferExtensions"/> processing extension methods.
/// </summary>
[Trait("Category", "Processors")]
public class ComponentTransferTest : BaseImageOperationsExtensionTest
{
    private static readonly LinearComponentTransferFunction Red = new(2F, 0F);
    private static readonly GammaComponentTransferFunction Green = new(1F, 2F, 0F);
    private static readonly TableComponentTransferFunction Blue = new([0F, 1F]);
    private static readonly DiscreteComponentTransferFunction Alpha = new([1F, 0F]);

    /// <summary>
    /// Verifies that the shared RGB overload creates a processor that assigns the function to R, G, and B and leaves Alpha null.
    /// </summary>
    [Fact]
    public void ComponentTransfer_Rgb_CorrectProcessor()
    {
        this.operations.ComponentTransfer(Red);
        ComponentTransferProcessor processor = this.Verify<ComponentTransferProcessor>();

        Assert.Same(Red, processor.Red);
        Assert.Same(Red, processor.Green);
        Assert.Same(Red, processor.Blue);
        Assert.Null(processor.Alpha);
    }

    /// <summary>
    /// Verifies that the bounded shared RGB overload forwards the target rectangle to the processor.
    /// </summary>
    [Fact]
    public void ComponentTransfer_Rgb_Rect_CorrectProcessor()
    {
        this.operations.ComponentTransfer(Red, this.rect);
        ComponentTransferProcessor processor = this.Verify<ComponentTransferProcessor>(this.rect);

        Assert.Same(Red, processor.Red);
        Assert.Same(Red, processor.Green);
        Assert.Same(Red, processor.Blue);
        Assert.Null(processor.Alpha);
    }

    /// <summary>
    /// Verifies that a null function argument to the shared RGB overload throws <see cref="ArgumentNullException"/>.
    /// </summary>
    [Fact]
    public void ComponentTransfer_Rgb_Null_Throws()
        => Assert.Throws<ArgumentNullException>(() => this.operations.ComponentTransfer(null));

    /// <summary>
    /// Verifies that the per-channel RGB overload assigns each function to its channel and leaves Alpha null.
    /// </summary>
    [Fact]
    public void ComponentTransfer_PerChannelRgb_CorrectProcessor()
    {
        this.operations.ComponentTransfer(Red, Green, Blue);
        ComponentTransferProcessor processor = this.Verify<ComponentTransferProcessor>();

        Assert.Same(Red, processor.Red);
        Assert.Same(Green, processor.Green);
        Assert.Same(Blue, processor.Blue);
        Assert.Null(processor.Alpha);
    }

    /// <summary>
    /// Verifies that the bounded per-channel RGB overload forwards the target rectangle to the processor.
    /// </summary>
    [Fact]
    public void ComponentTransfer_PerChannelRgb_Rect_CorrectProcessor()
    {
        this.operations.ComponentTransfer(Red, Green, Blue, this.rect);
        ComponentTransferProcessor processor = this.Verify<ComponentTransferProcessor>(this.rect);

        Assert.Same(Red, processor.Red);
        Assert.Same(Green, processor.Green);
        Assert.Same(Blue, processor.Blue);
        Assert.Null(processor.Alpha);
    }

    /// <summary>
    /// Verifies that the per-channel RGBA overload assigns all four channel functions.
    /// </summary>
    [Fact]
    public void ComponentTransfer_PerChannelRgba_CorrectProcessor()
    {
        this.operations.ComponentTransfer(Red, Green, Blue, Alpha);
        ComponentTransferProcessor processor = this.Verify<ComponentTransferProcessor>();

        Assert.Same(Red, processor.Red);
        Assert.Same(Green, processor.Green);
        Assert.Same(Blue, processor.Blue);
        Assert.Same(Alpha, processor.Alpha);
    }

    /// <summary>
    /// Verifies that the bounded per-channel RGBA overload forwards the target rectangle to the processor.
    /// </summary>
    [Fact]
    public void ComponentTransfer_PerChannelRgba_Rect_CorrectProcessor()
    {
        this.operations.ComponentTransfer(Red, Green, Blue, Alpha, this.rect);
        ComponentTransferProcessor processor = this.Verify<ComponentTransferProcessor>(this.rect);

        Assert.Same(Red, processor.Red);
        Assert.Same(Green, processor.Green);
        Assert.Same(Blue, processor.Blue);
        Assert.Same(Alpha, processor.Alpha);
    }
}
