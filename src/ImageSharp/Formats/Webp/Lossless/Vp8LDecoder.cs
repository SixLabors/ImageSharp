// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.
#nullable disable

using System.Buffers;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// Holds information for decoding a lossless webp image.
/// </summary>
internal class Vp8LDecoder : IDisposable
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8LDecoder"/> class.
    /// </summary>
    /// <param name="width">The width of the image.</param>
    /// <param name="height">The height of the image.</param>
    public Vp8LDecoder(int width, int height)
    {
        this.Width = width;
        this.Height = height;
        this.Metadata = new Vp8LMetadata();
    }

    /// <summary>
    /// Gets or sets the width of the image to decode.
    /// </summary>
    public int Width { get; set; }

    /// <summary>
    /// Gets or sets the height of the image to decode.
    /// </summary>
    public int Height { get; set; }

    /// <summary>
    /// Gets or sets the necessary VP8L metadata (like huffman tables) to decode the image.
    /// </summary>
    public Vp8LMetadata Metadata { get; set; }

    /// <summary>
    /// Gets or sets the position after the last decoded value of the main image stream. As in libwebp, a decode that stops at a row continues from
    /// this position. A backward reference can end after the row, so the position can be after the start of that row.
    /// </summary>
    /// <remarks>
    /// After a decode that stops because of damaged data, the position is not a valid start, and no decode continues.
    /// </remarks>
    public int LastPixel { get; set; }

    /// <summary>
    /// Gets or sets the transformations which needs to be reversed.
    /// </summary>
    public List<Vp8LTransform> Transforms { get; set; }

    /// <summary>
    /// Gets the decoded ARGB values of the image stream, one row for each image row. A row has <see cref="Width"/> values.
    /// </summary>
    public Buffer2D<uint> Pixels { get; private set; }

    /// <summary>
    /// Gets the palette index bytes of the paletted alpha path, one row for each image row. A row has <see cref="Width"/> bytes.
    /// </summary>
    public Buffer2D<byte> PaletteIndices { get; private set; }

    /// <summary>
    /// Allocates the pixel data for the decode of the image stream. The headers set <see cref="Width"/> and <see cref="Height"/> before this call.
    /// </summary>
    /// <remarks>
    /// <para>
    /// As in the JPEG decoder, the rows are a <see cref="Buffer2D{T}"/> from the pool. The pool serves it in blocks of whole rows, so a decode reuses the
    /// memory of the decode before it. A contiguous buffer of a large image is larger than a pool block, and the allocator then gets new memory for each
    /// decode.
    /// </para>
    /// <para>
    /// The color indexing transform packs several pixels in one value, so <see cref="Width"/> can be less than the image width. The transforms expand the
    /// rows in the batch cache, so the pixel data needs only the stream size.
    /// </para>
    /// <para>
    /// The allocation is not clean. The decode writes each pixel of the rows that it keeps, and the transforms of a row read only that row and the rows
    /// above it. Thus no value of the other rows reaches the image.
    /// </para>
    /// </remarks>
    /// <param name="memoryAllocator">The memory allocator.</param>
    public void AllocatePixels(MemoryAllocator memoryAllocator)
        => this.Pixels = memoryAllocator.Allocate2D<uint>(this.Width, this.Height);

    /// <summary>
    /// Allocates the palette index bytes of the paletted alpha path. The headers set <see cref="Width"/> and <see cref="Height"/> before this call.
    /// </summary>
    /// <remarks>
    /// The paletted path stores one palette index byte for each value, so it needs a quarter of the size of the ARGB pixel data. As for
    /// <see cref="Pixels"/>, the rows come from the pool in blocks of whole rows. The allocation is not clean, because the decode writes each value of the
    /// rows that it keeps.
    /// </remarks>
    /// <param name="memoryAllocator">The memory allocator.</param>
    public void AllocatePaletteIndices(MemoryAllocator memoryAllocator)
        => this.PaletteIndices = memoryAllocator.Allocate2D<byte>(this.Width, this.Height);

    /// <inheritdoc/>
    public void Dispose()
    {
        // A damaged image can stop after the header parse, before the allocation runs. Then the pixel data does not exist.
        this.Pixels?.Dispose();
        this.PaletteIndices?.Dispose();
        this.Metadata?.Dispose();

        if (this.Transforms != null)
        {
            foreach (Vp8LTransform transform in this.Transforms)
            {
                transform.Data?.Dispose();
            }
        }
    }
}
