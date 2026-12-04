// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Numerics.Tensors;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Formats.Jxl.Components.ColorConverters;
using SixLabors.ImageSharp.Formats.Jxl.Components.Decoder;
using SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;
using SixLabors.ImageSharp.Formats.Jxl.Components.Modular;
using SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Jxl;

/// <content>
/// Contains the frame writer for every frame that does not use the fast lossless mode: the modular frames, and the VarDCT frames with
/// their modular streams.
/// </content>
/// <remarks>
/// The writer follows the libjxl modular frame encoder. It converts the image into the channels of the global stream and applies the
/// global transforms. It copies the channel regions of each group into the DC and AC group streams and applies their local transforms.
/// A VarDCT frame also adds the quantized DC and the AC metadata of each DC group as streams. Then the writer selects or learns one tree
/// for all streams, tokenizes each stream with that tree, and writes the tree and one entropy code for all streams in LF-global. Each
/// stream then writes its header and its tokens in its own section.
/// </remarks>
internal sealed partial class JxlEncoderCore
{
    /// <summary>
    /// The largest bit depth of a modular channel during the transforms. libjxl uses 32 bits unless the caller requests level 5.
    /// </summary>
    private const int ModularMaxBitDepth = 32;

    /// <summary>
    /// The largest channel size of the VarDCT DC and AC metadata streams. libjxl codes all their channels, whatever their size.
    /// </summary>
    private const int MaximumStreamChannelSize = 0xFFFFFF;

    /// <summary>
    /// The pass count of an LF frame: the three passes of a progressive XYB image.
    /// </summary>
    private const int LfFramePassCount = 3;

    /// <summary>
    /// Converts one frame into the channels of the global modular stream and, for a VarDCT frame, into the XYB planes of the frame. Then
    /// writes the frame sections.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel type.</typeparam>
    /// <typeparam name="TColor">The prepared color packing operation.</typeparam>
    /// <typeparam name="TColorState">The type of the prepared state of <typeparamref name="TColor"/>.</typeparam>
    /// <typeparam name="TAlpha">The prepared alpha packing operation.</typeparam>
    /// <typeparam name="TAlphaState">The type of the prepared state of <typeparamref name="TAlpha"/>.</typeparam>
    /// <typeparam name="TBlack">The prepared black-component conversion.</typeparam>
    /// <typeparam name="TBlackState">The type of the prepared state of <typeparamref name="TBlack"/>.</typeparam>
    /// <typeparam name="TAlphaDecode">The prepared primary-alpha reconstruction.</typeparam>
    /// <typeparam name="TAlphaDecodeState">The type of the prepared state of <typeparamref name="TAlphaDecode"/>.</typeparam>
    /// <param name="image">The image-size frame that holds the pixels. The frame codes its area <see cref="frameBounds"/>.</param>
    /// <param name="stream">The destination stream. A VarDCT frame with patches writes its patch frame there first.</param>
    /// <param name="combined">Whether the frame writes all its data in one section.</param>
    /// <param name="clearTransparent">Whether the conversion clears hidden transparent colors.</param>
    /// <param name="pixelRow">The retained working pixel row.</param>
    /// <param name="floatRows">The retained component and conversion rows.</param>
    /// <param name="sectionSizes">The retained section lengths.</param>
    /// <param name="output">The retained output byte buffer.</param>
    /// <param name="colorState">The prepared state of the color packing operation selected before traversal.</param>
    /// <param name="alphaState">The prepared state of the alpha packing operation selected before traversal.</param>
    /// <param name="blackState">The prepared state of the black-component conversion selected before traversal.</param>
    /// <param name="alphaDecodeState">The prepared state of the primary-alpha reconstruction selected before traversal.</param>
    /// <param name="cancellationToken">The token checked between rows and streams.</param>
    /// <remarks>
    /// Only the conversion depends on the pixel type and the sample operations. <see cref="WriteModularStreams"/> and
    /// <see cref="WriteVarDctSections"/> hold the rest of the frame, so each closed generic method does not repeat it.
    /// </remarks>
    private void WriteFrame<TPixel, TColor, TColorState, TAlpha, TAlphaState, TBlack, TBlackState, TAlphaDecode, TAlphaDecodeState>(
        ImageFrame<TPixel> image,
        Stream stream,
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
        // The list owns the channels of the global stream, and the group streams append their channels to it. Each channel holds signed
        // 32-bit samples, because the transforms add bits and the tokenizer reads 32-bit rows.
        List<JxlModularChannel> channels = new(this.componentCount);

        // All entropy-coded streams of the frame, of its patch frame and of its LF frame use the entropy scratch of the encoder.
        EntropyScratch scratch = this.entropyScratch;
        JxlVarDctEncoder? varDct = this.varDct;

        // A VarDCT frame codes its colors as frequencies, so its global stream has only the extra channels.
        int firstComponent = varDct is null ? 0 : this.colorComponents;
        try
        {
            // The global stream has the colors of a modular frame, then the extra channels in header order, each with its declared size.
            // In a resampled frame, an extra channel without a dimension shift starts at the frame size, and the box average below
            // reduces it.
            Rectangle frameBounds = this.frameBounds;
            for (int c = firstComponent; c < this.componentCount; c++)
            {
                JxlModularChannelLayout layout = c < this.colorComponents
                    ? new(frameBounds.Size, 0, 0)
                    : this.GetExtraChannelLayout(
                        c - this.colorComponents,
                        frameBounds.Size,
                        this.extraChannels[c - this.colorComponents].DimensionShift == 0 ? 1 : this.resampling);

                channels.Add(JxlModularChannel.Allocate(this.memoryAllocator, layout, false, AllocationOptions.None));
            }

            // The conversion writes each frame row of the colors and the derived extra channels straight into their channels, or the
            // colors of a VarDCT frame into its XYB planes. The supplied extra channels do not use it. The source row is in image
            // coordinates, inside the area of the frame on the image canvas. Only the supplied alpha needs the carrier row.
            int width = frameBounds.Width;
            Span<Vector4> vectors = pixelRow[..width];
            Span<int> carriers = this.suppliedAlphaIndex >= 0 ? this.sampleRegion.DangerousGetRowSpan(0)[..width] : [];

            // The channels are structs, so the loop keeps the regions of the converted channels and a flag for each of them.
            bool hasColors = varDct is null;
            bool threeColors = hasColors && this.colorComponents == 3;
            bool hasBlack = this.derivedBlackIndex >= 0;
            bool hasAlpha = this.derivedAlphaIndex >= 0;
            Buffer2DRegion<int> firstRegion = hasColors ? channels[0].Region : default;
            Buffer2DRegion<int> secondRegion = threeColors ? channels[1].Region : default;
            Buffer2DRegion<int> thirdRegion = threeColors ? channels[2].Region : default;
            Buffer2DRegion<int> blackRegion = hasBlack ? channels[this.colorComponents + this.derivedBlackIndex - firstComponent].Region : default;
            Buffer2DRegion<int> alphaRegion = hasAlpha ? channels[this.colorComponents + this.derivedAlphaIndex - firstComponent].Region : default;
            for (int y = 0; y < frameBounds.Height; y++)
            {
                this.ConvertRow<TPixel, TColor, TColorState, TAlpha, TAlphaState, TBlack, TBlackState, TAlphaDecode, TAlphaDecodeState>(
                    image,
                    frameBounds.X,
                    frameBounds.Y + y,
                    clearTransparent,
                    vectors,
                    floatRows,
                    hasColors ? firstRegion.DangerousGetRowSpan(y)[..width] : [],
                    threeColors ? secondRegion.DangerousGetRowSpan(y)[..width] : [],
                    threeColors ? thirdRegion.DangerousGetRowSpan(y)[..width] : [],
                    hasBlack ? blackRegion.DangerousGetRowSpan(y)[..width] : [],
                    hasAlpha ? alphaRegion.DangerousGetRowSpan(y)[..width] : [],
                    carriers,
                    in colorState,
                    in alphaState,
                    in blackState,
                    in alphaDecodeState,
                    cancellationToken);
            }

            int suppliedCount = this.encoder.ExtraChannels.Count;

            // The supplied extra channels already have their declared size. They go straight into their channels. The encoder writes
            // full frames when the caller supplies extra channels, so the channel starts at the image origin.
            for (int c = 0; c < suppliedCount; c++)
            {
                JxlModularChannel channel = channels[this.colorComponents + c - firstComponent];
                this.EncodeSuppliedSamples(c, new Rectangle(Point.Empty, channel.Size), channel.Region, cancellationToken);
            }

            // Only a VarDCT frame is resampled, so the list holds only the extra channels here.
            if (this.resampling != 1)
            {
                for (int c = 0; c < this.extraChannels.Length; c++)
                {
                    if (this.extraChannels[c].DimensionShift == 0)
                    {
                        JxlModularChannel reduced = this.DownsampleExtraChannel(c, channels[c], cancellationToken);
                        channels[c].Dispose();
                        channels[c] = reduced;
                    }
                }
            }

            if (varDct is null)
            {
                // libjxl searches lossless modular frames for patches at effort 5 and higher with at most 16 bits per sample, outside its
                // streaming mode. cjxl turns patches off with its progressive option. The patch frame goes to the destination first.
                // LF-global of this frame then starts with the dictionary.
                // libjxl also searches float samples of 16 bits or fewer. This encoder does not search them. The subtracted samples round
                // to the sample format. Thus the sum with the patch is not always the source sample, and the frame is not lossless.
                bool findPatches = !this.streaming && !this.encoder.Progressive && this.bitDepth.ExponentBits == 0
                    && JxlPatchDictionaryEncoder.IsEnabled(true, this.effort, this.bitDepth.BitsPerSample);

                using JxlPatchDictionaryEncoder? patches = findPatches ? this.FindModularPatches(channels, cancellationToken) : null;

                this.hasPatches = patches is not null;
                if (patches is not null)
                {
                    this.WritePatchFrame(patches, stream, scratch, output, cancellationToken);
                    this.WritePatchDictionary(patches, scratch, output);
                }

                // A progressive frame has two passes: pass 0 holds the channels with a shift of 1 or 2, pass 1 the channels with shift 0.
                this.WriteModularStreams(
                    channels,
                    this.layout,
                    this.encoder.Progressive ? 2 : 1,
                    [],
                    false,
                    null,
                    combined,
                    this.GroupOrder,
                    sectionSizes,
                    scratch,
                    output,
                    cancellationToken);
            }
            else
            {
                this.WriteVarDctSections(varDct, stream, channels, combined, sectionSizes, scratch, output, cancellationToken);
            }
        }
        finally
        {
            // A borrowed group region has no owner, so its disposal does nothing.
            foreach (JxlModularChannel channel in channels)
            {
                channel.Dispose();
            }
        }
    }

    /// <summary>
    /// Encodes the converted VarDCT frame and writes all its sections: LF-global, the DC groups, AC-global, then the AC groups pass after
    /// pass (ISO/IEC 18181-1, LfGlobal, LfGroup, HfGlobal and PassGroup).
    /// </summary>
    /// <param name="varDct">The VarDCT frame. The caller wrote every visible row of its XYB planes.</param>
    /// <param name="stream">The destination stream. The patch frame or the LF frame goes there before the sections of this frame.</param>
    /// <param name="channels">
    /// The extra channels of the global stream, in header order. This method changes them with the global transforms and appends the
    /// channels of the other streams. The caller disposes every channel in the list.
    /// </param>
    /// <param name="combined">Whether the frame writes all its data in one section.</param>
    /// <param name="sectionSizes">The retained section lengths.</param>
    /// <param name="scratch">The entropy scratch of the frame.</param>
    /// <param name="output">The retained output byte buffer.</param>
    /// <param name="cancellationToken">The token checked between streams and groups.</param>
    private void WriteVarDctSections(
        JxlVarDctEncoder varDct,
        Stream stream,
        List<JxlModularChannel> channels,
        bool combined,
        Span<uint> sectionSizes,
        EntropyScratch scratch,
        Span<byte> output,
        CancellationToken cancellationToken)
    {
        // A progressive VarDCT frame has three passes: the 2x2 frequency region, the 3x3 region, then the rest.
        int passCount = this.encoder.Progressive ? 3 : 1;
        varDct.Encode(cancellationToken);
        JxlPatchDictionaryEncoder? patches = varDct.Patches;
        this.hasPatches = patches is not null;
        if (patches is not null)
        {
            this.WritePatchFrame(patches, stream, scratch, output, cancellationToken);
        }

        // The decoder reads the DC of a progressive frame from the LF frame before it.
        if (varDct.LfFrame is JxlLfFrameEncoder lfFrame)
        {
            this.WriteLfFrame(lfFrame, stream, scratch, output, cancellationToken);
        }

        try
        {
            this.PrepareAc(varDct, passCount, cancellationToken);
            using ModularStreamSet set = this.PrepareModularStreams(channels, this.layout, passCount, varDct, false, false, null, cancellationToken);

            // Each section writes one or more streams. The index spans of the set are resolved once for all of them.
            set.GetIndices(
                out Span<int> streamStarts,
                out Span<int> transformStarts,
                out Span<int> tokenRows,
                out Span<int> tokenStarts,
                out Span<int> tokenLengths,
                out Span<int> imageWidths,
                out _);

            // LF-global: the patch dictionary, the default LF channel dequantization, the quantizer, the block context map, the color
            // correlation, then the global modular section.
            if (patches is not null)
            {
                this.WritePatchDictionary(patches, scratch, output);
            }

            this.WriteBits(1, 1, output);
            this.WriteU32((uint)varDct.GlobalScale, (11, 1), (11, 2049), (12, 4097), (16, 8193), output);
            this.WriteU32((uint)varDct.DcQuantizer, (0, 16), (5, 1), (8, 1), (16, 1), output);
            this.WriteBlockContextMap(varDct, scratch, output);

            // The encoder always uses the default color correlation: the color factor 84, the base correlations 0 and 1, and no DC
            // correlation. One set bit codes these values. JxlChromaFromLumaSearch holds them for the reconstruction.
            this.WriteBits(1, 1, output);
            this.WriteModularGlobal(
                set, streamStarts, transformStarts, tokenRows, tokenStarts, tokenLengths, imageWidths, scratch, output);
            if (!combined)
            {
                this.FlushBits(output);
                sectionSizes[0] = GetSectionSize(this.payload.Position);
            }

            // Each DC group: the extra DC precision and the VarDCT DC stream of a frame without an LF frame, the modular DC stream, then the
            // AC metadata with its transform count minus one in ceil(log2(block count)) bits.
            int dcColumns = ((this.layout.GroupColumns - 1) / 8) + 1;
            ReadOnlySpan<JxlModularChannel> allChannels = CollectionsMarshal.AsSpan(channels);
            for (int group = 0; group < this.layout.DcGroupCount; group++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long start = this.payload.Position;
                if (varDct.LfFrame is null)
                {
                    this.WriteBits(2, (uint)varDct.DcPrecision, output);
                    this.WriteModularStream(set, 1 + group, streamStarts, transformStarts, tokenRows, tokenStarts, tokenLengths, scratch, output);
                }

                this.WriteModularStream(
                    set, set.FirstModularDcStream + group, streamStarts, transformStarts, tokenRows, tokenStarts, tokenLengths, scratch, output);

                // The third channel of the AC metadata stream has one column for each transform.
                int metadataStream = set.FirstAcMetadataStream + group;
                int transformCount = allChannels[streamStarts[metadataStream] + 2].Width;
                Rectangle blocks = GetDcGroupBlocks(group, dcColumns, this.layout.GroupDimension, varDct.Blocks);
                int area = blocks.Width * blocks.Height;
                this.WriteBits(32 - BitOperations.LeadingZeroCount((uint)area - 1), (uint)transformCount - 1, output);
                this.WriteModularStream(set, metadataStream, streamStarts, transformStarts, tokenRows, tokenStarts, tokenLengths, scratch, output);

                if (!combined)
                {
                    this.FlushBits(output);
                    sectionSizes[1 + group] = GetSectionSize(this.payload.Position - start);
                }
            }

            // AC-global: the default quantization matrices, the histogram set count minus one in ceil(log2(group count)) bits, then the
            // orders and the AC entropy code of each pass.
            long acGlobalStart = this.payload.Position;
            this.WriteBits(1, 1, output);
            this.WriteBits(32 - BitOperations.LeadingZeroCount((uint)this.layout.GroupCount - 1), (uint)(this.AcHistogramSetCount - 1), output);
            this.WriteAcGlobal(varDct, scratch, output);
            if (!combined)
            {
                this.FlushBits(output);
                sectionSizes[1 + this.layout.DcGroupCount] = GetSectionSize(this.payload.Position - acGlobalStart);
            }

            // Each AC group of each pass, in the group order: the AC tokens, then the modular AC stream of the group. The index spans of
            // the pass and the spans of its entropy code are resolved once for all groups of the pass.
            ReadOnlySpan<int> groupOrder = this.GroupOrder;
            for (int pass = 0; pass < passCount; pass++)
            {
                AcPass acPass = this.acPasses[pass]!;
                EntropyStreams acStreams = acPass.Streams;
                EntropyCode acCode = acStreams.Code;
                Span<int> acIndex = acPass.Index.GetSpan();
                ReadOnlySpan<int> acGroupStreams = AcPass.GetIndexPart(acIndex, AcPass.GroupStreamsPart, acPass.GroupCount);
                ReadOnlySpan<int> acStreamRows = AcPass.GetIndexPart(acIndex, AcPass.StreamRowsPart, acPass.GroupCount);
                ReadOnlySpan<int> acStreamStarts = AcPass.GetIndexPart(acIndex, AcPass.StreamStartsPart, acPass.GroupCount);
                ReadOnlySpan<int> acStreamLengths = AcPass.GetIndexPart(acIndex, AcPass.StreamLengthsPart, acPass.GroupCount);
                Buffer2D<uint> acValues = acPass.Values!;
                Buffer2D<uint> acContexts = acPass.Contexts!;
                ReadOnlySpan<byte> acContextMap = acCode.ContextMap;
                ReadOnlySpan<JxlHybridUint> acConfigurations = acCode.Configurations;
                ReadOnlySpan<ushort> acTables = acCode.Tables;
                ReadOnlySpan<byte> acLengths = acCode.Lengths;
                ReadOnlySpan<uint> acCodes = acCode.Codes;
                Span<uint> acAnsWords = acStreams.AnsWords;
                for (int position = 0; position < this.layout.GroupCount; position++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    long start = this.payload.Position;
                    int group = groupOrder.IsEmpty ? position : groupOrder[position];
                    this.WriteAcGroup(
                        group,
                        acStreams,
                        acGroupStreams,
                        acStreamRows,
                        acStreamStarts,
                        acStreamLengths,
                        acValues,
                        acContexts,
                        acContextMap,
                        acConfigurations,
                        acTables,
                        acLengths,
                        acCodes,
                        acAnsWords,
                        output);

                    this.WriteModularStream(
                        set,
                        set.FirstAcStream + (pass * this.layout.GroupCount) + group,
                        streamStarts,
                        transformStarts,
                        tokenRows,
                        tokenStarts,
                        tokenLengths,
                        scratch,
                        output);

                    if (!combined)
                    {
                        this.FlushBits(output);
                        sectionSizes[2 + this.layout.DcGroupCount + (pass * this.layout.GroupCount) + position] = GetSectionSize(this.payload.Position - start);
                    }
                }
            }

            if (combined)
            {
                this.FlushBits(output);
                sectionSizes[0] = GetSectionSize(this.payload.Position);
            }
        }
        finally
        {
            this.DisposeAc();
        }
    }

    /// <summary>
    /// Finds the patches of a lossless modular frame and removes them from its color channels.
    /// </summary>
    /// <param name="channels">The channels of the global stream. The first <see cref="colorComponents"/> channels hold the colors.</param>
    /// <param name="cancellationToken">The token checked between rows.</param>
    /// <returns>The dictionary with its lossless patch frame, or <see langword="null"/> when the frame has no patches.</returns>
    /// <remarks>
    /// libjxl searches the float samples of the frame: integer codes times the reciprocal of the largest code, or the values of float
    /// samples. A gray image has three equal planes there, so the search reads the gray plane three times. The decoder adds the
    /// reference samples, so the color channels lose them. libjxl converts the difference back without a clamp, so a residual can be
    /// negative. The reference planes are copies of frame samples, so all samples outside the patches convert back unchanged.
    /// </remarks>
    private JxlPatchDictionaryEncoder? FindModularPatches(List<JxlModularChannel> channels, CancellationToken cancellationToken)
    {
        MemoryAllocator allocator = this.memoryAllocator;
        JxlBitDepth depth = this.bitDepth;
        int colorCount = this.colorComponents;
        Size size = this.frameBounds.Size;

        // planeCount counts each plane after this method fills it. The finally block disposes every counted plane, also when a later
        // allocation fails.
        InlineArray3<Buffer2D<float>> planeArray = default;
        Span<Buffer2D<float>> planes = planeArray;
        int planeCount = 0;
        JxlPatchDictionaryEncoder? patches = null;
        try
        {
            for (; planeCount < colorCount; planeCount++)
            {
                Buffer2D<float> plane = allocator.Allocate2D<float>(size.Width, size.Height);
                planes[planeCount] = plane;
                for (int y = 0; y < size.Height; y++)
                {
                    JxlSampleConverter.Convert(channels[planeCount].GetRow<int>(y), plane.DangerousGetRowSpan(y), depth, depth);
                }
            }

            planes = planes[..colorCount];
            ReadOnlySpan<Buffer2D<float>> colors = colorCount == 1 ? [planes[0], planes[0], planes[0]] : planes;

            // A lossless frame has the distance 0, so the dot search does not run.
            patches = JxlPatchDictionaryEncoder.Find(colors, size, false, false, this.extraChannels.Length, allocator, cancellationToken);
            if (patches is null)
            {
                return null;
            }

            patches.QuantizeLossless(colorCount, depth, allocator);
            patches.Apply(planes, true);
            for (int c = 0; c < colorCount; c++)
            {
                for (int y = 0; y < size.Height; y++)
                {
                    JxlSampleConverter.EncodeUnclamped(planes[c].DangerousGetRowSpan(y), channels[c].GetRow<int>(y), depth);
                }
            }

            JxlPatchDictionaryEncoder result = patches;
            patches = null;
            return result;
        }
        finally
        {
            // patches is not null here only when a step after the search fails. In that case, the caller does not get the dictionary,
            // so this block disposes it.
            patches?.Dispose();
            foreach (Buffer2D<float> plane in planeArray[..planeCount])
            {
                plane.Dispose();
            }
        }
    }

    /// <summary>
    /// Writes the patch dictionary at the start of LF-global (ISO/IEC 18181-1, LfGlobal and Patches).
    /// </summary>
    /// <param name="patches">The patch dictionary.</param>
    /// <param name="scratch">The entropy scratch of the frame.</param>
    /// <param name="output">The retained output byte buffer.</param>
    /// <remarks>libjxl writes the dictionary with its default histogram parameters.</remarks>
    private void WritePatchDictionary(JxlPatchDictionaryEncoder patches, EntropyScratch scratch, Span<byte> output)
    {
        // The tokens are the one stream of their token buffers. A dictionary has at least its source count token.
        int tokenCount = patches.TokenCount;
        using Buffer2D<uint> valueBuffer = this.memoryAllocator.Allocate2D<uint>(tokenCount, 1, true);
        using Buffer2D<uint> contextBuffer = this.memoryAllocator.Allocate2D<uint>(tokenCount, 1, true);
        patches.GetTokens(valueBuffer.DangerousGetRowSpan(0), contextBuffer.DangerousGetRowSpan(0));
        this.WriteSampleStream(
            JxlEntropyOptions.ForDefaultHistograms(), valueBuffer, contextBuffer, tokenCount, JxlPatchDictionaryEncoder.ContextCount, 0, output, scratch);
    }

    /// <summary>
    /// Writes the patch reference frame of a frame to the destination stream: the frame header, then the sections.
    /// </summary>
    /// <param name="patches">The patch dictionary with its quantized patch frame.</param>
    /// <param name="stream">The destination stream.</param>
    /// <param name="scratch">The entropy scratch of the image frame.</param>
    /// <param name="output">The retained output byte buffer.</param>
    /// <param name="cancellationToken">The token checked between streams and output transfers.</param>
    /// <remarks>
    /// libjxl encodes the patch frame as a modular frame with the gradient predictor and without the progressive options of the image:
    /// a lossy XYB frame for a VarDCT image, or a lossless frame for a lossless image. Each extra channel gets a zero placeholder with
    /// the reduced size of the channel. The sections use the payload stream, which is empty again when this method returns, so the
    /// sections of the image frame start at its start.
    /// </remarks>
    private void WritePatchFrame(
        JxlPatchDictionaryEncoder patches,
        Stream stream,
        EntropyScratch scratch,
        Span<byte> output,
        CancellationToken cancellationToken)
    {
        Size size = patches.ReferenceSize;
        FrameLayout layout = new(size, FrameLayout.GetModularGroupSizeShift(size));
        int sectionCount = layout.GetSectionCount(1);
        using IMemoryOwner<uint> sectionOwner = this.memoryAllocator.Allocate<uint>(sectionCount, AllocationOptions.Clean);
        Span<uint> sectionSizes = sectionOwner.Memory.Span[..sectionCount];
        List<JxlModularChannel> channels = new(patches.QuantizedChannels.Length + this.extraChannels.Length);
        try
        {
            // The color channels borrow the quantized samples. The dictionary owns them, so the disposal of a borrowed channel does nothing.
            foreach (JxlModularChannel channel in patches.QuantizedChannels)
            {
                channels.Add(channel.Borrow(new Rectangle(Point.Empty, channel.Size)));
            }

            for (int i = 0; i < this.extraChannels.Length; i++)
            {
                channels.Add(JxlModularChannel.Allocate(this.memoryAllocator, this.GetExtraChannelLayout(i, size, 1)));
            }

            this.WriteModularStreams(
                channels, layout, 1, patches.LfFactors, true, null, layout.GroupCount == 1, [], sectionSizes, scratch, output, cancellationToken);
        }
        finally
        {
            foreach (JxlModularChannel channel in channels)
            {
                channel.Dispose();
            }
        }

        // The frame header holds the section lengths, so it goes to the destination after the sections are complete.
        long length = this.payload.Position;
        this.outputStream = stream;
        this.WritePatchFrameHeader(size, layout.GroupSizeShift, sectionSizes, output);
        this.payload.WriteTo(stream, length, cancellationToken);
        this.payload.Position = 0;
        this.outputStream = this.payload;
    }

    /// <summary>
    /// Writes the LF frame of a progressive VarDCT frame to the destination stream: the frame header, then the sections.
    /// </summary>
    /// <param name="lfFrame">The LF frame with its squeezed and quantized channels.</param>
    /// <param name="stream">The destination stream.</param>
    /// <param name="scratch">The entropy scratch of the image frame.</param>
    /// <param name="output">The retained output byte buffer.</param>
    /// <param name="cancellationToken">The token checked between streams and output transfers.</param>
    /// <remarks>
    /// libjxl encodes the LF frame as a responsive lossy XYB modular frame with the progressive passes and the center-first group order
    /// of the image. The sections use the payload stream, which is empty again when this method returns, so the sections of the image
    /// frame start at its start.
    /// </remarks>
    private void WriteLfFrame(JxlLfFrameEncoder lfFrame, Stream stream, EntropyScratch scratch, Span<byte> output, CancellationToken cancellationToken)
    {
        FrameLayout layout = new(lfFrame.Size, lfFrame.GroupSizeShift);
        int sectionCount = layout.GetSectionCount(LfFramePassCount);
        using IMemoryOwner<uint> sectionOwner = this.memoryAllocator.Allocate<uint>(sectionCount, AllocationOptions.Clean);
        using IMemoryOwner<int> orderOwner = this.memoryAllocator.Allocate<int>(layout.GroupCount);
        Span<uint> sectionSizes = sectionOwner.Memory.Span[..sectionCount];
        Span<int> groupOrder = orderOwner.Memory.Span[..layout.GroupCount];
        GetCenterFirstOrder(layout, groupOrder, this.memoryAllocator);
        List<JxlModularChannel> channels = new(lfFrame.Channels.Length);
        try
        {
            // The channels borrow the quantized samples. The LF frame owns them, so the disposal of a borrowed channel does nothing.
            foreach (JxlModularChannel channel in lfFrame.Channels)
            {
                channels.Add(channel.Borrow(new Rectangle(Point.Empty, channel.Size)));
            }

            this.WriteModularStreams(
                channels, layout, LfFramePassCount, lfFrame.LfFactors, false, lfFrame, false, groupOrder, sectionSizes, scratch, output, cancellationToken);
        }
        finally
        {
            foreach (JxlModularChannel channel in channels)
            {
                channel.Dispose();
            }
        }

        // The frame header holds the section lengths, so it goes to the destination after the sections are complete.
        long length = this.payload.Position;
        this.outputStream = stream;
        this.WriteLfFrameHeader(layout, sectionSizes, groupOrder, output);
        this.payload.WriteTo(stream, length, cancellationToken);
        this.payload.Position = 0;
        this.outputStream = this.payload;
    }

    /// <summary>
    /// Writes all sections of a modular frame: LF-global with the tree, the shared entropy code and the global stream, then the DC and
    /// AC group streams.
    /// </summary>
    /// <param name="channels">
    /// The channels of the global stream, in stream order. This method changes them with the global transforms and appends the channels
    /// of the group streams. The caller disposes every channel in the list.
    /// </param>
    /// <param name="layout">The group layout of the frame.</param>
    /// <param name="passCount">The number of passes of the frame.</param>
    /// <param name="lfFactors">
    /// The three F16 LF dequantization factors of a lossy XYB frame, in X, Y, B order, or empty for the default factors of a lossless
    /// frame. Only the patch reference frame and the LF frame of a VarDCT image are lossy XYB modular frames.
    /// </param>
    /// <param name="patchFrame">Whether the frame is a patch reference frame.</param>
    /// <param name="lfFrame">The LF frame when the frame is the LF frame of a progressive VarDCT frame; otherwise <see langword="null"/>.</param>
    /// <param name="combined">Whether the frame writes all its data in one section.</param>
    /// <param name="groupOrder">The group of each group section of a pass, in the order of the frame data, or empty for the natural order.</param>
    /// <param name="sectionSizes">The retained section lengths, in the order of the frame data.</param>
    /// <param name="scratch">The entropy scratch of the frame.</param>
    /// <param name="output">The retained output byte buffer.</param>
    /// <param name="cancellationToken">The token checked between streams.</param>
    private void WriteModularStreams(
        List<JxlModularChannel> channels,
        in FrameLayout layout,
        int passCount,
        ReadOnlySpan<ushort> lfFactors,
        bool patchFrame,
        JxlLfFrameEncoder? lfFrame,
        bool combined,
        ReadOnlySpan<int> groupOrder,
        Span<uint> sectionSizes,
        EntropyScratch scratch,
        Span<byte> output,
        CancellationToken cancellationToken)
    {
        bool xyb = !lfFactors.IsEmpty;
        using ModularStreamSet set = this.PrepareModularStreams(channels, layout, passCount, null, patchFrame, xyb, lfFrame, cancellationToken);

        // Each section writes at most one stream. The index spans of the set are resolved once for all of them.
        set.GetIndices(
            out Span<int> streamStarts,
            out Span<int> transformStarts,
            out Span<int> tokenRows,
            out Span<int> tokenStarts,
            out Span<int> tokenLengths,
            out Span<int> imageWidths,
            out _);

        // LF-global of a modular frame: the LF channel dequantization, then the global modular section (ISO/IEC 18181-1, LfGlobal,
        // LfChannelDequantization and GlobalModular). A lossy XYB frame writes its factors. They scale the quantized samples.
        this.WriteBits(1, xyb ? 0U : 1U, output);
        foreach (ushort factor in lfFactors)
        {
            this.WriteBits(16, factor, output);
        }

        this.WriteModularGlobal(
            set, streamStarts, transformStarts, tokenRows, tokenStarts, tokenLengths, imageWidths, scratch, output);

        // The sections in the order of the frame data: LF-global, the DC groups, the empty AC-global section, then the AC groups pass after
        // pass, in the group order. A combined frame writes the same data as one section.
        int logicalSectionCount = 2 + layout.DcGroupCount + (passCount * layout.GroupCount);
        for (int section = 0; section < logicalSectionCount; section++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // LF-global starts at the frame payload start. The other sections start after the flush of the section before them.
            long sectionStart = section == 0 ? 0 : this.payload.Position;
            if (section > 0 && section <= layout.DcGroupCount)
            {
                this.WriteModularStream(
                    set, set.FirstModularDcStream + section - 1, streamStarts, transformStarts, tokenRows, tokenStarts, tokenLengths, scratch, output);
            }
            else if (section > layout.DcGroupCount + 1)
            {
                int position = section - layout.DcGroupCount - 2;
                int pass = position / layout.GroupCount;
                int group = groupOrder.IsEmpty ? position % layout.GroupCount : groupOrder[position % layout.GroupCount];
                this.WriteModularStream(
                    set,
                    set.FirstAcStream + (pass * layout.GroupCount) + group,
                    streamStarts,
                    transformStarts,
                    tokenRows,
                    tokenStarts,
                    tokenLengths,
                    scratch,
                    output);
            }

            if (!combined)
            {
                this.FlushBits(output);
                sectionSizes[section] = GetSectionSize(this.payload.Position - sectionStart);
            }
        }

        if (combined)
        {
            this.FlushBits(output);
            sectionSizes[0] = GetSectionSize(this.payload.Position);
        }
    }

    /// <summary>
    /// Applies the global transforms, builds the channels and the options of every modular stream, selects or learns the tree, and
    /// tokenizes every stream, as the libjxl modular frame encoder does for a modular frame or for the modular part of a VarDCT frame.
    /// </summary>
    /// <param name="channels">
    /// The channels of the global stream, in stream order: the colors and the extra channels of a modular frame, or the extra channels of a
    /// VarDCT frame. This method changes them with the global transforms and appends the channels of the other streams. The caller
    /// disposes every channel in the list.
    /// </param>
    /// <param name="layout">The group layout of the frame.</param>
    /// <param name="passCount">The number of passes of the frame. Each pass has one modular AC stream for each group.</param>
    /// <param name="varDct">
    /// The quantized VarDCT frame, or <see langword="null"/> for a modular frame. A VarDCT frame adds the VarDCT DC stream and the AC
    /// metadata stream of each DC group.
    /// </param>
    /// <param name="patchFrame">
    /// Whether the frame is a patch reference frame. libjxl encodes it without squeeze and with the gradient predictor.
    /// </param>
    /// <param name="xyb">
    /// Whether the frame is a lossy XYB modular frame: the patch reference frame or the LF frame of a VarDCT image. Its color channels hold
    /// quantized Y, X and B minus Y samples. It has no palette, no RCT and no local trees.
    /// </param>
    /// <param name="lfFrame">
    /// The LF frame when the frame is the LF frame of a progressive VarDCT frame; otherwise <see langword="null"/>. Its channels have the
    /// squeeze already. The frame uses its effort, and the tree learner gets the quantization step of each channel as a multiplier.
    /// </param>
    /// <param name="cancellationToken">The token checked between streams.</param>
    /// <returns>The streams with their tree and tokens. The caller disposes it after the sections are written.</returns>
    private ModularStreamSet PrepareModularStreams(
        List<JxlModularChannel> channels,
        in FrameLayout layout,
        int passCount,
        JxlVarDctEncoder? varDct,
        bool patchFrame,
        bool xyb,
        JxlLfFrameEncoder? lfFrame,
        CancellationToken cancellationToken)
    {
        MemoryAllocator allocator = this.memoryAllocator;
        int effort = lfFrame?.Effort ?? this.effort;

        // libjxl encodes the patch reference frame without the progressive options of the image.
        bool responsive = !patchFrame && this.encoder.Progressive;
        bool modularMode = varDct is null;
        JxlBitDepth depth = this.bitDepth;
        int bits = depth.BitsPerSample;
        int groupDimension = layout.GroupDimension;
        int dcGroupCount = layout.DcGroupCount;
        int groupCount = layout.GroupCount;

        // ISO/IEC 18181-1 numbers the modular streams: 0 is the global stream, 1 + g the VarDCT DC stream of DC group g, 1 + D + g the
        // modular DC stream of DC group g, 1 + 2D + g the AC metadata of DC group g, then the 17 quantization tables, then the modular AC
        // stream of each pass and group, pass after pass. D is the number of DC groups. A modular frame uses only the global, the modular
        // DC and the modular AC streams. The other streams have no channels.
        int firstVarDctDcStream = 1;
        int firstModularDcStream = 1 + dcGroupCount;
        int firstAcMetadataStream = 1 + (2 * dcGroupCount);
        int firstQuantizationTableStream = 1 + (3 * dcGroupCount);
        int firstAcStream = firstQuantizationTableStream + JxlConstants.QuantizationTableCount;
        int streamCount = firstAcStream + (passCount * groupCount);

        // libjxl codes the modular channels losslessly here, with the default decoding speed, no channel reference properties and no lossy
        // palette. Only the XYB patch frame is lossy: its samples are quantized before this method. Each stream starts with these options.
        // The streams with local parameters then select their weighted predictor mode.
        // libjxl sets the gradient predictor for the patch frame. A preset predictor skips the default selection and the weighted
        // predictor mode search, so the replacement here gives the same options.
        JxlModularTreeOptions options = JxlModularTreeOptions.Create(
            effort, 0, modularMode, !xyb, responsive, false, streamCount, groupDimension, 0, this.extraChannels.Length, this.colorComponents == 1);

        if (patchFrame)
        {
            options = options with { Predictor = JxlModularTreePredictor.Gradient };
        }

        // libjxl codes each stream with its own tree in its streaming mode, and in a progressive lossless frame below effort 10. Then the
        // frame has no global tree, and each stream learns its tree when it is written. A lossy modular frame always has a global tree.
        bool localTrees = !patchFrame && !xyb && (this.streaming || (responsive && modularMode && effort <= 9));
        ModularStreamSet set = new(allocator, channels, streamCount, firstModularDcStream, firstAcMetadataStream, firstAcStream);
        set.GetIndices(
            out Span<int> streamStarts,
            out Span<int> transformStarts,
            out Span<int> tokenRows,
            out Span<int> tokenStarts,
            out Span<int> tokenLengths,
            out Span<int> imageWidths,
            out Span<int> streamIds);

        JxlModularTreeOptions[] streamOptions = set.StreamOptions;
        List<JxlModularTransformHeader> transforms = set.Transforms;
        Array.Fill(streamOptions, options);
        List<JxlModularChannel> local = [];
        JxlModularTokenizer tokenizer = set.Tokenizer;

        try
        {
            // The color channels count only in a modular frame: a VarDCT frame codes them as frequencies. The largest channel bit depth
            // includes the sign bit of integer samples. A float sample keeps its raw bits. libjxl gives the quantized XYB samples 12 bits.
            int maxBitDepth = xyb ? 12 : modularMode ? bits + (depth.ExponentBits == 0 ? 1 : 0) : 0;
            foreach (JxlExtraChannelMetadata extra in this.extraChannels)
            {
                maxBitDepth = Math.Max(maxBitDepth, extra.BitDepth.BitsPerSample + (extra.BitDepth.ExponentBits == 0 ? 1 : 0));
            }

            // The global palettes come first. A progressive lossless frame has no global palette, and a VarDCT frame without extra
            // channels has no global channel. A lossy frame sets no palette colors in libjxl, so the XYB frame has no palette. The
            // streaming mode codes each group alone, so it has no global palette.
            int maxValue = bits < 32 ? (int)((1U << bits) - 1) : 0;
            int metadataCount = 0;
            if (!xyb && !this.streaming && channels.Count != 0 && JxlModularPaletteEncoder.UsesGlobalPalettes(false, true, responsive, false))
            {
                float percent = JxlModularPaletteEncoder.GetGlobalChannelColorsPercent(true, !modularMode, false);
                JxlModularPaletteEncoder.TryPalettes(
                    channels,
                    ref metadataCount,
                    bits,
                    ref maxBitDepth,
                    ref maxValue,
                    JxlModularPaletteEncoder.DefaultPaletteColors,
                    false,
                    percent,
                    effort,
                    allocator,
                    transforms);
            }

            // The global RCT applies to the colors only, so a VarDCT frame has none. It needs a spare bit. A selected type adds the bit also
            // when the three channels do not have the same shape and the RCT does not apply, as libjxl does. XYB samples get no RCT.
            if (modularMode && !xyb && channels.Count - metadataCount >= 3 && maxBitDepth + 1 < ModularMaxBitDepth)
            {
                int rctType = JxlModularRct.GetGlobalType(-1, effort, true, responsive);
                if (rctType != 0)
                {
                    if (channels[metadataCount].HasSameShape(channels[metadataCount + 1]) && channels[metadataCount].HasSameShape(channels[metadataCount + 2]))
                    {
                        transforms.Add(JxlModularRct.Forward(channels, metadataCount, rctType));
                    }

                    maxBitDepth++;
                }
            }

            // The progressive squeeze needs two spare bits and at least one channel. It adds the bits also when its default steps are
            // empty, as libjxl does. The LF frame applied the squeeze before its quantization, so only its header is added here.
            if (responsive && channels.Count != 0 && maxBitDepth + 2 < ModularMaxBitDepth)
            {
                if (lfFrame is not null)
                {
                    if (lfFrame.HasSqueeze)
                    {
                        transforms.Add(lfFrame.Squeeze);
                    }
                }
                else if (JxlModularSqueezeEncoder.ForwardGlobal(
                    channels, metadataCount, layout.GroupSizeShift, allocator, [], out JxlModularTransformHeader squeeze))
                {
                    transforms.Add(squeeze);
                }

                maxBitDepth += 2;
            }

            // Without a spare bit, the group streams get no RCT. The local RCT search also needs the colors, so a VarDCT frame has none.
            // libjxl searches the local RCT only for lossless original colors, so the XYB frame has none.
            bool groupRct = modularMode && !xyb && maxBitDepth + 1 <= ModularMaxBitDepth;

            // A frame with one DC group and one AC stream holds all channels in the global stream. That stream then gets the local
            // parameters of a group stream, but no local palette.
            if (dcGroupCount == 1 && passCount * groupCount == 1)
            {
                int mode = this.PrepareModularStream(channels, metadataCount, false, !xyb, responsive, groupRct, options, tokenizer, transforms);
                streamOptions[0] = options with { WeightedPredictorMode = mode };
            }

            int globalCount = channels.Count;
            streamStarts[0] = 0;
            streamStarts[1] = globalCount;
            transformStarts[0] = 0;
            transformStarts[1] = transforms.Count;
            streamIds[0] = 0;

            // The LF frame gives the tree learner the quantization step of each coded channel of each stream as a residual multiplier,
            // in stream order. The global stream codes its channels up to the largest channel size.
            List<JxlModularMultiplierInfo>? multipliers = null;
            ReadOnlySpan<int> quantizers = default;
            if (lfFrame is not null)
            {
                multipliers = [];
                quantizers = lfFrame.Quantizers;
                for (int c = metadataCount; c < globalCount; c++)
                {
                    if (channels[c].Width <= options.MaxChannelSize && channels[c].Height <= options.MaxChannelSize)
                    {
                        AddMultiplier(multipliers, c, 0, quantizers[c]);
                    }
                }
            }

            // The global stream codes the leading channels up to the first nonmetadata channel larger than a group. The group streams
            // take regions of that channel and of all channels after it.
            int groupStart = metadataCount;
            while (groupStart < globalCount && channels[groupStart].Width <= groupDimension && channels[groupStart].Height <= groupDimension)
            {
                groupStart++;
            }

            // Reserve the channel list once instead of growing it while the streams are added. Each channel from groupStart on is in
            // the shift range of one stream kind only: the DC group streams, or the AC group streams of one pass. So it adds at most one
            // region to each of at most groupCount streams. A VarDCT frame adds 3 DC and 4 AC metadata channels for each DC group.
            // Local palettes can add more channels. Then the list grows as before.
            channels.EnsureCapacity(globalCount + (varDct is null ? 0 : 7 * dcGroupCount) + ((globalCount - groupStart) * groupCount));

            // The VarDCT streams start from the libjxl default options, not from the options of the global stream.
            JxlModularTreeOptions varDctOptions = options with { TreeKind = JxlModularTreeKind.Learn };
            int dcColumns = ((layout.GroupColumns - 1) / 8) + 1;
            int dcDimension = 8 * groupDimension;
            for (int stream = 1; stream < streamCount; stream++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                streamIds[stream] = stream;

                // A DC group stream takes the channels with a shift of 3 or more. An AC group stream takes the channels in the shift
                // range of its pass. The other streams select no channel: their maximum shift is less than every channel shift.
                Rectangle rectangle = default;
                int minimumShift = 0;
                int maximumShift = -1;
                if (stream >= firstAcStream)
                {
                    int index = stream - firstAcStream;
                    int pass = index / groupCount;
                    int group = index % groupCount;
                    int column = group % layout.GroupColumns;
                    int row = group / layout.GroupColumns;
                    rectangle = new(column * groupDimension, row * groupDimension, groupDimension, groupDimension);

                    // The downsampling bracket of each pass (ISO/IEC 18181-1, Passes): each pass takes the shifts down to the number of
                    // passes after it, and the first pass also takes the shifts up to 2. The last pass ends at shift 0.
                    minimumShift = passCount - 1 - pass;
                    maximumShift = pass == 0 ? 2 : minimumShift;
                }
                else if (stream >= firstModularDcStream && stream < firstAcMetadataStream)
                {
                    int group = stream - firstModularDcStream;
                    rectangle = new((group % dcColumns) * dcDimension, (group / dcColumns) * dcDimension, dcDimension, dcDimension);
                    minimumShift = 3;
                    maximumShift = int.MaxValue;
                }
                else if (varDct?.Dc is Buffer2D<int> dc && stream < firstModularDcStream)
                {
                    // The VarDCT DC stream of the DC group: the quantized DC in Y, X, B order. A frame with an LF frame has no quantized
                    // DC, so its VarDCT DC streams have no channels.
                    Rectangle blocks = GetDcGroupBlocks(stream - firstVarDctDcStream, dcColumns, groupDimension, varDct.Blocks);
                    AddVarDctDcChannels(dc, blocks, channels);
                    streamOptions[stream] = GetVarDctDcOptions(varDctOptions, effort);
                }
                else if (varDct is not null && stream >= firstAcMetadataStream && stream < firstQuantizationTableStream)
                {
                    // The AC metadata stream of the DC group.
                    Rectangle blocks = GetDcGroupBlocks(stream - firstAcMetadataStream, dcColumns, groupDimension, varDct.Blocks);
                    AddAcMetadataChannels(allocator, varDct, blocks, channels);
                    streamOptions[stream] = GetAcMetadataOptions(varDctOptions, effort);
                }

                for (int c = groupStart; c < globalCount; c++)
                {
                    JxlModularChannel channel = channels[c];
                    int shift = Math.Min(channel.HorizontalShift, channel.VerticalShift);
                    if (shift < minimumShift || shift > maximumShift)
                    {
                        continue;
                    }

                    // The group rectangle is shifted to the channel grid before the image edge clips it, as the decoder selects it.
                    // Clipping first would lose the last reduced sample of an odd image edge.
                    int x = rectangle.X >> channel.HorizontalShift;
                    int y = rectangle.Y >> channel.VerticalShift;
                    int width = Math.Min(rectangle.Width >> channel.HorizontalShift, Math.Max(channel.Width - x, 0));
                    int height = Math.Min(rectangle.Height >> channel.VerticalShift, Math.Max(channel.Height - y, 0));
                    if (width != 0 && height != 0)
                    {
                        local.Add(channel.Borrow(new Rectangle(x, y, width, height)));

                        // A group region is at most one group in size, so the stream codes it. The lossy frame has no local transforms,
                        // so the region keeps its index in the stream.
                        if (multipliers is not null)
                        {
                            AddMultiplier(multipliers, local.Count - 1, stream, quantizers[c]);
                        }
                    }
                }

                // A stream without channels has no header and no transforms. The local transforms of a borrowed region change only
                // global channel samples after the global prefix, which the global stream does not code.
                if (local.Count != 0)
                {
                    int mode = this.PrepareModularStream(local, 0, true, !xyb, responsive, groupRct, options, tokenizer, transforms);
                    streamOptions[stream] = options with { WeightedPredictorMode = mode };
                    channels.AddRange(local);
                    local.Clear();
                }

                streamStarts[stream + 1] = channels.Count;
                transformStarts[stream + 1] = transforms.Count;
            }

            // The streams with local trees use the stream histogram parameters of libjxl, which have no extra DC precision.
            bool zeroPredictor = options.Predictor == JxlModularTreePredictor.Zero;
            if (localTrees)
            {
                set.LocalTrees = true;
                set.EntropyOptions = JxlEntropyOptions.ForModular(effort, zeroPredictor, modularMode, false, this.streaming);
                return set;
            }

            ReadOnlySpan<JxlModularChannel> allChannels = CollectionsMarshal.AsSpan(channels);
            using JxlModularEncoderTree tree = new(allocator);

            // The multiplier entries with the same channel range and step on adjacent stream ranges merge, so the tree gets fewer nodes.
            // The sort puts those entries next to each other.
            Span<JxlModularMultiplierInfo> multiplierInfo = default;
            if (multipliers is not null)
            {
                multiplierInfo = CollectionsMarshal.AsSpan(multipliers);
                multiplierInfo.Sort();
                int count = Math.Min(multiplierInfo.Length, 1);
                for (int i = 1; i < multiplierInfo.Length; i++)
                {
                    ref JxlModularMultiplierInfo previous = ref multiplierInfo[count - 1];
                    JxlModularMultiplierInfo current = multiplierInfo[i];
                    JxlModularPropertyRange range = previous.Range;
                    if (range.ChannelBegin == current.Range.ChannelBegin && range.ChannelEnd == current.Range.ChannelEnd
                        && previous.Multiplier == current.Multiplier && range.StreamEnd == current.Range.StreamBegin)
                    {
                        range.StreamEnd = current.Range.StreamEnd;
                        previous.Range = range;
                    }
                    else
                    {
                        multiplierInfo[count++] = current;
                    }
                }

                multiplierInfo = multiplierInfo[..count];
            }

            // As in libjxl, a VarDCT frame and the modular frames of effort 4 and higher get one tree for each run of streams of the
            // same kind. The trees merge on the stream ID. A modular frame has one run. Efforts 2 and 3 of a modular frame use one fixed
            // tree.
            if (effort >= 4 || !modularMode)
            {
                InlineArray8<int> splitStorage = default;
                Span<int> treeSplits = splitStorage;
                int splitCount = 0;
                treeSplits[splitCount++] = 0;
                if (!modularMode)
                {
                    treeSplits[splitCount++] = firstVarDctDcStream;
                    treeSplits[splitCount++] = firstModularDcStream;
                    treeSplits[splitCount++] = firstAcMetadataStream;
                    treeSplits[splitCount++] = firstQuantizationTableStream;
                    treeSplits[splitCount++] = firstAcStream;
                }

                treeSplits[splitCount++] = streamCount;
                set.HasTree = this.LearnStreamTrees(allChannels, streamStarts, streamIds, streamOptions, treeSplits[..splitCount], multiplierInfo, tree);
            }
            else
            {
                // The fixed trees scale with the sample count of all stream images. The global stream keeps all image channels, also
                // the ones that the group streams code, so those samples count twice, as in libjxl.
                long totalPixels = 0;
                foreach (JxlModularChannel channel in allChannels)
                {
                    totalPixels += (long)channel.Width * channel.Height;
                }

                JxlModularTreeLearner.PredefinedTree(options.TreeKind, totalPixels, bits, options.ReferenceChannelCount, tree);
                set.HasTree = true;
            }

            // A frame without samples in any stream has no tree and no tokens.
            if (!set.HasTree)
            {
                return set;
            }

            // The tree tokens, and the decoded tree with the leaf number as the context of each leaf. The decoded tree stays in the
            // learner storage until the next tree tokenization, so it stays valid for the sample tokenization of all streams.
            set.AllocateTreeTokens(tree.TokenCount, out Span<uint> treeValues, out Span<uint> treeContexts);
            set.TreeTokenCount = this.treeLearner.TokenizeTree(tree, treeValues, treeContexts, out Span<JxlModularTree.Node> nodes);
            set.LeafCount = (tree.Count + 1) / 2;

            // Each coded sample of each stream is one token. A stream codes only its leading channels up to its largest channel size.
            // The token count of the frame must fit an int, so the count of each stream also fits.
            long tokenTotal = 0;
            int largestStream = 0;
            for (int stream = 0; stream < streamCount; stream++)
            {
                ReadOnlySpan<JxlModularChannel> image = allChannels[streamStarts[stream]..streamStarts[stream + 1]];
                long streamTokens = JxlModularTokenizer.GetTokenCount(image, streamOptions[stream].MaxChannelSize);
                tokenTotal += streamTokens;
                if (tokenTotal > int.MaxValue)
                {
                    throw new ImageFormatException("The image has too many samples for one JPEG XL frame.");
                }

                tokenLengths[stream] = (int)streamTokens;
                largestStream = Math.Max(largestStream, (int)streamTokens);
            }

            // The streams pack their tokens into rows in stream order, as the AC passes do. A row holds the largest stream. When the
            // frame has more tokens than one buffer of the allocator holds, a row is one such buffer, so no row is larger than needed.
            // Each stream starts a new row when the free part of the current row is too short for it.
            int rowWidth = Math.Max(1, Math.Max(largestStream, (int)Math.Min(tokenTotal, this.memoryAllocator.GetBufferCapacityInBytes() / sizeof(uint))));
            int rowCount = 1;
            int rowFill = 0;
            for (int stream = 0; stream < streamCount; stream++)
            {
                int count = tokenLengths[stream];
                if (rowWidth - rowFill < count)
                {
                    rowCount++;
                    rowFill = 0;
                }

                tokenRows[stream] = rowCount - 1;
                tokenStarts[stream] = rowFill;
                rowFill += count;
            }

            set.AllocateTokens(rowWidth, rowCount, out Buffer2D<uint> values, out Buffer2D<uint> contexts);
            for (int stream = 0; stream < streamCount; stream++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int row = tokenRows[stream];
                int start = tokenStarts[stream];
                int count = tokenLengths[stream];
                imageWidths[stream] = tokenizer.Tokenize(
                    allChannels[streamStarts[stream]..streamStarts[stream + 1]],
                    stream,
                    nodes,
                    JxlWeightedPredictor.Create(streamOptions[stream].WeightedPredictorMode),
                    streamOptions[stream].MaxChannelSize,
                    values.DangerousGetRowSpan(row).Slice(start, count),
                    contexts.DangerousGetRowSpan(row).Slice(start, count));
            }

            set.EntropyOptions = JxlEntropyOptions.ForModular(effort, zeroPredictor, modularMode, varDct is not null && varDct.DcPrecision != 0, false);

            return set;
        }
        catch
        {
            set.Dispose();
            throw;
        }
        finally
        {
            // An exception during the local transforms can leave transformed channels in the scratch list.
            foreach (JxlModularChannel channel in local)
            {
                channel.Dispose();
            }
        }
    }

    /// <summary>
    /// Learns or selects one tree for each run of streams with samples, and merges the trees on the stream ID, as libjxl does.
    /// </summary>
    /// <param name="channels">The channels of all streams, in stream order.</param>
    /// <param name="streamStarts">The first channel of each stream, then the channel count.</param>
    /// <param name="streamIds">The ID of each stream.</param>
    /// <param name="streamOptions">The tree options of each stream. The first stream of a run selects the tree kind of the run.</param>
    /// <param name="treeSplits">The first stream of each run, then the stream count.</param>
    /// <param name="multiplierInfo">The residual multiplier boxes of the learned trees, or empty when every multiplier is one.</param>
    /// <param name="tree">The tree that receives the merged nodes.</param>
    /// <returns><see langword="true"/> when at least one run has samples; otherwise no tree is written.</returns>
    private bool LearnStreamTrees(
        ReadOnlySpan<JxlModularChannel> channels,
        ReadOnlySpan<int> streamStarts,
        ReadOnlySpan<int> streamIds,
        ReadOnlySpan<JxlModularTreeOptions> streamOptions,
        ReadOnlySpan<int> treeSplits,
        ReadOnlySpan<JxlModularMultiplierInfo> multiplierInfo,
        JxlModularEncoderTree tree)
    {
        // Only the runs with samples get a tree, so the merged tree has no leaf without samples.
        InlineArray8<int> usefulStorage = default;
        Span<int> useful = usefulStorage;
        int runCount = 0;
        for (int run = 0; run < treeSplits.Length - 1; run++)
        {
            for (int stream = treeSplits[run]; stream < treeSplits[run + 1]; stream++)
            {
                if (HasSamples(channels, streamStarts, stream))
                {
                    useful[runCount++] = treeSplits[run];
                    break;
                }
            }
        }

        if (runCount == 0)
        {
            return false;
        }

        useful[runCount] = treeSplits[^1];
        InlineArray8<JxlModularEncoderTree> treeStorage = default;
        Span<JxlModularEncoderTree> trees = treeStorage;
        try
        {
            for (int run = 0; run < runCount; run++)
            {
                // The empty streams at both ends of the run do not take part in the learning.
                int start = useful[run];
                int stop = useful[run + 1];
                while (start < stop && !HasSamples(channels, streamStarts, start))
                {
                    start++;
                }

                while (start < stop && !HasSamples(channels, streamStarts, stop - 1))
                {
                    stop--;
                }

                trees[run] = new JxlModularEncoderTree(this.memoryAllocator);
                if (streamOptions[start].TreeKind == JxlModularTreeKind.Learn)
                {
                    this.treeLearner.LearnTree(channels, streamStarts, streamIds, streamOptions, start, stop, multiplierInfo, trees[run]);
                    continue;
                }

                // A fixed tree scales with the sample count of the run, with 8-bit samples and no reference properties.
                long totalPixels = 0;
                foreach (JxlModularChannel channel in channels[streamStarts[start]..streamStarts[stop]])
                {
                    totalPixels += (long)channel.Width * channel.Height;
                }

                JxlModularTreeLearner.PredefinedTree(streamOptions[start].TreeKind, Math.Max(totalPixels, 1), 8, 0, trees[run]);
            }

            JxlModularTreeLearner.MergeTrees(trees[..runCount], useful[..(runCount + 1)], 0, runCount, tree);
            return true;
        }
        finally
        {
            for (int run = 0; run < runCount; run++)
            {
                trees[run]?.Dispose();
            }
        }
    }

    /// <summary>
    /// Adds the residual multiplier of one coded channel of one stream. The channel extends the last entry when that entry has the same
    /// stream and the same multiplier, so a run of channels with one multiplier gets one box, as in libjxl.
    /// </summary>
    /// <param name="multipliers">The multiplier entries in stream order.</param>
    /// <param name="channel">The channel index in the stream.</param>
    /// <param name="stream">The stream ID.</param>
    /// <param name="multiplier">The quantization step of the channel.</param>
    private static void AddMultiplier(List<JxlModularMultiplierInfo> multipliers, int channel, int stream, int multiplier)
    {
        if (multipliers.Count != 0)
        {
            ref JxlModularMultiplierInfo last = ref CollectionsMarshal.AsSpan(multipliers)[^1];
            JxlModularPropertyRange range = last.Range;
            if (range.StreamBegin == (uint)stream && last.Multiplier == (uint)multiplier)
            {
                range.ChannelEnd = (uint)channel + 1;
                last.Range = range;
                return;
            }
        }

        multipliers.Add(new JxlModularMultiplierInfo(
            new JxlModularPropertyRange((uint)channel, (uint)channel + 1, (uint)stream, (uint)stream + 1), (uint)multiplier));
    }

    /// <summary>
    /// Gets a value indicating whether one stream has a channel with samples, as libjxl tests a stream image for samples.
    /// </summary>
    /// <param name="channels">The channels of all streams, in stream order.</param>
    /// <param name="streamStarts">The first channel of each stream, then the channel count.</param>
    /// <param name="stream">The stream ID.</param>
    /// <returns><see langword="true"/> when a channel of the stream has a nonzero width and height.</returns>
    private static bool HasSamples(ReadOnlySpan<JxlModularChannel> channels, ReadOnlySpan<int> streamStarts, int stream)
    {
        foreach (JxlModularChannel channel in channels[streamStarts[stream]..streamStarts[stream + 1]])
        {
            if (!channel.IsEmpty)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Writes the global modular section: the global tree flag, the tree and the shared entropy code of all streams, then the global
    /// stream (ISO/IEC 18181-1, GlobalModular). A frame with local trees writes the flag 0, then the global stream with its own tree.
    /// </summary>
    /// <param name="set">The prepared streams. This method keeps the entropy code in it for the other streams.</param>
    /// <param name="streamStarts">The first channel of each stream of <paramref name="set"/>, then the channel count.</param>
    /// <param name="transformStarts">The first transform of each stream of <paramref name="set"/>, then the transform count.</param>
    /// <param name="tokenRows">The token row of each stream of <paramref name="set"/>.</param>
    /// <param name="tokenStarts">The first token of each stream of <paramref name="set"/> in its token row.</param>
    /// <param name="tokenLengths">The token count of each stream of <paramref name="set"/>.</param>
    /// <param name="imageWidths">The image width of each stream of <paramref name="set"/>, which sets the distance multiplier of its copies.</param>
    /// <param name="scratch">The entropy scratch of the frame.</param>
    /// <param name="output">The retained output byte buffer.</param>
    private void WriteModularGlobal(
        ModularStreamSet set,
        ReadOnlySpan<int> streamStarts,
        ReadOnlySpan<int> transformStarts,
        ReadOnlySpan<int> tokenRows,
        ReadOnlySpan<int> tokenStarts,
        ReadOnlySpan<int> tokenLengths,
        ReadOnlySpan<int> imageWidths,
        EntropyScratch scratch,
        Span<byte> output)
    {
        if (set.LocalTrees)
        {
            this.WriteBits(1, 0, output);
            this.WriteModularStream(set, 0, streamStarts, transformStarts, tokenRows, tokenStarts, tokenLengths, scratch, output);
            return;
        }

        if (!set.HasTree)
        {
            this.WriteBits(1, 0, output);
            return;
        }

        // A set with a global tree has its tree tokens and its sample tokens.
        this.WriteBits(1, 1, output);
        JxlEntropyOptions options = set.EntropyOptions;
        this.WriteSampleStream(
            options, set.TreeValues!, set.TreeContexts, set.TreeTokenCount, JxlConstants.TreeContextCount, 0, output, scratch);

        set.SetStreams(this.WriteStreamsCode(
            options, set.Values!, set.Contexts, set.LeafCount, tokenRows, tokenStarts, tokenLengths, imageWidths, true, scratch, output));
        this.WriteModularStream(set, 0, streamStarts, transformStarts, tokenRows, tokenStarts, tokenLengths, scratch, output);
    }

    /// <summary>
    /// Writes one modular stream: the stream header with the global tree flag, the weighted predictor parameters and the local transforms,
    /// then the tokens with the shared entropy code, or the local tree and the tokens with their own codes. A stream without channels
    /// writes nothing, because the decoder reads no header for it.
    /// </summary>
    /// <param name="set">The prepared streams, after <see cref="WriteModularGlobal"/>.</param>
    /// <param name="stream">The stream ID.</param>
    /// <param name="streamStarts">The first channel of each stream of <paramref name="set"/>, then the channel count.</param>
    /// <param name="transformStarts">The first transform of each stream of <paramref name="set"/>, then the transform count.</param>
    /// <param name="tokenRows">The token row of each stream of <paramref name="set"/>. Local trees do not read it.</param>
    /// <param name="tokenStarts">The first token of each stream of <paramref name="set"/> in its token row.</param>
    /// <param name="tokenLengths">The token count of each stream of <paramref name="set"/>.</param>
    /// <param name="scratch">The entropy scratch of the frame. Only a stream with a local tree builds codes.</param>
    /// <param name="output">The retained output byte buffer.</param>
    private void WriteModularStream(
        ModularStreamSet set,
        int stream,
        ReadOnlySpan<int> streamStarts,
        ReadOnlySpan<int> transformStarts,
        ReadOnlySpan<int> tokenRows,
        ReadOnlySpan<int> tokenStarts,
        ReadOnlySpan<int> tokenLengths,
        EntropyScratch scratch,
        Span<byte> output)
    {
        if (streamStarts[stream + 1] == streamStarts[stream])
        {
            return;
        }

        this.WriteBits(1, set.LocalTrees ? 0U : 1U, output);
        this.WriteWeightedPredictorHeader(JxlWeightedPredictor.Create(set.StreamOptions[stream].WeightedPredictorMode), output);
        this.WriteModularTransforms(CollectionsMarshal.AsSpan(set.Transforms)[transformStarts[stream]..transformStarts[stream + 1]], output);
        if (set.LocalTrees)
        {
            this.WriteLocalTreeStream(set, stream, streamStarts.Slice(stream, 2), scratch, output);
            return;
        }

        // A stream without coded samples has no tokens.
        int length = tokenLengths[stream];
        if (length != 0)
        {
            int row = tokenRows[stream];
            int start = tokenStarts[stream];
            EntropyStreams streams = set.Streams;
            EntropyCode code = streams.Code;
            this.WriteStreamTokens(
                streams,
                stream,
                set.Values!.DangerousGetRowSpan(row).Slice(start, length),
                set.Contexts!.DangerousGetRowSpan(row).Slice(start, length),
                code.ContextMap,
                code.Configurations,
                code.Tables,
                code.Lengths,
                code.Codes,
                streams.AnsWords,
                output);
        }
    }

    /// <summary>
    /// Learns the local tree of one modular stream and writes the tree, then the samples, each with its own entropy code, as libjxl
    /// codes a stream without a global tree.
    /// </summary>
    /// <param name="set">The prepared streams with local trees.</param>
    /// <param name="stream">The stream ID. The stream has at least one channel.</param>
    /// <param name="streamStarts">The first channel of the stream, then the first channel of the next stream.</param>
    /// <param name="scratch">The entropy scratch of the frame.</param>
    /// <param name="output">The retained output byte buffer.</param>
    /// <remarks>
    /// libjxl learns the tree from the samples of the stream alone, with the stream index 0 for the stream property and for the sample
    /// selection. A fixed tree scales with the coded samples of the stream. The samples are then tokenized with the real stream ID. The
    /// sample code has one context for each leaf.
    /// </remarks>
    private void WriteLocalTreeStream(ModularStreamSet set, int stream, ReadOnlySpan<int> streamStarts, EntropyScratch scratch, Span<byte> output)
    {
        ReadOnlySpan<JxlModularChannel> channels = CollectionsMarshal.AsSpan(set.Channels);
        ReadOnlySpan<JxlModularTreeOptions> streamOptions = set.StreamOptions.AsSpan(stream, 1);
        ref readonly JxlModularTreeOptions options = ref streamOptions[0];
        ReadOnlySpan<JxlModularChannel> image = channels[streamStarts[0]..streamStarts[1]];

        // All local trees use one tree storage in turn.
        JxlModularEncoderTree tree = this.localTree ??= new JxlModularEncoderTree(this.memoryAllocator);
        tree.Clear();
        if (options.TreeKind == JxlModularTreeKind.Learn)
        {
            this.treeLearner.LearnTree(channels, streamStarts, [0], streamOptions, 0, 1, [], tree);
        }
        else
        {
            // The coded samples are the channels before the first nonmetadata channel larger than the largest coded channel size.
            long totalPixels = 0;
            foreach (JxlModularChannel channel in image)
            {
                if (!channel.IsMetadata && (channel.Width > options.MaxChannelSize || channel.Height > options.MaxChannelSize))
                {
                    break;
                }

                totalPixels += (long)channel.Width * channel.Height;
            }

            // libjxl gives the images of the VarDCT DC and AC metadata streams 8 bits, and the other stream images the image bit depth.
            bool varDctStream = (stream > 0 && stream < set.FirstModularDcStream) || (stream >= set.FirstAcMetadataStream && stream < set.FirstAcStream);
            int bits = varDctStream ? 8 : this.bitDepth.BitsPerSample;
            JxlModularTreeLearner.PredefinedTree(options.TreeKind, Math.Max(totalPixels, 1), bits, options.ReferenceChannelCount, tree);
        }

        // The tree tokens and the sample tokens use the token rows of the scratch in turn, each as the one stream of the rows. A stream
        // codes at most one group, so its count fits an int. A tree has at least one node, so the rows have at least one token.
        int treeTokenCapacity = tree.TokenCount;
        int tokenCount = (int)JxlModularTokenizer.GetTokenCount(image, options.MaxChannelSize);
        int capacity = Math.Max(treeTokenCapacity, tokenCount);
        scratch.GetTokenRows(capacity, out Buffer2D<uint> valueBuffer, out Buffer2D<uint> contextBuffer);
        Span<uint> values = valueBuffer.DangerousGetRowSpan(0);
        Span<uint> contexts = contextBuffer.DangerousGetRowSpan(0);
        JxlEntropyOptions entropyOptions = set.EntropyOptions;

        int treeTokenCount = this.treeLearner.TokenizeTree(
            tree, values[..treeTokenCapacity], contexts[..treeTokenCapacity], out Span<JxlModularTree.Node> nodes);
        this.WriteSampleStream(entropyOptions, valueBuffer, contextBuffer, treeTokenCount, JxlConstants.TreeContextCount, 0, output, scratch);

        int width = set.Tokenizer.Tokenize(
            image,
            stream,
            nodes,
            JxlWeightedPredictor.Create(options.WeightedPredictorMode),
            options.MaxChannelSize,
            values[..tokenCount],
            contexts[..tokenCount]);

        this.WriteSampleStream(entropyOptions, valueBuffer, contextBuffer, tokenCount, (tree.Count + 1) / 2, width, output, scratch);
    }

    /// <summary>
    /// Gets the block rectangle of one DC group of a VarDCT frame.
    /// </summary>
    /// <param name="group">The DC group index.</param>
    /// <param name="dcColumns">The number of DC group columns.</param>
    /// <param name="groupDimension">The group dimension. A DC group covers this many blocks on each axis.</param>
    /// <param name="blocks">The block grid size of the frame.</param>
    /// <returns>The DC group, clipped to the block grid.</returns>
    private static Rectangle GetDcGroupBlocks(int group, int dcColumns, int groupDimension, Size blocks)
    {
        int x = (group % dcColumns) * groupDimension;
        int y = (group / dcColumns) * groupDimension;
        return new Rectangle(x, y, Math.Min(groupDimension, blocks.Width - x), Math.Min(groupDimension, blocks.Height - y));
    }

    /// <summary>
    /// Adds the channels of the VarDCT DC stream of one DC group: the quantized DC of Y, X and B, each a region of the DC plane.
    /// </summary>
    /// <param name="dc">The quantized DC image of the VarDCT frame, with the rows of X, then Y, then B.</param>
    /// <param name="blocks">The DC group in block coordinates.</param>
    /// <param name="channels">The channel list that receives the borrowed regions.</param>
    private static void AddVarDctDcChannels(Buffer2D<int> dc, Rectangle blocks, List<JxlModularChannel> channels)
    {
        // The stream visits Y, X, B (ISO/IEC 18181-1, LfGroup). Component c has the rows from c times the block row count.
        int blockRows = dc.Height / 3;
        for (int encodedComponent = 0; encodedComponent < 3; encodedComponent++)
        {
            int component = encodedComponent < 2 ? encodedComponent ^ 1 : encodedComponent;
            Rectangle region = new(blocks.X, (component * blockRows) + blocks.Y, blocks.Width, blocks.Height);
            channels.Add(JxlModularChannel.FromRegion(dc.GetRegion(region)));
        }
    }

    /// <summary>
    /// Adds the channels of the AC metadata stream of one DC group, as libjxl builds them. These channels are the Y-to-X and
    /// Y-to-B correlation of each 64x64 tile, the raw strategy and the quantizer minus one of each transform, and the EPF sharpness
    /// of each block.
    /// </summary>
    /// <param name="allocator">The allocator of the channels. The channel list owns them.</param>
    /// <param name="varDct">The quantized VarDCT frame.</param>
    /// <param name="blocks">The DC group in block coordinates.</param>
    /// <param name="channels">The channel list that receives the channels.</param>
    private static void AddAcMetadataChannels(MemoryAllocator allocator, JxlVarDctEncoder varDct, Rectangle blocks, List<JxlModularChannel> channels)
    {
        // A correlation tile covers 8x8 blocks. The tile channels have the shift 3, as in libjxl.
        Rectangle tiles = new(blocks.X >> 3, blocks.Y >> 3, (blocks.Width + 7) >> 3, (blocks.Height + 7) >> 3);
        AddConverted(allocator, varDct.CorrelationX, tiles, 3, channels);
        AddConverted(allocator, varDct.CorrelationB, tiles, 3, channels);

        // The transform channel has one column for each transform whose first block is in the group: row 0 holds the raw strategy and
        // row 1 the raw quantizer minus one, in block raster order.
        Buffer2D<byte> strategies = varDct.Strategies;
        Buffer2D<int> quantField = varDct.RawQuantField;
        int count = 0;
        for (int y = blocks.Top; y < blocks.Bottom; y++)
        {
            foreach (byte strategy in strategies.DangerousGetRowSpan(y).Slice(blocks.X, blocks.Width))
            {
                count += strategy & 1;
            }
        }

        JxlModularChannelLayout transformLayout = new(new Size(count, 2), 0, 0);
        JxlModularChannel transformChannel = JxlModularChannel.Allocate(allocator, transformLayout, false, AllocationOptions.None);
        channels.Add(transformChannel);
        Span<int> strategyRow = transformChannel.GetRow<int>(0);
        Span<int> quantizerRow = transformChannel.GetRow<int>(1);
        int index = 0;
        for (int y = blocks.Top; y < blocks.Bottom; y++)
        {
            ReadOnlySpan<byte> strategyBlocks = strategies.DangerousGetRowSpan(y).Slice(blocks.X, blocks.Width);
            ReadOnlySpan<int> quantizers = quantField.DangerousGetRowSpan(y).Slice(blocks.X, blocks.Width);
            for (int x = 0; x < strategyBlocks.Length; x++)
            {
                if ((strategyBlocks[x] & 1) != 0)
                {
                    strategyRow[index] = strategyBlocks[x] >> 1;
                    quantizerRow[index++] = quantizers[x] - 1;
                }
            }
        }

        AddConverted(allocator, varDct.Sharpness, blocks, 0, channels);
    }

    /// <summary>
    /// Adds an owned channel with the signed values of one region of a small integer map.
    /// </summary>
    /// <typeparam name="T">The integer type of the map.</typeparam>
    /// <param name="allocator">The allocator of the channel. The channel list owns it.</param>
    /// <param name="map">The map.</param>
    /// <param name="region">The region of the map.</param>
    /// <param name="shift">The horizontal and vertical shift of the channel.</param>
    /// <param name="channels">The channel list that receives the channel.</param>
    private static void AddConverted<T>(MemoryAllocator allocator, Buffer2D<T> map, Rectangle region, int shift, List<JxlModularChannel> channels)
        where T : unmanaged, IBinaryInteger<T>
    {
        JxlModularChannelLayout layout = new(region.Size, shift, shift);
        JxlModularChannel channel = JxlModularChannel.Allocate(allocator, layout, false, AllocationOptions.None);
        channels.Add(channel);
        for (int y = 0; y < region.Height; y++)
        {
            TensorPrimitives.ConvertTruncating<T, int>(map.DangerousGetRowSpan(region.Y + y).Slice(region.X, region.Width), channel.GetRow<int>(y));
        }
    }

    /// <summary>
    /// Gets the tree options of a VarDCT DC stream, as libjxl sets them.
    /// </summary>
    /// <param name="options">The default options of the frame, with the learned tree kind.</param>
    /// <param name="effort">The encoding effort, from 1 to 10.</param>
    /// <returns>The options of the stream.</returns>
    private static JxlModularTreeOptions GetVarDctDcOptions(in JxlModularTreeOptions options, int effort)
    {
        // The DC uses only the weighted predictor at every effort. At effort 7 and lower, the DC uses the fixed weighted DC tree. At
        // effort 8 and higher, the stream learns its tree. At effort 4 and higher, the nonlinear DC quantization also predicts with the
        // weighted predictor.
        return options with
        {
            MaxChannelSize = MaximumStreamChannelSize,
            Predictor = JxlModularTreePredictor.Weighted,
            TreeMode = JxlModularTreeMode.WeightedOnly,
            TreeKind = effort <= 7 ? JxlModularTreeKind.WeightedFixedDc : options.TreeKind,
        };
    }

    /// <summary>
    /// Gets the tree options of an AC metadata stream, as libjxl sets them.
    /// </summary>
    /// <param name="options">The default options of the frame, with the learned tree kind.</param>
    /// <param name="effort">The encoding effort, from 1 to 10.</param>
    /// <returns>The options of the stream.</returns>
    private static JxlModularTreeOptions GetAcMetadataOptions(in JxlModularTreeOptions options, int effort)
    {
        // Without the weighted predictor, the tree does not use the weighted property. Efforts 1 to 3 use the fast AC metadata tree.
        // Efforts 4 to 7 use the AC metadata tree. Effort 8 and higher learn the tree.
        return options with
        {
            MaxChannelSize = MaximumStreamChannelSize,
            TreeMode = options.Predictor == JxlModularTreePredictor.Weighted ? options.TreeMode : JxlModularTreeMode.NoWeighted,
            TreeKind = effort <= 3 ? JxlModularTreeKind.FastAcMetadata : effort <= 7 ? JxlModularTreeKind.AcMetadata : JxlModularTreeKind.Learn,
        };
    }

    /// <summary>
    /// Applies the local transforms of one modular stream and selects its weighted predictor mode, by the libjxl rules.
    /// </summary>
    /// <param name="channels">The channel list of the stream. The transforms change it.</param>
    /// <param name="metadataCount">The number of leading metadata channels.</param>
    /// <param name="groupStream">Whether the stream is a DC or AC group stream. Only a group stream tries local palettes.</param>
    /// <param name="lossless">Whether the frame is lossless. Only a lossless frame tries local palettes.</param>
    /// <param name="responsive">Whether the frame uses the progressive squeeze.</param>
    /// <param name="groupRct">Whether the stream tries the RCT search: the global transforms left a spare bit for an RCT of lossless colors.</param>
    /// <param name="options">The tree options of the frame.</param>
    /// <param name="tokenizer">The tokenizer that estimates the cost of each weighted predictor mode.</param>
    /// <param name="transforms">The list that receives the header of each applied transform, in order.</param>
    /// <returns>The weighted predictor mode of the stream header, from 0 to 4.</returns>
    private int PrepareModularStream(
        List<JxlModularChannel> channels,
        int metadataCount,
        bool groupStream,
        bool lossless,
        bool responsive,
        bool groupRct,
        in JxlModularTreeOptions options,
        JxlModularTokenizer tokenizer,
        List<JxlModularTransformHeader> transforms)
    {
        int effort = this.effort;
        if (groupStream && JxlModularPaletteEncoder.UsesLocalPalettes(lossless, responsive, false, effort))
        {
            // The local palettes do not change the bit depth of the frame, so they get scratch values.
            int maxBitDepth = 0;
            int maxValue = 0;
            JxlModularPaletteEncoder.TryPalettes(
                channels,
                ref metadataCount,
                this.bitDepth.BitsPerSample,
                ref maxBitDepth,
                ref maxValue,
                JxlModularPaletteEncoder.DefaultPaletteColors,
                false,
                JxlModularPaletteEncoder.DefaultChannelColorsPercent,
                effort,
                this.memoryAllocator,
                transforms);
        }

        // The RCT search runs at effort 5 and higher on three equally shaped channels. The progressive squeeze uses the global YCoCg.
        if (groupRct && !responsive && channels.Count - metadataCount >= 3
            && channels[metadataCount].HasSameShape(channels[metadataCount + 1]) && channels[metadataCount].HasSameShape(channels[metadataCount + 2])
            && JxlModularRct.Search(channels, metadataCount, effort, this.memoryAllocator, out JxlModularTransformHeader rct))
        {
            transforms.Add(rct);
        }

        // Efforts 8 and higher try several weighted predictor modes when the tree can use the weighted predictor. A mode replaces the
        // best mode only with a strictly smaller cost, so ties keep the earlier mode.
        int mode = 0;
        if (options.WeightedPredictorModeCount > 1
            && options.Predictor is JxlModularTreePredictor.Weighted or JxlModularTreePredictor.Best or JxlModularTreePredictor.Variable)
        {
            ReadOnlySpan<JxlModularChannel> image = CollectionsMarshal.AsSpan(channels);
            float bestCost = float.MaxValue;
            for (int i = 0; i < options.WeightedPredictorModeCount; i++)
            {
                float cost = tokenizer.EstimateWeightedCost(image, i);
                if (cost < bestCost)
                {
                    bestCost = cost;
                    mode = i;
                }
            }
        }

        return mode;
    }

    /// <summary>
    /// Writes the weighted predictor parameters of a modular stream header (ISO/IEC 18181-1, WPHeader).
    /// </summary>
    /// <param name="weightedPredictor">The parameters.</param>
    /// <param name="output">The retained output byte buffer.</param>
    private void WriteWeightedPredictorHeader(JxlWeightedPredictor weightedPredictor, Span<byte> output)
    {
        // The all-default flag replaces all fields. Otherwise the seven 5-bit correction coefficients come before the four 4-bit maximum
        // weights.
        if (weightedPredictor.IsDefault)
        {
            this.WriteBits(1, 1, output);
            return;
        }

        this.WriteBits(1, 0, output);
        this.WriteBits(5, weightedPredictor.NorthPredictionCoefficient, output);
        this.WriteBits(5, weightedPredictor.WestPredictionCoefficient, output);
        this.WriteBits(5, weightedPredictor.NorthWestErrorCoefficient, output);
        this.WriteBits(5, weightedPredictor.NorthErrorCoefficient, output);
        this.WriteBits(5, weightedPredictor.NorthEastErrorCoefficient, output);
        this.WriteBits(5, weightedPredictor.NorthDifferenceCoefficient, output);
        this.WriteBits(5, weightedPredictor.WestDifferenceCoefficient, output);
        for (int i = 0; i < 4; i++)
        {
            this.WriteBits(4, weightedPredictor.GetMaximumWeight(i), output);
        }
    }

    /// <summary>
    /// Writes the transform list of a modular stream header (ISO/IEC 18181-1, TransformInfo).
    /// </summary>
    /// <param name="transforms">The transforms of the stream, in the order of their forward application.</param>
    /// <param name="output">The retained output byte buffer.</param>
    private void WriteModularTransforms(ReadOnlySpan<JxlModularTransformHeader> transforms, Span<byte> output)
    {
        this.WriteU32((uint)transforms.Length, (0, 0), (0, 1), (4, 2), (8, 18), output);
        foreach (ref readonly JxlModularTransformHeader transform in transforms)
        {
            // The kind is U32(Val(0), Val(1), Val(2), Val(3)), which is the 2-bit selector alone.
            this.WriteBits(2, transform.Kind, output);
            if (transform.Kind == JxlModularTransformHeader.SqueezeTransform)
            {
                // An empty step list selects the default squeeze steps.
                ReadOnlySpan<JxlModularTransformHeader.SqueezeStep> steps = transform.Squeezes.Span;
                this.WriteU32((uint)steps.Length, (0, 0), (4, 1), (6, 9), (8, 41), output);
                foreach (ref readonly JxlModularTransformHeader.SqueezeStep step in steps)
                {
                    this.WriteBits(1, step.Horizontal ? 1U : 0U, output);
                    this.WriteBits(1, step.InPlace ? 1U : 0U, output);
                    this.WriteU32((uint)step.Begin, (3, 0), (6, 8), (10, 72), (13, 1096), output);
                    this.WriteU32((uint)step.ChannelCount, (0, 1), (0, 2), (0, 3), (4, 4), output);
                }

                continue;
            }

            this.WriteU32((uint)transform.Begin, (3, 0), (6, 8), (10, 72), (13, 1096), output);
            if (transform.Kind == JxlModularTransformHeader.ColorTransform)
            {
                this.WriteU32((uint)transform.RctType, (0, 6), (2, 0), (4, 2), (6, 10), output);
                continue;
            }

            this.WriteU32((uint)transform.ChannelCount, (0, 1), (0, 3), (0, 4), (13, 1), output);
            this.WriteU32((uint)transform.ColorCount, (8, 0), (10, 256), (12, 1280), (16, 5376), output);
            this.WriteU32((uint)transform.DeltaCount, (0, 0), (8, 1), (10, 257), (16, 1281), output);
            this.WriteBits(4, transform.Predictor, output);
        }
    }

    /// <summary>
    /// Holds the group layout of one frame: the coding group size and the number of coding groups and DC groups.
    /// </summary>
    /// <remarks>
    /// The image frames and the patch reference frame have their own sizes, so each frame writer gets the layout of its frame.
    /// </remarks>
    private readonly struct FrameLayout
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="FrameLayout"/> struct.
        /// </summary>
        /// <param name="size">The frame size.</param>
        /// <param name="groupSizeShift">The group size shift of the frame header, from 0 to 3.</param>
        public FrameLayout(Size size, int groupSizeShift)
        {
            this.Size = size;
            this.GroupSizeShift = groupSizeShift;
            this.GroupDimension = 128 << groupSizeShift;
            this.GroupColumns = ((size.Width - 1) / this.GroupDimension) + 1;
            this.GroupRows = ((size.Height - 1) / this.GroupDimension) + 1;

            // The encoder limits each axis to 2^30 pixels and the area to 2^40 pixels. Thus there are fewer than 2^25 coding groups,
            // and the group, DC group and section counts fit in int. Each DC group spans eight coding groups on each axis.
            this.GroupCount = this.GroupColumns * this.GroupRows;
            this.DcGroupCount = (((this.GroupColumns - 1) / 8) + 1) * (((this.GroupRows - 1) / 8) + 1);
        }

        /// <summary>
        /// Gets the coded frame size.
        /// </summary>
        public Size Size { get; }

        /// <summary>
        /// Gets the group size shift of the frame header. The coding group width and height is 128 shifted left by this value.
        /// </summary>
        public int GroupSizeShift { get; }

        /// <summary>
        /// Gets the width and height of a coding group.
        /// </summary>
        public int GroupDimension { get; }

        /// <summary>
        /// Gets the number of coding groups across the frame.
        /// </summary>
        public int GroupColumns { get; }

        /// <summary>
        /// Gets the number of coding groups down the frame.
        /// </summary>
        public int GroupRows { get; }

        /// <summary>
        /// Gets the total number of coding groups.
        /// </summary>
        public int GroupCount { get; }

        /// <summary>
        /// Gets the total number of DC groups.
        /// </summary>
        public int DcGroupCount { get; }

        /// <summary>
        /// Gets the group size shift of a modular frame, as libjxl selects it at the default decoding speed.
        /// </summary>
        /// <param name="size">The frame size.</param>
        /// <returns>
        /// The smallest group that holds the frame up to 256 x 256 pixels, and 512 pixels up to 400 x 400 pixels. Larger frames use 256
        /// pixels, because more groups do not help when only one group is full.
        /// </returns>
        public static int GetModularGroupSizeShift(Size size)
            => size.Width <= 128 && size.Height <= 128 ? 0
            : size.Width <= 256 && size.Height <= 256 ? 1
            : size.Width <= 400 && size.Height <= 400 ? 2
            : 1;

        /// <summary>
        /// Gets the number of entries in the section table of the frame.
        /// </summary>
        /// <param name="passCount">The number of passes of the frame.</param>
        /// <returns>One when a single coding group and a single pass combine every section, else the count of all sections.</returns>
        public int GetSectionCount(int passCount)
            => this.GroupCount == 1 && passCount == 1 ? 1 : 2 + this.DcGroupCount + (this.GroupCount * passCount);
    }

    /// <summary>
    /// Holds the sort key of one coding group in the center-first group order.
    /// </summary>
    private readonly struct GroupKey : IComparable<GroupKey>
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="GroupKey"/> struct.
        /// </summary>
        /// <param name="square">The largest axis distance of the group center to the center group.</param>
        /// <param name="angle">The clockwise angle of the group center in its square, from the start side.</param>
        /// <param name="group">The group index.</param>
        public GroupKey(long square, double angle, int group)
        {
            this.Square = square;
            this.Angle = angle;
            this.Group = group;
        }

        /// <summary>
        /// Gets the largest axis distance of the group center to the center group.
        /// </summary>
        public long Square { get; }

        /// <summary>
        /// Gets the clockwise angle of the group center in its square, from the start side.
        /// </summary>
        public double Angle { get; }

        /// <summary>
        /// Gets the group index.
        /// </summary>
        public int Group { get; }

        /// <summary>
        /// Compares the keys by square, then by angle.
        /// </summary>
        /// <param name="other">The other key.</param>
        /// <returns>A negative value when this group comes first, zero when the keys are equal, else a positive value.</returns>
        public int CompareTo(GroupKey other)
        {
            int result = this.Square.CompareTo(other.Square);
            return result != 0 ? result : this.Angle.CompareTo(other.Angle);
        }
    }

    /// <summary>
    /// Holds the prepared modular streams of one frame: the channel, transform and token ranges of each stream, the stream options,
    /// the tree tokens, the sample tokens and, after <see cref="WriteModularGlobal"/>, the shared entropy code.
    /// </summary>
    /// <remarks>
    /// <see cref="GetIndices"/> gives the index spans. Stream s has the channels from stream start s to stream start s + 1 of the frame
    /// channel list, and the transforms from transform start s to transform start s + 1. Its tokens are the token count s from the token
    /// start s in row 0 of <see cref="Values"/> and <see cref="Contexts"/>. The row holds the tokens of all streams, stream after
    /// stream, with no unused entry. The caller owns the channels. A set with <see cref="LocalTrees"/> has no global tree and no tokens:
    /// each stream gets its tree and tokens when it is written.
    /// </remarks>
    private sealed class ModularStreamSet : IDisposable
    {
        /// <summary>
        /// The allocator of the token buffers.
        /// </summary>
        private readonly MemoryAllocator allocator;

        /// <summary>
        /// The owner of the stream starts, transform starts, token rows, token starts, token counts, image widths and stream IDs, in
        /// this order.
        /// </summary>
        private readonly IMemoryOwner<int> indexOwner;

        /// <summary>
        /// The number of streams.
        /// </summary>
        private readonly int streamCount;

        /// <summary>
        /// The shared entropy code of all streams, valid when <see cref="hasStreams"/> is set.
        /// </summary>
        private EntropyStreams streams;

        /// <summary>
        /// Whether <see cref="streams"/> holds a code that this set disposes.
        /// </summary>
        private bool hasStreams;

        /// <summary>
        /// Initializes a new instance of the <see cref="ModularStreamSet"/> class.
        /// </summary>
        /// <param name="allocator">The allocator of the index and token buffers.</param>
        /// <param name="channels">The frame channel list. The caller owns the channels.</param>
        /// <param name="streamCount">The number of streams of the frame.</param>
        /// <param name="firstModularDcStream">The ID of the modular DC stream of the first DC group.</param>
        /// <param name="firstAcMetadataStream">The ID of the AC metadata stream of the first DC group.</param>
        /// <param name="firstAcStream">The ID of the modular AC stream of the first pass and group.</param>
        public ModularStreamSet(
            MemoryAllocator allocator,
            List<JxlModularChannel> channels,
            int streamCount,
            int firstModularDcStream,
            int firstAcMetadataStream,
            int firstAcStream)
        {
            this.allocator = allocator;
            this.Channels = channels;
            this.streamCount = streamCount;

            // Allocate the index first. The tokenizer allocates its buffers later, so a failed allocation here leaves nothing to dispose.
            // The tokens of all streams are in row 0, so the token rows are 0.
            this.indexOwner = allocator.Allocate<int>((7 * streamCount) + 2);
            this.indexOwner.GetSpan().Slice(2 * (streamCount + 1), streamCount).Clear();
            this.Tokenizer = new JxlModularTokenizer(allocator);
            this.StreamOptions = new JxlModularTreeOptions[streamCount];
            this.FirstModularDcStream = firstModularDcStream;
            this.FirstAcMetadataStream = firstAcMetadataStream;
            this.FirstAcStream = firstAcStream;
        }

        /// <summary>
        /// Gets the frame channel list: the channels of all streams, in stream order.
        /// </summary>
        public List<JxlModularChannel> Channels { get; }

        /// <summary>
        /// Gets the tokenizer of the weighted predictor search and of the stream samples.
        /// </summary>
        public JxlModularTokenizer Tokenizer { get; }

        /// <summary>
        /// Gets the ID of the modular DC stream of the first DC group.
        /// </summary>
        public int FirstModularDcStream { get; }

        /// <summary>
        /// Gets the ID of the AC metadata stream of the first DC group.
        /// </summary>
        public int FirstAcMetadataStream { get; }

        /// <summary>
        /// Gets the ID of the modular AC stream of the first pass and group.
        /// </summary>
        public int FirstAcStream { get; }

        /// <summary>
        /// Gets the tree options of each stream.
        /// </summary>
        public JxlModularTreeOptions[] StreamOptions { get; }

        /// <summary>
        /// Gets the transform headers of all streams, in stream order.
        /// </summary>
        public List<JxlModularTransformHeader> Transforms { get; } = [];

        /// <summary>
        /// Gets or sets a value indicating whether the frame has a global tree. A frame without samples in any stream has none.
        /// </summary>
        public bool HasTree { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether each stream has its own tree and entropy codes instead of the global tree.
        /// </summary>
        public bool LocalTrees { get; set; }

        /// <summary>
        /// Gets or sets the entropy options of the tree and of the sample streams.
        /// </summary>
        public JxlEntropyOptions EntropyOptions { get; set; }

        /// <summary>
        /// Gets or sets the number of tree tokens.
        /// </summary>
        public int TreeTokenCount { get; set; }

        /// <summary>
        /// Gets or sets the number of tree leaves, which is the number of sample contexts.
        /// </summary>
        public int LeafCount { get; set; }

        /// <summary>
        /// Gets the tree token values in row 0, or null before <see cref="AllocateTreeTokens"/>.
        /// </summary>
        public Buffer2D<uint>? TreeValues { get; private set; }

        /// <summary>
        /// Gets the tree token contexts in row 0, or null before <see cref="AllocateTreeTokens"/>.
        /// </summary>
        public Buffer2D<uint>? TreeContexts { get; private set; }

        /// <summary>
        /// Gets the sample token values of all streams, or null before <see cref="AllocateTokens"/>. Each row holds one or more streams.
        /// </summary>
        /// <remarks>
        /// A set without a global tree, or with local trees, allocates no sample tokens.
        /// </remarks>
        public Buffer2D<uint>? Values { get; private set; }

        /// <summary>
        /// Gets the sample token contexts of all streams, or null before <see cref="AllocateTokens"/>. Each row holds one or more streams.
        /// </summary>
        /// <remarks>
        /// A set without a global tree, or with local trees, allocates no sample tokens.
        /// </remarks>
        public Buffer2D<uint>? Contexts { get; private set; }

        /// <summary>
        /// Gets the shared entropy code of all streams. It is valid after <see cref="SetStreams"/>.
        /// </summary>
        public EntropyStreams Streams => this.streams;

        /// <summary>
        /// Gets the index spans of the streams. A caller gets them once and passes them on.
        /// </summary>
        /// <param name="streamStarts">Receives the first channel of each stream, then the channel count.</param>
        /// <param name="transformStarts">Receives the first transform of each stream, then the transform count.</param>
        /// <param name="tokenRows">Receives the token row of each stream.</param>
        /// <param name="tokenStarts">Receives the first token of each stream in its token row.</param>
        /// <param name="tokenLengths">Receives the token count of each stream.</param>
        /// <param name="imageWidths">Receives the image width of each stream, which sets the distance multiplier of its copies.</param>
        /// <param name="streamIds">Receives the ID of each stream, which the tree learner reads as the stream property.</param>
        public void GetIndices(
            out Span<int> streamStarts,
            out Span<int> transformStarts,
            out Span<int> tokenRows,
            out Span<int> tokenStarts,
            out Span<int> tokenLengths,
            out Span<int> imageWidths,
            out Span<int> streamIds)
        {
            int count = this.streamCount;
            Span<int> indices = this.indexOwner.GetSpan();
            streamStarts = indices[..(count + 1)];
            transformStarts = indices.Slice(count + 1, count + 1);
            tokenRows = indices.Slice(2 * (count + 1), count);
            tokenStarts = indices.Slice((2 * (count + 1)) + count, count);
            tokenLengths = indices.Slice((2 * (count + 1)) + (2 * count), count);
            imageWidths = indices.Slice((2 * (count + 1)) + (3 * count), count);
            streamIds = indices.Slice((2 * (count + 1)) + (4 * count), count);
        }

        /// <summary>
        /// Allocates the tree token buffers: <see cref="TreeValues"/> and <see cref="TreeContexts"/>.
        /// </summary>
        /// <param name="capacity">The largest number of tree tokens. A tree has at least one node, so it is at least 1.</param>
        /// <param name="values">Receives the tree token values.</param>
        /// <param name="contexts">Receives the tree token contexts.</param>
        public void AllocateTreeTokens(int capacity, out Span<uint> values, out Span<uint> contexts)
        {
            // Each buffer is kept before the next allocation, so a failed allocation leaves only owned buffers for Dispose.
            this.TreeValues = this.allocator.Allocate2D<uint>(capacity, 1, true);
            this.TreeContexts = this.allocator.Allocate2D<uint>(capacity, 1, true);
            values = this.TreeValues.DangerousGetRowSpan(0);
            contexts = this.TreeContexts.DangerousGetRowSpan(0);
        }

        /// <summary>
        /// Allocates the sample token buffers: <see cref="Values"/> and <see cref="Contexts"/>.
        /// </summary>
        /// <param name="width">The number of tokens of each row. It is at least 1.</param>
        /// <param name="height">The number of rows.</param>
        /// <param name="values">Receives <see cref="Values"/>.</param>
        /// <param name="contexts">Receives <see cref="Contexts"/>.</param>
        public void AllocateTokens(int width, int height, out Buffer2D<uint> values, out Buffer2D<uint> contexts)
        {
            // Each buffer is kept before the next allocation, so a failed allocation leaves only owned buffers for Dispose.
            values = this.Values = AllocateTokenRows(this.allocator, width, height);
            contexts = this.Contexts = AllocateTokenRows(this.allocator, width, height);
        }

        /// <summary>
        /// Keeps the shared entropy code of all streams. The set disposes it.
        /// </summary>
        /// <param name="value">The entropy code.</param>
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

            this.Values?.Dispose();
            this.Values = null;
            this.Contexts?.Dispose();
            this.Contexts = null;
            this.TreeValues?.Dispose();
            this.TreeValues = null;
            this.TreeContexts?.Dispose();
            this.TreeContexts = null;
            this.Tokenizer.Dispose();
            this.indexOwner.Dispose();
        }
    }
}
