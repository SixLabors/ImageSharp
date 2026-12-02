// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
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
        Span<uint> areaUsedOrders = familyOwner.GetSpan()[..areaCount];
        Span<uint> areaCustomizableOrders = familyOwner.GetSpan().Slice(areaCount, areaCount);

        // Each scratch slot holds one transform of the largest used family. The tokens need 2 slots: the gathered coefficients of one
        // component and its pass part. Without block sampling, the zero counts need 3 slots for the gathered components, and 3 more
        // for the pass parts of one pass. With block sampling, one pass reads the blocks directly. More passes need the 3 gathered
        // slots and 3 slots for each pass, which hold the split transform at the read cursor. The scratch serves every area.
        uint usedOrders = 0;
        int slotCount = 2;
        for (int area = 0; area < areaCount; area++)
        {
            Rectangle rectangle = this.streaming ? GetDcGroupBlocks(area, dcColumns, this.layout.GroupDimension, blocks) : frame;
            uint used = JxlCoefficientOrderEncoder.ComputeUsedOrders(effort, strategies.GetRegion(rectangle), out uint customizable);
            areaUsedOrders[area] = used;
            areaCustomizableOrders[area] = customizable;
            usedOrders |= used;
            if (customizable == 0)
            {
                continue;
            }

            if (!JxlCoefficientOrderEncoder.UsesBlockSampling(effort, customizable))
            {
                slotCount = Math.Max(slotCount, passes == 1 ? 3 : 6);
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

        // A group pass has at most 64 tokens for each block of each component: one count token and at most size - coveredBlocks
        // coefficient tokens for each varblock. The first capacity holds one group, so a frame of one group never grows its buffers.
        int capacity = 3 * AcBlockArea * Math.Min(AcGroupBlocks, blocks.Width * blocks.Height);
        this.acPassCount = passes;
        for (int pass = 0; pass < passes; pass++)
        {
            this.acPasses[pass] = new AcPass(allocator, this.layout.GroupCount, capacity);
            this.acPasses[pass]!.AllocateOrders();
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
            InlineArray4<JxlCoefficientOrderEncoder?> orderEncoders = default;
            try
            {
                for (int pass = 0; pass < passes; pass++)
                {
                    orderEncoders[pass] = new JxlCoefficientOrderEncoder(allocator, used, customizable);
                }

                // libjxl counts the zeros of each pass only when an order can change.
                if (customizable != 0)
                {
                    if (JxlCoefficientOrderEncoder.UsesBlockSampling(effort, customizable))
                    {
                        this.CountSampledOrderZeros(varDct, rectangle, blocks, orderEncoders, maximumSize, scratch, cancellationToken);
                    }
                    else
                    {
                        CountOrderZeros(varDct, rectangle, customizable, orderEncoders, passes, maximumSize, scratch, cancellationToken);
                    }
                }

                // A family keeps the orders of the first area that uses it.
                for (int pass = 0; pass < passes; pass++)
                {
                    orderEncoders[pass]!.ComputeOrders(previousUsedOrders, ref sentOrders[pass], this.acPasses[pass]!.Orders, allocator, cancellationToken);
                }
            }
            finally
            {
                for (int pass = 0; pass < passes; pass++)
                {
                    orderEncoders[pass]?.Dispose();
                }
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
                this.TokenizeAcGroup(varDct, group, blocks, maximumSize, scratch, nonzeros, area * setContexts, cancellationToken);
            }
        }

        // The tokens and the order tokens no longer need the order tables. Thus EndGroups disposes the tables before the encoder builds
        // the entropy codes.
        for (int pass = 0; pass < passes; pass++)
        {
            AcPass acPass = this.acPasses[pass]!;
            acPass.SentOrders = sentOrders[pass];
            acPass.TokenizeOrders(cancellationToken);
            acPass.EndGroups();
        }
    }

    /// <summary>
    /// Counts the zero coefficients of every transform for the coefficient orders of each pass, without block sampling.
    /// </summary>
    /// <remarks>
    /// Without sampling, the libjxl read cursor is always at the current transform. Thus each transform counts its own values. The
    /// counts are sums, so the visit order does not change them.
    /// </remarks>
    /// <param name="varDct">The encoded frame.</param>
    /// <param name="area">The blocks whose transforms the counts include: the frame, or one DC group in the streaming mode.</param>
    /// <param name="customizableOrders">The order families that can change.</param>
    /// <param name="orderEncoders">The order encoder of each pass.</param>
    /// <param name="passes">The number of passes.</param>
    /// <param name="maximumSize">The coefficient count of the largest used transform.</param>
    /// <param name="scratch">Scratch for 3 transforms of <paramref name="maximumSize"/> coefficients, or 6 with more than one pass.</param>
    /// <param name="cancellationToken">The token checked between block rows.</param>
    private static void CountOrderZeros(
        JxlVarDctEncoder varDct,
        Rectangle area,
        uint customizableOrders,
        ReadOnlySpan<JxlCoefficientOrderEncoder?> orderEncoders,
        int passes,
        int maximumSize,
        Span<int> scratch,
        CancellationToken cancellationToken)
    {
        Buffer2D<byte> strategies = varDct.Strategies;
        ReadOnlySpan<byte> families = JxlCoefficientOrder.StrategyOrderFamilies;
        ReadOnlySpan<byte> widths = JxlCoefficientOrder.StrategyWidths;
        ReadOnlySpan<byte> heights = JxlCoefficientOrder.StrategyHeights;

        // Slots 0 to 2 hold the gathered components. Slots 3 to 5 hold the pass part of each component. AddBlock counts each pass
        // part immediately, so the same 3 slots can hold each pass in turn.
        Span<int> gathered = scratch[..(3 * maximumSize)];
        Span<int> split = scratch[(3 * maximumSize)..];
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

                // For a DCT8 transform, GetTransformCoefficients returns the block itself. Thus one pass needs no copy.
                int width = widths[strategy];
                int height = heights[strategy];
                ReadOnlySpan<int> fullX = GetTransformCoefficients(varDct, 0, x, y, width, height, gathered[..maximumSize]);
                ReadOnlySpan<int> fullY = GetTransformCoefficients(varDct, 1, x, y, width, height, gathered.Slice(maximumSize, maximumSize));
                ReadOnlySpan<int> fullB = GetTransformCoefficients(varDct, 2, x, y, width, height, gathered.Slice(2 * maximumSize, maximumSize));
                if (passes == 1)
                {
                    orderEncoders[0]!.AddBlock(strategy, fullX, fullY, fullB);
                    continue;
                }

                // libjxl counts the zeros of the split coefficients of each pass.
                for (int pass = 0; pass < passes; pass++)
                {
                    orderEncoders[pass]!.AddBlock(
                        strategy,
                        SplitPassCoefficients(fullX, width, height, pass, split[..maximumSize]),
                        SplitPassCoefficients(fullY, width, height, pass, split.Slice(maximumSize, maximumSize)),
                        SplitPassCoefficients(fullB, width, height, pass, split.Slice(2 * maximumSize, maximumSize)));
                }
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
    /// <param name="orderEncoders">The order encoder of each pass.</param>
    /// <param name="maximumSize">The coefficient count of the largest used transform.</param>
    /// <param name="scratch">With more than one pass, scratch for (3 * passes) + 3 transforms of <paramref name="maximumSize"/> coefficients.</param>
    /// <param name="cancellationToken">The token checked between block rows.</param>
    private void CountSampledOrderZeros(
        JxlVarDctEncoder varDct,
        Rectangle area,
        Size blocks,
        ReadOnlySpan<JxlCoefficientOrderEncoder?> orderEncoders,
        int maximumSize,
        Span<int> scratch,
        CancellationToken cancellationToken)
    {
        Buffer2D<byte> strategies = varDct.Strategies;
        ReadOnlySpan<byte> widths = JxlCoefficientOrder.StrategyWidths;
        ReadOnlySpan<byte> heights = JxlCoefficientOrder.StrategyHeights;
        JxlCoefficientOrderEncoder first = orderEncoders[0]!;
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
            Rectangle rectangle = this.GetAcGroupBlocks(group, blocks);
            int cursorX = rectangle.X;
            int cursorY = rectangle.Y;
            byte cursorStrategy = (byte)(strategies[cursorX, cursorY] >> 1);
            int cursorWidth = widths[cursorStrategy];
            int cursorChunks = cursorWidth * heights[cursorStrategy];
            int cursorChunk = 0;
            bool cursorLoaded = false;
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
                        NextFirstBlock(strategies, rectangle, ref cursorX, ref cursorY);
                        cursorStrategy = (byte)(strategies[cursorX, cursorY] >> 1);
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
                            first.AddBlock(
                                strategy,
                                varDct.GetCoefficientBlock(0, blockX, blockY),
                                varDct.GetCoefficientBlock(1, blockX, blockY),
                                varDct.GetCoefficientBlock(2, blockX, blockY));
                        }
                        else
                        {
                            // The pass split depends on the size of the whole transform, so the split covers the whole cursor
                            // transform. The read is one chunk of it.
                            if (!cursorLoaded)
                            {
                                LoadOrderTransform(varDct, cursorX, cursorY, cursorStrategy, passes, maximumSize, cursorValues, gathered);
                                cursorLoaded = true;
                            }

                            int start = cursorChunk * AcBlockArea;
                            for (int pass = 0; pass < passes; pass++)
                            {
                                int offset = (3 * pass * maximumSize) + start;
                                orderEncoders[pass]!.AddBlock(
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

                        NextFirstBlock(strategies, rectangle, ref cursorX, ref cursorY);
                        cursorStrategy = (byte)(strategies[cursorX, cursorY] >> 1);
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
    private static void NextFirstBlock(Buffer2D<byte> strategies, Rectangle rectangle, ref int x, ref int y)
    {
        do
        {
            x++;
            if (x == rectangle.Right)
            {
                x = rectangle.X;
                y++;
            }
        }
        while ((strategies[x, y] & 1) == 0);
    }

    /// <summary>
    /// Stores the split coefficients of every pass and component of one transform in the coefficient layout of the transform.
    /// </summary>
    /// <remarks>libjxl counts the zeros of the split coefficients of each pass, so this method serves frames with more than one pass.</remarks>
    /// <param name="varDct">The encoded frame.</param>
    /// <param name="x">The column of the first block of the transform in the frame.</param>
    /// <param name="y">The row of the first block of the transform in the frame.</param>
    /// <param name="strategy">The raw strategy of the transform.</param>
    /// <param name="passes">The number of passes, more than one.</param>
    /// <param name="maximumSize">The slot length: the coefficient count of the largest used transform.</param>
    /// <param name="destination">Receives pass p of component c in slot (p * 3) + c.</param>
    /// <param name="gathered">Space for the 3 gathered components before the pass split.</param>
    private static void LoadOrderTransform(
        JxlVarDctEncoder varDct,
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
            ReadOnlySpan<int> coefficients = GetTransformCoefficients(varDct, component, x, y, width, height, gatheredComponent);
            for (int pass = 0; pass < passes; pass++)
            {
                SplitPassCoefficients(coefficients, width, height, pass, destination.Slice(((3 * pass) + component) * maximumSize, maximumSize));
            }
        }
    }

    /// <summary>
    /// Stores the AC tokens of every pass of one AC group, with the contexts that the decoder uses.
    /// </summary>
    /// <param name="varDct">The encoded frame.</param>
    /// <param name="group">The AC group index.</param>
    /// <param name="blocks">The block grid size of the frame.</param>
    /// <param name="maximumSize">The coefficient count of the largest used transform.</param>
    /// <param name="scratch">Scratch for 2 transforms of <paramref name="maximumSize"/> coefficients.</param>
    /// <param name="nonzeros">The nonzero-count grids of each pass and component, <see cref="AcGroupBlocks"/> bytes each.</param>
    /// <param name="contextOffset">The first context of the histogram set of the group.</param>
    /// <param name="cancellationToken">The token checked between block rows.</param>
    private void TokenizeAcGroup(
        JxlVarDctEncoder varDct,
        int group,
        Size blocks,
        int maximumSize,
        Span<int> scratch,
        Span<byte> nonzeros,
        int contextOffset,
        CancellationToken cancellationToken)
    {
        Rectangle rectangle = this.GetAcGroupBlocks(group, blocks);
        int passes = this.acPassCount;
        int bound = 3 * AcBlockArea * rectangle.Width * rectangle.Height;
        for (int pass = 0; pass < passes; pass++)
        {
            this.acPasses[pass]!.BeginGroup(group, bound);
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
        Span<int> full = scratch[..maximumSize];
        Span<int> split = scratch.Slice(maximumSize, maximumSize);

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
                    ReadOnlySpan<int> coefficients = GetTransformCoefficients(varDct, component, x, y, width, height, full);
                    for (int pass = 0; pass < passes; pass++)
                    {
                        AcPass acPass = this.acPasses[pass]!;
                        ReadOnlySpan<int> passCoefficients = passes == 1 ? coefficients : SplitPassCoefficients(coefficients, width, height, pass, split);
                        acPass.TokenCount = TokenizeTransform(
                            passCoefficients,
                            acPass.Orders.Slice(JxlCoefficientOrderEncoder.GetOrderOffset(family, component), size),
                            nonzeros.Slice(((pass * 3) + component) * AcGroupBlocks, AcGroupBlocks),
                            x - rectangle.X,
                            y - rectangle.Y,
                            width,
                            height,
                            blockContext,
                            blockContextCount,
                            contextOffset,
                            acPass.Values,
                            acPass.Contexts,
                            acPass.TokenCount);
                    }
                }
            }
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
        // lowest-frequency positions and ends where the remaining count becomes zero. The scan reads the coefficients in a permuted
        // order, which has no vector form without gather loads, so this loop is scalar.
        ReadOnlySpan<byte> frequencyContexts = JxlAcContexts.CoefficientFrequencyContexts;
        ReadOnlySpan<ushort> nonzeroContexts = JxlAcContexts.CoefficientNonzeroContexts;
        int densityOffset = contextOffset + (blockContextCount * JxlConstants.NonzeroContextCount)
            + (blockContext * JxlConstants.ZeroDensityContextCount);
        int remaining = count;
        int previous = remaining > size / 16 ? 0 : 1;
        for (int k = coveredBlocks; remaining != 0; k++)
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
    /// Gets the coefficients of one component of one varblock in the coefficient layout of the varblock.
    /// </summary>
    /// <param name="varDct">The encoded frame.</param>
    /// <param name="component">The component in X, Y, B order.</param>
    /// <param name="x">The column of the first block of the varblock in the frame.</param>
    /// <param name="y">The row of the first block of the varblock in the frame.</param>
    /// <param name="width">The number of 8x8 block columns that the varblock covers.</param>
    /// <param name="height">The number of 8x8 block rows that the varblock covers.</param>
    /// <param name="destination">Space for the coefficients of a varblock that covers more than one block.</param>
    /// <returns>The 64 * width * height coefficients.</returns>
    private static ReadOnlySpan<int> GetTransformCoefficients(
        JxlVarDctEncoder varDct,
        int component,
        int x,
        int y,
        int width,
        int height,
        Span<int> destination)
    {
        // A DCT8 block keeps its coefficients in its own block, so it needs no copy.
        if (width == 1 && height == 1)
        {
            return varDct.GetCoefficientBlock(component, x, y);
        }

        // Chunk k of the layout, values 64k to 64k + 63, is in the block at column k % width and row k / width of the varblock.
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
    /// <param name="output">The retained output buffer.</param>
    private void WriteBlockContextMap(JxlVarDctEncoder varDct, Span<byte> output)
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
        using IMemoryOwner<uint> valueOwner = this.memoryAllocator.Allocate<uint>(2 * length);
        this.WriteContextMap(varDct.BlockContextMap[..length], varDct.BlockContextCount, valueOwner.GetSpan()[..(2 * length)], output);
    }

    /// <summary>
    /// Writes the HfPass fields of HfGlobal for each pass: the used-orders field, the order stream, then the AC entropy code of the pass.
    /// The default-matrices bit and the histogram set count come before this call.
    /// </summary>
    /// <remarks>
    /// libjxl writes the order permutations with its default histogram parameters, and the AC histograms with the parameters of the
    /// effort for all AC contexts of the block context map in each histogram set. In the streaming mode, the code has one set for each
    /// DC group, with the streaming histogram parameters. Each AC group is one stream of the code, so a copy never crosses a group.
    /// This method keeps the code of each pass for <see cref="WriteAcGroup"/>.
    /// </remarks>
    /// <param name="varDct">The encoded frame with its block context map.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteAcGlobal(JxlVarDctEncoder varDct, Span<byte> output)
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
                this.WriteSampleStream(orderOptions, acPass.OrderTokenValues, acPass.OrderTokenContexts, JxlPermutation.ContextCount, 0, output);
            }

            int tokenCount = acPass.TokenCount;
            acPass.SetStreams(this.WriteStreamsCode(
                acOptions,
                acPass.Values[..tokenCount],
                acPass.Contexts[..tokenCount],
                contextCount,
                acPass.StreamStarts,
                acPass.RowWidths,
                output));
        }
    }

    /// <summary>
    /// Writes the AC part of one PassGroup: the histogram set selector and the stored AC tokens of the group in the pass.
    /// </summary>
    /// <param name="pass">The pass index.</param>
    /// <param name="group">The AC group index.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteAcGroup(int pass, int group, Span<byte> output)
    {
        // The selector has ceil(log2(set count)) bits. With one set it has no bits. In the streaming mode, the selector is the index of
        // the DC group of the AC group. A DC group covers 8 x 8 AC groups.
        int column = group % this.layout.GroupColumns;
        int row = group / this.layout.GroupColumns;
        int dcColumns = ((this.layout.GroupColumns - 1) / 8) + 1;
        uint set = this.streaming ? (uint)(((row / 8) * dcColumns) + (column / 8)) : 0U;
        this.WriteBits(32 - BitOperations.LeadingZeroCount((uint)this.AcHistogramSetCount - 1), set, output);

        AcPass acPass = this.acPasses[pass]!;
        int stream = acPass.GetStream(group);
        ReadOnlySpan<int> starts = acPass.StreamStarts;
        Range range = starts[stream]..starts[stream + 1];
        this.WriteStreamTokens(acPass.Streams, stream, acPass.Values[range], acPass.Contexts[range], output);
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
    /// Owns the coded data of one pass: the coefficient orders, the order tokens, the AC tokens of all groups with the first token of each
    /// group, and the entropy code of the AC tokens.
    /// </summary>
    private sealed class AcPass : IDisposable
    {
        /// <summary>
        /// The allocator of the buffers.
        /// </summary>
        private readonly MemoryAllocator allocator;

        /// <summary>
        /// The number of AC groups of the frame.
        /// </summary>
        private readonly int groupCount;

        /// <summary>
        /// The first token of each group stream, then the token count, then a zero row width for each group stream, then the stream
        /// of each group.
        /// </summary>
        private readonly IMemoryOwner<int> indexOwner;

        /// <summary>
        /// The AC token values.
        /// </summary>
        private IMemoryOwner<uint> valueOwner;

        /// <summary>
        /// The AC token contexts.
        /// </summary>
        private IMemoryOwner<uint> contextOwner;

        /// <summary>
        /// The number of tokens that <see cref="valueOwner"/> and <see cref="contextOwner"/> hold.
        /// </summary>
        private int capacity;

        /// <summary>
        /// The pass order table, or null before <see cref="AllocateOrders"/> and after <see cref="EndGroups"/>.
        /// </summary>
        private IMemoryOwner<uint>? orderOwner;

        /// <summary>
        /// The number of group streams that <see cref="BeginGroup"/> started.
        /// </summary>
        private int streamCount;

        /// <summary>
        /// The order token values, then the order token contexts, each <see cref="orderTokenCapacity"/> long. Null when no order is sent.
        /// </summary>
        private IMemoryOwner<uint>? orderTokenOwner;

        /// <summary>
        /// The capacity of each half of <see cref="orderTokenOwner"/>.
        /// </summary>
        private int orderTokenCapacity;

        /// <summary>
        /// The number of order tokens.
        /// </summary>
        private int orderTokenCount;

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
        /// <param name="capacity">The first token capacity.</param>
        public AcPass(MemoryAllocator allocator, int groupCount, int capacity)
        {
            this.allocator = allocator;
            this.groupCount = groupCount;
            this.capacity = capacity;

            // The row widths must be zero: the AC streams have no rows, so a run copy uses the distance symbol 0.
            this.indexOwner = allocator.Allocate<int>((3 * groupCount) + 1, AllocationOptions.Clean);
            try
            {
                this.valueOwner = allocator.Allocate<uint>(capacity);
                this.contextOwner = allocator.Allocate<uint>(capacity);
            }
            catch
            {
                // The caller gets no instance to dispose. Thus the constructor disposes the buffers that it allocated before the failure.
                this.valueOwner?.Dispose();
                this.indexOwner.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Gets or sets the order families that the pass sends.
        /// </summary>
        public uint SentOrders { get; set; }

        /// <summary>
        /// Gets or sets the number of stored AC tokens.
        /// </summary>
        public int TokenCount { get; set; }

        /// <summary>
        /// Gets the pass order table of <see cref="JxlCoefficientOrderEncoder.OrderTableLength"/> scan positions.
        /// </summary>
        public Span<uint> Orders => this.orderOwner!.GetSpan()[..JxlCoefficientOrderEncoder.OrderTableLength];

        /// <summary>
        /// Gets the AC token values, with the whole capacity.
        /// </summary>
        public Span<uint> Values => this.valueOwner.GetSpan()[..this.capacity];

        /// <summary>
        /// Gets the AC token contexts, with the whole capacity.
        /// </summary>
        public Span<uint> Contexts => this.contextOwner.GetSpan()[..this.capacity];

        /// <summary>
        /// Gets the first token of each group stream, in the order in which the groups started, then the token count.
        /// </summary>
        public Span<int> StreamStarts => this.indexOwner.GetSpan()[..(this.groupCount + 1)];

        /// <summary>
        /// Gets the row width of each group stream, which is zero.
        /// </summary>
        public ReadOnlySpan<int> RowWidths => this.indexOwner.GetSpan().Slice(this.groupCount + 1, this.groupCount);

        /// <summary>
        /// Gets the stream of each AC group: the position of the group in the order in which the groups started.
        /// </summary>
        private Span<int> GroupStreams => this.indexOwner.GetSpan().Slice((2 * this.groupCount) + 1, this.groupCount);

        /// <summary>
        /// Gets the order token values.
        /// </summary>
        public ReadOnlySpan<uint> OrderTokenValues => this.orderTokenOwner!.GetSpan()[..this.orderTokenCount];

        /// <summary>
        /// Gets the order token contexts.
        /// </summary>
        public ReadOnlySpan<uint> OrderTokenContexts => this.orderTokenOwner!.GetSpan().Slice(this.orderTokenCapacity, this.orderTokenCount);

        /// <summary>
        /// Gets the entropy code of the AC tokens. <see cref="SetStreams"/> sets it.
        /// </summary>
        public EntropyStreams Streams => this.streams;

        /// <summary>
        /// Allocates the pass order table. <see cref="Orders"/> then gets it.
        /// </summary>
        public void AllocateOrders() => this.orderOwner = this.allocator.Allocate<uint>(JxlCoefficientOrderEncoder.OrderTableLength);

        /// <summary>
        /// Gets the stream of an AC group, after <see cref="BeginGroup"/> started the group.
        /// </summary>
        /// <param name="group">The AC group index.</param>
        /// <returns>The index of the group stream in <see cref="StreamStarts"/> and in the entropy code.</returns>
        public int GetStream(int group) => this.GroupStreams[group];

        /// <summary>
        /// Converts the sent orders to permutation tokens. A pass without sent orders has no tokens.
        /// </summary>
        /// <param name="cancellationToken">The token checked for each family.</param>
        public void TokenizeOrders(CancellationToken cancellationToken)
        {
            if (this.SentOrders == 0)
            {
                return;
            }

            this.orderTokenCapacity = JxlCoefficientOrderEncoder.GetMaximumTokenCount(this.SentOrders);
            this.orderTokenOwner = this.allocator.Allocate<uint>(2 * this.orderTokenCapacity);
            Span<uint> tokens = this.orderTokenOwner.GetSpan();
            this.orderTokenCount = JxlCoefficientOrderEncoder.TokenizeOrders(
                this.SentOrders,
                this.Orders,
                this.allocator,
                tokens[..this.orderTokenCapacity],
                tokens.Slice(this.orderTokenCapacity, this.orderTokenCapacity),
                cancellationToken);
        }

        /// <summary>
        /// Starts the tokens of one group: the group gets the next stream, which starts at the next token. Then the token buffers grow
        /// to hold the largest token count of the group.
        /// </summary>
        /// <param name="group">The AC group index. Each group starts once, in any order.</param>
        /// <param name="bound">The largest number of tokens of the group.</param>
        public void BeginGroup(int group, int bound)
        {
            this.GroupStreams[group] = this.streamCount;
            this.StreamStarts[this.streamCount++] = this.TokenCount;
            int required = this.TokenCount + bound;
            if (required <= this.capacity)
            {
                return;
            }

            // Each buffer at least doubles. Thus the copy cost of all growth is less than one copy of the final tokens. EnsureCapacity
            // puts each new buffer in its field before the next allocation. Thus, if an allocation fails, Dispose disposes both buffers.
            JxlPatchDictionaryEncoder.EnsureCapacity(this.allocator, ref this.valueOwner, this.TokenCount, required);
            JxlPatchDictionaryEncoder.EnsureCapacity(this.allocator, ref this.contextOwner, this.TokenCount, required);
            this.capacity = Math.Min(this.valueOwner.Memory.Length, this.contextOwner.Memory.Length);
        }

        /// <summary>
        /// Ends the tokens of the last group: stores the token count and disposes the order table, which the tokens no longer need.
        /// </summary>
        public void EndGroups()
        {
            this.StreamStarts[this.groupCount] = this.TokenCount;
            this.orderOwner?.Dispose();
            this.orderOwner = null;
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

            this.orderOwner?.Dispose();
            this.orderTokenOwner?.Dispose();
            this.indexOwner.Dispose();
            this.valueOwner.Dispose();
            this.contextOwner.Dispose();
        }
    }
}
