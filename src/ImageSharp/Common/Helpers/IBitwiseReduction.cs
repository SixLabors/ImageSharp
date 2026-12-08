// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp;

/// <summary>
/// Defines an associative and commutative bitwise operation that reduces packed 32-bit values to one value.
/// </summary>
/// <remarks>
/// The operation must give the same result for any order and grouping of its operands.
/// <see cref="SimdUtils.Reduce{TReduction}(ReadOnlySpan{uint})"/> relies on this rule when it combines lanes and vectors.
/// </remarks>
internal interface IBitwiseReduction
{
    /// <summary>
    /// Gets the value that does not change an operand when the operation combines them.
    /// </summary>
    public static abstract uint Identity { get; }

    /// <summary>
    /// Combines two values.
    /// </summary>
    /// <param name="left">The first value.</param>
    /// <param name="right">The second value.</param>
    /// <returns>The combined value.</returns>
    public static abstract uint Invoke(uint left, uint right);

    /// <summary>
    /// Combines two 128-bit vectors lane by lane.
    /// </summary>
    /// <param name="left">The first vector.</param>
    /// <param name="right">The second vector.</param>
    /// <returns>The combined vector.</returns>
    public static abstract Vector128<uint> Invoke(Vector128<uint> left, Vector128<uint> right);

    /// <summary>
    /// Combines two 256-bit vectors lane by lane.
    /// </summary>
    /// <param name="left">The first vector.</param>
    /// <param name="right">The second vector.</param>
    /// <returns>The combined vector.</returns>
    public static abstract Vector256<uint> Invoke(Vector256<uint> left, Vector256<uint> right);

    /// <summary>
    /// Combines two 512-bit vectors lane by lane.
    /// </summary>
    /// <param name="left">The first vector.</param>
    /// <param name="right">The second vector.</param>
    /// <returns>The combined vector.</returns>
    public static abstract Vector512<uint> Invoke(Vector512<uint> left, Vector512<uint> right);
}

/// <summary>
/// Reduces values with bitwise AND. A bit of the result is set only when that bit is set in every value.
/// </summary>
internal readonly struct BitwiseAndReduction : IBitwiseReduction
{
    /// <inheritdoc/>
    public static uint Identity => uint.MaxValue;

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Invoke(uint left, uint right) => left & right;

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<uint> Invoke(Vector128<uint> left, Vector128<uint> right) => left & right;

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<uint> Invoke(Vector256<uint> left, Vector256<uint> right) => left & right;

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<uint> Invoke(Vector512<uint> left, Vector512<uint> right) => left & right;
}

/// <summary>
/// Reduces values with bitwise OR. A bit of the result is set when that bit is set in any value.
/// </summary>
internal readonly struct BitwiseOrReduction : IBitwiseReduction
{
    /// <inheritdoc/>
    public static uint Identity => 0;

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Invoke(uint left, uint right) => left | right;

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<uint> Invoke(Vector128<uint> left, Vector128<uint> right) => left | right;

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<uint> Invoke(Vector256<uint> left, Vector256<uint> right) => left | right;

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<uint> Invoke(Vector512<uint> left, Vector512<uint> right) => left | right;
}
