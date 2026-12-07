// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Formats.Jxl.Components.ColorConverters;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;

/// <summary>
/// Maps signed integers to unsigned entropy values and back, with the UnpackSigned mapping of ISO/IEC 18181-1.
/// </summary>
/// <remarks>
/// The mapping sends 0, -1, 1, -2, 2 to 0, 1, 2, 3, 4. The low bit holds the sign and the other bits hold the magnitude.
/// All arithmetic wraps in 32 bits, so <see cref="int.MinValue"/> maps to <see cref="uint.MaxValue"/> and back.
/// </remarks>
internal static class JxlSignedPacking
{
    /// <summary>
    /// Maps one signed value to its unsigned entropy value.
    /// </summary>
    /// <param name="value">The signed value.</param>
    /// <returns>The unsigned entropy value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint PackSigned(int value)
    {
        // The arithmetic shift gives zero for a positive value and all ones for a negative value. The exclusive or
        // with all ones gives -2 * value - 1, the odd value of a negative input.
        return (uint)((value << 1) ^ (value >> 31));
    }

    /// <summary>
    /// Maps signed values to their unsigned entropy values in 4 lanes.
    /// </summary>
    /// <param name="value">The signed values.</param>
    /// <returns>The unsigned entropy values. Each lane matches <see cref="PackSigned(int)"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<uint> PackSigned(Vector128<int> value) => ((value << 1) ^ (value >> 31)).AsUInt32();

    /// <summary>
    /// Maps signed values to their unsigned entropy values in 8 lanes.
    /// </summary>
    /// <param name="value">The signed values.</param>
    /// <returns>The unsigned entropy values. Each lane matches <see cref="PackSigned(int)"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<uint> PackSigned(Vector256<int> value) => ((value << 1) ^ (value >> 31)).AsUInt32();

    /// <summary>
    /// Maps signed values to their unsigned entropy values in 16 lanes.
    /// </summary>
    /// <param name="value">The signed values.</param>
    /// <returns>The unsigned entropy values. Each lane matches <see cref="PackSigned(int)"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<uint> PackSigned(Vector512<int> value) => ((value << 1) ^ (value >> 31)).AsUInt32();

    /// <summary>
    /// Maps one unsigned entropy value to its signed value.
    /// </summary>
    /// <param name="value">The unsigned entropy value.</param>
    /// <returns>The signed value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int UnpackSigned(uint value)
    {
        // -(value & 1) is zero for an even value and all ones for an odd value. The exclusive or with all ones
        // gives -(value >> 1) - 1, the negative value of an odd input.
        return (int)(value >> 1) ^ -(int)(value & 1);
    }

    /// <summary>
    /// Maps signed values to their unsigned entropy values for
    /// <see cref="JxlSampleConverter.Encode{TSource, TDestination, TOperator, TState}(ReadOnlySpan{TSource}, Span{TDestination}, in TState)"/>.
    /// </summary>
    /// <remarks>
    /// Each int lane gives the uint lane at the same position. Each lane matches <see cref="PackSigned(int)"/>.
    /// </remarks>
    public readonly struct PackOperator : JxlSampleConverter.IConversionOperator<int, uint, EmptyState>
    {
        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint Invoke(int value, in EmptyState state) => PackSigned(value);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<uint> Invoke(Vector128<int> value, in EmptyState state) => PackSigned(value);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<uint> Invoke(Vector256<int> value, in EmptyState state) => PackSigned(value);

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<uint> Invoke(Vector512<int> value, in EmptyState state) => PackSigned(value);
    }
}
