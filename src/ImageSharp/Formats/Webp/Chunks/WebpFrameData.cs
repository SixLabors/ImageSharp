// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.IO;

namespace SixLabors.ImageSharp.Formats.Webp.Chunks;

internal readonly struct WebpFrameData
{
    /// <summary>
    /// X(3) + Y(3) + Width(3) + Height(3) + Duration(3) + 1 byte for flags.
    /// </summary>
    public const uint HeaderSize = 16;

    /// <summary>
    /// Initializes a new instance of the <see cref="WebpFrameData"/> struct.
    /// </summary>
    /// <param name="dataSize">The size of the frame data in bytes.</param>
    /// <param name="x">The X offset of the frame, in units of 2 pixels.</param>
    /// <param name="y">The Y offset of the frame, in units of 2 pixels.</param>
    /// <param name="width">The frame width.</param>
    /// <param name="height">The frame height.</param>
    /// <param name="duration">The frame duration in milliseconds.</param>
    /// <param name="blendingMethod">The blend mode of the frame.</param>
    /// <param name="disposalMethod">The disposal mode of the frame.</param>
    public WebpFrameData(uint dataSize, uint x, uint y, uint width, uint height, uint duration, FrameBlendMode blendingMethod, FrameDisposalMode disposalMethod)
    {
        this.DataSize = dataSize;
        this.X = x;
        this.Y = y;
        this.Width = width;
        this.Height = height;
        this.Duration = duration;
        this.DisposalMethod = disposalMethod;
        this.BlendingMethod = blendingMethod;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="WebpFrameData"/> struct from the flags byte of an ANMF chunk.
    /// </summary>
    /// <param name="dataSize">The size of the frame data in bytes.</param>
    /// <param name="x">The X offset of the frame, in units of 2 pixels.</param>
    /// <param name="y">The Y offset of the frame, in units of 2 pixels.</param>
    /// <param name="width">The frame width.</param>
    /// <param name="height">The frame height.</param>
    /// <param name="duration">The frame duration in milliseconds.</param>
    /// <param name="flags">The flags byte. Bit 1 is the blending method and bit 0 is the disposal method.</param>
    public WebpFrameData(uint dataSize, uint x, uint y, uint width, uint height, uint duration, int flags)
        : this(
            dataSize,
            x,
            y,
            width,
            height,
            duration,
            (flags & 2) == 0 ? FrameBlendMode.Over : FrameBlendMode.Source,
            (flags & 1) == 1 ? FrameDisposalMode.RestoreToBackground : FrameDisposalMode.DoNotDispose)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="WebpFrameData"/> struct for a frame to encode. The data size is 0.
    /// </summary>
    /// <param name="x">The X offset of the frame, in units of 2 pixels.</param>
    /// <param name="y">The Y offset of the frame, in units of 2 pixels.</param>
    /// <param name="width">The frame width.</param>
    /// <param name="height">The frame height.</param>
    /// <param name="duration">The frame duration in milliseconds.</param>
    /// <param name="blendingMethod">The blend mode of the frame.</param>
    /// <param name="disposalMethod">The disposal mode of the frame.</param>
    public WebpFrameData(uint x, uint y, uint width, uint height, uint duration, FrameBlendMode blendingMethod, FrameDisposalMode disposalMethod)
        : this(0, x, y, width, height, duration, blendingMethod, disposalMethod)
    {
    }

    /// <summary>
    /// Gets the animation chunk size.
    /// </summary>
    public uint DataSize { get; }

    /// <summary>
    /// Gets the X coordinate of the upper left corner of the frame is Frame X * 2.
    /// </summary>
    public uint X { get; }

    /// <summary>
    /// Gets the Y coordinate of the upper left corner of the frame is Frame Y * 2.
    /// </summary>
    public uint Y { get; }

    /// <summary>
    /// Gets the width of the frame.
    /// </summary>
    public uint Width { get; }

    /// <summary>
    /// Gets the height of the frame.
    /// </summary>
    public uint Height { get; }

    /// <summary>
    /// Gets the time to wait before displaying the next frame, in 1 millisecond units.
    /// Note the interpretation of frame duration of 0 (and often smaller then 10) is implementation defined.
    /// </summary>
    public uint Duration { get; }

    /// <summary>
    /// Gets how transparent pixels of the current frame are to be blended with corresponding pixels of the previous canvas.
    /// </summary>
    public FrameBlendMode BlendingMethod { get; }

    /// <summary>
    /// Gets how the current frame is to be treated after it has been displayed (before rendering the next frame) on the canvas.
    /// </summary>
    public FrameDisposalMode DisposalMethod { get; }

    /// <summary>
    /// Gets the area of the frame on the canvas.
    /// </summary>
    public Rectangle Bounds => new((int)this.X, (int)this.Y, (int)this.Width, (int)this.Height);

    /// <summary>
    /// Writes the animation frame(<see cref="WebpChunkType.FrameData"/>) to the stream.
    /// </summary>
    /// <param name="stream">The stream to write to.</param>
    public long WriteHeaderTo(Stream stream)
    {
        byte flags = 0;

        if (this.BlendingMethod is FrameBlendMode.Source)
        {
            // Set blending flag.
            flags |= 2;
        }

        if (this.DisposalMethod is FrameDisposalMode.RestoreToBackground)
        {
            // Set disposal flag.
            flags |= 1;
        }

        long pos = RiffHelper.BeginWriteChunk(stream, (uint)WebpChunkType.FrameData);

        WebpChunkParsingUtils.WriteUInt24LittleEndian(stream, (uint)Math.Round(this.X / 2f));
        WebpChunkParsingUtils.WriteUInt24LittleEndian(stream, (uint)Math.Round(this.Y / 2f));
        WebpChunkParsingUtils.WriteUInt24LittleEndian(stream, this.Width - 1);
        WebpChunkParsingUtils.WriteUInt24LittleEndian(stream, this.Height - 1);

        // The duration field has 24 bits. A longer duration is written as the longest one that the field holds. The other
        // encoders also saturate a frame delay that their format cannot hold.
        WebpChunkParsingUtils.WriteUInt24LittleEndian(stream, Math.Min(this.Duration, (1U << 24) - 1));
        stream.WriteByte(flags);

        return pos;
    }

    /// <summary>
    /// Reads the animation frame header.
    /// </summary>
    /// <remarks>
    /// The header has 16 bytes: five 24-bit values and one flags byte. Before the image exists, the method throws in each mode for a frame that does not fit in
    /// the container. After that, the integrity mode decides, and the method returns <see langword="false"/> when the mode ignores the error.
    /// </remarks>
    /// <param name="stream">The stream to read from.</param>
    /// <param name="containerEnd">The end of the RIFF payload that contains this frame.</param>
    /// <param name="segmentIntegrityHandling">The image data integrity mode. It controls a frame that ends at EOF.</param>
    /// <param name="imageExists">A value that tells if the decoder created the image before this frame.</param>
    /// <param name="frameData">The animation frame data.</param>
    /// <returns><see langword="true"/> if the stream holds the header. Otherwise <see langword="false"/>.</returns>
    public static bool TryParse(
        BufferedReadStream stream,
        long containerEnd,
        SegmentIntegrityHandling segmentIntegrityHandling,
        bool imageExists,
        out WebpFrameData frameData)
    {
        Span<byte> buffer = stackalloc byte[4];

        // The frame payload holds the frame image data. A frame that ends at EOF is truncated image data. The size check keeps the 16-byte header in the
        // stream, so the reads below do not end early.
        if (!WebpChunkParsingUtils.TryReadChunkSize(stream, buffer, containerEnd, HeaderSize, segmentIntegrityHandling, imageExists, out uint dataSize))
        {
            frameData = default;
            return false;
        }

        frameData = new WebpFrameData(
            dataSize: dataSize,
            x: WebpChunkParsingUtils.ReadUInt24LittleEndian(stream, buffer) * 2,
            y: WebpChunkParsingUtils.ReadUInt24LittleEndian(stream, buffer) * 2,
            width: WebpChunkParsingUtils.ReadUInt24LittleEndian(stream, buffer) + 1,
            height: WebpChunkParsingUtils.ReadUInt24LittleEndian(stream, buffer) + 1,
            duration: WebpChunkParsingUtils.ReadUInt24LittleEndian(stream, buffer),
            flags: stream.ReadByte());
        return true;
    }
}
