// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <content>
/// Contains the predictor operators of the predictor transform, and the methods that add or subtract their predictions for a run of pixels.
/// </content>
internal static partial class LosslessUtils
{
    /// <summary>
    /// Defines the prediction of one predictor mode, in scalar and SIMD forms.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The encoder writes pixel - prediction, and the decoder writes residual + prediction, each channel modulo 256. See the WebP Lossless Bitstream
    /// Specification, section 4.1 "Predictor Transform": https://developers.google.com/speed/webp/docs/webp_lossless_bitstream_specification.
    /// Thus one operator serves the encoder and the decoder.
    /// </para>
    /// <para>
    /// Each vector form works lane by lane: each 32-bit lane holds one ARGB pixel, one channel in each byte. The same form predicts one pixel in the low lane,
    /// or a whole vector of pixels.
    /// </para>
    /// </remarks>
    private interface IPredictorOperator
    {
        /// <summary>
        /// Gets a value indicating whether the prediction reads the left pixel.
        /// </summary>
        static abstract bool UsesLeft { get; }

        /// <summary>
        /// Gets a value indicating whether the prediction reads the top pixel.
        /// </summary>
        static abstract bool UsesTop { get; }

        /// <summary>
        /// Gets a value indicating whether the prediction reads the top-left pixel.
        /// </summary>
        static abstract bool UsesTopLeft { get; }

        /// <summary>
        /// Gets a value indicating whether the prediction reads the top-right pixel.
        /// </summary>
        static abstract bool UsesTopRight { get; }

        /// <summary>
        /// Predicts one pixel.
        /// </summary>
        /// <param name="left">The left pixel.</param>
        /// <param name="top">The top pixel. The top-left and top-right pixels are at offsets -1 and +1.</param>
        /// <returns>The prediction.</returns>
        static abstract uint Predict(uint left, ref uint top);

        /// <summary>
        /// Predicts the pixels of the 32-bit lanes.
        /// </summary>
        /// <param name="left">The left pixels.</param>
        /// <param name="top">The top pixels.</param>
        /// <param name="topLeft">The top-left pixels.</param>
        /// <param name="topRight">The top-right pixels.</param>
        /// <returns>The predictions.</returns>
        static abstract Vector128<byte> Predict(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight);

        /// <summary>
        /// Predicts one pixel in 32-bit lane 0. Lanes 1 to 3 of each input are zero.
        /// </summary>
        /// <remarks>
        /// The decoder uses this form only for the modes that read the left pixel. These modes reconstruct one pixel for each step, and the prediction is on
        /// the dependency chain of the row. Their predictions of zero lanes are zero, so the next left pixel has zero lanes too. The zero lanes let a mode use
        /// a shorter chain than <see cref="Predict(Vector128{byte}, Vector128{byte}, Vector128{byte}, Vector128{byte})"/>.
        /// </remarks>
        /// <param name="left">The left pixel.</param>
        /// <param name="top">The top pixel.</param>
        /// <param name="topLeft">The top-left pixel.</param>
        /// <param name="topRight">The top-right pixel.</param>
        /// <returns>The prediction.</returns>
        static abstract Vector128<byte> PredictPixel(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight);

        /// <summary>
        /// Predicts the pixels of the 32-bit lanes.
        /// </summary>
        /// <param name="left">The left pixels.</param>
        /// <param name="top">The top pixels.</param>
        /// <param name="topLeft">The top-left pixels.</param>
        /// <param name="topRight">The top-right pixels.</param>
        /// <returns>The predictions.</returns>
        static abstract Vector256<byte> Predict(Vector256<byte> left, Vector256<byte> top, Vector256<byte> topLeft, Vector256<byte> topRight);

        /// <summary>
        /// Predicts the pixels of the 32-bit lanes.
        /// </summary>
        /// <param name="left">The left pixels.</param>
        /// <param name="top">The top pixels.</param>
        /// <param name="topLeft">The top-left pixels.</param>
        /// <param name="topRight">The top-right pixels.</param>
        /// <returns>The predictions.</returns>
        static abstract Vector512<byte> Predict(Vector512<byte> left, Vector512<byte> top, Vector512<byte> topLeft, Vector512<byte> topRight);
    }

    /// <summary>
    /// Adds the predictions of a predictor mode to a run of residuals, in place.
    /// </summary>
    /// <param name="mode">The predictor mode, from 0 to 15. The modes 14 and 15 are not valid, and they use mode 0, as in libwebp.</param>
    /// <param name="pixels">The first residual. The pixel at offset -1 is final when the mode reads the left pixel.</param>
    /// <param name="upper">The top pixel of the first residual. The pixels at offsets -1 and +1 exist when the mode reads them.</param>
    /// <param name="count">The number of pixels.</param>
    public static void PredictorAdd(int mode, ref uint pixels, ref uint upper, int count)
    {
        switch (mode)
        {
            case 1:
                // The left predictor adds the left pixel to each residual. The shared prefix sum reconstructs 4 pixels for each step.
                SimdUtils.AddLeft(MemoryMarshal.CreateSpan(ref Unsafe.As<uint, byte>(ref pixels), count * 4), 4, Unsafe.Subtract(ref pixels, (nuint)1));
                break;
            case 2:
                PredictorAdd<Predictor2Operator>(ref pixels, ref upper, count);
                break;
            case 3:
                PredictorAdd<Predictor3Operator>(ref pixels, ref upper, count);
                break;
            case 4:
                PredictorAdd<Predictor4Operator>(ref pixels, ref upper, count);
                break;
            case 5:
                PredictorAdd<Predictor5Operator>(ref pixels, ref upper, count);
                break;
            case 6:
                PredictorAdd<Predictor6Operator>(ref pixels, ref upper, count);
                break;
            case 7:
                PredictorAdd<Predictor7Operator>(ref pixels, ref upper, count);
                break;
            case 8:
                PredictorAdd<Predictor8Operator>(ref pixels, ref upper, count);
                break;
            case 9:
                PredictorAdd<Predictor9Operator>(ref pixels, ref upper, count);
                break;
            case 10:
                PredictorAdd<Predictor10Operator>(ref pixels, ref upper, count);
                break;
            case 11:
                PredictorAdd<Predictor11Operator>(ref pixels, ref upper, count);
                break;
            case 12:
                PredictorAdd<Predictor12Operator>(ref pixels, ref upper, count);
                break;
            case 13:
                PredictorAdd<Predictor13Operator>(ref pixels, ref upper, count);
                break;
            default:
                // Mode 0, and the modes 14 and 15, which are not valid. libwebp uses mode 0 for them.
                PredictorAdd<Predictor0Operator>(ref pixels, ref upper, count);
                break;
        }
    }

    /// <summary>
    /// Subtracts the predictions of a predictor mode from a run of pixels.
    /// </summary>
    /// <param name="mode">The predictor mode, from 0 to 13.</param>
    /// <param name="input">The first pixel. The pixel at offset -1 exists when the mode reads the left pixel.</param>
    /// <param name="upper">The top pixel of the first pixel. The pixels at offsets -1 and +1 exist when the mode reads them.</param>
    /// <param name="count">The number of pixels.</param>
    /// <param name="output">The first residual to write.</param>
    public static void PredictorSub(int mode, ref uint input, ref uint upper, int count, ref uint output)
    {
        switch (mode)
        {
            case 1:
                PredictorSub<Predictor1Operator>(ref input, ref upper, count, ref output);
                break;
            case 2:
                PredictorSub<Predictor2Operator>(ref input, ref upper, count, ref output);
                break;
            case 3:
                PredictorSub<Predictor3Operator>(ref input, ref upper, count, ref output);
                break;
            case 4:
                PredictorSub<Predictor4Operator>(ref input, ref upper, count, ref output);
                break;
            case 5:
                PredictorSub<Predictor5Operator>(ref input, ref upper, count, ref output);
                break;
            case 6:
                PredictorSub<Predictor6Operator>(ref input, ref upper, count, ref output);
                break;
            case 7:
                PredictorSub<Predictor7Operator>(ref input, ref upper, count, ref output);
                break;
            case 8:
                PredictorSub<Predictor8Operator>(ref input, ref upper, count, ref output);
                break;
            case 9:
                PredictorSub<Predictor9Operator>(ref input, ref upper, count, ref output);
                break;
            case 10:
                PredictorSub<Predictor10Operator>(ref input, ref upper, count, ref output);
                break;
            case 11:
                PredictorSub<Predictor11Operator>(ref input, ref upper, count, ref output);
                break;
            case 12:
                PredictorSub<Predictor12Operator>(ref input, ref upper, count, ref output);
                break;
            case 13:
                PredictorSub<Predictor13Operator>(ref input, ref upper, count, ref output);
                break;
            default:
                PredictorSub<Predictor0Operator>(ref input, ref upper, count, ref output);
                break;
        }
    }

    /// <summary>
    /// Predicts one pixel with a predictor mode.
    /// </summary>
    /// <param name="mode">The predictor mode, from 0 to 13.</param>
    /// <param name="left">The left pixel.</param>
    /// <param name="top">The top pixel. The top-left and top-right pixels are at offsets -1 and +1.</param>
    /// <returns>The prediction.</returns>
    public static uint Predict(int mode, uint left, ref uint top)
        => mode switch
        {
            1 => Predictor1Operator.Predict(left, ref top),
            2 => Predictor2Operator.Predict(left, ref top),
            3 => Predictor3Operator.Predict(left, ref top),
            4 => Predictor4Operator.Predict(left, ref top),
            5 => Predictor5Operator.Predict(left, ref top),
            6 => Predictor6Operator.Predict(left, ref top),
            7 => Predictor7Operator.Predict(left, ref top),
            8 => Predictor8Operator.Predict(left, ref top),
            9 => Predictor9Operator.Predict(left, ref top),
            10 => Predictor10Operator.Predict(left, ref top),
            11 => Predictor11Operator.Predict(left, ref top),
            12 => Predictor12Operator.Predict(left, ref top),
            13 => Predictor13Operator.Predict(left, ref top),
            _ => Predictor0Operator.Predict(left, ref top),
        };

    /// <summary>
    /// Adds the predictions of <typeparamref name="TOperator"/> to a run of residuals, in place.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A mode that does not read the left pixel reads only the row above, which is final. Thus each pixel reconstructs on its own, and the run uses the
    /// widest vectors, from the same offset in each width, then the scalar form for the remainder.
    /// </para>
    /// <para>
    /// A mode that reads the left pixel must wait for the pixel to its left. One step handles one pixel in the low lane of a <see cref="Vector128{T}"/>, and
    /// the reconstructed pixel stays in a register as the next left pixel. Thus the dependency chain has no store and load. A wider vector does not reduce
    /// the step count.
    /// </para>
    /// </remarks>
    /// <typeparam name="TOperator">The predictor operator.</typeparam>
    /// <param name="pixels">The first residual.</param>
    /// <param name="upper">The top pixel of the first residual.</param>
    /// <param name="count">The number of pixels.</param>
    private static void PredictorAdd<TOperator>(ref uint pixels, ref uint upper, int count)
        where TOperator : struct, IPredictorOperator
    {
        // The neighbor rows start one pixel before and one pixel after the top pixel. The vector loads use the same offset in each row.
        ref uint topLeftRow = ref Unsafe.Subtract(ref upper, (nuint)1);
        ref uint topRightRow = ref Unsafe.Add(ref upper, (nuint)1);
        nuint length = (uint)count;
        nuint x = 0;
        if (!TOperator.UsesLeft)
        {
            if (Vector512.IsHardwareAccelerated)
            {
                for (; x + (uint)Vector512<uint>.Count <= length; x += (uint)Vector512<uint>.Count)
                {
                    Vector512<byte> top = TOperator.UsesTop ? Vector512.LoadUnsafe(ref upper, x).AsByte() : default;
                    Vector512<byte> topLeft = TOperator.UsesTopLeft ? Vector512.LoadUnsafe(ref topLeftRow, x).AsByte() : default;
                    Vector512<byte> topRight = TOperator.UsesTopRight ? Vector512.LoadUnsafe(ref topRightRow, x).AsByte() : default;
                    Vector512<byte> prediction = TOperator.Predict(default, top, topLeft, topRight);
                    (Vector512.LoadUnsafe(ref pixels, x).AsByte() + prediction).AsUInt32().StoreUnsafe(ref pixels, x);
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                for (; x + (uint)Vector256<uint>.Count <= length; x += (uint)Vector256<uint>.Count)
                {
                    Vector256<byte> top = TOperator.UsesTop ? Vector256.LoadUnsafe(ref upper, x).AsByte() : default;
                    Vector256<byte> topLeft = TOperator.UsesTopLeft ? Vector256.LoadUnsafe(ref topLeftRow, x).AsByte() : default;
                    Vector256<byte> topRight = TOperator.UsesTopRight ? Vector256.LoadUnsafe(ref topRightRow, x).AsByte() : default;
                    Vector256<byte> prediction = TOperator.Predict(default, top, topLeft, topRight);
                    (Vector256.LoadUnsafe(ref pixels, x).AsByte() + prediction).AsUInt32().StoreUnsafe(ref pixels, x);
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                for (; x + (uint)Vector128<uint>.Count <= length; x += (uint)Vector128<uint>.Count)
                {
                    Vector128<byte> top = TOperator.UsesTop ? Vector128.LoadUnsafe(ref upper, x).AsByte() : default;
                    Vector128<byte> topLeft = TOperator.UsesTopLeft ? Vector128.LoadUnsafe(ref topLeftRow, x).AsByte() : default;
                    Vector128<byte> topRight = TOperator.UsesTopRight ? Vector128.LoadUnsafe(ref topRightRow, x).AsByte() : default;
                    Vector128<byte> prediction = TOperator.Predict(default, top, topLeft, topRight);
                    (Vector128.LoadUnsafe(ref pixels, x).AsByte() + prediction).AsUInt32().StoreUnsafe(ref pixels, x);
                }
            }

            for (; x < length; x++)
            {
                ref uint pixel = ref Unsafe.Add(ref pixels, x);
                pixel = AddPixels(pixel, TOperator.Predict(0, ref Unsafe.Add(ref upper, x)));
            }

            return;
        }

        if (Vector128.IsHardwareAccelerated)
        {
            // Lane layout: the pixel is the low 32-bit lane, one channel in each byte lane. The byte add wraps each channel modulo 256.
            Vector128<byte> left = Vector128.CreateScalar(Unsafe.Subtract(ref pixels, (nuint)1)).AsByte();
            for (; x < length; x++)
            {
                ref uint top = ref Unsafe.Add(ref upper, x);
                Vector128<byte> topPixel = TOperator.UsesTop ? Vector128.CreateScalar(top).AsByte() : default;
                Vector128<byte> topLeft = TOperator.UsesTopLeft ? Vector128.CreateScalar(Unsafe.Subtract(ref top, (nuint)1)).AsByte() : default;
                Vector128<byte> topRight = TOperator.UsesTopRight ? Vector128.CreateScalar(Unsafe.Add(ref top, (nuint)1)).AsByte() : default;
                ref uint pixel = ref Unsafe.Add(ref pixels, x);
                left = Vector128.CreateScalar(pixel).AsByte() + TOperator.PredictPixel(left, topPixel, topLeft, topRight);
                pixel = left.AsUInt32().ToScalar();
            }

            return;
        }

        uint leftPixel = Unsafe.Subtract(ref pixels, (nuint)1);
        for (; x < length; x++)
        {
            ref uint pixel = ref Unsafe.Add(ref pixels, x);
            pixel = leftPixel = AddPixels(pixel, TOperator.Predict(leftPixel, ref Unsafe.Add(ref upper, x)));
        }
    }

    /// <summary>
    /// Subtracts the predictions of <typeparamref name="TOperator"/> from a run of pixels.
    /// </summary>
    /// <remarks>
    /// Each prediction reads only source pixels, which the method does not change. Thus each residual is on its own for each mode, and the run uses the
    /// widest vectors, from the same offset in each width, then the scalar form for the remainder.
    /// </remarks>
    /// <typeparam name="TOperator">The predictor operator.</typeparam>
    /// <param name="input">The first pixel.</param>
    /// <param name="upper">The top pixel of the first pixel.</param>
    /// <param name="count">The number of pixels.</param>
    /// <param name="output">The first residual to write.</param>
    private static void PredictorSub<TOperator>(ref uint input, ref uint upper, int count, ref uint output)
        where TOperator : struct, IPredictorOperator
    {
        // The left row starts one pixel before the first pixel, and the neighbor rows one pixel before and one pixel after the top pixel. The vector loads use
        // the same offset in each row.
        ref uint leftRow = ref Unsafe.Subtract(ref input, (nuint)1);
        ref uint topLeftRow = ref Unsafe.Subtract(ref upper, (nuint)1);
        ref uint topRightRow = ref Unsafe.Add(ref upper, (nuint)1);
        nuint length = (uint)count;
        nuint x = 0;
        if (Vector512.IsHardwareAccelerated)
        {
            for (; x + (uint)Vector512<uint>.Count <= length; x += (uint)Vector512<uint>.Count)
            {
                Vector512<byte> left = TOperator.UsesLeft ? Vector512.LoadUnsafe(ref leftRow, x).AsByte() : default;
                Vector512<byte> top = TOperator.UsesTop ? Vector512.LoadUnsafe(ref upper, x).AsByte() : default;
                Vector512<byte> topLeft = TOperator.UsesTopLeft ? Vector512.LoadUnsafe(ref topLeftRow, x).AsByte() : default;
                Vector512<byte> topRight = TOperator.UsesTopRight ? Vector512.LoadUnsafe(ref topRightRow, x).AsByte() : default;
                Vector512<byte> prediction = TOperator.Predict(left, top, topLeft, topRight);
                (Vector512.LoadUnsafe(ref input, x).AsByte() - prediction).AsUInt32().StoreUnsafe(ref output, x);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            for (; x + (uint)Vector256<uint>.Count <= length; x += (uint)Vector256<uint>.Count)
            {
                Vector256<byte> left = TOperator.UsesLeft ? Vector256.LoadUnsafe(ref leftRow, x).AsByte() : default;
                Vector256<byte> top = TOperator.UsesTop ? Vector256.LoadUnsafe(ref upper, x).AsByte() : default;
                Vector256<byte> topLeft = TOperator.UsesTopLeft ? Vector256.LoadUnsafe(ref topLeftRow, x).AsByte() : default;
                Vector256<byte> topRight = TOperator.UsesTopRight ? Vector256.LoadUnsafe(ref topRightRow, x).AsByte() : default;
                Vector256<byte> prediction = TOperator.Predict(left, top, topLeft, topRight);
                (Vector256.LoadUnsafe(ref input, x).AsByte() - prediction).AsUInt32().StoreUnsafe(ref output, x);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; x + (uint)Vector128<uint>.Count <= length; x += (uint)Vector128<uint>.Count)
            {
                Vector128<byte> left = TOperator.UsesLeft ? Vector128.LoadUnsafe(ref leftRow, x).AsByte() : default;
                Vector128<byte> top = TOperator.UsesTop ? Vector128.LoadUnsafe(ref upper, x).AsByte() : default;
                Vector128<byte> topLeft = TOperator.UsesTopLeft ? Vector128.LoadUnsafe(ref topLeftRow, x).AsByte() : default;
                Vector128<byte> topRight = TOperator.UsesTopRight ? Vector128.LoadUnsafe(ref topRightRow, x).AsByte() : default;
                Vector128<byte> prediction = TOperator.Predict(left, top, topLeft, topRight);
                (Vector128.LoadUnsafe(ref input, x).AsByte() - prediction).AsUInt32().StoreUnsafe(ref output, x);
            }
        }

        for (; x < length; x++)
        {
            uint left = TOperator.UsesLeft ? Unsafe.Add(ref leftRow, x) : 0;
            Unsafe.Add(ref output, x) = SubPixels(Unsafe.Add(ref input, x), TOperator.Predict(left, ref Unsafe.Add(ref upper, x)));
        }
    }

    /// <summary>
    /// Computes clamp(c0 + c1 - c2) in each byte lane, with the clamp to [0, 255].
    /// </summary>
    /// <remarks>
    /// The bytes widen to 16-bit lanes, so the sum and the difference need no saturation. The narrow with unsigned saturation gives the clamp. Pack keeps the
    /// lane order of the 128-bit vector.
    /// </remarks>
    /// <param name="c0">The first values.</param>
    /// <param name="c1">The second values.</param>
    /// <param name="c2">The values to subtract.</param>
    /// <returns>The clamped results.</returns>
    [MethodImpl(InliningOptions.AlwaysInline)]
    private static Vector128<byte> ClampedAddSubtractFull(Vector128<byte> c0, Vector128<byte> c1, Vector128<byte> c2)
    {
        (Vector128<ushort> c0Low, Vector128<ushort> c0High) = Vector128.Widen(c0);
        (Vector128<ushort> c1Low, Vector128<ushort> c1High) = Vector128.Widen(c1);
        (Vector128<ushort> c2Low, Vector128<ushort> c2High) = Vector128.Widen(c2);
        Vector128<short> low = (c0Low + c1Low - c2Low).AsInt16();
        Vector128<short> high = (c0High + c1High - c2High).AsInt16();
        return Vector128_.PackUnsignedSaturate(low, high);
    }

    /// <summary>
    /// Computes clamp(c0 + c1 - c2) in each byte lane, with the clamp to [0, 255].
    /// </summary>
    /// <remarks>
    /// The bytes widen to 16-bit lanes, so the sum and the difference need no saturation. The clamp in the 16-bit lanes and the narrow keep the lane order.
    /// </remarks>
    /// <param name="c0">The first values.</param>
    /// <param name="c1">The second values.</param>
    /// <param name="c2">The values to subtract.</param>
    /// <returns>The clamped results.</returns>
    [MethodImpl(InliningOptions.AlwaysInline)]
    private static Vector256<byte> ClampedAddSubtractFull(Vector256<byte> c0, Vector256<byte> c1, Vector256<byte> c2)
    {
        (Vector256<ushort> c0Low, Vector256<ushort> c0High) = Vector256.Widen(c0);
        (Vector256<ushort> c1Low, Vector256<ushort> c1High) = Vector256.Widen(c1);
        (Vector256<ushort> c2Low, Vector256<ushort> c2High) = Vector256.Widen(c2);
        Vector256<short> max = Vector256.Create((short)byte.MaxValue);
        Vector256<short> low = Vector256.Clamp((c0Low + c1Low - c2Low).AsInt16(), Vector256<short>.Zero, max);
        Vector256<short> high = Vector256.Clamp((c0High + c1High - c2High).AsInt16(), Vector256<short>.Zero, max);
        return Vector256.Narrow(low.AsUInt16(), high.AsUInt16());
    }

    /// <summary>
    /// Computes clamp(c0 + c1 - c2) in each byte lane, with the clamp to [0, 255].
    /// </summary>
    /// <remarks>
    /// The bytes widen to 16-bit lanes, so the sum and the difference need no saturation. The clamp in the 16-bit lanes and the narrow keep the lane order.
    /// </remarks>
    /// <param name="c0">The first values.</param>
    /// <param name="c1">The second values.</param>
    /// <param name="c2">The values to subtract.</param>
    /// <returns>The clamped results.</returns>
    [MethodImpl(InliningOptions.AlwaysInline)]
    private static Vector512<byte> ClampedAddSubtractFull(Vector512<byte> c0, Vector512<byte> c1, Vector512<byte> c2)
    {
        (Vector512<ushort> c0Low, Vector512<ushort> c0High) = Vector512.Widen(c0);
        (Vector512<ushort> c1Low, Vector512<ushort> c1High) = Vector512.Widen(c1);
        (Vector512<ushort> c2Low, Vector512<ushort> c2High) = Vector512.Widen(c2);
        Vector512<short> max = Vector512.Create((short)byte.MaxValue);
        Vector512<short> low = Vector512.Clamp((c0Low + c1Low - c2Low).AsInt16(), Vector512<short>.Zero, max);
        Vector512<short> high = Vector512.Clamp((c0High + c1High - c2High).AsInt16(), Vector512<short>.Zero, max);
        return Vector512.Narrow(low.AsUInt16(), high.AsUInt16());
    }

    /// <summary>
    /// Computes clamp(a + (a - c2) / 2) in each byte lane, with the clamp to [0, 255]. The value a is the average of c0 and c1, rounded down, and the division
    /// rounds toward zero.
    /// </summary>
    /// <remarks>
    /// In 16-bit lanes, the arithmetic shift rounds down. The compare mask is -1 when the difference is negative, so the subtraction of the mask adds 1 to a
    /// negative difference first. Thus the shift rounds toward zero, as the C division of the specification does.
    /// </remarks>
    /// <param name="c0">The first values of the average.</param>
    /// <param name="c1">The second values of the average.</param>
    /// <param name="c2">The values to move away from.</param>
    /// <returns>The clamped results.</returns>
    [MethodImpl(InliningOptions.AlwaysInline)]
    private static Vector128<byte> ClampedAddSubtractHalf(Vector128<byte> c0, Vector128<byte> c1, Vector128<byte> c2)
    {
        (Vector128<ushort> aLow, Vector128<ushort> aHigh) = Vector128.Widen(Vector128_.AverageRoundDown(c0, c1));
        (Vector128<ushort> c2Low, Vector128<ushort> c2High) = Vector128.Widen(c2);
        Vector128<short> low = HalfStep(aLow.AsInt16(), c2Low.AsInt16());
        Vector128<short> high = HalfStep(aHigh.AsInt16(), c2High.AsInt16());
        return Vector128_.PackUnsignedSaturate(low, high);

        static Vector128<short> HalfStep(Vector128<short> a, Vector128<short> c)
            => a + Vector128.ShiftRightArithmetic(a - c - Vector128.GreaterThan(c, a), 1);
    }

    /// <summary>
    /// Computes clamp(a + (a - c2) / 2) in each byte lane, with the clamp to [0, 255]. The value a is the average of c0 and c1, rounded down, and the division
    /// rounds toward zero.
    /// </summary>
    /// <remarks>
    /// In 16-bit lanes, the arithmetic shift rounds down. The compare mask is -1 when the difference is negative, so the subtraction of the mask adds 1 to a
    /// negative difference first. Thus the shift rounds toward zero, as the C division of the specification does.
    /// </remarks>
    /// <param name="c0">The first values of the average.</param>
    /// <param name="c1">The second values of the average.</param>
    /// <param name="c2">The values to move away from.</param>
    /// <returns>The clamped results.</returns>
    [MethodImpl(InliningOptions.AlwaysInline)]
    private static Vector256<byte> ClampedAddSubtractHalf(Vector256<byte> c0, Vector256<byte> c1, Vector256<byte> c2)
    {
        (Vector256<ushort> aLow, Vector256<ushort> aHigh) = Vector256.Widen(Vector256_.AverageRoundDown(c0, c1));
        (Vector256<ushort> c2Low, Vector256<ushort> c2High) = Vector256.Widen(c2);
        Vector256<short> max = Vector256.Create((short)byte.MaxValue);
        Vector256<short> low = Vector256.Clamp(HalfStep(aLow.AsInt16(), c2Low.AsInt16()), Vector256<short>.Zero, max);
        Vector256<short> high = Vector256.Clamp(HalfStep(aHigh.AsInt16(), c2High.AsInt16()), Vector256<short>.Zero, max);
        return Vector256.Narrow(low.AsUInt16(), high.AsUInt16());

        static Vector256<short> HalfStep(Vector256<short> a, Vector256<short> c)
            => a + Vector256.ShiftRightArithmetic(a - c - Vector256.GreaterThan(c, a), 1);
    }

    /// <summary>
    /// Computes clamp(a + (a - c2) / 2) in each byte lane, with the clamp to [0, 255]. The value a is the average of c0 and c1, rounded down, and the division
    /// rounds toward zero.
    /// </summary>
    /// <remarks>
    /// In 16-bit lanes, the arithmetic shift rounds down. The compare mask is -1 when the difference is negative, so the subtraction of the mask adds 1 to a
    /// negative difference first. Thus the shift rounds toward zero, as the C division of the specification does.
    /// </remarks>
    /// <param name="c0">The first values of the average.</param>
    /// <param name="c1">The second values of the average.</param>
    /// <param name="c2">The values to move away from.</param>
    /// <returns>The clamped results.</returns>
    [MethodImpl(InliningOptions.AlwaysInline)]
    private static Vector512<byte> ClampedAddSubtractHalf(Vector512<byte> c0, Vector512<byte> c1, Vector512<byte> c2)
    {
        (Vector512<ushort> aLow, Vector512<ushort> aHigh) = Vector512.Widen(Vector512_.AverageRoundDown(c0, c1));
        (Vector512<ushort> c2Low, Vector512<ushort> c2High) = Vector512.Widen(c2);
        Vector512<short> max = Vector512.Create((short)byte.MaxValue);
        Vector512<short> low = Vector512.Clamp(HalfStep(aLow.AsInt16(), c2Low.AsInt16()), Vector512<short>.Zero, max);
        Vector512<short> high = Vector512.Clamp(HalfStep(aHigh.AsInt16(), c2High.AsInt16()), Vector512<short>.Zero, max);
        return Vector512.Narrow(low.AsUInt16(), high.AsUInt16());

        static Vector512<short> HalfStep(Vector512<short> a, Vector512<short> c)
            => a + Vector512.ShiftRightArithmetic(a - c - Vector512.GreaterThan(c, a), 1);
    }

    /// <summary>
    /// Selects the top or the left pixel in each 32-bit lane. The result is the left pixel when the channel distances from the top-left pixel to the left
    /// pixel sum to more than the distances to the top pixel. Otherwise it is the top pixel.
    /// </summary>
    /// <remarks>
    /// Each absolute difference is the OR of the two saturated subtractions. The sum of the four bytes of a lane uses two steps of masked adds in the 32-bit
    /// lane: the first gives two 16-bit partial sums, and the second adds them. Each sum is at most 1020, so the steps have no carry between the sums.
    /// </remarks>
    /// <param name="top">The top pixels.</param>
    /// <param name="left">The left pixels.</param>
    /// <param name="topLeft">The top-left pixels.</param>
    /// <returns>The selected pixels.</returns>
    [MethodImpl(InliningOptions.AlwaysInline)]
    private static Vector128<byte> Select(Vector128<byte> top, Vector128<byte> left, Vector128<byte> topLeft)
    {
        Vector128<uint> leftDistance = SumBytes(Vector128.SubtractSaturate(left, topLeft) | Vector128.SubtractSaturate(topLeft, left));
        Vector128<uint> topDistance = SumBytes(Vector128.SubtractSaturate(top, topLeft) | Vector128.SubtractSaturate(topLeft, top));
        return Vector128.ConditionalSelect(Vector128.GreaterThan(leftDistance, topDistance).AsByte(), left, top);

        static Vector128<uint> SumBytes(Vector128<byte> value)
        {
            Vector128<uint> pairs = Vector128.Create(0x00ff00ffu);
            Vector128<uint> sums = (value.AsUInt32() & pairs) + (Vector128.ShiftRightLogical(value.AsUInt32(), 8) & pairs);
            return (sums & Vector128.Create(0xffffu)) + Vector128.ShiftRightLogical(sums, 16);
        }
    }

    /// <summary>
    /// Selects the top or the left pixel in each 32-bit lane. The result is the left pixel when the channel distances from the top-left pixel to the left
    /// pixel sum to more than the distances to the top pixel. Otherwise it is the top pixel.
    /// </summary>
    /// <remarks>
    /// Each absolute difference is the OR of the two saturated subtractions. The sum of the four bytes of a lane uses two steps of masked adds in the 32-bit
    /// lane: the first gives two 16-bit partial sums, and the second adds them. Each sum is at most 1020, so the steps have no carry between the sums.
    /// </remarks>
    /// <param name="top">The top pixels.</param>
    /// <param name="left">The left pixels.</param>
    /// <param name="topLeft">The top-left pixels.</param>
    /// <returns>The selected pixels.</returns>
    [MethodImpl(InliningOptions.AlwaysInline)]
    private static Vector256<byte> Select(Vector256<byte> top, Vector256<byte> left, Vector256<byte> topLeft)
    {
        Vector256<uint> leftDistance = SumBytes(Vector256.SubtractSaturate(left, topLeft) | Vector256.SubtractSaturate(topLeft, left));
        Vector256<uint> topDistance = SumBytes(Vector256.SubtractSaturate(top, topLeft) | Vector256.SubtractSaturate(topLeft, top));
        return Vector256.ConditionalSelect(Vector256.GreaterThan(leftDistance, topDistance).AsByte(), left, top);

        static Vector256<uint> SumBytes(Vector256<byte> value)
        {
            Vector256<uint> pairs = Vector256.Create(0x00ff00ffu);
            Vector256<uint> sums = (value.AsUInt32() & pairs) + (Vector256.ShiftRightLogical(value.AsUInt32(), 8) & pairs);
            return (sums & Vector256.Create(0xffffu)) + Vector256.ShiftRightLogical(sums, 16);
        }
    }

    /// <summary>
    /// Selects the top or the left pixel in each 32-bit lane. The result is the left pixel when the channel distances from the top-left pixel to the left
    /// pixel sum to more than the distances to the top pixel. Otherwise it is the top pixel.
    /// </summary>
    /// <remarks>
    /// Each absolute difference is the OR of the two saturated subtractions. The sum of the four bytes of a lane uses two steps of masked adds in the 32-bit
    /// lane: the first gives two 16-bit partial sums, and the second adds them. Each sum is at most 1020, so the steps have no carry between the sums.
    /// </remarks>
    /// <param name="top">The top pixels.</param>
    /// <param name="left">The left pixels.</param>
    /// <param name="topLeft">The top-left pixels.</param>
    /// <returns>The selected pixels.</returns>
    [MethodImpl(InliningOptions.AlwaysInline)]
    private static Vector512<byte> Select(Vector512<byte> top, Vector512<byte> left, Vector512<byte> topLeft)
    {
        Vector512<uint> leftDistance = SumBytes(Vector512.SubtractSaturate(left, topLeft) | Vector512.SubtractSaturate(topLeft, left));
        Vector512<uint> topDistance = SumBytes(Vector512.SubtractSaturate(top, topLeft) | Vector512.SubtractSaturate(topLeft, top));
        return Vector512.ConditionalSelect(Vector512.GreaterThan(leftDistance, topDistance).AsByte(), left, top);

        static Vector512<uint> SumBytes(Vector512<byte> value)
        {
            Vector512<uint> pairs = Vector512.Create(0x00ff00ffu);
            Vector512<uint> sums = (value.AsUInt32() & pairs) + (Vector512.ShiftRightLogical(value.AsUInt32(), 8) & pairs);
            return (sums & Vector512.Create(0xffffu)) + Vector512.ShiftRightLogical(sums, 16);
        }
    }

    /// <summary>
    /// Mode 0: opaque black, 0xff000000.
    /// </summary>
    private readonly struct Predictor0Operator : IPredictorOperator
    {
        /// <inheritdoc/>
        public static bool UsesLeft => false;

        /// <inheritdoc/>
        public static bool UsesTop => false;

        /// <inheritdoc/>
        public static bool UsesTopLeft => false;

        /// <inheritdoc/>
        public static bool UsesTopRight => false;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static uint Predict(uint left, ref uint top) => WebpConstants.ArgbBlack;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> Predict(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => Vector128.Create(WebpConstants.ArgbBlack).AsByte();

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> PredictPixel(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => Predict(left, top, topLeft, topRight);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector256<byte> Predict(Vector256<byte> left, Vector256<byte> top, Vector256<byte> topLeft, Vector256<byte> topRight)
            => Vector256.Create(WebpConstants.ArgbBlack).AsByte();

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector512<byte> Predict(Vector512<byte> left, Vector512<byte> top, Vector512<byte> topLeft, Vector512<byte> topRight)
            => Vector512.Create(WebpConstants.ArgbBlack).AsByte();
    }

    /// <summary>
    /// Mode 1: the left pixel, L.
    /// </summary>
    private readonly struct Predictor1Operator : IPredictorOperator
    {
        /// <inheritdoc/>
        public static bool UsesLeft => true;

        /// <inheritdoc/>
        public static bool UsesTop => false;

        /// <inheritdoc/>
        public static bool UsesTopLeft => false;

        /// <inheritdoc/>
        public static bool UsesTopRight => false;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static uint Predict(uint left, ref uint top) => left;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> Predict(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight) => left;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> PredictPixel(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => Predict(left, top, topLeft, topRight);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector256<byte> Predict(Vector256<byte> left, Vector256<byte> top, Vector256<byte> topLeft, Vector256<byte> topRight) => left;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector512<byte> Predict(Vector512<byte> left, Vector512<byte> top, Vector512<byte> topLeft, Vector512<byte> topRight) => left;
    }

    /// <summary>
    /// Mode 2: the top pixel, T.
    /// </summary>
    private readonly struct Predictor2Operator : IPredictorOperator
    {
        /// <inheritdoc/>
        public static bool UsesLeft => false;

        /// <inheritdoc/>
        public static bool UsesTop => true;

        /// <inheritdoc/>
        public static bool UsesTopLeft => false;

        /// <inheritdoc/>
        public static bool UsesTopRight => false;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static uint Predict(uint left, ref uint top) => top;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> Predict(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight) => top;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> PredictPixel(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => Predict(left, top, topLeft, topRight);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector256<byte> Predict(Vector256<byte> left, Vector256<byte> top, Vector256<byte> topLeft, Vector256<byte> topRight) => top;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector512<byte> Predict(Vector512<byte> left, Vector512<byte> top, Vector512<byte> topLeft, Vector512<byte> topRight) => top;
    }

    /// <summary>
    /// Mode 3: the top-right pixel, TR.
    /// </summary>
    private readonly struct Predictor3Operator : IPredictorOperator
    {
        /// <inheritdoc/>
        public static bool UsesLeft => false;

        /// <inheritdoc/>
        public static bool UsesTop => false;

        /// <inheritdoc/>
        public static bool UsesTopLeft => false;

        /// <inheritdoc/>
        public static bool UsesTopRight => true;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static uint Predict(uint left, ref uint top) => Unsafe.Add(ref top, (nuint)1);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> Predict(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight) => topRight;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> PredictPixel(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => Predict(left, top, topLeft, topRight);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector256<byte> Predict(Vector256<byte> left, Vector256<byte> top, Vector256<byte> topLeft, Vector256<byte> topRight) => topRight;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector512<byte> Predict(Vector512<byte> left, Vector512<byte> top, Vector512<byte> topLeft, Vector512<byte> topRight) => topRight;
    }

    /// <summary>
    /// Mode 4: the top-left pixel, TL.
    /// </summary>
    private readonly struct Predictor4Operator : IPredictorOperator
    {
        /// <inheritdoc/>
        public static bool UsesLeft => false;

        /// <inheritdoc/>
        public static bool UsesTop => false;

        /// <inheritdoc/>
        public static bool UsesTopLeft => true;

        /// <inheritdoc/>
        public static bool UsesTopRight => false;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static uint Predict(uint left, ref uint top) => Unsafe.Subtract(ref top, (nuint)1);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> Predict(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight) => topLeft;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> PredictPixel(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => Predict(left, top, topLeft, topRight);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector256<byte> Predict(Vector256<byte> left, Vector256<byte> top, Vector256<byte> topLeft, Vector256<byte> topRight) => topLeft;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector512<byte> Predict(Vector512<byte> left, Vector512<byte> top, Vector512<byte> topLeft, Vector512<byte> topRight) => topLeft;
    }

    /// <summary>
    /// Mode 5: Average2(Average2(L, TR), T).
    /// </summary>
    private readonly struct Predictor5Operator : IPredictorOperator
    {
        /// <inheritdoc/>
        public static bool UsesLeft => true;

        /// <inheritdoc/>
        public static bool UsesTop => true;

        /// <inheritdoc/>
        public static bool UsesTopLeft => false;

        /// <inheritdoc/>
        public static bool UsesTopRight => true;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static uint Predict(uint left, ref uint top) => Average2(Average2(left, Unsafe.Add(ref top, (nuint)1)), top);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> Predict(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => Vector128_.AverageRoundDown(Vector128_.AverageRoundDown(left, topRight), top);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> PredictPixel(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => Predict(left, top, topLeft, topRight);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector256<byte> Predict(Vector256<byte> left, Vector256<byte> top, Vector256<byte> topLeft, Vector256<byte> topRight)
            => Vector256_.AverageRoundDown(Vector256_.AverageRoundDown(left, topRight), top);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector512<byte> Predict(Vector512<byte> left, Vector512<byte> top, Vector512<byte> topLeft, Vector512<byte> topRight)
            => Vector512_.AverageRoundDown(Vector512_.AverageRoundDown(left, topRight), top);
    }

    /// <summary>
    /// Mode 6: Average2(L, TL).
    /// </summary>
    private readonly struct Predictor6Operator : IPredictorOperator
    {
        /// <inheritdoc/>
        public static bool UsesLeft => true;

        /// <inheritdoc/>
        public static bool UsesTop => false;

        /// <inheritdoc/>
        public static bool UsesTopLeft => true;

        /// <inheritdoc/>
        public static bool UsesTopRight => false;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static uint Predict(uint left, ref uint top) => Average2(left, Unsafe.Subtract(ref top, (nuint)1));

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> Predict(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => Vector128_.AverageRoundDown(left, topLeft);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> PredictPixel(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => Predict(left, top, topLeft, topRight);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector256<byte> Predict(Vector256<byte> left, Vector256<byte> top, Vector256<byte> topLeft, Vector256<byte> topRight)
            => Vector256_.AverageRoundDown(left, topLeft);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector512<byte> Predict(Vector512<byte> left, Vector512<byte> top, Vector512<byte> topLeft, Vector512<byte> topRight)
            => Vector512_.AverageRoundDown(left, topLeft);
    }

    /// <summary>
    /// Mode 7: Average2(L, T).
    /// </summary>
    private readonly struct Predictor7Operator : IPredictorOperator
    {
        /// <inheritdoc/>
        public static bool UsesLeft => true;

        /// <inheritdoc/>
        public static bool UsesTop => true;

        /// <inheritdoc/>
        public static bool UsesTopLeft => false;

        /// <inheritdoc/>
        public static bool UsesTopRight => false;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static uint Predict(uint left, ref uint top) => Average2(left, top);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> Predict(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => Vector128_.AverageRoundDown(left, top);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> PredictPixel(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => Predict(left, top, topLeft, topRight);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector256<byte> Predict(Vector256<byte> left, Vector256<byte> top, Vector256<byte> topLeft, Vector256<byte> topRight)
            => Vector256_.AverageRoundDown(left, top);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector512<byte> Predict(Vector512<byte> left, Vector512<byte> top, Vector512<byte> topLeft, Vector512<byte> topRight)
            => Vector512_.AverageRoundDown(left, top);
    }

    /// <summary>
    /// Mode 8: Average2(TL, T).
    /// </summary>
    private readonly struct Predictor8Operator : IPredictorOperator
    {
        /// <inheritdoc/>
        public static bool UsesLeft => false;

        /// <inheritdoc/>
        public static bool UsesTop => true;

        /// <inheritdoc/>
        public static bool UsesTopLeft => true;

        /// <inheritdoc/>
        public static bool UsesTopRight => false;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static uint Predict(uint left, ref uint top) => Average2(Unsafe.Subtract(ref top, (nuint)1), top);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> Predict(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => Vector128_.AverageRoundDown(topLeft, top);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> PredictPixel(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => Predict(left, top, topLeft, topRight);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector256<byte> Predict(Vector256<byte> left, Vector256<byte> top, Vector256<byte> topLeft, Vector256<byte> topRight)
            => Vector256_.AverageRoundDown(topLeft, top);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector512<byte> Predict(Vector512<byte> left, Vector512<byte> top, Vector512<byte> topLeft, Vector512<byte> topRight)
            => Vector512_.AverageRoundDown(topLeft, top);
    }

    /// <summary>
    /// Mode 9: Average2(T, TR).
    /// </summary>
    private readonly struct Predictor9Operator : IPredictorOperator
    {
        /// <inheritdoc/>
        public static bool UsesLeft => false;

        /// <inheritdoc/>
        public static bool UsesTop => true;

        /// <inheritdoc/>
        public static bool UsesTopLeft => false;

        /// <inheritdoc/>
        public static bool UsesTopRight => true;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static uint Predict(uint left, ref uint top) => Average2(top, Unsafe.Add(ref top, (nuint)1));

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> Predict(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => Vector128_.AverageRoundDown(top, topRight);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> PredictPixel(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => Predict(left, top, topLeft, topRight);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector256<byte> Predict(Vector256<byte> left, Vector256<byte> top, Vector256<byte> topLeft, Vector256<byte> topRight)
            => Vector256_.AverageRoundDown(top, topRight);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector512<byte> Predict(Vector512<byte> left, Vector512<byte> top, Vector512<byte> topLeft, Vector512<byte> topRight)
            => Vector512_.AverageRoundDown(top, topRight);
    }

    /// <summary>
    /// Mode 10: Average2(Average2(L, TL), Average2(T, TR)).
    /// </summary>
    private readonly struct Predictor10Operator : IPredictorOperator
    {
        /// <inheritdoc/>
        public static bool UsesLeft => true;

        /// <inheritdoc/>
        public static bool UsesTop => true;

        /// <inheritdoc/>
        public static bool UsesTopLeft => true;

        /// <inheritdoc/>
        public static bool UsesTopRight => true;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static uint Predict(uint left, ref uint top)
            => Average2(Average2(left, Unsafe.Subtract(ref top, (nuint)1)), Average2(top, Unsafe.Add(ref top, (nuint)1)));

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> Predict(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => Vector128_.AverageRoundDown(Vector128_.AverageRoundDown(left, topLeft), Vector128_.AverageRoundDown(top, topRight));

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> PredictPixel(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => Predict(left, top, topLeft, topRight);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector256<byte> Predict(Vector256<byte> left, Vector256<byte> top, Vector256<byte> topLeft, Vector256<byte> topRight)
            => Vector256_.AverageRoundDown(Vector256_.AverageRoundDown(left, topLeft), Vector256_.AverageRoundDown(top, topRight));

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector512<byte> Predict(Vector512<byte> left, Vector512<byte> top, Vector512<byte> topLeft, Vector512<byte> topRight)
            => Vector512_.AverageRoundDown(Vector512_.AverageRoundDown(left, topLeft), Vector512_.AverageRoundDown(top, topRight));
    }

    /// <summary>
    /// Mode 11: Select(T, L, TL). The scalar form uses the one-pixel vector form when vectors are hardware accelerated.
    /// </summary>
    private readonly struct Predictor11Operator : IPredictorOperator
    {
        /// <inheritdoc/>
        public static bool UsesLeft => true;

        /// <inheritdoc/>
        public static bool UsesTop => true;

        /// <inheritdoc/>
        public static bool UsesTopLeft => true;

        /// <inheritdoc/>
        public static bool UsesTopRight => false;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static uint Predict(uint left, ref uint top)
        {
            uint topLeft = Unsafe.Subtract(ref top, (nuint)1);
            if (Vector128.IsHardwareAccelerated)
            {
                return Select(Vector128.CreateScalar(top).AsByte(), Vector128.CreateScalar(left).AsByte(), Vector128.CreateScalar(topLeft).AsByte())
                    .AsUInt32().ToScalar();
            }

            return Select(top, left, topLeft);
        }

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> Predict(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => Select(top, left, topLeft);

        /// <inheritdoc/>
        /// <remarks>
        /// Bytes 4 to 7 are zero in each input, so the sum of absolute differences of bytes 0 to 7 is the distance of the pixel. That is one PSADBW on x64,
        /// instead of the two subtractions, the OR and the masked adds of <see cref="Select(Vector128{byte}, Vector128{byte}, Vector128{byte})"/>. Only
        /// the left distance depends on the left pixel, so the chain is the SAD, the compare, the select and the add. The sums are at most 1020, so a signed
        /// compare gives the same order. Lanes 1 to 3 of top and left are zero, so the select gives zero there with any mask.
        /// </remarks>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> PredictPixel(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
        {
            Vector128<int> leftDistance = Vector128_.SumAbsoluteDifferencesLow(left, topLeft).AsInt32();
            Vector128<int> topDistance = Vector128_.SumAbsoluteDifferencesLow(top, topLeft).AsInt32();
            return Vector128.ConditionalSelect(Vector128.GreaterThan(leftDistance, topDistance).AsByte(), left, top);
        }

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector256<byte> Predict(Vector256<byte> left, Vector256<byte> top, Vector256<byte> topLeft, Vector256<byte> topRight)
            => Select(top, left, topLeft);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector512<byte> Predict(Vector512<byte> left, Vector512<byte> top, Vector512<byte> topLeft, Vector512<byte> topRight)
            => Select(top, left, topLeft);
    }

    /// <summary>
    /// Mode 12: ClampAddSubtractFull(L, T, TL). The scalar form uses the one-pixel vector form when vectors are hardware accelerated.
    /// </summary>
    private readonly struct Predictor12Operator : IPredictorOperator
    {
        /// <inheritdoc/>
        public static bool UsesLeft => true;

        /// <inheritdoc/>
        public static bool UsesTop => true;

        /// <inheritdoc/>
        public static bool UsesTopLeft => true;

        /// <inheritdoc/>
        public static bool UsesTopRight => false;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static uint Predict(uint left, ref uint top)
        {
            uint topLeft = Unsafe.Subtract(ref top, (nuint)1);
            if (Vector128.IsHardwareAccelerated)
            {
                Vector128<byte> leftPixel = Vector128.CreateScalar(left).AsByte();
                Vector128<byte> topPixel = Vector128.CreateScalar(top).AsByte();
                return ClampedAddSubtractFull(leftPixel, topPixel, Vector128.CreateScalar(topLeft).AsByte()).AsUInt32().ToScalar();
            }

            return ClampedAddSubtractFull(left, top, topLeft);
        }

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> Predict(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => ClampedAddSubtractFull(left, top, topLeft);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> PredictPixel(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => Predict(left, top, topLeft, topRight);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector256<byte> Predict(Vector256<byte> left, Vector256<byte> top, Vector256<byte> topLeft, Vector256<byte> topRight)
            => ClampedAddSubtractFull(left, top, topLeft);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector512<byte> Predict(Vector512<byte> left, Vector512<byte> top, Vector512<byte> topLeft, Vector512<byte> topRight)
            => ClampedAddSubtractFull(left, top, topLeft);
    }

    /// <summary>
    /// Mode 13: ClampAddSubtractHalf(Average2(L, T), TL). The scalar form uses the one-pixel vector form when vectors are hardware accelerated.
    /// </summary>
    private readonly struct Predictor13Operator : IPredictorOperator
    {
        /// <inheritdoc/>
        public static bool UsesLeft => true;

        /// <inheritdoc/>
        public static bool UsesTop => true;

        /// <inheritdoc/>
        public static bool UsesTopLeft => true;

        /// <inheritdoc/>
        public static bool UsesTopRight => false;

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static uint Predict(uint left, ref uint top)
        {
            uint topLeft = Unsafe.Subtract(ref top, (nuint)1);
            if (Vector128.IsHardwareAccelerated)
            {
                Vector128<byte> leftPixel = Vector128.CreateScalar(left).AsByte();
                Vector128<byte> topPixel = Vector128.CreateScalar(top).AsByte();
                return ClampedAddSubtractHalf(leftPixel, topPixel, Vector128.CreateScalar(topLeft).AsByte()).AsUInt32().ToScalar();
            }

            return ClampedAddSubtractHalf(left, top, topLeft);
        }

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> Predict(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => ClampedAddSubtractHalf(left, top, topLeft);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector128<byte> PredictPixel(Vector128<byte> left, Vector128<byte> top, Vector128<byte> topLeft, Vector128<byte> topRight)
            => Predict(left, top, topLeft, topRight);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector256<byte> Predict(Vector256<byte> left, Vector256<byte> top, Vector256<byte> topLeft, Vector256<byte> topRight)
            => ClampedAddSubtractHalf(left, top, topLeft);

        /// <inheritdoc/>
        [MethodImpl(InliningOptions.AlwaysInline)]
        public static Vector512<byte> Predict(Vector512<byte> left, Vector512<byte> top, Vector512<byte> topLeft, Vector512<byte> topRight)
            => ClampedAddSubtractHalf(left, top, topLeft);
    }
}
