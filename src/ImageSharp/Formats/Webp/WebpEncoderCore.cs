// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Formats.Webp.Chunks;
using SixLabors.ImageSharp.Formats.Webp.Lossless;
using SixLabors.ImageSharp.Formats.Webp.Lossy;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Webp;

/// <summary>
/// Image encoder for writing an image to a stream in the Webp format.
/// </summary>
internal sealed class WebpEncoderCore
{
    /// <summary>
    /// Used for allocating memory during processing operations.
    /// </summary>
    private readonly MemoryAllocator memoryAllocator;

    /// <summary>
    /// Indicating whether the alpha plane should be compressed with Webp lossless format.
    /// Defaults to true.
    /// </summary>
    private readonly bool alphaCompression;

    /// <summary>
    /// Compression quality. Between 0 and 100.
    /// </summary>
    private readonly uint quality;

    /// <summary>
    /// Quality/speed trade-off (0=fast, 6=slower-better).
    /// </summary>
    private readonly WebpEncodingMethod method;

    /// <summary>
    /// The number of entropy-analysis passes (in [1..10]).
    /// </summary>
    private readonly int entropyPasses;

    /// <summary>
    /// Spatial Noise Shaping. 0=off, 100=maximum.
    /// </summary>
    private readonly int spatialNoiseShaping;

    /// <summary>
    /// The filter the strength of the deblocking filter, between 0 (no filtering) and 100 (maximum filtering).
    /// </summary>
    private readonly int filterStrength;

    /// <summary>
    /// The mode for the RGB values of transparent pixels. <see cref="TransparentColorMode.Clear"/> sets all components
    /// of each source pixel with zero alpha to zero before the encode.
    /// </summary>
    private readonly TransparentColorMode transparentColorMode;

    /// <summary>
    /// Whether to skip metadata during encoding.
    /// </summary>
    private readonly bool skipMetadata;

    /// <summary>
    /// Indicating whether near lossless mode should be used.
    /// </summary>
    private readonly bool nearLossless;

    /// <summary>
    /// The near lossless quality. The range is 0 (maximum preprocessing) to 100 (no preprocessing, the default).
    /// </summary>
    private readonly int nearLosslessQuality;

    /// <summary>
    /// Indicating what file format compression should be used.
    /// Defaults to lossy.
    /// </summary>
    private readonly WebpFileFormatType? fileFormat;

    /// <summary>
    /// The default background color of the canvas when animating.
    /// This color may be used to fill the unused space on the canvas around the frames,
    /// as well as the transparent pixels of the first frame.
    /// The background color is also used when a frame disposal mode is <see cref="FrameDisposalMode.RestoreToBackground"/>.
    /// </summary>
    private readonly Color? backgroundColor;

    /// <summary>
    /// The number of times any animation is repeated.
    /// </summary>
    private readonly ushort? repeatCount;

    /// <summary>
    /// The global configuration.
    /// </summary>
    private readonly Configuration configuration;

    /// <summary>
    /// Initializes a new instance of the <see cref="WebpEncoderCore"/> class.
    /// </summary>
    /// <param name="encoder">The encoder with options.</param>
    /// <param name="configuration">The global configuration.</param>
    public WebpEncoderCore(WebpEncoder encoder, Configuration configuration)
    {
        this.configuration = configuration;
        this.memoryAllocator = configuration.MemoryAllocator;
        this.alphaCompression = encoder.UseAlphaCompression;
        this.fileFormat = encoder.FileFormat;
        this.quality = (uint)encoder.Quality;
        this.method = encoder.Method;
        this.entropyPasses = encoder.EntropyPasses;
        this.spatialNoiseShaping = encoder.SpatialNoiseShaping;
        this.filterStrength = encoder.FilterStrength;
        this.transparentColorMode = encoder.TransparentColorMode;
        this.skipMetadata = encoder.SkipMetadata;
        this.nearLossless = encoder.NearLossless;
        this.nearLosslessQuality = encoder.NearLosslessQuality;
        this.backgroundColor = encoder.BackgroundColor;
        this.repeatCount = encoder.RepeatCount;
    }

    /// <summary>
    /// Encodes the image as webp to the specified stream.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The <see cref="ImageFrame{TPixel}"/> to encode from.</param>
    /// <param name="stream">The <see cref="Stream"/> to encode the image data to.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    public void Encode<TPixel>(Image<TPixel> image, Stream stream, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Guard.NotNull(image, nameof(image));
        Guard.NotNull(stream, nameof(stream));

        if (image.Width > WebpConstants.MaxDimension || image.Height > WebpConstants.MaxDimension)
        {
            WebpThrowHelper.ThrowDimensionsTooLarge(image.Width, image.Height);
        }

        WebpMetadata webpMetadata = image.Metadata.GetWebpMetadata();
        bool lossless;
        if (this.fileFormat is not null)
        {
            lossless = this.fileFormat == WebpFileFormatType.Lossless;
        }
        else
        {
            lossless = webpMetadata.FileFormat == WebpFileFormatType.Lossless;
        }

        // WebP supplies RGB to ICC before lossless packing or lossy YCbCr conversion. One ICCP describes every frame.
        IccProfile? sourceIccProfile = IccProfile.SelectValidProfile(image.Frames.RootFrame.Metadata.IccProfile, image.Metadata.IccProfile);
        IccProfile? outputIccProfile = IccProfile.GetCompatibleProfileForEncoding(
            sourceIccProfile, PixelColorType.RGB, this.memoryAllocator, out ColorProfileConverter? converter);

        // Frame differencing uses working sRGB colors; encoder backgrounds override metadata.
        // Only the ANIM output copy enters the retained profile's space.
        bool hasAnimation = image.Frames.Count > 1;
        Color background = this.backgroundColor ?? webpMetadata.BackgroundColor;
        Color outputBackground = hasAnimation && converter is not null ? converter.Convert<Bgra32>(background) : background;
        ushort repeatCount = this.repeatCount ?? webpMetadata.RepeatCount;

        // Borrow the same row scratch for every frame and both compression paths. Direct sRGB packing needs no scratch.
        // The clear of transparent pixels also uses the vector row, as in the other encoders.
        bool clearTransparentPixels = EncodingUtilities.ShouldReplaceTransparentPixels<TPixel>(this.transparentColorMode);
        using IMemoryOwner<Vector4>? vectorBuffer =
            converter is null && !clearTransparentPixels ? null : this.memoryAllocator.Allocate<Vector4>(image.Width);

        Span<Vector4> vectors = vectorBuffer is null ? default : vectorBuffer.GetSpan();

        if (lossless)
        {
            using Vp8LEncoder encoder = new(
                this.memoryAllocator,
                this.configuration,
                image.Width,
                image.Height,
                this.quality,
                this.skipMetadata,
                this.method,
                this.transparentColorMode,
                this.nearLossless,
                this.nearLosslessQuality);

            long initialPosition = stream.Position;
            bool hasAlpha = false;
            WebpVp8X vp8x = encoder.EncodeHeader(image, stream, hasAnimation, outputIccProfile, outputBackground, repeatCount);

            // Encode the first frame.
            ImageFrame<TPixel> previousFrame = image.Frames.RootFrame;
            WebpFrameMetadata frameMetadata = previousFrame.Metadata.GetWebpMetadata();

            cancellationToken.ThrowIfCancellationRequested();

            hasAlpha |= encoder.Encode(previousFrame, previousFrame.Bounds, frameMetadata, frameMetadata.BlendMode, stream, hasAnimation, converter, vectors);

            if (hasAnimation)
            {
                FrameDisposalMode previousDisposal = frameMetadata.DisposalMode;

                // Encode additional frames
                // This frame is reused to store de-duplicated pixel buffers.
                using ImageFrame<TPixel> encodingFrame = new(image.Configuration, previousFrame.Size);

                for (int i = 1; i < image.Frames.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    ImageFrame<TPixel>? prev = previousDisposal == FrameDisposalMode.RestoreToBackground ? null : previousFrame;
                    ImageFrame<TPixel> currentFrame = image.Frames[i];
                    ImageFrame<TPixel>? nextFrame = i < image.Frames.Count - 1 ? image.Frames[i + 1] : null;

                    frameMetadata = currentFrame.Metadata.GetWebpMetadata();

                    // With Over, a transparent pixel keeps the reference pixel, so matching pixels become transparent. RestoreToBackground
                    // fills the frame area with the background color, so a frame after it uses a canvas of that color.
                    AnimationBlendMode blendMode = frameMetadata.BlendMode == FrameBlendMode.Over ? AnimationBlendMode.Over : AnimationBlendMode.Source;
                    (_, Rectangle bounds, blendMode) =
                        AnimationUtilities.DeDuplicatePixels(
                            image.Configuration,
                            prev,
                            currentFrame,
                            nextFrame,
                            encodingFrame,
                            background,
                            Color.Transparent,
                            blendMode,
                            ClampingMode.Even);

                    // RestoreToBackground fills only the area of the frame with the background color. The next frame uses a canvas of
                    // one color as its reference, so this frame must cover the full image.
                    if (frameMetadata.DisposalMode == FrameDisposalMode.RestoreToBackground)
                    {
                        bounds = currentFrame.Bounds;
                    }

                    // The root encoder has buffers for the whole canvas, and the bounds of a frame are inside the canvas. Each encode derives
                    // all transforms, palettes and references again, so the frames reuse the root encoder and its buffers.
                    // An Over frame that changes to Source must write Source, because source-over blending cannot lower alpha.
                    FrameBlendMode frameBlendMode = blendMode == AnimationBlendMode.Over ? FrameBlendMode.Over : FrameBlendMode.Source;
                    hasAlpha |= encoder.Encode(encodingFrame, bounds, frameMetadata, frameBlendMode, stream, hasAnimation, converter, vectors);

                    previousFrame = currentFrame;
                    previousDisposal = frameMetadata.DisposalMode;
                }
            }

            encoder.EncodeFooter(image, in vp8x, hasAlpha, stream, initialPosition);
        }
        else
        {
            using Vp8Encoder encoder = new(
                this.memoryAllocator,
                this.configuration,
                image.Width,
                image.Height,
                this.quality,
                this.skipMetadata,
                this.method,
                this.entropyPasses,
                this.filterStrength,
                this.spatialNoiseShaping,
                this.alphaCompression,
                this.transparentColorMode);

            long initialPosition = stream.Position;
            bool hasAlpha = false;
            WebpVp8X vp8x = default;
            if (hasAnimation)
            {
                // The alpha flag is updated following encoding.
                vp8x = encoder.EncodeHeader(image, stream, false, true, outputIccProfile, outputBackground, repeatCount);

                // Encode the first frame.
                ImageFrame<TPixel> previousFrame = image.Frames.RootFrame;
                WebpFrameMetadata frameMetadata = previousFrame.Metadata.GetWebpMetadata();
                FrameDisposalMode previousDisposal = frameMetadata.DisposalMode;

                hasAlpha |= encoder.EncodeAnimation(
                    previousFrame, stream, previousFrame.Bounds, frameMetadata, frameMetadata.BlendMode, outputIccProfile, converter, vectors);

                // Encode additional frames
                // This frame is reused to store de-duplicated pixel buffers.
                using ImageFrame<TPixel> encodingFrame = new(image.Configuration, previousFrame.Size);

                for (int i = 1; i < image.Frames.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    ImageFrame<TPixel>? prev = previousDisposal == FrameDisposalMode.RestoreToBackground ? null : previousFrame;
                    ImageFrame<TPixel> currentFrame = image.Frames[i];
                    ImageFrame<TPixel>? nextFrame = i < image.Frames.Count - 1 ? image.Frames[i + 1] : null;

                    frameMetadata = currentFrame.Metadata.GetWebpMetadata();

                    // With Over, a transparent pixel keeps the reference pixel, so matching pixels become transparent. RestoreToBackground
                    // fills the frame area with the background color, so a frame after it uses a canvas of that color.
                    AnimationBlendMode blendMode = frameMetadata.BlendMode == FrameBlendMode.Over ? AnimationBlendMode.Over : AnimationBlendMode.Source;
                    (_, Rectangle bounds, blendMode) =
                        AnimationUtilities.DeDuplicatePixels(
                            image.Configuration,
                            prev,
                            currentFrame,
                            nextFrame,
                            encodingFrame,
                            background,
                            Color.Transparent,
                            blendMode,
                            ClampingMode.Even);

                    // RestoreToBackground fills only the area of the frame with the background color. The next frame uses a canvas of
                    // one color as its reference, so this frame must cover the full image.
                    if (frameMetadata.DisposalMode == FrameDisposalMode.RestoreToBackground)
                    {
                        bounds = currentFrame.Bounds;
                    }

                    // The frame bounds are inside the image, so the buffers of the image-size encoder hold every frame.
                    // Each frame starts from the state of a new encoder, so the output is the same as with an encoder for each frame.
                    // An Over frame that changes to Source must write Source, because source-over blending cannot lower alpha.
                    FrameBlendMode frameBlendMode = blendMode == AnimationBlendMode.Over ? FrameBlendMode.Over : FrameBlendMode.Source;
                    hasAlpha |= encoder.EncodeAnimation(
                        encodingFrame, stream, bounds, frameMetadata, frameBlendMode, outputIccProfile, converter, vectors);

                    previousFrame = currentFrame;
                    previousDisposal = frameMetadata.DisposalMode;
                }

                encoder.EncodeFooter(image, in vp8x, hasAlpha, stream, initialPosition);
            }
            else
            {
                cancellationToken.ThrowIfCancellationRequested();
                encoder.EncodeStatic(stream, image, outputIccProfile, converter, vectors);
                encoder.EncodeFooter(image, in vp8x, hasAlpha, stream, initialPosition);
            }
        }
    }
}
