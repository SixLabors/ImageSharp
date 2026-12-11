// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp;

/// <content>
/// Contains the hardware-intrinsic byte and floating-point conversion kernels.
/// </content>
internal static partial class SimdUtils
{
    /// <content>
    /// Converts bytes to normalized floats and scaled floats to saturated bytes with explicit vector widths.
    /// </content>
    public static partial class HwIntrinsics
    {
        /// <summary>
        /// Count the number of leading zero bits in a mask.
        /// Similar in behavior to the x86 instruction LZCNT.
        /// </summary>
        /// <param name="value">The value.</param>
        /// <returns>The number of leading zero bits, in the range 0 to 16. The result is 16 when the value is zero.</returns>
        public static ushort LeadingZeroCount(ushort value)
            => (ushort)(BitOperations.LeadingZeroCount(value) - 16);

        /// <summary>
        /// Count the number of trailing zero bits in an integer value.
        /// Similar in behavior to the x86 instruction TZCNT.
        /// </summary>
        /// <param name="value">The value.</param>
        /// <returns>The number of trailing zero bits, in the range 0 to 16. The result is 16 when the value is zero.</returns>
        public static ushort TrailingZeroCount(ushort value)
            => (ushort)(BitOperations.TrailingZeroCount(value << 16) - 16);

        /// <summary>
        /// <see cref="ByteToNormalizedFloat"/> as many elements as possible, slicing them down (keeping the remainder).
        /// </summary>
        /// <param name="source">The source buffer.</param>
        /// <param name="destination">The destination buffer.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public static void ByteToNormalizedFloatReduce(
            ref ReadOnlySpan<byte> source,
            ref Span<float> destination)
            => ByteToNormalizedFloatReduce<PixelFormats.PixelOperations.NoAlphaOperator>(ref source, ref destination);

        /// <summary>
        /// <see cref="ByteToNormalizedFloat{TAlpha}"/> as many elements as possible, slicing them down (keeping the remainder).
        /// </summary>
        /// <typeparam name="TAlpha">The alpha step that the conversion applies before each store.</typeparam>
        /// <param name="source">The source buffer.</param>
        /// <param name="destination">The destination buffer.</param>
        public static void ByteToNormalizedFloatReduce<TAlpha>(
            ref ReadOnlySpan<byte> source,
            ref Span<float> destination)
            where TAlpha : struct, PixelFormats.PixelOperations.IAlphaOperator
        {
            DebugGuard.IsTrue(source.Length == destination.Length, nameof(source), "Input spans must be of same length!");

            if (Vector128.IsHardwareAccelerated)
            {
                // The vector code converts whole RGBA pixels, so only the last 0 to 3 bytes stay for the scalar remainder.
                int adjustedCount = source.Length - Numerics.ModuloP2(source.Length, 4);

                if (adjustedCount > 0)
                {
                    ByteToNormalizedFloat<TAlpha>(source[..adjustedCount], destination[..adjustedCount]);

                    source = source[adjustedCount..];
                    destination = destination[adjustedCount..];
                }
            }
        }

        /// <summary>
        /// Implementation <see cref="SimdUtils.ByteToNormalizedFloat"/>, which is faster on new RyuJIT runtime.
        /// </summary>
        /// <param name="source">The source buffer.</param>
        /// <param name="destination">The destination buffer.</param>
        /// <remarks>
        /// Implementation is based on MagicScaler code:
        /// https://github.com/saucecontrol/PhotoSauce/blob/b5811908041200488aa18fdfd17df5fc457415dc/src/MagicScaler/Magic/Processors/ConvertersFloat.cs#L80-L182
        /// </remarks>
        public static void ByteToNormalizedFloat(
            ReadOnlySpan<byte> source,
            Span<float> destination)
            => ByteToNormalizedFloat<PixelFormats.PixelOperations.NoAlphaOperator>(source, destination);

        /// <summary>
        /// Converts bytes to floats in [0, 1], and applies <typeparamref name="TAlpha"/> to the floats before each store.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The widest accelerated width converts first. Each narrower width then converts the bytes that remain, and a last step
        /// converts the last 1 to 3 pixels with 4 bytes each. Thus, a short row or the end of a row does not use scalar code.
        /// Each step uses <c>DivideByReciprocalParts</c>, which gives the scalar <c>byte / 255F</c>, so a byte gives the same float
        /// at each width.
        /// </para>
        /// <para>
        /// Each step converts a multiple of 4 bytes and starts at a multiple of 4, so each float vector holds whole RGBA groups.
        /// Thus, an alpha step that reads RGBA groups is valid for RGBA pixel data.
        /// </para>
        /// <para>
        /// The destination can overlap the end of the source: <c>Rgba32CompatiblePixelOperations{TPixel}.Unpack</c> puts the bytes
        /// in the last part of the destination. This overlap is safe because each step loads its bytes before it stores its floats, and
        /// the steps move forward. Thus, a step does not overwrite bytes that a later step must read.
        /// </para>
        /// <para>
        /// Marked <see cref="MethodImplOptions.NoInlining"/> so Dynamic PGO compiles this SIMD dispatcher with its own
        /// inline budget instead of inlining it into thin wrappers and starving inner AVX-512/AVX2 calls.
        /// </para>
        /// </remarks>
        /// <typeparam name="TAlpha">The alpha step that the conversion applies before each store.</typeparam>
        /// <param name="source">The source buffer. Its length is a multiple of 4.</param>
        /// <param name="destination">The destination buffer.</param>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ByteToNormalizedFloat<TAlpha>(
            ReadOnlySpan<byte> source,
            Span<float> destination)
            where TAlpha : struct, PixelFormats.PixelOperations.IAlphaOperator
        {
            DebugVerifySpanInput(source, destination, 4);

            if (Vector512.IsHardwareAccelerated)
            {
                nuint n = destination.Vector512Count<byte>();

                ref byte sourceBase = ref MemoryMarshal.GetReference(source);
                ref Vector512<float> destinationBase = ref Unsafe.As<float, Vector512<float>>(ref MemoryMarshal.GetReference(destination));
                Vector512<float> high = Vector512.Create(Numerics.ByteReciprocalHigh);
                Vector512<float> low = Vector512.Create(Numerics.ByteReciprocalLow);

                for (nuint i = 0; i < n; i++)
                {
                    nuint si = (uint)Vector512<byte>.Count * i;

                    // Each 16-byte group widens to sixteen 32-bit lanes.
                    Vector512<int> i0 = Vector512_.Widen(Vector128.LoadUnsafe(ref sourceBase, si));
                    Vector512<int> i1 = Vector512_.Widen(Vector128.LoadUnsafe(ref sourceBase, si + (nuint)Vector512<int>.Count));
                    Vector512<int> i2 = Vector512_.Widen(Vector128.LoadUnsafe(ref sourceBase, si + (nuint)(Vector512<int>.Count * 2)));
                    Vector512<int> i3 = Vector512_.Widen(Vector128.LoadUnsafe(ref sourceBase, si + (nuint)(Vector512<int>.Count * 3)));

                    // The two-part reciprocal gives the same float as the scalar byte / 255F, without a vector division.
                    Vector512<float> f0 = Vector512_.DivideByReciprocalParts(Vector512.ConvertToSingle(i0), high, low);
                    Vector512<float> f1 = Vector512_.DivideByReciprocalParts(Vector512.ConvertToSingle(i1), high, low);
                    Vector512<float> f2 = Vector512_.DivideByReciprocalParts(Vector512.ConvertToSingle(i2), high, low);
                    Vector512<float> f3 = Vector512_.DivideByReciprocalParts(Vector512.ConvertToSingle(i3), high, low);

                    ref Vector512<float> d = ref Unsafe.Add(ref destinationBase, i * 4);

                    // The alpha step runs in registers, so an associated conversion needs no second pass.
                    d = TAlpha.Apply(f0);
                    Unsafe.Add(ref d, 1U) = TAlpha.Apply(f1);
                    Unsafe.Add(ref d, 2U) = TAlpha.Apply(f2);
                    Unsafe.Add(ref d, 3U) = TAlpha.Apply(f3);
                }

                // The narrower widths convert the rest.
                int converted = (int)(n * (uint)Vector512<byte>.Count);
                source = source[converted..];
                destination = destination[converted..];
            }

            if (Vector256.IsHardwareAccelerated)
            {
                // This loop is the main loop when 512-bit vectors are not accelerated. After the 512-bit loop, it runs at most once.
                nuint n = destination.Vector256Count<byte>();

                ref byte sourceBase = ref MemoryMarshal.GetReference(source);
                ref Vector256<float> destinationBase = ref Unsafe.As<float, Vector256<float>>(ref MemoryMarshal.GetReference(destination));
                Vector256<float> high = Vector256.Create(Numerics.ByteReciprocalHigh);
                Vector256<float> low = Vector256.Create(Numerics.ByteReciprocalLow);
                Vector256<float> divisor = Vector256.Create(Numerics.ByteMaximum);

                for (nuint i = 0; i < n; i++)
                {
                    nuint si = (uint)Vector256<byte>.Count * i;

                    // Each 8-byte group widens to eight 32-bit lanes. The 8-byte loads do not read past the source.
                    Vector256<int> i0 = Vector256_.Widen(Vector64.LoadUnsafe(ref sourceBase, si));
                    Vector256<int> i1 = Vector256_.Widen(Vector64.LoadUnsafe(ref sourceBase, si + (nuint)Vector256<int>.Count));
                    Vector256<int> i2 = Vector256_.Widen(Vector64.LoadUnsafe(ref sourceBase, si + (nuint)(Vector256<int>.Count * 2)));
                    Vector256<int> i3 = Vector256_.Widen(Vector64.LoadUnsafe(ref sourceBase, si + (nuint)(Vector256<int>.Count * 3)));

                    Vector256<float> f0 = Vector256_.DivideByReciprocalParts(Vector256.ConvertToSingle(i0), divisor, high, low);
                    Vector256<float> f1 = Vector256_.DivideByReciprocalParts(Vector256.ConvertToSingle(i1), divisor, high, low);
                    Vector256<float> f2 = Vector256_.DivideByReciprocalParts(Vector256.ConvertToSingle(i2), divisor, high, low);
                    Vector256<float> f3 = Vector256_.DivideByReciprocalParts(Vector256.ConvertToSingle(i3), divisor, high, low);

                    ref Vector256<float> d = ref Unsafe.Add(ref destinationBase, i * 4);

                    // The alpha step runs in registers, so an associated conversion needs no second pass.
                    d = TAlpha.Apply(f0);
                    Unsafe.Add(ref d, 1U) = TAlpha.Apply(f1);
                    Unsafe.Add(ref d, 2U) = TAlpha.Apply(f2);
                    Unsafe.Add(ref d, 3U) = TAlpha.Apply(f3);
                }

                // The narrower widths convert the rest.
                int converted = (int)(n * (uint)Vector256<byte>.Count);
                source = source[converted..];
                destination = destination[converted..];
            }

            if (Vector128.IsHardwareAccelerated)
            {
                // This loop is the main loop when wider vectors are not accelerated. After a wider loop, it runs at most once.
                nuint n = destination.Vector128Count<byte>();

                ref byte sourceBase = ref MemoryMarshal.GetReference(source);
                ref Vector128<float> destinationBase = ref Unsafe.As<float, Vector128<float>>(ref MemoryMarshal.GetReference(destination));

                Vector128<float> high = Vector128.Create(Numerics.ByteReciprocalHigh);
                Vector128<float> low = Vector128.Create(Numerics.ByteReciprocalLow);
                Vector128<float> divisor = Vector128.Create(Numerics.ByteMaximum);

                for (nuint i = 0; i < n; i++)
                {
                    nuint si = (uint)Vector128<byte>.Count * i;

                    // The 16 bytes widen to four vectors of four 32-bit lanes.
                    Vector128_.Widen(
                        Vector128.LoadUnsafe(ref sourceBase, si),
                        out Vector128<int> i0,
                        out Vector128<int> i1,
                        out Vector128<int> i2,
                        out Vector128<int> i3);

                    Vector128<float> f0 = Vector128_.DivideByReciprocalParts(Vector128.ConvertToSingle(i0), divisor, high, low);
                    Vector128<float> f1 = Vector128_.DivideByReciprocalParts(Vector128.ConvertToSingle(i1), divisor, high, low);
                    Vector128<float> f2 = Vector128_.DivideByReciprocalParts(Vector128.ConvertToSingle(i2), divisor, high, low);
                    Vector128<float> f3 = Vector128_.DivideByReciprocalParts(Vector128.ConvertToSingle(i3), divisor, high, low);

                    ref Vector128<float> d = ref Unsafe.Add(ref destinationBase, i * 4);

                    // The alpha step runs in registers, so an associated conversion needs no second pass.
                    d = TAlpha.Apply(f0);
                    Unsafe.Add(ref d, 1U) = TAlpha.Apply(f1);
                    Unsafe.Add(ref d, 2U) = TAlpha.Apply(f2);
                    Unsafe.Add(ref d, 3U) = TAlpha.Apply(f3);
                }

                // These steps convert the last 1 to 3 pixels. Each step converts the 4 bytes of one pixel to one float vector.
                // The steps start after the 4 * n float vectors of the loop above.
                nuint end = destination.Length.Vector128Count<float>();

                for (nuint i = n * 4; i < end; i++)
                {
                    // The 4 bytes go into the low lane. Two widen operations give four 32-bit lanes. The values are less than 256,
                    // so the signed conversion is exact.
                    Vector128<byte> bytes = Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref sourceBase, i * 4))).AsByte();
                    Vector128<int> codes = Vector128.WidenLower(Vector128.WidenLower(bytes)).AsInt32();
                    Vector128<float> f = Vector128_.DivideByReciprocalParts(Vector128.ConvertToSingle(codes), divisor, high, low);

                    Unsafe.Add(ref destinationBase, i) = TAlpha.Apply(f);
                }
            }
        }

        /// <summary>
        /// <see cref="NormalizedFloatToByteSaturate"/> as many elements as possible, slicing them down (keeping the remainder).
        /// </summary>
        /// <param name="source">The source buffer.</param>
        /// <param name="destination">The destination buffer.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public static void NormalizedFloatToByteSaturateReduce(
            ref ReadOnlySpan<float> source,
            ref Span<byte> destination)
            => FloatToByteSaturateReduce(ref source, ref destination, byte.MaxValue);

        /// <summary>
        /// Converts as many scaled floating-point values as possible to bytes and retains the unconverted remainder.
        /// </summary>
        /// <param name="source">The source buffer.</param>
        /// <param name="destination">The destination buffer.</param>
        /// <param name="scaleFactor">The factor applied before conversion.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public static void FloatToByteSaturateReduce(
            ref ReadOnlySpan<float> source,
            ref Span<byte> destination,
            float scaleFactor)
            => FloatToByteSaturateReduce<PixelFormats.PixelOperations.NoAlphaOperator>(ref source, ref destination, scaleFactor);

        /// <summary>
        /// Converts as many scaled floating-point values as possible to bytes with <see cref="FloatToByteSaturate{TAlpha}"/>,
        /// and retains the unconverted remainder.
        /// </summary>
        /// <typeparam name="TAlpha">The alpha step that the conversion applies before the scale.</typeparam>
        /// <param name="source">The source buffer.</param>
        /// <param name="destination">The destination buffer.</param>
        /// <param name="scaleFactor">The factor applied before conversion.</param>
        public static void FloatToByteSaturateReduce<TAlpha>(
            ref ReadOnlySpan<float> source,
            ref Span<byte> destination,
            float scaleFactor)
            where TAlpha : struct, PixelFormats.PixelOperations.IAlphaOperator
        {
            DebugGuard.IsTrue(source.Length == destination.Length, nameof(source), "Input spans must be of same length!");

            if (Vector128.IsHardwareAccelerated)
            {
                // The vector code converts whole RGBA pixels, so only the last 0 to 3 floats stay for the scalar remainder.
                int adjustedCount = source.Length - Numerics.ModuloP2(source.Length, 4);

                if (adjustedCount > 0)
                {
                    FloatToByteSaturate<TAlpha>(
                        source[..adjustedCount],
                        destination[..adjustedCount],
                        scaleFactor);

                    source = source[adjustedCount..];
                    destination = destination[adjustedCount..];
                }
            }
        }

        /// <summary>
        /// Implementation of <see cref="SimdUtils.NormalizedFloatToByteSaturate"/>, which is faster on new .NET runtime.
        /// </summary>
        /// <param name="source">The source buffer.</param>
        /// <param name="destination">The destination buffer.</param>
        /// <remarks>
        /// Implementation is based on MagicScaler code:
        /// https://github.com/saucecontrol/PhotoSauce/blob/b5811908041200488aa18fdfd17df5fc457415dc/src/MagicScaler/Magic/Processors/ConvertersFloat.cs#L541-L622
        /// </remarks>
        public static void NormalizedFloatToByteSaturate(
            ReadOnlySpan<float> source,
            Span<byte> destination)
            => FloatToByteSaturate(source, destination, byte.MaxValue);

        /// <summary>
        /// Converts scaled floating-point values to bytes.
        /// Each byte is the scaled value rounded to the nearest integer, with ties to even, and saturated to [0, 255].
        /// </summary>
        /// <param name="source">The source buffer. Its length is a multiple of 4.</param>
        /// <param name="destination">The destination buffer.</param>
        /// <param name="scaleFactor">The factor applied before conversion.</param>
        public static void FloatToByteSaturate(
            ReadOnlySpan<float> source,
            Span<byte> destination,
            float scaleFactor)
            => FloatToByteSaturate<PixelFormats.PixelOperations.NoAlphaOperator>(source, destination, scaleFactor);

        /// <summary>
        /// Converts scaled floating-point values to bytes, and applies <typeparamref name="TAlpha"/> to the floats before the
        /// scale. Each byte is the scaled value rounded to the nearest integer, with ties to even, and saturated to [0, 255].
        /// </summary>
        /// <remarks>
        /// <para>
        /// The widest accelerated width converts first. Each narrower width then converts the floats that remain, and a last step
        /// converts the last 1 to 3 pixels with 4 floats each. Thus, a short row or the end of a row does not use scalar code.
        /// All steps use the vector overloads of <c>FloatToByteSaturate</c>, so a float gives the same byte at each width.
        /// </para>
        /// <para>
        /// Each step converts a multiple of 4 floats and starts at a multiple of 4, so each float vector holds whole RGBA groups.
        /// Thus, an alpha step that reads RGBA groups is valid for RGBA pixel data.
        /// </para>
        /// <para>
        /// The destination can overlap the start of the source: for three-byte formats,
        /// <c>Rgba32CompatiblePixelOperations{TPixel}.Pack</c> writes the bytes at the start of the source buffer. This overlap is safe
        /// because each step loads its floats before it stores its bytes, and the steps move forward. Thus, a step does not
        /// overwrite floats that a later step must read.
        /// </para>
        /// <para>
        /// Marked <see cref="MethodImplOptions.NoInlining"/> so Dynamic PGO compiles this SIMD dispatcher with its own
        /// inline budget instead of inlining it into thin wrappers and starving inner AVX-512/AVX2 calls.
        /// </para>
        /// </remarks>
        /// <typeparam name="TAlpha">The alpha step that the conversion applies before the scale.</typeparam>
        /// <param name="source">The source buffer. Its length is a multiple of 4.</param>
        /// <param name="destination">The destination buffer.</param>
        /// <param name="scaleFactor">The factor applied before conversion.</param>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void FloatToByteSaturate<TAlpha>(
            ReadOnlySpan<float> source,
            Span<byte> destination,
            float scaleFactor)
            where TAlpha : struct, PixelFormats.PixelOperations.IAlphaOperator
        {
            DebugVerifySpanInput(source, destination, 4);

            // The source can hold infinity, NaN, or values outside the int range. The clamp maps NaN to 0 and the
            // other values into [0, 255 / scaleFactor]. Then all values are finite. The vector conversion requires finite values.
            if (Vector512.IsHardwareAccelerated)
            {
                nuint n = destination.Vector512Count<byte>();

                ref Vector512<float> sourceBase = ref Unsafe.As<float, Vector512<float>>(ref MemoryMarshal.GetReference(source));
                ref Vector512<byte> destinationBase = ref Unsafe.As<byte, Vector512<byte>>(ref MemoryMarshal.GetReference(destination));

                Vector512<float> scale = Vector512.Create(scaleFactor);
                Vector512<float> upperBound = Vector512.Create(byte.MaxValue / scaleFactor);

                for (nuint i = 0; i < n; i++)
                {
                    // Four float vectors give the 64 bytes of one destination vector.
                    ref Vector512<float> s = ref Unsafe.Add(ref sourceBase, i * 4);
                    Unsafe.Add(ref destinationBase, i) = FloatToByteSaturate(
                        ColorNumerics.ClampToFinite(TAlpha.Apply(s), Vector512<float>.Zero, upperBound),
                        ColorNumerics.ClampToFinite(TAlpha.Apply(Unsafe.Add(ref s, 1U)), Vector512<float>.Zero, upperBound),
                        ColorNumerics.ClampToFinite(TAlpha.Apply(Unsafe.Add(ref s, 2U)), Vector512<float>.Zero, upperBound),
                        ColorNumerics.ClampToFinite(TAlpha.Apply(Unsafe.Add(ref s, 3U)), Vector512<float>.Zero, upperBound),
                        scale);
                }

                // The narrower widths convert the rest.
                int converted = (int)(n * (uint)Vector512<byte>.Count);
                source = source[converted..];
                destination = destination[converted..];
            }

            if (Vector256.IsHardwareAccelerated)
            {
                // This loop is the main loop when 512-bit vectors are not accelerated. After the 512-bit loop, it runs at most once.
                nuint n = destination.Vector256Count<byte>();

                ref Vector256<float> sourceBase = ref Unsafe.As<float, Vector256<float>>(ref MemoryMarshal.GetReference(source));
                ref Vector256<byte> destinationBase = ref Unsafe.As<byte, Vector256<byte>>(ref MemoryMarshal.GetReference(destination));

                Vector256<float> scale = Vector256.Create(scaleFactor);
                Vector256<float> upperBound = Vector256.Create(byte.MaxValue / scaleFactor);

                for (nuint i = 0; i < n; i++)
                {
                    // Four float vectors give the 32 bytes of one destination vector.
                    ref Vector256<float> s = ref Unsafe.Add(ref sourceBase, i * 4);
                    Unsafe.Add(ref destinationBase, i) = FloatToByteSaturate(
                        ColorNumerics.ClampToFinite(TAlpha.Apply(s), Vector256<float>.Zero, upperBound),
                        ColorNumerics.ClampToFinite(TAlpha.Apply(Unsafe.Add(ref s, 1U)), Vector256<float>.Zero, upperBound),
                        ColorNumerics.ClampToFinite(TAlpha.Apply(Unsafe.Add(ref s, 2U)), Vector256<float>.Zero, upperBound),
                        ColorNumerics.ClampToFinite(TAlpha.Apply(Unsafe.Add(ref s, 3U)), Vector256<float>.Zero, upperBound),
                        scale);
                }

                // The narrower widths convert the rest.
                int converted = (int)(n * (uint)Vector256<byte>.Count);
                source = source[converted..];
                destination = destination[converted..];
            }

            if (Vector128.IsHardwareAccelerated)
            {
                // This loop is the main loop when wider vectors are not accelerated. After a wider loop, it runs at most once.
                nuint n = destination.Vector128Count<byte>();

                ref Vector128<float> sourceBase = ref Unsafe.As<float, Vector128<float>>(ref MemoryMarshal.GetReference(source));
                ref Vector128<byte> destinationBase = ref Unsafe.As<byte, Vector128<byte>>(ref MemoryMarshal.GetReference(destination));

                Vector128<float> scale = Vector128.Create(scaleFactor);
                Vector128<float> upperBound = Vector128.Create(byte.MaxValue / scaleFactor);

                for (nuint i = 0; i < n; i++)
                {
                    // Four float vectors give the 16 bytes of one destination vector.
                    ref Vector128<float> s = ref Unsafe.Add(ref sourceBase, i * 4);
                    Unsafe.Add(ref destinationBase, i) = FloatToByteSaturate(
                        ColorNumerics.ClampToFinite(TAlpha.Apply(s), Vector128<float>.Zero, upperBound),
                        ColorNumerics.ClampToFinite(TAlpha.Apply(Unsafe.Add(ref s, 1U)), Vector128<float>.Zero, upperBound),
                        ColorNumerics.ClampToFinite(TAlpha.Apply(Unsafe.Add(ref s, 2U)), Vector128<float>.Zero, upperBound),
                        ColorNumerics.ClampToFinite(TAlpha.Apply(Unsafe.Add(ref s, 3U)), Vector128<float>.Zero, upperBound),
                        scale);
                }

                // These steps convert the last 1 to 3 pixels. Each step converts the 4 floats of one pixel to its 4 bytes.
                // The steps start after the 4 * n float vectors of the loop above.
                nuint end = source.Length.Vector128Count<float>();
                ref byte destinationBytes = ref MemoryMarshal.GetReference(destination);

                for (nuint i = n * 4; i < end; i++)
                {
                    // The 16-byte overload narrows the same vector four times, so the low 4 bytes are the bytes of the pixel.
                    Vector128<float> f = ColorNumerics.ClampToFinite(TAlpha.Apply(Unsafe.Add(ref sourceBase, i)), Vector128<float>.Zero, upperBound);
                    uint pixel = FloatToByteSaturate(f, f, f, f, scale).AsUInt32().ToScalar();

                    Unsafe.WriteUnaligned(ref Unsafe.Add(ref destinationBytes, i * 4), pixel);
                }
            }
        }

        /// <summary>
        /// Converts four vectors of finite scaled floating-point values to one vector of bytes.
        /// Each byte is the scaled value rounded to the nearest integer, with ties to even, and saturated to [0, 255].
        /// </summary>
        /// <remarks>
        /// Each value must be finite, and each scaled value must be in the <see cref="int"/> range.
        /// The span overload and the JPEG color converters meet this condition. A scaled value outside [0, 255] saturates to 0 or 255.
        /// </remarks>
        /// <param name="f0">The values for bytes 0 to 15.</param>
        /// <param name="f1">The values for bytes 16 to 31.</param>
        /// <param name="f2">The values for bytes 32 to 47.</param>
        /// <param name="f3">The values for bytes 48 to 63.</param>
        /// <param name="scale">The factor applied before conversion.</param>
        /// <returns>The 64 bytes in source order.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<byte> FloatToByteSaturate(
            Vector512<float> f0,
            Vector512<float> f1,
            Vector512<float> f2,
            Vector512<float> f3,
            Vector512<float> scale)
        {
            // Each lane is x * scale rounded to the nearest integer, with ties to even. This is the rule of the scalar
            // remainder in SimdUtils and of the scalar pixel packers, so all widths and platforms give the same bytes.
            // The narrowing saturates negative results to 0 and results above 255 to 255.
            return Vector512_.NarrowToByteWithSaturation(
                Vector512_.ConvertToInt32RoundToEven(f0 * scale),
                Vector512_.ConvertToInt32RoundToEven(f1 * scale),
                Vector512_.ConvertToInt32RoundToEven(f2 * scale),
                Vector512_.ConvertToInt32RoundToEven(f3 * scale));
        }

        /// <summary>
        /// Converts four vectors of finite scaled floating-point values to one vector of bytes.
        /// Each byte is the scaled value rounded to the nearest integer, with ties to even, and saturated to [0, 255].
        /// </summary>
        /// <remarks>
        /// Each value must be finite, and each scaled value must be in the <see cref="int"/> range.
        /// The span overload and the JPEG color converters meet this condition. A scaled value outside [0, 255] saturates to 0 or 255.
        /// </remarks>
        /// <param name="f0">The values for bytes 0 to 7.</param>
        /// <param name="f1">The values for bytes 8 to 15.</param>
        /// <param name="f2">The values for bytes 16 to 23.</param>
        /// <param name="f3">The values for bytes 24 to 31.</param>
        /// <param name="scale">The factor applied before conversion.</param>
        /// <returns>The 32 bytes in source order.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<byte> FloatToByteSaturate(
            Vector256<float> f0,
            Vector256<float> f1,
            Vector256<float> f2,
            Vector256<float> f3,
            Vector256<float> scale)
        {
            // See the Vector512 overload.
            return Vector256_.NarrowToByteWithSaturation(
                Vector256_.ConvertToInt32RoundToEven(f0 * scale),
                Vector256_.ConvertToInt32RoundToEven(f1 * scale),
                Vector256_.ConvertToInt32RoundToEven(f2 * scale),
                Vector256_.ConvertToInt32RoundToEven(f3 * scale));
        }

        /// <summary>
        /// Converts four vectors of finite scaled floating-point values to one vector of bytes.
        /// Each byte is the scaled value rounded to the nearest integer, with ties to even, and saturated to [0, 255].
        /// </summary>
        /// <remarks>
        /// Each value must be finite, and each scaled value must be in the <see cref="int"/> range.
        /// The span overload and the JPEG color converters meet this condition. A scaled value outside [0, 255] saturates to 0 or 255.
        /// </remarks>
        /// <param name="f0">The values for bytes 0 to 3.</param>
        /// <param name="f1">The values for bytes 4 to 7.</param>
        /// <param name="f2">The values for bytes 8 to 11.</param>
        /// <param name="f3">The values for bytes 12 to 15.</param>
        /// <param name="scale">The factor applied before conversion.</param>
        /// <returns>The 16 bytes in source order.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<byte> FloatToByteSaturate(
            Vector128<float> f0,
            Vector128<float> f1,
            Vector128<float> f2,
            Vector128<float> f3,
            Vector128<float> scale)
        {
            // See the Vector512 overload.
            return Vector128_.NarrowToByteWithSaturation(
                Vector128_.ConvertToInt32RoundToEven(f0 * scale),
                Vector128_.ConvertToInt32RoundToEven(f1 * scale),
                Vector128_.ConvertToInt32RoundToEven(f2 * scale),
                Vector128_.ConvertToInt32RoundToEven(f3 * scale));
        }
    }
}
