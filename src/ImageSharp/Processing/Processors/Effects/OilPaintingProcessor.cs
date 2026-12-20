// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing.Processors.Histograms;

namespace SixLabors.ImageSharp.Processing.Processors.Effects;

/// <summary>
/// Defines an oil painting effect.
/// </summary>
/// <remarks>The processor limits the brush size to 127 pixels and to the shorter image dimension.</remarks>
public sealed class OilPaintingProcessor : IImageProcessor
{
    /// <summary>
    /// The brush samples half its size plus one pixel on each axis.
    /// A size of 127 limits each histogram to 64 by 64 samples.
    /// </summary>
    private const int MaximumBrushSize = 127;

    /// <summary>
    /// Initializes a new instance of the <see cref="OilPaintingProcessor"/> class.
    /// </summary>
    /// <param name="levels">
    /// The number of intensity levels. Higher values result in a broader range of color intensities forming part of the result image.
    /// The value must be in the range 1 to 65536.
    /// </param>
    /// <param name="brushSize">
    /// The number of neighboring pixels used in calculating each individual pixel value.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="levels"/> is less than 1 or greater than 65536, or <paramref name="brushSize"/> is less than 1.
    /// </exception>
    public OilPaintingProcessor(int levels, int brushSize)
    {
        Guard.MustBeBetweenOrEqualTo(levels, 1, Histogram.MaximumLevels, nameof(levels));
        Guard.MustBeGreaterThan(brushSize, 0, nameof(brushSize));

        this.Levels = levels;
        this.BrushSize = Math.Min(brushSize, MaximumBrushSize);
    }

    /// <summary>
    /// Gets the number of intensity levels.
    /// </summary>
    public int Levels { get; }

    /// <summary>
    /// Gets the brush size.
    /// </summary>
    public int BrushSize { get; }

    /// <inheritdoc />
    public IImageProcessor<TPixel> CreatePixelSpecificProcessor<TPixel>(Configuration configuration, Image<TPixel> source, Rectangle sourceRectangle)
        where TPixel : unmanaged, IPixel<TPixel>
        => new OilPaintingProcessor<TPixel>(configuration, this, source, sourceRectangle);
}
