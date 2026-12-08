// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Formats.Jxl.Components.ColorConverters;
using SixLabors.ImageSharp.Formats.Jxl.Components.Modular;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;

/// <summary>
/// Builds the LF frame of a progressive VarDCT frame: a lossy modular XYB frame that holds the DC of each 8 x 8 block.
/// </summary>
/// <remarks>
/// <para>
/// The LF frame has one sample for each block of the main frame. Its samples are the low frequencies that the VarDCT encoder computes:
/// Y, and X and B after the subtraction of the chroma from luma of their AC tiles. The main frame then reads its DC from the decoded
/// LF frame. The decoder applies no chroma from luma and no DC smoothing to that DC.
/// </para>
/// <para>
/// The frame is a responsive modular frame. Its channels are Y, X and B minus Y with the unscaled XYB steps of
/// <see cref="JxlModularXyb"/>. The default squeeze steps transform them, then each channel is quantized with a step that depends on its
/// component and on its number of halvings. The tree learner gets these steps as multipliers, so each coded sample is divided by its step.
/// </para>
/// </remarks>
internal sealed class JxlLfFrameEncoder : IDisposable
{
    /// <summary>
    /// The quantization factor of the XYB squeeze tables.
    /// </summary>
    private const float XybQualityFactor = 4F;

    /// <summary>
    /// The extra quantization factor of the Y channels.
    /// </summary>
    private const float YQualityFactor = 1.5F;

    /// <summary>
    /// The allocator of the channels.
    /// </summary>
    private readonly MemoryAllocator allocator;

    /// <summary>
    /// The quantized channels after the squeeze, in modular channel order.
    /// </summary>
    private readonly List<JxlModularChannel> channels;

    /// <summary>
    /// The applied squeeze steps, in order.
    /// </summary>
    private readonly List<JxlModularTransformHeader.SqueezeStep> steps = [];

    /// <summary>
    /// The quantization step of each channel in <see cref="channels"/>.
    /// </summary>
    private readonly int[] quantizers;

    /// <summary>
    /// The three F16 values of the LF-global section, in X, Y, B order.
    /// </summary>
    private InlineArray3<ushort> lfFactors;

    /// <summary>
    /// The three decoder steps of the XYB samples, in X, Y, B order.
    /// </summary>
    private InlineArray3<float> xybSteps;

    /// <summary>
    /// Initializes a new instance of the <see cref="JxlLfFrameEncoder"/> class. Quantizes, squeezes and quantizes again the DC planes.
    /// </summary>
    /// <param name="x">The X DC samples, one for each block. The region size is the LF frame size.</param>
    /// <param name="y">The Y DC samples, with the same size.</param>
    /// <param name="b">The B DC samples, with the same size.</param>
    /// <param name="distance">The distance of the main frame.</param>
    /// <param name="effort">The effort of the main frame.</param>
    /// <param name="bitsPerSample">The image bit depth.</param>
    /// <param name="groupSizeShift">The group size shift of the LF frame header.</param>
    /// <param name="allocator">The allocator of the channels.</param>
    public JxlLfFrameEncoder(
        Buffer2DRegion<float> x,
        Buffer2DRegion<float> y,
        Buffer2DRegion<float> b,
        float distance,
        int effort,
        int bitsPerSample,
        int groupSizeShift,
        MemoryAllocator allocator)
    {
        this.allocator = allocator;
        this.Size = x.Size;
        this.GroupSizeShift = groupSizeShift;

        // libjxl encodes the LF frame one effort higher, up to effort 9, with 2 percent of the distance of the main frame.
        this.Effort = Math.Min(effort + 1, 9);
        float lfDistance = Math.Max(.05F * .02F, distance * .02F);

        this.channels = new(3);
        try
        {
            JxlModularChannelLayout layout = new(this.Size, 0, 0);
            for (int c = 0; c < 3; c++)
            {
                this.channels.Add(JxlModularChannel.Allocate(allocator, layout, false, AllocationOptions.None));
            }

            // A frame with squeeze quantizes its channels after the transform, so the XYB steps are not scaled by the distance.
            JxlModularXyb.Quantize(x, y, b, 0, bitsPerSample, CollectionsMarshal.AsSpan(this.channels), this.lfFactors, this.xybSteps);
            this.HasSqueeze = JxlModularSqueezeEncoder.ForwardGlobal(
                this.channels, 0, groupSizeShift, allocator, this.steps, out JxlModularTransformHeader squeeze);

            this.Squeeze = squeeze;

            // Each residual channel has the component of the channel that the step halved. The forward step inserts the residuals
            // at the positions that JxlModularSqueezeEncoder.Forward uses.
            List<int> components = [0, 1, 2];
            foreach (JxlModularTransformHeader.SqueezeStep step in this.steps)
            {
                int offset = step.InPlace ? step.Begin + step.ChannelCount : components.Count;
                for (int c = step.Begin; c < step.Begin + step.ChannelCount; c++)
                {
                    components.Insert(offset + c - step.Begin, components[c]);
                }
            }

            // The step of a channel is the quantizer times the factor of its component and of its halving count. The count is the sum
            // of the shifts, limited to 16 and less one when it is positive. The float products are truncated to integers, as in libjxl.
            float quantizer = .25F * Numerics.Pow(lfDistance, 1.2F);
            this.quantizers = new int[this.channels.Count];
            for (int i = 0; i < this.channels.Count; i++)
            {
                JxlModularChannel channel = this.channels[i];
                int shift = Math.Min(channel.HorizontalShift + channel.VerticalShift, 16);
                if (shift > 0)
                {
                    shift--;
                }

                int component = components[i];
                int q = (int)(quantizer * XybQualityFactor * GetQuantizationTable(component)[shift]);
                if (component == 0)
                {
                    q = (int)(q * YQualityFactor);
                }

                q = Math.Max(q, 1);
                this.quantizers[i] = q;

                // A squeeze step can give a channel with zero width or height. Such a channel has no samples to quantize.
                if (q == 1 || channel.IsEmpty)
                {
                    continue;
                }

                ChannelQuantizationOperator operation = new(q);
                for (int row = 0; row < channel.Height; row++)
                {
                    Span<int> samples = channel.GetRow<int>(row);
                    JxlSampleConverter.Encode<int, int, ChannelQuantizationOperator, ChannelQuantizationOperator>(samples, samples, in operation);
                }
            }
        }
        catch
        {
            this.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets the LF frame size: one sample for each block of the main frame.
    /// </summary>
    public Size Size { get; }

    /// <summary>
    /// Gets the group size shift of the LF frame header.
    /// </summary>
    public int GroupSizeShift { get; }

    /// <summary>
    /// Gets the effort of the LF frame.
    /// </summary>
    public int Effort { get; }

    /// <summary>
    /// Gets a value indicating whether the channels have the squeeze transform.
    /// </summary>
    public bool HasSqueeze { get; }

    /// <summary>
    /// Gets the squeeze transform header, when <see cref="HasSqueeze"/> is true.
    /// </summary>
    public JxlModularTransformHeader Squeeze { get; }

    /// <summary>
    /// Gets the quantized channels after the squeeze, in modular channel order. This instance owns them.
    /// </summary>
    public ReadOnlySpan<JxlModularChannel> Channels => CollectionsMarshal.AsSpan(this.channels);

    /// <summary>
    /// Gets the quantization step of each channel. The coded value of a sample is the sample divided by this step.
    /// </summary>
    public ReadOnlySpan<int> Quantizers => this.quantizers;

    /// <summary>
    /// Gets the three F16 values of the LF-global section, in X, Y, B order.
    /// </summary>
    public ReadOnlySpan<ushort> LfFactors => this.lfFactors;

    /// <summary>
    /// Writes the DC samples that the decoder reconstructs from the LF frame.
    /// </summary>
    /// <param name="x">The X destination. The region size is the LF frame size.</param>
    /// <param name="y">The Y destination, with the same size.</param>
    /// <param name="b">The B destination, with the same size.</param>
    /// <remarks>
    /// The quantized channels are the decoded channels before the inverse squeeze. This method copies them, reverses the squeeze on the
    /// copies, and converts the result as the decoder does. The channels of this instance do not change.
    /// </remarks>
    public void Decode(Buffer2DRegion<float> x, Buffer2DRegion<float> y, Buffer2DRegion<float> b)
    {
        List<JxlModularChannel> copies = new(this.channels.Count);
        try
        {
            foreach (JxlModularChannel channel in this.channels)
            {
                JxlModularChannel copy = JxlModularChannel.Allocate(this.allocator, channel.Layout, false, AllocationOptions.None);
                copies.Add(copy);
                channel.Region.CopyTo(copy.Region);
            }

            JxlModularSqueezeEncoder.Inverse(copies, CollectionsMarshal.AsSpan(this.steps), this.allocator);
            JxlModularXyb.Dequantize(CollectionsMarshal.AsSpan(copies), this.xybSteps, x, y, b);
        }
        finally
        {
            foreach (JxlModularChannel copy in copies)
            {
                copy.Dispose();
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (JxlModularChannel channel in this.channels)
        {
            channel.Dispose();
        }

        this.channels.Clear();
    }

    /// <summary>
    /// Gets the squeeze quantization table of one component, indexed by the halving count.
    /// </summary>
    /// <param name="component">The component: 0 for Y, 1 for X, 2 for B minus Y.</param>
    /// <returns>The table of 16 factors.</returns>
    private static ReadOnlySpan<float> GetQuantizationTable(int component)
        => component switch
        {
            0 => [163.84F, 81.92F, 40.96F, 20.48F, 10.24F, 5.12F, 2.56F, 1.28F, .64F, .32F, .16F, .08F, .04F, .02F, .01F, .005F],
            1 => [1024F, 512F, 256F, 128F, 64F, 32F, 16F, 8F, 4F, 2F, 1F, .5F, .5F, .5F, .5F, .5F],
            _ => [2048F, 1024F, 512F, 256F, 128F, 64F, 32F, 16F, 8F, 4F, 2F, 1F, .5F, .5F, .5F, .5F],
        };

    /// <summary>
    /// Rounds each sample to the nearest multiple of a step, with the halves away from zero.
    /// </summary>
    /// <remarks>
    /// The scalar rule is sign(v) * floor((|v| + q / 2) / q) * q, with integer division. The vector forms compute the quotient with a
    /// float reciprocal. A numerator below 2^24 converts to float exactly. The two float roundings then give a quotient error below one
    /// for a step of 2 or more, so the truncated quotient is the exact quotient or one away from it. One correction in each direction,
    /// from the integer remainder, makes it exact. LF samples have at most 14 bits, so every numerator is below 2^24.
    /// </remarks>
    private readonly struct ChannelQuantizationOperator : JxlSampleConverter.IConversionOperator<int, int, ChannelQuantizationOperator>
    {
        /// <summary>
        /// The quantization step, 2 or more.
        /// </summary>
        private readonly int step;

        /// <summary>
        /// The half step, added to the magnitude before the division.
        /// </summary>
        private readonly int half;

        /// <summary>
        /// The float reciprocal of the step.
        /// </summary>
        private readonly float reciprocal;

        /// <summary>
        /// Initializes a new instance of the <see cref="ChannelQuantizationOperator"/> struct.
        /// </summary>
        /// <param name="step">The quantization step, 2 or more.</param>
        public ChannelQuantizationOperator(int step)
        {
            this.step = step;
            this.half = step / 2;
            this.reciprocal = 1F / step;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Invoke(int value, in ChannelQuantizationOperator state)
        {
            // The sign mask is -1 for a negative value and 0 otherwise. (v ^ m) - m is |v|, and the same form restores the sign.
            int sign = value >> 31;
            int magnitude = (value ^ sign) - sign;
            int rounded = (magnitude + state.half) / state.step * state.step;
            return (rounded ^ sign) - sign;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<int> Invoke(Vector128<int> value, in ChannelQuantizationOperator state)
        {
            // Each lane is one sample. The lanes are independent, so the scalar rule applies to each lane.
            Vector128<int> sign = Vector128.ShiftRightArithmetic(value, 31);
            Vector128<int> numerator = ((value ^ sign) - sign) + Vector128.Create(state.half);
            Vector128<int> step = Vector128.Create(state.step);
            Vector128<int> quotient = Vector128.ConvertToInt32(Vector128.ConvertToSingle(numerator) * Vector128.Create(state.reciprocal));

            // A true compare lane is -1. A negative remainder subtracts one; a remainder of a step or more adds one.
            Vector128<int> remainder = numerator - (quotient * step);
            quotient += Vector128.LessThan(remainder, Vector128<int>.Zero);
            quotient -= Vector128.GreaterThanOrEqual(remainder, step);
            Vector128<int> rounded = quotient * step;
            return (rounded ^ sign) - sign;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector256<int> Invoke(Vector256<int> value, in ChannelQuantizationOperator state)
        {
            // Each lane is one sample. The lanes are independent, so the scalar rule applies to each lane.
            Vector256<int> sign = Vector256.ShiftRightArithmetic(value, 31);
            Vector256<int> numerator = ((value ^ sign) - sign) + Vector256.Create(state.half);
            Vector256<int> step = Vector256.Create(state.step);
            Vector256<int> quotient = Vector256.ConvertToInt32(Vector256.ConvertToSingle(numerator) * Vector256.Create(state.reciprocal));

            // A true compare lane is -1. A negative remainder subtracts one; a remainder of a step or more adds one.
            Vector256<int> remainder = numerator - (quotient * step);
            quotient += Vector256.LessThan(remainder, Vector256<int>.Zero);
            quotient -= Vector256.GreaterThanOrEqual(remainder, step);
            Vector256<int> rounded = quotient * step;
            return (rounded ^ sign) - sign;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector512<int> Invoke(Vector512<int> value, in ChannelQuantizationOperator state)
        {
            // Each lane is one sample. The lanes are independent, so the scalar rule applies to each lane.
            Vector512<int> sign = Vector512.ShiftRightArithmetic(value, 31);
            Vector512<int> numerator = ((value ^ sign) - sign) + Vector512.Create(state.half);
            Vector512<int> step = Vector512.Create(state.step);
            Vector512<int> quotient = Vector512.ConvertToInt32(Vector512.ConvertToSingle(numerator) * Vector512.Create(state.reciprocal));

            // A true compare lane is -1. A negative remainder subtracts one; a remainder of a step or more adds one.
            Vector512<int> remainder = numerator - (quotient * step);
            quotient += Vector512.LessThan(remainder, Vector512<int>.Zero);
            quotient -= Vector512.GreaterThanOrEqual(remainder, step);
            Vector512<int> rounded = quotient * step;
            return (rounded ^ sign) - sign;
        }
    }
}
