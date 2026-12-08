// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// A list of tokens (literals, cache indices and copies) for one image.
/// </summary>
/// <remarks>
/// The tokens are stored in blocks of the same size. A block is allocated when the list first grows into it, and it stays for the next
/// pass, so the memory follows the number of tokens, not the number of pixels. No block is larger than a buffer of the allocator pool, so
/// the blocks of a large image come from the pool and do not cause unpooled memory.
/// </remarks>
internal sealed class Vp8LBackwardReferences : IDisposable
{
    /// <summary>
    /// The allocator of the blocks.
    /// </summary>
    private readonly MemoryAllocator memoryAllocator;

    /// <summary>
    /// The allocated blocks, in list order. Each block holds <see cref="blockSize"/> tokens.
    /// </summary>
    private readonly List<IMemoryOwner<PixelOrCopy>> blocks = [];

    /// <summary>
    /// The number of tokens in each block.
    /// </summary>
    private readonly int blockSize;

    /// <summary>
    /// The number of stored tokens. While a pass writes, it is the number of tokens in the full blocks.
    /// </summary>
    private int count;

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8LBackwardReferences"/> class.
    /// </summary>
    /// <param name="memoryAllocator">The memory allocator.</param>
    /// <param name="pixels">The number of pixels. Each token covers at least one pixel, so this is the maximum number of tokens.</param>
    public Vp8LBackwardReferences(MemoryAllocator memoryAllocator, int pixels)
    {
        this.memoryAllocator = memoryAllocator;

        // The pool gives a full buffer for each allocation over the shared array pool limit, and the shared array pool keeps only a few
        // arrays of one size. Thus a block of a large image has the pool buffer size. A small image needs one block of one token for
        // each pixel at most.
        this.blockSize = Math.Min(pixels, memoryAllocator.GetBufferCapacityInBytes() / Unsafe.SizeOf<PixelOrCopy>());
    }

    /// <summary>
    /// Gets the number of blocks that hold the stored tokens.
    /// </summary>
    public int BlockCount => (this.count + this.blockSize - 1) / this.blockSize;

    /// <summary>
    /// Gets the stored tokens of one block.
    /// </summary>
    /// <param name="index">The block index, from 0 to <see cref="BlockCount"/> - 1.</param>
    /// <returns>The tokens. Only the last block can have fewer than the block size.</returns>
    public Span<PixelOrCopy> GetBlock(int index)
    {
        int start = index * this.blockSize;
        return this.blocks[index].GetSpan()[..Math.Min(this.blockSize, this.count - start)];
    }

    /// <summary>
    /// Removes all tokens and starts a pass that writes new tokens.
    /// </summary>
    /// <remarks>
    /// The pass writes its tokens to the returned block from index 0. When the block is full, the pass calls <see cref="NextBlock"/>
    /// and continues at index 0 of the new block. At the end, the pass calls <see cref="EndWrite"/> with the number of tokens in the last
    /// block. Thus the pass gets the pooled memory one time for each block, not for each token.
    /// </remarks>
    /// <returns>The first block.</returns>
    public Span<PixelOrCopy> BeginWrite()
    {
        this.count = 0;
        return this.GetOrAllocateBlock(0);
    }

    /// <summary>
    /// Keeps the full write block of a pass and gets the next block.
    /// </summary>
    /// <returns>The next block.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public Span<PixelOrCopy> NextBlock()
    {
        this.count += this.blockSize;
        return this.GetOrAllocateBlock(this.count / this.blockSize);
    }

    /// <summary>
    /// Ends a pass that writes new tokens.
    /// </summary>
    /// <param name="lastBlockCount">The number of tokens that the pass wrote to the last block.</param>
    public void EndWrite(int lastBlockCount) => this.count += lastBlockCount;

    /// <summary>
    /// Removes all tokens. The blocks stay for the next pass.
    /// </summary>
    public void Clear() => this.count = 0;

    /// <summary>
    /// Replaces the tokens of <paramref name="destination"/> with a copy of the tokens of this list.
    /// </summary>
    /// <param name="destination">The list that gets the tokens. It has the same block size.</param>
    public void CopyTo(Vp8LBackwardReferences destination)
    {
        int blockCount = this.BlockCount;
        for (int i = 0; i < blockCount; i++)
        {
            this.GetBlock(i).CopyTo(destination.GetOrAllocateBlock(i));
        }

        destination.count = this.count;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        foreach (IMemoryOwner<PixelOrCopy> block in this.blocks)
        {
            block.Dispose();
        }

        this.blocks.Clear();
    }

    /// <summary>
    /// Gets a block, and allocates it when the list did not grow into it before.
    /// </summary>
    /// <param name="index">The block index. It is at most the number of allocated blocks, because the list grows one block at a time.</param>
    /// <returns>All tokens of the block.</returns>
    private Span<PixelOrCopy> GetOrAllocateBlock(int index)
    {
        if (index == this.blocks.Count)
        {
            this.blocks.Add(this.memoryAllocator.Allocate<PixelOrCopy>(this.blockSize));
        }

        return this.blocks[index].GetSpan();
    }
}
