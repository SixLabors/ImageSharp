// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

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
internal static partial class JxlEpfSharpness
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
    /// The number of blocks in one Vector256 or Vector128 run. The registers of a run hold one 8x8 matrix with one block in each row.
    /// </summary>
    private const int BlockRun = 8;

    /// <summary>
    /// The number of blocks in one Vector512 run. Each register holds the same row of two blocks.
    /// </summary>
    private const int TwoBlockRun = 16;

    /// <summary>
    /// The error weight of the X component.
    /// </summary>
    private const double XErrorWeight = 12.339445295782363D;

    /// <summary>
    /// The error weight of the Y component.
    /// </summary>
    private const double YErrorWeight = 1D;

    /// <summary>
    /// The error weight of the B component.
    /// </summary>
    private const double BErrorWeight = .2D;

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
    /// Gets the sharpness candidates of the dynamic search, in increasing order. The first candidate is always zero.
    /// </summary>
    /// <param name="distance">The positive perceptual distance of the frame.</param>
    /// <returns>The candidates. The caller reconstructs the frame once with each candidate on every block.</returns>
    public static ReadOnlySpan<byte> GetCandidates(float distance) => distance > CoarseCandidateDistance ? CoarseCandidates : FineCandidates;

    /// <summary>
    /// Computes the masked and weighted squared error of each block between the original and a reconstructed frame.
    /// </summary>
    /// <remarks>
    /// The error of a block is 12.339 * eX + eY + 0.2 * eB. Each component error is the sum of mask^2 * d * d over the samples of the
    /// block. d is the difference of the original and the reconstructed XYB sample. Blocks at the right and bottom edges count only
    /// their samples inside the frame. Each component sum adds its terms in single precision, in row-major order in the block. The
    /// weighted sum uses double precision and rounds once to single precision. If libjxl does not fuse the multiply and the add of a
    /// term, the result is bit-exact with libjxl. The default x86-64 builds do not fuse them.
    /// </remarks>
    /// <param name="original">The X, Y and B planes before inverse Gaborish, at least the frame size.</param>
    /// <param name="decoded">The X, Y and B planes of the reconstruction, at least the frame size.</param>
    /// <param name="mask">The per-sample quantization mask of the initial quantization field, at least the frame size.</param>
    /// <param name="size">The frame size in samples.</param>
    /// <param name="errors">The block errors, one sample for each block of the frame.</param>
    public static void ComputeBlockErrors(
        ReadOnlySpan<Buffer2D<float>> original,
        ReadOnlySpan<Buffer2D<float>> decoded,
        Buffer2D<float> mask,
        Size size,
        Buffer2D<float> errors)
    {
        int width = size.Width;
        int blockColumns = (width + BlockDimension - 1) / BlockDimension;

        // A vector run loads whole block rows, so it covers only the blocks that end inside the frame width.
        int fullBlockColumns = width / BlockDimension;
        for (int blockY = 0; blockY * BlockDimension < size.Height; blockY++)
        {
            int rowStart = blockY * BlockDimension;
            int rowEnd = Math.Min(rowStart + BlockDimension, size.Height);
            Span<float> errorRow = errors.DangerousGetRowSpan(blockY);
            int blockX = 0;

            // Each lane holds the sums of one block. Lane-wise adds round as the scalar adds do. The block transposes keep the
            // row-major order of the terms in each block. Thus the vector sums are the scalar sums bit for bit.
            if (Vector512.IsHardwareAccelerated)
            {
                for (; blockX + TwoBlockRun <= fullBlockColumns; blockX += TwoBlockRun)
                {
                    int columnStart = blockX * BlockDimension;
                    Vector512<float> sumX = Vector512<float>.Zero;
                    Vector512<float> sumY = Vector512<float>.Zero;
                    Vector512<float> sumB = Vector512<float>.Zero;
                    for (int y = rowStart; y < rowEnd; y++)
                    {
                        ref float maskRow = ref Unsafe.Add(ref MemoryMarshal.GetReference(mask.DangerousGetRowSpan(y)), (nuint)columnStart);
                        AddBlockTerms(original[0], decoded[0], ref maskRow, y, columnStart, ref sumX);
                        AddBlockTerms(original[1], decoded[1], ref maskRow, y, columnStart, ref sumY);
                        AddBlockTerms(original[2], decoded[2], ref maskRow, y, columnStart, ref sumB);
                    }

                    // Lane j of the low half holds block 2j of the run. Lane j of the high half holds block 2j + 1.
                    for (int lane = 0; lane < Vector512<float>.Count; lane++)
                    {
                        int block = blockX + ((lane & 7) * 2) + (lane >> 3);
                        errorRow[block] = GetWeightedError(sumX.GetElement(lane), sumY.GetElement(lane), sumB.GetElement(lane));
                    }
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                for (; blockX + BlockRun <= fullBlockColumns; blockX += BlockRun)
                {
                    int columnStart = blockX * BlockDimension;
                    Vector256<float> sumX = Vector256<float>.Zero;
                    Vector256<float> sumY = Vector256<float>.Zero;
                    Vector256<float> sumB = Vector256<float>.Zero;
                    for (int y = rowStart; y < rowEnd; y++)
                    {
                        ref float maskRow = ref Unsafe.Add(ref MemoryMarshal.GetReference(mask.DangerousGetRowSpan(y)), (nuint)columnStart);
                        AddBlockTerms(original[0], decoded[0], ref maskRow, y, columnStart, ref sumX);
                        AddBlockTerms(original[1], decoded[1], ref maskRow, y, columnStart, ref sumY);
                        AddBlockTerms(original[2], decoded[2], ref maskRow, y, columnStart, ref sumB);
                    }

                    // Lane j holds block j of the run.
                    for (int lane = 0; lane < Vector256<float>.Count; lane++)
                    {
                        errorRow[blockX + lane] = GetWeightedError(sumX.GetElement(lane), sumY.GetElement(lane), sumB.GetElement(lane));
                    }
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                for (; blockX + BlockRun <= fullBlockColumns; blockX += BlockRun)
                {
                    int columnStart = blockX * BlockDimension;
                    Vector128<float> leftX = Vector128<float>.Zero;
                    Vector128<float> leftY = Vector128<float>.Zero;
                    Vector128<float> leftB = Vector128<float>.Zero;
                    Vector128<float> rightX = Vector128<float>.Zero;
                    Vector128<float> rightY = Vector128<float>.Zero;
                    Vector128<float> rightB = Vector128<float>.Zero;
                    for (int y = rowStart; y < rowEnd; y++)
                    {
                        ref float maskRow = ref Unsafe.Add(ref MemoryMarshal.GetReference(mask.DangerousGetRowSpan(y)), (nuint)columnStart);
                        AddBlockTerms(original[0], decoded[0], ref maskRow, y, columnStart, ref leftX, ref rightX);
                        AddBlockTerms(original[1], decoded[1], ref maskRow, y, columnStart, ref leftY, ref rightY);
                        AddBlockTerms(original[2], decoded[2], ref maskRow, y, columnStart, ref leftB, ref rightB);
                    }

                    // Lane j of the left sums holds block j of the run. Lane j of the right sums holds block j + 4.
                    for (int lane = 0; lane < Vector128<float>.Count; lane++)
                    {
                        errorRow[blockX + lane] = GetWeightedError(leftX.GetElement(lane), leftY.GetElement(lane), leftB.GetElement(lane));
                        errorRow[blockX + lane + 4] = GetWeightedError(rightX.GetElement(lane), rightY.GetElement(lane), rightB.GetElement(lane));
                    }
                }
            }

            // The remaining blocks, and the partial block at the right edge, add their terms in the same row-major order.
            for (; blockX < blockColumns; blockX++)
            {
                int columnStart = blockX * BlockDimension;
                int columnEnd = Math.Min(columnStart + BlockDimension, width);
                float sumX = 0;
                float sumY = 0;
                float sumB = 0;
                for (int y = rowStart; y < rowEnd; y++)
                {
                    ReadOnlySpan<float> maskRow = mask.DangerousGetRowSpan(y);
                    ReadOnlySpan<float> originalX = original[0].DangerousGetRowSpan(y);
                    ReadOnlySpan<float> originalY = original[1].DangerousGetRowSpan(y);
                    ReadOnlySpan<float> originalB = original[2].DangerousGetRowSpan(y);
                    ReadOnlySpan<float> decodedX = decoded[0].DangerousGetRowSpan(y);
                    ReadOnlySpan<float> decodedY = decoded[1].DangerousGetRowSpan(y);
                    ReadOnlySpan<float> decodedB = decoded[2].DangerousGetRowSpan(y);
                    for (int column = columnStart; column < columnEnd; column++)
                    {
                        sumX += BlockErrorTermOperator.Invoke(maskRow[column], originalX[column], decodedX[column]);
                        sumY += BlockErrorTermOperator.Invoke(maskRow[column], originalY[column], decodedY[column]);
                        sumB += BlockErrorTermOperator.Invoke(maskRow[column], originalB[column], decodedB[column]);
                    }
                }

                errorRow[blockX] = GetWeightedError(sumX, sumY, sumB);
            }
        }
    }

    /// <summary>
    /// Selects the EPF sharpness of each block from the block errors of the reconstructions with each candidate.
    /// </summary>
    /// <remarks>
    /// The selection is the libjxl result. For each block, the candidate with the smallest weighted error wins. The error of
    /// candidate zero (no smoothing) gets the multiplier max(0.8597, 0.98017^min(distance, 5)), so zero wins more often. A tie keeps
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

            // Lane i is block x + i. The best error starts at float.MaxValue and the best value at zero, as in libjxl. The values are
            // 0 to 7, so two truncating narrows from 32 to 8 bits keep each value and the lane order. The narrows fill the upper halves
            // with zero lanes, and the store writes only the bytes of the lanes that hold values.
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
                        SharpnessChoiceOperator.Invoke(Vector512.LoadUnsafe(ref row, (nuint)x), multipliers[i], candidates[i], ref best, ref value);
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
                        SharpnessChoiceOperator.Invoke(Vector256.LoadUnsafe(ref row, (nuint)x), multipliers[i], candidates[i], ref best, ref value);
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
                        SharpnessChoiceOperator.Invoke(Vector128.LoadUnsafe(ref row, (nuint)x), multipliers[i], candidates[i], ref best, ref value);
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
                    SharpnessChoiceOperator.Invoke(errors[i].DangerousGetRowSpan(y)[x], multipliers[i], candidates[i], ref best, ref value);
                }

                Unsafe.Add(ref output, (nuint)x) = (byte)value;
            }
        }
    }

    /// <summary>
    /// Gets the weighted error of a block from its component sums.
    /// </summary>
    /// <remarks>
    /// The weights apply in double precision, and the result rounds once to single precision.
    /// </remarks>
    /// <param name="sumX">The X sum of the block.</param>
    /// <param name="sumY">The Y sum of the block.</param>
    /// <param name="sumB">The B sum of the block.</param>
    /// <returns>The weighted error.</returns>
    private static float GetWeightedError(float sumX, float sumY, float sumB)
        => (float)((XErrorWeight * sumX) + (YErrorWeight * sumY) + (BErrorWeight * sumB));
}
