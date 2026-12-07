// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Class for organizing convergence in either size or PSNR.
/// </summary>
internal class PassStatistics
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PassStatistics"/> class.
    /// </summary>
    /// <remarks>
    /// A non-zero <paramref name="targetSize"/> selects the size search. Otherwise the search targets <paramref name="targetPsnr"/>,
    /// or 40 dB when <paramref name="targetPsnr"/> is not positive.
    /// </remarks>
    /// <param name="targetSize">The target encoded size in bytes, or 0 to search for a PSNR.</param>
    /// <param name="targetPsnr">The target PSNR in dB. The size search ignores this value.</param>
    /// <param name="qMin">The minimum quality that the search can select.</param>
    /// <param name="qMax">The maximum quality that the search can select.</param>
    /// <param name="quality">The initial quality. The constructor clamps it to [<paramref name="qMin"/>, <paramref name="qMax"/>].</param>
    public PassStatistics(long targetSize, float targetPsnr, int qMin, int qMax, uint quality)
    {
        bool doSizeSearch = targetSize != 0;

        this.IsFirst = true;
        this.Dq = 10.0f;
        this.Qmin = qMin;
        this.Qmax = qMax;
        this.Q = ColorNumerics.ClampToFinite(quality, qMin, qMax);
        this.LastQ = this.Q;
        this.Target = doSizeSearch ? targetSize
            : targetPsnr > 0.0f ? targetPsnr
            : 40.0f;   // default, just in case

        this.Value = 0.0f;
        this.LastValue = 0.0f;
        this.DoSizeSearch = doSizeSearch;
    }

    /// <summary>
    /// Gets or sets a value indicating whether the next call to <see cref="ComputeNextQ"/> is the first step of the search.
    /// </summary>
    public bool IsFirst { get; set; }

    /// <summary>
    /// Gets or sets the last quality step. The first step uses this value with the sign that moves toward <see cref="Target"/>.
    /// </summary>
    public float Dq { get; set; }

    /// <summary>
    /// Gets or sets the current quality.
    /// </summary>
    public float Q { get; set; }

    /// <summary>
    /// Gets or sets the quality of the previous pass.
    /// </summary>
    public float LastQ { get; set; }

    /// <summary>
    /// Gets the minimum quality that the search can select.
    /// </summary>
    public float Qmin { get; }

    /// <summary>
    /// Gets the maximum quality that the search can select.
    /// </summary>
    public float Qmax { get; }

    /// <summary>
    /// Gets or sets the measured result of the current pass: the encoded size in bytes or the PSNR in dB.
    /// </summary>
    public double Value { get; set; } // PSNR or size

    /// <summary>
    /// Gets or sets the measured result of the previous pass.
    /// </summary>
    public double LastValue { get; set; }

    /// <summary>
    /// Gets the target result: the encoded size in bytes for a size search, otherwise the PSNR in dB.
    /// </summary>
    public double Target { get; }

    /// <summary>
    /// Gets a value indicating whether the search targets the encoded size. Otherwise it targets the PSNR.
    /// </summary>
    public bool DoSizeSearch { get; }

    /// <summary>
    /// Computes the quality for the next pass from <see cref="Value"/> and the result of the previous pass.
    /// </summary>
    /// <remarks>
    /// The first step moves by <see cref="Dq"/> toward <see cref="Target"/>. The next steps use the secant through the last two
    /// results. The step is clamped to [-30, 30] and the quality to [<see cref="Qmin"/>, <see cref="Qmax"/>].
    /// The method also moves the current quality and result into <see cref="LastQ"/> and <see cref="LastValue"/>.
    /// </remarks>
    /// <returns>The quality for the next pass.</returns>
    public float ComputeNextQ()
    {
        float dq;
        if (this.IsFirst)
        {
            dq = this.Value > this.Target ? -this.Dq : this.Dq;
            this.IsFirst = false;
        }
        else if (this.Value != this.LastValue)
        {
            double slope = (this.Target - this.Value) / (this.LastValue - this.Value);
            dq = (float)(slope * (this.LastQ - this.Q));
        }
        else
        {
            dq = 0.0f;  // we're done?!
        }

        // Limit variable to avoid large swings.
        this.Dq = ColorNumerics.ClampToFinite(dq, -30.0f, 30.0f);
        this.LastQ = this.Q;
        this.LastValue = this.Value;
        this.Q = ColorNumerics.ClampToFinite(this.Q + this.Dq, this.Qmin, this.Qmax);

        return this.Q;
    }
}
