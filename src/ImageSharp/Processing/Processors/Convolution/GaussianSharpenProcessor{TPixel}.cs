// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Convolution;

/// <summary>
/// Applies Gaussian sharpening (2D unsharp mask) processing to the image.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
internal class GaussianSharpenProcessor<TPixel> : ImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="GaussianSharpenProcessor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="definition">The <see cref="GaussianSharpenProcessor"/> defining the processor parameters.</param>
    /// <param name="source">The source <see cref="Image{TPixel}"/> for the current processor instance.</param>
    /// <param name="sourceRectangle">The source area to process for the current processor instance.</param>
    public GaussianSharpenProcessor(
        Configuration configuration,
        GaussianSharpenProcessor definition,
        Image<TPixel> source,
        Rectangle sourceRectangle)
        : base(configuration, source, sourceRectangle)
    {
        this.Amount = definition.Amount;
        this.BorderWrapModeX = definition.BorderWrapModeX;
        this.BorderWrapModeY = definition.BorderWrapModeY;

        if (definition.Amount == 0F)
        {
            this.KernelX = [];
            this.KernelY = [];
            return;
        }

        this.KernelX = ConvolutionProcessorHelpers.CreateGaussianBlurKernel((definition.RadiusX * 2) + 1, definition.SigmaX);
        this.KernelY = definition.RadiusY == definition.RadiusX && definition.SigmaY == definition.SigmaX
            ? this.KernelX
            : ConvolutionProcessorHelpers.CreateGaussianBlurKernel((definition.RadiusY * 2) + 1, definition.SigmaY);
    }

    /// <summary>
    /// Gets the horizontal 1D Gaussian blur kernel.
    /// </summary>
    public float[] KernelX { get; }

    /// <summary>
    /// Gets the vertical 1D Gaussian blur kernel.
    /// </summary>
    public float[] KernelY { get; }

    /// <summary>
    /// Gets the sharpening strength multiplier.
    /// </summary>
    public float Amount { get; }

    /// <summary>
    /// Gets the <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.
    /// </summary>
    public BorderWrappingMode BorderWrapModeX { get; }

    /// <summary>
    /// Gets the <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.
    /// </summary>
    public BorderWrappingMode BorderWrapModeY { get; }

    /// <inheritdoc/>
    protected override void OnFrameApply(ImageFrame<TPixel> source)
    {
        if (this.Amount == 0F)
        {
            return;
        }

        using Convolution2PassProcessor<TPixel> processor = new(
            this.Configuration,
            this.KernelX,
            this.KernelY,
            this.KernelX.Length >> 1,
            this.KernelY.Length >> 1,
            0F,
            false,
            this.Source,
            this.SourceRectangle,
            this.BorderWrapModeX,
            this.BorderWrapModeY,
            this.Amount);

        processor.Apply(source);
    }
}
