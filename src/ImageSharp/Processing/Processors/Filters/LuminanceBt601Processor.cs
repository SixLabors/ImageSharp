// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Processing.Processors.Filters;

/// <summary>
/// Applies a luminance filter matrix using the given amount and the formula specified by ITU-R Recommendation BT.601.
/// </summary>
public sealed class LuminanceBt601Processor : FilterProcessor
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LuminanceBt601Processor"/> class.
    /// </summary>
    /// <param name="amount">The proportion of the conversion. Must be between 0 and 1.</param>
    public LuminanceBt601Processor(float amount)
        : base(KnownFilterMatrices.CreateLuminanceBt601Filter(amount))
    {
        this.Amount = amount;
    }

    /// <summary>
    /// Gets the proportion of the conversion.
    /// </summary>
    public float Amount { get; }
}
