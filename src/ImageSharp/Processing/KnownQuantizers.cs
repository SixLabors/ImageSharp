// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing.Processors.Quantization;

namespace SixLabors.ImageSharp.Processing;

/// <summary>
/// Contains reusable static instances of known quantizing algorithms.
/// </summary>
public static class KnownQuantizers
{
    // The default configuration creates a TIFF encoder that uses Hexadecatree.
    // Defer the palettes because their colors use the default configuration.
    private static readonly Lazy<IQuantizer> WebSafeLazy = new(static () => new WebSafePaletteQuantizer());
    private static readonly Lazy<IQuantizer> WernerLazy = new(static () => new WernerPaletteQuantizer());

    /// <summary>
    /// Gets the adaptive hexadecatree quantizer. Fast with good quality.
    /// </summary>
    public static IQuantizer Hexadecatree { get; } = new HexadecatreeQuantizer();

    /// <summary>
    /// Gets the Xiaolin Wu's Color Quantizer which generates high quality output.
    /// </summary>
    public static IQuantizer Wu { get; } = new WuQuantizer();

    /// <summary>
    /// Gets the palette based quantizer consisting of web safe colors as defined in the CSS Color Module Level 4.
    /// </summary>
    public static IQuantizer WebSafe => WebSafeLazy.Value;

    /// <summary>
    /// Gets the palette based quantizer consisting of colors as defined in the original second edition of Werner’s Nomenclature of Colours 1821.
    /// The hex codes were collected and defined by Nicholas Rougeux <see href="https://www.c82.net/werner"/>
    /// </summary>
    public static IQuantizer Werner => WernerLazy.Value;
}
