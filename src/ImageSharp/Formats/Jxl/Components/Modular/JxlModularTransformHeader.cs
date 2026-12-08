// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Modular;

/// <summary>
/// Holds the fields of one forward modular transform that the transform list of a modular stream header writes.
/// </summary>
/// <remarks>
/// The forward transforms create these values. The bit writer writes them in list order. A field that a transform kind does not
/// use is zero. The remarks of each property give the field distribution of the transform bundle in the JPEG XL codestream
/// (ISO/IEC 18181-1).
/// </remarks>
internal readonly struct JxlModularTransformHeader
{
    /// <summary>
    /// The transform kind of a reversible color transform.
    /// </summary>
    public const byte ColorTransform = 0;

    /// <summary>
    /// The transform kind of a palette.
    /// </summary>
    public const byte PaletteTransform = 1;

    /// <summary>
    /// The transform kind of a squeeze.
    /// </summary>
    public const byte SqueezeTransform = 2;

    /// <summary>
    /// Initializes a new instance of the <see cref="JxlModularTransformHeader"/> struct.
    /// </summary>
    /// <param name="kind">The transform kind.</param>
    /// <param name="begin">The first channel of an RCT or a palette.</param>
    /// <param name="rctType">The RCT type.</param>
    /// <param name="channelCount">The number of channels of a palette.</param>
    /// <param name="colorCount">The number of explicit palette colors.</param>
    /// <param name="deltaCount">The number of palette delta entries.</param>
    /// <param name="predictor">The palette predictor.</param>
    /// <param name="squeezes">The explicit squeeze steps, or an empty value for the default squeeze steps.</param>
    private JxlModularTransformHeader(
        byte kind,
        int begin,
        int rctType,
        int channelCount,
        int colorCount,
        int deltaCount,
        byte predictor,
        ReadOnlyMemory<SqueezeStep> squeezes)
    {
        this.Kind = kind;
        this.Begin = begin;
        this.RctType = rctType;
        this.ChannelCount = channelCount;
        this.ColorCount = colorCount;
        this.DeltaCount = deltaCount;
        this.Predictor = predictor;
        this.Squeezes = squeezes;
    }

    /// <summary>
    /// Gets the transform kind: <see cref="ColorTransform"/>, <see cref="PaletteTransform"/> or <see cref="SqueezeTransform"/>.
    /// </summary>
    /// <remarks>The writer writes it as U32(Val(0), Val(1), Val(2), Val(3)).</remarks>
    public byte Kind { get; }

    /// <summary>
    /// Gets the first channel of an RCT or a palette.
    /// </summary>
    /// <remarks>The writer writes it as U32(Bits(3), BitsOffset(6, 8), BitsOffset(10, 72), BitsOffset(13, 1096)).</remarks>
    public int Begin { get; }

    /// <summary>
    /// Gets the RCT type from 0 through 41: the permutation times 7 plus the arithmetic operation.
    /// </summary>
    /// <remarks>The writer writes it as U32(Val(6), Bits(2), BitsOffset(4, 2), BitsOffset(6, 10)). The value 6 is YCoCg.</remarks>
    public int RctType { get; }

    /// <summary>
    /// Gets the number of channels that a palette replaces.
    /// </summary>
    /// <remarks>The writer writes it as U32(Val(1), Val(3), Val(4), BitsOffset(13, 1)).</remarks>
    public int ChannelCount { get; }

    /// <summary>
    /// Gets the number of explicit palette colors, without the delta entries.
    /// </summary>
    /// <remarks>The writer writes it as U32(BitsOffset(8, 0), BitsOffset(10, 256), BitsOffset(12, 1280), BitsOffset(16, 5376)).</remarks>
    public int ColorCount { get; }

    /// <summary>
    /// Gets the number of palette delta entries. They come before the colors in the palette channel.
    /// </summary>
    /// <remarks>The writer writes it as U32(Val(0), BitsOffset(8, 1), BitsOffset(10, 257), BitsOffset(16, 1281)).</remarks>
    public int DeltaCount { get; }

    /// <summary>
    /// Gets the modular predictor of the palette delta entries.
    /// </summary>
    /// <remarks>The writer writes it as Bits(4).</remarks>
    public byte Predictor { get; }

    /// <summary>
    /// Gets the explicit squeeze steps. An empty value means the default squeeze steps.
    /// </summary>
    /// <remarks>
    /// The writer writes the count as U32(Val(0), BitsOffset(4, 1), BitsOffset(6, 9), BitsOffset(8, 41)), then each step:
    /// Bool() horizontal, Bool() in place, U32(Bits(3), BitsOffset(6, 8), BitsOffset(10, 72), BitsOffset(13, 1096)) begin, and
    /// U32(Val(1), Val(2), Val(3), BitsOffset(4, 4)) channel count.
    /// </remarks>
    public ReadOnlyMemory<SqueezeStep> Squeezes { get; }

    /// <summary>
    /// Creates the header of a reversible color transform.
    /// </summary>
    /// <param name="begin">The first of the three channels.</param>
    /// <param name="rctType">The RCT type from 1 through 41.</param>
    /// <returns>The header.</returns>
    public static JxlModularTransformHeader CreateColorTransform(int begin, int rctType)
        => new(ColorTransform, begin, rctType, 3, 0, 0, 0, default);

    /// <summary>
    /// Creates the header of a palette.
    /// </summary>
    /// <param name="begin">The first channel that the palette replaces.</param>
    /// <param name="channelCount">The number of channels that the palette replaces.</param>
    /// <param name="colorCount">The number of explicit colors, without the delta entries.</param>
    /// <param name="deltaCount">The number of delta entries.</param>
    /// <param name="predictor">The predictor of the delta entries.</param>
    /// <returns>The header.</returns>
    public static JxlModularTransformHeader CreatePalette(int begin, int channelCount, int colorCount, int deltaCount, byte predictor)
        => new(PaletteTransform, begin, 0, channelCount, colorCount, deltaCount, predictor, default);

    /// <summary>
    /// Creates the header of a squeeze.
    /// </summary>
    /// <param name="squeezes">The explicit squeeze steps, or an empty value for the default squeeze steps.</param>
    /// <returns>The header.</returns>
    public static JxlModularTransformHeader CreateSqueeze(ReadOnlyMemory<SqueezeStep> squeezes)
        => new(SqueezeTransform, 0, 0, 0, 0, 0, 0, squeezes);

    /// <summary>
    /// Holds the fields of one squeeze step.
    /// </summary>
    public readonly struct SqueezeStep
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="SqueezeStep"/> struct.
        /// </summary>
        /// <param name="horizontal">Whether the step halves the columns instead of the rows.</param>
        /// <param name="inPlace">Whether the residual channels follow the squeezed channels instead of the end of the channel list.</param>
        /// <param name="begin">The first squeezed channel.</param>
        /// <param name="channelCount">The number of squeezed channels.</param>
        public SqueezeStep(bool horizontal, bool inPlace, int begin, int channelCount)
        {
            this.Horizontal = horizontal;
            this.InPlace = inPlace;
            this.Begin = begin;
            this.ChannelCount = channelCount;
        }

        /// <summary>
        /// Gets a value indicating whether the step halves the columns instead of the rows.
        /// </summary>
        public bool Horizontal { get; }

        /// <summary>
        /// Gets a value indicating whether the residual channels follow the squeezed channels instead of the end of the channel list.
        /// </summary>
        public bool InPlace { get; }

        /// <summary>
        /// Gets the first squeezed channel.
        /// </summary>
        public int Begin { get; }

        /// <summary>
        /// Gets the number of squeezed channels.
        /// </summary>
        public int ChannelCount { get; }
    }
}
