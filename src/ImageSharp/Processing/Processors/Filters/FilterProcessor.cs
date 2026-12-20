// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Filters;

/// <summary>
/// Defines a free-form color filter by a <see cref="ColorMatrix"/>.
/// </summary>
public class FilterProcessor : IImageProcessor
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FilterProcessor"/> class that transforms straight RGB.
    /// </summary>
    /// <param name="matrix">The color matrix to apply.</param>
    public FilterProcessor(ColorMatrix matrix)
        : this(matrix, false)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="FilterProcessor"/> class.
    /// </summary>
    /// <param name="matrix">The color matrix to apply.</param>
    /// <param name="premultiplyAlpha">
    /// Whether the matrix reads and writes RGB multiplied by alpha.
    /// The image keeps its original pixel format.
    /// </param>
    public FilterProcessor(ColorMatrix matrix, bool premultiplyAlpha)
    {
        this.Matrix = matrix;
        this.PremultiplyAlpha = premultiplyAlpha;
    }

    /// <summary>
    /// Gets the <see cref="ColorMatrix"/> used to apply the image filter.
    /// </summary>
    public ColorMatrix Matrix { get; }

    /// <summary>
    /// Gets a value indicating whether the matrix operates on RGB multiplied by alpha.
    /// The default is <see langword="false"/>.
    /// </summary>
    public bool PremultiplyAlpha { get; }

    /// <inheritdoc />
    public virtual IImageProcessor<TPixel> CreatePixelSpecificProcessor<TPixel>(Configuration configuration, Image<TPixel> source, Rectangle sourceRectangle)
        where TPixel : unmanaged, IPixel<TPixel>
        => new FilterProcessor<TPixel>(configuration, this, source, sourceRectangle);
}
