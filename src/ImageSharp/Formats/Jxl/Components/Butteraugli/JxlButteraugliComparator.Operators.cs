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
    /// Defines one per-pixel operation with two read-only inputs and one target that is read and written.
    /// </summary>
    /// <remarks>
    /// Each lane holds one pixel. Every overload applies the scalar formula to each lane, so all widths give the same results.
    /// </remarks>
    private interface IPlaneOperator
    {
        /// <summary>
        /// Applies the operation to one pixel.
        /// </summary>
        /// <param name="first">The value of the first input.</param>
        /// <param name="second">The value of the second input.</param>
        /// <param name="target">The value of the target. It is read and written.</param>
        public void Invoke(float first, float second, ref float target);

        /// <summary>
        /// Applies the operation to the pixels of one vector.
        /// </summary>
        /// <param name="first">The values of the first input.</param>
        /// <param name="second">The values of the second input.</param>
        /// <param name="target">The values of the target. They are read and written.</param>
        public void Invoke(Vector128<float> first, Vector128<float> second, ref Vector128<float> target);

        /// <inheritdoc cref="Invoke(Vector128{float}, Vector128{float}, ref Vector128{float})"/>
        public void Invoke(Vector256<float> first, Vector256<float> second, ref Vector256<float> target);

        /// <inheritdoc cref="Invoke(Vector128{float}, Vector128{float}, ref Vector128{float})"/>
        public void Invoke(Vector512<float> first, Vector512<float> second, ref Vector512<float> target);
    }

    /// <summary>
    /// Defines one per-pixel operation with one read-only input and two targets that are read and written.
    /// </summary>
    /// <remarks>
    /// Each lane holds one pixel. Every overload applies the scalar formula to each lane, so all widths give the same results.
    /// </remarks>
    private interface IPlanePairOperator
    {
        /// <summary>
        /// Applies the operation to one pixel.
        /// </summary>
        /// <param name="source">The value of the input.</param>
        /// <param name="first">The value of the first target. It is read and written.</param>
        /// <param name="second">The value of the second target. It is read and written.</param>
        public void Invoke(float source, ref float first, ref float second);

        /// <summary>
        /// Applies the operation to the pixels of one vector.
        /// </summary>
        /// <param name="source">The values of the input.</param>
        /// <param name="first">The values of the first target. They are read and written.</param>
        /// <param name="second">The values of the second target. They are read and written.</param>
        public void Invoke(Vector128<float> source, ref Vector128<float> first, ref Vector128<float> second);

        /// <inheritdoc cref="Invoke(Vector128{float}, ref Vector128{float}, ref Vector128{float})"/>
        public void Invoke(Vector256<float> source, ref Vector256<float> first, ref Vector256<float> second);

        /// <inheritdoc cref="Invoke(Vector128{float}, ref Vector128{float}, ref Vector128{float})"/>
        public void Invoke(Vector512<float> source, ref Vector512<float> first, ref Vector512<float> second);
    }

    /// <summary>
    /// Applies a per-pixel operator to every pixel of two inputs and one target with the widest supported SIMD width.
    /// </summary>
    /// <typeparam name="TOperator">The operation.</typeparam>
    /// <param name="first">The first input.</param>
    /// <param name="second">The second input. It can be the target plane.</param>
    /// <param name="target">The target. It has the length of the inputs.</param>
    /// <param name="operation">The operation, with the constants set before the traversal.</param>
    private static void ApplyPlaneOperator<TOperator>(ReadOnlySpan<float> first, ReadOnlySpan<float> second, Span<float> target, TOperator operation)
        where TOperator : struct, IPlaneOperator
    {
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
                operation.Invoke(Vector512.LoadUnsafe(ref firstValue, (nuint)i), Vector512.LoadUnsafe(ref secondValue, (nuint)i), ref value);
                value.StoreUnsafe(ref targetValue, (nuint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint count = (length - i).Vector256Count<float>();
            for (nuint block = 0; block < count; block++, i += Vector256<float>.Count)
            {
                Vector256<float> value = Vector256.LoadUnsafe(ref targetValue, (nuint)i);
                operation.Invoke(Vector256.LoadUnsafe(ref firstValue, (nuint)i), Vector256.LoadUnsafe(ref secondValue, (nuint)i), ref value);
                value.StoreUnsafe(ref targetValue, (nuint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint count = (length - i).Vector128Count<float>();
            for (nuint block = 0; block < count; block++, i += Vector128<float>.Count)
            {
                Vector128<float> value = Vector128.LoadUnsafe(ref targetValue, (nuint)i);
                operation.Invoke(Vector128.LoadUnsafe(ref firstValue, (nuint)i), Vector128.LoadUnsafe(ref secondValue, (nuint)i), ref value);
                value.StoreUnsafe(ref targetValue, (nuint)i);
            }
        }

        // The scalar remainder applies the same formula. It also handles all pixels when no SIMD width is accelerated.
        for (; i < length; i++)
        {
            operation.Invoke(Unsafe.Add(ref firstValue, (nuint)i), Unsafe.Add(ref secondValue, (nuint)i), ref Unsafe.Add(ref targetValue, (nuint)i));
        }
    }

    /// <summary>
    /// Applies a per-pixel operator to every pixel of one input and two targets with the widest supported SIMD width.
    /// </summary>
    /// <typeparam name="TOperator">The operation.</typeparam>
    /// <param name="source">The input. It can be one of the target planes.</param>
    /// <param name="first">The first target. It has the length of the input.</param>
    /// <param name="second">The second target. It has the length of the input.</param>
    /// <param name="operation">The operation, with the constants set before the traversal.</param>
    private static void ApplyPlanePairOperator<TOperator>(ReadOnlySpan<float> source, Span<float> first, Span<float> second, TOperator operation)
        where TOperator : struct, IPlanePairOperator
    {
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
                operation.Invoke(input, ref a, ref b);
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
                operation.Invoke(input, ref a, ref b);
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
                operation.Invoke(input, ref a, ref b);
                a.StoreUnsafe(ref firstValue, (nuint)i);
                b.StoreUnsafe(ref secondValue, (nuint)i);
            }
        }

        // The scalar remainder applies the same formula. The input is read first, because it can alias a target.
        for (; i < length; i++)
        {
            float input = Unsafe.Add(ref sourceValue, (nuint)i);
            operation.Invoke(input, ref Unsafe.Add(ref firstValue, (nuint)i), ref Unsafe.Add(ref secondValue, (nuint)i));
        }
    }
}
