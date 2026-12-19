// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Describes the components, range and alpha representation of a pixel.
/// </summary>
/// <remarks>
/// Image identification describes the pixel layout in the file. A decoder can store the same image in a different pixel format.
/// For example, a file can specify 15 bits per pixel and the decoded format can use 16 bits.
/// </remarks>
public readonly struct PixelTypeInfo
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PixelTypeInfo"/> struct.
    /// </summary>
    /// <param name="bitsPerPixel">The number of bits per pixel, including padding.</param>
    public PixelTypeInfo(int bitsPerPixel) => this.BitsPerPixel = bitsPerPixel;

    /// <summary>
    /// Gets the number of bits per pixel, including padding.
    /// </summary>
    public int BitsPerPixel { get; init; }

    /// <summary>
    /// Gets the component types and bit depths in storage order and the number of padding bits.
    /// Encoded data can specify the bit depths without naming the components.
    /// </summary>
    public PixelComponentInfo? ComponentInfo { get; init; }

    /// <summary>
    /// Gets the color flags for the pixel. Use <see cref="ComponentInfo"/> to find the storage order.
    /// </summary>
    public PixelColorType ColorType { get; init; }

    /// <summary>
    /// Gets the normalized RGB component range supported by the pixel format's color conversions.
    /// </summary>
    public PixelColorRange ColorRange { get; init; }

    /// <summary>
    /// Gets the alpha representation of the pixel.
    /// </summary>
    public PixelAlphaRepresentation AlphaRepresentation { get; init; }

    /// <summary>
    /// Describes a pixel in memory. The size of <typeparamref name="TPixel"/> determines the number of bits per pixel.
    /// </summary>
    /// <typeparam name="TPixel">The type of pixel format.</typeparam>
    /// <param name="info">The component types and bit depths in storage order.</param>
    /// <param name="colorType">The pixel color type.</param>
    /// <param name="colorRange">The color range supported by the pixel format.</param>
    /// <param name="alphaRepresentation">The pixel alpha representation.</param>
    /// <returns>The <see cref="PixelTypeInfo"/>.</returns>
    public static PixelTypeInfo Create<TPixel>(
        PixelComponentInfo info,
        PixelColorType colorType,
        PixelColorRange colorRange,
        PixelAlphaRepresentation alphaRepresentation)
        where TPixel : unmanaged, IPixel<TPixel>
        => new()
        {
            BitsPerPixel = Unsafe.SizeOf<TPixel>() * 8,
            ComponentInfo = info,
            ColorType = colorType,
            ColorRange = colorRange,
            AlphaRepresentation = alphaRepresentation
        };
}
