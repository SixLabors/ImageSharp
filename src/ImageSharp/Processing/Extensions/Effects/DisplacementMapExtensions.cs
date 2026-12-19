// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing.Processors.Convolution;
using SixLabors.ImageSharp.Processing.Processors.Effects;
using SixLabors.ImageSharp.Processing.Processors.Transforms;

namespace SixLabors.ImageSharp.Processing;

/// <summary>
/// Defines displacement map extensions for an <see cref="Image"/>.
/// </summary>
/// <remarks>
/// These methods warp an image when they shift sample coordinates according to two channels from a displacement map.
/// Common effects include water ripples, frosted glass, lenses, and waves.
/// </remarks>
public static class DisplacementMapExtensions
{
    /// <summary>
    /// Displaces the image with the selected map channels and sampling settings.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="map">The displacement map image.</param>
    /// <param name="options">The displacement and sampling settings.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DisplacementMap(
        this IImageProcessingContext source,
        Image map,
        DisplacementMapOptions options)
        => source.ApplyProcessor(new DisplacementMapProcessor(map, options));

    /// <summary>
    /// Displaces part of the image with the selected map channels and sampling settings.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="map">The displacement map image.</param>
    /// <param name="options">The displacement and sampling settings.</param>
    /// <param name="rectangle">The area of the source image to change.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DisplacementMap(
        this IImageProcessingContext source,
        Image map,
        DisplacementMapOptions options,
        Rectangle rectangle)
        => source.ApplyProcessor(new DisplacementMapProcessor(map, options), rectangle);

    /// <summary>
    /// Displaces the image using component values from <paramref name="map"/> with a uniform scale and
    /// <see cref="KnownResamplers.Bicubic"/> resampling.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="map">The displacement map image.</param>
    /// <param name="scale">The displacement scale along both axes, in pixels.</param>
    /// <param name="xComponent">The map component controlling horizontal displacement.</param>
    /// <param name="yComponent">The map component controlling vertical displacement.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DisplacementMap(
        this IImageProcessingContext source,
        Image map,
        float scale,
        PixelComponent xComponent,
        PixelComponent yComponent)
        => source.ApplyProcessor(new DisplacementMapProcessor(map, scale, xComponent, yComponent));

    /// <summary>
    /// Displaces the image using component values from <paramref name="map"/> with a uniform scale and explicit resampler.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="map">The displacement map image.</param>
    /// <param name="scale">The displacement scale along both axes, in pixels.</param>
    /// <param name="xComponent">The map component controlling horizontal displacement.</param>
    /// <param name="yComponent">The map component controlling vertical displacement.</param>
    /// <param name="sampler">The <see cref="IResampler"/> used to sample displaced source coordinates.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DisplacementMap(
        this IImageProcessingContext source,
        Image map,
        float scale,
        PixelComponent xComponent,
        PixelComponent yComponent,
        IResampler sampler)
        => source.ApplyProcessor(new DisplacementMapProcessor(map, scale, xComponent, yComponent, sampler));

    /// <summary>
    /// Displaces the image using component values from <paramref name="map"/> with separate horizontal and vertical scales
    /// and <see cref="KnownResamplers.Bicubic"/> resampling.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="map">The displacement map image.</param>
    /// <param name="scaleX">The horizontal displacement scale, in pixels.</param>
    /// <param name="scaleY">The vertical displacement scale, in pixels.</param>
    /// <param name="xComponent">The map component controlling horizontal displacement.</param>
    /// <param name="yComponent">The map component controlling vertical displacement.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DisplacementMap(
        this IImageProcessingContext source,
        Image map,
        float scaleX,
        float scaleY,
        PixelComponent xComponent,
        PixelComponent yComponent)
        => source.ApplyProcessor(new DisplacementMapProcessor(map, scaleX, scaleY, xComponent, yComponent));

    /// <summary>
    /// Displaces the image using component values from <paramref name="map"/> with separate horizontal and vertical scales
    /// and an explicit resampler.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="map">The displacement map image.</param>
    /// <param name="scaleX">The horizontal displacement scale, in pixels.</param>
    /// <param name="scaleY">The vertical displacement scale, in pixels.</param>
    /// <param name="xComponent">The map component controlling horizontal displacement.</param>
    /// <param name="yComponent">The map component controlling vertical displacement.</param>
    /// <param name="sampler">The <see cref="IResampler"/> used to sample displaced source coordinates.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DisplacementMap(
        this IImageProcessingContext source,
        Image map,
        float scaleX,
        float scaleY,
        PixelComponent xComponent,
        PixelComponent yComponent,
        IResampler sampler)
        => source.ApplyProcessor(new DisplacementMapProcessor(map, scaleX, scaleY, xComponent, yComponent, sampler));

    /// <summary>
    /// Displaces the image using component values from <paramref name="map"/> with an explicit resampler and border wrapping modes.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="map">The displacement map image.</param>
    /// <param name="scaleX">The horizontal displacement scale, in pixels.</param>
    /// <param name="scaleY">The vertical displacement scale, in pixels.</param>
    /// <param name="xComponent">The map component controlling horizontal displacement.</param>
    /// <param name="yComponent">The map component controlling vertical displacement.</param>
    /// <param name="sampler">The <see cref="IResampler"/> used to sample displaced source coordinates.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> used along the X axis.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> used along the Y axis.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DisplacementMap(
        this IImageProcessingContext source,
        Image map,
        float scaleX,
        float scaleY,
        PixelComponent xComponent,
        PixelComponent yComponent,
        IResampler sampler,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(
            new DisplacementMapProcessor(map, scaleX, scaleY, xComponent, yComponent, sampler, borderWrapModeX, borderWrapModeY));

    /// <summary>
    /// Displaces the image using component values from <paramref name="map"/> placed at <paramref name="mapLocation"/>
    /// with an explicit resampler and border wrapping modes.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="map">The displacement map image.</param>
    /// <param name="scaleX">The horizontal displacement scale, in pixels.</param>
    /// <param name="scaleY">The vertical displacement scale, in pixels.</param>
    /// <param name="xComponent">The map component controlling horizontal displacement.</param>
    /// <param name="yComponent">The map component controlling vertical displacement.</param>
    /// <param name="mapLocation">The location in source coordinates where the top-left corner of <paramref name="map"/> is placed.</param>
    /// <param name="sampler">The <see cref="IResampler"/> used to sample displaced source coordinates.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> used along the X axis.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> used along the Y axis.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DisplacementMap(
        this IImageProcessingContext source,
        Image map,
        float scaleX,
        float scaleY,
        PixelComponent xComponent,
        PixelComponent yComponent,
        Point mapLocation,
        IResampler sampler,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        => source.ApplyProcessor(
            new DisplacementMapProcessor(map, scaleX, scaleY, xComponent, yComponent, mapLocation, sampler, borderWrapModeX, borderWrapModeY));

    /// <summary>
    /// Displaces a rectangular region of the image using component values from <paramref name="map"/> with a uniform scale
    /// and <see cref="KnownResamplers.Bicubic"/> resampling.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="map">The displacement map image.</param>
    /// <param name="scale">The displacement scale along both axes, in pixels.</param>
    /// <param name="xComponent">The map component controlling horizontal displacement.</param>
    /// <param name="yComponent">The map component controlling vertical displacement.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DisplacementMap(
        this IImageProcessingContext source,
        Image map,
        float scale,
        PixelComponent xComponent,
        PixelComponent yComponent,
        Rectangle rectangle)
        => source.ApplyProcessor(new DisplacementMapProcessor(map, scale, xComponent, yComponent), rectangle);

    /// <summary>
    /// Displaces a rectangular region of the image using component values from <paramref name="map"/> with a uniform scale
    /// and an explicit resampler.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="map">The displacement map image.</param>
    /// <param name="scale">The displacement scale along both axes, in pixels.</param>
    /// <param name="xComponent">The map component controlling horizontal displacement.</param>
    /// <param name="yComponent">The map component controlling vertical displacement.</param>
    /// <param name="sampler">The <see cref="IResampler"/> used to sample displaced source coordinates.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DisplacementMap(
        this IImageProcessingContext source,
        Image map,
        float scale,
        PixelComponent xComponent,
        PixelComponent yComponent,
        IResampler sampler,
        Rectangle rectangle)
        => source.ApplyProcessor(new DisplacementMapProcessor(map, scale, xComponent, yComponent, sampler), rectangle);

    /// <summary>
    /// Displaces a rectangular region of the image using component values from <paramref name="map"/> with separate horizontal
    /// and vertical scales and <see cref="KnownResamplers.Bicubic"/> resampling.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="map">The displacement map image.</param>
    /// <param name="scaleX">The horizontal displacement scale, in pixels.</param>
    /// <param name="scaleY">The vertical displacement scale, in pixels.</param>
    /// <param name="xComponent">The map component controlling horizontal displacement.</param>
    /// <param name="yComponent">The map component controlling vertical displacement.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DisplacementMap(
        this IImageProcessingContext source,
        Image map,
        float scaleX,
        float scaleY,
        PixelComponent xComponent,
        PixelComponent yComponent,
        Rectangle rectangle)
        => source.ApplyProcessor(new DisplacementMapProcessor(map, scaleX, scaleY, xComponent, yComponent), rectangle);

    /// <summary>
    /// Displaces a rectangular region of the image using component values from <paramref name="map"/> with separate horizontal
    /// and vertical scales and an explicit resampler.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="map">The displacement map image.</param>
    /// <param name="scaleX">The horizontal displacement scale, in pixels.</param>
    /// <param name="scaleY">The vertical displacement scale, in pixels.</param>
    /// <param name="xComponent">The map component controlling horizontal displacement.</param>
    /// <param name="yComponent">The map component controlling vertical displacement.</param>
    /// <param name="sampler">The <see cref="IResampler"/> used to sample displaced source coordinates.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DisplacementMap(
        this IImageProcessingContext source,
        Image map,
        float scaleX,
        float scaleY,
        PixelComponent xComponent,
        PixelComponent yComponent,
        IResampler sampler,
        Rectangle rectangle)
        => source.ApplyProcessor(new DisplacementMapProcessor(map, scaleX, scaleY, xComponent, yComponent, sampler), rectangle);

    /// <summary>
    /// Displaces a rectangular region of the image using component values from <paramref name="map"/> with an explicit resampler
    /// and border wrapping modes.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="map">The displacement map image.</param>
    /// <param name="scaleX">The horizontal displacement scale, in pixels.</param>
    /// <param name="scaleY">The vertical displacement scale, in pixels.</param>
    /// <param name="xComponent">The map component controlling horizontal displacement.</param>
    /// <param name="yComponent">The map component controlling vertical displacement.</param>
    /// <param name="sampler">The <see cref="IResampler"/> used to sample displaced source coordinates.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> used along the X axis.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> used along the Y axis.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DisplacementMap(
        this IImageProcessingContext source,
        Image map,
        float scaleX,
        float scaleY,
        PixelComponent xComponent,
        PixelComponent yComponent,
        IResampler sampler,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY,
        Rectangle rectangle)
        => source.ApplyProcessor(
            new DisplacementMapProcessor(map, scaleX, scaleY, xComponent, yComponent, sampler, borderWrapModeX, borderWrapModeY),
            rectangle);

    /// <summary>
    /// Displaces a rectangular region of the image using component values from <paramref name="map"/> placed at <paramref name="mapLocation"/>
    /// with an explicit resampler and border wrapping modes.
    /// </summary>
    /// <param name="source">The current image processing context.</param>
    /// <param name="map">The displacement map image.</param>
    /// <param name="scaleX">The horizontal displacement scale, in pixels.</param>
    /// <param name="scaleY">The vertical displacement scale, in pixels.</param>
    /// <param name="xComponent">The map component controlling horizontal displacement.</param>
    /// <param name="yComponent">The map component controlling vertical displacement.</param>
    /// <param name="mapLocation">The location in source coordinates where the top-left corner of <paramref name="map"/> is placed.</param>
    /// <param name="sampler">The <see cref="IResampler"/> used to sample displaced source coordinates.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> used along the X axis.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> used along the Y axis.</param>
    /// <param name="rectangle">The <see cref="Rectangle"/> structure that specifies the portion of the image object to alter.</param>
    /// <returns>The <see cref="IImageProcessingContext"/>.</returns>
    public static IImageProcessingContext DisplacementMap(
        this IImageProcessingContext source,
        Image map,
        float scaleX,
        float scaleY,
        PixelComponent xComponent,
        PixelComponent yComponent,
        Point mapLocation,
        IResampler sampler,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY,
        Rectangle rectangle)
        => source.ApplyProcessor(
            new DisplacementMapProcessor(map, scaleX, scaleY, xComponent, yComponent, mapLocation, sampler, borderWrapModeX, borderWrapModeY),
            rectangle);
}
