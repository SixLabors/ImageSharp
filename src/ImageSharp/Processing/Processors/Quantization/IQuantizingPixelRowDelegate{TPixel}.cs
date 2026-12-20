// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Quantization;

/// <summary>
/// Supplies a block of palette keys and the corresponding colors to a quantizer.
/// </summary>
/// <typeparam name="TPixel">The pixel format of the palette keys.</typeparam>
internal interface IQuantizingPixelRowDelegate<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    /// <summary>
    /// Adds the samples to the palette calculation.
    /// </summary>
    /// <param name="row">The encoded keys for this block of a source row.</param>
    /// <param name="linear">One straight linear color per key, or an empty span to use the encoded colors.</param>
    public void Invoke(ReadOnlySpan<TPixel> row, ReadOnlySpan<Vector4> linear);
}
