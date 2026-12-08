// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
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
/// raw strategy in bits one to seven.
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
    /// The number of quantization matrix families that the AC strategy search can choose: from DCT8 to DCT64X32.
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
    /// The lowest effort that downsamples a resampled frame with the iterative method. Lower efforts use the sharper method.
    /// </summary>
    private const int IterativeDownsamplingEffort = 10;

    /// <summary>
    /// The allocator of all planes and workspaces.
    /// </summary>
    private readonly MemoryAllocator allocator;

    /// <summary>
    /// The coded frame size: the image size divided by <see cref="resampling"/>, rounded up.
    /// </summary>
    private readonly Size size;

    /// <summary>
    /// The image size. The caller writes the XYB rows, the linear sRGB rows and the alpha rows at this size.
    /// </summary>
    private readonly Size imageSize;

    /// <summary>
    /// The factor by which the decoder upsamples the frame: 1, or 2 when the encoder downsamples the image.
    /// </summary>
    private readonly int resampling;

    /// <summary>
    /// The positive perceptual distance of the coded frame.
    /// </summary>
    private readonly float distance;

    /// <summary>
    /// The perceptual distance of the image. It is <see cref="distance"/> when <see cref="resampling"/> is 1. Otherwise the coded
    /// frame uses a lower distance, but the X matrix scale and the butteraugli search keep this distance.
    /// </summary>
    private readonly float originalDistance;

    /// <summary>
    /// The encoder effort, from 1 to 10.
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
    /// Whether the frame can have patches. A resampled frame with an extra channel that the decoder upsamples by more than the color
    /// cannot have them.
    /// </summary>
    private readonly bool allowsPatches;

    /// <summary>
    /// The group size shift of the LF frame header. Only a frame without <see cref="Dc"/> has an LF frame.
    /// </summary>
    private readonly int lfGroupSizeShift;

    /// <summary>
    /// The coefficient count of the largest transform that the effort can choose.
    /// </summary>
    private readonly int maximumArea;

    /// <summary>
    /// The transform scratch length of the largest transform that the effort can choose.
    /// </summary>
    private readonly int scratchLength;

    /// <summary>
    /// The sample row count of the tallest transform that the effort can choose. The transforms of one block row read or write at
    /// most this many rows from the first row of the block row.
    /// </summary>
    private readonly int transformRows;

    /// <summary>
    /// The inverse XYB of the frame, which gives linear sRGB for the butteraugli comparison.
    /// </summary>
    private readonly Xyb.InverseOperator inverseXyb;

    /// <summary>
    /// The settings of the butteraugli comparison of the quantization field search.
    /// </summary>
    private readonly JxlButteraugliParameters butteraugliParameters;

    /// <summary>
    /// The whole-frame X plane, padded to whole blocks. Until <see cref="Encode"/> downsamples it, it has the image size.
    /// </summary>
    private Buffer2D<float> x;

    /// <summary>
    /// The whole-frame Y plane, with the layout of <see cref="x"/>.
    /// </summary>
    private Buffer2D<float> y;

    /// <summary>
    /// The whole-frame B plane, with the layout of <see cref="x"/>.
    /// </summary>
    private Buffer2D<float> b;

    /// <summary>
    /// The whole-image alpha plane, or <see langword="null"/> when the frame does not smooth the colors of invisible samples. The caller
    /// writes the alpha rows here. <see cref="Encode"/> disposes it after the smoothing.
    /// </summary>
    private Buffer2D<float>? alpha;

    /// <summary>
    /// The whole-frame linear sRGB red plane, with the frame size, or <see langword="null"/> when the frame has no butteraugli search.
    /// The caller writes the input of the forward XYB here. The search uses it as the reference, then overwrites it. <see cref="Encode"/>
    /// disposes it after the search. <see cref="Dispose"/> disposes it if <see cref="Encode"/> did not do so.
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
    /// <param name="size">The validated image size.</param>
    /// <param name="resampling">The factor by which the decoder upsamples the frame: 1 or 2.</param>
    /// <param name="distance">The perceptual distance of the coded frame, at least 0.05.</param>
    /// <param name="originalDistance">The perceptual distance of the image. With a resampling of 1, it is <paramref name="distance"/>.</param>
    /// <param name="effort">The encoder effort, from 1 to 10.</param>
    /// <param name="bitsPerSample">The image bit depth.</param>
    /// <param name="extraChannelCount">The number of extra channels of the image.</param>
    /// <param name="streaming">Whether libjxl encodes this frame in its streaming mode.</param>
    /// <param name="allowsPatches">Whether the frame can have patches.</param>
    /// <param name="usesLfFrame">Whether the frame reads its DC from an LF frame, as a progressive frame does.</param>
    /// <param name="lfGroupSizeShift">The group size shift of the LF frame header. It is not used without an LF frame.</param>
    /// <param name="smoothsInvisible">
    /// Whether the encoder replaces the colors of the samples with zero alpha with the mean of their neighbors. The caller then writes
    /// the alpha rows.
    /// </param>
    /// <param name="xybTransform">The XYB transform of the frame samples.</param>
    /// <param name="butteraugliParameters">The settings of the butteraugli comparison of the quantization field search.</param>
    public JxlVarDctEncoder(
        MemoryAllocator allocator,
        Size size,
        int resampling,
        float distance,
        float originalDistance,
        int effort,
        int bitsPerSample,
        int extraChannelCount,
        bool streaming,
        bool allowsPatches,
        bool usesLfFrame,
        int lfGroupSizeShift,
        bool smoothsInvisible,
        XybTransform xybTransform,
        JxlButteraugliParameters butteraugliParameters)
    {
        this.allocator = allocator;
        this.imageSize = size;
        this.resampling = resampling;
        this.size = new Size(((size.Width - 1) / resampling) + 1, ((size.Height - 1) / resampling) + 1);
        this.distance = distance;
        this.originalDistance = originalDistance;
        this.effort = effort;
        this.bitsPerSample = bitsPerSample;
        this.extraChannelCount = extraChannelCount;
        this.streaming = streaming;
        this.allowsPatches = allowsPatches;
        this.lfGroupSizeShift = lfGroupSizeShift;
        this.inverseXyb = new Xyb.InverseOperator(xybTransform, KnownRgbWorkingSpaces.SRgb, false);
        this.butteraugliParameters = butteraugliParameters;
        this.Blocks = new Size(((this.size.Width - 1) / BlockDimension) + 1, ((this.size.Height - 1) / BlockDimension) + 1);
        this.UsesGaborish = JxlGaborishEncoder.IsEnabled(effort, distance);
        this.EpfIterations = JxlEpfSharpness.GetIterations(distance);

        // A frame with an LF frame has no DC streams, so it has no extra DC precision.
        this.DcPrecision = !usesLfFrame && effort >= NonlinearDcEffort ? 1 : 0;

        // The streaming mode has no butteraugli search. A downsampled frame uses the search only at an image distance of more than
        // four times the resampling. At lower distances, the search makes the frame larger for little gain.
        this.UsesLinearFrame = !streaming && JxlAdaptiveQuantization.UsesButteraugliSearch(effort)
            && (resampling == 1 || originalDistance > 4F * resampling);

        // Below effort 5, every transform is DCT8. The search can choose transforms up to DCT64X64.
        bool search = JxlAcStrategySearch.UsesSearch(effort);
        byte largest = search ? LargestSearchedStrategy : (byte)0;
        this.maximumArea = CoefficientsPerBlock * JxlCoefficientOrder.StrategyWidths[largest] * JxlCoefficientOrder.StrategyHeights[largest];
        this.scratchLength = JxlDct.GetScratchLength(largest);
        this.transformRows = BlockDimension * JxlCoefficientOrder.StrategyHeights[largest];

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
            // The caller writes the image rows. With resampling, Encode replaces these planes with the downsampled planes.
            int imageWidth = (((size.Width - 1) / BlockDimension) + 1) * BlockDimension;
            int imageHeight = (((size.Height - 1) / BlockDimension) + 1) * BlockDimension;
            this.x = allocator.Allocate2D<float>(imageWidth, imageHeight);
            this.y = allocator.Allocate2D<float>(imageWidth, imageHeight);
            this.b = allocator.Allocate2D<float>(imageWidth, imageHeight);
            this.coefficients = allocator.Allocate2D<int>(CoefficientsPerBlock, (int)coefficientRows);
            this.Strategies = allocator.Allocate2D<byte>(blockColumns, blockRows);
            this.RawQuantField = allocator.Allocate2D<int>(blockColumns, blockRows);
            this.Sharpness = allocator.Allocate2D<byte>(blockColumns, blockRows);
            if (!usesLfFrame)
            {
                this.Dc = allocator.Allocate2D<int>(blockColumns, 3 * blockRows);
            }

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

            if (smoothsInvisible)
            {
                this.alpha = allocator.Allocate2D<float>(size.Width, size.Height);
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
    /// Gets the extra DC precision of every DC group: one when the DC uses the nonlinear quantization (effort 4 and higher), else zero.
    /// A frame with an LF frame codes no DC in its DC groups, so its precision is zero.
    /// </summary>
    public int DcPrecision { get; }

    /// <summary>
    /// Gets a value indicating whether the encoder replaces the colors of the samples with zero alpha with the mean of their neighbors.
    /// Then the caller writes the alpha rows with <see cref="GetAlphaRow"/>.
    /// </summary>
    public bool SmoothsInvisible => this.alpha is not null;

    /// <summary>
    /// Gets a value indicating whether the encoder keeps a linear sRGB copy of the visible frame. The butteraugli search of the
    /// quantization field (effort 8 and higher, not in the streaming mode) uses that copy as its reference.
    /// </summary>
    public bool UsesLinearFrame { get; }

    /// <summary>
    /// Gets the strategy map, with one byte for each block. Bit zero marks the first block of a transform. Bits one to seven
    /// hold the raw strategy.
    /// </summary>
    public Buffer2D<byte> Strategies { get; }

    /// <summary>
    /// Gets the raw AC quantizer of each block, from 1 to 256. Every covered block holds the value of its transform.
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
    /// Gets the EPF sharpness of each block, from 0 to 7.
    /// </summary>
    public Buffer2D<byte> Sharpness { get; }

    /// <summary>
    /// Gets the quantized DC image. Row (component * Blocks.Height) + blockY holds one component row, with X = 0, Y = 1 and B = 2.
    /// The value is <see langword="null"/> when the frame reads its DC from an LF frame. Then <see cref="LfFrame"/> holds the DC.
    /// </summary>
    public Buffer2D<int>? Dc { get; }

    /// <summary>
    /// Gets the patch dictionary of the last encoded frame, with its quantized patch frame, or <see langword="null"/> when the frame has
    /// no patches. This instance owns it. The next call to <see cref="Encode"/> replaces it.
    /// </summary>
    public JxlPatchDictionaryEncoder? Patches { get; private set; }

    /// <summary>
    /// Gets the LF frame of the last encoded frame, or <see langword="null"/> when the frame has its own quantized DC in <see cref="Dc"/>.
    /// This instance owns it. Each quantization of the DC replaces it.
    /// </summary>
    public JxlLfFrameEncoder? LfFrame { get; private set; }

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
    /// Gets the quantization field thresholds of the block context map. A raw quantizer more than a threshold selects the next segment.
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
    /// Gets one row of the whole-image alpha plane. If <see cref="SmoothsInvisible"/> is <see langword="false"/>, do not call this method.
    /// </summary>
    /// <param name="y">The absolute image row, inside the image height.</param>
    /// <returns>The row, with the image width. The caller writes the alpha of the samples at their absolute columns.</returns>
    public Span<float> GetAlphaRow(int y) => this.alpha!.DangerousGetRowSpan(y);

    /// <summary>
    /// Gets one row of a whole-frame linear sRGB plane. If <see cref="UsesLinearFrame"/> is <see langword="false"/>, do not call this
    /// method.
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
        int width = this.imageSize.Width;
        int height = this.imageSize.Height;
        this.Patches?.Dispose();
        this.Patches = null;

        // The smoothing of the invisible samples changes the XYB image and the linear reference of the butteraugli search in the same
        // way. The streaming mode has no butteraugli search. It keeps the alpha plane for the patches of the quantization field and
        // inverse Gaborish.
        if (this.alpha is Buffer2D<float> alpha)
        {
            if (this.streaming)
            {
                this.SmoothInvisibleByDcGroup(alpha);
            }
            else
            {
                Rectangle image = new(Point.Empty, this.imageSize);
                Buffer2DRegion<float> alphaRegion = alpha.GetRegion(image);
                for (int component = 0; component < 3; component++)
                {
                    SmoothInvisible(this.GetPlane(component).GetRegion(image), alphaRegion);
                }

                if (this.UsesLinearFrame)
                {
                    SmoothInvisible(this.linearRed!.GetRegion(image), alphaRegion);
                    SmoothInvisible(this.linearGreen!.GetRegion(image), alphaRegion);
                    SmoothInvisible(this.linearBlue!.GetRegion(image), alphaRegion);
                }

                alpha.Dispose();
                this.alpha = null;
            }
        }

        // The padding replicates the edges of the visible samples.
        for (int component = 0; component < 3; component++)
        {
            PadEdges(this.GetPlane(component), width, height);
        }

        // The matrix scales use the padded image before the downsampling and before inverse Gaborish. The X scale uses the image
        // distance. In the streaming mode, libjxl takes them from the first DC group, padded to whole blocks. The frame then has no
        // resampling, so the planes have the padded size of the blocks.
        Rectangle scaleArea = new(0, 0, this.x.Width, this.x.Height);
        if (this.streaming)
        {
            int dcGroupDimension = JxlEncoderCore.GroupDimension * BlockDimension;
            scaleArea = new Rectangle(0, 0, Math.Min(dcGroupDimension, this.x.Width), Math.Min(dcGroupDimension, this.x.Height));
        }

        JxlQuantization.ComputeMatrixScales(
            this.x.GetRegion(scaleArea),
            this.y.GetRegion(scaleArea),
            this.b.GetRegion(scaleArea),
            this.originalDistance,
            this.effort,
            out int xScale,
            out int bScale);

        this.XQuantizationScale = xScale;
        this.BQuantizationScale = bScale;

        // A resampled frame codes the downsampled padded image. Effort 10 uses the iterative method, which is slower but closer to
        // the image after the upsampling of the decoder. The downsampled planes get the edge padding of the coded frame.
        if (this.resampling != 1)
        {
            this.x = this.DownsamplePlane(this.x, cancellationToken);
            this.y = this.DownsamplePlane(this.y, cancellationToken);
            this.b = this.DownsamplePlane(this.b, cancellationToken);
        }

        width = this.size.Width;
        height = this.size.Height;
        ReadOnlySpan<Buffer2D<float>> planes = [this.x, this.y, this.b];

        // The initial quantization field uses the frame after the patch subtraction and before inverse Gaborish. Effort 5 and higher
        // computes it from the image, together with the per-sample mask of the AC strategy search. Lower efforts use a constant field.
        using Buffer2D<float> quantField = this.allocator.Allocate2D<float>(blockColumns, blockRows);
        Buffer2D<float>? masking = null;

        // The EPF sharpness search (effort 6 and higher) compares its reconstructions with the visible frame before the patch subtraction
        // and before inverse Gaborish.
        bool dynamicSharpness = JxlEpfSharpness.UsesDynamicSharpness(this.effort, this.distance, this.EpfIterations);
        Buffer2D<float>? originalX = null;
        Buffer2D<float>? originalY = null;
        Buffer2D<float>? originalB = null;

        // The butteraugli search (effort 8 and higher) compares its round trips with the visible frame in linear sRGB, before the patch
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
                    planes[component].GetRegion(0, 0, width, height).CopyTo(originals[component].GetRegion());
                }
            }

            // libjxl finds the patches at effort 7 and higher, after the matrix scales. The decoder adds the decoded patch frame, so the
            // frame loses the decoded reference samples, not the original samples.
            if (!this.streaming && this.allowsPatches && JxlPatchDictionaryEncoder.IsEnabled(false, this.effort, this.bitsPerSample))
            {
                bool findDots = JxlDotDetector.IsEnabled(this.effort, this.distance);
                this.Patches = JxlPatchDictionaryEncoder.Find(planes, this.size, true, findDots, this.extraChannelCount, this.allocator, cancellationToken);
                if (this.Patches is JxlPatchDictionaryEncoder patches)
                {
                    patches.QuantizeXyb(this.distance, this.bitsPerSample, this.allocator);
                    patches.Apply(planes, true);
                }
            }

            if (JxlAdaptiveQuantization.UsesInitialQuantField(this.effort))
            {
                masking = this.allocator.Allocate2D<float>(this.x.Width, this.x.Height);
            }

            // In the streaming mode, a frame with invisible samples computes the field and inverse Gaborish on the patch of each DC
            // group. Without invisible samples, each patch has the samples of the planes. Both stages read less than one block past a DC
            // group, so the whole planes then give the same values.
            float quantAc;
            if (this.alpha is Buffer2D<float> patchAlpha)
            {
                quantAc = this.ApplyByDcGroup(patchAlpha, quantField, masking, cancellationToken);
                patchAlpha.Dispose();
                this.alpha = null;
            }
            else
            {
                quantAc = masking is null
                    ? JxlAdaptiveQuantization.FillConstantQuantField(this.distance, quantField)
                    : JxlAdaptiveQuantization.ComputeInitialQuantField(
                        this.allocator,
                        this.x,
                        this.y,
                        this.b,
                        this.distance,
                        this.UsesGaborish,
                        quantField,
                        masking);

                if (this.UsesGaborish)
                {
                    JxlGaborishEncoder.Apply(planes, this.allocator, cancellationToken);
                }
            }

            float quantDc = JxlAdaptiveQuantization.InitialQuantDc(this.distance);
            JxlAdaptiveQuantization.ComputeGlobalScale(quantDc, quantAc, 0F, out int globalScale, out int dcQuantizer);
            this.GlobalScale = globalScale;
            this.DcQuantizer = dcQuantizer;

            // The default matrices of every family that the effort can choose: family 0 (DCT8) at effort 4 and lower,
            // and families 0 to 12 with the search. The weight planes come first, then the dequantization planes.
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
            // Its area holds two DCT8 varblocks at least, so that two adjacent DCT8 varblocks use one transform call.
            int workspaceArea = Math.Max(this.maximumArea, 2 * CoefficientsPerBlock);
            using IMemoryOwner<float> workspaceOwner = this.allocator.Allocate<float>((4 * workspaceArea) + this.scratchLength);
            using IMemoryOwner<int> quantizedOwner = this.allocator.Allocate<int>(3 * this.maximumArea);
            Span<float> workspace = workspaceOwner.Memory.Span;
            Span<float> transformed = workspace[..(3 * workspaceArea)];
            Span<float> staging = workspace.Slice(3 * workspaceArea, workspaceArea);
            Span<float> scratch = workspace.Slice(4 * workspaceArea, this.scratchLength);
            Span<int> quantized = quantizedOwner.Memory.Span;

            // The pre-pass runs at effort 7 and higher. The tile search runs at effort 5 and higher. Lower efforts keep the default factors.
            // The search keeps its tile planes in a store that this method resolves once.
            bool tileSearch = JxlChromaFromLumaSearch.UsesTileSearch(this.effort);
            JxlChromaFromLumaSearch? chromaFromLuma = tileSearch ? new() : null;
            using IMemoryOwner<float>? chromaStoreOwner = tileSearch ? this.allocator.Allocate<float>(JxlChromaFromLumaSearch.GetStoreLength()) : null;
            Span<float> chromaStore = chromaStoreOwner is null ? default : chromaStoreOwner.Memory.Span;
            int tileColumns = this.CorrelationX.Width;
            int tileRows = this.CorrelationX.Height;

            // Effort 7 and higher computes first factors from DCT8 transforms of the frame after inverse Gaborish.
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
                        chromaFromLuma!.ComputeDct8Tile(
                            chromaStore,
                            this.x,
                            this.y,
                            this.b,
                            this.GetTile(tileX, tileY),
                            dct8Weights,
                            out rowX[tileX],
                            out rowB[tileX]);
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
                    JxlChromaFromLumaSearch.BaseCorrelationX,
                    JxlChromaFromLumaSearch.BaseCorrelationB,
                    1F / JxlChromaFromLumaSearch.ColorFactor,
                    matrices,
                    this.Strategies,
                    cancellationToken);
            }

            // Without the butteraugli search, the quantization field, the global scale and the factors of a tile are final after the
            // chroma-from-luma search of the tile. Then each tile quantizes the coefficients of that search, so each varblock has one
            // forward transform. The quantization raises raw quantizers, but the block context map reads the raw field before that,
            // so a copy keeps it.
            bool quantizesTiles = tileSearch && !quantFieldSearch;
            using Buffer2D<float> dcImage = this.allocator.Allocate2D<float>(blockColumns, 3 * blockRows);
            using Buffer2D<int>? contextQuantField = quantizesTiles ? this.allocator.Allocate2D<int>(blockColumns, blockRows) : null;

            // Each tile gives its transforms one quantization value and converts the field to raw quantizers. Below effort 5, every
            // transform is DCT8, so the adjustment does not change the field. At effort 5 and higher, the final chroma-from-luma factors
            // of the tile then come from the chosen transforms and their raw quantizers.
            bool adjustsQuantField = JxlAcStrategySearch.UsesSearch(this.effort);
            bool fastSolver = JxlChromaFromLumaSearch.UsesFastSolver(this.effort);
            for (int tileY = 0; tileY < tileRows; tileY++)
            {
                Span<sbyte> rowX = this.CorrelationX.DangerousGetRowSpan(tileY);
                Span<sbyte> rowB = this.CorrelationB.DangerousGetRowSpan(tileY);
                for (int tileX = 0; tileX < tileColumns; tileX++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Rectangle tile = this.GetTile(tileX, tileY);
                    if (adjustsQuantField)
                    {
                        JxlAdaptiveQuantization.AdjustQuantField(this.Strategies, tile, this.distance, quantField);
                    }

                    JxlAdaptiveQuantization.ConvertQuantField(quantField, tile, globalScale, this.RawQuantField);
                    if (!tileSearch)
                    {
                        continue;
                    }

                    if (quantizesTiles)
                    {
                        this.RawQuantField.GetRegion(tile).CopyTo(contextQuantField!.GetRegion(tile));
                    }

                    // The tile search runs at the search efforts, so the transformed workspace holds the 3 * 64 * 64 coefficients of
                    // the largest transform. That is the X, Y and B coefficients of all 64 blocks of a tile. Each varblock of the tile
                    // keeps its coefficients there, in raster order of its first block. Two adjacent DCT8 varblocks of the tile use
                    // one transform call, as in the JPEG encoder. The second varblock is the next one in that order, so the call
                    // writes its coefficients at its own position.
                    chromaFromLuma!.BeginTile(tile);
                    int position = 0;
                    for (int blockY = tile.Top; blockY < tile.Bottom; blockY++)
                    {
                        ReadOnlySpan<byte> strategyRow = this.Strategies.DangerousGetRowSpan(blockY);
                        ReadOnlySpan<int> quantRow = this.RawQuantField.DangerousGetRowSpan(blockY);
                        ReadOnlySpan<float> rowsX = this.GetTransformRows(this.x, blockY);
                        ReadOnlySpan<float> rowsY = this.GetTransformRows(this.y, blockY);
                        ReadOnlySpan<float> rowsB = this.GetTransformRows(this.b, blockY);
                        bool transformedNext = false;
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
                            Span<float> block = transformed.Slice(position, 3 * area);
                            position += 3 * area;
                            if (transformedNext)
                            {
                                transformedNext = false;
                            }
                            else
                            {
                                int blockCount = GetBlockCount(strategyRow, blockX, tile.Right);
                                Span<float> second = blockCount == 2 ? transformed.Slice(position, 3 * area) : default;
                                this.TransformVarblock(strategy, blockX, blockY, blockCount, rowsX, rowsY, rowsB, block, second, staging, scratch);
                                transformedNext = blockCount == 2;
                            }

                            chromaFromLuma!.AddVarblock(chromaStore, strategy, block, matrices.Slice(offset, 3 * area), globalScale, quantRow[blockX]);
                        }
                    }

                    chromaFromLuma!.EndTile(chromaStore, fastSolver, out rowX[tileX], out rowB[tileX]);
                    if (quantizesTiles)
                    {
                        this.ComputeCoefficients(tile, false, transformed, matrices, staging, scratch, quantized, dcImage, cancellationToken);
                    }
                }
            }

            // Every round trip of the butteraugli search and of the sharpness search overwrites the same DC planes and DC context row.
            // Thus one set serves all of them.
            bool reconstructs = quantFieldSearch || dynamicSharpness;
            using Buffer2D<float>? reconstructedDcX = reconstructs ? this.allocator.Allocate2D<float>(blockColumns, blockRows) : null;
            using Buffer2D<float>? reconstructedDcY = reconstructs ? this.allocator.Allocate2D<float>(blockColumns, blockRows) : null;
            using Buffer2D<float>? reconstructedDcB = reconstructs ? this.allocator.Allocate2D<float>(blockColumns, blockRows) : null;
            using IMemoryOwner<byte>? dcContextOwner = reconstructs ? this.allocator.Allocate<byte>(blockColumns) : null;
            ReadOnlySpan<Buffer2D<float>> reconstructedDc = [reconstructedDcX!, reconstructedDcY!, reconstructedDcB!];
            Span<byte> dcContexts = dcContextOwner is null ? default : dcContextOwner.Memory.Span[..blockColumns];

            // libjxl refines the field after it fixes the transforms and the chroma-from-luma factors.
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
                    quantized,
                    reconstructedDc,
                    dcContexts,
                    cancellationToken);

                // The linear planes have no later use. Thus this method disposes them before it computes the coefficients.
                this.linearRed!.Dispose();
                this.linearGreen!.Dispose();
                this.linearBlue!.Dispose();
                this.linearRed = null;
                this.linearGreen = null;
                this.linearBlue = null;
            }

            // libjxl splits the blocks by order family and raw quantizer at effort 4 and higher. It reads the field before the
            // quantization of each varblock can raise it. When the tiles quantized their varblocks, the copy holds that field. A found
            // map has at most 5 chroma contexts. The default map has 8. Thus a found map never equals the default map. In the streaming
            // mode, libjxl finds the map from the blocks of the first DC group.
            Rectangle contextArea = new(0, 0, blockColumns, blockRows);
            if (this.streaming)
            {
                contextArea = new Rectangle(0, 0, Math.Min(JxlEncoderCore.GroupDimension, blockColumns), Math.Min(JxlEncoderCore.GroupDimension, blockRows));
            }

            Span<byte> contextMap = this.blockContextMap;
            this.UsesDefaultBlockContextMap = !JxlCoefficientOrderEncoder.TryFindBlockContextMap(
                this.effort,
                this.distance,
                (contextQuantField ?? this.RawQuantField).GetRegion(contextArea),
                this.Strategies.GetRegion(contextArea),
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

            if (!quantizesTiles)
            {
                Rectangle frameBlocks = new(Point.Empty, this.Blocks);
                this.ComputeCoefficients(frameBlocks, true, transformed, matrices, staging, scratch, quantized, dcImage, cancellationToken);
            }

            this.EncodeDc(dcImage);

            // libjxl selects the sharpness after the quantization of the AC and the DC.
            if (dynamicSharpness)
            {
                // Effort 6 and higher always computes the per-sample mask, so it is not null here.
                this.Reconstruct(planes, matrices, transformed, staging, scratch, quantized, reconstructedDc, dcContexts, cancellationToken);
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
        this.LfFrame?.Dispose();
        this.x?.Dispose();
        this.y?.Dispose();
        this.b?.Dispose();
        this.linearRed?.Dispose();
        this.linearGreen?.Dispose();
        this.linearBlue?.Dispose();
        this.alpha?.Dispose();
        this.coefficients?.Dispose();
        this.Strategies?.Dispose();
        this.RawQuantField?.Dispose();
        this.Sharpness?.Dispose();
        this.Dc?.Dispose();
        this.CorrelationX?.Dispose();
        this.CorrelationB?.Dispose();
    }

    /// <summary>
    /// Fills a plane outside its top left width x height samples. The last of those samples in each row fills the rest of the row,
    /// then the last of those rows fills the rows below.
    /// </summary>
    /// <param name="plane">The plane.</param>
    /// <param name="width">The number of columns to keep, at least one.</param>
    /// <param name="height">The number of rows to keep, at least one.</param>
    public static void PadEdges(Buffer2D<float> plane, int width, int height)
    {
        for (int y = 0; y < height; y++)
        {
            Span<float> row = plane.DangerousGetRowSpan(y);
            row[width..].Fill(row[width - 1]);
        }

        ReadOnlySpan<float> last = plane.DangerousGetRowSpan(height - 1);
        for (int y = height; y < plane.Height; y++)
        {
            last.CopyTo(plane.DangerousGetRowSpan(y));
        }
    }

    /// <summary>
    /// Replaces the color of each sample with zero alpha with a weighted mean of its neighbors, as libjxl does for lossy frames. The
    /// colors of the invisible samples then continue the visible colors, so the transforms code no edge at the alpha border.
    /// </summary>
    /// <param name="plane">The plane area to smooth. The smoothing treats its bounds as the image edges.</param>
    /// <param name="alpha">The alpha samples of the same area.</param>
    /// <remarks>
    /// <para>
    /// The samples are smoothed in raster order. A sample reads its left neighbor and its top right neighbor in all cases, because
    /// those neighbors already have their final values. It reads its right, top, bottom, top right and bottom right neighbors only
    /// when they are visible. Visible neighbors have twice the weight, and the left neighbor counts twice when it is visible. A
    /// sum with a weight of at most one is not divided. Thus a sample never reads the color of an invisible sample before its change,
    /// and the result does not depend on the colors that the invisible samples had.
    /// </para>
    /// <para>
    /// Each step depends on the result of the previous sample, so the smoothing is scalar. A vector search skips the runs of visible
    /// samples, which are most of the image.
    /// </para>
    /// </remarks>
    private static void SmoothInvisible(Buffer2DRegion<float> plane, Buffer2DRegion<float> alpha)
    {
        int width = plane.Width;
        int height = plane.Height;
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<float> alphaRow = alpha.DangerousGetRowSpan(y);
            int x = IndexOfZero(alphaRow);
            if (x < 0)
            {
                continue;
            }

            Span<float> row = plane.DangerousGetRowSpan(y);
            bool hasAbove = y > 0;
            bool hasBelow = y + 1 < height;
            ReadOnlySpan<float> above = hasAbove ? plane.DangerousGetRowSpan(y - 1) : default;
            ReadOnlySpan<float> below = hasBelow ? plane.DangerousGetRowSpan(y + 1) : default;
            ReadOnlySpan<float> alphaAbove = hasAbove ? alpha.DangerousGetRowSpan(y - 1) : default;
            ReadOnlySpan<float> alphaBelow = hasBelow ? alpha.DangerousGetRowSpan(y + 1) : default;
            while (x >= 0)
            {
                // The sum starts at zero and adds the terms in the libjxl order, so the float result is the libjxl result.
                float sum = 0F;
                float weight = 0F;
                if (x > 0)
                {
                    sum += row[x - 1];
                    weight++;
                    if (alphaRow[x - 1] > 0F)
                    {
                        sum += row[x - 1];
                        weight++;
                    }
                }

                if (x + 1 < width)
                {
                    if (hasAbove)
                    {
                        sum += above[x + 1];
                        weight++;
                    }

                    if (alphaRow[x + 1] > 0F)
                    {
                        sum += 2F * row[x + 1];
                        weight += 2F;
                    }

                    if (hasAbove && alphaAbove[x + 1] > 0F)
                    {
                        sum += 2F * above[x + 1];
                        weight += 2F;
                    }

                    if (hasBelow && alphaBelow[x + 1] > 0F)
                    {
                        sum += 2F * below[x + 1];
                        weight += 2F;
                    }
                }

                if (hasAbove && alphaAbove[x] > 0F)
                {
                    sum += 2F * above[x];
                    weight += 2F;
                }

                if (hasBelow && alphaBelow[x] > 0F)
                {
                    sum += 2F * below[x];
                    weight += 2F;
                }

                row[x] = weight > 1F ? sum / weight : sum;

                int next = IndexOfZero(alphaRow[(x + 1)..]);
                x = next < 0 ? -1 : x + 1 + next;
            }
        }
    }

    /// <summary>
    /// Smooths the invisible samples of the X, Y and B planes for each DC group, as libjxl does in its streaming mode.
    /// </summary>
    /// <param name="alpha">The alpha plane of the image.</param>
    /// <remarks>
    /// <para>
    /// libjxl smooths each DC group on its own patch: the DC group with a border of one block on each side, clipped to the image. The
    /// smoothing treats the patch as the image. The DC groups go in raster order, and each DC group keeps the samples of its area from
    /// its own patch.
    /// </para>
    /// <para>
    /// The smoothing never reads the old color of an invisible sample, so each patch is smoothed in place. The left and top borders of a
    /// patch belong to earlier DC groups, which have their final samples. Thus this method copies those borders before it smooths the
    /// patch, and restores them after. The right and bottom borders belong to later DC groups, which smooth them again.
    /// </para>
    /// </remarks>
    private void SmoothInvisibleByDcGroup(Buffer2D<float> alpha)
    {
        int width = this.imageSize.Width;
        int height = this.imageSize.Height;
        int dcGroupDimension = JxlEncoderCore.GroupDimension * BlockDimension;
        int patchDimension = dcGroupDimension + (2 * BlockDimension);
        Rectangle image = new(Point.Empty, this.imageSize);

        // The top border has at most one block of rows over the patch width. The left border has at most one block of columns over
        // the other rows of the patch.
        using Buffer2D<float> topBorder = this.allocator.Allocate2D<float>(Math.Min(patchDimension, width), BlockDimension);
        using Buffer2D<float> leftBorder = this.allocator.Allocate2D<float>(BlockDimension, Math.Min(patchDimension, height));
        for (int groupY = 0; groupY < height; groupY += dcGroupDimension)
        {
            for (int groupX = 0; groupX < width; groupX += dcGroupDimension)
            {
                Rectangle patch = Rectangle.Intersect(
                    new Rectangle(groupX - BlockDimension, groupY - BlockDimension, patchDimension, patchDimension),
                    image);

                int topRows = groupY - patch.Top;
                int leftColumns = groupX - patch.Left;
                Buffer2DRegion<float> alphaPatch = alpha.GetRegion(patch);
                for (int component = 0; component < 3; component++)
                {
                    Buffer2D<float> plane = this.GetPlane(component);
                    Buffer2DRegion<float> top = plane.GetRegion(patch.Left, patch.Top, patch.Width, topRows);
                    Buffer2DRegion<float> left = plane.GetRegion(patch.Left, patch.Top + topRows, leftColumns, patch.Height - topRows);
                    top.CopyTo(topBorder.GetRegion());
                    left.CopyTo(leftBorder.GetRegion());
                    SmoothInvisible(plane.GetRegion(patch), alphaPatch);
                    topBorder.GetRegion(0, 0, top.Width, top.Height).CopyTo(top);
                    leftBorder.GetRegion(0, 0, left.Width, left.Height).CopyTo(left);
                }
            }
        }
    }

    /// <summary>
    /// Computes the quantization field and applies inverse Gaborish on the patch of each DC group, as libjxl does in its streaming mode
    /// for a frame with invisible samples.
    /// </summary>
    /// <remarks>
    /// <para>
    /// libjxl codes each DC group from its own patch: the DC group with a border of one block on each side, clipped to the image and
    /// padded to whole blocks. It smooths the invisible samples of the patch, then computes the field and inverse Gaborish on the
    /// patch. Thus the border of a patch can have other invisible colors than the planes have for the neighbor DC group. Both stages
    /// read less than one block past a DC group, so each patch gives the values of its own DC group.
    /// </para>
    /// <para>
    /// The DC groups go in raster order, and each DC group writes its filtered samples to the planes. The patch of a later DC group
    /// reads the samples of earlier DC groups before the filter. Thus a DC group keeps its last block of rows before the filter in a
    /// band for the next row of DC groups, and its last block of columns for the next DC group of its row. The smoothing never reads
    /// the old color of an invisible sample, so these samples give the smoothed patch.
    /// </para>
    /// </remarks>
    /// <param name="alpha">The alpha plane of the image.</param>
    /// <param name="quantField">Receives the quantization field.</param>
    /// <param name="masking">Receives the pixel mask of the initial field, or <see langword="null"/> for the constant field.</param>
    /// <param name="cancellationToken">The token checked for each DC group.</param>
    /// <returns>The AC quantizer target for <see cref="JxlAdaptiveQuantization.ComputeGlobalScale"/>.</returns>
    private float ApplyByDcGroup(Buffer2D<float> alpha, Buffer2D<float> quantField, Buffer2D<float>? masking, CancellationToken cancellationToken)
    {
        float quantAc = masking is null ? JxlAdaptiveQuantization.FillConstantQuantField(this.distance, quantField) : 0F;
        if (masking is null && !this.UsesGaborish)
        {
            return quantAc;
        }

        int width = this.imageSize.Width;
        int height = this.imageSize.Height;
        int dcGroupDimension = JxlEncoderCore.GroupDimension * BlockDimension;
        int patchDimension = dcGroupDimension + (2 * BlockDimension);
        Rectangle image = new(Point.Empty, this.imageSize);
        Rectangle padded = new(0, 0, this.x.Width, this.x.Height);
        ReadOnlySpan<Buffer2D<float>> planes = [this.x, this.y, this.b];

        // Band b has the rows from 8 * ((3 * b) + c) for plane c. One band holds the last block of rows of the row of DC groups above,
        // and the other band receives them for the current row. The columns have the rows from c * 2048 for plane c. Only the filter
        // changes the planes, so a frame without inverse Gaborish reads the planes directly.
        bool filtered = this.UsesGaborish;
        using Buffer2D<float> bands = this.allocator.Allocate2D<float>(padded.Width, 6 * BlockDimension);
        using Buffer2D<float> columns = this.allocator.Allocate2D<float>(BlockDimension, 3 * dcGroupDimension);
        int band = 0;
        for (int groupY = 0; groupY < height; groupY += dcGroupDimension, band ^= 1)
        {
            for (int groupX = 0; groupX < width; groupX += dcGroupDimension)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Rectangle patch = Rectangle.Intersect(
                    new Rectangle(groupX - BlockDimension, groupY - BlockDimension, patchDimension, patchDimension),
                    image);

                // The patch starts at a block edge, so its padded size ends at the padded edge of the planes when it touches the image
                // edge. The area is the DC group in patch coordinates.
                Rectangle group = Rectangle.Intersect(new Rectangle(groupX, groupY, dcGroupDimension, dcGroupDimension), padded);
                Rectangle area = new(groupX - patch.X, groupY - patch.Y, group.Width, group.Height);
                int patchWidth = ((patch.Width + BlockDimension - 1) / BlockDimension) * BlockDimension;
                int patchHeight = ((patch.Height + BlockDimension - 1) / BlockDimension) * BlockDimension;
                using Buffer2D<float> patchX = this.allocator.Allocate2D<float>(patchWidth, patchHeight);
                using Buffer2D<float> patchY = this.allocator.Allocate2D<float>(patchWidth, patchHeight);
                using Buffer2D<float> patchB = this.allocator.Allocate2D<float>(patchWidth, patchHeight);
                ReadOnlySpan<Buffer2D<float>> patchPlanes = [patchX, patchY, patchB];
                Buffer2DRegion<float> alphaPatch = alpha.GetRegion(patch);
                for (int component = 0; component < 3; component++)
                {
                    Buffer2D<float> plane = planes[component];
                    Buffer2D<float> target = patchPlanes[component];

                    // With the filter, the rows above the DC group come from the band of the row of DC groups above. The patch then
                    // starts one block above the DC group, so the band rows start at the first row of the band of this plane.
                    int bandRows = filtered ? groupY - patch.Y : 0;
                    if (bandRows > 0)
                    {
                        bands.GetRegion(patch.X, BlockDimension * ((3 * (band ^ 1)) + component), patch.Width, bandRows)
                            .CopyTo(target.GetRegion(0, 0, patch.Width, bandRows));
                    }

                    plane.GetRegion(patch.X, patch.Y + bandRows, patch.Width, patch.Height - bandRows)
                        .CopyTo(target.GetRegion(0, bandRows, patch.Width, patch.Height - bandRows));

                    // With the filter, the first block of columns of the DC group rows comes from the DC group to the left.
                    if (filtered && groupX > 0)
                    {
                        int columnRows = Math.Min(patch.Bottom, groupY + dcGroupDimension) - groupY;
                        columns.GetRegion(0, component * dcGroupDimension, BlockDimension, columnRows)
                            .CopyTo(target.GetRegion(0, bandRows, BlockDimension, columnRows));
                    }

                    SmoothInvisible(target.GetRegion(0, 0, patch.Width, patch.Height), alphaPatch);
                    PadEdges(target, patch.Width, patch.Height);
                }

                if (masking is not null)
                {
                    int blockWidth = patchWidth / BlockDimension;
                    int blockHeight = patchHeight / BlockDimension;
                    using Buffer2D<float> patchQuantField = this.allocator.Allocate2D<float>(blockWidth, blockHeight);
                    using Buffer2D<float> patchMasking = this.allocator.Allocate2D<float>(patchWidth, patchHeight);
                    quantAc = JxlAdaptiveQuantization.ComputeInitialQuantField(
                        this.allocator,
                        patchX,
                        patchY,
                        patchB,
                        this.distance,
                        this.UsesGaborish,
                        patchQuantField,
                        patchMasking);

                    Rectangle areaBlocks = new(area.X / BlockDimension, area.Y / BlockDimension, area.Width / BlockDimension, area.Height / BlockDimension);
                    Rectangle groupBlocks = new(group.X / BlockDimension, group.Y / BlockDimension, areaBlocks.Width, areaBlocks.Height);
                    patchQuantField.GetRegion(areaBlocks).CopyTo(quantField.GetRegion(groupBlocks));
                    patchMasking.GetRegion(area).CopyTo(masking.GetRegion(group));
                }

                if (!filtered)
                {
                    continue;
                }

                // Keep the samples before the filter that the patches of the next DC groups read: the last block of rows for the next
                // row of DC groups, and the last block of columns for the next DC group of this row.
                for (int component = 0; component < 3; component++)
                {
                    Buffer2D<float> plane = planes[component];
                    if (group.Bottom < height)
                    {
                        Rectangle bandArea = new(group.X, BlockDimension * ((3 * band) + component), group.Width, BlockDimension);
                        plane.GetRegion(group.X, group.Bottom - BlockDimension, group.Width, BlockDimension).CopyTo(bands.GetRegion(bandArea));
                    }

                    if (group.Right < width)
                    {
                        Rectangle columnArea = new(0, component * dcGroupDimension, BlockDimension, group.Height);
                        plane.GetRegion(group.Right - BlockDimension, group.Y, BlockDimension, group.Height).CopyTo(columns.GetRegion(columnArea));
                    }
                }

                JxlGaborishEncoder.Apply(patchPlanes, this.allocator, cancellationToken);
                for (int component = 0; component < 3; component++)
                {
                    patchPlanes[component].GetRegion(area).CopyTo(planes[component].GetRegion(group));
                }
            }
        }

        return quantAc;
    }

    /// <summary>
    /// Finds the first zero alpha of a row.
    /// </summary>
    /// <param name="row">The alpha samples.</param>
    /// <returns>The index of the first zero sample, or -1.</returns>
    /// <remarks>
    /// Most samples are visible, so vector lanes skip whole blocks. Each lane applies the scalar test, which also matches negative
    /// zero.
    /// </remarks>
    private static int IndexOfZero(ReadOnlySpan<float> row)
    {
        ref float start = ref MemoryMarshal.GetReference(row);
        int count = row.Length;
        int i = 0;
        if (Vector512.IsHardwareAccelerated)
        {
            nuint vectorCount = (count - i).Vector512Count<float>();
            for (nuint block = 0; block < vectorCount; block++, i += Vector512<float>.Count)
            {
                if (Vector512.EqualsAny(Vector512.LoadUnsafe(ref start, (nuint)i), Vector512<float>.Zero))
                {
                    break;
                }
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint vectorCount = (count - i).Vector256Count<float>();
            for (nuint block = 0; block < vectorCount; block++, i += Vector256<float>.Count)
            {
                if (Vector256.EqualsAny(Vector256.LoadUnsafe(ref start, (nuint)i), Vector256<float>.Zero))
                {
                    break;
                }
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint vectorCount = (count - i).Vector128Count<float>();
            for (nuint block = 0; block < vectorCount; block++, i += Vector128<float>.Count)
            {
                if (Vector128.EqualsAny(Vector128.LoadUnsafe(ref start, (nuint)i), Vector128<float>.Zero))
                {
                    break;
                }
            }
        }

        // A block with a zero lane stops the vector loops at its start. The scalar loop finds the exact lane.
        for (; i < count; i++)
        {
            if (row[i] == 0F)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Downsamples one padded image plane by two into a new plane of the coded frame, and disposes the image plane.
    /// </summary>
    /// <param name="source">The image plane, padded to whole blocks. This method disposes it when it returns the new plane.</param>
    /// <param name="cancellationToken">The token checked between rows.</param>
    /// <returns>The coded plane, padded to whole blocks of the coded frame.</returns>
    /// <remarks>
    /// libjxl downsamples the padded image, so the columns and rows that come from the padding are filter results too. The
    /// downsampler then repeats the last results to fill the coded plane.
    /// </remarks>
    private Buffer2D<float> DownsamplePlane(Buffer2D<float> source, CancellationToken cancellationToken)
    {
        Buffer2D<float> destination = this.allocator.Allocate2D<float>(this.Blocks.Width * BlockDimension, this.Blocks.Height * BlockDimension);
        try
        {
            if (this.effort >= IterativeDownsamplingEffort)
            {
                JxlDownsampler.DownsampleIterative(this.allocator, source, source.Width, source.Height, destination, cancellationToken);
            }
            else
            {
                JxlDownsampler.DownsampleSharper(this.allocator, source, source.Width, source.Height, destination, cancellationToken);
            }
        }
        catch
        {
            destination.Dispose();
            throw;
        }

        source.Dispose();
        return destination;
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
    /// Gets the sample rows of a plane that the transforms of one block row use, when they share one allocator segment.
    /// </summary>
    /// <param name="plane">The X, Y or B plane, padded to whole blocks.</param>
    /// <param name="blockY">The block row.</param>
    /// <returns>
    /// The rows from the first sample row of the block row, with the plane width as stride. The span has <see cref="transformRows"/>
    /// rows, or fewer at the bottom of the plane. When those rows do not share one segment, it has the 8 rows of the block row. When
    /// those 8 rows do not share one segment, it is empty.
    /// </returns>
    private Span<float> GetTransformRows(Buffer2D<float> plane, int blockY)
    {
        int top = blockY * BlockDimension;
        int rowCount = Math.Min(this.transformRows, plane.Height - top);
        if (plane.DangerousTryGetPaddedRowSpan(top, (rowCount - 1) * plane.Width, out Span<float> rows)
            || (rowCount > BlockDimension && plane.DangerousTryGetPaddedRowSpan(top, (BlockDimension - 1) * plane.Width, out rows)))
        {
            return rows;
        }

        return default;
    }

    /// <summary>
    /// Gets the quantized coefficients of one component of consecutive block rows, when they share one allocator segment.
    /// </summary>
    /// <param name="component">The X, Y or B component index.</param>
    /// <param name="blockY">The first block row.</param>
    /// <param name="rowCount">The number of block rows.</param>
    /// <returns>
    /// The 64 values of each block of the rows, in block row order and then block column order. Block x of row blockY + r starts at
    /// 64 * ((r * block columns) + x). The span is empty when the blocks do not share one segment. Then <see cref="GetCoefficientBlock"/>
    /// gives each block.
    /// </returns>
    public Span<int> GetCoefficientRows(int component, int blockY, int rowCount)
    {
        int blockColumns = this.Blocks.Width;
        int firstRow = ((component * this.Blocks.Height) + blockY) * blockColumns;

        // Each block is one row of the coefficient buffer, so the next blocks of the block rows are the next buffer rows.
        int padding = ((rowCount * blockColumns) - 1) * CoefficientsPerBlock;
        return this.coefficients.DangerousTryGetPaddedRowSpan(firstRow, padding, out Span<int> rows) ? rows : default;
    }

    /// <summary>
    /// Applies the forward transform of one varblock, or of two adjacent DCT8 varblocks, to the X, Y and B planes.
    /// </summary>
    /// <param name="strategy">The raw strategy.</param>
    /// <param name="blockX">The first block column of the transform.</param>
    /// <param name="blockY">The first block row of the transform.</param>
    /// <param name="blockCount">The number of varblocks: 1, or 2 for two adjacent DCT8 varblocks from <see cref="GetBlockCount"/>.</param>
    /// <param name="rowsX">The X rows of the block row from <see cref="GetTransformRows"/>. It can be empty.</param>
    /// <param name="rowsY">The Y rows of the block row from <see cref="GetTransformRows"/>. It can be empty.</param>
    /// <param name="rowsB">The B rows of the block row from <see cref="GetTransformRows"/>. It can be empty.</param>
    /// <param name="coefficients">The three output planes in X, Y, B order, each with 64 values per covered block.</param>
    /// <param name="second">The three output planes of the second DCT8 varblock. This method does not write them for one varblock.</param>
    /// <param name="staging">A plane of the workspace area, used when an allocator segment divides the source rows.</param>
    /// <param name="scratch">The transform scratch of the largest transform.</param>
    private void TransformVarblock(
        byte strategy,
        int blockX,
        int blockY,
        int blockCount,
        ReadOnlySpan<float> rowsX,
        ReadOnlySpan<float> rowsY,
        ReadOnlySpan<float> rowsB,
        Span<float> coefficients,
        Span<float> second,
        Span<float> staging,
        Span<float> scratch)
    {
        int width = JxlCoefficientOrder.StrategyWidths[strategy] * BlockDimension;
        int height = JxlCoefficientOrder.StrategyHeights[strategy] * BlockDimension;
        int area = width * height;
        int stagedWidth = blockCount * width;
        int row = blockY * BlockDimension;
        int column = blockX * BlockDimension;
        for (int component = 0; component < 3; component++)
        {
            // The rows of the block row hold the rows of most transforms. A transform that needs more rows reads them in place when
            // they share one allocator segment. Otherwise this method copies them to the staging plane.
            Buffer2D<float> plane = this.GetPlane(component);
            ReadOnlySpan<float> rows = component == 0 ? rowsX : component == 1 ? rowsY : rowsB;
            ReadOnlySpan<float> pixels;
            int stride;
            if (rows.Length >= height * plane.Width)
            {
                pixels = rows[column..];
                stride = plane.Width;
            }
            else if (plane.DangerousTryGetPaddedRowSpan(row, (height - 1) * plane.Width, out Span<float> padded))
            {
                pixels = padded[column..];
                stride = plane.Width;
            }
            else
            {
                for (int dy = 0; dy < height; dy++)
                {
                    plane.DangerousGetRowSpan(row + dy).Slice(column, stagedWidth).CopyTo(staging.Slice(dy * stagedWidth, stagedWidth));
                }

                pixels = staging;
                stride = stagedWidth;
            }

            Span<float> output = coefficients.Slice(component * area, area);
            if (blockCount == 2)
            {
                JxlDct.TransformFromPixels(pixels, stride, output, second.Slice(component * area, area), scratch);
            }
            else
            {
                JxlDct.TransformFromPixels(strategy, pixels, stride, output, scratch);
            }
        }
    }

    /// <summary>
    /// Gets the number of varblocks that one transform call covers at a block column.
    /// </summary>
    /// <param name="strategyRow">The packed strategies of the block row.</param>
    /// <param name="blockX">The block column of the first block of a varblock.</param>
    /// <param name="end">The exclusive end column of the blocks that the call can cover.</param>
    /// <returns>2 when the block and the next block before <paramref name="end"/> are DCT8 varblocks. Otherwise 1.</returns>
    private static int GetBlockCount(ReadOnlySpan<byte> strategyRow, int blockX, int end)
        => strategyRow[blockX] == Dct8FirstBlock && blockX + 1 < end && strategyRow[blockX + 1] == Dct8FirstBlock ? 2 : 1;

    /// <summary>
    /// Quantizes every varblock of an area of blocks, stores the quantized chunks and the final raw quantizers, and computes the DC
    /// image of the area.
    /// </summary>
    /// <param name="blocks">The area in block coordinates. No varblock crosses its edges.</param>
    /// <param name="transform">
    /// Whether this method applies the forward transforms. When it is <see langword="false"/>, <paramref name="coefficients"/> holds the
    /// X, Y and B coefficients of each varblock of the area, in raster order of the first block of the varblock.
    /// </param>
    /// <param name="coefficients">
    /// The transformed coefficients. With <paramref name="transform"/>, this method uses it as the workspace of the largest transform,
    /// or of two DCT8 varblocks when that is larger. This method replaces the values with the quantization residuals.
    /// </param>
    /// <param name="matrices">The weight planes of every family, then the dequantization planes, at <see cref="matrixOffsets"/>.</param>
    /// <param name="staging">The staged pixel plane of the workspace area.</param>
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
    /// The quantization can raise the quantizer of a transform at effort 5 and higher. Every covered block stores the final value.
    /// </para>
    /// </remarks>
    private void ComputeCoefficients(
        Rectangle blocks,
        bool transform,
        Span<float> coefficients,
        ReadOnlySpan<float> matrices,
        Span<float> staging,
        Span<float> scratch,
        Span<int> quantized,
        Buffer2D<float> dcImage,
        CancellationToken cancellationToken)
    {
        int blockRows = this.Blocks.Height;
        ReadOnlySpan<int> offsets = this.matrixOffsets;
        float colorScale = 1F / JxlChromaFromLumaSearch.ColorFactor;

        // Each matrix scale code more than two multiplies the weights of its channel by 1.25.
        Vector2 matrixMultipliers = new(Numerics.Pow(1.25F, this.XQuantizationScale - 2F), Numerics.Pow(1.25F, this.BQuantizationScale - 2F));

        // Two adjacent DCT8 varblocks use one transform call, as in the JPEG encoder. The second varblock keeps its coefficients
        // in the second slot, and the next column quantizes them.
        Span<float> secondSlot = coefficients.Slice(3 * CoefficientsPerBlock, 3 * CoefficientsPerBlock);
        int position = 0;
        for (int blockY = blocks.Top; blockY < blocks.Bottom; blockY++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadOnlySpan<byte> strategyRow = this.Strategies.DangerousGetRowSpan(blockY);
            Span<int> quantRow = this.RawQuantField.DangerousGetRowSpan(blockY);
            ReadOnlySpan<sbyte> correlationRowX = this.CorrelationX.DangerousGetRowSpan(blockY / JxlChromaFromLumaSearch.TileDimension);
            ReadOnlySpan<sbyte> correlationRowB = this.CorrelationB.DangerousGetRowSpan(blockY / JxlChromaFromLumaSearch.TileDimension);
            Span<float> dcRowX = dcImage.DangerousGetRowSpan(blockY);
            Span<float> dcRowY = dcImage.DangerousGetRowSpan(blockRows + blockY);
            Span<float> dcRowB = dcImage.DangerousGetRowSpan((2 * blockRows) + blockY);

            // A transform that covers one block row stores its chunks in consecutive blocks of the row. When the blocks of the row
            // share one allocator segment, the quantization writes the chunks there directly.
            Span<int> coefficientRowX = this.GetCoefficientRows(0, blockY, 1);
            Span<int> coefficientRowY = this.GetCoefficientRows(1, blockY, 1);
            Span<int> coefficientRowB = this.GetCoefficientRows(2, blockY, 1);
            bool inPlace = !coefficientRowX.IsEmpty && !coefficientRowY.IsEmpty && !coefficientRowB.IsEmpty;
            ReadOnlySpan<float> rowsX = transform ? this.GetTransformRows(this.x, blockY) : default;
            ReadOnlySpan<float> rowsY = transform ? this.GetTransformRows(this.y, blockY) : default;
            ReadOnlySpan<float> rowsB = transform ? this.GetTransformRows(this.b, blockY) : default;
            bool transformedNext = false;
            for (int blockX = blocks.Left; blockX < blocks.Right; blockX++)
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
                bool single = coveredX == 1 && coveredY == 1;
                Span<float> block;
                if (!transform)
                {
                    block = coefficients.Slice(position, 3 * area);
                    position += 3 * area;
                }
                else if (transformedNext)
                {
                    block = secondSlot;
                    transformedNext = false;
                }
                else
                {
                    int blockCount = GetBlockCount(strategyRow, blockX, blocks.Right);
                    block = coefficients[..(3 * area)];
                    this.TransformVarblock(strategy, blockX, blockY, blockCount, rowsX, rowsY, rowsB, block, secondSlot, staging, scratch);
                    transformedNext = blockCount == 2;
                }

                // A one-block transform keeps its DC in coefficient zero, so the DC image takes that value.
                if (single)
                {
                    dcRowY[blockX] = block[area];
                }
                else
                {
                    JxlDct.ExtractLowFrequencies(strategy, block.Slice(area, area), dcImage.GetRegion(blockX, blockRows + blockY, coveredX, coveredY), scratch);
                }

                int offset = offsets[JxlQuantization.QuantizationFamilies[strategy]];
                int tileX = blockX / JxlChromaFromLumaSearch.TileDimension;
                Vector2 correlation = new(
                    JxlChromaFromLumaSearch.BaseCorrelationX + (correlationRowX[tileX] * colorScale),
                    JxlChromaFromLumaSearch.BaseCorrelationB + (correlationRowB[tileX] * colorScale));

                // The DC image codes the lowest frequencies. Their forward weights are zero, so their quantized values are already zero.
                // Chunk k of 64 values goes to the covered block (k % W, k / W), as the decoder reads it. With one covered block row,
                // that is block k of the row from the first block, so the chunks are contiguous in the coefficient row.
                bool direct = inPlace && coveredY == 1;
                int start = blockX * CoefficientsPerBlock;
                Span<int> quantizedX = direct ? coefficientRowX.Slice(start, area) : quantized[..area];
                Span<int> quantizedY = direct ? coefficientRowY.Slice(start, area) : quantized.Slice(area, area);
                Span<int> quantizedB = direct ? coefficientRowB.Slice(start, area) : quantized.Slice(2 * area, area);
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
                    quantizedX,
                    quantizedY,
                    quantizedB);

                if (!direct)
                {
                    for (int component = 0; component < 3; component++)
                    {
                        Span<int> plane = quantized.Slice(component * area, area);
                        for (int chunk = 0; chunk < coveredX * coveredY; chunk++)
                        {
                            plane.Slice(chunk * CoefficientsPerBlock, CoefficientsPerBlock)
                                .CopyTo(this.GetCoefficientBlock(component, blockX + (chunk % coveredX), blockY + (chunk / coveredX)));
                        }
                    }
                }

                if (single)
                {
                    dcRowX[blockX] = block[0];
                    dcRowB[blockX] = block[2 * area];
                    quantRow[blockX] = quantizer;
                    continue;
                }

                JxlDct.ExtractLowFrequencies(strategy, block[..area], dcImage.GetRegion(blockX, blockY, coveredX, coveredY), scratch);
                Buffer2DRegion<float> dcB = dcImage.GetRegion(blockX, (2 * blockRows) + blockY, coveredX, coveredY);
                JxlDct.ExtractLowFrequencies(strategy, block.Slice(2 * area, area), dcB, scratch);
                quantRow.Slice(blockX, coveredX).Fill(quantizer);
                for (int dy = 1; dy < coveredY; dy++)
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
    /// <param name="coefficients">The X, Y and B dequantized coefficients of the largest transform, or of two DCT8 varblocks when that is larger.</param>
    /// <param name="spatial">One spatial plane of the workspace area, used when an allocator segment divides the output rows.</param>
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
    /// <see cref="JxlVarDctDecoder.DequantizeAcBlock{TCoefficient}"/> and
    /// <see cref="JxlDct.Transform(byte, Span{float}, Buffer2DRegion{float}, Span{float}, int, Span{float})"/>.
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
        float colorScale = 1F / JxlChromaFromLumaSearch.ColorFactor;
        float inverseGlobalScale = GlobalScaleDenominator / this.GlobalScale;

        // The DC planes hold one value for each block, as the decoder computes them. Every round overwrites all values, so the caller
        // can reuse the planes.
        if (this.Dc is Buffer2D<int> quantizedDc)
        {
            // The quantized DC is dequantized and smoothed. The frame has no DC thresholds, so every DC context is zero.
            Vector3 dcMultipliers = JxlQuantization.DefaultDcFactors * (inverseGlobalScale / this.DcQuantizer);
            Vector3 dcFactors = dcMultipliers * (1F / (1 << this.DcPrecision));

            // The DC correlation is zero, so the DC uses the base correlations.
            float dcCorrelationX = JxlChromaFromLumaSearch.BaseCorrelationX;
            float dcCorrelationB = JxlChromaFromLumaSearch.BaseCorrelationB;
            for (int row = 0; row < blockRows; row++)
            {
                JxlVarDctDecoder.DequantizeDcRow(
                    quantizedDc.DangerousGetRowSpan(row),
                    quantizedDc.DangerousGetRowSpan(blockRows + row),
                    quantizedDc.DangerousGetRowSpan((2 * blockRows) + row),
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

            // In the streaming mode, libjxl codes each DC group as its own image, so the DC smoothing treats each DC group edge as an
            // image edge. Otherwise one area holds all blocks.
            int areaDimension = this.streaming ? JxlEncoderCore.GroupDimension : Math.Max(blockColumns, blockRows);
            for (int top = 0; top < blockRows; top += areaDimension)
            {
                for (int left = 0; left < blockColumns; left += areaDimension)
                {
                    Rectangle area = new(left, top, Math.Min(areaDimension, blockColumns - left), Math.Min(areaDimension, blockRows - top));
                    JxlVarDctDecoder.SmoothDc444(
                        dcPlanes[0].GetRegion(area),
                        dcPlanes[1].GetRegion(area),
                        dcPlanes[2].GetRegion(area),
                        dcMultipliers,
                        this.allocator,
                        cancellationToken);
                }
            }
        }
        else
        {
            // A frame without quantized DC has an LF frame. The decoder reads the decoded LF frame without chroma from luma and without
            // smoothing.
            this.LfFrame!.Decode(dcPlanes[0].GetRegion(), dcPlanes[1].GetRegion(), dcPlanes[2].GetRegion());
        }

        // Each matrix scale code more than two divides the dequantization of its channel by 1.25, as in the decoder.
        Vector3 matrixScale = new(Numerics.Pow(.8F, this.XQuantizationScale - 2), 1F, Numerics.Pow(.8F, this.BQuantizationScale - 2));
        Vector4 bias = JxlQuantization.DefaultBias;
        for (int blockY = 0; blockY < blockRows; blockY++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadOnlySpan<byte> strategyRow = this.Strategies.DangerousGetRowSpan(blockY);
            ReadOnlySpan<int> quantRow = this.RawQuantField.DangerousGetRowSpan(blockY);
            ReadOnlySpan<sbyte> correlationRowX = this.CorrelationX.DangerousGetRowSpan(blockY / JxlChromaFromLumaSearch.TileDimension);
            ReadOnlySpan<sbyte> correlationRowB = this.CorrelationB.DangerousGetRowSpan(blockY / JxlChromaFromLumaSearch.TileDimension);
            ReadOnlySpan<float> dcRowX = dcPlanes[0].DangerousGetRowSpan(blockY);
            ReadOnlySpan<float> dcRowY = dcPlanes[1].DangerousGetRowSpan(blockY);
            ReadOnlySpan<float> dcRowB = dcPlanes[2].DangerousGetRowSpan(blockY);

            // A transform that covers one block row has its chunks in consecutive blocks of the row, in the order of the decoder plane.
            // When the blocks of the row share one allocator segment, the dequantization reads the chunks there directly.
            ReadOnlySpan<int> coefficientRowX = this.GetCoefficientRows(0, blockY, 1);
            ReadOnlySpan<int> coefficientRowY = this.GetCoefficientRows(1, blockY, 1);
            ReadOnlySpan<int> coefficientRowB = this.GetCoefficientRows(2, blockY, 1);
            bool inPlace = !coefficientRowX.IsEmpty && !coefficientRowY.IsEmpty && !coefficientRowB.IsEmpty;
            Span<float> outputX = this.GetTransformRows(planes[0], blockY);
            Span<float> outputY = this.GetTransformRows(planes[1], blockY);
            Span<float> outputB = this.GetTransformRows(planes[2], blockY);
            int top = blockY * BlockDimension;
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
                int width = coveredX * BlockDimension;
                int height = coveredY * BlockDimension;

                // Two adjacent DCT8 varblocks use one inverse transform call, as in the JPEG decoder. Varblock i of the group
                // dequantizes into coefficient slot i. Bits 3i to 3i + 2 of dcOnly select its components without AC.
                int blockCount = GetBlockCount(strategyRow, blockX, blockColumns);
                int dcOnly = 0;
                for (int i = 0; i < blockCount; i++)
                {
                    int column = blockX + i;
                    ReadOnlySpan<int> valuesX;
                    ReadOnlySpan<int> valuesY;
                    ReadOnlySpan<int> valuesB;
                    if (inPlace && coveredY == 1)
                    {
                        int start = column * CoefficientsPerBlock;
                        valuesX = coefficientRowX.Slice(start, area);
                        valuesY = coefficientRowY.Slice(start, area);
                        valuesB = coefficientRowB.Slice(start, area);
                    }
                    else
                    {
                        // Gather the chunks of the transform into one contiguous plane for each component, as the decoder stores them.
                        for (int component = 0; component < 3; component++)
                        {
                            Span<int> plane = quantized.Slice(component * area, area);
                            for (int chunk = 0; chunk < coveredX * coveredY; chunk++)
                            {
                                this.GetCoefficientBlock(component, column + (chunk % coveredX), blockY + (chunk / coveredX))
                                    .CopyTo(plane.Slice(chunk * CoefficientsPerBlock, CoefficientsPerBlock));
                            }
                        }

                        valuesX = quantized[..area];
                        valuesY = quantized.Slice(area, area);
                        valuesB = quantized.Slice(2 * area, area);
                    }

                    // A component has AC when one of its values is not zero. The lowest frequencies are always zero.
                    int hasAc = valuesX.ContainsAnyExcept(0) ? 1 : 0;
                    hasAc |= valuesY.ContainsAnyExcept(0) ? 2 : 0;
                    hasAc |= valuesB.ContainsAnyExcept(0) ? 4 : 0;

                    int tileX = column / JxlChromaFromLumaSearch.TileDimension;
                    Vector2 correlation = new(
                        JxlChromaFromLumaSearch.BaseCorrelationX + (correlationRowX[tileX] * colorScale),
                        JxlChromaFromLumaSearch.BaseCorrelationB + (correlationRowB[tileX] * colorScale));

                    // The decoder rule selects the components that reconstruct to one constant DC value.
                    int blockDcOnly = JxlVarDctDecoder.GetDcOnlyComponents(area, hasAc, correlation);
                    dcOnly |= blockDcOnly << (3 * i);
                    if (blockDcOnly != 7)
                    {
                        int offset = this.matrixLength + offsets[JxlQuantization.QuantizationFamilies[strategy]];
                        JxlVarDctDecoder.DequantizeAcBlock<int>(
                            valuesX,
                            valuesY,
                            valuesB,
                            matrices.Slice(offset, 3 * area),
                            coefficients.Slice(3 * i * area, 3 * area),
                            matrixScale * (inverseGlobalScale / quantRow[column]),
                            correlation,
                            bias);
                    }
                }

                for (int component = 0; component < 3; component++)
                {
                    Buffer2D<float> plane = planes[component];
                    ReadOnlySpan<float> dcRow = component == 0 ? dcRowX : component == 1 ? dcRowY : dcRowB;
                    Span<float> output = component == 0 ? outputX : component == 1 ? outputY : outputB;

                    // Mask 9 selects bit 0 and bit 3: the component of the first and of the second varblock.
                    if (blockCount == 2 && (dcOnly & (9 << component)) == 0)
                    {
                        Span<float> first = coefficients.Slice(component * area, area);
                        Span<float> second = coefficients.Slice((3 + component) * area, area);
                        int pairLeft = blockX * BlockDimension;

                        // The rows of the block row hold the 8 rows of the pair when they are not empty. Otherwise transform into the
                        // spatial plane and copy its rows.
                        if (!output.IsEmpty)
                        {
                            JxlDct.Transform(first, dcRow[blockX], second, dcRow[blockX + 1], output[pairLeft..], plane.Width, scratch);
                            continue;
                        }

                        int pairWidth = 2 * BlockDimension;
                        JxlDct.Transform(first, dcRow[blockX], second, dcRow[blockX + 1], spatial, pairWidth, scratch);
                        for (int row = 0; row < BlockDimension; row++)
                        {
                            spatial.Slice(row * pairWidth, pairWidth).CopyTo(plane.DangerousGetRowSpan(top + row).Slice(pairLeft, pairWidth));
                        }

                        continue;
                    }

                    for (int i = 0; i < blockCount; i++)
                    {
                        int column = blockX + i;
                        int left = column * BlockDimension;
                        if ((dcOnly & (1 << ((3 * i) + component))) != 0)
                        {
                            // Only a one-block transform can be without AC, so the fill covers 8 rows. The rows of the block row
                            // hold them when they are not empty.
                            float value = dcRow[column];
                            for (int row = 0; row < BlockDimension; row++)
                            {
                                Span<float> target = output.IsEmpty ? plane.DangerousGetRowSpan(top + row) : output.Slice(row * plane.Width, plane.Width);
                                target.Slice(left, BlockDimension).Fill(value);
                            }

                            continue;
                        }

                        // Write the rows in place when the rows of the block row hold them, or when they share one allocator segment.
                        // Otherwise transform into the spatial plane and copy its rows.
                        Span<float> values = coefficients.Slice(((3 * i) + component) * area, area);
                        Buffer2DRegion<float> dc = dcPlanes[component].GetRegion(column, blockY, coveredX, coveredY);
                        Span<float> rows = output;
                        if (rows.Length >= height * plane.Width || plane.DangerousTryGetPaddedRowSpan(top, (height - 1) * plane.Width, out rows))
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

                blockX += blockCount - 1;
            }
        }
    }

    /// <summary>
    /// Refines the quantization field with the butteraugli distances of round trips of the frame. Then sets the raw field,
    /// the global scale and the DC quantizer from the refined field.
    /// </summary>
    /// <param name="linear">
    /// The visible red, green and blue planes of the image in linear sRGB, before the forward XYB. This method uses them as the
    /// reference, then overwrites them.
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
    /// This follows the butteraugli quantization search of libjxl. Each round does these steps: it sets the raw field from the field,
    /// quantizes the frame, reconstructs it, and applies the decoder restoration with the default EPF sharpness. A resampled frame
    /// then gets the upsampling of the decoder. The butteraugli map of the visible image then gives one distance for each transform.
    /// <see cref="JxlAdaptiveQuantization.RefineQuantField"/> raises the field where that distance is more than the image distance. In
    /// the first two rounds, it also lowers the field where the distance is less than the image distance.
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

        // The whole-frame adjustment repeats the adjustment of each tile with the image distance, as in libjxl. The adjusted field
        // limits the refinement.
        JxlAdaptiveQuantization.AdjustQuantField(this.Strategies, quantField.Bounds, this.originalDistance, quantField);
        using Buffer2D<float> initialQuantField = this.allocator.Allocate2D<float>(blockColumns, blockRows);
        quantField.CopyTo(initialQuantField);

        JxlAdaptiveQuantization.GetQuantFieldBounds(initialQuantField, out float lower, out float upper);

        // The upsampling of a resampled frame expands each reconstructed plane in place, so each plane also holds the image size.
        int planeWidth = Math.Max(this.x.Width, this.imageSize.Width);
        int planeHeight = Math.Max(this.x.Height, this.imageSize.Height);
        using Buffer2D<float> reconstructedX = this.allocator.Allocate2D<float>(planeWidth, planeHeight);
        using Buffer2D<float> reconstructedY = this.allocator.Allocate2D<float>(planeWidth, planeHeight);
        using Buffer2D<float> reconstructedB = this.allocator.Allocate2D<float>(planeWidth, planeHeight);
        using JxlUpsampler? upsampler = this.resampling == 1 ? null : new(
            ReadOnlyMemory<float>.Empty,
            ReadOnlyMemory<float>.Empty,
            ReadOnlyMemory<float>.Empty,
            this.imageSize,
            this.size,
            this.resampling,
            this.allocator);

        using Buffer2D<float> dcImage = this.allocator.Allocate2D<float>(blockColumns, 3 * blockRows);
        using Buffer2D<float> distanceMap = this.allocator.Allocate2D<float>(this.imageSize.Width, this.imageSize.Height);
        using Buffer2D<float> tileDistanceMap = this.allocator.Allocate2D<float>(blockColumns, blockRows);
        using IMemoryOwner<float> medianOwner = this.allocator.Allocate<float>(blockColumns * blockRows);
        ReadOnlySpan<Buffer2D<float>> reconstructed = [reconstructedX, reconstructedY, reconstructedB];
        JxlRestorationFilter filter = JxlRestorationFilter.Create(this.UsesGaborish, this.EpfIterations);
        Rectangle frame = new(Point.Empty, this.size);
        Rectangle frameBlocks = new(Point.Empty, this.Blocks);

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
            this.ComputeCoefficients(frameBlocks, true, coefficients, matrices, staging, scratch, quantized, dcImage, cancellationToken);
            this.EncodeDc(dcImage);
            this.Reconstruct(reconstructed, matrices, coefficients, staging, scratch, quantized, dcPlanes, dcContexts, cancellationToken);

            JxlVarDctDecoder.VarDctSigmaSource sigma = new(
                filter,
                this.Strategies.GetRegion(),
                this.RawQuantField.GetRegion(),
                this.Sharpness.GetRegion(),
                this.GlobalScale);

            // libjxl makes these round trips before the frame header gets the patch flag, so they do not add the patches.
            JxlRestoration.Apply(
                [reconstructedX.GetRegion(frame), reconstructedY.GetRegion(frame), reconstructedB.GetRegion(frame)],
                filter,
                sigma,
                this.allocator,
                cancellationToken);

            // The decoder upsamples the restored frame before the inverse XYB. Each block then covers resampling x 8 image pixels.
            if (upsampler is not null)
            {
                foreach (Buffer2D<float> plane in reconstructed)
                {
                    upsampler.Apply(plane, this.size, this.resampling, cancellationToken);
                }
            }

            this.ConvertToLinear(reconstructed, linear);
            comparator.Compare(linear[0], linear[1], linear[2], distanceMap);
            JxlAdaptiveQuantization.ComputeTileDistanceMap(distanceMap, this.Strategies, BlockDimension * this.resampling, tileDistanceMap);
            JxlAdaptiveQuantization.RefineQuantField(
                iteration, this.originalDistance, this.GlobalScale, lower, upper, initialQuantField, tileDistanceMap, quantField);
        }
    }

    /// <summary>
    /// Converts the visible area of X, Y and B planes to linear sRGB with the inverse XYB of the decoder.
    /// </summary>
    /// <param name="xyb">The X, Y and B planes, at least as large as the image.</param>
    /// <param name="linear">The red, green and blue output planes, with the image size.</param>
    private void ConvertToLinear(ReadOnlySpan<Buffer2D<float>> xyb, ReadOnlySpan<Buffer2D<float>> linear)
    {
        int width = this.imageSize.Width;
        for (int row = 0; row < this.imageSize.Height; row++)
        {
            Span<float> red = linear[0].DangerousGetRowSpan(row);
            Span<float> green = linear[1].DangerousGetRowSpan(row);
            Span<float> blue = linear[2].DangerousGetRowSpan(row);
            xyb[0].DangerousGetRowSpan(row)[..width].CopyTo(red);
            xyb[1].DangerousGetRowSpan(row)[..width].CopyTo(green);
            xyb[2].DangerousGetRowSpan(row)[..width].CopyTo(blue);
            JxlColorConverterBase.ConvertInPlace<JxlColorConverterBase.XybOperator, Xyb.InverseOperator>(red, green, blue, in this.inverseXyb);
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
    /// This follows the EPF sharpness search of libjxl. For each candidate, every block gets the candidate sharpness. Then the decoder
    /// restoration (Gaborish and EPF) runs on a copy of the reconstruction from <see cref="Reconstruct"/>. Without resampling, the
    /// last candidate uses the reconstruction planes directly. <see cref="JxlEpfSharpness"/> then computes the block errors and
    /// selects the sharpness.
    /// </para>
    /// <para>
    /// libjxl reconstructs each candidate with the decoder stages in decoder order: the restoration, the patches, then the upsampling
    /// of a resampled frame. The block errors then compare each frame block with the samples at the same coordinates of the
    /// upsampled planes, as in libjxl.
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
        Rectangle frame = new(Point.Empty, this.size);
        int areaDimension = this.streaming ? JxlEncoderCore.GroupDimension : Math.Max(blockColumns, blockRows);
        ReadOnlySpan<Buffer2D<float>> reconstructed = [this.x, this.y, this.b];

        // The upsampling expands each restored plane in place, so each plane of a resampled frame also holds the image size. The
        // image is never smaller than the frame.
        using JxlUpsampler? upsampler = this.resampling == 1 ? null : new(
            ReadOnlyMemory<float>.Empty,
            ReadOnlyMemory<float>.Empty,
            ReadOnlyMemory<float>.Empty,
            this.imageSize,
            this.size,
            this.resampling,
            this.allocator);

        int planeWidth = upsampler is null ? width : this.imageSize.Width;
        int planeHeight = upsampler is null ? height : this.imageSize.Height;
        using Buffer2D<float> restoredX = this.allocator.Allocate2D<float>(planeWidth, planeHeight);
        using Buffer2D<float> restoredY = this.allocator.Allocate2D<float>(planeWidth, planeHeight);
        using Buffer2D<float> restoredB = this.allocator.Allocate2D<float>(planeWidth, planeHeight);
        ReadOnlySpan<Buffer2D<float>> restored = [restoredX, restoredY, restoredB];

        InlineArray4<Buffer2D<float>> errorStorage = default;
        Span<Buffer2D<float>> errors = errorStorage;
        try
        {
            // Each candidate keeps its block errors until the selection, so all error planes exist before the first candidate.
            for (int i = 0; i < candidates.Length; i++)
            {
                errors[i] = this.allocator.Allocate2D<float>(blockColumns, blockRows);
            }

            for (int i = 0; i < candidates.Length; i++)
            {
                for (int row = 0; row < blockRows; row++)
                {
                    this.Sharpness.DangerousGetRowSpan(row).Fill(candidates[i]);
                }

                // The reconstruction planes cannot hold the image size, so a resampled frame restores a copy for every candidate.
                ReadOnlySpan<Buffer2D<float>> channels = reconstructed;
                if (i < candidates.Length - 1 || upsampler is not null)
                {
                    for (int component = 0; component < 3; component++)
                    {
                        reconstructed[component].GetRegion(0, 0, width, height).CopyTo(restored[component].GetRegion());
                    }

                    channels = restored;
                }

                // In the streaming mode, libjxl codes each DC group as its own image, so the restoration treats each DC group edge as an
                // image edge. Otherwise one area holds all blocks. No transform crosses a DC group edge.
                for (int top = 0; top < blockRows; top += areaDimension)
                {
                    for (int left = 0; left < blockColumns; left += areaDimension)
                    {
                        Rectangle blocks = new(left, top, Math.Min(areaDimension, blockColumns - left), Math.Min(areaDimension, blockRows - top));
                        Rectangle pixels = Rectangle.Intersect(
                            new Rectangle(left * BlockDimension, top * BlockDimension, blocks.Width * BlockDimension, blocks.Height * BlockDimension),
                            frame);

                        JxlVarDctDecoder.VarDctSigmaSource sigma = new(
                            filter,
                            this.Strategies.GetRegion(blocks),
                            this.RawQuantField.GetRegion(blocks),
                            this.Sharpness.GetRegion(blocks),
                            this.GlobalScale);

                        JxlRestoration.Apply(
                            [channels[0].GetRegion(pixels), channels[1].GetRegion(pixels), channels[2].GetRegion(pixels)],
                            filter,
                            sigma,
                            this.allocator,
                            cancellationToken);
                    }
                }

                // The libjxl sharpness search reconstructs with the patch flag set, so it adds the patches after the restoration. The
                // patch positions are frame positions, so the patches come before the upsampling.
                this.Patches?.Apply(channels, false);
                if (upsampler is not null)
                {
                    foreach (Buffer2D<float> plane in channels)
                    {
                        upsampler.Apply(plane, this.size, this.resampling, cancellationToken);
                    }
                }

                JxlEpfSharpness.ComputeBlockErrors(original, channels, masking, this.size, errors[i]);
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
    /// Codes the DC image: quantizes it into <see cref="Dc"/>, or replaces <see cref="LfFrame"/> when the frame has no quantized DC.
    /// </summary>
    /// <param name="dcImage">The DC image, in the row layout of <see cref="Dc"/>.</param>
    private void EncodeDc(Buffer2D<float> dcImage)
    {
        if (this.Dc is Buffer2D<int> dc)
        {
            this.QuantizeDc(dcImage, dc);
            return;
        }

        // The main frame reads its DC from the decoded LF frame. libjxl encodes and decodes the LF frame again in each round of the
        // quantization field search, so each call replaces it. The old frame goes first, so a failed construction leaves no frame.
        int blockColumns = this.Blocks.Width;
        int blockRows = this.Blocks.Height;
        this.LfFrame?.Dispose();
        this.LfFrame = null;
        this.LfFrame = new JxlLfFrameEncoder(
            dcImage.GetRegion(0, 0, blockColumns, blockRows),
            dcImage.GetRegion(0, blockRows, blockColumns, blockRows),
            dcImage.GetRegion(0, 2 * blockRows, blockColumns, blockRows),
            this.distance,
            this.effort,
            this.bitsPerSample,
            this.lfGroupSizeShift,
            this.allocator);
    }

    /// <summary>
    /// Quantizes the DC image of each DC group into <see cref="Dc"/>, in Y, X, B order.
    /// </summary>
    /// <param name="dcImage">The DC image, in the row layout of <see cref="Dc"/>.</param>
    /// <param name="dc">The quantized DC image, <see cref="Dc"/>.</param>
    /// <remarks>
    /// <para>
    /// The X and B values first lose the correlated part of the quantized Y value, with the DC correlations of the LF-global section.
    /// </para>
    /// <para>
    /// At effort 4 and higher, the quantization has one extra bit of precision. It follows the weighted predictor of each channel and
    /// DC group. A residual inside the dead zone of 0.62 becomes zero. A residual with a magnitude of more than two rounds to an even
    /// value. The predictor uses the default header and starts again for each channel of each group, as the decoder does.
    /// Lower efforts round each scaled value.
    /// </para>
    /// </remarks>
    private void QuantizeDc(Buffer2D<float> dcImage, Buffer2D<int> dc)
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
                    float correlation = component == 0 ? JxlChromaFromLumaSearch.BaseCorrelationX : JxlChromaFromLumaSearch.BaseCorrelationB;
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
                        ReadOnlySpan<int> luma = dc.DangerousGetRowSpan(blockRows + groupY + y).Slice(groupX, width);
                        Span<int> output = dc.DangerousGetRowSpan(row).Slice(groupX, width);
                        ReadOnlySpan<int> top = y > 0 ? dc.DangerousGetRowSpan(row - 1).Slice(groupX, width) : default;
                        ReadOnlySpan<int> topTop = y > 1 ? dc.DangerousGetRowSpan(row - 2).Slice(groupX, width) : default;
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
