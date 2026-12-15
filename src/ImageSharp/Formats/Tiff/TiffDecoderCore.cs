// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.
#nullable disable

using System.Buffers;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Formats.Tiff.Compression;
using SixLabors.ImageSharp.Formats.Tiff.Compression.Decompressors;
using SixLabors.ImageSharp.Formats.Tiff.Constants;
using SixLabors.ImageSharp.Formats.Tiff.PhotometricInterpretation;
using SixLabors.ImageSharp.IO;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Tiff;

/// <summary>
/// Performs the tiff decoding operation.
/// </summary>
internal class TiffDecoderCore : ImageDecoderCore
{
    /// <summary>
    /// General configuration options.
    /// </summary>
    private readonly Configuration configuration;

    /// <summary>
    /// Used for allocating memory during processing operations.
    /// </summary>
    private readonly MemoryAllocator memoryAllocator;

    /// <summary>
    /// A value indicating whether the metadata should be ignored when the image is being decoded.
    /// </summary>
    private readonly bool skipMetadata;

    /// <summary>
    /// The maximum number of frames to decode. Inclusive.
    /// </summary>
    private readonly uint maxFrames;

    /// <summary>
    /// The stream to decode from.
    /// </summary>
    private BufferedReadStream inputStream;

    /// <summary>
    /// Indicates the byte order of the stream.
    /// </summary>
    private ByteOrder byteOrder;

    /// <summary>
    /// Initializes a new instance of the <see cref="TiffDecoderCore" /> class.
    /// </summary>
    /// <param name="options">The decoder options.</param>
    public TiffDecoderCore(DecoderOptions options)
        : base(options)
    {
        this.configuration = options.Configuration;
        this.skipMetadata = options.SkipMetadata;
        this.maxFrames = options.MaxFrames;
        this.memoryAllocator = this.configuration.MemoryAllocator;
    }

    /// <summary>
    /// Gets or sets the bits per sample.
    /// </summary>
    public TiffBitsPerSample BitsPerSample { get; set; }

    /// <summary>
    /// Gets or sets the bits per pixel.
    /// </summary>
    public int BitsPerPixel { get; set; }

    /// <summary>
    /// Gets or sets the lookup table for RGB palette colored images.
    /// </summary>
    public ushort[] ColorMap { get; set; }

    /// <summary>
    /// Gets or sets the photometric interpretation implementation to use when decoding the image.
    /// </summary>
    public TiffColorType ColorType { get; set; }

    /// <summary>
    /// Gets or sets the reference black and white for decoding YCbCr pixel data.
    /// </summary>
    public Rational[] ReferenceBlackAndWhite { get; set; }

    /// <summary>
    /// Gets or sets the YCbCr coefficients.
    /// </summary>
    public Rational[] YcbcrCoefficients { get; set; }

    /// <summary>
    /// Gets or sets the YCbCr sub sampling.
    /// </summary>
    public ushort[] YcbcrSubSampling { get; set; }

    /// <summary>
    /// Gets or sets the compression used, when the image was encoded.
    /// </summary>
    public TiffDecoderCompressionType CompressionType { get; set; }

    /// <summary>
    /// Gets or sets the Fax specific compression options.
    /// </summary>
    public FaxCompressionOptions FaxCompressionOptions { get; set; }

    /// <summary>
    /// Gets or sets the logical order of bits within a byte.
    /// </summary>
    public TiffFillOrder FillOrder { get; set; }

    /// <summary>
    /// Gets or sets the extra samples type.
    /// </summary>
    public TiffExtraSampleType? ExtraSamplesType { get; set; }

    /// <summary>
    /// Gets or sets the JPEG tables when jpeg compression is used.
    /// </summary>
    public byte[] JpegTables { get; set; }

    /// <summary>
    /// Gets or sets the start of image marker for old Jpeg compression.
    /// </summary>
    public uint? OldJpegCompressionStartOfImageMarker { get; set; }

    /// <summary>
    /// Gets or sets the planar configuration type to use when decoding the image.
    /// </summary>
    public TiffPlanarConfiguration PlanarConfiguration { get; set; }

    /// <summary>
    /// Gets or sets the photometric interpretation.
    /// </summary>
    public TiffPhotometricInterpretation PhotometricInterpretation { get; set; }

    /// <summary>
    /// Gets or sets the sample format.
    /// </summary>
    public TiffSampleFormat SampleFormat { get; set; }

    /// <summary>
    /// Gets or sets the horizontal predictor.
    /// </summary>
    public TiffPredictor Predictor { get; set; }

    /// <inheritdoc/>
    protected override Image<TPixel> Decode<TPixel>(BufferedReadStream stream, CancellationToken cancellationToken)
    {
        List<ImageFrame<TPixel>> frames = [];
        List<ImageFrameMetadata> framesMetadata = [];
        try
        {
            this.inputStream = stream;
            DirectoryReader reader = new(stream, this.configuration.MemoryAllocator);

            IList<ExifProfile> directories = reader.Read();
            this.byteOrder = reader.ByteOrder;

            Size? size = null;
            uint frameCount = 0;
            foreach (ExifProfile ifd in directories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ImageFrame<TPixel> frame = this.DecodeFrame<TPixel>(ifd, size, cancellationToken);

                if (!size.HasValue)
                {
                    size = frame.Size;
                }

                frames.Add(frame);
                framesMetadata.Add(frame.Metadata);

                if (++frameCount == this.maxFrames)
                {
                    break;
                }
            }

            ImageMetadata metadata = TiffDecoderMetadataCreator.Create(framesMetadata, this.skipMetadata, reader.ByteOrder, reader.IsBigTiff);
            return new Image<TPixel>(this.configuration, metadata, frames);
        }
        catch
        {
            foreach (ImageFrame<TPixel> f in frames)
            {
                f.Dispose();
            }

            throw;
        }
    }

    /// <inheritdoc/>
    protected override ImageInfo Identify(BufferedReadStream stream, CancellationToken cancellationToken)
    {
        this.inputStream = stream;
        DirectoryReader reader = new(stream, this.configuration.MemoryAllocator);
        IList<ExifProfile> directories = reader.Read();

        List<ImageFrameMetadata> framesMetadata = [];
        int width = 0;
        int height = 0;

        for (int i = 0; i < directories.Count; i++)
        {
            (ImageFrameMetadata FrameMetadata, TiffFrameMetadata TiffMetadata) meta
                = this.CreateFrameMetadata(directories[i]);

            framesMetadata.Add(meta.FrameMetadata);

            width = Math.Max(width, meta.TiffMetadata.EncodingWidth);
            height = Math.Max(height, meta.TiffMetadata.EncodingHeight);
        }

        ImageMetadata metadata = TiffDecoderMetadataCreator.Create(framesMetadata, this.skipMetadata, reader.ByteOrder, reader.IsBigTiff);

        return new ImageInfo(new Size(width, height), metadata, framesMetadata);
    }

    /// <summary>
    /// Decodes the image data from a specified IFD.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="tags">The IFD tags.</param>
    /// <param name="size">The previously determined root frame size if decoded.</param>
    /// <param name="cancellationToken">The token to monitor cancellation.</param>
    /// <returns>The tiff frame.</returns>
    private ImageFrame<TPixel> DecodeFrame<TPixel>(ExifProfile tags, Size? size, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        (ImageFrameMetadata FrameMetadata, TiffFrameMetadata TiffFrameMetadata) metadata = this.CreateFrameMetadata(tags);
        bool isTiled = this.VerifyAndParse(tags, metadata.TiffFrameMetadata);

        int width = metadata.TiffFrameMetadata.EncodingWidth;
        int height = metadata.TiffFrameMetadata.EncodingHeight;

        // If size has a value and the width/height off the tiff is smaller we much capture the delta.
        if (size.HasValue)
        {
            if (size.Value.Width < width || size.Value.Height < height)
            {
                TiffThrowHelper.ThrowNotSupported("Images with frames of size greater than the root frame are not supported.");
            }
        }
        else
        {
            // Record the root size before allocation so allocation errors report the image dimensions.
            size = new Size(width, height);
            this.Dimensions = size.Value;
        }

        ImageFrame<TPixel> frame = new(this.configuration, size.Value.Width, size.Value.Height, metadata.FrameMetadata);

        try
        {
            if (isTiled)
            {
                this.DecodeImageWithTiles(tags, frame, width, height, cancellationToken);
            }
            else
            {
                this.DecodeImageWithStrips(tags, frame, width, height, cancellationToken);
            }

            // This shared conversion accepts RGB-compatible pixels. Other TIFF color models convert while decoding their samples.
            if (this.ColorType is >= TiffColorType.PaletteColor and <= TiffColorType.Rgba32323232Planar)
            {
                _ = this.TryConvertIccProfile(frame);
            }

            return frame;
        }
        catch
        {
            // The caller takes ownership only after this method returns, including any ICC conversion.
            frame.Dispose();
            throw;
        }
    }

    private (ImageFrameMetadata FrameMetadata, TiffFrameMetadata TiffMetadata) CreateFrameMetadata(ExifProfile tags)
    {
        ImageFrameMetadata imageFrameMetaData = new();
        if (!this.skipMetadata)
        {
            imageFrameMetaData.TrySetExifProfile(tags);

            // We resolve the ICC profile early so that we can use it for color conversion if needed.
            if (tags.TryGetValue(ExifTag.IccProfile, out IExifValue<byte[]> iccProfileBytes))
            {
                this.ExecuteAncillarySegmentAction(
                    () =>
                    {
                        imageFrameMetaData.IccProfile = IccReader.ReadProfile(
                            iccProfileBytes.Value, this.Options.SegmentIntegrityHandling != SegmentIntegrityHandling.Strict);
                    });
            }
        }

        TiffFrameMetadata tiffMetadata = TiffFrameMetadata.Parse(tags);
        imageFrameMetaData.SetFormatMetadata(TiffFormat.Instance, tiffMetadata);

        return (imageFrameMetaData, tiffMetadata);
    }

    /// <summary>
    /// Decodes the image data for Tiff's which arrange the pixel data in stripes.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="tags">The IFD tags.</param>
    /// <param name="frame">The image frame to decode into.</param>
    /// <param name="width">The width in px units of the frame data.</param>
    /// <param name="height">The height in px units of the frame data.</param>
    /// <param name="cancellationToken">The token to monitor cancellation.</param>
    private void DecodeImageWithStrips<TPixel>(ExifProfile tags, ImageFrame<TPixel> frame, int width, int height, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // TIFF 6.0 defaults RowsPerStrip to 2^32 - 1 (page 39). A value at least as large as height describes one strip.
        // Both layouts allocate storage for the rows that exist, not the larger declared strip height.
        int rowsPerStrip = height;
        if (tags.TryGetValue(ExifTag.RowsPerStrip, out IExifValue<Number> value))
        {
            rowsPerStrip = Math.Min((int)value.Value, height);
        }

        // TIFF 6.0 requires at least one row per strip. Zero cannot define row offsets or a strip count.
        if (rowsPerStrip <= 0)
        {
            TiffThrowHelper.ThrowImageFormatException("RowsPerStrip must be greater than zero.");
        }

        Array stripOffsetsArray = (Array)tags.GetValueInternal(ExifTag.StripOffsets).GetValue();
        Array stripByteCountsArray = (Array)tags.GetValueInternal(ExifTag.StripByteCounts).GetValue();

        using IMemoryOwner<ulong> stripOffsetsMemory = this.ConvertNumbers(stripOffsetsArray, out Span<ulong> stripOffsets);
        using IMemoryOwner<ulong> stripByteCountsMemory = this.ConvertNumbers(stripByteCountsArray, out Span<ulong> stripByteCounts);

        if (this.PlanarConfiguration == TiffPlanarConfiguration.Planar)
        {
            this.DecodeStripsPlanar(
                frame,
                width,
                height,
                rowsPerStrip,
                stripOffsets,
                stripByteCounts,
                cancellationToken);
        }
        else
        {
            this.DecodeStripsChunky(
                frame,
                width,
                height,
                rowsPerStrip,
                stripOffsets,
                stripByteCounts,
                cancellationToken);
        }
    }

    /// <summary>
    /// Decodes the image data for Tiff's which arrange the pixel data in tiles.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="tags">The IFD tags.</param>
    /// <param name="frame">The image frame to decode into.</param>
    /// <param name="width">The width in px units of the frame data.</param>
    /// <param name="height">The height in px units of the frame data.</param>
    /// <param name="cancellationToken">The token to monitor cancellation.</param>
    private void DecodeImageWithTiles<TPixel>(ExifProfile tags, ImageFrame<TPixel> frame, int width, int height, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Buffer2D<TPixel> pixels = frame.PixelBuffer;

        if (!tags.TryGetValue(ExifTag.TileWidth, out IExifValue<Number> valueWidth))
        {
            ArgumentNullException.ThrowIfNull(valueWidth);
        }

        if (!tags.TryGetValue(ExifTag.TileLength, out IExifValue<Number> valueLength))
        {
            ArgumentNullException.ThrowIfNull(valueLength);
        }

        int tileWidth = (int)valueWidth.Value;
        int tileLength = (int)valueLength.Value;
        if (tileWidth <= 0 || tileLength <= 0)
        {
            TiffThrowHelper.ThrowImageFormatException("TIFF tile dimensions must be positive.");
        }

        // Widen the sums because edge tiles may extend beyond the frame.
        int tilesAcross = (int)(((long)width + tileWidth - 1) / tileWidth);
        int tilesDown = (int)(((long)height + tileLength - 1) / tileLength);

        Array tilesOffsetsArray;
        Array tilesByteCountsArray;
        IExifValue tilesOffsetsExifValue = tags.GetValueInternal(ExifTag.TileOffsets);
        IExifValue tilesByteCountsExifValue = tags.GetValueInternal(ExifTag.TileByteCounts);
        if (tilesOffsetsExifValue is null)
        {
            // Note: This is against the spec, but libTiff seems to handle it this way.
            // TIFF 6.0 says: "Do not use both strip- oriented and tile-oriented fields in the same TIFF file".
            tilesOffsetsExifValue = tags.GetValueInternal(ExifTag.StripOffsets);
            tilesByteCountsExifValue = tags.GetValueInternal(ExifTag.StripByteCounts);
            tilesOffsetsArray = (Array)tilesOffsetsExifValue.GetValue();
            tilesByteCountsArray = (Array)tilesByteCountsExifValue.GetValue();
        }
        else
        {
            tilesOffsetsArray = (Array)tilesOffsetsExifValue.GetValue();
            tilesByteCountsArray = (Array)tilesByteCountsExifValue.GetValue();
        }

        using IMemoryOwner<ulong> tileOffsetsMemory = this.ConvertNumbers(tilesOffsetsArray, out Span<ulong> tileOffsets);
        using IMemoryOwner<ulong> tileByteCountsMemory = this.ConvertNumbers(tilesByteCountsArray, out Span<ulong> tileByteCounts);

        if (this.PlanarConfiguration == TiffPlanarConfiguration.Planar)
        {
            this.DecodeTilesPlanar(frame, tileWidth, tileLength, tilesAcross, tilesDown, tileOffsets, tileByteCounts, cancellationToken);
        }
        else
        {
            this.DecodeTilesChunky(frame, tileWidth, tileLength, tilesAcross, tilesDown, tileOffsets, tileByteCounts, cancellationToken);
        }
    }

    /// <summary>
    /// Decodes the image data for planar encoded pixel data.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="frame">The image frame to decode data into.</param>
    /// <param name="width">The width in px units of the frame data.</param>
    /// <param name="height">The height in px units of the frame data.</param>
    /// <param name="rowsPerStrip">The number of rows per strip of data.</param>
    /// <param name="stripOffsets">An array of byte offsets to each strip in the image.</param>
    /// <param name="stripByteCounts">An array of the size of each strip (in bytes).</param>
    /// <param name="cancellationToken">The token to monitor cancellation.</param>
    private void DecodeStripsPlanar<TPixel>(
        ImageFrame<TPixel> frame,
        int width,
        int height,
        int rowsPerStrip,
        Span<ulong> stripOffsets,
        Span<ulong> stripByteCounts,
        CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Planar offsets are grouped by plane, StripsPerImage entries for each plane, and StripsPerImage comes from the image height. See TIFF 6.0
        // specification, section 8, RowsPerStrip and StripOffsets, pages 39-40. libtiff also ignores the extra offsets of a file. A file can hold fewer
        // offsets. Then the decode stops after the last strip that all planes have. The product uses 64-bit math, because the planes before the last plane
        // can hold more strips than an int can count.
        int stripsPerPixel = this.BitsPerSample.Channels;
        int stripsPerPlane = (int)(((long)height + rowsPerStrip - 1) / rowsPerStrip);
        int stripCount = (int)Math.Clamp(stripOffsets.Length - ((long)(stripsPerPixel - 1) * stripsPerPlane), 0, stripsPerPlane);
        int bitsPerPixel = this.BitsPerPixel;

        Buffer2D<TPixel> pixels = frame.PixelBuffer;

        using TiffBaseDecompressor decompressor = this.CreateDecompressor<TPixel>(width, bitsPerPixel, frame.Metadata);

        // Read an uncompressed plane in rows when its strip exceeds the single-buffer limit.
        // Each row has a fixed byte count, so its file offset does not depend on decoding earlier rows.
        bool readRows = false;
        if (decompressor is NoneTiffCompression && this.CanReadStripRows())
        {
            for (int planeIndex = 0; planeIndex < stripsPerPixel; planeIndex++)
            {
                if (this.CalculateStripBufferSize(width, rowsPerStrip, planeIndex) > (ulong)this.memoryAllocator.SingleBufferAllocationLimitBytes)
                {
                    readRows = true;
                    break;
                }
            }
        }

        int rowsPerRead = readRows ? 1 : rowsPerStrip;
        IMemoryOwner<byte>[] stripBuffers = new IMemoryOwner<byte>[stripsPerPixel];

        try
        {
            for (int stripIndex = 0; stripIndex < stripBuffers.Length; stripIndex++)
            {
                ulong uncompressedStripSize = this.CalculateStripBufferSize(width, rowsPerRead, stripIndex);

                if (uncompressedStripSize > int.MaxValue)
                {
                    TiffThrowHelper.ThrowNotSupported("Strips larger than Int32.MaxValue bytes are not supported for compressed images.");
                }

                // A compressed strip can decode fewer samples than the plane has. Pooled memory is not clear, so clear it before the first strip.
                stripBuffers[stripIndex] = this.memoryAllocator.Allocate<byte>((int)uncompressedStripSize, AllocationOptions.Clean);
            }

            TiffBasePlanarColorDecoder<TPixel> colorDecoder = this.CreatePlanarColorDecoder<TPixel>(frame.Metadata);

            for (int i = 0; i < stripCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Each strip has RowsPerStrip rows, except the last strip of the image.
                int stripHeight = Math.Min(rowsPerStrip, height - (rowsPerStrip * i));

                for (int row = 0; row < stripHeight; row += rowsPerRead)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    int readHeight = Math.Min(rowsPerRead, stripHeight - row);
                    int stripIndex = i;
                    for (int planeIndex = 0; planeIndex < stripsPerPixel; planeIndex++)
                    {
                        ulong offset = stripOffsets[stripIndex];
                        ulong byteCount = stripByteCounts[stripIndex];
                        if (readRows)
                        {
                            // Read the one row at its position in the strip of this plane. A strip that is shorter
                            // than its rows is read only up to its end, as when the strip is read whole.
                            ulong bytesPerRow = this.CalculateStripBufferSize(width, 1, planeIndex);
                            ulong rowStart = (ulong)row * bytesPerRow;
                            offset += rowStart;
                            byteCount = byteCount > rowStart ? Math.Min(byteCount - rowStart, bytesPerRow) : 0;
                        }

                        Span<byte> stripBuffer = stripBuffers[planeIndex].GetSpan();
                        if (decompressor is NoneTiffCompression)
                        {
                            // The last strip can be shorter than the reusable buffer. Padding is not required image data.
                            stripBuffer = stripBuffer[..(int)this.CalculateUncompressedDataSize(width, readHeight, planeIndex)];
                        }

                        decompressor.Decompress(
                            this.inputStream,
                            offset,
                            byteCount,
                            readHeight,
                            stripBuffer,
                            cancellationToken);

                        stripIndex += stripsPerPlane;
                    }

                    colorDecoder.Decode(stripBuffers, pixels, 0, (rowsPerStrip * i) + row, width, readHeight);
                }
            }
        }
        finally
        {
            foreach (IMemoryOwner<byte> buf in stripBuffers)
            {
                buf?.Dispose();
            }
        }
    }

    /// <summary>
    /// Decodes the image data for chunky encoded pixel data.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="frame">The image frame to decode data into.</param>
    /// <param name="width">The width in px units of the frame data.</param>
    /// <param name="height">The height in px units of the frame data.</param>
    /// <param name="rowsPerStrip">The rows per strip.</param>
    /// <param name="stripOffsets">The strip offsets.</param>
    /// <param name="stripByteCounts">The strip byte counts.</param>
    /// <param name="cancellationToken">The token to monitor cancellation.</param>
    private void DecodeStripsChunky<TPixel>(
        ImageFrame<TPixel> frame,
        int width,
        int height,
        int rowsPerStrip,
        Span<ulong> stripOffsets,
        Span<ulong> stripByteCounts,
        CancellationToken cancellationToken)
       where TPixel : unmanaged, IPixel<TPixel>
    {
        // The decode reads the strips that the image needs. A file can hold fewer strips. A file can also hold more strips. The decode calculates the strip
        // count from the image height, as libtiff does. Thus it reads no extra strip, and the last strip of the image keeps its rows.
        int stripCount = (int)Math.Min(stripOffsets.Length, ((long)height + rowsPerStrip - 1) / rowsPerStrip);
        ulong uncompressedStripSize = this.CalculateStripBufferSize(width, rowsPerStrip);
        int bitsPerPixel = this.BitsPerPixel;

        using TiffBaseDecompressor decompressor = this.CreateDecompressor<TPixel>(width, bitsPerPixel, frame.Metadata);
        TiffBaseColorDecoder<TPixel> colorDecoder = this.CreateChunkyColorDecoder<TPixel>(frame.Metadata);
        Buffer2D<TPixel> pixels = frame.PixelBuffer;

        // An uncompressed strip can exceed the single-buffer limit even when the decoded image fits in memory.
        // Read it in rows. Each row has a fixed byte count and uses the same reusable buffer.
        if (decompressor is NoneTiffCompression none
            && uncompressedStripSize > (ulong)this.memoryAllocator.SingleBufferAllocationLimitBytes
            && this.CanReadStripRows())
        {
            ulong bytesPerRowU = this.CalculateStripBufferSize(width, 1);

            // This should never happen, but we check just to be sure.
            if (bytesPerRowU > int.MaxValue)
            {
                TiffThrowHelper.ThrowNotSupported("Strips larger than Int32.MaxValue bytes are not supported for compressed images.");
            }

            int bytesPerRow = (int)bytesPerRowU;
            using IMemoryOwner<byte> rowBufferOwner = this.memoryAllocator.Allocate<byte>(bytesPerRow, AllocationOptions.Clean);
            Span<byte> rowBuffer = rowBufferOwner.GetSpan();
            for (int stripIndex = 0; stripIndex < stripCount; stripIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Each strip has RowsPerStrip rows, except the last strip of the image.
                int top = rowsPerStrip * stripIndex;
                int stripHeight = Math.Min(rowsPerStrip, height - top);

                ulong baseOffset = stripOffsets[stripIndex];
                ulong available = stripByteCounts[stripIndex];
                for (int r = 0; r < stripHeight; r++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    ulong rowStart = (ulong)r * (ulong)bytesPerRow;
                    ulong rowOffset = baseOffset + rowStart;
                    ulong rowByteCount = available > rowStart ? Math.Min(available - rowStart, (ulong)bytesPerRow) : 0;

                    // Keep reads within this strip. The decompressor applies the integrity policy to missing row samples.
                    none.Decompress(
                        this.inputStream,
                        rowOffset,
                        rowByteCount,
                        1,
                        rowBuffer,
                        cancellationToken);

                    colorDecoder.Decode(rowBuffer, pixels, 0, top + r, width, 1);
                }
            }

            {
                // If the color decoder is the palette decoder we need to capture its palette.
                if (colorDecoder is PaletteTiffColor<TPixel> paletteDecoder)
                {
                    TiffFrameMetadata tiffFrameMetadata = frame.Metadata.GetTiffMetadata();
                    tiffFrameMetadata.LocalColorTable = paletteDecoder.PaletteColors;
                }
            }

            return;
        }

        if (uncompressedStripSize > int.MaxValue)
        {
            TiffThrowHelper.ThrowNotSupported("Strips larger than Int32.MaxValue bytes are not supported for compressed images.");
        }

        using IMemoryOwner<byte> stripBuffer = this.memoryAllocator.Allocate<byte>((int)uncompressedStripSize, AllocationOptions.Clean);
        Span<byte> stripBufferSpan = stripBuffer.GetSpan();

        for (int stripIndex = 0; stripIndex < stripCount; stripIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Each strip has RowsPerStrip rows, except the last strip of the image.
            int top = rowsPerStrip * stripIndex;
            int stripHeight = Math.Min(rowsPerStrip, height - top);

            Span<byte> stripData = stripBufferSpan;
            if (decompressor is NoneTiffCompression)
            {
                // Only the final strip's actual rows must be present. The buffer can also hold a full strip.
                stripData = stripData[..(int)this.CalculateUncompressedDataSize(width, stripHeight, -1)];
            }

            if (!decompressor.TryDecompress(
                    this.inputStream,
                    stripOffsets[stripIndex],
                    stripByteCounts[stripIndex],
                    stripHeight,
                    stripData,
                    this.Options.SegmentIntegrityHandling,
                    cancellationToken))
            {
                continue;
            }

            colorDecoder.Decode(stripBufferSpan, pixels, 0, top, width, stripHeight);
        }

        {
            // If the color decoder is the palette decoder we need to capture its palette.
            if (colorDecoder is PaletteTiffColor<TPixel> paletteDecoder)
            {
                TiffFrameMetadata tiffFrameMetadata = frame.Metadata.GetTiffMetadata();
                tiffFrameMetadata.LocalColorTable = paletteDecoder.PaletteColors;
            }
        }
    }

    /// <summary>
    /// Decodes the image data for Tiff's which arrange the pixel data in tiles and the planar configuration.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="frame">The image frame to decode into.</param>
    /// <param name="tileWidth">The width in pixels of the tile.</param>
    /// <param name="tileLength">The height in pixels of the tile.</param>
    /// <param name="tilesAcross">The number of tiles horizontally.</param>
    /// <param name="tilesDown">The number of tiles vertically.</param>
    /// <param name="tileOffsets">The tile offsets.</param>
    /// <param name="tileByteCounts">The tile byte counts.</param>
    /// <param name="cancellationToken">The token to monitor cancellation.</param>
    private void DecodeTilesPlanar<TPixel>(
        ImageFrame<TPixel> frame,
        int tileWidth,
        int tileLength,
        int tilesAcross,
        int tilesDown,
        Span<ulong> tileOffsets,
        Span<ulong> tileByteCounts,
        CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Buffer2D<TPixel> pixels = frame.PixelBuffer;
        int width = pixels.Width;
        int height = pixels.Height;
        int bitsPerPixel = this.BitsPerPixel;
        int channels = this.BitsPerSample.Channels;
        int tilesPerChannel = tileOffsets.Length / channels;

        IMemoryOwner<byte>[] tilesBuffers = new IMemoryOwner<byte>[channels];

        try
        {
            for (int i = 0; i < tilesBuffers.Length; i++)
            {
                // Each buffer holds one plane, not every component of a pixel. Tile padding still uses the full tile dimensions.
                ulong uncompressedTileSize = this.CalculateStripBufferSize(tileWidth, tileLength, i);
                if (uncompressedTileSize > int.MaxValue)
                {
                    TiffThrowHelper.ThrowNotSupported("Tiles larger than Int32.MaxValue bytes are not supported.");
                }

                tilesBuffers[i] = this.memoryAllocator.Allocate<byte>((int)uncompressedTileSize, AllocationOptions.Clean);
            }

            using TiffBaseDecompressor decompressor = this.CreateDecompressor<TPixel>(frame.Width, bitsPerPixel, frame.Metadata, true, tileWidth, tileLength);
            TiffBasePlanarColorDecoder<TPixel> colorDecoder = this.CreatePlanarColorDecoder<TPixel>(frame.Metadata);

            int tileIndex = 0;
            int remainingPixelsInColumn = height;
            for (int tileY = 0; tileY < tilesDown; tileY++)
            {
                int remainingPixelsInRow = width;
                int pixelColumnOffset = tileY * tileLength;
                bool isLastVerticalTile = tileY == tilesDown - 1;
                for (int tileX = 0; tileX < tilesAcross; tileX++)
                {
                    int pixelRowOffset = tileX * tileWidth;
                    bool isLastHorizontalTile = tileX == tilesAcross - 1;
                    int tileIndexForChannel = tileIndex;
                    for (int i = 0; i < channels; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        Span<byte> tileBuffer = tilesBuffers[i].GetSpan();
                        if (decompressor is NoneTiffCompression)
                        {
                            tileBuffer = tileBuffer[..(int)this.CalculateUncompressedDataSize(tileWidth, tileLength, i)];
                        }

                        decompressor.Decompress(
                            this.inputStream,
                            tileOffsets[tileIndexForChannel],
                            tileByteCounts[tileIndexForChannel],
                            tileLength,
                            tileBuffer,
                            cancellationToken);

                        tileIndexForChannel += tilesPerChannel;
                    }

                    if (isLastHorizontalTile && remainingPixelsInRow < tileWidth)
                    {
                        // Adjust pixel data in the tile buffer to fit the smaller then usual tile width.
                        for (int i = 0; i < channels; i++)
                        {
                            Span<byte> tileBufferSpan = tilesBuffers[i].GetSpan();
                            int sourceRowBytes = tileWidth;
                            int visibleRowBytes = remainingPixelsInRow;
                            int rows = tileLength;

                            if (i > 0 && !this.CanReadStripRows())
                            {
                                // A subsampled YCbCr chroma plane stores one sample for each group. A stored row holds
                                // ceil(width / horizontalSubSampling) samples, and the plane holds ceil(tileLength / verticalSubSampling) rows.
                                sourceRowBytes = (int)this.CalculateUncompressedDataSize(tileWidth, 1, i);
                                visibleRowBytes = (int)this.CalculateUncompressedDataSize(remainingPixelsInRow, 1, i);
                                rows = (int)this.CalculateUncompressedDataSize(1, tileLength, i);
                            }

                            for (int y = 0; y < rows; y++)
                            {
                                Span<byte> adjustedRow = tileBufferSpan.Slice(y * visibleRowBytes, visibleRowBytes);
                                tileBufferSpan.Slice(y * sourceRowBytes, visibleRowBytes).CopyTo(adjustedRow);
                            }
                        }
                    }

                    colorDecoder.Decode(
                        tilesBuffers,
                        pixels,
                        pixelRowOffset,
                        pixelColumnOffset,
                        isLastHorizontalTile ? remainingPixelsInRow : tileWidth,
                        isLastVerticalTile ? remainingPixelsInColumn : tileLength);

                    remainingPixelsInRow -= tileWidth;
                    tileIndex++;
                }

                remainingPixelsInColumn -= tileLength;
            }
        }
        finally
        {
            foreach (IMemoryOwner<byte> buf in tilesBuffers)
            {
                buf?.Dispose();
            }
        }
    }

    /// <summary>
    /// Decodes the image data for TIFFs which arrange the pixel data in tiles and the chunky configuration.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="frame">The image frame to decode into.</param>
    /// <param name="tileWidth">The width in pixels of the tile.</param>
    /// <param name="tileLength">The height in pixels of the tile.</param>
    /// <param name="tilesAcross">The number of tiles horizontally.</param>
    /// <param name="tilesDown">The number of tiles vertically.</param>
    /// <param name="tileOffsets">The tile offsets.</param>
    /// <param name="tileByteCounts">The tile byte counts.</param>
    /// <param name="cancellationToken">The token to monitor cancellation.</param>
    private void DecodeTilesChunky<TPixel>(
        ImageFrame<TPixel> frame,
        int tileWidth,
        int tileLength,
        int tilesAcross,
        int tilesDown,
        Span<ulong> tileOffsets,
        Span<ulong> tileByteCounts,
        CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Buffer2D<TPixel> pixels = frame.PixelBuffer;
        int width = pixels.Width;
        int height = pixels.Height;
        int bitsPerPixel = this.BitsPerPixel;
        int tileBufferSize = GetTileBufferSize(tileWidth, tileLength, bitsPerPixel, out int bytesPerTileRow);

        using IMemoryOwner<byte> tileBuffer = this.memoryAllocator.Allocate<byte>(tileBufferSize, AllocationOptions.Clean);
        Span<byte> tileBufferSpan = tileBuffer.GetSpan();

        using TiffBaseDecompressor decompressor = this.CreateDecompressor<TPixel>(frame.Width, bitsPerPixel, frame.Metadata, true, tileWidth, tileLength);
        TiffBaseColorDecoder<TPixel> colorDecoder = this.CreateChunkyColorDecoder<TPixel>(frame.Metadata);

        int tileIndex = 0;
        for (int tileY = 0; tileY < tilesDown; tileY++)
        {
            int rowStartY = tileY * tileLength;
            int rowEndY = Math.Min(rowStartY + tileLength, height);

            for (int tileX = 0; tileX < tilesAcross; tileX++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                bool isLastHorizontalTile = tileX == tilesAcross - 1;
                int remainingPixelsInRow = width - (tileX * tileWidth);

                if (!decompressor.TryDecompress(
                        this.inputStream,
                        tileOffsets[tileIndex],
                        tileByteCounts[tileIndex],
                        tileLength,
                        tileBufferSpan,
                        this.Options.SegmentIntegrityHandling,
                        cancellationToken))
                {
                    tileIndex++;
                    continue;
                }

                int tileBufferOffset = 0;
                int bytesToCopy = isLastHorizontalTile ? (int)RoundUpToMultipleOfEight((long)bitsPerPixel * remainingPixelsInRow) : bytesPerTileRow;
                int rowWidth = Math.Min(tileWidth, remainingPixelsInRow);
                int left = tileX * tileWidth;

                for (int y = rowStartY; y < rowEndY; y++)
                {
                    // Decode the tile row directly into the pixel buffer.
                    ReadOnlySpan<byte> tileRowSpan = tileBufferSpan.Slice(tileBufferOffset, bytesToCopy);
                    colorDecoder.Decode(tileRowSpan, pixels, left, y, rowWidth, 1);
                    tileBufferOffset += bytesPerTileRow;
                }

                tileIndex++;
            }
        }

        // If the color decoder is the palette decoder we need to capture its palette.
        if (colorDecoder is PaletteTiffColor<TPixel> paletteDecoder)
        {
            TiffFrameMetadata tiffFrameMetadata = frame.Metadata.GetTiffMetadata();
            tiffFrameMetadata.LocalColorTable = paletteDecoder.PaletteColors;
        }
    }

    private TiffBaseColorDecoder<TPixel> CreateChunkyColorDecoder<TPixel>(ImageFrameMetadata metadata)
        where TPixel : unmanaged, IPixel<TPixel> =>
        TiffColorDecoderFactory<TPixel>.Create(
            metadata,
            this.Options,
            this.configuration,
            this.memoryAllocator,
            this.ColorType,
            this.BitsPerSample,
            this.ExtraSamplesType,
            this.ColorMap,
            this.ReferenceBlackAndWhite,
            this.YcbcrCoefficients,
            this.YcbcrSubSampling,
            this.CompressionType,
            this.byteOrder);

    private TiffBasePlanarColorDecoder<TPixel> CreatePlanarColorDecoder<TPixel>(ImageFrameMetadata metadata)
        where TPixel : unmanaged, IPixel<TPixel> =>
        TiffColorDecoderFactory<TPixel>.CreatePlanar(
            metadata,
            this.Options,
            this.configuration,
            this.memoryAllocator,
            this.ColorType,
            this.BitsPerSample,
            this.ExtraSamplesType,
            this.ColorMap,
            this.ReferenceBlackAndWhite,
            this.YcbcrCoefficients,
            this.YcbcrSubSampling,
            this.byteOrder);

    private TiffBaseDecompressor CreateDecompressor<TPixel>(
        int frameWidth,
        int bitsPerPixel,
        ImageFrameMetadata metadata,
        bool isTiled = false,
        int tileWidth = 0,
        int tileHeight = 0)
        where TPixel : unmanaged, IPixel<TPixel> =>
        TiffDecompressorsFactory.Create(
            this.Options,
            this.CompressionType,
            this.memoryAllocator,
            this.PhotometricInterpretation,
            frameWidth,
            bitsPerPixel,
            metadata,
            this.ColorType,
            this.Predictor,
            this.FaxCompressionOptions,
            this.JpegTables,
            this.OldJpegCompressionStartOfImageMarker.GetValueOrDefault(),
            this.FillOrder,
            this.byteOrder,
            isTiled,
            tileWidth,
            tileHeight);

    private IMemoryOwner<ulong> ConvertNumbers(Array array, out Span<ulong> span)
    {
        if (array is Number[] numbers)
        {
            IMemoryOwner<ulong> memory = this.memoryAllocator.Allocate<ulong>(numbers.Length);
            span = memory.GetSpan();
            for (int i = 0; i < numbers.Length; i++)
            {
                span[i] = (uint)numbers[i];
            }

            return memory;
        }

        DebugGuard.IsTrue(array is ulong[], $"Expected {nameof(UInt64)} array.");
        span = (ulong[])array;
        return null;
    }

    /// <summary>
    /// Calculates the size (in bytes) for a pixel buffer using the determined color format.
    /// </summary>
    /// <param name="width">The width for the desired pixel buffer.</param>
    /// <param name="height">The height for the desired pixel buffer.</param>
    /// <param name="plane">The index of the plane for planar image configuration (or zero for chunky).</param>
    /// <returns>The size (in bytes) of the required pixel buffer.</returns>
    private ulong CalculateStripBufferSize(int width, int height, int plane = -1)
    {
        DebugGuard.MustBeLessThanOrEqualTo(plane, 3, nameof(plane));

        int bitsPerPixel = 0;

        if (this.PlanarConfiguration == TiffPlanarConfiguration.Chunky)
        {
            DebugGuard.IsTrue(plane == -1, "Expected Chunky planar.");

            if (this.CompressionType == TiffDecoderCompressionType.None && !this.CanReadStripRows())
            {
                return this.CalculateUncompressedDataSize(width, height, plane);
            }

            bitsPerPixel = this.BitsPerPixel;
        }
        else
        {
            switch (plane)
            {
                case 0:
                    bitsPerPixel = this.BitsPerSample.Channel0;
                    break;
                case 1:
                    bitsPerPixel = this.BitsPerSample.Channel1;
                    break;
                case 2:
                    bitsPerPixel = this.BitsPerSample.Channel2;
                    break;
                case 3:
                    bitsPerPixel = this.BitsPerSample.Channel3;
                    break;
                default:
                    TiffThrowHelper.ThrowNotSupported("More then 4 color channels are not supported");
                    break;
            }
        }

        ulong bytesPerRow = (((ulong)width * (ulong)bitsPerPixel) + 7) / 8;
        return bytesPerRow * (ulong)height;
    }

    /// <summary>
    /// Calculates the encoded byte count for an uncompressed strip, tile, or individual row.
    /// </summary>
    /// <param name="width">The stored row width, including tile padding when applicable.</param>
    /// <param name="height">The number of stored rows.</param>
    /// <param name="plane">The planar component index, or -1 for chunky data.</param>
    /// <returns>The number of encoded bytes required for these samples.</returns>
    private ulong CalculateUncompressedDataSize(int width, int height, int plane)
    {
        if (this.CanReadStripRows())
        {
            return this.CalculateStripBufferSize(width, height, plane);
        }

        ulong horizontal = this.YcbcrSubSampling[0];
        ulong vertical = this.YcbcrSubSampling[1];
        ulong groupsAcross = ((ulong)width + horizontal - 1) / horizontal;
        ulong groupsDown = ((ulong)height + vertical - 1) / vertical;

        // Chunky YCbCr stores horizontal * vertical luminance samples, then one Cb and one Cr sample per group.
        // Planar YCbCr stores full-resolution luminance and one sample per group in each separate chroma plane.
        // Chroma expansion needs larger plane buffers, but those extra bytes are not required in the file.
        return this.PlanarConfiguration == TiffPlanarConfiguration.Chunky
            ? groupsAcross * groupsDown * ((horizontal * vertical) + 2)
            : plane == 0 ? (ulong)width * (ulong)height : groupsAcross * groupsDown;
    }

    /// <summary>
    /// Determines whether each uncompressed row can be read and decoded separately.
    /// </summary>
    /// <returns><see langword="true"/> if the rows of a strip can be decoded one at a time.</returns>
    private bool CanReadStripRows()
    {
        // Subsampled YCbCr groups can span rows. Read the complete strip before expanding its chroma samples.
        return this.PhotometricInterpretation != TiffPhotometricInterpretation.YCbCr
            || this.YcbcrSubSampling is null
            || (this.YcbcrSubSampling[0] == 1 && this.YcbcrSubSampling[1] == 1);
    }

    /// <summary>
    /// Converts a bit count to the number of bytes needed to store it.
    /// </summary>
    /// <param name="value">The number of bits.</param>
    /// <returns>The number of bytes, rounded up.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long RoundUpToMultipleOfEight(long value) => (value + 7) / 8;

    /// <summary>
    /// Gets the byte count of a tile with byte-aligned rows and verifies it fits in a span.
    /// </summary>
    /// <param name="tileWidth">The encoded tile width in pixels.</param>
    /// <param name="tileLength">The encoded tile height in rows.</param>
    /// <param name="bitsPerPixel">The number of bits per pixel.</param>
    /// <param name="bytesPerTileRow">The encoded row width in bytes, including padding.</param>
    /// <returns>The required tile buffer length in bytes.</returns>
    private static int GetTileBufferSize(int tileWidth, int tileLength, int bitsPerPixel, out int bytesPerTileRow)
    {
        long rowBytes = RoundUpToMultipleOfEight((long)tileWidth * bitsPerPixel);

        // Check the span limit before multiplying by the file's tile height.
        if (rowBytes > int.MaxValue / tileLength)
        {
            TiffThrowHelper.ThrowNotSupported("The TIFF tile buffer exceeds Int32.MaxValue bytes.");
        }

        bytesPerTileRow = (int)rowBytes;
        return bytesPerTileRow * tileLength;
    }
}
