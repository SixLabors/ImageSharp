// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Iterator structure to iterate through macroblocks, pointing to the
/// right neighbouring data (samples, predictions, contexts, ...)
/// </summary>
internal class Vp8EncoderIterator
{
    /// <summary>
    /// The offset of the luma block in the sample buffers. The row stride is <see cref="WebpConstants.Bps"/>.
    /// </summary>
    public const int YOffEnc = 0;

    /// <summary>
    /// The offset of the U block in the sample buffers. It is to the right of the luma block.
    /// </summary>
    public const int UOffEnc = 16;

    /// <summary>
    /// The offset of the V block in the sample buffers. It is to the right of the U block.
    /// </summary>
    public const int VOffEnc = 16 + 8;

    /// <summary>
    /// The length of the work sample buffer of the iterator. The buffer holds <see cref="YuvIn"/>, <see cref="YuvOut"/>, <see cref="YuvOut2"/>,
    /// <see cref="Scratch"/> and <see cref="YuvP"/> in this order.
    /// </summary>
    public const int SampleBufferLength = (4 * BlockBufferLength) + PredictionBufferLength;

    /// <summary>
    /// The length of the coefficient scratch buffer <see cref="Scratch2"/>: the 16 DC coefficients and the 16 blocks of 16 coefficients of a macroblock.
    /// </summary>
    public const int CoefficientScratchLength = 17 * 16;

    /// <summary>
    /// The length of one sample block buffer. It has 16 rows with a stride of <see cref="WebpConstants.Bps"/>.
    /// </summary>
    private const int BlockBufferLength = WebpConstants.Bps * 16;

    /// <summary>
    /// The length of the prediction buffer <see cref="YuvP"/>: the 16x16 luma, the chroma and the 4x4 luma predictions.
    /// </summary>
    private const int PredictionBufferLength = (32 * WebpConstants.Bps) + (16 * WebpConstants.Bps) + (8 * WebpConstants.Bps);

    /// <summary>
    /// The number of 16x16 luma modes that the analysis tests. It tests only the DC and TrueMotion modes.
    /// </summary>
    private const int MaxIntra16Mode = 2;

    /// <summary>
    /// The number of 4x4 luma modes that the analysis tests. It tests only the DC and TrueMotion modes.
    /// </summary>
    private const int MaxIntra4Mode = 2;

    /// <summary>
    /// The number of chroma modes that the analysis tests. It tests only the DC and TrueMotion modes.
    /// </summary>
    private const int MaxUvMode = 2;

    /// <summary>
    /// The start value of the best susceptibility search. It is lower than all valid susceptibilities.
    /// </summary>
    private const int DefaultAlpha = -1;

    /// <summary>
    /// The image width in macroblocks.
    /// </summary>
    private readonly int mbw;

    /// <summary>
    /// The image height in macroblocks.
    /// </summary>
    private readonly int mbh;

    /// <summary>
    /// Stride of the prediction plane(=4*mbw + 1).
    /// </summary>
    private readonly int predsWidth;

    /// <summary>
    /// The top luma samples of the encoder, 16 for each macroblock column.
    /// </summary>
    private readonly Memory<byte> yTop;

    /// <summary>
    /// The top chroma samples of the encoder, 8 U and 8 V for each macroblock column.
    /// </summary>
    private readonly Memory<byte> uvTop;

    /// <summary>
    /// The non-zero patterns of the encoder, one for each macroblock column plus one for the left context.
    /// </summary>
    private readonly Memory<uint> nz;

    /// <summary>
    /// The macroblock infos of the encoder in raster order.
    /// </summary>
    private readonly Memory<Vp8MacroBlockInfo> mb;

    /// <summary>
    /// The intra mode predictors of the encoder.
    /// </summary>
    private readonly Memory<byte> preds;

    /// <summary>
    /// The storage of <see cref="YuvIn"/>. It is a part of the work sample buffer of the encoder.
    /// </summary>
    private readonly Memory<byte> yuvIn;

    /// <summary>
    /// The storage of <see cref="YuvP"/>. It is a part of the work sample buffer of the encoder.
    /// </summary>
    private readonly Memory<byte> yuvP;

    /// <summary>
    /// The storage of <see cref="Scratch"/>. It is a part of the work sample buffer of the encoder.
    /// </summary>
    private readonly Memory<byte> scratch;

    /// <summary>
    /// The storage of <see cref="Scratch2"/>. It is the coefficient scratch buffer of the encoder.
    /// </summary>
    private readonly Memory<short> scratch2;

    /// <summary>
    /// The storage of <see cref="TopDerr"/>. It is empty when the encoder does not diffuse errors.
    /// </summary>
    private readonly Memory<sbyte> topDerr;

    /// <summary>
    /// The storage of <see cref="YuvOut"/>. It is a part of the work sample buffer of the encoder.
    /// <see cref="SwapOut"/> exchanges it with <see cref="yuvOut2"/>.
    /// </summary>
    private Memory<byte> yuvOut;

    /// <summary>
    /// The storage of <see cref="YuvOut2"/>. It is a part of the work sample buffer of the encoder.
    /// <see cref="SwapOut"/> exchanges it with <see cref="yuvOut"/>.
    /// </summary>
    private Memory<byte> yuvOut2;

    /// <summary>
    /// The index of the current macroblock in raster order.
    /// </summary>
    private int currentMbIdx;

    /// <summary>
    /// The index of the non-zero pattern of the current macroblock column in <see cref="Nz"/>. Index 0 holds the left context of the first column.
    /// </summary>
    private int nzIdx;

    /// <summary>
    /// The index of the top luma samples of the current macroblock in <see cref="YTop"/>.
    /// </summary>
    private int yTopIdx;

    /// <summary>
    /// The index of the top chroma samples of the current macroblock in <see cref="UvTop"/>.
    /// </summary>
    private int uvTopIdx;

    /// <summary>
    /// The storage of <see cref="YLeft"/>.
    /// </summary>
    private InlineArray32<byte> yLeft;

    /// <summary>
    /// The storage of <see cref="UvLeft"/>.
    /// </summary>
    private InlineArray32<byte> uvLeft;

    /// <summary>
    /// The storage of <see cref="TopNz"/>. The 9 contexts use the first 9 entries. No inline array type has exactly 9 entries.
    /// </summary>
    private InlineArray10<int> topNz;

    /// <summary>
    /// The storage of <see cref="LeftNz"/>. The 9 contexts use the first 9 entries. No inline array type has exactly 9 entries.
    /// </summary>
    private InlineArray10<int> leftNz;

    /// <summary>
    /// The storage of <see cref="I4Boundary"/>. The 37 boundary samples use the first 37 entries. No inline array type has exactly 37 entries.
    /// </summary>
    private InlineArray64<byte> i4Boundary;

    /// <summary>
    /// The storage of <see cref="BitCount"/>: three counters for each of the four segments.
    /// </summary>
    private InlineArray12<long> bitCount;

    /// <summary>
    /// The storage of <see cref="Scratch3"/>.
    /// </summary>
    private InlineArray16<int> scratch3;

    /// <summary>
    /// The storage of <see cref="SourceSums"/>: one sum for each 4x4 luma block.
    /// </summary>
    private InlineArray16<int> sourceSums;

    /// <summary>
    /// The storage of <see cref="LeftDerr"/>: two errors for each chroma channel.
    /// </summary>
    private InlineArray4<sbyte> leftDerr;

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8EncoderIterator"/> class that shares the macroblock state and the work buffers
    /// of the encoder. The iterator starts at the first macroblock.
    /// </summary>
    /// <param name="enc">The encoder.</param>
    public Vp8EncoderIterator(Vp8Encoder enc)
        : this(enc.YTop, enc.UvTop, enc.Nz, enc.MbInfo, enc.Preds, enc.TopDerr, enc.IteratorSamples, enc.IteratorCoefficients, enc.Mbw, enc.Mbh)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8EncoderIterator"/> class. The iterator starts at the first macroblock.
    /// </summary>
    /// <remarks>
    /// The iterator does not own the buffers. The caller owns them and keeps them alive while it uses the iterator.
    /// The constructor sets the initial values of the work buffers, so the iterators of one owner must not be used at the same time.
    /// </remarks>
    /// <param name="yTop">The top luma samples, 16 for each macroblock column.</param>
    /// <param name="uvTop">The top chroma samples, 8 U and 8 V for each macroblock column.</param>
    /// <param name="nz">The non-zero patterns, one for each macroblock column plus one for the left context.</param>
    /// <param name="mb">The macroblock infos in raster order.</param>
    /// <param name="preds">The intra mode predictors.</param>
    /// <param name="topDerr">The top chroma diffusion errors, 4 for each macroblock column, or empty when the encoder does not diffuse errors.</param>
    /// <param name="samples">The work sample buffer of <see cref="SampleBufferLength"/> bytes. The constructor sets all samples to 204.</param>
    /// <param name="coefficients">The coefficient scratch buffer of <see cref="CoefficientScratchLength"/> values. The constructor clears it.</param>
    /// <param name="mbw">The image width in macroblocks.</param>
    /// <param name="mbh">The image height in macroblocks.</param>
    public Vp8EncoderIterator(
        Memory<byte> yTop,
        Memory<byte> uvTop,
        Memory<uint> nz,
        Memory<Vp8MacroBlockInfo> mb,
        Memory<byte> preds,
        Memory<sbyte> topDerr,
        Memory<byte> samples,
        Memory<short> coefficients,
        int mbw,
        int mbh)
    {
        this.yTop = yTop;
        this.uvTop = uvTop;
        this.nz = nz;
        this.mb = mb;
        this.preds = preds;
        this.topDerr = topDerr;
        this.mbw = mbw;
        this.mbh = mbh;
        this.currentMbIdx = 0;
        this.nzIdx = 1;
        this.yTopIdx = 0;
        this.uvTopIdx = 0;
        this.predsWidth = (4 * mbw) + 1;
        this.PredIdx = this.predsWidth;

        // The sample buffer holds four block buffers and then the prediction buffer (I16 + chroma + I4 predictions).
        this.yuvIn = samples[..BlockBufferLength];
        this.yuvOut = samples.Slice(BlockBufferLength, BlockBufferLength);
        this.yuvOut2 = samples.Slice(2 * BlockBufferLength, BlockBufferLength);
        this.scratch = samples.Slice(3 * BlockBufferLength, BlockBufferLength);
        this.yuvP = samples.Slice(4 * BlockBufferLength, PredictionBufferLength);
        this.scratch2 = coefficients[..CoefficientScratchLength];
        this.RdScratch = new Vp8ModeScore();
        this.RdScratch2 = new Vp8ModeScore();
        this.RdScratch3 = new Vp8ModeScore();
        this.ResidualScratch = new Vp8Residual();

        // To match the C initial values of the reference implementation, initialize all with 204.
        // One fill covers YuvIn, YuvOut, YuvOut2, Scratch and YuvP, because they are the parts of the sample buffer.
        const byte defaultInitVal = 204;
        samples.Span[..SampleBufferLength].Fill(defaultInitVal);
        this.YLeft.Fill(defaultInitVal);
        this.UvLeft.Fill(defaultInitVal);

        // The pooled coefficient buffer can hold the values of an earlier iterator. Each iterator starts with zero coefficients.
        this.Scratch2.Clear();

        this.Init();
    }

    /// <summary>
    /// Gets the position of the top sample A of each 4x4 block in <see cref="I4Boundary"/>, in raster order of the blocks.
    /// </summary>
    /// <remarks>
    /// The data comes from the static data of the assembly, so the property allocates no memory.
    /// </remarks>
    private static ReadOnlySpan<byte> TopLeftI4 =>
    [
        17, 21, 25, 29,
        13, 17, 21, 25,
        9,  13, 17, 21,
        5,   9, 13, 17
    ];

    /// <summary>
    /// Gets or sets the current macroblock X value.
    /// </summary>
    public int X { get; set; }

    /// <summary>
    /// Gets or sets the current macroblock Y.
    /// </summary>
    public int Y { get; set; }

    /// <summary>
    /// Gets the input samples of the current macroblock. The row stride is <see cref="WebpConstants.Bps"/>.
    /// </summary>
    /// <remarks>
    /// Each access gets the span from pooled memory. Callers get the span once for a method.
    /// </remarks>
    public Span<byte> YuvIn => this.yuvIn.Span;

    /// <summary>
    /// Gets the output samples: the best reconstruction of the current macroblock. The row stride is <see cref="WebpConstants.Bps"/>.
    /// </summary>
    /// <remarks>
    /// <see cref="SwapOut"/> exchanges this buffer with <see cref="YuvOut2"/>. Callers get the span again after a swap.
    /// </remarks>
    public Span<byte> YuvOut => this.yuvOut.Span;

    /// <summary>
    /// Gets the secondary output samples that the mode search writes. The row stride is <see cref="WebpConstants.Bps"/>.
    /// </summary>
    /// <remarks>
    /// <see cref="SwapOut"/> exchanges this buffer with <see cref="YuvOut"/>. Callers get the span again after a swap.
    /// </remarks>
    public Span<byte> YuvOut2 => this.yuvOut2.Span;

    /// <summary>
    /// Gets the prediction samples: the 16x16 luma, the chroma and the 4x4 luma predictions. The row stride is <see cref="WebpConstants.Bps"/>.
    /// </summary>
    public Span<byte> YuvP => this.yuvP.Span;

    /// <summary>
    /// Gets the 32 left luma samples. Entry 0 is the top-left sample, and entries 1 to 16 are the left samples.
    /// </summary>
    public Span<byte> YLeft => this.yLeft;

    /// <summary>
    /// Gets the 32 left uv samples: 16 for U, then 16 for V. In each half, entry 0 is the top-left sample, and entries 1 to 8 are the left samples.
    /// </summary>
    public Span<byte> UvLeft => this.uvLeft;

    /// <summary>
    /// Gets the left chroma diffusion errors: 2 for U, then 2 for V.
    /// </summary>
    public Span<sbyte> LeftDerr => this.leftDerr;

    /// <summary>
    /// Gets the top luma samples, 16 for each macroblock column.
    /// </summary>
    public Span<byte> YTop => this.yTop.Span;

    /// <summary>
    /// Gets the top u/v samples, packed as 16 bytes (8 U + 8 V) for each macroblock column.
    /// </summary>
    public Span<byte> UvTop => this.uvTop.Span;

    /// <summary>
    /// Gets the intra mode predictors (4x4 blocks).
    /// </summary>
    public Span<byte> Preds => this.preds.Span;

    /// <summary>
    /// Gets the current start index of the intra mode predictors.
    /// </summary>
    public int PredIdx { get; private set; }

    /// <summary>
    /// Gets the non-zero patterns, one for each macroblock column plus one for the left context at index 0.
    /// </summary>
    public Span<uint> Nz => this.nz.Span;

    /// <summary>
    /// Gets the top chroma diffusion errors, 4 for each macroblock column: 2 for U, then 2 for V.
    /// The span is empty when the encoder does not diffuse errors.
    /// </summary>
    public Span<sbyte> TopDerr => this.topDerr.Span;

    /// <summary>
    /// Gets a value indicating whether the encoder diffuses the chroma DC errors to the next macroblocks.
    /// </summary>
    /// <remarks>
    /// The value comes from the length of the top error buffer, so it does not get a span from pooled memory.
    /// </remarks>
    public bool UsesErrorDiffusion => !this.topDerr.IsEmpty;

    /// <summary>
    /// Gets the boundary samples needed by intra4x4. The 32+5 samples are the first 37 entries of the span.
    /// </summary>
    public Span<byte> I4Boundary => this.i4Boundary;

    /// <summary>
    /// Gets or sets the index to the current top boundary sample.
    /// </summary>
    public int I4BoundaryIdx { get; set; }

    /// <summary>
    /// Gets or sets the current intra4x4 mode being tested.
    /// </summary>
    public int I4 { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the luma reconstructions of the current macroblock use the trellis quantization.
    /// </summary>
    public bool DoTrellis { get; set; }

    /// <summary>
    /// Gets the top-non-zero context. Entries 0 to 8 are the contexts; entry 9 is not used.
    /// </summary>
    public Span<int> TopNz => this.topNz;

    /// <summary>
    /// Gets the left-non-zero context. Entries 0 to 8 are the contexts; entry 9 is not used. leftNz[8] is independent.
    /// </summary>
    public Span<int> LeftNz => this.leftNz;

    /// <summary>
    /// Gets or sets the macroblock bit-cost for luma.
    /// </summary>
    public long LumaBits { get; set; }

    /// <summary>
    /// Gets the bit counters for coded levels. Segment s has the counters at 3 * s: the 4x4 luma bits, the 16x16 luma bits and the chroma bits.
    /// </summary>
    public Span<long> BitCount => this.bitCount;

    /// <summary>
    /// Gets or sets the macroblock bit-cost for chroma.
    /// </summary>
    public long UvBits { get; set; }

    /// <summary>
    /// Gets or sets the number of mb still to be processed.
    /// </summary>
    public int CountDown { get; set; }

    /// <summary>
    /// Gets the byte scratch buffer of <see cref="WebpConstants.Bps"/> * 16 bytes.
    /// </summary>
    public Span<byte> Scratch => this.scratch.Span;

    /// <summary>
    /// Gets the coefficient scratch buffer of <see cref="CoefficientScratchLength"/> values.
    /// </summary>
    public Span<short> Scratch2 => this.scratch2.Span;

    /// <summary>
    /// Gets the int scratch buffer of 16 values.
    /// </summary>
    public Span<int> Scratch3 => this.scratch3;

    /// <summary>
    /// Gets the weighted Hadamard sums of the 16 source luma blocks of the macroblock, for the spectral distortion.
    /// </summary>
    /// <remarks>
    /// <see cref="Vp8Quantization.PickBestIntra16"/> computes them, and <see cref="Vp8Quantization.PickBestIntra4"/> reads them for the same
    /// macroblock. The source does not change between the two searches, so the sums are computed once.
    /// </remarks>
    public Span<int> SourceSums => this.sourceSums;

    /// <summary>
    /// Gets or sets the first reusable rate-distortion score accumulator.
    /// <see cref="Vp8Quantization"/> uses the three accumulators as scratch state while it evaluates the
    /// prediction modes of a macroblock, so mode evaluation does not allocate per macroblock.
    /// <see cref="Vp8Quantization.PickBestIntra16"/> exchanges this instance with the caller's accumulator
    /// when the best mode ends up in the scratch instance, which is why the property has a setter.
    /// </summary>
    public Vp8ModeScore RdScratch { get; set; }

    /// <summary>
    /// Gets the second reusable rate-distortion score accumulator.
    /// </summary>
    public Vp8ModeScore RdScratch2 { get; }

    /// <summary>
    /// Gets the third reusable rate-distortion score accumulator.
    /// </summary>
    public Vp8ModeScore RdScratch3 { get; }

    /// <summary>
    /// Gets the reusable residual used to cost the candidate modes of a macroblock.
    /// </summary>
    public Vp8Residual ResidualScratch { get; }

    /// <summary>
    /// Gets a reference to the info of the current macroblock.
    /// </summary>
    public ref Vp8MacroBlockInfo CurrentMacroBlockInfo => ref this.mb.Span[this.currentMbIdx];

    /// <summary>
    /// Prepares the statistics for the automatic loop filter selection. The encoder does not support it yet, so the method does nothing.
    /// </summary>
    public static void InitFilter()
    {
        // TODO: add support for autofilter
    }

    /// <summary>
    /// Starts the 4x4 block iteration of the current macroblock at the first block. The method loads the left, top and top-right boundary samples
    /// into <see cref="I4Boundary"/> and loads the non-zero context. At the right image edge, the top-right samples repeat the last top sample.
    /// </summary>
    public void StartI4()
    {
        int i;
        this.I4 = 0;    // first 4x4 sub-block.
        this.I4BoundaryIdx = TopLeftI4[0];
        Span<byte> boundary = this.I4Boundary;
        Span<byte> yLeft = this.YLeft;

        // Import the boundary samples.
        for (i = 0; i < 17; i++)
        {
            // left
            boundary[i] = yLeft[15 - i + 1];
        }

        Span<byte> yTop = this.YTop[this.yTopIdx..];
        for (i = 0; i < 16; i++)
        {
            // top
            boundary[17 + i] = yTop[i];
        }

        // top-right samples have a special case on the far right of the picture.
        if (this.X < this.mbw - 1)
        {
            for (i = 16; i < 16 + 4; i++)
            {
                boundary[17 + i] = yTop[i];
            }
        }
        else
        {
            // else, replicate the last valid pixel four times
            for (i = 16; i < 16 + 4; i++)
            {
                boundary[17 + i] = boundary[17 + 15];
            }
        }

        this.NzToBytes();  // import the non-zero context.
    }

    /// <summary>
    /// Copies the source samples of the current macroblock to <see cref="YuvIn"/>. At the right and bottom image edges, the method repeats
    /// the last row and column to fill the block.
    /// </summary>
    /// <param name="y">The luma rows of the macroblock row and the row above it.</param>
    /// <param name="u">The U rows of the macroblock row and the row above it.</param>
    /// <param name="v">The V rows of the macroblock row and the row above it.</param>
    /// <param name="yRowsStart">The flat position in the luma plane of the first sample of <paramref name="y"/>.</param>
    /// <param name="uvRowsStart">The flat position in the chroma planes of the first sample of <paramref name="u"/> and <paramref name="v"/>.</param>
    /// <param name="yStride">The y-luminance stride.</param>
    /// <param name="uvStride">The uv stride.</param>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="importBoundarySamples">
    /// <see langword="true"/> to also copy the left and top source samples to the boundary buffers. The analysis uses source samples
    /// as boundaries. The encoding uses the reconstructed samples that <see cref="SaveBoundary"/> stores.
    /// </param>
    public void Import(
        Span<byte> y,
        Span<byte> u,
        Span<byte> v,
        int yRowsStart,
        int uvRowsStart,
        int yStride,
        int uvStride,
        int width,
        int height,
        bool importBoundarySamples)
    {
        int yStartIdx = (((this.Y * yStride) + this.X) * 16) - yRowsStart;
        int uvStartIdx = (((this.Y * uvStride) + this.X) * 8) - uvRowsStart;
        Span<byte> ySrc = y[yStartIdx..];
        Span<byte> uSrc = u[uvStartIdx..];
        Span<byte> vSrc = v[uvStartIdx..];
        int w = Math.Min(width - (this.X * 16), 16);
        int h = Math.Min(height - (this.Y * 16), 16);
        int uvw = (w + 1) >> 1;
        int uvh = (h + 1) >> 1;

        Span<byte> yuvIn = this.YuvIn;
        ImportBlock(ySrc, yStride, yuvIn[YOffEnc..], w, h, 16);
        ImportBlock(uSrc, uvStride, yuvIn[UOffEnc..], uvw, uvh, 8);
        ImportBlock(vSrc, uvStride, yuvIn[VOffEnc..], uvw, uvh, 8);

        if (!importBoundarySamples)
        {
            return;
        }

        // Import source (uncompressed) samples into boundary.
        if (this.X == 0)
        {
            this.InitLeft();
        }
        else
        {
            Span<byte> yLeft = this.YLeft;
            Span<byte> uLeft = this.UvLeft[..16];
            Span<byte> vLeft = this.UvLeft.Slice(16, 16);
            if (this.Y == 0)
            {
                yLeft[0] = 127;
                uLeft[0] = 127;
                vLeft[0] = 127;
            }
            else
            {
                yLeft[0] = y[yStartIdx - 1 - yStride];
                uLeft[0] = u[uvStartIdx - 1 - uvStride];
                vLeft[0] = v[uvStartIdx - 1 - uvStride];
            }

            ImportLine(y[(yStartIdx - 1)..], yStride, yLeft[1..], h, 16);
            ImportLine(u[(uvStartIdx - 1)..], uvStride, uLeft[1..], uvh, 8);
            ImportLine(v[(uvStartIdx - 1)..], uvStride, vLeft[1..], uvh, 8);
        }

        Span<byte> yTop = this.YTop.Slice(this.yTopIdx, 16);
        Span<byte> uvTop = this.UvTop.Slice(this.uvTopIdx, 16);
        if (this.Y == 0)
        {
            yTop.Fill(127);
            uvTop.Fill(127);
        }
        else
        {
            ImportLine(y[(yStartIdx - yStride)..], 1, yTop, w, 16);
            ImportLine(u[(uvStartIdx - uvStride)..], 1, uvTop[..8], uvw, 8);
            ImportLine(v[(uvStartIdx - uvStride)..], 1, uvTop.Slice(8, 8), uvw, 8);
        }
    }

    /// <summary>
    /// Selects between the 16x16 DC mode and the 4x4 DC modes from the variance of the means of the sixteen 4x4 luma blocks.
    /// A flat macroblock gets the 16x16 mode. A higher quality favors the 4x4 modes.
    /// </summary>
    /// <param name="quality">The encoding quality, from 0 to 100.</param>
    /// <returns>The susceptibility, which is always 0 for this fast analysis.</returns>
    public int FastMbAnalyze(uint quality)
    {
        // Empirical cut-off value, should be around 16 (~=block size). We use the
        // [8-17] range and favor intra4 at high quality, intra16 for low quality.
        uint q = quality;
        uint kThreshold = 8 + ((17 - 8) * q / 100);
        int k;

        // The 16 means of the 4x4 luma blocks. Mean16x4 writes all of them.
        InlineArray16<uint> dcBuffer = default;
        Span<uint> dc = dcBuffer;
        uint m;
        uint m2;
        Span<byte> yuvIn = this.YuvIn;
        for (k = 0; k < 16; k += 4)
        {
            LossyUtils.Mean16x4(yuvIn[(YOffEnc + (k * WebpConstants.Bps))..], dc.Slice(k, 4));
        }

        for (m = 0, m2 = 0, k = 0; k < 16; k++)
        {
            m += dc[k];
            m2 += dc[k] * dc[k];
        }

        if (kThreshold * m2 < m * m)
        {
            this.SetIntra16Mode(0);   // DC16
        }
        else
        {
            // A default inline array holds 16 zero modes, the DC4 mode for each 4x4 block.
            InlineArray16<byte> modes = default;
            this.SetIntra4Mode(modes);
        }

        return 0;
    }

    /// <summary>
    /// Selects the 16x16 luma mode with the highest susceptibility of the prediction residual, and sets it on the current macroblock.
    /// </summary>
    /// <returns>The susceptibility of the selected mode.</returns>
    public int MbAnalyzeBestIntra16Mode()
    {
        const int maxMode = MaxIntra16Mode;
        int mode;
        int bestAlpha = DefaultAlpha;
        int bestMode = 0;

        this.MakeLuma16Preds();
        Span<byte> yuvIn = this.YuvIn;
        Span<byte> yuvP = this.YuvP;
        for (mode = 0; mode < maxMode; mode++)
        {
            Vp8Histogram histo = new();
            histo.CollectHistogram(yuvIn[YOffEnc..], yuvP[Vp8Encoding.Vp8I16ModeOffsets[mode]..], 0, 16);
            int alpha = histo.GetAlpha();
            if (alpha > bestAlpha)
            {
                bestAlpha = alpha;
                bestMode = mode;
            }
        }

        this.SetIntra16Mode(bestMode);
        return bestAlpha;
    }

    /// <summary>
    /// Selects the 4x4 luma mode with the highest susceptibility for each 4x4 block. The predictions use the source samples as boundaries.
    /// When the merged susceptibility of the 4x4 modes is higher than <paramref name="bestAlpha"/>, the method sets the 4x4 modes on the
    /// current macroblock.
    /// </summary>
    /// <param name="bestAlpha">The susceptibility of the best 16x16 mode.</param>
    /// <returns>The higher of the 4x4 susceptibility and <paramref name="bestAlpha"/>.</returns>
    public int MbAnalyzeBestIntra4Mode(int bestAlpha)
    {
        // The best mode of each 4x4 block in raster order. Every block writes its entry, because the first mode always improves the default alpha.
        InlineArray16<byte> modesBuffer = default;
        Span<byte> modes = modesBuffer;
        const int maxMode = MaxIntra4Mode;
        Vp8Histogram totalHisto = new();
        int curHisto = 0;

        // The two entries alternate between the candidate under test and the best candidate so far.
        // CollectHistogram fully initializes an entry before it is read, so no per-block reset is needed.
        InlineArray2<Vp8Histogram> histosBuffer = default;
        Span<Vp8Histogram> histos = histosBuffer;
        Span<byte> yuvIn = this.YuvIn;
        Span<byte> yuvP = this.YuvP;
        this.StartI4();
        do
        {
            int mode;
            int bestModeAlpha = DefaultAlpha;
            Span<byte> src = yuvIn[(YOffEnc + WebpLookupTables.Vp8Scan[this.I4])..];

            this.MakeIntra4Preds();
            for (mode = 0; mode < maxMode; ++mode)
            {
                histos[curHisto].CollectHistogram(src, yuvP[Vp8Encoding.Vp8I4ModeOffsets[mode]..], 0, 1);

                int alpha = histos[curHisto].GetAlpha();
                if (alpha > bestModeAlpha)
                {
                    bestModeAlpha = alpha;
                    modes[this.I4] = (byte)mode;

                    // Keep track of best histo so far.
                    curHisto ^= 1;
                }
            }

            // Accumulate best histogram.
            histos[curHisto ^ 1].Merge(ref totalHisto);
        }
        while (this.RotateI4(yuvIn[YOffEnc..])); // Note: we reuse the original samples for predictors.

        int i4Alpha = totalHisto.GetAlpha();
        if (i4Alpha > bestAlpha)
        {
            this.SetIntra4Mode(modes);
            bestAlpha = i4Alpha;
        }

        return bestAlpha;
    }

    /// <summary>
    /// Selects the chroma mode with the lowest susceptibility of the prediction residual, and sets it on the current macroblock.
    /// </summary>
    /// <returns>The highest susceptibility of the tested modes.</returns>
    public int MbAnalyzeBestUvMode()
    {
        int bestAlpha = DefaultAlpha;
        int smallestAlpha = 0;
        int bestMode = 0;
        const int maxMode = MaxUvMode;
        int mode;

        this.MakeChroma8Preds();
        Span<byte> yuvIn = this.YuvIn;
        Span<byte> yuvP = this.YuvP;
        for (mode = 0; mode < maxMode; ++mode)
        {
            Vp8Histogram histo = new();
            histo.CollectHistogram(yuvIn[UOffEnc..], yuvP[Vp8Encoding.Vp8UvModeOffsets[mode]..], 16, 16 + 4 + 4);
            int alpha = histo.GetAlpha();
            if (alpha > bestAlpha)
            {
                bestAlpha = alpha;
            }

            // The best prediction mode tends to be the one with the smallest alpha.
            if (mode == 0 || alpha < smallestAlpha)
            {
                smallestAlpha = alpha;
                bestMode = mode;
            }
        }

        this.SetIntraUvMode(bestMode);
        return bestAlpha;
    }

    /// <summary>
    /// Sets the 16x16 luma mode on the current macroblock. All 16 entries of the macroblock in <see cref="Preds"/> get the mode.
    /// </summary>
    /// <param name="mode">The 16x16 luma mode.</param>
    public void SetIntra16Mode(int mode)
    {
        Span<byte> preds = this.Preds[this.PredIdx..];
        for (int y = 0; y < 4; y++)
        {
            preds[..4].Fill((byte)mode);
            preds = preds[this.predsWidth..];
        }

        this.CurrentMacroBlockInfo.MacroBlockType = Vp8MacroBlockType.I16X16;
    }

    /// <summary>
    /// Sets the 4x4 luma modes on the current macroblock. The modes go to the entries of the macroblock in <see cref="Preds"/>.
    /// </summary>
    /// <param name="modes">The 16 modes of the 4x4 blocks in raster order.</param>
    public void SetIntra4Mode(ReadOnlySpan<byte> modes)
    {
        int modesIdx = 0;
        int predIdx = this.PredIdx;
        Span<byte> preds = this.Preds;
        for (int y = 4; y > 0; y--)
        {
            modes.Slice(modesIdx, 4).CopyTo(preds[predIdx..]);
            predIdx += this.predsWidth;
            modesIdx += 4;
        }

        this.CurrentMacroBlockInfo.MacroBlockType = Vp8MacroBlockType.I4X4;
    }

    /// <summary>
    /// Calculates the bit cost of the luma levels of a 16x16 prediction: the Y2 block and the 16 AC blocks. The method loads the non-zero
    /// context first and updates <see cref="TopNz"/> and <see cref="LeftNz"/> with the result of each AC block.
    /// </summary>
    /// <param name="rd">The score with the quantized luma levels.</param>
    /// <param name="proba">The probabilities with the level costs.</param>
    /// <param name="res">The residual to reuse.</param>
    /// <returns>The cost in 1/256 bit units.</returns>
    public int GetCostLuma16(Vp8ModeScore rd, Vp8EncoderProbabilities proba, Vp8Residual res)
    {
        int r = 0;

        // re-import the non-zero context.
        this.NzToBytes();

        // DC
        Span<int> topNz = this.TopNz;
        Span<int> leftNz = this.LeftNz;
        res.Init(0, 1, proba);
        r += res.GetResidualCost(topNz[8] + leftNz[8], ref MemoryMarshal.GetArrayDataReference(rd.YDcLevels));

        // AC. The level array holds 16 blocks of 16 levels in raster order.
        res.Init(1, 0, proba);
        ref short levels = ref MemoryMarshal.GetArrayDataReference(rd.YAcLevels);
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                int ctx = topNz[x] + leftNz[y];
                r += res.GetResidualCost(ctx, ref Unsafe.Add(ref levels, (uint)((x + (y * 4)) * 16)));
                topNz[x] = leftNz[y] = res.Last >= 0 ? 1 : 0;
            }
        }

        return r;
    }

    /// <summary>
    /// Gets the fixed mode costs of the current 4x4 block. The costs depend on the modes of the top and left blocks. Inside the macroblock,
    /// these come from <paramref name="modes"/>. At the macroblock edge, they come from <see cref="Preds"/>.
    /// </summary>
    /// <param name="modes">The modes that the current macroblock selected for the previous 4x4 blocks.</param>
    /// <returns>The cost of each 4x4 mode in 1/256 bit units.</returns>
    public short[] GetCostModeI4(byte[] modes)
    {
        int predsWidth = this.predsWidth;
        int predIdx = this.PredIdx;
        int x = this.I4 & 3;
        int y = this.I4 >> 2;
        Span<byte> preds = this.Preds;
        int left = x == 0 ? preds[predIdx + (y * predsWidth) - 1] : modes[this.I4 - 1];
        int top = y == 0 ? preds[predIdx - predsWidth + x] : modes[this.I4 - 4];
        return WebpLookupTables.Vp8FixedCostsI4[top, left];
    }

    /// <summary>
    /// Calculates the bit cost of the chroma levels: the 4 U blocks and the 4 V blocks. The method loads the non-zero context first and
    /// updates <see cref="TopNz"/> and <see cref="LeftNz"/> with the result of each block.
    /// </summary>
    /// <param name="rd">The score with the quantized chroma levels.</param>
    /// <param name="proba">The probabilities with the level costs.</param>
    /// <param name="res">The residual to reuse.</param>
    /// <returns>The cost in 1/256 bit units.</returns>
    public int GetCostUv(Vp8ModeScore rd, Vp8EncoderProbabilities proba, Vp8Residual res)
    {
        int r = 0;

        // re-import the non-zero context.
        this.NzToBytes();

        // The level array holds the 4 U blocks, then the 4 V blocks, each in raster order.
        Span<int> topNz = this.TopNz;
        Span<int> leftNz = this.LeftNz;
        res.Init(0, 2, proba);
        ref short levels = ref MemoryMarshal.GetArrayDataReference(rd.UvLevels);
        for (int ch = 0; ch <= 2; ch += 2)
        {
            for (int y = 0; y < 2; y++)
            {
                for (int x = 0; x < 2; x++)
                {
                    int ctx = topNz[4 + ch + x] + leftNz[4 + ch + y];
                    r += res.GetResidualCost(ctx, ref Unsafe.Add(ref levels, (uint)(((ch * 2) + x + (y * 2)) * 16)));
                    topNz[4 + ch + x] = leftNz[4 + ch + y] = res.Last >= 0 ? 1 : 0;
                }
            }
        }

        return r;
    }

    /// <summary>
    /// Sets the chroma mode on the current macroblock.
    /// </summary>
    /// <param name="mode">The chroma mode.</param>
    public void SetIntraUvMode(int mode) => this.CurrentMacroBlockInfo.UvMode = mode;

    /// <summary>
    /// Sets the skip flag on the current macroblock.
    /// </summary>
    /// <param name="skip"><see langword="true"/> if the macroblock has no non-zero coefficient.</param>
    public void SetSkip(bool skip) => this.CurrentMacroBlockInfo.Skip = skip;

    /// <summary>
    /// Sets the segment on the current macroblock.
    /// </summary>
    /// <param name="segment">The segment, from 0 to 3.</param>
    public void SetSegment(int segment) => this.CurrentMacroBlockInfo.Segment = segment;

    /// <summary>
    /// Stores the chroma DC diffusion errors of the current macroblock for the next macroblocks. The right neighbor gets the first error and
    /// 3/4 of the third error. The macroblock below gets the second error and the rest of the third error.
    /// </summary>
    /// <param name="rd">The score with the diffusion errors of the U and V channels.</param>
    public void StoreDiffusionErrors(Vp8ModeScore rd)
    {
        Span<sbyte> topDerr = this.TopDerr;
        Span<sbyte> leftDerr = this.LeftDerr;
        for (int ch = 0; ch <= 1; ++ch)
        {
            // Each macroblock column keeps 2 top errors for each channel, and the left errors keep 2 for each channel.
            Span<sbyte> top = topDerr.Slice((this.X * 4) + (ch * 2), 2);
            Span<sbyte> left = leftDerr.Slice(ch * 2, 2);

            // restore err1
            left[0] = (sbyte)rd.Derr[ch, 0];

            // 3/4th of err3
            left[1] = (sbyte)((3 * rd.Derr[ch, 2]) >> 2);

            // err2
            top[0] = (sbyte)rd.Derr[ch, 1];

            // 1/4th of err3.
            top[1] = (sbyte)(rd.Derr[ch, 2] - left[1]);
        }
    }

    /// <summary>
    /// Returns true if iteration is finished.
    /// </summary>
    /// <returns>True if iterator is finished.</returns>
    public bool IsDone() => this.CountDown <= 0;

    /// <summary>
    /// Go to next macroblock.
    /// </summary>
    /// <returns>Returns false if not finished.</returns>
    public bool Next()
    {
        if (++this.X == this.mbw)
        {
            this.SetRow(++this.Y);
        }
        else
        {
            this.currentMbIdx++;
            this.nzIdx++;
            this.PredIdx += 4;
            this.yTopIdx += 16;
            this.uvTopIdx += 16;
        }

        return --this.CountDown > 0;
    }

    /// <summary>
    /// Stores the reconstructed right column and bottom row of the current macroblock from <see cref="YuvOut"/>. The next macroblock uses
    /// the right column as its left samples, and the macroblock below uses the bottom row as its top samples.
    /// </summary>
    public void SaveBoundary()
    {
        int x = this.X;
        int y = this.Y;
        Span<byte> yuvOut = this.YuvOut;
        Span<byte> ySrc = yuvOut[YOffEnc..];
        Span<byte> uvSrc = yuvOut[UOffEnc..];
        Span<byte> yTop = this.YTop;
        Span<byte> uvTop = this.UvTop;
        if (x < this.mbw - 1)
        {
            // left
            Span<byte> yLeft = this.YLeft;
            Span<byte> uvLeft = this.UvLeft;
            for (int i = 0; i < 16; i++)
            {
                yLeft[i + 1] = ySrc[15 + (i * WebpConstants.Bps)];
            }

            for (int i = 0; i < 8; i++)
            {
                uvLeft[i + 1] = uvSrc[7 + (i * WebpConstants.Bps)];
                uvLeft[i + 16 + 1] = uvSrc[15 + (i * WebpConstants.Bps)];
            }

            // top-left (before 'top'!)
            yLeft[0] = yTop[this.yTopIdx + 15];
            uvLeft[0] = uvTop[this.uvTopIdx + 0 + 7];
            uvLeft[16] = uvTop[this.uvTopIdx + 8 + 7];
        }

        if (y < this.mbh - 1)
        {
            // top
            ySrc.Slice(15 * WebpConstants.Bps, 16).CopyTo(yTop[this.yTopIdx..]);
            uvSrc.Slice(7 * WebpConstants.Bps, 8 + 8).CopyTo(uvTop[this.uvTopIdx..]);
        }
    }

    /// <summary>
    /// Moves to the next 4x4 block. The method stores the bottom row and the right column of the finished block in <see cref="I4Boundary"/>,
    /// so that they become the top and left samples of the next blocks.
    /// </summary>
    /// <param name="yuvOut">The luma samples of the macroblock that hold the finished block.</param>
    /// <returns><see langword="true"/> if a next block exists; <see langword="false"/> after the last block.</returns>
    public bool RotateI4(Span<byte> yuvOut)
    {
        Span<byte> blk = yuvOut[WebpLookupTables.Vp8Scan[this.I4]..];
        Span<byte> top = this.I4Boundary;
        int topOffset = this.I4BoundaryIdx;
        int i;

        // Update the cache with 7 fresh samples.
        for (i = 0; i <= 3; i++)
        {
            top[topOffset - 4 + i] = blk[i + (3 * WebpConstants.Bps)];   // Store future top samples.
        }

        if ((this.I4 & 3) != 3)
        {
            // if not on the right sub-blocks #3, #7, #11, #15
            for (i = 0; i <= 2; i++)
            {
                // store future left samples
                top[topOffset + i] = blk[3 + ((2 - i) * WebpConstants.Bps)];
            }
        }
        else
        {
            // else replicate top-right samples, as says the specs.
            for (i = 0; i <= 3; i++)
            {
                top[topOffset + i] = top[topOffset + i + 4];
            }
        }

        // move pointers to next sub-block
        ++this.I4;
        if (this.I4 == 16)
        {
            // we're done
            return false;
        }

        this.I4BoundaryIdx = TopLeftI4[this.I4];

        return true;
    }

    /// <summary>
    /// Clears the non-zero pattern of a skipped macroblock. For a 4x4 prediction, the method keeps the Y2 bit. Such a macroblock has no Y2 block,
    /// so the Y2 context of the macroblock above passes through.
    /// </summary>
    public void ResetAfterSkip()
    {
        if (this.CurrentMacroBlockInfo.MacroBlockType == Vp8MacroBlockType.I16X16)
        {
            // Reset all predictors.
            this.Nz[this.nzIdx] = 0;
            this.LeftNz[8] = 0;
        }
        else
        {
            // Preserve the dc_nz bit.
            this.Nz[this.nzIdx] &= 1 << 24;
        }
    }

    /// <summary>
    /// Writes the 16x16 luma predictions of the current macroblock to <see cref="YuvP"/>. At the image border, the left or top samples do not exist.
    /// </summary>
    public void MakeLuma16Preds()
    {
        Span<byte> left = this.X != 0 ? this.YLeft : null;
        Span<byte> top = this.Y != 0 ? this.YTop[this.yTopIdx..] : null;
        Vp8Encoding.EncPredLuma16(this.YuvP, left, top);
    }

    /// <summary>
    /// Writes the chroma predictions of the current macroblock to <see cref="YuvP"/>. At the image border, the left or top samples do not exist.
    /// </summary>
    public void MakeChroma8Preds()
    {
        Span<byte> left = this.X != 0 ? this.UvLeft : null;
        Span<byte> top = this.Y != 0 ? this.UvTop[this.uvTopIdx..] : null;
        Vp8Encoding.EncPredChroma8(this.YuvP, left, top);
    }

    /// <summary>
    /// Writes the 4x4 luma predictions of the current 4x4 block to <see cref="YuvP"/> from the samples in <see cref="I4Boundary"/>.
    /// </summary>
    public void MakeIntra4Preds() => Vp8Encoding.EncPredLuma4(this.YuvP, this.I4Boundary, this.I4BoundaryIdx, this.Scratch[..4]);

    /// <summary>
    /// Exchanges <see cref="YuvOut"/> and <see cref="YuvOut2"/>, so that the best reconstruction so far stays in <see cref="YuvOut"/>.
    /// </summary>
    /// <remarks>
    /// The method exchanges the two memory regions, not the samples, so no data is copied.
    /// </remarks>
    public void SwapOut()
    {
        // Tuple swap uses 2 more IL bytes
#pragma warning disable IDE0180 // Use tuple to swap values
        Memory<byte> tmp = this.yuvOut;
        this.yuvOut = this.yuvOut2;
        this.yuvOut2 = tmp;
#pragma warning restore IDE0180 // Use tuple to swap values
    }

    /// <summary>
    /// Unpacks the non-zero context of the current macroblock into <see cref="TopNz"/> and <see cref="LeftNz"/>. The top flags come from the
    /// pattern of the macroblock above, and the left flags from the pattern of the macroblock to the left. The left Y2 flag stays unchanged.
    /// </summary>
    public void NzToBytes()
    {
        Span<uint> nz = this.Nz;

        uint lnz = nz[this.nzIdx - 1];
        uint tnz = nz[this.nzIdx];
        Span<int> topNz = this.TopNz;
        Span<int> leftNz = this.LeftNz;

        // Top-Y
        topNz[0] = Bit(tnz, 12);
        topNz[1] = Bit(tnz, 13);
        topNz[2] = Bit(tnz, 14);
        topNz[3] = Bit(tnz, 15);

        // Top-U
        topNz[4] = Bit(tnz, 18);
        topNz[5] = Bit(tnz, 19);

        // Top-V
        topNz[6] = Bit(tnz, 22);
        topNz[7] = Bit(tnz, 23);

        // DC
        topNz[8] = Bit(tnz, 24);

        // left-Y
        leftNz[0] = Bit(lnz, 3);
        leftNz[1] = Bit(lnz, 7);
        leftNz[2] = Bit(lnz, 11);
        leftNz[3] = Bit(lnz, 15);

        // left-U
        leftNz[4] = Bit(lnz, 17);
        leftNz[5] = Bit(lnz, 19);

        // left-V
        leftNz[6] = Bit(lnz, 21);
        leftNz[7] = Bit(lnz, 23);

        // left-DC is special, iterated separately.
    }

    /// <summary>
    /// Packs <see cref="TopNz"/> and <see cref="LeftNz"/> into the non-zero pattern of the current macroblock, for the macroblocks below and to the right.
    /// </summary>
    public void BytesToNz()
    {
        uint nz = 0;
        Span<int> topNz = this.TopNz;
        Span<int> leftNz = this.LeftNz;

        // top
        nz |= (uint)((topNz[0] << 12) | (topNz[1] << 13));
        nz |= (uint)((topNz[2] << 14) | (topNz[3] << 15));
        nz |= (uint)((topNz[4] << 18) | (topNz[5] << 19));
        nz |= (uint)((topNz[6] << 22) | (topNz[7] << 23));
        nz |= (uint)(topNz[8] << 24);  // we propagate the top bit, esp. for intra4

        // left
        nz |= (uint)((leftNz[0] << 3) | (leftNz[1] << 7));
        nz |= (uint)(leftNz[2] << 11);
        nz |= (uint)((leftNz[4] << 17) | (leftNz[6] << 21));

        this.Nz[this.nzIdx] = nz;
    }

    /// <summary>
    /// Copies a block of <paramref name="w"/> x <paramref name="h"/> source samples to a square block of <paramref name="size"/> samples.
    /// The method fills the rest of each row with the last sample of the row, and the rows below with the last row.
    /// </summary>
    /// <param name="src">The source samples.</param>
    /// <param name="srcStride">The source row stride.</param>
    /// <param name="dst">The destination block. The row stride is <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="w">The number of source columns, from 1 to <paramref name="size"/>.</param>
    /// <param name="h">The number of source rows, from 1 to <paramref name="size"/>.</param>
    /// <param name="size">The block size: 16 for luma or 8 for chroma.</param>
    private static void ImportBlock(Span<byte> src, int srcStride, Span<byte> dst, int w, int h, int size)
    {
        if (w == size && h == size)
        {
            // A full block needs no edge replication. One range check for each buffer covers the whole block, then each row
            // is copied with one load and one store: 16 luma samples as one 128-bit vector, 8 chroma samples as one 64-bit word.
            ref byte srcRef = ref MemoryMarshal.GetReference(src[..(((size - 1) * srcStride) + size)]);
            ref byte dstRef = ref MemoryMarshal.GetReference(dst[..(((size - 1) * WebpConstants.Bps) + size)]);
            nuint srcOffset = 0;
            nuint stride = (nuint)srcStride;
            if (size == 16)
            {
                if (Vector128.IsHardwareAccelerated)
                {
                    for (nuint dstOffset = 0; dstOffset < 16 * WebpConstants.Bps; dstOffset += WebpConstants.Bps)
                    {
                        Vector128.LoadUnsafe(ref srcRef, srcOffset).StoreUnsafe(ref dstRef, dstOffset);
                        srcOffset += stride;
                    }
                }
                else
                {
                    // Without 128-bit vectors, two 64-bit words copy the same 16 samples of each row.
                    for (nuint dstOffset = 0; dstOffset < 16 * WebpConstants.Bps; dstOffset += WebpConstants.Bps)
                    {
                        ref byte srcRow = ref Unsafe.Add(ref srcRef, srcOffset);
                        ref byte dstRow = ref Unsafe.Add(ref dstRef, dstOffset);
                        Unsafe.WriteUnaligned(ref dstRow, Unsafe.ReadUnaligned<ulong>(ref srcRow));
                        Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRow, 8U), Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref srcRow, 8U)));
                        srcOffset += stride;
                    }
                }
            }
            else
            {
                for (nuint dstOffset = 0; dstOffset < 8 * WebpConstants.Bps; dstOffset += WebpConstants.Bps)
                {
                    Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRef, dstOffset), Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref srcRef, srcOffset)));
                    srcOffset += stride;
                }
            }

            return;
        }

        int dstIdx = 0;
        int srcIdx = 0;
        for (int i = 0; i < h; i++)
        {
            // memcpy(dst, src, w);
            src.Slice(srcIdx, w).CopyTo(dst[dstIdx..]);
            if (w < size)
            {
                // memset(dst + w, dst[w - 1], size - w);
                dst.Slice(dstIdx + w, size - w).Fill(dst[dstIdx + w - 1]);
            }

            dstIdx += WebpConstants.Bps;
            srcIdx += srcStride;
        }

        for (int i = h; i < size; i++)
        {
            // memcpy(dst, dst - BPS, size);
            dst.Slice(dstIdx - WebpConstants.Bps, size).CopyTo(dst[dstIdx..]);
            dstIdx += WebpConstants.Bps;
        }
    }

    /// <summary>
    /// Copies <paramref name="len"/> samples with a step of <paramref name="srcStride"/>, and fills the destination to
    /// <paramref name="totalLen"/> samples with the last copied sample.
    /// </summary>
    /// <param name="src">The source samples.</param>
    /// <param name="srcStride">The step between two source samples: 1 for a row, or the row stride for a column.</param>
    /// <param name="dst">The destination samples.</param>
    /// <param name="len">The number of samples to copy.</param>
    /// <param name="totalLen">The number of destination samples.</param>
    private static void ImportLine(ReadOnlySpan<byte> src, int srcStride, Span<byte> dst, int len, int totalLen)
    {
        int i;
        int srcIdx = 0;
        for (i = 0; i < len; i++)
        {
            dst[i] = src[srcIdx];
            srcIdx += srcStride;
        }

        for (; i < totalLen; i++)
        {
            dst[i] = dst[len - 1];
        }
    }

    /// <summary>
    /// Moves the iterator to the first macroblock and resets the top context, the non-zero patterns and the bit counts.
    /// </summary>
    public void Init()
    {
        this.SetRow(0);
        this.SetCountDown(this.mbw * this.mbh);
        this.InitTop();

        this.BitCount.Clear();
    }

    /// <summary>
    /// Reset iterator position to row 'y'.
    /// </summary>
    /// <param name="y">The y position.</param>
    private void SetRow(int y)
    {
        this.X = 0;
        this.Y = y;
        this.currentMbIdx = y * this.mbw;
        this.nzIdx = 1; // note: in reference source nz starts at -1.
        this.yTopIdx = 0;
        this.uvTopIdx = 0;
        this.PredIdx = this.predsWidth + (y * 4 * this.predsWidth);

        this.InitLeft();
    }

    /// <summary>
    /// Sets the left boundary for the first macroblock of a row. The left samples get 129. The top-left sample gets 127 in the first row
    /// and 129 in the other rows. The method also clears the left Y2 flag and the left diffusion errors.
    /// </summary>
    private void InitLeft()
    {
        Span<byte> yLeft = this.YLeft;
        Span<byte> uLeft = this.UvLeft[..16];
        Span<byte> vLeft = this.UvLeft.Slice(16, 16);
        byte val = (byte)(this.Y > 0 ? 129 : 127);
        yLeft[0] = val;
        uLeft[0] = val;
        vLeft[0] = val;

        yLeft.Slice(1, 16).Fill(129);
        uLeft.Slice(1, 8).Fill(129);
        vLeft.Slice(1, 8).Fill(129);

        this.LeftNz[8] = 0;

        this.LeftDerr.Clear();
    }

    /// <summary>
    /// Sets the top boundary for the first macroblock row. The top samples get 127. The method also clears the non-zero patterns,
    /// a part of the prediction mode buffer after the mode plane, and the top diffusion errors.
    /// </summary>
    private void InitTop()
    {
        // The encoder buffers have the capacity of the largest frame. The current frame uses mbw columns of them.
        int topSize = this.mbw * 16;
        this.YTop[..topSize].Fill(127);
        this.UvTop[..(topSize * 2)].Fill(127);
        this.Nz[..(this.mbw + 1)].Clear();

        int predsW = (4 * this.mbw) + 1;
        int predsH = (4 * this.mbh) + 1;
        int predsSize = predsW * predsH;
        this.Preds.Slice(predsSize + this.predsWidth, this.mbw).Clear();

        this.TopDerr.Clear();
    }

    /// <summary>
    /// Gets one bit of a non-zero pattern.
    /// </summary>
    /// <param name="nz">The non-zero pattern.</param>
    /// <param name="n">The bit position.</param>
    /// <returns>The bit, 0 or 1.</returns>
    private static int Bit(uint nz, int n) => (nz & (1 << n)) != 0 ? 1 : 0;

    /// <summary>
    /// Sets the number of macroblocks that remain to be encoded.
    /// </summary>
    /// <param name="countDown">The number of macroblocks to go.</param>
    private void SetCountDown(int countDown) => this.CountDown = countDown;
}
