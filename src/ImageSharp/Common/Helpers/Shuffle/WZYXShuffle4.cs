// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.Common.Helpers.Shuffle;

/// <summary>
/// Reorders XYZW components to WZYX.
/// </summary>
internal readonly struct WZYXShuffle4 : IComponentShuffle<byte, uint>
{
    /// <inheritdoc />
    [MethodImpl(InliningOptions.ShortMethod)]
    public static uint Invoke(uint source)

        // From low to high, the packed bytes are X, Y, Z and W.
        // Reversing the bytes puts W in the low byte and X in the high byte. The middle bytes exchange positions.
        => BinaryPrimitives.ReverseEndianness(source);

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
    /// Creates the indices that reverse each XYZW pixel to WZYX within one 128-bit lane.
    /// </summary>
    /// <returns>The pixel-local byte shuffle indices.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> CreateLaneMask()

        // Indices 3, 2, 1, 0 select WZYX for the first pixel.
        // Offsets 4, 8 and 12 apply the same order to the other three pixels.
        => Vector128.Create((byte)3, 2, 1, 0, 7, 6, 5, 4, 11, 10, 9, 8, 15, 14, 13, 12);
}
