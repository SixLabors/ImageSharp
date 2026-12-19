// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.PixelFormats.Operations;

/// <summary>
/// Reads one pixel at the precision that the destination accepts.
/// </summary>
/// <typeparam name="TPixel">The stored pixel.</typeparam>
/// <typeparam name="TWord">Four RGBA bytes in a <see cref="uint"/> or four RGBA words in a <see cref="ulong"/>.</typeparam>
internal interface IPackedPixelReader<TPixel, TWord>
    where TPixel : unmanaged, IPixel<TPixel>
    where TWord : unmanaged
{
    /// <summary>
    /// Reads four components in RGBA order. The codes retain the source alpha representation.
    /// </summary>
    /// <param name="source">The stored pixel.</param>
    /// <returns>The packed codes, with red in the low bits and alpha in the high bits.</returns>
    public TWord ReadPacked(TPixel source);
}
