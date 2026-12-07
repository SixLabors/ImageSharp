// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Processing.Processors.Normalization;

/// <summary>
/// Data container providing the different options for the histogram equalization.
/// </summary>
public class HistogramEqualizationOptions
{
    /// <summary>
    /// Gets or sets the histogram equalization method to use. Defaults to global histogram equalization.
    /// </summary>
    public HistogramEqualizationMethod Method { get; set; } = HistogramEqualizationMethod.Global;

    /// <summary>
    /// Gets or sets the number of luminance bins for SDR pixel formats. Typical values are 256 for 8-bit samples
    /// or 65536 for 16-bit samples. The value must be in the range 1 to 65536.
    /// Extended-range pixel formats use bins based on sample magnitude instead. Defaults to 256.
    /// </summary>
    public int LuminanceLevels { get; set; } = 256;

    /// <summary>
    /// Gets or sets a value indicating whether to limit bin counts and redistribute excess counts.
    /// This limits contrast amplification near tile borders. It does not clip pixel component values.
    /// Defaults to false.
    /// </summary>
    public bool ClipHistogram { get; set; }

    /// <summary>
    /// Gets or sets the histogram clip limit. Adaptive histogram equalization may cause noise to be amplified in near constant
    /// regions. To reduce this problem, histogram bins which exceed a given limit will be capped at this value. The exceeding values
    /// will be redistributed equally to all other bins. The clipLimit depends on the size of the tiles the image is split into
    /// and therefore the image size itself.
    /// Defaults to 350.
    /// </summary>
    /// <remarks>For more information, see also: https://en.wikipedia.org/wiki/Adaptive_histogram_equalization#Contrast_Limited_AHE</remarks>
    public int ClipLimit { get; set; } = 350;

    /// <summary>
    /// Gets or sets the number of tiles the image is split into (horizontal and vertically) for the adaptive histogram equalization.
    /// Defaults to 8.
    /// </summary>
    public int NumberOfTiles { get; set; } = 8;

    /// <summary>
    /// Gets or sets a value indicating whether to synchronize the scaling factor over all color channels.
    /// This parameter is only applicable to AutoLevel and is ignored for all others.
    /// Defaults to true.
    /// </summary>
    public bool SyncChannels { get; set; } = true;
}
