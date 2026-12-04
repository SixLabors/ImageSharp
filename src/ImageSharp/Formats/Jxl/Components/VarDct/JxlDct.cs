// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;

/// <summary>
/// Converts between JPEG XL VarDCT samples and normalized transform coefficients.
/// </summary>
internal static partial class JxlDct
{
    /// <summary>
    /// The loaded axis and two recursive temporary batches retained by TransformColumns.
    /// Each value reserves the maximum supported float lane count, including scalar and narrower SIMD calls.
    /// </summary>
    private const int AxisScratchBatches = 3;

    /// <summary>
    /// The conservative small-transform workspace: 64 staging floats, a 64-float transpose,
    /// and three eight-element batches of sixteen float lanes. All special transforms fit within these 512 floats.
    /// </summary>
    private const int MinimumSpecialScratchLength = 512;

    /// <summary>
    /// Gets the reusable scratch length for one validated transform strategy.
    /// </summary>
    /// <param name="strategy">The serialized strategy, from zero through 26.</param>
    /// <returns>The required number of floats. The same storage can serve successive transforms.</returns>
    public static int GetScratchLength(byte strategy)
    {
        int width = JxlCoefficientOrder.StrategyWidths[strategy] * 8;
        int height = JxlCoefficientOrder.StrategyHeights[strategy] * 8;
        int area = width * height;

        // One area-sized plane holds the transpose. Three longest-axis batches reserve the widest supported
        // lanes for loaded values and recursive scratch. Narrower SIMD and scalar calls reuse the same storage.
        // LF insertion first partitions three DC-grid planes, each with area/64 values, then uses the remaining axis storage.
        // Spatial reconstruction reuses the complete workspace after those DC frequencies have been inserted.
        int axisScratchLength = AxisScratchBatches * Vector512<float>.Count * Math.Max(width, height);
        return Math.Max(area + axisScratchLength, MinimumSpecialScratchLength) + (3 * (area / 64));
    }

    /// <summary>
    /// Inserts the separate DC frequencies and reconstructs one complete transform footprint.
    /// </summary>
    /// <param name="strategy">The validated serialized strategy.</param>
    /// <param name="coefficients">The mutable dequantized coefficients. Their row stride is the longer transform dimension.</param>
    /// <param name="dc">The exact covered DC-grid rectangle. A one-block transform requires one DC sample.</param>
    /// <param name="destination">The spatial output from the transform origin. Padding remains unchanged.</param>
    /// <param name="destinationStride">The destination row stride in floats.</param>
    /// <param name="scratch">Reusable storage of at least <see cref="GetScratchLength"/> floats. It must not overlap the input or output.</param>
    public static void Transform(
        byte strategy,
        Span<float> coefficients,
        Buffer2DRegion<float> dc,
        Span<float> destination,
        int destinationStride,
        Span<float> scratch)
    {
        int width = JxlCoefficientOrder.StrategyWidths[strategy] * 8;
        int height = JxlCoefficientOrder.StrategyHeights[strategy] * 8;
        InsertLowFrequencies(coefficients, dc, width, height, scratch);
        switch (strategy)
        {
            case 1:
                InverseIdentity(coefficients, destination, destinationStride);
                break;
            case 2:
                InverseDct2(coefficients, destination, destinationStride, scratch);
                break;
            case 3:
                InverseDct4(coefficients, destination, destinationStride, scratch);
                break;
            case 12:
            case 13:
                InverseDct4By8(coefficients, destination, destinationStride, strategy == 12, scratch);
                break;
            case >= 14 and <= 17:
                InverseAfv(coefficients, destination, destinationStride, strategy - 14, scratch);
                break;
            default:
                InverseDct(coefficients, height, width, destination, destinationStride, scratch);
                break;
        }
    }

    /// <summary>
    /// Reconstructs two DCT8 blocks that are adjacent in one row of samples.
    /// </summary>
    /// <param name="first">The mutable 64 dequantized coefficients of the first block.</param>
    /// <param name="firstDc">The DC sample of the first block.</param>
    /// <param name="second">The mutable 64 dequantized coefficients of the second block.</param>
    /// <param name="secondDc">The DC sample of the second block.</param>
    /// <param name="destination">The first output sample of the first block. Each of the 8 rows holds at least 16 samples.</param>
    /// <param name="destinationStride">The destination row stride in floats.</param>
    /// <param name="scratch">Reusable storage of at least <see cref="GetScratchLength"/> floats for the DCT8.</param>
    /// <remarks>
    /// The second block writes the 8 samples after the first block in each row. The result is the same as one
    /// <see cref="Transform(byte, Span{float}, Buffer2DRegion{float}, Span{float}, int, Span{float})"/> call with the DCT8 strategy for each block.
    /// </remarks>
    public static void Transform(
        Span<float> first,
        float firstDc,
        Span<float> second,
        float secondDc,
        Span<float> destination,
        int destinationStride,
        Span<float> scratch)
    {
        // The DC sample of a DCT8 is coefficient zero, as in the low-frequency insertion of the one-block transform.
        first[0] = firstDc;
        second[0] = secondDc;
        if (Vector512.IsHardwareAccelerated)
        {
            ref float output = ref MemoryMarshal.GetReference(destination);
            TransformBlock<InverseTransformOperator>(
                ref MemoryMarshal.GetReference(first),
                ref MemoryMarshal.GetReference(second),
                8,
                ref output,
                ref Unsafe.Add(ref output, 8),
                (uint)destinationStride);

            return;
        }

        // The Vector512 form needs two blocks. Without it, each block uses the Vector256 or Vector128 form, or the general path.
        InverseDct(first, 8, 8, destination, destinationStride, scratch);
        InverseDct(second, 8, 8, destination[8..], destinationStride, scratch);
    }

    /// <summary>
    /// Restores the low-frequency rectangle from the DC samples, including the downsampling scale on both axes.
    /// </summary>
    /// <param name="coefficients">The normalized coefficient rectangle.</param>
    /// <param name="dc">The spatial DC-grid samples.</param>
    /// <param name="width">The spatial transform width.</param>
    /// <param name="height">The spatial transform height.</param>
    /// <param name="scratch">The reusable DC planes and axis storage.</param>
    private static void InsertLowFrequencies(Span<float> coefficients, Buffer2DRegion<float> dc, int width, int height, Span<float> scratch)
    {
        if (width == 8 && height == 8)
        {
            coefficients[0] = dc.DangerousGetRowSpan(0)[0];
            return;
        }

        int dcWidth = width / 8;
        int dcHeight = height / 8;
        int area = dcWidth * dcHeight;
        Span<float> input = scratch[..area];
        Span<float> output = scratch.Slice(area, area);
        Span<float> temporary = scratch.Slice(2 * area, area);
        for (int y = 0; y < dcHeight; y++)
        {
            dc.DangerousGetRowSpan(y).CopyTo(input.Slice(y * dcWidth, dcWidth));
        }

        ForwardDct(input, dcWidth, dcHeight, dcWidth, output, temporary, scratch[(3 * area)..]);
        int shorter = Math.Min(dcWidth, dcHeight);
        int longer = Math.Max(dcWidth, dcHeight);
        ReadOnlySpan<float> verticalScale = GetResample(shorter);
        ReadOnlySpan<float> horizontalScale = GetResample(longer);
        int stride = longer * 8;

        // JPEG XL stores both orientations with the longer axis contiguous. The forward DC transform uses that same orientation.
        // Each DC coefficient represents eight source pixels on each axis, so both frequency resampling factors are required.
        for (int y = 0; y < shorter; y++)
        {
            for (int x = 0; x < longer; x++)
            {
                coefficients[(y * stride) + x] = output[(y * longer) + x] * verticalScale[y] * horizontalScale[x];
            }
        }
    }

    /// <summary>
    /// Computes the DC samples of one transform from its lowest frequencies. This is the inverse of the low-frequency insertion of
    /// <see cref="Transform(byte, Span{float}, Buffer2DRegion{float}, Span{float}, int, Span{float})"/>.
    /// </summary>
    /// <param name="strategy">The raw strategy, from zero through 26.</param>
    /// <param name="coefficients">The coefficients in the layout of
    /// <see cref="TransformFromPixels(byte, ReadOnlySpan{float}, int, Span{float}, Span{float})"/>. The method does not change them.</param>
    /// <param name="dc">The covered DC-grid rectangle: one sample for each covered block.</param>
    /// <param name="scratch">Reusable storage of at least <see cref="GetScratchLength"/> floats. It must not overlap the input or output.</param>
    public static void ExtractLowFrequencies(byte strategy, ReadOnlySpan<float> coefficients, Buffer2DRegion<float> dc, Span<float> scratch)
    {
        int dcWidth = JxlCoefficientOrder.StrategyWidths[strategy];
        int dcHeight = JxlCoefficientOrder.StrategyHeights[strategy];

        // Every one-block strategy keeps the block mean in coefficient zero. The split transforms (DCT2X2, DCT4X4, DCT4X8,
        // AFV and IDENTITY) also store their DC there, so their DC sample is that coefficient.
        if (dcWidth == 1 && dcHeight == 1)
        {
            dc.DangerousGetRowSpan(0)[0] = coefficients[0];
            return;
        }

        int area = dcWidth * dcHeight;
        int shorter = Math.Min(dcWidth, dcHeight);
        int longer = Math.Max(dcWidth, dcHeight);
        int stride = longer * 8;
        Span<float> lowest = scratch[..area];
        Span<float> spatial = scratch.Slice(area, area);
        ReadOnlySpan<float> verticalScale = GetDownsample(shorter);
        ReadOnlySpan<float> horizontalScale = GetDownsample(longer);

        // The lowest frequencies are the first shorter x longer positions of the first rows, with the longer axis contiguous.
        // Each one is scaled from the transform length to the DC-grid length on both axes. This undoes the resampling factors
        // of the insertion. The inverse DCT of the DC-grid size then gives one sample for each covered block.
        for (int y = 0; y < shorter; y++)
        {
            for (int x = 0; x < longer; x++)
            {
                lowest[(y * longer) + x] = coefficients[(y * stride) + x] * verticalScale[y] * horizontalScale[x];
            }
        }

        InverseDct(lowest, dcHeight, dcWidth, spatial, dcWidth, scratch[(2 * area)..]);
        for (int y = 0; y < dcHeight; y++)
        {
            spatial.Slice(y * dcWidth, dcWidth).CopyTo(dc.DangerousGetRowSpan(y));
        }
    }

    /// <summary>
    /// Applies the normalized forward DCT to a spatial rectangle and writes the longer-axis coefficient layout.
    /// </summary>
    /// <param name="source">The spatial input at the transform origin. Each row contains at least columns samples.</param>
    /// <param name="sourceStride">The distance between source row starts, in floats. Padding is not read.</param>
    /// <param name="rows">The spatial height.</param>
    /// <param name="columns">The spatial width.</param>
    /// <param name="destination">The contiguous normalized coefficients, with the longer frequency axis contiguous.</param>
    /// <param name="temporary">One disjoint matrix plane with rows * columns floats.</param>
    /// <param name="scratch">Three axis batches, each with max(rows * min(columns, 16), columns * min(rows, 16)) floats.</param>
    /// <remarks>
    /// Axis lengths are powers of two from one through 256. The caller supplies disjoint input, output and workspace.
    /// Each axis includes its 1/N normalization, so coefficient zero is the source rectangle's mean.
    /// Square transforms store the horizontal frequency in the row index and the vertical frequency in the column index.
    /// Each batch reserves at most sixteen independent columns. Eight-by-eight transforms need 192 scratch floats at every SIMD width.
    /// </remarks>
    public static void ForwardDct(
        ReadOnlySpan<float> source,
        int sourceStride,
        int rows,
        int columns,
        Span<float> destination,
        Span<float> temporary,
        Span<float> scratch)
    {
        // An 8x8 block uses the block operators, as the JPEG transform does.
        if (rows == 8 && columns == 8)
        {
            TransformBlock<ForwardTransformOperator>(
                ref MemoryMarshal.GetReference(source), (uint)sourceStride, ref MemoryMarshal.GetReference(destination), 8);

            return;
        }

        if (rows < columns)
        {
            TransformAxis(source, sourceStride, temporary, columns, rows, columns, scratch, false);
            SimdUtils.Transpose(temporary, columns, destination, rows, rows, columns);
            TransformAxis(destination, rows, temporary, rows, columns, rows, scratch, false);
            SimdUtils.Transpose(temporary, rows, destination, columns, columns, rows);
        }
        else
        {
            TransformAxis(source, sourceStride, destination, columns, rows, columns, scratch, false);
            SimdUtils.Transpose(destination, columns, temporary, rows, rows, columns);
            TransformAxis(temporary, rows, destination, rows, columns, rows, scratch, false);
        }
    }

    /// <summary>
    /// Applies the separable inverse DCT and restores the spatial orientation.
    /// </summary>
    /// <param name="coefficients">The mutable normalized coefficient rectangle.</param>
    /// <param name="rows">The spatial height.</param>
    /// <param name="columns">The spatial width.</param>
    /// <param name="destination">The spatial output.</param>
    /// <param name="stride">The output row stride.</param>
    /// <param name="scratch">One matrix plane followed by axis storage.</param>
    private static void InverseDct(Span<float> coefficients, int rows, int columns, Span<float> destination, int stride, Span<float> scratch)
    {
        // An 8x8 block uses the block operators, as the JPEG transform does.
        if (rows == 8 && columns == 8)
        {
            TransformBlock<InverseTransformOperator>(
                ref MemoryMarshal.GetReference(coefficients), 8, ref MemoryMarshal.GetReference(destination), (uint)stride);

            return;
        }

        int area = rows * columns;
        Span<float> temporary = scratch[..area];
        Span<float> axes = scratch[area..];
        if (rows < columns)
        {
            SimdUtils.Transpose(coefficients, columns, temporary, rows, rows, columns);
            TransformAxis(temporary, rows, coefficients, rows, columns, rows, axes, true);
            SimdUtils.Transpose(coefficients, rows, temporary, columns, columns, rows);
            TransformAxis(temporary, columns, destination, stride, rows, columns, axes, true);
        }
        else
        {
            TransformAxis(coefficients, rows, temporary, rows, columns, rows, axes, true);
            SimdUtils.Transpose(temporary, rows, coefficients, columns, columns, rows);
            TransformAxis(coefficients, columns, destination, stride, rows, columns, axes, true);
        }
    }

    /// <summary>
    /// Reconstructs the four independent identity blocks with their shared four-coefficient DC transform.
    /// </summary>
    /// <param name="coefficients">The complete eight-by-eight coefficient block.</param>
    /// <param name="destination">The output block.</param>
    /// <param name="stride">The output row stride.</param>
    private static void InverseIdentity(ReadOnlySpan<float> coefficients, Span<float> destination, int stride)
    {
        Vector4 dcs = GetSubBlockDcs(coefficients);
        Vector4 sum = Vector4.Zero;

        // Sum one quadrant per lane, in spatial order. Skip the four DC entries at (0, 0) within the quadrants.
        // The residual of the first sample lives in the center's coefficient slot, where the residual would otherwise be zero.
        // Visiting the stored residuals in row-major order preserves the rounding of the inverse transform.
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                if (x != 0 || y != 0)
                {
                    int offset = (y * 16) + (x * 2);
                    sum += new Vector4(coefficients[offset], coefficients[offset + 1], coefficients[offset + 8], coefficients[offset + 9]);
                }
            }
        }

        // mean(samples) = center + sum(residuals) / 16. Recover one predictor per quadrant before adding it to the residuals.
        Vector4 centers = dcs - (sum * (1F / 16F));
        ref float input = ref MemoryMarshal.GetReference(coefficients);
        ref float output = ref MemoryMarshal.GetReference(destination);
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<float> broadcasts = Vector512.Create(
                Vector256.Create(Vector128.Create(centers.X), Vector128.Create(centers.Y)),
                Vector256.Create(Vector128.Create(centers.Z), Vector128.Create(centers.W)));

            // Separate even and odd coefficients in both halves so each predictor matches its spatial quadrant.
            for (int y = 0; y < 4; y++)
            {
                ref float row = ref Unsafe.Add(ref input, y * 16);
                Vector512<float> samples = Vector512.LoadUnsafe(ref row);
                CoefficientLayoutOperator.Invoke(ref samples, false);

                IdentityOperator.Invoke(ref samples, broadcasts, Vector128<float>.Zero, true);

                ref float top = ref Unsafe.Add(ref output, y * stride);
                samples.GetLower().StoreUnsafe(ref top);
                samples.GetUpper().StoreUnsafe(ref Unsafe.Add(ref top, 4 * stride));
            }
        }
        else if (Vector256.IsHardwareAccelerated)
        {
            // Add the predictors in coefficient order, then separate the quadrants for the spatial stores.
            Vector128<float> topPair = Vector128.Create(centers.X, centers.Y, centers.X, centers.Y);
            Vector128<float> bottomPair = Vector128.Create(centers.Z, centers.W, centers.Z, centers.W);
            Vector256<float> topCenters = Vector256.Create(topPair, topPair);
            Vector256<float> bottomCenters = Vector256.Create(bottomPair, bottomPair);
            for (int y = 0; y < 4; y++)
            {
                ref float row = ref Unsafe.Add(ref input, y * 16);
                Vector256<float> upper = Vector256.LoadUnsafe(ref row);
                Vector256<float> lower = Vector256.LoadUnsafe(ref Unsafe.Add(ref row, 8));
                IdentityOperator.Invoke(ref upper, ref lower, topCenters, bottomCenters, Vector128<float>.Zero, true);

                CoefficientLayoutOperator.Invoke(ref upper, false);
                CoefficientLayoutOperator.Invoke(ref lower, false);

                ref float top = ref Unsafe.Add(ref output, y * stride);
                upper.StoreUnsafe(ref top);
                lower.StoreUnsafe(ref Unsafe.Add(ref top, 4 * stride));
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            // Separate each coefficient row into two quadrant rows. The integer views preserve the floating-point bits.
            Vector128<float> tlCenter = Vector128.Create(centers.X);
            Vector128<float> trCenter = Vector128.Create(centers.Y);
            Vector128<float> blCenter = Vector128.Create(centers.Z);
            Vector128<float> brCenter = Vector128.Create(centers.W);
            for (int y = 0; y < 4; y++)
            {
                ref float row = ref Unsafe.Add(ref input, y * 16);
                Vector128<float> tl = Vector128.LoadUnsafe(ref row);
                Vector128<float> tr = Vector128.LoadUnsafe(ref Unsafe.Add(ref row, 4));
                Vector128<float> bl = Vector128.LoadUnsafe(ref Unsafe.Add(ref row, 8));
                Vector128<float> br = Vector128.LoadUnsafe(ref Unsafe.Add(ref row, 12));
                CoefficientLayoutOperator.Invoke(ref tl, ref tr, false);
                CoefficientLayoutOperator.Invoke(ref bl, ref br, false);

                IdentityOperator.Invoke(ref tl, ref tr, ref bl, ref br, tlCenter, trCenter, blCenter, brCenter, Vector128<float>.Zero, true);

                ref float top = ref Unsafe.Add(ref output, y * stride);

                // The two output rows share a local y coordinate and are four spatial rows apart.
                ref float bottom = ref Unsafe.Add(ref top, 4 * stride);
                tl.StoreUnsafe(ref top);
                tr.StoreUnsafe(ref Unsafe.Add(ref top, 4));
                bl.StoreUnsafe(ref bottom);
                br.StoreUnsafe(ref Unsafe.Add(ref bottom, 4));
            }
        }
        else
        {
            for (int by = 0; by < 2; by++)
            {
                int origin = by * 4 * stride;
                int first = by * 8;
                float leftCenter = centers[by * 2];
                float rightCenter = centers[(by * 2) + 1];
                for (int y = 0; y < 4; y++)
                {
                    // Load one interleaved coefficient row. Separate the quadrants before adding their predictors.
                    int offset = first + (y * 16);
                    float v0 = coefficients[offset];
                    float v1 = coefficients[offset + 1];
                    float v2 = coefficients[offset + 2];
                    float v3 = coefficients[offset + 3];
                    float v4 = coefficients[offset + 4];
                    float v5 = coefficients[offset + 5];
                    float v6 = coefficients[offset + 6];
                    float v7 = coefficients[offset + 7];

                    CoefficientLayoutOperator.Invoke(ref v0, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, ref v7, false);
                    IdentityOperator.Invoke(ref v0, ref v1, ref v2, ref v3, leftCenter, 0F, true);
                    IdentityOperator.Invoke(ref v4, ref v5, ref v6, ref v7, rightCenter, 0F, true);

                    int row = origin + (y * stride);
                    destination[row] = v0;
                    destination[row + 1] = v1;
                    destination[row + 2] = v2;
                    destination[row + 3] = v3;
                    destination[row + 4] = v4;
                    destination[row + 5] = v5;
                    destination[row + 6] = v6;
                    destination[row + 7] = v7;
                }
            }
        }

        // Replace the two samples whose coefficient slots have special meanings. Use the displaced residual for
        // the first sample, and use the recovered center directly at (1, 1).
        for (int block = 0; block < 4; block++)
        {
            int by = block / 2;
            int bx = block % 2;
            int origin = (by * 4 * stride) + (bx * 4);
            float center = centers[block];
            destination[origin] = coefficients[(by * 8) + bx + 18] + center;
            destination[origin + stride + 1] = center;
        }
    }

    /// <summary>
    /// Reconstructs the hierarchical two-by-two transform, then the four-by-four and eight-by-eight levels.
    /// </summary>
    /// <param name="coefficients">The mutable coefficient block.</param>
    /// <param name="destination">The output block.</param>
    /// <param name="stride">The output row stride.</param>
    /// <param name="scratch">One 64-float staging plane.</param>
    private static void InverseDct2(Span<float> coefficients, Span<float> destination, int stride, Span<float> scratch)
    {
        Span<float> temporary = scratch[..64];
        for (int size = 2; size <= 8; size *= 2)
        {
            // A level reads from four frequency quadrants and writes interleaved spatial pairs. Stage the result
            // so each input is still available until the whole level has been read.
            InverseDct2Level(coefficients, size, temporary);
            for (int y = 0; y < size; y++)
            {
                temporary.Slice(y * 8, size).CopyTo(coefficients.Slice(y * 8, size));
            }
        }

        for (int y = 0; y < 8; y++)
        {
            coefficients.Slice(y * 8, 8).CopyTo(destination.Slice(y * stride, 8));
        }
    }

    /// <summary>
    /// Reconstructs one DCT2 level from four frequency quadrants.
    /// </summary>
    /// <param name="source">The input square with an eight-coefficient stride.</param>
    /// <param name="size">The square size: two, four or eight.</param>
    /// <param name="destination">A disjoint output square with an eight-sample stride.</param>
    private static void InverseDct2Level(ReadOnlySpan<float> source, int size, Span<float> destination)
    {
        const bool Inverse = true;
        int half = size / 2;
        if (size == 8)
        {
            ref float input = ref MemoryMarshal.GetReference(source);
            ref float output = ref MemoryMarshal.GetReference(destination);
            if (Vector512.IsHardwareAccelerated)
            {
                // A register holds all four rows of one frequency quadrant. The same lane of a, b, c and d
                // contains the four inputs for one 2x2 group.
                Vector512<float> a = LoadDct2Quadrant512(ref input);
                Vector512<float> b = LoadDct2Quadrant512(ref Unsafe.Add(ref input, 4));
                Vector512<float> c = LoadDct2Quadrant512(ref Unsafe.Add(ref input, 32));
                Vector512<float> d = LoadDct2Quadrant512(ref Unsafe.Add(ref input, 36));
                Dct2Operator.Invoke(ref a, ref b, ref c, ref d, Inverse);

                // Interleave the left and right samples and store them into alternating rows. The low half
                // contains the first two row pairs and the high half contains the last two.
                CoefficientLayoutOperator.Invoke(ref a, ref b, true);
                CoefficientLayoutOperator.Invoke(ref c, ref d, true);

                StoreDct2SpatialRows(ref output, a);
                StoreDct2SpatialRows(ref Unsafe.Add(ref output, 8), c);
                StoreDct2SpatialRows(ref Unsafe.Add(ref output, 32), b);
                StoreDct2SpatialRows(ref Unsafe.Add(ref output, 40), d);
                return;
            }

            if (Vector256.IsHardwareAccelerated)
            {
                // Two four-coefficient rows from each quadrant fill a register. Each batch reconstructs two spatial row pairs.
                for (int y = 0; y < 4; y += 2)
                {
                    ref float row = ref Unsafe.Add(ref input, y * 8);
                    Vector256<float> a = LoadDct2QuadrantRows(ref row);
                    Vector256<float> b = LoadDct2QuadrantRows(ref Unsafe.Add(ref row, 4));
                    Vector256<float> c = LoadDct2QuadrantRows(ref Unsafe.Add(ref row, 32));
                    Vector256<float> d = LoadDct2QuadrantRows(ref Unsafe.Add(ref row, 36));
                    Dct2Operator.Invoke(ref a, ref b, ref c, ref d, Inverse);

                    // The layout operation gives one contiguous spatial row per register.
                    CoefficientLayoutOperator.Invoke(ref a, ref b, true);
                    CoefficientLayoutOperator.Invoke(ref c, ref d, true);

                    ref float top = ref Unsafe.Add(ref output, y * 16);
                    a.StoreUnsafe(ref top);
                    b.StoreUnsafe(ref Unsafe.Add(ref top, 16));
                    c.StoreUnsafe(ref Unsafe.Add(ref top, 8));
                    d.StoreUnsafe(ref Unsafe.Add(ref top, 24));
                }

                return;
            }

            if (Vector128.IsHardwareAccelerated)
            {
                for (int y = 0; y < 4; y++)
                {
                    ref float row = ref Unsafe.Add(ref input, y * 8);
                    Vector128<float> a = Vector128.LoadUnsafe(ref row);
                    Vector128<float> b = Vector128.LoadUnsafe(ref Unsafe.Add(ref row, 4));
                    Vector128<float> c = Vector128.LoadUnsafe(ref Unsafe.Add(ref row, 32));
                    Vector128<float> d = Vector128.LoadUnsafe(ref Unsafe.Add(ref row, 36));
                    Dct2Operator.Invoke(ref a, ref b, ref c, ref d, Inverse);

                    // Interleaving the two corner registers gives the first and second halves of each spatial row.
                    CoefficientLayoutOperator.Invoke(ref a, ref b, true);
                    CoefficientLayoutOperator.Invoke(ref c, ref d, true);

                    ref float top = ref Unsafe.Add(ref output, y * 16);
                    a.StoreUnsafe(ref top);
                    b.StoreUnsafe(ref Unsafe.Add(ref top, 4));
                    c.StoreUnsafe(ref Unsafe.Add(ref top, 8));
                    d.StoreUnsafe(ref Unsafe.Add(ref top, 12));
                }

                return;
            }
        }

        for (int y = 0; y < half; y++)
        {
            for (int x = 0; x < half; x++)
            {
                float a = source[(y * 8) + x];
                float b = source[(y * 8) + half + x];
                float c = source[((y + half) * 8) + x];
                float d = source[((y + half) * 8) + half + x];
                Dct2Operator.Invoke(ref a, ref b, ref c, ref d, Inverse);

                // Group (x, y) expands to two adjacent columns of rows 2*y and 2*y + 1.
                int top = (y * 16) + (2 * x);
                destination[top] = a;
                destination[top + 1] = b;
                destination[top + 8] = c;
                destination[top + 9] = d;
            }
        }
    }

    /// <summary>
    /// Loads two consecutive four-coefficient rows of one DCT2 quadrant.
    /// </summary>
    /// <param name="source">The first coefficient of the first row.</param>
    /// <returns>The two quadrant rows in low-to-high order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> LoadDct2QuadrantRows(ref float source)
        => Vector256.Create(Vector128.LoadUnsafe(ref source), Vector128.LoadUnsafe(ref Unsafe.Add(ref source, 8)));

    /// <summary>
    /// Loads all four four-coefficient rows of one DCT2 quadrant.
    /// </summary>
    /// <param name="source">The first coefficient of the quadrant.</param>
    /// <returns>The four quadrant rows in low-to-high order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> LoadDct2Quadrant512(ref float source)
        => Vector512.Create(LoadDct2QuadrantRows(ref source), LoadDct2QuadrantRows(ref Unsafe.Add(ref source, 16)));

    /// <summary>
    /// Stores two reconstructed spatial rows of the same parity in a full DCT2 level.
    /// </summary>
    /// <param name="destination">The first sample of the earlier row.</param>
    /// <param name="rows">The two eight-sample rows, in low and high halves.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreDct2SpatialRows(ref float destination, Vector512<float> rows)
    {
        // Each row comes from a different 2x2 group row. There is one intervening row in the spatial layout.
        rows.GetLower().StoreUnsafe(ref destination);
        rows.GetUpper().StoreUnsafe(ref Unsafe.Add(ref destination, 16));
    }

    /// <summary>
    /// Reconstructs four interleaved four-by-four DCT blocks.
    /// </summary>
    /// <param name="coefficients">The complete coefficient block.</param>
    /// <param name="destination">The output block.</param>
    /// <param name="stride">The output row stride.</param>
    /// <param name="scratch">The subblock and inverse-transform storage.</param>
    private static void InverseDct4(ReadOnlySpan<float> coefficients, Span<float> destination, int stride, Span<float> scratch)
    {
        Vector4 dcs = GetSubBlockDcs(coefficients);
        if (Vector256.IsHardwareAccelerated)
        {
            ref float source = ref MemoryMarshal.GetReference(coefficients);
            ref float output = ref MemoryMarshal.GetReference(destination);
            Vector256<int> blockOrder = Vector256.Create(0, 2, 4, 6, 1, 3, 5, 7);
            nuint rowStride = (uint)stride;
            for (nuint by = 0; by < 2; by++)
            {
                // The coded row interleaves the left and right blocks. Put each block in a 128-bit half and restore its DC
                // before applying the same two inverse butterflies as InverseDct.
                ref float row = ref Unsafe.Add(ref source, by * 8);
                Vector256<float> v0 = Vector256.Shuffle(Vector256.LoadUnsafe(ref row), blockOrder);
                Vector256<float> v1 = Vector256.Shuffle(Vector256.LoadUnsafe(ref row, 16), blockOrder);
                Vector256<float> v2 = Vector256.Shuffle(Vector256.LoadUnsafe(ref row, 32), blockOrder);
                Vector256<float> v3 = Vector256.Shuffle(Vector256.LoadUnsafe(ref row, 48), blockOrder);
                int dcIndex = (int)(by * 2);
                v0 = v0.WithElement(0, dcs[dcIndex]).WithElement(4, dcs[dcIndex + 1]);
                Inverse4<Vector256<float>, Vector256Operator>(ref v0, ref v1, ref v2, ref v3);
                SimdUtils.Transpose4(v0, v1, v2, v3, out v0, out v1, out v2, out v3);
                Inverse4<Vector256<float>, Vector256Operator>(ref v0, ref v1, ref v2, ref v3);

                // The two spatial blocks are adjacent, so each register now holds a complete output row.
                ref float spatial = ref Unsafe.Add(ref output, by * 4 * rowStride);
                v0.StoreUnsafe(ref spatial);
                v1.StoreUnsafe(ref spatial, rowStride);
                v2.StoreUnsafe(ref spatial, 2 * rowStride);
                v3.StoreUnsafe(ref spatial, 3 * rowStride);
            }

            return;
        }

        Span<float> block = scratch[..16];
        for (int by = 0; by < 2; by++)
        {
            for (int bx = 0; bx < 2; bx++)
            {
                for (int y = 0; y < 4; y++)
                {
                    for (int x = 0; x < 4; x++)
                    {
                        block[(y * 4) + x] = coefficients[((by + (y * 2)) * 8) + bx + (x * 2)];
                    }
                }

                block[0] = dcs[(by * 2) + bx];
                InverseDct(block, 4, 4, destination[((by * 4 * stride) + (bx * 4))..], stride, scratch[16..]);
            }
        }
    }

    /// <summary>
    /// Reconstructs two four-by-eight DCT blocks in the requested spatial orientation.
    /// </summary>
    /// <param name="coefficients">The complete coefficient block.</param>
    /// <param name="destination">The output block.</param>
    /// <param name="stride">The output row stride.</param>
    /// <param name="horizontal">Whether each subblock has eight columns and four rows.</param>
    /// <param name="scratch">The subblock and inverse-transform storage.</param>
    private static void InverseDct4By8(ReadOnlySpan<float> coefficients, Span<float> destination, int stride, bool horizontal, Span<float> scratch)
    {
        float first = coefficients[0] + coefficients[8];
        float second = coefficients[0] - coefficients[8];
        Span<float> block = scratch[..32];
        for (int index = 0; index < 2; index++)
        {
            for (int y = 0; y < 4; y++)
            {
                coefficients.Slice(((2 * y) + index) * 8, 8).CopyTo(block.Slice(y * 8, 8));
            }

            block[0] = index == 0 ? first : second;
            int offset = horizontal ? index * 4 * stride : index * 4;
            InverseDct(block, horizontal ? 4 : 8, horizontal ? 8 : 4, destination[offset..], stride, scratch[32..]);
        }
    }

    /// <summary>
    /// Reconstructs the AFV quadrant and its adjacent DCT quadrants.
    /// </summary>
    /// <param name="coefficients">The complete coefficient block.</param>
    /// <param name="destination">The output block.</param>
    /// <param name="stride">The output row stride.</param>
    /// <param name="kind">The horizontal and vertical AFV reflection bits.</param>
    /// <param name="scratch">The subblocks, AFV output and inverse-transform storage.</param>
    private static void InverseAfv(ReadOnlySpan<float> coefficients, Span<float> destination, int stride, int kind, Span<float> scratch)
    {
        int quadrantX = kind & 1;
        int quadrantY = kind / 2;
        Span<float> block = scratch[..32];
        Span<float> afv = scratch.Slice(32, 16);
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                block[(y * 4) + x] = coefficients[(y * 16) + (x * 2)];
            }
        }

        block[0] = ((coefficients[0] + coefficients[8]) + coefficients[1]) * 4F;
        InverseAfvBasis(block[..16], afv);
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                int sourceY = quadrantY == 0 ? y : 3 - y;
                int sourceX = quadrantX == 0 ? x : 3 - x;
                destination[(((quadrantY * 4) + y) * stride) + (quadrantX * 4) + x] = afv[(sourceY * 4) + sourceX];
            }
        }

        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                block[(y * 4) + x] = coefficients[(y * 16) + (x * 2) + 1];
            }
        }

        block[0] = (coefficients[0] + coefficients[8]) - coefficients[1];
        int rightOffset = (quadrantY * 4 * stride) + ((1 - quadrantX) * 4);
        InverseDct(block[..16], 4, 4, destination[rightOffset..], stride, scratch[48..]);
        for (int y = 0; y < 4; y++)
        {
            coefficients.Slice(((2 * y) + 1) * 8, 8).CopyTo(block.Slice(y * 8, 8));
        }

        block[0] = coefficients[0] - coefficients[8];
        InverseDct(block, 4, 8, destination[((1 - quadrantY) * 4 * stride)..], stride, scratch[48..]);
    }

    /// <summary>
    /// Evaluates the normative AFV basis with independent spatial positions in SIMD lanes.
    /// </summary>
    /// <param name="coefficients">The sixteen AFV coefficients.</param>
    /// <param name="destination">The sixteen spatial positions in row-major order.</param>
    private static void InverseAfvBasis(ReadOnlySpan<float> coefficients, Span<float> destination)
    {
        if (Vector512.IsHardwareAccelerated)
        {
            AfvColumns<Vector512<float>, Vector512Operator>(coefficients, destination);
        }
        else if (Vector256.IsHardwareAccelerated)
        {
            AfvColumns<Vector256<float>, Vector256Operator>(coefficients, destination);
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            AfvColumns<Vector128<float>, Vector128Operator>(coefficients, destination);
        }
        else
        {
            AfvColumns<float, ScalarOperator>(coefficients, destination);
        }
    }

    /// <summary>
    /// Evaluates complete SIMD batches of the sixteen independent AFV output positions.
    /// </summary>
    /// <typeparam name="TLanes">The scalar or SIMD storage.</typeparam>
    /// <typeparam name="TOperator">The lane arithmetic.</typeparam>
    /// <param name="coefficients">The AFV coefficients.</param>
    /// <param name="destination">The sixteen spatial positions.</param>
    private static void AfvColumns<TLanes, TOperator>(ReadOnlySpan<float> coefficients, Span<float> destination)
        where TLanes : unmanaged
        where TOperator : struct, ILaneOperator<TLanes>
    {
        ReadOnlySpan<float> basis = AfvBasis;
        ref float weights = ref MemoryMarshal.GetReference(basis);
        ref float output = ref MemoryMarshal.GetReference(destination);
        int lanes = Unsafe.SizeOf<TLanes>() / sizeof(float);
        for (int column = 0; column < 16; column += lanes)
        {
            TLanes sum = default;
            for (int coefficient = 0; coefficient < 16; coefficient++)
            {
                TLanes weight = TOperator.Load(ref Unsafe.Add(ref weights, (coefficient * 16) + column));

                // Each basis row supplies the weight of one coefficient at consecutive output positions.
                // Keep the specified coefficient summation order. Unlike the DCT butterflies, this is a fixed sixteen-term basis.
                sum = TOperator.Add(sum, TOperator.Multiply(weight, coefficients[coefficient]));
            }

            TOperator.Store(sum, ref Unsafe.Add(ref output, column));
        }
    }

    /// <summary>
    /// Expands the four lowest coefficients into the DC values of the four spatial subblocks.
    /// </summary>
    /// <param name="coefficients">The complete coefficient block.</param>
    /// <returns>The DC values in top-left, top-right, bottom-left, bottom-right order.</returns>
    private static Vector4 GetSubBlockDcs(ReadOnlySpan<float> coefficients)
    {
        float a = coefficients[0];
        float b = coefficients[1];
        float c = coefficients[8];
        float d = coefficients[9];
        return new Vector4(((a + b) + c) + d, ((a + b) - c) - d, ((a - b) + c) - d, ((a - b) - c) + d);
    }

    /// <summary>
    /// Converts loaded transform rows between spatial and interleaved coefficient order.
    /// </summary>
    /// <remarks>
    /// The conversion only reorders bits. The caller loads and stores the rows, and calls the arithmetic operator
    /// independently of this conversion. Each overload covers full registers without a remainder.
    /// </remarks>
    private readonly struct CoefficientLayoutOperator
    {
        /// <summary>
        /// Converts one scalar Identity row between adjacent spatial quadrants and alternating coefficient slots.
        /// </summary>
        /// <param name="v0">The first loaded sample.</param>
        /// <param name="v1">The second loaded sample.</param>
        /// <param name="v2">The third loaded sample.</param>
        /// <param name="v3">The fourth loaded sample.</param>
        /// <param name="v4">The fifth loaded sample.</param>
        /// <param name="v5">The sixth loaded sample.</param>
        /// <param name="v6">The seventh loaded sample.</param>
        /// <param name="v7">The eighth loaded sample.</param>
        /// <param name="interleave">Whether to put the row in alternating coefficient order.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(
            ref float v0,
            ref float v1,
            ref float v2,
            ref float v3,
            ref float v4,
            ref float v5,
            ref float v6,
            ref float v7,
            bool interleave)
        {
            // L0 and R3 stay at the ends. The two cycles permute the six interior samples in place.
            float first = v1;
            float second = v3;
            if (interleave)
            {
                v1 = v4;
                v4 = v2;
                v2 = first;

                v3 = v5;
                v5 = v6;
                v6 = second;
            }
            else
            {
                v1 = v2;
                v2 = v4;
                v4 = first;

                v3 = v6;
                v6 = v5;
                v5 = second;
            }
        }

        /// <summary>
        /// Converts two registers between consecutive pairs and their separate even and odd lanes.
        /// </summary>
        /// <param name="first">The even lanes when interleaving, or the first half of the pairs when separating.</param>
        /// <param name="second">The odd lanes when interleaving, or the second half of the pairs when separating.</param>
        /// <param name="interleave">Whether to combine pairs into consecutive lanes.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(ref Vector128<float> first, ref Vector128<float> second, bool interleave)
        {
            Vector128<int> lower;
            Vector128<int> upper;
            if (interleave)
            {
                SimdUtils.Interleave2(first.AsInt32(), second.AsInt32(), out lower, out upper);
            }
            else
            {
                SimdUtils.Deinterleave2(first.AsInt32(), second.AsInt32(), out lower, out upper);
            }

            first = lower.AsSingle();
            second = upper.AsSingle();
        }

        /// <inheritdoc cref="Invoke(ref Vector128{float}, ref Vector128{float}, bool)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(ref Vector256<float> first, ref Vector256<float> second, bool interleave)
        {
            Vector256<int> lower;
            Vector256<int> upper;
            if (interleave)
            {
                SimdUtils.Interleave2(first.AsInt32(), second.AsInt32(), out lower, out upper);
            }
            else
            {
                SimdUtils.Deinterleave2(first.AsInt32(), second.AsInt32(), out lower, out upper);
            }

            first = lower.AsSingle();
            second = upper.AsSingle();
        }

        /// <inheritdoc cref="Invoke(ref Vector128{float}, ref Vector128{float}, bool)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(ref Vector512<float> first, ref Vector512<float> second, bool interleave)
        {
            Vector512<int> lower;
            Vector512<int> upper;
            if (interleave)
            {
                SimdUtils.Interleave2(first.AsInt32(), second.AsInt32(), out lower, out upper);
            }
            else
            {
                SimdUtils.Deinterleave2(first.AsInt32(), second.AsInt32(), out lower, out upper);
            }

            first = lower.AsSingle();
            second = upper.AsSingle();
        }

        /// <summary>
        /// Reorders one Identity row between adjacent spatial quadrants and alternating coefficient lanes.
        /// </summary>
        /// <param name="row">The full eight-sample row.</param>
        /// <param name="interleave">Whether to put the row in alternating coefficient order.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(ref Vector256<float> row, bool interleave)
        {
            // A spatial row is L0, L1, L2, L3, R0, R1, R2, R3. Its coefficients are L0, R0, L1, R1, L2, R2, L3, R3.
            Vector256<int> order = interleave ? Vector256.Create(0, 4, 1, 5, 2, 6, 3, 7) : Vector256.Create(0, 2, 4, 6, 1, 3, 5, 7);
            row = Vector256.ShuffleNative(row, order);
        }

        /// <summary>
        /// Reorders the two Identity rows between adjacent spatial quadrants and alternating coefficient lanes.
        /// </summary>
        /// <param name="rows">The top pair of quadrants in the low half and the bottom pair in the high half.</param>
        /// <param name="interleave">Whether to put the rows in alternating coefficient order.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(ref Vector512<float> rows, bool interleave)
        {
            // Apply the eight-lane permutation independently to both spatial rows. The halves keep their original order.
            Vector512<int> order = interleave
                ? Vector512.Create(0, 4, 1, 5, 2, 6, 3, 7, 8, 12, 9, 13, 10, 14, 11, 15)
                : Vector512.Create(0, 2, 4, 6, 1, 3, 5, 7, 8, 10, 12, 14, 9, 11, 13, 15);

            rows = Vector512.ShuffleNative(rows, order);
        }

        /// <summary>
        /// Groups alternate columns of two interleaved Identity rows for the ordered reduction.
        /// </summary>
        /// <param name="top">The top row with alternating left and right quadrant lanes.</param>
        /// <param name="bottom">The bottom row with alternating left and right quadrant lanes.</param>
        /// <param name="even">Columns zero and two, one lane per quadrant in each half.</param>
        /// <param name="odd">Columns one and three, one lane per quadrant in each half.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ArrangeIdentityColumns(Vector256<float> top, Vector256<float> bottom, out Vector256<float> even, out Vector256<float> odd)
        {
            // Each 64-bit pair holds the two adjacent quadrants at one column. Unpack pairs from both rows to group all four quadrants.
            even = Vector256_.UnpackLow(top.AsInt64(), bottom.AsInt64()).AsSingle();
            odd = Vector256_.UnpackHigh(top.AsInt64(), bottom.AsInt64()).AsSingle();
        }

        /// <summary>
        /// Groups consecutive columns of the four Identity quadrant rows for the ordered reduction.
        /// </summary>
        /// <param name="rows">The four quadrant rows in spatial order, with four consecutive lanes per quadrant.</param>
        /// <returns>One entire column per 128-bit quarter, in left-to-right order.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<float> ArrangeIdentityColumns(Vector512<float> rows)
        {
            // Input lanes are grouped by quadrant. Output lanes are grouped by column, with all four quadrants per column.
            Vector512<int> order = Vector512.Create(0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15);
            return Vector512.ShuffleNative(rows, order);
        }
    }

    /// <summary>
    /// Applies or removes the Identity predictor on loaded samples.
    /// </summary>
    /// <remarks>
    /// The forward transform also accumulates the original sample values, one sum per quadrant. Each width adds in
    /// row-major order to preserve rounding. The caller owns the coefficient layout and the mean normalization.
    /// </remarks>
    private readonly struct IdentityOperator
    {
        /// <summary>
        /// Transforms four samples of one quadrant in spatial order.
        /// </summary>
        /// <param name="x0">The first sample or residual.</param>
        /// <param name="x1">The second sample or residual.</param>
        /// <param name="x2">The third sample or residual.</param>
        /// <param name="x3">The fourth sample or residual.</param>
        /// <param name="center">The quadrant predictor.</param>
        /// <param name="sum">The running sum of original samples.</param>
        /// <param name="inverse">Whether to reconstruct samples from residuals.</param>
        /// <returns>The updated sum for the forward transform.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Invoke(ref float x0, ref float x1, ref float x2, ref float x3, float center, float sum, bool inverse)
        {
            if (inverse)
            {
                x0 += center;
                x1 += center;
                x2 += center;
                x3 += center;
                return sum;
            }

            // The mean uses the original samples. Accumulate them before subtracting the predictor.
            sum = (((sum + x0) + x1) + x2) + x3;
            x0 -= center;
            x1 -= center;
            x2 -= center;
            x3 -= center;
            return sum;
        }

        /// <summary>
        /// Transforms four quadrant rows, one per register.
        /// </summary>
        /// <param name="tl">The top-left quadrant row.</param>
        /// <param name="tr">The top-right quadrant row.</param>
        /// <param name="bl">The bottom-left quadrant row.</param>
        /// <param name="br">The bottom-right quadrant row.</param>
        /// <param name="tlCenter">The top-left predictor broadcast over four samples.</param>
        /// <param name="trCenter">The top-right predictor broadcast over four samples.</param>
        /// <param name="blCenter">The bottom-left predictor broadcast over four samples.</param>
        /// <param name="brCenter">The bottom-right predictor broadcast over four samples.</param>
        /// <param name="sums">The four running sums in spatial quadrant order.</param>
        /// <param name="inverse">Whether to reconstruct samples from residuals.</param>
        /// <returns>The updated sums for the forward transform.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(
            ref Vector128<float> tl,
            ref Vector128<float> tr,
            ref Vector128<float> bl,
            ref Vector128<float> br,
            Vector128<float> tlCenter,
            Vector128<float> trCenter,
            Vector128<float> blCenter,
            Vector128<float> brCenter,
            Vector128<float> sums,
            bool inverse)
        {
            if (inverse)
            {
                tl += tlCenter;
                tr += trCenter;
                bl += blCenter;
                br += brCenter;
                return sums;
            }

            // Each transposed register holds the same column of all four quadrants. Add the columns in scalar order.
            SimdUtils.Transpose4(tl, tr, bl, br, out Vector128<float> x0, out Vector128<float> x1, out Vector128<float> x2, out Vector128<float> x3);

            tl -= tlCenter;
            tr -= trCenter;
            bl -= blCenter;
            br -= brCenter;
            return (((sums + x0) + x1) + x2) + x3;
        }

        /// <summary>
        /// Transforms two spatial rows, one per register, with alternating left and right quadrant lanes.
        /// </summary>
        /// <param name="top">The top two interleaved quadrant rows.</param>
        /// <param name="bottom">The bottom two interleaved quadrant rows.</param>
        /// <param name="topCenters">The alternating top-left and top-right predictors.</param>
        /// <param name="bottomCenters">The alternating bottom-left and bottom-right predictors.</param>
        /// <param name="sums">The four running sums in spatial quadrant order.</param>
        /// <param name="inverse">Whether to reconstruct samples from residuals.</param>
        /// <returns>The updated sums for the forward transform.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(
            ref Vector256<float> top,
            ref Vector256<float> bottom,
            Vector256<float> topCenters,
            Vector256<float> bottomCenters,
            Vector128<float> sums,
            bool inverse)
        {
            if (inverse)
            {
                top += topCenters;
                bottom += bottomCenters;
                return sums;
            }

            // The layout operation groups the quadrants by column. Fold columns 0, 1, 2 and 3 in that order.
            CoefficientLayoutOperator.ArrangeIdentityColumns(top, bottom, out Vector256<float> even, out Vector256<float> odd);

            top -= topCenters;
            bottom -= bottomCenters;
            return (((sums + even.GetLower()) + odd.GetLower()) + even.GetUpper()) + odd.GetUpper();
        }

        /// <summary>
        /// Transforms all four quadrant rows in one register, one spatial row per half.
        /// </summary>
        /// <param name="samples">The samples or residuals, with four consecutive lanes per quadrant.</param>
        /// <param name="centers">The four predictors in the same lane order as the samples.</param>
        /// <param name="sums">The four running sums in spatial quadrant order.</param>
        /// <param name="inverse">Whether to reconstruct samples from residuals.</param>
        /// <returns>The updated sums for the forward transform.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<float> Invoke(ref Vector512<float> samples, Vector512<float> centers, Vector128<float> sums, bool inverse)
        {
            if (inverse)
            {
                samples += centers;
                return sums;
            }

            // Transpose the original samples so each 128-bit quarter holds one column across all four quadrants.
            // Add the four quarters from left to right to preserve the scalar addition order.
            Vector512<float> columns = CoefficientLayoutOperator.ArrangeIdentityColumns(samples);
            Vector256<float> first = columns.GetLower();
            Vector256<float> last = columns.GetUpper();
            samples -= centers;
            return (((sums + first.GetLower()) + first.GetUpper()) + last.GetLower()) + last.GetUpper();
        }
    }

    /// <summary>
    /// Applies the DCT2 butterfly to loaded values, with one independent 2x2 group per lane.
    /// </summary>
    /// <remarks>
    /// Arguments have the same corner order on input and output. Each width follows the scalar order of additions
    /// and subtractions so the coefficient decisions see the same rounding.
    /// </remarks>
    private readonly struct Dct2Operator
    {
        /// <summary>
        /// Applies the butterfly to one 2x2 group.
        /// </summary>
        /// <param name="a">The top-left sample or frequency.</param>
        /// <param name="b">The top-right sample or frequency.</param>
        /// <param name="c">The bottom-left sample or frequency.</param>
        /// <param name="d">The bottom-right sample or frequency.</param>
        /// <param name="inverse">Whether to reconstruct without the forward scale.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(ref float a, ref float b, ref float c, ref float d, bool inverse)
        {
            // Share the first sum and difference. Apply the bottom terms one at a time in the original order.
            // Keep the original c until both bottom outputs are computed.
            float sum = a + b;
            float difference = a - b;
            a = (sum + c) + d;
            b = (sum - c) - d;
            float third = (difference + c) - d;
            d = (difference - c) + d;
            c = third;

            // The inverse uses the same sums and differences without the forward normalization.
            if (!inverse)
            {
                a *= 0.25F;
                b *= 0.25F;
                c *= 0.25F;
                d *= 0.25F;
            }
        }

        /// <inheritdoc cref="Invoke(ref float, ref float, ref float, ref float, bool)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(ref Vector128<float> a, ref Vector128<float> b, ref Vector128<float> c, ref Vector128<float> d, bool inverse)
        {
            Vector128<float> sum = a + b;
            Vector128<float> difference = a - b;
            a = (sum + c) + d;
            b = (sum - c) - d;
            Vector128<float> third = (difference + c) - d;
            d = (difference - c) + d;
            c = third;

            // The inverse uses the same sums and differences without the forward normalization.
            if (!inverse)
            {
                Vector128<float> quarter = Vector128.Create(0.25F);
                a *= quarter;
                b *= quarter;
                c *= quarter;
                d *= quarter;
            }
        }

        /// <inheritdoc cref="Invoke(ref float, ref float, ref float, ref float, bool)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(ref Vector256<float> a, ref Vector256<float> b, ref Vector256<float> c, ref Vector256<float> d, bool inverse)
        {
            Vector256<float> sum = a + b;
            Vector256<float> difference = a - b;
            a = (sum + c) + d;
            b = (sum - c) - d;
            Vector256<float> third = (difference + c) - d;
            d = (difference - c) + d;
            c = third;

            // The inverse uses the same sums and differences without the forward normalization.
            if (!inverse)
            {
                Vector256<float> quarter = Vector256.Create(0.25F);
                a *= quarter;
                b *= quarter;
                c *= quarter;
                d *= quarter;
            }
        }

        /// <inheritdoc cref="Invoke(ref float, ref float, ref float, ref float, bool)"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Invoke(ref Vector512<float> a, ref Vector512<float> b, ref Vector512<float> c, ref Vector512<float> d, bool inverse)
        {
            Vector512<float> sum = a + b;
            Vector512<float> difference = a - b;
            a = (sum + c) + d;
            b = (sum - c) - d;
            Vector512<float> third = (difference + c) - d;
            d = (difference - c) + d;
            c = third;

            // The inverse uses the same sums and differences without the forward normalization.
            if (!inverse)
            {
                Vector512<float> quarter = Vector512.Create(0.25F);
                a *= quarter;
                b *= quarter;
                c *= quarter;
                d *= quarter;
            }
        }
    }
}
