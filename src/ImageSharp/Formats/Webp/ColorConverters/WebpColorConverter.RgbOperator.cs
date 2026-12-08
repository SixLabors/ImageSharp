// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;

namespace SixLabors.ImageSharp.Formats.Webp.ColorConverters;

internal abstract partial class WebpColorConverterBase
{
    /// <summary>
    /// Converts the native lossless samples, which are already R, G, B codes.
    /// </summary>
    internal readonly struct RgbOperator : IWebpColorConverterOperator
    {
        /// <inheritdoc />
        public static WebpColorType ColorType => WebpColorType.Rgba;

        /// <inheritdoc />
        public static void ConvertToRgb(ref int c0, ref int c1, ref int c2)
        {
            // Native RGB already has its destination codes.
        }

        /// <inheritdoc />
        public static void ConvertToRgb(ref Vector128<ushort> c0, ref Vector128<ushort> c1, ref Vector128<ushort> c2)
        {
            // Native RGB already has its destination codes.
        }

        /// <inheritdoc />
        public static void ConvertToRgb(ref Vector256<ushort> c0, ref Vector256<ushort> c1, ref Vector256<ushort> c2)
        {
            // Native RGB already has its destination codes.
        }

        /// <inheritdoc />
        public static void ConvertToRgb(ref Vector512<ushort> c0, ref Vector512<ushort> c1, ref Vector512<ushort> c2)
        {
            // Native RGB already has its destination codes.
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertFromRgb(int r, int g, int b, int inputShift, out int c0, out int c1, out int c2)
        {
            // Native RGB keeps the R, G, B order. Remove the fractional input bits.
            c0 = r >> inputShift;
            c1 = g >> inputShift;
            c2 = b >> inputShift;
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertFromRgb(
            Vector128<int> r, Vector128<int> g, Vector128<int> b, int inputShift, out Vector128<int> c0, out Vector128<int> c1, out Vector128<int> c2)
        {
            // Native RGB keeps the R, G, B order. Remove the fractional input bits.
            c0 = r >> inputShift;
            c1 = g >> inputShift;
            c2 = b >> inputShift;
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertFromRgb(
            Vector256<int> r, Vector256<int> g, Vector256<int> b, int inputShift, out Vector256<int> c0, out Vector256<int> c1, out Vector256<int> c2)
        {
            // Native RGB keeps the R, G, B order. Remove the fractional input bits.
            c0 = r >> inputShift;
            c1 = g >> inputShift;
            c2 = b >> inputShift;
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertFromRgb(
            Vector512<int> r, Vector512<int> g, Vector512<int> b, int inputShift, out Vector512<int> c0, out Vector512<int> c1, out Vector512<int> c2)
        {
            // Native RGB keeps the R, G, B order. Remove the fractional input bits.
            c0 = r >> inputShift;
            c1 = g >> inputShift;
            c2 = b >> inputShift;
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertToProfile(
            int c0, int c1, int c2, float maximum, IccColorSpaceType profileSpace, out float p0, out float p1, out float p2)
        {
            // The lossless profile describes the stored RGB, so the codes only need the normalization.
            p0 = c0 / maximum;
            p1 = c1 / maximum;
            p2 = c2 / maximum;
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertToProfile(
            Vector128<int> c0,
            Vector128<int> c1,
            Vector128<int> c2,
            Vector128<float> divisor,
            Vector128<float> high,
            Vector128<float> low,
            IccColorSpaceType profileSpace,
            out Vector128<float> p0,
            out Vector128<float> p1,
            out Vector128<float> p2)
        {
            // The lossless profile describes the stored RGB, so the codes only need the normalization.
            p0 = Vector128_.DivideByReciprocalParts(Vector128.ConvertToSingle(c0), divisor, high, low);
            p1 = Vector128_.DivideByReciprocalParts(Vector128.ConvertToSingle(c1), divisor, high, low);
            p2 = Vector128_.DivideByReciprocalParts(Vector128.ConvertToSingle(c2), divisor, high, low);
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertToProfile(
            Vector256<int> c0,
            Vector256<int> c1,
            Vector256<int> c2,
            Vector256<float> divisor,
            Vector256<float> high,
            Vector256<float> low,
            IccColorSpaceType profileSpace,
            out Vector256<float> p0,
            out Vector256<float> p1,
            out Vector256<float> p2)
        {
            // The lossless profile describes the stored RGB, so the codes only need the normalization.
            p0 = Vector256_.DivideByReciprocalParts(Vector256.ConvertToSingle(c0), divisor, high, low);
            p1 = Vector256_.DivideByReciprocalParts(Vector256.ConvertToSingle(c1), divisor, high, low);
            p2 = Vector256_.DivideByReciprocalParts(Vector256.ConvertToSingle(c2), divisor, high, low);
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertToProfile(
            Vector512<int> c0,
            Vector512<int> c1,
            Vector512<int> c2,
            Vector512<float> high,
            Vector512<float> low,
            IccColorSpaceType profileSpace,
            out Vector512<float> p0,
            out Vector512<float> p1,
            out Vector512<float> p2)
        {
            // The lossless profile describes the stored RGB, so the codes only need the normalization.
            p0 = Vector512_.DivideByReciprocalParts(Vector512.ConvertToSingle(c0), high, low);
            p1 = Vector512_.DivideByReciprocalParts(Vector512.ConvertToSingle(c1), high, low);
            p2 = Vector512_.DivideByReciprocalParts(Vector512.ConvertToSingle(c2), high, low);
        }
    }
}
