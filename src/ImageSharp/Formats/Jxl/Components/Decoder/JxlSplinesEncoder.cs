// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Decoder;

/// <summary>
/// Quantizes caller-supplied splines and produces the spline entropy values of a frame.
/// </summary>
/// <remarks>
/// libjxl has no spline detection: its search returns no spline, and only custom splines from the compression parameters
/// are encoded. This type ports the libjxl spline quantization and token order. The syntax follows ISO/IEC 18181-1,
/// Section C.4.6. <see cref="JxlSplines"/> reads the values that this type produces.
/// </remarks>
internal static class JxlSplinesEncoder
{
    /// <summary>
    /// The number of entropy contexts of the spline stream.
    /// </summary>
    public const int ContextCount = 6;

    /// <summary>
    /// The number of quantized coefficients of one spline: 32 each for X, Y, B and sigma, in that order.
    /// </summary>
    public const int CoefficientsPerSpline = 4 * CoefficientsPerChannel;

    /// <summary>
    /// The number of DCT coefficients of one channel.
    /// </summary>
    private const int CoefficientsPerChannel = 32;

    /// <summary>
    /// The context of the quantization adjustment. The values equal the private contexts of <see cref="JxlSplines"/>.
    /// </summary>
    private const int QuantizationContext = 0;

    /// <summary>
    /// The context of the starting positions.
    /// </summary>
    private const int StartingPositionContext = 1;

    /// <summary>
    /// The context of the spline count minus one.
    /// </summary>
    private const int SplineCountContext = 2;

    /// <summary>
    /// The context of the number of control points after the start.
    /// </summary>
    private const int ControlPointCountContext = 3;

    /// <summary>
    /// The context of the control point double deltas.
    /// </summary>
    private const int ControlPointContext = 4;

    /// <summary>
    /// The context of the quantized coefficients.
    /// </summary>
    private const int CoefficientContext = 5;

    /// <summary>
    /// The float value of the square root of two that libjxl uses for the first coefficient.
    /// </summary>
    private const float Sqrt2 = 1.41421356237F;

    /// <summary>
    /// The float value of the square root of one half that libjxl uses for the first coefficient.
    /// </summary>
    private const float Sqrt05 = .70710678118F;

    /// <summary>
    /// The largest float that converts to a 32-bit integer without overflow.
    /// </summary>
    private const float MaximumQuantized = int.MaxValue - 127;

    /// <summary>
    /// Gets the quantization weights of X, Y, B and sigma.
    /// </summary>
    private static ReadOnlySpan<float> ChannelWeights => [.0042F, .075F, .07F, .3333F];

    /// <summary>
    /// Gets a value indicating whether libjxl draws and subtracts the splines from the frame before encoding.
    /// </summary>
    /// <param name="modular">Whether the frame uses modular encoding.</param>
    /// <param name="effort">The encoder effort from 1 through 10.</param>
    /// <returns><see langword="true"/> for VarDCT frames at effort 7 and higher.</returns>
    /// <remarks>
    /// Both frame encodings write custom splines. Only VarDCT at effort 7 and higher subtracts them, and only without streaming.
    /// </remarks>
    public static bool SubtractsSplines(bool modular, int effort) => !modular && effort >= 7;

    /// <summary>
    /// Quantizes one spline.
    /// </summary>
    /// <param name="controlPoints">The control points. The first point is the starting point; at least one point is required.</param>
    /// <param name="coefficients">The 128 DCT coefficients: X, Y, B and sigma, 32 each.</param>
    /// <param name="quantizationAdjustment">The quantization adjustment shared by all splines of the frame.</param>
    /// <param name="yToX">The base Y-to-X color correlation.</param>
    /// <param name="yToB">The base Y-to-B color correlation.</param>
    /// <param name="doubleDeltas">The destination of the rounded control point double deltas, two values for each point after the start.</param>
    /// <param name="quantized">The destination of the 128 quantized coefficients.</param>
    /// <remarks>
    /// Control points are rounded to integers. X and B are quantized after removing the correlated part of the restored Y,
    /// so Y is quantized first. The first coefficient of each channel is scaled by the square root of two. Rounding is half
    /// away from zero. This runs once for each spline on 128 values, so it uses scalar code.
    /// </remarks>
    public static void Quantize(
        ReadOnlySpan<Vector2> controlPoints,
        ReadOnlySpan<float> coefficients,
        int quantizationAdjustment,
        float yToX,
        float yToB,
        Span<int> doubleDeltas,
        Span<int> quantized)
    {
        int previousX = (int)MathF.Round(controlPoints[0].X, MidpointRounding.AwayFromZero);
        int previousY = (int)MathF.Round(controlPoints[0].Y, MidpointRounding.AwayFromZero);
        int previousDeltaX = 0;
        int previousDeltaY = 0;
        for (int i = 1; i < controlPoints.Length; i++)
        {
            int x = (int)MathF.Round(controlPoints[i].X, MidpointRounding.AwayFromZero);
            int y = (int)MathF.Round(controlPoints[i].Y, MidpointRounding.AwayFromZero);
            int deltaX = x - previousX;
            int deltaY = y - previousY;
            doubleDeltas[2 * (i - 1)] = deltaX - previousDeltaX;
            doubleDeltas[(2 * (i - 1)) + 1] = deltaY - previousDeltaY;
            previousDeltaX = deltaX;
            previousDeltaY = deltaY;
            previousX = x;
            previousY = y;
        }

        // A positive adjustment multiplies the scale by 1 + adjustment / 8. A negative one divides it by 1 - adjustment / 8.
        float scale = quantizationAdjustment >= 0 ? 1F + (.125F * quantizationAdjustment) : 1F / (1F - (.125F * quantizationAdjustment));
        float inverseScale = quantizationAdjustment >= 0 ? 1F / (1F + (.125F * quantizationAdjustment)) : 1F - (.125F * quantizationAdjustment);
        for (int step = 0; step < 3; step++)
        {
            // Quantize Y, then X and B. Only X and B remove the correlated part of the restored Y.
            // libjxl subtracts 0 * 0 from Y, which leaves Y unchanged. The Y destination is not written yet, so it is not read.
            int c = step == 0 ? 1 : step == 1 ? 0 : 2;
            float factor = c == 0 ? yToX : yToB;
            for (int i = 0; i < CoefficientsPerChannel; i++)
            {
                float dctFactor = i == 0 ? Sqrt2 : 1F;
                float inverseDctFactor = i == 0 ? Sqrt05 : 1F;
                float decorrelated = coefficients[(c * CoefficientsPerChannel) + i];
                if (c != 1)
                {
                    float restoredY = quantized[CoefficientsPerChannel + i] * inverseDctFactor * ChannelWeights[1] * inverseScale;
                    decorrelated -= factor * restoredY;
                }

                quantized[(c * CoefficientsPerChannel) + i] = ToInteger(decorrelated * dctFactor * scale / ChannelWeights[c]);
            }
        }

        for (int i = 0; i < CoefficientsPerChannel; i++)
        {
            float dctFactor = i == 0 ? Sqrt2 : 1F;
            quantized[(3 * CoefficientsPerChannel) + i] = ToInteger(coefficients[(3 * CoefficientsPerChannel) + i] * dctFactor * scale / ChannelWeights[3]);
        }
    }

    /// <summary>
    /// Gets the number of entropy values of a spline stream.
    /// </summary>
    /// <param name="splineCount">The positive number of splines.</param>
    /// <param name="doubleDeltaCount">The total number of double delta pairs, the control points after each start.</param>
    /// <returns>The number of values that <see cref="GetTokens"/> writes.</returns>
    public static int GetTokenCount(int splineCount, int doubleDeltaCount)
        => 2 + (2 * splineCount) + (splineCount * (1 + CoefficientsPerSpline)) + (2 * doubleDeltaCount);

    /// <summary>
    /// Writes the spline entropy values in stream order.
    /// </summary>
    /// <param name="startingPoints">The starting point of each spline.</param>
    /// <param name="quantizationAdjustment">The quantization adjustment that <see cref="Quantize"/> used.</param>
    /// <param name="doubleDeltaCounts">The number of double delta pairs of each spline.</param>
    /// <param name="doubleDeltas">The double deltas of all splines, two values for each pair, in spline order.</param>
    /// <param name="quantized">The quantized coefficients of all splines, 128 for each spline.</param>
    /// <param name="values">The destination of the unsigned values.</param>
    /// <param name="contexts">The destination of the context of each value.</param>
    /// <remarks>
    /// The order is the spline count minus one, the rounded starting points (the first absolute, then signed deltas),
    /// the signed adjustment, then for each spline its double delta count, its double deltas and its 128 coefficients.
    /// </remarks>
    public static void GetTokens(
        ReadOnlySpan<Vector2> startingPoints,
        int quantizationAdjustment,
        ReadOnlySpan<int> doubleDeltaCounts,
        ReadOnlySpan<int> doubleDeltas,
        ReadOnlySpan<int> quantized,
        Span<uint> values,
        Span<uint> contexts)
    {
        int index = 0;
        Append(values, contexts, ref index, SplineCountContext, (uint)(startingPoints.Length - 1));
        long lastX = 0;
        long lastY = 0;
        for (int i = 0; i < startingPoints.Length; i++)
        {
            long x = (long)MathF.Round(startingPoints[i].X, MidpointRounding.AwayFromZero);
            long y = (long)MathF.Round(startingPoints[i].Y, MidpointRounding.AwayFromZero);
            if (i == 0)
            {
                Append(values, contexts, ref index, StartingPositionContext, (uint)x);
                Append(values, contexts, ref index, StartingPositionContext, (uint)y);
            }
            else
            {
                Append(values, contexts, ref index, StartingPositionContext, JxlSignedPacking.PackSigned((int)(x - lastX)));
                Append(values, contexts, ref index, StartingPositionContext, JxlSignedPacking.PackSigned((int)(y - lastY)));
            }

            lastX = x;
            lastY = y;
        }

        Append(values, contexts, ref index, QuantizationContext, JxlSignedPacking.PackSigned(quantizationAdjustment));
        int deltaIndex = 0;
        for (int spline = 0; spline < startingPoints.Length; spline++)
        {
            int pairCount = doubleDeltaCounts[spline];
            Append(values, contexts, ref index, ControlPointCountContext, (uint)pairCount);
            for (int i = 0; i < 2 * pairCount; i++)
            {
                Append(values, contexts, ref index, ControlPointContext, JxlSignedPacking.PackSigned(doubleDeltas[deltaIndex++]));
            }

            foreach (int coefficient in quantized.Slice(spline * CoefficientsPerSpline, CoefficientsPerSpline))
            {
                Append(values, contexts, ref index, CoefficientContext, JxlSignedPacking.PackSigned(coefficient));
            }
        }
    }

    /// <summary>
    /// Rounds a scaled coefficient half away from zero after clamping it to the 32-bit range.
    /// </summary>
    /// <param name="value">The scaled coefficient.</param>
    /// <returns>The quantized coefficient.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ToInteger(float value) => (int)MathF.Round(Math.Clamp(value, -MaximumQuantized, MaximumQuantized), MidpointRounding.AwayFromZero);

    /// <summary>
    /// Appends one entropy value and its context.
    /// </summary>
    /// <param name="values">The value destination.</param>
    /// <param name="contexts">The context destination.</param>
    /// <param name="index">The next destination index, advanced by one.</param>
    /// <param name="context">The value context.</param>
    /// <param name="value">The unsigned value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Append(Span<uint> values, Span<uint> contexts, ref int index, int context, uint value)
    {
        values[index] = value;
        contexts[index++] = (uint)context;
    }
}
