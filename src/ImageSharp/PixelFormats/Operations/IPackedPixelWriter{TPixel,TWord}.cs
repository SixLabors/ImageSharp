// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.PixelFormats.Operations;

/// <summary>
/// Writes a pixel from four packed RGBA components without changing their precision or alpha representation.
/// </summary>
/// <typeparam name="TPixel">The stored pixel.</typeparam>
/// <typeparam name="TWord">Four RGBA bytes in a <see cref="uint"/> or four RGBA words in a <see cref="ulong"/>.</typeparam>
internal interface IPackedPixelWriter<TPixel, TWord>
    where TPixel : unmanaged, IPixel<TPixel>
    where TWord : unmanaged
{
    /// <summary>
    /// Places the RGBA codes in storage order. The pixel retains only the components that it declares.
    /// </summary>
    /// <param name="source">The packed RGBA codes with red in the low bits.</param>
    /// <returns>The stored pixel.</returns>
    public TPixel WritePacked(TWord source);
}
