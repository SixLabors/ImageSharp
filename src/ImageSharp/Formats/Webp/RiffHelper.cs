// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using SixLabors.ImageSharp.Formats.Webp.Chunks;

namespace SixLabors.ImageSharp.Formats.Webp;

/// <summary>
/// Writes RIFF files and chunks to a stream.
/// </summary>
internal static class RiffHelper
{
    /// <summary>
    /// The header bytes identifying RIFF file.
    /// </summary>
    private const uint RiffFourCc = 0x52_49_46_46;

    /// <summary>
    /// Writes a RIFF file chunk. The payload is the form type followed by the content that <paramref name="func"/> writes.
    /// </summary>
    /// <param name="stream">The destination stream.</param>
    /// <param name="formType">The four ASCII characters of the form type.</param>
    /// <param name="func">The method that writes the content after the form type.</param>
    public static void WriteRiffFile(Stream stream, string formType, Action<Stream> func) =>
        WriteChunk(stream, RiffFourCc, s =>
        {
            s.Write(Encoding.ASCII.GetBytes(formType));
            func(s);
        });

    /// <summary>
    /// Writes a RIFF chunk with the payload that <paramref name="func"/> writes. The chunk size and padding come after the payload.
    /// </summary>
    /// <param name="stream">The destination stream.</param>
    /// <param name="fourCc">The chunk identifier. The most significant byte is the first byte in the stream.</param>
    /// <param name="func">The method that writes the payload.</param>
    public static void WriteChunk(Stream stream, uint fourCc, Action<Stream> func)
    {
        long sizePosition = BeginWriteChunk(stream, fourCc);
        func(stream);
        EndWriteChunk(stream, sizePosition);
    }

    /// <summary>
    /// Writes a RIFF chunk with the given payload. A payload of odd size gets one padding byte.
    /// </summary>
    /// <param name="stream">The destination stream.</param>
    /// <param name="fourCc">The chunk identifier. The most significant byte is the first byte in the stream.</param>
    /// <param name="data">The chunk payload.</param>
    public static void WriteChunk(Stream stream, uint fourCc, ReadOnlySpan<byte> data)
    {
        Span<byte> buffer = stackalloc byte[4];

        // write the fourCC
        BinaryPrimitives.WriteUInt32BigEndian(buffer, fourCc);
        stream.Write(buffer);
        uint size = (uint)data.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, size);
        stream.Write(buffer);
        stream.Write(data);

        // padding
        if (size % 2 is 1)
        {
            stream.WriteByte(0);
        }
    }

    /// <summary>
    /// Writes a RIFF chunk whose payload is the in-memory bytes of <paramref name="chunk"/>.
    /// </summary>
    /// <typeparam name="TStruct">The type of the payload. Its memory layout is the payload layout.</typeparam>
    /// <param name="stream">The destination stream.</param>
    /// <param name="fourCc">The chunk identifier. The most significant byte is the first byte in the stream.</param>
    /// <param name="chunk">The chunk payload.</param>
    public static void WriteChunk<TStruct>(Stream stream, uint fourCc, in TStruct chunk)
        where TStruct : unmanaged
    {
        // The span views the bytes of the struct in place. No copy occurs.
        WriteChunk(stream, fourCc, MemoryMarshal.AsBytes(new ReadOnlySpan<TStruct>(in chunk)));
    }

    /// <summary>
    /// Starts a RIFF chunk. <see cref="EndWriteChunk(Stream, long)"/> writes its size after the payload.
    /// </summary>
    /// <param name="stream">The destination stream.</param>
    /// <param name="fourCc">The chunk identifier. The most significant byte is the first byte in the stream.</param>
    /// <returns>The stream position of the chunk-size field.</returns>
    public static long BeginWriteChunk(Stream stream, uint fourCc)
    {
        Span<byte> buffer = stackalloc byte[4];

        // write the fourCC
        BinaryPrimitives.WriteUInt32BigEndian(buffer, fourCc);
        return BeginWriteChunk(stream, buffer);
    }

    /// <summary>
    /// Starts a RIFF chunk. <see cref="EndWriteChunk(Stream, long)"/> writes its size after the payload.
    /// </summary>
    /// <param name="stream">The destination stream.</param>
    /// <param name="fourCc">The four bytes of the chunk identifier, in stream order.</param>
    /// <returns>The stream position of the chunk-size field.</returns>
    public static long BeginWriteChunk(Stream stream, ReadOnlySpan<byte> fourCc)
    {
        stream.Write(fourCc);

        long sizePosition = stream.Position;
        stream.Position += 4;

        return sizePosition;
    }

    /// <summary>
    /// Ends a RIFF chunk. The payload ends at the current stream position. The method writes one padding byte after a payload of odd size.
    /// Then it writes the payload size to the chunk-size field. The stream position moves to the end of the padded chunk.
    /// A payload larger than <see cref="uint.MaxValue"/> bytes causes an exception.
    /// </summary>
    /// <param name="stream">The destination stream.</param>
    /// <param name="sizePosition">The stream position of the chunk-size field, from <see cref="BeginWriteChunk(Stream, uint)"/>.</param>
    public static void EndWriteChunk(Stream stream, long sizePosition)
    {
        Span<byte> buffer = stackalloc byte[4];

        long position = stream.Position;

        // The RIFF chunk size field is 32 bits. Thus the writer cannot write a larger chunk with a correct size.
        long size = position - sizePosition - 4;
        if (size > uint.MaxValue)
        {
            WebpThrowHelper.ThrowChunkTooLarge(size);
        }

        uint dataSize = (uint)size;

        // padding
        if (dataSize % 2 is 1)
        {
            stream.WriteByte(0);
            position++;
        }

        // Add the size of the encoded file to the Riff header.
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, dataSize);
        stream.Position = sizePosition;
        stream.Write(buffer);
        stream.Position = position;
    }

    /// <summary>
    /// Starts a RIFF file and writes its form type. <see cref="EndWriteRiffFile"/> writes the file size after the content.
    /// </summary>
    /// <param name="stream">The destination stream.</param>
    /// <param name="formType">The four ASCII characters of the form type.</param>
    /// <returns>The stream position of the RIFF size field.</returns>
    public static long BeginWriteRiffFile(Stream stream, string formType)
    {
        long sizePosition = BeginWriteChunk(stream, RiffFourCc);
        stream.Write(Encoding.ASCII.GetBytes(formType));
        return sizePosition;
    }

    /// <summary>
    /// Ends a WebP RIFF file. The file ends at the current stream position. The method writes the RIFF size and can rewrite the VP8X chunk.
    /// A file size larger than the WebP limit of 2^32 - 10 bytes causes an exception.
    /// </summary>
    /// <param name="stream">The destination stream.</param>
    /// <param name="vp8x">The VP8X chunk to write when <paramref name="updateVp8x"/> is <see langword="true"/>.</param>
    /// <param name="updateVp8x">Whether to rewrite the VP8X chunk that follows the RIFF header.</param>
    /// <param name="sizePosition">The stream position of the start of the RIFF file, before the RIFF identifier.</param>
    public static void EndWriteRiffFile(Stream stream, in WebpVp8X vp8x, bool updateVp8x, long sizePosition)
    {
        // The WebP Container Specification, section "RIFF Header", limits the File Size field to 2^32 - 10.
        // This limit is less than the generic RIFF limit of EndWriteChunk.
        long fileSize = stream.Position - sizePosition - 8;
        if (fileSize > uint.MaxValue - 9)
        {
            WebpThrowHelper.ThrowFileTooLarge(fileSize);
        }

        EndWriteChunk(stream, sizePosition + 4);

        // Write the VP8X chunk if necessary.
        if (updateVp8x)
        {
            long position = stream.Position;

            stream.Position = sizePosition + 12;
            vp8x.WriteTo(stream);
            stream.Position = position;
        }
    }
}
