// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Numerics.Tensors;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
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
    /// The transform cache of compressed alpha that needs the ARGB values, or null for the other paths. <see cref="Decode"/> allocates it.
    /// </summary>
    private IMemoryOwner<uint>? transformCache;

    /// <summary>
    /// The number of complete rows in raw alpha data. <see cref="Decode"/> sets it, and <see cref="DecodeRows"/> copies these rows.
    /// </summary>
    private int rawRows;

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

        // As in the JPEG decoder, the rows come from the pool in blocks of whole rows. The allocation is not clean. Decode() and DecodeRows()
        // write each decoded row and set the other alpha values to 0, the transparent fill of the other codecs. A complete decode writes every
        // value, so it clears nothing.
        this.Alpha = memoryAllocator.Allocate2D<byte>(width, height);
        this.AlphaFilterType = (WebpAlphaFilterType)((alphaChunkHeader >> 2) & 0x03);

        if (this.Compressed)
        {
            // Decode() reads the lossless header, because damage in the header is image data damage. Decode() runs
            // inside the using statement of the caller. Thus, that statement disposes the buffers when the integrity
            // policy throws. Raw alpha needs no lossless decoder.
            this.Vp8LDec = new Vp8LDecoder(width, height);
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
    /// Gets the row after the last row that has final alpha values. <see cref="DecodeRows"/> and the paletted path advance it.
    /// After damaged compressed data in the ignore mode, all rows are final, and it is <see cref="Height"/>.
    /// </summary>
    public int LastRow { get; private set; }

    /// <summary>
    /// Gets information for decoding Vp8L compressed alpha data, or null for raw alpha.
    /// </summary>
    public Vp8LDecoder? Vp8LDec { get; }

    /// <summary>
    /// Gets the decoded alpha values, one row for each image row.
    /// </summary>
    public Buffer2D<byte> Alpha { get; }

    /// <summary>
    /// Gets a value indicating whether the alpha channel uses compression.
    /// </summary>
    [MemberNotNullWhen(true, nameof(LosslessDecoder), nameof(Vp8LDec))]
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
    /// Checks the alpha data, reads the lossless headers of compressed alpha and allocates the buffers of the decode. <see cref="DecodeRows"/> decodes
    /// the rows when the color rows need them.
    /// </summary>
    /// <remarks>
    /// As in libwebp, raw alpha that is too short is damaged image data. The lossy decoder runs this check before it decodes the color rows.
    /// </remarks>
    public void Decode()
    {
        if (!this.Compressed)
        {
            int length = this.Data.GetSpan().Length;
            this.rawRows = this.Height;
            if (length < this.Width * this.Height)
            {
                // Raw alpha that is too short is truncated image data. The decoder keeps the complete rows.
                this.segmentIntegrityHandling.ThrowOrIgnoreImageDataError("Not enough data in the ALPH chunk.");
                this.rawRows = length / this.Width;
            }

            return;
        }

        if (!this.LosslessDecoder.TryReadHeaders(this.Vp8LDec, this.segmentIntegrityHandling, true))
        {
            // The color image exists before the alpha data. Thus, in the IgnoreImageData mode, the decoder does not throw for damaged headers. The header is
            // damaged, so the decoder cannot decode an alpha value, and all alpha values are 0.
            this.ClearRemainingRows();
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
            }
            else
            {
                // The transform cache lives as long as the decode. The batches of one image run in several DecodeRows calls. The first row
                // of the cache carries the predictor output of the last row of a batch to the next batch.
                this.Vp8LDec.AllocatePixels(this.memoryAllocator);
                this.transformCache = WebpLosslessDecoder.AllocateTransformCache(this.memoryAllocator, this.Width);
            }
        }
    }

    /// <summary>
    /// Makes the alpha rows from <see cref="LastRow"/> up to <paramref name="lastRow"/> final and sets <see cref="LastRow"/> to <paramref name="lastRow"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// As in libwebp, the lossy decoder requests the alpha rows of each macroblock row before it writes the color rows. Thus each row is
    /// decoded and unfiltered while the color rows that read it are written, and the row stays in the cache.
    /// </para>
    /// <para>
    /// Compressed alpha continues the lossless decode up to <paramref name="lastRow"/>, as libwebp does. The lossless decoder reports damaged or truncated
    /// data through the integrity mode when it finds it. In the ignore mode, the rows after the decoded rows get 0, the transparent fill of the other
    /// codecs, and the decode stops. Raw alpha copies the rows from the data. A row after the complete raw rows gets 0.
    /// </para>
    /// </remarks>
    /// <param name="lastRow">The row after the last row that the caller reads. It is more than the value of the call before this call.</param>
    public void DecodeRows(int lastRow)
    {
        if (this.Compressed)
        {
            // Damaged data in an earlier call, or in the headers, made all rows final.
            if (this.LastRow == this.Height)
            {
                return;
            }

            if (this.Use8BDecode)
            {
                this.LosslessDecoder.DecodeAlphaData(this, this.segmentIntegrityHandling, lastRow);
            }
            else
            {
                const string message = "The WebP alpha data is damaged or ends before the last value.";
                int rows = this.LosslessDecoder.DecodeImageRows(this.Vp8LDec, this.segmentIntegrityHandling, message, lastRow);

                // A backward reference can end after lastRow. The next call converts the rows after lastRow.
                this.ExtractAlphaRows(Math.Min(rows, lastRow));
            }

            // A decode that does not reach lastRow found damaged data, and the mode ignores it. No later call can continue the decode.
            if (this.LastRow < lastRow)
            {
                this.ClearRemainingRows();
            }

            return;
        }

        int firstRow = this.LastRow;
        int width = this.Width;
        int rawEnd = Math.Clamp(this.rawRows, firstRow, lastRow);
        ReadOnlySpan<byte> data = this.Data.GetSpan();

        // The filters work in place on the rows, so the raw rows are copied first.
        for (int y = firstRow; y < rawEnd; y++)
        {
            data.Slice(y * width, width).CopyTo(this.Alpha.DangerousGetRowSpan(y));
        }

        this.UnfilterRows(firstRow, rawEnd);

        // After truncated data, the rows after the complete rows get 0.
        for (int y = rawEnd; y < lastRow; y++)
        {
            this.Alpha.DangerousGetRowSpan(y).Clear();
        }

        this.LastRow = lastRow;
    }

    /// <summary>
    /// Converts the decoded palette indices of the rows from <see cref="LastRow"/> up to <paramref name="lastRow"/> to alpha values.
    /// Then it reverses the alpha filter of these rows and sets <see cref="LastRow"/> to <paramref name="lastRow"/>.
    /// </summary>
    /// <remarks>
    /// <see cref="DecodeRows"/> uses this path only when <see cref="Use8BDecode"/> is <see langword="true"/>. Then the palette index buffer holds one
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
            // DecodeRows() uses this path only for compressed alpha with one transform, the color indexing transform.
            Vp8LDecoder vp8LDec = this.Vp8LDec!;
            int bitsPerIndex = 8 >> vp8LDec.Transforms[0].Bits;
            ReadOnlySpan<byte> palette = ((ReadOnlySpan<byte>)this.alphaPalette)[..(1 << bitsPerIndex)];
            Buffer2D<byte> indices = vp8LDec.PaletteIndices;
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
    /// The filter of a batch runs while the batch is in the cache too. As in libwebp, the batches start at <see cref="LastRow"/>.
    /// </remarks>
    /// <param name="lastRow">The row after the last row to convert. The method converts the rows from <see cref="LastRow"/>, then sets it.</param>
    private void ExtractAlphaRows(int lastRow)
    {
        // DecodeRows() uses this path only for compressed alpha that needs the ARGB values. Decode() allocates the transform cache for it.
        int width = this.Width;
        Vp8LDecoder vp8LDec = this.Vp8LDec!;
        Span<uint> cache = this.transformCache!.GetSpan();
        for (int firstRow = this.LastRow; firstRow < lastRow; firstRow += WebpConstants.NumArgbCacheRows)
        {
            int batchRows = Math.Min(WebpConstants.NumArgbCacheRows, lastRow - firstRow);
            ReadOnlySpan<uint> argb = WebpLosslessDecoder.ApplyInverseTransforms(vp8LDec, firstRow, batchRows, cache, width);

            // The green channel holds the alpha value.
            for (int y = 0; y < batchRows; y++)
            {
                SimdUtils.ExtractBytes(argb.Slice(y * width, width), this.Alpha.DangerousGetRowSpan(firstRow + y), 1);
            }

            this.UnfilterRows(firstRow, firstRow + batchRows);
        }

        this.LastRow = lastRow;
    }

    /// <summary>
    /// Sets the alpha values of the rows from <see cref="LastRow"/> to the last row to 0 and sets <see cref="LastRow"/> to <see cref="Height"/>.
    /// </summary>
    /// <remarks>
    /// Damaged compressed data stops the decode. As in the other codecs, the rows after the decoded rows get the transparent fill.
    /// </remarks>
    private void ClearRemainingRows()
    {
        for (int y = this.LastRow; y < this.Height; y++)
        {
            this.Alpha.DangerousGetRowSpan(y).Clear();
        }

        this.LastRow = this.Height;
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
    /// The first value has no left or top-left value. With both set to the value above, the gradient is the value above. Each value waits
    /// for the value to its left, so the row is one serial chain. <see cref="GradientUnfilterOperator"/> runs eight values of the chain in
    /// one vector, and the scalar form finishes the row.
    /// </remarks>
    /// <param name="prev">The previous unfiltered row.</param>
    /// <param name="row">The filtered row. On return, the unfiltered row.</param>
    private static void GradientUnfilter(ReadOnlySpan<byte> prev, Span<byte> row)
    {
        ref byte prevRef = ref MemoryMarshal.GetReference(prev);
        ref byte rowRef = ref MemoryMarshal.GetReference(row);
        nuint width = (uint)row.Length;

        // The first value predicts from the value above it.
        rowRef = (byte)(rowRef + prevRef);
        nuint i = 1;

        if (Vector128.IsHardwareAccelerated)
        {
            // Lane 0 holds the left value of the first value of each group of eight. The other lanes are 0.
            Vector128<short> left = Vector128.CreateScalar((short)rowRef);
            for (; i + 8 <= width; i += 8)
            {
                left = GradientUnfilterOperator.Invoke(ref Unsafe.Add(ref prevRef, i), ref Unsafe.Add(ref rowRef, i), left);
            }
        }

        int leftValue = Unsafe.Add(ref rowRef, i - 1);
        for (; i < width; i++)
        {
            leftValue = GradientUnfilterOperator.Invoke(ref Unsafe.Add(ref prevRef, i), ref Unsafe.Add(ref rowRef, i), leftValue);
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
        this.transformCache?.Dispose();
        this.Data.Dispose();
        this.Alpha?.Dispose();
    }

    /// <summary>
    /// Reverses the gradient filter for one value or for eight values of a row. Each value adds clip(left + top - topLeft) modulo 256.
    /// </summary>
    /// <remarks>
    /// All forms give the same values as the scalar form. Each overload reads the top-left value one byte before the top value.
    /// </remarks>
    private static class GradientUnfilterOperator
    {
        /// <summary>
        /// Reverses the gradient filter for one value, in place.
        /// </summary>
        /// <param name="top">The value above, in the previous unfiltered row. The byte before it is the top-left value.</param>
        /// <param name="value">The filtered value. On return, the unfiltered value.</param>
        /// <param name="left">The unfiltered value to the left.</param>
        /// <returns>The unfiltered value, the left value of the next value.</returns>
        [MethodImpl(InliningOptions.ShortMethod)]
        public static int Invoke(ref byte top, ref byte value, int left)
        {
            int unfiltered = (byte)(value + Numerics.ClampToByte(left + top - Unsafe.Subtract(ref top, 1)));
            value = (byte)unfiltered;
            return unfiltered;
        }

        /// <summary>
        /// Reverses the gradient filter for eight values, in place.
        /// </summary>
        /// <remarks>
        /// The form follows the SSE2 form of libwebp. Lane j of the 16-bit gradient holds top - topLeft of value j. Then eight steps follow.
        /// Each step adds the left value in lane j, clips with an unsigned saturating pack to byte j, adds the filtered value, and keeps
        /// byte j. The result of step j, widened, is the left value of step j + 1.
        /// </remarks>
        /// <param name="top">The first value above, in the previous unfiltered row. The byte before it is the first top-left value.</param>
        /// <param name="values">The first of the eight filtered values. On return, the unfiltered values.</param>
        /// <param name="left">Lane 0 holds the unfiltered value to the left of the first value. The other lanes are 0.</param>
        /// <returns>Lane 0 holds the last unfiltered value, the left value of the next group. The other lanes are 0.</returns>
        [MethodImpl(InliningOptions.ShortMethod)]
        public static Vector128<short> Invoke(ref byte top, ref byte values, Vector128<short> left)
        {
            // The low eight bytes of each load hold the eight values of the group.
            Vector128<byte> above = Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<ulong>(ref top)).AsByte();
            Vector128<byte> aboveLeft = Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Subtract(ref top, 1))).AsByte();
            Vector128<byte> filtered = Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<ulong>(ref values)).AsByte();
            Vector128<short> gradient = Vector128.WidenLower(above).AsInt16() - Vector128.WidenLower(aboveLeft).AsInt16();

            Vector128<byte> mask = Vector128.CreateScalar(byte.MaxValue);
            Vector128<byte> output = Vector128<byte>.Zero;
            Vector128<byte> value;
            for (int k = 0; ; k++)
            {
                // Lane k of left + gradient is left + top - topLeft. The pack clips it to [0, 255] in byte k, and the byte addition wraps
                // modulo 256, as the filter requires. The other bytes are not used, so the mask removes them.
                value = (Vector128_.PackUnsignedSaturate(left + gradient, Vector128<short>.Zero) + filtered) & mask;
                output |= value;
                if (k == 7)
                {
                    break;
                }

                // Move the value to byte k + 1, then widen it to lane k + 1, the left value of the next value.
                left = Vector128.WidenLower(Vector128_.ShiftLeftBytesInVector(value, 1)).AsInt16();
                mask = Vector128_.ShiftLeftBytesInVector(mask, 1);
            }

            Unsafe.WriteUnaligned(ref values, output.AsUInt64().ToScalar());

            // Byte 7 holds the last value. Its move to byte 0 makes lane 0 the left value of the next group, because byte 1 is 0.
            return Vector128_.ShiftRightBytesInVector(value, 7).AsInt16();
        }
    }
}
