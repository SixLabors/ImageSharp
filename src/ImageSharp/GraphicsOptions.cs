// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp;

/// <summary>
/// Provides configuration for controlling how graphics operations are rendered,
/// including antialiasing, pixel blending, and alpha composition.
/// </summary>
public class GraphicsOptions : IDeepCloneable<GraphicsOptions>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="GraphicsOptions"/> class.
    /// </summary>
    public GraphicsOptions() => this.BlendPercentage = 1F;

    /// <summary>
    /// Initializes a new instance of the <see cref="GraphicsOptions"/> class with a copy of the specified options.
    /// </summary>
    /// <param name="source">The options to copy.</param>
    private GraphicsOptions(GraphicsOptions source)
    {
        this.AlphaCompositionMode = source.AlphaCompositionMode;
        this.Antialias = source.Antialias;
        this.ArithmeticBlend = source.ArithmeticBlend;
        this.BlendPercentage = source.BlendPercentage;
        this.ColorBlendingMode = source.ColorBlendingMode;
        this.Compand = source.Compand;
    }

    /// <summary>
    /// Gets or sets a value indicating whether to use antialiasing.
    /// If true, edge pixels can have partial coverage. If false, each pixel has full coverage or no coverage.
    /// The default is <see langword="true"/>.
    /// </summary>
    public bool Antialias { get; set; } = true;

    /// <summary>
    /// Gets or sets the blending percentage applied to the drawing operation.
    /// The source weight ranges from 0 to 1. The default is 1.
    /// The blend mode and alpha composition mode determine the result.
    /// </summary>
    public float BlendPercentage
    {
        get;
        set
        {
            Guard.MustBeBetweenOrEqualTo(value, 0F, 1F, nameof(this.BlendPercentage));
            field = value;
        }
    }

    /// <summary>
    /// Gets or sets the color blending mode used to combine source and destination pixel colors.
    /// Defaults to <see cref="PixelColorBlendingMode.Normal"/>.
    /// </summary>
    public PixelColorBlendingMode ColorBlendingMode { get; set; } = PixelColorBlendingMode.Normal;

    /// <summary>
    /// Gets or sets the alpha composition mode that determines how source and destination alpha
    /// channels are combined using Porter-Duff operators.
    /// Defaults to <see cref="PixelAlphaCompositionMode.SrcOver"/>.
    /// </summary>
    public PixelAlphaCompositionMode AlphaCompositionMode { get; set; } = PixelAlphaCompositionMode.SrcOver;

    /// <summary>
    /// Gets or sets optional arithmetic composition coefficients.
    /// When set, arithmetic composition overrides <see cref="ColorBlendingMode"/> and <see cref="AlphaCompositionMode"/>.
    /// Defaults to <see langword="null"/>.
    /// </summary>
    public ArithmeticBlend? ArithmeticBlend { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether processors and blenders expand sRGB color channels to linear RGB and
    /// compress them back to sRGB. The default value is <see langword="false"/>.
    /// </summary>
    public bool Compand { get; set; }

    /// <inheritdoc/>
    public GraphicsOptions DeepClone() => new(this);
}
