// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics.Tensors;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;

/// <summary>
/// Selects the edge-preserving filter (EPF) iteration count and the EPF sharpness of each block, as the libjxl encoder does.
/// </summary>
/// <remarks>
/// The dynamic sharpness search decodes the frame once for each sharpness candidate. The caller does that reconstruction.
/// This type computes the block errors of each reconstruction and selects the sharpness of each block from them.
/// </remarks>
internal static class JxlEpfSharpness
{
    /// <summary>
    /// The sharpness of each block when the dynamic search does not run.
    /// </summary>
    public const int DefaultSharpness = 4;

    /// <summary>
    /// The lowest effort that searches the sharpness of each block. libjxl searches at speed tier Wombat (effort 6) and slower tiers.
    /// </summary>
    private const int MinimumDynamicEffort = 6;

    /// <summary>
    /// The lowest distance that searches the sharpness of each block.
    /// </summary>
    private const float MinimumDynamicDistance = .5F;

    /// <summary>
    /// Above this distance, the search uses the sharpness candidates 0 and 4. At or below it, the candidates are 0, 2 and 7.
    /// </summary>
    private const float CoarseCandidateDistance = 4.5F;

    /// <summary>
    /// The width and height of one block in samples.
    /// </summary>
    private const int BlockDimension = 8;

    /// <summary>
    /// The error weight of the X component.
    /// </summary>
    private const float XErrorWeight = 12.339445295782363F;

    /// <summary>
    /// The error weight of the Y component.
    /// </summary>
    private const float YErrorWeight = 1F;

    /// <summary>
    /// The error weight of the B component.
    /// </summary>
    private const float BErrorWeight = .2F;

    /// <summary>
    /// Gets the sharpness candidates above a distance of 4.5.
    /// </summary>
    private static ReadOnlySpan<byte> CoarseCandidates => [0, 4];

    /// <summary>
    /// Gets the sharpness candidates at a distance of 4.5 or less.
    /// </summary>
    private static ReadOnlySpan<byte> FineCandidates => [0, 2, 7];

    /// <summary>
    /// Gets the EPF iteration count of a VarDCT frame.
    /// </summary>
    /// <remarks>
    /// libjxl adds one iteration for each distance threshold 0.7, 1.5 and 4 that the distance reaches. The effort does not
    /// change the count. Modular frames use zero iterations. The decoding speed tier has its default value zero here.
    /// </remarks>
    /// <param name="distance">The positive perceptual distance of the frame.</param>
    /// <returns>The iteration count, from 0 to 3.</returns>
    public static int GetIterations(float distance)
    {
        int iterations = distance >= .7F ? 1 : 0;
        iterations += distance >= 1.5F ? 1 : 0;
        iterations += distance >= 4F ? 1 : 0;
        return iterations;
    }

    /// <summary>
    /// Gets a value indicating whether the encoder searches the sharpness of each block.
    /// </summary>
    /// <remarks>
    /// libjxl searches at effort 6 and higher, when the distance is at least 0.5 and the frame uses EPF. Otherwise every block
    /// uses <see cref="DefaultSharpness"/>.
    /// </remarks>
    /// <param name="effort">The encoding effort, from 1 to 10.</param>
    /// <param name="distance">The positive perceptual distance of the frame.</param>
    /// <param name="iterations">The EPF iteration count of the frame.</param>
    /// <returns><see langword="true"/> when the encoder runs the dynamic sharpness search.</returns>
    public static bool UsesDynamicSharpness(int effort, float distance, int iterations)
        => effort >= MinimumDynamicEffort && distance >= MinimumDynamicDistance && iterations > 0;

    /// <summary>
    /// Gets the sharpness candidates of the dynamic search, in ascending order. The first candidate is always zero.
    /// </summary>
    /// <param name="distance">The positive perceptual distance of the frame.</param>
    /// <returns>The candidates. The caller reconstructs the frame once with each candidate on every block.</returns>
    public static ReadOnlySpan<byte> GetCandidates(float distance) => distance > CoarseCandidateDistance ? CoarseCandidates : FineCandidates;

    /// <summary>
    /// Computes the masked and weighted squared error of each block between the original and a reconstructed frame.
    /// </summary>
    /// <remarks>
    /// The error of a block is the sum over its samples of mask^2 * (12.339 * dX^2 + dY^2 + 0.2 * dB^2), where d is the
    /// difference of the original and the reconstructed XYB sample. Blocks at the right and bottom edges count only their
    /// samples inside the frame. libjxl sums each component over the block first and weights the three sums after that.
    /// This method weights each sample first. The two sums are equal except for single-precision rounding.
    /// </remarks>
    /// <param name="original">The X, Y and B planes before inverse Gaborish, at least the frame size.</param>
    /// <param name="decoded">The X, Y and B planes of the reconstruction, at least the frame size.</param>
    /// <param name="mask">The per-sample quantization mask of the initial quantization field, at least the frame size.</param>
    /// <param name="size">The frame size in samples.</param>
    /// <param name="errors">The block errors, one sample for each block of the frame.</param>
    /// <param name="allocator">The allocator for the column accumulator of one block row.</param>
    public static void ComputeBlockErrors(
        ReadOnlySpan<Buffer2D<float>> original,
        ReadOnlySpan<Buffer2D<float>> decoded,
        Buffer2D<float> mask,
        Size size,
        Buffer2D<float> errors,
        MemoryAllocator allocator)
    {
        int width = size.Width;
        int blockColumns = (width + BlockDimension - 1) / BlockDimension;

        // The accumulator holds the error sum of each column over the rows of one block row.
        // The vertical sum is a lane-parallel add at every width. Only the final 8-column sums are horizontal.
        using IMemoryOwner<float> columnOwner = allocator.Allocate<float>(width);
        Span<float> columns = columnOwner.Memory.Span;
        ref float sums = ref MemoryMarshal.GetReference(columns);
        for (int blockY = 0; blockY * BlockDimension < size.Height; blockY++)
        {
            columns.Clear();
            int rowEnd = Math.Min((blockY + 1) * BlockDimension, size.Height);
            for (int y = blockY * BlockDimension; y < rowEnd; y++)
            {
                ref float originalX = ref MemoryMarshal.GetReference(original[0].DangerousGetRowSpan(y));
                ref float originalY = ref MemoryMarshal.GetReference(original[1].DangerousGetRowSpan(y));
                ref float originalB = ref MemoryMarshal.GetReference(original[2].DangerousGetRowSpan(y));
                ref float decodedX = ref MemoryMarshal.GetReference(decoded[0].DangerousGetRowSpan(y));
                ref float decodedY = ref MemoryMarshal.GetReference(decoded[1].DangerousGetRowSpan(y));
                ref float decodedB = ref MemoryMarshal.GetReference(decoded[2].DangerousGetRowSpan(y));
                ref float maskRow = ref MemoryMarshal.GetReference(mask.DangerousGetRowSpan(y));
                int x = 0;

                // Lane i holds column x+i. Each lane computes the weighted error of its sample and adds it to its column sum.
                // The scalar remainder uses the same operations in the same order.
                if (Vector512.IsHardwareAccelerated)
                {
                    nuint count = width.Vector512Count<float>();
                    for (nuint block = 0; block < count; block++, x += Vector512<float>.Count)
                    {
                        nuint position = (nuint)x;
                        Vector512<float> differenceX = Vector512.LoadUnsafe(ref originalX, position) - Vector512.LoadUnsafe(ref decodedX, position);
                        Vector512<float> differenceY = Vector512.LoadUnsafe(ref originalY, position) - Vector512.LoadUnsafe(ref decodedY, position);
                        Vector512<float> differenceB = Vector512.LoadUnsafe(ref originalB, position) - Vector512.LoadUnsafe(ref decodedB, position);
                        Vector512<float> maskValue = Vector512.LoadUnsafe(ref maskRow, position);
                        Vector512<float> error = (Vector512.Create(XErrorWeight) * differenceX * differenceX)
                            + (Vector512.Create(YErrorWeight) * differenceY * differenceY)
                            + (Vector512.Create(BErrorWeight) * differenceB * differenceB);

                        (Vector512.LoadUnsafe(ref sums, position) + (maskValue * maskValue * error)).StoreUnsafe(ref sums, position);
                    }
                }

                if (Vector256.IsHardwareAccelerated)
                {
                    nuint count = (width - x).Vector256Count<float>();
                    for (nuint block = 0; block < count; block++, x += Vector256<float>.Count)
                    {
                        nuint position = (nuint)x;
                        Vector256<float> differenceX = Vector256.LoadUnsafe(ref originalX, position) - Vector256.LoadUnsafe(ref decodedX, position);
                        Vector256<float> differenceY = Vector256.LoadUnsafe(ref originalY, position) - Vector256.LoadUnsafe(ref decodedY, position);
                        Vector256<float> differenceB = Vector256.LoadUnsafe(ref originalB, position) - Vector256.LoadUnsafe(ref decodedB, position);
                        Vector256<float> maskValue = Vector256.LoadUnsafe(ref maskRow, position);
                        Vector256<float> error = (Vector256.Create(XErrorWeight) * differenceX * differenceX)
                            + (Vector256.Create(YErrorWeight) * differenceY * differenceY)
                            + (Vector256.Create(BErrorWeight) * differenceB * differenceB);

                        (Vector256.LoadUnsafe(ref sums, position) + (maskValue * maskValue * error)).StoreUnsafe(ref sums, position);
                    }
                }

                if (Vector128.IsHardwareAccelerated)
                {
                    nuint count = (width - x).Vector128Count<float>();
                    for (nuint block = 0; block < count; block++, x += Vector128<float>.Count)
                    {
                        nuint position = (nuint)x;
                        Vector128<float> differenceX = Vector128.LoadUnsafe(ref originalX, position) - Vector128.LoadUnsafe(ref decodedX, position);
                        Vector128<float> differenceY = Vector128.LoadUnsafe(ref originalY, position) - Vector128.LoadUnsafe(ref decodedY, position);
                        Vector128<float> differenceB = Vector128.LoadUnsafe(ref originalB, position) - Vector128.LoadUnsafe(ref decodedB, position);
                        Vector128<float> maskValue = Vector128.LoadUnsafe(ref maskRow, position);
                        Vector128<float> error = (Vector128.Create(XErrorWeight) * differenceX * differenceX)
                            + (Vector128.Create(YErrorWeight) * differenceY * differenceY)
                            + (Vector128.Create(BErrorWeight) * differenceB * differenceB);

                        (Vector128.LoadUnsafe(ref sums, position) + (maskValue * maskValue * error)).StoreUnsafe(ref sums, position);
                    }
                }

                for (; x < width; x++)
                {
                    nuint position = (nuint)x;
                    float differenceX = Unsafe.Add(ref originalX, position) - Unsafe.Add(ref decodedX, position);
                    float differenceY = Unsafe.Add(ref originalY, position) - Unsafe.Add(ref decodedY, position);
                    float differenceB = Unsafe.Add(ref originalB, position) - Unsafe.Add(ref decodedB, position);
                    float maskValue = Unsafe.Add(ref maskRow, position);
                    float error = (XErrorWeight * differenceX * differenceX)
                        + (YErrorWeight * differenceY * differenceY)
                        + (BErrorWeight * differenceB * differenceB);

                    Unsafe.Add(ref sums, position) += maskValue * maskValue * error;
                }
            }

            // Each block sums its column sums. The last block of a frame with a width that is not a multiple of 8 sums only
            // its columns inside the frame.
            Span<float> errorRow = errors.DangerousGetRowSpan(blockY);
            for (int blockX = 0; blockX < blockColumns; blockX++)
            {
                int start = blockX * BlockDimension;
                errorRow[blockX] = TensorPrimitives.Sum(columns.Slice(start, Math.Min(BlockDimension, width - start)));
            }
        }
    }

    /// <summary>
    /// Selects the EPF sharpness of each block from the block errors of the reconstructions with each candidate.
    /// </summary>
    /// <remarks>
    /// The selection is the libjxl result. For each block, the candidate with the smallest weighted error wins. The error of
    /// candidate zero (no smoothing) is multiplied by max(0.8597, 0.98017^min(distance, 5)), so zero wins more often. A tie keeps
    /// the earlier candidate. libjxl also counts the choices in neighbor contexts and adds a factor
    /// 1 / (1 + c * log1p(count / total)) for each context. That quotient is an integer division, and each count is less than
    /// its total, so the quotient is always zero and the factor is always one. The context pass therefore does not change
    /// the result, and this method does not run it.
    /// </remarks>
    /// <param name="errors">The block errors of each candidate, in the order of <paramref name="candidates"/>.</param>
    /// <param name="candidates">The candidates from <see cref="GetCandidates(float)"/>.</param>
    /// <param name="distance">The positive perceptual distance of the frame.</param>
    /// <param name="sharpness">The sharpness of each block, the AC metadata sharpness channel.</param>
    public static void SelectSharpness(ReadOnlySpan<Buffer2D<float>> errors, ReadOnlySpan<byte> candidates, float distance, Buffer2D<byte> sharpness)
    {
        const float zeroBase = 0.98017198824148288F;
        const float zeroClamp = 0.85970338919928291F;
        float clampedDistance = MathF.Min(5F, distance);
        float power = MathF.Pow(zeroBase, clampedDistance);
        float zeroMultiplier = power > zeroClamp ? power : zeroClamp;

        // Candidate zero gets the smoothing penalty. Every other candidate has a multiplier of exactly one.
        InlineArray4<float> multiplierStorage = default;
        Span<float> multipliers = multiplierStorage;
        for (int i = 0; i < candidates.Length; i++)
        {
            multipliers[i] = candidates[i] == 0 ? zeroMultiplier : 1F;
        }

        int width = sharpness.Width;
        for (int y = 0; y < sharpness.Height; y++)
        {
            ref byte output = ref MemoryMarshal.GetReference(sharpness.DangerousGetRowSpan(y));
            int x = 0;

            // Lane i is block x+i. The best error starts at float.MaxValue and the best value at zero, as in libjxl. Each
            // candidate replaces a lane only when its weighted error is strictly less, so NaN and ties keep the earlier choice,
            // the same as the scalar comparison. The values are 0 through 7, so two truncating narrows from 32 to 8 bits keep
            // each value and the lane order. The narrows fill the upper halves with zero lanes, and the store writes only the
            // bytes of the populated lanes.
            if (Vector512.IsHardwareAccelerated)
            {
                nuint count = width.Vector512Count<float>();
                for (nuint block = 0; block < count; block++, x += Vector512<float>.Count)
                {
                    Vector512<float> best = Vector512.Create(float.MaxValue);
                    Vector512<int> value = Vector512<int>.Zero;
                    for (int i = 0; i < candidates.Length; i++)
                    {
                        ref float row = ref MemoryMarshal.GetReference(errors[i].DangerousGetRowSpan(y));
                        Vector512<float> error = Vector512.LoadUnsafe(ref row, (nuint)x) * Vector512.Create(multipliers[i]);
                        Vector512<float> better = Vector512.LessThan(error, best);
                        best = Vector512.ConditionalSelect(better, error, best);
                        value = Vector512.ConditionalSelect(better.AsInt32(), Vector512.Create((int)candidates[i]), value);
                    }

                    Vector256<ushort> words = Vector512.Narrow(value.AsUInt32(), Vector512<uint>.Zero).GetLower();
                    Vector256.Narrow(words, Vector256<ushort>.Zero).GetLower().StoreUnsafe(ref output, (nuint)x);
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                nuint count = (width - x).Vector256Count<float>();
                for (nuint block = 0; block < count; block++, x += Vector256<float>.Count)
                {
                    Vector256<float> best = Vector256.Create(float.MaxValue);
                    Vector256<int> value = Vector256<int>.Zero;
                    for (int i = 0; i < candidates.Length; i++)
                    {
                        ref float row = ref MemoryMarshal.GetReference(errors[i].DangerousGetRowSpan(y));
                        Vector256<float> error = Vector256.LoadUnsafe(ref row, (nuint)x) * Vector256.Create(multipliers[i]);
                        Vector256<float> better = Vector256.LessThan(error, best);
                        best = Vector256.ConditionalSelect(better, error, best);
                        value = Vector256.ConditionalSelect(better.AsInt32(), Vector256.Create((int)candidates[i]), value);
                    }

                    Vector128<ushort> words = Vector256.Narrow(value.AsUInt32(), Vector256<uint>.Zero).GetLower();
                    Vector128.Narrow(words, Vector128<ushort>.Zero).GetLower().StoreUnsafe(ref output, (nuint)x);
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                nuint count = (width - x).Vector128Count<float>();
                for (nuint block = 0; block < count; block++, x += Vector128<float>.Count)
                {
                    Vector128<float> best = Vector128.Create(float.MaxValue);
                    Vector128<int> value = Vector128<int>.Zero;
                    for (int i = 0; i < candidates.Length; i++)
                    {
                        ref float row = ref MemoryMarshal.GetReference(errors[i].DangerousGetRowSpan(y));
                        Vector128<float> error = Vector128.LoadUnsafe(ref row, (nuint)x) * Vector128.Create(multipliers[i]);
                        Vector128<float> better = Vector128.LessThan(error, best);
                        best = Vector128.ConditionalSelect(better, error, best);
                        value = Vector128.ConditionalSelect(better.AsInt32(), Vector128.Create((int)candidates[i]), value);
                    }

                    Vector128<ushort> words = Vector128.Narrow(value.AsUInt32(), Vector128<uint>.Zero);
                    Vector128<byte> bytes = Vector128.Narrow(words, Vector128<ushort>.Zero);
                    Unsafe.WriteUnaligned(ref Unsafe.Add(ref output, (nuint)x), bytes.AsUInt32().ToScalar());
                }
            }

            for (; x < width; x++)
            {
                float best = float.MaxValue;
                int value = 0;
                for (int i = 0; i < candidates.Length; i++)
                {
                    float error = errors[i].DangerousGetRowSpan(y)[x] * multipliers[i];
                    if (error < best)
                    {
                        best = error;
                        value = candidates[i];
                    }
                }

                Unsafe.Add(ref output, (nuint)x) = (byte)value;
            }
        }
    }
}
