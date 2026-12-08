// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using SixLabors.ImageSharp.Formats.Webp.BitWriter;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Keeps the coefficient tokens of a frame until the final probabilities are known.
/// </summary>
/// <remarks>
/// A token is one bit with a probability. The token holds the bit in bit 15. A token with a variable probability holds the
/// index of the probability in the flat probability table in bits 0 to 13. A token with a constant probability holds
/// <see cref="Vp8Residual.FixedProbaBit"/> and the probability in bits 0 to 7.
/// The tokens are kept in pages from the memory allocator. The pages stay allocated until the buffer is disposed,
/// so the passes of one frame use the same pages again.
/// </remarks>
internal sealed class Vp8TokenBuffer : IDisposable
{
    /// <summary>
    /// The maximum number of tokens of one macroblock.
    /// </summary>
    /// <remarks>
    /// A macroblock has not more than 25 blocks (1 DC, 16 luma and 8 chroma blocks).
    /// A block has 1 token for the first coefficient check. Each of its 16 coefficients has not more than 19 tokens:
    /// 4 tokens for the zero, one, four and ten checks, 2 category tokens, 11 extra bits, 1 sign token and 1 end of block token.
    /// </remarks>
    private const int MaxTokensPerMacroBlock = 25 * (1 + (16 * 19));

    /// <summary>
    /// The minimum number of tokens in one page. This is also more than <see cref="MaxTokensPerMacroBlock"/>.
    /// </summary>
    private const int MinPageSize = 8192;

    /// <summary>
    /// The memory allocator for the pages.
    /// </summary>
    private readonly MemoryAllocator memoryAllocator;

    /// <summary>
    /// The number of tokens in one page.
    /// </summary>
    private readonly int pageSize;

    /// <summary>
    /// The allocated pages. The pages with an index below <see cref="pageCount"/> are in use.
    /// </summary>
    private readonly List<IMemoryOwner<ushort>> pages = [];

    /// <summary>
    /// The number of tokens in each full page. The entry count is <see cref="pageCount"/> - 1.
    /// </summary>
    private readonly List<int> pageLengths = [];

    /// <summary>
    /// The number of pages in use. The last page in use is the current page.
    /// </summary>
    private int pageCount;

    /// <summary>
    /// The number of tokens in the current page.
    /// </summary>
    private int position;

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8TokenBuffer"/> class.
    /// </summary>
    /// <param name="memoryAllocator">The memory allocator for the pages.</param>
    /// <param name="mbw">The number of macroblocks in a row.</param>
    /// <param name="mbh">The number of macroblock rows.</param>
    /// <param name="quality">The encoding quality in [0..100].</param>
    public Vp8TokenBuffer(MemoryAllocator memoryAllocator, int mbw, int mbh, uint quality)
    {
        this.memoryAllocator = memoryAllocator;

        // A lower quality gives fewer tokens. The page size is a rough first order guess of the token count.
        float scale = 1f + (quality * 5f / 100f);
        this.pageSize = Math.Max((int)(mbw * mbh * 4 * scale), MinPageSize);
    }

    /// <summary>
    /// Removes all tokens. The allocated pages stay for the next pass.
    /// </summary>
    public void Clear()
    {
        this.pageCount = 0;
        this.position = 0;
        this.pageLengths.Clear();
    }

    /// <summary>
    /// Gets the free part of the current page. The span has space for the tokens of one macroblock.
    /// </summary>
    /// <returns>The free part of the current page.</returns>
    /// <remarks>Call <see cref="Advance"/> with the number of tokens written before the next call.</remarks>
    public Span<ushort> GetMacroBlockSpan()
    {
        if (this.pageCount == 0 || this.pageSize - this.position < MaxTokensPerMacroBlock)
        {
            // Start the next page. The tail of a full page is not used, so each page records its length.
            if (this.pageCount > 0)
            {
                this.pageLengths.Add(this.position);
            }

            if (this.pageCount == this.pages.Count)
            {
                // Each token is written before it is read, so the page needs no clear.
                this.pages.Add(this.memoryAllocator.Allocate<ushort>(this.pageSize));
            }

            this.pageCount++;
            this.position = 0;
        }

        return this.pages[this.pageCount - 1].Memory.Span[this.position..];
    }

    /// <summary>
    /// Adds the tokens written to the span from <see cref="GetMacroBlockSpan"/> to the buffer.
    /// </summary>
    /// <param name="count">The number of tokens written.</param>
    public void Advance(int count) => this.position += count;

    /// <summary>
    /// Writes all tokens in order with their final probabilities.
    /// </summary>
    /// <param name="bitWriter">The bit writer.</param>
    /// <param name="probas">The final probabilities in the flat [type][band][context][proba] order.</param>
    public void Emit(Vp8BitWriter bitWriter, ReadOnlySpan<byte> probas)
    {
        for (int i = 0; i < this.pageCount; i++)
        {
            bitWriter.PutTokens(this.GetPageTokens(i), probas);
        }
    }

    /// <summary>
    /// Calculates the cost (in 1/256 bit units) of all tokens with the given probabilities.
    /// </summary>
    /// <param name="probas">The probabilities in the flat [type][band][context][proba] order.</param>
    /// <returns>The cost of all tokens.</returns>
    public long EstimateSize(ReadOnlySpan<byte> probas)
    {
        long size = 0;
        for (int i = 0; i < this.pageCount; i++)
        {
            foreach (ushort token in this.GetPageTokens(i))
            {
                int bit = token >> 15;
                byte proba = (token & Vp8Residual.FixedProbaBit) != 0 ? (byte)token : probas[token & 0x3fff];
                size += LossyUtils.Vp8BitCost(bit, proba);
            }
        }

        return size;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        foreach (IMemoryOwner<ushort> page in this.pages)
        {
            page.Dispose();
        }

        this.pages.Clear();
        this.Clear();
    }

    /// <summary>
    /// Gets the tokens of one page in use.
    /// </summary>
    /// <param name="index">The page index.</param>
    /// <returns>The tokens of the page.</returns>
    private ReadOnlySpan<ushort> GetPageTokens(int index)
    {
        int length = index < this.pageCount - 1 ? this.pageLengths[index] : this.position;
        return this.pages[index].Memory.Span[..length];
    }
}
