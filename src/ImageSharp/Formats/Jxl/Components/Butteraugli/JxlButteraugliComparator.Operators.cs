// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Butteraugli;

/// <content>
/// Defines the per-pixel operator contracts and the drivers that apply them to equally sized planes.
/// </content>
internal sealed partial class JxlButteraugliComparator
{
    /// <summary>
    /// Defines one per-pixel operation. The operation reads two inputs, and it reads and writes one target.
    /// </summary>
    /// <remarks>
    /// Each lane holds one pixel. Every overload applies the scalar formula to each lane, so all widths give the same results.
    /// The members are static, so the traversal calls them through the type argument. The traversal passes the prepared state
    /// of the operation to every call. An operation with prepared values is its own state. An operation without prepared values
    /// uses <see cref="EmptyState"/>.
    /// </remarks>
    /// <typeparam name="TState">The type of the prepared state of the operation.</typeparam>
    private interface IPlaneOperator<TState>
        where TState : struct
    {
        /// <summary>
        /// Applies the operation to one pixel.
        /// </summary>
        /// <param name="first">The value of the first input.</param>
        /// <param name="second">The value of the second input.</param>
        /// <param name="target">The value of the target. The operation reads and writes it.</param>
        /// <param name="state">The prepared state of the operation.</param>
        public static abstract void Invoke(float first, float second, ref float target, in TState state);

        /// <summary>
        /// Applies the operation to the pixels of one vector.
        /// </summary>
        /// <param name="first">The values of the first input.</param>
        /// <param name="second">The values of the second input.</param>
        /// <param name="target">The values of the target. The operation reads and writes them.</param>
        /// <param name="state">The prepared state of the operation.</param>
        public static abstract void Invoke(Vector128<float> first, Vector128<float> second, ref Vector128<float> target, in TState state);

        /// <inheritdoc cref="Invoke(Vector128{float}, Vector128{float}, ref Vector128{float}, in TState)"/>
        public static abstract void Invoke(Vector256<float> first, Vector256<float> second, ref Vector256<float> target, in TState state);

        /// <inheritdoc cref="Invoke(Vector128{float}, Vector128{float}, ref Vector128{float}, in TState)"/>
        public static abstract void Invoke(Vector512<float> first, Vector512<float> second, ref Vector512<float> target, in TState state);
    }

    /// <summary>
    /// Defines one per-pixel operation. The operation reads one input, and it reads and writes two targets.
    /// </summary>
    /// <remarks>
    /// Each lane holds one pixel. Every overload applies the scalar formula to each lane, so all widths give the same results.
    /// The members are static, so the traversal calls them through the type argument. The traversal passes the prepared state
    /// of the operation to every call. An operation with prepared values is its own state. An operation without prepared values
    /// uses <see cref="EmptyState"/>.
    /// </remarks>
    /// <typeparam name="TState">The type of the prepared state of the operation.</typeparam>
    private interface IPlanePairOperator<TState>
        where TState : struct
    {
        /// <summary>
        /// Applies the operation to one pixel.
        /// </summary>
        /// <param name="source">The value of the input.</param>
        /// <param name="first">The value of the first target. The operation reads and writes it.</param>
        /// <param name="second">The value of the second target. The operation reads and writes it.</param>
        /// <param name="state">The prepared state of the operation.</param>
        public static abstract void Invoke(float source, ref float first, ref float second, in TState state);

        /// <summary>
        /// Applies the operation to the pixels of one vector.
        /// </summary>
        /// <param name="source">The values of the input.</param>
        /// <param name="first">The values of the first target. The operation reads and writes them.</param>
        /// <param name="second">The values of the second target. The operation reads and writes them.</param>
        /// <param name="state">The prepared state of the operation.</param>
        public static abstract void Invoke(Vector128<float> source, ref Vector128<float> first, ref Vector128<float> second, in TState state);

        /// <inheritdoc cref="Invoke(Vector128{float}, ref Vector128{float}, ref Vector128{float}, in TState)"/>
        public static abstract void Invoke(Vector256<float> source, ref Vector256<float> first, ref Vector256<float> second, in TState state);

        /// <inheritdoc cref="Invoke(Vector128{float}, ref Vector128{float}, ref Vector128{float}, in TState)"/>
        public static abstract void Invoke(Vector512<float> source, ref Vector512<float> first, ref Vector512<float> second, in TState state);
    }

    /// <summary>
    /// Applies a per-pixel operator to every pixel of two inputs and one target with the widest supported SIMD width.
    /// </summary>
    /// <typeparam name="TOperator">The operation.</typeparam>
    /// <typeparam name="TState">The type of the prepared state of <typeparamref name="TOperator"/>.</typeparam>
    /// <param name="first">The first input.</param>
    /// <param name="second">The second input. It can be the target plane.</param>
    /// <param name="target">The target. It has the length of the inputs.</param>
    /// <param name="state">The prepared state of the operation, or the empty state.</param>
    private static void ApplyPlaneOperator<TOperator, TState>(ReadOnlySpan<float> first, ReadOnlySpan<float> second, Span<float> target, in TState state)
        where TOperator : struct, IPlaneOperator<TState>
        where TState : struct
    {
        // Copy the prepared state once. Stores to the target then cannot force the JIT to reload the state in each block.
        TState prepared = state;
        ref float firstValue = ref MemoryMarshal.GetReference(first);
        ref float secondValue = ref MemoryMarshal.GetReference(second);
        ref float targetValue = ref MemoryMarshal.GetReference(target);
        int length = target.Length;
        int i = 0;

        // Each lane owns one pixel. All loads of a block happen before its store, so an input can be the target plane.
        // Smaller widths continue from the first pixel that a wider width did not process.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = length.Vector512Count<float>();
            for (nuint block = 0; block < count; block++, i += Vector512<float>.Count)
            {
                Vector512<float> value = Vector512.LoadUnsafe(ref targetValue, (nuint)i);
                TOperator.Invoke(Vector512.LoadUnsafe(ref firstValue, (nuint)i), Vector512.LoadUnsafe(ref secondValue, (nuint)i), ref value, in prepared);
                value.StoreUnsafe(ref targetValue, (nuint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (length - i).Vector256Count<float>();
            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                Vector256<float> value = Vector256.LoadUnsafe(ref targetValue, (nuint)i);
                TOperator.Invoke(Vector256.LoadUnsafe(ref firstValue, (nuint)i), Vector256.LoadUnsafe(ref secondValue, (nuint)i), ref value, in prepared);
                value.StoreUnsafe(ref targetValue, (nuint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint count = (length - i).Vector128Count<float>();
            for (nuint block = 0; block < count; block++, i += Vector128<float>.Count)
            {
                Vector128<float> value = Vector128.LoadUnsafe(ref targetValue, (nuint)i);
                TOperator.Invoke(Vector128.LoadUnsafe(ref firstValue, (nuint)i), Vector128.LoadUnsafe(ref secondValue, (nuint)i), ref value, in prepared);
                value.StoreUnsafe(ref targetValue, (nuint)i);
            }
        }

        // The scalar remainder applies the same formula. It also handles all pixels when no SIMD width is accelerated.
        for (; i < length; i++)
        {
            TOperator.Invoke(
                Unsafe.Add(ref firstValue, (nuint)i),
                Unsafe.Add(ref secondValue, (nuint)i),
                ref Unsafe.Add(ref targetValue, (nuint)i),
                in prepared);
        }
    }

    /// <summary>
    /// Applies a per-pixel operator to every pixel of one input and two targets with the widest supported SIMD width.
    /// </summary>
    /// <typeparam name="TOperator">The operation.</typeparam>
    /// <typeparam name="TState">The type of the prepared state of <typeparamref name="TOperator"/>.</typeparam>
    /// <param name="source">The input. It can be one of the target planes.</param>
    /// <param name="first">The first target. It has the length of the input.</param>
    /// <param name="second">The second target. It has the length of the input.</param>
    /// <param name="state">The prepared state of the operation, or the empty state.</param>
    private static void ApplyPlanePairOperator<TOperator, TState>(ReadOnlySpan<float> source, Span<float> first, Span<float> second, in TState state)
        where TOperator : struct, IPlanePairOperator<TState>
        where TState : struct
    {
        // Copy the prepared state once. Stores to the targets then cannot force the JIT to reload the state in each block.
        TState prepared = state;
        ref float sourceValue = ref MemoryMarshal.GetReference(source);
        ref float firstValue = ref MemoryMarshal.GetReference(first);
        ref float secondValue = ref MemoryMarshal.GetReference(second);
        int length = first.Length;
        int i = 0;

        // Each lane owns one pixel. All loads of a block happen before its stores, so the input can be a target plane.
        // Smaller widths continue from the first pixel that a wider width did not process.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = length.Vector512Count<float>();
            for (nuint block = 0; block < count; block++, i += Vector512<float>.Count)
            {
                Vector512<float> input = Vector512.LoadUnsafe(ref sourceValue, (nuint)i);
                Vector512<float> a = Vector512.LoadUnsafe(ref firstValue, (nuint)i);
                Vector512<float> b = Vector512.LoadUnsafe(ref secondValue, (nuint)i);
                TOperator.Invoke(input, ref a, ref b, in prepared);
                a.StoreUnsafe(ref firstValue, (nuint)i);
                b.StoreUnsafe(ref secondValue, (nuint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (length - i).Vector256Count<float>();
            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                Vector256<float> input = Vector256.LoadUnsafe(ref sourceValue, (nuint)i);
                Vector256<float> a = Vector256.LoadUnsafe(ref firstValue, (nuint)i);
                Vector256<float> b = Vector256.LoadUnsafe(ref secondValue, (nuint)i);
                TOperator.Invoke(input, ref a, ref b, in prepared);
                a.StoreUnsafe(ref firstValue, (nuint)i);
                b.StoreUnsafe(ref secondValue, (nuint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint count = (length - i).Vector128Count<float>();
            for (nuint block = 0; block < count; block++, i += Vector128<float>.Count)
            {
                Vector128<float> input = Vector128.LoadUnsafe(ref sourceValue, (nuint)i);
                Vector128<float> a = Vector128.LoadUnsafe(ref firstValue, (nuint)i);
                Vector128<float> b = Vector128.LoadUnsafe(ref secondValue, (nuint)i);
                TOperator.Invoke(input, ref a, ref b, in prepared);
                a.StoreUnsafe(ref firstValue, (nuint)i);
                b.StoreUnsafe(ref secondValue, (nuint)i);
            }
        }

        // The scalar remainder applies the same formula. The loop reads the input first, because the input can alias a target.
        for (; i < length; i++)
        {
            float input = Unsafe.Add(ref sourceValue, (nuint)i);
            TOperator.Invoke(input, ref Unsafe.Add(ref firstValue, (nuint)i), ref Unsafe.Add(ref secondValue, (nuint)i), in prepared);
        }
    }
}
