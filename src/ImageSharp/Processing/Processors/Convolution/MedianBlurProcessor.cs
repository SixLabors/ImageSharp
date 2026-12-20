// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Convolution;

/// <summary>
/// Applies a median filter.
/// </summary>
/// <remarks>The processor limits the radius to 31 pixels.</remarks>
public sealed class MedianBlurProcessor : IImageProcessor
{
    /// <summary>
    /// The largest window is 63 by 63 pixels. Four channels of float samples fit in 64 KiB per worker.
    /// </summary>
    private const int MaximumRadius = 31;

    /// <summary>
    /// Initializes a new instance of the <see cref="MedianBlurProcessor"/> class.
    /// </summary>
    /// <param name="radius">The radius value representing the size of the area to filter over.</param>
    /// <param name="preserveAlpha">Whether the original alpha channel is preserved instead of being filtered.</param>
    public MedianBlurProcessor(int radius, bool preserveAlpha)
        : this(radius, preserveAlpha, BorderWrappingMode.Repeat, BorderWrappingMode.Repeat)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="MedianBlurProcessor"/> class.
    /// </summary>
    /// <param name="radius">The radius value representing the size of the area to filter over.</param>
    /// <param name="preserveAlpha">Whether the original alpha channel is preserved instead of being filtered.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.</param>
    public MedianBlurProcessor(
        int radius,
        bool preserveAlpha,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
    {
        Guard.MustBeGreaterThanOrEqualTo(radius, 0, nameof(radius));

        this.Radius = Math.Min(radius, MaximumRadius);
        this.PreserveAlpha = preserveAlpha;
        this.BorderWrapModeX = borderWrapModeX;
        this.BorderWrapModeY = borderWrapModeY;
    }

    /// <summary>
    /// Gets the radius of the area to find the median of.
    /// </summary>
    public int Radius { get; }

    /// <summary>
    /// Gets a value indicating whether the original alpha channel is preserved instead of being filtered.
    /// </summary>
    public bool PreserveAlpha { get; }

    /// <summary>
    /// Gets the <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the X direction.
    /// </summary>
    public BorderWrappingMode BorderWrapModeX { get; }

    /// <summary>
    /// Gets the <see cref="BorderWrappingMode"/> to use when mapping pixels outside the border in the Y direction.
    /// </summary>
    public BorderWrappingMode BorderWrapModeY { get; }

    /// <inheritdoc />
    public IImageProcessor<TPixel> CreatePixelSpecificProcessor<TPixel>(Configuration configuration, Image<TPixel> source, Rectangle sourceRectangle)
        where TPixel : unmanaged, IPixel<TPixel>
        => new MedianBlurProcessor<TPixel>(configuration, this, source, sourceRectangle);

    /// <summary>
    /// Computes per-channel medians for one output row from the padded sliding ring buffer.
    /// Kept on this non-generic type so JIT and NativeAOT compile the row loop and inlined QuickSelect once across all pixel formats.
    /// </summary>
    /// <param name="ringRows">The flat ring buffer holding horizontally padded <see cref="Vector4"/> rows.</param>
    /// <param name="rowStride">The number of <see cref="Vector4"/> elements per padded row in <paramref name="ringRows"/>.</param>
    /// <param name="slotOrder">The physical ring-buffer slot index for each kernel row, or <c>-1</c> when out of bounds.</param>
    /// <param name="centerRow">The unpadded center source row used to preserve alpha when <paramref name="preserveAlpha"/> is <see langword="true"/>.</param>
    /// <param name="kernelSize">The square window width and height (<c>2 * radius + 1</c>).</param>
    /// <param name="preserveAlpha">Whether to preserve the original center-pixel alpha instead of filtering alpha.</param>
    /// <param name="rChannel">Caller-owned scratch buffer of length <c>kernelSize * kernelSize</c> for red samples.</param>
    /// <param name="gChannel">Caller-owned scratch buffer of length <c>kernelSize * kernelSize</c> for green samples.</param>
    /// <param name="bChannel">Caller-owned scratch buffer of length <c>kernelSize * kernelSize</c> for blue samples.</param>
    /// <param name="aChannel">
    /// Caller-owned scratch buffer of length <c>kernelSize * kernelSize</c> for alpha samples,
    /// or empty when <paramref name="preserveAlpha"/> is <see langword="true"/>.
    /// </param>
    /// <param name="targetRow">The destination row receiving the filtered <see cref="Vector4"/> pixels.</param>
    internal static void FilterRow(
        ReadOnlySpan<Vector4> ringRows,
        int rowStride,
        ReadOnlySpan<int> slotOrder,
        ReadOnlySpan<Vector4> centerRow,
        int kernelSize,
        bool preserveAlpha,
        Span<float> rChannel,
        Span<float> gChannel,
        Span<float> bChannel,
        Span<float> aChannel,
        Span<Vector4> targetRow)
    {
        int width = targetRow.Length;
        ref Vector4 ringBase = ref MemoryMarshal.GetReference(ringRows);
        ref Vector4 targetBase = ref MemoryMarshal.GetReference(targetRow);
        ref Vector4 centerBase = ref MemoryMarshal.GetReference(centerRow);
        ref float rBase = ref MemoryMarshal.GetReference(rChannel);
        ref float gBase = ref MemoryMarshal.GetReference(gChannel);
        ref float bBase = ref MemoryMarshal.GetReference(bChannel);
        ref float aBase = ref MemoryMarshal.GetReference(aChannel);

        // Hoist preserveAlpha out of the per-sample gather loop so the inner kx loop runs branch-free.
        if (preserveAlpha)
        {
            for (int x = 0; x < width; x++)
            {
                int sampleIndex = 0;

                for (int ky = 0; ky < kernelSize; ky++)
                {
                    int slot = slotOrder[ky];
                    if (slot < 0)
                    {
                        // BorderWrappingMode.None treats out-of-bounds rows as transparent black (0, 0, 0, 0).
                        rChannel.Slice(sampleIndex, kernelSize).Clear();
                        gChannel.Slice(sampleIndex, kernelSize).Clear();
                        bChannel.Slice(sampleIndex, kernelSize).Clear();
                        sampleIndex += kernelSize;
                        continue;
                    }

                    ref Vector4 rowPtr = ref Unsafe.Add(ref ringBase, (uint)((slot * rowStride) + x));

                    for (int kx = 0; kx < kernelSize; kx++)
                    {
                        Vector4 sample = Unsafe.Add(ref rowPtr, (uint)kx);
                        Unsafe.Add(ref rBase, (uint)sampleIndex) = sample.X;
                        Unsafe.Add(ref gBase, (uint)sampleIndex) = sample.Y;
                        Unsafe.Add(ref bBase, (uint)sampleIndex) = sample.Z;
                        sampleIndex++;
                    }
                }

                float r = SelectMedian(rChannel);
                float g = SelectMedian(gChannel);
                float b = SelectMedian(bChannel);
                float a = Unsafe.Add(ref centerBase, (uint)x).W;
                Unsafe.Add(ref targetBase, (uint)x) = new Vector4(r, g, b, a);
            }
        }
        else
        {
            for (int x = 0; x < width; x++)
            {
                int sampleIndex = 0;

                for (int ky = 0; ky < kernelSize; ky++)
                {
                    int slot = slotOrder[ky];
                    if (slot < 0)
                    {
                        // BorderWrappingMode.None treats out-of-bounds rows as transparent black (0, 0, 0, 0).
                        rChannel.Slice(sampleIndex, kernelSize).Clear();
                        gChannel.Slice(sampleIndex, kernelSize).Clear();
                        bChannel.Slice(sampleIndex, kernelSize).Clear();
                        aChannel.Slice(sampleIndex, kernelSize).Clear();
                        sampleIndex += kernelSize;
                        continue;
                    }

                    ref Vector4 rowPtr = ref Unsafe.Add(ref ringBase, (uint)((slot * rowStride) + x));

                    for (int kx = 0; kx < kernelSize; kx++)
                    {
                        Vector4 sample = Unsafe.Add(ref rowPtr, (uint)kx);
                        Unsafe.Add(ref rBase, (uint)sampleIndex) = sample.X;
                        Unsafe.Add(ref gBase, (uint)sampleIndex) = sample.Y;
                        Unsafe.Add(ref bBase, (uint)sampleIndex) = sample.Z;
                        Unsafe.Add(ref aBase, (uint)sampleIndex) = sample.W;
                        sampleIndex++;
                    }
                }

                float r = SelectMedian(rChannel);
                float g = SelectMedian(gChannel);
                float b = SelectMedian(bChannel);
                float a = SelectMedian(aChannel);
                Unsafe.Add(ref targetBase, (uint)x) = new Vector4(r, g, b, a);
            }
        }
    }

    /// <summary>
    /// Selects the exact median element at index <c>values.Length &gt;&gt; 1</c> in O(N) average time using iterative QuickSelect.
    /// </summary>
    /// <param name="values">The channel samples to partition in place.</param>
    /// <returns>The median sample value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float SelectMedian(Span<float> values)
    {
        int left = 0;
        int right = values.Length - 1;
        int target = values.Length >> 1;
        ref float baseRef = ref MemoryMarshal.GetReference(values);

        // Iterative Hoare-style QuickSelect partitions only the half containing target,
        // avoiding the O(N log N) full sort previously performed on every channel of every pixel.
        while (left < right)
        {
            int mid = left + ((right - left) >> 1);
            float pivot = Unsafe.Add(ref baseRef, (uint)mid);
            int i = left;
            int j = right;

            while (i <= j)
            {
                while (Unsafe.Add(ref baseRef, (uint)i) < pivot)
                {
                    i++;
                }

                while (Unsafe.Add(ref baseRef, (uint)j) > pivot)
                {
                    j--;
                }

                if (i <= j)
                {
                    ref float a = ref Unsafe.Add(ref baseRef, (uint)i);
                    ref float b = ref Unsafe.Add(ref baseRef, (uint)j);
                    (b, a) = (a, b);
                    i++;
                    j--;
                }
            }

            if (target <= j)
            {
                right = j;
            }
            else if (target >= i)
            {
                left = i;
            }
            else
            {
                break;
            }
        }

        return Unsafe.Add(ref baseRef, (uint)target);
    }
}
