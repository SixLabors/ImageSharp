// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Quantization methods.
/// </summary>
internal static class Vp8Quantization
{
    /// <summary>
    /// The largest magnitude of a quantized level.
    /// </summary>
    private const int MaxLevel = 2047;

    /// <summary>
    /// The coefficient type of the AC coefficients of an intra 16x16 block. The DC coefficient of these blocks is in the Y2 block.
    /// </summary>
    private const int TypeI16Ac = 0;

    /// <summary>
    /// The coefficient type of an intra 4x4 block.
    /// </summary>
    private const int TypeI4Ac = 3;

    /// <summary>
    /// The number of levels that the trellis tests for each coefficient: the level with a neutral rounding, and that level plus one.
    /// </summary>
    private const int TrellisNodes = 2;

    /// <summary>
    /// The weight, in units of 1 / (1 &lt;&lt; DSHIFT), of the DC error that goes to the 4x4 block below.
    /// </summary>
    /// <remarks>
    /// The weights diffuse 15/16 of the error, a small under-correction. This prevents a chessboard pattern of blocks near q = 0.
    /// </remarks>
    private const int C1 = 7;    // fraction of error sent to the 4x4 block below

    /// <summary>
    /// The weight, in units of 1 / (1 &lt;&lt; DSHIFT), of the DC error that goes to the 4x4 block on the right.
    /// </summary>
    private const int C2 = 8;    // fraction of error sent to the 4x4 block on the right

    /// <summary>
    /// The number of fraction bits of the diffusion weights <see cref="C1"/> and <see cref="C2"/>.
    /// </summary>
    private const int DSHIFT = 4;

    /// <summary>
    /// The right shift that is applied to a stored DC error, so that the error fits a signed byte.
    /// </summary>
    private const int DSCALE = 1;   // storage descaling, needed to make the error fit byte

    /// <summary>
    /// Gets the luma weights of the spectral distortion, one for each coefficient of a 4x4 block in raster order.
    /// Low frequencies have larger weights.
    /// </summary>
    /// <remarks>
    /// The weights form a symmetric 4x4 matrix in row-major order. The data comes from the static data of the assembly, so the property allocates no memory.
    /// </remarks>
    private static ReadOnlySpan<ushort> WeightY => [38, 32, 20, 9, 32, 28, 17, 7, 20, 17, 10, 4, 9, 7, 4, 2];

    /// <summary>
    /// Gets the weights of the quantization error of the trellis, one for each coefficient of a 4x4 block in raster order.
    /// Low frequencies have larger weights.
    /// </summary>
    /// <remarks>
    /// The data comes from the static data of the assembly, so the property allocates no memory.
    /// </remarks>
    private static ReadOnlySpan<ushort> WeightTrellis => [30, 27, 19, 11, 27, 24, 17, 10, 19, 17, 12, 8, 11, 10, 8, 6];

    /// <summary>
    /// Selects the intra 16x16 mode with the lowest rate-distortion score for the current macroblock and sets it on the iterator.
    /// </summary>
    /// <remarks>
    /// The luma reconstruction of the selected mode goes to the output buffer of the iterator. The final score uses the mode lambda
    /// of the segment. The method also computes the spectral distortion sums of the source, which <see cref="PickBestIntra4"/> reads.
    /// When only the DC levels are non-zero and the distortion is above the segment minimum, the segment records the largest DC delta.
    /// </remarks>
    /// <param name="it">The iterator at the current macroblock.</param>
    /// <param name="rd">
    /// The score that gets the selected mode, its levels and its score. On return, it can refer to a different instance:
    /// the method exchanges it with the scratch score of the iterator when the scratch score holds the best result.
    /// </param>
    /// <param name="segmentInfos">The segment parameters. The segment of the macroblock selects the entry.</param>
    /// <param name="proba">The probabilities that give the coefficient costs.</param>
    public static void PickBestIntra16(Vp8EncoderIterator it, ref Vp8ModeScore rd, Vp8SegmentInfo[] segmentInfos, Vp8EncoderProbabilities proba)
    {
        const int numBlocks = 16;
        Vp8SegmentInfo dqm = segmentInfos[it.CurrentMacroBlockInfo.Segment];
        int lambda = dqm.LambdaI16;
        int tlambda = dqm.TLambda;
        Span<byte> src = it.YuvIn[Vp8EncoderIterator.YOffEnc..];
        ref int scratch = ref MemoryMarshal.GetReference(it.Scratch3);
        ref ushort weights = ref MemoryMarshal.GetReference(WeightY);

        // The spectral distortion compares the weighted Hadamard sums of the source blocks and of the reconstructed
        // blocks. The source does not change between the modes, or between this search and PickBestIntra4, so its sums
        // are computed once for the macroblock. The segment setup keeps tlambda at 1 or more, so the spectral distortion always applies.
        ref int srcSums = ref MemoryMarshal.GetReference(it.SourceSums);
        LossyUtils.TTransformSums16X16(ref MemoryMarshal.GetReference(src), ref weights, ref srcSums, ref scratch);

        // Reuse the iterator scratch accumulator instead of allocating one per macroblock.
        // No clear is necessary. For each mode, the reconstruction writes all luma DC and AC levels
        // before the cost and flatness checks read them, and all score fields are set before SetRdScore.
        Vp8ModeScore rdTmp = it.RdScratch;
        Vp8Residual res = it.ResidualScratch;
        Vp8ModeScore rdCur = rdTmp;
        Vp8ModeScore rdBest = rd;
        int mode;
        bool isFlat = IsFlatSource16(src);
        rd.ModeI16 = -1;
        for (mode = 0; mode < WebpConstants.NumPredModes; ++mode)
        {
            // Scratch buffer. SwapOut below exchanges the output buffers, so each mode gets YuvOut2 again.
            Span<byte> tmpDst = it.YuvOut2[Vp8EncoderIterator.YOffEnc..];
            ref byte tmpDstRef = ref MemoryMarshal.GetReference(tmpDst);
            rdCur.ModeI16 = mode;

            // Reconstruct.
            rdCur.Nz = (uint)ReconstructIntra16(it, dqm, rdCur, proba, ref tmpDstRef, mode);

            // Measure RD-score. The flatness refinement runs for every mode, because a mode that is not flat ends it for the later modes.
            long distortion = LossyUtils.Vp8_Sse16x16(src, tmpDst);
            int header = WebpConstants.Vp8FixedCostsI16[mode];
            bool doubled = false;
            if (isFlat)
            {
                // Refine the first impression (which was in pixel space).
                isFlat = IsFlat(ref MemoryMarshal.GetArrayDataReference(rdCur.YAcLevels), numBlocks, WebpConstants.FlatnessLimitI16);
                doubled = isFlat;
            }

            // Block is very flat. We put emphasis on the distortion being very low!
            distortion = doubled ? 2 * distortion : distortion;

            // A mode that cannot reach a lower score than the best mode needs no spectral distortion and no rate.
            if (mode > 0 && Vp8ModeScore.GetScoreBound(header, distortion, lambda) >= rdBest.Score)
            {
                continue;
            }

            rdCur.D = distortion;
            rdCur.SD = Mult8B(tlambda, LossyUtils.Vp8Disto16X16(ref srcSums, ref tmpDstRef, ref weights, ref scratch));
            rdCur.SD = doubled ? 2 * rdCur.SD : rdCur.SD;
            rdCur.H = header;
            rdCur.R = it.GetCostLuma16(rdCur, res);

            // The search always checks Intra16 first, so it can overwrite *rd directly.
            rdCur.SetRdScore(lambda);

            if (mode == 0 || rdCur.Score < rdBest.Score)
            {
                RuntimeUtility.Swap(ref rdBest, ref rdCur);
                it.SwapOut();
            }
        }

        // The rejected accumulator becomes the scratch instance for the next macroblock. When the
        // best result lives in the scratch instance, the caller's reference is exchanged for it so
        // that no levels need to be copied.
        it.RdScratch = rdCur;
        if (rdBest != rd)
        {
            rd = rdBest;
        }

        // Finalize score for mode decision.
        rd.SetRdScore(dqm.LambdaMode);
        it.SetIntra16Mode(rd.ModeI16);

        // We have a blocky macroblock (only DCs are non-zero) with fairly high
        // distortion, record max delta so we can later adjust the minimal filtering
        // strength needed to smooth these blocks out.
        if ((rd.Nz & 0x100ffff) == 0x1000000 && rd.D > dqm.MinDisto)
        {
            dqm.StoreMaxDelta(rd.YDcLevels);
        }
    }

    /// <summary>
    /// Selects the intra 4x4 mode with the lowest rate-distortion score for each 4x4 block of the current macroblock.
    /// The method compares the total score with the score in <paramref name="rd"/>.
    /// </summary>
    /// <remarks>
    /// The search stops early when the accumulated score reaches the score in <paramref name="rd"/>, or when the header bits
    /// exceed <paramref name="maxI4HeaderBits"/>. Call <see cref="PickBestIntra16"/> first: it computes the spectral distortion sums.
    /// </remarks>
    /// <param name="it">The iterator at the current macroblock.</param>
    /// <param name="rd">
    /// The score of the intra 16x16 decision. When the method returns <see langword="true"/>, it gets the intra 4x4 modes, levels and score.
    /// When the method returns <see langword="false"/>, the intra 4x4 modes can be partly written.
    /// </param>
    /// <param name="segmentInfos">The segment parameters. The segment of the macroblock selects the entry.</param>
    /// <param name="proba">The probabilities that give the coefficient costs.</param>
    /// <param name="maxI4HeaderBits">The largest total header bits of the 16 modes. The value 0 disables intra 4x4.</param>
    /// <returns><see langword="true"/> if intra 4x4 has the lower score and the iterator now uses it; otherwise, <see langword="false"/>.</returns>
    public static bool PickBestIntra4(
        Vp8EncoderIterator it,
        ref Vp8ModeScore rd,
        Vp8SegmentInfo[] segmentInfos,
        Vp8EncoderProbabilities proba,
        int maxI4HeaderBits)
    {
        const int numBlocks = 1;
        Vp8SegmentInfo dqm = segmentInfos[it.CurrentMacroBlockInfo.Segment];
        int lambda = dqm.LambdaI4;
        int tlambda = dqm.TLambda;
        int totalHeaderBits = 0;

        // Reuse the iterator scratch accumulators instead of allocating per macroblock. rdBest collects
        // the winning levels of every 4x4 block. Mode 0 always wins first, so each block writes its 16 levels
        // before the end. The levels are read only after all 16 blocks complete, thus no clear is necessary.
        Vp8ModeScore rdBest = it.RdScratch2;

        if (maxI4HeaderBits == 0)
        {
            return false;
        }

        rdBest.InitScore();
        rdBest.H = 211;  // '211' is the value of LossyUtils.Vp8BitCost(0, 145)
        rdBest.SetRdScore(dqm.LambdaMode);
        it.StartI4();

        // Only the score fields of rdi4 and rdTmp are used, and their level arrays are never read.
        // rdi4 starts each block with InitScore. Each mode sets all score fields of rdTmp before SetRdScore reads them.
        Vp8ModeScore rdi4 = it.RdScratch3;
        Vp8ModeScore rdTmp = it.RdScratch;
        Vp8Residual res = it.ResidualScratch;

        // The base references are taken once for the macroblock. The kernels get references at known offsets from them.
        // - Each mode pair writes its two reconstructions side by side, 8 samples wide, into one of two pair buffers. The buffer
        //   with the best reconstruction of the block so far is kept, so the next pair writes into the other buffer. One buffer
        //   is recon in Scratch. The other buffer starts at the block position in bestBlocks. When the first mode of a pair in
        //   that buffer stays the best, the block is already in place and needs no copy. No clear is necessary. Each pair writes
        //   its buffer before it is read.
        // - The second reconstruction of a pair in bestBlocks covers the next 4 columns. In the same block row, these are the
        //   samples of a later block, which that block writes again before it is read. Right of the last block column, these are
        //   the first U columns of YuvOut2. The chroma search writes all chroma samples of YuvOut2 before it reads them.
        // - coeffs holds the 32 coefficients of a mode pair, and levels the 32 quantized levels after them.
        //   The quantizer writes all levels before the flatness and cost checks read them.
        // - bestBlocks is YuvOut2 from the luma offset. No swap occurs in the loop, so the span stays valid for the whole loop.
        ref byte src0 = ref Unsafe.Add(ref MemoryMarshal.GetReference(it.YuvIn), (nuint)Vp8EncoderIterator.YOffEnc);
        ref byte preds = ref MemoryMarshal.GetReference(it.YuvP);
        Span<byte> bestBlocks = it.YuvOut2[Vp8EncoderIterator.YOffEnc..];
        ref byte bestBlocksRef = ref MemoryMarshal.GetReference(bestBlocks);
        ref byte recon = ref MemoryMarshal.GetReference(it.Scratch);
        ref short coeffs = ref MemoryMarshal.GetReference(it.Scratch2);
        ref short levels = ref Unsafe.Add(ref coeffs, (nuint)32);
        ref short bestLevels = ref MemoryMarshal.GetArrayDataReference(rdBest.YAcLevels);
        ref int scratch = ref MemoryMarshal.GetReference(it.Scratch3);
        ref ushort weights = ref MemoryMarshal.GetReference(WeightY);

        // PickBestIntra16 computed the source sums of the spectral distortion for this macroblock.
        Span<int> srcSums = it.SourceSums;

        // All blocks have the coefficient type of intra 4x4 luma.
        res.Init(0, 3);
        do
        {
            int i4 = it.I4;
            int bestMode = -1;
            nuint blockOffset = (nuint)WebpLookupTables.Vp8Scan[i4];
            ref byte src = ref Unsafe.Add(ref src0, blockOffset);
            ReadOnlySpan<short> modeCosts = it.GetCostModeI4(rd.ModesI4);
            int ctx = it.TopNz[i4 & 3] + it.LeftNz[i4 >> 2];
            int srcSum = srcSums[i4];
            ref byte inPlace = ref Unsafe.Add(ref bestBlocksRef, blockOffset);

            // The first pair writes into the block position, so a best first mode needs no copy.
            bool freeIsInPlace = true;
            bool bestIsInPlace = false;
            nuint bestColumn = 0;

            rdi4.InitScore();
            it.MakeIntra4Preds();

            // The predictions of modes 2k and 2k + 1 are side by side: the second one starts 4 samples after the first.
            // Thus each pair is transformed, quantized, reconstructed and measured in one pass. The results of a mode do
            // not depend on the decision for other modes, so the decision then runs in mode order, as for one mode at a time.
            for (int pair = 0; pair < WebpConstants.NumBModes; pair += 2)
            {
                ref byte pred = ref Unsafe.Add(ref preds, (uint)Vp8Encoding.Vp8I4ModeOffsets[pair]);
                ref byte pairRecon = ref freeIsInPlace ? ref inPlace : ref recon;

                // Reconstruct. Each 4x4 block has its own non-zero bit.
                Vp8Encoding.FTransform2<Vp8Encoding.RepeatedSourceOperator>(ref src, ref pred, ref coeffs, ref Unsafe.Add(ref coeffs, (nuint)16), ref scratch);
                int nz01;
                if (it.DoTrellis)
                {
                    // Both modes are candidates for the same block, so both get the context of the block.
                    int lambdaTrellis = dqm.LambdaTrellisI4;
                    nz01 = TrellisQuantizeBlock(proba, ref coeffs, ref levels, ctx, TypeI4Ac, ref dqm.Y1, lambdaTrellis);
                    nz01 |= TrellisQuantizeBlock(
                        proba,
                        ref Unsafe.Add(ref coeffs, (nuint)16),
                        ref Unsafe.Add(ref levels, (nuint)16),
                        ctx,
                        TypeI4Ac,
                        ref dqm.Y1,
                        lambdaTrellis) << 1;
                }
                else
                {
                    nz01 = QuantizeBlocks(ref coeffs, ref levels, ref dqm.Y1, 2);
                }

                int nz0 = nz01 & 1;
                int nz1 = nz01 >> 1;
                if ((nz0 | nz1) != 0)
                {
                    Vp8Encoding.ITransformTwo(ref pred, ref coeffs, ref pairRecon, ref scratch);
                }
                else
                {
                    CopyPrediction8X4(ref pred, ref pairRecon);
                }

                // Compute the distortions of both modes.
                LossyUtils.Vp8_Sse4x4Pair(ref src, ref pairRecon, out int d0, out int d1);

                // When neither mode of the pair can reach a lower score than the best mode, the pair changes nothing, so it needs no
                // spectral sums and no rates.
                if (bestMode >= 0
                    && Vp8ModeScore.GetScoreBound(modeCosts[pair], d0, lambda) >= rdi4.Score
                    && Vp8ModeScore.GetScoreBound(modeCosts[pair + 1], d1, lambda) >= rdi4.Score)
                {
                    continue;
                }

                LossyUtils.TTransformSums2(ref pairRecon, ref weights, ref scratch, out int sum0, out int sum1);
                int sd0 = Mult8B(tlambda, Math.Abs(srcSum - sum0) >> 5);
                int sd1 = Mult8B(tlambda, Math.Abs(srcSum - sum1) >> 5);

                bool pairHasBest = false;
                ref short modeLevels = ref levels;
                for (int mode = pair; mode < pair + 2; mode++)
                {
                    rdTmp.Nz = (uint)nz0 << i4;
                    rdTmp.D = d0;
                    rdTmp.SD = sd0;
                    rdTmp.H = modeCosts[mode];

                    // Add flatness penalty, to avoid flat area to be mispredicted by a complex mode.
                    rdTmp.R = (mode > 0 && IsFlat(ref modeLevels, numBlocks, WebpConstants.FlatnessLimitI4)) ? WebpConstants.FlatnessPenality * numBlocks : 0;

                    // Early-out check: the rate cost is computed only when the score without it is better.
                    rdTmp.SetRdScore(lambda);
                    if (bestMode < 0 || rdTmp.Score < rdi4.Score)
                    {
                        // Finish computing score.
                        rdTmp.R += res.GetResidualCost(ctx, ref modeLevels);
                        rdTmp.SetRdScore(lambda);

                        if (bestMode < 0 || rdTmp.Score < rdi4.Score)
                        {
                            rdi4.CopyScore(rdTmp);
                            bestMode = mode;
                            bestIsInPlace = freeIsInPlace;
                            bestColumn = (nuint)((mode - pair) * 4);
                            pairHasBest = true;
                            Unsafe.CopyBlockUnaligned(
                                ref Unsafe.As<short, byte>(ref Unsafe.Add(ref bestLevels, (uint)(i4 * 16))),
                                ref Unsafe.As<short, byte>(ref modeLevels),
                                16 * sizeof(short));
                        }
                    }

                    // The second mode of the pair uses the second results.
                    nz0 = nz1;
                    d0 = d1;
                    sd0 = sd1;
                    modeLevels = ref Unsafe.Add(ref modeLevels, (nuint)16);
                }

                // Keep the buffer with the best reconstruction. The next pair writes into the other buffer.
                if (pairHasBest)
                {
                    freeIsInPlace = !freeIsInPlace;
                }
            }

            rdi4.SetRdScore(dqm.LambdaMode);
            rdBest.AddScore(rdi4);
            if (rdBest.Score >= rd.Score)
            {
                return false;
            }

            totalHeaderBits += (int)rdi4.H;   // <- equal to modeCosts[bestMode];
            if (totalHeaderBits > maxI4HeaderBits)
            {
                return false;
            }

            // Copy the selected samples to the right place, unless they are already there. The source and the destination do not
            // overlap: a second reconstruction in the block position starts 4 columns to the right of the block.
            if (!bestIsInPlace || bestColumn != 0)
            {
                ref byte best = ref bestIsInPlace ? ref inPlace : ref recon;
                LossyUtils.Vp8Copy4X4(ref Unsafe.Add(ref best, bestColumn), ref inPlace);
            }

            rd.ModesI4[i4] = (byte)bestMode;
            it.TopNz[i4 & 3] = it.LeftNz[i4 >> 2] = rdi4.Nz != 0 ? 1 : 0;
        }
        while (it.RotateI4(bestBlocks));

        // Finalize state.
        rd.CopyScore(rdBest);
        it.SetIntra4Mode(rd.ModesI4);
        it.SwapOut();
        rdBest.YAcLevels.AsSpan().CopyTo(rd.YAcLevels);

        // Select intra4x4 over intra16x16.
        return true;
    }

    /// <summary>
    /// Selects the chroma mode with the lowest rate-distortion score for the current macroblock and sets it on the iterator.
    /// </summary>
    /// <remarks>
    /// The chroma reconstruction of the selected mode goes to the output buffer of the iterator. When the iterator diffuses
    /// the chroma DC errors, the method also stores the errors of the selected mode for the next blocks.
    /// </remarks>
    /// <param name="it">The iterator at the current macroblock.</param>
    /// <param name="rd">The score that gets the selected mode, its levels and its diffusion errors. The method adds the chroma score to it.</param>
    /// <param name="segmentInfos">The segment parameters. The segment of the macroblock selects the entry.</param>
    public static void PickBestUv(Vp8EncoderIterator it, ref Vp8ModeScore rd, Vp8SegmentInfo[] segmentInfos)
    {
        const int numBlocks = 8;
        Vp8SegmentInfo dqm = segmentInfos[it.CurrentMacroBlockInfo.Segment];
        int lambda = dqm.LambdaUv;
        Span<byte> src = it.YuvIn[Vp8EncoderIterator.UOffEnc..];
        Span<byte> tmpDst = it.YuvOut2[Vp8EncoderIterator.UOffEnc..];
        Span<byte> dst0 = it.YuvOut[Vp8EncoderIterator.UOffEnc..];
        bool usesErrorDiffusion = it.UsesErrorDiffusion;
        Span<byte> dst = dst0;

        // Reuse the iterator scratch accumulators instead of allocating per macroblock. Only the scores of rdBest
        // are read. rdUv needs no clear: for each mode, the reconstruction writes all chroma levels and diffusion
        // errors before they are read, and all score fields are set before SetRdScore.
        Vp8ModeScore rdBest = it.RdScratch2;
        Vp8ModeScore rdUv = it.RdScratch3;
        Vp8Residual res = it.ResidualScratch;
        int mode;

        rd.ModeUv = -1;
        rdBest.InitScore();
        for (mode = 0; mode < WebpConstants.NumPredModes; ++mode)
        {
            // Reconstruct
            rdUv.Nz = (uint)ReconstructUv(it, dqm, rdUv, ref MemoryMarshal.GetReference(tmpDst), mode);

            // Compute RD-score
            rdUv.D = LossyUtils.Vp8_Sse16x8(src, tmpDst);
            rdUv.SD = 0;    // not calling TDisto here: it tends to flatten areas.
            rdUv.H = WebpConstants.Vp8FixedCostsUv[mode];

            // A mode that cannot reach a lower score than the best mode needs no rate.
            if (mode > 0 && Vp8ModeScore.GetScoreBound(rdUv.H, rdUv.D, lambda) >= rdBest.Score)
            {
                continue;
            }

            rdUv.R = it.GetCostUv(rdUv, res);
            if (mode > 0 && IsFlat(ref MemoryMarshal.GetArrayDataReference(rdUv.UvLevels), numBlocks, WebpConstants.FlatnessLimitIUv))
            {
                rdUv.R += WebpConstants.FlatnessPenality * numBlocks;
            }

            rdUv.SetRdScore(lambda);
            if (mode == 0 || rdUv.Score < rdBest.Score)
            {
                rdBest.CopyScore(rdUv);
                rd.ModeUv = mode;
                rdUv.UvLevels.CopyTo(rd.UvLevels.AsSpan());
                if (usesErrorDiffusion)
                {
                    rd.Derr = rdUv.Derr;
                }

                RuntimeUtility.Swap(ref tmpDst, ref dst);
            }
        }

        it.SetIntraUvMode(rd.ModeUv);
        rd.AddScore(rdBest);
        if (dst != dst0)
        {
            // copy 16x8 block if needed.
            LossyUtils.Vp8Copy16X8(ref MemoryMarshal.GetReference(dst), ref MemoryMarshal.GetReference(dst0));
        }

        // Store diffusion errors for next block.
        if (usesErrorDiffusion)
        {
            it.StoreDiffusionErrors(rd);
        }
    }

    /// <summary>
    /// Reconstructs the 16x16 luma block of the current macroblock with one intra 16x16 mode.
    /// </summary>
    /// <param name="it">The iterator.</param>
    /// <param name="dqm">The segment of the macroblock.</param>
    /// <param name="rd">The score that gets the DC and AC levels.</param>
    /// <param name="proba">The probabilities that give the coefficient costs of the trellis quantization.</param>
    /// <param name="yuvOut">The first sample of the reconstructed block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="mode">The intra 16x16 mode.</param>
    /// <returns>The non-zero bits: bit n for AC block n, bit 24 for the DC block.</returns>
    public static int ReconstructIntra16(Vp8EncoderIterator it, Vp8SegmentInfo dqm, Vp8ModeScore rd, Vp8EncoderProbabilities proba, ref byte yuvOut, int mode)
    {
        ref byte reference = ref Unsafe.Add(ref MemoryMarshal.GetReference(it.YuvP), (uint)Vp8Encoding.Vp8I16ModeOffsets[mode]);
        ref byte src = ref Unsafe.Add(ref MemoryMarshal.GetReference(it.YuvIn), (nuint)Vp8EncoderIterator.YOffEnc);
        ref short yAcLevels = ref MemoryMarshal.GetArrayDataReference(rd.YAcLevels);
        Span<int> scratchBuffer = it.Scratch3;
        ref int scratch = ref MemoryMarshal.GetReference(scratchBuffer);
        ReadOnlySpan<short> scan = WebpLookupTables.Vp8Scan;
        int nz = 0;
        int n;

        // No clear is necessary. The forward transforms write all 16 DC and 256 AC coefficients before they are read.
        // Each transform that uses the int scratch writes all 16 entries before it reads them.
        // The coefficient buffer holds the 16 DC coefficients, then the 16 blocks of 16 AC coefficients.
        Span<short> coefficients = it.Scratch2;
        ref short dcTmp = ref MemoryMarshal.GetReference(coefficients);
        ref short tmp = ref Unsafe.Add(ref dcTmp, (nuint)16);

        for (n = 0; n < 16; n += 2)
        {
            nuint offset = (nuint)scan[n];
            Vp8Encoding.FTransform2<Vp8Encoding.AdjacentSourceOperator>(
                ref Unsafe.Add(ref src, offset),
                ref Unsafe.Add(ref reference, offset),
                ref Unsafe.Add(ref tmp, (uint)(n * 16)),
                ref Unsafe.Add(ref tmp, (uint)((n + 1) * 16)),
                ref scratch);
        }

        Vp8Encoding.FTransformWht(ref tmp, ref dcTmp, ref scratch);
        nz |= QuantizeBlocks(ref dcTmp, ref MemoryMarshal.GetArrayDataReference(rd.YDcLevels), ref dqm.Y2, 1) << 24;

        if (it.DoTrellis)
        {
            // The context of a block is the sum of the non-zero flags of the blocks above and to the left. The trellis keeps the DC
            // coefficient of each block, and the inverse WHT below writes it. The DC level is in the Y2 block, so level 0 is zero.
            it.NzToBytes();
            Span<int> topNz = it.TopNz;
            Span<int> leftNz = it.LeftNz;
            int lambdaTrellis = dqm.LambdaTrellisI16;
            for (int y = 0; y < 4; y++)
            {
                for (int x = 0; x < 4; x++)
                {
                    n = x + (y * 4);
                    ref short levels = ref Unsafe.Add(ref yAcLevels, (uint)(n * 16));
                    int ctx = topNz[x] + leftNz[y];
                    int nonZero = TrellisQuantizeBlock(proba, ref Unsafe.Add(ref tmp, (uint)(n * 16)), ref levels, ctx, TypeI16Ac, ref dqm.Y1, lambdaTrellis);
                    topNz[x] = leftNz[y] = nonZero;
                    levels = 0;
                    nz |= nonZero << n;
                }
            }
        }
        else
        {
            for (n = 0; n < 16; n++)
            {
                // Zero-out the first coeff, so that: a) nz is correct below, and
                // b) finding 'last' non-zero coeffs in SetResidualCoeffs() is simplified.
                Unsafe.Add(ref tmp, (uint)(n * 16)) = 0;
            }

            nz |= QuantizeBlocks(ref tmp, ref yAcLevels, ref dqm.Y1, 16);
        }

        // Transform back.
        LossyUtils.TransformWht(coefficients[..16], coefficients.Slice(16, 16 * 16), scratchBuffer);
        for (n = 0; n < 16; n += 2)
        {
            // The DC coefficients come from the inverse WHT, so a pair is all zero only when its AC levels and both DC coefficients are zero.
            nuint offset = (nuint)scan[n];
            if (((nz >> n) & 3) != 0 || Unsafe.Add(ref tmp, (uint)(n * 16)) != 0 || Unsafe.Add(ref tmp, (uint)((n + 1) * 16)) != 0)
            {
                Vp8Encoding.ITransformTwo(
                    ref Unsafe.Add(ref reference, offset),
                    ref Unsafe.Add(ref tmp, (uint)(n * 16)),
                    ref Unsafe.Add(ref yuvOut, offset),
                    ref scratch);
            }
            else
            {
                CopyPrediction8X4(ref Unsafe.Add(ref reference, offset), ref Unsafe.Add(ref yuvOut, offset));
            }
        }

        return nz;
    }

    /// <summary>
    /// Reconstructs one 4x4 luma block of the current macroblock with one intra 4x4 mode.
    /// </summary>
    /// <param name="it">The iterator. Its 4x4 predictions are for the current block.</param>
    /// <param name="dqm">The segment of the macroblock.</param>
    /// <param name="proba">The probabilities that give the coefficient costs of the trellis quantization.</param>
    /// <param name="levels">The first of the 16 levels of the block.</param>
    /// <param name="src">The first source sample of the block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="yuvOut">The first sample of the reconstructed block, with the same layout as <paramref name="src"/>.</param>
    /// <param name="mode">The intra 4x4 mode.</param>
    /// <returns>1 if a level is not zero, else 0.</returns>
    public static int ReconstructIntra4(
        Vp8EncoderIterator it,
        Vp8SegmentInfo dqm,
        Vp8EncoderProbabilities proba,
        ref short levels,
        ref byte src,
        ref byte yuvOut,
        int mode)
    {
        ref byte reference = ref Unsafe.Add(ref MemoryMarshal.GetReference(it.YuvP), (uint)Vp8Encoding.Vp8I4ModeOffsets[mode]);
        ref short tmp = ref MemoryMarshal.GetReference(it.Scratch2);
        ref int scratch = ref MemoryMarshal.GetReference(it.Scratch3);
        Vp8Encoding.FTransform(ref src, ref reference, ref tmp, ref scratch);
        int nz;
        if (it.DoTrellis)
        {
            int i4 = it.I4;
            int ctx = it.TopNz[i4 & 3] + it.LeftNz[i4 >> 2];
            nz = TrellisQuantizeBlock(proba, ref tmp, ref levels, ctx, TypeI4Ac, ref dqm.Y1, dqm.LambdaTrellisI4);
        }
        else
        {
            nz = QuantizeBlocks(ref tmp, ref levels, ref dqm.Y1, 1);
        }

        Vp8Encoding.ITransformOne(ref reference, ref tmp, ref yuvOut, ref scratch);

        return nz;
    }

    /// <summary>
    /// Reconstructs the two 8x8 chroma blocks of the current macroblock with one chroma mode.
    /// </summary>
    /// <param name="it">The iterator.</param>
    /// <param name="dqm">The segment of the macroblock.</param>
    /// <param name="rd">The score that gets the chroma levels and the diffusion errors.</param>
    /// <param name="yuvOut">
    /// The first sample of the reconstructed U block. The V block starts 8 samples after it. The rows have a stride of
    /// <see cref="WebpConstants.Bps"/>.
    /// </param>
    /// <param name="mode">The chroma mode.</param>
    /// <returns>The non-zero bits: bits 16 to 23 for the 8 chroma blocks.</returns>
    public static int ReconstructUv(Vp8EncoderIterator it, Vp8SegmentInfo dqm, Vp8ModeScore rd, ref byte yuvOut, int mode)
    {
        ref byte reference = ref Unsafe.Add(ref MemoryMarshal.GetReference(it.YuvP), (uint)Vp8Encoding.Vp8UvModeOffsets[mode]);
        ref byte src = ref Unsafe.Add(ref MemoryMarshal.GetReference(it.YuvIn), (nuint)Vp8EncoderIterator.UOffEnc);
        ref short uvLevels = ref MemoryMarshal.GetArrayDataReference(rd.UvLevels);
        ref int scratch = ref MemoryMarshal.GetReference(it.Scratch3);
        ReadOnlySpan<short> scan = WebpLookupTables.Vp8ScanUv;
        int nz = 0;
        int n;
        ref short tmp = ref MemoryMarshal.GetReference(it.Scratch2);

        for (n = 0; n < 8; n += 2)
        {
            nuint offset = (nuint)scan[n];
            Vp8Encoding.FTransform2<Vp8Encoding.AdjacentSourceOperator>(
                ref Unsafe.Add(ref src, offset),
                ref Unsafe.Add(ref reference, offset),
                ref Unsafe.Add(ref tmp, (uint)(n * 16)),
                ref Unsafe.Add(ref tmp, (uint)((n + 1) * 16)),
                ref scratch);
        }

        if (it.UsesErrorDiffusion)
        {
            CorrectDcValues(it, ref dqm.Uv, ref tmp, rd);
        }

        nz |= QuantizeBlocks(ref tmp, ref uvLevels, ref dqm.Uv, 8);

        for (n = 0; n < 8; n += 2)
        {
            // The two bits of a pair include its DC levels, so zero bits mean that all coefficients of the pair are zero.
            nuint offset = (nuint)scan[n];
            if (((nz >> n) & 3) != 0)
            {
                Vp8Encoding.ITransformTwo(
                    ref Unsafe.Add(ref reference, offset),
                    ref Unsafe.Add(ref tmp, (uint)(n * 16)),
                    ref Unsafe.Add(ref yuvOut, offset),
                    ref scratch);
            }
            else
            {
                CopyPrediction8X4(ref Unsafe.Add(ref reference, offset), ref Unsafe.Add(ref yuvOut, offset));
            }
        }

        return nz << 16;
    }

    /// <summary>
    /// Copies the prediction of a pair of 4x4 blocks to the reconstruction, for a pair whose coefficients are all zero.
    /// </summary>
    /// <remarks>
    /// With zero coefficients, the inverse transform adds (0 + 4) >> 3 = 0 to each sample. Thus the reconstruction is the prediction, and the copy
    /// gives the same samples as the inverse transform.
    /// </remarks>
    /// <param name="prediction">
    /// The first prediction sample. Each row has the 8 samples of the pair, and the rows have a stride of <see cref="WebpConstants.Bps"/>.
    /// </param>
    /// <param name="destination">The first reconstruction sample, with the same layout as <paramref name="prediction"/>.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void CopyPrediction8X4(ref byte prediction, ref byte destination)
    {
        for (nuint row = 0; row < 4 * WebpConstants.Bps; row += WebpConstants.Bps)
        {
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref destination, row), Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref prediction, row)));
        }
    }

    /// <summary>
    /// Selects the luma modes, and optionally the chroma mode, of the current macroblock from the distortion and fixed mode costs.
    /// The method does not compute the coefficient rate. Then it reconstructs the macroblock with the selected modes.
    /// </summary>
    /// <param name="it">The iterator at the current macroblock.</param>
    /// <param name="segmentInfos">The segment parameters. The segment of the macroblock selects the entry.</param>
    /// <param name="proba">The probabilities that give the coefficient costs of the trellis quantization.</param>
    /// <param name="rd">The score that gets the levels, the intra 4x4 modes, the non-zero bits and the distortion score.</param>
    /// <param name="tryBothModes">
    /// <see langword="true"/> to compare intra 16x16 with intra 4x4. <see langword="false"/> to refine only the current macroblock type.
    /// </param>
    /// <param name="refineUvMode"><see langword="true"/> to select the chroma mode again; <see langword="false"/> to keep the current one.</param>
    /// <param name="mbHeaderLimit">The largest mode header bits when <paramref name="tryBothModes"/> is <see langword="true"/>.</param>
    public static void RefineUsingDistortion(
        Vp8EncoderIterator it,
        Vp8SegmentInfo[] segmentInfos,
        Vp8EncoderProbabilities proba,
        Vp8ModeScore rd,
        bool tryBothModes,
        bool refineUvMode,
        int mbHeaderLimit)
    {
        long bestScore = Vp8ModeScore.MaxCost;
        int nz = 0;
        int mode;

        // The info of the macroblock does not move while the method runs. The mode setters of the iterator write the same info.
        ref Vp8MacroBlockInfo macroBlock = ref it.CurrentMacroBlockInfo;
        bool isI16 = tryBothModes || macroBlock.MacroBlockType == Vp8MacroBlockType.I16X16;
        Vp8SegmentInfo dqm = segmentInfos[macroBlock.Segment];

        // Some empiric constants, of approximate order of magnitude.
        const int lambdaDi16 = 106;
        const int lambdaDi4 = 11;
        const int lambdaDuv = 120;
        long scoreI4 = dqm.I4Penalty;
        long i4BitSum = 0;
        long bitLimit = tryBothModes
            ? mbHeaderLimit
            : Vp8ModeScore.MaxCost; // no early-out allowed.

        // The input and prediction buffers do not change their memory in this method, so the method gets their spans once.
        Span<byte> yuvIn = it.YuvIn;
        Span<byte> yuvP = it.YuvP;
        if (isI16)
        {
            int bestMode = -1;
            Span<byte> src = yuvIn[Vp8EncoderIterator.YOffEnc..];
            for (mode = 0; mode < WebpConstants.NumPredModes; ++mode)
            {
                Span<byte> reference = yuvP[Vp8Encoding.Vp8I16ModeOffsets[mode]..];
                long score = (LossyUtils.Vp8_Sse16x16(src, reference) * WebpConstants.RdDistoMult) + (WebpConstants.Vp8FixedCostsI16[mode] * lambdaDi16);

                if (mode > 0 && WebpConstants.Vp8FixedCostsI16[mode] > bitLimit)
                {
                    continue;
                }

                if (score < bestScore)
                {
                    bestMode = mode;
                    bestScore = score;
                }
            }

            if (it.X == 0 || it.Y == 0)
            {
                // Avoid starting a checkerboard resonance from the border. See bug #432 of libwebp.
                if (IsFlatSource16(src))
                {
                    bestMode = it.X == 0 ? 0 : 2;
                    tryBothModes = false; // Stick to i16.
                }
            }

            it.SetIntra16Mode(bestMode);

            // We'll reconstruct later, if i16 mode actually gets selected.
        }

        // Next, evaluate Intra4.
        if (tryBothModes || !isI16)
        {
            // We don't evaluate the rate here, but just account for it through a
            // constant penalty (i4 mode usually needs more bits compared to i16).
            isI16 = false;

            // The luma part of YuvOut2 gets the partial reconstruction. No swap occurs in the loop, so the span stays valid for the whole loop.
            Span<byte> yOut2 = it.YuvOut2[Vp8EncoderIterator.YOffEnc..];
            it.StartI4();
            do
            {
                int bestI4Mode = -1;
                long bestI4Score = Vp8ModeScore.MaxCost;
                Span<byte> src = yuvIn[(Vp8EncoderIterator.YOffEnc + WebpLookupTables.Vp8Scan[it.I4])..];
                ReadOnlySpan<short> modeCosts = it.GetCostModeI4(rd.ModesI4);

                it.MakeIntra4Preds();
                for (mode = 0; mode < WebpConstants.NumBModes; ++mode)
                {
                    Span<byte> reference = yuvP[Vp8Encoding.Vp8I4ModeOffsets[mode]..];
                    long score = (LossyUtils.Vp8_Sse4x4(src, reference) * WebpConstants.RdDistoMult) + (modeCosts[mode] * lambdaDi4);
                    if (score < bestI4Score)
                    {
                        bestI4Mode = mode;
                        bestI4Score = score;
                    }
                }

                i4BitSum += modeCosts[bestI4Mode];
                rd.ModesI4[it.I4] = (byte)bestI4Mode;
                scoreI4 += bestI4Score;
                if (scoreI4 >= bestScore || i4BitSum > bitLimit)
                {
                    // Intra4 won't be better than Intra16. Bail out and pick Intra16.
                    isI16 = true;
                    break;
                }
                else
                {
                    // Reconstruct partial block inside YuvOut2 buffer
                    Span<byte> tmpDst = yOut2[WebpLookupTables.Vp8Scan[it.I4]..];
                    ref short levels = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(rd.YAcLevels), (uint)(it.I4 * 16));
                    ref byte srcRef = ref MemoryMarshal.GetReference(src);
                    nz |= ReconstructIntra4(it, dqm, proba, ref levels, ref srcRef, ref MemoryMarshal.GetReference(tmpDst), bestI4Mode) << it.I4;
                }
            }
            while (it.RotateI4(yOut2));
        }

        // Final reconstruction, depending on which mode is selected.
        if (!isI16)
        {
            it.SetIntra4Mode(rd.ModesI4);
            it.SwapOut();
            bestScore = scoreI4;
        }
        else
        {
            int intra16Mode = it.Preds[it.PredIdx];
            nz = ReconstructIntra16(
                it,
                dqm,
                rd,
                proba,
                ref Unsafe.Add(ref MemoryMarshal.GetReference(it.YuvOut), (nuint)Vp8EncoderIterator.YOffEnc),
                intra16Mode);
        }

        // ... and UV!
        if (refineUvMode)
        {
            int bestMode = -1;
            long bestUvScore = Vp8ModeScore.MaxCost;
            Span<byte> src = yuvIn[Vp8EncoderIterator.UOffEnc..];
            for (mode = 0; mode < WebpConstants.NumPredModes; ++mode)
            {
                Span<byte> reference = yuvP[Vp8Encoding.Vp8UvModeOffsets[mode]..];
                long score = (LossyUtils.Vp8_Sse16x8(src, reference) * WebpConstants.RdDistoMult) + (WebpConstants.Vp8FixedCostsUv[mode] * lambdaDuv);
                if (score < bestUvScore)
                {
                    bestMode = mode;
                    bestUvScore = score;
                }
            }

            it.SetIntraUvMode(bestMode);
        }

        // SwapOut above can exchange the output buffers, so YuvOut is read after it.
        ref byte uvOut = ref Unsafe.Add(ref MemoryMarshal.GetReference(it.YuvOut), (nuint)Vp8EncoderIterator.UOffEnc);
        nz |= ReconstructUv(it, dqm, rd, ref uvOut, macroBlock.UvMode);

        rd.Nz = (uint)nz;
        rd.Score = bestScore;
    }

    /// <summary>
    /// Quantizes and reconstructs the current macroblock again with its selected modes. The mode decision does not change.
    /// </summary>
    /// <remarks>
    /// With the trellis level, the mode decision uses the plain quantization, and this method then quantizes the selected modes with the
    /// trellis. The intra 4x4 blocks keep the non-zero contexts that the start of the blocks imports.
    /// </remarks>
    /// <param name="it">The iterator at the current macroblock, with its selected modes.</param>
    /// <param name="rd">The score that gets the levels and the non-zero bits. The score value does not change.</param>
    /// <param name="segmentInfos">The segment parameters. The segment of the macroblock selects the entry.</param>
    /// <param name="proba">The probabilities that give the coefficient costs of the trellis quantization.</param>
    public static void SimpleQuantize(Vp8EncoderIterator it, Vp8ModeScore rd, Vp8SegmentInfo[] segmentInfos, Vp8EncoderProbabilities proba)
    {
        ref Vp8MacroBlockInfo macroBlock = ref it.CurrentMacroBlockInfo;
        Vp8SegmentInfo dqm = segmentInfos[macroBlock.Segment];
        Span<byte> yuvOut = it.YuvOut[Vp8EncoderIterator.YOffEnc..];
        ref byte yOut = ref MemoryMarshal.GetReference(yuvOut);
        int nz;
        if (macroBlock.MacroBlockType == Vp8MacroBlockType.I16X16)
        {
            nz = ReconstructIntra16(it, dqm, rd, proba, ref yOut, it.Preds[it.PredIdx]);
        }
        else
        {
            nz = 0;
            ref byte src0 = ref Unsafe.Add(ref MemoryMarshal.GetReference(it.YuvIn), (nuint)Vp8EncoderIterator.YOffEnc);
            ref short yAcLevels = ref MemoryMarshal.GetArrayDataReference(rd.YAcLevels);
            it.StartI4();
            do
            {
                // The rotation copies the reconstructed samples to the boundary of the next block, so each prediction reads the final samples.
                int i4 = it.I4;
                nuint offset = (nuint)WebpLookupTables.Vp8Scan[i4];
                it.MakeIntra4Preds();
                nz |= ReconstructIntra4(
                    it,
                    dqm,
                    proba,
                    ref Unsafe.Add(ref yAcLevels, (uint)(i4 * 16)),
                    ref Unsafe.Add(ref src0, offset),
                    ref Unsafe.Add(ref yOut, offset),
                    rd.ModesI4[i4]) << i4;
            }
            while (it.RotateI4(yuvOut));
        }

        ref byte uvOut = ref Unsafe.Add(ref MemoryMarshal.GetReference(it.YuvOut), (nuint)Vp8EncoderIterator.UOffEnc);
        nz |= ReconstructUv(it, dqm, rd, ref uvOut, macroBlock.UvMode);
        rd.Nz = (uint)nz;
    }

    /// <summary>
    /// Quantizes one 4x4 block with the levels that give the lowest rate-distortion score, and stores the dequantized coefficients in place.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The trellis has one stage for each coefficient in zigzag order, and two nodes for each stage: the level with a neutral rounding, and
    /// that level plus one. A node keeps the best score of a path that reaches it and the node of the previous stage on that path. The rate
    /// of a level depends on the context that the previous level gives, so each node scores both nodes of the previous stage. The score of a
    /// path that ends at a node adds the cost of the end-of-block flag. The best end node then gives the levels, from the last coefficient
    /// back to the first.
    /// </para>
    /// <para>
    /// The distortion is the weighted change of the squared error of each coefficient, relative to the error of a zero level. The rates come
    /// from the level cost tables of the probabilities. A score is rate * lambda + <see cref="WebpConstants.RdDistoMult"/> * distortion.
    /// </para>
    /// <para>
    /// The method does not test the coefficients after the last coefficient whose square is more than a quarter of the square of the first AC
    /// step. It tests one coefficient after that one.
    /// </para>
    /// </remarks>
    /// <param name="proba">The probabilities. Their level costs must be up to date.</param>
    /// <param name="input">
    /// The first of the 16 coefficients in raster order. On return, the dequantized coefficients. For <see cref="TypeI16Ac"/>, coefficient 0
    /// does not change.
    /// </param>
    /// <param name="output">
    /// The first of the 16 levels in zigzag order. For <see cref="TypeI16Ac"/>, level 0 does not change. The other levels are set.
    /// </param>
    /// <param name="ctx0">The context of the block: the sum of the non-zero flags of the blocks above and to the left.</param>
    /// <param name="coeffType">The coefficient type: <see cref="TypeI16Ac"/> or <see cref="TypeI4Ac"/>.</param>
    /// <param name="mtx">The quantization matrix.</param>
    /// <param name="lambda">The rate weight.</param>
    /// <returns>1 if a level is not zero, else 0.</returns>
    private static int TrellisQuantizeBlock(
        Vp8EncoderProbabilities proba,
        ref short input,
        ref short output,
        int ctx0,
        int coeffType,
        ref Vp8Matrix mtx,
        int lambda)
    {
        ReadOnlySpan<byte> probas = proba.Coeffs.AsSpan(coeffType * Vp8EncoderProbabilities.ProbasPerType, Vp8EncoderProbabilities.ProbasPerType);
        ReadOnlySpan<ushort> costs = proba.LevelCost.AsSpan(coeffType * Vp8EncoderProbabilities.CostsPerType, Vp8EncoderProbabilities.CostsPerType);
        ReadOnlySpan<ushort> costOffsets = Vp8EncoderProbabilities.RemappedCostOffsets;
        ReadOnlySpan<byte> bands = WebpConstants.Vp8EncBands;
        ReadOnlySpan<byte> zigzag = WebpConstants.Zigzag;
        ReadOnlySpan<ushort> weights = WeightTrellis;
        int first = coeffType == TypeI16Ac ? 1 : 0;

        // Node n * TrellisNodes + m is node m of the stage of coefficient n. The unwind reads only the nodes on the best path, and the loop writes
        // each of them first. The clear keeps the other nodes defined.
        InlineArray32<TrellisNode> nodesBuffer = default;
        Span<TrellisNode> nodes = nodesBuffer;

        // The score states of two stages: the score of each node and the offset of the cost table of the next coefficient after the node.
        // The current stage starts at currentState, and the previous stage at the other half.
        InlineArray4<long> stateScoresBuffer = default;
        InlineArray4<int> stateCostsBuffer = default;
        Span<long> stateScores = stateScoresBuffer;
        Span<int> stateCosts = stateCostsBuffer;
        int currentState = 0;
        int previousState = TrellisNodes;

        // The last coefficient that is worth a test.
        int threshold = mtx.Q[1] * mtx.Q[1] / 4;
        int last = first - 1;
        for (int n = 15; n >= first; n--)
        {
            int coefficient = Unsafe.Add(ref input, (uint)zigzag[n]);
            if (coefficient * coefficient > threshold)
            {
                last = n;
                break;
            }
        }

        if (last < 15)
        {
            last++;
        }

        // The score of a block without levels is the best score at the start.
        byte lastProba = probas[Vp8EncoderProbabilities.ProbaIndex(bands[first], ctx0)];
        long bestScore = RdScoreTrellis(lambda, LossyUtils.Vp8BitCost(0, lastProba), 0);
        int bestEnd = -1;
        int bestNode = 0;
        int bestPrevious = 0;

        // The source nodes. A block with context 0 pays for the flag that says it is not empty. Otherwise, the level costs include that flag.
        long sourceScore = RdScoreTrellis(lambda, ctx0 == 0 ? LossyUtils.Vp8BitCost(1, lastProba) : 0, 0);
        int sourceCosts = costOffsets[(first * WebpConstants.NumCtx) + ctx0];
        for (int m = 0; m < TrellisNodes; m++)
        {
            stateScores[currentState + m] = sourceScore;
            stateCosts[currentState + m] = sourceCosts;
        }

        for (int n = first; n <= last; n++)
        {
            int j = zigzag[n];
            int q = mtx.Q[j];
            uint iq = mtx.IQ[j];

            // The sign is the sign of the original coefficient, so the levels are never negative. The sharpening raises the high frequencies.
            int coefficient = Unsafe.Add(ref input, (uint)j);
            bool sign = coefficient < 0;
            int coeff0 = (sign ? -coefficient : coefficient) + mtx.Sharpen[j];
            int level0 = Math.Min(QuantDiv((uint)coeff0, iq, 0), MaxLevel);
            int thresholdLevel = Math.Min(QuantDiv((uint)coeff0, iq, 0x80 << (WebpConstants.QFix - 8)), MaxLevel);

            (currentState, previousState) = (previousState, currentState);

            for (int m = 0; m < TrellisNodes; m++)
            {
                int level = level0 + m;
                int ctx = level > 2 ? 2 : level;

                // The cost table of the next coefficient depends on the context of this level. The last stage has no next coefficient.
                stateCosts[currentState + m] = n + 1 < 16 ? costOffsets[((n + 1) * WebpConstants.NumCtx) + ctx] : 0;

                // A level is never negative, so only the upper limit can make a node dead.
                if (level > thresholdLevel)
                {
                    stateScores[currentState + m] = Vp8ModeScore.MaxCost;
                    continue;
                }

                // The change of the squared error relative to a zero level: (|coeff| - level * q)^2 - |coeff|^2.
                int newError = coeff0 - (level * q);
                int deltaError = weights[j] * ((newError * newError) - (coeff0 * coeff0));
                long baseScore = RdScoreTrellis(lambda, 0, deltaError);

                // Keep the better of the two previous nodes. A dead node has the largest score, so it never wins over a live node.
                long bestCurrentScore = stateScores[previousState] + RdScoreTrellis(lambda, LevelCost(costs, stateCosts[previousState], level), 0);
                int bestCurrentPrevious = 0;
                long score = stateScores[previousState + 1] + RdScoreTrellis(lambda, LevelCost(costs, stateCosts[previousState + 1], level), 0);
                if (score < bestCurrentScore)
                {
                    bestCurrentScore = score;
                    bestCurrentPrevious = 1;
                }

                bestCurrentScore += baseScore;
                ref TrellisNode node = ref nodes[(n * TrellisNodes) + m];
                node.Sign = sign;
                node.Level = (short)level;
                node.Previous = (sbyte)bestCurrentPrevious;
                stateScores[currentState + m] = bestCurrentScore;

                // A path can end at a node with a level that is not zero. The end adds the cost of the end-of-block flag.
                if (level != 0 && bestCurrentScore < bestScore)
                {
                    int lastPositionCost = n < 15 ? LossyUtils.Vp8BitCost(0, probas[Vp8EncoderProbabilities.ProbaIndex(bands[n + 1], ctx)]) : 0;
                    score = bestCurrentScore + RdScoreTrellis(lambda, lastPositionCost, 0);
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestEnd = n;
                        bestNode = m;
                        bestPrevious = bestCurrentPrevious;
                    }
                }
            }
        }

        // Clear the block. The DC coefficient and level of an intra 16x16 block stay, because the Y2 block holds them.
        int clearStart = coeffType == TypeI16Ac ? 1 : 0;
        MemoryMarshal.CreateSpan(ref Unsafe.Add(ref input, (uint)clearStart), 16 - clearStart).Clear();
        MemoryMarshal.CreateSpan(ref Unsafe.Add(ref output, (uint)clearStart), 16 - clearStart).Clear();
        if (bestEnd == -1)
        {
            return 0;
        }

        // Unwind the best path. The best previous node of an end node can differ from the one of the same node inside a longer path, so the
        // end node gets the previous node of the best end.
        bool nonZero = false;
        nodes[(bestEnd * TrellisNodes) + bestNode].Previous = (sbyte)bestPrevious;
        for (int n = bestEnd; n >= first; n--)
        {
            TrellisNode node = nodes[(n * TrellisNodes) + bestNode];
            int j = zigzag[n];
            int level = node.Sign ? -node.Level : node.Level;
            Unsafe.Add(ref output, (uint)n) = (short)level;
            nonZero |= node.Level != 0;
            Unsafe.Add(ref input, (uint)j) = (short)(level * mtx.Q[j]);
            bestNode = node.Previous;
        }

        return nonZero ? 1 : 0;
    }

    /// <summary>
    /// Gets the rate-distortion score of the trellis.
    /// </summary>
    /// <param name="lambda">The rate weight.</param>
    /// <param name="rate">The rate.</param>
    /// <param name="distortion">The distortion.</param>
    /// <returns>The score.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static long RdScoreTrellis(int lambda, long rate, long distortion) => (rate * lambda) + (WebpConstants.RdDistoMult * distortion);

    /// <summary>
    /// Gets the cost of one level: the fixed cost of the level plus the cost from the level cost table of its position and context.
    /// </summary>
    /// <param name="costs">The level cost tables of the coefficient type.</param>
    /// <param name="offset">The offset of the table of the position and context.</param>
    /// <param name="level">The level, from 0 to 2047.</param>
    /// <returns>The cost.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int LevelCost(ReadOnlySpan<ushort> costs, int offset, int level)
        => WebpLookupTables.Vp8LevelFixedCosts[level] + costs[offset + Math.Min(level, WebpConstants.MaxVariableLevel)];

    /// <summary>
    /// Quantizes consecutive 4x4 blocks with one matrix. Each level is (|coefficient| + sharpen) * iQ + bias, shifted right by QFix
    /// bits and limited to 2047, with the sign of the coefficient. The input gets the dequantized coefficients level * q.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The method loads the matrix vectors once for all blocks, not once for each block.
    /// </para>
    /// <para>
    /// With 256-bit and 512-bit vectors, the products use 16-bit lanes. A low multiply and a high multiply give the two halves of
    /// each 32-bit product, and an unpack joins them. The 128-bit form widens the magnitudes and the reciprocals to 32-bit lanes
    /// before one multiply. On Arm, the 16-bit high multiply is itself two widening multiplies, so the widen is the shorter form there.
    /// </para>
    /// </remarks>
    /// <param name="input">
    /// The first of the 16 * <paramref name="count"/> coefficients, block after block, each block in raster order. On return,
    /// the dequantized coefficients.
    /// </param>
    /// <param name="output">The first of the 16 * <paramref name="count"/> levels, block after block, each block in zigzag order.</param>
    /// <param name="mtx">The quantization matrix.</param>
    /// <param name="count">The number of blocks, from 1 to 16.</param>
    /// <returns>The non-zero bits: bit n is set when a level of block n is not zero.</returns>
    public static int QuantizeBlocks(ref short input, ref short output, ref Vp8Matrix mtx, int count)
    {
        int nz = 0;
        int n = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            // Lane i of the 16-bit matrix vectors holds matrix entry i, as the coefficients of a block in raster order.
            // The unpacks of the 16-bit products work in each 128-bit lane. The low unpack gives the products of the
            // coefficients 0 to 3 and 8 to 11. The high unpack gives the products of the coefficients 4 to 7 and 12 to 15.
            // The two bias vectors have the same lane layout. The pack also works in each 128-bit lane, so it puts the levels
            // back in raster order.
            ref uint bias = ref mtx.Bias[0];
            Vector256<ushort> sharpen = Vector256.LoadUnsafe(ref mtx.Sharpen[0]).AsUInt16();
            Vector256<ushort> iq = Vector256.LoadUnsafe(ref mtx.IQ[0]);
            Vector256<short> q = Vector256.LoadUnsafe(ref mtx.Q[0]).AsInt16();
            Vector256<int> biasLow = Vector256.Create(Vector128.LoadUnsafe(ref bias), Vector128.LoadUnsafe(ref bias, 8)).AsInt32();
            Vector256<int> biasHigh = Vector256.Create(Vector128.LoadUnsafe(ref bias, 4), Vector128.LoadUnsafe(ref bias, 12)).AsInt32();

            if (Vector512.IsHardwareAccelerated)
            {
                // Lanes 0 to 15 hold the first block and lanes 16 to 31 the second block. Each 256-bit half has the lane layout
                // of one block above. All blocks use the same matrix, so each matrix vector holds the 256-bit vector twice.
                Vector512<ushort> sharpen2 = Vector512.Create(sharpen, sharpen);
                Vector512<ushort> iq2 = Vector512.Create(iq, iq);
                Vector512<short> q2 = Vector512.Create(q, q);
                Vector512<int> biasLow2 = Vector512.Create(biasLow, biasLow);
                Vector512<int> biasHigh2 = Vector512.Create(biasHigh, biasHigh);
                for (; n + 2 <= count; n += 2)
                {
                    ref short coefficients = ref Unsafe.Add(ref input, (uint)(n * 16));
                    ref short levels = ref Unsafe.Add(ref output, (uint)(n * 16));
                    Vector512<short> c = Vector512.LoadUnsafe(ref coefficients);
                    Vector512<short> level = Quantize(c, sharpen2, iq2, biasLow2, biasHigh2, q2, out Vector512<short> dequantized);
                    dequantized.StoreUnsafe(ref coefficients);

                    Vector256<short> level0 = level.GetLower();
                    Vector256<short> level1 = level.GetUpper();
                    StoreZigzag(level0.GetLower(), level0.GetUpper(), ref levels);
                    StoreZigzag(level1.GetLower(), level1.GetUpper(), ref Unsafe.Add(ref levels, (nuint)16));
                    int nz01 = (Vector256.EqualsAll(level0, Vector256<short>.Zero) ? 0 : 1) | (Vector256.EqualsAll(level1, Vector256<short>.Zero) ? 0 : 2);
                    nz |= nz01 << n;
                }
            }

            // One block for each step: all blocks without 512-bit vectors, else the last block of an odd count.
            for (; n < count; n++)
            {
                ref short coefficients = ref Unsafe.Add(ref input, (uint)(n * 16));
                Vector256<short> c = Vector256.LoadUnsafe(ref coefficients);
                Vector256<short> level = Quantize(c, sharpen, iq, biasLow, biasHigh, q, out Vector256<short> dequantized);
                dequantized.StoreUnsafe(ref coefficients);
                StoreZigzag(level.GetLower(), level.GetUpper(), ref Unsafe.Add(ref output, (uint)(n * 16)));
                nz |= (Vector256.EqualsAll(level, Vector256<short>.Zero) ? 0 : 1) << n;
            }

            return nz;
        }

        if (Vector128.IsHardwareAccelerated)
        {
            // Each block takes two steps: the coefficients 0 to 7, then the coefficients 8 to 15. The bias vectors of each step are
            // the biases of its first 4 and its last 4 coefficients, because the widen keeps the lane order.
            ref uint bias = ref mtx.Bias[0];
            ref short q = ref Unsafe.As<ushort, short>(ref mtx.Q[0]);
            Vector128<short> sharpen0 = Vector128.LoadUnsafe(ref mtx.Sharpen[0]);
            Vector128<short> sharpen8 = Vector128.LoadUnsafe(ref mtx.Sharpen[0], 8);
            Vector128<ushort> iq0 = Vector128.LoadUnsafe(ref mtx.IQ[0]);
            Vector128<ushort> iq8 = Vector128.LoadUnsafe(ref mtx.IQ[0], 8);
            Vector128<short> q0 = Vector128.LoadUnsafe(ref q);
            Vector128<short> q8 = Vector128.LoadUnsafe(ref q, 8);
            Vector128<uint> bias0 = Vector128.LoadUnsafe(ref bias);
            Vector128<uint> bias4 = Vector128.LoadUnsafe(ref bias, 4);
            Vector128<uint> bias8 = Vector128.LoadUnsafe(ref bias, 8);
            Vector128<uint> bias12 = Vector128.LoadUnsafe(ref bias, 12);
            for (; n < count; n++)
            {
                ref short coefficients = ref Unsafe.Add(ref input, (uint)(n * 16));
                Vector128<short> c0 = Vector128.LoadUnsafe(ref coefficients);
                Vector128<short> c8 = Vector128.LoadUnsafe(ref coefficients, 8);
                Vector128<short> level0 = Quantize(c0, sharpen0, iq0, bias0, bias4, q0, out Vector128<short> dequantized0);
                Vector128<short> level8 = Quantize(c8, sharpen8, iq8, bias8, bias12, q8, out Vector128<short> dequantized8);
                dequantized0.StoreUnsafe(ref coefficients);
                dequantized8.StoreUnsafe(ref coefficients, 8);
                StoreZigzag(level0, level8, ref Unsafe.Add(ref output, (uint)(n * 16)));
                nz |= (Vector128.EqualsAll(level0 | level8, Vector128<short>.Zero) ? 0 : 1) << n;
            }

            return nz;
        }

        ref byte zigzag = ref MemoryMarshal.GetReference(WebpConstants.Zigzag);
        for (; n < count; n++)
        {
            ref short coefficients = ref Unsafe.Add(ref input, (uint)(n * 16));
            ref short levels = ref Unsafe.Add(ref output, (uint)(n * 16));
            int last = -1;
            for (nuint i = 0; i < 16; ++i)
            {
                int j = Unsafe.Add(ref zigzag, i);
                ref short inJ = ref Unsafe.Add(ref coefficients, (nuint)j);
                bool sign = inJ < 0;
                uint coeff = (uint)((sign ? -inJ : inJ) + mtx.Sharpen[j]);
                if (coeff > mtx.ZThresh[j])
                {
                    uint qj = mtx.Q[j];
                    uint iQ = mtx.IQ[j];
                    uint b = mtx.Bias[j];
                    int level = QuantDiv(coeff, iQ, b);
                    if (level > MaxLevel)
                    {
                        level = MaxLevel;
                    }

                    if (sign)
                    {
                        level = -level;
                    }

                    inJ = (short)(level * (int)qj);
                    Unsafe.Add(ref levels, i) = (short)level;
                    if (level != 0)
                    {
                        last = (int)i;
                    }
                }
                else
                {
                    Unsafe.Add(ref levels, i) = 0;
                    inJ = 0;
                }
            }

            nz |= (last >= 0 ? 1 : 0) << n;
        }

        return nz;
    }

    /// <summary>
    /// Quantizes the coefficients of a vector, one coefficient in each lane.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The vector forms do not test the zero threshold of the scalar path. The threshold is the largest magnitude that
    /// gives a zero level, so the levels are the same. A zero coefficient gives a zero level: Vp8Matrix.Expand keeps the
    /// sharpening bias far below q, so (sharpen * iQ) + bias is less than 1 &lt;&lt; QFix, and the sign step keeps the level zero.
    /// </para>
    /// <para>
    /// Each magnitude plus its sharpening bias is less than 1 &lt;&lt; 16, iQ is less than 1 &lt;&lt; 16 and the bias is less
    /// than 1 &lt;&lt; QFix. Thus each sum fits an unsigned 32-bit lane without wrap, as in the scalar path, and each level is
    /// less than 1 &lt;&lt; 15 before the limit, so the narrow keeps it exactly.
    /// </para>
    /// </remarks>
    /// <param name="coefficients">The coefficients.</param>
    /// <param name="sharpen">The sharpening biases, one for each lane.</param>
    /// <param name="iq">The fixed-point reciprocals of the steps, one for each lane.</param>
    /// <param name="biasLow">The rounding biases of the lanes in the low half.</param>
    /// <param name="biasHigh">The rounding biases of the lanes in the high half.</param>
    /// <param name="q">The steps, one for each lane.</param>
    /// <param name="dequantized">The dequantized coefficients, level * q. The product keeps the low 16 bits, as the scalar cast to short does.</param>
    /// <returns>The signed levels, limited to 2047 in magnitude.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static Vector128<short> Quantize(
        Vector128<short> coefficients,
        Vector128<short> sharpen,
        Vector128<ushort> iq,
        Vector128<uint> biasLow,
        Vector128<uint> biasHigh,
        Vector128<short> q,
        out Vector128<short> dequantized)
    {
        // level = ((|coefficient| + sharpen) * iQ + bias) >> QFix, in 32-bit lanes. The widen keeps the lane order.
        (Vector128<uint> magnitudeLow, Vector128<uint> magnitudeHigh) = Vector128.Widen((Vector128.Abs(coefficients) + sharpen).AsUInt16());
        (Vector128<uint> iqLow, Vector128<uint> iqHigh) = Vector128.Widen(iq);
        Vector128<uint> levelLow = Vector128.ShiftRightLogical((magnitudeLow * iqLow) + biasLow, WebpConstants.QFix);
        Vector128<uint> levelHigh = Vector128.ShiftRightLogical((magnitudeHigh * iqHigh) + biasHigh, WebpConstants.QFix);
        Vector128<short> level = Vector128.Min(Vector128.Narrow(levelLow, levelHigh), Vector128.Create((ushort)MaxLevel)).AsInt16();

        // The sign mask is -1 for a negative coefficient, else 0. (level ^ -1) - (-1) is -level.
        Vector128<short> sign = Vector128.ShiftRightArithmetic(coefficients, 15);
        level = (level ^ sign) - sign;
        dequantized = level * q;
        return level;
    }

    /// <summary>
    /// Quantizes the coefficients of one 4x4 block in raster order, one coefficient in each 16-bit lane, with 16-bit products.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The low multiply and the high multiply give the low and high 16 bits of each product |coefficient| + sharpen times iQ.
    /// The unpacks join the halves to the exact 32-bit products. Then the steps and the limits are the same as in the 128-bit form,
    /// so the levels are the same.
    /// </para>
    /// <para>
    /// The signed saturating pack keeps each level up to 32767 and gives 32767 for a larger level. The limit then gives 2047 for
    /// both, as the scalar form does.
    /// </para>
    /// </remarks>
    /// <param name="coefficients">The coefficients.</param>
    /// <param name="sharpen">The sharpening biases, one for each lane.</param>
    /// <param name="iq">The fixed-point reciprocals of the steps, one for each lane.</param>
    /// <param name="biasLow">The rounding biases of the products of the low unpack: the coefficients 0 to 3, then 8 to 11.</param>
    /// <param name="biasHigh">The rounding biases of the products of the high unpack: the coefficients 4 to 7, then 12 to 15.</param>
    /// <param name="q">The steps, one for each lane.</param>
    /// <param name="dequantized">The dequantized coefficients, level * q, in the low 16 bits.</param>
    /// <returns>The signed levels, limited to 2047 in magnitude.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static Vector256<short> Quantize(
        Vector256<short> coefficients,
        Vector256<ushort> sharpen,
        Vector256<ushort> iq,
        Vector256<int> biasLow,
        Vector256<int> biasHigh,
        Vector256<short> q,
        out Vector256<short> dequantized)
    {
        Vector256<ushort> magnitude = Vector256.Abs(coefficients).AsUInt16() + sharpen;
        Vector256<short> productLow = (magnitude * iq).AsInt16();
        Vector256<short> productHigh = Vector256_.MultiplyHigh(magnitude, iq).AsInt16();

        // Each 32-bit lane of an unpack holds one product. The low half is in its low 16 bits, and the high half is in its high 16 bits.
        // The sum with the bias does not wrap, so the logical shift gives the same level as the unsigned scalar division.
        Vector256<int> levelLow = Vector256.ShiftRightLogical(Vector256_.UnpackLow(productLow, productHigh).AsInt32() + biasLow, WebpConstants.QFix);
        Vector256<int> levelHigh = Vector256.ShiftRightLogical(Vector256_.UnpackHigh(productLow, productHigh).AsInt32() + biasHigh, WebpConstants.QFix);
        Vector256<short> level = Vector256.Min(Vector256_.PackSignedSaturate(levelLow, levelHigh), Vector256.Create((short)MaxLevel));
        Vector256<short> sign = Vector256.ShiftRightArithmetic(coefficients, 15);
        level = (level ^ sign) - sign;
        dequantized = level * q;
        return level;
    }

    /// <summary>
    /// Quantizes the coefficients of two 4x4 blocks, one coefficient in each 16-bit lane, with 16-bit products. Each 256-bit half
    /// holds one block with the lane layout of the 256-bit form.
    /// </summary>
    /// <param name="coefficients">The coefficients.</param>
    /// <param name="sharpen">The sharpening biases, one for each lane.</param>
    /// <param name="iq">The fixed-point reciprocals of the steps, one for each lane.</param>
    /// <param name="biasLow">The rounding biases of the products of the low unpack, in each 256-bit half as in the 256-bit form.</param>
    /// <param name="biasHigh">The rounding biases of the products of the high unpack, in each 256-bit half as in the 256-bit form.</param>
    /// <param name="q">The steps, one for each lane.</param>
    /// <param name="dequantized">The dequantized coefficients, level * q, in the low 16 bits.</param>
    /// <returns>The signed levels, limited to 2047 in magnitude.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static Vector512<short> Quantize(
        Vector512<short> coefficients,
        Vector512<ushort> sharpen,
        Vector512<ushort> iq,
        Vector512<int> biasLow,
        Vector512<int> biasHigh,
        Vector512<short> q,
        out Vector512<short> dequantized)
    {
        Vector512<ushort> magnitude = Vector512.Abs(coefficients).AsUInt16() + sharpen;
        Vector512<short> productLow = (magnitude * iq).AsInt16();
        Vector512<short> productHigh = Vector512_.MultiplyHigh(magnitude, iq).AsInt16();
        Vector512<int> levelLow = Vector512.ShiftRightLogical(Vector512_.UnpackLow(productLow, productHigh).AsInt32() + biasLow, WebpConstants.QFix);
        Vector512<int> levelHigh = Vector512.ShiftRightLogical(Vector512_.UnpackHigh(productLow, productHigh).AsInt32() + biasHigh, WebpConstants.QFix);
        Vector512<short> level = Vector512.Min(Vector512_.PackSignedSaturate(levelLow, levelHigh), Vector512.Create((short)MaxLevel));
        Vector512<short> sign = Vector512.ShiftRightArithmetic(coefficients, 15);
        level = (level ^ sign) - sign;
        dequantized = level * q;
        return level;
    }

    /// <summary>
    /// Stores 16 levels in zigzag order: output n gets the level of coefficient Zigzag[n].
    /// </summary>
    /// <param name="out0">The levels of the coefficients 0 to 7.</param>
    /// <param name="out8">The levels of the coefficients 8 to 15.</param>
    /// <param name="output">The first of the 16 zigzag ordered levels.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void StoreZigzag(Vector128<short> out0, Vector128<short> out8, ref short output)
    {
        // The re-ordering is:
        //    0 1 2 3 4 5 6 7 | 8  9 10 11 12 13 14 15
        // -> 0 1 4[8]5 2 3 6 | 9 12 13 10 [7]11 14 15
        // Only two entries ([8] and [7]) cross the halves. Each half is one shuffle of its own levels and one shuffle
        // for the crossing entry. The shuffle index 8 is out of range and gives zero, so an OR merges the two shuffles.
        Vector128<short> zigzag0 = Vector128.Shuffle(out0, Vector128.Create((short)0, 1, 4, 8, 5, 2, 3, 6)) |
            Vector128.Shuffle(out8, Vector128.Create((short)8, 8, 8, 0, 8, 8, 8, 8));

        Vector128<short> zigzag8 = Vector128.Shuffle(out8, Vector128.Create((short)1, 4, 5, 2, 8, 3, 6, 7)) |
            Vector128.Shuffle(out0, Vector128.Create((short)8, 8, 8, 8, 7, 8, 8, 8));

        zigzag0.StoreUnsafe(ref output);
        zigzag8.StoreUnsafe(ref output, 8);
    }

    /// <summary>
    /// Quantizes one DC coefficient with the first entry of <paramref name="mtx"/> and gets the quantization error.
    /// </summary>
    /// <param name="v">The coefficient. On return, the dequantized coefficient.</param>
    /// <param name="mtx">The quantization matrix.</param>
    /// <returns>The coefficient minus the dequantized coefficient, shifted right by DSCALE bits.</returns>
    public static int QuantizeSingle(ref short v, ref Vp8Matrix mtx)
    {
        int v0 = v;
        bool sign = v0 < 0;
        if (sign)
        {
            v0 = -v0;
        }

        if (v0 > (int)mtx.ZThresh[0])
        {
            int qV = QuantDiv((uint)v0, mtx.IQ[0], mtx.Bias[0]) * mtx.Q[0];
            int err = v0 - qV;
            v = (short)(sign ? -qV : qV);
            return (sign ? -err : err) >> DSCALE;
        }

        v = 0;
        return (sign ? -v0 : v0) >> DSCALE;
    }

    /// <summary>
    /// Adds the diffused DC errors of the neighbor blocks to the DC coefficients of the chroma blocks, quantizes them and
    /// keeps the new errors.
    /// </summary>
    /// <param name="it">The iterator with the top and left errors.</param>
    /// <param name="mtx">The chroma quantization matrix.</param>
    /// <param name="tmp">The first of the 128 coefficients of the 4 U blocks and the 4 V blocks.</param>
    /// <param name="rd">The score that gets the new errors.</param>
    public static void CorrectDcValues(Vp8EncoderIterator it, ref Vp8Matrix mtx, ref short tmp, Vp8ModeScore rd)
    {
#pragma warning disable SA1005 // Single line comments should begin with single space
        //         | top[0] | top[1]
        // --------+--------+---------
        // left[0] | tmp[0]   tmp[1]  <->   err0 err1
        // left[1] | tmp[2]   tmp[3]        err2 err3
        //
        // Final errors {err1,err2,err3} are preserved and later restored
        // as top[]/left[] on the next block.
#pragma warning restore SA1005 // Single line comments should begin with single space
        Span<sbyte> topDerr = it.TopDerr;
        Span<sbyte> leftDerr = it.LeftDerr;
        for (int ch = 0; ch <= 1; ++ch)
        {
            // Each macroblock column keeps 2 top errors for each channel, and the left errors keep 2 for each channel.
            Span<sbyte> top = topDerr.Slice((it.X * 4) + (ch * 2), 2);
            Span<sbyte> left = leftDerr.Slice(ch * 2, 2);
            ref short c = ref Unsafe.Add(ref tmp, (uint)(ch * 4 * 16));
            c += (short)(((C1 * top[0]) + (C2 * left[0])) >> (DSHIFT - DSCALE));
            int err0 = QuantizeSingle(ref c, ref mtx);
            ref short c1 = ref Unsafe.Add(ref c, (nuint)(1 * 16));
            c1 += (short)(((C1 * top[1]) + (C2 * err0)) >> (DSHIFT - DSCALE));
            int err1 = QuantizeSingle(ref c1, ref mtx);
            ref short c2 = ref Unsafe.Add(ref c, (nuint)(2 * 16));
            c2 += (short)(((C1 * err0) + (C2 * left[1])) >> (DSHIFT - DSCALE));
            int err2 = QuantizeSingle(ref c2, ref mtx);
            ref short c3 = ref Unsafe.Add(ref c, (nuint)(3 * 16));
            c3 += (short)(((C1 * err1) + (C2 * err2)) >> (DSHIFT - DSCALE));
            int err3 = QuantizeSingle(ref c3, ref mtx);

            rd.Derr[ch, 0] = err1;
            rd.Derr[ch, 1] = err2;
            rd.Derr[ch, 2] = err3;
        }
    }

    /// <summary>
    /// Returns a value indicating whether all 256 samples of a 16x16 luma block are equal to its first sample.
    /// </summary>
    /// <param name="src">The block. It has 16 rows of 16 samples, with a row stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <returns><see langword="true"/> if the block is flat; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static bool IsFlatSource16(Span<byte> src)
    {
        // One range check for the whole block lets the loops below read rows without more checks.
        ref byte srcRef = ref MemoryMarshal.GetReference(src[..((15 * WebpConstants.Bps) + 16)]);

        if (Vector128.IsHardwareAccelerated)
        {
            // Each row fills one 16-byte register. One compare against the first sample in all lanes tests the row.
            Vector128<byte> v = Vector128.Create(srcRef);
            for (nuint y = 0; y < 16 * WebpConstants.Bps; y += WebpConstants.Bps)
            {
                if (Vector128.LoadUnsafe(ref srcRef, y) != v)
                {
                    return false;
                }
            }

            return true;
        }

        // Each row is two 8-byte words. Each word is compared against the first sample in all bytes.
        ulong w = srcRef * 0x0101010101010101UL;
        for (nuint y = 0; y < 16 * WebpConstants.Bps; y += WebpConstants.Bps)
        {
            if (Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref srcRef, y)) != w || Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref srcRef, y + 8)) != w)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Returns a value indicating whether the blocks have at most <paramref name="thresh"/> non-zero AC levels.
    /// </summary>
    /// <param name="levels">The first level of the first block. Each block has 16 levels.</param>
    /// <param name="numBlocks">The block count.</param>
    /// <param name="thresh">The largest non-zero AC level count of a flat area.</param>
    /// <returns><see langword="true"/> if the area is flat; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static bool IsFlat(ref short levels, int numBlocks, int thresh)
    {
        int score = 0;
        nuint offset = 0;
        while (numBlocks-- > 0)
        {
            for (nuint i = 1; i < 16; i++)
            {
                // omit DC, we're only interested in AC
                score += Unsafe.Add(ref levels, offset + i) != 0 ? 1 : 0;
                if (score > thresh)
                {
                    return false;
                }
            }

            offset += 16;
        }

        return true;
    }

    /// <summary>
    /// Multiplies two values and divides the product by 256, rounded to the nearest integer.
    /// </summary>
    /// <param name="a">The first value.</param>
    /// <param name="b">The second value.</param>
    /// <returns>((a * b) + 128) &gt;&gt; 8.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int Mult8B(int a, int b) => ((a * b) + 128) >> 8;

    /// <summary>
    /// Divides a magnitude by a quantizer step through its fixed-point reciprocal.
    /// </summary>
    /// <param name="n">The magnitude.</param>
    /// <param name="iQ">The fixed-point reciprocal of the step, with QFix fraction bits.</param>
    /// <param name="b">The rounding bias, with QFix fraction bits.</param>
    /// <returns>((n * iQ) + b) &gt;&gt; QFix.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int QuantDiv(uint n, uint iQ, uint b) => (int)(((n * iQ) + b) >> WebpConstants.QFix);

    /// <summary>
    /// One node of the trellis: a level of one coefficient and the best node of the previous coefficient.
    /// </summary>
    private struct TrellisNode
    {
        /// <summary>
        /// The node of the previous coefficient on the best path to this node.
        /// </summary>
        public sbyte Previous;

        /// <summary>
        /// A value indicating whether the original coefficient is negative.
        /// </summary>
        public bool Sign;

        /// <summary>
        /// The magnitude of the level.
        /// </summary>
        public short Level;
    }
}
