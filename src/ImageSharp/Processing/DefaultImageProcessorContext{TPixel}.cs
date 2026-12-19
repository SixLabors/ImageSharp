// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Collections.Concurrent;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing.Processors;

namespace SixLabors.ImageSharp.Processing;

/// <summary>
/// Performs processor application operations on the source image
/// </summary>
/// <typeparam name="TPixel">The pixel format</typeparam>
internal class DefaultImageProcessorContext<TPixel> : IInternalImageProcessingContext<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly bool mutate;
    private readonly Image<TPixel> source;
    private ConcurrentDictionary<object, object>? properties;
    private Image<TPixel>? destination;

    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultImageProcessorContext{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behaviour or extending the library.</param>
    /// <param name="source">The source image.</param>
    /// <param name="mutate">Whether to mutate the image.</param>
    public DefaultImageProcessorContext(Configuration configuration, Image<TPixel> source, bool mutate)
    {
        this.Configuration = configuration;
        this.mutate = mutate;
        this.source = source;

        // Mutate acts upon the source image only.
        if (this.mutate)
        {
            this.destination = source;
        }
    }

    /// <inheritdoc/>
    public Configuration Configuration { get; }

    /// <inheritdoc/>
    public IDictionary<object, object> Properties => LazyInitializer.EnsureInitialized(ref this.properties);

    /// <inheritdoc/>
    public Image<TPixel> GetResultImage()
    {
        if (!this.mutate && this.destination is null)
        {
            // With no processors, a clone operation still returns a separate image with the requested configuration.
            this.destination = this.source.Clone(this.Configuration);
        }

        return this.destination!;
    }

    /// <inheritdoc/>
    public Size GetCurrentSize() => this.GetCurrentBounds().Size;

    /// <inheritdoc/>
    public IImageProcessingContext ApplyProcessor(IImageProcessor processor)
        => this.ApplyProcessor(processor, this.GetCurrentBounds());

    /// <inheritdoc/>
    public IImageProcessingContext ApplyProcessor(IImageProcessor processor, Rectangle rectangle)
    {
        // A processor with its own graphics options selects the color space in its factory.
        // A context override here can cause a second copy of the configuration in that factory.
        Configuration effectiveConfiguration = this.Configuration;

        // Only a caller that accessed Properties could have set a context override.
        // Read the existing dictionary so a lookup never creates one.
        if (processor is not IGraphicsOptionsProcessor &&
            Volatile.Read(ref this.properties)?.TryGetValue(typeof(GraphicsOptions), out object? value) == true &&
            value is GraphicsOptions options)
        {
            effectiveConfiguration = this.Configuration.GetCompandingConfiguration(options.Compand);
        }

        if (!this.mutate && this.destination is null)
        {
            // The first cloning processor can create the result directly from the source.
            if (processor is ICloningImageProcessor cloningImageProcessor)
            {
                using ICloningImageProcessor<TPixel> pixelProcessor = cloningImageProcessor.CreatePixelSpecificCloningProcessor(
                    effectiveConfiguration,
                    this.source,
                    rectangle);

                // The temporary override controls pixel calculations. The result and its frames keep the original configuration.
                this.destination = pixelProcessor.CloneAndExecute(this.Configuration);
                return this;
            }

            // An in-place processor needs a separate destination to protect the source.
            this.destination = this.source.Clone(this.Configuration);
        }

        // Standard processing pipeline.
        using (IImageProcessor<TPixel> specificProcessor = processor.CreatePixelSpecificProcessor(effectiveConfiguration, this.destination!, rectangle))
        {
            specificProcessor.Execute();
        }

        return this;
    }

    private Rectangle GetCurrentBounds() => this.destination?.Bounds ?? this.source.Bounds;
}
