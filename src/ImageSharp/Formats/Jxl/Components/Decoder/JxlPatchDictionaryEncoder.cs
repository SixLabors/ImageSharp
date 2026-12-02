// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Numerics.Tensors;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Formats.Jxl.Components.ColorConverters;
using SixLabors.ImageSharp.Formats.Jxl.Components.Entropy;
using SixLabors.ImageSharp.Formats.Jxl.Components.Modular;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.PixelFormats;
using Blending = SixLabors.ImageSharp.Formats.Jxl.Components.Decoder.JxlBlending;
using BlendMode = SixLabors.ImageSharp.Formats.Jxl.Components.Decoder.JxlBlending.BlendMode;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Decoder;

/// <summary>
/// Finds repeated small image features, packs them into one reference frame and produces the patch dictionary values.
/// </summary>
/// <remarks>
/// The search follows the libjxl encoder rules. Flat 4x4 blocks in screenshot-like areas seed a flood fill of the background.
/// Each small connected component outside the background becomes a candidate, and candidates that occur at least twice are kept.
/// When no text-like patch is kept, <see cref="JxlDotDetector"/> can supply Gaussian dots instead.
/// The patch syntax follows ISO/IEC 18181-1, Section C.4.5. <see cref="JxlPatches"/> reads the values that this type produces.
/// </remarks>
internal sealed class JxlPatchDictionaryEncoder : IDisposable
{
    /// <summary>
    /// The number of entropy contexts of the patch dictionary.
    /// </summary>
    public const int ContextCount = 10;

    /// <summary>
    /// The ordinary reference slot that holds the packed patch frame.
    /// </summary>
    public const int ReferenceSlot = 3;

    /// <summary>
    /// The largest patch width or height. A larger connected component is not a patch candidate.
    /// </summary>
    public const int MaximumPatchSize = 32;

    /// <summary>
    /// The context of the number of distinct reference rectangles. The values equal the private contexts of <see cref="JxlPatches"/>.
    /// </summary>
    private const int ReferenceCountContext = 0;

    /// <summary>
    /// The context of the ordinary reference slot of a source rectangle.
    /// </summary>
    private const int ReferenceFrameContext = 1;

    /// <summary>
    /// The context of a source width or height minus one.
    /// </summary>
    private const int PatchSizeContext = 2;

    /// <summary>
    /// The context of a source rectangle origin.
    /// </summary>
    private const int SourcePositionContext = 3;

    /// <summary>
    /// The context of the first destination position of a source rectangle.
    /// </summary>
    private const int DestinationPositionContext = 4;

    /// <summary>
    /// The context of a blend mode.
    /// </summary>
    private const int BlendModeContext = 5;

    /// <summary>
    /// The context of a signed destination offset after the first placement.
    /// </summary>
    private const int PositionOffsetContext = 6;

    /// <summary>
    /// The context of the number of placements of a source rectangle minus one.
    /// </summary>
    private const int RepetitionCountContext = 7;

    /// <summary>
    /// The context of the extra-channel index of a blend weight.
    /// </summary>
    private const int WeightChannelContext = 8;

    /// <summary>
    /// The context of the clamp flag of a weighted or multiplicative blend.
    /// </summary>
    private const int ClampContext = 9;

    /// <summary>
    /// The side of the naturally aligned square blocks that seed screenshot-like areas.
    /// </summary>
    private const int PatchSide = 4;

    /// <summary>
    /// The largest absolute channel difference of two samples that have the same color.
    /// </summary>
    private const float SameColorTolerance = 1e-4F;

    /// <summary>
    /// The minimum number of equal block corners in a 3x3 block neighborhood, the center included, for a seed block.
    /// </summary>
    private const int MinimumSameCorners = 8;

    /// <summary>
    /// The weighted color distance limit of the background flood fill.
    /// </summary>
    private const float SimilarThreshold = .8F;

    /// <summary>
    /// The largest Manhattan distance from a flood-fill source pixel to a background pixel that it reaches.
    /// </summary>
    private const int DistanceLimit = 50;

    /// <summary>
    /// The weighted color distance limit between all background pixels that border one connected component.
    /// </summary>
    private const float VerySimilarThreshold = .03F;

    /// <summary>
    /// The weighted color distance limit of the background check near a connected component.
    /// </summary>
    private const float HasSimilarThreshold = .03F;

    /// <summary>
    /// The margin around a connected component that must contain a pixel similar to the background.
    /// </summary>
    private const int HasSimilarRadius = 2;

    /// <summary>
    /// The smallest quantized absolute sample that makes a candidate visible enough to keep.
    /// </summary>
    private const int MinimumPeak = 2;

    /// <summary>
    /// The minimum number of equal quantized candidates for a text-like patch.
    /// </summary>
    private const int MinimumOccurrences = 2;

    /// <summary>
    /// The minimum area of the largest kept text-like patch. Smaller dictionaries are discarded.
    /// </summary>
    private const int MinimumLargestPatchArea = 20;

    /// <summary>
    /// The growth factor of the reference frame size after a failed packing attempt.
    /// </summary>
    private const float BinPackingSlackness = 1.05F;

    /// <summary>
    /// The three planes of the packed reference frame.
    /// </summary>
    private readonly Buffer2D<float>[] referenceColors;

    /// <summary>
    /// The source rectangles in the reference frame, in dictionary order.
    /// </summary>
    private readonly IMemoryOwner<Rectangle> sources;

    /// <summary>
    /// The destination placements, grouped by source in dictionary order.
    /// </summary>
    private readonly IMemoryOwner<Placement> placements;

    /// <summary>
    /// The blend records, one color record and one record for each extra channel per placement.
    /// </summary>
    private readonly IMemoryOwner<Blending> blendings;

    /// <summary>
    /// The number of valid source rectangles.
    /// </summary>
    private readonly int sourceCount;

    /// <summary>
    /// The number of valid placements.
    /// </summary>
    private readonly int placementCount;

    /// <summary>
    /// The number of blend records of each placement.
    /// </summary>
    private readonly int blendingStride;

    /// <summary>
    /// The color channels of the patch frame: Y, X and B minus Y for a lossy XYB frame, or the color samples of a lossless frame.
    /// <see cref="QuantizeXyb"/> or <see cref="QuantizeLossless"/> allocates them. Only the first <see cref="quantizedChannelCount"/>
    /// entries are valid. This instance owns these entries.
    /// </summary>
    private InlineArray3<JxlModularChannel> quantizedChannels;

    /// <summary>
    /// The number of allocated <see cref="quantizedChannels"/>: 3 for a lossy XYB patch frame, and 1 or 3 for a lossless patch frame.
    /// Before the quantization, the number is 0. After a failed allocation, the number can be smaller than the channel count.
    /// </summary>
    private int quantizedChannelCount;

    /// <summary>
    /// The F16 LF dequantization factors of the lossy XYB patch frame, in X, Y, B order.
    /// </summary>
    private InlineArray3<ushort> lfFactors;

    /// <summary>
    /// The number of valid <see cref="lfFactors"/>: 3 for a lossy XYB patch frame, 0 for a lossless patch frame.
    /// </summary>
    private int lfFactorCount;

    /// <summary>
    /// Indicates whether this instance disposed the owned buffers.
    /// </summary>
    private bool isDisposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="JxlPatchDictionaryEncoder"/> class and takes ownership of the buffers.
    /// </summary>
    /// <param name="referenceColors">The three packed reference planes.</param>
    /// <param name="sources">The source rectangles.</param>
    /// <param name="sourceCount">The number of valid source rectangles.</param>
    /// <param name="placements">The placements, grouped by source.</param>
    /// <param name="placementCount">The number of valid placements.</param>
    /// <param name="blendings">The blend records of all placements.</param>
    /// <param name="blendingStride">The number of blend records of each placement.</param>
    private JxlPatchDictionaryEncoder(
        Buffer2D<float>[] referenceColors,
        IMemoryOwner<Rectangle> sources,
        int sourceCount,
        IMemoryOwner<Placement> placements,
        int placementCount,
        IMemoryOwner<Blending> blendings,
        int blendingStride)
    {
        this.referenceColors = referenceColors;
        this.sources = sources;
        this.sourceCount = sourceCount;
        this.placements = placements;
        this.placementCount = placementCount;
        this.blendings = blendings;
        this.blendingStride = blendingStride;

        // One source count value, six values for each source rectangle and two positions for each placement.
        // Each blend record adds its mode, and its weight channel and clamp flag when the mode uses them.
        int tokenCount = 1 + (6 * sourceCount);
        bool chooseAlpha = blendingStride > 2;
        foreach (Blending blending in blendings.Memory.Span[..(placementCount * blendingStride)])
        {
            tokenCount += 1 + (UsesAlpha(blending.Mode) && chooseAlpha ? 1 : 0) + (UsesClamp(blending.Mode) ? 1 : 0);
        }

        this.TokenCount = tokenCount + (2 * placementCount);
    }

    /// <summary>
    /// Gets the size of the packed reference frame.
    /// </summary>
    public Size ReferenceSize => this.referenceColors[0].Size;

    /// <summary>
    /// Gets the X, Y and B planes of the packed reference frame before the frame writer encodes it.
    /// </summary>
    public ReadOnlySpan<Buffer2D<float>> ReferenceColors => this.referenceColors;

    /// <summary>
    /// Gets the number of entropy values that <see cref="GetTokens"/> writes.
    /// </summary>
    public int TokenCount { get; }

    /// <summary>
    /// Gets the color channels of the patch frame, with the size <see cref="ReferenceSize"/>: Y, X and B minus Y for a lossy XYB
    /// frame, or the color samples of a lossless frame. <see cref="QuantizeXyb"/> or <see cref="QuantizeLossless"/> fills them. This
    /// instance owns them.
    /// </summary>
    public ReadOnlySpan<JxlModularChannel> QuantizedChannels => ((ReadOnlySpan<JxlModularChannel>)this.quantizedChannels)[..this.quantizedChannelCount];

    /// <summary>
    /// Gets the three F16 LF dequantization factors of a lossy XYB patch frame, in X, Y, B order, or no factors for a lossless patch
    /// frame. <see cref="QuantizeXyb"/> sets them.
    /// </summary>
    public ReadOnlySpan<ushort> LfFactors => ((ReadOnlySpan<ushort>)this.lfFactors)[..this.lfFactorCount];

    /// <summary>
    /// Gets a value indicating whether the search should run for the selected frame encoding and effort.
    /// </summary>
    /// <param name="modular">Whether the frame uses modular encoding.</param>
    /// <param name="effort">The encoder effort from 1 to 10.</param>
    /// <param name="bitsPerSample">The image bit depth.</param>
    /// <returns><see langword="true"/> when libjxl runs the patch search for these settings.</returns>
    /// <remarks>
    /// libjxl searches modular frames at effort 5 and higher with at most 16 bits per sample,
    /// and VarDCT frames at effort 7 and higher. Neither mode searches in streaming encoding.
    /// </remarks>
    public static bool IsEnabled(bool modular, int effort, int bitsPerSample) => modular ? effort >= 5 && bitsPerSample <= 16 : effort >= 7;

    /// <summary>
    /// Searches the frame for patches and dots and packs the result into one reference frame.
    /// </summary>
    /// <param name="colors">The X, Y and B planes of the frame, or three color planes when <paramref name="isXyb"/> is false.</param>
    /// <param name="size">The frame size. Plane rows can be longer.</param>
    /// <param name="isXyb">Whether the planes hold XYB samples. This selects the quantization and distance weights.</param>
    /// <param name="findDots">Whether the dot detector runs when the text-like search keeps no patch. See <see cref="JxlDotDetector.IsEnabled"/>.</param>
    /// <param name="extraChannelCount">The number of extra channels of the image.</param>
    /// <param name="allocator">The allocator for all buffers.</param>
    /// <param name="cancellationToken">The token checked between rows.</param>
    /// <returns>The dictionary, or <see langword="null"/> when the frame has no patch.</returns>
    public static JxlPatchDictionaryEncoder? Find(
        ReadOnlySpan<Buffer2D<float>> colors,
        Size size,
        bool isXyb,
        bool findDots,
        int extraChannelCount,
        MemoryAllocator allocator,
        CancellationToken cancellationToken)
    {
        using Candidates candidates = new(allocator);
        FindTextPatches(colors, size, isXyb, candidates, allocator, cancellationToken);
        if (candidates.Count > 0)
        {
            using IMemoryOwner<int> orderOwner = allocator.Allocate<int>(candidates.Count);
            using IMemoryOwner<PatchGroup> groupOwner = allocator.Allocate<PatchGroup>(candidates.Count);
            Span<int> order = orderOwner.Memory.Span[..candidates.Count];
            Span<PatchGroup> groups = groupOwner.Memory.Span[..candidates.Count];
            int groupCount = GroupRepeatedPatches(candidates, order, groups);
            if (groupCount > 0)
            {
                return Pack(candidates, order, groups[..groupCount], extraChannelCount, allocator);
            }

            candidates.Clear();
        }

        // libjxl does not combine dots and text-like patches. Dots run only when no text-like patch was kept.
        if (!findDots)
        {
            return null;
        }

        JxlDotDetector.Find(colors, size, candidates, allocator, cancellationToken);
        if (candidates.Count == 0)
        {
            return null;
        }

        // Each dot is its own patch with one placement. Dots are not merged.
        using IMemoryOwner<int> dotOrderOwner = allocator.Allocate<int>(candidates.Count);
        using IMemoryOwner<PatchGroup> dotGroupOwner = allocator.Allocate<PatchGroup>(candidates.Count);
        Span<int> dotOrder = dotOrderOwner.Memory.Span[..candidates.Count];
        Span<PatchGroup> dotGroups = dotGroupOwner.Memory.Span[..candidates.Count];
        for (int i = 0; i < dotOrder.Length; i++)
        {
            Rectangle bounds = candidates.GetBounds(i);
            dotOrder[i] = i;
            dotGroups[i] = new PatchGroup(i, 1, bounds.Width * bounds.Height);
        }

        return Pack(candidates, dotOrder, dotGroups, extraChannelCount, allocator);
    }

    /// <summary>
    /// Makes sure that a pooled buffer holds at least <paramref name="required"/> elements and keeps its first elements.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="allocator">The allocator of the larger buffer.</param>
    /// <param name="owner">The buffer. A larger buffer replaces it, and the old buffer is disposed.</param>
    /// <param name="count">The number of leading elements to keep.</param>
    /// <param name="required">The required capacity.</param>
    /// <remarks>
    /// The capacity at least doubles. The search lists grow with image content, so this keeps the total copy work linear.
    /// </remarks>
    public static void EnsureCapacity<T>(MemoryAllocator allocator, ref IMemoryOwner<T> owner, int count, int required)
        where T : struct
    {
        int capacity = owner.Memory.Length;
        if (required <= capacity)
        {
            return;
        }

        IMemoryOwner<T> larger = allocator.Allocate<T>(Math.Max(required, (int)Math.Min(2L * capacity, Array.MaxLength)));
        owner.Memory.Span[..count].CopyTo(larger.Memory.Span);
        owner.Dispose();
        owner = larger;
    }

    /// <summary>
    /// Writes the patch dictionary entropy values in stream order.
    /// </summary>
    /// <param name="values">The destination for <see cref="TokenCount"/> unsigned values.</param>
    /// <param name="contexts">The destination for the context of each value.</param>
    /// <remarks>
    /// The order follows ISO/IEC 18181-1, Section C.4.5: the source count, then for each source its slot, origin, size and
    /// placement count, then for each placement its position or signed offset and its blend records.
    /// </remarks>
    public void GetTokens(Span<uint> values, Span<uint> contexts)
    {
        ReadOnlySpan<Rectangle> sourceValues = this.sources.Memory.Span[..this.sourceCount];
        ReadOnlySpan<Placement> placementValues = this.placements.Memory.Span[..this.placementCount];
        ReadOnlySpan<Blending> blendingValues = this.blendings.Memory.Span[..(this.placementCount * this.blendingStride)];
        bool chooseAlpha = this.blendingStride > 2;
        int index = 0;
        int blendingIndex = 0;

        values[index] = (uint)this.sourceCount;
        contexts[index++] = ReferenceCountContext;

        // Placements are grouped by source in dictionary order, so each source owns one consecutive placement run.
        for (int placementIndex = 0; placementIndex < placementValues.Length;)
        {
            int source = placementValues[placementIndex].Source;
            int end = placementIndex + 1;
            while (end < placementValues.Length && placementValues[end].Source == source)
            {
                end++;
            }

            Rectangle rectangle = sourceValues[source];
            Append(values, contexts, ref index, ReferenceFrameContext, ReferenceSlot);
            Append(values, contexts, ref index, SourcePositionContext, (uint)rectangle.X);
            Append(values, contexts, ref index, SourcePositionContext, (uint)rectangle.Y);
            Append(values, contexts, ref index, PatchSizeContext, (uint)(rectangle.Width - 1));
            Append(values, contexts, ref index, PatchSizeContext, (uint)(rectangle.Height - 1));
            Append(values, contexts, ref index, RepetitionCountContext, (uint)(end - placementIndex - 1));
            for (int i = placementIndex; i < end; i++)
            {
                Point position = placementValues[i].Position;
                if (i == placementIndex)
                {
                    Append(values, contexts, ref index, DestinationPositionContext, (uint)position.X);
                    Append(values, contexts, ref index, DestinationPositionContext, (uint)position.Y);
                }
                else
                {
                    Point previous = placementValues[i - 1].Position;
                    Append(values, contexts, ref index, PositionOffsetContext, JxlSignedPacking.PackSigned(position.X - previous.X));
                    Append(values, contexts, ref index, PositionOffsetContext, JxlSignedPacking.PackSigned(position.Y - previous.Y));
                }

                for (int k = 0; k < this.blendingStride; k++, blendingIndex++)
                {
                    Blending blending = blendingValues[blendingIndex];
                    Append(values, contexts, ref index, BlendModeContext, (uint)blending.Mode);
                    if (UsesAlpha(blending.Mode) && chooseAlpha)
                    {
                        Append(values, contexts, ref index, WeightChannelContext, blending.AlphaChannel);
                    }

                    if (UsesClamp(blending.Mode))
                    {
                        Append(values, contexts, ref index, ClampContext, blending.Clamp ? 1U : 0U);
                    }
                }
            }

            placementIndex = end;
        }
    }

    /// <summary>
    /// Quantizes the reference planes for the lossy XYB patch frame. Then replaces each plane with the samples that the decoder
    /// reconstructs from the quantized values.
    /// </summary>
    /// <param name="distance">The perceptual distance of the image, from 0.05 to 25.</param>
    /// <param name="bitsPerSample">The image bit depth. Above 22 bits, X and Y use double-precision products, as in libjxl.</param>
    /// <param name="allocator">The allocator of <see cref="QuantizedChannels"/>.</param>
    /// <remarks>
    /// <para>
    /// libjxl encodes the patch frame as a modular frame with the XYB color transform. It scales X by 65536 / (1 + 23d), and Y and B
    /// by 4096 / (1 + 14d), where d is the distance. The LF-global section stores the reciprocal of each scale times 128 as an F16 value.
    /// The libjxl F16 writer truncates the mantissa, so the decoder step is not the reciprocal of the encoder scale. libjxl reads the
    /// F16 values back before it quantizes, so the quantization also uses the decoder steps.
    /// </para>
    /// <para>
    /// X and Y round half away from zero. B adds a positive half in double precision, then loses the quantized Y. The decoder multiplies
    /// X and Y by their steps, and the sum of B minus Y and Y by the B step. The quantized values have fewer than 24 bits, so each
    /// integer converts to float exactly. Thus the single-precision product here equals the double-precision product that the decoder
    /// uses at 23 bits and more.
    /// </para>
    /// </remarks>
    public void QuantizeXyb(float distance, int bitsPerSample, MemoryAllocator allocator)
    {
        // Every sample of the reference frame is written below, so the channels need no clean allocation.
        Size size = this.ReferenceSize;
        Span<JxlModularChannel> channels = this.AllocateChannels(3, allocator);
        Span<ushort> lfFactors = this.lfFactors;
        this.lfFactorCount = 3;
        InlineArray3<float> steps = default;
        InlineArray3<float> scales = default;
        for (int c = 0; c < 3; c++)
        {
            float scale = c == 0 ? 65536F * (1F / (1F + (23F * distance))) : 4096F * (1F / (1F + (14F * distance)));

            // Clearing the 13 low mantissa bits keeps the bits that the libjxl F16 writer keeps. For every distance from 0.05 to 25,
            // the cleared value is a normal F16 number, so the F16 conversion is exact.
            float stored = BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits((1F / scale) * 128F) & 0xFFFFE000U);
            lfFactors[c] = HalfTypeHelper.Pack(stored);
            steps[c] = HalfTypeHelper.Unpack(lfFactors[c]) * (1F / 128F);
            scales[c] = 1F / steps[c];
        }

        // The modular channels are in Y, X, B order. libjxl selects the double-precision X and Y products by the image bit depth.
        bool accurate = bitsPerSample > 22;
        JxlSampleConverter.ScaledIntegerEncodingOperator encodeX = new(scales[0], true);
        JxlSampleConverter.ScaledIntegerEncodingOperator encodeY = new(scales[1], true);
        JxlSampleConverter.AccurateScaledIntegerEncodingOperator accurateX = new(scales[0], true);
        JxlSampleConverter.AccurateScaledIntegerEncodingOperator accurateY = new(scales[1], true);
        JxlSampleConverter.AccurateScaledIntegerEncodingOperator encodeB = new(scales[2], false);
        for (int row = 0; row < size.Height; row++)
        {
            Span<float> sampleX = this.referenceColors[0].DangerousGetRowSpan(row)[..size.Width];
            Span<float> sampleY = this.referenceColors[1].DangerousGetRowSpan(row)[..size.Width];
            Span<float> sampleB = this.referenceColors[2].DangerousGetRowSpan(row)[..size.Width];
            Span<int> rowY = channels[0].GetRow<int>(row);
            Span<int> rowX = channels[1].GetRow<int>(row);
            Span<int> rowB = channels[2].GetRow<int>(row);
            if (accurate)
            {
                JxlSampleConverter.Encode(sampleX, rowX, accurateX);
                JxlSampleConverter.Encode(sampleY, rowY, accurateY);
            }
            else
            {
                JxlSampleConverter.Encode(sampleX, rowX, encodeX);
                JxlSampleConverter.Encode(sampleY, rowY, encodeY);
            }

            JxlSampleConverter.Encode(sampleB, rowB, encodeB);

            // The decoder adds the stored Y back to B minus Y, so it converts the quantized B. Convert B before the Y is removed.
            TensorPrimitives.ConvertChecked<int, float>(rowX, sampleX);
            TensorPrimitives.Multiply(sampleX, steps[0], sampleX);
            TensorPrimitives.ConvertChecked<int, float>(rowY, sampleY);
            TensorPrimitives.Multiply(sampleY, steps[1], sampleY);
            TensorPrimitives.ConvertChecked<int, float>(rowB, sampleB);
            TensorPrimitives.Multiply(sampleB, steps[2], sampleB);
            TensorPrimitives.Subtract<int>(rowB, rowY, rowB);
        }
    }

    /// <summary>
    /// Converts the reference planes to the modular channels of the lossless patch frame.
    /// </summary>
    /// <param name="channelCount">The number of color channels of the image: 1 for gray, 3 otherwise. Gray uses the first plane.</param>
    /// <param name="bitDepth">The image bit depth, with at most 16 bits per sample.</param>
    /// <param name="allocator">The allocator of <see cref="QuantizedChannels"/>.</param>
    /// <remarks>
    /// The reference samples are copies of integer frame samples, so each converts back to its integer code exactly.
    /// Thus the decoder reconstructs the reference planes unchanged. As a result, <see cref="Apply"/> can use the reference planes directly.
    /// </remarks>
    public void QuantizeLossless(int channelCount, JxlBitDepth bitDepth, MemoryAllocator allocator)
    {
        Size size = this.ReferenceSize;
        Span<JxlModularChannel> channels = this.AllocateChannels(channelCount, allocator);
        for (int c = 0; c < channels.Length; c++)
        {
            for (int row = 0; row < size.Height; row++)
            {
                JxlSampleConverter.EncodeUnclamped(this.referenceColors[c].DangerousGetRowSpan(row)[..size.Width], channels[c].GetRow<int>(row), bitDepth);
            }
        }
    }

    /// <summary>
    /// Adds the patch content to a reconstructed frame, or removes the patch content from a source frame.
    /// The decoder adds the content after the restoration filters. The encoder removes the content before it codes the frame.
    /// </summary>
    /// <param name="colors">The frame planes to change: three XYB planes, or the color planes of the image.</param>
    /// <param name="remove">
    /// <see langword="true"/> removes the patch content before the encoder codes the frame. <see langword="false"/> adds the patch
    /// content to a reconstructed frame.
    /// </param>
    /// <remarks>
    /// <para>
    /// The reference samples are the samples that the decoder sees. For a lossy patch frame, call <see cref="QuantizeXyb"/> first.
    /// Additive placements add or subtract the reference samples. Placements with the <c>Replace</c> mode copy the reference samples.
    /// When <paramref name="remove"/> is <see langword="true"/>, these placements clear the samples. Placements without a color blend
    /// leave the samples unchanged. This method reads only the color record of each placement, as libjxl does.
    /// </para>
    /// <para>
    /// This method applies the placements in dictionary order, as the decoder does. libjxl removes placements that overlap in row
    /// order. Thus, when <paramref name="remove"/> is <see langword="true"/>, the float result of additive placements that overlap
    /// can differ from libjxl in the last bit.
    /// </para>
    /// </remarks>
    public void Apply(ReadOnlySpan<Buffer2D<float>> colors, bool remove)
    {
        ReadOnlySpan<Buffer2D<float>> reference = this.referenceColors;
        ReadOnlySpan<Rectangle> sourceValues = this.sources.Memory.Span[..this.sourceCount];
        ReadOnlySpan<Placement> placementValues = this.placements.Memory.Span[..this.placementCount];
        ReadOnlySpan<Blending> blendingValues = this.blendings.Memory.Span[..(this.placementCount * this.blendingStride)];
        for (int i = 0; i < placementValues.Length; i++)
        {
            BlendMode mode = blendingValues[i * this.blendingStride].Mode;
            if (mode == BlendMode.None)
            {
                continue;
            }

            Placement placement = placementValues[i];
            Rectangle source = sourceValues[placement.Source];
            for (int c = 0; c < colors.Length; c++)
            {
                for (int y = 0; y < source.Height; y++)
                {
                    Span<float> destination = colors[c].DangerousGetRowSpan(placement.Position.Y + y).Slice(placement.Position.X, source.Width);
                    ReadOnlySpan<float> patch = reference[c].DangerousGetRowSpan(source.Y + y).Slice(source.X, source.Width);

                    // The shared tensor operators process Vector512, Vector256 and Vector128 blocks and a scalar tail. Each lane
                    // computes the scalar sum or difference of one sample, so the result equals the scalar loop.
                    if (mode == BlendMode.Add)
                    {
                        if (remove)
                        {
                            TensorPrimitives.Subtract(destination, patch, destination);
                        }
                        else
                        {
                            TensorPrimitives.Add(destination, patch, destination);
                        }
                    }
                    else if (remove)
                    {
                        destination.Clear();
                    }
                    else
                    {
                        patch.CopyTo(destination);
                    }
                }
            }
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (this.isDisposed)
        {
            return;
        }

        foreach (Buffer2D<float> plane in this.referenceColors)
        {
            plane.Dispose();
        }

        // The channels exist only after the quantization of the patch frame.
        foreach (JxlModularChannel channel in this.QuantizedChannels)
        {
            channel.Dispose();
        }

        this.blendings.Dispose();
        this.placements.Dispose();
        this.sources.Dispose();
        this.isDisposed = true;
    }

    /// <summary>
    /// Allocates the color channels of the patch frame with the reference size. The caller writes every sample.
    /// </summary>
    /// <param name="channelCount">The number of channels.</param>
    /// <param name="allocator">The allocator of the channels.</param>
    /// <returns>The channels, which this instance owns.</returns>
    /// <remarks>
    /// This method counts each channel as soon as the channel exists. Thus, if an allocation fails, <see cref="Dispose"/> disposes
    /// the channels that this method allocated before the failure.
    /// </remarks>
    private Span<JxlModularChannel> AllocateChannels(int channelCount, MemoryAllocator allocator)
    {
        Span<JxlModularChannel> channels = this.quantizedChannels;
        JxlModularChannelLayout layout = new(this.ReferenceSize, 0, 0);
        while (this.quantizedChannelCount < channelCount)
        {
            channels[this.quantizedChannelCount] = JxlModularChannel.Allocate(allocator, layout, false, AllocationOptions.None);
            this.quantizedChannelCount++;
        }

        return channels[..channelCount];
    }

    /// <summary>
    /// Finds the text-like patch candidates of the frame.
    /// </summary>
    /// <param name="colors">The three frame planes.</param>
    /// <param name="size">The frame size.</param>
    /// <param name="isXyb">Whether the planes hold XYB samples.</param>
    /// <param name="candidates">The destination of each kept connected component.</param>
    /// <param name="allocator">The allocator for the search planes and lists.</param>
    /// <param name="cancellationToken">The token checked between rows.</param>
    /// <remarks>
    /// The flood fill and the component search are serial: each step depends on the queue or stack contents of the
    /// previous step, so they use scalar code. The seed blocks and the background check near a component scan rows in vector lanes.
    /// </remarks>
    private static void FindTextPatches(
        ReadOnlySpan<Buffer2D<float>> colors,
        Size size,
        bool isXyb,
        Candidates candidates,
        MemoryAllocator allocator,
        CancellationToken cancellationToken)
    {
        int width = size.Width;
        int height = size.Height;
        int blockColumns = width / PatchSide;
        int blockRows = height / PatchSide;

        // A seed needs a complete ring of blocks around it. Without a seed libjxl keeps no text-like patch.
        if (blockColumns < 3 || blockRows < 3)
        {
            return;
        }

        // XYB channels have very different ranges, so they use separate quantization steps and distance weights.
        Vector3 dequantization = isXyb ? new Vector3(.01615F, .08875F, .1922F) : new Vector3(20F / 255, 22F / 255, 20F / 255);
        Vector3 weights = isXyb ? new Vector3(30F, 3F, 1F) : new Vector3((float)(.017 * 255), (float)(.02 * 255), (float)(.017 * 255));

        // Stage 1: a seed block is a flat 4x4 block whose block-corner neighborhood mostly has the same color.
        // libjxl scans the block rows from 1 up to, but not including, blockRows - 2. Thus the last inner block row has no seed.
        // The block columns go up to blockColumns - 2, inclusive.
        using Buffer2D<byte> seeds = allocator.Allocate2D<byte>(blockColumns, blockRows, AllocationOptions.Clean);
        int seedCount = 0;
        for (int blockY = 1; blockY < blockRows - 2; blockY++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Span<byte> seedRow = seeds.DangerousGetRowSpan(blockY);
            for (int blockX = 1; blockX < blockColumns - 1; blockX++)
            {
                int x = blockX * PatchSide;
                int y = blockY * PatchSide;
                Vector3 baseColor = GetColor(colors, x, y);
                if (!IsFlatBlock(colors, x, y, baseColor))
                {
                    continue;
                }

                int sameCount = 0;
                for (int neighborY = y - PatchSide; neighborY <= y + PatchSide; neighborY += PatchSide)
                {
                    for (int neighborX = x - PatchSide; neighborX <= x + PatchSide; neighborX += PatchSide)
                    {
                        sameCount += IsSameColor(GetColor(colors, neighborX, neighborY), baseColor) ? 1 : 0;
                    }
                }

                if (sameCount < MinimumSameCorners)
                {
                    continue;
                }

                seedRow[blockX] = 1;
                seedCount++;
            }
        }

        if (seedCount == 0)
        {
            return;
        }

        // Stage 2: flood the background from each seed pixel. The background plane stores the source color of each reached
        // pixel in three stacked plane blocks: X rows, then Y rows, then B rows. Only reached pixels are read later.
        using Buffer2D<byte> backgroundMask = allocator.Allocate2D<byte>(width, height, AllocationOptions.Clean);
        using Buffer2D<float> background = allocator.Allocate2D<float>(width, 3 * height);

        // Each queue entry is two points: the reached pixel and its source pixel. The initial size follows libjxl.
        IMemoryOwner<Point> queueOwner = allocator.Allocate<Point>(4 * seedCount * PatchSide * PatchSide);
        try
        {
            Span<Point> queue = queueOwner.Memory.Span;
            int queueEnd = 0;
            for (int blockY = 1; blockY < blockRows - 1; blockY++)
            {
                Span<byte> seedRow = seeds.DangerousGetRowSpan(blockY);
                for (int blockX = 1; blockX < blockColumns - 1; blockX++)
                {
                    if (seedRow[blockX] == 0)
                    {
                        continue;
                    }

                    for (int y = blockY * PatchSide; y < (blockY + 1) * PatchSide; y++)
                    {
                        Span<byte> maskRow = backgroundMask.DangerousGetRowSpan(y);
                        for (int x = blockX * PatchSide; x < (blockX + 1) * PatchSide; x++)
                        {
                            Point point = new(x, y);
                            queue[queueEnd++] = point;
                            queue[queueEnd++] = point;
                            maskRow[x] = 1;
                        }
                    }
                }
            }

            int front = 0;
            while (front < queueEnd)
            {
                // One entry appends at most eight entries. Drop the consumed entries first, then grow the buffer.
                if (queueEnd + 16 > queue.Length)
                {
                    queue[front..queueEnd].CopyTo(queue);
                    queueEnd -= front;
                    front = 0;
                    EnsureCapacity(allocator, ref queueOwner, queueEnd, queueEnd + 16);
                    queue = queueOwner.Memory.Span;
                    cancellationToken.ThrowIfCancellationRequested();
                }

                Point current = queue[front];
                Point source = queue[front + 1];
                front += 2;
                Vector3 sourceColor = GetColor(colors, source.X, source.Y);
                background.DangerousGetRowSpan(current.Y)[current.X] = sourceColor.X;
                background.DangerousGetRowSpan(height + current.Y)[current.X] = sourceColor.Y;
                background.DangerousGetRowSpan((2 * height) + current.Y)[current.X] = sourceColor.Z;
                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int nextX = current.X + dx;
                        int nextY = current.Y + dy;
                        if ((uint)nextX >= (uint)width || (uint)nextY >= (uint)height)
                        {
                            continue;
                        }

                        ref byte mask = ref backgroundMask.DangerousGetRowSpan(nextY)[nextX];
                        if (mask != 0 || Math.Abs(nextX - source.X) + Math.Abs(nextY - source.Y) > DistanceLimit)
                        {
                            continue;
                        }

                        if (IsSimilar(sourceColor, GetColor(colors, nextX, nextY), weights, SimilarThreshold))
                        {
                            queue[queueEnd++] = new Point(nextX, nextY);
                            queue[queueEnd++] = source;
                            mask = 1;
                        }
                    }
                }
            }
        }
        finally
        {
            queueOwner.Dispose();
        }

        // The component stack grows with the largest component. A pixel can be pushed once by each neighbor.
        IMemoryOwner<Point> stackOwner = allocator.Allocate<Point>(1024);
        try
        {
            // Stage 3: each 8-connected component outside the background is a candidate when its bounding box is small,
            // all bordering background pixels have nearly the same color, and that color occurs near the component.
            // Candidate scratch holds the samples of one patch: 3 * 32 * 32 values, in channel, row and column order.
            using IMemoryOwner<float> sampleOwner = allocator.Allocate<float>(3 * MaximumPatchSize * MaximumPatchSize);
            using IMemoryOwner<sbyte> quantizedOwner = allocator.Allocate<sbyte>(3 * MaximumPatchSize * MaximumPatchSize);
            using Buffer2D<byte> visited = allocator.Allocate2D<byte>(width, height, AllocationOptions.Clean);
            for (int y = 0; y < height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReadOnlySpan<byte> maskRow = backgroundMask.DangerousGetRowSpan(y);
                ReadOnlySpan<byte> visitedRow = visited.DangerousGetRowSpan(y);
                for (int x = 0; x < width; x++)
                {
                    // Background runs are long in screenshot areas. The vectorized span search skips to the next
                    // foreground pixel. libjxl also starts a search at a visited pixel. That search keeps nothing.
                    int skip = maskRow[x..].IndexOf((byte)0);
                    if (skip < 0)
                    {
                        break;
                    }

                    x += skip;
                    if (visitedRow[x] != 0)
                    {
                        continue;
                    }

                    Span<Point> stack = stackOwner.Memory.Span;
                    stack[0] = new Point(x, y);
                    int stackCount = 1;
                    int minimumX = x;
                    int maximumX = x;
                    int minimumY = y;
                    int maximumY = y;
                    Point reference = default;
                    bool foundBorder = false;
                    bool allSimilar = true;
                    while (stackCount > 0)
                    {
                        Point current = stack[--stackCount];
                        ref byte visit = ref visited.DangerousGetRowSpan(current.Y)[current.X];
                        if (visit != 0)
                        {
                            continue;
                        }

                        visit = 1;
                        minimumX = Math.Min(minimumX, current.X);
                        maximumX = Math.Max(maximumX, current.X);
                        minimumY = Math.Min(minimumY, current.Y);
                        maximumY = Math.Max(maximumY, current.Y);

                        // A pixel pushes at most eight neighbors.
                        if (stackCount + 8 > stack.Length)
                        {
                            EnsureCapacity(allocator, ref stackOwner, stackCount, stackCount + 8);
                            stack = stackOwner.Memory.Span;
                        }

                        for (int dx = -1; dx <= 1; dx++)
                        {
                            for (int dy = -1; dy <= 1; dy++)
                            {
                                int nextX = current.X + dx;
                                int nextY = current.Y + dy;
                                if ((dx == 0 && dy == 0) || (uint)nextX >= (uint)width || (uint)nextY >= (uint)height)
                                {
                                    continue;
                                }

                                if (backgroundMask.DangerousGetRowSpan(nextY)[nextX] == 0)
                                {
                                    stack[stackCount++] = new Point(nextX, nextY);
                                }
                                else if (!foundBorder)
                                {
                                    reference = new Point(nextX, nextY);
                                    foundBorder = true;
                                }
                                else if (!IsSimilar(
                                    GetBackgroundColor(background, height, nextX, nextY),
                                    GetBackgroundColor(background, height, reference.X, reference.Y),
                                    weights,
                                    VerySimilarThreshold))
                                {
                                    allSimilar = false;
                                }
                            }
                        }
                    }

                    if (!foundBorder || !allSimilar || maximumX - minimumX >= MaximumPatchSize || maximumY - minimumY >= MaximumPatchSize)
                    {
                        continue;
                    }

                    Vector3 referenceColor = GetBackgroundColor(background, height, reference.X, reference.Y);
                    int windowLeft = Math.Max(minimumX - HasSimilarRadius, 0);
                    int windowRight = Math.Min(maximumX + HasSimilarRadius + 1, width);
                    int windowBottom = Math.Min(maximumY + HasSimilarRadius + 1, height);
                    bool hasSimilar = false;
                    for (int windowY = Math.Max(minimumY - HasSimilarRadius, 0); windowY < windowBottom && !hasSimilar; windowY++)
                    {
                        int windowWidth = windowRight - windowLeft;
                        hasSimilar = ContainsSimilarColor(
                            colors[0].DangerousGetRowSpan(windowY).Slice(windowLeft, windowWidth),
                            colors[1].DangerousGetRowSpan(windowY).Slice(windowLeft, windowWidth),
                            colors[2].DangerousGetRowSpan(windowY).Slice(windowLeft, windowWidth),
                            referenceColor,
                            weights,
                            HasSimilarThreshold);
                    }

                    if (!hasSimilar)
                    {
                        continue;
                    }

                    Rectangle bounds = new(minimumX, minimumY, maximumX - minimumX + 1, maximumY - minimumY + 1);
                    int area = bounds.Width * bounds.Height;
                    Span<float> samples = sampleOwner.Memory.Span[..(3 * area)];
                    Span<sbyte> quantized = quantizedOwner.Memory.Span[..(3 * area)];
                    if (QuantizePatch(colors, bounds, referenceColor, dequantization, samples, quantized))
                    {
                        candidates.Add(bounds, samples, quantized);
                    }
                }
            }
        }
        finally
        {
            stackOwner.Dispose();
        }
    }

    /// <summary>
    /// Stores the background-relative samples of one candidate and quantizes them.
    /// </summary>
    /// <param name="colors">The three frame planes.</param>
    /// <param name="bounds">The candidate bounding box.</param>
    /// <param name="referenceColor">The background color that the decoder adds the patch to.</param>
    /// <param name="dequantization">The quantization step of each channel.</param>
    /// <param name="samples">The destination of the samples minus the background, in channel, row and column order.</param>
    /// <param name="quantized">The destination of the truncated quantized samples, which identify equal patches.</param>
    /// <returns><see langword="true"/> when every quantized sample fits a signed byte and one sample reaches the visibility limit.</returns>
    /// <remarks>
    /// This runs once for each candidate on at most 32 * 32 * 3 samples, so it uses scalar code. The clamp, truncation and
    /// wrapping byte conversion follow libjxl.
    /// </remarks>
    private static bool QuantizePatch(
        ReadOnlySpan<Buffer2D<float>> colors,
        Rectangle bounds,
        Vector3 referenceColor,
        Vector3 dequantization,
        Span<float> samples,
        Span<sbyte> quantized)
    {
        int area = bounds.Width * bounds.Height;
        bool tooBig = false;
        bool tooSmall = true;
        for (int c = 0; c < 3; c++)
        {
            float reference = c == 0 ? referenceColor.X : c == 1 ? referenceColor.Y : referenceColor.Z;
            float step = c == 0 ? dequantization.X : c == 1 ? dequantization.Y : dequantization.Z;
            for (int y = 0; y < bounds.Height; y++)
            {
                ReadOnlySpan<float> row = colors[c].DangerousGetRowSpan(bounds.Y + y).Slice(bounds.X, bounds.Width);
                int offset = (c * area) + (y * bounds.Width);
                for (int x = 0; x < row.Length; x++)
                {
                    float value = row[x] - reference;
                    int level = (int)Math.Clamp(value / step, -32768F, 32767F);
                    sbyte wrapped = (sbyte)level;
                    samples[offset + x] = value;
                    quantized[offset + x] = wrapped;
                    tooBig |= level != wrapped;
                    tooSmall &= level < MinimumPeak && level > -MinimumPeak;
                }
            }
        }

        return !tooBig && !tooSmall;
    }

    /// <summary>
    /// Sorts the candidates by quantized content and keeps each run of candidates with equal content that occurs often enough.
    /// </summary>
    /// <param name="candidates">The text-like candidates.</param>
    /// <param name="order">The destination of the sorted candidate indices.</param>
    /// <param name="groups">The destination of the kept runs.</param>
    /// <returns>The number of kept runs, or zero when the largest kept patch is too small.</returns>
    /// <remarks>
    /// The first candidate of a run supplies the reference samples, and every candidate of the run supplies one placement.
    /// The sort orders candidates with equal content by their top-left position, X first. libjxl orders the positions of equal
    /// patches in the same way.
    /// </remarks>
    private static int GroupRepeatedPatches(Candidates candidates, Span<int> order, Span<PatchGroup> groups)
    {
        for (int i = 0; i < order.Length; i++)
        {
            order[i] = i;
        }

        order.Sort(new CandidateComparer(candidates));
        int groupCount = 0;
        int largestArea = 0;
        for (int start = 0; start < order.Length;)
        {
            int end = start + 1;
            while (end < order.Length && candidates.HasSamePatch(order[start], order[end]))
            {
                end++;
            }

            if (end - start >= MinimumOccurrences)
            {
                Rectangle bounds = candidates.GetBounds(order[start]);
                int area = bounds.Width * bounds.Height;
                groups[groupCount++] = new PatchGroup(start, end - start, area);
                largestArea = Math.Max(largestArea, area);
            }

            start = end;
        }

        return largestArea < MinimumLargestPatchArea ? 0 : groupCount;
    }

    /// <summary>
    /// Packs the patches into the smallest reference frame that the libjxl first-fit search finds and builds the dictionary.
    /// </summary>
    /// <param name="candidates">The candidate samples and positions.</param>
    /// <param name="order">The candidate indices that the groups refer to.</param>
    /// <param name="groups">The patches. Each group is one source rectangle with one placement for each member.</param>
    /// <param name="extraChannelCount">The number of extra channels of the image.</param>
    /// <param name="allocator">The allocator for the dictionary buffers.</param>
    /// <returns>The complete dictionary.</returns>
    private static JxlPatchDictionaryEncoder Pack(
        Candidates candidates,
        ReadOnlySpan<int> order,
        Span<PatchGroup> groups,
        int extraChannelCount,
        MemoryAllocator allocator)
    {
        // Large patches are placed first. Ties keep the group order, which libjxl leaves to its unstable sort.
        groups.Sort(default(PatchGroupComparer));
        int maximumWidth = 0;
        int maximumHeight = 0;
        long totalArea = 0;
        int placementCount = 0;
        foreach (PatchGroup group in groups)
        {
            Rectangle bounds = candidates.GetBounds(order[group.Start]);
            maximumWidth = Math.Max(maximumWidth, bounds.Width);
            maximumHeight = Math.Max(maximumHeight, bounds.Height);
            totalArea += group.Area;
            placementCount += group.Length;
        }

        // The first size is the larger of the largest patch side and the square root of the total area. Each failed
        // attempt grows both sides by 5% plus one sample. The float arithmetic and truncation follow libjxl.
        float root = (float)Math.Sqrt(totalArea);
        int referenceWidth = (int)Math.Max(maximumWidth, root);
        int referenceHeight = (int)Math.Max(maximumHeight, root);
        using IMemoryOwner<Point> originOwner = allocator.Allocate<Point>(groups.Length);
        Span<Point> origins = originOwner.Memory.Span[..groups.Length];
        int usedHeight;
        while (true)
        {
            referenceWidth = (int)((referenceWidth * BinPackingSlackness) + 1F);
            referenceHeight = (int)((referenceHeight * BinPackingSlackness) + 1F);
            if (TryPack(candidates, order, groups, origins, referenceWidth, referenceHeight, allocator, out usedHeight))
            {
                break;
            }
        }

        Buffer2D<float>[] referenceColors = new Buffer2D<float>[3];
        IMemoryOwner<Rectangle>? sources = null;
        IMemoryOwner<Placement>? placements = null;
        IMemoryOwner<Blending>? blendings = null;
        try
        {
            for (int c = 0; c < 3; c++)
            {
                referenceColors[c] = allocator.Allocate2D<float>(referenceWidth, usedHeight, AllocationOptions.Clean);
            }

            int blendingStride = extraChannelCount + 1;
            sources = allocator.Allocate<Rectangle>(groups.Length);
            placements = allocator.Allocate<Placement>(placementCount);
            blendings = allocator.Allocate<Blending>(placementCount * blendingStride);
            Span<Rectangle> sourceValues = sources.Memory.Span;
            Span<Placement> placementValues = placements.Memory.Span;
            Span<Blending> blendingValues = blendings.Memory.Span;
            int placementIndex = 0;
            for (int g = 0; g < groups.Length; g++)
            {
                PatchGroup group = groups[g];
                int representative = order[group.Start];
                Rectangle bounds = candidates.GetBounds(representative);
                Rectangle source = new(origins[g].X, origins[g].Y, bounds.Width, bounds.Height);
                sourceValues[g] = source;

                // Copy the unquantized samples of the representative. Each channel block is row-major.
                ReadOnlySpan<float> samples = candidates.GetSamples(representative);
                for (int c = 0; c < 3; c++)
                {
                    for (int y = 0; y < bounds.Height; y++)
                    {
                        samples.Slice((c * group.Area) + (y * bounds.Width), bounds.Width)
                            .CopyTo(referenceColors[c].DangerousGetRowSpan(source.Y + y).Slice(source.X, bounds.Width));
                    }
                }

                // libjxl adds the color patch and leaves every extra channel unchanged.
                for (int i = group.Start; i < group.Start + group.Length; i++)
                {
                    placementValues[placementIndex] = new Placement(g, candidates.GetBounds(order[i]).Location);
                    blendingValues[placementIndex * blendingStride] = new Blending(BlendMode.Add, 0, false);
                    for (int k = 1; k < blendingStride; k++)
                    {
                        blendingValues[(placementIndex * blendingStride) + k] = new Blending(BlendMode.None, 0, false);
                    }

                    placementIndex++;
                }
            }

            return new JxlPatchDictionaryEncoder(referenceColors, sources, groups.Length, placements, placementCount, blendings, blendingStride);
        }
        catch
        {
            foreach (Buffer2D<float>? plane in referenceColors)
            {
                plane?.Dispose();
            }

            blendings?.Dispose();
            placements?.Dispose();
            sources?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Tries to place every patch in a reference frame of the given size with the libjxl first-fit scan.
    /// </summary>
    /// <param name="candidates">The candidate bounds.</param>
    /// <param name="order">The candidate indices that the groups refer to.</param>
    /// <param name="groups">The patches in placement order.</param>
    /// <param name="origins">The destination of the origin of each patch.</param>
    /// <param name="width">The reference frame width.</param>
    /// <param name="height">The reference frame height.</param>
    /// <param name="allocator">The allocator for the occupancy plane.</param>
    /// <param name="usedHeight">The number of rows that contain a patch.</param>
    /// <returns><see langword="true"/> when every patch fits.</returns>
    /// <remarks>
    /// The scan tests each position row by row. After a failed position, x continues after the last occupied sample found
    /// in the last row of the window, or after the window when that row is free. That jump follows libjxl exactly.
    /// The row tests use the vectorized span search, and the marks use the vectorized span fill.
    /// </remarks>
    private static bool TryPack(
        Candidates candidates,
        ReadOnlySpan<int> order,
        ReadOnlySpan<PatchGroup> groups,
        Span<Point> origins,
        int width,
        int height,
        MemoryAllocator allocator,
        out int usedHeight)
    {
        using Buffer2D<byte> occupied = allocator.Allocate2D<byte>(width, height, AllocationOptions.Clean);
        usedHeight = 0;
        for (int g = 0; g < groups.Length; g++)
        {
            Rectangle bounds = candidates.GetBounds(order[groups[g].Start]);
            int patchWidth = bounds.Width;
            int patchHeight = bounds.Height;
            int x0 = 0;
            int y0 = 0;
            bool found = false;
            for (; y0 + patchHeight <= height; y0++)
            {
                for (x0 = 0; x0 + patchWidth <= width; x0++)
                {
                    bool hasOccupied = false;
                    int next = x0;
                    for (int y = y0; y < y0 + patchHeight; y++)
                    {
                        int index = occupied.DangerousGetRowSpan(y).Slice(x0, patchWidth).IndexOf((byte)1);
                        hasOccupied |= index >= 0;
                        next = index >= 0 ? x0 + index : x0 + patchWidth;
                    }

                    if (!hasOccupied)
                    {
                        found = true;
                        break;
                    }

                    x0 = next;
                }

                if (found)
                {
                    break;
                }
            }

            if (!found)
            {
                return false;
            }

            origins[g] = new Point(x0, y0);
            for (int y = y0; y < y0 + patchHeight; y++)
            {
                occupied.DangerousGetRowSpan(y).Slice(x0, patchWidth).Fill(1);
            }

            usedHeight = Math.Max(usedHeight, y0 + patchHeight);
        }

        return true;
    }

    /// <summary>
    /// Tests whether all 16 samples of a 4x4 block have the color of its first sample.
    /// </summary>
    /// <param name="colors">The three frame planes.</param>
    /// <param name="x">The block left column.</param>
    /// <param name="y">The block top row.</param>
    /// <param name="baseColor">The color of the first block sample.</param>
    /// <returns><see langword="true"/> when every channel difference is at most the same-color tolerance.</returns>
    private static bool IsFlatBlock(ReadOnlySpan<Buffer2D<float>> colors, int x, int y, Vector3 baseColor)
    {
        if (Vector128.IsHardwareAccelerated)
        {
            // One Vector128 holds the four columns of one block row. Twelve loads cover four rows of three channels.
            // Each lane applies the scalar test |base - sample| > tolerance, so any set lane rejects the block.
            Vector128<float> tolerance = Vector128.Create(SameColorTolerance);
            for (int c = 0; c < 3; c++)
            {
                Vector128<float> broadcast = Vector128.Create(c == 0 ? baseColor.X : c == 1 ? baseColor.Y : baseColor.Z);
                for (int row = y; row < y + PatchSide; row++)
                {
                    Vector128<float> samples = Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(colors[c].DangerousGetRowSpan(row)), (nuint)x);
                    if (Vector128.GreaterThanAny(Vector128.Abs(broadcast - samples), tolerance))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        for (int row = y; row < y + PatchSide; row++)
        {
            for (int column = x; column < x + PatchSide; column++)
            {
                if (!IsSameColor(GetColor(colors, column, row), baseColor))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Tests whether any pixel of one row segment is similar to a reference color.
    /// </summary>
    /// <param name="x">The X samples of the segment.</param>
    /// <param name="y">The Y samples of the segment.</param>
    /// <param name="b">The B samples of the segment.</param>
    /// <param name="reference">The reference color.</param>
    /// <param name="weights">The channel weights of the distance.</param>
    /// <param name="threshold">The largest similar distance.</param>
    /// <returns><see langword="true"/> when a pixel is within the threshold.</returns>
    private static bool ContainsSimilarColor(
        ReadOnlySpan<float> x,
        ReadOnlySpan<float> y,
        ReadOnlySpan<float> b,
        Vector3 reference,
        Vector3 weights,
        float threshold)
    {
        ref float xStart = ref MemoryMarshal.GetReference(x);
        ref float yStart = ref MemoryMarshal.GetReference(y);
        ref float bStart = ref MemoryMarshal.GetReference(b);
        int count = x.Length;
        int i = 0;

        // Each lane holds one pixel; the three planes give its X, Y and B samples. The distance is evaluated as
        // ((|dX| * wX) + (|dY| * wY)) + (|dB| * wB), the scalar order, so every lane equals the scalar test.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint vectorCount = (count - i).Vector512Count<float>();
            for (nuint block = 0; block < vectorCount; block++, i += Vector512<float>.Count)
            {
                Vector512<float> distance = (Vector512.Abs(Vector512.LoadUnsafe(ref xStart, (nuint)i) - Vector512.Create(reference.X)) * weights.X)
                    + (Vector512.Abs(Vector512.LoadUnsafe(ref yStart, (nuint)i) - Vector512.Create(reference.Y)) * weights.Y)
                    + (Vector512.Abs(Vector512.LoadUnsafe(ref bStart, (nuint)i) - Vector512.Create(reference.Z)) * weights.Z);

                if (Vector512.LessThanOrEqualAny(distance, Vector512.Create(threshold)))
                {
                    return true;
                }
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint vectorCount = (count - i).Vector256Count<float>();
            for (nuint block = 0; block < vectorCount; block++, i += Vector256<float>.Count)
            {
                Vector256<float> distance = (Vector256.Abs(Vector256.LoadUnsafe(ref xStart, (nuint)i) - Vector256.Create(reference.X)) * weights.X)
                    + (Vector256.Abs(Vector256.LoadUnsafe(ref yStart, (nuint)i) - Vector256.Create(reference.Y)) * weights.Y)
                    + (Vector256.Abs(Vector256.LoadUnsafe(ref bStart, (nuint)i) - Vector256.Create(reference.Z)) * weights.Z);

                if (Vector256.LessThanOrEqualAny(distance, Vector256.Create(threshold)))
                {
                    return true;
                }
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint vectorCount = (count - i).Vector128Count<float>();
            for (nuint block = 0; block < vectorCount; block++, i += Vector128<float>.Count)
            {
                Vector128<float> distance = (Vector128.Abs(Vector128.LoadUnsafe(ref xStart, (nuint)i) - Vector128.Create(reference.X)) * weights.X)
                    + (Vector128.Abs(Vector128.LoadUnsafe(ref yStart, (nuint)i) - Vector128.Create(reference.Y)) * weights.Y)
                    + (Vector128.Abs(Vector128.LoadUnsafe(ref bStart, (nuint)i) - Vector128.Create(reference.Z)) * weights.Z);

                if (Vector128.LessThanOrEqualAny(distance, Vector128.Create(threshold)))
                {
                    return true;
                }
            }
        }

        // The scalar tail handles the remaining pixels with the same equation.
        for (; i < count; i++)
        {
            if (IsSimilar(reference, new Vector3(x[i], y[i], b[i]), weights, threshold))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Tests whether two colors are within a weighted Manhattan distance.
    /// </summary>
    /// <param name="first">The first color.</param>
    /// <param name="second">The second color.</param>
    /// <param name="weights">The channel weights.</param>
    /// <param name="threshold">The largest similar distance.</param>
    /// <returns><see langword="true"/> when the weighted distance is at most the threshold.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsSimilar(Vector3 first, Vector3 second, Vector3 weights, float threshold)
        => (MathF.Abs(first.X - second.X) * weights.X) + (MathF.Abs(first.Y - second.Y) * weights.Y) + (MathF.Abs(first.Z - second.Z) * weights.Z) <= threshold;

    /// <summary>
    /// Tests whether two colors are equal within the same-color tolerance in each channel.
    /// </summary>
    /// <param name="first">The first color.</param>
    /// <param name="second">The second color.</param>
    /// <returns><see langword="true"/> when no channel difference exceeds the tolerance.</returns>
    /// <remarks>The negated greater-than tests follow libjxl: a NaN difference does not reject the color.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsSameColor(Vector3 first, Vector3 second)
        => !(MathF.Abs(first.X - second.X) > SameColorTolerance)
        && !(MathF.Abs(first.Y - second.Y) > SameColorTolerance)
        && !(MathF.Abs(first.Z - second.Z) > SameColorTolerance);

    /// <summary>
    /// Reads the three channels of one frame pixel.
    /// </summary>
    /// <param name="planes">The three frame planes.</param>
    /// <param name="x">The column.</param>
    /// <param name="y">The row.</param>
    /// <returns>The X, Y and B samples.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector3 GetColor(ReadOnlySpan<Buffer2D<float>> planes, int x, int y)
        => new(planes[0].DangerousGetRowSpan(y)[x], planes[1].DangerousGetRowSpan(y)[x], planes[2].DangerousGetRowSpan(y)[x]);

    /// <summary>
    /// Reads the three channels of one background pixel from the stacked background plane.
    /// </summary>
    /// <param name="background">The plane with X rows, then Y rows, then B rows.</param>
    /// <param name="height">The frame height.</param>
    /// <param name="x">The column.</param>
    /// <param name="y">The row.</param>
    /// <returns>The X, Y and B samples.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector3 GetBackgroundColor(Buffer2D<float> background, int height, int x, int y)
        => new(background.DangerousGetRowSpan(y)[x], background.DangerousGetRowSpan(height + y)[x], background.DangerousGetRowSpan((2 * height) + y)[x]);

    /// <summary>
    /// Appends one entropy value and its context.
    /// </summary>
    /// <param name="values">The value destination.</param>
    /// <param name="contexts">The context destination.</param>
    /// <param name="index">The next destination index, advanced by one.</param>
    /// <param name="context">The value context.</param>
    /// <param name="value">The unsigned value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Append(Span<uint> values, Span<uint> contexts, ref int index, int context, uint value)
    {
        values[index] = value;
        contexts[index++] = (uint)context;
    }

    /// <summary>
    /// Gets a value indicating whether a blend mode reads a weight channel.
    /// </summary>
    /// <param name="mode">The blend mode.</param>
    /// <returns><see langword="true"/> for the four alpha blend modes.</returns>
    private static bool UsesAlpha(BlendMode mode) => mode >= BlendMode.BlendAbove;

    /// <summary>
    /// Gets a value indicating whether a blend mode has a clamp flag.
    /// </summary>
    /// <param name="mode">The blend mode.</param>
    /// <returns><see langword="true"/> for multiplication and the four alpha blend modes.</returns>
    private static bool UsesClamp(BlendMode mode) => mode >= BlendMode.Multiply;

    /// <summary>
    /// Associates one destination position with its source rectangle.
    /// </summary>
    private readonly struct Placement
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="Placement"/> struct.
        /// </summary>
        /// <param name="source">The source rectangle index.</param>
        /// <param name="position">The destination origin in the frame.</param>
        public Placement(int source, Point position)
        {
            this.Source = source;
            this.Position = position;
        }

        /// <summary>
        /// Gets the source rectangle index.
        /// </summary>
        public int Source { get; }

        /// <summary>
        /// Gets the destination origin in the frame.
        /// </summary>
        public Point Position { get; }
    }

    /// <summary>
    /// Describes one patch: a run of equal candidates in the sorted candidate order.
    /// </summary>
    private readonly struct PatchGroup
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="PatchGroup"/> struct.
        /// </summary>
        /// <param name="start">The first sorted index of the run.</param>
        /// <param name="length">The number of candidates of the run.</param>
        /// <param name="area">The patch area in samples.</param>
        public PatchGroup(int start, int length, int area)
        {
            this.Start = start;
            this.Length = length;
            this.Area = area;
        }

        /// <summary>
        /// Gets the first sorted index of the run. That candidate supplies the reference samples.
        /// </summary>
        public int Start { get; }

        /// <summary>
        /// Gets the number of candidates of the run, which is the number of placements.
        /// </summary>
        public int Length { get; }

        /// <summary>
        /// Gets the patch area in samples.
        /// </summary>
        public int Area { get; }
    }

    /// <summary>
    /// Orders candidate indices by width, height and unsigned quantized bytes, then by the X and Y of the top-left position.
    /// </summary>
    private readonly struct CandidateComparer : IComparer<int>
    {
        /// <summary>
        /// The candidates to compare.
        /// </summary>
        private readonly Candidates candidates;

        /// <summary>
        /// Initializes a new instance of the <see cref="CandidateComparer"/> struct.
        /// </summary>
        /// <param name="candidates">The candidates to compare.</param>
        public CandidateComparer(Candidates candidates) => this.candidates = candidates;

        /// <inheritdoc/>
        public int Compare(int x, int y)
        {
            Rectangle first = this.candidates.GetBounds(x);
            Rectangle second = this.candidates.GetBounds(y);
            if (first.Width != second.Width)
            {
                return first.Width.CompareTo(second.Width);
            }

            if (first.Height != second.Height)
            {
                return first.Height.CompareTo(second.Height);
            }

            // The channel blocks are contiguous and equally sized, so one comparison equals three channel memcmp calls.
            int content = this.candidates.GetQuantizedBytes(x).SequenceCompareTo(this.candidates.GetQuantizedBytes(y));
            if (content != 0)
            {
                return content;
            }

            // Only candidates of the same size get to this line. Two such candidates with the same top-left position have the same
            // bounds. Two different 8-connected components cannot have the same bounds, because they do not touch. Thus the order is total.
            return first.X != second.X ? first.X.CompareTo(second.X) : first.Y.CompareTo(second.Y);
        }
    }

    /// <summary>
    /// Orders patches by area, largest first, then by sorted start index.
    /// </summary>
    private readonly struct PatchGroupComparer : IComparer<PatchGroup>
    {
        /// <inheritdoc/>
        public int Compare(PatchGroup x, PatchGroup y) => x.Area != y.Area ? y.Area.CompareTo(x.Area) : x.Start.CompareTo(y.Start);
    }

    /// <summary>
    /// Holds the patch candidates of one search: their bounds and their samples in pooled growing buffers.
    /// </summary>
    /// <remarks>
    /// Each candidate owns 3 * width * height samples in channel, row and column order, and the same number of quantized samples.
    /// Dots have no quantized samples. Their quantized block is zero, and the search never compares it.
    /// </remarks>
    public sealed class Candidates : IDisposable
    {
        /// <summary>
        /// The allocator for larger buffers.
        /// </summary>
        private readonly MemoryAllocator allocator;

        /// <summary>
        /// The bounding box of each candidate. The location is the placement in the frame.
        /// </summary>
        private IMemoryOwner<Rectangle> bounds;

        /// <summary>
        /// The first sample index of each candidate.
        /// </summary>
        private IMemoryOwner<int> offsets;

        /// <summary>
        /// The samples minus the background of all candidates.
        /// </summary>
        private IMemoryOwner<float> samples;

        /// <summary>
        /// The quantized samples of all candidates.
        /// </summary>
        private IMemoryOwner<sbyte> quantized;

        /// <summary>
        /// The number of used samples.
        /// </summary>
        private int sampleCount;

        /// <summary>
        /// Initializes a new instance of the <see cref="Candidates"/> class.
        /// </summary>
        /// <param name="allocator">The allocator for the candidate buffers.</param>
        public Candidates(MemoryAllocator allocator)
        {
            this.allocator = allocator;
            try
            {
                this.bounds = allocator.Allocate<Rectangle>(64);
                this.offsets = allocator.Allocate<int>(64);
                this.samples = allocator.Allocate<float>(4096);
                this.quantized = allocator.Allocate<sbyte>(4096);
            }
            catch
            {
                // The caller gets no instance to dispose. Thus this constructor disposes the buffers that exist.
                this.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Gets the number of candidates.
        /// </summary>
        public int Count { get; private set; }

        /// <summary>
        /// Adds one candidate.
        /// </summary>
        /// <param name="bounds">The bounding box in the frame.</param>
        /// <param name="samples">The 3 * width * height samples minus the background.</param>
        /// <param name="quantized">The quantized samples, or empty when the candidate is never compared.</param>
        public void Add(Rectangle bounds, ReadOnlySpan<float> samples, ReadOnlySpan<sbyte> quantized)
        {
            int length = samples.Length;
            EnsureCapacity(this.allocator, ref this.bounds, this.Count, this.Count + 1);
            EnsureCapacity(this.allocator, ref this.offsets, this.Count, this.Count + 1);
            EnsureCapacity(this.allocator, ref this.samples, this.sampleCount, this.sampleCount + length);
            EnsureCapacity(this.allocator, ref this.quantized, this.sampleCount, this.sampleCount + length);
            this.bounds.Memory.Span[this.Count] = bounds;
            this.offsets.Memory.Span[this.Count] = this.sampleCount;
            samples.CopyTo(this.samples.Memory.Span.Slice(this.sampleCount, length));
            Span<sbyte> quantizedDestination = this.quantized.Memory.Span.Slice(this.sampleCount, length);
            if (quantized.IsEmpty)
            {
                quantizedDestination.Clear();
            }
            else
            {
                quantized.CopyTo(quantizedDestination);
            }

            this.sampleCount += length;
            this.Count++;
        }

        /// <summary>
        /// Gets the bounding box of a candidate.
        /// </summary>
        /// <param name="index">The candidate index.</param>
        /// <returns>The bounding box in the frame.</returns>
        public Rectangle GetBounds(int index) => this.bounds.Memory.Span[index];

        /// <summary>
        /// Gets the samples minus the background of a candidate.
        /// </summary>
        /// <param name="index">The candidate index.</param>
        /// <returns>The 3 * width * height samples in channel, row and column order.</returns>
        public ReadOnlySpan<float> GetSamples(int index)
        {
            Rectangle rectangle = this.GetBounds(index);
            return this.samples.Memory.Span.Slice(this.offsets.Memory.Span[index], 3 * rectangle.Width * rectangle.Height);
        }

        /// <summary>
        /// Gets the quantized samples of a candidate as raw bytes.
        /// </summary>
        /// <param name="index">The candidate index.</param>
        /// <returns>The quantized samples. The byte view gives the unsigned memcmp order that libjxl uses.</returns>
        public ReadOnlySpan<byte> GetQuantizedBytes(int index)
        {
            Rectangle rectangle = this.GetBounds(index);
            ReadOnlySpan<sbyte> values = this.quantized.Memory.Span.Slice(this.offsets.Memory.Span[index], 3 * rectangle.Width * rectangle.Height);
            return MemoryMarshal.AsBytes(values);
        }

        /// <summary>
        /// Tests whether two candidates have the same size and the same quantized samples.
        /// </summary>
        /// <param name="first">The first candidate index.</param>
        /// <param name="second">The second candidate index.</param>
        /// <returns><see langword="true"/> when the quantized patches are equal.</returns>
        /// <remarks>The vectorized span comparison compares the quantized blocks.</remarks>
        public bool HasSamePatch(int first, int second)
            => this.GetBounds(first).Size == this.GetBounds(second).Size && this.GetQuantizedBytes(first).SequenceEqual(this.GetQuantizedBytes(second));

        /// <summary>
        /// Removes all candidates and keeps the buffers.
        /// </summary>
        public void Clear()
        {
            this.Count = 0;
            this.sampleCount = 0;
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            // A failed constructor also calls this method, so a buffer can be null.
            this.quantized?.Dispose();
            this.samples?.Dispose();
            this.offsets?.Dispose();
            this.bounds?.Dispose();
        }
    }
}
