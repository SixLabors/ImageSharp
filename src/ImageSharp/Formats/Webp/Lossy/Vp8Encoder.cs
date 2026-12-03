// Copyright (c) Six Labors.
// Licensed under the Six Labors Split License.
#nullable disable

using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SixLabors.ImageSharp.ColorProfiles;
using SixLabors.ImageSharp.Formats.Webp.BitWriter;
using SixLabors.ImageSharp.Formats.Webp.Chunks;
using SixLabors.ImageSharp.Formats.Webp.ColorConverters;
using SixLabors.ImageSharp.Formats.Webp.Lossless;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.Metadata.Profiles.Icc;
using SixLabors.ImageSharp.Metadata.Profiles.Xmp;
using SixLabors.ImageSharp.PixelFormats;

namespace SixLabors.ImageSharp.Formats.Webp.Lossy;

/// <summary>
/// Encoder for lossy webp images.
/// </summary>
internal class Vp8Encoder : IDisposable
{
    /// <summary>
    /// The <see cref="MemoryAllocator"/> to use for buffer allocations.
    /// </summary>
    private readonly MemoryAllocator memoryAllocator;

    /// <summary>
    /// The scratch copy of the macroblock rows that cross the end of a plane buffer, or null when each plane is one buffer.
    /// The luma rows come first, then the U rows, then the V rows.
    /// </summary>
    private readonly IMemoryOwner<byte> rowsScratch;

    /// <summary>
    /// The global configuration.
    /// </summary>
    private readonly Configuration configuration;

    /// <summary>
    /// The quality, that will be used to encode the image.
    /// </summary>
    private readonly uint quality;

    /// <summary>
    /// Quality/speed trade-off (0=fast, 6=slower-better).
    /// </summary>
    private readonly WebpEncodingMethod method;

    /// <summary>
    /// Number of entropy-analysis passes (in [1..10]).
    /// </summary>
    private readonly int entropyPasses;

    /// <summary>
    /// Specify the strength of the deblocking filter, between 0 (no filtering) and 100 (maximum filtering). A value of 0 will turn off any filtering.
    /// </summary>
    private readonly int filterStrength;

    /// <summary>
    /// The spatial noise shaping. 0=off, 100=maximum.
    /// </summary>
    private readonly int spatialNoiseShaping;

    /// <summary>
    /// A bit writer for writing lossy webp streams.
    /// </summary>
    private Vp8BitWriter bitWriter;

    /// <summary>
    /// Whether to skip metadata during encoding.
    /// </summary>
    private readonly bool skipMetadata;

    /// <summary>
    /// The rate-distortion optimization level of the mode decision. The encoding method selects it.
    /// </summary>
    private readonly Vp8RateDistortionLevel rdOptLevel;

    /// <summary>
    /// The limit for the header bits of the 4x4 modes of one macroblock, in 1/256 bit units. When the first partition is too large,
    /// the encoder halves the limit and repeats the pass. A value of 0 makes the current pass the last pass.
    /// </summary>
    private int maxI4HeaderBits;

    /// <summary>
    /// The top luma samples, 16 for each macroblock column of the constructor size.
    /// </summary>
    private readonly IMemoryOwner<byte> yTop;

    /// <summary>
    /// The top chroma samples, 8 U and 8 V for each macroblock column of the constructor size.
    /// </summary>
    private readonly IMemoryOwner<byte> uvTop;

    /// <summary>
    /// The non-zero patterns, one for each macroblock column of the constructor size plus one for the left context.
    /// </summary>
    private readonly IMemoryOwner<uint> nz;

    /// <summary>
    /// The macroblock infos, one for each macroblock of the constructor size. The current frame uses the first
    /// <see cref="Mbw"/> * <see cref="Mbh"/> values in raster order.
    /// </summary>
    private readonly IMemoryOwner<Vp8MacroBlockInfo> macroBlockInfos;

    /// <summary>
    /// The intra mode predictors with the capacity of the constructor size. <see cref="InitializeFrame"/> sets the part of the current frame.
    /// </summary>
    private readonly IMemoryOwner<byte> preds;

    /// <summary>
    /// The storage of the work sample buffer of the macroblock iterators: 128 rows of <see cref="WebpConstants.Bps"/> samples.
    /// The iterators use the first <see cref="Vp8EncoderIterator.SampleBufferLength"/> samples.
    /// </summary>
    /// <remarks>
    /// The buffer has a fixed size, so the encoder keeps it inline, as it keeps the fixed-size probability and cost tables.
    /// Only the buffers whose size depends on the image come from the memory allocator. The iterators read the buffer about
    /// 100 times for each macroblock. A span over an inline field needs no virtual <c>GetSpan</c> call, as pooled memory does.
    /// Each iterator divides the buffer into its sample buffers and sets the initial values when it is created. The encoder
    /// uses one iterator at a time, so all iterators share the buffer.
    /// </remarks>
    private InlineArray128<InlineArray32<byte>> iteratorSamples;

    /// <summary>
    /// The storage of the coefficient scratch buffer of the macroblock iterators: 18 blocks of 16 coefficients.
    /// The iterators use the first <see cref="Vp8EncoderIterator.CoefficientScratchLength"/> coefficients.
    /// </summary>
    /// <remarks>
    /// The buffer has a fixed size, so the encoder keeps it inline for the same reason as <see cref="iteratorSamples"/>.
    /// Each iterator clears it when it is created.
    /// </remarks>
    private InlineArray18<InlineArray16<short>> iteratorCoefficients;

    /// <summary>
    /// The top chroma diffusion errors, 4 for each macroblock column of the constructor size, or null when the encoder does not diffuse errors.
    /// </summary>
    /// <remarks>
    /// The encoder owns the buffer and disposes it in <see cref="Dispose"/>. Each iterator clears it when it is created.
    /// </remarks>
    private readonly IMemoryOwner<sbyte> topDerr;

    /// <summary>
    /// A value indicating whether the per-frame state holds the results of an encoded frame.
    /// </summary>
    private bool frameEncoded;

    /// <summary>
    /// Global susceptibility.
    /// </summary>
    private int alpha;

    /// <summary>
    /// U/V quantization susceptibility.
    /// </summary>
    private int uvAlpha;

    /// <summary>
    /// A value indicating whether the alpha channel is compressed with the lossless compression.
    /// </summary>
    private readonly bool alphaCompression;

    /// <summary>
    /// The mode for the RGB values of transparent pixels.
    /// </summary>
    private readonly TransparentColorMode transparentColorMode;

    /// <summary>
    /// The token buffer of the single pass loop, or null for the loop that runs a statistics pass and then a coding pass.
    /// </summary>
    private readonly Vp8TokenBuffer tokens;

    /// <summary>
    /// The maximum number of segments.
    /// </summary>
    private const int NumMbSegments = 4;

    /// <summary>
    /// The maximum number of k-means iterations of the segment assignment.
    /// </summary>
    private const int MaxItersKMeans = 6;

    /// <summary>
    /// The quality step limit of the pass search. A step at or below this limit ends the search.
    /// </summary>
    private const float DqLimit = 0.4f;

    /// <summary>
    /// The size limit of the first partition in 1/256 bit units. It is the maximum partition size minus a 2048-byte margin.
    /// </summary>
    private const ulong Partition0SizeLimit = (WebpConstants.Vp8MaxPartition0Size - 2048UL) << 11;

    /// <summary>
    /// The estimated size in bytes of the RIFF header, the chunk header and the VP8 frame header.
    /// </summary>
    private const long HeaderSizeEstimate =
        WebpConstants.RiffHeaderSize + WebpConstants.ChunkHeaderSize + WebpConstants.Vp8FrameHeaderSize;

    /// <summary>
    /// The minimum quality of the pass search.
    /// </summary>
    private const int QMin = 0;

    /// <summary>
    /// The maximum quality of the pass search.
    /// </summary>
    private const int QMax = 100;

    /// <summary>
    /// The minimum number of macroblocks between two probability refreshes in the token loop.
    /// </summary>
    private const int MinRefreshCount = 96;

    /// <summary>
    /// The partition limit in percent. The 4x4 header bit limit is modulated with a quadratic curve of this value.
    /// </summary>
    /// <remarks>
    /// TODO: make the partition limit configurable. The limit is 100 minus the configured partition limit.
    /// </remarks>
    private const int PartitionLimit = 100;

    /// <summary>
    /// Initializes a new instance of the <see cref="Vp8Encoder" /> class.
    /// </summary>
    /// <remarks>
    /// The instance can encode the frames of an animation one after the other. Each frame must fit in the constructor size,
    /// and each frame gives the same output as a new instance for that frame.
    /// </remarks>
    /// <param name="memoryAllocator">The memory allocator.</param>
    /// <param name="configuration">The global configuration.</param>
    /// <param name="width">The width of the input image. No frame is wider.</param>
    /// <param name="height">The height of the input image. No frame is higher.</param>
    /// <param name="quality">The encoding quality.</param>
    /// <param name="skipMetadata">Whether to skip metadata encoding.</param>
    /// <param name="method">Quality/speed trade-off (0=fast, 6=slower-better).</param>
    /// <param name="entropyPasses">Number of entropy-analysis passes (in [1..10]).</param>
    /// <param name="filterStrength">The filter the strength of the deblocking filter, between 0 (no filtering) and 100 (maximum filtering).</param>
    /// <param name="spatialNoiseShaping">The spatial noise shaping. 0=off, 100=maximum.</param>
    /// <param name="alphaCompression">If true, the alpha channel will be compressed with the lossless compression.</param>
    /// <param name="transparentColorMode">The mode for the RGB values of transparent pixels.</param>
    public Vp8Encoder(
        MemoryAllocator memoryAllocator,
        Configuration configuration,
        int width,
        int height,
        uint quality,
        bool skipMetadata,
        WebpEncodingMethod method,
        int entropyPasses,
        int filterStrength,
        int spatialNoiseShaping,
        bool alphaCompression,
        TransparentColorMode transparentColorMode)
    {
        this.memoryAllocator = memoryAllocator;
        this.configuration = configuration;
        this.quality = Math.Min(quality, 100);
        this.skipMetadata = skipMetadata;
        this.method = method;
        this.entropyPasses = Math.Clamp(entropyPasses, 1, 10);
        this.filterStrength = Math.Clamp(filterStrength, 0, 100);
        this.spatialNoiseShaping = Math.Clamp(spatialNoiseShaping, 0, 100);
        this.alphaCompression = alphaCompression;
        this.transparentColorMode = transparentColorMode;
        if (method is WebpEncodingMethod.BestQuality)
        {
            this.rdOptLevel = Vp8RateDistortionLevel.RdOptTrellisAll;
        }
        else if (method >= WebpEncodingMethod.Level5)
        {
            this.rdOptLevel = Vp8RateDistortionLevel.RdOptTrellis;
        }
        else if (method >= WebpEncodingMethod.Level3)
        {
            this.rdOptLevel = Vp8RateDistortionLevel.RdOptBasic;
        }
        else
        {
            this.rdOptLevel = Vp8RateDistortionLevel.RdOptNone;
        }

        // The constructor size is the largest frame size. Each buffer that depends on the frame size gets the capacity of this size,
        // so that all frames of an animation reuse the same buffers.
        int pixelCount = width * height;
        int mbw = (width + 15) >> 4;
        int mbh = (height + 15) >> 4;

        // The planes come from the pool in buffers of whole rows, so a large image causes no unpooled memory. The import reads a
        // macroblock row that crosses a buffer end from a scratch copy: 17 luma rows and 9 rows of each chroma plane.
        int uvWidth = (width + 1) >> 1;
        int uvHeight = (height + 1) >> 1;
        this.Y = this.memoryAllocator.Allocate2D<byte>(width, height);
        this.U = this.memoryAllocator.Allocate2D<byte>(uvWidth, uvHeight);
        this.V = this.memoryAllocator.Allocate2D<byte>(uvWidth, uvHeight);
        if (this.Y.FastMemoryGroup.Count > 1 || this.U.FastMemoryGroup.Count > 1)
        {
            this.rowsScratch = this.memoryAllocator.Allocate<byte>((17 * width) + (2 * 9 * uvWidth));
        }

        // The iterator writes the top samples and clears the non-zero patterns before it reads them, so these buffers need no clear.
        this.yTop = this.memoryAllocator.Allocate<byte>(mbw * 16);
        this.uvTop = this.memoryAllocator.Allocate<byte>(mbw * 16 * 2);
        this.nz = this.memoryAllocator.Allocate<uint>(mbw + 1);

        // InitializeFrame sets the macroblock infos and the predictors of each frame before the first read.
        this.macroBlockInfos = this.memoryAllocator.Allocate<Vp8MacroBlockInfo>(mbw * mbh);
        this.preds = this.memoryAllocator.Allocate<byte>(GetPredsLength(mbw, mbh));

        // Chroma DC error diffusion runs only at quality 98 or lower, or with more than one pass. Above that, the quantizer is fine enough.
        // Without diffusion, TopDerr is empty. The iterator clears the errors before it reads them, so the buffer needs no clear.
        this.topDerr = this.quality <= 98 || this.entropyPasses > 1 ? this.memoryAllocator.Allocate<sbyte>(mbw * 4) : null;

        // The encoding passes set every field of the segment infos and of the filter header that the encoder changes before they read it,
        // so all frames use the same instances, as all passes of one frame do.
        this.SegmentInfos = new Vp8SegmentInfo[4];
        for (int i = 0; i < 4; i++)
        {
            this.SegmentInfos[i] = new Vp8SegmentInfo();
        }

        this.FilterHeader = new Vp8FilterHeader();
        this.Proba = new Vp8EncoderProbabilities();

        // The token loop needs the rate-distortion statistics of the basic or a higher optimization level.
        // The page size of the token buffer does not change the tokens, so the buffer of the constructor size serves all frames.
        if (this.rdOptLevel >= Vp8RateDistortionLevel.RdOptBasic)
        {
            this.tokens = new Vp8TokenBuffer(memoryAllocator, mbw, mbh, this.quality);
        }

        this.InitializeFrame(width, height);
    }

    /// <summary>
    /// Gets the estimated number of bytes for one macroblock, for each range of 16 base quantizer values. The encoder uses it to size the bit writer buffer.
    /// </summary>
    /// <remarks>
    /// The data comes from the static data of the assembly, so the property allocates no memory.
    /// </remarks>
    private static ReadOnlySpan<byte> AverageBytesPerMb => [50, 24, 16, 9, 7, 5, 3, 2];

    /// <summary>
    /// Gets or sets the base quantizer index, from 0 to 127. It is the quantizer of segment 0.
    /// </summary>
    public int BaseQuant { get; set; }

    /// <summary>
    /// Gets the probabilities.
    /// </summary>
    public Vp8EncoderProbabilities Proba { get; }

    /// <summary>
    /// Gets the segment features.
    /// </summary>
    public Vp8EncoderSegmentHeader SegmentHeader { get; private set; }

    /// <summary>
    /// Gets the segment infos.
    /// </summary>
    public Vp8SegmentInfo[] SegmentInfos { get; }

    /// <summary>
    /// Gets the macroblock infos. The current frame uses the first <see cref="Mbw"/> * <see cref="Mbh"/> values in raster order.
    /// </summary>
    public Memory<Vp8MacroBlockInfo> MbInfo => this.macroBlockInfos.Memory;

    /// <summary>
    /// Gets the filter header.
    /// </summary>
    public Vp8FilterHeader FilterHeader { get; }

    /// <summary>
    /// Gets or sets the global susceptibility.
    /// </summary>
    public int Alpha { get; set; }

    /// <summary>
    /// Gets the width of the current frame.
    /// </summary>
    public int Width { get; private set; }

    /// <summary>
    /// Gets the height of the current frame.
    /// </summary>
    public int Height { get; private set; }

    /// <summary>
    /// Gets the stride of the prediction plane of the current frame (=4*mb_w + 1).
    /// </summary>
    public int PredsWidth { get; private set; }

    /// <summary>
    /// Gets the macroblock width of the current frame.
    /// </summary>
    public int Mbw { get; private set; }

    /// <summary>
    /// Gets the macroblock height of the current frame.
    /// </summary>
    public int Mbh { get; private set; }

    /// <summary>
    /// Gets the quantizer index delta of the luma DC coefficients.
    /// </summary>
    public int DqY1Dc { get; private set; }

    /// <summary>
    /// Gets the quantizer index delta of the Y2 AC coefficients.
    /// </summary>
    public int DqY2Ac { get; private set; }

    /// <summary>
    /// Gets the quantizer index delta of the Y2 DC coefficients.
    /// </summary>
    public int DqY2Dc { get; private set; }

    /// <summary>
    /// Gets the quantizer index delta of the chroma AC coefficients. The chroma susceptibility and the spatial noise shaping strength set it.
    /// </summary>
    public int DqUvAc { get; private set; }

    /// <summary>
    /// Gets the quantizer index delta of the chroma DC coefficients. The spatial noise shaping strength sets it.
    /// </summary>
    public int DqUvDc { get; private set; }

    /// <summary>
    /// Gets the luma plane. It has the size of the encoder. A frame uses the first rows and columns.
    /// </summary>
    private Buffer2D<byte> Y { get; }

    /// <summary>
    /// Gets the chroma U plane, with half the size of the luma plane, rounded up.
    /// </summary>
    private Buffer2D<byte> U { get; }

    /// <summary>
    /// Gets the chroma V plane, with half the size of the luma plane, rounded up.
    /// </summary>
    private Buffer2D<byte> V { get; }

    /// <summary>
    /// Gets the top luma samples, 16 for each macroblock column.
    /// </summary>
    public Memory<byte> YTop => this.yTop.Memory;

    /// <summary>
    /// Gets the top u/v samples. U and V are packed into 16 bytes (8 U + 8 V) for each macroblock column.
    /// </summary>
    public Memory<byte> UvTop => this.uvTop.Memory;

    /// <summary>
    /// Gets the non-zero patterns, one for each macroblock column plus one for the left context.
    /// </summary>
    public Memory<uint> Nz => this.nz.Memory;

    /// <summary>
    /// Gets the prediction modes. The current frame uses (4*mbw+1) * (4*mbh+1) modes and the entries after them.
    /// </summary>
    public Memory<byte> Preds => this.preds.Memory;

    /// <summary>
    /// Gets the top chroma diffusion errors, 4 for each macroblock column. The memory is empty when the encoder does not diffuse errors.
    /// </summary>
    public Memory<sbyte> TopDerr => this.topDerr?.Memory ?? Memory<sbyte>.Empty;

    /// <summary>
    /// Gets the work sample buffer of the macroblock iterators, with <see cref="Vp8EncoderIterator.SampleBufferLength"/> bytes.
    /// </summary>
    /// <remarks>
    /// The nested inline arrays are one block of contiguous samples, so one span covers the rows. The storage holds more samples
    /// than the iterators use, so the span is in range.
    /// </remarks>
    public Span<byte> IteratorSamples
    {
        get
        {
            ref byte first = ref Unsafe.As<InlineArray128<InlineArray32<byte>>, byte>(ref this.iteratorSamples);
            return MemoryMarshal.CreateSpan(ref first, Vp8EncoderIterator.SampleBufferLength);
        }
    }

    /// <summary>
    /// Gets the coefficient scratch buffer of the macroblock iterators, with <see cref="Vp8EncoderIterator.CoefficientScratchLength"/> values.
    /// </summary>
    /// <remarks>
    /// The nested inline arrays are one block of contiguous coefficients, so one span covers the blocks. The storage holds more
    /// coefficients than the iterators use, so the span is in range.
    /// </remarks>
    public Span<short> IteratorCoefficients
    {
        get
        {
            ref short first = ref Unsafe.As<InlineArray18<InlineArray16<short>>, short>(ref this.iteratorCoefficients);
            return MemoryMarshal.CreateSpan(ref first, Vp8EncoderIterator.CoefficientScratchLength);
        }
    }

    /// <summary>
    /// Gets or sets a rough limit for header bits per MB of the current frame.
    /// </summary>
    private int MbHeaderLimit { get; set; }

    /// <summary>
    /// Writes the selected ICC profile and animation settings before lossy frame data.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <param name="image">The image supplying dimensions and optional metadata.</param>
    /// <param name="stream">The output stream.</param>
    /// <param name="hasAlpha">Whether the encoded image includes alpha.</param>
    /// <param name="hasAnimation">Whether animation frames follow.</param>
    /// <param name="iccProfile">The profile matching the encoded RGB samples, or null.</param>
    /// <param name="background">The resolved background in the encoded color space.</param>
    /// <param name="repeatCount">The resolved animation repeat count.</param>
    /// <returns>The extended header, if required.</returns>
    public WebpVp8X EncodeHeader<TPixel>(
        Image<TPixel> image,
        Stream stream,
        bool hasAlpha,
        bool hasAnimation,
        IccProfile iccProfile,
        Color background,
        ushort repeatCount)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Write bytes from the bitwriter buffer to the stream.
        ImageMetadata metadata = image.Metadata;
        ExifProfile exifProfile = this.skipMetadata ? null : metadata.ExifProfile;
        XmpProfile xmpProfile = this.skipMetadata ? null : metadata.XmpProfile;

        WebpVp8X vp8x = BitWriterBase.WriteTrunksBeforeData(
            stream,
            (uint)image.Width,
            (uint)image.Height,
            exifProfile,
            xmpProfile,
            iccProfile,
            hasAlpha,
            hasAnimation);

        if (hasAnimation)
        {
            BitWriterBase.WriteAnimationParameter(stream, background, repeatCount);
        }

        return vp8x;
    }

    /// <summary>
    /// Writes the EXIF and XMP chunks that follow the frame data, unless metadata is skipped, and finishes the RIFF container.
    /// When the image has alpha and an extended header exists, the method sets the alpha flag of that header.
    /// </summary>
    /// <typeparam name="TPixel">The source pixel format.</typeparam>
    /// <param name="image">The image supplying optional metadata.</param>
    /// <param name="vp8x">The extended header that <see cref="EncodeHeader{TPixel}"/> returned.</param>
    /// <param name="hasAlpha">Whether the encoded image includes alpha.</param>
    /// <param name="stream">The output stream.</param>
    /// <param name="initialPosition">The stream position of the start of the WebP resource.</param>
    public void EncodeFooter<TPixel>(Image<TPixel> image, in WebpVp8X vp8x, bool hasAlpha, Stream stream, long initialPosition)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        // Write bytes from the bitwriter buffer to the stream.
        ImageMetadata metadata = image.Metadata;

        ExifProfile exifProfile = this.skipMetadata ? null : metadata.ExifProfile;
        XmpProfile xmpProfile = this.skipMetadata ? null : metadata.XmpProfile;

        bool updateVp8x = hasAlpha && vp8x != default;
        WebpVp8X updated = updateVp8x ? vp8x.WithAlpha(true) : vp8x;
        BitWriterBase.WriteTrunksAfterData(stream, in updated, updateVp8x, initialPosition, exifProfile, xmpProfile);
    }

    /// <summary>
    /// Encodes the animated image frame to the specified stream. One instance encodes all frames of an animation in order.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="frame">The image frame to encode from.</param>
    /// <param name="stream">The stream to encode the image data to.</param>
    /// <param name="bounds">The region of interest within the frame to encode. It is at most the constructor size.</param>
    /// <param name="frameMetadata">The frame metadata.</param>
    /// <param name="blendMode">The blend mode that the frame header writes.</param>
    /// <param name="iccProfile">The profile selected for the complete WebP resource.</param>
    /// <param name="converter">The return transform from sRGB to the encoded profile, or null.</param>
    /// <param name="vectors">Reusable straight RGBA row scratch, empty when no transform and no clear is required.</param>
    /// <returns>A <see cref="bool"/> indicating whether the frame contains an alpha channel.</returns>
    public bool EncodeAnimation<TPixel>(
        ImageFrame<TPixel> frame,
        Stream stream,
        Rectangle bounds,
        WebpFrameMetadata frameMetadata,
        FrameBlendMode blendMode,
        IccProfile iccProfile,
        ColorProfileConverter converter,
        Span<Vector4> vectors)
        where TPixel : unmanaged, IPixel<TPixel>
        => this.Encode(stream, frame, bounds, frameMetadata, blendMode, true, null, iccProfile, converter, vectors);

    /// <summary>
    /// Encodes the static image frame to the specified stream.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="stream">The stream to encode the image data to.</param>
    /// <param name="image">The image to encode from.</param>
    /// <param name="iccProfile">The profile matching the encoded RGB samples, or null.</param>
    /// <param name="converter">The return transform from sRGB to the encoded profile, or null.</param>
    /// <param name="vectors">Reusable straight RGBA row scratch, empty when no transform and no clear is required.</param>
    public void EncodeStatic<TPixel>(
        Stream stream,
        Image<TPixel> image,
        IccProfile iccProfile,
        ColorProfileConverter converter,
        Span<Vector4> vectors)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        ImageFrame<TPixel> frame = image.Frames.RootFrame;
        WebpFrameMetadata frameMetadata = frame.Metadata.GetWebpMetadata();
        this.Encode(stream, frame, image.Bounds, frameMetadata, frameMetadata.BlendMode, false, image, iccProfile, converter, vectors);
    }

    /// <summary>
    /// Encodes the image to the specified stream.
    /// </summary>
    /// <typeparam name="TPixel">The pixel format.</typeparam>
    /// <param name="stream">The stream to encode the image data to.</param>
    /// <param name="frame">The image frame to encode from.</param>
    /// <param name="bounds">The region of interest within the frame to encode. It is at most the constructor size.</param>
    /// <param name="frameMetadata">The frame metadata.</param>
    /// <param name="blendMode">The blend mode that the frame header writes.</param>
    /// <param name="hasAnimation">Flag indicating, if an animation parameter is present.</param>
    /// <param name="image">The image to encode from.</param>
    /// <param name="iccProfile">The profile matching the encoded RGB samples, or null.</param>
    /// <param name="converter">The return transform from sRGB to the encoded profile, or null.</param>
    /// <param name="vectors">Reusable straight RGBA row scratch, empty when no transform and no clear is required.</param>
    /// <returns>A <see cref="bool"/> indicating whether the frame contains an alpha channel.</returns>
    private bool Encode<TPixel>(
        Stream stream,
        ImageFrame<TPixel> frame,
        Rectangle bounds,
        WebpFrameMetadata frameMetadata,
        FrameBlendMode blendMode,
        bool hasAnimation,
        Image<TPixel> image,
        IccProfile iccProfile,
        ColorProfileConverter converter,
        Span<Vector4> vectors)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        int width = bounds.Width;
        int height = bounds.Height;

        // The constructor prepares the per-frame state for one frame of its size. A later frame, or a frame of another size,
        // starts from the same state again, so the output of each frame is the output of a new encoder.
        if (this.frameEncoded || width != this.Width || height != this.Height)
        {
            this.Proba.Reset();
            this.InitializeFrame(width, height);
        }

        this.frameEncoded = true;

        Buffer2DRegion<TPixel> pixels = frame.PixelBuffer.GetRegion(bounds);
        bool clearTransparentPixels = EncodingUtilities.ShouldReplaceTransparentPixels<TPixel>(this.transparentColorMode);
        RgbToYuvConverter<TPixel> yuvConverter = new(this.configuration, this.memoryAllocator, converter, clearTransparentPixels);
        using Buffer2D<byte> alphaPlane = yuvConverter.Convert(pixels, vectors, this.Y, this.U, this.V);

        bool hasAlpha = alphaPlane is not null;

        if (!hasAnimation)
        {
            WebpMetadata webpMetadata = image.Metadata.GetWebpMetadata();
            this.EncodeHeader(image, stream, hasAlpha, false, iccProfile, webpMetadata.BackgroundColor, webpMetadata.RepeatCount);
        }

        // The planes have the size of the encoder, so a frame row is the start of a plane row, and the stride is the plane width.
        int yStride = this.Y.Width;
        int uvStride = this.U.Width;

        Vp8EncoderIterator it = new(this);

        // One clear buffer holds the susceptibility histogram, then the segment map of AssignSegments. Each part has one entry
        // for each susceptibility from 0 to MaxAlpha. The histogram counts from zero, so the buffer must be clear.
        const int alphaCount = WebpConstants.MaxAlpha + 1;
        using IMemoryOwner<int> alphaBuffer = this.memoryAllocator.Allocate<int>(2 * alphaCount, AllocationOptions.Clean);
        Span<int> alphas = alphaBuffer.GetSpan()[..alphaCount];
        Span<int> map = alphaBuffer.GetSpan().Slice(alphaCount, alphaCount);
        this.alpha = this.MacroBlockAnalysis(width, height, it, yStride, uvStride, alphas, out this.uvAlpha);
        int totalMb = this.Mbw * this.Mbh;
        this.alpha /= totalMb;
        this.uvAlpha /= totalMb;

        // Analysis is done, proceed to actual encoding. Each pass of the loops sets the segment parameters for its quality.
        this.SegmentHeader = new Vp8EncoderSegmentHeader(4);
        this.AssignSegments(alphas, map);

        if (this.tokens is null)
        {
            this.EncodeLoop(width, height, yStride, uvStride, it);
        }
        else
        {
            this.TokenLoop(width, height, yStride, uvStride, it);
        }

        // Store filter stats.
        this.AdjustFilterStrength();

        this.bitWriter.Finish();

        long prevPosition = 0;

        if (hasAnimation)
        {
            prevPosition = new WebpFrameData(
                (uint)bounds.X,
                (uint)bounds.Y,
                (uint)bounds.Width,
                (uint)bounds.Height,
                frameMetadata.FrameDelay,
                blendMode,
                frameMetadata.DisposalMode)
                .WriteHeaderTo(stream);
        }

        // The ALPH chunk comes before the VP8 chunk. The alpha encoder selects the filter and the compression of the alpha plane and writes the chunk.
        if (hasAlpha)
        {
            AlphaEncoder.EncodeAlpha(
                stream,
                alphaPlane,
                width,
                height,
                this.configuration,
                this.memoryAllocator,
                this.skipMetadata,
                this.alphaCompression,
                this.method);
        }

        this.bitWriter.WriteEncodedImageToStream(stream);

        if (hasAnimation)
        {
            RiffHelper.EndWriteChunk(stream, prevPosition);
        }

        return hasAlpha;
    }

    /// <summary>
    /// Gets the rows of the planes that the import of one macroblock row reads: its 16 luma rows and 8 chroma rows, and the row above
    /// them for the boundary samples. Each band is one span with the plane width as the stride.
    /// </summary>
    /// <param name="mbY">The macroblock row.</param>
    /// <param name="height">The frame height.</param>
    /// <param name="y">Receives the luma rows.</param>
    /// <param name="u">Receives the U rows.</param>
    /// <param name="v">Receives the V rows.</param>
    /// <param name="yRowsStart">Receives the flat position of the first luma sample of the band.</param>
    /// <param name="uvRowsStart">Receives the flat position of the first chroma sample of the bands.</param>
    private void GetMacroblockRows(int mbY, int height, out Span<byte> y, out Span<byte> u, out Span<byte> v, out int yRowsStart, out int uvRowsStart)
    {
        int yFirstRow = mbY > 0 ? (mbY * 16) - 1 : 0;
        int yLength = (Math.Min(height, (mbY * 16) + 16) - yFirstRow) * this.Y.Width;
        int uvFirstRow = mbY > 0 ? (mbY * 8) - 1 : 0;
        int uvLength = (Math.Min((height + 1) >> 1, (mbY * 8) + 8) - uvFirstRow) * this.U.Width;
        yRowsStart = yFirstRow * this.Y.Width;
        uvRowsStart = uvFirstRow * this.U.Width;

        Span<byte> scratch = this.rowsScratch is null ? default : this.rowsScratch.GetSpan();
        int uvScratchLength = 9 * this.U.Width;
        y = GetPlaneRows(this.Y, yRowsStart, yLength, scratch);
        u = GetPlaneRows(this.U, uvRowsStart, uvLength, scratch.IsEmpty ? default : scratch[(17 * this.Y.Width)..]);
        v = GetPlaneRows(this.V, uvRowsStart, uvLength, scratch.IsEmpty ? default : scratch[((17 * this.Y.Width) + uvScratchLength)..]);
    }

    /// <summary>
    /// Gets a range of flat positions of a plane as one span. The range is usually in one buffer of the plane. A range that crosses a
    /// buffer end is copied to the scratch.
    /// </summary>
    /// <param name="plane">The plane.</param>
    /// <param name="start">The first flat position.</param>
    /// <param name="length">The number of samples.</param>
    /// <param name="scratch">The scratch for a range that crosses a buffer end. It is empty when the plane is one buffer.</param>
    /// <returns>The samples.</returns>
    private static Span<byte> GetPlaneRows(Buffer2D<byte> plane, int start, int length, Span<byte> scratch)
    {
        if (Buffer2DExtensions.TryGetPlaneRun(plane, start, length, out Span<byte> rows))
        {
            return rows;
        }

        Span<byte> copy = scratch[..length];
        Buffer2DExtensions.CopyPlaneRun(plane, start, copy);
        return copy;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        this.Y.Dispose();
        this.U.Dispose();
        this.V.Dispose();
        this.rowsScratch?.Dispose();
        this.yTop.Dispose();
        this.uvTop.Dispose();
        this.nz.Dispose();
        this.macroBlockInfos.Dispose();
        this.preds.Dispose();
        this.topDerr?.Dispose();
        this.tokens?.Dispose();
        this.bitWriter?.Dispose();
    }

    /// <summary>
    /// Runs the statistics loop and then codes each macroblock directly to the bit writer.
    /// The coding pass runs the mode decision again for each macroblock.
    /// </summary>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="yStride">The y-luminance stride.</param>
    /// <param name="uvStride">The uv stride.</param>
    /// <param name="it">The macroblock iterator.</param>
    private void EncodeLoop(int width, int height, int yStride, int uvStride, Vp8EncoderIterator it)
    {
        // The rows of the current macroblock row and the row above it. The loop gets them at the start of each macroblock row.
        Span<byte> y = default;
        Span<byte> u = default;
        Span<byte> v = default;
        int yRowsStart = 0;
        int uvRowsStart = 0;

        // Stats-collection loop. Each pass sets the segment parameters, so the base quantizer is known after the loop.
        Vp8ModeScore info = new();
        Vp8Residual residual = it.ResidualScratch;
        this.StatLoop(width, height, yStride, uvStride, it, ref info, residual);

        // Initialize the bitwriter. The size estimate uses the base quantizer.
        int averageBytesPerMacroBlock = AverageBytesPerMb[this.BaseQuant >> 4];
        int expectedSize = this.Mbw * this.Mbh * averageBytesPerMacroBlock;
        this.bitWriter?.Dispose();
        this.bitWriter = new Vp8BitWriter(this.memoryAllocator, expectedSize, this);
        it.Init();
        Vp8EncoderIterator.InitFilter();
        do
        {
            bool dontUseSkip = !this.Proba.UseSkipProba;
            if (it.X == 0)
            {
                this.GetMacroblockRows(it.Y, height, out y, out u, out v, out yRowsStart, out uvRowsStart);
            }

            it.Import(y, u, v, yRowsStart, uvRowsStart, yStride, uvStride, width, height, false);

            // Warning! order is important: first call Decimate() and
            // *then* decide how to code the skip decision if there's one.
            if (!this.Decimate(it, ref info, this.rdOptLevel) || dontUseSkip)
            {
                this.CodeResiduals(it, info, residual);
            }
            else
            {
                it.ResetAfterSkip();
            }

            it.SaveBoundary();
        }
        while (it.Next());
    }

    /// <summary>
    /// Runs the mode decision once for each macroblock and records the coefficient tokens in the token buffer.
    /// The probabilities are refreshed from the token statistics about eight times per pass, so that the
    /// rate-distortion costs follow the image content. After the last pass, the final probabilities are
    /// set and the tokens are written to the bit writer.
    /// </summary>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="yStride">The y-luminance stride.</param>
    /// <param name="uvStride">The uv stride.</param>
    /// <param name="it">The macroblock iterator.</param>
    /// <remarks>
    /// The token loop does not use the skip probability: each macroblock codes all its blocks.
    /// </remarks>
    private void TokenLoop(int width, int height, int yStride, int uvStride, Vp8EncoderIterator it)
    {
        const int targetSize = 0; // TODO: target size is hardcoded.
        const float targetPsnr = 0.0f; // TODO: targetPsnr is hardcoded.
        const bool doSearch = targetSize > 0 || targetPsnr > 0;

        // The rows of the current macroblock row and the row above it. The loop gets them at the start of each macroblock row.
        Span<byte> y = default;
        Span<byte> u = default;
        Span<byte> v = default;
        int yRowsStart = 0;
        int uvRowsStart = 0;
        Vp8EncoderProbabilities proba = this.Proba;
        Vp8TokenBuffer tokens = this.tokens;
        int numPassLeft = this.entropyPasses;
        long pixelCount = (long)this.Mbw * this.Mbh * 384;

        // Roughly refresh the probabilities eight times per pass.
        int maxCount = Math.Max((this.Mbw * this.Mbh) >> 3, MinRefreshCount);

        PassStatistics stats = new(targetSize, targetPsnr, QMin, QMax, this.quality);
        Vp8ModeScore info = new();
        Vp8Residual residual = it.ResidualScratch;
        while (numPassLeft-- > 0)
        {
            bool isLastPass = (MathF.Abs(stats.Dq) <= DqLimit) || (numPassLeft == 0) || (this.maxI4HeaderBits == 0);
            long sizeP0 = 0;
            long distortion = 0;
            int cnt = maxCount;
            it.Init();
            this.SetLoopParams(stats.Q);
            if (isLastPass)
            {
                // Only the last pass collects the statistics for the final probabilities.
                proba.ResetTokenStats();
                Vp8EncoderIterator.InitFilter();
            }

            tokens.Clear();
            do
            {
                if (it.X == 0)
                {
                    this.GetMacroblockRows(it.Y, height, out y, out u, out v, out yRowsStart, out uvRowsStart);
                }

                it.Import(y, u, v, yRowsStart, uvRowsStart, yStride, uvStride, width, height, false);
                if (--cnt < 0)
                {
                    proba.FinalizeTokenProbas();

                    // Refresh the cost tables for the rate-distortion optimization.
                    proba.CalculateLevelCosts();
                    cnt = maxCount;
                }

                this.Decimate(it, ref info, this.rdOptLevel);
                this.RecordTokens(it, info, residual);
                sizeP0 += info.H;
                distortion += info.D;
                it.SaveBoundary();
            }
            while (it.Next());

            sizeP0 += this.SegmentHeader.Size;
            if (stats.DoSizeSearch)
            {
                long size = proba.FinalizeTokenProbas();
                size += tokens.EstimateSize(proba.Coeffs);
                size = (size + sizeP0 + 1024) >> 11;  // -> size in bytes
                size += HeaderSizeEstimate;
                stats.Value = size;
            }
            else
            {
                stats.Value = GetPsnr(distortion, pixelCount);
            }

            if (this.maxI4HeaderBits > 0 && sizeP0 > (long)Partition0SizeLimit)
            {
                ++numPassLeft;
                this.maxI4HeaderBits >>= 1;  // strengthen header bit limitation...
                continue;                    // ...and start over
            }

            if (isLastPass)
            {
                break;
            }

            if (doSearch)
            {
                // Unreachable due to hardcoding above.
#pragma warning disable CS0162 // Unreachable code detected
                stats.ComputeNextQ();
#pragma warning restore CS0162 // Unreachable code detected
            }
        }

        if (!stats.DoSizeSearch)
        {
            proba.FinalizeTokenProbas();
        }

        // The bit writer is only needed now, when the base quantizer is final.
        int averageBytesPerMacroBlock = AverageBytesPerMb[this.BaseQuant >> 4];
        int expectedSize = this.Mbw * this.Mbh * averageBytesPerMacroBlock;
        this.bitWriter?.Dispose();
        this.bitWriter = new Vp8BitWriter(this.memoryAllocator, expectedSize, this);
        tokens.Emit(this.bitWriter, proba.Coeffs);
    }

    /// <summary>
    /// Only collect statistics(number of skips, token usage, ...).
    /// This is used for deciding optimal probabilities. It also modifies the
    /// quantizer value if some target (size, PSNR) was specified.
    /// </summary>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="yStride">The y-luminance stride.</param>
    /// <param name="uvStride">The uv stride.</param>
    /// <param name="it">The macroblock iterator.</param>
    /// <param name="info">The score accumulator reused across the macroblocks.</param>
    /// <param name="residual">The residual reused across the macroblocks.</param>
    private void StatLoop(int width, int height, int yStride, int uvStride, Vp8EncoderIterator it, ref Vp8ModeScore info, Vp8Residual residual)
    {
        const int targetSize = 0; // TODO: target size is hardcoded.
        const float targetPsnr = 0.0f; // TODO: targetPsnr is hardcoded.
        const bool doSearch = targetSize > 0 || targetPsnr > 0;
        bool fastProbe = (this.method == 0 || this.method == WebpEncodingMethod.Level3) && !doSearch;
        int numPassLeft = this.entropyPasses;
        Vp8RateDistortionLevel rdOpt = this.method >= WebpEncodingMethod.Level3 || doSearch
            ? Vp8RateDistortionLevel.RdOptBasic
            : Vp8RateDistortionLevel.RdOptNone;

        int nbMbs = this.Mbw * this.Mbh;

        PassStatistics stats = new(targetSize, targetPsnr, QMin, QMax, this.quality);
        this.Proba.ResetTokenStats();

        // Fast mode: quick analysis pass over few mbs. Better than nothing.
        if (fastProbe)
        {
            if (this.method == WebpEncodingMethod.Level3)
            {
                // We need more stats for method 3 to be reliable.
                nbMbs = nbMbs > 200 ? nbMbs >> 1 : 100;
            }
            else
            {
                nbMbs = nbMbs > 200 ? nbMbs >> 2 : 50;
            }
        }

        while (numPassLeft-- > 0)
        {
            bool isLastPass = (MathF.Abs(stats.Dq) <= DqLimit) || (numPassLeft == 0) || (this.maxI4HeaderBits == 0);
            long sizeP0 = this.OneStatPass(width, height, yStride, uvStride, rdOpt, nbMbs, stats, it, ref info, residual);
            if (sizeP0 == 0)
            {
                return;
            }

            if (this.maxI4HeaderBits > 0 && sizeP0 > (long)Partition0SizeLimit)
            {
                ++numPassLeft;
                this.maxI4HeaderBits >>= 1;  // strengthen header bit limitation...
                continue;                        // ...and start over
            }

            if (isLastPass)
            {
                break;
            }

            // If no target size: just do several pass without changing 'q'
            if (doSearch)
            {
                // Unreachable due to hardcoding above.
#pragma warning disable CS0162 // Unreachable code detected
                stats.ComputeNextQ();
#pragma warning restore CS0162 // Unreachable code detected
                if (MathF.Abs(stats.Dq) <= DqLimit)
                {
                    break;
                }
            }
        }

        if (!doSearch || !stats.DoSizeSearch)
        {
            // Need to finalize probas now, since it wasn't done during the search.
            this.Proba.FinalizeSkipProba(this.Mbw, this.Mbh);
            this.Proba.FinalizeTokenProbas();
        }

        // Finalize costs.
        this.Proba.CalculateLevelCosts();
    }

    /// <summary>
    /// Runs one statistics pass over the first macroblocks.
    /// </summary>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="yStride">The y-luminance stride.</param>
    /// <param name="uvStride">The uv stride.</param>
    /// <param name="rdOpt">The rate-distortion optimization level.</param>
    /// <param name="nbMbs">The number of macroblocks to analyze.</param>
    /// <param name="stats">The pass statistics.</param>
    /// <param name="it">The macroblock iterator.</param>
    /// <param name="info">The score accumulator reused across the macroblocks.</param>
    /// <param name="residual">The residual reused across the macroblocks.</param>
    /// <returns>The estimated size of partition 0 in 1/256 bit units.</returns>
    private long OneStatPass(
        int width,
        int height,
        int yStride,
        int uvStride,
        Vp8RateDistortionLevel rdOpt,
        int nbMbs,
        PassStatistics stats,
        Vp8EncoderIterator it,
        ref Vp8ModeScore info,
        Vp8Residual residual)
    {
        // The rows of the current macroblock row and the row above it. The loop gets them at the start of each macroblock row.
        Span<byte> y = default;
        Span<byte> u = default;
        Span<byte> v = default;
        int yRowsStart = 0;
        int uvRowsStart = 0;
        long size = 0;
        long sizeP0 = 0;
        long distortion = 0;
        long pixelCount = nbMbs * 384;

        it.Init();
        this.SetLoopParams(stats.Q);
        do
        {
            if (it.X == 0)
            {
                this.GetMacroblockRows(it.Y, height, out y, out u, out v, out yRowsStart, out uvRowsStart);
            }

            it.Import(y, u, v, yRowsStart, uvRowsStart, yStride, uvStride, width, height, false);
            if (this.Decimate(it, ref info, rdOpt))
            {
                // Just record the number of skips and act like skipProba is not used.
                ++this.Proba.NbSkip;
            }

            RecordResiduals(it, info, residual);
            size += info.R + info.H;
            sizeP0 += info.H;
            distortion += info.D;

            it.SaveBoundary();
        }
        while (it.Next() && --nbMbs > 0);

        sizeP0 += this.SegmentHeader.Size;
        if (stats.DoSizeSearch)
        {
            size += this.Proba.FinalizeSkipProba(this.Mbw, this.Mbh);
            size += this.Proba.FinalizeTokenProbas();
            size = ((size + sizeP0 + 1024) >> 11) + HeaderSizeEstimate;
            stats.Value = size;
        }
        else
        {
            stats.Value = GetPsnr(distortion, pixelCount);
        }

        return sizeP0;
    }

    /// <summary>
    /// Prepares one encoding pass. It sets the segment quantizers and filter strengths for the quality, sets the segment probabilities,
    /// and resets the skip count and the level costs.
    /// </summary>
    /// <param name="q">The quality, from 0 to 100.</param>
    private void SetLoopParams(float q)
    {
        // Setup segment quantizations and filters.
        this.SetSegmentParams(q);

        // Compute segment probabilities.
        this.SetSegmentProbas();

        this.ResetStats();
    }

    /// <summary>
    /// Raises the filter strength of each segment to the level that the largest edge in the segment needs, and sets the frame filter level
    /// to the largest segment strength. The method does nothing when the filter strength option is 0.
    /// </summary>
    private void AdjustFilterStrength()
    {
        if (this.filterStrength > 0)
        {
            int maxLevel = 0;
            for (int s = 0; s < WebpConstants.NumMbSegments; s++)
            {
                Vp8SegmentInfo dqm = this.SegmentInfos[s];

                // this '>> 3' accounts for some inverse WHT scaling
                int delta = (dqm.MaxEdge * dqm.Y2.Q[1]) >> 3;
                int level = FilterStrengthFromDelta(this.FilterHeader.Sharpness, delta);
                if (level > dqm.FStrength)
                {
                    dqm.FStrength = level;
                }

                if (maxLevel < dqm.FStrength)
                {
                    maxLevel = dqm.FStrength;
                }
            }

            this.FilterHeader.FilterLevel = maxLevel;
        }
    }

    /// <summary>
    /// Sets the size of the current frame and the per-frame state that a new encoder of this size has: the macroblock geometry,
    /// the header bit limits, cleared macroblock infos, the predictors, the non-zero patterns and the boundary predictions.
    /// </summary>
    /// <param name="width">The frame width. It is at most the constructor width.</param>
    /// <param name="height">The frame height. It is at most the constructor height.</param>
    private void InitializeFrame(int width, int height)
    {
        this.Width = width;
        this.Height = height;
        this.Mbw = (width + 15) >> 4;
        this.Mbh = (height + 15) >> 4;
        this.PredsWidth = (4 * this.Mbw) + 1;
        this.MbHeaderLimit = 256 * 510 * 8 * 1024 / (this.Mbw * this.Mbh);

        // The 4x4 header bit limit is modulated with a quadratic curve of the partition limit.
        this.maxI4HeaderBits = 256 * 16 * 16 * PartitionLimit * PartitionLimit / (100 * 100);

        // The default macroblock info is the state of a new info.
        this.MbInfo.Span[..(this.Mbw * this.Mbh)].Clear();

        // Initialize with default values, which the reference c implementation uses,
        // to be able to compare to the original and spot differences.
        this.Preds.Span[..GetPredsLength(this.Mbw, this.Mbh)].Fill(205);
        this.Nz.Span[..(this.Mbw + 1)].Fill(3452816845);

        this.ResetBoundaryPredictions();
    }

    /// <summary>
    /// Gets the number of intra mode predictors for a frame size: the (4*mbw+1) * (4*mbh+1) modes, one more entry, and
    /// (4*mbw+1) + mbw entries after them. The iterator clears mbw of these last entries.
    /// </summary>
    /// <param name="mbw">The macroblock width.</param>
    /// <param name="mbh">The macroblock height.</param>
    /// <returns>The number of predictors.</returns>
    private static int GetPredsLength(int mbw, int mbh)
    {
        int predsWidth = (4 * mbw) + 1;
        return (predsWidth * ((4 * mbh) + 1)) + 1 + predsWidth + mbw;
    }

    /// <summary>
    /// Sets the prediction modes above the first macroblock row and left of the first macroblock column to the DC mode.
    /// These modes are the context of the 4x4 mode probabilities at the image border.
    /// </summary>
    private void ResetBoundaryPredictions()
    {
        Span<byte> preds = this.Preds.Span;
        Span<byte> top = preds; // original source top starts at: enc->preds_ - enc->preds_w_
        Span<byte> left = preds[(this.PredsWidth - 1)..];
        for (int i = 0; i < 4 * this.Mbw; i++)
        {
            top[i] = (int)IntraPredictionMode.DcPrediction;
        }

        for (int i = 0; i < 4 * this.Mbh; i++)
        {
            left[i * this.PredsWidth] = (int)IntraPredictionMode.DcPrediction;
        }

        int predsW = (4 * this.Mbw) + 1;
        int predsH = (4 * this.Mbh) + 1;
        int predsSize = predsW * predsH;
        preds.Slice(predsSize + this.PredsWidth - 4, 4).Clear();

        this.Nz.Span[0] = 0;   // constant
    }

    /// <summary>
    /// Groups the macroblocks into segments by their susceptibility with a simple k-means clustering of the histogram. Each macroblock gets
    /// the segment of the nearest center, and its susceptibility becomes that center. The method then sets the susceptibility of each segment.
    /// </summary>
    /// <param name="alphas">The histogram of the macroblock susceptibilities, with <see cref="WebpConstants.MaxAlpha"/> + 1 entries.</param>
    /// <param name="map">
    /// The scratch map from a susceptibility to its segment, with <see cref="WebpConstants.MaxAlpha"/> + 1 entries. The method writes the entry of
    /// each susceptibility in the histogram before it reads the entry.
    /// </param>
    private void AssignSegments(ReadOnlySpan<int> alphas, Span<int> map)
    {
        int segmentCount = this.SegmentHeader.SegmentCount < NumMbSegments ? this.SegmentHeader.SegmentCount : NumMbSegments;

        // One entry for each of the NumMbSegments segments. A default inline array is zero, as the stack buffers were.
        InlineArray4<int> centersBuffer = default;
        InlineArray4<int> accumBuffer = default;
        InlineArray4<int> distAccumBuffer = default;
        Span<int> centers = centersBuffer;
        Span<int> accum = accumBuffer;
        Span<int> distAccum = distAccumBuffer;
        int weightedAverage = 0;
        int n, k;

        // Bracket the input.
        for (n = 0; n <= WebpConstants.MaxAlpha && alphas[n] == 0; ++n)
        {
        }

        int minA = n;
        for (n = WebpConstants.MaxAlpha; n > minA && alphas[n] == 0; --n)
        {
        }

        int maxA = n;
        int rangeA = maxA - minA;

        // Spread initial centers evenly.
        for (k = 0, n = 1; k < segmentCount; ++k, n += 2)
        {
            centers[k] = minA + (n * rangeA / (2 * segmentCount));
        }

        for (k = 0; k < MaxItersKMeans; ++k)
        {
            // Reset stats.
            for (n = 0; n < segmentCount; ++n)
            {
                accum[n] = 0;
                distAccum[n] = 0;
            }

            // Assign nearest center for each 'a'
            n = 0;    // track the nearest center for current 'a'
            int a;
            for (a = minA; a <= maxA; ++a)
            {
                if (alphas[a] != 0)
                {
                    while (n + 1 < segmentCount && Math.Abs(a - centers[n + 1]) < Math.Abs(a - centers[n]))
                    {
                        n++;
                    }

                    map[a] = n;

                    // Accumulate contribution into best centroid.
                    distAccum[n] += a * alphas[a];
                    accum[n] += alphas[a];
                }
            }

            // All point are classified. Move the centroids to the center of their respective cloud.
            int displaced = 0;
            weightedAverage = 0;
            int totalWeight = 0;
            for (n = 0; n < segmentCount; ++n)
            {
                if (accum[n] != 0)
                {
                    int newCenter = (distAccum[n] + (accum[n] >> 1)) / accum[n];    // >> 1 is bit-hack for / 2
                    displaced += Math.Abs(centers[n] - newCenter);
                    centers[n] = newCenter;
                    weightedAverage += newCenter * accum[n];
                    totalWeight += accum[n];
                }
            }

            weightedAverage = (weightedAverage + (totalWeight >> 1)) / totalWeight; // >> 1 is bit-hack for / 2
            if (displaced < 5)
            {
                break;   // no need to keep on looping...
            }
        }

        // Map each original value to the closest centroid
        Span<Vp8MacroBlockInfo> mbInfo = this.MbInfo.Span[..(this.Mbw * this.Mbh)];
        for (n = 0; n < mbInfo.Length; ++n)
        {
            ref Vp8MacroBlockInfo macroBlock = ref mbInfo[n];
            int alpha = macroBlock.Alpha;
            macroBlock.Segment = map[alpha];
            macroBlock.Alpha = centers[map[alpha]];
        }

        // TODO: add possibility for SmoothSegmentMap
        this.SetSegmentAlphas(centers, weightedAverage);
    }

    /// <summary>
    /// Maps the segment centers to the segment susceptibility (alpha) and complexity (beta). Alpha is the distance from the weighted mean,
    /// scaled to [-127, 127]. Beta is the distance from the smallest center, scaled to [0, 255].
    /// </summary>
    /// <param name="centers">The susceptibility center of each segment.</param>
    /// <param name="mid">The weighted mean of the centers.</param>
    private void SetSegmentAlphas(ReadOnlySpan<int> centers, int mid)
    {
        int segmentCount = this.SegmentHeader.SegmentCount;
        Vp8SegmentInfo[] dqm = this.SegmentInfos;
        int min = centers[0], max = centers[0];
        int n;

        if (segmentCount > 1)
        {
            for (n = 0; n < segmentCount; ++n)
            {
                if (min > centers[n])
                {
                    min = centers[n];
                }

                if (max < centers[n])
                {
                    max = centers[n];
                }
            }
        }

        if (max == min)
        {
            max = min + 1;
        }

        for (n = 0; n < segmentCount; ++n)
        {
            int alpha = 255 * (centers[n] - mid) / (max - min);
            int beta = 255 * (centers[n] - min) / (max - min);
            dqm[n].Alpha = Math.Clamp(alpha, -127, 127);
            dqm[n].Beta = Math.Clamp(beta, 0, 255);
        }
    }

    /// <summary>
    /// Sets the quantizer of each segment from the quality. The segment susceptibility and the spatial noise shaping strength change the exponent
    /// of the compression curve, so each segment gets its own quantizer. The method also sets the quantizer deltas, the filter strengths and the
    /// quantization matrices.
    /// </summary>
    /// <param name="quality">The quality, from 0 to 100.</param>
    private void SetSegmentParams(float quality)
    {
        int segmentCount = this.SegmentHeader.SegmentCount;
        Vp8SegmentInfo[] dqm = this.SegmentInfos;
        double amp = WebpConstants.SnsToDq * this.spatialNoiseShaping / 100.0d / 128.0d;
        double cBase = QualityToCompression(quality / 100.0d);
        for (int i = 0; i < segmentCount; i++)
        {
            // We modulate the base coefficient to accommodate for the quantization
            // susceptibility and allow denser segments to be quantized more.
            double expn = 1.0d - (amp * dqm[i].Alpha);
            double c = Math.Pow(cBase, expn);
            int q = (int)(127.0d * (1.0d - c));
            dqm[i].Quant = Math.Clamp(q, 0, 127);
        }

        // Purely indicative in the bitstream (except for the 1-segment case).
        this.BaseQuant = dqm[0].Quant;

        // The bitstream has the quantizer of each of the NumMbSegments segments, so the unused segments get the base quantizer.
        for (int i = segmentCount; i < WebpConstants.NumMbSegments; i++)
        {
            dqm[i].Quant = this.BaseQuant;
        }

        // uvAlpha is normally spread around ~60. The useful range is
        // typically ~30 (quite bad) to ~100 (ok to decimate UV more).
        // We map it to the safe maximal range of MAX/MIN_DQ_UV for dq_uv.
        this.DqUvAc = (this.uvAlpha - WebpConstants.QuantEncMidAlpha) * (WebpConstants.QuantEncMaxDqUv - WebpConstants.QuantEncMinDqUv)
            / (WebpConstants.QuantEncMaxAlpha - WebpConstants.QuantEncMinAlpha);

        // We rescale by the user-defined strength of adaptation.
        this.DqUvAc = this.DqUvAc * this.spatialNoiseShaping / 100;

        // and make it safe.
        this.DqUvAc = Math.Clamp(this.DqUvAc, WebpConstants.QuantEncMinDqUv, WebpConstants.QuantEncMaxDqUv);

        // We also boost the dc-uv-quant a little, based on sns-strength, since
        // U/V channels are quite more reactive to high quants (flat DC-blocks tend to appear, and are unpleasant).
        this.DqUvDc = -4 * this.spatialNoiseShaping / 100;
        this.DqUvDc = Math.Clamp(this.DqUvDc, -15, 15);   // 4bit-signed max allowed.

        this.DqY1Dc = 0;
        this.DqY2Dc = 0;
        this.DqY2Ac = 0;

        // Initialize segments' filtering.
        this.SetupFilterStrength();

        if (segmentCount > 1)
        {
            this.SimplifySegments();
        }

        this.SetupMatrices(dqm);
    }

    /// <summary>
    /// Merges the segments that have the same quantizer and the same filter strength. The first segment of each group stays, and the
    /// method moves the kept segments to the front. The macroblocks get the new segment numbers. The unused segments at the end get a
    /// copy of the last kept segment.
    /// </summary>
    /// <remarks>
    /// Equal segments quantize and filter their macroblocks in the same way, so the merge saves segment map bits.
    /// </remarks>
    private void SimplifySegments()
    {
        // The new segment of each old segment. The segments that are not merged keep their order.
        InlineArray4<int> newSegmentsBuffer = default;
        Span<int> newSegments = newSegmentsBuffer;
        Vp8SegmentInfo[] segments = this.SegmentInfos;
        int segmentCount = Math.Min(this.SegmentHeader.SegmentCount, NumMbSegments);
        int keptCount = 1;
        for (int segmentIndex = 1; segmentIndex < segmentCount; segmentIndex++)
        {
            // Find a kept segment that is equal to this segment. Without one, the segment moves to the next kept position.
            Vp8SegmentInfo segment = segments[segmentIndex];
            int keptIndex = 0;
            while (keptIndex < keptCount && (segments[keptIndex].Quant != segment.Quant || segments[keptIndex].FStrength != segment.FStrength))
            {
                keptIndex++;
            }

            newSegments[segmentIndex] = keptIndex;
            if (keptIndex == keptCount)
            {
                if (keptCount != segmentIndex)
                {
                    segments[keptCount].CopyFrom(segment);
                }

                keptCount++;
            }
        }

        if (keptCount < segmentCount)
        {
            Span<Vp8MacroBlockInfo> macroBlocks = this.MbInfo.Span[..(this.Mbw * this.Mbh)];
            for (int i = 0; i < macroBlocks.Length; i++)
            {
                ref Vp8MacroBlockInfo macroBlock = ref macroBlocks[i];
                macroBlock.Segment = newSegments[macroBlock.Segment];
            }

            this.SegmentHeader.SegmentCount = keptCount;

            // The bitstream has the parameters of all segments, so the unused segments repeat the last kept segment.
            for (int segmentIndex = keptCount; segmentIndex < segmentCount; segmentIndex++)
            {
                segments[segmentIndex].CopyFrom(segments[keptCount - 1]);
            }
        }
    }

    /// <summary>
    /// Sets the initial loop filter strength of each segment from its AC quantizer step, its complexity and the filter strength option.
    /// The method also sets the frame filter level, type and sharpness.
    /// </summary>
    private void SetupFilterStrength()
    {
        const int filterSharpness = 0; // TODO: filterSharpness is hardcoded
        const int filterType = 1; // TODO: filterType is hardcoded

        // level0 is in [0..500]. Using '-f 50' as filter_strength is mid-filtering.
        int level0 = 5 * this.filterStrength;
        for (int i = 0; i < WebpConstants.NumMbSegments; i++)
        {
            Vp8SegmentInfo m = this.SegmentInfos[i];

            // We focus on the quantization of AC coeffs.
            int qstep = WebpLookupTables.AcTable[Math.Clamp(m.Quant, 0, 127)] >> 2;
            int baseStrength = FilterStrengthFromDelta(this.FilterHeader.Sharpness, qstep);

            // Segments with lower complexity ('beta') will be less filtered.
            int f = baseStrength * level0 / (256 + m.Beta);
            if (f < WebpConstants.FilterStrengthCutoff)
            {
                m.FStrength = 0;
            }
            else if (f > 63)
            {
                m.FStrength = 63;
            }
            else
            {
                m.FStrength = f;
            }
        }

        // We record the initial strength (mainly for the case of 1-segment only).
        this.FilterHeader.FilterLevel = this.SegmentInfos[0].FStrength;
        this.FilterHeader.Simple = filterType == 0;
        this.FilterHeader.Sharpness = filterSharpness;
    }

    /// <summary>
    /// Sets the segment tree probabilities from the number of macroblocks in each segment, and the estimated cost of the segment map.
    /// When all probabilities are 255, the map has no information, so the method puts all macroblocks in segment 0 and does not write the map.
    /// </summary>
    private void SetSegmentProbas()
    {
        // One count for each of the NumMbSegments segments. A default inline array is zero, as the stack buffer was.
        InlineArray4<int> countBuffer = default;
        Span<int> p = countBuffer;
        Span<Vp8MacroBlockInfo> mbInfo = this.MbInfo.Span[..(this.Mbw * this.Mbh)];
        for (int n = 0; n < mbInfo.Length; ++n)
        {
            ++p[mbInfo[n].Segment];
        }

        if (this.SegmentHeader.SegmentCount > 1)
        {
            byte[] probas = this.Proba.Segments;
            probas[0] = (byte)GetProba(p[0] + p[1], p[2] + p[3]);
            probas[1] = (byte)GetProba(p[0], p[1]);
            probas[2] = (byte)GetProba(p[2], p[3]);

            this.SegmentHeader.UpdateMap = probas[0] != 255 || probas[1] != 255 || probas[2] != 255;
            if (!this.SegmentHeader.UpdateMap)
            {
                this.ResetSegments();
            }

            this.SegmentHeader.Size =
                (p[0] * (LossyUtils.Vp8BitCost(0, probas[0]) + LossyUtils.Vp8BitCost(0, probas[1]))) +
                (p[1] * (LossyUtils.Vp8BitCost(0, probas[0]) + LossyUtils.Vp8BitCost(1, probas[1]))) +
                (p[2] * (LossyUtils.Vp8BitCost(1, probas[0]) + LossyUtils.Vp8BitCost(0, probas[2]))) +
                (p[3] * (LossyUtils.Vp8BitCost(1, probas[0]) + LossyUtils.Vp8BitCost(1, probas[2])));
        }
        else
        {
            this.SegmentHeader.UpdateMap = false;
            this.SegmentHeader.Size = 0;
        }
    }

    /// <summary>
    /// Puts all macroblocks in segment 0.
    /// </summary>
    private void ResetSegments()
    {
        Span<Vp8MacroBlockInfo> mbInfo = this.MbInfo.Span[..(this.Mbw * this.Mbh)];
        for (int n = 0; n < mbInfo.Length; ++n)
        {
            mbInfo[n].Segment = 0;
        }
    }

    /// <summary>
    /// Calculates the level costs from the current probabilities and clears the skip count.
    /// </summary>
    private void ResetStats()
    {
        Vp8EncoderProbabilities proba = this.Proba;
        proba.CalculateLevelCosts();
        proba.NbSkip = 0;
    }

    /// <summary>
    /// Sets the quantization matrices of each segment from its quantizer and the quantizer deltas. The method also sets the rate-distortion
    /// lambdas, the minimum distortion and the 4x4 mode penalty, which all grow with the quantizer step.
    /// </summary>
    /// <param name="dqm">The segment infos.</param>
    private void SetupMatrices(Vp8SegmentInfo[] dqm)
    {
        int tlambdaScale = this.method >= WebpEncodingMethod.Default ? this.spatialNoiseShaping : 0;
        for (int i = 0; i < dqm.Length; i++)
        {
            Vp8SegmentInfo m = dqm[i];
            int q = m.Quant;

            m.Y1.Q[0] = WebpLookupTables.DcTable[Math.Clamp(q + this.DqY1Dc, 0, 127)];
            m.Y1.Q[1] = WebpLookupTables.AcTable[Math.Clamp(q, 0, 127)];

            m.Y2.Q[0] = (ushort)(WebpLookupTables.DcTable[Math.Clamp(q + this.DqY2Dc, 0, 127)] * 2);
            m.Y2.Q[1] = WebpLookupTables.AcTable2[Math.Clamp(q + this.DqY2Ac, 0, 127)];

            m.Uv.Q[0] = WebpLookupTables.DcTable[Math.Clamp(q + this.DqUvDc, 0, 117)];
            m.Uv.Q[1] = WebpLookupTables.AcTable[Math.Clamp(q + this.DqUvAc, 0, 127)];

            int qi4 = m.Y1.Expand(0);
            int qi16 = m.Y2.Expand(1);
            int quv = m.Uv.Expand(2);

            m.LambdaI16 = 3 * qi16 * qi16;
            m.LambdaI4 = (3 * qi4 * qi4) >> 7;
            m.LambdaUv = (3 * quv * quv) >> 6;
            m.LambdaMode = (1 * qi4 * qi4) >> 7;
            m.LambdaTrellisI4 = (7 * qi4 * qi4) >> 3;
            m.LambdaTrellisI16 = (qi16 * qi16) >> 2;
            m.TLambda = (tlambdaScale * qi4) >> 5;

            // none of these constants should be < 1.
            m.LambdaI16 = m.LambdaI16 < 1 ? 1 : m.LambdaI16;
            m.LambdaI4 = m.LambdaI4 < 1 ? 1 : m.LambdaI4;
            m.LambdaUv = m.LambdaUv < 1 ? 1 : m.LambdaUv;
            m.LambdaMode = m.LambdaMode < 1 ? 1 : m.LambdaMode;
            m.LambdaTrellisI4 = m.LambdaTrellisI4 < 1 ? 1 : m.LambdaTrellisI4;
            m.LambdaTrellisI16 = m.LambdaTrellisI16 < 1 ? 1 : m.LambdaTrellisI16;
            m.TLambda = m.TLambda < 1 ? 1 : m.TLambda;

            m.MinDisto = 20 * m.Y1.Q[0];
            m.MaxEdge = 0;

            m.I4Penalty = 1000 * qi4 * qi4;
        }
    }

    /// <summary>
    /// Analyzes each macroblock from the iterator position to the end. It records the susceptibility of each macroblock in its info
    /// and in the histogram.
    /// </summary>
    /// <param name="width">The image width.</param>
    /// <param name="height">The image height.</param>
    /// <param name="it">The macroblock iterator.</param>
    /// <param name="yStride">The y-luminance stride.</param>
    /// <param name="uvStride">The uv stride.</param>
    /// <param name="alphas">The susceptibility histogram to add to.</param>
    /// <param name="uvAlpha">The sum of the chroma susceptibilities.</param>
    /// <returns>The sum of the mixed susceptibilities.</returns>
    private int MacroBlockAnalysis(
        int width,
        int height,
        Vp8EncoderIterator it,
        int yStride,
        int uvStride,
        Span<int> alphas,
        out int uvAlpha)
    {
        int alpha = 0;
        uvAlpha = 0;

        // The rows of the current macroblock row and the row above it. The loop gets them at the start of each macroblock row.
        Span<byte> y = default;
        Span<byte> u = default;
        Span<byte> v = default;
        int yRowsStart = 0;
        int uvRowsStart = 0;
        if (!it.IsDone())
        {
            do
            {
                if (it.X == 0)
                {
                    this.GetMacroblockRows(it.Y, height, out y, out u, out v, out yRowsStart, out uvRowsStart);
                }

                it.Import(y, u, v, yRowsStart, uvRowsStart, yStride, uvStride, width, height, true);
                int bestAlpha = this.MbAnalyze(it, alphas, out int bestUvAlpha);

                // Accumulate for later complexity analysis.
                alpha += bestAlpha;
                uvAlpha += bestUvAlpha;
            }
            while (it.Next());
        }

        return alpha;
    }

    /// <summary>
    /// Analyzes the current macroblock. It sets the default 16x16 DC mode, no skip and segment 0, and finds the susceptibility of the
    /// luma and chroma samples. The mixed susceptibility weights luma 3 to 1 against chroma.
    /// </summary>
    /// <param name="it">The macroblock iterator.</param>
    /// <param name="alphas">The susceptibility histogram to add to.</param>
    /// <param name="bestUvAlpha">The chroma susceptibility.</param>
    /// <returns>The mixed susceptibility, from 0 to <see cref="WebpConstants.MaxAlpha"/>.</returns>
    private int MbAnalyze(Vp8EncoderIterator it, Span<int> alphas, out int bestUvAlpha)
    {
        it.SetIntra16Mode(0);    // default: Intra16, DC_PRED
        it.SetSkip(false);       // not skipped.
        it.SetSegment(0);        // default segment, spec-wise.

        int bestAlpha;
        if (this.method <= WebpEncodingMethod.Level1)
        {
            bestAlpha = it.FastMbAnalyze(this.quality);
        }
        else
        {
            bestAlpha = it.MbAnalyzeBestIntra16Mode();
            if (this.method >= WebpEncodingMethod.Level5)
            {
                // We go and make a fast decision for intra4/intra16.
                // It's usually not a good and definitive pick, but helps seeding the stats about level bit-cost.
                bestAlpha = it.MbAnalyzeBestIntra4Mode(bestAlpha);
            }
        }

        bestUvAlpha = it.MbAnalyzeBestUvMode();

        // Final susceptibility mix.
        bestAlpha = ((3 * bestAlpha) + bestUvAlpha + 2) >> 2;
        bestAlpha = FinalAlphaValue(bestAlpha);
        alphas[bestAlpha]++;
        it.CurrentMacroBlockInfo.Alpha = bestAlpha;   // For later remapping.

        return bestAlpha; // Mixed susceptibility (not just luma).
    }

    /// <summary>
    /// Selects the luma and chroma modes of the current macroblock and quantizes its residuals. With rate-distortion optimization, the method
    /// compares the modes by rate and distortion. Without it, the method refines the analysis decision by distortion only.
    /// </summary>
    /// <param name="it">The macroblock iterator.</param>
    /// <param name="rd">The score accumulator. The method writes the selected levels and scores to it.</param>
    /// <param name="rdOpt">The rate-distortion optimization level.</param>
    /// <returns><see langword="true"/> if all quantized coefficients are zero, so the macroblock can be skipped; otherwise <see langword="false"/>.</returns>
    private bool Decimate(Vp8EncoderIterator it, ref Vp8ModeScore rd, Vp8RateDistortionLevel rdOpt)
    {
        // The callers reuse one score accumulator for all macroblocks and do not clear it. The mode decision
        // writes all fields that a later step reads. The selected luma mode writes all luma AC levels, and also
        // the luma DC levels for intra16. The residual writers read the DC levels only for intra16. The chroma
        // mode decision writes all chroma levels and all six diffusion errors. The intra4 mode costs read only
        // the modes that the current macroblock wrote before.
        rd.InitScore();

        // We can perform predictions for Luma16x16 and Chroma8x8 already.
        // Luma4x4 predictions needs to be done as-we-go.
        it.MakeLuma16Preds();
        it.MakeChroma8Preds();

        // The trellis quantization runs for every mode with the full level, and only for the selected modes with the trellis level.
        it.DoTrellis = rdOpt >= Vp8RateDistortionLevel.RdOptTrellisAll;
        if (rdOpt > Vp8RateDistortionLevel.RdOptNone)
        {
            Vp8Quantization.PickBestIntra16(it, ref rd, this.SegmentInfos, this.Proba);
            if (this.method >= WebpEncodingMethod.Level2)
            {
                Vp8Quantization.PickBestIntra4(it, ref rd, this.SegmentInfos, this.Proba, this.maxI4HeaderBits);
            }

            Vp8Quantization.PickBestUv(it, ref rd, this.SegmentInfos);
            if (rdOpt == Vp8RateDistortionLevel.RdOptTrellis)
            {
                // Quantize the selected modes again, with the trellis.
                it.DoTrellis = true;
                Vp8Quantization.SimpleQuantize(it, rd, this.SegmentInfos, this.Proba);
            }
        }
        else
        {
            // At this point we have heuristically decided intra16 / intra4.
            // For method >= 2, pick the best intra4/intra16 based on SSE (~tad slower).
            // For method <= 1, the encoder does not check the decision again. It goes directly to quantization and reconstruction.
            Vp8Quantization.RefineUsingDistortion(
                it,
                this.SegmentInfos,
                this.Proba,
                rd,
                this.method >= WebpEncodingMethod.Level2,
                this.method >= WebpEncodingMethod.Level1,
                this.MbHeaderLimit);
        }

        bool isSkipped = rd.Nz == 0;
        it.SetSkip(isSkipped);

        return isSkipped;
    }

    /// <summary>
    /// Writes the coefficient tokens of the current macroblock to the bit writer: the Y2 block for a 16x16 prediction, the 16 luma blocks
    /// and the 8 chroma blocks. The method updates the non-zero contexts and the bit counts of the segment.
    /// </summary>
    /// <param name="it">The iterator.</param>
    /// <param name="rd">The score accumulator with the quantized levels.</param>
    /// <param name="residual">The residual reused across the macroblocks of one pass.</param>
    private void CodeResiduals(Vp8EncoderIterator it, Vp8ModeScore rd, Vp8Residual residual)
    {
        int x, y, ch;
        ref Vp8MacroBlockInfo macroBlock = ref it.CurrentMacroBlockInfo;
        bool i16 = macroBlock.MacroBlockType == Vp8MacroBlockType.I16X16;
        int segment = macroBlock.Segment;

        it.NzToBytes();

        int pos1 = this.bitWriter.NumBytes;
        if (i16)
        {
            residual.Init(0, 1);
            int res = this.bitWriter.PutCoeffs(it.TopNz[8] + it.LeftNz[8], residual, rd.YDcLevels);
            it.TopNz[8] = it.LeftNz[8] = res;
            residual.Init(1, 0);
        }
        else
        {
            residual.Init(0, 3);
        }

        // luma-AC
        for (y = 0; y < 4; y++)
        {
            for (x = 0; x < 4; x++)
            {
                int ctx = it.TopNz[x] + it.LeftNz[y];
                int res = this.bitWriter.PutCoeffs(ctx, residual, rd.YAcLevels.AsSpan(16 * (x + (y * 4)), 16));
                it.TopNz[x] = it.LeftNz[y] = res;
            }
        }

        int pos2 = this.bitWriter.NumBytes;

        // U/V
        residual.Init(0, 2);
        for (ch = 0; ch <= 2; ch += 2)
        {
            for (y = 0; y < 2; y++)
            {
                for (x = 0; x < 2; x++)
                {
                    int ctx = it.TopNz[4 + ch + x] + it.LeftNz[4 + ch + y];
                    int res = this.bitWriter.PutCoeffs(ctx, residual, rd.UvLevels.AsSpan(16 * ((ch * 2) + x + (y * 2)), 16));
                    it.TopNz[4 + ch + x] = it.LeftNz[4 + ch + y] = res;
                }
            }
        }

        int pos3 = this.bitWriter.NumBytes;
        it.LumaBits = pos2 - pos1;
        it.UvBits = pos3 - pos2;
        Span<long> bitCount = it.BitCount;
        bitCount[(segment * 3) + (i16 ? 1 : 0)] += it.LumaBits;
        bitCount[(segment * 3) + 2] += it.UvBits;
        it.BytesToNz();
    }

    /// <summary>
    /// Same as CodeResiduals, but doesn't actually write anything.
    /// Instead, it just records the event distribution.
    /// </summary>
    /// <param name="it">The iterator.</param>
    /// <param name="rd">The score accumulator.</param>
    /// <param name="residual">The residual reused across the macroblocks of one pass.</param>
    private static void RecordResiduals(Vp8EncoderIterator it, Vp8ModeScore rd, Vp8Residual residual)
    {
        int x, y, ch;
        bool i16 = it.CurrentMacroBlockInfo.MacroBlockType == Vp8MacroBlockType.I16X16;

        it.NzToBytes();

        if (i16)
        {
            // i16x16
            residual.Init(0, 1);
            int res = residual.RecordCoeffs(it.TopNz[8] + it.LeftNz[8], rd.YDcLevels);
            it.TopNz[8] = res;
            it.LeftNz[8] = res;
            residual.Init(1, 0);
        }
        else
        {
            residual.Init(0, 3);
        }

        // luma-AC
        for (y = 0; y < 4; y++)
        {
            for (x = 0; x < 4; x++)
            {
                int ctx = it.TopNz[x] + it.LeftNz[y];
                int res = residual.RecordCoeffs(ctx, rd.YAcLevels.AsSpan(16 * (x + (y * 4)), 16));
                it.TopNz[x] = res;
                it.LeftNz[y] = res;
            }
        }

        // U/V
        residual.Init(0, 2);
        for (ch = 0; ch <= 2; ch += 2)
        {
            for (y = 0; y < 2; y++)
            {
                for (x = 0; x < 2; x++)
                {
                    int ctx = it.TopNz[4 + ch + x] + it.LeftNz[4 + ch + y];
                    int res = residual.RecordCoeffs(ctx, rd.UvLevels.AsSpan(16 * ((ch * 2) + x + (y * 2)), 16));
                    it.TopNz[4 + ch + x] = res;
                    it.LeftNz[4 + ch + y] = res;
                }
            }
        }

        it.BytesToNz();
    }

    /// <summary>
    /// Same as CodeResiduals, but records the tokens in the token buffer instead of writing them.
    /// The tokens are written after the final probabilities are known.
    /// </summary>
    /// <param name="it">The iterator.</param>
    /// <param name="rd">The score accumulator.</param>
    /// <param name="residual">The residual reused across the macroblocks of one pass.</param>
    private void RecordTokens(Vp8EncoderIterator it, Vp8ModeScore rd, Vp8Residual residual)
    {
        int x, y, ch;
        bool i16 = it.CurrentMacroBlockInfo.MacroBlockType == Vp8MacroBlockType.I16X16;

        // The span has space for the tokens of a full macroblock, so the blocks need no capacity checks.
        Span<ushort> tokens = this.tokens.GetMacroBlockSpan();
        int count = 0;

        it.NzToBytes();

        if (i16)
        {
            // i16x16
            residual.Init(0, 1);
            int res = residual.RecordCoeffTokens(it.TopNz[8] + it.LeftNz[8], rd.YDcLevels, tokens, ref count);
            it.TopNz[8] = res;
            it.LeftNz[8] = res;
            residual.Init(1, 0);
        }
        else
        {
            residual.Init(0, 3);
        }

        // luma-AC
        for (y = 0; y < 4; y++)
        {
            for (x = 0; x < 4; x++)
            {
                int ctx = it.TopNz[x] + it.LeftNz[y];
                int res = residual.RecordCoeffTokens(ctx, rd.YAcLevels.AsSpan(16 * (x + (y * 4)), 16), tokens, ref count);
                it.TopNz[x] = res;
                it.LeftNz[y] = res;
            }
        }

        // U/V
        residual.Init(0, 2);
        for (ch = 0; ch <= 2; ch += 2)
        {
            for (y = 0; y < 2; y++)
            {
                for (x = 0; x < 2; x++)
                {
                    int ctx = it.TopNz[4 + ch + x] + it.LeftNz[4 + ch + y];
                    int res = residual.RecordCoeffTokens(ctx, rd.UvLevels.AsSpan(16 * ((ch * 2) + x + (y * 2)), 16), tokens, ref count);
                    it.TopNz[4 + ch + x] = res;
                    it.LeftNz[4 + ch + y] = res;
                }
            }
        }

        this.tokens.Advance(count);
        it.BytesToNz();
    }

    /// <summary>
    /// Inverts a susceptibility and clamps it to [0, <see cref="WebpConstants.MaxAlpha"/>].
    /// </summary>
    /// <param name="alpha">The susceptibility.</param>
    /// <returns>The final susceptibility.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int FinalAlphaValue(int alpha)
    {
        alpha = WebpConstants.MaxAlpha - alpha;
        return Math.Clamp(alpha, 0, WebpConstants.MaxAlpha);
    }

    /// <summary>
    /// We want to emulate jpeg-like behaviour where the expected "good" quality
    /// is around q=75. Internally, our "good" middle is around c=50. So we
    /// map accordingly using linear piece-wise function
    /// </summary>
    /// <param name="c">The compression level.</param>
    /// <returns>The compression factor. A level in the range 0 to 1 gives a factor in the range 0 to 1.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static double QualityToCompression(double c)
    {
        double linearC = c < 0.75 ? c * (2.0d / 3.0d) : (2.0d * c) - 1.0d;

        // The file size roughly scales as pow(quantizer, 3.). Actually, the
        // exponent is somewhere between 2.8 and 3.2, but we're mostly interested
        // in the mid-quant range. So we scale the compressibility inversely to
        // this power-law: quant ~= compression ^ 1/3. This law holds well for
        // low quant. Finer modeling for high-quant would make use of AcTable[]
        // more explicitly.
        return (double)Math.Pow(linearC, 1 / 3.0d);
    }

    /// <summary>
    /// Gets the loop filter level that smooths an edge step of <paramref name="delta"/> at the given sharpness.
    /// </summary>
    /// <param name="sharpness">The filter sharpness, from 0 to 7.</param>
    /// <param name="delta">The edge step. Values above the table size use the last table entry.</param>
    /// <returns>The filter level.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int FilterStrengthFromDelta(int sharpness, int delta)
    {
        int pos = delta < WebpConstants.MaxDelzaSize ? delta : WebpConstants.MaxDelzaSize - 1;
        return WebpLookupTables.LevelsFromDelta[sharpness, pos];
    }

    /// <summary>
    /// Calculates the peak signal-to-noise ratio of 8-bit samples.
    /// </summary>
    /// <param name="mse">The sum of the squared errors.</param>
    /// <param name="size">The number of samples.</param>
    /// <returns>The PSNR in decibels, or 99 when there is no error or no sample.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static double GetPsnr(long mse, long size) => mse > 0 && size > 0 ? 10.0f * Math.Log10(255.0f * 255.0f * size / mse) : 99;

    /// <summary>
    /// Calculates the rounded probability that a bit is 0, in units of 1/256, from the counts of 0 and 1 bits.
    /// </summary>
    /// <param name="a">The number of 0 bits.</param>
    /// <param name="b">The number of 1 bits.</param>
    /// <returns>The probability, from 0 to 255. With no bits, the default probability 255.</returns>
    [MethodImpl(InliningOptions.ShortMethod)]
    private static int GetProba(int a, int b)
    {
        int total = a + b;
        return total == 0 ? 255 // that's the default probability.
            : ((255 * a) + (total >> 1)) / total;  // rounded proba
    }
}
