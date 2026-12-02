// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Formats.Jpeg.Components;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;

internal static partial class JxlEpfSharpness
{
    /// <summary>
    /// Adds the terms of one sample row of 16 adjacent blocks to the block sums. Each register holds the same row of two blocks.
    /// </summary>
    /// <param name="original">The original plane of one component.</param>
    /// <param name="decoded">The reconstructed plane of the same component.</param>
    /// <param name="mask">The mask sample at the left edge of the first block, in row <paramref name="y"/>.</param>
    /// <param name="y">The sample row.</param>
    /// <param name="columnStart">The first sample column of the first block.</param>
    /// <param name="sums">The block sums. Lane j of the low half holds block 2j. Lane j of the high half holds block 2j + 1.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddBlockTerms(
        Buffer2D<float> original,
        Buffer2D<float> decoded,
        ref float mask,
        int y,
        int columnStart,
        ref Vector512<float> sums)
    {
        ref float source = ref Unsafe.Add(ref MemoryMarshal.GetReference(original.DangerousGetRowSpan(y)), (nuint)columnStart);
        ref float reconstructed = ref Unsafe.Add(ref MemoryMarshal.GetReference(decoded.DangerousGetRowSpan(y)), (nuint)columnStart);

        // Register k holds the terms of blocks 2k and 2k + 1, as the JPEG block operators hold the same row of two blocks. Thus the
        // low halves make one 8x8 matrix with block 2k in row k. The high halves make one with block 2k + 1 in row k.
        LoadTerms(ref mask, ref source, ref reconstructed, 0, out Vector512<float> v0);
        LoadTerms(ref mask, ref source, ref reconstructed, 16, out Vector512<float> v1);
        LoadTerms(ref mask, ref source, ref reconstructed, 32, out Vector512<float> v2);
        LoadTerms(ref mask, ref source, ref reconstructed, 48, out Vector512<float> v3);
        LoadTerms(ref mask, ref source, ref reconstructed, 64, out Vector512<float> v4);
        LoadTerms(ref mask, ref source, ref reconstructed, 80, out Vector512<float> v5);
        LoadTerms(ref mask, ref source, ref reconstructed, 96, out Vector512<float> v6);
        LoadTerms(ref mask, ref source, ref reconstructed, 112, out Vector512<float> v7);

        // After the transpose, register c holds the column c term of every block. The adds in column order give each lane the
        // scalar order of its block.
        Block8x8F.TransposeOperator.Invoke(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7);
        sums += v0;
        sums += v1;
        sums += v2;
        sums += v3;
        sums += v4;
        sums += v5;
        sums += v6;
        sums += v7;
    }

    /// <summary>
    /// Adds the terms of one sample row of 8 adjacent blocks to the block sums. Each register holds the row of one block.
    /// </summary>
    /// <param name="original">The original plane of one component.</param>
    /// <param name="decoded">The reconstructed plane of the same component.</param>
    /// <param name="mask">The mask sample at the left edge of the first block, in row <paramref name="y"/>.</param>
    /// <param name="y">The sample row.</param>
    /// <param name="columnStart">The first sample column of the first block.</param>
    /// <param name="sums">The block sums. Lane j holds block j.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddBlockTerms(
        Buffer2D<float> original,
        Buffer2D<float> decoded,
        ref float mask,
        int y,
        int columnStart,
        ref Vector256<float> sums)
    {
        ref float source = ref Unsafe.Add(ref MemoryMarshal.GetReference(original.DangerousGetRowSpan(y)), (nuint)columnStart);
        ref float reconstructed = ref Unsafe.Add(ref MemoryMarshal.GetReference(decoded.DangerousGetRowSpan(y)), (nuint)columnStart);

        // Register k holds the 8 terms of block k. The registers make one 8x8 matrix with block k in row k.
        LoadTerms(ref mask, ref source, ref reconstructed, 0, out Vector256<float> v0);
        LoadTerms(ref mask, ref source, ref reconstructed, 8, out Vector256<float> v1);
        LoadTerms(ref mask, ref source, ref reconstructed, 16, out Vector256<float> v2);
        LoadTerms(ref mask, ref source, ref reconstructed, 24, out Vector256<float> v3);
        LoadTerms(ref mask, ref source, ref reconstructed, 32, out Vector256<float> v4);
        LoadTerms(ref mask, ref source, ref reconstructed, 40, out Vector256<float> v5);
        LoadTerms(ref mask, ref source, ref reconstructed, 48, out Vector256<float> v6);
        LoadTerms(ref mask, ref source, ref reconstructed, 56, out Vector256<float> v7);

        // After the transpose, register c holds the column c term of every block.
        Block8x8F.TransposeOperator.Invoke(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7);
        sums += v0;
        sums += v1;
        sums += v2;
        sums += v3;
        sums += v4;
        sums += v5;
        sums += v6;
        sums += v7;
    }

    /// <summary>
    /// Adds the terms of one sample row of 8 adjacent blocks to the block sums. Each block row uses two registers.
    /// </summary>
    /// <param name="original">The original plane of one component.</param>
    /// <param name="decoded">The reconstructed plane of the same component.</param>
    /// <param name="mask">The mask sample at the left edge of the first block, in row <paramref name="y"/>.</param>
    /// <param name="y">The sample row.</param>
    /// <param name="columnStart">The first sample column of the first block.</param>
    /// <param name="left">The sums of blocks 0 to 3. Lane j holds block j.</param>
    /// <param name="right">The sums of blocks 4 to 7. Lane j holds block j + 4.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddBlockTerms(
        Buffer2D<float> original,
        Buffer2D<float> decoded,
        ref float mask,
        int y,
        int columnStart,
        ref Vector128<float> left,
        ref Vector128<float> right)
    {
        ref float source = ref Unsafe.Add(ref MemoryMarshal.GetReference(original.DangerousGetRowSpan(y)), (nuint)columnStart);
        ref float reconstructed = ref Unsafe.Add(ref MemoryMarshal.GetReference(decoded.DangerousGetRowSpan(y)), (nuint)columnStart);

        // As in the JPEG block operators, left k holds columns 0 to 3 and right k holds columns 4 to 7 of block k. The registers make
        // one 8x8 matrix with block k in row k.
        LoadTerms(ref mask, ref source, ref reconstructed, 0, out Vector128<float> left0);
        LoadTerms(ref mask, ref source, ref reconstructed, 8, out Vector128<float> left1);
        LoadTerms(ref mask, ref source, ref reconstructed, 16, out Vector128<float> left2);
        LoadTerms(ref mask, ref source, ref reconstructed, 24, out Vector128<float> left3);
        LoadTerms(ref mask, ref source, ref reconstructed, 32, out Vector128<float> left4);
        LoadTerms(ref mask, ref source, ref reconstructed, 40, out Vector128<float> left5);
        LoadTerms(ref mask, ref source, ref reconstructed, 48, out Vector128<float> left6);
        LoadTerms(ref mask, ref source, ref reconstructed, 56, out Vector128<float> left7);
        LoadTerms(ref mask, ref source, ref reconstructed, 4, out Vector128<float> right0);
        LoadTerms(ref mask, ref source, ref reconstructed, 12, out Vector128<float> right1);
        LoadTerms(ref mask, ref source, ref reconstructed, 20, out Vector128<float> right2);
        LoadTerms(ref mask, ref source, ref reconstructed, 28, out Vector128<float> right3);
        LoadTerms(ref mask, ref source, ref reconstructed, 36, out Vector128<float> right4);
        LoadTerms(ref mask, ref source, ref reconstructed, 44, out Vector128<float> right5);
        LoadTerms(ref mask, ref source, ref reconstructed, 52, out Vector128<float> right6);
        LoadTerms(ref mask, ref source, ref reconstructed, 60, out Vector128<float> right7);

        // After the transpose, left c holds the column c term of blocks 0 to 3. Right c holds the column c term of blocks 4 to 7.
        Block8x8F.TransposeOperator.Invoke(
            ref left0,
            ref left1,
            ref left2,
            ref left3,
            ref left4,
            ref left5,
            ref left6,
            ref left7,
            ref right0,
            ref right1,
            ref right2,
            ref right3,
            ref right4,
            ref right5,
            ref right6,
            ref right7);

        left += left0;
        left += left1;
        left += left2;
        left += left3;
        left += left4;
        left += left5;
        left += left6;
        left += left7;
        right += right0;
        right += right1;
        right += right2;
        right += right3;
        right += right4;
        right += right5;
        right += right6;
        right += right7;
    }

    /// <summary>
    /// Loads 16 adjacent samples of each plane and computes their terms.
    /// </summary>
    /// <param name="mask">The first mask sample of the row.</param>
    /// <param name="original">The first original sample of the row.</param>
    /// <param name="decoded">The first reconstructed sample of the row.</param>
    /// <param name="offset">The offset of the first loaded sample.</param>
    /// <param name="terms">The terms.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void LoadTerms(ref float mask, ref float original, ref float decoded, nuint offset, out Vector512<float> terms)
        => terms = BlockErrorTermOperator.Invoke(
            Vector512.LoadUnsafe(ref mask, offset),
            Vector512.LoadUnsafe(ref original, offset),
            Vector512.LoadUnsafe(ref decoded, offset));

    /// <summary>
    /// Loads 8 adjacent samples of each plane and computes their terms.
    /// </summary>
    /// <param name="mask">The first mask sample of the row.</param>
    /// <param name="original">The first original sample of the row.</param>
    /// <param name="decoded">The first reconstructed sample of the row.</param>
    /// <param name="offset">The offset of the first loaded sample.</param>
    /// <param name="terms">The terms.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void LoadTerms(ref float mask, ref float original, ref float decoded, nuint offset, out Vector256<float> terms)
        => terms = BlockErrorTermOperator.Invoke(
            Vector256.LoadUnsafe(ref mask, offset),
            Vector256.LoadUnsafe(ref original, offset),
            Vector256.LoadUnsafe(ref decoded, offset));

    /// <summary>
    /// Loads 4 adjacent samples of each plane and computes their terms.
    /// </summary>
    /// <param name="mask">The first mask sample of the row.</param>
    /// <param name="original">The first original sample of the row.</param>
    /// <param name="decoded">The first reconstructed sample of the row.</param>
    /// <param name="offset">The offset of the first loaded sample.</param>
    /// <param name="terms">The terms.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void LoadTerms(ref float mask, ref float original, ref float decoded, nuint offset, out Vector128<float> terms)
        => terms = BlockErrorTermOperator.Invoke(
            Vector128.LoadUnsafe(ref mask, offset),
            Vector128.LoadUnsafe(ref original, offset),
            Vector128.LoadUnsafe(ref decoded, offset));

    /// <summary>
    /// Computes the masked squared error term of one sample: mask * mask * d * d. d is the original minus the reconstructed sample.
    /// </summary>
    /// <remarks>
    /// The multiplies run from left to right and are not fused. Thus each vector lane gives the scalar term bit for bit.
    /// </remarks>
    private readonly struct BlockErrorTermOperator
    {
        /// <summary>
        /// Computes the term of one sample.
        /// </summary>
        /// <param name="mask">The mask sample.</param>
        /// <param name="original">The original sample.</param>
        /// <param name="decoded">The reconstructed sample.</param>
        /// <returns>The term.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Invoke(float mask, float original, float decoded)
        {
            float difference = original - decoded;
            return mask * mask * difference * difference;
        }

        /// <inheritdoc cref="Invoke(float, float, float)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(Vector128<float> mask, Vector128<float> original, Vector128<float> decoded)
        {
            Vector128<float> difference = original - decoded;
            return mask * mask * difference * difference;
        }

        /// <inheritdoc cref="Invoke(float, float, float)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<float> Invoke(Vector256<float> mask, Vector256<float> original, Vector256<float> decoded)
        {
            Vector256<float> difference = original - decoded;
            return mask * mask * difference * difference;
        }

        /// <inheritdoc cref="Invoke(float, float, float)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> Invoke(Vector512<float> mask, Vector512<float> original, Vector512<float> decoded)
        {
            Vector512<float> difference = original - decoded;
            return mask * mask * difference * difference;
        }
    }

    /// <summary>
    /// Compares the weighted error of one candidate with the best error so far, and keeps the candidate when its error is smaller.
    /// </summary>
    /// <remarks>
    /// A candidate replaces the best choice only when its weighted error is strictly less. Thus NaN and ties keep the earlier choice.
    /// The vector forms give the scalar choice in each lane.
    /// </remarks>
    private readonly struct SharpnessChoiceOperator
    {
        /// <summary>
        /// Compares one block error with the best error so far.
        /// </summary>
        /// <param name="error">The block error of the candidate.</param>
        /// <param name="multiplier">The multiplier of the candidate.</param>
        /// <param name="candidate">The sharpness of the candidate.</param>
        /// <param name="best">The smallest weighted error so far.</param>
        /// <param name="value">The sharpness of the smallest weighted error so far.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(float error, float multiplier, byte candidate, ref float best, ref int value)
        {
            float weighted = error * multiplier;
            if (weighted < best)
            {
                best = weighted;
                value = candidate;
            }
        }

        /// <inheritdoc cref="Invoke(float, float, byte, ref float, ref int)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector128<float> error, float multiplier, byte candidate, ref Vector128<float> best, ref Vector128<int> value)
        {
            Vector128<float> weighted = error * Vector128.Create(multiplier);
            Vector128<float> better = Vector128.LessThan(weighted, best);
            best = Vector128.ConditionalSelect(better, weighted, best);
            value = Vector128.ConditionalSelect(better.AsInt32(), Vector128.Create((int)candidate), value);
        }

        /// <inheritdoc cref="Invoke(float, float, byte, ref float, ref int)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector256<float> error, float multiplier, byte candidate, ref Vector256<float> best, ref Vector256<int> value)
        {
            Vector256<float> weighted = error * Vector256.Create(multiplier);
            Vector256<float> better = Vector256.LessThan(weighted, best);
            best = Vector256.ConditionalSelect(better, weighted, best);
            value = Vector256.ConditionalSelect(better.AsInt32(), Vector256.Create((int)candidate), value);
        }

        /// <inheritdoc cref="Invoke(float, float, byte, ref float, ref int)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(Vector512<float> error, float multiplier, byte candidate, ref Vector512<float> best, ref Vector512<int> value)
        {
            Vector512<float> weighted = error * Vector512.Create(multiplier);
            Vector512<float> better = Vector512.LessThan(weighted, best);
            best = Vector512.ConditionalSelect(better, weighted, best);
            value = Vector512.ConditionalSelect(better.AsInt32(), Vector512.Create((int)candidate), value);
        }
    }
}
