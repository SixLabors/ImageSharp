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
    /// Indicating whether is BigTiff format.
    /// </summary>
    private bool isBigTiff;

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
        List<ImageFrame<TPixel>> frames = new();
        List<ImageFrameMetadata> framesMetadata = new();
        try
        {
            this.inputStream = stream;
            DirectoryReader reader = new(stream, this.configuration.MemoryAllocator);

            IList<ExifProfile> directories = reader.Read();
            this.byteOrder = reader.ByteOrder;
            this.isBigTiff = reader.IsBigTiff;

            uint frameCount = 0;
            foreach (ExifProfile ifd in directories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ImageFrame<TPixel> frame = this.DecodeFrame<TPixel>(ifd, cancellationToken);
                frames.Add(frame);
                framesMetadata.Add(frame.Metadata);

                if (++frameCount == this.maxFrames)
                {
                    break;
                }
            }

            ImageMetadata metadata = TiffDecoderMetadataCreator.Create(framesMetadata, this.skipMetadata, reader.ByteOrder, reader.IsBigTiff);

            // TODO: Tiff frames can have different sizes.
            ImageFrame<TPixel> root = frames[0];
            this.Dimensions = root.Size();
            foreach (ImageFrame<TPixel> frame in frames)
            {
                if (frame.Size() != root.Size())
                {
                    TiffThrowHelper.ThrowNotSupported("Images with different sizes are not supported");
                }
            }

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

        List<ImageFrameMetadata> framesMetadata = new();
        foreach (ExifProfile dir in directories)
        {
            framesMetadata.Add(this.CreateFrameMetadata(dir));
        }

        ExifProfile rootFrameExifProfile = directories[0];

        ImageMetadata metadata = TiffDecoderMetadataCreator.Create(framesMetadata, this.skipMetadata, reader.ByteOrder, reader.IsBigTiff);

        int width = GetImageWidth(rootFrameExifProfile);
        int height = GetImageHeight(rootFrameExifProfile);

        return new ImageInfo(new PixelTypeInfo((int)framesMetadata[0].GetTiffMetadata().BitsPerPixel), new(width, height), metadata, framesMetadata);
    }

    /// <summary>
    /// Decodes the image data from a specified IFD.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="tags">The IFD tags.</param>
    /// <param name="cancellationToken">The token to monitor cancellation.</param>
    /// <returns>The tiff frame.</returns>
    private ImageFrame<TPixel> DecodeFrame<TPixel>(ExifProfile tags, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        ImageFrameMetadata imageFrameMetaData = this.CreateFrameMetadata(tags);
        bool isTiled = this.VerifyAndParse(tags, imageFrameMetaData.GetTiffMetadata());

        int width = GetImageWidth(tags);
        int height = GetImageHeight(tags);
        ImageFrame<TPixel> frame = new(this.configuration, width, height, imageFrameMetaData);

        if (isTiled)
        {
            this.DecodeImageWithTiles(tags, frame, cancellationToken);
        }
        else
        {
            this.DecodeImageWithStrips(tags, frame, cancellationToken);
        }

        return frame;
    }

    private ImageFrameMetadata CreateFrameMetadata(ExifProfile tags)
    {
        ImageFrameMetadata imageFrameMetaData = new();
        if (!this.skipMetadata)
        {
            imageFrameMetaData.TrySetExifProfile(tags);
        }

        TiffFrameMetadata.Parse(imageFrameMetaData.GetTiffMetadata(), tags);

        return imageFrameMetaData;
    }

    /// <summary>
    /// Decodes the image data for Tiff's which arrange the pixel data in stripes.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="tags">The IFD tags.</param>
    /// <param name="frame">The image frame to decode into.</param>
    /// <param name="cancellationToken">The token to monitor cancellation.</param>
    private void DecodeImageWithStrips<TPixel>(ExifProfile tags, ImageFrame<TPixel> frame, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int rowsPerStrip;
        if (tags.TryGetValue(ExifTag.RowsPerStrip, out IExifValue<Number> value))
        {
            rowsPerStrip = (int)value.Value;
        }
        else
        {
            rowsPerStrip = TiffConstants.RowsPerStripInfinity;
        }

        Array stripOffsetsArray = (Array)tags.GetValueInternal(ExifTag.StripOffsets).GetValue();
        Array stripByteCountsArray = (Array)tags.GetValueInternal(ExifTag.StripByteCounts).GetValue();

        using IMemoryOwner<ulong> stripOffsetsMemory = this.ConvertNumbers(stripOffsetsArray, out Span<ulong> stripOffsets);
        using IMemoryOwner<ulong> stripByteCountsMemory = this.ConvertNumbers(stripByteCountsArray, out Span<ulong> stripByteCounts);

        if (this.PlanarConfiguration == TiffPlanarConfiguration.Planar)
        {
            this.DecodeStripsPlanar(
                frame,
                rowsPerStrip,
                stripOffsets,
                stripByteCounts,
                cancellationToken);
        }
        else
        {
            this.DecodeStripsChunky(
                frame,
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
    /// <param name="cancellationToken">The token to monitor cancellation.</param>
    private void DecodeImageWithTiles<TPixel>(ExifProfile tags, ImageFrame<TPixel> frame, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Buffer2D<TPixel> pixels = frame.PixelBuffer;
        int width = pixels.Width;
        int height = pixels.Height;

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
    /// <param name="rowsPerStrip">The number of rows per strip of data.</param>
    /// <param name="stripOffsets">An array of byte offsets to each strip in the image.</param>
    /// <param name="stripByteCounts">An array of the size of each strip (in bytes).</param>
    /// <param name="cancellationToken">The token to monitor cancellation.</param>
    private void DecodeStripsPlanar<TPixel>(ImageFrame<TPixel> frame, int rowsPerStrip, Span<ulong> stripOffsets, Span<ulong> stripByteCounts, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int stripsPerPixel = this.BitsPerSample.Channels;
        int stripsPerPlane = stripOffsets.Length / stripsPerPixel;
        int bitsPerPixel = this.BitsPerPixel;

        Buffer2D<TPixel> pixels = frame.PixelBuffer;

        IMemoryOwner<byte>[] stripBuffers = new IMemoryOwner<byte>[stripsPerPixel];

        try
        {
            for (int stripIndex = 0; stripIndex < stripBuffers.Length; stripIndex++)
            {
                ulong uncompressedStripSize = this.CalculateStripBufferSize(frame.Width, rowsPerStrip, stripIndex);

                if (uncompressedStripSize > int.MaxValue)
                {
                    TiffThrowHelper.ThrowNotSupported("Strips larger than Int32.MaxValue bytes are not supported for compressed images.");
                }

                // A strip can give fewer samples than the plane has. Pooled memory is not clear, so clear it before the first strip.
                stripBuffers[stripIndex] = this.memoryAllocator.Allocate<byte>((int)uncompressedStripSize, AllocationOptions.Clean);
            }

            using TiffBaseDecompressor decompressor = this.CreateDecompressor<TPixel>(frame.Width, bitsPerPixel);
            TiffBasePlanarColorDecoder<TPixel> colorDecoder = this.CreatePlanarColorDecoder<TPixel>();

            for (int i = 0; i < stripsPerPlane; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int stripHeight = i < stripsPerPlane - 1 || frame.Height % rowsPerStrip == 0 ? rowsPerStrip : frame.Height % rowsPerStrip;

                int stripIndex = i;
                for (int planeIndex = 0; planeIndex < stripsPerPixel; planeIndex++)
                {
                    decompressor.Decompress(
                        this.inputStream,
                        stripOffsets[stripIndex],
                        stripByteCounts[stripIndex],
                        stripHeight,
                        stripBuffers[planeIndex].GetSpan(),
                        cancellationToken);

                    stripIndex += stripsPerPlane;
                }

                colorDecoder.Decode(stripBuffers, pixels, 0, rowsPerStrip * i, frame.Width, stripHeight);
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
    /// <param name="rowsPerStrip">The rows per strip.</param>
    /// <param name="stripOffsets">The strip offsets.</param>
    /// <param name="stripByteCounts">The strip byte counts.</param>
    /// <param name="cancellationToken">The token to monitor cancellation.</param>
    private void DecodeStripsChunky<TPixel>(ImageFrame<TPixel> frame, int rowsPerStrip, Span<ulong> stripOffsets, Span<ulong> stripByteCounts, CancellationToken cancellationToken)
       where TPixel : unmanaged, IPixel<TPixel>
    {
        // If the rowsPerStrip has the default value, which is effectively infinity. That is, the entire image is one strip.
        if (rowsPerStrip == TiffConstants.RowsPerStripInfinity)
        {
            rowsPerStrip = frame.Height;
        }

        ulong uncompressedStripSize = this.CalculateStripBufferSize(frame.Width, rowsPerStrip);
        int bitsPerPixel = this.BitsPerPixel;
        Buffer2D<TPixel> pixels = frame.PixelBuffer;

        int width = frame.Width;
        int height = frame.Height;

        using TiffBaseDecompressor decompressor = this.CreateDecompressor<TPixel>(width, bitsPerPixel);
        TiffBaseColorDecoder<TPixel> colorDecoder = this.CreateChunkyColorDecoder<TPixel>();

        // There exists in this world TIFF files with uncompressed strips larger than Int32.MaxValue.
        // We can read them, but we cannot allocate a buffer that large to hold the uncompressed data.
        // In this scenario we fall back to reading and decoding one row at a time.
        //
        // The NoneTiffCompression decompressor can be used to read individual rows since we have
        // a guarantee that each row required the same number of bytes.
        if (decompressor is NoneTiffCompression none && uncompressedStripSize > int.MaxValue)
        {
            ulong bytesPerRowU = this.CalculateStripBufferSize(frame.Width, 1);

            // This should never happen, but we check just to be sure.
            if (bytesPerRowU > int.MaxValue)
            {
                TiffThrowHelper.ThrowNotSupported("Strips larger than Int32.MaxValue bytes are not supported for compressed images.");
            }

            int bytesPerRow = (int)bytesPerRowU;
            using IMemoryOwner<byte> rowBufferOwner = this.memoryAllocator.Allocate<byte>(bytesPerRow, AllocationOptions.Clean);
            Span<byte> rowBuffer = rowBufferOwner.GetSpan();
            for (int stripIndex = 0; stripIndex < stripOffsets.Length; stripIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int stripHeight = stripIndex < stripOffsets.Length - 1 || height % rowsPerStrip == 0
                    ? rowsPerStrip
                    : height % rowsPerStrip;

                int top = rowsPerStrip * stripIndex;
                if (top + stripHeight > height)
                {
                    break;
                }

                ulong baseOffset = stripOffsets[stripIndex];
                ulong available = stripByteCounts[stripIndex];
                ulong required = (ulong)bytesPerRow * (ulong)stripHeight;
                if (available < required)
                {
                    break;
                }

                for (int r = 0; r < stripHeight; r++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    ulong rowOffset = baseOffset + ((ulong)r * (ulong)bytesPerRow);

                    // Use the NoneTiffCompression decompressor to read exactly one row.
                    none.Decompress(
                        this.inputStream,
                        rowOffset,
                        (ulong)bytesPerRow,
                        1,
                        rowBuffer,
                        cancellationToken);

                    colorDecoder.Decode(rowBuffer, pixels, 0, top + r, width, 1);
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

        for (int stripIndex = 0; stripIndex < stripOffsets.Length; stripIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            int stripHeight = stripIndex < stripOffsets.Length - 1 || height % rowsPerStrip == 0
                ? rowsPerStrip
                : height % rowsPerStrip;

            int top = rowsPerStrip * stripIndex;
            if (top + stripHeight > height)
            {
                // Make sure we ignore any strips that are not needed for the image (if too many are present).
                break;
            }

            decompressor.Decompress(
                this.inputStream,
                stripOffsets[stripIndex],
                stripByteCounts[stripIndex],
                stripHeight,
                stripBufferSpan,
                cancellationToken);

            colorDecoder.Decode(stripBufferSpan, pixels, 0, top, width, stripHeight);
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
            int uncompressedTilesSize = GetTileBufferSize(tileWidth, tileLength, bitsPerPixel, out _);
            for (int i = 0; i < tilesBuffers.Length; i++)
            {
                tilesBuffers[i] = this.memoryAllocator.Allocate<byte>(uncompressedTilesSize, AllocationOptions.Clean);
            }

            using TiffBaseDecompressor decompressor = this.CreateDecompressor<TPixel>(frame.Width, bitsPerPixel, true, tileWidth, tileLength);
            TiffBasePlanarColorDecoder<TPixel> colorDecoder = this.CreatePlanarColorDecoder<TPixel>();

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

                        decompressor.Decompress(
                            this.inputStream,
                            tileOffsets[tileIndexForChannel],
                            tileByteCounts[tileIndexForChannel],
                            tileLength,
                            tilesBuffers[i].GetSpan(),
                            cancellationToken);

                        tileIndexForChannel += tilesPerChannel;
                    }

                    if (isLastHorizontalTile && remainingPixelsInRow < tileWidth)
                    {
                        // Adjust pixel data in the tile buffer to fit the smaller then usual tile width.
                        for (int i = 0; i < channels; i++)
                        {
                            Span<byte> tileBufferSpan = tilesBuffers[i].GetSpan();
                            for (int y = 0; y < tileLength; y++)
                            {
                                int currentRowOffset = y * tileWidth;
                                Span<byte> adjustedRow = tileBufferSpan.Slice(y * remainingPixelsInRow, remainingPixelsInRow);
                                tileBufferSpan.Slice(currentRowOffset, remainingPixelsInRow).CopyTo(adjustedRow);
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

        using TiffBaseDecompressor decompressor = this.CreateDecompressor<TPixel>(frame.Width, bitsPerPixel, true, tileWidth, tileLength);
        TiffBaseColorDecoder<TPixel> colorDecoder = this.CreateChunkyColorDecoder<TPixel>();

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

                decompressor.Decompress(
                    this.inputStream,
                    tileOffsets[tileIndex],
                    tileByteCounts[tileIndex],
                    tileLength,
                    tileBufferSpan,
                    cancellationToken);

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
    }

    private TiffBaseColorDecoder<TPixel> CreateChunkyColorDecoder<TPixel>()
        where TPixel : unmanaged, IPixel<TPixel> =>
        TiffColorDecoderFactory<TPixel>.Create(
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

    private TiffBasePlanarColorDecoder<TPixel> CreatePlanarColorDecoder<TPixel>()
        where TPixel : unmanaged, IPixel<TPixel> =>
        TiffColorDecoderFactory<TPixel>.CreatePlanar(
            this.ColorType,
            this.BitsPerSample,
            this.ExtraSamplesType,
            this.ColorMap,
            this.ReferenceBlackAndWhite,
            this.YcbcrCoefficients,
            this.YcbcrSubSampling,
            this.byteOrder);

    private TiffBaseDecompressor CreateDecompressor<TPixel>(int frameWidth, int bitsPerPixel, bool isTiled = false, int tileWidth = 0, int tileHeight = 0)
        where TPixel : unmanaged, IPixel<TPixel> =>
        TiffDecompressorsFactory.Create(
            this.Options,
            this.CompressionType,
            this.memoryAllocator,
            this.PhotometricInterpretation,
            frameWidth,
            bitsPerPixel,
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
    /// Gets the width of the image frame.
    /// </summary>
    /// <param name="exifProfile">The image frame exif profile.</param>
    /// <returns>The image width.</returns>
    private static int GetImageWidth(ExifProfile exifProfile)
    {
        if (!exifProfile.TryGetValue(ExifTag.ImageWidth, out IExifValue<Number> width))
        {
            TiffThrowHelper.ThrowInvalidImageContentException("The TIFF image frame is missing the ImageWidth");
        }

        DebugGuard.MustBeLessThanOrEqualTo((ulong)width.Value, (ulong)int.MaxValue, nameof(ExifTag.ImageWidth));

        return (int)width.Value;
    }

    /// <summary>
    /// Gets the height of the image frame.
    /// </summary>
    /// <param name="exifProfile">The image frame exif profile.</param>
    /// <returns>The image height.</returns>
    private static int GetImageHeight(ExifProfile exifProfile)
    {
        if (!exifProfile.TryGetValue(ExifTag.ImageLength, out IExifValue<Number> height))
        {
            TiffThrowHelper.ThrowImageFormatException("The TIFF image frame is missing the ImageLength");
        }

        return (int)height.Value;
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
