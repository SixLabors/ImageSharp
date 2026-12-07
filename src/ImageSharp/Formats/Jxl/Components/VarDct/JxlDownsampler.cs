// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics.Tensors;
using SixLabors.ImageSharp.Formats.Jxl.Components.Decoder;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;

/// <summary>
/// Downsamples float planes of frames that the decoder upsamples: the box average and the sharper and iterative twofold methods
/// of libjxl.
/// </summary>
/// <remarks>
/// <para>
/// Each method reads the top-left width x height samples of the source. libjxl pads the XYB planes to whole blocks before it
/// downsamples them, so for the color planes the caller passes the padded size. The extra channels are not padded.
/// </para>
/// <para>
/// Each method writes ceil(width / factor) x ceil(height / factor) samples to the top-left of the destination. Then the last
/// computed sample fills the rest of each row and the last computed row fills the rows below. A destination with the size rounded
/// up to whole blocks thus gets the edge padding that libjxl gives a VarDCT plane.
/// </para>
/// <para>
/// All float operations use the libjxl order, including its double precision steps and its initial values, so the results are
/// the libjxl values on every SIMD width.
/// </para>
/// </remarks>
internal static partial class JxlDownsampler
{
    /// <summary>
    /// The number of correction steps of the iterative method.
    /// </summary>
    private const int IterationCount = 3;

    /// <summary>
    /// Downsamples a plane with the box average of each factor x factor area.
    /// </summary>
    /// <param name="source">The source plane.</param>
    /// <param name="width">The number of source columns to read, at least one.</param>
    /// <param name="height">The number of source rows to read, at least one.</param>
    /// <param name="factor">The factor: 2, 4 or 8.</param>
    /// <param name="destination">
    /// The destination plane, distinct from the source, with at least ceil(width / factor) x ceil(height / factor) samples.
    /// </param>
    /// <param name="cancellationToken">The token checked between rows.</param>
    /// <remarks>
    /// An area at the right or bottom edge that is only partly inside the source gives the average of its samples inside the source.
    /// </remarks>
    public static void DownsampleBox(
        Buffer2D<float> source,
        int width,
        int height,
        int factor,
        Buffer2D<float> destination,
        CancellationToken cancellationToken)
    {
        int outputWidth = ((width - 1) / factor) + 1;
        int outputHeight = ((height - 1) / factor) + 1;

        // An area has factor columns when its last column is inside the source. Only the last area of a row can have fewer.
        int completeColumns = width / factor;
        for (int y = 0; y < outputHeight; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // libjxl adds the samples of one area in row-major order to a sum that starts at zero, then divides by the sample count.
            // Each source row adds its samples to the running sums in the destination row, so every sum keeps that order. The last
            // source row of the area also divides.
            Span<float> sums = destination.DangerousGetRowSpan(y)[..outputWidth];
            sums.Clear();
            int firstRow = y * factor;
            int rowCount = Math.Min(factor, height - firstRow);
            for (int row = 0; row < rowCount; row++)
            {
                BoxOperator operation = new(source.DangerousGetRowSpan(firstRow + row)[..width], sums, factor, row + 1 == rowCount ? rowCount : 0);
                ApplyColumns(operation, sums, 0, completeColumns);
            }
        }

        JxlVarDctEncoder.PadEdges(destination, outputWidth, outputHeight);
    }

    /// <summary>
    /// Downsamples a plane by two with a 12 x 12 kernel that is sharper than the box average. The kernel is optimized for the
    /// default twofold upsampling of the decoder. A bound from the 2 x 2 source area and a mask of the local contrast reduce the
    /// ringing.
    /// </summary>
    /// <param name="allocator">The allocator of the temporary planes and rows.</param>
    /// <param name="source">The source plane.</param>
    /// <param name="width">The number of source columns to read, at least one.</param>
    /// <param name="height">The number of source rows to read, at least one.</param>
    /// <param name="destination">
    /// The destination plane, distinct from the source, with at least ceil(width / 2) x ceil(height / 2) samples.
    /// </param>
    /// <param name="cancellationToken">The token checked between rows.</param>
    public static void DownsampleSharper(
        MemoryAllocator allocator,
        Buffer2D<float> source,
        int width,
        int height,
        Buffer2D<float> destination,
        CancellationToken cancellationToken)
    {
        using Buffer2D<float> mask = CreateMask(allocator, source, width, height, cancellationToken);
        Sharpen(allocator, source, width, height, mask, destination, cancellationToken);
        JxlVarDctEncoder.PadEdges(destination, mask.Width, mask.Height);
    }

    /// <summary>
    /// Downsamples a plane by two with the sharper method, then improves the result in three steps: each step upsamples the
    /// result with the default twofold upsampling of the decoder and subtracts the error with the transposed upsampling. A bound
    /// from the 3 x 3 area of the sharper result and a mask of the local contrast then reduce the ringing.
    /// </summary>
    /// <param name="allocator">The allocator of the temporary planes and rows.</param>
    /// <param name="source">The source plane.</param>
    /// <param name="width">The number of source columns to read, at least one.</param>
    /// <param name="height">The number of source rows to read, at least one.</param>
    /// <param name="destination">
    /// The destination plane, distinct from the source, with at least ceil(width / 2) x ceil(height / 2) samples.
    /// </param>
    /// <param name="cancellationToken">The token checked between rows.</param>
    public static void DownsampleIterative(
        MemoryAllocator allocator,
        Buffer2D<float> source,
        int width,
        int height,
        Buffer2D<float> destination,
        CancellationToken cancellationToken)
    {
        // libjxl computes this mask twice, once for the sharper result and once for the ringing bound. Both are the same plane.
        using Buffer2D<float> mask = CreateMask(allocator, source, width, height, cancellationToken);
        int outputWidth = mask.Width;
        int outputHeight = mask.Height;
        using Buffer2D<float> initial = allocator.Allocate2D<float>(outputWidth, outputHeight);
        Sharpen(allocator, source, width, height, mask, initial, cancellationToken);

        // The result planes have two clamped samples on each side of a row, so the five upsampling taps of every column are
        // in the row. The step reads one plane and writes the other, because libjxl upsamples the whole old result first.
        int extendedWidth = outputWidth + (2 * UpsamplingRadius);
        using Buffer2D<float> firstResult = allocator.Allocate2D<float>(extendedWidth, outputHeight);
        using Buffer2D<float> secondResult = allocator.Allocate2D<float>(extendedWidth, outputHeight);
        Buffer2D<float> current = firstResult;
        Buffer2D<float> next = secondResult;
        for (int y = 0; y < outputHeight; y++)
        {
            Span<float> row = current.DangerousGetRowSpan(y);
            initial.DangerousGetRowSpan(y).CopyTo(row.Slice(UpsamplingRadius, outputWidth));
            FillExtendedEdges(row, outputWidth);
        }

        // The workspace holds the ring of error rows, one row of ones, the upsampling bounds, one corrected row, one weight row and
        // the upsampling kernels. An error row has the even columns in its first half and the odd columns in its second half, as the
        // upsampling phases make them.
        int errorStride = 2 * outputWidth;
        int errorRows = Math.Min(AntiUpsamplingRows, height);
        int ringLength = errorRows * errorStride;
        int kernelStart = ringLength + errorStride + (4 * outputWidth);
        int length = kernelStart + UpsamplingKernelsLength;
        using IMemoryOwner<float> workspaceOwner = allocator.Allocate<float>(length);
        Span<float> workspace = workspaceOwner.Memory.Span[..length];
        Span<float> ring = workspace[..ringLength];
        Span<float> ones = workspace.Slice(ringLength, errorStride);
        Span<float> minimum = workspace.Slice(ringLength + errorStride, outputWidth);
        Span<float> maximum = workspace.Slice(ringLength + errorStride + outputWidth, outputWidth);
        Span<float> correction = workspace.Slice(ringLength + errorStride + (2 * outputWidth), outputWidth);
        Span<float> weights = workspace.Slice(ringLength + errorStride + (3 * outputWidth), outputWidth);

        // The decoder upsamples the frame with the default kernels, so the error steps use the same kernels. The phase of upsampled
        // sample (x, y) is ((y & 1) * 2) + (x & 1). The steps do not call JxlUpsampler.Apply, because their upsampling clamps the
        // edges instead of mirroring them, sums the taps in one sequence and starts the maximum at SmallestNormal.
        Span<float> kernels = workspace.Slice(kernelStart, UpsamplingKernelsLength);
        JxlUpsampler.PrepareDefaultKernels(2, kernels);
        InlineArray10<int> rowStorage = default;
        Span<int> rows = rowStorage;

        // The transposed upsampling covers the columns [2x - 4, 2x + 6) of each result column. Only the columns x with
        // 2 <= x < (width - 4) / 2 have all of them inside the source. The others take the scalar path, which skips the outside columns.
        int interiorStart = Math.Min(2, outputWidth);
        int interiorEnd = Math.Max(interiorStart, (width - 4) / 2);

        // libjxl divides each error sum by the transposed upsampling of a plane of ones. All its rows are the same row of ones,
        // so every row offset is zero. A weight row then depends only on the offset of the first source row and the row count.
        // Only the top two rows, the bottom rows and one interior range exist, so the weight row is computed again only when the
        // range changes.
        ones.Fill(1F);
        int weightsOffset = int.MinValue;
        int weightsRowCount = 0;

        // libjxl multiplies each error by a plane of ones before the transposed upsampling. The product is the error, so that step
        // has no effect and is left out.
        int phaseEnd = width / 2;
        for (int iteration = 0; iteration < IterationCount; iteration++)
        {
            int computedRows = 0;
            int boundsRow = -1;
            for (int y = 0; y < outputHeight; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int firstRow = Math.Max((2 * y) - 4, 0);
                int endRow = Math.Min((2 * y) + 6, height);

                // Compute the error rows up to the last row that this result row uses. The ring keeps the last errorRows rows,
                // which include [firstRow, endRow), because that range has at most ten rows.
                for (; computedRows < endRow; computedRows++)
                {
                    int sourceY = computedRows / 2;
                    ReadOnlySpan<float> row0 = current.DangerousGetRowSpan(Math.Max(sourceY - 2, 0));
                    ReadOnlySpan<float> row1 = current.DangerousGetRowSpan(Math.Max(sourceY - 1, 0));
                    ReadOnlySpan<float> row2 = current.DangerousGetRowSpan(sourceY);
                    ReadOnlySpan<float> row3 = current.DangerousGetRowSpan(Math.Min(sourceY + 1, outputHeight - 1));
                    ReadOnlySpan<float> row4 = current.DangerousGetRowSpan(Math.Min(sourceY + 2, outputHeight - 1));

                    // Both upsampled rows of a result row use the same 5 x 5 bounds.
                    if (sourceY != boundsRow)
                    {
                        BoundsOperator bounds = new(row0, row1, row2, row3, row4, maximum);
                        ApplyColumns(bounds, minimum, 0, outputWidth);
                        boundsRow = sourceY;
                    }

                    Span<float> errors = ring.Slice((computedRows % errorRows) * errorStride, errorStride);
                    ReadOnlySpan<float> original = source.DangerousGetRowSpan(computedRows)[..width];
                    int phaseY = (computedRows & 1) * 2;
                    ReadOnlySpan<float> evenKernel = kernels.Slice(phaseY * UpsamplingKernelArea, UpsamplingKernelArea);
                    ReadOnlySpan<float> oddKernel = kernels.Slice((phaseY + 1) * UpsamplingKernelArea, UpsamplingKernelArea);
                    UpsamplingOperator even = new(row0, row1, row2, row3, row4, evenKernel, minimum, maximum, original, 0);
                    ApplyColumns(even, errors[..outputWidth], 0, phaseEnd);
                    UpsamplingOperator odd = new(row0, row1, row2, row3, row4, oddKernel, minimum, maximum, original, 1);
                    ApplyColumns(odd, errors.Slice(outputWidth, phaseEnd), 0, phaseEnd);
                }

                int firstOffset = firstRow - (2 * y);
                int rowCount = endRow - firstRow;
                if (firstOffset != weightsOffset || rowCount != weightsRowCount)
                {
                    rows[..rowCount].Clear();
                    AntiUpsamplingOperator weighting = new(ones, rows[..rowCount], firstOffset, width, outputWidth, kernels);
                    ApplyColumns(weighting, weights, interiorStart, interiorEnd);
                    weightsOffset = firstOffset;
                    weightsRowCount = rowCount;
                }

                for (int i = 0; i < rowCount; i++)
                {
                    rows[i] = ((firstRow + i) % errorRows) * errorStride;
                }

                AntiUpsamplingOperator operation = new(ring, rows[..rowCount], firstOffset, width, outputWidth, kernels);
                ApplyColumns(operation, correction, interiorStart, interiorEnd);

                // libjxl divides the error sums by the weights and then adds them to the old result.
                TensorPrimitives.Divide(correction, weights, correction);
                Span<float> target = next.DangerousGetRowSpan(y);
                ReadOnlySpan<float> previous = current.DangerousGetRowSpan(y).Slice(UpsamplingRadius, outputWidth);
                TensorPrimitives.Add(previous, correction, target.Slice(UpsamplingRadius, outputWidth));
                FillExtendedEdges(target, outputWidth);
            }

            (current, next) = (next, current);
        }

        int edgeStart = Math.Min(1, outputWidth);
        int edgeEnd = Math.Max(edgeStart, outputWidth - 1);
        for (int y = 0; y < outputHeight; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // A row outside the plane does not take part in the bound. An empty span marks it.
            ReadOnlySpan<float> north = y > 0 ? initial.DangerousGetRowSpan(y - 1) : default;
            ReadOnlySpan<float> south = y + 1 < outputHeight ? initial.DangerousGetRowSpan(y + 1) : default;
            RingingOperator operation = new(
                north,
                initial.DangerousGetRowSpan(y),
                south,
                mask.DangerousGetRowSpan(y),
                current.DangerousGetRowSpan(y).Slice(UpsamplingRadius, outputWidth));

            ApplyColumns(operation, destination.DangerousGetRowSpan(y)[..outputWidth], edgeStart, edgeEnd);
        }

        JxlVarDctEncoder.PadEdges(destination, outputWidth, outputHeight);
    }

    /// <summary>
    /// Computes the contrast mask of the sharper and iterative methods from the twofold box average of the source.
    /// </summary>
    /// <param name="allocator">The allocator of the mask and the box average.</param>
    /// <param name="source">The source plane.</param>
    /// <param name="width">The number of source columns to read.</param>
    /// <param name="height">The number of source rows to read.</param>
    /// <param name="cancellationToken">The token checked between rows.</param>
    /// <returns>
    /// The mask, with ceil(width / 2) x ceil(height / 2) samples. Each sample is the second smallest absolute difference between
    /// the box average and its four axial neighbors, with clamped edges. The caller disposes it.
    /// </returns>
    private static Buffer2D<float> CreateMask(
        MemoryAllocator allocator,
        Buffer2D<float> source,
        int width,
        int height,
        CancellationToken cancellationToken)
    {
        int outputWidth = ((width - 1) / 2) + 1;
        int outputHeight = ((height - 1) / 2) + 1;
        using Buffer2D<float> box = allocator.Allocate2D<float>(outputWidth, outputHeight);
        DownsampleBox(source, width, height, 2, box, cancellationToken);

        Buffer2D<float> mask = allocator.Allocate2D<float>(outputWidth, outputHeight);
        try
        {
            // The first and last columns use the center as the missing neighbor. The scalar path does that.
            int start = Math.Min(1, outputWidth);
            int end = Math.Max(start, outputWidth - 1);
            for (int y = 0; y < outputHeight; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                MaskOperator operation = new(
                    box.DangerousGetRowSpan(Math.Max(y - 1, 0)),
                    box.DangerousGetRowSpan(y),
                    box.DangerousGetRowSpan(Math.Min(y + 1, outputHeight - 1)));

                ApplyColumns(operation, mask.DangerousGetRowSpan(y), start, end);
            }

            return mask;
        }
        catch
        {
            mask.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Writes the sharper downsampling of the source to the top-left of the target, without edge padding.
    /// </summary>
    /// <param name="allocator">The allocator of the row ring.</param>
    /// <param name="source">The source plane.</param>
    /// <param name="width">The number of source columns to read.</param>
    /// <param name="height">The number of source rows to read.</param>
    /// <param name="mask">The contrast mask from <see cref="CreateMask"/>. Its size is the output size.</param>
    /// <param name="target">The target plane, distinct from the source.</param>
    /// <param name="cancellationToken">The token checked between rows.</param>
    private static void Sharpen(
        MemoryAllocator allocator,
        Buffer2D<float> source,
        int width,
        int height,
        Buffer2D<float> mask,
        Buffer2D<float> target,
        CancellationToken cancellationToken)
    {
        int outputWidth = mask.Width;
        int outputHeight = mask.Height;

        // A ring row holds one source row with clamped edges, split into its even and odd columns. Then the 12 taps of each output
        // column read consecutive samples, and so do the lanes of a vector. See SplitRowOperator for the layout.
        int half = outputWidth + SharperSplitPadding;
        int stride = 2 * half;
        int ringRows = Math.Min(SharperKernelSize, height);
        int length = ringRows * stride;
        using IMemoryOwner<float> windowOwner = allocator.Allocate<float>(length);
        Span<float> window = windowOwner.Memory.Span[..length];
        InlineArray12<int> rowStorage = default;
        Span<int> rows = rowStorage;
        int loadedRows = 0;
        for (int y = 0; y < outputHeight; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Output row y reads the clamped source rows [2y - 5, 2y + 6]. These are at most 12 consecutive rows, so they use
            // different ring slots. The next output row first reads row 2y + 7. Rows 2y - 5 and 2y - 4, which it does not read,
            // held those slots.
            int lastRow = Math.Min((2 * y) + SharperKernelSize - SharperKernelCenter - 1, height - 1);
            for (; loadedRows <= lastRow; loadedRows++)
            {
                LoadSplitRow(source.DangerousGetRowSpan(loadedRows)[..width], window.Slice((loadedRows % ringRows) * stride, stride), half);
            }

            for (int ky = 0; ky < SharperKernelSize; ky++)
            {
                rows[ky] = (Math.Clamp((2 * y) + ky - SharperKernelCenter, 0, height - 1) % ringRows) * stride;
            }

            SharperOperator operation = new(window, rows, half, mask.DangerousGetRowSpan(y));
            ApplyColumns(operation, target.DangerousGetRowSpan(y)[..outputWidth], 0, outputWidth);
        }
    }

    /// <summary>
    /// Writes one source row to a ring row in the split layout of the sharper method.
    /// </summary>
    /// <param name="source">The source row, with the samples to read.</param>
    /// <param name="target">The ring row. The first half samples hold the even part, the other half samples hold the odd part.</param>
    /// <param name="half">The length of each part: the output width plus <see cref="SharperSplitPadding"/>.</param>
    /// <remarks>
    /// The clamped row is c[j] = source[clamp(j - 5)]. The even part holds c[2j] = source[clamp(2j - 5)] and the odd part holds
    /// c[2j + 1] = source[clamp(2j - 4)]. Thus source column 2k is odd[k + 2] and source column 2k + 1 is even[k + 3].
    /// </remarks>
    private static void LoadSplitRow(ReadOnlySpan<float> source, Span<float> target, int half)
    {
        Span<float> even = target[..half];
        Span<float> odd = target[half..];
        int pairs = source.Length / 2;

        // Each complete column pair writes its left column to the odd part and its right column to the even part.
        SplitRowOperator operation = new(source, even.Slice(3, pairs));
        ApplyColumns(operation, odd.Slice(2, pairs), 0, pairs);

        // The clamped columns before the row repeat the first column. All columns after the complete pairs are the last column,
        // or clamp to it.
        even[..3].Fill(source[0]);
        odd[..2].Fill(source[0]);
        even[(pairs + 3)..].Fill(source[^1]);
        odd[(pairs + 2)..].Fill(source[^1]);
    }

    /// <summary>
    /// Fills the two clamped samples on each side of an extended result row.
    /// </summary>
    /// <param name="row">The extended row. Its result samples start at <see cref="UpsamplingRadius"/>.</param>
    /// <param name="width">The number of result samples.</param>
    private static void FillExtendedEdges(Span<float> row, int width)
    {
        row[..UpsamplingRadius].Fill(row[UpsamplingRadius]);
        row[(UpsamplingRadius + width)..].Fill(row[UpsamplingRadius + width - 1]);
    }
}
