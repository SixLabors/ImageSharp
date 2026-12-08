// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Formats.Webp.Lossy;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Webp.ColorConverters;

internal abstract partial class WebpColorConverterBase
{
    /// <summary>
    /// Defines the scalar and SIMD conversions of one WebP color type, as <c>IJpegColorConverterOperator</c> does for JPEG.
    /// </summary>
    /// <remarks>
    /// Each member has a scalar, Vector128, Vector256 and Vector512 form. Each lane holds one pixel.
    /// The integer members work on 8-bit codes. The vector forms of <c>ConvertToRgb</c> use 16-bit lanes, because the products of the WebP matrix fit
    /// 16 bits. The other integer members use int lanes. The profile members work on normalized components in [0, 1].
    /// </remarks>
    internal interface IWebpColorConverterOperator
    {
        /// <summary>
        /// Gets the WebP color type that the operator converts.
        /// </summary>
        public static abstract WebpColorType ColorType { get; }

        /// <summary>
        /// Converts one native sample to red, green and blue codes.
        /// </summary>
        /// <param name="c0">The first native component. On return, the red code.</param>
        /// <param name="c1">The second native component. On return, the green code.</param>
        /// <param name="c2">The third native component. On return, the blue code.</param>
        public static abstract void ConvertToRgb(ref int c0, ref int c1, ref int c2);

        /// <summary>
        /// Converts eight native samples to red, green and blue codes.
        /// </summary>
        /// <param name="c0">The first native component. On return, the red codes.</param>
        /// <param name="c1">The second native component. On return, the green codes.</param>
        /// <param name="c2">The third native component. On return, the blue codes.</param>
        public static abstract void ConvertToRgb(ref Vector128<ushort> c0, ref Vector128<ushort> c1, ref Vector128<ushort> c2);

        /// <summary>
        /// Converts sixteen native samples to red, green and blue codes.
        /// </summary>
        /// <param name="c0">The first native component. On return, the red codes.</param>
        /// <param name="c1">The second native component. On return, the green codes.</param>
        /// <param name="c2">The third native component. On return, the blue codes.</param>
        public static abstract void ConvertToRgb(ref Vector256<ushort> c0, ref Vector256<ushort> c1, ref Vector256<ushort> c2);

        /// <summary>
        /// Converts thirty-two native samples to red, green and blue codes.
        /// </summary>
        /// <param name="c0">The first native component. On return, the red codes.</param>
        /// <param name="c1">The second native component. On return, the green codes.</param>
        /// <param name="c2">The third native component. On return, the blue codes.</param>
        public static abstract void ConvertToRgb(ref Vector512<ushort> c0, ref Vector512<ushort> c1, ref Vector512<ushort> c2);

        /// <summary>
        /// Converts one RGB sample to native components.
        /// </summary>
        /// <param name="r">The red code, including the declared fractional bits.</param>
        /// <param name="g">The green code, including the declared fractional bits.</param>
        /// <param name="b">The blue code, including the declared fractional bits.</param>
        /// <param name="inputShift">The fractional input bits: zero for pixel samples or two for resampled chroma inputs.</param>
        /// <param name="c0">The first native byte-range component.</param>
        /// <param name="c1">The second native byte-range component.</param>
        /// <param name="c2">The third native byte-range component.</param>
        public static abstract void ConvertFromRgb(int r, int g, int b, int inputShift, out int c0, out int c1, out int c2);

        /// <summary>
        /// Converts four RGB samples to native components.
        /// </summary>
        /// <param name="r">The red codes, including the declared fractional bits.</param>
        /// <param name="g">The green codes, including the declared fractional bits.</param>
        /// <param name="b">The blue codes, including the declared fractional bits.</param>
        /// <param name="inputShift">The fractional input bits: zero for pixel samples or two for resampled chroma inputs.</param>
        /// <param name="c0">The first native byte-range component.</param>
        /// <param name="c1">The second native byte-range component.</param>
        /// <param name="c2">The third native byte-range component.</param>
        public static abstract void ConvertFromRgb(
            Vector128<int> r, Vector128<int> g, Vector128<int> b, int inputShift, out Vector128<int> c0, out Vector128<int> c1, out Vector128<int> c2);

        /// <summary>
        /// Converts eight RGB samples to native components.
        /// </summary>
        /// <param name="r">The red codes, including the declared fractional bits.</param>
        /// <param name="g">The green codes, including the declared fractional bits.</param>
        /// <param name="b">The blue codes, including the declared fractional bits.</param>
        /// <param name="inputShift">The fractional input bits: zero for pixel samples or two for resampled chroma inputs.</param>
        /// <param name="c0">The first native byte-range component.</param>
        /// <param name="c1">The second native byte-range component.</param>
        /// <param name="c2">The third native byte-range component.</param>
        public static abstract void ConvertFromRgb(
            Vector256<int> r, Vector256<int> g, Vector256<int> b, int inputShift, out Vector256<int> c0, out Vector256<int> c1, out Vector256<int> c2);

        /// <summary>
        /// Converts sixteen RGB samples to native components.
        /// </summary>
        /// <param name="r">The red codes, including the declared fractional bits.</param>
        /// <param name="g">The green codes, including the declared fractional bits.</param>
        /// <param name="b">The blue codes, including the declared fractional bits.</param>
        /// <param name="inputShift">The fractional input bits: zero for pixel samples or two for resampled chroma inputs.</param>
        /// <param name="c0">The first native byte-range component.</param>
        /// <param name="c1">The second native byte-range component.</param>
        /// <param name="c2">The third native byte-range component.</param>
        public static abstract void ConvertFromRgb(
            Vector512<int> r, Vector512<int> g, Vector512<int> b, int inputShift, out Vector512<int> c0, out Vector512<int> c1, out Vector512<int> c2);

        /// <summary>
        /// Converts one native sample to normalized source profile components.
        /// </summary>
        /// <param name="c0">The first native component.</param>
        /// <param name="c1">The second native component.</param>
        /// <param name="c2">The third native component.</param>
        /// <param name="maximum">The maximum code, 255.</param>
        /// <param name="profileSpace">The source profile's device color space. It selects the model of the profile components.</param>
        /// <param name="p0">The first profile component.</param>
        /// <param name="p1">The second profile component.</param>
        /// <param name="p2">The third profile component.</param>
        public static abstract void ConvertToProfile(
            int c0, int c1, int c2, float maximum, IccColorSpaceType profileSpace, out float p0, out float p1, out float p2);

        /// <summary>
        /// Converts four native samples to normalized source profile components.
        /// </summary>
        /// <param name="c0">The first native components.</param>
        /// <param name="c1">The second native components.</param>
        /// <param name="c2">The third native components.</param>
        /// <param name="divisor">The divisor 255, <see cref="Numerics.ByteMaximum"/>, in each lane.</param>
        /// <param name="high">The high part of the reciprocal of 255, <see cref="Numerics.ByteReciprocalHigh"/>, in each lane.</param>
        /// <param name="low">The low part of the reciprocal of 255, <see cref="Numerics.ByteReciprocalLow"/>, in each lane.</param>
        /// <param name="profileSpace">The source profile's device color space. It selects the model of the profile components.</param>
        /// <param name="p0">The first profile components.</param>
        /// <param name="p1">The second profile components.</param>
        /// <param name="p2">The third profile components.</param>
        public static abstract void ConvertToProfile(
            Vector128<int> c0,
            Vector128<int> c1,
            Vector128<int> c2,
            Vector128<float> divisor,
            Vector128<float> high,
            Vector128<float> low,
            IccColorSpaceType profileSpace,
            out Vector128<float> p0,
            out Vector128<float> p1,
            out Vector128<float> p2);

        /// <summary>
        /// Converts eight native samples to normalized source profile components.
        /// </summary>
        /// <param name="c0">The first native components.</param>
        /// <param name="c1">The second native components.</param>
        /// <param name="c2">The third native components.</param>
        /// <param name="divisor">The divisor 255, <see cref="Numerics.ByteMaximum"/>, in each lane.</param>
        /// <param name="high">The high part of the reciprocal of 255, <see cref="Numerics.ByteReciprocalHigh"/>, in each lane.</param>
        /// <param name="low">The low part of the reciprocal of 255, <see cref="Numerics.ByteReciprocalLow"/>, in each lane.</param>
        /// <param name="profileSpace">The source profile's device color space. It selects the model of the profile components.</param>
        /// <param name="p0">The first profile components.</param>
        /// <param name="p1">The second profile components.</param>
        /// <param name="p2">The third profile components.</param>
        public static abstract void ConvertToProfile(
            Vector256<int> c0,
            Vector256<int> c1,
            Vector256<int> c2,
            Vector256<float> divisor,
            Vector256<float> high,
            Vector256<float> low,
            IccColorSpaceType profileSpace,
            out Vector256<float> p0,
            out Vector256<float> p1,
            out Vector256<float> p2);

        /// <summary>
        /// Converts sixteen native samples to normalized source profile components.
        /// </summary>
        /// <param name="c0">The first native components.</param>
        /// <param name="c1">The second native components.</param>
        /// <param name="c2">The third native components.</param>
        /// <param name="high">The high part of the reciprocal of 255, <see cref="Numerics.ByteReciprocalHigh"/>, in each lane.</param>
        /// <param name="low">The low part of the reciprocal of 255, <see cref="Numerics.ByteReciprocalLow"/>, in each lane.</param>
        /// <param name="profileSpace">The source profile's device color space. It selects the model of the profile components.</param>
        /// <param name="p0">The first profile components.</param>
        /// <param name="p1">The second profile components.</param>
        /// <param name="p2">The third profile components.</param>
        public static abstract void ConvertToProfile(
            Vector512<int> c0,
            Vector512<int> c1,
            Vector512<int> c2,
            Vector512<float> high,
            Vector512<float> low,
            IccColorSpaceType profileSpace,
            out Vector512<float> p0,
            out Vector512<float> p1,
            out Vector512<float> p2);
    }

    /// <summary>
    /// Converts rows between RGB and native WebP samples using the selected operator.
    /// </summary>
    /// <typeparam name="TOperator">The scalar and SIMD color conversion operator.</typeparam>
    private sealed partial class WebpColorConverter<TOperator> : WebpColorConverterBase
        where TOperator : struct, IWebpColorConverterOperator
    {
        /// <inheritdoc />
        public override void ConvertFromRgb(
            ReadOnlySpan<Bgra32> row0,
            ReadOnlySpan<Bgra32> row1,
            bool weightByAlpha,
            Span<byte> y0,
            Span<byte> y1,
            Span<byte> u,
            Span<byte> v)
        {
            // Each block holds 16 chroma samples, the 2x2 groups of 32 pixels in each row. The downsample writes four
            // words for each sample to the staging block, and the chroma conversion reads them while they are still in L1.
            // The luma of the same pixels follows, so the call reads each source pixel in one pass over the rows.
            const int samplesPerBlock = 16;
            InlineArray64<ushort> staging = default;
            Span<ushort> resampled = staging;
            int width = row0.Length;
            int uvWidth = u.Length;

            for (int sample = 0; sample < uvWidth; sample += samplesPerBlock)
            {
                int samples = Math.Min(samplesPerBlock, uvWidth - sample);
                int pixel = 2 * sample;
                int pixels = Math.Min(2 * samplesPerBlock, width - pixel);
                ReadOnlySpan<Bgra32> top = row0.Slice(pixel, pixels);
                ReadOnlySpan<Bgra32> bottom = row1.Slice(pixel, pixels);

                ChromaDownsampler.Downsample(top, bottom, weightByAlpha, resampled[..(4 * samples)]);
                ConvertToChroma(resampled[..(4 * samples)], u.Slice(sample, samples), v.Slice(sample, samples));
                ConvertToLuma(top, y0.Slice(pixel, pixels));
                if (!y1.IsEmpty)
                {
                    ConvertToLuma(bottom, y1.Slice(pixel, pixels));
                }
            }
        }

        /// <summary>
        /// Converts BGRA pixels to luma.
        /// </summary>
        /// <param name="pixels">The BGRA pixels.</param>
        /// <param name="y">The luma samples, one for each pixel.</param>
        private static void ConvertToLuma(ReadOnlySpan<Bgra32> pixels, Span<byte> y)
        {
            // Reading each BGRA pixel as a uint exposes B in bits 0..7, G in 8..15, and R in 16..23.
            // Each stage converts complete vectors from where the wider stage stopped, and the scalar stage converts the rest.
            ref uint source = ref Unsafe.As<Bgra32, uint>(ref MemoryMarshal.GetReference(pixels));
            ref byte destination = ref MemoryMarshal.GetReference(y);
            nuint length = (uint)pixels.Length;
            nuint i = 0;

            if (Vector512.IsHardwareAccelerated)
            {
                for (; i + (uint)Vector512<uint>.Count <= length; i += (uint)Vector512<uint>.Count)
                {
                    ConvertLuma(Vector512.LoadUnsafe(ref source, i), ref Unsafe.Add(ref destination, i));
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                for (; i + (uint)Vector256<uint>.Count <= length; i += (uint)Vector256<uint>.Count)
                {
                    ConvertLuma(Vector256.LoadUnsafe(ref source, i), ref Unsafe.Add(ref destination, i));
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                for (; i + (uint)Vector128<uint>.Count <= length; i += (uint)Vector128<uint>.Count)
                {
                    ConvertLuma(Vector128.LoadUnsafe(ref source, i), ref Unsafe.Add(ref destination, i));
                }
            }

            for (; i < length; i++)
            {
                Unsafe.Add(ref destination, i) = ConvertLuma(Unsafe.Add(ref source, i));
            }
        }

        /// <summary>
        /// Converts resampled RGB sums with two fractional bits to U and V samples.
        /// </summary>
        /// <param name="resampled">Four words for each sample: red, green, blue, and a word that is not read.</param>
        /// <param name="u">The U samples.</param>
        /// <param name="v">The V samples, one for each U sample.</param>
        private static void ConvertToChroma(ReadOnlySpan<ushort> resampled, Span<byte> u, Span<byte> v)
        {
            // Each ulong holds the red, green, blue and alpha words of one sample. Two ulong vectors give one int vector
            // of samples. Each stage converts complete groups from where the wider stage stopped.
            ref ulong source = ref Unsafe.As<ushort, ulong>(ref MemoryMarshal.GetReference(resampled));
            ref byte uBase = ref MemoryMarshal.GetReference(u);
            ref byte vBase = ref MemoryMarshal.GetReference(v);
            nuint length = (uint)u.Length;
            nuint i = 0;

            if (Vector512.IsHardwareAccelerated)
            {
                for (; i + (uint)Vector512<int>.Count <= length; i += (uint)Vector512<int>.Count)
                {
                    ConvertChroma(
                        Vector512.LoadUnsafe(ref source, i),
                        Vector512.LoadUnsafe(ref source, i + (uint)Vector512<ulong>.Count),
                        ref Unsafe.Add(ref uBase, i),
                        ref Unsafe.Add(ref vBase, i));
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                for (; i + (uint)Vector256<int>.Count <= length; i += (uint)Vector256<int>.Count)
                {
                    ConvertChroma(
                        Vector256.LoadUnsafe(ref source, i),
                        Vector256.LoadUnsafe(ref source, i + (uint)Vector256<ulong>.Count),
                        ref Unsafe.Add(ref uBase, i),
                        ref Unsafe.Add(ref vBase, i));
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                for (; i + (uint)Vector128<int>.Count <= length; i += (uint)Vector128<int>.Count)
                {
                    ConvertChroma(
                        Vector128.LoadUnsafe(ref source, i),
                        Vector128.LoadUnsafe(ref source, i + (uint)Vector128<ulong>.Count),
                        ref Unsafe.Add(ref uBase, i),
                        ref Unsafe.Add(ref vBase, i));
                }
            }

            // The remaining samples use the identical integer matrix, including the two fractional input bits.
            for (; i < length; i++)
            {
                ulong packed = Unsafe.Add(ref source, i);
                int red = (int)(packed & 0xFFFF);
                int green = (int)((packed >> 16) & 0xFFFF);
                int blue = (int)((packed >> 32) & 0xFFFF);
                TOperator.ConvertFromRgb(red, green, blue, 2, out _, out int uValue, out int vValue);
                Unsafe.Add(ref uBase, i) = (byte)uValue;
                Unsafe.Add(ref vBase, i) = (byte)vValue;
            }
        }

        /// <inheritdoc />
        public override void ConvertToRgb(
            ReadOnlySpan<byte> c0,
            ReadOnlySpan<byte> nearC1,
            ReadOnlySpan<byte> nearC2,
            ReadOnlySpan<byte> farC1,
            ReadOnlySpan<byte> farC2,
            Span<byte> red,
            Span<byte> green,
            Span<byte> blue)
        {
            ref byte c0Base = ref MemoryMarshal.GetReference(c0);
            ref byte nearC1Base = ref MemoryMarshal.GetReference(nearC1);
            ref byte nearC2Base = ref MemoryMarshal.GetReference(nearC2);
            ref byte farC1Base = ref MemoryMarshal.GetReference(farC1);
            ref byte farC2Base = ref MemoryMarshal.GetReference(farC2);
            ref byte redBase = ref MemoryMarshal.GetReference(red);
            ref byte greenBase = ref MemoryMarshal.GetReference(green);
            ref byte blueBase = ref MemoryMarshal.GetReference(blue);
            int length = c0.Length;
            nuint lastPair = (uint)(length - 1) >> 1;
            nuint x = 0;

            // Pixel 0 has no chroma neighbor on its left.
            ConvertPixel(
                c0Base,
                ChromaUpsampler.Edge(nearC1Base, farC1Base),
                ChromaUpsampler.Edge(nearC2Base, farC2Base),
                ref redBase,
                ref greenBase,
                ref blueBase,
                0);

            // Chroma pair x gives pixels 2x + 1 and 2x + 2, so one vector of chroma pairs gives one byte vector of pixels.
            // The interpolation and the conversion stay in registers: the interpolated chroma bytes widen to 16-bit lanes
            // with the luma bytes of the same pixels, the operator converts both halves, and the codes narrow back to bytes.
            // Each interpolation also reads the chroma at x + Count, so x + Count stays at or before the last chroma sample.
            if (Vector512.IsHardwareAccelerated)
            {
                for (; x + (uint)Vector512<ushort>.Count <= lastPair; x += (uint)Vector512<ushort>.Count)
                {
                    nuint pixel = (2 * x) + 1;
                    (Vector512<ushort> y0, Vector512<ushort> y1) = Vector512.Widen(Vector512.LoadUnsafe(ref c0Base, pixel));
                    (Vector512<ushort> u0, Vector512<ushort> u1) = Vector512.Widen(
                        ChromaUpsampler.Interpolate512(ref Unsafe.Add(ref nearC1Base, x), ref Unsafe.Add(ref farC1Base, x)));

                    (Vector512<ushort> v0, Vector512<ushort> v1) = Vector512.Widen(
                        ChromaUpsampler.Interpolate512(ref Unsafe.Add(ref nearC2Base, x), ref Unsafe.Add(ref farC2Base, x)));

                    TOperator.ConvertToRgb(ref y0, ref u0, ref v0);
                    TOperator.ConvertToRgb(ref y1, ref u1, ref v1);
                    Vector512.Narrow(y0, y1).StoreUnsafe(ref redBase, pixel);
                    Vector512.Narrow(u0, u1).StoreUnsafe(ref greenBase, pixel);
                    Vector512.Narrow(v0, v1).StoreUnsafe(ref blueBase, pixel);
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                for (; x + (uint)Vector256<ushort>.Count <= lastPair; x += (uint)Vector256<ushort>.Count)
                {
                    nuint pixel = (2 * x) + 1;
                    (Vector256<ushort> y0, Vector256<ushort> y1) = Vector256.Widen(Vector256.LoadUnsafe(ref c0Base, pixel));
                    (Vector256<ushort> u0, Vector256<ushort> u1) = Vector256.Widen(
                        ChromaUpsampler.Interpolate256(ref Unsafe.Add(ref nearC1Base, x), ref Unsafe.Add(ref farC1Base, x)));

                    (Vector256<ushort> v0, Vector256<ushort> v1) = Vector256.Widen(
                        ChromaUpsampler.Interpolate256(ref Unsafe.Add(ref nearC2Base, x), ref Unsafe.Add(ref farC2Base, x)));

                    TOperator.ConvertToRgb(ref y0, ref u0, ref v0);
                    TOperator.ConvertToRgb(ref y1, ref u1, ref v1);
                    Vector256.Narrow(y0, y1).StoreUnsafe(ref redBase, pixel);
                    Vector256.Narrow(u0, u1).StoreUnsafe(ref greenBase, pixel);
                    Vector256.Narrow(v0, v1).StoreUnsafe(ref blueBase, pixel);
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                for (; x + (uint)Vector128<ushort>.Count <= lastPair; x += (uint)Vector128<ushort>.Count)
                {
                    nuint pixel = (2 * x) + 1;
                    (Vector128<ushort> y0, Vector128<ushort> y1) = Vector128.Widen(Vector128.LoadUnsafe(ref c0Base, pixel));
                    (Vector128<ushort> u0, Vector128<ushort> u1) = Vector128.Widen(
                        ChromaUpsampler.Interpolate128(ref Unsafe.Add(ref nearC1Base, x), ref Unsafe.Add(ref farC1Base, x)));

                    (Vector128<ushort> v0, Vector128<ushort> v1) = Vector128.Widen(
                        ChromaUpsampler.Interpolate128(ref Unsafe.Add(ref nearC2Base, x), ref Unsafe.Add(ref farC2Base, x)));

                    TOperator.ConvertToRgb(ref y0, ref u0, ref v0);
                    TOperator.ConvertToRgb(ref y1, ref u1, ref v1);
                    Vector128.Narrow(y0, y1).StoreUnsafe(ref redBase, pixel);
                    Vector128.Narrow(u0, u1).StoreUnsafe(ref greenBase, pixel);
                    Vector128.Narrow(v0, v1).StoreUnsafe(ref blueBase, pixel);
                }
            }

            // Finish the remaining chroma pairs, or the whole row when hardware acceleration is unavailable.
            for (; x < lastPair; x++)
            {
                ChromaUpsampler.Interpolate(
                    Unsafe.Add(ref nearC1Base, x),
                    Unsafe.Add(ref nearC1Base, x + 1),
                    Unsafe.Add(ref farC1Base, x),
                    Unsafe.Add(ref farC1Base, x + 1),
                    out int oddC1,
                    out int evenC1);

                ChromaUpsampler.Interpolate(
                    Unsafe.Add(ref nearC2Base, x),
                    Unsafe.Add(ref nearC2Base, x + 1),
                    Unsafe.Add(ref farC2Base, x),
                    Unsafe.Add(ref farC2Base, x + 1),
                    out int oddC2,
                    out int evenC2);

                nuint pixel = (2 * x) + 1;
                ConvertPixel(Unsafe.Add(ref c0Base, pixel), oddC1, oddC2, ref redBase, ref greenBase, ref blueBase, pixel);
                ConvertPixel(Unsafe.Add(ref c0Base, pixel + 1), evenC1, evenC2, ref redBase, ref greenBase, ref blueBase, pixel + 1);
            }

            // An even width has a last pixel with no chroma neighbor on its right.
            if ((length & 1) == 0)
            {
                nuint pixel = (uint)length - 1;
                ConvertPixel(
                    Unsafe.Add(ref c0Base, pixel),
                    ChromaUpsampler.Edge(Unsafe.Add(ref nearC1Base, lastPair), Unsafe.Add(ref farC1Base, lastPair)),
                    ChromaUpsampler.Edge(Unsafe.Add(ref nearC2Base, lastPair), Unsafe.Add(ref farC2Base, lastPair)),
                    ref redBase,
                    ref greenBase,
                    ref blueBase,
                    pixel);
            }
        }

        /// <summary>
        /// Converts one full-resolution native sample to red, green and blue codes.
        /// </summary>
        /// <param name="c0">The first native component.</param>
        /// <param name="c1">The second native component.</param>
        /// <param name="c2">The third native component.</param>
        /// <param name="red">The first red code of the row.</param>
        /// <param name="green">The first green code of the row.</param>
        /// <param name="blue">The first blue code of the row.</param>
        /// <param name="pixel">The pixel index.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ConvertPixel(int c0, int c1, int c2, ref byte red, ref byte green, ref byte blue, nuint pixel)
        {
            TOperator.ConvertToRgb(ref c0, ref c1, ref c2);
            Unsafe.Add(ref red, pixel) = (byte)c0;
            Unsafe.Add(ref green, pixel) = (byte)c1;
            Unsafe.Add(ref blue, pixel) = (byte)c2;
        }

        /// <summary>
        /// Converts one BGRA pixel to luma.
        /// </summary>
        /// <param name="pixel">The BGRA pixel read as a uint.</param>
        /// <returns>The luma code.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte ConvertLuma(uint pixel)
        {
            // Pixel codes have no fractional bits. Static binding and inlining let the JIT discard unused chroma work.
            TOperator.ConvertFromRgb((byte)(pixel >> 16), (byte)(pixel >> 8), (byte)pixel, 0, out int luma, out _, out _);
            return (byte)luma;
        }

        /// <summary>
        /// Converts sixteen BGRA pixels to luma.
        /// </summary>
        /// <param name="pixels">Sixteen BGRA pixels, one in each uint lane.</param>
        /// <param name="destination">The first of sixteen luma bytes.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ConvertLuma(Vector512<uint> pixels, ref byte destination)
        {
            // A shift moves each channel to bits 0..7 of its lane, and the mask removes the channels above it.
            Vector512<uint> mask = Vector512.Create((uint)byte.MaxValue);
            Vector512<int> red = ((pixels >> 16) & mask).AsInt32();
            Vector512<int> green = ((pixels >> 8) & mask).AsInt32();
            Vector512<int> blue = (pixels & mask).AsInt32();
            TOperator.ConvertFromRgb(red, green, blue, 0, out Vector512<int> luma, out _, out _);
            StoreConvertedSamples(luma, ref destination);
        }

        /// <summary>
        /// Converts eight BGRA pixels to luma.
        /// </summary>
        /// <param name="pixels">Eight BGRA pixels, one in each uint lane.</param>
        /// <param name="destination">The first of eight luma bytes.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ConvertLuma(Vector256<uint> pixels, ref byte destination)
        {
            // A shift moves each channel to bits 0..7 of its lane, and the mask removes the channels above it.
            Vector256<uint> mask = Vector256.Create((uint)byte.MaxValue);
            Vector256<int> red = ((pixels >> 16) & mask).AsInt32();
            Vector256<int> green = ((pixels >> 8) & mask).AsInt32();
            Vector256<int> blue = (pixels & mask).AsInt32();
            TOperator.ConvertFromRgb(red, green, blue, 0, out Vector256<int> luma, out _, out _);
            StoreConvertedSamples(luma, ref destination);
        }

        /// <summary>
        /// Converts four BGRA pixels to luma.
        /// </summary>
        /// <param name="pixels">Four BGRA pixels, one in each uint lane.</param>
        /// <param name="destination">The first of four luma bytes.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ConvertLuma(Vector128<uint> pixels, ref byte destination)
        {
            // A shift moves each channel to bits 0..7 of its lane, and the mask removes the channels above it.
            Vector128<uint> mask = Vector128.Create((uint)byte.MaxValue);
            Vector128<int> red = ((pixels >> 16) & mask).AsInt32();
            Vector128<int> green = ((pixels >> 8) & mask).AsInt32();
            Vector128<int> blue = (pixels & mask).AsInt32();
            TOperator.ConvertFromRgb(red, green, blue, 0, out Vector128<int> luma, out _, out _);
            StoreConvertedSamples(luma, ref destination);
        }

        /// <summary>
        /// Converts sixteen resampled RGB samples to U and V.
        /// </summary>
        /// <param name="first">Samples 0 to 7. Each ulong holds the red, green, blue and alpha words of one sample.</param>
        /// <param name="second">Samples 8 to 15, with the same layout.</param>
        /// <param name="u">The first of sixteen U bytes.</param>
        /// <param name="v">The first of sixteen V bytes.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ConvertChroma(Vector512<ulong> first, Vector512<ulong> second, ref byte u, ref byte v)
        {
            // Shift each channel into the low word, then narrow in sample order. The mask removes the other words.
            Vector512<uint> mask = Vector512.Create(0xFFFFU);
            Vector512<int> red = (Vector512.Narrow(first, second) & mask).AsInt32();
            Vector512<int> green = (Vector512.Narrow(first >> 16, second >> 16) & mask).AsInt32();
            Vector512<int> blue = (Vector512.Narrow(first >> 32, second >> 32) & mask).AsInt32();

            // Resampling retains two fractional bits. Static binding and inlining let the JIT discard unused luma work.
            TOperator.ConvertFromRgb(red, green, blue, 2, out _, out Vector512<int> uValues, out Vector512<int> vValues);
            StoreConvertedSamples(uValues, ref u);
            StoreConvertedSamples(vValues, ref v);
        }

        /// <summary>
        /// Converts eight resampled RGB samples to U and V.
        /// </summary>
        /// <param name="first">Samples 0 to 3. Each ulong holds the red, green, blue and alpha words of one sample.</param>
        /// <param name="second">Samples 4 to 7, with the same layout.</param>
        /// <param name="u">The first of eight U bytes.</param>
        /// <param name="v">The first of eight V bytes.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ConvertChroma(Vector256<ulong> first, Vector256<ulong> second, ref byte u, ref byte v)
        {
            // Shift each channel into the low word, then narrow in sample order. The mask removes the other words.
            Vector256<uint> mask = Vector256.Create(0xFFFFU);
            Vector256<int> red = (Vector256.Narrow(first, second) & mask).AsInt32();
            Vector256<int> green = (Vector256.Narrow(first >> 16, second >> 16) & mask).AsInt32();
            Vector256<int> blue = (Vector256.Narrow(first >> 32, second >> 32) & mask).AsInt32();

            // Resampling retains two fractional bits. Static binding and inlining let the JIT discard unused luma work.
            TOperator.ConvertFromRgb(red, green, blue, 2, out _, out Vector256<int> uValues, out Vector256<int> vValues);
            StoreConvertedSamples(uValues, ref u);
            StoreConvertedSamples(vValues, ref v);
        }

        /// <summary>
        /// Converts four resampled RGB samples to U and V.
        /// </summary>
        /// <param name="first">Samples 0 and 1. Each ulong holds the red, green, blue and alpha words of one sample.</param>
        /// <param name="second">Samples 2 and 3, with the same layout.</param>
        /// <param name="u">The first of four U bytes.</param>
        /// <param name="v">The first of four V bytes.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ConvertChroma(Vector128<ulong> first, Vector128<ulong> second, ref byte u, ref byte v)
        {
            // Shift each channel into the low word, then narrow in sample order. The mask removes the other words.
            Vector128<uint> mask = Vector128.Create(0xFFFFU);
            Vector128<int> red = (Vector128.Narrow(first, second) & mask).AsInt32();
            Vector128<int> green = (Vector128.Narrow(first >> 16, second >> 16) & mask).AsInt32();
            Vector128<int> blue = (Vector128.Narrow(first >> 32, second >> 32) & mask).AsInt32();

            // Resampling retains two fractional bits. Static binding and inlining let the JIT discard unused luma work.
            TOperator.ConvertFromRgb(red, green, blue, 2, out _, out Vector128<int> uValues, out Vector128<int> vValues);
            StoreConvertedSamples(uValues, ref u);
            StoreConvertedSamples(vValues, ref v);
        }

        /// <summary>
        /// Stores sixteen byte-range channel codes in their original sample order.
        /// </summary>
        /// <param name="values">The converted channel values, each in the range 0..255.</param>
        /// <param name="destination">The first of sixteen output bytes.</param>
        private static void StoreConvertedSamples(Vector512<int> values, ref byte destination)
        {
            // Reuse the decoder's exact sixteen-sample narrowing; all values already fit in a byte.
            Narrow(values).StoreUnsafe(ref destination);
        }

        /// <summary>
        /// Stores eight byte-range channel codes in their original sample order.
        /// </summary>
        /// <param name="values">The converted channel values, each in the range 0..255.</param>
        /// <param name="destination">The first of eight output bytes.</param>
        private static void StoreConvertedSamples(Vector256<int> values, ref byte destination)
        {
            Vector128<ushort> words = Vector128.Narrow(values.GetLower().AsUInt32(), values.GetUpper().AsUInt32());
            Vector128<byte> bytes = Vector128.Narrow(words, Vector128<ushort>.Zero);

            // Only the low eight bytes contain samples; an eight-byte store cannot overwrite the following row data.
            Unsafe.WriteUnaligned(ref destination, bytes.AsUInt64().ToScalar());
        }

        /// <summary>
        /// Stores four byte-range channel codes in their original sample order.
        /// </summary>
        /// <param name="values">The converted channel values, each in the range 0..255.</param>
        /// <param name="destination">The first of four output bytes.</param>
        private static void StoreConvertedSamples(Vector128<int> values, ref byte destination)
        {
            Vector128<ushort> words = Vector128.Narrow(values.AsUInt32(), Vector128<uint>.Zero);
            Vector128<byte> bytes = Vector128.Narrow(words, Vector128<ushort>.Zero);

            // Narrowing places the four samples in the low word. Store exactly those four bytes.
            Unsafe.WriteUnaligned(ref destination, bytes.AsUInt32().ToScalar());
        }

        /// <summary>
        /// Loads exactly sixteen byte codes into sixteen integer lanes.
        /// </summary>
        /// <param name="source">The first source byte; the caller supplies all samples required by this load.</param>
        /// <returns>The loaded byte codes widened into consecutive lanes.</returns>
        private static Vector512<int> Load16(ref byte source)
        {
            Vector128<byte> bytes = Unsafe.ReadUnaligned<Vector128<byte>>(ref source);
            (Vector128<ushort> lower, Vector128<ushort> upper) = Vector128.Widen(bytes);

            // Byte codes are at most 255, so their widened words remain positive when interpreted as signed for this helper.
            return Vector512.Create(Vector256_.Widen(lower.AsInt16()), Vector256_.Widen(upper.AsInt16()));
        }

        /// <summary>
        /// Loads exactly eight byte codes into eight integer lanes.
        /// </summary>
        /// <param name="source">The first source byte; the caller supplies all samples required by this load.</param>
        /// <returns>The loaded byte codes widened into consecutive lanes.</returns>
        private static Vector256<int> Load8(ref byte source)
        {
            Vector128<byte> bytes = Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(ref source)).AsByte();
            (Vector128<ushort> lower, _) = Vector128.Widen(bytes);

            // The widened byte codes are 0..255, so the signed word conversion preserves their values.
            return Vector256_.Widen(lower.AsInt16());
        }

        /// <summary>
        /// Loads exactly four byte codes into four integer lanes.
        /// </summary>
        /// <param name="source">The first source byte; the caller supplies all samples required by this load.</param>
        /// <returns>The loaded byte codes widened into consecutive lanes.</returns>
        private static Vector128<int> Load4(ref byte source)
        {
            Vector128<byte> bytes = Vector128.CreateScalar(Unsafe.ReadUnaligned<uint>(ref source)).AsByte();
            (Vector128<ushort> lower, _) = Vector128.Widen(bytes);
            (Vector128<uint> result, _) = Vector128.Widen(lower);
            return result.AsInt32();
        }

        /// <summary>
        /// Narrows sixteen clipped integer codes without changing their values.
        /// </summary>
        /// <param name="value">Sixteen consecutive channel codes, each in the range 0..255.</param>
        /// <returns>The sixteen channel codes as bytes, in their original order.</returns>
        private static Vector128<byte> Narrow(Vector512<int> value)
        {
            // The color operator already bounds each code to 0..255. Narrowing removes only zero upper bits and preserves group order.
            Vector256<short> halves = Vector256.Narrow(value.GetLower(), value.GetUpper());

            return Vector128.Narrow(halves.GetLower().AsUInt16(), halves.GetUpper().AsUInt16());
        }
    }
}
