// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components;

/// <summary>
/// Gets the entries of the reusable work buffers of the encoder. A work buffer is one owner field and one capacity field. It is
/// allocated on first use and grows only when a use needs more entries, so the streams, trees and codes of one image share it.
/// </summary>
internal static class JxlScratchBuffer
{
    /// <summary>
    /// Gets the first entries of one buffer. When the buffer is too short, the method disposes it and allocates a buffer of the
    /// requested length.
    /// </summary>
    /// <typeparam name="T">The entry type.</typeparam>
    /// <param name="allocator">The allocator of the buffer.</param>
    /// <param name="owner">The owner of the buffer, or null before the first call.</param>
    /// <param name="capacity">The number of entries of the buffer. The field keeps it, so a call does not read the owner memory.</param>
    /// <param name="length">The number of entries.</param>
    /// <returns>The entries. Their values are not defined.</returns>
    public static Span<T> Rent<T>(MemoryAllocator allocator, ref IMemoryOwner<T>? owner, ref int capacity, int length)
        where T : struct
    {
        if (owner is null || capacity < length)
        {
            // The owner field is null and the capacity is 0 while the allocation runs, so a failed allocation leaves no disposed
            // owner for Dispose.
            owner?.Dispose();
            owner = null;
            capacity = 0;
            owner = allocator.Allocate<T>(length);
            capacity = length;
        }

        return owner.GetSpan()[..length];
    }

    /// <summary>
    /// Gets all entries of one buffer that has at least the required length. The first entries keep their values. When the buffer is
    /// too short, it moves to a buffer of at least twice its length, so a buffer that grows one entry at a time allocates rarely.
    /// </summary>
    /// <typeparam name="T">The entry type.</typeparam>
    /// <param name="allocator">The allocator of the buffer.</param>
    /// <param name="owner">The owner of the buffer, or null before the first call.</param>
    /// <param name="capacity">The number of entries of the buffer.</param>
    /// <param name="count">The number of first entries to keep, at most <paramref name="capacity"/>.</param>
    /// <param name="required">The required number of entries.</param>
    /// <returns>All <paramref name="capacity"/> entries. The entries after <paramref name="count"/> are not defined.</returns>
    public static Span<T> Grow<T>(MemoryAllocator allocator, ref IMemoryOwner<T>? owner, ref int capacity, int count, int required)
        where T : struct
    {
        if (owner is not null && capacity >= required)
        {
            return owner.GetSpan()[..capacity];
        }

        // The old entries move before the old buffer returns to the pool. The fields change only after the copy, so a failed
        // allocation keeps the old buffer for Dispose.
        int length = Math.Max(required, 2 * capacity);
        IMemoryOwner<T> replacement = allocator.Allocate<T>(length);
        Span<T> entries = replacement.GetSpan()[..length];
        if (owner is not null)
        {
            owner.GetSpan()[..count].CopyTo(entries);
            owner.Dispose();
        }

        owner = replacement;
        capacity = length;
        return entries;
    }
}
