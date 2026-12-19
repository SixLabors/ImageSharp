// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats.PixelBlenders;

namespace SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Provides shared pixel blenders for color blending and alpha composition.
/// </summary>
/// <typeparam name="TPixel">The destination pixel format.</typeparam>
/// <remarks>
/// <para>
/// Each blender uses the alpha representation declared by <typeparamref name="TPixel"/>.
/// Named properties, such as <see cref="NormalSrcOver"/>, select a fixed pair of modes.
/// The <see cref="GetPixelBlender(GraphicsOptions)"/>, <see cref="GetPixelBlender(ArithmeticBlend)"/>, and
/// <see cref="GetPixelBlender(PixelColorBlendingMode, PixelAlphaCompositionMode)"/> methods select modes at runtime.
/// </para>
/// </remarks>
public static partial class PixelBlenders<TPixel>
    where TPixel : unmanaged, IPixel<TPixel>
{
    // A named property references one equation. The trimmer can remove unused equations
    // if the application never selects a blend mode at run time. The runtime selector
    // needs a reference to each equation that the caller can request.

    /// <summary>
    /// Gets the pixel blender for the blending settings in <paramref name="options"/>.
    /// </summary>
    /// <remarks>
    /// The options select the blending and composition modes. Pass the configuration to
    /// <see cref="PixelBlender{TPixel}.Blend(Configuration, TPixel, TPixel, float)"/> to select companding.
    /// </remarks>
    /// <param name="options">
    /// The options specifying either <see cref="GraphicsOptions.ArithmeticBlend"/> or the color blending and alpha composition modes.
    /// </param>
    /// <returns>The pixel blender.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
#pragma warning disable CA1000 // The pixel type determines the shared blender instances.
    public static PixelBlender<TPixel> GetPixelBlender(GraphicsOptions options)
    {
        Guard.NotNull(options, nameof(options));

        return options.ArithmeticBlend is ArithmeticBlend blend
            ? GetPixelBlender(blend)
            : GetPixelBlender(options.ColorBlendingMode, options.AlphaCompositionMode);
    }

    /// <summary>
    /// Gets an arithmetic pixel blender configured with <paramref name="blend"/>.
    /// </summary>
    /// <param name="blend">The arithmetic composition coefficients.</param>
    /// <returns>An arithmetic pixel blender.</returns>
    public static PixelBlender<TPixel> GetPixelBlender(ArithmeticBlend blend)
        => PixelOperations<TPixel>.PixelInfo.AlphaRepresentation == PixelAlphaRepresentation.Associated
            ? new ParameterizedPixelBlender<TPixel, AssociatedAlphaArithmeticPixelBlenderOperator>(
                new AssociatedAlphaArithmeticPixelBlenderOperator(blend.K1, blend.K2, blend.K3, blend.K4))
            : new ParameterizedPixelBlender<TPixel, ArithmeticPixelBlenderOperator>(
                new ArithmeticPixelBlenderOperator(blend.K1, blend.K2, blend.K3, blend.K4));

    /// <summary>
    /// Gets an arithmetic pixel blender that computes
    /// <c>k1 * source * background + k2 * source + k3 * background + k4</c>
    /// for each component. The equation uses RGB multiplied by alpha.
    /// The source weight scales all four source components before the calculation.
    /// </summary>
    /// <param name="k1">The coefficient multiplying the product of source and background channels.</param>
    /// <param name="k2">The coefficient multiplying source channels.</param>
    /// <param name="k3">The coefficient multiplying background channels.</param>
    /// <param name="k4">The constant offset added to each channel.</param>
    /// <returns>An arithmetic pixel blender.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Any coefficient is not finite.</exception>
    public static PixelBlender<TPixel> GetArithmeticPixelBlender(float k1, float k2, float k3, float k4)
        => GetPixelBlender(new ArithmeticBlend(k1, k2, k3, k4));
#pragma warning restore CA1000 // The pixel type determines the shared blender instances.
}
