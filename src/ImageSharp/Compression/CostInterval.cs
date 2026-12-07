// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Diagnostics;

namespace SixLabors.ImageSharp.Compression;

/// <summary>
/// A range of positions in which one earlier position gives the smallest copy cost of the optimal LZ77 parse.
/// </summary>
/// <remarks>
/// The parse visits each position. A copy from a position i of length k costs the cost at i plus the cost of length k. The parse keeps
/// the smallest cost of each later position. A comparison for each length would cost the maximum length for each position. Thus the
/// parse keeps ranges of constant cost: each range holds the position that gives the cost and the start and end (exclusive) of the
/// positions where that cost is the smallest. The ranges are in a linked list ordered by start, and they do not overlap. A new range
/// with a smaller cost splits or removes the old ranges. The ranges live in a pool that the caller of the <see cref="CostManager"/>
/// methods owns, so the links are indices into that pool.
/// </remarks>
[DebuggerDisplay("Start: {Start}, End: {End}, Cost: {Cost}")]
internal struct CostInterval
{
    /// <summary>
    /// The cost of the positions in the interval.
    /// </summary>
    public float Cost;

    /// <summary>
    /// The first position of the interval.
    /// </summary>
    public int Start;

    /// <summary>
    /// The position after the last position of the interval.
    /// </summary>
    public int End;

    /// <summary>
    /// The position that generated the interval.
    /// </summary>
    public int Index;

    /// <summary>
    /// The pool index of the previous interval in the list, or <see cref="CostManager.None"/> for the head.
    /// </summary>
    public int Previous;

    /// <summary>
    /// The pool index of the next interval in the list, or <see cref="CostManager.None"/> for the tail.
    /// In the free list, the pool index of the next free interval.
    /// </summary>
    public int Next;
}
