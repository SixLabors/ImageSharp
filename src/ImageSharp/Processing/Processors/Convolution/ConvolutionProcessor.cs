// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Convolution;

/// <summary>
/// Defines a processor that uses a 2 dimensional matrix to perform convolution against an image.
/// </summary>
public class ConvolutionProcessor : IImageProcessor
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ConvolutionProcessor"/> class.
    /// </summary>
    /// <param name="kernelXY">The 2D convolution kernel.</param>
    /// <param name="preserveAlpha">Whether the original alpha channel is preserved instead of being convolved.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    public ConvolutionProcessor(
        in DenseMatrix<float> kernelXY,
        bool preserveAlpha,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        : this(
            in kernelXY,
            new Point(kernelXY.Columns >> 1, kernelXY.Rows >> 1),
            0F,
            preserveAlpha,
            borderWrapModeX,
            borderWrapModeY)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ConvolutionProcessor"/> class.
    /// </summary>
    /// <param name="kernelXY">The 2D convolution kernel.</param>
    /// <param name="anchor">The zero-based kernel anchor position within <paramref name="kernelXY"/>.</param>
    /// <param name="bias">The scalar bias added to each convolved channel.</param>
    /// <param name="preserveAlpha">Whether the original alpha channel is preserved instead of being convolved.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    public ConvolutionProcessor(
        in DenseMatrix<float> kernelXY,
        Point anchor,
        float bias,
        bool preserveAlpha,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
    {
        Guard.MustBeGreaterThan(kernelXY.Columns, 0, nameof(kernelXY));
        Guard.MustBeGreaterThan(kernelXY.Rows, 0, nameof(kernelXY));
        Guard.MustBeBetweenOrEqualTo(anchor.X, 0, kernelXY.Columns - 1, nameof(anchor));
        Guard.MustBeBetweenOrEqualTo(anchor.Y, 0, kernelXY.Rows - 1, nameof(anchor));
        Guard.IsTrue(float.IsFinite(bias), nameof(bias), "Bias must be finite.");

        this.KernelXY = kernelXY;
        this.Anchor = anchor;
        this.Bias = bias;
        this.PreserveAlpha = preserveAlpha;
        this.BorderWrapModeX = borderWrapModeX;
        this.BorderWrapModeY = borderWrapModeY;
    }

    /// <summary>
    /// Gets the 2D convolution kernel.
    /// </summary>
    public DenseMatrix<float> KernelXY { get; }

    /// <summary>
    /// Gets the zero-based kernel anchor position within <see cref="KernelXY"/>.
    /// </summary>
    public Point Anchor { get; }

    /// <summary>
    /// Gets the scalar bias added to each convolved channel.
    /// </summary>
    public float Bias { get; }

    /// <summary>
    /// Gets a value indicating whether the original alpha channel is preserved instead of being convolved.
    /// </summary>
    public bool PreserveAlpha { get; }

    /// <summary>
    /// Gets a value indicating whether to limit the filter result to the standard color range.
    /// The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// When enabled, alpha stays between zero and one. Each associated color channel
    /// stays between zero and alpha. With <see cref="PreserveAlpha"/>, the filter
    /// limits straight color channels to the range from zero to one.
    /// </remarks>
    public bool ClampOutput { get; init; }

    /// <summary>
    /// Gets the <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.
    /// </summary>
    public BorderWrappingMode BorderWrapModeX { get; }

    /// <summary>
    /// Gets the <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.
    /// </summary>
    public BorderWrappingMode BorderWrapModeY { get; }

    /// <inheritdoc/>
    public IImageProcessor<TPixel> CreatePixelSpecificProcessor<TPixel>(Configuration configuration, Image<TPixel> source, Rectangle sourceRectangle)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (this.KernelXY.TryGetLinearlySeparableComponents(out float[]? kernelX, out float[]? kernelY))
        {
            return new Convolution2PassProcessor<TPixel>(
                configuration,
                kernelX,
                kernelY,
                this.Anchor.X,
                this.Anchor.Y,
                this.Bias,
                this.PreserveAlpha,
                source,
                sourceRectangle,
                this.BorderWrapModeX,
                this.BorderWrapModeY)
            {
                ClampOutput = this.ClampOutput
            };
        }

        return new ConvolutionProcessor<TPixel>(
            configuration,
            this.KernelXY,
            this.Anchor,
            this.Bias,
            this.PreserveAlpha,
            source,
            sourceRectangle,
            this.BorderWrapModeX,
            this.BorderWrapModeY)
        {
            ClampOutput = this.ClampOutput
        };
    }
}
