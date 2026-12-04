// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Numerics.Tensors;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;

/// <summary>
/// Finds the VarDCT chroma-from-luma factors of each 64-by-64 color tile.
/// </summary>
/// <remarks>
/// <para>
/// A color tile collects the scaled AC coefficients of its transforms. For X, the luma term is Y times the X weights.
/// For B, the luma term is Y times the B weights. Each term pair gives one residual line a * factor + b,
/// where a = luma / <see cref="ColorFactor"/> and b = baseCorrelation * luma - chroma. The search finds the integer factor
/// that minimizes the residual cost of the tile.
/// </para>
/// <para>
/// Effort rules: effort 7 and up runs a DCT8 pre-pass for the AC strategy search (<see cref="ComputeDct8Tile"/>).
/// Effort 5 and up computes the final factors from the selected strategies and quantizers
/// (<see cref="BeginTile"/>, <see cref="AddVarblock"/>, <see cref="EndTile"/>). Efforts 5 and 6 use the closed-form
/// least-squares solver; effort 7 and up uses the Newton solver. Below effort 5, all factors stay zero.
/// The DC factors are always zero: the format allows DC factors, but the reference encoder never searches for them.
/// </para>
/// </remarks>
internal sealed class JxlChromaFromLumaSearch
{
    /// <summary>
    /// The default color factor. One factor step changes the correlation by 1/84.
    /// </summary>
    public const int ColorFactor = 84;

    /// <summary>
    /// The default base correlation of X from Y.
    /// </summary>
    public const float BaseCorrelationX = 0F;

    /// <summary>
    /// The default base correlation of B from Y.
    /// </summary>
    public const float BaseCorrelationB = 1F;

    /// <summary>
    /// The width and height of one color tile in eight-by-eight blocks.
    /// </summary>
    public const int TileDimension = 8;

    /// <summary>
    /// The coefficient capacity of one tile plane. Transforms never cross a 64-by-64 tile, so one tile holds at most 64 * 64 coefficients.
    /// </summary>
    private const int TileCoefficientCount = 64 * 64;

    /// <summary>
    /// The coefficient count of one eight-by-eight block.
    /// </summary>
    private const int BlockSize = 64;

    /// <summary>
    /// The raw strategy of the eight-by-eight DCT that the pre-pass uses.
    /// </summary>
    private const byte Dct8Strategy = 0;

    /// <summary>
    /// The start of the pre-pass storage in the store, after the four tile planes. The pre-pass storage holds the X, Y and B
    /// DCT8 coefficients of two blocks, two staged source blocks, and the transform scratch. See <see cref="GetStoreLength"/>.
    /// </summary>
    private const int PrePassOffset = 4 * TileCoefficientCount;

    /// <summary>
    /// The weight of the factor regularization term distance * factor^2 * count.
    /// </summary>
    private const float DistanceMultiplier = 1E-9F;

    /// <summary>
    /// The empirical multiplier of the global scale and quantizer in the coefficient scale of the main pass.
    /// </summary>
    private const float QuantizationMultiplier = 128F;

    /// <summary>
    /// The reciprocal color factor that converts a factor step to a correlation step.
    /// </summary>
    private const float InverseColorFactor = 1F / ColorFactor;

    /// <summary>
    /// The derivative of the residual cost (|r| + 1)^2 / 3 is 2/3 * (|r| + 1) * sign(r).
    /// </summary>
    private const float DerivativeMultiplier = 1F / 3F * 2F;

    /// <summary>
    /// A line whose residual magnitude at the current factor is at or above this limit is an outlier. It adds no term to the
    /// derivative at the factor or at the factor plus and minus <see cref="NewtonEpsilon"/>.
    /// </summary>
    private const float ResidualLimit = 100F;

    /// <summary>
    /// The step of the central difference that estimates the second derivative.
    /// </summary>
    private const float NewtonEpsilon = 100F;

    /// <summary>
    /// The maximum magnitude of one Newton step.
    /// </summary>
    private const float NewtonStepLimit = 20F;

    /// <summary>
    /// The stabilizer added to the second derivative before the Newton division.
    /// </summary>
    private const float NewtonStabilizer = .85F;

    /// <summary>
    /// The maximum number of Newton iterations.
    /// </summary>
    private const int NewtonIterations = 20;

    /// <summary>
    /// The factor change that moves a solution toward zero. Large transforms otherwise give red-green oscillations.
    /// </summary>
    private const float TowardsZero = 2.6F;

    /// <summary>
    /// The number of coefficients in each tile plane.
    /// </summary>
    private int count;

    /// <summary>
    /// The width of the current tile in blocks.
    /// </summary>
    private int tileColumns;

    /// <summary>
    /// The height of the current tile in blocks.
    /// </summary>
    private int tileRows;

    /// <summary>
    /// Gets the length of the store that the caller allocates once and passes to each method of this search.
    /// </summary>
    /// <returns>
    /// The length of four tile planes (the X line slopes, the X line offsets, the B line slopes and the B line offsets), then the
    /// pre-pass storage at <see cref="PrePassOffset"/>.
    /// </returns>
    public static int GetStoreLength() => PrePassOffset + (8 * BlockSize) + JxlDct.GetScratchLength(Dct8Strategy);

    /// <summary>
    /// Gets a value indicating whether an effort runs the DCT8 pre-pass before the AC strategy search.
    /// </summary>
    /// <param name="effort">The encoder effort, from 1 through 10.</param>
    /// <returns><see langword="true"/> at effort 7 and up.</returns>
    public static bool UsesDct8PrePass(int effort) => effort >= 7;

    /// <summary>
    /// Gets a value indicating whether an effort computes the final factors of each tile.
    /// </summary>
    /// <param name="effort">The encoder effort, from 1 through 10.</param>
    /// <returns><see langword="true"/> at effort 5 and up. Lower efforts keep all factors zero.</returns>
    public static bool UsesTileSearch(int effort) => effort >= 5;

    /// <summary>
    /// Gets a value indicating whether the final tile search of an effort uses the closed-form least-squares solver.
    /// </summary>
    /// <param name="effort">The encoder effort, from 5 through 10.</param>
    /// <returns><see langword="true"/> at efforts 5 and 6. Effort 7 and up uses the Newton solver.</returns>
    public static bool UsesFastSolver(int effort) => effort <= 6;

    /// <summary>
    /// Computes the pre-pass factors of one tile from DCT8 transforms of all its blocks.
    /// </summary>
    /// <param name="store">The store of the search, with the length of <see cref="GetStoreLength"/>.</param>
    /// <param name="x">The X plane, padded to whole blocks.</param>
    /// <param name="y">The Y plane, padded to whole blocks.</param>
    /// <param name="b">The B plane, padded to whole blocks.</param>
    /// <param name="tile">The tile in block coordinates. It has at most <see cref="TileDimension"/> blocks on each axis.</param>
    /// <param name="weights">The three 64-value DCT8 forward weight planes in X, Y, B order.</param>
    /// <param name="xFactor">The Y-to-X factor.</param>
    /// <param name="bFactor">The Y-to-B factor.</param>
    public void ComputeDct8Tile(
        Span<float> store,
        Buffer2D<float> x,
        Buffer2D<float> y,
        Buffer2D<float> b,
        Rectangle tile,
        ReadOnlySpan<float> weights,
        out sbyte xFactor,
        out sbyte bFactor)
    {
        this.BeginTile(tile);
        Span<float> prePass = store[PrePassOffset..];
        Span<float> transformed = prePass[..(6 * BlockSize)];
        Span<float> sourceBlocks = prePass.Slice(6 * BlockSize, 2 * BlockSize);
        Span<float> scratch = prePass[(8 * BlockSize)..];
        Span<float> firstX = transformed[..BlockSize];
        Span<float> firstY = transformed.Slice(BlockSize, BlockSize);
        Span<float> firstB = transformed.Slice(2 * BlockSize, BlockSize);
        Span<float> secondX = transformed.Slice(3 * BlockSize, BlockSize);
        Span<float> secondY = transformed.Slice(4 * BlockSize, BlockSize);
        Span<float> secondB = transformed.Slice(5 * BlockSize, BlockSize);
        int stride = x.Width;

        for (int blockY = tile.Top; blockY < tile.Bottom; blockY++)
        {
            int row = blockY * 8;

            // Borrow the eight source rows of each plane once per block row. An empty span means that an allocator
            // segment divides the rows. Then the blocks of that plane are staged in the source blocks.
            _ = x.DangerousTryGetPaddedRowSpan(row, 7 * stride, out Span<float> rowsX);
            _ = y.DangerousTryGetPaddedRowSpan(row, 7 * stride, out Span<float> rowsY);
            _ = b.DangerousTryGetPaddedRowSpan(row, 7 * stride, out Span<float> rowsB);

            // Two adjacent blocks use one two-block transform, as the JPEG encoder does. The last block of an odd row uses the
            // one-block transform. The first block has its X, Y and B coefficients in the first three slots, and the second block
            // in the next three slots. The blocks are added in raster order.
            for (int blockX = tile.Left; blockX < tile.Right; blockX += 2)
            {
                int blockCount = Math.Min(2, tile.Right - blockX);
                TransformBlocks(x, rowsX, row, blockX, blockCount, sourceBlocks, firstX, secondX, scratch);
                TransformBlocks(y, rowsY, row, blockX, blockCount, sourceBlocks, firstY, secondY, scratch);
                TransformBlocks(b, rowsB, row, blockX, blockCount, sourceBlocks, firstB, secondB, scratch);

                // The pre-pass has no quantizer yet. The coefficient scale is one.
                for (int i = 0; i < blockCount; i++)
                {
                    Span<float> block = transformed.Slice(i * 3 * BlockSize, 3 * BlockSize);
                    this.Append(
                        store,
                        block[..BlockSize],
                        block.Slice(BlockSize, BlockSize),
                        block.Slice(2 * BlockSize, BlockSize),
                        weights[..BlockSize],
                        weights.Slice(2 * BlockSize, BlockSize),
                        1F,
                        1,
                        1);
                }
            }
        }

        // The pre-pass always uses the Newton solver.
        this.EndTile(store, false, out xFactor, out bFactor);
    }

    /// <summary>
    /// Starts the final search of one tile. Then the caller adds each transform whose first block is in the tile.
    /// </summary>
    /// <param name="tile">The tile in block coordinates. It has at most <see cref="TileDimension"/> blocks on each axis.</param>
    public void BeginTile(Rectangle tile)
    {
        this.count = 0;
        this.tileColumns = tile.Width;
        this.tileRows = tile.Height;
    }

    /// <summary>
    /// Adds the scaled AC coefficients of one transform to the current tile.
    /// </summary>
    /// <param name="store">The store of the search, with the length of <see cref="GetStoreLength"/>.</param>
    /// <param name="strategy">The raw transform strategy, from zero through 26.</param>
    /// <param name="coefficients">
    /// Three contiguous X, Y and B planes in the transform layout (longer axis contiguous). Each plane has 64 values per covered block.
    /// The lowest-frequency positions are ignored.
    /// </param>
    /// <param name="weights">The three forward weight planes of the strategy, in the same layout.</param>
    /// <param name="globalScale">The global scale with sixteen fraction bits.</param>
    /// <param name="quantizer">The raw AC quantizer of the transform, from one through 256.</param>
    /// <remarks>
    /// A transform that is wider or taller than the tile does not add coefficients. This happens only in partial tiles at the image edge.
    /// </remarks>
    public void AddVarblock(Span<float> store, byte strategy, ReadOnlySpan<float> coefficients, ReadOnlySpan<float> weights, int globalScale, int quantizer)
    {
        int coveredX = JxlCoefficientOrder.StrategyWidths[strategy];
        int coveredY = JxlCoefficientOrder.StrategyHeights[strategy];
        if (coveredX > this.tileColumns || coveredY > this.tileRows)
        {
            return;
        }

        // The quantizer scale is the global scale times 128 times the raw quantizer. The reference encoder found 128 by experiment.
        float scale = (float)(globalScale * (1D / 65536D));
        float quantization = scale * QuantizationMultiplier * quantizer;
        int size = BlockSize * coveredX * coveredY;
        this.Append(
            store,
            coefficients[..size],
            coefficients.Slice(size, size),
            coefficients.Slice(2 * size, size),
            weights[..size],
            weights.Slice(2 * size, size),
            quantization,
            Math.Max(coveredX, coveredY),
            Math.Min(coveredX, coveredY));
    }

    /// <summary>
    /// Finds the factors of the current tile.
    /// </summary>
    /// <param name="store">The store of the search, with the length of <see cref="GetStoreLength"/>.</param>
    /// <param name="fast">Whether to use the closed-form least-squares solver. Otherwise the Newton solver runs.</param>
    /// <param name="xFactor">The Y-to-X factor, from -128 through 127.</param>
    /// <param name="bFactor">The Y-to-B factor, from -128 through 127.</param>
    public void EndTile(Span<float> store, bool fast, out sbyte xFactor, out sbyte bFactor)
    {
        xFactor = FindBestFactor(store[..this.count], store.Slice(TileCoefficientCount, this.count), fast);
        bFactor = FindBestFactor(store.Slice(2 * TileCoefficientCount, this.count), store.Slice(3 * TileCoefficientCount, this.count), fast);
    }

    /// <summary>
    /// Applies the forward DCT8 to one block, or to two adjacent blocks, of one plane.
    /// </summary>
    /// <param name="plane">The plane, padded to whole blocks.</param>
    /// <param name="rows">The eight source rows of the block row, or an empty span when an allocator segment divides them.</param>
    /// <param name="row">The first pixel row of the block row.</param>
    /// <param name="blockX">The block column of the first block.</param>
    /// <param name="blockCount">The number of blocks: 1 or 2.</param>
    /// <param name="sourceBlocks">The 128-value staging plane for divided rows.</param>
    /// <param name="first">The 64 DCT8 coefficients of the first block.</param>
    /// <param name="second">The 64 DCT8 coefficients of the second block. This method does not write them for one block.</param>
    /// <param name="scratch">The transform scratch, with <see cref="JxlDct.GetScratchLength"/> values for the DCT8.</param>
    private static void TransformBlocks(
        Buffer2D<float> plane,
        ReadOnlySpan<float> rows,
        int row,
        int blockX,
        int blockCount,
        Span<float> sourceBlocks,
        Span<float> first,
        Span<float> second,
        Span<float> scratch)
    {
        ReadOnlySpan<float> pixels;
        int stride;
        if (!rows.IsEmpty)
        {
            pixels = rows[(blockX * 8)..];
            stride = plane.Width;
        }
        else
        {
            int width = blockCount * 8;
            for (int dy = 0; dy < 8; dy++)
            {
                plane.DangerousGetRowSpan(row + dy).Slice(blockX * 8, width).CopyTo(sourceBlocks.Slice(dy * width, width));
            }

            pixels = sourceBlocks;
            stride = width;
        }

        if (blockCount == 2)
        {
            JxlDct.TransformFromPixels(pixels, stride, first, second, scratch);
        }
        else
        {
            JxlDct.TransformFromPixels(Dct8Strategy, pixels, stride, first, scratch);
        }
    }

    /// <summary>
    /// Converts one transform to residual lines and appends them to the tile planes.
    /// </summary>
    /// <param name="store">The store of the search, with the tile planes at its start.</param>
    /// <param name="x">The X coefficients.</param>
    /// <param name="y">The Y coefficients.</param>
    /// <param name="b">The B coefficients.</param>
    /// <param name="weightsX">The X forward weights.</param>
    /// <param name="weightsB">The B forward weights.</param>
    /// <param name="quantization">The coefficient scale.</param>
    /// <param name="columns">The longer coefficient dimension in blocks.</param>
    /// <param name="rows">The shorter coefficient dimension in blocks.</param>
    private void Append(
        Span<float> store,
        ReadOnlySpan<float> x,
        ReadOnlySpan<float> y,
        ReadOnlySpan<float> b,
        ReadOnlySpan<float> weightsX,
        ReadOnlySpan<float> weightsB,
        float quantization,
        int columns,
        int rows)
    {
        int size = x.Length;
        Span<float> slopesX = store.Slice(this.count, size);
        Span<float> offsetsX = store.Slice(TileCoefficientCount + this.count, size);
        Span<float> slopesB = store.Slice((2 * TileCoefficientCount) + this.count, size);
        Span<float> offsetsB = store.Slice((3 * TileCoefficientCount) + this.count, size);
        ref float slopeX = ref MemoryMarshal.GetReference(slopesX);
        ref float offsetX = ref MemoryMarshal.GetReference(offsetsX);
        ref float slopeB = ref MemoryMarshal.GetReference(slopesB);
        ref float offsetB = ref MemoryMarshal.GetReference(offsetsB);
        ref float inputX = ref MemoryMarshal.GetReference(x);
        ref float inputY = ref MemoryMarshal.GetReference(y);
        ref float inputB = ref MemoryMarshal.GetReference(b);
        ref float forwardX = ref MemoryMarshal.GetReference(weightsX);
        ref float forwardB = ref MemoryMarshal.GetReference(weightsB);
        int i = 0;

        // Each lane holds one coefficient position. The luma term of X is m = y * (q * wX), the chroma term is s = x * (q * wX).
        // The residual line of the factor f is (m / 84) * f + (base * m - s). Store its slope and offset once.
        // Then the solvers do not recompute them in each Newton iteration. The stored values are the same floats that
        // a per-iteration computation gives. The transform size is a multiple of 64, so the scalar loop runs only without SIMD.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint vectors = (size - i).Vector512Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector512<float>.Count)
            {
                Vector512<float> scaleX = Vector512.Create(quantization) * Vector512.LoadUnsafe(ref forwardX, (nuint)i);
                Vector512<float> scaleB = Vector512.Create(quantization) * Vector512.LoadUnsafe(ref forwardB, (nuint)i);
                Vector512<float> luma = Vector512.LoadUnsafe(ref inputY, (nuint)i);
                Vector512<float> lumaX = luma * scaleX;
                Vector512<float> lumaB = luma * scaleB;
                (Vector512.Create(InverseColorFactor) * lumaX).StoreUnsafe(ref slopeX, (nuint)i);
                ((Vector512.Create(BaseCorrelationX) * lumaX) - (Vector512.LoadUnsafe(ref inputX, (nuint)i) * scaleX)).StoreUnsafe(ref offsetX, (nuint)i);
                (Vector512.Create(InverseColorFactor) * lumaB).StoreUnsafe(ref slopeB, (nuint)i);
                ((Vector512.Create(BaseCorrelationB) * lumaB) - (Vector512.LoadUnsafe(ref inputB, (nuint)i) * scaleB)).StoreUnsafe(ref offsetB, (nuint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint vectors = (size - i).Vector256Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector256<float>.Count)
            {
                Vector256<float> scaleX = Vector256.Create(quantization) * Vector256.LoadUnsafe(ref forwardX, (nuint)i);
                Vector256<float> scaleB = Vector256.Create(quantization) * Vector256.LoadUnsafe(ref forwardB, (nuint)i);
                Vector256<float> luma = Vector256.LoadUnsafe(ref inputY, (nuint)i);
                Vector256<float> lumaX = luma * scaleX;
                Vector256<float> lumaB = luma * scaleB;
                (Vector256.Create(InverseColorFactor) * lumaX).StoreUnsafe(ref slopeX, (nuint)i);
                ((Vector256.Create(BaseCorrelationX) * lumaX) - (Vector256.LoadUnsafe(ref inputX, (nuint)i) * scaleX)).StoreUnsafe(ref offsetX, (nuint)i);
                (Vector256.Create(InverseColorFactor) * lumaB).StoreUnsafe(ref slopeB, (nuint)i);
                ((Vector256.Create(BaseCorrelationB) * lumaB) - (Vector256.LoadUnsafe(ref inputB, (nuint)i) * scaleB)).StoreUnsafe(ref offsetB, (nuint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint vectors = (size - i).Vector128Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector128<float>.Count)
            {
                Vector128<float> scaleX = Vector128.Create(quantization) * Vector128.LoadUnsafe(ref forwardX, (nuint)i);
                Vector128<float> scaleB = Vector128.Create(quantization) * Vector128.LoadUnsafe(ref forwardB, (nuint)i);
                Vector128<float> luma = Vector128.LoadUnsafe(ref inputY, (nuint)i);
                Vector128<float> lumaX = luma * scaleX;
                Vector128<float> lumaB = luma * scaleB;
                (Vector128.Create(InverseColorFactor) * lumaX).StoreUnsafe(ref slopeX, (nuint)i);
                ((Vector128.Create(BaseCorrelationX) * lumaX) - (Vector128.LoadUnsafe(ref inputX, (nuint)i) * scaleX)).StoreUnsafe(ref offsetX, (nuint)i);
                (Vector128.Create(InverseColorFactor) * lumaB).StoreUnsafe(ref slopeB, (nuint)i);
                ((Vector128.Create(BaseCorrelationB) * lumaB) - (Vector128.LoadUnsafe(ref inputB, (nuint)i) * scaleB)).StoreUnsafe(ref offsetB, (nuint)i);
            }
        }

        for (; i < size; i++)
        {
            float scaleX = quantization * Unsafe.Add(ref forwardX, (nuint)i);
            float scaleB = quantization * Unsafe.Add(ref forwardB, (nuint)i);
            float luma = Unsafe.Add(ref inputY, (nuint)i);
            float lumaX = luma * scaleX;
            float lumaB = luma * scaleB;
            Unsafe.Add(ref slopeX, (nuint)i) = InverseColorFactor * lumaX;
            Unsafe.Add(ref offsetX, (nuint)i) = (BaseCorrelationX * lumaX) - (Unsafe.Add(ref inputX, (nuint)i) * scaleX);
            Unsafe.Add(ref slopeB, (nuint)i) = InverseColorFactor * lumaB;
            Unsafe.Add(ref offsetB, (nuint)i) = (BaseCorrelationB * lumaB) - (Unsafe.Add(ref inputB, (nuint)i) * scaleB);
        }

        // The lowest frequencies hold DC information, not AC. Zero lines add no residual and keep the planes a multiple of the vector width.
        // In the transform layout, the lowest-frequency rectangle has rows x columns positions at the start of the first rows.
        int stride = columns * 8;
        for (int row = 0; row < rows; row++)
        {
            int start = row * stride;
            slopesX.Slice(start, columns).Clear();
            offsetsX.Slice(start, columns).Clear();
            slopesB.Slice(start, columns).Clear();
            offsetsB.Slice(start, columns).Clear();
        }

        this.count += size;
    }

    /// <summary>
    /// Finds the integer factor that minimizes the residual cost of the tile lines.
    /// </summary>
    /// <param name="slopes">The line slopes, luma / 84.</param>
    /// <param name="offsets">The line offsets, base * luma - chroma.</param>
    /// <param name="fast">Whether to use the closed-form least-squares solver.</param>
    /// <returns>The factor, from -128 through 127.</returns>
    private static sbyte FindBestFactor(ReadOnlySpan<float> slopes, ReadOnlySpan<float> offsets, bool fast)
    {
        int count = slopes.Length;
        if (count == 0)
        {
            return 0;
        }

        float factor;
        if (fast)
        {
            // Least squares of sum (a * f + b)^2 + distance * f^2 * count / 2 has the solution
            // f = -sum(a * b) / (sum(a^2) + count * distance / 2).
            float products = TensorPrimitives.Dot(slopes, offsets);
            factor = -products / (TensorPrimitives.SumOfSquares(slopes) + (count * DistanceMultiplier * .5F));
        }
        else
        {
            // Newton iterations on f'(x) of f = 1/3 * sum((|a * x + b| + 1)^2 - 1) + distance * x^2 * count.
            // The second derivative comes from a central difference, because the exact one is very noisy.
            factor = 0F;
            for (int iteration = 0; iteration < NewtonIterations; iteration++)
            {
                float derivative = ComputeDerivative(slopes, offsets, factor, out float derivativePlus, out float derivativeMinus);
                float secondDerivative = (derivativePlus - derivativeMinus) / (2 * NewtonEpsilon);
                float step = derivative / (secondDerivative + NewtonStabilizer);
                factor -= Math.Min(NewtonStepLimit, Math.Max(-NewtonStepLimit, step));
                if (MathF.Abs(step) < 3E-3F)
                {
                    break;
                }
            }
        }

        // Move the solution toward zero. This reduces red-green oscillations of large transforms with small HF values.
        if (factor >= TowardsZero)
        {
            factor -= TowardsZero;
        }
        else if (factor <= -TowardsZero)
        {
            factor += TowardsZero;
        }
        else
        {
            factor = 0F;
        }

        return (sbyte)Math.Clamp(MathF.Round(factor, MidpointRounding.AwayFromZero), -128F, 127F);
    }

    /// <summary>
    /// Computes the cost derivative at a factor, and at the factor plus and minus <see cref="NewtonEpsilon"/>.
    /// </summary>
    /// <param name="slopes">The line slopes.</param>
    /// <param name="offsets">The line offsets.</param>
    /// <param name="factor">The current factor.</param>
    /// <param name="derivativePlus">The derivative at factor + epsilon.</param>
    /// <param name="derivativeMinus">The derivative at factor - epsilon.</param>
    /// <returns>The derivative at the factor.</returns>
    private static float ComputeDerivative(
        ReadOnlySpan<float> slopes,
        ReadOnlySpan<float> offsets,
        float factor,
        out float derivativePlus,
        out float derivativeMinus)
    {
        int count = slopes.Length;
        ref float slope = ref MemoryMarshal.GetReference(slopes);
        ref float offset = ref MemoryMarshal.GetReference(offsets);
        float plusFactor = factor + NewtonEpsilon;
        float minusFactor = factor - NewtonEpsilon;
        float sum = 0F;
        float sumPlus = 0F;
        float sumMinus = 0F;
        int i = 0;

        // Each lane evaluates one residual r = a * x + b at the three factors. Its derivative term is
        // 2/3 * a * (|r| + 1), negated when r is negative. A line whose residual at the current factor reaches the outlier
        // limit adds no term at any of the three factors. The terms at x + eps and x - eps use the same lines as the term at x,
        // so the central difference measures the curvature of those lines. Lane partial sums are added at the end of each
        // width; the scalar loop uses the same terms.
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<float> sums = Vector512<float>.Zero;
            Vector512<float> sumsPlus = Vector512<float>.Zero;
            Vector512<float> sumsMinus = Vector512<float>.Zero;
            nuint vectors = (count - i).Vector512Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector512<float>.Count)
            {
                Vector512<float> a = Vector512.LoadUnsafe(ref slope, (nuint)i);
                Vector512<float> b = Vector512.LoadUnsafe(ref offset, (nuint)i);
                Vector512<float> scaled = Vector512.Create(DerivativeMultiplier) * a;
                Vector512<float> residual = Vector512.MultiplyAddEstimate(a, Vector512.Create(factor), b);
                Vector512<float> outlier = Vector512.GreaterThanOrEqual(Vector512.Abs(residual), Vector512.Create(ResidualLimit));
                sums += Vector512.ConditionalSelect(outlier, Vector512<float>.Zero, DerivativeTerm(residual, scaled));
                sumsPlus += Vector512.ConditionalSelect(
                    outlier,
                    Vector512<float>.Zero,
                    DerivativeTerm(Vector512.MultiplyAddEstimate(a, Vector512.Create(plusFactor), b), scaled));
                sumsMinus += Vector512.ConditionalSelect(
                    outlier,
                    Vector512<float>.Zero,
                    DerivativeTerm(Vector512.MultiplyAddEstimate(a, Vector512.Create(minusFactor), b), scaled));
            }

            sum += Vector512.Sum(sums);
            sumPlus += Vector512.Sum(sumsPlus);
            sumMinus += Vector512.Sum(sumsMinus);
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<float> sums = Vector256<float>.Zero;
            Vector256<float> sumsPlus = Vector256<float>.Zero;
            Vector256<float> sumsMinus = Vector256<float>.Zero;
            nuint vectors = (count - i).Vector256Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector256<float>.Count)
            {
                Vector256<float> a = Vector256.LoadUnsafe(ref slope, (nuint)i);
                Vector256<float> b = Vector256.LoadUnsafe(ref offset, (nuint)i);
                Vector256<float> scaled = Vector256.Create(DerivativeMultiplier) * a;
                Vector256<float> residual = Vector256.MultiplyAddEstimate(a, Vector256.Create(factor), b);
                Vector256<float> outlier = Vector256.GreaterThanOrEqual(Vector256.Abs(residual), Vector256.Create(ResidualLimit));
                sums += Vector256.ConditionalSelect(outlier, Vector256<float>.Zero, DerivativeTerm(residual, scaled));
                sumsPlus += Vector256.ConditionalSelect(
                    outlier,
                    Vector256<float>.Zero,
                    DerivativeTerm(Vector256.MultiplyAddEstimate(a, Vector256.Create(plusFactor), b), scaled));
                sumsMinus += Vector256.ConditionalSelect(
                    outlier,
                    Vector256<float>.Zero,
                    DerivativeTerm(Vector256.MultiplyAddEstimate(a, Vector256.Create(minusFactor), b), scaled));
            }

            sum += Vector256.Sum(sums);
            sumPlus += Vector256.Sum(sumsPlus);
            sumMinus += Vector256.Sum(sumsMinus);
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<float> sums = Vector128<float>.Zero;
            Vector128<float> sumsPlus = Vector128<float>.Zero;
            Vector128<float> sumsMinus = Vector128<float>.Zero;
            nuint vectors = (count - i).Vector128Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector128<float>.Count)
            {
                Vector128<float> a = Vector128.LoadUnsafe(ref slope, (nuint)i);
                Vector128<float> b = Vector128.LoadUnsafe(ref offset, (nuint)i);
                Vector128<float> scaled = Vector128.Create(DerivativeMultiplier) * a;
                Vector128<float> residual = Vector128.MultiplyAddEstimate(a, Vector128.Create(factor), b);
                Vector128<float> outlier = Vector128.GreaterThanOrEqual(Vector128.Abs(residual), Vector128.Create(ResidualLimit));
                sums += Vector128.ConditionalSelect(outlier, Vector128<float>.Zero, DerivativeTerm(residual, scaled));
                sumsPlus += Vector128.ConditionalSelect(
                    outlier,
                    Vector128<float>.Zero,
                    DerivativeTerm(Vector128.MultiplyAddEstimate(a, Vector128.Create(plusFactor), b), scaled));
                sumsMinus += Vector128.ConditionalSelect(
                    outlier,
                    Vector128<float>.Zero,
                    DerivativeTerm(Vector128.MultiplyAddEstimate(a, Vector128.Create(minusFactor), b), scaled));
            }

            sum += Vector128.Sum(sums);
            sumPlus += Vector128.Sum(sumsPlus);
            sumMinus += Vector128.Sum(sumsMinus);
        }

        for (; i < count; i++)
        {
            float a = Unsafe.Add(ref slope, (nuint)i);
            float b = Unsafe.Add(ref offset, (nuint)i);
            float scaled = DerivativeMultiplier * a;
            float residual = float.MultiplyAddEstimate(a, factor, b);
            if (MathF.Abs(residual) >= ResidualLimit)
            {
                continue;
            }

            sum += DerivativeTerm(residual, scaled);
            sumPlus += DerivativeTerm(float.MultiplyAddEstimate(a, plusFactor, b), scaled);
            sumMinus += DerivativeTerm(float.MultiplyAddEstimate(a, minusFactor, b), scaled);
        }

        // The regularization term distance * x^2 * count has the derivative 2 * distance * count * x.
        float regularization = 2 * DistanceMultiplier * count;
        derivativePlus = (regularization * plusFactor) + sumPlus;
        derivativeMinus = (regularization * minusFactor) + sumMinus;
        return (regularization * factor) + sum;
    }

    /// <summary>
    /// Computes the derivative term of one residual.
    /// </summary>
    /// <param name="residual">The residual a * x + b.</param>
    /// <param name="scaledSlope">The slope times 2/3.</param>
    /// <returns>The signed term. The caller excludes outlier lines.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float DerivativeTerm(float residual, float scaledSlope)
    {
        float term = scaledSlope * (MathF.Abs(residual) + 1F);
        return residual < 0F ? -term : term;
    }

    /// <inheritdoc cref="DerivativeTerm(float, float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> DerivativeTerm(Vector128<float> residual, Vector128<float> scaledSlope)
    {
        Vector128<float> term = scaledSlope * (Vector128.Abs(residual) + Vector128<float>.One);
        return Vector128.ConditionalSelect(Vector128.LessThan(residual, Vector128<float>.Zero), -term, term);
    }

    /// <inheritdoc cref="DerivativeTerm(float, float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> DerivativeTerm(Vector256<float> residual, Vector256<float> scaledSlope)
    {
        Vector256<float> term = scaledSlope * (Vector256.Abs(residual) + Vector256<float>.One);
        return Vector256.ConditionalSelect(Vector256.LessThan(residual, Vector256<float>.Zero), -term, term);
    }

    /// <inheritdoc cref="DerivativeTerm(float, float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<float> DerivativeTerm(Vector512<float> residual, Vector512<float> scaledSlope)
    {
        Vector512<float> term = scaledSlope * (Vector512.Abs(residual) + Vector512<float>.One);
        return Vector512.ConditionalSelect(Vector512.LessThan(residual, Vector512<float>.Zero), -term, term);
    }
}
