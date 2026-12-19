// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.Common.Helpers.Shuffle;

/// <summary>
/// Reorders XYZW components to YZWX.
/// </summary>
internal readonly struct YZWXShuffle4 : IComponentShuffle<byte, uint>
{
    /// <inheritdoc />
    [MethodImpl(InliningOptions.ShortMethod)]
    public static uint Invoke(uint source)

        // From low to high, the packed bytes are X, Y, Z and W.
        // A right rotation by eight bits moves X into the high byte and shifts Y, Z and W down one byte.
        => BitOperations.RotateRight(source, 8);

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
    /// Creates the indices that rotate each XYZW pixel to YZWX within one 128-bit lane.
    /// </summary>
    /// <returns>The pixel-local byte shuffle indices.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> CreateLaneMask()

        // Indices 1, 2, 3, 0 select YZWX for the first pixel.
        // Offsets 4, 8 and 12 apply the same order to the other three pixels.
        => Vector128.Create((byte)1, 2, 3, 0, 5, 6, 7, 4, 9, 10, 11, 8, 13, 14, 15, 12);
}
