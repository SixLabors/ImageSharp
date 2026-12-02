// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Formats.Jxl.Components.Butteraugli;
using SixLabors.ImageSharp.Formats.Jxl.Components.ColorConverters;
using SixLabors.ImageSharp.Formats.Jxl.Components.Decoder;
using SixLabors.ImageSharp.Formats.Jxl.Components.Modular;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;

/// <summary>
/// Encodes the VarDCT data of one whole frame: the heuristics, the quantized AC coefficients and the quantized DC image.
/// </summary>
/// <remarks>
/// <para>
/// The caller writes the visible XYB samples with <see cref="GetColorRow"/> and then calls <see cref="Encode"/> once.
/// When <see cref="UsesLinearFrame"/> is <see langword="true"/>, the caller also writes the linear sRGB samples with <see cref="GetLinearRow"/>.
/// The steps follow the lossy frame heuristics of libjxl in this order: edge padding, the X and B matrix scales, the patch search and
/// subtraction, the initial quantization field and the global scale, inverse Gaborish, the chroma-from-luma pre-pass, the AC strategy search, the
/// adjusted and raw quantization fields with the chroma-from-luma tile search, the butteraugli refinement of the quantization
/// field, the transforms and the quantization of every varblock, the DC quantization, and the EPF sharpness.
/// </para>
/// <para>
/// All block maps use the padded block grid <see cref="Blocks"/>. A strategy byte has the first-block flag in bit zero and the
/// raw strategy in bits one through seven.
/// </para>
/// </remarks>
internal sealed class JxlVarDctEncoder : IDisposable
{
    /// <summary>
    /// The spatial width and height of one block.
    /// </summary>
    private const int BlockDimension = 8;

    /// <summary>
    /// The coefficient count of one block.
    /// </summary>
    private const int CoefficientsPerBlock = BlockDimension * BlockDimension;

    /// <summary>
    /// The raw strategy of DCT64X64, the largest transform that the AC strategy search chooses.
    /// </summary>
    private const byte LargestSearchedStrategy = 18;

    /// <summary>
    /// The number of quantization matrix families that the AC strategy search can choose: DCT8 through DCT64X32.
    /// </summary>
    private const int SearchedFamilyCount = 13;

    /// <summary>
    /// The strategy byte of a DCT8 block: raw strategy zero with the first-block flag.
    /// </summary>
    private const byte Dct8FirstBlock = 1;

    /// <summary>
    /// The dead zone of the nonlinear DC quantization, in quantized units around the prediction.
    /// </summary>
    private const float DcDeadZone = .62F;

    /// <summary>
    /// The lowest effort that quantizes the DC with the weighted predictor and one extra bit of precision.
    /// </summary>
    private const int NonlinearDcEffort = 4;

    /// <summary>
    /// The denominator of the global scale, which has sixteen fraction bits.
    /// </summary>
    private const float GlobalScaleDenominator = 65536F;

    /// <summary>
    /// The allocator of all planes and workspaces.
    /// </summary>
    private readonly MemoryAllocator allocator;

    /// <summary>
    /// The visible frame size.
    /// </summary>
    private readonly Size size;

    /// <summary>
    /// The positive perceptual distance.
    /// </summary>
    private readonly float distance;

    /// <summary>
    /// The encoder effort, from 1 through 10.
    /// </summary>
    private readonly int effort;

    /// <summary>
    /// The image bit depth. The quantization of the patch frame selects its precision by this depth.
    /// </summary>
    private readonly int bitsPerSample;

    /// <summary>
    /// The number of extra channels of the image. Each patch placement has one blend record for each extra channel.
    /// </summary>
    private readonly int extraChannelCount;

    /// <summary>
    /// Whether libjxl encodes this frame in its streaming mode. That mode has no patch search and no butteraugli search.
    /// </summary>
    private readonly bool streaming;

    /// <summary>
    /// The coefficient count of the largest transform that the effort can choose.
    /// </summary>
    private readonly int maximumArea;

    /// <summary>
    /// The transform scratch length of the largest transform that the effort can choose.
    /// </summary>
    private readonly int scratchLength;

    /// <summary>
    /// The inverse XYB of the frame, which gives linear sRGB for the butteraugli comparison.
    /// </summary>
    private readonly JxlColorConverterBase.XybOperator inverseXyb;

    /// <summary>
    /// The settings of the butteraugli comparison of the quantization field search.
    /// </summary>
    private readonly JxlButteraugliParameters butteraugliParameters;

    /// <summary>
    /// The whole-frame X plane, padded to whole blocks.
    /// </summary>
    private readonly Buffer2D<float> x;

    /// <summary>
    /// The whole-frame Y plane, padded to whole blocks.
    /// </summary>
    private readonly Buffer2D<float> y;

    /// <summary>
    /// The whole-frame B plane, padded to whole blocks.
    /// </summary>
    private readonly Buffer2D<float> b;

    /// <summary>
    /// The whole-frame linear sRGB red plane, with the frame size, or <see langword="null"/> when the frame has no butteraugli search.
    /// The caller writes the input of the forward XYB here. The search uses it as the reference, then overwrites it. <see cref="Encode"/>
    /// returns it to the pool after the search.
    /// </summary>
    private Buffer2D<float>? linearRed;

    /// <summary>
    /// The whole-frame linear sRGB green plane, or <see langword="null"/>. See <see cref="linearRed"/>.
    /// </summary>
    private Buffer2D<float>? linearGreen;

    /// <summary>
    /// The whole-frame linear sRGB blue plane, or <see langword="null"/>. See <see cref="linearRed"/>.
    /// </summary>
    private Buffer2D<float>? linearBlue;

    /// <summary>
    /// One 64-value row for each component and block. Small rows let a segmented allocator hold large frames.
    /// </summary>
    private readonly Buffer2D<int> coefficients;

    /// <summary>
    /// The offset of the weight planes of each matrix family in the matrix storage of <see cref="Encode"/>.
    /// </summary>
    private InlineArray13<int> matrixOffsets;

    /// <summary>
    /// The length of all weight planes in the matrix storage. The dequantization planes follow at this offset.
    /// </summary>
    private int matrixLength;

    /// <summary>
    /// The block context map, in the decoder layout: component (Y, X, B), order family, then quantization segment. The frame has no
    /// DC thresholds, so the map has one DC segment.
    /// </summary>
    private InlineArray128<byte> blockContextMap;

    /// <summary>
    /// The quantization field thresholds of the block context map.
    /// </summary>
    private InlineArray2<uint> quantizationThresholds;

    /// <summary>
    /// The number of used entries of <see cref="quantizationThresholds"/>.
    /// </summary>
    private int quantizationThresholdCount;

    /// <summary>
    /// Initializes a new instance of the <see cref="JxlVarDctEncoder"/> class.
    /// </summary>
    /// <param name="allocator">The allocator of all planes, maps and workspaces.</param>
    /// <param name="size">The validated frame size.</param>
    /// <param name="distance">The perceptual distance, at least 0.05.</param>
    /// <param name="effort">The encoder effort, from 1 through 10.</param>
    /// <param name="bitsPerSample">The image bit depth.</param>
    /// <param name="extraChannelCount">The number of extra channels of the image.</param>
    /// <param name="streaming">Whether libjxl encodes this frame in its streaming mode.</param>
    /// <param name="xybTransform">The XYB transform of the frame samples.</param>
    /// <param name="butteraugliParameters">The settings of the butteraugli comparison of the quantization field search.</param>
    public JxlVarDctEncoder(
        MemoryAllocator allocator,
        Size size,
        float distance,
        int effort,
        int bitsPerSample,
        int extraChannelCount,
        bool streaming,
        XybTransform xybTransform,
        JxlButteraugliParameters butteraugliParameters)
    {
        this.allocator = allocator;
        this.size = size;
        this.distance = distance;
        this.effort = effort;
        this.bitsPerSample = bitsPerSample;
        this.extraChannelCount = extraChannelCount;
        this.streaming = streaming;
        this.inverseXyb = new JxlColorConverterBase.XybOperator(xybTransform);
        this.butteraugliParameters = butteraugliParameters;
        this.Blocks = new Size(((size.Width - 1) / BlockDimension) + 1, ((size.Height - 1) / BlockDimension) + 1);
        this.UsesGaborish = JxlGaborishEncoder.IsEnabled(effort, distance);
        this.EpfIterations = JxlEpfSharpness.GetIterations(distance);
        this.DcPrecision = effort >= NonlinearDcEffort ? 1 : 0;

        // The streaming mode has no butteraugli search.
        this.UsesLinearFrame = !streaming && JxlAdaptiveQuantization.UsesButteraugliSearch(effort);

        // Below effort 5, every transform is DCT8. The search can choose transforms up to DCT64X64.
        bool search = JxlAcStrategySearch.UsesSearch(effort);
        byte largest = search ? LargestSearchedStrategy : (byte)0;
        this.maximumArea = CoefficientsPerBlock * JxlCoefficientOrder.StrategyWidths[largest] * JxlCoefficientOrder.StrategyHeights[largest];
        this.scratchLength = JxlDct.GetScratchLength(largest);

        int blockColumns = this.Blocks.Width;
        int blockRows = this.Blocks.Height;
        int tileColumns = ((blockColumns - 1) / JxlChromaFromLumaSearch.TileDimension) + 1;
        int tileRows = ((blockRows - 1) / JxlChromaFromLumaSearch.TileDimension) + 1;

        // A Level 10 frame has up to 2^40 pixels and up to 2^30 pixels on each axis (JxlEncoderCore).
        // So it has fewer than 2^34 + 2^28 blocks. The row count fits in long, but it can exceed int.
        long coefficientRows = 3L * blockColumns * blockRows;
        if (coefficientRows > int.MaxValue)
        {
            InvalidMemoryOperationException.ThrowAllocationOverLimitException((ulong)coefficientRows, int.MaxValue);
        }

        try
        {
            this.x = allocator.Allocate2D<float>(blockColumns * BlockDimension, blockRows * BlockDimension);
            this.y = allocator.Allocate2D<float>(blockColumns * BlockDimension, blockRows * BlockDimension);
            this.b = allocator.Allocate2D<float>(blockColumns * BlockDimension, blockRows * BlockDimension);
            this.coefficients = allocator.Allocate2D<int>(CoefficientsPerBlock, (int)coefficientRows);
            this.Strategies = allocator.Allocate2D<byte>(blockColumns, blockRows);
            this.RawQuantField = allocator.Allocate2D<int>(blockColumns, blockRows);
            this.Sharpness = allocator.Allocate2D<byte>(blockColumns, blockRows);
            this.Dc = allocator.Allocate2D<int>(blockColumns, 3 * blockRows);

            // Efforts without the tile search keep every factor zero.
            this.CorrelationX = allocator.Allocate2D<sbyte>(tileColumns, tileRows, AllocationOptions.Clean);
            this.CorrelationB = allocator.Allocate2D<sbyte>(tileColumns, tileRows, AllocationOptions.Clean);

            // The caller writes the linear sRGB rows together with the XYB rows, so the planes must exist before the first row.
            if (this.UsesLinearFrame)
            {
                this.linearRed = allocator.Allocate2D<float>(size.Width, size.Height);
                this.linearGreen = allocator.Allocate2D<float>(size.Width, size.Height);
                this.linearBlue = allocator.Allocate2D<float>(size.Width, size.Height);
            }
        }
        catch
        {
            this.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets the padded block grid: the frame size in blocks, rounded up.
    /// </summary>
    public Size Blocks { get; }

    /// <summary>
    /// Gets the LF-global global scale, with sixteen fraction bits.
    /// </summary>
    public int GlobalScale { get; private set; }

    /// <summary>
    /// Gets the LF-global DC quantizer.
    /// </summary>
    public int DcQuantizer { get; private set; }

    /// <summary>
    /// Gets the 3-bit X matrix scale code of the frame header.
    /// </summary>
    public int XQuantizationScale { get; private set; }

    /// <summary>
    /// Gets the 3-bit B matrix scale code of the frame header.
    /// </summary>
    public int BQuantizationScale { get; private set; }

    /// <summary>
    /// Gets the EPF iteration count of the frame header.
    /// </summary>
    public int EpfIterations { get; }

    /// <summary>
    /// Gets a value indicating whether the frame header enables Gaborish.
    /// </summary>
    public bool UsesGaborish { get; }

    /// <summary>
    /// Gets the extra DC precision of every DC group: one when the DC uses the nonlinear quantization (effort 4 and up), else zero.
    /// </summary>
    public int DcPrecision { get; }

    /// <summary>
    /// Gets a value indicating whether the frame keeps a linear sRGB copy of the visible frame. The butteraugli search of the
    /// quantization field (effort 8 and up, not in the streaming mode) uses that copy as its reference.
    /// </summary>
    public bool UsesLinearFrame { get; }

    /// <summary>
    /// Gets the LF-global color factor: the number of correlation map steps for one unit of correlation.
    /// </summary>
    public int ColorFactor { get; } = JxlChromaFromLumaSearch.ColorFactor;

    /// <summary>
    /// Gets the LF-global base Y-to-X correlation.
    /// </summary>
    public float BaseCorrelationX { get; } = JxlChromaFromLumaSearch.BaseCorrelationX;

    /// <summary>
    /// Gets the LF-global base Y-to-B correlation.
    /// </summary>
    public float BaseCorrelationB { get; } = JxlChromaFromLumaSearch.BaseCorrelationB;

    /// <summary>
    /// Gets the LF-global Y-to-X correlation of the DC. It is always zero.
    /// </summary>
    public int CorrelationXDc { get; }

    /// <summary>
    /// Gets the LF-global Y-to-B correlation of the DC. It is always zero.
    /// </summary>
    public int CorrelationBDc { get; }

    /// <summary>
    /// Gets the strategy map, with one byte for each block. Bit zero marks the first block of a transform; bits one through seven
    /// hold the raw strategy.
    /// </summary>
    public Buffer2D<byte> Strategies { get; }

    /// <summary>
    /// Gets the raw AC quantizer of each block, from 1 through 256. Every covered block holds the value of its transform.
    /// </summary>
    public Buffer2D<int> RawQuantField { get; }

    /// <summary>
    /// Gets the Y-to-X correlation factor of each 64x64 tile.
    /// </summary>
    public Buffer2D<sbyte> CorrelationX { get; }

    /// <summary>
    /// Gets the Y-to-B correlation factor of each 64x64 tile.
    /// </summary>
    public Buffer2D<sbyte> CorrelationB { get; }

    /// <summary>
    /// Gets the EPF sharpness of each block, from 0 through 7.
    /// </summary>
    public Buffer2D<byte> Sharpness { get; }

    /// <summary>
    /// Gets the quantized DC image. Row (component * Blocks.Height) + blockY holds one component row, with X = 0, Y = 1 and B = 2.
    /// </summary>
    public Buffer2D<int> Dc { get; }

    /// <summary>
    /// Gets the patch dictionary of the last encoded frame, with its quantized patch frame, or <see langword="null"/> when the frame has
    /// no patches. This instance owns it. The next call to <see cref="Encode"/> replaces it.
    /// </summary>
    public JxlPatchDictionaryEncoder? Patches { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the frame uses the default block context map. Then its LfGlobal field is one bit.
    /// </summary>
    public bool UsesDefaultBlockContextMap { get; private set; }

    /// <summary>
    /// Gets the number of block contexts of <see cref="BlockContextMap"/>.
    /// </summary>
    public int BlockContextCount { get; private set; }

    /// <summary>
    /// Gets the block context map, in the decoder layout: component (Y, X, B), order family, then quantization segment.
    /// </summary>
    public ReadOnlySpan<byte> BlockContextMap => this.blockContextMap;

    /// <summary>
    /// Gets the quantization field thresholds of the block context map. A raw quantizer above a threshold selects the next segment.
    /// </summary>
    public ReadOnlySpan<uint> QuantizationThresholds => this.quantizationThresholds[..this.quantizationThresholdCount];

    /// <summary>
    /// Gets one row of a whole-frame XYB plane.
    /// </summary>
    /// <param name="component">The X, Y or B component index.</param>
    /// <param name="y">The absolute image row, inside the visible height.</param>
    /// <returns>The row, with the padded width. The caller writes the visible samples at their absolute columns.</returns>
    public Span<float> GetColorRow(int component, int y) => this.GetPlane(component).DangerousGetRowSpan(y);

    /// <summary>
    /// Gets one row of a whole-frame linear sRGB plane. Call this only when <see cref="UsesLinearFrame"/> is <see langword="true"/>.
    /// </summary>
    /// <param name="component">The red, green or blue component index.</param>
    /// <param name="y">The absolute image row, inside the visible height.</param>
    /// <returns>
    /// The row, with the frame width. The caller writes the linear sRGB input of the forward XYB at the absolute columns, together
    /// with the row of <see cref="GetColorRow"/>.
    /// </returns>
    public Span<float> GetLinearRow(int component, int y)
    {
        Buffer2D<float> plane = component switch
        {
            0 => this.linearRed!,
            1 => this.linearGreen!,
            _ => this.linearBlue!
        };

        return plane.DangerousGetRowSpan(y);
    }

    /// <summary>
    /// Gets the 64 quantized coefficients that a block holds.
    /// </summary>
    /// <param name="component">The X, Y or B component index.</param>
    /// <param name="blockX">The block column.</param>
    /// <param name="blockY">The block row.</param>
    /// <returns>
    /// Chunk k of a transform that covers W x H blocks from (x, y) is in block (x + (k % W), y + (k / W)). The chunks are in the
    /// coefficient layout of the transform, with the longer axis contiguous. The lowest-frequency positions are zero.
    /// </returns>
    public Span<int> GetCoefficientBlock(int component, int blockX, int blockY)
        => this.coefficients.DangerousGetRowSpan((((component * this.Blocks.Height) + blockY) * this.Blocks.Width) + blockX);

    /// <summary>
    /// Runs the heuristics, then transforms and quantizes every varblock and the DC image.
    /// </summary>
    /// <param name="cancellationToken">The token checked between tiles and block rows.</param>
    /// <remarks>
    /// Call this once, after the caller wrote every visible row of the frame. The XYB planes and the linear sRGB planes do not keep their
    /// samples after this call.
    /// </remarks>
    public void Encode(CancellationToken cancellationToken)
    {
        int blockColumns = this.Blocks.Width;
        int blockRows = this.Blocks.Height;
        int width = this.size.Width;
        int height = this.size.Height;
        ReadOnlySpan<Buffer2D<float>> planes = [this.x, this.y, this.b];
        this.Patches?.Dispose();
        this.Patches = null;

        // Pad by edge replication: the last visible sample fills the rest of each row, and the last visible row fills the rows below.
        foreach (Buffer2D<float> plane in planes)
        {
            for (int row = 0; row < height; row++)
            {
                Span<float> samples = plane.DangerousGetRowSpan(row);
                samples[width..].Fill(samples[width - 1]);
            }

            ReadOnlySpan<float> last = plane.DangerousGetRowSpan(height - 1);
            for (int row = height; row < plane.Height; row++)
            {
                last.CopyTo(plane.DangerousGetRowSpan(row));
            }
        }

        // The matrix scales use the padded frame before inverse Gaborish.
        JxlQuantization.ComputeMatrixScales(this.x, this.y, this.b, this.distance, this.effort, out int xScale, out int bScale);
        this.XQuantizationScale = xScale;
        this.BQuantizationScale = bScale;

        // The initial quantization field uses the frame after the patch subtraction and before inverse Gaborish. Effort 5 and up
        // computes it from the image, together with the per-sample mask of the AC strategy search. Lower efforts use a constant field.
        using Buffer2D<float> quantField = this.allocator.Allocate2D<float>(blockColumns, blockRows);
        Buffer2D<float>? masking = null;

        // The EPF sharpness search (effort 6 and up) compares its reconstructions with the visible frame before the patch subtraction
        // and before inverse Gaborish.
        bool dynamicSharpness = JxlEpfSharpness.UsesDynamicSharpness(this.effort, this.distance, this.EpfIterations);
        Buffer2D<float>? originalX = null;
        Buffer2D<float>? originalY = null;
        Buffer2D<float>? originalB = null;

        // The butteraugli search (effort 8 and up) compares its round trips with the visible frame in linear sRGB, before the patch
        // subtraction. The caller wrote that frame to the linear planes.
        bool quantFieldSearch = this.UsesLinearFrame;
        try
        {
            if (dynamicSharpness)
            {
                originalX = this.allocator.Allocate2D<float>(width, height);
                originalY = this.allocator.Allocate2D<float>(width, height);
                originalB = this.allocator.Allocate2D<float>(width, height);
                ReadOnlySpan<Buffer2D<float>> originals = [originalX, originalY, originalB];
                for (int component = 0; component < 3; component++)
                {
                    for (int row = 0; row < height; row++)
                    {
                        planes[component].DangerousGetRowSpan(row)[..width].CopyTo(originals[component].DangerousGetRowSpan(row));
                    }
                }
            }

            // libjxl finds the patches at effort 7 and up, after the matrix scales. The decoder adds the decoded patch frame, so the
            // frame loses the decoded reference samples, not the original samples.
            if (!this.streaming && JxlPatchDictionaryEncoder.IsEnabled(false, this.effort, this.bitsPerSample))
            {
                bool findDots = JxlDotDetector.IsEnabled(this.effort, this.distance);
                this.Patches = JxlPatchDictionaryEncoder.Find(planes, this.size, true, findDots, this.extraChannelCount, this.allocator, cancellationToken);
                if (this.Patches is JxlPatchDictionaryEncoder patches)
                {
                    patches.QuantizeXyb(this.distance, this.bitsPerSample, this.allocator);
                    patches.Apply(planes, true);
                }
            }

            float quantAc;
            if (JxlAdaptiveQuantization.UsesInitialQuantField(this.effort))
            {
                masking = this.allocator.Allocate2D<float>(this.x.Width, this.x.Height);
                quantAc = JxlAdaptiveQuantization.ComputeInitialQuantField(
                    this.allocator,
                    this.x,
                    this.y,
                    this.b,
                    this.distance,
                    this.UsesGaborish,
                    quantField,
                    masking);
            }
            else
            {
                quantAc = JxlAdaptiveQuantization.FillConstantQuantField(this.distance, quantField);
            }

            float quantDc = JxlAdaptiveQuantization.InitialQuantDc(this.distance);
            JxlAdaptiveQuantization.ComputeGlobalScale(quantDc, quantAc, 0F, out int globalScale, out int dcQuantizer);
            this.GlobalScale = globalScale;
            this.DcQuantizer = dcQuantizer;

            if (this.UsesGaborish)
            {
                JxlGaborishEncoder.Apply(planes, this.allocator, cancellationToken);
            }

            // The default matrices of every family that the effort can choose: family 0 (DCT8) below effort 5,
            // families 0 through 12 with the search. The weight planes come first, then the dequantization planes.
            int familyCount = JxlAcStrategySearch.UsesSearch(this.effort) ? SearchedFamilyCount : 1;
            Span<int> offsets = this.matrixOffsets;
            int matrixLength = 0;
            for (int family = 0; family < familyCount; family++)
            {
                offsets[family] = matrixLength;
                matrixLength += JxlQuantization.GetMatrixLength(family);
            }

            this.matrixLength = matrixLength;
            using IMemoryOwner<float> matrixOwner = this.allocator.Allocate<float>(2 * matrixLength);
            Span<float> matrices = matrixOwner.Memory.Span;
            for (int family = 0; family < familyCount; family++)
            {
                int offset = offsets[family];
                int length = JxlQuantization.GetMatrixLength(family);
                JxlQuantization.GenerateLibraryMatrices(family, matrices.Slice(offset, length), matrices.Slice(matrixLength + offset, length));
            }

            // The workspace holds the X, Y and B coefficients of one transform, one staged pixel plane and the transform scratch.
            using IMemoryOwner<float> workspaceOwner = this.allocator.Allocate<float>((4 * this.maximumArea) + this.scratchLength);
            using IMemoryOwner<int> quantizedOwner = this.allocator.Allocate<int>(3 * this.maximumArea);
            Span<float> workspace = workspaceOwner.Memory.Span;
            Span<float> transformed = workspace[..(3 * this.maximumArea)];
            Span<float> staging = workspace.Slice(3 * this.maximumArea, this.maximumArea);
            Span<float> scratch = workspace.Slice(4 * this.maximumArea, this.scratchLength);

            // The pre-pass runs from effort 7 and the tile search from effort 5. Lower efforts keep the default factors.
            bool tileSearch = JxlChromaFromLumaSearch.UsesTileSearch(this.effort);
            using JxlChromaFromLumaSearch? chromaFromLuma = tileSearch ? new(this.allocator) : null;
            int tileColumns = this.CorrelationX.Width;
            int tileRows = this.CorrelationX.Height;

            // Effort 7 and up computes first factors from DCT8 transforms of the frame after inverse Gaborish.
            // The AC strategy search of each tile uses them.
            if (JxlChromaFromLumaSearch.UsesDct8PrePass(this.effort))
            {
                ReadOnlySpan<float> dct8Weights = matrices[..JxlQuantization.GetMatrixLength(0)];
                for (int tileY = 0; tileY < tileRows; tileY++)
                {
                    Span<sbyte> rowX = this.CorrelationX.DangerousGetRowSpan(tileY);
                    Span<sbyte> rowB = this.CorrelationB.DangerousGetRowSpan(tileY);
                    for (int tileX = 0; tileX < tileColumns; tileX++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        chromaFromLuma!.ComputeDct8Tile(this.x, this.y, this.b, this.GetTile(tileX, tileY), dct8Weights, out rowX[tileX], out rowB[tileX]);
                    }
                }
            }

            // The search reads the per-sample mask of the adaptive field, which exists at the same efforts as the search.
            if (!JxlAcStrategySearch.UsesSearch(this.effort))
            {
                for (int row = 0; row < blockRows; row++)
                {
                    this.Strategies.DangerousGetRowSpan(row).Fill(Dct8FirstBlock);
                }
            }
            else
            {
                using JxlAcStrategySearch search = new(this.allocator, this.distance, this.effort, offsets, matrixLength);
                search.Search(
                    this.x,
                    this.y,
                    this.b,
                    quantField,
                    masking!,
                    this.CorrelationX,
                    this.CorrelationB,
                    this.BaseCorrelationX,
                    this.BaseCorrelationB,
                    1F / this.ColorFactor,
                    matrices,
                    this.Strategies,
                    cancellationToken);
            }

            // Each tile gives its transforms one quantization value and converts the field to raw quantizers. At effort 5 and up,
            // the final chroma-from-luma factors of the tile then come from the chosen transforms and their raw quantizers.
            bool fastSolver = JxlChromaFromLumaSearch.UsesFastSolver(this.effort);
            for (int tileY = 0; tileY < tileRows; tileY++)
            {
                Span<sbyte> rowX = this.CorrelationX.DangerousGetRowSpan(tileY);
                Span<sbyte> rowB = this.CorrelationB.DangerousGetRowSpan(tileY);
                for (int tileX = 0; tileX < tileColumns; tileX++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Rectangle tile = this.GetTile(tileX, tileY);
                    JxlAdaptiveQuantization.AdjustQuantField(this.Strategies, tile, this.distance, quantField);
                    JxlAdaptiveQuantization.ConvertQuantField(quantField, tile, globalScale, this.RawQuantField);
                    if (!tileSearch)
                    {
                        continue;
                    }

                    chromaFromLuma!.BeginTile(tile);
                    for (int blockY = tile.Top; blockY < tile.Bottom; blockY++)
                    {
                        ReadOnlySpan<byte> strategyRow = this.Strategies.DangerousGetRowSpan(blockY);
                        ReadOnlySpan<int> quantRow = this.RawQuantField.DangerousGetRowSpan(blockY);
                        for (int blockX = tile.Left; blockX < tile.Right; blockX++)
                        {
                            byte packed = strategyRow[blockX];
                            if ((packed & 1) == 0)
                            {
                                continue;
                            }

                            byte strategy = (byte)(packed >> 1);
                            int area = CoefficientsPerBlock * JxlCoefficientOrder.StrategyWidths[strategy] * JxlCoefficientOrder.StrategyHeights[strategy];
                            int offset = offsets[JxlQuantization.QuantizationFamilies[strategy]];
                            this.TransformVarblock(strategy, blockX, blockY, transformed[..(3 * area)], staging, scratch);
                            chromaFromLuma!.AddVarblock(strategy, transformed[..(3 * area)], matrices.Slice(offset, 3 * area), globalScale, quantRow[blockX]);
                        }
                    }

                    chromaFromLuma!.EndTile(fastSolver, out rowX[tileX], out rowB[tileX]);
                }
            }

            // Every round trip of the butteraugli search and of the sharpness search overwrites the same DC planes and DC context row.
            // So one set serves all of them.
            bool reconstructs = quantFieldSearch || dynamicSharpness;
            using Buffer2D<float>? reconstructedDcX = reconstructs ? this.allocator.Allocate2D<float>(blockColumns, blockRows) : null;
            using Buffer2D<float>? reconstructedDcY = reconstructs ? this.allocator.Allocate2D<float>(blockColumns, blockRows) : null;
            using Buffer2D<float>? reconstructedDcB = reconstructs ? this.allocator.Allocate2D<float>(blockColumns, blockRows) : null;
            using IMemoryOwner<byte>? dcContextOwner = reconstructs ? this.allocator.Allocate<byte>(blockColumns) : null;
            ReadOnlySpan<Buffer2D<float>> reconstructedDc = [reconstructedDcX!, reconstructedDcY!, reconstructedDcB!];
            Span<byte> dcContexts = dcContextOwner is null ? default : dcContextOwner.Memory.Span[..blockColumns];

            // libjxl refines the field after the transforms and the chroma-from-luma factors are fixed.
            if (quantFieldSearch)
            {
                this.SearchQuantField(
                    [this.linearRed!, this.linearGreen!, this.linearBlue!],
                    quantField,
                    quantDc,
                    matrices,
                    transformed,
                    staging,
                    scratch,
                    quantizedOwner.Memory.Span,
                    reconstructedDc,
                    dcContexts,
                    cancellationToken);

                // The linear planes have no later use, so they return to the pool before the coefficients are computed.
                this.linearRed!.Dispose();
                this.linearGreen!.Dispose();
                this.linearBlue!.Dispose();
                this.linearRed = null;
                this.linearGreen = null;
                this.linearBlue = null;
            }

            // libjxl splits the blocks by order family and raw quantizer at effort 4 and up. It reads the field before the quantization
            // of each varblock can raise it. A found map has at most 5 chroma contexts and the default map has 8, so a found map never
            // equals the default map.
            Span<byte> contextMap = this.blockContextMap;
            this.UsesDefaultBlockContextMap = !JxlCoefficientOrderEncoder.TryFindBlockContextMap(
                this.effort,
                this.distance,
                this.RawQuantField,
                this.Strategies,
                this.allocator,
                this.quantizationThresholds,
                out this.quantizationThresholdCount,
                contextMap,
                out int contextCount);

            if (this.UsesDefaultBlockContextMap)
            {
                JxlAcContexts.DefaultBlockContextMap.CopyTo(contextMap);
                contextCount = JxlConstants.DefaultBlockContextCount;
            }

            this.BlockContextCount = contextCount;

            using Buffer2D<float> dcImage = this.allocator.Allocate2D<float>(blockColumns, 3 * blockRows);
            this.ComputeCoefficients(matrices, transformed, staging, scratch, quantizedOwner.Memory.Span, dcImage, cancellationToken);
            this.QuantizeDc(dcImage);

            // libjxl selects the sharpness after the quantization of the AC and the DC.
            if (dynamicSharpness)
            {
                // Effort 6 and up always computes the per-sample mask, so it is not null here.
                this.Reconstruct(planes, matrices, transformed, staging, scratch, quantizedOwner.Memory.Span, reconstructedDc, dcContexts, cancellationToken);
                this.SearchSharpness([originalX!, originalY!, originalB!], masking!, cancellationToken);
            }
            else
            {
                for (int row = 0; row < blockRows; row++)
                {
                    this.Sharpness.DangerousGetRowSpan(row).Fill(JxlEpfSharpness.DefaultSharpness);
                }
            }
        }
        finally
        {
            masking?.Dispose();
            originalX?.Dispose();
            originalY?.Dispose();
            originalB?.Dispose();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        this.Patches?.Dispose();
        this.x?.Dispose();
        this.y?.Dispose();
        this.b?.Dispose();
        this.linearRed?.Dispose();
        this.linearGreen?.Dispose();
        this.linearBlue?.Dispose();
        this.coefficients?.Dispose();
        this.Strategies?.Dispose();
        this.RawQuantField?.Dispose();
        this.Sharpness?.Dispose();
        this.Dc?.Dispose();
        this.CorrelationX?.Dispose();
        this.CorrelationB?.Dispose();
    }

    /// <summary>
    /// Gets one whole-frame plane.
    /// </summary>
    /// <param name="component">The X, Y or B component index.</param>
    /// <returns>The padded plane.</returns>
    private Buffer2D<float> GetPlane(int component) => component switch
    {
        0 => this.x,
        1 => this.y,
        _ => this.b
    };

    /// <summary>
    /// Gets the blocks of one 64x64 color correlation tile. The tiles at the right and bottom edges can be smaller.
    /// </summary>
    /// <param name="tileX">The tile column.</param>
    /// <param name="tileY">The tile row.</param>
    /// <returns>The tile in block coordinates.</returns>
    private Rectangle GetTile(int tileX, int tileY)
    {
        int blockX = tileX * JxlChromaFromLumaSearch.TileDimension;
        int blockY = tileY * JxlChromaFromLumaSearch.TileDimension;
        return new Rectangle(
            blockX,
            blockY,
            Math.Min(JxlChromaFromLumaSearch.TileDimension, this.Blocks.Width - blockX),
            Math.Min(JxlChromaFromLumaSearch.TileDimension, this.Blocks.Height - blockY));
    }

    /// <summary>
    /// Applies the forward transform of one varblock to the X, Y and B planes.
    /// </summary>
    /// <param name="strategy">The raw strategy.</param>
    /// <param name="blockX">The first block column of the transform.</param>
    /// <param name="blockY">The first block row of the transform.</param>
    /// <param name="coefficients">The three output planes in X, Y, B order, each with 64 values per covered block.</param>
    /// <param name="staging">A plane of the largest transform area, used when an allocator segment divides the source rows.</param>
    /// <param name="scratch">The transform scratch of the largest transform.</param>
    private void TransformVarblock(byte strategy, int blockX, int blockY, Span<float> coefficients, Span<float> staging, Span<float> scratch)
    {
        int width = JxlCoefficientOrder.StrategyWidths[strategy] * BlockDimension;
        int height = JxlCoefficientOrder.StrategyHeights[strategy] * BlockDimension;
        int area = width * height;
        int row = blockY * BlockDimension;
        int column = blockX * BlockDimension;
        for (int component = 0; component < 3; component++)
        {
            // Read the rows in place when they share one allocator segment. Otherwise copy them to the staging plane.
            Buffer2D<float> plane = this.GetPlane(component);
            ReadOnlySpan<float> pixels;
            int stride;
            if (plane.DangerousTryGetPaddedRowSpan(row, (height - 1) * plane.Width, out Span<float> rows))
            {
                pixels = rows[column..];
                stride = plane.Width;
            }
            else
            {
                for (int dy = 0; dy < height; dy++)
                {
                    plane.DangerousGetRowSpan(row + dy).Slice(column, width).CopyTo(staging.Slice(dy * width, width));
                }

                pixels = staging;
                stride = width;
            }

            JxlDct.TransformFromPixels(strategy, pixels, stride, coefficients.Slice(component * area, area), scratch);
        }
    }

    /// <summary>
    /// Transforms and quantizes every varblock, stores the quantized chunks and the final raw quantizers, and computes the DC image.
    /// </summary>
    /// <param name="matrices">The weight planes of every family, then the dequantization planes, at <see cref="matrixOffsets"/>.</param>
    /// <param name="transformed">The X, Y and B coefficients of the largest transform.</param>
    /// <param name="staging">The staged pixel plane of the largest transform.</param>
    /// <param name="scratch">The transform scratch of the largest transform.</param>
    /// <param name="quantized">The X, Y and B quantized values of the largest transform.</param>
    /// <param name="dcImage">The DC image, in the row layout of <see cref="Dc"/>.</param>
    /// <param name="cancellationToken">The token checked before each block row.</param>
    /// <remarks>
    /// <para>
    /// The Y DC comes from the Y coefficients before quantization. Then the quantization replaces the Y coefficients with their
    /// reconstruction and removes the correlated Y part from X and B, at all positions. The X and B DC come from those residuals.
    /// </para>
    /// <para>
    /// The quantization can raise the quantizer of a transform at effort 5 and up. Every covered block stores the final value.
    /// </para>
    /// </remarks>
    private void ComputeCoefficients(
        ReadOnlySpan<float> matrices,
        Span<float> transformed,
        Span<float> staging,
        Span<float> scratch,
        Span<int> quantized,
        Buffer2D<float> dcImage,
        CancellationToken cancellationToken)
    {
        int blockRows = this.Blocks.Height;
        ReadOnlySpan<int> offsets = this.matrixOffsets;
        float colorScale = 1F / this.ColorFactor;

        // Each matrix scale code above two multiplies the weights of its channel by 1.25.
        Vector2 matrixMultipliers = new(MathF.Pow(1.25F, this.XQuantizationScale - 2F), MathF.Pow(1.25F, this.BQuantizationScale - 2F));
        for (int blockY = 0; blockY < blockRows; blockY++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadOnlySpan<byte> strategyRow = this.Strategies.DangerousGetRowSpan(blockY);
            ReadOnlySpan<int> quantRow = this.RawQuantField.DangerousGetRowSpan(blockY);
            ReadOnlySpan<sbyte> correlationRowX = this.CorrelationX.DangerousGetRowSpan(blockY / JxlChromaFromLumaSearch.TileDimension);
            ReadOnlySpan<sbyte> correlationRowB = this.CorrelationB.DangerousGetRowSpan(blockY / JxlChromaFromLumaSearch.TileDimension);
            for (int blockX = 0; blockX < strategyRow.Length; blockX++)
            {
                byte packed = strategyRow[blockX];
                if ((packed & 1) == 0)
                {
                    continue;
                }

                byte strategy = (byte)(packed >> 1);
                int coveredX = JxlCoefficientOrder.StrategyWidths[strategy];
                int coveredY = JxlCoefficientOrder.StrategyHeights[strategy];
                int area = CoefficientsPerBlock * coveredX * coveredY;
                Span<float> block = transformed[..(3 * area)];
                Span<int> values = quantized[..(3 * area)];
                this.TransformVarblock(strategy, blockX, blockY, block, staging, scratch);
                JxlDct.ExtractLowFrequencies(strategy, block.Slice(area, area), dcImage.GetRegion(blockX, blockRows + blockY, coveredX, coveredY), scratch);

                int offset = offsets[JxlQuantization.QuantizationFamilies[strategy]];
                int tileX = blockX / JxlChromaFromLumaSearch.TileDimension;
                Vector2 correlation = new(
                    this.BaseCorrelationX + (correlationRowX[tileX] * colorScale),
                    this.BaseCorrelationB + (correlationRowB[tileX] * colorScale));

                int quantizer = quantRow[blockX];
                JxlAdaptiveQuantization.QuantizeVarblock(
                    this.effort,
                    strategy,
                    block,
                    matrices.Slice(offset, 3 * area),
                    matrices.Slice(this.matrixLength + offset + area, area),
                    this.GlobalScale,
                    matrixMultipliers,
                    correlation,
                    ref quantizer,
                    values);

                JxlDct.ExtractLowFrequencies(strategy, block[..area], dcImage.GetRegion(blockX, blockY, coveredX, coveredY), scratch);
                Buffer2DRegion<float> dcB = dcImage.GetRegion(blockX, (2 * blockRows) + blockY, coveredX, coveredY);
                JxlDct.ExtractLowFrequencies(strategy, block.Slice(2 * area, area), dcB, scratch);

                // The DC image codes the lowest frequencies. Their forward weights are zero, so their quantized values are already zero.
                // Chunk k of 64 values goes to the covered block (k % W, k / W), as the decoder reads it.
                for (int component = 0; component < 3; component++)
                {
                    Span<int> plane = values.Slice(component * area, area);
                    for (int chunk = 0; chunk < coveredX * coveredY; chunk++)
                    {
                        plane.Slice(chunk * CoefficientsPerBlock, CoefficientsPerBlock)
                            .CopyTo(this.GetCoefficientBlock(component, blockX + (chunk % coveredX), blockY + (chunk / coveredX)));
                    }
                }

                for (int dy = 0; dy < coveredY; dy++)
                {
                    this.RawQuantField.DangerousGetRowSpan(blockY + dy).Slice(blockX, coveredX).Fill(quantizer);
                }
            }
        }
    }

    /// <summary>
    /// Reconstructs the frame from the quantized DC and AC values into X, Y and B planes, as the decoder does before restoration.
    /// </summary>
    /// <param name="planes">The X, Y and B output planes, padded to whole blocks.</param>
    /// <param name="matrices">The weight planes of every family, then the dequantization planes, at <see cref="matrixOffsets"/>.</param>
    /// <param name="coefficients">The X, Y and B dequantized coefficients of the largest transform.</param>
    /// <param name="spatial">One spatial plane of the largest transform, used when an allocator segment divides the output rows.</param>
    /// <param name="scratch">The transform scratch of the largest transform.</param>
    /// <param name="quantized">The X, Y and B quantized values of the largest transform.</param>
    /// <param name="dcPlanes">
    /// The X, Y and B DC planes, with one value for each block. This method overwrites them with the dequantized and smoothed DC.
    /// </param>
    /// <param name="dcContexts">The DC context row, with one value for each block column. This method overwrites it.</param>
    /// <param name="cancellationToken">The token checked before each block row.</param>
    /// <remarks>
    /// <para>
    /// libjxl decodes the quantized values of the encoder with the decoder code for its round trips. This method calls the same decoder
    /// operations: <see cref="JxlVarDctDecoder.DequantizeDcRow"/>, <see cref="JxlVarDctDecoder.SmoothDc444"/>,
    /// <see cref="JxlVarDctDecoder.DequantizeAcBlock{TCoefficient}"/> and <see cref="JxlDct.Transform"/>.
    /// </para>
    /// <para>
    /// The output planes then hold the reconstruction of every padded block. The decoder fills a single-block transform without AC
    /// with its DC value. This method does the same, so the result is the decoder result.
    /// </para>
    /// </remarks>
    private void Reconstruct(
        ReadOnlySpan<Buffer2D<float>> planes,
        ReadOnlySpan<float> matrices,
        Span<float> coefficients,
        Span<float> spatial,
        Span<float> scratch,
        Span<int> quantized,
        ReadOnlySpan<Buffer2D<float>> dcPlanes,
        Span<byte> dcContexts,
        CancellationToken cancellationToken)
    {
        int blockColumns = this.Blocks.Width;
        int blockRows = this.Blocks.Height;
        ReadOnlySpan<int> offsets = this.matrixOffsets;
        float colorScale = 1F / this.ColorFactor;
        float inverseGlobalScale = GlobalScaleDenominator / this.GlobalScale;

        // The DC planes hold one dequantized and smoothed value for each block, as the decoder computes them. The frame has
        // no DC thresholds, so every DC context is zero. Every round overwrites all values, so the caller can reuse the planes.
        Vector3 dcMultipliers = JxlQuantization.DefaultDcFactors * (inverseGlobalScale / this.DcQuantizer);
        Vector3 dcFactors = dcMultipliers * (1F / (1 << this.DcPrecision));
        float dcCorrelationX = this.BaseCorrelationX + (this.CorrelationXDc * colorScale);
        float dcCorrelationB = this.BaseCorrelationB + (this.CorrelationBDc * colorScale);
        for (int row = 0; row < blockRows; row++)
        {
            JxlVarDctDecoder.DequantizeDcRow(
                this.Dc.DangerousGetRowSpan(row),
                this.Dc.DangerousGetRowSpan(blockRows + row),
                this.Dc.DangerousGetRowSpan((2 * blockRows) + row),
                dcPlanes[0].DangerousGetRowSpan(row),
                dcPlanes[1].DangerousGetRowSpan(row),
                dcPlanes[2].DangerousGetRowSpan(row),
                dcContexts,
                dcFactors,
                dcCorrelationX,
                dcCorrelationB,
                default,
                default,
                default);
        }

        JxlVarDctDecoder.SmoothDc444(
            dcPlanes[0].GetRegion(),
            dcPlanes[1].GetRegion(),
            dcPlanes[2].GetRegion(),
            dcMultipliers,
            this.allocator,
            cancellationToken);

        // Each matrix scale code above two divides the dequantization of its channel by 1.25, as in the decoder.
        Vector3 matrixScale = new(MathF.Pow(.8F, this.XQuantizationScale - 2), 1F, MathF.Pow(.8F, this.BQuantizationScale - 2));
        Vector4 bias = JxlQuantization.DefaultBias;
        for (int blockY = 0; blockY < blockRows; blockY++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadOnlySpan<byte> strategyRow = this.Strategies.DangerousGetRowSpan(blockY);
            ReadOnlySpan<int> quantRow = this.RawQuantField.DangerousGetRowSpan(blockY);
            ReadOnlySpan<sbyte> correlationRowX = this.CorrelationX.DangerousGetRowSpan(blockY / JxlChromaFromLumaSearch.TileDimension);
            ReadOnlySpan<sbyte> correlationRowB = this.CorrelationB.DangerousGetRowSpan(blockY / JxlChromaFromLumaSearch.TileDimension);
            for (int blockX = 0; blockX < blockColumns; blockX++)
            {
                byte packed = strategyRow[blockX];
                if ((packed & 1) == 0)
                {
                    continue;
                }

                byte strategy = (byte)(packed >> 1);
                int coveredX = JxlCoefficientOrder.StrategyWidths[strategy];
                int coveredY = JxlCoefficientOrder.StrategyHeights[strategy];
                int area = CoefficientsPerBlock * coveredX * coveredY;

                // Gather the chunks of the transform into one contiguous plane for each component, as the decoder stores them.
                // A component has AC when one of its values is not zero. The lowest frequencies are always zero.
                int hasAc = 0;
                for (int component = 0; component < 3; component++)
                {
                    Span<int> plane = quantized.Slice(component * area, area);
                    for (int chunk = 0; chunk < coveredX * coveredY; chunk++)
                    {
                        this.GetCoefficientBlock(component, blockX + (chunk % coveredX), blockY + (chunk / coveredX))
                            .CopyTo(plane.Slice(chunk * CoefficientsPerBlock, CoefficientsPerBlock));
                    }

                    hasAc |= plane.ContainsAnyExcept(0) ? 1 << component : 0;
                }

                int tileX = blockX / JxlChromaFromLumaSearch.TileDimension;
                Vector2 correlation = new(
                    this.BaseCorrelationX + (correlationRowX[tileX] * colorScale),
                    this.BaseCorrelationB + (correlationRowB[tileX] * colorScale));

                // The decoder rule selects the components that reconstruct to one constant DC value.
                int dcOnly = JxlVarDctDecoder.GetDcOnlyComponents(area, hasAc, correlation);

                if (dcOnly != 7)
                {
                    int offset = this.matrixLength + offsets[JxlQuantization.QuantizationFamilies[strategy]];
                    JxlVarDctDecoder.DequantizeAcBlock<int>(
                        quantized[..area],
                        quantized.Slice(area, area),
                        quantized.Slice(2 * area, area),
                        matrices.Slice(offset, 3 * area),
                        coefficients,
                        matrixScale * (inverseGlobalScale / quantRow[blockX]),
                        correlation,
                        bias);
                }

                int width = coveredX * BlockDimension;
                int height = coveredY * BlockDimension;
                int top = blockY * BlockDimension;
                int left = blockX * BlockDimension;
                for (int component = 0; component < 3; component++)
                {
                    Buffer2D<float> plane = planes[component];
                    Buffer2DRegion<float> dc = dcPlanes[component].GetRegion(blockX, blockY, coveredX, coveredY);
                    if ((dcOnly & (1 << component)) != 0)
                    {
                        float value = dc.DangerousGetRowSpan(0)[0];
                        for (int row = 0; row < BlockDimension; row++)
                        {
                            plane.DangerousGetRowSpan(top + row).Slice(left, BlockDimension).Fill(value);
                        }

                        continue;
                    }

                    // Write the rows in place when they share one allocator segment. Otherwise transform into the spatial plane
                    // and copy its rows.
                    Span<float> values = coefficients.Slice(component * area, area);
                    if (plane.DangerousTryGetPaddedRowSpan(top, (height - 1) * plane.Width, out Span<float> rows))
                    {
                        JxlDct.Transform(strategy, values, dc, rows[left..], plane.Width, scratch);
                        continue;
                    }

                    JxlDct.Transform(strategy, values, dc, spatial[..area], width, scratch);
                    for (int row = 0; row < height; row++)
                    {
                        spatial.Slice(row * width, width).CopyTo(plane.DangerousGetRowSpan(top + row).Slice(left, width));
                    }
                }
            }
        }
    }

    /// <summary>
    /// Refines the quantization field with the butteraugli distances of round trips of the frame. Then sets the raw field,
    /// the global scale and the DC quantizer from the refined field.
    /// </summary>
    /// <param name="linear">
    /// The visible red, green and blue planes of the frame in linear sRGB, before the forward XYB. The method uses them as the reference,
    /// then overwrites them.
    /// </param>
    /// <param name="quantField">The quantization field after the tile adjustment. On return, it holds the refined field.</param>
    /// <param name="quantDc">The DC quantizer target.</param>
    /// <param name="matrices">The weight planes of every family, then the dequantization planes, at <see cref="matrixOffsets"/>.</param>
    /// <param name="coefficients">The X, Y and B coefficients of the largest transform.</param>
    /// <param name="staging">The staged pixel plane of the largest transform.</param>
    /// <param name="scratch">The transform scratch of the largest transform.</param>
    /// <param name="quantized">The X, Y and B quantized values of the largest transform.</param>
    /// <param name="dcPlanes">The X, Y and B DC planes of <see cref="Reconstruct"/>, with one value for each block.</param>
    /// <param name="dcContexts">The DC context row of <see cref="Reconstruct"/>, with one value for each block column.</param>
    /// <param name="cancellationToken">The token checked between rows and filter passes.</param>
    /// <remarks>
    /// <para>
    /// This follows the butteraugli quantization search of libjxl. Each round sets the raw field from the field, quantizes the frame,
    /// reconstructs it, and applies the decoder restoration with the default EPF sharpness. The butteraugli map of the visible frame
    /// then gives one distance for each transform. <see cref="JxlAdaptiveQuantization.RefineQuantField"/> raises the field where that
    /// distance is above the target, and in the first two rounds lowers it where the distance is below.
    /// </para>
    /// <para>
    /// After the last refinement, libjxl also makes a round trip and a comparison, but it uses them only for statistics.
    /// This method does not do them, so the result is the same.
    /// </para>
    /// </remarks>
    private void SearchQuantField(
        ReadOnlySpan<Buffer2D<float>> linear,
        Buffer2D<float> quantField,
        float quantDc,
        ReadOnlySpan<float> matrices,
        Span<float> coefficients,
        Span<float> staging,
        Span<float> scratch,
        Span<int> quantized,
        ReadOnlySpan<Buffer2D<float>> dcPlanes,
        Span<byte> dcContexts,
        CancellationToken cancellationToken)
    {
        int blockColumns = this.Blocks.Width;
        int blockRows = this.Blocks.Height;
        using JxlButteraugliComparator comparator = new(this.allocator, linear[0], linear[1], linear[2], this.butteraugliParameters);

        // The whole-frame adjustment repeats the adjustment of each tile, as in libjxl. The adjusted field limits the refinement.
        JxlAdaptiveQuantization.AdjustQuantField(this.Strategies, quantField.Bounds, this.distance, quantField);
        using Buffer2D<float> initialQuantField = this.allocator.Allocate2D<float>(blockColumns, blockRows);
        for (int row = 0; row < blockRows; row++)
        {
            quantField.DangerousGetRowSpan(row).CopyTo(initialQuantField.DangerousGetRowSpan(row));
        }

        JxlAdaptiveQuantization.GetQuantFieldBounds(initialQuantField, out float lower, out float upper);

        using Buffer2D<float> reconstructedX = this.allocator.Allocate2D<float>(this.x.Width, this.x.Height);
        using Buffer2D<float> reconstructedY = this.allocator.Allocate2D<float>(this.x.Width, this.x.Height);
        using Buffer2D<float> reconstructedB = this.allocator.Allocate2D<float>(this.x.Width, this.x.Height);
        using Buffer2D<float> dcImage = this.allocator.Allocate2D<float>(blockColumns, 3 * blockRows);
        using Buffer2D<float> distanceMap = this.allocator.Allocate2D<float>(this.size.Width, this.size.Height);
        using Buffer2D<float> tileDistanceMap = this.allocator.Allocate2D<float>(blockColumns, blockRows);
        using IMemoryOwner<float> medianOwner = this.allocator.Allocate<float>(blockColumns * blockRows);
        ReadOnlySpan<Buffer2D<float>> reconstructed = [reconstructedX, reconstructedY, reconstructedB];
        JxlRestorationFilter filter = JxlRestorationFilter.Create(this.UsesGaborish, this.EpfIterations);

        // libjxl fills the EPF sharpness with the default value before the search. The restoration of each round uses it.
        for (int row = 0; row < blockRows; row++)
        {
            this.Sharpness.DangerousGetRowSpan(row).Fill(JxlEpfSharpness.DefaultSharpness);
        }

        int iterations = JxlAdaptiveQuantization.GetButteraugliIterations(this.effort);
        for (int iteration = 0; ; iteration++)
        {
            JxlAdaptiveQuantization.SetQuantField(medianOwner.Memory.Span, quantField, quantDc, this.RawQuantField, out int globalScale, out int dcQuantizer);
            this.GlobalScale = globalScale;
            this.DcQuantizer = dcQuantizer;
            if (iteration == iterations)
            {
                break;
            }

            // The quantization can raise the raw quantizers. The decoder restoration reads the raised values, as in libjxl.
            this.ComputeCoefficients(matrices, coefficients, staging, scratch, quantized, dcImage, cancellationToken);
            this.QuantizeDc(dcImage);
            this.Reconstruct(reconstructed, matrices, coefficients, staging, scratch, quantized, dcPlanes, dcContexts, cancellationToken);

            JxlVarDctDecoder.VarDctSigmaSource sigma = new(
                filter,
                this.Strategies.GetRegion(),
                this.RawQuantField.GetRegion(),
                this.Sharpness.GetRegion(),
                this.GlobalScale);

            // libjxl makes these round trips before the frame header gets the patch flag, so they do not add the patches.
            JxlRestoration.Apply(reconstructed, this.size, filter, sigma, this.allocator, cancellationToken);
            this.ConvertToLinear(reconstructed, linear);
            comparator.Compare(linear[0], linear[1], linear[2], distanceMap);
            JxlAdaptiveQuantization.ComputeTileDistanceMap(distanceMap, this.Strategies, tileDistanceMap);
            JxlAdaptiveQuantization.RefineQuantField(iteration, this.distance, this.GlobalScale, lower, upper, initialQuantField, tileDistanceMap, quantField);
        }
    }

    /// <summary>
    /// Converts the visible area of X, Y and B planes to linear sRGB with the inverse XYB of the decoder.
    /// </summary>
    /// <param name="xyb">The X, Y and B planes, at least as large as the frame.</param>
    /// <param name="linear">The red, green and blue output planes, with the frame size.</param>
    private void ConvertToLinear(ReadOnlySpan<Buffer2D<float>> xyb, ReadOnlySpan<Buffer2D<float>> linear)
    {
        int width = this.size.Width;
        for (int row = 0; row < this.size.Height; row++)
        {
            Span<float> red = linear[0].DangerousGetRowSpan(row);
            Span<float> green = linear[1].DangerousGetRowSpan(row);
            Span<float> blue = linear[2].DangerousGetRowSpan(row);
            xyb[0].DangerousGetRowSpan(row)[..width].CopyTo(red);
            xyb[1].DangerousGetRowSpan(row)[..width].CopyTo(green);
            xyb[2].DangerousGetRowSpan(row)[..width].CopyTo(blue);
            JxlColorConverterBase.ConvertInPlace(red, green, blue, this.inverseXyb);
        }
    }

    /// <summary>
    /// Selects the EPF sharpness of each block from the restored reconstruction with each sharpness candidate.
    /// </summary>
    /// <param name="original">The visible X, Y and B planes before inverse Gaborish.</param>
    /// <param name="masking">The per-sample mask of the initial quantization field.</param>
    /// <param name="cancellationToken">The token checked between rows and filter passes.</param>
    /// <remarks>
    /// <para>
    /// This follows the EPF sharpness search of libjxl. For each candidate, every block gets the candidate sharpness, and the decoder
    /// restoration (Gaborish and EPF) runs on a copy of the reconstruction from <see cref="Reconstruct"/>. The last candidate
    /// uses the reconstruction planes directly. <see cref="JxlEpfSharpness"/> then computes the block errors and selects
    /// the sharpness.
    /// </para>
    /// </remarks>
    private void SearchSharpness(ReadOnlySpan<Buffer2D<float>> original, Buffer2D<float> masking, CancellationToken cancellationToken)
    {
        int blockColumns = this.Blocks.Width;
        int blockRows = this.Blocks.Height;
        int width = this.size.Width;
        int height = this.size.Height;
        ReadOnlySpan<byte> candidates = JxlEpfSharpness.GetCandidates(this.distance);
        JxlRestorationFilter filter = JxlRestorationFilter.Create(this.UsesGaborish, this.EpfIterations);
        ReadOnlySpan<Buffer2D<float>> reconstructed = [this.x, this.y, this.b];
        using Buffer2D<float> restoredX = this.allocator.Allocate2D<float>(width, height);
        using Buffer2D<float> restoredY = this.allocator.Allocate2D<float>(width, height);
        using Buffer2D<float> restoredB = this.allocator.Allocate2D<float>(width, height);
        ReadOnlySpan<Buffer2D<float>> restored = [restoredX, restoredY, restoredB];

        InlineArray4<Buffer2D<float>> errorStorage = default;
        Span<Buffer2D<float>> errors = errorStorage;
        try
        {
            for (int i = 0; i < candidates.Length; i++)
            {
                for (int row = 0; row < blockRows; row++)
                {
                    this.Sharpness.DangerousGetRowSpan(row).Fill(candidates[i]);
                }

                ReadOnlySpan<Buffer2D<float>> channels = reconstructed;
                if (i < candidates.Length - 1)
                {
                    for (int component = 0; component < 3; component++)
                    {
                        for (int row = 0; row < height; row++)
                        {
                            reconstructed[component].DangerousGetRowSpan(row)[..width].CopyTo(restored[component].DangerousGetRowSpan(row));
                        }
                    }

                    channels = restored;
                }

                JxlVarDctDecoder.VarDctSigmaSource sigma = new(
                    filter,
                    this.Strategies.GetRegion(),
                    this.RawQuantField.GetRegion(),
                    this.Sharpness.GetRegion(),
                    this.GlobalScale);

                // The libjxl sharpness search reconstructs with the patch flag set, so it adds the patches after the restoration.
                JxlRestoration.Apply(channels, this.size, filter, sigma, this.allocator, cancellationToken);
                this.Patches?.Apply(channels, false);
                errors[i] = this.allocator.Allocate2D<float>(blockColumns, blockRows);
                JxlEpfSharpness.ComputeBlockErrors(original, channels, masking, this.size, errors[i], this.allocator);
            }

            JxlEpfSharpness.SelectSharpness(errors[..candidates.Length], candidates, this.distance, this.Sharpness);
        }
        finally
        {
            foreach (Buffer2D<float>? error in errors)
            {
                error?.Dispose();
            }
        }
    }

    /// <summary>
    /// Quantizes the DC image of each DC group into <see cref="Dc"/>, in Y, X, B order.
    /// </summary>
    /// <param name="dcImage">The DC image, in the row layout of <see cref="Dc"/>.</param>
    /// <remarks>
    /// <para>
    /// The X and B values first lose the correlated part of the quantized Y value, with the DC correlations of the LF-global section.
    /// </para>
    /// <para>
    /// At effort 4 and up, the quantization has one extra bit of precision and follows the weighted predictor of each channel and
    /// DC group: a residual inside the dead zone of 0.62 becomes zero, and a residual with a magnitude above two is rounded to an even
    /// value. The predictor uses the default header and starts again for each channel of each group, as the decoder does.
    /// Lower efforts round each scaled value.
    /// </para>
    /// </remarks>
    private void QuantizeDc(Buffer2D<float> dcImage)
    {
        int blockColumns = this.Blocks.Width;
        int blockRows = this.Blocks.Height;
        int groupDimension = JxlEncoderCore.GroupDimension;
        bool nonlinear = this.DcPrecision != 0;
        float multiplier = 1 << this.DcPrecision;
        Vector3 dcFactors = JxlQuantization.DefaultDcFactors;

        // The steps keep the single-precision rounding of the reference arithmetic: the global scale and its inverse are
        // rounded from double precision, and the other products and quotients use single precision.
        float globalScale = (float)(this.GlobalScale * (1D / 65536D));
        float inverseQuantDc = (float)(65536D / this.GlobalScale) / this.DcQuantizer;
        float lumaStep = inverseQuantDc * dcFactors.Y / multiplier;
        float dcScale = globalScale * this.DcQuantizer;

        using IMemoryOwner<int>? errorOwner = nonlinear
            ? this.allocator.Allocate<int>(JxlWeightedPredictor.GetStorageLength(Math.Min(blockColumns, groupDimension)))
            : null;

        Span<int> errors = errorOwner is null ? default : errorOwner.Memory.Span;
        for (int groupY = 0; groupY < blockRows; groupY += groupDimension)
        {
            int height = Math.Min(groupDimension, blockRows - groupY);
            for (int groupX = 0; groupX < blockColumns; groupX += groupDimension)
            {
                int width = Math.Min(groupDimension, blockColumns - groupX);
                for (int step = 0; step < 3; step++)
                {
                    int component = step == 0 ? 1 : step == 1 ? 0 : 2;
                    float factor = component == 0 ? dcFactors.X : component == 1 ? dcFactors.Y : dcFactors.Z;
                    float inverseStep = (1F / factor) * dcScale * multiplier;
                    float correlation = component == 0 ? this.BaseCorrelationX : this.BaseCorrelationB;
                    float lumaFactor = lumaStep * correlation;
                    JxlWeightedPredictor predictor = JxlWeightedPredictor.Create(0);
                    if (nonlinear)
                    {
                        predictor.Reset(errors, width);
                    }

                    for (int y = 0; y < height; y++)
                    {
                        int row = (component * blockRows) + groupY + y;
                        ReadOnlySpan<float> source = dcImage.DangerousGetRowSpan(row).Slice(groupX, width);
                        ReadOnlySpan<int> luma = this.Dc.DangerousGetRowSpan(blockRows + groupY + y).Slice(groupX, width);
                        Span<int> output = this.Dc.DangerousGetRowSpan(row).Slice(groupX, width);
                        ReadOnlySpan<int> top = y > 0 ? this.Dc.DangerousGetRowSpan(row - 1).Slice(groupX, width) : default;
                        ReadOnlySpan<int> topTop = y > 1 ? this.Dc.DangerousGetRowSpan(row - 2).Slice(groupX, width) : default;
                        for (int x = 0; x < width; x++)
                        {
                            float value = source[x];
                            if (component != 1)
                            {
                                value -= luma[x] * lumaFactor;
                            }

                            float scaled = value * inverseStep;
                            if (!nonlinear)
                            {
                                output[x] = (int)MathF.Round(scaled, MidpointRounding.AwayFromZero);
                                continue;
                            }

                            // The prediction reads only the quantized values left of x in the output row.
                            long guess = JxlModularProperties.PredictWeighted(ref predictor, errors, output, top, topTop, x, y, out _);

                            float residual = scaled - guess;
                            if (residual > -DcDeadZone && residual < DcDeadZone)
                            {
                                residual = 0F;
                            }

                            // Large residuals keep only even values. This halves the residual alphabet where precision matters less.
                            int rounded = (int)MathF.Round(residual, MidpointRounding.AwayFromZero);
                            if (rounded > 2 || rounded < -2)
                            {
                                rounded = (int)(MathF.Round(residual * .5F, MidpointRounding.AwayFromZero) * 2F);
                            }

                            output[x] = (int)(rounded + guess);
                            predictor.Update(errors, x, y, output[x]);
                        }
                    }
                }
            }
        }
    }
}
