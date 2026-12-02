// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Numerics.Tensors;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Formats.Jxl.Components.ColorConverters;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;

/// <summary>
/// Computes the VarDCT adaptive quantization field, the masking planes and the per-transform AC quantization.
/// </summary>
/// <remarks>
/// <para>
/// All planes use the padded block grid. The X, Y and B planes have a width and a height that are multiples of eight.
/// The quantization field has one value per eight-by-eight block. The pixel mask has one value per pixel.
/// The strategy map has one byte per block: bit zero marks the first block of a transform, and the other bits hold the raw strategy.
/// The raw quantization field has one AC quantizer, from one through 256, per block.
/// </para>
/// <para>
/// Effort rules: below effort 5, the field is constant (<see cref="FillConstantQuantField"/>). At effort 5 and up, the field
/// comes from the image (<see cref="ComputeInitialQuantField"/>), and <see cref="QuantizeVarblock"/> adjusts the quantizer of each transform.
/// At effort 8 and up, the reference encoder refines the field with butteraugli round trips. This owner gives the steps of that loop
/// that do not need butteraugli (<see cref="SetQuantField"/>, <see cref="GetQuantFieldBounds"/>, <see cref="ComputeTileDistanceMap"/>,
/// <see cref="RefineQuantField"/>).
/// </para>
/// </remarks>
internal static class JxlAdaptiveQuantization
{
    /// <summary>
    /// The AC quantizer target at distance one for the adaptive field.
    /// </summary>
    private const float AcQuant = .765F;

    /// <summary>
    /// The DC quantizer at distance one.
    /// </summary>
    private const float DcQuant = 1.095924047623553F;

    /// <summary>
    /// The power of the DC distance curve above distance 0.3.
    /// </summary>
    private const float DcQuantPower = .83F;

    /// <summary>
    /// The value 65536 of a global scale of one.
    /// </summary>
    private const double GlobalScaleDenominator = 65536D;

    /// <summary>
    /// The largest raw AC quantizer.
    /// </summary>
    private const int MaximumQuantizer = 256;

    /// <summary>
    /// The offset that moves the cube-root gamma of XYB toward the butteraugli gamma of about 2.6.
    /// </summary>
    private const float MatchGammaOffset = .019F;

    /// <summary>
    /// The upper limit of a squared pixel difference before the masking square root.
    /// </summary>
    private const float DifferenceLimit = .2F;

    /// <summary>
    /// The offset inside the masking square root.
    /// </summary>
    private const float MaskingLogOffset = 27.505837037000106F;

    /// <summary>
    /// The multiplier inside the masking square root, before its own square root.
    /// </summary>
    private const float MaskingSquareMultiplier = (float)(211.66567973503678F * 1E8);

    /// <summary>
    /// The scale between XYB and the butteraugli gamma input.
    /// </summary>
    private const float GammaMultiplier = 226.77216153508914F;

    /// <summary>
    /// The natural logarithm of two. It converts the base-two logarithm of the gamma function to a natural logarithm.
    /// </summary>
    private const float InverseLog2E = .6931471805599453F;

    /// <summary>
    /// The return multiplier of the butteraugli gamma function.
    /// </summary>
    private const float GammaReturnMultiplier = 1F / 73.377132366608819F * 18.6580932135F * InverseLog2E;

    /// <summary>
    /// The epsilon that keeps the gamma derivative ratio finite.
    /// </summary>
    private const float GammaEpsilon = 1E-2F;

    /// <summary>
    /// The numerator multiplier of the gamma derivative ratio.
    /// </summary>
    private const float RatioNumeratorMultiplier = GammaReturnMultiplier * 3 * GammaMultiplier;

    /// <summary>
    /// The denominator offset of the gamma derivative ratio.
    /// </summary>
    private const float RatioDenominatorOffset = (7.7825991679894591F * InverseLog2E) + GammaEpsilon;

    /// <summary>
    /// The denominator multiplier of the gamma derivative ratio.
    /// </summary>
    private const float RatioDenominatorMultiplier = InverseLog2E * GammaMultiplier;

    /// <summary>
    /// The first coefficient of the five-tap masking blur.
    /// </summary>
    private const float BlurTap0 = .364911248F;

    /// <summary>
    /// The second coefficient of the five-tap masking blur.
    /// </summary>
    private const float BlurTap1 = .05F;

    /// <summary>
    /// The third coefficient of the five-tap masking blur.
    /// </summary>
    private const float BlurTap2 = .1688888021F;

    /// <summary>
    /// The fourth coefficient of the five-tap masking blur.
    /// </summary>
    private const float BlurTap3 = .221069183F;

    /// <summary>
    /// The fifth coefficient of the five-tap masking blur.
    /// </summary>
    private const float BlurTap4 = .306563504F;

    /// <summary>
    /// The reciprocal sum of all 25 kernel weights. The center weight is one before normalization.
    /// </summary>
    private const float BlurNormalize = (float)(1D / (1D + (4F * ((((BlurTap0 + BlurTap1) + BlurTap2) + BlurTap4) + (2F * BlurTap3)))));

    /// <summary>
    /// The kernel weight at offset (0, 0).
    /// </summary>
    private const float BlurCenter = BlurNormalize;

    /// <summary>
    /// The kernel weight at offsets (0, 1) and (1, 0).
    /// </summary>
    private const float BlurNear = BlurNormalize * BlurTap0;

    /// <summary>
    /// The kernel weight at offsets (0, 2) and (2, 0).
    /// </summary>
    private const float BlurFar = BlurNormalize * BlurTap2;

    /// <summary>
    /// The kernel weight at offset (1, 1).
    /// </summary>
    private const float BlurDiagonal = BlurNormalize * BlurTap1;

    /// <summary>
    /// The kernel weight at offsets (1, 2) and (2, 1).
    /// </summary>
    private const float BlurKnight = BlurNormalize * BlurTap3;

    /// <summary>
    /// The kernel weight at offset (2, 2).
    /// </summary>
    private const float BlurCorner = BlurNormalize * BlurTap4;

    /// <summary>
    /// The bias added to Y before the gamma modulation. It is larger than every opsin absorbance bias.
    /// </summary>
    private const float GammaBias = .16F;

    /// <summary>
    /// The multiplier of the base-two logarithm in the gamma modulation.
    /// </summary>
    private const float GammaModulationMultiplier = .1005613337192697F;

    /// <summary>
    /// The upper limit of one Y difference in the high-frequency modulation.
    /// </summary>
    private const float HighFrequencyLimit = .0206F;

    /// <summary>
    /// The multiplier of the high-frequency sum.
    /// </summary>
    private const float HighFrequencyMultiplier = -.38F;

    /// <summary>
    /// The offset of the high-frequency modulation. A larger value gives more bits.
    /// </summary>
    private const float HighFrequencyOffset = .42F;

    /// <summary>
    /// The upper limit of one blue excess in the blue modulation.
    /// </summary>
    private const float BlueLimit = .010474084867598155F;

    /// <summary>
    /// The offset added to Y before the blue comparison.
    /// </summary>
    private const float BlueOffset = .0031994768654636393F;

    /// <summary>
    /// The multiplier of the blue sum.
    /// </summary>
    private const float BlueMultiplier = .90590804735610064F;

    /// <summary>
    /// The upper limit of the blue sum, in units of <see cref="BlueLimit"/>.
    /// </summary>
    private const float BlueMaximum = 15.463398341612438F;

    /// <summary>
    /// The raw strategies without quantizer adjustment: identity, DCT2, DCT4, DCT4X8, DCT8X4 and the four AFV kinds.
    /// </summary>
    private const uint PartialStrategies = (1U << 1) | (1U << 2) | (1U << 3) | (1U << 12) | (1U << 13) | (1U << 14) | (1U << 15) | (1U << 16) | (1U << 17);

    /// <summary>
    /// The normalizer of the error and value sums of the large-transform heuristic.
    /// </summary>
    private const double QuantNormalizer = 2.2942708343284721D;

    /// <summary>
    /// The normalized weights of the pixel mask blur kernel.
    /// </summary>
    private static readonly JxlSymmetricConvolution.Weights BlurWeights = new(BlurCenter, BlurNear, BlurFar, BlurDiagonal, BlurCorner, BlurKnight);

    /// <summary>
    /// Gets the area multipliers of the large-transform heuristic. The rows are DCT16X16, DCT32X16 and DCT16X32, DCT32X32,
    /// and the other large transforms. The columns are the X, Y and B components.
    /// </summary>
    private static ReadOnlySpan<double> LargeTransformAreaMultipliers =>
    [
        .22080615753848404D, .45797479824262011D, .29859235095977965D,
        .70109486510286834D, .16185281305512639D, .14387691730035473D,
        .114985964456218638D, .44656840441027695D, .10587658215149048D,
        .46849665264409396D, .41239077937781954D, .088667407767185444D
    ];

    /// <summary>
    /// Gets the value multipliers of the large-transform heuristic, in the layout of <see cref="LargeTransformAreaMultipliers"/>.
    /// </summary>
    private static ReadOnlySpan<double> LargeTransformValueMultipliers =>
    [
        .27450281941822197D, 1.1255766549984996D, .98950459134128388D,
        .4652168675598285D, .40945807983455818D, .36581899811751367D,
        .28034972424715715D, .9182653201929738D, 1.5581531543057416D,
        .26873118114033728D, .68863712390392484D, 1.2082185408666786D
    ];

    /// <summary>
    /// Gets a value indicating whether an effort computes the quantization field from the image.
    /// </summary>
    /// <param name="effort">The encoder effort, from 1 through 10.</param>
    /// <returns><see langword="true"/> at effort 5 and up. Lower efforts use <see cref="FillConstantQuantField"/>.</returns>
    public static bool UsesInitialQuantField(int effort) => effort >= 5;

    /// <summary>
    /// Gets a value indicating whether an effort adjusts the AC quantizer and the Y dead zone of each transform.
    /// </summary>
    /// <param name="effort">The encoder effort, from 1 through 10.</param>
    /// <returns><see langword="true"/> at effort 5 and up.</returns>
    public static bool UsesQuantAdjustment(int effort) => effort >= 5;

    /// <summary>
    /// Gets a value indicating whether an effort refines the quantization field with butteraugli round trips.
    /// </summary>
    /// <param name="effort">The encoder effort, from 1 through 10.</param>
    /// <returns><see langword="true"/> at effort 8 and up.</returns>
    public static bool UsesButteraugliSearch(int effort) => effort >= 8;

    /// <summary>
    /// Gets the number of butteraugli refinement iterations of an effort.
    /// </summary>
    /// <param name="effort">The encoder effort, from 8 through 10.</param>
    /// <returns>Four at effort 9 and up, otherwise two. The loop runs one more round trip than this count.</returns>
    public static int GetButteraugliIterations(int effort) => effort >= 9 ? 4 : 2;

    /// <summary>
    /// Gets the DC quantizer target of a distance.
    /// </summary>
    /// <param name="distance">The positive perceptual distance.</param>
    /// <returns>The DC quantizer target, at most 50.</returns>
    public static float InitialQuantDc(float distance)
    {
        // Above distance 0.3, the DC distance follows a power curve. The half-distance floor limits its reduction at large distances.
        // The cap of 50 keeps the largest DC value in range, with slack for inverse Gaborish.
        float dcDistance = MathF.Max(.5F * distance, MathF.Min(distance, .3F * MathF.Pow((1F / .3F) * distance, DcQuantPower)));
        return MathF.Min(DcQuant / dcDistance, 50F);
    }

    /// <summary>
    /// Gets the value of the constant quantization field of the efforts below 5.
    /// </summary>
    /// <param name="distance">The positive perceptual distance.</param>
    /// <returns>The field value in inverse XYB coefficient units.</returns>
    public static float GetConstantQuant(float distance)
    {
        // The double division is rounded once to single precision.
        return (float)(.79D / distance);
    }

    /// <summary>
    /// Fills the constant quantization field of the efforts below 5.
    /// </summary>
    /// <param name="distance">The positive perceptual distance.</param>
    /// <param name="quantField">The quantization field, one value per block.</param>
    /// <returns>The AC quantizer target for <see cref="ComputeGlobalScale"/>, with a deviation of zero.</returns>
    public static float FillConstantQuantField(float distance, Buffer2D<float> quantField)
    {
        float quant = GetConstantQuant(distance);
        for (int row = 0; row < quantField.Height; row++)
        {
            quantField.DangerousGetRowSpan(row).Fill(quant);
        }

        return quant;
    }

    /// <summary>
    /// Computes the adaptive quantization field and the pixel mask of effort 5 and up.
    /// </summary>
    /// <param name="allocator">The allocator of the scratch planes.</param>
    /// <param name="x">The X plane before inverse Gaborish.</param>
    /// <param name="y">The Y plane before inverse Gaborish.</param>
    /// <param name="b">The B plane before inverse Gaborish.</param>
    /// <param name="distance">The positive perceptual distance.</param>
    /// <param name="gaborish">Whether the frame uses Gaborish. Without it, the field uses 0.62 times the distance.</param>
    /// <param name="quantField">The quantization field, one value per block.</param>
    /// <param name="mask1x1">The blurred pixel mask for the AC strategy search, one value per pixel.</param>
    /// <returns>The AC quantizer target for <see cref="ComputeGlobalScale"/>, with a deviation of zero.</returns>
    public static float ComputeInitialQuantField(
        MemoryAllocator allocator,
        Buffer2D<float> x,
        Buffer2D<float> y,
        Buffer2D<float> b,
        float distance,
        bool gaborish,
        Buffer2D<float> quantField,
        Buffer2D<float> mask1x1)
    {
        float target = gaborish ? distance : distance * .62F;
        float scale = AcQuant / target;
        int width = y.Width;
        int height = y.Height;
        int blockColumns = width / 8;
        int blockRows = height / 8;
        int quarterWidth = width / 4;

        // The reference encoder computes the masking per 64-by-64 tile, with a margin of one 4-by-4 cell. Each cell value depends only
        // on the cell and its one-pixel border, the border clamps only at the image edges, and all cells are aligned to multiples of
        // four. The erosion also clamps only at the image edges, because the tile margin holds the neighbor cells. So one
        // quarter-resolution plane of the whole image gives the same values without the duplicate margin work. The only difference is
        // the order of the four-neighbor sum of a masking difference: the reference uses one order in its vector loop and another in
        // its scalar loop, and the split between the loops depends on the tile and the vector width. Here the vector loops use the
        // vector order, and the first and last columns use the scalar order. The row store holds five unblurred mask rows and one
        // difference row in the first pass, then three modulation rows and two erosion rows in the second pass.
        using Buffer2D<float> preErosion = allocator.Allocate2D<float>(quarterWidth, height / 4);
        using IMemoryOwner<float> rowOwner = allocator.Allocate<float>(6 * width);
        Span<float> rows = rowOwner.Memory.Span;
        Span<float> ring = rows[..(5 * width)];
        Span<float> differences = rows.Slice(5 * width, width);
        float maskingMultiplier = MathF.Sqrt(MaskingSquareMultiplier);

        // Pass one: the Y Laplacian gives the unblurred pixel mask and the masking differences in one row traversal.
        // Each output mask row is blurred when its two lower neighbor rows exist in the five-row ring.
        for (int row = 0; row < height; row++)
        {
            ReadOnlySpan<float> up = y.DangerousGetRowSpan(Math.Max(row - 1, 0));
            ReadOnlySpan<float> center = y.DangerousGetRowSpan(row);
            ReadOnlySpan<float> down = y.DangerousGetRowSpan(Math.Min(row + 1, height - 1));
            ProcessLuminanceRow(up, center, down, ring.Slice((row % 5) * width, width), differences, (row & 3) != 0, maskingMultiplier);

            if ((row & 3) == 3)
            {
                // Average the four accumulated rows of each 4-by-4 cell. This runs once per sixteen pixels.
                Span<float> quarter = preErosion.DangerousGetRowSpan(row >> 2);
                for (int cell = 0; cell < quarterWidth; cell++)
                {
                    int start = cell * 4;
                    quarter[cell] = (((differences[start] + differences[start + 1]) + differences[start + 2]) + differences[start + 3]) * .25F;
                }
            }

            if (row >= 2)
            {
                BlurMaskRow(ring, width, height, row - 2, mask1x1.DangerousGetRowSpan(row - 2));
            }
        }

        BlurMaskRow(ring, width, height, height - 2, mask1x1.DangerousGetRowSpan(height - 2));
        BlurMaskRow(ring, width, height, height - 1, mask1x1.DangerousGetRowSpan(height - 1));

        // The fuzzy erosion weights the four smallest values of each 3x3 neighborhood. Below distance 2, the weights move
        // toward the smallest value. The weights are then normalized to a sum of 0.29959705784054957.
        float erosionMix = target < 2F ? (2F - target) * (1F / 2F) : 0F;
        float erosion0 = .125F + (erosionMix * 0F);
        float erosion1 = .1F + (erosionMix * -.1F);
        float erosion2 = .09F + (erosionMix * -.09F);
        float erosion3 = .06F + (erosionMix * -.06F);
        float erosionScale = .29959705784054957F / (((erosion0 + erosion1) + erosion2) + erosion3);
        Vector4 erosionWeights = new(erosion0 * erosionScale, erosion1 * erosionScale, erosion2 * erosionScale, erosion3 * erosionScale);

        // From distance 2 to 14, the modulations fade out, and the field moves toward the constant 0.48 * scale.
        float dampen = 1F;
        if (target >= 2F)
        {
            dampen = MathF.Max(1F - ((target - 2F) / (14F - 2F)), 0F);
        }

        float modulationMultiplier = scale * dampen;
        float modulationOffset = (1F - dampen) * (.48F * scale);

        Span<float> gamma = rows[..width];
        Span<float> highFrequency = rows.Slice(width, width);
        Span<float> blue = rows.Slice(2 * width, width);
        Span<float> erosionTop = rows.Slice(3 * width, quarterWidth);
        Span<float> erosionBottom = rows.Slice((3 * width) + quarterWidth, quarterWidth);
        int quarterHeight = preErosion.Height;

        // Pass two: one block row at a time, erode the two quarter rows, sum each 2x2 quarter cell group,
        // and apply the gamma, high-frequency and blue modulations of the block pixels.
        for (int blockRow = 0; blockRow < blockRows; blockRow++)
        {
            int quarterRow = 2 * blockRow;
            ReadOnlySpan<float> quarterAbove = preErosion.DangerousGetRowSpan(Math.Max(quarterRow - 1, 0));
            ReadOnlySpan<float> quarterTop = preErosion.DangerousGetRowSpan(quarterRow);
            ReadOnlySpan<float> quarterBottom = preErosion.DangerousGetRowSpan(quarterRow + 1);
            ReadOnlySpan<float> quarterBelow = preErosion.DangerousGetRowSpan(Math.Min(quarterRow + 2, quarterHeight - 1));
            ErodeRow(quarterAbove, quarterTop, quarterBottom, erosionTop, erosionWeights);
            ErodeRow(quarterTop, quarterBottom, quarterBelow, erosionBottom, erosionWeights);

            gamma.Clear();
            highFrequency.Clear();
            blue.Clear();
            for (int dy = 0; dy < 8; dy++)
            {
                int row = (blockRow * 8) + dy;

                // The last row of a block has no lower neighbor inside the block. Its vertical difference is zero.
                ReadOnlySpan<float> rowY = y.DangerousGetRowSpan(row);
                ReadOnlySpan<float> nextY = dy < 7 ? y.DangerousGetRowSpan(row + 1) : rowY;
                AccumulateModulationRow(x.DangerousGetRowSpan(row), rowY, nextY, b.DangerousGetRowSpan(row), gamma, highFrequency, blue);
            }

            Span<float> quantRow = quantField.DangerousGetRowSpan(blockRow);
            for (int blockColumn = 0; blockColumn < blockColumns; blockColumn++)
            {
                // The erosion output is downsampled by two. Each block sums its 2x2 quarter cells in row-major order.
                int cell = 2 * blockColumn;
                float aq = ((erosionTop[cell] + erosionTop[cell + 1]) + erosionBottom[cell]) + erosionBottom[cell + 1];
                quantRow[blockColumn] = ModulateBlock(
                    aq,
                    TensorPrimitives.Sum(gamma.Slice(blockColumn * 8, 8)),
                    TensorPrimitives.Sum(highFrequency.Slice(blockColumn * 8, 8)),
                    TensorPrimitives.Sum(blue.Slice(blockColumn * 8, 8)),
                    modulationMultiplier,
                    modulationOffset);
            }
        }

        return (float)(.39D / distance);
    }

    /// <summary>
    /// Gives each transform of a block rectangle one quantization value, from the maximum and the mean of its covered blocks.
    /// </summary>
    /// <param name="strategies">The strategy map.</param>
    /// <param name="blocks">The block rectangle. Each transform whose first block is in the rectangle lies inside the field.</param>
    /// <param name="distance">The positive perceptual distance.</param>
    /// <param name="quantField">The quantization field. Each covered block of a transform gets the same value.</param>
    public static void AdjustQuantField(Buffer2D<byte> strategies, Rectangle blocks, float distance, Buffer2D<float> quantField)
    {
        // The maximum works best at low distances and the mean at high distances. Between distance 1.54138 and about 3.3,
        // the value of a transform with four or more blocks moves linearly from the maximum to the mean.
        float mixer = 1F;
        if (distance > 1.54138F)
        {
            mixer -= (distance - 1.54138F) * .56391F;
            if (mixer < 0F)
            {
                mixer = 0F;
            }
        }

        for (int blockRow = blocks.Top; blockRow < blocks.Bottom; blockRow++)
        {
            Span<byte> strategyRow = strategies.DangerousGetRowSpan(blockRow);
            for (int blockColumn = blocks.Left; blockColumn < blocks.Right; blockColumn++)
            {
                byte packed = strategyRow[blockColumn];
                if ((packed & 1) == 0)
                {
                    continue;
                }

                int strategy = packed >> 1;
                int coveredX = JxlCoefficientOrder.StrategyWidths[strategy];
                int coveredY = JxlCoefficientOrder.StrategyHeights[strategy];
                float maximum = quantField.DangerousGetRowSpan(blockRow)[blockColumn];
                float mean = 0F;
                for (int dy = 0; dy < coveredY; dy++)
                {
                    Span<float> row = quantField.DangerousGetRowSpan(blockRow + dy).Slice(blockColumn, coveredX);
                    for (int dx = 0; dx < coveredX; dx++)
                    {
                        mean += row[dx];
                        maximum = Math.Max(row[dx], maximum);
                    }
                }

                mean /= coveredY * coveredX;
                if (coveredY * coveredX >= 4)
                {
                    maximum *= mixer;
                    maximum += (1F - mixer) * mean;
                }

                for (int dy = 0; dy < coveredY; dy++)
                {
                    quantField.DangerousGetRowSpan(blockRow + dy).Slice(blockColumn, coveredX).Fill(maximum);
                }
            }
        }
    }

    /// <summary>
    /// Computes the global scale and the DC quantizer from the DC target and the AC field statistics.
    /// </summary>
    /// <param name="quantDc">The DC quantizer target from <see cref="InitialQuantDc"/>.</param>
    /// <param name="quantMedian">The median of the quantization field.</param>
    /// <param name="quantMedianDeviation">The median absolute deviation of the field. A varying field gets a finer scale.</param>
    /// <param name="globalScale">The global scale with sixteen fraction bits, from 1 through 32768.</param>
    /// <param name="dcQuantizer">The DC quantizer, at most 65536.</param>
    public static void ComputeGlobalScale(float quantDc, float quantMedian, float quantMedianDeviation, out int globalScale, out int dcQuantizer)
    {
        // The median minus its deviation maps to raw quantizer 5.
        float scale = 65536 * (quantMedian - quantMedianDeviation) / 5F;
        scale = Math.Clamp(scale, 1F, 1 << 15);
        globalScale = (int)scale;

        // Keep the DC quantizer at least 0.625 * 65536 / 4096 = 10.
        int dcScaleLimit = (int)(quantDc * 4096 * 1.6D);
        if (globalScale > dcScaleLimit)
        {
            globalScale = Math.Max(dcScaleLimit, 1);
        }

        float inverseScale = (float)(GlobalScaleDenominator / globalScale);
        dcQuantizer = (int)MathF.Min((quantDc * inverseScale) + .5F, 1 << 16);
    }

    /// <summary>
    /// Converts the quantization field of a block rectangle to raw AC quantizers.
    /// </summary>
    /// <param name="quantField">The quantization field.</param>
    /// <param name="blocks">The block rectangle.</param>
    /// <param name="globalScale">The global scale with sixteen fraction bits.</param>
    /// <param name="rawQuantField">The raw field. Each value is round(field / scale), clamped to 1 through 256.</param>
    public static void ConvertQuantField(Buffer2D<float> quantField, Rectangle blocks, int globalScale, Buffer2D<int> rawQuantField)
    {
        RawQuantizerOperator operation = new((float)(GlobalScaleDenominator / globalScale));
        for (int blockRow = blocks.Top; blockRow < blocks.Bottom; blockRow++)
        {
            ReadOnlySpan<float> source = quantField.DangerousGetRowSpan(blockRow).Slice(blocks.X, blocks.Width);
            Span<int> destination = rawQuantField.DangerousGetRowSpan(blockRow).Slice(blocks.X, blocks.Width);

            // The shared float-to-int row driver applies the operator to each block of the row.
            JxlSampleConverter.Encode(source, destination, operation);
        }
    }

    /// <summary>
    /// Sets the global scale from the median and the median absolute deviation of the whole field, then converts the field.
    /// This is one step of the butteraugli refinement loop of effort 8 and up.
    /// </summary>
    /// <param name="values">The median scratch, with one value for each block of the field. The method overwrites it.</param>
    /// <param name="quantField">The quantization field.</param>
    /// <param name="quantDc">The DC quantizer target from <see cref="InitialQuantDc"/>.</param>
    /// <param name="rawQuantField">The raw field of the same size.</param>
    /// <param name="globalScale">The global scale with sixteen fraction bits.</param>
    /// <param name="dcQuantizer">The DC quantizer.</param>
    public static void SetQuantField(
        Span<float> values,
        Buffer2D<float> quantField,
        float quantDc,
        Buffer2D<int> rawQuantField,
        out int globalScale,
        out int dcQuantizer)
    {
        int width = quantField.Width;
        int count = width * quantField.Height;
        values = values[..count];
        for (int row = 0; row < quantField.Height; row++)
        {
            quantField.DangerousGetRowSpan(row).CopyTo(values.Slice(row * width, width));
        }

        // The selection only reorders the values, so the deviations can replace them in place.
        float median = SelectNth(values, count / 2);
        TensorPrimitives_.Invoke(values, new AbsoluteDeviationOperator(median));
        float deviation = SelectNth(values, count / 2);
        ComputeGlobalScale(quantDc, median, deviation, out globalScale, out dcQuantizer);
        ConvertQuantField(quantField, quantField.Bounds, globalScale, rawQuantField);
    }

    /// <summary>
    /// Gets the limits of the refined field from the initial field, so that the field ratio stays below 253.
    /// </summary>
    /// <param name="initialQuantField">The field after <see cref="AdjustQuantField"/>, before the first refinement.</param>
    /// <param name="lower">The lower limit.</param>
    /// <param name="upper">The upper limit.</param>
    public static void GetQuantFieldBounds(Buffer2D<float> initialQuantField, out float lower, out float upper)
    {
        float minimum = float.MaxValue;
        float maximum = float.MinValue;
        for (int row = 0; row < initialQuantField.Height; row++)
        {
            ReadOnlySpan<float> values = initialQuantField.DangerousGetRowSpan(row);
            minimum = MathF.Min(minimum, TensorPrimitives.Min(values));
            maximum = MathF.Max(maximum, TensorPrimitives.Max(values));
        }

        float deviation = MathF.Sqrt(250 / (maximum / minimum));
        float asymmetry = Math.Min(2F, deviation);
        lower = minimum / (asymmetry * deviation);
        upper = maximum * (deviation / asymmetry);
    }

    /// <summary>
    /// Reduces a butteraugli distance map to one value per transform with a 16-norm.
    /// </summary>
    /// <remarks>
    /// Each block covers <paramref name="tileSize"/> x <paramref name="tileSize"/> map pixels: 8 for a frame without resampling, and 8
    /// times the resampling for a downsampled frame, because the map has the image size.
    /// </remarks>
    /// <param name="distanceMap">The butteraugli distance of each visible pixel. Transforms at the image edge use only their visible pixels.</param>
    /// <param name="strategies">The strategy map.</param>
    /// <param name="tileSize">The number of map pixels on each axis of one block.</param>
    /// <param name="tileDistanceMap">The block map. Each covered block of a transform gets the transform value.</param>
    public static void ComputeTileDistanceMap(Buffer2D<float> distanceMap, Buffer2D<byte> strategies, int tileSize, Buffer2D<float> tileDistanceMap)
    {
        for (int blockRow = 0; blockRow < tileDistanceMap.Height; blockRow++)
        {
            Span<byte> strategyRow = strategies.DangerousGetRowSpan(blockRow);
            for (int blockColumn = 0; blockColumn < tileDistanceMap.Width; blockColumn++)
            {
                byte packed = strategyRow[blockColumn];
                if ((packed & 1) == 0)
                {
                    continue;
                }

                int strategy = packed >> 1;
                int coveredX = JxlCoefficientOrder.StrategyWidths[strategy];
                int coveredY = JxlCoefficientOrder.StrategyHeights[strategy];
                int top = blockRow * tileSize;
                int bottom = Math.Min(distanceMap.Height, top + (coveredY * tileSize));
                int left = blockColumn * tileSize;
                int right = Math.Min(distanceMap.Width, left + (coveredX * tileSize));
                float norm = 0F;
                for (int row = top; row < bottom; row++)
                {
                    norm += SumPower16(distanceMap.DangerousGetRowSpan(row)[left..right]);
                }

                // The 16-norm is smaller than the maximum norm. The factor 1.2 reduces that difference.
                double pixels = Math.Max((double)(bottom - top) * (right - left), 1D);
                float distance = (float)(1.2F * Math.Pow(norm / pixels, 1F / 16F));
                for (int dy = 0; dy < coveredY; dy++)
                {
                    tileDistanceMap.DangerousGetRowSpan(blockRow + dy).Slice(blockColumn, coveredX).Fill(distance);
                }
            }
        }
    }

    /// <summary>
    /// Applies one refinement iteration of the butteraugli loop of effort 8 and up.
    /// </summary>
    /// <param name="iteration">The zero-based iteration, less than <see cref="GetButteraugliIterations"/>.</param>
    /// <param name="distance">The positive target distance that the user requested, before any encoder adjustment.</param>
    /// <param name="globalScale">The global scale that <see cref="SetQuantField"/> set in this iteration.</param>
    /// <param name="lower">The lower field limit from <see cref="GetQuantFieldBounds"/>.</param>
    /// <param name="upper">The upper field limit from <see cref="GetQuantFieldBounds"/>.</param>
    /// <param name="initialQuantField">The field before the first refinement.</param>
    /// <param name="tileDistanceMap">The transform distances from <see cref="ComputeTileDistanceMap"/>.</param>
    /// <param name="quantField">The field to refine.</param>
    /// <remarks>
    /// The loop is: <see cref="AdjustQuantField"/> on the whole frame, copy the initial field, <see cref="GetQuantFieldBounds"/>; then for
    /// each iteration: <see cref="SetQuantField"/>, quantize, decode the frame, compare it with butteraugli,
    /// <see cref="ComputeTileDistanceMap"/> and this method. A final <see cref="SetQuantField"/> ends the loop.
    /// </remarks>
    public static void RefineQuantField(
        int iteration,
        float distance,
        int globalScale,
        float lower,
        float upper,
        Buffer2D<float> initialQuantField,
        Buffer2D<float> tileDistanceMap,
        Buffer2D<float> quantField)
    {
        float scale = (float)(globalScale / GlobalScaleDenominator);
        float inverseScale = (float)(GlobalScaleDenominator / globalScale);

        // In the first rounds, a low distance lowers the field by the power 0.2 of the distance ratio. Later rounds only raise it.
        double power = iteration < 2 ? .2D : 0D;
        for (int row = 0; row < quantField.Height; row++)
        {
            Span<float> quantRow = quantField.DangerousGetRowSpan(row);
            Span<float> initialRow = initialQuantField.DangerousGetRowSpan(row);
            Span<float> distanceRow = tileDistanceMap.DangerousGetRowSpan(row);
            for (int column = 0; column < quantRow.Length; column++)
            {
                float quant = quantRow[column];

                // In the second round, the field cannot fall far below the initial field. This keeps enough AC precision
                // to reduce the oscillations that the DC reconstruction causes.
                if (iteration == 1)
                {
                    double limit = (.4D * quant) + (.6D * initialRow[column]);
                    if (quant < limit)
                    {
                        quant = Math.Clamp((float)limit, lower, upper);
                    }
                }

                float ratio = distanceRow[column] / distance;
                if (ratio > 1F)
                {
                    // Raise the field by the ratio. When that does not change the raw quantizer, raise it by one quantizer step.
                    float old = quant;
                    quant *= ratio;
                    if (MathF.Round(old * inverseScale, MidpointRounding.AwayFromZero) == MathF.Round(quant * inverseScale, MidpointRounding.AwayFromZero))
                    {
                        quant = old + scale;
                    }
                }
                else if (power != 0D)
                {
                    quant = (float)(quant * Math.Pow(ratio, power));
                }

                quantRow[column] = Math.Max(lower, Math.Min(quant, upper));
            }
        }
    }

    /// <summary>
    /// Quantizes the AC coefficients of one transform: Y first, then the X and B residuals after chroma from luma.
    /// </summary>
    /// <param name="effort">The encoder effort. Effort 5 and up adjusts the quantizer and the Y dead zone.</param>
    /// <param name="strategy">The raw transform strategy, from zero through 26.</param>
    /// <param name="coefficients">
    /// Three contiguous X, Y and B planes in the transform layout, each with 64 values per covered block. On return, the Y plane holds
    /// the reconstructed Y coefficients, and the X and B planes hold the residuals after chroma from luma.
    /// </param>
    /// <param name="weights">The three forward weight planes of the strategy, in the same layout.</param>
    /// <param name="dequantizationY">The Y reciprocal weight plane of the strategy.</param>
    /// <param name="globalScale">The global scale with sixteen fraction bits.</param>
    /// <param name="matrixMultipliers">The X and B matrix scale multipliers, 1.25 to the power of the encoded scale minus two.</param>
    /// <param name="correlation">The Y-to-X and Y-to-B correlations of the color tile.</param>
    /// <param name="quantizer">The raw AC quantizer of the transform. Effort 5 and up can change it; store the result in the raw field.</param>
    /// <param name="quantized">The three quantized planes in X, Y, B order. The lowest-frequency positions are not AC values.</param>
    public static void QuantizeVarblock(
        int effort,
        byte strategy,
        Span<float> coefficients,
        ReadOnlySpan<float> weights,
        ReadOnlySpan<float> dequantizationY,
        int globalScale,
        Vector2 matrixMultipliers,
        Vector2 correlation,
        ref int quantizer,
        Span<int> quantized)
    {
        int coveredX = JxlCoefficientOrder.StrategyWidths[strategy];
        int coveredY = JxlCoefficientOrder.StrategyHeights[strategy];
        int columns = Math.Max(coveredX, coveredY);
        int rows = Math.Min(coveredX, coveredY);
        int size = 64 * columns * rows;
        float scale = (float)(globalScale / GlobalScaleDenominator);
        InlineArray4<float> thresholdStorage = default;
        Span<float> thresholdsY = thresholdStorage;

        if (UsesQuantAdjustment(effort))
        {
            // Each component proposes a quantizer from the same start value, in Y, X, B order. The transform uses the largest one.
            // Only the Y dead zone thresholds of this step are kept.
            InlineArray4<float> adjustedStorage = default;
            Span<float> adjusted = adjustedStorage;
            int original = quantizer;
            int largest = 0;
            for (int step = 0; step < 3; step++)
            {
                int component = step == 0 ? 1 : step == 1 ? 0 : 2;
                float multiplier = component == 0 ? matrixMultipliers.X : component == 2 ? matrixMultipliers.Y : 1F;
                adjusted[0] = .58F;
                adjusted[1] = adjusted[2] = adjusted[3] = .64F;
                int proposal = original;
                AdjustQuantBlockAc(
                    component,
                    multiplier,
                    strategy,
                    columns,
                    rows,
                    adjusted,
                    coefficients.Slice(component * size, size),
                    weights.Slice(component * size, size),
                    scale,
                    ref proposal);

                if (component == 1)
                {
                    adjusted.CopyTo(thresholdsY);
                }

                largest = Math.Max(proposal, largest);
            }

            quantizer = largest;
        }
        else
        {
            thresholdsY[0] = .56F;
            thresholdsY[1] = thresholdsY[2] = thresholdsY[3] = .62F;
        }

        Span<float> x = coefficients[..size];
        Span<float> y = coefficients.Slice(size, size);
        Span<float> b = coefficients.Slice(2 * size, size);
        float quantScale = scale * quantizer;
        QuantizeBlockAc(y, weights.Slice(size, size), quantScale, columns, rows, thresholdsY, quantized.Slice(size, size));

        // Reconstruct Y as the decoder does with the shared JxlQuantization.DequantizeAc.
        // Then remove the correlated Y part from X and B. Each lane holds one coefficient position.
        Vector4 bias = JxlQuantization.DefaultBias;
        float inverseStep = (float)(GlobalScaleDenominator / globalScale) / quantizer;
        ref int quantizedY = ref MemoryMarshal.GetReference(quantized.Slice(size, size));
        ref float dequantization = ref MemoryMarshal.GetReference(dequantizationY);
        ref float inputX = ref MemoryMarshal.GetReference(x);
        ref float inputY = ref MemoryMarshal.GetReference(y);
        ref float inputB = ref MemoryMarshal.GetReference(b);
        int i = 0;
        if (Vector512.IsHardwareAccelerated)
        {
            nuint vectors = (size - i).Vector512Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector512<float>.Count)
            {
                Vector512<float> reconstructed = JxlQuantization.DequantizeAc(
                    Vector512.LoadUnsafe(ref quantizedY, (nuint)i), Vector512.LoadUnsafe(ref dequantization, (nuint)i), inverseStep, bias.Y, bias.W);

                reconstructed.StoreUnsafe(ref inputY, (nuint)i);
                Vector512<float> valueX = Vector512.LoadUnsafe(ref inputX, (nuint)i);
                Vector512<float> valueB = Vector512.LoadUnsafe(ref inputB, (nuint)i);
                Vector512.MultiplyAddEstimate(Vector512.Create(-correlation.X), reconstructed, valueX).StoreUnsafe(ref inputX, (nuint)i);
                Vector512.MultiplyAddEstimate(Vector512.Create(-correlation.Y), reconstructed, valueB).StoreUnsafe(ref inputB, (nuint)i);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint vectors = (size - i).Vector256Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector256<float>.Count)
            {
                Vector256<float> reconstructed = JxlQuantization.DequantizeAc(
                    Vector256.LoadUnsafe(ref quantizedY, (nuint)i), Vector256.LoadUnsafe(ref dequantization, (nuint)i), inverseStep, bias.Y, bias.W);

                reconstructed.StoreUnsafe(ref inputY, (nuint)i);
                Vector256<float> valueX = Vector256.LoadUnsafe(ref inputX, (nuint)i);
                Vector256<float> valueB = Vector256.LoadUnsafe(ref inputB, (nuint)i);
                Vector256.MultiplyAddEstimate(Vector256.Create(-correlation.X), reconstructed, valueX).StoreUnsafe(ref inputX, (nuint)i);
                Vector256.MultiplyAddEstimate(Vector256.Create(-correlation.Y), reconstructed, valueB).StoreUnsafe(ref inputB, (nuint)i);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint vectors = (size - i).Vector128Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector128<float>.Count)
            {
                Vector128<float> reconstructed = JxlQuantization.DequantizeAc(
                    Vector128.LoadUnsafe(ref quantizedY, (nuint)i), Vector128.LoadUnsafe(ref dequantization, (nuint)i), inverseStep, bias.Y, bias.W);

                reconstructed.StoreUnsafe(ref inputY, (nuint)i);
                Vector128<float> valueX = Vector128.LoadUnsafe(ref inputX, (nuint)i);
                Vector128<float> valueB = Vector128.LoadUnsafe(ref inputB, (nuint)i);
                Vector128.MultiplyAddEstimate(Vector128.Create(-correlation.X), reconstructed, valueX).StoreUnsafe(ref inputX, (nuint)i);
                Vector128.MultiplyAddEstimate(Vector128.Create(-correlation.Y), reconstructed, valueB).StoreUnsafe(ref inputB, (nuint)i);
            }
        }

        for (; i < size; i++)
        {
            float reconstructed = JxlQuantization.DequantizeAc(
                Unsafe.Add(ref quantizedY, (nuint)i), Unsafe.Add(ref dequantization, (nuint)i), inverseStep, bias.Y, bias.W);

            Unsafe.Add(ref inputY, (nuint)i) = reconstructed;
            Unsafe.Add(ref inputX, (nuint)i) = float.MultiplyAddEstimate(-correlation.X, reconstructed, Unsafe.Add(ref inputX, (nuint)i));
            Unsafe.Add(ref inputB, (nuint)i) = float.MultiplyAddEstimate(-correlation.Y, reconstructed, Unsafe.Add(ref inputB, (nuint)i));
        }

        // X and B use fixed dead zones. Transforms of four or more blocks lower them, down to 0.5.
        for (int component = 0; component < 3; component += 2)
        {
            Span<float> thresholds = thresholdStorage;
            thresholds[0] = .58F;
            thresholds[1] = thresholds[2] = thresholds[3] = .62F;
            if (columns * rows >= 4)
            {
                for (int k = 0; k < 4; k++)
                {
                    thresholds[k] = MathF.Max(thresholds[k] - (.00744F * columns * rows), .5F);
                }
            }

            float multiplier = component == 0 ? matrixMultipliers.X : matrixMultipliers.Y;
            QuantizeBlockAc(
                coefficients.Slice(component * size, size),
                weights.Slice(component * size, size),
                quantScale * multiplier,
                columns,
                rows,
                thresholds,
                quantized.Slice(component * size, size));
        }
    }

    /// <summary>
    /// Quantizes one component of a transform with a dead zone per frequency quadrant.
    /// </summary>
    /// <param name="input">The coefficients in the transform layout.</param>
    /// <param name="weights">The forward weights.</param>
    /// <param name="multiplier">The quantizer scale times the matrix multiplier.</param>
    /// <param name="columns">The longer transform dimension in blocks.</param>
    /// <param name="rows">The shorter transform dimension in blocks.</param>
    /// <param name="thresholds">The dead zones of the top-left, top-right, bottom-left and bottom-right frequency quadrants.</param>
    /// <param name="output">The quantized values.</param>
    private static void QuantizeBlockAc(
        ReadOnlySpan<float> input,
        ReadOnlySpan<float> weights,
        float multiplier,
        int columns,
        int rows,
        ReadOnlySpan<float> thresholds,
        Span<int> output)
    {
        int width = 8 * columns;
        int half = 4 * columns;
        for (int row = 0; row < 8 * rows; row++)
        {
            // Each half row is in one frequency quadrant, so one threshold serves the whole run.
            int quadrant = row >= 4 * rows ? 2 : 0;
            int offset = row * width;
            JxlQuantization.QuantizeAc(input.Slice(offset, half), weights.Slice(offset, half), multiplier, thresholds[quadrant], output.Slice(offset, half));
            int right = offset + half;
            JxlQuantization.QuantizeAc(input.Slice(right, half), weights.Slice(right, half), multiplier, thresholds[quadrant + 1], output.Slice(right, half));
        }
    }

    /// <summary>
    /// Adjusts the quantizer and the dead zones of one component of a transform from its quantization error and its high frequencies.
    /// </summary>
    /// <param name="component">The component: 0 for X, 1 for Y, 2 for B.</param>
    /// <param name="matrixMultiplier">The matrix scale multiplier of the component.</param>
    /// <param name="strategy">The raw transform strategy.</param>
    /// <param name="columns">The longer transform dimension in blocks.</param>
    /// <param name="rows">The shorter transform dimension in blocks.</param>
    /// <param name="thresholds">The four quadrant dead zones. The method can change them.</param>
    /// <param name="input">The component coefficients.</param>
    /// <param name="weights">The component forward weights.</param>
    /// <param name="scale">The global scale in coefficient units.</param>
    /// <param name="quantizer">The raw AC quantizer to adjust.</param>
    private static void AdjustQuantBlockAc(
        int component,
        float matrixMultiplier,
        byte strategy,
        int columns,
        int rows,
        Span<float> thresholds,
        ReadOnlySpan<float> input,
        ReadOnlySpan<float> weights,
        float scale,
        ref int quantizer)
    {
        // Small transforms do not get adjustments. The adjustments fix issues of larger transforms and the
        // blockiness of DCT8 blocks with few nonzero values.
        if (((PartialStrategies >> strategy) & 1) != 0)
        {
            return;
        }

        float quantScale = scale * quantizer;
        int area = columns * rows;
        if (area > 1)
        {
            float reduction = Math.Clamp(.003F * area, 0F, .08F);
            for (int k = 0; k < 4; k++)
            {
                thresholds[k] = MathF.Max(thresholds[k] - reduction, .54F);
            }
        }

        // Collect the statistics in runs. A run is part of a half row, so it is in one frequency quadrant, and it is
        // either fully inside or fully outside the highest-frequency border. The lowest-frequency positions are skipped.
        InlineArray4<float> nonZeroStorage = default;
        InlineArray4<float> maxErrorStorage = default;
        Span<float> nonZeros = nonZeroStorage;
        Span<float> maxErrors = maxErrorStorage;
        float errorSum = 0F;
        float highestSum = 0F;
        int width = 8 * columns;
        int half = 4 * columns;
        int lastRow = (8 * rows) - 1;
        for (int row = 0; row <= lastRow; row++)
        {
            int offset = row * width;
            ReadOnlySpan<float> rowInput = input.Slice(offset, width);
            ReadOnlySpan<float> rowWeights = weights.Slice(offset, width);
            bool bottom = row >= 4 * rows;
            int quadrant = bottom ? 2 : 0;
            int start = row < rows ? columns : 0;
            RunStatistics statistics = default;

            AccumulateRun(rowInput[start..half], rowWeights[start..half], quantScale, matrixMultiplier, thresholds[quadrant], ref statistics);
            MergeRun(ref statistics, quadrant, nonZeros, maxErrors, ref errorSum);

            if (!bottom)
            {
                statistics = default;
                AccumulateRun(rowInput[half..], rowWeights[half..], quantScale, matrixMultiplier, thresholds[1], ref statistics);
                MergeRun(ref statistics, 1, nonZeros, maxErrors, ref errorSum);
                continue;
            }

            // In the bottom-right quadrant, the highest frequencies are the last row, the last column, and the
            // corner at or after 7/8 of both axes.
            int split = row == lastRow ? half : row >= 7 * rows ? 7 * columns : width - 1;
            statistics = default;
            AccumulateRun(rowInput[half..split], rowWeights[half..split], quantScale, matrixMultiplier, thresholds[3], ref statistics);
            MergeRun(ref statistics, 3, nonZeros, maxErrors, ref errorSum);

            statistics = default;
            AccumulateRun(rowInput[split..], rowWeights[split..], quantScale, matrixMultiplier, thresholds[3], ref statistics);
            MergeRun(ref statistics, 3, nonZeros, maxErrors, ref errorSum);
            highestSum += statistics.Highest;
        }

        float valueSum = ((nonZeros[0] + nonZeros[1]) + nonZeros[2]) + nonZeros[3];

        // A flat Y block with a large rounding error in an empty quadrant gets one more quantizer step. The dead zone of that
        // quadrant is set just below its largest error, so that the value survives.
        if (component == 1 && valueSum * 8 < area)
        {
            const double limit = .46D;
            const double multiplier = .9999D;
            int original = quantizer;
            int raised = quantizer;
            for (int k = 1; k < 4; k++)
            {
                if (nonZeros[k] == 0F && maxErrors[k] > limit)
                {
                    raised = original + 1;
                    break;
                }
            }

            quantizer = raised;
            if (nonZeros[3] == 0F && maxErrors[3] > limit)
            {
                thresholds[3] = (float)(multiplier * maxErrors[3] * raised / original);
            }
            else if ((nonZeros[1] == 0F && maxErrors[1] > limit) || (nonZeros[2] == 0F && maxErrors[2] > limit))
            {
                thresholds[1] = (float)(multiplier * Math.Max(maxErrors[1], maxErrors[2]) * raised / original);
                thresholds[2] = thresholds[1];
            }
            else if (nonZeros[0] == 0F && maxErrors[0] > limit)
            {
                thresholds[0] = (float)(multiplier * maxErrors[0] * raised / original);
            }
        }

        // High-frequency patterns without medium-frequency masking need more precision.
        float all = valueSum + 1;
        float highestMultiplier = component == 0 ? 70F : component == 1 ? 30F : 60F;
        if (highestMultiplier * highestSum >= all)
        {
            quantizer = Math.Min((int)(quantizer + (highestMultiplier * highestSum / all)), MaximumQuantizer - 1);
        }

        // A flat DCT8 block gets one more step. This reduces visible block boundaries.
        if (strategy == 0 && valueSum < 11)
        {
            quantizer = Math.Min(quantizer + 1, MaximumQuantizer - 1);
        }

        // A large transform with a large total rounding error gets up to two more steps.
        errorSum = (float)(errorSum * QuantNormalizer);
        float normalizedValues = (float)(valueSum * QuantNormalizer);
        if (strategy >= 4)
        {
            int family = strategy is 10 or 11 ? 1 : strategy == 4 ? 0 : strategy == 5 ? 2 : 3;
            int index = (3 * family) + component;
            double expected = (LargeTransformAreaMultipliers[index] * area * 64) + (LargeTransformValueMultipliers[index] * normalizedValues);
            int step = Math.Clamp((int)(errorSum / expected), 0, 2);
            if (errorSum > expected)
            {
                quantizer = Math.Min(quantizer + step, MaximumQuantizer - 1);
            }
        }

        // Reduce the quantizer in highly active areas, down to half of its value and at least four.
        float minimumNonZeros = Math.Min(Math.Min(nonZeros[0], nonZeros[1]), Math.Min(nonZeros[2], nonZeros[3]));
        int activity = 15;
        if (minimumNonZeros < 15F * area)
        {
            activity = ((int)minimumNonZeros + (area / 2)) / area;
        }

        if (component == 1)
        {
            for (int k = 1; k < 4; k++)
            {
                thresholds[k] = (float)(thresholds[k] + (.01D * activity));
            }
        }

        quantizer = Math.Max(quantizer - activity, Math.Max(4, quantizer / 2));
    }

    /// <summary>
    /// Adds the statistics of one run to its quadrant and to the error sum.
    /// </summary>
    /// <param name="statistics">The run statistics.</param>
    /// <param name="quadrant">The frequency quadrant of the run.</param>
    /// <param name="nonZeros">The sum of nonzero magnitudes of each quadrant.</param>
    /// <param name="maxErrors">The largest error of a zero value in each quadrant.</param>
    /// <param name="errorSum">The total rounding error.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void MergeRun(ref RunStatistics statistics, int quadrant, Span<float> nonZeros, Span<float> maxErrors, ref float errorSum)
    {
        errorSum += statistics.Error;
        nonZeros[quadrant] += statistics.Values;
        maxErrors[quadrant] = MathF.Max(maxErrors[quadrant], statistics.MaxZeroError);
    }

    /// <summary>
    /// Collects the quantization statistics of one run with one dead zone.
    /// </summary>
    /// <param name="input">The coefficients.</param>
    /// <param name="weights">The forward weights.</param>
    /// <param name="quantScale">The global scale times the quantizer.</param>
    /// <param name="matrixMultiplier">The matrix scale multiplier.</param>
    /// <param name="threshold">The dead zone.</param>
    /// <param name="statistics">The statistics to add to.</param>
    private static void AccumulateRun(
        ReadOnlySpan<float> input,
        ReadOnlySpan<float> weights,
        float quantScale,
        float matrixMultiplier,
        float threshold,
        ref RunStatistics statistics)
    {
        int count = input.Length;
        ref float coefficient = ref MemoryMarshal.GetReference(input);
        ref float weight = ref MemoryMarshal.GetReference(weights);
        int i = 0;

        // Each lane quantizes one position: value = coefficient * ((weight * quantScale) * matrixMultiplier), and q is zero
        // below the dead zone, else the nearest even integer. Lanes collect |value - q|, |q|, the largest error where q is
        // zero, and |value| where q is nonzero. Each width reduces its lanes once; the scalar remainder adds the same terms.
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<float> errors = Vector512<float>.Zero;
            Vector512<float> values = Vector512<float>.Zero;
            Vector512<float> zeroErrors = Vector512<float>.Zero;
            Vector512<float> highest = Vector512<float>.Zero;
            nuint vectors = (count - i).Vector512Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector512<float>.Count)
            {
                Vector512<float> scaled = (Vector512.LoadUnsafe(ref weight, (nuint)i) * Vector512.Create(quantScale)) * Vector512.Create(matrixMultiplier);
                Vector512<float> value = Vector512.LoadUnsafe(ref coefficient, (nuint)i) * scaled;
                Vector512<float> magnitude = Vector512.Abs(value);
                Vector512<float> zero = Vector512.LessThan(magnitude, Vector512.Create(threshold));
                Vector512<float> quantized = Vector512.ConditionalSelect(zero, Vector512<float>.Zero, Vector512.Round(value));
                Vector512<float> error = Vector512.Abs(value - quantized);
                Vector512<float> isZero = Vector512.Equals(quantized, Vector512<float>.Zero);
                errors += error;
                values += Vector512.Abs(quantized);
                zeroErrors = Vector512.Max(zeroErrors, Vector512.ConditionalSelect(isZero, error, Vector512<float>.Zero));
                highest += Vector512.ConditionalSelect(isZero, Vector512<float>.Zero, magnitude);
            }

            statistics.Error += Vector512.Sum(errors);
            statistics.Values += Vector512.Sum(values);
            statistics.MaxZeroError = MathF.Max(statistics.MaxZeroError, HorizontalMax(Vector256.Max(zeroErrors.GetLower(), zeroErrors.GetUpper())));
            statistics.Highest += Vector512.Sum(highest);
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<float> errors = Vector256<float>.Zero;
            Vector256<float> values = Vector256<float>.Zero;
            Vector256<float> zeroErrors = Vector256<float>.Zero;
            Vector256<float> highest = Vector256<float>.Zero;
            nuint vectors = (count - i).Vector256Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector256<float>.Count)
            {
                Vector256<float> scaled = (Vector256.LoadUnsafe(ref weight, (nuint)i) * Vector256.Create(quantScale)) * Vector256.Create(matrixMultiplier);
                Vector256<float> value = Vector256.LoadUnsafe(ref coefficient, (nuint)i) * scaled;
                Vector256<float> magnitude = Vector256.Abs(value);
                Vector256<float> zero = Vector256.LessThan(magnitude, Vector256.Create(threshold));
                Vector256<float> quantized = Vector256.ConditionalSelect(zero, Vector256<float>.Zero, Vector256.Round(value));
                Vector256<float> error = Vector256.Abs(value - quantized);
                Vector256<float> isZero = Vector256.Equals(quantized, Vector256<float>.Zero);
                errors += error;
                values += Vector256.Abs(quantized);
                zeroErrors = Vector256.Max(zeroErrors, Vector256.ConditionalSelect(isZero, error, Vector256<float>.Zero));
                highest += Vector256.ConditionalSelect(isZero, Vector256<float>.Zero, magnitude);
            }

            statistics.Error += Vector256.Sum(errors);
            statistics.Values += Vector256.Sum(values);
            statistics.MaxZeroError = MathF.Max(statistics.MaxZeroError, HorizontalMax(zeroErrors));
            statistics.Highest += Vector256.Sum(highest);
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<float> errors = Vector128<float>.Zero;
            Vector128<float> values = Vector128<float>.Zero;
            Vector128<float> zeroErrors = Vector128<float>.Zero;
            Vector128<float> highest = Vector128<float>.Zero;
            nuint vectors = (count - i).Vector128Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector128<float>.Count)
            {
                Vector128<float> scaled = (Vector128.LoadUnsafe(ref weight, (nuint)i) * Vector128.Create(quantScale)) * Vector128.Create(matrixMultiplier);
                Vector128<float> value = Vector128.LoadUnsafe(ref coefficient, (nuint)i) * scaled;
                Vector128<float> magnitude = Vector128.Abs(value);
                Vector128<float> zero = Vector128.LessThan(magnitude, Vector128.Create(threshold));
                Vector128<float> quantized = Vector128.ConditionalSelect(zero, Vector128<float>.Zero, Vector128.Round(value));
                Vector128<float> error = Vector128.Abs(value - quantized);
                Vector128<float> isZero = Vector128.Equals(quantized, Vector128<float>.Zero);
                errors += error;
                values += Vector128.Abs(quantized);
                zeroErrors = Vector128.Max(zeroErrors, Vector128.ConditionalSelect(isZero, error, Vector128<float>.Zero));
                highest += Vector128.ConditionalSelect(isZero, Vector128<float>.Zero, magnitude);
            }

            statistics.Error += Vector128.Sum(errors);
            statistics.Values += Vector128.Sum(values);
            statistics.MaxZeroError = MathF.Max(statistics.MaxZeroError, HorizontalMax(zeroErrors));
            statistics.Highest += Vector128.Sum(highest);
        }

        for (; i < count; i++)
        {
            float value = Unsafe.Add(ref coefficient, (nuint)i) * ((Unsafe.Add(ref weight, (nuint)i) * quantScale) * matrixMultiplier);
            float magnitude = MathF.Abs(value);
            float quantized = magnitude < threshold ? 0F : MathF.Round(value);
            float error = MathF.Abs(value - quantized);
            statistics.Error += error;
            statistics.Values += MathF.Abs(quantized);
            if (quantized == 0F)
            {
                statistics.MaxZeroError = MathF.Max(statistics.MaxZeroError, error);
            }
            else
            {
                statistics.Highest += magnitude;
            }
        }
    }

    /// <summary>
    /// Gets the largest lane of a vector.
    /// </summary>
    /// <param name="value">The vector.</param>
    /// <returns>The largest lane.</returns>
    private static float HorizontalMax(Vector256<float> value) => HorizontalMax(Vector128.Max(value.GetLower(), value.GetUpper()));

    /// <inheritdoc cref="HorizontalMax(Vector256{float})" />
    private static float HorizontalMax(Vector128<float> value)
        => MathF.Max(MathF.Max(value.GetElement(0), value.GetElement(1)), MathF.Max(value.GetElement(2), value.GetElement(3)));

    /// <summary>
    /// Finds the value at a position of the sorted order, as nth_element does, with a Hoare quickselect.
    /// </summary>
    /// <param name="values">The values. The method reorders them.</param>
    /// <param name="position">The position in sorted order.</param>
    /// <returns>The value at the position.</returns>
    private static float SelectNth(Span<float> values, int position)
    {
        int left = 0;
        int right = values.Length - 1;
        while (left < right)
        {
            // After the partition, [left, j] holds values not above the pivot, [i, right] values not below it,
            // and any position between j and i holds the pivot itself.
            float pivot = values[(left + right) >>> 1];
            int i = left;
            int j = right;
            while (i <= j)
            {
                while (values[i] < pivot)
                {
                    i++;
                }

                while (values[j] > pivot)
                {
                    j--;
                }

                if (i <= j)
                {
                    (values[i], values[j]) = (values[j], values[i]);
                    i++;
                    j--;
                }
            }

            if (position <= j)
            {
                right = j;
            }
            else if (position >= i)
            {
                left = i;
            }
            else
            {
                break;
            }
        }

        return values[position];
    }

    /// <summary>
    /// Sums the 16th powers of a row segment.
    /// </summary>
    /// <param name="values">The distances.</param>
    /// <returns>The sum of value^16.</returns>
    private static float SumPower16(ReadOnlySpan<float> values)
    {
        int count = values.Length;
        ref float source = ref MemoryMarshal.GetReference(values);
        float sum = 0F;
        int i = 0;

        // Each lane squares its value four times. Lane sums are added once per width. The reference adds the powers one by one,
        // so the sum can differ from it in the last bits.
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<float> sums = Vector512<float>.Zero;
            nuint vectors = (count - i).Vector512Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector512<float>.Count)
            {
                Vector512<float> value = Vector512.LoadUnsafe(ref source, (nuint)i);
                value *= value;
                value *= value;
                value *= value;
                sums += value * value;
            }

            sum += Vector512.Sum(sums);
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<float> sums = Vector256<float>.Zero;
            nuint vectors = (count - i).Vector256Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector256<float>.Count)
            {
                Vector256<float> value = Vector256.LoadUnsafe(ref source, (nuint)i);
                value *= value;
                value *= value;
                value *= value;
                sums += value * value;
            }

            sum += Vector256.Sum(sums);
        }

        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<float> sums = Vector128<float>.Zero;
            nuint vectors = (count - i).Vector128Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector128<float>.Count)
            {
                Vector128<float> value = Vector128.LoadUnsafe(ref source, (nuint)i);
                value *= value;
                value *= value;
                value *= value;
                sums += value * value;
            }

            sum += Vector128.Sum(sums);
        }

        for (; i < count; i++)
        {
            float value = Unsafe.Add(ref source, (nuint)i);
            value *= value;
            value *= value;
            value *= value;
            sum += value * value;
        }

        return sum;
    }

    /// <summary>
    /// Computes the pixel mask and the masking differences of one Y row.
    /// </summary>
    /// <param name="up">The row above, or the row itself at the top edge.</param>
    /// <param name="center">The row.</param>
    /// <param name="down">The row below, or the row itself at the bottom edge.</param>
    /// <param name="mask">The unblurred pixel mask.</param>
    /// <param name="differences">The masking differences. They are added to the values when <paramref name="accumulate"/> is set.</param>
    /// <param name="accumulate">Whether the row is not the first row of a 4-by-4 cell row.</param>
    /// <param name="maskingMultiplier">The square root of the masking multiplier.</param>
    private static void ProcessLuminanceRow(
        ReadOnlySpan<float> up,
        ReadOnlySpan<float> center,
        ReadOnlySpan<float> down,
        Span<float> mask,
        Span<float> differences,
        bool accumulate,
        float maskingMultiplier)
    {
        int width = center.Length;
        ref float above = ref MemoryMarshal.GetReference(up);
        ref float middle = ref MemoryMarshal.GetReference(center);
        ref float below = ref MemoryMarshal.GetReference(down);
        ref float maskOutput = ref MemoryMarshal.GetReference(mask);
        ref float differenceOutput = ref MemoryMarshal.GetReference(differences);

        // The left neighbor of the first column is the column itself.
        ProcessLuminance(above, middle, middle, Unsafe.Add(ref middle, (nuint)1), below, accumulate, maskingMultiplier, ref maskOutput, ref differenceOutput);
        int x = 1;

        // Each lane computes one pixel from its four neighbors. Vector loads read x - 1 through x + N, so the vector loops stop
        // before the last column. The scalar loop handles the remainder and clamps the right neighbor of the last column.
        // The vector and scalar forms differ only in the order of the four-neighbor sum of the masking difference, as in the reference.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint vectors = (width - 1 - x).Vector512Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, x += Vector512<float>.Count)
            {
                ProcessLuminance(
                    Vector512.LoadUnsafe(ref above, (nuint)x),
                    Vector512.LoadUnsafe(ref middle, (nuint)(x - 1)),
                    Vector512.LoadUnsafe(ref middle, (nuint)x),
                    Vector512.LoadUnsafe(ref middle, (nuint)(x + 1)),
                    Vector512.LoadUnsafe(ref below, (nuint)x),
                    maskingMultiplier,
                    out Vector512<float> maskValue,
                    out Vector512<float> difference);

                maskValue.StoreUnsafe(ref maskOutput, (nuint)x);
                if (accumulate)
                {
                    difference += Vector512.LoadUnsafe(ref differenceOutput, (nuint)x);
                }

                difference.StoreUnsafe(ref differenceOutput, (nuint)x);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint vectors = (width - 1 - x).Vector256Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, x += Vector256<float>.Count)
            {
                ProcessLuminance(
                    Vector256.LoadUnsafe(ref above, (nuint)x),
                    Vector256.LoadUnsafe(ref middle, (nuint)(x - 1)),
                    Vector256.LoadUnsafe(ref middle, (nuint)x),
                    Vector256.LoadUnsafe(ref middle, (nuint)(x + 1)),
                    Vector256.LoadUnsafe(ref below, (nuint)x),
                    maskingMultiplier,
                    out Vector256<float> maskValue,
                    out Vector256<float> difference);

                maskValue.StoreUnsafe(ref maskOutput, (nuint)x);
                if (accumulate)
                {
                    difference += Vector256.LoadUnsafe(ref differenceOutput, (nuint)x);
                }

                difference.StoreUnsafe(ref differenceOutput, (nuint)x);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint vectors = (width - 1 - x).Vector128Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, x += Vector128<float>.Count)
            {
                ProcessLuminance(
                    Vector128.LoadUnsafe(ref above, (nuint)x),
                    Vector128.LoadUnsafe(ref middle, (nuint)(x - 1)),
                    Vector128.LoadUnsafe(ref middle, (nuint)x),
                    Vector128.LoadUnsafe(ref middle, (nuint)(x + 1)),
                    Vector128.LoadUnsafe(ref below, (nuint)x),
                    maskingMultiplier,
                    out Vector128<float> maskValue,
                    out Vector128<float> difference);

                maskValue.StoreUnsafe(ref maskOutput, (nuint)x);
                if (accumulate)
                {
                    difference += Vector128.LoadUnsafe(ref differenceOutput, (nuint)x);
                }

                difference.StoreUnsafe(ref differenceOutput, (nuint)x);
            }
        }

        for (; x < width; x++)
        {
            ProcessLuminance(
                Unsafe.Add(ref above, (nuint)x),
                Unsafe.Add(ref middle, (nuint)(x - 1)),
                Unsafe.Add(ref middle, (nuint)x),
                Unsafe.Add(ref middle, (nuint)Math.Min(x + 1, width - 1)),
                Unsafe.Add(ref below, (nuint)x),
                accumulate,
                maskingMultiplier,
                ref Unsafe.Add(ref maskOutput, (nuint)x),
                ref Unsafe.Add(ref differenceOutput, (nuint)x));
        }
    }

    /// <summary>
    /// Computes the pixel mask and the masking difference of one pixel.
    /// </summary>
    /// <param name="up">The pixel above.</param>
    /// <param name="left">The pixel on the left.</param>
    /// <param name="center">The pixel.</param>
    /// <param name="right">The pixel on the right.</param>
    /// <param name="down">The pixel below.</param>
    /// <param name="accumulate">Whether to add the difference to the stored value.</param>
    /// <param name="maskingMultiplier">The square root of the masking multiplier.</param>
    /// <param name="mask">The unblurred pixel mask.</param>
    /// <param name="difference">The masking difference.</param>
    private static void ProcessLuminance(
        float up,
        float left,
        float center,
        float right,
        float down,
        bool accumulate,
        float maskingMultiplier,
        ref float mask,
        ref float difference)
    {
        // The Laplacian is scaled by the ratio of the derivatives of the XYB cube root and the butteraugli gamma.
        // The neighbor sum order is ((down + up) + left) + right, as in the scalar form of the reference.
        float neighborhood = .25F * (((down + up) + left) + right);
        GammaRatioTerms(center + MatchGammaOffset, out float numerator, out float denominator);
        float laplacian = (denominator / numerator) * (center - neighborhood);

        // The pixel mask is 1 / (log(1 + |Laplacian|) + 0.01). Log(1 + x) replaces log1p; the 0.01 offset hides its small-x error.
        mask = 1F / (MathF.Log(1F + MathF.Abs(laplacian)) + .01F);
        float squared = MathF.Min(laplacian * laplacian, DifferenceLimit);
        float value = .25F * MathF.Sqrt(float.MultiplyAddEstimate(squared, maskingMultiplier, MaskingLogOffset));
        difference = accumulate ? difference + value : value;
    }

    /// <inheritdoc cref="ProcessLuminance(float, float, float, float, float, bool, float, ref float, ref float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ProcessLuminance(
        Vector128<float> up,
        Vector128<float> left,
        Vector128<float> center,
        Vector128<float> right,
        Vector128<float> down,
        float maskingMultiplier,
        out Vector128<float> mask,
        out Vector128<float> difference)
    {
        // The reference computes the whole pixel mask with its scalar form, so the mask uses the scalar neighbor sum order
        // ((down + up) + left) + right. The masking difference uses the order (right + left) + (down + up) of its vector loop.
        GammaRatioTerms(center + Vector128.Create(MatchGammaOffset), out Vector128<float> numerator, out Vector128<float> denominator);
        Vector128<float> ratio = denominator / numerator;
        Vector128<float> maskNeighborhood = Vector128.Create(.25F) * (((down + up) + left) + right);
        Vector128<float> maskLaplacian = ratio * (center - maskNeighborhood);
        mask = Vector128<float>.One / (Vector128.Log(Vector128<float>.One + Vector128.Abs(maskLaplacian)) + Vector128.Create(.01F));
        Vector128<float> laplacian = ratio * (center - (Vector128.Create(.25F) * ((right + left) + (down + up))));
        Vector128<float> squared = Vector128.Min(laplacian * laplacian, Vector128.Create(DifferenceLimit));
        Vector128<float> masking = Vector128.MultiplyAddEstimate(squared, Vector128.Create(maskingMultiplier), Vector128.Create(MaskingLogOffset));
        difference = Vector128.Create(.25F) * Vector128.Sqrt(masking);
    }

    /// <inheritdoc cref="ProcessLuminance(float, float, float, float, float, bool, float, ref float, ref float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ProcessLuminance(
        Vector256<float> up,
        Vector256<float> left,
        Vector256<float> center,
        Vector256<float> right,
        Vector256<float> down,
        float maskingMultiplier,
        out Vector256<float> mask,
        out Vector256<float> difference)
    {
        // The reference computes the whole pixel mask with its scalar form, so the mask uses the scalar neighbor sum order
        // ((down + up) + left) + right. The masking difference uses the order (right + left) + (down + up) of its vector loop.
        GammaRatioTerms(center + Vector256.Create(MatchGammaOffset), out Vector256<float> numerator, out Vector256<float> denominator);
        Vector256<float> ratio = denominator / numerator;
        Vector256<float> maskNeighborhood = Vector256.Create(.25F) * (((down + up) + left) + right);
        Vector256<float> maskLaplacian = ratio * (center - maskNeighborhood);
        mask = Vector256<float>.One / (Vector256.Log(Vector256<float>.One + Vector256.Abs(maskLaplacian)) + Vector256.Create(.01F));
        Vector256<float> laplacian = ratio * (center - (Vector256.Create(.25F) * ((right + left) + (down + up))));
        Vector256<float> squared = Vector256.Min(laplacian * laplacian, Vector256.Create(DifferenceLimit));
        Vector256<float> masking = Vector256.MultiplyAddEstimate(squared, Vector256.Create(maskingMultiplier), Vector256.Create(MaskingLogOffset));
        difference = Vector256.Create(.25F) * Vector256.Sqrt(masking);
    }

    /// <inheritdoc cref="ProcessLuminance(float, float, float, float, float, bool, float, ref float, ref float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ProcessLuminance(
        Vector512<float> up,
        Vector512<float> left,
        Vector512<float> center,
        Vector512<float> right,
        Vector512<float> down,
        float maskingMultiplier,
        out Vector512<float> mask,
        out Vector512<float> difference)
    {
        // The reference computes the whole pixel mask with its scalar form, so the mask uses the scalar neighbor sum order
        // ((down + up) + left) + right. The masking difference uses the order (right + left) + (down + up) of its vector loop.
        GammaRatioTerms(center + Vector512.Create(MatchGammaOffset), out Vector512<float> numerator, out Vector512<float> denominator);
        Vector512<float> ratio = denominator / numerator;
        Vector512<float> maskNeighborhood = Vector512.Create(.25F) * (((down + up) + left) + right);
        Vector512<float> maskLaplacian = ratio * (center - maskNeighborhood);
        mask = Vector512<float>.One / (Vector512.Log(Vector512<float>.One + Vector512.Abs(maskLaplacian)) + Vector512.Create(.01F));
        Vector512<float> laplacian = ratio * (center - (Vector512.Create(.25F) * ((right + left) + (down + up))));
        Vector512<float> squared = Vector512.Min(laplacian * laplacian, Vector512.Create(DifferenceLimit));
        Vector512<float> masking = Vector512.MultiplyAddEstimate(squared, Vector512.Create(maskingMultiplier), Vector512.Create(MaskingLogOffset));
        difference = Vector512.Create(.25F) * Vector512.Sqrt(masking);
    }

    /// <summary>
    /// Computes the terms of the ratio between the derivatives of the XYB cube root and the butteraugli gamma.
    /// </summary>
    /// <param name="value">The XYB value. Negative values count as zero.</param>
    /// <param name="numerator">The numerator, 3 * k * v^2 + epsilon.</param>
    /// <param name="denominator">The denominator, m * v^3 + offset.</param>
    /// <remarks>XYB is the cube root of photons, so the gamma derivative of v^3 divided by the cube-root derivative is a rational function of v.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void GammaRatioTerms(float value, out float numerator, out float denominator)
    {
        value = MathF.Max(value, 0F);
        float squared = value * value;
        numerator = float.MultiplyAddEstimate(RatioNumeratorMultiplier, squared, GammaEpsilon);
        denominator = float.MultiplyAddEstimate(RatioDenominatorMultiplier * value, squared, RatioDenominatorOffset);
    }

    /// <inheritdoc cref="GammaRatioTerms(float, out float, out float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void GammaRatioTerms(Vector128<float> value, out Vector128<float> numerator, out Vector128<float> denominator)
    {
        value = Vector128.Max(value, Vector128<float>.Zero);
        Vector128<float> squared = value * value;
        numerator = Vector128.MultiplyAddEstimate(Vector128.Create(RatioNumeratorMultiplier), squared, Vector128.Create(GammaEpsilon));
        denominator = Vector128.MultiplyAddEstimate(Vector128.Create(RatioDenominatorMultiplier) * value, squared, Vector128.Create(RatioDenominatorOffset));
    }

    /// <inheritdoc cref="GammaRatioTerms(float, out float, out float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void GammaRatioTerms(Vector256<float> value, out Vector256<float> numerator, out Vector256<float> denominator)
    {
        value = Vector256.Max(value, Vector256<float>.Zero);
        Vector256<float> squared = value * value;
        numerator = Vector256.MultiplyAddEstimate(Vector256.Create(RatioNumeratorMultiplier), squared, Vector256.Create(GammaEpsilon));
        denominator = Vector256.MultiplyAddEstimate(Vector256.Create(RatioDenominatorMultiplier) * value, squared, Vector256.Create(RatioDenominatorOffset));
    }

    /// <inheritdoc cref="GammaRatioTerms(float, out float, out float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void GammaRatioTerms(Vector512<float> value, out Vector512<float> numerator, out Vector512<float> denominator)
    {
        value = Vector512.Max(value, Vector512<float>.Zero);
        Vector512<float> squared = value * value;
        numerator = Vector512.MultiplyAddEstimate(Vector512.Create(RatioNumeratorMultiplier), squared, Vector512.Create(GammaEpsilon));
        denominator = Vector512.MultiplyAddEstimate(Vector512.Create(RatioDenominatorMultiplier) * value, squared, Vector512.Create(RatioDenominatorOffset));
    }

    /// <summary>
    /// Blurs one row of the pixel mask with the symmetric 5x5 kernel. Rows and columns outside the plane are mirrored.
    /// </summary>
    /// <param name="ring">Five unblurred mask rows. Row r is at slot r mod 5.</param>
    /// <param name="width">The row width, at least eight.</param>
    /// <param name="height">The plane height, at least eight.</param>
    /// <param name="row">The output row. The ring holds rows row - 2 through row + 2 after mirroring.</param>
    /// <param name="destination">The blurred row.</param>
    private static void BlurMaskRow(ReadOnlySpan<float> ring, int width, int height, int row, Span<float> destination)
    {
        // The ring holds unblurred rows, so the output never overlaps a source row.
        JxlSymmetricConvolution.FilterRow(
            ring.Slice((JxlSymmetricConvolution.Mirror(row - 2, height) % 5) * width, width),
            ring.Slice((JxlSymmetricConvolution.Mirror(row - 1, height) % 5) * width, width),
            ring.Slice((row % 5) * width, width),
            ring.Slice((JxlSymmetricConvolution.Mirror(row + 1, height) % 5) * width, width),
            ring.Slice((JxlSymmetricConvolution.Mirror(row + 2, height) % 5) * width, width),
            destination,
            in BlurWeights);
    }

    /// <summary>
    /// Computes the fuzzy erosion of one quarter-resolution row: the weighted four smallest values of each 3x3 neighborhood.
    /// </summary>
    /// <param name="top">The row above, clamped at the plane edge.</param>
    /// <param name="middle">The row.</param>
    /// <param name="bottom">The row below, clamped at the plane edge.</param>
    /// <param name="destination">The eroded row.</param>
    /// <param name="weights">The weights of the smallest through the fourth smallest value.</param>
    private static void ErodeRow(ReadOnlySpan<float> top, ReadOnlySpan<float> middle, ReadOnlySpan<float> bottom, Span<float> destination, Vector4 weights)
    {
        int width = middle.Length;
        ref float above = ref MemoryMarshal.GetReference(top);
        ref float center = ref MemoryMarshal.GetReference(middle);
        ref float below = ref MemoryMarshal.GetReference(bottom);
        ref float output = ref MemoryMarshal.GetReference(destination);

        // Columns outside the row clamp to the edge column.
        output = ErodePixel(ref above, ref center, ref below, 0, 0, Math.Min(1, width - 1), weights);
        int i = 1;

        // Each lane is one output value. A min/max network on whole vectors gives the four smallest of the nine neighbors in sorted
        // order, the same values that the scalar insertion gives. Loads read x - 1 through x + N, so the loops stop before the last column.
        if (Vector512.IsHardwareAccelerated)
        {
            nuint vectors = (width - 1 - i).Vector512Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector512<float>.Count)
            {
                nuint x = (nuint)i;
                Vector512<float> m0 = Vector512.LoadUnsafe(ref center, x);
                Vector512<float> m1 = Vector512.LoadUnsafe(ref center, x - 1);
                Vector512<float> m2 = Vector512.LoadUnsafe(ref center, x + 1);
                Vector512<float> m3 = Vector512.LoadUnsafe(ref above, x - 1);
                Sort(ref m0, ref m1);
                Sort(ref m0, ref m2);
                Sort(ref m0, ref m3);
                Sort(ref m1, ref m2);
                Sort(ref m1, ref m3);
                Sort(ref m2, ref m3);
                Insert(ref m0, ref m1, ref m2, ref m3, Vector512.LoadUnsafe(ref above, x));
                Insert(ref m0, ref m1, ref m2, ref m3, Vector512.LoadUnsafe(ref above, x + 1));
                Insert(ref m0, ref m1, ref m2, ref m3, Vector512.LoadUnsafe(ref below, x - 1));
                Insert(ref m0, ref m1, ref m2, ref m3, Vector512.LoadUnsafe(ref below, x));
                Insert(ref m0, ref m1, ref m2, ref m3, Vector512.LoadUnsafe(ref below, x + 1));
                Vector512<float> sum = (Vector512.Create(weights.X) * m0) + (Vector512.Create(weights.Y) * m1);
                sum = (sum + (Vector512.Create(weights.Z) * m2)) + (Vector512.Create(weights.W) * m3);
                sum.StoreUnsafe(ref output, x);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            nuint vectors = (width - 1 - i).Vector256Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector256<float>.Count)
            {
                nuint x = (nuint)i;
                Vector256<float> m0 = Vector256.LoadUnsafe(ref center, x);
                Vector256<float> m1 = Vector256.LoadUnsafe(ref center, x - 1);
                Vector256<float> m2 = Vector256.LoadUnsafe(ref center, x + 1);
                Vector256<float> m3 = Vector256.LoadUnsafe(ref above, x - 1);
                Sort(ref m0, ref m1);
                Sort(ref m0, ref m2);
                Sort(ref m0, ref m3);
                Sort(ref m1, ref m2);
                Sort(ref m1, ref m3);
                Sort(ref m2, ref m3);
                Insert(ref m0, ref m1, ref m2, ref m3, Vector256.LoadUnsafe(ref above, x));
                Insert(ref m0, ref m1, ref m2, ref m3, Vector256.LoadUnsafe(ref above, x + 1));
                Insert(ref m0, ref m1, ref m2, ref m3, Vector256.LoadUnsafe(ref below, x - 1));
                Insert(ref m0, ref m1, ref m2, ref m3, Vector256.LoadUnsafe(ref below, x));
                Insert(ref m0, ref m1, ref m2, ref m3, Vector256.LoadUnsafe(ref below, x + 1));
                Vector256<float> sum = (Vector256.Create(weights.X) * m0) + (Vector256.Create(weights.Y) * m1);
                sum = (sum + (Vector256.Create(weights.Z) * m2)) + (Vector256.Create(weights.W) * m3);
                sum.StoreUnsafe(ref output, x);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint vectors = (width - 1 - i).Vector128Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector128<float>.Count)
            {
                nuint x = (nuint)i;
                Vector128<float> m0 = Vector128.LoadUnsafe(ref center, x);
                Vector128<float> m1 = Vector128.LoadUnsafe(ref center, x - 1);
                Vector128<float> m2 = Vector128.LoadUnsafe(ref center, x + 1);
                Vector128<float> m3 = Vector128.LoadUnsafe(ref above, x - 1);
                Sort(ref m0, ref m1);
                Sort(ref m0, ref m2);
                Sort(ref m0, ref m3);
                Sort(ref m1, ref m2);
                Sort(ref m1, ref m3);
                Sort(ref m2, ref m3);
                Insert(ref m0, ref m1, ref m2, ref m3, Vector128.LoadUnsafe(ref above, x));
                Insert(ref m0, ref m1, ref m2, ref m3, Vector128.LoadUnsafe(ref above, x + 1));
                Insert(ref m0, ref m1, ref m2, ref m3, Vector128.LoadUnsafe(ref below, x - 1));
                Insert(ref m0, ref m1, ref m2, ref m3, Vector128.LoadUnsafe(ref below, x));
                Insert(ref m0, ref m1, ref m2, ref m3, Vector128.LoadUnsafe(ref below, x + 1));
                Vector128<float> sum = (Vector128.Create(weights.X) * m0) + (Vector128.Create(weights.Y) * m1);
                sum = (sum + (Vector128.Create(weights.Z) * m2)) + (Vector128.Create(weights.W) * m3);
                sum.StoreUnsafe(ref output, x);
            }
        }

        for (; i < width; i++)
        {
            Unsafe.Add(ref output, (nuint)i) = ErodePixel(ref above, ref center, ref below, i, i - 1, Math.Min(i + 1, width - 1), weights);
        }
    }

    /// <summary>
    /// Computes the fuzzy erosion of one quarter-resolution value.
    /// </summary>
    /// <param name="above">The row above.</param>
    /// <param name="center">The row.</param>
    /// <param name="below">The row below.</param>
    /// <param name="x">The column.</param>
    /// <param name="left">The clamped left column.</param>
    /// <param name="right">The clamped right column.</param>
    /// <param name="weights">The weights of the four smallest values.</param>
    /// <returns>The weighted sum of the four smallest neighborhood values.</returns>
    private static float ErodePixel(ref float above, ref float center, ref float below, int x, int left, int right, Vector4 weights)
    {
        float m0 = Unsafe.Add(ref center, (nuint)x);
        float m1 = Unsafe.Add(ref center, (nuint)left);
        float m2 = Unsafe.Add(ref center, (nuint)right);
        float m3 = Unsafe.Add(ref above, (nuint)left);

        // Sort the first four values, then insert the other five neighbors and keep the four smallest.
        Sort(ref m0, ref m1);
        Sort(ref m0, ref m2);
        Sort(ref m0, ref m3);
        Sort(ref m1, ref m2);
        Sort(ref m1, ref m3);
        Sort(ref m2, ref m3);
        Insert(ref m0, ref m1, ref m2, ref m3, Unsafe.Add(ref above, (nuint)x));
        Insert(ref m0, ref m1, ref m2, ref m3, Unsafe.Add(ref above, (nuint)right));
        Insert(ref m0, ref m1, ref m2, ref m3, Unsafe.Add(ref below, (nuint)left));
        Insert(ref m0, ref m1, ref m2, ref m3, Unsafe.Add(ref below, (nuint)x));
        Insert(ref m0, ref m1, ref m2, ref m3, Unsafe.Add(ref below, (nuint)right));
        return (((weights.X * m0) + (weights.Y * m1)) + (weights.Z * m2)) + (weights.W * m3);
    }

    /// <summary>
    /// Orders two values so that the first is not larger.
    /// </summary>
    /// <param name="low">The first value.</param>
    /// <param name="high">The second value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Sort(ref float low, ref float high) => (low, high) = (MathF.Min(low, high), MathF.Max(low, high));

    /// <inheritdoc cref="Sort(ref float, ref float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Sort(ref Vector128<float> low, ref Vector128<float> high) => (low, high) = (Vector128.Min(low, high), Vector128.Max(low, high));

    /// <inheritdoc cref="Sort(ref float, ref float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Sort(ref Vector256<float> low, ref Vector256<float> high) => (low, high) = (Vector256.Min(low, high), Vector256.Max(low, high));

    /// <inheritdoc cref="Sort(ref float, ref float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Sort(ref Vector512<float> low, ref Vector512<float> high) => (low, high) = (Vector512.Min(low, high), Vector512.Max(low, high));

    /// <summary>
    /// Inserts a value into four sorted values and keeps the four smallest.
    /// </summary>
    /// <param name="m0">The smallest value.</param>
    /// <param name="m1">The second smallest value.</param>
    /// <param name="m2">The third smallest value.</param>
    /// <param name="m3">The fourth smallest value.</param>
    /// <param name="value">The value to insert.</param>
    /// <remarks>Each new rank k is max(old rank k - 1, min(old rank k, value)). The updates go from rank 3 down, so they read old values.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Insert(ref float m0, ref float m1, ref float m2, ref float m3, float value)
    {
        m3 = MathF.Max(m2, MathF.Min(m3, value));
        m2 = MathF.Max(m1, MathF.Min(m2, value));
        m1 = MathF.Max(m0, MathF.Min(m1, value));
        m0 = MathF.Min(m0, value);
    }

    /// <inheritdoc cref="Insert(ref float, ref float, ref float, ref float, float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Insert(ref Vector128<float> m0, ref Vector128<float> m1, ref Vector128<float> m2, ref Vector128<float> m3, Vector128<float> value)
    {
        m3 = Vector128.Max(m2, Vector128.Min(m3, value));
        m2 = Vector128.Max(m1, Vector128.Min(m2, value));
        m1 = Vector128.Max(m0, Vector128.Min(m1, value));
        m0 = Vector128.Min(m0, value);
    }

    /// <inheritdoc cref="Insert(ref float, ref float, ref float, ref float, float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Insert(ref Vector256<float> m0, ref Vector256<float> m1, ref Vector256<float> m2, ref Vector256<float> m3, Vector256<float> value)
    {
        m3 = Vector256.Max(m2, Vector256.Min(m3, value));
        m2 = Vector256.Max(m1, Vector256.Min(m2, value));
        m1 = Vector256.Max(m0, Vector256.Min(m1, value));
        m0 = Vector256.Min(m0, value);
    }

    /// <inheritdoc cref="Insert(ref float, ref float, ref float, ref float, float)" />
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Insert(ref Vector512<float> m0, ref Vector512<float> m1, ref Vector512<float> m2, ref Vector512<float> m3, Vector512<float> value)
    {
        m3 = Vector512.Max(m2, Vector512.Min(m3, value));
        m2 = Vector512.Max(m1, Vector512.Min(m2, value));
        m1 = Vector512.Max(m0, Vector512.Min(m1, value));
        m0 = Vector512.Min(m0, value);
    }

    /// <summary>
    /// Adds the gamma, high-frequency and blue terms of one pixel row to the column sums of the block row.
    /// </summary>
    /// <param name="rowX">The X row.</param>
    /// <param name="rowY">The Y row.</param>
    /// <param name="nextY">The next Y row in the block, or the Y row itself in the last block row.</param>
    /// <param name="rowB">The B row.</param>
    /// <param name="gamma">The gamma ratio sums.</param>
    /// <param name="highFrequency">The high-frequency sums.</param>
    /// <param name="blue">The blue excess sums.</param>
    private static void AccumulateModulationRow(
        ReadOnlySpan<float> rowX,
        ReadOnlySpan<float> rowY,
        ReadOnlySpan<float> nextY,
        ReadOnlySpan<float> rowB,
        Span<float> gamma,
        Span<float> highFrequency,
        Span<float> blue)
    {
        int width = rowY.Length;
        ref float inputX = ref MemoryMarshal.GetReference(rowX);
        ref float inputY = ref MemoryMarshal.GetReference(rowY);
        ref float inputNext = ref MemoryMarshal.GetReference(nextY);
        ref float inputB = ref MemoryMarshal.GetReference(rowB);
        ref float gammaSum = ref MemoryMarshal.GetReference(gamma);
        ref float highSum = ref MemoryMarshal.GetReference(highFrequency);
        ref float blueSum = ref MemoryMarshal.GetReference(blue);
        int i = 0;

        // Each lane is one pixel column. The horizontal difference uses the next column, except in the last column of a block,
        // where the lane mask (x & 7) == 7 clears it. Loads read up to x + N, so the loops stop before the last column.
        // The 512-bit and 256-bit loops start at multiples of eight, so their lane mask is the same in every iteration.
        if (Vector512.IsHardwareAccelerated)
        {
            Vector512<float> lastColumn = Vector512.Equals(Vector512<int>.Indices & Vector512.Create(7), Vector512.Create(7)).AsSingle();
            nuint vectors = (width - 1 - i).Vector512Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector512<float>.Count)
            {
                nuint x = (nuint)i;
                Vector512<float> valueX = Vector512.LoadUnsafe(ref inputX, x);
                Vector512<float> valueY = Vector512.LoadUnsafe(ref inputY, x);
                Vector512<float> biasedY = valueY + Vector512.Create(GammaBias);
                GammaRatioTerms(biasedY - valueX, out Vector512<float> numeratorR, out Vector512<float> denominatorR);
                GammaRatioTerms(biasedY + valueX, out Vector512<float> numeratorG, out Vector512<float> denominatorG);
                ((Vector512.LoadUnsafe(ref gammaSum, x) + (numeratorR / denominatorR)) + (numeratorG / denominatorG)).StoreUnsafe(ref gammaSum, x);

                Vector512<float> limit = Vector512.Create(HighFrequencyLimit);
                Vector512<float> horizontal = Vector512.Min(limit, Vector512.Abs(valueY - Vector512.LoadUnsafe(ref inputY, x + 1)));
                Vector512<float> vertical = Vector512.Min(limit, Vector512.Abs(valueY - Vector512.LoadUnsafe(ref inputNext, x)));
                horizontal = Vector512.ConditionalSelect(lastColumn, Vector512<float>.Zero, horizontal);
                ((Vector512.LoadUnsafe(ref highSum, x) + horizontal) + vertical).StoreUnsafe(ref highSum, x);

                Vector512<float> valueB = Vector512.LoadUnsafe(ref inputB, x);
                Vector512<float> effectiveY = (valueY + Vector512.Create(BlueOffset)) + Vector512.Abs(valueX);
                Vector512<float> excess = Vector512.Min(valueB - effectiveY, Vector512.Create(BlueLimit));
                excess = Vector512.ConditionalSelect(Vector512.GreaterThan(valueB, effectiveY), excess, Vector512<float>.Zero);
                (Vector512.LoadUnsafe(ref blueSum, x) + excess).StoreUnsafe(ref blueSum, x);
            }
        }

        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<float> lastColumn = Vector256.Equals(Vector256<int>.Indices & Vector256.Create(7), Vector256.Create(7)).AsSingle();
            nuint vectors = (width - 1 - i).Vector256Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector256<float>.Count)
            {
                nuint x = (nuint)i;
                Vector256<float> valueX = Vector256.LoadUnsafe(ref inputX, x);
                Vector256<float> valueY = Vector256.LoadUnsafe(ref inputY, x);
                Vector256<float> biasedY = valueY + Vector256.Create(GammaBias);
                GammaRatioTerms(biasedY - valueX, out Vector256<float> numeratorR, out Vector256<float> denominatorR);
                GammaRatioTerms(biasedY + valueX, out Vector256<float> numeratorG, out Vector256<float> denominatorG);
                ((Vector256.LoadUnsafe(ref gammaSum, x) + (numeratorR / denominatorR)) + (numeratorG / denominatorG)).StoreUnsafe(ref gammaSum, x);

                Vector256<float> limit = Vector256.Create(HighFrequencyLimit);
                Vector256<float> horizontal = Vector256.Min(limit, Vector256.Abs(valueY - Vector256.LoadUnsafe(ref inputY, x + 1)));
                Vector256<float> vertical = Vector256.Min(limit, Vector256.Abs(valueY - Vector256.LoadUnsafe(ref inputNext, x)));
                horizontal = Vector256.ConditionalSelect(lastColumn, Vector256<float>.Zero, horizontal);
                ((Vector256.LoadUnsafe(ref highSum, x) + horizontal) + vertical).StoreUnsafe(ref highSum, x);

                Vector256<float> valueB = Vector256.LoadUnsafe(ref inputB, x);
                Vector256<float> effectiveY = (valueY + Vector256.Create(BlueOffset)) + Vector256.Abs(valueX);
                Vector256<float> excess = Vector256.Min(valueB - effectiveY, Vector256.Create(BlueLimit));
                excess = Vector256.ConditionalSelect(Vector256.GreaterThan(valueB, effectiveY), excess, Vector256<float>.Zero);
                (Vector256.LoadUnsafe(ref blueSum, x) + excess).StoreUnsafe(ref blueSum, x);
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            nuint vectors = (width - 1 - i).Vector128Count<float>();
            for (nuint vector = 0; vector < vectors; vector++, i += Vector128<float>.Count)
            {
                nuint x = (nuint)i;
                Vector128<float> valueX = Vector128.LoadUnsafe(ref inputX, x);
                Vector128<float> valueY = Vector128.LoadUnsafe(ref inputY, x);
                Vector128<float> biasedY = valueY + Vector128.Create(GammaBias);
                GammaRatioTerms(biasedY - valueX, out Vector128<float> numeratorR, out Vector128<float> denominatorR);
                GammaRatioTerms(biasedY + valueX, out Vector128<float> numeratorG, out Vector128<float> denominatorG);
                ((Vector128.LoadUnsafe(ref gammaSum, x) + (numeratorR / denominatorR)) + (numeratorG / denominatorG)).StoreUnsafe(ref gammaSum, x);

                Vector128<int> columns = Vector128.Create(i) + Vector128<int>.Indices;
                Vector128<float> lastColumn = Vector128.Equals(columns & Vector128.Create(7), Vector128.Create(7)).AsSingle();
                Vector128<float> limit = Vector128.Create(HighFrequencyLimit);
                Vector128<float> horizontal = Vector128.Min(limit, Vector128.Abs(valueY - Vector128.LoadUnsafe(ref inputY, x + 1)));
                Vector128<float> vertical = Vector128.Min(limit, Vector128.Abs(valueY - Vector128.LoadUnsafe(ref inputNext, x)));
                horizontal = Vector128.ConditionalSelect(lastColumn, Vector128<float>.Zero, horizontal);
                ((Vector128.LoadUnsafe(ref highSum, x) + horizontal) + vertical).StoreUnsafe(ref highSum, x);

                Vector128<float> valueB = Vector128.LoadUnsafe(ref inputB, x);
                Vector128<float> effectiveY = (valueY + Vector128.Create(BlueOffset)) + Vector128.Abs(valueX);
                Vector128<float> excess = Vector128.Min(valueB - effectiveY, Vector128.Create(BlueLimit));
                excess = Vector128.ConditionalSelect(Vector128.GreaterThan(valueB, effectiveY), excess, Vector128<float>.Zero);
                (Vector128.LoadUnsafe(ref blueSum, x) + excess).StoreUnsafe(ref blueSum, x);
            }
        }

        for (; i < width; i++)
        {
            nuint x = (nuint)i;
            float valueX = Unsafe.Add(ref inputX, x);
            float valueY = Unsafe.Add(ref inputY, x);
            float biasedY = valueY + GammaBias;
            GammaRatioTerms(biasedY - valueX, out float numeratorR, out float denominatorR);
            GammaRatioTerms(biasedY + valueX, out float numeratorG, out float denominatorG);
            Unsafe.Add(ref gammaSum, x) = (Unsafe.Add(ref gammaSum, x) + (numeratorR / denominatorR)) + (numeratorG / denominatorG);

            // The width is a multiple of eight, so a column with (x & 7) != 7 always has a right neighbor.
            float horizontal = (i & 7) != 7 ? MathF.Min(HighFrequencyLimit, MathF.Abs(valueY - Unsafe.Add(ref inputY, x + 1))) : 0F;
            float vertical = MathF.Min(HighFrequencyLimit, MathF.Abs(valueY - Unsafe.Add(ref inputNext, x)));
            Unsafe.Add(ref highSum, x) = (Unsafe.Add(ref highSum, x) + horizontal) + vertical;

            float valueB = Unsafe.Add(ref inputB, x);
            float effectiveY = (valueY + BlueOffset) + MathF.Abs(valueX);
            Unsafe.Add(ref blueSum, x) += valueB > effectiveY ? MathF.Min(valueB - effectiveY, BlueLimit) : 0F;
        }
    }

    /// <summary>
    /// Converts the eroded masking value and the modulation sums of one block to its quantization value.
    /// </summary>
    /// <param name="erosion">The fuzzy erosion value of the block.</param>
    /// <param name="gammaSum">The sum of the 128 gamma ratios of the block.</param>
    /// <param name="highFrequencySum">The sum of the limited Y differences of the block.</param>
    /// <param name="blueSum">The sum of the limited blue excesses of the block.</param>
    /// <param name="multiplier">The quantization scale times the dampening.</param>
    /// <param name="offset">The constant part of the dampened field.</param>
    /// <returns>The quantization value.</returns>
    private static float ModulateBlock(float erosion, float gammaSum, float highFrequencySum, float blueSum, float multiplier, float offset)
    {
        // The modulations change an exponent. Masking first gives a rational function of the eroded value.
        float value = MathF.Max(erosion * .80061762862741759F, 1E-3F);
        float term2 = 1F / (value + 302.59587815579727F);
        float term3 = 1F / float.MultiplyAddEstimate(value, value, 3.7179635626140772F);
        float term4 = 1F / float.MultiplyAddEstimate(value, value, .25F * 3.7179635626140772F);
        float masking = float.MultiplyAddEstimate(17.35036561631863F, term2, 6.7943250517376494F * term3);
        float exponent = -.7647F + float.MultiplyAddEstimate(9.4708735624378946F, term4, masking);

        // Gamma: the mean ratio of the two cone sums, as a base-two logarithm.
        exponent = float.MultiplyAddEstimate(GammaModulationMultiplier, default(TensorPrimitives_.Log2Operator).Invoke(gammaSum * (.5F / 64F)), exponent);

        // High frequency: more Y detail gives a lower exponent.
        float highFrequency = ((highFrequencySum * HighFrequencyMultiplier) + HighFrequencyOffset) + exponent;

        // Blue: much blue in a dark area gives a higher exponent, but an almost all-blue block does not.
        if (blueSum >= 32 * BlueLimit)
        {
            blueSum = (64 * BlueLimit) - blueSum;
        }

        if (blueSum >= BlueMaximum * BlueLimit)
        {
            blueSum = BlueMaximum * BlueLimit;
        }

        float blueValue = (blueSum * BlueMultiplier) + exponent;
        return (default(TensorPrimitives_.Exp2Operator).Invoke(MathF.Min(highFrequency, blueValue) * 1.442695041F) * multiplier) + offset;
    }

    /// <summary>
    /// Replaces each value with its absolute deviation from the median.
    /// </summary>
    private readonly struct AbsoluteDeviationOperator : TensorPrimitives_.IUnaryOperator
    {
        /// <summary>
        /// The median of the values.
        /// </summary>
        private readonly float median;

        /// <summary>
        /// Initializes a new instance of the <see cref="AbsoluteDeviationOperator"/> struct.
        /// </summary>
        /// <param name="median">The median of the values.</param>
        public AbsoluteDeviationOperator(float median) => this.median = median;

        /// <inheritdoc />
        public float Invoke(float value) => MathF.Abs(value - this.median);

        /// <inheritdoc />
        public Vector128<float> Invoke(Vector128<float> value) => Vector128.Abs(value - Vector128.Create(this.median));

        /// <inheritdoc />
        public Vector256<float> Invoke(Vector256<float> value) => Vector256.Abs(value - Vector256.Create(this.median));

        /// <inheritdoc />
        public Vector512<float> Invoke(Vector512<float> value) => Vector512.Abs(value - Vector512.Create(this.median));
    }

    /// <summary>
    /// Converts quantization field values to raw AC quantizers: round(value / scale), clamped to 1 through 256.
    /// </summary>
    /// <remarks>
    /// Each lane converts one block: multiply by the inverse scale, add one half, clamp to [1, 256], then truncate.
    /// The clamped value is positive, so truncation rounds the unclamped value to nearest.
    /// Every width uses the same operations in the same order as the scalar form, so all widths give the same results.
    /// </remarks>
    private readonly struct RawQuantizerOperator : JxlSampleConverter.IConversionOperator<float, int>
    {
        /// <summary>
        /// The inverse global scale, 65536 / globalScale.
        /// </summary>
        private readonly float inverseScale;

        /// <summary>
        /// Initializes a new instance of the <see cref="RawQuantizerOperator"/> struct.
        /// </summary>
        /// <param name="inverseScale">The inverse global scale, 65536 / globalScale.</param>
        public RawQuantizerOperator(float inverseScale) => this.inverseScale = inverseScale;

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Invoke(float value)
        {
            float scaled = (value * this.inverseScale) + .5F;
            return (int)MathF.Max(1F, MathF.Min(scaled, MaximumQuantizer));
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector128<int> Invoke(Vector128<float> value)
        {
            Vector128<float> scaled = (value * Vector128.Create(this.inverseScale)) + Vector128.Create(.5F);
            return Vector128.ConvertToInt32(Vector128.Max(Vector128<float>.One, Vector128.Min(scaled, Vector128.Create((float)MaximumQuantizer))));
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector256<int> Invoke(Vector256<float> value)
        {
            Vector256<float> scaled = (value * Vector256.Create(this.inverseScale)) + Vector256.Create(.5F);
            return Vector256.ConvertToInt32(Vector256.Max(Vector256<float>.One, Vector256.Min(scaled, Vector256.Create((float)MaximumQuantizer))));
        }

        /// <inheritdoc />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector512<int> Invoke(Vector512<float> value)
        {
            Vector512<float> scaled = (value * Vector512.Create(this.inverseScale)) + Vector512.Create(.5F);
            return Vector512.ConvertToInt32(Vector512.Max(Vector512<float>.One, Vector512.Min(scaled, Vector512.Create((float)MaximumQuantizer))));
        }
    }

    /// <summary>
    /// Holds the quantization statistics of one coefficient run.
    /// </summary>
    private struct RunStatistics
    {
        /// <summary>
        /// The sum of |value - q|.
        /// </summary>
        public float Error;

        /// <summary>
        /// The sum of |q|.
        /// </summary>
        public float Values;

        /// <summary>
        /// The largest |value| where q is zero.
        /// </summary>
        public float MaxZeroError;

        /// <summary>
        /// The sum of |value| where q is nonzero.
        /// </summary>
        public float Highest;
    }
}
