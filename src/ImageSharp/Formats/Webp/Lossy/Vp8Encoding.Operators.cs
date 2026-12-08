// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <content>
/// Contains the row operators that the 16x16 luma and 8x8 chroma intra predictors read and write a block with,
/// and the source row operators that the forward transform of two 4x4 blocks reads the source samples with.
/// </content>
internal static partial class Vp8Encoding
{
    /// <summary>
    /// Loads one source row of two 4x4 blocks for <see cref="FTransform2{TSource}"/>.
    /// </summary>
    /// <remarks>
    /// The two blocks are transformed against two predictions that are side by side: the second prediction starts
    /// 4 samples after the first. The source of the second block starts <see cref="SecondBlockOffset"/> samples after
    /// the source of the first block.
    /// </remarks>
    public interface ISourceRowOperator
    {
        /// <summary>
        /// Gets the offset of the source of the second block from the source of the first block.
        /// </summary>
        static abstract nuint SecondBlockOffset { get; }

        /// <summary>
        /// Loads one source row: byte lanes 0 to 3 hold the row of the first block, byte lanes 4 to 7 hold the row of
        /// the second block. The other lanes are not used.
        /// </summary>
        /// <param name="row">The first source sample of the row of the first block.</param>
        /// <returns>The row samples.</returns>
        static abstract Vector128<byte> Load(ref byte row);
    }

    /// <summary>
    /// Loads and stores one row of a prediction block in the low byte lanes of a vector.
    /// </summary>
    /// <remarks>
    /// A prediction block has <see cref="Size"/> rows of <see cref="Size"/> samples, with a row stride of
    /// <see cref="WebpConstants.Bps"/>. Each form reads or writes exactly the samples of one row. Thus a store does not
    /// change the block to the right, for example the V block next to the U block.
    /// </remarks>
    private interface IPredictionRowOperator
    {
        /// <summary>
        /// Gets the sample count of one row, which is also the row count of the block.
        /// </summary>
        static abstract int Size { get; }

        /// <summary>
        /// Loads the samples of one row to the low lanes. The other lanes are zero.
        /// </summary>
        /// <param name="row">The first sample of the row.</param>
        /// <returns>The row samples.</returns>
        static abstract Vector128<byte> Load(ref byte row);

        /// <summary>
        /// Stores the low lanes as the samples of one row. No other sample changes.
        /// </summary>
        /// <param name="row">The first sample of the row.</param>
        /// <param name="value">The row samples.</param>
        static abstract void Store(ref byte row, Vector128<byte> value);
    }

    /// <summary>
    /// Loads and stores rows of 8 samples: the low 64 bits of the vector. Chroma blocks use this form.
    /// </summary>
    private readonly struct Row8Operator : IPredictionRowOperator
    {
        /// <inheritdoc/>
        public static int Size => 8;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<byte> Load(ref byte row)
            => Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(ref row)).AsByte();

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Store(ref byte row, Vector128<byte> value)
            => Unsafe.WriteUnaligned(ref row, value.AsUInt64().ToScalar());
    }

    /// <summary>
    /// Loads and stores rows of 16 samples: the full vector. Luma blocks use this form.
    /// </summary>
    private readonly struct Row16Operator : IPredictionRowOperator
    {
        /// <inheritdoc/>
        public static int Size => 16;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<byte> Load(ref byte row)
            => Vector128.LoadUnsafe(ref row);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Store(ref byte row, Vector128<byte> value)
            => value.StoreUnsafe(ref row);
    }

    /// <summary>
    /// Reads the source of two adjacent 4x4 blocks: one row is 8 adjacent samples.
    /// The 16x16 luma and 8x8 chroma reconstructions transform the blocks of a macroblock in pairs with this form.
    /// </summary>
    public readonly struct AdjacentSourceOperator : ISourceRowOperator
    {
        /// <inheritdoc/>
        public static nuint SecondBlockOffset => 4;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<byte> Load(ref byte row)
            => Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<ulong>(ref row)).AsByte();
    }

    /// <summary>
    /// Reads the source of one 4x4 block two times: one row is the 4 samples of the block, repeated.
    /// The 4x4 luma mode search transforms one source block against two predictions with this form.
    /// </summary>
    public readonly struct RepeatedSourceOperator : ISourceRowOperator
    {
        /// <inheritdoc/>
        public static nuint SecondBlockOffset => 0;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<byte> Load(ref byte row)
            => Vector128.Create(Unsafe.ReadUnaligned<uint>(ref row)).AsByte();
    }
}
