// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Common.Helpers.Shuffle;
using static SixLabors.ImageSharp.PixelFormats.Operations.PixelOperations;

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
        /// Converts complete groups of four bytes to normalized floats and advances both spans.
        /// Without SIMD, both spans retain their full length.
        /// </summary>
        /// <param name="source">The input bytes. On return, the span contains the remaining bytes.</param>
        /// <param name="destination">One float per byte. On return, the span contains the remaining storage.</param>
        [MethodImpl(InliningOptions.ShortMethod)]
        public static void ByteToNormalizedFloatReduce(
            ref ReadOnlySpan<byte> source,
            ref Span<float> destination)
        {
            DebugGuard.IsTrue(source.Length == destination.Length, nameof(source), "Input spans must be of same length!");

            if (Vector128.IsHardwareAccelerated)
            {
                // The vector code converts whole RGBA pixels, so only the last 0 to 3 bytes stay for the scalar remainder.
                int adjustedCount = source.Length - Numerics.ModuloP2(source.Length, 4);

                if (adjustedCount > 0)
                {
                    ByteToNormalizedFloat(source[..adjustedCount], destination[..adjustedCount]);

                    source = source[adjustedCount..];
                    destination = destination[adjustedCount..];
                }
            }
        }

        /// <summary>
        /// Converts the complete SIMD groups in a span of bytes to normalized floats.
        /// </summary>
        /// <param name="source">The input bytes. The length must be a multiple of four.</param>
        /// <param name="destination">One float per input byte.</param>
        /// <remarks>
        /// This implementation uses code from MagicScaler.
        /// https://github.com/saucecontrol/PhotoSauce/blob/b5811908041200488aa18fdfd17df5fc457415dc/src/MagicScaler/Magic/Processors/ConvertersFloat.cs#L80-L182
        /// </remarks>
        public static void ByteToNormalizedFloat(
            ReadOnlySpan<byte> source,
            Span<float> destination)
            => ByteToFloat<NormalizeOperator<byte>, XYZWShuffle4>(source, destination);

        /// <summary>
        /// Widens bytes to float codes and applies <typeparamref name="TOperator"/> before each store.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The caller selects this method on hardware with 128-bit SIMD support.
        /// Each step reads a whole number of pixels. The shuffle puts each group of four bytes in RGBA order.
        /// The operator receives the original codes as exact floats. It can use the original alpha before normalization.
        /// </para>
        /// <para>
        /// The 512-bit loop widens 16 bytes per step. The 256-bit loop uses groups of 32 bytes.
        /// The 128-bit loop handles groups of 16 bytes and then one pixel at a time.
        /// Each load starts at a pixel boundary. The row needs no extra alignment or padding.
        /// </para>
        /// <para>
        /// The source bytes can occupy the last quarter of the destination storage.
        /// Each step reads all its bytes before the wider store. Both spans end at the same address.
        /// Thus each store ends at or before the first unread byte.
        /// </para>
        /// <para>
        /// <see cref="MethodImplOptions.NoInlining"/> gives the JIT a separate inlining budget for this loop.
        /// The JIT can then inline the shuffle and the operator inside each step.
        /// </para>
        /// </remarks>
        /// <typeparam name="TOperator">The operation on widened byte codes.</typeparam>
        /// <typeparam name="TShuffle">The shuffle from storage order to RGBA before widening.</typeparam>
        /// <param name="source">The source buffer. Its length is a multiple of 4.</param>
        /// <param name="destination">The destination buffer.</param>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ByteToFloat<TOperator, TShuffle>(
            ReadOnlySpan<byte> source,
            Span<float> destination)
            where TOperator : struct, IRgbaOperator
            where TShuffle : struct, IComponentShuffle<byte, uint>
        {
            DebugVerifySpanInput(source, destination, 4);

            if (Vector512.IsHardwareAccelerated)
            {
                // Sixteen consecutive bytes widen to one register of four RGBA pixels.
                // Use the same component offset for the byte load and the float store.
                int converted = destination.Length & -Vector512<float>.Count;
                ref byte input = ref MemoryMarshal.GetReference(source);
                ref float output = ref MemoryMarshal.GetReference(destination);
                for (nuint i = 0; i < (uint)converted; i += (uint)Vector512<float>.Count)
                {
                    Vector128<byte> bytes = TShuffle.Invoke(Vector128.LoadUnsafe(ref input, i));
                    Vector512<int> codes = Vector512_.Widen(bytes);
                    TOperator.Apply(Vector512.ConvertToSingle(codes)).StoreUnsafe(ref output, i);
                }

                source = source[converted..];
                destination = destination[converted..];
            }
            else if (Vector256.IsHardwareAccelerated)
            {
                // The 512-bit loop leaves fewer than 16 bytes. Only the 256-bit path needs these 32-byte groups.
                nuint n = destination.Vector256Count<byte>();

                ref byte sourceBase = ref MemoryMarshal.GetReference(source);
                ref Vector256<float> destinationBase = ref Unsafe.As<float, Vector256<float>>(ref MemoryMarshal.GetReference(destination));

                for (nuint i = 0; i < n; i++)
                {
                    nuint si = (uint)Vector256<byte>.Count * i;

                    // Shuffle four packed pixels at a time. Each half widens to two RGBA pixels.
                    Vector128<byte> first = TShuffle.Invoke(Vector128.LoadUnsafe(ref sourceBase, si));
                    Vector128<byte> second = TShuffle.Invoke(Vector128.LoadUnsafe(ref sourceBase, si + (nuint)Vector128<byte>.Count));
                    Vector256<int> i0 = Vector256_.Widen(first.GetLower());
                    Vector256<int> i1 = Vector256_.Widen(first.GetUpper());
                    Vector256<int> i2 = Vector256_.Widen(second.GetLower());
                    Vector256<int> i3 = Vector256_.Widen(second.GetUpper());

                    Vector256<float> f0 = Vector256.ConvertToSingle(i0);
                    Vector256<float> f1 = Vector256.ConvertToSingle(i1);
                    Vector256<float> f2 = Vector256.ConvertToSingle(i2);
                    Vector256<float> f3 = Vector256.ConvertToSingle(i3);

                    ref Vector256<float> d = ref Unsafe.Add(ref destinationBase, i * 4);

                    // The alpha step runs in registers, so an associated conversion needs no second pass.
                    d = TOperator.Apply(f0);
                    Unsafe.Add(ref d, 1U) = TOperator.Apply(f1);
                    Unsafe.Add(ref d, 2U) = TOperator.Apply(f2);
                    Unsafe.Add(ref d, 3U) = TOperator.Apply(f3);
                }

                // The narrower widths convert the rest.
                int converted = (int)(n * (uint)Vector256<byte>.Count);
                source = source[converted..];
                destination = destination[converted..];
            }

            if (Vector128.IsHardwareAccelerated)
            {
                // After the 256-bit loop, at most one group of 16 bytes remains. Without wider SIMD, this loop handles all full groups.
                nuint n = destination.Vector128Count<byte>();

                ref byte sourceBase = ref MemoryMarshal.GetReference(source);
                ref Vector128<float> destinationBase = ref Unsafe.As<float, Vector128<float>>(ref MemoryMarshal.GetReference(destination));

                for (nuint i = 0; i < n; i++)
                {
                    nuint si = (uint)Vector128<byte>.Count * i;

                    // The 16 bytes widen to four vectors of four 32-bit lanes.
                    Vector128_.Widen(
                        TShuffle.Invoke(Vector128.LoadUnsafe(ref sourceBase, si)),
                        out Vector128<int> i0,
                        out Vector128<int> i1,
                        out Vector128<int> i2,
                        out Vector128<int> i3);

                    Vector128<float> f0 = Vector128.ConvertToSingle(i0);
                    Vector128<float> f1 = Vector128.ConvertToSingle(i1);
                    Vector128<float> f2 = Vector128.ConvertToSingle(i2);
                    Vector128<float> f3 = Vector128.ConvertToSingle(i3);

                    ref Vector128<float> d = ref Unsafe.Add(ref destinationBase, i * 4);

                    // The alpha step runs in registers, so an associated conversion needs no second pass.
                    d = TOperator.Apply(f0);
                    Unsafe.Add(ref d, 1U) = TOperator.Apply(f1);
                    Unsafe.Add(ref d, 2U) = TOperator.Apply(f2);
                    Unsafe.Add(ref d, 3U) = TOperator.Apply(f3);
                }

                // Each group consumes four pixels. The first remaining pixel has index 4 * n.
                // Each step reads exactly four bytes, even at the end of the row.
                nuint end = destination.Length.Vector128Count<float>();

                for (nuint i = n * 4; i < end; i++)
                {
                    // The last one to three pixels use the same widening step as a single pixel.
                    uint pixel = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref sourceBase, i * 4));
                    Unsafe.Add(ref destinationBase, i) = UnpackUnsigned<byte, TOperator>(TShuffle.Invoke(pixel)).AsVector128();
                }
            }
        }

        /// <summary>
        /// Converts complete RGBA groups to byte magnitudes, then rounds each component to the nearest byte with ties to even.
        /// </summary>
        /// <remarks>
        /// This implementation uses code from MagicScaler.
        /// https://github.com/saucecontrol/PhotoSauce/blob/b5811908041200488aa18fdfd17df5fc457415dc/src/MagicScaler/Magic/Processors/ConvertersFloat.cs#L541-L622
        /// </remarks>
        /// <typeparam name="TOperator">The operation that returns finite values in [0, 255].</typeparam>
        /// <typeparam name="TShuffle">The shuffle from RGBA to storage order after packing.</typeparam>
        /// <param name="source">The components in groups of four.</param>
        /// <param name="destination">One byte for each component.</param>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void PackByteMagnitudes<TOperator, TShuffle>(ReadOnlySpan<float> source, Span<byte> destination)
            where TOperator : struct, IRgbaOperator
            where TShuffle : struct, IComponentShuffle<byte, uint>
        {
            DebugVerifySpanInput(source, destination, 4);

            // Every four float registers fill one byte register. A group starts at a pixel boundary.
            // The operator bounds each magnitude before conversion. All widths round midpoints to even.
            if (Vector512.IsHardwareAccelerated)
            {
                nuint n = destination.Vector512Count();

                ref Vector512<float> sourceBase = ref Unsafe.As<float, Vector512<float>>(ref MemoryMarshal.GetReference(source));
                ref Vector512<byte> destinationBase = ref Unsafe.As<byte, Vector512<byte>>(ref MemoryMarshal.GetReference(destination));

                for (nuint i = 0; i < n; i++)
                {
                    // Four float vectors give the 64 bytes of one destination vector.
                    Unsafe.Add(ref destinationBase, i) = TShuffle.Invoke(PackByteMagnitudes<TOperator>(ref Unsafe.Add(ref sourceBase, i * 4)));
                }

                // The narrower widths convert the rest.
                int converted = (int)(n * (uint)Vector512<byte>.Count);
                source = source[converted..];
                destination = destination[converted..];
            }

            if (Vector256.IsHardwareAccelerated)
            {
                // After the 512-bit loop, fewer than 64 components remain. At most one group of 32 fits.
                nuint n = destination.Vector256Count();

                ref Vector256<float> sourceBase = ref Unsafe.As<float, Vector256<float>>(ref MemoryMarshal.GetReference(source));
                ref Vector256<byte> destinationBase = ref Unsafe.As<byte, Vector256<byte>>(ref MemoryMarshal.GetReference(destination));

                for (nuint i = 0; i < n; i++)
                {
                    // Four float vectors give the 32 bytes of one destination vector.
                    Unsafe.Add(ref destinationBase, i) = TShuffle.Invoke(PackByteMagnitudes<TOperator>(ref Unsafe.Add(ref sourceBase, i * 4)));
                }

                // The narrower widths convert the rest.
                int converted = (int)(n * (uint)Vector256<byte>.Count);
                source = source[converted..];
                destination = destination[converted..];
            }

            if (Vector128.IsHardwareAccelerated)
            {
                // After a wider loop, fewer than 32 components remain. At most one group of 16 fits.
                nuint n = destination.Vector128Count();

                ref Vector128<float> sourceBase = ref Unsafe.As<float, Vector128<float>>(ref MemoryMarshal.GetReference(source));
                ref Vector128<byte> destinationBase = ref Unsafe.As<byte, Vector128<byte>>(ref MemoryMarshal.GetReference(destination));

                for (nuint i = 0; i < n; i++)
                {
                    // Four float vectors give the 16 bytes of one destination vector.
                    Unsafe.Add(ref destinationBase, i) = TShuffle.Invoke(PackByteMagnitudes<TOperator>(ref Unsafe.Add(ref sourceBase, i * 4)));
                }

                // Each group above contains four pixels. The first remaining pixel has index 4 * n.
                // Each unaligned store writes exactly four bytes for one pixel.
                nuint end = source.Length.Vector128Count<float>();
                ref byte destinationBytes = ref MemoryMarshal.GetReference(destination);

                for (nuint i = n * 4; i < end; i++)
                {
                    Vector128<float> f = TOperator.Apply(Unsafe.Add(ref sourceBase, i));
                    uint pixel = TShuffle.Invoke(PackByteMagnitudes(f));

                    Unsafe.WriteUnaligned(ref Unsafe.Add(ref destinationBytes, i * 4), pixel);
                }
            }
        }

        /// <summary>
        /// Rounds one RGBA pixel to byte codes. Midpoints round to even.
        /// </summary>
        /// <param name="value">Four finite components in [0, 255].</param>
        /// <returns>The packed RGBA bytes. Red occupies the low byte.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint PackByteMagnitudes(Vector128<float> value)
        {
            // Each code fits in a byte. Narrow the four channels together and keep the low four bytes.
            Vector128<uint> codes = Vector128_.ConvertToInt32RoundToEven(value).AsUInt32();
            return Vector128_.NarrowUInt32ToByte(codes).AsUInt32().ToScalar();
        }

        /// <summary>
        /// Converts four consecutive float registers to a single register of 64 bytes.
        /// </summary>
        /// <typeparam name="TOperator">The operation that converts each RGBA group to byte magnitudes.</typeparam>
        /// <param name="s">The first of four readable registers. Each register holds 4 pixels.</param>
        /// <returns>The rounded bytes in pixel order. Midpoints round to even.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<byte> PackByteMagnitudes<TOperator>(ref Vector512<float> s)
            where TOperator : struct, IRgbaOperator
            => PackByteMagnitudes(
                TOperator.Apply(s),
                TOperator.Apply(Unsafe.Add(ref s, 1U)),
                TOperator.Apply(Unsafe.Add(ref s, 2U)),
                TOperator.Apply(Unsafe.Add(ref s, 3U)));

        /// <summary>
        /// Converts four consecutive float registers to a single register of 32 bytes.
        /// </summary>
        /// <typeparam name="TOperator">The operation that converts each RGBA group to byte magnitudes.</typeparam>
        /// <param name="s">The first of four readable registers. Each register holds 2 pixels.</param>
        /// <returns>The rounded bytes in pixel order. Midpoints round to even.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<byte> PackByteMagnitudes<TOperator>(ref Vector256<float> s)
            where TOperator : struct, IRgbaOperator
            => PackByteMagnitudes(
                TOperator.Apply(s),
                TOperator.Apply(Unsafe.Add(ref s, 1U)),
                TOperator.Apply(Unsafe.Add(ref s, 2U)),
                TOperator.Apply(Unsafe.Add(ref s, 3U)));

        /// <summary>
        /// Converts four consecutive float registers to a single register of 16 bytes.
        /// </summary>
        /// <typeparam name="TOperator">The operation that converts each RGBA group to byte magnitudes.</typeparam>
        /// <param name="s">The first of four readable registers. Each register holds 1 pixel.</param>
        /// <returns>The rounded bytes in pixel order. Midpoints round to even.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<byte> PackByteMagnitudes<TOperator>(ref Vector128<float> s)
            where TOperator : struct, IRgbaOperator
            => PackByteMagnitudes(
                TOperator.Apply(s),
                TOperator.Apply(Unsafe.Add(ref s, 1U)),
                TOperator.Apply(Unsafe.Add(ref s, 2U)),
                TOperator.Apply(Unsafe.Add(ref s, 3U)));

        /// <summary>
        /// Rounds four registers of byte magnitudes and saturates the results to [0, 255].
        /// The input values must be finite and fit in an <see cref="int"/>.
        /// </summary>
        /// <param name="f0">The values for bytes 0 to 15.</param>
        /// <param name="f1">The values for bytes 16 to 31.</param>
        /// <param name="f2">The values for bytes 32 to 47.</param>
        /// <param name="f3">The values for bytes 48 to 63.</param>
        /// <returns>The 64 bytes in source order.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<byte> PackByteMagnitudes(
            Vector512<float> f0,
            Vector512<float> f1,
            Vector512<float> f2,
            Vector512<float> f3) =>

            // Round each channel to the nearest integer with ties to even.
            // The narrowing saturates negative results to 0 and results above 255 to 255.
            Vector512_.NarrowToByteWithSaturation(
                Vector512_.ConvertToInt32RoundToEven(f0),
                Vector512_.ConvertToInt32RoundToEven(f1),
                Vector512_.ConvertToInt32RoundToEven(f2),
                Vector512_.ConvertToInt32RoundToEven(f3));

        /// <summary>
        /// Rounds four registers of byte magnitudes and saturates the results to [0, 255].
        /// The input values must be finite and fit in an <see cref="int"/>.
        /// </summary>
        /// <param name="f0">The values for bytes 0 to 7.</param>
        /// <param name="f1">The values for bytes 8 to 15.</param>
        /// <param name="f2">The values for bytes 16 to 23.</param>
        /// <param name="f3">The values for bytes 24 to 31.</param>
        /// <returns>The 32 bytes in source order.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<byte> PackByteMagnitudes(
            Vector256<float> f0,
            Vector256<float> f1,
            Vector256<float> f2,
            Vector256<float> f3) =>

            // See the Vector512 overload.
            Vector256_.NarrowToByteWithSaturation(
                Vector256_.ConvertToInt32RoundToEven(f0),
                Vector256_.ConvertToInt32RoundToEven(f1),
                Vector256_.ConvertToInt32RoundToEven(f2),
                Vector256_.ConvertToInt32RoundToEven(f3));

        /// <summary>
        /// Rounds four registers of byte magnitudes and saturates the results to [0, 255].
        /// The input values must be finite and fit in an <see cref="int"/>.
        /// </summary>
        /// <param name="f0">The values for bytes 0 to 3.</param>
        /// <param name="f1">The values for bytes 4 to 7.</param>
        /// <param name="f2">The values for bytes 8 to 11.</param>
        /// <param name="f3">The values for bytes 12 to 15.</param>
        /// <returns>The 16 bytes in source order.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<byte> PackByteMagnitudes(
            Vector128<float> f0,
            Vector128<float> f1,
            Vector128<float> f2,
            Vector128<float> f3) =>

            // See the Vector512 overload.
            Vector128_.NarrowToByteWithSaturation(
                Vector128_.ConvertToInt32RoundToEven(f0),
                Vector128_.ConvertToInt32RoundToEven(f1),
                Vector128_.ConvertToInt32RoundToEven(f2),
                Vector128_.ConvertToInt32RoundToEven(f3));
    }
}
