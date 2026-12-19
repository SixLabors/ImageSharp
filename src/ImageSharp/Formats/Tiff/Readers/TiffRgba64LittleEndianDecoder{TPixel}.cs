// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Formats.Tiff.ColorConverters;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Tiff.Readers;

/// <summary>
/// Decodes packed little-endian RGBA64 samples through native bulk pixel operations.
/// </summary>
/// <typeparam name="TPixel">The destination pixel format.</typeparam>
internal sealed class TiffRgba64LittleEndianDecoder<TPixel> : TiffBaseColorDecoder<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly Configuration configuration;
    private readonly bool associated;

    /// <summary>
    /// Initializes a new instance of the <see cref="TiffRgba64LittleEndianDecoder{TPixel}"/> class.
    /// </summary>
    /// <param name="configuration">The image configuration.</param>
    /// <param name="associated">Whether stored RGB components have already been multiplied by alpha.</param>
    public TiffRgba64LittleEndianDecoder(Configuration configuration, bool associated)
    {
        this.configuration = configuration;
        this.associated = associated;
    }

    /// <inheritdoc />
    public override void Decode(ReadOnlySpan<byte> data, Buffer2D<TPixel> pixels, int left, int top, int width, int height)
    {
        int rowBytes = width * 8;
        Span<Vector4> vectors = this.GetColorBuffer(this.configuration, width, []);

        if (!this.associated)
        {
            for (int y = top; y < top + height; y++)
            {
                Span<TPixel> pixelRow = pixels.DangerousGetRowSpan(y).Slice(left, width);
                ReadOnlySpan<byte> row = data.Slice((y - top) * rowBytes, rowBytes);
                ReadOnlySpan<Rgba64> samples = MemoryMarshal.Cast<byte, Rgba64>(row);

                if (!this.TryStoreColorPixels(this.configuration, samples, vectors, 0))
                {
                    PixelOperations<TPixel>.Instance.From(this.configuration, MemoryMarshal.Cast<byte, Rgba64>(row)[..width], pixelRow);
                }

                this.CompleteColorRow(this.configuration, vectors, pixelRow, PixelAlphaRepresentation.Unassociated);
            }

            return;
        }

        // TIFF gives associated samples with zero alpha no color, so the stored words cannot go to the pixel operation unchanged.
        // The color operator clears RGB under zero alpha in a 128-pixel (1 KiB) stack block, as the big-endian decoder does.
        // Each packed pixel has four ushort words, and four 512-bit registers hold 32 pixels, so the block holds four groups.
        InlineArray128<Rgba64> sampleBuffer = default;
        Span<Rgba64> blockSamples = sampleBuffer;
        TiffPacked16NativeSource source = new(!BitConverter.IsLittleEndian);
        TiffRgba64AssociatedOperator colorOperator = default;
        TiffPackedRgba64Store store = default;

        for (int y = top; y < top + height; y++)
        {
            int rowOffset = (y - top) * rowBytes;
            Span<TPixel> pixelRow = pixels.DangerousGetRowSpan(y).Slice(left, width);

            for (int x = 0; x < width; x += blockSamples.Length)
            {
                // Slice the last block to its actual pixels so the conversion cannot read the next row.
                int count = Math.Min(width - x, blockSamples.Length);
                Span<Rgba64> sampleBlock = blockSamples[..count];

                TiffOperatedColorConverter<TiffPacked16NativeSource, TiffRgba64AssociatedOperator, TiffPackedRgba64Store, ushort, ushort>.Convert(
                    data.Slice(rowOffset + (x * 8), count * 8),
                    [],
                    [],
                    [],
                    MemoryMarshal.Cast<Rgba64, ushort>(sampleBlock),
                    source,
                    colorOperator,
                    store);

                // Rgba64P identifies the stored RGB values as associated. Without ICC conversion, the destination
                // reads these words directly. With ICC conversion, TryStoreColorPixels writes straight RGB to the row.
                // CompleteColorRow must then treat that row as straight to avoid a second division by alpha.
                ReadOnlySpan<Rgba64P> associatedBlock = MemoryMarshal.Cast<Rgba64, Rgba64P>(sampleBlock);

                if (!this.TryStoreColorPixels(this.configuration, associatedBlock, vectors, x))
                {
                    PixelOperations<TPixel>.Instance.From(this.configuration, associatedBlock, pixelRow.Slice(x, count));
                }
            }

            this.CompleteColorRow(this.configuration, vectors, pixelRow, PixelAlphaRepresentation.Unassociated);
        }
    }
}
