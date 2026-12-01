// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.
#nullable disable

using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Formats.Webp.BitReader;
using SixLabors.ImageSharp.Formats.Webp.ColorConverters;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Decoder for lossy webp images. This code is a port of libwebp, which can be found here: https://chromium.googlesource.com/webm/libwebp
/// </summary>
/// <remarks>
/// The lossy specification can be found here: https://tools.ietf.org/html/rfc6386
/// </remarks>
internal sealed class WebpLossyDecoder
{
    /// <summary>
    /// A bit reader for reading lossy webp streams.
    /// </summary>
    private readonly Vp8BitReader bitReader;

    /// <summary>
    /// Used for allocating memory during processing operations.
    /// </summary>
    private readonly MemoryAllocator memoryAllocator;

    /// <summary>
    /// The global configuration.
    /// </summary>
    private readonly Configuration configuration;

    /// <summary>
    /// Initializes a new instance of the <see cref="WebpLossyDecoder"/> class.
    /// </summary>
    /// <param name="bitReader">Bitreader to read from the stream.</param>
    /// <param name="memoryAllocator">Used for allocating memory during processing operations.</param>
    /// <param name="configuration">The configuration.</param>
    public WebpLossyDecoder(Vp8BitReader bitReader, MemoryAllocator memoryAllocator, Configuration configuration)
    {
        this.bitReader = bitReader;
        this.memoryAllocator = memoryAllocator;
        this.configuration = configuration;
    }

    /// <summary>
    /// Reads the VP8 frame headers of the first partition and the sizes of the token partitions.
    /// </summary>
    /// <remarks>
    /// The decoder cannot decode a macroblock without these headers. As in libwebp, the decoder reads them before it creates the image.
    /// </remarks>
    /// <param name="info">Information about the image.</param>
    /// <param name="segmentIntegrityHandling">The image data integrity mode. It controls damaged headers.</param>
    /// <param name="imageExists">
    /// A value that tells if the decoder created the image before these headers. Before the image exists, the method throws for damaged headers in each mode.
    /// </param>
    /// <param name="decoder">The decoder that holds the headers, or <see langword="null"/>. The caller owns it.</param>
    /// <returns>
    /// <see langword="true"/> if the headers are valid. <see langword="false"/> if they are damaged, the image exists and the mode ignores image data errors.
    /// </returns>
    /// <exception cref="InvalidImageContentException">
    /// The headers are damaged, and the image does not exist or the mode does not ignore image data errors.
    /// </exception>
    public bool TryReadHeaders(WebpImageInfo info, SegmentIntegrityHandling segmentIntegrityHandling, bool imageExists, out Vp8Decoder decoder)
    {
        decoder = null;

        // RFC 6386, section 7.2, keeps the bool decoder value less than the range at all times. The range starts at 255, so a first partition
        // that starts with 0xFF is not valid.
        if (!this.bitReader.IsStartValid)
        {
            segmentIntegrityHandling.ThrowOrIgnoreImageDataError(imageExists, "The VP8 first partition starts with a value that is not valid.");
            return false;
        }

        // Paragraph 9.2: color space and clamp type follow.
        sbyte colorSpace = (sbyte)this.bitReader.ReadValue(1);
        sbyte clampType = (sbyte)this.bitReader.ReadValue(1);
        Vp8PictureHeader pictureHeader = new()
        {
            Width = info.Width,
            Height = info.Height,
            ColorSpace = colorSpace,
            ClampType = clampType
        };

        // Paragraph 9.3: Parse the segment header.
        Vp8Probabilities proba = new();
        Vp8SegmentHeader vp8SegmentHeader = this.ParseSegmentHeader(proba);

        Vp8Decoder vp8Decoder = new(
            info.Vp8FrameHeader,
            pictureHeader,
            vp8SegmentHeader,
            proba);

        try
        {
            // Paragraph 9.4: The method parses the filter specs.
            this.ParseFilterHeader(vp8Decoder);
            vp8Decoder.PrecomputeFilterStrengths();

            // Paragraph 9.5: The method parses the partitions.
            if (!this.ParsePartitions(vp8Decoder, segmentIntegrityHandling, imageExists))
            {
                vp8Decoder.Dispose();
                return false;
            }

            // Paragraph 9.6: The method parses the dequantization indices.
            this.ParseDequantizationIndices(vp8Decoder);

            // The decoder does not use the value of update probabilities.
            this.bitReader.ReadBool();

            // Paragraph 13.4: The method parses the probabilities.
            this.ParseProbabilities(vp8Decoder);

            // RFC 6386, section 19.2, defines the fields of the frame header. Data that ends before the last field is not a valid frame header.
            // The bit reader keeps the end-of-data state, so one check covers all headers.
            if (this.bitReader.Eof)
            {
                segmentIntegrityHandling.ThrowOrIgnoreImageDataError(imageExists, "The VP8 frame header ends before its last field.");
                vp8Decoder.Dispose();
                return false;
            }
        }
        catch
        {
            vp8Decoder.Dispose();
            throw;
        }

        decoder = vp8Decoder;
        return true;
    }

    /// <summary>
    /// Decodes the macroblocks of the lossy webp image. The caller reads the headers with <see cref="TryReadHeaders"/> before it calls this method.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="decoder">The decoder that holds the headers.</param>
    /// <param name="pixels">The pixel buffer to store the decoded data.</param>
    /// <param name="info">Information about the image.</param>
    /// <param name="alphaData">The ALPH chunk data, or <see langword="null"/> when the image has no ALPH chunk.</param>
    /// <param name="colorProfileConverter">The selected source ICC converter, if available.</param>
    /// <param name="segmentIntegrityHandling">The image data integrity mode. It controls damaged or truncated image data.</param>
    /// <returns>The number of rows from the top that the method wrote. Damaged data in the ignore mode can stop the decode before the last row.</returns>
    public int Decode<TPixel>(
        Vp8Decoder decoder,
        Buffer2DRegion<TPixel> pixels,
        WebpImageInfo info,
        IMemoryOwner<byte> alphaData,
        ColorProfileConverter colorProfileConverter,
        SegmentIntegrityHandling segmentIntegrityHandling)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int width = (int)info.Width;
        decoder.AllocateBuffers(this.memoryAllocator);
        InitializeMacroBlockRange(decoder);

        // As in libwebp, only ALPH data adds alpha. A VP8X alpha flag without an ALPH chunk gives opaque pixels.
        // Decode() checks the alpha data first. Each macroblock row then makes its alpha rows final before it writes the color rows.
        // Thus each color row can join its alpha row when it is written.
        using AlphaDecoder alphaDecoder = alphaData is null
            ? null
            : new AlphaDecoder(
                width,
                (int)info.Height,
                alphaData,
                info.Features.AlphaChunkHeader,
                this.memoryAllocator,
                this.configuration,
                segmentIntegrityHandling);

        alphaDecoder?.Decode();

        WebpColorConverterBase colorConverter = WebpColorConverterBase.GetConverter(WebpColorType.Yuv);
        using YuvToRgbConverter<TPixel> writer =
            new(this.configuration, this.memoryAllocator, pixels, width, alphaDecoder?.Alpha, colorConverter, colorProfileConverter);

        this.ParseFrame(decoder, writer, alphaDecoder, segmentIntegrityHandling);
        return writer.RowsWritten;
    }

    /// <summary>
    /// Decodes the macroblock rows of the frame.
    /// </summary>
    /// <remarks>
    /// As in libwebp, the decode stops at the first macroblock row whose data ends early. The method keeps the rows before it.
    /// </remarks>
    /// <param name="dec">The decoder.</param>
    /// <param name="writer">The writer of the destination rows.</param>
    /// <param name="alphaDecoder">The alpha decoder, or null when the image has no ALPH chunk.</param>
    /// <param name="segmentIntegrityHandling">The image data integrity mode. It controls data that ends early.</param>
    private void ParseFrame<TPixel>(
        Vp8Decoder dec,
        YuvToRgbConverter<TPixel> writer,
        AlphaDecoder alphaDecoder,
        SegmentIntegrityHandling segmentIntegrityHandling)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // The per-column state is in pooled buffers that live for the whole frame, so the spans are taken once.
        Span<Vp8MacroBlockData> macroBlockData = dec.MacroBlockData.GetSpan();
        Span<Vp8MacroBlock> macroBlockInfo = dec.MacroBlockInfo.GetSpan();
        Span<Vp8FilterInfo> filterInfo = dec.FilterInfo.GetSpan();
        Span<byte> intraT = dec.IntraT.GetSpan();
        for (dec.MbY = 0; dec.MbY < dec.BottomRightMbY; ++dec.MbY)
        {
            // Parse bitstream for this row.
            long bitreaderIdx = dec.MbY & dec.NumPartsMinusOne;
            Vp8BitReader bitreader = dec.Vp8BitReaders[bitreaderIdx];

            // Parse intra mode mode row.
            for (int mbX = 0; mbX < dec.MbWidth; ++mbX)
            {
                ParseIntraMode(dec, ref macroBlockData[mbX], intraT.Slice(4 * mbX, 4), this.bitReader);
            }

            // RFC 6386, section 9.11, puts the prediction data of all macroblocks in the first partition. When the partition ends before the
            // intra modes of the row are complete, the data is truncated. As in libwebp, the decode stops here.
            if (this.bitReader.Eof)
            {
                segmentIntegrityHandling.ThrowOrIgnoreImageDataError("The VP8 first partition ends before the last macroblock row.");
                return;
            }

            while (dec.MbX < dec.MbWidth)
            {
                int mbX = dec.MbX;
                DecodeMacroBlock(dec, bitreader, ref macroBlockInfo[mbX], ref macroBlockData[mbX], ref filterInfo[mbX]);

                // RFC 6386, section 9.5, puts the DCT tokens of each macroblock row in one token partition. When that partition ends before the
                // macroblock is complete, the data is truncated. As in libwebp, the decode stops here.
                if (bitreader.Eof)
                {
                    segmentIntegrityHandling.ThrowOrIgnoreImageDataError("The VP8 token partition ends before the last macroblock.");
                    return;
                }

                ++dec.MbX;
            }

            // Prepare for next scanline.
            InitScanline(dec);

            // Reconstruct, filter and emit the row.
            ReconstructRow(dec);
            FinishRow(dec, writer, alphaDecoder);
        }
    }

    /// <summary>
    /// Reads the segment, the skip flag and the luma and chroma prediction modes of one macroblock from the first partition.
    /// The modes go to the macroblock data. The 4x4 modes also update the top and left mode contexts.
    /// </summary>
    /// <param name="dec">The decoder.</param>
    /// <param name="block">The macroblock data of the column.</param>
    /// <param name="top">The 4 top intra modes of the column.</param>
    /// <param name="br">The reader of the first partition.</param>
    private static void ParseIntraMode(Vp8Decoder dec, ref Vp8MacroBlockData block, Span<byte> top, Vp8BitReader br)
    {
        // The arithmetic state stays in locals for the macroblock, so the JIT can keep it in registers. A field of the reader stays in memory, and
        // each bit then waits for a store and a load.
        br.LoadState(out ulong value, out int bits, out uint range);
        Span<byte> left = dec.IntraL;

        if (dec.SegmentHeader.UpdateMap)
        {
            // Hardcoded tree parsing.
            uint[] segments = dec.Probabilities.Segments;
            block.Segment = Vp8BitReader.GetBit(br, ref value, ref bits, ref range, (int)segments[0]) == 0
                ? (byte)Vp8BitReader.GetBit(br, ref value, ref bits, ref range, (int)segments[1])
                : (byte)(Vp8BitReader.GetBit(br, ref value, ref bits, ref range, (int)segments[2]) + 2);
        }
        else
        {
            // default for intra
            block.Segment = 0;
        }

        if (dec.UseSkipProbability)
        {
            block.Skip = Vp8BitReader.GetBit(br, ref value, ref bits, ref range, dec.SkipProbability) == 1;
        }

        block.IsI4x4 = Vp8BitReader.GetBit(br, ref value, ref bits, ref range, 145) == 0;
        if (!block.IsI4x4)
        {
            // Hardcoded 16x16 intra-mode decision tree.
            int yMode;
            if (Vp8BitReader.GetBit(br, ref value, ref bits, ref range, 156) != 0)
            {
                yMode = Vp8BitReader.GetBit(br, ref value, ref bits, ref range, 128) != 0
                    ? (int)IntraPredictionMode.TrueMotion
                    : (int)IntraPredictionMode.HPrediction;
            }
            else if (Vp8BitReader.GetBit(br, ref value, ref bits, ref range, 163) != 0)
            {
                yMode = (int)IntraPredictionMode.VPrediction;
            }
            else
            {
                yMode = (int)IntraPredictionMode.DcPrediction;
            }

            block.Modes[0] = (byte)yMode;

            // The 4 left and the 4 top contexts get the mode. One 4-byte store writes each of them.
            uint modes4 = (uint)yMode * 0x01010101u;
            Unsafe.WriteUnaligned(ref MemoryMarshal.GetReference(left), modes4);
            Unsafe.WriteUnaligned(ref MemoryMarshal.GetReference(top), modes4);
        }
        else
        {
            // The probabilities of the top and left modes are 9 bytes at ((top * 10) + left) * 9. The modes are less than 10, so each read is in range.
            ref byte probabilities = ref MemoryMarshal.GetReference(WebpLookupTables.ModesProba);
            ref sbyte tree = ref MemoryMarshal.GetReference(WebpConstants.YModesIntra4);
            ref byte modes = ref block.Modes[0];
            for (int y = 0; y < 4; y++)
            {
                int yMode = left[y];
                for (int x = 0; x < 4; x++)
                {
                    ref byte prob = ref Unsafe.Add(ref probabilities, (uint)(((top[x] * WebpConstants.NumBModes) + yMode) * 9));
                    int i = Unsafe.Add(ref tree, (uint)Vp8BitReader.GetBit(br, ref value, ref bits, ref range, prob));
                    while (i > 0)
                    {
                        i = Unsafe.Add(ref tree, (uint)((2 * i) + Vp8BitReader.GetBit(br, ref value, ref bits, ref range, Unsafe.Add(ref prob, (uint)i))));
                    }

                    yMode = -i;
                    top[x] = (byte)yMode;
                }

                // The 4 top modes are the modes of this block row. One 4-byte copy stores them.
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref modes, (uint)(4 * y)), Unsafe.ReadUnaligned<uint>(ref MemoryMarshal.GetReference(top)));
                left[y] = (byte)yMode;
            }
        }

        // Hardcoded UVMode decision tree.
        if (Vp8BitReader.GetBit(br, ref value, ref bits, ref range, 142) == 0)
        {
            block.UvMode = 0;
        }
        else if (Vp8BitReader.GetBit(br, ref value, ref bits, ref range, 114) == 0)
        {
            block.UvMode = 2;
        }
        else
        {
            block.UvMode = Vp8BitReader.GetBit(br, ref value, ref bits, ref range, 183) != 0 ? (byte)1 : (byte)3;
        }

        br.StoreState(value, bits, range);
    }

    /// <summary>
    /// Prepares the decoder for the next macroblock row. It clears the left non-zero context and the left intra modes, and sets the column to 0.
    /// </summary>
    /// <param name="dec">The decoder.</param>
    private static void InitScanline(Vp8Decoder dec)
    {
        dec.LeftMacroBlock = default;

        // The 4 left intra modes are one 4-byte store.
        Unsafe.WriteUnaligned(ref MemoryMarshal.GetReference(dec.IntraL), 0U);
        dec.MbX = 0;
    }

    /// <summary>
    /// Reconstructs the current macroblock row. For each macroblock, it predicts the samples, adds the inverse transform of the residuals,
    /// and copies the result to the Y, U and V caches. Samples outside the image use the fixed border values 127 above and 129 to the left.
    /// </summary>
    /// <param name="dec">The decoder.</param>
    private static void ReconstructRow(Vp8Decoder dec)
    {
        int mby = dec.MbY;
        const int yOff = (WebpConstants.Bps * 1) + 8;
        const int uOff = yOff + (WebpConstants.Bps * 16) + WebpConstants.Bps;
        const int vOff = uOff + 16;

        Span<byte> yuv = dec.YuvBuffer.Memory.Span;
        Span<byte> yDst = yuv[yOff..];
        Span<byte> uDst = yuv[uOff..];
        Span<byte> vDst = yuv[vOff..];
        ref byte yRef = ref MemoryMarshal.GetReference(yDst);
        ref byte uRef = ref MemoryMarshal.GetReference(uDst);
        ref byte vRef = ref MemoryMarshal.GetReference(vDst);

        // Initialize left-most block. The left samples are the column before each block, so the refs start one sample before the blocks and
        // step down one row at a time.
        ref byte yLeft = ref Unsafe.Subtract(ref yRef, (nuint)1);
        for (nuint i = 0; i < 16; i++)
        {
            Unsafe.Add(ref yLeft, i * WebpConstants.Bps) = 129;
        }

        ref byte uLeft = ref Unsafe.Subtract(ref uRef, (nuint)1);
        ref byte vLeft = ref Unsafe.Subtract(ref vRef, (nuint)1);
        for (nuint i = 0; i < 8; i++)
        {
            Unsafe.Add(ref uLeft, i * WebpConstants.Bps) = 129;
            Unsafe.Add(ref vLeft, i * WebpConstants.Bps) = 129;
        }

        // Init top-left sample on left column too.
        if (mby > 0)
        {
            yuv[yOff - 1 - WebpConstants.Bps] = yuv[uOff - 1 - WebpConstants.Bps] = yuv[vOff - 1 - WebpConstants.Bps] = 129;
        }
        else
        {
            // We only need to do this init once at block (0,0).
            // Afterward, it remains valid for the whole topmost row.
            // The top rows are the top-left sample, the 16 top samples and, for luma, the 4 top-right samples.
            yuv.Slice(yOff - WebpConstants.Bps - 1, 16 + 4 + 1).Fill(127);
            yuv.Slice(uOff - WebpConstants.Bps - 1, 8 + 1).Fill(127);
            yuv.Slice(vOff - WebpConstants.Bps - 1, 8 + 1).Fill(127);
        }

        InlineArray16<int> scratchBuffer = default;
        Span<int> scratch = scratchBuffer;

        // The coefficients, the per-column state and the caches are the same for each macroblock of the row.
        Span<short> rowCoefficients = dec.Coefficients.GetSpan();
        Span<Vp8MacroBlockData> macroBlockData = dec.MacroBlockData.GetSpan();
        ref byte topSamples = ref MemoryMarshal.GetReference(dec.YuvTopSamples.GetSpan());
        ref byte cacheYRef = ref MemoryMarshal.GetReference(dec.CacheY.Memory.Span);
        ref byte cacheURef = ref MemoryMarshal.GetReference(dec.CacheU.Memory.Span);
        ref byte cacheVRef = ref MemoryMarshal.GetReference(dec.CacheV.Memory.Span);
        nuint cacheYStride = (uint)dec.CacheYStride;
        nuint cacheUvStride = (uint)dec.CacheUvStride;

        // Reconstruct one row.
        for (int mbx = 0; mbx < dec.MbWidth; mbx++)
        {
            ref Vp8MacroBlockData block = ref macroBlockData[mbx];

            // Rotate in the left samples from previously decoded block. We move four
            // pixels at a time for alignment reason, and because of in-loop filter.
            if (mbx > 0)
            {
                // Each row moves its last 4 samples to the 4 samples before the row, with one 4-byte read and write. The row before the block is the
                // top row, so it moves too. The row refs start at that top row and step down, so all offsets are unsigned.
                ref byte yRow = ref Unsafe.Subtract(ref yRef, (nuint)WebpConstants.Bps);
                for (int i = 0; i < 17; i++)
                {
                    Unsafe.WriteUnaligned(ref Unsafe.Subtract(ref yRow, (nuint)4), Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref yRow, (nuint)12)));
                    yRow = ref Unsafe.Add(ref yRow, (nuint)WebpConstants.Bps);
                }

                ref byte uRow = ref Unsafe.Subtract(ref uRef, (nuint)WebpConstants.Bps);
                ref byte vRow = ref Unsafe.Subtract(ref vRef, (nuint)WebpConstants.Bps);
                for (int i = 0; i < 9; i++)
                {
                    Unsafe.WriteUnaligned(ref Unsafe.Subtract(ref uRow, (nuint)4), Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref uRow, (nuint)4)));
                    Unsafe.WriteUnaligned(ref Unsafe.Subtract(ref vRow, (nuint)4), Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref vRow, (nuint)4)));
                    uRow = ref Unsafe.Add(ref uRow, (nuint)WebpConstants.Bps);
                    vRow = ref Unsafe.Add(ref vRow, (nuint)WebpConstants.Bps);
                }
            }

            // Bring top samples into the cache. The top samples of a column are 16 Y, 8 U and 8 V samples at fixed offsets.
            ref byte topY = ref Unsafe.Add(ref topSamples, (uint)(mbx * Vp8Decoder.TopSamplesPerMacroBlock));
            ref byte topU = ref Unsafe.Add(ref topY, (nuint)Vp8Decoder.TopSamplesUOffset);
            ref byte topV = ref Unsafe.Add(ref topY, (nuint)Vp8Decoder.TopSamplesVOffset);
            Span<short> coeffs = rowCoefficients.Slice(mbx * Vp8Decoder.CoefficientsPerMacroBlock, Vp8Decoder.CoefficientsPerMacroBlock);
            uint bits = block.NonZeroY;
            if (mby > 0)
            {
                // The top samples are 16 luma and 2 x 8 chroma bytes. Fixed-size loads and stores copy them without a call to Memmove.
                Unsafe.WriteUnaligned(ref Unsafe.Subtract(ref yRef, (nuint)WebpConstants.Bps), Unsafe.ReadUnaligned<Vector128<byte>>(ref topY));
                Unsafe.WriteUnaligned(ref Unsafe.Subtract(ref uRef, (nuint)WebpConstants.Bps), Unsafe.ReadUnaligned<ulong>(ref topU));
                Unsafe.WriteUnaligned(ref Unsafe.Subtract(ref vRef, (nuint)WebpConstants.Bps), Unsafe.ReadUnaligned<ulong>(ref topV));
            }

            // Predict and add residuals.
            if (block.IsI4x4)
            {
                Span<byte> topRight = yuv[(yOff - WebpConstants.Bps + 16)..];
                if (mby > 0)
                {
                    if (mbx >= dec.MbWidth - 1)
                    {
                        // On rightmost border. The 4 top-right samples repeat the last top sample, with one 4-byte store.
                        Unsafe.WriteUnaligned(ref MemoryMarshal.GetReference(topRight), 0x01010101U * Unsafe.Add(ref topY, (nuint)15));
                    }
                    else
                    {
                        // The 4 top-right samples are the first 4 top Y samples of the next column, with one 4-byte copy.
                        Unsafe.WriteUnaligned(
                            ref MemoryMarshal.GetReference(topRight),
                            Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref topY, (nuint)Vp8Decoder.TopSamplesPerMacroBlock)));
                    }
                }

                // Replicate the top-right pixels below.
                Span<uint> topRightUint = MemoryMarshal.Cast<byte, uint>(yuv[(yOff - WebpConstants.Bps + 16)..]);
                topRightUint[WebpConstants.Bps] = topRightUint[2 * WebpConstants.Bps] = topRightUint[3 * WebpConstants.Bps] = topRightUint[0];

                // Predict and add residuals for all 4x4 blocks in turn.
                for (int n = 0; n < 16; ++n, bits <<= 2)
                {
                    int offset = yOff + WebpConstants.Scan[n];
                    Span<byte> dst = yuv[offset..];
                    ref byte blockRef = ref MemoryMarshal.GetReference(dst);
                    switch (block.Modes[n])
                    {
                        case 0:
                            LossyUtils.DC4(ref blockRef);
                            break;
                        case 1:
                            LossyUtils.TM4(ref blockRef);
                            break;
                        case 2:
                            LossyUtils.VE4(ref blockRef);
                            break;
                        case 3:
                            LossyUtils.HE4(ref blockRef);
                            break;
                        case 4:
                            LossyUtils.RD4(ref blockRef);
                            break;
                        case 5:
                            LossyUtils.VR4(ref blockRef);
                            break;
                        case 6:
                            LossyUtils.LD4(ref blockRef);
                            break;
                        case 7:
                            LossyUtils.VL4(ref blockRef);
                            break;
                        case 8:
                            LossyUtils.HD4(ref blockRef);
                            break;
                        case 9:
                            LossyUtils.HU4(ref blockRef);
                            break;
                    }

                    DoTransform(bits, coeffs[(n * 16)..], dst, scratch);
                }
            }
            else
            {
                // 16x16
                switch (CheckMode(mbx, mby, block.Modes[0]))
                {
                    case 0:
                        LossyUtils.DC16(ref yRef);
                        break;
                    case 1:
                        LossyUtils.TM16(ref yRef);
                        break;
                    case 2:
                        LossyUtils.VE16(ref yRef);
                        break;
                    case 3:
                        LossyUtils.HE16(ref yRef);
                        break;
                    case 4:
                        LossyUtils.DC16NoTop(ref yRef);
                        break;
                    case 5:
                        LossyUtils.DC16NoLeft(ref yRef);
                        break;
                    case 6:
                        LossyUtils.DC16NoTopLeft(ref yRef);
                        break;
                }

                if (bits != 0)
                {
                    for (int n = 0; n < 16; ++n, bits <<= 2)
                    {
                        DoTransform(bits, coeffs[(n * 16)..], yDst[WebpConstants.Scan[n]..], scratch);
                    }
                }
            }

            // Chroma
            uint bitsUv = block.NonZeroUv;
            switch (CheckMode(mbx, mby, block.UvMode))
            {
                case 0:
                    LossyUtils.DC8uv(ref uRef);
                    LossyUtils.DC8uv(ref vRef);
                    break;
                case 1:
                    LossyUtils.TM8uv(ref uRef);
                    LossyUtils.TM8uv(ref vRef);
                    break;
                case 2:
                    LossyUtils.VE8uv(ref uRef);
                    LossyUtils.VE8uv(ref vRef);
                    break;
                case 3:
                    LossyUtils.HE8uv(ref uRef);
                    LossyUtils.HE8uv(ref vRef);
                    break;
                case 4:
                    LossyUtils.DC8uvNoTop(ref uRef);
                    LossyUtils.DC8uvNoTop(ref vRef);
                    break;
                case 5:
                    LossyUtils.DC8uvNoLeft(ref uRef);
                    LossyUtils.DC8uvNoLeft(ref vRef);
                    break;
                case 6:
                    LossyUtils.DC8uvNoTopLeft(ref uRef);
                    LossyUtils.DC8uvNoTopLeft(ref vRef);
                    break;
            }

            DoUVTransform(bitsUv, coeffs[(16 * 16)..], uDst, scratch);
            DoUVTransform(bitsUv >> 8, coeffs[(20 * 16)..], vDst, scratch);

            // Stash away top samples for next block.
            if (mby < dec.MbHeight - 1)
            {
                Unsafe.WriteUnaligned(ref topY, Unsafe.ReadUnaligned<Vector128<byte>>(ref Unsafe.Add(ref yRef, (nuint)(15 * WebpConstants.Bps))));
                Unsafe.WriteUnaligned(ref topU, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref uRef, (nuint)(7 * WebpConstants.Bps))));
                Unsafe.WriteUnaligned(ref topV, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref vRef, (nuint)(7 * WebpConstants.Bps))));
            }

            // Copy the reconstructed samples to the caches. The macroblock is 16 rows of 16 luma bytes and 8 rows of 8 bytes for each chroma
            // plane, so each row is one fixed-size load and store. The cache rows are CacheYStride = 16 * MbWidth and CacheUvStride = 8 * MbWidth
            // bytes wide, so each row of the macroblock fits in its cache row.
            ref byte ySrc = ref yRef;
            ref byte yOut = ref Unsafe.Add(ref cacheYRef, (uint)(dec.CacheYOffset + (mbx * 16)));
            for (int j = 0; j < 16; j++)
            {
                Unsafe.WriteUnaligned(ref yOut, Unsafe.ReadUnaligned<Vector128<byte>>(ref ySrc));
                ySrc = ref Unsafe.Add(ref ySrc, (nuint)WebpConstants.Bps);
                yOut = ref Unsafe.Add(ref yOut, cacheYStride);
            }

            ref byte uSrc = ref uRef;
            ref byte vSrc = ref vRef;
            nuint uvOffset = (uint)(dec.CacheUvOffset + (mbx * 8));
            ref byte uOut = ref Unsafe.Add(ref cacheURef, uvOffset);
            ref byte vOut = ref Unsafe.Add(ref cacheVRef, uvOffset);
            for (int j = 0; j < 8; j++)
            {
                Unsafe.WriteUnaligned(ref uOut, Unsafe.ReadUnaligned<ulong>(ref uSrc));
                Unsafe.WriteUnaligned(ref vOut, Unsafe.ReadUnaligned<ulong>(ref vSrc));
                uSrc = ref Unsafe.Add(ref uSrc, (nuint)WebpConstants.Bps);
                vSrc = ref Unsafe.Add(ref vSrc, (nuint)WebpConstants.Bps);
                uOut = ref Unsafe.Add(ref uOut, cacheUvStride);
                vOut = ref Unsafe.Add(ref vOut, cacheUvStride);
            }
        }
    }

    /// <summary>
    /// Applies the loop filter to the macroblocks of the current row that are in the filter range.
    /// </summary>
    /// <param name="dec">The decoder.</param>
    private static void FilterRow(Vp8Decoder dec)
    {
        // The filter strengths and the caches are the same for each macroblock of the row, so the method takes them once.
        int mby = dec.MbY;
        Span<Vp8FilterInfo> filterInfo = dec.FilterInfo.GetSpan();
        ref byte cacheY = ref MemoryMarshal.GetReference(dec.CacheY.Memory.Span);
        ref byte cacheU = ref MemoryMarshal.GetReference(dec.CacheU.Memory.Span);
        ref byte cacheV = ref MemoryMarshal.GetReference(dec.CacheV.Memory.Span);
        for (int mbx = dec.TopLeftMbX; mbx < dec.BottomRightMbX; ++mbx)
        {
            DoFilter(dec, filterInfo[mbx], mbx, mby, ref cacheY, ref cacheU, ref cacheV);
        }
    }

    /// <summary>
    /// Applies the loop filter to one macroblock in the caches. It filters the left and top macroblock edges, except at the image border,
    /// and the inner 4x4 block edges when the macroblock uses inner filtering. The simple filter changes only the luma samples.
    /// </summary>
    /// <param name="dec">The decoder.</param>
    /// <param name="filterInfo">The filter strength of the macroblock.</param>
    /// <param name="mbx">The macroblock column.</param>
    /// <param name="mby">The macroblock row.</param>
    /// <param name="cacheY">The first sample of the luma cache.</param>
    /// <param name="cacheU">The first sample of the U cache.</param>
    /// <param name="cacheV">The first sample of the V cache.</param>
    private static void DoFilter(Vp8Decoder dec, Vp8FilterInfo filterInfo, int mbx, int mby, ref byte cacheY, ref byte cacheU, ref byte cacheV)
    {
        int limit = filterInfo.Limit;
        if (limit == 0)
        {
            return;
        }

        // The filters get the first sample of the macroblock in each cache. The cache offsets keep the rows above the macroblock row, and the
        // macroblock columns before it, in the caches, so each filter steps from that sample with unsigned offsets.
        int iLevel = filterInfo.InnerLevel;
        nuint yBps = (uint)dec.CacheYStride;
        ref byte y = ref Unsafe.Add(ref cacheY, (uint)(dec.CacheYOffset + (mbx * 16)));
        switch (dec.Filter)
        {
            case LoopFilter.Simple:
            {
                if (mbx > 0)
                {
                    LossyUtils.SimpleHFilter16(ref y, yBps, limit + 4);
                }

                if (filterInfo.UseInnerFiltering)
                {
                    LossyUtils.SimpleHFilter16i(ref y, yBps, limit);
                }

                if (mby > 0)
                {
                    LossyUtils.SimpleVFilter16(ref y, yBps, limit + 4);
                }

                if (filterInfo.UseInnerFiltering)
                {
                    LossyUtils.SimpleVFilter16i(ref y, yBps, limit);
                }

                break;
            }

            case LoopFilter.Complex:
            {
                nuint uvBps = (uint)dec.CacheUvStride;
                nuint uvOffset = (uint)(dec.CacheUvOffset + (mbx * 8));
                ref byte u = ref Unsafe.Add(ref cacheU, uvOffset);
                ref byte v = ref Unsafe.Add(ref cacheV, uvOffset);
                int hevThresh = filterInfo.HighEdgeVarianceThreshold;
                if (mbx > 0)
                {
                    LossyUtils.HFilter16(ref y, yBps, limit + 4, iLevel, hevThresh);
                    LossyUtils.HFilter8(ref u, ref v, uvBps, limit + 4, iLevel, hevThresh);
                }

                if (filterInfo.UseInnerFiltering)
                {
                    LossyUtils.HFilter16i(ref y, yBps, limit, iLevel, hevThresh);
                    LossyUtils.HFilter8i(ref u, ref v, uvBps, limit, iLevel, hevThresh);
                }

                if (mby > 0)
                {
                    LossyUtils.VFilter16(ref y, yBps, limit + 4, iLevel, hevThresh);
                    LossyUtils.VFilter8(ref u, ref v, uvBps, limit + 4, iLevel, hevThresh);
                }

                if (filterInfo.UseInnerFiltering)
                {
                    LossyUtils.VFilter16i(ref y, yBps, limit, iLevel, hevThresh);
                    LossyUtils.VFilter8i(ref u, ref v, uvBps, limit, iLevel, hevThresh);
                }

                break;
            }
        }
    }

    /// <summary>
    /// Filters the current macroblock row and emits the rows that are complete.
    /// </summary>
    /// <param name="dec">The decoder.</param>
    /// <param name="writer">The writer of the destination rows.</param>
    /// <param name="alphaDecoder">The alpha decoder, or null when the image has no ALPH chunk.</param>
    private static void FinishRow<TPixel>(Vp8Decoder dec, YuvToRgbConverter<TPixel> writer, AlphaDecoder alphaDecoder)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int extraYRows = WebpConstants.FilterExtraRows[(int)dec.Filter];
        int ySize = extraYRows * dec.CacheYStride;
        int uvSize = extraYRows / 2 * dec.CacheUvStride;
        Span<byte> yDst = dec.CacheY.Memory.Span;
        Span<byte> uDst = dec.CacheU.Memory.Span;
        Span<byte> vDst = dec.CacheV.Memory.Span;
        int mby = dec.MbY;
        bool isFirstRow = mby == 0;
        bool isLastRow = mby >= dec.BottomRightMbY - 1;
        bool filterRow = dec.Filter != LoopFilter.None && dec.MbY >= dec.TopLeftMbY && dec.MbY <= dec.BottomRightMbY;

        if (filterRow)
        {
            FilterRow(dec);
        }

        // A row after the first starts with the extra rows above it, which the filter of this row can change. The first row starts at the
        // offset of the cache, after the space of the extra rows.
        int yStart = mby * 16;
        int yEnd = (mby + 1) * 16;
        Span<byte> y = yDst;
        Span<byte> u = uDst;
        Span<byte> v = vDst;
        if (!isFirstRow)
        {
            yStart -= extraYRows;
        }
        else
        {
            y = yDst[dec.CacheYOffset..];
            u = uDst[dec.CacheUvOffset..];
            v = vDst[dec.CacheUvOffset..];
        }

        if (!isLastRow)
        {
            yEnd -= extraYRows;
        }

        // The last macroblock row can reach below the picture.
        int height = (int)dec.PictureHeader.Height;
        if (yEnd > height)
        {
            yEnd = height;
        }

        if (yStart < yEnd)
        {
            // As in libwebp, the alpha rows of the color rows are made final first. The writer reads rows below yEnd only.
            alphaDecoder?.DecodeRows(yEnd);
            EmitRgb(dec, y, u, v, yStart, yEnd, writer);
        }

        // Rotate top samples if needed.
        if (!isLastRow)
        {
            yDst.Slice(16 * dec.CacheYStride, ySize).CopyTo(dec.CacheY.Memory.Span);
            uDst.Slice(8 * dec.CacheUvStride, uvSize).CopyTo(dec.CacheU.Memory.Span);
            vDst.Slice(8 * dec.CacheUvStride, uvSize).CopyTo(dec.CacheV.Memory.Span);
        }
    }

    /// <summary>
    /// Upsamples the luma rows of the current macroblock row and writes each finished row to the destination.
    /// </summary>
    /// <remarks>
    /// The upsampler needs the chroma of the next row. Thus each call finishes the last row of the previous call, and leaves
    /// its own last row for the next call. Only the call for the last macroblock row finishes all rows.
    /// </remarks>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="dec">The decoder.</param>
    /// <param name="curY">The luma samples, from row <paramref name="yStart"/>. The rows have a stride of <see cref="Vp8Decoder.CacheYStride"/>.</param>
    /// <param name="curU">The U samples of the same rows. The rows have a stride of <see cref="Vp8Decoder.CacheUvStride"/>.</param>
    /// <param name="curV">The V samples of the same rows, with the stride of <paramref name="curU"/>.</param>
    /// <param name="yStart">The first picture row of the samples.</param>
    /// <param name="yEnd">The picture row after the last row of the samples.</param>
    /// <param name="writer">The writer of the destination rows.</param>
    private static void EmitRgb<TPixel>(
        Vp8Decoder dec,
        Span<byte> curY,
        Span<byte> curU,
        Span<byte> curV,
        int yStart,
        int yEnd,
        YuvToRgbConverter<TPixel> writer)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Span<byte> tmpYBuffer = dec.TmpYBuffer.Memory.Span;
        Span<byte> tmpUBuffer = dec.TmpUBuffer.Memory.Span;
        Span<byte> tmpVBuffer = dec.TmpVBuffer.Memory.Span;
        Span<byte> topU = tmpUBuffer;
        Span<byte> topV = tmpVBuffer;
        int width = (int)dec.PictureHeader.Width;
        int uvw = (width + 1) >> 1;
        int yStride = dec.CacheYStride;
        int uvStride = dec.CacheUvStride;
        int y = yStart;

        if (y == 0)
        {
            // First line is special cased. We mirror the u/v samples at boundary.
            writer.WriteRows(0, curY, default, curU, curV, curU, curV);
        }
        else
        {
            // We can finish the left-over line from previous call.
            writer.WriteRows(y - 1, tmpYBuffer, curY, topU, topV, curU, curV);
        }

        // Loop over each output pairs of row.
        int yStride2 = 2 * yStride;
        for (; y + 2 < yEnd; y += 2)
        {
            topU = curU;
            topV = curV;
            curU = curU[uvStride..];
            curV = curV[uvStride..];
            writer.WriteRows(y + 1, curY[yStride..], curY[yStride2..], topU, topV, curU, curV);
            curY = curY[yStride2..];
        }

        // Move to last row.
        curY = curY[yStride..];
        if (yEnd < (int)dec.PictureHeader.Height)
        {
            // Save the unfinished samples for next call (as we're not done yet).
            curY[..width].CopyTo(tmpYBuffer);
            curU[..uvw].CopyTo(tmpUBuffer);
            curV[..uvw].CopyTo(tmpVBuffer);
        }
        else if ((yEnd & 1) == 0)
        {
            // Process the very last row of even-sized picture.
            writer.WriteRows(y + 1, curY, default, curU, curV, curU, curV);
        }
    }

    /// <summary>
    /// Adds the inverse transform of one 4x4 luma block to the predicted samples. The top 2 bits of <paramref name="bits"/> select the transform:
    /// 3 is the full transform, 2 is the transform of the first 3 coefficients in zigzag order, 1 is the DC-only transform, and 0 adds nothing.
    /// </summary>
    /// <param name="bits">The non-zero code of the block in the top 2 bits.</param>
    /// <param name="src">The 16 dequantized coefficients.</param>
    /// <param name="dst">The predicted samples. The row stride is <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="scratch">A scratch buffer of 16 values for the full transform.</param>
    private static void DoTransform(uint bits, Span<short> src, Span<byte> dst, Span<int> scratch)
    {
        switch (bits >> 30)
        {
            case 3:
                LossyUtils.TransformOne(src, dst, scratch);
                break;
            case 2:
                LossyUtils.TransformAc3(src, dst);
                break;
            case 1:
                LossyUtils.TransformDc(src, dst);
                break;
        }
    }

    /// <summary>
    /// Adds the inverse transform of the four 4x4 blocks of one 8x8 chroma block to the predicted samples. When only DC coefficients are not zero,
    /// it uses the DC-only transform. When all coefficients are zero, it adds nothing.
    /// </summary>
    /// <param name="bits">The non-zero codes of the four blocks in the low 8 bits, 2 bits for each block.</param>
    /// <param name="src">The 64 dequantized coefficients of the four blocks.</param>
    /// <param name="dst">The predicted samples. The row stride is <see cref="WebpConstants.Bps"/>.</param>
    /// <param name="scratch">A scratch buffer of 16 values for the full transform.</param>
    private static void DoUVTransform(uint bits, Span<short> src, Span<byte> dst, Span<int> scratch)
    {
        // any non-zero coeff at all?
        if ((bits & 0xff) > 0)
        {
            // any non-zero AC coefficient?
            if ((bits & 0xaa) > 0)
            {
                LossyUtils.TransformUv(src, dst, scratch); // note we don't use the AC3 variant for U/V.
            }
            else
            {
                LossyUtils.TransformDcuv(src, dst);
            }
        }
    }

    /// <summary>
    /// Reads the residuals of the current macroblock and stores its loop filter strength. A skipped macroblock has no residuals,
    /// so the method clears its non-zero flags.
    /// </summary>
    /// <param name="dec">The decoder.</param>
    /// <param name="bitreader">The bit reader of the token partition of the current row.</param>
    /// <param name="macroBlock">The non-zero context of the current macroblock column.</param>
    /// <param name="blockData">The macroblock data of the current macroblock.</param>
    /// <param name="filterInfo">The filter strength of the current macroblock column. The method sets it when the loop filter is on.</param>
    private static void DecodeMacroBlock(
        Vp8Decoder dec,
        Vp8BitReader bitreader,
        ref Vp8MacroBlock macroBlock,
        ref Vp8MacroBlockData blockData,
        ref Vp8FilterInfo filterInfo)
    {
        ref Vp8MacroBlock left = ref dec.LeftMacroBlock;
        bool skip = dec.UseSkipProbability && blockData.Skip;

        if (!skip)
        {
            skip = ParseResiduals(dec, bitreader, ref macroBlock, ref blockData);
        }
        else
        {
            left.NoneZeroAcDcCoeffs = macroBlock.NoneZeroAcDcCoeffs = 0;
            if (!blockData.IsI4x4)
            {
                left.NoneZeroDcCoeffs = macroBlock.NoneZeroDcCoeffs = 0;
            }

            blockData.NonZeroY = 0;
            blockData.NonZeroUv = 0;
        }

        // Store filter info.
        if (dec.Filter != LoopFilter.None)
        {
            Vp8FilterInfo strength = dec.FilterStrength[blockData.Segment, blockData.IsI4x4 ? 1 : 0];
            strength.UseInnerFiltering |= !skip;
            filterInfo = strength;
        }
    }

    /// <summary>
    /// Reads and dequantizes the coefficients of the current macroblock. For a 16x16 prediction, it first reads the Y2 block and applies the inverse
    /// Walsh-Hadamard transform to get the luma DC coefficients. The method updates the top and left non-zero contexts and the non-zero codes
    /// of the macroblock data.
    /// </summary>
    /// <param name="dec">The decoder.</param>
    /// <param name="br">The bit reader of the token partition.</param>
    /// <param name="mb">The non-zero context of the current macroblock column.</param>
    /// <param name="block">The macroblock data of the current macroblock.</param>
    /// <returns><see langword="true"/> if all coefficients are zero; otherwise <see langword="false"/>.</returns>
    private static bool ParseResiduals(Vp8Decoder dec, Vp8BitReader br, ref Vp8MacroBlock mb, ref Vp8MacroBlockData block)
    {
        uint nonZeroY = 0;
        uint nonZeroUv = 0;
        int first;
        int dstOffset = 0;
        Vp8QuantizationMatrix q = dec.DeQuantMatrices[block.Segment];
        ref byte bands = ref MemoryMarshal.GetArrayDataReference(dec.Probabilities.Coefficients);
        int acType;
        ref Vp8MacroBlock leftMb = ref dec.LeftMacroBlock;
        Span<short> dst = dec.Coefficients.GetSpan().Slice(dec.MbX * Vp8Decoder.CoefficientsPerMacroBlock, Vp8Decoder.CoefficientsPerMacroBlock);
        dst.Clear();

        if (block.IsI4x4)
        {
            first = 0;
            acType = 3;
        }
        else
        {
            // Parse DC
            // GetCoeffs writes only the nonzero coefficients, so the DC block starts at zero.
            InlineArray16<short> dcBuffer = default;
            Span<short> dc = dcBuffer;
            int ctx = (int)(mb.NoneZeroDcCoeffs + leftMb.NoneZeroDcCoeffs);
            int nz = GetCoeffs(br, ref Unsafe.Add(ref bands, (nuint)(1 * Vp8Probabilities.TypeStride)), ctx, q.Y2Mat, 0, dc);
            mb.NoneZeroDcCoeffs = leftMb.NoneZeroDcCoeffs = (uint)(nz > 0 ? 1 : 0);
            if (nz > 1)
            {
                // More than just the DC -> perform the full transform.
                InlineArray16<int> scratch = default;
                LossyUtils.TransformWht(dc, dst, scratch);
            }
            else
            {
                // Only DC is non-zero -> inlined simplified transform.
                int dc0 = (dc[0] + 3) >> 3;
                for (int i = 0; i < 16 * 16; i += 16)
                {
                    dst[i] = (short)dc0;
                }
            }

            first = 1;
            acType = 0;
        }

        byte tnz = (byte)(mb.NoneZeroAcDcCoeffs & 0x0f);
        byte lnz = (byte)(leftMb.NoneZeroAcDcCoeffs & 0x0f);

        for (int y = 0; y < 4; y++)
        {
            int l = lnz & 1;
            uint nzCoeffs = 0;
            for (int x = 0; x < 4; x++)
            {
                int ctx = l + (tnz & 1);
                int nz = GetCoeffs(br, ref Unsafe.Add(ref bands, (uint)(acType * Vp8Probabilities.TypeStride)), ctx, q.Y1Mat, first, dst[dstOffset..]);
                l = nz > first ? 1 : 0;
                tnz = (byte)((tnz >> 1) | (l << 7));
                nzCoeffs = NzCodeBits(nzCoeffs, nz, dst[dstOffset] != 0 ? 1 : 0);
                dstOffset += 16;
            }

            tnz >>= 4;
            lnz = (byte)((lnz >> 1) | (l << 7));
            nonZeroY = (nonZeroY << 8) | nzCoeffs;
        }

        uint outTnz = tnz;
        uint outLnz = (uint)(lnz >> 4);

        for (int ch = 0; ch < 4; ch += 2)
        {
            uint nzCoeffs = 0;
            int chPlus4 = 4 + ch;
            tnz = (byte)(mb.NoneZeroAcDcCoeffs >> chPlus4);
            lnz = (byte)(leftMb.NoneZeroAcDcCoeffs >> chPlus4);
            for (int y = 0; y < 2; y++)
            {
                int l = lnz & 1;
                for (int x = 0; x < 2; x++)
                {
                    int ctx = l + (tnz & 1);
                    int nz = GetCoeffs(br, ref Unsafe.Add(ref bands, (nuint)(2 * Vp8Probabilities.TypeStride)), ctx, q.UvMat, 0, dst[dstOffset..]);
                    l = nz > 0 ? 1 : 0;
                    tnz = (byte)((tnz >> 1) | (l << 3));
                    nzCoeffs = NzCodeBits(nzCoeffs, nz, dst[dstOffset] != 0 ? 1 : 0);
                    dstOffset += 16;
                }

                tnz >>= 2;
                lnz = (byte)((lnz >> 1) | (l << 5));
            }

            // Note: we don't really need the per-4x4 details for U/V blocks.
            nonZeroUv |= nzCoeffs << (4 * ch);
            outTnz |= (uint)(tnz << 4 << ch);
            outLnz |= (uint)((lnz & 0xf0) << ch);
        }

        mb.NoneZeroAcDcCoeffs = outTnz;
        leftMb.NoneZeroAcDcCoeffs = outLnz;

        block.NonZeroY = nonZeroY;
        block.NonZeroUv = nonZeroUv;

        return (nonZeroY | nonZeroUv) == 0;
    }

    /// <summary>
    /// Reads the tokens of one 4x4 block and stores the dequantized coefficients. See RFC 6386, section 13.
    /// </summary>
    /// <remarks>
    /// The arithmetic state of the bit reader stays in locals for the block. The probabilities of token position n and context c are at
    /// <c>n * PositionStride + c * ContextStride</c> from <paramref name="probabilities"/>.
    /// </remarks>
    /// <param name="br">The bit reader of the token partition.</param>
    /// <param name="probabilities">The first probability of the block type.</param>
    /// <param name="ctx">The context of the first token.</param>
    /// <param name="dq">The dequantization factors of the DC and the AC coefficients.</param>
    /// <param name="n">The first token position.</param>
    /// <param name="coeffs">The 16 coefficients of the block, in raster order. The caller clears them.</param>
    /// <returns>The position of the last non-zero coefficient plus one.</returns>
    private static int GetCoeffs(Vp8BitReader br, ref byte probabilities, int ctx, int[] dq, int n, Span<short> coeffs)
    {
        br.LoadState(out ulong value, out int bits, out uint range);
        ref byte p = ref Unsafe.Add(ref probabilities, (uint)((n * Vp8Probabilities.PositionStride) + (ctx * Vp8Probabilities.ContextStride)));
        for (; n < 16; ++n)
        {
            if (Vp8BitReader.GetBit(br, ref value, ref bits, ref range, p) == 0)
            {
                // The previous coefficient was the last non-zero coefficient.
                break;
            }

            // A run of zero coefficients. A zero token gives context 0 to the next token.
            while (Vp8BitReader.GetBit(br, ref value, ref bits, ref range, Unsafe.Add(ref p, (nuint)1)) == 0)
            {
                p = ref Unsafe.Add(ref probabilities, (uint)(++n * Vp8Probabilities.PositionStride));
                if (n == 16)
                {
                    br.StoreState(value, bits, range);
                    return 16;
                }
            }

            // A non-zero coefficient. A value of 1 gives context 1 to the next token, and a larger value context 2.
            int v;
            ref byte next = ref Unsafe.Add(ref probabilities, (uint)((n + 1) * Vp8Probabilities.PositionStride));
            if (Vp8BitReader.GetBit(br, ref value, ref bits, ref range, Unsafe.Add(ref p, (nuint)2)) == 0)
            {
                v = 1;
                p = ref Unsafe.Add(ref next, (nuint)(1 * Vp8Probabilities.ContextStride));
            }
            else
            {
                v = GetLargeValue(br, ref value, ref bits, ref range, ref p);
                p = ref Unsafe.Add(ref next, (nuint)(2 * Vp8Probabilities.ContextStride));
            }

            int idx = n > 0 ? 1 : 0;
            coeffs[WebpConstants.Zigzag[n]] = (short)(Vp8BitReader.GetSigned(br, ref value, ref bits, ref range, v) * dq[idx]);
        }

        br.StoreState(value, bits, range);
        return n;
    }

    /// <summary>
    /// Reads the magnitude of a coefficient that is larger than 1. See RFC 6386, section 13.2.
    /// </summary>
    /// <param name="br">The bit reader of the token partition.</param>
    /// <param name="value">The value window.</param>
    /// <param name="bits">The number of valid bits below the 8-bit comparison window.</param>
    /// <param name="range">The range minus 1.</param>
    /// <param name="p">The first probability of the token.</param>
    /// <returns>The magnitude.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetLargeValue(Vp8BitReader br, ref ulong value, ref int bits, ref uint range, ref byte p)
    {
        int v;
        if (Vp8BitReader.GetBit(br, ref value, ref bits, ref range, Unsafe.Add(ref p, (nuint)3)) == 0)
        {
            if (Vp8BitReader.GetBit(br, ref value, ref bits, ref range, Unsafe.Add(ref p, (nuint)4)) == 0)
            {
                v = 2;
            }
            else
            {
                v = 3 + Vp8BitReader.GetBit(br, ref value, ref bits, ref range, Unsafe.Add(ref p, (nuint)5));
            }
        }
        else if (Vp8BitReader.GetBit(br, ref value, ref bits, ref range, Unsafe.Add(ref p, (nuint)6)) == 0)
        {
            if (Vp8BitReader.GetBit(br, ref value, ref bits, ref range, Unsafe.Add(ref p, (nuint)7)) == 0)
            {
                v = 5 + Vp8BitReader.GetBit(br, ref value, ref bits, ref range, 159);
            }
            else
            {
                v = 7 + (2 * Vp8BitReader.GetBit(br, ref value, ref bits, ref range, 165));
                v += Vp8BitReader.GetBit(br, ref value, ref bits, ref range, 145);
            }
        }
        else
        {
            int bit1 = Vp8BitReader.GetBit(br, ref value, ref bits, ref range, Unsafe.Add(ref p, (nuint)8));
            int bit0 = Vp8BitReader.GetBit(br, ref value, ref bits, ref range, Unsafe.Add(ref p, (uint)(9 + bit1)));

            // Two bits give a category from 0 to 3, so the switch below sets the table in each case.
            int cat = (2 * bit1) + bit0;
            ReadOnlySpan<byte> tab = cat switch
            {
                0 => WebpConstants.Cat3,
                1 => WebpConstants.Cat4,
                2 => WebpConstants.Cat5,
                _ => WebpConstants.Cat6,
            };

            v = 0;
            for (int i = 0; i < tab.Length; i++)
            {
                v += v + Vp8BitReader.GetBit(br, ref value, ref bits, ref range, tab[i]);
            }

            v += 3 + (8 << cat);
        }

        return v;
    }

    /// <summary>
    /// Reads the segment header from the first partition. See RFC 6386, section 9.3.
    /// </summary>
    /// <param name="proba">The probabilities. The method stores the segment tree probabilities in them when the segment map changes.</param>
    /// <returns>The segment header.</returns>
    private Vp8SegmentHeader ParseSegmentHeader(Vp8Probabilities proba)
    {
        Vp8SegmentHeader vp8SegmentHeader = new()
        {
            UseSegment = this.bitReader.ReadBool()
        };
        if (vp8SegmentHeader.UseSegment)
        {
            vp8SegmentHeader.UpdateMap = this.bitReader.ReadBool();
            bool updateData = this.bitReader.ReadBool();
            bool hasValue;
            if (updateData)
            {
                vp8SegmentHeader.AbsoluteDelta = this.bitReader.ReadBool();
                for (int i = 0; i < vp8SegmentHeader.Quantizer.Length; i++)
                {
                    hasValue = this.bitReader.ReadBool();
                    vp8SegmentHeader.Quantizer[i] = (sbyte)(hasValue ? this.bitReader.ReadSignedValue(7) : 0);
                }

                for (int i = 0; i < vp8SegmentHeader.FilterStrength.Length; i++)
                {
                    hasValue = this.bitReader.ReadBool();
                    vp8SegmentHeader.FilterStrength[i] = (sbyte)(hasValue ? this.bitReader.ReadSignedValue(6) : 0);
                }
            }

            // The segment map probabilities follow update_map, with or without new segment data. See RFC 6386, section 9.3.
            if (vp8SegmentHeader.UpdateMap)
            {
                for (int s = 0; s < proba.Segments.Length; ++s)
                {
                    hasValue = this.bitReader.ReadBool();
                    proba.Segments[s] = hasValue ? this.bitReader.ReadValue(8) : 255;
                }
            }
        }
        else
        {
            vp8SegmentHeader.UpdateMap = false;
        }

        return vp8SegmentHeader;
    }

    /// <summary>
    /// Reads the loop filter header from the first partition. See RFC 6386, section 9.4. A filter level of 0 turns the loop filter off.
    /// The method also sets the cache offsets for the extra rows that the selected filter needs.
    /// </summary>
    /// <param name="dec">The decoder.</param>
    private void ParseFilterHeader(Vp8Decoder dec)
    {
        Vp8FilterHeader vp8FilterHeader = dec.FilterHeader;
        vp8FilterHeader.LoopFilter = this.bitReader.ReadBool() ? LoopFilter.Simple : LoopFilter.Complex;
        vp8FilterHeader.FilterLevel = (int)this.bitReader.ReadValue(6);
        vp8FilterHeader.Sharpness = (int)this.bitReader.ReadValue(3);
        vp8FilterHeader.UseLfDelta = this.bitReader.ReadBool();

        dec.Filter = vp8FilterHeader.FilterLevel == 0 ? LoopFilter.None : vp8FilterHeader.LoopFilter;
        if (vp8FilterHeader.UseLfDelta)
        {
            // Update lf-delta?
            if (this.bitReader.ReadBool())
            {
                bool hasValue;
                for (int i = 0; i < vp8FilterHeader.RefLfDelta.Length; i++)
                {
                    hasValue = this.bitReader.ReadBool();
                    if (hasValue)
                    {
                        vp8FilterHeader.RefLfDelta[i] = this.bitReader.ReadSignedValue(6);
                    }
                }

                for (int i = 0; i < vp8FilterHeader.ModeLfDelta.Length; i++)
                {
                    hasValue = this.bitReader.ReadBool();
                    if (hasValue)
                    {
                        vp8FilterHeader.ModeLfDelta[i] = this.bitReader.ReadSignedValue(6);
                    }
                }
            }
        }

        int extraRows = WebpConstants.FilterExtraRows[(int)dec.Filter];
        int extraY = extraRows * dec.CacheYStride;
        int extraUv = extraRows / 2 * dec.CacheUvStride;
        dec.CacheYOffset = extraY;
        dec.CacheUvOffset = extraUv;
    }

    /// <summary>
    /// Reads the token partition sizes and creates a bit reader for each token partition.
    /// </summary>
    /// <param name="dec">The decoder.</param>
    /// <param name="segmentIntegrityHandling">The image data integrity mode. It controls partitions that end early.</param>
    /// <param name="imageExists">A value that tells if the decoder created the image before these partitions.</param>
    /// <returns><see langword="true"/> when the partitions can start. Otherwise, <see langword="false"/>.</returns>
    private bool ParsePartitions(Vp8Decoder dec, SegmentIntegrityHandling segmentIntegrityHandling, bool imageExists)
    {
        // The bit reader holds the data after the 10-byte frame header, and the first partition is at its start.
        uint size = this.bitReader.ImageDataSize - this.bitReader.PartitionLength;
        int startIdx = (int)this.bitReader.PartitionLength;
        Span<byte> sz = this.bitReader.Data.Slice(startIdx);
        int sizeLeft = (int)size;
        dec.NumPartsMinusOne = (1 << (int)this.bitReader.ReadValue(2)) - 1;
        int lastPart = dec.NumPartsMinusOne;

        // RFC 6386, section 9.5, stores a 3-byte size for each partition except the last one. Data that cannot hold these sizes is not valid.
        int lastPartMul3 = lastPart * 3;
        if (sizeLeft < lastPartMul3)
        {
            segmentIntegrityHandling.ThrowOrIgnoreImageDataError(imageExists, "The VP8 data ends before the token partition sizes.");
            return false;
        }

        int partStart = startIdx + lastPartMul3;
        sizeLeft -= lastPartMul3;
        for (int p = 0; p < lastPart; ++p)
        {
            int pSize = sz[0] | (sz[1] << 8) | (sz[2] << 16);
            if (pSize > sizeLeft)
            {
                pSize = sizeLeft;
            }

            dec.Vp8BitReaders[p] = new Vp8BitReader(this.bitReader.Data, (uint)pSize, partStart);
            partStart += pSize;
            sizeLeft -= pSize;
            sz = sz[3..];
        }

        dec.Vp8BitReaders[lastPart] = new Vp8BitReader(this.bitReader.Data, (uint)sizeLeft, partStart);

        // RFC 6386, section 7.2, keeps the bool decoder value less than the range at all times. A partition that starts with 0xFF is not valid.
        for (int p = 0; p <= lastPart; ++p)
        {
            if (!dec.Vp8BitReaders[p].IsStartValid)
            {
                segmentIntegrityHandling.ThrowOrIgnoreImageDataError(imageExists, "A VP8 token partition starts with a value that is not valid.");
                return false;
            }
        }

        // RFC 6386, section 9.5, gives the remainder of the data to the last partition. As in libwebp, an empty last partition is an error.
        // The macroblock loop keeps the rows that the other partitions can decode.
        if (sizeLeft == 0)
        {
            segmentIntegrityHandling.ThrowOrIgnoreImageDataError("The VP8 data ends before the last token partition.");
        }

        return true;
    }

    /// <summary>
    /// Reads the quantizer indices from the first partition and calculates the dequantization factors of each segment. See RFC 6386, section 9.6.
    /// Without segments, all segments share the factors of segment 0.
    /// </summary>
    /// <param name="decoder">The decoder.</param>
    private void ParseDequantizationIndices(Vp8Decoder decoder)
    {
        Vp8SegmentHeader vp8SegmentHeader = decoder.SegmentHeader;

        int baseQ0 = (int)this.bitReader.ReadValue(7);
        bool hasValue = this.bitReader.ReadBool();
        int dqy1Dc = hasValue ? this.bitReader.ReadSignedValue(4) : 0;
        hasValue = this.bitReader.ReadBool();
        int dqy2Dc = hasValue ? this.bitReader.ReadSignedValue(4) : 0;
        hasValue = this.bitReader.ReadBool();
        int dqy2Ac = hasValue ? this.bitReader.ReadSignedValue(4) : 0;
        hasValue = this.bitReader.ReadBool();
        int dquvDc = hasValue ? this.bitReader.ReadSignedValue(4) : 0;
        hasValue = this.bitReader.ReadBool();
        int dquvAc = hasValue ? this.bitReader.ReadSignedValue(4) : 0;
        for (int i = 0; i < WebpConstants.NumMbSegments; i++)
        {
            int q;
            if (vp8SegmentHeader.UseSegment)
            {
                q = vp8SegmentHeader.Quantizer[i];
                if (!vp8SegmentHeader.AbsoluteDelta)
                {
                    q += baseQ0;
                }
            }
            else
            {
                if (i > 0)
                {
                    decoder.DeQuantMatrices[i] = decoder.DeQuantMatrices[0];
                    continue;
                }

                q = baseQ0;
            }

            Vp8QuantizationMatrix m = decoder.DeQuantMatrices[i];
            m.Y1Mat[0] = WebpLookupTables.DcTable[Clip(q + dqy1Dc, 127)];
            m.Y1Mat[1] = WebpLookupTables.AcTable[Clip(q + 0, 127)];
            m.Y2Mat[0] = WebpLookupTables.DcTable[Clip(q + dqy2Dc, 127)] * 2;

            // For all x in [0..284], x*155/100 is bitwise equal to (x*101581) >> 16.
            // The smallest precision for that is '(x*6349) >> 12' but 16 is a good word size.
            m.Y2Mat[1] = (WebpLookupTables.AcTable[Clip(q + dqy2Ac, 127)] * 101581) >> 16;
            if (m.Y2Mat[1] < 8)
            {
                m.Y2Mat[1] = 8;
            }

            m.UvMat[0] = WebpLookupTables.DcTable[Clip(q + dquvDc, 117)];
            m.UvMat[1] = WebpLookupTables.AcTable[Clip(q + dquvAc, 127)];
        }
    }

    /// <summary>
    /// Reads the coefficient probability updates and the skip probability from the first partition. See RFC 6386, section 13.4.
    /// The method expands the probabilities of each band to all token positions of that band.
    /// </summary>
    /// <param name="dec">The decoder.</param>
    private void ParseProbabilities(Vp8Decoder dec)
    {
        Vp8Probabilities proba = dec.Probabilities;

        // NumBands * PositionStride is 8 * 33 = 264 bytes. The default value of an inline array is zero.
        InlineArray264<byte> bandStorage = default;
        Span<byte> bands = bandStorage;
        for (int t = 0; t < WebpConstants.NumTypes; ++t)
        {
            for (int b = 0; b < WebpConstants.NumBands; ++b)
            {
                for (int c = 0; c < WebpConstants.NumCtx; ++c)
                {
                    for (int p = 0; p < WebpConstants.NumProbas; ++p)
                    {
                        byte prob = WebpLookupTables.CoeffsUpdateProba[t, b, c, p];
                        bands[(b * Vp8Probabilities.PositionStride) + (c * Vp8Probabilities.ContextStride) + p] = (byte)(this.bitReader.GetBit(prob) != 0
                            ? this.bitReader.ReadValue(8)
                            : WebpLookupTables.DefaultCoeffsProba[t, b, c, p]);
                    }
                }
            }

            // Each token position gets the probabilities of its band.
            Span<byte> type = proba.Coefficients.AsSpan(t * Vp8Probabilities.TypeStride, Vp8Probabilities.TypeStride);
            for (int n = 0; n < Vp8Probabilities.NumPositions; ++n)
            {
                bands.Slice(WebpConstants.Vp8EncBands[n] * Vp8Probabilities.PositionStride, Vp8Probabilities.PositionStride)
                    .CopyTo(type[(n * Vp8Probabilities.PositionStride)..]);
            }
        }

        dec.UseSkipProbability = this.bitReader.ReadBool();
        if (dec.UseSkipProbability)
        {
            dec.SkipProbability = (byte)this.bitReader.ReadValue(8);
        }
    }

    /// <summary>
    /// Prepares the decoder for the macroblock loop. The method sets the range of macroblocks to filter and to decode.
    /// </summary>
    /// <param name="dec">The decoder.</param>
    private static void InitializeMacroBlockRange(Vp8Decoder dec)
    {
        Vp8PictureHeader pictureHeader = dec.PictureHeader;
        int width = (int)pictureHeader.Width;
        int height = (int)pictureHeader.Height;

        int extraPixels = WebpConstants.FilterExtraRows[(int)dec.Filter];
        if (dec.Filter == LoopFilter.Complex)
        {
            // For complex filter, we need to preserve the dependency chain.
            dec.TopLeftMbX = 0;
            dec.TopLeftMbY = 0;
        }
        else
        {
            // For simple filter, we include 'extraPixels' on the other side of the boundary,
            // since vertical or horizontal filtering of the previous macroblock can modify some abutting pixels.
            int extraShift4 = -extraPixels >> 4;
            dec.TopLeftMbX = extraShift4;
            dec.TopLeftMbY = extraShift4;
            if (dec.TopLeftMbX < 0)
            {
                dec.TopLeftMbX = 0;
            }

            if (dec.TopLeftMbY < 0)
            {
                dec.TopLeftMbY = 0;
            }
        }

        // We need some 'extra' pixels on the right/bottom.
        dec.BottomRightMbY = (height + 15 + extraPixels) >> 4;
        dec.BottomRightMbX = (width + 15 + extraPixels) >> 4;
        if (dec.BottomRightMbX > dec.MbWidth)
        {
            dec.BottomRightMbX = dec.MbWidth;
        }

        if (dec.BottomRightMbY > dec.MbHeight)
        {
            dec.BottomRightMbY = dec.MbHeight;
        }
    }

    /// <summary>
    /// Appends the 2-bit non-zero code of one block. The code selects the inverse transform. In zigzag order, the code is 3 when the last
    /// non-zero coefficient is at position 3 or later, and 2 when it is at position 1 or 2. Otherwise the code is 1 for a non-zero DC and 0 for none.
    /// </summary>
    /// <param name="nzCoeffs">The codes of the previous blocks.</param>
    /// <param name="nz">The position of the last non-zero coefficient plus one.</param>
    /// <param name="dcNz">1 if the DC coefficient is not zero; otherwise 0.</param>
    /// <returns>The codes shifted left by 2, with the new code in the low 2 bits.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static uint NzCodeBits(uint nzCoeffs, int nz, int dcNz)
    {
        nzCoeffs <<= 2;
        nzCoeffs |= nz switch
        {
            > 3 => 3,
            > 1 => 2,
            _ => (uint)dcNz
        };

        return nzCoeffs;
    }

    /// <summary>
    /// Replaces the DC prediction mode at the image border. The DC prediction then uses only the edges that exist.
    /// </summary>
    /// <param name="mbx">The macroblock column.</param>
    /// <param name="mby">The macroblock row.</param>
    /// <param name="mode">The prediction mode.</param>
    /// <returns>
    /// For the DC mode: 6 without top and left samples, 5 without left samples, 4 without top samples, or 0. For other modes: <paramref name="mode"/>.
    /// </returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int CheckMode(int mbx, int mby, int mode)
    {
        // B_DC_PRED
        if (mode == 0)
        {
            if (mbx == 0)
            {
                return mby == 0
                    ? 6 // B_DC_PRED_NOTOPLEFT
                    : 5; // B_DC_PRED_NOLEFT
            }

            return mby == 0
                ? 4 // B_DC_PRED_NOTOP
                : 0; // B_DC_PRED
        }

        return mode;
    }

    /// <summary>
    /// Clamps a value to the [0, <paramref name="max"/>] interval.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="max">The maximum value.</param>
    /// <returns>The clamped value.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int Clip(int value, int max) => Math.Clamp(value, 0, max);
}
