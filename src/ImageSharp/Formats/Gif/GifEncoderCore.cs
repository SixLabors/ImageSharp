// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.Metadata.Profiles.Xmp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing.Processors.Quantization;

namespace SixLabors.ImageSharp.Formats.Gif;

/// <summary>
/// Implements the GIF encoding protocol.
/// </summary>
internal sealed class GifEncoderCore
{
    /// <summary>
    /// The encoder options.
    /// </summary>
    private readonly GifEncoder encoder;

    /// <summary>
    /// Used for allocating memory during processing operations.
    /// </summary>
    private readonly MemoryAllocator memoryAllocator;

    /// <summary>
    /// Configuration bound to the encoding operation.
    /// </summary>
    private readonly Configuration configuration;

    /// <summary>
    /// Whether to skip metadata during encode.
    /// </summary>
    private readonly bool skipMetadata;

    /// <summary>
    /// The color table mode: Global or local.
    /// </summary>
    private FrameColorTableMode? colorTableMode;

    /// <summary>
    /// The pixel sampling strategy for global quantization.
    /// </summary>
    private readonly IPixelSamplingStrategy pixelSamplingStrategy;

    /// <summary>
    /// The number of times any animation is repeated.
    /// </summary>
    private readonly ushort? repeatCount;

    /// <summary>
    /// The transparent color mode.
    /// </summary>
    private readonly TransparentColorMode transparentColorMode;

    /// <summary>
    /// Initializes a new instance of the <see cref="GifEncoderCore"/> class.
    /// </summary>
    /// <param name="configuration">The configuration which allows altering default behavior or extending the library.</param>
    /// <param name="encoder">The encoder with options.</param>
    public GifEncoderCore(Configuration configuration, GifEncoder encoder)
    {
        this.configuration = configuration;
        this.memoryAllocator = configuration.MemoryAllocator;
        this.encoder = encoder;
        this.skipMetadata = encoder.SkipMetadata;
        this.colorTableMode = encoder.ColorTableMode;
        this.pixelSamplingStrategy = encoder.PixelSamplingStrategy;
        this.repeatCount = encoder.RepeatCount;
        this.transparentColorMode = encoder.TransparentColorMode;
    }

    /// <summary>
    /// Encodes the image to the specified stream from the <see cref="Image{TPixel}"/>.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The <see cref="Image{TPixel}"/> to encode from.</param>
    /// <param name="stream">The <see cref="Stream"/> to encode the image data to.</param>
    /// <param name="cancellationToken">The token to request cancellation.</param>
    public void Encode<TPixel>(Image<TPixel> image, Stream stream, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Guard.NotNull(image, nameof(image));
        Guard.NotNull(stream, nameof(stream));

        // GIF has one profile for every frame and color table. Use the root frame's profile before the image-wide fallback.
        IccProfile? sourceIccProfile = IccProfile.SelectValidProfile(image.Frames.RootFrame.Metadata.IccProfile, image.Metadata.IccProfile);
        IccProfile? outputIccProfile = IccProfile.GetCompatibleProfileForEncoding(
            sourceIccProfile, PixelColorType.Indexed, this.memoryAllocator, out ColorProfileConverter? colorProfileConverter);

        // Each entry needs four vector components. Reuse this storage for every table.
        // The normal path needs no ICC storage. GIF tables contain at most 256 entries.
        using IMemoryOwner<float>? paletteConversionOwner = colorProfileConverter is null
            ? null
            : this.memoryAllocator.Allocate<float>(QuantizerConstants.MaxColors * 4);

        Memory<float> paletteConversionBuffer = paletteConversionOwner?.Memory ?? Memory<float>.Empty;

        GifMetadata gifMetadata = image.Metadata.CloneGifMetadata();
        this.colorTableMode ??= gifMetadata.ColorTableMode;
        bool useGlobalTable = this.colorTableMode == FrameColorTableMode.Global;
        bool useGlobalTableForFirstFrame = useGlobalTable;

        // Work out if there is an explicit transparent index set for the frame. We use that to ensure the
        // correct value is set for the background index when quantizing.
        GifFrameMetadata frameMetadata = GetGifFrameMetadata(image.Frames.RootFrame, -1);
        if (frameMetadata.ColorTableMode == FrameColorTableMode.Local)
        {
            useGlobalTableForFirstFrame = false;
        }

        // Quantize the first image frame returning a palette.
        IndexedImageFrame<TPixel>? quantized = null;
        IQuantizer? globalQuantizer = this.encoder.Quantizer;
        TransparentColorMode mode = this.transparentColorMode;

        // Create a new quantizer options instance augmenting the transparent color mode to match the encoder.
        QuantizerOptions options = (this.encoder.Quantizer?.Options ?? new QuantizerOptions()).DeepClone(o =>
        {
            o.TransparentColorMode = mode;

            // Animated GIF delta frames can use one padded color-table index as transparency.
            // Express that through MaxColors so custom quantizers receive the same budget.
            if (image.Frames.Count > 1 && o.MaxColors == QuantizerConstants.MaxColors)
            {
                o.MaxColors = QuantizerConstants.MaxColors - 1;
            }
        });

        if (globalQuantizer is null)
        {
            // Is this a gif with color information. If so use that, otherwise use the adaptive hexadecatree quantizer.
            if (gifMetadata.ColorTableMode == FrameColorTableMode.Global && gifMetadata.GlobalColorTable?.Length > 0)
            {
                int ti = this.GetTransparentIndex(quantized, frameMetadata);
                if (ti >= 0 || gifMetadata.GlobalColorTable.Value.Length < 256)
                {
                    // We avoid dithering and match colors exactly to preserve the original colors. The first frame
                    // quantizes with these options too, so they replace the default options.
                    options = options.DeepClone(o =>
                    {
                        o.Dither = null;
                        o.ColorMatchingMode = ColorMatchingMode.Exact;
                    });

                    globalQuantizer = new PaletteQuantizer(gifMetadata.GlobalColorTable.Value, options, ti, Color.Transparent);
                }
                else
                {
                    globalQuantizer = new HexadecatreeQuantizer(options);
                }
            }
            else
            {
                globalQuantizer = new HexadecatreeQuantizer(options);
            }
        }

        // Quantize the first frame.
        IPixelSamplingStrategy strategy = this.pixelSamplingStrategy;

        ImageFrame<TPixel> encodingFrame = image.Frames.RootFrame;

        // This color is encoded as the logical-screen background index and is also
        // used when de-duplicating frames that restore to the GIF background.
        Color backgroundColor = this.encoder.BackgroundColor ?? gifMetadata.BackgroundColor ?? Color.Transparent;
        byte backgroundIndex = 0;
        if (useGlobalTableForFirstFrame)
        {
            using IQuantizer<TPixel> firstFrameQuantizer = globalQuantizer.CreatePixelSpecificQuantizer<TPixel>(this.configuration, options);
            if (useGlobalTable)
            {
                firstFrameQuantizer.BuildPalette(strategy, image);
            }
            else
            {
                firstFrameQuantizer.BuildPalette(strategy, encodingFrame);
            }

            quantized = firstFrameQuantizer.QuantizeFrame(encodingFrame, encodingFrame.Bounds);
            TPixel backgroundPixel = backgroundColor.ToPixel<TPixel>(this.configuration);

            // Select against the working sRGB palette. The written table retains this index after its RGB colors are transformed.
            backgroundIndex = firstFrameQuantizer.GetQuantizedColor(backgroundPixel, out _);
        }
        else
        {
            quantized = this.QuantizeFrameAndUpdateMetadata(
                encodingFrame,
                globalQuantizer,
                default,
                encodingFrame.Bounds,
                frameMetadata,
                true,
                false,
                frameMetadata.HasTransparency ? frameMetadata.TransparencyIndex : -1,
                Color.Transparent);
        }

        // Own the quantized frame through header, extension and frame writes, including failures before frame encoding begins.
        using IndexedImageFrame<TPixel> quantizedOwner = quantized;

        // Write the header.
        WriteHeader(stream);

        // Write the LSD.
        int transparencyIndex = this.GetTransparentIndex(quantized, null);
        if (transparencyIndex >= 0)
        {
            frameMetadata.HasTransparency = true;
            frameMetadata.TransparencyIndex = ClampIndex(transparencyIndex);
        }

        // Get the number of bits.
        int bitDepth = ColorNumerics.GetBitsNeededForColorDepth(quantized.Palette.Length);
        this.WriteLogicalScreenDescriptor(image.Metadata, image.Width, image.Height, backgroundIndex, useGlobalTable, bitDepth, stream);

        if (useGlobalTable)
        {
            this.WriteColorTable(quantized, bitDepth, stream, colorProfileConverter, paletteConversionBuffer);
        }

        // ICC describes the written colors, so SkipMetadata must not suppress it.
        if (outputIccProfile is not null)
        {
            WriteIccProfile(outputIccProfile, stream);
        }

        if (!this.skipMetadata)
        {
            // Write the comments.
            this.WriteComments(gifMetadata, stream);

            // Write application extensions.
            XmpProfile? xmpProfile = image.Metadata.XmpProfile ?? image.Frames.RootFrame.Metadata.XmpProfile;
            this.WriteApplicationExtensions(stream, image.Frames.Count, this.repeatCount ?? gifMetadata.RepeatCount, xmpProfile);
        }

        // Finish the GIF stream after frame encoding. The outer owner disposes the palette and indices even if this write fails.
        try
        {
            this.EncodeFirstFrame(stream, frameMetadata, quantized, colorProfileConverter, paletteConversionBuffer, cancellationToken);

            // Subsequent frames still select indices against the working palette, which ICC output leaves unchanged.
            if (image.Frames.Count > 1)
            {
                using PaletteQuantizer<TPixel> globalFrameQuantizer = new(this.configuration, globalQuantizer.Options, quantized.Palette.ToArray());
                this.EncodeAdditionalFrames(
                    stream,
                    image,
                    globalQuantizer,
                    globalFrameQuantizer,
                    backgroundColor,
                    transparencyIndex,
                    frameMetadata.DisposalMode,
                    colorProfileConverter,
                    paletteConversionBuffer,
                    cancellationToken);
            }
        }
        finally
        {
            stream.WriteByte(GifConstants.EndIntroducer);
        }
    }

    /// <summary>
    /// Gets a copy of the GIF metadata of a frame. A frame of the global color table gets the transparency index of that table.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="frame">The frame.</param>
    /// <param name="transparencyIndex">The transparency index of the global color table, or -1 when it has none.</param>
    /// <returns>The metadata copy.</returns>
    private static GifFrameMetadata GetGifFrameMetadata<TPixel>(ImageFrame<TPixel> frame, int transparencyIndex)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        GifFrameMetadata metadata = frame.Metadata.CloneGifMetadata();
        if (metadata.ColorTableMode == FrameColorTableMode.Global && transparencyIndex > -1)
        {
            metadata.HasTransparency = true;
            metadata.TransparencyIndex = ClampIndex(transparencyIndex);
        }

        return metadata;
    }

    /// <summary>
    /// Encodes later frames while retaining the working palette and background for frame differencing.
    /// </summary>
    /// <typeparam name="TPixel">The image pixel format.</typeparam>
    /// <param name="stream">The output stream.</param>
    /// <param name="image">The source animation.</param>
    /// <param name="globalQuantizer">The quantizer used to build new local palettes.</param>
    /// <param name="globalFrameQuantizer">The quantizer that reuses the working global palette.</param>
    /// <param name="backgroundColor">The resolved sRGB disposal background.</param>
    /// <param name="globalTransparencyIndex">The first frame's transparent palette index.</param>
    /// <param name="previousDisposalMode">The first frame's disposal mode.</param>
    /// <param name="colorProfileConverter">The converter used only when writing color tables.</param>
    /// <param name="paletteConversionBuffer">Storage shared by all output color tables.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    private void EncodeAdditionalFrames<TPixel>(
        Stream stream,
        Image<TPixel> image,
        IQuantizer globalQuantizer,
        PaletteQuantizer<TPixel> globalFrameQuantizer,
        Color backgroundColor,
        int globalTransparencyIndex,
        FrameDisposalMode previousDisposalMode,
        ColorProfileConverter? colorProfileConverter,
        Memory<float> paletteConversionBuffer,
        CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Each frame is compared with the frame that the decoder builds it on. The disposal mode of each frame selects that frame.
        ImageFrame<TPixel> rootFrame = image.Frames.RootFrame;
        ImageFrame<TPixel>? referenceFrame = AnimationUtilities.SelectReferenceFrame(previousDisposalMode, rootFrame, null);

        // This frame is reused to store de-duplicated pixel buffers.
        using ImageFrame<TPixel> encodingFrame = new(rootFrame.Configuration, rootFrame.Size);

        for (int i = 1; i < image.Frames.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Gather the metadata for this frame.
            ImageFrame<TPixel> currentFrame = image.Frames[i];
            ImageFrame<TPixel>? nextFrame = i < image.Frames.Count - 1 ? image.Frames[i + 1] : null;
            GifFrameMetadata gifMetadata = GetGifFrameMetadata(currentFrame, globalTransparencyIndex);
            bool useLocal = this.colorTableMode == FrameColorTableMode.Local || (gifMetadata.ColorTableMode == FrameColorTableMode.Local);

            this.EncodeAdditionalFrame(
                stream,
                referenceFrame,
                currentFrame,
                nextFrame,
                encodingFrame,
                globalQuantizer,
                globalFrameQuantizer,
                useLocal,
                gifMetadata,
                backgroundColor,
                colorProfileConverter,
                paletteConversionBuffer);

            referenceFrame = AnimationUtilities.SelectReferenceFrame(gifMetadata.DisposalMode, currentFrame, referenceFrame);
        }
    }

    /// <summary>
    /// Writes the first frame and converts its local table when one is required.
    /// </summary>
    /// <typeparam name="TPixel">The image pixel format.</typeparam>
    /// <param name="stream">The output stream.</param>
    /// <param name="metadata">The first frame's GIF metadata.</param>
    /// <param name="quantized">The working palette and frame indices.</param>
    /// <param name="colorProfileConverter">The converter used only when writing color tables.</param>
    /// <param name="paletteConversionBuffer">Storage shared by all output color tables.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    private void EncodeFirstFrame<TPixel>(
        Stream stream,
        GifFrameMetadata metadata,
        IndexedImageFrame<TPixel> quantized,
        ColorProfileConverter? colorProfileConverter,
        Memory<float> paletteConversionBuffer,
        CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        cancellationToken.ThrowIfCancellationRequested();

        this.WriteGraphicalControlExtension(metadata, stream);

        Buffer2D<byte> indices = ((IPixelSource)quantized).PixelBuffer;
        Rectangle interest = indices.Bounds;
        bool useLocal = this.colorTableMode == FrameColorTableMode.Local || (metadata.ColorTableMode == FrameColorTableMode.Local);
        int bitDepth = ColorNumerics.GetBitsNeededForColorDepth(quantized.Palette.Length);

        this.WriteImageDescriptor(interest, useLocal, bitDepth, stream);

        if (useLocal)
        {
            this.WriteColorTable(quantized, bitDepth, stream, colorProfileConverter, paletteConversionBuffer);
        }

        this.WriteImageData(indices, stream, quantized.Palette.Length, metadata.TransparencyIndex);
    }

    /// <summary>
    /// Finds changed pixels in sRGB, quantizes them, and writes their indices and output color table.
    /// </summary>
    /// <typeparam name="TPixel">The image pixel format.</typeparam>
    /// <param name="stream">The output stream.</param>
    /// <param name="referenceFrame">The frame that the decoder builds this frame on, or null for the background.</param>
    /// <param name="currentFrame">The source frame to encode.</param>
    /// <param name="nextFrame">The following source frame, or null for the final frame.</param>
    /// <param name="encodingFrame">The reusable frame for changed pixels.</param>
    /// <param name="globalQuantizer">The quantizer used to build new local palettes.</param>
    /// <param name="globalFrameQuantizer">The quantizer that reuses the working global palette.</param>
    /// <param name="useLocal">Whether this frame writes a local table.</param>
    /// <param name="metadata">The frame's GIF metadata.</param>
    /// <param name="backgroundColor">The resolved sRGB disposal background.</param>
    /// <param name="colorProfileConverter">The converter used only when writing color tables.</param>
    /// <param name="paletteConversionBuffer">Storage shared by all output color tables.</param>
    private void EncodeAdditionalFrame<TPixel>(
        Stream stream,
        ImageFrame<TPixel>? referenceFrame,
        ImageFrame<TPixel> currentFrame,
        ImageFrame<TPixel>? nextFrame,
        ImageFrame<TPixel> encodingFrame,
        IQuantizer globalQuantizer,
        PaletteQuantizer<TPixel> globalFrameQuantizer,
        bool useLocal,
        GifFrameMetadata metadata,
        Color backgroundColor,
        ColorProfileConverter? colorProfileConverter,
        Memory<float> paletteConversionBuffer)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Capture any explicit transparency index from the metadata.
        // We use it to determine the value to use to replace duplicate pixels.
        bool useTransparency = metadata.HasTransparency;
        int transparencyIndex = useTransparency ? metadata.TransparencyIndex : -1;

        // A reference frame never has RestoreToBackground disposal. Without a reference frame, the frame disposal mode selects the
        // color. That color is also the canvas, so a pixel that matches the canvas gets the same color.
        Color background = !useTransparency && referenceFrame is null && metadata.DisposalMode == FrameDisposalMode.RestoreToBackground
            ? backgroundColor
            : Color.Transparent;

        // The encoder compares the frame with the reference frame and quantizes only the changed area. A GIF decoder keeps the
        // reference pixel under a transparent index, so matching pixels become the transparent placeholder. A frame without changes
        // still holds placeholders, so each additional frame needs a transparent index.
        (_, Rectangle bounds) =
            AnimationUtilities.DeDuplicatePixels(
                this.configuration,
                referenceFrame,
                currentFrame,
                nextFrame,
                encodingFrame,
                background,
                background,
                AnimationBlendMode.Mask);

        // GIF89a section 23 restores only the area of a RestoreToBackground frame to the background color. The next frame uses a
        // canvas of one color as its reference, so this frame must cover the full image.
        if (metadata.DisposalMode == FrameDisposalMode.RestoreToBackground)
        {
            bounds = currentFrame.Bounds;
        }

        using IndexedImageFrame<TPixel> quantized = this.QuantizeFrameAndUpdateMetadata(
                encodingFrame,
                globalQuantizer,
                globalFrameQuantizer,
                bounds,
                metadata,
                useLocal,
                true,
                transparencyIndex,
                background);

        this.WriteGraphicalControlExtension(metadata, stream);

        int bitDepth = ColorNumerics.GetBitsNeededForColorDepth(quantized.Palette.Length);
        this.WriteImageDescriptor(bounds, useLocal, bitDepth, stream);

        if (useLocal)
        {
            this.WriteColorTable(quantized, bitDepth, stream, colorProfileConverter, paletteConversionBuffer);
        }

        Buffer2D<byte> indices = ((IPixelSource)quantized).PixelBuffer;
        this.WriteImageData(indices, stream, quantized.Palette.Length, metadata.TransparencyIndex);
    }

    /// <summary>
    /// Quantizes the area of a frame with a local or the global palette, and sets the transparency of the frame metadata.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="encodingFrame">The frame to quantize.</param>
    /// <param name="globalQuantizer">The quantizer of the global color table.</param>
    /// <param name="globalFrameQuantizer">The frame quantizer of the global palette.</param>
    /// <param name="bounds">The area of the frame to quantize.</param>
    /// <param name="metadata">The metadata of the frame. It gets the transparency.</param>
    /// <param name="useLocal">Whether the frame uses a local color table.</param>
    /// <param name="requiresTransparency">Whether the frame needs a transparent index.</param>
    /// <param name="transparencyIndex">The transparency index of the global palette, or -1 when it has none.</param>
    /// <param name="transparentColor">The color of the transparent index.</param>
    /// <returns>The indexed frame.</returns>
    private IndexedImageFrame<TPixel> QuantizeFrameAndUpdateMetadata<TPixel>(
        ImageFrame<TPixel> encodingFrame,
        IQuantizer globalQuantizer,
        PaletteQuantizer<TPixel> globalFrameQuantizer,
        Rectangle bounds,
        GifFrameMetadata metadata,
        bool useLocal,
        bool requiresTransparency,
        int transparencyIndex,
        Color transparentColor)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        IndexedImageFrame<TPixel> quantized;
        if (useLocal)
        {
            // Reassign using the current frame and details.
            if (metadata.LocalColorTable?.Length > 0)
            {
                // We can use the color data from the decoded metadata here.
                // We avoid dithering and match colors exactly to preserve the original colors.
                ReadOnlyMemory<Color> palette = metadata.LocalColorTable.Value;
                if (requiresTransparency && !metadata.HasTransparency)
                {
                    // The frame was de-duplicated against the previous frame, replacing matching
                    // pixels with the transparent placeholder, but the metadata does not yet carry
                    // a transparent index. Reserve one so those pixels encode as transparent.
                    metadata.HasTransparency = true;

                    if (palette.Length < 256)
                    {
                        // We can use the existing palette and set the transparent index as the length.
                        // decoders will ignore this value.
                        transparencyIndex = palette.Length;
                        metadata.TransparencyIndex = ClampIndex(transparencyIndex);

                        QuantizerOptions options = globalQuantizer.Options.DeepClone(o =>
                        {
                            o.MaxColors = palette.Length;
                            o.Dither = null;
                            o.ColorMatchingMode = ColorMatchingMode.Exact;
                        });
                        PaletteQuantizer quantizer = new(palette, options, transparencyIndex, transparentColor);
                        using IQuantizer<TPixel> frameQuantizer = quantizer.CreatePixelSpecificQuantizer<TPixel>(this.configuration);
                        quantized = frameQuantizer.BuildPaletteAndQuantizeFrame(encodingFrame, bounds);
                    }
                    else
                    {
                        // We must quantize the frame to generate a local color table.
                        using IQuantizer<TPixel> frameQuantizer = globalQuantizer.CreatePixelSpecificQuantizer<TPixel>(this.configuration);
                        quantized = frameQuantizer.BuildPaletteAndQuantizeFrame(encodingFrame, bounds);

                        // The transparency index derived by the quantizer will differ from the index
                        // within the metadata. We need to update the metadata to reflect this.
                        int derivedTransparencyIndex = this.GetTransparentIndex(quantized, null);
                        metadata.TransparencyIndex = ClampIndex(derivedTransparencyIndex);
                    }
                }
                else
                {
                    // Just use the local palette.
                    QuantizerOptions paletteOptions = globalQuantizer.Options.DeepClone(o =>
                    {
                        o.MaxColors = palette.Length;
                        o.Dither = null;
                        o.ColorMatchingMode = ColorMatchingMode.Exact;
                    });
                    PaletteQuantizer quantizer = new(palette, paletteOptions, transparencyIndex, transparentColor);
                    using IQuantizer<TPixel> frameQuantizer = quantizer.CreatePixelSpecificQuantizer<TPixel>(this.configuration, quantizer.Options);
                    quantized = frameQuantizer.BuildPaletteAndQuantizeFrame(encodingFrame, bounds);
                }
            }
            else
            {
                // We must quantize the frame to generate a local color table.
                using IQuantizer<TPixel> frameQuantizer = globalQuantizer.CreatePixelSpecificQuantizer<TPixel>(this.configuration);
                quantized = frameQuantizer.BuildPaletteAndQuantizeFrame(encodingFrame, bounds);

                // The transparency index derived by the quantizer might differ from the index
                // within the metadata. We need to update the metadata to reflect this.
                int derivedTransparencyIndex = this.GetTransparentIndex(quantized, null);
                if (derivedTransparencyIndex < 0)
                {
                    // If no index is found set to the palette length, this trick allows us to fake transparency without an explicit index.
                    derivedTransparencyIndex = quantized.Palette.Length;
                }

                metadata.TransparencyIndex = ClampIndex(derivedTransparencyIndex);

                if (requiresTransparency)
                {
                    metadata.HasTransparency = true;
                }
            }
        }
        else
        {
            // Quantize the image using the global palette.
            // Individual frames, though using the shared palette, can use a different transparent index
            // to represent transparency.

            // The frame was de-duplicated against the previous frame, replacing matching pixels with
            // the transparent placeholder. When the whole frame matches there is no captured difference,
            // yet every pixel is still a placeholder, so we must always reserve a transparent index here;
            // otherwise the placeholder pixels are matched to the nearest (typically darkest) palette color.
            if (requiresTransparency && !metadata.HasTransparency)
            {
                metadata.HasTransparency = true;

                // Normally we pad one index past the palette so the (out of range) value is treated as
                // transparent by decoders without growing the color table. A full 256-color palette leaves
                // no room to pad within the 8-bit index space (index 256 wraps to 0 when written and exceeds
                // the maximum GIF bit depth), so reuse the last in-range index for transparency instead.
                transparencyIndex = Math.Min(globalFrameQuantizer.Palette.Length, byte.MaxValue);
                metadata.TransparencyIndex = ClampIndex(transparencyIndex);
            }

            globalFrameQuantizer.SetTransparencyIndex(transparencyIndex, transparentColor.ToPixel<TPixel>(this.configuration));
            quantized = globalFrameQuantizer.QuantizeFrame(encodingFrame, bounds);
        }

        return quantized;
    }

    /// <summary>
    /// Limits a palette index to the byte range.
    /// </summary>
    /// <param name="value">The index.</param>
    /// <returns>The index from 0 to 255.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte ClampIndex(int value) => (byte)Math.Clamp(value, byte.MinValue, byte.MaxValue);

    /// <summary>
    /// Returns the index of the transparent color in the palette.
    /// </summary>
    /// <param name="quantized">The current quantized frame.</param>
    /// <param name="metadata">The current gif frame metadata.</param>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <returns>The <see cref="int"/>.</returns>
    private int GetTransparentIndex<TPixel>(IndexedImageFrame<TPixel>? quantized, GifFrameMetadata? metadata)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (metadata?.HasTransparency == true)
        {
            return metadata.TransparencyIndex;
        }

        int index = -1;
        if (quantized != null)
        {
            TPixel transparentPixel = PixelOperations<TPixel>.Instance.FromVector4WithoutCompanding(
                this.configuration,
                Vector4.Zero,
                PixelVectorRepresentation.UnassociatedNormalized);

            ReadOnlySpan<TPixel> palette = quantized.Palette.Span;

            // Transparent pixels are much more likely to be found at the end of a palette.
            for (int i = palette.Length - 1; i >= 0; i--)
            {
                if (palette[i].Equals(transparentPixel))
                {
                    index = i;
                }
            }
        }

        return index;
    }

    /// <summary>
    /// Writes the file header signature and version to the stream.
    /// </summary>
    /// <param name="stream">The stream to write to.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteHeader(Stream stream) => stream.Write(GifConstants.MagicNumber);

    /// <summary>
    /// Writes the logical screen descriptor to the stream.
    /// </summary>
    /// <param name="metadata">The image metadata.</param>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="backgroundIndex">The index to set the default background index to.</param>
    /// <param name="useGlobalTable">Whether to use a global or local color table.</param>
    /// <param name="bitDepth">The bit depth of the color palette.</param>
    /// <param name="stream">The stream to write to.</param>
    private void WriteLogicalScreenDescriptor(
        ImageMetadata metadata,
        int width,
        int height,
        byte backgroundIndex,
        bool useGlobalTable,
        int bitDepth,
        Stream stream)
    {
        byte packedValue = GifLogicalScreenDescriptor.GetPackedValue(useGlobalTable, bitDepth - 1, false, bitDepth - 1);

        // The Pixel Aspect Ratio is defined to be the quotient of the pixel's
        // width over its height.  The value range in this field allows
        // specification of the widest pixel of 4:1 to the tallest pixel of
        // 1:4 in increments of 1/64th.
        //
        // Values :        0 -   No aspect ratio information is given.
        //            1..255 -   Value used in the computation.
        //
        // Aspect Ratio = (Pixel Aspect Ratio + 15) / 64
        byte ratio = 0;

        if (metadata.ResolutionUnits == PixelResolutionUnit.AspectRatio)
        {
            double hr = metadata.HorizontalResolution;
            double vr = metadata.VerticalResolution;
            if (hr != vr)
            {
                if (hr > vr)
                {
                    ratio = (byte)((hr * 64) - 15);
                }
                else
                {
                    ratio = (byte)((1 / vr * 64) - 15);
                }
            }
        }

        GifLogicalScreenDescriptor descriptor = new(
            width: (ushort)width,
            height: (ushort)height,
            packed: packedValue,
            backgroundColorIndex: backgroundIndex,
            ratio);

        Span<byte> buffer = stackalloc byte[20];
        descriptor.WriteTo(buffer);

        stream.Write(buffer, 0, GifLogicalScreenDescriptor.Size);
    }

    /// <summary>
    /// Writes an ICC.1 Annex B.5 application extension before the first image descriptor.
    /// </summary>
    /// <param name="profile">The compatible profile selected for all output color tables.</param>
    /// <param name="stream">The output stream.</param>
    private static void WriteIccProfile(IccProfile profile, Stream stream)
    {
        ReadOnlySpan<byte> data = profile.GetData().Span;
        stream.WriteByte(GifConstants.ExtensionIntroducer);
        stream.WriteByte(GifConstants.ApplicationExtensionLabel);
        stream.WriteByte(GifConstants.ApplicationBlockSize);
        stream.Write(GifConstants.IccApplicationIdentificationBytes);

        // GIF prefixes each data subblock with its byte count. Each slice borrows the profile's bytes for this synchronous write.
        // Annex B.5 uses ordinary subblocks, with at most 255 profile bytes and no sequence-number fields.
        for (int offset = 0; offset < data.Length;)
        {
            int length = Math.Min(byte.MaxValue, data.Length - offset);
            stream.WriteByte((byte)length);
            stream.Write(data.Slice(offset, length));
            offset += length;
        }

        // A zero-length subblock ends the extension; the next extension or image descriptor follows it.
        stream.WriteByte(GifConstants.Terminator);
    }

    /// <summary>
    /// Writes the application extension to the stream.
    /// </summary>
    /// <param name="stream">The stream to write to.</param>
    /// <param name="frameCount">The frame count fo this image.</param>
    /// <param name="repeatCount">The animated image repeat count.</param>
    /// <param name="xmpProfile">The XMP metadata profile. Null if profile is not to be written.</param>
    private void WriteApplicationExtensions(Stream stream, int frameCount, ushort repeatCount, XmpProfile? xmpProfile)
    {
        // Application Extension: Loop repeat count.
        if (frameCount > 1 && repeatCount != 1)
        {
            GifNetscapeLoopingApplicationExtension loopingExtension = new(repeatCount);
            this.WriteExtension(loopingExtension, stream);
        }

        // Application Extension: XMP Profile.
        byte[]? xmpData = xmpProfile?.GetDataForEncoding();
        if (xmpData != null)
        {
            GifXmpApplicationExtension xmpExtension = new(xmpData);
            this.WriteExtension(xmpExtension, stream);
        }
    }

    /// <summary>
    /// Writes the image comments to the stream.
    /// </summary>
    /// <param name="metadata">The metadata to be extract the comment data.</param>
    /// <param name="stream">The stream to write to.</param>
    private void WriteComments(GifMetadata metadata, Stream stream)
    {
        if (metadata.Comments.Count == 0)
        {
            return;
        }

        Span<byte> buffer = stackalloc byte[2];

        for (int i = 0; i < metadata.Comments.Count; i++)
        {
            string comment = metadata.Comments[i];
            buffer[1] = GifConstants.CommentLabel;
            buffer[0] = GifConstants.ExtensionIntroducer;
            stream.Write(buffer);

            // Comment will be stored in chunks of 255 bytes, if it exceeds this size.
            ReadOnlySpan<char> commentSpan = comment.AsSpan();
            int idx = 0;
            for (;
                idx <= comment.Length - GifConstants.MaxCommentSubBlockLength;
                idx += GifConstants.MaxCommentSubBlockLength)
            {
                WriteCommentSubBlock(stream, commentSpan, idx, GifConstants.MaxCommentSubBlockLength);
            }

            // Write the length bytes, if any, to another sub block.
            if (idx < comment.Length)
            {
                int remaining = comment.Length - idx;
                WriteCommentSubBlock(stream, commentSpan, idx, remaining);
            }

            stream.WriteByte(GifConstants.Terminator);
        }
    }

    /// <summary>
    /// Writes a comment sub-block to the stream.
    /// </summary>
    /// <param name="stream">The stream to write to.</param>
    /// <param name="commentSpan">Comment as a Span.</param>
    /// <param name="idx">Current start index.</param>
    /// <param name="length">The length of the string to write. Should not exceed 255 bytes.</param>
    private static void WriteCommentSubBlock(Stream stream, ReadOnlySpan<char> commentSpan, int idx, int length)
    {
        string subComment = commentSpan.Slice(idx, length).ToString();
        byte[] subCommentBytes = GifConstants.Encoding.GetBytes(subComment);
        stream.WriteByte((byte)length);
        stream.Write(subCommentBytes, 0, length);
    }

    /// <summary>
    /// Writes the optional graphics control extension to the stream.
    /// </summary>
    /// <param name="metadata">The metadata of the image or frame.</param>
    /// <param name="stream">The stream to write to.</param>
    private void WriteGraphicalControlExtension(GifFrameMetadata metadata, Stream stream)
    {
        bool hasTransparency = metadata.HasTransparency;

        byte packedValue = GifGraphicControlExtension.GetPackedValue(
            disposalMode: metadata.DisposalMode,
            transparencyFlag: hasTransparency);

        // The delay field has 16 bits. A delay outside the field is written as the nearest delay that the field holds. The other
        // encoders also saturate a frame delay that their format cannot hold.
        GifGraphicControlExtension extension = new(
            packed: packedValue,
            delayTime: (ushort)Math.Clamp(metadata.FrameDelay, 0, ushort.MaxValue),
            transparencyIndex: hasTransparency ? metadata.TransparencyIndex : byte.MinValue);

        this.WriteExtension(extension, stream);
    }

    /// <summary>
    /// Writes the provided extension to the stream.
    /// </summary>
    /// <typeparam name="TGifExtension">The type of gif extension.</typeparam>
    /// <param name="extension">The extension to write to the stream.</param>
    /// <param name="stream">The stream to write to.</param>
    private void WriteExtension<TGifExtension>(TGifExtension extension, Stream stream)
        where TGifExtension : struct, IGifExtension
    {
        int extensionSize = extension.ContentLength;

        if (extensionSize == 0)
        {
            return;
        }

        IMemoryOwner<byte>? owner = null;
        scoped Span<byte> extensionBuffer = []; // workaround compiler limitation
        if (extensionSize > 128)
        {
            owner = this.memoryAllocator.Allocate<byte>(extensionSize + 3);
            extensionBuffer = owner.GetSpan();
        }
        else
        {
            extensionBuffer = stackalloc byte[extensionSize + 3];
        }

        extensionBuffer[0] = GifConstants.ExtensionIntroducer;
        extensionBuffer[1] = extension.Label;

        extension.WriteTo(extensionBuffer[2..]);

        extensionBuffer[extensionSize + 2] = GifConstants.Terminator;

        stream.Write(extensionBuffer, 0, extensionSize + 3);
        owner?.Dispose();
    }

    /// <summary>
    /// Writes the image frame descriptor to the stream.
    /// </summary>
    /// <param name="rectangle">The frame location and size.</param>
    /// <param name="hasColorTable">Whether to use the global color table.</param>
    /// <param name="bitDepth">The bit depth of the color palette.</param>
    /// <param name="stream">The stream to write to.</param>
    private void WriteImageDescriptor(Rectangle rectangle, bool hasColorTable, int bitDepth, Stream stream)
    {
        byte packedValue = GifImageDescriptor.GetPackedValue(
            localColorTableFlag: hasColorTable,
            interfaceFlag: false,
            sortFlag: false,
            localColorTableSize: bitDepth - 1);

        GifImageDescriptor descriptor = new(
            left: (ushort)rectangle.X,
            top: (ushort)rectangle.Y,
            width: (ushort)rectangle.Width,
            height: (ushort)rectangle.Height,
            packed: packedValue);

        Span<byte> buffer = stackalloc byte[20];
        descriptor.WriteTo(buffer);

        stream.Write(buffer, 0, GifImageDescriptor.Size);
    }

    /// <summary>
    /// Writes the color table to the stream.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The <see cref="ImageFrame{TPixel}"/> to encode.</param>
    /// <param name="bitDepth">The bit depth of the color palette.</param>
    /// <param name="stream">The stream to write to.</param>
    /// <param name="colorProfileConverter">The converter from sRGB to the output profile, or null for normal RGB output.</param>
    /// <param name="paletteConversionBuffer">Storage owned by Encode and reused for palette conversion.</param>
    private void WriteColorTable<TPixel>(
        IndexedImageFrame<TPixel> image,
        int bitDepth,
        Stream stream,
        ColorProfileConverter? colorProfileConverter,
        Memory<float> paletteConversionBuffer)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // The maximum number of colors for the bit depth
        int colorTableLength = ColorNumerics.GetColorCountForBitDepth(bitDepth) * Unsafe.SizeOf<Rgb24>();

        using IMemoryOwner<byte> colorTable = this.memoryAllocator.Allocate<byte>(colorTableLength, AllocationOptions.Clean);
        Span<byte> colorTableSpan = colorTable.GetSpan();

        ReadOnlySpan<TPixel> palette = image.Palette.Span;
        if (colorProfileConverter is null)
        {
            PixelOperations<TPixel>.Instance.To(this.configuration, palette, MemoryMarshal.Cast<byte, Rgb24>(colorTableSpan));
        }
        else
        {
            Span<Vector4> vectors = MemoryMarshal.Cast<float, Vector4>(paletteConversionBuffer.Span)[..palette.Length];

            // Quantization and frame differencing use the original sRGB palette. Transform into separate storage before final byte packing.
            // The shared converter reads straight RGB from TPixel; GIF transparency remains an index in the graphic control extension.
            colorProfileConverter.Convert(this.configuration, palette, vectors);
            Span<Rgb24> output = MemoryMarshal.Cast<byte, Rgb24>(colorTableSpan)[..palette.Length];
            PixelOperations<Rgb24>.Instance.FromVector4WithoutCompanding(this.configuration, vectors, output, PixelVectorRepresentation.UnassociatedNormalized);
        }

        stream.Write(colorTableSpan);
    }

    /// <summary>
    /// Writes the image pixel data to the stream.
    /// </summary>
    /// <param name="indices">The <see cref="Buffer2DRegion{Byte}"/> containing indexed pixels.</param>
    /// <param name="stream">The stream to write to.</param>
    /// <param name="paletteLength">The length of the frame color palette.</param>
    /// <param name="transparencyIndex">The index of the color used to represent transparency.</param>
    private void WriteImageData(Buffer2D<byte> indices, Stream stream, int paletteLength, int transparencyIndex)
    {
        // Pad the bit depth when required for encoding the image data.
        // This is a common trick which allows to use out of range indexes for transparency and avoid allocating a larger color palette
        // as decoders skip indexes that are out of range.
        int padding = transparencyIndex >= paletteLength
            ? 1
            : 0;

        using LzwEncoder encoder = new(this.memoryAllocator, ColorNumerics.GetBitsNeededForColorDepth(paletteLength + padding));
        encoder.Encode(indices, stream);
    }
}
