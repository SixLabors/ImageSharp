// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing.Processors.Filters;

namespace SixLabors.ImageSharp.Processing.Processors.Convolution;

/// <summary>
/// Defines a processor that detects edges within an image using two 2D gradient matrices.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
internal class EdgeDetector2DProcessor<TPixel> : ImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly bool grayscale;
    private readonly Convolution2DProcessor<TPixel> convolution;

    /// <summary>
    /// Initializes a new instance of the <see cref="EdgeDetector2DProcessor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="definition">The <see cref="EdgeDetector2DProcessor"/> defining the processor parameters.</param>
    /// <param name="source">The source <see cref="Image{TPixel}"/> for the current processor instance.</param>
    /// <param name="sourceRectangle">The source area to process for the current processor instance.</param>
    public EdgeDetector2DProcessor(
        Configuration configuration,
        EdgeDetector2DProcessor definition,
        Image<TPixel> source,
        Rectangle sourceRectangle)
        : base(configuration, source, sourceRectangle)
    {
        DenseMatrix<float> kernelX = definition.Kernel.KernelX;
        DenseMatrix<float> kernelY = definition.Kernel.KernelY;
        this.grayscale = definition.Grayscale;

        // Build the 2D gradient processor and compacted taps once so multi-frame images do not rebuild Tap[] per frame.
        this.convolution = new Convolution2DProcessor<TPixel>(
            configuration,
            in kernelX,
            in kernelY,
            true,
            source,
            sourceRectangle,
            definition.BorderWrapModeX,
            definition.BorderWrapModeY);
    }

    /// <inheritdoc/>
    protected override void BeforeImageApply()
    {
        using (IImageProcessor<TPixel> opaque = new OpaqueProcessor<TPixel>(this.Configuration, this.Source, this.SourceRectangle))
        {
            opaque.Execute();
        }

        if (this.grayscale)
        {
            new LuminanceBt709Processor(1F).Execute(this.Configuration, this.Source, this.SourceRectangle);
        }

        base.BeforeImageApply();
    }

    /// <inheritdoc />
    protected override void OnFrameApply(ImageFrame<TPixel> source)
        => this.convolution.Apply(source);

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            this.convolution.Dispose();
        }

        base.Dispose(disposing);
    }
}
