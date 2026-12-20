// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors;

/// <summary>
/// Provides a base class for processors that write the result to a separate image.
/// The destination can have different dimensions from the source.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
public abstract class CloningImageProcessor<TPixel> : ICloningImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CloningImageProcessor{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="source">The source <see cref="Image{TPixel}"/> for the current processor instance.</param>
    /// <param name="sourceRectangle">The source area to process for the current processor instance.</param>
    protected CloningImageProcessor(Configuration configuration, Image<TPixel> source, Rectangle sourceRectangle)
    {
        this.Configuration = configuration;
        this.Source = source;
        this.SourceRectangle = sourceRectangle;
    }

    /// <summary>
    /// Gets The source <see cref="Image{TPixel}"/> for the current processor instance.
    /// </summary>
    protected Image<TPixel> Source { get; }

    /// <summary>
    /// Gets The source area to process for the current processor instance.
    /// </summary>
    protected Rectangle SourceRectangle { get; }

    /// <summary>
    /// Gets the configuration for pixel calculations. It can differ from the configuration of the result image.
    /// </summary>
    protected Configuration Configuration { get; }

    /// <inheritdoc/>
    public Image<TPixel> CloneAndExecute(Configuration targetConfiguration)
    {
        Image<TPixel> clone = this.CreateTarget(targetConfiguration);
        try
        {
            this.CheckFrameCount(this.Source, clone);

            this.BeforeImageApply(clone);

            for (int i = 0; i < this.Source.Frames.Count; i++)
            {
                ImageFrame<TPixel> sourceFrame = this.Source.Frames[i];
                ImageFrame<TPixel> clonedFrame = clone.Frames[i];

                this.BeforeFrameApply(sourceFrame, clonedFrame);
                this.OnFrameApply(sourceFrame, clonedFrame);
                this.AfterFrameApply(sourceFrame, clonedFrame);
            }

            this.AfterImageApply(clone);

            return clone;
        }
        catch
        {
            // Ownership transfers to the caller only after all processor hooks succeed.
            clone.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    void IImageProcessor<TPixel>.Execute()
    {
        // A transform can change the frame size. Release the temporary frames after the swap.
        using Image<TPixel> clone = this.CloneAndExecute(this.Configuration);
        this.CheckFrameCount(this.Source, clone);
        this.Source.SwapOrCopyPixelsBuffersFrom(clone);
        this.Source.CopyMetadataFrom(clone);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        this.Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Gets the size of the destination image.
    /// </summary>
    /// <returns>The <see cref="Size"/>.</returns>
    protected abstract Size GetDestinationSize();

    /// <summary>
    /// This method is called before the process is applied to prepare the processor.
    /// </summary>
    /// <param name="destination">The cloned/destination image. Cannot be null.</param>
    protected virtual void BeforeImageApply(Image<TPixel> destination)
    {
    }

    /// <summary>
    /// This method is called before the process is applied to prepare the processor.
    /// </summary>
    /// <param name="source">The source image. Cannot be null.</param>
    /// <param name="destination">The cloned/destination image. Cannot be null.</param>
    protected virtual void BeforeFrameApply(ImageFrame<TPixel> source, ImageFrame<TPixel> destination)
    {
    }

    /// <summary>
    /// Applies the process to the specified portion of the specified <see cref="ImageFrame{TPixel}" /> at the specified location
    /// and with the specified size.
    /// </summary>
    /// <param name="source">The source image. Cannot be null.</param>
    /// <param name="destination">The cloned/destination image. Cannot be null.</param>
    protected abstract void OnFrameApply(ImageFrame<TPixel> source, ImageFrame<TPixel> destination);

    /// <summary>
    /// This method is called after the process is applied to prepare the processor.
    /// </summary>
    /// <param name="source">The source image. Cannot be null.</param>
    /// <param name="destination">The cloned/destination image. Cannot be null.</param>
    protected virtual void AfterFrameApply(ImageFrame<TPixel> source, ImageFrame<TPixel> destination)
        => destination.Metadata.AfterFrameApply(source, destination, Matrix4x4.Identity);

    /// <summary>
    /// This method is called after the process is applied to prepare the processor.
    /// </summary>
    /// <param name="destination">The cloned/destination image. Cannot be null.</param>
    protected virtual void AfterImageApply(Image<TPixel> destination)
        => destination.Metadata.AfterImageApply(destination, Matrix4x4.Identity);

    /// <summary>
    /// Disposes the object and frees resources for the Garbage Collector.
    /// </summary>
    /// <param name="disposing">Whether to dispose managed and unmanaged objects.</param>
    protected virtual void Dispose(bool disposing)
    {
    }

    /// <summary>
    /// Creates the destination and copies the source metadata.
    /// </summary>
    /// <param name="targetConfiguration">The configuration for both the image and its frames.</param>
    /// <returns>The empty destination image.</returns>
    private Image<TPixel> CreateTarget(Configuration targetConfiguration)
    {
        Image<TPixel> source = this.Source;
        Size destinationSize = this.GetDestinationSize();

        // If the canvas size changes, even an in-place operation needs new frames.
        ImageFrame<TPixel>[] destinationFrames = new ImageFrame<TPixel>[source.Frames.Count];
        try
        {
            for (int i = 0; i < destinationFrames.Length; i++)
            {
                destinationFrames[i] = new ImageFrame<TPixel>(
                    targetConfiguration,
                    destinationSize.Width,
                    destinationSize.Height,
                    source.Frames[i].Metadata.DeepClone());
            }

            // The array already contains the root frame. This constructor takes ownership of all frames.
            return new Image<TPixel>(targetConfiguration, source.Metadata.DeepClone(), destinationFrames);
        }
        catch
        {
            // The image takes ownership only when its constructor succeeds.
            foreach (ImageFrame<TPixel> frame in destinationFrames)
            {
                frame?.Dispose();
            }

            throw;
        }
    }

    private void CheckFrameCount(Image<TPixel> a, Image<TPixel> b)
    {
        if (a.Frames.Count != b.Frames.Count)
        {
            throw new ImageProcessingException(
                $"An error occurred when processing the image using {this.GetType().Name}. The processor changed the number of frames.");
        }
    }
}
