// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Jxl.Components.Butteraugli;

/// <summary>
/// Holds the settings of a butteraugli comparison.
/// </summary>
internal readonly struct JxlButteraugliParameters
{
    /// <summary>
    /// Initializes a new instance of the <see cref="JxlButteraugliParameters"/> struct.
    /// </summary>
    /// <param name="highFrequencyAsymmetry">
    /// The multiplier that makes new high-frequency artifacts cost more than lost detail. The value one is neutral.
    /// </param>
    /// <param name="xMultiplier">The multiplier of the X channel differences. The value one is neutral.</param>
    /// <param name="intensityTarget">The luminance in nits of the input value one.</param>
    public JxlButteraugliParameters(float highFrequencyAsymmetry, float xMultiplier, float intensityTarget)
    {
        this.HighFrequencyAsymmetry = highFrequencyAsymmetry;
        this.XMultiplier = xMultiplier;
        this.IntensityTarget = intensityTarget;
    }

    /// <summary>
    /// Gets the multiplier that makes new high-frequency artifacts cost more than lost detail. The value one is neutral.
    /// </summary>
    public float HighFrequencyAsymmetry { get; }

    /// <summary>
    /// Gets the multiplier of the X channel differences. The value one is neutral.
    /// </summary>
    public float XMultiplier { get; }

    /// <summary>
    /// Gets the luminance in nits of the input value one.
    /// </summary>
    public float IntensityTarget { get; }
}
