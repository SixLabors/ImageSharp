// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// Collects the histograms of the color transform that the encoder uses to choose the color transform multipliers.
/// </summary>
internal static class ColorSpaceTransformUtils
{
    /// <summary>
    /// Defines the transform of a packed ARGB pixel to one transformed color channel, the index of its histogram bin.
    /// </summary>
    /// <remarks>
    /// Each pixel is one little-endian uint: blue in bits 0..7, green in bits 8..15, red in bits 16..23 and alpha in
    /// bits 24..31. A delta is <c>(multiplier * color) &gt;&gt; 5</c>, with both values signed 8-bit. The vector forms put
    /// the color in the high byte of the low 16-bit lane of each pixel, which is <c>color * 256</c>, and multiply by
    /// <see cref="LosslessUtils.Cst5b(int)"/>, which is <c>multiplier * 8</c>. The signed high multiply then gives
    /// <c>(color * multiplier) &gt;&gt; 5</c>. The high 16-bit lane of each pixel is zero, so its product is zero.
    /// Only the low byte of the result is kept, so the vector forms give the same index as the scalar form.
    /// </remarks>
    private interface IColorIndexOperator
    {
        /// <summary>
        /// Gets the transformed channel of one pixel.
        /// </summary>
        /// <param name="argb">The pixel.</param>
        /// <returns>The transformed channel, from 0 to 255.</returns>
        public int Index(uint argb);

        /// <summary>
        /// Gets the transformed channel of four pixels.
        /// </summary>
        /// <param name="argb">The pixels.</param>
        /// <returns>The transformed channels, from 0 to 255, one in each lane.</returns>
        public Vector128<uint> Index(Vector128<uint> argb);

        /// <summary>
        /// Gets the transformed channel of eight pixels.
        /// </summary>
        /// <param name="argb">The pixels.</param>
        /// <returns>The transformed channels, from 0 to 255, one in each lane.</returns>
        public Vector256<uint> Index(Vector256<uint> argb);

        /// <summary>
        /// Gets the transformed channel of sixteen pixels.
        /// </summary>
        /// <param name="argb">The pixels.</param>
        /// <returns>The transformed channels, from 0 to 255, one in each lane.</returns>
        public Vector512<uint> Index(Vector512<uint> argb);
    }

    /// <summary>
    /// Adds the blue channel of each tile pixel after the color transform to a histogram.
    /// </summary>
    /// <param name="bgra">The first pixel of the tile.</param>
    /// <param name="stride">The number of pixels between tile rows.</param>
    /// <param name="tileWidth">The tile width.</param>
    /// <param name="tileHeight">The tile height.</param>
    /// <param name="greenToBlue">The green-to-blue multiplier.</param>
    /// <param name="redToBlue">The red-to-blue multiplier.</param>
    /// <param name="histo">The histogram with 256 bins.</param>
    public static void CollectColorBlueTransforms(Span<uint> bgra, int stride, int tileWidth, int tileHeight, int greenToBlue, int redToBlue, Span<int> histo)
        => CollectHistogram(bgra, stride, tileWidth, tileHeight, new BlueIndexOperator(greenToBlue, redToBlue), histo);

    /// <summary>
    /// Adds the red channel of each tile pixel after the color transform to a histogram.
    /// </summary>
    /// <param name="bgra">The first pixel of the tile.</param>
    /// <param name="stride">The number of pixels between tile rows.</param>
    /// <param name="tileWidth">The tile width.</param>
    /// <param name="tileHeight">The tile height.</param>
    /// <param name="greenToRed">The green-to-red multiplier.</param>
    /// <param name="histo">The histogram with 256 bins.</param>
    public static void CollectColorRedTransforms(Span<uint> bgra, int stride, int tileWidth, int tileHeight, int greenToRed, Span<int> histo)
        => CollectHistogram(bgra, stride, tileWidth, tileHeight, new RedIndexOperator(greenToRed), histo);

    /// <summary>
    /// Adds the transformed channel of each tile pixel to a histogram.
    /// </summary>
    /// <typeparam name="TOperator">The channel transform.</typeparam>
    /// <param name="bgra">The first pixel of the tile.</param>
    /// <param name="stride">The number of pixels between tile rows.</param>
    /// <param name="tileWidth">The tile width.</param>
    /// <param name="tileHeight">The tile height.</param>
    /// <param name="operation">The channel transform and its multipliers.</param>
    /// <param name="histo">The histogram with 256 bins.</param>
    private static void CollectHistogram<TOperator>(
        Span<uint> bgra,
        int stride,
        int tileWidth,
        int tileHeight,
        TOperator operation,
        Span<int> histo)
        where TOperator : struct, IColorIndexOperator
    {
        // The bin increments are scalar, so a vector form stores its indices here first. The 16 entries are the lane
        // count of the widest vector.
        InlineArray16<uint> indices = default;
        ref uint indexBase = ref indices[0];
        ref uint tileBase = ref MemoryMarshal.GetReference(bgra);
        nuint width = (uint)tileWidth;

        for (int y = 0; y < tileHeight; y++)
        {
            ref uint row = ref Unsafe.Add(ref tileBase, (uint)(y * stride));
            nuint x = 0;

            // The same column flows through descending widths, so a tile width that is not a multiple of the widest
            // register keeps a vectorized tail. The bins count each pixel once, in any order.
            if (Vector512.IsHardwareAccelerated)
            {
                for (; x + (uint)Vector512<uint>.Count <= width; x += (uint)Vector512<uint>.Count)
                {
                    operation.Index(Vector512.LoadUnsafe(ref row, x)).StoreUnsafe(ref indexBase);
                    for (int i = 0; i < Vector512<uint>.Count; i++)
                    {
                        ++histo[(int)indices[i]];
                    }
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                for (; x + (uint)Vector256<uint>.Count <= width; x += (uint)Vector256<uint>.Count)
                {
                    operation.Index(Vector256.LoadUnsafe(ref row, x)).StoreUnsafe(ref indexBase);
                    for (int i = 0; i < Vector256<uint>.Count; i++)
                    {
                        ++histo[(int)indices[i]];
                    }
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                for (; x + (uint)Vector128<uint>.Count <= width; x += (uint)Vector128<uint>.Count)
                {
                    operation.Index(Vector128.LoadUnsafe(ref row, x)).StoreUnsafe(ref indexBase);
                    for (int i = 0; i < Vector128<uint>.Count; i++)
                    {
                        ++histo[(int)indices[i]];
                    }
                }
            }

            for (; x < width; x++)
            {
                ++histo[operation.Index(Unsafe.Add(ref row, x))];
            }
        }
    }

    /// <summary>
    /// Gets the blue channel after the color transform: blue - delta(green) - delta(red).
    /// </summary>
    private readonly struct BlueIndexOperator : IColorIndexOperator
    {
        /// <summary>
        /// The green-to-blue multiplier.
        /// </summary>
        private readonly sbyte greenToBlue;

        /// <summary>
        /// The red-to-blue multiplier.
        /// </summary>
        private readonly sbyte redToBlue;

        /// <summary>
        /// Initializes a new instance of the <see cref="BlueIndexOperator"/> struct.
        /// </summary>
        /// <param name="greenToBlue">The green-to-blue multiplier.</param>
        /// <param name="redToBlue">The red-to-blue multiplier.</param>
        public BlueIndexOperator(int greenToBlue, int redToBlue)
        {
            this.greenToBlue = (sbyte)greenToBlue;
            this.redToBlue = (sbyte)redToBlue;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Index(uint argb) => LosslessUtils.TransformColorBlue(this.greenToBlue, this.redToBlue, argb);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector128<uint> Index(Vector128<uint> argb)
        {
            // Green is in the high byte of the low 16-bit lane already. The shift by 8 moves red there.
            Vector128<uint> highByte = Vector128.Create(0x0000ff00u);
            Vector128<short> greenDelta = Vector128_.MultiplyHigh((argb & highByte).AsInt16(), Vector128.Create(LosslessUtils.Cst5b(this.greenToBlue)));
            Vector128<short> redDelta = Vector128_.MultiplyHigh(((argb >>> 8) & highByte).AsInt16(), Vector128.Create(LosslessUtils.Cst5b(this.redToBlue)));
            return (argb - greenDelta.AsUInt32() - redDelta.AsUInt32()) & Vector128.Create(0xffu);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector256<uint> Index(Vector256<uint> argb)
        {
            // The same lane layout as the 128-bit form.
            Vector256<uint> highByte = Vector256.Create(0x0000ff00u);
            Vector256<short> greenDelta = Vector256_.MultiplyHigh((argb & highByte).AsInt16(), Vector256.Create(LosslessUtils.Cst5b(this.greenToBlue)));
            Vector256<short> redDelta = Vector256_.MultiplyHigh(((argb >>> 8) & highByte).AsInt16(), Vector256.Create(LosslessUtils.Cst5b(this.redToBlue)));
            return (argb - greenDelta.AsUInt32() - redDelta.AsUInt32()) & Vector256.Create(0xffu);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector512<uint> Index(Vector512<uint> argb)
        {
            // The same lane layout as the 128-bit form.
            Vector512<uint> highByte = Vector512.Create(0x0000ff00u);
            Vector512<short> greenDelta = Vector512_.MultiplyHigh((argb & highByte).AsInt16(), Vector512.Create(LosslessUtils.Cst5b(this.greenToBlue)));
            Vector512<short> redDelta = Vector512_.MultiplyHigh(((argb >>> 8) & highByte).AsInt16(), Vector512.Create(LosslessUtils.Cst5b(this.redToBlue)));
            return (argb - greenDelta.AsUInt32() - redDelta.AsUInt32()) & Vector512.Create(0xffu);
        }
    }

    /// <summary>
    /// Gets the red channel after the color transform: red - delta(green).
    /// </summary>
    private readonly struct RedIndexOperator : IColorIndexOperator
    {
        /// <summary>
        /// The green-to-red multiplier.
        /// </summary>
        private readonly sbyte greenToRed;

        /// <summary>
        /// Initializes a new instance of the <see cref="RedIndexOperator"/> struct.
        /// </summary>
        /// <param name="greenToRed">The green-to-red multiplier.</param>
        public RedIndexOperator(int greenToRed) => this.greenToRed = (sbyte)greenToRed;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Index(uint argb) => LosslessUtils.TransformColorRed(this.greenToRed, argb);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector128<uint> Index(Vector128<uint> argb)
        {
            // Green is in the high byte of the low 16-bit lane. The shift by 16 moves red to the low byte.
            Vector128<uint> green = argb & Vector128.Create(0x0000ff00u);
            Vector128<short> greenDelta = Vector128_.MultiplyHigh(green.AsInt16(), Vector128.Create(LosslessUtils.Cst5b(this.greenToRed)));
            return ((argb >>> 16) - greenDelta.AsUInt32()) & Vector128.Create(0xffu);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector256<uint> Index(Vector256<uint> argb)
        {
            // The same lane layout as the 128-bit form.
            Vector256<uint> green = argb & Vector256.Create(0x0000ff00u);
            Vector256<short> greenDelta = Vector256_.MultiplyHigh(green.AsInt16(), Vector256.Create(LosslessUtils.Cst5b(this.greenToRed)));
            return ((argb >>> 16) - greenDelta.AsUInt32()) & Vector256.Create(0xffu);
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector512<uint> Index(Vector512<uint> argb)
        {
            // The same lane layout as the 128-bit form.
            Vector512<uint> green = argb & Vector512.Create(0x0000ff00u);
            Vector512<short> greenDelta = Vector512_.MultiplyHigh(green.AsInt16(), Vector512.Create(LosslessUtils.Cst5b(this.greenToRed)));
            return ((argb >>> 16) - greenDelta.AsUInt32()) & Vector512.Create(0xffu);
        }
    }
}
