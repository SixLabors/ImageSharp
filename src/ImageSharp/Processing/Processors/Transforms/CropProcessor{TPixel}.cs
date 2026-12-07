// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

/// <summary>
/// Provides methods to allow the cropping of an image.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
internal class CropProcessor<TPixel> : TransformProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly Rectangle cropRectangle;
    private readonly Matrix4x4 transformMatrix;

    /// <summary>
    /// Initializes a new instance of the <see cref="CropProcessor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="definition">The <see cref="CropProcessor"/>.</param>
    /// <param name="source">The source <see cref="Image{TPixel}"/> for the current processor instance.</param>
    /// <param name="sourceRectangle">The source area to process for the current processor instance.</param>
    public CropProcessor(Configuration configuration, CropProcessor definition, Image<TPixel> source, Rectangle sourceRectangle)
        : base(configuration, source, sourceRectangle)
    {
        this.cropRectangle = definition.CropRectangle;

        // Calculate the transform matrix from the crop operation to allow us
        // to update any metadata that represents pixel coordinates in the source image.
        this.transformMatrix = new ProjectiveTransformBuilder()
            .AppendTranslation(new PointF(-this.cropRectangle.X, -this.cropRectangle.Y))
            .BuildMatrix(sourceRectangle);
    }

    /// <inheritdoc/>
    protected override Size GetDestinationSize() => new(this.cropRectangle.Width, this.cropRectangle.Height);

    /// <inheritdoc/>
    protected override Matrix4x4 GetTransformMatrix() => this.transformMatrix;

    /// <inheritdoc/>
    protected override void OnFrameApply(ImageFrame<TPixel> source, ImageFrame<TPixel> destination)
    {
        // The destination has the crop size. A crop of the full frame takes the whole-buffer path of the region copy.
        // Copying is too cheap to benefit from parallelization. The overhead is larger than the work per task. See #3111.
        source.PixelBuffer.GetRegion(this.cropRectangle).CopyTo(destination.PixelBuffer.GetRegion());
    }
}
