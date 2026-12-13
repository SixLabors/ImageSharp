// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Advanced;

/// <content>
/// Utility methods for batched processing of pixel row intervals.
/// Parallel execution is optimized for image processing based on values defined
/// <see cref="ParallelExecutionSettings"/> or <see cref="Configuration"/>.
/// Using this class is preferred over direct usage of <see cref="Parallel"/> utility methods.
/// </content>
public static partial class ParallelRowIterator
{
    /// <summary>
    /// Adapts a single-row <see cref="IRowOperation"/> to <see cref="IRowIntervalOperation"/> so <c>IterateRows</c> shares the interval pipeline.
    /// </summary>
    /// <typeparam name="T">The row operation type.</typeparam>
    private readonly struct RowOperationAdapter<T> : IRowIntervalOperation
        where T : struct, IRowOperation
    {
        private readonly T operation;

        /// <summary>
        /// Initializes a new instance of the <see cref="RowOperationAdapter{T}"/> struct.
        /// </summary>
        /// <param name="operation">The single-row operation to invoke for each row in the interval.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public RowOperationAdapter(in T operation) => this.operation = operation;

        /// <inheritdoc />
        [MethodImpl(InliningOptions.ShortMethod)]
        public void Invoke(in RowInterval rows)
        {
            for (int y = rows.Min; y < rows.Max; y++)
            {
                // Skip the safety copy when invoking a potentially impure method on a readonly field.
                Unsafe.AsRef(in this.operation).Invoke(y);
            }
        }
    }

    /// <summary>
    /// Adapts a buffered single-row <see cref="IRowOperation{TBuffer}"/> to <see cref="IRowIntervalOperation{TBuffer}"/>
    /// so <c>IterateRows</c> shares the interval pipeline.
    /// </summary>
    /// <typeparam name="T">The row operation type.</typeparam>
    /// <typeparam name="TBuffer">The scratch buffer element type.</typeparam>
    private readonly struct RowOperationAdapter<T, TBuffer> : IRowIntervalOperation<TBuffer>
        where T : struct, IRowOperation<TBuffer>
        where TBuffer : unmanaged
    {
        private readonly T operation;

        /// <summary>
        /// Initializes a new instance of the <see cref="RowOperationAdapter{T, TBuffer}"/> struct.
        /// </summary>
        /// <param name="operation">The buffered single-row operation to invoke for each row in the interval.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public RowOperationAdapter(in T operation) => this.operation = operation;

        /// <inheritdoc />
        [MethodImpl(InliningOptions.ShortMethod)]
        public int GetRequiredBufferLength(Rectangle bounds) => Unsafe.AsRef(in this.operation).GetRequiredBufferLength(bounds);

        /// <inheritdoc />
        [MethodImpl(InliningOptions.ShortMethod)]
        public void Invoke(in RowInterval rows, Span<TBuffer> span)
        {
            for (int y = rows.Min; y < rows.Max; y++)
            {
                // Skip the safety copy when invoking a potentially impure method on a readonly field.
                Unsafe.AsRef(in this.operation).Invoke(y, span);
            }
        }
    }

    private readonly struct RowIntervalOperationWrapper<T>
        where T : struct, IRowIntervalOperation
    {
        private readonly int minY;
        private readonly int maxY;
        private readonly int stepY;
        private readonly T operation;

        [MethodImpl(InliningOptions.ShortMethod)]
        public RowIntervalOperationWrapper(
            int minY,
            int maxY,
            int stepY,
            in T operation)
        {
            this.minY = minY;
            this.maxY = maxY;
            this.stepY = stepY;
            this.operation = operation;
        }

        [MethodImpl(InliningOptions.ShortMethod)]
        public void Invoke(int i)
        {
            int yMin = this.minY + (i * this.stepY);

            if (yMin >= this.maxY)
            {
                return;
            }

            int yMax = Math.Min(yMin + this.stepY, this.maxY);
            RowInterval rows = new(yMin, yMax);

            // Skip the safety copy when invoking a potentially impure method on a readonly field
            Unsafe.AsRef(in this.operation).Invoke(in rows);
        }
    }

    private readonly struct RowIntervalOperationWrapper<T, TBuffer>
        where T : struct, IRowIntervalOperation<TBuffer>
        where TBuffer : unmanaged
    {
        private readonly int minY;
        private readonly int maxY;
        private readonly int stepY;
        private readonly int bufferLength;
        private readonly MemoryAllocator allocator;
        private readonly T operation;

        [MethodImpl(InliningOptions.ShortMethod)]
        public RowIntervalOperationWrapper(
            int minY,
            int maxY,
            int stepY,
            int bufferLength,
            MemoryAllocator allocator,
            in T operation)
        {
            this.minY = minY;
            this.maxY = maxY;
            this.stepY = stepY;
            this.bufferLength = bufferLength;
            this.allocator = allocator;
            this.operation = operation;
        }

        [MethodImpl(InliningOptions.ShortMethod)]
        public void Invoke(int i)
        {
            int yMin = this.minY + (i * this.stepY);

            if (yMin >= this.maxY)
            {
                return;
            }

            int yMax = Math.Min(yMin + this.stepY, this.maxY);
            RowInterval rows = new(yMin, yMax);

            using IMemoryOwner<TBuffer> buffer = this.allocator.Allocate<TBuffer>(this.bufferLength);

            Unsafe.AsRef(in this.operation).Invoke(in rows, buffer.Memory.Span);
        }
    }
}
