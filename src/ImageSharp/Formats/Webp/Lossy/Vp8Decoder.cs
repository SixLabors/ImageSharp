// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.
#nullable disable

using System.Buffers;
using SixLabors.ImageSharp.Formats.Webp.BitReader;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Holds information for decoding a lossy webp image.
/// </summary>
internal class Vp8Decoder : IDisposable
{
    /// <summary>
    /// The number of coefficients of one macroblock: 24 blocks of 16 values.
    /// </summary>
    public const int CoefficientsPerMacroBlock = 384;

    /// <summary>
    /// The number of top samples of one macroblock column in <see cref="YuvTopSamples"/>: 16 Y samples, then 8 U samples and 8 V samples.
    /// </summary>
    public const int TopSamplesPerMacroBlock = 32;

    /// <summary>
    /// The offset of the 8 U samples in the top samples of one macroblock column.
    /// </summary>
    public const int TopSamplesUOffset = 16;

    /// <summary>
    /// The offset of the 8 V samples in the top samples of one macroblock column.
    /// </summary>
    public const int TopSamplesVOffset = 24;

    /// <summary>
    /// The non-zero coefficient context of the macroblock to the left of the current one.
    /// </summary>
    private Vp8MacroBlock leftMacroBlock;

    /// <summary>
    /// The left intra modes: one 4x4 mode for each block row of the current macroblock.
    /// </summary>
    private InlineArray4<byte> intraL;

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8Decoder"/> class.
    /// </summary>
    /// <param name="frameHeader">The frame header.</param>
    /// <param name="pictureHeader">The picture header.</param>
    /// <param name="segmentHeader">The segment header.</param>
    /// <param name="probabilities">The probabilities.</param>
    public Vp8Decoder(
        Vp8FrameHeader frameHeader,
        Vp8PictureHeader pictureHeader,
        Vp8SegmentHeader segmentHeader,
        Vp8Probabilities probabilities)
    {
        this.FilterHeader = new Vp8FilterHeader();
        this.FrameHeader = frameHeader;
        this.PictureHeader = pictureHeader;
        this.SegmentHeader = segmentHeader;
        this.Probabilities = probabilities;
        this.MbWidth = (int)((this.PictureHeader.Width + 15) >> 4);
        this.MbHeight = (int)((this.PictureHeader.Height + 15) >> 4);
        this.CacheYStride = 16 * this.MbWidth;
        this.CacheUvStride = 8 * this.MbWidth;

        this.DeQuantMatrices = new Vp8QuantizationMatrix[WebpConstants.NumMbSegments];
        this.FilterStrength = new Vp8FilterInfo[WebpConstants.NumMbSegments, 2];
        for (int i = 0; i < WebpConstants.NumMbSegments; i++)
        {
            this.DeQuantMatrices[i] = new Vp8QuantizationMatrix();
        }

        this.Vp8BitReaders = new Vp8BitReader[WebpConstants.MaxNumPartitions];
    }

    /// <summary>
    /// Gets the frame header.
    /// </summary>
    public Vp8FrameHeader FrameHeader { get; }

    /// <summary>
    /// Gets the picture header.
    /// </summary>
    public Vp8PictureHeader PictureHeader { get; }

    /// <summary>
    /// Gets the filter header.
    /// </summary>
    public Vp8FilterHeader FilterHeader { get; }

    /// <summary>
    /// Gets the segment header.
    /// </summary>
    public Vp8SegmentHeader SegmentHeader { get; }

    /// <summary>
    /// Gets or sets the number of partitions minus one.
    /// </summary>
    public int NumPartsMinusOne { get; set; }

    /// <summary>
    /// Gets the per-partition boolean decoders.
    /// </summary>
    public Vp8BitReader[] Vp8BitReaders { get; }

    /// <summary>
    /// Gets the dequantization matrices (one set of DC/AC dequant factor per segment).
    /// </summary>
    public Vp8QuantizationMatrix[] DeQuantMatrices { get; }

    /// <summary>
    /// Gets or sets a value indicating whether to use the skip probabilities.
    /// </summary>
    public bool UseSkipProbability { get; set; }

    /// <summary>
    /// Gets or sets the skip probability.
    /// </summary>
    public byte SkipProbability { get; set; }

    /// <summary>
    /// Gets or sets the Probabilities.
    /// </summary>
    public Vp8Probabilities Probabilities { get; set; }

    /// <summary>
    /// Gets the top intra modes: 4 modes for each macroblock column. <see cref="AllocateBuffers"/> creates it with all modes 0.
    /// </summary>
    public IMemoryOwner<byte> IntraT { get; private set; }

    /// <summary>
    /// Gets the left intra modes: one 4x4 mode for each block row of the current macroblock.
    /// </summary>
    public Span<byte> IntraL => this.intraL;

    /// <summary>
    /// Gets the width in macroblock units.
    /// </summary>
    public int MbWidth { get; }

    /// <summary>
    /// Gets the height in macroblock units.
    /// </summary>
    public int MbHeight { get; }

    /// <summary>
    /// Gets or sets the top-left x index of the macroblock that must be in-loop filtered.
    /// </summary>
    public int TopLeftMbX { get; set; }

    /// <summary>
    /// Gets or sets the top-left y index of the macroblock that must be in-loop filtered.
    /// </summary>
    public int TopLeftMbY { get; set; }

    /// <summary>
    /// Gets or sets the last bottom-right x index of the macroblock that must be decoded.
    /// </summary>
    public int BottomRightMbX { get; set; }

    /// <summary>
    /// Gets or sets the last bottom-right y index of the macroblock that must be decoded.
    /// </summary>
    public int BottomRightMbY { get; set; }

    /// <summary>
    /// Gets or sets the current x position in macroblock units.
    /// </summary>
    public int MbX { get; set; }

    /// <summary>
    /// Gets or sets the current y position in macroblock units.
    /// </summary>
    public int MbY { get; set; }

    /// <summary>
    /// Gets the parsed reconstruction data: one value for each macroblock column of the current macroblock row. <see cref="AllocateBuffers"/> creates it.
    /// </summary>
    public IMemoryOwner<Vp8MacroBlockData> MacroBlockData { get; private set; }

    /// <summary>
    /// Gets the non-zero coefficient context of each macroblock column. Before the residual parse of a column, it holds the flags of the macroblock
    /// above. After the parse, it holds the flags of the current macroblock. <see cref="AllocateBuffers"/> creates it with all flags 0.
    /// </summary>
    public IMemoryOwner<Vp8MacroBlock> MacroBlockInfo { get; private set; }

    /// <summary>
    /// Gets or sets the loop filter used. The purpose of the loop filter is to eliminate (or at least reduce)
    /// visually objectionable artifacts.
    /// </summary>
    public LoopFilter Filter { get; set; }

    /// <summary>
    /// Gets the pre-calculated per-segment filter strengths.
    /// </summary>
    public Vp8FilterInfo[,] FilterStrength { get; }

    /// <summary>
    /// Gets the dequantized coefficients of each macroblock of the current macroblock row: <see cref="CoefficientsPerMacroBlock"/> values for each
    /// macroblock column, 16 luma blocks, then 4 U and 4 V blocks of 16 values. <see cref="AllocateBuffers"/> creates it.
    /// </summary>
    public IMemoryOwner<short> Coefficients { get; private set; }

    /// <summary>
    /// Gets the work buffer in which the decoder reconstructs one macroblock. It holds the Y, U and V samples with the top and left border samples
    /// that the prediction reads. The row stride is <see cref="WebpConstants.Bps"/>. <see cref="AllocateBuffers"/> creates it.
    /// </summary>
    public IMemoryOwner<byte> YuvBuffer { get; private set; }

    /// <summary>
    /// Gets the bottom Y, U and V samples of each macroblock in the previous macroblock row. The prediction of the current row uses them as the top samples.
    /// Each macroblock column has <see cref="TopSamplesPerMacroBlock"/> bytes at the offsets <see cref="TopSamplesUOffset"/> and
    /// <see cref="TopSamplesVOffset"/>. <see cref="AllocateBuffers"/> creates it.
    /// </summary>
    public IMemoryOwner<byte> YuvTopSamples { get; private set; }

    /// <summary>
    /// Gets the luma cache. It holds the reconstructed luma rows of the current macroblock row, after the extra rows of the previous macroblock row
    /// that the loop filter still changes. The row stride is <see cref="CacheYStride"/>. <see cref="AllocateBuffers"/> creates it.
    /// </summary>
    public IMemoryOwner<byte> CacheY { get; private set; }

    /// <summary>
    /// Gets the U cache. It has the same layout as <see cref="CacheY"/> at half resolution. The row stride is <see cref="CacheUvStride"/>.
    /// </summary>
    public IMemoryOwner<byte> CacheU { get; private set; }

    /// <summary>
    /// Gets the V cache. It has the same layout as <see cref="CacheY"/> at half resolution. The row stride is <see cref="CacheUvStride"/>.
    /// </summary>
    public IMemoryOwner<byte> CacheV { get; private set; }

    /// <summary>
    /// Gets or sets the offset in <see cref="CacheY"/> of the first row of the current macroblock row. The bytes before it hold the extra rows
    /// that the loop filter needs.
    /// </summary>
    public int CacheYOffset { get; set; }

    /// <summary>
    /// Gets or sets the offset in <see cref="CacheU"/> and <see cref="CacheV"/> of the first row of the current macroblock row.
    /// </summary>
    public int CacheUvOffset { get; set; }

    /// <summary>
    /// Gets the row stride of <see cref="CacheY"/> in bytes. It is 16 times <see cref="MbWidth"/>.
    /// </summary>
    public int CacheYStride { get; }

    /// <summary>
    /// Gets the row stride of <see cref="CacheU"/> and <see cref="CacheV"/> in bytes. It is 8 times <see cref="MbWidth"/>.
    /// </summary>
    public int CacheUvStride { get; }

    /// <summary>
    /// Gets the buffer for the last luma row of an emitted range. The chroma upsampler needs the next chroma row to finish that row,
    /// so the next call writes it.
    /// </summary>
    public IMemoryOwner<byte> TmpYBuffer { get; private set; }

    /// <summary>
    /// Gets the buffer for the last U row of an emitted range. The next call uses it as the top U row of the upsampler.
    /// </summary>
    public IMemoryOwner<byte> TmpUBuffer { get; private set; }

    /// <summary>
    /// Gets the buffer for the last V row of an emitted range. The next call uses it as the top V row of the upsampler.
    /// </summary>
    public IMemoryOwner<byte> TmpVBuffer { get; private set; }

    /// <summary>
    /// Gets the loop filter strength of each macroblock column of the current macroblock row. <see cref="AllocateBuffers"/> creates it.
    /// </summary>
    public IMemoryOwner<Vp8FilterInfo> FilterInfo { get; private set; }

    /// <summary>
    /// Gets the non-zero coefficient context of the macroblock to the left of the current one. The decoder clears it at the start of each macroblock row.
    /// </summary>
    public ref Vp8MacroBlock LeftMacroBlock => ref this.leftMacroBlock;

    /// <summary>
    /// Calculates the loop filter strengths for each segment, for macroblocks with and without 4x4 prediction. The result goes to
    /// <see cref="FilterStrength"/>. The method does nothing when the loop filter is off.
    /// </summary>
    public void PrecomputeFilterStrengths()
    {
        if (this.Filter == LoopFilter.None)
        {
            return;
        }

        Vp8FilterHeader hdr = this.FilterHeader;
        for (int s = 0; s < WebpConstants.NumMbSegments; ++s)
        {
            int baseLevel;

            // First, compute the initial level.
            if (this.SegmentHeader.UseSegment)
            {
                baseLevel = this.SegmentHeader.FilterStrength[s];
                if (!this.SegmentHeader.AbsoluteDelta)
                {
                    baseLevel += hdr.FilterLevel;
                }
            }
            else
            {
                baseLevel = hdr.FilterLevel;
            }

            for (int i4x4 = 0; i4x4 <= 1; i4x4++)
            {
                ref Vp8FilterInfo info = ref this.FilterStrength[s, i4x4];
                int level = baseLevel;
                if (hdr.UseLfDelta)
                {
                    level += hdr.RefLfDelta[0];
                    if (i4x4 > 0)
                    {
                        level += hdr.ModeLfDelta[0];
                    }
                }

                level = level < 0 ? 0 : level > 63 ? 63 : level;
                if (level > 0)
                {
                    int iLevel = level;
                    if (hdr.Sharpness > 0)
                    {
                        if (hdr.Sharpness > 4)
                        {
                            iLevel >>= 2;
                        }
                        else
                        {
                            iLevel >>= 1;
                        }

                        int iLevelCap = 9 - hdr.Sharpness;
                        if (iLevel > iLevelCap)
                        {
                            iLevel = iLevelCap;
                        }
                    }

                    if (iLevel < 1)
                    {
                        iLevel = 1;
                    }

                    info.InnerLevel = (byte)iLevel;
                    info.Limit = (byte)((2 * level) + iLevel);
                    info.HighEdgeVarianceThreshold = (byte)(level >= 40 ? 2 : level >= 15 ? 1 : 0);
                }
                else
                {
                    info.Limit = 0;  // no filtering.
                }

                info.UseInnerFiltering = i4x4 == 1;
            }
        }
    }

    /// <summary>
    /// Allocates the buffers that the macroblock decode uses: the state of each macroblock column, the YUV work buffer, the row caches, the temporary
    /// rows, the upsampling workspace and the output pixels.
    /// </summary>
    /// <remarks>
    /// The header parse needs none of these buffers, and it runs before the decoder creates the image. The decoder calls this method after it
    /// creates the image. Thus the large buffers come after the image buffer.
    /// </remarks>
    /// <param name="memoryAllocator">The memory allocator.</param>
    public void AllocateBuffers(MemoryAllocator memoryAllocator)
    {
        uint width = this.PictureHeader.Width;

        int extraRows = WebpConstants.FilterExtraRows[(int)LoopFilter.Complex]; // assuming worst case: complex filter
        int extraY = extraRows * this.CacheYStride;
        int extraUv = extraRows / 2 * this.CacheUvStride;

        // The work buffer holds 17 luma rows (the top row and 16 rows) and 9 chroma rows (the top row and 8 rows), each with a stride of Bps.
        this.YuvBuffer = memoryAllocator.Allocate<byte>((WebpConstants.Bps * 17) + (WebpConstants.Bps * 9));

        // The residual parse clears the coefficients of each macroblock before it reads them, so the buffer needs no clear.
        this.Coefficients = memoryAllocator.Allocate<short>(this.MbWidth * CoefficientsPerMacroBlock);

        // A cache holds the extra rows above the current macroblock row, then the rows of that macroblock row: 16 luma rows or 8 chroma rows.
        // The row output reads the extra rows only after the rotation of the previous row writes them, so the caches need no clear.
        this.CacheY = memoryAllocator.Allocate<byte>((16 * this.CacheYStride) + extraY);
        int cacheUvSize = (8 * this.CacheUvStride) + extraUv;
        this.CacheU = memoryAllocator.Allocate<byte>(cacheUvSize);
        this.CacheV = memoryAllocator.Allocate<byte>(cacheUvSize);
        this.TmpYBuffer = memoryAllocator.Allocate<byte>((int)width);
        this.TmpUBuffer = memoryAllocator.Allocate<byte>((int)width);
        this.TmpVBuffer = memoryAllocator.Allocate<byte>((int)width);

        // The first macroblock row has no row above it. It reads 0 for the top non-zero contexts and the top intra modes, so these buffers start
        // at 0. Each row writes the block data, the filter strength and the top samples of a column before the row or the next row reads them, so
        // these buffers need no clear.
        this.MacroBlockInfo = memoryAllocator.Allocate<Vp8MacroBlock>(this.MbWidth, AllocationOptions.Clean);
        this.IntraT = memoryAllocator.Allocate<byte>(4 * this.MbWidth, AllocationOptions.Clean);
        this.MacroBlockData = memoryAllocator.Allocate<Vp8MacroBlockData>(this.MbWidth);
        this.FilterInfo = memoryAllocator.Allocate<Vp8FilterInfo>(this.MbWidth);
        this.YuvTopSamples = memoryAllocator.Allocate<byte>(this.MbWidth * TopSamplesPerMacroBlock);

#if DEBUG
        // Filling those buffers with 205, is only useful for debugging,
        // so the default values are the same as the reference libwebp implementation.
        this.YuvBuffer.Memory.Span.Fill(205);
        this.CacheY.Memory.Span.Fill(205);
        this.CacheU.Memory.Span.Fill(205);
        this.CacheV.Memory.Span.Fill(205);
#endif
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        // A damaged frame can stop after the header parse, before AllocateBuffers runs. Then the buffers do not exist.
        this.YuvBuffer?.Dispose();
        this.Coefficients?.Dispose();
        this.CacheY?.Dispose();
        this.CacheU?.Dispose();
        this.CacheV?.Dispose();
        this.TmpYBuffer?.Dispose();
        this.TmpUBuffer?.Dispose();
        this.TmpVBuffer?.Dispose();
        this.MacroBlockInfo?.Dispose();
        this.IntraT?.Dispose();
        this.MacroBlockData?.Dispose();
        this.FilterInfo?.Dispose();
        this.YuvTopSamples?.Dispose();
    }
}
