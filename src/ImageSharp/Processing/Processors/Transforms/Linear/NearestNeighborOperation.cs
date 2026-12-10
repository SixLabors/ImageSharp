// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

/// <summary>
/// Copies the source pixels that contain the projected destination centers.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
internal readonly struct NearestNeighborOperation<TPixel> : IRowOperation
    where TPixel : unmanaged, IPixel<TPixel>
{
    private const int BlockLength = 64;

    private readonly Buffer2D<TPixel> source;
    private readonly Memory<TPixel> sourceMemory;
    private readonly int sourceStride;
    private readonly bool isContiguous;
    private readonly Rectangle bounds;
    private readonly Buffer2D<TPixel> destination;
    private readonly TransformProjection projection;

    /// <summary>
    /// Initializes a new instance of the <see cref="NearestNeighborOperation{TPixel}"/> struct.
    /// </summary>
    /// <param name="source">The source pixels.</param>
    /// <param name="bounds">The source rectangle to sample.</param>
    /// <param name="destination">The destination pixels.</param>
    /// <param name="projection">The inverse map from destination centers to source edge coordinates.</param>
    public NearestNeighborOperation(
        Buffer2D<TPixel> source,
        Rectangle bounds,
        Buffer2D<TPixel> destination,
        TransformProjection projection)
    {
        this.source = source;
        this.isContiguous = source.DangerousTryGetSingleMemory(out this.sourceMemory);
        this.sourceStride = source.Width;
        this.bounds = bounds;
        this.destination = destination;
        this.projection = projection;
    }

    /// <inheritdoc/>
    public void Invoke(int y)
    {
        Span<TPixel> destinationRow = this.destination.DangerousGetRowSpan(y);
        TransformProjection.Row row = this.projection.GetRow(y);

        // Project one cache-resident block of destination columns at a time using the shared
        // TransformProjection pipeline, then copy each in-bounds source pixel.
        InlineArray64<double> edgeXBuffer = default;
        InlineArray64<double> edgeYBuffer = default;
        Span<double> edgeX = edgeXBuffer;
        Span<double> edgeY = edgeYBuffer;

        if (this.isContiguous)
        {
            this.CopyContiguous(destinationRow, in row, edgeX, edgeY);
            return;
        }

        this.CopyDiscontiguous(destinationRow, in row, edgeX, edgeY);
    }

    /// <summary>
    /// Samples projected blocks from a contiguous source buffer using direct offset addressing.
    /// </summary>
    /// <param name="destinationRow">The destination row span.</param>
    /// <param name="row">The prepared row projection.</param>
    /// <param name="edgeX">Scratch storage for projected source X edge coordinates.</param>
    /// <param name="edgeY">Scratch storage for projected source Y edge coordinates.</param>
    private void CopyContiguous(
        Span<TPixel> destinationRow,
        in TransformProjection.Row row,
        Span<double> edgeX,
        Span<double> edgeY)
    {
        ReadOnlySpan<TPixel> sourceSpan = this.sourceMemory.Span;
        int width = destinationRow.Length;
        int stride = this.sourceStride;
        double minX = this.bounds.Left;
        double maxX = this.bounds.Right;
        double minY = this.bounds.Top;
        double maxY = this.bounds.Bottom;

        for (int x = 0; x < width; x += BlockLength)
        {
            int count = Math.Min(BlockLength, width - x);
            Span<double> blockX = edgeX[..count];
            Span<double> blockY = edgeY[..count];
            row.Project(x, blockX, blockY);

            Span<TPixel> destinationBlock = destinationRow.Slice(x, count);

            // All three spans have length count, so the JIT removes loop bounds checks.
            for (int i = 0; i < destinationBlock.Length; i++)
            {
                double ex = blockX[i];
                double ey = blockY[i];

                if (ex >= minX && ex < maxX && ey >= minY && ey < maxY)
                {
                    // Truncation selects the containing pixel because source coordinates inside the image are nonnegative.
                    int sx = double.ConvertToIntegerNative<int>(ex);
                    int sy = double.ConvertToIntegerNative<int>(ey);
                    destinationBlock[i] = sourceSpan[(sy * stride) + sx];
                }
            }
        }
    }

    /// <summary>
    /// Samples projected blocks from a segmented source buffer row by row.
    /// </summary>
    /// <param name="destinationRow">The destination row span.</param>
    /// <param name="row">The prepared row projection.</param>
    /// <param name="edgeX">Scratch storage for projected source X edge coordinates.</param>
    /// <param name="edgeY">Scratch storage for projected source Y edge coordinates.</param>
    private void CopyDiscontiguous(
        Span<TPixel> destinationRow,
        in TransformProjection.Row row,
        Span<double> edgeX,
        Span<double> edgeY)
    {
        Rectangle bounds = this.bounds;
        int width = destinationRow.Length;

        for (int x = 0; x < width; x += BlockLength)
        {
            int count = Math.Min(BlockLength, width - x);
            Span<double> blockX = edgeX[..count];
            Span<double> blockY = edgeY[..count];
            row.Project(x, blockX, blockY);

            Span<TPixel> destinationBlock = destinationRow.Slice(x, count);

            for (int i = 0; i < destinationBlock.Length; i++)
            {
                if (TransformUtilities.TryGetNearestNeighborIndices(blockX[i], blockY[i], bounds, out int sx, out int sy))
                {
                    destinationBlock[i] = this.source.DangerousGetRowSpan(sy)[sx];
                }
            }
        }
    }
}
