// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// One backward reference setting that the lossless encoder tries for a transform combination.
/// </summary>
internal class CrunchSubConfiguration
{
    /// <summary>
    /// Gets or sets the LZ77 variants to try, as a combination of <see cref="Vp8LLz77Type"/> flags.
    /// </summary>
    public int Lz77 { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the encoder also tries the setting without a color cache.
    /// </summary>
    public bool DoNotCache { get; set; }
}
