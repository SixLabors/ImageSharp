// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Formats.Jxl.Components.ColorConverters;
using SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;
using SixLabors.ImageSharp.Formats.Jxl.Components.Modular;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Jxl;

/// <content>
/// Contains the modular frame writer for every modular frame that does not use the fast lossless mode.
/// </content>
/// <remarks>
/// The writer follows the libjxl modular frame encoder. It converts the image into the channels of the global stream and applies the
/// global transforms. It copies the channel regions of each group into the DC and AC group streams and applies their local transforms.
/// Then it selects or learns one tree for all streams, tokenizes each stream with that tree, and writes the tree and one entropy code
/// for all streams in LF-global. Each stream then writes its header and its tokens in its own section.
/// </remarks>
internal sealed partial class JxlEncoderCore
{
    /// <summary>
    /// The largest bit depth of a modular channel during the transforms. libjxl uses 32 bits unless the caller requests level 5.
    /// </summary>
    private const int ModularMaxBitDepth = 32;

    /// <summary>
    /// Converts one frame into the channels of the global modular stream, then writes the frame sections.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel type.</typeparam>
    /// <typeparam name="TColor">The prepared color packing operation.</typeparam>
    /// <typeparam name="TAlpha">The prepared alpha packing operation.</typeparam>
    /// <typeparam name="TBlack">The prepared black-component conversion.</typeparam>
    /// <typeparam name="TAlphaDecode">The prepared primary-alpha reconstruction.</typeparam>
    /// <param name="image">The unchanged source frame.</param>
    /// <param name="combined">Whether the frame writes all its data in one section.</param>
    /// <param name="clearTransparent">Whether the conversion clears hidden transparent colors.</param>
    /// <param name="pixelRow">The retained working pixel row.</param>
    /// <param name="floatRows">The retained component and conversion rows.</param>
    /// <param name="sectionSizes">The retained section lengths.</param>
    /// <param name="output">The retained output byte buffer.</param>
    /// <param name="colorOperation">The color packing operation selected before traversal.</param>
    /// <param name="alphaOperation">The alpha packing operation selected before traversal.</param>
    /// <param name="blackOperation">The black-component conversion selected before traversal.</param>
    /// <param name="alphaDecodeOperation">The primary-alpha reconstruction selected before traversal.</param>
    /// <param name="cancellationToken">The token checked between rows and streams.</param>
    /// <remarks>
    /// Only the conversion depends on the pixel type and the sample operations. <see cref="WriteModularStreams"/> holds the rest of the
    /// frame, so each closed generic method does not repeat it.
    /// </remarks>
    private void WriteModularFrame<TPixel, TColor, TAlpha, TBlack, TAlphaDecode>(
        ImageFrame<TPixel> image,
        bool combined,
        bool clearTransparent,
        Span<Vector4> pixelRow,
        Span<float> floatRows,
        Span<uint> sectionSizes,
        Span<byte> output,
        TColor colorOperation,
        TAlpha alphaOperation,
        TBlack blackOperation,
        TAlphaDecode alphaDecodeOperation,
        CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
        where TColor : struct, JxlSampleConverter.IConversionOperator<float, int>
        where TAlpha : struct, JxlSampleConverter.IConversionOperator<float, int>
        where TBlack : struct, JxlSampleConverter.IConversionOperator<float, int>
        where TAlphaDecode : struct, JxlSampleConverter.IConversionOperator<int, float>
    {
        // The list owns the channels of the global stream, and the group streams append their channels to it. Each channel holds signed
        // 32-bit samples, because the transforms add bits and the tokenizer reads 32-bit rows.
        List<JxlModularChannel> channels = new(this.componentCount);
        try
        {
            // The global stream has the colors, then the extra channels in header order, each with its declared size.
            for (int c = 0; c < this.componentCount; c++)
            {
                JxlModularChannelLayout layout = c < this.colorComponents ? new(this.size, 0, 0) : this.GetExtraChannelLayout(c - this.colorComponents);
                channels.Add(JxlModularChannel.Allocate(this.memoryAllocator, layout, false, AllocationOptions.None));
            }

            // The conversion writes one image row of the colors and the derived extra channels to the scratch rows. The scratch rows
            // span the image width. The supplied extra channels do not use the scratch rows.
            int suppliedCount = this.encoder.ExtraChannels.Count;
            Rectangle row = new(0, 0, image.Width, 1);
            for (int y = 0; y < image.Height; y++)
            {
                row.Y = y;
                this.ConvertRows(
                    image, row, clearTransparent, pixelRow, floatRows, colorOperation, alphaOperation, blackOperation, alphaDecodeOperation, cancellationToken);

                for (int c = 0; c < this.componentCount; c++)
                {
                    if (c < this.colorComponents || c >= this.colorComponents + suppliedCount)
                    {
                        this.GetComponentRow(c, 0).CopyTo(channels[c].GetRow<int>(y));
                    }
                }
            }

            // The supplied extra channels already have their declared size. They go straight into their channels.
            for (int c = 0; c < suppliedCount; c++)
            {
                JxlModularChannel channel = channels[this.colorComponents + c];
                this.EncodeSuppliedSamples(c, new Rectangle(Point.Empty, channel.Size), channel.Region, cancellationToken);
            }

            this.WriteModularStreams(channels, combined, sectionSizes, output, cancellationToken);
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
    /// Applies the transforms, builds the group streams, selects or learns the tree, and writes all sections of a modular frame.
    /// </summary>
    /// <param name="channels">
    /// The channels of the global stream, in stream order. The method changes them with the global transforms and appends the channels
    /// of the group streams. The caller disposes every channel in the list.
    /// </param>
    /// <param name="combined">Whether the frame writes all its data in one section.</param>
    /// <param name="sectionSizes">The retained section lengths.</param>
    /// <param name="output">The retained output byte buffer.</param>
    /// <param name="cancellationToken">The token checked between streams.</param>
    private void WriteModularStreams(
        List<JxlModularChannel> channels,
        bool combined,
        Span<uint> sectionSizes,
        Span<byte> output,
        CancellationToken cancellationToken)
    {
        MemoryAllocator allocator = this.memoryAllocator;
        int effort = this.encoder.Effort;
        bool responsive = this.encoder.Progressive;
        JxlBitDepth depth = this.bitDepth;
        int bits = depth.BitsPerSample;
        int groupDimension = this.groupDimension;
        int dcGroupCount = this.dcGroupCount;
        int groupCount = this.groupCount;

        // A progressive frame has two passes: pass 0 holds the channels with a shift of 1 or 2, pass 1 the channels with shift 0.
        // ISO/IEC 18181-1 numbers the modular streams: 0 is the global stream, 1 + g the VarDCT DC stream of DC group g, 1 + D + g the
        // modular DC stream of DC group g, 1 + 2D + g the AC metadata of DC group g, then the 17 quantization tables, then the modular AC
        // stream of each pass and group, pass after pass. D is the number of DC groups. A modular frame uses only the global, the modular
        // DC and the modular AC streams; the other streams have no channels.
        int passCount = responsive ? 2 : 1;
        int firstDcStream = 1 + dcGroupCount;
        int firstAcStream = 1 + (3 * dcGroupCount) + JxlConstants.QuantizationTableCount;
        int streamCount = firstAcStream + (passCount * groupCount);

        // libjxl codes all modular frames as lossless here, with the default decoding speed, no channel reference properties and no lossy
        // palette. Each stream starts with these options. The streams with local parameters then select their weighted predictor mode.
        JxlModularTreeOptions options = JxlModularTreeOptions.Create(
            effort, 0, true, true, responsive, false, streamCount, groupDimension, 0, this.extraChannels.Length, this.colorComponents == 1);

        // Stream s has the channels streamStarts[s] to streamStarts[s + 1] of the list, the transforms transformStarts[s] to
        // transformStarts[s + 1] and the tokens tokenStarts[s] to tokenStarts[s + 1]. The tree learner reads the ID of each stream from
        // a span, and here the stream index is the stream ID.
        using IMemoryOwner<int> indexOwner = allocator.Allocate<int>((5 * streamCount) + 3);
        Span<int> indices = indexOwner.GetSpan();
        Span<int> streamStarts = indices[..(streamCount + 1)];
        Span<int> transformStarts = indices.Slice(streamCount + 1, streamCount + 1);
        Span<int> tokenStarts = indices.Slice(2 * (streamCount + 1), streamCount + 1);
        Span<int> imageWidths = indices.Slice(3 * (streamCount + 1), streamCount);
        Span<int> streamIds = indices.Slice((3 * (streamCount + 1)) + streamCount, streamCount);
        JxlModularTreeOptions[] streamOptions = new JxlModularTreeOptions[streamCount];
        Array.Fill(streamOptions, options);
        List<JxlModularTransformHeader> transforms = [];
        List<JxlModularChannel> local = [];
        using JxlModularTokenizer tokenizer = new(allocator);

        try
        {
            // The largest channel bit depth includes the sign bit of integer samples. A float sample keeps its raw bits.
            int maxBitDepth = bits + (depth.ExponentBits == 0 ? 1 : 0);
            foreach (JxlExtraChannelMetadata extra in this.extraChannels)
            {
                maxBitDepth = Math.Max(maxBitDepth, extra.BitDepth.BitsPerSample + (extra.BitDepth.ExponentBits == 0 ? 1 : 0));
            }

            // The global palettes come first. A progressive lossless frame has no global palette.
            int maxValue = bits < 32 ? (int)((1U << bits) - 1) : 0;
            int metadataCount = 0;
            if (JxlModularPaletteEncoder.UsesGlobalPalettes(false, true, responsive, false))
            {
                float percent = JxlModularPaletteEncoder.GetGlobalChannelColorsPercent(true, false, false, effort, true, bits);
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

            // The global RCT needs a spare bit. A selected type adds the bit also when the three channels do not have the same shape and
            // the RCT does not apply, as libjxl does.
            if (channels.Count - metadataCount >= 3 && maxBitDepth + 1 < ModularMaxBitDepth)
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

            // The progressive squeeze needs two spare bits. It adds them also when its default steps are empty, as libjxl does.
            if (responsive && maxBitDepth + 2 < ModularMaxBitDepth)
            {
                if (JxlModularSqueezeEncoder.ForwardGlobal(channels, metadataCount, this.groupSizeShift, allocator, out JxlModularTransformHeader squeeze))
                {
                    transforms.Add(squeeze);
                }

                maxBitDepth += 2;
            }

            // Without a spare bit, the group streams get no RCT.
            bool groupRct = maxBitDepth + 1 <= ModularMaxBitDepth;

            // A frame with one DC group and one AC stream holds all channels in the global stream. That stream then gets the local
            // parameters of a group stream, but no local palette.
            if (dcGroupCount == 1 && passCount * groupCount == 1)
            {
                int mode = this.PrepareModularStream(channels, metadataCount, false, groupRct, options, tokenizer, transforms);
                streamOptions[0] = options with { WeightedPredictorMode = mode };
            }

            int globalCount = channels.Count;
            streamStarts[0] = 0;
            streamStarts[1] = globalCount;
            transformStarts[0] = 0;
            transformStarts[1] = transforms.Count;
            streamIds[0] = 0;

            // The global stream codes the leading channels up to the first nonmetadata channel larger than a group. The group streams
            // take regions of that channel and of all channels after it.
            int groupStart = metadataCount;
            while (groupStart < globalCount && channels[groupStart].Width <= groupDimension && channels[groupStart].Height <= groupDimension)
            {
                groupStart++;
            }

            int dcColumns = ((this.groupColumns - 1) / 8) + 1;
            int dcDimension = 8 * groupDimension;
            for (int stream = 1; stream < streamCount; stream++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                streamIds[stream] = stream;

                // A DC group stream takes the channels with a shift of 3 or more. An AC group stream takes the channels in the shift
                // range of its pass. The other streams select no channel: their maximum shift is below every channel shift.
                Rectangle rectangle = default;
                int minimumShift = 0;
                int maximumShift = -1;
                if (stream >= firstAcStream)
                {
                    int index = stream - firstAcStream;
                    int pass = index / groupCount;
                    int group = index % groupCount;
                    rectangle = new((group % this.groupColumns) * groupDimension, (group / this.groupColumns) * groupDimension, groupDimension, groupDimension);
                    minimumShift = pass == passCount - 1 ? 0 : 1;
                    maximumShift = pass == 0 ? 2 : 0;
                }
                else if (stream >= firstDcStream && stream < firstDcStream + dcGroupCount)
                {
                    int group = stream - firstDcStream;
                    rectangle = new((group % dcColumns) * dcDimension, (group / dcColumns) * dcDimension, dcDimension, dcDimension);
                    minimumShift = 3;
                    maximumShift = int.MaxValue;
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
                    }
                }

                // A stream without channels has no header and no transforms. The local transforms of a borrowed region change only
                // global channel samples after the global prefix, which the global stream does not code.
                if (local.Count != 0)
                {
                    int mode = this.PrepareModularStream(local, 0, true, groupRct, options, tokenizer, transforms);
                    streamOptions[stream] = options with { WeightedPredictorMode = mode };
                    channels.AddRange(local);
                    local.Clear();
                }

                streamStarts[stream + 1] = channels.Count;
                transformStarts[stream + 1] = transforms.Count;
            }

            ReadOnlySpan<JxlModularChannel> allChannels = CollectionsMarshal.AsSpan(channels);
            using JxlModularEncoderTree tree = new(allocator);
            if (effort >= 4)
            {
                // The learned tree has no leaf without samples: the run of streams ends at the last stream with channels. The global
                // stream has all image channels, so it is never empty, and the run starts at stream 0.
                int stop = streamCount;
                while (streamStarts[stop] == streamStarts[stop - 1])
                {
                    stop--;
                }

                JxlModularTreeLearner.LearnTree(allocator, allChannels, streamStarts, streamIds, streamOptions, 0, stop, [], tree);
            }
            else if (effort >= 2)
            {
                // The fixed trees scale with the sample count of all stream images. The global stream keeps all image channels, also
                // the ones that the group streams code, so those samples count twice, as in libjxl.
                long totalPixels = 0;
                foreach (JxlModularChannel channel in allChannels)
                {
                    totalPixels += (long)channel.Width * channel.Height;
                }

                JxlModularTreeLearner.PredefinedTree(options.TreeKind, totalPixels, bits, options.ReferenceChannelCount, tree);
            }
            else
            {
                tree.Add(JxlModularEncoderTree.Node.Leaf(JxlModularTreePredictor.Gradient));
            }

            // The tree tokens, and the decoded tree with the leaf number as the context of each leaf.
            int treeTokenCapacity = tree.TokenCount;
            using IMemoryOwner<uint> treeTokenOwner = allocator.Allocate<uint>(2 * treeTokenCapacity);
            using IMemoryOwner<JxlModularTree.Node> nodeOwner = allocator.Allocate<JxlModularTree.Node>(tree.Count);
            Span<uint> treeValues = treeTokenOwner.GetSpan()[..treeTokenCapacity];
            Span<uint> treeContexts = treeTokenOwner.GetSpan().Slice(treeTokenCapacity, treeTokenCapacity);
            Span<JxlModularTree.Node> nodes = nodeOwner.GetSpan()[..tree.Count];
            int treeTokenCount = JxlModularTreeLearner.TokenizeTree(allocator, tree, treeValues, treeContexts, nodes);
            int leafCount = (tree.Count + 1) / 2;

            // Each coded sample of each stream is one token. The global stream codes only its leading channels up to the group size.
            long tokenTotal = 0;
            for (int stream = 0; stream < streamCount; stream++)
            {
                tokenStarts[stream] = (int)tokenTotal;
                tokenTotal += JxlModularTokenizer.GetTokenCount(allChannels[streamStarts[stream]..streamStarts[stream + 1]], groupDimension);
                if (tokenTotal > int.MaxValue)
                {
                    throw new ImageFormatException("The image has too many samples for one JPEG XL modular frame.");
                }
            }

            tokenStarts[streamCount] = (int)tokenTotal;
            using IMemoryOwner<uint> valueOwner = allocator.Allocate<uint>(tokenStarts[streamCount]);
            using IMemoryOwner<uint> contextOwner = allocator.Allocate<uint>(tokenStarts[streamCount]);
            Span<uint> values = valueOwner.GetSpan()[..tokenStarts[streamCount]];
            Span<uint> contexts = contextOwner.GetSpan()[..tokenStarts[streamCount]];
            for (int stream = 0; stream < streamCount; stream++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int start = tokenStarts[stream];
                int count = tokenStarts[stream + 1] - start;
                imageWidths[stream] = tokenizer.Tokenize(
                    allChannels[streamStarts[stream]..streamStarts[stream + 1]],
                    stream,
                    nodes,
                    JxlWeightedPredictor.Create(streamOptions[stream].WeightedPredictorMode),
                    groupDimension,
                    values.Slice(start, count),
                    contexts.Slice(start, count));
            }

            // LF-global of a modular frame: the default LF channel dequantization, then the global tree flag, the tree stream with its own
            // code, and the code of all modular streams with one context for each leaf (ISO/IEC 18181-1, LfGlobal and GlobalModular).
            JxlEntropyOptions entropyOptions = JxlEntropyOptions.ForModular(effort, options.Predictor == JxlModularTreePredictor.Zero, true);
            this.WriteBits(1, 1, output);
            this.WriteBits(1, 1, output);
            this.WriteSampleStream(entropyOptions, treeValues[..treeTokenCount], treeContexts[..treeTokenCount], JxlConstants.TreeContextCount, 0, output);
            using EntropyStreams streams = this.WriteStreamsCode(entropyOptions, values, contexts, leafCount, tokenStarts, imageWidths, output);

            // The sections in format order: LF-global with the global stream, the DC groups, the empty AC-global section, then the AC
            // groups pass after pass. A combined frame writes the same data as one section.
            ReadOnlySpan<JxlModularTransformHeader> transformSpan = CollectionsMarshal.AsSpan(transforms);
            int logicalSectionCount = 2 + dcGroupCount + (passCount * groupCount);
            for (int section = 0; section < logicalSectionCount; section++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // LF-global starts at the frame payload start. The other sections start after the flush of the section before them.
                long sectionStart = section == 0 ? 0 : this.payload.Position;
                int stream = section == 0 ? 0
                    : section <= dcGroupCount ? firstDcStream + section - 1
                    : section == dcGroupCount + 1 ? -1
                    : firstAcStream + section - dcGroupCount - 2;

                // A stream without channels writes nothing: the decoder reads no header for it. A stream header has the global tree flag,
                // the weighted predictor parameters and the local transforms. A stream without coded samples has no tokens.
                if (stream >= 0 && streamStarts[stream + 1] != streamStarts[stream])
                {
                    this.WriteBits(1, 1, output);
                    this.WriteWeightedPredictorHeader(JxlWeightedPredictor.Create(streamOptions[stream].WeightedPredictorMode), output);
                    this.WriteModularTransforms(transformSpan[transformStarts[stream]..transformStarts[stream + 1]], output);

                    int start = tokenStarts[stream];
                    int end = tokenStarts[stream + 1];
                    if (end != start)
                    {
                        this.WriteStreamTokens(streams, stream, values[start..end], contexts[start..end], output);
                    }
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
    /// Applies the local transforms of one modular stream and selects its weighted predictor mode, by the libjxl rules.
    /// </summary>
    /// <param name="channels">The channel list of the stream. The transforms change it.</param>
    /// <param name="metadataCount">The number of leading metadata channels.</param>
    /// <param name="groupStream">Whether the stream is a DC or AC group stream. Only a group stream tries local palettes.</param>
    /// <param name="groupRct">Whether the global transforms left a spare bit for an RCT.</param>
    /// <param name="options">The tree options of the frame.</param>
    /// <param name="tokenizer">The tokenizer that estimates the cost of each weighted predictor mode.</param>
    /// <param name="transforms">The list that receives the header of each applied transform, in order.</param>
    /// <returns>The weighted predictor mode of the stream header, from 0 through 4.</returns>
    private int PrepareModularStream(
        List<JxlModularChannel> channels,
        int metadataCount,
        bool groupStream,
        bool groupRct,
        in JxlModularTreeOptions options,
        JxlModularTokenizer tokenizer,
        List<JxlModularTransformHeader> transforms)
    {
        int effort = this.encoder.Effort;
        bool responsive = this.encoder.Progressive;
        if (groupStream && JxlModularPaletteEncoder.UsesLocalPalettes(true, responsive, false, effort))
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
}
