// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Filters;

/// <summary>
/// Defines a component transfer filter that maps each unassociated RGBA channel through its own <see cref="ComponentTransferFunction"/>.
/// </summary>
public sealed class ComponentTransferProcessor : IImageProcessor
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ComponentTransferProcessor"/> class with one transfer function applied
    /// to the red, green, and blue channels while leaving alpha unchanged.
    /// </summary>
    /// <param name="rgb">The transfer function applied to the red, green, and blue channels.</param>
    /// <exception cref="ArgumentNullException"><paramref name="rgb"/> is <see langword="null"/>.</exception>
    public ComponentTransferProcessor(ComponentTransferFunction rgb)
        : this(rgb, rgb, rgb, null)
    {
        Guard.NotNull(rgb, nameof(rgb));
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ComponentTransferProcessor"/> class with separate RGB transfer functions
    /// while leaving alpha unchanged.
    /// </summary>
    /// <param name="red">The transfer function applied to the red channel, or <see langword="null"/> to leave it unchanged.</param>
    /// <param name="green">The transfer function applied to the green channel, or <see langword="null"/> to leave it unchanged.</param>
    /// <param name="blue">The transfer function applied to the blue channel, or <see langword="null"/> to leave it unchanged.</param>
    public ComponentTransferProcessor(
        ComponentTransferFunction? red,
        ComponentTransferFunction? green,
        ComponentTransferFunction? blue)
        : this(red, green, blue, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ComponentTransferProcessor"/> class with per-channel RGBA transfer functions.
    /// </summary>
    /// <param name="red">The transfer function applied to the red channel, or <see langword="null"/> to leave it unchanged.</param>
    /// <param name="green">The transfer function applied to the green channel, or <see langword="null"/> to leave it unchanged.</param>
    /// <param name="blue">The transfer function applied to the blue channel, or <see langword="null"/> to leave it unchanged.</param>
    /// <param name="alpha">The transfer function applied to the alpha channel, or <see langword="null"/> to leave it unchanged.</param>
    public ComponentTransferProcessor(
        ComponentTransferFunction? red,
        ComponentTransferFunction? green,
        ComponentTransferFunction? blue,
        ComponentTransferFunction? alpha)
    {
        this.Red = red;
        this.Green = green;
        this.Blue = blue;
        this.Alpha = alpha;
    }

    /// <summary>
    /// Gets the transfer function applied to the red channel, or <see langword="null"/> if unchanged.
    /// </summary>
    public ComponentTransferFunction? Red { get; }

    /// <summary>
    /// Gets the transfer function applied to the green channel, or <see langword="null"/> if unchanged.
    /// </summary>
    public ComponentTransferFunction? Green { get; }

    /// <summary>
    /// Gets the transfer function applied to the blue channel, or <see langword="null"/> if unchanged.
    /// </summary>
    public ComponentTransferFunction? Blue { get; }

    /// <summary>
    /// Gets the transfer function applied to the alpha channel, or <see langword="null"/> if unchanged.
    /// </summary>
    public ComponentTransferFunction? Alpha { get; }

    /// <inheritdoc />
    public IImageProcessor<TPixel> CreatePixelSpecificProcessor<TPixel>(
        Configuration configuration,
        Image<TPixel> source,
        Rectangle sourceRectangle)
        where TPixel : unmanaged, IPixel<TPixel>
        => new ComponentTransferProcessor<TPixel>(configuration, this, source, sourceRectangle);
}
