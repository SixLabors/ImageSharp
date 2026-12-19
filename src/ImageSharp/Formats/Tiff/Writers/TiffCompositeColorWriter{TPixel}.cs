// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Formats.Tiff.Compression;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Tiff.Writers;

/// <summary>
/// Reuses strip and row storage for TIFF sample packing without changing the source frame.
/// </summary>
/// <typeparam name="TPixel">The source pixel format.</typeparam>
internal abstract class TiffCompositeColorWriter<TPixel> : TiffBaseColorWriter<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    private IMemoryOwner<byte>? stripBuffer;
    private IMemoryOwner<Vector4>? conversionBuffer;

    /// <summary>
    /// Initializes a new instance of the <see cref="TiffCompositeColorWriter{TPixel}"/> class.
    /// </summary>
    /// <param name="image">The source frame.</param>
    /// <param name="encodingSize">The encoded region size.</param>
    /// <param name="memoryAllocator">The memory allocator.</param>
    /// <param name="configuration">The pixel conversion configuration.</param>
    /// <param name="entriesCollector">The directory entries.</param>
    /// <param name="converter">The converter from sRGB to the retained profile, or null when no ICC conversion is required.</param>
    /// <param name="clearTransparentPixels">Whether to set RGB to zero where alpha is zero in the converted row.</param>
    protected TiffCompositeColorWriter(
        ImageFrame<TPixel> image,
        Size encodingSize,
        MemoryAllocator memoryAllocator,
        Configuration configuration,
        TiffEncoderEntriesCollector entriesCollector,
        ColorProfileConverter? converter,
        bool clearTransparentPixels)
        : base(image, encodingSize, memoryAllocator, configuration, entriesCollector)
    {
        this.Converter = converter;
        this.ClearTransparentPixels = clearTransparentPixels;
    }

    /// <summary>
    /// Gets the converter for the retained profile, or null if the encoder keeps the source colors.
    /// </summary>
    protected ColorProfileConverter? Converter { get; }

    /// <summary>
    /// Gets a value indicating whether the encoder clears transparent pixels before packing.
    /// </summary>
    protected bool ClearTransparentPixels { get; }

    /// <summary>
    /// Gets the row storage shared by pixel conversion, ICC conversion and float sample packing.
    /// </summary>
    /// <returns>Storage for one straight RGBA vector per pixel. Each row reuses the same memory.</returns>
    protected Span<Vector4> GetConversionBuffer()
    {
        this.conversionBuffer ??= this.MemoryAllocator.Allocate<Vector4>(this.Width);
        return this.conversionBuffer.GetSpan();
    }

    /// <summary>
    /// Packs source pixels at the selected TIFF depth through the bulk pixel conversion API.
    /// </summary>
    /// <remarks>
    /// The writer reads unchanged pixels in the original format. ICC conversion and transparent pixel replacement use a row of <see cref="RgbaVector"/>.
    /// A conversion back to <typeparamref name="TPixel"/> can round the samples before the final conversion to TIFF.
    /// </remarks>
    /// <typeparam name="TPixelSource">The pixel format of the row supplied to the packer.</typeparam>
    /// <param name="source">The source pixels in their declared alpha representation.</param>
    /// <param name="destination">The output storage for all samples in source.</param>
    protected abstract void EncodePixels<TPixelSource>(ReadOnlySpan<TPixelSource> source, Span<byte> destination)
        where TPixelSource : unmanaged, IPixel<TPixelSource>;

    /// <inheritdoc />
    protected override void EncodeStrip(int y, int height, TiffBaseCompressor compressor)
    {
        int width = this.Width;
        int bytesPerRow = this.BytesPerRow;
        Buffer2D<TPixel> pixels = this.Image.PixelBuffer;
        int byteCount = bytesPerRow * height;
        this.stripBuffer ??= this.MemoryAllocator.Allocate<byte>(byteCount);
        Span<byte> output = this.stripBuffer.GetSpan()[..byteCount];
        int lastRow = y + height;
        ColorProfileConverter? converter = this.Converter;

        // Every packed byte is overwritten, so the strip buffer does not need an initial clear.
        // Reuse the first strip's allocation. The final strip can use a shorter slice.
        if (converter is null && !this.ClearTransparentPixels)
        {
            if (pixels.RowStride == width && pixels.DangerousTryGetSingleMemory(out Memory<TPixel> memory))
            {
                // A tightly packed strip can use one bulk call directly from image memory.
                // Cropped or segmented buffers use rows so padding and segment boundaries are never encoded.
                ReadOnlySpan<TPixel> source = memory.Span.Slice(y * width, height * width);
                this.EncodePixels(source, output);
            }
            else
            {
                for (int row = y; row < lastRow; row++)
                {
                    ReadOnlySpan<TPixel> source = pixels.DangerousGetRowSpan(row)[..width];
                    this.EncodePixels(source, output.Slice((row - y) * bytesPerRow, bytesPerRow));
                }
            }
        }
        else
        {
            // Each strip reuses the same row of straight RGBA values. The writer reads the row as
            // RgbaVector so it can pack the converted colors directly at the selected TIFF depth.
            Span<Vector4> vectors = this.GetConversionBuffer();

            for (int row = y; row < lastRow; row++)
            {
                ReadOnlySpan<TPixel> source = pixels.DangerousGetRowSpan(row)[..width];
                if (converter is null)
                {
                    PixelOperations<TPixel>.Instance.ToVector4WithoutCompanding(
                        this.Configuration,
                        source,
                        vectors,
                        PixelVectorRepresentation.UnassociatedNormalized);
                }
                else
                {
                    converter.Convert(this.Configuration, source, vectors);
                }

                // A profile can map black to a nonzero color. Clear transparent pixels after the profile
                // conversion so that they stay black. Only the temporary row changes.
                if (this.ClearTransparentPixels)
                {
                    EncodingUtilities.ReplaceTransparentPixels(vectors);
                }

                // The float writer can also access this row through GetConversionBuffer. The two spans share the same storage.
                ReadOnlySpan<RgbaVector> converted = MemoryMarshal.Cast<Vector4, RgbaVector>(vectors);
                this.EncodePixels(converted, output.Slice((row - y) * bytesPerRow, bytesPerRow));
            }
        }

        compressor.CompressStrip(output, height);
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        this.stripBuffer?.Dispose();
        this.conversionBuffer?.Dispose();
    }
}
