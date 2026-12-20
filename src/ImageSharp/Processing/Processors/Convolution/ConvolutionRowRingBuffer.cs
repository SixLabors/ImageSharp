// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Convolution;

/// <summary>
/// Manages a per-worker sliding ring buffer of horizontally padded <see cref="Vector4"/> rows for 2D spatial filters.
/// </summary>
/// <remarks>
/// Shared by <see cref="ConvolutionProcessor{TPixel}"/>, <see cref="Convolution2DProcessor{TPixel}"/>,
/// <see cref="EdgeDetectorCompassProcessor{TPixel}"/>, and <see cref="MedianBlurProcessor{TPixel}"/>.
/// Assigning each unmapped row coordinate <c>y</c> to ring slot <c>Numerics.Modulo(y, kernelHeight)</c> keeps
/// <c>kernelHeight - 1</c> already-converted rows in place when advancing by one output row, so each source row
/// converts pixels to <see cref="Vector4"/> once per worker strip.
/// </remarks>
internal readonly ref struct ConvolutionRowRingBuffer
{
    /// <summary>
    /// Sentinel value marking a ring-buffer slot as empty (distinct from valid rows <c>&gt;= 0</c> and out-of-bounds <c>-1</c>).
    /// </summary>
    private const int EmptySlotSentinel = -2;

    private readonly Span<Vector4> storage;
    private readonly int kernelHeight;
    private readonly int width;
    private readonly int leftPad;
    private readonly int rightPad;
    private readonly int rowStride;
    private readonly IMemoryOwner<int>? rentedSlots;
    private readonly Span<int> slotSourceRow;
    private readonly Span<int> slotOrder;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConvolutionRowRingBuffer"/> struct.
    /// </summary>
    /// <param name="allocator">The memory allocator used for fallback slot storage when <paramref name="stackSlots"/> is empty.</param>
    /// <param name="storage">The worker scratch buffer of length at least <c>kernelHeight * (leftPad + width + rightPad)</c>.</param>
    /// <param name="stackSlots">
    /// Caller-provided stack storage of length <c>2 * kernelHeight</c> when small, or empty to allocate via <paramref name="allocator"/>.
    /// </param>
    /// <param name="width">The processing rectangle width.</param>
    /// <param name="kernelHeight">The kernel height.</param>
    /// <param name="leftPad">The horizontal left padding count (<c>anchorX</c>).</param>
    /// <param name="rightPad">The horizontal right padding count (<c>kernelWidth - 1 - anchorX</c>).</param>
    public ConvolutionRowRingBuffer(
        MemoryAllocator allocator,
        Span<Vector4> storage,
        Span<int> stackSlots,
        int width,
        int kernelHeight,
        int leftPad,
        int rightPad)
    {
        this.width = width;
        this.kernelHeight = kernelHeight;
        this.leftPad = leftPad;
        this.rightPad = rightPad;
        this.rowStride = leftPad + width + rightPad;
        this.storage = storage[..(kernelHeight * this.rowStride)];

        int slotCount = kernelHeight * 2;
        if (stackSlots.Length >= slotCount)
        {
            this.rentedSlots = null;
            this.slotSourceRow = stackSlots[..kernelHeight];
            this.slotOrder = stackSlots.Slice(kernelHeight, kernelHeight);
        }
        else
        {
            this.rentedSlots = allocator.Allocate<int>(slotCount);
            Span<int> rentedSpan = this.rentedSlots.Memory.Span;
            this.slotSourceRow = rentedSpan[..kernelHeight];
            this.slotOrder = rentedSpan.Slice(kernelHeight, kernelHeight);
        }

        this.slotSourceRow.Fill(EmptySlotSentinel);
    }

    /// <summary>
    /// Gets the flat ring-buffer storage containing <c>kernelHeight</c> padded rows.
    /// </summary>
    public ReadOnlySpan<Vector4> Rows => this.storage;

    /// <summary>
    /// Gets the number of <see cref="Vector4"/> elements per padded row.
    /// </summary>
    public int RowStride => this.rowStride;

    /// <summary>
    /// Gets the physical ring-buffer slot index for each kernel row, or <c>-1</c> when out of bounds under <see cref="BorderWrappingMode.None"/>.
    /// </summary>
    public ReadOnlySpan<int> SlotOrder => this.slotOrder;

    /// <summary>
    /// Advances the ring buffer to output row <paramref name="localY"/>, converting only newly entering source rows.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="configuration">The pixel-conversion configuration.</param>
    /// <param name="sourcePixels">The unmodified source pixel buffer.</param>
    /// <param name="bounds">The processing rectangle in frame coordinates.</param>
    /// <param name="localY">The zero-based output row index within <paramref name="bounds"/>.</param>
    /// <param name="anchorY">The vertical kernel anchor index.</param>
    /// <param name="preserveAlpha">Whether the filter keeps the original alpha and uses straight RGB. Otherwise, it uses associated RGB.</param>
    /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
    /// <param name="borderWrapModeY">The vertical border wrapping mode.</param>
    public void PopulateRow<TPixel>(
        Configuration configuration,
        Buffer2D<TPixel> sourcePixels,
        Rectangle bounds,
        int localY,
        int anchorY,
        bool preserveAlpha,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int boundsX = bounds.X;
        int boundsY = bounds.Y;
        int height = bounds.Height;
        int startUnmappedY = localY - anchorY;
        int slot = Numerics.Modulo(startUnmappedY, this.kernelHeight);

        for (int ky = 0; ky < this.kernelHeight; ky++)
        {
            int srcLocalY = ConvolutionBorder.MapIndex(startUnmappedY + ky, height, borderWrapModeY);
            if (srcLocalY < 0)
            {
                this.slotOrder[ky] = -1;
            }
            else
            {
                this.slotOrder[ky] = slot;

                if (this.slotSourceRow[slot] != srcLocalY)
                {
                    Span<Vector4> paddedRow = this.storage.Slice(slot * this.rowStride, this.rowStride);
                    Span<Vector4> interior = paddedRow.Slice(this.leftPad, this.width);
                    ReadOnlySpan<TPixel> sourceRow = sourcePixels.DangerousGetRowSpan(boundsY + srcLocalY).Slice(boundsX, this.width);

                    if (preserveAlpha)
                    {
                        PixelOperations<TPixel>.Instance.ToVector4(configuration, sourceRow, interior, PixelVectorRepresentation.UnassociatedNormalized);
                    }
                    else
                    {
                        PixelOperations<TPixel>.Instance.ToVector4(configuration, sourceRow, interior, PixelVectorRepresentation.AssociatedNormalized);
                    }

                    ConvolutionBorder.FillHorizontalPadding(paddedRow, this.width, this.leftPad, this.rightPad, borderWrapModeX);
                    this.slotSourceRow[slot] = srcLocalY;
                }
            }

            slot++;
            if (slot == this.kernelHeight)
            {
                slot = 0;
            }
        }
    }

    /// <summary>
    /// Returns the already-converted interior row for kernel row <paramref name="anchorY"/> (the current output row).
    /// </summary>
    /// <param name="anchorY">The vertical kernel anchor index.</param>
    /// <returns>The interior <see cref="Vector4"/> span for the current output row.</returns>
    public ReadOnlySpan<Vector4> GetAnchorRow(int anchorY)
        => this.storage.Slice((this.slotOrder[anchorY] * this.rowStride) + this.leftPad, this.width);

    /// <summary>
    /// Releases any fallback slot-index buffer allocated for large kernels.
    /// </summary>
    public void Dispose() => this.rentedSlots?.Dispose();

    /// <summary>
    /// Commits a compact output buffer sized to <paramref name="interest"/> back into <paramref name="source"/>.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="source">The destination frame.</param>
    /// <param name="targetPixels">The compact output buffer sized to <paramref name="interest"/>.</param>
    /// <param name="interest">The processed rectangle within <paramref name="source"/>.</param>
    public static void CommitTarget<TPixel>(ImageFrame<TPixel> source, Buffer2D<TPixel> targetPixels, Rectangle interest)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Full-frame processing swaps backing buffers in O(1); sub-rectangles copy only the processed rows back.
        if (interest == source.Bounds)
        {
            Buffer2D<TPixel>.SwapOrCopyContent(source.PixelBuffer, targetPixels);
            return;
        }

        int boundsX = interest.X;
        int boundsY = interest.Y;
        int width = interest.Width;
        int height = interest.Height;

        for (int y = 0; y < height; y++)
        {
            targetPixels.DangerousGetRowSpan(y).CopyTo(source.PixelBuffer.DangerousGetRowSpan(boundsY + y).Slice(boundsX, width));
        }
    }
}
