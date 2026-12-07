// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp;

/// <content>
/// Reduces spans of packed values to one value with a bitwise operation.
/// </content>
internal static partial class SimdUtils
{
    /// <summary>
    /// Reduces packed 32-bit values to one value with a bitwise operation.
    /// </summary>
    /// <typeparam name="TReduction">The bitwise operation.</typeparam>
    /// <param name="source">The values to reduce.</param>
    /// <returns>
    /// The combination of all values. An empty span gives <see cref="IBitwiseReduction.Identity"/>.
    /// </returns>
    public static uint Reduce<TReduction>(ReadOnlySpan<uint> source)
        where TReduction : struct, IBitwiseReduction
    {
        ref uint sourceBase = ref MemoryMarshal.GetReference(source);
        nuint length = (uint)source.Length;
        nuint i = 0;

        // One running total flows down the widths. Each width folds its upper half into its lower half to give the
        // next narrower total. Thus a span that is not a multiple of the widest register keeps a vectorized tail.
        // The operation is associative and commutative, so the lane order of the folds does not change the result.
        // Vector512 acceleration implies Vector256 acceleration, and Vector256 implies Vector128, so each fold
        // result goes to a loop that runs.
        uint total = TReduction.Identity;
        Vector256<uint> total256 = Vector256.Create(TReduction.Identity);
        Vector128<uint> total128 = Vector128.Create(TReduction.Identity);

        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<uint> total512 = Vector512.Create(TReduction.Identity);
            nuint count = (uint)Vector512<uint>.Count;

            // Four loads combine in a tree before they reach the running total. The loop-carried chain thus has one
            // operation for each four vectors, so the loads, not the operation latency, limit the loop.
            for (; i + (count * 4) <= length; i += count * 4)
            {
                ref uint block = ref Unsafe.Add(ref sourceBase, i);
                Vector512<uint> first = TReduction.Invoke(Vector512.LoadUnsafe(ref block), Vector512.LoadUnsafe(ref block, count));
                Vector512<uint> second = TReduction.Invoke(Vector512.LoadUnsafe(ref block, count * 2), Vector512.LoadUnsafe(ref block, count * 3));
                total512 = TReduction.Invoke(total512, TReduction.Invoke(first, second));
            }

            for (; i + count <= length; i += count)
            {
                total512 = TReduction.Invoke(total512, Vector512.LoadUnsafe(ref sourceBase, i));
            }

            total256 = TReduction.Invoke(total512.GetLower(), total512.GetUpper());
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (uint)Vector256<uint>.Count;

            // The same tree as the 512-bit loop.
            for (; i + (count * 4) <= length; i += count * 4)
            {
                ref uint block = ref Unsafe.Add(ref sourceBase, i);
                Vector256<uint> first = TReduction.Invoke(Vector256.LoadUnsafe(ref block), Vector256.LoadUnsafe(ref block, count));
                Vector256<uint> second = TReduction.Invoke(Vector256.LoadUnsafe(ref block, count * 2), Vector256.LoadUnsafe(ref block, count * 3));
                total256 = TReduction.Invoke(total256, TReduction.Invoke(first, second));
            }

            for (; i + count <= length; i += count)
            {
                total256 = TReduction.Invoke(total256, Vector256.LoadUnsafe(ref sourceBase, i));
            }

            total128 = TReduction.Invoke(total256.GetLower(), total256.GetUpper());
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint count = (uint)Vector128<uint>.Count;

            // The same tree as the 512-bit loop.
            for (; i + (count * 4) <= length; i += count * 4)
            {
                ref uint block = ref Unsafe.Add(ref sourceBase, i);
                Vector128<uint> first = TReduction.Invoke(Vector128.LoadUnsafe(ref block), Vector128.LoadUnsafe(ref block, count));
                Vector128<uint> second = TReduction.Invoke(Vector128.LoadUnsafe(ref block, count * 2), Vector128.LoadUnsafe(ref block, count * 3));
                total128 = TReduction.Invoke(total128, TReduction.Invoke(first, second));
            }

            for (; i + count <= length; i += count)
            {
                total128 = TReduction.Invoke(total128, Vector128.LoadUnsafe(ref sourceBase, i));
            }

            // Lanes 0 and 1 combine with lanes 2 and 3, then the two remaining lanes combine.
            Vector128<uint> pairs = TReduction.Invoke(total128, Vector128.Shuffle(total128, Vector128.Create(2u, 3, 0, 1)));
            total = TReduction.Invoke(pairs.ToScalar(), pairs.GetElement(1));
        }

        for (; i < length; i++)
        {
            total = TReduction.Invoke(total, Unsafe.Add(ref sourceBase, i));
        }

        return total;
    }
}
