// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Formats.Jxl.Components.Decoder;
using SixLabors.ImageSharp.Memory;

namespace SixLabors.ImageSharp.Formats.Jxl.Components.VarDct;

internal sealed partial class JxlVarDctDecoder
{
    /// <summary>
    /// The negative sigma floor.
    /// The reciprocal uses min(-1e-4, scaledSigma), so its denominator cannot approach zero from below.
    /// </summary>
    private const float MinimumSigmaMagnitude = -1e-4F;

    /// <summary>
    /// Expands chroma and applies shared restoration to this frame's reconstructed float planes.
    /// </summary>
    /// <param name="frame">The coding dimensions and parsed restoration parameters.</param>
    /// <param name="allocator">The tracked allocator for the reusable row window and sigma metadata.</param>
    /// <param name="cancellationToken">The token checked between rows and filter passes.</param>
    public void ApplyRestoration(JxlFrameHeader frame, MemoryAllocator allocator, CancellationToken cancellationToken)
    {
        Size size = frame.CodingSize;
        for (int component = 0; component < 3; component++)
        {
            JxlUpsampler.ExpandChroma(
                this.reconstructedChannels[component],
                this.reconstructedSizes[component],
                size,
                this.horizontalShifts[component],
                this.verticalShifts[component],
                cancellationToken);

            this.reconstructedSizes[component] = size;
        }

        VarDctSigmaSource sigma = new(frame.RestorationFilter, this.Strategies, this.Quantization, this.Sharpness, this.GlobalScale);
        Rectangle bounds = new(Point.Empty, size);
        Buffer2D<float>[] channels = this.reconstructedChannels;
        JxlRestoration.Apply(
            [channels[0].GetRegion(bounds), channels[1].GetRegion(bounds), channels[2].GetRegion(bounds)],
            frame.RestorationFilter,
            sigma,
            allocator,
            cancellationToken);
    }

    /// <summary>
    /// Borrows the prepared restoration workspace for sequential group-row output.
    /// </summary>
    /// <param name="frame">The coding dimensions and parsed restoration parameters.</param>
    /// <returns>The row processor. Its borrowed storage remains owned by this decoder.</returns>
    public JxlRestoration.RowProcessor<VarDctSigmaSource> CreateRestorationRows(JxlFrameHeader frame)
        => new(
            frame.CodingSize,
            frame.RestorationFilter,
            new VarDctSigmaSource(frame.RestorationFilter, this.Strategies, this.Quantization, this.Sharpness, this.GlobalScale),
            this.restorationMemory.Span);

    /// <summary>
    /// Prepares the inverse sigma of each block row from the block metadata of a VarDCT frame.
    /// </summary>
    /// <remarks>
    /// The decoder uses its decoded metadata. The encoder uses its own metadata to apply the same filter to its reconstruction.
    /// </remarks>
    public readonly struct VarDctSigmaSource : JxlRestoration.ISigmaSource
    {
        /// <summary>
        /// The restoration parameters of the frame.
        /// </summary>
        private readonly JxlRestorationFilter filter;

        /// <summary>
        /// The strategy of each block: bit zero marks the first block of a transform, and bits one through seven hold the raw strategy.
        /// </summary>
        private readonly Buffer2DRegion<byte> strategies;

        /// <summary>
        /// The raw quantizer of each block.
        /// </summary>
        private readonly Buffer2DRegion<int> quantization;

        /// <summary>
        /// The EPF sharpness of each block.
        /// </summary>
        private readonly Buffer2DRegion<byte> sharpness;

        /// <summary>
        /// The global scale divided by its denominator. The product of this value and a raw quantizer is the quantizer of the sigma formula.
        /// </summary>
        private readonly float quantizationScale;

        /// <summary>
        /// Initializes a new instance of the <see cref="VarDctSigmaSource"/> struct for the synchronous restoration call.
        /// </summary>
        /// <param name="filter">The restoration parameters of the frame.</param>
        /// <param name="strategies">
        /// The strategy of each block. Bit zero marks the first block of a transform, and bits one through seven hold the raw strategy.
        /// </param>
        /// <param name="quantization">The raw quantizer of each block. Only the first block of each transform is read.</param>
        /// <param name="sharpness">The EPF sharpness of each block, from 0 to 7.</param>
        /// <param name="globalScale">The global scale of the frame, with sixteen fraction bits.</param>
        public VarDctSigmaSource(
            JxlRestorationFilter filter,
            Buffer2DRegion<byte> strategies,
            Buffer2DRegion<int> quantization,
            Buffer2DRegion<byte> sharpness,
            int globalScale)
        {
            this.filter = filter;
            this.strategies = strategies;
            this.quantization = quantization;
            this.sharpness = sharpness;
            this.quantizationScale = globalScale * (1F / GlobalScaleDenominator);
        }

        /// <inheritdoc />
        public static bool IsConstant => false;

        /// <inheritdoc />
        public int BlockColumns => this.strategies.Width;

        /// <inheritdoc />
        public int RetainedLength => this.strategies.Width;

        /// <inheritdoc />
        public void PrepareRow(int row, Span<float> retained, Span<float> sigma)
        {
            ReadOnlySpan<byte> strategyRow = this.strategies.DangerousGetRowSpan(row);
            ReadOnlySpan<int> origins = this.quantization.DangerousGetRowSpan(row);
            ReadOnlySpan<byte> sharpnessRow = this.sharpness.DangerousGetRowSpan(row);
            ReadOnlySpan<float> factors = this.filter.Sharpness;
            for (int x = 0; x < strategyRow.Length; x++)
            {
                byte strategy = strategyRow[x];
                if ((strategy & FirstBlockFlag) != 0)
                {
                    float term = this.filter.QuantizationMultiplier / (this.quantizationScale * origins[x] * JxlRestoration.InverseSigmaNumerator);
                    retained.Slice(x, JxlCoefficientOrder.StrategyWidths[strategy >> 1]).Fill(term);
                }

                // A continuation keeps the quantizer of its transform origin, while sharpness belongs to each block.
                // The top block row starts at transform origins, so every column is initialized before it is read.
                float value = retained[x] * factors[sharpnessRow[x]];

                // The native minimum magnitude keeps this reciprocal finite. Zero sharpness produces a skip-level inverse sigma.
                sigma[x] = 1F / MathF.Min(MinimumSigmaMagnitude, value);
            }
        }
    }
}
