// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Class to accumulate score and info during RD-optimization and mode evaluation.
/// </summary>
internal class Vp8ModeScore
{
    /// <summary>
    /// The score that marks a mode as not evaluated. Any evaluated score is lower.
    /// </summary>
    public const long MaxCost = 0x7fffffffffffffL;

    /// <summary>
    /// Distortion multiplier (equivalent of lambda).
    /// </summary>
    private const int RdDistoMult = 256;

    /// <summary>
    /// The chroma DC diffusion errors. The chroma reconstruction writes all six errors before any read.
    /// </summary>
    private Vp8DiffusionErrors derr;

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8ModeScore"/> class.
    /// </summary>
    public Vp8ModeScore()
    {
        this.YDcLevels = new short[16];
        this.YAcLevels = new short[16 * 16];
        this.UvLevels = new short[(4 + 4) * 16];

        this.ModesI4 = new byte[16];
    }

    /// <summary>
    /// Gets or sets the distortion.
    /// </summary>
    public long D { get; set; }

    /// <summary>
    /// Gets or sets the spectral distortion.
    /// </summary>
    public long SD { get; set; }

    /// <summary>
    /// Gets or sets the header bits.
    /// </summary>
    public long H { get; set; }

    /// <summary>
    /// Gets or sets the rate.
    /// </summary>
    public long R { get; set; }

    /// <summary>
    /// Gets or sets the score.
    /// </summary>
    public long Score { get; set; }

    /// <summary>
    /// Gets the quantized levels for luma-DC.
    /// </summary>
    public short[] YDcLevels { get; }

    /// <summary>
    /// Gets the quantized levels for luma-AC.
    /// </summary>
    public short[] YAcLevels { get; }

    /// <summary>
    /// Gets the quantized levels for chroma.
    /// </summary>
    public short[] UvLevels { get; }

    /// <summary>
    /// Gets or sets the mode number for intra16 prediction.
    /// </summary>
    public int ModeI16 { get; set; }

    /// <summary>
    /// Gets the mode numbers for intra4 predictions.
    /// </summary>
    public byte[] ModesI4 { get; }

    /// <summary>
    /// Gets or sets the mode number of chroma prediction.
    /// </summary>
    public int ModeUv { get; set; }

    /// <summary>
    /// Gets or sets the Non-zero blocks.
    /// </summary>
    public uint Nz { get; set; }

    /// <summary>
    /// Gets a reference to the chroma DC diffusion errors.
    /// </summary>
    public ref Vp8DiffusionErrors Derr => ref this.derr;

    /// <summary>
    /// Sets the distortions, the rate, the header bits and the non-zero flags to 0, and sets the score to <see cref="MaxCost"/>.
    /// </summary>
    public void InitScore()
    {
        this.D = 0;
        this.SD = 0;
        this.R = 0;
        this.H = 0;
        this.Nz = 0;
        this.Score = MaxCost;
    }

    /// <summary>
    /// Copies the distortions, the rate, the header bits, the non-zero flags and the score from <paramref name="other"/>.
    /// The levels and the modes do not change.
    /// </summary>
    /// <param name="other">The score to copy from.</param>
    public void CopyScore(Vp8ModeScore other)
    {
        this.D = other.D;
        this.SD = other.SD;
        this.R = other.R;
        this.H = other.H;
        this.Nz = other.Nz;      // note that nz is not accumulated, but just copied.
        this.Score = other.Score;
    }

    /// <summary>
    /// Adds the distortions, the rate, the header bits and the score of <paramref name="other"/> to this score.
    /// The non-zero flags of <paramref name="other"/> are combined with a bitwise OR.
    /// </summary>
    /// <param name="other">The score to add.</param>
    public void AddScore(Vp8ModeScore other)
    {
        this.D += other.D;
        this.SD += other.SD;
        this.R += other.R;
        this.H += other.H;
        this.Nz |= other.Nz;     // here, new nz bits are accumulated.
        this.Score += other.Score;
    }

    /// <summary>
    /// Sets the rate-distortion score: (rate + header bits) * lambda + RdDistoMult * (distortion + spectral distortion).
    /// </summary>
    /// <param name="lambda">The weight of the rate and the header bits against the distortion.</param>
    public void SetRdScore(int lambda) => this.Score = ((this.R + this.H) * lambda) + (RdDistoMult * (this.D + this.SD));

    /// <summary>
    /// Gets the lowest score that a candidate with these header bits and this distortion can get. The rate and the spectral
    /// distortion are never negative, so the score of <see cref="SetRdScore"/> is at least this value. A candidate whose bound
    /// reaches the best score cannot replace it, and its rate and spectral distortion need not be computed.
    /// </summary>
    /// <param name="header">The header bits.</param>
    /// <param name="distortion">The distortion.</param>
    /// <param name="lambda">The lambda of the score.</param>
    /// <returns>The lowest possible score.</returns>
    public static long GetScoreBound(long header, long distortion, int lambda) => (header * lambda) + (RdDistoMult * distortion);
}
