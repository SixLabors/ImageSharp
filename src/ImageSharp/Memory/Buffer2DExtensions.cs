// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SixLabors.ImageSharp.Memory;

/// <summary>
/// Defines extension methods for <see cref="Buffer2D{T}"/>.
/// </summary>
public static class Buffer2DExtensions
{
    /// <summary>
    /// Gets the backing <see cref="IMemoryGroup{T}"/>.
    /// </summary>
    /// <param name="buffer">The buffer.</param>
    /// <typeparam name="T">The element type.</typeparam>
    /// <returns>The MemoryGroup.</returns>
    public static IMemoryGroup<T> GetMemoryGroup<T>(this Buffer2D<T> buffer)
        where T : struct
    {
        Guard.NotNull(buffer, nameof(buffer));
        return buffer.FastMemoryGroup.View;
    }

    /// <summary>
    /// Performs a deep clone of the buffer covering the specified <paramref name="rectangle"/>.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="source">The source buffer.</param>
    /// <param name="configuration">The configuration.</param>
    /// <param name="rectangle">The rectangle to clone.</param>
    /// <returns>The <see cref="Buffer2D{T}"/>.</returns>
    internal static Buffer2D<T> CloneRegion<T>(this Buffer2D<T> source, Configuration configuration, Rectangle rectangle)
        where T : unmanaged
    {
        Buffer2D<T> buffer = configuration.MemoryAllocator.Allocate2D<T>(
            rectangle.Width,
            rectangle.Height,
            configuration.PreferContiguousImageBuffers);

        // Optimization for when the size of the area is the same as the buffer size.
        Buffer2DRegion<T> sourceRegion = source.GetRegion(rectangle);
        if (sourceRegion.IsFullBufferArea)
        {
            sourceRegion.Buffer.CopyTo(buffer);
        }
        else
        {
            for (int y = 0; y < rectangle.Height; y++)
            {
                sourceRegion.DangerousGetRowSpan(y).CopyTo(buffer.DangerousGetRowSpan(y));
            }
        }

        return buffer;
    }

    /// <summary>
    /// TODO: Does not work with multi-buffer groups, should be specific to Resize.
    /// Copy <paramref name="columnCount"/> columns of <paramref name="buffer"/> in-place,
    /// from positions starting at <paramref name="sourceIndex"/> to positions at <paramref name="destinationIndex"/>.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="buffer">The <see cref="Buffer2D{T}"/>.</param>
    /// <param name="sourceIndex">The source column index.</param>
    /// <param name="destinationIndex">The destination column index.</param>
    /// <param name="columnCount">The number of columns to copy.</param>
    internal static unsafe void DangerousCopyColumns<T>(
        this Buffer2D<T> buffer,
        int sourceIndex,
        int destinationIndex,
        int columnCount)
        where T : struct
    {
        DebugGuard.NotNull(buffer, nameof(buffer));
        DebugGuard.MustBeGreaterThanOrEqualTo(sourceIndex, 0, nameof(sourceIndex));
        DebugGuard.MustBeGreaterThanOrEqualTo(destinationIndex, 0, nameof(sourceIndex));
        CheckColumnRegionsDoNotOverlap(buffer, sourceIndex, destinationIndex, columnCount);

        int elementSize = Unsafe.SizeOf<T>();
        int rowByteStride = buffer.RowStride * elementSize;
        int sOffset = sourceIndex * elementSize;
        int dOffset = destinationIndex * elementSize;
        long count = columnCount * elementSize;

        Span<byte> span = MemoryMarshal.AsBytes(buffer.DangerousGetSingleMemory().Span);

        fixed (byte* ptr = span)
        {
            byte* basePtr = ptr;
            for (int y = 0; y < buffer.Height; y++)
            {
                byte* sPtr = basePtr + sOffset;
                byte* dPtr = basePtr + dOffset;

                Buffer.MemoryCopy(sPtr, dPtr, count, count);

                basePtr += rowByteStride;
            }
        }
    }

    /// <summary>
    /// Return a <see cref="Buffer2DRegion{T}"/> to the subregion represented by <paramref name="rectangle"/>.
    /// </summary>
    /// <typeparam name="T">The element type</typeparam>
    /// <param name="buffer">The <see cref="Buffer2D{T}"/></param>
    /// <param name="rectangle">The rectangle subregion</param>
    /// <returns>The <see cref="Buffer2DRegion{T}"/></returns>
    public static Buffer2DRegion<T> GetRegion<T>(this Buffer2D<T> buffer, Rectangle rectangle)
        where T : unmanaged =>
        new(buffer, rectangle);

    /// <summary>
    /// Return a <see cref="Buffer2DRegion{T}"/> to the specified area of <paramref name="buffer"/>.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="buffer">The <see cref="Buffer2D{T}"/>.</param>
    /// <param name="x">The X coordinate of the region.</param>
    /// <param name="y">The Y coordinate of the region.</param>
    /// <param name="width">The region width.</param>
    /// <param name="height">The region height.</param>
    /// <returns>The <see cref="Buffer2DRegion{T}"/>.</returns>
    public static Buffer2DRegion<T> GetRegion<T>(this Buffer2D<T> buffer, int x, int y, int width, int height)
        where T : unmanaged =>
        new(buffer, new Rectangle(x, y, width, height));

    /// <summary>
    /// Return a <see cref="Buffer2DRegion{T}"/> to the whole area of <paramref name="buffer"/>.
    /// </summary>
    /// <typeparam name="T">The element type</typeparam>
    /// <param name="buffer">The <see cref="Buffer2D{T}"/></param>
    /// <returns>The <see cref="Buffer2DRegion{T}"/></returns>
    public static Buffer2DRegion<T> GetRegion<T>(this Buffer2D<T> buffer)
        where T : unmanaged =>
        new(buffer);

    [Conditional("DEBUG")]
    private static void CheckColumnRegionsDoNotOverlap<T>(
        Buffer2D<T> buffer,
        int sourceIndex,
        int destIndex,
        int columnCount)
        where T : struct
    {
        int minIndex = Math.Min(sourceIndex, destIndex);
        int maxIndex = Math.Max(sourceIndex, destIndex);
        if (maxIndex < minIndex + columnCount || maxIndex > buffer.Width - columnCount)
        {
            throw new InvalidOperationException("Column regions should not overlap!");
        }
    }

    /// <summary>
    /// Gets the buffer of a plane that holds a flat position.
    /// </summary>
    /// <remarks>
    /// The LZ77 passes read a plane with flat positions: the position of a value is its row times the row width plus its column.
    /// Each buffer of the memory group holds whole rows, so the flat positions of one buffer are contiguous, and all buffers except
    /// the last have the same length. The memory group gets the span of a buffer from its memory manager. Thus the callers keep the
    /// span and its start position, and call again only when a position is outside the span.
    /// </remarks>
    /// <typeparam name="T">The value type of the plane.</typeparam>
    /// <param name="plane">The plane.</param>
    /// <param name="position">The flat position.</param>
    /// <param name="start">Receives the flat position of the first value of the buffer.</param>
    /// <returns>All values of the buffer.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static Span<T> GetPlaneBuffer<T>(Buffer2D<T> plane, int position, out int start)
        where T : struct
    {
        MemoryGroup<T> group = plane.FastMemoryGroup;
        int index = position / group.BufferLength;
        start = index * group.BufferLength;
        return group[index].Span;
    }

    /// <summary>
    /// Gets a value of a plane at a flat position.
    /// </summary>
    /// <typeparam name="T">The value type of the plane.</typeparam>
    /// <param name="plane">The plane.</param>
    /// <param name="position">The flat position.</param>
    /// <param name="buffer">
    /// The buffer of the last read and its start position. The method replaces them with the buffer of <paramref name="position"/>
    /// when the position is outside the buffer. An empty span starts the first read.
    /// </param>
    /// <param name="start">The flat position of the first value of <paramref name="buffer"/>.</param>
    /// <returns>A reference to the value.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    internal static ref T GetPlaneValue<T>(Buffer2D<T> plane, int position, ref Span<T> buffer, ref int start)
        where T : struct
    {
        // A position before the start gives a negative offset, which is a large unsigned value, so one compare tests both ends.
        if ((uint)(position - start) >= (uint)buffer.Length)
        {
            buffer = GetPlaneBuffer(plane, position, out start);
        }

        return ref buffer[position - start];
    }

    /// <summary>
    /// Copies the values of a range of flat positions of a plane. The range can cross the ends of rows and of buffers.
    /// </summary>
    /// <typeparam name="T">The value type of the plane.</typeparam>
    /// <param name="plane">The plane.</param>
    /// <param name="position">The first flat position.</param>
    /// <param name="destination">Receives the values. Its length is the number of values to copy.</param>
    internal static void CopyPlaneRun<T>(Buffer2D<T> plane, int position, Span<T> destination)
        where T : struct
    {
        // Copy the part of the range in each buffer with one call.
        while (!destination.IsEmpty)
        {
            Span<T> buffer = GetPlaneBuffer(plane, position, out int start);
            int count = Math.Min(destination.Length, buffer.Length - (position - start));
            buffer.Slice(position - start, count).CopyTo(destination);
            position += count;
            destination = destination[count..];
        }
    }

    /// <summary>
    /// Gets the values of a range of flat positions of a plane as one span, when the range is in one buffer of the plane.
    /// </summary>
    /// <typeparam name="T">The value type of the plane.</typeparam>
    /// <param name="plane">The plane.</param>
    /// <param name="position">The first flat position.</param>
    /// <param name="length">The number of values.</param>
    /// <param name="run">Receives the values when the method returns <see langword="true"/>.</param>
    /// <returns>
    /// <see langword="true"/> when the range is in one buffer. Otherwise <see langword="false"/>, and the caller copies the range with
    /// <see cref="CopyPlaneRun{T}"/>.
    /// </returns>
    internal static bool TryGetPlaneRun<T>(Buffer2D<T> plane, int position, int length, out Span<T> run)
        where T : struct
    {
        Span<T> buffer = GetPlaneBuffer(plane, position, out int start);
        int offset = position - start;
        if (buffer.Length - offset >= length)
        {
            run = buffer.Slice(offset, length);
            return true;
        }

        run = default;
        return false;
    }

    /// <summary>
    /// Sets a range of flat positions of a plane to one value.
    /// </summary>
    /// <typeparam name="T">The value type of the plane.</typeparam>
    /// <param name="plane">The plane.</param>
    /// <param name="position">The first flat position.</param>
    /// <param name="length">The number of values to set.</param>
    /// <param name="value">The value.</param>
    internal static void FillPlane<T>(Buffer2D<T> plane, int position, int length, T value)
        where T : struct
    {
        // Fill the part of the range in each buffer with one call.
        while (length > 0)
        {
            Span<T> buffer = GetPlaneBuffer(plane, position, out int start);
            int count = Math.Min(length, buffer.Length - (position - start));
            buffer.Slice(position - start, count).Fill(value);
            position += count;
            length -= count;
        }
    }
}
