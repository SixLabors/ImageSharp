// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Formats.Jxl.Components.ColorConverters;
using SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;
using SixLabors.ImageSharp.Formats.Jxl.Components.Modular;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Jxl;

/// <content>
/// Contains the fast lossless mode, the lossless mode of libjxl at effort 1.
/// </content>
/// <remarks>
/// The frame has one global tree with one leaf for each channel, so each channel has its own prefix code, and all groups share the
/// codes. Three color channels use the YCoCg color transform. All leaves use the clamped gradient predictor. The residuals use the
/// hybrid integer configuration 0/0/0. A run of zero residuals becomes one zero literal and a copy of distance 1. The codes come from
/// the residuals of a few rows in the center of each group, added to a fixed base histogram. The code lengths of the literals are
/// limited, as libjxl limits them, so that a literal field is short.
/// </remarks>
internal sealed partial class JxlEncoderCore
{
    /// <summary>
    /// The number of residuals that the run decision of the fast lossless mode looks at together. A run starts or ends only at the
    /// borders of these chunks. libjxl uses 32 with AVX-512. The size is fixed here, so all instruction sets give the same output.
    /// </summary>
    private const int FastChunkSize = 32;

    /// <summary>
    /// The shortest copy of the fast lossless mode. A run of zeros is one zero literal and a copy, so a run has at least 8 zeros.
    /// </summary>
    private const int FastCopyMinimumLength = 7;

    /// <summary>
    /// The number of literal symbols of a fast lossless code: the 0/0/0 tokens of residuals below 2^18.
    /// </summary>
    private const int FastRawSymbolCount = 19;

    /// <summary>
    /// The number of copy-length symbols of a fast lossless code: the 4/0/0 tokens of the lengths.
    /// </summary>
    private const int FastCopySymbolCount = 33;

    /// <summary>
    /// The number of short runs whose complete field each code keeps.
    /// </summary>
    private const int FastRunCacheSize = 32;

    /// <summary>
    /// The largest number of bytes that one row of a channel writes, with the copy that ends the channel and the 8 bytes that the field
    /// writer stores past the written bytes. A chunk writes at most one run field of 39 bits (8 bits of the zero literal, 15 code bits
    /// and 16 extra bits for a run of at most 2^16 values) and 32 literals of at most 26 bits (8 code bits and 18 extra bits). The
    /// longest row is a palette row of at most 512 values, with 16 chunks: 13936 bits, or 1742 bytes.
    /// </summary>
    private const int FastRowBytes = 2048;

    /// <summary>
    /// The number of entries of the color hash table of the palette detection.
    /// </summary>
    private const int FastPaletteHashSize = 1 << 16;

    /// <summary>
    /// The largest number of palette colors, with the color 0. A palette index is then at most 511, so its gradient residual has at most
    /// 10 bits, as a sample of 8 bits with YCoCg.
    /// </summary>
    private const int FastMaximumPaletteColors = 512;

    /// <summary>
    /// Gets the base literal counts of libjxl. They are added to the sampled counts times 256.
    /// </summary>
    private static ReadOnlySpan<ushort> FastBaseRawCounts => [3843, 852, 1270, 1214, 1014, 727, 481, 300, 159, 51, 5, 1, 1, 1, 1, 1, 1, 1, 1];

    /// <summary>
    /// Gets the base copy-length counts of libjxl. They are added to the sampled counts times 256.
    /// </summary>
    private static ReadOnlySpan<byte> FastBaseCopyCounts =>
        [29, 27, 25, 23, 21, 21, 19, 18, 21, 17, 16, 15, 15, 14, 13, 13, 137, 98, 61, 34, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0];

    /// <summary>
    /// Gets the shortest code lengths of the literal symbols and the copy symbol of samples of at most 8 bits: no limit.
    /// </summary>
    private static ReadOnlySpan<byte> FastMinimumLengths8 => [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    /// <summary>
    /// Gets the longest code lengths of the literal symbols and the copy symbol of samples of at most 8 bits. A literal field then has
    /// at most 16 bits.
    /// </summary>
    private static ReadOnlySpan<byte> FastMaximumLengths8 => [7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 10];

    /// <summary>
    /// Gets the shortest code lengths of the literal symbols and the copy symbol of 16-bit samples.
    /// </summary>
    private static ReadOnlySpan<byte> FastMinimumLengths16 => [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 8, 8, 8, 8, 8, 8, 7];

    /// <summary>
    /// Gets the longest code lengths of the literal symbols and the copy symbol of 16-bit samples.
    /// </summary>
    private static ReadOnlySpan<byte> FastMaximumLengths16 => [7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 8, 8, 8, 8, 8, 8, 10];

    /// <summary>
    /// Gets the token values of the global tree: one split on the channel property for each of the three inner nodes, then the four
    /// leaves. A split is the property plus one and the packed split value: channel greater than 1, then greater than 2 and greater
    /// than 0. A leaf is 0, the gradient predictor 5, no offset, multiplier exponent 0 and multiplier 1 stored as 0. So the leaves hold
    /// channels 3, 2, 1 and 0, in this order.
    /// </summary>
    private static ReadOnlySpan<byte> FastTreeValues => [1, 2, 1, 4, 1, 0, 0, 5, 0, 0, 0, 0, 5, 0, 0, 0, 0, 5, 0, 0, 0, 0, 5, 0, 0, 0];

    /// <summary>
    /// Gets the fields of the tree values 0 to 5: the 2-bit code of the 0/0/0 token, least-significant bit first, then the extra bits.
    /// </summary>
    private static ReadOnlySpan<byte> FastTreeFields => [0b00, 0b10, 0b001, 0b101, 0b0011, 0b0111];

    /// <summary>
    /// Gets the bit counts of <see cref="FastTreeFields"/>.
    /// </summary>
    private static ReadOnlySpan<byte> FastTreeFieldBits => [2, 2, 3, 3, 4, 4];

    /// <summary>
    /// Writes one frame with the fast lossless mode: the global section with the tree and the codes, then the groups.
    /// </summary>
    /// <remarks>
    /// libjxl at effort 1 runs this mode with effort 2, and the sampling and the palette rules below use that effort. An 8-bit frame
    /// with few colors codes palette indices instead of the color channels.
    /// </remarks>
    /// <typeparam name="TPixel">The source pixel type.</typeparam>
    /// <typeparam name="TColor">The closed color packing operator.</typeparam>
    /// <typeparam name="TColorState">The type of the prepared state of <typeparamref name="TColor"/>.</typeparam>
    /// <typeparam name="TAlpha">The closed alpha packing operator.</typeparam>
    /// <typeparam name="TAlphaState">The type of the prepared state of <typeparamref name="TAlpha"/>.</typeparam>
    /// <typeparam name="TBlack">The closed black packing operator.</typeparam>
    /// <typeparam name="TBlackState">The type of the prepared state of <typeparamref name="TBlack"/>.</typeparam>
    /// <typeparam name="TAlphaDecode">The closed alpha reconstruction operator.</typeparam>
    /// <typeparam name="TAlphaDecodeState">The type of the prepared state of <typeparamref name="TAlphaDecode"/>.</typeparam>
    /// <param name="image">The source frame.</param>
    /// <param name="combined">Whether the frame has one section, which holds the global data and the only group.</param>
    /// <param name="clearTransparent">Whether conversion clears hidden transparent colors.</param>
    /// <param name="pixelRow">The reusable working pixel row.</param>
    /// <param name="floatRows">The reusable conversion rows.</param>
    /// <param name="sectionSizes">The retained section lengths.</param>
    /// <param name="output">The retained output buffer.</param>
    /// <param name="colorState">The prepared state of the selected color sample operation.</param>
    /// <param name="alphaState">The prepared state of the selected alpha sample operation.</param>
    /// <param name="blackState">The prepared state of the selected black sample operation.</param>
    /// <param name="alphaDecodeState">The prepared state of the selected alpha reconstruction.</param>
    /// <param name="cancellationToken">The token checked between groups and rows.</param>
    private void WriteFastLosslessFrame<TPixel, TColor, TColorState, TAlpha, TAlphaState, TBlack, TBlackState, TAlphaDecode, TAlphaDecodeState>(
        ImageFrame<TPixel> image,
        bool combined,
        bool clearTransparent,
        Span<Vector4> pixelRow,
        Span<float> floatRows,
        Span<uint> sectionSizes,
        Span<byte> output,
        in TColorState colorState,
        in TAlphaState alphaState,
        in TBlackState blackState,
        in TAlphaDecodeState alphaDecodeState,
        CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
        where TColor : struct, JxlSampleConverter.IConversionOperator<float, int, TColorState>
        where TAlpha : struct, JxlSampleConverter.IConversionOperator<float, int, TAlphaState>
        where TBlack : struct, JxlSampleConverter.IConversionOperator<float, int, TBlackState>
        where TAlphaDecode : struct, JxlSampleConverter.IConversionOperator<int, float, TAlphaDecodeState>
    {
        // Only 8-bit integer samples can use a palette. The color hash table holds each color at the hash of its packed components, and
        // the lookup table holds the palette index at the same hash.
        int depth = this.bitDepth.BitsPerSample;
        bool paletteDepth = depth == 8 && this.bitDepth.ExponentBits == 0;
        using IMemoryOwner<uint>? paletteOwner = paletteDepth ? this.memoryAllocator.Allocate<uint>(FastPaletteHashSize, AllocationOptions.Clean) : null;
        using IMemoryOwner<short>? lookupOwner = paletteDepth ? this.memoryAllocator.Allocate<short>(FastPaletteHashSize, AllocationOptions.Clean) : null;
        Span<uint> palette = paletteOwner is null ? [] : paletteOwner.GetSpan();
        Span<short> lookup = lookupOwner is null ? [] : lookupOwner.GetSpan();

        // The residual row holds complete chunks of the longest row: a group row or a palette row. So a chunk at the end of a row reads
        // inside the buffer. The palette code also uses it for the packed colors of a row.
        using IMemoryOwner<uint> residualOwner = this.memoryAllocator.Allocate<uint>(
            ((Math.Max(this.groupWidth, FastMaximumPaletteColors) + FastChunkSize - 1) / FastChunkSize) * FastChunkSize,
            AllocationOptions.Clean);

        Span<uint> residuals = residualOwner.GetSpan();
        int paletteColors = 0;
        if (paletteDepth)
        {
            paletteColors = this.DetectFastLosslessPalette<TPixel, TColor, TColorState, TAlpha, TAlphaState, TBlack, TBlackState, TAlphaDecode,
                TAlphaDecodeState>(
                image,
                clearTransparent,
                pixelRow,
                floatRows,
                palette,
                lookup,
                residuals,
                in colorState,
                in alphaState,
                in blackState,
                in alphaDecodeState,
                cancellationToken);
        }

        // The counts of the four channel codes: the literal counts of all channels, then the copy-length counts of all channels.
        using IMemoryOwner<ulong> countOwner = this.memoryAllocator.Allocate<ulong>(4 * (FastRawSymbolCount + FastCopySymbolCount), AllocationOptions.Clean);
        using IMemoryOwner<FastLosslessCode> codeOwner = this.memoryAllocator.Allocate<FastLosslessCode>(4);
        Span<ulong> rawCounts = countOwner.GetSpan()[..(4 * FastRawSymbolCount)];
        Span<ulong> copyCounts = countOwner.GetSpan().Slice(4 * FastRawSymbolCount, 4 * FastCopySymbolCount);
        Span<FastLosslessCode> codes = codeOwner.GetSpan()[..4];

        // The palette indices of a frame with one section use the second code, because the global section holds the palette before
        // them. Otherwise the groups hold only the indices, which use the first code.
        int indexCode = combined ? 1 : 0;

        // The sampling reads 4 rows of each full group: the rows in the center of the group, after one row that only gives the
        // predictions. It reads complete chunks of each row only.
        for (int index = 0; index < this.layout.GroupCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Rectangle bounds = this.GetGroupBounds(image, index);
            int sampleRows = 4 * bounds.Height / GroupDimension;
            int sampleStart = Math.Max(0, bounds.Height - sampleRows) / 2;
            int sampleCount = Math.Max(0, Math.Min(sampleRows, bounds.Height - sampleStart - 1));
            int sampleWidth = bounds.Width / FastChunkSize * FastChunkSize;
            if (sampleCount == 0 || sampleWidth == 0)
            {
                continue;
            }

            Rectangle sampleBounds = new(bounds.X, bounds.Y + sampleStart, sampleWidth, sampleCount + 1);
            this.ConvertRows<TPixel, TColor, TColorState, TAlpha, TAlphaState, TBlack, TBlackState, TAlphaDecode, TAlphaDecodeState>(
                image,
                sampleBounds,
                clearTransparent,
                pixelRow,
                floatRows,
                in colorState,
                in alphaState,
                in blackState,
                in alphaDecodeState,
                cancellationToken);

            if (paletteColors != 0)
            {
                this.ApplyFastLosslessPalette(sampleBounds.Size, lookup, residuals);
                CollectFastLosslessChannel(
                    this.GetComponentRegion(0),
                    sampleBounds.Size,
                    residuals,
                    rawCounts.Slice(indexCode * FastRawSymbolCount, FastRawSymbolCount),
                    copyCounts.Slice(indexCode * FastCopySymbolCount, FastCopySymbolCount));

                continue;
            }

            this.ApplyFastLosslessColorTransform(sampleBounds.Size);
            for (int component = 0; component < this.componentCount; component++)
            {
                CollectFastLosslessChannel(
                    this.GetComponentRegion(component),
                    sampleBounds.Size,
                    residuals,
                    rawCounts.Slice(component * FastRawSymbolCount, FastRawSymbolCount),
                    copyCounts.Slice(component * FastCopySymbolCount, FastCopySymbolCount));
            }
        }

        // The literal symbols above the largest token of the samples get no base count. YCoCg adds one bit to the chroma channels, and
        // the gradient residual adds one more bit. A palette index has at most 9 bits. The mode takes only 8-bit and 16-bit samples.
        int symbolCount = depth == 8 ? depth + (this.colorComponents == 3 || paletteColors != 0 ? 3 : 2) : 19;
        for (int c = 0; c < 4; c++)
        {
            Span<ulong> raw = rawCounts.Slice(c * FastRawSymbolCount, FastRawSymbolCount);
            Span<ulong> copy = copyCounts.Slice(c * FastCopySymbolCount, FastCopySymbolCount);
            for (int i = 0; i < raw.Length; i++)
            {
                raw[i] = (raw[i] << 8) + (i < symbolCount ? FastBaseRawCounts[i] : 0U);
            }

            for (int i = 0; i < copy.Length; i++)
            {
                copy[i] = (copy[i] << 8) + FastBaseCopyCounts[i];
            }
        }

        if (paletteColors != 0)
        {
            // The first code also codes the palette. Each token up to the token of the largest index residual gets a code, and the
            // tokens above it up to 9, which only the palette can use, get the count 1.
            JxlHybridUint.Zero.Encode((uint)(2 * (paletteColors - 1)), out uint paletteToken, out _, out _);
            for (int i = 0; i <= paletteToken; i++)
            {
                rawCounts[i] = Math.Max(rawCounts[i], 1UL);
            }

            for (int i = (int)paletteToken + 1; i < 10; i++)
            {
                rawCounts[i] = 1;
            }
        }

        ReadOnlySpan<byte> minimum = depth == 8 ? FastMinimumLengths8 : FastMinimumLengths16;
        ReadOnlySpan<byte> maximum = depth == 8 ? FastMaximumLengths8 : FastMaximumLengths16;

        for (int c = 0; c < 4; c++)
        {
            this.BuildFastLosslessCode(
                rawCounts.Slice(c * FastRawSymbolCount, FastRawSymbolCount),
                copyCounts.Slice(c * FastCopySymbolCount, FastCopySymbolCount),
                minimum,
                maximum,
                ref codes[c]);
        }

        // A literal of a sample of at most 8 bits has at most 16 bits, so four literals fit one field.
        bool narrow = depth == 8;
        this.WriteFastLosslessGlobal(codes, paletteColors, output);
        if (paletteColors != 0)
        {
            this.WriteFastLosslessPalette(palette, paletteColors, ref codes[0], residuals, output, cancellationToken);
        }

        if (!combined)
        {
            // The global section has no samples, because each channel is larger than one group. The DC sections and the AC-global
            // section are empty.
            this.FlushBits(output);
            sectionSizes[0] = GetSectionSize(this.payload.Position);
        }

        for (int index = 0; index < this.layout.GroupCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Rectangle bounds = this.GetGroupBounds(image, index);
            long sectionStart = combined ? 0 : this.payload.Position;
            this.ConvertRows<TPixel, TColor, TColorState, TAlpha, TAlphaState, TBlack, TBlackState, TAlphaDecode, TAlphaDecodeState>(
                image,
                bounds,
                clearTransparent,
                pixelRow,
                floatRows,
                in colorState,
                in alphaState,
                in blackState,
                in alphaDecodeState,
                cancellationToken);

            if (!combined)
            {
                // The group stream header: the global tree, the default weighted predictor and no transforms.
                this.WriteBits(1, 1, output);
                this.WriteBits(1, 1, output);
                this.WriteBits(2, 0, output);
            }

            if (paletteColors != 0)
            {
                this.ApplyFastLosslessPalette(bounds.Size, lookup, residuals);
                this.WriteFastLosslessChannel(this.GetComponentRegion(0), bounds.Size, ref codes[indexCode], residuals, narrow, output, cancellationToken);
            }
            else
            {
                // The decoder reads the channels one after the other, so each channel writes all its rows.
                this.ApplyFastLosslessColorTransform(bounds.Size);
                for (int component = 0; component < this.componentCount; component++)
                {
                    this.WriteFastLosslessChannel(
                        this.GetComponentRegion(component), bounds.Size, ref codes[component], residuals, narrow, output, cancellationToken);
                }
            }

            this.FlushBits(output);
            sectionSizes[combined ? 0 : 2 + this.layout.DcGroupCount + index] = GetSectionSize(this.payload.Position - sectionStart);
        }
    }

    /// <summary>
    /// Finds the palette of an 8-bit frame as libjxl finds it, and fills the index lookup table.
    /// </summary>
    /// <remarks>
    /// Each color goes to the slot of its hash in the color table. A slot that already holds a different color is a collision, and the
    /// frame then has no palette. The color 0 is always index 0. A palette needs at most <see cref="FastMaximumPaletteColors"/> colors,
    /// and a gray frame needs few colors for its range of levels. The other colors get indices in the order of their luma, times alpha
    /// with four channels. Equal keys keep the order of the packed colors.
    /// </remarks>
    /// <typeparam name="TPixel">The source pixel type.</typeparam>
    /// <typeparam name="TColor">The closed color packing operator.</typeparam>
    /// <typeparam name="TColorState">The type of the prepared state of <typeparamref name="TColor"/>.</typeparam>
    /// <typeparam name="TAlpha">The closed alpha packing operator.</typeparam>
    /// <typeparam name="TAlphaState">The type of the prepared state of <typeparamref name="TAlpha"/>.</typeparam>
    /// <typeparam name="TBlack">The closed black packing operator.</typeparam>
    /// <typeparam name="TBlackState">The type of the prepared state of <typeparamref name="TBlack"/>.</typeparam>
    /// <typeparam name="TAlphaDecode">The closed alpha reconstruction operator.</typeparam>
    /// <typeparam name="TAlphaDecodeState">The type of the prepared state of <typeparamref name="TAlphaDecode"/>.</typeparam>
    /// <param name="image">The source frame.</param>
    /// <param name="clearTransparent">Whether conversion clears hidden transparent colors.</param>
    /// <param name="pixelRow">The reusable working pixel row.</param>
    /// <param name="floatRows">The reusable conversion rows.</param>
    /// <param name="palette">The cleared color hash table. It receives the palette colors without the color 0, in index order.</param>
    /// <param name="lookup">The cleared lookup table. It receives the index of each palette color at the hash of the color.</param>
    /// <param name="colors">The scratch for the packed colors of one row, at least one group row long.</param>
    /// <param name="colorState">The prepared state of the selected color sample operation.</param>
    /// <param name="alphaState">The prepared state of the selected alpha sample operation.</param>
    /// <param name="blackState">The prepared state of the selected black sample operation.</param>
    /// <param name="alphaDecodeState">The prepared state of the selected alpha reconstruction.</param>
    /// <param name="cancellationToken">The token checked before each row.</param>
    /// <returns>The number of palette colors with the color 0, or 0 when the frame has no palette.</returns>
    private int DetectFastLosslessPalette<TPixel, TColor, TColorState, TAlpha, TAlphaState, TBlack, TBlackState, TAlphaDecode, TAlphaDecodeState>(
        ImageFrame<TPixel> image,
        bool clearTransparent,
        Span<Vector4> pixelRow,
        Span<float> floatRows,
        Span<uint> palette,
        Span<short> lookup,
        Span<uint> colors,
        in TColorState colorState,
        in TAlphaState alphaState,
        in TBlackState blackState,
        in TAlphaDecodeState alphaDecodeState,
        CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
        where TColor : struct, JxlSampleConverter.IConversionOperator<float, int, TColorState>
        where TAlpha : struct, JxlSampleConverter.IConversionOperator<float, int, TAlphaState>
        where TBlack : struct, JxlSampleConverter.IConversionOperator<float, int, TBlackState>
        where TAlphaDecode : struct, JxlSampleConverter.IConversionOperator<int, float, TAlphaDecodeState>
    {
        // The rows are converted one at a time, so the detection stops at the first row with a collision. The first color is never
        // equal to the previous color, because a packed color has at most 32 bits and the previous color starts above them.
        ulong previous = ulong.MaxValue;
        for (int index = 0; index < this.layout.GroupCount; index++)
        {
            Rectangle bounds = this.GetGroupBounds(image, index);
            for (int y = 0; y < bounds.Height; y++)
            {
                this.ConvertRows<TPixel, TColor, TColorState, TAlpha, TAlphaState, TBlack, TBlackState, TAlphaDecode, TAlphaDecodeState>(
                    image,
                    new Rectangle(bounds.X, bounds.Y + y, bounds.Width, 1),
                    clearTransparent,
                    pixelRow,
                    floatRows,
                    in colorState,
                    in alphaState,
                    in blackState,
                    in alphaDecodeState,
                    cancellationToken);

                // A color equal to the color before it finds its own slot with itself, so it changes nothing and is skipped.
                bool collided = false;
                Span<uint> rowColors = colors[..bounds.Width];
                this.PackFastPaletteRow(0, rowColors);
                foreach (uint color in rowColors)
                {
                    if (color == previous)
                    {
                        continue;
                    }

                    previous = color;
                    ref uint slot = ref palette[GetFastPaletteHash(color)];
                    collided |= slot != 0 && slot != color;
                    slot = color;
                }

                if (collided)
                {
                    return 0;
                }
            }
        }

        // Move the colors to the front of the table, in table order. The color 0 is always a palette color.
        int paletteColors = 1;
        int entries = 0;
        bool hasColor = false;
        int minimumGreen = 255;
        int maximumGreen = 0;
        for (int k = 0; k < palette.Length; k++)
        {
            uint color = palette[k];
            if (color == 0)
            {
                continue;
            }

            palette[entries++] = color;
            int red = (int)(color & 0xFF);
            int green = (int)((color >> 8) & 0xFF);
            int blue = (int)((color >> 16) & 0xFF);
            hasColor |= red != green || red != blue;
            minimumGreen = Math.Min(minimumGreen, green);
            maximumGreen = Math.Max(maximumGreen, green);
            if (entries + paletteColors > FastMaximumPaletteColors)
            {
                return 0;
            }
        }

        // A gray frame with nearly all levels of its range codes better without a palette.
        if (!hasColor && maximumGreen - minimumGreen < entries * 1.4F)
        {
            return 0;
        }

        Span<uint> entryColors = palette[..entries];
        entryColors.Sort(new FastPaletteComparer(this.componentCount == 4));
        foreach (uint color in entryColors)
        {
            lookup[GetFastPaletteHash(color)] = (short)paletteColors++;
        }

        return paletteColors;
    }

    /// <summary>
    /// Packs the components of one converted row into palette colors: component c in byte c.
    /// </summary>
    /// <param name="y">The row in the group.</param>
    /// <param name="colors">Receives the packed colors. The length is the row width.</param>
    private void PackFastPaletteRow(int y, Span<uint> colors)
    {
        // The first component sets the colors, and each other component adds its byte. The components are 8-bit, so the bytes do not
        // overlap.
        for (int c = 0; c < this.componentCount; c++)
        {
            ReadOnlySpan<uint> row = MemoryMarshal.Cast<int, uint>(this.GetComponentRow(c, y)[..colors.Length]);
            ref uint source = ref MemoryMarshal.GetReference(row);
            ref uint destination = ref MemoryMarshal.GetReference(colors);
            int shift = 8 * c;
            nuint x = 0;
            nuint length = (uint)colors.Length;
            if (Vector512.IsHardwareAccelerated)
            {
                for (; x + (uint)Vector512<uint>.Count <= length; x += (uint)Vector512<uint>.Count)
                {
                    Vector512<uint> value = Vector512.LoadUnsafe(ref source, x) << shift;
                    (c == 0 ? value : value | Vector512.LoadUnsafe(ref destination, x)).StoreUnsafe(ref destination, x);
                }
            }

            if (Vector256.IsHardwareAccelerated)
            {
                for (; x + (uint)Vector256<uint>.Count <= length; x += (uint)Vector256<uint>.Count)
                {
                    Vector256<uint> value = Vector256.LoadUnsafe(ref source, x) << shift;
                    (c == 0 ? value : value | Vector256.LoadUnsafe(ref destination, x)).StoreUnsafe(ref destination, x);
                }
            }

            if (Vector128.IsHardwareAccelerated)
            {
                for (; x + (uint)Vector128<uint>.Count <= length; x += (uint)Vector128<uint>.Count)
                {
                    Vector128<uint> value = Vector128.LoadUnsafe(ref source, x) << shift;
                    (c == 0 ? value : value | Vector128.LoadUnsafe(ref destination, x)).StoreUnsafe(ref destination, x);
                }
            }

            for (; x < length; x++)
            {
                uint value = Unsafe.Add(ref source, x) << shift;
                Unsafe.Add(ref destination, x) = c == 0 ? value : value | Unsafe.Add(ref destination, x);
            }
        }
    }

    /// <summary>
    /// Gets the slot of a packed color in the color hash table: the top 16 bits of the color times a large odd constant. The color 0
    /// has the slot 0.
    /// </summary>
    /// <param name="color">The packed color.</param>
    /// <returns>The slot.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetFastPaletteHash(uint color) => (int)((color * 2654435761U) >> 16);

    /// <summary>
    /// Replaces the first component row of each converted row with the palette index of each sample.
    /// </summary>
    /// <param name="size">The size of the converted rows.</param>
    /// <param name="lookup">The lookup table of the palette indices.</param>
    /// <param name="colors">The scratch for the packed colors of one row, at least one group row long.</param>
    private void ApplyFastLosslessPalette(Size size, ReadOnlySpan<short> lookup, Span<uint> colors)
    {
        Span<uint> rowColors = colors[..size.Width];
        for (int y = 0; y < size.Height; y++)
        {
            // The colors are packed before the first component row receives the indices.
            // A color equal to the color before it has the same index.
            this.PackFastPaletteRow(y, rowColors);
            Span<int> indices = this.GetComponentRow(0, y)[..size.Width];
            ulong previous = ulong.MaxValue;
            int index = 0;
            for (int x = 0; x < indices.Length; x++)
            {
                uint color = rowColors[x];
                if (color != previous)
                {
                    previous = color;
                    index = lookup[GetFastPaletteHash(color)];
                }

                indices[x] = index;
            }
        }
    }

    /// <summary>
    /// Writes the palette channel of the global section: one row for each component, and one column for each palette color. The first
    /// column is the color 0.
    /// </summary>
    /// <param name="palette">The palette colors without the color 0, in index order.</param>
    /// <param name="colors">The number of palette colors with the color 0.</param>
    /// <param name="code">The code of the palette channel.</param>
    /// <param name="residuals">The residual row buffer.</param>
    /// <param name="output">The retained output buffer.</param>
    /// <param name="cancellationToken">The token checked before each row.</param>
    private void WriteFastLosslessPalette(
        ReadOnlySpan<uint> palette,
        int colors,
        ref FastLosslessCode code,
        Span<uint> residuals,
        Span<byte> output,
        CancellationToken cancellationToken)
    {
        using Buffer2D<int> channel = this.memoryAllocator.Allocate2D<int>(colors, this.componentCount);
        for (int c = 0; c < this.componentCount; c++)
        {
            Span<int> row = channel.DangerousGetRowSpan(c);
            row[0] = 0;
            for (int i = 1; i < colors; i++)
            {
                row[i] = (int)((palette[i - 1] >> (8 * c)) & 0xFF);
            }
        }

        this.WriteFastLosslessChannel(channel.GetRegion(), new Size(colors, this.componentCount), ref code, residuals, true, output, cancellationToken);
    }

    /// <summary>
    /// Gets the rows of one converted component of the group.
    /// </summary>
    /// <param name="component">The component.</param>
    /// <returns>The component rows.</returns>
    private Buffer2DRegion<int> GetComponentRegion(int component)
        => this.sampleRegion.GetSubRegion(0, component * this.groupHeight, this.groupWidth, this.groupHeight);

    /// <summary>
    /// Converts the RGB rows of the converted group to YCoCg in place. One color channel has no color transform.
    /// </summary>
    /// <param name="size">The size of the converted rows.</param>
    private void ApplyFastLosslessColorTransform(Size size)
    {
        if (this.colorComponents != 3)
        {
            return;
        }

        for (int y = 0; y < size.Height; y++)
        {
            Span<int> red = this.GetComponentRow(0, y)[..size.Width];
            Span<int> green = this.GetComponentRow(1, y)[..size.Width];
            Span<int> blue = this.GetComponentRow(2, y)[..size.Width];
            JxlModularColorTransform.ApplyForward(6, red, green, blue, red, green, blue);
        }
    }

    /// <summary>
    /// Counts the literal and copy-length tokens of the sampled rows of one channel. The first row only gives the predictions of the
    /// second row. The run that is open at the end is not counted, as libjxl does, because its length is not known.
    /// </summary>
    /// <param name="channel">The rows of the channel.</param>
    /// <param name="size">The size of the converted rows. The width is a multiple of <see cref="FastChunkSize"/>.</param>
    /// <param name="residuals">The residual row buffer.</param>
    /// <param name="rawCounts">The literal counts of the channel.</param>
    /// <param name="copyCounts">The copy-length counts of the channel.</param>
    private static void CollectFastLosslessChannel(
        Buffer2DRegion<int> channel,
        Size size,
        Span<uint> residuals,
        Span<ulong> rawCounts,
        Span<ulong> copyCounts)
    {
        ref uint source = ref MemoryMarshal.GetReference(residuals);
        int run = 0;
        for (int y = 1; y < size.Height; y++)
        {
            JxlModularPredictor.PackGradientResiduals(
                0,
                channel.DangerousGetRowSpan(y)[..size.Width],
                channel.DangerousGetRowSpan(y - 1)[..size.Width],
                residuals[..size.Width]);

            for (int x = 0; x < size.Width; x += FastChunkSize)
            {
                ref uint chunk = ref Unsafe.Add(ref source, (uint)x);
                int count = Math.Min(FastChunkSize, size.Width - x);
                int prefix = Math.Min(count, BitOperations.TrailingZeroCount(~FastLosslessFieldOperator.GetZeroMask(ref chunk)));
                if (ContinueFastRun(ref run, prefix, count, out int completed, out int skip))
                {
                    continue;
                }

                // A run is one zero literal and one copy.
                if (completed != 0)
                {
                    rawCounts[0]++;
                    JxlHybridUint.Split400.Encode((uint)(completed - FastCopyMinimumLength - 1), out uint copyToken, out _, out _);
                    copyCounts[(int)copyToken]++;
                }

                for (int i = skip; i < count; i++)
                {
                    JxlHybridUint.Zero.Encode(Unsafe.Add(ref chunk, (uint)i), out uint token, out _, out _);
                    rawCounts[(int)token]++;
                }
            }
        }
    }

    /// <summary>
    /// Applies the run rule of libjxl to one chunk. A chunk that is all zeros continues an open run, or opens a run when it is longer
    /// than <see cref="FastCopyMinimumLength"/>. Otherwise an open run, with the leading zeros of the chunk, ends when it is longer than
    /// <see cref="FastCopyMinimumLength"/>, and the rest of the chunk is literals. Shorter runs are literals.
    /// </summary>
    /// <param name="run">The length of the open run: 0, or more than <see cref="FastCopyMinimumLength"/>.</param>
    /// <param name="prefix">The number of leading zero residuals of the chunk.</param>
    /// <param name="count">The number of residuals of the chunk.</param>
    /// <param name="completed">The length of the run that ends before the literals, or 0 when no run ends.</param>
    /// <param name="skip">The number of leading residuals of the chunk that the completed run holds.</param>
    /// <returns><see langword="true"/> when the chunk only continues the run, so it has no literals.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ContinueFastRun(ref int run, int prefix, int count, out int completed, out int skip)
    {
        if (prefix == count && (run > 0 || prefix > FastCopyMinimumLength))
        {
            run += prefix;
            completed = 0;
            skip = 0;
            return true;
        }

        if (run + prefix > FastCopyMinimumLength)
        {
            completed = run + prefix;
            skip = prefix;
        }
        else
        {
            // The run is 0 here, because an open run is longer than the minimum.
            completed = 0;
            skip = 0;
        }

        run = 0;
        return false;
    }

    /// <summary>
    /// Writes the residuals of one channel with its fast lossless code.
    /// </summary>
    /// <param name="channel">The rows of the channel.</param>
    /// <param name="size">The channel size.</param>
    /// <param name="code">The code of the channel.</param>
    /// <param name="residuals">The residual row buffer.</param>
    /// <param name="narrow">Whether each literal field has at most 16 bits, so four literals fit one field.</param>
    /// <param name="output">The retained output buffer.</param>
    /// <param name="cancellationToken">The token checked before each row.</param>
    private void WriteFastLosslessChannel(
        Buffer2DRegion<int> channel,
        Size size,
        ref FastLosslessCode code,
        Span<uint> residuals,
        bool narrow,
        Span<byte> output,
        CancellationToken cancellationToken)
    {
        // The bit state stays in locals, as in WriteSampleStream. The helpers that take it by reference are inlined.
        ulong buffer = this.bits;
        int bufferBits = this.pendingBits;
        int bufferedBytes = this.bufferedBytes;
        ref uint source = ref MemoryMarshal.GetReference(residuals);
        ref int table = ref Unsafe.As<InlineArray32<int>, int>(ref code.Raw);
        InlineArray8<ulong> fieldStorage = default;
        InlineArray8<ulong> fieldBitStorage = default;
        ref ulong fields = ref Unsafe.As<InlineArray8<ulong>, ulong>(ref fieldStorage);
        ref ulong fieldBits = ref Unsafe.As<InlineArray8<ulong>, ulong>(ref fieldBitStorage);
        int run = 0;

        for (int y = 0; y < size.Height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (bufferedBytes > output.Length - FastRowBytes)
            {
                this.outputStream.Write(output[..bufferedBytes]);
                bufferedBytes = 0;
            }

            JxlModularPredictor.PackGradientResiduals(
                0,
                channel.DangerousGetRowSpan(y)[..size.Width],
                y == 0 ? [] : channel.DangerousGetRowSpan(y - 1)[..size.Width],
                residuals[..size.Width]);

            for (int x = 0; x < size.Width; x += FastChunkSize)
            {
                // Each chunk is loaded once. The zero mask of the loaded lanes decides the run, then the same lanes give the literal
                // fields. The lanes outside the literals of the chunk give empty fields.
                ref uint chunk = ref Unsafe.Add(ref source, (uint)x);
                int count = Math.Min(FastChunkSize, size.Width - x);
                if (Vector512.IsHardwareAccelerated)
                {
                    Vector512<uint> v0 = Vector512.LoadUnsafe(ref chunk);
                    Vector512<uint> v1 = Vector512.LoadUnsafe(ref chunk, 16);
                    uint zeros = FastLosslessFieldOperator.GetZeroMask(v0) | (FastLosslessFieldOperator.GetZeroMask(v1) << 16);
                    if (!BeginFastChunk(zeros, count, ref run, ref code, out int skip, ref buffer, ref bufferBits, ref bufferedBytes, output))
                    {
                        continue;
                    }

                    AppendFastBlock(v0, 0, skip, count, narrow, ref table, ref fields, ref fieldBits, ref buffer, ref bufferBits, ref bufferedBytes, output);
                    AppendFastBlock(v1, 16, skip, count, narrow, ref table, ref fields, ref fieldBits, ref buffer, ref bufferBits, ref bufferedBytes, output);
                }
                else if (Vector256.IsHardwareAccelerated)
                {
                    Vector256<uint> v0 = Vector256.LoadUnsafe(ref chunk);
                    Vector256<uint> v1 = Vector256.LoadUnsafe(ref chunk, 8);
                    Vector256<uint> v2 = Vector256.LoadUnsafe(ref chunk, 16);
                    Vector256<uint> v3 = Vector256.LoadUnsafe(ref chunk, 24);
                    uint zeros = FastLosslessFieldOperator.GetZeroMask(v0) | (FastLosslessFieldOperator.GetZeroMask(v1) << 8)
                        | (FastLosslessFieldOperator.GetZeroMask(v2) << 16) | (FastLosslessFieldOperator.GetZeroMask(v3) << 24);

                    if (!BeginFastChunk(zeros, count, ref run, ref code, out int skip, ref buffer, ref bufferBits, ref bufferedBytes, output))
                    {
                        continue;
                    }

                    AppendFastBlock(v0, 0, skip, count, narrow, ref table, ref fields, ref fieldBits, ref buffer, ref bufferBits, ref bufferedBytes, output);
                    AppendFastBlock(v1, 8, skip, count, narrow, ref table, ref fields, ref fieldBits, ref buffer, ref bufferBits, ref bufferedBytes, output);
                    AppendFastBlock(v2, 16, skip, count, narrow, ref table, ref fields, ref fieldBits, ref buffer, ref bufferBits, ref bufferedBytes, output);
                    AppendFastBlock(v3, 24, skip, count, narrow, ref table, ref fields, ref fieldBits, ref buffer, ref bufferBits, ref bufferedBytes, output);
                }
                else if (Vector128.IsHardwareAccelerated)
                {
                    Vector128<uint> v0 = Vector128.LoadUnsafe(ref chunk);
                    Vector128<uint> v1 = Vector128.LoadUnsafe(ref chunk, 4);
                    Vector128<uint> v2 = Vector128.LoadUnsafe(ref chunk, 8);
                    Vector128<uint> v3 = Vector128.LoadUnsafe(ref chunk, 12);
                    Vector128<uint> v4 = Vector128.LoadUnsafe(ref chunk, 16);
                    Vector128<uint> v5 = Vector128.LoadUnsafe(ref chunk, 20);
                    Vector128<uint> v6 = Vector128.LoadUnsafe(ref chunk, 24);
                    Vector128<uint> v7 = Vector128.LoadUnsafe(ref chunk, 28);
                    uint zeros = FastLosslessFieldOperator.GetZeroMask(v0) | (FastLosslessFieldOperator.GetZeroMask(v1) << 4)
                        | (FastLosslessFieldOperator.GetZeroMask(v2) << 8) | (FastLosslessFieldOperator.GetZeroMask(v3) << 12)
                        | (FastLosslessFieldOperator.GetZeroMask(v4) << 16) | (FastLosslessFieldOperator.GetZeroMask(v5) << 20)
                        | (FastLosslessFieldOperator.GetZeroMask(v6) << 24) | (FastLosslessFieldOperator.GetZeroMask(v7) << 28);

                    if (!BeginFastChunk(zeros, count, ref run, ref code, out int skip, ref buffer, ref bufferBits, ref bufferedBytes, output))
                    {
                        continue;
                    }

                    AppendFastBlock(v0, 0, skip, count, narrow, ref table, ref fields, ref fieldBits, ref buffer, ref bufferBits, ref bufferedBytes, output);
                    AppendFastBlock(v1, 4, skip, count, narrow, ref table, ref fields, ref fieldBits, ref buffer, ref bufferBits, ref bufferedBytes, output);
                    AppendFastBlock(v2, 8, skip, count, narrow, ref table, ref fields, ref fieldBits, ref buffer, ref bufferBits, ref bufferedBytes, output);
                    AppendFastBlock(v3, 12, skip, count, narrow, ref table, ref fields, ref fieldBits, ref buffer, ref bufferBits, ref bufferedBytes, output);
                    AppendFastBlock(v4, 16, skip, count, narrow, ref table, ref fields, ref fieldBits, ref buffer, ref bufferBits, ref bufferedBytes, output);
                    AppendFastBlock(v5, 20, skip, count, narrow, ref table, ref fields, ref fieldBits, ref buffer, ref bufferBits, ref bufferedBytes, output);
                    AppendFastBlock(v6, 24, skip, count, narrow, ref table, ref fields, ref fieldBits, ref buffer, ref bufferBits, ref bufferedBytes, output);
                    AppendFastBlock(v7, 28, skip, count, narrow, ref table, ref fields, ref fieldBits, ref buffer, ref bufferBits, ref bufferedBytes, output);
                }
                else
                {
                    uint zeros = FastLosslessFieldOperator.GetZeroMask(ref chunk);
                    if (!BeginFastChunk(zeros, count, ref run, ref code, out int skip, ref buffer, ref bufferBits, ref bufferedBytes, output))
                    {
                        continue;
                    }

                    for (int i = skip; i < count; i++)
                    {
                        ulong field = FastLosslessFieldOperator.GetField(Unsafe.Add(ref chunk, (uint)i), ref table, out int literalBits);
                        AppendField(field, literalBits, ref buffer, ref bufferBits, ref bufferedBytes, output);
                    }
                }
            }
        }

        // The run that is open at the end of the channel ends with it.
        if (run != 0)
        {
            AppendFastRun(ref code, run, ref buffer, ref bufferBits, ref bufferedBytes, output);
        }

        // The other writers keep fewer than 32 pending bits. The buffer bytes are already stored, so a complete low word only moves on.
        BinaryPrimitives.WriteUInt64LittleEndian(output[bufferedBytes..], buffer);
        if (bufferBits >= 32)
        {
            bufferedBytes += sizeof(uint);
            buffer >>= 32;
            bufferBits -= 32;
        }

        this.bits = buffer;
        this.pendingBits = bufferBits;
        this.bufferedBytes = bufferedBytes;
    }

    /// <summary>
    /// Appends the literal fields of one vector block of a chunk. A narrow block joins the fields once more, so each written field
    /// holds four literals.
    /// </summary>
    /// <param name="lanes">The residuals of the block.</param>
    /// <param name="offset">The index of the first lane of the block in the chunk.</param>
    /// <param name="skip">The index of the first literal of the chunk.</param>
    /// <param name="count">The number of residuals of the chunk. The literals end there.</param>
    /// <param name="narrow">Whether each literal field has at most 16 bits.</param>
    /// <param name="table">The first entry of the literal table of the code.</param>
    /// <param name="fields">The first element of the field stage.</param>
    /// <param name="fieldBits">The first element of the bit-count stage.</param>
    /// <param name="buffer">The field buffer.</param>
    /// <param name="bufferBits">The number of pending bits.</param>
    /// <param name="bufferedBytes">The number of bytes in the output buffer.</param>
    /// <param name="output">The output buffer.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AppendFastBlock(
        Vector512<uint> lanes,
        int offset,
        int skip,
        int count,
        bool narrow,
        ref int table,
        ref ulong fields,
        ref ulong fieldBits,
        ref ulong buffer,
        ref int bufferBits,
        ref int bufferedBytes,
        Span<byte> output)
    {
        // A lane is a literal when its chunk index is from skip to count. The unsigned compare also rejects the lanes below skip.
        Vector512<uint> keep = Vector512.LessThan(
            Vector512<uint>.Indices + Vector512.Create((uint)(offset - skip)),
            Vector512.Create((uint)(count - skip)));

        FastLosslessFieldOperator.GetFields(lanes, keep, ref table, out Vector512<ulong> blockFields, out Vector512<ulong> blockBits);
        if (narrow)
        {
            FastLosslessFieldOperator.JoinPairs(ref blockFields, ref blockBits);
        }

        blockFields.StoreUnsafe(ref fields);
        blockBits.StoreUnsafe(ref fieldBits);
        AppendFastStage(ref fields, ref fieldBits, Vector512<ulong>.Count, narrow, ref buffer, ref bufferBits, ref bufferedBytes, output);
    }

    /// <summary>
    /// Appends the literal fields of one vector block of a chunk. A narrow block joins the fields once more, so each written field
    /// holds four literals.
    /// </summary>
    /// <param name="lanes">The residuals of the block.</param>
    /// <param name="offset">The index of the first lane of the block in the chunk.</param>
    /// <param name="skip">The index of the first literal of the chunk.</param>
    /// <param name="count">The number of residuals of the chunk. The literals end there.</param>
    /// <param name="narrow">Whether each literal field has at most 16 bits.</param>
    /// <param name="table">The first entry of the literal table of the code.</param>
    /// <param name="fields">The first element of the field stage.</param>
    /// <param name="fieldBits">The first element of the bit-count stage.</param>
    /// <param name="buffer">The field buffer.</param>
    /// <param name="bufferBits">The number of pending bits.</param>
    /// <param name="bufferedBytes">The number of bytes in the output buffer.</param>
    /// <param name="output">The output buffer.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AppendFastBlock(
        Vector256<uint> lanes,
        int offset,
        int skip,
        int count,
        bool narrow,
        ref int table,
        ref ulong fields,
        ref ulong fieldBits,
        ref ulong buffer,
        ref int bufferBits,
        ref int bufferedBytes,
        Span<byte> output)
    {
        // A lane is a literal when its chunk index is from skip to count. The unsigned compare also rejects the lanes below skip.
        Vector256<uint> keep = Vector256.LessThan(
            Vector256<uint>.Indices + Vector256.Create((uint)(offset - skip)),
            Vector256.Create((uint)(count - skip)));

        FastLosslessFieldOperator.GetFields(lanes, keep, ref table, out Vector256<ulong> blockFields, out Vector256<ulong> blockBits);
        if (narrow)
        {
            FastLosslessFieldOperator.JoinPairs(ref blockFields, ref blockBits);
        }

        blockFields.StoreUnsafe(ref fields);
        blockBits.StoreUnsafe(ref fieldBits);
        AppendFastStage(ref fields, ref fieldBits, Vector256<ulong>.Count, narrow, ref buffer, ref bufferBits, ref bufferedBytes, output);
    }

    /// <summary>
    /// Appends the literal fields of one vector block of a chunk. A narrow block joins the fields once more, so each written field
    /// holds four literals.
    /// </summary>
    /// <param name="lanes">The residuals of the block.</param>
    /// <param name="offset">The index of the first lane of the block in the chunk.</param>
    /// <param name="skip">The index of the first literal of the chunk.</param>
    /// <param name="count">The number of residuals of the chunk. The literals end there.</param>
    /// <param name="narrow">Whether each literal field has at most 16 bits.</param>
    /// <param name="table">The first entry of the literal table of the code.</param>
    /// <param name="fields">The first element of the field stage.</param>
    /// <param name="fieldBits">The first element of the bit-count stage.</param>
    /// <param name="buffer">The field buffer.</param>
    /// <param name="bufferBits">The number of pending bits.</param>
    /// <param name="bufferedBytes">The number of bytes in the output buffer.</param>
    /// <param name="output">The output buffer.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AppendFastBlock(
        Vector128<uint> lanes,
        int offset,
        int skip,
        int count,
        bool narrow,
        ref int table,
        ref ulong fields,
        ref ulong fieldBits,
        ref ulong buffer,
        ref int bufferBits,
        ref int bufferedBytes,
        Span<byte> output)
    {
        // A lane is a literal when its chunk index is from skip to count. The unsigned compare also rejects the lanes below skip.
        Vector128<uint> keep = Vector128.LessThan(
            Vector128<uint>.Indices + Vector128.Create((uint)(offset - skip)),
            Vector128.Create((uint)(count - skip)));

        FastLosslessFieldOperator.GetFields(lanes, keep, ref table, out Vector128<ulong> blockFields, out Vector128<ulong> blockBits);
        if (narrow)
        {
            FastLosslessFieldOperator.JoinPairs(ref blockFields, ref blockBits);
        }

        blockFields.StoreUnsafe(ref fields);
        blockBits.StoreUnsafe(ref fieldBits);
        AppendFastStage(ref fields, ref fieldBits, Vector128<ulong>.Count, narrow, ref buffer, ref bufferBits, ref bufferedBytes, output);
    }

    /// <summary>
    /// Appends the stored fields of one vector block. After a narrow join, only the even elements hold fields.
    /// </summary>
    /// <param name="fields">The first stored field.</param>
    /// <param name="fieldBits">The first stored bit count.</param>
    /// <param name="count">The number of stored elements.</param>
    /// <param name="narrow">Whether the fields were joined once more, so that only the even elements are fields.</param>
    /// <param name="buffer">The field buffer.</param>
    /// <param name="bufferBits">The number of pending bits.</param>
    /// <param name="bufferedBytes">The number of bytes in the output buffer.</param>
    /// <param name="output">The output buffer.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AppendFastStage(
        ref ulong fields,
        ref ulong fieldBits,
        int count,
        bool narrow,
        ref ulong buffer,
        ref int bufferBits,
        ref int bufferedBytes,
        Span<byte> output)
    {
        nuint step = narrow ? 2U : 1U;
        for (nuint field = 0; field < (uint)count; field += step)
        {
            AppendField(Unsafe.Add(ref fields, field), (int)Unsafe.Add(ref fieldBits, field), ref buffer, ref bufferBits, ref bufferedBytes, output);
        }
    }

    /// <summary>
    /// Applies the run rule to one chunk from its zero mask, and appends the run that the chunk ends.
    /// </summary>
    /// <param name="zeros">The zero mask of the chunk. Bit i is set when residual i is zero.</param>
    /// <param name="count">The number of residuals of the chunk.</param>
    /// <param name="run">The length of the open run.</param>
    /// <param name="code">The code of the channel.</param>
    /// <param name="skip">The index of the first literal of the chunk.</param>
    /// <param name="buffer">The field buffer.</param>
    /// <param name="bufferBits">The number of pending bits.</param>
    /// <param name="bufferedBytes">The number of bytes in the output buffer.</param>
    /// <param name="output">The output buffer.</param>
    /// <returns><see langword="true"/> when the chunk has literals; <see langword="false"/> when it only continues the run.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool BeginFastChunk(
        uint zeros,
        int count,
        ref int run,
        ref FastLosslessCode code,
        out int skip,
        ref ulong buffer,
        ref int bufferBits,
        ref int bufferedBytes,
        Span<byte> output)
    {
        int prefix = Math.Min(count, BitOperations.TrailingZeroCount(~zeros));
        if (ContinueFastRun(ref run, prefix, count, out int completed, out skip))
        {
            return false;
        }

        if (completed != 0)
        {
            AppendFastRun(ref code, completed, ref buffer, ref bufferBits, ref bufferedBytes, output);
        }

        return true;
    }

    /// <summary>
    /// Appends a run of zeros: one zero literal, then a copy of the rest with distance 1. The distance code has one symbol, so the
    /// distance has no bits.
    /// </summary>
    /// <param name="code">The code of the channel.</param>
    /// <param name="run">The length of the run, more than <see cref="FastCopyMinimumLength"/>.</param>
    /// <param name="buffer">The field buffer.</param>
    /// <param name="bufferBits">The number of pending bits.</param>
    /// <param name="bufferedBytes">The number of bytes in the output buffer.</param>
    /// <param name="output">The output buffer.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AppendFastRun(ref FastLosslessCode code, int run, ref ulong buffer, ref int bufferBits, ref int bufferedBytes, Span<byte> output)
    {
        // The copy has the length run - 1, and the stream header gives the shortest copy 7, so the length symbol holds run - 8.
        int length = run - FastCopyMinimumLength - 1;
        if (length < FastRunCacheSize)
        {
            AppendField(code.RunFields[length], code.RunBits[length], ref buffer, ref bufferBits, ref bufferedBytes, output);
            return;
        }

        ulong field = GetFastRunField(ref code, length, out int fieldBits);
        AppendField(field, fieldBits, ref buffer, ref bufferBits, ref bufferedBytes, output);
    }

    /// <summary>
    /// Gets the field of a run of zeros: the zero literal, the copy-length code, then the extra bits of the length.
    /// </summary>
    /// <param name="code">The code of the channel.</param>
    /// <param name="length">The value of the copy length: the run length minus 8.</param>
    /// <param name="fieldBits">The number of bits of the field: at most 8 + 15 + 16.</param>
    /// <returns>The field, with all bits above <paramref name="fieldBits"/> clear.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong GetFastRunField(ref FastLosslessCode code, int length, out int fieldBits)
    {
        JxlHybridUint.Split400.Encode((uint)length, out uint token, out int bitCount, out uint extraBits);
        int zero = code.Raw[0];
        int copy = code.Copy[(int)token];
        int zeroLength = zero >> 16;
        int copyLength = copy >> 16;
        fieldBits = zeroLength + copyLength + bitCount;
        return ((((ulong)extraBits << copyLength) | (uint)(copy & 0xFFFF)) << zeroLength) | (uint)(zero & 0xFFFF);
    }

    /// <summary>
    /// Builds the prefix code of one channel as libjxl builds it. The first level codes the literal symbols and one symbol that stands
    /// for all copy-length symbols, with the length limits of the sample depth. The second level codes the copy-length symbols below
    /// that symbol, so a copy-length code is the code of that symbol, then its own bits.
    /// </summary>
    /// <param name="rawCounts">The literal counts.</param>
    /// <param name="copyCounts">The copy-length counts.</param>
    /// <param name="minimum">The shortest code lengths of the first level, by symbol.</param>
    /// <param name="maximum">The longest code lengths of the first level, by symbol.</param>
    /// <param name="code">Receives the code.</param>
    private void BuildFastLosslessCode(
        ReadOnlySpan<ulong> rawCounts,
        ReadOnlySpan<ulong> copyCounts,
        ReadOnlySpan<byte> minimum,
        ReadOnlySpan<byte> maximum,
        ref FastLosslessCode code)
    {
        code = default;

        // The first level: the used literal symbols, then the copy symbol with the sum of the copy-length counts.
        int rawCount = rawCounts.LastIndexOfAnyExcept(0UL) + 1;
        InlineArray24<ulong> levelStorage = default;
        Span<ulong> level = levelStorage[..(rawCount + 1)];
        rawCounts[..rawCount].CopyTo(level);
        foreach (ulong count in copyCounts)
        {
            level[rawCount] += count;
        }

        InlineArray24<byte> levelLengthStorage = default;
        Span<byte> levelLengths = levelLengthStorage[..(rawCount + 1)];
        this.BuildBoundedCodeLengths(level, minimum, maximum, levelLengths);

        // The second level fills the subtree of the copy symbol, so a copy-length code has at most 15 bits in total.
        int copyCount = copyCounts.LastIndexOfAnyExcept(0UL) + 1;
        InlineArray36<byte> copyMinimumStorage = default;
        InlineArray36<byte> copyMaximumStorage = default;
        InlineArray36<byte> copyLengthStorage = default;
        Span<byte> copyMaximum = copyMaximumStorage[..copyCount];
        Span<byte> copyLengths = copyLengthStorage[..copyCount];
        copyMaximum.Fill((byte)(MaximumPrefixCodeLength - levelLengths[rawCount]));
        this.BuildBoundedCodeLengths(copyCounts[..copyCount], copyMinimumStorage[..copyCount], copyMaximum, copyLengths);

        // The codes are canonical over the symbol order of the stream: the literal symbols, then the copy-length symbols from 224.
        // The table builder takes twice the symbol count of work entries.
        InlineArray64<byte> lengthStorage = default;
        InlineArray64<uint> bitStorage = default;
        InlineArray128<int> workStorage = default;
        Span<byte> lengths = lengthStorage[..(FastRawSymbolCount + FastCopySymbolCount)];
        Span<uint> codeBits = bitStorage[..(FastRawSymbolCount + FastCopySymbolCount)];
        levelLengths[..rawCount].CopyTo(lengths);
        for (int i = 0; i < copyCount; i++)
        {
            lengths[FastRawSymbolCount + i] = copyLengths[i] == 0 ? (byte)0 : (byte)(levelLengths[rawCount] + copyLengths[i]);
        }

        BuildCodes(lengths, codeBits, workStorage);
        for (int i = 0; i < FastRawSymbolCount; i++)
        {
            code.Raw[i] = (int)(codeBits[i] | ((uint)lengths[i] << 16));
        }

        for (int i = 0; i < FastCopySymbolCount; i++)
        {
            code.Copy[i] = (int)(codeBits[FastRawSymbolCount + i] | ((uint)lengths[FastRawSymbolCount + i] << 16));
        }

        // The complete fields of the short runs.
        for (int length = 0; length < FastRunCacheSize; length++)
        {
            code.RunFields[length] = GetFastRunField(ref code, length, out int fieldBits);
            code.RunBits[length] = fieldBits;
        }
    }

    /// <summary>
    /// Builds the code lengths with the least total cost under a shortest and a longest length for each symbol, as libjxl builds them.
    /// The symbols without counts get no code.
    /// </summary>
    /// <remarks>
    /// The method finds the lengths by dynamic programming over the symbols and the used code space. The space is counted in units of
    /// the longest length, so a code of length n uses 2^(longest - n) units, and a complete code uses all units. Entry (s, u) is the
    /// least cost of the first s symbols that use u units. The last entry gives the least cost, and the path back gives the lengths.
    /// </remarks>
    /// <param name="counts">The symbol counts.</param>
    /// <param name="minimum">The shortest code length of each symbol. A limit below 1 is 1.</param>
    /// <param name="maximum">The longest code length of each symbol.</param>
    /// <param name="lengths">Receives the code length of each symbol.</param>
    private void BuildBoundedCodeLengths(ReadOnlySpan<ulong> counts, ReadOnlySpan<byte> minimum, ReadOnlySpan<byte> maximum, Span<byte> lengths)
    {
        InlineArray36<ulong> frequencyStorage = default;
        InlineArray36<byte> lowStorage = default;
        InlineArray36<byte> highStorage = default;
        InlineArray36<byte> resultStorage = default;
        int used = 0;
        int precision = 0;
        int shortest = 255;
        ulong total = 0;
        for (int i = 0; i < counts.Length; i++)
        {
            if (counts[i] == 0)
            {
                continue;
            }

            frequencyStorage[used] = counts[i];
            lowStorage[used] = Math.Max(minimum[i], (byte)1);
            highStorage[used] = maximum[i];
            precision = Math.Max(precision, highStorage[used]);
            shortest = Math.Min(shortest, lowStorage[used]);
            total += counts[i];
            used++;
        }

        // When all shortest lengths are above 1, the space is counted as if the shortest were 1.
        precision -= shortest - 1;
        ulong infinity = total * (ulong)precision;
        ReadOnlySpan<ulong> frequencies = frequencyStorage[..used];
        Span<byte> result = resultStorage[..used];
        if (infinity < uint.MaxValue / 2)
        {
            this.SolveBoundedCodeLengths(frequencies, lowStorage[..used], highStorage[..used], precision, (uint)infinity, result);
        }
        else
        {
            this.SolveBoundedCodeLengths(frequencies, lowStorage[..used], highStorage[..used], precision, infinity, result);
        }

        int next = 0;
        for (int i = 0; i < counts.Length; i++)
        {
            lengths[i] = counts[i] == 0 ? (byte)0 : result[next++];
        }
    }

    /// <summary>
    /// Solves the length problem of <see cref="BuildBoundedCodeLengths"/> for used symbols.
    /// </summary>
    /// <typeparam name="T">The cost type: <see cref="uint"/> when twice the largest cost fits it, else <see cref="ulong"/>.</typeparam>
    /// <param name="frequencies">The counts of the used symbols.</param>
    /// <param name="minimum">The shortest code length of each used symbol, at least 1.</param>
    /// <param name="maximum">The longest code length of each used symbol.</param>
    /// <param name="precision">The base-2 logarithm of the number of space units.</param>
    /// <param name="infinity">A cost above all reachable costs. Twice this value fits <typeparamref name="T"/>.</param>
    /// <param name="lengths">Receives the code length of each used symbol.</param>
    private void SolveBoundedCodeLengths<T>(
        ReadOnlySpan<ulong> frequencies,
        ReadOnlySpan<byte> minimum,
        ReadOnlySpan<byte> maximum,
        int precision,
        T infinity,
        Span<byte> lengths)
        where T : unmanaged, IBinaryInteger<T>, IUnsignedNumber<T>
    {
        int units = 1 << precision;
        int stride = units + 1;
        using IMemoryOwner<T> tableOwner = this.memoryAllocator.Allocate<T>(stride * (frequencies.Length + 1));
        Span<T> table = tableOwner.GetSpan();
        table.Fill(infinity);
        table[0] = T.Zero;

        // A symbol of length n moves each reachable entry of the previous row by 2^(precision - n) units. The rows are disjoint, so each
        // move is one vector pass.
        for (int symbol = 0; symbol < frequencies.Length; symbol++)
        {
            ReadOnlySpan<T> previous = table.Slice(symbol * stride, stride);
            Span<T> current = table.Slice((symbol + 1) * stride, stride);
            T frequency = T.CreateTruncating(frequencies[symbol]);
            for (int length = minimum[symbol]; length <= maximum[symbol]; length++)
            {
                int step = 1 << (precision - length);
                AddMinimum(previous[..(stride - step)], current[step..], frequency * T.CreateTruncating(length));
            }
        }

        // The path back from the complete code gives the length of each symbol.
        int unit = units;
        for (int symbol = frequencies.Length - 1; symbol >= 0; symbol--)
        {
            T frequency = T.CreateTruncating(frequencies[symbol]);
            T cost = table[((symbol + 1) * stride) + unit];
            for (int length = minimum[symbol]; length <= maximum[symbol]; length++)
            {
                int step = 1 << (precision - length);
                if (step <= unit && cost == table[(symbol * stride) + unit - step] + (frequency * T.CreateTruncating(length)))
                {
                    unit -= step;
                    lengths[symbol] = (byte)length;
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Sets each destination element to the smaller of itself and the source element plus a cost.
    /// </summary>
    /// <typeparam name="T">The unsigned cost type.</typeparam>
    /// <param name="source">The source row.</param>
    /// <param name="destination">The destination row, with the length of the source.</param>
    /// <param name="cost">The cost to add.</param>
    private static void AddMinimum<T>(ReadOnlySpan<T> source, Span<T> destination, T cost)
        where T : unmanaged, IBinaryInteger<T>, IUnsignedNumber<T>
    {
        ref T sourceStart = ref MemoryMarshal.GetReference(source);
        ref T destinationStart = ref MemoryMarshal.GetReference(destination);
        nuint i = 0;
        nuint length = (uint)source.Length;
        if (Vector512.IsHardwareAccelerated && length >= (uint)Vector512<T>.Count)
        {
            Vector512<T> add = Vector512.Create(cost);
            for (; i <= length - (uint)Vector512<T>.Count; i += (uint)Vector512<T>.Count)
            {
                Vector512<T> value = Vector512.LoadUnsafe(ref sourceStart, i) + add;
                Vector512.Min(value, Vector512.LoadUnsafe(ref destinationStart, i)).StoreUnsafe(ref destinationStart, i);
            }
        }

        if (Vector256.IsHardwareAccelerated && length - i >= (uint)Vector256<T>.Count)
        {
            Vector256<T> add = Vector256.Create(cost);
            for (; i <= length - (uint)Vector256<T>.Count; i += (uint)Vector256<T>.Count)
            {
                Vector256<T> value = Vector256.LoadUnsafe(ref sourceStart, i) + add;
                Vector256.Min(value, Vector256.LoadUnsafe(ref destinationStart, i)).StoreUnsafe(ref destinationStart, i);
            }
        }

        if (Vector128.IsHardwareAccelerated && length - i >= (uint)Vector128<T>.Count)
        {
            Vector128<T> add = Vector128.Create(cost);
            for (; i <= length - (uint)Vector128<T>.Count; i += (uint)Vector128<T>.Count)
            {
                Vector128<T> value = Vector128.LoadUnsafe(ref sourceStart, i) + add;
                Vector128.Min(value, Vector128.LoadUnsafe(ref destinationStart, i)).StoreUnsafe(ref destinationStart, i);
            }
        }

        for (; i < length; i++)
        {
            T value = Unsafe.Add(ref sourceStart, i) + cost;
            ref T target = ref Unsafe.Add(ref destinationStart, i);
            target = T.Min(value, target);
        }
    }

    /// <summary>
    /// Writes the global section of the fast lossless mode, as libjxl writes it: the global tree, the stream header with copies, the
    /// context map, the five codes, and the stream header of the global modular image with the color transform.
    /// </summary>
    /// <param name="codes">The four channel codes.</param>
    /// <param name="paletteColors">The number of palette colors with the color 0, or 0 when the frame has no palette.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteFastLosslessGlobal(ReadOnlySpan<FastLosslessCode> codes, int paletteColors, Span<byte> output)
    {
        this.WriteBits(1, 1, output); // Default DC dequantization factors.
        this.WriteBits(1, 1, output); // A global tree.

        // The tree stream: no copies, a simple context map with one cluster, and a prefix code with the configuration 0/0/0 and an
        // alphabet of 4 symbols, as a simple code of 4 symbols with 2 bits each.
        this.WriteBits(1, 0, output);
        this.WriteBits(1, 1, output);
        this.WriteBits(2, 0, output);
        this.WriteBits(1, 1, output);
        this.WriteBits(4, 0, output);
        this.WriteAlphabetSize(4, output);
        this.WriteBits(2, 1, output);
        this.WriteBits(2, 3, output);
        this.WriteBits(2, 0, output);
        this.WriteBits(2, 1, output);
        this.WriteBits(2, 2, output);
        this.WriteBits(2, 3, output);
        this.WriteBits(1, 0, output);
        foreach (byte value in FastTreeValues)
        {
            this.WriteBits(FastTreeFieldBits[value], FastTreeFields[value], output);
        }

        // The sample stream header: copies from symbol 224 with the shortest copy 7 and the length configuration 4/0/0.
        this.WriteBits(1, 1, output);
        this.WriteBits(2, 0, output);
        this.WriteBits(2, 2, output);
        this.WriteBits(2, 2, output);
        this.WriteBits(4, 4, output);
        this.WriteBits(3, 0, output);
        this.WriteBits(3, 0, output);

        // A simple context map with 3 bits for each entry. The four leaf contexts hold channels 3 to 0 and use clusters 4 to 1. The
        // distance context uses cluster 0.
        this.WriteBits(1, 1, output);
        this.WriteBits(2, 3, output);
        this.WriteBits(3, 4, output);
        this.WriteBits(3, 3, output);
        this.WriteBits(3, 2, output);
        this.WriteBits(3, 1, output);
        this.WriteBits(3, 0, output);

        // Prefix codes with the configuration 0/0/0 for all clusters. The distance alphabet has 2 symbols, and each channel alphabet has
        // the literal symbols and the copy-length symbols from 224.
        this.WriteBits(1, 1, output);
        for (int c = 0; c < 5; c++)
        {
            this.WriteBits(4, 0, output);
        }

        this.WriteAlphabetSize(2, output);
        for (int c = 0; c < 4; c++)
        {
            this.WriteAlphabetSize(224 + FastCopySymbolCount, output);
        }

        // The distance code is a simple code with symbol 1, the distance (1, 0) of a modular stream. It has no bits.
        this.WriteBits(2, 1, output);
        this.WriteBits(2, 0, output);
        this.WriteBits(1, 1, output);
        for (int c = 0; c < codes.Length; c++)
        {
            this.WriteFastLosslessCode(in codes[c], output);
        }

        // The stream header of the global modular image: the global tree, the default weighted predictor, then the transforms.
        this.WriteBits(1, 1, output);
        this.WriteBits(1, 1, output);
        if (paletteColors != 0)
        {
            this.WriteBits(2, 1, output); // One transform.
            this.WriteBits(2, 1, output); // The palette.
            this.WriteBits(5, 0, output); // From channel 0.

            // The number of palette channels: 1, 3 and 4 have their own selectors. Other counts store the count minus one in 13 bits.
            if (this.componentCount is 1 or 3 or 4)
            {
                this.WriteBits(2, this.componentCount == 1 ? 0U : this.componentCount == 3 ? 1U : 2U, output);
            }
            else
            {
                this.WriteBits(2, 3, output);
                this.WriteBits(13, (uint)(this.componentCount - 1), output);
            }

            // The number of colors: below 256 in 8 bits, else the count minus 256 in 10 bits.
            if (paletteColors < 256)
            {
                this.WriteBits(2, 0, output);
                this.WriteBits(8, (uint)paletteColors, output);
            }
            else
            {
                this.WriteBits(2, 1, output);
                this.WriteBits(10, (uint)(paletteColors - 256), output);
            }

            this.WriteBits(2, 0, output); // No delta colors.
            this.WriteBits(4, 0, output); // The zero predictor for delta colors.
        }
        else if (this.colorComponents == 3)
        {
            this.WriteBits(2, 1, output); // One transform.
            this.WriteBits(2, 0, output); // The reversible color transform.
            this.WriteBits(5, 0, output); // From channel 0.
            this.WriteBits(2, 0, output); // Type 6: YCoCg.
        }
        else
        {
            this.WriteBits(2, 0, output); // No transforms.
        }
    }

    /// <summary>
    /// Writes the code lengths of one channel code with the code-length code, as libjxl writes them: the 19 literal lengths, three
    /// repeat symbols for the 205 unused symbols before 224, and the copy-length lengths.
    /// </summary>
    /// <param name="code">The channel code.</param>
    /// <param name="output">The retained output buffer.</param>
    private void WriteFastLosslessCode(in FastLosslessCode code, Span<byte> output)
    {
        // The counts of the code-length symbols. libjxl counts the repeat symbol 17 as 67, a fixed estimate.
        InlineArray18<ulong> countStorage = default;
        Span<ulong> counts = countStorage;
        counts[17] = 3 + (2 * (FastCopySymbolCount - 1));
        for (int i = 0; i < FastRawSymbolCount; i++)
        {
            counts[code.Raw[i] >> 16]++;
        }

        for (int i = 0; i < FastCopySymbolCount; i++)
        {
            counts[code.Copy[i] >> 16]++;
        }

        InlineArray18<byte> minimumStorage = default;
        InlineArray18<byte> maximumStorage = default;
        InlineArray18<byte> lengthStorage = default;
        InlineArray18<uint> codeStorage = default;

        // The table builder takes twice the symbol count of work entries.
        InlineArray36<int> workStorage = default;
        Span<byte> maximum = maximumStorage;
        Span<byte> lengths = lengthStorage;
        Span<uint> codes = codeStorage;
        maximum.Fill(5);
        this.BuildBoundedCodeLengths(counts, minimumStorage, maximum, lengths);
        BuildCodes(lengths, codes, workStorage);

        // No skipped lengths. The trailing unused lengths in the storage order are not stored.
        ReadOnlySpan<byte> order = CodeLengthCodeOrder;
        int stored = CodeLengthCodeCount;
        while (lengths[order[stored - 1]] == 0)
        {
            stored--;
        }

        this.WriteBits(2, 0, output);
        for (int i = 0; i < stored; i++)
        {
            int length = lengths[order[i]];
            this.WriteBits(CodeLengthLengthBits[length], CodeLengthLengthCodes[length], output);
        }

        for (int i = 0; i < FastRawSymbolCount; i++)
        {
            int length = code.Raw[i] >> 16;
            this.WriteBits(lengths[length], codes[length], output);
        }

        // Symbol 17 repeats zero 3 + extra times, and a following 17 multiplies the previous count: 5, then 8 * 3 + 3 = 27, then
        // 8 * 25 + 5 = 205 zeros.
        this.WriteBits(lengths[17], codes[17], output);
        this.WriteBits(3, 2, output);
        this.WriteBits(lengths[17], codes[17], output);
        this.WriteBits(3, 0, output);
        this.WriteBits(lengths[17], codes[17], output);
        this.WriteBits(3, 2, output);

        // The decoder stops after the last length that completes the code.
        int copyCount = FastCopySymbolCount;
        while (code.Copy[copyCount - 1] >> 16 == 0)
        {
            copyCount--;
        }

        for (int i = 0; i < copyCount; i++)
        {
            int length = code.Copy[i] >> 16;
            this.WriteBits(lengths[length], codes[length], output);
        }
    }

    /// <summary>
    /// Holds the prefix code of one channel of the fast lossless mode.
    /// </summary>
    private struct FastLosslessCode
    {
        /// <summary>
        /// The entry of each literal symbol: the code, least-significant bit first, in the low 16 bits and the length in the high 16
        /// bits. The entries above the used symbols are 0.
        /// </summary>
        public InlineArray32<int> Raw;

        /// <summary>
        /// The entry of each copy-length symbol, in the layout of <see cref="Raw"/>.
        /// </summary>
        public InlineArray36<int> Copy;

        /// <summary>
        /// The complete field of each short run, by the length symbol value: the zero literal, the copy-length code and its extra bits.
        /// </summary>
        public InlineArray32<ulong> RunFields;

        /// <summary>
        /// The bit counts of <see cref="RunFields"/>.
        /// </summary>
        public InlineArray32<int> RunBits;
    }

    /// <summary>
    /// Orders palette colors by their luma, as libjxl orders them: 0.299 R + 0.587 G + 0.114 B + 0.01, times alpha with four channels.
    /// Equal keys order by the packed color, so the order is the same on all runs.
    /// </summary>
    private readonly struct FastPaletteComparer : IComparer<uint>
    {
        /// <summary>
        /// Whether the colors have four channels, so the alpha multiplies the luma.
        /// </summary>
        private readonly bool hasAlpha;

        /// <summary>
        /// Initializes a new instance of the <see cref="FastPaletteComparer"/> struct.
        /// </summary>
        /// <param name="hasAlpha">Whether the colors have four channels.</param>
        public FastPaletteComparer(bool hasAlpha) => this.hasAlpha = hasAlpha;

        /// <inheritdoc/>
        public int Compare(uint x, uint y)
        {
            int order = this.GetKey(x).CompareTo(this.GetKey(y));
            return order != 0 ? order : x.CompareTo(y);
        }

        /// <summary>
        /// Gets the order key of one packed color.
        /// </summary>
        /// <param name="color">The packed color: component c in byte c.</param>
        /// <returns>The key.</returns>
        private float GetKey(uint color)
        {
            float luma = (0.299F * (color & 0xFF)) + (0.587F * ((color >> 8) & 0xFF)) + (0.114F * ((color >> 16) & 0xFF)) + 0.01F;
            return this.hasAlpha ? luma * (color >> 24) : luma;
        }
    }
}
