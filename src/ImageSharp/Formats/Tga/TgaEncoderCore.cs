// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Tga;

/// <summary>
/// Image encoder for writing an image to a stream as a truevision targa image.
/// </summary>
internal sealed class TgaEncoderCore
{
    /// <summary>
    /// The configuration for the stored TGA samples.
    /// </summary>
    private readonly Configuration configuration;

    /// <summary>
    /// The color depth, in number of bits per pixel.
    /// </summary>
    private TgaBitsPerPixel? bitsPerPixel;

    /// <summary>
    /// The compression from the encoder options, or <see langword="null"/> to use the image metadata.
    /// </summary>
    private TgaCompression? compression;

    private readonly TransparentColorMode transparentColorMode;

    /// <summary>
    /// Initializes a new instance of the <see cref="TgaEncoderCore"/> class.
    /// </summary>
    /// <param name="encoder">The encoder with options.</param>
    /// <param name="configuration">The source image configuration.</param>
    public TgaEncoderCore(TgaEncoder encoder, Configuration configuration)
    {
        this.configuration = configuration;
        this.bitsPerPixel = encoder.BitsPerPixel;
        this.compression = encoder.Compression;
        this.transparentColorMode = encoder.TransparentColorMode;
    }

    /// <summary>
    /// Encodes the image to the specified stream from the <see cref="ImageFrame{TPixel}"/>.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The <see cref="ImageFrame{TPixel}"/> to encode from.</param>
    /// <param name="stream">The <see cref="Stream"/> to encode the image data to.</param>
    /// <param name="cancellationToken">The token to request cancellation.</param>
    public void Encode<TPixel>(Image<TPixel> image, Stream stream, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Guard.NotNull(image, nameof(image));
        Guard.NotNull(stream, nameof(stream));

        // The header stores the width and the height as unsigned 16-bit values. See TGA 2.0, fields 5.3 and 5.4.
        if (image.Width > ushort.MaxValue || image.Height > ushort.MaxValue)
        {
            throw new ImageFormatException("Image is too large to encode in TGA format.");
        }

        ImageMetadata metadata = image.Metadata;
        TgaMetadata tgaMetadata = metadata.GetTgaMetadata();
        this.bitsPerPixel ??= tgaMetadata.BitsPerPixel;
        this.compression ??= tgaMetadata.Compression;

        TgaImageType imageType = this.compression is TgaCompression.RunLength ? TgaImageType.RleTrueColor : TgaImageType.TrueColor;
        if (this.bitsPerPixel == TgaBitsPerPixel.Bit8)
        {
            imageType = this.compression is TgaCompression.RunLength ? TgaImageType.RleBlackAndWhite : TgaImageType.BlackAndWhite;
        }

        byte imageDescriptor = 0;
        if (this.compression is TgaCompression.RunLength)
        {
            // If compression is used, set bit 5 of the image descriptor to indicate a left top origin.
            imageDescriptor |= 0x20;
        }

        if (this.bitsPerPixel is TgaBitsPerPixel.Bit32)
        {
            // The descriptor records eight alpha bits per pixel.
            imageDescriptor |= 0x8;
        }

        if (this.bitsPerPixel is TgaBitsPerPixel.Bit16)
        {
            // A 15-bit image uses the same two bytes but leaves the alpha count at zero.
            imageDescriptor |= 0x1;
        }

        TgaFileHeader fileHeader = new(
            idLength: 0,
            colorMapType: 0,
            imageType: imageType,
            cMapStart: 0,
            cMapLength: 0,
            cMapDepth: 0,
            xOffset: 0,

            // The row order in WriteRows depends on the origin in the header.
            yOffset: this.compression is TgaCompression.RunLength ? (short)image.Height : (short)0,
            width: (ushort)image.Width,
            height: (ushort)image.Height,
            pixelDepth: (byte)this.bitsPerPixel.Value,
            imageDescriptor: imageDescriptor);

        Span<byte> buffer = stackalloc byte[TgaFileHeader.Size];
        fileHeader.WriteTo(buffer);

        stream.Write(buffer, 0, TgaFileHeader.Size);

        ImageFrame<TPixel>? clonedFrame = null;
        try
        {
            // TODO: Try to avoid cloning the frame if possible.
            // We should be cloning individual scanlines instead.
            if (EncodingUtilities.ShouldReplaceTransparentPixels<TPixel>(this.transparentColorMode))
            {
                clonedFrame = image.Frames.RootFrame.Clone(this.configuration);
                EncodingUtilities.ReplaceTransparentPixels(clonedFrame);
            }

            Buffer2D<TPixel> pixels = (clonedFrame ?? image.Frames.RootFrame).PixelBuffer;
            switch (this.bitsPerPixel)
            {
                case TgaBitsPerPixel.Bit8:
                    this.WriteRows<TPixel, L8>(stream, pixels, cancellationToken);
                    break;

                case TgaBitsPerPixel.Bit15:
                case TgaBitsPerPixel.Bit16:
                    // Both depths use three five-bit colors. The descriptor tells the decoder whether the high bit carries alpha.
                    this.WriteRows<TPixel, Bgra5551>(stream, pixels, cancellationToken);
                    break;

                case TgaBitsPerPixel.Bit24:
                    this.WriteRows<TPixel, Bgr24>(stream, pixels, cancellationToken);
                    break;

                case TgaBitsPerPixel.Bit32:
                    this.WriteRows<TPixel, Bgra32>(stream, pixels, cancellationToken);
                    break;
            }

            stream.Flush();
        }
        finally
        {
            clonedFrame?.Dispose();
        }
    }

    /// <summary>
    /// Converts each row directly to the file format before writing it.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <typeparam name="TEncoded">The pixel layout in the file.</typeparam>
    /// <param name="stream">The output stream.</param>
    /// <param name="pixels">The source pixels.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    private void WriteRows<TPixel, TEncoded>(Stream stream, Buffer2D<TPixel> pixels, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
        where TEncoded : unmanaged, IPixel<TEncoded>
    {
        using IMemoryOwner<TEncoded> buffer = this.configuration.MemoryAllocator.Allocate<TEncoded>(pixels.Width);
        Span<TEncoded> row = buffer.GetSpan();
        PixelOperations<TPixel> operations = PixelOperations<TPixel>.Instance;
        bool compress = this.compression == TgaCompression.RunLength;

        for (int i = 0; i < pixels.Height; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // The header sets a top-left origin for compressed rows and a bottom-left origin for raw rows.
            int y = compress ? i : pixels.Height - 1 - i;
            operations.To(this.configuration, pixels.DangerousGetRowSpan(y), row);

            if (compress)
            {
                WriteRunLengthEncodedRow(stream, row);
            }
            else
            {
                stream.Write(MemoryMarshal.AsBytes(row));
            }
        }
    }

    /// <summary>
    /// Groups consecutive file pixels into run and raw packets.
    /// </summary>
    /// <typeparam name="TEncoded">The pixel layout in the file.</typeparam>
    /// <param name="stream">The output stream.</param>
    /// <param name="row">The converted pixels in one row.</param>
    private static void WriteRunLengthEncodedRow<TEncoded>(Stream stream, ReadOnlySpan<TEncoded> row)
        where TEncoded : unmanaged, IPixel<TEncoded>
    {
        // The low seven bits store the pixel count minus one. A run sets the high bit
        // and stores one copy of the repeated pixel. A raw packet stores every pixel.
        while (!row.IsEmpty)
        {
            int limit = Math.Min(row.Length, 128);
            int count = 1;
            while (count < limit && row[count].Equals(row[0]))
            {
                count++;
            }

            if (count > 1)
            {
                stream.WriteByte((byte)((count - 1) | 0x80));
                stream.Write(MemoryMarshal.AsBytes(row[..1]));
            }
            else
            {
                // Stop before the first pixel of the next run.
                while (count < limit && (count + 1 == row.Length || !row[count].Equals(row[count + 1])))
                {
                    count++;
                }

                stream.WriteByte((byte)(count - 1));
                stream.Write(MemoryMarshal.AsBytes(row[..count]));
            }

            row = row[count..];
        }
    }
}
