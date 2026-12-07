// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// One transform combination that the lossless encoder tries, with the backward reference settings to try for it.
/// </summary>
internal class CrunchConfiguration
{
    /// <summary>
    /// Gets or sets the transform combination to try.
    /// </summary>
    public EntropyIndex EntropyIdx { get; set; }

    /// <summary>
    /// Gets the backward reference settings to try with the transform combination.
    /// </summary>
    public List<CrunchSubConfiguration> SubConfigs { get; } = [];
}
