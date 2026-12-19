// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors;

/// <summary>
/// Implements an algorithm to alter the pixels of a cloned image.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
public interface ICloningImageProcessor<TPixel> : IImageProcessor<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <summary>
    /// Processes the source image and returns a new image.
    /// </summary>
    /// <param name="targetConfiguration">
    /// The configuration for the result image and its frames. The processor uses its own configuration
    /// for pixel calculations so that temporary graphics options do not change the result configuration.
    /// </param>
    /// <returns>The processed image. The caller must dispose it.</returns>
    public Image<TPixel> CloneAndExecute(Configuration targetConfiguration);
}
