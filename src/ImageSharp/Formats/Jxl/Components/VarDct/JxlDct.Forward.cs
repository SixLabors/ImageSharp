// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;

/// <content>
/// Contains the forward transform of every strategy, and the exact inverse of a complete coefficient block, for the encoder.
/// </content>
internal static partial class JxlDct
{
    /// <summary>
    /// Gets the forward AFV basis. Each spatial position has sixteen consecutive coefficient weights.
    /// </summary>
    /// <remarks>
    /// The AFV basis is orthonormal. Thus this position-major table is the transpose of <see cref="AfvBasis"/>.
    /// These are the encoder values of libjxl. They differ from the transposed decoder values only in the last digits.
    /// </remarks>
    private static ReadOnlySpan<float> AfvForwardBasis =>
    [
        0.25F, 0.876902929799142F, 0F, 0F,
        0F, -0.4105377591765233F, 0F, 0F,
        0F, 0F, 0F, 0F,
        0F, 0F, 0F, 0F,
        0.25F, 0.2206518106944235F, 0F, 0F,
        -0.7071067811865474F, 0.6235485373547691F, 0F, 0F,
        0F, 0F, 0F, 0F,
        0F, 0F, 0F, 0F,
        0.25F, -0.1014005039375376F, 0.4067007583026075F, -0.2125574805828875F,
        0F, -0.0643507165794627F, -0.4517556589999482F, -0.304684750724869F,
        0.3017929516615495F, 0.4082482904638627F, 0.1747866975480809F, -0.2110560104933578F,
        -0.1426608480880726F, -0.1381354035075859F, -0.1743760259965107F, 0.1135498731499434F,
        0.25F, -0.1014005039375375F, 0.4444481661973445F, 0.3085497062849767F,
        0F, -0.0643507165794627F, 0.1585450355184006F, 0.5112616136591823F,
        0.2579236279634118F, 0F, 0.0812611176717539F, 0.185671809161098F,
        -0.3416446842253372F, 0.3302282550303788F, 0.0702790691196284F, -0.0741750459581035F,
        0.25F, 0.2206518106944236F, 0F, 0F,
        0.7071067811865476F, 0.6235485373547694F, 0F, 0F,
        0F, 0F, 0F, 0F,
        0F, 0F, 0F, 0F,
        0.25F, -0.1014005039375378F, 0F, 0.4706702258572536F,
        0F, -0.0643507165794628F, -0.040385151608222F, 0F,
        0.162723401428662F, 0F, 0F, 0F,
        0.7367497537172237F, 0.0875511500058708F, -0.2921026642334881F, 0.1940289303259434F,
        0.25F, -0.1014005039375377F, 0.1957439937204294F, -0.1621205195722993F,
        0F, -0.0643507165794628F, 0.0074182263792424F, -0.290480129728998F,
        0.0952002265347504F, 0F, -0.3675398009862027F, 0.4921585901373873F,
        0.2462710772207515F, -0.0794670660590957F, 0.3623817333531167F, -0.435190496523228F,
        0.25F, -0.1014005039375376F, 0.2929100136981264F, 0F,
        0F, -0.0643507165794627F, 0.3935103426921017F, -0.065787015491428F,
        0F, -0.4082482904638628F, -0.307882213957909F, -0.3852501370925192F,
        -0.0857401903551931F, -0.4613374887461511F, 0F, 0.2191868483885747F,
        0.25F, -0.1014005039375376F, -0.4067007583026072F, -0.2125574805828705F,
        0F, -0.0643507165794627F, -0.4517556589999464F, 0.304684750724884F,
        0.3017929516615503F, -0.4082482904638635F, -0.1747866975480813F, 0.2110560104933581F,
        -0.1426608480880734F, -0.1381354035075829F, -0.1743760259965108F, 0.1135498731499426F,
        0.25F, -0.1014005039375377F, -0.1957439937204287F, -0.1621205195722833F,
        0F, -0.0643507165794628F, 0.0074182263792444F, 0.2904801297290076F,
        0.0952002265347505F, 0F, 0.3675398009862011F, -0.4921585901373891F,
        0.2462710772207514F, -0.0794670660591026F, 0.3623817333531165F, -0.4351904965232251F,
        0.25F, -0.1014005039375375F, 0F, -0.4706702258572528F,
        0F, -0.0643507165794627F, 0.1107416575309343F, 0F,
        -0.1627234014286617F, 0F, 0F, 0F,
        0.1488339922711357F, 0.4972464710953509F, 0.2921026642334879F, 0.5550443808910661F,
        0.25F, -0.1014005039375377F, 0.1137907446044809F, -0.1464291867126764F,
        0F, -0.0643507165794628F, 0.0829816309488205F, -0.238897735233446F,
        -0.353123854498163F, -0.408248290463863F, 0.4826689115059883F, 0.1741941265991622F,
        -0.0476868035022925F, 0.1253805944856366F, -0.4326608024727445F, -0.2546827712406646F,
        0.25F, -0.1014005039375377F, -0.4444481661973438F, 0.3085497062849487F,
        0F, -0.0643507165794628F, 0.158545035518397F, -0.5112616136592012F,
        0.2579236279634129F, 0F, -0.0812611176717504F, -0.185671809161099F,
        -0.3416446842253373F, 0.3302282550303805F, 0.0702790691196282F, -0.0741750459581023F,
        0.25F, -0.1014005039375376F, -0.2929100136981264F, 0F,
        0F, -0.0643507165794627F, 0.3935103426921022F, 0.0657870154914254F,
        0F, 0.4082482904638634F, 0.3078822139579031F, 0.3852501370925211F,
        -0.0857401903551927F, -0.4613374887461554F, 0F, 0.2191868483885728F,
        0.25F, -0.1014005039375376F, -0.1137907446044814F, -0.1464291867126654F,
        0F, -0.0643507165794627F, 0.0829816309488214F, 0.2388977352334547F,
        -0.3531238544981624F, 0.408248290463863F, -0.4826689115059858F, -0.1741941265991621F,
        -0.0476868035022928F, 0.1253805944856431F, -0.4326608024727457F, -0.2546827712406641F,
        0.25F, -0.1014005039375374F, 0F, 0.4251149611657548F,
        0F, -0.0643507165794626F, -0.451755658999948F, 0F,
        -0.6035859033230976F, 0F, 0F, 0F,
        -0.1426608480880724F, -0.1381354035075845F, 0.3487520519930227F, 0.1135498731499429F,
    ];

    /// <summary>
    /// Applies the forward transform of one strategy to a spatial rectangle.
    /// </summary>
    /// <param name="strategy">The raw strategy, from zero through twenty-six.</param>
    /// <param name="pixels">The spatial samples from the transform origin. Each row contains at least the transform width.</param>
    /// <param name="pixelStride">The distance between source row starts, in floats.</param>
    /// <param name="coefficients">The complete coefficient block. A rectangle has its longer frequency axis contiguous, as the decoder reads it.</param>
    /// <param name="scratch">Reusable storage of at least <see cref="GetScratchLength"/> floats. It must not overlap the input or output.</param>
    /// <remarks>
    /// Each DCT axis includes its 1/N scale, so coefficient zero of a DCT is the mean of the samples.
    /// The block keeps its low frequencies. <see cref="TransformToPixels"/> restores the samples from it.
    /// </remarks>
    public static void TransformFromPixels(byte strategy, ReadOnlySpan<float> pixels, int pixelStride, Span<float> coefficients, Span<float> scratch)
    {
        int width = JxlCoefficientOrder.StrategyWidths[strategy] * 8;
        int height = JxlCoefficientOrder.StrategyHeights[strategy] * 8;
        switch (strategy)
        {
            case 1:
                ForwardIdentity(pixels, pixelStride, coefficients);
                break;
            case 2:
                ForwardDct2(pixels, pixelStride, coefficients, scratch);
                break;
            case 3:
                ForwardDct4(pixels, pixelStride, coefficients, scratch);
                break;
            case 12:
            case 13:
                ForwardDct4By8(pixels, pixelStride, coefficients, strategy == 12, scratch);
                break;
            case >= 14 and <= 17:
                ForwardAfv(pixels, pixelStride, coefficients, strategy - 14, scratch);
                break;
            default:
                ForwardDct(pixels, pixelStride, height, width, coefficients, scratch[..(width * height)], scratch[(width * height)..]);
                break;
        }
    }

    /// <summary>
    /// Applies the normalized forward DCT8 to two blocks that are adjacent in one row of samples.
    /// </summary>
    /// <param name="pixels">The first sample of the first block. Each of the 8 rows holds at least 16 samples.</param>
    /// <param name="pixelStride">The distance between two source rows, in floats.</param>
    /// <param name="first">
    /// The 64 coefficients of the first block, in the layout of <see cref="TransformFromPixels(byte, ReadOnlySpan{float}, int, Span{float}, Span{float})"/>.
    /// </param>
    /// <param name="second">The 64 coefficients of the second block, which starts 8 samples after the first block.</param>
    /// <param name="scratch">Reusable storage of at least <see cref="GetScratchLength"/> floats for the DCT8.</param>
    /// <remarks>
    /// The result is the same as one <see cref="TransformFromPixels(byte, ReadOnlySpan{float}, int, Span{float}, Span{float})"/> call with the
    /// DCT8 strategy for each block.
    /// </remarks>
    public static void TransformFromPixels(ReadOnlySpan<float> pixels, int pixelStride, Span<float> first, Span<float> second, Span<float> scratch)
    {
        if (Vector512.IsHardwareAccelerated)
        {
            ref float source = ref MemoryMarshal.GetReference(pixels);
            TransformBlock<ForwardTransformOperator>(
                ref source,
                ref Unsafe.Add(ref source, 8),
                (uint)pixelStride,
                ref MemoryMarshal.GetReference(first),
                ref MemoryMarshal.GetReference(second),
                8);

            return;
        }

        // The Vector512 form needs two blocks. Without it, each block uses the Vector256 or Vector128 form, or the general path.
        ForwardDct(pixels, pixelStride, 8, 8, first, scratch[..64], scratch[64..]);
        ForwardDct(pixels[8..], pixelStride, 8, 8, second, scratch[..64], scratch[64..]);
    }

    /// <summary>
    /// Restores the samples of one complete coefficient block, as <see cref="TransformFromPixels(byte, ReadOnlySpan{float}, int, Span{float}, Span{float})"/>
    /// writes it.
    /// </summary>
    /// <param name="strategy">The raw strategy, from zero through twenty-six.</param>
    /// <param name="coefficients">The complete coefficient block, with its low frequencies. The method overwrites it.</param>
    /// <param name="destination">The spatial output from the transform origin.</param>
    /// <param name="destinationStride">The destination row stride in floats.</param>
    /// <param name="scratch">Reusable storage of at least <see cref="GetScratchLength"/> floats. It must not overlap the input or output.</param>
    /// <remarks>
    /// <see cref="Transform(byte, Span{float}, Buffer2DRegion{float}, Span{float}, int, Span{float})"/> first replaces the low frequencies
    /// with values from the DC samples. This method uses the low frequencies of the block as they are. Thus the encoder can measure the
    /// spatial effect of an error in any coefficient.
    /// </remarks>
    public static void TransformToPixels(byte strategy, Span<float> coefficients, Span<float> destination, int destinationStride, Span<float> scratch)
    {
        int width = JxlCoefficientOrder.StrategyWidths[strategy] * 8;
        int height = JxlCoefficientOrder.StrategyHeights[strategy] * 8;
        switch (strategy)
        {
            case 1:
                InverseIdentity(coefficients, destination, destinationStride);
                break;
            case 2:
                InverseDct2(coefficients, destination, destinationStride, scratch);
                break;
            case 3:
                InverseDct4(coefficients, destination, destinationStride, scratch);
                break;
            case 12:
            case 13:
                InverseDct4By8(coefficients, destination, destinationStride, strategy == 12, scratch);
                break;
            case >= 14 and <= 17:
                InverseAfv(coefficients, destination, destinationStride, strategy - 14, scratch);
                break;
            default:
                InverseDct(coefficients, height, width, destination, destinationStride, scratch);
                break;
        }
    }

    /// <summary>
    /// Writes the four interleaved four-by-four identity blocks and their shared four-coefficient DC transform.
    /// </summary>
    /// <param name="pixels">The eight-by-eight spatial block.</param>
    /// <param name="stride">The source row stride.</param>
    /// <param name="coefficients">The complete coefficient block.</param>
    private static void ForwardIdentity(ReadOnlySpan<float> pixels, int stride, Span<float> coefficients)
    {
        // Each 4x4 quadrant predicts from its own sample at (1, 1).
        float tlCenter = pixels[stride + 1];
        float trCenter = pixels[stride + 5];
        float blCenter = pixels[(5 * stride) + 1];
        float brCenter = pixels[(5 * stride) + 5];

        // For local row y, spatial rows y and y + 4 become coefficient rows 2*y and 2*y + 1.
        // Each coefficient row alternates L0, R0, L1, R1, L2, R2, L3, R3 from the adjacent quadrants.
        // The SIMD paths cover both complete rows without alignment requirements or a scalar tail.
        ref float input = ref MemoryMarshal.GetReference(pixels);
        ref float output = ref MemoryMarshal.GetReference(coefficients);

        if (Vector512.IsHardwareAccelerated)
        {
            // The low and high halves hold the top and bottom spatial rows.
            Vector512<float> centers = Vector512.Create(
                Vector256.Create(Vector128.Create(tlCenter), Vector128.Create(trCenter)),
                Vector256.Create(Vector128.Create(blCenter), Vector128.Create(brCenter)));

            Vector128<float> sums = Vector128<float>.Zero;
            for (int y = 0; y < 4; y++)
            {
                ref float top = ref Unsafe.Add(ref input, y * stride);
                ref float bottom = ref Unsafe.Add(ref top, 4 * stride);
                Vector512<float> samples = Vector512.Create(Vector256.LoadUnsafe(ref top), Vector256.LoadUnsafe(ref bottom));

                sums = IdentityOperator.Invoke(ref samples, centers, sums, false);

                // The arithmetic leaves the residuals in spatial order. Apply the coefficient layout before storing.
                CoefficientLayoutOperator.Invoke(ref samples, true);
                samples.StoreUnsafe(ref Unsafe.Add(ref output, y * 16));
            }

            StoreIdentityMeans(coefficients, sums);
        }
        else if (Vector256.IsHardwareAccelerated)
        {
            // A shuffled register alternates the left and right quadrants at each column, in coefficient order.
            Vector128<float> topPair = Vector128.Create(tlCenter, trCenter, tlCenter, trCenter);
            Vector128<float> bottomPair = Vector128.Create(blCenter, brCenter, blCenter, brCenter);
            Vector256<float> topCenters = Vector256.Create(topPair, topPair);
            Vector256<float> bottomCenters = Vector256.Create(bottomPair, bottomPair);
            Vector128<float> sums = Vector128<float>.Zero;
            for (int y = 0; y < 4; y++)
            {
                ref float top = ref Unsafe.Add(ref input, y * stride);
                ref float bottom = ref Unsafe.Add(ref top, 4 * stride);
                Vector256<float> upper = Vector256.LoadUnsafe(ref top);
                Vector256<float> lower = Vector256.LoadUnsafe(ref bottom);
                CoefficientLayoutOperator.Invoke(ref upper, true);
                CoefficientLayoutOperator.Invoke(ref lower, true);

                sums = IdentityOperator.Invoke(ref upper, ref lower, topCenters, bottomCenters, sums, false);

                // This path already holds the residuals in coefficient order, so each row can be stored directly.
                upper.StoreUnsafe(ref Unsafe.Add(ref output, y * 16));
                lower.StoreUnsafe(ref Unsafe.Add(ref output, (y * 16) + 8));
            }

            StoreIdentityMeans(coefficients, sums);
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            // Each register carries one quadrant row. Its predictor is constant across all four rows.
            Vector128<float> tlBroadcast = Vector128.Create(tlCenter);
            Vector128<float> trBroadcast = Vector128.Create(trCenter);
            Vector128<float> blBroadcast = Vector128.Create(blCenter);
            Vector128<float> brBroadcast = Vector128.Create(brCenter);
            Vector128<float> sums = Vector128<float>.Zero;
            for (int y = 0; y < 4; y++)
            {
                ref float top = ref Unsafe.Add(ref input, y * stride);
                ref float bottom = ref Unsafe.Add(ref top, 4 * stride);
                Vector128<float> tl = Vector128.LoadUnsafe(ref top);
                Vector128<float> tr = Vector128.LoadUnsafe(ref Unsafe.Add(ref top, 4));
                Vector128<float> bl = Vector128.LoadUnsafe(ref bottom);
                Vector128<float> br = Vector128.LoadUnsafe(ref Unsafe.Add(ref bottom, 4));

                sums = IdentityOperator.Invoke(ref tl, ref tr, ref bl, ref br, tlBroadcast, trBroadcast, blBroadcast, brBroadcast, sums, false);

                // Reorder both alternating coefficient rows before placing their two halves in the block.
                CoefficientLayoutOperator.Invoke(ref tl, ref tr, true);
                CoefficientLayoutOperator.Invoke(ref bl, ref br, true);

                ref float row = ref Unsafe.Add(ref output, y * 16);
                tl.StoreUnsafe(ref row);
                tr.StoreUnsafe(ref Unsafe.Add(ref row, 4));
                bl.StoreUnsafe(ref Unsafe.Add(ref row, 8));
                br.StoreUnsafe(ref Unsafe.Add(ref row, 12));
            }

            StoreIdentityMeans(coefficients, sums);
        }
        else
        {
            // Keep the two quadrant sums independent. Visits within each quadrant stay in row-major order.
            for (int by = 0; by < 2; by++)
            {
                float leftCenter = by == 0 ? tlCenter : blCenter;
                float rightCenter = by == 0 ? trCenter : brCenter;
                int origin = by * 4 * stride;
                int first = by * 8;
                float leftSum = 0F;
                float rightSum = 0F;
                for (int y = 0; y < 4; y++)
                {
                    // Load a full spatial row: the left four samples followed by the right four.
                    int row = origin + (y * stride);
                    float v0 = pixels[row];
                    float v1 = pixels[row + 1];
                    float v2 = pixels[row + 2];
                    float v3 = pixels[row + 3];
                    float v4 = pixels[row + 4];
                    float v5 = pixels[row + 5];
                    float v6 = pixels[row + 6];
                    float v7 = pixels[row + 7];

                    leftSum = IdentityOperator.Invoke(ref v0, ref v1, ref v2, ref v3, leftCenter, leftSum, false);
                    rightSum = IdentityOperator.Invoke(ref v4, ref v5, ref v6, ref v7, rightCenter, rightSum, false);

                    // Reorder the residuals before storage so the loop writes eight consecutive coefficients.
                    CoefficientLayoutOperator.Invoke(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7, true);
                    int offset = first + (y * 16);
                    coefficients[offset] = v0;
                    coefficients[offset + 1] = v1;
                    coefficients[offset + 2] = v2;
                    coefficients[offset + 3] = v3;
                    coefficients[offset + 4] = v4;
                    coefficients[offset + 5] = v5;
                    coefficients[offset + 6] = v6;
                    coefficients[offset + 7] = v7;
                }

                StoreIdentityMean(coefficients, first, leftSum * (1F / 16F));
                StoreIdentityMean(coefficients, first + 1, rightSum * (1F / 16F));
            }
        }

        // The bitstream stores the DC transform of the four quadrant means.
        MixSubBlockDcs(coefficients);
    }

    /// <summary>
    /// Normalizes the four sums and writes the means in coefficient order.
    /// </summary>
    /// <param name="coefficients">The full coefficient block.</param>
    /// <param name="sums">The sums in top-left, top-right, bottom-left and bottom-right order.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreIdentityMeans(Span<float> coefficients, Vector128<float> sums)
    {
        // There are 16 samples per quadrant. The mean replaces its first residual in the interleaved block.
        Vector128<float> means = sums * (1F / 16F);
        StoreIdentityMean(coefficients, 0, means.GetElement(0));
        StoreIdentityMean(coefficients, 1, means.GetElement(1));
        StoreIdentityMean(coefficients, 8, means.GetElement(2));
        StoreIdentityMean(coefficients, 9, means.GetElement(3));
    }

    /// <summary>
    /// Writes a quadrant mean and moves the residual displaced by it to the center slot.
    /// </summary>
    /// <param name="coefficients">The full coefficient block.</param>
    /// <param name="first">The first coefficient of the quadrant.</param>
    /// <param name="mean">The mean of the quadrant samples.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreIdentityMean(Span<float> coefficients, int first, float mean)
    {
        // The residual of the center is zero. Its slot at (1, 1) is 16 + 2 coefficients after the first slot.
        coefficients[first + 18] = coefficients[first];
        coefficients[first] = mean;
    }

    /// <summary>
    /// Applies the hierarchical two-by-two transform at the eight-by-eight, four-by-four and two-by-two levels.
    /// </summary>
    /// <param name="pixels">The eight-by-eight spatial block.</param>
    /// <param name="stride">The source row stride.</param>
    /// <param name="coefficients">The complete coefficient block.</param>
    /// <param name="scratch">One 64-float staging plane.</param>
    private static void ForwardDct2(ReadOnlySpan<float> pixels, int stride, Span<float> coefficients, Span<float> scratch)
    {
        // The first level reads pixels and can write directly to the coefficients. The smaller levels read the top-left quarter of
        // the previous output, so stage only the coefficients that they replace.
        Span<float> temporary = scratch[..64];
        ForwardDct2Level(pixels, stride, 8, coefficients);
        for (int size = 4; size >= 2; size /= 2)
        {
            ForwardDct2Level(coefficients, 8, size, temporary);
            for (int y = 0; y < size; y++)
            {
                temporary.Slice(y * 8, size).CopyTo(coefficients.Slice(y * 8, size));
            }
        }
    }

    /// <summary>
    /// Applies one level of the two-by-two transform to a square and writes the four frequency quadrants.
    /// </summary>
    /// <param name="source">The input square. It must be disjoint from <paramref name="coefficients"/>.</param>
    /// <param name="stride">The source row stride.</param>
    /// <param name="size">The square size: eight, four or two.</param>
    /// <param name="coefficients">The coefficient block. The method writes its top-left square of this size.</param>
    private static void ForwardDct2Level(ReadOnlySpan<float> source, int stride, int size, Span<float> coefficients)
    {
        const bool Inverse = false;
        int half = size / 2;
        if (size == 8)
        {
            ref float input = ref MemoryMarshal.GetReference(source);
            ref float output = ref MemoryMarshal.GetReference(coefficients);

            // A full level has sixteen independent 2x2 groups. Each spatial row pair contributes four groups.
            if (Vector512.IsHardwareAccelerated)
            {
                // Pack even source rows for the top two corners and odd source rows for the bottom two.
                // Deinterleaving preserves row order and puts the same corner of each 2x2 group in a corresponding lane.
                int step = 2 * stride;
                Vector512<float> a = LoadDct2SpatialRows(ref input, step);
                Vector512<float> b = LoadDct2SpatialRows(ref Unsafe.Add(ref input, 4 * stride), step);
                Vector512<float> c = LoadDct2SpatialRows(ref Unsafe.Add(ref input, stride), step);
                Vector512<float> d = LoadDct2SpatialRows(ref Unsafe.Add(ref input, 5 * stride), step);
                CoefficientLayoutOperator.Invoke(ref a, ref b, false);
                CoefficientLayoutOperator.Invoke(ref c, ref d, false);

                Dct2Operator.Invoke(ref a, ref b, ref c, ref d, Inverse);

                // Each result holds one 4x4 frequency quadrant. The origins (0, 0), (4, 0), (0, 4) and (4, 4)
                // are at offsets 0, 4, 32 and 36 in the enclosing eight-wide block.
                StoreDct2Quadrant(ref output, a);
                StoreDct2Quadrant(ref Unsafe.Add(ref output, 4), b);
                StoreDct2Quadrant(ref Unsafe.Add(ref output, 32), c);
                StoreDct2Quadrant(ref Unsafe.Add(ref output, 36), d);
                return;
            }

            if (Vector256.IsHardwareAccelerated)
            {
                // The two halves are successive spatial row pairs. Deinterleave puts the matching corner of each group in a lane.
                for (int y = 0; y < 4; y += 2)
                {
                    ref float top = ref Unsafe.Add(ref input, 2 * y * stride);
                    ref float bottom = ref Unsafe.Add(ref top, stride);
                    Vector256<float> a = Vector256.LoadUnsafe(ref top);
                    Vector256<float> b = Vector256.LoadUnsafe(ref Unsafe.Add(ref top, 2 * stride));
                    Vector256<float> c = Vector256.LoadUnsafe(ref bottom);
                    Vector256<float> d = Vector256.LoadUnsafe(ref Unsafe.Add(ref bottom, 2 * stride));
                    CoefficientLayoutOperator.Invoke(ref a, ref b, false);
                    CoefficientLayoutOperator.Invoke(ref c, ref d, false);

                    Dct2Operator.Invoke(ref a, ref b, ref c, ref d, Inverse);

                    // Each half holds four coefficients of one quadrant row. The two rows remain eight elements apart.
                    ref float row = ref Unsafe.Add(ref output, y * 8);
                    StoreDct2Quadrant(ref row, a);
                    StoreDct2Quadrant(ref Unsafe.Add(ref row, 4), b);
                    StoreDct2Quadrant(ref Unsafe.Add(ref row, 32), c);
                    StoreDct2Quadrant(ref Unsafe.Add(ref row, 36), d);
                }

                return;
            }

            if (Vector128.IsHardwareAccelerated)
            {
                for (int y = 0; y < 4; y++)
                {
                    ref float top = ref Unsafe.Add(ref input, 2 * y * stride);
                    ref float bottom = ref Unsafe.Add(ref top, stride);

                    // The layout operator separates the loaded rows into four corner registers, one group per lane.
                    Vector128<float> a = Vector128.LoadUnsafe(ref top);
                    Vector128<float> b = Vector128.LoadUnsafe(ref Unsafe.Add(ref top, 4));
                    Vector128<float> c = Vector128.LoadUnsafe(ref bottom);
                    Vector128<float> d = Vector128.LoadUnsafe(ref Unsafe.Add(ref bottom, 4));
                    CoefficientLayoutOperator.Invoke(ref a, ref b, false);
                    CoefficientLayoutOperator.Invoke(ref c, ref d, false);

                    Dct2Operator.Invoke(ref a, ref b, ref c, ref d, Inverse);

                    ref float row = ref Unsafe.Add(ref output, y * 8);
                    a.StoreUnsafe(ref row);
                    b.StoreUnsafe(ref Unsafe.Add(ref row, 4));
                    c.StoreUnsafe(ref Unsafe.Add(ref row, 32));
                    d.StoreUnsafe(ref Unsafe.Add(ref row, 36));
                }

                return;
            }
        }

        // Smaller levels visit only the top-left square of the preceding level. Its quadrant positions are relative
        // to that smaller square, but coefficient rows still use the stride of the enclosing 8x8 block.
        for (int y = 0; y < half; y++)
        {
            for (int x = 0; x < half; x++)
            {
                int top = (2 * y * stride) + (2 * x);
                int bottom = top + stride;
                float a = source[top];
                float b = source[top + 1];
                float c = source[bottom];
                float d = source[bottom + 1];
                Dct2Operator.Invoke(ref a, ref b, ref c, ref d, Inverse);

                coefficients[(y * 8) + x] = a;
                coefficients[(y * 8) + half + x] = b;
                coefficients[((y + half) * 8) + x] = c;
                coefficients[((y + half) * 8) + half + x] = d;
            }
        }
    }

    /// <summary>
    /// Loads the same side of two consecutive DCT2 row pairs.
    /// </summary>
    /// <param name="source">The first of eight samples in the first row.</param>
    /// <param name="step">The distance to the corresponding row of the next pair.</param>
    /// <returns>The earlier row in the low half and the later row in the high half.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> LoadDct2SpatialRows(ref float source, int step)
        => Vector512.Create(Vector256.LoadUnsafe(ref source), Vector256.LoadUnsafe(ref Unsafe.Add(ref source, step)));

    /// <summary>
    /// Stores two consecutive four-coefficient rows of one DCT2 quadrant.
    /// </summary>
    /// <param name="destination">The first coefficient of the first row.</param>
    /// <param name="values">The quadrant rows in low-to-high order.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreDct2Quadrant(ref float destination, Vector256<float> values)
    {
        values.GetLower().StoreUnsafe(ref destination);
        values.GetUpper().StoreUnsafe(ref Unsafe.Add(ref destination, 8));
    }

    /// <summary>
    /// Stores all four four-coefficient rows of one DCT2 quadrant.
    /// </summary>
    /// <param name="destination">The first coefficient of the quadrant.</param>
    /// <param name="values">The quadrant rows in low-to-high order.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreDct2Quadrant(ref float destination, Vector512<float> values)
    {
        StoreDct2Quadrant(ref destination, values.GetLower());
        StoreDct2Quadrant(ref Unsafe.Add(ref destination, 16), values.GetUpper());
    }

    /// <summary>
    /// Writes four interleaved four-by-four DCT blocks and their shared four-coefficient DC transform.
    /// </summary>
    /// <param name="pixels">The eight-by-eight spatial block.</param>
    /// <param name="stride">The source row stride.</param>
    /// <param name="coefficients">The complete coefficient block.</param>
    /// <param name="scratch">The subblock, the transpose plane and the axis storage of the shared DCT.</param>
    private static void ForwardDct4(ReadOnlySpan<float> pixels, int stride, Span<float> coefficients, Span<float> scratch)
    {
        if (Vector256.IsHardwareAccelerated)
        {
            ref float source = ref MemoryMarshal.GetReference(pixels);
            ref float destination = ref MemoryMarshal.GetReference(coefficients);
            Vector256<float> quarter = Vector256.Create(.25F);
            nuint rowStride = (uint)stride;
            for (nuint by = 0; by < 2; by++)
            {
                // The low and high halves hold the left and right 4x4 blocks. Each butterfly and transpose keeps the halves
                // independent. Normalize each axis separately, as in ForwardDct, to keep the same rounding.
                ref float row = ref Unsafe.Add(ref source, by * 4 * rowStride);
                Vector256<float> v0 = Vector256.LoadUnsafe(ref row);
                Vector256<float> v1 = Vector256.LoadUnsafe(ref row, rowStride);
                Vector256<float> v2 = Vector256.LoadUnsafe(ref row, 2 * rowStride);
                Vector256<float> v3 = Vector256.LoadUnsafe(ref row, 3 * rowStride);
                Forward4<Vector256<float>, Vector256Operator>(ref v0, ref v1, ref v2, ref v3);
                SimdUtils.Transpose4(v0 * quarter, v1 * quarter, v2 * quarter, v3 * quarter, out v0, out v1, out v2, out v3);
                Forward4<Vector256<float>, Vector256Operator>(ref v0, ref v1, ref v2, ref v3);
                v0 *= quarter;
                v1 *= quarter;
                v2 *= quarter;
                v3 *= quarter;

                // The left block owns even coefficient columns and the right block owns odd columns. The two block rows
                // alternate in the same way, so successive rows within this pair start 16 coefficients apart.
                ref float output = ref Unsafe.Add(ref destination, by * 8);
                SimdUtils.Interleave2(v0.GetLower(), v0.GetUpper(), ref output);
                SimdUtils.Interleave2(v1.GetLower(), v1.GetUpper(), ref Unsafe.Add(ref output, 16));
                SimdUtils.Interleave2(v2.GetLower(), v2.GetUpper(), ref Unsafe.Add(ref output, 32));
                SimdUtils.Interleave2(v3.GetLower(), v3.GetUpper(), ref Unsafe.Add(ref output, 48));
            }

            MixSubBlockDcs(coefficients);
            return;
        }

        Span<float> block = scratch[..16];
        Span<float> temporary = scratch.Slice(16, 16);
        Span<float> axes = scratch[32..];
        for (int by = 0; by < 2; by++)
        {
            for (int bx = 0; bx < 2; bx++)
            {
                ForwardDct(pixels[((by * 4 * stride) + (bx * 4))..], stride, 4, 4, block, temporary, axes);

                // Quadrant (bx, by) owns every second coefficient row and column, from offset (bx, by).
                for (int y = 0; y < 4; y++)
                {
                    for (int x = 0; x < 4; x++)
                    {
                        coefficients[((by + (y * 2)) * 8) + bx + (x * 2)] = block[(y * 4) + x];
                    }
                }
            }
        }

        MixSubBlockDcs(coefficients);
    }

    /// <summary>
    /// Writes two four-by-eight DCT blocks in the requested spatial orientation, with their shared two-coefficient DC transform.
    /// </summary>
    /// <param name="pixels">The eight-by-eight spatial block.</param>
    /// <param name="stride">The source row stride.</param>
    /// <param name="coefficients">The complete coefficient block.</param>
    /// <param name="horizontal">Whether each subblock has eight columns and four rows.</param>
    /// <param name="scratch">The subblock, the transpose plane and the axis storage of the shared DCT.</param>
    private static void ForwardDct4By8(ReadOnlySpan<float> pixels, int stride, Span<float> coefficients, bool horizontal, Span<float> scratch)
    {
        Span<float> block = scratch[..32];
        Span<float> temporary = scratch.Slice(32, 32);
        Span<float> axes = scratch[64..];
        for (int index = 0; index < 2; index++)
        {
            // Both orientations give four rows of eight coefficients, because the longer frequency axis is contiguous.
            // Subblock index owns the coefficient rows index, index + 2, index + 4 and index + 6.
            int offset = horizontal ? index * 4 * stride : index * 4;
            ForwardDct(pixels[offset..], stride, horizontal ? 4 : 8, horizontal ? 8 : 4, block, temporary, axes);
            for (int y = 0; y < 4; y++)
            {
                block.Slice(y * 8, 8).CopyTo(coefficients.Slice(((2 * y) + index) * 8, 8));
            }
        }

        float first = coefficients[0];
        float second = coefficients[8];
        coefficients[0] = (first + second) * .5F;
        coefficients[8] = (first - second) * .5F;
    }

    /// <summary>
    /// Writes the AFV quadrant, the four-by-four DCT beside it and the four-by-eight DCT of the other half.
    /// </summary>
    /// <param name="pixels">The eight-by-eight spatial block.</param>
    /// <param name="stride">The source row stride.</param>
    /// <param name="coefficients">The complete coefficient block.</param>
    /// <param name="kind">The horizontal and vertical AFV reflection bits.</param>
    /// <param name="scratch">The subblocks, the AFV output, the transpose plane and the axis storage of the shared DCT.</param>
    private static void ForwardAfv(ReadOnlySpan<float> pixels, int stride, Span<float> coefficients, int kind, Span<float> scratch)
    {
        int quadrantX = kind & 1;
        int quadrantY = kind / 2;
        Span<float> block = scratch[..32];
        Span<float> afv = scratch.Slice(32, 16);
        Span<float> temporary = scratch.Slice(48, 32);
        Span<float> axes = scratch[80..];

        // The AFV basis is defined for the top-left corner. Reflect the samples of the other corners into that orientation.
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                int targetY = quadrantY == 0 ? y : 3 - y;
                int targetX = quadrantX == 0 ? x : 3 - x;
                block[(targetY * 4) + targetX] = pixels[(((quadrantY * 4) + y) * stride) + (quadrantX * 4) + x];
            }
        }

        // Even rows and even columns hold the AFV coefficients.
        ForwardAfvBasis(block[..16], afv);
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                coefficients[(y * 16) + (x * 2)] = afv[(y * 4) + x];
            }
        }

        // Even rows and odd columns hold the 4x4 DCT of the quadrant beside the AFV quadrant.
        ForwardDct(pixels[((quadrantY * 4 * stride) + ((1 - quadrantX) * 4))..], stride, 4, 4, block[..16], temporary[..16], axes);
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                coefficients[(y * 16) + (x * 2) + 1] = block[(y * 4) + x];
            }
        }

        // Odd rows hold the 4x8 DCT of the other half of the block.
        ForwardDct(pixels[((1 - quadrantY) * 4 * stride)..], stride, 4, 8, block, temporary, axes);
        for (int y = 0; y < 4; y++)
        {
            block.Slice(y * 8, 8).CopyTo(coefficients.Slice(((2 * y) + 1) * 8, 8));
        }

        // Mix the three DC values. The AFV DC is four times the quadrant mean, so it gets the extra 1/4 scale.
        float afvDc = coefficients[0] * .25F;
        float dct4Dc = coefficients[1];
        float dct4By8Dc = coefficients[8];
        coefficients[0] = ((afvDc + dct4Dc) + (2 * dct4By8Dc)) * .25F;
        coefficients[1] = (afvDc - dct4Dc) * .5F;
        coefficients[8] = ((afvDc + dct4Dc) - (2 * dct4By8Dc)) * .25F;
    }

    /// <summary>
    /// Evaluates the forward AFV basis with independent coefficients in SIMD lanes.
    /// </summary>
    /// <param name="pixels">The sixteen reflected spatial samples in row-major order.</param>
    /// <param name="coefficients">The sixteen AFV coefficients.</param>
    private static void ForwardAfvBasis(ReadOnlySpan<float> pixels, Span<float> coefficients)
    {
        if (Vector512.IsHardwareAccelerated)
        {
            AfvForwardColumns<Vector512<float>, Vector512Operator>(pixels, coefficients);
        }
        else if (Vector256.IsHardwareAccelerated)
        {
            AfvForwardColumns<Vector256<float>, Vector256Operator>(pixels, coefficients);
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            AfvForwardColumns<Vector128<float>, Vector128Operator>(pixels, coefficients);
        }
        else
        {
            AfvForwardColumns<float, ScalarOperator>(pixels, coefficients);
        }
    }

    /// <summary>
    /// Evaluates complete SIMD batches of the sixteen independent AFV coefficients.
    /// </summary>
    /// <typeparam name="TLanes">The scalar or SIMD storage.</typeparam>
    /// <typeparam name="TOperator">The lane arithmetic.</typeparam>
    /// <param name="pixels">The sixteen reflected spatial samples.</param>
    /// <param name="coefficients">The sixteen AFV coefficients.</param>
    private static void AfvForwardColumns<TLanes, TOperator>(ReadOnlySpan<float> pixels, Span<float> coefficients)
        where TLanes : unmanaged
        where TOperator : struct, ILaneOperator<TLanes>
    {
        ReadOnlySpan<float> basis = AfvForwardBasis;
        ref float weights = ref MemoryMarshal.GetReference(basis);
        ref float output = ref MemoryMarshal.GetReference(coefficients);
        int lanes = Unsafe.SizeOf<TLanes>() / sizeof(float);
        for (int coefficient = 0; coefficient < 16; coefficient += lanes)
        {
            // Lane i holds coefficient (coefficient + i). Each basis row is one spatial position, so a lane batch of that row
            // holds the weights of one sample for consecutive coefficients. Sixteen is a multiple of every lane count.
            // Scalar equivalence: coefficient k is the sum over the positions p of pixels[p] * basis[p * 16 + k].
            TLanes sum = default;
            for (int position = 0; position < 16; position++)
            {
                TLanes weight = TOperator.Load(ref Unsafe.Add(ref weights, (nuint)((position * 16) + coefficient)));
                sum = TOperator.MultiplyAdd(weight, pixels[position], sum);
            }

            TOperator.Store(sum, ref Unsafe.Add(ref output, (nuint)coefficient));
        }
    }

    /// <summary>
    /// Replaces the DC values of the four spatial subblocks with their two-by-two transform. <see cref="GetSubBlockDcs"/> is the inverse.
    /// </summary>
    /// <param name="coefficients">
    /// The coefficient block. Positions 0, 1, 8 and 9 hold the top-left, top-right, bottom-left and bottom-right DC values.
    /// </param>
    private static void MixSubBlockDcs(Span<float> coefficients)
    {
        float topLeft = coefficients[0];
        float topRight = coefficients[1];
        float bottomLeft = coefficients[8];
        float bottomRight = coefficients[9];
        coefficients[0] = (((topLeft + topRight) + bottomLeft) + bottomRight) * .25F;
        coefficients[1] = (((topLeft + topRight) - bottomLeft) - bottomRight) * .25F;
        coefficients[8] = (((topLeft - topRight) + bottomLeft) - bottomRight) * .25F;
        coefficients[9] = (((topLeft - topRight) - bottomLeft) + bottomRight) * .25F;
    }
}
