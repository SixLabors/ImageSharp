// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.IO;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Tga;

/// <summary>
/// Performs the tga decoding operation.
/// </summary>
internal sealed class TgaDecoderCore : ImageDecoderCore
{
    /// <summary>
    /// General configuration options.
    /// </summary>
    private readonly Configuration configuration;

    /// <summary>
    /// The metadata.
    /// </summary>
    private ImageMetadata? metadata;

    /// <summary>
    /// The tga specific metadata.
    /// </summary>
    private TgaMetadata? tgaMetadata;

    /// <summary>
    /// The file header containing general information about the image.
    /// </summary>
    private TgaFileHeader fileHeader;

    /// <summary>
    /// Used for allocating memory during processing operations.
    /// </summary>
    private readonly MemoryAllocator memoryAllocator;

    /// <summary>
    /// Indicates whether there is a alpha channel present.
    /// </summary>
    private bool hasAlpha;

    /// <summary>
    /// Initializes a new instance of the <see cref="TgaDecoderCore"/> class.
    /// </summary>
    /// <param name="options">The options.</param>
    public TgaDecoderCore(DecoderOptions options)
        : base(options)
    {
        this.configuration = options.Configuration;
        this.memoryAllocator = this.configuration.MemoryAllocator;
    }

    /// <inheritdoc />
    protected override Image<TPixel> Decode<TPixel>(BufferedReadStream stream, CancellationToken cancellationToken)
    {
        Image<TPixel>? image = null;
        try
        {
            TgaImageOrigin origin = this.ReadFileHeader(stream);
            stream.Skip(this.fileHeader.IdLength);

            // Parse the color map, if present.
            if (this.fileHeader.ColorMapType is not 0 and not 1)
            {
                TgaThrowHelper.ThrowNotSupportedException($"Unknown tga colormap type {this.fileHeader.ColorMapType} found");
            }

            if (this.fileHeader.Width == 0 || this.fileHeader.Height == 0)
            {
                TgaThrowHelper.ThrowInvalidImageContentException("Width and height must be greater than 0.");
            }

            image = new(this.configuration, this.fileHeader.Width, this.fileHeader.Height, this.metadata);
            Buffer2D<TPixel> pixels = image.GetRootFramePixelBuffer();

            // A color mapped image type stores color map indices. An 8-bit image of another type that has a color map also stores indices, so the decode keeps
            // the colors of the color map. Other pixel depths store their colors directly and do not use the color map. See TGA 2.0, field 2, page 6.
            bool usesColorMap = (this.fileHeader.ImageType is TgaImageType.ColorMapped or TgaImageType.RleColorMapped)
                || (this.fileHeader.PixelDepth == 8 && this.fileHeader.ColorMapType == 1);

            if (usesColorMap)
            {
                if (this.fileHeader.CMapLength <= 0)
                {
                    TgaThrowHelper.ThrowInvalidImageContentException("Missing tga color map length");
                }

                if (this.fileHeader.CMapDepth <= 0)
                {
                    TgaThrowHelper.ThrowInvalidImageContentException("Missing tga color map depth");
                }

                int colorMapPixelSizeInBytes = this.fileHeader.CMapDepth / 8;
                int colorMapSizeInBytes = this.fileHeader.CMapLength * colorMapPixelSizeInBytes;
                using (IMemoryOwner<byte> palette = this.memoryAllocator.Allocate<byte>(colorMapSizeInBytes, AllocationOptions.Clean))
                {
                    Span<byte> paletteSpan = palette.GetSpan();
                    int bytesRead = stream.Read(paletteSpan, this.fileHeader.CMapStart, colorMapSizeInBytes);
                    if (bytesRead != colorMapSizeInBytes)
                    {
                        TgaThrowHelper.ThrowInvalidImageContentException("Not enough data to read the color map");
                    }

                    if (this.fileHeader.ImageType.IsRunLengthEncoded())
                    {
                        this.ReadPalettedRle(
                            stream,
                            this.fileHeader.Width,
                            this.fileHeader.Height,
                            pixels,
                            paletteSpan,
                            colorMapPixelSizeInBytes,
                            origin);
                    }
                    else
                    {
                        this.ReadPaletted(
                            stream,
                            this.fileHeader.Width,
                            this.fileHeader.Height,
                            pixels,
                            paletteSpan,
                            colorMapPixelSizeInBytes,
                            origin);
                    }
                }

                return image;
            }

            // Even if the image type indicates it is not a paletted image, it can still contain a palette. Skip those bytes.
            if (this.fileHeader.CMapLength > 0)
            {
                // TGA stores each color map entry in whole bytes, so a 15-bit entry uses two bytes.
                int colorMapPixelSizeInBytes = (this.fileHeader.CMapDepth + 7) / 8;
                stream.Skip(this.fileHeader.CMapLength * colorMapPixelSizeInBytes);
            }

            switch (this.fileHeader.PixelDepth)
            {
                case 8:
                    if (this.fileHeader.ImageType.IsRunLengthEncoded())
                    {
                        this.ReadRle(stream, this.fileHeader.Width, this.fileHeader.Height, pixels, 1, origin);
                    }
                    else
                    {
                        this.ReadMonoChrome(stream, this.fileHeader.Width, this.fileHeader.Height, pixels, origin);
                    }

                    break;

                case 15:
                case 16:
                    if (this.fileHeader.ImageType.IsRunLengthEncoded())
                    {
                        this.ReadRle(stream, this.fileHeader.Width, this.fileHeader.Height, pixels, 2, origin);
                    }
                    else
                    {
                        this.ReadBgra16(stream, this.fileHeader.Width, this.fileHeader.Height, pixels, origin);
                    }

                    break;

                case 24:
                    if (this.fileHeader.ImageType.IsRunLengthEncoded())
                    {
                        this.ReadRle(stream, this.fileHeader.Width, this.fileHeader.Height, pixels, 3, origin);
                    }
                    else
                    {
                        this.ReadBgr24(stream, this.fileHeader.Width, this.fileHeader.Height, pixels, origin);
                    }

                    break;

                case 32:
                    if (this.fileHeader.ImageType.IsRunLengthEncoded())
                    {
                        this.ReadRle(stream, this.fileHeader.Width, this.fileHeader.Height, pixels, 4, origin);
                    }
                    else
                    {
                        this.ReadBgra32(stream, this.fileHeader.Width, this.fileHeader.Height, pixels, origin);
                    }

                    break;

                default:
                    TgaThrowHelper.ThrowNotSupportedException("ImageSharp does not support this kind of tga files.");
                    break;
            }

            return image;
        }
        catch (IndexOutOfRangeException e)
        {
            image?.Dispose();
            throw new ImageFormatException("TGA image does not have a valid format.", e);
        }
        catch
        {
            // The caller does not get the image when the decode throws, so the image must not keep its pixel buffer.
            image?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Reads a uncompressed TGA image with a palette.
    /// </summary>
    /// <typeparam name="TPixel">The pixel type.</typeparam>
    /// <param name="stream">The <see cref="BufferedReadStream"/> containing image data.</param>
    /// <param name="width">The width of the image.</param>
    /// <param name="height">The height of the image.</param>
    /// <param name="pixels">The <see cref="Buffer2D{TPixel}"/> to assign the palette to.</param>
    /// <param name="palette">The color palette.</param>
    /// <param name="colorMapPixelSizeInBytes">Color map size of one entry in bytes.</param>
    /// <param name="origin">The image origin.</param>
    private void ReadPaletted<TPixel>(BufferedReadStream stream, int width, int height, Buffer2D<TPixel> pixels, Span<byte> palette, int colorMapPixelSizeInBytes, TgaImageOrigin origin)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        bool invertX = InvertX(origin);

        for (int y = 0; y < height; y++)
        {
            int newY = InvertY(y, height, origin);
            Span<TPixel> pixelRow = pixels.DangerousGetRowSpan(newY);

            switch (colorMapPixelSizeInBytes)
            {
                case 2:
                    if (invertX)
                    {
                        for (int x = width - 1; x >= 0; x--)
                        {
                            this.ReadPalettedBgra16Pixel(stream, palette, colorMapPixelSizeInBytes, x, pixelRow);
                        }
                    }
                    else
                    {
                        for (int x = 0; x < width; x++)
                        {
                            this.ReadPalettedBgra16Pixel(stream, palette, colorMapPixelSizeInBytes, x, pixelRow);
                        }
                    }

                    break;

                case 3:
                    if (invertX)
                    {
                        for (int x = width - 1; x >= 0; x--)
                        {
                            ReadPalettedBgr24Pixel(stream, palette, colorMapPixelSizeInBytes, x, pixelRow);
                        }
                    }
                    else
                    {
                        for (int x = 0; x < width; x++)
                        {
                            ReadPalettedBgr24Pixel(stream, palette, colorMapPixelSizeInBytes, x, pixelRow);
                        }
                    }

                    break;

                case 4:
                    if (invertX)
                    {
                        for (int x = width - 1; x >= 0; x--)
                        {
                            ReadPalettedBgra32Pixel(stream, palette, colorMapPixelSizeInBytes, x, pixelRow);
                        }
                    }
                    else
                    {
                        for (int x = 0; x < width; x++)
                        {
                            ReadPalettedBgra32Pixel(stream, palette, colorMapPixelSizeInBytes, x, pixelRow);
                        }
                    }

                    break;
            }
        }
    }

    /// <summary>
    /// Reads a run length encoded TGA image with a palette.
    /// </summary>
    /// <typeparam name="TPixel">The pixel type.</typeparam>
    /// <param name="stream">The <see cref="BufferedReadStream"/> containing image data.</param>
    /// <param name="width">The width of the image.</param>
    /// <param name="height">The height of the image.</param>
    /// <param name="pixels">The <see cref="Buffer2D{TPixel}"/> to assign the palette to.</param>
    /// <param name="palette">The color palette.</param>
    /// <param name="colorMapPixelSizeInBytes">Color map size of one entry in bytes.</param>
    /// <param name="origin">The image origin.</param>
    private void ReadPalettedRle<TPixel>(BufferedReadStream stream, int width, int height, Buffer2D<TPixel> pixels, Span<byte> palette, int colorMapPixelSizeInBytes, TgaImageOrigin origin)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // The decode holds one row of indices at a time. Thus the buffer size does not depend on the image height.
        using IMemoryOwner<byte> buffer = this.memoryAllocator.Allocate<byte>(width);
        TPixel color = default;
        Span<byte> bufferSpan = buffer.GetSpan();

        // The state of the current RLE packet. A packet can continue in the next row. The run pixel holds the one stored index of a run-length packet.
        Span<byte> runPixel = stackalloc byte[1];
        int packetPixels = 0;
        bool isRunPacket = false;

        for (int y = 0; y < height; y++)
        {
            ReadRleRow(stream, bufferSpan, runPixel, ref packetPixels, ref isRunPacket);

            int newY = InvertY(y, height, origin);
            Span<TPixel> pixelRow = pixels.DangerousGetRowSpan(newY);
            for (int x = 0; x < width; x++)
            {
                switch (colorMapPixelSizeInBytes)
                {
                    case 1:
                        color = TPixel.FromL8(Unsafe.As<byte, L8>(ref palette[bufferSpan[x] * colorMapPixelSizeInBytes]));
                        break;
                    case 2:
                        color = this.ReadPalettedBgra16Pixel<TPixel>(palette, bufferSpan[x], colorMapPixelSizeInBytes);
                        break;
                    case 3:
                        color = TPixel.FromBgr24(Unsafe.As<byte, Bgr24>(ref palette[bufferSpan[x] * colorMapPixelSizeInBytes]));
                        break;
                    case 4:
                        color = TPixel.FromBgra32(Unsafe.As<byte, Bgra32>(ref palette[bufferSpan[x] * colorMapPixelSizeInBytes]));
                        break;
                }

                int newX = InvertX(x, width, origin);
                pixelRow[newX] = color;
            }
        }

        // A packet must not write past the last pixel of the image.
        if (packetPixels > 0)
        {
            TgaThrowHelper.ThrowInvalidImageContentException("Run length packet exceeds the image size");
        }
    }

    /// <summary>
    /// Reads a uncompressed monochrome TGA image.
    /// </summary>
    /// <typeparam name="TPixel">The pixel type.</typeparam>
    /// <param name="stream">The <see cref="BufferedReadStream"/> containing image data.</param>
    /// <param name="width">The width of the image.</param>
    /// <param name="height">The height of the image.</param>
    /// <param name="pixels">The <see cref="Buffer2D{TPixel}"/> to assign the palette to.</param>
    /// <param name="origin">the image origin.</param>
    private void ReadMonoChrome<TPixel>(BufferedReadStream stream, int width, int height, Buffer2D<TPixel> pixels, TgaImageOrigin origin)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (InvertX(origin))
        {
            for (int y = 0; y < height; y++)
            {
                int newY = InvertY(y, height, origin);
                Span<TPixel> pixelSpan = pixels.DangerousGetRowSpan(newY);
                for (int x = width - 1; x >= 0; x--)
                {
                    ReadL8Pixel(stream, x, pixelSpan);
                }
            }

            return;
        }

        using IMemoryOwner<byte> row = this.memoryAllocator.AllocatePaddedPixelRowBuffer(width, 1, 0);
        Span<byte> rowSpan = row.GetSpan();
        if (InvertY(origin))
        {
            for (int y = height - 1; y >= 0; y--)
            {
                this.ReadL8Row(stream, width, pixels, rowSpan, y);
            }
        }
        else
        {
            for (int y = 0; y < height; y++)
            {
                this.ReadL8Row(stream, width, pixels, rowSpan, y);
            }
        }
    }

    /// <summary>
    /// Reads a uncompressed TGA image where each pixels has 16 bit.
    /// </summary>
    /// <typeparam name="TPixel">The pixel type.</typeparam>
    /// <param name="stream">The <see cref="BufferedReadStream"/> containing image data.</param>
    /// <param name="width">The width of the image.</param>
    /// <param name="height">The height of the image.</param>
    /// <param name="pixels">The <see cref="Buffer2D{TPixel}"/> to assign the palette to.</param>
    /// <param name="origin">The image origin.</param>
    private void ReadBgra16<TPixel>(BufferedReadStream stream, int width, int height, Buffer2D<TPixel> pixels, TgaImageOrigin origin)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        bool invertX = InvertX(origin);
        using IMemoryOwner<byte> row = this.memoryAllocator.AllocatePaddedPixelRowBuffer(width, 2, 0);
        Span<byte> rowSpan = row.GetSpan();
        Span<byte> scratchBuffer = stackalloc byte[2];

        for (int y = 0; y < height; y++)
        {
            int newY = InvertY(y, height, origin);
            Span<TPixel> pixelSpan = pixels.DangerousGetRowSpan(newY);

            if (invertX)
            {
                for (int x = width - 1; x >= 0; x--)
                {
                    int bytesRead = stream.Read(scratchBuffer);
                    if (bytesRead != 2)
                    {
                        TgaThrowHelper.ThrowInvalidImageContentException("Not enough data to read a pixel row");
                    }

                    if (this.fileHeader.ImageType == TgaImageType.BlackAndWhite)
                    {
                        // Without alpha bits, the second byte is not alpha, so each pixel is opaque. The alpha of La16 is the second byte.
                        if (!this.hasAlpha)
                        {
                            scratchBuffer[1] = byte.MaxValue;
                        }

                        pixelSpan[x] = TPixel.FromLa16(Unsafe.As<byte, La16>(ref MemoryMarshal.GetReference(scratchBuffer)));
                    }
                    else
                    {
                        if (!this.hasAlpha)
                        {
                            scratchBuffer[1] |= 1 << 7;
                        }

                        pixelSpan[x] = TPixel.FromBgra5551(Unsafe.As<byte, Bgra5551>(ref MemoryMarshal.GetReference(scratchBuffer)));
                    }
                }
            }
            else
            {
                int bytesRead = stream.Read(rowSpan);
                if (bytesRead != rowSpan.Length)
                {
                    TgaThrowHelper.ThrowInvalidImageContentException("Not enough data to read a pixel row");
                }

                if (this.fileHeader.ImageType == TgaImageType.BlackAndWhite)
                {
                    // Without alpha bits, the second byte of each pixel is not alpha, so each pixel is opaque. The alpha of La16 is the second byte.
                    if (!this.hasAlpha)
                    {
                        for (int x = 1; x < rowSpan.Length; x += 2)
                        {
                            rowSpan[x] = byte.MaxValue;
                        }
                    }

                    PixelOperations<TPixel>.Instance.FromLa16Bytes(this.configuration, rowSpan, pixelSpan, width);
                }
                else
                {
                    if (!this.hasAlpha)
                    {
                        // We need to set the alpha component value to fully opaque.
                        for (int x = 1; x < rowSpan.Length; x += 2)
                        {
                            rowSpan[x] |= 1 << 7;
                        }
                    }

                    PixelOperations<TPixel>.Instance.FromBgra5551Bytes(this.configuration, rowSpan, pixelSpan, width);
                }
            }
        }
    }

    /// <summary>
    /// Reads a uncompressed TGA image where each pixels has 24 bit.
    /// </summary>
    /// <typeparam name="TPixel">The pixel type.</typeparam>
    /// <param name="stream">The <see cref="BufferedReadStream"/> containing image data.</param>
    /// <param name="width">The width of the image.</param>
    /// <param name="height">The height of the image.</param>
    /// <param name="pixels">The <see cref="Buffer2D{TPixel}"/> to assign the palette to.</param>
    /// <param name="origin">The image origin.</param>
    private void ReadBgr24<TPixel>(BufferedReadStream stream, int width, int height, Buffer2D<TPixel> pixels, TgaImageOrigin origin)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (InvertX(origin))
        {
            Span<byte> scratchBuffer = stackalloc byte[4];
            for (int y = 0; y < height; y++)
            {
                int newY = InvertY(y, height, origin);
                Span<TPixel> pixelSpan = pixels.DangerousGetRowSpan(newY);
                for (int x = width - 1; x >= 0; x--)
                {
                    ReadBgr24Pixel(stream, x, pixelSpan, scratchBuffer);
                }
            }

            return;
        }

        using IMemoryOwner<byte> row = this.memoryAllocator.AllocatePaddedPixelRowBuffer(width, 3, 0);
        Span<byte> rowSpan = row.GetSpan();

        if (InvertY(origin))
        {
            for (int y = height - 1; y >= 0; y--)
            {
                this.ReadBgr24Row(stream, width, pixels, rowSpan, y);
            }
        }
        else
        {
            for (int y = 0; y < height; y++)
            {
                this.ReadBgr24Row(stream, width, pixels, rowSpan, y);
            }
        }
    }

    /// <summary>
    /// Reads a uncompressed TGA image where each pixels has 32 bit.
    /// </summary>
    /// <typeparam name="TPixel">The pixel type.</typeparam>
    /// <param name="stream">The <see cref="BufferedReadStream"/> containing image data.</param>
    /// <param name="width">The width of the image.</param>
    /// <param name="height">The height of the image.</param>
    /// <param name="pixels">The <see cref="Buffer2D{TPixel}"/> to assign the palette to.</param>
    /// <param name="origin">The image origin.</param>
    private void ReadBgra32<TPixel>(BufferedReadStream stream, int width, int height, Buffer2D<TPixel> pixels, TgaImageOrigin origin)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        bool invertX = InvertX(origin);

        Guard.NotNull(this.tgaMetadata);

        if (this.tgaMetadata.AlphaChannelBits == 8 && !invertX)
        {
            using IMemoryOwner<byte> row = this.memoryAllocator.AllocatePaddedPixelRowBuffer(width, 4, 0);
            Span<byte> rowSpan = row.GetSpan();

            if (InvertY(origin))
            {
                for (int y = height - 1; y >= 0; y--)
                {
                    this.ReadBgra32Row(stream, width, pixels, rowSpan, y);
                }
            }
            else
            {
                for (int y = 0; y < height; y++)
                {
                    this.ReadBgra32Row(stream, width, pixels, rowSpan, y);
                }
            }

            return;
        }

        Span<byte> scratchBuffer = stackalloc byte[4];

        for (int y = 0; y < height; y++)
        {
            int newY = InvertY(y, height, origin);
            Span<TPixel> pixelRow = pixels.DangerousGetRowSpan(newY);
            if (invertX)
            {
                for (int x = width - 1; x >= 0; x--)
                {
                    this.ReadBgra32Pixel(stream, x, pixelRow, scratchBuffer);
                }
            }
            else
            {
                for (int x = 0; x < width; x++)
                {
                    this.ReadBgra32Pixel(stream, x, pixelRow, scratchBuffer);
                }
            }
        }
    }

    /// <summary>
    /// Reads a run length encoded TGA image.
    /// </summary>
    /// <typeparam name="TPixel">The pixel type.</typeparam>
    /// <param name="stream">The <see cref="BufferedReadStream"/> containing image data.</param>
    /// <param name="width">The width of the image.</param>
    /// <param name="height">The height of the image.</param>
    /// <param name="pixels">The <see cref="Buffer2D{TPixel}"/> to assign the palette to.</param>
    /// <param name="bytesPerPixel">The bytes per pixel.</param>
    /// <param name="origin">The image origin.</param>
    private void ReadRle<TPixel>(BufferedReadStream stream, int width, int height, Buffer2D<TPixel> pixels, int bytesPerPixel, TgaImageOrigin origin)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        TPixel color = default;

        Guard.NotNull(this.tgaMetadata);

        byte alphaBits = this.tgaMetadata.AlphaChannelBits;

        // The decode holds one row of stored pixels at a time. Thus the buffer size does not depend on the image height.
        using IMemoryOwner<byte> buffer = this.memoryAllocator.Allocate<byte>(width * bytesPerPixel);
        Span<byte> bufferSpan = buffer.GetSpan();

        // The state of the current RLE packet. A packet can continue in the next row. The run pixel holds the one stored pixel of a run-length packet, which
        // is at most 4 bytes.
        Span<byte> runPixel = stackalloc byte[4];
        runPixel = runPixel[..bytesPerPixel];
        int packetPixels = 0;
        bool isRunPacket = false;

        for (int y = 0; y < height; y++)
        {
            ReadRleRow(stream, bufferSpan, runPixel, ref packetPixels, ref isRunPacket);

            int newY = InvertY(y, height, origin);
            Span<TPixel> pixelRow = pixels.DangerousGetRowSpan(newY);
            for (int x = 0; x < width; x++)
            {
                int idx = x * bytesPerPixel;
                switch (bytesPerPixel)
                {
                    case 1:
                        color = TPixel.FromL8(Unsafe.As<byte, L8>(ref bufferSpan[idx]));
                        break;
                    case 2:
                        if (this.fileHeader.ImageType == TgaImageType.RleBlackAndWhite)
                        {
                            // Without alpha bits, the second byte is not alpha, so each pixel is opaque. The alpha of La16 is the second byte.
                            if (!this.hasAlpha)
                            {
                                bufferSpan[idx + 1] = byte.MaxValue;
                            }

                            color = TPixel.FromLa16(Unsafe.As<byte, La16>(ref bufferSpan[idx]));
                        }
                        else
                        {
                            if (!this.hasAlpha)
                            {
                                // Set alpha value to 1, to treat it as opaque for Bgra5551.
                                bufferSpan[idx + 1] = (byte)(bufferSpan[idx + 1] | 128);
                            }

                            color = TPixel.FromBgra5551(Unsafe.As<byte, Bgra5551>(ref bufferSpan[idx]));
                        }

                        break;
                    case 3:
                        color = TPixel.FromBgr24(Unsafe.As<byte, Bgr24>(ref bufferSpan[idx]));
                        break;
                    case 4:
                        if (this.hasAlpha)
                        {
                            color = TPixel.FromBgra32(Unsafe.As<byte, Bgra32>(ref bufferSpan[idx]));
                        }
                        else
                        {
                            byte alpha = alphaBits == 0 ? byte.MaxValue : bufferSpan[idx + 3];
                            color = TPixel.FromBgra32(new Bgra32(bufferSpan[idx + 2], bufferSpan[idx + 1], bufferSpan[idx], alpha));
                        }

                        break;
                }

                int newX = InvertX(x, width, origin);
                pixelRow[newX] = color;
            }
        }

        // A packet must not write past the last pixel of the image.
        if (packetPixels > 0)
        {
            TgaThrowHelper.ThrowInvalidImageContentException("Run length packet exceeds the image size");
        }
    }

    /// <inheritdoc />
    protected override ImageInfo Identify(BufferedReadStream stream, CancellationToken cancellationToken)
    {
        this.ReadFileHeader(stream);
        return new ImageInfo(
            new Size(this.fileHeader.Width, this.fileHeader.Height),
            this.metadata);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ReadL8Row<TPixel>(BufferedReadStream stream, int width, Buffer2D<TPixel> pixels, Span<byte> row, int y)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int bytesRead = stream.Read(row);
        if (bytesRead != row.Length)
        {
            TgaThrowHelper.ThrowInvalidImageContentException("Not enough data to read a pixel row");
        }

        Span<TPixel> pixelSpan = pixels.DangerousGetRowSpan(y);
        PixelOperations<TPixel>.Instance.FromL8Bytes(this.configuration, row, pixelSpan, width);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ReadL8Pixel<TPixel>(BufferedReadStream stream, int x, Span<TPixel> pixelSpan)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        byte pixelValue = (byte)stream.ReadByte();
        pixelSpan[x] = TPixel.FromL8(Unsafe.As<byte, L8>(ref pixelValue));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ReadBgr24Pixel<TPixel>(BufferedReadStream stream, int x, Span<TPixel> pixelSpan, Span<byte> scratchBuffer)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int bytesRead = stream.Read(scratchBuffer, 0, 3);
        if (bytesRead != 3)
        {
            TgaThrowHelper.ThrowInvalidImageContentException("Not enough data to read a bgr pixel");
        }

        pixelSpan[x] = TPixel.FromBgr24(Unsafe.As<byte, Bgr24>(ref MemoryMarshal.GetReference(scratchBuffer)));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ReadBgr24Row<TPixel>(BufferedReadStream stream, int width, Buffer2D<TPixel> pixels, Span<byte> row, int y)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int bytesRead = stream.Read(row);
        if (bytesRead != row.Length)
        {
            TgaThrowHelper.ThrowInvalidImageContentException("Not enough data to read a pixel row");
        }

        Span<TPixel> pixelSpan = pixels.DangerousGetRowSpan(y);
        PixelOperations<TPixel>.Instance.FromBgr24Bytes(this.configuration, row, pixelSpan, width);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ReadBgra32Pixel<TPixel>(BufferedReadStream stream, int x, Span<TPixel> pixelRow, Span<byte> scratchBuffer)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int bytesRead = stream.Read(scratchBuffer, 0, 4);
        if (bytesRead != 4)
        {
            TgaThrowHelper.ThrowInvalidImageContentException("Not enough data to read a bgra pixel");
        }

        Guard.NotNull(this.tgaMetadata);

        byte alpha = this.tgaMetadata.AlphaChannelBits == 0 ? byte.MaxValue : scratchBuffer[3];
        pixelRow[x] = TPixel.FromBgra32(new Bgra32(scratchBuffer[2], scratchBuffer[1], scratchBuffer[0], alpha));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ReadBgra32Row<TPixel>(BufferedReadStream stream, int width, Buffer2D<TPixel> pixels, Span<byte> row, int y)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int bytesRead = stream.Read(row);
        if (bytesRead != row.Length)
        {
            TgaThrowHelper.ThrowInvalidImageContentException("Not enough data to read a pixel row");
        }

        Span<TPixel> pixelSpan = pixels.DangerousGetRowSpan(y);
        PixelOperations<TPixel>.Instance.FromBgra32Bytes(this.configuration, row, pixelSpan, width);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ReadPalettedBgra16Pixel<TPixel>(BufferedReadStream stream, Span<byte> palette, int colorMapPixelSizeInBytes, int x, Span<TPixel> pixelRow)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int colorIndex = stream.ReadByte();
        if (colorIndex == -1)
        {
            TgaThrowHelper.ThrowInvalidImageContentException("Not enough data to read color index");
        }

        pixelRow[x] = this.ReadPalettedBgra16Pixel<TPixel>(palette, colorIndex, colorMapPixelSizeInBytes);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private TPixel ReadPalettedBgra16Pixel<TPixel>(Span<byte> palette, int index, int colorMapPixelSizeInBytes)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Bgra5551 bgra = Unsafe.As<byte, Bgra5551>(ref palette[index * colorMapPixelSizeInBytes]);

        if (!this.hasAlpha)
        {
            // Set alpha value to 1, to treat it as opaque.
            bgra.PackedValue = (ushort)(bgra.PackedValue | 0x8000);
        }

        return TPixel.FromBgra5551(bgra);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ReadPalettedBgr24Pixel<TPixel>(BufferedReadStream stream, Span<byte> palette, int colorMapPixelSizeInBytes, int x, Span<TPixel> pixelRow)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int colorIndex = stream.ReadByte();
        if (colorIndex == -1)
        {
            TgaThrowHelper.ThrowInvalidImageContentException("Not enough data to read color index");
        }

        pixelRow[x] = TPixel.FromBgr24(Unsafe.As<byte, Bgr24>(ref palette[colorIndex * colorMapPixelSizeInBytes]));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ReadPalettedBgra32Pixel<TPixel>(BufferedReadStream stream, Span<byte> palette, int colorMapPixelSizeInBytes, int x, Span<TPixel> pixelRow)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int colorIndex = stream.ReadByte();
        if (colorIndex == -1)
        {
            TgaThrowHelper.ThrowInvalidImageContentException("Not enough data to read color index");
        }

        pixelRow[x] = TPixel.FromBgra32(Unsafe.As<byte, Bgra32>(ref palette[colorIndex * colorMapPixelSizeInBytes]));
    }

    /// <summary>
    /// Decodes RLE packets until one row of stored pixels is complete.
    /// </summary>
    /// <remarks>
    /// A packet starts with a repetition count byte. Its low 7 bits store the pixel count minus 1. A run-length packet has bit 7 set and one pixel value for
    /// all its pixels. A raw packet has one pixel value for each pixel. A packet can continue in the next row, so the caller keeps the packet state between
    /// rows. See the Truevision TGA File Format Specification, Version 2.0, section "Run-Length Encoding of Images".
    /// </remarks>
    /// <param name="stream">The <see cref="BufferedReadStream"/> containing image data.</param>
    /// <param name="row">The row of stored pixels.</param>
    /// <param name="runPixel">The stored pixel of the current run-length packet. Its length is the pixel size.</param>
    /// <param name="packetPixels">The pixels of the current packet that the method did not decode yet.</param>
    /// <param name="isRunPacket">A value that tells if the current packet is a run-length packet.</param>
    private static void ReadRleRow(BufferedReadStream stream, Span<byte> row, Span<byte> runPixel, ref int packetPixels, ref bool isRunPacket)
    {
        int bytesPerPixel = runPixel.Length;
        int offset = 0;
        while (offset < row.Length)
        {
            if (packetPixels == 0)
            {
                int packetHeader = stream.ReadByte();
                if (packetHeader < 0)
                {
                    TgaThrowHelper.ThrowInvalidImageContentException("Not enough data to read a pixel from the stream");
                }

                packetPixels = (packetHeader & 127) + 1;
                isRunPacket = (packetHeader & 128) != 0;
                if (isRunPacket && stream.Read(runPixel) != bytesPerPixel)
                {
                    TgaThrowHelper.ThrowInvalidImageContentException("Not enough data to read a pixel from the stream");
                }
            }

            // The packet writes up to the end of the row. The rest of the packet goes to the next row.
            int byteCount = Math.Min(packetPixels * bytesPerPixel, row.Length - offset);
            Span<byte> target = row.Slice(offset, byteCount);
            if (isRunPacket)
            {
                for (int i = 0; i < target.Length; i += bytesPerPixel)
                {
                    runPixel.CopyTo(target[i..]);
                }
            }
            else if (stream.Read(target) != target.Length)
            {
                TgaThrowHelper.ThrowInvalidImageContentException("Not enough data to read a pixel from the stream");
            }

            offset += byteCount;
            packetPixels -= byteCount / bytesPerPixel;
        }
    }

    /// <summary>
    /// Returns the y- value based on the given height.
    /// </summary>
    /// <param name="y">The y- value representing the current row.</param>
    /// <param name="height">The height of the image.</param>
    /// <param name="origin">The image origin.</param>
    /// <returns>The <see cref="int"/> representing the inverted value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int InvertY(int y, int height, TgaImageOrigin origin)
    {
        if (InvertY(origin))
        {
            return height - y - 1;
        }

        return y;
    }

    /// <summary>
    /// Indicates whether the y coordinates needs to be inverted, to keep a top left origin.
    /// </summary>
    /// <param name="origin">The image origin.</param>
    /// <returns>True, if y coordinate needs to be inverted.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool InvertY(TgaImageOrigin origin) => origin switch
    {
        TgaImageOrigin.BottomLeft => true,
        TgaImageOrigin.BottomRight => true,
        _ => false
    };

    /// <summary>
    /// Returns the x- value based on the given width.
    /// </summary>
    /// <param name="x">The x- value representing the current column.</param>
    /// <param name="width">The width of the image.</param>
    /// <param name="origin">The image origin.</param>
    /// <returns>The <see cref="int"/> representing the inverted value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int InvertX(int x, int width, TgaImageOrigin origin)
    {
        if (InvertX(origin))
        {
            return width - x - 1;
        }

        return x;
    }

    /// <summary>
    /// Indicates whether the x coordinates needs to be inverted, to keep a top left origin.
    /// </summary>
    /// <param name="origin">The image origin.</param>
    /// <returns>True, if x coordinate needs to be inverted.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool InvertX(TgaImageOrigin origin) =>
        origin switch
        {
            TgaImageOrigin.TopRight => true,
            TgaImageOrigin.BottomRight => true,
            _ => false
        };

    /// <summary>
    /// Reads the tga file header from the stream.
    /// </summary>
    /// <param name="stream">The <see cref="BufferedReadStream"/> containing image data.</param>
    /// <returns>The image origin.</returns>
    [MemberNotNull(nameof(metadata))]
    [MemberNotNull(nameof(tgaMetadata))]
    private TgaImageOrigin ReadFileHeader(BufferedReadStream stream)
    {
        Span<byte> buffer = stackalloc byte[TgaFileHeader.Size];

        if (stream.Read(buffer, 0, TgaFileHeader.Size) != TgaFileHeader.Size)
        {
            TgaThrowHelper.ThrowInvalidImageContentException("Not enough data to read the tga file header");
        }

        this.fileHeader = TgaFileHeader.Parse(buffer);
        TgaImageType imageType = this.fileHeader.ImageType;

        // Image type 0 has no image data, and the other unknown types have no defined layout. See TGA 2.0, field 3, page 6.
        if (imageType == TgaImageType.NoImageData || !imageType.IsValid())
        {
            TgaThrowHelper.ThrowInvalidImageContentException($"Invalid tga image type {(byte)imageType} found");
        }

        // A color mapped image needs a color map. See TGA 2.0, field 2, page 6.
        if ((imageType is TgaImageType.ColorMapped or TgaImageType.RleColorMapped) && this.fileHeader.ColorMapType == 0)
        {
            TgaThrowHelper.ThrowInvalidImageContentException("Missing tga color map");
        }

        this.Dimensions = new Size(this.fileHeader.Width, this.fileHeader.Height);

        this.metadata = new ImageMetadata();
        this.tgaMetadata = this.metadata.GetTgaMetadata();
        this.tgaMetadata.BitsPerPixel = (TgaBitsPerPixel)this.fileHeader.PixelDepth;

        // TrueColor images with 32 bits per pixel are assumed to always have 8 bit alpha channel,
        // because some encoders do not set correctly the alpha bits in the image descriptor.
        int alphaBits = this.IsTrueColor32BitPerPixel(this.tgaMetadata.BitsPerPixel) ? 8 : this.fileHeader.ImageDescriptor & 0xf;
        if (alphaBits is not 0 and not 1 and not 8)
        {
            TgaThrowHelper.ThrowInvalidImageContentException("Invalid alpha channel bits");
        }

        this.tgaMetadata.AlphaChannelBits = (byte)alphaBits;
        this.hasAlpha = alphaBits > 0;

        // Bits 4 and 5 describe the image origin.
        return (TgaImageOrigin)((this.fileHeader.ImageDescriptor & 0x30) >> 4);
    }

    private bool IsTrueColor32BitPerPixel(TgaBitsPerPixel bitsPerPixel) => bitsPerPixel == TgaBitsPerPixel.Bit32 &&
                                                                           (this.fileHeader.ImageType == TgaImageType.TrueColor ||
                                                                            this.fileHeader.ImageType == TgaImageType.RleTrueColor);
}
