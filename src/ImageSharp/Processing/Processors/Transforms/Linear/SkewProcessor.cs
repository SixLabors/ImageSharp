// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.Processing.Processors.Convolution;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

/// <summary>
/// Defines a skew transformation applicable to an <see cref="Image"/>.
/// </summary>
public sealed class SkewProcessor : AffineTransformProcessor
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SkewProcessor"/> class.
    /// </summary>
    /// <param name="degreesX">The angle in degrees to perform the skew along the x-axis.</param>
    /// <param name="degreesY">The angle in degrees to perform the skew along the y-axis.</param>
    /// <param name="sourceSize">The source image size</param>
    public SkewProcessor(float degreesX, float degreesY, Size sourceSize)
        : this(degreesX, degreesY, KnownResamplers.Bicubic, sourceSize)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SkewProcessor"/> class.
    /// </summary>
    /// <param name="degreesX">The angle in degrees to perform the skew along the x-axis.</param>
    /// <param name="degreesY">The angle in degrees to perform the skew along the y-axis.</param>
    /// <param name="sampler">The sampler to perform the skew operation.</param>
    /// <param name="sourceSize">The source image size</param>
    public SkewProcessor(float degreesX, float degreesY, IResampler sampler, Size sourceSize)
        : this(
             TransformUtilities.CreateSkewTransformMatrixDegrees(degreesX, degreesY, sourceSize),
             sampler,
             sourceSize)
    {
        this.DegreesX = degreesX;
        this.DegreesY = degreesY;
    }

    // Helper constructor:
    private SkewProcessor(Matrix3x2 skewMatrix, IResampler sampler, Size sourceSize)
        : base(
            new Rectangle(Point.Empty, sourceSize),
            skewMatrix,
            sampler,
            TransformUtilities.GetTransformedCanvasSize(skewMatrix, sourceSize),
            BorderWrappingMode.None,
            BorderWrappingMode.None)
    {
    }

    /// <summary>
    /// Gets the angle of rotation along the x-axis in degrees.
    /// </summary>
    public float DegreesX { get; }

    /// <summary>
    /// Gets the angle of rotation along the y-axis in degrees.
    /// </summary>
    public float DegreesY { get; }
}
