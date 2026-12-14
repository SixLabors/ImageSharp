// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.Common.Helpers;

/// <summary>
/// Provides bulk SIMD operations that System.Numerics.Tensors does not supply.
/// </summary>
#pragma warning disable SA1649 // Match the existing Vector128_, Vector256_ and Vector512_ helper names.
internal static partial class TensorPrimitives_
#pragma warning restore SA1649 // File name should match first type name
{
    /// <summary>
    /// Defines scalar and SIMD forms of one component operation.
    /// </summary>
    /// <remarks>
    /// The operation treats every component independently. It does not interpret pixel layout or alpha.
    /// The members are static, so the traversal calls them through the type argument.
    /// The caller prepares the state of the operation one time and the traversal passes it to every call.
    /// An operation with fields is its own state.
    /// </remarks>
    /// <typeparam name="TState">The type of the prepared state of the operation.</typeparam>
    public interface IUnaryOperator<TState>
        where TState : allows ref struct
    {
        /// <summary>
        /// Transforms one component.
        /// </summary>
        /// <param name="value">The input component.</param>
        /// <param name="state">The prepared state of the operation.</param>
        /// <returns>The transformed component.</returns>
        public static abstract float Invoke(float value, in TState state);

        /// <summary>
        /// Transforms independent component values.
        /// </summary>
        /// <param name="value">The input components.</param>
        /// <param name="state">The prepared state of the operation.</param>
        /// <returns>The transformed components.</returns>
        public static abstract Vector128<float> Invoke(Vector128<float> value, in TState state);

        /// <inheritdoc cref="Invoke(Vector128{float}, in TState)"/>
        public static abstract Vector256<float> Invoke(Vector256<float> value, in TState state);

        /// <inheritdoc cref="Invoke(Vector128{float}, in TState)"/>
        public static abstract Vector512<float> Invoke(Vector512<float> value, in TState state);
    }

    /// <summary>
    /// Transforms independent components into equally sized output with the widest supported SIMD width.
    /// </summary>
    /// <typeparam name="TOperator">The operation.</typeparam>
    /// <typeparam name="TState">The type of the prepared state of <typeparamref name="TOperator"/>.</typeparam>
    /// <param name="source">The independent input components.</param>
    /// <param name="destination">The output, with capacity for every input component.</param>
    /// <param name="state">The prepared state of the operation.</param>
    /// <remarks>
    /// Input and output are disjoint or begin at the same address. Each complete register is loaded before its output is stored.
    /// To transform in place, pass the same span as the input and the output.
    /// </remarks>
    public static void Invoke<TOperator, TState>(ReadOnlySpan<float> source, Span<float> destination, in TState state)
        where TOperator : IUnaryOperator<TState>, allows ref struct
        where TState : allows ref struct
    {
        // Copy the prepared state once. Stores to the destination then cannot force the JIT to reload the state in each block.
        TState prepared = state;
        ref float input = ref MemoryMarshal.GetReference(source);
        ref float output = ref MemoryMarshal.GetReference(destination);
        int i = 0;

        if (Vector512.IsHardwareAccelerated)
        {
            nuint count = (source.Length - i).Vector512Count<float>();

            // Each lane owns one component. Smaller registers continue from the first unprocessed component.
            for (nuint block = 0; block < count; block++, i += Vector512<float>.Count)
            {
                Vector512<float> value = Vector512.LoadUnsafe(ref input, (uint)i);
                TOperator.Invoke(value, in prepared).StoreUnsafe(ref output, (uint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (source.Length - i).Vector256Count<float>();

            // Each lane owns one component. Smaller registers continue from the first unprocessed component.
            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                Vector256<float> value = Vector256.LoadUnsafe(ref input, (uint)i);
                TOperator.Invoke(value, in prepared).StoreUnsafe(ref output, (uint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint count = (source.Length - i).Vector128Count<float>();

            // Each lane owns one component. Smaller registers continue from the first unprocessed component.
            for (nuint block = 0; block < count; block++, i += Vector128<float>.Count)
            {
                Vector128<float> value = Vector128.LoadUnsafe(ref input, (uint)i);
                TOperator.Invoke(value, in prepared).StoreUnsafe(ref output, (uint)i);
            }
        }

        // The scalar remainder applies the same equation without reading or writing padding.
        for (; i < source.Length; i++)
        {
            Unsafe.Add(ref output, (uint)i) = TOperator.Invoke(Unsafe.Add(ref input, (uint)i), in prepared);
        }
    }
}
