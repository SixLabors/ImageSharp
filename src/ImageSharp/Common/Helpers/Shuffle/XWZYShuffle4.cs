// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.Common.Helpers.Shuffle;

/// <summary>
/// Reorders XYZW components to XWZY.
/// </summary>
internal readonly struct XWZYShuffle4 : IComponentShuffle<byte, uint>
{
    /// <inheritdoc />
    [MethodImpl(InliningOptions.ShortMethod)]
    public static uint Invoke(uint source)

        // From low to high, the packed bytes are X, Y, Z and W.
        // The first mask keeps X and Z. A 16-bit rotation exchanges the positions of Y and W.
        // The two results occupy separate bytes, so a bitwise OR combines them without a shift.
        => (source & 0x00FF00FF) | BitOperations.RotateLeft(source & 0xFF00FF00, 16);

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Invoke(Vector128<byte> source)
        => Vector128.ShuffleNative(source, CreateLaneMask());

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<byte> Invoke(Vector256<byte> source)

        // Each 128-bit lane uses the same indices for its four pixels.
        => Vector256_.ShufflePerLane(source, CreateLaneMask());

    /// <inheritdoc />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<byte> Invoke(Vector512<byte> source)

        // All four 128-bit lanes use the same indices. No component crosses a pixel boundary.
        => Vector512_.ShufflePerLane(source, CreateLaneMask());

    /// <summary>
    /// Creates the indices that exchange Y and W in each XYZW pixel within one 128-bit lane.
    /// </summary>
    /// <returns>The pixel-local byte shuffle indices.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> CreateLaneMask()

        // Indices 0, 3, 2, 1 select XWZY for the first pixel.
        // Offsets 4, 8 and 12 apply the same order to the other three pixels.
        => Vector128.Create((byte)0, 3, 2, 1, 4, 7, 6, 5, 8, 11, 10, 9, 12, 15, 14, 13);
}
