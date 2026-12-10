// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

/// <summary>
/// Maps each destination pixel center to a source pixel with integer arithmetic.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
/// <remarks>
/// Clipping limits the destination pixels that this operation writes. The full rectangle defines the sample positions.
/// </remarks>
internal readonly struct ResizeNearestNeighborOperation<TPixel> : IRowOperation
    where TPixel : unmanaged, IPixel<TPixel>
{
    private readonly Rectangle sourceBounds;
    private readonly Rectangle destinationBounds;
    private readonly Rectangle interest;
    private readonly int firstSourceColumn;
    private readonly long firstColumnRemainder;
    private readonly int columnStep;
    private readonly long columnRemainderStep;
    private readonly long columnDivisor;
    private readonly Buffer2D<TPixel> source;
    private readonly Buffer2D<TPixel> destination;

    /// <summary>
    /// Initializes a new instance of the <see cref="ResizeNearestNeighborOperation{TPixel}"/> struct.
    /// </summary>
    /// <param name="sourceBounds">The source rectangle.</param>
    /// <param name="destinationBounds">The destination rectangle before clipping.</param>
    /// <param name="interest">The destination rectangle after clipping.</param>
    /// <param name="source">The source pixels.</param>
    /// <param name="destination">The destination pixels.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    public ResizeNearestNeighborOperation(
        Rectangle sourceBounds,
        Rectangle destinationBounds,
        Rectangle interest,
        Buffer2D<TPixel> source,
        Buffer2D<TPixel> destination)
    {
        this.sourceBounds = sourceBounds;
        this.destinationBounds = destinationBounds;
        this.interest = interest;
        this.source = source;
        this.destination = destination;

        this.firstSourceColumn = sourceBounds.Left + TransformUtilities.GetNearestNeighborIndex(
            interest.Left - destinationBounds.Left,
            sourceBounds.Width,
            destinationBounds.Width,
            out this.firstColumnRemainder);

        // Each output column adds twice the source width to the numerator.
        // The quotient and remainder let the pixel loop advance without a division.
        this.columnStep = Math.DivRem(sourceBounds.Width, destinationBounds.Width, out int remainder);
        this.columnRemainderStep = 2L * remainder;
        this.columnDivisor = 2L * destinationBounds.Width;
    }

    /// <inheritdoc />
    [MethodImpl(InliningOptions.ShortMethod)]
    public void Invoke(int y)
    {
        int sourceY = this.sourceBounds.Top + TransformUtilities.GetNearestNeighborIndex(
            y - this.destinationBounds.Top,
            this.sourceBounds.Height,
            this.destinationBounds.Height,
            out _);

        int sourceX = this.firstSourceColumn;
        long remainder = this.firstColumnRemainder;
        Span<TPixel> sourceRow = this.source.DangerousGetRowSpan(sourceY);
        Span<TPixel> targetRow = this.destination.DangerousGetRowSpan(y).Slice(this.interest.Left, this.interest.Width);

        for (int i = 0; i < targetRow.Length; i++)
        {
            targetRow[i] = sourceRow[sourceX];
            sourceX += this.columnStep;
            remainder += this.columnRemainderStep;

            // If the remainder is at least the divisor, the index advances by one more column.
            if (remainder >= this.columnDivisor)
            {
                remainder -= this.columnDivisor;
                sourceX++;
            }
        }
    }
}
