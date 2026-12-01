// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics.Tensors;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// Counts the symbols of the five lossless Huffman codes (literal, red, blue, alpha and distance) and caches their estimated costs.
/// The counts are in a backing memory that the derived type provides.
/// </summary>
internal abstract class Vp8LHistogram
{
    /// <summary>
    /// The trivial symbol value of a histogram that has no single trivial symbol.
    /// </summary>
    private const uint NonTrivialSym = 0xffffffff;

    /// <summary>
    /// The number of entries of the red histogram.
    /// </summary>
    private const int RedSize = WebpConstants.NumLiteralCodes;

    /// <summary>
    /// The number of entries of the blue histogram.
    /// </summary>
    private const int BlueSize = WebpConstants.NumLiteralCodes;

    /// <summary>
    /// The number of entries of the alpha histogram.
    /// </summary>
    private const int AlphaSize = WebpConstants.NumLiteralCodes;

    /// <summary>
    /// The number of entries of the distance histogram.
    /// </summary>
    private const int DistanceSize = WebpConstants.NumDistanceCodes;

    /// <summary>
    /// The number of used flags.
    /// </summary>
    private const int UsedSize = 5; // 5 for literal, red, blue, alpha, distance

    // The channels are stored one after the other in the backing memory:
    // red, blue, alpha, distance, literal, then the used flags.
    // The literal size changes with the palette code bits, so the used flags have an offset for each instance.
    // The offsets are public, so a caller that walks many histograms of one set can index one span of the set's memory.

    /// <summary>
    /// The offset of the red channel in the backing memory.
    /// </summary>
    public const int RedOffset = 0;

    /// <summary>
    /// The offset of the blue channel in the backing memory.
    /// </summary>
    public const int BlueOffset = RedOffset + RedSize;

    /// <summary>
    /// The offset of the alpha channel in the backing memory.
    /// </summary>
    public const int AlphaOffset = BlueOffset + BlueSize;

    /// <summary>
    /// The offset of the distance channel in the backing memory.
    /// </summary>
    public const int DistanceOffset = AlphaOffset + AlphaSize;

    /// <summary>
    /// The offset of the literal channel in the backing memory.
    /// </summary>
    public const int LiteralOffset = DistanceOffset + DistanceSize;

    /// <summary>
    /// The backing memory of <see cref="GetBufferSize"/> entries. The histogram does not own this memory.
    /// </summary>
    private readonly Memory<uint> buffer;

    /// <summary>
    /// The number of literal entries in the backing memory. It is the number of codes for the palette code bits
    /// given at construction.
    /// </summary>
    private readonly int literalSize;

    /// <summary>
    /// The offset of the used flags in the backing memory. The flags come after the literal entries.
    /// </summary>
    private readonly int isUsedOffset;

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8LHistogram"/> class.
    /// </summary>
    /// <param name="buffer">The backing memory of <see cref="GetBufferSize"/> entries.</param>
    /// <param name="refs">The backward references to initialize the histogram with.</param>
    /// <param name="paletteCodeBits">The palette code bits.</param>
    protected Vp8LHistogram(Memory<uint> buffer, Vp8LBackwardReferences refs, int paletteCodeBits)
        : this(buffer, paletteCodeBits) => this.StoreRefs(refs, false, 0);

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8LHistogram"/> class.
    /// </summary>
    /// <param name="buffer">
    /// The backing memory of <see cref="GetBufferSize"/> entries. The caller owns this memory and keeps it alive while the histogram is used.
    /// </param>
    /// <param name="paletteCodeBits">The palette code bits. It also sets the size of the literal histogram.</param>
    protected Vp8LHistogram(Memory<uint> buffer, int paletteCodeBits)
    {
        this.PaletteCodeBits = paletteCodeBits;
        this.literalSize = NumCodes(paletteCodeBits);
        this.isUsedOffset = LiteralOffset + this.literalSize;
        this.buffer = buffer;
    }

    /// <summary>
    /// Gets or sets the palette code bits.
    /// The value must not be more than the palette code bits given at construction, because these set the literal size.
    /// </summary>
    public int PaletteCodeBits { get; set; }

    /// <summary>
    /// Gets or sets the cached value of bit cost.
    /// </summary>
    public double BitCost { get; set; }

    /// <summary>
    /// Gets or sets the cached value of literal entropy costs.
    /// </summary>
    public double LiteralCost { get; set; }

    /// <summary>
    /// Gets or sets the cached value of red entropy costs.
    /// </summary>
    public double RedCost { get; set; }

    /// <summary>
    /// Gets or sets the cached value of blue entropy costs.
    /// </summary>
    public double BlueCost { get; set; }

    /// <summary>
    /// Gets the red histogram.
    /// </summary>
    public Span<uint> Red => this.buffer.Span.Slice(RedOffset, RedSize);

    /// <summary>
    /// Gets the blue histogram.
    /// </summary>
    public Span<uint> Blue => this.buffer.Span.Slice(BlueOffset, BlueSize);

    /// <summary>
    /// Gets the alpha histogram.
    /// </summary>
    public Span<uint> Alpha => this.buffer.Span.Slice(AlphaOffset, AlphaSize);

    /// <summary>
    /// Gets the distance histogram.
    /// </summary>
    public Span<uint> Distance => this.buffer.Span.Slice(DistanceOffset, DistanceSize);

    /// <summary>
    /// Gets the literal histogram. Its length is the number of codes for the palette code bits given at construction.
    /// </summary>
    public Span<uint> Literal => this.buffer.Span.Slice(LiteralOffset, this.literalSize);

    /// <summary>
    /// Gets or sets the trivial symbol: the alpha, red and blue values packed as an ARGB pixel with zero green, when each of these
    /// histograms has exactly one nonzero symbol. Otherwise, the value is 0xffffffff.
    /// </summary>
    public uint TrivialSymbol { get; set; }

    /// <summary>
    /// Gets the extra bit weights of 16 consecutive prefix code terms, from an even term: lane k has the weight 1 + (k / 2).
    /// </summary>
    /// <remarks>
    /// The data comes from the static data of the assembly, so the property allocates no memory.
    /// </remarks>
    private static ReadOnlySpan<int> ExtraBitsWeights => [1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8];

    /// <summary>
    /// Gets the used flags of the literal, red, blue, alpha and distance histograms, in this order.
    /// </summary>
    private Span<uint> IsUsedSpan => this.buffer.Span.Slice(this.isUsedOffset, UsedSize);

    /// <summary>
    /// Gets the number of entries of the backing memory of one histogram.
    /// </summary>
    /// <param name="paletteCodeBits">The palette code bits. These set the size of the literal histogram.</param>
    /// <returns>The number of <see cref="uint"/> entries.</returns>
    public static int GetBufferSize(int paletteCodeBits) => RedSize + BlueSize + AlphaSize + DistanceSize + NumCodes(paletteCodeBits) + UsedSize;

    /// <summary>
    /// Gets the number of literal codes: the literals, the length prefix codes and the color cache codes.
    /// </summary>
    /// <param name="paletteCodeBits">The palette code bits. Zero means no color cache.</param>
    /// <returns>The number of literal codes.</returns>
    public static int NumCodes(int paletteCodeBits)
        => WebpConstants.NumLiteralCodes + WebpConstants.NumLengthCodes + (paletteCodeBits > 0 ? 1 << paletteCodeBits : 0);

    /// <summary>
    /// Gets a value indicating whether a histogram has at least one nonzero count.
    /// </summary>
    /// <param name="index">The histogram index: 0 is literal, 1 is red, 2 is blue, 3 is alpha and 4 is distance.</param>
    /// <returns><see langword="true"/> if the histogram is used; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsUsed(int index) => this.IsUsedSpan[index] == 1u;

    /// <summary>
    /// Sets the used flag of a histogram.
    /// </summary>
    /// <param name="index">The histogram index: 0 is literal, 1 is red, 2 is blue, 3 is alpha and 4 is distance.</param>
    /// <param name="value">Whether the histogram is used.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void IsUsed(int index, bool value) => this.IsUsedSpan[index] = value ? 1u : 0;

    /// <summary>
    /// Creates a copy of the given <see cref="Vp8LHistogram"/> class.
    /// </summary>
    /// <param name="other">The histogram to copy to.</param>
    public void CopyTo(Vp8LHistogram other)
    {
        // Memory<T>.Span can call the memory manager. Get each backing span one time.
        ReadOnlySpan<uint> source = this.buffer.Span;
        Span<uint> destination = other.buffer.Span;

        // Red, blue, alpha and distance have fixed sizes and come first, so one copy moves all of them.
        source[..LiteralOffset].CopyTo(destination);
        source.Slice(LiteralOffset, this.literalSize).CopyTo(destination.Slice(LiteralOffset, other.literalSize));
        source.Slice(this.isUsedOffset, UsedSize).CopyTo(destination.Slice(other.isUsedOffset, UsedSize));

        other.LiteralCost = this.LiteralCost;
        other.RedCost = this.RedCost;
        other.BlueCost = this.BlueCost;
        other.BitCost = this.BitCost;
        other.TrivialSymbol = this.TrivialSymbol;
        other.PaletteCodeBits = this.PaletteCodeBits;
    }

    /// <summary>
    /// Sets all counts, used flags, cached costs, the trivial symbol and the palette code bits to zero.
    /// </summary>
    public void Clear()
    {
        this.buffer.Span.Clear();
        this.PaletteCodeBits = 0;
        this.BitCost = 0;
        this.LiteralCost = 0;
        this.RedCost = 0;
        this.BlueCost = 0;
        this.TrivialSymbol = 0;
    }

    /// <summary>
    /// Collect all the references into a histogram (without reset).
    /// </summary>
    /// <param name="refs">The backward references.</param>
    /// <param name="useDistanceModifier">Indicates whether to use the distance modifier.</param>
    /// <param name="xSize">The image width. It is only used when <paramref name="useDistanceModifier"/> is true.</param>
    public void StoreRefs(Vp8LBackwardReferences refs, bool useDistanceModifier, int xSize)
    {
        // Memory<T>.Span can call the memory manager, so get the backing span once for all tokens.
        Span<uint> histogram = this.buffer.Span;
        int blockCount = refs.BlockCount;
        for (int block = 0; block < blockCount; block++)
        {
            foreach (PixelOrCopy v in refs.GetBlock(block))
            {
                AddToken(histogram, in v, useDistanceModifier, xSize);
            }
        }
    }

    /// <summary>
    /// Accumulate a token 'v' into a histogram.
    /// </summary>
    /// <param name="histogram">The backing memory of one histogram, with the channels at their offsets.</param>
    /// <param name="v">The token to add.</param>
    /// <param name="useDistanceModifier">Indicates whether to use the distance modifier.</param>
    /// <param name="xSize">The image width. It is only used when <paramref name="useDistanceModifier"/> is true.</param>
    public static void AddToken(Span<uint> histogram, in PixelOrCopy v, bool useDistanceModifier, int xSize)
    {
        if (v.IsLiteral())
        {
            // Literal(n) masks the component to 8 bits. Each index is less than 256, so it stays in its channel.
            // The red, blue and alpha channels have 256 entries. The literal channel has more than 256 entries.
            ref uint histogramRef = ref MemoryMarshal.GetReference(histogram);
            Unsafe.Add(ref histogramRef, (uint)(AlphaOffset + v.Literal(3)))++;
            Unsafe.Add(ref histogramRef, (uint)(RedOffset + v.Literal(2)))++;
            Unsafe.Add(ref histogramRef, (uint)(LiteralOffset + v.Literal(1)))++;
            Unsafe.Add(ref histogramRef, (uint)(BlueOffset + v.Literal(0)))++;
        }
        else if (v.IsCacheIdx())
        {
            int literalIx = (int)(WebpConstants.NumLiteralCodes + WebpConstants.NumLengthCodes + v.CacheIdx());
            histogram[LiteralOffset + literalIx]++;
        }
        else
        {
            int extraBits = 0;
            int code = LosslessUtils.PrefixEncodeBits(v.Length(), ref extraBits);
            histogram[LiteralOffset + WebpConstants.NumLiteralCodes + code]++;
            if (!useDistanceModifier)
            {
                code = LosslessUtils.PrefixEncodeBits((int)v.Distance(), ref extraBits);
            }
            else
            {
                code = LosslessUtils.PrefixEncodeBits(BackwardReferenceEncoder.DistanceToPlaneCode(xSize, (int)v.Distance()), ref extraBits);
            }

            histogram[DistanceOffset + code]++;
        }
    }

    /// <summary>
    /// Gets the number of literal codes for the current palette code bits.
    /// </summary>
    /// <returns>The number of literal codes.</returns>
    public int NumCodes() => NumCodes(this.PaletteCodeBits);

    /// <summary>
    /// Estimate how many bits the combined entropy of literals and distance approximately maps to.
    /// </summary>
    /// <returns>Estimated bits.</returns>
    public double EstimateBits()
    {
        // Memory<T>.Span can call the memory manager. Get the backing span one time.
        Span<uint> histogram = this.buffer.Span;
        Span<uint> isUsed = histogram.Slice(this.isUsedOffset, UsedSize);
        ReadOnlySpan<uint> literal = histogram.Slice(LiteralOffset, this.literalSize);
        ReadOnlySpan<uint> distance = histogram.Slice(DistanceOffset, DistanceSize);
        uint notUsed = 0;
        return
            PopulationCost(literal, this.NumCodes(), ref notUsed, out isUsed[0])
            + PopulationCost(histogram.Slice(RedOffset, RedSize), WebpConstants.NumLiteralCodes, ref notUsed, out isUsed[1])
            + PopulationCost(histogram.Slice(BlueOffset, BlueSize), WebpConstants.NumLiteralCodes, ref notUsed, out isUsed[2])
            + PopulationCost(histogram.Slice(AlphaOffset, AlphaSize), WebpConstants.NumLiteralCodes, ref notUsed, out isUsed[3])
            + PopulationCost(distance, WebpConstants.NumDistanceCodes, ref notUsed, out isUsed[4])
            + ExtraCost(literal[WebpConstants.NumLiteralCodes..], WebpConstants.NumLengthCodes)
            + ExtraCost(distance, WebpConstants.NumDistanceCodes);
    }

    /// <summary>
    /// Computes and caches the estimated costs of the histograms, the used flags and the trivial symbol.
    /// </summary>
    public void UpdateHistogramCost()
    {
        // Memory<T>.Span can call the memory manager. Get the backing span one time.
        Span<uint> histogram = this.buffer.Span;
        Span<uint> isUsed = histogram.Slice(this.isUsedOffset, UsedSize);
        ReadOnlySpan<uint> literal = histogram.Slice(LiteralOffset, this.literalSize);
        ReadOnlySpan<uint> distance = histogram.Slice(DistanceOffset, DistanceSize);
        uint alphaSym = 0, redSym = 0, blueSym = 0;
        uint notUsed = 0;

        ReadOnlySpan<uint> alpha = histogram.Slice(AlphaOffset, AlphaSize);
        double alphaCost = PopulationCost(alpha, WebpConstants.NumLiteralCodes, ref alphaSym, out isUsed[3]);
        double distanceCost = PopulationCost(distance, WebpConstants.NumDistanceCodes, ref notUsed, out isUsed[4])
            + ExtraCost(distance, WebpConstants.NumDistanceCodes);

        int numCodes = this.NumCodes();
        this.LiteralCost = PopulationCost(literal, numCodes, ref notUsed, out isUsed[0])
            + ExtraCost(literal[WebpConstants.NumLiteralCodes..], WebpConstants.NumLengthCodes);

        this.RedCost = PopulationCost(histogram.Slice(RedOffset, RedSize), WebpConstants.NumLiteralCodes, ref redSym, out isUsed[1]);
        this.BlueCost = PopulationCost(histogram.Slice(BlueOffset, BlueSize), WebpConstants.NumLiteralCodes, ref blueSym, out isUsed[2]);
        this.BitCost = this.LiteralCost + this.RedCost + this.BlueCost + alphaCost + distanceCost;
        if ((alphaSym | redSym | blueSym) == NonTrivialSym)
        {
            this.TrivialSymbol = NonTrivialSym;
        }
        else
        {
            this.TrivialSymbol = (alphaSym << 24) | (redSym << 16) | (blueSym << 0);
        }
    }

    /// <summary>
    /// Performs output = a + b, computing the cost C(a+b) - C(a) - C(b) while comparing
    /// to the threshold value 'costThreshold'. The score returned is
    /// Score = C(a+b) - C(a) - C(b), where C(a) + C(b) is known and fixed.
    /// Since the previous score passed is 'costThreshold', we only need to compare
    /// the partial cost against 'costThreshold + C(a) + C(b)' to possibly bail-out early.
    /// </summary>
    /// <param name="b">The histogram to add.</param>
    /// <param name="costThreshold">The score from which the estimate can stop.</param>
    /// <param name="output">Receives the sum and its cost when the score is at most the threshold. It can be this histogram or <paramref name="b"/>.</param>
    /// <returns>The score C(a+b) - C(a) - C(b). When the estimate stops early, the value is a partial score above the threshold.</returns>
    public double AddEval(Vp8LHistogram b, double costThreshold, Vp8LHistogram output)
    {
        double sumCost = this.BitCost + b.BitCost;
        costThreshold += sumCost;
        if (this.GetCombinedHistogramEntropy(b, costThreshold, 0, out double cost))
        {
            this.Add(b, output);
            output.BitCost = cost;
            output.PaletteCodeBits = this.PaletteCodeBits;
        }

        return cost - sumCost;
    }

    /// <summary>
    /// Estimates the extra cost to add a histogram to this histogram: C(a+b) - C(a). The estimate can stop early when it exceeds the threshold.
    /// </summary>
    /// <param name="b">The histogram to add.</param>
    /// <param name="costThreshold">The cost from which the estimate can stop.</param>
    /// <returns>The extra cost. When the estimate stops early, the value is a partial cost above the threshold.</returns>
    public double AddThresh(Vp8LHistogram b, double costThreshold)
    {
        double costInitial = -this.BitCost;
        this.GetCombinedHistogramEntropy(b, costThreshold, costInitial, out double cost);
        return cost;
    }

    /// <summary>
    /// Adds the counts of two histograms and writes the sum to the output. The output is used where an input is used.
    /// The output keeps the trivial symbol only when both inputs have the same trivial symbol.
    /// </summary>
    /// <param name="b">The second histogram.</param>
    /// <param name="output">Receives the sum. It can be this histogram or <paramref name="b"/>.</param>
    public void Add(Vp8LHistogram b, Vp8LHistogram output)
    {
        // Memory<T>.Span can call the memory manager. Get each backing span one time.
        ReadOnlySpan<uint> aHistogram = this.buffer.Span;
        ReadOnlySpan<uint> bHistogram = b.buffer.Span;
        Span<uint> outputHistogram = output.buffer.Span;
        ReadOnlySpan<uint> aIsUsed = aHistogram.Slice(this.isUsedOffset, UsedSize);
        ReadOnlySpan<uint> bIsUsed = bHistogram.Slice(b.isUsedOffset, UsedSize);
        Span<uint> outputIsUsed = outputHistogram.Slice(output.isUsedOffset, UsedSize);

        // The number of literal codes comes from the current palette code bits.
        // It can be less than the literal size given at construction.
        int literalSize = this.NumCodes();

        AddChannel(aHistogram, bHistogram, outputHistogram, LiteralOffset, literalSize, aIsUsed[0] == 1u, bIsUsed[0] == 1u);
        AddChannel(aHistogram, bHistogram, outputHistogram, RedOffset, WebpConstants.NumLiteralCodes, aIsUsed[1] == 1u, bIsUsed[1] == 1u);
        AddChannel(aHistogram, bHistogram, outputHistogram, BlueOffset, WebpConstants.NumLiteralCodes, aIsUsed[2] == 1u, bIsUsed[2] == 1u);
        AddChannel(aHistogram, bHistogram, outputHistogram, AlphaOffset, WebpConstants.NumLiteralCodes, aIsUsed[3] == 1u, bIsUsed[3] == 1u);
        AddChannel(aHistogram, bHistogram, outputHistogram, DistanceOffset, WebpConstants.NumDistanceCodes, aIsUsed[4] == 1u, bIsUsed[4] == 1u);

        for (int i = 0; i < UsedSize; i++)
        {
            outputIsUsed[i] = (aIsUsed[i] == 1u) | (bIsUsed[i] == 1u) ? 1u : 0;
        }

        output.TrivialSymbol = this.TrivialSymbol == b.TrivialSymbol ? this.TrivialSymbol : NonTrivialSym;
    }

    /// <summary>
    /// Estimates the cost of the sum of this histogram and another histogram, without computing the sum. The method adds the cost of
    /// each code to the initial cost and stops when the cost exceeds the threshold.
    /// </summary>
    /// <param name="b">The second histogram.</param>
    /// <param name="costThreshold">The cost from which the method stops.</param>
    /// <param name="costInitial">The start value of the cost.</param>
    /// <param name="cost">Receives the cost. When the method stops early, the value is a partial cost above the threshold.</param>
    /// <returns><see langword="true"/> if the cost is at most the threshold; otherwise, <see langword="false"/>.</returns>
    public bool GetCombinedHistogramEntropy(Vp8LHistogram b, double costThreshold, double costInitial, out double cost)
    {
        // Memory<T>.Span can call the memory manager. Get each backing span one time.
        ReadOnlySpan<uint> aHistogram = this.buffer.Span;
        ReadOnlySpan<uint> bHistogram = b.buffer.Span;
        ReadOnlySpan<uint> aIsUsed = aHistogram.Slice(this.isUsedOffset, UsedSize);
        ReadOnlySpan<uint> bIsUsed = bHistogram.Slice(b.isUsedOffset, UsedSize);
        ReadOnlySpan<uint> aLiteral = aHistogram.Slice(LiteralOffset, this.literalSize);
        ReadOnlySpan<uint> bLiteral = bHistogram.Slice(LiteralOffset, b.literalSize);
        bool trivialAtEnd = false;
        cost = costInitial;

        cost += GetCombinedEntropy(aLiteral, bLiteral, this.NumCodes(), aIsUsed[0] == 1u, bIsUsed[0] == 1u, false);

        cost += ExtraCostCombined(aLiteral[WebpConstants.NumLiteralCodes..], bLiteral[WebpConstants.NumLiteralCodes..], WebpConstants.NumLengthCodes);

        if (cost > costThreshold)
        {
            return false;
        }

        if (this.TrivialSymbol != NonTrivialSym && this.TrivialSymbol == b.TrivialSymbol)
        {
            // A, R and B are all 0 or 0xff.
            uint colorA = (this.TrivialSymbol >> 24) & 0xff;
            uint colorR = (this.TrivialSymbol >> 16) & 0xff;
            uint colorB = (this.TrivialSymbol >> 0) & 0xff;
            if ((colorA == 0 || colorA == 0xff) &&
                (colorR == 0 || colorR == 0xff) &&
                (colorB == 0 || colorB == 0xff))
            {
                trivialAtEnd = true;
            }
        }

        ReadOnlySpan<uint> aRed = aHistogram.Slice(RedOffset, RedSize);
        ReadOnlySpan<uint> bRed = bHistogram.Slice(RedOffset, RedSize);
        cost += GetCombinedEntropy(aRed, bRed, WebpConstants.NumLiteralCodes, aIsUsed[1] == 1u, bIsUsed[1] == 1u, trivialAtEnd);

        if (cost > costThreshold)
        {
            return false;
        }

        ReadOnlySpan<uint> aBlue = aHistogram.Slice(BlueOffset, BlueSize);
        ReadOnlySpan<uint> bBlue = bHistogram.Slice(BlueOffset, BlueSize);
        cost += GetCombinedEntropy(aBlue, bBlue, WebpConstants.NumLiteralCodes, aIsUsed[2] == 1u, bIsUsed[2] == 1u, trivialAtEnd);

        if (cost > costThreshold)
        {
            return false;
        }

        ReadOnlySpan<uint> aAlpha = aHistogram.Slice(AlphaOffset, AlphaSize);
        ReadOnlySpan<uint> bAlpha = bHistogram.Slice(AlphaOffset, AlphaSize);
        cost += GetCombinedEntropy(aAlpha, bAlpha, WebpConstants.NumLiteralCodes, aIsUsed[3] == 1u, bIsUsed[3] == 1u, trivialAtEnd);

        if (cost > costThreshold)
        {
            return false;
        }

        ReadOnlySpan<uint> aDistance = aHistogram.Slice(DistanceOffset, DistanceSize);
        ReadOnlySpan<uint> bDistance = bHistogram.Slice(DistanceOffset, DistanceSize);
        cost += GetCombinedEntropy(aDistance, bDistance, WebpConstants.NumDistanceCodes, aIsUsed[4] == 1u, bIsUsed[4] == 1u, false);
        if (cost > costThreshold)
        {
            return false;
        }

        cost += ExtraCostCombined(aDistance, bDistance, WebpConstants.NumDistanceCodes);
        return cost <= costThreshold;
    }

    /// <summary>
    /// Adds one channel of two histograms into the same channel of the output histogram.
    /// </summary>
    /// <param name="a">The backing span of the first histogram.</param>
    /// <param name="b">The backing span of the second histogram.</param>
    /// <param name="output">The backing span of the output histogram. It can be the same memory as <paramref name="a"/> or <paramref name="b"/>.</param>
    /// <param name="offset">The offset of the channel in each backing span.</param>
    /// <param name="length">The number of channel entries to add.</param>
    /// <param name="isAUsed">The used flag of the channel in the first histogram.</param>
    /// <param name="isBUsed">The used flag of the channel in the second histogram.</param>
    private static void AddChannel(ReadOnlySpan<uint> a, ReadOnlySpan<uint> b, Span<uint> output, int offset, int length, bool isAUsed, bool isBUsed)
    {
        ReadOnlySpan<uint> aChannel = a.Slice(offset, length);
        ReadOnlySpan<uint> bChannel = b.Slice(offset, length);
        Span<uint> outputChannel = output.Slice(offset, length);

        // Add only when both channels are used. When one channel is used, copy it.
        // When no channel is used, clear the output.
        if (isAUsed)
        {
            if (isBUsed)
            {
                TensorPrimitives.Add(aChannel, bChannel, outputChannel);
            }
            else
            {
                aChannel.CopyTo(outputChannel);
            }
        }
        else if (isBUsed)
        {
            bChannel.CopyTo(outputChannel);
        }
        else
        {
            outputChannel.Clear();
        }
    }

    /// <summary>
    /// Estimates the cost of the sum of one histogram channel of two histograms, without computing the sum.
    /// </summary>
    /// <param name="x">The channel of the first histogram.</param>
    /// <param name="y">The channel of the second histogram.</param>
    /// <param name="length">The number of entries.</param>
    /// <param name="isXUsed">Whether the first channel is used.</param>
    /// <param name="isYUsed">Whether the second channel is used.</param>
    /// <param name="trivialAtEnd">
    /// Whether the sum has one nonzero entry, at index 0 or at the last index. Then only the Huffman cost of the code lengths counts.
    /// </param>
    /// <returns>The estimated cost in bits.</returns>
    private static double GetCombinedEntropy(ReadOnlySpan<uint> x, ReadOnlySpan<uint> y, int length, bool isXUsed, bool isYUsed, bool trivialAtEnd)
    {
        // The statistics are small value types, so each estimate starts from zero values on the stack.
        // The entropy methods set their own start state. With no used channel, the zero entropy refines to 0.
        Vp8LStreaks stats = default;
        Vp8LBitEntropy bitEntropy = default;
        if (trivialAtEnd)
        {
            // This configuration is due to palettization that transforms an indexed
            // pixel into 0xff000000 | (pixel << 8) in BundleColorMap.
            // BitsEntropyRefine is 0 for histograms with only one non-zero value.
            // Only FinalHuffmanCost needs to be evaluated.

            // Deal with the non-zero value at index 0 or length-1: one short streak of a nonzero value.
            stats.Streaks[2] = 1;

            // Deal with the following/previous zero streak: one long streak of zeros.
            stats.Counts[0] = 1;
            stats.Streaks[1] = length - 1;

            return stats.FinalHuffmanCost();
        }

        if (isXUsed)
        {
            if (isYUsed)
            {
                bitEntropy.GetCombinedEntropyUnrefined(x, y, length, ref stats);
            }
            else
            {
                bitEntropy.BitsEntropyUnrefined(x, length, ref stats);
            }
        }
        else if (isYUsed)
        {
            bitEntropy.BitsEntropyUnrefined(y, length, ref stats);
        }
        else
        {
            // One streak of zeros covers the channel. It is long when it has more than 3 entries.
            stats.Counts[0] = 1;
            stats.Streaks[length > 3 ? 1 : 0] = length;
        }

        return bitEntropy.BitsEntropyRefine() + stats.FinalHuffmanCost();
    }

    /// <summary>
    /// Computes the extra bits of the prefix codes of the sum of two histograms, without computing the sum.
    /// Prefix code c, from 4, has (c - 2) / 2 extra bits.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Term j, from 0, reads code j + 4 and has the weight (j + 2) / 2. As in the scalar form, each count sum
    /// wraps to 32 bits and each product wraps to a signed 32-bit value.
    /// </para>
    /// <para>
    /// The vector forms hold one term in each 32-bit lane. They widen the products to 64-bit lanes before the
    /// sums, so no sum wraps. Each term and each partial sum is an integer below 2^53, so each double addition of the
    /// scalar form is exact. Thus the order of the additions does not change the result.
    /// </para>
    /// </remarks>
    /// <param name="x">The prefix code counts of the first histogram.</param>
    /// <param name="y">The prefix code counts of the second histogram.</param>
    /// <param name="length">The number of prefix codes. It is more than 4.</param>
    /// <returns>The number of extra bits.</returns>
    private static double ExtraCostCombined(ReadOnlySpan<uint> x, ReadOnlySpan<uint> y, int length)
    {
        ref uint xBase = ref MemoryMarshal.GetReference(x[4..length]);
        ref uint yBase = ref MemoryMarshal.GetReference(y[4..length]);
        ref int weightBase = ref MemoryMarshal.GetReference(ExtraBitsWeights);
        nuint count = (uint)(length - 4);
        nuint j = 0;
        long cost = 0;

        // The same term index flows through descending widths. Each width starts at an even term, so the weights of a
        // block are the base weights plus j / 2.
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<long> sum = Vector512<long>.Zero;
            for (; j + (uint)Vector512<int>.Count <= count; j += (uint)Vector512<int>.Count)
            {
                Vector512<int> weights = Vector512.LoadUnsafe(ref weightBase) + Vector512.Create((int)(j >> 1));
                Vector512<int> xy = (Vector512.LoadUnsafe(ref xBase, j) + Vector512.LoadUnsafe(ref yBase, j)).AsInt32();
                (Vector512<long> lower, Vector512<long> upper) = Vector512.Widen(xy * weights);
                sum += lower + upper;
            }

            cost += Vector512.Sum(sum);
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<long> sum = Vector256<long>.Zero;
            for (; j + (uint)Vector256<int>.Count <= count; j += (uint)Vector256<int>.Count)
            {
                Vector256<int> weights = Vector256.LoadUnsafe(ref weightBase) + Vector256.Create((int)(j >> 1));
                Vector256<int> xy = (Vector256.LoadUnsafe(ref xBase, j) + Vector256.LoadUnsafe(ref yBase, j)).AsInt32();
                (Vector256<long> lower, Vector256<long> upper) = Vector256.Widen(xy * weights);
                sum += lower + upper;
            }

            cost += Vector256.Sum(sum);
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<long> sum = Vector128<long>.Zero;
            for (; j + (uint)Vector128<int>.Count <= count; j += (uint)Vector128<int>.Count)
            {
                Vector128<int> weights = Vector128.LoadUnsafe(ref weightBase) + Vector128.Create((int)(j >> 1));
                Vector128<int> xy = (Vector128.LoadUnsafe(ref xBase, j) + Vector128.LoadUnsafe(ref yBase, j)).AsInt32();
                (Vector128<long> lower, Vector128<long> upper) = Vector128.Widen(xy * weights);
                sum += lower + upper;
            }

            cost += Vector128.Sum(sum);
        }

        for (; j < count; j++)
        {
            int xy = (int)(Unsafe.Add(ref xBase, j) + Unsafe.Add(ref yBase, j));
            cost += (int)((j + 2) >> 1) * xy;
        }

        return cost;
    }

    /// <summary>
    /// Get the symbol entropy for the distribution 'population'.
    /// </summary>
    /// <param name="population">The histogram channel.</param>
    /// <param name="length">The number of entries to read from <paramref name="population"/>.</param>
    /// <param name="trivialSym">Receives the only non-zero code, or <see cref="NonTrivialSym"/> when there is not exactly one.</param>
    /// <param name="isUsed">Receives the used flag of the channel: 1 when there is at least one non-zero streak, else 0.</param>
    /// <returns>The estimated cost in bits.</returns>
    private static double PopulationCost(ReadOnlySpan<uint> population, int length, ref uint trivialSym, out uint isUsed)
    {
        // The statistics are small value types, so each estimate starts from zero values on the stack.
        // The entropy method sets its own start state.
        Vp8LStreaks stats = default;
        Vp8LBitEntropy bitEntropy = default;
        bitEntropy.BitsEntropyUnrefined(population, length, ref stats);

        trivialSym = (bitEntropy.NoneZeros == 1) ? bitEntropy.NoneZeroCode : NonTrivialSym;

        // The histogram is used if there is at least one non-zero streak, short or long.
        isUsed = stats.Streaks[2] != 0 || stats.Streaks[3] != 0 ? 1u : 0;

        return bitEntropy.BitsEntropyRefine() + stats.FinalHuffmanCost();
    }

    /// <summary>
    /// Computes the extra bits of the prefix codes of a histogram. Prefix code c, from 4, has (c - 2) / 2 extra bits.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Term j, from 0, reads code j + 4 and has the weight (j + 2) / 2. As in the scalar form, each product is exact:
    /// the weight is less than 2^5 and the count less than 2^32.
    /// </para>
    /// <para>
    /// The vector forms hold one count in each 32-bit lane. They split the count into its low and high 16 bits and
    /// multiply each half by the weight, so no lane wraps: each half product is less than 2^21, and a lane adds fewer
    /// than 2^6 of them. The scalar sum then adds the low sums and the high sums shifted left by 16. Each term and each
    /// partial sum is an integer below 2^53, so each double addition of the scalar form is exact. Thus the order of
    /// the additions does not change the result.
    /// </para>
    /// </remarks>
    /// <param name="population">The prefix code counts.</param>
    /// <param name="length">The number of prefix codes. It is more than 4.</param>
    /// <returns>The number of extra bits.</returns>
    private static double ExtraCost(ReadOnlySpan<uint> population, int length)
    {
        ref uint countBase = ref MemoryMarshal.GetReference(population[4..length]);
        ref uint weightBase = ref Unsafe.As<int, uint>(ref MemoryMarshal.GetReference(ExtraBitsWeights));
        nuint count = (uint)(length - 4);
        nuint j = 0;
        ulong cost = 0;

        // The same term index flows through descending widths. Each width starts at an even term, so the weights of a
        // block are the base weights plus j / 2.
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<uint> lowSum = Vector512<uint>.Zero;
            Vector512<uint> highSum = Vector512<uint>.Zero;
            for (; j + (uint)Vector512<uint>.Count <= count; j += (uint)Vector512<uint>.Count)
            {
                Vector512<uint> weights = Vector512.LoadUnsafe(ref weightBase) + Vector512.Create((uint)(j >> 1));
                Vector512<uint> counts = Vector512.LoadUnsafe(ref countBase, j);
                lowSum += (counts & Vector512.Create(0xffffu)) * weights;
                highSum += (counts >>> 16) * weights;
            }

            cost += Vector512.Sum(lowSum) + ((ulong)Vector512.Sum(highSum) << 16);
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<uint> lowSum = Vector256<uint>.Zero;
            Vector256<uint> highSum = Vector256<uint>.Zero;
            for (; j + (uint)Vector256<uint>.Count <= count; j += (uint)Vector256<uint>.Count)
            {
                Vector256<uint> weights = Vector256.LoadUnsafe(ref weightBase) + Vector256.Create((uint)(j >> 1));
                Vector256<uint> counts = Vector256.LoadUnsafe(ref countBase, j);
                lowSum += (counts & Vector256.Create(0xffffu)) * weights;
                highSum += (counts >>> 16) * weights;
            }

            cost += Vector256.Sum(lowSum) + ((ulong)Vector256.Sum(highSum) << 16);
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<uint> lowSum = Vector128<uint>.Zero;
            Vector128<uint> highSum = Vector128<uint>.Zero;
            for (; j + (uint)Vector128<uint>.Count <= count; j += (uint)Vector128<uint>.Count)
            {
                Vector128<uint> weights = Vector128.LoadUnsafe(ref weightBase) + Vector128.Create((uint)(j >> 1));
                Vector128<uint> counts = Vector128.LoadUnsafe(ref countBase, j);
                lowSum += (counts & Vector128.Create(0xffffu)) * weights;
                highSum += (counts >>> 16) * weights;
            }

            cost += Vector128.Sum(lowSum) + ((ulong)Vector128.Sum(highSum) << 16);
        }

        for (; j < count; j++)
        {
            cost += (ulong)((j + 2) >> 1) * Unsafe.Add(ref countBase, j);
        }

        return cost;
    }
}

/// <summary>
/// A histogram that owns its backing memory.
/// </summary>
internal sealed class OwnedVp8LHistogram : Vp8LHistogram, IDisposable
{
    /// <summary>
    /// The owner of the backing memory.
    /// </summary>
    private readonly IMemoryOwner<uint> bufferOwner;

    /// <summary>
    /// A value indicating whether the backing memory was released.
    /// </summary>
    private bool isDisposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="OwnedVp8LHistogram"/> class.
    /// The histogram owns <paramref name="bufferOwner"/> and disposes it.
    /// </summary>
    /// <param name="bufferOwner">The owner of the backing memory of <see cref="Vp8LHistogram.GetBufferSize"/> entries.</param>
    /// <param name="paletteCodeBits">The palette code bits.</param>
    private OwnedVp8LHistogram(IMemoryOwner<uint> bufferOwner, int paletteCodeBits)
        : base(bufferOwner.Memory, paletteCodeBits)
        => this.bufferOwner = bufferOwner;

    /// <summary>
    /// Creates an <see cref="OwnedVp8LHistogram"/> that is not a member of a <see cref="Vp8LHistogramSet"/>.
    /// </summary>
    /// <param name="memoryAllocator">The memory allocator.</param>
    /// <param name="paletteCodeBits">The palette code bits.</param>
    /// <returns>The new histogram with all counts set to zero. The caller owns the histogram and must dispose it.</returns>
    public static OwnedVp8LHistogram Create(MemoryAllocator memoryAllocator, int paletteCodeBits)
    {
        IMemoryOwner<uint> bufferOwner = memoryAllocator.Allocate<uint>(GetBufferSize(paletteCodeBits), AllocationOptions.Clean);
        return new OwnedVp8LHistogram(bufferOwner, paletteCodeBits);
    }

    /// <summary>
    /// Creates an <see cref="OwnedVp8LHistogram"/> that is not a member of a <see cref="Vp8LHistogramSet"/>.
    /// </summary>
    /// <param name="memoryAllocator">The memory allocator.</param>
    /// <param name="refs">The backward references to initialize the histogram with.</param>
    /// <param name="paletteCodeBits">The palette code bits.</param>
    /// <returns>The new histogram that holds the counts of <paramref name="refs"/>. The caller owns the histogram and must dispose it.</returns>
    public static OwnedVp8LHistogram Create(MemoryAllocator memoryAllocator, Vp8LBackwardReferences refs, int paletteCodeBits)
    {
        OwnedVp8LHistogram histogram = Create(memoryAllocator, paletteCodeBits);
        histogram.StoreRefs(refs, false, 0);
        return histogram;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (!this.isDisposed)
        {
            this.bufferOwner.Dispose();
            this.isDisposed = true;
        }
    }
}
