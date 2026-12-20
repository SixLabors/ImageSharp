// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Processing.Processors;
using SixLabors.ImageSharp.Processing.Processors.Filters;

namespace SixLabors.ImageSharp.Processing;

/// <summary>
/// Defines extensions that allow the application of luminance toning to an <see cref="Image"/>
/// using Mutate/Clone.
/// </summary>
public static class LuminanceExtensions
{
    // CSS Masking Level 1, section 7.10.1, requires the luminanceToAlpha weights from SVG 1.1,
    // section 15.10. These differ from BT.709. Reading associated RGB includes the source
    // alpha in the weighted sum. The other columns are zero so the mask is black.
    private static readonly FilterProcessor Mask = new(new ColorMatrix { M14 = 0.2125F, M24 = 0.7154F, M34 = 0.0721F }, true);

    /// <summary>
    /// Creates a black mask. Each pixel's alpha is its luminance multiplied by its original alpha.
    /// </summary>
    /// <remarks>
    /// <see href="https://www.w3.org/TR/css-masking-1/#MaskProcessing">CSS Masking Level 1, section 7.10.1</see>
    /// uses the <c>luminanceToAlpha</c> weights from
    /// <see href="https://www.w3.org/TR/SVG11/filters.html#feColorMatrixElement">SVG 1.1, section 15.10</see>.
    /// For straight RGB, the mask alpha is <c>(0.2125 R + 0.7154 G + 0.0721 B) × A</c>.
    /// </remarks>
    /// <param name="source">The current image processing context.</param>
    /// <returns>The same context for further operations.</returns>
    public static IImageProcessingContext LuminanceMask(this IImageProcessingContext source)
        => source.ApplyProcessor(Mask);

    /// <summary>
    /// Converts the selected area to a black mask. Each pixel's alpha is its luminance multiplied by its original alpha.
    /// </summary>
    /// <remarks>
    /// <see href="https://www.w3.org/TR/css-masking-1/#MaskProcessing">CSS Masking Level 1, section 7.10.1</see>
    /// uses the <c>luminanceToAlpha</c> weights from
    /// <see href="https://www.w3.org/TR/SVG11/filters.html#feColorMatrixElement">SVG 1.1, section 15.10</see>.
    /// For straight RGB, the mask alpha is <c>(0.2125 R + 0.7154 G + 0.0721 B) × A</c>.
    /// </remarks>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">The area to convert.</param>
    /// <returns>The same context for further operations.</returns>
    public static IImageProcessingContext LuminanceMask(this IImageProcessingContext source, Rectangle rectangle)
        => source.ApplyProcessor(Mask, rectangle);

    /// <summary>
    /// Applies <see cref="LuminanceMode.Bt709"/> luminance toning to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Luminance(this IImageProcessingContext source)
        => Luminance(source, LuminanceMode.Bt709);

    /// <summary>
    /// Applies <see cref="LuminanceMode.Bt709"/> luminance toning to the image using the given amount.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="amount">The proportion of the conversion. Must be between 0 and 1.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Luminance(this IImageProcessingContext source, float amount)
        => Luminance(source, LuminanceMode.Bt709, amount);

    /// <summary>
    /// Applies luminance toning to the image with the given <see cref="LuminanceMode"/>.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="mode">The formula to apply to perform the operation.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Luminance(this IImageProcessingContext source, LuminanceMode mode)
        => Luminance(source, mode, 1F);

    /// <summary>
    /// Applies luminance toning to the image with the given <see cref="LuminanceMode"/> using the given amount.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="mode">The formula to apply to perform the operation.</param>
    /// <param name="amount">The proportion of the conversion. Must be between 0 and 1.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Luminance(this IImageProcessingContext source, LuminanceMode mode, float amount)
    {
        IImageProcessor processor = mode == LuminanceMode.Bt709
           ? (IImageProcessor)new LuminanceBt709Processor(amount)
           : new LuminanceBt601Processor(amount);

        source.ApplyProcessor(processor);
        return source;
    }

    /// <summary>
    /// Applies <see cref="LuminanceMode.Bt709"/> luminance toning to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="rectangle">
    /// The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Luminance(this IImageProcessingContext source, Rectangle rectangle)
        => Luminance(source, 1F, rectangle);

    /// <summary>
    /// Applies <see cref="LuminanceMode.Bt709"/> luminance toning to the image using the given amount.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="amount">The proportion of the conversion. Must be between 0 and 1.</param>
    /// <param name="rectangle">
    /// The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Luminance(this IImageProcessingContext source, float amount, Rectangle rectangle)
        => Luminance(source, LuminanceMode.Bt709, amount, rectangle);

    /// <summary>
    /// Applies luminance toning to the image.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="mode">The formula to apply to perform the operation.</param>
    /// <param name="rectangle">
    /// The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Luminance(this IImageProcessingContext source, LuminanceMode mode, Rectangle rectangle)
        => Luminance(source, mode, 1F, rectangle);

    /// <summary>
    /// Applies luminance toning to the image using the given amount.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="mode">The formula to apply to perform the operation.</param>
    /// <param name="amount">The proportion of the conversion. Must be between 0 and 1.</param>
    /// <param name="rectangle">
    /// The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.
    /// </param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext Luminance(this IImageProcessingContext source, LuminanceMode mode, float amount, Rectangle rectangle)
    {
        IImageProcessor processor = mode == LuminanceMode.Bt709
            ? (IImageProcessor)new LuminanceBt709Processor(amount)
            : new LuminanceBt601Processor(amount);

        source.ApplyProcessor(processor, rectangle);
        return source;
    }
}
