// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Formats.Jxl.Components;
using SixLabors.ImageSharp.Formats.Jxl.Components.Decoder;
using SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;
using SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl;

/// <summary>
/// Writes the VarDCT AC coding of a frame: the block context map, the coefficient orders and the AC tokens of each pass, as libjxl
/// writes them.
/// </summary>
/// <remarks>
/// <para>
/// The syntax is the VarDCT AC coding of ISO/IEC 18181-1 (JPEG XL core coding system): the HfBlockContext field of LfGlobal, the HfPass
/// fields of HfGlobal, and the AC tokens of each PassGroup. The nonzero count of a varblock uses the count predicted from the blocks
/// above and to the left. Each coefficient uses the remaining nonzero count, its scan position and whether the coefficient before it is
/// zero. Both are scaled by the number of 8x8 blocks that the varblock covers.
/// </para>
/// <para>
/// The steps follow libjxl: the block context map from the quantization field and the transforms, the coefficient orders of each pass
/// from the zero counts of the pass, then the tokens of each pass of each group. All AC groups of one pass share one entropy code, and
/// each group is one stream of that code.
/// </para>
/// </remarks>
internal sealed partial class JxlEncoderCore
{
    /// <summary>
    /// The number of AC contexts of one block context: the nonzero-count contexts, then the coefficient-density contexts.
    /// </summary>
    private const int AcBlockContextSize = JxlConstants.NonzeroContextCount + JxlConstants.ZeroDensityContextCount;

    /// <summary>
    /// The width and the height of one AC group in 8x8 blocks.
    /// </summary>
    private const int AcGroupBlockDimension = GroupDimension / 8;

    /// <summary>
    /// The number of blocks of one AC group, the area of the nonzero-count prediction of one component.
    /// </summary>
    private const int AcGroupBlocks = AcGroupBlockDimension * AcGroupBlockDimension;

    /// <summary>
    /// The number of coefficients of one 8x8 block.
    /// </summary>
    private const int AcBlockArea = 64;

    /// <summary>
    /// The coded data of each pass. Entries from <see cref="acPassCount"/> on are null.
    /// </summary>
    private InlineArray4<AcPass?> acPasses;

    /// <summary>
    /// The number of passes of the frame: 1, or 3 for the progressive frame.
    /// </summary>
    private int acPassCount;

    /// <summary>
    /// Gets the frequency limits of the passes of the progressive frame, as libjxl splits the coefficients for a progressive frame with
    /// DC, very low frequency, low frequency and full AC stages. Pass p holds the coefficients inside the limit p + 1 that are not
    /// inside the limit p. The limit n is the rectangle of n * columns by n * rows coefficients at the start of the coefficient layout of
    /// a varblock that covers columns by rows 8x8 blocks, with columns at least rows. Limit 1 is the lowest-frequency rectangle, which
    /// the DC image codes.
    /// </summary>
    private static ReadOnlySpan<byte> ProgressivePassLimits => [1, 2, 3, 8];

    /// <summary>
    /// Gets the number of AC histogram sets of the frame. libjxl uses one set for each DC group in its streaming mode, and each AC group
    /// selects the set of its DC group. Otherwise every AC group selects the only set. The HfGlobal field stores this count less one.
    /// </summary>
    private int AcHistogramSetCount => this.streaming ? this.layout.DcGroupCount : 1;

    /// <summary>
    /// Finds the coefficient orders of the frame, and stores the AC tokens of every pass of every AC group.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Call this method once for each frame, after <see cref="JxlVarDctEncoder.Encode"/>. That method also finds the block context map.
    /// Then call <see cref="WriteBlockContextMap"/>, <see cref="WriteAcGlobal"/> and <see cref="WriteAcGroup"/> in the bitstream order.
    /// After the frame write ends or fails, call <see cref="DisposeAc"/>.
    /// </para>
    /// <para>
    /// Each pass computes its orders from the zero counts of its own coefficients. At effort 3 and lower, libjxl changes only the DCT8
    /// order. When only the DCT8 order can change at effort 7 and lower, libjxl counts about half of the transforms. The tokens of a
    /// group follow the libjxl token order. The varblocks are in raster order. Each varblock has its Y, X and B components in this
    /// order. Each component has its nonzero count, then its coefficients in the order of the pass, up to the last nonzero coefficient.
    /// </para>
    /// <para>
    /// In the streaming mode, libjxl codes the DC groups in raster order, each as its own image with its own AC histogram set. Each DC
    /// group computes the orders of the families that no earlier DC group used, from the zero counts of its own transforms. Its AC
    /// groups then use the contexts of its set. Otherwise the whole frame is one such area.
    /// </para>
    /// </remarks>
    /// <param name="varDct">The encoded frame with its strategies, quantization field and quantized coefficients.</param>
    /// <param name="passes">The number of passes: 1, or 3 for the progressive frame.</param>
    /// <param name="cancellationToken">The token checked between block rows.</param>
    private void PrepareAc(JxlVarDctEncoder varDct, int passes, CancellationToken cancellationToken)
    {
        int effort = this.effort;
        Size blocks = varDct.Blocks;
        Buffer2D<byte> strategies = varDct.Strategies;
        MemoryAllocator allocator = this.memoryAllocator;
        int areaCount = this.AcHistogramSetCount;
        int dcColumns = ((this.layout.GroupColumns - 1) / 8) + 1;
        Rectangle frame = new(Point.Empty, blocks);
        using IMemoryOwner<uint> familyOwner = allocator.Allocate<uint>(2 * areaCount);
        Span<uint> areaOrders = familyOwner.GetSpan();
        Span<uint> areaUsedOrders = areaOrders[..areaCount];
        Span<uint> areaCustomizableOrders = areaOrders.Slice(areaCount, areaCount);

        // Each scratch slot holds one transform of the largest used family. The tokens need 2 slots: the gathered coefficients of one
        // component and its pass part. Without block sampling, the zero counts need 3 slots for the gathered components. With block
        // sampling, one pass reads the blocks directly. More passes need the 3 gathered slots and 3 slots for each pass, which hold the
        // split transform at the read cursor. The scratch serves every area.
        uint usedOrders = 0;
        uint customizableOrders = 0;
        int slotCount = 2;
        for (int area = 0; area < areaCount; area++)
        {
            Rectangle rectangle = this.streaming ? GetDcGroupBlocks(area, dcColumns, this.layout.GroupDimension, blocks) : frame;
            uint used = JxlCoefficientOrderEncoder.ComputeUsedOrders(effort, strategies.GetRegion(rectangle), out uint customizable);
            areaUsedOrders[area] = used;
            areaCustomizableOrders[area] = customizable;
            usedOrders |= used;
            customizableOrders |= customizable;
            if (customizable == 0)
            {
                continue;
            }

            if (!JxlCoefficientOrderEncoder.UsesBlockSampling(effort, customizable))
            {
                slotCount = Math.Max(slotCount, 3);
            }
            else if (passes > 1)
            {
                slotCount = Math.Max(slotCount, (3 * passes) + 3);
            }
        }

        ReadOnlySpan<byte> representatives = JxlCoefficientOrder.OrderFamilyStrategies;
        int maximumSize = 0;
        for (uint families = usedOrders; families != 0; families &= families - 1)
        {
            int family = BitOperations.TrailingZeroCount(families);
            maximumSize = Math.Max(maximumSize, JxlCoefficientOrder.GetCoefficientOrderSize(representatives[family]));
        }

        int scratchSize = slotCount * maximumSize;
        using IMemoryOwner<int> scratchOwner = allocator.Allocate<int>(scratchSize);
        Span<int> scratch = scratchOwner.GetSpan()[..scratchSize];
        Span<int> full = scratch[..maximumSize];
        Span<int> split = scratch.Slice(maximumSize, maximumSize);

        // The order search sorts the keys of the largest used order against its natural order. The permutation tokens later need the
        // natural order, its inverse, the Lehmer code and the Fenwick tree of the largest sent order, so the natural-order scratch has
        // room for 4 orders and one more entry.
        int permutationLength = (4 * maximumSize) + 1;
        using IMemoryOwner<ulong> keyOwner = allocator.Allocate<ulong>(maximumSize);
        using IMemoryOwner<uint> permutationOwner = allocator.Allocate<uint>(permutationLength);
        Span<ulong> keys = keyOwner.GetSpan()[..maximumSize];
        Span<uint> permutation = permutationOwner.GetSpan()[..permutationLength];

        // One encoder serves every area. The zero counts have one count set for each pass: sampled counts read split values, so each
        // pass counts its own values. Without sampling, set 0 counts the whole coefficients for all passes. Each area clears the counts.
        JxlCoefficientOrderEncoder orderEncoder = new(customizableOrders);
        int countSetLength = orderEncoder.CountSetLength;
        using IMemoryOwner<long> zeroCountOwner = allocator.Allocate<long>(passes * countSetLength);
        Span<long> zeroCounts = zeroCountOwner.GetSpan()[..(passes * countSetLength)];

        // The order table of each pass, pass after pass. The tokens and the order tokens no longer need the tables after this method.
        int orderLength = passes * JxlCoefficientOrderEncoder.OrderTableLength;
        using IMemoryOwner<uint> orderOwner = allocator.Allocate<uint>(orderLength);
        Span<uint> orders = orderOwner.GetSpan()[..orderLength];

        // A group pass has at most 64 tokens for each block of each component: one count token and at most size - coveredBlocks
        // coefficient tokens for each varblock. The groups of a pass pack their tokens into rows in tokenize order. A row holds the
        // largest group. When the frame has more token places than one buffer of the allocator holds, a row is one such buffer. Thus
        // the pass rents rows for its actual tokens, and not for the largest token count of every group.
        long frameTokens = 3L * AcBlockArea * blocks.Width * blocks.Height;
        int groupTokens = (int)Math.Min(3 * AcBlockArea * AcGroupBlocks, frameTokens);
        int rowWidth = Math.Max(groupTokens, (int)Math.Min(frameTokens, allocator.GetBufferCapacityInBytes() / sizeof(uint)));
        this.acPassCount = passes;
        for (int pass = 0; pass < passes; pass++)
        {
            this.acPasses[pass] = new AcPass(allocator, this.layout.GroupCount, rowWidth);
        }

        // The nonzero counts of each pass and component of one group. Each pass predicts from its own counts, as the decoder does.
        using IMemoryOwner<byte> nonzeroOwner = allocator.Allocate<byte>(passes * 3 * AcGroupBlocks);
        Span<byte> nonzeros = nonzeroOwner.GetSpan()[..(passes * 3 * AcGroupBlocks)];
        int setContexts = varDct.BlockContextCount * AcBlockContextSize;

        // Each pass starts with no sent orders, as libjxl starts each frame. The sent families become the HfPass used-orders field.
        uint previousUsedOrders = 0;
        InlineArray4<uint> sentOrders = default;
        for (int area = 0; area < areaCount; area++)
        {
            Rectangle rectangle = this.streaming ? GetDcGroupBlocks(area, dcColumns, this.layout.GroupDimension, blocks) : frame;
            uint used = areaUsedOrders[area];
            uint customizable = areaCustomizableOrders[area];

            // libjxl counts the zeros of each pass only when an order can change.
            bool sampled = customizable != 0 && JxlCoefficientOrderEncoder.UsesBlockSampling(effort, customizable);
            if (customizable != 0)
            {
                zeroCounts.Clear();
                if (sampled)
                {
                    this.CountSampledOrderZeros(varDct, rectangle, blocks, orderEncoder, zeroCounts, countSetLength, maximumSize, scratch, cancellationToken);
                }
                else
                {
                    CountOrderZeros(varDct, rectangle, customizable, orderEncoder, zeroCounts[..countSetLength], maximumSize, scratch, cancellationToken);
                }
            }

            // A family keeps the orders of the first area that uses it. Sampled counts of pass p are in set p, and they are the counts of
            // the split values. Other counts are in set 0, and each pass of a progressive frame takes its frequency region of them.
            bool splitCounts = passes > 1 && !sampled;
            for (int pass = 0; pass < passes; pass++)
            {
                orderEncoder.ComputeOrders(
                    zeroCounts.Slice(sampled ? pass * countSetLength : 0, countSetLength),
                    used,
                    customizable,
                    splitCounts ? ProgressivePassLimits[pass] : 0,
                    splitCounts ? ProgressivePassLimits[pass + 1] : 8,
                    previousUsedOrders,
                    ref sentOrders[pass],
                    orders.Slice(pass * JxlCoefficientOrderEncoder.OrderTableLength, JxlCoefficientOrderEncoder.OrderTableLength),
                    keys,
                    permutation[..maximumSize],
                    cancellationToken);
            }

            previousUsedOrders |= used;

            // The AC groups of the area in raster order, with the contexts of the histogram set of the area.
            int firstColumn = rectangle.X / AcGroupBlockDimension;
            int firstRow = rectangle.Y / AcGroupBlockDimension;
            int groupColumns = ((rectangle.Right - 1) / AcGroupBlockDimension) + 1 - firstColumn;
            int groupCount = groupColumns * (((rectangle.Bottom - 1) / AcGroupBlockDimension) + 1 - firstRow);
            for (int k = 0; k < groupCount; k++)
            {
                int group = ((firstRow + (k / groupColumns)) * this.layout.GroupColumns) + firstColumn + (k % groupColumns);
                this.TokenizeAcGroup(varDct, group, blocks, orders, full, split, nonzeros, area * setContexts, cancellationToken);
            }
        }

        // The tokens and the order tokens no longer need the order tables, which this method disposes before the encoder builds the
        // entropy codes.
        for (int pass = 0; pass < passes; pass++)
        {
            AcPass acPass = this.acPasses[pass]!;
            acPass.CompleteRows();
            acPass.SentOrders = sentOrders[pass];
            acPass.TokenizeOrders(
                orders.Slice(pass * JxlCoefficientOrderEncoder.OrderTableLength, JxlCoefficientOrderEncoder.OrderTableLength),
                permutation,
                cancellationToken);
        }
    }

    /// <summary>
    /// Counts the zero coefficients of every transform for the coefficient orders of each pass, without block sampling.
    /// </summary>
    /// <remarks>
    /// Without sampling, the libjxl read cursor is always at the current transform. Thus each transform counts its own values. The
    /// counts are sums, so the visit order does not change them. libjxl counts the split coefficients of each pass of a progressive
    /// frame. A split value outside the pass is zero, so <see cref="JxlCoefficientOrderEncoder.ComputeOrders"/> gets the counts of each
    /// pass from the counts of the whole coefficients and the number of counted transforms. Thus each transform is counted once for
    /// all passes, and nothing is split.
    /// </remarks>
    /// <param name="varDct">The encoded frame.</param>
    /// <param name="area">The blocks whose transforms the counts include: the frame, or one DC group in the streaming mode.</param>
    /// <param name="customizableOrders">The order families that can change.</param>
    /// <param name="orderEncoder">The order encoder of the frame.</param>
    /// <param name="zeroCounts">The count set that receives the counts. It is cleared.</param>
    /// <param name="maximumSize">The coefficient count of the largest used transform.</param>
    /// <param name="scratch">Scratch for 3 transforms of <paramref name="maximumSize"/> coefficients.</param>
    /// <param name="cancellationToken">The token checked between block rows.</param>
    private static void CountOrderZeros(
        JxlVarDctEncoder varDct,
        Rectangle area,
        uint customizableOrders,
        JxlCoefficientOrderEncoder orderEncoder,
        Span<long> zeroCounts,
        int maximumSize,
        Span<int> scratch,
        CancellationToken cancellationToken)
    {
        Buffer2D<byte> strategies = varDct.Strategies;
        ReadOnlySpan<byte> families = JxlCoefficientOrder.StrategyOrderFamilies;
        ReadOnlySpan<byte> widths = JxlCoefficientOrder.StrategyWidths;
        ReadOnlySpan<byte> heights = JxlCoefficientOrder.StrategyHeights;
        Span<int> gatheredX = scratch[..maximumSize];
        Span<int> gatheredY = scratch.Slice(maximumSize, maximumSize);
        Span<int> gatheredB = scratch.Slice(2 * maximumSize, maximumSize);

        // The coefficient rows of the area are resolved once. No transform crosses the area, so the rows hold every counted block.
        ReadOnlySpan<int> rowsX = varDct.GetCoefficientRows(0, area.Y, area.Height);
        ReadOnlySpan<int> rowsY = varDct.GetCoefficientRows(1, area.Y, area.Height);
        ReadOnlySpan<int> rowsB = varDct.GetCoefficientRows(2, area.Y, area.Height);
        for (int y = area.Y; y < area.Bottom; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadOnlySpan<byte> strategyRow = strategies.DangerousGetRowSpan(y);
            for (int x = area.X; x < area.Right; x++)
            {
                byte packed = strategyRow[x];
                byte strategy = (byte)(packed >> 1);
                if ((packed & 1) == 0 || (customizableOrders & (1U << families[strategy])) == 0)
                {
                    continue;
                }

                // A transform of one block row is read in place, so it needs no copy.
                int width = widths[strategy];
                int height = heights[strategy];
                orderEncoder.AddBlock(
                    zeroCounts,
                    strategy,
                    GetTransformCoefficients(varDct, rowsX, area.Y, 0, x, y, width, height, gatheredX),
                    GetTransformCoefficients(varDct, rowsY, area.Y, 1, x, y, width, height, gatheredY),
                    GetTransformCoefficients(varDct, rowsB, area.Y, 2, x, y, width, height, gatheredB));
            }
        }
    }

    /// <summary>
    /// Counts the zero coefficients of the sampled transforms for the coefficient orders of each pass, as libjxl does.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This method visits the transforms of the AC groups of the area group by group, and in raster order in each group. The block
    /// sampling depends on this order. The sampler starts again for each area, as libjxl starts it for each DC group in its streaming
    /// mode. In libjxl, each pass has its own sampler. All these samplers start in the same state, so they select the same transforms.
    /// Thus the sampler of pass 0 decides for all passes.
    /// </para>
    /// <para>
    /// libjxl reads the counted values through a cursor in the coefficient stream of the group. The stream has the transforms in
    /// raster order, each in its coefficient layout. Only a sampled transform moves the cursor, by its own size. Thus a sampled
    /// transform counts the values at the cursor. These values are its own values only when the sampler selected every earlier
    /// transform of the group. Every transform size is a multiple of 64 values, so the cursor moves in whole 64-value chunks.
    /// </para>
    /// <para>
    /// Sampling runs only when the DCT8 family is the only family that can change. Thus a counted transform is one 64-value chunk, and
    /// a counted read never crosses a transform edge. Chunk k of a transform is the block at column k % width and row k / width of the
    /// transform. With one pass, this method reads that block directly.
    /// </para>
    /// </remarks>
    /// <param name="varDct">The encoded frame.</param>
    /// <param name="area">The blocks of whole AC groups whose transforms the counts include: the frame, or one DC group.</param>
    /// <param name="blocks">The block grid size of the frame.</param>
    /// <param name="orderEncoder">The order encoder of the frame.</param>
    /// <param name="zeroCounts">One count set for each pass, which receives the counts of that pass. It is cleared.</param>
    /// <param name="countSetLength">The number of counts of one count set.</param>
    /// <param name="maximumSize">The coefficient count of the largest used transform.</param>
    /// <param name="scratch">With more than one pass, scratch for (3 * passes) + 3 transforms of <paramref name="maximumSize"/> coefficients.</param>
    /// <param name="cancellationToken">The token checked between block rows.</param>
    private void CountSampledOrderZeros(
        JxlVarDctEncoder varDct,
        Rectangle area,
        Size blocks,
        JxlCoefficientOrderEncoder orderEncoder,
        Span<long> zeroCounts,
        int countSetLength,
        int maximumSize,
        Span<int> scratch,
        CancellationToken cancellationToken)
    {
        Buffer2D<byte> strategies = varDct.Strategies;
        ReadOnlySpan<byte> widths = JxlCoefficientOrder.StrategyWidths;
        ReadOnlySpan<byte> heights = JxlCoefficientOrder.StrategyHeights;
        int passes = this.acPassCount;
        JxlXorShift128Plus random = new(0);

        // With more than one pass, the gathered components come first. Slot (pass * 3) + component of the cursor part then holds that
        // pass and component of the split cursor transform.
        Span<int> gathered = scratch[..Math.Min(scratch.Length, 3 * maximumSize)];
        Span<int> cursorValues = scratch[gathered.Length..];
        int firstColumn = area.X / AcGroupBlockDimension;
        int firstRow = area.Y / AcGroupBlockDimension;
        int groupColumns = ((area.Right - 1) / AcGroupBlockDimension) + 1 - firstColumn;
        int groupCount = groupColumns * (((area.Bottom - 1) / AcGroupBlockDimension) + 1 - firstRow);
        for (int k = 0; k < groupCount; k++)
        {
            int group = ((firstRow + (k / groupColumns)) * this.layout.GroupColumns) + firstColumn + (k % groupColumns);

            // The cursor starts at the top-left block of the group. That block is always the first block of a transform, because no
            // transform crosses a group edge.
            // The cursor keeps the strategy row of its own block row, and NextFirstBlock refreshes it when the cursor changes rows.
            Rectangle rectangle = this.GetAcGroupBlocks(group, blocks);
            int cursorX = rectangle.X;
            int cursorY = rectangle.Y;
            ReadOnlySpan<byte> cursorRow = strategies.DangerousGetRowSpan(cursorY);
            byte cursorStrategy = (byte)(cursorRow[cursorX] >> 1);
            int cursorWidth = widths[cursorStrategy];
            int cursorChunks = cursorWidth * heights[cursorStrategy];
            int cursorChunk = 0;
            bool cursorLoaded = false;

            // The coefficient rows of the group are resolved once. No transform crosses a group edge.
            ReadOnlySpan<int> rowsX = varDct.GetCoefficientRows(0, rectangle.Y, rectangle.Height);
            ReadOnlySpan<int> rowsY = varDct.GetCoefficientRows(1, rectangle.Y, rectangle.Height);
            ReadOnlySpan<int> rowsB = varDct.GetCoefficientRows(2, rectangle.Y, rectangle.Height);
            for (int y = rectangle.Y; y < rectangle.Bottom; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReadOnlySpan<byte> strategyRow = strategies.DangerousGetRowSpan(y);
                for (int x = rectangle.X; x < rectangle.Right; x++)
                {
                    byte packed = strategyRow[x];
                    if ((packed & 1) == 0 || !JxlCoefficientOrderEncoder.SampleBlock(ref random))
                    {
                        continue;
                    }

                    if (cursorChunk == cursorChunks)
                    {
                        NextFirstBlock(strategies, rectangle, ref cursorX, ref cursorY, ref cursorRow);
                        cursorStrategy = (byte)(cursorRow[cursorX] >> 1);
                        cursorWidth = widths[cursorStrategy];
                        cursorChunks = cursorWidth * heights[cursorStrategy];
                        cursorChunk = 0;
                        cursorLoaded = false;
                    }

                    // Only DCT8 transforms count. A sampled transform of another family only moves the cursor.
                    byte strategy = (byte)(packed >> 1);
                    int chunkCount = widths[strategy] * heights[strategy];
                    if (chunkCount == 1)
                    {
                        if (passes == 1)
                        {
                            int blockX = cursorX + (cursorChunk % cursorWidth);
                            int blockY = cursorY + (cursorChunk / cursorWidth);
                            orderEncoder.AddBlock(
                                zeroCounts[..countSetLength],
                                strategy,
                                GetTransformCoefficients(varDct, rowsX, rectangle.Y, 0, blockX, blockY, 1, 1, []),
                                GetTransformCoefficients(varDct, rowsY, rectangle.Y, 1, blockX, blockY, 1, 1, []),
                                GetTransformCoefficients(varDct, rowsB, rectangle.Y, 2, blockX, blockY, 1, 1, []));
                        }
                        else
                        {
                            // The pass split depends on the size of the whole transform, so the split covers the whole cursor
                            // transform. The read is one chunk of it.
                            if (!cursorLoaded)
                            {
                                LoadOrderTransform(
                                    varDct, rowsX, rowsY, rowsB, rectangle.Y, cursorX, cursorY, cursorStrategy, passes, maximumSize, cursorValues, gathered);

                                cursorLoaded = true;
                            }

                            int start = cursorChunk * AcBlockArea;
                            for (int pass = 0; pass < passes; pass++)
                            {
                                int offset = (3 * pass * maximumSize) + start;
                                orderEncoder.AddBlock(
                                    zeroCounts.Slice(pass * countSetLength, countSetLength),
                                    strategy,
                                    cursorValues.Slice(offset, AcBlockArea),
                                    cursorValues.Slice(offset + maximumSize, AcBlockArea),
                                    cursorValues.Slice(offset + (2 * maximumSize), AcBlockArea));
                            }
                        }
                    }

                    // The cursor moves by the size of the sampled transform, across as many transforms as that size covers.
                    int remaining = chunkCount;
                    while (true)
                    {
                        int take = Math.Min(remaining, cursorChunks - cursorChunk);
                        cursorChunk += take;
                        remaining -= take;
                        if (remaining == 0)
                        {
                            break;
                        }

                        NextFirstBlock(strategies, rectangle, ref cursorX, ref cursorY, ref cursorRow);
                        cursorStrategy = (byte)(cursorRow[cursorX] >> 1);
                        cursorWidth = widths[cursorStrategy];
                        cursorChunks = cursorWidth * heights[cursorStrategy];
                        cursorChunk = 0;
                        cursorLoaded = false;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Moves a raster position to the first block of the next transform in a group.
    /// </summary>
    /// <remarks>The caller moves only to a transform that exists, so the scan always ends inside the group.</remarks>
    /// <param name="strategies">The strategy map. Bit zero marks the first block of a transform.</param>
    /// <param name="rectangle">The blocks of the group.</param>
    /// <param name="x">The column of the current first block. Receives the column of the next one.</param>
    /// <param name="y">The row of the current first block. Receives the row of the next one.</param>
    /// <param name="row">The strategy row of <paramref name="y"/>. Receives the strategy row of the next first block.</param>
    private static void NextFirstBlock(Buffer2D<byte> strategies, Rectangle rectangle, ref int x, ref int y, ref ReadOnlySpan<byte> row)
    {
        do
        {
            x++;
            if (x == rectangle.Right)
            {
                x = rectangle.X;
                y++;
                row = strategies.DangerousGetRowSpan(y);
            }
        }
        while ((row[x] & 1) == 0);
    }

    /// <summary>
    /// Stores the split coefficients of every pass and component of one transform in the coefficient layout of the transform.
    /// </summary>
    /// <remarks>libjxl counts the zeros of the split coefficients of each pass, so this method serves frames with more than one pass.</remarks>
    /// <param name="varDct">The encoded frame.</param>
    /// <param name="rowsX">The coefficient rows of X from <paramref name="firstRow"/>, as <see cref="GetTransformCoefficients"/> reads them.</param>
    /// <param name="rowsY">The coefficient rows of Y from <paramref name="firstRow"/>, as <see cref="GetTransformCoefficients"/> reads them.</param>
    /// <param name="rowsB">The coefficient rows of B from <paramref name="firstRow"/>, as <see cref="GetTransformCoefficients"/> reads them.</param>
    /// <param name="firstRow">The first block row of the coefficient rows.</param>
    /// <param name="x">The column of the first block of the transform in the frame.</param>
    /// <param name="y">The row of the first block of the transform in the frame.</param>
    /// <param name="strategy">The raw strategy of the transform.</param>
    /// <param name="passes">The number of passes, more than one.</param>
    /// <param name="maximumSize">The slot length: the coefficient count of the largest used transform.</param>
    /// <param name="destination">Receives pass p of component c in slot (p * 3) + c.</param>
    /// <param name="gathered">Space for the 3 gathered components before the pass split.</param>
    private static void LoadOrderTransform(
        JxlVarDctEncoder varDct,
        ReadOnlySpan<int> rowsX,
        ReadOnlySpan<int> rowsY,
        ReadOnlySpan<int> rowsB,
        int firstRow,
        int x,
        int y,
        byte strategy,
        int passes,
        int maximumSize,
        Span<int> destination,
        Span<int> gathered)
    {
        int width = JxlCoefficientOrder.StrategyWidths[strategy];
        int height = JxlCoefficientOrder.StrategyHeights[strategy];
        for (int component = 0; component < 3; component++)
        {
            Span<int> gatheredComponent = gathered.Slice(component * maximumSize, maximumSize);
            ReadOnlySpan<int> rows = component == 0 ? rowsX : component == 1 ? rowsY : rowsB;
            ReadOnlySpan<int> coefficients = GetTransformCoefficients(varDct, rows, firstRow, component, x, y, width, height, gatheredComponent);
            for (int pass = 0; pass < passes; pass++)
            {
                SplitPassCoefficients(coefficients, width, height, pass, destination.Slice(((3 * pass) + component) * maximumSize, maximumSize));
            }
        }
    }

    /// <summary>
    /// Stores the AC tokens of every pass of one AC group, with the contexts that the decoder uses.
    /// </summary>
    /// <remarks>
    /// Each component of a varblock is gathered once and split once for each pass of a progressive frame. Each pass writes the tokens to
    /// the free part of its current rows, which holds the largest token count of the group. The rows are resolved once for the group. A
    /// frame has 1 or 3 passes, so the rows of each pass stay in their own locals.
    /// </remarks>
    /// <param name="varDct">The encoded frame.</param>
    /// <param name="group">The AC group index.</param>
    /// <param name="blocks">The block grid size of the frame.</param>
    /// <param name="orders">The order table of each pass, pass after pass, with <see cref="JxlCoefficientOrderEncoder.OrderTableLength"/> entries each.</param>
    /// <param name="full">Scratch for the gathered coefficients of the largest used transform.</param>
    /// <param name="split">Scratch for the pass part of the largest used transform.</param>
    /// <param name="nonzeros">The nonzero-count grids of each pass and component, <see cref="AcGroupBlocks"/> bytes each.</param>
    /// <param name="contextOffset">The first context of the histogram set of the group.</param>
    /// <param name="cancellationToken">The token checked between block rows.</param>
    private void TokenizeAcGroup(
        JxlVarDctEncoder varDct,
        int group,
        Size blocks,
        ReadOnlySpan<uint> orders,
        Span<int> full,
        Span<int> split,
        Span<byte> nonzeros,
        int contextOffset,
        CancellationToken cancellationToken)
    {
        Rectangle rectangle = this.GetAcGroupBlocks(group, blocks);
        int passes = this.acPassCount;
        InlineArray4<int> tokenCounts = default;

        // Each pass writes the tokens of the group to the free part of its rows. A group with n blocks has at most 3 * 64 * n tokens in
        // each pass.
        int capacity = 3 * AcBlockArea * rectangle.Width * rectangle.Height;
        this.acPasses[0]!.BeginGroup(capacity, out Span<uint> firstValues, out Span<uint> firstContexts);
        Span<uint> secondValues = [];
        Span<uint> secondContexts = [];
        Span<uint> thirdValues = [];
        Span<uint> thirdContexts = [];
        if (passes > 1)
        {
            this.acPasses[1]!.BeginGroup(capacity, out secondValues, out secondContexts);
        }

        if (passes > 2)
        {
            this.acPasses[2]!.BeginGroup(capacity, out thirdValues, out thirdContexts);
        }

        Buffer2D<byte> strategies = varDct.Strategies;
        Buffer2D<int> quantizationField = varDct.RawQuantField;
        ReadOnlySpan<byte> families = JxlCoefficientOrder.StrategyOrderFamilies;
        ReadOnlySpan<byte> widths = JxlCoefficientOrder.StrategyWidths;
        ReadOnlySpan<byte> heights = JxlCoefficientOrder.StrategyHeights;
        ReadOnlySpan<byte> contextMap = varDct.BlockContextMap;
        ReadOnlySpan<uint> thresholds = varDct.QuantizationThresholds;
        int segments = thresholds.Length + 1;
        int blockContextCount = varDct.BlockContextCount;

        // The coefficient rows of the group are resolved once. No transform crosses a group edge.
        ReadOnlySpan<int> rowsX = varDct.GetCoefficientRows(0, rectangle.Y, rectangle.Height);
        ReadOnlySpan<int> rowsY = varDct.GetCoefficientRows(1, rectangle.Y, rectangle.Height);
        ReadOnlySpan<int> rowsB = varDct.GetCoefficientRows(2, rectangle.Y, rectangle.Height);
        for (int y = rectangle.Y; y < rectangle.Bottom; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadOnlySpan<byte> strategyRow = strategies.DangerousGetRowSpan(y);
            ReadOnlySpan<int> quantizationRow = quantizationField.DangerousGetRowSpan(y);
            for (int x = rectangle.X; x < rectangle.Right; x++)
            {
                byte packed = strategyRow[x];
                if ((packed & 1) == 0)
                {
                    continue;
                }

                byte strategy = (byte)(packed >> 1);
                int family = families[strategy];
                int width = widths[strategy];
                int height = heights[strategy];
                int size = AcBlockArea * width * height;

                // HfBlockContext: the quantization segment is the number of thresholds less than the raw quantization value of the varblock.
                // The frame has no DC thresholds, so the DC segment is always 0.
                int segment = 0;
                foreach (uint threshold in thresholds)
                {
                    segment += (uint)quantizationRow[x] > threshold ? 1 : 0;
                }

                // The tokens visit Y, X, B. The map component is the visit index, because the map also orders the components Y, X, B.
                for (int encodedComponent = 0; encodedComponent < 3; encodedComponent++)
                {
                    int component = encodedComponent < 2 ? encodedComponent ^ 1 : encodedComponent;
                    int blockContext = contextMap[(((encodedComponent * JxlCoefficientOrder.OrderCount) + family) * segments) + segment];
                    int orderOffset = JxlCoefficientOrderEncoder.GetOrderOffset(family, component);
                    ReadOnlySpan<int> rows = component == 0 ? rowsX : component == 1 ? rowsY : rowsB;
                    ReadOnlySpan<int> coefficients = GetTransformCoefficients(varDct, rows, rectangle.Y, component, x, y, width, height, full);
                    for (int pass = 0; pass < passes; pass++)
                    {
                        ReadOnlySpan<int> passCoefficients = passes == 1 ? coefficients : SplitPassCoefficients(coefficients, width, height, pass, split);
                        tokenCounts[pass] = TokenizeTransform(
                            passCoefficients,
                            orders.Slice((pass * JxlCoefficientOrderEncoder.OrderTableLength) + orderOffset, size),
                            nonzeros.Slice(((pass * 3) + component) * AcGroupBlocks, AcGroupBlocks),
                            x - rectangle.X,
                            y - rectangle.Y,
                            width,
                            height,
                            blockContext,
                            blockContextCount,
                            contextOffset,
                            pass == 0 ? firstValues : pass == 1 ? secondValues : thirdValues,
                            pass == 0 ? firstContexts : pass == 1 ? secondContexts : thirdContexts,
                            tokenCounts[pass]);
                    }
                }
            }
        }

        // The group gets the next stream of each pass. The entropy code reads the streams in this order, which is the order of the
        // histogram sets in the streaming mode.
        for (int pass = 0; pass < passes; pass++)
        {
            this.acPasses[pass]!.EndGroup(group, tokenCounts[pass]);
        }
    }

    /// <summary>
    /// Stores the tokens of one component of one varblock of one pass: the nonzero count, then the coefficients in scan order up to the
    /// last nonzero coefficient, as libjxl and the decoder AC coefficient reader do.
    /// </summary>
    /// <param name="coefficients">The coefficients of the pass in the coefficient layout of the varblock. The lowest-frequency positions are zero.</param>
    /// <param name="order">The scan order of the pass for the order family and component of the varblock.</param>
    /// <param name="nonzeros">The nonzero-count grid of the pass and component in the group, with rows of <see cref="AcGroupBlockDimension"/> blocks.</param>
    /// <param name="blockX">The column of the first block of the varblock in the group.</param>
    /// <param name="blockY">The row of the first block of the varblock in the group.</param>
    /// <param name="width">The number of 8x8 block columns that the varblock covers.</param>
    /// <param name="height">The number of 8x8 block rows that the varblock covers.</param>
    /// <param name="blockContext">The block context of the varblock and component.</param>
    /// <param name="blockContextCount">The number of block contexts of the block context map.</param>
    /// <param name="contextOffset">The first context of the histogram set of the varblock.</param>
    /// <param name="values">Receives the token values.</param>
    /// <param name="contexts">Receives the token contexts.</param>
    /// <param name="tokenCount">The number of tokens stored before this call.</param>
    /// <returns>The number of tokens stored after this call.</returns>
    private static int TokenizeTransform(
        ReadOnlySpan<int> coefficients,
        ReadOnlySpan<uint> order,
        Span<byte> nonzeros,
        int blockX,
        int blockY,
        int width,
        int height,
        int blockContext,
        int blockContextCount,
        int contextOffset,
        Span<uint> values,
        Span<uint> contexts,
        int tokenCount)
    {
        int size = coefficients.Length;
        int coveredBlocks = width * height;
        int blockShift = BitOperations.Log2((uint)coveredBlocks);

        // The lowest-frequency positions are zero, so the vectorized zero count gives the nonzero count without them, as libjxl counts it.
        int count = size - coefficients.Count(0);

        // The count prediction: 32 for the first block of the group, the block above in the first column, the block to the left in the
        // first row, else the rounded mean of both. The varblocks before this one in raster order wrote those grid cells.
        const int stride = AcGroupBlockDimension;
        int position = (blockY * stride) + blockX;
        int predicted = blockX == 0
            ? blockY == 0 ? 32 : nonzeros[position - stride]
            : blockY == 0
                ? nonzeros[position - 1]
                : (nonzeros[position - stride] + nonzeros[position - 1] + 1) / 2;

        // Every block that the varblock covers stores the count per block, rounded up, as the decoder stores it.
        byte normalizedCount = (byte)((count + coveredBlocks - 1) >> blockShift);
        for (int row = 0; row < height; row++)
        {
            nonzeros.Slice(position + (row * stride), width).Fill(normalizedCount);
        }

        values[tokenCount] = (uint)count;
        contexts[tokenCount++] = (uint)(contextOffset + (JxlAcContexts.GetPredictionBucket(predicted) * blockContextCount) + blockContext);
        if (count == 0)
        {
            return tokenCount;
        }

        // The coefficient contexts: the remaining count and the scan position, both scaled to one 8x8 block, and the zero-before bit.
        // The first coefficient uses the zero-before bit when the varblock has few nonzero coefficients. The scan skips the
        // lowest-frequency positions and ends where the remaining count becomes zero. The vector loops read one vector of scan positions
        // at a time and gather the coefficients through the order. The scalar loop codes the positions after the last full vector.
        int densityOffset = contextOffset + (blockContextCount * JxlConstants.NonzeroContextCount)
            + (blockContext * JxlConstants.ZeroDensityContextCount);
        int remaining = count;
        int previous = remaining > size / 16 ? 0 : 1;
        int k = coveredBlocks;
        if (Vector256.IsHardwareAccelerated)
        {
            for (; remaining != 0 && k <= size - Vector256<int>.Count; k += Vector256<int>.Count)
            {
                tokenCount = TokenizeCoefficients(
                    Vector256.Create(k) + Vector256<int>.Indices,
                    coefficients,
                    order,
                    coveredBlocks,
                    blockShift,
                    densityOffset,
                    values,
                    contexts,
                    tokenCount,
                    ref remaining,
                    ref previous);
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            for (; remaining != 0 && k <= size - Vector128<int>.Count; k += Vector128<int>.Count)
            {
                tokenCount = TokenizeCoefficients(
                    Vector128.Create(k) + Vector128<int>.Indices,
                    coefficients,
                    order,
                    coveredBlocks,
                    blockShift,
                    densityOffset,
                    values,
                    contexts,
                    tokenCount,
                    ref remaining,
                    ref previous);
            }
        }

        ReadOnlySpan<int> frequencyContexts = JxlAcContexts.CoefficientFrequencyContexts;
        ReadOnlySpan<int> nonzeroContexts = JxlAcContexts.CoefficientNonzeroContexts;
        for (; remaining != 0; k++)
        {
            int value = coefficients[(int)order[k]];
            int countContext = nonzeroContexts[(remaining + coveredBlocks - 1) >> blockShift];
            values[tokenCount] = JxlSignedPacking.PackSigned(value);
            contexts[tokenCount++] = (uint)(densityOffset + countContext + frequencyContexts[k >> blockShift] + previous);
            previous = value != 0 ? 1 : 0;
            remaining -= previous;
        }

        return tokenCount;
    }

    /// <summary>
    /// Stores the coefficient tokens of eight scan positions of one transform, or of the positions up to the last nonzero coefficient.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Lane i codes scan position k + i. It gathers coefficient order[k + i]. Its remaining count is the remaining count before the
    /// vector less the nonzero lanes before lane i, and its zero-before bit is the nonzero flag of lane i - 1, or of the last position
    /// before the vector for lane 0. These are the values that the scalar loop has at the same position, so each lane gives the scalar
    /// token. The nonzero lanes before each lane come from an inclusive prefix sum of the 0/1 nonzero flags: three steps add the flags
    /// of the lanes 1, 2 and 4 positions to the left. The flags of lane i - 1 are the flags moved one lane to the right.
    /// </para>
    /// <para>
    /// The method stores all lanes. When the remaining count reaches zero inside the vector, only the lanes up to the lane of the last
    /// nonzero coefficient count as tokens, and the next transform overwrites the other lanes. Scan position k + 7 is inside the
    /// transform, and a transform has at most size - coveredBlocks + 1 tokens, so the stores stay inside the space of the transform.
    /// </para>
    /// </remarks>
    /// <param name="positions">The scan positions k to k + 7. Each position is inside the transform.</param>
    /// <param name="coefficients">The coefficients of the transform in the coefficient layout of the varblock.</param>
    /// <param name="order">The scan order of the transform.</param>
    /// <param name="coveredBlocks">The number of 8x8 blocks that the varblock covers.</param>
    /// <param name="blockShift">The base-2 logarithm of <paramref name="coveredBlocks"/>.</param>
    /// <param name="densityOffset">The first coefficient-density context of the block context.</param>
    /// <param name="values">Receives the token values.</param>
    /// <param name="contexts">Receives the token contexts.</param>
    /// <param name="tokenCount">The number of tokens stored before this call.</param>
    /// <param name="remaining">The number of nonzero coefficients that are not coded yet. It is not zero on input.</param>
    /// <param name="previous">The zero-before bit of the first position: 1 when the coefficient before it is nonzero.</param>
    /// <returns>The number of tokens stored after this call.</returns>
    private static int TokenizeCoefficients(
        Vector256<int> positions,
        ReadOnlySpan<int> coefficients,
        ReadOnlySpan<uint> order,
        int coveredBlocks,
        int blockShift,
        int densityOffset,
        Span<uint> values,
        Span<uint> contexts,
        int tokenCount,
        ref int remaining,
        ref int previous)
    {
        int k = positions.ToScalar();
        Vector256<int> coefficient = Vector256_.Gather(ref MemoryMarshal.GetReference(coefficients), Vector256.Create(order.Slice(k, 8)).AsInt32());

        // One for each nonzero lane, then the inclusive prefix sum. An out-of-range shuffle index gives zero, so each step shifts the
        // lanes to the right and fills the first lanes with zeros.
        Vector256<int> nonzero = ~Vector256.Equals(coefficient, Vector256<int>.Zero) & Vector256<int>.One;
        Vector256<int> before = Vector256.Shuffle(nonzero, Vector256.Create(-1, 0, 1, 2, 3, 4, 5, 6));
        Vector256<int> sum = nonzero + before;
        sum += Vector256.Shuffle(sum, Vector256.Create(-1, -1, 0, 1, 2, 3, 4, 5));
        sum += Vector256.Shuffle(sum, Vector256.Create(-1, -1, -1, -1, 0, 1, 2, 3));

        // The remaining count of each lane includes its own coefficient, as in the scalar loop. Lane 0 takes the zero-before bit of
        // the position before the vector. The lanes after the last nonzero coefficient are not tokens, and their count can be below
        // zero. The maximum keeps their gather index inside the table.
        Vector256<int> laneRemaining = Vector256.Max(Vector256.Create(remaining) - (sum - nonzero), Vector256<int>.Zero);
        Vector256<int> zeroBefore = before + Vector256.CreateScalar(previous);
        Vector256<int> countIndex = Vector256.ShiftRightLogical(laneRemaining + Vector256.Create(coveredBlocks - 1), blockShift);
        Vector256<int> countContext = Vector256_.Gather(ref MemoryMarshal.GetReference(JxlAcContexts.CoefficientNonzeroContexts), countIndex);

        // A transform of one block has one frequency bucket for each position, so its buckets are one contiguous load.
        ReadOnlySpan<int> frequencyContexts = JxlAcContexts.CoefficientFrequencyContexts;
        Vector256<int> frequencyContext = blockShift == 0
            ? Vector256.Create(frequencyContexts.Slice(k, 8))
            : Vector256_.Gather(ref MemoryMarshal.GetReference(frequencyContexts), Vector256.ShiftRightLogical(positions, blockShift));

        JxlSignedPacking.PackSigned(coefficient).CopyTo(values[tokenCount..]);
        (Vector256.Create(densityOffset) + countContext + frequencyContext + zeroBefore).AsUInt32().CopyTo(contexts[tokenCount..]);

        // The vector ends the scan when it holds the last nonzero coefficients. Then the tokens end at the lane of the remaining-th
        // nonzero lane.
        uint nonzeroBits = Vector256.ExtractMostSignificantBits(-nonzero);
        int nonzeroCount = BitOperations.PopCount(nonzeroBits);
        if (nonzeroCount < remaining)
        {
            remaining -= nonzeroCount;
            previous = (int)(nonzeroBits >> 7);
            return tokenCount + 8;
        }

        for (int i = 1; i < remaining; i++)
        {
            nonzeroBits &= nonzeroBits - 1;
        }

        remaining = 0;
        return tokenCount + BitOperations.TrailingZeroCount(nonzeroBits) + 1;
    }

    /// <summary>
    /// Stores the coefficient tokens of four scan positions of one transform, or of the positions up to the last nonzero coefficient.
    /// </summary>
    /// <remarks>
    /// This method is the four-lane form of the eight-lane method. Two steps of the prefix sum add the flags of the lanes 1 and 2
    /// positions to the left. The remarks of the eight-lane method give the lane layout, the scalar equivalence and the store bounds.
    /// </remarks>
    /// <param name="positions">The scan positions k to k + 3. Each position is inside the transform.</param>
    /// <param name="coefficients">The coefficients of the transform in the coefficient layout of the varblock.</param>
    /// <param name="order">The scan order of the transform.</param>
    /// <param name="coveredBlocks">The number of 8x8 blocks that the varblock covers.</param>
    /// <param name="blockShift">The base-2 logarithm of <paramref name="coveredBlocks"/>.</param>
    /// <param name="densityOffset">The first coefficient-density context of the block context.</param>
    /// <param name="values">Receives the token values.</param>
    /// <param name="contexts">Receives the token contexts.</param>
    /// <param name="tokenCount">The number of tokens stored before this call.</param>
    /// <param name="remaining">The number of nonzero coefficients that are not coded yet. It is not zero on input.</param>
    /// <param name="previous">The zero-before bit of the first position: 1 when the coefficient before it is nonzero.</param>
    /// <returns>The number of tokens stored after this call.</returns>
    private static int TokenizeCoefficients(
        Vector128<int> positions,
        ReadOnlySpan<int> coefficients,
        ReadOnlySpan<uint> order,
        int coveredBlocks,
        int blockShift,
        int densityOffset,
        Span<uint> values,
        Span<uint> contexts,
        int tokenCount,
        ref int remaining,
        ref int previous)
    {
        int k = positions.ToScalar();
        Vector128<int> coefficient = Vector128_.Gather(ref MemoryMarshal.GetReference(coefficients), Vector128.Create(order.Slice(k, 4)).AsInt32());

        Vector128<int> nonzero = ~Vector128.Equals(coefficient, Vector128<int>.Zero) & Vector128<int>.One;
        Vector128<int> before = Vector128.Shuffle(nonzero, Vector128.Create(-1, 0, 1, 2));
        Vector128<int> sum = nonzero + before;
        sum += Vector128.Shuffle(sum, Vector128.Create(-1, -1, 0, 1));

        Vector128<int> laneRemaining = Vector128.Max(Vector128.Create(remaining) - (sum - nonzero), Vector128<int>.Zero);
        Vector128<int> zeroBefore = before + Vector128.CreateScalar(previous);
        Vector128<int> countIndex = Vector128.ShiftRightLogical(laneRemaining + Vector128.Create(coveredBlocks - 1), blockShift);
        Vector128<int> countContext = Vector128_.Gather(ref MemoryMarshal.GetReference(JxlAcContexts.CoefficientNonzeroContexts), countIndex);

        ReadOnlySpan<int> frequencyContexts = JxlAcContexts.CoefficientFrequencyContexts;
        Vector128<int> frequencyContext = blockShift == 0
            ? Vector128.Create(frequencyContexts.Slice(k, 4))
            : Vector128_.Gather(ref MemoryMarshal.GetReference(frequencyContexts), Vector128.ShiftRightLogical(positions, blockShift));

        JxlSignedPacking.PackSigned(coefficient).CopyTo(values[tokenCount..]);
        (Vector128.Create(densityOffset) + countContext + frequencyContext + zeroBefore).AsUInt32().CopyTo(contexts[tokenCount..]);

        uint nonzeroBits = Vector128.ExtractMostSignificantBits(-nonzero);
        int nonzeroCount = BitOperations.PopCount(nonzeroBits);
        if (nonzeroCount < remaining)
        {
            remaining -= nonzeroCount;
            previous = (int)(nonzeroBits >> 3);
            return tokenCount + 4;
        }

        for (int i = 1; i < remaining; i++)
        {
            nonzeroBits &= nonzeroBits - 1;
        }

        remaining = 0;
        return tokenCount + BitOperations.TrailingZeroCount(nonzeroBits) + 1;
    }

    /// <summary>
    /// Gets the coefficients of one component of one varblock in the coefficient layout of the varblock.
    /// </summary>
    /// <param name="varDct">The encoded frame.</param>
    /// <param name="rows">
    /// The <see cref="JxlVarDctEncoder.GetCoefficientRows"/> of the component from block row <paramref name="firstRow"/> to the last row
    /// of the varblock, or empty when the blocks do not share one segment.
    /// </param>
    /// <param name="firstRow">The first block row of <paramref name="rows"/>.</param>
    /// <param name="component">The component in X, Y, B order.</param>
    /// <param name="x">The column of the first block of the varblock in the frame.</param>
    /// <param name="y">The row of the first block of the varblock in the frame.</param>
    /// <param name="width">The number of 8x8 block columns that the varblock covers.</param>
    /// <param name="height">The number of 8x8 block rows that the varblock covers.</param>
    /// <param name="destination">Space for the coefficients of a varblock that covers more than one block row.</param>
    /// <returns>The 64 * width * height coefficients.</returns>
    private static ReadOnlySpan<int> GetTransformCoefficients(
        JxlVarDctEncoder varDct,
        ReadOnlySpan<int> rows,
        int firstRow,
        int component,
        int x,
        int y,
        int width,
        int height,
        Span<int> destination)
    {
        // Chunk k of the layout, values 64k to 64k + 63, is in the block at column k % width and row k / width of the varblock. The
        // blocks of one block row are adjacent in the rows, so each varblock row is one run of 64 * width values. A varblock of one
        // block row is then its own layout, and needs no copy.
        int rowLength = width * AcBlockArea;
        if (!rows.IsEmpty)
        {
            int stride = varDct.Blocks.Width * AcBlockArea;
            int start = ((y - firstRow) * stride) + (x * AcBlockArea);
            if (height == 1)
            {
                return rows.Slice(start, rowLength);
            }

            for (int row = 0; row < height; row++)
            {
                rows.Slice(start + (row * stride), rowLength).CopyTo(destination.Slice(row * rowLength, rowLength));
            }

            return destination[..(height * rowLength)];
        }

        // The blocks are in more than one segment, so each block is read on its own. A DCT8 block needs no copy.
        if (width == 1 && height == 1)
        {
            return varDct.GetCoefficientBlock(component, x, y);
        }

        int chunk = 0;
        for (int row = 0; row < height; row++)
        {
            for (int column = 0; column < width; column++, chunk++)
            {
                varDct.GetCoefficientBlock(component, x + column, y + row).CopyTo(destination.Slice(chunk * AcBlockArea, AcBlockArea));
            }
        }

        return destination[..(chunk * AcBlockArea)];
    }

    /// <summary>
    /// Gets the part of the coefficients of one varblock that one pass of the progressive frame holds, as libjxl splits them with shift 0.
    /// </summary>
    /// <remarks>
    /// The layout has 8 * rows rows of 8 * columns coefficients, where columns is the longer and rows the shorter side of the varblock in
    /// blocks. Pass p holds the positions inside the rectangle of limit p + 1 that are not inside the rectangle of limit p. Each position
    /// therefore belongs to exactly one pass, and the frequency regions scale with the varblock size. Each output value is written once:
    /// the row parts outside the pass are cleared, and the row part inside the pass is copied.
    /// </remarks>
    /// <param name="coefficients">The coefficients of the varblock.</param>
    /// <param name="width">The number of 8x8 block columns that the varblock covers.</param>
    /// <param name="height">The number of 8x8 block rows that the varblock covers.</param>
    /// <param name="pass">The pass index, from 0 to 2.</param>
    /// <param name="destination">Space for the coefficients of the pass, at least as long as <paramref name="coefficients"/>.</param>
    /// <returns>The coefficients of the pass, with zeros at the positions of the other passes.</returns>
    private static ReadOnlySpan<int> SplitPassCoefficients(ReadOnlySpan<int> coefficients, int width, int height, int pass, Span<int> destination)
    {
        ReadOnlySpan<byte> limits = ProgressivePassLimits;
        int columns = Math.Max(width, height);
        int rows = Math.Min(width, height);
        int stride = 8 * columns;
        int previousRows = rows * limits[pass];
        int previousColumns = columns * limits[pass];
        int passRows = rows * limits[pass + 1];
        int passColumns = columns * limits[pass + 1];
        destination = destination[..coefficients.Length];
        for (int row = 0; row < 8 * rows; row++)
        {
            Span<int> target = destination.Slice(row * stride, stride);
            if (row >= passRows)
            {
                target.Clear();
                continue;
            }

            int start = row < previousRows ? previousColumns : 0;
            target[..start].Clear();
            coefficients.Slice((row * stride) + start, passColumns - start).CopyTo(target[start..]);
            target[passColumns..].Clear();
        }

        return destination;
    }

    /// <summary>
    /// Writes the HfBlockContext field of LfGlobal: the default bit, or the DC thresholds, the quantization thresholds and the block
    /// context map, as libjxl writes them.
    /// </summary>
    /// <param name="varDct">The encoded frame with its block context map.</param>
    /// <param name="scratch">The entropy scratch of the frame.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteBlockContextMap(JxlVarDctEncoder varDct, EntropyScratch scratch, Span<byte> output)
    {
        this.WriteBits(1, varDct.UsesDefaultBlockContextMap ? 1U : 0U, output);
        if (varDct.UsesDefaultBlockContextMap)
        {
            return;
        }

        ReadOnlySpan<uint> thresholds = varDct.QuantizationThresholds;

        // The X, Y and B components have no DC thresholds. The quantization thresholds are stored less one.
        this.WriteBits(4, 0, output);
        this.WriteBits(4, 0, output);
        this.WriteBits(4, 0, output);
        this.WriteBits(4, (uint)thresholds.Length, output);
        foreach (uint threshold in thresholds)
        {
            this.WriteU32(threshold - 1, (2, 0), (3, 4), (5, 12), (8, 44), output);
        }

        // The map has 3 components, 13 order families and the quantization segments, with one DC segment. The shared writer selects the
        // simple or the entropy-coded form, as libjxl does.
        int length = 3 * JxlCoefficientOrder.OrderCount * (thresholds.Length + 1);
        this.WriteContextMap(varDct.BlockContextMap[..length], varDct.BlockContextCount, scratch, output);
    }

    /// <summary>
    /// Writes the HfPass fields of HfGlobal for each pass: the used-orders field, the order stream, then the AC entropy code of the pass.
    /// The default-matrices bit and the histogram set count come before this call.
    /// </summary>
    /// <remarks>
    /// libjxl writes the order permutations with its default histogram parameters, and the AC histograms with the parameters of the
    /// effort for all AC contexts of the block context map in each histogram set. In the streaming mode, the code has one set for each
    /// DC group, with the streaming histogram parameters. Each AC group is one stream of the code, so a copy never crosses a group.
    /// This method keeps the code of each pass for <see cref="WriteAcGroup"/>. The order streams and the codes of all passes use the
    /// entropy scratch of the frame.
    /// </remarks>
    /// <param name="varDct">The encoded frame with its block context map.</param>
    /// <param name="scratch">The entropy scratch of the frame.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteAcGlobal(JxlVarDctEncoder varDct, EntropyScratch scratch, Span<byte> output)
    {
        JxlEntropyOptions orderOptions = JxlEntropyOptions.ForDefaultHistograms();
        int setCount = this.AcHistogramSetCount;
        JxlEntropyOptions acOptions = JxlEntropyOptions.ForAc(this.effort, this.streaming ? setCount : 0);
        int contextCount = setCount * varDct.BlockContextCount * AcBlockContextSize;
        for (int pass = 0; pass < this.acPassCount; pass++)
        {
            AcPass acPass = this.acPasses[pass]!;
            this.WriteU32(acPass.SentOrders, (0, 0x5F), (0, 0x13), (0, 0), (13, 0), output);

            // The decoder reads no order stream when no order is sent.
            if (acPass.SentOrders != 0)
            {
                this.WriteSampleStream(
                    orderOptions,
                    acPass.OrderTokenValues!,
                    acPass.OrderTokenContexts,
                    acPass.OrderTokenCount,
                    JxlPermutation.ContextCount,
                    0,
                    output,
                    scratch);
            }

            // Each group stream is the start of its row, so the stream starts are zero.
            Span<int> index = acPass.Index.GetSpan();
            int groupCount = acPass.GroupCount;
            acPass.SetStreams(this.WriteStreamsCode(
                acOptions,
                acPass.Values!,
                acPass.Contexts,
                contextCount,
                AcPass.GetIndexPart(index, AcPass.StreamRowsPart, groupCount),
                AcPass.GetIndexPart(index, AcPass.StreamStartsPart, groupCount),
                AcPass.GetIndexPart(index, AcPass.StreamLengthsPart, groupCount),
                AcPass.GetIndexPart(index, AcPass.DistanceMultipliersPart, groupCount),
                true,
                scratch,
                output));
        }
    }

    /// <summary>
    /// Writes the AC part of one PassGroup: the histogram set selector and the stored AC tokens of the group in the pass.
    /// </summary>
    /// <remarks>
    /// The caller gets the index spans of the pass and the spans of its entropy code once for all groups of the pass.
    /// </remarks>
    /// <param name="group">The AC group index.</param>
    /// <param name="streams">The <see cref="AcPass.Streams"/> of the pass.</param>
    /// <param name="groupStreams">The <see cref="AcPass.GroupStreamsPart"/> of the index of the pass.</param>
    /// <param name="streamRows">The <see cref="AcPass.StreamRowsPart"/> of the index of the pass.</param>
    /// <param name="streamStarts">The <see cref="AcPass.StreamStartsPart"/> of the index of the pass.</param>
    /// <param name="streamLengths">The <see cref="AcPass.StreamLengthsPart"/> of the index of the pass.</param>
    /// <param name="values">The <see cref="AcPass.Values"/> of the pass.</param>
    /// <param name="contexts">The <see cref="AcPass.Contexts"/> of the pass.</param>
    /// <param name="contextMap">The <see cref="EntropyCode.ContextMap"/> of the code of the pass.</param>
    /// <param name="configurations">The <see cref="EntropyCode.Configurations"/> of the code of the pass.</param>
    /// <param name="tables">The <see cref="EntropyCode.Tables"/> of the code of the pass.</param>
    /// <param name="lengths">The <see cref="EntropyCode.Lengths"/> of the code of the pass.</param>
    /// <param name="codes">The <see cref="EntropyCode.Codes"/> of the code of the pass.</param>
    /// <param name="ansWords">The <see cref="EntropyStreams.AnsWords"/> of the pass.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteAcGroup(
        int group,
        in EntropyStreams streams,
        ReadOnlySpan<int> groupStreams,
        ReadOnlySpan<int> streamRows,
        ReadOnlySpan<int> streamStarts,
        ReadOnlySpan<int> streamLengths,
        Buffer2D<uint> values,
        Buffer2D<uint> contexts,
        ReadOnlySpan<byte> contextMap,
        ReadOnlySpan<JxlHybridUint> configurations,
        ReadOnlySpan<ushort> tables,
        ReadOnlySpan<byte> lengths,
        ReadOnlySpan<uint> codes,
        Span<uint> ansWords,
        Span<byte> output)
    {
        // The selector has ceil(log2(set count)) bits. With one set it has no bits. In the streaming mode, the selector is the index of
        // the DC group of the AC group. A DC group covers 8 x 8 AC groups.
        int column = group % this.layout.GroupColumns;
        int row = group / this.layout.GroupColumns;
        int dcColumns = ((this.layout.GroupColumns - 1) / 8) + 1;
        uint set = this.streaming ? (uint)(((row / 8) * dcColumns) + (column / 8)) : 0U;
        this.WriteBits(32 - BitOperations.LeadingZeroCount((uint)this.AcHistogramSetCount - 1), set, output);

        // The tokens of the group are the stream of the group in its row.
        int stream = groupStreams[group];
        int tokenRow = streamRows[stream];
        int start = streamStarts[stream];
        int length = streamLengths[stream];
        this.WriteStreamTokens(
            streams,
            stream,
            values.DangerousGetRowSpan(tokenRow).Slice(start, length),
            contexts.DangerousGetRowSpan(tokenRow).Slice(start, length),
            contextMap,
            configurations,
            tables,
            lengths,
            codes,
            ansWords,
            output);
    }

    /// <summary>
    /// Disposes the pooled AC state of the frame: the orders, the tokens and the entropy codes of each pass.
    /// </summary>
    private void DisposeAc()
    {
        for (int pass = 0; pass < this.acPassCount; pass++)
        {
            this.acPasses[pass]?.Dispose();
            this.acPasses[pass] = null;
        }

        this.acPassCount = 0;
    }

    /// <summary>
    /// Gets the block rectangle of one AC group.
    /// </summary>
    /// <param name="group">The AC group index.</param>
    /// <param name="blocks">The block grid size of the frame.</param>
    /// <returns>The group in block coordinates.</returns>
    private Rectangle GetAcGroupBlocks(int group, Size blocks)
    {
        int x = (group % this.layout.GroupColumns) * AcGroupBlockDimension;
        int y = (group / this.layout.GroupColumns) * AcGroupBlockDimension;
        return new Rectangle(x, y, Math.Min(AcGroupBlockDimension, blocks.Width - x), Math.Min(AcGroupBlockDimension, blocks.Height - y));
    }

    /// <summary>
    /// Owns the coded data of one pass: the order tokens, the AC tokens of each group, and the entropy code of the AC tokens.
    /// </summary>
    /// <remarks>
    /// libjxl keeps the AC tokens of each group in a vector of its own. Here the groups pack their tokens into rows in tokenize order.
    /// Before a group, the current rows must have free space for the largest token count of the group, else the pass rents a new pair
    /// of rows. Thus a group never moves its tokens, the pass never grows a buffer, and the rows hold the actual tokens. After the last
    /// group, <see cref="CompleteRows"/> makes the rows <see cref="Values"/> and <see cref="Contexts"/>. The entropy code reads each group
    /// stream from its row, start and length.
    /// </remarks>
    private sealed class AcPass : IDisposable
    {
        /// <summary>
        /// The part of <see cref="Index"/> that holds the row of each stream, in the order in which the groups started.
        /// </summary>
        public const int StreamRowsPart = 0;

        /// <summary>
        /// The part of <see cref="Index"/> that holds the first column of each stream.
        /// </summary>
        public const int StreamStartsPart = 1;

        /// <summary>
        /// The part of <see cref="Index"/> that holds the token count of each stream.
        /// </summary>
        public const int StreamLengthsPart = 2;

        /// <summary>
        /// The part of <see cref="Index"/> that holds the distance multiplier of each stream. It is zero, because AC streams have no rows.
        /// </summary>
        public const int DistanceMultipliersPart = 3;

        /// <summary>
        /// The part of <see cref="Index"/> that holds the stream of each group.
        /// </summary>
        public const int GroupStreamsPart = 4;

        /// <summary>
        /// The allocator of the token rows and the order tokens.
        /// </summary>
        private readonly MemoryAllocator allocator;

        /// <summary>
        /// The number of tokens of each row. It is at least the largest token count of one group.
        /// </summary>
        private readonly int rowWidth;

        /// <summary>
        /// The value row of each rented pair of rows. A row holds at least one group, so the pass rents at most one pair for each group.
        /// A slot without a row is null.
        /// </summary>
        private readonly IMemoryOwner<uint>[] valueRows;

        /// <summary>
        /// The context row of each rented pair of rows, in the layout of <see cref="valueRows"/>.
        /// </summary>
        private readonly IMemoryOwner<uint>[] contextRows;

        /// <summary>
        /// The number of rented pairs of rows. The last pair is the current pair.
        /// </summary>
        private int rowCount;

        /// <summary>
        /// The number of tokens in the current pair of rows.
        /// </summary>
        private int rowFill;

        /// <summary>
        /// The entropy code of the AC tokens, valid when <see cref="hasStreams"/> is set.
        /// </summary>
        private EntropyStreams streams;

        /// <summary>
        /// Whether <see cref="streams"/> holds a code that this instance disposes.
        /// </summary>
        private bool hasStreams;

        /// <summary>
        /// Initializes a new instance of the <see cref="AcPass"/> class.
        /// </summary>
        /// <param name="allocator">The allocator of the buffers.</param>
        /// <param name="groupCount">The number of AC groups of the frame.</param>
        /// <param name="rowWidth">The number of tokens of each row: at least the largest token count of one group.</param>
        public AcPass(MemoryAllocator allocator, int groupCount, int rowWidth)
        {
            this.allocator = allocator;
            this.GroupCount = groupCount;
            this.rowWidth = rowWidth;
            this.valueRows = new IMemoryOwner<uint>[groupCount];
            this.contextRows = new IMemoryOwner<uint>[groupCount];

            // The distance multipliers must be zero, so the index is clean.
            this.Index = allocator.Allocate<int>(5 * groupCount, AllocationOptions.Clean);
        }

        /// <summary>
        /// Gets the number of AC groups of the frame.
        /// </summary>
        public int GroupCount { get; }

        /// <summary>
        /// Gets the stream index of the pass: five parts of <see cref="GroupCount"/> entries each, in the order of the part constants.
        /// <see cref="GetIndexPart"/> gets one part.
        /// </summary>
        public IMemoryOwner<int> Index { get; }

        /// <summary>
        /// Gets the rows of the AC token values, or null before <see cref="CompleteRows"/>.
        /// </summary>
        public Buffer2D<uint>? Values { get; private set; }

        /// <summary>
        /// Gets the rows of the AC token contexts, in the layout of <see cref="Values"/>, or null before <see cref="CompleteRows"/>.
        /// </summary>
        public Buffer2D<uint>? Contexts { get; private set; }

        /// <summary>
        /// Gets the number of group streams that ended.
        /// </summary>
        public int StreamCount { get; private set; }

        /// <summary>
        /// Gets or sets the order families that the pass sends.
        /// </summary>
        public uint SentOrders { get; set; }

        /// <summary>
        /// Gets the order token values in row 0, or null when no order is sent.
        /// </summary>
        public Buffer2D<uint>? OrderTokenValues { get; private set; }

        /// <summary>
        /// Gets the order token contexts in row 0, or null when no order is sent.
        /// </summary>
        public Buffer2D<uint>? OrderTokenContexts { get; private set; }

        /// <summary>
        /// Gets the number of order tokens.
        /// </summary>
        public int OrderTokenCount { get; private set; }

        /// <summary>
        /// Gets the entropy code of the AC tokens. <see cref="SetStreams"/> sets it.
        /// </summary>
        public EntropyStreams Streams => this.streams;

        /// <summary>
        /// Gets one part of the stream index.
        /// </summary>
        /// <param name="index">The span of <see cref="Index"/>.</param>
        /// <param name="part">The part constant.</param>
        /// <param name="groupCount">The <see cref="GroupCount"/> of the pass.</param>
        /// <returns>The <paramref name="groupCount"/> entries of the part.</returns>
        public static Span<int> GetIndexPart(Span<int> index, int part, int groupCount) => index.Slice(part * groupCount, groupCount);

        /// <summary>
        /// Gets the free part of the current rows for the tokens of the next group. When the free part is shorter than the largest token
        /// count of the group, the pass rents a new pair of rows.
        /// </summary>
        /// <param name="capacity">The largest token count of the group, at most the row width.</param>
        /// <param name="values">Receives <paramref name="capacity"/> free token values.</param>
        /// <param name="contexts">Receives <paramref name="capacity"/> free token contexts.</param>
        public void BeginGroup(int capacity, out Span<uint> values, out Span<uint> contexts)
        {
            if (this.rowCount == 0 || this.rowWidth - this.rowFill < capacity)
            {
                // Each row goes to its slot before the next allocation. Thus, if an allocation fails, Dispose disposes the first row.
                this.valueRows[this.rowCount] = this.allocator.Allocate<uint>(this.rowWidth);
                this.contextRows[this.rowCount] = this.allocator.Allocate<uint>(this.rowWidth);
                this.rowCount++;
                this.rowFill = 0;
            }

            values = this.valueRows[this.rowCount - 1].GetSpan().Slice(this.rowFill, capacity);
            contexts = this.contextRows[this.rowCount - 1].GetSpan().Slice(this.rowFill, capacity);
        }

        /// <summary>
        /// Ends the group that <see cref="BeginGroup"/> started. The group gets the next stream, at the start of the free part.
        /// </summary>
        /// <param name="group">The AC group index.</param>
        /// <param name="tokenCount">The number of tokens that the group wrote.</param>
        public void EndGroup(int group, int tokenCount)
        {
            Span<int> index = this.Index.GetSpan();
            int stream = this.StreamCount++;
            GetIndexPart(index, StreamRowsPart, this.GroupCount)[stream] = this.rowCount - 1;
            GetIndexPart(index, StreamStartsPart, this.GroupCount)[stream] = this.rowFill;
            GetIndexPart(index, StreamLengthsPart, this.GroupCount)[stream] = tokenCount;
            GetIndexPart(index, GroupStreamsPart, this.GroupCount)[group] = stream;
            this.rowFill += tokenCount;
        }

        /// <summary>
        /// Makes the rented rows <see cref="Values"/> and <see cref="Contexts"/>. Call it once, after the last group.
        /// </summary>
        public void CompleteRows()
        {
            // Every row has the row width, so row r of each buffer is pair r. The buffers own the rows from here.
            this.Values = new Buffer2D<uint>(MemoryGroup<uint>.Wrap(this.valueRows[..this.rowCount]), this.rowWidth, this.rowCount);
            this.Contexts = new Buffer2D<uint>(MemoryGroup<uint>.Wrap(this.contextRows[..this.rowCount]), this.rowWidth, this.rowCount);
        }

        /// <summary>
        /// Converts the sent orders to permutation tokens. A pass without sent orders has no tokens.
        /// </summary>
        /// <param name="orders">The pass order table of <see cref="JxlCoefficientOrderEncoder.OrderTableLength"/> scan positions.</param>
        /// <param name="scratch">The permutation scratch of <see cref="JxlCoefficientOrderEncoder.TokenizeOrders"/>.</param>
        /// <param name="cancellationToken">The token checked for each family.</param>
        public void TokenizeOrders(ReadOnlySpan<uint> orders, Span<uint> scratch, CancellationToken cancellationToken)
        {
            if (this.SentOrders == 0)
            {
                return;
            }

            // Each buffer goes to its property before the next allocation. Thus, if an allocation fails, Dispose disposes the first one.
            int capacity = JxlCoefficientOrderEncoder.GetMaximumTokenCount(this.SentOrders);
            this.OrderTokenValues = AllocateTokenRows(this.allocator, capacity, 1);
            this.OrderTokenContexts = AllocateTokenRows(this.allocator, capacity, 1);
            this.OrderTokenCount = JxlCoefficientOrderEncoder.TokenizeOrders(
                this.SentOrders,
                orders,
                scratch,
                this.OrderTokenValues.DangerousGetRowSpan(0),
                this.OrderTokenContexts.DangerousGetRowSpan(0),
                cancellationToken);
        }

        /// <summary>
        /// Keeps the entropy code of the AC tokens. The instance disposes it.
        /// </summary>
        /// <param name="value">The entropy code with the tokens of each group stream.</param>
        public void SetStreams(EntropyStreams value)
        {
            this.streams = value;
            this.hasStreams = true;
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            if (this.hasStreams)
            {
                this.streams.Dispose();
                this.hasStreams = false;
            }

            this.OrderTokenValues?.Dispose();
            this.OrderTokenContexts?.Dispose();
            this.Index.Dispose();

            // After CompleteRows, a buffer owns its rows. Before it, the pass disposes each rented row.
            DisposeRows(this.Values, this.valueRows);
            DisposeRows(this.Contexts, this.contextRows);
        }

        /// <summary>
        /// Disposes one kind of token rows.
        /// </summary>
        /// <param name="buffer">The buffer that owns the rows, or null when no buffer took them.</param>
        /// <param name="rows">The rented rows. A slot without a row is null.</param>
        private static void DisposeRows(Buffer2D<uint>? buffer, IMemoryOwner<uint>[] rows)
        {
            if (buffer is not null)
            {
                buffer.Dispose();
                return;
            }

            foreach (IMemoryOwner<uint>? row in rows)
            {
                row?.Dispose();
            }
        }
    }
}
