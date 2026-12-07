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
    /// Converts between RGB and the native lossy YCbCr samples with the WebP fixed-point matrix.
    /// </summary>
    internal readonly struct YCbCrOperator : IWebpColorConverterOperator
    {
        /// <summary>
        /// The fractional bits in the WebP YCbCr-to-RGB matrix coefficients.
        /// </summary>
        private const int DecodePrecision = 14;

        /// <summary>
        /// The fractional product bits removed before combining YCbCr-to-RGB terms.
        /// </summary>
        private const int DecodeProductShift = 8;

        /// <summary>
        /// The fractional bits remaining when the YCbCr-to-RGB terms are combined.
        /// </summary>
        private const int DecodeResultShift = DecodePrecision - DecodeProductShift;

        /// <summary>
        /// The Y contribution to each RGB channel, scaled by 2^14.
        /// </summary>
        private const int YMult = 19077;

        /// <summary>
        /// The U contribution to blue, scaled by 2^14.
        /// </summary>
        private const int BCbMult = 33050;

        /// <summary>
        /// The magnitude of the U contribution subtracted from green, scaled by 2^14.
        /// </summary>
        private const int GCbMult = 6419;

        /// <summary>
        /// The magnitude of the V contribution subtracted from green, scaled by 2^14.
        /// </summary>
        private const int GCrMult = 13320;

        /// <summary>
        /// The V contribution to red, scaled by 2^14.
        /// </summary>
        private const int RCrMult = 26149;

        /// <summary>
        /// The blue offset subtracted after the product shift; includes Y/U offsets and rounding at six fractional bits.
        /// </summary>
        private const int BOffset = 17685;

        /// <summary>
        /// The green offset added after the product shift; includes Y/U/V offsets and rounding at six fractional bits.
        /// </summary>
        private const int GOffset = 8708;

        /// <summary>
        /// The red offset subtracted after the product shift; includes Y/V offsets and rounding at six fractional bits.
        /// </summary>
        private const int ROffset = 14234;

        /// <summary>
        /// The fractional bits in the WebP RGB-to-YCbCr matrix coefficients.
        /// </summary>
        private const int EncodePrecision = 16;

        /// <summary>
        /// The red contribution to Y, scaled by 2^16.
        /// </summary>
        private const int YRMult = 16839;

        /// <summary>
        /// The green contribution to Y, scaled by 2^16.
        /// </summary>
        private const int YGMult = 33059;

        /// <summary>
        /// The blue contribution to Y, scaled by 2^16.
        /// </summary>
        private const int YBMult = 6420;

        /// <summary>
        /// The magnitude of the red contribution subtracted from U, scaled by 2^16.
        /// </summary>
        private const int URMult = 9719;

        /// <summary>
        /// The magnitude of the green contribution subtracted from U, scaled by 2^16.
        /// </summary>
        private const int UGMult = 19081;

        /// <summary>
        /// The blue contribution to U, scaled by 2^16.
        /// </summary>
        private const int UBMult = 28800;

        /// <summary>
        /// The red contribution to V, scaled by 2^16.
        /// </summary>
        private const int VRMult = 28800;

        /// <summary>
        /// The magnitude of the green contribution subtracted from V, scaled by 2^16.
        /// </summary>
        private const int VGMult = 24116;

        /// <summary>
        /// The magnitude of the blue contribution subtracted from V, scaled by 2^16.
        /// </summary>
        private const int VBMult = 4684;

        /// <summary>
        /// The encoded luma code for black.
        /// </summary>
        private const int YBlack = 16;

        /// <summary>
        /// The encoded U and V code for neutral chroma.
        /// </summary>
        private const int ChromaCenter = 128;

        /// <inheritdoc />
        public static WebpColorType ColorType => WebpColorType.Yuv;

        /// <inheritdoc />
        public static void ConvertToRgb(ref int c0, ref int c1, ref int c2)
        {
            // WebP's YCbCr matrix uses coefficients scaled by 2^14. The first shift removes eight fractional bits;
            // the final shift removes six. Offsets include Y=16, U=V=128 and rounding, producing R, G, B in c0, c1, c2.
            int y = c0;
            int u = c1;
            int v = c2;
            int luma = (y * YMult) >> DecodeProductShift;

            // Each product is truncated before the channel terms are combined, as in WebP's scalar decoder.
            c0 = Numerics.ClampToByte((luma + ((v * RCrMult) >> DecodeProductShift) - ROffset) >> DecodeResultShift);
            c1 = Numerics.ClampToByte((luma - ((u * GCbMult) >> DecodeProductShift) - ((v * GCrMult) >> DecodeProductShift) + GOffset) >> DecodeResultShift);
            c2 = Numerics.ClampToByte((luma + ((u * BCbMult) >> DecodeProductShift) - BOffset) >> DecodeResultShift);
        }

        /// <inheritdoc />
        public static void ConvertToRgb(ref Vector128<ushort> c0, ref Vector128<ushort> c1, ref Vector128<ushort> c2)
        {
            // Each 16-bit lane holds one code. A code shifted left by 8 makes the high half of the unsigned product (code * mult) >> 8, the truncated
            // product of the scalar form. The red and green sums are from -14234 to 30815, so they fit a signed lane. The blue sum is up to 51923, so it
            // uses an unsigned lane, and the saturating subtraction stops at 0, where the scalar form clips a negative value to 0 too.
            Vector128<ushort> luma = Vector128_.MultiplyHigh(c0 << 8, Vector128.Create((ushort)YMult));
            Vector128<ushort> u = c1 << 8;
            Vector128<ushort> v = c2 << 8;
            Vector128<short> red = (luma + Vector128_.MultiplyHigh(v, Vector128.Create((ushort)RCrMult)) - Vector128.Create((ushort)ROffset)).AsInt16();
            Vector128<ushort> uGreen = Vector128_.MultiplyHigh(u, Vector128.Create((ushort)GCbMult));
            Vector128<ushort> vGreen = Vector128_.MultiplyHigh(v, Vector128.Create((ushort)GCrMult));
            Vector128<short> green = (luma + Vector128.Create((ushort)GOffset) - uGreen - vGreen).AsInt16();
            Vector128<ushort> uBlue = Vector128_.MultiplyHigh(u, Vector128.Create((ushort)BCbMult));
            Vector128<ushort> blue = Vector128.SubtractSaturate(luma + uBlue, Vector128.Create((ushort)BOffset));

            Vector128<short> max = Vector128.Create((short)byte.MaxValue);
            c0 = Vector128.Clamp(Vector128.ShiftRightArithmetic(red, DecodeResultShift), Vector128<short>.Zero, max).AsUInt16();
            c1 = Vector128.Clamp(Vector128.ShiftRightArithmetic(green, DecodeResultShift), Vector128<short>.Zero, max).AsUInt16();
            c2 = Vector128.Min(Vector128.ShiftRightLogical(blue, DecodeResultShift), Vector128.Create((ushort)byte.MaxValue));
        }

        /// <inheritdoc />
        public static void ConvertToRgb(ref Vector256<ushort> c0, ref Vector256<ushort> c1, ref Vector256<ushort> c2)
        {
            // Each 16-bit lane holds one code. A code shifted left by 8 makes the high half of the unsigned product (code * mult) >> 8, the truncated
            // product of the scalar form. The red and green sums are from -14234 to 30815, so they fit a signed lane. The blue sum is up to 51923, so it
            // uses an unsigned lane, and the saturating subtraction stops at 0, where the scalar form clips a negative value to 0 too.
            Vector256<ushort> luma = Vector256_.MultiplyHigh(c0 << 8, Vector256.Create((ushort)YMult));
            Vector256<ushort> u = c1 << 8;
            Vector256<ushort> v = c2 << 8;
            Vector256<short> red = (luma + Vector256_.MultiplyHigh(v, Vector256.Create((ushort)RCrMult)) - Vector256.Create((ushort)ROffset)).AsInt16();
            Vector256<ushort> uGreen = Vector256_.MultiplyHigh(u, Vector256.Create((ushort)GCbMult));
            Vector256<ushort> vGreen = Vector256_.MultiplyHigh(v, Vector256.Create((ushort)GCrMult));
            Vector256<short> green = (luma + Vector256.Create((ushort)GOffset) - uGreen - vGreen).AsInt16();
            Vector256<ushort> uBlue = Vector256_.MultiplyHigh(u, Vector256.Create((ushort)BCbMult));
            Vector256<ushort> blue = Vector256.SubtractSaturate(luma + uBlue, Vector256.Create((ushort)BOffset));

            Vector256<short> max = Vector256.Create((short)byte.MaxValue);
            c0 = Vector256.Clamp(Vector256.ShiftRightArithmetic(red, DecodeResultShift), Vector256<short>.Zero, max).AsUInt16();
            c1 = Vector256.Clamp(Vector256.ShiftRightArithmetic(green, DecodeResultShift), Vector256<short>.Zero, max).AsUInt16();
            c2 = Vector256.Min(Vector256.ShiftRightLogical(blue, DecodeResultShift), Vector256.Create((ushort)byte.MaxValue));
        }

        /// <inheritdoc />
        public static void ConvertToRgb(ref Vector512<ushort> c0, ref Vector512<ushort> c1, ref Vector512<ushort> c2)
        {
            // Each 16-bit lane holds one code. A code shifted left by 8 makes the high half of the unsigned product (code * mult) >> 8, the truncated
            // product of the scalar form. The red and green sums are from -14234 to 30815, so they fit a signed lane. The blue sum is up to 51923, so it
            // uses an unsigned lane, and the saturating subtraction stops at 0, where the scalar form clips a negative value to 0 too.
            Vector512<ushort> luma = Vector512_.MultiplyHigh(c0 << 8, Vector512.Create((ushort)YMult));
            Vector512<ushort> u = c1 << 8;
            Vector512<ushort> v = c2 << 8;
            Vector512<short> red = (luma + Vector512_.MultiplyHigh(v, Vector512.Create((ushort)RCrMult)) - Vector512.Create((ushort)ROffset)).AsInt16();
            Vector512<ushort> uGreen = Vector512_.MultiplyHigh(u, Vector512.Create((ushort)GCbMult));
            Vector512<ushort> vGreen = Vector512_.MultiplyHigh(v, Vector512.Create((ushort)GCrMult));
            Vector512<short> green = (luma + Vector512.Create((ushort)GOffset) - uGreen - vGreen).AsInt16();
            Vector512<ushort> uBlue = Vector512_.MultiplyHigh(u, Vector512.Create((ushort)BCbMult));
            Vector512<ushort> blue = Vector512.SubtractSaturate(luma + uBlue, Vector512.Create((ushort)BOffset));

            Vector512<short> max = Vector512.Create((short)byte.MaxValue);
            c0 = Vector512.Clamp(Vector512.ShiftRightArithmetic(red, DecodeResultShift), Vector512<short>.Zero, max).AsUInt16();
            c1 = Vector512.Clamp(Vector512.ShiftRightArithmetic(green, DecodeResultShift), Vector512<short>.Zero, max).AsUInt16();
            c2 = Vector512.Min(Vector512.ShiftRightLogical(blue, DecodeResultShift), Vector512.Create((ushort)byte.MaxValue));
        }

        /// <summary>
        /// Clamps signed channel codes to the byte range.
        /// </summary>
        /// <param name="value">Signed channel codes with no remaining fractional bits.</param>
        /// <returns>Codes below zero become zero; codes above 255 become 255. Other codes remain unchanged.</returns>
        private static Vector128<int> Clip(Vector128<int> value)
        {
            // The matrix can produce codes outside the byte range. Clamp before narrowing, which would otherwise wrap those codes.
            return Vector128.Clamp(value, Vector128<int>.Zero, Vector128.Create((int)byte.MaxValue));
        }

        /// <summary>
        /// Clamps signed channel codes to the byte range.
        /// </summary>
        /// <param name="value">Signed channel codes with no remaining fractional bits.</param>
        /// <returns>Codes below zero become zero; codes above 255 become 255. Other codes remain unchanged.</returns>
        private static Vector256<int> Clip(Vector256<int> value)
        {
            // The matrix can produce codes outside the byte range. Clamp before narrowing, which would otherwise wrap those codes.
            return Vector256.Clamp(value, Vector256<int>.Zero, Vector256.Create((int)byte.MaxValue));
        }

        /// <summary>
        /// Clamps signed channel codes to the byte range.
        /// </summary>
        /// <param name="value">Signed channel codes with no remaining fractional bits.</param>
        /// <returns>Codes below zero become zero; codes above 255 become 255. Other codes remain unchanged.</returns>
        private static Vector512<int> Clip(Vector512<int> value)
        {
            // The matrix can produce codes outside the byte range. Clamp before narrowing, which would otherwise wrap those codes.
            return Vector512.Clamp(value, Vector512<int>.Zero, Vector512.Create((int)byte.MaxValue));
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertToProfile(
            int c0, int c1, int c2, float maximum, IccColorSpaceType profileSpace, out float p0, out float p1, out float p2)
        {
            // A YCbCr profile reads the stored Y, Cb, Cr codes. An RGB profile reads RGB after the WebP matrix.
            // The matrix clips RGB to the code range, so the normalized components stay in [0, 1].
            if (profileSpace != IccColorSpaceType.YCbCr)
            {
                ConvertToRgb(ref c0, ref c1, ref c2);
            }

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
            // A YCbCr profile reads the stored Y, Cb, Cr codes. An RGB profile reads RGB after the WebP matrix.
            // The matrix clips RGB to the code range, so the normalized components stay in [0, 1].
            if (profileSpace != IccColorSpaceType.YCbCr)
            {
                // The four codes narrow to the low four 16-bit lanes, and the high lanes are 0.
                Vector128<ushort> s0 = Vector128.Narrow(c0.AsUInt32(), Vector128<uint>.Zero);
                Vector128<ushort> s1 = Vector128.Narrow(c1.AsUInt32(), Vector128<uint>.Zero);
                Vector128<ushort> s2 = Vector128.Narrow(c2.AsUInt32(), Vector128<uint>.Zero);
                ConvertToRgb(ref s0, ref s1, ref s2);
                c0 = Vector128.WidenLower(s0).AsInt32();
                c1 = Vector128.WidenLower(s1).AsInt32();
                c2 = Vector128.WidenLower(s2).AsInt32();
            }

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
            // A YCbCr profile reads the stored Y, Cb, Cr codes. An RGB profile reads RGB after the WebP matrix.
            // The matrix clips RGB to the code range, so the normalized components stay in [0, 1].
            if (profileSpace != IccColorSpaceType.YCbCr)
            {
                // The eight codes narrow to one vector of 16-bit lanes and widen back in the same order.
                Vector128<ushort> s0 = Vector128.Narrow(c0.GetLower().AsUInt32(), c0.GetUpper().AsUInt32());
                Vector128<ushort> s1 = Vector128.Narrow(c1.GetLower().AsUInt32(), c1.GetUpper().AsUInt32());
                Vector128<ushort> s2 = Vector128.Narrow(c2.GetLower().AsUInt32(), c2.GetUpper().AsUInt32());
                ConvertToRgb(ref s0, ref s1, ref s2);
                c0 = Vector256.Create(Vector128.WidenLower(s0), Vector128.WidenUpper(s0)).AsInt32();
                c1 = Vector256.Create(Vector128.WidenLower(s1), Vector128.WidenUpper(s1)).AsInt32();
                c2 = Vector256.Create(Vector128.WidenLower(s2), Vector128.WidenUpper(s2)).AsInt32();
            }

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
            // A YCbCr profile reads the stored Y, Cb, Cr codes. An RGB profile reads RGB after the WebP matrix.
            // The matrix clips RGB to the code range, so the normalized components stay in [0, 1].
            if (profileSpace != IccColorSpaceType.YCbCr)
            {
                // The sixteen codes narrow to one vector of 16-bit lanes and widen back in the same order.
                Vector256<ushort> s0 = Vector256.Narrow(c0.GetLower().AsUInt32(), c0.GetUpper().AsUInt32());
                Vector256<ushort> s1 = Vector256.Narrow(c1.GetLower().AsUInt32(), c1.GetUpper().AsUInt32());
                Vector256<ushort> s2 = Vector256.Narrow(c2.GetLower().AsUInt32(), c2.GetUpper().AsUInt32());
                ConvertToRgb(ref s0, ref s1, ref s2);
                c0 = Vector512.Create(Vector256.WidenLower(s0), Vector256.WidenUpper(s0)).AsInt32();
                c1 = Vector512.Create(Vector256.WidenLower(s1), Vector256.WidenUpper(s1)).AsInt32();
                c2 = Vector512.Create(Vector256.WidenLower(s2), Vector256.WidenUpper(s2)).AsInt32();
            }

            p0 = Vector512_.DivideByReciprocalParts(Vector512.ConvertToSingle(c0), high, low);
            p1 = Vector512_.DivideByReciprocalParts(Vector512.ConvertToSingle(c1), high, low);
            p2 = Vector512_.DivideByReciprocalParts(Vector512.ConvertToSingle(c2), high, low);
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertFromRgb(int r, int g, int b, int inputShift, out int c0, out int c1, out int c2)
        {
            // WebP's coefficients have sixteen fractional bits. Downsampled chroma inputs retain two more bits;
            // include those in the final shift instead of rounding the resampled RGB values first.
            // The offsets put black at Y=16 and neutral chroma at U=V=128. Half a unit rounds ties upward;
            // chroma is clipped to the byte range after the signed shift.
            int shift = EncodePrecision + inputShift;
            int rounding = 1 << (shift - 1);

            c0 = ((YRMult * r) + (YGMult * g) + (YBMult * b) + rounding + (YBlack << shift)) >> shift;
            c1 = Math.Clamp(((-URMult * r) - (UGMult * g) + (UBMult * b) + rounding + (ChromaCenter << shift)) >> shift, 0, byte.MaxValue);
            c2 = Math.Clamp(((VRMult * r) - (VGMult * g) - (VBMult * b) + rounding + (ChromaCenter << shift)) >> shift, 0, byte.MaxValue);
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertFromRgb(
            Vector128<int> r, Vector128<int> g, Vector128<int> b, int inputShift, out Vector128<int> c0, out Vector128<int> c1, out Vector128<int> c2)
        {
            // Each int lane holds one sample. Coefficients have sixteen fractional bits; resampled RGB retains two more.
            // Y=16 is black and U=V=128 is neutral chroma. Add half a unit before the signed shift to round ties upward.
            // Chroma clipping follows that shift; the luma coefficients already produce byte-range values.
            int shift = EncodePrecision + inputShift;
            Vector128<int> rounding = Vector128.Create(1 << (shift - 1));
            Vector128<int> yOffset = Vector128.Create(YBlack << shift);
            Vector128<int> uvOffset = Vector128.Create(ChromaCenter << shift);

            c0 = ((r * Vector128.Create(YRMult)) + (g * Vector128.Create(YGMult)) + (b * Vector128.Create(YBMult)) + rounding + yOffset) >> shift;
            c1 = Clip((-(r * Vector128.Create(URMult)) - (g * Vector128.Create(UGMult)) + (b * Vector128.Create(UBMult)) + rounding + uvOffset) >> shift);
            c2 = Clip(((r * Vector128.Create(VRMult)) - (g * Vector128.Create(VGMult)) - (b * Vector128.Create(VBMult)) + rounding + uvOffset) >> shift);
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertFromRgb(
            Vector256<int> r, Vector256<int> g, Vector256<int> b, int inputShift, out Vector256<int> c0, out Vector256<int> c1, out Vector256<int> c2)
        {
            // Each int lane holds one sample. Coefficients have sixteen fractional bits; resampled RGB retains two more.
            // Y=16 is black and U=V=128 is neutral chroma. Add half a unit before the signed shift to round ties upward.
            // Chroma clipping follows that shift; the luma coefficients already produce byte-range values.
            int shift = EncodePrecision + inputShift;
            Vector256<int> rounding = Vector256.Create(1 << (shift - 1));
            Vector256<int> yOffset = Vector256.Create(YBlack << shift);
            Vector256<int> uvOffset = Vector256.Create(ChromaCenter << shift);

            c0 = ((r * Vector256.Create(YRMult)) + (g * Vector256.Create(YGMult)) + (b * Vector256.Create(YBMult)) + rounding + yOffset) >> shift;
            c1 = Clip((-(r * Vector256.Create(URMult)) - (g * Vector256.Create(UGMult)) + (b * Vector256.Create(UBMult)) + rounding + uvOffset) >> shift);
            c2 = Clip(((r * Vector256.Create(VRMult)) - (g * Vector256.Create(VGMult)) - (b * Vector256.Create(VBMult)) + rounding + uvOffset) >> shift);
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ConvertFromRgb(
            Vector512<int> r, Vector512<int> g, Vector512<int> b, int inputShift, out Vector512<int> c0, out Vector512<int> c1, out Vector512<int> c2)
        {
            // Each int lane holds one sample. Coefficients have sixteen fractional bits; resampled RGB retains two more.
            // Y=16 is black and U=V=128 is neutral chroma. Add half a unit before the signed shift to round ties upward.
            // Chroma clipping follows that shift; the luma coefficients already produce byte-range values.
            int shift = EncodePrecision + inputShift;
            Vector512<int> rounding = Vector512.Create(1 << (shift - 1));
            Vector512<int> yOffset = Vector512.Create(YBlack << shift);
            Vector512<int> uvOffset = Vector512.Create(ChromaCenter << shift);

            c0 = ((r * Vector512.Create(YRMult)) + (g * Vector512.Create(YGMult)) + (b * Vector512.Create(YBMult)) + rounding + yOffset) >> shift;
            c1 = Clip((-(r * Vector512.Create(URMult)) - (g * Vector512.Create(UGMult)) + (b * Vector512.Create(UBMult)) + rounding + uvOffset) >> shift);
            c2 = Clip(((r * Vector512.Create(VRMult)) - (g * Vector512.Create(VGMult)) - (b * Vector512.Create(VBMult)) + rounding + uvOffset) >> shift);
        }
    }
}
