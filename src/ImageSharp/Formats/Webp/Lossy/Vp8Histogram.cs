// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Summarizes the coefficient distribution of one prediction candidate during macroblock analysis.
/// This is a value type so that mode analysis, which evaluates several candidates per macroblock,
/// does not allocate. Create instances with <c>new()</c> rather than <see langword="default"/>:
/// the constructor sets the last-non-zero index to 1, which the alpha computation of an
/// accumulated histogram expects.
/// </summary>
internal struct Vp8Histogram
{
    /// <summary>
    /// Size of histogram used by CollectHistogram.
    /// </summary>
    private const int MaxCoeffThresh = 31;

    /// <summary>
    /// The largest count of any bin.
    /// </summary>
    private int maxValue;

    /// <summary>
    /// The index of the last bin with a non-zero count. The value is at least 1.
    /// </summary>
    private int lastNonZero;

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8Histogram" /> struct.
    /// </summary>
    public Vp8Histogram()
    {
        this.maxValue = 0;
        this.lastNonZero = 1;
    }

    /// <summary>
    /// Gets the alpha of the histogram: AlphaScale * lastNonZero / maxValue, or 0 when the largest bin count is at most 1.
    /// </summary>
    /// <returns>The alpha value. This method does not clip it.</returns>
    public readonly int GetAlpha()
    {
        // 'alpha' will later be clipped to [0..MAX_ALPHA] range, clamping outer
        // values which happen to be mostly noise. This leaves the maximum precision
        // for handling the useful small values which contribute most.
        int maxValue = this.maxValue;
        int lastNonZero = this.lastNonZero;
        int alpha = maxValue > 1 ? WebpConstants.AlphaScale * lastNonZero / maxValue : 0;
        return alpha;
    }

    /// <summary>
    /// Sets this histogram from the forward transform coefficients of the difference between the reference and the
    /// prediction, for the 4x4 blocks from <paramref name="startBlock"/> up to, but not including, <paramref name="endBlock"/>.
    /// </summary>
    /// <remarks>
    /// The luma blocks 0 to 15 and the chroma blocks 16 to 23 come in pairs of horizontally adjacent blocks, from an even index. Each pair uses one
    /// two-block forward transform. A range of one block uses the one-block transform.
    /// </remarks>
    /// <param name="reference">The source samples.</param>
    /// <param name="pred">The predicted samples.</param>
    /// <param name="startBlock">The index of the first 4x4 block.</param>
    /// <param name="endBlock">The index after the last 4x4 block.</param>
    public void CollectHistogram(Span<byte> reference, Span<byte> pred, int startBlock, int endBlock)
    {
        // The forward transforms write all entries of scratch and output before they read them. The default value of an
        // inline array is zero, which the distribution counts need. MaxCoeffThresh + 1 is 32 bins.
        InlineArray16<int> scratch = default;
        InlineArray32<short> output = default;
        InlineArray32<int> distribution = default;

        ref byte referenceRef = ref MemoryMarshal.GetReference(reference);
        ref byte predRef = ref MemoryMarshal.GetReference(pred);
        ref short outputRef = ref output[0];
        ref int scratchRef = ref scratch[0];
        for (int j = startBlock; j < endBlock; j += 2)
        {
            nuint offset = (nuint)WebpLookupTables.Vp8DspScan[j];
            nuint coefficients = 16;
            if (endBlock - j >= 2)
            {
                Vp8Encoding.FTransform2<Vp8Encoding.AdjacentSourceOperator>(
                    ref Unsafe.Add(ref referenceRef, offset),
                    ref Unsafe.Add(ref predRef, offset),
                    ref outputRef,
                    ref Unsafe.Add(ref outputRef, (nuint)16),
                    ref scratchRef);

                coefficients = 32;
            }
            else
            {
                Vp8Encoding.FTransform(ref Unsafe.Add(ref referenceRef, offset), ref Unsafe.Add(ref predRef, offset), ref outputRef, ref scratchRef);
            }

            CountBins(ref outputRef, coefficients, ref distribution[0]);
        }

        this.SetHistogramData(distribution);
    }

    /// <summary>
    /// Adds the bin of each coefficient to the distribution. The widest accelerated width runs first, then the narrower widths and
    /// the scalar form take the rest. The coefficients of one or two blocks are contiguous, so a 512-bit vector takes two blocks and
    /// a 256-bit vector one block.
    /// </summary>
    /// <remarks>
    /// Most bins are 0. The zero lanes of each vector add to the count of bin 0 with one population count, and only the other lanes
    /// add one by one. The counts are the same as with one increment for each coefficient.
    /// </remarks>
    /// <param name="coefficients">The first coefficient. It receives the bins.</param>
    /// <param name="count">The number of coefficients: 16 or 32.</param>
    /// <param name="distribution">The count of bin 0. The counts of the bins 0 to <see cref="MaxCoeffThresh"/> follow it.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void CountBins(ref short coefficients, nuint count, ref int distribution)
    {
        // The bins are stored over the coefficients, so the non-zero lanes read their bins back as scalars.
        nuint i = 0;
        int zeros = 0;
        if (Vector512.IsHardwareAccelerated)
        {
            for (; i + (uint)Vector512<short>.Count <= count; i += (uint)Vector512<short>.Count)
            {
                Vector512<short> bins = BinOperator.Bin(Vector512.LoadUnsafe(ref coefficients, i));
                bins.StoreUnsafe(ref coefficients, i);
                ulong zeroLanes = BinOperator.GetZeroLanes(bins);
                zeros += BitOperations.PopCount(zeroLanes);
                CountLanes(~zeroLanes & uint.MaxValue, ref Unsafe.Add(ref coefficients, i), ref distribution);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            for (; i + (uint)Vector256<short>.Count <= count; i += (uint)Vector256<short>.Count)
            {
                Vector256<short> bins = BinOperator.Bin(Vector256.LoadUnsafe(ref coefficients, i));
                bins.StoreUnsafe(ref coefficients, i);
                uint zeroLanes = BinOperator.GetZeroLanes(bins);
                zeros += BitOperations.PopCount(zeroLanes);
                CountLanes(~zeroLanes & ushort.MaxValue, ref Unsafe.Add(ref coefficients, i), ref distribution);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; i + (uint)Vector128<short>.Count <= count; i += (uint)Vector128<short>.Count)
            {
                Vector128<short> bins = BinOperator.Bin(Vector128.LoadUnsafe(ref coefficients, i));
                bins.StoreUnsafe(ref coefficients, i);
                uint zeroLanes = BinOperator.GetZeroLanes(bins);
                zeros += BitOperations.PopCount(zeroLanes);
                CountLanes(~zeroLanes & byte.MaxValue, ref Unsafe.Add(ref coefficients, i), ref distribution);
            }
        }

        distribution += zeros;
        for (; i < count; i++)
        {
            Unsafe.Add(ref distribution, (nuint)BinOperator.Bin(Unsafe.Add(ref coefficients, i)))++;
        }
    }

    /// <summary>
    /// Adds one to the count of the bin of each selected lane.
    /// </summary>
    /// <param name="lanes">The mask of the selected lanes: bit i selects lane i.</param>
    /// <param name="bins">The bin of the first lane.</param>
    /// <param name="distribution">The count of bin 0.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void CountLanes(ulong lanes, ref short bins, ref int distribution)
    {
        while (lanes != 0)
        {
            nuint lane = (nuint)BitOperations.TrailingZeroCount(lanes);
            Unsafe.Add(ref distribution, (nuint)(ushort)Unsafe.Add(ref bins, lane))++;
            lanes &= lanes - 1;
        }
    }

    /// <summary>
    /// Raises the maximum value and the last-non-zero index of <paramref name="other"/> to those of this
    /// histogram, so that <paramref name="other"/> accumulates the best candidate of every block.
    /// </summary>
    /// <param name="other">The accumulated histogram to merge into.</param>
    public readonly void Merge(ref Vp8Histogram other)
    {
        if (this.maxValue > other.maxValue)
        {
            other.maxValue = this.maxValue;
        }

        if (this.lastNonZero > other.lastNonZero)
        {
            other.lastNonZero = this.lastNonZero;
        }
    }

    /// <summary>
    /// Sets the largest bin count and the index of the last non-zero bin from <paramref name="distribution"/>.
    /// The last-non-zero index is 1 when no bin above 0 is non-zero.
    /// </summary>
    /// <param name="distribution">The count of each bin. It holds at least MaxCoeffThresh + 1 entries.</param>
    private void SetHistogramData(ReadOnlySpan<int> distribution)
    {
        int maxValue = 0;
        int lastNonZero = 1;
        for (int k = 0; k <= MaxCoeffThresh; ++k)
        {
            int value = distribution[k];
            if (value > 0)
            {
                if (value > maxValue)
                {
                    maxValue = value;
                }

                lastNonZero = k;
            }
        }

        this.maxValue = maxValue;
        this.lastNonZero = lastNonZero;
    }

    /// <summary>
    /// Limits <paramref name="v"/> to at most <paramref name="max"/>.
    /// </summary>
    /// <param name="v">The value to limit.</param>
    /// <param name="max">The upper limit.</param>
    /// <returns>The smaller of <paramref name="v"/> and <paramref name="max"/>.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int ClipMax(int v, int max) => v > max ? max : v;

    /// <summary>
    /// Maps forward transform coefficients to histogram bins: min(abs(coefficient) &gt;&gt; 3, MaxCoeffThresh).
    /// </summary>
    /// <remarks>
    /// Each overload gives the same bins. The absolute value is read as unsigned 16-bit, so the absolute value of -32768 is 32768, as
    /// in the 32-bit scalar arithmetic, and its bin is MaxCoeffThresh.
    /// </remarks>
    private static class BinOperator
    {
        /// <summary>
        /// Gets the bin of one coefficient.
        /// </summary>
        /// <param name="coefficient">The coefficient.</param>
        /// <returns>The bin.</returns>
        [MethodImpl(InliningOptions.ShortMethod)]
        public static int Bin(short coefficient) => ClipMax(Math.Abs((int)coefficient) >> 3, MaxCoeffThresh);

        /// <summary>
        /// Gets the bin of each of eight coefficients.
        /// </summary>
        /// <param name="coefficients">The coefficients, one in each lane.</param>
        /// <returns>The bins, one in each lane.</returns>
        [MethodImpl(InliningOptions.ShortMethod)]
        public static Vector128<short> Bin(Vector128<short> coefficients)
            => Vector128.Min(Vector128.Abs(coefficients).AsUInt16() >>> 3, Vector128.Create((ushort)MaxCoeffThresh)).AsInt16();

        /// <summary>
        /// Gets the bin of each of sixteen coefficients.
        /// </summary>
        /// <param name="coefficients">The coefficients, one in each lane.</param>
        /// <returns>The bins, one in each lane.</returns>
        [MethodImpl(InliningOptions.ShortMethod)]
        public static Vector256<short> Bin(Vector256<short> coefficients)
            => Vector256.Min(Vector256.Abs(coefficients).AsUInt16() >>> 3, Vector256.Create((ushort)MaxCoeffThresh)).AsInt16();

        /// <summary>
        /// Gets the bin of each of thirty-two coefficients.
        /// </summary>
        /// <param name="coefficients">The coefficients, one in each lane.</param>
        /// <returns>The bins, one in each lane.</returns>
        [MethodImpl(InliningOptions.ShortMethod)]
        public static Vector512<short> Bin(Vector512<short> coefficients)
            => Vector512.Min(Vector512.Abs(coefficients).AsUInt16() >>> 3, Vector512.Create((ushort)MaxCoeffThresh)).AsInt16();

        /// <summary>
        /// Gets the mask of the lanes with bin 0 among eight bins.
        /// </summary>
        /// <param name="bins">The bins.</param>
        /// <returns>The mask: bit i is set when lane i has bin 0.</returns>
        [MethodImpl(InliningOptions.ShortMethod)]
        public static uint GetZeroLanes(Vector128<short> bins) => Vector128.Equals(bins, Vector128<short>.Zero).ExtractMostSignificantBits();

        /// <summary>
        /// Gets the mask of the lanes with bin 0 among sixteen bins.
        /// </summary>
        /// <param name="bins">The bins.</param>
        /// <returns>The mask: bit i is set when lane i has bin 0.</returns>
        [MethodImpl(InliningOptions.ShortMethod)]
        public static uint GetZeroLanes(Vector256<short> bins) => Vector256.Equals(bins, Vector256<short>.Zero).ExtractMostSignificantBits();

        /// <summary>
        /// Gets the mask of the lanes with bin 0 among thirty-two bins.
        /// </summary>
        /// <param name="bins">The bins.</param>
        /// <returns>The mask: bit i is set when lane i has bin 0.</returns>
        [MethodImpl(InliningOptions.ShortMethod)]
        public static ulong GetZeroLanes(Vector512<short> bins) => Vector512.Equals(bins, Vector512<short>.Zero).ExtractMostSignificantBits();
    }
}
