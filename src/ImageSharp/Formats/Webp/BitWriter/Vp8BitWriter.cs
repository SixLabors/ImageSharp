// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Formats.Webp.Lossy;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Webp.BitWriter;

/// <summary>
/// A bit writer for writing lossy webp streams.
/// </summary>
internal sealed class Vp8BitWriter : BitWriterBase
{
#pragma warning disable SA1310 // Field names should not contain underscore
    /// <summary>
    /// The DC prediction mode for a 16x16 luma block or an 8x8 chroma block.
    /// </summary>
    private const int DC_PRED = 0;

    /// <summary>
    /// The TrueMotion prediction mode for a 16x16 luma block or an 8x8 chroma block.
    /// </summary>
    private const int TM_PRED = 1;

    /// <summary>
    /// The vertical prediction mode for a 16x16 luma block or an 8x8 chroma block.
    /// </summary>
    private const int V_PRED = 2;

    /// <summary>
    /// The horizontal prediction mode for a 16x16 luma block or an 8x8 chroma block.
    /// </summary>
    private const int H_PRED = 3;

    /// <summary>
    /// The DC prediction mode for a 4x4 luma block.
    /// </summary>
    private const int B_DC_PRED = 0;

    /// <summary>
    /// The TrueMotion prediction mode for a 4x4 luma block.
    /// </summary>
    private const int B_TM_PRED = 1;

    /// <summary>
    /// The vertical prediction mode for a 4x4 luma block.
    /// </summary>
    private const int B_VE_PRED = 2;

    /// <summary>
    /// The horizontal prediction mode for a 4x4 luma block.
    /// </summary>
    private const int B_HE_PRED = 3;

    /// <summary>
    /// The down-right diagonal prediction mode for a 4x4 luma block.
    /// </summary>
    private const int B_RD_PRED = 4;

    /// <summary>
    /// The vertical-right prediction mode for a 4x4 luma block.
    /// </summary>
    private const int B_VR_PRED = 5;

    /// <summary>
    /// The down-left diagonal prediction mode for a 4x4 luma block.
    /// </summary>
    private const int B_LD_PRED = 6;

    /// <summary>
    /// The vertical-left prediction mode for a 4x4 luma block.
    /// </summary>
    private const int B_VL_PRED = 7;

    /// <summary>
    /// The horizontal-down prediction mode for a 4x4 luma block.
    /// </summary>
    private const int B_HD_PRED = 8;

    /// <summary>
    /// The horizontal-up prediction mode for a 4x4 luma block.
    /// </summary>
    private const int B_HU_PRED = 9;
#pragma warning restore SA1310 // Field names should not contain underscore

    /// <summary>
    /// The encoder that holds the headers, the probabilities and the macroblock modes to write.
    /// </summary>
    private readonly Vp8Encoder enc;

    /// <summary>
    /// Current range minus 1. After each bit, the writer keeps it in the [127, 254] interval.
    /// </summary>
    private int range;

    /// <summary>
    /// The low end of the arithmetic coder interval. It holds the bits that the writer did not flush yet.
    /// </summary>
    private int value;

    /// <summary>
    /// Number of outstanding bits.
    /// </summary>
    private int run;

    /// <summary>
    /// Number of pending bits.
    /// </summary>
    private int nbBits;

    /// <summary>
    /// The number of bytes written to the buffer.
    /// </summary>
    private uint pos;

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8BitWriter"/> class.
    /// </summary>
    /// <param name="memoryAllocator">The memory allocator for the buffer.</param>
    /// <param name="expectedSize">The expected size in bytes.</param>
    /// <param name="enc">The Vp8Encoder.</param>
    public Vp8BitWriter(MemoryAllocator memoryAllocator, int expectedSize, Vp8Encoder enc)
        : base(memoryAllocator, expectedSize)
    {
        this.range = 255 - 1;
        this.value = 0;
        this.run = 0;
        this.nbBits = -8;
        this.pos = 0;

        this.enc = enc;
    }

    /// <inheritdoc/>
    public override int NumBytes => (int)this.pos;

    /// <summary>
    /// Writes the tokens that code one block.
    /// </summary>
    /// <param name="ctx">The context of the first token.</param>
    /// <param name="residual">The residual with the coefficient type and the probabilities.</param>
    /// <param name="coeffs">The 16 coefficients of the block.</param>
    /// <returns>1 if the block has a non-zero coefficient, else 0.</returns>
    public int PutCoeffs(int ctx, Vp8Residual residual, ReadOnlySpan<short> coeffs)
    {
        residual.SetCoeffs(coeffs);
        ReadOnlySpan<byte> probas = residual.Probas;
        int n = residual.First;

        // p is the index of the first probability of (band, context). The band of the positions 0 and 1 is the position itself.
        int p = Vp8EncoderProbabilities.ProbaIndex(n, ctx);
        if (!this.PutBit(residual.Last >= 0, probas[p]))
        {
            return 0;
        }

        while (n < 16)
        {
            int c = coeffs[n++];
            bool sign = c < 0;
            int v = sign ? -c : c;
            if (!this.PutBit(v != 0, probas[p + 1]))
            {
                p = Vp8EncoderProbabilities.ProbaIndex(WebpConstants.Vp8EncBands[n], 0);
                continue;
            }

            if (!this.PutBit(v > 1, probas[p + 2]))
            {
                p = Vp8EncoderProbabilities.ProbaIndex(WebpConstants.Vp8EncBands[n], 1);
            }
            else
            {
                if (!this.PutBit(v > 4, probas[p + 3]))
                {
                    if (this.PutBit(v != 2, probas[p + 4]))
                    {
                        this.PutBit(v == 4, probas[p + 5]);
                    }
                }
                else if (!this.PutBit(v > 10, probas[p + 6]))
                {
                    if (!this.PutBit(v > 6, probas[p + 7]))
                    {
                        this.PutBit(v == 6, 159);
                    }
                    else
                    {
                        this.PutBit(v >= 9, 165);
                        this.PutBit((v & 1) == 0, 145);
                    }
                }
                else
                {
                    int mask;
                    ReadOnlySpan<byte> tab;
                    if (v < 3 + (8 << 1))
                    {
                        // Cat3 (3b)
                        this.PutBit(0, probas[p + 8]);
                        this.PutBit(0, probas[p + 9]);
                        v -= 3 + (8 << 0);
                        mask = 1 << 2;
                        tab = WebpConstants.Cat3;
                    }
                    else if (v < 3 + (8 << 2))
                    {
                        // Cat4 (4b)
                        this.PutBit(0, probas[p + 8]);
                        this.PutBit(1, probas[p + 9]);
                        v -= 3 + (8 << 1);
                        mask = 1 << 3;
                        tab = WebpConstants.Cat4;
                    }
                    else if (v < 3 + (8 << 3))
                    {
                        // Cat5 (5b)
                        this.PutBit(1, probas[p + 8]);
                        this.PutBit(0, probas[p + 10]);
                        v -= 3 + (8 << 2);
                        mask = 1 << 4;
                        tab = WebpConstants.Cat5;
                    }
                    else
                    {
                        // Cat6 (11b)
                        this.PutBit(1, probas[p + 8]);
                        this.PutBit(1, probas[p + 10]);
                        v -= 3 + (8 << 3);
                        mask = 1 << 10;
                        tab = WebpConstants.Cat6;
                    }

                    int tabIdx = 0;
                    while (mask != 0)
                    {
                        this.PutBit(v & mask, tab[tabIdx++]);
                        mask >>= 1;
                    }
                }

                p = Vp8EncoderProbabilities.ProbaIndex(WebpConstants.Vp8EncBands[n], 2);
            }

            this.PutBitUniform(sign ? 1 : 0);
            if (n == 16 || !this.PutBit(n <= residual.Last, probas[p]))
            {
                return 1;   // EOB
            }
        }

        return 1;
    }

    /// <summary>
    /// Writes recorded coefficient tokens.
    /// </summary>
    /// <param name="tokens">The tokens. Bit 15 holds the bit value. If <see cref="Vp8Residual.FixedProbaBit"/> is set, bits 0 to 7
    /// hold a constant probability. Else bits 0 to 13 hold the index of the probability in <paramref name="probas"/>.</param>
    /// <param name="probas">The final probabilities in the flat [type][band][context][proba] order.</param>
    public void PutTokens(ReadOnlySpan<ushort> tokens, ReadOnlySpan<byte> probas)
    {
        // A token shifts out at most 7 bits, because Norm is at most 7. The pending bit count starts at 0 or less. Thus the call
        // has at most (7 * tokens) / 8 + 1 flushes. Each flush adds one byte to the pending 0xFF bytes, or it writes them.
        // Thus the call writes at most the pending 0xFF bytes plus one byte for each flush. One resize before the loop lets the
        // loop write through one buffer span.
        this.BitWriterResize(this.run + ((7 * tokens.Length) >> 3) + 2);
        Span<byte> buffer = this.Buffer;

        // This loop does the same steps as PutBit for each token. The coder state is kept in locals, so that it can stay
        // in registers. The table reads need no range checks. The token recorder makes the index of a variable probability token
        // from a coefficient type, a band, a context and a probability. Thus the index is in the full probability table.
        // The renormalization runs only for a range below 127, and both renormalization tables have 128 entries.
        ref byte probasRef = ref MemoryMarshal.GetReference(probas);
        ref byte norm = ref MemoryMarshal.GetReference(WebpLookupTables.Norm);
        ref byte newRange = ref MemoryMarshal.GetReference(WebpLookupTables.NewRange);
        int range = this.range;
        int value = this.value;
        int nbBits = this.nbBits;
        int run = this.run;
        uint pos = this.pos;
        foreach (ushort token in tokens)
        {
            int proba = (token & Vp8Residual.FixedProbaBit) != 0 ? token & 0xff : Unsafe.Add(ref probasRef, (uint)(token & 0x3fff));
            int split = (range * proba) >> 8;
            if ((token >> 15) != 0)
            {
                value += split + 1;
                range -= split + 1;
            }
            else
            {
                range = split;
            }

            if (range < 127)
            {
                // Emit 'shift' bits out and renormalize.
                int shift = Unsafe.Add(ref norm, (uint)range);
                range = Unsafe.Add(ref newRange, (uint)range);
                value <<= shift;
                nbBits += shift;
                if (nbBits > 0)
                {
                    FlushByte(buffer, ref value, ref nbBits, ref run, ref pos);
                }
            }
        }

        this.range = range;
        this.value = value;
        this.nbBits = nbBits;
        this.run = run;
        this.pos = pos;
    }

    /// <summary>
    /// Resizes the buffer to write to.
    /// </summary>
    /// <param name="extraSize">The extra size in bytes needed.</param>
    public override void BitWriterResize(int extraSize)
    {
        long neededSize = this.pos + extraSize;

        // Compare against the current capacity and grow from it, so the buffer only reallocates
        // when it is actually full and grows geometrically.
        if (neededSize <= this.Capacity)
        {
            return;
        }

        this.ResizeBuffer(this.Capacity, (int)neededSize);
    }

    /// <inheritdoc/>
    public override void Finish()
    {
        this.PutBits(0, 9 - this.nbBits);
        this.nbBits = 0;   // pad with zeroes.
        this.Flush();
    }

    /// <summary>
    /// Writes the segment of a macroblock with the segment tree. The first bit selects segments 2 and 3. The second bit selects the segment in that pair.
    /// </summary>
    /// <param name="s">The segment, from 0 to 3.</param>
    /// <param name="p">The 3 segment tree probabilities.</param>
    public void PutSegment(int s, Span<byte> p)
    {
        if (this.PutBit(s >= 2, p[0]))
        {
            p = p[1..];
        }

        this.PutBit(s & 1, p[1]);
    }

    /// <summary>
    /// Writes the 16x16 luma prediction mode of a key frame macroblock with the fixed tree probabilities.
    /// </summary>
    /// <param name="mode">The prediction mode: <see cref="DC_PRED"/>, <see cref="TM_PRED"/>, <see cref="V_PRED"/> or <see cref="H_PRED"/>.</param>
    public void PutI16Mode(int mode)
    {
        if (this.PutBit(mode is TM_PRED or H_PRED, 156))
        {
            this.PutBit(mode == TM_PRED, 128);    // TM or HE
        }
        else
        {
            this.PutBit(mode == V_PRED, 163);     // VE or DC
        }
    }

    /// <summary>
    /// Writes the prediction mode of a 4x4 luma block with the 4x4 mode tree.
    /// </summary>
    /// <param name="mode">The prediction mode, from <see cref="B_DC_PRED"/> to <see cref="B_HU_PRED"/>.</param>
    /// <param name="prob">The 9 tree probabilities for the modes of the top and left blocks.</param>
    /// <returns>The mode, so that the caller can use it as the left context of the next block.</returns>
    public int PutI4Mode(int mode, ReadOnlySpan<byte> prob)
    {
        if (this.PutBit(mode != B_DC_PRED, prob[0]))
        {
            if (this.PutBit(mode != B_TM_PRED, prob[1]))
            {
                if (this.PutBit(mode != B_VE_PRED, prob[2]))
                {
                    if (!this.PutBit(mode >= B_LD_PRED, prob[3]))
                    {
                        if (this.PutBit(mode != B_HE_PRED, prob[4]))
                        {
                            this.PutBit(mode != B_RD_PRED, prob[5]);
                        }
                    }
                    else
                    {
                        if (this.PutBit(mode != B_LD_PRED, prob[6]))
                        {
                            if (this.PutBit(mode != B_VL_PRED, prob[7]))
                            {
                                this.PutBit(mode != B_HD_PRED, prob[8]);
                            }
                        }
                    }
                }
            }
        }

        return mode;
    }

    /// <summary>
    /// Writes the chroma prediction mode of a key frame macroblock with the fixed tree probabilities.
    /// </summary>
    /// <param name="uvMode">The prediction mode: <see cref="DC_PRED"/>, <see cref="TM_PRED"/>, <see cref="V_PRED"/> or <see cref="H_PRED"/>.</param>
    public void PutUvMode(int uvMode)
    {
        // DC_PRED
        if (this.PutBit(uvMode != DC_PRED, 142))
        {
            // V_PRED
            if (this.PutBit(uvMode != V_PRED, 114))
            {
                // H_PRED
                this.PutBit(uvMode != H_PRED, 183);
            }
        }
    }

    /// <summary>
    /// Writes the low <paramref name="nbBits"/> bits of <paramref name="value"/>, most significant bit first. Each bit has the probability 1/2.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="nbBits">The number of bits to write.</param>
    private void PutBits(uint value, int nbBits)
    {
        for (uint mask = 1u << (nbBits - 1); mask != 0; mask >>= 1)
        {
            this.PutBitUniform((int)(value & mask));
        }
    }

    /// <summary>
    /// Writes one bit with the probability <paramref name="prob"/> that the bit is 0, in units of 1/256.
    /// </summary>
    /// <param name="bit">The bit.</param>
    /// <param name="prob">The probability.</param>
    /// <returns>The bit, so that the caller can branch on it.</returns>
    private bool PutBit(bool bit, int prob) => this.PutBit(bit ? 1 : 0, prob);

    /// <summary>
    /// Writes one bit with the probability <paramref name="prob"/> that the bit is 0, in units of 1/256. See RFC 6386, section 7.3.
    /// </summary>
    /// <param name="bit">The bit. Any value other than 0 writes a 1.</param>
    /// <param name="prob">The probability.</param>
    /// <returns><see langword="true"/> if the bit is not 0; otherwise <see langword="false"/>.</returns>
    private bool PutBit(int bit, int prob)
    {
        int split = (this.range * prob) >> 8;
        if (bit != 0)
        {
            this.value += split + 1;
            this.range -= split + 1;
        }
        else
        {
            this.range = split;
        }

        if (this.range < 127)
        {
            // emit 'shift' bits out and renormalize.
            int shift = WebpLookupTables.Norm[this.range];
            this.range = WebpLookupTables.NewRange[this.range];
            this.value <<= shift;
            this.nbBits += shift;
            if (this.nbBits > 0)
            {
                this.Flush();
            }
        }

        return bit != 0;
    }

    /// <summary>
    /// Writes one bit with the probability 1/2. With this probability the range needs at most one shift to renormalize.
    /// </summary>
    /// <param name="bit">The bit. Any value other than 0 writes a 1.</param>
    /// <returns>The <paramref name="bit"/> argument, so that the caller can branch on it.</returns>
    private int PutBitUniform(int bit)
    {
        int split = this.range >> 1;
        if (bit != 0)
        {
            this.value += split + 1;
            this.range -= split + 1;
        }
        else
        {
            this.range = split;
        }

        if (this.range < 127)
        {
            this.range = WebpLookupTables.NewRange[this.range];
            this.value <<= 1;
            this.nbBits += 1;
            if (this.nbBits > 0)
            {
                this.Flush();
            }
        }

        return bit;
    }

    /// <summary>
    /// Writes an optional signed value. A flag bit tells if the value is not 0. A value that is not 0 follows as <paramref name="nbBits"/>
    /// magnitude bits and then one sign bit. Each bit has the probability 1/2.
    /// </summary>
    /// <param name="value">The value. Its magnitude must fit in <paramref name="nbBits"/> bits.</param>
    /// <param name="nbBits">The number of magnitude bits.</param>
    private void PutSignedBits(int value, int nbBits)
    {
        if (this.PutBitUniform(value != 0 ? 1 : 0) == 0)
        {
            return;
        }

        if (value < 0)
        {
            int valueToWrite = (-value << 1) | 1;
            this.PutBits((uint)valueToWrite, nbBits + 1);
        }
        else
        {
            this.PutBits((uint)(value << 1), nbBits + 1);
        }
    }

    /// <summary>
    /// Moves the next complete byte from <see cref="value"/> to the buffer. A 0xFF byte can still receive a carry, so the writer counts it in
    /// <see cref="run"/> and writes it later. A carry adds 1 to the last written byte and turns the pending 0xFF bytes into 0x00.
    /// </summary>
    private void Flush()
    {
        // One flush writes at most the pending 0xFF bytes and one byte.
        this.BitWriterResize(this.run + 1);
        FlushByte(this.Buffer, ref this.value, ref this.nbBits, ref this.run, ref this.pos);
    }

    /// <summary>
    /// Moves the next complete byte from the coder value to the buffer, as <see cref="Flush"/> describes. The caller passes the coder state,
    /// so that a hot loop can keep it in locals. The caller makes sure that the buffer has space for the pending run and one byte.
    /// </summary>
    /// <param name="buffer">The output buffer.</param>
    /// <param name="value">The low end of the coder interval with the bits that are not flushed yet.</param>
    /// <param name="nbBits">The number of pending bits. It is more than 0 on entry.</param>
    /// <param name="run">The number of pending 0xFF bytes.</param>
    /// <param name="pos">The number of bytes written to the buffer.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void FlushByte(Span<byte> buffer, ref int value, ref int nbBits, ref int run, ref uint pos)
    {
        int s = 8 + nbBits;
        int bits = value >> s;
        value -= bits << s;
        nbBits -= 8;
        if ((bits & 0xff) == 0xff)
        {
            // Delay writing of bytes 0xff, pending eventual carry.
            run++;
            return;
        }

        // Bit 8 is the carry. It adds 1 to the last written byte, and the pending 0xFF bytes become 0x00.
        bool carry = (bits & 0x100) != 0;
        if (carry && pos > 0)
        {
            buffer[(int)pos - 1]++;
        }

        if (run > 0)
        {
            buffer.Slice((int)pos, run).Fill(carry ? (byte)0x00 : (byte)0xff);
            pos += (uint)run;
            run = 0;
        }

        buffer[(int)pos++] = (byte)bits;
    }

    /// <inheritdoc />
    public override void WriteEncodedImageToStream(Stream stream)
    {
        uint numBytes = (uint)this.NumBytes;

        int mbSize = this.enc.Mbw * this.enc.Mbh;
        int expectedSize = (int)((uint)mbSize * 7 / 8);

        using Vp8BitWriter bitWriterPartZero = new(this.MemoryAllocator, expectedSize, this.enc);

        // Partition #0 with header and partition sizes.
        uint size0 = bitWriterPartZero.GeneratePartition0();

        uint vp8Size = WebpConstants.Vp8FrameHeaderSize + size0;
        vp8Size += numBytes;
        uint pad = vp8Size & 1;
        vp8Size += pad;

        // Emit header and partition #0
        WriteVp8Header(stream, vp8Size);
        this.WriteFrameHeader(stream, size0);

        bitWriterPartZero.WriteToStream(stream);

        // Write the encoded image to the stream.
        this.WriteToStream(stream);
        if (pad == 1)
        {
            stream.WriteByte(0);
        }
    }

    /// <summary>
    /// Writes the first partition to this writer. It holds the color space and clamp bits, the segment, filter and quantizer headers,
    /// the coefficient probabilities and the prediction modes of all macroblocks.
    /// </summary>
    /// <returns>The size of the partition in bytes.</returns>
    private uint GeneratePartition0()
    {
        this.PutBitUniform(0); // colorspace
        this.PutBitUniform(0); // clamp type

        this.WriteSegmentHeader();
        this.WriteFilterHeader();

        this.PutBits(0, 2);

        this.WriteQuant();
        this.PutBitUniform(0);
        this.WriteProbas();
        this.CodeIntraModes();

        this.Finish();

        return (uint)this.NumBytes;
    }

    /// <summary>
    /// Writes the segment header. With more than one segment, it writes the absolute quantizer and filter strength of each segment and,
    /// when the segment map changes, the segment tree probabilities.
    /// </summary>
    private void WriteSegmentHeader()
    {
        Vp8EncoderSegmentHeader hdr = this.enc.SegmentHeader;
        Vp8EncoderProbabilities proba = this.enc.Proba;
        if (this.PutBitUniform(hdr.SegmentCount > 1 ? 1 : 0) != 0)
        {
            // We always 'update' the quant and filter strength values.
            int updateData = 1;
            this.PutBitUniform(hdr.UpdateMap ? 1 : 0);
            if (this.PutBitUniform(updateData) != 0)
            {
                // We always use absolute values, not relative ones.
                this.PutBitUniform(1); // (segment_feature_mode = 1. Paragraph 9.3.)
                for (int s = 0; s < WebpConstants.NumMbSegments; ++s)
                {
                    this.PutSignedBits(this.enc.SegmentInfos[s].Quant, 7);
                }

                for (int s = 0; s < WebpConstants.NumMbSegments; ++s)
                {
                    this.PutSignedBits(this.enc.SegmentInfos[s].FStrength, 6);
                }
            }

            if (hdr.UpdateMap)
            {
                for (int s = 0; s < 3; ++s)
                {
                    if (this.PutBitUniform(proba.Segments[s] != 255 ? 1 : 0) != 0)
                    {
                        this.PutBits(proba.Segments[s], 8);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Writes the loop filter header: the filter type, level and sharpness, and the optional loop filter delta of the 4x4 intra mode.
    /// </summary>
    private void WriteFilterHeader()
    {
        Vp8FilterHeader hdr = this.enc.FilterHeader;
        bool useLfDelta = hdr.I4x4LfDelta != 0;
        this.PutBitUniform(hdr.Simple ? 1 : 0);
        this.PutBits((uint)hdr.FilterLevel, 6);
        this.PutBits((uint)hdr.Sharpness, 3);
        if (this.PutBitUniform(useLfDelta ? 1 : 0) != 0)
        {
            // '0' is the default value for i4x4LfDelta at frame #0.
            bool needUpdate = hdr.I4x4LfDelta != 0;
            if (this.PutBitUniform(needUpdate ? 1 : 0) != 0)
            {
                // we don't use refLfDelta => emit four 0 bits.
                this.PutBits(0, 4);

                // we use modeLfDelta for i4x4
                this.PutSignedBits(hdr.I4x4LfDelta, 6);
                this.PutBits(0, 3);    // all others unused.
            }
        }
    }

    /// <summary>
    /// Writes the base quantizer index and the deltas for the luma DC, Y2 and chroma quantizers.
    /// </summary>
    private void WriteQuant()
    {
        this.PutBits((uint)this.enc.BaseQuant, 7);
        this.PutSignedBits(this.enc.DqY1Dc, 4);
        this.PutSignedBits(this.enc.DqY2Dc, 4);
        this.PutSignedBits(this.enc.DqY2Ac, 4);
        this.PutSignedBits(this.enc.DqUvDc, 4);
        this.PutSignedBits(this.enc.DqUvAc, 4);
    }

    /// <summary>
    /// Writes the coefficient probability updates and the skip probability. An update flag for each probability tells if the value differs
    /// from the default. A changed value follows as 8 bits.
    /// </summary>
    private void WriteProbas()
    {
        Vp8EncoderProbabilities probas = this.enc.Proba;
        ReadOnlySpan<byte> coeffs = probas.Coeffs;
        ReadOnlySpan<byte> defaults = Vp8EncoderProbabilities.DefaultProbas;
        ReadOnlySpan<byte> updates = Vp8EncoderProbabilities.UpdateProbas;
        for (int i = 0; i < coeffs.Length; i++)
        {
            byte p0 = coeffs[i];
            bool update = p0 != defaults[i];
            if (this.PutBit(update, updates[i]))
            {
                this.PutBits(p0, 8);
            }
        }

        if (this.PutBitUniform(probas.UseSkipProba ? 1 : 0) != 0)
        {
            this.PutBits(probas.SkipProba, 8);
        }
    }

    /// <summary>
    /// Writes the segment, the skip flag and the luma and chroma prediction modes of each macroblock in raster order.
    /// </summary>
    /// <remarks>
    /// Partition 0 holds the intra modes of all macroblocks.
    /// </remarks>
    private void CodeIntraModes()
    {
        Vp8EncoderIterator it = new(this.enc);
        int predsWidth = this.enc.PredsWidth;
        Span<byte> allPreds = it.Preds;

        do
        {
            ref Vp8MacroBlockInfo mb = ref it.CurrentMacroBlockInfo;
            int predIdx = it.PredIdx;
            Span<byte> preds = allPreds[predIdx..];
            if (this.enc.SegmentHeader.UpdateMap)
            {
                this.PutSegment(mb.Segment, this.enc.Proba.Segments);
            }

            if (this.enc.Proba.UseSkipProba)
            {
                this.PutBit(mb.Skip, this.enc.Proba.SkipProba);
            }

            if (this.PutBit(mb.MacroBlockType != 0, 145))
            {
                // i16x16
                this.PutI16Mode(preds[0]);
            }
            else
            {
                Span<byte> topPred = allPreds[(predIdx - predsWidth)..];
                for (int y = 0; y < 4; y++)
                {
                    int left = allPreds[predIdx - 1];
                    for (int x = 0; x < 4; x++)
                    {
                        ReadOnlySpan<byte> probas = WebpLookupTables.ModesProba.Slice(((topPred[x] * WebpConstants.NumBModes) + left) * 9, 9);
                        left = this.PutI4Mode(allPreds[predIdx + x], probas);
                    }

                    topPred = allPreds[predIdx..];
                    predIdx += predsWidth;
                }
            }

            this.PutUvMode(mb.UvMode);
        }
        while (it.Next());
    }

    /// <summary>
    /// Writes the VP8 chunk tag and the chunk size.
    /// </summary>
    /// <param name="stream">The stream to write to.</param>
    /// <param name="size">The chunk payload size in bytes.</param>
    private static void WriteVp8Header(Stream stream, uint size)
    {
        // WebpConstants.TagSize is 4, so one four-byte inline array holds the tag and then the size.
        InlineArray4<byte> buffer = default;
        Span<byte> buf = buffer;
        BinaryPrimitives.WriteUInt32BigEndian(buf, (uint)WebpChunkType.Vp8);
        stream.Write(buf);
        BinaryPrimitives.WriteUInt32LittleEndian(buf, size);
        stream.Write(buf);
    }

    /// <summary>
    /// Writes the 10-byte key frame header: the frame tag with the first partition size, the start code and the image dimensions.
    /// </summary>
    /// <param name="stream">The stream to write to.</param>
    /// <param name="size0">The size of the first partition in bytes.</param>
    private void WriteFrameHeader(Stream stream, uint size0)
    {
        uint profile = 0;
        int width = this.enc.Width;
        int height = this.enc.Height;

        // WebpConstants.Vp8FrameHeaderSize is 10, the size of this inline array.
        InlineArray10<byte> frameHeaderBuffer = default;
        Span<byte> vp8FrameHeader = frameHeaderBuffer;

        // Paragraph 9.1.
        uint bits = 0 // keyframe (1b)
                    | (profile << 1) // profile (3b)
                    | (1 << 4) // visible (1b)
                    | (size0 << 5); // partition length (19b)

        vp8FrameHeader[0] = (byte)((bits >> 0) & 0xff);
        vp8FrameHeader[1] = (byte)((bits >> 8) & 0xff);
        vp8FrameHeader[2] = (byte)((bits >> 16) & 0xff);

        // signature
        vp8FrameHeader[3] = WebpConstants.Vp8HeaderMagicBytes[0];
        vp8FrameHeader[4] = WebpConstants.Vp8HeaderMagicBytes[1];
        vp8FrameHeader[5] = WebpConstants.Vp8HeaderMagicBytes[2];

        // dimensions
        vp8FrameHeader[6] = (byte)(width & 0xff);
        vp8FrameHeader[7] = (byte)(width >> 8);
        vp8FrameHeader[8] = (byte)(height & 0xff);
        vp8FrameHeader[9] = (byte)(height >> 8);

        stream.Write(vp8FrameHeader);
    }
}
