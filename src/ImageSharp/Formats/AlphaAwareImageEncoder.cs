// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing.Processors.Quantization;

namespace SixLabors.ImageSharp.Formats;

/// <summary>
/// Acts as a base encoder for all formats that are aware of and can handle alpha transparency.
/// </summary>
public abstract class AlphaAwareImageEncoder : ImageEncoder
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AlphaAwareImageEncoder"/> class with <see cref="TransparentColorMode.Preserve"/>.
    /// </summary>
    protected AlphaAwareImageEncoder()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="AlphaAwareImageEncoder"/> class with the default transparent color mode of the format.
    /// </summary>
    /// <param name="transparentColorMode">The default mode that determines how transparent pixels are handled during encoding.</param>
    protected AlphaAwareImageEncoder(TransparentColorMode transparentColorMode)
        => this.TransparentColorMode = transparentColorMode;

    /// <summary>
    /// Gets or initializes the mode that determines how transparent pixels are handled during encoding.
    /// This overrides any other settings that may affect the encoding of transparent pixels
    /// including those passed via <see cref="QuantizerOptions"/>.
    /// The default is <see cref="TransparentColorMode.Preserve"/>, unless the format encoder selects another default.
    /// </summary>
    public TransparentColorMode TransparentColorMode { get; init; }
}
