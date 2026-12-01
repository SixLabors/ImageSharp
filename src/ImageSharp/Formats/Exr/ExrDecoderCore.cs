// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.
#nullable disable

using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using SixLabors.ImageSharp.Formats.Exr.Compression;
using SixLabors.ImageSharp.Formats.Exr.Constants;
using SixLabors.ImageSharp.IO;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Exr;

/// <summary>
/// Performs the OpenExr decoding operation.
/// </summary>
internal sealed class ExrDecoderCore : ImageDecoderCore
{
    /// <summary>
    /// The mask of the file version in the version field.
    /// </summary>
    private const uint VersionMask = 0xFF;

    /// <summary>
    /// The version field flag of the tiled files.
    /// </summary>
    private const uint TiledFlag = 0x200;

    /// <summary>
    /// The number of compression methods that OpenEXR defines. A larger value is not valid.
    /// </summary>
    private const int CompressionMethodCount = 14;

    /// <summary>
    /// Reusable buffer.
    /// </summary>
    private InlineArray8<byte> buffer;

    /// <summary>
    /// Used for allocating memory during processing operations.
    /// </summary>
    private readonly MemoryAllocator memoryAllocator;

    /// <summary>
    /// The global configuration.
    /// </summary>
    private readonly Configuration configuration;

    /// <summary>
    /// The metadata.
    /// </summary>
    private ImageMetadata metadata;

    /// <summary>
    /// The exr specific metadata.
    /// </summary>
    private ExrMetadata exrMetadata;

    /// <summary>
    /// Initializes a new instance of the <see cref="ExrDecoderCore"/> class.
    /// </summary>
    /// <param name="options">The options.</param>
    public ExrDecoderCore(ExrDecoderOptions options)
        : base(options.GeneralOptions)
    {
        this.configuration = options.GeneralOptions.Configuration;
        this.memoryAllocator = this.configuration.MemoryAllocator;
    }

    /// <summary>
    /// Gets or sets the image width.
    /// </summary>
    private int Width { get; set; }

    /// <summary>
    /// Gets or sets the image height.
    /// </summary>
    private int Height { get; set; }

    /// <summary>
    /// Gets or sets the image channel info's.
    /// </summary>
    private IList<ExrChannelInfo> Channels { get; set; }

    /// <summary>
    /// Gets or sets the compression method.
    /// </summary>
    private ExrCompression Compression { get; set; }

    /// <summary>
    /// Gets or sets the image data type, either RGB, RGBA or gray.
    /// </summary>
    private ExrImageDataType ImageDataType { get; set; }

    /// <summary>
    /// Gets or sets the pixel type.
    /// </summary>
    private ExrPixelType PixelType { get; set; }

    /// <summary>
    /// Gets or sets the header attributes.
    /// </summary>
    private ExrHeaderAttributes HeaderAttributes { get; set; }

    /// <summary>
    /// Gets or sets the earliest valid stream position for a scanline chunk.
    /// </summary>
    private long MinimumChunkOffset { get; set; }

    /// <inheritdoc />
    protected override Image<TPixel> Decode<TPixel>(BufferedReadStream stream, CancellationToken cancellationToken)
    {
        this.ReadExrHeader(stream);
        if (!this.IsSupportedCompression())
        {
            ExrThrowHelper.ThrowNotSupported($"Compression {this.Compression} is not yet supported");
        }

        Image<TPixel> image = null;
        try
        {
            image = new Image<TPixel>(this.configuration, this.Width, this.Height, this.metadata);
            Buffer2D<TPixel> pixels = image.GetRootFramePixelBuffer();

            switch (this.PixelType)
            {
                case ExrPixelType.Half:
                case ExrPixelType.Float:
                    this.DecodeFloatingPointPixelData(stream, pixels, cancellationToken);
                    break;
                case ExrPixelType.UnsignedInt:
                    this.DecodeUnsignedIntPixelData(stream, pixels, cancellationToken);
                    break;
                default:
                    ExrThrowHelper.ThrowNotSupported("Pixel type is not supported");
                    break;
            }

            return image;
        }
        catch
        {
            image?.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    protected override ImageInfo Identify(BufferedReadStream stream, CancellationToken cancellationToken)
    {
        this.ReadExrHeader(stream);

        // The data window bounds are inclusive. ReadExrHeader calculates the size from them.
        return new ImageInfo(new Size(this.Width, this.Height), this.metadata);
    }

    /// <summary>
    /// Decodes image data with floating point pixel data.
    /// </summary>
    /// <typeparam name="TPixel">The type of the pixels.</typeparam>
    /// <param name="stream">The stream to read from.</param>
    /// <param name="pixels">The pixel buffer.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    private void DecodeFloatingPointPixelData<TPixel>(BufferedReadStream stream, Buffer2D<TPixel> pixels, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        bool hasAlpha = this.HasAlpha();
        ulong bytesPerRow = ExrUtils.CalculateBytesPerRow(this.Channels, (uint)this.Width);
        uint rowsPerBlock = ExrUtils.RowsPerBlock(this.Compression);
        ulong bytesPerBlock = bytesPerRow * rowsPerBlock;
        if (bytesPerBlock > int.MaxValue)
        {
            ExrThrowHelper.ThrowInvalidImageContentException("EXR block size exceeds the maximum allowed size.");
        }

        int width = this.Width;
        int height = this.Height;

        // EXR can omit color channels. Initialize their planes once so absent channels remain black on every row.
        using IMemoryOwner<float> rowBuffer = this.memoryAllocator.Allocate<float>(width * 4, AllocationOptions.Clean);
        using IMemoryOwner<byte> decompressedPixelDataBuffer = this.memoryAllocator.Allocate<byte>((int)bytesPerBlock);
        Span<byte> decompressedPixelData = decompressedPixelDataBuffer.GetSpan();
        Span<float> redPixelData = rowBuffer.GetSpan()[..width];
        Span<float> greenPixelData = rowBuffer.GetSpan().Slice(width, width);
        Span<float> bluePixelData = rowBuffer.GetSpan().Slice(width * 2, width);
        Span<float> alphaPixelData = rowBuffer.GetSpan().Slice(width * 3, width);

        using ExrBaseDecompressor decompressor = ExrDecompressorFactory.Create(
            this.Compression,
            this.memoryAllocator,
            width,
            (uint)bytesPerBlock,
            (uint)bytesPerRow,
            rowsPerBlock,
            this.Channels,
            this.PixelType,
            this.Options.SegmentIntegrityHandling);

        int decodedRows = 0;
        while (decodedRows < height)
        {
            ulong rowOffset = this.ReadUnsignedLong(stream);
            long nextRowOffsetPosition = stream.Position;

            this.ValidateChunkOffset(rowOffset, stream);
            stream.Position = (long)rowOffset;

            // Chunk coordinates are signed and absolute; pixel rows are relative to the data window.
            uint rowStartIndex = (uint)((long)this.ReadSignedInteger(stream) - this.HeaderAttributes.DataWindow.YMin);
            if (rowStartIndex >= height)
            {
                ExrThrowHelper.ThrowInvalidImageContentException("EXR chunk row index is outside the data window.");
            }

            uint compressedBytesCount = this.ReadUnsignedInteger(stream);
            uint rowsInBlock = Math.Min(rowsPerBlock, (uint)height - rowStartIndex);
            uint uncompressedBytesCount = (uint)(bytesPerRow * rowsInBlock);

            this.DecompressBlock(decompressor, stream, compressedBytesCount, uncompressedBytesCount, decompressedPixelData);

            int offset = 0;
            for (uint rowIndex = rowStartIndex; rowIndex < rowStartIndex + rowsPerBlock && rowIndex < height; rowIndex++)
            {
                Span<TPixel> pixelRow = pixels.DangerousGetRowSpan((int)rowIndex);
                for (int channelIdx = 0; channelIdx < this.Channels.Count; channelIdx++)
                {
                    ExrChannelInfo channel = this.Channels[channelIdx];
                    offset += ReadFloatChannelData(
                        channel,
                        decompressedPixelData[offset..],
                        redPixelData,
                        greenPixelData,
                        bluePixelData,
                        alphaPixelData,
                        width);
                }

                for (int x = 0; x < width; x++)
                {
                    Vector4 pixelValue = new(redPixelData[x], greenPixelData[x], bluePixelData[x], hasAlpha ? alphaPixelData[x] : 1F);

                    // OpenEXR channels are associated color values, not values in the destination pixel format's native numeric range.
                    pixelRow[x] = TPixel.FromAssociatedScaledVector4(pixelValue);
                }

                decodedRows++;
            }

            stream.Position = nextRowOffsetPosition;

            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>
    /// Decodes image data with unsigned int pixel data.
    /// </summary>
    /// <typeparam name="TPixel">The type of the pixels.</typeparam>
    /// <param name="stream">The stream to read from.</param>
    /// <param name="pixels">The pixel buffer.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    private void DecodeUnsignedIntPixelData<TPixel>(BufferedReadStream stream, Buffer2D<TPixel> pixels, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        bool hasAlpha = this.HasAlpha();
        ulong bytesPerRow = ExrUtils.CalculateBytesPerRow(this.Channels, (uint)this.Width);
        uint rowsPerBlock = ExrUtils.RowsPerBlock(this.Compression);
        ulong bytesPerBlock = bytesPerRow * rowsPerBlock;
        if (bytesPerBlock > int.MaxValue)
        {
            ExrThrowHelper.ThrowInvalidImageContentException("EXR block size exceeds the maximum allowed size.");
        }

        int width = this.Width;
        int height = this.Height;

        // EXR can omit color channels. Initialize their planes once so absent channels remain black on every row.
        using IMemoryOwner<uint> rowBuffer = this.memoryAllocator.Allocate<uint>(width * 4, AllocationOptions.Clean);
        using IMemoryOwner<byte> decompressedPixelDataBuffer = this.memoryAllocator.Allocate<byte>((int)bytesPerBlock);
        Span<byte> decompressedPixelData = decompressedPixelDataBuffer.GetSpan();
        Span<uint> redPixelData = rowBuffer.GetSpan()[..width];
        Span<uint> greenPixelData = rowBuffer.GetSpan().Slice(width, width);
        Span<uint> bluePixelData = rowBuffer.GetSpan().Slice(width * 2, width);
        Span<uint> alphaPixelData = rowBuffer.GetSpan().Slice(width * 3, width);

        using ExrBaseDecompressor decompressor = ExrDecompressorFactory.Create(
            this.Compression,
            this.memoryAllocator,
            width,
            (uint)bytesPerBlock,
            (uint)bytesPerRow,
            rowsPerBlock,
            this.Channels,
            this.PixelType,
            this.Options.SegmentIntegrityHandling);

        int decodedRows = 0;
        while (decodedRows < height)
        {
            ulong rowOffset = this.ReadUnsignedLong(stream);
            long nextRowOffsetPosition = stream.Position;

            this.ValidateChunkOffset(rowOffset, stream);
            stream.Position = (long)rowOffset;

            // Chunk coordinates are signed and absolute; pixel rows are relative to the data window.
            uint rowStartIndex = (uint)((long)this.ReadSignedInteger(stream) - this.HeaderAttributes.DataWindow.YMin);
            if (rowStartIndex >= height)
            {
                ExrThrowHelper.ThrowInvalidImageContentException("EXR chunk row index is outside the data window.");
            }

            uint compressedBytesCount = this.ReadUnsignedInteger(stream);
            uint rowsInBlock = Math.Min(rowsPerBlock, (uint)height - rowStartIndex);
            uint uncompressedBytesCount = (uint)(bytesPerRow * rowsInBlock);

            this.DecompressBlock(decompressor, stream, compressedBytesCount, uncompressedBytesCount, decompressedPixelData);

            int offset = 0;
            for (uint rowIndex = rowStartIndex; rowIndex < rowStartIndex + rowsPerBlock && rowIndex < height; rowIndex++)
            {
                Span<TPixel> pixelRow = pixels.DangerousGetRowSpan((int)rowIndex);
                for (int channelIdx = 0; channelIdx < this.Channels.Count; channelIdx++)
                {
                    ExrChannelInfo channel = this.Channels[channelIdx];
                    offset += ReadUnsignedIntChannelData(
                        channel,
                        decompressedPixelData[offset..],
                        redPixelData,
                        greenPixelData,
                        bluePixelData,
                        alphaPixelData,
                        width);
                }

                for (int x = 0; x < width; x++)
                {
                    Rgba128 pixelValue = new(redPixelData[x], greenPixelData[x], bluePixelData[x], hasAlpha ? alphaPixelData[x] : uint.MaxValue);

                    // Rgba128 normalizes the unsigned channel values before the destination applies its own numeric representation.
                    pixelRow[x] = TPixel.FromAssociatedScaledVector4(pixelValue.ToVector4());
                }

                decodedRows++;
            }

            stream.Position = nextRowOffsetPosition;

            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>
    /// Decompresses a block according to the configured image-data integrity policy.
    /// </summary>
    /// <param name="decompressor">The decompressor for the stored compression type.</param>
    /// <param name="stream">The encoded block stream.</param>
    /// <param name="compressedBytes">The declared compressed byte count.</param>
    /// <param name="uncompressedBytes">The expected byte count for the rows in this block.</param>
    /// <param name="buffer">The reusable decompressed pixel buffer.</param>
    private void DecompressBlock(ExrBaseDecompressor decompressor, BufferedReadStream stream, uint compressedBytes, uint uncompressedBytes, Span<byte> buffer)
    {
        try
        {
            // The packed data is not larger than the decoded data of a full block, and it ends in the stream. NONE stores each block without change.
            // See OpenEXRCore chunk.c, the checks of the chunk leader.
            if (compressedBytes > decompressor.BytesPerBlock ||
                !stream.IsReadRangeValid(stream.Position, compressedBytes) ||
                (this.Compression == ExrCompression.None && compressedBytes != uncompressedBytes))
            {
                ExrThrowHelper.ThrowInvalidImageContentException("EXR chunk byte count is not valid for the chunk or the stream.");
            }

            decompressor.Decompress(stream, compressedBytes, uncompressedBytes, buffer);
        }
        catch (Exception ex) when (this.Options.SegmentIntegrityHandling == SegmentIntegrityHandling.IgnoreImageData && ex is InvalidImageContentException or InvalidDataException)
        {
            // The offset table locates the next block independently of this damaged payload.
            // Discard the entire failed block so partial output or pooled bytes cannot become pixels.
            buffer[..(int)uncompressedBytes].Clear();
        }
    }

    /// <summary>
    /// Reads float image channel data.
    /// </summary>
    /// <param name="channel">The channel info.</param>
    /// <param name="decompressedPixelData">The decompressed pixel data.</param>
    /// <param name="redPixelData">The red channel pixel data.</param>
    /// <param name="greenPixelData">The green channel pixel data.</param>
    /// <param name="bluePixelData">The blue channel pixel data.</param>
    /// <param name="alphaPixelData">The alpha channel pixel data.</param>
    /// <param name="width">The width of a row in pixels.</param>
    /// <returns>The number of bytes of this channel in the row.</returns>
    private static int ReadFloatChannelData(
        ExrChannelInfo channel,
        Span<byte> decompressedPixelData,
        Span<float> redPixelData,
        Span<float> greenPixelData,
        Span<float> bluePixelData,
        Span<float> alphaPixelData,
        int width)
    {
        switch (channel.ChannelName)
        {
            case ExrConstants.ChannelNames.Red:
                return ReadChannelData(channel, decompressedPixelData, redPixelData, width);

            case ExrConstants.ChannelNames.Blue:
                return ReadChannelData(channel, decompressedPixelData, bluePixelData, width);

            case ExrConstants.ChannelNames.Green:
                return ReadChannelData(channel, decompressedPixelData, greenPixelData, width);

            case ExrConstants.ChannelNames.Alpha:
                return ReadChannelData(channel, decompressedPixelData, alphaPixelData, width);

            case ExrConstants.ChannelNames.Luminance:
                int bytesRead = ReadChannelData(channel, decompressedPixelData, redPixelData, width);
                redPixelData.CopyTo(bluePixelData);
                redPixelData.CopyTo(greenPixelData);

                return bytesRead;

            default:
                // A row holds the samples of every channel in the order of the channel list. Skip all the samples of this channel in the row.
                return width * (channel.PixelType is ExrPixelType.Float or ExrPixelType.UnsignedInt ? 4 : 2);
        }
    }

    /// <summary>
    /// Reads UINT image channel data.
    /// </summary>
    /// <param name="channel">The channel info.</param>
    /// <param name="decompressedPixelData">The decompressed pixel data.</param>
    /// <param name="redPixelData">The red channel pixel data.</param>
    /// <param name="greenPixelData">The green channel pixel data.</param>
    /// <param name="bluePixelData">The blue channel pixel data.</param>
    /// <param name="alphaPixelData">The alpha channel pixel data.</param>
    /// <param name="width">The width of a row in pixels.</param>
    /// <returns>The number of bytes of this channel in the row.</returns>
    private static int ReadUnsignedIntChannelData(
        ExrChannelInfo channel,
        Span<byte> decompressedPixelData,
        Span<uint> redPixelData,
        Span<uint> greenPixelData,
        Span<uint> bluePixelData,
        Span<uint> alphaPixelData,
        int width)
    {
        switch (channel.ChannelName)
        {
            case ExrConstants.ChannelNames.Red:
                return ReadChannelData(channel, decompressedPixelData, redPixelData, width);

            case ExrConstants.ChannelNames.Blue:
                return ReadChannelData(channel, decompressedPixelData, bluePixelData, width);

            case ExrConstants.ChannelNames.Green:
                return ReadChannelData(channel, decompressedPixelData, greenPixelData, width);

            case ExrConstants.ChannelNames.Alpha:
                return ReadChannelData(channel, decompressedPixelData, alphaPixelData, width);

            case ExrConstants.ChannelNames.Luminance:
                int bytesRead = ReadChannelData(channel, decompressedPixelData, redPixelData, width);
                redPixelData.CopyTo(bluePixelData);
                redPixelData.CopyTo(greenPixelData);
                return bytesRead;

            default:
                // A row holds the samples of every channel in the order of the channel list. Skip all the samples of this channel in the row.
                return width * (channel.PixelType is ExrPixelType.Float or ExrPixelType.UnsignedInt ? 4 : 2);
        }
    }

    /// <summary>
    /// Reads the channel data for pixel type HALF or FLOAT.
    /// </summary>
    /// <param name="channel">The channel info.</param>
    /// <param name="decompressedPixelData">The decompressed pixel data.</param>
    /// <param name="pixelData">The pixel data as float.</param>
    /// <param name="width">The width in pixel of a row.</param>
    /// <returns>The bytes read.</returns>
    private static int ReadChannelData(ExrChannelInfo channel, Span<byte> decompressedPixelData, Span<float> pixelData, int width) => channel.PixelType switch
    {
        ExrPixelType.Half => ReadPixelRowChannelHalfSingle(decompressedPixelData, pixelData, width),
        ExrPixelType.Float => ReadPixelRowChannelSingle(decompressedPixelData, pixelData, width),
        _ => 0,
    };

    /// <summary>
    /// Reads the channel data for pixel type UINT.
    /// </summary>
    /// <param name="channel">The channel info.</param>
    /// <param name="decompressedPixelData">The decompressed pixel data.</param>
    /// <param name="pixelData">The pixel data as uint.</param>
    /// <param name="width">The width in pixels.</param>
    /// <returns>The bytes read.</returns>
    private static int ReadChannelData(ExrChannelInfo channel, Span<byte> decompressedPixelData, Span<uint> pixelData, int width) => channel.PixelType switch
    {
        ExrPixelType.UnsignedInt => ReadPixelRowChannelUnsignedInt(decompressedPixelData, pixelData, width),
        _ => 0,
    };

    /// <summary>
    /// Reads a pixel row with the pixel data being 16 bit half values.
    /// </summary>
    /// <param name="decompressedPixelData">The decompressed pixel data.</param>
    /// <param name="channelData">The channel data as float.</param>
    /// <param name="width">The width of a row in pixels.</param>
    /// <returns>The bytes read.</returns>
    private static int ReadPixelRowChannelHalfSingle(Span<byte> decompressedPixelData, Span<float> channelData, int width)
    {
        int offset = 0;
        for (int x = 0; x < width; x++)
        {
            ushort shortValue = BinaryPrimitives.ReadUInt16LittleEndian(decompressedPixelData.Slice(offset, 2));
            channelData[x] = HalfTypeHelper.Unpack(shortValue);
            offset += 2;
        }

        return offset;
    }

    /// <summary>
    /// Reads a pixel row with 32 bit float pixel data.
    /// </summary>
    /// <param name="decompressedPixelData">The decompressed pixel data.</param>
    /// <param name="channelData">The pixel data as float.</param>
    /// <param name="width">The width in pixels of a row.</param>
    /// <returns>The bytes read.</returns>
    private static int ReadPixelRowChannelSingle(Span<byte> decompressedPixelData, Span<float> channelData, int width)
    {
        int offset = 0;
        for (int x = 0; x < width; x++)
        {
            int intValue = BinaryPrimitives.ReadInt32LittleEndian(decompressedPixelData.Slice(offset, 4));
            channelData[x] = Unsafe.As<int, float>(ref intValue);
            offset += 4;
        }

        return offset;
    }

    /// <summary>
    /// Reads a pixel row with the pixel typ UINT.
    /// </summary>
    /// <param name="decompressedPixelData">The decompressed pixel bytes.</param>
    /// <param name="channelData">The uint pixel data.</param>
    /// <param name="width">The width of a row in pixels.</param>
    /// <returns>The bytes read.</returns>
    private static int ReadPixelRowChannelUnsignedInt(Span<byte> decompressedPixelData, Span<uint> channelData, int width)
    {
        int offset = 0;
        for (int x = 0; x < width; x++)
        {
            channelData[x] = BinaryPrimitives.ReadUInt32LittleEndian(decompressedPixelData.Slice(offset, 4));
            offset += 4;
        }

        return offset;
    }

    /// <summary>
    /// Validates that all image channels have the same type and are among the supported pixel types.
    /// </summary>
    /// <returns>The pixel type.</returns>
    private ExrPixelType ValidateChannels()
    {
        if (this.Channels.Count == 0)
        {
            ExrThrowHelper.ThrowInvalidImageContentException("At least one channel of pixel data is expected!");
        }

        // Find pixel the type of any channel which is R, G, B or A.
        ExrPixelType? pixelType = null;
        for (int i = 0; i < this.Channels.Count; i++)
        {
            // OpenEXR defines the pixel types 0 (UINT), 1 (HALF) and 2 (FLOAT). The row size needs the type of each channel.
            if ((uint)this.Channels[i].PixelType > (uint)ExrPixelType.Float)
            {
                ExrThrowHelper.ThrowInvalidImageContentException("EXR channel has a pixel type that is not valid.");
            }

            if (this.Channels[i].ChannelName.Equals(ExrConstants.ChannelNames.Blue, StringComparison.Ordinal) ||
                this.Channels[i].ChannelName.Equals(ExrConstants.ChannelNames.Green, StringComparison.Ordinal) ||
                this.Channels[i].ChannelName.Equals(ExrConstants.ChannelNames.Red, StringComparison.Ordinal) ||
                this.Channels[i].ChannelName.Equals(ExrConstants.ChannelNames.Alpha, StringComparison.Ordinal) ||
                this.Channels[i].ChannelName.Equals(ExrConstants.ChannelNames.Luminance, StringComparison.Ordinal))
            {
                if (!pixelType.HasValue)
                {
                    pixelType = this.Channels[i].PixelType;
                }
                else
                {
                    if (pixelType != this.Channels[i].PixelType)
                    {
                        ExrThrowHelper.ThrowNotSupported("Pixel channel data is expected to be the same for all channels.");
                    }
                }
            }
        }

        if (!pixelType.HasValue)
        {
            ExrThrowHelper.ThrowNotSupported("Pixel channel data is unknown! Only R, G, B, A and Y are supported.");
        }

        return pixelType.Value;
    }

    /// <summary>
    /// Determines the type image from the channel information.
    /// </summary>
    /// <returns>The image data type.</returns>
    private ExrImageDataType DetermineImageDataType()
    {
        bool hasRedChannel = false;
        bool hasGreenChannel = false;
        bool hasBlueChannel = false;
        bool hasAlphaChannel = false;
        bool hasLuminance = false;
        foreach (ExrChannelInfo channelInfo in this.Channels)
        {
            if (channelInfo.ChannelName.Equals("A", StringComparison.Ordinal))
            {
                hasAlphaChannel = true;
            }

            if (channelInfo.ChannelName.Equals("R", StringComparison.Ordinal))
            {
                hasRedChannel = true;
            }

            if (channelInfo.ChannelName.Equals("G", StringComparison.Ordinal))
            {
                hasGreenChannel = true;
            }

            if (channelInfo.ChannelName.Equals("B", StringComparison.Ordinal))
            {
                hasBlueChannel = true;
            }

            if (channelInfo.ChannelName.Equals("Y", StringComparison.Ordinal))
            {
                hasLuminance = true;
            }
        }

        if (hasRedChannel && hasGreenChannel && hasBlueChannel && hasAlphaChannel)
        {
            return ExrImageDataType.Rgba;
        }

        if (hasRedChannel && hasGreenChannel && hasBlueChannel)
        {
            return ExrImageDataType.Rgb;
        }

        if (hasLuminance && this.Channels.Count == 1)
        {
            return ExrImageDataType.Gray;
        }

        return ExrImageDataType.Unknown;
    }

    /// <summary>
    /// Reads the exr image header.
    /// <see href="https://openexr.com/en/latest/OpenEXRFileLayout.html#header-attributes-all-files/"/>
    /// </summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The image header attributes.</returns>
    private ExrHeaderAttributes ReadExrHeader(BufferedReadStream stream)
    {
        // Skip over the magick bytes, we already know its an EXR image.
        stream.Skip(4);

        // The low byte of the version field holds the file version. The other bytes hold the feature flags. A field that ends early is not valid.
        uint versionAndFlags = this.ReadUnsignedInteger(stream);
        if ((versionAndFlags & VersionMask) != 2)
        {
            ExrThrowHelper.ThrowNotSupportedVersion();
        }

        if ((versionAndFlags & TiledFlag) != 0)
        {
            ExrThrowHelper.ThrowNotSupported("Decoding tiled exr images is not supported yet!");
        }

        this.HeaderAttributes = this.ParseHeaderAttributes(stream);

        ExrBox2i dataWindow = this.HeaderAttributes.DataWindow;
        if (dataWindow.XMax < dataWindow.XMin || dataWindow.YMax < dataWindow.YMin)
        {
            ExrThrowHelper.ThrowInvalidImageContentException("EXR DataWindow max values must be greater than or equal to min values.");
        }

        long width = (long)dataWindow.XMax - dataWindow.XMin + 1;
        long height = (long)dataWindow.YMax - dataWindow.YMin + 1;

        // Decoding stages each row as four color planes, so the width must be bounded
        // before later width * 4 buffer sizing can overflow.
        if (width > int.MaxValue / 4 || height > int.MaxValue)
        {
            ExrThrowHelper.ThrowInvalidImageContentException("EXR DataWindow dimensions exceed the maximum allowed size.");
        }

        this.Width = (int)width;
        this.Height = (int)height;
        this.Channels = this.HeaderAttributes.Channels;
        this.Compression = this.HeaderAttributes.Compression;
        uint rowsPerBlock = ExrUtils.RowsPerBlock(this.Compression);
        long chunkCount = (this.Height + rowsPerBlock - 1) / rowsPerBlock;
        long offsetTableByteCount = chunkCount * sizeof(ulong);

        // The scanline offset table sits between the header and pixel chunks; proving it
        // fits in the stream keeps all later chunk offsets on the pixel-data side.
        if (stream.Position > stream.Length || offsetTableByteCount > stream.Length - stream.Position)
        {
            ExrThrowHelper.ThrowInvalidImageContentException("EXR chunk offset table is outside the bounds of the stream.");
        }

        this.MinimumChunkOffset = stream.Position + offsetTableByteCount;
        this.PixelType = this.ValidateChannels();
        this.ImageDataType = this.DetermineImageDataType();

        this.metadata = new ImageMetadata();

        this.exrMetadata = this.metadata.GetExrMetadata();
        this.exrMetadata.PixelType = this.PixelType;
        this.exrMetadata.ImageDataType = this.ImageDataType;
        this.exrMetadata.Compression = this.Compression;

        return this.HeaderAttributes;
    }

    /// <summary>
    /// Parses the image header attributes.
    /// </summary>
    /// <param name="stream">The stream to read from.</param>
    /// <returns>The image header attributes.</returns>
    private ExrHeaderAttributes ParseHeaderAttributes(BufferedReadStream stream)
    {
        ExrAttribute attribute = this.ReadAttribute(stream);

        IList<ExrChannelInfo> channels = null;
        ExrBox2i? dataWindow = null;
        ExrCompression? compression = null;
        ExrBox2i? displayWindow = null;
        ExrLineOrder? lineOrder = null;
        float? aspectRatio = null;
        float? screenWindowCenterX = null;
        float? screenWindowCenterY = null;
        float? screenWindowWidth = null;
        uint? tileXSize = null;
        uint? tileYSize = null;
        int? chunkCount = null;
        while (!attribute.Equals(ExrAttribute.EmptyAttribute))
        {
            switch (attribute.Name)
            {
                case ExrConstants.AttributeNames.Channels:
                    channels = this.ReadChannelList(stream, attribute.Length);
                    break;
                case ExrConstants.AttributeNames.Compression:
                {
                    // A value outside the defined compression methods is not valid. A missing byte is not valid too.
                    int value = stream.ReadByte();
                    if ((uint)value >= CompressionMethodCount)
                    {
                        ExrThrowHelper.ThrowInvalidImageContentException("EXR compression attribute has a value that is not valid.");
                    }

                    compression = (ExrCompression)value;
                    break;
                }

                case ExrConstants.AttributeNames.DataWindow:
                    dataWindow = this.ReadBoxInteger(stream);
                    break;
                case ExrConstants.AttributeNames.DisplayWindow:
                    displayWindow = this.ReadBoxInteger(stream);
                    break;
                case ExrConstants.AttributeNames.LineOrder:
                    lineOrder = (ExrLineOrder)stream.ReadByte();
                    break;
                case ExrConstants.AttributeNames.PixelAspectRatio:
                    aspectRatio = this.ReadSingle(stream);
                    break;
                case ExrConstants.AttributeNames.ScreenWindowCenter:
                    screenWindowCenterX = this.ReadSingle(stream);
                    screenWindowCenterY = this.ReadSingle(stream);
                    break;
                case ExrConstants.AttributeNames.ScreenWindowWidth:
                    screenWindowWidth = this.ReadSingle(stream);
                    break;
                case ExrConstants.AttributeNames.Tiles:
                    tileXSize = this.ReadUnsignedInteger(stream);
                    tileYSize = this.ReadUnsignedInteger(stream);
                    break;
                case ExrConstants.AttributeNames.ChunkCount:
                    chunkCount = this.ReadSignedInteger(stream);
                    break;
                default:
                    // Skip unknown attribute bytes.
                    stream.Skip(attribute.Length);
                    break;
            }

            attribute = this.ReadAttribute(stream);
        }

        if (!displayWindow.HasValue)
        {
            ExrThrowHelper.ThrowInvalidImageContentException("Invalid exr image header, the displayWindow attribute is missing!");
        }

        if (!dataWindow.HasValue)
        {
            ExrThrowHelper.ThrowInvalidImageContentException("Invalid exr image header, the dataWindow attribute is missing!");
        }

        if (channels is null)
        {
            ExrThrowHelper.ThrowInvalidImageContentException("Invalid exr image header, the channels attribute is missing!");
        }

        if (!compression.HasValue)
        {
            ExrThrowHelper.ThrowInvalidImageContentException("Invalid exr image header, the compression attribute is missing!");
        }

        if (!lineOrder.HasValue)
        {
            ExrThrowHelper.ThrowInvalidImageContentException("Invalid exr image header, the lineOrder attribute is missing!");
        }

        if (!aspectRatio.HasValue)
        {
            ExrThrowHelper.ThrowInvalidImageContentException("Invalid exr image header, the aspectRatio attribute is missing!");
        }

        if (!screenWindowWidth.HasValue)
        {
            ExrThrowHelper.ThrowInvalidImageContentException("Invalid exr image header, the screenWindowWidth attribute is missing!");
        }

        if (!screenWindowCenterX.HasValue || !screenWindowCenterY.HasValue)
        {
            ExrThrowHelper.ThrowInvalidImageContentException("Invalid exr image header, the screenWindowCenter attribute is missing!");
        }

        ExrHeaderAttributes header = new(
            channels,
            compression.Value,
            dataWindow.Value,
            displayWindow.Value,
            lineOrder.Value,
            aspectRatio.Value,
            screenWindowWidth.Value,
            new PointF(screenWindowCenterX.Value, screenWindowCenterY.Value),
            tileXSize,
            tileYSize,
            chunkCount);
        return header;
    }

    /// <summary>
    /// Reads a attrbute from the stream, which consist of a name, a type and a size in bytes.
    /// </summary>
    /// <param name="stream">The stream to read from.</param>
    /// <returns>A attribute.</returns>
    private ExrAttribute ReadAttribute(BufferedReadStream stream)
    {
        string attributeName = ReadString(stream);
        if (attributeName.Equals(string.Empty, StringComparison.Ordinal))
        {
            return ExrAttribute.EmptyAttribute;
        }

        string attributeType = ReadString(stream);
        int attributeSize = this.ReadSignedInteger(stream);

        return new ExrAttribute(attributeName, attributeType, attributeSize);
    }

    /// <summary>
    /// Reads a box attribute, which is a xMin, xMax and yMin, yMax value.
    /// </summary>
    /// <param name="stream">The stream to reaad from.</param>
    /// <returns>A box struct.</returns>
    private ExrBox2i ReadBoxInteger(BufferedReadStream stream)
    {
        int xMin = this.ReadSignedInteger(stream);
        int yMin = this.ReadSignedInteger(stream);
        int xMax = this.ReadSignedInteger(stream);
        int yMax = this.ReadSignedInteger(stream);

        return new ExrBox2i(xMin, yMin, xMax, yMax);
    }

    /// <summary>
    /// Reads the channel list from the stream.
    /// </summary>
    /// <param name="stream">The stream to read from.</param>
    /// <param name="attributeSize">The size in bytes of the channel list attribute.</param>
    /// <returns>The channel list.</returns>
    private List<ExrChannelInfo> ReadChannelList(BufferedReadStream stream, int attributeSize)
    {
        List<ExrChannelInfo> channels = [];
        while (attributeSize > 1)
        {
            ExrChannelInfo channelInfo = this.ReadChannelInfo(stream, out int bytesRead);
            channels.Add(channelInfo);
            attributeSize -= bytesRead;
        }

        // Last byte should be a null byte.
        if (stream.ReadByte() == -1)
        {
            ExrThrowHelper.ThrowInvalidImageContentException("Could not read enough data to read the exr channel list!");
        }

        return channels;
    }

    /// <summary>
    /// Reads the channel information from the stream.
    /// </summary>
    /// <param name="stream">The stream to read from.</param>
    /// <param name="bytesRead">The bytes read.</param>
    /// <returns>Channel info.</returns>
    private ExrChannelInfo ReadChannelInfo(BufferedReadStream stream, out int bytesRead)
    {
        string channelName = ReadString(stream);
        bytesRead = channelName.Length + 1;

        ExrPixelType pixelType = (ExrPixelType)this.ReadSignedInteger(stream);
        bytesRead += 4;

        byte pLinear = (byte)stream.ReadByte();

        // Next 3 bytes are reserved bytes and not use.
        if (stream.Read(this.buffer, 0, 3) != 3)
        {
            ExrThrowHelper.ThrowInvalidImageContentException("Could not read enough data to read exr channel info!");
        }

        bytesRead += 4;

        int xSampling = this.ReadSignedInteger(stream);
        bytesRead += 4;

        int ySampling = this.ReadSignedInteger(stream);
        bytesRead += 4;

        return new ExrChannelInfo(channelName, pixelType, pLinear, xSampling, ySampling);
    }

    /// <summary>
    /// Reads a the string from the stream.
    /// </summary>
    /// <param name="stream">The stream to read from.</param>
    /// <returns>A string.</returns>
    private static string ReadString(BufferedReadStream stream)
    {
        StringBuilder str = new();
        int character = stream.ReadByte();
        if (character == 0)
        {
            // End of file header reached.
            return string.Empty;
        }

        while (character != 0)
        {
            if (character == -1)
            {
                ExrThrowHelper.ThrowInvalidImageHeader();
            }

            str.Append((char)character);
            character = stream.ReadByte();
        }

        return str.ToString();
    }

    /// <summary>
    /// Determines whether the compression is supported.
    /// </summary>
    /// <returns> True if the compression is supported; otherwise, false>. </returns>
    private bool IsSupportedCompression() => this.Compression switch
    {
        ExrCompression.None or ExrCompression.Zip or ExrCompression.Zips or ExrCompression.RunLengthEncoded or ExrCompression.B44 or ExrCompression.Pxr24 => true,
        _ => false,
    };

    /// <summary>
    /// Validates a scanline chunk offset read from the EXR offset table.
    /// </summary>
    /// <param name="chunkOffset">The chunk offset to validate.</param>
    /// <param name="stream">The stream containing the image data.</param>
    private void ValidateChunkOffset(ulong chunkOffset, BufferedReadStream stream)
    {
        if (chunkOffset < (ulong)this.MinimumChunkOffset || chunkOffset >= (ulong)stream.Length)
        {
            ExrThrowHelper.ThrowInvalidImageContentException("EXR chunk offset is outside the bounds of the stream.");
        }
    }

    /// <summary>
    /// Determines whether this image  has alpha channel.
    /// </summary>
    /// <returns> True if this image has a alpha channel; otherwise, false. </returns>
    private bool HasAlpha()
    {
        foreach (ExrChannelInfo channelInfo in this.Channels)
        {
            if (channelInfo.ChannelName.Equals("A", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Reads a unsigned long value from the stream.
    /// </summary>
    /// <param name="stream">The stream to read the data from.</param>
    /// <returns>The unsigned long value.</returns>
    private ulong ReadUnsignedLong(BufferedReadStream stream)
    {
        int bytesRead = stream.Read(this.buffer, 0, 8);
        if (bytesRead != 8)
        {
            ExrThrowHelper.ThrowInvalidImageContentException("Not enough data to read a unsigned long from the stream!");
        }

        return BinaryPrimitives.ReadUInt64LittleEndian(this.buffer);
    }

    /// <summary>
    /// Reads a unsigned integer value from the stream.
    /// </summary>
    /// <param name="stream">The stream to read the data from.</param>
    /// <returns>The integer value.</returns>
    private uint ReadUnsignedInteger(BufferedReadStream stream)
    {
        int bytesRead = stream.Read(this.buffer, 0, 4);
        if (bytesRead != 4)
        {
            ExrThrowHelper.ThrowInvalidImageContentException("Not enough data to read a unsigned int from the stream!");
        }

        return BinaryPrimitives.ReadUInt32LittleEndian(this.buffer);
    }

    /// <summary>
    /// Reads a signed integer value from the stream.
    /// </summary>
    /// <param name="stream">The stream to read the data from.</param>
    /// <returns>The integer value.</returns>
    private int ReadSignedInteger(BufferedReadStream stream)
    {
        int bytesRead = stream.Read(this.buffer, 0, 4);
        if (bytesRead != 4)
        {
            ExrThrowHelper.ThrowInvalidImageContentException("Not enough data to read a signed int from the stream!");
        }

        return BinaryPrimitives.ReadInt32LittleEndian(this.buffer);
    }

    /// <summary>
    /// Reads a float value from the stream.
    /// </summary>
    /// <param name="stream">The stream to read the data from.</param>
    /// <returns>The float value.</returns>
    private float ReadSingle(BufferedReadStream stream)
    {
        int bytesRead = stream.Read(this.buffer, 0, 4);
        if (bytesRead != 4)
        {
            ExrThrowHelper.ThrowInvalidImageContentException("Not enough data to read a float value from the stream!");
        }

        // OpenEXR stores attribute values in little-endian order, including IEEE 754 float bits.
        int intValue = BinaryPrimitives.ReadInt32LittleEndian(this.buffer);

        return Unsafe.As<int, float>(ref intValue);
    }
}
