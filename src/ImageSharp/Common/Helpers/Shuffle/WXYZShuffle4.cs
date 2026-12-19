// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.Common.Helpers.Shuffle;

/// <summary>
/// Reorders XYZW components to WXYZ.
/// </summary>
internal readonly struct WXYZShuffle4 : IComponentShuffle<byte, uint>
{
    /// <inheritdoc />
    [MethodImpl(InliningOptions.ShortMethod)]
    public static uint Invoke(uint source)

        // From low to high, the packed bytes are X, Y, Z and W.
        // A left rotation by eight bits moves W into the low byte and shifts X, Y and Z up one byte.
        => BitOperations.RotateLeft(source, 8);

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
    /// Creates the indices that rotate each XYZW pixel to WXYZ within one 128-bit lane.
    /// </summary>
    /// <returns>The pixel-local byte shuffle indices.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> CreateLaneMask()

        // Indices 3, 0, 1, 2 select WXYZ for the first pixel.
        // Offsets 4, 8 and 12 apply the same order to the other three pixels.
        => Vector128.Create((byte)3, 0, 1, 2, 7, 4, 5, 6, 11, 8, 9, 10, 15, 12, 13, 14);
}
