// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Runtime.CompilerServices;

namespace SixLabors.ImageSharp.Memory;

/// <summary>
/// Represents a buffer of value type objects
/// interpreted as a 2D region of <see cref="Width"/> x <see cref="Height"/> elements.
/// </summary>
/// <typeparam name="T">The value type.</typeparam>
public sealed class Buffer2D<T> : IDisposable
    where T : struct
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Buffer2D{T}"/> class.
    /// </summary>
    /// <param name="memoryGroup">The <see cref="MemoryGroup{T}"/> to wrap.</param>
    /// <param name="width">The number of elements in a row.</param>
    /// <param name="height">The number of rows.</param>
    internal Buffer2D(MemoryGroup<T> memoryGroup, int width, int height)
        : this(memoryGroup, width, height, width)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Buffer2D{T}"/> class.
    /// </summary>
    /// <param name="memoryGroup">The <see cref="MemoryGroup{T}"/> to wrap.</param>
    /// <param name="width">The number of elements in a row.</param>
    /// <param name="height">The number of rows.</param>
    /// <param name="rowStride">The number of elements between row starts.</param>
    internal Buffer2D(MemoryGroup<T> memoryGroup, int width, int height, int rowStride)
    {
        Guard.MustBeGreaterThan(width, 0, nameof(width));
        Guard.MustBeGreaterThan(height, 0, nameof(height));
        Guard.MustBeGreaterThanOrEqualTo(rowStride, width, nameof(rowStride));

        this.FastMemoryGroup = memoryGroup;
        this.Size = new Size(width, height);
        this.RowStride = rowStride;
    }

    /// <summary>
    /// Gets the width.
    /// </summary>
    public int Width => this.Size.Width;

    /// <summary>
    /// Gets the height.
    /// </summary>
    public int Height => this.Size.Height;

    /// <summary>
    /// Gets the size of the buffer.
    /// </summary>
    public Size Size { get; private set; }

    /// <summary>
    /// Gets the bounds of the buffer.
    /// </summary>
    /// <returns>The <see cref="Rectangle"/></returns>
    public Rectangle Bounds => new(0, 0, this.Width, this.Height);

    /// <summary>
    /// Gets the number of elements between row starts in the backing memory.
    /// </summary>
    public int RowStride { get; private set; }

    /// <summary>
    /// Gets the backing <see cref="IMemoryGroup{T}"/>.
    /// </summary>
    /// <returns>The MemoryGroup.</returns>
    public IMemoryGroup<T> MemoryGroup => this.FastMemoryGroup.View;

    /// <summary>
    /// Gets the backing <see cref="MemoryGroup{T}"/> without the view abstraction.
    /// </summary>
    /// <remarks>
    /// This property has been kept internal intentionally.
    /// It's public counterpart is <see cref="MemoryGroup"/>,
    /// which only exposes the view of the MemoryGroup.
    /// </remarks>
    internal MemoryGroup<T> FastMemoryGroup { get; private set; }

    internal bool IsDisposed { get; private set; }

    /// <summary>
    /// Gets a reference to the element at the specified position.
    /// </summary>
    /// <param name="x">The x coordinate (row)</param>
    /// <param name="y">The y coordinate (position at row)</param>
    /// <returns>A reference to the element.</returns>
    /// <exception cref="IndexOutOfRangeException">When index is out of range of the buffer.</exception>
    public ref T this[int x, int y]
    {
        [MethodImpl(InliningOptions.ShortMethod)]
        get
        {
            DebugGuard.MustBeGreaterThanOrEqualTo(x, 0, nameof(x));
            DebugGuard.MustBeGreaterThanOrEqualTo(y, 0, nameof(y));
            DebugGuard.MustBeLessThan(x, this.Width, nameof(x));
            DebugGuard.MustBeLessThan(y, this.Height, nameof(y));

            return ref this.DangerousGetRowSpan(y)[x];
        }
    }

    /// <summary>
    /// Wraps an existing memory area as a <see cref="Buffer2D{T}"/> with tightly packed rows.
    /// </summary>
    /// <remarks>
    /// This method does not transfer ownership of <paramref name="memory"/> to the returned <see cref="Buffer2D{T}"/>.
    /// The caller is responsible for ensuring that the memory remains valid for the entire lifetime of the returned buffer.
    /// If <paramref name="memory"/> originates from an <see cref="IMemoryOwner{T}"/> (for example from <see cref="MemoryPool{T}"/>),
    /// do not dispose that owner while the returned buffer is still in use.
    /// </remarks>
    /// <param name="memory">The source memory.</param>
    /// <param name="width">The number of elements in each row.</param>
    /// <param name="height">The number of rows.</param>
    /// <returns>The wrapped <see cref="Buffer2D{T}"/> instance.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="width"/> or <paramref name="height"/> is not positive.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="memory"/> is shorter than <c>width * height</c>.</exception>
#pragma warning disable CA1000 // Do not declare static members on generic types
    public static Buffer2D<T> WrapMemory(Memory<T> memory, int width, int height)
#pragma warning restore CA1000 // Do not declare static members on generic types
        => WrapMemory(memory, width, height, width);

    /// <summary>
    /// Wraps an existing memory area as a <see cref="Buffer2D{T}"/> using the specified row stride.
    /// </summary>
    /// <remarks>
    /// This method does not transfer ownership of <paramref name="memory"/> to the returned <see cref="Buffer2D{T}"/>.
    /// The caller is responsible for ensuring that the memory remains valid for the entire lifetime of the returned buffer.
    /// If <paramref name="memory"/> originates from an <see cref="IMemoryOwner{T}"/> (for example from <see cref="MemoryPool{T}"/>),
    /// do not dispose that owner while the returned buffer is still in use.
    /// The minimum required length is <c>((height - 1) * stride) + width</c> elements.
    /// </remarks>
    /// <param name="memory">The source memory.</param>
    /// <param name="width">The number of elements in each row.</param>
    /// <param name="height">The number of rows.</param>
    /// <param name="stride">The number of elements between row starts in the source memory.</param>
    /// <returns>The wrapped <see cref="Buffer2D{T}"/> instance.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="width"/> or <paramref name="height"/> is not positive,
    /// or when <paramref name="stride"/> is less than <paramref name="width"/>.
    /// </exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="memory"/> is shorter than the required buffer size.</exception>
#pragma warning disable CA1000 // Do not declare static members on generic types
    public static Buffer2D<T> WrapMemory(Memory<T> memory, int width, int height, int stride)
#pragma warning restore CA1000 // Do not declare static members on generic types
    {
        Guard.MustBeGreaterThan(width, 0, nameof(width));
        Guard.MustBeGreaterThan(height, 0, nameof(height));
        Guard.MustBeGreaterThanOrEqualTo(stride, width, nameof(stride));

        // The product of two int values plus an int value always fits in long.
        long requiredLength = ((long)(height - 1) * stride) + width;
        Guard.IsTrue(memory.Length >= requiredLength, nameof(memory), "The length of the input memory is less than the specified buffer size");

        MemoryGroup<T> memorySource = MemoryGroup<T>.Wrap(memory);
        return new Buffer2D<T>(memorySource, width, height, stride);
    }

    /// <summary>
    /// Gets the representation of the values as a single contiguous <see cref="Memory{T}"/>
    /// when the backing group is a single tightly packed segment.
    /// </summary>
    /// <param name="memory">The <see cref="Memory{T}"/> referencing the buffer.</param>
    /// <returns>
    /// <see langword="true"/> when the buffer can be copied as one contiguous block
    /// without per-row handling; otherwise <see langword="false"/>.
    /// </returns>
    public bool DangerousTryGetSingleMemory(out Memory<T> memory)
    {
        if (this.MemoryGroup.Count > 1 || this.RowStride != this.Width)
        {
            memory = default;
            return false;
        }

        // One tightly packed segment holds all Width x Height values, and a segment length is an int.
        memory = this.MemoryGroup[0][..(this.Width * this.Height)];
        return true;
    }

    /// <summary>
    /// Copies the elements of this buffer to the top left of <paramref name="destination"/>.
    /// </summary>
    /// <param name="destination">
    /// The destination buffer. It must be at least as wide and as tall as this buffer. Its elements outside the copied area do not change.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="destination"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The destination buffer is narrower or shorter than this buffer.</exception>
    public void CopyTo(Buffer2D<T> destination)
    {
        Guard.NotNull(destination, nameof(destination));
        Guard.MustBeGreaterThanOrEqualTo(destination.Width, this.Width, nameof(destination));
        Guard.MustBeGreaterThanOrEqualTo(destination.Height, this.Height, nameof(destination));

        // Each source row goes to the start of the destination row with the same index. The destination stride places the rows.
        this.FastMemoryGroup.CopyTo(
            this.RowStride,
            destination.FastMemoryGroup,
            destination.RowStride,
            this.Width,
            this.Height);
    }

    /// <summary>
    /// Copies the elements of this buffer to <paramref name="destination"/>. Row y starts at index y * <see cref="RowStride"/>.
    /// </summary>
    /// <param name="destination">
    /// The destination span. It must hold (<see cref="Height"/> - 1) * <see cref="RowStride"/> + <see cref="Width"/> elements.
    /// The elements between rows and after the last row do not change.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">The destination span is too short.</exception>
    public void CopyTo(Span<T> destination)
    {
        // The product of two int values plus an int value always fits in long.
        long requiredLength = ((long)(this.Height - 1) * this.RowStride) + this.Width;
        Guard.MustBeGreaterThanOrEqualTo(destination.Length, requiredLength, nameof(destination));

        this.FastMemoryGroup.CopyTo(
            this.RowStride,
            destination,
            this.RowStride,
            this.Width,
            this.Height);
    }

    /// <summary>
    /// Copies <paramref name="destination"/>.Length consecutive logical row-major elements starting at
    /// (<paramref name="startRow"/>, <paramref name="startColumn"/>) into <paramref name="destination"/>.
    /// </summary>
    /// <param name="startRow">The zero-based index of the first row.</param>
    /// <param name="startColumn">The zero-based column offset on <paramref name="startRow"/>.</param>
    /// <param name="destination">The destination span. Its length is the number of elements to copy.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when the starting coordinates are out of range or <paramref name="destination"/> extends past the end of the buffer.
    /// </exception>
    internal void CopyTo(int startRow, int startColumn, Span<T> destination)
    {
        if (destination.IsEmpty)
        {
            return;
        }

        if ((uint)startRow >= (uint)this.Height)
        {
            this.ThrowYOutOfRangeException(startRow);
        }

        Guard.MustBeBetweenOrEqualTo(startColumn, 0, this.Width - 1, nameof(startColumn));

        long availableTotal = ((long)(this.Height - startRow) * this.Width) - startColumn;
        Guard.MustBeLessThanOrEqualTo((long)destination.Length, availableTotal, nameof(destination));

        // Step across contiguous row blocks so single-segment buffers finish in one copy.
        int row = startRow;
        int col = startColumn;
        int remaining = destination.Length;
        int dstOffset = 0;

        while (remaining > 0)
        {
            Span<T> block = this.DangerousGetRows(row, out int blockRows);
            int count = Math.Min(remaining, block.Length - col);
            block.Slice(col, count).CopyTo(destination.Slice(dstOffset, count));

            dstOffset += count;
            remaining -= count;
            row += blockRows;
            col = 0;
        }
    }

    /// <summary>
    /// Copies tightly packed row-major data from <paramref name="source"/> into this buffer.
    /// </summary>
    /// <param name="source">The source data.</param>
    internal void CopyFrom(ReadOnlySpan<T> source) => this.CopyFrom(source, this.Width);

    /// <summary>
    /// Copies row-major data from <paramref name="source"/> into this buffer using
    /// <paramref name="sourceStride"/> elements between source row starts.
    /// </summary>
    /// <param name="source">The source data.</param>
    /// <param name="sourceStride">The number of elements between source row starts.</param>
    internal void CopyFrom(ReadOnlySpan<T> source, int sourceStride)
    {
        Guard.MustBeGreaterThanOrEqualTo(sourceStride, this.Width, nameof(sourceStride));

        // The product of two int values plus an int value always fits in long.
        long requiredLength = ((long)(this.Height - 1) * sourceStride) + this.Width;
        Guard.MustBeGreaterThanOrEqualTo(source.Length, requiredLength, nameof(source));

        // Copy row by row so padded source rows map correctly into the destination logical rows.
        int sourceOffset = 0;
        for (int y = 0; y < this.Height; y++)
        {
            source.Slice(sourceOffset, this.Width).CopyTo(this.DangerousGetRowSpan(y));
            sourceOffset += sourceStride;
        }
    }

    /// <summary>
    /// Clears this buffer when <paramref name="value"/> is default; otherwise fills it with <paramref name="value"/>.
    /// </summary>
    /// <param name="value">The fill value.</param>
    internal void Clear(T value)
    {
        if (value.Equals(default))
        {
            this.FastMemoryGroup.Clear();
            return;
        }

        this.FastMemoryGroup.Fill(value);
    }

    /// <summary>
    /// Sets <paramref name="length"/> consecutive flat row-major elements starting at <paramref name="start"/> to <paramref name="value"/>.
    /// </summary>
    /// <param name="start">The zero-based flat row-major index of the first element.</param>
    /// <param name="length">The number of elements to set.</param>
    /// <param name="value">The value to write.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="start"/> or <paramref name="length"/> is negative, or the range extends past the end of the buffer.
    /// </exception>
    internal void Fill(int start, int length, T value)
    {
        Guard.MustBeGreaterThanOrEqualTo(length, 0, nameof(length));
        if (length == 0)
        {
            return;
        }

        long totalLength = (long)this.Width * this.Height;
        if (start < 0 || (long)start + length > totalLength)
        {
            this.ThrowIndexOutOfRangeException(start);
        }

        // Fill one contiguous segment slice at a time.
        while (length > 0)
        {
            Span<T> segment = this.DangerousGetSegment(start, out int segmentStart);
            int offset = start - segmentStart;
            int count = Math.Min(length, segment.Length - offset);
            segment.Slice(offset, count).Fill(value);
            start += count;
            length -= count;
        }
    }

    /// <summary>
    /// Disposes the <see cref="Buffer2D{T}"/> instance
    /// </summary>
    public void Dispose()
    {
        this.FastMemoryGroup.Dispose();
        this.IsDisposed = true;
    }

    /// <summary>
    /// Gets a <see cref="Span{T}"/> to the row 'y' beginning from the pixel at the first pixel on that row.
    /// </summary>
    /// <remarks>
    /// This method does not validate the y argument for performance reason,
    /// <see cref="ArgumentOutOfRangeException"/> is being propagated from lower levels.
    /// </remarks>
    /// <param name="y">The row index.</param>
    /// <returns>The <see cref="Span{T}"/> of the pixels in the row.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when row index is out of range.</exception>
    [MethodImpl(InliningOptions.ShortMethod)]
    public Span<T> DangerousGetRowSpan(int y)
    {
        if ((uint)y >= (uint)this.Height)
        {
            this.ThrowYOutOfRangeException(y);
        }

        if (this.RowStride == this.Width)
        {
            return this.FastMemoryGroup.GetRowSpanCoreUnsafe(y, this.Width);
        }

        // Only WrapMemory makes a RowStride that is not Width. It requires one segment of at least (Height - 1) x RowStride + Width values,
        // so every row start fits in int.
        return this.FastMemoryGroup[0].Span.Slice(y * this.RowStride, this.Width);
    }

    internal bool DangerousTryGetPaddedRowSpan(int y, int padding, out Span<T> paddedSpan)
    {
        DebugGuard.MustBeGreaterThanOrEqualTo(y, 0, nameof(y));
        DebugGuard.MustBeLessThan(y, this.Height, nameof(y));

        int stride = this.Width + padding;

        // A strided buffer is one segment with an int length. See DangerousGetRowSpan.
        long rowStart = y * (long)this.RowStride;
        Span<T> slice = this.RowStride == this.Width
            ? this.FastMemoryGroup.GetRemainingSliceOfBuffer(rowStart)
            : this.FastMemoryGroup[0].Span[(int)rowStart..];

        if (slice.Length < stride)
        {
            paddedSpan = default;
            return false;
        }

        paddedSpan = slice[..stride];
        return true;
    }

    /// <summary>
    /// Gets a contiguous, tightly packed <see cref="Span{T}"/> of one or more consecutive rows starting at <paramref name="startRow"/>.
    /// </summary>
    /// <remarks>
    /// This method returns as many consecutive rows as fit in one backing segment from <paramref name="startRow"/> to <see cref="Height"/>.
    /// The returned span always has length <c>rowCount * Width</c>, where <c>1 &lt;= rowCount &lt;= Height - startRow</c>.
    /// For strided buffers (<see cref="RowStride"/> != <see cref="Width"/>), this method returns the single row at <paramref name="startRow"/> (<c>rowCount = 1</c>).
    /// </remarks>
    /// <param name="startRow">The zero-based index of the first row.</param>
    /// <param name="rowCount">Receives the number of consecutive rows in the returned span.</param>
    /// <returns>A contiguous <see cref="Span{T}"/> of <c>rowCount * Width</c> elements starting at row <paramref name="startRow"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="startRow"/> is out of range.</exception>
    [MethodImpl(InliningOptions.ShortMethod)]
    internal Span<T> DangerousGetRows(int startRow, out int rowCount)
    {
        if ((uint)startRow >= (uint)this.Height)
        {
            this.ThrowYOutOfRangeException(startRow);
        }

        if (this.RowStride == this.Width)
        {
            return this.FastMemoryGroup.GetRowsSpanCoreUnsafe(startRow, this.Width, this.Height, out rowCount);
        }

        // Strided buffers have padding between rows, so only one row is tightly packed at stride Width.
        rowCount = 1;
        return this.FastMemoryGroup[0].Span.Slice(startRow * this.RowStride, this.Width);
    }

    /// <summary>
    /// Gets a reference to the element at flat row-major <paramref name="index"/> with a caller-cached segment span.
    /// </summary>
    /// <remarks>
    /// Callers that index a large buffer by 1D flat position (such as LZ77 match loops) keep the active backing
    /// segment in <paramref name="segment"/> and its starting flat index in <paramref name="segmentStart"/>.
    /// On a single-segment buffer, this method loads <paramref name="segment"/> once and indexes it directly with no division.
    /// On a multi-segment buffer, this method reloads <paramref name="segment"/> only when <paramref name="index"/> crosses a segment boundary.
    /// Pass <see cref="Span{T}.Empty"/> and <c>0</c> on the first call.
    /// </remarks>
    /// <param name="index">The zero-based flat row-major element index.</param>
    /// <param name="segment">The cached segment span from the previous call. This method updates it when <paramref name="index"/> falls outside it.</param>
    /// <param name="segmentStart">The flat row-major index of element 0 in <paramref name="segment"/>.</param>
    /// <returns>A reference to the element at <paramref name="index"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="index"/> is out of range.</exception>
    [MethodImpl(InliningOptions.ShortMethod)]
    internal ref T DangerousGetElement(int index, ref Span<T> segment, ref int segmentStart)
    {
        // An index before segmentStart wraps to a large unsigned value, so one unsigned check tests both bounds.
        if ((uint)(index - segmentStart) >= (uint)segment.Length)
        {
            segment = this.DangerousGetSegment(index, out segmentStart);
        }

        return ref segment[index - segmentStart];
    }

    [MethodImpl(InliningOptions.ShortMethod)]
    internal ref T GetElementUnsafe(int x, int y)
    {
        // A strided buffer is one segment with an int length. See DangerousGetRowSpan.
        Span<T> span = this.RowStride == this.Width
            ? this.FastMemoryGroup.GetRowSpanCoreUnsafe(y, this.Width)
            : this.FastMemoryGroup[0].Span.Slice(y * this.RowStride, this.Width);

        return ref span[x];
    }

    /// <summary>
    /// Gets a <see cref="Memory{T}"/> to the row 'y' beginning from the pixel at the first pixel on that row.
    /// </summary>
    /// <param name="y">The y (row) coordinate.</param>
    /// <returns>The <see cref="Span{T}"/>.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    internal Memory<T> GetSafeRowMemory(int y)
    {
        DebugGuard.MustBeGreaterThanOrEqualTo(y, 0, nameof(y));
        DebugGuard.MustBeLessThan(y, this.Height, nameof(y));

        if (this.RowStride != this.Width)
        {
            // A strided buffer is one segment with an int length. See DangerousGetRowSpan.
            return this.FastMemoryGroup[0].Slice(y * this.RowStride, this.Width);
        }

        return this.FastMemoryGroup.View.GetBoundedMemorySlice(y * (long)this.Width, this.Width);
    }

    /// <summary>
    /// Gets a <see cref="Span{T}"/> to the backing data if the backing group consists of a single contiguous memory buffer.
    /// Throws <see cref="InvalidOperationException"/> otherwise.
    /// </summary>
    /// <returns>The <see cref="Span{T}"/> referencing the memory area.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the backing group is discontiguous.
    /// </exception>
    [MethodImpl(InliningOptions.ShortMethod)]
    internal Span<T> DangerousGetSingleSpan() => this.FastMemoryGroup.Single().Span;

    /// <summary>
    /// Gets a <see cref="Memory{T}"/> to the backing data of if the backing group consists of a single contiguous memory buffer.
    /// Throws <see cref="InvalidOperationException"/> otherwise.
    /// </summary>
    /// <returns>The <see cref="Memory{T}"/>.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the backing group is discontiguous.
    /// </exception>
    [MethodImpl(InliningOptions.ShortMethod)]
    internal Memory<T> DangerousGetSingleMemory() => this.FastMemoryGroup.Single();

    /// <summary>
    /// Swaps the contents of 'destination' with 'source' if the buffers are owned (1),
    /// copies the contents of 'source' to 'destination' otherwise (2). In case 2 'source' keeps its own size and stride.
    /// </summary>
    /// <param name="destination">The destination buffer.</param>
    /// <param name="source">The source buffer.</param>
    /// <exception cref="InvalidMemoryOperationException">Attempt to copy/swap incompatible buffers.</exception>
    internal static bool SwapOrCopyContent(Buffer2D<T> destination, Buffer2D<T> source)
    {
        if (MemoryGroup<T>.CanSwapContent(destination.FastMemoryGroup, source.FastMemoryGroup))
        {
            (destination.FastMemoryGroup, source.FastMemoryGroup) = (source.FastMemoryGroup, destination.FastMemoryGroup);
            destination.FastMemoryGroup.RecreateViewAfterSwap();
            source.FastMemoryGroup.RecreateViewAfterSwap();
            (destination.Size, source.Size) = (source.Size, destination.Size);
            (destination.RowStride, source.RowStride) = (source.RowStride, destination.RowStride);
            return true;
        }

        // Equal dimensions keep the destination stride. Otherwise the destination memory gets the source layout, with the source stride.
        // Only the destination takes a new layout. The source keeps its own memory, so it keeps its own size and stride.
        // A size change needs a destination that can hold the source layout. The check on the source length keeps the
        // existing behavior: a resize of wrapped memory that cannot hold the old layout throws.
        bool sameDimensions = source.Width == destination.Width && source.Height == destination.Height;
        if (!sameDimensions
            && (destination.FastMemoryGroup.TotalLength < GetRequiredLength(source.Width, source.Height, source.RowStride)
            || source.FastMemoryGroup.TotalLength < GetRequiredLength(destination.Width, destination.Height, destination.RowStride)))
        {
            throw new InvalidMemoryOperationException(
                "Trying to copy/swap incompatible buffers. This is most likely caused by applying an unsupported processor to wrapped-memory images.");
        }

        source.FastMemoryGroup.CopyTo(
            source.RowStride,
            destination.FastMemoryGroup,
            sameDimensions ? destination.RowStride : source.RowStride,
            source.Width,
            source.Height);

        if (!sameDimensions)
        {
            destination.Size = source.Size;
            destination.RowStride = source.RowStride;
        }

        return false;
    }

    /// <summary>
    /// Gets the contiguous segment that contains flat row-major element <paramref name="index"/>.
    /// </summary>
    /// <remarks>
    /// For tightly packed buffers, this method returns the backing segment clamped to <c>Width * Height</c>.
    /// For strided buffers (<see cref="RowStride"/> != <see cref="Width"/>), this method returns the single logical row that contains <paramref name="index"/>.
    /// </remarks>
    /// <param name="index">The zero-based flat row-major element index.</param>
    /// <param name="segmentStart">Receives the flat row-major index of element 0 in the returned span.</param>
    /// <returns>The contiguous <see cref="Span{T}"/> that contains <paramref name="index"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="index"/> is out of range.</exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private Span<T> DangerousGetSegment(int index, out int segmentStart)
    {
        long totalLength = (long)this.Width * this.Height;
        if (index < 0 || index >= totalLength)
        {
            this.ThrowIndexOutOfRangeException(index);
        }

        if (this.RowStride == this.Width)
        {
            Span<T> segment = this.FastMemoryGroup.GetSegmentSpanCoreUnsafe(index, out segmentStart);

            // Clamp wrapped external memory larger than Width * Height so callers never read trailing elements.
            long maxRemaining = totalLength - segmentStart;
            return segment.Length > maxRemaining ? segment[..(int)maxRemaining] : segment;
        }

        // Strided buffers have padding between rows, so each logical row is its own contiguous segment of length Width.
        int row = index / this.Width;
        segmentStart = row * this.Width;
        return this.FastMemoryGroup[0].Span.Slice(row * this.RowStride, this.Width);
    }

    [MethodImpl(InliningOptions.ColdPath)]
    private void ThrowYOutOfRangeException(int y)
        => throw new ArgumentOutOfRangeException($"DangerousGetRowSpan({y}). Y was out of range. Height={this.Height}");

    /// <summary>
    /// Throws an <see cref="ArgumentOutOfRangeException"/> when a flat element index is outside the logical buffer bounds.
    /// </summary>
    /// <param name="index">The out-of-range flat element index.</param>
    [MethodImpl(InliningOptions.ColdPath)]
    private void ThrowIndexOutOfRangeException(int index)
        => throw new ArgumentOutOfRangeException(nameof(index), index, $"Index was out of range. TotalLength={(long)this.Width * this.Height}");

    // The product of two int values plus an int value always fits in long.
    [MethodImpl(InliningOptions.ShortMethod)]
    private static long GetRequiredLength(int width, int height, int stride)
        => ((long)(height - 1) * stride) + width;
}
