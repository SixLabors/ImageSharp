// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing.Processors.Convolution;

namespace SixLabors.ImageSharp.Processing.Processors.Transforms;

/// <summary>
/// Samples a transform in cache-resident strips and converts each block of associated colors to destination pixels.
/// </summary>
/// <typeparam name="TPixel">The pixel format.</typeparam>
/// <typeparam name="TResampler">The resampler type.</typeparam>
/// <typeparam name="TWeights">The weight operator.</typeparam>
internal readonly struct FilteredTransformOperation<TPixel, TResampler, TWeights> : IRowIntervalOperation<Vector4>
    where TPixel : unmanaged, IPixel<TPixel>
    where TResampler : struct, IResampler
    where TWeights : struct, TransformSampling.IWeightOperator<TResampler>
{
    private const int StripWidth = 128;
    private const int StripHeight = 32;

    private readonly Configuration configuration;
    private readonly bool compand;
    private readonly Buffer2D<TPixel> source;
    private readonly Memory<TPixel> sourceMemory;
    private readonly int sourceStride;
    private readonly bool isContiguous;
    private readonly Rectangle bounds;
    private readonly Buffer2D<TPixel> destination;
    private readonly TResampler sampler;
    private readonly TransformProjection projection;
    private readonly Rectangle target;
    private readonly Rectangle resizeGrid;
    private readonly TransformSampling.ResizeGridFilter gridFilter;
    private readonly TransformSampling.SamplingFilter filter;
    private readonly BorderWrappingMode borderWrapModeX;
    private readonly BorderWrappingMode borderWrapModeY;
    private readonly bool variableFilter;
    private readonly int outputBlockLength;
    private readonly int weightBufferLength;
    private readonly int regionBufferLength;
    private readonly int bufferLength;

    /// <summary>
    /// Initializes a new instance of the <see cref="FilteredTransformOperation{TPixel,TResampler,TWeights}"/> struct.
    /// </summary>
    /// <param name="configuration">The processing configuration.</param>
    /// <param name="source">The source pixels.</param>
    /// <param name="bounds">The source rectangle to sample.</param>
    /// <param name="destination">The destination pixels.</param>
    /// <param name="sampler">The resampler.</param>
    /// <param name="projection">The inverse map from destination centers to source positions.</param>
    /// <param name="target">The destination area to write.</param>
    /// <param name="borderWrapModeX">The horizontal border wrapping mode.</param>
    /// <param name="borderWrapModeY">The vertical border wrapping mode.</param>
    /// <param name="resizeGrid">The full destination rectangle when sampling a clipped resize grid.</param>
    public FilteredTransformOperation(
        Configuration configuration,
        Buffer2D<TPixel> source,
        Rectangle bounds,
        Buffer2D<TPixel> destination,
        in TResampler sampler,
        TransformProjection projection,
        Rectangle target,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY,
        Rectangle resizeGrid)
    {
        this.configuration = configuration;
        this.compand = configuration.Compand;
        this.source = source;
        this.isContiguous = source.DangerousTryGetSingleMemory(out this.sourceMemory);
        this.sourceStride = source.Width;
        this.bounds = bounds;
        this.destination = destination;
        this.sampler = sampler;
        this.projection = projection;
        this.target = target;
        this.borderWrapModeX = borderWrapModeX;
        this.borderWrapModeY = borderWrapModeY;
        this.resizeGrid = resizeGrid;

        int weightLength;
        if (resizeGrid.Width > 0)
        {
            this.gridFilter = new(bounds.Size, resizeGrid.Size, sampler.Radius);
            weightLength = this.gridFilter.GetWeightBufferLength(bounds.Size);
        }
        else
        {
            if (projection.HasVariableW)
            {
                this.filter = new(projection.GetMaximumScale(bounds, destination.Bounds.Size, sampler.Radius), sampler.Radius);

                // Perspective changes the source position even when the filter keeps its original width.
                this.variableFilter = this.filter.Downsampling;
            }
            else
            {
                projection.GetRow(0).Invoke(0, out double edgeX, out double edgeY, out double divisor);
                this.filter = new(projection.GetScale(edgeX, edgeY, divisor), sampler.Radius);
            }

            weightLength = this.filter.GetWeightBufferLength(bounds, borderWrapModeX, borderWrapModeY);
        }

        // Partition the single Vector4 scratch buffer into [output | weights | region].
        // Total length stays within WorkingBufferSizeHintInBytes and SingleBufferAllocationLimitBytes.
        int workingBufferLength = TransformSampling.GetWorkingBufferLength(configuration);
        this.weightBufferLength = Math.Min(weightLength, Math.Max(0, workingBufferLength - 1));
        this.outputBlockLength = TransformSampling.GetOutputBlockLength(configuration, target.Width, this.weightBufferLength);

        int remaining = workingBufferLength - this.outputBlockLength - this.weightBufferLength;
        this.regionBufferLength = resizeGrid.Width == 0 && remaining >= 16
            ? Math.Min(TransformSampling.MaximumRegionBufferLength, remaining)
            : 0;

        this.bufferLength = this.outputBlockLength + this.weightBufferLength + this.regionBufferLength;
    }

    /// <inheritdoc/>
    [MethodImpl(InliningOptions.ShortMethod)]
    public int GetRequiredBufferLength(Rectangle bounds) => this.bufferLength;

    /// <inheritdoc/>
    public void Invoke(in RowInterval rows, Span<Vector4> span)
    {
        TResampler sampler = this.sampler;
        PixelOperations<TPixel> pixelOperations = PixelOperations<TPixel>.Instance;
        ReadOnlySpan<TPixel> sourceSpan = this.isContiguous ? this.sourceMemory.Span : default;

        Span<Vector4> output = span[..this.outputBlockLength];
        Span<float> weights = MemoryMarshal.Cast<Vector4, float>(span.Slice(this.outputBlockLength, this.weightBufferLength));
        Span<Vector4> regionBuffer = span[(this.outputBlockLength + this.weightBufferLength)..];

        if (this.resizeGrid.Width > 0)
        {
            this.InvokeResizeGrid(in rows, sourceSpan, in sampler, pixelOperations, output, weights);
            return;
        }

        this.InvokeProjectedStrips(in rows, sourceSpan, in sampler, pixelOperations, output, weights, regionBuffer);
    }

    /// <summary>
    /// Resamples destination strips from pre-converted source regions when they fit in the worker buffer.
    /// </summary>
    /// <remarks>
    /// Each strip uses a rectangle of source pixels. If the rectangle fits in the buffer,
    /// the worker converts it once to <see cref="PixelVectorRepresentation.AssociatedNormalized"/> vectors.
    /// Otherwise, the worker converts the source pixels for each filter in the same color space.
    /// </remarks>
    /// <param name="rows">The destination row interval.</param>
    /// <param name="sourceSpan">The contiguous source buffer span, or empty when segmented.</param>
    /// <param name="sampler">The resampler.</param>
    /// <param name="pixelOperations">The pixel operations for <typeparamref name="TPixel"/>.</param>
    /// <param name="output">Scratch space for associated output colors.</param>
    /// <param name="weights">Scratch space for filter weights.</param>
    /// <param name="regionBuffer">Scratch space for pre-converted source pixels.</param>
    private void InvokeProjectedStrips(
        in RowInterval rows,
        ReadOnlySpan<TPixel> sourceSpan,
        in TResampler sampler,
        PixelOperations<TPixel> pixelOperations,
        Span<Vector4> output,
        Span<float> weights,
        Span<Vector4> regionBuffer)
    {
        TransformSampling.DirectBuffer buffer = new(weights);
        InlineArray128<double> edgeXBuffer = default;
        InlineArray128<double> edgeYBuffer = default;
        InlineArray128<double> divisorBuffer = default;
        Span<double> edgeX = edgeXBuffer;
        Span<double> edgeY = edgeYBuffer;
        Span<double> divisors = divisorBuffer;

        int stripWidth = Math.Min(StripWidth, output.Length);
        int targetX = this.target.X;
        int targetWidth = this.target.Width;
        Rectangle bounds = this.bounds;
        bool variableFilter = this.variableFilter;
        float radius = sampler.Radius;

        for (int stripY = rows.Min; stripY < rows.Max; stripY += StripHeight)
        {
            int stripRows = Math.Min(StripHeight, rows.Max - stripY);

            for (int stripX = 0; stripX < targetWidth; stripX += stripWidth)
            {
                int stripCols = Math.Min(stripWidth, targetWidth - stripX);
                int startColumn = targetX + stripX;

                // For affine or positive-W projective maps, the four corners bound the strip in source space.
                // If that bounded rectangle fits in regionBuffer, convert it once for all rows in the strip.
                bool hasRegion = this.TryPrepareSourceRegion(
                    startColumn,
                    stripY,
                    stripCols,
                    stripRows,
                    sourceSpan,
                    pixelOperations,
                    regionBuffer,
                    out Rectangle regionBounds,
                    out bool emptySource);

                if (emptySource)
                {
                    Span<Vector4> zeroBlock = output[..stripCols];
                    zeroBlock.Clear();

                    for (int ry = 0; ry < stripRows; ry++)
                    {
                        Span<TPixel> destinationSlice = this.destination.DangerousGetRowSpan(stripY + ry).Slice(startColumn, stripCols);
                        pixelOperations.FromVector4Core(
                            this.configuration,
                            zeroBlock,
                            destinationSlice,
                            PixelVectorRepresentation.AssociatedNormalized,
                            this.compand);
                    }

                    continue;
                }

                ReadOnlySpan<Vector4> region = hasRegion ? regionBuffer[..(regionBounds.Width * regionBounds.Height)] : default;
                Span<Vector4> rowOutput = output[..stripCols];
                Span<double> rowX = edgeX[..stripCols];
                Span<double> rowY = edgeY[..stripCols];
                Span<double> rowW = divisors[..stripCols];

                for (int ry = 0; ry < stripRows; ry++)
                {
                    TransformProjection.Row projectionRow = this.projection.GetRow(stripY + ry);

                    if (variableFilter)
                    {
                        projectionRow.Project(startColumn, rowX, rowY, rowW);

                        if (hasRegion)
                        {
                            for (int rx = 0; rx < stripCols; rx++)
                            {
                                double ex = rowX[rx];
                                double ey = rowY[rx];
                                TransformSampling.SamplingFilter localFilter = new(this.projection.GetScale(ex, ey, rowW[rx]), radius);
                                rowOutput[rx] = TransformSampling.SampleRegion<TResampler, TWeights>(
                                    region,
                                    regionBounds,
                                    bounds,
                                    in sampler,
                                    ex,
                                    ey,
                                    in localFilter,
                                    this.borderWrapModeX,
                                    this.borderWrapModeY,
                                    weights);
                            }
                        }
                        else
                        {
                            for (int rx = 0; rx < stripCols; rx++)
                            {
                                double ex = rowX[rx];
                                double ey = rowY[rx];
                                TransformSampling.SamplingFilter localFilter = new(this.projection.GetScale(ex, ey, rowW[rx]), radius);
                                rowOutput[rx] = TransformSampling.SampleDirect<TPixel, TResampler, TWeights>(
                                    this.source,
                                    this.isContiguous,
                                    sourceSpan,
                                    this.sourceStride,
                                    bounds,
                                    in sampler,
                                    ex,
                                    ey,
                                    in localFilter,
                                    this.borderWrapModeX,
                                    this.borderWrapModeY,
                                    this.configuration,
                                    this.compand,
                                    ref buffer);
                            }
                        }
                    }
                    else
                    {
                        projectionRow.Project(startColumn, rowX, rowY);

                        if (hasRegion)
                        {
                            TransformSampling.SampleRegionRow<TResampler, TWeights>(
                                region,
                                regionBounds,
                                bounds,
                                in sampler,
                                rowX,
                                rowY,
                                in this.filter,
                                this.borderWrapModeX,
                                this.borderWrapModeY,
                                weights,
                                rowOutput);
                        }
                        else
                        {
                            for (int rx = 0; rx < stripCols; rx++)
                            {
                                rowOutput[rx] = TransformSampling.SampleDirect<TPixel, TResampler, TWeights>(
                                    this.source,
                                    this.isContiguous,
                                    sourceSpan,
                                    this.sourceStride,
                                    bounds,
                                    in sampler,
                                    rowX[rx],
                                    rowY[rx],
                                    in this.filter,
                                    this.borderWrapModeX,
                                    this.borderWrapModeY,
                                    this.configuration,
                                    this.compand,
                                    ref buffer);
                            }
                        }
                    }

                    Span<TPixel> destinationSlice = this.destination.DangerousGetRowSpan(stripY + ry).Slice(startColumn, stripCols);
                    pixelOperations.FromVector4Core(
                        this.configuration,
                        rowOutput,
                        destinationSlice,
                        PixelVectorRepresentation.AssociatedNormalized,
                        this.compand);
                }
            }
        }
    }

    /// <summary>
    /// Computes the clipped source rectangle for one destination strip and converts it into <paramref name="regionBuffer"/>.
    /// </summary>
    /// <param name="startColumn">The first destination column of the strip.</param>
    /// <param name="startRow">The first destination row of the strip.</param>
    /// <param name="stripCols">The strip width in destination pixels.</param>
    /// <param name="stripRows">The strip height in destination pixels.</param>
    /// <param name="sourceSpan">The contiguous source buffer span, or empty when segmented.</param>
    /// <param name="pixelOperations">The pixel operations for <typeparamref name="TPixel"/>.</param>
    /// <param name="regionBuffer">The available buffer for pre-converted source pixels.</param>
    /// <param name="regionBounds">The converted source rectangle on success.</param>
    /// <param name="emptySource">True when the entire strip maps outside the source rectangle.</param>
    /// <returns>True when the source region fits and fills <paramref name="regionBuffer"/>.</returns>
    private bool TryPrepareSourceRegion(
        int startColumn,
        int startRow,
        int stripCols,
        int stripRows,
        ReadOnlySpan<TPixel> sourceSpan,
        PixelOperations<TPixel> pixelOperations,
        Span<Vector4> regionBuffer,
        out Rectangle regionBounds,
        out bool emptySource)
    {
        regionBounds = default;
        emptySource = false;

        if (regionBuffer.IsEmpty)
        {
            return false;
        }

        // W is linear across the strip. If all four corners stay strictly above minimumW,
        // the denominator cannot clamp inside the strip and extreme coordinates occur at the corners.
        int endColumn = startColumn + stripCols - 1;
        int endRow = startRow + stripRows - 1;

        TransformProjection.Row topRow = this.projection.GetRow(startRow);
        TransformProjection.Row bottomRow = this.projection.GetRow(endRow);

        topRow.Invoke(startColumn, out double x0, out double y0, out double w0);
        topRow.Invoke(endColumn, out double x1, out double y1, out double w1);
        bottomRow.Invoke(startColumn, out double x2, out double y2, out double w2);
        bottomRow.Invoke(endColumn, out double x3, out double y3, out double w3);

        if (this.projection.HasVariableW && !this.projection.IsStrictlyAboveMinimumW(w0, w1, w2, w3))
        {
            return false;
        }

        double minEdgeX = Math.Min(Math.Min(x0, x1), Math.Min(x2, x3));
        double maxEdgeX = Math.Max(Math.Max(x0, x1), Math.Max(x2, x3));
        double minEdgeY = Math.Min(Math.Min(y0, y1), Math.Min(y2, y3));
        double maxEdgeY = Math.Max(Math.Max(y0, y1), Math.Max(y2, y3));

        if (!double.IsFinite(minEdgeX) || !double.IsFinite(maxEdgeX) || !double.IsFinite(minEdgeY) || !double.IsFinite(maxEdgeY))
        {
            return false;
        }

        // Match the single-precision pixel-center conversion used by TryGetKernels and SampleRegionRow.
        // Step each endpoint out by one float ULP so interior rounding cannot miss a border tap at any image size.
        float minCenterX = MathF.BitDecrement((float)(minEdgeX - 0.5D));
        float maxCenterX = MathF.BitIncrement((float)(maxEdgeX - 0.5D));
        float minCenterY = MathF.BitDecrement((float)(minEdgeY - 0.5D));
        float maxCenterY = MathF.BitIncrement((float)(maxEdgeY - 0.5D));

        if (!float.IsFinite(minCenterX) || !float.IsFinite(maxCenterX) || !float.IsFinite(minCenterY) || !float.IsFinite(maxCenterY))
        {
            return false;
        }

        Rectangle bounds = this.bounds;
        double rawMinX = Math.Ceiling((double)minCenterX - this.filter.Radius.X);
        double rawMaxX = Math.Floor((double)maxCenterX + this.filter.Radius.X);
        double rawMinY = Math.Ceiling((double)minCenterY - this.filter.Radius.Y);
        double rawMaxY = Math.Floor((double)maxCenterY + this.filter.Radius.Y);

        if (!TryGetAxisRegionRange(rawMinX, rawMaxX, bounds.Left, bounds.Right - 1, this.borderWrapModeX, out int srcMinX, out int srcMaxX)
            || !TryGetAxisRegionRange(rawMinY, rawMaxY, bounds.Top, bounds.Bottom - 1, this.borderWrapModeY, out int srcMinY, out int srcMaxY))
        {
            emptySource = true;
            return false;
        }

        int srcWidth = srcMaxX - srcMinX + 1;
        int srcHeight = srcMaxY - srcMinY + 1;

        if ((long)srcWidth * srcHeight > regionBuffer.Length)
        {
            return false;
        }

        regionBounds = new(srcMinX, srcMinY, srcWidth, srcHeight);

        for (int sy = 0; sy < srcHeight; sy++)
        {
            ReadOnlySpan<TPixel> sourceRow = this.isContiguous
                ? sourceSpan.Slice(((srcMinY + sy) * this.sourceStride) + srcMinX, srcWidth)
                : this.source.DangerousGetRowSpan(srcMinY + sy).Slice(srcMinX, srcWidth);

            pixelOperations.ToVector4Core(
                this.configuration,
                sourceRow,
                regionBuffer.Slice(sy * srcWidth, srcWidth),
                PixelVectorRepresentation.AssociatedNormalized,
                this.compand);
        }

        return true;
    }

    /// <summary>
    /// Computes the source index range to pre-convert along one axis for the active border wrapping mode.
    /// </summary>
    /// <param name="rawMin">The lowest unclipped tap coordinate for the strip.</param>
    /// <param name="rawMax">The highest unclipped tap coordinate for the strip.</param>
    /// <param name="first">The first valid source index along the axis.</param>
    /// <param name="last">The last valid source index along the axis.</param>
    /// <param name="mode">The border wrapping mode along the axis.</param>
    /// <param name="min">The first source index to pre-convert.</param>
    /// <param name="max">The last source index to pre-convert.</param>
    /// <returns>True when at least one source tap contributes to the strip. Otherwise, false.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryGetAxisRegionRange(
        double rawMin,
        double rawMax,
        int first,
        int last,
        BorderWrappingMode mode,
        out int min,
        out int max)
    {
        if (rawMin > rawMax)
        {
            min = 0;
            max = 0;
            return false;
        }

        switch (mode)
        {
            case BorderWrappingMode.None:
            {
                double clampedMin = Math.Max(first, rawMin);
                double clampedMax = Math.Min(last, rawMax);
                if (clampedMin > clampedMax)
                {
                    min = 0;
                    max = 0;
                    return false;
                }

                min = (int)clampedMin;
                max = (int)clampedMax;
                return true;
            }

            case BorderWrappingMode.Repeat:
            {
                // Clamping is monotonic, so the clamped image of [rawMin, rawMax] is the contiguous
                // range [Clamp(rawMin), Clamp(rawMax)].
                min = (int)Math.Clamp(rawMin, first, last);
                max = (int)Math.Clamp(rawMax, first, last);
                return true;
            }

            default:
            {
                // Wrap, Mirror, and Bounce keep the tight range when the strip stays inside bounds.
                // If any tap crosses a border, expand to the full axis so wrapped taps stay inside regionBounds.
                if (rawMin >= first && rawMax <= last)
                {
                    min = (int)rawMin;
                    max = (int)rawMax;
                }
                else
                {
                    min = first;
                    max = last;
                }

                return true;
            }
        }
    }

    /// <summary>
    /// Resamples destination rows on a clipped or uncached resize grid.
    /// </summary>
    /// <param name="rows">The destination row interval.</param>
    /// <param name="sourceSpan">The contiguous source buffer span, or empty when segmented.</param>
    /// <param name="sampler">The resampler.</param>
    /// <param name="pixelOperations">The pixel operations for <typeparamref name="TPixel"/>.</param>
    /// <param name="output">Scratch space for associated output colors.</param>
    /// <param name="weights">Scratch space for filter weights.</param>
    private void InvokeResizeGrid(
        in RowInterval rows,
        ReadOnlySpan<TPixel> sourceSpan,
        in TResampler sampler,
        PixelOperations<TPixel> pixelOperations,
        Span<Vector4> output,
        Span<float> weights)
    {
        TransformSampling.DirectBuffer buffer = new(weights);
        for (int y = rows.Min; y < rows.Max; y++)
        {
            Span<TPixel> destinationRow = this.destination.DangerousGetRowSpan(y).Slice(this.target.X, this.target.Width);
            int gridY = y - this.resizeGrid.Y;

            for (int offset = 0; offset < destinationRow.Length;)
            {
                int count = Math.Min(output.Length, destinationRow.Length - offset);
                Span<Vector4> block = output[..count];
                int gridX = this.target.X + offset - this.resizeGrid.X;

                for (int i = 0; i < block.Length; i++)
                {
                    block[i] = this.gridFilter.Sample<TPixel, TResampler, TWeights>(
                        this.source,
                        this.isContiguous,
                        sourceSpan,
                        this.sourceStride,
                        this.bounds,
                        in sampler,
                        gridX + i,
                        gridY,
                        this.configuration,
                        this.compand,
                        ref buffer);
                }

                pixelOperations.FromVector4Core(
                    this.configuration,
                    block,
                    destinationRow.Slice(offset, count),
                    PixelVectorRepresentation.AssociatedNormalized,
                    this.compand);

                offset += count;
            }
        }
    }
}
