// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics.Tensors;
using SixLabors.ImageSharp.Formats.Jxl.Components.ColorConverters;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Modular;

/// <summary>
/// Converts XYB float planes to the quantized modular channels of a lossy XYB modular frame, and converts those channels back to the
/// samples that the decoder reconstructs.
/// </summary>
/// <remarks>
/// <para>
/// A lossy XYB modular frame stores Y, X and B minus Y as integer channels. The LF-global section stores one F16 step for each
/// component, as 128 times the step. The patch reference frame of a VarDCT image and the LF frame of a progressive VarDCT image use this
/// form.
/// </para>
/// <para>
/// The scale of X is 65536 / (1 + 23d), and the scale of Y and B is 4096 / (1 + 14d). d is the distance of a frame without squeeze, or
/// zero for a frame with squeeze: the squeeze frame quantizes its channels after the transform. libjxl truncates the mantissa when it
/// writes the F16 value, so the decoder step is not the reciprocal of the encoder scale. libjxl reads the F16 values back before it
/// quantizes, so the quantization also uses the decoder steps.
/// </para>
/// </remarks>
internal static class JxlModularXyb
{
    /// <summary>
    /// Quantizes XYB float planes to Y, X and B minus Y modular channels, and gets the F16 factors and the decoder steps.
    /// </summary>
    /// <param name="x">The X samples. The region size is the channel size.</param>
    /// <param name="y">The Y samples, with the same size.</param>
    /// <param name="b">The B samples, with the same size.</param>
    /// <param name="distance">The distance that scales the steps, or zero for the unscaled steps.</param>
    /// <param name="bitsPerSample">The image bit depth. Above 22 bits, X and Y use double-precision products, as in libjxl.</param>
    /// <param name="channels">The Y, X and B minus Y channels with the region size. This method writes every sample.</param>
    /// <param name="lfFactors">The three F16 values of the LF-global section, in X, Y, B order.</param>
    /// <param name="steps">The three decoder steps, in X, Y, B order.</param>
    /// <remarks>
    /// X and Y round half away from zero. B adds a positive half in double precision, then loses the quantized Y.
    /// </remarks>
    public static void Quantize(
        Buffer2DRegion<float> x,
        Buffer2DRegion<float> y,
        Buffer2DRegion<float> b,
        float distance,
        int bitsPerSample,
        ReadOnlySpan<JxlModularChannel> channels,
        Span<ushort> lfFactors,
        Span<float> steps)
    {
        InlineArray3<float> scales = default;
        for (int c = 0; c < 3; c++)
        {
            float scale = c == 0 ? 65536F * (1F / (1F + (23F * distance))) : 4096F * (1F / (1F + (14F * distance)));

            // Clearing the 13 low mantissa bits keeps the bits that the libjxl F16 writer keeps. For every distance from 0 to 25, the
            // cleared value is a normal F16 number, so the F16 conversion is exact.
            float stored = BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits((1F / scale) * 128F) & 0xFFFFE000U);
            lfFactors[c] = HalfTypeHelper.Pack(stored);
            steps[c] = HalfTypeHelper.Unpack(lfFactors[c]) * (1F / 128F);
            scales[c] = 1F / steps[c];
        }

        // The modular channels are in Y, X, B order. libjxl selects the double-precision X and Y products by the image bit depth.
        bool accurate = bitsPerSample > 22;
        JxlSampleConverter.ScaledIntegerEncodingOperator encodeX = new(scales[0], true);
        JxlSampleConverter.ScaledIntegerEncodingOperator encodeY = new(scales[1], true);
        JxlSampleConverter.AccurateScaledIntegerEncodingOperator accurateX = new(scales[0], true);
        JxlSampleConverter.AccurateScaledIntegerEncodingOperator accurateY = new(scales[1], true);
        JxlSampleConverter.AccurateScaledIntegerEncodingOperator encodeB = new(scales[2], false);
        for (int row = 0; row < x.Height; row++)
        {
            Span<int> rowY = channels[0].GetRow<int>(row);
            Span<int> rowX = channels[1].GetRow<int>(row);
            Span<int> rowB = channels[2].GetRow<int>(row);
            if (accurate)
            {
                JxlSampleConverter.Encode<float, int, JxlSampleConverter.AccurateScaledIntegerEncodingOperator,
                    JxlSampleConverter.AccurateScaledIntegerEncodingOperator>(x.DangerousGetRowSpan(row), rowX, in accurateX);

                JxlSampleConverter.Encode<float, int, JxlSampleConverter.AccurateScaledIntegerEncodingOperator,
                    JxlSampleConverter.AccurateScaledIntegerEncodingOperator>(y.DangerousGetRowSpan(row), rowY, in accurateY);
            }
            else
            {
                JxlSampleConverter.Encode<float, int, JxlSampleConverter.ScaledIntegerEncodingOperator,
                    JxlSampleConverter.ScaledIntegerEncodingOperator>(x.DangerousGetRowSpan(row), rowX, in encodeX);

                JxlSampleConverter.Encode<float, int, JxlSampleConverter.ScaledIntegerEncodingOperator,
                    JxlSampleConverter.ScaledIntegerEncodingOperator>(y.DangerousGetRowSpan(row), rowY, in encodeY);
            }

            JxlSampleConverter.Encode<float, int, JxlSampleConverter.AccurateScaledIntegerEncodingOperator,
                JxlSampleConverter.AccurateScaledIntegerEncodingOperator>(b.DangerousGetRowSpan(row), rowB, in encodeB);

            TensorPrimitives.Subtract<int>(rowB, rowY, rowB);
        }
    }

    /// <summary>
    /// Converts Y, X and B minus Y modular channels to the XYB samples that the decoder reconstructs.
    /// </summary>
    /// <param name="channels">The Y, X and B minus Y channels.</param>
    /// <param name="steps">The three decoder steps, in X, Y, B order.</param>
    /// <param name="x">The X destination. The region size is the channel size.</param>
    /// <param name="y">The Y destination, with the same size.</param>
    /// <param name="b">The B destination, with the same size.</param>
    /// <remarks>
    /// The decoder adds Y to B minus Y as integers, then converts and scales the sum. The samples of a lossy XYB frame have at most 12
    /// bits plus 2 bits of squeeze range, so each integer and each sum converts to float exactly. Thus the float sum of the converted
    /// values is the converted integer sum, and the single-precision product equals the double-precision product of the decoder.
    /// </remarks>
    public static void Dequantize(
        ReadOnlySpan<JxlModularChannel> channels,
        ReadOnlySpan<float> steps,
        Buffer2DRegion<float> x,
        Buffer2DRegion<float> y,
        Buffer2DRegion<float> b)
    {
        for (int row = 0; row < x.Height; row++)
        {
            Span<float> sampleX = x.DangerousGetRowSpan(row);
            Span<float> sampleY = y.DangerousGetRowSpan(row);
            Span<float> sampleB = b.DangerousGetRowSpan(row);
            TensorPrimitives.ConvertChecked<int, float>(channels[1].GetRow<int>(row), sampleX);
            TensorPrimitives.Multiply(sampleX, steps[0], sampleX);

            // Y stays unscaled until B has added it.
            TensorPrimitives.ConvertChecked<int, float>(channels[0].GetRow<int>(row), sampleY);
            TensorPrimitives.ConvertChecked<int, float>(channels[2].GetRow<int>(row), sampleB);
            TensorPrimitives.Add(sampleB, sampleY, sampleB);
            TensorPrimitives.Multiply(sampleB, steps[2], sampleB);
            TensorPrimitives.Multiply(sampleY, steps[1], sampleY);
        }
    }
}
