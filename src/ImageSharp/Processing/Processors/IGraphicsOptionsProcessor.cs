// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Processing.Processors;

/// <summary>
/// Identifies processors that select the working space from their own graphics options.
/// Their factories apply these options for both direct calls and calls from a processing context.
/// </summary>
internal interface IGraphicsOptionsProcessor : IImageProcessor
{
    /// <summary>
    /// Gets the graphics options that take precedence over the context defaults.
    /// </summary>
    public GraphicsOptions GraphicsOptions { get; }
}
