// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <content>
/// Contains the in-place pixel transforms of the subtract green and color transforms, and the driver that runs them.
/// </content>
internal static partial class LosslessUtils
{
    /// <summary>
    /// Defines an in-place transform of packed ARGB pixels that changes each pixel without reading its neighbors.
    /// </summary>
    /// <remarks>
    /// Each pixel is one little-endian uint: blue in bits 0..7, green in bits 8..15, red in bits 16..23 and alpha in
    /// bits 24..31. All forms give the same result for each pixel as the scalar form.
    /// The members are static, so the traversal calls them through the type argument. An operation with parameters is its
    /// own state. An operation without parameters uses <see cref="EmptyState"/>.
    /// </remarks>
    /// <typeparam name="TState">The type of the prepared state of the operation.</typeparam>
    private interface IPixelTransformOperator<TState>
        where TState : struct
    {
        /// <summary>
        /// Transforms one pixel.
        /// </summary>
        /// <param name="argb">The pixel.</param>
        /// <param name="state">The prepared state of the operation.</param>
        /// <returns>The transformed pixel.</returns>
        public static abstract uint Transform(uint argb, in TState state);

        /// <summary>
        /// Transforms four pixels.
        /// </summary>
        /// <param name="argb">The pixels.</param>
        /// <param name="state">The prepared state of the operation.</param>
        /// <returns>The transformed pixels.</returns>
        public static abstract Vector128<uint> Transform(Vector128<uint> argb, in TState state);

        /// <summary>
        /// Transforms eight pixels.
        /// </summary>
        /// <param name="argb">The pixels.</param>
        /// <param name="state">The prepared state of the operation.</param>
        /// <returns>The transformed pixels.</returns>
        public static abstract Vector256<uint> Transform(Vector256<uint> argb, in TState state);

        /// <summary>
        /// Transforms sixteen pixels.
        /// </summary>
        /// <param name="argb">The pixels.</param>
        /// <param name="state">The prepared state of the operation.</param>
        /// <returns>The transformed pixels.</returns>
        public static abstract Vector512<uint> Transform(Vector512<uint> argb, in TState state);
    }

    /// <summary>
    /// Applies a pixel transform in place to each pixel of a row.
    /// </summary>
    /// <typeparam name="TOperator">The pixel transform.</typeparam>
    /// <typeparam name="TState">The type of the prepared state of the pixel transform.</typeparam>
    /// <param name="pixels">The pixels to transform.</param>
    /// <param name="state">The prepared state of the pixel transform.</param>
    private static void TransformPixels<TOperator, TState>(Span<uint> pixels, in TState state)
        where TOperator : struct, IPixelTransformOperator<TState>
        where TState : struct
    {
        ref uint pixelBase = ref MemoryMarshal.GetReference(pixels);
        nuint length = (uint)pixels.Length;
        nuint i = 0;

        // Copy the prepared state once. Stores to the pixel row then cannot force the JIT to reload it in each block.
        TState prepared = state;

        // The same offset flows through descending widths, so a row that is not a multiple of the widest register keeps
        // a vectorized tail. Each pixel is independent, so the width that transforms a pixel does not change the result.
        if (Vector512.IsHardwareAccelerated)
        {
            for (; i + (uint)Vector512<uint>.Count <= length; i += (uint)Vector512<uint>.Count)
            {
                TOperator.Transform(Vector512.LoadUnsafe(ref pixelBase, i), in prepared).StoreUnsafe(ref pixelBase, i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            for (; i + (uint)Vector256<uint>.Count <= length; i += (uint)Vector256<uint>.Count)
            {
                TOperator.Transform(Vector256.LoadUnsafe(ref pixelBase, i), in prepared).StoreUnsafe(ref pixelBase, i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; i + (uint)Vector128<uint>.Count <= length; i += (uint)Vector128<uint>.Count)
            {
                TOperator.Transform(Vector128.LoadUnsafe(ref pixelBase, i), in prepared).StoreUnsafe(ref pixelBase, i);
            }
        }

        for (; i < length; i++)
        {
            ref uint pixel = ref Unsafe.Add(ref pixelBase, i);
            pixel = TOperator.Transform(pixel, in prepared);
        }
    }

    /// <summary>
    /// Gets the byte shuffle that puts the green byte of each pixel in its blue and red bytes, and zero in its green
    /// and alpha bytes. Index 255 has the high bit set, so the native shuffle writes zero to that byte.
    /// </summary>
    /// <returns>The shuffle indices of one 128-bit lane.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> GreenToBlueAndRedIndices()
        => Vector128.Create((byte)1, 255, 1, 255, 5, 255, 5, 255, 9, 255, 9, 255, 13, 255, 13, 255);

    /// <summary>
    /// Adds green to blue and red. This is the inverse of the subtract green transform.
    /// </summary>
    /// <remarks>
    /// The vector forms add byte by byte, so each sum wraps modulo 256 in its own byte, as the masked scalar sum does.
    /// </remarks>
    private readonly struct AddGreenOperator : IPixelTransformOperator<EmptyState>
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint Transform(uint argb, in EmptyState state)
        {
            uint green = (argb >> 8) & 0xff;
            uint redBlue = (argb & 0x00ff00ffu) + ((green << 16) | green);
            return (argb & 0xff00ff00u) | (redBlue & 0x00ff00ffu);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<uint> Transform(Vector128<uint> argb, in EmptyState state)
            => (argb.AsByte() + Vector128.ShuffleNative(argb.AsByte(), GreenToBlueAndRedIndices())).AsUInt32();

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<uint> Transform(Vector256<uint> argb, in EmptyState state)
            => (argb.AsByte() + Vector256_.ShufflePerLane(argb.AsByte(), GreenToBlueAndRedIndices())).AsUInt32();

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<uint> Transform(Vector512<uint> argb, in EmptyState state)
            => (argb.AsByte() + Vector512_.ShufflePerLane(argb.AsByte(), GreenToBlueAndRedIndices())).AsUInt32();
    }

    /// <summary>
    /// Subtracts green from blue and red, the subtract green transform of the encoder.
    /// </summary>
    /// <remarks>
    /// The vector forms subtract byte by byte, so each difference wraps modulo 256 in its own byte, as the masked
    /// scalar difference does.
    /// </remarks>
    private readonly struct SubtractGreenOperator : IPixelTransformOperator<EmptyState>
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint Transform(uint argb, in EmptyState state)
        {
            // Bits 8..15 and 24..31 are set to one before the subtraction. Each is at least 255, so a borrow from blue or
            // red stops there and does not reach the next channel. The mask then removes them.
            uint green = (argb >> 8) & 0xff;
            uint redBlue = (argb | 0xff00ff00u) - ((green << 16) | green);
            return (argb & 0xff00ff00u) | (redBlue & 0x00ff00ffu);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<uint> Transform(Vector128<uint> argb, in EmptyState state)
            => (argb.AsByte() - Vector128.ShuffleNative(argb.AsByte(), GreenToBlueAndRedIndices())).AsUInt32();

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<uint> Transform(Vector256<uint> argb, in EmptyState state)
            => (argb.AsByte() - Vector256_.ShufflePerLane(argb.AsByte(), GreenToBlueAndRedIndices())).AsUInt32();

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<uint> Transform(Vector512<uint> argb, in EmptyState state)
            => (argb.AsByte() - Vector512_.ShufflePerLane(argb.AsByte(), GreenToBlueAndRedIndices())).AsUInt32();
    }

    /// <summary>
    /// Applies the color transform of the encoder: red -= delta(green), blue -= delta(green) + delta(red).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A delta is <c>(multiplier * color) &gt;&gt; 5</c>, with both values signed 8-bit. The vector forms compute it with a
    /// signed 16-bit high multiply. A color in the high byte of a 16-bit lane is <c>color * 256</c>, and
    /// <see cref="Cst5b(int)"/> gives <c>multiplier * 8</c>. The high half of the product is thus
    /// <c>(color * multiplier * 2048) &gt;&gt; 16 = (color * multiplier) &gt;&gt; 5</c>, and its low byte is the scalar delta.
    /// </para>
    /// <para>
    /// The green multiplier lane holds <c>Cst5b(GreenToRed)</c> in its high 16 bits and <c>Cst5b(GreenToBlue)</c> in its
    /// low 16 bits. The red multiplier lane holds <c>Cst5b(RedToBlue)</c> in its high 16 bits and zero in its low 16 bits.
    /// </para>
    /// </remarks>
    private readonly struct TransformColorOperator : IPixelTransformOperator<TransformColorOperator>
    {
        /// <summary>
        /// The green-to-red multiplier.
        /// </summary>
        private readonly sbyte greenToRed;

        /// <summary>
        /// The green-to-blue multiplier.
        /// </summary>
        private readonly sbyte greenToBlue;

        /// <summary>
        /// The red-to-blue multiplier.
        /// </summary>
        private readonly sbyte redToBlue;

        /// <summary>
        /// The green multiplier lane for the vector forms: <c>Cst5b(GreenToRed)</c> in the high 16 bits and <c>Cst5b(GreenToBlue)</c> in the low 16 bits.
        /// </summary>
        private readonly int greenMultipliers;

        /// <summary>
        /// The red multiplier lane for the vector forms: <c>Cst5b(RedToBlue)</c> in the high 16 bits and zero in the low 16 bits.
        /// </summary>
        private readonly int redMultiplier;

        /// <summary>
        /// Initializes a new instance of the <see cref="TransformColorOperator"/> struct.
        /// </summary>
        /// <param name="m">The color transform multipliers.</param>
        public TransformColorOperator(Vp8LMultipliers m)
        {
            this.greenToRed = (sbyte)m.GreenToRed;
            this.greenToBlue = (sbyte)m.GreenToBlue;
            this.redToBlue = (sbyte)m.RedToBlue;
            this.greenMultipliers = (Cst5b(m.GreenToRed) << 16) | (Cst5b(m.GreenToBlue) & 0xffff);
            this.redMultiplier = Cst5b(m.RedToBlue) << 16;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint Transform(uint argb, in TransformColorOperator state)
        {
            sbyte green = (sbyte)(argb >> 8);
            sbyte red = (sbyte)(argb >> 16);
            int newRed = (red & 0xff) - ColorTransformDelta(state.greenToRed, green);
            int newBlue = (int)(argb & 0xff) - ColorTransformDelta(state.greenToBlue, green) - ColorTransformDelta(state.redToBlue, red);
            return (argb & 0xff00ff00u) | ((uint)(newRed & 0xff) << 16) | (uint)(newBlue & 0xff);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<uint> Transform(Vector128<uint> argb, in TransformColorOperator state)
        {
            // Green goes to the high byte of both 16-bit lanes of each pixel. The low byte of the low lane of the
            // product is then the blue delta of green, and of the high lane the red delta of green.
            Vector128<uint> green = argb & Vector128.Create(0x0000ff00u);
            Vector128<short> greenDeltas = Vector128_.MultiplyHigh((green | (green << 16)).AsInt16(), Vector128.Create(state.greenMultipliers).AsInt16());

            // Red goes to the high byte of the high 16-bit lane. The shift moves its blue delta to the blue byte.
            Vector128<short> redDeltas = Vector128_.MultiplyHigh(argb.AsInt16() << 8, Vector128.Create(state.redMultiplier).AsInt16());
            Vector128<byte> deltas = ((redDeltas.AsUInt32() >>> 16).AsByte() + greenDeltas.AsByte()) & Vector128.Create(0x00ff00ffu).AsByte();
            return (argb.AsByte() - deltas).AsUInt32();
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<uint> Transform(Vector256<uint> argb, in TransformColorOperator state)
        {
            // The same lane layout as the 128-bit form.
            Vector256<uint> green = argb & Vector256.Create(0x0000ff00u);
            Vector256<short> greenDeltas = Vector256_.MultiplyHigh((green | (green << 16)).AsInt16(), Vector256.Create(state.greenMultipliers).AsInt16());
            Vector256<short> redDeltas = Vector256_.MultiplyHigh(argb.AsInt16() << 8, Vector256.Create(state.redMultiplier).AsInt16());
            Vector256<byte> deltas = ((redDeltas.AsUInt32() >>> 16).AsByte() + greenDeltas.AsByte()) & Vector256.Create(0x00ff00ffu).AsByte();
            return (argb.AsByte() - deltas).AsUInt32();
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<uint> Transform(Vector512<uint> argb, in TransformColorOperator state)
        {
            // The same lane layout as the 128-bit form.
            Vector512<uint> green = argb & Vector512.Create(0x0000ff00u);
            Vector512<short> greenDeltas = Vector512_.MultiplyHigh((green | (green << 16)).AsInt16(), Vector512.Create(state.greenMultipliers).AsInt16());
            Vector512<short> redDeltas = Vector512_.MultiplyHigh(argb.AsInt16() << 8, Vector512.Create(state.redMultiplier).AsInt16());
            Vector512<byte> deltas = ((redDeltas.AsUInt32() >>> 16).AsByte() + greenDeltas.AsByte()) & Vector512.Create(0x00ff00ffu).AsByte();
            return (argb.AsByte() - deltas).AsUInt32();
        }
    }

    /// <summary>
    /// Reverses the color transform: red += delta(green), then blue += delta(green) + delta(new red).
    /// </summary>
    /// <remarks>
    /// The deltas and the multiplier lanes are the same as in <see cref="TransformColorOperator"/>. The blue delta of
    /// red uses the new red value, so the vector forms add the green deltas first.
    /// </remarks>
    private readonly struct TransformColorInverseOperator : IPixelTransformOperator<TransformColorInverseOperator>
    {
        /// <summary>
        /// The green-to-red multiplier.
        /// </summary>
        private readonly sbyte greenToRed;

        /// <summary>
        /// The green-to-blue multiplier.
        /// </summary>
        private readonly sbyte greenToBlue;

        /// <summary>
        /// The red-to-blue multiplier.
        /// </summary>
        private readonly sbyte redToBlue;

        /// <summary>
        /// The green multiplier lane for the vector forms: <c>Cst5b(GreenToRed)</c> in the high 16 bits and <c>Cst5b(GreenToBlue)</c> in the low 16 bits.
        /// </summary>
        private readonly int greenMultipliers;

        /// <summary>
        /// The red multiplier lane for the vector forms: <c>Cst5b(RedToBlue)</c> in the high 16 bits and zero in the low 16 bits.
        /// </summary>
        private readonly int redMultiplier;

        /// <summary>
        /// Initializes a new instance of the <see cref="TransformColorInverseOperator"/> struct.
        /// </summary>
        /// <param name="m">The color transform multipliers.</param>
        public TransformColorInverseOperator(Vp8LMultipliers m)
        {
            this.greenToRed = (sbyte)m.GreenToRed;
            this.greenToBlue = (sbyte)m.GreenToBlue;
            this.redToBlue = (sbyte)m.RedToBlue;
            this.greenMultipliers = (Cst5b(m.GreenToRed) << 16) | (Cst5b(m.GreenToBlue) & 0xffff);
            this.redMultiplier = Cst5b(m.RedToBlue) << 16;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint Transform(uint argb, in TransformColorInverseOperator state)
        {
            sbyte green = (sbyte)(argb >> 8);
            int newRed = ((int)(argb >> 16) + ColorTransformDelta(state.greenToRed, green)) & 0xff;
            int newBlue = (int)(argb & 0xff) + ColorTransformDelta(state.greenToBlue, green) + ColorTransformDelta(state.redToBlue, (sbyte)newRed);
            return (argb & 0xff00ff00u) | ((uint)newRed << 16) | (uint)(newBlue & 0xff);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<uint> Transform(Vector128<uint> argb, in TransformColorInverseOperator state)
        {
            // Add the green deltas: the blue byte gets the blue delta, and the red byte gets the red delta.
            Vector128<uint> green = argb & Vector128.Create(0x0000ff00u);
            Vector128<short> greenDeltas = Vector128_.MultiplyHigh((green | (green << 16)).AsInt16(), Vector128.Create(state.greenMultipliers).AsInt16());
            Vector128<byte> partial = argb.AsByte() + greenDeltas.AsByte();

            // Move blue and the new red to the high bytes of their 16-bit lanes. The high multiply of the high lane gives
            // the blue delta of the new red. The 32-bit shift by 8 moves it under blue, in byte 1.
            Vector128<short> shifted = partial.AsInt16() << 8;
            Vector128<short> redDeltas = Vector128_.MultiplyHigh(shifted, Vector128.Create(state.redMultiplier).AsInt16());
            Vector128<byte> sums = (redDeltas.AsUInt32() >>> 8).AsByte() + shifted.AsByte();

            // The 16-bit shift by 8 brings the new blue (byte 1) and the new red (byte 3) back to bytes 0 and 2.
            return (sums.AsUInt16() >>> 8).AsUInt32() | (argb & Vector128.Create(0xff00ff00u));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<uint> Transform(Vector256<uint> argb, in TransformColorInverseOperator state)
        {
            // The same lane layout as the 128-bit form.
            Vector256<uint> green = argb & Vector256.Create(0x0000ff00u);
            Vector256<short> greenDeltas = Vector256_.MultiplyHigh((green | (green << 16)).AsInt16(), Vector256.Create(state.greenMultipliers).AsInt16());
            Vector256<byte> partial = argb.AsByte() + greenDeltas.AsByte();
            Vector256<short> shifted = partial.AsInt16() << 8;
            Vector256<short> redDeltas = Vector256_.MultiplyHigh(shifted, Vector256.Create(state.redMultiplier).AsInt16());
            Vector256<byte> sums = (redDeltas.AsUInt32() >>> 8).AsByte() + shifted.AsByte();
            return (sums.AsUInt16() >>> 8).AsUInt32() | (argb & Vector256.Create(0xff00ff00u));
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<uint> Transform(Vector512<uint> argb, in TransformColorInverseOperator state)
        {
            // The same lane layout as the 128-bit form.
            Vector512<uint> green = argb & Vector512.Create(0x0000ff00u);
            Vector512<short> greenDeltas = Vector512_.MultiplyHigh((green | (green << 16)).AsInt16(), Vector512.Create(state.greenMultipliers).AsInt16());
            Vector512<byte> partial = argb.AsByte() + greenDeltas.AsByte();
            Vector512<short> shifted = partial.AsInt16() << 8;
            Vector512<short> redDeltas = Vector512_.MultiplyHigh(shifted, Vector512.Create(state.redMultiplier).AsInt16());
            Vector512<byte> sums = (redDeltas.AsUInt32() >>> 8).AsByte() + shifted.AsByte();
            return (sums.AsUInt16() >>> 8).AsUInt32() | (argb & Vector512.Create(0xff00ff00u));
        }
    }
}
