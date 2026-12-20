// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.
#nullable disable

using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Numerics.Tensors;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Compression;
using SixLabors.ImageSharp.Formats.Webp.BitReader;
using SixLabors.ImageSharp.Formats.Webp.ColorConverters;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// Decoder for lossless webp images. This code is a port of libwebp, which can be found here: https://chromium.googlesource.com/webm/libwebp
/// </summary>
/// <remarks>
/// The lossless specification can be found here:
/// https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification
/// </remarks>
internal sealed class WebpLosslessDecoder
{
    /// <summary>
    /// A bit reader for reading lossless webp streams.
    /// </summary>
    private readonly Vp8LBitReader bitReader;

    /// <summary>
    /// The global configuration.
    /// </summary>
    private readonly Configuration configuration;

    /// <summary>
    /// Used for allocating memory during processing operations.
    /// </summary>
    private readonly MemoryAllocator memoryAllocator;

    /// <summary>
    /// The marker that a packed table entry adds to its bit count when the entry holds a green code that is not a literal.
    /// </summary>
    private const int BitsSpecialMarker = 0x100;

    /// <summary>
    /// The mask of the input bits that index a packed table.
    /// </summary>
    private const uint PackedTableMask = HuffmanUtils.HuffmanPackedTableSize - 1;

    /// <summary>
    /// The exception message for headers or a sub-image that read past the end of the data.
    /// </summary>
    private const string HeadersEndMessage = "The WebP lossless headers end before their last field.";

    /// <summary>
    /// The worst case size of the lookup tables of the red, blue, alpha and distance codes of one Huffman tree group.
    /// </summary>
    /// <remarks>
    /// The red, blue, alpha and distance alphabets have fixed sizes: 256 symbols for red, blue and alpha, and 40 for distance. Their worst case table
    /// sizes are 630 and 410. The green alphabet has 256 green values, 24 length prefix values and the color cache size, from 0 to 2048.
    /// The sizes are for an 8-bit first level lookup, as Mark Adler's tool computes them:
    /// http://www.hdfgroup.org/ftp/lib-external/zlib/zlib-1.2.5/examples/enough.c
    /// </remarks>
    private const int FixedTableSize = (630 * 3) + 410;

    /// <summary>
    /// The worst case size of the lookup tables of one Huffman tree group, for each number of color cache bits from 0 to 11.
    /// </summary>
    private static readonly int[] TableSize =
    [
        FixedTableSize + 654,
        FixedTableSize + 656,
        FixedTableSize + 658,
        FixedTableSize + 662,
        FixedTableSize + 670,
        FixedTableSize + 686,
        FixedTableSize + 718,
        FixedTableSize + 782,
        FixedTableSize + 912,
        FixedTableSize + 1168,
        FixedTableSize + 1680,
        FixedTableSize + 2704
    ];

    /// <summary>
    /// The image data integrity mode of the current header read. <see cref="TryReadHeaders"/> sets it before it reads the headers.
    /// </summary>
    private SegmentIntegrityHandling segmentIntegrityHandling;

    /// <summary>
    /// A value that tells if the decoder created the image before the current headers. <see cref="TryReadHeaders"/> sets it before it reads the headers.
    /// </summary>
    private bool imageExists;

    /// <summary>
    /// Initializes a new instance of the <see cref="WebpLosslessDecoder"/> class.
    /// </summary>
    /// <param name="bitReader">Bitreader to read from the stream.</param>
    /// <param name="memoryAllocator">Used for allocating memory during processing operations.</param>
    /// <param name="configuration">The configuration.</param>
    public WebpLosslessDecoder(Vp8LBitReader bitReader, MemoryAllocator memoryAllocator, Configuration configuration)
    {
        this.bitReader = bitReader;
        this.memoryAllocator = memoryAllocator;
        this.configuration = configuration;
    }

    /// <summary>
    /// Gets the order in which the stream stores the code lengths of the code length code.
    /// </summary>
    /// <remarks>
    /// The data comes from the static data of the assembly, so the property allocates no memory.
    /// </remarks>
    private static ReadOnlySpan<byte> CodeLengthCodeOrder => [17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];

    /// <summary>
    /// Gets a flag for each code of a group: green, red, blue, alpha and distance. The flag is 1 for the red, blue and alpha codes.
    /// A group has a trivial literal only when each flagged code has one symbol.
    /// </summary>
    /// <remarks>
    /// The data comes from the static data of the assembly, so the property allocates no memory.
    /// </remarks>
    private static ReadOnlySpan<byte> LiteralMap => [0, 1, 1, 1, 0];

    /// <summary>
    /// Decodes the pixels of the lossless webp image. The caller reads the headers with <see cref="TryReadHeaders"/> before it calls this method.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="decoder">The decoder that holds the headers.</param>
    /// <param name="pixels">The pixel buffer to store the decoded data.</param>
    /// <param name="width">The width of the image.</param>
    /// <param name="colorProfileConverter">The selected source ICC converter, if available.</param>
    /// <param name="segmentIntegrityHandling">The image data integrity mode. It controls damaged or truncated image data.</param>
    /// <returns>The number of rows from the top that the method wrote. Damaged data in the ignore mode can stop the decode before the last row.</returns>
    public int Decode<TPixel>(
        Vp8LDecoder decoder,
        Buffer2DRegion<TPixel> pixels,
        int width,
        ColorProfileConverter colorProfileConverter,
        SegmentIntegrityHandling segmentIntegrityHandling)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        decoder.AllocatePixels(this.memoryAllocator);

        // DecodePixelValues writes only the complete rows.
        const string message = "The WebP lossless image data is damaged or ends before the last pixel.";
        int rows = this.DecodeImageRows(decoder, segmentIntegrityHandling, message, decoder.Height);
        this.DecodePixelValues(decoder, pixels, width, rows, colorProfileConverter);
        return rows;
    }

    /// <summary>
    /// Reads the transforms, the color cache and the entropy codes of the main image stream.
    /// </summary>
    /// <remarks>
    /// These headers come before all pixels. If they are damaged, the decoder cannot decode a pixel. As in libwebp, the decoder reads them before it creates
    /// the image. The bit reader keeps the end-of-data state, so one check after the headers finds headers that end early.
    /// </remarks>
    /// <param name="decoder">The decoder. Its width and height are the size of the image.</param>
    /// <param name="segmentIntegrityHandling">The image data integrity mode. It controls damaged headers.</param>
    /// <param name="imageExists">
    /// A value that tells if the decoder created the image before these headers. Before the image exists, the method throws for damaged headers in each mode.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if the headers are valid. <see langword="false"/> if they are damaged, the image exists and the mode ignores image data errors.
    /// </returns>
    /// <exception cref="InvalidImageContentException">
    /// The headers are damaged, and the image does not exist or the mode does not ignore image data errors.
    /// </exception>
    public bool TryReadHeaders(Vp8LDecoder decoder, SegmentIntegrityHandling segmentIntegrityHandling, bool imageExists)
    {
        this.segmentIntegrityHandling = segmentIntegrityHandling;
        this.imageExists = imageExists;
        if (!this.TryReadImageStreamHeaders(decoder, decoder.Width, decoder.Height, true))
        {
            return false;
        }

        if (this.bitReader.IsEndOfStream())
        {
            segmentIntegrityHandling.ThrowOrIgnoreImageDataError(imageExists, HeadersEndMessage);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Decodes the entropy-coded pixels of the main image stream into the pixel buffer of the decoder, from <see cref="Vp8LDecoder.LastPixel"/> up to
    /// <paramref name="lastRow"/>.
    /// </summary>
    /// <remarks>
    /// libwebp reports an error when the data ends before the last pixel, or when a read goes past the end. The method keeps the pixels that it decodes before
    /// the damage. As in libwebp, the lossy alpha decoder calls the method once for each macroblock row, and each call continues where the call before it
    /// stopped. A decode that stops at <paramref name="lastRow"/> is not damage.
    /// </remarks>
    /// <param name="decoder">The decoder. <see cref="TryReadHeaders"/> read its headers.</param>
    /// <param name="segmentIntegrityHandling">The image data integrity mode. It controls damaged or truncated data.</param>
    /// <param name="message">The exception message for damaged or truncated data.</param>
    /// <param name="lastRow">The row after the last row to decode. It is not more than the height of the decoder.</param>
    /// <returns>
    /// The number of complete rows from the top. It is at least <paramref name="lastRow"/>, unless the data is damaged. A backward reference can end after
    /// <paramref name="lastRow"/>, so it can be more. The color indexing transform packs the pixels of a row. Thus, the width of the decoder can be less
    /// than the image width, but each packed row is one image row.
    /// </returns>
    /// <exception cref="InvalidImageContentException">
    /// The data is damaged or truncated, and the mode does not ignore image data errors.
    /// </exception>
    public int DecodeImageRows(Vp8LDecoder decoder, SegmentIntegrityHandling segmentIntegrityHandling, string message, int lastRow)
    {
        int decodedPixels = this.DecodeImageData(decoder, decoder.Pixels, decoder.LastPixel, lastRow);
        decoder.LastPixel = decodedPixels;
        if (decodedPixels < decoder.Width * lastRow || this.bitReader.IsEndOfStream())
        {
            segmentIntegrityHandling.ThrowOrIgnoreImageDataError(message);
        }

        return decodedPixels / decoder.Width;
    }

    /// <summary>
    /// Reads the headers of an image stream: the transforms of the main stream, the color cache and the entropy codes.
    /// </summary>
    /// <remarks>
    /// Each check reports damage through the integrity mode at the place where it finds the damage. The method then returns <see langword="false"/>, and each
    /// caller returns <see langword="false"/> too.
    /// </remarks>
    /// <param name="decoder">The decoder.</param>
    /// <param name="xSize">The width of the image stream.</param>
    /// <param name="ySize">The height of the image stream.</param>
    /// <param name="isLevel0">A value that tells if the stream is the main image stream.</param>
    /// <returns><see langword="true"/> if the headers are valid. Otherwise <see langword="false"/>.</returns>
    private bool TryReadImageStreamHeaders(Vp8LDecoder decoder, int xSize, int ySize, bool isLevel0)
    {
        int transformXSize = xSize;
        int transformYSize = ySize;
        int numberOfTransformsPresent = 0;
        if (isLevel0)
        {
            decoder.Transforms = new List<Vp8LTransform>(WebpConstants.MaxNumberOfTransforms);

            // The next bit tells if a transform is present. TryReadTransformation rejects a transform type that it read before, so the stream has at most the
            // four transform types.
            while (this.bitReader.ReadBit())
            {
                if (!this.TryReadTransformation(transformXSize, transformYSize, decoder))
                {
                    return false;
                }

                if (decoder.Transforms[numberOfTransformsPresent].TransformType == Vp8LTransformType.ColorIndexingTransform)
                {
                    transformXSize = LosslessUtils.SubSampleSize(transformXSize, decoder.Transforms[numberOfTransformsPresent].Bits);
                }

                numberOfTransformsPresent++;
            }
        }
        else
        {
            // The metadata before belongs to the main image headers or to a sub-image that is complete, so nothing reads its tables again.
            decoder.Metadata?.Dispose();
            decoder.Metadata = new Vp8LMetadata();
        }

        // Color cache.
        bool isColorCachePresent = this.bitReader.ReadBit();
        int colorCacheBits = 0;
        int colorCacheSize = 0;
        if (isColorCachePresent)
        {
            colorCacheBits = (int)this.bitReader.ReadValue(4);

            // Note: According to webpinfo color cache bits of 11 are valid, even though 10 is defined in the source code as maximum.
            // That is why 11 bits is also considered valid here.
            bool colorCacheBitsIsValid = colorCacheBits is >= 1 and <= WebpConstants.MaxColorCacheBits + 1;
            if (!colorCacheBitsIsValid)
            {
                this.segmentIntegrityHandling.ThrowOrIgnoreImageDataError(this.imageExists, "Invalid color cache bits found");
                return false;
            }
        }

        // Read the Huffman codes (may recurse).
        if (!this.TryReadHuffmanCodes(decoder, transformXSize, transformYSize, colorCacheBits, isLevel0))
        {
            return false;
        }

        decoder.Metadata.ColorCacheSize = colorCacheSize;

        // Finish setting up the color-cache.
        if (isColorCachePresent)
        {
            decoder.Metadata.SetColorCache(this.memoryAllocator.Allocate<uint>(1 << colorCacheBits, AllocationOptions.Clean), colorCacheBits);
            colorCacheSize = 1 << colorCacheBits;
            decoder.Metadata.ColorCacheSize = colorCacheSize;
        }
        else
        {
            decoder.Metadata.ColorCacheSize = 0;
        }

        UpdateDecoder(decoder, transformXSize, transformYSize);
        return true;
    }

    /// <summary>
    /// Decodes a sub-image stream: the entropy image, the transform data or the color map.
    /// </summary>
    /// <remarks>
    /// As in libwebp, a sub-image is valid only when the decode writes each value and no read goes past the end of the data. Thus the method
    /// returns no sub-image with values that the decode did not write.
    /// </remarks>
    /// <param name="decoder">The decoder.</param>
    /// <param name="xSize">The width of the sub-image.</param>
    /// <param name="ySize">The height of the sub-image.</param>
    /// <param name="pixelData">The decoded sub-image. The caller owns it.</param>
    /// <returns><see langword="true"/> if the sub-image is valid. Otherwise <see langword="false"/>.</returns>
    private bool TryDecodeSubImage(Vp8LDecoder decoder, int xSize, int ySize, [NotNullWhen(true)] out IMemoryOwner<uint> pixelData)
    {
        pixelData = null;
        if (!this.TryReadImageStreamHeaders(decoder, xSize, ySize, false))
        {
            return false;
        }

        // The allocation is not clean. DecodeImageData writes the values in order. It reads only the values before the next value to write. A backward
        // reference starts at or after the first value, and the color cache gets only decoded values. The method keeps the sub-image only when the
        // decode writes each value. Thus no caller reads a value that the decode did not write.
        int totalPixels = decoder.Width * decoder.Height;
        IMemoryOwner<uint> data = this.memoryAllocator.Allocate<uint>(totalPixels);
        using Buffer2D<uint> view = Buffer2D<uint>.WrapMemory(data.Memory, decoder.Width, decoder.Height);
        int decodedPixels = this.DecodeImageData(decoder, view, 0, decoder.Height);
        bool endOfStream = this.bitReader.IsEndOfStream();
        if (decodedPixels < totalPixels || endOfStream)
        {
            data.Dispose();

            // DecodeImageData stops early at the end of the data or at a code that is not valid.
            string message = endOfStream ? HeadersEndMessage : "The WebP lossless sub-image has a code that is not valid.";
            this.segmentIntegrityHandling.ThrowOrIgnoreImageDataError(this.imageExists, message);
            return false;
        }

        pixelData = data;
        return true;
    }

    /// <summary>
    /// Applies the inverse transforms and writes the decoded rows to the pixel buffer.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="decoder">The decoder that holds the decoded pixels.</param>
    /// <param name="pixels">The pixel buffer to write to.</param>
    /// <param name="width">The width of the image.</param>
    /// <param name="height">The number of rows to write. The method does not change the rows after them.</param>
    /// <param name="colorProfileConverter">The selected source ICC converter, if available.</param>
    private void DecodePixelValues<TPixel>(
        Vp8LDecoder decoder,
        Buffer2DRegion<TPixel> pixels,
        int width,
        int height,
        ColorProfileConverter colorProfileConverter)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using IMemoryOwner<uint> cacheOwner = AllocateTransformCache(this.memoryAllocator, width);
        Span<uint> cache = cacheOwner.GetSpan();
        using IMemoryOwner<Vector4> vectorOwner = colorProfileConverter is null
            ? null
            : this.memoryAllocator.Allocate<Vector4>(width);

        Span<Vector4> vectors = vectorOwner is null ? Span<Vector4>.Empty : vectorOwner.Memory.Span;

        WebpColorConverterBase colorConverter = WebpColorConverterBase.GetConverter(WebpColorType.Rgba);
        PixelOperations<TPixel> pixelOperations = PixelOperations<TPixel>.Instance;

        for (int firstRow = 0; firstRow < height; firstRow += WebpConstants.NumArgbCacheRows)
        {
            int rowCount = Math.Min(WebpConstants.NumArgbCacheRows, height - firstRow);
            ReadOnlySpan<Bgra32> batch = MemoryMarshal.Cast<uint, Bgra32>(ApplyInverseTransforms(decoder, firstRow, rowCount, cache, width));
            for (int y = 0; y < rowCount; y++)
            {
                ReadOnlySpan<Bgra32> source = batch.Slice(y * width, width);
                Span<TPixel> pixelRow = pixels.DangerousGetRowSpan(firstRow + y)[..width];
                if (colorProfileConverter is null)
                {
                    pixelOperations.From(this.configuration, source, pixelRow);
                }
                else
                {
                    // ICC transforms straight vectors. The vectors are straight RGBA, so TPixel applies its own alpha representation.
                    Span<Vector4> row = vectors[..width];
                    colorConverter.ConvertToRgb(source, colorProfileConverter, row);
                    pixelOperations.FromVector4WithoutCompanding(this.configuration, row, pixelRow, PixelVectorRepresentation.UnassociatedNormalized);
                }
            }
        }
    }

    /// <summary>
    /// Decodes the entropy coded pixels of an image or of a sub-image.
    /// </summary>
    /// <remarks>
    /// The decode stops when the data ends, or at a code or a backward reference that is not valid.
    /// The caller decides how to report the damage. The method keeps the pixels that it decodes before the damage.
    /// As in libwebp, the decode can also stop at a row and continue later from the returned position. Before such a stop, all pixels go into the color
    /// cache. Thus the next call starts with the same cache as one decode of all pixels.
    /// </remarks>
    /// <param name="decoder">The decoder.</param>
    /// <param name="pixelData">
    /// The pixel data to decode to. It has the size of the stream. As in the JPEG decoder, the rows can be in several pooled buffers, and each buffer holds
    /// whole rows.
    /// </param>
    /// <param name="startPixel">The first pixel to decode: 0, or the position that the call before this call returned.</param>
    /// <param name="lastRow">The row after the last row to decode. The height of the stream decodes all pixels.</param>
    /// <returns>
    /// The position after the last decoded pixel. It is at least the start of <paramref name="lastRow"/>, unless the data is damaged. A backward reference can
    /// end after that start.
    /// </returns>
    public int DecodeImageData(Vp8LDecoder decoder, Buffer2D<uint> pixelData, int startPixel, int lastRow)
    {
        const int lenCodeLimit = WebpConstants.NumLiteralCodes + WebpConstants.NumLengthCodes;
        int width = decoder.Width;
        int totalPixels = width * decoder.Height;
        int lastPixel = width * lastRow;
        DebugGuard.IsTrue(pixelData.Width == width && pixelData.Height == decoder.Height, "The pixel data has the size of the stream.");

        // A backward reference of an earlier call can end after the rows of this call. Then the rows are already decoded.
        if (startPixel >= lastPixel)
        {
            return startPixel;
        }

        // Decode into one contiguous block of whole rows at a time.
        // buffer covers flat pixel indices [bufferStart, bufferEnd), so pixel index p writes to buffer[p - bufferStart].
        // On a single-segment image, buffer covers all remaining rows and the loop never reloads it.
        int row = startPixel / width;
        Span<uint> buffer = pixelData.DangerousGetRows(row, out _);
        int bufferStart = row * width;
        int bufferEnd = bufferStart + buffer.Length;

        Vp8LMetadata metadata = decoder.Metadata;
        int colorCacheLimit = lenCodeLimit + metadata.ColorCacheSize;
        int mask = metadata.HuffmanMask;
        GetEntropyImage(metadata, out ReadOnlySpan<uint> huffmanImage, out int huffmanXSize, out int huffmanBits);
        Span<HuffmanTreeGroup> groups = metadata.HTreeGroups.GetSpan();
        ref HuffmanCode tables = ref MemoryMarshal.GetReference(metadata.HuffmanTables.GetSpan());

        // A group reads its packed table only when the group uses one, so the reference is not read when the image has no packed table.
        Span<HuffmanCode> packedTableSpan = metadata.PackedTables is null ? Span<HuffmanCode>.Empty : metadata.PackedTables.GetSpan();
        ref HuffmanCode packedTables = ref MemoryMarshal.GetReference(packedTableSpan);
        ref uint pixels = ref MemoryMarshal.GetReference(buffer);

        // The color cache is filled only when a cache code needs it. The pixels after the last fill go into the cache in their order, so the cache has the
        // same content as a cache that gets each pixel at once.
        Span<uint> cacheColors = metadata.ColorCacheColors is null ? default : metadata.ColorCacheColors.GetSpan();
        int cacheShift = metadata.ColorCacheShift;

        // The bit state stays in locals, so the JIT can keep it in registers.
        ref byte data = ref MemoryMarshal.GetReference(this.bitReader.Data.Memory.Span);
        int dataLength = this.bitReader.Length;
        this.bitReader.LoadState(out ulong bits, out int bitCount, out int next);

        // A call that continues a decode starts with all earlier pixels in the color cache.
        int decodedPixels = startPixel;
        int col = startPixel % width;
        int lastCached = startPixel;

        // The end of the data gives zero bits, so the loop checks for it only at each row end and after each copy. The pixels before the last check that
        // passed use only real data. The start passed that check in the call before this call.
        int checkedPixels = startPixel;
        ref HuffmanTreeGroup group = ref groups[(int)huffmanImage[(huffmanXSize * (row >> huffmanBits)) + (col >> huffmanBits)]];
        while (decodedPixels < lastPixel)
        {
            if ((col & mask) == 0)
            {
                group = ref groups[(int)huffmanImage[(huffmanXSize * (row >> huffmanBits)) + (col >> huffmanBits)]];
            }

            uint pixel;
            if (group.IsTrivialCode)
            {
                pixel = group.LiteralArb;
            }
            else
            {
                Vp8LBitReader.Refill(ref data, dataLength, ref bits, ref bitCount, ref next);
                int code;
                if (group.UsePackedTable)
                {
                    // A packed entry holds a whole literal pixel, or a green code that is not a literal. The marker on the bit count tells which.
                    ref HuffmanCode packed = ref Unsafe.Add(ref packedTables, (uint)group.PackedTable + ((uint)bits & PackedTableMask));
                    if (packed.BitsUsed < BitsSpecialMarker)
                    {
                        Vp8LBitReader.Skip(packed.BitsUsed, ref bits, ref bitCount);
                        pixel = packed.Value;
                        code = -1;
                    }
                    else
                    {
                        Vp8LBitReader.Skip(packed.BitsUsed - BitsSpecialMarker, ref bits, ref bitCount);
                        pixel = 0;
                        code = (int)packed.Value;
                    }
                }
                else
                {
                    pixel = 0;
                    code = ReadSymbol(ref Unsafe.Add(ref tables, (uint)group.Green), ref bits, ref bitCount);
                }

                if (code < WebpConstants.NumLiteralCodes)
                {
                    // A negative code tells that the packed table gave the whole pixel.
                    if (code >= 0)
                    {
                        if (group.IsTrivialLiteral)
                        {
                            pixel = group.LiteralArb | ((uint)code << 8);
                        }
                        else
                        {
                            // Green and red use at most 30 of the 32 or more bits. The refill gives the bits for blue and alpha.
                            int red = ReadSymbol(ref Unsafe.Add(ref tables, (uint)group.Red), ref bits, ref bitCount);
                            Vp8LBitReader.Refill(ref data, dataLength, ref bits, ref bitCount, ref next);
                            int blue = ReadSymbol(ref Unsafe.Add(ref tables, (uint)group.Blue), ref bits, ref bitCount);
                            uint alpha = group.IsTrivialAlpha
                                ? group.TrivialAlpha
                                : (uint)(byte)ReadSymbol(ref Unsafe.Add(ref tables, (uint)group.Alpha), ref bits, ref bitCount) << 24;

                            pixel = alpha | (uint)(((byte)red << 16) | ((byte)code << 8) | (byte)blue);
                        }
                    }
                }
                else if (code < lenCodeLimit)
                {
                    // A backward reference. Green and the length extra bits use at most 25 of the 32 or more bits. A refill comes before the distance code and
                    // before its extra bits, which use at most 15 and 18 bits.
                    int length = ReadPrefixValue(code - WebpConstants.NumLiteralCodes, ref bits, ref bitCount);
                    Vp8LBitReader.Refill(ref data, dataLength, ref bits, ref bitCount, ref next);
                    int distSymbol = ReadSymbol(ref Unsafe.Add(ref tables, (uint)group.Dist), ref bits, ref bitCount);
                    Vp8LBitReader.Refill(ref data, dataLength, ref bits, ref bitCount, ref next);
                    int dist = PlaneCodeToDistance(width, ReadPrefixValue(distSymbol, ref bits, ref bitCount));

                    // libwebp rejects a reference that starts before the first pixel or that ends after the last pixel.
                    if (dist > decodedPixels || length > totalPixels - decodedPixels)
                    {
                        break;
                    }

                    if (dist <= decodedPixels - bufferStart && length <= bufferEnd - decodedPixels)
                    {
                        // The source and the destination are in the current buffer.
                        CopyBlock(buffer, decodedPixels - bufferStart, dist, length);
                    }
                    else
                    {
                        CopyBlock(pixelData, decodedPixels, dist, length);
                    }

                    decodedPixels += length;
                    col += length;
                    while (col >= width)
                    {
                        col -= width;
                        row++;
                    }

                    // If the copy ended in a later backing segment, load the contiguous row block starting at the new row.
                    // The loop above already advanced row to match decodedPixels / width, so row * width is the block start.
                    if (decodedPixels >= bufferEnd && decodedPixels < totalPixels)
                    {
                        buffer = pixelData.DangerousGetRows(row, out _);
                        bufferStart = row * width;
                        bufferEnd = bufferStart + buffer.Length;
                        pixels = ref MemoryMarshal.GetReference(buffer);
                    }

                    if (Vp8LBitReader.IsEndOfStream(dataLength, bitCount, next))
                    {
                        break;
                    }

                    checkedPixels = decodedPixels;

                    // The next pixel starts a new tile when its column is a multiple of the tile size. Then the loop selects the group.
                    if ((col & mask) != 0)
                    {
                        group = ref groups[(int)huffmanImage[(huffmanXSize * (row >> huffmanBits)) + (col >> huffmanBits)]];
                    }

                    continue;
                }
                else if (code < colorCacheLimit)
                {
                    // A color cache code. The code is less than colorCacheLimit, so the cache exists and the key is in range.
                    ref uint cache = ref MemoryMarshal.GetReference(cacheColors);
                    if (lastCached < bufferStart)
                    {
                        // Pixels from lastCached up to bufferStart live in an earlier backing segment.
                        // Fill those pixels into the color cache before scanning the current buffer.
                        FillColorCache(pixelData, lastCached, bufferStart, cacheColors, cacheShift);
                        lastCached = bufferStart;
                    }

                    for (; lastCached < decodedPixels; lastCached++)
                    {
                        uint cached = Unsafe.Add(ref pixels, (uint)(lastCached - bufferStart));
                        Unsafe.Add(ref cache, (uint)ColorCache.HashPix(cached, cacheShift)) = cached;
                    }

                    pixel = Unsafe.Add(ref cache, (uint)(code - lenCodeLimit));
                }
                else
                {
                    // The code is not valid.
                    break;
                }
            }

            Unsafe.Add(ref pixels, (uint)(decodedPixels - bufferStart)) = pixel;
            decodedPixels++;
            if (++col == width)
            {
                col = 0;
                row++;
                if (Vp8LBitReader.IsEndOfStream(dataLength, bitCount, next))
                {
                    break;
                }

                checkedPixels = decodedPixels;

                // Each backing segment holds whole rows, so a segment ends only at a row end.
                // Load the next contiguous row block when decodedPixels reaches bufferEnd.
                if (decodedPixels == bufferEnd && decodedPixels < totalPixels)
                {
                    buffer = pixelData.DangerousGetRows(row, out _);
                    bufferStart = row * width;
                    bufferEnd = bufferStart + buffer.Length;
                    pixels = ref MemoryMarshal.GetReference(buffer);
                }
            }
        }

        this.bitReader.StoreState(bits, bitCount, next);

        // A decode that stops at lastRow continues in a later call. That call starts with all earlier pixels in the color cache.
        if (decodedPixels >= lastPixel && decodedPixels < totalPixels && !cacheColors.IsEmpty)
        {
            FillColorCache(pixelData, lastCached, decodedPixels, cacheColors, cacheShift);
        }

        // Pixels that used bits after the end of the data are not valid.
        return Vp8LBitReader.IsEndOfStream(dataLength, bitCount, next) ? checkedPixels : decodedPixels;
    }

    /// <summary>
    /// Reads the entropy image, if present, and the Huffman codes of each group.
    /// </summary>
    /// <param name="decoder">The decoder.</param>
    /// <param name="xSize">The width of the image stream.</param>
    /// <param name="ySize">The height of the image stream.</param>
    /// <param name="colorCacheBits">The color cache bits.</param>
    /// <param name="allowRecursion">A value that tells if the stream can have an entropy image.</param>
    /// <returns><see langword="true"/> if the codes are valid. Otherwise <see langword="false"/>.</returns>
    private bool TryReadHuffmanCodes(Vp8LDecoder decoder, int xSize, int ySize, int colorCacheBits, bool allowRecursion)
    {
        // If the next bit is zero, there is only one meta Huffman code used everywhere in the image. No more data is stored.
        // If this bit is one, the image uses multiple meta Huffman codes. These meta Huffman codes are stored as an entropy image.
        if (allowRecursion && this.bitReader.ReadBit())
        {
            // Use meta Huffman codes.
            int huffmanPrecision = (int)(this.bitReader.ReadValue(3) + 2);
            int huffmanXSize = LosslessUtils.SubSampleSize(xSize, huffmanPrecision);
            int huffmanYSize = LosslessUtils.SubSampleSize(ySize, huffmanPrecision);

            if (!this.TryDecodeSubImage(decoder, huffmanXSize, huffmanYSize, out IMemoryOwner<uint> huffmanImage))
            {
                return false;
            }

            // TryDecodeSubImage allocates exactly one value for each tile.
            Span<uint> huffmanImageSpan = huffmanImage.GetSpan();
            decoder.Metadata.HuffmanSubSampleBits = huffmanPrecision;

            // The group index of a tile is in the red and green bytes of its value. The group count is the largest index plus one.
            TensorPrimitives.ShiftRightLogical(huffmanImageSpan, 8, huffmanImageSpan);
            TensorPrimitives.BitwiseAnd(huffmanImageSpan, 0xffffu, huffmanImageSpan);
            int numHTreeGroupsMax = (int)TensorPrimitives.Max(huffmanImageSpan) + 1;
            decoder.Metadata.HuffmanImage = huffmanImage;

            // A stream can name up to 65536 groups with one tile. Thus, when the largest index is large, or larger than the tile count, the
            // used indices map to a dense range in tile order, and only the used groups get tables. The codes of an unused group are read and
            // checked, but not stored. The value 200 is above the group count of usual encoders. This is the rule of libwebp.
            if (numHTreeGroupsMax <= 200 && numHTreeGroupsMax <= huffmanImageSpan.Length)
            {
                return this.TryReadHuffmanGroups(decoder, colorCacheBits, numHTreeGroupsMax, numHTreeGroupsMax, default);
            }

            // The map from the group index of the entropy image to the dense index of the stored group. -1 marks an unused index.
            using IMemoryOwner<int> mappingOwner = this.memoryAllocator.Allocate<int>(numHTreeGroupsMax);
            Span<int> mapping = mappingOwner.GetSpan()[..numHTreeGroupsMax];
            mapping.Fill(-1);
            int numHTreeGroups = 0;
            for (int i = 0; i < huffmanImageSpan.Length; i++)
            {
                ref int mappedGroup = ref mapping[(int)huffmanImageSpan[i]];
                if (mappedGroup == -1)
                {
                    mappedGroup = numHTreeGroups++;
                }

                huffmanImageSpan[i] = (uint)mappedGroup;
            }

            // With one used group, the entropy image selects nothing, so the decode does not read it.
            if (numHTreeGroups == 1)
            {
                decoder.Metadata.HuffmanImage = null;
                huffmanImage.Dispose();
                decoder.Metadata.HuffmanSubSampleBits = 0;
            }

            return this.TryReadHuffmanGroups(decoder, colorCacheBits, numHTreeGroups, numHTreeGroupsMax, mapping);
        }

        return this.TryReadHuffmanGroups(decoder, colorCacheBits, 1, 1, default);
    }

    /// <summary>
    /// Reads the Huffman codes of each group and builds the tables of the used groups.
    /// </summary>
    /// <param name="decoder">The decoder that gets the tables and the groups.</param>
    /// <param name="colorCacheBits">The color cache bits.</param>
    /// <param name="numHTreeGroups">The number of stored groups.</param>
    /// <param name="numHTreeGroupsMax">The number of groups in the stream: the largest group index of the entropy image plus one.</param>
    /// <param name="mapping">
    /// The map from each group index of the stream to the index of its stored group, with -1 for an unused group. It is empty when each group is
    /// stored at its own index.
    /// </param>
    /// <returns><see langword="true"/> if the codes are valid. Otherwise <see langword="false"/>.</returns>
    private bool TryReadHuffmanGroups(Vp8LDecoder decoder, int colorCacheBits, int numHTreeGroups, int numHTreeGroupsMax, ReadOnlySpan<int> mapping)
    {
        // Find maximum alphabet size for the hTree group.
        int maxAlphabetSize = 0;
        for (int j = 0; j < WebpConstants.HuffmanCodesPerMetaCode; j++)
        {
            int alphabetSize = WebpConstants.AlphabetSize[j];
            if (j == 0 && colorCacheBits > 0)
            {
                alphabetSize += 1 << colorCacheBits;
            }

            if (maxAlphabetSize < alphabetSize)
            {
                maxAlphabetSize = alphabetSize;
            }
        }

        // Each Huffman group has five codes, and each code needs at least 4 bits.
        // libwebp rejects a stream with fewer bits left before it allocates the tables.
        if (this.bitReader.MaxBitsLeft < (ulong)numHTreeGroupsMax * 20)
        {
            this.segmentIntegrityHandling.ThrowOrIgnoreImageDataError(this.imageExists, "The WebP lossless data ends before the Huffman codes of each group.");
            return false;
        }

        // The table build writes each entry of the tables that it builds, and the decode reads only those entries. Thus the tables need no clear.
        // The decoder accepts only complete codes, so the build writes each entry of the root table and of the second-level tables.
        // The metadata owns the tables at once, so the decoder disposes them also when a code is not valid. With a map, one more group of tables
        // after the stored groups is the scratch table for the codes of the unused groups.
        int tableSize = TableSize[colorCacheBits];
        int storedTableSize = numHTreeGroups * tableSize;
        decoder.Metadata.SetHuffmanTables(this.memoryAllocator.Allocate<HuffmanCode>(storedTableSize + (mapping.IsEmpty ? 0 : tableSize)));
        Span<HuffmanCode> huffmanTables = decoder.Metadata.HuffmanTables.GetSpan()[..storedTableSize];
        Span<HuffmanCode> unusedGroupTable = mapping.IsEmpty ? default : decoder.Metadata.HuffmanTables.GetSpan().Slice(storedTableSize, tableSize);

        // The loop below sets the offsets and the flags of each group. It sets the literal and the packed table offset only for a group whose flags read
        // them, so the groups need no clear.
        decoder.Metadata.SetHTreeGroups(this.memoryAllocator.Allocate<HuffmanTreeGroup>(numHTreeGroups));
        Span<HuffmanTreeGroup> hTreeGroups = decoder.Metadata.HTreeGroups.GetSpan();
        Span<HuffmanCode> huffmanTable = huffmanTables;

        // TryReadHuffmanCode clears the code lengths of each code before it reads them, and the table build writes the sorted symbols first.
        using IMemoryOwner<int> codeLengthsOwner = this.memoryAllocator.Allocate<int>(maxAlphabetSize);
        using IMemoryOwner<int> sortedOwner = this.memoryAllocator.Allocate<int>(maxAlphabetSize);
        Span<int> codeLengths = codeLengthsOwner.GetSpan();
        Span<int> sorted = sortedOwner.GetSpan();

        // HuffmanCodesPerMetaCode is 5.
        InlineArray5<int> offsetStorage = default;
        Span<int> offsets = offsetStorage;
        int packedGroups = 0;
        for (int i = 0; i < numHTreeGroupsMax; i++)
        {
            if (!mapping.IsEmpty && mapping[i] == -1)
            {
                // The entropy image does not use this group. Its codes must be valid, but the decode never reads their tables.
                for (int j = 0; j < WebpConstants.HuffmanCodesPerMetaCode; j++)
                {
                    int alphabetSize = WebpConstants.AlphabetSize[j];
                    if (j == 0 && colorCacheBits > 0)
                    {
                        alphabetSize += 1 << colorCacheBits;
                    }

                    if (!this.TryReadHuffmanCode(alphabetSize, codeLengths, sorted, unusedGroupTable, out _))
                    {
                        return false;
                    }
                }

                continue;
            }

            ref HuffmanTreeGroup hTreeGroup = ref hTreeGroups[mapping.IsEmpty ? i : mapping[i]];
            int totalSize = 0;
            bool isTrivialLiteral = true;
            int maxBits = 0;
            for (int j = 0; j < WebpConstants.HuffmanCodesPerMetaCode; j++)
            {
                int alphabetSize = WebpConstants.AlphabetSize[j];
                if (j == 0 && colorCacheBits > 0)
                {
                    alphabetSize += 1 << colorCacheBits;
                }

                if (!this.TryReadHuffmanCode(alphabetSize, codeLengths, sorted, huffmanTable, out int size))
                {
                    return false;
                }

                offsets[j] = huffmanTables.Length - huffmanTable.Length;
                HuffmanCode huffTableZero = huffmanTable[0];
                if (isTrivialLiteral && LiteralMap[j] == 1)
                {
                    isTrivialLiteral = huffTableZero.BitsUsed == 0;
                }

                totalSize += huffTableZero.BitsUsed;
                huffmanTable = huffmanTable[size..];

                if (j <= HuffmanIndex.Alpha)
                {
                    maxBits += TensorPrimitives.Max(codeLengths[..alphabetSize]);
                }
            }

            hTreeGroup.Green = offsets[HuffmanIndex.Green];
            hTreeGroup.Red = offsets[HuffmanIndex.Red];
            hTreeGroup.Blue = offsets[HuffmanIndex.Blue];
            hTreeGroup.Alpha = offsets[HuffmanIndex.Alpha];
            hTreeGroup.Dist = offsets[HuffmanIndex.Dist];
            hTreeGroup.IsTrivialLiteral = isTrivialLiteral;
            hTreeGroup.IsTrivialAlpha = huffmanTables[hTreeGroup.Alpha].BitsUsed == 0;
            hTreeGroup.TrivialAlpha = huffmanTables[hTreeGroup.Alpha].Value << 24;
            hTreeGroup.IsTrivialCode = false;
            if (isTrivialLiteral)
            {
                uint red = huffmanTables[hTreeGroup.Red].Value;
                uint blue = huffmanTables[hTreeGroup.Blue].Value;
                uint green = huffmanTables[hTreeGroup.Green].Value;
                uint alpha = huffmanTables[hTreeGroup.Alpha].Value;
                hTreeGroup.LiteralArb = (alpha << 24) | (red << 16) | blue;
                if (totalSize == 0 && green < WebpConstants.NumLiteralCodes)
                {
                    hTreeGroup.IsTrivialCode = true;
                    hTreeGroup.LiteralArb |= green << 8;
                }
            }

            hTreeGroup.UsePackedTable = !hTreeGroup.IsTrivialCode && maxBits < HuffmanUtils.HuffmanPackedBits;
            if (hTreeGroup.UsePackedTable)
            {
                hTreeGroup.PackedTable = packedGroups * (int)HuffmanUtils.HuffmanPackedTableSize;
                packedGroups++;
            }
        }

        // The packed tables need the tables of their group, so they are built after all groups. BuildPackedTable writes each entry of the table of its
        // group, so the tables need no clear.
        int packedSize = packedGroups * (int)HuffmanUtils.HuffmanPackedTableSize;
        decoder.Metadata.SetPackedTables(packedGroups == 0 ? null : this.memoryAllocator.Allocate<HuffmanCode>(packedSize));
        for (int i = 0; i < numHTreeGroups; i++)
        {
            HuffmanTreeGroup hTreeGroup = hTreeGroups[i];
            if (hTreeGroup.UsePackedTable)
            {
                Span<HuffmanCode> packedTable = decoder.Metadata.PackedTables.GetSpan().Slice(hTreeGroup.PackedTable, (int)HuffmanUtils.HuffmanPackedTableSize);
                BuildPackedTable(huffmanTables, hTreeGroup, packedTable);
            }
        }

        decoder.Metadata.NumHTreeGroups = numHTreeGroups;
        return true;
    }

    /// <summary>
    /// Reads one Huffman code and builds its table.
    /// </summary>
    /// <param name="alphabetSize">The alphabet size.</param>
    /// <param name="codeLengths">The code lengths.</param>
    /// <param name="sorted">The scratch buffer of the table build, with at least one entry for each symbol.</param>
    /// <param name="table">The table to build.</param>
    /// <param name="size">The size of the built table.</param>
    /// <returns><see langword="true"/> if the code is valid. Otherwise <see langword="false"/>.</returns>
    private bool TryReadHuffmanCode(int alphabetSize, Span<int> codeLengths, Span<int> sorted, Span<HuffmanCode> table, out int size)
    {
        size = 0;
        bool simpleCode = this.bitReader.ReadBit();
        codeLengths[..alphabetSize].Clear();

        if (simpleCode)
        {
            // (i) Simple Code Length Code.
            // This variant is used in the special case when only 1 or 2 Huffman code lengths are non-zero,
            // and are in the range of[0, 255]. All other Huffman code lengths are implicitly zeros.

            // Read symbols, codes & code lengths directly.
            uint numSymbols = this.bitReader.ReadValue(1) + 1;
            uint firstSymbolLenCode = this.bitReader.ReadValue(1);

            // The first code is either 1 bit or 8 bit code.
            int symbol = (int)this.bitReader.ReadValue(firstSymbolLenCode == 0 ? 1 : 8);
            codeLengths[symbol] = 1;

            // The second code (if present), is always 8 bit long.
            if (numSymbols == 2)
            {
                symbol = (int)this.bitReader.ReadValue(8);
                codeLengths[symbol] = 1;
            }
        }
        else
        {
            // (ii) Normal Code Length Code: num_code_lengths gives the number of code lengths. The other code lengths, in the order of CodeLengthCodeOrder,
            // are 0. The 4-bit count plus 4 is at most 19, the number of code length codes.
            // The 19 entries are the code length codes, one for each entry of CodeLengthCodeOrder. The default value of an inline array is zero.
            InlineArray19<int> codeLengthCodeLengthStorage = default;
            Span<int> codeLengthCodeLengths = codeLengthCodeLengthStorage;
            uint numCodes = this.bitReader.ReadValue(4) + 4;
            for (int i = 0; i < numCodes; i++)
            {
                codeLengthCodeLengths[CodeLengthCodeOrder[i]] = (int)this.bitReader.ReadValue(3);
            }

            if (!this.TryReadHuffmanCodeLengths(table, codeLengthCodeLengths, sorted, alphabetSize, codeLengths))
            {
                return false;
            }
        }

        // An incomplete code leaves table entries that the build does not write, and an over-subscribed code gives a table size of 0. Both are
        // not valid, as in libwebp.
        if (!IsCompleteCode(codeLengths[..alphabetSize]))
        {
            this.segmentIntegrityHandling.ThrowOrIgnoreImageDataError(this.imageExists, "The Huffman code lengths do not give a complete code");
            return false;
        }

        size = HuffmanTableBuilder.Build(table, HuffmanUtils.HuffmanTableBits, codeLengths[..alphabetSize], sorted);
        if (size == 0)
        {
            this.segmentIntegrityHandling.ThrowOrIgnoreImageDataError(this.imageExists, "Huffman table size is zero");
            return false;
        }

        return true;
    }

    /// <summary>
    /// Gets a value indicating whether code lengths give a complete prefix code: one used symbol, or a code tree with no free leaf.
    /// </summary>
    /// <remarks>
    /// A code is complete when the sum of 2^-length over the used symbols is 1. The sum is in units of 2^-15, the largest code length. A length
    /// above 15 is not valid. See the WebP Lossless Bitstream Specification, section 6.2.2 "Decoding of Meta Prefix Codes":
    /// https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// </remarks>
    /// <param name="codeLengths">The code length of each symbol. Zero is an unused symbol.</param>
    /// <returns><see langword="true"/> if the code is complete; otherwise <see langword="false"/>.</returns>
    private static bool IsCompleteCode(ReadOnlySpan<int> codeLengths)
    {
        const int maxLength = 15;
        int used = 0;
        int sum = 0;
        foreach (int length in codeLengths)
        {
            if (length != 0)
            {
                if ((uint)length > maxLength)
                {
                    return false;
                }

                used++;
                sum += 1 << (maxLength - length);
            }
        }

        return used == 1 || sum == 1 << maxLength;
    }

    /// <summary>
    /// Reads the code lengths of a Huffman code with the code length code.
    /// </summary>
    /// <param name="table">The scratch table for the code length code.</param>
    /// <param name="codeLengthCodeLengths">The code lengths of the code length code.</param>
    /// <param name="sorted">The scratch buffer of the table build, with at least one entry for each symbol.</param>
    /// <param name="numSymbols">The alphabet size.</param>
    /// <param name="codeLengths">The code lengths to read.</param>
    /// <returns><see langword="true"/> if the code lengths are valid. Otherwise <see langword="false"/>.</returns>
    private bool TryReadHuffmanCodeLengths(
        Span<HuffmanCode> table,
        ReadOnlySpan<int> codeLengthCodeLengths,
        Span<int> sorted,
        int numSymbols,
        Span<int> codeLengths)
    {
        int maxSymbol;
        int symbol = 0;
        int prevCodeLen = WebpConstants.DefaultCodeLength;
        int size = IsCompleteCode(codeLengthCodeLengths) ? HuffmanTableBuilder.Build(table, WebpConstants.LengthTableBits, codeLengthCodeLengths, sorted) : 0;
        if (size == 0)
        {
            this.segmentIntegrityHandling.ThrowOrIgnoreImageDataError(this.imageExists, "Error building huffman table");
            return false;
        }

        if (this.bitReader.ReadBit())
        {
            int lengthNBits = 2 + (2 * (int)this.bitReader.ReadValue(3));
            maxSymbol = 2 + (int)this.bitReader.ReadValue(lengthNBits);

            // The code lengths cannot name more symbols than the alphabet has. libwebp rejects the stream.
            if (maxSymbol > numSymbols)
            {
                this.segmentIntegrityHandling.ThrowOrIgnoreImageDataError(
                    this.imageExists,
                    "The maximum symbol of the code lengths is larger than the alphabet size");

                return false;
            }
        }
        else
        {
            maxSymbol = numSymbols;
        }

        // The bit state stays in locals for the loop. A refill gives at least 32 bits: 7 for the code length code and 7 for its extra bits.
        ref byte data = ref MemoryMarshal.GetReference(this.bitReader.Data.Memory.Span);
        int dataLength = this.bitReader.Length;
        this.bitReader.LoadState(out ulong bits, out int bitCount, out int next);
        while (symbol < numSymbols)
        {
            if (maxSymbol-- == 0)
            {
                break;
            }

            Vp8LBitReader.Refill(ref data, dataLength, ref bits, ref bitCount, ref next);
            HuffmanCode huffmanCode = table[(int)((uint)bits & ((1u << WebpConstants.LengthTableBits) - 1))];
            Vp8LBitReader.Skip(huffmanCode.BitsUsed, ref bits, ref bitCount);
            uint codeLen = huffmanCode.Value;
            if (codeLen < WebpConstants.CodeLengthLiterals)
            {
                codeLengths[symbol++] = (int)codeLen;
                if (codeLen != 0)
                {
                    prevCodeLen = (int)codeLen;
                }
            }
            else
            {
                bool usePrev = codeLen == WebpConstants.CodeLengthRepeatCode;
                uint slot = codeLen - WebpConstants.CodeLengthLiterals;
                int extraBits = WebpConstants.CodeLengthExtraBits[slot];
                int repeatOffset = WebpConstants.CodeLengthRepeatOffsets[slot];
                int repeat = (int)Vp8LBitReader.ReadBits(extraBits, ref bits, ref bitCount) + repeatOffset;
                if (symbol + repeat > numSymbols)
                {
                    this.bitReader.StoreState(bits, bitCount, next);

                    // A repeat past the alphabet leaves the code lengths incomplete. libwebp rejects the stream.
                    this.segmentIntegrityHandling.ThrowOrIgnoreImageDataError(this.imageExists, "A repeated code length runs past the alphabet size");
                    return false;
                }

                int length = usePrev ? prevCodeLen : 0;
                codeLengths.Slice(symbol, repeat).Fill(length);
                symbol += repeat;
            }
        }

        this.bitReader.StoreState(bits, bitCount, next);
        return true;
    }

    /// <summary>
    /// Reads one transform.
    /// </summary>
    /// <param name="xSize">The width of the image.</param>
    /// <param name="ySize">The height of the image.</param>
    /// <param name="decoder">The decoder that stores the transforms.</param>
    /// <returns><see langword="true"/> if the transform is valid. Otherwise <see langword="false"/>.</returns>
    private bool TryReadTransformation(int xSize, int ySize, Vp8LDecoder decoder)
    {
        Vp8LTransformType transformType = (Vp8LTransformType)this.bitReader.ReadValue(2);
        Vp8LTransform transform = new(transformType, xSize, ySize);

        // Each transform is allowed to be used only once.
        foreach (Vp8LTransform decoderTransform in decoder.Transforms)
        {
            if (decoderTransform.TransformType == transform.TransformType)
            {
                this.segmentIntegrityHandling.ThrowOrIgnoreImageDataError(this.imageExists, "Each transform can only be present once");
                return false;
            }
        }

        switch (transformType)
        {
            case Vp8LTransformType.SubtractGreen:
                // There is no data associated with this transform.
                break;
            case Vp8LTransformType.ColorIndexingTransform:
                // The transform data contains color table size and the entries in the color table.
                // 8 bit value for color table size.
                uint numColors = this.bitReader.ReadValue(8) + 1;
                if (numColors > 16)
                {
                    transform.Bits = 0;
                }
                else if (numColors > 4)
                {
                    transform.Bits = 1;
                }
                else if (numColors > 2)
                {
                    transform.Bits = 2;
                }
                else
                {
                    transform.Bits = 3;
                }

                if (!this.TryDecodeSubImage(decoder, (int)numColors, 1, out IMemoryOwner<uint> colorMap))
                {
                    return false;
                }

                using (colorMap)
                {
                    int finalNumColors = 1 << (8 >> transform.Bits);
                    IMemoryOwner<uint> newColorMap = this.memoryAllocator.Allocate<uint>(finalNumColors, AllocationOptions.Clean);
                    LosslessUtils.ExpandColorMap((int)numColors, colorMap.GetSpan(), newColorMap.GetSpan());
                    transform.Data = newColorMap;
                }

                break;

            case Vp8LTransformType.PredictorTransform:
            case Vp8LTransformType.CrossColorTransform:

                // The first 3 bits of prediction data define the block width and height in number of bits.
                transform.Bits = (int)this.bitReader.ReadValue(3) + 2;
                int blockWidth = LosslessUtils.SubSampleSize(transform.XSize, transform.Bits);
                int blockHeight = LosslessUtils.SubSampleSize(transform.YSize, transform.Bits);
                if (!this.TryDecodeSubImage(decoder, blockWidth, blockHeight, out IMemoryOwner<uint> transformData))
                {
                    return false;
                }

                transform.Data = transformData;
                break;
        }

        decoder.Transforms.Add(transform);
        return true;
    }

    /// <summary>
    /// Allocates the cache that <see cref="ApplyInverseTransforms"/> uses: one row for the predictor, then <see cref="WebpConstants.NumArgbCacheRows"/> rows,
    /// then one row of palette index bytes for the color indexing transform.
    /// </summary>
    /// <param name="memoryAllocator">The memory allocator.</param>
    /// <param name="width">The width of the image.</param>
    /// <returns>The cache. Its content is not defined, because each batch writes the rows that it reads.</returns>
    public static IMemoryOwner<uint> AllocateTransformCache(MemoryAllocator memoryAllocator, int width)
        => memoryAllocator.Allocate<uint>((width * (1 + WebpConstants.NumArgbCacheRows)) + ((width + 3) / 4));

    /// <summary>
    /// A Webp lossless image can go through four different types of transformation before being entropy encoded.
    /// This reverses the transformations, if any are present, for one batch of rows.
    /// </summary>
    /// <remarks>
    /// As in libwebp, the transforms run on batches of at most <see cref="WebpConstants.NumArgbCacheRows"/> rows. A batch of a wide image is about 123 KB, so
    /// all transforms and the conversion that follows read the batch from the L2 cache. A pass over the whole image for each transform would read and write
    /// the full pixel buffer from memory each time. The caller runs the batches in row order, because the predictor of a batch reads the last row of the
    /// batch before it.
    /// Without the color indexing transform, the transforms work in place on the decoded rows, so the batch needs no copy. These batches are
    /// copied to the cache first:
    /// <list type="bullet">
    /// <item>A batch that has no row above in its buffer.</item>
    /// <item>Each batch of an image with the color indexing transform.</item>
    /// <item>Each batch before the end of the entropy decode, with <see cref="Vp8LDecoder.LastPixel"/> before the last pixel.</item>
    /// </list>
    /// The caller keeps the cache between batches, because the first row of the cache holds the predictor output of the row above the next batch.
    /// </remarks>
    /// <param name="decoder">The decoder that holds the transforms and the decoded pixels.</param>
    /// <param name="firstRow">The first row of the batch.</param>
    /// <param name="rowCount">The number of rows in the batch, from 1 to <see cref="WebpConstants.NumArgbCacheRows"/>.</param>
    /// <param name="cache">The cache from <see cref="AllocateTransformCache"/>.</param>
    /// <param name="width">The width of the image.</param>
    /// <returns>
    /// The final ARGB pixels of the batch rows, <paramref name="width"/> pixels for each row: in the cache, or in the decoded pixels after an in-place batch.
    /// </returns>
    public static ReadOnlySpan<uint> ApplyInverseTransforms(Vp8LDecoder decoder, int firstRow, int rowCount, Span<uint> cache, int width)
    {
        // The decoded rows have the width of the stream. The color indexing transform packs several pixels in one value, so that width can be less than
        // the image width.
        int streamWidth = decoder.Width;
        Buffer2D<uint> pixels = decoder.Pixels;
        List<Vp8LTransform> transforms = decoder.Transforms;

        int rowsEnd = width * (1 + WebpConstants.NumArgbCacheRows);
        Span<uint> slot = cache[..width];

        // Without color indexing, each transform keeps the image width, so transforms can run in place without a copy.
        // In-place execution is safe only after entropy decode finishes, so no later backward reference reads overwritten rows.
        // The lossy alpha decoder runs transforms before later rows are decoded, so it copies each batch into cache.
        // The predictor transform reads the row above the batch at offset -width, so the first batch uses cache too.
        bool hasColorIndexing = streamWidth != width;
        bool decodeComplete = decoder.LastPixel == streamWidth * decoder.Height;
        int upperRow = firstRow - 1;

        // In-place inverse transforms need upperRow (for top-neighbor prediction) plus all rowCount batch rows
        // in one contiguous span of (1 + rowCount) rows.
        Span<uint> block = default;
        Span<uint> rows;
        bool inPlace = false;
        if (decodeComplete && upperRow >= 0 && !hasColorIndexing)
        {
            Span<uint> contiguous = pixels.DangerousGetRows(upperRow, out int availableRows);
            if (availableRows >= 1 + rowCount)
            {
                block = contiguous[..(width * (1 + rowCount))];
                inPlace = true;
            }
        }

        if (inPlace)
        {
            rows = block[width..];
            if (transforms.Count == 0)
            {
                return rows;
            }
        }
        else
        {
            // Copy the batch rows into cache immediately after the reserved top-neighbor predictor row.
            block = cache[..rowsEnd];
            rows = cache[width..rowsEnd];
            for (int y = 0; y < rowCount; y++)
            {
                pixels.DangerousGetRowSpan(firstRow + y).CopyTo(rows.Slice(y * streamWidth, streamWidth));
            }

            if (transforms.Count == 0)
            {
                return rows[..(width * rowCount)];
            }
        }

        for (int i = transforms.Count - 1; i >= 0; i--)
        {
            Vp8LTransform transform = transforms[i];
            switch (transform.TransformType)
            {
                case Vp8LTransformType.PredictorTransform:
                    if (inPlace)
                    {
                        // The row above went through the transforms after the predictor in its batch, but the predictor reads its predictor output. The
                        // slot holds that output. The row above is already written to the destination, so it can change.
                        slot.CopyTo(block);
                        LosslessUtils.PredictorInverseTransform(transform, block, firstRow, rowCount);

                        // The transform copies the predictor output of its last row to the first row of the block. Keep it for the next batch.
                        block[..width].CopyTo(slot);
                    }
                    else
                    {
                        // The predictor row of this transform ends where the batch rows start.
                        LosslessUtils.PredictorInverseTransform(transform, cache[(width - transform.XSize)..], firstRow, rowCount);
                    }

                    break;
                case Vp8LTransformType.SubtractGreen:
                    LosslessUtils.AddGreenToBlueAndRed(rows[..(transform.XSize * rowCount)]);
                    break;
                case Vp8LTransformType.CrossColorTransform:
                    LosslessUtils.ColorSpaceInverseTransform(transform, rows, firstRow, rowCount);
                    break;
                case Vp8LTransformType.ColorIndexingTransform:
                    LosslessUtils.ColorIndexInverseTransform(transform, rows, rowCount, MemoryMarshal.AsBytes(cache[rowsEnd..]));
                    break;
            }
        }

        return rows[..(width * rowCount)];
    }

    /// <summary>
    /// The alpha channel of a lossy webp image can be compressed using the lossless webp compression.
    /// This method will undo the compression.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The decoder uses this method only for streams that need 1 byte for each value: green codes and copies only, with no color cache.
    /// </para>
    /// <para>
    /// As in libwebp, the lossy decoder calls the method once for each macroblock row. Each call decodes from <see cref="Vp8LDecoder.LastPixel"/> up to
    /// <paramref name="lastRow"/>, and converts the decoded rows up to <paramref name="lastRow"/> to alpha values. A decode that stops at
    /// <paramref name="lastRow"/> is not damage. After damage, <see cref="AlphaDecoder.LastRow"/> is less than <paramref name="lastRow"/>.
    /// </para>
    /// </remarks>
    /// <param name="dec">The alpha decoder.</param>
    /// <param name="segmentIntegrityHandling">The image data integrity mode. It controls damaged or truncated alpha data.</param>
    /// <param name="lastRow">The row after the last row to decode. It is more than <see cref="AlphaDecoder.LastRow"/>.</param>
    public void DecodeAlphaData(AlphaDecoder dec, SegmentIntegrityHandling segmentIntegrityHandling, int lastRow)
    {
        const int lenCodeLimit = WebpConstants.NumLiteralCodes + WebpConstants.NumLengthCodes;
        Vp8LDecoder vp8LDec = dec.Vp8LDec;
        int width = vp8LDec.Width;
        int end = width * vp8LDec.Height;
        int last = width * lastRow;
        int pos = vp8LDec.LastPixel;

        // A backward reference of an earlier call can end after the rows of this call. The checks of that call passed, so the rows are final.
        if (pos >= last)
        {
            dec.ExtractPalettedAlphaRows(lastRow);
            return;
        }

        // Decode into one contiguous block of whole rows at a time, matching DecodeImageData.
        // buffer covers flat indices [bufferStart, bufferEnd), so index pos writes to buffer[pos - bufferStart].
        Buffer2D<byte> paletteIndices = vp8LDec.PaletteIndices;
        int row = pos / width;
        Span<byte> buffer = paletteIndices.DangerousGetRows(row, out _);
        int bufferStart = row * width;
        int bufferEnd = bufferStart + buffer.Length;
        Vp8LMetadata hdr = vp8LDec.Metadata;
        int mask = hdr.HuffmanMask;
        GetEntropyImage(hdr, out ReadOnlySpan<uint> huffmanImage, out int huffmanXSize, out int huffmanBits);
        Span<HuffmanTreeGroup> groups = hdr.HTreeGroups.GetSpan();
        ref HuffmanCode tables = ref MemoryMarshal.GetReference(hdr.HuffmanTables.GetSpan());

        // The bit state stays in locals, so the JIT can keep it in registers.
        ref byte data = ref MemoryMarshal.GetReference(this.bitReader.Data.Memory.Span);
        int dataLength = this.bitReader.Length;
        this.bitReader.LoadState(out ulong bits, out int bitCount, out int next);

        int col = pos % width;

        // The end of the data gives zero bits, so the loop checks for it only when a row ends. The rows before the last check that passed use only real
        // data. A code that is not valid leaves the loop with break. The rows before the start passed that check in the call before this call.
        int checkedRows = row;
        ref HuffmanTreeGroup group = ref groups[(int)huffmanImage[(huffmanXSize * (row >> huffmanBits)) + (col >> huffmanBits)]];
        while (pos < last)
        {
            if ((col & mask) == 0)
            {
                group = ref groups[(int)huffmanImage[(huffmanXSize * (row >> huffmanBits)) + (col >> huffmanBits)]];
            }

            Vp8LBitReader.Refill(ref data, dataLength, ref bits, ref bitCount, ref next);
            int code = ReadSymbol(ref Unsafe.Add(ref tables, (uint)group.Green), ref bits, ref bitCount);
            int startRow = row;
            if (code < WebpConstants.NumLiteralCodes)
            {
                buffer[pos - bufferStart] = (byte)code;
                pos++;
                if (++col == width)
                {
                    col = 0;
                    row++;

                    // Each backing segment holds whole rows, so load the next contiguous row block when pos reaches bufferEnd.
                    if (pos == bufferEnd && pos < end)
                    {
                        buffer = paletteIndices.DangerousGetRows(row, out _);
                        bufferStart = row * width;
                        bufferEnd = bufferStart + buffer.Length;
                    }
                }
            }
            else if (code < lenCodeLimit)
            {
                // A backward reference. A refill comes before the distance code and before its extra bits.
                int length = ReadPrefixValue(code - WebpConstants.NumLiteralCodes, ref bits, ref bitCount);
                Vp8LBitReader.Refill(ref data, dataLength, ref bits, ref bitCount, ref next);
                int distSymbol = ReadSymbol(ref Unsafe.Add(ref tables, (uint)group.Dist), ref bits, ref bitCount);
                Vp8LBitReader.Refill(ref data, dataLength, ref bits, ref bitCount, ref next);
                int dist = PlaneCodeToDistance(width, ReadPrefixValue(distSymbol, ref bits, ref bitCount));
                if (pos < dist || end - pos < length)
                {
                    // The reference starts before the first value or ends after the last value.
                    break;
                }

                if (dist <= pos - bufferStart && length <= bufferEnd - pos)
                {
                    // The source and the destination are in the current buffer.
                    CopyBlock(buffer, pos - bufferStart, dist, length);
                }
                else
                {
                    CopyBlock(paletteIndices, pos, dist, length);
                }

                pos += length;
                col += length;
                while (col >= width)
                {
                    col -= width;
                    row++;
                }

                // If the copy ended in a later backing segment, load the contiguous row block starting at the new row.
                if (pos >= bufferEnd && pos < end)
                {
                    buffer = paletteIndices.DangerousGetRows(row, out _);
                    bufferStart = row * width;
                    bufferEnd = bufferStart + buffer.Length;
                }

                if (pos < end && (col & mask) != 0)
                {
                    group = ref groups[(int)huffmanImage[(huffmanXSize * (row >> huffmanBits)) + (col >> huffmanBits)]];
                }
            }
            else
            {
                // The code is not valid.
                break;
            }

            if (row != startRow)
            {
                if (Vp8LBitReader.IsEndOfStream(dataLength, bitCount, next))
                {
                    break;
                }

                checkedRows = row;

                // The palette and the filters process the rows in blocks of NumArgbCacheRows rows. A copy can end after lastRow, and the next call
                // converts the rows after lastRow.
                if (row / WebpConstants.NumArgbCacheRows != startRow / WebpConstants.NumArgbCacheRows)
                {
                    dec.ExtractPalettedAlphaRows(Math.Min(row - (row % WebpConstants.NumArgbCacheRows), lastRow));
                }
            }
        }

        this.bitReader.StoreState(bits, bitCount, next);
        vp8LDec.LastPixel = pos;

        // Process the remaining rows corresponding to last row-block, up to lastRow.
        // The method keeps the complete rows that it decodes before any damage. The caller clears the other rows.
        dec.ExtractPalettedAlphaRows(Math.Min(checkedRows, lastRow));

        // Each stream uses one end-of-data rule, as in DecodeImageRows and libwebp.
        // Values that are not decoded up to lastRow, or a read past the end of the data, are damage.
        if (pos < last || Vp8LBitReader.IsEndOfStream(dataLength, bitCount, next))
        {
            segmentIntegrityHandling.ThrowOrIgnoreImageDataError("The WebP alpha data is damaged or ends before the last value.");
        }
    }

    /// <summary>
    /// Sets the size of the image to decode and the entropy image tile values for that width.
    /// </summary>
    /// <param name="decoder">The decoder.</param>
    /// <param name="width">The width of the image to decode.</param>
    /// <param name="height">The height of the image to decode.</param>
    private static void UpdateDecoder(Vp8LDecoder decoder, int width, int height)
    {
        int numBits = decoder.Metadata.HuffmanSubSampleBits;
        decoder.Width = width;
        decoder.Height = height;
        decoder.Metadata.HuffmanXSize = LosslessUtils.SubSampleSize(width, numBits);
        decoder.Metadata.HuffmanMask = numBits == 0 ? ~0 : (1 << numBits) - 1;
    }

    /// <summary>
    /// Builds the packed table of a group. Each entry maps 6 input bits to a whole literal pixel, or to a green code that is not a literal.
    /// </summary>
    /// <param name="tables">The Huffman tables of all groups.</param>
    /// <param name="group">The group.</param>
    /// <param name="packedTable">The packed table of the group.</param>
    private static void BuildPackedTable(ReadOnlySpan<HuffmanCode> tables, HuffmanTreeGroup group, Span<HuffmanCode> packedTable)
    {
        for (uint code = 0; code < HuffmanUtils.HuffmanPackedTableSize; code++)
        {
            uint bits = code;
            ref HuffmanCode huff = ref packedTable[(int)code];
            HuffmanCode hCode = tables[group.Green + (int)bits];
            if (hCode.Value >= WebpConstants.NumLiteralCodes)
            {
                huff.BitsUsed = hCode.BitsUsed + BitsSpecialMarker;
                huff.Value = hCode.Value;
            }
            else
            {
                huff.BitsUsed = 0;
                huff.Value = 0;
                bits >>= AccumulateHCode(hCode, 8, ref huff);
                bits >>= AccumulateHCode(tables[group.Red + (int)bits], 16, ref huff);
                bits >>= AccumulateHCode(tables[group.Blue + (int)bits], 0, ref huff);
                bits >>= AccumulateHCode(tables[group.Alpha + (int)bits], 24, ref huff);
            }
        }
    }

    /// <summary>
    /// Reads one Huffman symbol. At least 15 bits must be valid, the length of the longest code.
    /// </summary>
    /// <remarks>
    /// The root entry for the low 8 bits holds the symbol and its code length, or the offset and the index width of a second-level table. The table build
    /// rejects codes that are not complete, so each index stays in the table of the code.
    /// </remarks>
    /// <param name="table">The first entry of the table of the code.</param>
    /// <param name="bits">The bits that are not read.</param>
    /// <param name="count">The number of valid bits.</param>
    /// <returns>The symbol.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ReadSymbol(ref HuffmanCode table, ref ulong bits, ref int count)
    {
        ref HuffmanCode entry = ref Unsafe.Add(ref table, (uint)bits & HuffmanUtils.HuffmanTableMask);
        int nBits = entry.BitsUsed - HuffmanUtils.HuffmanTableBits;
        if (nBits > 0)
        {
            Vp8LBitReader.Skip(HuffmanUtils.HuffmanTableBits, ref bits, ref count);
            entry = ref Unsafe.Add(ref entry, entry.Value + ((uint)bits & ((1u << nBits) - 1)));
        }

        Vp8LBitReader.Skip(entry.BitsUsed, ref bits, ref count);
        return (int)entry.Value;
    }

    /// <summary>
    /// Reads the value of a length or distance prefix code and its extra bits. The extra bits of a prefix code are at most 18 bits, and at least that many
    /// bits must be valid.
    /// </summary>
    /// <param name="prefixCode">The prefix code.</param>
    /// <param name="bits">The bits that are not read.</param>
    /// <param name="count">The number of valid bits.</param>
    /// <returns>The length, or the distance code.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ReadPrefixValue(int prefixCode, ref ulong bits, ref int count)
    {
        if (prefixCode < 4)
        {
            return prefixCode + 1;
        }

        int extraBits = (prefixCode - 2) >> 1;
        int offset = (2 + (prefixCode & 1)) << extraBits;
        return offset + (int)Vp8LBitReader.ReadBits(extraBits, ref bits, ref count) + 1;
    }

    /// <summary>
    /// Gets the entropy image of a stream and the values that select a group from it.
    /// </summary>
    /// <remarks>
    /// A stream with no entropy image has one group. Then the image is one entry and the shift is 31, so each position, which is less than 2^31, maps to
    /// that entry. Thus the decode loops select a group with the same expression for both cases.
    /// </remarks>
    /// <param name="metadata">The metadata of the stream.</param>
    /// <param name="huffmanImage">The group index of each tile.</param>
    /// <param name="huffmanXSize">The number of tiles in a row.</param>
    /// <param name="huffmanBits">The shift that gives the tile of a position.</param>
    private static void GetEntropyImage(Vp8LMetadata metadata, out ReadOnlySpan<uint> huffmanImage, out int huffmanXSize, out int huffmanBits)
    {
        if (metadata.HuffmanSubSampleBits == 0)
        {
            huffmanImage = [0];
            huffmanXSize = 0;
            huffmanBits = 31;
            return;
        }

        huffmanImage = metadata.HuffmanImage.GetSpan();
        huffmanXSize = metadata.HuffmanXSize;
        huffmanBits = metadata.HuffmanSubSampleBits;
    }

    /// <summary>
    /// Converts a distance code to a pixel distance. The codes from 1 to 120 select one of the 120 nearest 2D neighbors.
    /// A larger code is the distance plus 120.
    /// </summary>
    /// <param name="xSize">The image width.</param>
    /// <param name="planeCode">The distance code.</param>
    /// <returns>The backward distance in pixels, with a minimum of 1 for a neighbor code.</returns>
    private static int PlaneCodeToDistance(int xSize, int planeCode)
    {
        if (planeCode > Lz77DistanceCodes.Count)
        {
            return planeCode - Lz77DistanceCodes.Count;
        }

        // WebP numbers short-distance codes from one; the shared codebook uses zero-based indices.
        return Lz77DistanceCodes.GetDistance(planeCode - 1, xSize);
    }

    /// <summary>
    /// Copies 'length' values (in scan-line order) from the values 'dist' positions before them. The caller makes sure that the source starts at or after the
    /// first value and that the destination ends at or before the last value.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A copy with the distance less than the length repeats the last 'dist' values. When those values are 1, 2, 4 or 8 bytes, the copy is a fill with
    /// an 8-byte pattern. libwebp uses the same fill for pixel distances 1 and 2. It also uses it for alpha distances 1, 2 and 4. A fill
    /// reads no value that the copy wrote before, so the stores do not wait for loads.
    /// </para>
    /// <para>
    /// Most other copies are short, so a copy of at most 16 values is a forward loop of single values, with no call. When the distance is less than the
    /// length, a forward copy of one value at a time also repeats the last 'dist' values. Each read gets a value that the loop wrote before.
    /// </para>
    /// <para>
    /// For a longer copy with the distance less than the length, the method copies chunks that double in size. Each chunk reads values that the copy wrote
    /// before, and the source and the destination of a chunk do not overlap.
    /// </para>
    /// </remarks>
    /// <typeparam name="T">The value type: a pixel or an alpha value.</typeparam>
    /// <param name="values">The values.</param>
    /// <param name="position">The position of the first value to write.</param>
    /// <param name="dist">The backward reference distance.</param>
    /// <param name="length">The number of values to copy.</param>
    private static void CopyBlock<T>(Span<T> values, int position, int dist, int length)
        where T : unmanaged
    {
        // The caller checked that the source starts at or after the first value and that the destination ends at or before the last value.
        int start = position - dist;
        ref T source = ref Unsafe.Add(ref MemoryMarshal.GetReference(values), (uint)start);
        ref T destination = ref Unsafe.Add(ref MemoryMarshal.GetReference(values), (uint)position);

        // The 'dist' values before the destination are the pattern of the repeat. A pattern of 1, 2, 4 or 8 bytes fills each 8-byte block of the
        // destination in the same way. A destination of less than 16 bytes uses the loop. For pixels, that is the libwebp limit of 4 values.
        int patternBytes = dist * Unsafe.SizeOf<T>();
        int destinationBytes = length * Unsafe.SizeOf<T>();
        if (patternBytes <= sizeof(ulong) && (sizeof(ulong) % patternBytes) == 0 && destinationBytes >= 16)
        {
            // The multiply puts the pattern in each lane of its width. Each lane keeps the byte order of the source. Thus the 8 bytes of the result
            // in memory are the pattern bytes in memory order, on little-endian and big-endian platforms.
            ref byte sourceBytes = ref Unsafe.As<T, byte>(ref source);
            ulong pattern = patternBytes switch
            {
                1 => sourceBytes * 0x0101010101010101UL,
                2 => Unsafe.ReadUnaligned<ushort>(ref sourceBytes) * 0x0001000100010001UL,
                4 => Unsafe.ReadUnaligned<uint>(ref sourceBytes) * 0x0000000100000001UL,
                _ => Unsafe.ReadUnaligned<ulong>(ref sourceBytes),
            };

            // The fill writes whole 8-byte blocks. The destination can start at any byte, so the blocks are not aligned. The last 0 to 7 bytes start
            // a new block, so they are the first bytes of the pattern.
            ref byte destinationBlock = ref Unsafe.As<T, byte>(ref destination);
            int blockCount = destinationBytes / sizeof(ulong);
            int tailBytes = destinationBytes - (blockCount * sizeof(ulong));
            MemoryMarshal.CreateSpan(ref Unsafe.As<byte, ulong>(ref destinationBlock), blockCount).Fill(pattern);
            ref byte tail = ref Unsafe.Add(ref destinationBlock, (uint)(blockCount * sizeof(ulong)));
            MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref pattern, 1))[..tailBytes].CopyTo(MemoryMarshal.CreateSpan(ref tail, tailBytes));
            return;
        }

        if (length <= 16)
        {
            for (nuint i = 0; i < (uint)length; i++)
            {
                Unsafe.Add(ref destination, i) = Unsafe.Add(ref source, i);
            }

            return;
        }

        if (dist >= length)
        {
            values.Slice(start, length).CopyTo(values.Slice(position, length));
            return;
        }

        int copied = 0;
        while (copied < length)
        {
            int chunk = Math.Min(length - copied, dist + copied);
            values.Slice(start, chunk).CopyTo(values.Slice(position + copied, chunk));
            copied += chunk;
        }
    }

    /// <summary>
    /// Copies <paramref name="length"/> values from <paramref name="dist"/> positions earlier in flat row-major order.
    /// This fallback runs only when the source or destination crosses a backing segment boundary.
    /// </summary>
    /// <remarks>
    /// Each iteration copies the largest chunk that stays inside one contiguous source block, stays inside one
    /// contiguous destination block, and has length at most <paramref name="dist"/>.
    /// Limiting each chunk to <paramref name="dist"/> prevents overlap between source and destination, so repeating
    /// patterns (where <paramref name="dist"/> is less than <paramref name="length"/>) match a value-by-value copy.
    /// </remarks>
    /// <typeparam name="T">The value type: a pixel or a palette index.</typeparam>
    /// <param name="plane">The backing 2D plane.</param>
    /// <param name="position">The flat row-major index of the first value to write.</param>
    /// <param name="dist">The backward reference distance in elements.</param>
    /// <param name="length">The number of values to copy.</param>
    private static void CopyBlock<T>(Buffer2D<T> plane, int position, int dist, int length)
        where T : struct
    {
        int width = plane.Width;
        while (length > 0)
        {
            // Convert the flat source and destination indices to (row, column).
            // DangerousGetRows returns all remaining rows in the same backing segment starting at that row,
            // so a multi-row copy inside one segment finishes in one CopyTo call.
            int source = position - dist;
            int sourceRow = Math.DivRem(source, width, out int sourceCol);
            int destRow = Math.DivRem(position, width, out int destCol);
            Span<T> sourceBlock = plane.DangerousGetRows(sourceRow, out _);
            Span<T> destBlock = plane.DangerousGetRows(destRow, out _);

            // Stop at the earliest of: remaining length, distance dist (to avoid overlap),
            // the end of sourceBlock, or the end of destBlock.
            int maxFromSource = sourceBlock.Length - sourceCol;
            int maxFromDest = destBlock.Length - destCol;
            int chunk = Math.Min(Math.Min(length, dist), Math.Min(maxFromSource, maxFromDest));

            sourceBlock.Slice(sourceCol, chunk).CopyTo(destBlock.Slice(destCol, chunk));
            position += chunk;
            length -= chunk;
        }
    }

    /// <summary>
    /// Inserts the pixels in the flat row-major range [<paramref name="start"/>, <paramref name="end"/>) into the color cache, in order.
    /// </summary>
    /// <param name="pixelData">The backing 2D pixel plane.</param>
    /// <param name="start">The flat row-major index of the first pixel to insert.</param>
    /// <param name="end">The flat row-major index after the last pixel to insert.</param>
    /// <param name="colors">The color cache.</param>
    /// <param name="shift">The hash shift of the color cache.</param>
    private static void FillColorCache(Buffer2D<uint> pixelData, int start, int end, Span<uint> colors, int shift)
    {
        int width = pixelData.Width;
        while (start < end)
        {
            // Convert the flat pixel index to (row, column).
            // DangerousGetRows returns all remaining rows in the same backing segment starting at that row.
            int row = Math.DivRem(start, width, out int col);
            ReadOnlySpan<uint> block = pixelData.DangerousGetRows(row, out _);
            int count = Math.Min(end - start, block.Length - col);

            foreach (uint pixel in block.Slice(col, count))
            {
                colors[ColorCache.HashPix(pixel, shift)] = pixel;
            }

            start += count;
        }
    }

    /// <summary>
    /// Adds one decoded component to a packed table entry. The bit count grows by the bits of the code, and the value is placed at the shift.
    /// </summary>
    /// <param name="hCode">The table entry of the component code.</param>
    /// <param name="shift">The bit position of the component in the ARGB pixel.</param>
    /// <param name="huff">The packed table entry.</param>
    /// <returns>The number of bits of the component code.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int AccumulateHCode(HuffmanCode hCode, int shift, ref HuffmanCode huff)
    {
        huff.BitsUsed += hCode.BitsUsed;
        huff.Value |= hCode.Value << shift;
        return hCode.BitsUsed;
    }
}
