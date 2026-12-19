// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing.Processors.Convolution;
using SixLabors.ImageSharp.Processing.Processors.Transforms;

namespace SixLabors.ImageSharp.Processing.Processors.Effects;

/// <summary>
/// Warps an image. The processor shifts the sample location of each pixel according to two channels from a second map image.
/// </summary>
/// <remarks>
/// <para>
/// Use a displacement map to create water ripples, frosted glass refraction, lens distortion, heat haze, or wave warps.
/// Pair this processor with <see cref="TurbulenceProcessor"/> to warp images with organic procedural noise.
/// </para>
/// <para>
/// For each destination pixel <c>(x, y)</c>, the processor samples the source image at
/// <c>(x + ScaleX * (cx - 0.5), y + ScaleY * (cy - 0.5))</c>, where <c>cx</c> and <c>cy</c> are the unassociated
/// normalized channel values read from <see cref="Map"/> at <c>(x - MapLocation.X, y - MapLocation.Y)</c>.
/// A map value of 0.5 produces no shift. Values below 0.5 shift backward and values above 0.5 shift forward.
/// Pixels outside the map image supply transparent black <c>(0, 0, 0, 0)</c>.
/// </para>
/// <para>
/// Matches the <c>feDisplacementMap</c> filter primitive in W3C Filter Effects Module Level 1:
/// <see href="https://www.w3.org/TR/filter-effects/"/>.
/// </para>
/// </remarks>
public sealed class DisplacementMapProcessor : IImageProcessor
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DisplacementMapProcessor"/> class.
    /// </summary>
    /// <param name="map">The displacement map image.</param>
    /// <param name="options">The displacement and sampling settings.</param>
    public DisplacementMapProcessor(Image map, DisplacementMapOptions options)
        : this(
            map,
            (options ?? throw new ArgumentNullException(nameof(options))).ScaleX,
            options.ScaleY,
            options.XComponent,
            options.YComponent,
            options.MapLocation,
            options.Sampler,
            options.BorderWrapModeX,
            options.BorderWrapModeY)
        => this.CompandMap = options.CompandMap;

    /// <summary>
    /// Initializes a new instance of the <see cref="DisplacementMapProcessor"/> class with uniform scale,
    /// <see cref="KnownResamplers.Bicubic"/> resampling, and transparent out-of-bounds sampling.
    /// </summary>
    /// <param name="map">The displacement map image.</param>
    /// <param name="scale">The displacement scale along both axes, in pixels.</param>
    /// <param name="xComponent">The map component controlling horizontal displacement.</param>
    /// <param name="yComponent">The map component controlling vertical displacement.</param>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="scale"/> is not finite, or <paramref name="xComponent"/> or <paramref name="yComponent"/> is not
    /// a defined <see cref="PixelComponent"/>.
    /// </exception>
    public DisplacementMapProcessor(Image map, float scale, PixelComponent xComponent, PixelComponent yComponent)
        : this(map, scale, scale, xComponent, yComponent, Point.Empty, KnownResamplers.Bicubic, BorderWrappingMode.None, BorderWrappingMode.None)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DisplacementMapProcessor"/> class with uniform scale and an explicit resampler.
    /// </summary>
    /// <param name="map">The displacement map image.</param>
    /// <param name="scale">The displacement scale along both axes, in pixels.</param>
    /// <param name="xComponent">The map component controlling horizontal displacement.</param>
    /// <param name="yComponent">The map component controlling vertical displacement.</param>
    /// <param name="sampler">The <see cref="IResampler"/> used to sample displaced source coordinates.</param>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> or <paramref name="sampler"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sampler"/> is not a value type.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="scale"/> is not finite, or <paramref name="xComponent"/> or <paramref name="yComponent"/> is not
    /// a defined <see cref="PixelComponent"/>.
    /// </exception>
    public DisplacementMapProcessor(Image map, float scale, PixelComponent xComponent, PixelComponent yComponent, IResampler sampler)
        : this(map, scale, scale, xComponent, yComponent, Point.Empty, sampler, BorderWrappingMode.None, BorderWrappingMode.None)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DisplacementMapProcessor"/> class with per-axis scales,
    /// <see cref="KnownResamplers.Bicubic"/> resampling, and transparent out-of-bounds sampling.
    /// </summary>
    /// <param name="map">The displacement map image.</param>
    /// <param name="scaleX">The horizontal displacement scale, in pixels.</param>
    /// <param name="scaleY">The vertical displacement scale, in pixels.</param>
    /// <param name="xComponent">The map component controlling horizontal displacement.</param>
    /// <param name="yComponent">The map component controlling vertical displacement.</param>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="scaleX"/> or <paramref name="scaleY"/> is not finite, or <paramref name="xComponent"/> or <paramref name="yComponent"/> is not
    /// a defined <see cref="PixelComponent"/>.
    /// </exception>
    public DisplacementMapProcessor(Image map, float scaleX, float scaleY, PixelComponent xComponent, PixelComponent yComponent)
        : this(map, scaleX, scaleY, xComponent, yComponent, Point.Empty, KnownResamplers.Bicubic, BorderWrappingMode.None, BorderWrappingMode.None)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DisplacementMapProcessor"/> class with per-axis scales and an explicit resampler.
    /// </summary>
    /// <param name="map">The displacement map image.</param>
    /// <param name="scaleX">The horizontal displacement scale, in pixels.</param>
    /// <param name="scaleY">The vertical displacement scale, in pixels.</param>
    /// <param name="xComponent">The map component controlling horizontal displacement.</param>
    /// <param name="yComponent">The map component controlling vertical displacement.</param>
    /// <param name="sampler">The <see cref="IResampler"/> used to sample displaced source coordinates.</param>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> or <paramref name="sampler"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sampler"/> is not a value type.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="scaleX"/> or <paramref name="scaleY"/> is not finite, or <paramref name="xComponent"/> or <paramref name="yComponent"/> is not
    /// a defined <see cref="PixelComponent"/>.
    /// </exception>
    public DisplacementMapProcessor(
        Image map,
        float scaleX,
        float scaleY,
        PixelComponent xComponent,
        PixelComponent yComponent,
        IResampler sampler)
        : this(map, scaleX, scaleY, xComponent, yComponent, Point.Empty, sampler, BorderWrappingMode.None, BorderWrappingMode.None)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DisplacementMapProcessor"/> class with per-axis scales,
    /// an explicit resampler, and explicit border wrapping modes.
    /// </summary>
    /// <param name="map">The displacement map image.</param>
    /// <param name="scaleX">The horizontal displacement scale, in pixels.</param>
    /// <param name="scaleY">The vertical displacement scale, in pixels.</param>
    /// <param name="xComponent">The map component controlling horizontal displacement.</param>
    /// <param name="yComponent">The map component controlling vertical displacement.</param>
    /// <param name="sampler">The <see cref="IResampler"/> used to sample displaced source coordinates.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> used along the X axis.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> used along the Y axis.</param>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> or <paramref name="sampler"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sampler"/> is not a value type.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="scaleX"/> or <paramref name="scaleY"/> is not finite, or <paramref name="xComponent"/> or <paramref name="yComponent"/> is not
    /// a defined <see cref="PixelComponent"/>.
    /// </exception>
    public DisplacementMapProcessor(
        Image map,
        float scaleX,
        float scaleY,
        PixelComponent xComponent,
        PixelComponent yComponent,
        IResampler sampler,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
        : this(map, scaleX, scaleY, xComponent, yComponent, Point.Empty, sampler, borderWrapModeX, borderWrapModeY)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DisplacementMapProcessor"/> class with explicit map placement,
    /// resampling algorithm, and border wrapping modes.
    /// </summary>
    /// <param name="map">The displacement map image.</param>
    /// <param name="scaleX">The horizontal displacement scale, in pixels.</param>
    /// <param name="scaleY">The vertical displacement scale, in pixels.</param>
    /// <param name="xComponent">The map component controlling horizontal displacement.</param>
    /// <param name="yComponent">The map component controlling vertical displacement.</param>
    /// <param name="mapLocation">The location in source coordinates where the top-left corner of <paramref name="map"/> is placed.</param>
    /// <param name="sampler">The <see cref="IResampler"/> used to sample displaced source coordinates.</param>
    /// <param name="borderWrapModeX">The <see cref="BorderWrappingMode"/> used along the X axis.</param>
    /// <param name="borderWrapModeY">The <see cref="BorderWrappingMode"/> used along the Y axis.</param>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> or <paramref name="sampler"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sampler"/> is not a value type.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="scaleX"/> or <paramref name="scaleY"/> is not finite, or <paramref name="xComponent"/> or <paramref name="yComponent"/> is not
    /// a defined <see cref="PixelComponent"/>.
    /// </exception>
    public DisplacementMapProcessor(
        Image map,
        float scaleX,
        float scaleY,
        PixelComponent xComponent,
        PixelComponent yComponent,
        Point mapLocation,
        IResampler sampler,
        BorderWrappingMode borderWrapModeX,
        BorderWrappingMode borderWrapModeY)
    {
        Guard.NotNull(map, nameof(map));
        Guard.MustBeBetweenOrEqualTo(scaleX, float.MinValue, float.MaxValue, nameof(scaleX));
        Guard.MustBeBetweenOrEqualTo(scaleY, float.MinValue, float.MaxValue, nameof(scaleY));
        Guard.MustBeBetweenOrEqualTo((byte)xComponent, (byte)PixelComponent.Red, (byte)PixelComponent.Alpha, nameof(xComponent));
        Guard.MustBeBetweenOrEqualTo((byte)yComponent, (byte)PixelComponent.Red, (byte)PixelComponent.Alpha, nameof(yComponent));
        Guard.NotNull(sampler, nameof(sampler));
        Guard.MustBeValueType(sampler);

        this.Map = map;
        this.ScaleX = scaleX;
        this.ScaleY = scaleY;
        this.XComponent = xComponent;
        this.YComponent = yComponent;
        this.MapLocation = mapLocation;
        this.Sampler = sampler;
        this.BorderWrapModeX = borderWrapModeX;
        this.BorderWrapModeY = borderWrapModeY;
    }

    /// <summary>
    /// Gets the displacement map image.
    /// </summary>
    public Image Map { get; }

    /// <summary>
    /// Gets a value indicating whether to expand sRGB map channels to linear RGB before calculating offsets.
    /// The default is <see langword="false"/> because a displacement map normally stores coordinates.
    /// Alpha is unchanged. <see cref="GraphicsOptions.Compand"/> controls interpolation of the source image independently.
    /// </summary>
    public bool CompandMap { get; }

    /// <summary>
    /// Gets the horizontal displacement scale, in pixels.
    /// </summary>
    public float ScaleX { get; }

    /// <summary>
    /// Gets the vertical displacement scale, in pixels.
    /// </summary>
    public float ScaleY { get; }

    /// <summary>
    /// Gets the map component controlling horizontal displacement.
    /// </summary>
    public PixelComponent XComponent { get; }

    /// <summary>
    /// Gets the map component controlling vertical displacement.
    /// </summary>
    public PixelComponent YComponent { get; }

    /// <summary>
    /// Gets the location in source coordinates where the top-left corner of <see cref="Map"/> is placed.
    /// </summary>
    public Point MapLocation { get; }

    /// <summary>
    /// Gets the <see cref="IResampler"/> used to sample displaced source coordinates.
    /// </summary>
    public IResampler Sampler { get; }

    /// <summary>
    /// Gets the <see cref="BorderWrappingMode"/> used along the X axis.
    /// </summary>
    public BorderWrappingMode BorderWrapModeX { get; }

    /// <summary>
    /// Gets the <see cref="BorderWrappingMode"/> used along the Y axis.
    /// </summary>
    public BorderWrappingMode BorderWrapModeY { get; }

    /// <inheritdoc />
    public IImageProcessor<TPixel> CreatePixelSpecificProcessor<TPixel>(
        Configuration configuration,
        Image<TPixel> source,
        Rectangle sourceRectangle)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        ProcessorFactoryVisitor<TPixel> visitor = new(configuration, this, source, sourceRectangle);
        this.Map.AcceptVisitor(visitor);
        return visitor.Result ?? throw new InvalidOperationException("Failed to create displacement map processor.");
    }

    /// <summary>
    /// Dispatches the untyped map <see cref="Image"/> to a strongly typed <see cref="DisplacementMapProcessor{TPixelSource, TPixelMap}"/>.
    /// </summary>
    /// <typeparam name="TPixelSource">The source image pixel format.</typeparam>
    private sealed class ProcessorFactoryVisitor<TPixelSource> : IImageVisitor
        where TPixelSource : unmanaged, IPixel<TPixelSource>
    {
        private readonly Configuration configuration;
        private readonly DisplacementMapProcessor definition;
        private readonly Image<TPixelSource> source;
        private readonly Rectangle sourceRectangle;

        /// <summary>
        /// Initializes a new instance of the <see cref="ProcessorFactoryVisitor{TPixelSource}"/> class.
        /// </summary>
        /// <param name="configuration">The processing configuration.</param>
        /// <param name="definition">The processor definition.</param>
        /// <param name="source">The source image.</param>
        /// <param name="sourceRectangle">The target region to process.</param>
        public ProcessorFactoryVisitor(
            Configuration configuration,
            DisplacementMapProcessor definition,
            Image<TPixelSource> source,
            Rectangle sourceRectangle)
        {
            this.configuration = configuration;
            this.definition = definition;
            this.source = source;
            this.sourceRectangle = sourceRectangle;
        }

        /// <summary>
        /// Gets the created pixel-specific processor instance.
        /// </summary>
        public IImageProcessor<TPixelSource>? Result { get; private set; }

        /// <inheritdoc />
        public void Visit<TPixelMap>(Image<TPixelMap> image)
            where TPixelMap : unmanaged, IPixel<TPixelMap>
            => this.Result = new DisplacementMapProcessor<TPixelSource, TPixelMap>(
                this.configuration,
                this.definition,
                this.source,
                image,
                this.sourceRectangle);
    }
}
