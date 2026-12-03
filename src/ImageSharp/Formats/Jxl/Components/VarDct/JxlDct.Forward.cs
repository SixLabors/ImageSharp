// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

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
        // Each 4x4 quadrant stores its samples minus the sample at (1, 1), at every second row and column of the block.
        // The (1, 1) position carries the (0, 0) difference instead, and the (0, 0) position carries the quadrant mean.
        for (int y = 0; y < 2; y++)
        {
            for (int x = 0; x < 2; x++)
            {
                int origin = (y * 4 * stride) + (x * 4);
                float center = pixels[origin + stride + 1];
                float sum = 0F;
                for (int iy = 0; iy < 4; iy++)
                {
                    for (int ix = 0; ix < 4; ix++)
                    {
                        sum += pixels[origin + (iy * stride) + ix];
                    }
                }

                for (int iy = 0; iy < 4; iy++)
                {
                    for (int ix = 0; ix < 4; ix++)
                    {
                        if (ix != 1 || iy != 1)
                        {
                            coefficients[((y + (iy * 2)) * 8) + x + (ix * 2)] = pixels[origin + (iy * stride) + ix] - center;
                        }
                    }
                }

                coefficients[((y + 2) * 8) + x + 2] = coefficients[(y * 8) + x];
                coefficients[(y * 8) + x] = sum * (1F / 16F);
            }
        }

        MixSubBlockDcs(coefficients);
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
        // Each level halves the size of its input square. The next level reads the top-left quarter of the previous output in place.
        Span<float> temporary = scratch[..64];
        ForwardDct2Level(pixels, stride, 8, coefficients, temporary);
        ForwardDct2Level(coefficients, 8, 4, coefficients, temporary);
        ForwardDct2Level(coefficients, 8, 2, coefficients, temporary);
    }

    /// <summary>
    /// Applies one level of the two-by-two transform to a square and writes the four frequency quadrants.
    /// </summary>
    /// <param name="source">The input square. It can be the top-left corner of <paramref name="coefficients"/>.</param>
    /// <param name="stride">The source row stride.</param>
    /// <param name="size">The square size: eight, four or two.</param>
    /// <param name="coefficients">The coefficient block. The method writes its top-left square of this size.</param>
    /// <param name="temporary">One 64-float staging plane. The method reads all source values before the first output write.</param>
    private static void ForwardDct2Level(ReadOnlySpan<float> source, int stride, int size, Span<float> coefficients, Span<float> temporary)
    {
        int half = size / 2;
        if (half == Vector128<float>.Count && Vector128.IsHardwareAccelerated)
        {
            ref float input = ref MemoryMarshal.GetReference(source);
            ref float output = ref MemoryMarshal.GetReference(temporary);
            Vector128<float> quarter = Vector128.Create(.25F);
            for (int y = 0; y < half; y++)
            {
                ref float top = ref Unsafe.Add(ref input, (nuint)(2 * y * stride));
                ref float bottom = ref Unsafe.Add(ref input, (nuint)(((2 * y) + 1) * stride));
                Vector128<int> topLower = Vector128.LoadUnsafe(ref top).AsInt32();
                Vector128<int> topUpper = Vector128.LoadUnsafe(ref top, 4).AsInt32();
                Vector128<int> bottomLower = Vector128.LoadUnsafe(ref bottom).AsInt32();
                Vector128<int> bottomUpper = Vector128.LoadUnsafe(ref bottom, 4).AsInt32();

                // Each eight-sample row holds four horizontal pairs. Deinterleave puts the left and the right sample of the
                // four pairs in separate registers. Thus lane x holds the 2x2 group x: c00 and c01 above, c10 and c11 below.
                // The integer views only move the float bits.
                SimdUtils.Deinterleave2(topLower, topUpper, out Vector128<int> topLeft, out Vector128<int> topRight);
                SimdUtils.Deinterleave2(bottomLower, bottomUpper, out Vector128<int> bottomLeft, out Vector128<int> bottomRight);
                Vector128<float> c00 = topLeft.AsSingle();
                Vector128<float> c01 = topRight.AsSingle();
                Vector128<float> c10 = bottomLeft.AsSingle();
                Vector128<float> c11 = bottomRight.AsSingle();

                // The four quadrants of the output row pair. The addition order is that of the scalar path below.
                ((((c00 + c01) + c10) + c11) * quarter).StoreUnsafe(ref output, (nuint)(y * 8));
                ((((c00 + c01) - c10) - c11) * quarter).StoreUnsafe(ref output, (nuint)((y * 8) + half));
                ((((c00 - c01) + c10) - c11) * quarter).StoreUnsafe(ref output, (nuint)((y + half) * 8));
                ((((c00 - c01) - c10) + c11) * quarter).StoreUnsafe(ref output, (nuint)(((y + half) * 8) + half));
            }
        }
        else
        {
            for (int y = 0; y < half; y++)
            {
                for (int x = 0; x < half; x++)
                {
                    float c00 = source[(2 * y * stride) + (2 * x)];
                    float c01 = source[(2 * y * stride) + (2 * x) + 1];
                    float c10 = source[(((2 * y) + 1) * stride) + (2 * x)];
                    float c11 = source[(((2 * y) + 1) * stride) + (2 * x) + 1];
                    temporary[(y * 8) + x] = (((c00 + c01) + c10) + c11) * .25F;
                    temporary[(y * 8) + half + x] = (((c00 + c01) - c10) - c11) * .25F;
                    temporary[((y + half) * 8) + x] = (((c00 - c01) + c10) - c11) * .25F;
                    temporary[((y + half) * 8) + half + x] = (((c00 - c01) - c10) + c11) * .25F;
                }
            }
        }

        for (int y = 0; y < size; y++)
        {
            temporary.Slice(y * 8, size).CopyTo(coefficients.Slice(y * 8, size));
        }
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
