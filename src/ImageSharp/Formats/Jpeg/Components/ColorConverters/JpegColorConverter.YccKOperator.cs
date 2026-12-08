// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;

namespace SixLabors.ImageSharp.Formats.Jpeg.Components;

/// <content>
/// Contains the operator for inverted JPEG YccK data.
/// </content>
internal abstract partial class JpegColorConverterBase
{
    /// <summary>
    /// Implements inverted JPEG YccK conversion for scalar and SIMD lanes.
    /// </summary>
    internal readonly struct YccKOperator : IJpegColorConverterOperator
    {
        /// <inheritdoc/>
        public static JpegColorSpace ColorSpace => JpegColorSpace.Ycck;

        /// <inheritdoc/>
        public static int ComponentCount => 4;

        /// <inheritdoc/>
        public static float GetProfileChromaOffset(float maximumValue, float halfValue)
        {
            // Adobe inversion also reflects Cb and Cr. Use the complementary offset to retain the integer JPEG midpoint.
            return (maximumValue - halfValue) / maximumValue;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertToProfile(
            ref float c0,
            ref float c1,
            ref float c2,
            ref float c3,
            float maximumValue,
            float halfValue,
            IccColorSpaceType profileSpace)
        {
            // Adobe stores the matrix of CMY ink values and the complement of K.
            YCbCrOperator.ConvertToRgb(ref c0, ref c1, ref c2, halfValue);
            c0 /= maximumValue;
            c1 /= maximumValue;
            c2 /= maximumValue;
            c3 = 1F - (c3 / maximumValue);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertToProfile(
            ref Vector128<float> c0,
            ref Vector128<float> c1,
            ref Vector128<float> c2,
            ref Vector128<float> c3,
            Vector128<float> maximumValue,
            Vector128<float> high,
            Vector128<float> low,
            Vector128<float> halfValue,
            IccColorSpaceType profileSpace)
        {
            // Adobe stores the matrix of CMY ink values and the complement of K.
            YCbCrOperator.ConvertToRgb(ref c0, ref c1, ref c2, halfValue);
            c0 = Vector128_.DivideByReciprocalParts(c0, maximumValue, high, low);
            c1 = Vector128_.DivideByReciprocalParts(c1, maximumValue, high, low);
            c2 = Vector128_.DivideByReciprocalParts(c2, maximumValue, high, low);
            c3 = Vector128<float>.One - Vector128_.DivideByReciprocalParts(c3, maximumValue, high, low);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertToProfile(
            ref Vector256<float> c0,
            ref Vector256<float> c1,
            ref Vector256<float> c2,
            ref Vector256<float> c3,
            Vector256<float> maximumValue,
            Vector256<float> high,
            Vector256<float> low,
            Vector256<float> halfValue,
            IccColorSpaceType profileSpace)
        {
            // Adobe stores the matrix of CMY ink values and the complement of K.
            YCbCrOperator.ConvertToRgb(ref c0, ref c1, ref c2, halfValue);
            c0 = Vector256_.DivideByReciprocalParts(c0, maximumValue, high, low);
            c1 = Vector256_.DivideByReciprocalParts(c1, maximumValue, high, low);
            c2 = Vector256_.DivideByReciprocalParts(c2, maximumValue, high, low);
            c3 = Vector256<float>.One - Vector256_.DivideByReciprocalParts(c3, maximumValue, high, low);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertToProfile(
            ref Vector512<float> c0,
            ref Vector512<float> c1,
            ref Vector512<float> c2,
            ref Vector512<float> c3,
            Vector512<float> maximumValue,
            Vector512<float> high,
            Vector512<float> low,
            Vector512<float> halfValue,
            IccColorSpaceType profileSpace)
        {
            // Adobe stores the matrix of CMY ink values and the complement of K.
            YCbCrOperator.ConvertToRgb(ref c0, ref c1, ref c2, halfValue);
            c0 = Vector512_.DivideByReciprocalParts(c0, high, low);
            c1 = Vector512_.DivideByReciprocalParts(c1, high, low);
            c2 = Vector512_.DivideByReciprocalParts(c2, high, low);
            c3 = Vector512<float>.One - Vector512_.DivideByReciprocalParts(c3, high, low);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertFromProfile(
            ref float c0,
            ref float c1,
            ref float c2,
            ref float c3,
            float maximumValue,
            float halfValue,
            float scale,
            IccColorSpaceType profileSpace)
        {
            // The YCbCr matrix changes CMY coding only. K keeps the value supplied by ICC.
            YCbCrOperator.ConvertFromRgb(1F - c0, 1F - c1, 1F - c2, 1F, halfValue, 1F, out c0, out c1, out c2, out _);
            c0 = (c0 - 1F) * -maximumValue;
            c1 = (c1 - 1F) * -maximumValue;
            c2 = (c2 - 1F) * -maximumValue;
            c3 = (c3 - 1F) * -maximumValue;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertFromProfile(
            ref Vector128<float> c0,
            ref Vector128<float> c1,
            ref Vector128<float> c2,
            ref Vector128<float> c3,
            Vector128<float> maximumValue,
            Vector128<float> halfValue,
            Vector128<float> scale,
            IccColorSpaceType profileSpace)
        {
            // The YCbCr matrix changes CMY coding only. K keeps the value supplied by ICC.
            Vector128<float> one = Vector128<float>.One;
            YCbCrOperator.ConvertFromRgb(one - c0, one - c1, one - c2, one, halfValue, one, out c0, out c1, out c2, out _);
            c0 = (c0 - Vector128<float>.One) * -maximumValue;
            c1 = (c1 - Vector128<float>.One) * -maximumValue;
            c2 = (c2 - Vector128<float>.One) * -maximumValue;
            c3 = (c3 - Vector128<float>.One) * -maximumValue;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertFromProfile(
            ref Vector256<float> c0,
            ref Vector256<float> c1,
            ref Vector256<float> c2,
            ref Vector256<float> c3,
            Vector256<float> maximumValue,
            Vector256<float> halfValue,
            Vector256<float> scale,
            IccColorSpaceType profileSpace)
        {
            // The YCbCr matrix changes CMY coding only. K keeps the value supplied by ICC.
            Vector256<float> one = Vector256<float>.One;
            YCbCrOperator.ConvertFromRgb(one - c0, one - c1, one - c2, one, halfValue, one, out c0, out c1, out c2, out _);
            c0 = (c0 - Vector256<float>.One) * -maximumValue;
            c1 = (c1 - Vector256<float>.One) * -maximumValue;
            c2 = (c2 - Vector256<float>.One) * -maximumValue;
            c3 = (c3 - Vector256<float>.One) * -maximumValue;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertFromProfile(
            ref Vector512<float> c0,
            ref Vector512<float> c1,
            ref Vector512<float> c2,
            ref Vector512<float> c3,
            Vector512<float> maximumValue,
            Vector512<float> halfValue,
            Vector512<float> scale,
            IccColorSpaceType profileSpace)
        {
            // The YCbCr matrix changes CMY coding only. K keeps the value supplied by ICC.
            Vector512<float> one = Vector512<float>.One;
            YCbCrOperator.ConvertFromRgb(one - c0, one - c1, one - c2, one, halfValue, one, out c0, out c1, out c2, out _);
            c0 = (c0 - Vector512<float>.One) * -maximumValue;
            c1 = (c1 - Vector512<float>.One) * -maximumValue;
            c2 = (c2 - Vector512<float>.One) * -maximumValue;
            c3 = (c3 - Vector512<float>.One) * -maximumValue;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertToRgb(ref float c0, ref float c1, ref float c2, float c3, float maximumValue, float halfValue, float scale)
        {
            float y = c0;
            float cb = c1 - halfValue;
            float cr = c2 - halfValue;
            float scaledK = c3 * scale * scale;

            // YccK first reconstructs inverted RGB in the integer sample domain. Rounding must occur before
            // subtracting from max and applying K because changing that order changes encoded JPEG semantics.
            // The multiply-add estimates and the ties-to-even rounding are the same operations as in the vector forms.
            float r = float.MultiplyAddEstimate(cr, YCbCrOperator.RCrMult, y);
            float g = float.MultiplyAddEstimate(cr, -YCbCrOperator.GCrMult, float.MultiplyAddEstimate(cb, -YCbCrOperator.GCbMult, y));
            float b = float.MultiplyAddEstimate(cb, YCbCrOperator.BCbMult, y);
            c0 = (maximumValue - MathF.Round(r)) * scaledK;
            c1 = (maximumValue - MathF.Round(g)) * scaledK;
            c2 = (maximumValue - MathF.Round(b)) * scaledK;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertToRgb(
            ref Vector128<float> c0,
            ref Vector128<float> c1,
            ref Vector128<float> c2,
            Vector128<float> c3,
            Vector128<float> maximumValue,
            Vector128<float> halfValue,
            Vector128<float> scale)
        {
            Vector128<float> y = c0;
            Vector128<float> cb = c1 - halfValue;
            Vector128<float> cr = c2 - halfValue;
            Vector128<float> scaledK = c3 * scale * scale;

            // Four lanes reconstruct YCbCr concurrently; each rounded result is inverted and modulated by its K lane.
            Vector128<float> r = Vector128.MultiplyAddEstimate(cr, Vector128.Create(YCbCrOperator.RCrMult), y);
            Vector128<float> g = Vector128.MultiplyAddEstimate(
                cr,
                Vector128.Create(-YCbCrOperator.GCrMult),
                Vector128.MultiplyAddEstimate(cb, Vector128.Create(-YCbCrOperator.GCbMult), y));

            Vector128<float> b = Vector128.MultiplyAddEstimate(cb, Vector128.Create(YCbCrOperator.BCbMult), y);
            c0 = (maximumValue - Vector128.Round(r)) * scaledK;
            c1 = (maximumValue - Vector128.Round(g)) * scaledK;
            c2 = (maximumValue - Vector128.Round(b)) * scaledK;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertToRgb(
            ref Vector256<float> c0,
            ref Vector256<float> c1,
            ref Vector256<float> c2,
            Vector256<float> c3,
            Vector256<float> maximumValue,
            Vector256<float> halfValue,
            Vector256<float> scale)
        {
            Vector256<float> y = c0;
            Vector256<float> cb = c1 - halfValue;
            Vector256<float> cr = c2 - halfValue;
            Vector256<float> scaledK = c3 * scale * scale;

            // Eight lanes retain planar alignment from Y/Cb/Cr/K through normalized RGB.
            Vector256<float> r = Vector256.MultiplyAddEstimate(cr, Vector256.Create(YCbCrOperator.RCrMult), y);
            Vector256<float> g = Vector256.MultiplyAddEstimate(
                cr,
                Vector256.Create(-YCbCrOperator.GCrMult),
                Vector256.MultiplyAddEstimate(cb, Vector256.Create(-YCbCrOperator.GCbMult), y));

            Vector256<float> b = Vector256.MultiplyAddEstimate(cb, Vector256.Create(YCbCrOperator.BCbMult), y);
            c0 = (maximumValue - Vector256.Round(r)) * scaledK;
            c1 = (maximumValue - Vector256.Round(g)) * scaledK;
            c2 = (maximumValue - Vector256.Round(b)) * scaledK;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertToRgb(
            ref Vector512<float> c0,
            ref Vector512<float> c1,
            ref Vector512<float> c2,
            Vector512<float> c3,
            Vector512<float> maximumValue,
            Vector512<float> halfValue,
            Vector512<float> scale)
        {
            Vector512<float> y = c0;
            Vector512<float> cb = c1 - halfValue;
            Vector512<float> cr = c2 - halfValue;
            Vector512<float> scaledK = c3 * scale * scale;

            // Sixteen lanes use the same matrix, rounding, inversion, and K modulation order as scalar code.
            Vector512<float> r = Vector512.MultiplyAddEstimate(cr, Vector512.Create(YCbCrOperator.RCrMult), y);
            Vector512<float> g = Vector512.MultiplyAddEstimate(
                cr,
                Vector512.Create(-YCbCrOperator.GCrMult),
                Vector512.MultiplyAddEstimate(cb, Vector512.Create(-YCbCrOperator.GCbMult), y));

            Vector512<float> b = Vector512.MultiplyAddEstimate(cb, Vector512.Create(YCbCrOperator.BCbMult), y);
            c0 = (maximumValue - Vector512.Round(r)) * scaledK;
            c1 = (maximumValue - Vector512.Round(g)) * scaledK;
            c2 = (maximumValue - Vector512.Round(b)) * scaledK;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertFromRgb(
            float r,
            float g,
            float b,
            float maximumValue,
            float halfValue,
            float scale,
            out float c0,
            out float c1,
            out float c2,
            out float c3)
        {
            // CMYK extraction supplies inverted chromatic samples and K. Reflecting the first three results
            // reconstructs the chromatic RGB that YCbCr encodes, while K passes through untouched.
            CmykOperator.ConvertFromRgb(r, g, b, maximumValue, halfValue, scale, out float c, out float m, out float y, out c3);

            YCbCrOperator.ConvertFromRgb(maximumValue - c, maximumValue - m, maximumValue - y, maximumValue, halfValue, scale, out c0, out c1, out c2, out _);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertFromRgb(
            Vector128<float> r,
            Vector128<float> g,
            Vector128<float> b,
            Vector128<float> maximumValue,
            Vector128<float> halfValue,
            Vector128<float> scale,
            out Vector128<float> c0,
            out Vector128<float> c1,
            out Vector128<float> c2,
            out Vector128<float> c3)
        {
            // Static constrained calls inline both stages, keeping four pixels in registers without materializing CMYK planes.
            CmykOperator.ConvertFromRgb(
                r,
                g,
                b,
                maximumValue,
                halfValue,
                scale,
                out Vector128<float> c,
                out Vector128<float> m,
                out Vector128<float> y,
                out c3);

            YCbCrOperator.ConvertFromRgb(maximumValue - c, maximumValue - m, maximumValue - y, maximumValue, halfValue, scale, out c0, out c1, out c2, out _);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertFromRgb(
            Vector256<float> r,
            Vector256<float> g,
            Vector256<float> b,
            Vector256<float> maximumValue,
            Vector256<float> halfValue,
            Vector256<float> scale,
            out Vector256<float> c0,
            out Vector256<float> c1,
            out Vector256<float> c2,
            out Vector256<float> c3)
        {
            // Eight pixels flow through CMYK extraction and YCbCr projection entirely in YMM registers.
            CmykOperator.ConvertFromRgb(
                r,
                g,
                b,
                maximumValue,
                halfValue,
                scale,
                out Vector256<float> c,
                out Vector256<float> m,
                out Vector256<float> y,
                out c3);

            YCbCrOperator.ConvertFromRgb(maximumValue - c, maximumValue - m, maximumValue - y, maximumValue, halfValue, scale, out c0, out c1, out c2, out _);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertFromRgb(
            Vector512<float> r,
            Vector512<float> g,
            Vector512<float> b,
            Vector512<float> maximumValue,
            Vector512<float> halfValue,
            Vector512<float> scale,
            out Vector512<float> c0,
            out Vector512<float> c1,
            out Vector512<float> c2,
            out Vector512<float> c3)
        {
            // Sixteen pixels flow through both mathematical stages in registers without materializing intermediate planes.
            CmykOperator.ConvertFromRgb(
                r,
                g,
                b,
                maximumValue,
                halfValue,
                scale,
                out Vector512<float> c,
                out Vector512<float> m,
                out Vector512<float> y,
                out c3);

            YCbCrOperator.ConvertFromRgb(maximumValue - c, maximumValue - m, maximumValue - y, maximumValue, halfValue, scale, out c0, out c1, out c2, out _);
        }
    }
}
