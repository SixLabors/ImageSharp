// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Numerics.Tensors;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Compression;
using SixLabors.ImageSharp.Formats.Webp.BitReader;
using SixLabors.ImageSharp.Formats.Webp.Lossless;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Webp;

/// <summary>
/// Implements decoding for lossy alpha chunks which may be compressed.
/// </summary>
internal class AlphaDecoder : IDisposable
{
    /// <summary>
    /// The image data integrity mode. It controls damaged or truncated alpha data.
    /// </summary>
    private readonly SegmentIntegrityHandling segmentIntegrityHandling;

    /// <summary>
    /// The memory allocator. <see cref="Decode"/> allocates the lossless pixel buffer after it reads the lossless headers, because the headers set its size.
    /// </summary>
    private readonly MemoryAllocator memoryAllocator;

    /// <summary>
    /// The alpha value of each palette index of the paletted path: the green channel of each palette entry. <see cref="Decode"/> builds it once.
    /// </summary>
    private InlineArray256<byte> alphaPalette;

    /// <summary>
    /// The expansion table of a palette with 1, 2 or 4 bits for each index: for each byte of packed indices, the alpha values of all its
    /// indices. <see cref="Decode"/> builds it once from <see cref="alphaPalette"/>. It is null for 8-bit indices and for the other paths.
    /// </summary>
    private IMemoryOwner<ulong>? alphaTable;

    /// <summary>
    /// Initializes a new instance of the <see cref="AlphaDecoder"/> class.
    /// </summary>
    /// <param name="width">The width of the image.</param>
    /// <param name="height">The height of the image.</param>
    /// <param name="data">The alpha data. It can be compressed.</param>
    /// <param name="alphaChunkHeader">
    /// The first byte of the alpha image stream. It tells how to decode the stream. <see cref="WebpChunkParsingUtils.TryReadAlphaChunk"/> checked that it has
    /// only defined values.
    /// </param>
    /// <param name="memoryAllocator">The memory allocator.</param>
    /// <param name="configuration">The configuration.</param>
    /// <param name="segmentIntegrityHandling">The image data integrity mode. It controls damaged or truncated alpha data.</param>
    public AlphaDecoder(
        int width,
        int height,
        IMemoryOwner<byte> data,
        byte alphaChunkHeader,
        MemoryAllocator memoryAllocator,
        Configuration configuration,
        SegmentIntegrityHandling segmentIntegrityHandling)
    {
        this.Width = width;
        this.Height = height;
        this.Data = data;
        this.segmentIntegrityHandling = segmentIntegrityHandling;
        this.memoryAllocator = memoryAllocator;

        // Header bits 0 and 1 are the compression method, and bits 2 and 3 are the filter.
        this.Compressed = (WebpAlphaCompressionMethod)(alphaChunkHeader & 0x03) == WebpAlphaCompressionMethod.WebpLosslessCompression;

        // As in the JPEG decoder, the rows come from the pool in blocks of whole rows. The allocation is not clean. Decode() writes each decoded row and
        // sets the other alpha values to 0, the transparent fill of the other codecs. A complete decode writes every value, so it clears nothing.
        this.Alpha = memoryAllocator.Allocate2D<byte>(width, height);
        this.AlphaFilterType = (WebpAlphaFilterType)((alphaChunkHeader >> 2) & 0x03);
        this.Vp8LDec = new Vp8LDecoder(width, height);

        if (this.Compressed)
        {
            // Decode() reads the lossless header, because damage in the header is image data damage. Decode() runs
            // inside the using statement of the caller. Thus, that statement disposes the buffers when the integrity
            // policy throws.
            Vp8LBitReader bitReader = new(data);
            this.LosslessDecoder = new WebpLosslessDecoder(bitReader, memoryAllocator, configuration);
        }
    }

    /// <summary>
    /// Gets the width of the image.
    /// </summary>
    public int Width { get; }

    /// <summary>
    /// Gets the height of the image.
    /// </summary>
    public int Height { get; }

    /// <summary>
    /// Gets the used filter type.
    /// </summary>
    public WebpAlphaFilterType AlphaFilterType { get; }

    /// <summary>
    /// Gets the row after the last row that the paletted path converted to alpha values.
    /// </summary>
    public int LastRow { get; private set; }

    /// <summary>
    /// Gets information for decoding Vp8L compressed alpha data.
    /// </summary>
    public Vp8LDecoder Vp8LDec { get; }

    /// <summary>
    /// Gets the decoded alpha values, one row for each image row.
    /// </summary>
    public Buffer2D<byte> Alpha { get; }

    /// <summary>
    /// Gets a value indicating whether the alpha channel uses compression.
    /// </summary>
    [MemberNotNullWhen(true, nameof(LosslessDecoder))]
    private bool Compressed { get; }

    /// <summary>
    /// Gets the (maybe compressed) alpha data.
    /// </summary>
    private IMemoryOwner<byte> Data { get; }

    /// <summary>
    /// Gets the Vp8L decoder which is used to de compress the alpha channel, if needed.
    /// </summary>
    private WebpLosslessDecoder? LosslessDecoder { get; }

    /// <summary>
    /// Gets a value indicating whether the decoding needs 1 byte per pixel for decoding.
    /// Although Alpha Channel requires only 1 byte per pixel, sometimes Vp8LDecoder may need to allocate
    /// 4 bytes per pixel internally during decode.
    /// <see cref="Decode"/> sets the value after it reads the lossless header. Before that, the value is
    /// <see langword="false"/>.
    /// </summary>
    public bool Use8BDecode { get; private set; }

    /// <summary>
    /// Decodes and filters the maybe compressed alpha data.
    /// </summary>
    public void Decode()
    {
        int rows;
        if (!this.Compressed)
        {
            ReadOnlySpan<byte> data = this.Data.GetSpan();
            rows = this.Height;
            if (data.Length < this.Width * this.Height)
            {
                // Raw alpha that is too short is truncated image data. The decoder keeps the complete rows.
                this.segmentIntegrityHandling.ThrowOrIgnoreImageDataError("Not enough data in the ALPH chunk.");
                rows = data.Length / this.Width;
            }

            // The filters work in place on the rows, so the raw rows are copied first.
            for (int y = 0; y < rows; y++)
            {
                data.Slice(y * this.Width, this.Width).CopyTo(this.Alpha.DangerousGetRowSpan(y));
            }

            this.UnfilterRows(0, rows);
        }
        else if (!this.LosslessDecoder.TryReadHeaders(this.Vp8LDec, this.segmentIntegrityHandling, true))
        {
            // The color image exists before the alpha data. Thus, in the IgnoreImageData mode, the decoder does not throw for damaged headers. The header is
            // damaged, so the decoder cannot decode an alpha value, and all alpha values are 0.
            rows = 0;
        }
        else
        {
            // If the alpha data uses only the color indexing transform, no color cache and trivial red, blue and
            // alpha codes, DecodeAlphaData() decodes it. This frequent case needs only 1 byte per pixel.
            this.Use8BDecode = this.Vp8LDec.Transforms.Count is 1
                               && this.Vp8LDec.Transforms[0].TransformType == Vp8LTransformType.ColorIndexingTransform
                               && Is8BOptimizable(this.Vp8LDec.Metadata);

            if (this.Use8BDecode)
            {
                // The palette maps each index to the green channel of its entry. It has 1 << bitsPerIndex entries, one for each value of an index.
                Vp8LTransform transform = this.Vp8LDec.Transforms[0];
                ReadOnlySpan<uint> colorMap = transform.Data.GetSpan();
                Span<byte> palette = this.alphaPalette;
                int bitsPerIndex = 8 >> transform.Bits;
                for (int i = 0; i < 1 << bitsPerIndex; i++)
                {
                    palette[i] = (byte)(colorMap[i] >> 8);
                }

                // With 1, 2 or 4 bits for each index, a table of the 256 values of a packed byte expands each byte with one load and one store.
                // The table holds 256 values of 8 bytes, so it comes from the allocator.
                if (bitsPerIndex < 8)
                {
                    this.alphaTable = this.memoryAllocator.Allocate<ulong>(256);
                    PaletteExpander.BuildByteTableLowBitsFirst(bitsPerIndex, palette[..(1 << bitsPerIndex)], this.alphaTable.GetSpan());
                }

                // The paletted path stores one palette index byte for each pixel, so its buffer is a quarter of the ARGB buffer.
                this.Vp8LDec.AllocatePaletteIndices(this.memoryAllocator);
                this.LosslessDecoder.DecodeAlphaData(this, this.segmentIntegrityHandling);
                rows = this.LastRow;
            }
            else
            {
                this.Vp8LDec.AllocatePixels(this.memoryAllocator);
                rows = this.LosslessDecoder.DecodeImageRows(
                    this.Vp8LDec,
                    this.segmentIntegrityHandling,
                    "The WebP alpha data is damaged or ends before the last value.");

                this.ExtractAlphaRows(rows);
            }
        }

        // After damaged data, the rows after the decoded rows get 0.
        for (int y = rows; y < this.Height; y++)
        {
            this.Alpha.DangerousGetRowSpan(y).Clear();
        }
    }

    /// <summary>
    /// Converts the decoded palette indices of the rows from <see cref="LastRow"/> up to <paramref name="lastRow"/> to alpha values.
    /// Then it reverses the alpha filter of these rows and sets <see cref="LastRow"/> to <paramref name="lastRow"/>.
    /// </summary>
    /// <remarks>
    /// <see cref="Decode"/> uses this path only when <see cref="Use8BDecode"/> is <see langword="true"/>. Then the palette index buffer holds one
    /// palette index byte for each value. Small palettes pack 2, 4 or 8 indices in one byte, the first pixel in the low bits, so
    /// <see cref="PaletteExpander.ExpandLowBitsFirst"/> expands each row. See the WebP Lossless Bitstream Specification, section 4.4
    /// "Color Indexing Transform": https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </remarks>
    /// <param name="lastRow">The row after the last decoded row.</param>
    public void ExtractPalettedAlphaRows(int lastRow)
    {
        int firstRow = this.LastRow;
        if (lastRow > firstRow)
        {
            // Decode() uses this path only for a stream with one transform, the color indexing transform.
            int bitsPerIndex = 8 >> this.Vp8LDec.Transforms[0].Bits;
            ReadOnlySpan<byte> palette = ((ReadOnlySpan<byte>)this.alphaPalette)[..(1 << bitsPerIndex)];
            Buffer2D<byte> indices = this.Vp8LDec.PaletteIndices;
            if (this.alphaTable is null)
            {
                for (int y = firstRow; y < lastRow; y++)
                {
                    PaletteExpander.ExpandLowBitsFirst(indices.DangerousGetRowSpan(y), bitsPerIndex, palette, this.Alpha.DangerousGetRowSpan(y));
                }
            }
            else
            {
                ReadOnlySpan<ulong> table = this.alphaTable.GetSpan();
                for (int y = firstRow; y < lastRow; y++)
                {
                    PaletteExpander.ExpandBytesLowBitsFirst(indices.DangerousGetRowSpan(y), bitsPerIndex, palette, table, this.Alpha.DangerousGetRowSpan(y));
                }
            }

            this.UnfilterRows(firstRow, lastRow);
        }

        this.LastRow = lastRow;
    }

    /// <summary>
    /// Once the image-stream is decoded into ARGB color values, the transparency information will be extracted from the green channel of the ARGB quadruplet.
    /// </summary>
    /// <remarks>
    /// The inverse transforms run on batches of <see cref="WebpConstants.NumArgbCacheRows"/> rows, as for the main image, so each batch stays in the L2 cache.
    /// The filter of a batch runs while the batch is in the cache too.
    /// </remarks>
    /// <param name="rowCount">The number of decoded rows. The caller clears the other rows.</param>
    private void ExtractAlphaRows(int rowCount)
    {
        int width = this.Width;
        using IMemoryOwner<uint> cacheOwner = WebpLosslessDecoder.AllocateTransformCache(this.memoryAllocator, width);
        Span<uint> cache = cacheOwner.GetSpan();
        for (int firstRow = 0; firstRow < rowCount; firstRow += WebpConstants.NumArgbCacheRows)
        {
            int batchRows = Math.Min(WebpConstants.NumArgbCacheRows, rowCount - firstRow);
            ReadOnlySpan<uint> argb = WebpLosslessDecoder.ApplyInverseTransforms(this.Vp8LDec, firstRow, batchRows, cache, width);

            // The green channel holds the alpha value.
            for (int y = 0; y < batchRows; y++)
            {
                SimdUtils.ExtractBytes(argb.Slice(y * width, width), this.Alpha.DangerousGetRowSpan(firstRow + y), 1);
            }

            this.UnfilterRows(firstRow, firstRow + batchRows);
        }
    }

    /// <summary>
    /// Reverses the alpha filter of the rows from <paramref name="firstRow"/> up to <paramref name="lastRow"/>, in place. The rows before
    /// <paramref name="firstRow"/> are final.
    /// </summary>
    /// <remarks>
    /// The filter of the image is chosen once, and each case runs its own row loop. See the WebP Container Specification, the ALPH chunk, filtering
    /// method: https://developers.google.com/speed/webp/docs/riff_container. Each filter reads the final row above, and the first row has no row above.
    /// The vertical and the gradient filters use the horizontal filter for the first row, and the horizontal filter predicts the first value of a row
    /// from the value above it, or from 0 in the first row.
    /// </remarks>
    /// <param name="firstRow">The first row to unfilter.</param>
    /// <param name="lastRow">The row after the last row to unfilter.</param>
    private void UnfilterRows(int firstRow, int lastRow)
    {
        Buffer2D<byte> alpha = this.Alpha;
        switch (this.AlphaFilterType)
        {
            case WebpAlphaFilterType.Horizontal:
                for (int y = firstRow; y < lastRow; y++)
                {
                    HorizontalUnfilter(y > 0 ? alpha.DangerousGetRowSpan(y - 1) : default, alpha.DangerousGetRowSpan(y));
                }

                break;
            case WebpAlphaFilterType.Vertical:
                for (int y = firstRow; y < lastRow; y++)
                {
                    Span<byte> row = alpha.DangerousGetRowSpan(y);
                    if (y == 0)
                    {
                        HorizontalUnfilter(default, row);
                    }
                    else
                    {
                        // Byte addition wraps modulo 256, as the filter requires.
                        TensorPrimitives.Add(row, alpha.DangerousGetRowSpan(y - 1), row);
                    }
                }

                break;
            case WebpAlphaFilterType.Gradient:
                for (int y = firstRow; y < lastRow; y++)
                {
                    Span<byte> row = alpha.DangerousGetRowSpan(y);
                    if (y == 0)
                    {
                        HorizontalUnfilter(default, row);
                    }
                    else
                    {
                        GradientUnfilter(alpha.DangerousGetRowSpan(y - 1), row);
                    }
                }

                break;
        }
    }

    /// <summary>
    /// Reverses the horizontal filter for one row, in place. Each value adds the value to its left.
    /// The first value adds the first value of the previous row, or 0 if there is no previous row.
    /// </summary>
    /// <remarks>
    /// After the first value, the row is a run of left-predicted 1-byte pixels, so <see cref="SimdUtils.AddLeft"/> reconstructs it.
    /// </remarks>
    /// <param name="prev">The previous unfiltered row, or an empty span for the first row.</param>
    /// <param name="row">The filtered row. On return, the unfiltered row.</param>
    private static void HorizontalUnfilter(ReadOnlySpan<byte> prev, Span<byte> row)
    {
        row[0] = (byte)(row[0] + (prev.IsEmpty ? 0 : prev[0]));
        SimdUtils.AddLeft(row[1..], 1, row[0]);
    }

    /// <summary>
    /// Reverses the gradient filter for one row, in place. Each value adds the clipped gradient of its left, top and top-left values.
    /// The first value adds the value above it.
    /// </summary>
    /// <remarks>
    /// The first value has no left or top-left value. With both set to the value above, the gradient is the value above. Each value waits for the value to
    /// its left, so the row is one serial chain. The top and top-left values are final, so only the left value is on the chain.
    /// </remarks>
    /// <param name="prev">The previous unfiltered row.</param>
    /// <param name="row">The filtered row. On return, the unfiltered row.</param>
    private static void GradientUnfilter(ReadOnlySpan<byte> prev, Span<byte> row)
    {
        ref byte prevRef = ref MemoryMarshal.GetReference(prev);
        ref byte rowRef = ref MemoryMarshal.GetReference(row);
        nuint width = (uint)row.Length;
        int topLeft = prevRef;
        int left = prevRef;
        for (nuint i = 0; i < width; i++)
        {
            int top = Unsafe.Add(ref prevRef, i);
            ref byte value = ref Unsafe.Add(ref rowRef, i);
            left = (byte)(value + Numerics.ClampToByte(left + top - topLeft));
            value = (byte)left;
            topLeft = top;
        }
    }

    /// <summary>
    /// Row-processing for the special case when alpha data contains only one
    /// transform (color indexing), and trivial non-green literals.
    /// </summary>
    /// <param name="hdr">The VP8L meta data.</param>
    /// <returns>True, if alpha channel needs one byte per pixel, otherwise 4.</returns>
    private static bool Is8BOptimizable(Vp8LMetadata hdr)
    {
        if (hdr.ColorCacheSize > 0)
        {
            return false;
        }

        Span<HuffmanCode> tables = hdr.HuffmanTables.GetSpan();
        Span<HuffmanTreeGroup> groups = hdr.HTreeGroups.GetSpan();
        for (int i = 0; i < hdr.NumHTreeGroups; i++)
        {
            ref HuffmanTreeGroup group = ref groups[i];
            if (tables[group.Red].BitsUsed > 0)
            {
                return false;
            }

            if (tables[group.Blue].BitsUsed > 0)
            {
                return false;
            }

            if (tables[group.Alpha].BitsUsed > 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        this.Vp8LDec?.Dispose();
        this.alphaTable?.Dispose();
        this.Data.Dispose();
        this.Alpha?.Dispose();
    }
}
