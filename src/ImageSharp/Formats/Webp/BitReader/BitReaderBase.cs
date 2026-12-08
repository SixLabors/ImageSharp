// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Webp.BitReader;

/// <summary>
/// Base class for VP8 and VP8L bitreader.
/// </summary>
internal abstract class BitReaderBase : IDisposable
{
    /// <summary>
    /// A value indicating whether the reader released its data.
    /// </summary>
    private bool isDisposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="BitReaderBase"/> class.
    /// </summary>
    /// <param name="data">
    /// The raw encoded image data. A reader that owns the data disposes it. A token partition reader of the lossy decoder shares the data of
    /// the first partition reader, and it is not disposed.
    /// </param>
    protected BitReaderBase(IMemoryOwner<byte> data)
        => this.Data = data;

    /// <summary>
    /// Initializes a new instance of the <see cref="BitReaderBase"/> class.
    /// The constructor reads the raw encoded image data from the stream.
    /// </summary>
    /// <param name="inputStream">The input stream to read from.</param>
    /// <param name="imageDataSize">The number of bytes to read.</param>
    /// <param name="memoryAllocator">Used for allocating memory during reading data from the stream.</param>
    protected BitReaderBase(Stream inputStream, int imageDataSize, MemoryAllocator memoryAllocator)
        => this.Data = ReadImageDataFromStream(inputStream, imageDataSize, memoryAllocator);

    /// <summary>
    /// Gets the raw encoded image data.
    /// </summary>
    public IMemoryOwner<byte> Data { get; }

    /// <summary>
    /// Copies the raw encoded image data from the stream into a byte array.
    /// </summary>
    /// <param name="input">The input stream.</param>
    /// <param name="bytesToRead">Number of bytes to read as indicated from the chunk size.</param>
    /// <param name="memoryAllocator">Used for allocating memory during reading data from the stream.</param>
    /// <returns>
    /// The buffer that holds the data. The first <paramref name="bytesToRead"/> bytes hold the stream data.
    /// When the stream ends early, the remaining bytes are zero. The caller owns the buffer and must dispose it.
    /// </returns>
    protected static IMemoryOwner<byte> ReadImageDataFromStream(Stream input, int bytesToRead, MemoryAllocator memoryAllocator)
    {
        IMemoryOwner<byte> data = memoryAllocator.Allocate<byte>(bytesToRead);
        Span<byte> dataSpan = data.Memory.Span[..bytesToRead];

        // A truncated stream gives fewer bytes. The bit readers can read the rest of the chunk, so clear only that rest:
        // pooled memory must not reach the decoder.
        int read = input.ReadAtLeast(dataSpan, bytesToRead, false);
        dataSpan[read..].Clear();

        return data;
    }

    /// <summary>
    /// Releases the raw encoded image data. A second call does nothing.
    /// </summary>
    /// <param name="disposing"><see langword="true"/> to release managed resources; <see langword="false"/> when called from a finalizer.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (this.isDisposed)
        {
            return;
        }

        if (disposing)
        {
            this.Data.Dispose();
        }

        this.isDisposed = true;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        this.Dispose(true);
        GC.SuppressFinalize(this);
    }
}
