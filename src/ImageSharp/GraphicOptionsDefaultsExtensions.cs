// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing;

namespace SixLabors.ImageSharp;

/// <summary>
/// Adds extensions that allow the processing of images to the <see cref="Image{TPixel}"/> type.
/// </summary>
public static class GraphicOptionsDefaultsExtensions
{
    /// <summary>
    /// Sets the default options against the image processing context.
    /// </summary>
    /// <param name="context">The image processing context to store default against.</param>
    /// <param name="optionsBuilder">The action to update instance of the default options used.</param>
    /// <returns>The passed in <paramref name="context"/> to allow chaining.</returns>
    public static IImageProcessingContext SetGraphicsOptions(this IImageProcessingContext context, Action<GraphicsOptions> optionsBuilder)
    {
        GraphicsOptions cloned = context.GetGraphicsOptions().DeepClone();
        optionsBuilder(cloned);
        context.Properties[typeof(GraphicsOptions)] = cloned;
        return context;
    }

    /// <summary>
    /// Sets the default options against the configuration.
    /// </summary>
    /// <param name="configuration">The configuration to store default against.</param>
    /// <param name="optionsBuilder">The default options to use.</param>
    public static void SetGraphicsOptions(this Configuration configuration, Action<GraphicsOptions> optionsBuilder)
    {
        GraphicsOptions cloned = configuration.GetGraphicsOptions().DeepClone();
        optionsBuilder(cloned);
        configuration.SetGraphicsOptions(cloned);
    }

    /// <summary>
    /// Sets the default options against the image processing context.
    /// </summary>
    /// <param name="context">The image processing context to store default against.</param>
    /// <param name="options">The default options to use.</param>
    /// <returns>The passed in <paramref name="context"/> to allow chaining.</returns>
    public static IImageProcessingContext SetGraphicsOptions(this IImageProcessingContext context, GraphicsOptions options)
    {
        context.Properties[typeof(GraphicsOptions)] = options;
        return context;
    }

    /// <summary>
    /// Sets the default options against the configuration.
    /// </summary>
    /// <param name="configuration">The configuration to store default against.</param>
    /// <param name="options">The default options to use.</param>
    public static void SetGraphicsOptions(this Configuration configuration, GraphicsOptions options)
        => configuration.Properties[typeof(GraphicsOptions)] = options;

    /// <summary>
    /// Gets the current graphics options for the processing context.
    /// </summary>
    /// <remarks>
    /// The context shares the configuration defaults until you set local options.
    /// Use <see cref="SetGraphicsOptions(IImageProcessingContext, Action{GraphicsOptions})"/> to change
    /// the options for this context without changing other images.
    /// </remarks>
    /// <param name="context">The processing context.</param>
    /// <returns>The local options if set. Otherwise, the shared configuration defaults.</returns>
    public static GraphicsOptions GetGraphicsOptions(this IImageProcessingContext context)
    {
        if (context.Properties.TryGetValue(typeof(GraphicsOptions), out object? options) && options is GraphicsOptions go)
        {
            return go;
        }

        // Read the current defaults so later configuration changes remain visible.
        return context.Configuration.GetGraphicsOptions();
    }

    /// <summary>
    /// Gets the shared graphics options for the configuration.
    /// </summary>
    /// <param name="configuration">The configuration to retrieve defaults from.</param>
    /// <returns>The shared graphics options.</returns>
    public static GraphicsOptions GetGraphicsOptions(this Configuration configuration)
        => configuration.GetOrCreateGraphicsOptions();
}
