// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

#nullable disable

using System.Buffers;
using System.Collections;
using System.Diagnostics;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// A list of histograms. The set keeps its histograms in one plane with one histogram in each row. The plane comes from the pool
/// in buffers of whole rows, so a set of many histograms causes no unpooled memory.
/// An entry can be null after a merge step removes its histogram.
/// </summary>
internal sealed class Vp8LHistogramSet : IEnumerable<Vp8LHistogram>, IDisposable
{
    /// <summary>
    /// The memory of all histograms. Row i holds the histogram that the set created at index i.
    /// </summary>
    private readonly Buffer2D<uint> buffer;

    /// <summary>
    /// The histograms.
    /// </summary>
    private readonly List<Vp8LHistogram> items;

    /// <summary>
    /// A value indicating whether the set was disposed.
    /// </summary>
    private bool isDisposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8LHistogramSet"/> class.
    /// Each histogram has the size for <paramref name="cacheBits"/>.
    /// </summary>
    /// <param name="memoryAllocator">The memory allocator.</param>
    /// <param name="capacity">The number of histograms.</param>
    /// <param name="cacheBits">The color cache bits of each histogram.</param>
    /// <param name="options">
    /// The allocation options of the histogram memory. Use <see cref="AllocationOptions.Clean"/> when the histograms
    /// count into the memory. Use <see cref="AllocationOptions.None"/> when each histogram is copied in before it is read.
    /// </param>
    /// <param name="contiguous">
    /// Whether all histograms are in one buffer, so that <see cref="Buffer"/> is valid. Use it only for a small set.
    /// </param>
    public Vp8LHistogramSet(MemoryAllocator memoryAllocator, int capacity, int cacheBits, AllocationOptions options, bool contiguous)
    {
        int histogramSize = Vp8LHistogram.GetBufferSize(cacheBits);
        this.HistogramSize = histogramSize;
        this.buffer = memoryAllocator.Allocate2D<uint>(histogramSize, capacity, contiguous, options);

        // Each histogram gets its own row of the plane. The set owns the plane, so the histograms are valid until the set is disposed.
        this.items = new List<Vp8LHistogram>(capacity);
        for (int i = 0; i < capacity; i++)
        {
            this.items.Add(new MemberVp8LHistogram(this.buffer.GetSafeRowMemory(i), cacheBits));
        }
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8LHistogramSet"/> class.
    /// Each histogram has the size for <paramref name="cacheBits"/> and holds the counts of all backward references.
    /// </summary>
    /// <param name="memoryAllocator">The memory allocator.</param>
    /// <param name="refs">The backward references to count into each histogram.</param>
    /// <param name="capacity">The number of histograms.</param>
    /// <param name="cacheBits">The color cache bits of each histogram.</param>
    public Vp8LHistogramSet(MemoryAllocator memoryAllocator, Vp8LBackwardReferences refs, int capacity, int cacheBits)
    {
        int histogramSize = Vp8LHistogram.GetBufferSize(cacheBits);
        this.HistogramSize = histogramSize;
        this.buffer = memoryAllocator.Allocate2D<uint>(histogramSize, capacity, AllocationOptions.Clean);

        // Each histogram gets its own row of the plane. The set owns the plane, so the histograms are valid until the set is disposed.
        this.items = new List<Vp8LHistogram>(capacity);
        for (int i = 0; i < capacity; i++)
        {
            this.items.Add(new MemberVp8LHistogram(this.buffer.GetSafeRowMemory(i), refs, cacheBits));
        }
    }

    /// <summary>
    /// Gets the number of entries in the set, null entries included.
    /// </summary>
    public int Count => this.items.Count;

    /// <summary>
    /// Gets the number of entries of each histogram.
    /// </summary>
    public int HistogramSize { get; }

    /// <summary>
    /// Gets the memory of all histograms of a contiguous set. Histogram i starts at i * <see cref="HistogramSize"/>.
    /// The layout is valid until the first <see cref="RemoveAt"/>.
    /// </summary>
    public Span<uint> Buffer => this.buffer.DangerousGetSingleSpan();

    /// <summary>
    /// Gets or sets the histogram at an index. A null value marks a removed histogram.
    /// </summary>
    /// <param name="index">The index.</param>
    /// <returns>The histogram, or null.</returns>
    public Vp8LHistogram this[int index]
    {
        get => this.items[index];
        set => this.items[index] = value;
    }

    /// <summary>
    /// Gets the memory of the histogram that the set created at an index. The layout is valid until the first <see cref="RemoveAt"/>.
    /// </summary>
    /// <param name="index">The index of the histogram when the set was created.</param>
    /// <returns>The <see cref="HistogramSize"/> entries of the histogram.</returns>
    public Span<uint> GetHistogramMemory(int index) => this.buffer.DangerousGetRowSpan(index);

    /// <summary>
    /// Removes the entry at an index. The entries after it move down by one.
    /// </summary>
    /// <param name="index">The index.</param>
    public void RemoveAt(int index)
    {
        this.CheckDisposed();
        this.items.RemoveAt(index);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (this.isDisposed)
        {
            return;
        }

        this.buffer.Dispose();
        this.items.Clear();
        this.isDisposed = true;
    }

    /// <inheritdoc/>
    public IEnumerator<Vp8LHistogram> GetEnumerator() => ((IEnumerable<Vp8LHistogram>)this.items).GetEnumerator();

    /// <inheritdoc/>
    IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable)this.items).GetEnumerator();

    /// <summary>
    /// Throws when the set was disposed. The check runs only in debug builds.
    /// </summary>
    [Conditional("DEBUG")]
    private void CheckDisposed()
    {
        if (this.isDisposed)
        {
            ThrowDisposed();
        }
    }

    /// <summary>
    /// Throws an <see cref="ObjectDisposedException"/> for the set.
    /// </summary>
    private static void ThrowDisposed() => throw new ObjectDisposedException(nameof(Vp8LHistogramSet));

    /// <summary>
    /// A histogram whose backing memory is a slice of the set memory.
    /// </summary>
    private sealed class MemberVp8LHistogram : Vp8LHistogram
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="MemberVp8LHistogram"/> class.
        /// </summary>
        /// <param name="buffer">The slice of the set memory for this histogram. The set owns the memory.</param>
        /// <param name="paletteCodeBits">The palette code bits.</param>
        public MemberVp8LHistogram(Memory<uint> buffer, int paletteCodeBits)
            : base(buffer, paletteCodeBits)
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="MemberVp8LHistogram"/> class.
        /// </summary>
        /// <param name="buffer">The slice of the set memory for this histogram. The set owns the memory.</param>
        /// <param name="refs">The backward references to initialize the histogram with.</param>
        /// <param name="paletteCodeBits">The palette code bits.</param>
        public MemberVp8LHistogram(Memory<uint> buffer, Vp8LBackwardReferences refs, int paletteCodeBits)
            : base(buffer, refs, paletteCodeBits)
        {
        }
    }
}
