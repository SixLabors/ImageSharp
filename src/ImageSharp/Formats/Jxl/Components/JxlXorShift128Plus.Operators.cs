// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.Formats.Jxl.Components;

/// <content>
/// Contains the xorshift128+ step for one generator and for vectors of independent generators.
/// </content>
internal partial struct JxlXorShift128Plus
{
    /// <summary>
    /// Advances xorshift128+ generators by one step and returns their outputs.
    /// </summary>
    /// <remarks>
    /// Each 64-bit lane is one independent generator. Lane <c>i</c> of <c>state0</c> and lane <c>i</c> of <c>state1</c> are the
    /// two state words of generator <c>i</c>. The vector forms step 2, 4 or 8 generators at the same time. Each lane gets the same
    /// result as the scalar form. The shifts are logical, and the sum wraps to 64 bits.
    /// </remarks>
    internal readonly struct StepOperator
    {
        /// <summary>
        /// Advances one generator.
        /// </summary>
        /// <param name="state0">The first state word. On return, it holds the old second state word.</param>
        /// <param name="state1">The second state word. On return, it holds the new mixed state word.</param>
        /// <returns>The sum of the two state words before the step.</returns>
        public static ulong Invoke(ref ulong state0, ref ulong state1)
        {
            ulong s1 = state0;
            ulong s0 = state1;
            ulong result = s1 + s0;
            state0 = s0;
            s1 ^= s1 << 23;
            state1 = s1 ^ s0 ^ (s1 >> 18) ^ (s0 >> 5);
            return result;
        }

        /// <summary>
        /// Advances two generators.
        /// </summary>
        /// <param name="state0">The first state words. On return, they hold the old second state words.</param>
        /// <param name="state1">The second state words. On return, they hold the new mixed state words.</param>
        /// <returns>The sums of the two state words of each generator before the step.</returns>
        public static Vector128<ulong> Invoke(ref Vector128<ulong> state0, ref Vector128<ulong> state1)
        {
            Vector128<ulong> s1 = state0;
            Vector128<ulong> s0 = state1;
            Vector128<ulong> result = s1 + s0;
            state0 = s0;
            s1 ^= Vector128.ShiftLeft(s1, 23);
            state1 = s1 ^ s0 ^ Vector128.ShiftRightLogical(s1, 18) ^ Vector128.ShiftRightLogical(s0, 5);
            return result;
        }

        /// <summary>
        /// Advances four generators.
        /// </summary>
        /// <param name="state0">The first state words. On return, they hold the old second state words.</param>
        /// <param name="state1">The second state words. On return, they hold the new mixed state words.</param>
        /// <returns>The sums of the two state words of each generator before the step.</returns>
        public static Vector256<ulong> Invoke(ref Vector256<ulong> state0, ref Vector256<ulong> state1)
        {
            Vector256<ulong> s1 = state0;
            Vector256<ulong> s0 = state1;
            Vector256<ulong> result = s1 + s0;
            state0 = s0;
            s1 ^= Vector256.ShiftLeft(s1, 23);
            state1 = s1 ^ s0 ^ Vector256.ShiftRightLogical(s1, 18) ^ Vector256.ShiftRightLogical(s0, 5);
            return result;
        }

        /// <summary>
        /// Advances eight generators.
        /// </summary>
        /// <param name="state0">The first state words. On return, they hold the old second state words.</param>
        /// <param name="state1">The second state words. On return, they hold the new mixed state words.</param>
        /// <returns>The sums of the two state words of each generator before the step.</returns>
        public static Vector512<ulong> Invoke(ref Vector512<ulong> state0, ref Vector512<ulong> state1)
        {
            Vector512<ulong> s1 = state0;
            Vector512<ulong> s0 = state1;
            Vector512<ulong> result = s1 + s0;
            state0 = s0;
            s1 ^= Vector512.ShiftLeft(s1, 23);
            state1 = s1 ^ s0 ^ Vector512.ShiftRightLogical(s1, 18) ^ Vector512.ShiftRightLogical(s0, 5);
            return result;
        }
    }
}
