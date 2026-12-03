// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.
#nullable disable

using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Compression;
using SixLabors.ImageSharp.Formats.Webp.BitWriter;
using SixLabors.ImageSharp.Formats.Webp.Chunks;
using SixLabors.ImageSharp.Formats.Webp.ColorConverters;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.Metadata.Profiles.Xmp;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Webp.Lossless;

/// <summary>
/// Encoder for lossless webp images.
/// </summary>
internal class Vp8LEncoder : IDisposable
{
    /// <summary>
    /// The code lengths of the Huffman code that stores the code lengths of a full Huffman code.
    /// </summary>
    private readonly byte[] codeLengthBitDepth = new byte[WebpConstants.CodeLengthCodes];

    /// <summary>
    /// The codes of the Huffman code that stores the code lengths of a full Huffman code.
    /// </summary>
    private readonly short[] codeLengthBitDepthSymbols = new short[WebpConstants.CodeLengthCodes];

    /// <summary>
    /// The histogram of the code length tokens of a full Huffman code.
    /// </summary>
    private readonly uint[] codeLengthHistogram = new uint[WebpConstants.CodeLengthCodes + 1];

    /// <summary>
    /// The <see cref="MemoryAllocator"/> to use for buffer allocations.
    /// </summary>
    private readonly MemoryAllocator memoryAllocator;

    /// <summary>
    /// The global configuration.
    /// </summary>
    private readonly Configuration configuration;

    /// <summary>
    /// The working copy of the input. A config that maps the palette, applies the near-lossless step, or is one of several configs
    /// writes its working image here, because the input must stay unchanged for the next config.
    /// </summary>
    private Buffer2D<uint> workingCopy;

    /// <summary>
    /// A bit writer for writing lossless webp streams.
    /// </summary>
    private Vp8LBitWriter bitWriter;

    /// <summary>
    /// The quality, that will be used to encode the image.
    /// </summary>
    private readonly uint quality;

    /// <summary>
    /// Quality/speed trade-off (0=fast, 6=slower-better).
    /// </summary>
    private readonly WebpEncodingMethod method;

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
    /// A palette with fewer colors than this value maps the pixels with a linear search. A larger palette uses a hash table.
    /// </summary>
    private const int ApplyPaletteGreedyMax = 4;

    /// <summary>
    /// The log2 of the number of entries in the hash table that maps a color to its palette index.
    /// </summary>
    private const int PaletteInvSizeBits = 11;

    /// <summary>
    /// The number of entries in the hash table that maps a color to its palette index.
    /// </summary>
    private const int PaletteInvSize = 1 << PaletteInvSizeBits;

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8LEncoder"/> class.
    /// </summary>
    /// <param name="memoryAllocator">The memory allocator.</param>
    /// <param name="configuration">The global configuration.</param>
    /// <param name="width">The width of the input image.</param>
    /// <param name="height">The height of the input image.</param>
    /// <param name="quality">The encoding quality.</param>
    /// <param name="skipMetadata">Whether to skip metadata encoding.</param>
    /// <param name="method">Quality/speed trade-off (0=fast, 6=slower-better).</param>
    /// <param name="transparentColorMode">The mode for the RGB values of transparent pixels.</param>
    /// <param name="nearLossless">Indicating whether near lossless mode should be used.</param>
    /// <param name="nearLosslessQuality">The near lossless quality. The range is 0 (maximum preprocessing) to 100 (no preprocessing, the default).</param>
    public Vp8LEncoder(
        MemoryAllocator memoryAllocator,
        Configuration configuration,
        int width,
        int height,
        uint quality,
        bool skipMetadata,
        WebpEncodingMethod method,
        TransparentColorMode transparentColorMode,
        bool nearLossless,
        int nearLosslessQuality)
    {
        int pixelCount = width * height;

        this.memoryAllocator = memoryAllocator;
        this.configuration = configuration;
        this.quality = Math.Min(quality, 100u);
        this.skipMetadata = skipMetadata;
        this.method = method;
        this.transparentColorMode = transparentColorMode;
        this.nearLossless = nearLossless;
        this.nearLosslessQuality = Math.Clamp(nearLosslessQuality, 0, 100);

        // The image planes come from the pool in buffers of whole rows, so a large image causes no unpooled memory.
        this.Bgra = memoryAllocator.Allocate2D<uint>(width, height);
        this.EncodedData = this.Bgra;
        this.Palette = memoryAllocator.Allocate<uint>(WebpConstants.MaxPaletteSize);
        this.Refs = new Vp8LBackwardReferences[4];
        this.HashChain = new Vp8LHashChain(memoryAllocator, width, height);

        for (int i = 0; i < this.Refs.Length; i++)
        {
            this.Refs[i] = new Vp8LBackwardReferences(memoryAllocator, pixelCount);
        }
    }

    /// <summary>
    /// Defines a hash of a palette color for the table that maps a color to its palette index.
    /// </summary>
    private interface IPaletteHashOperator
    {
        /// <summary>
        /// Hashes a color.
        /// </summary>
        /// <param name="color">The ARGB color.</param>
        /// <returns>The hash, less than <see cref="PaletteInvSize"/>.</returns>
        public static abstract uint Hash(uint color);
    }

    /// <summary>
    /// Gets the order in which the code lengths of the code length code are stored.
    /// </summary>
    /// <remarks>
    /// The order starts from the code length code order of RFC 1951. It gives more weight to low symbol counts and to histograms with peaks.
    /// </remarks>
    private static ReadOnlySpan<byte> StorageOrder => [17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];

    /// <summary>
    /// Gets the histogram indices of the red and blue histograms of each entropy mode, from <see cref="EntropyIndex.Direct"/> to
    /// <see cref="EntropyIndex.Palette"/>. Entry 2 * k is the red histogram of mode k, and entry 2 * k + 1 its blue histogram.
    /// </summary>
    /// <remarks>
    /// The data comes from the static data of the assembly, so the property allocates no memory.
    /// </remarks>
    private static ReadOnlySpan<byte> RedAndBlueHistogramPairs =>
    [
        (byte)HistogramIndex.HistoRed, (byte)HistogramIndex.HistoBlue,
        (byte)HistogramIndex.HistoRedPred, (byte)HistogramIndex.HistoBluePred,
        (byte)HistogramIndex.HistoRedSubGreen, (byte)HistogramIndex.HistoBlueSubGreen,
        (byte)HistogramIndex.HistoRedPredSubGreen, (byte)HistogramIndex.HistoBluePredSubGreen,
        (byte)HistogramIndex.HistoRed, (byte)HistogramIndex.HistoBlue
    ];

    /// <summary>
    /// Gets the input image as packed bgra values. The plane has the size of the current image.
    /// </summary>
    public Buffer2D<uint> Bgra { get; private set; }

    /// <summary>
    /// Gets the working image that the transforms change and the entropy coding reads. It has the current width.
    /// It is <see cref="Bgra"/> when the transforms can change the input in place. Otherwise it is <see cref="workingCopy"/>.
    /// </summary>
    public Buffer2D<uint> EncodedData { get; private set; }

    /// <summary>
    /// Gets or sets the scratch memory for bgra rows used for predictions.
    /// </summary>
    public IMemoryOwner<uint> BgraScratch { get; set; }

    /// <summary>
    /// Gets or sets the packed image width.
    /// </summary>
    public int CurrentWidth { get; set; }

    /// <summary>
    /// Gets or sets the huffman image bits.
    /// </summary>
    public int HistoBits { get; set; }

    /// <summary>
    /// Gets or sets the bits used for the transformation.
    /// </summary>
    public int TransformBits { get; set; }

    /// <summary>
    /// Gets or sets the transform image of the predictor or the cross color transform. It has the size of the transform image.
    /// </summary>
    public Buffer2D<uint> TransformData { get; set; }

    /// <summary>
    /// Gets or sets the cache bits. If equal to 0, don't use color cache.
    /// </summary>
    public int CacheBits { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to use the cross color transform.
    /// </summary>
    public bool UseCrossColorTransform { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to use the subtract green transform.
    /// </summary>
    public bool UseSubtractGreenTransform { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to use the predictor transform.
    /// </summary>
    public bool UsePredictorTransform { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to use color indexing transform.
    /// </summary>
    public bool UsePalette { get; set; }

    /// <summary>
    /// Gets or sets the palette size.
    /// </summary>
    public int PaletteSize { get; set; }

    /// <summary>
    /// Gets the palette.
    /// </summary>
    public IMemoryOwner<uint> Palette { get; }

    /// <summary>
    /// Gets the four backward reference buffers. <see cref="EncodeImage"/> uses slot 0 for the references with a color cache, slot 1 for the
    /// references without one, and slots 2 and 3 as working buffers and for the histogram image.
    /// </summary>
    public Vp8LBackwardReferences[] Refs { get; }

    /// <summary>
    /// Gets the hash chain.
    /// </summary>
    public Vp8LHashChain HashChain { get; }

    /// <summary>
    /// Writes the selected ICC profile and animation settings before lossless frame data.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <param name="image">The image supplying dimensions and optional metadata.</param>
    /// <param name="stream">The output stream.</param>
    /// <param name="hasAnimation">Whether animation frames follow.</param>
    /// <param name="iccProfile">The profile matching the encoded RGB samples, or null.</param>
    /// <param name="background">The resolved background in the encoded color space.</param>
    /// <param name="repeatCount">The resolved animation repeat count.</param>
    /// <returns>The extended header, if required.</returns>
    public WebpVp8X EncodeHeader<TPixel>(Image<TPixel> image, Stream stream, bool hasAnimation, IccProfile iccProfile, Color background, ushort repeatCount)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Write bytes from the bit-writer buffer to the stream.
        ImageMetadata metadata = image.Metadata;
        ExifProfile exifProfile = this.skipMetadata ? null : metadata.ExifProfile;
        XmpProfile xmpProfile = this.skipMetadata ? null : metadata.XmpProfile;

        // The alpha flag is updated following encoding.
        WebpVp8X vp8x = BitWriterBase.WriteTrunksBeforeData(
            stream,
            (uint)image.Width,
            (uint)image.Height,
            exifProfile,
            xmpProfile,
            iccProfile,
            false,
            hasAnimation);

        if (hasAnimation)
        {
            BitWriterBase.WriteAnimationParameter(stream, background, repeatCount);
        }

        return vp8x;
    }

    /// <summary>
    /// Writes the chunks after the image data: the EXIF and XMP metadata, unless metadata is skipped. When the image has alpha and a VP8X header
    /// was written, the method updates the alpha flag of that header.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="image">The image that holds the metadata.</param>
    /// <param name="vp8x">The VP8X header that was written, or the default value when no VP8X header was written.</param>
    /// <param name="hasAlpha">Whether the encoded image has alpha.</param>
    /// <param name="stream">The output stream.</param>
    /// <param name="initialPosition">The stream position before the encode started.</param>
    public void EncodeFooter<TPixel>(Image<TPixel> image, in WebpVp8X vp8x, bool hasAlpha, Stream stream, long initialPosition)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Write bytes from the bit-writer buffer to the stream.
        ImageMetadata metadata = image.Metadata;

        ExifProfile exifProfile = this.skipMetadata ? null : metadata.ExifProfile;
        XmpProfile xmpProfile = this.skipMetadata ? null : metadata.XmpProfile;

        bool updateVp8x = hasAlpha && vp8x != default;
        WebpVp8X updated = updateVp8x ? vp8x.WithAlpha(true) : vp8x;
        BitWriterBase.WriteTrunksAfterData(stream, in updated, updateVp8x, initialPosition, exifProfile, xmpProfile);
    }

    /// <summary>
    /// Encodes the image as lossless webp to the specified stream.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="frame">The image frame to encode from.</param>
    /// <param name="bounds">The region of interest within the frame to encode.</param>
    /// <param name="frameMetadata">The frame metadata.</param>
    /// <param name="blendMode">The blend mode that the frame header writes.</param>
    /// <param name="stream">The <see cref="Stream"/> to encode the image data to.</param>
    /// <param name="hasAnimation">Flag indicating, if an animation parameter is present.</param>
    /// <param name="converter">The return transform from sRGB to the encoded profile, or null.</param>
    /// <param name="vectors">Reusable straight RGBA row scratch.</param>
    /// <returns>A <see cref="bool"/> indicating whether the frame contains an alpha channel.</returns>
    public bool Encode<TPixel>(
        ImageFrame<TPixel> frame,
        Rectangle bounds,
        WebpFrameMetadata frameMetadata,
        FrameBlendMode blendMode,
        Stream stream,
        bool hasAnimation,
        ColorProfileConverter converter,
        Span<Vector4> vectors)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Convert image pixels to bgra array.
        bool hasAlpha = this.ConvertPixelsToBgra(frame.PixelBuffer.GetRegion(bounds), converter, vectors);

        // Start with room for 16 bits for each pixel, so most images need no growth. An animation encodes each frame with the same encoder,
        // so the writer of the previous frame goes back to the pool first.
        this.bitWriter?.Dispose();
        this.bitWriter = new Vp8LBitWriter(this.memoryAllocator, bounds.Width * bounds.Height * 2);

        // Write the image size.
        this.WriteImageSize(bounds.Width, bounds.Height);

        // Write the non-trivial Alpha flag and lossless version.
        this.WriteAlphaAndVersion(hasAlpha);

        // Encode the main image stream.
        this.EncodeStream(bounds.Width, bounds.Height);

        this.bitWriter.Finish();

        long prevPosition = 0;

        if (hasAnimation)
        {
            prevPosition = new WebpFrameData(
                    (uint)bounds.Left,
                    (uint)bounds.Top,
                    (uint)bounds.Width,
                    (uint)bounds.Height,
                    frameMetadata.FrameDelay,
                    blendMode,
                    frameMetadata.DisposalMode)
                .WriteHeaderTo(stream);
        }

        // Write bytes from the bit-writer buffer to the stream.
        this.bitWriter.WriteEncodedImageToStream(stream);

        if (hasAnimation)
        {
            RiffHelper.EndWriteChunk(stream, prevPosition);
        }

        return hasAlpha;
    }

    /// <summary>
    /// Encodes the alpha image data using the webp lossless compression.
    /// </summary>
    /// <remarks>
    /// The caller fills <see cref="Bgra"/> with one packed pixel for each alpha value before the call.
    /// Each pixel holds the alpha value in the green channel, and the other channels are zero.
    /// ALPH stores coverage only, so no RGB profile applies to these pixels.
    /// </remarks>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="size">Receives the size of the compressed data in bytes, or 0 when the method returns null.</param>
    /// <returns>
    /// The compressed data, or null when the compressed data is larger than the pixel count. The caller owns and disposes the data.
    /// </returns>
    public IMemoryOwner<byte> EncodeAlphaImageData(int width, int height, out int size)
    {
        int pixelCount = width * height;

        // Start with room for 1 bit for each alpha value. Alpha planes usually compress well, and the writer grows when necessary.
        // A writer of an earlier encode goes back to the pool first.
        this.bitWriter?.Dispose();
        this.bitWriter = new Vp8LBitWriter(this.memoryAllocator, pixelCount >> 3);

        // The image-stream will NOT contain any headers describing the image dimension, the dimension is already known.
        this.EncodeStream(width, height);
        this.bitWriter.Finish();
        size = this.bitWriter.NumBytes;
        if (size > pixelCount)
        {
            // The compressed data is larger than the plane, so the plane stays uncompressed. Data of equal size stays compressed, as in libwebp.
            size = 0;
            return null;
        }

        IMemoryOwner<byte> data = this.memoryAllocator.Allocate<byte>(size);
        this.bitWriter.WriteToBuffer(data.GetSpan());
        return data;
    }

    /// <summary>
    /// Writes the image size to the bit writer buffer.
    /// </summary>
    /// <param name="inputImgWidth">The input image width.</param>
    /// <param name="inputImgHeight">The input image height.</param>
    private void WriteImageSize(int inputImgWidth, int inputImgHeight)
    {
        uint width = (uint)inputImgWidth - 1;
        uint height = (uint)inputImgHeight - 1;

        this.bitWriter.PutBits(width, WebpConstants.Vp8LImageSizeBits);
        this.bitWriter.PutBits(height, WebpConstants.Vp8LImageSizeBits);
    }

    /// <summary>
    /// Writes a flag indicating if alpha channel is used and the VP8L version to the bit-writer buffer.
    /// </summary>
    /// <param name="hasAlpha">Indicates if a alpha channel is present.</param>
    private void WriteAlphaAndVersion(bool hasAlpha)
    {
        this.bitWriter.PutBits(hasAlpha ? 1U : 0, 1);
        this.bitWriter.PutBits(WebpConstants.Vp8LVersion, WebpConstants.Vp8LVersionBits);
    }

    /// <summary>
    /// Encodes the image stream using lossless webp format.
    /// </summary>
    /// <param name="width">The image frame width.</param>
    /// <param name="height">The image frame height.</param>
    private void EncodeStream(int width, int height)
    {
        Buffer2D<uint> bgra = this.Bgra;
        bool lowEffort = this.method == 0;

        // Analyze image (entropy, numPalettes etc).
        CrunchConfiguration[] crunchConfigs = this.EncoderAnalyze(bgra, width, height, out bool redAndBlueAlwaysZero);

        int bestSize = 0;

        // Each config restarts at the same write position. A clone has the same bytes before that position, so the position is valid for both writers.
        (ulong Bits, int Used, int Cur) bitWriterInit = this.bitWriter.Position;

        // A second writer keeps the best result only when more than one config is encoded.
        // With one config, the result stays in the current writer, so no clone is necessary.
        bool multipleConfigs = crunchConfigs.Length > 1;
        Vp8LBitWriter bitWriterBest = multipleConfigs ? this.bitWriter.Clone() : null;

        // The encoder disposes its current writer. The second writer is released here, also when an encode throws.
        try
        {
            bool isFirstConfig = true;
            foreach (CrunchConfiguration crunchConfig in crunchConfigs)
            {
                const bool useCache = true;
                this.UsePalette = crunchConfig.EntropyIdx is EntropyIndex.Palette or EntropyIndex.PaletteAndSpatial;
                this.UseSubtractGreenTransform = crunchConfig.EntropyIdx is EntropyIndex.SubGreen or EntropyIndex.SpatialSubGreen;
                this.UsePredictorTransform = crunchConfig.EntropyIdx is EntropyIndex.Spatial or EntropyIndex.SpatialSubGreen;
                if (lowEffort)
                {
                    this.UseCrossColorTransform = false;
                }
                else
                {
                    this.UseCrossColorTransform = !redAndBlueAlwaysZero && this.UsePredictorTransform;
                }

                this.AllocateTransformBuffer(width, height);

                // Reset any parameter in the encoder that is set in the previous iteration.
                this.CacheBits = 0;
                this.ClearRefs();

                // Apply near-lossless preprocessing.
                bool useNearLossless = this.nearLossless && this.nearLosslessQuality < 100 && !this.UsePalette && !this.UsePredictorTransform;
                if (useNearLossless)
                {
                    // The encoder reads the working copy, so the adjusted pixels go there.
                    this.EncodedData = this.GetWorkingCopy(width, height);
                    NearLosslessEncoder.ApplyNearLossless(this.memoryAllocator, width, height, this.nearLosslessQuality, bgra, this.EncodedData);
                }

                // Encode palette.
                if (this.UsePalette)
                {
                    this.EncodePalette(lowEffort);
                    this.MapImageFromPalette(width, height);

                    // If using a color cache, do not have it bigger than the number of colors.
                    if (useCache && this.PaletteSize < 1 << WebpConstants.MaxColorCacheBits)
                    {
                        this.CacheBits = BitOperations.Log2((uint)this.PaletteSize) + 1;
                    }
                }
                else if (!useNearLossless)
                {
                    // The transforms change the working image in place. With several configs, each config starts from a copy of the input.
                    // With one config, no later step reads the input, so the transforms change the input itself and no copy is necessary.
                    // The palette mapping and the near-lossless step read the input and write each pixel of the working copy, so they need no copy.
                    if (multipleConfigs)
                    {
                        this.EncodedData = this.GetWorkingCopy(width, height);
                        bgra.FastMemoryGroup.CopyTo(width, this.EncodedData.FastMemoryGroup, width, width, height);
                    }
                    else
                    {
                        this.EncodedData = bgra;
                    }
                }

                // Apply transforms and write transform data.
                if (this.UseSubtractGreenTransform)
                {
                    this.ApplySubtractGreen();
                }

                if (this.UsePredictorTransform)
                {
                    this.ApplyPredictFilter(this.CurrentWidth, height, lowEffort);
                }

                if (this.UseCrossColorTransform)
                {
                    this.ApplyCrossColorFilter(this.CurrentWidth, height, lowEffort);
                }

                this.bitWriter.PutBits(0, 1); // No more transforms.

                // Encode and write the transformed image.
                this.EncodeImage(
                    this.CurrentWidth,
                    height,
                    useCache,
                    crunchConfig,
                    this.CacheBits,
                    lowEffort);

                if (multipleConfigs)
                {
                    // If we are better than what we already have.
                    if (isFirstConfig || this.bitWriter.NumBytes < bestSize)
                    {
                        bestSize = this.bitWriter.NumBytes;
                        BitWriterSwap(ref this.bitWriter, ref bitWriterBest);
                    }

                    // Reset the bit writer for the following iteration.
                    this.bitWriter.Reset(bitWriterInit);
                }

                isFirstConfig = false;
            }

            if (multipleConfigs)
            {
                // Keep the best result. The finally block releases the other writer.
                BitWriterSwap(ref bitWriterBest, ref this.bitWriter);
            }
        }
        finally
        {
            bitWriterBest?.Dispose();
        }
    }

    /// <summary>
    /// Converts the pixels of the image to bgra.
    /// </summary>
    /// <typeparam name="TPixel">The type of the pixels.</typeparam>
    /// <param name="pixels">The frame pixel buffer to convert.</param>
    /// <param name="converter">The return transform from sRGB to the encoded profile, or null.</param>
    /// <param name="vectors">
    /// Reusable straight RGBA row scratch. It is not empty when a profile transform or the clear of transparent pixels is required.
    /// </param>
    /// <returns>true, if the image is non opaque.</returns>
    public bool ConvertPixelsToBgra<TPixel>(Buffer2DRegion<TPixel> pixels, ColorProfileConverter converter, Span<Vector4> vectors)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        bool nonOpaque = false;
        bool clearTransparentPixels = EncodingUtilities.ShouldReplaceTransparentPixels<TPixel>(this.transparentColorMode);
        this.SetImageSize(pixels.Width, pixels.Height);

        for (int y = 0; y < pixels.Height; y++)
        {
            Span<Bgra32> rowBgra = MemoryMarshal.Cast<uint, Bgra32>(this.Bgra.DangerousGetRowSpan(y));
            WebpColorConverterBase.ConvertSourceToBgra(this.configuration, pixels.DangerousGetRowSpan(y), converter, clearTransparentPixels, vectors, rowBgra);
            if (!nonOpaque)
            {
                nonOpaque = WebpCommonUtils.CheckNonOpaque(rowBgra);
            }
        }

        return nonOpaque;
    }

    /// <summary>
    /// Analyzes the image and decides which transforms should be used.
    /// </summary>
    /// <param name="bgra">The image as packed bgra values.</param>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="redAndBlueAlwaysZero">Indicates if red and blue are always zero.</param>
    /// <returns>The configurations to try, each with its backward reference settings.</returns>
    private CrunchConfiguration[] EncoderAnalyze(Buffer2D<uint> bgra, int width, int height, out bool redAndBlueAlwaysZero)
    {
        // Check if we only deal with a small number of colors and should use a palette.
        bool usePalette = this.AnalyzeAndCreatePalette(bgra, width, height);

        // Empirical bit sizes.
        this.HistoBits = GetHistoBits(this.method, usePalette, width, height);
        this.TransformBits = GetTransformBits(this.method, this.HistoBits);

        // Try out multiple LZ77 on images with few colors.
        int nlz77s = this.PaletteSize is > 0 and <= 16 ? 2 : 1;
        EntropyIndex entropyIdx = this.AnalyzeEntropy(bgra, width, height, usePalette, this.PaletteSize, this.TransformBits, out redAndBlueAlwaysZero);

        bool doNotCache = false;
        List<CrunchConfiguration> crunchConfigs = [];

        if (this.method == WebpEncodingMethod.BestQuality && this.quality == 100)
        {
            doNotCache = true;

            // Go brute force on all transforms.
            for (EntropyIndex entropyIx = EntropyIndex.Direct; entropyIx < EntropyIndex.NumEntropyIx; entropyIx++)
            {
                // We can only apply kPalette or kPaletteAndSpatial if we can indeed use a palette.
                if ((entropyIx != EntropyIndex.Palette && entropyIx != EntropyIndex.PaletteAndSpatial) || usePalette)
                {
                    crunchConfigs.Add(new CrunchConfiguration { EntropyIdx = entropyIx });
                }
            }
        }
        else
        {
            // Only choose the guessed best transform.
            crunchConfigs.Add(new CrunchConfiguration { EntropyIdx = entropyIdx });
            if (this.quality >= 75 && this.method == WebpEncodingMethod.Level5)
            {
                // Test with and without color cache.
                doNotCache = true;

                // If we have a palette, also check in combination with spatial.
                if (entropyIdx == EntropyIndex.Palette)
                {
                    crunchConfigs.Add(new CrunchConfiguration { EntropyIdx = EntropyIndex.PaletteAndSpatial });
                }
            }
        }

        // Fill in the different LZ77s.
        foreach (CrunchConfiguration crunchConfig in crunchConfigs)
        {
            for (int j = 0; j < nlz77s; j++)
            {
                crunchConfig.SubConfigs.Add(new CrunchSubConfiguration
                {
                    Lz77 = j == 0 ? (int)Vp8LLz77Type.Lz77Standard | (int)Vp8LLz77Type.Lz77Rle : (int)Vp8LLz77Type.Lz77Box,
                    DoNotCache = doNotCache
                });
            }
        }

        return [.. crunchConfigs];
    }

    /// <summary>
    /// Encodes the transformed pixels with entropy coding: the color cache, the entropy image, the Huffman codes and the coded pixels.
    /// When the configuration has more than one backward reference setting, the method keeps the smallest result.
    /// </summary>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="useCache">Whether a color cache can be used.</param>
    /// <param name="config">The configuration with the backward reference settings to try.</param>
    /// <param name="cacheBits">The maximum number of color cache bits. 0 selects the largest cache size.</param>
    /// <param name="lowEffort">Whether to use the fast, low effort search.</param>
    private void EncodeImage(int width, int height, bool useCache, CrunchConfiguration config, int cacheBits, bool lowEffort)
    {
        // bgra data with transformations applied.
        Buffer2D<uint> bgra = this.EncodedData;
        int histogramImageXySize = LosslessUtils.SubSampleSize(width, this.HistoBits) * LosslessUtils.SubSampleSize(height, this.HistoBits);

        // No clear: the histogram analysis writes the symbol of each histogram tile before any read.
        using IMemoryOwner<ushort> histogramSymbolsBuffer = this.memoryAllocator.Allocate<ushort>(histogramImageXySize);
        Span<ushort> histogramSymbols = histogramSymbolsBuffer.GetSpan();

        if (useCache)
        {
            if (cacheBits == 0)
            {
                cacheBits = WebpConstants.MaxColorCacheBits;
            }
        }
        else
        {
            cacheBits = 0;
        }

        // Calculate backward references from BGRA image.
        this.HashChain.Fill(bgra, this.quality, width, height, lowEffort);

        // The histogram image has its own hash chain, so the hash chain of the image stays valid for the next settings.
        int histogramWidth = LosslessUtils.SubSampleSize(width, this.HistoBits);
        int histogramHeight = LosslessUtils.SubSampleSize(height, this.HistoBits);
        using Vp8LHashChain histogramHashChain = new(this.memoryAllocator, histogramWidth, histogramHeight);

        // Several results are compared when there are several settings, or when a setting also tries no color cache.
        bool multipleResults = config.SubConfigs.Count > 1 || config.SubConfigs[0].DoNotCache;
        Vp8LBitWriter bitWriterBest = multipleResults ? this.bitWriter.Clone() : this.bitWriter;
        (ulong Bits, int Used, int Cur) bwInit = this.bitWriter.Position;

        // With several results, the two writers are different objects. The encoder disposes its current writer, so the second writer is
        // released here when an encode throws.
        try
        {
            bool isFirstIteration = true;
            foreach (CrunchSubConfiguration subConfig in config.SubConfigs)
            {
                // Each setting starts from the same maximum cache size. Slot 0 gets the references with the best color cache, and slot 1 the
                // references without a color cache.
                BackwardReferenceEncoder.GetBackwardReferences(
                    width,
                    height,
                    bgra,
                    this.quality,
                    subConfig.Lz77,
                    cacheBits,
                    subConfig.DoNotCache,
                    this.memoryAllocator,
                    this.HashChain,
                    this.Refs,
                    out int cacheBitsBest);

                for (int iCache = 0; iCache < (subConfig.DoNotCache ? 2 : 1); iCache++)
                {
                    // When the best cache size is 0, the first pass already encoded the references without a color cache.
                    if (iCache == 1 && cacheBitsBest == 0)
                    {
                        break;
                    }

                    int cacheBitsTmp = iCache == 0 ? cacheBitsBest : 0;
                    Vp8LBackwardReferences refsBest = this.Refs[iCache];

                    this.bitWriter.Reset(bwInit);
                    using OwnedVp8LHistogram tmpHisto = OwnedVp8LHistogram.Create(this.memoryAllocator, cacheBitsTmp);
                    using Vp8LHistogramSet histogramImage = new(this.memoryAllocator, histogramImageXySize, cacheBitsTmp, AllocationOptions.None, false);

                    // Build histogram image and symbols from backward references.
                    HistogramEncoder.GetHistoImageSymbols(
                        this.memoryAllocator,
                        width,
                        height,
                        refsBest,
                        this.quality,
                        this.HistoBits,
                        cacheBitsTmp,
                        histogramImage,
                        tmpHisto,
                        histogramSymbols);

                    // Create Huffman bit lengths and codes for each histogram image.
                    // The histogram image is written while these codes are in use. The sub-image encode creates its own code set.
                    int histogramImageSize = histogramImage.Count;
                    int codeCount = 5 * histogramImageSize;
                    using IMemoryOwner<int> codeOffsetsBuffer = this.memoryAllocator.Allocate<int>(codeCount + 1);
                    Span<int> codeOffsets = codeOffsetsBuffer.GetSpan()[..(codeCount + 1)];
                    int symbolCount = GetHuffmanCodeOffsets(histogramImage, codeOffsets, out int maxNumSymbols);

                    // The tree creation leaves the code length of an unused symbol unchanged, so the code lengths start at zero.
                    // No clear for the codes: the tree creation writes the code of each symbol.
                    using IMemoryOwner<byte> codeLengthsBuffer = this.memoryAllocator.Allocate<byte>(symbolCount, AllocationOptions.Clean);
                    using IMemoryOwner<short> codesBuffer = this.memoryAllocator.Allocate<short>(symbolCount);
                    Span<byte> codeLengths = codeLengthsBuffer.GetSpan()[..symbolCount];
                    Span<short> codes = codesBuffer.GetSpan()[..symbolCount];

                    // The tree creation scratch serves the image codes and the code length codes. A code never has more tokens than symbols.
                    // No clear: the tree creation clears the RLE flags it uses and writes each tree node and token before it reads it.
                    using IMemoryOwner<bool> bufRleBuffer = this.memoryAllocator.Allocate<bool>(maxNumSymbols);
                    using IMemoryOwner<HuffmanTree> huffTreeBuffer = this.memoryAllocator.Allocate<HuffmanTree>(3 * maxNumSymbols);
                    using IMemoryOwner<HuffmanTreeToken> tokensBuffer = this.memoryAllocator.Allocate<HuffmanTreeToken>(maxNumSymbols);
                    Span<bool> bufRle = bufRleBuffer.GetSpan();
                    Span<HuffmanTree> huffTree = huffTreeBuffer.GetSpan();
                    Span<HuffmanTreeToken> tokens = tokensBuffer.GetSpan();

                    GetHuffBitLengthsAndCodes(histogramImage, codeOffsets, codeLengths, codes, bufRle, huffTree);

                    // Color Cache parameters.
                    if (cacheBitsTmp > 0)
                    {
                        this.bitWriter.PutBits(1, 1);
                        this.bitWriter.PutBits((uint)cacheBitsTmp, 4);
                    }
                    else
                    {
                        this.bitWriter.PutBits(0, 1);
                    }

                    // Huffman image + meta huffman.
                    bool writeHistogramImage = histogramImageSize > 1;
                    this.bitWriter.PutBits((uint)(writeHistogramImage ? 1 : 0), 1);
                    if (writeHistogramImage)
                    {
                        using Buffer2D<uint> histogramBgra = this.memoryAllocator.Allocate2D<uint>(histogramWidth, histogramHeight);
                        int maxIndex = 0;
                        for (int y = 0; y < histogramHeight; y++)
                        {
                            Span<uint> histogramRow = histogramBgra.DangerousGetRowSpan(y);
                            ReadOnlySpan<ushort> symbolRow = histogramSymbols.Slice(y * histogramWidth, histogramWidth);
                            for (int x = 0; x < histogramWidth; x++)
                            {
                                int symbolIndex = symbolRow[x] & 0xffff;
                                histogramRow[x] = (uint)(symbolIndex << 8);
                                if (symbolIndex >= maxIndex)
                                {
                                    maxIndex = symbolIndex + 1;
                                }
                            }
                        }

                        histogramImageSize = maxIndex;

                        this.bitWriter.PutBits((uint)(this.HistoBits - 2), 3);
                        this.EncodeImageNoHuffman(
                            histogramBgra,
                            histogramHashChain,
                            this.Refs.AsSpan(2, 2),
                            histogramWidth,
                            histogramHeight,
                            this.quality,
                            lowEffort);
                    }

                    // Store Huffman codes.
                    for (int i = 0; i < 5 * histogramImageSize; i++)
                    {
                        int start = codeOffsets[i];
                        int length = codeOffsets[i + 1] - start;
                        Span<byte> codeLengthsOfCode = codeLengths.Slice(start, length);
                        this.StoreHuffmanCode(huffTree, bufRle, tokens, codeLengthsOfCode);
                        ClearHuffmanTreeIfOnlyOneSymbol(codeLengthsOfCode, codes.Slice(start, length));
                    }

                    // Store actual literals.
                    this.StoreImageToBitMask(width, this.HistoBits, refsBest, histogramSymbols, codeOffsets, codeLengths, codes);

                    // Keep track of the smallest image so far.
                    if (isFirstIteration || (bitWriterBest != null && this.bitWriter.NumBytes < bitWriterBest.NumBytes))
                    {
                        (bitWriterBest, this.bitWriter) = (this.bitWriter, bitWriterBest);
                    }

                    isFirstIteration = false;
                }
            }
        }
        catch
        {
            if (multipleResults)
            {
                bitWriterBest.Dispose();
            }

            throw;
        }

        if (multipleResults)
        {
            // The writers are different objects here. Release the writer that does not hold the best result.
            this.bitWriter.Dispose();
        }

        this.bitWriter = bitWriterBest;
    }

    /// <summary>
    /// Writes the palette to the bitstream as a sub-image of the differences between consecutive palette entries.
    /// </summary>
    /// <param name="lowEffort">Whether to use the fast, low effort search.</param>
    private void EncodePalette(bool lowEffort)
    {
        // The differences of up to 256 colors take 1 KB, so they come from the allocator. The clear keeps the entries after the palette at zero.
        using IMemoryOwner<uint> tmpPaletteBuffer = this.memoryAllocator.Allocate<uint>(WebpConstants.MaxPaletteSize, AllocationOptions.Clean);
        Span<uint> tmpPalette = tmpPaletteBuffer.GetSpan();
        int paletteSize = this.PaletteSize;
        Span<uint> palette = this.Palette.Memory.Span;
        this.bitWriter.PutBits(WebpConstants.TransformPresent, 1);
        this.bitWriter.PutBits((uint)Vp8LTransformType.ColorIndexingTransform, 2);
        this.bitWriter.PutBits((uint)paletteSize - 1, 8);
        for (int i = paletteSize - 1; i >= 1; i--)
        {
            tmpPalette[i] = LosslessUtils.SubPixels(palette[i], palette[i - 1]);
        }

        tmpPalette[0] = palette[0];

        // The palette sub-image is one row of paletteSize pixels, encoded with quality 20. The plane wraps the pooled row.
        using Buffer2D<uint> paletteImage = Buffer2D<uint>.WrapMemory(tmpPaletteBuffer.Memory[..paletteSize], paletteSize, 1);
        this.EncodeImageNoHuffman(paletteImage, this.HashChain, this.Refs.AsSpan(0, 2), paletteSize, 1, 20, lowEffort);
    }

    /// <summary>
    /// Applies the subtract green transformation to the pixel data of the image.
    /// </summary>
    private void ApplySubtractGreen()
    {
        this.bitWriter.PutBits(WebpConstants.TransformPresent, 1);
        this.bitWriter.PutBits((uint)Vp8LTransformType.SubtractGreen, 2);

        // The transform changes each pixel on its own, so each buffer of the plane is one call. The plane has the image size.
        MemoryGroup<uint> group = this.EncodedData.FastMemoryGroup;
        for (int i = 0; i < group.Count; i++)
        {
            LosslessUtils.SubtractGreenFromBlueAndRed(group[i].Span);
        }
    }

    /// <summary>
    /// Applies the predictor transform to the pixel data and writes the transform with its predictor image to the bitstream.
    /// Near lossless quantization of the residuals is disabled when a palette is used.
    /// </summary>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="lowEffort">Whether to use one fixed predictor for all tiles.</param>
    private void ApplyPredictFilter(int width, int height, bool lowEffort)
    {
        // We disable near-lossless quantization if palette is used.
        int nearLosslessStrength = this.UsePalette ? 100 : this.nearLosslessQuality;
        int predBits = this.TransformBits;
        int transformWidth = LosslessUtils.SubSampleSize(width, predBits);
        int transformHeight = LosslessUtils.SubSampleSize(height, predBits);
        this.SetTransformImageSize(transformWidth, transformHeight);

        // Three groups of alpha, red, green and blue histograms: the accumulated counts, which start at zero, the counts of the current mode
        // and the counts of the best mode.
        using IMemoryOwner<int> histogramsBuffer = this.memoryAllocator.Allocate<int>(3 * PredictorEncoder.HistogramGroupSize, AllocationOptions.Clean);

        PredictorEncoder.ResidualImage(
            width,
            height,
            predBits,
            this.EncodedData,
            this.BgraScratch.GetSpan(),
            this.TransformData,
            histogramsBuffer.GetSpan(),
            this.nearLossless,
            nearLosslessStrength,
            this.transparentColorMode,
            this.UseSubtractGreenTransform,
            lowEffort);

        this.bitWriter.PutBits(WebpConstants.TransformPresent, 1);
        this.bitWriter.PutBits((uint)Vp8LTransformType.PredictorTransform, 2);
        this.bitWriter.PutBits((uint)(predBits - 2), 3);

        this.EncodeImageNoHuffman(
            this.TransformData,
            this.HashChain,
            this.Refs.AsSpan(0, 2),
            transformWidth,
            transformHeight,
            this.quality,
            lowEffort);
    }

    /// <summary>
    /// Applies the color transform to the pixel data and writes the transform with its multiplier image to the bitstream.
    /// </summary>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="lowEffort">Whether to use the fast, low effort search for the multiplier image.</param>
    private void ApplyCrossColorFilter(int width, int height, bool lowEffort)
    {
        int colorTransformBits = this.TransformBits;
        int transformWidth = LosslessUtils.SubSampleSize(width, colorTransformBits);
        int transformHeight = LosslessUtils.SubSampleSize(height, colorTransformBits);
        this.SetTransformImageSize(transformWidth, transformHeight);

        // The accumulated red and blue histograms, which start at zero, and the histogram of the tile that is evaluated.
        using IMemoryOwner<int> histogramsBuffer = this.memoryAllocator.Allocate<int>(3 * 256, AllocationOptions.Clean);

        PredictorEncoder.ColorSpaceTransform(
            this.memoryAllocator,
            width,
            height,
            colorTransformBits,
            this.quality,
            this.EncodedData,
            this.TransformData,
            histogramsBuffer.GetSpan());

        this.bitWriter.PutBits(WebpConstants.TransformPresent, 1);
        this.bitWriter.PutBits((uint)Vp8LTransformType.CrossColorTransform, 2);
        this.bitWriter.PutBits((uint)(colorTransformBits - 2), 3);

        this.EncodeImageNoHuffman(
            this.TransformData,
            this.HashChain,
            this.Refs.AsSpan(0, 2),
            transformWidth,
            transformHeight,
            this.quality,
            lowEffort);
    }

    /// <summary>
    /// Encodes a sub-image, such as a transform image or the entropy image, with one set of Huffman codes, no color cache and no entropy image.
    /// </summary>
    /// <param name="bgra">The pixels of the sub-image.</param>
    /// <param name="hashChain">The hash chain to fill for the sub-image.</param>
    /// <param name="refs">Two backward reference buffers. Slot 0 gets the references of the sub-image.</param>
    /// <param name="width">The sub-image width.</param>
    /// <param name="height">The sub-image height.</param>
    /// <param name="quality">The encoding quality, from 0 to 100.</param>
    /// <param name="lowEffort">Whether to use the fast, low effort search.</param>
    private void EncodeImageNoHuffman(
        Buffer2D<uint> bgra,
        Vp8LHashChain hashChain,
        Span<Vp8LBackwardReferences> refs,
        int width,
        int height,
        uint quality,
        bool lowEffort)
    {
        int cacheBits = 0;
        ReadOnlySpan<ushort> histogramSymbols = [0]; // Only one tree, one symbol.

        // Calculate backward references from the image pixels.
        hashChain.Fill(bgra, quality, width, height, lowEffort);

        BackwardReferenceEncoder.GetBackwardReferences(
            width,
            height,
            bgra,
            quality,
            (int)Vp8LLz77Type.Lz77Standard | (int)Vp8LLz77Type.Lz77Rle,
            cacheBits,
            false,
            this.memoryAllocator,
            hashChain,
            refs,
            out cacheBits);

        // Build histogram image and symbols from backward references.
        using Vp8LHistogramSet histogramImage = new(this.memoryAllocator, refs[0], 1, cacheBits);

        // Create Huffman bit lengths and codes for each histogram image. The sub-image has its own codes, so the histogram image can be
        // written while the codes of the main image are in use.
        int codeCount = 5 * histogramImage.Count;
        using IMemoryOwner<int> codeOffsetsBuffer = this.memoryAllocator.Allocate<int>(codeCount + 1);
        Span<int> codeOffsets = codeOffsetsBuffer.GetSpan()[..(codeCount + 1)];
        int symbolCount = GetHuffmanCodeOffsets(histogramImage, codeOffsets, out int maxNumSymbols);

        // The tree creation leaves the code length of an unused symbol unchanged, so the code lengths start at zero.
        // No clear for the codes: the tree creation writes the code of each symbol.
        using IMemoryOwner<byte> codeLengthsBuffer = this.memoryAllocator.Allocate<byte>(symbolCount, AllocationOptions.Clean);
        using IMemoryOwner<short> codesBuffer = this.memoryAllocator.Allocate<short>(symbolCount);
        Span<byte> codeLengths = codeLengthsBuffer.GetSpan()[..symbolCount];
        Span<short> codes = codesBuffer.GetSpan()[..symbolCount];

        // The tree creation scratch serves the image codes and the code length codes. A code never has more tokens than symbols.
        // No clear: the tree creation clears the RLE flags it uses and writes each tree node and token before it reads it.
        using IMemoryOwner<bool> bufRleBuffer = this.memoryAllocator.Allocate<bool>(maxNumSymbols);
        using IMemoryOwner<HuffmanTree> huffTreeBuffer = this.memoryAllocator.Allocate<HuffmanTree>(3 * maxNumSymbols);
        using IMemoryOwner<HuffmanTreeToken> tokensBuffer = this.memoryAllocator.Allocate<HuffmanTreeToken>(maxNumSymbols);
        Span<bool> bufRle = bufRleBuffer.GetSpan();
        Span<HuffmanTree> huffTree = huffTreeBuffer.GetSpan();
        Span<HuffmanTreeToken> tokens = tokensBuffer.GetSpan();

        GetHuffBitLengthsAndCodes(histogramImage, codeOffsets, codeLengths, codes, bufRle, huffTree);

        // No color cache, no Huffman image.
        this.bitWriter.PutBits(0, 1);

        // Store Huffman codes.
        for (int i = 0; i < codeCount; i++)
        {
            int start = codeOffsets[i];
            int length = codeOffsets[i + 1] - start;
            Span<byte> codeLengthsOfCode = codeLengths.Slice(start, length);
            this.StoreHuffmanCode(huffTree, bufRle, tokens, codeLengthsOfCode);
            ClearHuffmanTreeIfOnlyOneSymbol(codeLengthsOfCode, codes.Slice(start, length));
        }

        // Store actual literals.
        this.StoreImageToBitMask(width, 0, refs[0], histogramSymbols, codeOffsets, codeLengths, codes);
    }

    /// <summary>
    /// Writes one Huffman code to the bitstream. A code with at most two used symbols, each less than 256, uses the simple code form.
    /// Other codes use the normal code form.
    /// </summary>
    /// <param name="huffTree">A scratch buffer for the tree nodes of the code length code, with at least 57 entries.</param>
    /// <param name="bufRle">A scratch buffer for the RLE flags of the code length code, with at least 19 entries.</param>
    /// <param name="tokens">A scratch buffer for the code length tokens, with at least one entry for each symbol of the code.</param>
    /// <param name="codeLengths">The code lengths of the Huffman code to write. The decoder makes the codes from the code lengths.</param>
    private void StoreHuffmanCode(Span<HuffmanTree> huffTree, Span<bool> bufRle, Span<HuffmanTreeToken> tokens, ReadOnlySpan<byte> codeLengths)
    {
        // The first two used symbols. The simple code form needs only those. A new local is zero.
        int count = 0;
        InlineArray2<int> symbolsBuffer = default;
        Span<int> symbols = symbolsBuffer;
        const int maxBits = 8;
        const int maxSymbol = 1 << maxBits;

        // Check whether it's a small tree.
        for (int i = 0; i < codeLengths.Length && count < 3; i++)
        {
            if (codeLengths[i] != 0)
            {
                if (count < 2)
                {
                    symbols[count] = i;
                }

                count++;
            }
        }

        if (count == 0)
        {
            // Emit minimal tree for empty cases.
            // bits: small tree marker: 1, count-1: 0, large 8-bit code: 0, code: 0
            this.bitWriter.PutBits(0x01, 4);
        }
        else if (count <= 2 && symbols[0] < maxSymbol && symbols[1] < maxSymbol)
        {
            this.bitWriter.PutBits(1, 1);  // Small tree marker to encode 1 or 2 symbols.
            this.bitWriter.PutBits((uint)(count - 1), 1);
            if (symbols[0] <= 1)
            {
                this.bitWriter.PutBits(0, 1);  // Code bit for small (1 bit) symbol value.
                this.bitWriter.PutBits((uint)symbols[0], 1);
            }
            else
            {
                this.bitWriter.PutBits(1, 1);
                this.bitWriter.PutBits((uint)symbols[0], 8);
            }

            if (count == 2)
            {
                this.bitWriter.PutBits((uint)symbols[1], 8);
            }
        }
        else
        {
            this.StoreFullHuffmanCode(huffTree, bufRle, tokens, codeLengths);
        }
    }

    /// <summary>
    /// Writes one Huffman code in the normal code form. The code lengths become tokens, and the tokens are coded with a code length code.
    /// When the trailing zero tokens cost more than 12 bits, the method writes the token count and omits them.
    /// </summary>
    /// <param name="huffTree">A scratch buffer for the tree nodes of the code length code, with at least 57 entries.</param>
    /// <param name="bufRle">A scratch buffer for the RLE flags of the code length code, with at least 19 entries.</param>
    /// <param name="tokens">A scratch buffer for the code length tokens, with at least one entry for each symbol of the code.</param>
    /// <param name="codeLengths">The code lengths of the Huffman code to write.</param>
    private void StoreFullHuffmanCode(Span<HuffmanTree> huffTree, Span<bool> bufRle, Span<HuffmanTreeToken> tokens, ReadOnlySpan<byte> codeLengths)
    {
        // The scratch arrays are reused for each code. The tree creation reads zero code lengths for unused symbols,
        // and the histogram counts from zero, so both are cleared first. The tree creation clears the RLE flags and writes all codes.
        int i;
        byte[] codeLengthBitDepth = this.codeLengthBitDepth;
        uint[] histogram = this.codeLengthHistogram;
        Array.Clear(codeLengthBitDepth);
        Array.Clear(histogram);
        short[] codeLengthBitDepthSymbols = this.codeLengthBitDepthSymbols;

        this.bitWriter.PutBits(0, 1);
        int numTokens = HuffmanUtils.CreateCompressedHuffmanTree(codeLengths, tokens);
        for (i = 0; i < numTokens; i++)
        {
            histogram[tokens[i].Code]++;
        }

        HuffmanUtils.CreateHuffmanTree(histogram, 7, bufRle, huffTree, codeLengthBitDepth, codeLengthBitDepthSymbols);
        this.StoreHuffmanTreeOfHuffmanTreeToBitMask(codeLengthBitDepth);
        ClearHuffmanTreeIfOnlyOneSymbol(codeLengthBitDepth, codeLengthBitDepthSymbols);

        int trailingZeroBits = 0;
        int trimmedLength = numTokens;
        i = numTokens;
        while (i-- > 0)
        {
            int ix = tokens[i].Code;
            if (ix is 0 or 17 or 18)
            {
                trimmedLength--;   // Discount trailing zeros.
                trailingZeroBits += codeLengthBitDepth[ix];
                if (ix == 17)
                {
                    trailingZeroBits += 3;
                }
                else if (ix == 18)
                {
                    trailingZeroBits += 7;
                }
            }
            else
            {
                break;
            }
        }

        bool writeTrimmedLength = trimmedLength > 1 && trailingZeroBits > 12;
        int length = writeTrimmedLength ? trimmedLength : numTokens;
        this.bitWriter.PutBits((uint)(writeTrimmedLength ? 1 : 0), 1);
        if (writeTrimmedLength)
        {
            if (trimmedLength == 2)
            {
                this.bitWriter.PutBits(0, 3 + 2); // nbitpairs=1, trimmedLength=2
            }
            else
            {
                int nBits = BitOperations.Log2((uint)trimmedLength - 2);
                int nBitPairs = (int)(((uint)nBits / 2) + 1);
                this.bitWriter.PutBits((uint)nBitPairs - 1, 3);
                this.bitWriter.PutBits((uint)trimmedLength - 2, nBitPairs * 2);
            }
        }

        this.StoreHuffmanTreeToBitMask(tokens, length, codeLengthBitDepth, codeLengthBitDepthSymbols);
    }

    /// <summary>
    /// Writes the code length tokens with the code length code. Codes 16, 17 and 18 are followed by 2, 3 and 7 extra bits.
    /// </summary>
    /// <param name="tokens">The code length tokens.</param>
    /// <param name="numTokens">The number of tokens to write.</param>
    /// <param name="codeLengths">The code lengths of the code length code.</param>
    /// <param name="codes">The bit-reversed codes of the code length code.</param>
    private void StoreHuffmanTreeToBitMask(ReadOnlySpan<HuffmanTreeToken> tokens, int numTokens, ReadOnlySpan<byte> codeLengths, ReadOnlySpan<short> codes)
    {
        for (int i = 0; i < numTokens; i++)
        {
            int ix = tokens[i].Code;
            int extraBits = tokens[i].ExtraBits;
            this.bitWriter.PutBits((uint)codes[ix], codeLengths[ix]);
            switch (ix)
            {
                case 16:
                    this.bitWriter.PutBits((uint)extraBits, 2);
                    break;
                case 17:
                    this.bitWriter.PutBits((uint)extraBits, 3);
                    break;
                case 18:
                    this.bitWriter.PutBits((uint)extraBits, 7);
                    break;
            }
        }
    }

    /// <summary>
    /// Writes the code lengths of the code length code in <see cref="StorageOrder"/>, with 3 bits each. Trailing zero lengths are omitted,
    /// but at least 4 lengths are written.
    /// </summary>
    /// <param name="codeLengthBitDepth">The code lengths of the code length code.</param>
    private void StoreHuffmanTreeOfHuffmanTreeToBitMask(byte[] codeLengthBitDepth)
    {
        // Throw away trailing zeros:
        int codesToStore = WebpConstants.CodeLengthCodes;
        for (; codesToStore > 4; codesToStore--)
        {
            if (codeLengthBitDepth[StorageOrder[codesToStore - 1]] != 0)
            {
                break;
            }
        }

        this.bitWriter.PutBits((uint)codesToStore - 4, 4);
        for (int i = 0; i < codesToStore; i++)
        {
            this.bitWriter.PutBits(codeLengthBitDepth[StorageOrder[i]], 3);
        }
    }

    /// <summary>
    /// Writes the backward references with the Huffman codes of the tile of each token.
    /// </summary>
    /// <param name="width">The image width.</param>
    /// <param name="histoBits">The log2 of the entropy image tile size. 0 means that the image has one set of Huffman codes.</param>
    /// <param name="backwardRefs">The backward references to write.</param>
    /// <param name="histogramSymbols">The Huffman code set index of each tile.</param>
    /// <param name="codeOffsets">
    /// The first symbol of each Huffman code, five codes for each set: green, red, blue, alpha and distance. The next offset ends the code.
    /// </param>
    /// <param name="codeLengths">The code lengths of all codes.</param>
    /// <param name="codes">The bit-reversed codes of all codes.</param>
    private void StoreImageToBitMask(
        int width,
        int histoBits,
        Vp8LBackwardReferences backwardRefs,
        ReadOnlySpan<ushort> histogramSymbols,
        ReadOnlySpan<int> codeOffsets,
        ReadOnlySpan<byte> codeLengths,
        ReadOnlySpan<short> codes)
    {
        int histoXSize = histoBits > 0 ? LosslessUtils.SubSampleSize(width, histoBits) : 1;
        int tileMask = histoBits == 0 ? 0 : -(1 << histoBits);

        // x and y trace the position in the image.
        int x = 0;
        int y = 0;
        int tileX = x & tileMask;
        int tileY = y & tileMask;
        int histogramIx = histogramSymbols[0];

        // The first symbol of each of the five codes of the current tile. They change only at a tile change, not for each token. A write
        // indexes the spans of all codes at the first symbol of its code plus the symbol.
        int greenStart = codeOffsets[5 * histogramIx];
        int redStart = codeOffsets[(5 * histogramIx) + 1];
        int blueStart = codeOffsets[(5 * histogramIx) + 2];
        int alphaStart = codeOffsets[(5 * histogramIx) + 3];
        int distanceStart = codeOffsets[(5 * histogramIx) + 4];

        int blockCount = backwardRefs.BlockCount;
        for (int block = 0; block < blockCount; block++)
        {
            foreach (PixelOrCopy v in backwardRefs.GetBlock(block))
            {
                if (tileX != (x & tileMask) || tileY != (y & tileMask))
                {
                    tileX = x & tileMask;
                    tileY = y & tileMask;
                    histogramIx = histogramSymbols[((y >> histoBits) * histoXSize) + (x >> histoBits)];
                    greenStart = codeOffsets[5 * histogramIx];
                    redStart = codeOffsets[(5 * histogramIx) + 1];
                    blueStart = codeOffsets[(5 * histogramIx) + 2];
                    alphaStart = codeOffsets[(5 * histogramIx) + 3];
                    distanceStart = codeOffsets[(5 * histogramIx) + 4];
                }

                if (v.IsLiteral())
                {
                    // The stream order is green, red, blue, then alpha. Literal(n) gives blue for 0, green for 1, red for 2 and alpha for 3.
                    this.bitWriter.WriteHuffmanCode(codeLengths, codes, greenStart + v.Literal(1));
                    this.bitWriter.WriteHuffmanCode(codeLengths, codes, redStart + v.Literal(2));
                    this.bitWriter.WriteHuffmanCode(codeLengths, codes, blueStart + v.Literal(0));
                    this.bitWriter.WriteHuffmanCode(codeLengths, codes, alphaStart + v.Literal(3));
                }
                else if (v.IsCacheIdx())
                {
                    int code = (int)v.CacheIdx();
                    int literalIx = 256 + WebpConstants.NumLengthCodes + code;
                    this.bitWriter.WriteHuffmanCode(codeLengths, codes, greenStart + literalIx);
                }
                else
                {
                    int bits = 0;
                    int nBits = 0;
                    int distance = (int)v.Distance();
                    int code = LosslessUtils.PrefixEncode(v.Len, ref nBits, ref bits);
                    this.bitWriter.WriteHuffmanCodeWithExtraBits(codeLengths, codes, greenStart + 256 + code, bits, nBits);

                    // Don't write the distance with the extra bits code since
                    // the distance can be up to 18 bits of extra bits, and the prefix
                    // 15 bits, totaling to 33, and our PutBits only supports up to 32 bits.
                    code = LosslessUtils.PrefixEncode(distance, ref nBits, ref bits);
                    this.bitWriter.WriteHuffmanCode(codeLengths, codes, distanceStart + code);
                    this.bitWriter.PutBits((uint)bits, nBits);
                }

                x += v.Length();
                while (x >= width)
                {
                    x -= width;
                    y++;
                }
            }
        }
    }

    /// <summary>
    /// Analyzes the entropy of the input image to determine which transforms to use during encoding the image.
    /// </summary>
    /// <param name="bgra">The image to analyze as a bgra span.</param>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="usePalette">Indicates whether a palette should be used.</param>
    /// <param name="paletteSize">The palette size.</param>
    /// <param name="transformBits">The transformation bits.</param>
    /// <param name="redAndBlueAlwaysZero">Indicates if red and blue are always zero.</param>
    /// <returns>The entropy mode to use.</returns>
    private EntropyIndex AnalyzeEntropy(
        Buffer2D<uint> bgra,
        int width,
        int height,
        bool usePalette,
        int paletteSize,
        int transformBits,
        out bool redAndBlueAlwaysZero)
    {
        if (usePalette && paletteSize <= 16)
        {
            // In the case of small palettes, we pack 2, 4 or 8 pixels together. In
            // practice, small palettes are better than any other transform.
            redAndBlueAlwaysZero = true;
            return EntropyIndex.Palette;
        }

        using IMemoryOwner<uint> histoBuffer = this.memoryAllocator.Allocate<uint>((int)HistogramIndex.HistoTotal * 256, AllocationOptions.Clean);
        Span<uint> histo = histoBuffer.Memory.Span;

        // The left neighbor of each pixel is the pixel before it at its flat position, also at the start of a row. Each buffer of the
        // plane holds whole rows, so inside a buffer the scan reads the flat run of the buffer. The first row of a buffer reads the last
        // row of the buffer before it, so the two rows go to a scratch run first. The counts do not depend on the order of the pixels.
        // The first pixel differs from itself by zero, so the scan skips it. The pixels of the first row have no top neighbor.
        using IMemoryOwner<uint> seamBuffer = this.memoryAllocator.Allocate<uint>(2 * width);
        Span<uint> seam = seamBuffer.GetSpan()[..(2 * width)];
        MemoryGroup<uint> group = bgra.FastMemoryGroup;
        int rowsPerBuffer = group.BufferLength / width;
        for (int i = 0; i < group.Count; i++)
        {
            Span<uint> rows = group[i].Span;
            int firstRow = i * rowsPerBuffer;
            int rowCount = Math.Min(rowsPerBuffer, height - firstRow);
            if (i == 0)
            {
                CollectEntropyHistograms(rows, 1, width, width, false, histo);
            }
            else
            {
                bgra.DangerousGetRowSpan(firstRow - 1).CopyTo(seam);
                rows[..width].CopyTo(seam[width..]);
                CollectEntropyHistograms(seam, width, 2 * width, width, true, histo);
            }

            CollectEntropyHistograms(rows, width, rowCount * width, width, true, histo);
        }

        // HistoTotal is 13 and NumEntropyIx is 6.
        InlineArray13<double> entropyCompStorage = default;
        InlineArray6<double> entropyStorage = default;
        Span<double> entropyComp = entropyCompStorage;
        Span<double> entropy = entropyStorage;
        int lastModeToAnalyze = usePalette ? (int)EntropyIndex.Palette : (int)EntropyIndex.SpatialSubGreen;

        // Let's add one zero to the predicted histograms. The zeros are removed
        // too efficiently by the pixDiff == 0 comparison, at least one of the
        // zeros is likely to exist.
        histo[(int)HistogramIndex.HistoRedPredSubGreen * 256]++;
        histo[(int)HistogramIndex.HistoBluePredSubGreen * 256]++;
        histo[(int)HistogramIndex.HistoRedPred * 256]++;
        histo[(int)HistogramIndex.HistoGreenPred * 256]++;
        histo[(int)HistogramIndex.HistoBluePred * 256]++;
        histo[(int)HistogramIndex.HistoAlphaPred * 256]++;

        // The entropy method sets its own start state for each histogram.
        Vp8LBitEntropy bitEntropy = default;
        for (int j = 0; j < (int)HistogramIndex.HistoTotal; j++)
        {
            Span<uint> curHisto = histo.Slice(j * 256, 256);
            bitEntropy.BitsEntropyUnrefined(curHisto, 256);
            entropyComp[j] = bitEntropy.BitsEntropyRefine();
        }

        entropy[(int)EntropyIndex.Direct] =
            entropyComp[(int)HistogramIndex.HistoAlpha] +
            entropyComp[(int)HistogramIndex.HistoRed] +
            entropyComp[(int)HistogramIndex.HistoGreen] +
            entropyComp[(int)HistogramIndex.HistoBlue];

        entropy[(int)EntropyIndex.Spatial] =
            entropyComp[(int)HistogramIndex.HistoAlphaPred] +
            entropyComp[(int)HistogramIndex.HistoRedPred] +
            entropyComp[(int)HistogramIndex.HistoGreenPred] +
            entropyComp[(int)HistogramIndex.HistoBluePred];

        entropy[(int)EntropyIndex.SubGreen] =
            entropyComp[(int)HistogramIndex.HistoAlpha] +
            entropyComp[(int)HistogramIndex.HistoRedSubGreen] +
            entropyComp[(int)HistogramIndex.HistoGreen] +
            entropyComp[(int)HistogramIndex.HistoBlueSubGreen];

        entropy[(int)EntropyIndex.SpatialSubGreen] =
            entropyComp[(int)HistogramIndex.HistoAlphaPred] +
            entropyComp[(int)HistogramIndex.HistoRedPredSubGreen] +
            entropyComp[(int)HistogramIndex.HistoGreenPred] +
            entropyComp[(int)HistogramIndex.HistoBluePredSubGreen];

        entropy[(int)EntropyIndex.Palette] = entropyComp[(int)HistogramIndex.HistoPalette];

        // When including transforms, there is an overhead in bits from
        // storing them. This overhead is small but matters for small images.
        // For spatial, there are 14 transformations.
        entropy[(int)EntropyIndex.Spatial] +=
            LosslessUtils.SubSampleSize(width, transformBits) *
            LosslessUtils.SubSampleSize(height, transformBits) *
            EntropyEstimates.FastLog2(14);

        // For color transforms: 24 as only 3 channels are considered in a ColorTransformElement.
        entropy[(int)EntropyIndex.SpatialSubGreen] +=
            LosslessUtils.SubSampleSize(width, transformBits) *
            LosslessUtils.SubSampleSize(height, transformBits) *
            EntropyEstimates.FastLog2(24);

        // For palettes, add the cost of storing the palette.
        // We empirically estimate the cost of a compressed entry as 8 bits.
        // The palette is differential-coded when compressed hence a much
        // lower cost than sizeof(uint32_t)*8.
        entropy[(int)EntropyIndex.Palette] += paletteSize * 8;

        EntropyIndex minEntropyIx = EntropyIndex.Direct;
        for (int k = (int)EntropyIndex.Direct + 1; k <= lastModeToAnalyze; k++)
        {
            if (entropy[(int)minEntropyIx] > entropy[k])
            {
                minEntropyIx = (EntropyIndex)k;
            }
        }

        // Let's check if the histogram of the chosen entropy mode has
        // non-zero red and blue values. If all are zero, we can later skip
        // the cross color optimization. The count of value 0 does not matter.
        ReadOnlySpan<byte> histoPairs = RedAndBlueHistogramPairs;
        ReadOnlySpan<uint> redHisto = histo.Slice((256 * histoPairs[2 * (int)minEntropyIx]) + 1, 255);
        ReadOnlySpan<uint> blueHisto = histo.Slice((256 * histoPairs[(2 * (int)minEntropyIx) + 1]) + 1, 255);
        redAndBlueAlwaysZero = !redHisto.ContainsAnyExcept(0u) && !blueHisto.ContainsAnyExcept(0u);

        return minEntropyIx;
    }

    /// <summary>
    /// Adds the pixels of a run to the entropy analysis histograms. A pixel that equals its left neighbor, or its top neighbor when
    /// <paramref name="hasTop"/> is set, is skipped, because backward references code such pixels.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The vector forms hold one ARGB pixel in each 32-bit lane. The difference to the left neighbor subtracts byte by byte, so each
    /// channel wraps mod 256, as in <see cref="LosslessUtils.SubPixels(uint, uint)"/>. The skip test compares whole lanes.
    /// </para>
    /// <para>
    /// The bin increments are scalar, so a vector block stores its pixels, differences and hashes in inline arrays first. A bit mask of the
    /// kept lanes then drives the increments. The bins count each pixel once, in any order, so the vector width does not change the counts.
    /// The single pixel form fills the first entry of each inline array, so all forms share the increments.
    /// </para>
    /// </remarks>
    /// <param name="bgra">The image pixels, without row padding.</param>
    /// <param name="start">The index of the first pixel of the run. It is at least 1.</param>
    /// <param name="end">The index after the last pixel of the run.</param>
    /// <param name="width">The image width.</param>
    /// <param name="hasTop">Whether the pixels of the run have a top neighbor. Then <paramref name="start"/> is at least <paramref name="width"/>.</param>
    /// <param name="histo">The <see cref="HistogramIndex.HistoTotal"/> histograms of 256 counts, at 256 times their index.</param>
    private static void CollectEntropyHistograms(ReadOnlySpan<uint> bgra, int start, int end, int width, bool hasTop, Span<uint> histo)
    {
        // The staging buffers hold one block of the widest vector, 16 lanes.
        InlineArray16<uint> pixelsStorage = default;
        InlineArray16<uint> diffsStorage = default;
        InlineArray16<uint> hashesStorage = default;
        ref uint pixels = ref pixelsStorage[0];
        ref uint diffs = ref diffsStorage[0];
        ref uint hashes = ref hashesStorage[0];

        // Each channel index is less than 256, so each increment stays in its histogram.
        ref uint histoBase = ref MemoryMarshal.GetReference(histo);
        ref uint alpha = ref Unsafe.Add(ref histoBase, (uint)HistogramIndex.HistoAlpha * 256);
        ref uint red = ref Unsafe.Add(ref histoBase, (uint)HistogramIndex.HistoRed * 256);
        ref uint green = ref Unsafe.Add(ref histoBase, (uint)HistogramIndex.HistoGreen * 256);
        ref uint blue = ref Unsafe.Add(ref histoBase, (uint)HistogramIndex.HistoBlue * 256);
        ref uint alphaPred = ref Unsafe.Add(ref histoBase, (uint)HistogramIndex.HistoAlphaPred * 256);
        ref uint redPred = ref Unsafe.Add(ref histoBase, (uint)HistogramIndex.HistoRedPred * 256);
        ref uint greenPred = ref Unsafe.Add(ref histoBase, (uint)HistogramIndex.HistoGreenPred * 256);
        ref uint bluePred = ref Unsafe.Add(ref histoBase, (uint)HistogramIndex.HistoBluePred * 256);
        ref uint redSubGreen = ref Unsafe.Add(ref histoBase, (uint)HistogramIndex.HistoRedSubGreen * 256);
        ref uint blueSubGreen = ref Unsafe.Add(ref histoBase, (uint)HistogramIndex.HistoBlueSubGreen * 256);
        ref uint redPredSubGreen = ref Unsafe.Add(ref histoBase, (uint)HistogramIndex.HistoRedPredSubGreen * 256);
        ref uint bluePredSubGreen = ref Unsafe.Add(ref histoBase, (uint)HistogramIndex.HistoBluePredSubGreen * 256);
        ref uint palette = ref Unsafe.Add(ref histoBase, (uint)HistogramIndex.HistoPalette * 256);

        ref uint bgraBase = ref MemoryMarshal.GetReference(bgra);
        nuint top = (uint)width;
        nuint i = (uint)start;
        nuint n = (uint)end;
        while (i < n)
        {
            // Bit k of keep is set when lane k is not skipped.
            uint keep;
            nuint count;
            if (Vector512.IsHardwareAccelerated && i + (uint)Vector512<uint>.Count <= n)
            {
                Vector512<uint> pix = Vector512.LoadUnsafe(ref bgraBase, i);
                Vector512<uint> diff = (pix.AsByte() - Vector512.LoadUnsafe(ref bgraBase, i - 1).AsByte()).AsUInt32();
                Vector512<uint> skip = Vector512.Equals(diff, Vector512<uint>.Zero);
                if (hasTop)
                {
                    skip |= Vector512.Equals(pix, Vector512.LoadUnsafe(ref bgraBase, i - top));
                }

                keep = ~(uint)skip.ExtractMostSignificantBits() & 0xffffu;
                if (keep != 0)
                {
                    pix.StoreUnsafe(ref pixels);
                    diff.StoreUnsafe(ref diffs);
                    HashPix(pix).StoreUnsafe(ref hashes);
                }

                count = (uint)Vector512<uint>.Count;
            }
            else if (Vector256.IsHardwareAccelerated && i + (uint)Vector256<uint>.Count <= n)
            {
                Vector256<uint> pix = Vector256.LoadUnsafe(ref bgraBase, i);
                Vector256<uint> diff = (pix.AsByte() - Vector256.LoadUnsafe(ref bgraBase, i - 1).AsByte()).AsUInt32();
                Vector256<uint> skip = Vector256.Equals(diff, Vector256<uint>.Zero);
                if (hasTop)
                {
                    skip |= Vector256.Equals(pix, Vector256.LoadUnsafe(ref bgraBase, i - top));
                }

                keep = ~skip.ExtractMostSignificantBits() & 0xffu;
                if (keep != 0)
                {
                    pix.StoreUnsafe(ref pixels);
                    diff.StoreUnsafe(ref diffs);
                    HashPix(pix).StoreUnsafe(ref hashes);
                }

                count = (uint)Vector256<uint>.Count;
            }
            else if (Vector128.IsHardwareAccelerated && i + (uint)Vector128<uint>.Count <= n)
            {
                Vector128<uint> pix = Vector128.LoadUnsafe(ref bgraBase, i);
                Vector128<uint> diff = (pix.AsByte() - Vector128.LoadUnsafe(ref bgraBase, i - 1).AsByte()).AsUInt32();
                Vector128<uint> skip = Vector128.Equals(diff, Vector128<uint>.Zero);
                if (hasTop)
                {
                    skip |= Vector128.Equals(pix, Vector128.LoadUnsafe(ref bgraBase, i - top));
                }

                keep = ~skip.ExtractMostSignificantBits() & 0xfu;
                if (keep != 0)
                {
                    pix.StoreUnsafe(ref pixels);
                    diff.StoreUnsafe(ref diffs);
                    HashPix(pix).StoreUnsafe(ref hashes);
                }

                count = (uint)Vector128<uint>.Count;
            }
            else
            {
                uint pix = Unsafe.Add(ref bgraBase, i);
                uint diff = LosslessUtils.SubPixels(pix, Unsafe.Add(ref bgraBase, i - 1));
                bool skip = diff == 0 || (hasTop && pix == Unsafe.Add(ref bgraBase, i - top));
                keep = skip ? 0u : 1u;
                pixels = pix;
                diffs = diff;
                hashes = HashPix(pix);
                count = 1;
            }

            while (keep != 0)
            {
                nuint k = (uint)BitOperations.TrailingZeroCount(keep);
                keep &= keep - 1;
                uint pix = Unsafe.Add(ref pixels, k);
                uint diff = Unsafe.Add(ref diffs, k);
                PredictorEncoder.UpdateHisto(ref alpha, ref red, ref green, ref blue, pix);
                PredictorEncoder.UpdateHisto(ref alphaPred, ref redPred, ref greenPred, ref bluePred, diff);
                AddSingleSubGreen(pix, ref redSubGreen, ref blueSubGreen);
                AddSingleSubGreen(diff, ref redPredSubGreen, ref bluePredSubGreen);

                // Approximate the palette by the entropy of the multiplicative hash.
                Unsafe.Add(ref palette, Unsafe.Add(ref hashes, k))++;
            }

            i += count;
        }
    }

    /// <summary>
    /// If number of colors in the image is less than or equal to MaxPaletteSize,
    /// creates a palette and returns true, else returns false.
    /// </summary>
    /// <param name="bgra">The image as packed bgra values.</param>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <returns>true, if a palette should be used.</returns>
    private bool AnalyzeAndCreatePalette(Buffer2D<uint> bgra, int width, int height)
    {
        Span<uint> palette = this.Palette.Memory.Span;
        this.PaletteSize = this.GetColorPalette(bgra, palette);
        if (this.PaletteSize > WebpConstants.MaxPaletteSize)
        {
            this.PaletteSize = 0;
            return false;
        }

        Span<uint> paletteSlice = palette[..this.PaletteSize];
        paletteSlice.Sort();

        if (PaletteHasNonMonotonousDeltas(palette, this.PaletteSize))
        {
            GreedyMinimizeDeltas(palette, this.PaletteSize);
        }

        return true;
    }

    /// <summary>
    /// Gets the color palette.
    /// </summary>
    /// <remarks>
    /// The colors go into a hash table with 4 slots for each possible palette entry and linear probing.
    /// A run of equal pixels needs only one table lookup, because the scan skips each pixel that is equal to the pixel before it.
    /// The caller sorts the palette, so the order of the colors here has no effect on the output.
    /// </remarks>
    /// <param name="bgra">The image to get the palette from as packed bgra values, without row padding.</param>
    /// <param name="palette">The span to store the palette into.</param>
    /// <returns>The number of palette entries, or <see cref="WebpConstants.MaxPaletteSize"/> + 1 if the image has more colors.</returns>
    private int GetColorPalette(Buffer2D<uint> bgra, Span<uint> palette)
    {
        const int colorHashSize = WebpConstants.MaxPaletteSize * 4;

        // The hash uses the top 10 bits of the product, which index the 1024 slots: 32 - log2(1024) = 22.
        const int colorHashRightShift = 22;

        // The first half holds the colors. The second half holds 1 for each slot in use, so only that half needs a clear.
        using IMemoryOwner<uint> hashBuffer = this.memoryAllocator.Allocate<uint>(colorHashSize * 2);
        Span<uint> colors = hashBuffer.GetSpan()[..colorHashSize];
        Span<uint> inUse = hashBuffer.GetSpan().Slice(colorHashSize, colorHashSize);
        inUse.Clear();

        int numColors = 0;

        // The scan reads each buffer of the plane as one run. The plane has the image size, and the last pixel of a buffer is the pixel
        // before the first pixel of the next buffer, so the runs give the same scan as one run of the image.
        MemoryGroup<uint> group = bgra.FastMemoryGroup;
        uint lastPix = ~group[0].Span[0]; // Not equal to the first pixel, so the scan adds the first pixel.
        for (int i = 0; i < group.Count; i++)
        {
            ReadOnlySpan<uint> run = group[i].Span;
            int x = 0;
            while (true)
            {
                // Find the next pixel that is not equal to the pixel before it.
                int skip = run[x..].IndexOfAnyExcept(lastPix);
                if (skip < 0)
                {
                    break;
                }

                x += skip;
                lastPix = run[x++];
                int key = ColorCache.HashPix(lastPix, colorHashRightShift);
                while (true)
                {
                    if (inUse[key] == 0)
                    {
                        colors[key] = lastPix;
                        inUse[key] = 1;
                        if (++numColors > WebpConstants.MaxPaletteSize)
                        {
                            // Exact count is not needed, because a palette will not be used then anyway.
                            return WebpConstants.MaxPaletteSize + 1;
                        }

                        break;
                    }

                    if (colors[key] == lastPix)
                    {
                        // The color is already in the table.
                        break;
                    }

                    // Another color uses this slot, so try the next slot.
                    key = (key + 1) & (colorHashSize - 1);
                }
            }
        }

        // Fill the colors into the palette.
        int idx = 0;
        for (int i = 0; i < colorHashSize; i++)
        {
            if (inUse[i] != 0)
            {
                palette[idx++] = colors[i];
            }
        }

        return numColors;
    }

    /// <summary>
    /// Replaces each input pixel with its palette index and packs the indices into the working pixel data.
    /// A palette of at most 2, 4 or 16 colors packs 8, 4 or 2 indices into each pixel. The current width becomes the packed width.
    /// </summary>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    private void MapImageFromPalette(int width, int height)
    {
        // The mapping reads the input pixels and writes the packed indices to the working copy.
        // Thus the working copy needs no copy of the input first.
        Buffer2D<uint> src = this.Bgra;
        Span<uint> palette = this.Palette.GetSpan();
        int paletteSize = this.PaletteSize;
        int xBits;

        // Replace each input pixel by corresponding palette index.
        // This is done line by line.
        if (paletteSize <= 4)
        {
            xBits = paletteSize <= 2 ? 3 : 2;
        }
        else
        {
            xBits = paletteSize <= 16 ? 1 : 0;
        }

        this.CurrentWidth = LosslessUtils.SubSampleSize(width, xBits);
        this.EncodedData = this.GetWorkingCopy(this.CurrentWidth, height);
        this.ApplyPalette(src, this.EncodedData, palette, paletteSize, width, height, xBits);
    }

    /// <summary>
    /// Replaces each pixel with its palette index and packs the indices, 1 &lt;&lt; <paramref name="xBits"/> indices in each pixel.
    /// Each pixel of the source has an entry in the palette.
    /// </summary>
    /// <param name="src">The source pixels.</param>
    /// <param name="dst">The destination pixels. A row has the packed width.</param>
    /// <param name="palette">The palette.</param>
    /// <param name="paletteSize">The number of palette entries.</param>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="xBits">The base 2 logarithm of the number of indices in each packed pixel.</param>
    private void ApplyPalette(
        Buffer2D<uint> src,
        Buffer2D<uint> dst,
        ReadOnlySpan<uint> palette,
        int paletteSize,
        int width,
        int height,
        int xBits)
    {
        using IMemoryOwner<byte> tmpRowBuffer = this.memoryAllocator.Allocate<byte>(width);
        Span<byte> tmpRow = tmpRowBuffer.GetSpan();

        if (paletteSize < ApplyPaletteGreedyMax)
        {
            uint prevPix = palette[0];
            uint prevIdx = 0;
            for (int y = 0; y < height; y++)
            {
                Span<uint> srcRow = src.DangerousGetRowSpan(y);
                for (int x = 0; x < width; x++)
                {
                    uint pix = srcRow[x];
                    if (pix != prevPix)
                    {
                        prevIdx = SearchColorGreedy(palette, pix);
                        prevPix = pix;
                    }

                    tmpRow[x] = (byte)prevIdx;
                }

                LosslessUtils.BundleColorMap(tmpRow, width, xBits, dst.DangerousGetRowSpan(y));
            }
        }
        else
        {
            // No clear: each hash attempt fills the full table first.
            using IMemoryOwner<uint> bufferOwner = this.memoryAllocator.Allocate<uint>(PaletteInvSize);
            Span<uint> buffer = bufferOwner.GetSpan();

            // Try to find a perfect hash function able to go from a color to an index
            // within 1 << PaletteInvSize in order to build a hash map to go from color to index in palette.
            // The hash is chosen once here, so the pixel loop has no switch.
            if (TryCreatePaletteHashTable<PaletteHashGreen>(palette, paletteSize, buffer))
            {
                ApplyPaletteFor<PaletteHashGreen>(width, height, palette, src, dst, tmpRow, buffer, xBits);
            }
            else if (TryCreatePaletteHashTable<PaletteHashRgb>(palette, paletteSize, buffer))
            {
                ApplyPaletteFor<PaletteHashRgb>(width, height, palette, src, dst, tmpRow, buffer, xBits);
            }
            else if (TryCreatePaletteHashTable<PaletteHashRgbMersenne>(palette, paletteSize, buffer))
            {
                ApplyPaletteFor<PaletteHashRgbMersenne>(width, height, palette, src, dst, tmpRow, buffer, xBits);
            }
            else
            {
                // The sorted palette and the map from a sorted entry to its palette index. No clear: the preparation writes each entry.
                using IMemoryOwner<uint> mapBuffer = this.memoryAllocator.Allocate<uint>(2 * paletteSize);
                Span<uint> paletteSorted = mapBuffer.GetSpan()[..paletteSize];
                Span<uint> idxMap = mapBuffer.GetSpan().Slice(paletteSize, paletteSize);
                PrepareMapToPalette(palette, paletteSize, paletteSorted, idxMap);
                ApplyPaletteForWithIdxMap(width, height, palette, src, dst, tmpRow, idxMap, xBits, paletteSorted, paletteSize);
            }
        }
    }

    /// <summary>
    /// Fills a hash table that maps each palette color to its palette index, when the hash maps each color to its own entry.
    /// </summary>
    /// <typeparam name="THash">The hash of the table.</typeparam>
    /// <param name="palette">The palette.</param>
    /// <param name="paletteSize">The number of palette colors.</param>
    /// <param name="buffer">The hash table with <see cref="PaletteInvSize"/> entries. On return, the entries of the palette colors.</param>
    /// <returns><see langword="true"/> if no two colors have the same hash; otherwise, <see langword="false"/>.</returns>
    private static bool TryCreatePaletteHashTable<THash>(ReadOnlySpan<uint> palette, int paletteSize, Span<uint> buffer)
        where THash : struct, IPaletteHashOperator
    {
        // Set each element in buffer to max value.
        buffer.Fill(uint.MaxValue);

        for (int j = 0; j < paletteSize; j++)
        {
            int ind = (int)THash.Hash(palette[j]);
            if (buffer[ind] != uint.MaxValue)
            {
                return false;
            }

            buffer[ind] = (uint)j;
        }

        return true;
    }

    /// <summary>
    /// Maps each pixel to its palette index with a perfect hash table and packs the indices of each row.
    /// </summary>
    /// <typeparam name="THash">The hash that the table uses.</typeparam>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="palette">The palette.</param>
    /// <param name="src">The input pixels.</param>
    /// <param name="dst">Receives the packed indices. A row has the packed width.</param>
    /// <param name="tmpRow">A scratch buffer for the indices of one row.</param>
    /// <param name="buffer">The hash table. Each entry holds the palette index of the color with that hash.</param>
    /// <param name="xBits">The log2 of the number of indices in each packed pixel.</param>
    private static void ApplyPaletteFor<THash>(
        int width,
        int height,
        ReadOnlySpan<uint> palette,
        Buffer2D<uint> src,
        Buffer2D<uint> dst,
        Span<byte> tmpRow,
        ReadOnlySpan<uint> buffer,
        int xBits)
        where THash : struct, IPaletteHashOperator
    {
        uint prevPix = palette[0];
        uint prevIdx = 0;
        for (int y = 0; y < height; y++)
        {
            Span<uint> srcRow = src.DangerousGetRowSpan(y);
            for (int x = 0; x < width; x++)
            {
                uint pix = srcRow[x];
                if (pix != prevPix)
                {
                    prevIdx = buffer[(int)THash.Hash(pix)];
                    prevPix = pix;
                }

                tmpRow[x] = (byte)prevIdx;
            }

            LosslessUtils.BundleColorMap(tmpRow, width, xBits, dst.DangerousGetRowSpan(y));
        }
    }

    /// <summary>
    /// Maps each pixel to its palette index with a binary search in the sorted palette and packs the indices of each row.
    /// </summary>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="palette">The palette.</param>
    /// <param name="src">The input pixels.</param>
    /// <param name="dst">Receives the packed indices. A row has the packed width.</param>
    /// <param name="tmpRow">A scratch buffer for the indices of one row.</param>
    /// <param name="idxMap">The palette index of each entry of the sorted palette.</param>
    /// <param name="xBits">The log2 of the number of indices in each packed pixel.</param>
    /// <param name="paletteSorted">The palette in increasing order.</param>
    /// <param name="paletteSize">The number of palette colors.</param>
    private static void ApplyPaletteForWithIdxMap(
        int width,
        int height,
        ReadOnlySpan<uint> palette,
        Buffer2D<uint> src,
        Buffer2D<uint> dst,
        Span<byte> tmpRow,
        ReadOnlySpan<uint> idxMap,
        int xBits,
        ReadOnlySpan<uint> paletteSorted,
        int paletteSize)
    {
        uint prevPix = palette[0];
        uint prevIdx = 0;
        for (int y = 0; y < height; y++)
        {
            Span<uint> srcRow = src.DangerousGetRowSpan(y);
            for (int x = 0; x < width; x++)
            {
                uint pix = srcRow[x];
                if (pix != prevPix)
                {
                    prevIdx = idxMap[SearchColorNoIdx(paletteSorted, pix, paletteSize)];
                    prevPix = pix;
                }

                tmpRow[x] = (byte)prevIdx;
            }

            LosslessUtils.BundleColorMap(tmpRow, width, xBits, dst.DangerousGetRowSpan(y));
        }
    }

    /// <summary>
    /// Sorts the palette in increasing order and makes the map from each sorted entry to its palette index.
    /// </summary>
    /// <param name="palette">The palette.</param>
    /// <param name="numColors">The number of palette entries.</param>
    /// <param name="sorted">Gets the sorted palette entries. It has <paramref name="numColors"/> entries.</param>
    /// <param name="idxMap">Gets the palette index of each sorted entry.</param>
    private static void PrepareMapToPalette(ReadOnlySpan<uint> palette, int numColors, Span<uint> sorted, Span<uint> idxMap)
    {
        // The palette colors are unique, so the ascending order is the only sorted order of the colors.
        palette[..numColors].CopyTo(sorted);
        sorted[..numColors].Sort();
        for (int i = 0; i < numColors; i++)
        {
            idxMap[SearchColorNoIdx(sorted, palette[i], numColors)] = (uint)i;
        }
    }

    /// <summary>
    /// Finds a color in a sorted palette with a binary search. The palette must contain the color.
    /// </summary>
    /// <param name="sorted">The palette in increasing order.</param>
    /// <param name="color">The color to find.</param>
    /// <param name="hi">The number of palette colors.</param>
    /// <returns>The index of the color in the sorted palette.</returns>
    private static int SearchColorNoIdx(ReadOnlySpan<uint> sorted, uint color, int hi)
    {
        int low = 0;
        if (sorted[low] == color)
        {
            return low;  // loop invariant: sorted[low] != color
        }

        while (true)
        {
            int mid = (low + hi) >> 1;
            if (sorted[mid] == color)
            {
                return mid;
            }

            if (sorted[mid] < color)
            {
                low = mid;
            }
            else
            {
                hi = mid;
            }
        }
    }

    /// <summary>
    /// Sets all code lengths and codes to zero when the code has at most one used symbol. Such a symbol then takes no bits in the coded pixels.
    /// </summary>
    /// <param name="codeLengths">The code lengths of the Huffman code.</param>
    /// <param name="codes">The bit-reversed codes of the Huffman code.</param>
    private static void ClearHuffmanTreeIfOnlyOneSymbol(Span<byte> codeLengths, Span<short> codes)
    {
        // Find the first used symbol, then look for a second one after it. Both searches are vectorized.
        int first = codeLengths.IndexOfAnyExcept((byte)0);
        if (first >= 0 && codeLengths[(first + 1)..].ContainsAnyExcept((byte)0))
        {
            return;
        }

        codeLengths.Clear();
        codes.Clear();
    }

    /// <summary>
    /// The palette has been sorted by alpha. This function checks if the other components of the palette
    /// have a monotonic development with regards to position in the palette.
    /// If all have monotonic development, there is no benefit to re-organize them greedily. A monotonic development
    /// would be spotted in green-only situations (like lossy alpha) or gray-scale images.
    /// </summary>
    /// <param name="palette">The palette.</param>
    /// <param name="numColors">Number of colors in the palette.</param>
    /// <returns>True, if the palette has no monotonous deltas.</returns>
    private static bool PaletteHasNonMonotonousDeltas(ReadOnlySpan<uint> palette, int numColors)
    {
        const uint predict = 0x000000;
        byte signFound = 0x00;
        for (int i = 0; i < numColors; i++)
        {
            uint diff = LosslessUtils.SubPixels(palette[i], predict);
            byte rd = (byte)((diff >> 16) & 0xff);
            byte gd = (byte)((diff >> 8) & 0xff);
            byte bd = (byte)((diff >> 0) & 0xff);
            if (rd != 0x00)
            {
                signFound |= (byte)(rd < 0x80 ? 1 : 2);
            }

            if (gd != 0x00)
            {
                signFound |= (byte)(gd < 0x80 ? 8 : 16);
            }

            if (bd != 0x00)
            {
                signFound |= (byte)(bd < 0x80 ? 64 : 128);
            }
        }

        return (signFound & (signFound << 1)) != 0;  // two consequent signs.
    }

#pragma warning disable CA1517 // False positive: https://github.com/dotnet/sdk/issues/53388
    /// <summary>
    /// Find greedily always the closest color of the predicted color to minimize
    /// deltas in the palette. This reduces storage needs since the palette is stored with delta encoding.
    /// </summary>
    /// <param name="palette">The palette.</param>
    /// <param name="numColors">The number of colors in the palette.</param>
    private static void GreedyMinimizeDeltas(Span<uint> palette, int numColors)
    {
        uint predict = 0x00000000;
        for (int i = 0; i < numColors; i++)
        {
            int bestIdx = i;
            uint bestScore = ~0U;
            for (int k = i; k < numColors; k++)
            {
                uint curScore = PaletteColorDistance(palette[k], predict);
                if (bestScore > curScore)
                {
                    bestScore = curScore;
                    bestIdx = k;
                }
            }

            // Swap color(palette[bestIdx], palette[i]);
            (palette[i], palette[bestIdx]) = (palette[bestIdx], palette[i]);
            predict = palette[i];
        }
    }
#pragma warning restore CA1517

    /// <summary>
    /// Sets the first symbol of each Huffman code of a set of histograms. Each histogram has five codes, in this order: the green and length
    /// prefix code (with the color cache codes), the red code, the blue code, the alpha code and the distance code.
    /// </summary>
    /// <remarks>
    /// The codes are stored one after the other in one code length span and one code span. The next offset ends a code, so the table has one
    /// more entry than codes.
    /// </remarks>
    /// <param name="histograms">The histograms. The literal code of a histogram has the number of literal codes of its palette code bits.</param>
    /// <param name="offsets">Receives the offsets: 5 entries for each histogram, and one more entry with the total number of symbols.</param>
    /// <param name="maxNumSymbols">Receives the largest number of symbols of a code.</param>
    /// <returns>The total number of symbols of all codes.</returns>
    private static int GetHuffmanCodeOffsets(Vp8LHistogramSet histograms, Span<int> offsets, out int maxNumSymbols)
    {
        int total = 0;
        int maxLiteralSymbols = 0;
        for (int i = 0; i < histograms.Count; i++)
        {
            // The literal code size is the only size that changes from one histogram to the next.
            // The red, blue and alpha codes have 256 symbols each, and the distance code 40.
            int literalSymbols = histograms[i].NumCodes();
            Span<int> histogramOffsets = offsets.Slice(5 * i, 5);
            histogramOffsets[0] = total;
            histogramOffsets[1] = total + literalSymbols;
            histogramOffsets[2] = histogramOffsets[1] + WebpConstants.NumLiteralCodes;
            histogramOffsets[3] = histogramOffsets[2] + WebpConstants.NumLiteralCodes;
            histogramOffsets[4] = histogramOffsets[3] + WebpConstants.NumLiteralCodes;
            total = histogramOffsets[4] + WebpConstants.NumDistanceCodes;
            maxLiteralSymbols = Math.Max(maxLiteralSymbols, literalSymbols);
        }

        offsets[5 * histograms.Count] = total;
        maxNumSymbols = Math.Max(maxLiteralSymbols, WebpConstants.NumLiteralCodes);
        return total;
    }

    /// <summary>
    /// Creates the Huffman code lengths and codes of each histogram.
    /// </summary>
    /// <remarks>
    /// The offsets give each code its number of symbols. The code lengths start at zero. The tree creation leaves the code length of an
    /// unused symbol unchanged and writes all codes.
    /// </remarks>
    /// <param name="histogramImage">The histograms. The method changes the counts.</param>
    /// <param name="codeOffsets">The first symbol of each code, 5 codes for each histogram, from <see cref="GetHuffmanCodeOffsets"/>.</param>
    /// <param name="codeLengths">Receives the code lengths of all codes. The values must be zero.</param>
    /// <param name="codes">Receives the bit-reversed codes of all codes.</param>
    /// <param name="bufRle">A scratch buffer with at least one entry for each symbol of the largest code.</param>
    /// <param name="huffTree">A scratch buffer with at least three entries for each symbol of the largest code.</param>
    private static void GetHuffBitLengthsAndCodes(
        Vp8LHistogramSet histogramImage,
        ReadOnlySpan<int> codeOffsets,
        Span<byte> codeLengths,
        Span<short> codes,
        Span<bool> bufRle,
        Span<HuffmanTree> huffTree)
    {
        for (int i = 0; i < histogramImage.Count; i++)
        {
            // Code k of the histogram is the symbols from offsets[k] to offsets[k + 1] of the spans of all codes.
            ReadOnlySpan<int> offsets = codeOffsets.Slice(5 * i, 6);
            Vp8LHistogram histo = histogramImage[i];
            HuffmanUtils.CreateHuffmanTree(histo.Literal, 15, bufRle, huffTree, codeLengths[offsets[0]..offsets[1]], codes[offsets[0]..offsets[1]]);
            HuffmanUtils.CreateHuffmanTree(histo.Red, 15, bufRle, huffTree, codeLengths[offsets[1]..offsets[2]], codes[offsets[1]..offsets[2]]);
            HuffmanUtils.CreateHuffmanTree(histo.Blue, 15, bufRle, huffTree, codeLengths[offsets[2]..offsets[3]], codes[offsets[2]..offsets[3]]);
            HuffmanUtils.CreateHuffmanTree(histo.Alpha, 15, bufRle, huffTree, codeLengths[offsets[3]..offsets[4]], codes[offsets[3]..offsets[4]]);
            HuffmanUtils.CreateHuffmanTree(histo.Distance, 15, bufRle, huffTree, codeLengths[offsets[4]..offsets[5]], codes[offsets[4]..offsets[5]]);
        }
    }

    /// <summary>
    /// Computes a value that is related to the entropy created by the palette entry diff.
    /// </summary>
    /// <param name="col1">First color.</param>
    /// <param name="col2">Second color.</param>
    /// <returns>The color distance.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static uint PaletteColorDistance(uint col1, uint col2)
    {
        uint diff = LosslessUtils.SubPixels(col1, col2);
        const uint moreWeightForRGBThanForAlpha = 9;
        uint score = PaletteComponentDistance((diff >> 0) & 0xff);
        score += PaletteComponentDistance((diff >> 8) & 0xff);
        score += PaletteComponentDistance((diff >> 16) & 0xff);
        score *= moreWeightForRGBThanForAlpha;
        score += PaletteComponentDistance((diff >> 24) & 0xff);

        return score;
    }

    /// <summary>
    /// Gets the base 2 logarithm of the tile size of the entropy image.
    /// </summary>
    /// <param name="method">The encoding method. A slower method gives smaller tiles.</param>
    /// <param name="usePalette">Whether the image uses a palette, which gives larger tiles.</param>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <returns>The number of tile bits, limited so that the entropy image stays small.</returns>
    private static int GetHistoBits(WebpEncodingMethod method, bool usePalette, int width, int height)
    {
        // Make tile size a function of encoding method (Range: 0 to 6).
        int histoBits = (usePalette ? 9 : 7) - (int)method;
        while (true)
        {
            int huffImageSize = LosslessUtils.SubSampleSize(width, histoBits) * LosslessUtils.SubSampleSize(height, histoBits);
            if (huffImageSize <= WebpConstants.MaxHuffImageSize)
            {
                break;
            }

            histoBits++;
        }

        if (histoBits < WebpConstants.MinHuffmanBits)
        {
            return WebpConstants.MinHuffmanBits;
        }
        else if (histoBits > WebpConstants.MaxHuffmanBits)
        {
            return WebpConstants.MaxHuffmanBits;
        }
        else
        {
            return histoBits;
        }
    }

    /// <summary>
    /// Swaps two bit writers.
    /// </summary>
    /// <param name="src">The first bit writer. On return, the second bit writer.</param>
    /// <param name="dst">The second bit writer. On return, the first bit writer.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void BitWriterSwap(ref Vp8LBitWriter src, ref Vp8LBitWriter dst)
        => (dst, src) = (src, dst);

    /// <summary>
    /// Gets the base 2 logarithm of the tile size of the predictor and color transforms.
    /// </summary>
    /// <param name="method">The encoding method. A slower method allows smaller tiles.</param>
    /// <param name="histoBits">The tile bits of the entropy image.</param>
    /// <returns>The number of tile bits of the transforms.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int GetTransformBits(WebpEncodingMethod method, int histoBits)
    {
        int maxTransformBits;
        if ((int)method < 4)
        {
            maxTransformBits = 6;
        }
        else if (method > WebpEncodingMethod.Level4)
        {
            maxTransformBits = 4;
        }
        else
        {
            maxTransformBits = 5;
        }

        return histoBits > maxTransformBits ? maxTransformBits : histoBits;
    }

    /// <summary>
    /// Adds the red and blue channels of a pixel after the subtract green transform to the red and blue histograms.
    /// </summary>
    /// <param name="p">The ARGB pixel.</param>
    /// <param name="r">The first count of the histogram of red minus green, mod 256. It has 256 counts.</param>
    /// <param name="b">The first count of the histogram of blue minus green, mod 256. It has 256 counts.</param>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static void AddSingleSubGreen(uint p, ref uint r, ref uint b)
    {
        // The differences wrap mod 2^32. The mask keeps the low 8 bits, so each index is the channel difference mod 256.
        uint green = p >> 8;
        Unsafe.Add(ref r, ((p >> 16) - green) & 0xff)++;
        Unsafe.Add(ref b, (p - green) & 0xff)++;
    }

    /// <summary>
    /// Finds the index of a color in a palette of at most 4 colors with a linear search. The palette must contain the color.
    /// </summary>
    /// <param name="palette">The palette.</param>
    /// <param name="color">The color to find.</param>
    /// <returns>The palette index. A color that is not one of the first three entries gets index 3.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static uint SearchColorGreedy(ReadOnlySpan<uint> palette, uint color)
    {
        if (color == palette[0])
        {
            return 0;
        }

        if (color == palette[1])
        {
            return 1;
        }

        if (color == palette[2])
        {
            return 2;
        }

        return 3;
    }

    /// <summary>
    /// Hashes a pixel to 8 bits. The entropy of a histogram of these hashes approximates the cost of a palette.
    /// </summary>
    /// <param name="pix">The ARGB pixel.</param>
    /// <returns>The hash, from 0 to 255.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static uint HashPix(uint pix) => (uint)((((long)pix + (pix >> 19)) * 0x39c5fba7L) & 0xffffffffu) >> 24;

    /// <summary>
    /// Hashes four pixels to 8 bits each, as <see cref="HashPix(uint)"/> does.
    /// </summary>
    /// <remarks>
    /// The scalar form keeps the low 32 bits of the product. These bits depend only on the low 32 bits of the factors, so the sum and
    /// the product can wrap in each 32-bit lane, and the lanes give the same hashes.
    /// </remarks>
    /// <param name="pix">The ARGB pixels, one in each lane.</param>
    /// <returns>The hashes, from 0 to 255, one in each lane.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static Vector128<uint> HashPix(Vector128<uint> pix) => ((pix + (pix >>> 19)) * Vector128.Create(0x39c5fba7u)) >>> 24;

    /// <summary>
    /// Hashes eight pixels to 8 bits each, as <see cref="HashPix(uint)"/> does. The lanes wrap as in the 128-bit form.
    /// </summary>
    /// <param name="pix">The ARGB pixels, one in each lane.</param>
    /// <returns>The hashes, from 0 to 255, one in each lane.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static Vector256<uint> HashPix(Vector256<uint> pix) => ((pix + (pix >>> 19)) * Vector256.Create(0x39c5fba7u)) >>> 24;

    /// <summary>
    /// Hashes sixteen pixels to 8 bits each, as <see cref="HashPix(uint)"/> does. The lanes wrap as in the 128-bit form.
    /// </summary>
    /// <param name="pix">The ARGB pixels, one in each lane.</param>
    /// <returns>The hashes, from 0 to 255, one in each lane.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static Vector512<uint> HashPix(Vector512<uint> pix) => ((pix + (pix >>> 19)) * Vector512.Create(0x39c5fba7u)) >>> 24;

    /// <summary>
    /// Gets the distance of a component difference from zero, mod 256.
    /// </summary>
    /// <param name="v">The component difference, from 0 to 255.</param>
    /// <returns>The distance, from 0 to 128.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static uint PaletteComponentDistance(uint v) => (v <= 128) ? v : (256 - v);

    /// <summary>
    /// Makes sure that the scratch buffer of the predictor transform is large enough for the current transforms. The buffer is allocated
    /// again only when it is too small. The current width is set to the image width.
    /// </summary>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    public void AllocateTransformBuffer(int width, int height)
    {
        // The predictor transform owns the layout of its scratch buffer.
        int bgraScratchSize = this.UsePredictorTransform ? PredictorEncoder.GetScratchSize(width) : 0;

        // Keep a buffer that is large enough for this config. The users take only the part that the config needs,
        // so a larger buffer from an earlier config is correct. Replace a buffer only when it is too small.
        if (this.BgraScratch is null || this.BgraScratch.Memory.Length < bgraScratchSize)
        {
            this.BgraScratch?.Dispose();
            this.BgraScratch = this.memoryAllocator.Allocate<uint>(bgraScratchSize);
        }

        this.CurrentWidth = width;
    }

    /// <summary>
    /// Makes sure that <see cref="TransformData"/> has the size of the transform image of the current transform. The transforms read the
    /// plane by rows, so it has the exact size: the palette mapping can make the working image narrower than the input image.
    /// The plane is allocated again only when its size changes.
    /// </summary>
    /// <param name="transformWidth">The width of the transform image.</param>
    /// <param name="transformHeight">The height of the transform image.</param>
    private void SetTransformImageSize(int transformWidth, int transformHeight)
    {
        if (this.TransformData is null || this.TransformData.Width != transformWidth || this.TransformData.Height != transformHeight)
        {
            this.TransformData?.Dispose();
            this.TransformData = this.memoryAllocator.Allocate2D<uint>(transformWidth, transformHeight);
        }
    }

    /// <summary>
    /// Sets the size of the input image. The input plane is allocated again only when its size changes, as for the frames of an animation.
    /// </summary>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    public void SetImageSize(int width, int height)
    {
        if (this.Bgra.Width != width || this.Bgra.Height != height)
        {
            this.Bgra.Dispose();
            this.Bgra = this.memoryAllocator.Allocate2D<uint>(width, height);
        }

        this.EncodedData = this.Bgra;
    }

    /// <summary>
    /// Gets the working copy with a size. The plane is allocated again only when its size changes. No clear: the caller writes each pixel.
    /// </summary>
    /// <param name="width">The width of the working image.</param>
    /// <param name="height">The height of the working image.</param>
    /// <returns>The working copy.</returns>
    private Buffer2D<uint> GetWorkingCopy(int width, int height)
    {
        if (this.workingCopy is null || this.workingCopy.Width != width || this.workingCopy.Height != height)
        {
            this.workingCopy?.Dispose();
            this.workingCopy = this.memoryAllocator.Allocate2D<uint>(width, height);
        }

        return this.workingCopy;
    }

    /// <summary>
    /// Clears the backward references.
    /// </summary>
    public void ClearRefs()
    {
        foreach (Vp8LBackwardReferences refs in this.Refs)
        {
            refs.Clear();
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        this.bitWriter?.Dispose();
        this.Bgra.Dispose();
        this.workingCopy?.Dispose();
        this.BgraScratch?.Dispose();
        this.Palette.Dispose();
        this.TransformData?.Dispose();

        foreach (Vp8LBackwardReferences refs in this.Refs)
        {
            refs.Dispose();
        }

        this.HashChain.Dispose();
    }

    /// <summary>
    /// Hashes a color to its green channel.
    /// </summary>
    private readonly struct PaletteHashGreen : IPaletteHashOperator
    {
        /// <inheritdoc/>
        [MethodImpl(InliningOptions.ShortMethod)]
        public static uint Hash(uint color) => (color >> 8) & 0xff; // Focus on the green color.
    }

    /// <summary>
    /// Hashes the RGB channels of a color with a multiplicative hash.
    /// The hash is the top <see cref="PaletteInvSizeBits"/> bits of the low 32 bits of the product.
    /// </summary>
    private readonly struct PaletteHashRgb : IPaletteHashOperator
    {
        /// <inheritdoc/>
        [MethodImpl(InliningOptions.ShortMethod)]
        public static uint Hash(uint color) => (uint)((color & 0x00ffffffu) * 4222244071ul) >> (32 - PaletteInvSizeBits); // Forget about alpha.
    }

    /// <summary>
    /// Hashes the RGB channels of a color with a second multiplicative hash, with the multiplier 2^31 - 1.
    /// The hash is the top <see cref="PaletteInvSizeBits"/> bits of the low 32 bits of the product.
    /// </summary>
    private readonly struct PaletteHashRgbMersenne : IPaletteHashOperator
    {
        /// <inheritdoc/>
        [MethodImpl(InliningOptions.ShortMethod)]
        public static uint Hash(uint color) => (uint)((color & 0x00ffffffu) * ((1ul << 31) - 1)) >> (32 - PaletteInvSizeBits); // Forget about alpha.
    }
}
