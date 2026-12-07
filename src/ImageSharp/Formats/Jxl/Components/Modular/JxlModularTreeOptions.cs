// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Modular;

/// <summary>
/// The settings of modular tree learning and tokenization for one stream: the predictor set, the split properties, the sample
/// fraction, the split threshold and the tree kind.
/// </summary>
/// <remarks>
/// <see cref="Create"/> applies the libjxl rules for a frame at each effort. All streams start with these settings. The frame
/// integration then changes the settings of the streams that libjxl changes: the VarDCT DC streams and the AC metadata streams.
/// libjxl numbers its speed tiers from 9 at effort 1 down to 0 at effort 10, so a condition on the tier is a condition on the effort.
/// </remarks>
internal readonly struct JxlModularTreeOptions
{
    /// <summary>
    /// The number of properties before the reference channel properties.
    /// </summary>
    public const int NonReferencePropertyCount = 16;

    /// <summary>
    /// The number of properties for each reference channel.
    /// </summary>
    public const int ReferencePropertyCount = 4;

    /// <summary>
    /// The index of the weighted predictor error property.
    /// </summary>
    public const int WeightedProperty = 15;

    /// <summary>
    /// The index of the gradient property W + N - NW.
    /// </summary>
    public const int GradientProperty = 9;

    /// <summary>
    /// The number of static properties: the channel and the stream ID.
    /// </summary>
    public const int StaticPropertyCount = 2;

    /// <summary>
    /// The split properties in order of their usefulness for squeezed residuals.
    /// </summary>
    private static readonly int[] ResponsivePropertyOrder = [0, 1, 4, 5, 6, 7, 8, 15, 9, 10, 11, 12, 13, 14, 2, 3];

    /// <summary>
    /// The split properties in order of their usefulness without squeeze.
    /// </summary>
    private static readonly int[] PropertyOrder = [0, 1, 15, 9, 10, 11, 12, 13, 14, 2, 3, 4, 5, 6, 7, 8];

    /// <summary>
    /// Gets the largest width or height of a non-metadata channel that the stream codes. A larger channel ends the stream.
    /// </summary>
    public int MaxChannelSize { get; init; }

    /// <summary>
    /// Gets the fraction of the samples that tree learning looks at. Zero disables tree learning.
    /// </summary>
    public float SampleFraction { get; init; }

    /// <summary>
    /// Gets the largest number of earlier channels whose properties the tree can use.
    /// </summary>
    public int ReferenceChannelCount { get; init; }

    /// <summary>
    /// Gets the properties that tree learning can split on. The static properties 0 and 1 come first when present.
    /// </summary>
    public ReadOnlyMemory<int> SplitProperties { get; init; }

    /// <summary>
    /// Gets the smallest estimated saving in bits that a split must give.
    /// </summary>
    public float SplitThreshold { get; init; }

    /// <summary>
    /// Gets the largest number of quantized values of one property.
    /// </summary>
    public int MaxPropertyValues { get; init; }

    /// <summary>
    /// Gets the predictor or the predictor set of the tree leaves.
    /// </summary>
    public JxlModularTreePredictor Predictor { get; init; }

    /// <summary>
    /// Gets the weighted predictor mode, from 0 to 4. It selects the parameters of the weighted predictor header.
    /// </summary>
    public int WeightedPredictorMode { get; init; }

    /// <summary>
    /// Gets the largest cost ratio that tree learning accepts for a split that is faster to decode than the best split.
    /// </summary>
    public float FastDecodeMultiplier { get; init; }

    /// <summary>
    /// Gets the restriction on the learned tree.
    /// </summary>
    public JxlModularTreeMode TreeMode { get; init; }

    /// <summary>
    /// Gets the kind of tree for the run of streams that starts with this stream.
    /// </summary>
    public JxlModularTreeKind TreeKind { get; init; }

    /// <summary>
    /// Gets the number of weighted predictor modes that the encoder tries for each stream with weighted prediction.
    /// </summary>
    public int WeightedPredictorModeCount { get; init; }

    /// <summary>
    /// Gets the libjxl settings of the modular streams of one frame.
    /// </summary>
    /// <param name="effort">The encoding effort, from 1 to 10.</param>
    /// <param name="decodingSpeedTier">The decoding speed tier, from 0 (default) to 4 (fastest decoding).</param>
    /// <param name="modularMode">Whether the frame is a modular frame. False for a VarDCT frame.</param>
    /// <param name="modularPartIsLossless">Whether all modular channels of the frame are lossless.</param>
    /// <param name="responsive">Whether the frame uses squeeze. Null selects squeeze for lossy frames only.</param>
    /// <param name="lossyPalette">Whether the frame uses a lossy palette.</param>
    /// <param name="streamCount">The number of modular streams of the frame.</param>
    /// <param name="groupDimension">The group width and height of the frame.</param>
    /// <param name="referenceChannelLimit">The largest number of earlier channels whose properties the tree can use.</param>
    /// <param name="extraChannelCount">The number of extra channels of the image.</param>
    /// <param name="isGray">Whether the image color is gray.</param>
    /// <returns>The settings of each stream of the frame.</returns>
    public static JxlModularTreeOptions Create(
        int effort,
        int decodingSpeedTier,
        bool modularMode,
        bool modularPartIsLossless,
        bool? responsive,
        bool lossyPalette,
        int streamCount,
        int groupDimension,
        int referenceChannelLimit,
        int extraChannelCount,
        bool isGray)
    {
        int speedTier = 10 - effort;
        bool isLossless = modularMode && modularPartIsLossless;
        int responsiveValue = responsive is null ? -1 : responsive.Value ? 1 : 0;
        JxlModularTreePredictor? predictor = null;
        JxlModularTreeMode treeMode = JxlModularTreeMode.Default;
        float sampleFraction = 0.5F;
        float fastDecodeMultiplier = 1.01F;

        // Progressive lossless benefits only from decoding speed tier 2 and above.
        if (responsiveValue == 1 && isLossless && decodingSpeedTier == 1)
        {
            decodingSpeedTier = 2;
        }

        // A faster decoding tier removes the weighted predictor, then the tree, from lossless streams.
        if (modularPartIsLossless)
        {
            switch (decodingSpeedTier)
            {
                case 0:
                    fastDecodeMultiplier = 1.001F;
                    break;
                case 1:
                    fastDecodeMultiplier = 1.005F;
                    treeMode = JxlModularTreeMode.NoWeighted;
                    break;
                case 2:
                    fastDecodeMultiplier = 1.015F;
                    treeMode = JxlModularTreeMode.NoWeighted;
                    break;
                case 3:
                    treeMode = JxlModularTreeMode.GradientOnly;
                    predictor = JxlModularTreePredictor.Gradient;
                    break;
                default:
                    treeMode = JxlModularTreeMode.GradientOnly;
                    predictor = JxlModularTreePredictor.Gradient;
                    sampleFraction = 0;
                    break;
            }
        }

        // The default: squeeze for lossy frames, no squeeze for lossless frames.
        if (responsiveValue < 0)
        {
            responsiveValue = modularPartIsLossless ? 0 : 1;
        }

        float splitThreshold = 75 + (14 * speedTier) + (10 * decodingSpeedTier);

        // The split properties are the first properties of the order for the speed tier, then the reference properties.
        // A lossless frame with few streams does not split on the stream ID below effort 9. The order then skips that property.
        int[] order = responsiveValue != 0 ? ResponsivePropertyOrder : PropertyOrder;
        bool removeGroupProperty = responsiveValue == 0 && streamCount < 30 && speedTier > 1 && modularPartIsLossless;
        int referenceChannelCount = Math.Min(referenceChannelLimit, extraChannelCount + (isGray ? 0 : 2));
        int maxPropertyValues;
        int takeCount;
        switch (speedTier)
        {
            case 5:
                takeCount = 4;
                maxPropertyValues = 48;
                sampleFraction *= 0.5F;
                break;
            case 4:
                takeCount = 5;
                maxPropertyValues = 64;
                sampleFraction *= 0.7F;
                break;
            case 3:
                takeCount = 7;
                maxPropertyValues = 96;
                break;
            case 2:
                takeCount = 10;
                maxPropertyValues = 128;
                sampleFraction *= 1.1F;
                break;
            case 0:
            case 1:
                takeCount = order.Length;
                maxPropertyValues = 256;
                sampleFraction *= 1.3F;
                break;
            default:
                takeCount = 3;
                maxPropertyValues = 32;
                sampleFraction *= 0.3F;
                break;
        }

        int referencePropertyCount = speedTier > 1 ? referenceChannelCount : referenceChannelCount * ReferencePropertyCount;
        int[] splitProperties = new int[takeCount + referencePropertyCount];
        int written = 0;
        for (int i = 0; written < takeCount; i++)
        {
            if (removeGroupProperty && i == 1)
            {
                continue;
            }

            splitProperties[written++] = order[i];
        }

        // Efforts below 9 add the gradient property of each earlier channel. Efforts 9 and 10 add all 4 properties of each.
        for (int i = 0; i < referencePropertyCount; i++)
        {
            splitProperties[written++] = speedTier > 1
                ? NonReferencePropertyCount + (i * ReferencePropertyCount) + 3
                : NonReferencePropertyCount + i;
        }

        sampleFraction = Math.Min(1F, sampleFraction);

        // Lossy coding with the average or weighted predictors does not work, so those settings return to the default.
        if (predictor is JxlModularTreePredictor.Average0 or JxlModularTreePredictor.Average1 or JxlModularTreePredictor.Average2
                or JxlModularTreePredictor.Average3 or JxlModularTreePredictor.Average4 or JxlModularTreePredictor.Weighted
            && !modularPartIsLossless)
        {
            predictor = null;
        }

        JxlModularTreePredictor selected;
        if (predictor is null)
        {
            if ((speedTier <= 0 || !modularMode) && isLossless && responsiveValue == 0)
            {
                selected = JxlModularTreePredictor.Variable;
            }
            else if (responsiveValue != 0 || lossyPalette)
            {
                // Squeeze residuals and lossy palette indices use the zero predictor.
                selected = JxlModularTreePredictor.Zero;
            }
            else if (!isLossless)
            {
                selected = JxlModularTreePredictor.Gradient;
            }
            else if (speedTier < 7)
            {
                selected = JxlModularTreePredictor.Best;
            }
            else if (speedTier == 7)
            {
                selected = JxlModularTreePredictor.Weighted;
            }
            else
            {
                selected = JxlModularTreePredictor.Gradient;
            }
        }
        else
        {
            selected = lossyPalette ? JxlModularTreePredictor.Zero : predictor.Value;
        }

        // Lossy modular channels use residual multipliers, which only the plain predictors keep exact.
        if (!modularPartIsLossless
            && selected is JxlModularTreePredictor.Weighted or JxlModularTreePredictor.Variable or JxlModularTreePredictor.Best)
        {
            selected = JxlModularTreePredictor.Zero;
        }

        // A VarDCT frame shares one tree between the DC, AC metadata and extra channel streams, so it accepts no slower split.
        if (!modularMode)
        {
            fastDecodeMultiplier = 1F;
        }

        // Effort 3 uses the fixed weighted tree, effort 2 the fixed gradient tree. libjxl sets the kind on stream 0, and then copies the
        // options of stream 0 to each stream, so all streams have the same kind.
        JxlModularTreeKind treeKind = speedTier == 7 ? JxlModularTreeKind.WeightedFixedDc
            : speedTier == 8 ? JxlModularTreeKind.GradientFixedDc
            : JxlModularTreeKind.Learn;

        // Efforts 9 and 10 try all 5 weighted predictor modes, effort 8 tries 2, and lower efforts use mode 0.
        int weightedPredictorModeCount = speedTier <= 1 ? 5 : speedTier <= 2 ? 2 : 1;

        return new JxlModularTreeOptions
        {
            MaxChannelSize = groupDimension,
            SampleFraction = sampleFraction,
            ReferenceChannelCount = referenceChannelLimit,
            SplitProperties = splitProperties,
            SplitThreshold = splitThreshold,
            MaxPropertyValues = maxPropertyValues,
            Predictor = selected,
            WeightedPredictorMode = 0,
            FastDecodeMultiplier = fastDecodeMultiplier,
            TreeMode = treeMode,
            TreeKind = treeKind,
            WeightedPredictorModeCount = weightedPredictorModeCount
        };
    }
}
