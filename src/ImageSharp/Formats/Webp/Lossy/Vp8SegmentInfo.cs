// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Holds the quantization and rate-distortion parameters of one segment of a lossy frame.
/// </summary>
internal class Vp8SegmentInfo
{
    /// <summary>
    /// The quantization matrix of the luma blocks: the intra 4x4 blocks and the AC coefficients of the intra 16x16 blocks.
    /// </summary>
#pragma warning disable SA1401 // Fields should be private
    public Vp8Matrix Y1;

    /// <summary>
    /// The quantization matrix of the Y2 block: the DC coefficients of the intra 16x16 blocks.
    /// </summary>
    public Vp8Matrix Y2;

    /// <summary>
    /// The quantization matrix of the chroma blocks.
    /// </summary>
    public Vp8Matrix Uv;
#pragma warning restore SA1401 // Fields should be private

    /// <summary>
    /// Gets or sets the quant-susceptibility, range [-127,127]. Zero is neutral. Lower values indicate a lower risk of blurriness.
    /// </summary>
    public int Alpha { get; set; }

    /// <summary>
    /// Gets or sets the filter-susceptibility, range [0,255].
    /// </summary>
    public int Beta { get; set; }

    /// <summary>
    /// Gets or sets the final segment quantizer.
    /// </summary>
    public int Quant { get; set; }

    /// <summary>
    /// Gets or sets the final in-loop filtering strength.
    /// </summary>
    public int FStrength { get; set; }

    /// <summary>
    /// Gets or sets the max edge delta (for filtering strength).
    /// </summary>
    public int MaxEdge { get; set; }

    /// <summary>
    /// Gets or sets the penalty for using Intra4.
    /// </summary>
    public long I4Penalty { get; set; }

    /// <summary>
    /// Gets or sets the minimum distortion required to trigger filtering record.
    /// </summary>
    public int MinDisto { get; set; }

    /// <summary>
    /// Gets or sets the rate weight of the intra 16x16 mode decision.
    /// </summary>
    public int LambdaI16 { get; set; }

    /// <summary>
    /// Gets or sets the rate weight of the intra 4x4 mode decision.
    /// </summary>
    public int LambdaI4 { get; set; }

    /// <summary>
    /// Gets or sets the weight of the spectral distortion. The segment setup keeps the value at 1 or more.
    /// </summary>
    public int TLambda { get; set; }

    /// <summary>
    /// Gets or sets the rate weight of the chroma mode decision.
    /// </summary>
    public int LambdaUv { get; set; }

    /// <summary>
    /// Gets or sets the rate weight of the intra 4x4 mode headers.
    /// </summary>
    public int LambdaMode { get; set; }

    /// <summary>
    /// Gets or sets the rate weight of the trellis quantization of the intra 4x4 blocks.
    /// </summary>
    public int LambdaTrellisI4 { get; set; }

    /// <summary>
    /// Gets or sets the rate weight of the trellis quantization of the AC coefficients of the intra 16x16 blocks.
    /// </summary>
    public int LambdaTrellisI16 { get; set; }

    /// <summary>
    /// Sets all values of this segment to the values of another segment. The matrices are copied, not shared.
    /// </summary>
    /// <param name="other">The segment to copy.</param>
    public void CopyFrom(Vp8SegmentInfo other)
    {
        this.Y1 = other.Y1;
        this.Y2 = other.Y2;
        this.Uv = other.Uv;
        this.Alpha = other.Alpha;
        this.Beta = other.Beta;
        this.Quant = other.Quant;
        this.FStrength = other.FStrength;
        this.MaxEdge = other.MaxEdge;
        this.I4Penalty = other.I4Penalty;
        this.MinDisto = other.MinDisto;
        this.LambdaI16 = other.LambdaI16;
        this.LambdaI4 = other.LambdaI4;
        this.TLambda = other.TLambda;
        this.LambdaUv = other.LambdaUv;
        this.LambdaMode = other.LambdaMode;
        this.LambdaTrellisI4 = other.LambdaTrellisI4;
        this.LambdaTrellisI16 = other.LambdaTrellisI16;
    }

    /// <summary>
    /// Raises <see cref="MaxEdge"/> to the largest magnitude of the first three AC coefficients of the Y2 block, when it is larger.
    /// </summary>
    /// <remarks>
    /// The Y2 coefficients 1, 2 and 4 are the lowest frequencies of the DC values of the 16 luma blocks. Their size gives the average
    /// difference between the 4x4 blocks, which the filter strength selection uses.
    /// </remarks>
    /// <param name="dcs">The 16 Y2 coefficients of a macroblock.</param>
    public void StoreMaxDelta(ReadOnlySpan<short> dcs)
    {
        // We look at the first three AC coefficients to determine what is the average
        // delta between each sub-4x4 block.
        int v0 = Math.Abs(dcs[1]);
        int v1 = Math.Abs(dcs[2]);
        int v2 = Math.Abs(dcs[4]);
        int maxV = v1 > v0 ? v1 : v0;
        maxV = v2 > maxV ? v2 : maxV;
        if (maxV > this.MaxEdge)
        {
            this.MaxEdge = maxV;
        }
    }
}
