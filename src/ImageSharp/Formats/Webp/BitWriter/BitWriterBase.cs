// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using SixLabors.ImageSharp.Formats.Webp.Chunks;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.Metadata.Profiles.Xmp;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Webp.BitWriter;

/// <summary>
/// Base class for the VP8 and VP8L bit writers. It owns the output buffer and writes the RIFF container chunks.
/// </summary>
internal abstract class BitWriterBase : IDisposable
{
    /// <summary>
    /// The maximum canvas width or height that the writer accepts for the extended format header. The value is 2^24 - 1.
    /// </summary>
    private const uint MaxDimension = 16777215;

    /// <summary>
    /// The maximum product of the canvas width and height. The WebP container specification limits it to 2^32 - 1.
    /// </summary>
    private const ulong MaxCanvasPixels = 4294967295ul;

    /// <summary>
    /// The owner of the buffer to write to.
    /// </summary>
    private IMemoryOwner<byte> bufferOwner;

    /// <summary>
    /// The length of the buffer in bytes.
    /// </summary>
    private int capacity;

    /// <summary>
    /// Initializes a new instance of the <see cref="BitWriterBase"/> class.
    /// </summary>
    /// <param name="memoryAllocator">The memory allocator for the buffer.</param>
    /// <param name="expectedSize">The expected size in bytes.</param>
    protected BitWriterBase(MemoryAllocator memoryAllocator, int expectedSize)
    {
        this.MemoryAllocator = memoryAllocator;

        // No clear: the writer writes each byte before it reads the byte or writes it to the output.
        this.bufferOwner = memoryAllocator.Allocate<byte>(expectedSize);
        this.capacity = expectedSize;
    }

    /// <summary>
    /// Gets the buffer to write to. The length is the current capacity in bytes.
    /// </summary>
    public Span<byte> Buffer => this.bufferOwner.GetSpan()[..this.capacity];

    /// <summary>
    /// Gets the current capacity of the buffer in bytes. A capacity check reads it without a call to get the buffer.
    /// </summary>
    protected int Capacity => this.capacity;

    /// <summary>
    /// Gets the number of bytes of the encoded image data.
    /// </summary>
    /// <returns>The number of bytes of the image data.</returns>
    public abstract int NumBytes { get; }

    /// <summary>
    /// Gets the memory allocator for the buffer.
    /// </summary>
    protected MemoryAllocator MemoryAllocator { get; }

    /// <summary>
    /// Writes the encoded bytes of the image to the stream. Call Finish() before this.
    /// </summary>
    /// <param name="stream">The stream to write to.</param>
    public void WriteToStream(Stream stream) => stream.Write(this.Buffer[..this.NumBytes]);

    /// <summary>
    /// Writes the encoded bytes of the image to the given buffer. Call Finish() before this.
    /// </summary>
    /// <param name="dest">The destination buffer.</param>
    public void WriteToBuffer(Span<byte> dest) => this.Buffer[..this.NumBytes].CopyTo(dest);

    /// <summary>
    /// Makes sure that the buffer has space for the given number of bytes after the written bytes.
    /// </summary>
    /// <param name="extraSize">The extra size in bytes needed.</param>
    public abstract void BitWriterResize(int extraSize);

    /// <summary>
    /// Flush leftover bits.
    /// </summary>
    public abstract void Finish();

    /// <inheritdoc/>
    public void Dispose()
    {
        this.bufferOwner.Dispose();
        this.capacity = 0;
    }

    /// <summary>
    /// Replaces the buffer with a larger buffer. The new buffer starts with the bytes of the old buffer.
    /// </summary>
    /// <remarks>
    /// The caller calls this only when the written bytes and the extra bytes do not fit into the current buffer.
    /// The writers grow only when the written bytes nearly fill the buffer, so the copy of the full old buffer copies almost no unused bytes.
    /// </remarks>
    /// <param name="maxBytes">The current capacity in bytes.</param>
    /// <param name="sizeRequired">The minimum new capacity in bytes.</param>
    protected void ResizeBuffer(int maxBytes, int sizeRequired)
    {
        // Grow by 1.5 times, so the number of copies stays logarithmic in the output size.
        // maxBytes + (maxBytes >> 1) is equal to (3 * maxBytes) >> 1, but the product cannot overflow.
        int newSize = maxBytes + (maxBytes >> 1);
        if (newSize < sizeRequired)
        {
            newSize = sizeRequired;
        }

        // Make new size multiple of 1k.
        newSize = ((newSize >> 10) + 1) << 10;

        IMemoryOwner<byte> newOwner = this.MemoryAllocator.Allocate<byte>(newSize);
        this.Buffer.CopyTo(newOwner.GetSpan());

        this.bufferOwner.Dispose();
        this.bufferOwner = newOwner;
        this.capacity = newSize;
    }

    /// <summary>
    /// Write the trunks before data trunk.
    /// </summary>
    /// <param name="stream">The stream to write to.</param>
    /// <param name="width">The width of the image.</param>
    /// <param name="height">The height of the image.</param>
    /// <param name="exifProfile">The exif profile.</param>
    /// <param name="xmpProfile">The XMP profile.</param>
    /// <param name="iccProfile">The color profile.</param>
    /// <param name="hasAlpha">Flag indicating, if a alpha channel is present.</param>
    /// <param name="hasAnimation">Flag indicating, if an animation parameter is present.</param>
    /// <returns>A <see cref="WebpVp8X"/> or a default instance.</returns>
    public static WebpVp8X WriteTrunksBeforeData(
        Stream stream,
        uint width,
        uint height,
        ExifProfile? exifProfile,
        XmpProfile? xmpProfile,
        IccProfile? iccProfile,
        bool hasAlpha,
        bool hasAnimation)
    {
        // Write file size later
        RiffHelper.BeginWriteRiffFile(stream, WebpConstants.WebpFourCc);

        // Write VP8X, header if necessary.
        WebpVp8X vp8x = default;
        bool isVp8X = exifProfile != null || xmpProfile != null || iccProfile != null || hasAlpha || hasAnimation;
        if (isVp8X)
        {
            vp8x = WriteVp8XHeader(stream, exifProfile, xmpProfile, iccProfile, width, height, hasAlpha, hasAnimation);

            if (iccProfile != null)
            {
                // RIFF writes this read-only payload directly; the profile retains its storage for the complete write.
                RiffHelper.WriteChunk(stream, (uint)WebpChunkType.Iccp, iccProfile.GetData().Span);
            }
        }

        return vp8x;
    }

    /// <summary>
    /// Writes the encoded image to the stream.
    /// </summary>
    /// <param name="stream">The stream to write to.</param>
    public abstract void WriteEncodedImageToStream(Stream stream);

    /// <summary>
    /// Write the trunks after data trunk.
    /// </summary>
    /// <param name="stream">The stream to write to.</param>
    /// <param name="vp8x">The VP8X chunk.</param>
    /// <param name="updateVp8x">Whether to update the chunk.</param>
    /// <param name="initialPosition">The initial position of the stream before encoding.</param>
    /// <param name="exifProfile">The EXIF profile.</param>
    /// <param name="xmpProfile">The XMP profile.</param>
    public static void WriteTrunksAfterData(
        Stream stream,
        in WebpVp8X vp8x,
        bool updateVp8x,
        long initialPosition,
        ExifProfile? exifProfile,
        XmpProfile? xmpProfile)
    {
        byte[]? exifData = exifProfile?.GetDataForEncoding();
        if (exifData != null)
        {
            RiffHelper.WriteChunk(stream, (uint)WebpChunkType.Exif, exifData);
        }

        byte[]? xmpData = xmpProfile?.GetDataForEncoding();
        if (xmpData != null)
        {
            RiffHelper.WriteChunk(stream, (uint)WebpChunkType.Xmp, xmpData);
        }

        // A profile can become empty when the caller edits it or selects which EXIF sections to write.
        WebpVp8X finalHeader = vp8x;
        if (vp8x.HasExif && exifData == null)
        {
            finalHeader = new(vp8x.HasAnimation, vp8x.HasXmp, false, vp8x.HasAlpha, vp8x.HasIcc, vp8x.Width, vp8x.Height);
            updateVp8x = true;
        }

        RiffHelper.EndWriteRiffFile(stream, in finalHeader, updateVp8x, initialPosition);
    }

    /// <summary>
    /// Writes the animation parameter(<see cref="WebpChunkType.AnimationParameter"/>) to the stream.
    /// </summary>
    /// <param name="stream">The stream to write to.</param>
    /// <param name="background">
    /// The default background color of the canvas in [Blue, Green, Red, Alpha] byte order.
    /// This color MAY be used to fill the unused space on the canvas around the frames,
    /// as well as the transparent pixels of the first frame.
    /// The background color is also used when the Disposal method is 1.
    /// </param>
    /// <param name="loopCount">The number of times to loop the animation. If it is 0, this means infinitely.</param>
    public static void WriteAnimationParameter(Stream stream, Color background, ushort loopCount)
    {
        WebpAnimationParameter chunk = new(background.ToPixel<Bgra32>().PackedValue, loopCount);
        chunk.WriteTo(stream);
    }

    /// <summary>
    /// Writes the alpha chunk to the stream.
    /// </summary>
    /// <remarks>
    /// The header byte holds the compression method in bits 0 and 1 and the filter in bits 2 and 3. The preprocessing bits 4 and 5 are 0,
    /// because the encoder keeps all alpha levels. See the WebP Container Specification, the ALPH chunk:
    /// https://developers.google.com/speed/webp/docs/riff_container.
    /// </remarks>
    /// <param name="stream">The stream to write to.</param>
    /// <param name="dataBytes">The alpha plane after the filter, compressed with the lossless WebP compression.</param>
    /// <param name="filter">The filter that the encoder applied to the alpha plane before the compression.</param>
    public static void WriteAlphaChunk(Stream stream, ReadOnlySpan<byte> dataBytes, WebpAlphaFilterType filter)
    {
        long pos = RiffHelper.BeginWriteChunk(stream, (uint)WebpChunkType.Alpha);
        stream.WriteByte((byte)((int)WebpAlphaCompressionMethod.WebpLosslessCompression | ((int)filter << 2)));
        stream.Write(dataBytes);
        RiffHelper.EndWriteChunk(stream, pos);
    }

    /// <summary>
    /// Writes an uncompressed alpha chunk to the stream: the alpha values of each row, in scan order.
    /// </summary>
    /// <remarks>
    /// The header byte holds the compression method 0 in bits 0 and 1 and the filter in bits 2 and 3. The preprocessing bits 4 and 5 are 0,
    /// because the encoder keeps all alpha levels.
    /// </remarks>
    /// <param name="stream">The stream to write to.</param>
    /// <param name="alpha">The alpha plane. When <paramref name="filter"/> is not <see cref="WebpAlphaFilterType.None"/>, the plane after the filter.</param>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="filter">The filter that the encoder applied to the alpha plane.</param>
    public static void WriteAlphaChunk(Stream stream, Buffer2D<byte> alpha, int width, int height, WebpAlphaFilterType filter)
    {
        long pos = RiffHelper.BeginWriteChunk(stream, (uint)WebpChunkType.Alpha);
        stream.WriteByte((byte)((int)WebpAlphaCompressionMethod.NoCompression | ((int)filter << 2)));
        for (int y = 0; y < height; y++)
        {
            stream.Write(alpha.DangerousGetRowSpan(y)[..width]);
        }

        RiffHelper.EndWriteChunk(stream, pos);
    }

    /// <summary>
    /// Writes a VP8X header to the stream.
    /// </summary>
    /// <param name="stream">The stream to write to.</param>
    /// <param name="exifProfile">An EXIF profile or null, if it does not exist.</param>
    /// <param name="xmpProfile">An XMP profile or null, if it does not exist.</param>
    /// <param name="iccProfile">The color profile.</param>
    /// <param name="width">The width of the image.</param>
    /// <param name="height">The height of the image.</param>
    /// <param name="hasAlpha">Flag indicating, if a alpha channel is present.</param>
    /// <param name="hasAnimation">Flag indicating, if an animation parameter is present.</param>
    /// <returns>The VP8X chunk that the method wrote to the stream.</returns>
    protected static WebpVp8X WriteVp8XHeader(
        Stream stream,
        ExifProfile? exifProfile,
        XmpProfile? xmpProfile,
        IccProfile? iccProfile,
        uint width,
        uint height,
        bool hasAlpha,
        bool hasAnimation)
    {
        WebpVp8X chunk = new(hasAnimation, xmpProfile != null, exifProfile != null, hasAlpha, iccProfile != null, width, height);

        chunk.Validate(MaxDimension, MaxCanvasPixels);

        chunk.WriteTo(stream);

        return chunk;
    }
}
