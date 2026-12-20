// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.Processing.Processors.Convolution;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

/// <summary>
/// Defines an affine transformation applicable on an <see cref="Image"/>.
/// </summary>
public class AffineTransformProcessor : CloningImageProcessor
{
    private readonly RectangleF sourceRectangle;

    /// <summary>
    /// Initializes a new instance of the <see cref="AffineTransformProcessor"/> class.
    /// </summary>
    /// <param name="sourceRectangle">The area of the source image to transform.</param>
    /// <param name="matrix">The transform matrix.</param>
    /// <param name="sampler">The sampler to perform the transform operation.</param>
    /// <param name="targetDimensions">The target dimensions.</param>
    /// <param name="borderWrapModeX">The wrapping mode for pixels outside the horizontal source bounds.</param>
    /// <param name="borderWrapModeY">The wrapping mode for pixels outside the vertical source bounds.</param>
    public AffineTransformProcessor(
        RectangleF sourceRectangle,
        Matrix3x2 matrix,
        IResampler sampler,
        Size targetDimensions,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
    {
        Guard.NotNull(sampler, nameof(sampler));
        Guard.MustBeValueType(sampler);

        if (TransformUtilities.IsDegenerate(matrix))
        {
            throw new DegenerateTransformException("Matrix is degenerate. Check input values.");
        }

        this.sourceRectangle = sourceRectangle;
        this.Sampler = sampler;
        this.TransformMatrix = matrix;
        this.DestinationSize = targetDimensions;
        this.BorderWrapModeX = borderWrapModeX;
        this.BorderWrapModeY = borderWrapModeY;
    }

    /// <summary>
    /// Gets the sampler to perform interpolation of the transform operation.
    /// </summary>
    public IResampler Sampler { get; }

    /// <summary>
    /// Gets the matrix used to supply the affine transform.
    /// </summary>
    public Matrix3x2 TransformMatrix { get; }

    /// <summary>
    /// Gets the destination size to constrain the transformed image to.
    /// </summary>
    public Size DestinationSize { get; }

    /// <summary>
    /// Gets the wrapping mode for pixels outside the horizontal source bounds.
    /// </summary>
    public BorderWrappingMode BorderWrapModeX { get; }

    /// <summary>
    /// Gets the wrapping mode for pixels outside the vertical source bounds.
    /// </summary>
    public BorderWrappingMode BorderWrapModeY { get; }

    /// <inheritdoc/>
    public override ICloningImageProcessor<TPixel> CreatePixelSpecificCloningProcessor<TPixel>(
        Configuration configuration,
        Image<TPixel> source,
        Rectangle sourceRectangle)
        => new AffineTransformProcessor<TPixel>(
            configuration,
            this,
            source,
            new TransformBounds(this.sourceRectangle, Rectangle.Intersect(sourceRectangle, source.Bounds)));
}
