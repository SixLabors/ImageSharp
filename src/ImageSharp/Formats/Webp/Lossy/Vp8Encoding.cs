// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Methods for encoding a VP8 frame.
/// </summary>
internal static partial class Vp8Encoding
{
    /// <summary>
    /// The inverse transform multiplier sqrt(2) * cos(pi / 8) in 16.16 fixed point.
    /// </summary>
    private const int KC1 = 20091 + (1 << 16);

    /// <summary>
    /// The inverse transform multiplier sqrt(2) * sin(pi / 8) in 16.16 fixed point.
    /// </summary>
    private const int KC2 = 35468;

    /// <summary>
    /// The clip table: entry 255 + v is v clamped to 0 to 255, for v from -255 to 510.
    /// </summary>
    private static readonly byte[] Clip1 = GetClip1(); // clips [-255,510] to [0,255]

    /// <summary>
    /// The offset of the intra 16x16 DC prediction in the prediction buffer.
    /// </summary>
    private const int I16DC16 = 0 * 16 * WebpConstants.Bps;

    /// <summary>
    /// The offset of the intra 16x16 true motion prediction in the prediction buffer.
    /// </summary>
    private const int I16TM16 = I16DC16 + 16;

    /// <summary>
    /// The offset of the intra 16x16 vertical prediction in the prediction buffer.
    /// </summary>
    private const int I16VE16 = 1 * 16 * WebpConstants.Bps;

    /// <summary>
    /// The offset of the intra 16x16 horizontal prediction in the prediction buffer.
    /// </summary>
    private const int I16HE16 = I16VE16 + 16;

    /// <summary>
    /// The offset of the chroma DC prediction in the prediction buffer. The V prediction starts 8 samples after the U prediction.
    /// </summary>
    private const int C8DC8 = 2 * 16 * WebpConstants.Bps;

    /// <summary>
    /// The offset of the chroma true motion prediction in the prediction buffer.
    /// </summary>
    private const int C8TM8 = C8DC8 + (1 * 16);

    /// <summary>
    /// The offset of the chroma vertical prediction in the prediction buffer.
    /// </summary>
    private const int C8VE8 = (2 * 16 * WebpConstants.Bps) + (8 * WebpConstants.Bps);

    /// <summary>
    /// The offset of the chroma horizontal prediction in the prediction buffer.
    /// </summary>
    private const int C8HE8 = C8VE8 + (1 * 16);

    /// <summary>
    /// The offsets of the intra 16x16 predictions in the prediction buffer, indexed by the intra 16x16 mode.
    /// </summary>
    public static readonly int[] Vp8I16ModeOffsets = [I16DC16, I16TM16, I16VE16, I16HE16];

    /// <summary>
    /// The offsets of the chroma predictions in the prediction buffer, indexed by the chroma mode.
    /// </summary>
    public static readonly int[] Vp8UvModeOffsets = [C8DC8, C8TM8, C8VE8, C8HE8];

    /// <summary>
    /// The offset of the intra 4x4 DC prediction in the prediction buffer.
    /// </summary>
    private const int I4DC4 = (3 * 16 * WebpConstants.Bps) + 0;

    /// <summary>
    /// The offset of the intra 4x4 true motion prediction in the prediction buffer.
    /// </summary>
    private const int I4TM4 = I4DC4 + 4;

    /// <summary>
    /// The offset of the intra 4x4 vertical prediction in the prediction buffer.
    /// </summary>
    private const int I4VE4 = I4DC4 + 8;

    /// <summary>
    /// The offset of the intra 4x4 horizontal prediction in the prediction buffer.
    /// </summary>
    private const int I4HE4 = I4DC4 + 12;

    /// <summary>
    /// The offset of the intra 4x4 down-right prediction in the prediction buffer.
    /// </summary>
    private const int I4RD4 = I4DC4 + 16;

    /// <summary>
    /// The offset of the intra 4x4 vertical-right prediction in the prediction buffer.
    /// </summary>
    private const int I4VR4 = I4DC4 + 20;

    /// <summary>
    /// The offset of the intra 4x4 down-left prediction in the prediction buffer.
    /// </summary>
    private const int I4LD4 = I4DC4 + 24;

    /// <summary>
    /// The offset of the intra 4x4 vertical-left prediction in the prediction buffer.
    /// </summary>
    private const int I4VL4 = I4DC4 + 28;

    /// <summary>
    /// The offset of the intra 4x4 horizontal-down prediction in the prediction buffer.
    /// </summary>
    private const int I4HD4 = (3 * 16 * WebpConstants.Bps) + (4 * WebpConstants.Bps);

    /// <summary>
    /// The offset of the intra 4x4 horizontal-up prediction in the prediction buffer.
    /// </summary>
    private const int I4HU4 = I4HD4 + 4;

    /// <summary>
    /// The offsets of the intra 4x4 predictions in the prediction buffer, indexed by the intra 4x4 mode.
    /// Modes 2k and 2k + 1 are side by side, so the prediction of mode 2k + 1 starts 4 samples after the prediction of mode 2k.
    /// </summary>
    public static readonly int[] Vp8I4ModeOffsets = [I4DC4, I4TM4, I4VE4, I4HE4, I4RD4, I4VR4, I4LD4, I4VL4, I4HD4, I4HU4
    ];

    /// <summary>
    /// Creates the clip table <see cref="Clip1"/>.
    /// </summary>
    /// <returns>The 766 entries: entry 255 + v is v clamped to 0 to 255.</returns>
    private static byte[] GetClip1()
    {
        byte[] clip1 = new byte[255 + 510 + 1];

        for (int i = -255; i <= 255 + 255; i++)
        {
            clip1[255 + i] = Clip8b(i);
        }

        return clip1;
    }

    // Transforms (Paragraph 14.4)

    /// <summary>
    /// Adds the inverse transforms of two horizontally adjacent 4x4 blocks to their predictions.
    /// </summary>
    /// <param name="reference">
    /// The first prediction sample. Each row has the 4 samples of the left block, then the 4 samples of the right block.
    /// The rows have a stride of <see cref="WebpConstants.Bps"/>.
    /// </param>
    /// <param name="input">The first of the 32 coefficients: 16 of the left block, then 16 of the right block.</param>
    /// <param name="dst">The first destination sample, with the same layout as <paramref name="reference"/>.</param>
    /// <param name="scratch">The first of the 16 scratch integers of the scalar path.</param>
    public static void ITransformTwo(ref byte reference, ref short input, ref byte dst, ref int scratch)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            // This implementation makes use of 16-bit fixed point versions of two
            // multiply constants:
            //    K1 = sqrt(2) * cos (pi/8) ~= 85627 / 2^16
            //    K2 = sqrt(2) * sin (pi/8) ~= 35468 / 2^16
            //
            // To be able to use signed 16-bit integers, we use the following trick to
            // have constants within range:
            // - Associated constants are obtained by subtracting the 16-bit fixed point
            //   version of one:
            //      k = K - (1 << 16)  =>  K = k + (1 << 16)
            //      K1 = 85267  =>  k1 =  20091
            //      K2 = 35468  =>  k2 = -30068
            // - The multiplication of a variable by a constant become the sum of the
            //   variable and the multiplication of that variable by the associated
            //   constant:
            //      (x * K) >> 16 = (x * (k + (1 << 16))) >> 16 = ((x * k ) >> 16) + x

            // Coefficient row r of the left block goes to lanes 0 to 3, and row r of the right block to lanes 4 to 7. Then residual row r holds the
            // 8 residuals of sample row r, because the two blocks are side by side in the row.
            LossyUtils.InverseTransform(
                Vector128.Create(LossyUtils.ReadCoefficientRow(ref input, 0), LossyUtils.ReadCoefficientRow(ref input, 16)).AsInt16(),
                Vector128.Create(LossyUtils.ReadCoefficientRow(ref input, 4), LossyUtils.ReadCoefficientRow(ref input, 20)).AsInt16(),
                Vector128.Create(LossyUtils.ReadCoefficientRow(ref input, 8), LossyUtils.ReadCoefficientRow(ref input, 24)).AsInt16(),
                Vector128.Create(LossyUtils.ReadCoefficientRow(ref input, 12), LossyUtils.ReadCoefficientRow(ref input, 28)).AsInt16(),
                out Vector128<short> row0,
                out Vector128<short> row1,
                out Vector128<short> row2,
                out Vector128<short> row3);

            // Each row of the predictions is 8 bytes: 4 of the left block, then 4 of the right block.
            AddResiduals8(ref reference, ref dst, 0, row0);
            AddResiduals8(ref reference, ref dst, WebpConstants.Bps, row1);
            AddResiduals8(ref reference, ref dst, 2 * WebpConstants.Bps, row2);
            AddResiduals8(ref reference, ref dst, 3 * WebpConstants.Bps, row3);
        }
        else
        {
            ITransformOne(ref reference, ref input, ref dst, ref scratch);
            ITransformOne(ref Unsafe.Add(ref reference, (nuint)4), ref Unsafe.Add(ref input, (nuint)16), ref Unsafe.Add(ref dst, (nuint)4), ref scratch);
        }
    }

    /// <summary>
    /// Adds the inverse transform of one 4x4 block to its prediction.
    /// </summary>
    /// <param name="reference">The first prediction sample. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="input">The first of the 16 coefficients.</param>
    /// <param name="dst">The first destination sample, with the same layout as <paramref name="reference"/>.</param>
    /// <param name="scratch">The first of the 16 scratch integers of the scalar path.</param>
    public static void ITransformOne(ref byte reference, ref short input, ref byte dst, ref int scratch)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            // Coefficient row r goes to lanes 0 to 3. Lanes 4 to 7 are not defined. The transform does not mix them into lanes 0 to 3, and the store
            // below keeps only the 4 bytes of lanes 0 to 3.
            LossyUtils.InverseTransform(
                Vector128.CreateScalarUnsafe(LossyUtils.ReadCoefficientRow(ref input, 0)).AsInt16(),
                Vector128.CreateScalarUnsafe(LossyUtils.ReadCoefficientRow(ref input, 4)).AsInt16(),
                Vector128.CreateScalarUnsafe(LossyUtils.ReadCoefficientRow(ref input, 8)).AsInt16(),
                Vector128.CreateScalarUnsafe(LossyUtils.ReadCoefficientRow(ref input, 12)).AsInt16(),
                out Vector128<short> row0,
                out Vector128<short> row1,
                out Vector128<short> row2,
                out Vector128<short> row3);

            AddResiduals4(ref reference, ref dst, 0, row0);
            AddResiduals4(ref reference, ref dst, WebpConstants.Bps, row1);
            AddResiduals4(ref reference, ref dst, 2 * WebpConstants.Bps, row2);
            AddResiduals4(ref reference, ref dst, 3 * WebpConstants.Bps, row3);
        }
        else
        {
            // The vertical pass writes all 16 entries of tmp before the horizontal pass reads them.
            ref int tmp = ref scratch;
            for (nuint i = 0; i < 4; i++)
            {
                // vertical pass.
                int i0 = Unsafe.Add(ref input, i);
                int i4 = Unsafe.Add(ref input, i + 4);
                int i8 = Unsafe.Add(ref input, i + 8);
                int i12 = Unsafe.Add(ref input, i + 12);
                int a = i0 + i8;
                int b = i0 - i8;
                int c = Mul(i4, KC2) - Mul(i12, KC1);
                int d = Mul(i4, KC1) + Mul(i12, KC2);
                Unsafe.Add(ref tmp, (i * 4) + 0) = a + d;
                Unsafe.Add(ref tmp, (i * 4) + 1) = b + c;
                Unsafe.Add(ref tmp, (i * 4) + 2) = b - c;
                Unsafe.Add(ref tmp, (i * 4) + 3) = a - d;
            }

            for (nuint i = 0; i < 4; i++)
            {
                // horizontal pass.
                int t4 = Unsafe.Add(ref tmp, i + 4);
                int t12 = Unsafe.Add(ref tmp, i + 12);
                int dc = Unsafe.Add(ref tmp, i) + 4;
                int a = dc + Unsafe.Add(ref tmp, i + 8);
                int b = dc - Unsafe.Add(ref tmp, i + 8);
                int c = Mul(t4, KC2) - Mul(t12, KC1);
                int d = Mul(t4, KC1) + Mul(t12, KC2);
                nuint row = i * WebpConstants.Bps;
                Store(ref dst, ref reference, row, a + d);
                Store(ref dst, ref reference, row + 1, b + c);
                Store(ref dst, ref reference, row + 2, b - c);
                Store(ref dst, ref reference, row + 3, a - d);
            }
        }
    }

    /// <summary>
    /// Adds the 8 residuals of one row to the 8 prediction samples of the row, with the clamp to [0, 255], and stores the 8 results.
    /// </summary>
    /// <remarks>
    /// The widen gives the samples in 16-bit lanes. Each sum is a sample of 0 to 255 plus a residual of a 16-bit lane, so the unsigned saturating pack
    /// gives the same clamp as the scalar path. The pack puts the 8 results in bytes 0 to 7.
    /// </remarks>
    /// <param name="reference">The first prediction sample of the block.</param>
    /// <param name="dst">The first destination sample of the block.</param>
    /// <param name="offset">The offset of the row from the first sample.</param>
    /// <param name="residuals">The residuals of the row in 16-bit lanes 0 to 7.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void AddResiduals8(ref byte reference, ref byte dst, nuint offset, Vector128<short> residuals)
    {
        Vector128<byte> prediction = Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<long>(ref Unsafe.Add(ref reference, offset))).AsByte();
        Vector128<short> sum = Vector128.WidenLower(prediction).AsInt16() + residuals;
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, offset), Vector128_.PackUnsignedSaturate(sum, sum).AsUInt64().ToScalar());
    }

    /// <summary>
    /// Adds the 4 residuals of one row to the 4 prediction samples of the row, with the clamp to [0, 255], and stores the 4 results.
    /// </summary>
    /// <remarks>
    /// The lanes are those of <see cref="AddResiduals8"/>. Lanes 4 to 7 are not defined, and the store keeps only bytes 0 to 3.
    /// </remarks>
    /// <param name="reference">The first prediction sample of the block.</param>
    /// <param name="dst">The first destination sample of the block.</param>
    /// <param name="offset">The offset of the row from the first sample.</param>
    /// <param name="residuals">The residuals of the row in 16-bit lanes 0 to 3.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void AddResiduals4(ref byte reference, ref byte dst, nuint offset, Vector128<short> residuals)
    {
        Vector128<byte> prediction = Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<int>(ref Unsafe.Add(ref reference, offset))).AsByte();
        Vector128<short> sum = Vector128.WidenLower(prediction).AsInt16() + residuals;
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, offset), Vector128_.PackUnsignedSaturate(sum, sum).AsInt32().ToScalar());
    }

    /// <summary>
    /// Computes the forward transforms of two 4x4 residual blocks: the source minus two predictions that are side by side.
    /// </summary>
    /// <typeparam name="TSource">The source row operator that sets where the source of the second block is.</typeparam>
    /// <param name="src">The first source sample of the first block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="reference">
    /// The first prediction sample. Each row has the 4 samples of the first prediction, then the 4 samples of the second prediction.
    /// The rows have a stride of <see cref="WebpConstants.Bps"/>.
    /// </param>
    /// <param name="output">The first of the 16 coefficients of the first block.</param>
    /// <param name="output2">The first of the 16 coefficients of the second block.</param>
    /// <param name="scratch">The first of the 16 scratch integers of the scalar path.</param>
    public static void FTransform2<TSource>(ref byte src, ref byte reference, ref short output, ref short output2, ref int scratch)
        where TSource : struct, ISourceRowOperator
    {
        if (Vector128.IsHardwareAccelerated)
        {
            // Compute the difference of each row in 16-bit lanes: lanes 0 to 3 hold the first block, lanes 4 to 7 the second.
            // 00 01 02 03  00' 01' 02' 03'
            Vector128<short> diff0 = FTransformRowDifference<TSource>(ref src, ref reference, 0);
            Vector128<short> diff1 = FTransformRowDifference<TSource>(ref src, ref reference, WebpConstants.Bps);
            Vector128<short> diff2 = FTransformRowDifference<TSource>(ref src, ref reference, WebpConstants.Bps * 2);
            Vector128<short> diff3 = FTransformRowDifference<TSource>(ref src, ref reference, WebpConstants.Bps * 3);

            // Unpack and shuffle. The low result holds the rows of the first block, the high result the rows of the second block.
            // 00 01 10 11 02 03 12 13
            // 20 21 30 31 22 23 32 33
            Vector128<int> shuf01l = Vector128_.UnpackLow(diff0.AsInt32(), diff1.AsInt32());
            Vector128<int> shuf23l = Vector128_.UnpackLow(diff2.AsInt32(), diff3.AsInt32());
            Vector128<int> shuf01h = Vector128_.UnpackHigh(diff0.AsInt32(), diff1.AsInt32());
            Vector128<int> shuf23h = Vector128_.UnpackHigh(diff2.AsInt32(), diff3.AsInt32());

            if (Vector256.IsHardwareAccelerated)
            {
                // The 128-bit lane 0 holds the first block and lane 1 the second block. Each step of the passes keeps the
                // values in their 128-bit lane, so this is the same as two runs of the 128-bit passes.
                FTransformPass1(
                    Vector256.Create(shuf01l, shuf01h).AsInt16(),
                    Vector256.Create(shuf23l, shuf23h).AsInt16(),
                    out Vector256<int> v01,
                    out Vector256<int> v32);

                FTransformPass2(v01, v32, ref output, ref output2);
            }
            else
            {
                FTransformPass1(shuf01l.AsInt16(), shuf23l.AsInt16(), out Vector128<int> v01l, out Vector128<int> v32l);
                FTransformPass1(shuf01h.AsInt16(), shuf23h.AsInt16(), out Vector128<int> v01h, out Vector128<int> v32h);
                FTransformPass2(v01l, v32l, ref output);
                FTransformPass2(v01h, v32h, ref output2);
            }
        }
        else
        {
            FTransform(ref src, ref reference, ref output, ref scratch);
            FTransform(ref Unsafe.Add(ref src, TSource.SecondBlockOffset), ref Unsafe.Add(ref reference, (nuint)4), ref output2, ref scratch);
        }
    }

    /// <summary>
    /// Returns the source minus the prediction for one row of two 4x4 blocks.
    /// </summary>
    /// <typeparam name="TSource">The source row operator.</typeparam>
    /// <param name="src">The first source sample of the first block.</param>
    /// <param name="reference">The first prediction sample.</param>
    /// <param name="row">The offset of the row.</param>
    /// <returns>The differences: 16-bit lanes 0 to 3 for the first block, 4 to 7 for the second block.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static Vector128<short> FTransformRowDifference<TSource>(ref byte src, ref byte reference, nuint row)
        where TSource : struct, ISourceRowOperator
    {
        // Each sample is 0 to 255, so each difference is -255 to 255 and fits a signed 16-bit lane.
        Vector128<ushort> s = Vector128.WidenLower(TSource.Load(ref Unsafe.Add(ref src, row)));
        Vector128<ushort> r = Vector128.WidenLower(AdjacentSourceOperator.Load(ref Unsafe.Add(ref reference, row)));
        return (s - r).AsInt16();
    }

    /// <summary>
    /// Computes the forward transform of one 4x4 residual block: the source minus the prediction.
    /// </summary>
    /// <param name="src">The first source sample. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="reference">The first prediction sample, with the same layout as <paramref name="src"/>.</param>
    /// <param name="output">The first of the 16 coefficients.</param>
    /// <param name="scratch">The first of the 16 scratch integers of the scalar path.</param>
    public static void FTransform(ref byte src, ref byte reference, ref short output, ref int scratch)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            // Load src.
            Vector128<long> src0 = Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<long>(ref src));
            Vector128<long> src1 = Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<long>(ref Unsafe.Add(ref src, (nuint)WebpConstants.Bps)));
            Vector128<long> src2 = Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<long>(ref Unsafe.Add(ref src, (nuint)(WebpConstants.Bps * 2))));
            Vector128<long> src3 = Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<long>(ref Unsafe.Add(ref src, (nuint)(WebpConstants.Bps * 3))));

            // Load ref.
            Vector128<long> ref0 = Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<long>(ref reference));
            Vector128<long> ref1 = Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<long>(ref Unsafe.Add(ref reference, (nuint)WebpConstants.Bps)));
            Vector128<long> ref2 = Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<long>(ref Unsafe.Add(ref reference, (nuint)(WebpConstants.Bps * 2))));
            Vector128<long> ref3 = Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<long>(ref Unsafe.Add(ref reference, (nuint)(WebpConstants.Bps * 3))));

            // 00 01 02 03 *
            // 10 11 12 13 *
            // 20 21 22 23 *
            // 30 31 32 33 *
            // Shuffle. Only the low 4 bytes of each row are used.
            Vector128<short> srcLow0 = Vector128_.UnpackLow(src0.AsInt16(), src1.AsInt16());
            Vector128<short> srcLow1 = Vector128_.UnpackLow(src2.AsInt16(), src3.AsInt16());
            Vector128<short> refLow0 = Vector128_.UnpackLow(ref0.AsInt16(), ref1.AsInt16());
            Vector128<short> refLow1 = Vector128_.UnpackLow(ref2.AsInt16(), ref3.AsInt16());

            // 00 01 10 11 02 03 12 13 * * ...
            // 20 21 30 31 22 22 32 33 * * ...

            // Convert both to 16 bit.
            Vector128<byte> src0_16b = Vector128_.UnpackLow(srcLow0.AsByte(), Vector128<byte>.Zero);
            Vector128<byte> src1_16b = Vector128_.UnpackLow(srcLow1.AsByte(), Vector128<byte>.Zero);
            Vector128<byte> ref0_16b = Vector128_.UnpackLow(refLow0.AsByte(), Vector128<byte>.Zero);
            Vector128<byte> ref1_16b = Vector128_.UnpackLow(refLow1.AsByte(), Vector128<byte>.Zero);

            // Compute the difference.
            Vector128<short> row01 = src0_16b.AsInt16() - ref0_16b.AsInt16();
            Vector128<short> row23 = src1_16b.AsInt16() - ref1_16b.AsInt16();

            // First pass.
            FTransformPass1(row01, row23, out Vector128<int> v01, out Vector128<int> v32);

            // Second pass.
            FTransformPass2(v01, v32, ref output);
        }
        else
        {
            // The first pass writes all 16 entries of tmp before the second pass reads them.
            ref int tmp = ref scratch;
            nuint offset = 0;
            for (nuint i = 0; i < 4; i++)
            {
                int d3 = Unsafe.Add(ref src, offset + 3) - Unsafe.Add(ref reference, offset + 3);
                int d2 = Unsafe.Add(ref src, offset + 2) - Unsafe.Add(ref reference, offset + 2);
                int d1 = Unsafe.Add(ref src, offset + 1) - Unsafe.Add(ref reference, offset + 1);
                int d0 = Unsafe.Add(ref src, offset) - Unsafe.Add(ref reference, offset); // 9bit dynamic range ([-255,255])
                int a0 = d0 + d3; // 10b                      [-510,510]
                int a1 = d1 + d2;
                int a2 = d1 - d2;
                int a3 = d0 - d3;
                Unsafe.Add(ref tmp, 3 + (i * 4)) = ((a3 * 2217) - (a2 * 5352) + 937) >> 9;
                Unsafe.Add(ref tmp, 2 + (i * 4)) = (a0 - a1) * 8;
                Unsafe.Add(ref tmp, 1 + (i * 4)) = ((a2 * 2217) + (a3 * 5352) + 1812) >> 9; // [-7536,7542]
                Unsafe.Add(ref tmp, 0 + (i * 4)) = (a0 + a1) * 8; // 14b                      [-8160,8160]

                offset += WebpConstants.Bps;
            }

            for (nuint i = 0; i < 4; i++)
            {
                int t12 = Unsafe.Add(ref tmp, 12 + i); // 15b
                int t8 = Unsafe.Add(ref tmp, 8 + i);
                int t4 = Unsafe.Add(ref tmp, 4 + i);
                int t0 = Unsafe.Add(ref tmp, i);

                int a1 = t4 + t8;
                int a2 = t4 - t8;
                int a0 = t0 + t12; // 15b
                int a3 = t0 - t12;

                Unsafe.Add(ref output, 12 + i) = (short)(((a3 * 2217) - (a2 * 5352) + 51000) >> 16);
                Unsafe.Add(ref output, 8 + i) = (short)((a0 - a1 + 7) >> 4);
                Unsafe.Add(ref output, 4 + i) = (short)((((a2 * 2217) + (a3 * 5352) + 12000) >> 16) + (a3 != 0 ? 1 : 0));
                Unsafe.Add(ref output, i) = (short)((a0 + a1 + 7) >> 4); // 12b
            }
        }
    }

    /// <summary>
    /// Runs the first pass of the forward transform on the 16 differences of one 4x4 block. The pass transforms each row.
    /// </summary>
    /// <remarks>
    /// The results are the same as the first loop of the scalar path: (a0 + a1) * 8, (a0 - a1) * 8 and the rounded products
    /// with 2217 and 5352, shifted right by 9 bits.
    /// </remarks>
    /// <param name="row01">Rows 0 and 1: 00 01 10 11 02 03 12 13.</param>
    /// <param name="row23">Rows 2 and 3: 20 21 30 31 22 23 32 33.</param>
    /// <param name="out01">The first pass values 0 and 1 of each row.</param>
    /// <param name="out32">The first pass values 3 and 2 of each row.</param>
    public static void FTransformPass1(Vector128<short> row01, Vector128<short> row23, out Vector128<int> out01, out Vector128<int> out32)
    {
        // *in01 = 00 01 10 11 02 03 12 13
        // *in23 = 20 21 30 31 22 23 32 33
        Vector128<short> shuf01_p = Vector128_.ShuffleHigh(row01, SimdUtils.Shuffle.MMShuffle2301);
        Vector128<short> shuf32_p = Vector128_.ShuffleHigh(row23, SimdUtils.Shuffle.MMShuffle2301);

        // 00 01 10 11 03 02 13 12
        // 20 21 30 31 23 22 33 32
        Vector128<long> s01 = Vector128_.UnpackLow(shuf01_p.AsInt64(), shuf32_p.AsInt64());
        Vector128<long> s32 = Vector128_.UnpackHigh(shuf01_p.AsInt64(), shuf32_p.AsInt64());

        // 00 01 10 11 20 21 30 31
        // 03 02 13 12 23 22 33 32
        Vector128<short> a01 = s01.AsInt16() + s32.AsInt16();
        Vector128<short> a32 = s01.AsInt16() - s32.AsInt16();

        // [d0 + d3 | d1 + d2 | ...] = [a0 a1 | a0' a1' | ... ]
        // [d0 - d3 | d1 - d2 | ...] = [a3 a2 | a3' a2' | ... ]

        // [ (a0 + a1) << 3, ... ]
        Vector128<int> tmp0 = Vector128_.MultiplyAddAdjacent(a01, Vector128.Create(8, 0, 8, 0, 8, 0, 8, 0, 8, 0, 8, 0, 8, 0, 8, 0).AsInt16()); // K88p

        // [ (a0 - a1) << 3, ... ]
        Vector128<int> tmp2 = Vector128_.MultiplyAddAdjacent(
            a01,
            Vector128.Create(8, 0, 248, 255, 8, 0, 248, 255, 8, 0, 248, 255, 8, 0, 248, 255).AsInt16());        // K88m

        Vector128<int> tmp11 = Vector128_.MultiplyAddAdjacent(
            a32,
            Vector128.Create(232, 20, 169, 8, 232, 20, 169, 8, 232, 20, 169, 8, 232, 20, 169, 8).AsInt16());   // K5352_2217p

        Vector128<int> tmp31 = Vector128_.MultiplyAddAdjacent(
            a32,
            Vector128.Create(169, 8, 24, 235, 169, 8, 24, 235, 169, 8, 24, 235, 169, 8, 24, 235).AsInt16());   // K5352_2217m

        Vector128<int> tmp12 = tmp11 + Vector128.Create(1812);
        Vector128<int> tmp32 = tmp31 + Vector128.Create(937);
        Vector128<int> tmp1 = Vector128.ShiftRightArithmetic(tmp12, 9);
        Vector128<int> tmp3 = Vector128.ShiftRightArithmetic(tmp32, 9);
        Vector128<short> s03 = Vector128.NarrowWithSaturation(tmp0, tmp2);
        Vector128<short> s12 = Vector128.NarrowWithSaturation(tmp1, tmp3);
        Vector128<short> slo = Vector128_.UnpackLow(s03, s12); // 0 1 0 1 0 1...
        Vector128<short> shi = Vector128_.UnpackHigh(s03, s12); // 2 3 2 3 2 3
        Vector128<int> v23 = Vector128_.UnpackHigh(slo.AsInt32(), shi.AsInt32());
        out01 = Vector128_.UnpackLow(slo.AsInt32(), shi.AsInt32());
        out32 = Vector128_.ShuffleNative(v23, SimdUtils.Shuffle.MMShuffle1032);
    }

    /// <summary>
    /// Runs the second pass of the forward transform on the first pass values of one 4x4 block and stores the coefficients.
    /// The pass transforms each column.
    /// </summary>
    /// <remarks>
    /// The results are the same as the second loop of the scalar path, including the extra 1 that coefficient row 1 gets when a3 is not zero.
    /// </remarks>
    /// <param name="v01">The first pass values 0 and 1 of each row.</param>
    /// <param name="v32">The first pass values 3 and 2 of each row.</param>
    /// <param name="output">The first of the 16 coefficients, in raster order.</param>
    public static void FTransformPass2(Vector128<int> v01, Vector128<int> v32, ref short output)
    {
        // Same operations are done on the (0,3) and (1,2) pairs.
        // a3 = v0 - v3
        // a2 = v1 - v2
        Vector128<short> a32 = v01.AsInt16() - v32.AsInt16();
        Vector128<long> a22 = Vector128_.UnpackHigh(a32.AsInt64(), a32.AsInt64());

        Vector128<short> b23 = Vector128_.UnpackLow(a22.AsInt16(), a32.AsInt16());
        Vector128<int> c1 = Vector128_.MultiplyAddAdjacent(
            b23,
            Vector128.Create(169, 8, 232, 20, 169, 8, 232, 20, 169, 8, 232, 20, 169, 8, 232, 20).AsInt16());  // K5352_2217

        Vector128<int> c3 = Vector128_.MultiplyAddAdjacent(
            b23,
            Vector128.Create(24, 235, 169, 8, 24, 235, 169, 8, 24, 235, 169, 8, 24, 235, 169, 8).AsInt16());  // K2217_5352

        Vector128<int> d1 = c1 + Vector128.Create(12000 + (1 << 16));  // K12000PlusOne
        Vector128<int> d3 = c3 + Vector128.Create(51000);
        Vector128<int> e1 = Vector128.ShiftRightArithmetic(d1, 16);
        Vector128<int> e3 = Vector128.ShiftRightArithmetic(d3, 16);

        // f1 = ((b3 * 5352 + b2 * 2217 + 12000) >> 16)
        // f3 = ((b3 * 2217 - b2 * 5352 + 51000) >> 16)
        Vector128<short> f1 = Vector128.NarrowWithSaturation(e1, e1);
        Vector128<short> f3 = Vector128.NarrowWithSaturation(e3, e3);

        // g1 = f1 + (a3 != 0);
        // The compare will return (0xffff, 0) for (==0, !=0). To turn that into the
        // desired (0, 1), we add one earlier through k12000_plus_one.
        // -> g1 = f1 + 1 - (a3 == 0)
        Vector128<short> g1 = f1 + Vector128.Equals(a32, Vector128<short>.Zero);

        // a0 = v0 + v3
        // a1 = v1 + v2
        Vector128<short> a01 = v01.AsInt16() + v32.AsInt16();
        Vector128<short> a01Plus7 = a01.AsInt16() + Vector128.Create((short)7);
        Vector128<short> a11 = Vector128_.UnpackHigh(a01.AsInt64(), a01.AsInt64()).AsInt16();
        Vector128<short> c0 = a01Plus7 + a11;
        Vector128<short> c2 = a01Plus7 - a11;

        // d0 = (a0 + a1 + 7) >> 4;
        // d2 = (a0 - a1 + 7) >> 4;
        Vector128<short> d0 = Vector128.ShiftRightArithmetic(c0, 4);
        Vector128<short> d2 = Vector128.ShiftRightArithmetic(c2, 4);

        Vector128<long> d0g1 = Vector128_.UnpackLow(d0.AsInt64(), g1.AsInt64());
        Vector128<long> d2f3 = Vector128_.UnpackLow(d2.AsInt64(), f3.AsInt64());

        d0g1.AsInt16().StoreUnsafe(ref output);
        d2f3.AsInt16().StoreUnsafe(ref output, 8);
    }

    /// <summary>
    /// Runs the first pass of the forward transform on two 4x4 blocks at once.
    /// </summary>
    /// <remarks>
    /// The 128-bit lane 0 of each vector holds the first block and lane 1 the second block, in the layout of
    /// <see cref="FTransformPass1(Vector128{short}, Vector128{short}, out Vector128{int}, out Vector128{int})"/>. Each operation below
    /// keeps the values in their 128-bit lane, so the results are the same as two runs of the 128-bit form.
    /// </remarks>
    /// <param name="row01">Rows 0 and 1: 00 01 10 11 02 03 12 13 in each 128-bit lane.</param>
    /// <param name="row23">Rows 2 and 3: 20 21 30 31 22 23 32 33 in each 128-bit lane.</param>
    /// <param name="out01">The first pass values 0 and 1 of each row.</param>
    /// <param name="out32">The first pass values 3 and 2 of each row.</param>
    private static void FTransformPass1(Vector256<short> row01, Vector256<short> row23, out Vector256<int> out01, out Vector256<int> out32)
    {
        // Swap the 16-bit pairs in the high 64 bits of each 128-bit lane.
        // 00 01 10 11 03 02 13 12
        // 20 21 30 31 23 22 33 32
        Vector256<short> swapHigh = Vector256.Create((short)0, 1, 2, 3, 5, 4, 7, 6, 8, 9, 10, 11, 13, 12, 15, 14);
        Vector256<short> shuf01_p = Vector256.Shuffle(row01, swapHigh);
        Vector256<short> shuf32_p = Vector256.Shuffle(row23, swapHigh);

        // 00 01 10 11 20 21 30 31
        // 03 02 13 12 23 22 33 32
        Vector256<long> s01 = Vector256_.UnpackLow(shuf01_p.AsInt64(), shuf32_p.AsInt64());
        Vector256<long> s32 = Vector256_.UnpackHigh(shuf01_p.AsInt64(), shuf32_p.AsInt64());

        // [d0 + d3 | d1 + d2 | ...] = [a0 a1 | a0' a1' | ... ]
        // [d0 - d3 | d1 - d2 | ...] = [a3 a2 | a3' a2' | ... ]
        Vector256<short> a01 = s01.AsInt16() + s32.AsInt16();
        Vector256<short> a32 = s01.AsInt16() - s32.AsInt16();

        // Each 32-bit constant holds the multiplier of the even 16-bit lane in its low half and of the odd lane in its high half.
        // tmp0 = (a0 + a1) << 3, tmp2 = (a0 - a1) << 3, tmp1 = a2 * 2217 + a3 * 5352, tmp3 = a3 * 2217 - a2 * 5352.
        Vector256<int> tmp0 = Vector256_.MultiplyAddAdjacent(a01, Vector256.Create(8 | (8 << 16)).AsInt16());
        Vector256<int> tmp2 = Vector256_.MultiplyAddAdjacent(a01, Vector256.Create(8 | (-8 << 16)).AsInt16());
        Vector256<int> tmp11 = Vector256_.MultiplyAddAdjacent(a32, Vector256.Create(5352 | (2217 << 16)).AsInt16());
        Vector256<int> tmp31 = Vector256_.MultiplyAddAdjacent(a32, Vector256.Create(2217 | (-5352 << 16)).AsInt16());
        Vector256<int> tmp1 = Vector256.ShiftRightArithmetic(tmp11 + Vector256.Create(1812), 9);
        Vector256<int> tmp3 = Vector256.ShiftRightArithmetic(tmp31 + Vector256.Create(937), 9);

        // The saturating pack works in each 128-bit lane, as the 128-bit narrow does.
        Vector256<short> s03 = Vector256_.PackSignedSaturate(tmp0, tmp2);
        Vector256<short> s12 = Vector256_.PackSignedSaturate(tmp1, tmp3);
        Vector256<short> slo = Vector256_.UnpackLow(s03, s12); // 0 1 0 1 0 1...
        Vector256<short> shi = Vector256_.UnpackHigh(s03, s12); // 2 3 2 3 2 3
        Vector256<int> v23 = Vector256_.UnpackHigh(slo.AsInt32(), shi.AsInt32());
        out01 = Vector256_.UnpackLow(slo.AsInt32(), shi.AsInt32());

        // Swap the 64-bit halves of each 128-bit lane.
        out32 = Vector256.Shuffle(v23, Vector256.Create(2, 3, 0, 1, 6, 7, 4, 5));
    }

    /// <summary>
    /// Runs the second pass of the forward transform on two 4x4 blocks at once and stores the coefficients.
    /// </summary>
    /// <remarks>
    /// The 128-bit lane 0 of each vector holds the first block and lane 1 the second block. Each operation keeps the
    /// values in their 128-bit lane, so the results are the same as two runs of
    /// <see cref="FTransformPass2(Vector128{int}, Vector128{int}, ref short)"/>.
    /// </remarks>
    /// <param name="v01">The first pass values 0 and 1 of each row.</param>
    /// <param name="v32">The first pass values 3 and 2 of each row.</param>
    /// <param name="output">The first of the 16 coefficients of the first block.</param>
    /// <param name="output2">The first of the 16 coefficients of the second block.</param>
    private static void FTransformPass2(Vector256<int> v01, Vector256<int> v32, ref short output, ref short output2)
    {
        // a3 = v0 - v3, a2 = v1 - v2.
        Vector256<short> a32 = v01.AsInt16() - v32.AsInt16();
        Vector256<long> a22 = Vector256_.UnpackHigh(a32.AsInt64(), a32.AsInt64());
        Vector256<short> b23 = Vector256_.UnpackLow(a22.AsInt16(), a32.AsInt16());

        // c1 = b2 * 2217 + b3 * 5352, c3 = b3 * 2217 - b2 * 5352. The low half of each 32-bit constant multiplies the even lane.
        Vector256<int> c1 = Vector256_.MultiplyAddAdjacent(b23, Vector256.Create(2217 | (5352 << 16)).AsInt16());
        Vector256<int> c3 = Vector256_.MultiplyAddAdjacent(b23, Vector256.Create((-5352 & 0xFFFF) | (2217 << 16)).AsInt16());

        // f1 = ((b3 * 5352 + b2 * 2217 + 12000) >> 16) + 1
        // f3 = ((b3 * 2217 - b2 * 5352 + 51000) >> 16)
        Vector256<int> e1 = Vector256.ShiftRightArithmetic(c1 + Vector256.Create(12000 + (1 << 16)), 16);
        Vector256<int> e3 = Vector256.ShiftRightArithmetic(c3 + Vector256.Create(51000), 16);
        Vector256<short> f1 = Vector256_.PackSignedSaturate(e1, e1);
        Vector256<short> f3 = Vector256_.PackSignedSaturate(e3, e3);

        // g1 = f1 + (a3 != 0) = f1 + 1 - (a3 == 0). The one is in the rounding constant above.
        Vector256<short> g1 = f1 + Vector256.Equals(a32, Vector256<short>.Zero);

        // a0 = v0 + v3, a1 = v1 + v2.
        // d0 = (a0 + a1 + 7) >> 4, d2 = (a0 - a1 + 7) >> 4.
        Vector256<short> a01 = v01.AsInt16() + v32.AsInt16();
        Vector256<short> a01Plus7 = a01 + Vector256.Create((short)7);
        Vector256<short> a11 = Vector256_.UnpackHigh(a01.AsInt64(), a01.AsInt64()).AsInt16();
        Vector256<short> d0 = Vector256.ShiftRightArithmetic(a01Plus7 + a11, 4);
        Vector256<short> d2 = Vector256.ShiftRightArithmetic(a01Plus7 - a11, 4);

        // Each 128-bit lane of d0g1 holds the coefficients 0 to 7 of its block, and of d2f3 the coefficients 8 to 15.
        Vector256<long> d0g1 = Vector256_.UnpackLow(d0.AsInt64(), g1.AsInt64());
        Vector256<long> d2f3 = Vector256_.UnpackLow(d2.AsInt64(), f3.AsInt64());

        d0g1.GetLower().AsInt16().StoreUnsafe(ref output);
        d2f3.GetLower().AsInt16().StoreUnsafe(ref output, 8);
        d0g1.GetUpper().AsInt16().StoreUnsafe(ref output2);
        d2f3.GetUpper().AsInt16().StoreUnsafe(ref output2, 8);
    }

    /// <summary>
    /// Computes the forward Walsh-Hadamard transform of the 16 DC coefficients of a 16x16 luma block.
    /// </summary>
    /// <param name="input">The first of the 256 coefficients of the 16 luma blocks. The DC of block n is at index 16n.</param>
    /// <param name="output">The first of the 16 transformed DC coefficients.</param>
    /// <param name="scratch">The first of the 16 scratch integers of the scalar path.</param>
    public static void FTransformWht(ref short input, ref short output, ref int scratch)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            // The input holds the coefficients of 16 luma blocks. The DC of block (i, k) is input[(64 * i) + (16 * k)].
            // The vectors in0 to in3 hold the columns k = 0 to 3 of the 4x4 DC matrix: lane i is the DC of block (i, k).
            // The lanes are 32-bit, as the scalar arithmetic is, so all sums and differences are exact.
            ref short dc = ref input;
            Vector128<int> in0 = Vector128.Create((int)dc, Unsafe.Add(ref dc, 64U), Unsafe.Add(ref dc, 128U), Unsafe.Add(ref dc, 192U));
            Vector128<int> in1 = Vector128.Create((int)Unsafe.Add(ref dc, 16U), Unsafe.Add(ref dc, 80U), Unsafe.Add(ref dc, 144U), Unsafe.Add(ref dc, 208U));
            Vector128<int> in2 = Vector128.Create((int)Unsafe.Add(ref dc, 32U), Unsafe.Add(ref dc, 96U), Unsafe.Add(ref dc, 160U), Unsafe.Add(ref dc, 224U));
            Vector128<int> in3 = Vector128.Create((int)Unsafe.Add(ref dc, 48U), Unsafe.Add(ref dc, 112U), Unsafe.Add(ref dc, 176U), Unsafe.Add(ref dc, 240U));

            // First pass, on all four rows at once. Lane i of t0 to t3 is tmp[(4 * i) + 0] to tmp[(4 * i) + 3] of the scalar path.
            Vector128<int> a0 = in0 + in2;
            Vector128<int> a1 = in1 + in3;
            Vector128<int> a2 = in1 - in3;
            Vector128<int> a3 = in0 - in2;
            Vector128<int> t0 = a0 + a1;
            Vector128<int> t1 = a3 + a2;
            Vector128<int> t2 = a3 - a2;
            Vector128<int> t3 = a0 - a1;

            // Transpose the 4x4 matrix. After this, lane c of r0 to r3 is tmp[0 + c] to tmp[12 + c] of the scalar path.
            Vector128<int> t01Low = Vector128_.UnpackLow(t0, t1);
            Vector128<int> t23Low = Vector128_.UnpackLow(t2, t3);
            Vector128<int> t01High = Vector128_.UnpackHigh(t0, t1);
            Vector128<int> t23High = Vector128_.UnpackHigh(t2, t3);
            Vector128<int> r0 = Vector128_.UnpackLow(t01Low.AsInt64(), t23Low.AsInt64()).AsInt32();
            Vector128<int> r1 = Vector128_.UnpackHigh(t01Low.AsInt64(), t23Low.AsInt64()).AsInt32();
            Vector128<int> r2 = Vector128_.UnpackLow(t01High.AsInt64(), t23High.AsInt64()).AsInt32();
            Vector128<int> r3 = Vector128_.UnpackHigh(t01High.AsInt64(), t23High.AsInt64()).AsInt32();

            // Second pass, on all four columns at once. Lane i of b0 to b3 is the scalar b0 >> 1 to b3 >> 1 of column i.
            a0 = r0 + r2;
            a1 = r1 + r3;
            a2 = r1 - r3;
            a3 = r0 - r2;
            Vector128<int> b0 = Vector128.ShiftRightArithmetic(a0 + a1, 1);
            Vector128<int> b1 = Vector128.ShiftRightArithmetic(a3 + a2, 1);
            Vector128<int> b2 = Vector128.ShiftRightArithmetic(a3 - a2, 1);
            Vector128<int> b3 = Vector128.ShiftRightArithmetic(a0 - a1, 1);

            // The narrow keeps the low 16 bits of each lane, as the scalar cast to short does.
            // output[0..3] is b0, output[4..7] is b1, output[8..11] is b2 and output[12..15] is b3.
            Vector128.Narrow(b0, b1).StoreUnsafe(ref output);
            Vector128.Narrow(b2, b3).StoreUnsafe(ref output, 8);
            return;
        }

        // The first pass writes all 16 entries of tmp before the second pass reads them.
        ref int tmp = ref scratch;
        nuint inputIdx = 0;
        for (nuint i = 0; i < 4; i++)
        {
            int in0 = Unsafe.Add(ref input, inputIdx);
            int in16 = Unsafe.Add(ref input, inputIdx + 16);
            int in32 = Unsafe.Add(ref input, inputIdx + 32);
            int in48 = Unsafe.Add(ref input, inputIdx + 48);
            int a1 = in16 + in48;
            int a2 = in16 - in48;
            int a0 = in0 + in32;  // 13b
            int a3 = in0 - in32;
            Unsafe.Add(ref tmp, 3 + (i * 4)) = a0 - a1;
            Unsafe.Add(ref tmp, 2 + (i * 4)) = a3 - a2;
            Unsafe.Add(ref tmp, 1 + (i * 4)) = a3 + a2;
            Unsafe.Add(ref tmp, 0 + (i * 4)) = a0 + a1;   // 14b

            inputIdx += 64;
        }

        for (nuint i = 0; i < 4; i++)
        {
            int t12 = Unsafe.Add(ref tmp, 12 + i);
            int t8 = Unsafe.Add(ref tmp, 8 + i);
            int t4 = Unsafe.Add(ref tmp, 4 + i);
            int t0 = Unsafe.Add(ref tmp, i);

            int a1 = t4 + t12;
            int a2 = t4 - t12;
            int a0 = t0 + t8;  // 15b
            int a3 = t0 - t8;

            int b0 = a0 + a1;    // 16b
            int b1 = a3 + a2;
            int b2 = a3 - a2;
            int b3 = a0 - a1;

            Unsafe.Add(ref output, 12 + i) = (short)(b3 >> 1);
            Unsafe.Add(ref output, 8 + i) = (short)(b2 >> 1);
            Unsafe.Add(ref output, 4 + i) = (short)(b1 >> 1);
            Unsafe.Add(ref output, i) = (short)(b0 >> 1);     // 15b
        }
    }

    /// <summary>
    /// Writes the four intra 16x16 predictions of a macroblock to the prediction buffer, at <see cref="Vp8I16ModeOffsets"/>.
    /// </summary>
    /// <remarks>
    /// See RFC 6386, section 12.3.
    /// </remarks>
    /// <param name="dst">The prediction buffer. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="left">The top-left sample followed by the 16 left samples, or an empty span when no left column exists.</param>
    /// <param name="top">The 16 top samples, or an empty span when no top row exists.</param>
    public static void EncPredLuma16(Span<byte> dst, Span<byte> left, Span<byte> top)
    {
        DcMode<Row16Operator>(dst, left, top, 16, 5);
        VerticalPred<Row16Operator>(dst[I16VE16..], top);
        HorizontalPred<Row16Operator>(dst[I16HE16..], left);
        TrueMotion<Row16Operator>(dst[I16TM16..], left, top);
    }

    /// <summary>
    /// Writes the four chroma predictions of the U and V blocks of a macroblock to the prediction buffer, at <see cref="Vp8UvModeOffsets"/>.
    /// Each V prediction starts 8 samples after the U prediction of the same mode.
    /// </summary>
    /// <remarks>
    /// See RFC 6386, section 12.2.
    /// </remarks>
    /// <param name="dst">The prediction buffer. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="left">
    /// The U top-left sample followed by the 8 U left samples, then the V samples in the same layout from index 16,
    /// or an empty span when no left column exists.
    /// </param>
    /// <param name="top">The 8 U top samples followed by the 8 V top samples, or an empty span when no top row exists.</param>
    public static void EncPredChroma8(Span<byte> dst, Span<byte> left, Span<byte> top)
    {
        // U block.
        DcMode<Row8Operator>(dst[C8DC8..], left, top, 8, 4);
        VerticalPred<Row8Operator>(dst[C8VE8..], top);
        HorizontalPred<Row8Operator>(dst[C8HE8..], left);
        TrueMotion<Row8Operator>(dst[C8TM8..], left, top);

        // V block.
        dst = dst[8..];
        if (!top.IsEmpty)
        {
            top = top[8..];
        }

        if (!left.IsEmpty)
        {
            left = left[16..];
        }

        DcMode<Row8Operator>(dst[C8DC8..], left, top, 8, 4);
        VerticalPred<Row8Operator>(dst[C8VE8..], top);
        HorizontalPred<Row8Operator>(dst[C8HE8..], left);
        TrueMotion<Row8Operator>(dst[C8TM8..], left, top);
    }

    /// <summary>
    /// Writes the ten intra 4x4 predictions of the current 4x4 block to the prediction buffer, at <see cref="Vp8I4ModeOffsets"/>.
    /// </summary>
    /// <remarks>
    /// The left samples are at top[-5..-2], the top-left sample at top[-1], the top samples at top[0..3] and the top-right samples at top[4..7].
    /// </remarks>
    /// <param name="dst">The prediction buffer. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="top">
    /// The boundary samples. From <paramref name="topOffset"/> - 5, they are the left samples L K J I from bottom to top,
    /// the top-left sample X, the top samples A B C D and the top-right samples E F G H.
    /// </param>
    /// <param name="topOffset">The index of the top sample A in <paramref name="top"/>.</param>
    /// <param name="vals">A scratch buffer of 4 samples. Only the scalar path uses it.</param>
    public static void EncPredLuma4(Span<byte> dst, ReadOnlySpan<byte> top, int topOffset, Span<byte> vals)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            // One range check covers the 13 boundary samples that the 4x4 predictors read, in this order:
            // the left samples L K J I, the top-left sample X, the top samples A B C D and the top-right samples E F G H.
            // DC, HE, HD and HU have no useful lane layout, so they use the scalar forms.
            ReadOnlySpan<byte> boundary = top.Slice(topOffset - 5, 13);
            ref byte vectorDst = ref MemoryMarshal.GetReference(dst);
            ref byte vectorA = ref MemoryMarshal.GetReference(boundary[5..]);
            Dc4(ref Unsafe.Add(ref vectorDst, (nuint)I4DC4), ref vectorA);
            Tm4(dst[I4TM4..], boundary);
            Ve4(dst[I4VE4..], boundary);
            He4(ref Unsafe.Add(ref vectorDst, (nuint)I4HE4), ref vectorA);
            Rd4(dst[I4RD4..], boundary);
            Vr4(dst[I4VR4..], boundary);
            Ld4(dst[I4LD4..], boundary);
            Vl4(dst[I4VL4..], boundary);
            Hd4(ref Unsafe.Add(ref vectorDst, (nuint)I4HD4), ref vectorA);
            Hu4(ref Unsafe.Add(ref vectorDst, (nuint)I4HU4), ref vectorA);
            return;
        }

        // The ref forms read the 13 boundary samples around A, so one slice checks their range.
        ReadOnlySpan<byte> samples = top.Slice(topOffset - 5, 13);
        ref byte scalarDst = ref MemoryMarshal.GetReference(dst);
        ref byte scalarA = ref MemoryMarshal.GetReference(samples[5..]);
        Dc4(ref Unsafe.Add(ref scalarDst, (nuint)I4DC4), ref scalarA);
        Tm4(dst[I4TM4..], top, topOffset);
        Ve4(dst[I4VE4..], top, topOffset, vals);
        He4(ref Unsafe.Add(ref scalarDst, (nuint)I4HE4), ref scalarA);
        Rd4(dst[I4RD4..], top, topOffset);
        Vr4(dst[I4VR4..], top, topOffset);
        Ld4(dst[I4LD4..], top, topOffset);
        Vl4(dst[I4VL4..], top, topOffset);
        Hd4(ref Unsafe.Add(ref scalarDst, (nuint)I4HD4), ref scalarA);
        Hu4(ref Unsafe.Add(ref scalarDst, (nuint)I4HU4), ref scalarA);
    }

    /// <summary>
    /// Fills a block with copies of the top row. Without a top row, the block gets the value 127.
    /// </summary>
    /// <typeparam name="TRow">The row operator that sets the block size.</typeparam>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="top">The top row, or an empty span when no top row exists.</param>
    private static void VerticalPred<TRow>(Span<byte> dst, Span<byte> top)
        where TRow : struct, IPredictionRowOperator
    {
        int size = TRow.Size;
        if (!top.IsEmpty)
        {
            if (Vector128.IsHardwareAccelerated)
            {
                // One load of the top row, then one store of it to each row of the block.
                StoreRows<TRow>(dst, TRow.Load(ref MemoryMarshal.GetReference(top[..size])));
            }
            else
            {
                for (int j = 0; j < size; j++)
                {
                    top[..size].CopyTo(dst[(j * WebpConstants.Bps)..]);
                }
            }
        }
        else
        {
            Fill<TRow>(dst, 127);
        }
    }

    /// <summary>
    /// Fills each row of a block with the left sample of that row. Without a left column, the block gets the value 129.
    /// </summary>
    /// <typeparam name="TRow">The row operator that sets the block size.</typeparam>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="left">The top-left sample followed by the left column, or an empty span when no left column exists.</param>
    private static void HorizontalPred<TRow>(Span<byte> dst, Span<byte> left)
        where TRow : struct, IPredictionRowOperator
    {
        int size = TRow.Size;
        if (!left.IsEmpty)
        {
            left = left[1..]; // in the reference implementation, left starts at - 1.
            if (Vector128.IsHardwareAccelerated)
            {
                // Each row is the left sample of that row in all lanes.
                ref byte leftRef = ref MemoryMarshal.GetReference(left[..size]);
                ref byte dstRef = ref GetBlockReference<TRow>(dst);
                for (nuint y = 0; y < (nuint)size; y++)
                {
                    TRow.Store(ref Unsafe.Add(ref dstRef, y * WebpConstants.Bps), Vector128.Create(Unsafe.Add(ref leftRef, y)));
                }
            }
            else
            {
                for (int j = 0; j < size; j++)
                {
                    dst.Slice(j * WebpConstants.Bps, size).Fill(left[j]);
                }
            }
        }
        else
        {
            Fill<TRow>(dst, 129);
        }
    }

    /// <summary>
    /// Fills a block with the true motion prediction: the top sample plus the left sample, less the top-left sample,
    /// clamped to 0 to 255. Without a top row or a left column, the prediction is the same as another mode.
    /// </summary>
    /// <typeparam name="TRow">The row operator that sets the block size.</typeparam>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="left">The top-left sample followed by the left column, or an empty span when no left column exists.</param>
    /// <param name="top">The top row, or an empty span when no top row exists.</param>
    private static void TrueMotion<TRow>(Span<byte> dst, Span<byte> left, Span<byte> top)
        where TRow : struct, IPredictionRowOperator
    {
        int size = TRow.Size;
        if (!left.IsEmpty)
        {
            if (!top.IsEmpty)
            {
                if (Vector128.IsHardwareAccelerated)
                {
                    // The top row is widened to 16-bit lanes: topLow holds samples 0 to 7 and topHigh holds samples 8 to 15.
                    // For an 8 sample row, topHigh is zero and its result is not stored. In row y, each lane adds
                    // left[y] - topLeft, which is -255 to 255. Thus each sum is -255 to 510 and fits a signed 16-bit lane.
                    // The unsigned saturating pack clamps each sum to 0 to 255. This gives the same value as the clip table.
                    Vector128<byte> topValues = TRow.Load(ref MemoryMarshal.GetReference(top[..size]));
                    Vector128<short> topLow = Vector128.WidenLower(topValues).AsInt16();
                    Vector128<short> topHigh = Vector128.WidenUpper(topValues).AsInt16();
                    ref byte leftRef = ref MemoryMarshal.GetReference(left[..(size + 1)]);
                    int topLeft = leftRef;
                    ref byte dstRef = ref GetBlockReference<TRow>(dst);
                    for (nuint y = 0; y < (nuint)size; y++)
                    {
                        Vector128<short> delta = Vector128.Create((short)(Unsafe.Add(ref leftRef, y + 1) - topLeft));
                        TRow.Store(ref Unsafe.Add(ref dstRef, y * WebpConstants.Bps), Vector128_.PackUnsignedSaturate(topLow + delta, topHigh + delta));
                    }
                }
                else
                {
                    Span<byte> clip = Clip1.AsSpan(255 - left[0]); // left [0] instead of left[-1], original left starts at -1
                    for (int y = 0; y < size; y++)
                    {
                        Span<byte> clipTable = clip[left[y + 1]..]; // left[y]
                        for (int x = 0; x < size; x++)
                        {
                            dst[x] = clipTable[top[x]];
                        }

                        dst = dst[WebpConstants.Bps..];
                    }
                }
            }
            else
            {
                HorizontalPred<TRow>(dst, left);
            }
        }
        else
        {
            // true motion without left samples (hence: with default 129 value)
            // is equivalent to VE prediction where you just copy the top samples.
            // Note that if top samples are not available, the default value is
            // then 129, and not 127 as in the VerticalPred case.
            if (!top.IsEmpty)
            {
                VerticalPred<TRow>(dst, top);
            }
            else
            {
                Fill<TRow>(dst, 129);
            }
        }
    }

    /// <summary>
    /// Fills a block with the rounded mean of the top row and the left column. When only one of them exists, its sum
    /// counts twice. Without both, the block gets the value 128.
    /// </summary>
    /// <typeparam name="TRow">The row operator that sets the block size.</typeparam>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="left">The top-left sample followed by the left column, or an empty span when no left column exists.</param>
    /// <param name="top">The top row, or an empty span when no top row exists.</param>
    /// <param name="round">The rounding term added to the sum: the block size.</param>
    /// <param name="shift">The right shift that divides the sum by two times the block size.</param>
    private static void DcMode<TRow>(Span<byte> dst, Span<byte> left, ReadOnlySpan<byte> top, int round, int shift)
        where TRow : struct, IPredictionRowOperator
    {
        int dc;
        if (!top.IsEmpty)
        {
            dc = SumRow<TRow>(top);

            if (!left.IsEmpty)
            {
                // top and left present.
                dc += SumRow<TRow>(left[1..]); // in the reference implementation, left starts at -1.
            }
            else
            {
                // top, but no left.
                dc += dc;
            }

            dc = (dc + round) >> shift;
        }
        else if (!left.IsEmpty)
        {
            // left but no top.
            dc = SumRow<TRow>(left[1..]); // in the reference implementation, left starts at -1.
            dc += dc;
            dc = (dc + round) >> shift;
        }
        else
        {
            // no top, no left, nothing.
            dc = 0x80;
        }

        Fill<TRow>(dst, dc);
    }

    /// <summary>
    /// Returns the sum of the first <see cref="IPredictionRowOperator.Size"/> samples.
    /// </summary>
    /// <typeparam name="TRow">The row operator that sets the sample count.</typeparam>
    /// <param name="samples">The samples.</param>
    /// <returns>The sum.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int SumRow<TRow>(ReadOnlySpan<byte> samples)
        where TRow : struct, IPredictionRowOperator
    {
        int size = TRow.Size;
        if (Vector128.IsHardwareAccelerated)
        {
            // The load sets the lanes after the row to zero. The absolute difference against zero is the sample itself,
            // so the horizontal sum of the result is the sum of the row.
            Vector128<byte> values = TRow.Load(ref MemoryMarshal.GetReference(samples[..size]));
            return (int)Vector128.Sum(Vector128_.SumAbsoluteDifferences(values, Vector128<byte>.Zero, Vector128<uint>.Zero));
        }

        int sum = 0;
        for (int j = 0; j < size; j++)
        {
            sum += samples[j];
        }

        return sum;
    }

    /// <summary>
    /// Fills all samples of a block with one value.
    /// </summary>
    /// <typeparam name="TRow">The row operator that sets the block size.</typeparam>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="value">The value, 0 to 255.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void Fill<TRow>(Span<byte> dst, int value)
        where TRow : struct, IPredictionRowOperator
    {
        if (Vector128.IsHardwareAccelerated)
        {
            StoreRows<TRow>(dst, Vector128.Create((byte)value));
        }
        else
        {
            Fill(dst, value, TRow.Size);
        }
    }

    /// <summary>
    /// Stores one row of samples to each row of a block.
    /// </summary>
    /// <typeparam name="TRow">The row operator that sets the block size.</typeparam>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="values">The row samples in the low lanes.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void StoreRows<TRow>(Span<byte> dst, Vector128<byte> values)
        where TRow : struct, IPredictionRowOperator
    {
        ref byte dstRef = ref GetBlockReference<TRow>(dst);
        for (nuint y = 0; y < (nuint)TRow.Size; y++)
        {
            TRow.Store(ref Unsafe.Add(ref dstRef, y * WebpConstants.Bps), values);
        }
    }

    /// <summary>
    /// Returns a reference to the first sample of a block, after one range check that covers all rows of the block.
    /// </summary>
    /// <typeparam name="TRow">The row operator that sets the block size.</typeparam>
    /// <param name="dst">The first sample of the block.</param>
    /// <returns>The reference to the first sample.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static ref byte GetBlockReference<TRow>(Span<byte> dst)
        where TRow : struct, IPredictionRowOperator
        => ref MemoryMarshal.GetReference(dst[..(((TRow.Size - 1) * WebpConstants.Bps) + TRow.Size)]);

    /// <summary>
    /// Stores the four rows of a 4x4 block. Byte x of each row value is the sample in column x.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="row0">Row 0.</param>
    /// <param name="row1">Row 1.</param>
    /// <param name="row2">Row 2.</param>
    /// <param name="row3">Row 3.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void Store4X4(Span<byte> dst, uint row0, uint row1, uint row2, uint row3)
    {
        ref byte dstRef = ref MemoryMarshal.GetReference(dst[..((3 * WebpConstants.Bps) + 4)]);
        Unsafe.WriteUnaligned(ref dstRef, row0);
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRef, (nuint)WebpConstants.Bps), row1);
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRef, (nuint)(2 * WebpConstants.Bps)), row2);
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRef, (nuint)(3 * WebpConstants.Bps)), row3);
    }

    /// <summary>
    /// Returns (a + (2 * b) + c + 2) &gt;&gt; 2 in each byte lane, the same value as <see cref="LossyUtils.Avg3"/>.
    /// </summary>
    /// <param name="a">The first outer samples.</param>
    /// <param name="b">The center samples.</param>
    /// <param name="c">The second outer samples.</param>
    /// <returns>The weighted averages.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static Vector128<byte> Avg3(Vector128<byte> a, Vector128<byte> b, Vector128<byte> c)
    {
        // The rounded average of a and c, less the low bit of a + c, is ac = (a + c) >> 1. Let a + c = (2 * ac) + r, with r
        // 0 or 1, and m = ac + b + 1. Then (a + (2 * b) + c + 2) >> 2 = ((2 * m) + r) >> 2 = m >> 1, because r cannot
        // carry into bit 1. The second rounded average gives m >> 1. No lane overflows 8 bits.
        Vector128<byte> ac = Vector128_.Average(a, c) - ((a ^ c) & Vector128<byte>.One);
        return Vector128_.Average(ac, b);
    }

    /// <summary>
    /// Writes the 4x4 true motion prediction. Each sample is the top sample plus the left sample, less the top-left
    /// sample, clamped to 0 to 255.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="boundary">The 13 boundary samples L K J I X A B C D E F G H.</param>
    private static void Tm4(Span<byte> dst, ReadOnlySpan<byte> boundary)
    {
        ref byte b = ref MemoryMarshal.GetReference(boundary);

        // The four top samples A B C D go in 16-bit lanes 0 to 3 and again in lanes 4 to 7. Thus one register holds two rows.
        ulong top = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref b, (nuint)5));
        Vector128<short> topBase = Vector128.WidenLower(Vector128.CreateScalar(top | (top << 32)).AsByte()).AsInt16();

        // The left sample of row y is boundary[3 - y]. Each delta is -255 to 255, so each sum is -255 to 510 and fits
        // a signed 16-bit lane. The unsigned saturating pack clamps the sums, as the clip table of the scalar path does.
        int topLeft = Unsafe.Add(ref b, (nuint)4);
        short d0 = (short)(Unsafe.Add(ref b, (nuint)3) - topLeft);
        short d1 = (short)(Unsafe.Add(ref b, (nuint)2) - topLeft);
        short d2 = (short)(Unsafe.Add(ref b, (nuint)1) - topLeft);
        short d3 = (short)(b - topLeft);
        Vector128<short> rows01 = topBase + Vector128.Create(d0, d0, d0, d0, d1, d1, d1, d1);
        Vector128<short> rows23 = topBase + Vector128.Create(d2, d2, d2, d2, d3, d3, d3, d3);

        // The pack gives four rows of four bytes: 32-bit lane y is row y.
        Vector128<uint> rows = Vector128_.PackUnsignedSaturate(rows01, rows23).AsUInt32();
        Store4X4(dst, rows.ToScalar(), rows.GetElement(1), rows.GetElement(2), rows.GetElement(3));
    }

    /// <summary>
    /// Writes the 4x4 vertical prediction. Each column is the smoothed top sample of that column.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="boundary">The 13 boundary samples L K J I X A B C D E F G H.</param>
    private static void Ve4(Span<byte> dst, ReadOnlySpan<byte> boundary)
    {
        // Byte lanes 0 to 7 hold X A B C D E F G. Lane x of the result is Avg3(top[x - 1], top[x], top[x + 1]).
        ulong xabcdefg = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref MemoryMarshal.GetReference(boundary), (nuint)4));
        Vector128<byte> avg = Avg3(
            Vector128.CreateScalar(xabcdefg).AsByte(),
            Vector128.CreateScalar(xabcdefg >> 8).AsByte(),
            Vector128.CreateScalar(xabcdefg >> 16).AsByte());

        uint vals = avg.AsUInt32().ToScalar();
        Store4X4(dst, vals, vals, vals, vals);
    }

    /// <summary>
    /// Writes the 4x4 down-right prediction. Each diagonal from top-left to bottom-right has one value.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="boundary">The 13 boundary samples L K J I X A B C D E F G H.</param>
    private static void Rd4(Span<byte> dst, ReadOnlySpan<byte> boundary)
    {
        // The edge runs from the bottom-left sample L to the top sample D: L K J I X A B C D. Lane i of the result is
        // Avg3(edge[i], edge[i + 1], edge[i + 2]). Lanes 0 to 7 hold the first 8 edge samples, and D enters at the top.
        ref byte b = ref MemoryMarshal.GetReference(boundary);
        ulong edge = Unsafe.ReadUnaligned<ulong>(ref b);
        ulong d = Unsafe.Add(ref b, (nuint)8);
        Vector128<byte> avg = Avg3(
            Vector128.CreateScalar(edge).AsByte(),
            Vector128.CreateScalar((edge >> 8) | (d << 56)).AsByte(),
            Vector128.CreateScalar((edge >> 16) | (d << 48)).AsByte());

        // Row y is lanes 3 - y to 6 - y.
        ulong r = avg.AsUInt64().ToScalar();
        Store4X4(dst, (uint)(r >> 24), (uint)(r >> 16), (uint)(r >> 8), (uint)r);
    }

    /// <summary>
    /// Writes the 4x4 vertical-right prediction.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="boundary">The 13 boundary samples L K J I X A B C D E F G H.</param>
    private static void Vr4(Span<byte> dst, ReadOnlySpan<byte> boundary)
    {
        ref byte b = ref MemoryMarshal.GetReference(boundary);
        byte i = Unsafe.Add(ref b, (nuint)3);
        byte j = Unsafe.Add(ref b, (nuint)2);
        byte k = Unsafe.Add(ref b, (nuint)1);
        byte x = Unsafe.Add(ref b, (nuint)4);

        // Byte lanes 0 to 7 hold X A B C D E F G. Lane n of abcd is Avg2(edge[n], edge[n + 1]): X A, A B, B C, C D.
        // The edge with I in front is I X A B C D E F. Lane n of efgh is Avg3 of three adjacent edge samples: I X A,
        // X A B, A B C, B C D.
        ulong xabcdefg = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref b, (nuint)4));
        Vector128<byte> xa = Vector128.CreateScalar(xabcdefg).AsByte();
        Vector128<byte> ab = Vector128.CreateScalar(xabcdefg >> 8).AsByte();
        uint abcd = Vector128_.Average(xa, ab).AsUInt32().ToScalar();
        uint efgh = Avg3(Vector128.CreateScalar((xabcdefg << 8) | i).AsByte(), xa, ab).AsUInt32().ToScalar();

        // Rows 2 and 3 are rows 0 and 1 moved one column to the right. Column 0 of these rows does not fit the pattern.
        Store4X4(dst, abcd, efgh, (abcd << 8) | LossyUtils.Avg3(j, i, x), (efgh << 8) | LossyUtils.Avg3(k, j, i));
    }

    /// <summary>
    /// Writes the 4x4 down-left prediction. Each diagonal from top-right to bottom-left has one value.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="boundary">The 13 boundary samples L K J I X A B C D E F G H.</param>
    private static void Ld4(Span<byte> dst, ReadOnlySpan<byte> boundary)
    {
        // Byte lanes 0 to 7 hold A B C D E F G H. Lane n of the result is Avg3(top[n], top[n + 1], top[n + 2]).
        // The third operand repeats H in lane 6, so lane 6 is Avg3(G, H, H).
        ulong abcdefgh = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref MemoryMarshal.GetReference(boundary), (nuint)5));
        Vector128<byte> avg = Avg3(
            Vector128.CreateScalar(abcdefgh).AsByte(),
            Vector128.CreateScalar(abcdefgh >> 8).AsByte(),
            Vector128.CreateScalar((abcdefgh >> 16) | ((abcdefgh >> 56) << 48)).AsByte());

        // Row y is lanes y to y + 3.
        ulong r = avg.AsUInt64().ToScalar();
        Store4X4(dst, (uint)r, (uint)(r >> 8), (uint)(r >> 16), (uint)(r >> 24));
    }

    /// <summary>
    /// Writes the 4x4 vertical-left prediction.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="boundary">The 13 boundary samples L K J I X A B C D E F G H.</param>
    private static void Vl4(Span<byte> dst, ReadOnlySpan<byte> boundary)
    {
        // Byte lanes 0 to 7 hold A B C D E F G H. Lane n of avg2 is Avg2(top[n], top[n + 1]).
        // Lane n of avg3 is Avg3(top[n], top[n + 1], top[n + 2]).
        ulong abcdefgh = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref MemoryMarshal.GetReference(boundary), (nuint)5));
        Vector128<byte> a = Vector128.CreateScalar(abcdefgh).AsByte();
        Vector128<byte> bc = Vector128.CreateScalar(abcdefgh >> 8).AsByte();
        ulong avg2 = Vector128_.Average(a, bc).AsUInt64().ToScalar();
        ulong avg3 = Avg3(a, bc, Vector128.CreateScalar(abcdefgh >> 16).AsByte()).AsUInt64().ToScalar();

        // Rows 2 and 3 are rows 0 and 1 moved one column to the left. Column 3 of these rows does not fit the pattern:
        // it is avg3 lane 4 in row 2 and avg3 lane 5 in row 3.
        uint row2 = ((uint)(avg2 >> 8) & 0x00FFFFFFu) | ((uint)(avg3 >> 32) << 24);
        uint row3 = ((uint)(avg3 >> 8) & 0x00FFFFFFu) | ((uint)(avg3 >> 40) << 24);
        Store4X4(dst, (uint)avg2, (uint)avg3, row2, row3);
    }

    /// <summary>
    /// Writes the 4x4 DC prediction: the rounded mean of the 4 top samples and the 4 left samples.
    /// </summary>
    /// <param name="dst">The first sample of the block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="a">The top sample A. The 5 samples before it are L K J I X, and the 7 after it are B C D E F G H.</param>
    private static void Dc4(ref byte dst, ref byte a)
    {
        uint dc = 4;
        for (nuint i = 0; i < 4; i++)
        {
            dc += (uint)(Unsafe.Add(ref a, i) + Unsafe.Subtract(ref a, 5 - i));
        }

        uint row = 0x01010101U * (dc >> 3);
        StoreRows(ref dst, row, row, row, row);
    }

    /// <summary>
    /// Writes the 4x4 true motion prediction. Each sample is the top sample plus the left sample, less the top-left sample,
    /// clamped to 0 to 255. This is the scalar form.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="top">The boundary samples, in the layout of <see cref="EncPredLuma4"/>.</param>
    /// <param name="topOffset">The index of the top sample A in <paramref name="top"/>.</param>
    private static void Tm4(Span<byte> dst, ReadOnlySpan<byte> top, int topOffset)
    {
        Span<byte> clip = Clip1.AsSpan(255 - top[topOffset - 1]);
        for (int y = 0; y < 4; y++)
        {
            Span<byte> clipTable = clip[top[topOffset - 2 - y]..];
            for (int x = 0; x < 4; x++)
            {
                dst[x] = clipTable[top[topOffset + x]];
            }

            dst = dst[WebpConstants.Bps..];
        }
    }

    /// <summary>
    /// Writes the 4x4 vertical prediction. Each column is the smoothed top sample of that column. This is the scalar form.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="top">The boundary samples, in the layout of <see cref="EncPredLuma4"/>.</param>
    /// <param name="topOffset">The index of the top sample A in <paramref name="top"/>.</param>
    /// <param name="vals">A scratch buffer of 4 samples that gets the smoothed top row.</param>
    private static void Ve4(Span<byte> dst, ReadOnlySpan<byte> top, int topOffset, Span<byte> vals)
    {
        // vertical
        vals[0] = LossyUtils.Avg3(top[topOffset - 1], top[topOffset], top[topOffset + 1]);
        vals[1] = LossyUtils.Avg3(top[topOffset], top[topOffset + 1], top[topOffset + 2]);
        vals[2] = LossyUtils.Avg3(top[topOffset + 1], top[topOffset + 2], top[topOffset + 3]);
        vals[3] = LossyUtils.Avg3(top[topOffset + 2], top[topOffset + 3], top[topOffset + 4]);
        for (int i = 0; i < 4; i++)
        {
            vals.CopyTo(dst[(i * WebpConstants.Bps)..]);
        }
    }

    /// <summary>
    /// Writes the 4x4 horizontal prediction. Each row is the smoothed left sample of that row.
    /// </summary>
    /// <param name="dst">The first sample of the block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="a">The top sample A. The 5 samples before it are L K J I X.</param>
    private static void He4(ref byte dst, ref byte a)
    {
        byte x = Unsafe.Subtract(ref a, (nuint)1);
        byte i = Unsafe.Subtract(ref a, (nuint)2);
        byte j = Unsafe.Subtract(ref a, (nuint)3);
        byte k = Unsafe.Subtract(ref a, (nuint)4);
        byte l = Unsafe.Subtract(ref a, (nuint)5);
        StoreRows(
            ref dst,
            0x01010101U * LossyUtils.Avg3(x, i, j),
            0x01010101U * LossyUtils.Avg3(i, j, k),
            0x01010101U * LossyUtils.Avg3(j, k, l),
            0x01010101U * LossyUtils.Avg3(k, l, l));
    }

    /// <summary>
    /// Writes the 4x4 down-right prediction. Each diagonal from top-left to bottom-right has one value. This is the scalar form.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="top">The boundary samples, in the layout of <see cref="EncPredLuma4"/>.</param>
    /// <param name="topOffset">The index of the top sample A in <paramref name="top"/>.</param>
    private static void Rd4(Span<byte> dst, ReadOnlySpan<byte> top, int topOffset)
    {
        byte x = top[topOffset - 1];
        byte i = top[topOffset - 2];
        byte j = top[topOffset - 3];
        byte k = top[topOffset - 4];
        byte l = top[topOffset - 5];
        byte a = top[topOffset];
        byte b = top[topOffset + 1];
        byte c = top[topOffset + 2];
        byte d = top[topOffset + 3];

        LossyUtils.Dst(dst, 0, 3, LossyUtils.Avg3(j, k, l));
        byte ijk = LossyUtils.Avg3(i, j, k);
        LossyUtils.Dst(dst, 0, 2, ijk);
        LossyUtils.Dst(dst, 1, 3, ijk);
        byte xij = LossyUtils.Avg3(x, i, j);
        LossyUtils.Dst(dst, 0, 1, xij);
        LossyUtils.Dst(dst, 1, 2, xij);
        LossyUtils.Dst(dst, 2, 3, xij);
        byte axi = LossyUtils.Avg3(a, x, i);
        LossyUtils.Dst(dst, 0, 0, axi);
        LossyUtils.Dst(dst, 1, 1, axi);
        LossyUtils.Dst(dst, 2, 2, axi);
        LossyUtils.Dst(dst, 3, 3, axi);
        byte bax = LossyUtils.Avg3(b, a, x);
        LossyUtils.Dst(dst, 1, 0, bax);
        LossyUtils.Dst(dst, 2, 1, bax);
        LossyUtils.Dst(dst, 3, 2, bax);
        byte cba = LossyUtils.Avg3(c, b, a);
        LossyUtils.Dst(dst, 2, 0, cba);
        LossyUtils.Dst(dst, 3, 1, cba);
        LossyUtils.Dst(dst, 3, 0, LossyUtils.Avg3(d, c, b));
    }

    /// <summary>
    /// Writes the 4x4 vertical-right prediction. This is the scalar form.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="top">The boundary samples, in the layout of <see cref="EncPredLuma4"/>.</param>
    /// <param name="topOffset">The index of the top sample A in <paramref name="top"/>.</param>
    private static void Vr4(Span<byte> dst, ReadOnlySpan<byte> top, int topOffset)
    {
        byte x = top[topOffset - 1];
        byte i = top[topOffset - 2];
        byte j = top[topOffset - 3];
        byte k = top[topOffset - 4];
        byte a = top[topOffset];
        byte b = top[topOffset + 1];
        byte c = top[topOffset + 2];
        byte d = top[topOffset + 3];

        byte xa = LossyUtils.Avg2(x, a);
        LossyUtils.Dst(dst, 0, 0, xa);
        LossyUtils.Dst(dst, 1, 2, xa);
        byte ab = LossyUtils.Avg2(a, b);
        LossyUtils.Dst(dst, 1, 0, ab);
        LossyUtils.Dst(dst, 2, 2, ab);
        byte bc = LossyUtils.Avg2(b, c);
        LossyUtils.Dst(dst, 2, 0, bc);
        LossyUtils.Dst(dst, 3, 2, bc);
        LossyUtils.Dst(dst, 3, 0, LossyUtils.Avg2(c, d));
        LossyUtils.Dst(dst, 0, 3, LossyUtils.Avg3(k, j, i));
        LossyUtils.Dst(dst, 0, 2, LossyUtils.Avg3(j, i, x));
        byte ixa = LossyUtils.Avg3(i, x, a);
        LossyUtils.Dst(dst, 0, 1, ixa);
        LossyUtils.Dst(dst, 1, 3, ixa);
        byte xab = LossyUtils.Avg3(x, a, b);
        LossyUtils.Dst(dst, 1, 1, xab);
        LossyUtils.Dst(dst, 2, 3, xab);
        byte abc = LossyUtils.Avg3(a, b, c);
        LossyUtils.Dst(dst, 2, 1, abc);
        LossyUtils.Dst(dst, 3, 3, abc);
        LossyUtils.Dst(dst, 3, 1, LossyUtils.Avg3(b, c, d));
    }

    /// <summary>
    /// Writes the 4x4 down-left prediction. Each diagonal from top-right to bottom-left has one value. This is the scalar form.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="top">The boundary samples, in the layout of <see cref="EncPredLuma4"/>.</param>
    /// <param name="topOffset">The index of the top sample A in <paramref name="top"/>.</param>
    private static void Ld4(Span<byte> dst, ReadOnlySpan<byte> top, int topOffset)
    {
        byte a = top[topOffset + 0];
        byte b = top[topOffset + 1];
        byte c = top[topOffset + 2];
        byte d = top[topOffset + 3];
        byte e = top[topOffset + 4];
        byte f = top[topOffset + 5];
        byte g = top[topOffset + 6];
        byte h = top[topOffset + 7];

        LossyUtils.Dst(dst, 0, 0, LossyUtils.Avg3(a, b, c));
        byte bcd = LossyUtils.Avg3(b, c, d);
        LossyUtils.Dst(dst, 1, 0, bcd);
        LossyUtils.Dst(dst, 0, 1, bcd);
        byte cde = LossyUtils.Avg3(c, d, e);
        LossyUtils.Dst(dst, 2, 0, cde);
        LossyUtils.Dst(dst, 1, 1, cde);
        LossyUtils.Dst(dst, 0, 2, cde);
        byte def = LossyUtils.Avg3(d, e, f);
        LossyUtils.Dst(dst, 3, 0, def);
        LossyUtils.Dst(dst, 2, 1, def);
        LossyUtils.Dst(dst, 1, 2, def);
        LossyUtils.Dst(dst, 0, 3, def);
        byte efg = LossyUtils.Avg3(e, f, g);
        LossyUtils.Dst(dst, 3, 1, efg);
        LossyUtils.Dst(dst, 2, 2, efg);
        LossyUtils.Dst(dst, 1, 3, efg);
        byte fgh = LossyUtils.Avg3(f, g, h);
        LossyUtils.Dst(dst, 3, 2, fgh);
        LossyUtils.Dst(dst, 2, 3, fgh);
        LossyUtils.Dst(dst, 3, 3, LossyUtils.Avg3(g, h, h));
    }

    /// <summary>
    /// Writes the 4x4 vertical-left prediction. This is the scalar form.
    /// </summary>
    /// <param name="dst">The first sample of the block.</param>
    /// <param name="top">The boundary samples, in the layout of <see cref="EncPredLuma4"/>.</param>
    /// <param name="topOffset">The index of the top sample A in <paramref name="top"/>.</param>
    private static void Vl4(Span<byte> dst, ReadOnlySpan<byte> top, int topOffset)
    {
        byte a = top[topOffset + 0];
        byte b = top[topOffset + 1];
        byte c = top[topOffset + 2];
        byte d = top[topOffset + 3];
        byte e = top[topOffset + 4];
        byte f = top[topOffset + 5];
        byte g = top[topOffset + 6];
        byte h = top[topOffset + 7];

        LossyUtils.Dst(dst, 0, 0, LossyUtils.Avg2(a, b));
        byte bc = LossyUtils.Avg2(b, c);
        LossyUtils.Dst(dst, 1, 0, bc);
        LossyUtils.Dst(dst, 0, 2, bc);
        byte cd = LossyUtils.Avg2(c, d);
        LossyUtils.Dst(dst, 2, 0, cd);
        LossyUtils.Dst(dst, 1, 2, cd);
        byte de = LossyUtils.Avg2(d, e);
        LossyUtils.Dst(dst, 3, 0, de);
        LossyUtils.Dst(dst, 2, 2, de);
        LossyUtils.Dst(dst, 0, 1, LossyUtils.Avg3(a, b, c));
        byte bcd = LossyUtils.Avg3(b, c, d);
        LossyUtils.Dst(dst, 1, 1, bcd);
        LossyUtils.Dst(dst, 0, 3, bcd);
        byte cde = LossyUtils.Avg3(c, d, e);
        LossyUtils.Dst(dst, 2, 1, cde);
        LossyUtils.Dst(dst, 1, 3, cde);
        byte def = LossyUtils.Avg3(d, e, f);
        LossyUtils.Dst(dst, 3, 1, def);
        LossyUtils.Dst(dst, 2, 3, def);
        LossyUtils.Dst(dst, 3, 2, LossyUtils.Avg3(e, f, g));
        LossyUtils.Dst(dst, 3, 3, LossyUtils.Avg3(f, g, h));
    }

    /// <summary>
    /// Writes the 4x4 horizontal-down prediction.
    /// </summary>
    /// <param name="dst">The first sample of the block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="a">The top sample A. The 5 samples before it are L K J I X, and the 2 after it are B C.</param>
    private static void Hd4(ref byte dst, ref byte a)
    {
        byte x = Unsafe.Subtract(ref a, (nuint)1);
        byte i = Unsafe.Subtract(ref a, (nuint)2);
        byte j = Unsafe.Subtract(ref a, (nuint)3);
        byte k = Unsafe.Subtract(ref a, (nuint)4);
        byte l = Unsafe.Subtract(ref a, (nuint)5);
        byte b = Unsafe.Add(ref a, (nuint)1);
        byte c = Unsafe.Add(ref a, (nuint)2);

        byte ix = LossyUtils.Avg2(i, x);
        byte ji = LossyUtils.Avg2(j, i);
        byte kj = LossyUtils.Avg2(k, j);
        byte lk = LossyUtils.Avg2(l, k);
        byte abc = LossyUtils.Avg3(a, b, c);
        byte xab = LossyUtils.Avg3(x, a, b);
        byte ixa = LossyUtils.Avg3(i, x, a);
        byte jix = LossyUtils.Avg3(j, i, x);
        byte kji = LossyUtils.Avg3(k, j, i);
        byte lkj = LossyUtils.Avg3(l, k, j);

        // Each row moves two samples to the right and takes the next pair of values on the left.
        StoreRows(ref dst, Pack(ix, ixa, xab, abc), Pack(ji, jix, ix, ixa), Pack(kj, kji, ji, jix), Pack(lk, lkj, kj, kji));
    }

    /// <summary>
    /// Writes the 4x4 horizontal-up prediction. It reads only the left samples. The samples below the left column repeat L.
    /// </summary>
    /// <param name="dst">The first sample of the block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="a">The top sample A. The 5 samples before it are L K J I X.</param>
    private static void Hu4(ref byte dst, ref byte a)
    {
        byte i = Unsafe.Subtract(ref a, (nuint)2);
        byte j = Unsafe.Subtract(ref a, (nuint)3);
        byte k = Unsafe.Subtract(ref a, (nuint)4);
        byte l = Unsafe.Subtract(ref a, (nuint)5);

        byte ij = LossyUtils.Avg2(i, j);
        byte jk = LossyUtils.Avg2(j, k);
        byte kl = LossyUtils.Avg2(k, l);
        byte ijk = LossyUtils.Avg3(i, j, k);
        byte jkl = LossyUtils.Avg3(j, k, l);
        byte kll = LossyUtils.Avg3(k, l, l);

        // Each row moves two samples to the left, and L fills the rest.
        StoreRows(ref dst, Pack(ij, ijk, jk, jkl), Pack(jk, jkl, kl, kll), Pack(kl, kll, l, l), 0x01010101U * l);
    }

    /// <summary>
    /// Packs the 4 samples of one row into a word, the first sample in the low byte, as a little-endian store writes them.
    /// </summary>
    /// <param name="s0">The first sample.</param>
    /// <param name="s1">The second sample.</param>
    /// <param name="s2">The third sample.</param>
    /// <param name="s3">The fourth sample.</param>
    /// <returns>The packed row.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static uint Pack(byte s0, byte s1, byte s2, byte s3) => s0 | ((uint)s1 << 8) | ((uint)s2 << 16) | ((uint)s3 << 24);

    /// <summary>
    /// Stores the 4 packed rows of a 4x4 block, one word store for each row.
    /// </summary>
    /// <param name="dst">The first sample of the block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="row0">The first row.</param>
    /// <param name="row1">The second row.</param>
    /// <param name="row2">The third row.</param>
    /// <param name="row3">The fourth row.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void StoreRows(ref byte dst, uint row0, uint row1, uint row2, uint row3)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(MemoryMarshal.CreateSpan(ref dst, 4), row0);
        BinaryPrimitives.WriteUInt32LittleEndian(MemoryMarshal.CreateSpan(ref Unsafe.Add(ref dst, (nuint)WebpConstants.Bps), 4), row1);
        BinaryPrimitives.WriteUInt32LittleEndian(MemoryMarshal.CreateSpan(ref Unsafe.Add(ref dst, (nuint)(2 * WebpConstants.Bps)), 4), row2);
        BinaryPrimitives.WriteUInt32LittleEndian(MemoryMarshal.CreateSpan(ref Unsafe.Add(ref dst, (nuint)(3 * WebpConstants.Bps)), 4), row3);
    }

    /// <summary>
    /// Fills a square block with one value.
    /// </summary>
    /// <param name="dst">The first sample of the block. The rows have a stride of <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="value">The value of each sample.</param>
    /// <param name="size">The width and the height of the block.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void Fill(Span<byte> dst, int value, int size)
    {
        for (int j = 0; j < size; j++)
        {
            dst.Slice(j * WebpConstants.Bps, size).Fill((byte)value);
        }
    }

    /// <summary>
    /// Clamps a value to 0 to 255.
    /// </summary>
    /// <param name="v">The value.</param>
    /// <returns>The clamped value.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static byte Clip8b(int v) => (v & ~0xff) == 0 ? (byte)v : v < 0 ? (byte)0 : (byte)255;

    /// <summary>
    /// Adds one descaled inverse transform value to a prediction sample, clamps the sum to 0 to 255 and stores it.
    /// </summary>
    /// <param name="dst">The first destination sample of the block.</param>
    /// <param name="reference">The first prediction sample of the block.</param>
    /// <param name="offset">The offset of the sample in the block.</param>
    /// <param name="v">The inverse transform value before the descale by 8.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void Store(ref byte dst, ref byte reference, nuint offset, int v)
        => Unsafe.Add(ref dst, offset) = Numerics.ClampToByte(Unsafe.Add(ref reference, offset) + (v >> 3));

    /// <summary>
    /// Multiplies a value by a 16.16 fixed-point multiplier.
    /// </summary>
    /// <param name="a">The value.</param>
    /// <param name="b">The multiplier in 16.16 fixed point.</param>
    /// <returns>(a * b) &gt;&gt; 16.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int Mul(int a, int b) => (a * b) >> 16;
}
