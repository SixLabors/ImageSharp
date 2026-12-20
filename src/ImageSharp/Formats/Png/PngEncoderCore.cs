// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.

using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.IO.Hashing;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Common.Helpers;
using SixLabors.ImageSharp.Compression.Zlib;
using SixLabors.ImageSharp.Formats.Png.Chunks;
using SixLabors.ImageSharp.Formats.Png.Filters;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.Metadata.Profiles.Iptc;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing.Processors.Quantization;

namespace SixLabors.ImageSharp.Formats.Png;

/// <summary>
/// Performs the png encoding operation.
/// </summary>
internal sealed class PngEncoderCore : IDisposable
{
    /// <summary>
    /// The maximum block size, defaults at 64k for uncompressed blocks.
    /// </summary>
    private const int MaxBlockSize = 65535;

    /// <summary>
    /// Used the manage memory allocations.
    /// </summary>
    private readonly MemoryAllocator memoryAllocator;

    /// <summary>
    /// The configuration instance for the encoding operation.
    /// </summary>
    private readonly Configuration configuration;

    /// <summary>
    /// Reusable buffer for writing chunk data.
    /// </summary>
    private InlineArray26<byte> chunkDataBuffer; // mutable struct, don't make readonly

    /// <summary>
    /// The encoder with options
    /// </summary>
    private readonly PngEncoder encoder;

    /// <summary>
    /// The gamma value
    /// </summary>
    private float? gamma;

    /// <summary>
    /// The color type.
    /// </summary>
    private PngColorType colorType;

    /// <summary>
    /// The number of bits per sample or per palette index (not per pixel).
    /// </summary>
    private byte bitDepth;

    /// <summary>
    /// The filter method used to prefilter the encoded pixels before compression.
    /// </summary>
    private PngFilterMethod filterMethod;

    /// <summary>
    /// Gets the interlace mode.
    /// </summary>
    private PngInterlaceMode interlaceMode;

    /// <summary>
    /// The chunk filter method. This allows to filter ancillary chunks.
    /// </summary>
    private PngChunkFilter chunkFilter;

    /// <summary>
    /// A value indicating whether to use 16 bit encoding for supported color types.
    /// </summary>
    private bool use16Bit;

    /// <summary>
    /// The number of bytes per pixel.
    /// </summary>
    private int bytesPerPixel;

    /// <summary>
    /// The image width.
    /// </summary>
    private int width;

    /// <summary>
    /// The image height.
    /// </summary>
    private int height;

    /// <summary>
    /// The raw data of previous scanline.
    /// </summary>
    private IMemoryOwner<byte> previousScanline = null!;

    /// <summary>
    /// The raw data of current scanline.
    /// </summary>
    private IMemoryOwner<byte> currentScanline = null!;

    /// <summary>
    /// The color profile name.
    /// </summary>
    private const string ColorProfileName = "ICC Profile";

    /// <summary>
    /// The encoder quantizer, if present.
    /// </summary>
    private IQuantizer? quantizer;

    /// <summary>
    /// The default background color of the canvas when animating.
    /// This color may be used to fill the unused space on the canvas around the frames,
    /// as well as the transparent pixels of the first frame.
    /// The background color is also used when a frame disposal mode is <see cref="FrameDisposalMode.RestoreToBackground"/>.
    /// </summary>
    private Color? backgroundColor;

    /// <summary>
    /// The number of times any animation is repeated.
    /// </summary>
    private readonly ushort? repeatCount;

    /// <summary>
    /// Whether the root frame is shown as part of the animated sequence.
    /// </summary>
    private readonly bool? animateRootFrame;

    /// <summary>
    /// A reusable Crc32 hashing instance.
    /// </summary>
    private readonly Crc32 crc32 = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="PngEncoderCore" /> class.
    /// </summary>
    /// <param name="configuration">The configuration.</param>
    /// <param name="encoder">The encoder with options.</param>
    public PngEncoderCore(Configuration configuration, PngEncoder encoder)
    {
        // The encoder works with stored colors. Keep the caller's settings and skip the processing transfer curve.
        this.configuration = configuration;
        this.memoryAllocator = configuration.MemoryAllocator;
        this.encoder = encoder;
        this.quantizer = encoder.Quantizer;
        this.repeatCount = encoder.RepeatCount;
        this.animateRootFrame = encoder.AnimateRootFrame;
    }

    /// <summary>
    /// Encodes the image to the specified stream from the <see cref="Image{TPixel}"/>.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The <see cref="ImageFrame{TPixel}"/> to encode from.</param>
    /// <param name="stream">The <see cref="Stream"/> to encode the image data to.</param>
    /// <param name="cancellationToken">The token to request cancellation.</param>
    public void Encode<TPixel>(Image<TPixel> image, Stream stream, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Guard.NotNull(image, nameof(image));
        Guard.NotNull(stream, nameof(stream));

        IccProfile? profile = IccProfile.SelectValidProfile(image.Frames.RootFrame.Metadata.IccProfile, image.Metadata.IccProfile);
        this.Encode(image, profile, stream, cancellationToken);
    }

    /// <summary>
    /// Encodes an image with an ICC profile that the caller has already validated.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The image to encode.</param>
    /// <param name="sourceIccProfile">The validated ICC profile, or null.</param>
    /// <param name="stream">The destination stream.</param>
    /// <param name="cancellationToken">The token to request cancellation.</param>
    public void Encode<TPixel>(Image<TPixel> image, IccProfile? sourceIccProfile, Stream stream, CancellationToken cancellationToken)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        this.width = image.Width;
        this.height = image.Height;

        ImageMetadata metadata = image.Metadata;
        PngMetadata pngMetadata = metadata.ClonePngMetadata();

        // Use one resolved value for the animation count, cover image and first frame's IDAT/fdAT layout.
        bool animateRootFrame = this.animateRootFrame ?? pngMetadata.AnimateRootFrame;
        this.SanitizeAndSetEncoderOptions<TPixel>(this.encoder, pngMetadata, out this.use16Bit, out this.bytesPerPixel);

        // The encoder holds a scanline and its filter type byte in one buffer, so their length must fit in an int. PngHeader.Validate
        // applies the same limit to the decoder. An Adam7 pass is not wider than the image, so this check bounds each pass too.
        long scanlineLength = PngHeader.CalculateScanlineLength(this.width, this.bitDepth, this.bytesPerPixel);
        if (scanlineLength >= int.MaxValue)
        {
            InvalidMemoryOperationException.ThrowAllocationOverLimitException((ulong)scanlineLength + 1, int.MaxValue);
        }

        // PNG emits one profile for the whole image, including every APNG frame. Frame metadata takes precedence for container resources.
        IccProfile? outputIccProfile = IccProfile.GetCompatibleProfileForEncoding(
            sourceIccProfile, pngMetadata.GetPixelTypeInfo().ColorType, this.memoryAllocator, out ColorProfileConverter? colorProfileConverter);

        stream.Write(PngConstants.HeaderBytes);

        ImageFrame<TPixel>? clonedFrame = null;
        ImageFrame<TPixel> currentFrame = image.Frames.RootFrame;
        IndexedImageFrame<TPixel>? quantized = null;
        PaletteQuantizer<TPixel>? paletteQuantizer = null;
        Buffer2DRegion<TPixel> currentFrameRegion = currentFrame.PixelBuffer.GetRegion();

        try
        {
            int currentFrameIndex = 0;

            bool clearTransparency = EncodingUtilities.ShouldReplaceTransparentPixels<TPixel>(this.encoder.TransparentColorMode);

            // The transparent color of the metadata replaces each transparent pixel. PNG Third Edition section 11.3.1.1 gives gray
            // and RGB samples no alpha, and only a sample equal to the tRNS color decodes as transparent.
            Color replacement = pngMetadata.TransparentColor ?? Color.Transparent;

            // No need to clone when quantizing. The quantizer will do it for us.
            // TODO: We should really try to avoid the clone entirely.
            if (clearTransparency && this.colorType is not PngColorType.Palette)
            {
                currentFrame = clonedFrame = currentFrame.Clone();
                currentFrameRegion = currentFrame.PixelBuffer.GetRegion();
                EncodingUtilities.ReplaceTransparentPixels(this.configuration, in currentFrameRegion, replacement);
            }

            // Do not move this. We require an accurate bit depth for the header chunk.
            quantized = this.CreateQuantizedImageAndUpdateBitDepth(
                pngMetadata,
                image,
                currentFrame,
                currentFrame.Bounds,
                null);

            this.WriteHeaderChunk(stream);

            // cICP has higher precedence than iCCP, and source gamma/cICP cannot describe the fallback samples after an
            // incompatible ICC profile is omitted. Retain the ordinary color-tag path only when there was no valid source ICC.
            if (sourceIccProfile is null)
            {
                this.WriteGammaChunk(stream);
                this.WriteCicpChunk(stream, metadata);
            }

            this.WriteColorProfileChunk(stream, outputIccProfile);
            this.WritePaletteChunk(stream, quantized, colorProfileConverter);
            this.WriteTransparencyChunk(stream, pngMetadata);
            this.WritePhysicalChunk(stream, metadata);
            this.WriteExifChunk(stream, metadata);
            this.WriteXmpChunk(stream, metadata);
            this.WriteIptcChunk(stream, metadata);
            this.WriteTextChunks(stream, pngMetadata);

            if (image.Frames.Count > 1)
            {
                this.WriteAnimationControlChunk(
                    stream,
                    (uint)(image.Frames.Count - (animateRootFrame ? 0 : 1)),
                    this.repeatCount ?? pngMetadata.RepeatCount);
            }

            // A separate cover image uses IDAT without frame control. The animated sequence then begins with frame one.
            if (!animateRootFrame || image.Frames.Count == 1)
            {
                cancellationToken.ThrowIfCancellationRequested();
                FrameControl frameControl = new((uint)this.width, (uint)this.height);
                this.WriteDataChunks(in frameControl, in currentFrameRegion, quantized, stream, false, colorProfileConverter);
                currentFrameIndex++;
            }

            if (image.Frames.Count > 1)
            {
                // Write the first animated frame.
                currentFrame = image.Frames[currentFrameIndex];
                currentFrameRegion = currentFrame.PixelBuffer.GetRegion();

                // Capture the global palette for reuse on subsequent frames.
                ReadOnlyMemory<TPixel> previousPalette = quantized?.Palette.ToArray();

                if (!previousPalette.IsEmpty)
                {
                    // Use the previously derived global palette and a shared quantizer to
                    // quantize the subsequent frames. This allows us to cache the color matching resolution.
                    PaletteQuantizer<TPixel> framePaletteQuantizer = paletteQuantizer ?? new PaletteQuantizer<TPixel>(
                        currentFrame.Configuration,
                        this.quantizer!.Options,
                        previousPalette);

                    paletteQuantizer = framePaletteQuantizer;
                    if (!animateRootFrame && quantized is not null)
                    {
                        // The cover image and first animated frame share PLTE, but each needs its own palette indices.
                        // The quantizer owns the copied palette, so disposing the cover's indices does not invalidate it.
                        quantized.Dispose();
                        quantized = framePaletteQuantizer.QuantizeFrame(currentFrame, currentFrame.Bounds);
                    }
                }

                PngFrameMetadata frameMetadata = currentFrame.Metadata.GetPngMetadata();
                FrameControl frameControl = this.WriteFrameControlChunk(stream, frameMetadata, currentFrame.Bounds, 0);
                uint sequenceNumber = 1;
                if (animateRootFrame)
                {
                    this.WriteDataChunks(in frameControl, in currentFrameRegion, quantized, stream, false, colorProfileConverter);
                }
                else
                {
                    sequenceNumber += this.WriteDataChunks(in frameControl, in currentFrameRegion, quantized, stream, true, colorProfileConverter);
                }

                currentFrameIndex++;

                // Each later frame is compared with the frame that the decoder builds it on. The disposal mode of each frame selects that
                // frame. The first animated frame can differ from the separate cover image.
                ImageFrame<TPixel>? referenceFrame = AnimationUtilities.SelectReferenceFrame(frameMetadata.DisposalMode, currentFrame, null);

                // This frame is reused to store de-duplicated pixel buffers.
                using ImageFrame<TPixel> encodingFrame = new(image.Configuration, currentFrame.Size);

                for (; currentFrameIndex < image.Frames.Count; currentFrameIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    currentFrame = image.Frames[currentFrameIndex];
                    currentFrameRegion = currentFrame.PixelBuffer.GetRegion();

                    ImageFrame<TPixel>? nextFrame = currentFrameIndex < image.Frames.Count - 1 ? image.Frames[currentFrameIndex + 1] : null;

                    frameMetadata = currentFrame.Metadata.GetPngMetadata();

                    // PNG Third Edition section 11.3.6.2 starts and clears the output buffer with fully transparent black, so the
                    // canvas is transparent.
                    AnimationBlendMode blendMode = frameMetadata.BlendMode == FrameBlendMode.Over
                        ? AnimationBlendMode.Over
                        : AnimationBlendMode.Source;

                    (_, Rectangle bounds) =
                        AnimationUtilities.DeDuplicatePixels(
                            this.configuration,
                            referenceFrame,
                            currentFrame,
                            nextFrame,
                            encodingFrame,
                            Color.Transparent,
                            replacement,
                            blendMode);

                    // PNG Third Edition section 11.3.6.2 clears only the area of a RestoreToBackground frame to transparent black. The
                    // next frame uses a transparent canvas as its reference, so this frame must cover the full image.
                    if (frameMetadata.DisposalMode == FrameDisposalMode.RestoreToBackground)
                    {
                        bounds = currentFrame.Bounds;
                    }

                    if (clearTransparency && this.colorType is not PngColorType.Palette)
                    {
                        EncodingUtilities.ReplaceTransparentPixels(this.configuration, encodingFrame.PixelBuffer, replacement);
                    }

                    // Each frame control sequence number must be incremented by the number of frame data chunks that follow.
                    frameControl = this.WriteFrameControlChunk(stream, frameMetadata, bounds, sequenceNumber);

                    // Dispose of previous quantized frame and reassign.
                    quantized?.Dispose();

                    quantized = this.CreateQuantizedFrame(
                        this.encoder,
                        this.colorType,
                        this.bitDepth,
                        pngMetadata,
                        image,
                        encodingFrame,
                        bounds,
                        paletteQuantizer,
                        default);

                    Buffer2DRegion<TPixel> encodingFrameRegion = encodingFrame.PixelBuffer.GetRegion(bounds);
                    sequenceNumber += this.WriteDataChunks(in frameControl, in encodingFrameRegion, quantized, stream, true, colorProfileConverter) + 1;

                    referenceFrame = AnimationUtilities.SelectReferenceFrame(frameMetadata.DisposalMode, currentFrame, referenceFrame);
                }
            }

            this.WriteEndChunk(stream);

            stream.Flush();
        }
        finally
        {
            // Dispose of allocations from final frame.
            clonedFrame?.Dispose();
            quantized?.Dispose();
            paletteQuantizer?.Dispose();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        this.previousScanline?.Dispose();
        this.currentScanline?.Dispose();
    }

    /// <summary>
    /// Creates the quantized image and calculates and sets the bit depth.
    /// </summary>
    /// <typeparam name="TPixel">The type of the pixel.</typeparam>
    /// <param name="metadata">The image metadata.</param>
    /// <param name="image">The image.</param>
    /// <param name="frame">The current image frame.</param>
    /// <param name="bounds">The area of interest within the frame.</param>
    /// <param name="paletteQuantizer">The quantizer containing any previously derived palette.</param>
    /// <returns>The quantized image.</returns>
    private IndexedImageFrame<TPixel>? CreateQuantizedImageAndUpdateBitDepth<TPixel>(
        PngMetadata metadata,
        Image<TPixel> image,
        ImageFrame<TPixel> frame,
        Rectangle bounds,
        PaletteQuantizer<TPixel>? paletteQuantizer)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        PngFrameMetadata frameMetadata = frame.Metadata.GetPngMetadata();
        Color background = frameMetadata.DisposalMode == FrameDisposalMode.RestoreToBackground
            ? this.backgroundColor ?? Color.Transparent
            : Color.Transparent;

        IndexedImageFrame<TPixel>? quantized = this.CreateQuantizedFrame(
            this.encoder,
            this.colorType,
            this.bitDepth,
            metadata,
            image,
            frame,
            bounds,
            paletteQuantizer,
            background);

        this.bitDepth = CalculateBitDepth(this.colorType, this.bitDepth, quantized);
        return quantized;
    }

    /// <summary>Collects a row of grayscale pixels.</summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="rowSpan">The image row span.</param>
    private void CollectGrayscaleBytes<TPixel>(ReadOnlySpan<TPixel> rowSpan)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Span<byte> rawScanlineSpan = this.currentScanline.GetSpan();

        if (this.colorType == PngColorType.Grayscale)
        {
            if (this.use16Bit)
            {
                // 16 bit grayscale
                Span<L16> luminanceSpan = MemoryMarshal.Cast<byte, L16>(rawScanlineSpan)[..rowSpan.Length];
                PixelOperations<TPixel>.Instance.To(this.configuration, rowSpan, luminanceSpan);
                ToBigEndian(MemoryMarshal.Cast<L16, ushort>(luminanceSpan));
            }
            else if (this.bitDepth == 8)
            {
                // 8 bit grayscale
                PixelOperations<TPixel>.Instance.To(
                    this.configuration,
                    rowSpan,
                    MemoryMarshal.Cast<byte, L8>(rawScanlineSpan));
            }
            else
            {
                // 1, 2, and 4 bit grayscale
                using IMemoryOwner<byte> temp = this.memoryAllocator.Allocate<byte>(rowSpan.Length, AllocationOptions.Clean);
                int scaleFactor = 255 / (ColorNumerics.GetColorCountForBitDepth(this.bitDepth) - 1);
                Span<byte> tempSpan = temp.GetSpan();

                // We need to first create an array of luminance bytes then scale them down to the correct bit depth.
                PixelOperations<TPixel>.Instance.To(
                    this.configuration,
                    rowSpan,
                    MemoryMarshal.Cast<byte, L8>(tempSpan));

                PngEncoderHelpers.ScaleDownFrom8BitArray(tempSpan, rawScanlineSpan, this.bitDepth, scaleFactor);
            }
        }
        else if (this.use16Bit)
        {
            // 16 bit grayscale + alpha
            Span<La32> laSpan = MemoryMarshal.Cast<byte, La32>(rawScanlineSpan)[..rowSpan.Length];
            PixelOperations<TPixel>.Instance.To(this.configuration, rowSpan, laSpan);
            ToBigEndian(MemoryMarshal.Cast<La32, ushort>(laSpan));
        }
        else
        {
            // 8 bit grayscale + alpha
            PixelOperations<TPixel>.Instance.To(
                this.configuration,
                rowSpan,
                MemoryMarshal.Cast<byte, La16>(rawScanlineSpan));
        }
    }

    /// <summary>
    /// Collects a row of true color pixel data.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="rowSpan">The row span.</param>
    private void CollectTPixelBytes<TPixel>(ReadOnlySpan<TPixel> rowSpan)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        Span<byte> rawScanlineSpan = this.currentScanline.GetSpan();

        switch (this.bytesPerPixel)
        {
            case 4:

                // 8 bit Rgba
                PixelOperations<TPixel>.Instance.To(
                    this.configuration,
                    rowSpan,
                    MemoryMarshal.Cast<byte, Rgba32>(rawScanlineSpan));
                break;

            case 3:

                // 8 bit Rgb
                PixelOperations<TPixel>.Instance.To(
                    this.configuration,
                    rowSpan,
                    MemoryMarshal.Cast<byte, Rgb24>(rawScanlineSpan));
                break;

            case 8:

                // 16 bit Rgba
                Span<Rgba64> rgbaSpan = MemoryMarshal.Cast<byte, Rgba64>(rawScanlineSpan)[..rowSpan.Length];
                PixelOperations<TPixel>.Instance.To(this.configuration, rowSpan, rgbaSpan);
                ToBigEndian(MemoryMarshal.Cast<Rgba64, ushort>(rgbaSpan));
                break;

            default:

                // 16 bit Rgb
                Span<Rgb48> rgbSpan = MemoryMarshal.Cast<byte, Rgb48>(rawScanlineSpan)[..rowSpan.Length];
                PixelOperations<TPixel>.Instance.To(this.configuration, rowSpan, rgbSpan);
                ToBigEndian(MemoryMarshal.Cast<Rgb48, ushort>(rgbSpan));
                break;
        }
    }

    /// <summary>
    /// Changes native-order 16-bit samples in place to the big-endian order of PNG.
    /// </summary>
    /// <remarks>
    /// See PNG Third Edition, section 7.1 "Integers and byte order": https://www.w3.org/TR/png-3/#7Integers-and-byte-order.
    /// The pixel conversion writes the samples straight to the scanline buffer, so the row needs no other buffer.
    /// </remarks>
    /// <param name="samples">The samples.</param>
    private static void ToBigEndian(Span<ushort> samples)
    {
        // The byte order of the file is always big-endian. The check is for the byte order of the CPU, which the
        // ushort view of the bytes uses. A little-endian CPU must swap the two bytes of each sample. A big-endian
        // CPU writes the file order as its native order. The JIT treats the check as a constant.
        if (BitConverter.IsLittleEndian)
        {
            BinaryPrimitives.ReverseEndianness(samples, samples);
        }
    }

    /// <summary>
    /// Encodes the pixel data line by line.
    /// Each scanline is encoded in the most optimal manner to improve compression.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="rowSpan">The row span.</param>
    /// <param name="quantized">The quantized pixels. Can be null.</param>
    /// <param name="row">The row.</param>
    private void CollectPixelBytes<TPixel>(ReadOnlySpan<TPixel> rowSpan, IndexedImageFrame<TPixel>? quantized, int row)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        switch (this.colorType)
        {
            case PngColorType.Palette:
                // The palette has at most 2^bitDepth entries, so each index fits in bitDepth bits.
                EncodingUtilities.PackIndices(quantized!.DangerousGetRowSpan(row), this.currentScanline.GetSpan(), this.bitDepth);
                break;
            case PngColorType.Grayscale:
            case PngColorType.GrayscaleWithAlpha:
                this.CollectGrayscaleBytes(rowSpan);
                break;
            default:
                this.CollectTPixelBytes(rowSpan);
                break;
        }
    }

    /// <summary>
    /// Apply the line filter for the raw scanline to enable better compression.
    /// </summary>
    /// <param name="filter">The filtered buffer.</param>
    private void FilterPixelBytes(Span<byte> filter)
    {
        Span<byte> current = this.currentScanline.GetSpan();
        Span<byte> previous = this.previousScanline.GetSpan();

        switch (this.filterMethod)
        {
            case PngFilterMethod.None:
                PngFilterEncoder.EncodeNone(current, filter);
                break;
            case PngFilterMethod.Sub:
                PngFilterEncoder.Encode<SubFilterOperator>(current, previous, filter, this.bytesPerPixel, out _);
                break;

            case PngFilterMethod.Up:
                PngFilterEncoder.Encode<UpFilterOperator>(current, previous, filter, this.bytesPerPixel, out _);
                break;

            case PngFilterMethod.Average:
                PngFilterEncoder.Encode<AverageFilterOperator>(current, previous, filter, this.bytesPerPixel, out _);
                break;

            case PngFilterMethod.Paeth:
                PngFilterEncoder.Encode<PaethFilterOperator>(current, previous, filter, this.bytesPerPixel, out _);
                break;
            default:
                this.ApplyOptimalFilteredScanline(filter);
                break;
        }
    }

    /// <summary>
    /// Collects the pixel data line by line for compressing.
    /// Each scanline is filtered in the most optimal manner to improve compression.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="rowSpan">The row span.</param>
    /// <param name="filter">The filtered buffer.</param>
    /// <param name="quantized">The quantized pixels. Can be <see langword="null"/>.</param>
    /// <param name="row">The row number.</param>
    private void CollectAndFilterPixelRow<TPixel>(
        ReadOnlySpan<TPixel> rowSpan,
        Span<byte> filter,
        IndexedImageFrame<TPixel>? quantized,
        int row)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        this.CollectPixelBytes(rowSpan, quantized, row);
        this.FilterPixelBytes(filter);
    }

    /// <summary>
    /// Encodes the indexed pixel data (with palette) for Adam7 interlaced mode.
    /// </summary>
    /// <param name="row">The row span.</param>
    /// <param name="filter">The filtered buffer.</param>
    private void EncodeAdam7IndexedPixelRow(
        ReadOnlySpan<byte> row,
        Span<byte> filter)
    {
        // CollectPixelBytes
        EncodingUtilities.PackIndices(row, this.currentScanline.GetSpan(), this.bitDepth);
        this.FilterPixelBytes(filter);
    }

    /// <summary>
    /// Writes the scanline with the PNG filter whose residuals are deemed the most compressible. The lowest sum of
    /// absolute signed residuals is the estimate of compressibility.
    /// </summary>
    /// <param name="filter">The filtered buffer.</param>
    private void ApplyOptimalFilteredScanline(Span<byte> filter)
    {
        // Palette images don't compress well with adaptive filtering.
        // Nor do images comprising a single row.
        if (this.colorType == PngColorType.Palette || this.height == 1 || this.bitDepth < 8)
        {
            PngFilterEncoder.EncodeNone(this.currentScanline.GetSpan(), filter);
            return;
        }

        Span<byte> current = this.currentScanline.GetSpan();
        Span<byte> previous = this.previousScanline.GetSpan();

        // One pass computes the sums of all four filters. Only the chosen filter then writes its residuals.
        switch (PngFilterEncoder.SelectFilter(current, previous, this.bytesPerPixel))
        {
            case FilterType.Sub:
                PngFilterEncoder.Encode<SubFilterOperator>(current, previous, filter, this.bytesPerPixel, out _);
                break;
            case FilterType.Up:
                PngFilterEncoder.Encode<UpFilterOperator>(current, previous, filter, this.bytesPerPixel, out _);
                break;
            case FilterType.Average:
                PngFilterEncoder.Encode<AverageFilterOperator>(current, previous, filter, this.bytesPerPixel, out _);
                break;
            default:
                PngFilterEncoder.Encode<PaethFilterOperator>(current, previous, filter, this.bytesPerPixel, out _);
                break;
        }
    }

    /// <summary>
    /// Writes the header chunk to the stream.
    /// </summary>
    /// <param name="stream">The <see cref="Stream"/> containing image data.</param>
    private void WriteHeaderChunk(Stream stream)
    {
        PngHeader header = new(
            width: this.width,
            height: this.height,
            bitDepth: this.bitDepth,
            colorType: this.colorType,
            compressionMethod: 0, // None
            filterMethod: 0,
            interlaceMethod: this.interlaceMode);

        header.WriteTo(this.chunkDataBuffer);

        this.WriteChunk(stream, PngChunkType.Header, this.chunkDataBuffer, 0, PngHeader.Size);
    }

    /// <summary>
    /// Writes the animation control chunk to the stream.
    /// </summary>
    /// <param name="stream">The <see cref="Stream"/> containing image data.</param>
    /// <param name="framesCount">The number of frames.</param>
    /// <param name="playsCount">The number of times to loop this APNG.</param>
    private void WriteAnimationControlChunk(Stream stream, uint framesCount, uint playsCount)
    {
        AnimationControl acTL = new(framesCount, playsCount);

        acTL.WriteTo(this.chunkDataBuffer);

        this.WriteChunk(stream, PngChunkType.AnimationControl, this.chunkDataBuffer, 0, AnimationControl.Size);
    }

    /// <summary>
    /// Writes the palette chunk to the stream.
    /// Should be written before the first IDAT chunk.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="stream">The <see cref="Stream"/> containing image data.</param>
    /// <param name="quantized">The quantized frame.</param>
    /// <param name="colorProfileConverter">The converter from sRGB to the output profile, when required.</param>
    private void WritePaletteChunk<TPixel>(Stream stream, IndexedImageFrame<TPixel>? quantized, ColorProfileConverter? colorProfileConverter)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (quantized is null)
        {
            return;
        }

        // Grab the palette and write it to the stream.
        ReadOnlySpan<TPixel> palette = quantized.Palette.Span;
        int paletteLength = palette.Length;
        int colorTableLength = paletteLength * Unsafe.SizeOf<Rgb24>();
        bool hasAlpha = false;

        using IMemoryOwner<byte> colorTable = this.memoryAllocator.Allocate<byte>(colorTableLength);
        using IMemoryOwner<byte> alphaTable = this.memoryAllocator.Allocate<byte>(paletteLength);

        ref Rgb24 colorTableRef = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<byte, Rgb24>(colorTable.GetSpan()));
        ref byte alphaTableRef = ref MemoryMarshal.GetReference(alphaTable.GetSpan());

        // Bulk convert our palette to RGBA to allow assignment to tables.
        using IMemoryOwner<Rgba32> rgbaOwner = quantized.Configuration.MemoryAllocator.Allocate<Rgba32>(paletteLength);
        Span<Rgba32> rgbaPaletteSpan = rgbaOwner.GetSpan();
        if (colorProfileConverter is null)
        {
            PixelOperations<TPixel>.Instance.To(this.configuration, palette, rgbaPaletteSpan);
        }
        else
        {
            // Later frames use this sRGB palette to select their indices. Leave it unchanged.
            // Convert its RGB colors from sRGB to the embedded profile's color space in separate storage.
            using IMemoryOwner<Vector4> vectors = this.memoryAllocator.Allocate<Vector4>(paletteLength);

            // The converter removes premultiplication when required by TPixel and leaves alpha unchanged.
            colorProfileConverter.Convert(this.configuration, palette, vectors.GetSpan());

            // Pack the converted colors as straight RGBA bytes. Below, RGB goes into PLTE and alpha goes into tRNS.
            PixelOperations<Rgba32>.Instance.FromVector4WithoutCompanding(
                this.configuration,
                vectors.GetSpan(),
                rgbaPaletteSpan,
                PixelVectorRepresentation.UnassociatedNormalized);
        }

        ref Rgba32 rgbaPaletteRef = ref MemoryMarshal.GetReference(rgbaPaletteSpan);

        // Loop, assign, and extract alpha values from the palette.
        for (int i = 0; i < paletteLength; i++)
        {
            Rgba32 rgba = Unsafe.Add(ref rgbaPaletteRef, (uint)i);
            byte alpha = rgba.A;

            Unsafe.Add(ref colorTableRef, (uint)i) = new Rgb24(rgba.R, rgba.G, rgba.B);
            hasAlpha = hasAlpha || alpha < byte.MaxValue;
            Unsafe.Add(ref alphaTableRef, (uint)i) = alpha;
        }

        this.WriteChunk(stream, PngChunkType.Palette, colorTable.GetSpan(), 0, colorTableLength);

        // Write the transparency data
        if (hasAlpha)
        {
            this.WriteChunk(stream, PngChunkType.Transparency, alphaTable.GetSpan(), 0, paletteLength);
        }
    }

    /// <summary>
    /// Writes the physical dimension information to the stream.
    /// Should be written before IDAT chunk.
    /// </summary>
    /// <param name="stream">The <see cref="Stream"/> containing image data.</param>
    /// <param name="meta">The image metadata.</param>
    private void WritePhysicalChunk(Stream stream, ImageMetadata meta)
    {
        if (this.chunkFilter.HasFlag(PngChunkFilter.ExcludePhysicalChunk))
        {
            return;
        }

        PngPhysical.FromMetadata(meta).WriteTo(this.chunkDataBuffer);

        this.WriteChunk(stream, PngChunkType.Physical, this.chunkDataBuffer, 0, PngPhysical.Size);
    }

    /// <summary>
    /// Writes the eXIf chunk to the stream, if any EXIF Profile values are present in the metadata.
    /// </summary>
    /// <param name="stream">The <see cref="Stream"/> containing image data.</param>
    /// <param name="meta">The image metadata.</param>
    private void WriteExifChunk(Stream stream, ImageMetadata meta)
    {
        if ((this.chunkFilter & PngChunkFilter.ExcludeExifChunk) == PngChunkFilter.ExcludeExifChunk)
        {
            return;
        }

        if (meta.ExifProfile is null || meta.ExifProfile.Values.Count == 0)
        {
            return;
        }

        byte[]? exifData = meta.ExifProfile.GetDataForEncoding();
        if (exifData != null)
        {
            this.WriteChunk(stream, PngChunkType.Exif, exifData);
        }
    }

    /// <summary>
    /// Writes an iTXT chunk, containing the XMP metadata to the stream, if such profile is present in the metadata.
    /// </summary>
    /// <param name="stream">The <see cref="Stream"/> containing image data.</param>
    /// <param name="meta">The image metadata.</param>
    private void WriteXmpChunk(Stream stream, ImageMetadata meta)
    {
        const int iTxtHeaderSize = 5;
        if ((this.chunkFilter & PngChunkFilter.ExcludeTextChunks) == PngChunkFilter.ExcludeTextChunks)
        {
            return;
        }

        byte[]? xmpData = meta.XmpProfile?.GetDataForEncoding();
        if (xmpData is null)
        {
            return;
        }

        int payloadLength = xmpData.Length + PngConstants.XmpKeyword.Length + iTxtHeaderSize;

        using IMemoryOwner<byte> owner = this.memoryAllocator.Allocate<byte>(payloadLength);
        Span<byte> payload = owner.GetSpan();
        PngConstants.XmpKeyword.CopyTo(payload);
        int bytesWritten = PngConstants.XmpKeyword.Length;

        // Write the iTxt header (all zeros in this case).
        Span<byte> iTxtHeader = payload[bytesWritten..];
        iTxtHeader[4] = 0;
        iTxtHeader[3] = 0;
        iTxtHeader[2] = 0;
        iTxtHeader[1] = 0;
        iTxtHeader[0] = 0;
        bytesWritten += 5;

        // And the XMP data itself.
        xmpData.CopyTo(payload[bytesWritten..]);
        this.WriteChunk(stream, PngChunkType.InternationalText, payload);
    }

    /// <summary>
    /// Writes the IPTC metadata from the specified image metadata to the provided stream as a compressed zTXt chunk in
    /// PNG format, if IPTC data is present.
    /// </summary>
    /// <param name="stream">The <see cref="Stream"/> containing image data.</param>
    /// <param name="meta">The image metadata.</param>
    private void WriteIptcChunk(Stream stream, ImageMetadata meta)
    {
        if ((this.chunkFilter & PngChunkFilter.ExcludeTextChunks) == PngChunkFilter.ExcludeTextChunks)
        {
            return;
        }

        if (meta.IptcProfile is null || !meta.IptcProfile.Values.Any())
        {
            return;
        }

        meta.IptcProfile.UpdateData();

        byte[]? iptcData = meta.IptcProfile.Data;
        if (iptcData?.Length is 0 or null)
        {
            return;
        }

        // For interoperability, wrap raw IPTC (IIM) in a Photoshop IRB (8BIM, resource 0x0404),
        // since "Raw profile type iptc" commonly stores IRB payloads.

        // The complete resource must fit in one buffer, including its header and padding. The array length is at most Array.MaxLength,
        // so the 12-byte header and the padding byte keep the length inside int.
        int irbLength = (int)IptcWriter.GetPhotoshopResourceLength(iptcData.Length);
        using IMemoryOwner<byte> irb = this.memoryAllocator.Allocate<byte>(irbLength);
        Span<byte> irbSpan = irb.GetSpan()[..irbLength];
        IptcWriter.WritePhotoshopResource(irbSpan, iptcData);

        // Build "raw profile" textual wrapper:
        // "IPTC profile\n<decimal length>\n<hex bytes...>\n"
        string rawProfileText = BuildRawProfileText("IPTC profile", irbSpan);

        byte[] compressedData = this.GetZlibCompressedBytes(PngConstants.Encoding.GetBytes(rawProfileText));

        // zTXt layout: keyword (latin-1) + 0 + compression-method(0) + compressed-data
        const string iptcRawProfileKeyword = PngConstants.IptcRawProfileKeyword;
        int payloadLength = iptcRawProfileKeyword.Length + compressedData.Length + 2;

        using IMemoryOwner<byte> payload = this.memoryAllocator.Allocate<byte>(payloadLength);
        Span<byte> outputBytes = payload.GetSpan();

        PngConstants.Encoding.GetBytes(iptcRawProfileKeyword).CopyTo(outputBytes);
        int bytesWritten = iptcRawProfileKeyword.Length;
        outputBytes[bytesWritten++] = 0; // Null separator
        outputBytes[bytesWritten++] = 0; // Compression method: deflate
        compressedData.CopyTo(outputBytes[bytesWritten..]);

        this.WriteChunk(stream, PngChunkType.CompressedText, outputBytes);
    }

    /// <summary>
    /// Builds a formatted text representation of a binary profile, including a header, the payload length, and the
    /// payload as hexadecimal text.
    /// </summary>
    /// <remarks>
    /// The hexadecimal payload is formatted with 64 bytes per line to improve readability. The
    /// output consists of the header line, a line with the payload length, and one or more lines of hexadecimal
    /// text.
    /// </remarks>
    /// <param name="header">The header text to include at the beginning of the profile. This is written as the first line of the output.</param>
    /// <param name="payload">The binary payload to encode as hexadecimal text. The payload is split into lines of 64 bytes each.</param>
    /// <returns>
    /// A string containing the header, the payload length, and the hexadecimal representation of the payload, each on
    /// separate lines.
    /// </returns>
    private static string BuildRawProfileText(string header, ReadOnlySpan<byte> payload)
    {
        // Hex text can be multi-line
        // Use 64 bytes per line (128 hex chars) to keep the chunk readable.
        const int bytesPerLine = 64;

        // The text has 2 hex characters for each byte and one line break for each line. .NET limits a string to 0x3FFFFFDF
        // characters, so a large payload is rejected before the text is built.
        const int maxStringLength = 0x3FFFFFDF;
        long hexChars = (long)payload.Length * 2;
        long lineCount = (payload.Length + (bytesPerLine - 1L)) / bytesPerLine;
        long newlineCount = 2 + lineCount; // header line + length line + hex lines
        long capacity = header.Length + 32 + hexChars + newlineCount;
        if (capacity > maxStringLength)
        {
            InvalidMemoryOperationException.ThrowAllocationOverLimitException((ulong)capacity, maxStringLength);
        }

        StringBuilder sb = new((int)capacity);
        sb.Append(header).Append('\n');
        sb.Append(payload.Length).Append('\n');

        int i = 0;
        while (i < payload.Length)
        {
            int take = Math.Min(bytesPerLine, payload.Length - i);
            AppendHex(sb, payload.Slice(i, take));
            sb.Append('\n');
            i += take;
        }

        return sb.ToString();
    }

    /// <summary>
    /// Appends the bytes as upper-case hexadecimal digits, two for each byte.
    /// </summary>
    /// <param name="sb">The string builder.</param>
    /// <param name="data">The bytes.</param>
    private static void AppendHex(StringBuilder sb, ReadOnlySpan<byte> data)
    {
        const string hex = "0123456789ABCDEF";

        for (int i = 0; i < data.Length; i++)
        {
            byte b = data[i];
            _ = sb.Append(hex[b >> 4]);
            _ = sb.Append(hex[b & 0x0F]);
        }
    }

    /// <summary>
    /// Writes the CICP profile chunk
    /// </summary>
    /// <param name="stream">The <see cref="Stream"/> containing image data.</param>
    /// <param name="metaData">The image meta data.</param>
    /// <exception cref="NotSupportedException">CICP matrix coefficients other than Identity are not supported in PNG.</exception>
    private void WriteCicpChunk(Stream stream, ImageMetadata metaData)
    {
        if (metaData.CicpProfile?.Validate() != true)
        {
            return;
        }

        // by spec, the matrix coefficients must be set to Identity
        if (metaData.CicpProfile.MatrixCoefficients != Metadata.Profiles.Cicp.CicpMatrixCoefficients.Identity)
        {
            throw new NotSupportedException("CICP matrix coefficients other than Identity are not supported in PNG");
        }

        Span<byte> outputBytes = this.chunkDataBuffer[..4];
        outputBytes[0] = (byte)metaData.CicpProfile.ColorPrimaries;
        outputBytes[1] = (byte)metaData.CicpProfile.TransferCharacteristics;
        outputBytes[2] = (byte)metaData.CicpProfile.MatrixCoefficients;
        outputBytes[3] = (byte)(metaData.CicpProfile.FullRange ? 1 : 0);
        this.WriteChunk(stream, PngChunkType.Cicp, outputBytes);
    }

    /// <summary>
    /// Writes the color profile chunk.
    /// </summary>
    /// <param name="stream">The stream to write to.</param>
    /// <param name="profile">The color profile to write.</param>
    private void WriteColorProfileChunk(Stream stream, IccProfile? profile)
    {
        if (profile is null)
        {
            return;
        }

        // Compression reads the profile without changing it, so the original encoded bytes need no staging copy.
        ReadOnlySpan<byte> iccProfileBytes = profile.GetData().Span;

        byte[] compressedData = this.GetZlibCompressedBytes(iccProfileBytes);
        int payloadLength = ColorProfileName.Length + compressedData.Length + 2;

        using IMemoryOwner<byte> owner = this.memoryAllocator.Allocate<byte>(payloadLength);
        Span<byte> outputBytes = owner.GetSpan();
        PngConstants.Encoding.GetBytes(ColorProfileName).CopyTo(outputBytes);
        int bytesWritten = ColorProfileName.Length;
        outputBytes[bytesWritten++] = 0; // Null separator.
        outputBytes[bytesWritten++] = 0; // Compression.
        compressedData.CopyTo(outputBytes[bytesWritten..]);
        this.WriteChunk(stream, PngChunkType.EmbeddedColorProfile, outputBytes);
    }

    /// <summary>
    /// Writes a text chunk to the stream. Can be either a tTXt, iTXt or zTXt chunk,
    /// depending whether the text contains any latin characters or should be compressed.
    /// </summary>
    /// <param name="stream">The <see cref="Stream"/> containing image data.</param>
    /// <param name="meta">The image metadata.</param>
    private void WriteTextChunks(Stream stream, PngMetadata meta)
    {
        if ((this.chunkFilter & PngChunkFilter.ExcludeTextChunks) == PngChunkFilter.ExcludeTextChunks)
        {
            return;
        }

        const int maxLatinCode = 255;
        foreach (PngTextData textData in meta.TextData)
        {
            bool hasUnicodeCharacters = textData.Value.Any(c => c > maxLatinCode);

            if (hasUnicodeCharacters || !string.IsNullOrWhiteSpace(textData.LanguageTag) || !string.IsNullOrWhiteSpace(textData.TranslatedKeyword))
            {
                // Write iTXt chunk.
                byte[] keywordBytes = PngConstants.Encoding.GetBytes(textData.Keyword);
                byte[] textBytes = textData.Value.Length > this.encoder.TextCompressionThreshold
                    ? this.GetZlibCompressedBytes(PngConstants.TranslatedEncoding.GetBytes(textData.Value))
                    : PngConstants.TranslatedEncoding.GetBytes(textData.Value);

                byte[] translatedKeyword = PngConstants.TranslatedEncoding.GetBytes(textData.TranslatedKeyword);
                byte[] languageTag = PngConstants.LanguageEncoding.GetBytes(textData.LanguageTag);

                int payloadLength = keywordBytes.Length + textBytes.Length + translatedKeyword.Length + languageTag.Length + 5;

                using IMemoryOwner<byte> owner = this.memoryAllocator.Allocate<byte>(payloadLength);
                Span<byte> outputBytes = owner.GetSpan();
                keywordBytes.CopyTo(outputBytes);
                int bytesWritten = keywordBytes.Length;
                outputBytes[bytesWritten++] = 0;
                if (textData.Value.Length > this.encoder.TextCompressionThreshold)
                {
                    // Indicate that the text is compressed.
                    outputBytes[bytesWritten++] = 1;
                }
                else
                {
                    outputBytes[bytesWritten++] = 0;
                }

                outputBytes[bytesWritten++] = 0;
                languageTag.CopyTo(outputBytes[bytesWritten..]);
                bytesWritten += languageTag.Length;
                outputBytes[bytesWritten++] = 0;
                translatedKeyword.CopyTo(outputBytes[bytesWritten..]);
                bytesWritten += translatedKeyword.Length;
                outputBytes[bytesWritten++] = 0;
                textBytes.CopyTo(outputBytes[bytesWritten..]);
                this.WriteChunk(stream, PngChunkType.InternationalText, outputBytes);
            }
            else if (textData.Value.Length > this.encoder.TextCompressionThreshold)
            {
                // Write zTXt chunk.
                byte[] compressedData = this.GetZlibCompressedBytes(PngConstants.Encoding.GetBytes(textData.Value));
                int payloadLength = textData.Keyword.Length + compressedData.Length + 2;

                using IMemoryOwner<byte> owner = this.memoryAllocator.Allocate<byte>(payloadLength);
                Span<byte> outputBytes = owner.GetSpan();
                PngConstants.Encoding.GetBytes(textData.Keyword).CopyTo(outputBytes);
                int bytesWritten = textData.Keyword.Length;
                outputBytes[bytesWritten++] = 0; // Null separator.
                outputBytes[bytesWritten++] = 0; // Compression.
                compressedData.CopyTo(outputBytes[bytesWritten..]);
                this.WriteChunk(stream, PngChunkType.CompressedText, outputBytes);
            }
            else
            {
                // Write tEXt chunk.
                int payloadLength = textData.Keyword.Length + textData.Value.Length + 1;

                using IMemoryOwner<byte> owner = this.memoryAllocator.Allocate<byte>(payloadLength);
                Span<byte> outputBytes = owner.GetSpan();
                PngConstants.Encoding.GetBytes(textData.Keyword).CopyTo(outputBytes);
                int bytesWritten = textData.Keyword.Length;
                outputBytes[bytesWritten++] = 0;
                PngConstants.Encoding.GetBytes(textData.Value).CopyTo(outputBytes[bytesWritten..]);
                this.WriteChunk(stream, PngChunkType.Text, outputBytes);
            }
        }
    }

    /// <summary>
    /// Compresses a given text using Zlib compression.
    /// </summary>
    /// <param name="dataBytes">The bytes to compress.</param>
    /// <returns>The compressed byte array.</returns>
    private byte[] GetZlibCompressedBytes(ReadOnlySpan<byte> dataBytes)
    {
        using MemoryStream memoryStream = new();
        using (ZLibStream deflateStream = new(memoryStream, new ZLibCompressionOptions { CompressionLevel = (int)this.encoder.CompressionLevel }, true))
        {
            deflateStream.Write(dataBytes);
        }

        return memoryStream.ToArray();
    }

    /// <summary>
    /// Writes the gamma information to the stream.
    /// Should be written before PLTE and IDAT chunk.
    /// </summary>
    /// <param name="stream">The <see cref="Stream"/> containing image data.</param>
    private void WriteGammaChunk(Stream stream)
    {
        if ((this.chunkFilter & PngChunkFilter.ExcludeGammaChunk) == PngChunkFilter.ExcludeGammaChunk)
        {
            return;
        }

        if (this.gamma > 0)
        {
            // 4-byte unsigned integer of gamma * 100,000.
            uint gammaValue = (uint)(this.gamma * 100_000F);

            BinaryPrimitives.WriteUInt32BigEndian(this.chunkDataBuffer[..4], gammaValue);

            this.WriteChunk(stream, PngChunkType.Gamma, this.chunkDataBuffer, 0, 4);
        }
    }

    /// <summary>
    /// Writes the transparency chunk to the stream.
    /// Should be written after PLTE and before IDAT.
    /// </summary>
    /// <param name="stream">The <see cref="Stream"/> containing image data.</param>
    /// <param name="pngMetadata">The image metadata.</param>
    private void WriteTransparencyChunk(Stream stream, PngMetadata pngMetadata)
    {
        if (pngMetadata.TransparentColor is null)
        {
            return;
        }

        Span<byte> alpha = this.chunkDataBuffer;
        if (pngMetadata.ColorType == PngColorType.Rgb)
        {
            if (this.use16Bit)
            {
                // tRNS samples are stored big-endian like all other PNG multi-byte values.
                Rgb48 rgb = pngMetadata.TransparentColor.Value.ToPixel<Rgb48>(this.configuration);
                BinaryPrimitives.WriteUInt16BigEndian(alpha, rgb.R);
                BinaryPrimitives.WriteUInt16BigEndian(alpha.Slice(2, 2), rgb.G);
                BinaryPrimitives.WriteUInt16BigEndian(alpha.Slice(4, 2), rgb.B);

                this.WriteChunk(stream, PngChunkType.Transparency, this.chunkDataBuffer, 0, 6);
            }
            else
            {
                alpha.Clear();
                Rgb24 rgb = pngMetadata.TransparentColor.Value.ToPixel<Rgb24>(this.configuration);
                alpha[1] = rgb.R;
                alpha[3] = rgb.G;
                alpha[5] = rgb.B;
                this.WriteChunk(stream, PngChunkType.Transparency, this.chunkDataBuffer, 0, 6);
            }
        }
        else if (pngMetadata.ColorType == PngColorType.Grayscale)
        {
            if (this.use16Bit)
            {
                L16 l16 = pngMetadata.TransparentColor.Value.ToPixel<L16>(this.configuration);
                BinaryPrimitives.WriteUInt16BigEndian(alpha, l16.PackedValue);
                this.WriteChunk(stream, PngChunkType.Transparency, this.chunkDataBuffer, 0, 2);
            }
            else
            {
                // The key is a color. Its sample uses the scale and the rounding of the pixel samples in CollectGrayscaleBytes, so
                // a transparent pixel and the key give the same sample. PNG Third Edition section 11.3.1.1 stores the sample in
                // the low bits.
                L8 l8 = pngMetadata.TransparentColor.Value.ToPixel<L8>(this.configuration);
                int scale = 255 / (ColorNumerics.GetColorCountForBitDepth(this.bitDepth) - 1);
                alpha.Clear();
                alpha[1] = (byte)MathF.Round(l8.PackedValue / (float)scale);
                this.WriteChunk(stream, PngChunkType.Transparency, this.chunkDataBuffer, 0, 2);
            }
        }
    }

    /// <summary>
    /// Gets the fcTL delay fraction of a frame delay. Both parts of the fraction have 16 bits. A delay that the fraction cannot hold
    /// exactly is written as the nearest delay that it holds. The other encoders also saturate a frame delay that their format cannot hold.
    /// </summary>
    /// <remarks>
    /// A delay whose parts fit is written as it is, so a zero denominator keeps its meaning of 1/100 second. See the APNG specification,
    /// the fcTL chunk: https://wiki.mozilla.org/APNG_Specification. Another delay keeps its value in seconds: the denominator is the
    /// largest one for which the rounded numerator fits. A delay of 65535 seconds or more is 65535/1.
    /// </remarks>
    /// <param name="delay">The frame delay in seconds.</param>
    /// <returns>The numerator and the denominator of the fcTL delay.</returns>
    private static (ushort Numerator, ushort Denominator) GetFrameDelayFraction(Rational delay)
    {
        if (delay.Numerator <= ushort.MaxValue && delay.Denominator <= ushort.MaxValue)
        {
            return ((ushort)delay.Numerator, (ushort)delay.Denominator);
        }

        // A zero denominator means 1/100 second, as in the fcTL chunk. The parts are 32-bit, so the value is exact in double.
        double seconds = (double)delay.Numerator / (delay.Denominator == 0 ? 100U : delay.Denominator);
        if (seconds >= ushort.MaxValue)
        {
            return (ushort.MaxValue, 1);
        }

        // seconds * denominator stays at or below 65535, so the rounded numerator fits.
        uint denominator = seconds == 0 ? 1U : (uint)Math.Min(ushort.MaxValue, Math.Floor(ushort.MaxValue / seconds));
        return ((ushort)Math.Round(seconds * denominator), (ushort)denominator);
    }

    /// <summary>
    /// Writes the animation control chunk to the stream.
    /// </summary>
    /// <param name="stream">The <see cref="Stream"/> containing image data.</param>
    /// <param name="frameMetadata">The frame metadata.</param>
    /// <param name="bounds">The frame area of interest.</param>
    /// <param name="sequenceNumber">The frame sequence number.</param>
    /// <returns>The written frame control.</returns>
    private FrameControl WriteFrameControlChunk(Stream stream, PngFrameMetadata frameMetadata, Rectangle bounds, uint sequenceNumber)
    {
        (ushort delayNumerator, ushort delayDenominator) = GetFrameDelayFraction(frameMetadata.FrameDelay);
        FrameControl fcTL = new(
            sequenceNumber: sequenceNumber,
            width: (uint)bounds.Width,
            height: (uint)bounds.Height,
            xOffset: (uint)bounds.Left,
            yOffset: (uint)bounds.Top,
            delayNumerator: delayNumerator,
            delayDenominator: delayDenominator,
            disposalMode: frameMetadata.DisposalMode,
            blendMode: frameMetadata.BlendMode);

        fcTL.WriteTo(this.chunkDataBuffer);

        this.WriteChunk(stream, PngChunkType.FrameControl, this.chunkDataBuffer, 0, FrameControl.Size);

        return fcTL;
    }

    /// <summary>
    /// Writes the pixel information to the stream.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="frameControl">The frame control</param>
    /// <param name="frame">The image frame.</param>
    /// <param name="quantized">The quantized pixel data. Can be null.</param>
    /// <param name="stream">The stream.</param>
    /// <param name="isFrame">Is writing fdAT or IDAT.</param>
    /// <param name="colorProfileConverter">The optional output color profile converter.</param>
    private uint WriteDataChunks<TPixel>(
        in FrameControl frameControl,
        in Buffer2DRegion<TPixel> frame,
        IndexedImageFrame<TPixel>? quantized,
        Stream stream,
        bool isFrame,
        ColorProfileConverter? colorProfileConverter)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Store the chunks in repeated 64k blocks.
        // This reduces the memory load for decoding the image for many decoders.
        int maxBlockSize = MaxBlockSize;
        if (isFrame)
        {
            maxBlockSize -= 4;
        }

        // Compressed bytes stream straight into data chunks as each block fills, so nothing
        // larger than one block is buffered. The final partial block is emitted when the
        // segment stream is disposed, after the deflate stream has written its trailer.
        // '1' is added to the sequence number to account for the preceding frame control chunk;
        // it then increments for each frame data chunk.
        uint numChunks = 0;
        uint sequenceNumber = frameControl.SequenceNumber + 1;
        using (ChunkedWriteStream segmentStream = new(this.memoryAllocator, maxBlockSize, segment =>
        {
            if (isFrame)
            {
                this.WriteFrameDataChunk(stream, sequenceNumber++, segment, 0, segment.Length);
            }
            else
            {
                this.WriteChunk(stream, PngChunkType.Data, segment);
            }

            numChunks++;
        }))
        using (ZLibStream deflateStream = new(segmentStream, new ZLibCompressionOptions { CompressionLevel = (int)this.encoder.CompressionLevel }, true))
        {
            if (this.interlaceMode is PngInterlaceMode.Adam7)
            {
                if (quantized is not null)
                {
                    this.EncodeAdam7IndexedPixels(quantized, deflateStream);
                }
                else
                {
                    this.EncodeAdam7Pixels(in frame, deflateStream, colorProfileConverter);
                }
            }
            else
            {
                // Palette indices are written unchanged. Their RGB values were transformed once when PLTE was written.
                this.EncodePixels(in frame, quantized, deflateStream, quantized is null ? colorProfileConverter : null);
            }
        }

        return numChunks;
    }

    /// <summary>
    /// Allocates the buffers for each scanline.
    /// </summary>
    /// <param name="bytesPerScanline">The bytes per scanline.</param>
    private void AllocateScanlineBuffers(int bytesPerScanline)
    {
        // Clean up from any potential previous runs.
        this.previousScanline?.Dispose();
        this.currentScanline?.Dispose();
        this.previousScanline = this.memoryAllocator.Allocate<byte>(bytesPerScanline, AllocationOptions.Clean);
        this.currentScanline = this.memoryAllocator.Allocate<byte>(bytesPerScanline, AllocationOptions.Clean);
    }

    /// <summary>
    /// Encodes the pixels.
    /// </summary>
    /// <typeparam name="TPixel">The type of the pixel.</typeparam>
    /// <param name="pixels">The image frame pixel buffer.</param>
    /// <param name="quantized">The quantized pixels.</param>
    /// <param name="deflateStream">The deflate stream.</param>
    /// <param name="colorProfileConverter">The optional output color profile converter.</param>
    private void EncodePixels<TPixel>(
        in Buffer2DRegion<TPixel> pixels,
        IndexedImageFrame<TPixel>? quantized,
        ZLibStream deflateStream,
        ColorProfileConverter? colorProfileConverter)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int bytesPerScanline = (int)PngHeader.CalculateScanlineLength(pixels.Width, this.bitDepth, this.bytesPerPixel);
        int filterLength = bytesPerScanline + 1;
        this.AllocateScanlineBuffers(bytesPerScanline);

        using IMemoryOwner<byte> filterBuffer = this.memoryAllocator.Allocate<byte>(filterLength, AllocationOptions.Clean);

        Span<byte> filter = filterBuffer.GetSpan();

        if (colorProfileConverter is null)
        {
            for (int y = 0; y < pixels.Height; y++)
            {
                ReadOnlySpan<TPixel> rowSpan = pixels.DangerousGetRowSpan(y);
                this.CollectAndFilterPixelRow(rowSpan, filter, quantized, y);
                deflateStream.Write(filter);
                this.SwapScanlineBuffers();
            }

            return;
        }

        // Direct-color ICC output converts each source row into straight floating-point samples, then the existing packer quantizes once.
        using IMemoryOwner<Vector4> vectorBuffer = this.memoryAllocator.Allocate<Vector4>(pixels.Width);

        Span<Vector4> vectors = vectorBuffer.GetSpan();

        for (int y = 0; y < pixels.Height; y++)
        {
            ReadOnlySpan<TPixel> rowSpan = pixels.DangerousGetRowSpan(y);
            colorProfileConverter.Convert(this.configuration, rowSpan, vectors);

            ReadOnlySpan<RgbaVector> convertedRow = MemoryMarshal.Cast<Vector4, RgbaVector>(vectors)[..rowSpan.Length];
            this.CollectAndFilterPixelRow(convertedRow, filter, null, y);

            deflateStream.Write(filter);
            this.SwapScanlineBuffers();
        }
    }

    /// <summary>
    /// Interlaced encoding the pixels.
    /// </summary>
    /// <typeparam name="TPixel">The type of the pixel.</typeparam>
    /// <param name="pixels">The image frame pixel buffer.</param>
    /// <param name="deflateStream">The deflate stream.</param>
    /// <param name="colorProfileConverter">The optional output color profile converter.</param>
    private void EncodeAdam7Pixels<TPixel>(in Buffer2DRegion<TPixel> pixels, ZLibStream deflateStream, ColorProfileConverter? colorProfileConverter)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        for (int pass = 0; pass < 7; pass++)
        {
            int startRow = Adam7.FirstRow[pass];
            int startCol = Adam7.FirstColumn[pass];
            int blockWidth = Adam7.ComputeBlockWidth(pixels.Width, pass);
            if (blockWidth == 0)
            {
                // An image less than five pixels wide has passes without columns. Such a pass is empty and has no
                // filter type bytes. See PNG Third Edition, section 9.1 "Filter methods and filter types".
                continue;
            }

            int bytesPerScanline = (int)PngHeader.CalculateScanlineLength(blockWidth, this.bitDepth, this.bytesPerPixel);

            int filterLength = bytesPerScanline + 1;
            this.AllocateScanlineBuffers(bytesPerScanline);

            using IMemoryOwner<TPixel> blockBuffer = this.memoryAllocator.Allocate<TPixel>(blockWidth);
            using IMemoryOwner<byte> filterBuffer = this.memoryAllocator.Allocate<byte>(filterLength, AllocationOptions.Clean);

            Span<TPixel> block = blockBuffer.GetSpan();
            Span<byte> filter = filterBuffer.GetSpan();

            if (colorProfileConverter is null)
            {
                for (int row = startRow; row < pixels.Height; row += Adam7.RowIncrement[pass])
                {
                    // Collect pixel data
                    Span<TPixel> srcRow = pixels.DangerousGetRowSpan(row);

                    for (int col = startCol, i = 0; col < pixels.Width; col += Adam7.ColumnIncrement[pass], i++)
                    {
                        block[i] = srcRow[col];
                    }

                    // Encode data
                    // Note: quantized parameter not used
                    // Note: row parameter not used
                    ReadOnlySpan<TPixel> blockSpan = block;
                    this.CollectAndFilterPixelRow(blockSpan, filter, null, -1);

                    deflateStream.Write(filter);

                    this.SwapScanlineBuffers();
                }

                continue;
            }

            // Direct-color ICC output converts gathered pass samples before the unchanged packing and filtering stages.
            using IMemoryOwner<Vector4> vectorBuffer = this.memoryAllocator.Allocate<Vector4>(blockWidth);

            Span<Vector4> vectors = vectorBuffer.GetSpan();

            for (int row = startRow; row < pixels.Height; row += Adam7.RowIncrement[pass])
            {
                // Collect pixel data
                Span<TPixel> srcRow = pixels.DangerousGetRowSpan(row);

                for (int col = startCol, i = 0; col < pixels.Width; col += Adam7.ColumnIncrement[pass], i++)
                {
                    block[i] = srcRow[col];
                }

                // Encode data
                // Note: quantized parameter not used
                // Note: row parameter not used
                ReadOnlySpan<TPixel> blockSpan = block;
                colorProfileConverter.Convert(this.configuration, blockSpan, vectors);

                ReadOnlySpan<RgbaVector> convertedRow = MemoryMarshal.Cast<Vector4, RgbaVector>(vectors)[..blockSpan.Length];
                this.CollectAndFilterPixelRow(convertedRow, filter, null, -1);

                deflateStream.Write(filter);

                this.SwapScanlineBuffers();
            }
        }
    }

    /// <summary>
    /// Interlaced encoding the quantized (indexed, with palette) pixels.
    /// </summary>
    /// <typeparam name="TPixel">The type of the pixel.</typeparam>
    /// <param name="quantized">The quantized.</param>
    /// <param name="deflateStream">The deflate stream.</param>
    private void EncodeAdam7IndexedPixels<TPixel>(IndexedImageFrame<TPixel> quantized, ZLibStream deflateStream)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        for (int pass = 0; pass < 7; pass++)
        {
            int startRow = Adam7.FirstRow[pass];
            int startCol = Adam7.FirstColumn[pass];
            int blockWidth = Adam7.ComputeBlockWidth(quantized.Width, pass);
            if (blockWidth == 0)
            {
                // A pass without columns is empty and has no filter type bytes. See PNG Third Edition, section 9.1
                // "Filter methods and filter types".
                continue;
            }

            int bytesPerScanline = (int)PngHeader.CalculateScanlineLength(blockWidth, this.bitDepth, this.bytesPerPixel);

            int filterLength = bytesPerScanline + 1;

            this.AllocateScanlineBuffers(bytesPerScanline);

            using IMemoryOwner<byte> blockBuffer = this.memoryAllocator.Allocate<byte>(blockWidth);
            using IMemoryOwner<byte> filterBuffer = this.memoryAllocator.Allocate<byte>(filterLength, AllocationOptions.Clean);

            Span<byte> block = blockBuffer.GetSpan();
            Span<byte> filter = filterBuffer.GetSpan();

            for (int row = startRow; row < quantized.Height; row += Adam7.RowIncrement[pass])
            {
                // Collect data
                ReadOnlySpan<byte> srcRow = quantized.DangerousGetRowSpan(row);
                for (int col = startCol, i = 0; col < quantized.Width; col += Adam7.ColumnIncrement[pass], i++)
                {
                    block[i] = srcRow[col];
                }

                // Encode data
                this.EncodeAdam7IndexedPixelRow(block, filter);
                deflateStream.Write(filter);

                this.SwapScanlineBuffers();
            }
        }
    }

    /// <summary>
    /// Writes the chunk end to the stream.
    /// </summary>
    /// <param name="stream">The <see cref="Stream"/> containing image data.</param>
    private void WriteEndChunk(Stream stream) => this.WriteChunk(stream, PngChunkType.End, null);

    /// <summary>
    /// Writes a chunk to the stream.
    /// </summary>
    /// <param name="stream">The <see cref="Stream"/> to write to.</param>
    /// <param name="type">The type of chunk to write.</param>
    /// <param name="data">The <see cref="T:byte[]"/> containing data.</param>
    private void WriteChunk(Stream stream, PngChunkType type, ReadOnlySpan<byte> data)
        => this.WriteChunk(stream, type, data, 0, data.Length);

    /// <summary>
    /// Writes a chunk of a specified length to the stream at the given offset.
    /// </summary>
    /// <param name="stream">The <see cref="Stream"/> to write to.</param>
    /// <param name="type">The type of chunk to write.</param>
    /// <param name="data">The <see cref="Span{Byte}"/> containing data.</param>
    /// <param name="offset">The position to offset the data at.</param>
    /// <param name="length">The of the data to write.</param>
    private void WriteChunk(Stream stream, PngChunkType type, ReadOnlySpan<byte> data, int offset, int length)
    {
        Span<byte> buffer = stackalloc byte[8];

        BinaryPrimitives.WriteInt32BigEndian(buffer, length);
        BinaryPrimitives.WriteUInt32BigEndian(buffer.Slice(4, 4), (uint)type);

        stream.Write(buffer);

        this.crc32.Reset();
        this.crc32.Append(buffer[4..]); // Write the type buffer

        if (data.Length > 0 && length > 0)
        {
            stream.Write(data, offset, length);

            this.crc32.Append(data.Slice(offset, length));
        }

        BinaryPrimitives.WriteUInt32BigEndian(buffer, this.crc32.GetCurrentHashAsUInt32());

        stream.Write(buffer, 0, 4); // write the crc
    }

    /// <summary>
    /// Writes a frame data chunk of a specified length to the stream at the given offset.
    /// </summary>
    /// <param name="stream">The <see cref="Stream"/> to write to.</param>
    /// <param name="sequenceNumber">The frame sequence number.</param>
    /// <param name="data">The <see cref="Span{Byte}"/> containing data.</param>
    /// <param name="offset">The position to offset the data at.</param>
    /// <param name="length">The of the data to write.</param>
    private void WriteFrameDataChunk(Stream stream, uint sequenceNumber, ReadOnlySpan<byte> data, int offset, int length)
    {
        Span<byte> buffer = stackalloc byte[12];

        BinaryPrimitives.WriteInt32BigEndian(buffer, length + 4);
        BinaryPrimitives.WriteUInt32BigEndian(buffer.Slice(4, 4), (uint)PngChunkType.FrameData);
        BinaryPrimitives.WriteUInt32BigEndian(buffer.Slice(8, 4), sequenceNumber);

        stream.Write(buffer);

        this.crc32.Reset();
        this.crc32.Append(buffer[4..]); // Write the type buffer

        if (data.Length > 0 && length > 0)
        {
            stream.Write(data, offset, length);

            this.crc32.Append(data.Slice(offset, length));
        }

        BinaryPrimitives.WriteUInt32BigEndian(buffer, this.crc32.GetCurrentHashAsUInt32());

        stream.Write(buffer, 0, 4); // write the crc
    }

    /// <summary>
    /// Exchanges the previous and the current scanline buffers.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void SwapScanlineBuffers()
    {
        ref IMemoryOwner<byte> prev = ref this.previousScanline;
        ref IMemoryOwner<byte> current = ref this.currentScanline;
        RuntimeUtility.Swap(ref prev, ref current);
    }

    /// <summary>
    /// Adjusts the options based upon the given metadata.
    /// </summary>
    /// <typeparam name="TPixel">The type of pixel format.</typeparam>
    /// <param name="encoder">The encoder with options.</param>
    /// <param name="pngMetadata">The PNG metadata.</param>
    /// <param name="use16Bit">if set to <c>true</c> [use16 bit].</param>
    /// <param name="bytesPerPixel">The bytes per pixel.</param>
    [MemberNotNull(nameof(backgroundColor))]
    private void SanitizeAndSetEncoderOptions<TPixel>(
        PngEncoder encoder,
        PngMetadata pngMetadata,
        out bool use16Bit,
        out int bytesPerPixel)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Always take the encoder options over the metadata values.
        this.gamma = encoder.Gamma ?? pngMetadata.Gamma;

        // Use options, then check metadata, if nothing set there then we suggest
        // a sensible default based upon the pixel format.
        PngColorType color = encoder.ColorType ?? pngMetadata.ColorType;
        byte bits = (byte)(encoder.BitDepth ?? pngMetadata.BitDepth);

        // Ensure the bit depth and color type are a supported combination.
        // Bit8 is the only bit depth supported by all color types.
        byte[] validBitDepths = PngConstants.ColorTypes[color];
        if (Array.IndexOf(validBitDepths, bits) == -1)
        {
            bits = (byte)PngBitDepth.Bit8;
        }

        this.colorType = color;
        this.bitDepth = bits;

        // This is an encoder-owned metadata copy. Profile selection and transparency must describe the resolved output options.
        pngMetadata.ColorType = color;
        pngMetadata.BitDepth = (PngBitDepth)bits;

        if (encoder.FilterMethod.HasValue)
        {
            this.filterMethod = encoder.FilterMethod.Value;
        }
        else
        {
            // Specification recommends default filter method None for paletted images and Paeth for others.
            this.filterMethod = this.colorType is PngColorType.Palette ? PngFilterMethod.None : PngFilterMethod.Paeth;
        }

        use16Bit = bits == (byte)PngBitDepth.Bit16;
        bytesPerPixel = PngHeader.CalculateBytesPerPixel(this.colorType, bits);

        this.interlaceMode = encoder.InterlaceMethod ?? pngMetadata.InterlaceMethod;
        this.chunkFilter = encoder.SkipMetadata ? PngChunkFilter.ExcludeAll : encoder.ChunkFilter ?? PngChunkFilter.None;
        this.backgroundColor = encoder.BackgroundColor ?? pngMetadata.TransparentColor ?? Color.Transparent;
    }

    /// <summary>
    /// Creates the quantized frame.
    /// </summary>
    /// <typeparam name="TPixel">The type of the pixel.</typeparam>
    /// <param name="encoder">The png encoder.</param>
    /// <param name="colorType">The color type.</param>
    /// <param name="bitDepth">The bits per component.</param>
    /// <param name="metadata">The image metadata.</param>
    /// <param name="image">The image.</param>
    /// <param name="frame">The current image frame.</param>
    /// <param name="bounds">The frame area of interest.</param>
    /// <param name="paletteQuantizer">The quantizer containing any previously derived palette.</param>
    /// <param name="backgroundColor">The background color.</param>
    private IndexedImageFrame<TPixel>? CreateQuantizedFrame<TPixel>(
        QuantizingImageEncoder encoder,
        PngColorType colorType,
        byte bitDepth,
        PngMetadata metadata,
        Image<TPixel> image,
        ImageFrame<TPixel> frame,
        Rectangle bounds,
        PaletteQuantizer<TPixel>? paletteQuantizer,
        Color backgroundColor)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (colorType is not PngColorType.Palette)
        {
            return null;
        }

        if (paletteQuantizer.HasValue)
        {
            return paletteQuantizer.Value.QuantizeFrame(frame, bounds);
        }

        // Use the metadata to determine what quantization depth to use if no quantizer has been set.
        if (this.quantizer is null)
        {
            if (metadata.ColorTable?.Length > 0)
            {
                // We can use the color data from the decoded metadata here, and keep its colors.
                this.quantizer = EncodingUtilities.CreateDecodedPaletteQuantizer(metadata.ColorTable.Value, encoder.TransparentColorMode);
            }
            else
            {
                // Don't use the default transparency threshold for quantization as PNG can handle multiple transparent colors.
                // We choose a value that is close to zero so that edge cases causes by lower bit depths for the alpha channel are handled correctly.
                QuantizerOptions options = new()
                {
                    TransparencyThreshold = 0,
                    MaxColors = ColorNumerics.GetColorCountForBitDepth(bitDepth),
                    TransparentColorMode = encoder.TransparentColorMode
                };

                this.quantizer = new WuQuantizer(options);
            }
        }

        // Create quantized frame returning the palette and set the bit depth.
        using IQuantizer<TPixel> frameQuantizer = this.quantizer.CreatePixelSpecificQuantizer<TPixel>(frame.Configuration);

        if (image.Frames.Count > 1)
        {
            // Encoding animated frames with a global palette requires a transparent pixel in the palette
            // since we only encode the delta between frames. To ensure that we have a transparent pixel
            // we create a fake frame with a containing only transparent pixels and add it to the palette.
            using Buffer2D<TPixel> fake = image.Configuration.MemoryAllocator.Allocate2D<TPixel>(Math.Min(256, image.Width), Math.Min(256, image.Height));
            TPixel backGroundPixel = backgroundColor.ToPixel<TPixel>(this.configuration);
            for (int i = 0; i < fake.Height; i++)
            {
                fake.DangerousGetRowSpan(i).Fill(backGroundPixel);
            }

            Buffer2DRegion<TPixel> fakeRegion = fake.GetRegion();
            frameQuantizer.AddPaletteColors(in fakeRegion);
        }

        frameQuantizer.BuildPalette(
            encoder.PixelSamplingStrategy,
            image);

        return frameQuantizer.QuantizeFrame(frame, bounds);
    }

    /// <summary>
    /// Calculates the bit depth value.
    /// </summary>
    /// <typeparam name="TPixel">The type of the pixel.</typeparam>
    /// <param name="colorType">The color type.</param>
    /// <param name="bitDepth">The bits per component.</param>
    /// <param name="quantizedFrame">The quantized frame.</param>
    /// <exception cref="NotSupportedException">Bit depth is not supported or not valid.</exception>
    private static byte CalculateBitDepth<TPixel>(
        PngColorType colorType,
        byte bitDepth,
        IndexedImageFrame<TPixel>? quantizedFrame)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (colorType is PngColorType.Palette)
        {
            byte quantizedBits = (byte)Math.Clamp(ColorNumerics.GetBitsNeededForColorDepth(quantizedFrame!.Palette.Length), 1, 8);
            byte bits = Math.Max(bitDepth, quantizedBits);

            // Png only supports in four pixel depths: 1, 2, 4, and 8 bits when using the PLTE chunk
            // We check again for the bit depth as the bit depth of the color palette from a given quantizer might not
            // be within the acceptable range.
            bits = bits switch
            {
                3 => 4,
                >= 5 and <= 7 => 8,
                _ => bits
            };

            bitDepth = bits;
        }

        if (Array.IndexOf(PngConstants.ColorTypes[colorType], bitDepth) < 0)
        {
            throw new NotSupportedException("Bit depth is not supported or not valid.");
        }

        return bitDepth;
    }
}
